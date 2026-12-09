using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;

namespace StockAnalyzer.Core.Services
{
    public class PythonProcessManager : IResilienceStateProvider, IAsyncDisposable
    {
        private Process? _pythonProcess;
        private WindowsJobObjectHandle? _jobHandle;
        private readonly string _pythonScriptPath;
        private readonly string _pipeName;
        // Windows: NamedPipeServerStream (Python connects as a plain byte-stream file client, no pywin32).
        // Unix: NamedPipeClientStream (Python binds the AF_UNIX socket that .NET maps named pipes onto).
        private PipeStream? _pipeClient;
        private BoundedLineReader? _pipeReader;
        private StreamWriter? _pipeWriter;
        private bool _isConnected;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private readonly IStockAnalyzerSettings _settings;
        private readonly IPerformanceProfileService? _performanceProfileService;
        private CancellationTokenSource? _healthCheckCts;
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
                        .Handle<InvalidOperationException>()
                        .Handle<ObjectDisposedException>()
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
                    ShouldHandle = new PredicateBuilder()
                        .Handle<IOException>()
                        .Handle<InvalidOperationException>()
                        .Handle<ObjectDisposedException>()
                        .Handle<UnauthorizedAccessException>(),
                    OnRetry = args =>
                    {
                        Debug.WriteLine($"[PythonProcessManager] Retry attempt {args.AttemptNumber + 1}/{_settings.PythonMaxRetries}. Exception: {args.Outcome.Exception?.Message}");
                        _isConnected = false;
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
            if (!_recyclePending && _isConnected && !IsProcessDead()) return;

            await _lock.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (!_recyclePending && _isConnected && !IsProcessDead()) return;

                _recyclePending = false;
                CleanupConnection();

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
                startInfo.ArgumentList.Add("--pipe");
                startInfo.ArgumentList.Add(_pipeName);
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

                // Connect to Pipe
                if (serverConnectTask == null)
                {
                    _pipeClient = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                }

                // Wait for connection with timeout
                try
                {
                    while (!_pipeClient!.IsConnected)
                    {
                        if (_pythonProcess.HasExited)
                        {
                            var exitCode = _pythonProcess.ExitCode;
                            throw new Exception($"Python process exited immediately with code {exitCode}. Check python logs.");
                        }

                        if (cts.Token.IsCancellationRequested)
                        {
                            throw new TimeoutException($"Pipe connection timed out after {_settings.PipeConnectionTimeoutMs}ms.");
                        }

                        if (serverConnectTask != null)
                        {
                            // Poll so a Python process that died before connecting is noticed promptly.
                            var pollTask = Task.Delay(_settings.PipeConnectPollIntervalMs, cts.Token);
                            var finished = await Task.WhenAny(serverConnectTask, pollTask);
                            if (finished == serverConnectTask) await serverConnectTask;
                        }
                        else
                        {
                            try { await ((NamedPipeClientStream)_pipeClient).ConnectAsync(_settings.PipeConnectPollIntervalMs, cts.Token); }
                            catch (TimeoutException) { /* retry in loop */ }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    var processExited = IsProcessDead();
                    CleanupConnection();
                    if (processExited) throw new Exception("Python process exited before the pipe connected.");
                    throw new TimeoutException($"Pipe connection timed out after {_settings.PipeConnectionTimeoutMs}ms.");
                }
                catch
                {
                    // Cancel the pending wait and discard the process and pipe instance completely.
                    CleanupConnection();
                    throw;
                }

                _pipeReader = new BoundedLineReader(_pipeClient, _settings.PythonMaxResponseBytes);
                _pipeWriter = new StreamWriter(_pipeClient, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                _isConnected = true;

                if (_healthCheckCts == null)
                {
                    _healthCheckCts = new CancellationTokenSource();
                    _healthCheckTask = Task.Run(() => HealthMonitorLoopAsync(_healthCheckCts.Token));
                }
            }
            finally
            {
                _lock.Release();
            }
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
            return ExecuteWithResilienceAsync(
                static async (context, state) =>
                {
                    var manager = state.manager;
                    if (manager._recyclePending)
                    {
                        await manager.StartAsync(context.CancellationToken);
                    }

                    Interlocked.Increment(ref manager._inFlightCommands);
                    try
                    {
                        var request = new CommandRequest(state.method, state.args);

                        var jsonRequest = JsonSerializer.Serialize(request);
                        return await manager.WithRequestTimeoutAsync(context.CancellationToken, async token =>
                        {
                            await manager._pipeWriter!.WriteAsync((jsonRequest + "\n").AsMemory(), token);
                            await manager._pipeWriter.FlushAsync(); // Ensure JSON is sent

                            var responseJson = await manager._pipeReader!.ReadLineAsync(token);

                            if (string.IsNullOrEmpty(responseJson))
                            {
                                throw new IOException("Received empty response from Python process.");
                            }

                            return responseJson;
                        });
                    }
                    finally
                    {
                        Interlocked.Decrement(ref manager._inFlightCommands);
                    }
                },
                (manager: this, method: method, args: args),
                cancellationToken);
        }

        public Task<string> WaitForResponseAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteWithResilienceAsync(
                static async (context, manager) =>
                {
                    return await manager.WithRequestTimeoutAsync(context.CancellationToken, async token =>
                    {
                        var responseJson = await manager._pipeReader!.ReadLineAsync(token);
                        if (string.IsNullOrEmpty(responseJson)) throw new IOException("Received empty response.");
                        return responseJson;
                    });
                },
                this,
                cancellationToken);
        }

        public Task SendBinaryDataAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            return ExecuteWithResilienceAsync(
                static async (context, state) =>
                {
                    var manager = state.manager;
                    await manager._pipeWriter!.FlushAsync(); // Ensure any pending text is gone
                    return await manager.WithRequestTimeoutAsync(context.CancellationToken, async token =>
                    {
                        await manager._pipeClient!.WriteAsync(state.data, token);
                        await manager._pipeClient.FlushAsync(token);
                        return true;
                    });
                },
                (manager: this, data: data),
                cancellationToken);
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

        private async Task<T> ExecuteWithResilienceAsync<TState, T>(
            Func<ResilienceContext, TState, ValueTask<T>> callback,
            TState state,
            CancellationToken cancellationToken)
        {
            var context = Polly.ResilienceContextPool.Shared.Get(cancellationToken);
            try
            {
                return await _resiliencePipeline.ExecuteAsync<T, TState>(callback, context, state).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                CleanupConnection();
                if (ex is BrokenCircuitException bce)
                {
                    Debug.WriteLine($"[PythonProcessManager] Circuit breaker is open. Fast-failing. {ex.Message}");
                    throw new PythonUnavailableException(
                        "Python service is temporarily unavailable (circuit breaker open). Feature will auto-recover when service is restored.",
                        bce);
                }
                throw;
            }
            finally
            {
                Polly.ResilienceContextPool.Shared.Return(context);
            }
        }

        private async Task HealthMonitorLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_settings.PythonHealthCheckIntervalMs, token);

                    // Self-heal whenever the connection is known to be down (_isConnected
                    // false, e.g. after CleanupConnection() tore the pipe down on an IOException
                    // -- which also nulls _pythonProcess, making IsProcessDead() true too, but
                    // that's a coincidence of CleanupConnection's own teardown, not something
                    // this check should depend on), or when the process died out from under an
                    // otherwise-still-"connected" state. Requiring _isConnected before checking
                    // IsProcessDead() (the original condition) meant this loop could never
                    // trigger once any prior failure had already flipped _isConnected to false.
                    if (!_isConnected || IsProcessDead())
                    {
                        Debug.WriteLine("[PythonProcessManager] Health check failed. Connection is down. Attempting Self-Healing via resilience pipeline...");

                        try
                        {
                            var context = Polly.ResilienceContextPool.Shared.Get(token);
                            try
                            {
                                await _resiliencePipeline.ExecuteAsync<bool, PythonProcessManager>(
                                    static async (ctx, manager) => { await manager.StartAsync(ctx.CancellationToken); return true; },
                                    context,
                                    this).ConfigureAwait(false);
                            }
                            finally
                            {
                                Polly.ResilienceContextPool.Shared.Return(context);
                            }
                            Debug.WriteLine("[PythonProcessManager] Self-Healing successful.");
                        }
                        catch (BrokenCircuitException ex)
                        {
                            Debug.WriteLine($"[PythonProcessManager] Self-Healing blocked by circuit breaker: {ex.Message}");
                            _isConnected = false;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            Debug.WriteLine($"[PythonProcessManager] Self-Healing failed after all retries: {ex.Message}");
                            _isConnected = false;
                        }
                    }
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PythonProcessManager] Health check loop exception: {ex.Message}");
                }
            }
        }

        private void CleanupConnection()
        {
            _isConnected = false;

            _pipeReader = null;

            try { _pipeWriter?.Dispose(); } catch { }
            _pipeWriter = null;

            try { _pipeClient?.Dispose(); } catch { }
            _pipeClient = null;

            if (_pythonProcess != null)
            {
                if (!IsProcessDead())
                {
                    try { _pythonProcess.Kill(entireProcessTree: true); } catch { }
                }
                try { _pythonProcess.Dispose(); } catch { }
                _pythonProcess = null;
            }

            try { _jobHandle?.Dispose(); } catch { }
            _jobHandle = null;
        }

        private bool IsProcessDead()
        {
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

            if (Volatile.Read(ref _inFlightCommands) != 0)
            {
                return;
            }

            try
            {
                if (_lock.Wait(0))
                {
                    try
                    {
                        if (Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _inFlightCommands) == 0 && _recyclePending)
                        {
                            if (_isConnected || _pythonProcess != null)
                            {
                                CleanupConnection();
                            }
                        }
                    }
                    finally
                    {
                        _lock.Release();
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // Disposed concurrently during profile change notification.
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (_performanceProfileService is not null)
            {
                _performanceProfileService.ActiveProfileChanged -= OnActiveProfileChanged;
            }

            _healthCheckCts?.Cancel();
            try
            {
                if (_healthCheckTask != null)
                {
                    var timeoutTask = Task.Delay(_settings.DisposeWaitMs);
                    var completedTask = await Task.WhenAny(_healthCheckTask, timeoutTask).ConfigureAwait(false);
                    if (completedTask != _healthCheckTask)
                    {
                        Debug.WriteLine("[PythonProcessManager] Health check task did not complete nicely within timeout, forcing cleanup.");
                    }
                }
            }
            catch { }

            CleanupConnection();
            _lock.Dispose();
            _healthCheckCts?.Dispose();
        }
    }
}
