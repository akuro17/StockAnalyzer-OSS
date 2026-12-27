using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class IchimokuProjectionsMath
{
    private static readonly ProjectionTargetSelection Selection = new(true, false, true, true, true);

    internal static void Fill(PatternSeriesContext ctx, Span<decimal?> waves, Span<decimal?> nTargets,
        Span<decimal?> vTargets, Span<decimal?> eTargets, Span<decimal?> ntTargets, Span<decimal?> timeHits,
        Span<ProjectionTargetResult> scratch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var options = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = options.ThresholdPercent / 100m;
        CausalZigZag.State zigzag = default;
        ConfirmedPivot? b = null, c = null;
        decimal? wave = null, n = null, v = null, e = null, nt = null;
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
                        wave = n = v = e = nt = null;
                        if (a is { } first && b is { } middle &&
                            pivot.Price > Math.Min(first.Price, middle.Price) &&
                            pivot.Price < Math.Max(first.Price, middle.Price))
                        {
                            // The owner's decimal operation order is authoritative. Exclude the percentage target.
                            // The buffer is supplied once per invocation. Publish only after all four prices succeed.
                            TargetPriceProjectionValues.Targets(first.Price, middle.Price, pivot.Price, Selection, scratch);
                            wave = middle.Price > first.Price ? 1m : -1m;
                            // The drawing owner writes V, N, E, NT in this order.
                            v = scratch[0].Price;
                            n = scratch[1].Price;
                            e = scratch[2].Price;
                            nt = scratch[3].Price;
                        }
                    }
                    waves[t] = wave;
                    nTargets[t] = n;
                    vTargets[t] = v;
                    eTargets[t] = e;
                    ntTargets[t] = nt;
                    timeHits[t] = wave.HasValue ? IchimokuTimeNumbers.BasicNumbers.Contains(t - c!.Value.Index + 1) ? 1m : 0m : null;
                    continue;
                }
                catch (OverflowException) { /* G07: discard this bar and all pending anchors. */ }
            }
            zigzag = default;
            b = c = null;
            waves[t] = nTargets[t] = vTargets[t] = eTargets[t] = ntTargets[t] = timeHits[t] = wave = n = v = e = nt = null;
        }
    }
}
