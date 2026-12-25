using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class BreakoutPersistenceMath
{
    internal static void Fill(IReadOnlyList<CandleData> bars, int count, int start, int lookback,
        Span<(bool High, bool Low)> events, Span<decimal?> highs, Span<decimal?> lows,
        Span<decimal?> ratios, CancellationToken token)
    {
        int n = events.Length, valid = 0, slot = 0, highCount = 0, lowCount = 0;
        events.Clear();
        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            int output = t - start;
            if (output >= 0) highs[output] = lows[output] = ratios[output] = null;
            CandleData bar = bars[t];
            if (bar.IsValid() && bar.Low > 0m)
            {
                if (++valid <= lookback) continue;
                bool high = true, low = true;
                for (int i = t - lookback; i < t && (high || low); i++)
                {
                    var prior = bars[i];
                    high &= bar.High > prior.High;
                    low &= bar.Low < prior.Low;
                }
                var old = events[slot];
                highCount += (high ? 1 : 0) - (old.High ? 1 : 0);
                lowCount += (low ? 1 : 0) - (old.Low ? 1 : 0);
                events[slot] = (high, low);
                if (++slot == n) slot = 0;
                if (valid < n + lookback) continue;

                decimal peak = bars[t - n].Close;
                decimal rise = bar.Close - peak;
                decimal? ratio = null;
                if (rise > 0m)
                {
                    decimal drawdown = 0m;
                    for (int i = t - n + 1; i <= t; i++)
                    {
                        decimal close = bars[i].Close;
                        peak = Math.Max(peak, close);
                        drawdown = Math.Max(drawdown, peak - close);
                    }
                    try { ratio = drawdown / rise; }
                    catch (OverflowException)
                    {
                        // This bar cannot seed the next segment, even when it predates the returned slice.
                        events.Clear();
                        valid = slot = highCount = lowCount = 0;
                        continue;
                    }
                }
                if (output >= 0)
                {
                    highs[output] = (decimal)highCount / n;
                    lows[output] = (decimal)lowCount / n;
                    ratios[output] = ratio;
                }
                continue;
            }
            events.Clear();
            valid = slot = highCount = lowCount = 0;
        }
    }
}
