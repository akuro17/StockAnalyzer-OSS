using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.LiveChartIpc;

/// <summary>
/// Current-user Named Pipe client for invoking the Avalonia GUI Live Chart IPC host.
/// Enforces pre-send size validation, bounded connect/request timeouts, and canonical absent-pipe error mapping.
/// </summary>
public static class LiveChartIpcPipeClient
{
    /// <summary>Returns true when a host accepts a connection on <paramref name="pipeName"/> within the connect timeout.</summary>
    public static async Task<bool> ProbeAsync(
        string pipeName,
        CancellationToken cancellationToken,
        int connectTimeoutMs = LiveChartIpcLimits.ConnectTimeoutMs)
    {
        try
        {
            using NamedPipeClientStream client = NewClient(pipeName);
            await client.ConnectAsync(connectTimeoutMs, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Sends a single validated request and returns the parsed response envelope.
    /// Absent pipe failures always map to <see cref="LiveChartIpcErrorCodes.AppNotRunning"/>.
    /// </summary>
    public static async Task<LiveChartCommandResponse> SendAsync(
        string pipeName,
        LiveChartCommandRequest request,
        CancellationToken cancellationToken,
        int connectTimeoutMs = LiveChartIpcLimits.ConnectTimeoutMs,
        int requestTimeoutMs = LiveChartIpcLimits.RequestTimeoutMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(request);

        LiveChartError? validationError = LiveChartIpcRequestValidator.ValidateEnvelope(request);
        if (validationError is not null)
        {
            return LiveChartCommandResponse.Failure(request.RequestId ?? string.Empty, validationError);
        }

        byte[] encoded;
        try
        {
            encoded = LiveChartIpcWire.EncodeRequest(request);
        }
        catch (LiveChartWireException error) when (error.Problem == LiveChartWireProblem.TooLong)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.LimitExceeded, error.Message));
        }
        catch (LiveChartWireException error)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(
                    error.Problem == LiveChartWireProblem.DuplicateKey
                        ? LiveChartIpcErrorCodes.InvalidArgument
                        : LiveChartIpcErrorCodes.WireError,
                    error.Message));
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, error.Message));
        }

        using NamedPipeClientStream client = NewClient(pipeName);
        try
        {
            await client.ConnectAsync(connectTimeoutMs, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(
                    LiveChartIpcErrorCodes.AppNotRunning,
                    "No running StockAnalyzer.Avalonia live chart IPC host was found.",
                    Hint: LiveChartIpcErrorCodes.AppNotRunningHint));
        }

        using var requestLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestLimit.CancelAfter(requestTimeoutMs);

        try
        {
            await client.WriteAsync(encoded.AsMemory(), requestLimit.Token).ConfigureAwait(false);
            await client.FlushAsync(requestLimit.Token).ConfigureAwait(false);

            byte[]? responseLine = await LiveChartIpcWire.ReadLineAsync(
                client,
                LiveChartIpcLimits.MaxLineBytes,
                requestLimit.Token).ConfigureAwait(false);

            if (responseLine is null)
            {
                return LiveChartCommandResponse.Failure(
                    request.RequestId,
                    new LiveChartError(LiveChartIpcErrorCodes.WireError, "The live chart host closed the pipe without a response."));
            }

            return LiveChartIpcWire.ParseResponse(responseLine);
        }
        catch (LiveChartWireException error)
        {
            string code = error.Problem switch
            {
                LiveChartWireProblem.TooLong => LiveChartIpcErrorCodes.LimitExceeded,
                LiveChartWireProblem.VersionMismatch => LiveChartIpcErrorCodes.WireVersionMismatch,
                LiveChartWireProblem.DuplicateKey => LiveChartIpcErrorCodes.InvalidArgument,
                _ => LiveChartIpcErrorCodes.WireError,
            };
            return LiveChartCommandResponse.Failure(request.RequestId, new LiveChartError(code, error.Message));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.Timeout, $"The live chart IPC request timed out after {requestTimeoutMs} ms."));
        }
        catch (IOException ex)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.WireError, $"Pipe I/O failed: {ex.Message}"));
        }
    }

    private static NamedPipeClientStream NewClient(string pipeName)
        => new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
}
