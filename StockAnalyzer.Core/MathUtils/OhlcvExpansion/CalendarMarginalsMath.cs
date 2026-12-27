using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class CalendarMarginalsMath
{
    private struct Bucket { public int Count, Wins; public decimal Sum; }

    internal static void Fill(
        IReadOnlyList<CandleData> bars,
        int count,
        int start,
        Span<decimal?> monthSamples,
        Span<decimal?> monthMeans,
        Span<decimal?> monthWinRates,
        Span<decimal?> weekdaySamples,
        Span<decimal?> weekdayMeans,
        Span<decimal?> weekdayWinRates,
        CancellationToken token)
    {
        Span<Bucket> monthBuckets = stackalloc Bucket[CoreCalendarMarginalsParameter.MonthBucketCount];
        Span<Bucket> weekdayBuckets = stackalloc Bucket[CoreCalendarMarginalsParameter.WeekdayBucketCount];
        monthBuckets.Clear();
        weekdayBuckets.Clear();
        decimal previous = 0m;

        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            int i = t - start;
            if (i >= 0)
            {
                monthSamples[i] = monthMeans[i] = monthWinRates[i] = null;
                weekdaySamples[i] = weekdayMeans[i] = weekdayWinRates[i] = null;
            }

            var bar = bars[t];
            if (bar.IsValid() && bar.Low > 0m)
            {
                ref var monthBucket = ref monthBuckets[bar.Timestamp.Month - 1];
                ref var weekdayBucket = ref weekdayBuckets[(int)bar.Timestamp.DayOfWeek];
                try
                {
                    int mn = monthBucket.Count;
                    decimal? mMean = mn == 0 ? null : monthBucket.Sum / mn;
                    decimal? mWin = mn == 0 ? null : (decimal)monthBucket.Wins / mn;

                    int wn = weekdayBucket.Count;
                    decimal? wMean = wn == 0 ? null : weekdayBucket.Sum / wn;
                    decimal? wWin = wn == 0 ? null : (decimal)weekdayBucket.Wins / wn;

                    if (previous != 0m)
                    {
                        decimal r = checked(bar.Close / previous - 1m);
                        decimal nextMonthSum = checked(monthBucket.Sum + r);
                        decimal nextWeekdaySum = checked(weekdayBucket.Sum + r);
                        monthBucket.Sum = nextMonthSum;
                        monthBucket.Count++;
                        weekdayBucket.Sum = nextWeekdaySum;
                        weekdayBucket.Count++;
                        if (r > 0m)
                        {
                            monthBucket.Wins++;
                            weekdayBucket.Wins++;
                        }
                    }

                    previous = bar.Close;
                    if (i >= 0)
                    {
                        monthSamples[i] = mn;
                        monthMeans[i] = mMean;
                        monthWinRates[i] = mWin;
                        weekdaySamples[i] = wn;
                        weekdayMeans[i] = wMean;
                        weekdayWinRates[i] = wWin;
                    }
                    continue;
                }
                catch (OverflowException) { /* Invalidate this bar and reset all 19 buckets atomically below. */ }
            }

            monthBuckets.Clear();
            weekdayBuckets.Clear();
            previous = 0m;
        }
    }
}
