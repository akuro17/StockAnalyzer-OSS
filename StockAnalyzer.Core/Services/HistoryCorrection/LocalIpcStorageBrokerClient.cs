using System;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Win32.SafeHandles;
using StockAnalyzer.Core.Models.HistoryCorrection;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Local-only authenticated IPC client for <see cref="IStorageBrokerClient"/>.
/// Verifies the pipe server process identity immediately after connecting and never allows
/// unverified auto-retry on uncertain commit outcomes.
/// </summary>
public sealed class LocalIpcStorageBrokerClient : IStorageBrokerClient
{
    private const string ActionSnapshot = "snapshot";
    private const string ActionPreview = "preview";
    private const string ActionConsentSummary = "consent_summary";
    private const string ActionCommit = "commit";
    private const string ActionClassB = "class_b";
    private const string ActionStatus = "status";

    private readonly StorageBrokerOptions _options;
    private readonly ILogger<LocalIpcStorageBrokerClient> _logger;

    public LocalIpcStorageBrokerClient(
        IOptions<StorageBrokerOptions> options,
        ILogger<LocalIpcStorageBrokerClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value ?? new StorageBrokerOptions();
        _logger = logger ?? NullLogger<LocalIpcStorageBrokerClient>.Instance;
    }

    public async Task<StorageBrokerSnapshotInfo> GetSnapshotInfoAsync(CancellationToken cancellationToken = default)
    {
        var fallback = new StorageBrokerSnapshotInfo(
            false, StorageBrokerErrorCode.AuthorityUnavailable, 0, null, false, 0, false, Array.Empty<string>());
        return await SendRequestAsync(ActionSnapshot, new { }, _options.ConnectTimeoutMs, fallback, cancellationToken).ConfigureAwait(false);
    }

    public async Task<StorageBrokerPreviewResult> PreviewHistoryCorrectionAsync(
        StorageBrokerPreviewRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fallback = new StorageBrokerPreviewResult(
            false, StorageBrokerErrorCode.AuthorityUnavailable, "Storage broker is unavailable.", null, null, null, 0, Array.Empty<string>(), 0, 0, 0);
        return await SendRequestAsync(ActionPreview, request, _options.PreviewTimeoutMs, fallback, cancellationToken).ConfigureAwait(false);
    }

    public async Task<StorageBrokerConsentSummary> FetchConsentSummaryAsync(
        string previewId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(previewId);
        var fallback = new StorageBrokerConsentSummary(
            false, StorageBrokerErrorCode.AuthorityUnavailable, "Storage broker is unavailable.", null, null, null, null, null, Array.Empty<string>(), 0, 0);
        return await SendRequestAsync(ActionConsentSummary, new { previewId }, _options.ConnectTimeoutMs, fallback, cancellationToken).ConfigureAwait(false);
    }

    public async Task<StorageBrokerTransactionResult> CommitHistoryCorrectionAsync(
        StorageBrokerCommitRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await SendCommitOrClassBAsync(ActionCommit, request, request.TransactionId, _options.CommitTimeoutMs, cancellationToken).ConfigureAwait(false);
    }

    public async Task<StorageBrokerTransactionResult> ExecuteClassBOperationAsync(
        StorageBrokerClassBRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await SendCommitOrClassBAsync(ActionClassB, request, request.TransactionId, _options.CommitTimeoutMs, cancellationToken).ConfigureAwait(false);
    }

    public async Task<StorageBrokerTransactionResult> GetTransactionStatusAsync(
        string transactionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transactionId);
        var fallback = new StorageBrokerTransactionResult(
            false, StorageBrokerErrorCode.AuthorityUnavailable, "Storage broker is unavailable.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
        return await SendRequestAsync(ActionStatus, new { transactionId }, _options.RecoveryTimeoutMs, fallback, cancellationToken).ConfigureAwait(false);
    }

    private async Task<StorageBrokerTransactionResult> SendCommitOrClassBAsync<TPayload>(
        string action,
        TPayload payload,
        string transactionId,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(_options.EndpointName))
        {
            return new StorageBrokerTransactionResult(
                false, StorageBrokerErrorCode.AuthorityUnavailable, "Storage broker is unavailable.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Max(500, timeoutMs));
        bool sentToServer = false;

        try
        {
            using var pipe = new NamedPipeClientStream(".", _options.EndpointName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token))
            {
                connectCts.CancelAfter(Math.Max(200, _options.ConnectTimeoutMs));
                await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            }

            if (!VerifyServerIdentity(pipe.SafePipeHandle, _options.ExpectedServiceIdentity, out string? reason))
            {
                return new StorageBrokerTransactionResult(
                    false, StorageBrokerErrorCode.UntrustedServer, reason ?? "Untrusted storage broker identity.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
            }

            string payloadJson = System.Text.Encoding.UTF8.GetString(StorageBrokerWireCodec.Serialize(payload));
            byte[] envelopeBytes = StorageBrokerWireCodec.Serialize(new StorageBrokerWireEnvelope(action, payloadJson));
            await StorageBrokerWireCodec.WriteFrameAsync(pipe, envelopeBytes, timeoutCts.Token).ConfigureAwait(false);
            sentToServer = true;

            byte[]? responseBytes = await StorageBrokerWireCodec.ReadFrameAsync(pipe, timeoutCts.Token).ConfigureAwait(false);
            if (responseBytes is null)
            {
                return new StorageBrokerTransactionResult(
                    false, StorageBrokerErrorCode.OutcomeUnknown, "Connection closed before broker reply; query transaction status.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
            }

            return StorageBrokerWireCodec.DeserializeStrict<StorageBrokerTransactionResult>(responseBytes);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return sentToServer
                ? new StorageBrokerTransactionResult(
                    false, StorageBrokerErrorCode.OutcomeUnknown, "Broker transaction timed out after submission; query transaction status.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false)
                : new StorageBrokerTransactionResult(
                    false, StorageBrokerErrorCode.AuthorityUnavailable, "Storage broker is unavailable.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (sentToServer)
            {
                return new StorageBrokerTransactionResult(
                    false, StorageBrokerErrorCode.OutcomeUnknown, "Operation canceled after submission; query transaction status.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
            }
            throw;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException)
        {
            _logger.LogWarning(ex, "Broker IPC call {Action} failed (sent={Sent})", action, sentToServer);
            return sentToServer
                ? new StorageBrokerTransactionResult(false, StorageBrokerErrorCode.OutcomeUnknown, "Broker connection interrupted after submission; query transaction status.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false)
                : new StorageBrokerTransactionResult(false, StorageBrokerErrorCode.AuthorityUnavailable, "Storage broker is unavailable.", transactionId, StorageBrokerTransactionState.Unknown, 0, null, false);
        }
    }

    private async Task<TResponse> SendRequestAsync<TRequest, TResponse>(
        string action,
        TRequest payload,
        int timeoutMs,
        TResponse unavailableFallback,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(_options.EndpointName))
        {
            return unavailableFallback;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Max(200, timeoutMs));

        try
        {
            using var pipe = new NamedPipeClientStream(".", _options.EndpointName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token))
            {
                connectCts.CancelAfter(Math.Max(200, _options.ConnectTimeoutMs));
                await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            }

            if (!VerifyServerIdentity(pipe.SafePipeHandle, _options.ExpectedServiceIdentity, out _))
            {
                return unavailableFallback;
            }

            string payloadJson = System.Text.Encoding.UTF8.GetString(StorageBrokerWireCodec.Serialize(payload));
            byte[] envelopeBytes = StorageBrokerWireCodec.Serialize(new StorageBrokerWireEnvelope(action, payloadJson));
            await StorageBrokerWireCodec.WriteFrameAsync(pipe, envelopeBytes, timeoutCts.Token).ConfigureAwait(false);

            byte[]? responseBytes = await StorageBrokerWireCodec.ReadFrameAsync(pipe, timeoutCts.Token).ConfigureAwait(false);
            return responseBytes is null
                ? unavailableFallback
                : StorageBrokerWireCodec.DeserializeStrict<TResponse>(responseBytes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Broker IPC call {Action} could not complete.", action);
            return unavailableFallback;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static bool VerifyServerIdentity(SafePipeHandle pipeHandle, string? expectedIdentity, out string? reason)
    {
        if (string.IsNullOrWhiteSpace(expectedIdentity))
        {
            // When no explicit service identity is configured (e.g. isolated local test), require the server to be the current user or LocalSystem/Admin/Service.
            if (!TryGetNamedPipeServerUserSid(pipeHandle, out SecurityIdentifier? serverSid, out string? err))
            {
                reason = err;
                return false;
            }

            using var current = WindowsIdentity.GetCurrent();
            if (current.User is not null && serverSid!.Equals(current.User))
            {
                reason = null;
                return true;
            }

            if (serverSid!.IsWellKnown(WellKnownSidType.LocalSystemSid)
                || serverSid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
            {
                reason = null;
                return true;
            }

            reason = "Pipe server SID does not match current user or trusted local authority.";
            return false;
        }

        if (!TryGetNamedPipeServerUserSid(pipeHandle, out SecurityIdentifier? actualSid, out string? sidErr))
        {
            reason = sidErr;
            return false;
        }

        SecurityIdentifier expectedSid;
        try
        {
            expectedSid = expectedIdentity.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
                ? new SecurityIdentifier(expectedIdentity)
                : (SecurityIdentifier)new NTAccount(expectedIdentity).Translate(typeof(SecurityIdentifier));
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or ArgumentException or SystemException)
        {
            reason = $"Configured ExpectedServiceIdentity '{expectedIdentity}' could not be resolved.";
            return false;
        }

        if (!actualSid!.Equals(expectedSid))
        {
            reason = "Pipe server identity mismatch (potential pipe squatting rejected).";
            return false;
        }

        reason = null;
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static bool TryGetNamedPipeServerUserSid(SafePipeHandle pipeHandle, out SecurityIdentifier? userSid, out string? error)
    {
        userSid = null;
        error = null;

        if (!GetNamedPipeServerProcessId(pipeHandle, out uint serverPid) || serverPid == 0)
        {
            error = $"GetNamedPipeServerProcessId failed ({Marshal.GetLastWin32Error()}).";
            return false;
        }

        const uint ProcessQueryLimitedInformation = 0x1000;
        const uint TokenQuery = 0x0008;
        const int TokenUserClass = 1;

        IntPtr hProcess = OpenProcess(ProcessQueryLimitedInformation, false, serverPid);
        if (hProcess == IntPtr.Zero)
        {
            error = $"OpenProcess failed ({Marshal.GetLastWin32Error()}).";
            return false;
        }

        try
        {
            if (!OpenProcessToken(hProcess, TokenQuery, out IntPtr hToken))
            {
                error = $"OpenProcessToken failed ({Marshal.GetLastWin32Error()}).";
                return false;
            }

            try
            {
                GetTokenInformation(hToken, TokenUserClass, IntPtr.Zero, 0, out uint needed);
                if (needed == 0)
                {
                    error = $"GetTokenInformation size query failed ({Marshal.GetLastWin32Error()}).";
                    return false;
                }

                IntPtr buffer = Marshal.AllocHGlobal((int)needed);
                try
                {
                    if (!GetTokenInformation(hToken, TokenUserClass, buffer, needed, out _))
                    {
                        error = $"GetTokenInformation failed ({Marshal.GetLastWin32Error()}).";
                        return false;
                    }

                    IntPtr sidPtr = Marshal.ReadIntPtr(buffer);
                    userSid = new SecurityIdentifier(sidPtr);
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseHandle(hToken);
            }
        }
        finally
        {
            CloseHandle(hProcess);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle Pipe, out uint ServerProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr TokenHandle,
        int TokenInformationClass,
        IntPtr TokenInformation,
        uint TokenInformationLength,
        out uint ReturnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
