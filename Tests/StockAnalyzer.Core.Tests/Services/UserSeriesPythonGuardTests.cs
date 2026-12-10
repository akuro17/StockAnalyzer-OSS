using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using Xunit.Sdk;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// G6: the vendor scripts (<c>update_daily.py</c>, <c>update_metadata.py</c>, <c>update_pipeline.py</c>) never run for an imported user series named with
/// <c>--ticker</c>: <c>Assets/check_user_series_guard.py</c> runs the real scripts in a temporary data folder (opt-in: starts Python).
/// </summary>
[Collection("ChildProcess")]
[Trait(StockAnalyzer.TestSupport.TestTraits.CategoryKey, StockAnalyzer.TestSupport.TestTraits.Slow)]
public sealed class UserSeriesPythonGuardTests
{
    [ChildProcessFact]
    public async Task TheVendorScripts_RefuseAUserSeries_WithExitCodeZeroAndNoWrites()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "StockAnalyzer.sln"))) root = root.Parent;
        Assert.NotNull(root);
        string python = Path.Combine(root!.FullName, "StockAnalyzer.Python", ".venv", OperatingSystem.IsWindows() ? "Scripts/python.exe" : "bin/python");
        if (!File.Exists(python)) throw SkipException.ForSkip("The training Python environment is not installed.");

        var start = new ProcessStartInfo(python) { WorkingDirectory = root.FullName, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(root.FullName, "Tests", "StockAnalyzer.Core.Tests", "Assets", "check_user_series_guard.py"));

        Assert.Contains("user series guard: PASS", await TrainingPythonTestRunner.RunAsync(start, TimeSpan.FromMinutes(2)));
    }
}
