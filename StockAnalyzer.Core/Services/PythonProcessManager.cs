using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services
{
    public class PythonProcessManager : IResilienceStateProvider, IAsyncDisposable
    {
        private Process? _pythonProcess;
        private WindowsJobObjectHandle? _jobHandle;
        private readonly string _pythonScriptPath;
        private readonly string _pipeName;
        // Windows: NamedPipeServerStream (Python connects as a plain byte-stream file client, no pywin32).
        // Unix: explicit private AF_UNIX Socket + NetworkStream bound by Python inside an ESC-04 B directory.
        private PipeStream? _pipeClient;
        private Socket? _unixSocket;
        private string? _ownedUnixSocketPath;
        private readonly int _ipcProtocolVersion = PythonIpcLimits.ProtocolVersion;
        private BoundedLineReader? _pipeReader;
        private Stream? _wire;
        private readonly MemoryStream _arrow = new();
        // All access to a live wire takes exchange first, then lifecycle. Neither gate is disposed under waiters.
        private readonly SemaphoreSlim _exchange = new(1, 1);
        private readonly CancellationTokenSource _closing = new();
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Func<Stream>? _openStream;
        private readonly AsyncLocal<TransactionScope?> _transaction = new();
        private sealed class TransactionScope
        {
            internal volatile bool Active = true;
            internal BoundedLineReader? Connection;
        }
        private static readonly ResiliencePropertyKey<bool> NoReplay = new("StockAnalyzer.Python.NoReplay");
        private static readonly byte[] Lf = { (byte)'\n' };
        private bool _isConnected;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private readonly IStockAnalyzerSettings _settings;
        private readonly IPerformanceProfileService? _performanceProfileService;
        private Task? _healthCheckTask;
        private readonly ResiliencePipeline _resiliencePipeline;
        private CircuitState _currentCircuitState = CircuitState.Closed;
        private string _lastProfileSignature;
        private int _workerProfileGeneration;
        private int _inFlightCommands;
        private int _disposed;
        private volatile bool _recyclePending;

        /// <inheritdoc />
        public CircuitState CurrentState => _currentCircuitState;

        internal int WorkerProfileGeneration => Volatile.Read(ref _workerProfileGeneration);
        internal int InFlightCommands => Volatile.Read(ref _inFlightCommands);
        internal bool IsRecyclePending => _recyclePending;

        /// <inheritdoc />
        public event EventHandler<CircuitStateChangedEventArgs>? StateChanged;

        public PythonProcessManager(IStockAnalyzerSettings settings, IPerformanceProfileService? performanceProfileService = null)
        {
            _settings = settings;
            _performanceProfileService = performanceProfileService;
            _pipeName = $"{settings.PipeName}_{Guid.NewGuid():N}";

            // Script directory from settings (or default)
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var scriptDir = Path.Combine(baseDir, _settings.PythonScriptDirectory);
            _pythonScriptPath = Path.Combine(scriptDir, _settings.PythonServerScriptName);

            _lastProfileSignature = ComputeThreadProfileSignature(_performanceProfileService?.ResolveEffectiveResources());
            if (_performanceProfileService is not null)
            {
                _performanceProfileService.ActiveProfileChanged += OnActiveProfileChanged;
            }

            _resiliencePipeline = BuildResiliencePipeline();
        }

        // In-process byte-stream transport for deterministic offline protocol validation.
        internal PythonProcessManager(Func<Stream> openStream, IStockAnalyzerSettings settings, IPerformanceProfileService? profiles = null)
            : this(settings, profiles) => _openStream = openStream;

        // Allows integration tests to inject a mismatched protocol version without altering production settings.
        internal PythonProcessManager(IStockAnalyzerSettings settings, int ipcProtocolVersion, IPerformanceProfileService? profiles = null)
            : this(settings, profiles) => _ipcProtocolVersion = ipcProtocolVersion;

        private ResiliencePipeline BuildResiliencePipeline()
        {
            // Circuit breaker must be the OUTERMOST strategy (added first), wrapping retry
            // (added second/innermost). Polly executes added-first strategies as the outer
            // wrapper, so with circuit breaker outermost, a single logical call's retries all
            // happen *inside* one circuit-breaker-tracked execution -- the breaker only sees
            // one aggregate outcome (after retries are exhausted), not each individual retry
            // attempt. With the reverse order (retry outermost), every one of the up-to-3
            // retry attempts for a SINGLE failing call was independently counted by the
            // breaker, so one transient IOException could trip MinimumThroughput=3 by itself
            // within seconds -- turning a single brief hiccup into a full 30s (BreakDurationMs)
            // "circuit breaker open" outage.
            return new ResiliencePipelineBuilder()
                .AddCircuitBreaker(new CircuitBreakerStrategyOptions
                {
                    FailureRatio = _settings.CircuitBreakerFailureRatio,
                    MinimumThroughput = _settings.CircuitBreakerMinimumThroughput,
                    BreakDuration = TimeSpan.FromMilliseconds(_settings.CircuitBreakerBreakDurationMs),
                    SamplingDuration = TimeSpan.FromMilliseconds(_settings.CircuitBreakerSamplingDurationMs),
                    ShouldHandle = new PredicateBuilder()
                        .Handle<IOException>()
                        .Handle<InvalidOperationException>(ex => ex is not ObjectDisposedException)
                        .Handle<UnauthorizedAccessException>()
                        .Handle<TimeoutException>(),
                    OnOpened = args =>
                    {
                        TransitionCircuitState(CircuitState.Open, args.Outcome.Exception);
                        return ValueTask.CompletedTask;
                    },
                    OnClosed = args =>
                    {
                        TransitionCircuitState(CircuitState.Closed);
                        return ValueTask.CompletedTask;
                    },
                    OnHalfOpened = args =>
                    {
                        TransitionCircuitState(CircuitState.HalfOpen);
                        return ValueTask.CompletedTask;
                    }
                })
                .AddRetry(new RetryStrategyOptions
                {
                    MaxRetryAttempts = _settings.PythonMaxRetries,
                    BackoffType = DelayBackoffType.Exponential,
                    Delay = TimeSpan.FromMilliseconds(_settings.PythonBackoffMs),
                    ShouldHandle = args => ValueTask.FromResult(
                        !args.Context.Properties.TryGetValue(NoReplay, out _)
                        && args.Outcome.Exception is not ObjectDisposedException
                        && args.Outcome.Exception is IOException or InvalidOperationException or UnauthorizedAccessException),
                    OnRetry = args =>
                    {
                        Debug.WriteLine($"[PythonProcessManager] Retry attempt {args.AttemptNumber + 1}/{_settings.PythonMaxRetries}. Exception: {args.Outcome.Exception?.Message}");
                        return ValueTask.CompletedTask;
                    }
                })
                .Build();
        }

        private void TransitionCircuitState(CircuitState newState, Exception? triggeringException = null)
        {
            var oldState = _currentCircuitState;
            if (oldState == newState) return;

            _currentCircuitState = newState;
            Debug.WriteLine($"[PythonProcessManager] Circuit breaker state: {oldState} -> {newState}");
            StateChanged?.Invoke(this, new CircuitStateChangedEventArgs(oldState, newState, triggeringException));
        }

        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token);
            try
            {
                await _exchange.WaitAsync(linked.Token).ConfigureAwait(false);
                try { await EnsureAttemptConnectionAsync(linked.Token, pin: false).ConfigureAwait(false); }
                finally { _exchange.Release(); }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _closing.IsCancellationRequested)
            {
                throw new ObjectDisposedException(nameof(PythonProcessManager));
            }
        }

        private async Task StartForOwnerAsync(CancellationToken cancellationToken)
        {
            await _lock.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (!_recyclePending && IsWireLive()) return;

                _recyclePending = false;
                CleanupConnection();
                if (_openStream is not null)
                {
                    ConnectWire(_openStream());
                    return;
                }

                string pythonExe;
                if (!string.IsNullOrEmpty(_settings.PythonPath))
                {
                    pythonExe = _settings.PythonPath;
                    if (!File.Exists(pythonExe))
                    {
                        throw new FileNotFoundException($"Custom Python executable not found at specified path: {pythonExe}");
                    }
                }
                else
                {
                    // Ensure Python is set up
                    await PythonEmbeddedInstaller.SetupAsync(ct: cancellationToken);

                    // Locate python executable (pinned embedded folder on Windows; venv/PATH fallback via PythonInterpreterLocator on Unix)
                    var pythonExeName = PythonInterpreterLocator.ExecutableName;
                    pythonExe = OperatingSystem.IsWindows()
                        ? PythonEmbeddedInstaller.ExecutablePath(pythonExeName)
                        : (PythonInterpreterLocator.TryResolveExecutable(out var located)
                            ? located
                            : PythonEmbeddedInstaller.ExecutablePath(pythonExeName));

                    if (!File.Exists(pythonExe))
                    {
                        throw new FileNotFoundException($"Python executable not found at {pythonExe}");
                    }
                }

                if (!File.Exists(_pythonScriptPath))
                {
                    // If script doesn't exist yet, we can't run it. Caller should ensure it exists.
                    // For now, checks are strict.
                    throw new FileNotFoundException($"Python server script not found at {_pythonScriptPath}");
                }

                // Start Python Process securely using ArgumentList
                var startInfo = new ProcessStartInfo
                {
                    FileName = pythonExe,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(_pythonScriptPath)
                };
                startInfo.ArgumentList.Add("-u");
                startInfo.ArgumentList.Add(_pythonScriptPath);
                if (OperatingSystem.IsWindows())
                {
                    startInfo.ArgumentList.Add("--pipe");
                    startInfo.ArgumentList.Add(_pipeName);
                }
                else
                {
                    string token = _pipeName.Length > 16 ? _pipeName[^16..] : _pipeName;
                    _ownedUnixSocketPath = UnixIpcEndpointResolver.PreparePrivateSocketPath(token);
                    startInfo.ArgumentList.Add("--socket");
                    startInfo.ArgumentList.Add(_ownedUnixSocketPath);
                }
                startInfo.ArgumentList.Add("--parent-pid");
                startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("--ipc-protocol-version");
                startInfo.ArgumentList.Add(_ipcProtocolVersion.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("--require-handshake");
                startInfo.EnvironmentVariables[PythonChildEnvironment.IoEncodingVariable] = PythonChildEnvironment.IoEncodingValue;
                PythonChildEnvironment.ApplyInteractiveWorkerThreadCaps(
                    startInfo,
                    profileResources: _performanceProfileService?.ResolveEffectiveResources());

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(_settings.PipeConnectionTimeoutMs);

                // On Windows the server instance must exist before Python starts so its open() cannot race the listener.
                Task? serverConnectTask = null;
                if (OperatingSystem.IsWindows())
                {
                    var pipeServer = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    _pipeClient = pipeServer;
                    serverConnectTask = pipeServer.WaitForConnectionAsync(cts.Token);
                    // A wait abandoned by CleanupConnection faults on disposal; observe it so it is not reported as unobserved.
                    _ = serverConnectTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                }

                _pythonProcess = new Process { StartInfo = startInfo };
                _pythonProcess.OutputDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        Debug.WriteLine($"[Python OUT]: {e.Data}");
                    }
                };
                _pythonProcess.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        Debug.WriteLine($"[Python ERR]: {e.Data}");
                    }
                };
                _pythonProcess.Start();
                // Best-effort OS-level safety net: if this app is killed abruptly (crash, Task
                // Manager) rather than shut down gracefully, Windows closes our Job Object handle
                // as part of process teardown, which kills this Python child too. No-op elsewhere.
                _jobHandle = WindowsJobObject.TryAssign(_pythonProcess);

                _pythonProcess.BeginOutputReadLine();
                _pythonProcess.BeginErrorReadLine();

                Stream connectedStream;
                try
                {
                    if (OperatingSystem.IsWindows())
                    {
                        while (!_pipeClient!.IsConnected)
                        {
                            if (_pythonProcess.HasExited)
                            {
                                var exitCode = _pythonProcess.ExitCode;
                                throw new Exception($"Python process exited immediately with code {exitCode}. Check python logs.");
                            }

                            cancellationToken.ThrowIfCancellationRequested();
                            if (cts.Token.IsCancellationRequested)
                            {
                                throw new TimeoutException($"Pipe connection timed out after {_settings.PipeConnectionTimeoutMs}ms.");
                            }

                            // Poll so a Python process that died before connecting is noticed promptly.
                            var pollTask = Task.Delay(_settings.PipeConnectPollIntervalMs, cts.Token);
                            var finished = await Task.WhenAny(serverConnectTask!, pollTask);
                            if (finished == serverConnectTask) await serverConnectTask!;
                        }

                        connectedStream = _pipeClient!;
                    }
                    else
                    {
                        connectedStream = await ConnectUnixSocketAsync(_ownedUnixSocketPath!, cancellationToken, cts.Token);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    var processExited = IsProcessDead();
                    if (processExited) throw new Exception("Python process exited before the pipe connected.");
                    throw new TimeoutException($"Pipe connection timed out after {_settings.PipeConnectionTimeoutMs}ms.");
                }

                await VerifyProtocolHandshakeAsync(connectedStream, cts.Token);
                ConnectWire(connectedStream);
            }
            catch
            {
                CleanupConnection();
                throw;
            }
            finally
            {
                _lock.Release();
            }
        }

        private async Task<Stream> ConnectUnixSocketAsync(
            string socketPath,
            CancellationToken callerToken,
            CancellationToken timeoutToken)
        {
            while (true)
            {
                if (_pythonProcess!.HasExited)
                {
                    var exitCode = _pythonProcess.ExitCode;
                    throw new Exception($"Python process exited immediately with code {exitCode}. Check python logs.");
                }

                callerToken.ThrowIfCancellationRequested();
                timeoutToken.ThrowIfCancellationRequested();

                if (Path.Exists(socketPath))
                {
                    UnixIpcEndpointResolver.ValidateSocketForConnect(socketPath);
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeoutToken);
                        _unixSocket = socket;
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException)
                    {
                        socket.Dispose();
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                }

                await Task.Delay(_settings.PipeConnectPollIntervalMs, timeoutToken);
            }
        }

        private async Task VerifyProtocolHandshakeAsync(Stream stream, CancellationToken token)
        {
            var reader = new BoundedLineReader(stream, _settings.PythonMaxResponseBytes, strict: true);
            byte[] frame = EncodeRequest("handshake", new { version = _ipcProtocolVersion });
            string? line = await WithRequestTimeoutAsync(token, async ct =>
            {
                await stream.WriteAsync(frame.AsMemory(), ct);
                await stream.WriteAsync(Lf.AsMemory(), ct);
                await stream.FlushAsync(ct);
                return await reader.ReadLineAsync(ct);
            });

            if (string.IsNullOrEmpty(line))
            {
                throw new InvalidDataException("Python IPC handshake failed with an empty response.");
            }

            try
            {
                using var doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("status", out var status)
                    && status.GetString() == "ok"
                    && root.TryGetProperty("result", out var result)
                    && result.ValueKind == JsonValueKind.Object
                    && result.TryGetProperty("version", out var ver)
                    && ver.TryGetInt32(out int negotiatedVersion)
                    && negotiatedVersion == PythonIpcLimits.ProtocolVersion
                    && _ipcProtocolVersion == PythonIpcLimits.ProtocolVersion)
                {
                    return;
                }
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("Python IPC handshake returned invalid JSON.", ex);
            }

            throw new InvalidDataException("Python IPC protocol version mismatch.");
        }

        private void ConnectWire(Stream wire)
        {
            _wire = wire;
            _pipeReader = new BoundedLineReader(wire, _settings.PythonMaxResponseBytes, strict: true);
            _isConnected = true;
            _healthCheckTask ??= Task.Run(() => HealthMonitorLoopAsync(_closing.Token));
        }

        private readonly struct CommandRequest
        {
            public string method { get; }
            public object? args { get; }
            public CommandRequest(string method, object? args)
            {
                this.method = method;
                this.args = args;
            }
        }

        public Task<string> SendCommandAsync(string method, object? args = null, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var frame = EncodeRequest(method, args);
            return ExchangeAsync(token => CommandOnWireAsync(frame, token), cancellationToken);
        }

        private static byte[] EncodeRequest(string method, object? args)
        {
            var frame = JsonSerializer.SerializeToUtf8Bytes(new CommandRequest(method, args));
            if (frame.Length > PythonIpcLimits.MaxRequestBytes)
                throw new ArgumentOutOfRangeException(nameof(args), frame.Length, "Python request exceeds the UTF-8 frame limit.");
            return frame;
        }

        private Task<string> CommandOnWireAsync(byte[] frame, CancellationToken cancellationToken) =>
            WithRequestTimeoutAsync(cancellationToken, async token =>
            {
                await _wire!.WriteAsync(frame.AsMemory(), token);
                await _wire.WriteAsync(Lf.AsMemory(), token);
                await _wire.FlushAsync(token);
                return await ReadOnWireAsync(token);
            });

        private async Task<string> ReadOnWireAsync(CancellationToken token)
        {
            string? line;
            try { line = await _pipeReader!.ReadLineAsync(token); }
            catch (InvalidDataException ex) { throw new IOException("Incomplete or invalid Python response frame.", ex); }
            catch (DecoderFallbackException ex) { throw new IOException("Python response is not UTF-8.", ex); }
            if (string.IsNullOrEmpty(line)) throw new IOException("Received empty response from Python process.");
            return line;
        }

        public Task<string> WaitForResponseAsync(CancellationToken cancellationToken = default) =>
            ExchangeAsync(token => WithRequestTimeoutAsync(token, ReadOnWireAsync), cancellationToken);

        private Task<bool> BinaryOnWireAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
            WithRequestTimeoutAsync(cancellationToken, async token =>
            {
                await _wire!.WriteAsync(data, token);
                await _wire.FlushAsync(token);
                return true;
            });

        public Task SendBinaryDataAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
            ExchangeAsync(token => BinaryOnWireAsync(data, token), cancellationToken);

        internal Task<string> TransferCandlesAsync(List<CandleData> candles, CancellationToken cancellationToken = default) =>
            ExchangeAsync(async token =>
            {
                _arrow.SetLength(0);
                await ArrowConverter.WriteToArrowStreamAsync(candles, _arrow);
                PythonIpcLimits.ValidateTransferSize(_arrow.Length);
                var bytes = _arrow.GetBuffer().AsMemory(0, checked((int)_arrow.Length));
                string ready = await CommandOnWireAsync(EncodeRequest("prepare_data_transfer", new { size = bytes.Length }), token);
                RequireAcknowledgement(ready, "ready", null);
                await BinaryOnWireAsync(bytes, token);
                string complete = await WithRequestTimeoutAsync(token, ReadOnWireAsync);
                RequireAcknowledgement(complete, "transfer_complete", candles.Count);
                return complete;
            }, cancellationToken);

        private static void RequireAcknowledgement(string line, string expected, int? rows)
        {
            try
            {
                using var reply = JsonDocument.Parse(line);
                var root = reply.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String
                    && status.GetString() == expected
                    && (!rows.HasValue || (root.TryGetProperty("rows", out var count)
                        && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out int actual) && actual == rows.Value))) return;
            }
            catch (JsonException ex) { throw new IOException("Invalid Python transfer acknowledgement.", ex); }
            throw new IOException("Unexpected Python transfer acknowledgement.");
        }

        /// <summary>
        /// Bounds one request/response exchange by <c>PythonRequestTimeoutMs</c>. A hung Python process surfaces as a
        /// <see cref="TimeoutException"/> (not retried per command: the stream is desynchronized, so the connection is
        /// torn down and the caller's transaction is re-run from the start).
        /// </summary>
        internal async Task<T> WithRequestTimeoutAsync<T>(CancellationToken callerToken, Func<CancellationToken, Task<T>> operation)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
            timeoutCts.CancelAfter(_settings.PythonRequestTimeoutMs);
            try
            {
                return await operation(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!callerToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
            {
                throw new TimeoutException($"Python did not complete the request within {_settings.PythonRequestTimeoutMs}ms.");
            }
        }

        // ExecuteTransactionAsync owns the sole replay budget. Its exchanges do not re-enter the breaker.
        internal Task<T> ExecuteTransactionWithBreakerAsync<T>(Func<Task<T>> action)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return TrackedAsync(_ => action(), _closing.Token, noReplay: true);
        }

        internal async Task<T> RunTransactionAttemptAsync<T>(Func<Task<T>> action)
        {
            var scope = new TransactionScope();
            _transaction.Value = scope;
            try { return await action(); }
            finally
            {
                scope.Active = false;
                scope.Connection = null;
                _transaction.Value = null;
            }
        }

        // Called only with the exchange gate held. A reader is a connection identity: it is
        // created once per connection, even when the transport is restored before this call.
        // A calculation must never be sent to a different worker from its data upload.
        private async Task EnsureAttemptConnectionAsync(CancellationToken token, bool pin)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            token.ThrowIfCancellationRequested();
            var scope = _transaction.Value is { Active: true } active ? active : null;
            if (scope?.Connection is { } connection)
            {
                if (!ReferenceEquals(connection, _pipeReader))
                    throw new IOException("Python connection changed during the transaction.");
                if (!_recyclePending && IsWireLive()) return;

                await _lock.WaitAsync(token);
                try { CleanupConnection(); }
                finally { _lock.Release(); }
                throw new IOException("Python connection no longer available for the transaction.");
            }

            await StartForOwnerAsync(token);
            if (pin && scope != null) scope.Connection = _pipeReader;
        }

        private async Task<T> TrackedAsync<T>(Func<ResilienceContext, Task<T>> operation, CancellationToken token, bool noReplay)
        {
            var ctx = ResilienceContextPool.Shared.Get(token);
            try
            {
                if (noReplay) ctx.Properties.Set(NoReplay, true);
                return await _resiliencePipeline.ExecuteAsync(async context => await operation(context), ctx);
            }
            catch (BrokenCircuitException ex)
            {
                throw new PythonUnavailableException("Python service is temporarily unavailable (circuit breaker open).", ex);
            }
            finally { ResilienceContextPool.Shared.Return(ctx); }
        }

        private async Task<T> ExchangeAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken caller)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _closing.Token);
            var token = linked.Token;
            try
            {
                await _exchange.WaitAsync(token);
                try
                {
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                    Interlocked.Increment(ref _inFlightCommands);
                    try
                    {
                        async Task<T> Attempt(ResilienceContext? ctx)
                        {
                            await EnsureAttemptConnectionAsync(token, pin: true);
                            token.ThrowIfCancellationRequested();
                            // Startup may be retried for a standalone command, but once a write/read could have
                            // started there must never be a second attempt on this exchange.
                            if (ctx != null) ctx.Properties.Set(NoReplay, true);
                            try { return await operation(token); }
                            catch
                            {
                                await _lock.WaitAsync();
                                try { CleanupConnection(); }
                                finally { _lock.Release(); }
                                throw;
                            }
                        }
                        return _transaction.Value is { Active: true }
                            ? await Attempt(null)
                            : await TrackedAsync(ctx => Attempt(ctx), token, noReplay: false);
                    }
                    finally { Interlocked.Decrement(ref _inFlightCommands); }
                }
                finally { _exchange.Release(); }
            }
            catch (OperationCanceledException) when (!caller.IsCancellationRequested && _closing.IsCancellationRequested)
            {
                throw new ObjectDisposedException(nameof(PythonProcessManager));
            }
        }

        private async Task HealthMonitorLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_settings.PythonHealthCheckIntervalMs, token);
                    await CheckHealthAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex) { Debug.WriteLine($"[PythonProcessManager] Health check failed: {ex.Message}"); }
            }
        }

        internal async Task CheckHealthAsync(CancellationToken token)
        {
            if (!_exchange.Wait(0)) return;
            try
            {
                if (!IsWireLive())
                    await TrackedAsync(async ctx => { await StartForOwnerAsync(ctx.CancellationToken); return true; }, token, noReplay: false);
            }
            finally { _exchange.Release(); }
        }

        private void CleanupConnection()
        {
            _isConnected = false;

            _pipeReader = null;

            if (!ReferenceEquals(_wire, _pipeClient))
            {
                try { _wire?.Dispose(); } catch { }
            }
            _wire = null;

            try { _pipeClient?.Dispose(); } catch { }
            _pipeClient = null;

            try { _unixSocket?.Dispose(); } catch { }
            _unixSocket = null;

            if (_pythonProcess != null)
            {
                if (!IsProcessDead())
                {
                    try { _pythonProcess.Kill(entireProcessTree: true); } catch { }
                }
                try { _pythonProcess.Dispose(); } catch { }
                _pythonProcess = null;
            }

            if (_ownedUnixSocketPath is not null)
            {
                UnixIpcEndpointResolver.TryCleanupOwnedSocket(
                    _ownedUnixSocketPath,
                    UnixPrivateDirectoryValidator.GetEffectiveUserId());
                _ownedUnixSocketPath = null;
            }

            try { _jobHandle?.Dispose(); } catch { }
            _jobHandle = null;
        }

        private bool IsWireLive() =>
            _isConnected && _pipeReader != null && _wire is { CanRead: true, CanWrite: true }
            && (_openStream != null || _pipeClient is { IsConnected: true } || (_unixSocket is { Connected: true })) && !IsProcessDead();

        private bool IsProcessDead()
        {
            if (_openStream != null) return _wire == null || !_wire.CanRead || !_wire.CanWrite;
            if (_pythonProcess == null) return true;
            try
            {
                return _pythonProcess.HasExited;
            }
            catch
            {
                return true;
            }
        }

        private static string ComputeThreadProfileSignature(Models.Settings.ResolvedPerformanceResources? resources)
        {
            if (resources is null)
            {
                return "none";
            }

            return $"{resources.EffectiveParallelism.Source}:{resources.EffectiveParallelism.Value}:{resources.MaxWorkingMemoryBudgetBytes.Value}";
        }

        private void OnActiveProfileChanged(object? sender, Models.Settings.PerformanceProfile profile)
        {
            if (Volatile.Read(ref _disposed) != 0 || _performanceProfileService is null)
            {
                return;
            }

            string nextSignature = ComputeThreadProfileSignature(_performanceProfileService.ResolveEffectiveResources());
            if (string.Equals(nextSignature, _lastProfileSignature, StringComparison.Ordinal))
            {
                return;
            }

            _lastProfileSignature = nextSignature;
            Interlocked.Increment(ref _workerProfileGeneration);
            _recyclePending = true;

            if (!_exchange.Wait(0)) return;
            try
            {
                if (!_lock.Wait(0)) return;
                try
                {
                    if (Volatile.Read(ref _disposed) == 0 && _recyclePending && _isConnected) CleanupConnection();
                }
                finally { _lock.Release(); }
            }
            finally { _exchange.Release(); }
        }

        private async Task TrySendGracefulShutdownAsync()
        {
            if (_openStream != null || _pythonProcess == null || IsProcessDead() || !IsWireLive() || _wire == null || _pipeReader == null)
            {
                return;
            }

            int waitMs = Math.Clamp(_settings.DisposeWaitMs > 0 ? _settings.DisposeWaitMs : 1000, 100, 1500);
            try
            {
                using var shutdownCts = new CancellationTokenSource(waitMs);
                byte[] frame = EncodeRequest("shutdown", new { });
                await _wire.WriteAsync(frame.AsMemory(), shutdownCts.Token);
                await _wire.WriteAsync(Lf.AsMemory(), shutdownCts.Token);
                await _wire.FlushAsync(shutdownCts.Token);
                await _pipeReader.ReadLineAsync(shutdownCts.Token);
                _pythonProcess.WaitForExit(waitMs);
            }
            catch
            {
                // Fall back to CleanupConnection process tree termination when graceful shutdown fails or times out.
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                await _closed.Task;
                return;
            }
            try
            {
                if (_performanceProfileService != null)
                    _performanceProfileService.ActiveProfileChanged -= OnActiveProfileChanged;
                _closing.Cancel();
                await _exchange.WaitAsync();
                try
                {
                    await _lock.WaitAsync();
                    try
                    {
                        await TrySendGracefulShutdownAsync();
                        CleanupConnection();
                        _arrow.Dispose();
                    }
                    finally { _lock.Release(); }
                }
                finally { _exchange.Release(); }
                if (_healthCheckTask != null) await _healthCheckTask;
            }
            finally { _closed.TrySetResult(); }
        }
    }
}
