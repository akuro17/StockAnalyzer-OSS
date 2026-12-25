using System.Globalization;
using System.Collections.Immutable;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Two-symbol indicators in the backtest tools, through the real composition. PRIM and PEER have a bar on 60 consecutive days from 2024-01-01 and their
/// close alternates up and down; COMP has the same days except the ones a test leaves out; EMPTY is in the ticker list but has no daily file.
/// </summary>
public sealed class BacktestTwoSymbolToolTests : IDisposable
{
    private const int Days = 60;
    private const string MissingPrefix = "Comparison data missing:";
    private const string Exit = """{"left":{"price":"Close"},"comparison":"LessThan","right":{"price":"Close","offset":1}}""";
    private const string LevelRanges = """[{"name":"level","start":0,"end":1,"step":1}]""";

    private const string GeneratorWindows = """{"generator":{"mode":"Rolling","inSampleBars":20,"outOfSampleBars":10,"stepBars":10}}""";

    private static readonly DateOnly FirstDay = new(2024, 1, 1);

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(1, "PRIM", "PEER", "COMP", "EMPTY", "C2", "C3", "C4", "C5");
    private readonly List<McpServerRuntime> _runtimes = new();

    public BacktestTwoSymbolToolTests()
    {
        Seed("PRIM", 100m);
        Seed("PEER", 200m);
        Seed("COMP", 50m);
        File.Delete(Path.Combine(_fixture.DailyDirectory, "EMPTY.parquet"));
    }

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
    }

    private void Seed(string symbol, decimal level, params int[] missingDays)
    {
        List<(DateTime Date, decimal Close)> bars = Enumerable.Range(0, Days)
            .Where(i => !missingDays.Contains(i))
            .Select(i => (FirstDay.AddDays(i).ToDateTime(TimeOnly.MinValue), level + (i % 2 * 2m) + (i * 0.1m)))
            .ToList();
        File.Delete(Path.Combine(_fixture.DailyDirectory, $"{symbol}.parquet"));
        ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.DailyDirectory, symbol, bars);
    }

    private async Task<McpMessageDispatcher> StartAsync(params (string Limit, string Value)[] limits)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(_fixture))
            .AddInMemoryCollection(limits.Select(l => new KeyValuePair<string, string?>($"AiIntegration:{l.Limit}", l.Value)))
            .Build();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private async Task<JsonElement> OkAsync(string tool, string arguments)
    {
        using JsonDocument response = (await McpTestSupport.CallAsync(await StartAsync(), tool, arguments))!;
        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
        return McpTestSupport.Structured(response).Clone();
    }

    private async Task<JsonElement> ErrorAsync(string tool, string arguments)
    {
        using JsonDocument response = (await McpTestSupport.CallAsync(await StartAsync(), tool, arguments))!;
        Assert.True(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
        return McpTestSupport.Structured(response).Clone();
    }

    private static string Day(int offset) => FirstDay.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>How the events of sa_extract_signal_events name the bar of a day.</summary>
    private static string EventOn(int offset) => $"\"timestamp\":\"{Day(offset)}T";

    private static string PairRatio(string symbol, string right = "0")
        => $$$"""{"left":{"indicator":"PairRatio","parameters":{"ComparisonSymbol":"{{{symbol}}}"}},"comparison":"GreaterThan","right":{{{right}}}}""";

    private static string Conditions(string entry) => $$$"""{"entryLong":{{{entry}}},"exitLong":{{{Exit}}}}""";

    private static string Period(int from, int to) => $"\"startDate\":\"{Day(from)}\",\"endDate\":\"{Day(to)}\"";

    private static string RunArgs(string conditions, string extra = "")
        => $$"""{"symbol":"PRIM","conditions":{{conditions}},{{Period(20, 29)}}{{extra}}}""";

    private static string OptimizeArgs(string extra)
        => $$"""{"symbol":"PRIM","conditions":{{Conditions(PairRatio("COMP", """{"$param":"level"}"""))}},"parameterRanges":{{LevelRanges}},"objective":"totalPnL",{{Period(20, 29)}},"outOfSampleStartDate":"{{Day(25)}}"{{extra}}}""";

    private static string[] MissingSentences(JsonElement result, string list = "warnings")
        => result.GetProperty(list).EnumerateArray().Select(w => w.GetString()!).Where(w => w.StartsWith(MissingPrefix, StringComparison.Ordinal)).ToArray();

    // PRIM trades every other day and COMP every day, so as many bars of COMP as of PRIM reach back only half as far.
    [Fact]
    public async Task AComparisonSymbolThatTradesOnMoreDaysCoversEveryBar_WhateverTheBarLimitOfARequest()
    {
        Seed("PRIM", 100m, Enumerable.Range(0, Days).Where(i => i % 2 == 1).ToArray());
        McpMessageDispatcher dispatcher = await StartAsync(
            ("MaxCandlesPerRequest", "30"), ("DefaultCandleCount", "30"), ("MaxOutputTailBars", "30"), ("DefaultOutputTailBars", "30"));

        using JsonDocument response = (await McpTestSupport.CallAsync(
            dispatcher, "sa_extract_signal_events", $$"""{"symbol":"PRIM","timeFrame":"D1","condition":{{PairRatio("COMP")}},"eventMode":"EveryTrueBar"}"""))!;

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).GetRawText());
        Assert.DoesNotContain(MissingPrefix, McpTestSupport.Structured(response).GetRawText(), StringComparison.Ordinal);
        Assert.Contains(EventOn(0), McpTestSupport.Structured(response).GetProperty("events").GetRawText(), StringComparison.Ordinal);
    }

    // ---- one backtest -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASingleBacktestRunsAndReportsTheMissingBarsInItsEngineWarnings()
    {
        Seed("COMP", 50m, 24, 25);

        JsonElement result = await OkAsync("sa_run_backtest", RunArgs(Conditions(PairRatio("COMP"))));

        Assert.True(result.GetProperty("report").GetProperty("totalTrades").GetInt32() > 0);
        Assert.Contains($"{MissingPrefix} COMP has no daily bar on 2 of 10 evaluation bars", result.GetProperty("engineWarnings").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACorrelationWithoutAComparisonSymbolStillRuns()
    {
        await OkAsync("sa_run_backtest", RunArgs(Conditions("""{"left":{"indicator":"Correlation","parameters":{"Period":5}},"comparison":"GreaterThan","right":-2}""")));
    }

    [Fact]
    public async Task ATwoSymbolIndicatorThatNeedsAComparisonSymbolIsRefusedWithoutOne()
    {
        JsonElement error = await ErrorAsync("sa_run_backtest", RunArgs(Conditions("""{"left":{"indicator":"PairRatio"},"comparison":"GreaterThan","right":0}""")));

        Assert.Equal(ToolErrorCodes.InvalidArgument, error.GetProperty("code").GetString());
        Assert.EndsWith(".parameters.ComparisonSymbol", error.GetProperty("param").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnknownComparisonSymbolIsNotFound()
    {
        JsonElement error = await ErrorAsync("sa_run_backtest", RunArgs(Conditions(PairRatio("NOPE"))));

        Assert.Equal(ToolErrorCodes.SymbolNotFound, error.GetProperty("code").GetString());
    }

    [Fact]
    public async Task MoreComparisonSymbolsThanTheLimitAreRefused()
    {
        string entry = $$$"""{"operator":"And","children":[{{{string.Join(",", new[] { "COMP", "C2", "C3", "C4", "C5" }.Select(s => PairRatio(s)))}}}]}""";

        JsonElement error = await ErrorAsync("sa_run_backtest", RunArgs(Conditions(entry)));

        Assert.Equal(ToolErrorCodes.LimitExceeded, error.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("COMP")]
    [InlineData("C2")]
    public async Task MixedPeriodSignals_KeepDailyWindowWhenComparisonExtendsPastEnd(string periodSymbol)
    {
        // The old D1 query reads the latest ComparisonHistoryBars. Its first week drops out,
        // while the end-cut period query must retain the one day in that week.
        var comparison = Enumerable.Range(0, StockAnalyzer.McpServer.Limits.McpLimitsContract.ComparisonHistoryBars + 7)
            .Where(i => i == 0 || i >= 7)
            .Select(i => (FirstDay.AddDays(i).ToDateTime(TimeOnly.MinValue), i == 0 ? 25m : 50m))
            .ToArray();
        foreach (string name in new[] { "COMP", periodSymbol }.Distinct())
        {
            File.Delete(Path.Combine(_fixture.DailyDirectory, $"{name}.parquet"));
            ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.DailyDirectory, name, comparison);
        }

        string Args(string condition) => $$"""{"symbol":"PRIM","timeFrame":"D1","condition":{{condition}},"eventMode":"EveryTrueBar","includeBooleanSeries":true,"compactRows":false}""";
        string dailyCondition = PairRatio("COMP");
        string weeklyCondition = Weekly(PairRatio(periodSymbol));
        string mixedCondition = $$$"""{"operator":"Or","children":[{{{dailyCondition}}},{{{weeklyCondition}}}]}""";
        JsonElement daily = await OkAsync("sa_extract_signal_events", Args(dailyCondition));
        JsonElement period = await OkAsync("sa_extract_signal_events", Args(weeklyCondition));
        JsonElement mixed = await OkAsync("sa_extract_signal_events", Args(mixedCondition));

        string warning = $"{MissingPrefix} COMP has no daily bar on 7 of {Days} evaluation bars.";
        Assert.Equal(new[] { warning }, MissingSentences(daily));
        Assert.Equal(new[] { warning }, MissingSentences(mixed));
        Assert.Equal(daily.GetProperty("booleanSeries").GetRawText(), mixed.GetProperty("booleanSeries").GetRawText());
        Assert.Equal(period.GetProperty("periodComparisonCoverage").GetRawText(), mixed.GetProperty("periodComparisonCoverage").GetRawText());
        var coverage = Assert.Single(mixed.GetProperty("periodComparisonCoverage").EnumerateArray());
        Assert.Equal(0L, coverage.GetProperty("missingPeriods").GetInt64());
        Assert.Equal(8L, coverage.GetProperty("evaluationPeriods").GetInt64());
        var dailyValues = daily.GetProperty("events").EnumerateArray().ToArray();
        var mixedValues = mixed.GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal(Days - 7, mixedValues.Length);
        Assert.Equal(dailyValues.Length, mixedValues.Length);
        for (int i = 0; i < mixedValues.Length; i++)
        {
            Assert.Equal(dailyValues[i].GetProperty("barIndex").GetInt32(), mixedValues[i].GetProperty("barIndex").GetInt32());
            Assert.Equal(dailyValues[i].GetProperty("comparisons")[0].GetProperty("left").GetDecimal(),
                mixedValues[i].GetProperty("comparisons")[0].GetProperty("left").GetDecimal());
        }
        Assert.Equal(7, mixedValues[0].GetProperty("barIndex").GetInt32());
        Assert.Equal(102.7m / 50m, mixedValues[0].GetProperty("comparisons")[0].GetProperty("left").GetDecimal());
        Assert.Equal(100.6m / 25m, mixedValues[0].GetProperty("comparisons")[1].GetProperty("left").GetDecimal());
    }

    [Theory]
    [InlineData("W1", false)]
    [InlineData("MN1", false)]
    [InlineData("MN1", true)]
    public async Task PeriodPrimaryRefusesTwoSymbolIndicatorRegardlessOfEnd(string frame, bool explicitEnd)
    {
        string date = explicitEnd ? $",\"endDate\":\"{Day(29)}\"" : "";
        JsonElement backtestError = await ErrorAsync("sa_run_backtest", $$"""{"symbol":"PRIM","timeFrame":"{{frame}}","conditions":{{Conditions(PairRatio("COMP"))}}{{date}}}""");
        Assert.Equal(ToolErrorCodes.UnsupportedTimeFrame, backtestError.GetProperty("code").GetString());
        JsonElement signalsError = await ErrorAsync("sa_extract_signal_events", $$"""{"symbol":"PRIM","timeFrame":"{{frame}}","condition":{{PairRatio("COMP")}}{{date}}}""");
        Assert.Equal(ToolErrorCodes.UnsupportedTimeFrame, signalsError.GetProperty("code").GetString());
    }

    [Fact]
    public async Task AWeeklyRunRefusesATwoSymbolIndicator()
    {
        JsonElement error = await ErrorAsync("sa_run_backtest", RunArgs(Conditions(PairRatio("COMP")), ",\"timeFrame\":\"W1\""));

        Assert.Equal(ToolErrorCodes.UnsupportedTimeFrame, error.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("sa_run_backtest")]
    [InlineData("sa_run_portfolio_backtest")]
    [InlineData("sa_optimize_backtest")]
    [InlineData("sa_run_walk_forward_analysis")]
    [InlineData("sa_extract_signal_events")]
    public async Task AComparisonSymbolWithoutStoredBarsIsAnErrorInEveryTool(string tool)
    {
        string arguments = tool switch
        {
            "sa_run_backtest" => RunArgs(Conditions(PairRatio("EMPTY"))),
            "sa_run_portfolio_backtest" => $$"""{"symbols":["PRIM","PEER"],"conditions":{{Conditions(PairRatio("EMPTY"))}},{{Period(20, 29)}}}""",
            "sa_optimize_backtest" => OptimizeArgs(string.Empty).Replace("\"COMP\"", "\"EMPTY\"", StringComparison.Ordinal),
            "sa_run_walk_forward_analysis" => $$"""{"symbol":"PRIM","conditions":{{Conditions(PairRatio("EMPTY", """{"$param":"level"}"""))}},"parameterRanges":{{LevelRanges}},"objective":"totalPnL","windows":{{GeneratorWindows}}}""",
            _ => $$"""{"symbol":"PRIM","timeFrame":"D1","condition":{{PairRatio("EMPTY")}},{{Period(20, 29)}}}""",
        };

        JsonElement error = await ErrorAsync(tool, arguments);

        Assert.Equal(ToolErrorCodes.InsufficientMarketData, error.GetProperty("code").GetString());
        Assert.Contains("EMPTY", error.GetRawText(), StringComparison.Ordinal);
    }

    // ---- one sentence per comparison symbol in the tools that run several backtests ------------------------------------------------------

    [Fact]
    public async Task OptimizeAddsTheInSampleAndOutOfSampleCountsWithoutCountingABarTwice()
    {
        // In-sample is days 20..24, out-of-sample 25..29: one missing bar on each side of the boundary.
        Seed("COMP", 50m, 24, 25);

        JsonElement result = await OkAsync("sa_optimize_backtest", OptimizeArgs(",\"minTrades\":0"));

        Assert.NotEmpty(result.GetProperty("ranking").EnumerateArray());
        Assert.Equal(new[] { $"{MissingPrefix} COMP has no daily bar on 2 of 10 evaluation bars." }, MissingSentences(result));
    }

    [Fact]
    public async Task OptimizeWithoutARankedCombinationStillStatesTheInSampleCounts()
    {
        Seed("COMP", 50m, 24, 25);

        JsonElement result = await OkAsync("sa_optimize_backtest", OptimizeArgs(",\"minTrades\":1000"));

        Assert.Empty(result.GetProperty("ranking").EnumerateArray());
        Assert.Equal(new[] { $"{MissingPrefix} COMP has no daily bar on 1 of 5 evaluation bars." }, MissingSentences(result));
    }

    [Fact]
    public async Task OptimizeSaysNothingWhenNoComparisonBarIsMissing()
    {
        JsonElement result = await OkAsync("sa_optimize_backtest", OptimizeArgs(",\"minTrades\":0"));

        Assert.Empty(MissingSentences(result));
    }

    [Fact]
    public async Task WalkForwardCountsEveryWindowThatEvaluatedAnInSampleBar()
    {
        // Window 1 has no comparison bar in its whole in-sample part, so it never trades; window 2 has no out-of-sample bar; window 3 lies before the history.
        Seed("COMP", 50m, Enumerable.Range(20, 10).ToArray());
        static string Window(int isFrom, int isTo, int oosFrom, int oosTo)
            => $$"""{"inSampleStart":"{{Day(isFrom)}}","inSampleEnd":"{{Day(isTo)}}","outOfSampleStart":"{{Day(oosFrom)}}","outOfSampleEnd":"{{Day(oosTo)}}"}""";
        string windows = $"[{Window(0, 9, 10, 14)},{Window(20, 29, 30, 34)},{Window(45, 59, 70, 75)},{Window(-30, -21, -20, -11)}]";

        JsonElement result = await OkAsync("sa_run_walk_forward_analysis",
            $$$"""{"symbol":"PRIM","conditions":{{{Conditions(PairRatio("COMP", """{"$param":"level"}"""))}}},"parameterRanges":{{{LevelRanges}}},"objective":"totalPnL","minInSampleTrades":1,"windows":{"list":{{{windows}}}}}""");

        Assert.Equal(
            new[] { "Evaluated", "NoInSampleTrades", "NoOutOfSampleBars", "NoInSampleBars" },
            result.GetProperty("windows").EnumerateArray().Select(w => w.GetProperty("status").GetString()));
        Assert.Equal(new[] { $"{MissingPrefix} COMP has no daily bar on some evaluation bars of 1 of 3 windows (max 10 of 10 bars)." }, MissingSentences(result));
    }

    [Fact]
    public async Task APortfolioStatesHowManyOfItsSymbolsMissAComparisonBar()
    {
        Seed("COMP", 50m, 24, 25);

        JsonElement result = await OkAsync("sa_run_portfolio_backtest", $$"""{"symbols":["PRIM","PEER"],"conditions":{{Conditions(PairRatio("COMP"))}},{{Period(20, 29)}}}""");

        Assert.Equal(new[] { $"{MissingPrefix} COMP has no daily bar on some evaluation bars of 2 of 2 symbols (max 2 of 10 bars)." }, MissingSentences(result, "notes"));
    }

    [Fact]
    public async Task PeriodCondition_GuiEditorAndMcpProduceIdenticalValuesOnAllDates()
    {
        SeedWeekly();
        Seed("COMP", 50m, Enumerable.Range(14, 7).ToArray());
        var vm = new BacktestIndicatorSelectionViewModel(new ScreenerCatalogProvider(), NullLocalizationService.Instance, IndicatorFactory.Default);
        vm.SelectedCatalogItem = vm.FilteredItems.First(i => i.IndicatorType == IndicatorType.PairRatio);
        ((ICrossTickerParameter)vm.LeftConditionSettings!.ParameterObject!).ComparisonSymbol = "COMP";
        vm.LeftConditionFrame = vm.AvailableConditionFrames.Single(f => f.Value == TimeFrame.W1);
        vm.ConditionRightNumericValue = 1.8m;
        vm.AddEntryConditionCommand.Execute(null);
        var node = vm.ConditionTree.Build().EntryLong;
        var (requests, map) = ConditionSeriesEvaluator.BuildIndicatorRequests(node);
        CandleData Bar(int day, decimal close) => new(FirstDay.AddDays(day).ToDateTime(TimeOnly.MinValue,DateTimeKind.Utc),
            close-0.2m, close+0.5m, close-0.5m, close, 1000);
        var daily = Enumerable.Range(0, Days).Select(i=>Bar(i,100m+i%2*2m+i*0.1m)).ToImmutableArray();
        // Use the last D1 close of each week, exactly as the read-only gateway materializes its A input.
        var weekly = daily.Chunk(7).Select(days => Bar((days[0].Timestamp - daily[0].Timestamp).Days, days[^1].Close)).ToImmutableArray();
        var comp = Enumerable.Range(0,Days).Where(i=>i<14 || i>=21).Select(i=>Bar(i,50m+i%2*2m+i*0.1m)).ToImmutableArray();
        var data = new BacktestComparisonData(new Dictionary<string,ImmutableArray<CandleData>>{["COMP"]=comp},30);
        var series = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default,daily,TimeFrame.D1,requests,
            new Dictionary<TimeFrame,IReadOnlyList<CandleData>>{[TimeFrame.W1]=weekly},comparisonData:data);
        var expected = ConditionSeriesEvaluator.EvaluateSeries(node,map,series,0,Days);
        Assert.Contains(true,expected);
        Assert.Contains(false,expected);
        var result = await OkAsync("sa_extract_signal_events", Weekly($$"""{"symbol":"PRIM","timeFrame":"D1","condition":{{PairRatio("COMP","1.8")}},"eventMode":"EveryTrueBar","includeBooleanSeries":true,"compactRows":false}"""));
        Assert.Equal(expected,result.GetProperty("booleanSeries").GetProperty("values").EnumerateArray().Select(x=>x.GetBoolean()));
        foreach (var ev in result.GetProperty("events").EnumerateArray())
            Assert.Equal(series.ValueAt(requests[0].Key,ev.GetProperty("barIndex").GetInt32()),
                ev.GetProperty("comparisons")[0].GetProperty("left").GetDecimal());
    }

    [Fact]
    public void SweepUnit_UnionsVariantKeysButDifferentSamplesAddTheirCounts()
    {
        static SweepRun Run(params (int Key,bool Missing)[] keys) => new(null,false,5, PeriodEvidence:
            ImmutableArray.Create(new PeriodComparisonEvidence("SPY",TimeFrame.W1,keys.ToImmutableDictionary(x=>x.Key,x=>x.Missing))));
        var x = Run((1,true),(2,false));
        var y = Run((2,false),(3,true));
        var first = BacktestComparisonSupport.SweepUnit(new[]{x,x,y});
        var second = BacktestComparisonSupport.SweepUnit(new[]{x});
        Assert.Equal(new BacktestPeriodComparisonCoverage("SPY",TimeFrame.W1,3,5),Assert.Single(BacktestComparisonSupport.SumPeriodUnits(new[]{first,second})));
        Assert.Throws<InvalidOperationException>(()=>BacktestComparisonSupport.SweepUnit(new[]{x,Run((1,false))}).ToArray());
    }

    private void SeedWeekly()
    {
        foreach (var symbol in new[] { "PRIM", "PEER" })
            ParquetFixtureBuilder.SeedDailyOhlcvFromDatedCloses(_fixture.Settings.WeeklyDataPath!, symbol,
                Enumerable.Range(0, 9).Select(i => (FirstDay.AddDays(7 * i).ToDateTime(TimeOnly.MinValue), 100m + i)).ToArray());
    }

    private static string Weekly(string json) => json.Replace("\"indicator\":\"PairRatio\"", "\"frame\":\"W1\",\"indicator\":\"PairRatio\"", StringComparison.Ordinal);

    [Theory]
    [InlineData("sa_run_backtest", 1, 1)]
    [InlineData("sa_extract_signal_events", 1, 1)]
    [InlineData("sa_run_portfolio_backtest", 2, 2)]
    [InlineData("sa_optimize_backtest", 2, 4)]
    [InlineData("sa_run_walk_forward_analysis", 2, 4)]
    public async Task PeriodCoverage_FivePublicTools_HaveTheSameOrderedWireContract(string tool, long missing, long evaluated)
    {
        SeedWeekly();
        Seed("COMP", 50m, Enumerable.Range(14, 7).ToArray());
        string conditions = Conditions(PairRatio("COMP"));
        string compact = ",\"compactReport\":true";
        string args = tool switch
        {
            "sa_run_backtest" => $$"""{"symbol":"PRIM","conditions":{{conditions}},{{Period(21, 25)}},"compactRows":true,"tradesOffset":2}""",
            "sa_extract_signal_events" => $$"""{"symbol":"PRIM","timeFrame":"D1","condition":{{PairRatio("COMP")}},{{Period(21, 25)}},"compactRows":true,"maxEvents":1}""",
            "sa_run_portfolio_backtest" => $$"""{"symbols":["PRIM","PEER"],"conditions":{{conditions}},{{Period(21, 25)}},"compactReport":true}""",
            "sa_optimize_backtest" => OptimizeArgs(",\"minTrades\":0" + compact),
            _ => $$$"""{"symbol":"PRIM","conditions":{{{Conditions(PairRatio("COMP", """{"$param":"level"}"""))}}},"parameterRanges":{{{LevelRanges}}},"objective":"totalPnL","minInSampleTrades":0,"windows":{"list":[{"inSampleStart":"2024-01-21","inSampleEnd":"2024-01-25","outOfSampleStart":"2024-01-26","outOfSampleEnd":"2024-01-30"}]}}""",
        };
        JsonElement result = await OkAsync(tool, Weekly(args));
        var row = Assert.Single(result.GetProperty("periodComparisonCoverage").EnumerateArray());
        Assert.Equal(new[] { "symbol", "frame", "missingPeriods", "evaluationPeriods" }, row.EnumerateObject().Select(p => p.Name));
        Assert.Equal("COMP", row.GetProperty("symbol").GetString());
        Assert.Equal("W1", row.GetProperty("frame").GetString());
        Assert.Equal(missing, row.GetProperty("missingPeriods").GetInt64());
        Assert.Equal(evaluated, row.GetProperty("evaluationPeriods").GetInt64());
        Assert.Equal(new[] { $"Comparison data missing: COMP (W1) has no comparison bar in {missing} of {evaluated} evaluated periods." },
            MissingSentences(result));
    }

    [Theory]
    [InlineData(0, 4, 0)]
    [InlineData(7, 11, 1)]
    public async Task PeriodCoverage_ZeroSelectableAndFullyCoveredAreNotOmitted(int from, int to, long periods)
    {
        SeedWeekly();
        var args = $$"""{"symbol":"PRIM","conditions":{{Conditions(PairRatio("COMP"))}},{{Period(from, to)}}}""";
        var run = await OkAsync("sa_run_backtest", Weekly(args));
        var row = Assert.Single(run.GetProperty("periodComparisonCoverage").EnumerateArray());
        Assert.Equal(periods, row.GetProperty("evaluationPeriods").GetInt64());
        Assert.Equal(0, row.GetProperty("missingPeriods").GetInt64());
        var daily = await OkAsync("sa_run_backtest", args);
        Assert.False(daily.TryGetProperty("periodComparisonCoverage", out _));
    }

    // ---- the tools that read conditions without running a backtest ----------------------------------------------------------------------

    [Fact]
    public async Task SignalEventsAreFalseWhereTheComparisonBarIsMissingAndSayHowOften()
    {
        Seed("COMP", 50m, 24, 25);

        JsonElement result = await OkAsync("sa_extract_signal_events", $$"""{"symbol":"PRIM","timeFrame":"D1","condition":{{PairRatio("COMP")}},{{Period(20, 29)}},"eventMode":"EveryTrueBar"}""");

        Assert.Equal(new[] { $"{MissingPrefix} COMP has no daily bar on 2 of 10 evaluation bars." }, MissingSentences(result));
        Assert.Contains(EventOn(23), result.GetProperty("events").GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(EventOn(24), result.GetProperty("events").GetRawText(), StringComparison.Ordinal);
        Assert.Contains(Day(23), result.GetProperty("events").GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("COMP", true)]
    [InlineData("NOPE", false)]
    public async Task ValidatingBacktestConditionsChecksTheComparisonSymbol(string symbol, bool valid)
    {
        JsonElement result = await OkAsync("sa_validate_condition_tree", $$"""{"kind":"backtest","conditions":{{Conditions(PairRatio(symbol))}}}""");

        Assert.Equal(valid, result.GetProperty("valid").GetBoolean());
    }
}
