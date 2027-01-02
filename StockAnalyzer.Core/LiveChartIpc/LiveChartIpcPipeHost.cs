using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.LiveChartIpc;

/// <summary>
/// Lifecycle states for <see cref="LiveChartIpcPipeHost"/>.
/// </summary>
public enum LiveChartIpcHostState
{
    Stopped = 0,
    Claiming = 1,
    Listening = 2,
    Stopping = 3,
    Disposed = 4,
}

/// <summary>
/// Single-instance current-user Named Pipe host for the Live Chart IPC Bridge.
/// Enforces Windows <see cref="PipeOptions.FirstPipeInstance"/> and non-Windows exclusive lock file semantics.
/// </summary>
public sealed class LiveChartIpcPipeHost : IDisposable
{
    private readonly string _pipeName;
    private readonly Func<bool>? _isUiThread;
    private readonly Action<Exception>? _onError;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _sync = new();
    private readonly HashSet<NamedPipeServerStream> _open = new();
    private readonly TaskCompletionSource _servesDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly FileStream? _posixLockStream;

    private NamedPipeServerStream? _first;
    private NamedPipeServerStream? _listening;
    private ILiveChartCommandHandler? _handler;
    private Task _acceptLoop = Task.CompletedTask;
    private int _activeServes;
    private int _disposed;
    private int _state = (int)LiveChartIpcHostState.Claiming;

    private LiveChartIpcPipeHost(
        string pipeName,
        NamedPipeServerStream first,
        FileStream? posixLockStream,
        Func<bool>? isUiThread,
        Action<Exception>? onError)
    {
        _pipeName = pipeName;
        _first = first;
        _posixLockStream = posixLockStream;
        _isUiThread = isUiThread;
        _onError = onError;
        _state = (int)LiveChartIpcHostState.Stopped;
    }

    public string PipeName => _pipeName;

    public LiveChartIpcHostState State => (LiveChartIpcHostState)Volatile.Read(ref _state);

    /// <summary>
    /// Attempts to claim the exclusive single pipe instance for <paramref name="pipeName"/>.
    /// Returns null when another process already owns the pipe name.
    /// </summary>
    public static LiveChartIpcPipeHost? TryClaim(
        string pipeName,
        Func<bool>? isUiThread = null,
        Action<Exception>? onError = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

        if (OperatingSystem.IsWindows())
        {
            try
            {
                return new LiveChartIpcPipeHost(pipeName, NewInstance(pipeName, first: true), null, isUiThread, onError);
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }

        FileStream? lockStream = null;
        try
        {
            if (!TryAcquirePosixPipeLock(pipeName, out lockStream))
            {
                return null;
            }

            CleanStalePosixSocket(pipeName);
            NamedPipeServerStream first = NewInstance(pipeName, first: false);
            return new LiveChartIpcPipeHost(pipeName, first, lockStream, isUiThread, onError);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            lockStream?.Dispose();
            return null;
        }
        catch
        {
            lockStream?.Dispose();
            throw;
        }
    }

    /// <summary>Starts accepting connections and dispatching validated requests to <paramref name="handler"/>.</summary>
    public void Start(ILiveChartCommandHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        NamedPipeServerStream first = _first ?? throw new InvalidOperationException("The live chart pipe host has already been started.");
        _first = null;
        _handler = handler;

        if (!RegisterListening(first))
        {
            first.Dispose();
            return;
        }

        Volatile.Write(ref _state, (int)LiveChartIpcHostState.Listening);
        _acceptLoop = Task.Run(() => AcceptLoopAsync(first));
    }

    /// <summary>
    /// Stops accepting new connections first, cancels pending work, waits for the accept loop only off the UI thread,
    /// closes open streams, and releases any POSIX lock file.
    /// </summary>
    public void Dispose()
    {
        NamedPipeServerStream[] open;
        NamedPipeServerStream? listening;
        NamedPipeServerStream? first;
        bool noActiveServes;
        lock (_sync)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Volatile.Write(ref _state, (int)LiveChartIpcHostState.Stopping);
            open = new NamedPipeServerStream[_open.Count];
            _open.CopyTo(open);
            _open.Clear();
            listening = _listening;
            _listening = null;
            first = _first;
            _first = null;
            noActiveServes = _activeServes == 0;
        }

        if (noActiveServes)
        {
            _servesDrained.TrySetResult();
        }

        bool skippedUiWait = false;
        Task drain = Task.WhenAll(_acceptLoop, _servesDrained.Task);
        try
        {
            // Dispose the listening instance FIRST before cancelling so no new client connects to a shutting-down host.
            listening?.Dispose();
            first?.Dispose();
            _stop.Cancel();

            bool onUiThread = _isUiThread?.Invoke() == true;
            if (!onUiThread)
            {
                try
                {
                    drain.Wait(LiveChartIpcLimits.ShutdownWaitMs);
                }
                catch (AggregateException)
                {
                }
            }
            else
            {
                skippedUiWait = !drain.IsCompleted;
            }

            foreach (NamedPipeServerStream stream in open)
            {
                try
                {
                    stream.Dispose();
                }
                catch (IOException)
                {
                }
            }
        }
        finally
        {
            Volatile.Write(ref _state, (int)LiveChartIpcHostState.Disposed);
            bool drained = !skippedUiWait && drain.IsCompleted;
            if (drained)
            {
                _posixLockStream?.Dispose();
                _stop.Dispose();
            }
            else
            {
                _ = drain.ContinueWith(
                    static (_, state) =>
                    {
                        var (lockStream, stopCts, onError) = ((FileStream?, CancellationTokenSource, Action<Exception>?))state!;
                        try
                        {
                            lockStream?.Dispose();
                        }
                        catch (IOException ex)
                        {
                            onError?.Invoke(ex);
                        }
                        finally
                        {
                            stopCts.Dispose();
                        }
                    },
                    (_posixLockStream, _stop, _onError),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    private static bool TryAcquirePosixPipeLock(string pipeName, out FileStream? lockStream)
    {
        string lockFilePath = Path.Combine(Path.GetTempPath(), $"{pipeName}.lock");
        try
        {
            lockStream = new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.None);
            return true;
        }
        catch (IOException ex) when (FileLockViolation.IsHeldByAnotherOwner(ex))
        {
            lockStream = null;
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            lockStream = null;
            return false;
        }
    }

    private static void CleanStalePosixSocket(string pipeName)
    {
        try
        {
            string socketPath = Path.Combine(Path.GetTempPath(), $"CoreFxPipe_{pipeName}");
            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static NamedPipeServerStream NewInstance(string pipeName, bool first)
    {
        PipeOptions options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
        if (first && OperatingSystem.IsWindows())
        {
            options |= PipeOptions.FirstPipeInstance;
        }

        return new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            LiveChartIpcLimits.MaxConnections,
            PipeTransmissionMode.Byte,
            options);
    }

    private bool RegisterListening(NamedPipeServerStream instance)
    {
        lock (_sync)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            _listening = instance;
            return true;
        }
    }

    private async Task AcceptLoopAsync(NamedPipeServerStream listening)
    {
        CancellationToken stop = _stop.Token;
        NamedPipeServerStream? next = listening;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                NamedPipeServerStream current = next ?? await WaitForInstanceAsync(stop).ConfigureAwait(false);
                next = null;
                try
                {
                    await current.WaitForConnectionAsync(stop).ConfigureAwait(false);
                }
                catch (Exception) when (Volatile.Read(ref _disposed) != 0)
                {
                    current.Dispose();
                    break;
                }
                catch (IOException)
                {
                    next = TryNewInstance();
                    current.Dispose();
                    continue;
                }
                catch
                {
                    current.Dispose();
                    throw;
                }

                if (!Track(current))
                {
                    current.Dispose();
                    break;
                }

                next = TryNewInstance();
                _ = ServeAsync(current);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            next?.Dispose();
        }
    }

    private NamedPipeServerStream? TryNewInstance()
    {
        lock (_sync)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return null;
            }

            try
            {
                NamedPipeServerStream instance = NewInstance(_pipeName, first: false);
                _listening = instance;
                return instance;
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    private async Task<NamedPipeServerStream> WaitForInstanceAsync(CancellationToken stop)
    {
        while (true)
        {
            NamedPipeServerStream? instance = TryNewInstance();
            if (instance is not null)
            {
                return instance;
            }

            await Task.Delay(LiveChartIpcLimits.AcceptRetryMs, stop).ConfigureAwait(false);
        }
    }

    private bool Track(NamedPipeServerStream stream)
    {
        lock (_sync)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            _open.Add(stream);
            _activeServes++;
            if (ReferenceEquals(_listening, stream))
            {
                _listening = null;
            }

            return true;
        }
    }

    private void Untrack(NamedPipeServerStream stream)
    {
        bool signalDrained;
        lock (_sync)
        {
            _open.Remove(stream);
            _activeServes--;
            signalDrained = Volatile.Read(ref _disposed) != 0 && _activeServes == 0;
        }

        if (signalDrained)
        {
            _servesDrained.TrySetResult();
        }
    }

    private async Task ServeAsync(NamedPipeServerStream stream)
    {
        try
        {
            using (stream)
            {
                CancellationToken stop = _stop.Token;
                byte[]? line;
                try
                {
                    using var readLimit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    readLimit.CancelAfter(LiveChartIpcLimits.ReadTimeoutMs);
                    line = await LiveChartIpcWire.ReadLineAsync(stream, LiveChartIpcLimits.MaxLineBytes, readLimit.Token).ConfigureAwait(false);
                }
                catch (LiveChartWireException error) when (error.Problem == LiveChartWireProblem.TooLong)
                {
                    await WriteResponseAsync(
                        stream,
                        LiveChartCommandResponse.Failure(
                            string.Empty,
                            new LiveChartError(LiveChartIpcErrorCodes.LimitExceeded, error.Message)),
                        stop).ConfigureAwait(false);
                    return;
                }
                catch (LiveChartWireException error)
                {
                    await WriteResponseAsync(
                        stream,
                        LiveChartCommandResponse.Failure(
                            string.Empty,
                            new LiveChartError(MapWireErrorCode(error.Problem), error.Message)),
                        stop).ConfigureAwait(false);
                    return;
                }
                catch (Exception error) when (error is OperationCanceledException or IOException)
                {
                    return;
                }

                if (line is null)
                {
                    return;
                }

                (LiveChartCommandResponse response, Task<int>? watch) = await ExecuteRequestAsync(stream, line, stop).ConfigureAwait(false);
                await WriteResponseAsync(stream, response, stop).ConfigureAwait(false);

                if (watch is not null)
                {
                    await WaitForPeerCloseAsync(watch, stop).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
        }
        finally
        {
            Untrack(stream);
        }
    }

    private async Task<(LiveChartCommandResponse Response, Task<int>? Watch)> ExecuteRequestAsync(
        NamedPipeServerStream stream,
        byte[] line,
        CancellationToken stop)
    {
        LiveChartCommandRequest request;
        try
        {
            request = LiveChartIpcWire.ParseRequest(line);
        }
        catch (LiveChartWireException error)
        {
            return (
                LiveChartCommandResponse.Failure(
                    string.Empty,
                    new LiveChartError(MapWireErrorCode(error.Problem), error.Message)),
                null);
        }

        LiveChartError? validationError = LiveChartIpcRequestValidator.ValidateEnvelope(request);
        if (validationError is not null)
        {
            return (LiveChartCommandResponse.Failure(request.RequestId ?? string.Empty, validationError), null);
        }

        using var work = CancellationTokenSource.CreateLinkedTokenSource(stop);
        work.CancelAfter(LiveChartIpcLimits.RequestTimeoutMs);

        byte[] watchBuffer = new byte[1];
        Task<int> watch = stream.ReadAsync(watchBuffer.AsMemory(), stop).AsTask();
        _ = watch.ContinueWith(
            finished =>
            {
                _ = finished.Exception;
                try
                {
                    work.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        try
        {
            LiveChartCommandResponse response = await _handler!.HandleAsync(request, work.Token).ConfigureAwait(false);
            return (response, watch);
        }
        catch (OperationCanceledException)
        {
            return (
                LiveChartCommandResponse.Failure(
                    request.RequestId,
                    new LiveChartError(LiveChartIpcErrorCodes.Timeout, "The live chart command timed out or was cancelled.")),
                watch);
        }
        catch (Exception)
        {
            return (
                LiveChartCommandResponse.Failure(
                    request.RequestId,
                    new LiveChartError(LiveChartIpcErrorCodes.InternalError, "The live chart host failed to execute the request.")),
                watch);
        }
    }

    private static async Task WriteResponseAsync(Stream stream, LiveChartCommandResponse response, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            bytes = LiveChartIpcWire.EncodeResponse(response);
        }
        catch (LiveChartWireException error) when (error.Problem == LiveChartWireProblem.TooLong)
        {
            bytes = LiveChartIpcWire.EncodeResponse(
                LiveChartCommandResponse.Failure(
                    response.RequestId,
                    new LiveChartError(LiveChartIpcErrorCodes.LimitExceeded, error.Message)));
        }

        await stream.WriteAsync(bytes.AsMemory(), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WaitForPeerCloseAsync(Task<int> watch, CancellationToken stop)
    {
        try
        {
            await watch.WaitAsync(TimeSpan.FromMilliseconds(LiveChartIpcLimits.DrainTimeoutMs), stop).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException or IOException)
        {
        }
    }

    private static string MapWireErrorCode(LiveChartWireProblem problem)
        => problem switch
        {
            LiveChartWireProblem.TooLong => LiveChartIpcErrorCodes.LimitExceeded,
            LiveChartWireProblem.VersionMismatch => LiveChartIpcErrorCodes.WireVersionMismatch,
            LiveChartWireProblem.DuplicateKey => LiveChartIpcErrorCodes.InvalidArgument,
            _ => LiveChartIpcErrorCodes.WireError,
        };
}
