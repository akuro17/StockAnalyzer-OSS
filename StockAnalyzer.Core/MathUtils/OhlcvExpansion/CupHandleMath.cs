using StockAnalyzer.Core.Models;
using P = StockAnalyzer.Core.Models.Parameters.CoreCupHandleParameter;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

/// <summary>Bullish daily proxy. A right rim is prepared once, then reused for every permitted handle.</summary>
internal static class CupHandleMath
{
    private const int Width = P.MaxCup - P.MinCup + 1;
    private const int RimSlots = P.MaxHandle + 2;
    // At this magnitude a positive decimal has integral steps; the last safe input rounds down.
    private static readonly decimal MaxTrendBase = decimal.MaxValue / P.TrendFactor;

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
        internal bool Shape, TrendOverflow;
    }

    internal static long Fill(CandleData[] bars, int count, Span<decimal?> output, Scratch s, CancellationToken token)
    {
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
            if (t - start < P.MinBars - 1) continue;
            PrepareRim(bars, t - P.MinHandle - 1, start, s);
            if (current.Volume == 0) continue;
            decimal prior = Volume(s, t - P.VolumePeriod, t - 1, start);
            if (prior == 0m) continue;
            bool breakVolume = current.Volume >= P.BreakoutVolume * (prior / P.VolumePeriod);
            decimal high = decimal.MinValue, low = decimal.MaxValue;
            bool isReset = false;
            for (int h = 1; h <= P.MaxHandle; h++)
            {
                int b = t - h - 1;
                high = Math.Max(high, bars[b + 1].High);
                low = Math.Min(low, bars[b + 1].Low);
                if (h < P.MinHandle) continue;
                int max = Math.Min(P.MaxCup, b - start - P.TrendBars + 1);
                if (max < P.MinCup) break;
                decimal handleV = Volume(s, b + 1, t - 1, start);
                if (handleV == 0m) continue;
                decimal meanHandle = handleV / h;
                bool handle = high <= bars[b].High && bars[t - 1].Close < bars[b].Close && current.Close > bars[b].High;
                int slot = b % RimSlots * Width;
                for (int m = P.MinCup; m <= max; m++)
                {
                    evaluated++;
                    ref readonly var cup = ref s.Cups[slot + m - P.MinCup];
                    if (cup.Volume == 0m) continue;
                    if (cup.TrendOverflow) { isReset = true; break; }
                    output[t] = 0m; // At least one volume-eligible candidate.
                    if (cup.Shape && handle && breakVolume && low >= cup.HandleFloor && meanHandle < cup.Volume / m)
                    {
                        output[t] = 1m;
                        break;
                    }
                }
                if (isReset || output[t] == 1m) break;
            }
            if (isReset) { output[t] = null; start = t + 1; prefix = 0m; }
        }
        return evaluated;
    }

    private static decimal Volume(Scratch s, int from, int to, int start) =>
        s.Volume[to % s.Volume.Length] - (from == start ? 0m : s.Volume[(from - 1) % s.Volume.Length]);

    private static void PrepareRim(CandleData[] bars, int b, int start, Scratch s)
    {
        int count = Math.Min(P.MaxCup, b - start - P.TrendBars + 1);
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
            if (m < P.MinCup) continue;

            ref Candidate cup = ref s.Cups[slot + m - P.MinCup];
            cup = default;
            cup.Volume = Volume(s, a, b, start);
            if (cup.Volume == 0) continue;
            decimal trendBase = bars[a - P.TrendBars].Close;
            if (trendBase > MaxTrendBase) { cup.TrendOverflow = true; continue; }
            decimal required = checked(P.TrendFactor * trendBase);
            if (bars[a].Close < required || left != highest || bars[b].High < P.RightRimFactor * left) continue;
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
