using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Screener;
using Xunit;

namespace StockAnalyzer.Core.Tests.Backtest;

/// <summary>
/// End-to-end parity tests proving that <see cref="ScreenerBacktestConditionBridge.Convert"/> produces a
/// <see cref="BacktestConditionTree"/> whose per-bar indicator values and boolean evaluations match the
/// Screener (<see cref="ScreenerConditionTreeEvaluator.EvaluateOnBars"/> with <c>CompleteBarsOnly = true</c>).
/// <para>
/// Complete Screener-parity guarantee applies ONLY when <c>primaryFrame == TimeFrame.D1</c> and
/// <c>CompleteBarsOnly == true</c>.
/// </para>
/// </summary>
public sealed class ScreenerBacktestParityTests
{
    private static ImmutableArray<CandleData> BuildDailyHistory()
    {
        // >= 400 weekday-only bars spanning 2025-01-02 through 2026-09-30 (includes multiple Fridays, Mondays,
        // and month-end trading days such as 2026-03-31 Tue, 2026-04-30 Thu, 2026-06-30 Tue, 2026-07-31 Fri).
        var builder = ImmutableArray.CreateBuilder<CandleData>();
        int idx = 0;
        for (DateTime d = new(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc);
             d <= new DateTime(2026, 9, 30, 0, 0, 0, DateTimeKind.Utc);
             d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            // Deterministic non-monotonic wave + upward drift so crossovers and OHLC spreads are realistic.
            decimal trend = 100m + (idx * 0.25m);
            decimal wave = ((idx % 11) - 5) * 1.4m;
            decimal close = trend + wave;
            decimal open = close + (((idx % 3) - 1) * 0.8m);
            decimal high = Math.Max(open, close) + 1.5m + (idx % 4) * 0.3m;
            decimal low = Math.Min(open, close) - 1.5m - ((idx + 1) % 4) * 0.3m;
            long volume = 500_000L + (idx * 1_000L);
            builder.Add(new CandleData(d, open, high, low, close, volume));
            idx++;
        }

        return builder.ToImmutable();
    }

    private static IScreenerBarSet BuildScreenerAsOfBarSet(
        IReadOnlyList<CandleData> fullDaily,
        DateOnly asOfDate,
        params TimeFrame[] frames)
    {
        IReadOnlyList<CandleData> cut = AsOfCandleWindow.CutAt(fullDaily, asOfDate);
        DateTime reference = TimeFrameAggregator.ReferenceDate(fullDaily[^1].Timestamp, asOfDate);
        var byFrame = new Dictionary<TimeFrame, IReadOnlyList<CandleData>>();

        foreach (TimeFrame frame in frames.Distinct())
        {
            IReadOnlyList<CandleData> window = AsOfCandleWindow.BuildFromCut(cut, frame, 0);
            if (window.Count > 0
                && TimeFrameAggregator.IsPeriodFrame(frame)
                && TimeFrameAggregator.IsPartialPeriod(window[^1].Timestamp, frame, reference))
            {
                window = window.Take(window.Count - 1).ToList();
            }

            byFrame[frame] = window;
        }

        return new ScreenerBarSet(byFrame);
    }

    private static ScreenerIndicatorSideConfig Side(
        IndicatorType type,
        TimeFrame frame,
        int offset = 0,
        string outputName = IndicatorResult.MainSeriesName,
        Dictionary<string, object>? parameters = null) => new()
        {
            CategoryType = ScreenerItemCategoryType.Indicator,
            IndicatorType = type,
            TimeFrame = frame,
            Offset = offset,
            OutputName = outputName,
            Parameters = parameters ?? new Dictionary<string, object>(),
        };

    private static ScreenerConditionLeaf Leaf(
        ScreenerIndicatorSideConfig left,
        ComparisonOperator op,
        RightHandTargetMode targetMode,
        decimal rightNumeric = 0m,
        ScreenerIndicatorSideConfig? right = null) => new(new ScreenerIndicatorEntry
        {
            IsEnabled = true,
            LeftHand = left,
            Operator = op,
            TargetMode = targetMode,
            RightNumericValue = rightNumeric,
            RightHand = right ?? new ScreenerIndicatorSideConfig(),
        });

    private static decimal? EvalScreenerSide(ScreenerIndicatorSideConfig side, IScreenerBarSet barSet)
    {
        TimeFrame frame = ScreenerSideFrames.FrameOf(side);
        return ScreenerValueExtractor.Default.ExtractValueNullableOnSideFrame(side, barSet.GetCore(frame), default, null);
    }

    private static (BacktestConditionTree Tree, IReadOnlyDictionary<BacktestConditionSide, string> Mapping, IndicatorSeriesSet Series)
        PrepareBacktest(
            IScreenerConditionNode screenerRoot,
            ImmutableArray<CandleData> daily,
            IReadOnlyDictionary<TimeFrame, IReadOnlyList<CandleData>> foreignBars)
    {
        ScreenerToBacktestConversionResult converted = ScreenerBacktestConditionBridge.Convert(
            screenerRoot,
            TimeFrame.D1,
            BacktestConditionSection.Entry,
            TradeSide.Long,
            new BacktestSettings());
        Assert.True(converted.Success, string.Join("; ", converted.Issues.Select(i => $"{i.Path}:{i.Code}:{i.Message}")));
        BacktestConditionTree tree = converted.Tree!;
        (IReadOnlyList<StrategyIndicatorRequest> requests, IReadOnlyDictionary<BacktestConditionSide, string> mapping) =
            ConditionSeriesEvaluator.BuildIndicatorRequests(tree.EntryLong);
        IndicatorSeriesSet series = ConditionSeriesEvaluator.PrepareIndicators(
            IndicatorFactory.Default, daily, TimeFrame.D1, requests, foreignBars);
        return (tree, mapping, series);
    }

    private static IReadOnlyList<ScreenerIndicatorEntry> FlattenEnabledLeaves(IScreenerConditionNode node)
    {
        var list = new List<ScreenerIndicatorEntry>();
        Collect(node, list);
        return list;

        static void Collect(IScreenerConditionNode current, List<ScreenerIndicatorEntry> acc)
        {
            switch (current)
            {
                case ScreenerConditionLeaf leaf when leaf.Entry.IsEnabled:
                    acc.Add(leaf.Entry);
                    break;
                case ScreenerConditionGroup group:
                    foreach (IScreenerConditionNode child in group.Children) Collect(child, acc);
                    break;
            }
        }
    }

    [Fact]
    public void Parity_AllCoreConditionShapes_MatchValuesAndBooleansAcrossDatesIncludingMonthEndTradingDay()
    {
        ImmutableArray<CandleData> daily = BuildDailyHistory();
        Assert.True(daily.Length >= 400);

        IReadOnlyList<CandleData> weekly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.W1);
        IReadOnlyList<CandleData> monthly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.MN1);
        var foreignBars = new Dictionary<TimeFrame, IReadOnlyList<CandleData>>
        {
            [TimeFrame.W1] = weekly,
            [TimeFrame.MN1] = monthly,
        };

        // Evaluation dates: Friday, Monday, mid-month, and month-end trading days (2026-03-31 Tue, 2026-07-31 Fri).
        DateTime[] evalDates =
        {
            new(2026, 3, 27, 0, 0, 0, DateTimeKind.Utc), // Friday
            new(2026, 3, 30, 0, 0, 0, DateTimeKind.Utc), // Monday
            new(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc), // Month-end trading day (Tuesday)
            new(2026, 4, 15, 0, 0, 0, DateTimeKind.Utc), // Mid-month Wednesday
            new(2026, 7, 31, 0, 0, 0, DateTimeKind.Utc), // Month-end trading day (Friday)
        };
        int[] evalIndices = evalDates.Select(d => daily.IndexOf(daily.First(b => b.Timestamp == d))).ToArray();

        var sma5 = new Dictionary<string, object> { ["Period"] = 5 };
        var sma3 = new Dictionary<string, object> { ["Period"] = 3 };
        var ema4 = new Dictionary<string, object> { ["Period"] = 4 };

        IScreenerConditionNode[] cases =
        {
            // D1-only Offset 0 & Offset 3
            Leaf(Side(IndicatorType.SMA, TimeFrame.D1, offset: 0, parameters: sma5), ComparisonOperator.GreaterThan, RightHandTargetMode.NumericValue, 150m),
            Leaf(Side(IndicatorType.SMA, TimeFrame.D1, offset: 3, parameters: sma5), ComparisonOperator.LessThan, RightHandTargetMode.NumericValue, 190m),
            // W1 Offset 0, 1, 2
            Leaf(Side(IndicatorType.SMA, TimeFrame.W1, offset: 0, parameters: sma3), ComparisonOperator.GreaterThan, RightHandTargetMode.NumericValue, 150m),
            Leaf(Side(IndicatorType.SMA, TimeFrame.W1, offset: 1, parameters: sma3), ComparisonOperator.GreaterThan, RightHandTargetMode.NumericValue, 150m),
            Leaf(Side(IndicatorType.EMA, TimeFrame.W1, offset: 2, parameters: ema4), ComparisonOperator.GreaterThan, RightHandTargetMode.NumericValue, 145m),
            // MN1 Offset 0 & 1
            Leaf(Side(IndicatorType.Price, TimeFrame.MN1, offset: 0, outputName: nameof(PriceType.Close)), ComparisonOperator.GreaterThan, RightHandTargetMode.NumericValue, 170m),
            Leaf(Side(IndicatorType.SMA, TimeFrame.MN1, offset: 1, parameters: sma3), ComparisonOperator.GreaterThan, RightHandTargetMode.NumericValue, 140m),
            // Price(High) side vs Indicator right side
            Leaf(
                Side(IndicatorType.Price, TimeFrame.D1, offset: 0, outputName: nameof(PriceType.High)),
                ComparisonOperator.GreaterThan,
                RightHandTargetMode.Indicator,
                right: Side(IndicatorType.SMA, TimeFrame.W1, offset: 1, parameters: sma3)),
            // AND / OR nested tree
            new ScreenerConditionGroup(
                LogicalOperator.Or,
                ImmutableArray.Create<IScreenerConditionNode>(
                    new ScreenerConditionGroup(
                        LogicalOperator.And,
                        ImmutableArray.Create<IScreenerConditionNode>(
                            Leaf(Side(IndicatorType.Price, TimeFrame.MN1, offset: 0, outputName: nameof(PriceType.Close)), ComparisonOperator.GreaterThan, RightHandTargetMode.NumericValue, 175m),
                            Leaf(Side(IndicatorType.SMA, TimeFrame.W1, offset: 1, parameters: sma3), ComparisonOperator.LessThan, RightHandTargetMode.NumericValue, 220m)),
                        "MonthlyAndWeekly"),
                    Leaf(Side(IndicatorType.SMA, TimeFrame.D1, offset: 2, parameters: sma5), ComparisonOperator.GreaterThan, RightHandTargetMode.NumericValue, 195m))),
        };

        foreach (IScreenerConditionNode screenerTree in cases)
        {
            (BacktestConditionTree btTree, IReadOnlyDictionary<BacktestConditionSide, string> mapping, IndicatorSeriesSet series) =
                PrepareBacktest(screenerTree, daily, foreignBars);
            IReadOnlyList<ScreenerIndicatorEntry> screenerLeaves = FlattenEnabledLeaves(screenerTree);

            foreach (int barIdx in evalIndices)
            {
                DateOnly asOf = DateOnly.FromDateTime(daily[barIdx].Timestamp);
                IScreenerBarSet barSet = BuildScreenerAsOfBarSet(daily, asOf, TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1);

                bool screenerBool = ScreenerConditionTreeEvaluator.EvaluateOnBars(screenerTree, barSet, default);
                bool btBool = BacktestConditionTreeEvaluator.Evaluate(btTree.EntryLong, mapping, series, barIdx);
                Assert.Equal(screenerBool, btBool);

                IReadOnlyList<LeafComparisonDetail> btLeaves = ConditionSeriesEvaluator.EvaluateLeaves(
                    btTree.EntryLong, mapping, series, barIdx);
                Assert.Equal(screenerLeaves.Count, btLeaves.Count);

                for (int i = 0; i < screenerLeaves.Count; i++)
                {
                    ScreenerIndicatorEntry sEntry = screenerLeaves[i];
                    decimal? sLeft = EvalScreenerSide(sEntry.LeftHand, barSet);
                    decimal? sRight = sEntry.TargetMode == RightHandTargetMode.NumericValue
                        ? sEntry.RightNumericValue
                        : EvalScreenerSide(sEntry.RightHand, barSet);
                    bool sMet = sEntry.IsMetOnBars(barSet, default);

                    Assert.Equal(sLeft, btLeaves[i].Left);
                    Assert.Equal(sRight, btLeaves[i].Right);
                    Assert.Equal(sMet, btLeaves[i].Result);
                }
            }
        }
    }

    [Fact]
    public void NegativeControl_SameTreeWithBaseBarOffsetUnit_DiffersFromScreener()
    {
        ImmutableArray<CandleData> daily = BuildDailyHistory();
        IReadOnlyList<CandleData> weekly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.W1);
        IReadOnlyList<CandleData> monthly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.MN1);
        var foreignBars = new Dictionary<TimeFrame, IReadOnlyList<CandleData>>
        {
            [TimeFrame.W1] = weekly,
            [TimeFrame.MN1] = monthly,
        };

        // Case 1: W1 Offset=1 (week-unit vs base-bar-unit)
        ScreenerConditionLeaf w1Leaf = Leaf(
            Side(IndicatorType.Price, TimeFrame.W1, offset: 1, outputName: nameof(PriceType.Close)),
            ComparisonOperator.GreaterThan,
            RightHandTargetMode.NumericValue,
            0m);

        var handBuiltBaseBarW1 = ConditionTreeTestKit.Tree(
            entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(new BacktestConditionEntry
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
                RightNumericValue = 0m,
            })));

        (IReadOnlyList<StrategyIndicatorRequest> reqsW1, IReadOnlyDictionary<BacktestConditionSide, string> mapW1) =
            ConditionSeriesEvaluator.BuildIndicatorRequests(handBuiltBaseBarW1.EntryLong);
        IndicatorSeriesSet seriesW1 = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, daily, TimeFrame.D1, reqsW1, foreignBars);

        int idx2026_03_31_w1 = daily.IndexOf(daily.First(b => b.Timestamp == new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc)));
        IScreenerBarSet barSetTue = BuildScreenerAsOfBarSet(daily, new DateOnly(2026, 3, 31), TimeFrame.D1, TimeFrame.W1);
        decimal? screenerW1 = EvalScreenerSide(w1Leaf.Entry.LeftHand, barSetTue);
        decimal? baseBarW1 = ConditionSeriesEvaluator.EvaluateLeaves(handBuiltBaseBarW1.EntryLong, mapW1, seriesW1, idx2026_03_31_w1)[0].Left;
        Assert.NotEqual(screenerW1, baseBarW1);

        // Case 2: MN1 Offset=0 on month-end trading day 2026-03-31 (CalendarPeriodEnd vs StrictNextPeriodStart)
        ScreenerConditionLeaf mn1Leaf = Leaf(
            Side(IndicatorType.Price, TimeFrame.MN1, offset: 0, outputName: nameof(PriceType.Close)),
            ComparisonOperator.GreaterThan,
            RightHandTargetMode.NumericValue,
            0m);

        var handBuiltBaseBarMn1 = ConditionTreeTestKit.Tree(
            entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(new BacktestConditionEntry
            {
                Left = new BacktestConditionSide
                {
                    IndicatorType = IndicatorType.Price,
                    PriceSource = PriceType.Close,
                    Frame = TimeFrame.MN1,
                    Offset = 0,
                    OffsetUnit = BacktestOffsetUnit.BaseBar,
                },
                Operator = ComparisonOperator.GreaterThan,
                TargetMode = RightHandTargetMode.NumericValue,
                RightNumericValue = 0m,
            })));

        (IReadOnlyList<StrategyIndicatorRequest> reqsMn1, IReadOnlyDictionary<BacktestConditionSide, string> mapMn1) =
            ConditionSeriesEvaluator.BuildIndicatorRequests(handBuiltBaseBarMn1.EntryLong);
        IndicatorSeriesSet seriesMn1 = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, daily, TimeFrame.D1, reqsMn1, foreignBars);

        int idx2026_03_31 = daily.IndexOf(daily.First(b => b.Timestamp == new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc)));
        IScreenerBarSet barSetMonthEnd = BuildScreenerAsOfBarSet(daily, new DateOnly(2026, 3, 31), TimeFrame.D1, TimeFrame.MN1);
        decimal? screenerMn1 = EvalScreenerSide(mn1Leaf.Entry.LeftHand, barSetMonthEnd);
        decimal? baseBarMn1 = ConditionSeriesEvaluator.EvaluateLeaves(handBuiltBaseBarMn1.EntryLong, mapMn1, seriesMn1, idx2026_03_31)[0].Left;
        Assert.NotEqual(screenerMn1, baseBarMn1);
    }

    [Fact]
    public void Characterization_AllPriceTypes_MatchBetweenScreenerAndBacktest()
    {
        ImmutableArray<CandleData> daily = BuildDailyHistory();
        IReadOnlyList<CandleData> weekly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.W1);
        IReadOnlyList<CandleData> monthly = TimeFrameAggregator.AggregateToPeriodStart(daily, TimeFrame.MN1);
        var foreignBars = new Dictionary<TimeFrame, IReadOnlyList<CandleData>>
        {
            [TimeFrame.W1] = weekly,
            [TimeFrame.MN1] = monthly,
        };

        DateTime[] evalDates =
        {
            new(2026, 3, 27, 0, 0, 0, DateTimeKind.Utc), // Friday
            new(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc), // Month-end trading day
            new(2026, 4, 15, 0, 0, 0, DateTimeKind.Utc), // Mid-month
        };
        int[] evalIndices = evalDates.Select(d => daily.IndexOf(daily.First(b => b.Timestamp == d))).ToArray();

        foreach (PriceType priceType in Enum.GetValues<PriceType>())
        {
            foreach ((TimeFrame frame, int offset) in new[]
            {
                (TimeFrame.D1, 0),
                (TimeFrame.D1, 2),
                (TimeFrame.W1, 0),
                (TimeFrame.W1, 1),
                (TimeFrame.MN1, 0),
            })
            {
                ScreenerIndicatorSideConfig sSide = Side(
                    IndicatorType.Price,
                    frame,
                    offset: offset,
                    outputName: priceType.ToString());
                ScreenerConditionLeaf leaf = Leaf(
                    sSide,
                    ComparisonOperator.GreaterThan,
                    RightHandTargetMode.NumericValue,
                    0m);

                (BacktestConditionTree btTree, IReadOnlyDictionary<BacktestConditionSide, string> mapping, IndicatorSeriesSet series) =
                    PrepareBacktest(leaf, daily, foreignBars);

                foreach (int barIdx in evalIndices)
                {
                    DateOnly asOf = DateOnly.FromDateTime(daily[barIdx].Timestamp);
                    IScreenerBarSet barSet = BuildScreenerAsOfBarSet(daily, asOf, TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1);

                    decimal? screenerVal = EvalScreenerSide(sSide, barSet);
                    decimal? btVal = ConditionSeriesEvaluator.EvaluateLeaves(btTree.EntryLong, mapping, series, barIdx)[0].Left;

                    Assert.True(
                        screenerVal == btVal,
                        $"PriceType={priceType}, Frame={frame}, Offset={offset}, Date={asOf:yyyy-MM-dd}: Screener={screenerVal}, Backtest={btVal}");

                    bool screenerBool = ScreenerConditionTreeEvaluator.EvaluateOnBars(leaf, barSet, default);
                    bool btBool = BacktestConditionTreeEvaluator.Evaluate(btTree.EntryLong, mapping, series, barIdx);
                    Assert.Equal(screenerBool, btBool);
                }
            }
        }
    }
}
