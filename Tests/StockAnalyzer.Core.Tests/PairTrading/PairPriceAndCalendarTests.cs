#nullable enable

using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairPriceAndCalendarTests
{
    private static PairRawBar MakeBar(
        DateOnly date,
        decimal close,
        decimal? open = null,
        decimal? splitFactor = 0m,
        decimal? rawDividend = 0m) =>
        new PairRawBar(
            TradingDate: date,
            RawOpen: open,
            RawHigh: close,
            RawLow: close,
            RawClose: close,
            Volume: 1_000L,
            SplitFactor: splitFactor,
            RawDividend: rawDividend);

    [Fact]
    public async Task EmptyPairRawBarSource_ReturnsEmptyImmutableArray()
    {
        ImmutableArray<PairRawBar> bars = await EmptyPairRawBarSource.Instance.ReadPairRawBarsAsync(
            "AAPL",
            new DateOnly(2025, 1, 1),
            new DateOnly(2025, 12, 31));

        Assert.True(bars.IsEmpty);
    }

    [Fact]
    public async Task EmptyPairRawBarSource_InvalidDateRange_ThrowsArgumentException()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            EmptyPairRawBarSource.Instance.ReadPairRawBarsAsync(
                "AAPL",
                new DateOnly(2025, 12, 31),
                new DateOnly(2025, 1, 1)));
    }

    [Fact]
    public void ReconstructDualPrices_EmptyInput_ReturnsEmpty()
    {
        ImmutableArray<DualPriceBar> result = PairPriceReconstructor.ReconstructDualPrices(ReadOnlySpan<PairRawBar>.Empty);

        Assert.True(result.IsEmpty);
    }

    [Fact]
    public void ReconstructDualPrices_SingleBar_ReturnsSingleObservedDualBar()
    {
        PairRawBar[] raw =
        {
            MakeBar(new DateOnly(2025, 1, 2), close: 125m, open: 124m, splitFactor: 0m, rawDividend: 0m),
        };

        ImmutableArray<DualPriceBar> dual = PairPriceReconstructor.ReconstructDualPrices(raw);

        Assert.Single(dual);
        Assert.Equal(125.0, dual[0].ForwardAdjustedClose, 12);
        Assert.Equal(124m, dual[0].RawOpen);
        Assert.Equal(125m, dual[0].RawClose);
        Assert.Equal(0m, dual[0].RawDividend);
        Assert.True(dual[0].IsObserved);
    }

    [Fact]
    public void ReconstructDualPrices_TwoForOneSplit_RestoresUnadjustedPricesAndPreservesForwardContinuity()
    {
        // Input follows auto_adjust=False Parquet convention (split-adjusted to latest share basis).
        PairRawBar[] raw =
        {
            MakeBar(new DateOnly(2025, 1, 2), close: 50m, open: 49m, splitFactor: 0m, rawDividend: 0m),
            MakeBar(new DateOnly(2025, 1, 3), close: 50m, open: 50m, splitFactor: 2m, rawDividend: 0m),
            MakeBar(new DateOnly(2025, 1, 6), close: 55m, open: 51m, splitFactor: 0m, rawDividend: 0m),
        };

        ImmutableArray<DualPriceBar> dual = PairPriceReconstructor.ReconstructDualPrices(raw);

        Assert.Equal(3, dual.Length);
        Assert.Equal(50.0, dual[0].ForwardAdjustedClose, 12);
        Assert.Equal(50.0, dual[1].ForwardAdjustedClose, 12);
        Assert.Equal(55.0, dual[2].ForwardAdjustedClose, 12);

        Assert.Equal(100m, dual[0].RawClose);
        Assert.Equal(98m, dual[0].RawOpen);
        Assert.Equal(50m, dual[1].RawClose);
        Assert.Equal(50m, dual[1].RawOpen);
        Assert.Equal(55m, dual[2].RawClose);
        Assert.Equal(51m, dual[2].RawOpen);
        Assert.All(dual, bar => Assert.True(bar.IsObserved));
    }

    [Fact]
    public void ReconstructDualPrices_OneForTwoReverseSplit_RestoresUnadjustedPricesAndPreservesForwardContinuity()
    {
        PairRawBar[] raw =
        {
            MakeBar(new DateOnly(2025, 1, 10), close: 200m, open: 198m, splitFactor: 0m, rawDividend: 0m),
            MakeBar(new DateOnly(2025, 1, 13), close: 200m, open: 200m, splitFactor: 0.5m, rawDividend: 0m),
        };

        ImmutableArray<DualPriceBar> dual = PairPriceReconstructor.ReconstructDualPrices(raw);

        Assert.Equal(2, dual.Length);
        Assert.Equal(200.0, dual[0].ForwardAdjustedClose, 12);
        Assert.Equal(200.0, dual[1].ForwardAdjustedClose, 12);

        Assert.Equal(100m, dual[0].RawClose);
        Assert.Equal(99m, dual[0].RawOpen);
        Assert.Equal(200m, dual[1].RawClose);
        Assert.Equal(200m, dual[1].RawOpen);
    }

    [Fact]
    public void ReconstructDualPrices_SameDaySplitAndDividend_RestoresUnadjustedPricesAndPreservesForwardContinuity()
    {
        PairRawBar[] raw =
        {
            MakeBar(new DateOnly(2025, 2, 3), close: 50m, open: 50m, splitFactor: 0m, rawDividend: 0m),
            MakeBar(new DateOnly(2025, 2, 4), close: 49m, open: 49m, splitFactor: 2m, rawDividend: 1m),
            MakeBar(new DateOnly(2025, 2, 5), close: 53.9m, open: 50m, splitFactor: 0m, rawDividend: 0m),
        };

        ImmutableArray<DualPriceBar> dual = PairPriceReconstructor.ReconstructDualPrices(raw);

        Assert.Equal(3, dual.Length);
        Assert.Equal(50.0, dual[0].ForwardAdjustedClose, 12);
        Assert.Equal(50.0, dual[1].ForwardAdjustedClose, 12);
        Assert.Equal(55.0, dual[2].ForwardAdjustedClose, 10);

        Assert.Equal(100m, dual[0].RawClose);
        Assert.Equal(0m, dual[0].RawDividend);
        Assert.Equal(49m, dual[1].RawClose);
        Assert.Equal(1m, dual[1].RawDividend);
        Assert.Equal(53.9m, dual[2].RawClose);
        Assert.Equal(0m, dual[2].RawDividend);
    }

    [Fact]
    public void ReconstructDualPrices_ZeroLookAhead_ForwardAdjustedClosePrefixIsBitwiseIdentical()
    {
        PairRawBar[] full =
        {
            MakeBar(new DateOnly(2025, 3, 3), close: 100m, open: 98m, splitFactor: 0m, rawDividend: 0m),
            MakeBar(new DateOnly(2025, 3, 4), close: 105m, open: 101m, splitFactor: 0m, rawDividend: 1.5m),
            MakeBar(new DateOnly(2025, 3, 5), close: 102m, open: 104m, splitFactor: 0m, rawDividend: 0m),
            MakeBar(new DateOnly(2025, 3, 6), close: 104m, open: 102m, splitFactor: 2m, rawDividend: 0m),
            MakeBar(new DateOnly(2025, 3, 7), close: 100m, open: 104m, splitFactor: 0m, rawDividend: 3m),
        };

        ImmutableArray<DualPriceBar> fullDual = PairPriceReconstructor.ReconstructDualPrices(full);
        ImmutableArray<DualPriceBar> prefixDual = PairPriceReconstructor.ReconstructDualPrices(full.AsSpan(0, 3));

        Assert.Equal(3, prefixDual.Length);
        for (int i = 0; i < prefixDual.Length; i++)
        {
            Assert.Equal(fullDual[i].TradingDate, prefixDual[i].TradingDate);
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(fullDual[i].ForwardAdjustedClose),
                BitConverter.DoubleToInt64Bits(prefixDual[i].ForwardAdjustedClose));
        }
    }

    [Fact]
    public void ReconstructDualPrices_NullRawOpen_IsPreservedWithoutSubstitutingClose()
    {
        PairRawBar[] raw =
        {
            MakeBar(new DateOnly(2025, 4, 1), close: 60m, open: null, splitFactor: 0m, rawDividend: 0m),
            MakeBar(new DateOnly(2025, 4, 2), close: 62m, open: 61m, splitFactor: 2m, rawDividend: 0m),
        };

        ImmutableArray<DualPriceBar> dual = PairPriceReconstructor.ReconstructDualPrices(raw);

        Assert.Null(dual[0].RawOpen);
        Assert.Equal(120m, dual[0].RawClose);
        Assert.Equal(61m, dual[1].RawOpen);
        Assert.Equal(62m, dual[1].RawClose);
    }

    [Fact]
    public void AlignPairSeries_TwoStageCalendar_AppliesInnerJoinAndLocfUnionWithMissingStreakTracking()
    {
        // Common range: 2025-05-02 .. 2025-05-09
        // 2025-05-02: both observed
        // 2025-05-05, 2025-05-06: X missing (2 consecutive missing days)
        // 2025-05-07: both observed (resets streak)
        // 2025-05-08: Y missing (1 missing day)
        // 2025-05-09: both observed
        PairRawBar[] rawY =
        {
            MakeBar(new DateOnly(2025, 5, 1), close: 99m, open: 98m),
            MakeBar(new DateOnly(2025, 5, 2), close: 100m, open: 99.5m),
            MakeBar(new DateOnly(2025, 5, 5), close: 102m, open: 101m),
            MakeBar(new DateOnly(2025, 5, 6), close: 104m, open: 103m),
            MakeBar(new DateOnly(2025, 5, 7), close: 106m, open: 105m),
            MakeBar(new DateOnly(2025, 5, 9), close: 108m, open: 107m),
        };

        PairRawBar[] rawX =
        {
            MakeBar(new DateOnly(2025, 5, 2), close: 200m, open: 199m, rawDividend: 1.5m),
            MakeBar(new DateOnly(2025, 5, 7), close: 205m, open: 204m),
            MakeBar(new DateOnly(2025, 5, 8), close: 207m, open: 206m),
            MakeBar(new DateOnly(2025, 5, 9), close: 210m, open: 209m),
        };

        AlignedPairData aligned = PairPriceReconstructor.AlignPairSeries("AAPL", rawY, "MSFT", rawX);

        Assert.Equal(3, aligned.InnerJoinCount);
        Assert.Equal(6, aligned.UnionCount);
        Assert.Equal(3, aligned.StatisticalBarsY.Length);
        Assert.Equal(3, aligned.StatisticalBarsX.Length);
        Assert.Equal(6, aligned.BacktestBarsY.Length);
        Assert.Equal(6, aligned.BacktestBarsX.Length);
        Assert.Equal(0.5, aligned.MissingRatio, 12);
        Assert.Equal(2, aligned.MaxConsecutiveMissingDays);

        // Verify LOCF on missing X bars (indices 1 and 2 in union: 2025-05-05 and 2025-05-06)
        DualPriceBar locfX1 = aligned.BacktestBarsX[1];
        Assert.Equal(new DateOnly(2025, 5, 5), locfX1.TradingDate);
        Assert.False(locfX1.IsObserved);
        Assert.Null(locfX1.RawOpen);
        Assert.Equal(0m, locfX1.RawDividend);
        Assert.Equal(200m, locfX1.RawClose);
        Assert.Equal(aligned.BacktestBarsX[0].ForwardAdjustedClose, locfX1.ForwardAdjustedClose, 12);

        // Verify LOCF on missing Y bar (index 4 in union: 2025-05-08)
        DualPriceBar locfY = aligned.BacktestBarsY[4];
        Assert.Equal(new DateOnly(2025, 5, 8), locfY.TradingDate);
        Assert.False(locfY.IsObserved);
        Assert.Null(locfY.RawOpen);
        Assert.Equal(0m, locfY.RawDividend);
        Assert.Equal(106m, locfY.RawClose);
    }

    [Fact]
    public void AlignPairSeries_ThreeConsecutiveMissingDays_ReportsMaxConsecutiveMissingDaysThree()
    {
        PairRawBar[] rawY =
        {
            MakeBar(new DateOnly(2025, 6, 2), close: 100m, open: 100m),
            MakeBar(new DateOnly(2025, 6, 3), close: 101m, open: 100m),
            MakeBar(new DateOnly(2025, 6, 4), close: 102m, open: 101m),
            MakeBar(new DateOnly(2025, 6, 5), close: 103m, open: 102m),
            MakeBar(new DateOnly(2025, 6, 6), close: 104m, open: 103m),
        };

        PairRawBar[] rawX =
        {
            MakeBar(new DateOnly(2025, 6, 2), close: 50m, open: 50m),
            MakeBar(new DateOnly(2025, 6, 6), close: 52m, open: 51m),
        };

        AlignedPairData aligned = PairPriceReconstructor.AlignPairSeries("AAPL", rawY, "MSFT", rawX);

        Assert.Equal(2, aligned.InnerJoinCount);
        Assert.Equal(5, aligned.UnionCount);
        Assert.Equal(0.6, aligned.MissingRatio, 12);
        Assert.Equal(3, aligned.MaxConsecutiveMissingDays);
    }

    [Fact]
    public void AlignPairSeries_SingleCommonDay_ReturnsOneInnerAndOneUnionBar()
    {
        PairRawBar[] rawY =
        {
            MakeBar(new DateOnly(2025, 6, 2), close: 100m, open: 99m),
            MakeBar(new DateOnly(2025, 6, 3), close: 101m, open: 100m),
        };

        PairRawBar[] rawX =
        {
            MakeBar(new DateOnly(2025, 6, 3), close: 50m, open: 49m),
            MakeBar(new DateOnly(2025, 6, 4), close: 51m, open: 50m),
        };

        AlignedPairData aligned = PairPriceReconstructor.AlignPairSeries("AAPL", rawY, "MSFT", rawX);

        Assert.Equal(1, aligned.InnerJoinCount);
        Assert.Equal(1, aligned.UnionCount);
        Assert.Equal(0.0, aligned.MissingRatio, 12);
        Assert.Equal(0, aligned.MaxConsecutiveMissingDays);
        Assert.Single(aligned.StatisticalBarsY);
        Assert.Single(aligned.BacktestBarsY);
        Assert.Equal(new DateOnly(2025, 6, 3), aligned.StatisticalBarsY[0].TradingDate);
    }

    [Fact]
    public void AlignPairSeries_OneLegEmpty_ReturnsEmptyWithMissingRatioOne()
    {
        PairRawBar[] rawY =
        {
            MakeBar(new DateOnly(2025, 6, 2), close: 100m, open: 99m),
        };

        AlignedPairData aligned = PairPriceReconstructor.AlignPairSeries("AAPL", rawY, "MSFT", ReadOnlySpan<PairRawBar>.Empty);

        Assert.Equal(0, aligned.InnerJoinCount);
        Assert.Equal(0, aligned.UnionCount);
        Assert.Equal(1.0, aligned.MissingRatio, 12);
        Assert.Equal(0, aligned.MaxConsecutiveMissingDays);
        Assert.True(aligned.StatisticalBarsY.IsEmpty);
        Assert.True(aligned.BacktestBarsX.IsEmpty);
    }

    [Fact]
    public void AlignPairSeries_PreservesCallerOrientationAlongsideCanonicalKey()
    {
        PairRawBar[] rawY =
        {
            MakeBar(new DateOnly(2025, 7, 1), close: 400m, open: 398m),
            MakeBar(new DateOnly(2025, 7, 2), close: 405m, open: 401m),
        };

        PairRawBar[] rawX =
        {
            MakeBar(new DateOnly(2025, 7, 1), close: 200m, open: 199m),
            MakeBar(new DateOnly(2025, 7, 2), close: 202m, open: 200m),
        };

        AlignedPairData aligned = PairPriceReconstructor.AlignPairSeries("  msft ", rawY, " aapl ", rawX);

        Assert.Equal("AAPL__MSFT", aligned.Pair.PairId);
        Assert.Equal("AAPL", aligned.Pair.SymbolA);
        Assert.Equal("MSFT", aligned.Pair.SymbolB);
        Assert.Equal("MSFT", aligned.SymbolY);
        Assert.Equal("AAPL", aligned.SymbolX);
        Assert.Equal(400m, aligned.StatisticalBarsY[0].RawClose);
        Assert.Equal(200m, aligned.StatisticalBarsX[0].RawClose);
    }

    [Fact]
    public void AlignPairSeries_NonOverlappingDateRanges_ReturnsEmptyWithMissingRatioOne()
    {
        PairRawBar[] rawY =
        {
            MakeBar(new DateOnly(2025, 1, 2), close: 100m, open: 99m),
            MakeBar(new DateOnly(2025, 1, 3), close: 101m, open: 100m),
        };

        PairRawBar[] rawX =
        {
            MakeBar(new DateOnly(2025, 2, 3), close: 200m, open: 199m),
            MakeBar(new DateOnly(2025, 2, 4), close: 202m, open: 201m),
        };

        AlignedPairData aligned = PairPriceReconstructor.AlignPairSeries("AAPL", rawY, "MSFT", rawX);

        Assert.Equal(0, aligned.InnerJoinCount);
        Assert.Equal(0, aligned.UnionCount);
        Assert.Equal(1.0, aligned.MissingRatio, 12);
        Assert.Equal(0, aligned.MaxConsecutiveMissingDays);
        Assert.True(aligned.StatisticalBarsY.IsEmpty);
        Assert.True(aligned.BacktestBarsY.IsEmpty);
    }

    [Fact]
    public void ReconstructDualPrices_InvalidInputs_ThrowsExpectedExceptions()
    {
        PairRawBar[] unsorted =
        {
            MakeBar(new DateOnly(2025, 1, 3), close: 100m),
            MakeBar(new DateOnly(2025, 1, 2), close: 101m),
        };
        Assert.Throws<ArgumentException>(() => PairPriceReconstructor.ReconstructDualPrices(unsorted));

        PairRawBar[] duplicateDate =
        {
            MakeBar(new DateOnly(2025, 1, 2), close: 100m),
            MakeBar(new DateOnly(2025, 1, 2), close: 101m),
        };
        Assert.Throws<ArgumentException>(() => PairPriceReconstructor.ReconstructDualPrices(duplicateDate));

        PairRawBar[] nonPositiveClose =
        {
            MakeBar(new DateOnly(2025, 1, 2), close: 0m),
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => PairPriceReconstructor.ReconstructDualPrices(nonPositiveClose));

        PairRawBar[] nonPositiveOpen =
        {
            MakeBar(new DateOnly(2025, 1, 2), close: 100m, open: 0m),
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => PairPriceReconstructor.ReconstructDualPrices(nonPositiveOpen));

        PairRawBar[] negativeDividend =
        {
            MakeBar(new DateOnly(2025, 1, 2), close: 100m, rawDividend: -0.5m),
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => PairPriceReconstructor.ReconstructDualPrices(negativeDividend));

        PairRawBar[] negativeSplit =
        {
            MakeBar(new DateOnly(2025, 1, 2), close: 100m, splitFactor: -1m),
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => PairPriceReconstructor.ReconstructDualPrices(negativeSplit));
    }

    [Fact]
    public void ReconstructDualPrices_StrictPriceBasis_ThrowsWhenAllCorporateActionsAreNull()
    {
        PairRawBar[] legacySixColBars =
        {
            MakeBar(new DateOnly(2025, 8, 1), close: 100m, open: 99m, splitFactor: null, rawDividend: null),
            MakeBar(new DateOnly(2025, 8, 4), close: 102m, open: 101m, splitFactor: null, rawDividend: null),
        };

        Assert.Throws<InvalidOperationException>(
            () => PairPriceReconstructor.ReconstructDualPrices(legacySixColBars, strictPriceBasis: true));

        ImmutableArray<DualPriceBar> nonStrict = PairPriceReconstructor.ReconstructDualPrices(
            legacySixColBars,
            strictPriceBasis: false);
        Assert.Equal(2, nonStrict.Length);
        Assert.Equal(0m, nonStrict[0].RawDividend);
    }
}
