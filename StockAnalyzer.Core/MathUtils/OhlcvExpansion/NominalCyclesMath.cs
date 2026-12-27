using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class NominalCyclesMath
{
    private struct Pair
    {
        internal ConfirmedPivot? First, Last;

        internal void Add(ConfirmedPivot pivot) => (First, Last) = (Last, pivot);

        internal readonly int Gap(int first) =>
            First is { } a && Last is { } b && a.Index >= first ? b.Index - a.Index : 0;

        internal readonly decimal Line(int index)
        {
            var a = First!.Value;
            var b = Last!.Value;
            return checked(a.Price + ((b.Price - a.Price) * (index - a.Index) / (b.Index - a.Index)));
        }
    }

    internal readonly record struct Row(decimal? ObservedPeriod, decimal? Phase, decimal? FLD,
        decimal? VtlLow, decimal? VtlHigh, decimal? Signal, decimal? Target);

    internal sealed class Columns(int count)
    {
        internal decimal?[] ObservedPeriod { get; } = new decimal?[count];
        internal decimal?[] Phase { get; } = new decimal?[count];
        internal decimal?[] FLD { get; } = new decimal?[count];
        internal decimal?[] VtlLow { get; } = new decimal?[count];
        internal decimal?[] VtlHigh { get; } = new decimal?[count];
        internal decimal?[] Signal { get; } = new decimal?[count];
        internal decimal?[] Target { get; } = new decimal?[count];

        internal void Set(int index, Row row)
        {
            ObservedPeriod[index] = row.ObservedPeriod;
            Phase[index] = row.Phase;
            FLD[index] = row.FLD;
            VtlLow[index] = row.VtlLow;
            VtlHigh[index] = row.VtlHigh;
            Signal[index] = row.Signal;
            Target[index] = row.Target;
        }
    }

    internal static int ResolvePeriod(int gap, NominalCyclePeriod requested)
    {
        if (requested != NominalCyclePeriod.Auto) return (int)requested;
        // Approved tolerance bands do not intersect; at most one relative-error candidate exists.
        foreach (int period in CoreNominalCyclesParameter.CandidatePeriods)
            if (Accept(gap, period)) return period;
        return 0;
    }

    private static bool Accept(int gap, int period) => Math.Abs(gap - period) <= period / CoreNominalCyclesParameter.ToleranceDivisor;

    private static decimal FLD(PatternSeriesContext context, int index) => checked((context[index].High + context[index].Low) / 2m);

    internal static void Fill(PatternSeriesContext context, NominalCyclePeriod requested, int startIndex,
        Columns columns, CancellationToken token)
    {
        var options = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = options.ThresholdPercent / 100m;
        CausalZigZag.State zigzag = default;
        Pair lows = default, highs = default;
        int segment = 0;
        for (int t = 0; t < context.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            Row row = default;
            if (context.IsValid(t))
            {
                try
                {
                    var confirmed = zigzag.Advance(context, options, threshold, t);
                    int first = Math.Max(segment, t - CoreNominalCyclesParameter.PivotWindow);
                    int lowGap = lows.Gap(first), highGap = highs.Gap(first);
                    int period = ResolvePeriod(lowGap, requested);
                    if (period > 0)
                        row = Evaluate(context, t, segment, period, lowGap, highGap, in lows, in highs);
                    // Strictly before t: a pivot confirmed on this bar first participates on the next bar.
                    if (confirmed is { } p)
                    {
                        if (p.IsHigh) highs.Add(p);
                        else lows.Add(p);
                    }
                    if (t >= startIndex) columns.Set(t - startIndex, row);
                    continue;
                }
                catch (OverflowException) { /* G07: restart from the next bar. */ }
            }

            if (t >= startIndex) columns.Set(t - startIndex, default);
            segment = t + 1;
            zigzag = default;
            lows = highs = default;
        }
    }

    private static Row Evaluate(PatternSeriesContext ctx, int t, int segment, int period,
        int lowGap, int highGap, in Pair lows, in Pair highs)
    {
        checked
        {
            bool hasLow = Accept(lowGap, period), hasHigh = Accept(highGap, period);
            decimal? phase = hasLow ? ((t - lows.Last!.Value.Index) % lowGap) / (decimal)lowGap : null;
            decimal? low = hasLow ? lows.Line(t) : null, high = hasHigh ? highs.Line(t) : null;
            int lagged = t - period / 2;
            decimal? fld = lagged >= segment ? FLD(ctx, lagged) : null;
            decimal? signal = null, target = null;
            if (hasLow || hasHigh)
            {
                decimal old = ctx[t - 1].Close, close = ctx[t].Close;
                bool down = hasLow && lows.Last!.Value.Price > lows.First!.Value.Price && close < low && old >= lows.Line(t - 1);
                bool up = hasHigh && highs.Last!.Value.Price < highs.First!.Value.Price && close > high && old <= highs.Line(t - 1);
                signal = (up ? 1 : 0) - (down ? 1 : 0);
                if (lagged > segment && fld is { } current)
                {
                    if (hasLow && close > current && old <= FLD(ctx, lagged - 1)) target = 2m * current - lows.Last!.Value.Price;
                    else if (hasHigh && close < current && old >= FLD(ctx, lagged - 1)) target = 2m * current - highs.Last!.Value.Price;
                }
            }
            return new(hasLow ? lowGap : null, phase, fld, low, high, signal, target);
        }
    }
}
