using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// sa_run_screener through the real composition on a throw-away data tree. The stored series are the fixture's zig-zag with a different
/// number of days per symbol, so the latest close tells the symbols apart (about 100 + 0.25 per day): MSFT and 7203-T have 400 days,
/// AAPL 100 and ZZZ 5. Results are compared with the Screener service called directly on conditions built by hand.
/// </summary>
public sealed class RunScreenerToolTests : IDisposable
{
    private const int LongDays = 400;
    private const int ShortDays = 100;
    private const int TinyDays = 5;
    private const string HighClose = """{"left":{"price":"Close"},"comparison":"GreaterThan","right":150}""";

    private static readonly IndicatorFactory Factory = new();

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(LongDays, "msft", "7203.T", "aapl", "zzz");
    private readonly List<McpServerRuntime> _runtimes = new();
    private readonly List<ServiceProvider> _providers = new();

    public RunScreenerToolTests()
    {
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, "AAPL", ShortDays);
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, "ZZZ", TinyDays);
    }

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        foreach (ServiceProvider provider in _providers)
        {
            provider.Dispose();
        }

        _fixture.Dispose();
    }

    private IConfiguration Configuration(params (string Key, string Value)[] limitOverrides)
    {
        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };
        foreach ((string key, string value) in limitOverrides)
        {
            values[key.Contains(':') ? key : $"AiIntegration:{key}"] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private async Task<McpMessageDispatcher> StartAsync(params (string Key, string Value)[] overrides)
    {
        McpServerRuntime runtime = McpServerComposition.Create(Configuration(overrides), new LogSink(new StringWriter()));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> RunAsync(McpMessageDispatcher dispatcher, string conditionJson, string extra = "")
        => (await McpTestSupport.CallAsync(dispatcher, "sa_run_screener", $$"""{"conditionTree":{{conditionJson}}{{extra}}}"""))!;

    private static string[] Matched(JsonDocument response)
        => McpTestSupport.Structured(response).GetProperty("matchedSymbols").EnumerateArray().Select(s => s.GetString()!).ToArray();

    private static string Code(JsonDocument response) => McpTestSupport.Structured(response).GetProperty("code").GetString()!;

    private static string Param(JsonDocument response) => McpTestSupport.Structured(response).GetProperty("param").GetString()!;

    private static IStockAnalyzerSettings Settings()
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();
        return new ServiceCollection()
            .AddSingleton(configuration)
            .AddStockAnalyzerSettingsOptions(configuration)
            .AddSingleton<IStockAnalyzerSettings, StockAnalyzerSettings>()
            .BuildServiceProvider()
            .GetRequiredService<IStockAnalyzerSettings>();
    }

    private static string Group(string op, params string[] children) => $$"""{"operator":"{{op}}","children":[{{string.Join(",", children)}}]}""";

    private static string SectorIs(string comparison, string text) => $$"""{"left":{"column":"Sector"},"comparison":"{{comparison}}","right":"{{text}}"}""";

    private async Task SeedSectorsAsync()
    {
        await _fixture.SeedMetadataAsync("MSFT", TickerMetadata.Unknown with { ShortName = "Microsoft", Sector = "Technology", TrailingPE = 25m });
        await _fixture.SeedMetadataAsync("7203-T", TickerMetadata.Unknown with { ShortName = "Toyota", Sector = "Consumer Cyclical", TrailingPE = 10m });
    }

    private IScreenerService DirectScreener()
    {
        ServiceProvider provider = new ServiceCollection().AddStockAnalyzerReadOnlyCore(Configuration()).BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<IScreenerService>();
    }

    // ---- parity with the Screener service -------------------------------------------------------------------------

    [Fact]
    public async Task APriceComparisonGivesTheSetTheScreenerServiceGivesForTheSameCondition()
    {
        var entry = new ScreenerIndicatorEntry
        {
            LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.Price, OutputName = "Close", CustomDisplayName = "Close" },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 150m,
        };
        var direct = await DirectScreener().ScreenAsync(
            new List<string> { "7203-T", "AAPL", "MSFT", "ZZZ" },
            new ScreenerConditionTreeCondition(new ScreenerConditionGroup(LogicalOperator.And, System.Collections.Immutable.ImmutableArray.Create<IScreenerConditionNode>(new ScreenerConditionLeaf(entry)))),
            TimeFrame.D1, new Progress<int>(), CancellationToken.None);

        using var response = await RunAsync(await StartAsync(), HighClose);

        Assert.Equal(new[] { "7203-T", "MSFT" }, direct.OrderBy(s => s, StringComparer.Ordinal).ToArray());
        Assert.Equal(direct.OrderBy(s => s, StringComparer.Ordinal).ToArray(), Matched(response));
    }

    [Fact]
    public async Task AnIndicatorComparisonReadsTheValueTheValueExtractorGives()
    {
        const string Tree = """{"left":{"indicator":"RSI","parameters":{"Period":9}},"comparison":"GreaterThan","right":0}""";
        using var response = await RunAsync(await StartAsync(), Tree, ""","includeMatchedValues":true""");

        var side = new ScreenerIndicatorSideConfig
        {
            IndicatorType = IndicatorType.RSI,
            OutputName = "RSI",
            Parameters = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["Period"] = 9 },
        };
        var provider = new ServiceCollection().AddStockAnalyzerReadOnlyCore(Configuration()).BuildServiceProvider();
        _providers.Add(provider);
        var candles = await provider.GetRequiredService<IReadOnlyStockAnalyzerGateway>().GetCandlesAsync("MSFT", TimeFrame.D1, 10000);
        decimal expected = ScreenerValueExtractor.Default.ExtractValueNullable(side, candles)!.Value;

        JsonElement value = McpTestSupport.Structured(response).GetProperty("matchedValues").GetProperty("MSFT").GetProperty("L0");
        Assert.Equal(expected, value.GetProperty("left").GetDecimal());
        Assert.Equal(0m, value.GetProperty("right").GetDecimal());
        Assert.Contains("MSFT", Matched(response));
    }

    [Theory]
    [InlineData("", IndicatorResult.MainSeriesName)]
    [InlineData(""","outputSeriesName":"ADX" """, IndicatorResult.MainSeriesName)]
    [InlineData(""","outputSeriesName":"PlusDI" """, "PlusDI")]
    public async Task AnAdxSideWithoutASeriesNameReadsAdx_AndPlusDiStaysPlusDi(string seriesJson, string seriesRead)
    {
        string tree = $$$"""{"left":{"indicator":"ADX","parameters":{"Period":9}{{{seriesJson}}}},"comparison":"GreaterThan","right":-1}""";
        using var response = await RunAsync(await StartAsync(), tree, ""","includeMatchedValues":true""");

        var provider = new ServiceCollection().AddStockAnalyzerReadOnlyCore(Configuration()).BuildServiceProvider();
        _providers.Add(provider);
        var candles = await provider.GetRequiredService<IReadOnlyStockAnalyzerGateway>().GetCandlesAsync("MSFT", TimeFrame.D1, 10000);
        decimal Read(string outputName) => ScreenerValueExtractor.Default.ExtractValueNullable(
            new ScreenerIndicatorSideConfig
            {
                IndicatorType = IndicatorType.ADX,
                OutputName = outputName,
                Parameters = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["Period"] = 9 },
            },
            candles)!.Value;

        Assert.NotEqual(Read(IndicatorResult.MainSeriesName), Read("PlusDI"));
        JsonElement value = McpTestSupport.Structured(response).GetProperty("matchedValues").GetProperty("MSFT").GetProperty("L0");
        Assert.Equal(Read(seriesRead), value.GetProperty("left").GetDecimal());
    }

    [Fact]
    public async Task ASingleComparisonEqualsTheSameComparisonInsideAnAndGroup()
    {
        var dispatcher = await StartAsync();
        using var single = await RunAsync(dispatcher, HighClose);
        using var grouped = await RunAsync(dispatcher, Group("And", HighClose));

        Assert.Equal(Matched(grouped), Matched(single));
        Assert.Equal(2, McpTestSupport.Structured(single).GetProperty("treeNodeCount").GetInt32()); // the And root and the comparison
        Assert.Equal(2, McpTestSupport.Structured(grouped).GetProperty("treeNodeCount").GetInt32());
    }

    // ---- logic, offset, universe ----------------------------------------------------------------------------------

    [Fact]
    public async Task AndIntersectsAndOrUnitesTheChildren()
    {
        await SeedSectorsAsync();
        var dispatcher = await StartAsync();
        string technology = SectorIs("Equal", "Technology");

        using var and = await RunAsync(dispatcher, Group("And", HighClose, technology));
        using var or = await RunAsync(dispatcher, Group("Or", HighClose, technology));
        using var nested = await RunAsync(dispatcher, Group("And", Group("Or", HighClose, technology), SectorIs("NotEqual", "Technology")));

        Assert.Equal(new[] { "MSFT" }, Matched(and));
        Assert.Equal(new[] { "7203-T", "MSFT" }, Matched(or));
        Assert.Equal(new[] { "7203-T" }, Matched(nested));
        Assert.Equal(3, McpTestSupport.Structured(nested).GetProperty("treeDepth").GetInt32() + 1);
    }

    [Fact]
    public async Task TheOffsetReadsAnEarlierBarOfTheSeries()
    {
        var dispatcher = await StartAsync();
        const string Back250 = """{"left":{"price":"Close","offset":250},"comparison":"GreaterThan","right":150}""";
        const string Back100 = """{"left":{"price":"Close","offset":100},"comparison":"GreaterThan","right":150}""";

        using var farBack = await RunAsync(dispatcher, Back250);
        using var back = await RunAsync(dispatcher, Back100);

        Assert.Empty(Matched(farBack)); // 150 bars into the series the close is still below 150
        Assert.Equal(new[] { "7203-T", "MSFT" }, Matched(back));
    }

    [Fact]
    public async Task ASymbolListIsCanonicalisedDeduplicatedAndSortedAndOnlyThoseAreEvaluated()
    {
        using var response = await RunAsync(await StartAsync(), HighClose, ""","symbols":["msft","7203.t","MSFT","aapl"]""");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal("Custom", result.GetProperty("universe").GetString());
        Assert.Equal(3, result.GetProperty("evaluatedSymbolCount").GetInt32());
        Assert.Equal(new[] { "7203-T", "MSFT" }, Matched(response));
    }

    [Fact]
    public async Task WithoutSymbolsEveryAvailableSymbolIsEvaluated()
    {
        using var response = await RunAsync(await StartAsync(), HighClose);

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal("AllAvailable", result.GetProperty("universe").GetString());
        Assert.Equal(4, result.GetProperty("evaluatedSymbolCount").GetInt32());
        Assert.Equal(2, result.GetProperty("matchedSymbolCount").GetInt32());
        Assert.Equal("D1", result.GetProperty("timeFrame").GetString());
    }

    [Fact]
    public async Task ASymbolWithTooFewBarsForTheIndicatorDoesNotMatch()
    {
        const string Tree = """{"left":{"indicator":"SMA","parameters":{"Period":50}},"comparison":"GreaterThan","right":0}""";
        using var response = await RunAsync(await StartAsync(), Tree);

        Assert.Equal(new[] { "7203-T", "AAPL", "MSFT" }.OrderBy(s => s, StringComparer.Ordinal).ToArray(), Matched(response)); // ZZZ has 5 bars
    }

    // ---- text and column conditions -------------------------------------------------------------------------------

    [Fact]
    public async Task ATextColumnIsComparedCaseInsensitivelyAndASymbolWithoutMetadataDoesNotMatch()
    {
        await SeedSectorsAsync();
        var dispatcher = await StartAsync();

        using var equal = await RunAsync(dispatcher, SectorIs("Equal", "technology"));
        using var contains = await RunAsync(dispatcher, SectorIs("Contains", "CYCLICAL"));
        using var notEqual = await RunAsync(dispatcher, SectorIs("NotEqual", "Technology"));
        using var doesNotContain = await RunAsync(dispatcher, SectorIs("DoesNotContain", "tech"));

        Assert.Equal(new[] { "MSFT" }, Matched(equal));
        Assert.Equal(new[] { "7203-T" }, Matched(contains));
        Assert.Equal(new[] { "7203-T" }, Matched(notEqual)); // AAPL and ZZZ have no stored sector: not matched, not even by NotEqual
        Assert.Equal(new[] { "7203-T" }, Matched(doesNotContain));
    }

    [Fact]
    public async Task ANumericColumnReadsTheStoredMetadata()
    {
        await SeedSectorsAsync();
        const string Tree = """{"left":{"column":"Trailing P/E"},"comparison":"GreaterThan","right":20}""";
        using var response = await RunAsync(await StartAsync(), Tree, ""","includeMatchedValues":true""");

        Assert.Equal(new[] { "MSFT" }, Matched(response));
        Assert.Equal("Trailing P/E > 20", McpTestSupport.Structured(response).GetProperty("comparisons")[0].GetProperty("text").GetString());
        JsonElement value = McpTestSupport.Structured(response).GetProperty("matchedValues").GetProperty("MSFT").GetProperty("L0");
        Assert.Equal(25m, value.GetProperty("left").GetDecimal());
        Assert.Equal(20m, value.GetProperty("right").GetDecimal());
    }

    [Fact]
    public async Task APatternSideIsOneWhenPresentAndZeroOtherwise()
    {
        using var absent = await RunAsync(await StartAsync(), """{"left":{"criteria":"Bullish Engulfing"},"comparison":"Equal","right":1}""");
        using var none = await RunAsync(await StartAsync(), """{"left":{"criteria":"Bullish Engulfing"},"comparison":"Equal","right":0}""");

        Assert.Empty(Matched(absent)); // the zig-zag has no engulfing pattern
        Assert.Equal(new[] { "7203-T", "AAPL", "MSFT", "ZZZ" }.OrderBy(s => s, StringComparer.Ordinal).ToArray(), Matched(none));
    }

    [Fact]
    public async Task TheRightSideCanBeAnotherIndicatorWithItsOwnParameters()
    {
        const string Tree = """{"left":{"price":"Close"},"comparison":"GreaterThan","right":{"indicator":"SMA","parameters":{"Period":20}}}""";
        using var response = await RunAsync(await StartAsync(), Tree, ""","includeMatchedValues":true,"maxReturnedMatches":1""");

        JsonElement result = McpTestSupport.Structured(response);
        string text = result.GetProperty("comparisons")[0].GetProperty("text").GetString()!;
        Assert.Contains(">", text);
        Assert.Contains("SMA", text);
        string symbol = Matched(response).Single();
        JsonElement value = result.GetProperty("matchedValues").GetProperty(symbol).GetProperty("L0");
        Assert.True(value.GetProperty("left").GetDecimal() > value.GetProperty("right").GetDecimal());
    }

    [Fact]
    public async Task AColumnReadsTheMetricItNamesEvenWhereTheScreenerTabsDescriptionKeyReadsAnother()
    {
        // The tab's description key resolves "Gross Margin" to total revenue and "Trailing P/E" to nothing (measured 2026-10-22); the short name does not.
        await _fixture.SeedMetadataAsync("MSFT", TickerMetadata.Unknown with { ShortName = "Microsoft", GrossMargins = 0.3m, TotalRevenue = 999m, TrailingPE = 25m, Ebitda = 777m, EnterpriseToEbitda = 12m });
        var dispatcher = await StartAsync();

        using var margin = await RunAsync(dispatcher, """{"left":{"column":"Gross Margin"},"comparison":"LessThan","right":1}""", ""","includeMatchedValues":true""");
        using var pe = await RunAsync(dispatcher, """{"left":{"column":"Trailing P/E"},"comparison":"Equal","right":25}""");
        using var evEbitda = await RunAsync(dispatcher, """{"left":{"column":"EV/EBITDA"},"comparison":"Equal","right":12}""");

        Assert.Equal(new[] { "MSFT" }, Matched(margin));
        Assert.Equal(0.3m, McpTestSupport.Structured(margin).GetProperty("matchedValues").GetProperty("MSFT").GetProperty("L0").GetProperty("left").GetDecimal());
        Assert.Equal(new[] { "MSFT" }, Matched(pe));
        Assert.Equal(new[] { "MSFT" }, Matched(evEbitda));
    }

    [Fact]
    public void EveryOfferedColumnReadsExactlyThePropertyItNamesAndTheOthersAreListedAsUnavailable()
    {
        var provider = new ScreenerCatalogProvider();
        var catalog = new ScreenerCatalog(provider, Factory);

        string[] offered = catalog.Columns.Select(c => c.Name).ToArray();
        string[] unavailable = catalog.UnavailableColumns.ToArray();

        Assert.Contains("Gross Margin", offered);
        Assert.Contains("Trailing P/E", offered);
        Assert.Contains("Close", offered);
        Assert.Contains("Sector", offered);
        Assert.Contains("Business Summary", offered);
        Assert.Contains("Notes", offered);
        Assert.Contains("Reminder", offered);
        Assert.Contains("Short Name", offered);
        Assert.Contains("Exchange Timezone", unavailable);
        Assert.Contains("Quote Type", unavailable);
        Assert.Empty(offered.Intersect(unavailable, StringComparer.OrdinalIgnoreCase));
        // The screener catalog is the one of the Screener (the plain catalog plus the relative columns and MCP-only point-in-time filed columns).
        Assert.Equal(provider.GetCatalogItemsForScreener(Factory, includeFiledColumns: true).Count(i => i.CategoryType == ScreenerItemCategoryType.Column), offered.Length + unavailable.Length);
        Assert.Equal(
            provider.GetCatalogItems(Factory).Count(i => i.CategoryType == ScreenerItemCategoryType.Column)
            + ScreenerCrossSectionalColumns.All.Count
            + ScreenerFiledColumns.All.Count + ScreenerCrossSectionalColumns.Filed.Count,
            offered.Length + unavailable.Length);
        Assert.All(ScreenerCrossSectionalColumns.All, definition => Assert.Contains(definition.Name, offered));
        Assert.All(ScreenerFiledColumns.All, definition => Assert.Contains(definition.Name, offered));
        Assert.All(ScreenerCrossSectionalColumns.Filed, definition => Assert.Contains(definition.Name, offered));
        Assert.True(offered.Length > 60);
    }

    // ---- result shape ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheMatchListIsCutAtMaxReturnedMatchesWhileTheCountStaysTrue()
    {
        using var response = await RunAsync(await StartAsync(), HighClose, ""","maxReturnedMatches":1""");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal(new[] { "7203-T" }, Matched(response));
        Assert.Equal(2, result.GetProperty("matchedSymbolCount").GetInt32());
        Assert.Equal(1, result.GetProperty("returnedMatchCount").GetInt32());
        Assert.True(result.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task ValuesAreAddedOnlyForTheReturnedSymbolsAndOnlyWhenAsked()
    {
        var dispatcher = await StartAsync();
        using var without = await RunAsync(dispatcher, HighClose);
        using var with = await RunAsync(dispatcher, HighClose, ""","includeMatchedValues":true,"maxReturnedMatches":1""");

        Assert.False(McpTestSupport.Structured(without).TryGetProperty("matchedValues", out _));
        JsonElement values = McpTestSupport.Structured(with).GetProperty("matchedValues");
        Assert.Equal(new[] { "7203-T" }, values.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("L0", McpTestSupport.Structured(with).GetProperty("comparisons")[0].GetProperty("id").GetString());
        Assert.True(values.GetProperty("7203-T").GetProperty("L0").GetProperty("left").GetDecimal() > 150m);
    }

    [Fact]
    public async Task AnEmptyUniverseIsASuccessWithZeroCounts()
    {
        var runtimeFixture = ReadOnlyDataTreeFixture.Create(5);
        try
        {
            McpServerRuntime runtime = McpServerComposition.Create(
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MarketDataSettings:DailyDataPath"] = runtimeFixture.Settings.DailyDataPath,
                    ["MarketDataSettings:WeeklyDataPath"] = runtimeFixture.Settings.WeeklyDataPath,
                    ["MarketDataSettings:MonthlyDataPath"] = runtimeFixture.Settings.MonthlyDataPath,
                    ["MarketDataSettings:MetadataPath"] = runtimeFixture.Settings.MetadataPath,
                    ["MarketDataSettings:TickerListPath"] = runtimeFixture.Settings.TickerListPath,
                }).Build(),
                new LogSink(new StringWriter()));
            _runtimes.Add(runtime);
            await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

            using var response = await RunAsync(runtime.Dispatcher, HighClose);

            JsonElement result = McpTestSupport.Structured(response);
            Assert.False(McpTestSupport.IsError(response));
            Assert.Equal(0, result.GetProperty("evaluatedSymbolCount").GetInt32());
            Assert.Equal(0, result.GetProperty("matchedSymbolCount").GetInt32());
        }
        finally
        {
            runtimeFixture.Dispose();
        }
    }

    // ---- limits ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MoreSymbolsThanTheLimitIsLimitExceededAndTheLimitIsConfigurable()
    {
        var dispatcher = await StartAsync(("MaxScreenerSymbols", "2"));

        using var response = await RunAsync(dispatcher, HighClose, ""","symbols":["MSFT","AAPL","ZZZ"]""");

        Assert.Equal("LIMIT_EXCEEDED", Code(response));
        Assert.Equal("symbols", Param(response));
    }

    [Fact]
    public async Task MaxReturnedMatchesAboveTheLimitIsLimitExceeded()
    {
        var dispatcher = await StartAsync(("MaxReturnedMatches", "5"));

        using var response = await RunAsync(dispatcher, HighClose, ""","maxReturnedMatches":6""");

        Assert.Equal("LIMIT_EXCEEDED", Code(response));
    }

    [Fact]
    public async Task ATreeDeeperThanTheApplicationSettingIsConditionLimitExceededNamingTheSetting()
    {
        var dispatcher = await StartAsync(("Screener:MaxFilterTreeDepth", "2"));

        using var response = await RunAsync(dispatcher, Group("And", Group("And", Group("And", HighClose))));

        Assert.Equal("CONDITION_LIMIT_EXCEEDED", Code(response));
        Assert.Contains("Screener:MaxFilterTreeDepth", McpTestSupport.Structured(response).GetProperty("hint").GetString());
    }

    [Fact]
    public async Task ATreeWithMoreNodesThanTheApplicationSettingIsConditionLimitExceeded()
    {
        var dispatcher = await StartAsync(("Screener:MaxFilterTreeNodes", "4"), ("Screener:MaxFilterTreeDepth", "2"));

        using var response = await RunAsync(dispatcher, Group("And", HighClose, HighClose, HighClose, HighClose));

        Assert.Equal("CONDITION_LIMIT_EXCEEDED", Code(response));
        Assert.Contains("Screener:MaxFilterTreeNodes", McpTestSupport.Structured(response).GetProperty("hint").GetString());
    }

    [Fact]
    public async Task AnOffsetAboveTheApplicationSettingIsConditionLimitExceeded()
    {
        var dispatcher = await StartAsync(("Screener:MaxConditionOffset", "10"));

        using var response = await RunAsync(dispatcher, """{"left":{"price":"Close","offset":11},"comparison":"GreaterThan","right":1}""");

        Assert.Equal("CONDITION_LIMIT_EXCEEDED", Code(response));
        Assert.Equal("conditionTree.left.offset", Param(response));
    }

    // ---- strict input ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""{"left":{"price":"Close"},"comparison":"GreaterThan","right":1,"extra":true}""", "INVALID_ARGUMENT", "conditionTree.extra")]
    [InlineData("""{"left":{"column":"Exchange Timezone"},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left.column")]
    [InlineData("""{"left":{"price":"Close","indicator":"RSI"},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left")]
    [InlineData("""{"left":{"offset":1},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left")]
    [InlineData("""{"left":{"price":"Close","parameters":{"Period":1}},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left")]
    [InlineData("""{"left":{"price":"Close","unknown":1},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left.unknown")]
    [InlineData("""{"left":{"price":"Close"},"comparison":"Above","right":1}""", "INVALID_ARGUMENT", "conditionTree.comparison")]
    [InlineData("""{"left":{"price":"Close"},"right":1}""", "INVALID_ARGUMENT", "conditionTree.comparison")]
    [InlineData("""{"left":{"price":"Close"},"comparison":"GreaterThan"}""", "INVALID_ARGUMENT", "conditionTree.right")]
    [InlineData("""{"left":{"price":"Close"},"comparison":"GreaterThan","right":"high"}""", "INVALID_ARGUMENT", "conditionTree.right")]
    [InlineData("""{"left":{"price":"Close"},"comparison":"GreaterThan","right":true}""", "INVALID_ARGUMENT", "conditionTree.right")]
    [InlineData("""{"left":{"price":"Close"},"comparison":"Contains","right":1}""", "INVALID_ARGUMENT", "conditionTree.comparison")]
    [InlineData("""{"left":{"column":"Sector"},"comparison":"GreaterThan","right":"Tech"}""", "INVALID_ARGUMENT", "conditionTree.comparison")]
    [InlineData("""{"left":{"column":"Sector"},"comparison":"Equal","right":5}""", "INVALID_ARGUMENT", "conditionTree.right")]
    [InlineData("""{"left":{"column":"Sector"},"comparison":"Equal","right":" "}""", "INVALID_ARGUMENT", "conditionTree.right")]
    [InlineData("""{"left":{"price":"Close"},"comparison":"Equal","right":{"column":"Sector"}}""", "INVALID_ARGUMENT", "conditionTree.right")]
    [InlineData("""{"left":{"price":"Nope"},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left.price")]
    [InlineData("""{"left":{"column":"Nope"},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left.column")]
    [InlineData("""{"left":{"criteria":"Nope"},"comparison":"Equal","right":1}""", "INVALID_ARGUMENT", "conditionTree.left.criteria")]
    [InlineData("""{"left":{"price":"Close","offset":-1},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left.offset")]
    [InlineData("""{"left":{"price":"Close","offset":1.5},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left.offset")]
    [InlineData("""{"left":{"indicator":"NotAnIndicator"},"comparison":"GreaterThan","right":1}""", "UNKNOWN_INDICATOR", "conditionTree.left.indicator")]
    // An IndicatorType member without a registered class is unknown. Greeks is the one that is never going to be implemented (marked Obsolete); Entropy was used here until
    // WebAiExpansion plan 04 implemented it, and McClellanOscillator is planned.
    [InlineData("""{"left":{"indicator":"Greeks"},"comparison":"GreaterThan","right":1}""", "UNKNOWN_INDICATOR", "conditionTree.left.indicator")]
    [InlineData("""{"left":{"indicator":"ZigZag"},"comparison":"GreaterThan","right":1}""", "INVALID_ARGUMENT", "conditionTree.left.indicator")]
    [InlineData("""{"left":{"indicator":"Correlation"},"comparison":"GreaterThan","right":0}""", "INVALID_ARGUMENT", "conditionTree.left.parameters.ComparisonSymbol")]
    [InlineData("""{"left":{"indicator":"RSI","parameters":{"Period":0}},"comparison":"LessThan","right":30}""", "INVALID_INDICATOR_PARAMETER", "conditionTree.left.parameters.Period")]
    [InlineData("""{"left":{"indicator":"RSI","parameters":{"Nope":1}},"comparison":"LessThan","right":30}""", "INVALID_INDICATOR_PARAMETER", "conditionTree.left.parameters.Nope")]
    [InlineData("""{"left":{"indicator":"RSI","outputSeriesName":"Nope"},"comparison":"LessThan","right":30}""", "INVALID_OUTPUT_SERIES", "conditionTree.left.outputSeriesName")]
    [InlineData("""{"operator":"And","children":[]}""", "INVALID_ARGUMENT", "conditionTree.children")]
    [InlineData("""{"operator":"Xor","children":[{"left":{"price":"Close"},"comparison":"GreaterThan","right":1}]}""", "INVALID_ARGUMENT", "conditionTree.operator")]
    [InlineData("""{"children":[{"left":{"price":"Close"},"comparison":"GreaterThan","right":1}]}""", "INVALID_ARGUMENT", "conditionTree.operator")]
    [InlineData("""{"operator":"And","children":[{"left":{"price":"Close"},"comparison":"GreaterThan","right":1},{"left":{"price":"Close"},"comparison":"Nope","right":1}]}""", "INVALID_ARGUMENT", "conditionTree.children[1].comparison")]
    [InlineData("""{"operator":"And","children":[{"left":{"price":"Close"},"comparison":"GreaterThan","right":1}],"name":"x"}""", "INVALID_ARGUMENT", "conditionTree.name")]
    [InlineData("""[1]""", "INVALID_ARGUMENT", "conditionTree")]
    public async Task ABadConditionIsRejectedWithTheCodeAndThePathOfTheFault(string conditionJson, string code, string parameter)
    {
        using var response = await RunAsync(await StartAsync(), conditionJson);

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(code, Code(response));
        Assert.Equal(parameter, Param(response));
    }

    [Theory]
    [InlineData(",\"timeFrame\":\"M5\"", "UNSUPPORTED_TIMEFRAME", "timeFrame")]
    [InlineData(""","symbols":["NOPE"]""", "SYMBOL_NOT_FOUND", "symbols[0]")]
    [InlineData(""","symbols":["../x"]""", "INVALID_ARGUMENT", "symbols[0]")]
    [InlineData(""","maxReturnedMatches":0""", "INVALID_ARGUMENT", "maxReturnedMatches")]
    [InlineData(""","symbols":[]""", "INVALID_ARGUMENT", "symbols")]
    [InlineData(""","unknownArgument":1""", "INVALID_ARGUMENT", "unknownArgument")]
    public async Task ABadArgumentIsRejectedWithTheCodeAndTheArgumentName(string extra, string code, string parameter)
    {
        using var response = await RunAsync(await StartAsync(), HighClose, extra);

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(code, Code(response));
        Assert.Equal(parameter, Param(response));
    }

    [Fact]
    public async Task TheConditionTreeIsRequired()
    {
        using var response = (await McpTestSupport.CallAsync(await StartAsync(), "sa_run_screener", "{}"))!;

        Assert.Equal("INVALID_ARGUMENT", Code(response));
        Assert.Equal("conditionTree", Param(response));
    }

    // ---- read-only guarantee and tool contract --------------------------------------------------------------------

    [Fact]
    public async Task AScreeningSessionIncludingMetadataConditionsAndFailuresLeavesTheDataTreeUnchanged()
    {
        await SeedSectorsAsync();
        var before = _fixture.Snapshot();
        var dispatcher = await StartAsync();

        (await RunAsync(dispatcher, Group("And", HighClose, SectorIs("Equal", "Technology")), ""","includeMatchedValues":true""")).Dispose();
        (await RunAsync(dispatcher, """{"left":{"criteria":"Bullish Engulfing"},"comparison":"Equal","right":0}""")).Dispose();
        (await RunAsync(dispatcher, """{"left":{"price":"Nope"},"comparison":"GreaterThan","right":1}""")).Dispose();

        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task TheToolIsHeavyHasAStrictSchemaAndTheCatalogueNamesTheTool()
    {
        var dispatcher = await StartAsync();
        using var list = JsonDocument.Parse((await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":9,"method":"tools/list"}""", CancellationToken.None))!);

        JsonElement tool = list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "sa_run_screener");
        JsonElement schema = tool.GetProperty("inputSchema");
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.False(schema.TryGetProperty("required", out _)); // exactly one of conditionTree and templateId is checked by the tool
        Assert.All(new[] { "conditionTree", "templateId" }, name =>
            Assert.Contains("Exactly one of conditionTree/templateId.", schema.GetProperty("properties").GetProperty(name).GetProperty("description").GetString()));
        Assert.True(tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.Contains("sa_get_capabilities", tool.GetProperty("description").GetString());
    }

    // ---- the catalogue the screener names come from ---------------------------------------------------------------

    [Fact]
    public async Task CapabilitiesListsTheScreenerNamesOnRequestOnly()
    {
        var dispatcher = await StartAsync();
        using var plain = (await McpTestSupport.CallAsync(dispatcher, "sa_get_capabilities", """{"indicatorTypeFilter":["RSI"]}"""))!;
        using var withScreener = (await McpTestSupport.CallAsync(dispatcher, "sa_get_capabilities", """{"indicatorTypeFilter":["RSI"],"includeScreenerCatalog":true}"""))!;

        Assert.False(McpTestSupport.Structured(plain).TryGetProperty("screener", out _));
        JsonElement screener = McpTestSupport.Structured(withScreener).GetProperty("screener");
        Assert.Equal("D1", screener.GetProperty("timeFrame").GetString());
        Assert.Contains("GreaterThan", screener.GetProperty("comparisons").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(new[] { "And", "Or" }, screener.GetProperty("groupOperators").EnumerateArray().Select(c => c.GetString()!).OrderBy(c => c, StringComparer.Ordinal).ToArray());
        JsonElement sector = screener.GetProperty("columns").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Sector");
        Assert.True(sector.GetProperty("isText").GetBoolean());
        Assert.Contains(screener.GetProperty("columns").EnumerateArray(), c => c.GetProperty("name").GetString() == "Trailing P/E" && !c.TryGetProperty("isText", out _));
        Assert.Contains("Exchange Timezone", screener.GetProperty("unavailableColumns").EnumerateArray().Select(c => c.GetString()));
        Assert.Contains(screener.GetProperty("criteria").EnumerateArray(), c => c.GetProperty("name").GetString() == "Bullish Engulfing");
        Assert.Contains(screener.GetProperty("prices").EnumerateArray(), c => c.GetProperty("name").GetString() == "Close");
    }

    [Fact]
    public void EveryCatalogueNameCanBeBoundAsASideOfACondition()
    {
        var provider = new ScreenerCatalogProvider();
        var screenerCatalog = new ScreenerCatalog(provider, Factory);
        var binder = new ScreenerConditionBinder(
            new IndicatorCatalog(Factory, provider), new IndicatorSettingsBinder(provider, Factory), screenerCatalog, Settings());

        foreach (ScreenerCatalogName column in screenerCatalog.Columns)
        {
            string leaf = column.IsText
                ? $$"""{"left":{"column":"{{column.Name}}"},"comparison":"Contains","right":"x"}"""
                : $$"""{"left":{"column":"{{column.Name}}"},"comparison":"GreaterThan","right":0}""";
            Assert.Single(binder.BindForRunScreener(JsonDocument.Parse(leaf).RootElement, "t").Leaves);
        }

        foreach (ScreenerCatalogName criteria in screenerCatalog.Criteria)
        {
            Assert.Single(binder.Bind(JsonDocument.Parse($$"""{"left":{"criteria":"{{criteria.Name}}"},"comparison":"Equal","right":1}""").RootElement, "t").Leaves);
        }

        foreach (ScreenerCatalogName price in screenerCatalog.Prices)
        {
            Assert.Single(binder.Bind(JsonDocument.Parse($$"""{"left":{"price":"{{price.Name}}"},"comparison":"GreaterThan","right":0}""").RootElement, "t").Leaves);
        }

        Assert.NotEmpty(screenerCatalog.Columns);
        Assert.NotEmpty(screenerCatalog.Criteria);
        Assert.NotEmpty(screenerCatalog.Prices);
    }

    [Fact]
    public void EveryUsableIndicatorTypeCanBeBoundWithItsDefaultParametersAndItsFirstSeries()
    {
        var provider = new ScreenerCatalogProvider();
        var catalog = new IndicatorCatalog(Factory, provider);
        var binder = new ScreenerConditionBinder(
            catalog, new IndicatorSettingsBinder(provider, Factory), new ScreenerCatalog(provider, Factory), Settings());

        int bound = 0;
        foreach (IndicatorCatalogEntry entry in catalog.Entries.Where(e => e.IsRegistered && !e.IsCrossTicker && e.OutputSeriesNames.Except(e.NonCausalSeries).Any()
                     && e.BacktestEligibility == IndicatorCatalog.AllowedEligibility))
        {
            var tree = JsonDocument.Parse($$"""{"left":{"indicator":"{{entry.Type}}"},"comparison":"GreaterThan","right":0}""").RootElement;
            BoundScreenerCondition result = binder.Bind(tree, "t");
            Assert.Equal(Enum.Parse<IndicatorType>(entry.Type), result.Leaves.Single().Entry.LeftHand.IndicatorType);
            bound++;
        }

        Assert.True(bound > 100);
    }

    [Theory]
    [InlineData("MarketBreadth", """{"left":{"indicator":"MarketBreadth"},"comparison":"GreaterThan","right":50}""", "t.left.parameters.UniverseGroupId")]
    [InlineData("McClellanOscillator", """{"left":{"indicator":"McClellanOscillator","parameters":{"UniverseGroupId":"00000000-0000-0000-0000-000000000000"}},"comparison":"GreaterThan","right":0}""", "t.left.parameters.UniverseGroupId")]
    public void UniverseBreadthConditionWithoutUniverseGroupId_ThrowsInvalidIndicatorParameter(string _, string treeJson, string expectedParam)
    {
        var provider = new ScreenerCatalogProvider();
        var catalog = new IndicatorCatalog(Factory, provider);
        var binder = new ScreenerConditionBinder(
            catalog, new IndicatorSettingsBinder(provider, Factory), new ScreenerCatalog(provider, Factory), Settings());

        var ex = Assert.Throws<ToolException>(() => binder.Bind(JsonDocument.Parse(treeJson).RootElement, "t"));

        Assert.Equal(ToolErrorCodes.InvalidIndicatorParameter, ex.Code);
        Assert.Equal(expectedParam, ex.Parameter);
    }

    [Fact]
    public void ScreenerTemplateAdvisor_WarnsWhenUniverseBreadthEntryLacksUniverseGroupId()
    {
        var provider = new ScreenerCatalogProvider();
        var catalog = new IndicatorCatalog(Factory, provider);
        var advisor = new ScreenerTemplateAdvisor(catalog);
        var template = new StockAnalyzer.Core.Models.Templates.ScreenerIndicatorTemplate
        {
            Name = "EmptyBreadth",
            Entries = new List<StockAnalyzer.Core.Models.Screener.ScreenerIndicatorEntry>
            {
                new StockAnalyzer.Core.Models.Screener.ScreenerIndicatorEntry
                {
                    IsEnabled = true,
                    LeftHand = new StockAnalyzer.Core.Models.Screener.ScreenerIndicatorSideConfig
                    {
                        CategoryType = StockAnalyzer.Core.Models.Screener.ScreenerItemCategoryType.Indicator,
                        IndicatorType = IndicatorType.MarketBreadth,
                        OutputName = IndicatorResult.MainSeriesName
                    },
                    Operator = StockAnalyzer.Core.Models.Screener.ComparisonOperator.GreaterThan,
                    TargetMode = StockAnalyzer.Core.Models.Screener.RightHandTargetMode.NumericValue,
                    RightNumericValue = 50m
                }
            }
        };

        IReadOnlyList<string> warnings = advisor.Warnings(template);

        var warning = Assert.Single(warnings);
        Assert.Contains("UniverseGroupId", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunScreener_IncludesSurvivorshipBiasDisclosureInNotesWithoutPollutingWarnings()
    {
        using var response = await RunAsync(await StartAsync(), HighClose);
        JsonElement structured = McpTestSupport.Structured(response);
        Assert.False(structured.TryGetProperty("warnings", out _));
        string[] notes = structured.GetProperty("notes").EnumerateArray().Select(n => n.GetString()!).ToArray();
        Assert.Contains(notes, n => n.StartsWith("SURVIVORSHIP_BIAS_UNIVERSE:", StringComparison.Ordinal));
    }

    // ---- relative (cross-sectional) columns: percentile, quartile and sector Z of a metadata metric among the scanned symbols --------------

    private async Task SeedRelativeMetadataAsync()
    {
        await _fixture.SeedMetadataAsync("7203-T", TickerMetadata.Unknown with { ShortName = "Toyota", Sector = "Auto", TrailingPE = 10m });
        await _fixture.SeedMetadataAsync("MSFT", TickerMetadata.Unknown with { ShortName = "Microsoft", Sector = "Tech", TrailingPE = 25m });
        await _fixture.SeedMetadataAsync("AAPL", TickerMetadata.Unknown with { ShortName = "Apple", Sector = "Tech", TrailingPE = 40m });
        await _fixture.SeedMetadataAsync("ZZZ", TickerMetadata.Unknown with { ShortName = "Zed", Sector = "Tech", TrailingPE = 60m });
    }

    private static string RelativeLeaf(string column, string comparison, decimal value, string leftExtra = "")
    {
        string left = "{\"column\":\"" + column + "\"" + leftExtra + "}";
        return "{\"left\":" + left + ",\"comparison\":\"" + comparison + "\",\"right\":" + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
    }

    [Fact]
    public async Task RelativeColumns_FilterByPercentileQuartileAndSectorZ_AmongTheScannedSymbols()
    {
        await SeedRelativeMetadataAsync();
        var dispatcher = await StartAsync();

        // P/E 10, 25, 40, 60 -> percentiles 0, 33.3, 66.7, 100 and quartiles 1, 2, 3, 4; the Tech sector (25, 40, 60) has median 40 and MAD 15.
        using var percentile = await RunAsync(dispatcher, RelativeLeaf("Trailing P/E Percentile", "GreaterThan", 50));
        using var quartile = await RunAsync(dispatcher, RelativeLeaf("Trailing P/E Quartile", "Equal", 3));
        using var sectorZ = await RunAsync(dispatcher, RelativeLeaf("Trailing P/E Sector Z", "GreaterThan", 0.5m), ""","includeMatchedValues":true""");

        Assert.Equal(new[] { "AAPL", "ZZZ" }, Matched(percentile).OrderBy(s => s, StringComparer.Ordinal));
        Assert.Equal(new[] { "AAPL" }, Matched(quartile));
        Assert.Equal(new[] { "ZZZ" }, Matched(sectorZ));   // (60 - 40) / (1.4826 * 15) = 0.899; 7203-T is alone in its sector: no Z

        // The values of the matches come from the same scores the scan used.
        JsonElement result = McpTestSupport.Structured(sectorZ);
        Assert.InRange(result.GetProperty("matchedValues").GetProperty("ZZZ").GetProperty("L0").GetProperty("left").GetDecimal(), 0.89m, 0.91m);
        Assert.False(result.TryGetProperty("warnings", out _));

        using var shown = await RunAsync(dispatcher, RelativeLeaf("Trailing P/E Percentile", "GreaterThan", 50), ""","includeMatchedValues":true""");
        JsonElement values = McpTestSupport.Structured(shown).GetProperty("matchedValues");
        Assert.InRange(values.GetProperty("AAPL").GetProperty("L0").GetProperty("left").GetDecimal(), 66.66m, 66.67m);
        Assert.Equal(100m, values.GetProperty("ZZZ").GetProperty("L0").GetProperty("left").GetDecimal());
    }

    [Fact]
    public async Task RelativeColumns_AreListedAsEvaluableColumns_AndNotAsUnavailable()
    {
        await SeedRelativeMetadataAsync();
        var dispatcher = await StartAsync();

        using var capabilities = (await McpTestSupport.CallAsync(dispatcher, "sa_get_capabilities", """{"includeScreenerCatalog":true,"indicatorTypeFilter":["SMA"]}"""))!;

        JsonElement screener = McpTestSupport.Structured(capabilities).GetProperty("screener");
        string[] columns = screener.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).ToArray();
        string[] unavailable = screener.TryGetProperty("unavailableColumns", out JsonElement list) ? list.EnumerateArray().Select(c => c.GetString()!).ToArray() : Array.Empty<string>();
        Assert.All(ScreenerCrossSectionalColumns.All, definition =>
        {
            Assert.Contains(definition.Name, columns);
            Assert.DoesNotContain(definition.Name, unavailable);
        });
        Assert.Contains(screener.GetProperty("columns").EnumerateArray(), c => c.GetProperty("name").GetString() == "Trailing P/E Percentile" && !c.TryGetProperty("isText", out _));
    }

    [Fact]
    public async Task RelativeColumns_AreRefusedAsSortKeys_WithAHintToTheMetricColumn()
    {
        await SeedRelativeMetadataAsync();
        var dispatcher = await StartAsync();

        using var refused = await McpTestSupport.CallAsync(dispatcher, "sa_run_screener", "{\"conditionTree\":" + HighClose + ",\"sortBy\":{\"column\":\"Trailing P/E Percentile\"}}");
        using var allowed = await McpTestSupport.CallAsync(dispatcher, "sa_run_screener", "{\"conditionTree\":" + HighClose + ",\"sortBy\":{\"column\":\"Trailing P/E\"},\"sortDirection\":\"Descending\"}");

        Assert.True(McpTestSupport.IsError(refused!));
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(refused!));
        Assert.Equal("sortBy.column", Param(refused!));
        string hint = McpTestSupport.Structured(refused!).GetProperty("hint").GetString()!;
        Assert.Contains("conditionTree", hint, StringComparison.Ordinal);
        Assert.Contains("\"Trailing P/E\"", hint, StringComparison.Ordinal);
        Assert.False(McpTestSupport.IsError(allowed!), "the metric column itself still sorts");
    }

    [Fact]
    public async Task RelativeColumns_AreRefusedWithAnAsOfDate_AnOffsetAndATimeFrame()
    {
        await SeedRelativeMetadataAsync();
        var dispatcher = await StartAsync();

        using var asOf = await RunAsync(dispatcher, RelativeLeaf("Trailing P/E Percentile", "GreaterThan", 50), ""","asOfDate":"2025-01-15" """);
        using var offset = await RunAsync(dispatcher, RelativeLeaf("Trailing P/E Percentile", "GreaterThan", 50, ""","offset":1"""));
        using var frame = await RunAsync(dispatcher, RelativeLeaf("Trailing P/E Percentile", "GreaterThan", 50, ""","timeFrame":"D1" """));

        Assert.True(McpTestSupport.IsError(asOf));
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(asOf));
        Assert.Equal("conditionTree.left.column", Param(asOf));
        Assert.True(McpTestSupport.IsError(offset));
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(offset));
        Assert.Equal("conditionTree.left.offset", Param(offset));
        Assert.True(McpTestSupport.IsError(frame));
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(frame));
        Assert.Equal("conditionTree.left.timeFrame", Param(frame));
    }

    [Fact]
    public async Task RelativeColumns_CombineWithOtherSides_InOneConditionTree()
    {
        await SeedRelativeMetadataAsync();
        var dispatcher = await StartAsync();

        using var response = await RunAsync(dispatcher, Group("And", HighClose, RelativeLeaf("Trailing P/E Percentile", "GreaterThan", 20)));

        // Close above 150 holds for 7203-T and MSFT only (see the fixture), and the percentile above 20 for MSFT, AAPL, ZZZ.
        Assert.Equal(new[] { "MSFT" }, Matched(response));
    }

    [Fact]
    public async Task FiledColumns_SupportAsOfDateFiscalOffsetSortByAndFiledDataGaps()
    {
        string fundDir = Path.Combine(_fixture.Root, "Fundamentals");
        Directory.CreateDirectory(fundDir);
        // Seed MSFT with 2 years and 7203-T with 1 year of Revenue relative to today so neither is stale (>550d); AAPL and ZZZ have no store (NoStore).
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        DateOnly msftOldEnd = today.AddDays(-425);
        DateOnly msftNewEnd = today.AddDays(-60);
        DateOnly toyotaEnd = today.AddDays(-400);
        DateOnly asOf = today.AddDays(-350);

        SeedFactsParquet(fundDir, "MSFT",
            ("TotalAssets", 1000m, msftOldEnd, msftOldEnd.AddDays(30)),
            ("Revenue", 300m, msftOldEnd, msftOldEnd.AddDays(30)),
            ("TotalAssets", 1200m, msftNewEnd, msftNewEnd.AddDays(30)),
            ("Revenue", 600m, msftNewEnd, msftNewEnd.AddDays(30)));
        SeedFactsParquet(fundDir, "7203-T",
            ("TotalAssets", 2000m, toyotaEnd, toyotaEnd.AddDays(30)),
            ("Revenue", 450m, toyotaEnd, toyotaEnd.AddDays(30)));

        // Re-seed daily bars covering asOfDate so historical scan has bars.
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, "MSFT", 700);
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, "7203-T", 700);

        var dispatcher = await StartAsync();

        // As of `asOf`: MSFT latest Revenue is 300 (msftNewEnd filing invisible!), 7203-T is 450, AAPL/ZZZ are NoStore.
        using var asOfResp = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_screener",
            $$$"""{"conditionTree":{"left":{"column":"Filed Revenue"},"comparison":"GreaterThan","right":200},"asOfDate":"{{{asOf:yyyy-MM-dd}}}","sortBy":{"column":"Filed Revenue"},"sortDirection":"Descending","includeMatchedValues":true}""");
        Assert.False(McpTestSupport.IsError(asOfResp!));
        JsonElement asOfJson = McpTestSupport.Structured(asOfResp!);
        Assert.Equal(new[] { "7203-T", "MSFT" }, Matched(asOfResp!));
        Assert.Equal(2, asOfJson.GetProperty("filedDataGaps").GetProperty("NoStore").GetInt32());

        // Without asOfDate: fiscalOffset=1 reads MSFT prior year (300) and gives MissingPriorYear for 7203-T.
        using var offsetResp = await McpTestSupport.CallAsync(
            dispatcher,
            "sa_run_screener",
            """{"conditionTree":{"left":{"column":"Filed Revenue","fiscalOffset":1},"comparison":"GreaterThan","right":200},"includeMatchedValues":true}""");
        Assert.False(McpTestSupport.IsError(offsetResp!));
        JsonElement offsetJson = McpTestSupport.Structured(offsetResp!);
        Assert.Equal(new[] { "MSFT" }, Matched(offsetResp!));
        Assert.Equal(1, offsetJson.GetProperty("filedDataGaps").GetProperty("MissingPriorYear").GetInt32());
        Assert.Equal(2, offsetJson.GetProperty("filedDataGaps").GetProperty("NoStore").GetInt32());

        // Refusals: fiscalOffset on non-filed column, bar offset != 0 on filed column, snapshot column with asOfDate
        using var badFiscal = await RunAsync(dispatcher, """{"left":{"column":"Trailing P/E","fiscalOffset":1},"comparison":"GreaterThan","right":5}""");
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(badFiscal));
        Assert.Equal("conditionTree.left.fiscalOffset", Param(badFiscal));

        using var badBarOffset = await RunAsync(dispatcher, """{"left":{"column":"Filed Revenue","offset":1},"comparison":"GreaterThan","right":5}""");
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(badBarOffset));
        Assert.Equal("conditionTree.left.offset", Param(badBarOffset));

        using var badSnapshot = await RunAsync(dispatcher, """{"left":{"column":"Trailing P/E"},"comparison":"GreaterThan","right":5}""", ""","asOfDate":"2025-07-01" """);
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(badSnapshot));
        Assert.Equal("conditionTree.left.column", Param(badSnapshot));

        // sa_get_capabilities with includeScreenerCatalog stays well within response size limits.
        using var caps = await McpTestSupport.CallAsync(dispatcher, "sa_get_capabilities", """{"includeIndicators":false,"includeScreenerCatalog":true}""");
        Assert.False(McpTestSupport.IsError(caps!));
        string capsText = McpTestSupport.Structured(caps!).GetRawText();
        Assert.True(Encoding.UTF8.GetByteCount(capsText) < 256 * 1024);
    }

    [Fact]
    public async Task FiledRelative_UsesBothFiscalYearsBeforeLimitingMatches_AndReportsSelectedValues()
    {
        string fundDir = Path.Combine(_fixture.Root, "Fundamentals");
        Directory.CreateDirectory(fundDir);
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        DateOnly end = today.AddDays(-65), prior = end.AddDays(-365);
        foreach ((string ticker, decimal latest, decimal old) in new[] { ("7203-T", 10m, 30m), ("AAPL", 20m, 10m), ("MSFT", 20m, 20m) })
        {
            SeedFactsParquet(fundDir, ticker,
                ("TotalAssets",1000m,end,today.AddDays(-1)),
                ("CurrentAssets",latest*10m,end,today.AddDays(-1)),
                ("CurrentLiabilities",10m,end,today.AddDays(-1)),
                ("TotalAssets",1000m,prior,prior.AddDays(45)),
                ("CurrentAssets",old*10m,prior,prior.AddDays(45)),
                ("CurrentLiabilities",10m,prior,prior.AddDays(45)));
            await _fixture.SeedMetadataAsync(ticker, TickerMetadata.Unknown with { Sector = "Technology" });
        }

        McpMessageDispatcher dispatcher = await StartAsync(("MarketDataSettings:FundamentalsDataPath", fundDir));
        const string v = "FiledCurrentRatioPercentile";
        string fy0 = RelativeLeaf(v,"GreaterThanOrEqual",0);
        string fy1 = RelativeLeaf(v,"GreaterThanOrEqual",0, ""","fiscalOffset":1""");
        const string include = ""","includeMatchedValues":true""";
        using var large = await RunAsync(dispatcher,Group("And",fy0,fy1),include);
        using var limited = await RunAsync(dispatcher,Group("And",fy0,fy1),include + ""","maxReturnedMatches":1""");
        using var reverse = await RunAsync(dispatcher,Group("And",fy1,fy0),include);
        Assert.False(McpTestSupport.IsError(large));
        Assert.Equal(new[] { "7203-T", "AAPL", "MSFT" }, Matched(large));
        Assert.Equal(Matched(large), Matched(reverse));
        Assert.Equal(new[] { "7203-T" }, Matched(limited));

        var expected = new Dictionary<string,(decimal FY0,decimal FY1)> { ["7203-T"]=(0m,100m), ["AAPL"]=(75m,0m), ["MSFT"]=(75m,50m) };
        foreach (var (ticker, scores) in expected)
        {
            Assert.Equal(scores.FY0, MatchedValue(large,ticker,"L0"));
            Assert.Equal(scores.FY1, MatchedValue(large,ticker,"L1"));
            Assert.Equal(scores.FY0, MatchedValue(reverse,ticker,"L1"));
            Assert.Equal(scores.FY1, MatchedValue(reverse,ticker,"L0"));
        }
        Assert.Equal(0m, MatchedValue(limited,"7203-T","L0"));
        Assert.Equal(100m, MatchedValue(limited,"7203-T","L1"));
        Assert.Equal(2, McpTestSupport.Structured(large).GetProperty("filedDataGaps").GetProperty("NoStore").GetInt32());

        using var exact = await RunAsync(dispatcher, Group("And",RelativeLeaf(v,"LessThan",1),RelativeLeaf(v,"GreaterThan",99, ""","fiscalOffset":1""")));
        Assert.Equal(new[] { "7203-T" }, Matched(exact));

        static decimal MatchedValue(JsonDocument doc,string ticker,string leaf) => McpTestSupport.Structured(doc)
            .GetProperty("matchedValues").GetProperty(ticker).GetProperty(leaf).GetProperty("left").GetDecimal();
    }

    [Fact]
    public async Task FiledRelative_PublicGuardsAndCatalogKeepSnapshotDistinctFromOriginalFiled()
    {
        var dispatcher = await StartAsync();
        const string v = "Filed Current Ratio Percentile";
        foreach (string invalidFiscal in new[] { "-1", "20", "1.5", "\"1\"" })
        {
            using var result = await RunAsync(dispatcher, RelativeLeaf(v,"GreaterThan",0,",\"fiscalOffset\":" + invalidFiscal));
            Assert.Equal("conditionTree.left.fiscalOffset", Param(result));
            Assert.Equal(ToolErrorCodes.InvalidArgument, Code(result));
        }
        foreach (int barOffset in new[] { -1, 1 })
        {
            using var result = await RunAsync(dispatcher, RelativeLeaf(v,"GreaterThan",0,",\"fiscalOffset\":1,\"offset\":" + barOffset));
            Assert.Equal("conditionTree.left.offset", Param(result));
            Assert.Equal(ToolErrorCodes.InvalidArgument, Code(result));
        }
        foreach (string valid in new[] { "", ""","fiscalOffset":0""", ""","fiscalOffset":1""", ""","fiscalOffset":19""" })
        {
            using var current = await RunAsync(dispatcher, RelativeLeaf(v,"GreaterThan",0,valid));
            Assert.False(McpTestSupport.IsError(current));
        }
        using var asOf = await RunAsync(dispatcher, RelativeLeaf(v,"GreaterThan",0), ""","asOfDate":"2025-01-15" """);
        using var sort = await RunAsync(dispatcher, HighClose, ""","sortBy":{"column":"Filed Current Ratio Percentile","fiscalOffset":0}""");
        Assert.Equal("conditionTree.left.column", Param(asOf)); Assert.Equal(ToolErrorCodes.InvalidArgument, Code(asOf));
        Assert.Equal("sortBy.column", Param(sort)); Assert.Equal(ToolErrorCodes.InvalidArgument, Code(sort));
        using var explicitCatalog = (await McpTestSupport.CallAsync(dispatcher, "sa_get_capabilities", """{"includeIndicators":false,"includeScreenerCatalog":true}"""))!;
        var columns = McpTestSupport.Structured(explicitCatalog).GetProperty("screener").GetProperty("columns").EnumerateArray();
        var name = columns.Single(x => x.GetProperty("name").GetString() == v);
        Assert.Equal("currentContext", name.GetProperty("temporalKind").GetString());
        Assert.False(name.GetProperty("supportsAsOfDate").GetBoolean());
    }

    [Theory]
    [InlineData("Filed Current Ratio Percentile")]
    [InlineData("FiledCurrentRatioPercentile")]
    public async Task FiledRelative_ExplicitSingleScanOnly_OtherBinderConsumersDoNotAdmitIt(string name)
    {
        var dispatcher = await StartAsync();
        string tree = RelativeLeaf(name, "GreaterThanOrEqual", 0);
        using var filter = (await McpTestSupport.CallAsync(dispatcher, "sa_filter_tickers",
            "{\"screener\":{\"conditionTree\":" + tree + "}}"))!;
        using var build = (await McpTestSupport.CallAsync(dispatcher, "sa_build_template",
            $$"""{"templateType":"screener","name":"No new template column","conditionTree":{{tree}}}"""))!;
        using var validate = (await McpTestSupport.CallAsync(dispatcher, "sa_validate_condition_tree",
            $$"""{"kind":"screener","conditionTree":{{tree}}}"""))!;

        Assert.Equal("screener.conditionTree.left.column", Param(filter));
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(filter));
        Assert.Contains("Unknown column", McpTestSupport.Structured(filter).GetProperty("message").GetString());
        Assert.Equal("conditionTree.left.column", Param(build));
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(build));
        JsonElement validation = McpTestSupport.Structured(validate);
        Assert.False(validation.GetProperty("valid").GetBoolean());
        Assert.Equal("conditionTree.left.column", validation.GetProperty("error").GetProperty("path").GetString());

        using var accepted = await RunAsync(dispatcher, tree);
        Assert.False(McpTestSupport.IsError(accepted));
    }

    [Fact]
    public async Task FiledRelative_DoesNotAdmitAHandwrittenTemplate()
    {
        string directory = Path.Combine(_fixture.Root, "ScreenerTemplates");
        Directory.CreateDirectory(directory);
        var template = new ScreenerIndicatorTemplate { Id = Guid.NewGuid(), Name = "Isolated boundary" };
        template.SetEntries([new ScreenerIndicatorEntry
        {
            LeftHand = new ScreenerIndicatorSideConfig
            {
                CategoryType = ScreenerItemCategoryType.Column,
                OutputName = "FiledCurrentRatioPercentile",
            },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 0m,
            IsEnabled = true,
        }]);
        File.WriteAllText(Path.Combine(directory, $"{template.Id}.json"),
            JsonSerializer.Serialize(template, FileReadOnlyTemplateSource.CreateJsonOptions()));
        var runtime = McpServerComposition.Create(Configuration(), new LogSink(new StringWriter()), templatesDirectory: directory);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using var result = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_run_screener",
            $$"""{"templateId":"{{template.Id}}"}"""))!;
        Assert.Equal("entries[0].leftHand", Param(result));
        Assert.Equal(ToolErrorCodes.InvalidArgument, Code(result));
        Assert.Contains("Unknown column", McpTestSupport.Structured(result).GetProperty("message").GetString());
    }

    private static void SeedFactsParquet(string fundamentalsDir, string symbol, params (string Item, decimal Value, DateOnly PeriodEnd, DateOnly FiledDate)[] rows)
    {
        string path = Path.Combine(fundamentalsDir, $"{symbol}.facts.parquet");
        string escaped = ParquetMarketDataProvider.FormatDuckDbPath(path);
        var values = rows.Select(r =>
            FormattableString.Invariant(
                $"(CAST(1 AS INTEGER), CAST(1 AS INTEGER), '{symbol}', '{r.Item}', DATE '{r.PeriodEnd.AddDays(-364):yyyy-MM-dd}', DATE '{r.PeriodEnd:yyyy-MM-dd}', DATE '{r.PeriodEnd:yyyy-MM-dd}', CAST({r.Value} AS DECIMAL(28, 4)), 'USD', 'Consolidated', 'USGAAP', 'EDGAR', 'DOC-{r.PeriodEnd:yyyyMMdd}', '10-K', 'us-gaap:{r.Item}', DATE '{r.FiledDate:yyyy-MM-dd}', TIMESTAMP '2026-07-01 00:00:00')"));

        using var conn = new DuckDB.NET.Data.DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            COPY (
                SELECT * FROM (VALUES
                    {string.Join(",\n                    ", values)}
                ) AS t(schema_version, mapping_version, symbol, item, period_start, period_end, split_basis_date, value, unit, consolidation, standard, source, doc_id, form, element, filed_date, ingested_at)
            ) TO '{escaped}' (FORMAT PARQUET)
            """;
        cmd.ExecuteNonQuery();
    }
}
