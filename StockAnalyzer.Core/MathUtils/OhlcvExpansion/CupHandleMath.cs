using StockAnalyzer.Core.Models;
using P = StockAnalyzer.Core.Models.Parameters.CoreCupHandleParameter;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

/// <summary>Pure-formation cup-with-handle evaluator (<c>Cup &gt; Handle</c>, optional handle/cup mean volume % filter). A right rim is prepared once, then reused for every permitted handle.</summary>
internal static class CupHandleMath
{
    private const int Width = P.MaxCup - P.MinCupBound + 1;
    private const int RimSlots = P.MaxHandle + 2;

    internal sealed class Scratch
    {
        internal readonly Candidate[] Cups = new Candidate[RimSlots * Width];
        internal readonly decimal[] Ranked = new decimal[P.MaxCup];
        internal readonly int[] Frequencies = new int[P.MaxCup + 1];
        internal readonly decimal[] Volume = new decimal[P.ExhaustiveBars + 1];
    }

    internal struct Candidate
    {
        internal decimal Volume, HandleFloor;
        internal bool Shape;
    }

    internal static long Fill(
        CandleData[] bars,
        int count,
        Span<decimal?> output,
        Scratch s,
        CancellationToken token,
        int minCupBars = P.DefaultCup,
        int minHandleBars = P.DefaultHandle,
        bool requireVolumeConfirmation = P.DefaultRequireVolumeConfirmation,
        decimal maxHandleVolumePercent = P.DefaultHandleVolumePercent)
    {
        if (minCupBars < P.MinCupBound || minCupBars > P.MaxCup)
        {
            throw new ArgumentOutOfRangeException(nameof(minCupBars));
        }
        if (minHandleBars < P.MinHandleBound || minHandleBars > P.MaxHandle)
        {
            throw new ArgumentOutOfRangeException(nameof(minHandleBars));
        }
        if (maxHandleVolumePercent < P.MinHandleVolumePercent || maxHandleVolumePercent > P.MaxHandleVolumePercentBound)
        {
            throw new ArgumentOutOfRangeException(nameof(maxHandleVolumePercent));
        }

        int prepareThreshold = P.MinCupBound + P.MinHandleBound;
        int effectiveMinCup = Math.Max(minCupBars, minHandleBars + 1);
        int minRequiredSpan = effectiveMinCup + minHandleBars;
        decimal volumeFactor = maxHandleVolumePercent / 100m;
        int start = 0;
        decimal prefix = 0m;
        long evaluated = 0;
        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            output[t] = null;
            ref readonly var current = ref bars[t];
            if (!current.IsValid() || current.Low <= 0m) { start = t + 1; prefix = 0m; continue; }

            // Nonnegative Int64 volumes summed for at most Int32.MaxValue bars cannot overflow decimal.
            prefix += (decimal)current.Volume;
            s.Volume[t % s.Volume.Length] = prefix;
            if (t - start < prepareThreshold) continue;
            // Always prepare rim slots from the lowest allowed handle/cup span so RimSlots covers every h in [minHandleBars, MaxHandle].
            PrepareRim(bars, t - P.MinHandleBound - 1, start, s);
            if (t - start < minRequiredSpan) continue;

            decimal high = decimal.MinValue, low = decimal.MaxValue;
            for (int h = 1; h <= P.MaxHandle; h++)
            {
                int b = t - h - 1;
                high = Math.Max(high, bars[b + 1].High);
                low = Math.Min(low, bars[b + 1].Low);
                if (h < minHandleBars) continue;
                int cupStart = Math.Max(minCupBars, h + 1);
                int max = Math.Min(P.MaxCup, b - start + 1);
                if (max < cupStart) break;
                decimal handleV = Volume(s, b + 1, t - 1, start);
                decimal meanHandle = handleV / h;
                bool handle = high <= bars[b].High && bars[t - 1].Close < bars[b].Close && current.Close > bars[b].High;
                int slot = b % RimSlots * Width;
                for (int m = cupStart; m <= max; m++)
                {
                    evaluated++;
                    ref readonly var cup = ref s.Cups[slot + m - P.MinCupBound];
                    output[t] = 0m; // At least one length-eligible candidate (Cup > Handle).
                    if (requireVolumeConfirmation)
                    {
                        bool zeroBoth = cup.Volume == 0m && handleV == 0m;
                        if (!zeroBoth)
                        {
                            if (cup.Volume <= 0m || handleV <= 0m) continue;
                            if (meanHandle >= (cup.Volume / m) * volumeFactor) continue;
                        }
                    }
                    if (cup.Shape && handle && low >= cup.HandleFloor)
                    {
                        output[t] = 1m;
                        break;
                    }
                }
                if (output[t] == 1m) break;
            }
        }
        return evaluated;
    }

    private static decimal Volume(Scratch s, int from, int to, int start) =>
        s.Volume[to % s.Volume.Length] - (from == start ? 0m : s.Volume[(from - 1) % s.Volume.Length]);

    private static void PrepareRim(CandleData[] bars, int b, int start, Scratch s)
    {
        int count = Math.Min(P.MaxCup, b - start + 1);
        for (int j = 0; j < count; j++) s.Ranked[j] = bars[b - j].Low;
        Array.Sort(s.Ranked, 0, count);
        Array.Clear(s.Frequencies, 0, count + 1);
        int slot = b % RimSlots * Width, p = b;
        decimal highest = decimal.MinValue;
        for (int m = 1; m <= count; m++)
        {
            int a = b - m + 1;
            decimal left = bars[a].High, bottom = bars[a].Low;
            highest = Math.Max(highest, left);
            if (bottom <= bars[p].Low) p = a; // Extending left: the earlier equal low owns the bottom.
            int rank = UpperBound(s.Ranked, count, bottom);
            for (int j = rank; j <= count; j += j & -j) s.Frequencies[j]++;
            if (m < P.MinCupBound) continue;

            ref Candidate cup = ref s.Cups[slot + m - P.MinCupBound];
            cup = default;
            cup.Volume = Volume(s, a, b, start);
            if (left != highest || bars[b].High < P.RightRimFactor * left) continue;
            int offset = p - a;
            if (offset < P.FirstBottom * (m - 1) || offset > P.LastBottom * (m - 1)) continue;
            decimal depth = left - bars[p].Low;
            if (depth < P.MinDepth * left || depth > P.MaxDepth * left) continue;
            decimal threshold = bars[p].Low + P.BottomBand * depth;
            int hits = 0;
            for (int j = UpperBound(s.Ranked, count, threshold); j > 0; j -= j & -j) hits += s.Frequencies[j];
            cup.Shape = hits >= (m + P.BottomFractionDenominator - 1) / P.BottomFractionDenominator;
            cup.HandleFloor = left - depth / P.HandleDepthDivisor;
        }
    }

    private static int UpperBound(decimal[] sorted, int count, decimal x)
    {
        int lo = 0, hi = count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (sorted[mid] <= x) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
