using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class PythonSyncPreflightTests
{
    private sealed class StubSettings : PythonIpcTestSettingsBase
    {
        private readonly string? _pythonPath;
        public StubSettings(string? pythonPath = null) => _pythonPath = pythonPath;
        public override string? PythonPath => _pythonPath;
    }

    private static IReadOnlyDictionary<string, ModuleInstallState> AllInstalled()
    {
        var dict = new Dictionary<string, ModuleInstallState>(StringComparer.Ordinal);
        foreach (var pkg in PythonPackageSets.Update)
        {
            dict[PythonService.MapPackageToImportName(pkg)] = ModuleInstallState.Installed;
        }
        return dict;
    }

    [Fact]
    public async Task WindowsWithoutPythonPath_ReturnsReadyWithoutProbing()
    {
        bool probeCalled = false;
        await using var service = new PythonService(
            new StubSettings(pythonPath: null),
            logger: null,
            timeframeGenerator: null,
            dataStorageState: null,
            performanceProfileService: null,
            userSeriesGuard: null,
            isWindows: () => true,
            fileExists: _ => false,
            tryResolveExecutable: (out string path) => { path = string.Empty; return false; },
            batchModuleProbe: (_, _, _, _) =>
            {
                probeCalled = true;
                return Task.FromResult(AllInstalled());
            });

        var result = await service.CheckUpdatePipelineEnvironmentAsync();

        Assert.True(result.IsReady);
        Assert.Equal(PythonSyncEnvironmentState.Ready, result.State);
        Assert.False(probeCalled);
    }

    [Theory]
    [InlineData("/nonexistent/venv/bin/python3")]
    [InlineData("relative/python3")]
    [InlineData(" /usr/bin/python3")]
    public async Task ConfiguredPythonPathInvalid_FailsFastWithoutFallback(string invalidPath)
    {
        bool locatorCalled = false;
        await using var service = new PythonService(
            new StubSettings(pythonPath: invalidPath),
            logger: null,
            timeframeGenerator: null,
            dataStorageState: null,
            performanceProfileService: null,
            userSeriesGuard: null,
            isWindows: () => false,
            fileExists: _ => false,
            tryResolveExecutable: (out string path) =>
            {
                locatorCalled = true;
                path = "/usr/bin/python3";
                return true;
            },
            batchModuleProbe: (_, _, _, _) => Task.FromResult(AllInstalled()));

        var result = await service.CheckUpdatePipelineEnvironmentAsync();

        Assert.False(result.IsReady);
        Assert.Equal(PythonSyncEnvironmentState.ConfiguredPythonPathInvalid, result.State);
        Assert.False(locatorCalled);
    }

    [Fact]
    public async Task NonWindowsExecutableMissing_ReturnsPythonExecutableMissingWithUpdatePackages()
    {
        await using var service = new PythonService(
            new StubSettings(pythonPath: null),
            logger: null,
            timeframeGenerator: null,
            dataStorageState: null,
            performanceProfileService: null,
            userSeriesGuard: null,
            isWindows: () => false,
            fileExists: _ => false,
            tryResolveExecutable: (out string path) => { path = string.Empty; return false; },
            batchModuleProbe: (_, _, _, _) => Task.FromResult(AllInstalled()));

        var result = await service.CheckUpdatePipelineEnvironmentAsync();

        Assert.False(result.IsReady);
        Assert.Equal(PythonSyncEnvironmentState.PythonExecutableMissing, result.State);
        Assert.Equal(PythonPackageSets.Update, result.MissingPackages);
    }

    [Fact]
    public async Task NonWindowsMissingPackages_ReportsExactMissingPackageListAndSanitizedPath()
    {
        string userPython = OperatingSystem.IsWindows()
            ? @"C:\Users\TestUser\venv\Scripts\python.exe"
            : "/home/alice/venv/bin/python3";

        var states = new Dictionary<string, ModuleInstallState>(StringComparer.Ordinal)
        {
            ["yfinance"] = ModuleInstallState.Missing,
            ["pandas"] = ModuleInstallState.Installed,
            ["polars"] = ModuleInstallState.Missing,
            ["pyarrow"] = ModuleInstallState.Missing
        };

        await using var service = new PythonService(
            new StubSettings(pythonPath: null),
            logger: null,
            timeframeGenerator: null,
            dataStorageState: null,
            performanceProfileService: null,
            userSeriesGuard: null,
            isWindows: () => false,
            fileExists: p => string.Equals(p, userPython, StringComparison.Ordinal),
            tryResolveExecutable: (out string path) => { path = userPython; return true; },
            batchModuleProbe: (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, ModuleInstallState>>(states));

        var result = await service.CheckUpdatePipelineEnvironmentAsync();

        Assert.False(result.IsReady);
        Assert.Equal(PythonSyncEnvironmentState.MissingRequiredPackages, result.State);
        Assert.Equal(new[] { "yfinance", "polars", "pyarrow" }, result.MissingPackages);
        Assert.DoesNotContain("alice", result.DiagnosticMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<USER_DIR>", result.DiagnosticMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonWindowsProbeTimedOut_ReturnsProbeTimedOutInsteadOfMissingPackages()
    {
        string pythonExe = Path.GetFullPath("/usr/bin/python3");
        var states = new Dictionary<string, ModuleInstallState>(StringComparer.Ordinal)
        {
            ["yfinance"] = ModuleInstallState.TimedOut,
            ["pandas"] = ModuleInstallState.TimedOut,
            ["polars"] = ModuleInstallState.TimedOut,
            ["pyarrow"] = ModuleInstallState.TimedOut
        };

        await using var service = new PythonService(
            new StubSettings(pythonPath: null),
            logger: null,
            timeframeGenerator: null,
            dataStorageState: null,
            performanceProfileService: null,
            userSeriesGuard: null,
            isWindows: () => false,
            fileExists: p => string.Equals(p, pythonExe, StringComparison.Ordinal),
            tryResolveExecutable: (out string path) => { path = pythonExe; return true; },
            batchModuleProbe: (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, ModuleInstallState>>(states));

        var result = await service.CheckUpdatePipelineEnvironmentAsync();

        Assert.Equal(PythonSyncEnvironmentState.ProbeTimedOut, result.State);
        Assert.Empty(result.MissingPackages);
    }

    [Fact]
    public async Task NonWindowsAllPackagesInstalled_ReturnsReadyWithResolvedExecutablePath()
    {
        string pythonExe = Path.GetFullPath("/opt/stock/.venv/bin/python3");

        await using var service = new PythonService(
            new StubSettings(pythonPath: null),
            logger: null,
            timeframeGenerator: null,
            dataStorageState: null,
            performanceProfileService: null,
            userSeriesGuard: null,
            isWindows: () => false,
            fileExists: p => string.Equals(p, pythonExe, StringComparison.Ordinal),
            tryResolveExecutable: (out string path) => { path = pythonExe; return true; },
            batchModuleProbe: (_, _, _, _) => Task.FromResult(AllInstalled()));

        var result = await service.CheckUpdatePipelineEnvironmentAsync();

        Assert.True(result.IsReady);
        Assert.Equal(pythonExe, result.ResolvedExecutablePath);
    }

    [Fact]
    public async Task CallerCancellation_PropagatesOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await using var service = new PythonService(
            new StubSettings(pythonPath: null),
            logger: null,
            timeframeGenerator: null,
            dataStorageState: null,
            performanceProfileService: null,
            userSeriesGuard: null,
            isWindows: () => false,
            fileExists: _ => true,
            tryResolveExecutable: (out string path) => { path = Path.GetFullPath("/usr/bin/python3"); return true; },
            batchModuleProbe: (_, _, _, ct) => Task.FromCanceled<IReadOnlyDictionary<string, ModuleInstallState>>(ct));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.CheckUpdatePipelineEnvironmentAsync(cts.Token));
    }

    [Fact]
    public async Task RunUpdatePipelineAsync_NonWindowsPreflightFails_ThrowsOnceWithoutRetryingOrStartingProcess()
    {
        int probeCalls = 0;
        string pythonExe = Path.GetFullPath("/usr/bin/python3");
        var missing = new Dictionary<string, ModuleInstallState>(StringComparer.Ordinal)
        {
            ["yfinance"] = ModuleInstallState.Missing,
            ["pandas"] = ModuleInstallState.Installed,
            ["polars"] = ModuleInstallState.Missing,
            ["pyarrow"] = ModuleInstallState.Missing
        };

        await using var service = new PythonService(
            new StubSettings(pythonPath: null),
            logger: null,
            timeframeGenerator: null,
            dataStorageState: null,
            performanceProfileService: null,
            userSeriesGuard: null,
            isWindows: () => false,
            fileExists: p => string.Equals(p, pythonExe, StringComparison.Ordinal),
            tryResolveExecutable: (out string path) => { path = pythonExe; return true; },
            batchModuleProbe: (_, _, _, _) =>
            {
                Interlocked.Increment(ref probeCalls);
                return Task.FromResult<IReadOnlyDictionary<string, ModuleInstallState>>(missing);
            });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunUpdatePipelineAsync("AAPL"));

        Assert.Equal(1, probeCalls);
        Assert.Contains("yfinance", ex.Message, StringComparison.Ordinal);
        Assert.Contains("polars", ex.Message, StringComparison.Ordinal);
        Assert.Contains("pyarrow", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData("", true, false)]
    [InlineData("relative/python3", true, false)]
    [InlineData("leading-space", true, false)]
    [InlineData("trailing-space", true, false)]
    [InlineData("valid-missing", false, false)]
    [InlineData("valid-exists", true, true)]
    public void IsValidConfiguredPath_MatchesStrictSingleSourceContract(string? kind, bool fileExists, bool expected)
    {
        string validAbsolute = Path.Combine(Path.GetTempPath(), "sa_python_test.exe");
        string? candidate = kind switch
        {
            "leading-space" => " " + validAbsolute,
            "trailing-space" => validAbsolute + " ",
            "valid-missing" => validAbsolute,
            "valid-exists" => validAbsolute,
            _ => kind
        };

        bool actual = StockAnalyzer.Core.Execution.ConfiguredPythonExecutableResolver.IsValidConfiguredPath(
            candidate,
            _ => fileExists);

        Assert.Equal(expected, actual);
    }
}
