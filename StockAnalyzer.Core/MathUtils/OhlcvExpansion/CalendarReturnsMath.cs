using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class CalendarReturnsMath
{
    private struct Bucket { public int Count, Wins; public decimal Sum; }

    internal static void Fill(IReadOnlyList<CandleData> bars, int count, int start,
        Span<decimal?> samples, Span<decimal?> means, Span<decimal?> winRates, CancellationToken token)
    {
        Span<Bucket> buckets = stackalloc Bucket[CoreCalendarReturnsParameter.BucketCount];
        buckets.Clear();
        decimal previous = 0m;
        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            int i = t - start;
            if (i >= 0) samples[i] = means[i] = winRates[i] = null;
            var bar = bars[t];
            if (bar.IsValid() && bar.Low > 0m)
            {
                ref var bucket = ref buckets[(bar.Timestamp.Month - 1) * CoreCalendarReturnsParameter.DaysPerWeek + (int)bar.Timestamp.DayOfWeek];
                try
                {
                    int n = bucket.Count;
                    decimal? mean = n == 0 ? null : bucket.Sum / n;
                    decimal? winRate = n == 0 ? null : (decimal)bucket.Wins / n;
                    if (previous != 0m)
                    {
                        decimal r = checked(bar.Close / previous - 1m);
                        bucket.Sum = checked(bucket.Sum + r);
                        bucket.Count++;
                        if (r > 0m) bucket.Wins++;
                    }
                    previous = bar.Close;
                    if (i >= 0) { samples[i] = n; means[i] = mean; winRates[i] = winRate; }
                    continue;
                }
                catch (OverflowException) { /* Invalidate this bar and restart the whole segment below. */ }
            }
            if (previous != 0m) buckets.Clear();
            previous = 0m;
        }
    }
}
