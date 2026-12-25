using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class ReturnHistogramMath
{
    // Moving range, left-closed/right-open bins, inclusive maximum.
    internal static int CountBins(ReadOnlySpan<decimal> returns, Span<int> bins, int first = 0)
    {
        bins.Clear();
        decimal min = returns[0], max = returns[0];
        foreach (decimal value in returns)
        {
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }

        if (min == max)
        {
            bins[0] = returns.Length;
            return 0;
        }

        decimal width = max - min;
        int index = first, latest = 0;
        for (int n = 0; n < returns.Length; n++)
        {
            latest = Math.Min(bins.Length - 1, (int)decimal.Floor(bins.Length * (returns[index] - min) / width));
            bins[latest]++;
            if (++index == returns.Length) index = 0;
        }
        return latest;
    }

    // Ring slots hold the consecutive segment's returns. Once full, 'next'
    // is the oldest return and chronological traversal ends with the latest.
    internal static void Fill(IReadOnlyList<CandleData> bars, int count, Span<decimal> ring,
        Span<int> bins, int selectedBin, Span<decimal?> counts, Span<decimal?> frequency,
        Span<decimal?> currentBin, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int filled = 0, next = 0;
        decimal previous = 0m;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            CandleData bar = bars[i];
            counts[i] = frequency[i] = currentBin[i] = null;
            if (bar.IsValid() && bar.Low > 0m)
            {
                try
                {
                    if (previous != 0m)
                    {
                        ring[next] = bar.Close / previous - 1m;
                        if (++next == ring.Length) next = 0;
                        if (filled < ring.Length) filled++;
                        if (filled == ring.Length)
                        {
                            int bin = CountBins(ring, bins, next);
                            counts[i] = bins[selectedBin];
                            frequency[i] = (decimal)bins[selectedBin] / ring.Length;
                            currentBin[i] = bin;
                        }
                    }
                    previous = bar.Close;
                    continue;
                }
                catch (OverflowException)
                {
                    // An arithmetic failure invalidates this bar and restarts the segment.
                }
            }
            previous = 0m;
            filled = next = 0;
        }
    }
}
