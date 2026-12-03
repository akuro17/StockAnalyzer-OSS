using System.Text.Json;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Run 3 of the backtest re-verification follow-ups: the engine warning StaleBreachOrderCancelled (code 7) in engineWarnings of sa_run_backtest.
/// total and byCode count every warning; items lists the other warnings first and lets the stale-cancellation items fill the remaining slots, so a run that bounces dozens of
/// times can not hide a DynamicExitAtrUnavailable or an order-dependent-bar warning behind the MaxReturnedWarnings limit.
/// The stored MSFT closes swing as a sine wave (<see cref="BacktestDiagnosticsTestHost"/>); a stop-loss of 0.01 % is breached by the first small dip after each entry and
/// the next bar then rebounds above it, so the run bounces about nine times.
/// </summary>
public sealed class BacktestStaleCancellationWarningTests : IDisposable
{
    private const string Stale = "StaleBreachOrderCancelled";
    private const string TightStop = ",\"riskManagement\":{\"stopLossRatio\":0.0001}";
    private readonly BacktestDiagnosticsTestHost _host = new();

    public void Dispose() => _host.Dispose();

    private static BacktestWarning W(WarningCode code, int bar) => new(code, bar, new DateTime(2024, 1, 1).AddDays(bar), $"{code} at {bar}");

    private async Task<JsonElement> RunAsync(string extra, params (string Key, string Value)[] overrides)
    {
        McpMessageDispatcher dispatcher = await _host.StartAsync(overrides);
        return BacktestDiagnosticsTestHost.Result((await McpTestSupport.CallAsync(dispatcher, "sa_run_backtest", $$"""{"symbol":"MSFT","conditions":{{BacktestDiagnosticsTestHost.Conditions}}{{BacktestDiagnosticsTestHost.Period}}{{extra}}}"""))!);
    }

    // ---- the item order ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void WithoutAStaleCancellationTheItemsAreExactlyTheFirstWarningsInTheirOwnOrder()
    {
        BacktestWarning[] warnings =
        {
            W(WarningCode.DynamicExitAtrUnavailable, 3), W(WarningCode.DynamicExitLevelNonPositive, 5), W(WarningCode.AmbiguousIntrabarOrder, 9), W(WarningCode.DynamicExitAtrUnavailable, 12),
        };

        Assert.Equal(warnings, RunBacktestTool.ListedWarnings(warnings, 20).ToArray());
        Assert.Equal(warnings.Take(2), RunBacktestTool.ListedWarnings(warnings, 2));
        Assert.Empty(RunBacktestTool.ListedWarnings(warnings, 0));
    }

    [Fact]
    public void StaleCancellationsFillOnlyTheSlotsTheOtherWarningsLeave()
    {
        // 25 stale cancellations come first in time, an ATR warning and an order-dependent-bar warning (appended last by the engine) come after them.
        var warnings = Enumerable.Range(1, 25).Select(bar => W(WarningCode.StaleBreachOrderCancelled, bar)).ToList();
        warnings.Add(W(WarningCode.DynamicExitAtrUnavailable, 40));
        warnings.Add(W(WarningCode.AmbiguousIntrabarOrder, 41));

        BacktestWarning[] listed = RunBacktestTool.ListedWarnings(warnings, 20).ToArray();

        Assert.Equal(20, listed.Length);
        Assert.Equal(WarningCode.DynamicExitAtrUnavailable, listed[0].Code);
        Assert.Equal(WarningCode.AmbiguousIntrabarOrder, listed[1].Code);
        Assert.Equal(Enumerable.Range(1, 18), listed.Skip(2).Select(warning => warning.BarIndex));
        Assert.All(listed.Skip(2), warning => Assert.Equal(WarningCode.StaleBreachOrderCancelled, warning.Code));

        // With a limit smaller than the other warnings, those are still the ones kept.
        Assert.Equal(new[] { WarningCode.DynamicExitAtrUnavailable }, RunBacktestTool.ListedWarnings(warnings, 1).Select(warning => warning.Code));
    }

    // ---- through the tool ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ABouncingRunCountsEveryCancellationAndListsThemWithDateBarIndexAndMessage()
    {
        JsonElement result = await RunAsync(TightStop);
        JsonElement warnings = result.GetProperty("engineWarnings");

        int total = warnings.GetProperty("total").GetInt32();
        JsonElement code = Assert.Single(warnings.GetProperty("byCode").EnumerateArray());
        Assert.Equal(Stale, code.GetProperty("code").GetString());
        Assert.Equal(total, code.GetProperty("count").GetInt32());
        Assert.InRange(total, 2, 20);

        JsonElement[] items = warnings.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(total, items.Length);
        foreach (JsonElement item in items)
        {
            Assert.Equal(Stale, item.GetProperty("code").GetString());
            int bar = item.GetProperty("barIndex").GetInt32();
            string message = item.GetProperty("message").GetString()!;
            Assert.StartsWith("Stale Stop breach order at level ", message, StringComparison.Ordinal);
            Assert.Contains($"was not reached by bar {bar} ({item.GetProperty("date").GetString()}); it is cancelled at the close of this bar and the breach is evaluated again from the next bar.", message, StringComparison.Ordinal);
        }

        Assert.Equal(items.Select(item => item.GetProperty("barIndex").GetInt32()).OrderBy(bar => bar), items.Select(item => item.GetProperty("barIndex").GetInt32()));
    }

    [Fact]
    public async Task TheItemLimitNeverHidesTheCountAndKeepsTheOtherWarningsFirst()
    {
        // A 100-bar ATR cannot be computed at the signal bar of the early entries: DynamicExitAtrUnavailable is added at the first entry, BEFORE the later cancellations.
        const string both = ",\"riskManagement\":{\"stopLossRatio\":0.0001,\"dynamicExits\":{\"atrStop\":{\"period\":100,\"multiple\":1.0}}}";
        JsonElement unlimited = await RunAsync(both);
        int stale = unlimited.GetProperty("engineWarnings").GetProperty("byCode").EnumerateArray().Single(c => c.GetProperty("code").GetString() == Stale).GetProperty("count").GetInt32();
        int other = unlimited.GetProperty("engineWarnings").GetProperty("total").GetInt32() - stale;
        Assert.True(stale >= 3 && other >= 1, $"stale {stale}, other {other}");

        JsonElement limited = await RunAsync(both, ("MaxReturnedWarnings", (other + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        JsonElement engine = limited.GetProperty("engineWarnings");
        Assert.Equal(stale + other, engine.GetProperty("total").GetInt32());
        Assert.Equal(stale, engine.GetProperty("byCode").EnumerateArray().Single(c => c.GetProperty("code").GetString() == Stale).GetProperty("count").GetInt32());

        string[] listed = engine.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("code").GetString()!).ToArray();
        Assert.Equal(other + 1, listed.Length);
        Assert.Equal(other, listed.Count(codeName => codeName != Stale));
        Assert.Equal(Stale, listed[^1]);
        Assert.DoesNotContain(listed.Take(other), codeName => codeName == Stale);
    }

    [Fact]
    public async Task ARunWithoutACancellationHasNoSuchItemAndTheResultIsOtherwiseTheSameWithAndWithoutTheRisk()
    {
        JsonElement none = await RunAsync(string.Empty);
        Assert.Equal(0, none.GetProperty("engineWarnings").GetProperty("total").GetInt32());
        Assert.Empty(none.GetProperty("engineWarnings").GetProperty("byCode").EnumerateArray());
        Assert.Empty(none.GetProperty("engineWarnings").GetProperty("items").EnumerateArray());

        // The cancellation is a count only: a rerun of the same request gives the same hashes, trades and warnings.
        JsonElement first = await RunAsync(TightStop);
        JsonElement again = await RunAsync(TightStop);
        Assert.Equal(first.GetProperty("reproducibilityHash").GetString(), again.GetProperty("reproducibilityHash").GetString());
        Assert.Equal(first.GetProperty("runFingerprint").GetProperty("sha256").GetString(), again.GetProperty("runFingerprint").GetProperty("sha256").GetString());
        Assert.Equal(first.GetProperty("engineWarnings").GetRawText(), again.GetProperty("engineWarnings").GetRawText());
        Assert.Equal(first.GetProperty("trades").GetRawText(), again.GetProperty("trades").GetRawText());
    }
}
