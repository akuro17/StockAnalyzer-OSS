using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests;

/// <summary>
/// The application's container and the MCP sandbox's registration, each given the same two Config files, hand the trainer the same limits.
/// The interpreter is a script that only copies the job file it is given.
/// </summary>
/// <remarks>
/// A serial collection: the runs start real child processes, which must not run beside a test that holds files, and the settings page reads
/// localized text.
/// </remarks>
[Collection("LocalizationSharedState")]
public sealed class TrainingLimitWiringTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("sa_wiring_").FullName;

    public TrainingLimitWiringTests() => LocalizationManager.Instance.Initialize("en");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string SettingsPath => Path.Combine(_folder, TrainingResourceSettings.FileName);
    private string ProfilePath => Path.Combine(_folder, PerformanceProfile.ConfigFileName);

    /// <summary>The orchestrator starts it as "-u script --config job-file", so the fourth argument is the job file.</summary>
    private string Interpreter(string captured)
    {
        bool windows = OperatingSystem.IsWindows();
        string path = Path.Combine(_folder, Path.GetFileNameWithoutExtension(captured) + (windows ? ".cmd" : ".sh"));
        File.WriteAllText(path, windows
            ? "@echo off\r\ncopy %4 \"%~dp0" + captured + "\" >nul\r\nexit /b 3\r\n"
            : "#!/bin/sh\ncp \"$4\" \"$(dirname \"$0\")/" + captured + "\"\nexit 3\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private ServiceCollection ApplicationServices(string interpreter)
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        services.AddViewModels();
        // Only what would read the user's own files or install Python is replaced; the training wiring is the application's.
        services.AddSingleton<ITrainingResourceSettings>(_ => new TrainingResourceSettings(SettingsPath));
        services.AddSingleton<IPerformanceProfileService>(_ => PerformanceProfileService.CreateFromConfigPath(ProfilePath));
        var python = new Mock<IPythonService>();
        python.Setup(p => p.ResolvePythonExecutablePathAsync(It.IsAny<CancellationToken>())).ReturnsAsync(interpreter);
        services.AddSingleton(python.Object);
        services.AddSingleton(Mock.Of<IMarketDataProvider>());
        services.AddSingleton(Mock.Of<ITrainingSourceSnapshotProvider>());
        services.AddSingleton(Mock.Of<IModelGenerationRegistry>());
        return services;
    }

    private static TrainingJobConfig Job() => new()
    {
        Symbols = new[] { "SYM" },
        Framework = TrainingFramework.LightGBM,
        Architecture = TrainingEnsembleContract.LightGbmArchitecture,
        WindowSize = 10,
        Horizon = 5,
    };

    private static async Task<TrainingResourceLimits> LimitsHandedToTheTrainer(ITrainingOrchestrator orchestrator, string captured)
    {
        await orchestrator.StartTrainingAsync(Job()).WaitAsync(TimeSpan.FromSeconds(60));
        return TrainingConfigJson.DeserializeConfig(File.ReadAllText(captured)).ResourceLimits!;
    }

    private ServiceCollection SandboxServices(string interpreter) => SandboxServices(interpreter, new ReadOnlyFileTrainingLimitSource(SettingsPath, ProfilePath));

    private static ServiceCollection SandboxServices(string interpreter, ITrainingLimitSource? source)
    {
        var services = new ServiceCollection();
        var resolver = new Mock<IPythonExecutableResolver>();
        resolver.Setup(r => r.TryResolve(out interpreter)).Returns(true);
        services.AddSingleton(resolver.Object);
        services.AddSingleton(Mock.Of<IReadOnlyMarketDataSource>());
        services.AddSingleton<IIndicatorFactory>(IndicatorFactory.Default);
        if (source is not null)
        {
            services.AddSingleton(source);
        }

        services.AddStockAnalyzerSandboxedExecution(new ConfigurationBuilder().Build());
        return services;
    }

    private static TrainingCapDecision Decision(IServiceProvider provider)
        => TrainingResourceGuard.ResolveForJob(Job(), provider.GetRequiredService<ITrainingLimitSource>().Capture()).Decision;

    private void WriteSettings(string maxSamples)
        => File.WriteAllText(SettingsPath, "{\"schema_version\":1,\"max_channels\":null,\"max_tensor_size_mib\":512,\"max_samples\":" + maxSamples + "}");

    [Theory]
    [InlineData("20000", false)]   // within the automatic value
    [InlineData("50000", true)]    // above it: the decision carries notices
    public async Task TheApplicationAndTheSandbox_HandTheTrainerTheSameLimitsForTheSameDecision(string maxSamples, bool noticed)
    {
        WriteSettings(maxSamples);
        await using ServiceProvider application = ApplicationServices(Interpreter("application.json")).BuildServiceProvider();
        await using ServiceProvider sandbox = SandboxServices(Interpreter("sandbox.json")).BuildServiceProvider();

        TrainingResourceLimits fromApplication = await LimitsHandedToTheTrainer(
            application.GetRequiredService<ITrainingOrchestrator>(), Path.Combine(_folder, "application.json"));
        TrainingResourceLimits fromSandbox = await LimitsHandedToTheTrainer(
            sandbox.GetRequiredService<ITrainingOrchestrator>(), Path.Combine(_folder, "sandbox.json"));

        Assert.True(fromApplication.MaxSamples > TrainingResourceOverrides.LegacyCap);
        Assert.Equal(fromApplication, fromSandbox);
        Assert.Equal(Decision(application), Decision(sandbox));
        Assert.Equal(noticed, Decision(sandbox).Notices != TrainingCapNotices.None);
    }

    /// <summary>
    /// The sandbox registration reads the user's training settings only through a source its host passes in. The data root is redirected to this
    /// test's folder (the collection never runs beside another test), so the user's own files are neither read nor written.
    /// </summary>
    [Fact]
    public async Task TheSandboxWithoutASource_DoesNotReadASettingsFileThatRaisesTheLimit()
    {
        string? previousEnabled = Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable);
        string? previousRoot = Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, _folder);
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, "1");
            string settings = PathDiscovery.ResolveConfigPathWithoutCreating(TrainingResourceSettings.FileName);
            Assert.StartsWith(Path.GetFullPath(_folder), Path.GetFullPath(settings), StringComparison.OrdinalIgnoreCase);   // before anything is written
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(settings, "{\"schema_version\":1,\"max_channels\":null,\"max_tensor_size_mib\":null,\"max_samples\":50000}");

            await using ServiceProvider without = SandboxServices(Interpreter("without.json"), null).BuildServiceProvider();
            // The control: the application's own source does read this file, so the file is where a source looks.
            await using ServiceProvider with = SandboxServices(Interpreter("with.json"), ReadOnlyFileTrainingLimitSource.ForApplicationData()).BuildServiceProvider();

            Assert.Equal(TrainingResourceOverrides.LegacyCap, (await LimitsHandedToTheTrainer(
                without.GetRequiredService<ITrainingOrchestrator>(), Path.Combine(_folder, "without.json"))).MaxSamples);
            Assert.Equal(50_000, (await LimitsHandedToTheTrainer(
                with.GetRequiredService<ITrainingOrchestrator>(), Path.Combine(_folder, "with.json"))).MaxSamples);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, previousRoot);
            Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, previousEnabled);
        }
    }

    [Fact]
    public async Task AnUnreadableSettingsFile_IsRefusedByBothBeforeTheInterpreterStarts()
    {
        File.WriteAllText(SettingsPath, "{ not json");
        await using ServiceProvider application = ApplicationServices(Interpreter("application.json")).BuildServiceProvider();
        await using ServiceProvider sandbox = SandboxServices(Interpreter("sandbox.json")).BuildServiceProvider();

        await Assert.ThrowsAsync<InvalidOperationException>(() => application.GetRequiredService<ITrainingOrchestrator>().StartTrainingAsync(Job()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sandbox.GetRequiredService<ITrainingOrchestrator>().StartTrainingAsync(Job()));

        Assert.Empty(Directory.GetFiles(_folder, "*.json").Where(path => Path.GetFileName(path) is "application.json" or "sandbox.json"));
    }

    [Fact]
    public async Task TheContainer_GivesTheSettingsPageItsFiguresOfThisMachine()
    {
        await using ServiceProvider application = ApplicationServices(Interpreter("unused.json")).BuildServiceProvider();

        var page = application.GetRequiredService<TrainingResourceSettingsViewModel>();

        Assert.True(page.HasSampleGuide);
        Assert.NotEmpty(page.AutomaticSamplesText);
        Assert.NotEmpty(page.HardCapGuideText);
    }
}
