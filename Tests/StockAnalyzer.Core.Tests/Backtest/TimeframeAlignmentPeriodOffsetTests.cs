using System;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using Xunit;

namespace StockAnalyzer.Core.Tests.Backtest;

public sealed class TimeframeAlignmentPeriodOffsetTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static CandleData Bar(DateTime timestamp) => new(timestamp, 1m, 1m, 1m, 1m, 1);

    [Fact]
    public void Guards_DefaultArrays_ThrowArgumentExceptionWithExactParamName()
    {
        ImmutableArray<CandleData> validBars = ImmutableArray.Create(Bar(D(2026, 1, 5)));
        ImmutableArray<decimal?> validValues = ImmutableArray.Create<decimal?>(10m);

        var exBase = Assert.Throws<ArgumentException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            default, validBars, validValues, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.StrictNextPeriodStart));
        Assert.Equal("baseBars", exBase.ParamName);

        var exHigher = Assert.Throws<ArgumentException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            validBars, default, validValues, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.StrictNextPeriodStart));
        Assert.Equal("higherTimeframeBars", exHigher.ParamName);

        var exValues = Assert.Throws<ArgumentException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            validBars, validBars, default, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.StrictNextPeriodStart));
        Assert.Equal("higherTimeframeValues", exValues.ParamName);
    }

    [Fact]
    public void Guards_MismatchedLengthsAndNumericAndEnumChecks_EnforceExactExceptionsAndOrder()
    {
        ImmutableArray<CandleData> baseBars = ImmutableArray.Create(Bar(D(2026, 1, 5)));
        ImmutableArray<CandleData> twoBars = ImmutableArray.Create(Bar(D(2026, 1, 5)), Bar(D(2026, 1, 12)));
        ImmutableArray<decimal?> oneValue = ImmutableArray.Create<decimal?>(10m);
        ImmutableArray<decimal?> twoValues = ImmutableArray.Create<decimal?>(10m, 20m);

        // Guard order: default wins over length mismatch and negative offset.
        var exDefaultFirst = Assert.Throws<ArgumentException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            default, twoBars, oneValue, TimeFrame.D1, TimeFrame.W1, -1, (HigherTimeframeClosureRule)99));
        Assert.Equal("baseBars", exDefaultFirst.ParamName);

        // Length mismatch wins over negative offset.
        var exMismatch = Assert.Throws<ArgumentException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, twoBars, oneValue, TimeFrame.D1, TimeFrame.W1, -1, (HigherTimeframeClosureRule)99));
        Assert.Equal("higherTimeframeValues", exMismatch.ParamName);

        // Negative offset wins over undefined closureRule.
        var exOffset = Assert.Throws<ArgumentOutOfRangeException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, twoBars, twoValues, TimeFrame.D1, TimeFrame.W1, -1, (HigherTimeframeClosureRule)99));
        Assert.Equal("periodOffset", exOffset.ParamName);

        // Undefined closureRule wins over frame validation.
        var exRule = Assert.Throws<ArgumentOutOfRangeException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, twoBars, twoValues, TimeFrame.H4, TimeFrame.D1, 0, (HigherTimeframeClosureRule)99));
        Assert.Equal("closureRule", exRule.ParamName);

        // CalendarPeriodEnd rejects non-period higherFrame.
        var exHigherNotPeriod = Assert.Throws<ArgumentOutOfRangeException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, twoBars, twoValues, TimeFrame.D1, TimeFrame.D1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd));
        Assert.Equal("higherFrame", exHigherNotPeriod.ParamName);

        // CalendarPeriodEnd rejects unsupported baseFrame.
        var exBaseUnsupported = Assert.Throws<ArgumentOutOfRangeException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, twoBars, twoValues, TimeFrame.H4, TimeFrame.W1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd));
        Assert.Equal("baseFrame", exBaseUnsupported.ParamName);

        // CalendarPeriodEnd rejects higherFrame <= baseFrame.
        var exSameFrame = Assert.Throws<ArgumentOutOfRangeException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, twoBars, twoValues, TimeFrame.W1, TimeFrame.W1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd));
        Assert.Equal("higherFrame", exSameFrame.ParamName);

        var exFinerHigher = Assert.Throws<ArgumentOutOfRangeException>(() => TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, twoBars, twoValues, TimeFrame.MN1, TimeFrame.W1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd));
        Assert.Equal("higherFrame", exFinerHigher.ParamName);

        // StrictNextPeriodStart does not inspect baseFrame/higherFrame.
        ImmutableArray<decimal?> strictResult = TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, twoBars, twoValues, TimeFrame.H4, TimeFrame.D1, 0, HigherTimeframeClosureRule.StrictNextPeriodStart);
        Assert.Single(strictResult);
    }

    [Fact]
    public void Boundaries_EmptyBase_EmptyHigher_SingleHigher_LargeOffset()
    {
        ImmutableArray<CandleData> emptyBars = ImmutableArray<CandleData>.Empty;
        ImmutableArray<decimal?> emptyValues = ImmutableArray<decimal?>.Empty;
        ImmutableArray<CandleData> weeklyBars = ImmutableArray.Create(Bar(D(2026, 1, 5)));
        ImmutableArray<decimal?> weeklyValues = ImmutableArray.Create<decimal?>(10m);
        ImmutableArray<CandleData> dailyBars = ImmutableArray.Create(
            Bar(D(2026, 1, 5)),
            Bar(D(2026, 1, 11)), // Sunday of week 1
            Bar(D(2026, 1, 12)));

        // n == 0 -> Empty
        ImmutableArray<decimal?> emptyResult = TimeframeAlignment.AlignWithPeriodOffset(
            emptyBars, weeklyBars, weeklyValues, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd);
        Assert.Empty(emptyResult);

        // m == 0 -> length-n nulls
        ImmutableArray<decimal?> noHigherResult = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, emptyBars, emptyValues, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd);
        Assert.Equal(new decimal?[] { null, null, null }, noHigherResult);

        // m == 1 with CalendarPeriodEnd: null during Mon, visible on Sun and after
        ImmutableArray<decimal?> singleHigher = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, weeklyBars, weeklyValues, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd);
        Assert.Equal(new decimal?[] { null, 10m, 10m }, singleHigher);

        // k > m -> all null
        ImmutableArray<decimal?> largeOffset = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, weeklyBars, weeklyValues, TimeFrame.D1, TimeFrame.W1, 5, HigherTimeframeClosureRule.CalendarPeriodEnd);
        Assert.Equal(new decimal?[] { null, null, null }, largeOffset);

        // int.MaxValue offset -> no overflow, all null
        ImmutableArray<decimal?> maxOffset = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, weeklyBars, weeklyValues, TimeFrame.D1, TimeFrame.W1, int.MaxValue, HigherTimeframeClosureRule.CalendarPeriodEnd);
        Assert.Equal(new decimal?[] { null, null, null }, maxOffset);
    }

    [Fact]
    public void EquivalenceInvariants_E1_E2_E3_Hold()
    {
        var weeklyBars = ImmutableArray.Create(
            Bar(D(2026, 1, 5)),   // W1: ends Sun 2026-01-11
            Bar(D(2026, 1, 12)),  // W2: ends Sun 2026-01-18
            Bar(D(2026, 1, 19)),  // W3: ends Sun 2026-01-25
            Bar(D(2026, 1, 26))); // W4: ends Sun 2026-02-01
        var weeklyValues = ImmutableArray.Create<decimal?>(null, 20m, 30m, 40m);

        var dailyBars = ImmutableArray.Create(
            Bar(D(2026, 1, 2)),   // before W1
            Bar(D(2026, 1, 5)),   // Mon W1
            Bar(D(2026, 1, 11)),  // Sun W1 (PeriodEnd == bar date)
            Bar(D(2026, 1, 12)),  // Mon W2
            Bar(D(2026, 1, 16)),  // Fri W2
            Bar(D(2026, 1, 18)),  // Sun W2 (PeriodEnd == bar date)
            Bar(D(2026, 1, 19)),  // Mon W3
            Bar(D(2026, 1, 26)),  // Mon W4
            Bar(D(2026, 2, 1)));  // Sun W4 (PeriodEnd == bar date)

        // E1: Strict with k=0 matches Align element-wise
        ImmutableArray<decimal?> legacy = TimeframeAlignment.Align(dailyBars, weeklyBars, weeklyValues);
        ImmutableArray<decimal?> strict0 = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, weeklyBars, weeklyValues, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.StrictNextPeriodStart);
        Assert.True(legacy.SequenceEqual(strict0));

        // E2: Strict with k=1 matches Align shifted back by 1 period index
        ImmutableArray<decimal?> strict1 = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, weeklyBars, weeklyValues, TimeFrame.D1, TimeFrame.W1, 1, HigherTimeframeClosureRule.StrictNextPeriodStart);
        Assert.Equal(
            new decimal?[] { null, null, null, null, null, null, null, 20m, 20m },
            strict1);

        // E3: CalendarPeriodEnd differs from Strict ONLY where PeriodEnd(H[p]) <= PeriodEnd(B[i], D1)
        ImmutableArray<decimal?> calendar0 = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, weeklyBars, weeklyValues, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd);
        for (int i = 0; i < dailyBars.Length; i++)
        {
            DateTime d = dailyBars[i].Timestamp;
            bool isSundayBoundary = d.DayOfWeek == DayOfWeek.Sunday;
            if (!isSundayBoundary)
            {
                Assert.Equal(strict0[i], calendar0[i]);
            }
        }

        // On Sundays: Calendar exposes just-ended week; Strict exposes prior week
        Assert.Null(strict0[2]); // 2026-01-11 Sun W1 -> Strict null, Calendar W1 (null)
        Assert.Null(strict0[5]); // 2026-01-18 Sun W2 -> Strict W1 (null), Calendar W2 (20m)
        Assert.Equal(20m, calendar0[5]);
        Assert.Equal(30m, strict0[8]);   // 2026-02-01 Sun W4 -> Strict W3 (30m)
        Assert.Equal(40m, calendar0[8]); // 2026-02-01 Sun W4 -> Calendar W4 (40m)
    }

    [Fact]
    public void MonthlyMonthEndTradingDay_CalendarExposesCompletedMonthWhileStrictDelays()
    {
        // March 2026 ends on Tuesday 2026-03-31 (a trading day).
        var monthlyBars = ImmutableArray.Create(
            Bar(D(2026, 1, 1)),
            Bar(D(2026, 2, 1)),
            Bar(D(2026, 3, 1)),
            Bar(D(2026, 4, 1)));
        var monthlyValues = ImmutableArray.Create<decimal?>(100m, 200m, 300m, 400m);

        var dailyBars = ImmutableArray.Create(
            Bar(D(2026, 3, 30)), // Mon before month-end
            Bar(D(2026, 3, 31)), // Tue month-end trading day
            Bar(D(2026, 4, 1))); // Wed next month start

        ImmutableArray<decimal?> strict0 = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, monthlyBars, monthlyValues, TimeFrame.D1, TimeFrame.MN1, 0, HigherTimeframeClosureRule.StrictNextPeriodStart);
        ImmutableArray<decimal?> calendar0 = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, monthlyBars, monthlyValues, TimeFrame.D1, TimeFrame.MN1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd);
        ImmutableArray<decimal?> calendar1 = TimeframeAlignment.AlignWithPeriodOffset(
            dailyBars, monthlyBars, monthlyValues, TimeFrame.D1, TimeFrame.MN1, 1, HigherTimeframeClosureRule.CalendarPeriodEnd);

        // 2026-03-30: March is still partial under both rules -> Feb (200m)
        Assert.Equal(200m, strict0[0]);
        Assert.Equal(200m, calendar0[0]);
        Assert.Equal(100m, calendar1[0]);

        // 2026-03-31: March ends on this day -> Calendar exposes Mar (300m) at k=0 and Feb (200m) at k=1; Strict still exposes Feb (200m)
        Assert.Equal(200m, strict0[1]);
        Assert.Equal(300m, calendar0[1]);
        Assert.Equal(200m, calendar1[1]);

        // 2026-04-01: April started -> both expose Mar (300m) at k=0
        Assert.Equal(300m, strict0[2]);
        Assert.Equal(300m, calendar0[2]);
    }

    [Fact]
    public void WeeklyBaseWithMonthlyHigher_UsesBasePeriodEndAsReferenceDate()
    {
        var monthlyBars = ImmutableArray.Create(
            Bar(D(2026, 2, 1)),  // Feb: ends 2026-02-28
            Bar(D(2026, 3, 1))); // Mar: ends 2026-03-31
        var monthlyValues = ImmutableArray.Create<decimal?>(200m, 300m);

        var weeklyBars = ImmutableArray.Create(
            Bar(D(2026, 3, 23)), // ISO week ends Sun 2026-03-29 (< 2026-03-31 -> Mar still partial)
            Bar(D(2026, 3, 30))); // ISO week ends Sun 2026-04-05 (>= 2026-03-31 -> Mar complete)

        ImmutableArray<decimal?> calendar = TimeframeAlignment.AlignWithPeriodOffset(
            weeklyBars, monthlyBars, monthlyValues, TimeFrame.W1, TimeFrame.MN1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd);

        Assert.Equal(200m, calendar[0]);
        Assert.Equal(300m, calendar[1]);
    }

    [Fact]
    public void Allocation_SingleArrayAllocationOnly()
    {
        const int n = 4096;
        const int m = 256;
        DateTime start = D(2015, 1, 1);

        var baseBuilder = ImmutableArray.CreateBuilder<CandleData>(n);
        for (int i = 0; i < n; i++)
        {
            baseBuilder.Add(Bar(start.AddDays(i)));
        }

        var higherBuilder = ImmutableArray.CreateBuilder<CandleData>(m);
        var valuesBuilder = ImmutableArray.CreateBuilder<decimal?>(m);
        for (int j = 0; j < m; j++)
        {
            higherBuilder.Add(Bar(start.AddDays(j * 7)));
            valuesBuilder.Add(j + 1m);
        }

        ImmutableArray<CandleData> baseBars = baseBuilder.MoveToImmutable();
        ImmutableArray<CandleData> higherBars = higherBuilder.MoveToImmutable();
        ImmutableArray<decimal?> higherValues = valuesBuilder.MoveToImmutable();

        // Warm up JIT
        _ = TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, higherBars, higherValues, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ImmutableArray<decimal?> result = TimeframeAlignment.AlignWithPeriodOffset(
            baseBars, higherBars, higherValues, TimeFrame.D1, TimeFrame.W1, 0, HigherTimeframeClosureRule.CalendarPeriodEnd);
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(n, result.Length);
        long allocated = after - before;
        long singleArrayBudget = (long)n * Unsafe.SizeOf<decimal?>();
        Assert.True(
            allocated < (2L * singleArrayBudget) + 4096L,
            $"Expected single-array allocation (~{singleArrayBudget} bytes), but allocated {allocated} bytes.");
    }
}
