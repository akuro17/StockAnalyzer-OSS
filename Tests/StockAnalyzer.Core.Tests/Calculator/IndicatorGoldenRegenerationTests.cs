#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Tests.Services;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("ChildProcess")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class IndicatorGoldenRegenerationTests
{
    private const int DefaultWatchdogSeconds = 30 * 60;
    private const string WatchdogVariable = "SA_INDICATOR_GOLDEN_TIMEOUT_SECONDS";
    private readonly ITestOutputHelper _output;

    public IndicatorGoldenRegenerationTests(ITestOutputHelper output) => _output = output;

    [ChildProcessFact]
    public async Task RegeneratedFullDocumentMatchesCommittedReferenceWithoutWriting()
    {
        string reference = IndicatorGoldenProcess.ResolveAsset("indicator_golden_cases.json");
        string generator = IndicatorGoldenProcess.ResolveAsset("compute_indicator_golden.py");
        GoldenFingerprint referenceBefore = GoldenFingerprint.Read(reference);
        GoldenFingerprint generatorBefore = GoldenFingerprint.Read(generator);
        _output.WriteLine($"Reference before: {referenceBefore}");
        _output.WriteLine($"Generator before: {generatorBefore}");
        string raw;
        try
        {
            raw = await IndicatorGoldenProcess.RunAsync(_output, generator, ResolveWatchdog(), "--check", reference);
        }
        finally
        {
            GoldenFingerprint referenceAfter = GoldenFingerprint.Read(reference);
            GoldenFingerprint generatorAfter = GoldenFingerprint.Read(generator);
            _output.WriteLine($"Reference after: {referenceAfter}");
            _output.WriteLine($"Generator after: {generatorAfter}");
            Assert.Equal(referenceBefore, referenceAfter);
            Assert.Equal(generatorBefore, generatorAfter);
        }

        using var receipt = JsonDocument.Parse(raw);
        JsonElement payload = receipt.RootElement;
        Assert.Equal("MATCH", payload.GetProperty("outcome").GetString());
        Assert.Equal(referenceBefore.Sha256, payload.GetProperty("referenceSha256").GetString());
        Assert.Equal(generatorBefore.Sha256, payload.GetProperty("generatorSha256").GetString());
        Assert.False(string.IsNullOrWhiteSpace(payload.GetProperty("pythonExecutable").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.GetProperty("pythonVersion").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payload.GetProperty("platform").GetString()));
    }

    private static TimeSpan ResolveWatchdog()
    {
        string? configured = Environment.GetEnvironmentVariable(WatchdogVariable);
        if (configured is null)
        {
            return TimeSpan.FromSeconds(DefaultWatchdogSeconds);
        }

        // Task.WaitAsync uses a timer with a finite millisecond representation.
        const uint MaxTimerSeconds = (uint.MaxValue - 1) / 1000;
        if (!int.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)
            || seconds < DefaultWatchdogSeconds || seconds > MaxTimerSeconds)
        {
            throw new ArgumentException(
                $"{WatchdogVariable} must be an integer from {DefaultWatchdogSeconds} to {MaxTimerSeconds} seconds.");
        }

        return TimeSpan.FromSeconds(seconds);
    }

    private sealed record GoldenFingerprint(string Sha256, long Length, DateTime LastWriteTimeUtc)
    {
        internal static GoldenFingerprint Read(string path)
        {
            using var stream = File.OpenRead(path);
            string sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            return new GoldenFingerprint(sha, stream.Length, File.GetLastWriteTimeUtc(path));
        }
    }
}

internal static class IndicatorGoldenProcess
{
    private const string PythonPathVariable = "SA_INDICATOR_GOLDEN_PYTHON";

    internal static string ResolveAsset(string name)
        => Path.Combine(TestRepositoryRoot.Find(), "Tests", "StockAnalyzer.Core.Tests", "Assets", "IndicatorGolden", name);

    internal static async Task<string> RunAsync(ITestOutputHelper output, string script, TimeSpan timeout, params string[] arguments)
    {
        string? configured = Environment.GetEnvironmentVariable(PythonPathVariable);
        // The Windows embedded resolver is pinned. On other platforms it can search PATH, so require an explicit pin.
        if (!OperatingSystem.IsWindows() || configured is not null)
        {
            Assert.False(string.IsNullOrWhiteSpace(configured),
                $"Set {PythonPathVariable} to an existing absolute Python path. Blank pins and PATH lookup are not allowed.");
        }


        IPythonExecutableResolver resolver = new ConfiguredPythonExecutableResolver(
            Options.Create(new PythonSettings { PythonPath = configured }), new EmbeddedPythonExecutableResolver());
        Assert.True(resolver.TryResolve(out string python),
            $"No usable Python was found. Pin {PythonPathVariable} to an existing absolute path, or use the existing pinned embedded installation on Windows.");

        DirectoryInfo work = Directory.CreateTempSubdirectory("sa-indicator-golden-");
        try
        {
            var start = new ProcessStartInfo(python) { WorkingDirectory = work.FullName };
            start.ArgumentList.Add("-B");
            start.ArgumentList.Add("-u");
            start.ArgumentList.Add(script);
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            start.Environment["TEMP"] = work.FullName;
            start.Environment["TMP"] = work.FullName;
            start.Environment["TMPDIR"] = work.FullName;
            output.WriteLine($"Resolved Python executable: {python}");
            output.WriteLine($"Golden script: {script}; watchdog: {timeout}");
            string raw = await TrainingPythonTestRunner.RunAsync(start, timeout);
            output.WriteLine(raw);
            return raw;
        }
        finally
        {
            // Do not delete an unexpected subtree, and do not mask the Python result with cleanup errors.
            try { work.Delete(recursive: false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                output.WriteLine($"Could not remove empty test scratch directory: {work.FullName}: {error.Message}");
            }
        }
    }
}
