using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class MarketPhasesMath
{
    internal enum Phase { Unknown, Accumulation, Markup, Distribution, Markdown }

    internal static void Fill(ReadOnlySpan<CandleData> bars, Span<decimal?> phases, Span<decimal?> durations, CancellationToken token)
    {
        var state = Phase.Unknown;
        int start = 0, duration = 0;
        token.ThrowIfCancellationRequested();
        for (int t = 0; t < bars.Length; t++)
        {
            token.ThrowIfCancellationRequested();
            ref readonly var bar = ref bars[t];
            if (!bar.IsValid() || bar.Low <= 0m)
            {
                start = t + 1;
                duration = 0;
                state = Phase.Unknown;
            }
            if (t - start < CoreMarketPhasesParameter.Window)
            {
                phases[t] = durations[t] = null;
                continue;
            }

            int first = t - CoreMarketPhasesParameter.Window;
            decimal high = bars[first].High, low = bars[first].Low;
            for (int j = first + 1; j < t; j++)
            {
                high = Math.Max(high, bars[j].High);
                low = Math.Min(low, bars[j].Low);
            }

            // Positive prices guarantee that the range and the fractional limit fit in decimal.
            var next = bar.Close > high ? Phase.Markup : bar.Close < low ? Phase.Markdown : state;
            if (bar.Close <= high && bar.Close >= low && checked(high - low) <= checked(CoreMarketPhasesParameter.NarrowFraction * low))
                next = state switch { Phase.Markup => Phase.Distribution, Phase.Markdown => Phase.Accumulation, _ => state };

            duration = next == state ? duration + 1 : 1;
            state = next;
            phases[t] = (int)state;
            durations[t] = duration;
        }
    }
}
