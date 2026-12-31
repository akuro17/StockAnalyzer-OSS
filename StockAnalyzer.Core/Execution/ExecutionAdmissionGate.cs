using System;
using System.Runtime.InteropServices;

namespace StockAnalyzer.Core.Execution;

public enum ExecutionTargetOs
{
    Windows = 0,
    MacOS = 1,
    Linux = 2,
    Other = 3,
}

/// <summary>Raised when M03 execution admission refuses a launch, probe, or ONNX inference (fail closed).</summary>
public sealed class ExecutionAdmissionDeniedException : InvalidOperationException
{
    public ExecutionAdmissionDeniedException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>Resources verified and prepared for one admitted execution launch.</summary>
public sealed class ExecutionAdmissionLease : IDisposable
{
    private int _disposed;

    public ExecutionAdmissionLease(
        string operationId,
        ExecutionJobCap cap,
        string workRoot,
        ExecutionJobObjectHandle? jobObject)
    {
        OperationId = operationId;
        Cap = cap;
        WorkRoot = workRoot;
        JobObject = jobObject;
    }

    public string OperationId { get; }
    public ExecutionJobCap Cap { get; }
    public string WorkRoot { get; }
    public ExecutionJobObjectHandle? JobObject { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            JobObject?.Dispose();
        }
    }
}

public interface IExecutionAdmissionGate
{
    ExecutionAdmissionLease AdmitSubprocess(
        ExecutionOperationKind kind,
        string operationId,
        int? requestedDurationSeconds = null,
        long? requestedMemoryMiB = null);

    void AdmitInProcess(ExecutionOperationKind kind, string operationId);
}

/// <summary>
/// Enforces the ordered M03 admission matrix before any subprocess, environment probe, or ONNX execution runs:
/// (1) explicit --enable-execution, (2) mandatory non-network controls (verified principal, private work location,
/// enforceable job-tree limits), (3) network isolation or conditional Windows/macOS --allow-unisolated-execution,
/// and (4) flush-acknowledged durable audit record. Serializes audit failure and subsequent admissions.
/// </summary>
public sealed class ExecutionAdmissionGate : IExecutionAdmissionGate
{
    private const string PolicyIsolated = "Isolated";
    private const string PolicyUnisolatedException = "UnisolatedException";
    private const string PolicyInProcess = "InProcess";
    private const string PolicyDenied = "Denied";

    private readonly object _gate = new();
    private readonly bool _enableExecution;
    private readonly bool _allowUnisolatedExecution;
    private readonly IExecutionAdmissionAuditLog _auditLog;
    private readonly IExecutionPrincipalProvider _principalProvider;
    private readonly INetworkIsolationProbe _networkProbe;
    private readonly Func<int, string> _verifyWorkLocation;
    private readonly Func<ExecutionJobCap, ExecutionJobObjectHandle?> _prepareJobEnforcer;
    private readonly Func<ExecutionTargetOs> _detectOs;
    private readonly TimeProvider _timeProvider;

    private bool _auditStickyFailed;

    public ExecutionAdmissionGate(
        bool enableExecution,
        bool allowUnisolatedExecution,
        IExecutionAdmissionAuditLog auditLog,
        IExecutionPrincipalProvider principalProvider,
        INetworkIsolationProbe networkProbe)
        : this(
            enableExecution,
            allowUnisolatedExecution,
            auditLog,
            principalProvider,
            networkProbe,
            verifyWorkLocation: budget => PrivateWorkLocationValidator.EnsureVerifiedRoot(requiredRelativeBudget: budget),
            prepareJobEnforcer: cap => ExecutionJobObjectEnforcer.PrepareForSubprocess(cap),
            detectOs: DetectCurrentOs,
            timeProvider: TimeProvider.System)
    {
    }

    internal ExecutionAdmissionGate(
        bool enableExecution,
        bool allowUnisolatedExecution,
        IExecutionAdmissionAuditLog auditLog,
        IExecutionPrincipalProvider principalProvider,
        INetworkIsolationProbe networkProbe,
        Func<int, string> verifyWorkLocation,
        Func<ExecutionJobCap, ExecutionJobObjectHandle?> prepareJobEnforcer,
        Func<ExecutionTargetOs> detectOs,
        TimeProvider? timeProvider = null)
    {
        _enableExecution = enableExecution;
        _allowUnisolatedExecution = allowUnisolatedExecution;
        _auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
        _principalProvider = principalProvider ?? throw new ArgumentNullException(nameof(principalProvider));
        _networkProbe = networkProbe ?? throw new ArgumentNullException(nameof(networkProbe));
        _verifyWorkLocation = verifyWorkLocation ?? throw new ArgumentNullException(nameof(verifyWorkLocation));
        _prepareJobEnforcer = prepareJobEnforcer ?? throw new ArgumentNullException(nameof(prepareJobEnforcer));
        _detectOs = detectOs ?? throw new ArgumentNullException(nameof(detectOs));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public ExecutionAdmissionLease AdmitSubprocess(
        ExecutionOperationKind kind,
        string operationId,
        int? requestedDurationSeconds = null,
        long? requestedMemoryMiB = null)
    {
        string safeOpId = SanitizeOperationId(operationId);

        lock (_gate)
        {
            if (!_enableExecution)
            {
                throw new ExecutionAdmissionDeniedException("Execution is disabled (--enable-execution is required).");
            }

            if (_auditStickyFailed)
            {
                throw new ExecutionAdmissionDeniedException("Execution admission audit failed; further admissions are stopped.");
            }

            ExecutionTargetOs os = _detectOs();
            string osName = os.ToString();

            // 1. Validate classification & fixed caps.
            ExecutionJobCap cap;
            try
            {
                ExecutionJobCaps.ValidateWithinCap(kind, requestedDurationSeconds, requestedMemoryMiB);
                cap = ExecutionJobCaps.GetRequiredSubprocessCap(kind);
            }
            catch (ExecutionEnforcementException ex)
            {
                TryRecordDenial(PolicyDenied, osName, "UnclassifiedOrOverCap", safeOpId);
                throw new ExecutionAdmissionDeniedException("Execution request is unclassified or exceeds resource limits.", ex);
            }

            // 2. Mandatory non-network control: verified principal.
            string principalId;
            try
            {
                principalId = _principalProvider.GetOpaquePrincipalId();
                if (string.IsNullOrWhiteSpace(principalId))
                {
                    throw new ExecutionPrincipalException("Verified principal identifier is blank.");
                }
            }
            catch (Exception ex) when (ex is ExecutionPrincipalException or UnauthorizedAccessException)
            {
                TryRecordDenialWithPrincipal("unverified", PolicyDenied, osName, "PrincipalUnverified", safeOpId);
                throw new ExecutionAdmissionDeniedException("Execution principal could not be verified.", ex);
            }

            // 3. Mandatory non-network control: private work location.
            int relativeBudget = kind == ExecutionOperationKind.SupervisedTraining
                ? ExecutionLimits.SupervisedLongestRelativePathChars
                : ExecutionLimits.RlLongestRelativePathChars;
            string workRoot;
            try
            {
                workRoot = _verifyWorkLocation(relativeBudget);
                if (string.IsNullOrWhiteSpace(workRoot))
                {
                    throw new PrivateWorkLocationException("Verified private work location is unavailable.");
                }
            }
            catch (Exception ex) when (ex is PrivateWorkLocationException or IOException or UnauthorizedAccessException)
            {
                TryRecordDenialWithPrincipal(principalId, PolicyDenied, osName, "WorkLocationUnverified", safeOpId);
                throw new ExecutionAdmissionDeniedException("Private execution work location verification failed.", ex);
            }

            // 4. Mandatory non-network control: enforceable job-tree resource limits.
            ExecutionJobObjectHandle? jobHandle = null;
            try
            {
                jobHandle = _prepareJobEnforcer(cap);
            }
            catch (Exception ex) when (ex is ExecutionEnforcementException or PlatformNotSupportedException)
            {
                TryRecordDenialWithPrincipal(principalId, PolicyDenied, osName, "JobLimitsUnavailable", safeOpId);
                throw new ExecutionAdmissionDeniedException("Enforceable job-tree resource limits are unavailable.", ex);
            }

            // 5. Network isolation / conditional Windows+macOS exception check.
            NetworkIsolationStatus netStatus;
            try
            {
                netStatus = _networkProbe.Probe();
                if (!Enum.IsDefined(netStatus))
                {
                    netStatus = NetworkIsolationStatus.Unknown;
                }
            }
            catch
            {
                // Failed or indeterminate probe is Unknown, NEVER Unavailable.
                netStatus = NetworkIsolationStatus.Unknown;
            }

            string policy;
            string reason;
            if (netStatus == NetworkIsolationStatus.Verified)
            {
                policy = PolicyIsolated;
                reason = "NetworkIsolationVerified";
            }
            else if (netStatus == NetworkIsolationStatus.Unavailable
                     && os is ExecutionTargetOs.Windows or ExecutionTargetOs.MacOS
                     && _enableExecution
                     && _allowUnisolatedExecution)
            {
                policy = PolicyUnisolatedException;
                reason = "AllowUnisolatedExecution";
            }
            else
            {
                jobHandle?.Dispose();
                string denyReason = netStatus == NetworkIsolationStatus.Unknown
                    ? "NetworkIsolationUnknown"
                    : "NetworkIsolationRequired";
                TryRecordDenialWithPrincipal(principalId, PolicyDenied, osName, denyReason, safeOpId);
                throw new ExecutionAdmissionDeniedException(
                    netStatus == NetworkIsolationStatus.Unknown
                        ? "Network isolation status is unknown; execution is denied."
                        : "Network isolation is required for execution on this host and launch configuration.");
            }

            // 6. Durable pre-launch audit flush acknowledgment.
            try
            {
                _auditLog.RecordAndFlush(new ExecutionAdmissionAuditRecord(
                    _timeProvider.GetUtcNow(),
                    principalId,
                    safeOpId,
                    osName,
                    policy,
                    reason,
                    "Admitted"));
            }
            catch (Exception ex)
            {
                _auditStickyFailed = true;
                jobHandle?.Dispose();
                throw new ExecutionAdmissionDeniedException("Durable execution admission audit failed; launch denied.", ex);
            }

            return new ExecutionAdmissionLease(safeOpId, cap, workRoot, jobHandle);
        }
    }

    public void AdmitInProcess(ExecutionOperationKind kind, string operationId)
    {
        string safeOpId = SanitizeOperationId(operationId);

        lock (_gate)
        {
            if (!_enableExecution)
            {
                throw new ExecutionAdmissionDeniedException("Execution is disabled (--enable-execution is required).");
            }

            if (_auditStickyFailed)
            {
                throw new ExecutionAdmissionDeniedException("Execution admission audit failed; further admissions are stopped.");
            }

            if (kind != ExecutionOperationKind.OnnxPrediction)
            {
                TryRecordDenial(PolicyDenied, _detectOs().ToString(), "UnclassifiedInProcess", safeOpId);
                throw new ExecutionAdmissionDeniedException("In-process execution operation is unclassified.");
            }

            string osName = _detectOs().ToString();
            string principalId;
            try
            {
                principalId = _principalProvider.GetOpaquePrincipalId();
                if (string.IsNullOrWhiteSpace(principalId))
                {
                    throw new ExecutionPrincipalException("Verified principal identifier is blank.");
                }
            }
            catch (Exception ex) when (ex is ExecutionPrincipalException or UnauthorizedAccessException)
            {
                TryRecordDenialWithPrincipal("unverified", PolicyDenied, osName, "PrincipalUnverified", safeOpId);
                throw new ExecutionAdmissionDeniedException("Execution principal could not be verified.", ex);
            }

            try
            {
                _auditLog.RecordAndFlush(new ExecutionAdmissionAuditRecord(
                    _timeProvider.GetUtcNow(),
                    principalId,
                    safeOpId,
                    osName,
                    PolicyInProcess,
                    "OnnxPrediction",
                    "Admitted"));
            }
            catch (Exception ex)
            {
                _auditStickyFailed = true;
                throw new ExecutionAdmissionDeniedException("Durable execution admission audit failed; execution denied.", ex);
            }
        }
    }

    private void TryRecordDenial(string policy, string platform, string reason, string operationId)
    {
        string principalId = "unverified";
        try
        {
            string resolved = _principalProvider.GetOpaquePrincipalId();
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                principalId = resolved;
            }
        }
        catch
        {
        }

        TryRecordDenialWithPrincipal(principalId, policy, platform, reason, operationId);
    }

    private void TryRecordDenialWithPrincipal(string principalId, string policy, string platform, string reason, string operationId)
    {
        try
        {
            _auditLog.RecordAndFlush(new ExecutionAdmissionAuditRecord(
                _timeProvider.GetUtcNow(),
                principalId,
                operationId,
                platform,
                policy,
                reason,
                "Denied"));
        }
        catch
        {
            _auditStickyFailed = true;
        }
    }

    private static ExecutionTargetOs DetectCurrentOs()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return ExecutionTargetOs.Windows;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return ExecutionTargetOs.MacOS;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return ExecutionTargetOs.Linux;
        return ExecutionTargetOs.Other;
    }

    private static string SanitizeOperationId(string? operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId))
        {
            return "op-unspecified";
        }

        Span<char> buffer = stackalloc char[Math.Min(operationId.Length, 64)];
        int count = 0;
        foreach (char c in operationId)
        {
            if (count >= buffer.Length) break;
            buffer[count++] = char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_';
        }

        return count == 0 ? "op-unspecified" : new string(buffer[..count]);
    }
}
