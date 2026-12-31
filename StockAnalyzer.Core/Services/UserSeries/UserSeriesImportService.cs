using System.Data.Common;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.HistoryCorrection;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>
/// Stores user time series. One import is: validate and plan (no file touched), build the new daily file next to the old one and verify it, replace the daily file (the point of no
/// return), write the weekly and monthly files, write the metadata, update the registry.
/// <para>
/// Locks: the service takes exactly two <see cref="SerializedPathGate"/> gates, the registry file and then the daily file of the symbol. It never takes the gate of the metadata file
/// (<c>SaveMetadataAsync</c> takes it itself, and the gate is not re-entrant) and it never calls a method that takes a gate it already holds. The DuckDB lock is taken only around the
/// SQL sections of this class, one at a time, and released before <c>GenerateForSymbolAsync</c> or <c>SaveMetadataAsync</c> run (they take it themselves; it is not re-entrant either).
/// </para>
/// </summary>
public sealed class UserSeriesImportService : IUserSeriesImportService
{
    private const string ReadOnlyOperation = "UserSeriesImport";
    private const string DeleteOperation = "UserSeriesDelete";
    private const string IncomingSuffix = "incoming.tmp";
    private const string ResultSuffix = "result.tmp";
    private const string BackupSuffix = "bak";

    private readonly ParquetMarketDataProvider _provider;
    private readonly ITimeFrameParquetGenerator _generator;
    private readonly IUserSeriesMergeEngine _engine;
    private readonly IUserSeriesImportParser _parser;
    private readonly IUserSeriesRegistry _registry;
    private readonly DuckDBConnectionManager _db;
    private readonly MarketDataSettings _settings;
    private readonly ITimeFrameManager? _timeFrames;
    private readonly IMarketBreadthSeriesProvider? _breadth;
    private readonly IDataStorageState? _storage;
    private readonly TimeProvider _time;
    private readonly ILogger<UserSeriesImportService> _logger;
    private readonly IOhlcQuarantineStore? _quarantineStore;
    private readonly StorageBrokerOptions? _brokerOptions;
    private readonly StorageAuthorityDetector? _authorityDetector;
    private readonly IStorageBrokerClient? _storageBrokerClient;

    public UserSeriesImportService(
        IMarketDataProvider provider,
        ITimeFrameParquetGenerator generator,
        IUserSeriesMergeEngine engine,
        IUserSeriesImportParser parser,
        IUserSeriesRegistry registry,
        DuckDBConnectionManager dbManager,
        IOptions<MarketDataSettings> settings,
        ITimeFrameManager? timeFrameManager = null,
        IMarketBreadthSeriesProvider? marketBreadthSeriesProvider = null,
        IDataStorageState? dataStorageState = null,
        TimeProvider? timeProvider = null,
        ILogger<UserSeriesImportService>? logger = null,
        IOhlcQuarantineStore? quarantineStore = null,
        IOptions<StorageBrokerOptions>? brokerOptions = null,
        StorageAuthorityDetector? authorityDetector = null,
        IStorageBrokerClient? storageBrokerClient = null)
    {
        // The import writes the Parquet files and reads stored metadata through members only the Parquet provider has; the dependency is checked here, where it is used.
        _provider = (provider ?? throw new ArgumentNullException(nameof(provider))) as ParquetMarketDataProvider
            ?? throw new ArgumentException("The user time-series import needs the Parquet market-data provider.", nameof(provider));
        _generator = generator ?? throw new ArgumentNullException(nameof(generator));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _db = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        _settings = settings?.Value ?? new MarketDataSettings();
        _timeFrames = timeFrameManager;
        _breadth = marketBreadthSeriesProvider;
        _storage = dataStorageState;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<UserSeriesImportService>.Instance;
        _quarantineStore = quarantineStore;
        _brokerOptions = brokerOptions?.Value;
        _authorityDetector = authorityDetector;
        _storageBrokerClient = storageBrokerClient;
    }

    private StorageAuthorityDetection DetectAuthority()
    {
        if (_brokerOptions is null && _authorityDetector is null && _storageBrokerClient is null)
        {
            return new StorageAuthorityDetection(StorageAuthorityMode.Unmigrated, false, null, null);
        }

        string dailyDir = PathDiscovery.ResolveDataPathWithoutCreating(_settings.DailyDataPath, MarketDataSettings.DefaultDailyDataPath);
        string fullDaily = Path.GetFullPath(dailyDir);
        string dataRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fullDaily)) ?? fullDaily;
        return (_authorityDetector ?? new StorageAuthorityDetector()).Detect(dataRoot, _brokerOptions ?? new StorageBrokerOptions(), _storage);
    }

    // ---- preview ------------------------------------------------------------------------------------------------------------------------

    public async Task<UserSeriesImportPlan> PreviewAsync(UserSeriesImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<UserSeriesRegistryEntry> entries;
        try
        {
            entries = await _registry.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UserSeriesRegistryUnreadableException ex)
        {
            return ToPlan(Refused(string.Empty, UserSeriesErrorCode.RegistryUnreadable, ex.Message));
        }

        return ToPlan(await BuildPlanAsync(request, entries, cancellationToken).ConfigureAwait(false));
    }

    // ---- import -------------------------------------------------------------------------------------------------------------------------

    public async Task<UserSeriesImportResult> ImportAsync(UserSeriesImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StorageAuthorityDetection authority = DetectAuthority();
        if (authority.Mode == StorageAuthorityMode.ManagedUnavailable)
        {
            return ToResult(Refused(string.Empty, UserSeriesErrorCode.RegistryUnreadable, "AuthorityUnavailable: managed storage broker is unavailable."));
        }

        if (authority.Mode == StorageAuthorityMode.Unmigrated)
        {
            DataStorageGuard.ThrowIfReadOnly(_storage, ReadOnlyOperation);
        }
        cancellationToken.ThrowIfCancellationRequested();

        if (authority.Mode == StorageAuthorityMode.ManagedAvailable)
        {
            return await ImportManagedAsync(request, authority, cancellationToken).ConfigureAwait(false);
        }

        using (await SerializedPathGate.AcquireAsync(_registry.FilePath, cancellationToken).ConfigureAwait(false))
        {
            IReadOnlyList<UserSeriesRegistryEntry> entries;
            try
            {
                entries = await _registry.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (UserSeriesRegistryUnreadableException ex)
            {
                return ToResult(Refused(string.Empty, UserSeriesErrorCode.RegistryUnreadable, ex.Message));
            }

            // The symbol decides the daily file, so it is checked before the file gate is taken.
            if (!UserSeriesSymbolPolicy.TryNormalize(request.SymbolInput, out string symbol))
            {
                return ToResult(Refused(string.Empty, UserSeriesErrorCode.SymbolInvalid, SymbolDetail(request.SymbolInput)));
            }

            string d1Path = DailyPath(symbol);
            using (await SerializedPathGate.AcquireAsync(d1Path, cancellationToken).ConfigureAwait(false))
            {
                PlanCore plan = await BuildPlanAsync(request, entries, cancellationToken).ConfigureAwait(false);
                if (!plan.CanApply)
                {
                    return ToResult(plan);
                }

                if (request.ExpectedFingerprint is not null && request.ExpectedFingerprint != plan.Fingerprint)
                {
                    return ToResult(Refused(
                        symbol,
                        UserSeriesErrorCode.ExistingSeriesChanged,
                        "The stored series changed after the preview was made; preview it again.",
                        plan.Fingerprint));
                }

                return await CommitAsync(request, plan, entries, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<UserSeriesImportResult> CommitAsync(
        UserSeriesImportRequest request,
        PlanCore plan,
        IReadOnlyList<UserSeriesRegistryEntry> entries,
        CancellationToken cancellationToken)
    {
        string symbol = plan.Symbol;
        string d1Path = plan.D1Path;
        UserSeriesMergeResult merge = plan.Merge!;
        IReadOnlyList<CandleData> merged = merge.Bars;
        string suffix = Guid.NewGuid().ToString("N");
        string incomingPath = $"{d1Path}.{suffix}.{IncomingSuffix}";
        string resultPath = $"{d1Path}.{suffix}.{ResultSuffix}";
        string backupPath = $"{d1Path}.{suffix}.{BackupSuffix}";
        bool pastNoReturn = false;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(d1Path)!);

            // Build the new daily file next to the old one and check it. Nothing the application reads has changed up to the replace below.
            string builtPath;
            try
            {
                builtPath = await BuildResultFileAsync(request, plan, incomingPath, resultPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "The daily file of {Symbol} could not be built.", symbol);
                return ToResult(Refused(symbol, UserSeriesErrorCode.WriteVerifyFailed, $"The new daily file could not be written: {ex.Message}", plan.Fingerprint, merge.Preview));
            }

            if (!await VerifyResultFileAsync(builtPath, merged, cancellationToken).ConfigureAwait(false))
            {
                return ToResult(Refused(symbol, UserSeriesErrorCode.WriteVerifyFailed, "The new daily file did not match what was meant to be written; nothing was changed.", plan.Fingerprint, merge.Preview));
            }

            cancellationToken.ThrowIfCancellationRequested();

            // ---- point of no return: from here on the import runs to its end whatever the caller does ----
            pastNoReturn = true;
            bool hadDaily = File.Exists(d1Path);
            if (hadDaily)
            {
                File.Copy(d1Path, backupPath, overwrite: true);
            }

            TimeFrameParquetGenerator.AtomicReplaceWithRetry(builtPath, d1Path);

            bool timeFramesWritten;
            try
            {
                timeFramesWritten = await _generator.GenerateForSymbolAsync(symbol, merged, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The weekly and monthly files of {Symbol} could not be generated.", symbol);
                timeFramesWritten = false;
            }

            if (!timeFramesWritten)
            {
                RollBack(symbol, d1Path, backupPath, hadDaily);
                InvalidateCaches(symbol);
                return ToResult(new PlanCore(symbol, d1Path, plan.Existing, plan.Fingerprint, merge,
                    new[] { UserSeriesErrorCode.TimeframeGenerationFailed },
                    new[] { new UserSeriesRowError(0, UserSeriesErrorCode.TimeframeGenerationFailed, "The weekly and monthly files could not be written; the daily file was put back as it was.") }),
                    UserSeriesImportStatus.RolledBack);
            }

            UserSeriesImportStatus status = UserSeriesImportStatus.Succeeded;
            var errors = new List<UserSeriesRowError>();
            var codes = new List<UserSeriesErrorCode>();

            if (request.Metadata is { IsEmpty: false } metadata)
            {
                UserSeriesMetadataSaveResult saved = await SaveMetadataCoreAsync(symbol, metadata).ConfigureAwait(false);
                if (!saved.Succeeded)
                {
                    status = UserSeriesImportStatus.SucceededMetadataFailed;
                    codes.Add(saved.ErrorCode ?? UserSeriesErrorCode.MetadataWriteFailed);
                    errors.Add(new UserSeriesRowError(0, saved.ErrorCode ?? UserSeriesErrorCode.MetadataWriteFailed, saved.Detail));
                }
            }

            try
            {
                await _registry.SaveEntriesAsync(UpdatedEntries(entries, symbol, merged, request.ProvisionalDates), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The user-series registry could not be updated for {Symbol}.", symbol);
                if (status == UserSeriesImportStatus.Succeeded)
                {
                    status = UserSeriesImportStatus.SucceededRegistryFailed;
                }

                codes.Add(UserSeriesErrorCode.RegistryUnreadable);
                errors.Add(new UserSeriesRowError(0, UserSeriesErrorCode.RegistryUnreadable, $"The registry could not be updated: {ex.Message}"));
            }

            InvalidateCaches(symbol);
            if (_quarantineStore is not null)
            {
                await _quarantineStore.ClearQuarantineAsync(symbol, CancellationToken.None).ConfigureAwait(false);
            }
            return ToResult(new PlanCore(symbol, d1Path, plan.Existing, plan.Fingerprint, merge, codes, errors), status);
        }
        finally
        {
            BestEffortFile.TryDelete(incomingPath);
            BestEffortFile.TryDelete(resultPath);
            BestEffortFile.TryDelete(backupPath);
            if (!pastNoReturn)
            {
                _logger.LogDebug("User-series import of {Symbol} ended before the daily file was replaced.", symbol);
            }
        }
    }

    private async Task<UserSeriesImportResult> ImportManagedAsync(
        UserSeriesImportRequest request,
        StorageAuthorityDetection authority,
        CancellationToken cancellationToken)
    {
        if (_storageBrokerClient is null)
        {
            return ToResult(Refused(string.Empty, UserSeriesErrorCode.RegistryUnreadable, "AuthorityUnavailable: storage broker client is not configured."));
        }

        IReadOnlyList<UserSeriesRegistryEntry> entries;
        try
        {
            entries = await _registry.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UserSeriesRegistryUnreadableException ex)
        {
            return ToResult(Refused(string.Empty, UserSeriesErrorCode.RegistryUnreadable, ex.Message));
        }

        if (!UserSeriesSymbolPolicy.TryNormalize(request.SymbolInput, out string symbol))
        {
            return ToResult(Refused(string.Empty, UserSeriesErrorCode.SymbolInvalid, SymbolDetail(request.SymbolInput)));
        }

        PlanCore plan = await BuildPlanAsync(request, entries, cancellationToken).ConfigureAwait(false);
        if (!plan.CanApply)
        {
            return ToResult(plan);
        }

        if (request.ExpectedFingerprint is not null && request.ExpectedFingerprint != plan.Fingerprint)
        {
            return ToResult(Refused(
                symbol,
                UserSeriesErrorCode.ExistingSeriesChanged,
                "The stored series changed after the preview was made; preview it again.",
                plan.Fingerprint));
        }

        string tempStageDir = Path.Combine(Path.GetTempPath(), "sa_us_broker_stage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempStageDir);
        string incomingPath = Path.Combine(tempStageDir, $"{symbol}.{IncomingSuffix}");
        string resultPath = Path.Combine(tempStageDir, $"{symbol}.{ResultSuffix}");
        try
        {
            string builtPath = await BuildResultFileAsync(request, plan, incomingPath, resultPath, cancellationToken).ConfigureAwait(false);
            if (!await VerifyResultFileAsync(builtPath, plan.Merge!.Bars, cancellationToken).ConfigureAwait(false))
            {
                return ToResult(Refused(symbol, UserSeriesErrorCode.WriteVerifyFailed, "The staged daily file failed verification.", plan.Fingerprint, plan.Merge.Preview));
            }

            string payloadJson = System.Text.Encoding.UTF8.GetString(
                StorageBrokerWireCodec.Serialize(new UserSeriesBrokerPayload(request.ProvisionalDates, request.Metadata)));

            StorageBrokerTransactionResult tx = await _storageBrokerClient.ExecuteClassBOperationAsync(
                new StorageBrokerClassBRequest(
                    StorageBrokerOperationKind.UserSeriesImport,
                    authority.LogicalRootId ?? _brokerOptions?.LogicalRootId ?? "default",
                    symbol,
                    Guid.NewGuid().ToString("N"),
                    StagedCandidatePath: builtPath,
                    MetadataJson: payloadJson),
                cancellationToken).ConfigureAwait(false);

            if (!tx.Success)
            {
                UserSeriesErrorCode errCode = tx.ErrorCode is StorageBrokerErrorCode.Busy or StorageBrokerErrorCode.SourceChanged
                    ? UserSeriesErrorCode.ExistingSeriesChanged
                    : UserSeriesErrorCode.RegistryUnreadable;
                string detail = tx.ErrorCode == StorageBrokerErrorCode.AuthorityUnavailable
                    ? $"AuthorityUnavailable: {tx.Message ?? tx.ErrorCode.ToString()}"
                    : tx.Message ?? tx.ErrorCode.ToString();
                return ToResult(Refused(symbol, errCode, detail, plan.Fingerprint, plan.Merge.Preview));
            }

            InvalidateCaches(symbol);
            return ToResult(new PlanCore(symbol, plan.D1Path, plan.Existing, plan.Fingerprint, plan.Merge,
                Array.Empty<UserSeriesErrorCode>(), Array.Empty<UserSeriesRowError>()), UserSeriesImportStatus.Succeeded);
        }
        finally
        {
            try { if (Directory.Exists(tempStageDir)) Directory.Delete(tempStageDir, recursive: true); } catch { }
        }
    }

    /// <summary>Writes the incoming bars and, for an existing series, the spliced result. Returns the path of the file that holds the whole new series.</summary>
    private async Task<string> BuildResultFileAsync(UserSeriesImportRequest request, PlanCore plan, string incomingPath, string resultPath, CancellationToken cancellationToken)
    {
        IReadOnlyList<CandleData> incoming = IncomingBlock(request, plan);
        UserSeriesMergePreview preview = plan.Merge!.Preview;

        using (await _db.AcquireLockAsync("UserSeriesImport_Write", cancellationToken).ConfigureAwait(false))
        {
            DbConnection connection = Connection();
            await TimeFrameParquetGenerator.WriteTimeFrameParquetAsync(connection, incoming, TimeFrame.D1, incomingPath, cancellationToken).ConfigureAwait(false);
            if (plan.Existing.Count == 0)
            {
                return incomingPath;
            }

            DateTime? shiftFrom = preview.ShiftDeltaDays > 0 && preview.ResolvedIndex is { } k && k < plan.Existing.Count
                ? plan.Existing[k].Timestamp.Date
                : null;
            bool drop = preview.ResolvedIndex is null && request.InsertOptions.Conflict == UserSeriesConflictPolicy.OverwriteExisting;
            await UserSeriesParquetSplice.WriteResultAsync(
                connection,
                new UserSeriesParquetSplice.SplicePlan(plan.D1Path, incomingPath, resultPath, shiftFrom, preview.ShiftDeltaDays, drop),
                cancellationToken).ConfigureAwait(false);
            return resultPath;
        }
    }

    private async Task<bool> VerifyResultFileAsync(string path, IReadOnlyList<CandleData> expected, CancellationToken cancellationToken)
    {
        try
        {
            using (await _db.AcquireLockAsync("UserSeriesImport_Verify", cancellationToken).ConfigureAwait(false))
            {
                DbConnection connection = Connection();
                return await UserSeriesParquetSplice.HasDailySchemaAsync(connection, path, cancellationToken).ConfigureAwait(false)
                    && await TimeFrameParquetGenerator.VerifyWrittenBarsAsync(connection, path, expected, TimeFrame.D1, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The new daily file could not be read back.");
            return false;
        }
    }

    /// <summary>
    /// The bars that come from the incoming file and are in the result, in date order: the whole result for a new series, the block between the neighbours for a position mode,
    /// and for a merge by date the incoming bars without those the stored series keeps (the skip policy).
    /// </summary>
    private static IReadOnlyList<CandleData> IncomingBlock(UserSeriesImportRequest request, PlanCore plan)
    {
        UserSeriesMergeResult merge = plan.Merge!;
        if (plan.Existing.Count == 0)
        {
            return merge.Bars;
        }

        UserSeriesMergePreview preview = merge.Preview;
        if (preview.ResolvedIndex is not null)
        {
            return merge.Bars.Skip(preview.FirstIncomingResultIndex).Take(preview.LastIncomingResultIndex - preview.FirstIncomingResultIndex + 1).ToArray();
        }

        IEnumerable<CandleData> incoming = request.Bars;
        if (request.InsertOptions.Conflict == UserSeriesConflictPolicy.SkipIncoming)
        {
            var stored = new HashSet<DateTime>(plan.Existing.Select(bar => bar.Timestamp.Date));
            incoming = incoming.Where(bar => !stored.Contains(bar.Timestamp.Date));
        }

        return incoming.OrderBy(bar => bar.Timestamp.Date).ToArray();
    }

    /// <summary>
    /// Puts the daily file back. The weekly and monthly files are not touched: <c>GenerateForSymbolAsync</c> replaces them as a pair and restores the weekly file itself when the
    /// monthly one fails, so after a failure they are still the old ones (writing them again from the stored bars would give different floats than the old import wrote).
    /// </summary>
    private void RollBack(string symbol, string d1Path, string backupPath, bool hadDaily)
    {
        try
        {
            if (hadDaily && File.Exists(backupPath))
            {
                TimeFrameParquetGenerator.AtomicReplaceWithRetry(backupPath, d1Path);
            }
            else
            {
                BestEffortFile.TryDelete(d1Path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The daily file of {Symbol} could not be put back after a failed import.", symbol);
        }
    }

    private IReadOnlyList<UserSeriesRegistryEntry> UpdatedEntries(IReadOnlyList<UserSeriesRegistryEntry> entries, string symbol, IReadOnlyList<CandleData> merged, bool provisionalDates = false)
    {
        DateTime now = _time.GetUtcNow().UtcDateTime;
        UserSeriesRegistryEntry? current = entries.FirstOrDefault(entry => string.Equals(entry.Symbol, symbol, StringComparison.Ordinal));
        var entry = new UserSeriesRegistryEntry(
            symbol,
            current?.CreatedUtc ?? now,
            now,
            merged.Count,
            DateOnly.FromDateTime(merged[0].Timestamp),
            DateOnly.FromDateTime(merged[^1].Timestamp),
            (current?.ProvisionalDates ?? false) || provisionalDates);
        return entries.Where(other => !string.Equals(other.Symbol, symbol, StringComparison.Ordinal)).Append(entry).ToArray();
    }

    private void InvalidateCaches(string symbol)
    {
        _provider.InvalidateMetadataCache(symbol);
        _timeFrames?.InvalidateCache(symbol);
        _breadth?.ClearCache();
    }

    // ---- delete -------------------------------------------------------------------------------------------------------------------------

    public async Task<UserSeriesDeleteResult> DeleteSeriesAsync(string symbolInput, CancellationToken cancellationToken = default)
    {
        StorageAuthorityDetection authority = DetectAuthority();
        if (authority.Mode == StorageAuthorityMode.ManagedUnavailable)
        {
            return DeleteRefused(string.Empty, UserSeriesErrorCode.RegistryUnreadable, "AuthorityUnavailable: managed storage broker is unavailable.");
        }

        if (authority.Mode == StorageAuthorityMode.Unmigrated)
        {
            DataStorageGuard.ThrowIfReadOnly(_storage, DeleteOperation);
        }
        cancellationToken.ThrowIfCancellationRequested();

        if (!UserSeriesSymbolPolicy.TryNormalize(symbolInput, out string symbol))
        {
            return DeleteRefused(string.Empty, UserSeriesErrorCode.SymbolInvalid, SymbolDetail(symbolInput));
        }

        if (authority.Mode == StorageAuthorityMode.ManagedAvailable)
        {
            if (_storageBrokerClient is null)
            {
                return DeleteRefused(symbol, UserSeriesErrorCode.RegistryUnreadable, "AuthorityUnavailable: storage broker client is not configured.");
            }

            StorageBrokerTransactionResult tx = await _storageBrokerClient.ExecuteClassBOperationAsync(
                new StorageBrokerClassBRequest(
                    StorageBrokerOperationKind.UserSeriesDelete,
                    authority.LogicalRootId ?? _brokerOptions?.LogicalRootId ?? "default",
                    symbol,
                    Guid.NewGuid().ToString("N")),
                cancellationToken).ConfigureAwait(false);

            if (!tx.Success)
            {
                UserSeriesErrorCode code = tx.ErrorCode == StorageBrokerErrorCode.ValidationFailed
                    ? UserSeriesErrorCode.NotUserOwnedSeries
                    : UserSeriesErrorCode.RegistryUnreadable;
                string detail = tx.ErrorCode == StorageBrokerErrorCode.AuthorityUnavailable
                    ? $"AuthorityUnavailable: {tx.Message ?? tx.ErrorCode.ToString()}"
                    : tx.Message ?? tx.ErrorCode.ToString();
                return DeleteRefused(symbol, code, detail);
            }

            InvalidateCaches(symbol);
            return new UserSeriesDeleteResult(symbol, UserSeriesDeleteStatus.Deleted, null, string.Empty, Array.Empty<string>());
        }

        // Same two gates and the same order as an import: the registry file, then the daily file.
        using (await SerializedPathGate.AcquireAsync(_registry.FilePath, cancellationToken).ConfigureAwait(false))
        {
            IReadOnlyList<UserSeriesRegistryEntry> entries;
            try
            {
                entries = await _registry.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (UserSeriesRegistryUnreadableException ex)
            {
                return DeleteRefused(symbol, UserSeriesErrorCode.RegistryUnreadable, ex.Message);
            }

            if (!entries.Any(entry => string.Equals(entry.Symbol, symbol, StringComparison.Ordinal)))
            {
                return DeleteRefused(symbol, UserSeriesErrorCode.NotUserOwnedSeries, $"'{symbol}' is not a registered user series; nothing was deleted.");
            }

            string d1Path = DailyPath(symbol);
            using (await SerializedPathGate.AcquireAsync(d1Path, cancellationToken).ConfigureAwait(false))
            {
                // The registry goes first: when it cannot be written nothing has changed, and when a file cannot be deleted afterwards the reserved prefix still protects it.
                try
                {
                    await _registry.SaveEntriesAsync(
                        entries.Where(entry => !string.Equals(entry.Symbol, symbol, StringComparison.Ordinal)).ToArray(),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "The user-series registry could not be written; {Symbol} was not deleted.", symbol);
                    return DeleteRefused(symbol, UserSeriesErrorCode.RegistryUnreadable, $"The registry could not be updated, so nothing was deleted: {ex.Message}");
                }

                // ---- point of no return: the series is no longer registered, so the files are deleted whatever the caller does ----
                var leftovers = new List<string>();
                foreach (string path in new[] { d1Path, TimeFramePath(MarketDataSettings.DefaultWeeklyDataPath, _settings.WeeklyDataPath, symbol), TimeFramePath(MarketDataSettings.DefaultMonthlyDataPath, _settings.MonthlyDataPath, symbol) })
                {
                    BestEffortFile.TryDelete(path);
                    if (File.Exists(path))
                    {
                        leftovers.Add(path);
                    }
                }

                if (!await _provider.DeleteStoredMetadataAsync(symbol).ConfigureAwait(false))
                {
                    leftovers.Add($"{symbol}{ReinforcementLearning.RlLocalParquetReader.MetadataFileSuffix}");
                }

                InvalidateCaches(symbol);
                if (_quarantineStore is not null)
                {
                    await _quarantineStore.ClearQuarantineAsync(symbol, CancellationToken.None).ConfigureAwait(false);
                }
                if (leftovers.Count > 0)
                {
                    _logger.LogWarning("{Symbol} was removed from the registry but {Count} file(s) could not be deleted.", symbol, leftovers.Count);
                    return new UserSeriesDeleteResult(
                        symbol,
                        UserSeriesDeleteStatus.DeletedWithLeftovers,
                        null,
                        "The series is deleted, but some files could not be removed; import the same name again as a new series to replace them.",
                        leftovers.Select(Path.GetFileName).Select(name => name ?? string.Empty).ToArray());
                }

                return new UserSeriesDeleteResult(symbol, UserSeriesDeleteStatus.Deleted, null, string.Empty, Array.Empty<string>());
            }
        }
    }

    private static UserSeriesDeleteResult DeleteRefused(string symbol, UserSeriesErrorCode code, string detail) =>
        new(symbol, UserSeriesDeleteStatus.Rejected, code, detail, Array.Empty<string>());

    // ---- metadata -----------------------------------------------------------------------------------------------------------------------

    public async Task<UserSeriesMetadataSaveResult> SaveMetadataAsync(string symbolInput, UserSeriesMetadataInput metadata, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        StorageAuthorityDetection authority = DetectAuthority();
        if (authority.Mode == StorageAuthorityMode.ManagedUnavailable)
        {
            return new UserSeriesMetadataSaveResult(false, UserSeriesErrorCode.MetadataWriteFailed, "AuthorityUnavailable: managed storage broker is unavailable.");
        }

        if (authority.Mode == StorageAuthorityMode.Unmigrated)
        {
            DataStorageGuard.ThrowIfReadOnly(_storage, ReadOnlyOperation);
        }
        cancellationToken.ThrowIfCancellationRequested();

        if (!UserSeriesSymbolPolicy.TryNormalize(symbolInput, out string symbol))
        {
            return new UserSeriesMetadataSaveResult(false, UserSeriesErrorCode.SymbolInvalid, SymbolDetail(symbolInput));
        }

        IReadOnlyList<UserSeriesFieldError> fieldErrors = _parser.ValidateMetadata(metadata);
        if (fieldErrors.Count > 0)
        {
            return new UserSeriesMetadataSaveResult(false, UserSeriesErrorCode.MetadataFieldInvalid, $"{fieldErrors[0].Field}: {fieldErrors[0].Detail}");
        }

        if (authority.Mode == StorageAuthorityMode.ManagedAvailable)
        {
            if (_storageBrokerClient is null)
            {
                return new UserSeriesMetadataSaveResult(false, UserSeriesErrorCode.MetadataWriteFailed, "AuthorityUnavailable: storage broker client is not configured.");
            }

            string payloadJson = System.Text.Encoding.UTF8.GetString(StorageBrokerWireCodec.Serialize(metadata));
            StorageBrokerTransactionResult tx = await _storageBrokerClient.ExecuteClassBOperationAsync(
                new StorageBrokerClassBRequest(
                    StorageBrokerOperationKind.UserMetadata,
                    authority.LogicalRootId ?? _brokerOptions?.LogicalRootId ?? "default",
                    symbol,
                    Guid.NewGuid().ToString("N"),
                    MetadataJson: payloadJson),
                cancellationToken).ConfigureAwait(false);

            if (!tx.Success)
            {
                UserSeriesErrorCode code = tx.ErrorCode == StorageBrokerErrorCode.ValidationFailed
                    ? UserSeriesErrorCode.NotUserOwnedSeries
                    : UserSeriesErrorCode.MetadataWriteFailed;
                string detail = tx.ErrorCode == StorageBrokerErrorCode.AuthorityUnavailable
                    ? $"AuthorityUnavailable: {tx.Message ?? tx.ErrorCode.ToString()}"
                    : tx.Message ?? tx.ErrorCode.ToString();
                return new UserSeriesMetadataSaveResult(false, code, detail);
            }

            _provider.InvalidateMetadataCache(symbol);
            return new UserSeriesMetadataSaveResult(true, null, string.Empty);
        }

        try
        {
            IReadOnlyList<string> registered = await _registry.GetSymbolsAsync(cancellationToken).ConfigureAwait(false);
            if (!registered.Contains(symbol, StringComparer.Ordinal))
            {
                return new UserSeriesMetadataSaveResult(false, UserSeriesErrorCode.NotUserOwnedSeries, $"'{symbol}' is not a registered user series.");
            }
        }
        catch (UserSeriesRegistryUnreadableException ex)
        {
            return new UserSeriesMetadataSaveResult(false, UserSeriesErrorCode.RegistryUnreadable, ex.Message);
        }

        UserSeriesMetadataSaveResult result = await SaveMetadataCoreAsync(symbol, metadata).ConfigureAwait(false);
        if (result.Succeeded)
        {
            _provider.InvalidateMetadataCache(symbol);
        }

        return result;
    }

    /// <summary>
    /// Merges the fields that are set into the stored metadata (a field that is null keeps its value), writes it with the existing <c>SaveMetadataAsync</c> (which logs and swallows a
    /// failure) and reads it back from the file to know whether it was written.
    /// </summary>
    private async Task<UserSeriesMetadataSaveResult> SaveMetadataCoreAsync(string symbol, UserSeriesMetadataInput input)
    {
        try
        {
            MetadataDiskLoad stored = await _provider.TryLoadStoredMetadataAsync(symbol).ConfigureAwait(false);
            if (stored.ReadFailed)
            {
                return new UserSeriesMetadataSaveResult(false, UserSeriesErrorCode.MetadataWriteFailed, "The stored metadata could not be read, so it was not overwritten.");
            }

            // A stored record without a name is read as "no stored data", so the series gets its symbol as the name.
            TickerMetadata baseline = stored.Meta;
            if (string.IsNullOrEmpty(baseline.ShortName))
            {
                baseline = baseline with { ShortName = symbol };
            }

            if (string.IsNullOrEmpty(baseline.LongName))
            {
                baseline = baseline with { LongName = baseline.ShortName };
            }

            TickerMetadata merged = baseline with
            {
                ShortName = input.ShortName ?? baseline.ShortName,
                LongName = input.LongName ?? baseline.LongName,
                Region = input.Region ?? baseline.Region,
                Sector = input.Sector ?? baseline.Sector,
                Industry = input.Industry ?? baseline.Industry,
                Currency = input.Currency ?? baseline.Currency,
                Tag = input.Tag ?? baseline.Tag,
                Notes = input.Notes ?? baseline.Notes,
                Reminder = input.Reminder ?? baseline.Reminder,
                MetadataLastUpdated = _time.GetUtcNow().UtcDateTime,
            };

            await _provider.SaveMetadataAsync(symbol, merged).ConfigureAwait(false);

            MetadataDiskLoad check = await _provider.TryLoadStoredMetadataAsync(symbol).ConfigureAwait(false);
            string? mismatch = check.ReadFailed ? "the file could not be read back" : FirstMismatch(check.Meta, input);
            return mismatch is null
                ? new UserSeriesMetadataSaveResult(true, null, string.Empty)
                : new UserSeriesMetadataSaveResult(false, UserSeriesErrorCode.MetadataWriteFailed, $"The metadata was not stored: {mismatch}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The metadata of {Symbol} could not be written.", symbol);
            return new UserSeriesMetadataSaveResult(false, UserSeriesErrorCode.MetadataWriteFailed, $"The metadata could not be written: {ex.Message}");
        }
    }

    private static string? FirstMismatch(TickerMetadata stored, UserSeriesMetadataInput input)
    {
        (string Name, string? Wanted, string? Found)[] fields =
        {
            (nameof(input.ShortName), input.ShortName, stored.ShortName),
            (nameof(input.LongName), input.LongName, stored.LongName),
            (nameof(input.Region), input.Region, stored.Region),
            (nameof(input.Sector), input.Sector, stored.Sector),
            (nameof(input.Industry), input.Industry, stored.Industry),
            (nameof(input.Currency), input.Currency, stored.Currency),
            (nameof(input.Tag), input.Tag, stored.Tag),
            (nameof(input.Notes), input.Notes, stored.Notes),
            (nameof(input.Reminder), input.Reminder, stored.Reminder),
        };
        foreach ((string name, string? wanted, string? found) in fields)
        {
            if (wanted is not null && !string.Equals(wanted, found, StringComparison.Ordinal))
            {
                return $"{name} reads back as a different value";
            }
        }

        return null;
    }

    // ---- planning -----------------------------------------------------------------------------------------------------------------------

    /// <summary>Everything the preview and the commit share. Reads files; never writes one.</summary>
    private async Task<PlanCore> BuildPlanAsync(UserSeriesImportRequest request, IReadOnlyList<UserSeriesRegistryEntry> entries, CancellationToken cancellationToken)
    {
        if (!UserSeriesSymbolPolicy.TryNormalize(request.SymbolInput, out string symbol))
        {
            return Refused(string.Empty, UserSeriesErrorCode.SymbolInvalid, SymbolDetail(request.SymbolInput));
        }

        IReadOnlyList<UserSeriesRowError> barErrors = CheckIncomingBars(request.Bars);
        if (barErrors.Count > 0)
        {
            return Refused(symbol, barErrors);
        }

        if (request.Metadata is not null)
        {
            IReadOnlyList<UserSeriesFieldError> fieldErrors = _parser.ValidateMetadata(request.Metadata);
            if (fieldErrors.Count > 0)
            {
                return Refused(symbol, fieldErrors.Select(error => new UserSeriesRowError(0, error.Code, $"{error.Field}: {error.Detail}")).ToArray());
            }
        }

        string d1Path = DailyPath(symbol);
        bool registered = entries.Any(entry => string.Equals(entry.Symbol, symbol, StringComparison.Ordinal));
        IReadOnlyList<CandleData> existing;
        ExistingSeriesFingerprint fingerprint;
        if (request.Mode == UserSeriesImportMode.NewSeries)
        {
            if (registered)
            {
                return Refused(symbol, UserSeriesErrorCode.SymbolExists, $"'{symbol}' is already a user series; add the bars to it instead.");
            }

            if (entries.Count >= UserSeriesImportLimits.MaxUserSeriesCount)
            {
                return Refused(symbol, UserSeriesErrorCode.UserSeriesLimit, $"At most {UserSeriesImportLimits.MaxUserSeriesCount} user series can be kept.");
            }

            if (await IsMarketSymbolAsync(symbol).ConfigureAwait(false))
            {
                return Refused(symbol, UserSeriesErrorCode.SymbolConflictMarketData, $"'{symbol}' is in the market ticker list.");
            }

            // A daily file of this reserved symbol that no registry entry owns is an orphan of an interrupted import: it is replaced, not merged.
            existing = Array.Empty<CandleData>();
            fingerprint = FileFingerprint(d1Path);
        }
        else
        {
            if (!registered)
            {
                return Refused(symbol, UserSeriesErrorCode.NotUserOwnedSeries, $"'{symbol}' is not a registered user series.");
            }

            FileInfo info = new(d1Path);
            if (!info.Exists)
            {
                return Refused(symbol, UserSeriesErrorCode.ExistingSeriesReadFailed, $"The daily file of '{symbol}' is missing.");
            }

            try
            {
                existing = await _provider.GetTickersDataAsync(symbol, TimeFrame.D1).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "The stored daily series of {Symbol} could not be read.", symbol);
                return Refused(symbol, UserSeriesErrorCode.ExistingSeriesReadFailed, $"The stored series of '{symbol}' could not be read: {ex.Message}");
            }

            if (existing.Count == 0)
            {
                return Refused(symbol, UserSeriesErrorCode.ExistingSeriesReadFailed, $"The stored series of '{symbol}' holds no bar.");
            }

            fingerprint = new ExistingSeriesFingerprint(true, info.Length, info.LastWriteTimeUtc.Ticks, existing.Count, existing[0].Timestamp.Date, existing[^1].Timestamp.Date);
        }

        UserSeriesMergeResult merge = _engine.Merge(existing, request.Bars, request.InsertOptions);
        UserSeriesMergePreview preview = merge.Preview;
        if (!preview.CanApply)
        {
            return new PlanCore(symbol, d1Path, existing, fingerprint, merge, preview.ErrorCodes, preview.Errors);
        }

        if (preview.InsertedCount == 0 && preview.OverwrittenCount == 0 && preview.ShiftedExistingCount == 0)
        {
            return new PlanCore(
                symbol, d1Path, existing, fingerprint, merge,
                new[] { UserSeriesErrorCode.NoValidRows },
                new[] { new UserSeriesRowError(0, UserSeriesErrorCode.NoValidRows, "Every incoming bar is skipped; the series would not change.") });
        }

        return new PlanCore(symbol, d1Path, existing, fingerprint, merge, Array.Empty<UserSeriesErrorCode>(), Array.Empty<UserSeriesRowError>());
    }

    /// <summary>The checks that hold for any caller of the service, not only for bars that came out of the parser.</summary>
    private static IReadOnlyList<UserSeriesRowError> CheckIncomingBars(IReadOnlyList<CandleData> bars)
    {
        var errors = new List<UserSeriesRowError>();
        if (bars is null || bars.Count == 0)
        {
            errors.Add(new UserSeriesRowError(0, UserSeriesErrorCode.NoValidRows, "There is no bar to import."));
            return errors;
        }

        if (bars.Count > UserSeriesImportLimits.MaxRowsPerImport)
        {
            errors.Add(new UserSeriesRowError(0, UserSeriesErrorCode.RowLimitExceeded, $"A file may hold at most {UserSeriesImportLimits.MaxRowsPerImport} rows."));
            return errors;
        }

        for (int i = 0; i < bars.Count && errors.Count < UserSeriesImportLimits.MaxReportedRowErrors; i++)
        {
            CandleData bar = bars[i];
            int position = i + 1;
            DateTime day = bar.Timestamp.Date;
            if (day < UserSeriesImportLimits.MinDate || day > UserSeriesImportLimits.MaxDate)
            {
                errors.Add(new UserSeriesRowError(position, UserSeriesErrorCode.DateOutOfRange, $"{UserSeriesCellParser.FormatDay(day)} is outside {UserSeriesCellParser.FormatDay(UserSeriesImportLimits.MinDate)} to {UserSeriesCellParser.FormatDay(UserSeriesImportLimits.MaxDate)}."));
            }
            else if (!CandleInvariant.IsValidBar(bar) || !IsStorable(bar))
            {
                errors.Add(new UserSeriesRowError(position, UserSeriesErrorCode.OhlcvInvariant, $"The bar of {UserSeriesCellParser.FormatDay(day)} is not a valid, storable bar."));
            }
        }

        return errors;
    }

    /// <summary>A price is stored as a 32-bit float: it must come out finite and above zero (a decimal in range always does; this is the check before the writer, which has none).</summary>
    private static bool IsStorable(CandleData bar) => IsStorable(bar.Open) && IsStorable(bar.High) && IsStorable(bar.Low) && IsStorable(bar.Close);

    private static bool IsStorable(decimal price)
    {
        float stored = (float)price;
        return float.IsFinite(stored) && stored > 0f;
    }

    private async Task<bool> IsMarketSymbolAsync(string symbol)
    {
        string? listPath = _provider.ResolvedTickerListPath;
        if (string.IsNullOrEmpty(listPath) || !File.Exists(listPath))
        {
            return false;
        }

        try
        {
            IReadOnlyList<string> market = await _provider.GetRegisteredTickersAsync().ConfigureAwait(false);
            return market.Contains(symbol, StringComparer.OrdinalIgnoreCase);
        }
        catch (DataUnavailableException ex)
        {
            // The reserved prefix keeps market symbols out of the user-series namespace; an unreadable list only loses this second check.
            _logger.LogWarning(ex, "The market ticker list could not be read; {Symbol} was not compared with it.", symbol);
            return false;
        }
    }

    private static ExistingSeriesFingerprint FileFingerprint(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new ExistingSeriesFingerprint(true, info.Length, info.LastWriteTimeUtc.Ticks, 0, null, null) : ExistingSeriesFingerprint.Absent;
    }

    private string DailyPath(string symbol) => TimeFramePath(MarketDataSettings.DefaultDailyDataPath, _settings.DailyDataPath, symbol);

    private static string TimeFramePath(string defaultFolder, string? configuredFolder, string symbol) =>
        Path.Combine(PathDiscovery.ResolveDataPathWithoutCreating(configuredFolder, defaultFolder, "*" + ParquetDataService.ParquetExtension), symbol + ParquetDataService.ParquetExtension);

    private DbConnection Connection() =>
        _db.GetConnection() as DbConnection ?? throw new InvalidOperationException("The DuckDB connection must be a DbConnection to support async operations.");

    // ---- results ------------------------------------------------------------------------------------------------------------------------

    private static string SymbolDetail(string? input) =>
        $"'{input}' is not a valid name: use 1 to {UserSeriesSymbolPolicy.MaxNameLength} letters, digits, '-' or '.' (the prefix {UserSeriesSymbolPolicy.ReservedPrefix} is added for you).";

    private static PlanCore Refused(string symbol, UserSeriesErrorCode code, string detail, ExistingSeriesFingerprint? fingerprint = null, UserSeriesMergePreview? preview = null) =>
        new(symbol, string.Empty, Array.Empty<CandleData>(), fingerprint ?? ExistingSeriesFingerprint.Absent,
            preview is null ? null : new UserSeriesMergeResult(preview, Array.Empty<CandleData>()),
            new[] { code }, new[] { new UserSeriesRowError(0, code, detail) });

    private static PlanCore Refused(string symbol, IReadOnlyList<UserSeriesRowError> errors) =>
        new(symbol, string.Empty, Array.Empty<CandleData>(), ExistingSeriesFingerprint.Absent, null,
            errors.Select(error => error.Code).Distinct().ToArray(), errors);

    private static UserSeriesImportPlan ToPlan(PlanCore plan) => new()
    {
        CanApply = plan.CanApply,
        Symbol = plan.Symbol,
        ErrorCodes = plan.ErrorCodes,
        Errors = plan.Errors,
        Merge = plan.Merge?.Preview,
        Fingerprint = plan.Fingerprint,
    };

    private static UserSeriesImportResult ToResult(PlanCore plan, UserSeriesImportStatus? status = null) => new()
    {
        Status = status ?? (plan.CanApply ? UserSeriesImportStatus.Succeeded : UserSeriesImportStatus.Rejected),
        Symbol = plan.Symbol,
        ErrorCodes = plan.ErrorCodes,
        Errors = plan.Errors,
        Merge = plan.Merge?.Preview,
    };

    private sealed record PlanCore(
        string Symbol,
        string D1Path,
        IReadOnlyList<CandleData> Existing,
        ExistingSeriesFingerprint Fingerprint,
        UserSeriesMergeResult? Merge,
        IReadOnlyList<UserSeriesErrorCode> ErrorCodes,
        IReadOnlyList<UserSeriesRowError> Errors)
    {
        public bool CanApply => ErrorCodes.Count == 0 && Merge is { Preview.CanApply: true };
    }
}
