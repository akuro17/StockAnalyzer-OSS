using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class ThrustContinuityMath
{
    // The two preallocated spans are the ring of prior bodies and its sortable copy.
    internal static void Fill(IReadOnlyList<CandleData> bars, int count, Span<decimal> ring, Span<decimal> scratch,
        Span<decimal?> up, Span<decimal?> down, Span<decimal?> ratio, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int size = ring.Length, filled = 0, next = 0, upRun = 0, downRun = 0;
        bool hasPrevious = false;
        CandleData previous = default;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            CandleData bar = bars[i];
            if (bar.IsValid() && bar.Low > 0m) // With valid OHLC, Low is the minimum of all four prices.
            {
                try
                {
                    decimal body = bar.BodyHeight;
                    decimal? relative = null;
                    if (filled == size)
                    {
                        ring.CopyTo(scratch);
                        scratch[..size].Sort();
                        int middle = size / 2;
                        decimal median = (size & 1) != 0 ? scratch[middle] : (scratch[middle - 1] + scratch[middle]) / 2m;
                        if (median != 0m) relative = body / median;
                    }

                    upRun = hasPrevious && bar.Close > previous.High ? upRun + 1 : 0;
                    downRun = hasPrevious && bar.Close < previous.Low ? downRun + 1 : 0;
                    up[i] = upRun;
                    down[i] = downRun;
                    ratio[i] = relative;
                    ring[next] = body;
                    if (++next == size) next = 0;
                    if (filled < size) filled++;
                    previous = bar;
                    hasPrevious = true;
                    continue;
                }
                catch (OverflowException)
                {
                    // A nonrepresentable result starts a new segment, just like an invalid candle.
                }
            }
            up[i] = down[i] = ratio[i] = null;
            hasPrevious = false;
            filled = next = upRun = downRun = 0;
        }
    }
}
