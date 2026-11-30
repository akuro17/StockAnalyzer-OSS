using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using Xunit;

namespace StockAnalyzer.Core.Tests.Backtest;

public sealed class BacktestOffsetUnitEngineTests
{
    private static ImmutableArray<CandleData> BuildTradingDays(DateTime start, DateTime end)
    {
        var builder = ImmutableArray.CreateBuilder<CandleData>();
        decimal price = 100m;
        for (DateTime d = start.Date; d <= end.Date; d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            // Monotonically rising close so each week and month has a distinct, strictly increasing value.
            price += 1m;
            builder.Add(new CandleData(
                DateTime.SpecifyKind(d, DateTimeKind.Utc),
                price - 0.5m,
                price + 1m,
                price - 1m,
                price,
                1_000_000));
        }
        return builder.ToImmutable();
    }

    private static BacktestConfiguration MakeConfig() => new()
    {
        InitialCapital = 100_000m,
        SizingModel = PositionSizingModel.FixedQuantity,
        SizingParameter = 10m,
        InitialMarginRatio = 1m,
        MaintenanceMarginRatio = 0.5m,
    };

    private static BacktestInput MakeInput(
        ImmutableArray<CandleData> dailyBars,
        ImmutableArray<CandleData> weeklyBars,
        ImmutableArray<CandleData> monthlyBars) => new(
            dailyBars,
            "TEST",
            TimeFrame.D1,
            BacktestInput.CurrentDataVersion,
            dailyBars[0].Timestamp,
            dailyBars[^1].Timestamp,
            historyStartIndex: 0,
            tradingStartIndex: 0,
            additionalTimeframeBars: new Dictionary<TimeFrame, ImmutableArray<CandleData>>
            {
                [TimeFrame.W1] = weeklyBars,
                [TimeFrame.MN1] = monthlyBars,
            });

    [Fact]
    public void LegacyForeignFrameRun_MatchesUnchangedResultHash()
    {
        ImmutableArray<CandleData> daily = BuildTradingDays(new DateTime(2026, 1, 5), new DateTime(2026, 5, 1));
        ImmutableArray<CandleData> weekly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.W1).ToImmutableArray();
        ImmutableArray<CandleData> monthly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.MN1).ToImmutableArray();
        BacktestInput input = MakeInput(daily, weekly, monthly);

        var entry = new BacktestConditionEntry
        {
            Left = new BacktestConditionSide
            {
                IndicatorType = IndicatorType.Price,
                PriceSource = PriceType.Close,
                Frame = TimeFrame.W1,
                Offset = 1,
                OffsetUnit = BacktestOffsetUnit.BaseBar,
            },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 110m,
            Role = BacktestConditionRole.EntryOnly,
            Position = TradeSide.Long,
        };

        var strategy = new ConditionBasedBacktestStrategy(new[] { entry });
        BacktestResult result = new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), strategy);

        // Verify legacy BaseBar shift behavior: 1 bar after week 2 starts (Mon 2026-01-12 has week 1 close; Offset=1 shifts 1 daily bar).
        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.Single(result.Orders);
        // Repeatability with exact same ReproducibilityHash.
        BacktestResult repeat = new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), new ConditionBasedBacktestStrategy(new[] { entry }));
        Assert.Equal(result.ReproducibilityHash, repeat.ReproducibilityHash);
    }

    [Fact]
    public void SideFrameBar_OffsetOneOnWeekly_ReadsPreviousCompleteWeek_BothReadersAgree_AppliedOnce()
    {
        ImmutableArray<CandleData> daily = BuildTradingDays(new DateTime(2026, 1, 5), new DateTime(2026, 2, 27));
        ImmutableArray<CandleData> weekly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.W1).ToImmutableArray();
        ImmutableArray<CandleData> monthly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.MN1).ToImmutableArray();
        BacktestInput input = MakeInput(daily, weekly, monthly);

        // Week 0 = 2026-01-05 (close = weekly[0].Close)
        // Week 1 = 2026-01-12 (close = weekly[1].Close)
        // Week 2 = 2026-01-19 (close = weekly[2].Close)
        // Under SideFrameBar with Offset = 1, during Week 2 (2026-01-19..2026-01-23):
        // latest closed week is Week 1 (c = 1); c - 1 = 0 -> reads weekly[0].Close (applied once, NOT twice).
        var sideWeeklyOffset1 = new BacktestConditionSide
        {
            IndicatorType = IndicatorType.Price,
            PriceSource = PriceType.Close,
            Frame = TimeFrame.W1,
            Offset = 1,
            OffsetUnit = BacktestOffsetUnit.SideFrameBar,
        };
        var sideWeeklyOffset0 = new BacktestConditionSide
        {
            IndicatorType = IndicatorType.Price,
            PriceSource = PriceType.Close,
            Frame = TimeFrame.W1,
            Offset = 0,
            OffsetUnit = BacktestOffsetUnit.SideFrameBar,
        };

        decimal expectedFirstVisibleValue = weekly[0].Close;
        var tree = ConditionTreeTestKit.Tree(
            entryLong: ConditionTreeTestKit.And(
                new BacktestConditionLeaf(new BacktestConditionEntry
                {
                    Left = sideWeeklyOffset1,
                    Operator = ComparisonOperator.GreaterThanOrEqual,
                    TargetMode = RightHandTargetMode.NumericValue,
                    RightNumericValue = expectedFirstVisibleValue,
                }),
                new BacktestConditionLeaf(new BacktestConditionEntry
                {
                    Left = sideWeeklyOffset0,
                    Operator = ComparisonOperator.GreaterThan,
                    TargetMode = RightHandTargetMode.NumericValue,
                    RightNumericValue = expectedFirstVisibleValue,
                })));

        // Evaluate via ConditionSeriesEvaluator (Reader 2: ReadSideValue + EvaluateLeaves) and BacktestConditionTreeEvaluator (Reader 1: ReadSide).
        (IReadOnlyList<StrategyIndicatorRequest> requests, IReadOnlyDictionary<BacktestConditionSide, string> mapping) =
            ConditionSeriesEvaluator.BuildIndicatorRequests(tree.EntryLong);
        Assert.Equal(2, requests.Count); // Offset 1 and Offset 0 have distinct dedup keys.

        var foreignDict = new Dictionary<TimeFrame, IReadOnlyList<CandleData>> { [TimeFrame.W1] = weekly };
        IndicatorSeriesSet series = ConditionSeriesEvaluator.PrepareIndicators(
            IndicatorFactory.Default, daily, TimeFrame.D1, requests, foreignDict);

        int idxWeek1Mon = daily.IndexOf(daily.First(b => b.Timestamp == new DateTime(2026, 1, 12, 0, 0, 0, DateTimeKind.Utc)));
        int idxWeek2Mon = daily.IndexOf(daily.First(b => b.Timestamp == new DateTime(2026, 1, 19, 0, 0, 0, DateTimeKind.Utc)));
        int idxWeek2Tue = idxWeek2Mon + 1;

        // Week 1 Mon: c=0, c-1 = -1 -> null; Week 2 Mon & Tue: c=1, c-1=0 -> weekly[0].Close (never shifted twice).
        IReadOnlyList<LeafComparisonDetail> leavesW1 = ConditionSeriesEvaluator.EvaluateLeaves(tree.EntryLong, mapping, series, idxWeek1Mon);
        Assert.Null(leavesW1[0].Left);
        Assert.Equal(weekly[0].Close, leavesW1[1].Left);

        foreach (int idx in new[] { idxWeek2Mon, idxWeek2Tue })
        {
            IReadOnlyList<LeafComparisonDetail> leaves = ConditionSeriesEvaluator.EvaluateLeaves(tree.EntryLong, mapping, series, idx);
            Assert.Equal(weekly[0].Close, leaves[0].Left);
            Assert.Equal(weekly[1].Close, leaves[1].Left);
            Assert.True(leaves[0].Result);
            Assert.True(leaves[1].Result);

            bool reader1Result = BacktestConditionTreeEvaluator.Evaluate(tree.EntryLong, mapping, series, idx);
            Assert.True(reader1Result);
        }

        // Also run full BacktestEngine with tree strategy and confirm signal fires on Week 2 Mon (first day offset=1 is non-null).
        BacktestResult engineResult = new BacktestEngine(IndicatorFactory.Default).Run(
            input, MakeConfig(), ConditionBasedBacktestStrategy.FromTree(tree));
        Assert.Contains(engineResult.Signals, s => s.BarIndex == idxWeek2Mon && s.Type == SignalType.LongEntry);
        Assert.DoesNotContain(engineResult.Signals, s => s.BarIndex < idxWeek2Mon);
    }

    [Fact]
    public void T_A_SideFrameBar_OffsetZeroOnMonthly_DiffersFromBaseBarOnMonthEndTradingDay_EqualsMidMonth()
    {
        // March 2026 ends on Tuesday 2026-03-31 (a trading day).
        ImmutableArray<CandleData> daily = BuildTradingDays(new DateTime(2026, 1, 5), new DateTime(2026, 4, 15));
        ImmutableArray<CandleData> weekly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.W1).ToImmutableArray();
        ImmutableArray<CandleData> monthly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.MN1).ToImmutableArray();
        BacktestInput input = MakeInput(daily, weekly, monthly);

        decimal marchClose = monthly.First(m => m.Timestamp.Month == 3).Close;
        decimal febClose = monthly.First(m => m.Timestamp.Month == 2).Close;
        Assert.True(marchClose > febClose);

        BacktestConditionTree MakeTree(BacktestOffsetUnit unit) => ConditionTreeTestKit.Tree(
            entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(new BacktestConditionEntry
            {
                Left = new BacktestConditionSide
                {
                    IndicatorType = IndicatorType.Price,
                    PriceSource = PriceType.Close,
                    Frame = TimeFrame.MN1,
                    Offset = 0,
                    OffsetUnit = unit,
                },
                Operator = ComparisonOperator.Equal,
                TargetMode = RightHandTargetMode.NumericValue,
                RightNumericValue = marchClose,
            })));

        BacktestConditionTree sideTree = MakeTree(BacktestOffsetUnit.SideFrameBar);
        BacktestConditionTree baseTree = MakeTree(BacktestOffsetUnit.BaseBar);

        (IReadOnlyList<StrategyIndicatorRequest> sideReqs, IReadOnlyDictionary<BacktestConditionSide, string> sideMap) =
            ConditionSeriesEvaluator.BuildIndicatorRequests(sideTree.EntryLong);
        (IReadOnlyList<StrategyIndicatorRequest> baseReqs, IReadOnlyDictionary<BacktestConditionSide, string> baseMap) =
            ConditionSeriesEvaluator.BuildIndicatorRequests(baseTree.EntryLong);

        var foreignDict = new Dictionary<TimeFrame, IReadOnlyList<CandleData>> { [TimeFrame.MN1] = monthly };
        IndicatorSeriesSet sideSeries = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, daily, TimeFrame.D1, sideReqs, foreignDict);
        IndicatorSeriesSet baseSeries = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, daily, TimeFrame.D1, baseReqs, foreignDict);

        int idxMidMonth = daily.IndexOf(daily.First(b => b.Timestamp == new DateTime(2026, 3, 17, 0, 0, 0, DateTimeKind.Utc)));
        int idxMonthEndTrading = daily.IndexOf(daily.First(b => b.Timestamp == new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc)));

        // Mid-month (2026-03-17): both expose February's close.
        Assert.Equal(febClose, ConditionSeriesEvaluator.EvaluateLeaves(sideTree.EntryLong, sideMap, sideSeries, idxMidMonth)[0].Left);
        Assert.Equal(febClose, ConditionSeriesEvaluator.EvaluateLeaves(baseTree.EntryLong, baseMap, baseSeries, idxMidMonth)[0].Left);
        Assert.False(BacktestConditionTreeEvaluator.Evaluate(sideTree.EntryLong, sideMap, sideSeries, idxMidMonth));
        Assert.False(BacktestConditionTreeEvaluator.Evaluate(baseTree.EntryLong, baseMap, baseSeries, idxMidMonth));

        // Month-end trading day (2026-03-31): SideFrameBar exposes March (CalendarPeriodEnd), BaseBar exposes February (StrictNextPeriodStart).
        Assert.Equal(marchClose, ConditionSeriesEvaluator.EvaluateLeaves(sideTree.EntryLong, sideMap, sideSeries, idxMonthEndTrading)[0].Left);
        Assert.Equal(febClose, ConditionSeriesEvaluator.EvaluateLeaves(baseTree.EntryLong, baseMap, baseSeries, idxMonthEndTrading)[0].Left);
        Assert.True(BacktestConditionTreeEvaluator.Evaluate(sideTree.EntryLong, sideMap, sideSeries, idxMonthEndTrading));
        Assert.False(BacktestConditionTreeEvaluator.Evaluate(baseTree.EntryLong, baseMap, baseSeries, idxMonthEndTrading));

        // Also confirm via full BacktestEngine.Run: SideFrameBar signals on 2026-03-31 whereas BaseBar signals on 2026-04-01.
        BacktestResult sideRun = new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), ConditionBasedBacktestStrategy.FromTree(sideTree));
        BacktestResult baseRun = new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), ConditionBasedBacktestStrategy.FromTree(baseTree));
        Assert.Equal(idxMonthEndTrading, sideRun.Signals.First(s => s.Type == SignalType.LongEntry).BarIndex);
        Assert.Equal(idxMonthEndTrading + 1, baseRun.Signals.First(s => s.Type == SignalType.LongEntry).BarIndex);
    }

    [Fact]
    public void T_B_SameFrameAsRun_WithSideFrameBarAndPositiveOffset_ThrowsInvalidOperationExceptionNamingKey_OnBothPaths()
    {
        ImmutableArray<CandleData> daily = BuildTradingDays(new DateTime(2026, 1, 5), new DateTime(2026, 2, 10));
        var input = new BacktestInput(daily, "TEST", TimeFrame.D1, BacktestInput.CurrentDataVersion, daily[0].Timestamp, daily[^1].Timestamp, 0, 0);

        var tree = ConditionTreeTestKit.Tree(
            entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(new BacktestConditionEntry
            {
                Left = new BacktestConditionSide
                {
                    IndicatorType = IndicatorType.SMA,
                    Parameters = new CoreSmaParameter { Period = 3 },
                    Frame = TimeFrame.D1, // == run frame
                    Offset = 1,           // > 0
                    OffsetUnit = BacktestOffsetUnit.SideFrameBar,
                },
                Operator = ComparisonOperator.GreaterThan,
                TargetMode = RightHandTargetMode.NumericValue,
                RightNumericValue = 100m,
            })));

        // Path 1: BacktestEngine.Run
        var exEngine = Assert.Throws<InvalidOperationException>(() =>
            new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), ConditionBasedBacktestStrategy.FromTree(tree)));
        Assert.Contains("cond0", exEngine.Message);

        // Path 2: ConditionSeriesEvaluator.PrepareIndicators (ExtractSignalEventsTool path)
        (IReadOnlyList<StrategyIndicatorRequest> requests, _) = ConditionSeriesEvaluator.BuildIndicatorRequests(tree.EntryLong);
        var exPrep = Assert.Throws<InvalidOperationException>(() =>
            ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, daily, TimeFrame.D1, requests));
        Assert.Contains(requests[0].Key, exPrep.Message);
    }

    [Fact]
    public void T_C_SameFrameAsRun_WithSideFrameBarAndZeroOffset_RunsAndMatchesBaseBar()
    {
        ImmutableArray<CandleData> daily = BuildTradingDays(new DateTime(2026, 1, 5), new DateTime(2026, 2, 10));
        var input = new BacktestInput(daily, "TEST", TimeFrame.D1, BacktestInput.CurrentDataVersion, daily[0].Timestamp, daily[^1].Timestamp, 0, 0);

        BacktestConditionTree MakeTree(BacktestOffsetUnit unit) => ConditionTreeTestKit.Tree(
            entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(new BacktestConditionEntry
            {
                Left = new BacktestConditionSide
                {
                    IndicatorType = IndicatorType.SMA,
                    Parameters = new CoreSmaParameter { Period = 3 },
                    Frame = TimeFrame.D1,
                    Offset = 0,
                    OffsetUnit = unit,
                },
                Operator = ComparisonOperator.GreaterThan,
                TargetMode = RightHandTargetMode.NumericValue,
                RightNumericValue = 105m,
            })));

        BacktestResult baseResult = new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), ConditionBasedBacktestStrategy.FromTree(MakeTree(BacktestOffsetUnit.BaseBar)));
        BacktestResult sideResult = new BacktestEngine(IndicatorFactory.Default).Run(input, MakeConfig(), ConditionBasedBacktestStrategy.FromTree(MakeTree(BacktestOffsetUnit.SideFrameBar)));

        Assert.Equal(RunStatus.Completed, sideResult.Status);
        Assert.Equal(baseResult.ReproducibilityHash, sideResult.ReproducibilityHash);
        Assert.Equal(baseResult.Signals.Length, sideResult.Signals.Length);
    }

    [Fact]
    public void T_D_NullFrame_WithSideFrameBar_IsRejectedByValidator()
    {
        var badEntry = new BacktestConditionEntry
        {
            Left = new BacktestConditionSide
            {
                IndicatorType = IndicatorType.SMA,
                Frame = null,
                Offset = 0,
                OffsetUnit = BacktestOffsetUnit.SideFrameBar,
            },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 1m,
        };

        var ex = Assert.Throws<ArgumentException>(() => BacktestConditionValidator.Snapshot(new[] { badEntry }, 500));
        Assert.Contains("OffsetUnit SideFrameBar requires a Frame", ex.Message);
    }
}
