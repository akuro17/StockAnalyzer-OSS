#nullable enable
using System;
using System.Collections.Immutable;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Backtest.Verification;
using Xunit;
using static StockAnalyzer.Core.Tests.Backtest.Verification.VerificationHarness;

namespace StockAnalyzer.Core.Tests.Backtest;

/// <summary>
/// <see cref="BacktestTrade.ExitLevel"/>: the trigger level of the Stop or Limit order that closed a trade, null for a market exit; and the proof that
/// carrying it changes neither the serialized trade nor the engine's execution rules.
/// </summary>
public class TradeExitLevelTests
{
    private static BacktestTrade RunSingleTrade(ImmutableArray<CandleData> bars, BacktestRiskManagementSettings risk, decimal entryThreshold = 102m)
    {
        var strategy = new ConditionBasedBacktestStrategy(new[] { LongEntryCloseAbove(entryThreshold) }, risk);
        BacktestResult result = VerificationHarness.Run(
            VerificationHarness.MakeInput(bars), VerificationHarness.MakeConfig(slippageRatio: 0.01m), strategy);
        return Assert.Single(result.Trades);
    }

    [Fact]
    public void ATakeProfitReportsItsLimitPriceAndAStopLossReportsItsStopPrice()
    {
        // Entry fills at 100 x 1.01 = 101.00: take-profit 10% -> L = 111.10; stop-loss 5% -> S = 95.95.
        var target = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m), (100m, 106m, 99m, 105m), (100m, 102m, 99m, 101m), (101m, 112m, 100m, 110m), (108m, 115m, 107m, 114m));
        var stop = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m), (100m, 106m, 99m, 105m), (100m, 102m, 99m, 101m), (101m, 102m, 95m, 96m), (94m, 95m, 93m, 94m));

        BacktestTrade takeProfit = RunSingleTrade(target, new BacktestRiskManagementSettings { TakeProfitPercent = 0.10m });
        BacktestTrade stopLoss = RunSingleTrade(stop, new BacktestRiskManagementSettings { StopLossPercent = 0.05m });

        Assert.Equal("Take-Profit breach", takeProfit.ExitReason);
        Assert.Equal(111.10m, takeProfit.ExitLevel);
        Assert.Null(takeProfit.StopLevelAtExit);
        Assert.Equal("Stop-Loss breach", stopLoss.ExitReason);
        Assert.Equal(95.95m, stopLoss.ExitLevel);
        Assert.Equal(stopLoss.StopLevelAtExit, stopLoss.ExitLevel);
    }

    [Fact]
    public void AnAtrTargetReportsItsTargetPrice()
    {
        // ATR(2) at the signal bar 2 is 10, multiple 1: target = entry 101.00 + 10 = 111.00 (slippage 1% on the entry fill at Open 100).
        var bars = SyntheticBars.FromTable(
            (100m, 100m, 100m, 100m), (100m, 105m, 95m, 100m), (100m, 105m, 95m, 102m), (100m, 101m, 98m, 100m), (105m, 112m, 104m, 108m), (110m, 114m, 109m, 112m));

        BacktestTrade trade = RunSingleTrade(
            bars,
            new BacktestRiskManagementSettings { DynamicExits = new DynamicExitConfiguration { AtrTarget = new AtrExitParameters { Period = 2, Multiple = 1.0m } } },
            entryThreshold: 101m);

        Assert.Equal("ATR Target", trade.ExitReason);
        Assert.Equal(111.00m, trade.ExitLevel);
    }

    [Fact]
    public void AMarketExitHasNoExitLevel()
    {
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m), (100m, 106m, 99m, 105m), (100m, 102m, 99m, 101m), (101m, 102m, 99m, 100m), (100m, 102m, 99m, 101m), (98m, 100m, 97m, 99m), (99m, 100m, 98m, 99m));

        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings { DynamicExits = new DynamicExitConfiguration { MaxHoldingBars = 2 } });

        Assert.Equal("Time Stop", trade.ExitReason);
        Assert.Null(trade.ExitLevel);
    }

    [Fact]
    public void CarryingAnExitLevelChangesNeitherTheSerializedTradeNorTheExecutionSemanticsVersion()
    {
        var bars = SyntheticBars.FromTable(
            (100m, 101m, 99m, 100m), (100m, 106m, 99m, 105m), (100m, 102m, 99m, 101m), (101m, 112m, 100m, 110m), (108m, 115m, 107m, 114m));
        BacktestTrade trade = RunSingleTrade(bars, new BacktestRiskManagementSettings { TakeProfitPercent = 0.10m });
        Assert.NotNull(trade.ExitLevel);

        BacktestTrade withoutLevel = trade with { ExitLevel = null };

        Assert.Equal(JsonSerializer.Serialize(withoutLevel), JsonSerializer.Serialize(trade));
        Assert.Equal(4, BacktestExecutionSemantics.Version);
    }
}
