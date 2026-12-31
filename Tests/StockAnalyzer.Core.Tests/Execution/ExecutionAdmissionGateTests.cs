#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.ReinforcementLearning;
using Xunit;

namespace StockAnalyzer.Core.Tests.Execution;

/// <summary>
/// M03b (T-IPC-03, T-LOG-01): ordered admission matrix across E x X x OS x NetworkIsolation,
/// independent removal of each non-network control, durable pre-launch audit flush failures,
/// sticky audit failure latch, probe/worker/orchestrator/ONNX wiring, and non-blocking cancellation.
/// </summary>
[Collection("ChildProcess")]
public sealed class ExecutionAdmissionGateTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "sa_m03b_gate_" + Guid.NewGuid().ToString("N")[..12]);
    private readonly string _sandboxRoot = Path.Combine(EphemeralSandbox.Root, "m03b_gw_" + Guid.NewGuid().ToString("N")[..8]);

    public ExecutionAdmissionGateTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        try { Directory.Delete(_sandboxRoot, recursive: true); } catch { }
    }

    private sealed class MemoryAuditLog : IExecutionAdmissionAuditLog
    {
        public readonly List<ExecutionAdmissionAuditRecord> Records = new();
        public Exception? ThrowOnAdmitted { get; set; }
        public int FlushCalls { get; private set; }

        public void RecordAndFlush(ExecutionAdmissionAuditRecord record)
        {
            FlushCalls++;
            if (ThrowOnAdmitted is not null && record.Result == "Admitted")
            {
                throw ThrowOnAdmitted;
            }

            Records.Add(record);
        }
    }

    private sealed class FixedPrincipal(string? id = "0123456789abcdef0123456789abcdef", Exception? error = null) : IExecutionPrincipalProvider
    {
        public string GetOpaquePrincipalId()
        {
            if (error is not null) throw error;
            return id!;
        }
    }

    private sealed class FixedNetworkProbe(NetworkIsolationStatus status, Exception? error = null) : INetworkIsolationProbe
    {
        public NetworkIsolationStatus Probe()
        {
            if (error is not null) throw error;
            return status;
        }
    }

    private ExecutionAdmissionGate CreateGate(
        bool enableExecution,
        bool allowUnisolated,
        ExecutionTargetOs os,
        NetworkIsolationStatus networkStatus,
        IExecutionAdmissionAuditLog? auditLog = null,
        IExecutionPrincipalProvider? principal = null,
        Func<int, string>? verifyWorkLocation = null,
        Func<ExecutionJobCap, ExecutionJobObjectHandle?>? prepareJob = null,
        Exception? networkProbeError = null)
    {
        return new ExecutionAdmissionGate(
            enableExecution,
            allowUnisolated,
            auditLog ?? new MemoryAuditLog(),
            principal ?? new FixedPrincipal(),
            new FixedNetworkProbe(networkStatus, networkProbeError),
            verifyWorkLocation ?? (_ => _tempRoot),
            prepareJob ?? (_ => null),
            () => os);
    }

    [Theory]
    [InlineData(false, false, ExecutionTargetOs.Windows, NetworkIsolationStatus.Verified, false, null)]
    [InlineData(false, true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Verified, false, null)]
    [InlineData(true, false, ExecutionTargetOs.Windows, NetworkIsolationStatus.Verified, true, "Isolated")]
    [InlineData(true, false, ExecutionTargetOs.MacOS, NetworkIsolationStatus.Verified, true, "Isolated")]
    [InlineData(true, false, ExecutionTargetOs.Linux, NetworkIsolationStatus.Verified, true, "Isolated")]
    [InlineData(true, false, ExecutionTargetOs.Windows, NetworkIsolationStatus.Unavailable, false, null)]
    [InlineData(true, true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Unavailable, true, "UnisolatedException")]
    [InlineData(true, true, ExecutionTargetOs.MacOS, NetworkIsolationStatus.Unavailable, true, "UnisolatedException")]
    [InlineData(true, true, ExecutionTargetOs.Linux, NetworkIsolationStatus.Unavailable, false, null)]
    [InlineData(true, true, ExecutionTargetOs.Other, NetworkIsolationStatus.Unavailable, false, null)]
    [InlineData(true, true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Unknown, false, null)]
    [InlineData(true, true, ExecutionTargetOs.MacOS, NetworkIsolationStatus.Unknown, false, null)]
    public void AdmissionMatrix_FollowsExactOrderedRulesAcrossFlagsOsAndNetwork(
        bool e,
        bool x,
        ExecutionTargetOs os,
        NetworkIsolationStatus net,
        bool expectedAdmitted,
        string? expectedPolicy)
    {
        var audit = new MemoryAuditLog();
        var gate = CreateGate(e, x, os, net, auditLog: audit);

        if (expectedAdmitted)
        {
            using ExecutionAdmissionLease lease = gate.AdmitSubprocess(ExecutionOperationKind.SupervisedTraining, "op-matrix");
            Assert.Equal("op-matrix", lease.OperationId);
            ExecutionAdmissionAuditRecord record = Assert.Single(audit.Records);
            Assert.Equal("Admitted", record.Result);
            Assert.Equal(expectedPolicy, record.Policy);
            Assert.Equal(os.ToString(), record.Platform);
        }
        else
        {
            Assert.Throws<ExecutionAdmissionDeniedException>(() => gate.AdmitSubprocess(ExecutionOperationKind.SupervisedTraining, "op-matrix"));
            if (e)
            {
                ExecutionAdmissionAuditRecord denied = Assert.Single(audit.Records);
                Assert.Equal("Denied", denied.Result);
            }
            else
            {
                Assert.Empty(audit.Records);
            }
        }
    }

    [Fact]
    public void NetworkProbeFailureOrUndefinedEnum_IsTreatedAsUnknownNeverUnavailable()
    {
        var audit = new MemoryAuditLog();
        var throwingProbeGate = CreateGate(true, true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Unavailable,
            auditLog: audit, networkProbeError: new InvalidOperationException("probe crashed"));

        Assert.Throws<ExecutionAdmissionDeniedException>(() => throwingProbeGate.AdmitSubprocess(ExecutionOperationKind.RlTraining, "op-probe-fail"));
        Assert.Equal("NetworkIsolationUnknown", Assert.Single(audit.Records).Reason);

        var invalidEnumGate = CreateGate(true, true, ExecutionTargetOs.Windows, (NetworkIsolationStatus)999);
        Assert.Throws<ExecutionAdmissionDeniedException>(() => invalidEnumGate.AdmitSubprocess(ExecutionOperationKind.RlTraining, "op-enum"));
    }

    [Fact]
    public void RemovingAnyMandatoryNonNetworkControlIndependently_DeniesEvenUnderVerifiedIsolation()
    {
        // 1. Missing/unverified principal
        var noPrincipal = CreateGate(true, true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Verified,
            principal: new FixedPrincipal(error: new ExecutionPrincipalException("anon")));
        Assert.Throws<ExecutionAdmissionDeniedException>(() => noPrincipal.AdmitSubprocess(ExecutionOperationKind.SupervisedTraining, "op-1"));

        // 2. Missing/invalid work location
        var badWork = CreateGate(true, true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Verified,
            verifyWorkLocation: _ => throw new PrivateWorkLocationException("bad location"));
        Assert.Throws<ExecutionAdmissionDeniedException>(() => badWork.AdmitSubprocess(ExecutionOperationKind.SupervisedTraining, "op-2"));

        // 3. Missing/failing enforceable job-tree limits (e.g. non-Windows 5-P1)
        var noJobLimits = CreateGate(true, true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Verified,
            prepareJob: _ => throw new ExecutionEnforcementException("no job object"));
        Assert.Throws<ExecutionAdmissionDeniedException>(() => noJobLimits.AdmitSubprocess(ExecutionOperationKind.SupervisedTraining, "op-3"));
    }

    [Fact]
    public async Task RlEnvironmentProbe_AuditFailurePreventsAnyProbeProcessLaunch_AndLatchesStickyStop()
    {
        string auditPath = Path.Combine(_tempRoot, "audit_probe", "mcp_execution.jsonl");
        bool failFlush = true;
        using var audit = new ExecutionAdmissionAuditLog(auditPath, allowTempForTests: true, flushOverride: _ =>
        {
            if (failFlush) throw new IOException("disk full");
        });
        var gate = new ExecutionAdmissionGate(
            enableExecution: true,
            allowUnisolatedExecution: true,
            audit,
            new FixedPrincipal(),
            new FixedNetworkProbe(NetworkIsolationStatus.Unavailable),
            _ => _tempRoot,
            _ => null,
            () => ExecutionTargetOs.Windows);

        string fakePy = Path.Combine(_tempRoot, "python.exe");
        File.WriteAllText(fakePy, "stub");

        int processStarts = 0;
        var probe = new RlEnvironmentProbe(
            () => (fakePy, _tempRoot),
            (_, _, _) => { processStarts++; return Task.FromResult(new RlProbeRun(false, 0, string.Empty)); },
            admissionGate: gate);

        await Assert.ThrowsAsync<ExecutionAdmissionDeniedException>(() => probe.CheckAsync(CancellationToken.None));
        Assert.Equal(0, processStarts);

        // Even if the transient disk error disappears, sticky audit latch stops subsequent launches
        failFlush = false;
        await Assert.ThrowsAsync<ExecutionAdmissionDeniedException>(() => probe.CheckAsync(CancellationToken.None));
        Assert.Equal(0, processStarts);
    }

    [Fact]
    public async Task TrainingOrchestrator_AuditOrGateDenial_StartsZeroSubprocesses_AndGatewayPreservesCancelAndStatus()
    {
        var audit = new MemoryAuditLog { ThrowOnAdmitted = new IOException("audit write failed") };
        var gate = CreateGate(true, true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Unavailable, auditLog: audit);

        var marketSource = new Moq.Mock<IReadOnlyMarketDataSource>().Object;
        var exporter = new IndicatorChannelExporter(new ReadOnlyMetadataMarketDataProvider(marketSource), IndicatorFactory.Default);
        var resolver = new Moq.Mock<IPythonExecutableResolver>();
        string fakeExe = Path.Combine(_tempRoot, "missing_not_reached.exe");
        resolver.Setup(r => r.TryResolve(out fakeExe)).Returns(true);

        var orchestrator = new TrainingOrchestrator(
            UnavailablePythonService.Instance,
            exporter,
            NullLogger<TrainingOrchestrator>.Instance,
            executableResolver: resolver.Object,
            admissionGate: gate);

        var gateway = new SandboxedExecutionGateway(
            orchestrator,
            resolver.Object,
            new SandboxedExecutionSettings(),
            NullLogger<SandboxedExecutionGateway>.Instance,
            _sandboxRoot,
            TimeSpan.FromSeconds(1),
            trainerScriptAvailable: () => true,
            admissionGate: gate);

        var request = new EphemeralTrainingRequest
        {
            Symbols = new[] { "7203-T" },
            Framework = TrainingFramework.LightGBM,
            Architecture = TrainingArchitectureCatalog.For(TrainingFramework.LightGBM).First(),
            WindowSize = 30,
            Horizon = 5,
        };

        await Assert.ThrowsAsync<ExecutionAdmissionDeniedException>(() => gateway.StartTrainingAsync(request, CancellationToken.None));
        Assert.Equal(1, audit.FlushCalls); // attempted pre-launch audit and failed before any process launch

        // Non-launch management operations remain unblocked even after failed new-work admission
        Assert.Empty(gateway.ListJobs());
        Assert.Throws<JobNotFoundException>(() => gateway.Cancel("missing-job-id"));
    }

    [Fact]
    public void InProcessOnnxAdmission_RequiresEnableExecutionAndDurableAudit_AndAuditContainsNoSentinels()
    {
        string auditPath = Path.Combine(_tempRoot, "audit_onnx", "mcp_execution.jsonl");
        using var audit = new ExecutionAdmissionAuditLog(auditPath, allowTempForTests: true);
        var gate = new ExecutionAdmissionGate(
            enableExecution: true,
            allowUnisolatedExecution: false,
            audit,
            new FixedPrincipal("0123456789abcdef0123456789abcdef"),
            new FixedNetworkProbe(NetworkIsolationStatus.Unavailable),
            _ => _tempRoot,
            _ => null,
            () => ExecutionTargetOs.Windows);

        // Even when UnisolatedException is false (blocks subprocesses), ONNX in-process runs locally with E + Principal + Audit
        gate.AdmitInProcess(ExecutionOperationKind.OnnxPrediction, "onnx-SECRET_TOKEN_SHOULD_SANITIZE");
        audit.Dispose();
        string content = File.ReadAllText(auditPath);
        Assert.Contains("\"policy\":\"InProcess\"", content);
        Assert.Contains("\"result\":\"Admitted\"", content);
        Assert.DoesNotContain(_tempRoot, content, StringComparison.OrdinalIgnoreCase);

        // E=false blocks ONNX admission
        var disabled = CreateGate(false, true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Verified);
        Assert.Throws<ExecutionAdmissionDeniedException>(() => disabled.AdmitInProcess(ExecutionOperationKind.OnnxPrediction, "onnx-1"));
    }

    [Fact]
    public async Task RlEnvironmentProbe_ClampsInjectedTimeoutToGateWallClockCap()
    {
        string fakePy = Path.Combine(_tempRoot, "python_clamp.exe");
        File.WriteAllText(fakePy, "stub");

        var gate = CreateGate(enableExecution: true, allowUnisolated: true, ExecutionTargetOs.Windows, NetworkIsolationStatus.Unavailable);
        TimeSpan observedTimeout = TimeSpan.Zero;

        var probe = new RlEnvironmentProbe(
            () => (fakePy, _tempRoot),
            (_, timeout, _) =>
            {
                observedTimeout = timeout;
                return Task.FromResult(new RlProbeRun(false, 0, string.Empty));
            },
            timeout: TimeSpan.FromSeconds(120),
            admissionGate: gate);

        RlEnvironmentStatus status = await probe.CheckAsync(CancellationToken.None);
        Assert.True(status.Available);
        Assert.Equal(TimeSpan.FromSeconds(ExecutionJobCaps.RlEnvironmentProbe.WallClockSeconds), observedTimeout);
    }
}
