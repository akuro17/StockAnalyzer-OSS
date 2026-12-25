using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class RangeImpulseMath
{
    internal static void Fill(PatternSeriesContext ctx, Span<decimal?> equilibrium, Span<decimal?> position,
        Span<decimal?> premiumSide, Span<decimal?> impulse, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        const int n = CoreRangeImpulseParameter.Window, period = CoreRangeImpulseParameter.AtrPeriod;
        // Prepare the owner's optional prefix storage before the hot loop; extreme inputs use its exact window fallback.
        if (ctx.Count > period + 1) ctx.TryGetContextStats(period, period, out _, out _);
        int start = 0;
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            if (ctx.IsValid(t))
            {
                try
                {
                    var bar = ctx[t];
                    decimal? eq = null, pos = null, side = null, move = null;
                    if (t - start >= n)
                    {
                        var first = ctx[t - n];
                        decimal u = first.High, d = first.Low;
                        for (int j = t - n + 1; j < t; j++)
                        {
                            var prev = ctx[j];
                            u = Math.Max(u, prev.High);
                            d = Math.Min(d, prev.Low);
                        }
                        eq = checked((u + d) / 2m);
                        if (u != d)
                        {
                            pos = checked((bar.Close - d) / (u - d));
                            side = Math.Sign(bar.Close - eq.Value);
                        }
                    }
                    if (t - start > period && PatternMath.TryAtrCtx(ctx, t - 1, period, out decimal atr, out _) && atr > 0m)
                    {
                        decimal body = bar.Close - bar.Open;
                        var prior = ctx[t - 2];
                        bool gap = body > 0m ? bar.Low > prior.High : bar.High < prior.Low;
                        move = gap && Math.Abs(body) > checked(CoreRangeImpulseParameter.AtrMultiplier * atr) ? Math.Sign(body) : 0m;
                    }
                    (equilibrium[t], position[t], premiumSide[t], impulse[t]) = (eq, pos, side, move);
                    continue;
                }
                catch (OverflowException) { /* G07: the failing bar is not the start of a new segment. */ }
            }
            equilibrium[t] = position[t] = premiumSide[t] = impulse[t] = null;
            start = t + 1;
        }
    }
}
