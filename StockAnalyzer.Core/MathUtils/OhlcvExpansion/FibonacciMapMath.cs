using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class FibonacciMapMath
{
    internal static void Fill(PatternSeriesContext ctx, decimal r, decimal s, Span<decimal?> retrace,
        Span<decimal?> extension, Span<decimal?> timeHit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var options = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = options.ThresholdPercent / 100m;
        var zigzag = new CausalZigZag.State();
        ConfirmedPivot? b = null, c = null;
        decimal? retracement = null, projection = null;
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            var bar = ctx[t];
            if (bar.IsValid() && bar.Low > 0m)
            {
                try
                {
                    if (zigzag.Advance(ctx, options, threshold, t) is { } pivot)
                    {
                        var a = b;
                        b = c;
                        c = pivot;
                        if (a.HasValue && b.HasValue)
                        {
                            decimal impulse = checked(b.Value.Price - a.Value.Price);
                            retracement = checked(b.Value.Price - r * impulse);
                            projection = checked(pivot.Price + s * impulse);
                        }
                    }
                    retrace[t] = retracement;
                    extension[t] = projection;
                    timeHit[t] = retracement.HasValue ? IsTimeHit(t - c!.Value.Index) ? 1m : 0m : null;
                    continue;
                }
                catch (OverflowException) { /* G07: discard this bar and all pending anchors. */ }
            }
            zigzag = default;
            b = c = null;
            retrace[t] = extension[t] = timeHit[t] = retracement = projection = null;
        }
    }

    private static bool IsTimeHit(int age)
    {
        if (age < CoreFibonacciMapParameter.FirstTimeBar || age > CoreFibonacciMapParameter.LastTimeBar) return false;
        int current = CoreFibonacciMapParameter.FirstTimeBar, next = CoreFibonacciMapParameter.SecondTimeBar;
        while (current < age) (current, next) = (next, current + next);
        return current == age;
    }
}
