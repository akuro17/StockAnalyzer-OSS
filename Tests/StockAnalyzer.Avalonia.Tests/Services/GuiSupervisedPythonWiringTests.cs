using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public sealed class GuiSupervisedPythonWiringTests
{
    private static object? Field(object instance, string name) => instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(instance);
    [Theory]
    [InlineData(true)][InlineData(false)]
    public void ActualFactoryChoosesRouteAndPreservesInjectedDependencies(bool windows)
    {
        var services = new ServiceCollection();
        var python = new Mock<IPythonService>(MockBehavior.Strict).Object;
        var exporter = new IndicatorChannelExporter(new Mock<IMarketDataProvider>(MockBehavior.Strict).Object, IndicatorFactory.Default);
        var resources = new Mock<ITrainingResourceSettings>().Object; var snapshot = new Mock<ITrainingSourceSnapshotProvider>().Object;
        var registry = new Mock<IModelGenerationRegistry>().Object; var gate = new TrainingJobGate();
        var profile = new Mock<IPerformanceProfileService>().Object; var budget = new Mock<IResourceBudgetCoordinator>().Object;
        var limits = new Mock<ITrainingLimitSource>().Object; var ambient = new Mock<IPythonExecutableResolver>(MockBehavior.Strict).Object;
        services.AddSingleton(python).AddSingleton(exporter).AddSingleton(resources).AddSingleton(snapshot).AddSingleton(registry).AddSingleton(gate).AddSingleton(profile).AddSingleton(budget).AddSingleton(limits).AddSingleton(ambient);
        services.AddSingleton<IOptions<PythonSettings>>(Options.Create(new PythonSettings { PythonPath = "relative-invalid" }));
        using var provider = services.BuildServiceProvider();
        var actual = StockAnalyzer.Avalonia.ServiceCollectionExtensions.CreateGuiTrainingOrchestrator(provider, windows);
        Assert.Same(python, Field(actual, "_pythonService")); Assert.Same(exporter, Field(actual, "_indicatorChannelExporter"));
        Assert.Same(resources, Field(actual, "_resourceSettings")); Assert.Same(snapshot, Field(actual, "_sourceSnapshotProvider")); Assert.Same(registry, Field(actual, "_modelGenerations"));
        Assert.Same(gate, Field(actual, "_jobGate")); Assert.Same(profile, Field(actual, "_performanceProfileService")); Assert.Same(budget, Field(actual, "_resourceBudgetCoordinator")); Assert.Same(limits, Field(actual, "_limitSource"));
        if (windows) { Assert.Null(Field(actual, "_executableResolver")); Assert.Null(Field(actual, "_executableFailureClassifier")); }
        else
        {
            var resolver = Assert.IsType<ConfiguredPythonExecutableResolver>(Field(actual, "_executableResolver")); Assert.True(resolver.UsesConfiguredPath); Assert.False(resolver.TryResolve(out _));
            Assert.IsType<GuiSupervisedPythonFailureClassifier>(Field(actual, "_executableFailureClassifier"));
        }
        Assert.Same(ambient, provider.GetRequiredService<IPythonExecutableResolver>());
    }
    [Fact]
    public void ActualRegistrationDoesNotRegisterGlobalResolverAndSharesCheckedManager()
    {
        var services = new ServiceCollection(); services.AddCommonServices(new ConfigurationBuilder().Build());
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IPythonExecutableResolver));
        var registration = Assert.Single(services.Where(d => d.ServiceType == typeof(ITrainingOrchestrator)));
        Assert.NotNull(registration.ImplementationFactory);
        // Resolve only the manager aliases: never resolve a production model/data service.
        using var provider = services.BuildServiceProvider();
        Assert.Same(provider.GetRequiredService<IPythonSettingsManager>(), provider.GetRequiredService<IPythonSettingsPersistence>());
    }
    [Fact]
    public void GuiClassifierKeepsThreeDistinctReasonsAndLaunchEvidence()
    {
        var c = new GuiSupervisedPythonFailureClassifier();
        Assert.Equal("TrainingWizard_Python_ConfiguredInvalid", Assert.IsType<GuiSupervisedPythonException>(c.ResolutionRejected(true)).LocalizationKey);
        Assert.Equal("TrainingWizard_Python_UnsetNotFound", Assert.IsType<GuiSupervisedPythonException>(c.ResolutionRejected(false)).LocalizationKey);
        var native = new System.ComponentModel.Win32Exception(5);
        var ex = Assert.IsType<GuiSupervisedPythonException>(c.LaunchFailed("fixture", native)); Assert.Same(native, ex.InnerException); Assert.Equal("TrainingWizard_Python_LaunchFailed", ex.LocalizationKey);
    }

    [Fact]
    public void GuiLaunchDiagnosticSanitizesDisplayWithoutChangingOriginalCause()
    {
        LocalizationManager.Instance.Initialize("en");
        const string path = "/home/fixture-profile/python/bin/python3";
        var cause = new System.ComponentModel.Win32Exception(5, "Access denied at " + path);
        var classifier = new GuiSupervisedPythonFailureClassifier();

        var exception = Assert.IsType<GuiSupervisedPythonException>(classifier.LaunchFailed(path, cause));

        Assert.Equal("TrainingWizard_Python_LaunchFailed", exception.LocalizationKey);
        Assert.Same(cause, exception.InnerException);
        Assert.Equal("Access denied at " + path, cause.Message);
        Assert.Contains("Access denied at <USER_DIR>/python/bin/python3", exception.LocalizedMessage);
        Assert.DoesNotContain(path, exception.LocalizedMessage);
    }
}
