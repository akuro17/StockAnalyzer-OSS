using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Services.PairTrading;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly.Search;
using StockAnalyzer.Core.ReadOnly.SharedData;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.Core.Services.Search.Query;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Composition root of the read-only gateway. It registers only types that read: no Python service, ticker
/// synchronisation, settings manager that saves, exporter, template service or UI service. Providers that create
/// folders or files in their constructors are built only when <see cref="ReadOnlyDataTree"/> says everything exists.
/// </summary>
public static class ReadOnlyCoreServiceCollectionExtensions
{
    private static readonly IDataStorageState ReadOnlyHostStorageState = new DataStorageState(
        new DataStorageStatus(IsWritable: false, DataStorageReadOnlyReason.DataRootNotWritable, string.Empty, "Read-only host"));

    public static IServiceCollection AddStockAnalyzerReadOnlyCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(configuration);
        services.AddStockAnalyzerSettingsOptions(configuration);
        services.AddSingleton<IStockAnalyzerSettings, StockAnalyzerSettings>();

        double hostMemoryShareRatio = configuration.GetValue<double?>(
            $"{Models.Settings.DynamicResourceBoundsCalculator.HostMemoryShareConfigSectionName}:{Models.Settings.DynamicResourceBoundsCalculator.HostMemoryShareConfigKey}")
            ?? Models.Settings.DynamicResourceBoundsCalculator.DefaultReadOnlyHostMemoryShareRatio;
        services.TryAddSingleton<IPerformanceProfileService>(_ =>
        {
            string configPath = PathDiscovery.ResolveConfigPathWithoutCreating(Models.Settings.PerformanceProfile.ConfigFileName);
            return new ReadOnlyPerformanceProfileService(
                PerformanceProfileService.CreateForReadOnlyHost(configPath),
                hostMemoryShareRatio);
        });

        services.AddSingleton<DuckDBConnectionManager>();
        services.AddSingleton<IOhlcQuarantineStore>(sp => new OhlcQuarantineStore(
            sp.GetRequiredService<DuckDBConnectionManager>(),
            sp.GetRequiredService<IOptions<MarketDataSettings>>(),
            ReadOnlyHostStorageState,
            sp.GetService<ILogger<OhlcQuarantineStore>>()));
        services.AddSingleton<IReadOnlyParquetConnectionPool>(sp => new ReadOnlyDuckDbConnectionPool(
            sp.GetService<ILogger<ReadOnlyDuckDbConnectionPool>>(),
            poolSize: null,
            performanceProfileService: sp.GetService<IPerformanceProfileService>()));
        services.AddSingleton(sp => ReadOnlyDataTree.Probe(sp.GetRequiredService<IOptions<MarketDataSettings>>().Value));

        services.AddSingleton<IReadOnlyMarketDataSource>(sp => sp.GetRequiredService<ReadOnlyDataTree>().AreDataDirectoriesComplete
            ? new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(
                sp.GetRequiredService<DuckDBConnectionManager>(),
                UnavailablePythonService.Instance,
                sp.GetRequiredService<IOptions<MarketDataSettings>>(),
                sp.GetService<ILogger<ParquetMarketDataProvider>>(),
                ReadOnlyHostStorageState,
                quarantineStore: sp.GetService<IOhlcQuarantineStore>()))
            : new EmptyReadOnlyMarketDataSource());

        services.AddSingleton<ISymbolLookupSnapshotProvider>(sp => new ReadOnlyMarketDataSymbolLookupSnapshotProvider(
            sp.GetRequiredService<IReadOnlyMarketDataSource>()));

        services.AddSingleton<IDataService>(sp =>
        {
            IDataService inner = sp.GetRequiredService<ReadOnlyDataTree>().AreDataDirectoriesComplete
                ? new ParquetDataService(
                    sp.GetRequiredService<DuckDBConnectionManager>(),
                    sp.GetRequiredService<IOptions<MarketDataSettings>>(),
                    sp.GetService<ILogger<ParquetDataService>>(),
                    readPool: sp.GetRequiredService<IReadOnlyParquetConnectionPool>())
                : new EmptyDataService();
            var aligner = ComparisonDataAligner.CreateStrict(inner, sp.GetService<ILogger<ComparisonDataAligner>>());
            return new SyntheticSymbolDataService(
                inner,
                aligner,
                sp.GetService<ILogger<SyntheticSymbolDataService>>(),
                sp.GetRequiredService<ISymbolLookupSnapshotProvider>(),
                sp.GetService<IOhlcQuarantineStore>());
        });

        // Host-linked 4-store search memory budget coordinator and read-only knowledge/search services.
        services.TryAddSingleton(sp =>
        {
            long? hostBudget = sp.GetService<IPerformanceProfileService>()?.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value;
            return new SearchMemoryBudgetCoordinator(hostBudget);
        });
        services.TryAddSingleton<IRelationPresetCatalog, EmbeddedRelationPresetCatalog>();
        services.TryAddSingleton<IEntityAliasResolver, EntityAliasResolver>();
        services.TryAddSingleton<IKnowledgeSnapshotProvider>(sp =>
        {
            string dataRoot = PathDiscovery.ResolveDataRootWithoutCreating();
            string searchDir = Path.Combine(dataRoot, PathDiscovery.SearchFolderName);
            return new ParquetKnowledgeSnapshotProvider(searchDir, sp.GetRequiredService<SearchMemoryBudgetCoordinator>());
        });
        services.TryAddSingleton<IStructuredTagQueryService, StructuredTagQueryService>();
        services.TryAddSingleton<IRelationGraphQueryService, RelationGraphQueryService>();
        services.TryAddSingleton<IExternalSearchDatasetProvider, KnowledgeExternalDatasetProvider>();

        // Pure read-only metadata search snapshot provider (Layer-2 read-only disk index + Layer-1 fallback).
        // Never register IMetadataSearchSnapshotInvalidator or concrete providers here, and never write under Data/.
        services.AddSingleton<IMetadataSearchSnapshotProvider>(sp =>
        {
            if (!sp.GetRequiredService<ReadOnlyDataTree>().AreDataDirectoriesComplete)
            {
                return new EmptyMetadataSearchSnapshotProvider();
            }

            IReadOnlyParquetConnectionPool pool = sp.GetRequiredService<IReadOnlyParquetConnectionPool>();
            IOptions<MarketDataSettings> marketSettings = sp.GetRequiredService<IOptions<MarketDataSettings>>();
            IPerformanceProfileService? perfProfile = sp.GetService<IPerformanceProfileService>();
            SearchMemoryBudgetCoordinator budget = sp.GetRequiredService<SearchMemoryBudgetCoordinator>();

            var layer1 = new DuckDbMetadataSearchSnapshotProvider(
                pool,
                marketSettings,
                perfProfile,
                sp.GetService<ILogger<DuckDbMetadataSearchSnapshotProvider>>(),
                budget);

            return new ParquetDiskIndexMetadataSnapshotProvider(
                layer1,
                pool,
                layer1.MetadataDirectory,
                perfProfile,
                allowWrite: false,
                dataStorageState: ReadOnlyHostStorageState,
                logger: sp.GetService<ILogger<ParquetDiskIndexMetadataSnapshotProvider>>(),
                testEvictionThresholdBytes: null,
                ownsInnerProvider: true,
                budgetCoordinator: budget);
        });

        services.TryAddSingleton<IDatasetGenerationVerifier>(UnverifiedDatasetGenerationVerifier.Instance);

        services.AddSingleton<IReadOnlyFundamentalsSource>(sp => new ParquetFundamentalsSource(
            sp.GetRequiredService<IOptions<MarketDataSettings>>(),
            sp.GetRequiredService<IReadOnlyParquetConnectionPool>(),
            sp.GetRequiredService<DuckDBConnectionManager>(),
            sp.GetService<ILogger<ParquetFundamentalsSource>>(),
            generationVerifier: sp.GetService<IDatasetGenerationVerifier>()));

        services.AddSingleton<ISplitDividendSource>(sp => sp.GetRequiredService<ReadOnlyDataTree>().AreDataDirectoriesComplete
            ? new ParquetSplitDividendSource(
                sp.GetRequiredService<IOptions<MarketDataSettings>>(),
                sp.GetRequiredService<IReadOnlyParquetConnectionPool>(),
                sp.GetRequiredService<DuckDBConnectionManager>(),
                sp.GetService<ILogger<ParquetSplitDividendSource>>(),
                generationVerifier: sp.GetService<IDatasetGenerationVerifier>())
            : EmptySplitDividendSource.Instance);

        services.AddSingleton<IIndicatorFactory, IndicatorFactory>();
        services.AddSingleton<ISourceIndicatorService>(sp => new SourceIndicatorService(
            PathDiscovery.ResolveSourceIndicatorsPathWithoutCreating(SourceIndicatorService.FileName),
            sp.GetService<ILogger<SourceIndicatorService>>()));
        services.AddSingleton<IDynamicPeriodDriverService>(sp => new DynamicPeriodDriverService(
            PathDiscovery.ResolveDynamicPeriodDriversPathWithoutCreating(DynamicPeriodDriverService.FileName),
            sp.GetService<ILogger<DynamicPeriodDriverService>>()));
        services.TryAddSingleton<IResourceBudgetCoordinator, ResourceBudgetCoordinator>();
        services.AddSingleton<IAnalysisPipelineService>(sp => new AnalysisPipelineService(
            pythonService: null,
            indicatorFactory: sp.GetRequiredService<IIndicatorFactory>(),
            sourceIndicatorService: sp.GetRequiredService<ISourceIndicatorService>(),
            logger: sp.GetService<ILogger<AnalysisPipelineService>>(),
            dynamicPeriodDriverService: sp.GetRequiredService<IDynamicPeriodDriverService>(),
            marketBreadthProvider: sp.GetService<IMarketBreadthSeriesProvider>(),
            performanceProfileService: sp.GetService<IPerformanceProfileService>(),
            resourceBudgetCoordinator: sp.GetService<IResourceBudgetCoordinator>(),
            crossTickerAlignment: sp.GetService<IOptions<Models.Settings.CrossTickerAlignmentSettings>>()));

        services.AddSingleton<IRsRatingClosesProvider>(sp => sp.GetRequiredService<ReadOnlyDataTree>().AreDataDirectoriesComplete
            ? new DuckDbHeatmapReturnProvider(
                sp.GetRequiredService<DuckDBConnectionManager>(),
                sp.GetRequiredService<IOptions<MarketDataSettings>>(),
                sp.GetService<ILogger<DuckDbHeatmapReturnProvider>>())
            : new EmptyRsRatingClosesProvider());

        // The Screener reads metadata through the read-only provider: the real provider's GetMetadataAsync can write.
        services.AddSingleton<IScreenerService>(sp => new ScreenerService(
            sp.GetRequiredService<IDataService>(),
            sp.GetRequiredService<IStockAnalyzerSettings>(),
            new IMarketDataProvider[] { new ReadOnlyMetadataMarketDataProvider(sp.GetRequiredService<IReadOnlyMarketDataSource>()) },
            sp.GetService<ILogger<ScreenerService>>(),
            sp.GetService<IRsRatingClosesProvider>(),
            sp.GetService<IMarketBreadthSeriesProvider>(),
            sp.GetService<IPerformanceProfileService>(),
            sp.GetService<IResourceBudgetCoordinator>(),
            sp.GetService<IReadOnlyFundamentalsSource>(),
            sp.GetService<ISplitDividendSource>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<IOptions<Models.Settings.CrossTickerAlignmentSettings>>(),
            sp.GetService<IOhlcQuarantineStore>()));

        services.AddSingleton<IScreenerTemplateEvaluator>(sp => new ScreenerTemplateEvaluator(
            sp.GetRequiredService<IScreenerService>(),
            sp.GetService<IRsRatingClosesProvider>(),
            sp.GetService<IMarketBreadthSeriesProvider>()));

        // Templates are read from their folder as it is (never created); the folder is the application's own template folder.
        services.AddSingleton<IReadOnlyTemplateSource>(_ => new FileReadOnlyTemplateSource(
            PathDiscovery.ResolveTemplatesDirectoryWithoutCreating(TemplateType.Screener),
            PathDiscovery.ResolveTemplatesDirectoryWithoutCreating(TemplateType.BacktestCondition),
            PathDiscovery.ResolveTemplatesDirectoryWithoutCreating(TemplateType.SearchQuery)));

        // SharedData read-only sources promoted to Core DI (single resolution path for CLI, entity dictionary, and MCP).
        services.TryAddSingleton(_ => new SharedDataOptions
        {
            SharedDataRoot = configuration[SharedDataOptions.ConfigSectionKey]
        });
        services.TryAddSingleton<SharedDataPathResolver>();
        services.TryAddSingleton<CompanyMasterSource>();
        services.TryAddSingleton<EdinetManifestSource>();

        // Workspace settings (watchlists, portfolios, custom categories, filters) are read without creating.
        services.AddSingleton<IReadOnlyWorkspaceSource>(_ => new FileReadOnlyWorkspaceSource(
            PathDiscovery.ResolveConfigPathWithoutCreating(LayoutConstants.DefaultWorkspaceFileName)));

        // Chart appearance settings (user_chart_settings, user_theme, user_indicator_defaults) are read without creating.
        services.TryAddSingleton<IReadOnlyChartAppearanceSource>(sp => new FileReadOnlyChartAppearanceSource(
            sp.GetService<ILogger<FileReadOnlyChartAppearanceSource>>()));

        // The saved portfolio is read as the application reads it, without recovering an unfinished save or creating the folder.
        services.TryAddSingleton(_ => PortfoliosLocation.Default());
        services.AddSingleton<IReadOnlyPortfolioSource>(sp => new FileReadOnlyPortfolioSource(
            sp.GetRequiredService<PortfoliosLocation>().PortfolioDirectory,
            sp.GetRequiredService<DuckDBConnectionManager>()));
        // The registered source indicators and dynamic period drivers are read as the application parses them, without quarantining or writing.
        services.AddSingleton<IReadOnlyRegisteredIndicatorSource>(_ => new FileReadOnlyRegisteredIndicatorSource(
            PathDiscovery.ResolveSourceIndicatorsPathWithoutCreating(SourceIndicatorService.FileName),
            PathDiscovery.ResolveDynamicPeriodDriversPathWithoutCreating(DynamicPeriodDriverService.FileName)));
        // The saved chart drawings are read as the repository reads them, without creating the folder, a backup or a .corrupted copy.
        services.AddSingleton<IReadOnlyDrawingDocumentSource>(sp => FileReadOnlyDrawingDocumentSource.ForApplicationData(
            snapshotProvider: sp.GetRequiredService<ISymbolLookupSnapshotProvider>()));

        // The Ticker Notes database is opened read-only and never created. Its location is one registration, shared with the opt-in writer.
        services.TryAddSingleton(_ => Services.Notes.NotesDatabaseLocation.Default());
        services.AddSingleton<IReadOnlyNoteSource>(sp => new SqliteReadOnlyNoteSource(
            sp.GetRequiredService<Services.Notes.NotesDatabaseLocation>().DatabasePath));
        services.AddSingleton<INoteStatusSource>(sp => new SqliteNoteStatusSource(
            sp.GetRequiredService<Services.Notes.NotesDatabaseLocation>().DatabasePath));
        services.AddSingleton<INoteJournalSource>(sp => new SqliteNoteJournalSource(
            sp.GetRequiredService<Services.Notes.NotesDatabaseLocation>().DatabasePath));
        services.AddSingleton<INoteTrashSource>(sp => new SqliteNoteTrashSource(
            sp.GetRequiredService<Services.Notes.NotesDatabaseLocation>().DatabasePath));
        services.TryAddSingleton<Services.Notes.INoteSchemaState, Services.Notes.NoteSchemaState>();
        services.TryAddSingleton<Services.Notes.INoteReadConnectionFactory>(sp => new ReadOnlyNoteConnectionFactory(
            sp.GetRequiredService<Services.Notes.NotesDatabaseLocation>().DatabasePath));
        services.TryAddSingleton<Services.Notes.INoteQueryService>(sp => new Services.Notes.NoteQueryService(
            sp.GetRequiredService<Services.Notes.INoteReadConnectionFactory>(),
            sp.GetRequiredService<Services.Notes.INoteSchemaState>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Services.Notes.NoteQueryService>>()));
        // The backtest path of the Backtest window: preparation (reads stored bars), engine, report generator, evaluation. All pure in-memory
        // code (the engine and the report use memory streams only); exporters, run history and the configuration managers are not registered.
        services.AddSingleton<ITimeFrameManager>(sp => TimeFrameManager.CreateConfigured(
            sp.GetRequiredService<IDataService>(),
            sp.GetRequiredService<IOptions<MarketDataSettings>>().Value.TimeFrameCacheMaxEntries,
            sp.GetService<ILogger<TimeFrameManager>>(),
            sp.GetRequiredService<ISymbolLookupSnapshotProvider>(),
            sp.GetService<IDatasetGenerationVerifier>()));
        services.AddSingleton<IBacktestEngine, BacktestEngine>();
        services.AddSingleton<BacktestReportGenerator>();
        services.AddSingleton<IQualifiedBacktestReportGenerator>(sp => sp.GetRequiredService<BacktestReportGenerator>());
        services.AddSingleton<ISamplingEvidenceTrustPolicy, NoSamplingEvidenceTrustPolicy>();
        services.AddSingleton<IBacktestEvaluationService, BacktestEvaluationService>();
        services.AddSingleton<IBacktestRunPreparationService>(sp => new BacktestRunPreparationService(
            new AggregatingDataService(
                sp.GetRequiredService<IDataService>(),
                sp.GetRequiredService<ITimeFrameManager>()),
            sp.GetService<IOptions<MarketDataSettings>>(),
            sp.GetService<IOptions<Models.Settings.CrossTickerAlignmentSettings>>(),
            sp.GetService<IOhlcQuarantineStore>()));
        services.AddSingleton<IChartSeriesCalculationService, ChartSeriesCalculationService>();
        services.AddSingleton<Services.Backtest.Rebalance.IRebalanceBacktestService>(sp =>
            new Services.Backtest.Rebalance.RebalanceBacktestService(
                sp.GetRequiredService<IDataService>(),
                sp.GetRequiredService<IScreenerService>(),
                sp.GetService<IReadOnlyMarketDataSource>(),
                sp.GetService<IReadOnlyFundamentalsSource>(),
                sp.GetService<ISplitDividendSource>(),
                sp.GetService<TimeProvider>(),
                sp.GetService<IOhlcQuarantineStore>()));

        services.AddSingleton<IPairRawBarSource>(sp => sp.GetRequiredService<ReadOnlyDataTree>().AreDataDirectoriesComplete
            ? new ParquetDataService(
                sp.GetRequiredService<DuckDBConnectionManager>(),
                sp.GetRequiredService<IOptions<MarketDataSettings>>(),
                sp.GetService<ILogger<ParquetDataService>>(),
                readPool: sp.GetRequiredService<IReadOnlyParquetConnectionPool>())
            : EmptyPairRawBarSource.Instance);
        services.AddSingleton<IPairTradingService>(sp => new PairTradingService(
            sp.GetRequiredService<IPairRawBarSource>(),
            sp.GetService<IReadOnlyMarketDataSource>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<IOhlcQuarantineStore>()));

        services.AddSingleton<IReadOnlyStockAnalyzerGateway>(sp => new ReadOnlyStockAnalyzerGateway(
            sp.GetRequiredService<IReadOnlyMarketDataSource>(),
            sp.GetRequiredService<IDataService>(),
            sp.GetRequiredService<IAnalysisPipelineService>(),
            sp.GetRequiredService<IScreenerService>(),
            sp.GetRequiredService<IReadOnlyTemplateSource>(),
            sp.GetRequiredService<IScreenerTemplateEvaluator>(),
            sp.GetRequiredService<IBacktestRunPreparationService>(),
            sp.GetRequiredService<IBacktestEvaluationService>(),
            sp.GetService<IChartSeriesCalculationService>(),
            sp.GetService<IRsRatingClosesProvider>(),
            sp.GetService<IMarketBreadthSeriesProvider>(),
            sp.GetService<IPerformanceProfileService>(),
            sp.GetService<IReadOnlyFundamentalsSource>(),
            sp.GetService<ISplitDividendSource>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<IOptions<Models.Settings.CrossTickerAlignmentSettings>>(),
            sp.GetService<IPairTradingService>(),
            sp.GetRequiredService<IMetadataSearchSnapshotProvider>(),
            sp.GetService<IOhlcQuarantineStore>()));
        services.AddSingleton<ITickerGroupResolver>(sp => new TickerGroupResolver(
            new Lazy<IReadOnlyStockAnalyzerGateway>(() => sp.GetRequiredService<IReadOnlyStockAnalyzerGateway>(), LazyThreadSafetyMode.ExecutionAndPublication),
            sp.GetRequiredService<IReadOnlyWorkspaceSource>()));
        services.AddSingleton<IMarketBreadthSeriesProvider, MarketBreadthSeriesProvider>();
        return services;
    }

    private sealed class ReadOnlyMarketDataSymbolLookupSnapshotProvider : ISymbolLookupSnapshotProvider
    {
        private readonly IReadOnlyMarketDataSource _marketData;

        public ReadOnlyMarketDataSymbolLookupSnapshotProvider(IReadOnlyMarketDataSource marketData)
            => _marketData = marketData;

        public async Task<SymbolLookupSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            if (SymbolLookupSnapshotScope.Current is { } scoped)
            {
                return scoped;
            }

            IReadOnlyList<string> tickers = await _marketData.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false);
            return new SymbolLookupSnapshot(tickers);
        }
    }
}
