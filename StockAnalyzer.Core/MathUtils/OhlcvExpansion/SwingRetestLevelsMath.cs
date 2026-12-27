using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class SwingRetestLevelsMath
{
    internal static bool Fill(
        PatternSeriesContext ctx,
        Span<decimal?> retests,
        Span<decimal?> testedTops,
        Span<decimal?> testedBottoms,
        CancellationToken token)
    {
        // Reuse the destination spans for raw FailedSwingZone bounds before projecting in-place.
        FailedSwingZoneMath.Fill(ctx, testedTops, testedBottoms, retests, token);
        return Project(testedTops, testedBottoms, retests, testedTops, testedBottoms, token);
    }

    internal static bool Project(
        ReadOnlySpan<decimal?> tops,
        ReadOnlySpan<decimal?> bottoms,
        ReadOnlySpan<decimal?> retests,
        Span<decimal?> testedTops,
        Span<decimal?> testedBottoms,
        CancellationToken token)
    {
        int count = retests.Length;
        if (tops.Length < count || bottoms.Length < count || testedTops.Length < count || testedBottoms.Length < count)
        {
            throw new ArgumentException("All spans must be at least as long as retests.");
        }

        token.ThrowIfCancellationRequested();
        decimal? prevTop = null, prevBottom = null;
        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            decimal? rawTop = tops[t];
            decimal? rawBottom = bottoms[t];
            decimal? retest = retests[t];
            if (retest is -1m or 1m)
            {
                if (t == 0 || !prevTop.HasValue || !prevBottom.HasValue)
                {
                    testedTops[..count].Clear();
                    testedBottoms[..count].Clear();
                    return false;
                }

                testedTops[t] = prevTop;
                testedBottoms[t] = prevBottom;
            }
            else if (retest is null or 0m)
            {
                testedTops[t] = null;
                testedBottoms[t] = null;
            }
            else
            {
                testedTops[..count].Clear();
                testedBottoms[..count].Clear();
                return false;
            }

            prevTop = rawTop;
            prevBottom = rawBottom;
        }

        return true;
    }
}
