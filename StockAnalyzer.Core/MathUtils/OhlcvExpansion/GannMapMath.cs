using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class GannMapMath
{
    internal static void Fill(PatternSeriesContext ctx, int time, int price, int step,
        Span<decimal?> rays, Span<decimal?> balances, Span<decimal?> crosses,
        Span<decimal?> up, Span<decimal?> down, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var options = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = options.ThresholdPercent / 100m;
        var zigzag = new CausalZigZag.State();
        ConfirmedPivot? last = null;
        decimal? slope = null, squareUp = null, squareDown = null;
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            var bar = ctx[t];
            if (bar.IsValid() && bar.Low > 0m)
            {
                try
                {
                    // Price and crossing use the same ray at both t and t-1. A new pivot takes effect next bar.
                    var pivot = zigzag.Advance(ctx, options, threshold, t);
                    decimal? ray = null, balance = null, cross = null;
                    if (last is { } b && slope is { } s)
                    {
                        int age = t - b.Index;
                        ray = checked(b.Price + s * age * price / time);
                        decimal previous = checked(b.Price + s * (age - 1) * price / time);
                        decimal denominator = checked(Math.Abs(s) * age);
                        if (denominator != 0m) balance = checked(Math.Abs(bar.Close - b.Price) / denominator);
                        decimal previousClose = ctx[t - 1].Close;
                        cross = previousClose <= previous && bar.Close > ray ? 1m :
                            previousClose >= previous && bar.Close < ray ? -1m : 0m;
                    }
                    (rays[t], balances[t], crosses[t], up[t], down[t]) = (ray, balance, cross, squareUp, squareDown);
                    if (pivot is { } next)
                    {
                        if (last is { } a && next.Index > a.Index)
                        {
                            slope = checked((next.Price - a.Price) / (next.Index - a.Index));
                            (squareUp, squareDown) = GannSquareOfNineValues.SingleLevel(next.Price, step);
                        }
                        last = next;
                    }
                    continue;
                }
                catch (OverflowException) { /* G07: start a new segment after this bar. */ }
            }
            zigzag = default;
            last = null;
            slope = squareUp = squareDown = null;
            rays[t] = balances[t] = crosses[t] = up[t] = down[t] = null;
        }
    }
}
