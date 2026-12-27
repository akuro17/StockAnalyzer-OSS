using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class FailedSwingZoneMath
{
    internal static void Fill(PatternSeriesContext ctx, Span<decimal?> tops, Span<decimal?> bottoms,
        Span<decimal?> retests, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var options = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = options.ThresholdPercent / 100m;
        CausalZigZag.State zigzag = default;
        ConfirmedPivot? a = null, b = null, c = null;
        bool consumed = false;
        int direction = 0, createdAt = 0;
        decimal top = 0m, bottom = 0m;
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            var bar = ctx[t];
            if (bar.IsValid() && bar.Low > 0m)
            {
                try
                {
                    // Advance can overflow. Publish nothing until it succeeds; the pivot itself is for t+1.
                    var confirmed = zigzag.Advance(ctx, options, threshold, t);
                    decimal? retest = a.HasValue ? 0m : null;
                    if (direction != 0)
                    {
                        if (t - createdAt > CoreFailedSwingZoneParameter.MaxZoneAge ||
                            (direction < 0 ? bar.Close > top : bar.Close < bottom))
                            direction = 0;
                        else if (bar.Low <= top && bar.High >= bottom)
                        {
                            retest = direction;
                            direction = 0;
                        }
                    }

                    if (!consumed && a is { } first && b is { } middle && c is { } last)
                    {
                        decimal previousClose = ctx[t - 1].Close;
                        int cross = last.IsHigh && last.Price < first.Price && previousClose >= middle.Price && bar.Close < middle.Price ? -1 :
                            !last.IsHigh && last.Price > first.Price && previousClose <= middle.Price && bar.Close > middle.Price ? 1 : 0;
                        if (cross != 0)
                        {
                            var origin = ctx[last.Index];
                            (direction, createdAt, top, bottom, consumed) = (cross, t, origin.High, origin.Low, true);
                        }
                    }
                    tops[t] = direction == 0 ? null : top;
                    bottoms[t] = direction == 0 ? null : bottom;
                    retests[t] = retest;

                    if (confirmed is { } pivot)
                    {
                        (a, b, c) = (b, c, pivot);
                        consumed = false;
                    }
                    continue;
                }
                catch (OverflowException) { /* Reset only the affected bar and subsequent segment. */ }
            }
            tops[t] = bottoms[t] = retests[t] = null;
            zigzag = default;
            a = b = c = null;
            direction = 0;
            consumed = false;
        }
    }
}
