using System.Text.Json;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Run 3 of the backtest edge-verification plan: LOW_TRADE_COUNT (one message per call, 1 up to 29 closed trades), STOP_LOSS_NEVER_EXITED and
/// OPEN_POSITION_AT_END. The stored MSFT closes swing as a sine wave (<see cref="BacktestDiagnosticsTestHost"/>), so a rising half-cycle (bars 28-47, 66-84, ...)
/// opens a position that the first falling close closes: a full-period run has about 9 trades, far under the limit.
/// </summary>
public sealed class BacktestTradeCountAdvisoryTests : IDisposable
{
    private const string LowTradeCount = "LOW_TRADE_COUNT:";
    private const string OpenPositionAtEnd = "OPEN_POSITION_AT_END:";
    private const string StopLossNeverExited = "STOP_LOSS_NEVER_EXITED:";
    private const string Entry = BacktestDiagnosticsTestHost.Entry;
    private const string ParamExit = """{"left":{"price":"Close"},"comparison":"LessThan","right":{"price":"Close","offset":{"$param":"k"}}}""";
    private const string ParamConditions = $$"""{"entryLong":{{Entry}},"exitLong":{{ParamExit}}}""";
    private const string OneRange = """[{"name":"k","start":1,"end":1,"step":1}]""";
    private const string Sma = """{"indicator":"SMA","parameters":{"Period":{"$param":"period"}}}""";
    private const string SmaConditions = "{\"entryLong\":{\"left\":{\"price\":\"Close\"},\"comparison\":\"GreaterThan\",\"right\":" + Sma + "},\"exitLong\":{\"left\":{\"price\":\"Close\"},\"comparison\":\"LessThan\",\"right\":" + Sma + "}}";
    private static readonly McpLimits Limits = new();

    private readonly BacktestDiagnosticsTestHost _host = new();

    public void Dispose() => _host.Dispose();

    private static string[] WarningsOf(JsonElement result)
        => result.TryGetProperty("warnings", out JsonElement warnings) ? warnings.EnumerateArray().Select(w => w.GetString()!).ToArray() : Array.Empty<string>();

    private static int Count(string[] warnings, string prefix) => warnings.Count(w => w.StartsWith(prefix, StringComparison.Ordinal));

    private async Task<JsonElement> RunAsync(string conditions, string extra)
    {
        McpMessageDispatcher dispatcher = await _host.StartAsync();
        return BacktestDiagnosticsTestHost.Result((await McpTestSupport.CallAsync(dispatcher, "sa_run_backtest", $$"""{"symbol":"MSFT","conditions":{{conditions}}{{extra}}}"""))!);
    }

    private async Task<JsonElement> SweepAsync(string tool, string arguments)
    {
        McpMessageDispatcher dispatcher = await _host.StartAsync();
        return BacktestDiagnosticsTestHost.Result((await McpTestSupport.CallAsync(dispatcher, tool, arguments))!);
    }

    // ---- boundaries of the advisory functions ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(29, true)]
    [InlineData(30, false)]
    [InlineData(31, false)]
    public void ASingleRunWarnsFromOneUpToTheLimitMinusOneTrades(int trades, bool fires)
    {
        string? warning = BacktestAdvisory.ForSingleTradeCount(trades, Limits);

        Assert.Equal(fires, warning is not null);
        if (fires)
        {
            Assert.StartsWith(LowTradeCount, warning, StringComparison.Ordinal);
            Assert.Contains($"Only {trades} closed trade(s)", warning, StringComparison.Ordinal);
            Assert.Contains("below 30 trades", warning, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheLimitIsTheConfiguredValueAndNotAFixedNumber()
    {
        var limits = new McpLimits { BacktestMinTradesForConfidence = 5 };

        Assert.NotNull(BacktestAdvisory.ForSingleTradeCount(4, limits));
        Assert.Null(BacktestAdvisory.ForSingleTradeCount(5, limits));
    }

    [Theory]
    [InlineData(29, null, true)]
    [InlineData(30, null, false)]
    [InlineData(0, null, false)]
    [InlineData(30, 5, true)]
    [InlineData(30, 0, false)]
    [InlineData(30, 30, false)]
    [InlineData(0, 12, true)]
    public void AnOptimisationJudgesTheBestCombinationOnlyAndFiresOnceWhenEitherPartIsLow(int inSample, int? outOfSample, bool fires)
    {
        string? warning = BacktestAdvisory.ForOptimizeTradeCount(inSample, outOfSample, Limits);

        Assert.Equal(fires, warning is not null);
        if (fires)
        {
            Assert.StartsWith(LowTradeCount, warning, StringComparison.Ordinal);
            Assert.Contains($"{inSample} closed trade(s) in-sample", warning, StringComparison.Ordinal);
            Assert.Equal(outOfSample is not null, warning!.Contains("out-of-sample", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AWalkForwardJudgesTheAggregateOutOfSampleTradesAndListsEveryWindow()
    {
        Assert.Null(BacktestAdvisory.ForWalkForwardTradeCount(Array.Empty<int>(), Limits));
        Assert.Null(BacktestAdvisory.ForWalkForwardTradeCount(new[] { 0, 0, 0 }, Limits));
        Assert.Null(BacktestAdvisory.ForWalkForwardTradeCount(new[] { 10, 10, 10 }, Limits));

        string? warning = BacktestAdvisory.ForWalkForwardTradeCount(new[] { 10, 10, 9 }, Limits);
        Assert.NotNull(warning);
        Assert.StartsWith(LowTradeCount, warning, StringComparison.Ordinal);
        Assert.Contains("only 29 closed trade(s) in total (windows n=[10,10,9])", warning, StringComparison.Ordinal);

        string? many = BacktestAdvisory.ForWalkForwardTradeCount(Enumerable.Repeat(1, 10).ToArray(), Limits);
        Assert.Contains("(windows n=[1,1,1,1,1,1,1,1,1,1])", many, StringComparison.Ordinal);
    }

    [Fact]
    public void AStopLossWarningNeedsAStopLossAnotherStopATradeAndNoStopLossExit()
    {
        var withAtr = new BacktestRiskManagementSettings { StopLossPercent = 0.05m, DynamicExits = new DynamicExitConfiguration { AtrStop = new AtrExitParameters { Period = 5, Multiple = 1m } } };
        var withBoth = new BacktestRiskManagementSettings
        {
            StopLossPercent = 0.05m,
            DynamicExits = new DynamicExitConfiguration { AtrStop = new AtrExitParameters { Period = 5, Multiple = 1m }, TrailingStop = new TrailingExitParameters { Mode = TrailingExitMode.Ratio, Ratio = 0.05m } },
        };
        var slOnly = new BacktestRiskManagementSettings { StopLossPercent = 0.05m };
        var noSl = new BacktestRiskManagementSettings { DynamicExits = withAtr.DynamicExits };
        BacktestTrade Trade(string reason) => new(1, TradeSide.Long, 0, DateTime.UnixEpoch, 100m, 1, DateTime.UnixEpoch.AddDays(1), 101m, 1m, 1m, 1m, 0m, 0m, 1, false) { ExitReason = reason };
        BacktestTrade[] other = { Trade(BacktestExitReasons.AtrStop), Trade("Signal Exit") };
        BacktestTrade[] fired = { Trade(BacktestExitReasons.AtrStop), Trade(BacktestExitReasons.StopLoss) };

        string? warning = BacktestAdvisory.ForStopLossNeverExited(withAtr, other);
        Assert.NotNull(warning);
        Assert.StartsWith(StopLossNeverExited, warning, StringComparison.Ordinal);
        Assert.Contains("0 of 2 exits", warning, StringComparison.Ordinal);
        Assert.Contains("other stops also set: ATR Stop.", warning, StringComparison.Ordinal);
        Assert.Contains("states an observed fact only", warning, StringComparison.Ordinal);
        Assert.Contains("other stops also set: ATR Stop, Trailing Stop.", BacktestAdvisory.ForStopLossNeverExited(withBoth, other), StringComparison.Ordinal);
        Assert.Null(BacktestAdvisory.ForStopLossNeverExited(withAtr, fired));
        Assert.Null(BacktestAdvisory.ForStopLossNeverExited(withAtr, Array.Empty<BacktestTrade>()));
        Assert.Null(BacktestAdvisory.ForStopLossNeverExited(slOnly, other));
        Assert.Null(BacktestAdvisory.ForStopLossNeverExited(noSl, other));
        Assert.Null(BacktestAdvisory.ForStopLossNeverExited(null, other));
    }

    [Fact]
    public void AnOpenPositionCountMessageNeedsAtLeastOneOpenRun()
    {
        Assert.Null(BacktestAdvisory.ForSweepOpenPositionAtEnd(0, 3, "out-of-sample window(s)"));
        Assert.Equal(
            "OPEN_POSITION_AT_END: 2 of 3 out-of-sample window(s) ended with an open position; its mark-to-market is inside the reported return while the closed-trade count excludes it.",
            BacktestAdvisory.ForSweepOpenPositionAtEnd(2, 3, "out-of-sample window(s)"));
    }

    // ---- through the tools -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASingleRunWithFewTradesWarnsOnceAndOneWithManyDoesNot()
    {
        JsonElement few = await RunAsync(BacktestDiagnosticsTestHost.Conditions, BacktestDiagnosticsTestHost.Period);
        int trades = few.GetProperty("trades").GetProperty("totalTrades").GetInt32();
        Assert.InRange(trades, 1, 29);
        Assert.Equal(1, Count(WarningsOf(few), LowTradeCount));
        Assert.Contains($"Only {trades} closed trade(s)", WarningsOf(few).Single(w => w.StartsWith(LowTradeCount, StringComparison.Ordinal)), StringComparison.Ordinal);

        JsonElement none = await RunAsync("""{"entryLong":{"left":{"price":"Close"},"comparison":"GreaterThan","right":1000000}}""", BacktestDiagnosticsTestHost.Period);
        Assert.Equal(0, none.GetProperty("trades").GetProperty("totalTrades").GetInt32());
        Assert.Equal(0, Count(WarningsOf(none), LowTradeCount));
    }

    [Fact]
    public async Task AStopLossThatNeverExitedIsReportedAsAnObservedFactAndOnlyWhenItApplies()
    {
        const string never = ",\"riskManagement\":{\"stopLossRatio\":0.5,\"dynamicExits\":{\"atrStop\":{\"period\":5,\"multiple\":1.0}}}";
        const string fires = ",\"riskManagement\":{\"stopLossRatio\":0.0001,\"dynamicExits\":{\"atrStop\":{\"period\":5,\"multiple\":1.0}}}";
        const string slOnly = ",\"riskManagement\":{\"stopLossRatio\":0.5}";

        string[] neverWarnings = WarningsOf(await RunAsync(BacktestDiagnosticsTestHost.Conditions, BacktestDiagnosticsTestHost.Period + never));
        Assert.Equal(1, Count(neverWarnings, StopLossNeverExited));
        Assert.Contains("other stops also set: ATR Stop.", neverWarnings.Single(w => w.StartsWith(StopLossNeverExited, StringComparison.Ordinal)), StringComparison.Ordinal);

        // A tight stop only exits when the price keeps falling after the entry (a rising price leaves its order unreached and the engine cancels it), so this run buys falling closes.
        string fallingEntry = "{\"entryLong\":" + BacktestDiagnosticsTestHost.Exit + ",\"exitLong\":" + BacktestDiagnosticsTestHost.Entry + "}";
        JsonElement tight = await RunAsync(fallingEntry, BacktestDiagnosticsTestHost.Period + fires);
        Assert.True(
            tight.GetProperty("trades").GetProperty("items").EnumerateArray().Any(t => t.GetProperty("exitReason").GetString() == BacktestExitReasons.StopLoss),
            "exit reasons: " + string.Join(" | ", tight.GetProperty("trades").GetProperty("items").EnumerateArray().Select(t => t.GetProperty("exitReason").GetString())));
        Assert.Equal(0, Count(WarningsOf(tight), StopLossNeverExited));
        Assert.Equal(0, Count(WarningsOf(await RunAsync(BacktestDiagnosticsTestHost.Conditions, BacktestDiagnosticsTestHost.Period + slOnly)), StopLossNeverExited));

        // No trade at all: the observation "no stop-loss exit" says nothing.
        const string noEntry = """{"entryLong":{"left":{"price":"Close"},"comparison":"GreaterThan","right":1000000}}""";
        Assert.Equal(0, Count(WarningsOf(await RunAsync(noEntry, BacktestDiagnosticsTestHost.Period + never)), StopLossNeverExited));
    }

    [Fact]
    public async Task AnOptimisationOfManyCombinationsWarnsOncePerAdvisoryAboutItsBestCombination()
    {
        string period = "{\"symbol\":\"MSFT\",\"conditions\":" + SmaConditions + ",\"parameterRanges\":[{\"name\":\"period\",\"start\":3,\"end\":12,\"step\":1}],\"objective\":\"totalPnL\"" + BacktestDiagnosticsTestHost.Period + "}";

        JsonElement result = await SweepAsync("sa_optimize_backtest", period);

        Assert.Equal(10, result.GetProperty("combinationCount").GetInt32());
        string[] warnings = WarningsOf(result);
        Assert.Equal(1, Count(warnings, LowTradeCount));
        Assert.Contains("The best combination made only", warnings.Single(w => w.StartsWith(LowTradeCount, StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOptimisationWhoseBestRunEndsOpenSaysSo()
    {
        string arguments = $$$"""{"symbol":"MSFT","conditions":{{{ParamConditions}}},"parameterRanges":{{{OneRange}}},"objective":"totalPnL","startDate":"2024-02-01","endDate":"2024-03-16"}""";

        string[] warnings = WarningsOf(await SweepAsync("sa_optimize_backtest", arguments));

        Assert.Equal(1, Count(warnings, OpenPositionAtEnd));
        Assert.Contains("1 of 1 run(s) of the best combination ended with an open position", warnings.Single(w => w.StartsWith(OpenPositionAtEnd, StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Equal(1, Count(warnings, LowTradeCount));
    }

    [Fact]
    public async Task AnOutOfSamplePartWithoutAStoredBarIsNeitherARunNorATradeCountOfZero()
    {
        // The stored bars end on 2025-02-03: the out-of-sample part starting 2025-03-01 evaluates nothing.
        string arguments = $$$"""{"symbol":"MSFT","conditions":{{{ParamConditions}}},"parameterRanges":{{{OneRange}}},"objective":"totalPnL","startDate":"2024-02-01","endDate":"2025-03-31","outOfSampleStartDate":"2025-03-01"}""";

        string[] warnings = WarningsOf(await SweepAsync("sa_optimize_backtest", arguments));

        string low = warnings.Single(w => w.StartsWith(LowTradeCount, StringComparison.Ordinal));
        Assert.DoesNotContain("out-of-sample", low, StringComparison.Ordinal);
        Assert.DoesNotContain(warnings, w => w.StartsWith(OpenPositionAtEnd, StringComparison.Ordinal) && w.Contains(" of 2 ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AWalkForwardWarnsOnceAboutTheAggregateOutOfSampleTrades()
    {
        string arguments = $$$"""{"symbol":"MSFT","conditions":{{{ParamConditions}}},"parameterRanges":{{{OneRange}}},"objective":"totalPnL","windows":{"list":[{"inSampleStart":"2024-01-10","inSampleEnd":"2024-02-28","outOfSampleStart":"2024-03-01","outOfSampleEnd":"2024-04-30"},{"inSampleStart":"2024-02-10","inSampleEnd":"2024-03-31","outOfSampleStart":"2024-05-01","outOfSampleEnd":"2024-06-30"}]}}""";

        JsonElement result = await SweepAsync("sa_run_walk_forward_analysis", arguments);

        string[] warnings = WarningsOf(result);
        int oosTrades = result.GetProperty("windows").EnumerateArray().Sum(window => window.GetProperty("oosTotalTrades").GetInt32());
        Assert.InRange(oosTrades, 1, 29);
        Assert.Equal(1, Count(warnings, LowTradeCount));
        Assert.Contains($"only {oosTrades} closed trade(s) in total", warnings.Single(w => w.StartsWith(LowTradeCount, StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWalkForwardWindowThatEndsOpenIsCountedAndAnAllOpenAggregateDoesNotCountAsLowTrades()
    {
        // The out-of-sample part 2024-03-10..2024-03-16 lies inside a rising half-cycle: the entry fills on the second bar and the run ends in the market.
        string arguments = $$$"""{"symbol":"MSFT","conditions":{{{ParamConditions}}},"parameterRanges":{{{OneRange}}},"objective":"totalPnL","windows":{"list":[{"inSampleStart":"2024-01-10","inSampleEnd":"2024-02-28","outOfSampleStart":"2024-03-10","outOfSampleEnd":"2024-03-16"}]}}""";

        JsonElement result = await SweepAsync("sa_run_walk_forward_analysis", arguments);

        string[] warnings = WarningsOf(result);
        Assert.Equal(0, result.GetProperty("windows")[0].GetProperty("oosTotalTrades").GetInt32());
        Assert.Equal(1, Count(warnings, OpenPositionAtEnd));
        Assert.Contains("1 of 1 out-of-sample window(s) ended with an open position", warnings.Single(w => w.StartsWith(OpenPositionAtEnd, StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Equal(0, Count(warnings, LowTradeCount));
    }
}
