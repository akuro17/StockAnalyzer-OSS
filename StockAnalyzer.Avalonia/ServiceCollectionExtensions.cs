using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Serilog;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia;

public static class ServiceCollectionExtensions
{
    // The explicit nulls preserve Windows setup and isolate this seam from ambient MCP resolvers.
    internal static TrainingOrchestrator CreateGuiTrainingOrchestrator(IServiceProvider sp, bool isWindows) => new(
        sp.GetRequiredService<IPythonService>(), sp.GetRequiredService<IndicatorChannelExporter>(),
        logger: sp.GetService<ILogger<TrainingOrchestrator>>(),
        resourceSettings: sp.GetService<ITrainingResourceSettings>(),
        sourceSnapshotProvider: sp.GetService<ITrainingSourceSnapshotProvider>(),
        modelGenerations: sp.GetService<IModelGenerationRegistry>(),
        jobGate: sp.GetService<TrainingJobGate>(),
        executableResolver: isWindows ? null : new Core.Execution.ConfiguredPythonExecutableResolver(
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Core.Models.Settings.PythonSettings>>(),
            new Core.Execution.EmbeddedPythonExecutableResolver()),
        performanceProfileService: sp.GetService<IPerformanceProfileService>(),
        resourceBudgetCoordinator: sp.GetService<IResourceBudgetCoordinator>(),
        limitSource: sp.GetService<ITrainingLimitSource>(),
        trainingBudgetCoordinator: sp.GetService<TrainingBudgetCoordinator>(),
        executableFailureClassifier: isWindows ? null : new GuiSupervisedPythonFailureClassifier(),
        quarantineStore: sp.GetService<IOhlcQuarantineStore>());
    public static void AddCommonServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Bridges ILogger<T> (used throughout ViewModels/Services) to the Serilog sinks configured
        // in Program.cs. Without this, ILogger<T>.LogXxx() calls are silently dropped (no provider
        // attached), while only direct Serilog.Log.* calls reach the log files.
        services.AddLogging(builder => builder.AddSerilog());
        services.AddOptions();

        // Register configuration itself
        services.AddSingleton<IConfiguration>(configuration);

        // Register configuration options with DI
        services.Configure<ThemeSettings>(configuration.GetSection("ThemeSettings"));
        services.AddStockAnalyzerSettingsOptions(configuration);
        services.Configure<Core.Models.Settings.PredictionMonitoringSettings>(configuration.GetSection(Core.Models.Settings.PredictionMonitoringSettings.SectionName));
        services.Configure<Core.Models.Settings.FileReplaceRetrySettings>(configuration.GetSection(Core.Models.Settings.FileReplaceRetrySettings.SectionName));
        services.Configure<TickersSettings>(configuration.GetSection("Tickers"));
        services.Configure<Core.Models.Settings.LayoutSettings>(configuration.GetSection("Layout"));

        // Register custom settings
        services.AddSingleton<Core.Services.IStockAnalyzerSettings, Core.Services.StockAnalyzerSettings>();
        services.AddSingleton<Core.Interfaces.IWorkspaceSerializationService, Core.Services.WorkspaceSerializationService>();
        services.AddSingleton<Core.Theme.IThemeManager>(sp =>
        {
            var dispatcher = sp.GetService<Core.Theme.IThemeVariantDispatcher>();
            var logger = sp.GetService<ILogger<Core.Theme.ThemeManager>>();
            return new Core.Theme.ThemeManager(
                dispatcher,
                onPersistenceError: logger is null
                    ? null
                    : (msg, ex) => Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, ex, "{Message}", msg));
        });
        services.AddSingleton<IFontSettingsManager, FontSettingsManager>();
        services.AddSingleton<PythonSettingsManager>();
        services.AddSingleton<IPythonSettingsManager>(sp => sp.GetRequiredService<PythonSettingsManager>());
        services.AddSingleton<IPythonSettingsPersistence>(sp => sp.GetRequiredService<PythonSettingsManager>());
        services.AddSingleton<IApplicationPythonPathSettingsStore>(_ =>
            new ApplicationPythonPathSettingsStore(System.IO.Path.Combine(AppContext.BaseDirectory, "appsettings.json")));
        services.AddSingleton<IPredictionSettingsManager, PredictionSettingsManager>();
        services.AddSingleton<Core.Services.ITrainingResourceSettings>(
            _ => new Core.Services.TrainingResourceSettings());
        services.AddSingleton(_ => new Core.Services.PairTrading.PairWalkForwardSettingsStore());
        services.AddSingleton<Core.Services.IPerformanceProfileService>(sp =>
            new Core.Services.PerformanceProfileService(
                sp.GetService<Microsoft.Extensions.Options.IOptions<Core.Models.Settings.RenderingSettings>>(),
                sp.GetService<Microsoft.Extensions.Options.IOptions<Core.Models.Settings.InfrastructureSettings>>(),
                sp.GetService<ILogger<Core.Services.PerformanceProfileService>>()));
        services.AddSingleton<Core.Services.IResourceBudgetCoordinator, Core.Services.ResourceBudgetCoordinator>();
        // Supervised training: its limits follow the machine and the saved settings, and it is admitted by a coordinator of its own.
        services.AddSingleton<Core.Services.ITrainingLimitSource, Core.Services.ProfileTrainingLimitSource>();
        services.AddSingleton(sp => new Core.Services.TrainingBudgetCoordinator(
            new Core.Services.ResourceBudgetCoordinator(sp.GetRequiredService<Core.Services.IPerformanceProfileService>())));
        services.AddSingleton(sp =>
            new Core.Services.DslExecutionService(
                sp.GetService<Core.Services.IPerformanceProfileService>(),
                sp.GetService<Core.Services.IDataService>(),
                sp.GetService<Core.Services.IResourceBudgetCoordinator>(),
                sp.GetRequiredService<Core.ReadOnly.Search.IExternalSearchDatasetProvider>(),
                sp.GetRequiredService<Core.ReadOnly.IReadOnlyMarketDataSource>()));
        services.AddSingleton<Core.Services.IDslExecutionService>(sp => sp.GetRequiredService<Core.Services.DslExecutionService>());
        services.AddSingleton<Core.Services.IDslEffectiveDateExecutionService>(sp => sp.GetRequiredService<Core.Services.DslExecutionService>());
        services.AddSingleton<Core.Services.IDslWorkbenchFileService, Core.Services.DslWorkbenchFileService>();
        services.AddSingleton<Core.Services.Notes.INotesSettingsManager, NotesSettingsManager>();
        services.AddSingleton<Core.Services.Tickers.ITickersSettingsManager, TickersSettingsManager>();
        services.AddSingleton<Core.Services.IChartSettingsManager, Core.Services.ChartSettingsManager>();
        services.AddSingleton<Core.Interfaces.ITemplateService, Core.Services.TemplateService>();
        services.AddSingleton<Core.Interfaces.IIndicatorUserDefaultService, Core.Services.IndicatorUserDefaultService>();
        services.AddSingleton<Core.Interfaces.ISourceIndicatorService, Core.Services.SourceIndicatorService>();
        services.AddSingleton<Core.Interfaces.IDynamicPeriodDriverService, Core.Services.DynamicPeriodDriverService>();
        services.AddSingleton<Core.Services.ISymbolLookupSnapshotProvider>(sp => new AvaloniaMarketDataSymbolLookupSnapshotProvider(
            sp.GetRequiredService<Core.Services.IMarketDataProvider>()));
        services.AddSingleton<Services.Drawing.ChartDrawingRepository>(sp => new Services.Drawing.ChartDrawingRepository(
            sp.GetService<ILogger<Services.Drawing.ChartDrawingRepository>>(),
            sp.GetRequiredService<Core.Services.ISymbolLookupSnapshotProvider>()));
        services.AddSingleton<Services.Drawing.IChartDrawingRepository>(sp => sp.GetRequiredService<Services.Drawing.ChartDrawingRepository>());
        services.AddSingleton<Services.Drawing.IDrawingDocumentRepository, Services.Drawing.DrawingDocumentRepository>();
        services.AddSingleton<Services.Drawing.DrawingDocumentSessionStore>();
        services.AddSingleton<Services.Drawing.IIconDrawingService, Services.Drawing.IconDrawingService>();
        services.AddTransient<Services.Drawing.IDrawingLayerService, Services.Drawing.DrawingLayerService>();
        services.AddSingleton<Core.Services.IDispatcherService, Services.DispatcherService>();
        services.AddSingleton<Core.Services.IClipboardService, Services.ClipboardService>();
        services.AddSingleton<Core.Interfaces.ILocalizationService, Services.LocalizationService>();
        services.AddSingleton<Core.Interfaces.IDesignTimeDetector, Services.DesignTimeDetector>();
        services.AddSingleton<Services.IExternalFileOpener, Services.ExternalFileOpener>();
        services.AddSingleton<CommunityToolkit.Mvvm.Messaging.IMessenger>(CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default);

        // Register Layout State Store and Scheduler
        services.AddSingleton(sp => new Core.Models.UI.LayoutStateStore(
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Core.Models.UI.LayoutStateStore>>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Core.Models.Settings.LayoutSettings>>().Value));
        services.AddSingleton<ILayoutSaveScheduler, LayoutSaveScheduler>();

        // Register Workspace Coordinator and Options
        services.Configure<WorkspaceCoordinatorOptions>(configuration.GetSection("Workspace"));
        services.AddSingleton<Core.Services.IWorkspaceTolerantReader, Core.Services.WorkspaceTolerantReader>();
        services.AddSingleton<Core.Common.CorruptFilePreserver>();
        services.AddSingleton<IWorkspaceCoordinator, WorkspaceCoordinator>();


        // Register Core Indicator Pipeline Dependencies
        services.AddSingleton<Core.Models.Indicators.IIndicatorFactory, Core.Models.Indicators.IndicatorFactory>();

        services.AddSingleton<IDialogService>(sp => new Services.DialogService(sp));
        services.AddSingleton<Services.Export.ChartImageExportService>();
        services.AddSingleton<Services.Export.IChartImageExportService>(sp => sp.GetRequiredService<Services.Export.ChartImageExportService>());
        services.AddSingleton<Services.Export.ILayeredChartImageExportService>(sp => sp.GetRequiredService<Services.Export.ChartImageExportService>());
        services.AddSingleton<Services.Export.IIndicatorImageExportService>(sp => sp.GetRequiredService<Services.Export.ChartImageExportService>());
        services.TryAddSingleton<Core.ReadOnly.IReadOnlyChartAppearanceSource>(sp =>
            new Core.ReadOnly.FileReadOnlyChartAppearanceSource(
                sp.GetService<ILogger<Core.ReadOnly.FileReadOnlyChartAppearanceSource>>()));
        services.TryAddSingleton<Func<Core.Services.Export.IChartExportWriteGateway, Core.Services.Export.ChartBatchExportService>>(sp =>
            writeGateway => new Core.Services.Export.ChartBatchExportService(
                sp.GetRequiredService<Core.ReadOnly.IReadOnlyStockAnalyzerGateway>(),
                writeGateway,
                sp.GetRequiredService<Core.Services.IResourceBudgetCoordinator>(),
                sp.GetService<Core.ReadOnly.IReadOnlyChartAppearanceSource>(),
                sp.GetService<Core.ReadOnly.ITickerGroupResolver>()));
        services.AddSingleton<ITickerSyncService, Services.TickerSyncService>();
        services.AddSingleton<Core.Services.IReadOnlyParquetConnectionPool, Core.Services.ReadOnlyDuckDbConnectionPool>();
        services.TryAddSingleton(sp =>
        {
            long? hostBudget = sp.GetService<Core.Services.IPerformanceProfileService>()?.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value;
            return new Core.Services.Search.Knowledge.SearchMemoryBudgetCoordinator(hostBudget);
        });
        services.TryAddSingleton<Core.Services.Search.Query.IRelationPresetCatalog, Core.Services.Search.Query.EmbeddedRelationPresetCatalog>();
        services.TryAddSingleton<Core.Services.Search.Knowledge.IEntityAliasResolver, Core.Services.Search.Knowledge.EntityAliasResolver>();
        services.TryAddSingleton<Core.Services.Search.Knowledge.IKnowledgeSnapshotProvider>(sp =>
        {
            string dataRoot = Core.Common.PathDiscovery.ResolveDataRootWithoutCreating();
            string searchDir = System.IO.Path.Combine(dataRoot, Core.Common.PathDiscovery.SearchFolderName);
            return new Core.Services.Search.Knowledge.ParquetKnowledgeSnapshotProvider(
                searchDir,
                sp.GetRequiredService<Core.Services.Search.Knowledge.SearchMemoryBudgetCoordinator>());
        });
        services.TryAddSingleton<Core.Services.Search.Knowledge.IStructuredTagQueryService, Core.Services.Search.Knowledge.StructuredTagQueryService>();
        services.TryAddSingleton<Core.Services.Search.Knowledge.IRelationGraphQueryService, Core.Services.Search.Knowledge.RelationGraphQueryService>();
        services.TryAddSingleton<Core.ReadOnly.Search.IExternalSearchDatasetProvider, Core.ReadOnly.Search.KnowledgeExternalDatasetProvider>();

        services.AddSingleton<Core.Services.Search.DuckDbMetadataSearchSnapshotProvider>();
        services.AddSingleton<Core.Services.Search.ParquetDiskIndexMetadataSnapshotProvider>(sp =>
            new Core.Services.Search.ParquetDiskIndexMetadataSnapshotProvider(
                sp.GetRequiredService<Core.Services.Search.DuckDbMetadataSearchSnapshotProvider>(),
                sp.GetRequiredService<Core.Services.IReadOnlyParquetConnectionPool>(),
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Core.Models.MarketDataSettings>>(),
                sp.GetService<Core.Services.IPerformanceProfileService>(),
                allowWrite: true,
                dataStorageState: sp.GetService<Core.Common.IDataStorageState>(),
                logger: sp.GetService<ILogger<Core.Services.Search.ParquetDiskIndexMetadataSnapshotProvider>>(),
                budgetCoordinator: sp.GetRequiredService<Core.Services.Search.Knowledge.SearchMemoryBudgetCoordinator>()));
        services.AddSingleton<Core.Services.Search.IMetadataSearchSnapshotProvider>(sp =>
            sp.GetRequiredService<Core.Services.Search.ParquetDiskIndexMetadataSnapshotProvider>());
        services.AddSingleton<Core.Services.Search.IMetadataSearchSnapshotInvalidator>(sp =>
            sp.GetRequiredService<Core.Services.Search.ParquetDiskIndexMetadataSnapshotProvider>());
        services.AddSingleton<Core.Services.Search.TickerSearchEngine>();
        services.AddSingleton<Core.Services.ParquetDataService>();
        services.AddSingleton<Core.Services.PairTrading.IPairRawBarSource>(sp =>
            sp.GetRequiredService<Core.Services.ParquetDataService>());
        // The synthetic symbols get their own aligner that never carries a close forward; the shared IComparisonDataAligner below keeps the chart's gap filling.
        services.AddSingleton<Core.Services.IDataService>(sp => new Core.Services.SyntheticSymbolDataService(
            sp.GetRequiredService<Core.Services.ParquetDataService>(),
            Core.Services.ComparisonDataAligner.CreateStrict(
                sp.GetRequiredService<Core.Services.ParquetDataService>(),
                sp.GetService<Microsoft.Extensions.Logging.ILogger<Core.Services.ComparisonDataAligner>>()),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Core.Services.SyntheticSymbolDataService>>(),
            sp.GetRequiredService<Core.Services.ISymbolLookupSnapshotProvider>(),
            sp.GetService<Core.Services.IOhlcQuarantineStore>()));
        services.AddSingleton<Core.Services.ITimeFrameManager>(sp => Core.Services.TimeFrameManager.CreateConfigured(
            sp.GetRequiredService<Core.Services.IDataService>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Core.Models.MarketDataSettings>>().Value.TimeFrameCacheMaxEntries,
            sp.GetService<ILogger<Core.Services.TimeFrameManager>>(),
            sp.GetRequiredService<Core.Services.ISymbolLookupSnapshotProvider>()));
        services.AddSingleton<Services.Drawing.IMagnetSnapService, Services.Drawing.MagnetSnapService>();
        services.AddSingleton<Services.Drawing.ISmartGuideService, Services.Drawing.SmartGuideService>();
        services.AddSingleton<Services.IDrawingToolPresetService>(Services.DrawingToolPresetService.Shared);
        services.AddTransient<Services.VolumeProfileViewportCoordinator>();
        services.AddTransient<Services.TimeAtPriceViewportCoordinator>();

        // Registry-driven DrawingSettingsDialog panels: new drawing tools plug in by implementing
        // IDrawingSettingsPanelDefinition and registering an instance here, instead of adding a
        // branch inside DrawingSettingsDialog itself.
        services.AddSingleton<IDrawingSettingsPanelRegistry>(sp =>
        {
            var registry = new DrawingSettingsPanelRegistry();
            registry.Register(new LineTextSettingsPanelDefinition());
            registry.Register(new TextSettingsPanelDefinition());
            registry.Register(new PriceLabelSettingsPanelDefinition());
            registry.Register(new HorizontalLineSettingsPanelDefinition());
            registry.Register(new TrendLineSettingsPanelDefinition());
            registry.Register(new NurbsTrendCurveSettingsPanelDefinition());
            registry.Register(new EllipseSettingsPanelDefinition());
            registry.Register(new EllipseAnnulusSettingsPanelDefinition());
            registry.Register(new NurbsConicShapeSettingsPanelDefinition());
            registry.Register(new NurbsWeightedCurveSettingsPanelDefinition());
            registry.Register(new FixedRangeVolumeProfileSettingsPanelDefinition());
            registry.Register(new TimeAtPriceSettingsPanelDefinition());
            registry.Register(new DistributionRangeSettingsPanelDefinition());
            registry.Register(new RangeRegimeDiagnosticCardSettingsPanelDefinition());
            registry.Register(new AnchoredVwapSettingsPanelDefinition());
            registry.Register(new FftSpectrumSettingsPanelDefinition());
            registry.Register(new BarPatternSettingsPanelDefinition());
            registry.Register(new GeometricPatternSettingsPanelDefinition());
            registry.Register(new HarmonicPatternSettingsPanelDefinition());
            registry.Register(new AutoElliottWaveSettingsPanelDefinition());
            registry.Register(new LongShortPositionSettingsPanelDefinition());
            registry.Register(new PolylineSettingsPanelDefinition());
            registry.Register(new RangeSplineSettingsPanelDefinition());
            registry.Register(new DtwProjectionSettingsPanelDefinition());
            registry.Register(new KalmanFilterProjectionSettingsPanelDefinition());
            registry.Register(new ClothoidCurveProjectionSettingsPanelDefinition());
            registry.Register(new ClothoidArrowSettingsPanelDefinition());
            registry.Register(new ClothoidZoneSettingsPanelDefinition());
            registry.Register(new ArimaProjectionSettingsPanelDefinition());
            registry.Register(new FftProjectionSettingsPanelDefinition());
            registry.Register(new HmmProjectionSettingsPanelDefinition());
            registry.Register(new PearsonProjectionSettingsPanelDefinition());
            registry.Register(new FrechetProjectionSettingsPanelDefinition());
            registry.Register(new SsaProjectionSettingsPanelDefinition());
            registry.Register(new SsaMultiComponentSettingsPanelDefinition());
            registry.Register(new SsaStructuralPivotsSettingsPanelDefinition());
            registry.Register(new SsaDynamicEnvelopesSettingsPanelDefinition());
            registry.Register(new SsaProjectedTargetsSettingsPanelDefinition());
            registry.Register(new SsaSupportResistanceSettingsPanelDefinition());
            registry.Register(new SsaAnomalyHighlightSettingsPanelDefinition());
            registry.Register(new CatenaryCurveSettingsPanelDefinition());
            registry.Register(new HoughAutoLinesSettingsPanelDefinition());
            registry.Register(new HoughParabolicCurveSettingsPanelDefinition());
            registry.Register(new HoughKeyLevelsSettingsPanelDefinition());
            registry.Register(new HoughResonantFanSettingsPanelDefinition());
            registry.Register(new HoughMagneticLineSettingsPanelDefinition());
            registry.Register(new AutoTimeCycleSettingsPanelDefinition());
            registry.Register(new InformationSettingsPanelDefinition());
            registry.Register(new IconSettingsPanelDefinition());
            registry.Register(new SpiralSettingsPanelDefinition());
            registry.Register(new FibonacciRetracementSettingsPanelDefinition());
            registry.Register(new CyclicLinesSettingsPanelDefinition());
            registry.Register(new IchimokuTimeLinesSettingsPanelDefinition());
            registry.Register(new RelativePerformanceLineSettingsPanelDefinition(
                sp.GetService<Core.Services.IChartSettingsManager>(),
                sp.GetService<Core.Services.IMarketDataProvider>(),
                sp.GetService<Core.Services.IDispatcherService>(),
                sp.GetService<ILogger<RelativePerformanceLineSettingsPanelDefinition>>()));
            return registry;
        });
        services.AddTransient<Services.IToastNotificationService, Services.ToastNotificationService>();
        services.AddSingleton<IDetachedWindowFactory, DetachedWindowFactory>();
        services.AddSingleton<ITearOffService, TearOffService>();
        services.AddSingleton<IContainerRegistry, ContainerRegistry>();
        services.AddSingleton<IWindowBoundaryService, WindowBoundaryService>();
        services.AddSingleton<IWindowManagementService, WindowManagementService>();
        services.AddSingleton<IDetachedTabManager, DetachedTabManager>();

        // TimeFrame Parquet Generator
        services.AddSingleton<Core.Services.ITimeFrameParquetGenerator, Core.Services.TimeFrameParquetGenerator>();

        // Screener
        services.AddSingleton<Core.Services.IPythonService, Core.Services.PythonService>(); // SmartScreener dependency
        services.AddSingleton<Core.Services.IPythonEnvironmentInspector, Core.Services.PythonEnvironmentInspector>(); // About page environment probe (read-only, never triggers setup)
        services.AddSingleton<Core.Services.IPatternRecognitionService, Core.Services.PatternRecognitionService>();
        services.AddSingleton<Core.Services.PatternRecognitionService>();
        services.AddSingleton<Core.Services.SmartScreenerService>();
        services.AddSingleton<Core.Services.IScreenerService, Core.Services.ScreenerService>();
        services.AddSingleton<Core.Services.Screener.ISignalBundleEvaluator, Core.Services.Screener.SignalBundleEvaluator>();
        services.AddSingleton<Core.Services.ScreenerService>();
        services.AddSingleton<Core.Services.Screener.IScreenerTemplateEvaluator, Core.Services.Screener.ScreenerTemplateEvaluator>();
        services.AddSingleton<Core.Services.MarketStructureService>();
        services.AddSingleton<Core.Services.PredictionService>();
        services.AddSingleton<Core.Services.IEnsembleSettingsManager, Core.Services.EnsembleSettingsManager>();
        services.AddSingleton<Core.Services.IPredictionService, Core.Services.EnsemblePredictionService>();
        services.AddSingleton<Core.Services.IGraphPredictionService, Core.Services.GraphPredictionService>(); // T25: multi-symbol graph consumer, independent of the single-symbol prediction services
        services.AddSingleton<Core.Services.ReinforcementLearning.RlArtifactSettings>();
        services.AddSingleton<Core.Services.ModelGenerationRegistry>(sp =>
        {
            var registry = new Core.Services.ModelGenerationRegistry(sp.GetRequiredService<Core.Services.IStockAnalyzerSettings>());
            var replaceRetry = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Core.Models.Settings.FileReplaceRetrySettings>>().Value;
            var replaceRetryLogger = sp.GetService<ILogger<Core.Services.ModelGenerationRegistry>>();
            foreach (var warning in Core.Models.Settings.FileReplaceRetrySettingsValidator.Validate(replaceRetry)) replaceRetryLogger?.LogWarning("{SettingWarning}", warning);
            registry.ConfigureFileReplaceRetry(replaceRetry);
            registry.ConfigureRlArtifacts(Core.Common.PathDiscovery.ResolveDataPath(null, "Data"),
                sp.GetRequiredService<Core.Services.ReinforcementLearning.RlArtifactSettings>());
            return registry;
        });
        // Read-only mode (the Data folder is not writable): the writable store cannot even take its coordination lock, so the application is given the
        // existing zero-mutation registry instead (it reads what is stored; every mutation is refused and the UI has disabled them up front).
        // The concrete ModelGenerationRegistry above is only built on the writable path.
        services.AddSingleton<Core.Services.ReinforcementLearning.ReadOnlyModelGenerationRegistry>();
        services.AddSingleton<Core.Services.IModelGenerationRegistry>(sp => Core.Common.DataStorageGuard.IsWritable(sp.GetService<Core.Common.IDataStorageState>()) ? sp.GetRequiredService<Core.Services.ModelGenerationRegistry>() : sp.GetRequiredService<Core.Services.ReinforcementLearning.ReadOnlyModelGenerationRegistry>());
        services.AddSingleton<Core.Services.ReinforcementLearning.IRlModelGenerationRegistry>(sp => Core.Common.DataStorageGuard.IsWritable(sp.GetService<Core.Common.IDataStorageState>()) ? sp.GetRequiredService<Core.Services.ModelGenerationRegistry>() : sp.GetRequiredService<Core.Services.ReinforcementLearning.ReadOnlyModelGenerationRegistry>());
        services.AddSingleton<Core.Services.ReinforcementLearning.IRlTrainingService, Core.Services.ReinforcementLearning.RlTrainingService>();
        services.AddSingleton<Core.Services.ReinforcementLearning.QValueService>();
        services.AddSingleton<Core.Services.ReinforcementLearning.RlDialogDataService>();
        services.AddSingleton<Services.IRlReplayTarget, Services.MainChartRlReplayTarget>();
        services.AddSingleton<Services.IPredictionRunTarget, Services.MainChartPredictionRunTarget>();
        // The pre-filled start and end date of the Training Wizard, the RL window and the Portfolio RL window come from the stored bar dates.
        services.AddSingleton<Core.Services.StoredPeriod.IStoredPeriodAdvisor>(sp => new Core.Services.StoredPeriod.StoredPeriodAdvisor(
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<MarketDataSettings>>()));
        // Portfolio RL: tunables from the "RlPortfolio" section; a value outside the hard bands stops the start-up with an exception naming the key.
        var portfolioSettings = configuration.GetSection(Core.Models.Settings.RlPortfolioSettings.SectionName).Get<Core.Models.Settings.RlPortfolioSettings>()
            ?? new Core.Models.Settings.RlPortfolioSettings();
        _ = Core.Models.Settings.RlPortfolioSettingsValidator.Validate(portfolioSettings, Core.Models.ReinforcementLearning.RlTrainingValidation.FreezeLimits(continuous: true));
        services.AddSingleton<Core.Services.ReinforcementLearning.IRlPortfolioService>(sp =>
        {
            var service = new Core.Services.ReinforcementLearning.RlPortfolioService(
                portfolioSettings,
                sp.GetRequiredService<Core.Services.TrainingJobGate>(),
                quarantineStore: sp.GetService<Core.Services.IOhlcQuarantineStore>());
            var portfolioLogger = sp.GetService<ILogger<Core.Services.ReinforcementLearning.RlPortfolioService>>();
            foreach (var warning in service.Warnings) portfolioLogger?.LogWarning("{SettingWarning}", warning);
            return service;
        });
        // Stored base models (fine-tune and evaluation without training) run on the same settings, the same data root and the same training gate as the portfolio service.
        services.AddSingleton<Core.Services.ReinforcementLearning.IRlPortfolioTransferService>(sp =>
            new Core.Services.ReinforcementLearning.RlPortfolioTransferService(
                portfolioSettings,
                sp.GetRequiredService<Core.Services.TrainingJobGate>(),
                quarantineStore: sp.GetService<Core.Services.IOhlcQuarantineStore>()));
        services.AddSingleton<Services.ITickerSourceResolver>(sp => new Services.TickerSourceResolver(
            sp.GetRequiredService<Core.Services.IMarketDataProvider>(), sp.GetRequiredService<Core.Interfaces.IWatchlistManager>(),
            sp.GetRequiredService<Services.ITickerStateStore>(),
            sp.GetService<Core.Services.Search.IMetadataSearchSnapshotProvider>()));
        services.AddSingleton<Core.Services.ReinforcementLearning.IQValueService>(sp => sp.GetRequiredService<Core.Services.ReinforcementLearning.QValueService>());
        services.AddSingleton<Core.Services.IModelAnalysisService, Core.Services.ModelAnalysisService>();
        services.AddSingleton<Core.Services.IModelMetadataAnnotationService, Core.Services.ModelMetadataAnnotationService>();
        services.AddSingleton<Core.Services.IAttentionService, Core.Services.AttentionService>(); // T24b: attention overlay of the newest prediction
        services.AddSingleton<Core.Services.IEnsembleAttentionService, Core.Services.EnsembleAttentionService>(); // the same overlay for a saved ensemble
        services.AddSingleton<Core.Services.IModelExplainabilityService, Core.Services.ModelExplainabilityService>();
        services.AddSingleton<Core.Services.IMLDataProcessor, Core.Services.MLDataProcessor>();
        services.AddSingleton<Core.Services.IndicatorChannelExporter>(); // TrainingOrchestrator dependency
        services.AddSingleton<Core.Services.ITrainingSourceSnapshotProvider, Core.Services.TrainingSourceSnapshotProvider>();
        services.AddSingleton<Core.Services.ITrainingOrchestrator>(sp => CreateGuiTrainingOrchestrator(sp, OperatingSystem.IsWindows()));
        services.AddSingleton<Core.Services.TrainingJobGate>();
        // The backend (legacy JSON or monitoring.db) is selected once at startup; one instance (and one monitor gate) per
        // backend sits behind the cached-read, current-health and notification-outbox contracts.
        services.AddSingleton<Core.Services.PredictionMonitoringBackendFactory>();
        services.AddSingleton<Core.Services.IPredictionLogService>(sp => sp.GetRequiredService<Core.Services.PredictionMonitoringBackendFactory>().Log);
        services.AddSingleton<Core.Services.ICurrentPredictionHealthService>(sp => sp.GetRequiredService<Core.Services.PredictionMonitoringBackendFactory>().Health);
        services.AddSingleton<Core.Services.IMonitoringNotificationOutbox>(sp => sp.GetRequiredService<Core.Services.PredictionMonitoringBackendFactory>().Outbox);
        // Producer-attested evidence is dormant by default (no enrollment) and exists only with the SQLite backend; the diagnostics
        // resolve to null with the JSON backend.
        services.AddSingleton<Core.Models.IAttestedEvidenceDiagnostics>(sp => sp.GetRequiredService<Core.Services.PredictionMonitoringBackendFactory>().Diagnostics ?? new Core.Models.NoAttestedEvidenceDiagnostics());
        services.AddSingleton<IAttestedMonitoringRefresher, AttestedMonitoringRefresher>();
        services.AddSingleton<Core.Services.IRetrainingScheduler, Core.Services.RetrainingScheduler>();
        services.AddSingleton<IMonitoringWorkOwner, MonitoringWorkOwner>();
        services.AddSingleton<PredictionOperationsLifetime>();
        services.AddSingleton<Core.Services.IModelDeploymentService, Core.Services.ModelDeploymentService>();
        services.AddSingleton<Core.Services.IExperimentLogService, Core.Services.ExperimentLogService>();
        services.AddSingleton<Core.Services.IComparisonDataAligner>(sp => new Core.Services.ComparisonDataAligner(
            sp.GetRequiredService<Core.Services.ParquetDataService>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Core.Services.ComparisonDataAligner>>()));
        services.AddSingleton<Core.Services.Analysis.IAnalysisPipelineService, Core.Services.Analysis.AnalysisPipelineService>();
        services.AddSingleton<Core.ReadOnly.IReadOnlyMarketDataSource>(sp =>
            sp.GetRequiredService<Core.Services.IMarketDataProvider>() is Core.Services.ParquetMarketDataProvider parquetProvider
                ? new Core.ReadOnly.ParquetReadOnlyMarketDataSource(parquetProvider)
                : new Core.ReadOnly.EmptyReadOnlyMarketDataSource());
        services.AddSingleton<Core.ReadOnly.IReadOnlyFundamentalsSource>(sp => new Core.ReadOnly.ParquetFundamentalsSource(
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Core.Models.MarketDataSettings>>(),
            sp.GetRequiredService<Core.Services.IReadOnlyParquetConnectionPool>(),
            sp.GetRequiredService<Core.Services.DuckDBConnectionManager>(),
            sp.GetService<ILogger<Core.ReadOnly.ParquetFundamentalsSource>>()));
        services.AddSingleton<Core.ReadOnly.ISplitDividendSource>(sp => new Core.ReadOnly.ParquetSplitDividendSource(
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Core.Models.MarketDataSettings>>(),
            sp.GetRequiredService<Core.Services.IReadOnlyParquetConnectionPool>(),
            sp.GetRequiredService<Core.Services.DuckDBConnectionManager>(),
            sp.GetService<ILogger<Core.ReadOnly.ParquetSplitDividendSource>>()));
        services.AddSingleton<Core.Services.Screener.IScreenerTemplateEvaluator>(sp =>
            new Core.Services.Screener.ScreenerTemplateEvaluator(
                sp.GetRequiredService<Core.Services.IScreenerService>(),
                sp.GetService<Core.Services.Analysis.IRsRatingClosesProvider>(),
                sp.GetService<Core.Services.Analysis.IMarketBreadthSeriesProvider>()));
        services.AddSingleton<Core.ReadOnly.IReadOnlyTemplateSource>(_ =>
            new Core.ReadOnly.FileReadOnlyTemplateSource(
                Core.Common.PathDiscovery.ResolveTemplatesDirectoryWithoutCreating(Core.Models.Templates.TemplateType.Screener),
                Core.Common.PathDiscovery.ResolveTemplatesDirectoryWithoutCreating(Core.Models.Templates.TemplateType.BacktestCondition),
                Core.Common.PathDiscovery.ResolveTemplatesDirectoryWithoutCreating(Core.Models.Templates.TemplateType.SearchQuery)));
        services.AddSingleton<Core.ReadOnly.IReadOnlyWorkspaceSource>(_ =>
            new Core.ReadOnly.FileReadOnlyWorkspaceSource(
                Core.Common.PathDiscovery.ResolveConfigPathWithoutCreating(Core.Constants.LayoutConstants.DefaultWorkspaceFileName)));
        services.AddSingleton<Core.Services.Analysis.IChartSeriesCalculationService, Core.Services.Analysis.ChartSeriesCalculationService>();
        services.AddSingleton<Core.Services.Backtest.Rebalance.IRebalanceBacktestService>(sp =>
            new Core.Services.Backtest.Rebalance.RebalanceBacktestService(
                sp.GetRequiredService<Core.Services.IDataService>(),
                sp.GetRequiredService<Core.Services.IScreenerService>(),
                sp.GetService<Core.ReadOnly.IReadOnlyMarketDataSource>(),
                sp.GetService<Core.ReadOnly.IReadOnlyFundamentalsSource>(),
                sp.GetService<Core.ReadOnly.ISplitDividendSource>(),
                sp.GetService<TimeProvider>(),
                quarantineStore: sp.GetService<Core.Services.IOhlcQuarantineStore>()));
        services.AddSingleton<Core.Services.PairTrading.IPairTradingService>(sp =>
            new Core.Services.PairTrading.PairTradingService(
                sp.GetRequiredService<Core.Services.PairTrading.IPairRawBarSource>(),
                sp.GetService<Core.ReadOnly.IReadOnlyMarketDataSource>(),
                sp.GetService<TimeProvider>(),
                quarantineStore: sp.GetService<Core.Services.IOhlcQuarantineStore>()));
        services.AddSingleton<Core.ReadOnly.IReadOnlyStockAnalyzerGateway>(sp =>
            new Core.ReadOnly.ReadOnlyStockAnalyzerGateway(
                sp.GetRequiredService<Core.ReadOnly.IReadOnlyMarketDataSource>(),
                new Core.ReadOnly.AggregatingDataService(
                    sp.GetRequiredService<Core.Services.IDataService>(),
                    sp.GetRequiredService<Core.Services.ITimeFrameManager>()),
                sp.GetRequiredService<Core.Services.Analysis.IAnalysisPipelineService>(),
                sp.GetRequiredService<Core.Services.IScreenerService>(),
                sp.GetRequiredService<Core.ReadOnly.IReadOnlyTemplateSource>(),
                sp.GetRequiredService<Core.Services.Screener.IScreenerTemplateEvaluator>(),
                sp.GetRequiredService<Core.Services.IBacktestRunPreparationService>(),
                sp.GetRequiredService<Core.Services.Backtest.Evaluation.IBacktestEvaluationService>(),
                sp.GetRequiredService<Core.Services.Analysis.IChartSeriesCalculationService>(),
                sp.GetService<Core.Services.Analysis.IRsRatingClosesProvider>(),
                sp.GetService<Core.Services.Analysis.IMarketBreadthSeriesProvider>(),
                fundamentalsSource: sp.GetService<Core.ReadOnly.IReadOnlyFundamentalsSource>(),
                splitDividendSource: sp.GetService<Core.ReadOnly.ISplitDividendSource>(),
                timeProvider: sp.GetService<TimeProvider>(),
                pairTradingService: sp.GetService<Core.Services.PairTrading.IPairTradingService>(),
                metadataSearchSnapshotProvider: sp.GetService<Core.Services.Search.IMetadataSearchSnapshotProvider>(),
                quarantineStore: sp.GetService<Core.Services.IOhlcQuarantineStore>()));
        services.AddSingleton<Core.ReadOnly.ITickerGroupResolver>(sp => new Core.ReadOnly.TickerGroupResolver(
            new Lazy<Core.ReadOnly.IReadOnlyStockAnalyzerGateway>(() => sp.GetRequiredService<Core.ReadOnly.IReadOnlyStockAnalyzerGateway>(), System.Threading.LazyThreadSafetyMode.ExecutionAndPublication),
            sp.GetRequiredService<Core.ReadOnly.IReadOnlyWorkspaceSource>()));
        services.AddSingleton<Core.Services.Analysis.IMarketBreadthSeriesProvider, Core.Services.Analysis.MarketBreadthSeriesProvider>();
        services.AddSingleton<Core.Services.SignalOrchestrator>();
        services.TryAddSingleton(_ => Core.Services.PortfoliosLocation.Default());
        services.AddSingleton<Core.Services.UserPortfolioRepository>(sp => new Core.Services.UserPortfolioRepository(
            sp.GetRequiredService<Core.Services.DuckDBConnectionManager>(),
            customPath: null,
            logger: sp.GetService<ILogger<Core.Services.UserPortfolioRepository>>(),
            dataStorageState: sp.GetService<Core.Common.IDataStorageState>()));
        services.AddSingleton<Core.Interfaces.IUserPortfolioRepository>(sp => sp.GetRequiredService<Core.Services.UserPortfolioRepository>());
        services.AddSingleton<Core.Interfaces.IPortfolioLedgerStore>(sp => sp.GetRequiredService<Core.Services.UserPortfolioRepository>());
        services.Configure<Core.Models.Settings.PortfoliosExternalSyncSettings>(configuration.GetSection(Core.Models.Settings.PortfoliosExternalSyncSettings.SectionName));
        services.AddSingleton<Services.ExternalPortfolioChangeMonitor>();
        services.AddSingleton<Core.Interfaces.IPortfolioManager, Core.Services.PortfolioManager>();
        services.AddSingleton<Core.Interfaces.IWatchlistManager, Core.Services.WatchlistManager>();

        // Fast Screening (DuckDB/Parquet)
        services.AddSingleton<Core.Services.DuckDBConnectionManager>();
        services.AddSingleton<Core.Services.IOhlcQuarantineStore>(sp => new Core.Services.OhlcQuarantineStore(
            sp.GetRequiredService<Core.Services.DuckDBConnectionManager>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Core.Models.MarketDataSettings>>(),
            sp.GetService<Core.Common.IDataStorageState>(),
            sp.GetService<ILogger<Core.Services.OhlcQuarantineStore>>(),
            brokerOptions: sp.GetService<Microsoft.Extensions.Options.IOptions<Core.Models.HistoryCorrection.StorageBrokerOptions>>(),
            authorityDetector: sp.GetService<Core.Services.HistoryCorrection.StorageAuthorityDetector>()));
        services.AddSingleton<Core.Services.ParquetMarketDataProvider>();
        services.AddSingleton<Core.Services.IMarketDataProvider>(sp => sp.GetRequiredService<Core.Services.ParquetMarketDataProvider>());
        services.AddSingleton<Core.Services.IMetadataTagWriter>(sp => sp.GetRequiredService<Core.Services.ParquetMarketDataProvider>());
        services.AddSingleton<Core.Interfaces.ITickerImportService, Core.Services.TickerImportService>();
        services.AddSingleton<Core.Services.Search.Indexing.KnowledgeImportService>();

        // User time series (import, registry, guard). The read-only gateway host registers none of them: it does not list user series (the market registry stays as it is).
        services.AddSingleton<Core.Interfaces.IUserSeriesImportParser, Core.Services.UserSeries.UserSeriesImportParser>();
        services.AddSingleton<Core.Interfaces.IUserSeriesMergeEngine, Core.Services.UserSeries.UserSeriesMergeEngine>();
        services.AddSingleton<Core.Interfaces.IUserSeriesRegistry>(_ => Core.Services.UserSeries.UserSeriesRegistry.CreateDefault());
        services.AddSingleton<Core.Interfaces.IUserSeriesRegistryReader>(sp => sp.GetRequiredService<Core.Interfaces.IUserSeriesRegistry>());
        services.AddSingleton<Core.Interfaces.IUserSeriesGuard, Core.Services.UserSeries.UserSeriesGuard>();
        services.Configure<Core.Models.HistoryCorrection.StorageBrokerOptions>(
            configuration.GetSection(Core.Models.HistoryCorrection.StorageBrokerOptions.SectionName));
        services.TryAddSingleton<Services.IHistoryConsentLauncher, Services.HistoryConsentHelperService>();
        services.TryAddSingleton<Core.Services.HistoryCorrection.IHistoryCorrectionConsentGateway>(sp =>
            (Services.HistoryConsentHelperService)sp.GetRequiredService<Services.IHistoryConsentLauncher>());
        services.AddHistoryCorrectionServices();
        services.AddSingleton<Core.Interfaces.IUserSeriesImportService>(sp => new Core.Services.UserSeries.UserSeriesImportService(
            sp.GetRequiredService<Core.Services.IMarketDataProvider>(),
            sp.GetRequiredService<Core.Services.ITimeFrameParquetGenerator>(),
            sp.GetRequiredService<Core.Interfaces.IUserSeriesMergeEngine>(),
            sp.GetRequiredService<Core.Interfaces.IUserSeriesImportParser>(),
            sp.GetRequiredService<Core.Interfaces.IUserSeriesRegistry>(),
            sp.GetRequiredService<Core.Services.DuckDBConnectionManager>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Core.Models.MarketDataSettings>>(),
            sp.GetService<Core.Services.ITimeFrameManager>(),
            sp.GetService<Core.Services.Analysis.IMarketBreadthSeriesProvider>(),
            sp.GetService<Core.Common.IDataStorageState>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<ILogger<Core.Services.UserSeries.UserSeriesImportService>>(),
            sp.GetService<Core.Services.IOhlcQuarantineStore>(),
            sp.GetService<Microsoft.Extensions.Options.IOptions<Core.Models.HistoryCorrection.StorageBrokerOptions>>(),
            sp.GetService<Core.Services.HistoryCorrection.StorageAuthorityDetector>(),
            sp.GetService<Core.Services.HistoryCorrection.IStorageBrokerClient>()));

        // Ticker Notes (SQLite)
        services.TryAddSingleton<Core.Services.Notes.INoteSchemaState, Core.Services.Notes.NoteSchemaState>();
        services.AddSingleton<Core.Services.Notes.NoteDatabaseConnectionManager>(sp => new(
            logger: sp.GetService<ILogger<Core.Services.Notes.NoteDatabaseConnectionManager>>(),
            dataStorageState: sp.GetService<Core.Common.IDataStorageState>(),
            schemaState: sp.GetRequiredService<Core.Services.Notes.INoteSchemaState>()));
        services.AddSingleton<Core.Services.Notes.NoteSchemaInitializer>();
        services.AddSingleton<Core.Services.Notes.INoteReadConnectionFactory>(sp =>
            new Services.StorageAwareNoteReadConnectionFactory(
                sp.GetRequiredService<Core.Services.Notes.NoteDatabaseConnectionManager>(),
                sp.GetRequiredService<Core.Services.Notes.INoteSchemaState>(),
                sp.GetService<Core.Common.IDataStorageState>()));
        services.AddSingleton<Core.Services.Notes.INoteQueryService>(sp =>
            new Core.Services.Notes.NoteQueryService(
                sp.GetRequiredService<Core.Services.Notes.INoteReadConnectionFactory>(),
                sp.GetRequiredService<Core.Services.Notes.INoteSchemaState>(),
                sp.GetService<ILogger<Core.Services.Notes.NoteQueryService>>()));
        services.AddSingleton<Core.Services.Notes.NoteRepository>();
        services.AddSingleton<Core.Services.Notes.AttachmentRepository>();
        services.AddSingleton<Core.Services.UserStrategyMetadataRepository>(_ => Core.Services.UserStrategyMetadataRepository.Instance);
        services.AddSingleton<Core.Services.Notes.TickerMetadataNotesCacheSynchronizer>();
        services.AddSingleton<Core.Services.Notes.ExternalNoteChangeApplier>();
        services.Configure<Core.Models.Settings.NotesExternalSyncSettings>(configuration.GetSection(Core.Models.Settings.NotesExternalSyncSettings.SectionName));
        services.AddSingleton<Services.ExternalNoteChangeMonitor>();
        services.AddSingleton<Core.Services.Notes.NotesCacheFormatMarker>();
        services.AddSingleton<Core.Services.Notes.NotesCacheFormatMigration>();
        services.AddSingleton<Core.Services.Notes.OrphanedAttachmentCleanupService>();
        services.AddSingleton<Core.Services.Notes.OrphanedAttachmentScanResultHolder>();

        // Log Viewer
        services.AddSingleton<ILogService, LogService>();
        services.AddTransient<LogViewerViewModel>();

        // Sankey Flow Diagram
        services.AddSingleton<Services.ISankeyDataSource, Services.SankeyDataSource>();
        services.AddTransient<ViewModels.SankeyViewModel>();

        services.AddTransient<PortfolioSummaryViewModel>();
        services.AddTransient<AllocationPanelViewModel>();
        services.AddSingleton<ISpiralAnalysisDataSource, SpiralAnalysisDataSource>();
        services.AddSingleton<ISeasonalityChartDataSource, SeasonalityChartDataSource>();
        services.AddTransient<SeasonalityChartViewModel>();
        services.AddSingleton<Core.Services.Analysis.DuckDbHeatmapReturnProvider>();
        services.AddSingleton<Core.Services.Analysis.IHeatmapReturnProvider>(sp => sp.GetRequiredService<Core.Services.Analysis.DuckDbHeatmapReturnProvider>());
        services.AddSingleton<Core.Services.Analysis.IRsRatingClosesProvider>(sp => sp.GetRequiredService<Core.Services.Analysis.DuckDbHeatmapReturnProvider>());
        services.AddTransient<ScatterPlotViewModel>();
        services.AddSingleton<HeatmapPanelViewModel>();
        services.AddTransient<ScreenerViewModel>();
        services.AddTransient<IndicatorRegistrationViewModel>();
        services.AddSingleton<Core.Interfaces.IScreenerCatalogProvider, Core.Services.ScreenerCatalogProvider>();
        services.AddSingleton<Core.Interfaces.IScreenerValueExtractor, Core.Services.ScreenerValueExtractor>();
        services.AddSingleton<Core.Services.Analysis.IScatterMetricRegistry, Core.Services.Analysis.ScatterMetricRegistry>();
        services.AddSingleton<Core.Services.Analysis.IScatterMetricEvaluator, Core.Services.Analysis.ScatterMetricEvaluator>();
        services.AddTransient<ViewModels.Dialogs.ScatterMetricRegistrationViewModel>();
        services.AddTransient<ViewModels.Dialogs.UserTimeSeriesImportViewModel>(); // Tools > Import Time Series (the user-series services are registered above)

        // Backtest (P3)
        services.AddSingleton<Core.Services.Backtest.Engine.IBacktestEngine, Core.Services.Backtest.Engine.BacktestEngine>();
        services.AddSingleton<Core.Services.Backtest.Engine.StrictEvidence.IStrictBacktestEngine,
            Core.Services.Backtest.Engine.StrictEvidence.StrictBacktestEngine>();
        // Owner decision G3: the additive diagnostic entry point resolves to the SAME engine instance (never a second registration of BacktestEngine).
        services.AddSingleton<Core.Services.Backtest.Engine.IBacktestDiagnosticEngine>(
            sp => (Core.Services.Backtest.Engine.IBacktestDiagnosticEngine)sp.GetRequiredService<Core.Services.Backtest.Engine.IBacktestEngine>());
        services.AddSingleton<Core.Services.Backtest.Reporting.BacktestReportGenerator>();
        services.AddSingleton<Core.Services.Backtest.Reporting.IBacktestReportGenerator>(
            sp => sp.GetRequiredService<Core.Services.Backtest.Reporting.BacktestReportGenerator>());
        services.AddSingleton<Core.Services.Backtest.Reporting.ICancellableBacktestReportGenerator>(
            sp => sp.GetRequiredService<Core.Services.Backtest.Reporting.BacktestReportGenerator>());
        services.AddSingleton<Core.Services.Backtest.Reporting.IQualifiedBacktestReportGenerator>(
            sp => sp.GetRequiredService<Core.Services.Backtest.Reporting.BacktestReportGenerator>());
        services.AddSingleton<Core.Services.Backtest.Evaluation.ISamplingEvidenceTrustPolicy,
            Core.Services.Backtest.Evaluation.NoSamplingEvidenceTrustPolicy>();
        services.AddSingleton<Core.Services.Backtest.Evaluation.IBacktestEvaluationService,
            Core.Services.Backtest.Evaluation.BacktestEvaluationService>();
        services.AddSingleton<Core.Services.Backtest.Reporting.IBacktestReportSettingsManager, Core.Services.Backtest.Reporting.BacktestReportSettingsManager>();
        services.AddSingleton<Core.Services.Backtest.Reporting.IBacktestReportExporter, Core.Services.Backtest.Reporting.BacktestReportExporter>();
        services.AddSingleton<Core.Services.Backtest.Configuration.IBacktestConfigurationManager, Core.Services.Backtest.Configuration.BacktestConfigurationManager>();
        services.AddSingleton<Core.Services.Backtest.Configuration.IBacktestDefaultSettingsManager, Core.Services.Backtest.Configuration.BacktestDefaultSettingsManager>();
        services.AddSingleton<Core.Services.Backtest.Configuration.IBacktestColumnSettingsManager, Core.Services.Backtest.Configuration.BacktestColumnSettingsManager>();
        services.AddSingleton<Core.Services.IBacktestRunPreparationService, Core.Services.BacktestRunPreparationService>();
        services.AddSingleton<Services.IBacktestSettingsCoordinator, Services.BacktestSettingsCoordinator>();
        services.AddSingleton<Services.IMcpServerSettingsManager, Services.McpServerSettingsManager>();
        services.AddSingleton<Services.IMcpServerProcessService, Services.McpServerProcessService>();
        services.AddSingleton<Core.LiveChartIpc.ILiveChartCommandHandler>(sp =>
            new Services.LiveChartIpc.LiveChartCommandHandler(
                () => Services.LiveChartIpc.LiveChartCommandHandler.EnumerateFromMainWindow(
                    sp.GetRequiredService<MainWindowViewModel>(),
                    sp.GetRequiredService<Services.IDetachedTabManager>()),
                sp.GetRequiredService<Services.IMcpServerSettingsManager>(),
                sp.GetRequiredService<Core.Services.IDispatcherService>(),
                sp.GetService<Core.Models.UI.LayoutStateStore>(),
                sp.GetService<Core.Models.Indicators.IIndicatorFactory>()));
        services.AddSingleton<Services.LiveChartIpc.LiveChartIpcHostService>();
        services.AddTransient<ViewModels.Backtest.BacktestIndicatorSelectionViewModel>();
        services.AddTransient<ViewModels.Backtest.BacktestResultsViewModel>();
        services.AddTransient<ViewModels.Backtest.BacktestWindowViewModel>();

        // Chart Strategies
        services.AddSingleton<Core.Strategies.IChartStrategy, Core.Strategies.KagiChartStrategy>();
        services.AddSingleton<Core.Strategies.IChartStrategy, Core.Strategies.RenkoChartStrategy>();
        services.AddSingleton<Core.Strategies.IChartStrategy, Core.Strategies.PointAndFigureChartStrategy>();
        services.AddSingleton<Core.Strategies.IChartStrategyFactory, Core.Strategies.ChartStrategyFactory>();
        services.AddTransient<Services.Export.SingleChartSceneBuilder>();

        services.AddTransient<Views.Chart.Renderers.IndicatorRenderer>();

        // Facades
        services.AddSingleton<Core.Interfaces.ICoreServicesFacade, Core.Services.CoreServicesFacade>();

        // Registries
        services.AddSingleton<Core.Models.Watchlist.IWatchlistColumnRegistry, Core.Models.Watchlist.WatchlistColumnRegistryWrapper>();
    }

    public static void AddViewModels(this IServiceCollection services)
    {
        services.AddSingleton<MainWindowViewModel>();
        services.AddTransient<ChartViewModel>();
        services.AddSingleton<Func<ChartViewModel>>(sp => () => sp.GetRequiredService<ChartViewModel>());
        services.AddTransient<TickerListViewModel>();
        // Resolved through the shared facade rather than a fresh GetRequiredService<TickerListViewModel>():
        // TickerListViewModel is AddTransient, so an independent resolution here created a second,
        // orphaned instance disconnected from the one MainWindowViewModel/WorkspaceCoordinator and the
        // "TickerList" tab factory operate on (the same class of bug fixed in sa_minimal_fix /
        // FilterRulePersistenceBug for the tab factory below).
        services.AddSingleton<ITickerStateStore>(sp => sp.GetRequiredService<IWorkspaceViewModelFacade>().TickerList);
        services.AddTransient<DataWindowViewModel>();
        services.AddTransient<DrawingToolSidebarViewModel>();
        services.AddSingleton<Core.Interfaces.IAiDrawingWriteService>(s=>Core.Services.Drawing.AiDrawingWriteService.ForApplicationData(
            s.GetRequiredService<IConfiguration>().GetSection(Core.Models.Drawing.AiDrawingWriteSettings.SectionName).Get<Core.Models.Drawing.AiDrawingWriteSettings>()));
        services.AddTransient<Services.Drawing.AiDrawingAdoptionService>();
        services.AddTransient(s=>new DrawingObjectsViewModel(s.GetRequiredService<IDispatcherService>(),s.GetService<IDialogService>(),
            s.GetService<Services.Drawing.IIconDrawingService>(),s.GetService<Services.Drawing.IDrawingLayerService>(),
            s.GetService<Services.IDrawingToolPresetService>(),s.GetService<Services.IDrawingSettingsPanelRegistry>(),
            s.GetRequiredService<Core.Interfaces.IAiDrawingWriteService>(),s.GetRequiredService<Services.Drawing.AiDrawingAdoptionService>(),s.GetService<Core.Common.IDataStorageState>()));

        services.AddSingleton<IWorkspaceViewModelFacade, WorkspaceViewModelFacade>();

        // Resolved through the shared facade rather than the default constructor-injected
        // GetRequiredService<TickerListViewModel>(): MultiSyncProgressViewModel's constructor takes
        // TickerListViewModel directly, and since that type is AddTransient, letting the container
        // auto-resolve it here created a third orphaned instance (same class of bug as the two above).
        // Both call sites (TickerListViewModel.RunSyncSessionAsync, TickerSyncService.SyncSingleTickerAsync)
        // read/write sync settings (IsMetadataSyncEnabled, delay seconds, etc.) through the returned
        // MultiSyncProgressViewModel, so an orphaned TickerListViewModel silently detached those settings
        // from the one the user actually configures and MainWindowViewModel persists.
        services.AddTransient<MultiSyncProgressViewModel>(sp => new MultiSyncProgressViewModel(sp.GetRequiredService<IWorkspaceViewModelFacade>().TickerList));

        services.AddWorkspaceTabs();

        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.ThemeSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.FontsSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.PythonSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.AIPredictionsSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.PredictionModelsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.RlPlaybackViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.RlFreeReplayViewModel>();
        services.AddSingleton<Services.IRlTickerListSource, Services.TickerStateRlListSource>();
        services.AddSingleton<Services.IUniverseSuggestionProvider, Services.UniverseSuggestionProvider>();
        // Deferred resolution breaks the IWorkspaceViewModelFacade -> DataWindowViewModel/Sidebar -> ChartViewModel -> IUniverseSuggestionProvider -> ITickerStateStore cycle.
        services.AddSingleton(sp => new Lazy<Services.IUniverseSuggestionProvider>(
            () => sp.GetRequiredService<Services.IUniverseSuggestionProvider>(),
            System.Threading.LazyThreadSafetyMode.ExecutionAndPublication));
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.AboutSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.NotesSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.TickersSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.BacktestSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.McpServerSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.ChartGeneralSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.SettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.DslWorkbenchViewModel>();
        services.AddSingleton<StockAnalyzer.Avalonia.ViewModels.Dialogs.PlaceholderSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.AddTickerViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.DrawingSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.TrainingWizardViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.PerformanceSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.TrainingResourceSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.PairResearchSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.CandlestickSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.OhlcBarSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.RenkoSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.KagiSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.PnfSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.LineSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.AreaSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.DotSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.HeikinAshiSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.ThreeLineBreakSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.RelativePerformanceSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.ReverseWatchSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.SeasonalitySettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.ScatterAnalysisSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.EditTransactionDialogViewModel>();
        services.AddSingleton<Func<StockAnalyzer.Avalonia.ViewModels.Dialogs.EditTransactionDialogViewModel>>(sp => () => sp.GetRequiredService<StockAnalyzer.Avalonia.ViewModels.Dialogs.EditTransactionDialogViewModel>());
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.FilterSettingsViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.FilterTemplatePickerDialogViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Dialogs.IndicatorSettingsDialogViewModel>();

        // Ticker Notes
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Notes.NoteEditorViewModel>();
        services.AddSingleton<Func<StockAnalyzer.Avalonia.ViewModels.Notes.NoteEditorViewModel>>(sp => () => sp.GetRequiredService<StockAnalyzer.Avalonia.ViewModels.Notes.NoteEditorViewModel>());
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Notes.NoteTimelineViewModel>();
        services.AddTransient<StockAnalyzer.Avalonia.ViewModels.Notes.NoteTrashViewModel>();
    }

    private static void AddWorkspaceTabs(this IServiceCollection services)
    {
        // Register ITabRegistry as a singleton resolved with its dependencies
        services.AddSingleton<ITabRegistry>(sp =>
        {
            var logger = sp.GetRequiredService<ILogger<TabRegistry>>();
            var registry = new TabRegistry(logger);

            var localizer = sp.GetRequiredService<StockAnalyzer.Core.Interfaces.ILocalizationService>();

            // Register default tab types using standard localization keys
            registry.Register(new Core.Models.UI.TabMetadata("Chart", localizer.GetString("Tab_Chart"), AllowMultiple: true),
                s => s.GetRequiredService<ChartViewModel>());

            // Resolved through the shared facade (not a fresh GetRequiredService<TickerListViewModel>()
            // like the other transient-backed tab factories below use for their own view models):
            // watchlists/filters are global state with exactly one live tree, not per-tab data, so every
            // "TickerList" tab must reflect the same instance MainWindowViewModel/WorkspaceCoordinator
            // restore into. Resolving a fresh transient here silently created an orphaned instance that
            // never received ImportFilterSettings, which is why restored filters never appeared in the
            // visible tab after a restart (sa_minimal_fix / FilterRulePersistenceBug).
            registry.Register(new Core.Models.UI.TabMetadata("TickerList", localizer.GetString("Tab_TickerList"), AllowMultiple: true),
                s => s.GetRequiredService<IWorkspaceViewModelFacade>().TickerList);

            registry.Register(new Core.Models.UI.TabMetadata("DataWindow", localizer.GetString("Tab_DataWindow"), AllowMultiple: true),
                s =>
                {
                    var dw = s.GetRequiredService<DataWindowViewModel>();
                    var mwvm = s.GetService<MainWindowViewModel>();
                    if (mwvm?.ChartViewModel != null)
                    {
                        dw.SetChartViewModel(mwvm.ChartViewModel);
                    }
                    return dw;
                });

            registry.Register(new Core.Models.UI.TabMetadata("DrawingTools", localizer.GetString("Tab_DrawingTools"), AllowMultiple: true),
                s =>
                {
                    var sidebar = s.GetRequiredService<DrawingToolSidebarViewModel>();
                    var mwvm = s.GetService<MainWindowViewModel>();
                    if (mwvm?.ChartViewModel != null)
                    {
                        sidebar.SetChartViewModel(mwvm.ChartViewModel);
                    }
                    return sidebar;
                });

            registry.Register(new Core.Models.UI.TabMetadata("PortfolioSummary", localizer.GetString("Tab_Portfolio"), AllowMultiple: true),
                s => s.GetRequiredService<PortfolioSummaryViewModel>());

            registry.Register(new Core.Models.UI.TabMetadata("Allocation", localizer.GetString("Tab_Allocation"), AllowMultiple: true),
                s => s.GetRequiredService<AllocationPanelViewModel>());

            registry.Register(new Core.Models.UI.TabMetadata("SeasonalityChart", localizer.GetString("Tab_SeasonalityChart"), AllowMultiple: true),
                s => s.GetRequiredService<SeasonalityChartViewModel>());

            registry.Register(new Core.Models.UI.TabMetadata("NoteTimeline", localizer.GetString("Tab_Notes"), AllowMultiple: true),
                s => s.GetRequiredService<StockAnalyzer.Avalonia.ViewModels.Notes.NoteTimelineViewModel>());

            registry.Register(new Core.Models.UI.TabMetadata("DrawingObjects", localizer.GetString("Tab_DrawingObjects"), AllowMultiple: true),
                s =>
                {
                    var objects = s.GetRequiredService<DrawingObjectsViewModel>();
                    var mwvm = s.GetService<MainWindowViewModel>();
                    if (mwvm?.ChartViewModel != null)
                    {
                        objects.SetChartViewModel(mwvm.ChartViewModel);
                    }
                    return objects;
                });

            registry.Register(new Core.Models.UI.TabMetadata("ScatterPlot", localizer.GetString("Tab_ScatterAnalysis"), AllowMultiple: true),
                s => s.GetRequiredService<ScatterPlotViewModel>());

            registry.Register(new Core.Models.UI.TabMetadata("ScatterAnalysis", localizer.GetString("Tab_ScatterAnalysis"), AllowMultiple: true),
                s => s.GetRequiredService<ScatterPlotViewModel>());

            // Lock the registry to prevent runtime modifications
            registry.Lock();

            return registry;
        });

        // Register PanelTabFactory (DI will automatically inject ITabRegistry and ILogger<PanelTabFactory>)
        services.AddSingleton<IPanelTabFactory, PanelTabFactory>();
    }

    private sealed class AvaloniaMarketDataSymbolLookupSnapshotProvider : Core.Services.ISymbolLookupSnapshotProvider
    {
        private readonly Core.Services.IMarketDataProvider _marketDataProvider;

        public AvaloniaMarketDataSymbolLookupSnapshotProvider(Core.Services.IMarketDataProvider marketDataProvider)
            => _marketDataProvider = marketDataProvider;

        public async System.Threading.Tasks.Task<Core.Services.SymbolLookupSnapshot> GetSnapshotAsync(
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (Core.Services.SymbolLookupSnapshotScope.Current is { } scoped)
            {
                return scoped;
            }

            cancellationToken.ThrowIfCancellationRequested();
            System.Collections.Generic.IReadOnlyList<string> tickers = await _marketDataProvider.GetAvailableTickersAsync().ConfigureAwait(false);
            return new Core.Services.SymbolLookupSnapshot(tickers);
        }
    }
}

