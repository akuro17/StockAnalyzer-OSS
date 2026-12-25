using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class GapRecoveryMath
{
    internal struct Gap
    {
        internal decimal Target;
        internal int Side; // 0 = no origin, positive = up, negative = down.
        internal bool Filled;
    }

    internal static void Fill(IReadOnlyList<CandleData> bars, int count, int start, Span<Gap> ring,
        Span<decimal?> filled, Span<decimal?> age, Span<decimal?> active,
        Span<decimal?> matured, Span<decimal?> probability, CancellationToken token)
    {
        ring.Clear();
        int hits = 0, total = 0, segmentLength = 0;
        decimal previous = 0m;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var bar = bars[i];
            int output = i - start;
            if (!bar.IsValid() || bar.Low <= 0m)
            {
                ring.Clear();
                hits = total = segmentLength = 0;
                if (output >= 0)
                    filled[output] = age[output] = active[output] = matured[output] = probability[output] = null;
                continue;
            }

            int slot = i % ring.Length;
            ring[slot] = segmentLength != 0 && bar.Open != previous
                ? new Gap { Target = previous, Side = bar.Open > previous ? 1 : -1 }
                : default;
            int countFilled = 0, newest = ring.Length, live = 0;
            int maxAge = ring.Length - 1;
            for (int j = 0; j <= Math.Min(segmentLength, maxAge); j++)
            {
                ref Gap g = ref ring[(i - j) % ring.Length];
                if (g.Side == 0 || g.Filled) continue;
                if (g.Side > 0 ? bar.Low <= g.Target : bar.High >= g.Target)
                {
                    g.Filled = true;
                    countFilled++;
                    newest = Math.Min(newest, j);
                }
                else if (j < maxAge) live++;
            }

            decimal? outcome = null;
            if (segmentLength >= maxAge)
            {
                ref Gap g = ref ring[(i - maxAge) % ring.Length];
                if (g.Side != 0)
                {
                    total++;
                    if (g.Filled) hits++;
                    outcome = g.Filled ? 1m : 0m;
                }
                g = default;
            }

            if (output >= 0)
            {
                filled[output] = countFilled;
                age[output] = countFilled == 0 ? null : newest;
                active[output] = live;
                matured[output] = outcome;
                probability[output] = total == 0 ? null : (decimal)hits / total;
            }
            previous = bar.Close;
            segmentLength = Math.Min(segmentLength + 1, maxAge);
        }
    }
}
