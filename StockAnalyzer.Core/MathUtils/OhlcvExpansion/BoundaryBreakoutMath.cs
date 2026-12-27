using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using Limits = StockAnalyzer.Core.Models.Parameters.CoreBoundaryBreakoutParameter;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class BoundaryBreakoutMath
{
    internal struct TupleState
    {
        private ConfirmedPivot _a, _b, _c, _d;
        private int _count;
        private bool _crossed;

        internal void Accept(ConfirmedPivot pivot)
        {
            (_a, _b, _c, _d) = (_b, _c, _d, pivot);
            if (_count < Limits.PivotCount) _count++;
            _crossed = false;
        }

        internal (decimal? Shape, decimal? Break) Evaluate(PatternSeriesContext ctx, int t, int segmentStart, Limits? parameters = null)
        {
            if (!TryClassify(ctx, t, segmentStart, out var code, out int span, out var h1, out var h2, out var l1, out var l2, out decimal u, out decimal d))
                return _count < Limits.PivotCount ? default((decimal?, decimal?)) : ((decimal?)0m, (decimal?)0m);

            // The selected final shape owns its minimum; a short pennant is not a triangle.
            if (parameters != null && span + 1 < parameters.MinimumFor(code)) return (0m, 0m);

            return ((decimal)code, NextBreakSignal(ctx, t, code, h1, h2, l1, l2, u, d));
        }

        internal (decimal? Breakout, decimal? Formation) EvaluateSingleShape(
            PatternSeriesContext ctx,
            int t,
            int segmentStart,
            Limits.ShapeCode targetShape,
            int minFormationBars)
        {
            if (!TryClassify(ctx, t, segmentStart, out var code, out int span, out var h1, out var h2, out var l1, out var l2, out decimal u, out decimal d))
                return _count < Limits.PivotCount ? default((decimal?, decimal?)) : ((decimal?)0m, (decimal?)0m);

            if (code != targetShape || span + 1 < minFormationBars)
                return (0m, 0m);

            return (NextBreakSignal(ctx, t, code, h1, h2, l1, l2, u, d), 1m);
        }

        private bool TryClassify(
            PatternSeriesContext ctx,
            int t,
            int segmentStart,
            out Limits.ShapeCode code,
            out int span,
            out ConfirmedPivot h1,
            out ConfirmedPivot h2,
            out ConfirmedPivot l1,
            out ConfirmedPivot l2,
            out decimal u,
            out decimal d)
        {
            code = Limits.ShapeCode.None;
            span = 0;
            h1 = h2 = l1 = l2 = default;
            u = d = 0m;

            if (_count < Limits.PivotCount) return false;
            int first = _a.Index, last = _d.Index;
            span = last - first;
            if (span < Limits.MinSpan || span > Limits.MaxSpan || t - first > Limits.MaxAge)
                return false;

            (h1, h2, l1, l2) = _a.IsHigh ? (_a, _c, _b, _d) : (_b, _d, _a, _c);
            if (h1.Index >= h2.Index || l1.Index >= l2.Index) return false;
            decimal u0 = Line(h1, h2, first), d0 = Line(l1, l2, first);
            u = Line(h1, h2, t);
            d = Line(l1, l2, t);
            if (u0 <= d0 || u <= d) return false;

            decimal flat = Limits.FlatFraction * ctx[first].Close;
            int upperSign = Direction(Line(h1, h2, last) - u0, flat);
            int lowerSign = Direction(Line(l1, l2, last) - d0, flat);
            if (upperSign == 0 && lowerSign == 0)
                code = Limits.ShapeCode.Rectangle;
            // Width shrinks iff the upper slope is smaller. Compare the two
            // positive-denominator slopes before division so parallel rails stay parallel.
            else if ((h2.Price - h1.Price) * (l2.Index - l1.Index) <
                     (l2.Price - l1.Price) * (h2.Index - h1.Index))
                code = (upperSign, lowerSign) switch
                {
                    (1, 1) => Limits.ShapeCode.RisingWedge,
                    (-1, -1) => Limits.ShapeCode.FallingWedge,
                    (0, 1) => Limits.ShapeCode.AscendingTriangle,
                    (-1, 0) => Limits.ShapeCode.DescendingTriangle,
                    (-1, 1) => Limits.ShapeCode.SymmetricTriangle,
                    _ => Limits.ShapeCode.None
                };
            else code = Limits.ShapeCode.None;

            if (code == Limits.ShapeCode.SymmetricTriangle && span <= Limits.MaxPennantSpan &&
                first - segmentStart >= Limits.PoleLookback &&
                Math.Abs(ctx[first].Close / ctx[first - Limits.PoleLookback].Close - 1m) >= Limits.PoleFraction)
                code = Limits.ShapeCode.Pennant;

            return true;
        }

        private int NextBreakSignal(
            PatternSeriesContext ctx,
            int t,
            Limits.ShapeCode code,
            ConfirmedPivot h1,
            ConfirmedPivot h2,
            ConfirmedPivot l1,
            ConfirmedPivot l2,
            decimal u,
            decimal d)
        {
            int signal = 0;
            if (!_crossed && code != Limits.ShapeCode.None)
            {
                decimal prev = ctx[t - 1].Close, close = ctx[t].Close;
                if (prev <= Line(h1, h2, t - 1) && close > u) signal = 1;
                else if (prev >= Line(l1, l2, t - 1) && close < d) signal = -1;
                _crossed = signal != 0;
            }
            return signal;
        }

        private static decimal Line(ConfirmedPivot a, ConfirmedPivot b, int x) =>
            checked(a.Price + (b.Price - a.Price) * (x - a.Index) / (b.Index - a.Index));
        private static int Direction(decimal change, decimal flat) =>
            Math.Abs(change) <= flat ? 0 : Math.Sign(change);
    }

    internal static void Fill(PatternSeriesContext ctx, Span<decimal?> shapes, Span<decimal?> breaks, CancellationToken token, Limits? parameters = null)
    {
        var opts = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = opts.ThresholdPercent / 100m;
        CausalZigZag.State z = default;
        TupleState state = default;
        int start = 0;
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            if (ctx.IsValid(t))
            {
                try
                {
                    var result = state.Evaluate(ctx, t, start, parameters);
                    if (z.Advance(ctx, opts, threshold, t) is { } pivot) state.Accept(pivot);
                    (shapes[t], breaks[t]) = result;
                    continue;
                }
                catch (OverflowException) { /* Reset this segment, preserving previously published bars. */ }
            }
            shapes[t] = breaks[t] = null;
            z = default;
            state = default;
            start = t + 1;
        }
    }

    internal static void FillSingleShape(
        PatternSeriesContext ctx,
        Limits.ShapeCode targetShape,
        int minFormationBars,
        Span<decimal?> breaks,
        Span<decimal?> formations,
        CancellationToken token)
    {
        var opts = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = opts.ThresholdPercent / 100m;
        CausalZigZag.State z = default;
        TupleState state = default;
        int start = 0;
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            if (ctx.IsValid(t))
            {
                try
                {
                    var result = state.EvaluateSingleShape(ctx, t, start, targetShape, minFormationBars);
                    if (z.Advance(ctx, opts, threshold, t) is { } pivot) state.Accept(pivot);
                    (breaks[t], formations[t]) = result;
                    continue;
                }
                catch (OverflowException) { /* Reset this segment, preserving previously published bars. */ }
            }
            breaks[t] = formations[t] = null;
            z = default;
            state = default;
            start = t + 1;
        }
    }
}
