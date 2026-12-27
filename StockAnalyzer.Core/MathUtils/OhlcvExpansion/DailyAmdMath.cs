using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class DailyAmdMath
{
    private enum Phase
    {
        Idle,
        Accumulation,
        Manipulation,
        Distribution,
    }

    internal static void Fill(
        ReadOnlySpan<CandleData> bars,
        int startIndex,
        Span<decimal?> phases,
        Span<decimal?> sides,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Phase phase = Phase.Idle;
        int entry = 0, segmentStart = 0, side = 0;
        decimal upper = 0m, lower = 0m;
        for (int t = 0; t < bars.Length; t++)
        {
            token.ThrowIfCancellationRequested();
            ref readonly var bar = ref bars[t];
            int output = t - startIndex;
            if (!bar.IsValid() || bar.Low <= 0m)
            {
                segmentStart = t + 1;
                phase = Phase.Idle;
                side = 0;
            }

            if (t - segmentStart + 1 < CoreDailyAmdParameter.WindowBars)
            {
                if (output >= 0)
                {
                    phases[output] = sides[output] = null;
                }

                continue;
            }

            switch (phase)
            {
                case Phase.Idle:
                    upper = bar.High;
                    lower = bar.Low;
                    for (int i = t - CoreDailyAmdParameter.WindowBars + 1; i < t; i++)
                    {
                        upper = Math.Max(upper, bars[i].High);
                        lower = Math.Min(lower, bars[i].Low);
                    }

                    // Both operands are positive; the width and fraction-of-low cannot exceed MaxValue.
                    if (upper > lower && checked(upper - lower) <= checked(CoreDailyAmdParameter.MaxWidthFraction * lower))
                    {
                        phase = Phase.Accumulation;
                        entry = t;
                    }

                    break;
                case Phase.Accumulation:
                case Phase.Manipulation:
                    bool below = bar.Low < lower, above = bar.High > upper;
                    if (t - entry > CoreDailyAmdParameter.MaxPhaseAge || (below && above))
                    {
                        phase = Phase.Idle;
                        side = 0;
                    }
                    else if (phase == Phase.Accumulation && (below || above))
                    {
                        if (bar.Close >= lower && bar.Close <= upper)
                        {
                            phase = Phase.Manipulation;
                            side = below ? 1 : -1;
                            entry = t;
                        }
                        else
                        {
                            phase = Phase.Idle;
                        }
                    }
                    else if (phase == Phase.Manipulation)
                    {
                        if (side > 0 ? bar.Close > upper : bar.Close < lower)
                        {
                            phase = Phase.Distribution;
                        }
                        else if (below || above)
                        {
                            phase = Phase.Idle;
                            side = 0;
                        }
                    }

                    break;
                case Phase.Distribution:
                    phase = Phase.Idle;
                    side = 0;
                    break;
            }

            if (output >= 0)
            {
                phases[output] = (int)phase;
                sides[output] = side;
            }
        }
    }
}
