using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class ReversalEvidenceMath
{
    internal static void Fill(PatternSeriesContext ctx, Span<decimal?> lower, Span<decimal?> upper,
        Span<decimal?> body, Span<decimal?> reversal, CancellationToken token)
    {
        int start = 0;
        token.ThrowIfCancellationRequested();
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            if (ctx.IsValid(t))
            {
                try
                {
                    var b = ctx[t];
                    decimal width = b.High - b.Low;
                    decimal? signal = null;
                    if (t - start >= CoreReversalEvidenceParameter.Window && b.Volume > 0 &&
                        PatternMath.TryAverageVolume(ctx, t - 1, CoreReversalEvidenceParameter.Window, out decimal meanVolume) && meanVolume > 0m)
                        signal = Evaluate(ctx, t, b, meanVolume);

                    lower[t] = width > 0m ? b.LowerShadow / width : null;
                    upper[t] = width > 0m ? b.UpperShadow / width : null;
                    body[t] = width > 0m ? (b.Close - b.Open) / width : null;
                    reversal[t] = signal;
                    continue;
                }
                catch (OverflowException) { /* The failed bar cannot seed the next segment. */ }
            }
            lower[t] = upper[t] = body[t] = reversal[t] = null;
            start = t + 1;
        }
    }

    private static decimal Evaluate(PatternSeriesContext ctx, int t, in CandleData bar, decimal meanVolume)
    {
        var prev = ctx[t - 1];
        bool up = bar.Close > bar.Open && bar.Close > prev.High;
        bool down = bar.Close < bar.Open && bar.Close < prev.Low;
        if ((!up && !down) || prev.Volume < CoreReversalEvidenceParameter.VolumeMultiple * meanVolume) return 0m;
        for (int j = t - CoreReversalEvidenceParameter.RunLength; j < t; j++)
        {
            var b = ctx[j];
            if (up ? b.Close >= b.Open : b.Close <= b.Open) return 0m;
        }

        // Keep the old segment's overflow observable at the evaluation bar, not during warm-up.
        decimal sum = 0m;
        for (int j = t - CoreReversalEvidenceParameter.Window; j < t; j++) sum = checked(sum + ctx[j].Close);
        decimal mean = sum / CoreReversalEvidenceParameter.Window;
        return up ? (prev.Close <= checked(CoreReversalEvidenceParameter.LowerFactor * mean) ? 1m : 0m)
            : (prev.Close >= checked(CoreReversalEvidenceParameter.UpperFactor * mean) ? -1m : 0m);
    }
}
