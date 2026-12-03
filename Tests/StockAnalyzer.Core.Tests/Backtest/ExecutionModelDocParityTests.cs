#nullable enable
using System;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Backtest.Verification;
using Xunit;
using static StockAnalyzer.Core.Tests.Backtest.Verification.VerificationHarness;

namespace StockAnalyzer.Core.Tests.Backtest;

/// <summary>
/// Pins the engine behaviour that the "Execution model" section of docs/MCP/tools/sa_run_backtest.md (rules R1-R7) promises to clients.
/// Every number is hand-calculated from the bars below; a failure means the document or the engine changed and the other must follow.
/// Rule R5 (ATR of the signal bar) is pinned by DynamicExitsTests.AtrStop_AnchorsToSignalBar_AndTriggersAtExactPrice and
/// DynamicExitsTests.MutationTest_PostSignalBarsDoNotAlterAtrSignalLevel; R8 (open position) is pinned by the report tests.
/// </summary>
public class ExecutionModelDocParityTests
{
    private const decimal Slippage = 0.01m;

    private static BacktestTrade RunSingleTrade(ImmutableArray<CandleData> bars, BacktestRiskManagementSettings risk)
    {
        var strategy = new ConditionBasedBacktestStrategy(new[] { LongEntryCloseAbove(102m) }, risk);
        BacktestResult result = VerificationHarness.Run(
            VerificationHarness.MakeInput(bars), VerificationHarness.MakeConfig(slippageRatio: Slippage), strategy);
        return Assert.Single(result.Trades);
    }

    [Fact]
    public void R1R2R7_MarketFillsAtTheNextOpenWithSlippage_AndATimeStopHoldsMaxHoldingBarsPlusOne()
    {
        // Bar 1 closes at 105 > 102: the signal is evaluated on that close (R1) and the entry fills on bar 2 at Open 100 x 1.01 (R2).
        // maxHoldingBars = 2: at bar 4 (4 - 2 >= 2) the Time Stop is decided on the close, and the sell fills at bar 5 Open 98 x 0.99 (R2).
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m),  // 0
            (100m, 106m, 99m, 105m),  // 1: signal
            (100m, 102m, 99m, 101m),  // 2: entry fill
            (101m, 102m, 99m, 100m),  // 3
            (100m, 102m, 99m, 101m),  // 4: i - E = 2 -> Time Stop decided on the close
            (98m, 100m, 97m, 99m),    // 5: exit fill
            (99m, 100m, 98m, 99m));   // 6

        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings { DynamicExits = new DynamicExitConfiguration { MaxHoldingBars = 2 } });

        Assert.Equal(2, trade.EntryBar);
        Assert.Equal(101.00m, trade.EntryPrice);
        Assert.Equal(5, trade.ExitBar);
        Assert.Equal(97.02m, trade.ExitPrice);
        Assert.Equal("Time Stop", trade.ExitReason);
        Assert.Equal(3, trade.HoldingBars);
        Assert.Equal(trade.ExitBar - trade.EntryBar, trade.HoldingBars);
    }

    [Fact]
    public void R4_ATargetReachedInsideTheBarFillsExactlyAtTheLimit()
    {
        // Entry 101.00 -> take-profit level L = 101.00 x 1.10 = 111.10. Bar 3 High 112 breaches it; the Limit order is placed on that close.
        // Bar 4 opens at 108 < L and reaches 115: it fills at L, and max(111.10 x 0.99, 111.10) = 111.10 (no slippage below the limit).
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m),    // 0
            (100m, 106m, 99m, 105m),    // 1: signal
            (100m, 102m, 99m, 101m),    // 2: entry fill 101.00
            (101m, 112m, 100m, 110m),   // 3: High 112 >= 111.10 -> breach
            (108m, 115m, 107m, 114m));  // 4: fill at L

        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings { TakeProfitPercent = 0.10m });

        Assert.Equal(4, trade.ExitBar);
        Assert.Equal(111.10m, trade.ExitPrice);
        Assert.Equal("Take-Profit breach", trade.ExitReason);
        Assert.Null(trade.StopLevelAtExit);
    }

    [Fact]
    public void R4_ALimitBarThatOpensThroughTheLevelFillsAtTheOpenAfterSlippage()
    {
        // Same breach, but bar 4 opens at 120 >= L = 111.10: the fill starts at the Open and becomes max(120 x 0.99, 111.10) = 118.80.
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m),    // 0
            (100m, 106m, 99m, 105m),    // 1: signal
            (100m, 102m, 99m, 101m),    // 2: entry fill 101.00
            (101m, 112m, 100m, 110m),   // 3: breach
            (120m, 121m, 119m, 120m));  // 4: gap above L

        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings { TakeProfitPercent = 0.10m });

        Assert.Equal(4, trade.ExitBar);
        Assert.Equal(118.80m, trade.ExitPrice);
    }

    [Fact]
    public void R4_AStopOrderThatTheNextBarDoesNotReachIsCancelledAndALaterBreachFillsOnItsNextBar()
    {
        // Entry 101.00 -> stop S = 101.00 x 0.95 = 95.95. Bar 3 Low 95 breaches it. Bar 4 opens at 97 and its Low 96.5 never reaches S:
        // the order is cancelled on bar 4's close (no fill). Bar 5 Low 94 breaches again; bar 6 opens at 94.5 <= S and fills at the Open x 0.99.
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m),     // 0
            (100m, 106m, 99m, 105m),     // 1: signal
            (100m, 102m, 99m, 101m),     // 2: entry fill 101.00
            (101m, 102m, 95m, 96m),      // 3: Low 95 <= 95.95 -> breach
            (97m, 99m, 96.5m, 98m),      // 4: not reached -> order cancelled, no fill
            (98m, 99m, 94m, 95m),        // 5: breach again
            (94.5m, 95.5m, 93m, 94m));   // 6: Open 94.5 <= S -> fill at the Open

        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings { StopLossPercent = 0.05m });

        Assert.Equal(6, trade.ExitBar);
        Assert.Equal(93.555m, trade.ExitPrice);
        Assert.Equal("Stop-Loss breach", trade.ExitReason);
        Assert.Equal(95.95m, trade.StopLevelAtExit);
    }

    [Fact]
    public void R3R4_WhenOneBarReachesBothAStopAndATargetTheStopWins_AndItFillsAtTheLevelAfterSlippage()
    {
        // Bar 3 reaches S = 95.95 (Low 95) and L = 111.10 (High 112): the stop wins. Bar 4 opens at 96 > S and trades down to 94:
        // it fills at S, then x 0.99 = 94.9905 (a stop sell becomes a market-style fill).
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m),    // 0
            (100m, 106m, 99m, 105m),    // 1: signal
            (100m, 102m, 99m, 101m),    // 2: entry fill 101.00
            (101m, 112m, 95m, 100m),    // 3: both levels reached
            (96m, 97m, 94m, 95m));      // 4: fill at S

        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings { StopLossPercent = 0.05m, TakeProfitPercent = 0.10m });

        Assert.Equal(4, trade.ExitBar);
        Assert.Equal("Stop-Loss breach", trade.ExitReason);
        Assert.Equal(94.9905m, trade.ExitPrice);
    }

    [Fact]
    public void R3_WhenOneBarReachesTwoStopsTheHigherLevelIsUsed()
    {
        // Entry fill = Open 100 x 1.01 = 101.00 on bar 2. Stop-loss level = 101.00 x 0.95 = 95.95.
        // Trailing (Ratio 0.05) at the close of bar 2: extreme = max(101.00, High(2) = 102) = 102; offset = 0.05 x 102 = 5.100;
        // initial level = 101.00 - 5.100 = 95.900; ratcheted level = max(95.900, 102 - 5.100) = 96.900, active from bar 3.
        // Bar 3 Low 94 reaches both 95.95 and 96.900: the tightest by price level (the higher one, 96.900) is used and names the exit.
        // Bar 4 opens at 95 <= 96.900: a Stop sell fills at the Open x 0.99 = 94.05.
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m),   // 0
            (100m, 106m, 99m, 105m),   // 1: signal
            (100m, 102m, 99m, 101m),   // 2: entry fill 101.00
            (101m, 103m, 94m, 95m),    // 3: reaches the stop-loss level and the trailing level
            (95m, 96m, 93m, 94m));     // 4: Open 95 <= 96.900 -> fill at the Open

        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings
        {
            StopLossPercent = 0.05m,
            DynamicExits = new DynamicExitConfiguration { TrailingStop = new TrailingExitParameters { Mode = TrailingExitMode.Ratio, Ratio = 0.05m } },
        });

        Assert.Equal(2, trade.EntryBar);
        Assert.Equal(101.00m, trade.EntryPrice);
        Assert.Equal(4, trade.ExitBar);
        Assert.Equal(94.05m, trade.ExitPrice);
        Assert.Equal("Trailing Stop", trade.ExitReason);
        Assert.Equal(96.900m, trade.StopLevelAtExit);
    }

    [Fact]
    public void R3_AStopLossBreachOnTheEntryBarIsDetectedOnItsClose()
    {
        // Entry fill = 101.00 on bar 2; stop-loss level = 101.00 x 0.95 = 95.95. Bar 2 itself has Low 95 <= 95.95, so the breach is
        // seen on the close of the entry bar and the Stop order fills on bar 3 at the earliest.
        // Bar 3 opens at 96 > 95.95 and trades down to 94 (reaches the level): fill at 95.95 x 0.99 = 94.9905.
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m),   // 0
            (100m, 106m, 99m, 105m),   // 1: signal
            (100m, 102m, 95m, 101m),   // 2: entry fill 101.00, Low 95 <= 95.95 -> breach on the entry bar
            (96m, 97m, 94m, 95m));     // 3: fill at the level after slippage

        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings { StopLossPercent = 0.05m });

        Assert.Equal(2, trade.EntryBar);
        Assert.Equal(3, trade.ExitBar);
        Assert.Equal(94.9905m, trade.ExitPrice);
        Assert.Equal("Stop-Loss breach", trade.ExitReason);
        Assert.Equal(95.95m, trade.StopLevelAtExit);
    }

    [Fact]
    public void R6_TheTrailingExtremeIncludesTheEntryFillPrice()
    {
        // Entry fill = Open 100 x 1.01 = 101.00 on bar 2, above that bar's High 100. Trailing (Ratio 0.05): extreme = 101.00,
        // offset = 0.05 x 101.00 = 5.050, level = 101.00 - 5.050 = 95.950, active from bar 3.
        // Bar 3 Low 95.5 <= 95.950 breaches. With High only (extreme 100, level 95.000) bar 3 would NOT breach.
        // Bar 4 opens at 95.8 <= 95.950: fill at the Open x 0.99 = 94.842.
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m),     // 0
            (100m, 106m, 99m, 105m),     // 1: signal
            (100m, 100m, 100m, 100m),    // 2: entry fill 101.00 (above the bar High)
            (100m, 100m, 95.5m, 96m),    // 3: Low 95.5 <= 95.950
            (95.8m, 96m, 95m, 95.5m));   // 4: Open 95.8 <= 95.950 -> fill at the Open

        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings
        {
            DynamicExits = new DynamicExitConfiguration { TrailingStop = new TrailingExitParameters { Mode = TrailingExitMode.Ratio, Ratio = 0.05m } },
        });

        Assert.Equal(2, trade.EntryBar);
        Assert.Equal(101.00m, trade.EntryPrice);
        Assert.Equal(4, trade.ExitBar);
        Assert.Equal(94.842m, trade.ExitPrice);
        Assert.Equal("Trailing Stop", trade.ExitReason);
        Assert.Equal(95.950m, trade.StopLevelAtExit);
    }
}
