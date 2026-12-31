using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Python.Runtime;
using Polly;
using Polly.Retry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Services.HistoryCorrection;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Services
{
    public class PythonService : IPythonService, IAsyncDisposable
    {
        private bool _isInitialized = false;
        private bool _isInitializing = false;
        private readonly System.Threading.SemaphoreSlim _initLock = new(1, 1);
        private readonly SemaphoreSlim _transactionLock = new(1, 1);
        private readonly Lazy<PythonProcessManager> _manager;
        private readonly object _managerSync = new();
        private volatile bool _closing;
        private PythonProcessManager? _processManager;
        private readonly IStockAnalyzerSettings _settings;
        private readonly ResiliencePipeline _resiliencePipeline;
        private readonly ILogger<PythonService> _logger;
        private readonly ITimeFrameParquetGenerator? _timeframeGenerator;
        private readonly IOhlcQuarantineStore? _quarantineStore;
        private bool _hasPromptedUpdate = false;

        /// <summary>Progress percent reported while the weekly and monthly files are generated (after the daily update, before completion at 100).</summary>
        private const int TimeFrameGenerationProgressPercent = 90;

        private string PythonExecutableName => System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows) ? "python.exe" : "python3";

        private static readonly System.Text.RegularExpressions.Regex ValidPythonModuleNameRegex =
            new(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$",
                System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static readonly System.Text.RegularExpressions.Regex ValidPyPiPackageNameRegex =
            new(@"^[A-Za-z0-9]([A-Za-z0-9._-]*[A-Za-z0-9])?$",
                System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        internal static bool IsValidPyPiPackageName(string? packageName) =>
            !string.IsNullOrWhiteSpace(packageName) && ValidPyPiPackageNameRegex.IsMatch(packageName);

        private static bool IsKnownSaWarnCode(ReadOnlySpan<char> code) =>
            code.Equals("YAHOO_RATE_LIMIT".AsSpan(), StringComparison.Ordinal) ||
            code.Equals("YAHOO_TIMEOUT".AsSpan(), StringComparison.Ordinal) ||
            code.Equals("YAHOO_EMPTY_AFTER_RETRY".AsSpan(), StringComparison.Ordinal);

        /// <summary>
        /// Zero-allocation parser for structured <c>SA_WARN:&lt;CODE&gt;:&lt;SYMBOL&gt;:&lt;MESSAGE&gt;</c> lines on child stderr.
        /// Rejects malformed lines and unknown codes so unrecognised lines remain at <see cref="LogLevel.Debug"/>.
        /// </summary>
        internal static bool TryParseSaWarn(
            ReadOnlySpan<char> line,
            out ReadOnlySpan<char> code,
            out ReadOnlySpan<char> symbol,
            out ReadOnlySpan<char> message)
        {
            const string Prefix = "SA_WARN:";
            const int MaxMessageChars = 512;

            code = default;
            symbol = default;
            message = default;

            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith(Prefix.AsSpan(), StringComparison.Ordinal))
            {
                return false;
            }

            var rest = trimmed.Slice(Prefix.Length);
            int firstColon = rest.IndexOf(':');
            if (firstColon <= 0)
            {
                return false;
            }

            var parsedCode = rest.Slice(0, firstColon).Trim();
            if (parsedCode.IsEmpty || !IsKnownSaWarnCode(parsedCode))
            {
                return false;
            }

            var afterCode = rest.Slice(firstColon + 1);
            int secondColon = afterCode.IndexOf(':');
            if (secondColon <= 0)
            {
                return false;
            }

            var parsedSymbol = afterCode.Slice(0, secondColon).Trim();
            if (parsedSymbol.IsEmpty)
            {
                return false;
            }

            var parsedMessage = afterCode.Slice(secondColon + 1).Trim();
            if (parsedMessage.Length > MaxMessageChars)
            {
                parsedMessage = parsedMessage.Slice(0, MaxMessageChars);
            }

            code = parsedCode;
            symbol = parsedSymbol;
            message = parsedMessage;
            return true;
        }

        private void LogSyncActivity(string message, LogLevel level = LogLevel.Information)
        {
            _logger.Log(level, "{Message}", message);
            System.Diagnostics.Debug.WriteLine($"[SyncLog] {message}");
        }

        public bool IsInitializing => _isInitializing;
        public System.Func<Task<PythonSetupDecision>>? SetupDecisionProvider { get; set; }
        public System.Func<Task<PythonSetupDecision>>? UpdateDecisionProvider { get; set; }
        public bool IsUpdateSuppressed { get; set; }
        public System.Action<System.IProgress<string>>? SetupProgressStarted { get; set; }
        public System.Action? SetupProgressFinished { get; set; }

        /// <summary>Name of the update pipeline in <see cref="DataStorageReadOnlyException.Operation"/>.</summary>
        public const string UpdatePipelineOperation = "UpdatePipeline";

        private readonly Common.IDataStorageState? _dataStorageState;
        private readonly IPerformanceProfileService? _performanceProfileService;
        private readonly IUserSeriesGuard? _userSeriesGuard;
        private readonly StorageBrokerOptions? _brokerOptions;
        private readonly StorageAuthorityDetector? _authorityDetector;
        private readonly IStorageBrokerClient? _storageBrokerClient;

        internal delegate bool TryResolveExecutableDelegate(out string executablePath);
        internal delegate Task<IReadOnlyDictionary<string, ModuleInstallState>> BatchModuleProbeDelegate(
            string fileName,
            IReadOnlyList<string> importNames,
            TimeSpan timeout,
            CancellationToken cancellationToken);

        private readonly Func<bool> _isWindows;
        private readonly Func<string, bool> _fileExists;
        private readonly TryResolveExecutableDelegate _tryResolveExecutable;
        private readonly BatchModuleProbeDelegate _batchModuleProbe;

        public PythonService(
            IStockAnalyzerSettings settings,
            ILogger<PythonService>? logger = null,
            ITimeFrameParquetGenerator? timeframeGenerator = null,
            Common.IDataStorageState? dataStorageState = null,
            IPerformanceProfileService? performanceProfileService = null,
            IUserSeriesGuard? userSeriesGuard = null,
            IOhlcQuarantineStore? quarantineStore = null,
            IOptions<StorageBrokerOptions>? brokerOptions = null,
            StorageAuthorityDetector? authorityDetector = null,
            IStorageBrokerClient? storageBrokerClient = null)
            : this(
                settings,
                logger,
                timeframeGenerator,
                dataStorageState,
                performanceProfileService,
                userSeriesGuard,
                isWindows: null,
                fileExists: null,
                tryResolveExecutable: null,
                batchModuleProbe: null,
                quarantineStore: quarantineStore,
                brokerOptions: brokerOptions,
                authorityDetector: authorityDetector,
                storageBrokerClient: storageBrokerClient)
        {
        }

        internal PythonService(
            IStockAnalyzerSettings settings,
            ILogger<PythonService>? logger,
            ITimeFrameParquetGenerator? timeframeGenerator,
            Common.IDataStorageState? dataStorageState,
            IPerformanceProfileService? performanceProfileService,
            IUserSeriesGuard? userSeriesGuard,
            Func<bool>? isWindows,
            Func<string, bool>? fileExists,
            TryResolveExecutableDelegate? tryResolveExecutable,
            BatchModuleProbeDelegate? batchModuleProbe,
            IOhlcQuarantineStore? quarantineStore = null,
            IOptions<StorageBrokerOptions>? brokerOptions = null,
            StorageAuthorityDetector? authorityDetector = null,
            IStorageBrokerClient? storageBrokerClient = null)
        {
            _userSeriesGuard = userSeriesGuard;
            _dataStorageState = dataStorageState;
            _performanceProfileService = performanceProfileService;
            _settings = settings;
            _manager = new(() => new PythonProcessManager(settings, performanceProfileService));
            _logger = logger ?? NullLogger<PythonService>.Instance;
            _timeframeGenerator = timeframeGenerator;
            _quarantineStore = quarantineStore;
            _brokerOptions = brokerOptions?.Value;
            _authorityDetector = authorityDetector;
            _storageBrokerClient = storageBrokerClient;
            _isWindows = isWindows ?? (() => System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows));
            _fileExists = fileExists ?? System.IO.File.Exists;
            _tryResolveExecutable = tryResolveExecutable ?? PythonInterpreterLocator.TryResolveExecutable;
            _batchModuleProbe = batchModuleProbe ?? ModuleInstallProbe.RunBatchAsync;
            _resiliencePipeline = BuildResiliencePipeline();
        }

        private ResiliencePipeline BuildResiliencePipeline()
        {
            return new ResiliencePipelineBuilder()
                .AddRetry(new RetryStrategyOptions
                {
                    MaxRetryAttempts = _settings.PythonMaxRetries,
                    BackoffType = DelayBackoffType.Exponential,
                    Delay = TimeSpan.FromMilliseconds(_settings.PythonBackoffMs),
                    ShouldHandle = args => ValueTask.FromResult(ShouldRetry(args.Outcome.Exception, args.Context)),
                    OnRetry = args =>
                    {
                        LogSyncActivity($"[PythonService] Retry attempt {args.AttemptNumber + 1}/{_settings.PythonMaxRetries}. Exception: {args.Outcome.Exception?.Message}");
                        return ValueTask.CompletedTask;
                    }
                })
                .Build();
        }

        /// <summary>Timeouts seen so far by the transaction that owns the <see cref="ResilienceContext"/> (absent for other pipelines).</summary>
        private static readonly ResiliencePropertyKey<int> TransactionTimeoutCountKey = new("StockAnalyzer.TransactionTimeoutCount");

        /// <summary>
        /// Connection errors are always worth a re-run. A timeout is re-run only while the transaction has timed out at most
        /// <c>PythonMaxTimeoutRetries</c> times, so a slow (not hung) computation is not repeated for every allowed attempt.
        /// Pipelines that do not track timeouts (setup, update) keep re-running on every timeout.
        /// </summary>
        private bool ShouldRetry(Exception? exception, ResilienceContext context)
        {
            if (exception is ObjectDisposedException) return false;
            if (exception is System.IO.IOException or System.InvalidOperationException)
            {
                return true;
            }

            if (exception is System.TimeoutException)
            {
                return !context.Properties.TryGetValue(TransactionTimeoutCountKey, out int timeouts)
                    || timeouts <= _settings.PythonMaxTimeoutRetries;
            }

            return false;
        }

        public async Task<T> ExecuteTransactionAsync<T>(Func<Task<T>> action)
        {
            await _transactionLock.WaitAsync();
            var context = ResilienceContextPool.Shared.Get();
            try
            {
                context.Properties.Set(TransactionTimeoutCountKey, 0);
                // The whole transaction (data upload + calculation) is the unit of retry: a lost connection also loses the
                // data Python holds, so a partial replay cannot succeed. Retries reconnect first because the failed attempt
                // tore the connection down.
                PythonProcessManager manager;
                lock (_managerSync)
                {
                    ObjectDisposedException.ThrowIf(_closing, this);
                    manager = _manager.Value;
                }
                bool firstAttempt = true;
                return await manager.ExecuteTransactionWithBreakerAsync(async () => await _resiliencePipeline.ExecuteAsync(async ctx =>
                {
                    if (!firstAttempt)
                    {
                        await InitializeExternalProcessAsync();
                    }

                    firstAttempt = false;
                    try
                    {
                        return await manager.RunTransactionAttemptAsync(action);
                    }
                    catch (TimeoutException)
                    {
                        ctx.Properties.TryGetValue(TransactionTimeoutCountKey, out int timeouts);
                        ctx.Properties.Set(TransactionTimeoutCountKey, timeouts + 1);
                        throw;
                    }
                }, context));
            }
            finally
            {
                ResilienceContextPool.Shared.Return(context);
                _transactionLock.Release();
            }
        }

        public async Task InitializeAsync(IProgress<string>? progress = null, CancellationToken ct = default)
        {
            if (_isInitialized) return;

            LogSyncActivity("Enter InitializeAsync");

            // Use a short timeout to check if we can enter initialization without blocking indefinitely
            if (!await _initLock.WaitAsync(0, ct))
            {
                LogSyncActivity("Waiting for _initLock...");
                await _initLock.WaitAsync(ct);
            }

            try
            {
                if (_isInitialized)
                {
                    LogSyncActivity("Already initialized by another thread.");
                    return;
                }

                // Check if Python setup is needed on Windows
                var isWindows = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows);
                if (isWindows && string.IsNullOrEmpty(_settings.PythonPath))
                {
                    bool embeddedExists = PythonEmbeddedInstaller.IsInstalled();

                    bool bypassPackageInstall = false;
                    if (!embeddedExists)
                    {
                        if (SetupDecisionProvider != null)
                        {
                            LogSyncActivity("Python not found. Requesting user setup decision...");
                            var decision = await SetupDecisionProvider();
                            LogSyncActivity($"User setup decision: {decision}");
                            if (decision != PythonSetupDecision.Automatic)
                            {
                                throw new OperationCanceledException("Python automatic setup declined or canceled by user.");
                            }
                        }
                    }
                    else
                    {
                        if (IsUpdateSuppressed || _hasPromptedUpdate)
                        {
                            bypassPackageInstall = true;
                        }
                        else if (UpdateDecisionProvider != null)
                        {
                            _hasPromptedUpdate = true;
                            LogSyncActivity("Python found. Requesting user update decision...");
                            var decision = await UpdateDecisionProvider();
                            LogSyncActivity($"User update decision: {decision}");
                            if (decision == PythonSetupDecision.Cancel)
                            {
                                IsUpdateSuppressed = true;
                                bypassPackageInstall = true;
                            }
                            else if (decision == PythonSetupDecision.Manual)
                            {
                                bypassPackageInstall = true;
                            }
                        }
                    }

                    if (bypassPackageInstall)
                    {
                        _isInitializing = true;
                        try
                        {
                            await PythonEmbeddedInstaller.SetupAsync(ct: ct);
                            if (!PythonEngine.IsInitialized)
                            {
                                LogSyncActivity("PythonEngine.Initialize starting...");
                                PythonEmbeddedInstaller.ConfigureEngine();
                                PythonEngine.Initialize();
                                PythonEngine.BeginAllowThreads();
                                LogSyncActivity("PythonEngine.Initialize complete.");
                            }
                            _isInitialized = true;
                            _isInitializing = false;
                            LogSyncActivity("InitializeAsync success (bypassed package install).");
                            return;
                        }
                        catch (Exception)
                        {
                            _isInitializing = false;
                            throw;
                        }
                    }
                }

                _isInitializing = true;

                var initProgress = new Progress<string>(status => progress?.Report(status));
                SetupProgressStarted?.Invoke(initProgress);

                try
                {
                    LogSyncActivity("SetupPython starting...");
                    ((IProgress<string>)initProgress).Report("Extracting Python environment...");
                    await PythonEmbeddedInstaller.SetupAsync(initProgress, ct);
                    LogSyncActivity("SetupPython complete.");
                    ct.ThrowIfCancellationRequested();

                    // Before the package checks: InstallPackage returns early for up-to-date packages, so the pip upgrade must not depend on them.
                    await EnsurePipSecureAsync(ct);

                    var packages = _settings.PythonEssentialPackages;
                    var probeNames = new System.Collections.Generic.List<string>(packages.Count);
                    for (int i = 0; i < packages.Count; i++)
                    {
                        if (!string.IsNullOrWhiteSpace(packages[i]))
                        {
                            probeNames.Add(MapPackageToImportName(packages[i]));
                        }
                    }
                    var probedStates = await ProbeModulesAsync(probeNames, ct);

                    for (int i = 0; i < packages.Count; i++)
                    {
                        var pkg = packages[i];
                        ((IProgress<string>)initProgress).Report($"Installing library: {pkg} ({i + 1}/{packages.Count})...");
                        ModuleInstallState? preProbed = probedStates.TryGetValue(MapPackageToImportName(pkg), out var s) ? s : null;
                        await InstallPackage(pkg, forceUpgrade: false, ct, preProbed);
                        ct.ThrowIfCancellationRequested();
                    }
                }
                finally
                {
                    SetupProgressFinished?.Invoke();
                }

                // Initialize the Python engine (In-Process)
                if (!PythonEngine.IsInitialized)
                {
                    LogSyncActivity("PythonEngine.Initialize starting...");
                    PythonEmbeddedInstaller.ConfigureEngine();
                    PythonEngine.Initialize();
                    PythonEngine.BeginAllowThreads();
                    LogSyncActivity("PythonEngine.Initialize complete.");
                }

                _isInitialized = true;
                _isInitializing = false;
                LogSyncActivity("InitializeAsync success.");
            }
            catch (Exception ex)
            {
                _isInitializing = false;
                LogSyncActivity($"InitializeAsync FAILED: {ex.Message}");
                throw;
            }
            finally
            {
                _initLock.Release();
            }
        }

        public async Task InitializeExternalProcessAsync()
        {
            lock (_managerSync) ObjectDisposedException.ThrowIf(_closing, this);
            if (!_isInitialized) await InitializeAsync();

            // StartAsync() itself is a cheap no-op when the existing connection is still
            // healthy (it checks _isConnected && !IsProcessDead() before doing any work), so
            // it must be called every time rather than only once when _processManager is
            // null. Otherwise, once a prior Python call tears the pipe down on failure
            // (PythonProcessManager.CleanupConnection), _processManager stays non-null
            // forever and this method becomes a permanent no-op, leaving every subsequent
            // Python-backed indicator to dereference the now-null pipe fields.
            lock (_managerSync)
            {
                ObjectDisposedException.ThrowIf(_closing, this);
                _processManager ??= _manager.Value;
            }
            await _processManager.StartAsync();
        }

        private PythonProcessManager ConnectedManager
        {
            get
            {
                ObjectDisposedException.ThrowIf(_closing, this);
                return _processManager ?? throw new InvalidOperationException("External process not initialized.");
            }
        }

        public async Task<string> PingExternalProcessAsync()
        {
            return await ConnectedManager.SendCommandAsync("ping");
        }

        public async Task<string> SendCandlesAsync(System.Collections.Generic.List<StockAnalyzer.Core.Models.CandleData> candles)
        {
            ArgumentNullException.ThrowIfNull(candles);
            if (candles.Count > Models.Settings.PythonIpcLimits.MaxTransferRows)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(candles),
                    candles.Count,
                    $"Candle count cannot exceed {Models.Settings.PythonIpcLimits.MaxTransferRows}.");
            }


            // The caller owns the transaction lock; the manager owns the wire and its Arrow buffer.
            return await ConnectedManager.TransferCandlesAsync(candles);
        }

        public async Task<string> CalculateFftTrendFilterAsync(int windowSize = IndicatorDefaultConstants.FftTrendFilterDefaultWindowSize, int numHarmonics = IndicatorDefaultConstants.FftTrendFilterDefaultNumHarmonics)
        {
            if (windowSize < Models.Settings.PythonIpcLimits.MinWindowSize || windowSize > Models.Settings.PythonIpcLimits.MaxWindowSize)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(windowSize),
                    windowSize,
                    $"windowSize must be between {Models.Settings.PythonIpcLimits.MinWindowSize} and {Models.Settings.PythonIpcLimits.MaxWindowSize}.");
            }

            int maxHarmonics = windowSize / 2 + 1;
            if (numHarmonics < 1 || numHarmonics > maxHarmonics)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(numHarmonics),
                    numHarmonics,
                    $"numHarmonics must be between 1 and {maxHarmonics}.");
            }


            return await ConnectedManager.SendCommandAsync("calculate_fft_trend_filter", new { windowSize = windowSize, numHarmonics = numHarmonics });
        }

        public async Task<string> CalculateBacktestStatsAsync(System.Collections.Generic.IEnumerable<StockAnalyzer.Core.Models.Backtest.Trade> trades)
        {
            return await ConnectedManager.SendCommandAsync("calculate_backtest_stats", new { trades = trades });
        }

        public async Task<string> SearchSimilarPatternsAsync(int lookback = 0, int topK = 5, int futureSteps = 20, double threshold = 0.3, int queryLength = 30, int queryStartIndex = -1, bool useStructural = false, int warpingRadius = ChartConstants.DtwDefaultWarpingRadius, System.Collections.Generic.IReadOnlyList<double>? volatility = null)
        {
            ValidateSearchSimilarPatternsArgs(lookback, topK, futureSteps, threshold, queryLength, queryStartIndex, warpingRadius);


            return await ConnectedManager.SendCommandAsync("search_similar_patterns", new
            {
                lookback = lookback,
                topK = topK,
                futureSteps = futureSteps,
                threshold = threshold,
                queryLength = queryLength,
                queryStartIndex = queryStartIndex,
                useStructural = useStructural,
                warpingRadius = warpingRadius,
                volatility = volatility
            });
        }

        private static void ValidateSearchSimilarPatternsArgs(
            int lookback,
            int topK,
            int futureSteps,
            double threshold,
            int queryLength,
            int queryStartIndex,
            int warpingRadius)
        {
            if (lookback < Models.Settings.PythonIpcLimits.MinLookback || lookback > Models.Settings.PythonIpcLimits.MaxLookback)
                throw new ArgumentOutOfRangeException(nameof(lookback), lookback, $"lookback must be between {Models.Settings.PythonIpcLimits.MinLookback} and {Models.Settings.PythonIpcLimits.MaxLookback}.");
            if (topK < Models.Settings.PythonIpcLimits.MinTopK || topK > Models.Settings.PythonIpcLimits.MaxTopK)
                throw new ArgumentOutOfRangeException(nameof(topK), topK, $"topK must be between {Models.Settings.PythonIpcLimits.MinTopK} and {Models.Settings.PythonIpcLimits.MaxTopK}.");
            if (futureSteps < Models.Settings.PythonIpcLimits.MinFutureSteps || futureSteps > Models.Settings.PythonIpcLimits.MaxFutureSteps)
                throw new ArgumentOutOfRangeException(nameof(futureSteps), futureSteps, $"futureSteps must be between {Models.Settings.PythonIpcLimits.MinFutureSteps} and {Models.Settings.PythonIpcLimits.MaxFutureSteps}.");
            if (!double.IsFinite(threshold) || threshold < Models.Settings.PythonIpcLimits.MinThreshold || threshold > Models.Settings.PythonIpcLimits.MaxThreshold)
                throw new ArgumentOutOfRangeException(nameof(threshold), threshold, $"threshold must be finite and between {Models.Settings.PythonIpcLimits.MinThreshold} and {Models.Settings.PythonIpcLimits.MaxThreshold}.");
            if (queryLength < Models.Settings.PythonIpcLimits.MinQueryLength || queryLength > Models.Settings.PythonIpcLimits.MaxQueryLength)
                throw new ArgumentOutOfRangeException(nameof(queryLength), queryLength, $"queryLength must be between {Models.Settings.PythonIpcLimits.MinQueryLength} and {Models.Settings.PythonIpcLimits.MaxQueryLength}.");
            if (queryStartIndex < Models.Settings.PythonIpcLimits.MinQueryStartIndex || queryStartIndex > Models.Settings.PythonIpcLimits.MaxTransferRows)
                throw new ArgumentOutOfRangeException(nameof(queryStartIndex), queryStartIndex, $"queryStartIndex must be between {Models.Settings.PythonIpcLimits.MinQueryStartIndex} and {Models.Settings.PythonIpcLimits.MaxTransferRows}.");
            if (warpingRadius < Models.Settings.PythonIpcLimits.MinWarpingRadius || warpingRadius > Models.Settings.PythonIpcLimits.MaxWarpingRadius)
                throw new ArgumentOutOfRangeException(nameof(warpingRadius), warpingRadius, $"warpingRadius must be between {Models.Settings.PythonIpcLimits.MinWarpingRadius} and {Models.Settings.PythonIpcLimits.MaxWarpingRadius}.");
        }

        private string ResolvePythonExecutable()
        {
            if (!string.IsNullOrEmpty(_settings.PythonPath) && System.IO.File.Exists(_settings.PythonPath))
            {
                return _settings.PythonPath;
            }

            if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            {
                return PythonEmbeddedInstaller.ExecutablePath(PythonExecutableName);
            }

            return PythonInterpreterLocator.TryResolveExecutable(out var located) && System.IO.File.Exists(located)
                ? located
                : PythonInterpreterLocator.ExecutableName;
        }

        public async Task RunUpdatePipelineAsync(string? symbol = null, IProgress<int>? progress = null, bool forceMetadata = false, CancellationToken ct = default)
        {
            // The pipeline writes the market data below Data\ (and update_daily.py the master ticker list): refuse before any process starts.
            Common.DataStorageGuard.ThrowIfReadOnly(_dataStorageState, UpdatePipelineOperation);

            if (!string.IsNullOrEmpty(symbol) && (!AttestedFileNames.IsPlain(symbol) || symbol.Contains(' ') || symbol.StartsWith('-')))
                throw new ArgumentException($"Invalid ticker symbol '{symbol}'.", nameof(symbol));

            await ThrowIfUserSeriesAsync(symbol, ct).ConfigureAwait(false);

            LogSyncActivity($"RunUpdatePipelineAsync START for {symbol}");

            await ExecuteUpdatePipelineCoreAsync(
                symbol,
                args =>
                {
                    if (forceMetadata)
                    {
                        args.Add("--force-metadata");
                    }
                },
                "RunUpdatePipelineAsync",
                progress,
                ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Refuses a user series before any process starts (defence in depth: the GUI excludes user series from its sync lists first). Thrown outside the retry
        /// pipeline, because that pipeline re-runs an <see cref="InvalidOperationException"/>. Without a guard (read-only host, tests) nothing is refused.
        /// </summary>
        private async Task ThrowIfUserSeriesAsync(string? symbol, CancellationToken ct)
        {
            if (_userSeriesGuard == null || string.IsNullOrEmpty(symbol))
            {
                return;
            }

            // The Python scripts accept a comma separated list, so each part is judged on its own.
            foreach (string part in symbol.Split(','))
            {
                if (await _userSeriesGuard.IsUserSeriesAsync(part, ct).ConfigureAwait(false))
                {
                    LogSyncActivity($"RunUpdatePipelineAsync refused: '{part.Trim()}' is a user series.", LogLevel.Warning);
                    throw new UserSeriesProtectedException(part.Trim());
                }
            }
        }

        /// <summary>
        /// Writes the weekly and monthly files after the daily update (the files are read by the screener, scatter plot, backtest and training, so a failed
        /// generation must reach the sync result). Returns null on success or when no generator is configured, otherwise the failure text.
        /// A cancellation is not a failure and propagates.
        /// </summary>
        internal Task<string?> GenerateTimeFramesAsync(string? symbol, IProgress<int>? progress, CancellationToken ct,
            bool guardVendorOmnibus = false)
            => GenerateTimeFramesCoreAsync(symbol, progress, ct, guardVendorOmnibus);

        private async Task<string?> GenerateTimeFramesCoreAsync(string? symbol, IProgress<int>? progress, CancellationToken ct,
            bool guardVendorOmnibus = false, string? publishedSymbol = null)
        {
            (string? failure, _) = await GenerateTimeFramesCoreWithDiagnosticsAsync(
                symbol, progress, ct, guardVendorOmnibus, publishedSymbol).ConfigureAwait(false);
            return failure;
        }

        private async Task<(string? FailureMessage, OhlcQuarantineEntry? MatchedQuarantine)> GenerateTimeFramesCoreWithDiagnosticsAsync(
            string? symbol, IProgress<int>? progress, CancellationToken ct,
            bool guardVendorOmnibus = false, string? publishedSymbol = null)
        {
            if (_timeframeGenerator == null)
            {
                return (null, null);
            }

            string target = string.IsNullOrEmpty(symbol) ? "all symbols" : symbol;
            try
            {
                LogSyncActivity($"Running TimeFrameParquetGenerator for {target}...");
                progress?.Report(TimeFrameGenerationProgressPercent);
                int failed;
                OhlcQuarantineEntry? blocked = null;
                if (guardVendorOmnibus && string.IsNullOrWhiteSpace(symbol) && _userSeriesGuard is not null)
                {
                    if (_timeframeGenerator is not TimeFrameParquetGenerator guardedGenerator)
                    {
                        return ("Weekly and monthly file generation requires the guarded vendor sweep. The daily data were updated.", null);
                    }
                    failed = await guardedGenerator.GenerateAsync(symbol, _userSeriesGuard.IsUserSeriesAsync, ct).ConfigureAwait(false);
                }
                else if (publishedSymbol != null && !string.IsNullOrWhiteSpace(symbol) && !symbol.Contains(',')
                    && _timeframeGenerator is TimeFrameParquetGenerator generator
                    && string.Equals(PythonSyncOutcome.CanonicalSymbol(symbol), publishedSymbol, StringComparison.Ordinal))
                {
                    (failed, blocked) = await generator.GenerateSingleWithDiagnosticsAsync(symbol, ct).ConfigureAwait(false);
                }
                else
                {
                    failed = await _timeframeGenerator.GenerateAsync(symbol, ct).ConfigureAwait(false);
                }
                if (failed > 0)
                {
                    LogSyncActivity($"TimeFrameParquetGenerator reported {failed} failure(s).", LogLevel.Error);
                    string message = $"Weekly and monthly file generation failed for {failed} ticker(s) ({target}). The daily data were updated.";
                    if (failed == 1 && blocked != null && !ct.IsCancellationRequested
                        && string.Equals(blocked.Symbol, publishedSymbol, StringComparison.Ordinal))
                        return (message + " " + new OhlcQuarantinedSymbolException(blocked).Message, blocked);
                    return (message, null);
                }

                return (null, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception tfEx)
            {
                LogSyncActivity($"TimeFrameParquetGenerator threw an exception: {tfEx.Message}", LogLevel.Error);
                return ($"Weekly and monthly file generation failed for {target}: {tfEx.Message} The daily data were updated.", null);
            }
        }

        internal async Task<PythonSyncReceipt?> CompleteUpdateOutcomeAsync(PythonSyncReport terminal, string? symbol, IProgress<int>? progress, CancellationToken ct,
            int publishedTrimBarsCount = 0, string? managedCandidateRoot = null, StorageAuthorityDetection? authority = null)
        {
            ct.ThrowIfCancellationRequested();
            if (terminal.HasUnfinished)
                throw new PythonSyncOutcomeException("One or more sync outcomes were incomplete or unobserved; no derived files were generated and the attempt will not be replayed.")
                {
                    Receipt = terminal.ToReceipt(PythonSyncGenerationState.NotPerformed),
                };

            if (managedCandidateRoot is not null && authority is { Mode: StorageAuthorityMode.ManagedAvailable })
            {
                if (_storageBrokerClient is null)
                {
                    throw new PythonSyncOutcomeException("AuthorityUnavailable: storage broker client is not configured.");
                }

                string logicalRootId = authority.LogicalRootId ?? _brokerOptions?.LogicalRootId ?? "default";
                var brokerFailures = new List<string>();
                var rejectedEntries = new List<PythonSyncEntry>();
                bool anyBrokerPublished = false;

                foreach (PythonSyncEntry entry in terminal.Results)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Status == PythonSyncOutcome.Rejected)
                    {
                        rejectedEntries.Add(entry);
                        continue;
                    }

                    if (entry.Status == "Published")
                    {
                        string candidateFile = System.IO.Path.Combine(managedCandidateRoot, $"{entry.Symbol}.parquet");
                        StorageBrokerTransactionResult tx = await _storageBrokerClient.ExecuteClassBOperationAsync(
                            new StorageBrokerClassBRequest(
                                StorageBrokerOperationKind.VendorSync,
                                logicalRootId,
                                entry.Symbol,
                                Guid.NewGuid().ToString("N"),
                                StagedCandidatePath: candidateFile),
                            ct).ConfigureAwait(false);
                        if (!tx.Success)
                        {
                            brokerFailures.Add($"{entry.Symbol}: {tx.ErrorCode} ({tx.Message})");
                        }
                        else
                        {
                            anyBrokerPublished = true;
                        }
                    }
                }

                if (terminal.HasRejections)
                {
                    throw new PythonSyncRejectedException(rejectedEntries, brokerFailures)
                    {
                        Receipt = terminal.ToReceipt(brokerFailures.Count != 0 ? PythonSyncGenerationState.Failed
                            : anyBrokerPublished ? PythonSyncGenerationState.Completed : PythonSyncGenerationState.NotPerformed),
                    };
                }

                if (brokerFailures.Count > 0)
                {
                    throw new PythonSyncOutcomeException(string.Join("; ", brokerFailures))
                    {
                        Receipt = terminal.ToReceipt(PythonSyncGenerationState.Failed),
                    };
                }

                return terminal.ToReceipt(anyBrokerPublished ? PythonSyncGenerationState.Completed : PythonSyncGenerationState.NotPerformed);
            }

            if (terminal.HasRejections)
            {
                bool generated = false;
                var failures = new List<string>();
                var rejected = new List<PythonSyncEntry>();
                foreach (var result in terminal.Results)
                {
                    ct.ThrowIfCancellationRequested();
                    if (result.Status == PythonSyncOutcome.Rejected) rejected.Add(result);
                    else if (result.Status == "Published")
                    {
                        if (_quarantineStore is not null) { await _quarantineStore.ReconcileSymbolAsync(result.Symbol, ct).ConfigureAwait(false); }
                        generated = _timeframeGenerator != null;
                        string? failure = await GenerateTimeFramesCoreAsync(result.Symbol, progress, ct,
                            publishedSymbol: result.Symbol).ConfigureAwait(false);
                        if (failure != null) failures.Add(failure);
                    }
                }
                throw new PythonSyncRejectedException(rejected, failures)
                {
                    Receipt = terminal.ToReceipt(failures.Count != 0 ? PythonSyncGenerationState.Failed
                        : generated ? PythonSyncGenerationState.Completed : PythonSyncGenerationState.NotPerformed),
                };
            }
            // Python did no work for an independent trim, but the caller already published this one Daily file.
            bool publishedIndependentTrim = publishedTrimBarsCount > 0 && symbol != null && !symbol.Contains(',')
                && terminal.Results.Count == 1 && terminal.Results[0].Status == "NothingToDo"
                && string.Equals(terminal.Results[0].Symbol, PythonSyncOutcome.CanonicalSymbol(symbol), StringComparison.Ordinal);
            if (!publishedIndependentTrim && (terminal.Results.Count == 0
                || System.Linq.Enumerable.All(terminal.Results, r => r.Status is "Protected" or "NothingToDo")))
                return terminal.ToReceipt(PythonSyncGenerationState.NotPerformed);
            if (_quarantineStore is not null) { foreach (var r in terminal.Results) { if (r.Status == "Published" || (publishedIndependentTrim && r.Status == "NothingToDo")) { await _quarantineStore.ReconcileSymbolAsync(r.Symbol, ct).ConfigureAwait(false); } } }
            string? publishedSymbol = terminal.Results.Count == 1 && (publishedIndependentTrim || terminal.Results[0].Status == "Published")
                ? terminal.Results[0].Symbol : null;
            (string? generationFailure, OhlcQuarantineEntry? matchedQuarantine) = await GenerateTimeFramesCoreWithDiagnosticsAsync(
                symbol, progress, ct, guardVendorOmnibus: true, publishedSymbol: publishedSymbol).ConfigureAwait(false);
            if (generationFailure != null)
                throw new PythonSyncOutcomeException(generationFailure)
                {
                    Receipt = terminal.ToReceipt(PythonSyncGenerationState.Failed),
                    QuarantinedEntry = matchedQuarantine,
                };
            return terminal.ToReceipt(_timeframeGenerator is null
                ? PythonSyncGenerationState.NotPerformed : PythonSyncGenerationState.Completed);
        }

        public async Task<PythonSyncEnvironmentStatus> CheckUpdatePipelineEnvironmentAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            string? configuredPath = _settings.PythonPath;
            string pythonExe;

            if (!string.IsNullOrWhiteSpace(configuredPath))
            {
                bool isValidConfiguredPath = Execution.ConfiguredPythonExecutableResolver.IsValidConfiguredPath(configuredPath, _fileExists);

                if (!isValidConfiguredPath)
                {
                    string sanitizedPath = ExceptionSanitizer.Sanitize(configuredPath);
                    return new PythonSyncEnvironmentStatus(
                        PythonSyncEnvironmentState.ConfiguredPythonPathInvalid,
                        ResolvedExecutablePath: null,
                        ConfiguredPythonPath: sanitizedPath,
                        MissingPackages: Array.Empty<string>(),
                        DiagnosticMessage: $"Configured Python:PythonPath '{sanitizedPath}' does not exist or is not a valid absolute path.");
                }

                pythonExe = configuredPath;
            }
            else if (_isWindows())
            {
                // Windows uses automatic embedded Python setup on first sync via InitializeAsync.
                return PythonSyncEnvironmentStatus.Ready(null);
            }
            else
            {
                if (!_tryResolveExecutable(out string located) || string.IsNullOrWhiteSpace(located) || !_fileExists(located))
                {
                    return new PythonSyncEnvironmentStatus(
                        PythonSyncEnvironmentState.PythonExecutableMissing,
                        ResolvedExecutablePath: null,
                        ConfiguredPythonPath: null,
                        MissingPackages: PythonPackageSets.Update,
                        DiagnosticMessage: "No Python 3 interpreter was found in PATH or VIRTUAL_ENV.");
                }

                pythonExe = located;
            }

            string[] requiredPackages = PythonPackageSets.Update;
            if (requiredPackages.Length == 0)
            {
                return PythonSyncEnvironmentStatus.Ready(pythonExe);
            }

            var importNames = new string[requiredPackages.Length];
            for (int i = 0; i < requiredPackages.Length; i++)
            {
                importNames[i] = MapPackageToImportName(requiredPackages[i]);
            }

            IReadOnlyDictionary<string, ModuleInstallState> probeStates =
                await _batchModuleProbe(pythonExe, importNames, _settings.PythonImportProbeTimeout, ct).ConfigureAwait(false);

            string sanitizedExe = ExceptionSanitizer.Sanitize(pythonExe);
            var missingPackages = new List<string>();

            for (int i = 0; i < requiredPackages.Length; i++)
            {
                string pkg = requiredPackages[i];
                string importName = importNames[i];

                if (!probeStates.TryGetValue(importName, out ModuleInstallState state))
                {
                    return new PythonSyncEnvironmentStatus(
                        PythonSyncEnvironmentState.ProbeFailed,
                        ResolvedExecutablePath: null,
                        ConfiguredPythonPath: null,
                        MissingPackages: Array.Empty<string>(),
                        DiagnosticMessage: $"Failed to inspect Python packages in '{sanitizedExe}'.");
                }

                if (state == ModuleInstallState.TimedOut)
                {
                    return new PythonSyncEnvironmentStatus(
                        PythonSyncEnvironmentState.ProbeTimedOut,
                        ResolvedExecutablePath: null,
                        ConfiguredPythonPath: null,
                        MissingPackages: Array.Empty<string>(),
                        DiagnosticMessage: $"Timed out after {_settings.PythonImportProbeTimeout.TotalSeconds:F0}s while checking Python packages in '{sanitizedExe}'.");
                }

                if (state == ModuleInstallState.Failed)
                {
                    return new PythonSyncEnvironmentStatus(
                        PythonSyncEnvironmentState.ProbeFailed,
                        ResolvedExecutablePath: null,
                        ConfiguredPythonPath: null,
                        MissingPackages: Array.Empty<string>(),
                        DiagnosticMessage: $"Failed to inspect Python packages in '{sanitizedExe}'.");
                }

                if (state == ModuleInstallState.Missing)
                {
                    missingPackages.Add(pkg);
                }
            }

            if (missingPackages.Count > 0)
            {
                return new PythonSyncEnvironmentStatus(
                    PythonSyncEnvironmentState.MissingRequiredPackages,
                    ResolvedExecutablePath: null,
                    ConfiguredPythonPath: null,
                    MissingPackages: missingPackages,
                    DiagnosticMessage: $"Missing required Python packages ({string.Join(", ", missingPackages)}) for interpreter '{sanitizedExe}'.");
            }

            return PythonSyncEnvironmentStatus.Ready(pythonExe);
        }

        public async Task<string> ResolvePythonExecutablePathAsync(CancellationToken ct = default)
        {
            if (!_isInitialized)
            {
                await InitializeAsync(ct: ct);
            }

            var pythonExe = ResolvePythonExecutable();
            if (!System.IO.File.Exists(pythonExe))
            {
                throw new System.IO.FileNotFoundException($"Python executable not found at {pythonExe}");
            }

            return pythonExe;
        }

        public Task RunUpdatePipelineAsync(string? symbol, SyncSessionConfig config, IProgress<int>? progress = null, CancellationToken ct = default)
            => RunConfiguredPipelineAsync(symbol, config, progress, ct, requestReceipt: false);

        public async Task<PythonSyncReceipt> RunUpdatePipelineWithReceiptAsync(string? symbol, SyncSessionConfig config,
            IProgress<int>? progress = null, CancellationToken ct = default)
            => (await RunConfiguredPipelineAsync(symbol, config, progress, ct, requestReceipt: true).ConfigureAwait(false))!;

        private async Task<PythonSyncReceipt?> RunConfiguredPipelineAsync(string? symbol, SyncSessionConfig config,
            IProgress<int>? progress, CancellationToken ct, bool requestReceipt)
        {
            Common.DataStorageGuard.ThrowIfReadOnly(_dataStorageState, UpdatePipelineOperation);

            if (config.TrimLatestBarsCount < 0)
                throw new ArgumentOutOfRangeException(nameof(config.TrimLatestBarsCount));
            if (config.DelayMinSeconds < 1.0m || config.DelayMinSeconds > 60.0m)
                throw new ArgumentOutOfRangeException(nameof(config.DelayMinSeconds), "DelayMinSeconds must be in range [1.0, 60.0].");
            if (config.DelayMaxSeconds < 1.0m || config.DelayMaxSeconds > 60.0m)
                throw new ArgumentOutOfRangeException(nameof(config.DelayMaxSeconds), "DelayMaxSeconds must be in range [1.0, 60.0].");
            if (config.DelayMinSeconds > config.DelayMaxSeconds)
                throw new ArgumentOutOfRangeException(nameof(config.DelayMinSeconds), "DelayMinSeconds must be less than or equal to DelayMaxSeconds.");
            if (config.StartSyncPeriodYears < 1 || config.StartSyncPeriodYears > 50)
                throw new ArgumentOutOfRangeException(nameof(config.StartSyncPeriodYears), "StartSyncPeriodYears must be in range [1, 50].");

            if (!string.IsNullOrEmpty(symbol) && (!AttestedFileNames.IsPlain(symbol) || symbol.Contains(' ') || symbol.StartsWith('-')))
                throw new ArgumentException($"Invalid ticker symbol '{symbol}'.", nameof(symbol));

            await ThrowIfUserSeriesAsync(symbol, ct).ConfigureAwait(false);

            LogSyncActivity($"RunUpdatePipelineAsync (Config) START for {symbol}");

            return await ExecuteUpdatePipelineCoreAsync(
                symbol,
                args =>
                {
                    if (!config.IsTimeSeriesSyncEnabled)
                    {
                        args.Add("--skip-daily");
                    }
                    if (config.IsMetadataSyncEnabled)
                    {
                        args.Add("--force-metadata");
                        if (config.IsImputeMissingMetadataEnabled)
                        {
                            args.Add("--impute-missing");
                        }
                    }

                    // Delay is fully managed on the C# Ticker-Loop side. Force Python process delay to 0.
                    args.Add("--delay");
                    args.Add("0");

                    if (config.IsFullHistoryEnabled)
                    {
                        args.Add("--full-history");
                    }
                    else
                    {
                        args.Add("--start-period");
                        args.Add(config.StartSyncPeriodYears.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }

                    if (config.IsTimeSeriesSyncEnabled && config.TrimLatestBarsCount > 0)
                    {
                        args.Add("--trim-latest-bars");
                        args.Add(config.TrimLatestBarsCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    if (config.IsForcePeriodDownloadEnabled)
                    {
                        args.Add("--force-period");
                    }
                },
                "RunUpdatePipelineAsync (Config)",
                progress,
                ct,
                !config.IsTimeSeriesSyncEnabled && !config.IsMetadataSyncEnabled ? config.PublishedTrimBarsCount : 0,
                requestReceipt).ConfigureAwait(false);
        }

        private StorageAuthorityDetection DetectAuthority()
        {
            if (_brokerOptions is null && _authorityDetector is null && _storageBrokerClient is null)
            {
                return new StorageAuthorityDetection(StorageAuthorityMode.Unmigrated, false, null, null);
            }

            string dataRoot = !string.IsNullOrWhiteSpace(_brokerOptions?.ManagedDataRoot)
                ? _brokerOptions.ManagedDataRoot
                : PathDiscovery.ResolveDataRootWithoutCreating();
            return (_authorityDetector ?? new StorageAuthorityDetector()).Detect(dataRoot, _brokerOptions ?? new StorageBrokerOptions(), _dataStorageState);
        }

        private async Task<PythonSyncReceipt?> ExecuteUpdatePipelineCoreAsync(
            string? symbol,
            Action<System.Collections.Generic.IList<string>> appendArguments,
            string logLabel,
            IProgress<int>? progress,
            CancellationToken ct,
            int publishedTrimBarsCount = 0,
            bool requestReceipt = false)
        {
            StorageAuthorityDetection authority = DetectAuthority();
            if (authority.Mode == StorageAuthorityMode.ManagedUnavailable)
            {
                throw new PythonSyncOutcomeException("AuthorityUnavailable: managed storage broker is unavailable.");
            }

            string? managedCandidateRoot = null;
            if (authority.Mode == StorageAuthorityMode.ManagedAvailable)
            {
                managedCandidateRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "StockAnalyzer-managed-candidates-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(managedCandidateRoot);
            }

            int reportVersion = requestReceipt ? PythonSyncOutcome.ReceiptVersion : PythonSyncOutcome.LegacyVersion;
            string[] knownTargets = Array.Empty<string>();
            var timeoutMinutes = _settings.SyncTimeoutMinutes > 0 ? _settings.SyncTimeoutMinutes : 2;
            var timeout = TimeSpan.FromMinutes(timeoutMinutes);
            var timeoutSeconds = checked(timeoutMinutes * 60);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var linkedToken = timeoutCts.Token;

            var executionTask = Task.Run(async () =>
            {
                try
                {
                    LogSyncActivity($"Pipeline task ({logLabel}) started in background...");

                    string pythonExe;
                    if (_isWindows() && string.IsNullOrWhiteSpace(_settings.PythonPath))
                    {
                        await InitializeAsync(ct: linkedToken).ConfigureAwait(false);

                        pythonExe = ResolvePythonExecutable();
                        if (!_fileExists(pythonExe))
                            throw new System.IO.FileNotFoundException($"Python executable not found at {ExceptionSanitizer.Sanitize(pythonExe)}");
                    }
                    else
                    {
                        PythonSyncEnvironmentStatus envStatus = await CheckUpdatePipelineEnvironmentAsync(linkedToken).ConfigureAwait(false);
                        if (!envStatus.IsReady)
                        {
                            throw new InvalidOperationException(envStatus.DiagnosticMessage);
                        }

                        pythonExe = !string.IsNullOrWhiteSpace(envStatus.ResolvedExecutablePath)
                            ? envStatus.ResolvedExecutablePath
                            : throw new System.IO.FileNotFoundException("Resolved Python executable path was unavailable.");

                        if (!_fileExists(pythonExe))
                        {
                            throw new System.IO.FileNotFoundException($"Python executable not found at {ExceptionSanitizer.Sanitize(pythonExe)}");
                        }
                    }

                    var resolvedScriptPath = PythonScriptLocator.Resolve("update_pipeline.py");

                    var startInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = pythonExe,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        StandardOutputEncoding = System.Text.Encoding.UTF8,
                        StandardErrorEncoding = System.Text.Encoding.UTF8,
                        WorkingDirectory = System.IO.Path.GetDirectoryName(resolvedScriptPath)
                    };
                    startInfo.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

                    startInfo.ArgumentList.Add("-u");
                    startInfo.ArgumentList.Add(resolvedScriptPath);
                    if (!string.IsNullOrEmpty(symbol))
                    {
                        startInfo.ArgumentList.Add("--ticker");
                        startInfo.ArgumentList.Add(symbol);
                    }
                    appendArguments(startInfo.ArgumentList);
                    if (managedCandidateRoot is not null)
                    {
                        string logicalRoot = !string.IsNullOrWhiteSpace(_brokerOptions?.ManagedDataRoot)
                            ? _brokerOptions.ManagedDataRoot
                            : PathDiscovery.ResolveDataRootWithoutCreating();
                        startInfo.EnvironmentVariables["SA_DATA_ROOT_LOGICAL"] = logicalRoot;
                        if (!startInfo.ArgumentList.Contains("--skip-daily"))
                        {
                            startInfo.ArgumentList.Add("--candidate-output-dir");
                            startInfo.ArgumentList.Add(managedCandidateRoot);
                        }
                    }
                    startInfo.ArgumentList.Add("--timeout");
                    startInfo.ArgumentList.Add(timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

                    LogSyncActivity($"Starting process ({logLabel}): {pythonExe} {string.Join(" ", startInfo.ArgumentList)}");

                    var combinedOutput = new RollingLogBuffer(500);

                    string[] targets = PythonSyncOutcome.SnapshotTargets(symbol, startInfo.WorkingDirectory!);
                    knownTargets = targets;
                    bool dailyEnabled = !startInfo.ArgumentList.Contains("--skip-daily");
                    PythonSyncReport? terminal = null;
                    await _resiliencePipeline.ExecuteAsync(async innerCt =>
                    {
                        // Each process attempt owns its input snapshot and result; retries cannot consume an earlier report.
                        var privateDirectory = System.IO.Directory.CreateTempSubdirectory("StockAnalyzer-sync-");
                        string invocation = Guid.NewGuid().ToString("N");
                        string resultPath = System.IO.Path.Combine(privateDirectory.FullName, "result.json");
                        string targetsPath = System.IO.Path.Combine(privateDirectory.FullName, "targets.json");
                        int originalArgumentCount = startInfo.ArgumentList.Count;
                        startInfo.ArgumentList.Add("--result-path");
                        startInfo.ArgumentList.Add(resultPath);
                        startInfo.ArgumentList.Add("--invocation-id");
                        startInfo.ArgumentList.Add(invocation);
                        startInfo.ArgumentList.Add("--targets-path");
                        startInfo.ArgumentList.Add(targetsPath);
                        if (requestReceipt)
                        {
                            startInfo.ArgumentList.Add("--result-version");
                            startInfo.ArgumentList.Add(reportVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        }
                        string[] ownedStages = Array.Empty<string>();
                        bool reservationCreated = false;
                        using var process = new System.Diagnostics.Process { StartInfo = startInfo };
                        bool processStarted = false;
                        try
                        {
                        if (dailyEnabled)
                        {
                            startInfo.Environment.TryGetValue("SA_DATA_ROOT", out string? dailyOverride);
                            string[] stages = PythonSyncOutcome.OwnedStagePaths(startInfo.WorkingDirectory!, dailyOverride, invocation);
                            foreach (string stage in stages)
                            {
                                if (System.IO.File.Exists(stage) || System.IO.Directory.Exists(stage))
                                    throw new PythonSyncOutcomeException("An invocation stage name already exists; no writer was started.");
                            }
                            string reservation = System.IO.Path.Combine(privateDirectory.FullName, PythonSyncOutcome.StageReservation);
                            using (System.IO.File.Open(reservation, System.IO.FileMode.CreateNew)) { }
                            reservationCreated = true;
                            ownedStages = stages;
                            startInfo.ArgumentList.Add("--stage-reservation");
                            startInfo.ArgumentList.Add(reservation);
                        }
                        await System.IO.File.WriteAllTextAsync(targetsPath, System.Text.Json.JsonSerializer.Serialize(targets), innerCt).ConfigureAwait(false);

                        process.OutputDataReceived += (s, e) =>
                        {
                            if (string.IsNullOrEmpty(e.Data)) return;
                            combinedOutput.AppendLine(e.Data);
                            if (e.Data.StartsWith("PROGRESS:") && int.TryParse(e.Data.Substring(9), out int p))
                            {
                                progress?.Report(p);
                            }
                        };
                        process.ErrorDataReceived += (s, e) =>
                        {
                            if (!string.IsNullOrEmpty(e.Data))
                            {
                                combinedOutput.AppendLine("[STDERR] " + e.Data);
                                if (TryParseSaWarn(e.Data.AsSpan(), out var warnCode, out var warnSymbol, out var warnMessage))
                                {
                                    LogSyncActivity($"Python warning [{warnCode}] ({warnSymbol}): {warnMessage}", LogLevel.Warning);
                                }
                                else
                                {
                                    LogSyncActivity($"[Python ERR] {e.Data}", LogLevel.Debug);
                                }
                            }
                        };

                        process.Start();
                        processStarted = true;
                        using var jobHandle = WindowsJobObject.TryAssign(process);
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();

                        try
                        {
                            var exitTask = process.WaitForExitAsync();
                            using var cancelDelayCts = CancellationTokenSource.CreateLinkedTokenSource(innerCt);
                            var cancelTask = Task.Delay(-1, cancelDelayCts.Token);

                            var completed = await Task.WhenAny(exitTask, cancelTask).ConfigureAwait(false);
                            if (completed == cancelTask)
                            {
                                LogSyncActivity("Cancellation triggered. Waiting up to 5 seconds for graceful exit...");
                                using var graceCts = new CancellationTokenSource();
                                var graceTask = Task.Delay(5000, graceCts.Token);
                                var graceCompleted = await Task.WhenAny(exitTask, graceTask).ConfigureAwait(false);
                                if (graceCompleted == graceTask)
                                {
                                    LogSyncActivity("Grace period expired. Forcefully killing process tree...");
                                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                                    await exitTask.ConfigureAwait(false);
                                }
                                else
                                {
                                    graceCts.Cancel();
                                }
                                throw new OperationCanceledException(innerCt);
                            }

                            cancelDelayCts.Cancel();
                            await exitTask.ConfigureAwait(false);
                        }
                        catch
                        {
                            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                            throw;
                        }

                        LogSyncActivity($"Process exited with code {process.ExitCode}");

                        innerCt.ThrowIfCancellationRequested();
                        terminal = PythonSyncOutcome.Read(resultPath, invocation, targets, process.ExitCode, dailyEnabled, reportVersion);
                        }
                        catch (Exception e) when (processStarted && e is not OperationCanceledException && e is not PythonSyncOutcomeException)
                        {
                            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                            throw new PythonSyncOutcomeException("Update pipeline outcome is uncertain; the attempt will not be replayed.", e);
                        }
                        finally
                        {
                            while (startInfo.ArgumentList.Count > originalArgumentCount)
                                startInfo.ArgumentList.RemoveAt(startInfo.ArgumentList.Count - 1);
                            bool drained = !processStarted;
                            if (processStarted)
                            {
                                try
                                {
                                    using var finalDrain = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                                    await process.WaitForExitAsync(finalDrain.Token).ConfigureAwait(false);
                                    drained = true;
                                }
                                catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
                                {
                                    LogSyncActivity($"Private sync cleanup could not confirm process exit and drain: {e.Message}", LogLevel.Warning);
                                }
                            }
                            if (drained)
                            {
                                try
                                {
                                    if (reservationCreated)
                                        drained = await PythonSyncOutcome.TryCloseOwnedStagesAsync(privateDirectory.FullName, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                                    if (drained)
                                    {
                                        PythonSyncOutcome.DeleteOwnedArtifacts(privateDirectory, ownedStages,
                                            e => LogSyncActivity($"Private sync stage cleanup failed: {e.Message}", LogLevel.Warning));
                                    }
                                }
                                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                                {
                                    drained = false;
                                    LogSyncActivity($"Private sync artifact cleanup failed: {e.Message}", LogLevel.Warning);
                                }
                            }
                            if (!drained)
                            {
                                const string message = "Private sync artifacts were retained because writer termination was not confirmed.";
                                LogSyncActivity(message, LogLevel.Warning);
                                if (terminal is not null) throw new PythonSyncOutcomeException(message);
                            }
                        }
                    }, linkedToken).ConfigureAwait(false);

                    PythonSyncReceipt? receipt = await CompleteUpdateOutcomeAsync(terminal!, symbol, progress, linkedToken,
                        publishedTrimBarsCount, managedCandidateRoot, authority).ConfigureAwait(false);

                    LogSyncActivity("Pipeline task completed Successfully.");
                    progress?.Report(100);
                    return receipt;
                }
                catch (PythonSyncOutcomeException error) when (requestReceipt && error.Receipt is null)
                {
                    error.Receipt = PythonSyncReceipt.Unknown(knownTargets);
                    LogSyncActivity($"Pipeline task FAILED: {error.GetType().Name}: {error.Message}");
                    throw;
                }
                catch (Exception ex)
                {
                    LogSyncActivity($"Pipeline task FAILED: {ex.GetType().Name}: {ex.Message}");
                    throw;
                }
                finally
                {
                    if (managedCandidateRoot is not null)
                    {
                        try { if (System.IO.Directory.Exists(managedCandidateRoot)) System.IO.Directory.Delete(managedCandidateRoot, recursive: true); } catch { }
                    }
                }
            }, linkedToken);

            var timeoutTask = Task.Delay(timeout, delayCts.Token);
            var completedTask = await Task.WhenAny(executionTask, timeoutTask).ConfigureAwait(false);

            if (completedTask == timeoutTask)
            {
                if (ct.IsCancellationRequested)
                {
                    ct.ThrowIfCancellationRequested();
                }

                LogSyncActivity($"{logLabel} TIMEOUT triggered ({timeoutMinutes} minutes)", LogLevel.Error);
                timeoutCts.Cancel();
                try
                {
                    await executionTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch
                {
                    // Observe cleanup fault/cancellation so TimeoutException remains the reported error.
                }
                var timeoutError = new TimeoutException($"The update pipeline timed out after {timeoutMinutes} minutes. Please check the application logs for details.");
                if (requestReceipt)
                    throw new PythonSyncOutcomeException(timeoutError.Message, timeoutError) { Receipt = PythonSyncReceipt.Unknown(knownTargets) };
                throw timeoutError;
            }

            delayCts.Cancel();
            PythonSyncReceipt? result = await executionTask.ConfigureAwait(false);
            LogSyncActivity($"{logLabel} FINISH (Success)");
            return result;
        }

        /// <summary>
        /// Update probe run by <see cref="CheckForUpdateAsync"/>. Multi-line on purpose: a one-line
        /// form with compound statements is a syntax error in Python, so the probe never reported an update.
        /// </summary>
        internal const string UpdateCheckScript = """
            import importlib.metadata, json, re, sys, urllib.parse, urllib.request

            MAX_RESPONSE_BYTES = 5 * 1024 * 1024
            READ_CHUNK_BYTES = 64 * 1024

            def read_metadata(response):
                too_large = 'update metadata exceeds the byte limit'
                length = response.headers.get('Content-Length')
                if length and length.isascii() and length.isdecimal():
                    digits = length.lstrip('0') or '0'
                    # Check digit count first; even arbitrarily long decimal headers need no large integer.
                    if len(digits) > len(str(MAX_RESPONSE_BYTES)) or int(digits) > MAX_RESPONSE_BYTES:
                        raise ValueError(too_large)
                body = bytearray()
                while True:
                    remaining = MAX_RESPONSE_BYTES - len(body)
                    chunk = response.read(min(READ_CHUNK_BYTES, remaining + 1))
                    if not chunk:
                        # Sized HTTPResponse.read can silently end before its effective Content-Length.
                        if response.length is not None and response.length > 0:
                            raise ValueError('incomplete update metadata response')
                        return json.loads(body.decode('utf-8'))
                    if len(chunk) > remaining:
                        raise ValueError(too_large)
                    body.extend(chunk)

            def parse_v(v):
                return tuple(int(x) for x in v.split('.') if x.isdigit())

            def parse_release(v):
                parts = v.split('.')
                return tuple(int(x) for x in parts) if all(x.isdigit() for x in parts) else None

            def norm(t):
                t = list(t)
                while t and t[-1] == 0:
                    t.pop()
                return tuple(t)

            def is_yanked(files):
                return not files or all(f.get('yanked') for f in files)

            # Arguments: package name, request time limit in seconds, then optionally the lower bound and the exclusive upper major.
            name = sys.argv[1]
            request_timeout = float(sys.argv[2])
            try:
                if not re.fullmatch(r'[A-Za-z0-9]([A-Za-z0-9._-]*[A-Za-z0-9])?', name):
                    raise ValueError(f'Invalid package name: {name!r}')
                installed = importlib.metadata.version(name)
                encoded_name = urllib.parse.quote(name, safe='')
                req = urllib.request.Request(f'https://pypi.org/pypi/{encoded_name}/json', headers={'User-Agent': 'StockAnalyzer'})
                with urllib.request.urlopen(req, timeout=request_timeout) as r:
                    doc = read_metadata(r)
                if len(sys.argv) >= 5:
                    # Pinned package: the latest release inside >=sys.argv[3],<sys.argv[4] (final, not yanked).
                    lower = norm(parse_v(sys.argv[3]))
                    upper = int(sys.argv[4])
                    inside = [t for v, files in doc['releases'].items() if not is_yanked(files)
                              for t in [parse_release(v)] if t is not None and norm(t) >= lower and t[0] < upper]
                    latest = max(inside, key=norm) if inside else ()
                else:
                    latest = parse_v(doc['info']['version'])
                print('UPDATE_AVAILABLE' if norm(latest) > norm(parse_v(installed)) else 'NO_UPDATE')
            except Exception as e:
                print('ERROR:', e)
            """;

        /// <summary>
        /// Whether a newer release exists. A pinned package is compared with the latest release inside its update range
        /// (<see cref="PackageVersionRange"/>), so a newer major never makes every start run pip; an unpinned package is compared with the global latest.
        /// A check that could not run is <see cref="UpdateCheckState.CheckFailed"/>, not "up to date". Cancellation through <paramref name="ct"/> is rethrown.
        /// </summary>
        private async Task<UpdateCheckResult> CheckForUpdateAsync(string packageName, string? pinnedVersion, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(packageName) || !ValidPyPiPackageNameRegex.IsMatch(packageName))
            {
                return new UpdateCheckResult(UpdateCheckState.CheckFailed, $"invalid package name '{packageName}'");
            }

            var pythonExe = ResolvePythonExecutable();

            if (!System.IO.File.Exists(pythonExe))
            {
                return new UpdateCheckResult(UpdateCheckState.CheckFailed, "the Python executable was not found");
            }

            // "-" reads the script from stdin; the package name and the request time limit follow as sys.argv[1] and [2] (no quoting needed).
            var arguments = new System.Collections.Generic.List<string>
            {
                "-",
                packageName,
                _settings.PythonUpdateCheckRequestTimeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
            };
            if (PackageVersionRange.UpperMajor(pinnedVersion) is { } upperMajor)
            {
                arguments.Add(pinnedVersion!.Trim());
                arguments.Add(upperMajor.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return await UpdateCheckProbe.RunAsync(pythonExe, arguments.ToArray(), UpdateCheckScript, _settings.PythonUpdateCheckTimeout, ct);
        }

        internal static string MapPackageToImportName(string packageName) => packageName switch
        {
            "pandas-ta" => "pandas_ta",
            "scikit-learn" => "sklearn",
            _ => packageName
        };

        public async Task<bool> IsPackageInstalledAsync(string packageName, CancellationToken ct = default)
        {
            string importName = MapPackageToImportName(packageName);
            return await ProbeModuleAsync(importName, ct) == ModuleInstallState.Installed;
        }

        private async Task InstallPackage(string packageName, bool forceUpgrade, CancellationToken ct, ModuleInstallState? preProbedState = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(packageName);
            if (!IsValidPyPiPackageName(packageName))
            {
                throw new ArgumentException($"Invalid package name '{packageName}'.", nameof(packageName));
            }

            LogSyncActivity($"InstallPackage START: {packageName} (forceUpgrade={forceUpgrade})");

            string importName = MapPackageToImportName(packageName);

            var state = preProbedState ?? await ProbeModuleAsync(importName, ct);
            if (!ModuleInstallProbe.IsConclusive(state))
            {
                LogSyncActivity($"Import check for {packageName} ended as {state}. The installed version is kept; pip is not run.", LogLevel.Warning);
                return;
            }

            bool isInstalled = state == ModuleInstallState.Installed;
            if (ShouldSkipUpdateCheck(isInstalled, forceUpgrade, _settings.PythonAutoUpdatePackagesOnStartup))
            {
                LogSyncActivity($"Module {packageName} is already installed and startup auto-update is disabled. Skipping PyPI check.");
                return;
            }

            var pinnedMap = GetPinnedPackageVersions(msg => LogSyncActivity(msg, LogLevel.Warning));
            string? pinnedVersion = null;
            if (pinnedMap.TryGetValue(packageName, out pinnedVersion))
            {
                LogSyncActivity($"Resolved pinned version for '{packageName}': {pinnedVersion}");
            }
            else if (packageName != PythonPackageSets.TorchPackage)
            {
                LogSyncActivity($"Package '{packageName}' not found in requirements.txt; proceeding without strict pin", LogLevel.Warning);
            }

            bool shouldUpdate = forceUpgrade;

            if (isInstalled && !forceUpgrade)
            {
                var check = await CheckForUpdateAsync(packageName, pinnedVersion, ct);
                if (check.State == UpdateCheckState.CheckFailed)
                {
                    LogSyncActivity($"Update check for {packageName} failed: {check.Reason}. The installed version is kept; pip is not run.", LogLevel.Warning);
                    return;
                }

                shouldUpdate = check.State == UpdateCheckState.UpdateAvailable;
                if (!shouldUpdate)
                {
                    LogSyncActivity($"Module {packageName} is already installed and up-to-date. Skipping pip.");
                    return;
                }
                LogSyncActivity($"Module {packageName} is installed, but a newer version is available. Upgrading...");
            }
            else if (!isInstalled)
            {
                LogSyncActivity($"Module {packageName} not found. Running pip install...");
            }

            await EnsurePipSecureAsync(ct);

            await RunPipCommandAsync(BuildInstallArgumentList(packageName, pinnedVersion, shouldUpdate, forceUpgrade), ct);
            LogSyncActivity($"InstallPackage FINISH: {packageName}");
        }

        internal static bool ShouldSkipUpdateCheck(bool isInstalled, bool forceUpgrade, bool autoUpdateOnStartup)
            => isInstalled && !forceUpgrade && !autoUpdateOnStartup;

        /// <summary>
        /// Tokenized pip arguments of an install step for <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>.
        /// Fresh install of a pinned package uses exact pin; automatic update (when enabled) stays inside <c>&gt;=pin,&lt;next major</c>.
        /// Enforces binary wheels via <see cref="PythonPackageSets.PipInstallPrefixTokens"/>.
        /// </summary>
        internal static System.Collections.Generic.IReadOnlyList<string> BuildInstallArgumentList(
            string packageName, string? pinnedVersion, bool shouldUpdate, bool forceUpgrade)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(packageName);
            if (!IsValidPyPiPackageName(packageName))
            {
                throw new ArgumentException($"Invalid package name '{packageName}'.", nameof(packageName));
            }

            var args = new System.Collections.Generic.List<string>(PythonPackageSets.PipInstallPrefixTokens);
            bool upgrade = shouldUpdate || forceUpgrade;

            if (packageName == PythonPackageSets.TorchPackage)
            {
                if (upgrade) args.Add("--upgrade");
                args.Add(packageName);
                args.Add("--index-url");
                args.Add(PythonPackageSets.TorchIndexUrl);
                return args;
            }

            if (!string.IsNullOrEmpty(pinnedVersion) && !upgrade)
            {
                args.Add($"{packageName}=={pinnedVersion}");
                return args;
            }

            if (upgrade && !forceUpgrade && PackageVersionRange.UpgradeSpecifier(packageName, pinnedVersion) is { } specifier)
            {
                args.Add("--upgrade");
                args.Add(specifier);
                return args;
            }

            if (upgrade) args.Add("--upgrade");
            args.Add(packageName);
            return args;
        }

        /// <summary>
        /// Formatted string representation of <see cref="BuildInstallArgumentList"/> (retained for diagnostics and existing unit tests).
        /// </summary>
        internal static string BuildInstallArguments(string packageName, string? pinnedVersion, bool shouldUpdate, bool forceUpgrade)
        {
            var tokens = BuildInstallArgumentList(packageName, pinnedVersion, shouldUpdate, forceUpgrade);
            var formatted = new string[tokens.Count];
            for (int i = 0; i < tokens.Count; i++)
            {
                string t = tokens[i];
                formatted[i] = t.IndexOfAny(['>', '<', ' ']) >= 0 ? $"\"{t}\"" : t;
            }
            return string.Join(' ', formatted);
        }

        private static System.Collections.Generic.Dictionary<string, string>? _pinnedPackageVersions;
        private static readonly object _pinnedVersionsLock = new();

        private static System.Collections.Generic.IReadOnlyDictionary<string, string> GetPinnedPackageVersions(Action<string>? warnLogger = null)
        {
            if (_pinnedPackageVersions != null) return _pinnedPackageVersions;

            lock (_pinnedVersionsLock)
            {
                if (_pinnedPackageVersions != null) return _pinnedPackageVersions;

                var dict = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var reqPath = PythonScriptLocator.Resolve("requirements.txt");
                    if (System.IO.File.Exists(reqPath))
                    {
                        var lines = System.IO.File.ReadAllLines(reqPath);
                        foreach (var rawLine in lines)
                        {
                            var line = rawLine.Trim();
                            if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;

                            var eqIndex = line.IndexOf("==");
                            if (eqIndex > 0)
                            {
                                var pkg = line.Substring(0, eqIndex).Trim();
                                var ver = line.Substring(eqIndex + 2).Trim();
                                dict[pkg] = ver;
                            }
                        }
                    }
                    else
                    {
                        warnLogger?.Invoke($"requirements.txt not found at resolved path: {reqPath}");
                    }
                }
                catch (Exception ex)
                {
                    warnLogger?.Invoke($"Failed to load requirements.txt: {ex.Message}");
                    System.Diagnostics.Debug.WriteLine($"Failed to load requirements.txt: {ex.Message}");
                }

                _pinnedPackageVersions = dict;
                return _pinnedPackageVersions;
            }
        }

        /// <summary>Minimum pip version required in the embedded interpreter (security requirement).</summary>
        public const string MinimumPipVersion = "26.2.2";

        private readonly PipSecurityGate _pipSecurity = new();

        /// <summary>Interpreter arguments that enforce <see cref="MinimumPipVersion"/> and refresh the CA bundle.</summary>
        public const string PipSecurityUpgradeArguments = PythonPackageSets.PipInstallCommand + " --upgrade \"pip>=" + MinimumPipVersion + "\" certifi";

        /// <summary>Tokenized security upgrade arguments passed via <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>.</summary>
        public static readonly System.Collections.Generic.IReadOnlyList<string> PipSecurityUpgradeArgumentList =
            [.. PythonPackageSets.PipInstallCommandTokens, "--only-binary", ":all:", "--upgrade", $"pip>={MinimumPipVersion}", "certifi"];

        private Task EnsurePipSecureAsync(CancellationToken ct)
            => _pipSecurity.EnsureAsync(
                ReadInstalledPipVersionAsync,
                token => RunPipCommandAsync(PipSecurityUpgradeArgumentList, token),
                ct);

        /// <summary>
        /// The pip version the embedded interpreter reports through its package metadata, or null when it cannot be read (including a read that
        /// passes <c>PythonImportProbeTimeout</c>: it is the time limit of a plain interpreter start).
        /// </summary>
        private async Task<string?> ReadInstalledPipVersionAsync(CancellationToken ct)
        {
            var pythonExe = ResolvePythonExecutable();
            if (!System.IO.File.Exists(pythonExe)) return null;

            return await PipVersionProbe.ReadAsync(
                pythonExe,
                "-c \"import importlib.metadata; print(importlib.metadata.version('pip'))\"",
                _settings.PythonImportProbeTimeout,
                ct);
        }

        private async Task EnsurePipReadyAsync(CancellationToken ct = default)
        {
            await PythonEmbeddedInstaller.SetupAsync(ct: ct);
        }

        public async Task InstallPackagesAsync(IEnumerable<string> packageNames, bool forceUpgrade = false, IProgress<string>? progress = null, CancellationToken ct = default)
        {
            await EnsurePipReadyAsync(ct);

            var packageList = System.Linq.Enumerable.ToList(packageNames);
            var probeNames = new System.Collections.Generic.List<string>(packageList.Count);
            for (int i = 0; i < packageList.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(packageList[i]))
                {
                    probeNames.Add(MapPackageToImportName(packageList[i]));
                }
            }
            var probedStates = await ProbeModulesAsync(probeNames, ct);

            for (int i = 0; i < packageList.Count; i++)
            {
                var pkg = packageList[i];
                var action = forceUpgrade ? "Upgrading" : "Installing";
                progress?.Report($"{action} library: {pkg} ({i + 1}/{packageList.Count})...");
                ModuleInstallState? preProbed = probedStates.TryGetValue(MapPackageToImportName(pkg), out var s) ? s : null;
                await InstallPackage(pkg, forceUpgrade, ct, preProbed);
                ct.ThrowIfCancellationRequested();
            }
        }

        public Task RunPipCommandAsync(System.Collections.Generic.IReadOnlyList<string> arguments, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(arguments);
            return ExecutePipProcessAsync(arguments, ct);
        }

        internal Task<int> ExecutePipAttemptWithResilienceAsync(Func<CancellationToken, Task<int>> runAttempt, CancellationToken ct)
            => _resiliencePipeline.ExecuteAsync(async innerCt => await runAttempt(innerCt), ct).AsTask();

        private async Task ExecutePipProcessAsync(System.Collections.Generic.IReadOnlyList<string> arguments, CancellationToken ct)
        {
            var pythonExe = ResolvePythonExecutable();

            if (!System.IO.File.Exists(pythonExe))
                throw new System.IO.FileNotFoundException("Python executable not found for pip install.", pythonExe);

            int exitCode = await ExecutePipAttemptWithResilienceAsync(async innerCt =>
            {
                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = pythonExe,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                foreach (var arg in arguments)
                {
                    startInfo.ArgumentList.Add(arg);
                }

                using var process = new System.Diagnostics.Process { StartInfo = startInfo };
                process.OutputDataReceived += (s, e) => { if (e.Data != null) LogSyncActivity($"[PIP OUT] {e.Data}", LogLevel.Debug); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) LogSyncActivity($"[PIP ERR] {e.Data}", LogLevel.Debug); };

                await using var reg = innerCt.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { } });

                process.Start();
                // One Job Object per launch attempt (a retry starts the process again): if this app is killed abruptly, Windows closes the
                // handle and ends the pip child too. Disposed when the attempt ends, i.e. after the process has exited or been killed.
                using var jobHandle = WindowsJobObject.TryAssign(process);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                try
                {
                    await process.WaitForExitAsync(innerCt);
                }
                catch
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                    throw;
                }

                return process.ExitCode;
            }, ct);

            if (exitCode != 0)
                throw new InvalidOperationException($"Pip command failed with exit code {exitCode}");
        }

        /// <summary>The import check of multiple packages in one Python process; its time limit is <c>PythonImportProbeTimeout</c>.</summary>
        private async Task<System.Collections.Generic.IReadOnlyDictionary<string, ModuleInstallState>> ProbeModulesAsync(
            System.Collections.Generic.IEnumerable<string> importNames,
            CancellationToken ct)
        {
            var results = new System.Collections.Generic.Dictionary<string, ModuleInstallState>(StringComparer.Ordinal);
            var validNames = new System.Collections.Generic.List<string>();

            foreach (var name in importNames)
            {
                if (string.IsNullOrWhiteSpace(name) || !ValidPythonModuleNameRegex.IsMatch(name))
                {
                    if (name != null)
                    {
                        results[name] = ModuleInstallState.Failed;
                    }
                    continue;
                }

                if (!results.ContainsKey(name))
                {
                    results[name] = ModuleInstallState.Failed;
                    validNames.Add(name);
                }
            }

            if (validNames.Count == 0)
            {
                return results;
            }

            var pythonExe = ResolvePythonExecutable();
            if (!System.IO.File.Exists(pythonExe))
            {
                foreach (var name in validNames)
                {
                    results[name] = ModuleInstallState.Missing;
                }
                return results;
            }

            var batch = await ModuleInstallProbe.RunBatchAsync(pythonExe, validNames, _settings.PythonImportProbeTimeout, ct);
            foreach (var kvp in batch)
            {
                results[kvp.Key] = kvp.Value;
            }

            return results;
        }

        /// <summary>The import check of one package; its time limit is <c>PythonImportProbeTimeout</c> (heavy packages must not be reported as missing because the check timed out).</summary>
        private async Task<ModuleInstallState> ProbeModuleAsync(string importName, CancellationToken ct)
        {
            var batch = await ProbeModulesAsync(new[] { importName }, ct);
            return batch.TryGetValue(importName, out var state) ? state : ModuleInstallState.Failed;
        }

        public void Run(Action<PyModule> action)
        {
            EnsureInitialized();
            using (Py.GIL())
            {
                using (var scope = Py.CreateScope())
                {
                    action(scope);
                }
            }
        }

        public T Run<T>(Func<PyModule, T> func)
        {
            EnsureInitialized();
            using (Py.GIL())
            {
                using (var scope = Py.CreateScope())
                {
                    return func(scope);
                }
            }
        }

        public async Task RunAsync(Action<PyModule> action, System.Threading.CancellationToken cancellationToken = default)
        {
            EnsureInitialized();
            await Task.Run(() =>
            {
                using (Py.GIL())
                {
                    using (var scope = Py.CreateScope())
                    {
                        action(scope);
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }

        public async Task<T> RunAsync<T>(Func<PyModule, T> func, System.Threading.CancellationToken cancellationToken = default)
        {
            EnsureInitialized();
            return await Task.Run(() =>
            {
                using (Py.GIL())
                {
                    using (var scope = Py.CreateScope())
                    {
                        return func(scope);
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }

        private void EnsureInitialized()
        {
            if (!_isInitialized)
            {
                throw new InvalidOperationException("PythonService is not initialized. Call InitializeAsync() first.");
            }
        }

        public async ValueTask DisposeAsync()
        {
            PythonProcessManager? manager;
            lock (_managerSync)
            {
                _closing = true;
                manager = _manager.IsValueCreated ? _manager.Value : null;
            }
            if (manager != null) await manager.DisposeAsync().ConfigureAwait(false);
        }
    }
}
