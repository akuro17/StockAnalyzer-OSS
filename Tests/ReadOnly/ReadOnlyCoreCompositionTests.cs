using System.IO;
using System.Diagnostics;
using System.Text.Json;
using DuckDB.NET.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.ReadOnly;

/// <summary>
/// The read-only composition root, resolved through a real container. Lives here (not in Core.Tests) because this project
/// has the container implementation and is the target of the standard unit-test command.
/// </summary>
public sealed class ReadOnlyCoreCompositionTests : IDisposable
{
    private static readonly string[] ForbiddenServiceTypeNames =
    {
        "IPythonService", "IMarketDataProvider", "ITemplateService", "IChartSettingsManager", "IBacktestConfigurationManager",
        "IWatchlistManager", "ITrainingOrchestrator", "ITickerSyncService",
    };

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(20, "msft", "7203.T");

    public void Dispose() => _fixture.Dispose();

    private static IConfiguration ConfigurationOf(MarketDataSettings settings) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = settings.TickerListPath,
        })
        .Build();

    private ServiceProvider BuildProvider()
        => new ServiceCollection().AddStockAnalyzerReadOnlyCore(ConfigurationOf(_fixture.Settings)).BuildServiceProvider();

    /// <summary>Rewrites the symbol's daily file as 20 bars from January of the year before the local date, each paying a dividend.</summary>
    private void SeedPreviousYearDividends(string symbol)
    {
        var first = new DateTime(DateTime.Now.Year - 1, 1, 2);
        var bars = Enumerable.Range(0, 20).Select(i => (first.AddDays(i), 100m + i)).ToList();
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.DailyDirectory, symbol, bars);

        string file = Path.Combine(_fixture.DailyDirectory, symbol + ".parquet");
        string withDividends = file + ".dividends";
        using (var connection = new DuckDBConnection("DataSource=:memory:"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"COPY (SELECT *, CAST(0.5 AS DOUBLE) AS dividends FROM read_parquet('{file.Replace('\\', '/')}')) " +
                $"TO '{withDividends.Replace('\\', '/')}' (FORMAT PARQUET)";
            command.ExecuteNonQuery();
        }

        File.Move(withDividends, file, overwrite: true);
    }

    private static HashSet<int> PythonProcessIds()
        => Process.GetProcesses().Where(p => p.ProcessName.StartsWith("python", StringComparison.OrdinalIgnoreCase)).Select(p => p.Id).ToHashSet();

    private static IReadOnlyList<string> SnapshotOfParentOf(string filePath) => ReadOnlyDataTreeFixture.SnapshotOf(Path.GetDirectoryName(filePath)!);

    [Fact]
    public async Task ASessionThroughTheContainerChangesNoFileAndStartsNoPython()
    {
        string sourceFile = PathDiscovery.ResolveSourceIndicatorsPathWithoutCreating(SourceIndicatorService.FileName);
        string driverFile = PathDiscovery.ResolveDynamicPeriodDriversPathWithoutCreating(DynamicPeriodDriverService.FileName);
        // The filed dividend condition below needs a stored paid year: without one the value is Missing, wired or not.
        SeedPreviousYearDividends("MSFT");
        var fixtureBefore = _fixture.Snapshot();
        var sourceBefore = SnapshotOfParentOf(sourceFile);
        var driverBefore = SnapshotOfParentOf(driverFile);
        var pythonBefore = PythonProcessIds();

        using (var provider = BuildProvider())
        {
            var gateway = provider.GetRequiredService<IReadOnlyStockAnalyzerGateway>();
            var tickers = await gateway.GetAvailableTickersAsync();
            var candles = await gateway.GetCandlesAsync("MSFT", TimeFrame.D1, 20);
            await gateway.GetStoredTickerMetadataAsync("MSFT");
            await gateway.GetTimeSeriesLastUpdatedAsync("7203.T");
            var results = await gateway.CalculateIndicatorsAsync(
                candles.Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToList(),
                new[] { new CoreIndicatorSettings { Id = "sma", IsEnabled = true, TypeEnum = IndicatorType.SMA, ParameterObject = new CoreSmaParameter { Period = 5 } } });

            Assert.Equal(new[] { "MSFT", "7203-T" }, tickers);
            Assert.Equal(20, candles.Count);
            Assert.True(results["sma"].IsSuccessful);

            var fundamentalsSource = provider.GetRequiredService<IReadOnlyFundamentalsSource>();
            var splitSource = provider.GetRequiredService<ISplitDividendSource>();
            Assert.Same(fundamentalsSource, provider.GetRequiredService<IReadOnlyFundamentalsSource>());
            Assert.Same(splitSource, provider.GetRequiredService<ISplitDividendSource>());
            Assert.Equal(FundamentalsReadStatus.FileMissing, (await fundamentalsSource.LoadFactsAsync("MSFT")).Status);
            Assert.True((await splitSource.LoadHistoryAsync("MSFT")).Exists);

            // ScreenerService and gateway both have the filed providers wired so filed conditions do not silently yield null.
            var screener = provider.GetRequiredService<IScreenerService>();
            var filedSide = new StockAnalyzer.Core.Models.Screener.ScreenerIndicatorSideConfig
            {
                CategoryType = StockAnalyzer.Core.Models.Screener.ScreenerItemCategoryType.Column,
                OutputName = "Filed Consecutive Dividend Years"
            };
            var filedEntry = new StockAnalyzer.Core.Models.Screener.ScreenerIndicatorEntry
            {
                LeftHand = filedSide,
                Operator = StockAnalyzer.Core.Models.Screener.ComparisonOperator.GreaterThanOrEqual,
                TargetMode = StockAnalyzer.Core.Models.Screener.RightHandTargetMode.NumericValue,
                RightNumericValue = 0m,
                IsEnabled = true
            };
            var cond = new StockAnalyzer.Core.Models.Screener.ScreenerConditionTreeCondition(
                new StockAnalyzer.Core.Models.Screener.ScreenerConditionGroup(
                    StockAnalyzer.Core.Models.Screener.LogicalOperator.And,
                    [new StockAnalyzer.Core.Models.Screener.ScreenerConditionLeaf(filedEntry)]));
            Assert.Equal(new[] { "MSFT" }, await screener.ScreenAsync(new List<string> { "MSFT" }, cond, TimeFrame.D1, new Progress<int>(), CancellationToken.None));
            Assert.Equal(new[] { "MSFT" }, await gateway.RunScreenerAsync(new[] { "MSFT" }, cond, TimeFrame.D1, CancellationToken.None));
        }

        Assert.Equal(fixtureBefore, _fixture.Snapshot());
        Assert.Equal(sourceBefore, SnapshotOfParentOf(sourceFile));
        Assert.Equal(driverBefore, SnapshotOfParentOf(driverFile));
        Assert.Empty(PythonProcessIds().Except(pythonBefore));
    }

    [Fact]
    public async Task AnIncompleteDataTreeGivesEmptyResultsAndCreatesNothing()
    {
        Directory.Delete(_fixture.Settings.WeeklyDataPath!, recursive: true);
        File.Delete(_fixture.TickerListPath);
        var before = _fixture.Snapshot();

        using (var provider = BuildProvider())
        {
            Assert.False(provider.GetRequiredService<ReadOnlyDataTree>().IsComplete);
            var gateway = provider.GetRequiredService<IReadOnlyStockAnalyzerGateway>();

            Assert.Empty(await gateway.GetAvailableTickersAsync());
            Assert.Empty(await gateway.GetCandlesAsync("MSFT", TimeFrame.D1, 5));
            Assert.Null(await gateway.GetStoredTickerMetadataAsync("MSFT"));
            Assert.Null(await gateway.GetTimeSeriesLastUpdatedAsync("MSFT"));
        }

        Assert.Equal(before, _fixture.Snapshot());
        Assert.False(Directory.Exists(_fixture.Settings.WeeklyDataPath));
        Assert.False(File.Exists(_fixture.TickerListPath));
    }

    [Fact]
    public void TheRegistrationsContainNoServiceThatWritesOrStartsAProcess()
    {
        var services = new ServiceCollection().AddStockAnalyzerReadOnlyCore(ConfigurationOf(_fixture.Settings));

        string[] registered = services.Select(d => d.ServiceType.Name).ToArray();

        Assert.Empty(registered.Intersect(ForbiddenServiceTypeNames));
        Assert.DoesNotContain(registered, name => name.EndsWith("Exporter", StringComparison.Ordinal));
        Assert.DoesNotContain(registered, name => name.EndsWith("SettingsManager", StringComparison.Ordinal));
        Assert.Contains(nameof(IPerformanceProfileService), registered);
    }

    [Fact]
    public void TheSettingsAreBuiltFromCoreTypesOnly()
    {
        using var provider = BuildProvider();

        Assert.NotNull(provider.GetRequiredService<IStockAnalyzerSettings>());
        var profile = provider.GetRequiredService<IPerformanceProfileService>();
        Assert.IsType<ReadOnlyPerformanceProfileService>(profile);
    }

    [Fact]
    public void TheGuiAndTheReadOnlyRootsBindTheSameValuesFromTheShippedConfiguration()
    {
        string appsettings = Path.Combine(TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia", "appsettings.json");
        IConfiguration configuration = new ConfigurationBuilder().AddJsonFile(appsettings, optional: false).Build();

        var gui = new ServiceCollection();
        StockAnalyzer.Avalonia.ServiceCollectionExtensions.AddCommonServices(gui, configuration);
        using var guiProvider = gui.BuildServiceProvider();
        using var readOnlyProvider = new ServiceCollection().AddStockAnalyzerReadOnlyCore(configuration).BuildServiceProvider();

        Type[] optionTypes =
        {
            typeof(PythonSettings), typeof(ChartDefaultSettings), typeof(PredictionSettings), typeof(MarketDataSettings), typeof(ScreenerSettings),
            typeof(ScatterMetricSettings), typeof(SmartScreenerSettings), typeof(InfrastructureSettings), typeof(MarketStructureSettings),
            typeof(PatternRecognitionSettings), typeof(ResilienceSettings), typeof(LocalizationSettings), typeof(BacktestSettings),
            typeof(PythonIpcSettings), typeof(DrawingInteractionSettings),
        };
        foreach (Type optionType in optionTypes)
        {
            Type optionsInterface = typeof(IOptions<>).MakeGenericType(optionType);
            object guiValue = guiProvider.GetRequiredService(optionsInterface);
            object readOnlyValue = readOnlyProvider.GetRequiredService(optionsInterface);
            string guiJson = JsonSerializer.Serialize(optionsInterface.GetProperty("Value")!.GetValue(guiValue), optionType);
            string readOnlyJson = JsonSerializer.Serialize(optionsInterface.GetProperty("Value")!.GetValue(readOnlyValue), optionType);

            Assert.True(guiJson == readOnlyJson, $"{optionType.Name} binds differently in the two roots.");
        }
    }

    [Fact]
    public async Task Mem01AndMem02_ReadOnlyCoreHostBypassesUnverifiedCachesWithoutAlteringBudgetsOrMetadataReader()
    {
        SeedPreviousYearDividends("MSFT");

        using var provider = BuildProvider();
        var verifier = provider.GetRequiredService<IDatasetGenerationVerifier>();
        Assert.Same(UnverifiedDatasetGenerationVerifier.Instance, verifier);

        // Preserve ReadOnlyPerformanceProfileService & DynamicResourceBoundsCalculator budget contract.
        var profile = Assert.IsType<ReadOnlyPerformanceProfileService>(provider.GetRequiredService<IPerformanceProfileService>());
        Assert.Equal(DynamicResourceBoundsCalculator.DefaultReadOnlyHostMemoryShareRatio, profile.HostMemoryShareRatio);
        Assert.True(profile.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value >= DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes);

        // Metadata reader remains uncached (ReadOnlyMetadataMarketDataProvider).
        var metadataProvider = new ReadOnlyMetadataMarketDataProvider(provider.GetRequiredService<IReadOnlyMarketDataSource>());
        var meta1 = await metadataProvider.GetMetadataAsync("MSFT");
        var meta2 = await metadataProvider.GetMetadataAsync("MSFT");
        Assert.Equal(meta1, meta2);

        // TimeFrameManager resolves cleanly with zero cache retention when generation is unverified.
        var tfm = Assert.IsType<TimeFrameManager>(provider.GetRequiredService<ITimeFrameManager>());
        tfm.SeedEntryForTest("MSFT", TimeFrame.D1, Array.Empty<CandleData>(), requestedCount: 0, complete: true,
            datasetIdentity: "MSFT:D1", generationId: "stale-gen");
        Assert.Equal(1, tfm.CacheEntryCount);
        var loaded = await tfm.GetCandlesAsync("MSFT", TimeFrame.D1, 20);
        Assert.Equal(20, loaded.Count); // Pre-seeded stale empty entry bypassed!
        var loadedWeekly = await tfm.GetCandlesAsync("7203-T", TimeFrame.W1, 4);
        Assert.NotEmpty(loadedWeekly);
        Assert.Equal(1, tfm.CacheEntryCount); // Neither MSFT nor 7203-T inserted without verified generation

        // ParquetSplitDividendSource & ParquetFundamentalsSource bypass pre-seeded stale file-timestamp entries when unverified.
        var splitSource = Assert.IsType<ParquetSplitDividendSource>(provider.GetRequiredService<ISplitDividendSource>());
        string msftParquet = Path.Combine(_fixture.DailyDirectory, "MSFT.parquet");
        var fi = new FileInfo(msftParquet);
        splitSource.SeedEntryForTest(msftParquet, fi.Length, fi.LastWriteTimeUtc.Ticks, Array.Empty<StockAnalyzer.Core.Models.Fundamentals.SplitDividendRow>(), generationId: null);
        int preSplitCacheCount = splitSource.CacheCount;
        var history = await splitSource.LoadHistoryAsync("MSFT");
        Assert.True(history.Exists && history.IsReadable);
        Assert.NotEmpty(history.Rows); // Authoritative Parquet read returned actual rows rather than stale empty seed!
        Assert.Equal(preSplitCacheCount, splitSource.CacheCount);

        // Unreadable authoritative file surfaces failure without stale fallback.
        await File.WriteAllBytesAsync(msftParquet, new byte[] { 0x00, 0x01, 0x02 });
        var corrupted = await splitSource.LoadHistoryAsync("MSFT");
        Assert.False(corrupted.IsReadable);
    }
}
