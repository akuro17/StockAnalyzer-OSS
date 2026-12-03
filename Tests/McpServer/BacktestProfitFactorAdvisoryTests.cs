using System.Text.Json;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Run 2 of the backtest re-verification follow-ups: PROFIT_FACTOR_INFINITE, one line in warnings[] of a single sa_run_backtest run whose profit factor has status
/// PositiveInfinity (closed trades exist, gross loss 0). Additive: no metric, no fingerprint and no tools/list change.
/// The stored MSFT closes swing as a sine wave around 100 with amplitude 10 (<see cref="BacktestDiagnosticsTestHost"/>), so a rule that buys below 95 and sells above 105
/// only ever closes winners, and a rule that buys above 105 and sells below 95 only ever closes losers.
/// </summary>
public sealed class BacktestProfitFactorAdvisoryTests : IDisposable
{
    private const string Code = "PROFIT_FACTOR_INFINITE:";
    private const string LowTradeCount = "LOW_TRADE_COUNT:";
    private const string StopLossNeverExited = "STOP_LOSS_NEVER_EXITED:";
    private const string Above105 = """{"left":{"price":"Close"},"comparison":"GreaterThan","right":105}""";
    private const string Below95 = """{"left":{"price":"Close"},"comparison":"LessThan","right":95}""";
    private const string AllWinners = "{\"entryLong\":{\"operator\":\"And\",\"children\":[" + BacktestDiagnosticsTestHost.Entry + "," + Below95 + "]},\"exitLong\":" + Above105 + "}";
    private const string AllLosers = "{\"entryLong\":{\"operator\":\"And\",\"children\":[" + BacktestDiagnosticsTestHost.Entry + "," + Above105 + "]},\"exitLong\":" + Below95 + "}";

    private readonly BacktestDiagnosticsTestHost _host = new();

    public void Dispose() => _host.Dispose();

    private static string[] WarningsOf(JsonElement result)
        => result.TryGetProperty("warnings", out JsonElement warnings) ? warnings.EnumerateArray().Select(w => w.GetString()!).ToArray() : Array.Empty<string>();

    private async Task<JsonElement> RunAsync(string conditions, string extra = "")
    {
        McpMessageDispatcher dispatcher = await _host.StartAsync();
        return BacktestDiagnosticsTestHost.Result((await McpTestSupport.CallAsync(dispatcher, "sa_run_backtest", $$"""{"symbol":"MSFT","conditions":{{conditions}}{{BacktestDiagnosticsTestHost.Period}}{{extra}}}"""))!);
    }

    private static string ProfitFactorStatus(JsonElement result)
    {
        JsonElement metric = result.GetProperty("report").GetProperty("profitFactor");
        return metric.ValueKind == JsonValueKind.Object ? metric.GetProperty("status").GetString()! : "compact";
    }

    // ---- the function --------------------------------------------------------------------------------------------------------------------

    private static BacktestReport ReportWith(MetricValue profitFactor, int totalTrades) => new() { ProfitFactor = profitFactor, TotalTrades = totalTrades };

    [Fact]
    public void AnInfiniteProfitFactorGivesTheExactMessageWithTheClosedTradeCount()
    {
        BacktestReport report = ReportWith(MetricValue.NonValid(MetricStatus.PositiveInfinity, MetricUnit.Dimensionless, MetricReason.ZeroDivisor), 6);

        Assert.Equal(
            "PROFIT_FACTOR_INFINITE: profitFactor is infinite (value null, status PositiveInfinity) because the gross loss of the 6 closed trade(s) is 0; the ratio has no size, so read winRate, expectedPayoff and the trade list.",
            BacktestAdvisory.ForSingleProfitFactorInfinite(report));
    }

    [Fact]
    public void EveryOtherProfitFactorStateAndAMissingReportGiveNoMessage()
    {
        Assert.Null(BacktestAdvisory.ForSingleProfitFactorInfinite(ReportWith(MetricValue.Valid(1.5m, MetricUnit.Dimensionless), 6)));
        Assert.Null(BacktestAdvisory.ForSingleProfitFactorInfinite(ReportWith(MetricValue.Valid(0m, MetricUnit.Dimensionless), 6)));
        Assert.Null(BacktestAdvisory.ForSingleProfitFactorInfinite(ReportWith(MetricValue.NonValid(MetricStatus.Undefined, MetricUnit.Dimensionless, MetricReason.AllBreakeven), 3)));
        Assert.Null(BacktestAdvisory.ForSingleProfitFactorInfinite(ReportWith(MetricValue.NonValid(MetricStatus.InsufficientData, MetricUnit.Dimensionless, MetricReason.NoClosedTrades), 0)));
        Assert.Null(BacktestAdvisory.ForSingleProfitFactorInfinite(null));
    }

    // ---- through the tool ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnAllWinningRunCarriesExactlyOneLineBetweenTheTradeCountAndTheStopLossAdvisory()
    {
        JsonElement result = await RunAsync(AllWinners, ",\"riskManagement\":{\"stopLossRatio\":0.5,\"dynamicExits\":{\"atrStop\":{\"period\":5,\"multiple\":1.0}}}");

        Assert.Equal("PositiveInfinity", ProfitFactorStatus(result));
        int trades = result.GetProperty("trades").GetProperty("totalTrades").GetInt32();
        Assert.InRange(trades, 1, 29);
        string[] warnings = WarningsOf(result);
        Assert.Equal(1, warnings.Count(w => w.StartsWith(Code, StringComparison.Ordinal)));
        Assert.Contains($"gross loss of the {trades} closed trade(s) is 0", warnings.Single(w => w.StartsWith(Code, StringComparison.Ordinal)), StringComparison.Ordinal);

        int low = Array.FindIndex(warnings, w => w.StartsWith(LowTradeCount, StringComparison.Ordinal));
        int infinite = Array.FindIndex(warnings, w => w.StartsWith(Code, StringComparison.Ordinal));
        int stop = Array.FindIndex(warnings, w => w.StartsWith(StopLossNeverExited, StringComparison.Ordinal));
        Assert.True(low >= 0 && low < infinite, "PROFIT_FACTOR_INFINITE must follow LOW_TRADE_COUNT.");
        Assert.True(stop > infinite, "PROFIT_FACTOR_INFINITE must come before STOP_LOSS_NEVER_EXITED.");
    }

    [Fact]
    public async Task ARunWithOnlyLosersOrWithoutTradesCarriesNoLine()
    {
        JsonElement losers = await RunAsync(AllLosers);
        Assert.True(losers.GetProperty("trades").GetProperty("totalTrades").GetInt32() >= 1);
        Assert.NotEqual("PositiveInfinity", ProfitFactorStatus(losers));
        Assert.DoesNotContain(WarningsOf(losers), w => w.StartsWith(Code, StringComparison.Ordinal));

        JsonElement none = await RunAsync("""{"entryLong":{"left":{"price":"Close"},"comparison":"GreaterThan","right":1000000}}""");
        Assert.Equal(0, none.GetProperty("trades").GetProperty("totalTrades").GetInt32());
        Assert.DoesNotContain(WarningsOf(none), w => w.StartsWith(Code, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheLineDoesNotDependOnCompactReportAndLeavesTheIdentityAndTheOtherWarningsUntouched()
    {
        JsonElement full = await RunAsync(AllWinners);
        JsonElement compact = await RunAsync(AllWinners, ",\"compactReport\":true");

        Assert.Equal(1, WarningsOf(compact).Count(w => w.StartsWith(Code, StringComparison.Ordinal)));
        Assert.Equal(WarningsOf(full), WarningsOf(compact));
        Assert.Equal(full.GetProperty("reproducibilityHash").GetString(), compact.GetProperty("reproducibilityHash").GetString());
        Assert.Equal(full.GetProperty("runFingerprint").GetProperty("sha256").GetString(), compact.GetProperty("runFingerprint").GetProperty("sha256").GetString());

        // The warnings of a run without an infinite profit factor are exactly the ones it had before this advisory existed: no new entry appears.
        string[] losers = WarningsOf(await RunAsync(AllLosers));
        Assert.DoesNotContain(losers, w => w.StartsWith(Code, StringComparison.Ordinal));
        Assert.Contains(losers, w => w.StartsWith("PRICE_RETURN_EXCLUDES_DIVIDENDS:", StringComparison.Ordinal));
    }
}
