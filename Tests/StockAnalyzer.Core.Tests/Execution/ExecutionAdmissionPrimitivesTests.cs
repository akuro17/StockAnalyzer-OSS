#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.ReinforcementLearning;
using Xunit;

namespace StockAnalyzer.Core.Tests.Execution;

/// <summary>
/// M03a: unit and real-process verification of Core execution admission primitives (§1–§5)
/// before M03b wires the CLI flags and admission gate.
/// </summary>
[Collection("ChildProcess")]
public sealed class ExecutionAdmissionPrimitivesTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "sa_m03a_" + Guid.NewGuid().ToString("N")[..12]);

    public ExecutionAdmissionPrimitivesTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    private static ExecutionAdmissionAuditRecord SampleRecord(string op = "op-1", string result = "Admitted") =>
        new(DateTimeOffset.UtcNow, "0123456789abcdef0123456789abcdef", op, "Windows", "Isolated", "Verified", result);

    // ---- §1 Durable audit sink -----------------------------------------------------------------------------

    [Fact]
    public void AuditLog_DefaultPathIsUnderLocalAppData_NotDataOrTemp()
    {
        string path = ExecutionAdmissionAuditLog.ResolveDefaultPath();
        Assert.EndsWith(Path.Combine(PathDiscovery.TempFolderName, ExecutionAdmissionAuditLog.DefaultFolderName, ExecutionAdmissionAuditLog.DefaultFileName), path);
        ExecutionAdmissionAuditLog.ValidateAuditPath(path);
    }

    [Fact]
    public void AuditLog_RejectsDataTempRelativeAndDirectoryPaths()
    {
        string dataPath = Path.Combine(PathDiscovery.ResolveDataPathWithoutCreating(null, "Data"), "audit.jsonl");
        string tempPath = Path.Combine(Path.GetTempPath(), "sa_bad_audit.jsonl");

        Assert.Throws<ExecutionAuditException>(() => new ExecutionAdmissionAuditLog(dataPath));
        Assert.Throws<ExecutionAuditException>(() => new ExecutionAdmissionAuditLog(tempPath));
        Assert.Throws<ExecutionAuditException>(() => new ExecutionAdmissionAuditLog("relative/audit.jsonl"));
        Assert.Throws<ExecutionAuditException>(() => new ExecutionAdmissionAuditLog(" " + Path.Combine(Path.GetPathRoot(_tempRoot)!, "a.jsonl")));
        Assert.Throws<ExecutionAuditException>(() => new ExecutionAdmissionAuditLog(_tempRoot));
    }

    [Fact]
    public void AuditLog_WritesUtf8NoBomLfJsonl_RotatesSequentially_AndFailsClosedAtTotalCapWithoutDeleting()
    {
        string dir = Path.Combine(_tempRoot, "audit_rot");
        string path = Path.Combine(dir, "mcp_execution.jsonl");
        int lineLen = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(new
        {
            utc = DateTimeOffset.UtcNow.ToString("O"),
            principalId = "0123456789abcdef0123456789abcdef",
            operationId = "op-000",
            platform = "Windows",
            policy = "Isolated",
            reason = "Verified",
            result = "Admitted",
        })) + 1;

        long maxFile = lineLen + 20;
        long maxTotal = maxFile * 3;
        using var log = new ExecutionAdmissionAuditLog(path, maxFileBytes: maxFile, maxTotalBytes: maxTotal, maxFiles: 3, allowTempForTests: true);

        log.RecordAndFlush(SampleRecord("op-001"));
        log.RecordAndFlush(SampleRecord("op-002")); // rotates op-001 -> .001.jsonl
        log.RecordAndFlush(SampleRecord("op-003")); // rotates op-002 -> .002.jsonl

        // Now archives (.001, .002) + active (op-003): next write exceeds maxFiles/maxTotal => fail closed without deleting
        Assert.Throws<ExecutionAuditException>(() => log.RecordAndFlush(SampleRecord("op-004")));
        // Sticky failure: even a smaller or subsequent write remains blocked
        Assert.Throws<ExecutionAuditException>(() => log.RecordAndFlush(SampleRecord("op-005")));

        byte[] activeBytes = File.ReadAllBytes(path);
        Assert.False(activeBytes.Length >= 3 && activeBytes[0] == 0xEF && activeBytes[1] == 0xBB && activeBytes[2] == 0xBF);
        Assert.DoesNotContain((byte)'\r', activeBytes);
        Assert.True(File.Exists(Path.Combine(dir, "mcp_execution.001.jsonl")));
        Assert.True(File.Exists(Path.Combine(dir, "mcp_execution.002.jsonl")));

        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(activeBytes).TrimEnd('\n'));
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "operationId", "platform", "policy", "principalId", "reason", "result", "utc" }, keys);
    }

    [Fact]
    public void AuditLog_MissingActiveFileWithMaxArchiveCount_RefusesCreationFailClosed()
    {
        string dir = Path.Combine(_tempRoot, "audit_saturated_no_active");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "mcp_execution.001.jsonl"), "{}\n");
        File.WriteAllText(Path.Combine(dir, "mcp_execution.002.jsonl"), "{}\n");

        string path = Path.Combine(dir, "mcp_execution.jsonl");
        using var log = new ExecutionAdmissionAuditLog(path, maxFileBytes: 1024, maxTotalBytes: 4096, maxFiles: 2, allowTempForTests: true);

        Assert.Throws<ExecutionAuditException>(() => log.RecordAndFlush(SampleRecord("op-over-limit")));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void AuditLog_FlushFailureTriggersStickyFailureLatch()
    {
        string path = Path.Combine(_tempRoot, "audit_flush", "mcp_execution.jsonl");
        int flushCalls = 0;
        using var log = new ExecutionAdmissionAuditLog(path, allowTempForTests: true, flushOverride: _ =>
        {
            flushCalls++;
            throw new IOException("simulated flush failure");
        });

        Assert.Throws<ExecutionAuditException>(() => log.RecordAndFlush(SampleRecord("op-1")));
        Assert.Throws<ExecutionAuditException>(() => log.RecordAndFlush(SampleRecord("op-2")));
        Assert.Equal(1, flushCalls);
    }

    [Fact]
    public void AuditLog_RejectsSymlinkOrJunctionInPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string realDir = Path.Combine(_tempRoot, "real_audit_target");
        string linkDir = Path.Combine(_tempRoot, "link_audit");
        Directory.CreateDirectory(realDir);
        CreateJunction(linkDir, realDir);

        Assert.Throws<ExecutionAuditException>(() =>
            new ExecutionAdmissionAuditLog(Path.Combine(linkDir, "mcp_execution.jsonl"), allowTempForTests: true));
    }

    private static void CreateJunction(string linkPath, string targetPath)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }

    // ---- §2 Verified principal -----------------------------------------------------------------------------

    [Fact]
    public void PrincipalProvider_IsStableWithinProcess_ChangesAcrossSalts_AndIs32LowerHex()
    {
        var p1 = new ExecutionPrincipalProvider();
        var p2 = new ExecutionPrincipalProvider();

        string id1a = p1.GetOpaquePrincipalId();
        string id1b = p1.GetOpaquePrincipalId();
        string id2 = p2.GetOpaquePrincipalId();

        Assert.Equal(32, id1a.Length);
        Assert.Matches("^[0-9a-f]{32}$", id1a);
        Assert.Equal(id1a, id1b);
        Assert.NotEqual(id1a, id2);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void PrincipalProvider_RejectsUnauthenticatedAnonymousOrGuestIdentities(bool auth, bool anon, bool guest)
    {
        var sid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        Assert.Throws<ExecutionPrincipalException>(() =>
            ExecutionPrincipalProvider.ValidateWindowsIdentity(auth, anon, guest, sid));
    }

    [Theory]
    [InlineData(WellKnownSidType.AnonymousSid)]
    [InlineData(WellKnownSidType.WorldSid)]
    [InlineData(WellKnownSidType.BuiltinGuestsSid)]
    [InlineData(WellKnownSidType.NullSid)]
    public void PrincipalProvider_RejectsWellKnownNonPersonalSids(WellKnownSidType wellKnown)
    {
        var sid = new SecurityIdentifier(wellKnown, null);
        Assert.Throws<ExecutionPrincipalException>(() =>
            ExecutionPrincipalProvider.ValidateWindowsIdentity(true, false, false, sid));
    }

    // ---- §3 Private work location --------------------------------------------------------------------------

    [Fact]
    public void PrivateWorkLocation_WindowsValidatesOwnerAndRejectsSymlinkAndOverlongRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string okRoot = Path.Combine(_tempRoot, "priv_ok");
        string resolved = PrivateWorkLocationValidator.EnsureWindowsRoot(okRoot, ExecutionLimits.SupervisedLongestRelativePathChars);
        Assert.True(Directory.Exists(resolved));

        string realDir = Path.Combine(_tempRoot, "priv_real");
        string linkDir = Path.Combine(_tempRoot, "priv_link");
        Directory.CreateDirectory(realDir);
        CreateJunction(linkDir, realDir);
        Assert.Throws<PrivateWorkLocationException>(() =>
            PrivateWorkLocationValidator.EnsureWindowsRoot(Path.Combine(linkDir, "sub"), ExecutionLimits.SupervisedLongestRelativePathChars));

        string overlong = Path.Combine(_tempRoot, new string('a', 120));
        Assert.Throws<PrivateWorkLocationException>(() =>
            PrivateWorkLocationValidator.EnsureWindowsRoot(overlong, ExecutionLimits.SupervisedLongestRelativePathChars));
    }

    [Fact]
    public void PrivateWorkLocation_UnixCoreEnforcesEsc04B_XdgNoFallbackAndFallback0700()
    {
        const UnixFileMode mode0700 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode mode0755 = mode0700 | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        var created = new HashSet<string>(StringComparer.Ordinal);
        var entries = new Dictionary<string, PrivateWorkLocationValidator.UnixEntryMetadata>(StringComparer.Ordinal)
        {
            ["/run/user/1000"] = new(true, true, false, 1000, mode0700),
            ["/run/user/bad_mode"] = new(true, true, false, 1000, mode0755),
            ["/run/user/bad_uid"] = new(true, true, false, 999, mode0700),
            ["/run/user/symlink"] = new(true, true, true, 1000, mode0700),
            ["/tmp"] = new(true, true, false, 0, mode0755),
        };

        PrivateWorkLocationValidator.UnixEntryMetadata Inspect(string path) =>
            entries.TryGetValue(path, out var meta) ? meta : new(false, false, false, uint.MaxValue, UnixFileMode.None);

        void CreatePrivate(string path)
        {
            created.Add(path);
            entries[path] = new(true, true, false, 1000, mode0700);
        }

        // Valid XDG_RUNTIME_DIR
        string xdgOk = PrivateWorkLocationValidator.EnsureUnixRootCore("/run/user/1000", "/tmp", 82, 1000, Inspect, CreatePrivate);
        Assert.Equal($"/run/user/1000/{PathDiscovery.TempFolderName}/{EphemeralSandbox.FolderName}", xdgOk);
        Assert.Contains(xdgOk, created);

        // Present but invalid/empty XDG_RUNTIME_DIR MUST fail closed without falling back to /tmp
        Assert.Throws<PrivateWorkLocationException>(() => PrivateWorkLocationValidator.EnsureUnixRootCore("", "/tmp", 82, 1000, Inspect, CreatePrivate));
        Assert.Throws<PrivateWorkLocationException>(() => PrivateWorkLocationValidator.EnsureUnixRootCore("relative/xdg", "/tmp", 82, 1000, Inspect, CreatePrivate));
        Assert.Throws<PrivateWorkLocationException>(() => PrivateWorkLocationValidator.EnsureUnixRootCore("/run/user/bad_mode", "/tmp", 82, 1000, Inspect, CreatePrivate));
        Assert.Throws<PrivateWorkLocationException>(() => PrivateWorkLocationValidator.EnsureUnixRootCore("/run/user/bad_uid", "/tmp", 82, 1000, Inspect, CreatePrivate));
        Assert.Throws<PrivateWorkLocationException>(() => PrivateWorkLocationValidator.EnsureUnixRootCore("/run/user/symlink", "/tmp", 82, 1000, Inspect, CreatePrivate));

        // Absent XDG_RUNTIME_DIR falls back under OS temp with 0700 + matching UID
        string fallback = PrivateWorkLocationValidator.EnsureUnixRootCore(null, "/tmp", 82, 1000, Inspect, CreatePrivate);
        Assert.Equal($"/tmp/{PathDiscovery.TempFolderName}/{EphemeralSandbox.FolderName}", fallback);
    }

    // ---- §4 Child environment allowlist & §5 Enforceable Job Object + fixed caps ---------------------------

    [Fact]
    public void JobCaps_MatchConfirmedFourKindCaps_AndRejectUnclassifiedOrOverCap()
    {
        Assert.Equal((1800, 2048, 16), (ExecutionJobCaps.SupervisedTraining.WallClockSeconds, ExecutionJobCaps.SupervisedTraining.MemoryMiB, ExecutionJobCaps.SupervisedTraining.MaxActiveProcesses));
        Assert.Equal((1800, 2048, 16), (ExecutionJobCaps.PortfolioRlTraining.WallClockSeconds, ExecutionJobCaps.PortfolioRlTraining.MemoryMiB, ExecutionJobCaps.PortfolioRlTraining.MaxActiveProcesses));
        Assert.Equal((300, 1024, 8), (ExecutionJobCaps.RlTraining.WallClockSeconds, ExecutionJobCaps.RlTraining.MemoryMiB, ExecutionJobCaps.RlTraining.MaxActiveProcesses));
        Assert.Equal((20, 512, 4), (ExecutionJobCaps.RlEnvironmentProbe.WallClockSeconds, ExecutionJobCaps.RlEnvironmentProbe.MemoryMiB, ExecutionJobCaps.RlEnvironmentProbe.MaxActiveProcesses));

        Assert.Throws<ExecutionEnforcementException>(() => ExecutionJobCaps.GetRequiredSubprocessCap(ExecutionOperationKind.Unclassified));
        Assert.Throws<ExecutionEnforcementException>(() => ExecutionJobCaps.GetRequiredSubprocessCap(ExecutionOperationKind.OnnxPrediction));
        Assert.Throws<ExecutionEnforcementException>(() => ExecutionJobCaps.GetRequiredSubprocessCap((ExecutionOperationKind)999));

        Assert.Throws<ExecutionEnforcementException>(() => ExecutionJobCaps.ValidateWithinCap(ExecutionOperationKind.RlTraining, requestedSeconds: 301));
        Assert.Throws<ExecutionEnforcementException>(() => ExecutionJobCaps.ValidateWithinCap(ExecutionOperationKind.RlEnvironmentProbe, requestedMemoryMiB: 513));
    }

    [Fact]
    public void ChildEnvironmentAllowlist_StripsForbiddenHostVariables_AndSetsJobTempAndResourceLimits()
    {
        string jobDir = Path.Combine(_tempRoot, "job_env");
        var start = new ProcessStartInfo("python");
        start.Environment["HTTP_PROXY"] = "http://evil:8080";
        start.Environment["HTTPS_PROXY"] = "https://evil:8443";
        start.Environment["PYTHONPATH"] = "C:\\evil\\site";
        start.Environment["PYTHONHOME"] = "C:\\evil\\home";
        start.Environment["GITHUB_TOKEN"] = "secret_token";
        start.Environment["LD_PRELOAD"] = "/evil.so";

        var limits = new TrainingResourceLimits(1, 16, 256, 10_000, 5, 64, 4, 1800);
        ChildEnvironmentAllowlist.Apply(start, jobDir, ExecutionOperationKind.SupervisedTraining, @"C:\Py\python.exe", resourceLimits: limits);

        foreach (string forbidden in ChildEnvironmentAllowlist.ForbiddenVariables)
        {
            Assert.False(start.Environment.ContainsKey(forbidden), $"Forbidden var {forbidden} leaked.");
        }

        Assert.Equal("utf-8", start.Environment[PythonChildEnvironment.IoEncodingVariable]);
        Assert.Equal("1", start.Environment[PythonChildEnvironment.NoBytecodeVariable]);
        Assert.Equal("1800", start.Environment["SA_MAX_RUN_DURATION_SECONDS"]);
        Assert.StartsWith(Path.GetFullPath(jobDir), start.Environment["TEMP"]!, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetFullPath(jobDir), start.Environment["HOME"]!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void JobObjectEnforcer_FailureToAssignKillsProcessTreeAndThrows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<ExecutionEnforcementException>(() => ExecutionJobObjectEnforcer.PrepareForSubprocess(ExecutionJobCaps.RlEnvironmentProbe));
            return;
        }

        var job = ExecutionJobObjectEnforcer.PrepareForSubprocess(ExecutionJobCaps.RlEnvironmentProbe);
        // Dispose handle before Assign so AssignProcessToJobObject fails with invalid handle and kills the started process
        job.Dispose();

        var start = new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start)!;
        Assert.Throws<ExecutionEnforcementException>(() => ExecutionJobObjectEnforcer.AssignOrTerminateTree(job, process));
        Assert.True(process.WaitForExit(3000));
    }

    [Fact]
    public async Task RealWindowsPython_StartsAndImportsCoreModulesUnderAllowlistAndEnforceableJobObject()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var candidates = new List<(string Python, ExecutionOperationKind Kind, string ImportCode)>();
        if (PythonInterpreterLocator.TryResolveExecutable(out string embeddedPython) && File.Exists(embeddedPython))
        {
            candidates.Add((embeddedPython, ExecutionOperationKind.SupervisedTraining, "import sys, os, json, pathlib; print(os.environ.get('PYTHONPATH','NONE'))"));
        }

        try
        {
            var (_, _, venvPython) = RlWorkerProcess.ResolveInterpreter(RlFiles.TrainerScript);
            if (File.Exists(venvPython))
            {
                candidates.Add((venvPython, ExecutionOperationKind.RlEnvironmentProbe, "import sys, os, gymnasium, stable_baselines3; print(os.environ.get('HTTP_PROXY','NONE'))"));
            }
        }
        catch (FileNotFoundException)
        {
        }

        Assert.NotEmpty(candidates); // At least embedded Python or StockAnalyzer.Python/.venv exists on this dev host

        foreach ((string pythonExe, ExecutionOperationKind kind, string script) in candidates)
        {
            string jobDir = Path.Combine(_tempRoot, "real_py_" + kind);
            Directory.CreateDirectory(jobDir);

            var start = new ProcessStartInfo(pythonExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(pythonExe)!,
            };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(script);
            start.Environment["HTTP_PROXY"] = "http://127.0.0.1:9999";
            start.Environment["PYTHONPATH"] = "C:\\forbidden_pythonpath";

            ChildEnvironmentAllowlist.Apply(start, jobDir, kind, pythonExe);
            using var job = ExecutionJobObjectEnforcer.PrepareForSubprocess(ExecutionJobCaps.GetRequiredSubprocessCap(kind));
            using var process = Process.Start(start)!;
            ExecutionJobObjectEnforcer.AssignOrTerminateTree(job, process);

            string stdout = await process.StandardOutput.ReadToEndAsync();
            string stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.True(process.ExitCode == 0, $"Python '{pythonExe}' failed ({process.ExitCode}): {stderr}");
            Assert.Equal("NONE", stdout.Trim());
        }
    }
}
