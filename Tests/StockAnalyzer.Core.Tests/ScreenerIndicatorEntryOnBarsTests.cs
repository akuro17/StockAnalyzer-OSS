using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;
using static StockAnalyzer.Core.Tests.TestHelpers.ScreenerSideFrameFixtures;

namespace StockAnalyzer.Core.Tests;

/// <summary>
/// <see cref="ScreenerIndicatorEntry.IsMetOnBars"/>: every side reads the bars of its own time frame. Bars: see <see cref="ScreenerSideFrameFixtures"/> (daily close 129 on
/// the last of 30 days; weekly closes 106, 113, 120, 127 for the four complete weeks).
/// </summary>
public sealed class ScreenerIndicatorEntryOnBarsTests
{
    private static bool OnBars(ScreenerIndicatorEntry entry) => entry.IsMetOnBars(BarSet(), default);

    // ---- with daily sides only, the answer is the one of the original evaluation ------------------------------------------------------------

    [Theory]
    [InlineData(ComparisonOperator.GreaterThan, 128, true)]
    [InlineData(ComparisonOperator.GreaterThan, 129, false)]
    [InlineData(ComparisonOperator.GreaterThanOrEqual, 129, true)]
    [InlineData(ComparisonOperator.LessThan, 130, true)]
    [InlineData(ComparisonOperator.LessThanOrEqual, 128, false)]
    [InlineData(ComparisonOperator.Equal, 129, true)]
    [InlineData(ComparisonOperator.NotEqual, 129, false)]
    public void WithDailySidesOnlyTheAnswerEqualsTheOriginalEvaluation(ComparisonOperator op, int right, bool expected)
    {
        ScreenerIndicatorEntry entry = Versus(Close(), op, right);

        Assert.Equal(expected, entry.IsMet(Daily(30), default));
        Assert.Equal(expected, OnBars(entry));
    }

    [Fact]
    public void WithDailyIndicatorSidesOnBothSidesTheAnswerEqualsTheOriginalEvaluation()
    {
        List<CandleData> daily = Daily(30);

        foreach (ScreenerIndicatorEntry entry in new[]
                 {
                     Versus(Close(), ComparisonOperator.GreaterThan, Sma(5)),
                     Versus(Close(), ComparisonOperator.LessThan, Sma(5)),
                     Versus(Sma(3, offset: 2), ComparisonOperator.LessThan, Sma(10, offset: 1)),
                     Versus(Close(offset: 40), ComparisonOperator.GreaterThan, Sma(5)), // a bar that does not exist
                 })
        {
            Assert.Equal(entry.IsMet(daily, default), entry.IsMetOnBars(BarSet(), default));
        }
    }

    // ---- each side reads its own frame -------------------------------------------------------------------------------------------------------

    [Fact]
    public void ADailyPriceCanBeComparedWithAWeeklyAverage()
    {
        ScreenerIndicatorSideConfig weeklyAverage = Sma(2, TimeFrame.W1); // (120 + 127) / 2 = 123.5

        Assert.True(OnBars(Versus(Close(), ComparisonOperator.GreaterThan, weeklyAverage))); // 129 > 123.5
        Assert.False(OnBars(Versus(Close(), ComparisonOperator.LessThan, weeklyAverage)));
    }

    [Fact]
    public void AWeeklySideReadsTheLastCompleteWeekAndItsOffsetCountsWeeks()
    {
        Assert.True(OnBars(Versus(Close(TimeFrame.W1), ComparisonOperator.Equal, 127m)));
        Assert.True(OnBars(Versus(Close(TimeFrame.W1, offset: 1), ComparisonOperator.Equal, 120m)));
        Assert.False(OnBars(Versus(Close(TimeFrame.W1, offset: 1), ComparisonOperator.Equal, 127m)));
    }

    [Fact]
    public void AnOffsetBeyondTheFirstBarOfTheSidesOwnFrameGivesNoMatchWhateverTheDailyBarsHold()
    {
        // 30 daily bars are enough for Offset 4, but the weekly list has four bars: index -1 does not exist, and the latest bar is never substituted.
        ScreenerIndicatorEntry entry = Versus(Close(TimeFrame.W1, offset: 4), ComparisonOperator.GreaterThan, 0m);

        Assert.False(OnBars(entry));
        Assert.True(OnBars(Versus(Close(offset: 4), ComparisonOperator.GreaterThan, 0m)));
    }

    [Fact]
    public void ASideOnAFrameWithNoBarGivesNoMatch()
    {
        var withoutWeeks = new ScreenerBarSet(new Dictionary<TimeFrame, IReadOnlyList<CandleData>> { [TimeFrame.D1] = Daily(30) });

        Assert.False(Versus(Close(TimeFrame.W1), ComparisonOperator.GreaterThan, 0m).IsMetOnBars(withoutWeeks, default));
        Assert.True(Versus(Close(), ComparisonOperator.GreaterThan, 0m).IsMetOnBars(withoutWeeks, default));
    }

    [Fact]
    public void WithoutDailyBarsNothingMatches()
    {
        var noBars = new ScreenerBarSet(new Dictionary<TimeFrame, IReadOnlyList<CandleData>>());

        Assert.False(Versus(Close(), ComparisonOperator.GreaterThan, 0m).IsMetOnBars(noBars, default));
    }

    [Fact]
    public void ASideOnAFrameTheDataLayerDoesNotDefineGivesNoMatch()
    {
        var bars = new ScreenerBarSet(new Dictionary<TimeFrame, IReadOnlyList<CandleData>>
        {
            [TimeFrame.D1] = Daily(30),
            [TimeFrame.H1] = Daily(30), // even if somebody built a list for it
        });

        Assert.False(Versus(Close(TimeFrame.H1), ComparisonOperator.GreaterThan, 0m).IsMetOnBars(bars, default));
    }

    [Fact]
    public void AFundamentalColumnIgnoresItsFrameAndNeedsOnlyTheDailyBars()
    {
        // No metadata is given, so a fundamental has no value; the point is that the weekly frame (not loaded here) is not asked for it.
        var dailyOnly = new ScreenerBarSet(new Dictionary<TimeFrame, IReadOnlyList<CandleData>> { [TimeFrame.D1] = Daily(30) });
        ScreenerIndicatorEntry entry = Versus(Fundamental(TimeFrame.W1), ComparisonOperator.GreaterThan, 0m);

        Assert.Equal(entry.IsMet(Daily(30), default), entry.IsMetOnBars(dailyOnly, default));
    }

    [Fact]
    public void AnEntryOfARightSideThatIsNotEvaluatedIgnoresIt()
    {
        ScreenerIndicatorEntry entry = Versus(Close(), ComparisonOperator.GreaterThan, 100m);
        entry.RightHand = Close(TimeFrame.MN1, offset: 99); // stored, not evaluated in the numeric target mode

        Assert.True(OnBars(entry));
    }

    [Fact]
    public async Task TheAsyncFormGivesTheSameAnswerAndAConditionWithoutItRefusesInsteadOfFallingBackToDaily()
    {
        ScreenerIndicatorEntry entry = Versus(Close(TimeFrame.W1), ComparisonOperator.Equal, 127m);

        Assert.True(await entry.IsMetOnBarsAsync(BarSet(), default));

        IScreeningCondition dailyOnly = new DailyOnlyCondition();
        await Assert.ThrowsAsync<NotSupportedException>(() => dailyOnly.IsMetOnBarsAsync(BarSet(), default).AsTask());
    }

    [Fact]
    public void ABarSetIsRequired()
        => Assert.Throws<ArgumentNullException>(() => Versus(Close(), ComparisonOperator.GreaterThan, 0m).IsMetOnBars(null!, default));

    private sealed class DailyOnlyCondition : IScreeningCondition
    {
        public bool IsMet(IReadOnlyList<CandleData> candles) => true;
    }

    [Theory]
    // Left is lower bound (>= L): only > (L > R) and >= (L >= R) can ever be settled true.
    [InlineData(ComparisonOperator.GreaterThan, 4, true, 3, false, true)]
    [InlineData(ComparisonOperator.GreaterThan, 4, true, 4, false, false)]
    [InlineData(ComparisonOperator.GreaterThanOrEqual, 4, true, 4, false, true)]
    [InlineData(ComparisonOperator.GreaterThanOrEqual, 4, true, 5, false, false)]
    [InlineData(ComparisonOperator.LessThan, 4, true, 10, false, false)]
    [InlineData(ComparisonOperator.LessThanOrEqual, 4, true, 10, false, false)]
    [InlineData(ComparisonOperator.Equal, 4, true, 4, false, false)]
    [InlineData(ComparisonOperator.NotEqual, 4, true, 3, false, false)]
    // Symmetric right is lower bound (>= R): only < (L < R) and <= (L <= R) can ever be settled true.
    [InlineData(ComparisonOperator.LessThan, 3, false, 4, true, true)]
    [InlineData(ComparisonOperator.LessThan, 4, false, 4, true, false)]
    [InlineData(ComparisonOperator.LessThanOrEqual, 4, false, 4, true, true)]
    [InlineData(ComparisonOperator.LessThanOrEqual, 5, false, 4, true, false)]
    [InlineData(ComparisonOperator.GreaterThan, 10, false, 4, true, false)]
    [InlineData(ComparisonOperator.GreaterThanOrEqual, 10, false, 4, true, false)]
    [InlineData(ComparisonOperator.Equal, 4, false, 4, true, false)]
    [InlineData(ComparisonOperator.NotEqual, 3, false, 4, true, false)]
    // Both sides lower bounds: never settle ordering or equality.
    [InlineData(ComparisonOperator.GreaterThan, 10, true, 2, true, false)]
    [InlineData(ComparisonOperator.GreaterThanOrEqual, 10, true, 2, true, false)]
    [InlineData(ComparisonOperator.LessThan, 2, true, 10, true, false)]
    [InlineData(ComparisonOperator.LessThanOrEqual, 2, true, 10, true, false)]
    [InlineData(ComparisonOperator.Equal, 5, true, 5, true, false)]
    [InlineData(ComparisonOperator.NotEqual, 10, true, 2, true, false)]
    // Exact vs Exact remains standard 2-valued comparison.
    [InlineData(ComparisonOperator.Equal, 4, false, 4, false, true)]
    [InlineData(ComparisonOperator.LessThanOrEqual, 4, false, 4, false, true)]
    [InlineData(ComparisonOperator.NotEqual, 3, false, 4, false, true)]
    public void ScreenerComparison_LowerBoundTruthTable_IsSymmetricAcrossAllOperators(
        ComparisonOperator op,
        decimal left,
        bool leftIsLowerBound,
        decimal right,
        bool rightIsLowerBound,
        bool expected)
    {
        Assert.Equal(expected, ScreenerComparison.Compare(op, left, leftIsLowerBound, right, rightIsLowerBound));
    }

    [Fact]
    public void ScreenerIndicatorEntry_IsMetAndIsMetOnBars_RespectFiledLowerBoundSymmetrically()
    {
        var context = new StubFiledContext(new Dictionary<(string Symbol, string Member, int Offset), StockAnalyzer.Core.Models.Fundamentals.FiledValue>
        {
            [("AAA", "FiledConsecutiveDividendYears", 0)] = StockAnalyzer.Core.Models.Fundamentals.FiledValue.Of(3m, isLowerBound: true),
            [("AAA", "FiledConsecutiveProfitYears", 0)] = StockAnalyzer.Core.Models.Fundamentals.FiledValue.Of(3m, isLowerBound: true),
            [("BBB", "FiledConsecutiveDividendYears", 0)] = StockAnalyzer.Core.Models.Fundamentals.FiledValue.Of(3m, isLowerBound: false),
        });
        var divSide = new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column, OutputName = "FiledConsecutiveDividendYears" };
        var profitSide = new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column, OutputName = "FiledConsecutiveProfitYears" };
        List<CandleData> daily = Daily(30);
        var bars = BarSet();

        // Left is >= 3 lower bound: >= 3 true, > 2 true, <= 5 false, == 3 false, != 4 false
        Assert.True(Versus(divSide, ComparisonOperator.GreaterThanOrEqual, 3m).IsMet(daily, default, null, "AAA", context));
        Assert.True(Versus(divSide, ComparisonOperator.GreaterThan, 2m).IsMetOnBars(bars, default, null, "AAA", context));
        Assert.False(Versus(divSide, ComparisonOperator.LessThanOrEqual, 5m).IsMet(daily, default, null, "AAA", context));
        Assert.False(Versus(divSide, ComparisonOperator.Equal, 3m).IsMetOnBars(bars, default, null, "AAA", context));
        Assert.False(Versus(divSide, ComparisonOperator.NotEqual, 4m).IsMet(daily, default, null, "AAA", context));

        // Symmetric right-side lower bound: 2 < (>= 3) is true, 4 < (>= 3) is false
        Assert.True(Versus(new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column, OutputName = "FiledConsecutiveDividendYears", FiscalOffset = 0 }, ComparisonOperator.LessThan, profitSide)
            .IsMet(daily, default, null, "BBB", new StubFiledContext(new Dictionary<(string, string, int), StockAnalyzer.Core.Models.Fundamentals.FiledValue>
            {
                [("BBB", "FiledConsecutiveDividendYears", 0)] = StockAnalyzer.Core.Models.Fundamentals.FiledValue.Of(2m, isLowerBound: false),
                [("BBB", "FiledConsecutiveProfitYears", 0)] = StockAnalyzer.Core.Models.Fundamentals.FiledValue.Of(3m, isLowerBound: true),
            })));

        // Both sides lower bound: always false
        Assert.False(Versus(divSide, ComparisonOperator.GreaterThanOrEqual, profitSide).IsMet(daily, default, null, "AAA", context));
        Assert.False(Versus(divSide, ComparisonOperator.Equal, profitSide).IsMetOnBars(bars, default, null, "AAA", context));
    }

    private sealed class StubFiledContext : IScreenerEvaluationContext
    {
        private readonly Dictionary<(string Symbol, string Member, int Offset), StockAnalyzer.Core.Models.Fundamentals.FiledValue> _values;

        public StubFiledContext(Dictionary<(string Symbol, string Member, int Offset), StockAnalyzer.Core.Models.Fundamentals.FiledValue> values)
            => _values = values;

        public int? GetRsRating(string? symbol) => null;

        public StockAnalyzer.Core.Models.Fundamentals.FiledValue? GetFiled(string? symbol, string member, int fiscalOffset)
            => symbol != null && _values.TryGetValue((symbol, member, fiscalOffset), out var v) ? v : null;
    }
}
