using System.Globalization;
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
