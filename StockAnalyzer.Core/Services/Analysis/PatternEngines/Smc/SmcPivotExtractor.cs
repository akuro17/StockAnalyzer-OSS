using System;

namespace StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc;

/// <summary>
/// Causal fractal swing extractor for Smart Money Concepts liquidity pools.
/// Evaluates candidate bar <c>i = t - rightBars</c> at confirmation bar <c>t</c>,
/// using strict left inequality and non-strict right inequality (first bar of a flat top/bottom wins),
/// with independent Swing High and Swing Low checks so outside bars can emit both.
/// </summary>
internal static class SmcPivotExtractor
{
    internal readonly record struct ExtractedSwings(bool HasHigh, decimal HighPrice, bool HasLow, decimal LowPrice, int PivotIndex);

    /// <summary>
    /// Evaluates candidate bar <c>i = t - rightBars</c> at bar <paramref name="t"/>.
    /// Returns <see langword="true"/> if at least one Swing High or Swing Low is confirmed at bar <paramref name="t"/>.
    /// </summary>
    public static bool TryExtractAt(
        PatternSeriesContext ctx,
        int t,
        int leftBars,
        int rightBars,
        int atrPeriod,
        decimal minProminenceAtrRatio,
        out ExtractedSwings swings)
    {
        swings = default;
        if (leftBars < 1 || rightBars < 1 || t < leftBars + rightBars)
        {
            return false;
        }

        int pivotIndex = t - rightBars;
        int windowStart = pivotIndex - leftBars;
        int windowEnd = pivotIndex + rightBars;
        if (!ctx.AllValid(windowStart, windowEnd))
        {
            return false;
        }

        decimal pivotHigh = ctx[pivotIndex].High;
        decimal pivotLow = ctx[pivotIndex].Low;

        bool isHigh = true;
        bool isLow = true;

        for (int k = 1; k <= leftBars; k++)
        {
            CandleData leftBar = ctx[pivotIndex - k];
            if (pivotHigh <= leftBar.High)
            {
                isHigh = false;
            }

            if (pivotLow >= leftBar.Low)
            {
                isLow = false;
            }

            if (!isHigh && !isLow)
            {
                return false;
            }
        }

        for (int k = 1; k <= rightBars; k++)
        {
            CandleData rightBar = ctx[pivotIndex + k];
            if (pivotHigh < rightBar.High)
            {
                isHigh = false;
            }

            if (pivotLow > rightBar.Low)
            {
                isLow = false;
            }

            if (!isHigh && !isLow)
            {
                return false;
            }
        }

        if (minProminenceAtrRatio > 0m)
        {
            if (!PatternMath.TryAtrCtx(ctx, pivotIndex - 1, atrPeriod, out decimal atr, out _) || atr <= 0m)
            {
                return false;
            }

            decimal requiredProminence = minProminenceAtrRatio * atr;

            if (isHigh)
            {
                decimal minSurroundingLow = decimal.MaxValue;
                for (int k = windowStart; k <= windowEnd; k++)
                {
                    if (k == pivotIndex)
                    {
                        continue;
                    }

                    decimal low = ctx[k].Low;
                    if (low < minSurroundingLow)
                    {
                        minSurroundingLow = low;
                    }
                }

                if (pivotHigh - minSurroundingLow < requiredProminence)
                {
                    isHigh = false;
                }
            }

            if (isLow)
            {
                decimal maxSurroundingHigh = decimal.MinValue;
                for (int k = windowStart; k <= windowEnd; k++)
                {
                    if (k == pivotIndex)
                    {
                        continue;
                    }

                    decimal high = ctx[k].High;
                    if (high > maxSurroundingHigh)
                    {
                        maxSurroundingHigh = high;
                    }
                }

                if (maxSurroundingHigh - pivotLow < requiredProminence)
                {
                    isLow = false;
                }
            }
        }

        if (!isHigh && !isLow)
        {
            return false;
        }

        swings = new ExtractedSwings(isHigh, pivotHigh, isLow, pivotLow, pivotIndex);
        return true;
    }
}
