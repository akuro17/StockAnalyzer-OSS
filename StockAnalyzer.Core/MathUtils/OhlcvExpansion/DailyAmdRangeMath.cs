using System.Buffers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class DailyAmdRangeMath
{
    internal static bool Fill(
        ReadOnlySpan<CandleData> bars,
        int startIndex,
        Span<decimal?> rangeHighs,
        Span<decimal?> rangeLows,
        Span<decimal?> phaseAges,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int count = bars.Length;
        if (startIndex < 0 || startIndex > count)
        {
            throw new ArgumentOutOfRangeException(nameof(startIndex));
        }

        int visibleCount = count - startIndex;
        if (rangeHighs.Length < visibleCount || rangeLows.Length < visibleCount || phaseAges.Length < visibleCount)
        {
            throw new ArgumentException("Destination spans are shorter than the visible output slice.");
        }

        if (count == 0)
        {
            return true;
        }

        decimal?[] scratch = ArrayPool<decimal?>.Shared.Rent(count * 2);
        try
        {
            Span<decimal?> phases = scratch.AsSpan(0, count);
            Span<decimal?> sides = scratch.AsSpan(count, count);
            DailyAmdMath.Fill(bars, 0, phases, sides, token);
            return Project(bars, phases, startIndex, rangeHighs, rangeLows, phaseAges, token);
        }
        finally
        {
            ArrayPool<decimal?>.Shared.Return(scratch);
        }
    }

    internal static bool Project(
        ReadOnlySpan<CandleData> bars,
        ReadOnlySpan<decimal?> phases,
        int startIndex,
        Span<decimal?> rangeHighs,
        Span<decimal?> rangeLows,
        Span<decimal?> phaseAges,
        CancellationToken token)
    {
        int count = bars.Length;
        if (phases.Length < count)
        {
            throw new ArgumentException("Phases span must be at least as long as bars.", nameof(phases));
        }

        if (startIndex < 0 || startIndex > count)
        {
            throw new ArgumentOutOfRangeException(nameof(startIndex));
        }

        int visibleCount = count - startIndex;
        if (rangeHighs.Length < visibleCount || rangeLows.Length < visibleCount || phaseAges.Length < visibleCount)
        {
            throw new ArgumentException("Destination spans are shorter than the visible output slice.");
        }

        token.ThrowIfCancellationRequested();
        int consecutiveValid = 0;
        int? previousPhase = null;
        decimal? frozenHigh = null;
        decimal? frozenLow = null;
        int age = 0;

        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            ref readonly var bar = ref bars[t];
            int output = t - startIndex;
            bool isValidBar = bar.IsValid() && bar.Low > 0m;
            decimal? rawPhase = phases[t];

            if (!isValidBar)
            {
                if (rawPhase.HasValue)
                {
                    ClearSlice(rangeHighs, rangeLows, phaseAges, visibleCount);
                    return false;
                }

                consecutiveValid = 0;
                previousPhase = null;
                frozenHigh = null;
                frozenLow = null;
                age = 0;
                if (output >= 0)
                {
                    rangeHighs[output] = null;
                    rangeLows[output] = null;
                    phaseAges[output] = null;
                }
                continue;
            }

            consecutiveValid++;
            if (consecutiveValid < CoreDailyAmdParameter.WindowBars)
            {
                if (rawPhase.HasValue)
                {
                    ClearSlice(rangeHighs, rangeLows, phaseAges, visibleCount);
                    return false;
                }

                previousPhase = null;
                frozenHigh = null;
                frozenLow = null;
                age = 0;
                if (output >= 0)
                {
                    rangeHighs[output] = null;
                    rangeLows[output] = null;
                    phaseAges[output] = null;
                }
                continue;
            }

            if (!rawPhase.HasValue || rawPhase.Value is not (0m or 1m or 2m or 3m))
            {
                ClearSlice(rangeHighs, rangeLows, phaseAges, visibleCount);
                return false;
            }

            int nextPhase = (int)rawPhase.Value;
            if (!IsAllowedTransition(previousPhase, nextPhase))
            {
                ClearSlice(rangeHighs, rangeLows, phaseAges, visibleCount);
                return false;
            }

            if (nextPhase == 0)
            {
                frozenHigh = null;
                frozenLow = null;
                age = 0;
            }
            else if (nextPhase == 1)
            {
                if (previousPhase != 1)
                {
                    decimal high = bar.High;
                    decimal low = bar.Low;
                    for (int i = t - CoreDailyAmdParameter.WindowBars + 1; i < t; i++)
                    {
                        high = Math.Max(high, bars[i].High);
                        low = Math.Min(low, bars[i].Low);
                    }

                    frozenHigh = high;
                    frozenLow = low;
                    age = 1;
                }
                else
                {
                    if (!frozenHigh.HasValue || !frozenLow.HasValue || age < 1)
                    {
                        ClearSlice(rangeHighs, rangeLows, phaseAges, visibleCount);
                        return false;
                    }

                    age++;
                }
            }
            else
            {
                if (!frozenHigh.HasValue || !frozenLow.HasValue || age < 1)
                {
                    ClearSlice(rangeHighs, rangeLows, phaseAges, visibleCount);
                    return false;
                }

                age = previousPhase == nextPhase ? age + 1 : 1;
            }

            previousPhase = nextPhase;
            if (output >= 0)
            {
                if (nextPhase == 0)
                {
                    rangeHighs[output] = null;
                    rangeLows[output] = null;
                    phaseAges[output] = null;
                }
                else
                {
                    rangeHighs[output] = frozenHigh;
                    rangeLows[output] = frozenLow;
                    phaseAges[output] = age;
                }
            }
        }

        return true;
    }

    private static bool IsAllowedTransition(int? previous, int next) => previous switch
    {
        null => next is 0 or 1,
        0 => next is 0 or 1,
        1 => next is 0 or 1 or 2,
        2 => next is 0 or 2 or 3,
        3 => next == 0,
        _ => false,
    };

    private static void ClearSlice(Span<decimal?> rangeHighs, Span<decimal?> rangeLows, Span<decimal?> phaseAges, int count)
    {
        rangeHighs[..count].Clear();
        rangeLows[..count].Clear();
        phaseAges[..count].Clear();
    }
}
