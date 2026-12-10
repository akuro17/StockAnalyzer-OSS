using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Two-symbol indicators over symbols with different calendars, through the real MCP and read-only compositions: the comparison symbol's whole window is read,
/// the configured gap limit (<c>CrossTickerAlignment:MaxGapBars</c>) reaches every consumer, and one comparison symbol that cannot be read leaves the others.
/// PRIM trades on weekdays, EVERY on every calendar day of the same span, HOLE on PRIM's days except two in a row near the end (four bars follow them).
/// </summary>
public sealed class CrossTickerCommonDateToolTests : IDisposable
{
    private const int PrimaryBars = 120;
    private const int FirstMissing = PrimaryBars - 6;
    private const int RareBars = 12;
    private const string GapLimitKey = "CrossTickerAlignment:MaxGapBars";

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(1, "PRIM", "EVERY", "HOLE", "RARE");
    private readonly List<IDisposable> _disposables = new();

    public CrossTickerCommonDateToolTests()
    {
        var weekdays = new List<DateTime>(PrimaryBars);
        for (var date = new DateTime(2024, 1, 1); weekdays.Count < PrimaryBars; date = date.AddDays(1))
        {
            if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                weekdays.Add(date);
            }
        }

        Seed("PRIM", weekdays.Select((date, i) => (date, 100m + i + i % 3)));
        int calendarDays = (weekdays[^1] - weekdays[0]).Days + 1;
        Seed("EVERY", Enumerable.Range(0, calendarDays).Select(i => (weekdays[0].AddDays(i), 50m + i * 0.5m + i % 5)));
        Seed("HOLE", weekdays.Select((date, i) => (date, 300m - i * 0.7m + i % 4)).Where((_, i) => i != FirstMissing && i != FirstMissing + 1));
        Seed("RARE", Enumerable.Range(0, RareBars).Select(i => (weekdays[0].AddDays(14 * i), 80m + i)));
    }

    private void Seed(string symbol, IEnumerable<(DateTime Date, decimal Close)> bars)
    {
        File.Delete(Path.Combine(_fixture.DailyDirectory, $"{symbol}.parquet"));
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.DailyDirectory, symbol, bars.ToList());
    }

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables)
        {
            disposable.Dispose();
        }

        _fixture.Dispose();
    }

    private IConfiguration Configuration(int? maxGapBars = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };
        if (maxGapBars is { } limit)
        {
            values[GapLimitKey] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private async Task<McpMessageDispatcher> StartAsync(int? maxGapBars = null, Func<IReadOnlyStockAnalyzerGateway, IReadOnlyStockAnalyzerGateway>? gatewayWrapper = null)
    {
        McpServerRuntime runtime = McpServerComposition.Create(Configuration(maxGapBars), new LogSink(new StringWriter()), gatewayWrapper: gatewayWrapper);
        _disposables.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string tool, string argumentsJson)
    {
        JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, tool, argumentsJson))!;
        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
        return response;
    }

    private static JsonElement[] MainValues(JsonElement result)
        => result.GetProperty("series").EnumerateObject().First().Value.EnumerateArray().ToArray();

    // ---- the comparison symbol's whole window is read -------------------------------------------------------------------------------

    [Theory]
    [InlineData("D1")]
    [InlineData("W1")]
    [InlineData("MN1")]
    public async Task AComparisonSymbolThatTradesOnMoreDaysCoversTheWholeWindow(string timeFrame)
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_calculate_indicators",
            $$$"""{"symbol":"PRIM","timeFrame":"{{{timeFrame}}}","indicators":[{"id":"p","type":"PairSpread","parameters":{"ComparisonSymbol":"EVERY"}}],"lookbackBars":100,"outputTailCount":100}""");

        JsonElement[] values = MainValues(McpTestSupport.Structured(response).GetProperty("results").GetProperty("p"));
        Assert.NotEmpty(values);
        Assert.All(values, v => Assert.Equal(JsonValueKind.Number, v.ValueKind));
    }

    // RARE trades once every two weeks, so as many weekly bars of EVERY as of RARE reach back only half as far.
    [Fact]
    public async Task TheBatchToolReadsAsMuchOfAComparisonSymbolAsTheSingleTool_WhateverTheBarLimitOfARequest()
    {
        string limit = RareBars.ToString(System.Globalization.CultureInfo.InvariantCulture);
        IConfiguration configuration = new ConfigurationBuilder()
            .AddConfiguration(Configuration())
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AiIntegration:MaxCandlesPerRequest"] = limit,
                ["AiIntegration:DefaultCandleCount"] = limit,
                ["AiIntegration:MaxOutputTailBars"] = limit,
                ["AiIntegration:DefaultOutputTailBars"] = limit,
                ["AiIntegration:MaxBatchIndicatorTailBars"] = limit,
            })
            .Build();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()));
        _disposables.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        const string Weekly = """[{"id":"p","type":"PairSpread","parameters":{"ComparisonSymbol":"EVERY"},"timeFrame":"W1"}]""";

        using JsonDocument single = await CallAsync(runtime.Dispatcher, "sa_calculate_indicators",
            $$$"""{"symbol":"RARE","timeFrame":"D1","indicators":{{{Weekly}}},"outputTailCount":{{{RareBars}}}}""");
        using JsonDocument batch = await CallAsync(runtime.Dispatcher, "sa_calculate_indicators_batch",
            $$$"""{"symbols":["RARE"],"timeFrame":"D1","indicators":{{{Weekly}}},"includeSeries":true,"outputTailCount":{{{RareBars}}}}""");

        JsonElement expected = McpTestSupport.Structured(single).GetProperty("results").GetProperty("p");
        Assert.True(MainValues(expected).Count(v => v.ValueKind == JsonValueKind.Number) >= RareBars - 2, expected.GetRawText());
        Assert.Equal(expected.GetRawText(), McpTestSupport.Structured(batch).GetProperty("items")[0].GetProperty("results").GetProperty("p").GetRawText());
    }

    // ---- the configured gap limit reaches every consumer ---------------------------------------------------------------------------

    private const string CorrelationWithHole = """{"id":"c","type":"Correlation","parameters":{"Period":5,"ComparisonSymbol":"HOLE"}}""";

    [Theory]
    [InlineData(null, true)] // two missing bars are within the standard limit: the window continues across them
    [InlineData(1, false)] // over the limit: the calculation restarts, and four bars cannot fill a window of five
    public async Task TheGapLimitReachesTheIndicatorTool(int? maxGapBars, bool hasValue)
    {
        McpMessageDispatcher dispatcher = await StartAsync(maxGapBars);

        using JsonDocument response = await CallAsync(dispatcher, "sa_calculate_indicators",
            $$$"""{"symbol":"PRIM","timeFrame":"D1","indicators":[{{{CorrelationWithHole}}}],"outputTailCount":1}""");

        JsonElement[] values = MainValues(McpTestSupport.Structured(response).GetProperty("results").GetProperty("c"));
        Assert.Equal(hasValue, values[^1].ValueKind == JsonValueKind.Number);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, false)]
    public async Task TheGapLimitReachesTheScreenerAndItsSortValues(int? maxGapBars, bool hasValue)
    {
        McpMessageDispatcher dispatcher = await StartAsync(maxGapBars);
        const string Side = """{"indicator":"Correlation","parameters":{"Period":5,"ComparisonSymbol":"HOLE"}}""";

        // The condition is evaluated by the screener service; the sort value by the tool's own comparison bars.
        using JsonDocument matched = await CallAsync(dispatcher, "sa_run_screener",
            $$$"""{"symbols":["PRIM"],"conditionTree":{"left":{{{Side}}},"comparison":"GreaterThan","right":-2}}""");
        using JsonDocument sorted = await CallAsync(dispatcher, "sa_run_screener",
            $$$"""{"symbols":["PRIM"],"conditionTree":{"left":{"price":"Close"},"comparison":"GreaterThan","right":0},"sortBy":{{{Side}}}}""");

        Assert.Equal(hasValue ? 1 : 0, McpTestSupport.Structured(matched).GetProperty("matchedSymbols").GetArrayLength());
        JsonElement entry = McpTestSupport.Structured(sorted).GetProperty("ranking")[0];
        Assert.Equal(hasValue, entry.TryGetProperty("sortValue", out JsonElement value) && value.ValueKind == JsonValueKind.Number);
    }

    [Fact]
    public async Task TheReadOnlyCompositionHandsTheGapLimitToTheServicesItBuildsByHand()
    {
        ServiceProvider provider = new ServiceCollection().AddStockAnalyzerReadOnlyCore(Configuration(maxGapBars: 1)).BuildServiceProvider();
        _disposables.Add(provider);
        var data = provider.GetRequiredService<IDataService>();
        var screener = provider.GetRequiredService<IScreenerService>();
        IScreenerService rebuilt = ((IScreenerServiceFactory)screener).CreateScreener(data);

        foreach (IScreenerService service in new[] { screener, rebuilt, screener.ReportingSymbolFaults((_, _) => { }) })
        {
            IScreenerSecondaryCandles bars = await service.LoadComparisonCandlesAsync(new[] { "HOLE" }, TimeFrame.D1, new ScreenerIndicatorEntry(), CancellationToken.None);
            Assert.Equal(1, bars.MaxGapBars);
        }

        var settings = new ScreenerCatalogProvider().GetDefaultSettings(IndicatorType.Correlation, provider.GetRequiredService<IIndicatorFactory>())!;
        settings.IsEnabled = true;
        var parameters = (CoreCorrelationParameter)settings.ParameterObject!;
        parameters.Period = 5;
        parameters.ComparisonSymbol = "HOLE";
        List<CoreCandleData> primary = (await data.LoadCandlesAsync("PRIM", TimeFrame.D1, 0))
            .Select(b => new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToList();
        var secondary = new Dictionary<string, IReadOnlyList<CoreCandleData?>>(StringComparer.OrdinalIgnoreCase)
        {
            ["HOLE"] = (await data.LoadCandlesAsync("HOLE", TimeFrame.D1, 0))
                .Select(b => (CoreCandleData?)new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToList()
        };

        Dictionary<string, IIndicatorResult> results = await provider.GetRequiredService<IAnalysisPipelineService>()
            .CalculateIndicatorsAsync(primary, new[] { settings }, secondary);

        Assert.Null(results[settings.Id].MainValues[^1]);
        Assert.NotNull(results[settings.Id].MainValues[FirstMissing - 1]);

        var condition = new BacktestConditionEntry
        {
            Left = new BacktestConditionSide { IndicatorType = IndicatorType.Correlation, Parameters = parameters },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            Role = BacktestConditionRole.EntryOnly,
        };
        var snapshot = new BacktestRunSnapshot(
            "PRIM",
            TimeFrame.D1,
            primary[0].Timestamp,
            primary[^1].Timestamp,
            new BacktestConfiguration { InitialCapital = 100_000m, SizingModel = PositionSizingModel.FixedQuantity, SizingParameter = 1m },
            ImmutableArray.Create(condition),
            null,
            ImmutableArray<StrategyIndicatorRequest>.Empty,
            BacktestReportDefaults.BuiltIn,
            BacktestDefaults.BootstrapSeed,
            BacktestDefaults.BootstrapIterations);

        PreparedBacktestRun prepared = await provider.GetRequiredService<IBacktestRunPreparationService>()
            .PrepareAsync(snapshot, CancellationToken.None);

        Assert.Equal(1, prepared.Input.ComparisonData!.MaxGapBars);
    }

    // ---- one comparison symbol that cannot be read leaves the others -----------------------------------------------------------------

    /// <summary>Fails every read of <see cref="BrokenSymbol"/>'s bars and forwards everything else.</summary>
    public class FailingGateway : DispatchProxy
    {
        private const string BrokenSymbol = "HOLE";
        private IReadOnlyStockAnalyzerGateway _target = null!;

        public static IReadOnlyStockAnalyzerGateway Create(IReadOnlyStockAnalyzerGateway target)
        {
            IReadOnlyStockAnalyzerGateway proxy = DispatchProxy.Create<IReadOnlyStockAnalyzerGateway, FailingGateway>();
            ((FailingGateway)(object)proxy)._target = target;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name is nameof(IReadOnlyStockAnalyzerGateway.GetCandlesAsync) or nameof(IReadOnlyStockAnalyzerGateway.GetCandlesUpToAsync)
                && args![0] is BrokenSymbol)
            {
                throw new IOException("The stored file cannot be read.");
            }

            try
            {
                return targetMethod.Invoke(_target, args);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                throw exception.InnerException;
            }
        }
    }

    private const string BothComparisons =
        """[{"id":"bad","type":"PairSpread","parameters":{"ComparisonSymbol":"HOLE"}},{"id":"good","type":"PairSpread","parameters":{"ComparisonSymbol":"EVERY"}}]""";

    private static void AssertOnlyTheBrokenSymbolIsMissing(JsonElement evaluation)
    {
        Assert.Contains(
            evaluation.GetProperty("warnings").EnumerateArray(),
            w => w.GetString() == "Failed to load HOLE. Comparison skipped for this ticker.");
        JsonElement[] good = MainValues(evaluation.GetProperty("results").GetProperty("good"));
        Assert.Equal(JsonValueKind.Number, good[^1].ValueKind);
    }

    [Fact]
    public async Task AFailedComparisonReadIsReportedAndTheOtherComparisonStillHasValues()
    {
        McpMessageDispatcher dispatcher = await StartAsync(gatewayWrapper: FailingGateway.Create);

        using JsonDocument single = await CallAsync(dispatcher, "sa_calculate_indicators",
            $$$"""{"symbol":"PRIM","timeFrame":"D1","indicators":{{{BothComparisons}}},"outputTailCount":1}""");
        using JsonDocument batch = await CallAsync(dispatcher, "sa_calculate_indicators_batch",
            $$$"""{"symbols":["PRIM"],"timeFrame":"D1","indicators":{{{BothComparisons}}},"includeSeries":true,"outputTailCount":1}""");

        AssertOnlyTheBrokenSymbolIsMissing(McpTestSupport.Structured(single));
        AssertOnlyTheBrokenSymbolIsMissing(McpTestSupport.Structured(batch).GetProperty("items")[0]);
    }
}
