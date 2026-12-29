using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Models.Indicators;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests;

public class ServiceCollectionExtensionsTests
{
    // L-7: the poll interval of the settings file reaches the monitor through the application's own registrations.
    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_GivesTheNoteMonitorTheConfiguredPollInterval()
    {
        string notes = StockAnalyzer.TestSupport.TestDataIsolationBootstrap.NewTempDirectory("MonitorPollNotes");
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["NotesExternalSync:PollSeconds"] = "17" })
                .Build();
            var services = new ServiceCollection();
            services.AddCommonServices(configuration);
            // The default notes database is the one in the Data folder; the monitor must not get it here.
            services.Replace(ServiceDescriptor.Singleton(
                new StockAnalyzer.Core.Services.Notes.NoteDatabaseConnectionManager(notesDirectoryOverride: notes, pooling: false)));
            await using var provider = services.BuildServiceProvider();

            var monitor = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.ExternalNoteChangeMonitor>();

            Assert.Equal(System.TimeSpan.FromSeconds(17), monitor.PollInterval);
        }
        finally
        {
            System.IO.Directory.Delete(notes, recursive: true);
        }
    }

    // F-L2: a value that is not an integer is treated like one outside the band, so the monitor still starts.
    [Theory]
    [InlineData("abc")]
    [InlineData("5.5")]
    [InlineData("99999999999")]
    public async System.Threading.Tasks.Task AddCommonServices_GivesTheNoteMonitorTheDefaultInterval_WhenThePollSecondsIsNotAnInteger(string configured)
    {
        string notes = StockAnalyzer.TestSupport.TestDataIsolationBootstrap.NewTempDirectory("MonitorPollNotes");
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["NotesExternalSync:PollSeconds"] = configured })
                .Build();
            var logger = new StockAnalyzer.Core.Tests.Services.CapturingLogger<StockAnalyzer.Avalonia.Services.ExternalNoteChangeMonitor>();
            var services = new ServiceCollection();
            services.AddCommonServices(configuration);
            // The default notes database is the one in the Data folder; the monitor must not get it here.
            services.Replace(ServiceDescriptor.Singleton(
                new StockAnalyzer.Core.Services.Notes.NoteDatabaseConnectionManager(notesDirectoryOverride: notes, pooling: false)));
            services.AddSingleton<Microsoft.Extensions.Logging.ILogger<StockAnalyzer.Avalonia.Services.ExternalNoteChangeMonitor>>(logger);
            await using var provider = services.BuildServiceProvider();

            var monitor = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.ExternalNoteChangeMonitor>();

            Assert.Equal(System.TimeSpan.FromSeconds(StockAnalyzer.Core.Models.Settings.NotesExternalSyncSettings.DefaultPollSeconds), monitor.PollInterval);
            Assert.Single(logger.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
        }
        finally
        {
            System.IO.Directory.Delete(notes, recursive: true);
        }
    }

    // F-M2: the application's own registration must not reach the real notes.db from a test process.
    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_InATestProcess_PutsTheNotesDatabaseBelowTheTemporaryFolder()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        var manager = provider.GetRequiredService<StockAnalyzer.Core.Services.Notes.NoteDatabaseConnectionManager>();

        Assert.StartsWith(System.IO.Path.GetTempPath(), manager.DatabasePath, System.StringComparison.OrdinalIgnoreCase);
    }

    // Run 1: the application's own registration must not reach the real Data/Portfolios from a test process.
    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_InATestProcess_PutsThePortfolioStoreBelowTheTemporaryFolder()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        var repository = Assert.IsType<StockAnalyzer.Core.Services.UserPortfolioRepository>(
            provider.GetRequiredService<StockAnalyzer.Core.Interfaces.IUserPortfolioRepository>());

        Assert.StartsWith(System.IO.Path.GetTempPath(), repository.PortfolioDirectory, System.StringComparison.OrdinalIgnoreCase);
    }

    // Run 2: IUserPortfolioRepository and IPortfolioLedgerStore resolve to the same singleton, and PortfolioSummaryViewModel receives it.
    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_RegistersSameSingletonForRepositoryAndLedgerStore_AndInjectsIntoViewModel()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        services.AddViewModels();
        await using var provider = services.BuildServiceProvider();

        var repo = provider.GetRequiredService<StockAnalyzer.Core.Interfaces.IUserPortfolioRepository>();
        var store = provider.GetRequiredService<StockAnalyzer.Core.Interfaces.IPortfolioLedgerStore>();
        var vm = provider.GetRequiredService<StockAnalyzer.Avalonia.ViewModels.PortfolioSummaryViewModel>();

        Assert.Same(repo, store);
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var injected = typeof(StockAnalyzer.Avalonia.ViewModels.PortfolioSummaryViewModel).GetField("_ledgerStore", fields)!.GetValue(vm);
        Assert.Same(store, injected);
    }

    // Run 5 (D-13): PortfoliosExternalSync:PollSeconds reaches ExternalPortfolioChangeMonitor and rejects non-integers with a warning.
    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_GivesThePortfolioMonitorTheConfiguredPollInterval()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["PortfoliosExternalSync:PollSeconds"] = "17" })
            .Build();
        var services = new ServiceCollection();
        services.AddCommonServices(configuration);
        await using var provider = services.BuildServiceProvider();

        var monitor = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.ExternalPortfolioChangeMonitor>();

        Assert.Equal(System.TimeSpan.FromSeconds(17), monitor.PollInterval);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("5.5")]
    [InlineData("99999999999")]
    public async System.Threading.Tasks.Task AddCommonServices_GivesThePortfolioMonitorTheDefaultInterval_WhenThePollSecondsIsNotAnInteger(string configured)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["PortfoliosExternalSync:PollSeconds"] = configured })
            .Build();
        var logger = new StockAnalyzer.Core.Tests.Services.CapturingLogger<StockAnalyzer.Avalonia.Services.ExternalPortfolioChangeMonitor>();
        var services = new ServiceCollection();
        services.AddCommonServices(configuration);
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<StockAnalyzer.Avalonia.Services.ExternalPortfolioChangeMonitor>>(logger);
        await using var provider = services.BuildServiceProvider();

        var monitor = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.ExternalPortfolioChangeMonitor>();

        Assert.Equal(System.TimeSpan.FromSeconds(StockAnalyzer.Core.Models.Settings.PortfoliosExternalSyncSettings.DefaultPollSeconds), monitor.PollInterval);
        Assert.Single(logger.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_RegistersTheEvaluatorOfTheDashboardSignals()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        Assert.IsType<StockAnalyzer.Core.Services.Screener.SignalBundleEvaluator>(
            provider.GetRequiredService<StockAnalyzer.Core.Services.Screener.ISignalBundleEvaluator>());
    }

    [Fact]
    public void AddCommonServices_RegistersIIndicatorFactory()
    {
        // Arrange
        var services = new ServiceCollection();

        var configuration = new ConfigurationBuilder().Build();

        // Act
        services.AddCommonServices(configuration);
        var provider = services.BuildServiceProvider();
        var factory = provider.GetService<IIndicatorFactory>();

        // Assert
        Assert.NotNull(factory);
        Assert.IsType<IndicatorFactory>(factory);
    }

    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_GivesSupervisedTrainingItsLimitSourceAndACoordinatorOfItsOwn()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        var provider = services.BuildServiceProvider();

        var training = provider.GetRequiredService<StockAnalyzer.Core.Services.TrainingBudgetCoordinator>();

        Assert.IsType<StockAnalyzer.Core.Services.ProfileTrainingLimitSource>(
            provider.GetRequiredService<StockAnalyzer.Core.Services.ITrainingLimitSource>());
        Assert.NotSame(provider.GetRequiredService<StockAnalyzer.Core.Services.IResourceBudgetCoordinator>(), training.Coordinator);
        var orchestrator = provider.GetRequiredService<StockAnalyzer.Core.Services.ITrainingOrchestrator>();
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        Assert.Same(training.Coordinator, orchestrator.GetType().GetField("_trainingBudgetCoordinator", fields)!.GetValue(orchestrator));
        Assert.NotNull(orchestrator.GetType().GetField("_limitSource", fields)!.GetValue(orchestrator));

        // The container owns the training coordinator and releases it with itself.
        await provider.DisposeAsync();
        Assert.Throws<System.ObjectDisposedException>(() => training.Coordinator.TryAcquire(1, out _));
    }

    [Fact]
    public void AddCommonServices_GivesTheMainWindowViewModelTheRegisteredBacktestColumnSettingsManager()
    {
        // IoHydrationWebAiReview T7: the container builds the view model by constructor injection, so the optional
        // trailing parameter is filled from this singleton registration (and not left at its null default).
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        services.AddViewModels();

        var manager = Assert.Single(services, d => d.ServiceType == typeof(StockAnalyzer.Core.Services.Backtest.Configuration.IBacktestColumnSettingsManager));
        Assert.Equal(ServiceLifetime.Singleton, manager.Lifetime);
        Assert.Equal(typeof(StockAnalyzer.Core.Services.Backtest.Configuration.BacktestColumnSettingsManager), manager.ImplementationType);

        var viewModel = Assert.Single(services, d => d.ServiceType == typeof(StockAnalyzer.Avalonia.ViewModels.MainWindowViewModel));
        Assert.Equal(typeof(StockAnalyzer.Avalonia.ViewModels.MainWindowViewModel), viewModel.ImplementationType);
        var injected = Assert.Single(
            typeof(StockAnalyzer.Avalonia.ViewModels.MainWindowViewModel).GetConstructors().SelectMany(c => c.GetParameters()),
            p => p.ParameterType == typeof(StockAnalyzer.Core.Services.Backtest.Configuration.IBacktestColumnSettingsManager));
        Assert.True(injected.IsOptional);
    }

    [Fact]
    public void AddCommonServices_RegistersTheGraphConsumerSeparatelyFromTheSingleSymbolPrediction()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var graph = provider.GetRequiredService<StockAnalyzer.Core.Services.IGraphPredictionService>();
        var prediction = provider.GetRequiredService<StockAnalyzer.Core.Services.IPredictionService>();

        Assert.IsType<StockAnalyzer.Core.Services.GraphPredictionService>(graph);
        Assert.Same(graph, provider.GetRequiredService<StockAnalyzer.Core.Services.IGraphPredictionService>());
        Assert.IsType<StockAnalyzer.Core.Services.EnsemblePredictionService>(prediction); // the existing registration is unchanged
        Assert.NotSame(graph, prediction);
        Assert.Null(graph.Model); // nothing is loaded until a run folder is given explicitly
    }

    [Fact]
    public void AddCommonServices_RegistersTheAttentionService_AsASingleton()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var attention = provider.GetRequiredService<StockAnalyzer.Core.Services.IAttentionService>();

        Assert.IsType<StockAnalyzer.Core.Services.AttentionService>(attention);
        Assert.Same(attention, provider.GetRequiredService<StockAnalyzer.Core.Services.IAttentionService>());

        var ensemble = provider.GetRequiredService<StockAnalyzer.Core.Services.IEnsembleAttentionService>();
        Assert.IsType<StockAnalyzer.Core.Services.EnsembleAttentionService>(ensemble);
        Assert.Same(ensemble, provider.GetRequiredService<StockAnalyzer.Core.Services.IEnsembleAttentionService>());
    }

    [Fact]
    public void AddCommonServices_RegistersTheCurrentHealthService_AsTheSameSingletonAsThePredictionLog()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var log = provider.GetRequiredService<StockAnalyzer.Core.Services.IPredictionLogService>();
        var health = provider.GetRequiredService<StockAnalyzer.Core.Services.ICurrentPredictionHealthService>();

        Assert.IsType<StockAnalyzer.Core.Services.PredictionLogService>(log);
        Assert.Same(log, health); // one instance and one monitor gate behind both contracts

        // The default backend is the legacy JSON store: its outbox is inactive and no monitoring database is created.
        var outbox = provider.GetRequiredService<StockAnalyzer.Core.Services.IMonitoringNotificationOutbox>();
        Assert.False(outbox.IsActive);
        Assert.Same(outbox, provider.GetRequiredService<StockAnalyzer.Core.Services.IMonitoringNotificationOutbox>());
    }

    [Fact]
    public async Task AddCommonServices_AttestedEvidenceIsDormantByDefault_AndNeverTouchesALegacyBackend()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        // JSON backend: the diagnostics resolve to the null object (never a null, never a conflict) and the refresher declines before reading any source.
        var diagnostics = provider.GetRequiredService<StockAnalyzer.Core.Models.IAttestedEvidenceDiagnostics>();
        Assert.IsType<StockAnalyzer.Core.Models.NoAttestedEvidenceDiagnostics>(diagnostics);
        Assert.Empty(await diagnostics.GetConflictedStreamsAsync());
        var refresher = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.IAttestedMonitoringRefresher>();
        Assert.False(await refresher.TryRefreshAsync("SYM", StockAnalyzer.Core.Models.TimeframeType.Daily, [], CancellationToken.None));
        Assert.Same(refresher, provider.GetRequiredService<StockAnalyzer.Avalonia.Services.IAttestedMonitoringRefresher>());
    }

    [Fact]
    public void AddCommonServices_RegistersTheStoredModelServiceNextToThePortfolioServiceOnTheSameSettings()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var portfolio = provider.GetRequiredService<StockAnalyzer.Core.Services.ReinforcementLearning.IRlPortfolioService>();
        var transfer = provider.GetRequiredService<StockAnalyzer.Core.Services.ReinforcementLearning.IRlPortfolioTransferService>();

        Assert.IsType<StockAnalyzer.Core.Services.ReinforcementLearning.RlPortfolioTransferService>(transfer);
        Assert.Same(transfer, provider.GetRequiredService<StockAnalyzer.Core.Services.ReinforcementLearning.IRlPortfolioTransferService>());
        Assert.Equal(portfolio.Settings.PartitionMode, ((StockAnalyzer.Core.Services.ReinforcementLearning.RlPortfolioTransferService)transfer).Settings.PartitionMode);
    }

    [Fact]
    public void AddCommonServices_ResolvesLayeredChartImageExportService()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        services.AddCommonServices(configuration);
        var provider = services.BuildServiceProvider();

        var layered = provider.GetService<StockAnalyzer.Avalonia.Services.Export.ILayeredChartImageExportService>();
        var legacy = provider.GetService<StockAnalyzer.Avalonia.Services.Export.IChartImageExportService>();

        Assert.NotNull(layered);
        Assert.NotNull(legacy);
        Assert.IsType<StockAnalyzer.Avalonia.Services.Export.ChartImageExportService>(layered);
    }

    [Fact]
    public void AddCommonServices_RegistersTheDiagnosticEngine_AsTheSameSingletonAsTheBacktestEngine()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        services.AddCommonServices(configuration);
        var provider = services.BuildServiceProvider();

        var engine = provider.GetService<StockAnalyzer.Core.Services.Backtest.Engine.IBacktestEngine>();
        var diagnosticEngine = provider.GetService<StockAnalyzer.Core.Services.Backtest.Engine.IBacktestDiagnosticEngine>();

        Assert.NotNull(engine);
        Assert.NotNull(diagnosticEngine);
        Assert.IsType<StockAnalyzer.Core.Services.Backtest.Engine.BacktestEngine>(engine);
        Assert.Same(engine, diagnosticEngine); // one engine instance behind both interfaces, never a second one
        Assert.Same(diagnosticEngine, provider.GetService<StockAnalyzer.Core.Services.Backtest.Engine.IBacktestDiagnosticEngine>());
    }

    [Fact]
    public void AddCommonServices_ResolvesEvaluationService_WithSharedEngineAndQualifiedGenerator()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        services.AddCommonServices(configuration);
        var provider = services.BuildServiceProvider();

        var evaluation = provider.GetService<StockAnalyzer.Core.Services.Backtest.Evaluation.IBacktestEvaluationService>();
        var generator = provider.GetService<StockAnalyzer.Core.Services.Backtest.Reporting.IQualifiedBacktestReportGenerator>();
        var legacyGenerator = provider.GetService<StockAnalyzer.Core.Services.Backtest.Reporting.IBacktestReportGenerator>();

        Assert.IsType<StockAnalyzer.Core.Services.Backtest.Evaluation.BacktestEvaluationService>(evaluation);
        Assert.Same(evaluation, provider.GetService<StockAnalyzer.Core.Services.Backtest.Evaluation.IBacktestEvaluationService>());
        Assert.Same(generator, legacyGenerator); // one generator behind the legacy and the qualified interface
        Assert.IsType<StockAnalyzer.Core.Services.Backtest.Evaluation.NoSamplingEvidenceTrustPolicy>(
            provider.GetService<StockAnalyzer.Core.Services.Backtest.Evaluation.ISamplingEvidenceTrustPolicy>());
    }

    [Fact]
    public void AddCommonServices_RegistersStrictEvidenceEngine_AsIndependentSingleton()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        services.AddCommonServices(configuration);
        var provider = services.BuildServiceProvider();

        var first = provider.GetService<StockAnalyzer.Core.Services.Backtest.Engine.StrictEvidence.IStrictBacktestEngine>();
        var second = provider.GetService<StockAnalyzer.Core.Services.Backtest.Engine.StrictEvidence.IStrictBacktestEngine>();

        Assert.NotNull(first);
        Assert.IsType<StockAnalyzer.Core.Services.Backtest.Engine.StrictEvidence.StrictBacktestEngine>(first);
        Assert.Same(first, second);
    }

    [Fact]
    public void AddCommonServices_RegistersDrawingDocumentServices()
    {
        // Arrange
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        // Act
        services.AddCommonServices(configuration);
        var provider = services.BuildServiceProvider();

        var docRepo1 = provider.GetService<StockAnalyzer.Avalonia.Services.Drawing.IDrawingDocumentRepository>();
        var docRepo2 = provider.GetService<StockAnalyzer.Avalonia.Services.Drawing.IDrawingDocumentRepository>();
        var sessionStore1 = provider.GetService<StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSessionStore>();
        var sessionStore2 = provider.GetService<StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentSessionStore>();
        var chartRepo = provider.GetService<StockAnalyzer.Avalonia.Services.Drawing.IChartDrawingRepository>();

        // Assert
        Assert.NotNull(docRepo1);
        Assert.IsType<StockAnalyzer.Avalonia.Services.Drawing.DrawingDocumentRepository>(docRepo1);
        Assert.Same(docRepo1, docRepo2);
        Assert.NotNull(sessionStore1);
        Assert.Same(sessionStore1, sessionStore2);
        Assert.NotNull(chartRepo);

        var layerService = provider.GetService<StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService>();
        Assert.NotNull(layerService);
        Assert.IsType<StockAnalyzer.Avalonia.Services.Drawing.DrawingLayerService>(layerService);
    }

    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_ResolvesTheScatterMetricEvaluator_WithoutTouchingTheRegistry()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        // The registry is only looked up, never built: building it would read the user's real Data\Config\scatter_metrics.json.
        var evaluator = provider.GetRequiredService<StockAnalyzer.Core.Services.Analysis.IScatterMetricEvaluator>();

        Assert.IsType<StockAnalyzer.Core.Services.Analysis.ScatterMetricEvaluator>(evaluator);
        Assert.Same(evaluator, provider.GetRequiredService<StockAnalyzer.Core.Services.Analysis.IScatterMetricEvaluator>());
    }

    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_RegistersMarketBreadthSeriesProvider()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        var resolver = provider.GetService<StockAnalyzer.Core.ReadOnly.ITickerGroupResolver>();
        var breadthProvider = provider.GetService<StockAnalyzer.Core.Services.Analysis.IMarketBreadthSeriesProvider>();
        var second = provider.GetService<StockAnalyzer.Core.Services.Analysis.IMarketBreadthSeriesProvider>();

        Assert.NotNull(resolver);
        Assert.NotNull(breadthProvider);
        Assert.IsType<StockAnalyzer.Core.Services.Analysis.MarketBreadthSeriesProvider>(breadthProvider);
        Assert.Same(breadthProvider, second);
    }

    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_RegistersPointInTimeFundamentalsAndSplitDividendSources()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        var fundamentals = provider.GetRequiredService<StockAnalyzer.Core.ReadOnly.IReadOnlyFundamentalsSource>();
        var splitDividend = provider.GetRequiredService<StockAnalyzer.Core.ReadOnly.ISplitDividendSource>();

        Assert.IsType<StockAnalyzer.Core.ReadOnly.ParquetFundamentalsSource>(fundamentals);
        Assert.IsType<StockAnalyzer.Core.ReadOnly.ParquetSplitDividendSource>(splitDividend);
        Assert.Same(fundamentals, provider.GetRequiredService<StockAnalyzer.Core.ReadOnly.IReadOnlyFundamentalsSource>());
        Assert.Same(splitDividend, provider.GetRequiredService<StockAnalyzer.Core.ReadOnly.ISplitDividendSource>());

        var screener = provider.GetRequiredService<StockAnalyzer.Core.Services.IScreenerService>();
        var gateway = provider.GetRequiredService<StockAnalyzer.Core.ReadOnly.IReadOnlyStockAnalyzerGateway>();
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        Assert.Same(fundamentals, typeof(StockAnalyzer.Core.Services.ScreenerService).GetField("_fundamentalsSource", fields)!.GetValue(screener));
        Assert.Same(splitDividend, typeof(StockAnalyzer.Core.Services.ScreenerService).GetField("_splitDividendSource", fields)!.GetValue(screener));
        Assert.Same(fundamentals, typeof(StockAnalyzer.Core.ReadOnly.ReadOnlyStockAnalyzerGateway).GetField("_fundamentalsSource", fields)!.GetValue(gateway));
        Assert.Same(splitDividend, typeof(StockAnalyzer.Core.ReadOnly.ReadOnlyStockAnalyzerGateway).GetField("_splitDividendSource", fields)!.GetValue(gateway));
    }
}

[Collection("ReadOnlyDataRoot")]
public class ViewModelServiceGraphResolutionTests
{
    [Fact]
    public async System.Threading.Tasks.Task AddViewModels_ResolvesMainWindowChartAndUniverseServices_WithoutCircularDependency()
    {
        using var denied = StockAnalyzer.TestSupport.ReadOnlyDataRootFixture.Create();
        using var scope = denied.UseAsBaseDirectory();
        var state = new StockAnalyzer.Core.Common.DataStorageState(
            StockAnalyzer.Core.Common.DataStorageProbe.Evaluate(
                StockAnalyzer.Core.Common.PathDiscovery.ResolveDataRootWithoutCreating()));

        var services = new ServiceCollection();
        services.AddSingleton<StockAnalyzer.Core.Common.IDataStorageState>(state);
        services.AddCommonServices(new ConfigurationBuilder().Build());
        services.AddViewModels();
        await using var provider = services.BuildServiceProvider();

        var mainVm = provider.GetRequiredService<StockAnalyzer.Avalonia.ViewModels.MainWindowViewModel>();
        var facade = provider.GetRequiredService<StockAnalyzer.Avalonia.ViewModels.IWorkspaceViewModelFacade>();
        var tickerStateStore = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.ITickerStateStore>();
        var suggestionProvider = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.IUniverseSuggestionProvider>();
        var lazySuggestionProvider = provider.GetRequiredService<System.Lazy<StockAnalyzer.Avalonia.Services.IUniverseSuggestionProvider>>();
        var tickerSourceResolver = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.ITickerSourceResolver>();
        var transientChartVm = provider.GetRequiredService<StockAnalyzer.Avalonia.ViewModels.ChartViewModel>();

        Assert.NotNull(mainVm);
        Assert.NotNull(mainVm.ChartViewModel);
        Assert.NotNull(transientChartVm);
        Assert.Same(facade.TickerList, tickerStateStore);
        Assert.Same(suggestionProvider, lazySuggestionProvider.Value);
        Assert.NotNull(tickerSourceResolver);
    }

    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_RegistersSingleDuckDbSnapshotSingletonForProviderAndInvalidator_AndTickerSearchEngine()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        services.AddViewModels();
        await using var provider = services.BuildServiceProvider();

        var concrete = provider.GetRequiredService<StockAnalyzer.Core.Services.Search.ParquetDiskIndexMetadataSnapshotProvider>();
        var snapshotProvider = provider.GetRequiredService<StockAnalyzer.Core.Services.Search.IMetadataSearchSnapshotProvider>();
        var snapshotInvalidator = provider.GetRequiredService<StockAnalyzer.Core.Services.Search.IMetadataSearchSnapshotInvalidator>();
        var searchEngine1 = provider.GetRequiredService<StockAnalyzer.Core.Services.Search.TickerSearchEngine>();
        var searchEngine2 = provider.GetRequiredService<StockAnalyzer.Core.Services.Search.TickerSearchEngine>();
        var syncService = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.ITickerSyncService>();
        var resolver = provider.GetRequiredService<StockAnalyzer.Avalonia.Services.ITickerSourceResolver>();

        Assert.Same(concrete, snapshotProvider);
        Assert.Same(concrete, snapshotInvalidator);
        Assert.True(concrete.CanWrite);
        Assert.Same(searchEngine1, searchEngine2);

        var marketDataProvider = provider.GetRequiredService<StockAnalyzer.Core.Services.IMarketDataProvider>();
        Assert.IsType<StockAnalyzer.Core.Services.ParquetMarketDataProvider>(marketDataProvider);

        var gateway = provider.GetRequiredService<StockAnalyzer.Core.ReadOnly.IReadOnlyStockAnalyzerGateway>();
        Assert.IsType<StockAnalyzer.Core.ReadOnly.ReadOnlyStockAnalyzerGateway>(gateway);

        const System.Reflection.BindingFlags nonPublicInstance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        Assert.Same(snapshotInvalidator, typeof(StockAnalyzer.Avalonia.Services.TickerSyncService).GetField("_snapshotInvalidator", nonPublicInstance)!.GetValue(syncService));
        Assert.Same(snapshotProvider, typeof(StockAnalyzer.Avalonia.Services.TickerSourceResolver).GetField("_snapshotProvider", nonPublicInstance)!.GetValue(resolver));
        Assert.Same(snapshotInvalidator, typeof(StockAnalyzer.Core.Services.ParquetMarketDataProvider).GetField("_metadataSearchSnapshotInvalidator", nonPublicInstance)!.GetValue(marketDataProvider));
        Assert.Same(snapshotProvider, typeof(StockAnalyzer.Core.ReadOnly.ReadOnlyStockAnalyzerGateway).GetField("_metadataSearchSnapshotProvider", nonPublicInstance)!.GetValue(gateway));
    }

    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_RegistersNoteQueryServices_AsSingletons()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        var schemaState1 = provider.GetRequiredService<StockAnalyzer.Core.Services.Notes.INoteSchemaState>();
        var schemaState2 = provider.GetRequiredService<StockAnalyzer.Core.Services.Notes.INoteSchemaState>();
        Assert.Same(schemaState1, schemaState2);

        var factory1 = provider.GetRequiredService<StockAnalyzer.Core.Services.Notes.INoteReadConnectionFactory>();
        var factory2 = provider.GetRequiredService<StockAnalyzer.Core.Services.Notes.INoteReadConnectionFactory>();
        Assert.IsType<StockAnalyzer.Avalonia.Services.StorageAwareNoteReadConnectionFactory>(factory1);
        Assert.Same(factory1, factory2);

        var queryService1 = provider.GetRequiredService<StockAnalyzer.Core.Services.Notes.INoteQueryService>();
        var queryService2 = provider.GetRequiredService<StockAnalyzer.Core.Services.Notes.INoteQueryService>();
        Assert.IsType<StockAnalyzer.Core.Services.Notes.NoteQueryService>(queryService1);
        Assert.Same(queryService1, queryService2);
    }

    [Fact]
    public async System.Threading.Tasks.Task AddCommonServices_WiresOhlcQuarantineStoreIntoAnalyticalAndRlServices()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<StockAnalyzer.Core.Services.IOhlcQuarantineStore>();
        const System.Reflection.BindingFlags nonPublicInstance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

        Assert.Same(store, typeof(StockAnalyzer.Core.Services.Backtest.Rebalance.RebalanceBacktestService).GetField("_quarantineStore", nonPublicInstance)!
            .GetValue(provider.GetRequiredService<StockAnalyzer.Core.Services.Backtest.Rebalance.IRebalanceBacktestService>()));
        var pairService = provider.GetRequiredService<StockAnalyzer.Core.Services.PairTrading.IPairTradingService>();
        var multivariateService = typeof(StockAnalyzer.Core.Services.PairTrading.PairTradingService).GetField("_multivariateService", nonPublicInstance)!.GetValue(pairService)!;
        var pairLoader = typeof(StockAnalyzer.Core.Services.PairTrading.MultivariateStatArbService).GetField("_dataLoader", nonPublicInstance)!.GetValue(multivariateService)!;
        Assert.Same(store, typeof(StockAnalyzer.Core.Services.PairTrading.PairMarketDataLoader).GetField("_quarantineStore", nonPublicInstance)!
            .GetValue(pairLoader));
        Assert.Same(store, typeof(StockAnalyzer.Core.ReadOnly.ReadOnlyStockAnalyzerGateway).GetField("_quarantineStore", nonPublicInstance)!
            .GetValue(provider.GetRequiredService<StockAnalyzer.Core.ReadOnly.IReadOnlyStockAnalyzerGateway>()));
        Assert.Same(store, typeof(StockAnalyzer.Core.Services.ReinforcementLearning.RlPortfolioService).GetField("_quarantineStore", nonPublicInstance)!
            .GetValue(provider.GetRequiredService<StockAnalyzer.Core.Services.ReinforcementLearning.IRlPortfolioService>()));
        Assert.Same(store, typeof(StockAnalyzer.Core.Services.ReinforcementLearning.RlPortfolioTransferService).GetField("_quarantineStore", nonPublicInstance)!
            .GetValue(provider.GetRequiredService<StockAnalyzer.Core.Services.ReinforcementLearning.IRlPortfolioTransferService>()));
        Assert.Same(store, typeof(StockAnalyzer.Core.Services.ReinforcementLearning.RlTrainingService).GetField("_quarantineStore", nonPublicInstance)!
            .GetValue(provider.GetRequiredService<StockAnalyzer.Core.Services.ReinforcementLearning.IRlTrainingService>()));
        Assert.Same(store, typeof(StockAnalyzer.Core.Services.ReinforcementLearning.QValueService).GetField("_quarantineStore", nonPublicInstance)!
            .GetValue(provider.GetRequiredService<StockAnalyzer.Core.Services.ReinforcementLearning.QValueService>()));
    }
}
