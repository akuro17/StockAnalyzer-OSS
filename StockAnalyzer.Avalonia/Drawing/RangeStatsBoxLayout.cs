using System;
using SkiaSharp;
using StockAnalyzer.Core.Drawing.Values;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Zero-allocation placement calculator for range summary/diagnostic cards relative to
/// the two vertical range lines (<c>rangeLeft</c>, <c>rangeRight</c>) and chart <c>clip</c>.
/// </summary>
internal static class RangeStatsBoxLayout
{
    public static bool TryComputeBoxRect(
        RangeStatsBoxPlacement placement,
        bool centerInside,
        SKRect clip,
        float rangeLeft,
        float rangeRight,
        float boxWidth,
        float boxHeight,
        float margin,
        out SKRect boxRect)
    {
        // Off-screen guard: never render or hit-test a card whose range is completely outside the viewport.
        if (boxWidth <= 0f || boxHeight <= 0f || rangeRight < clip.Left || rangeLeft > clip.Right)
        {
            boxRect = default;
            return false;
        }

        float minY = clip.Top + margin;
        float maxY = MathF.Max(minY, clip.Bottom - margin - boxHeight);

        float rawY = placement switch
        {
            RangeStatsBoxPlacement.OutsideLeftBottom or RangeStatsBoxPlacement.OutsideRightBottom
                => maxY,
            _ => minY
        };
        float clampedY = Math.Clamp(rawY, minY, maxY);

        if (placement == RangeStatsBoxPlacement.InsideTop)
        {
            float insideRawX = centerInside
                ? ((rangeLeft + rangeRight) * 0.5f) - (boxWidth * 0.5f)
                : rangeLeft + margin;

            // Only fit horizontally when the card itself spans the entire inner viewport width (e.g. narrow 160px unit canvas);
            // never push back horizontally into the main chart when scrolled outside the viewport edge.
            float insideX = (!centerInside && boxWidth >= clip.Width - 2f * margin)
                ? Math.Clamp(insideRawX, clip.Left + margin, MathF.Max(clip.Left + margin, clip.Right - margin - boxWidth))
                : insideRawX;

            if (insideX + boxWidth <= clip.Left || insideX >= clip.Right)
            {
                boxRect = default;
                return false;
            }

            boxRect = SKRect.Create(insideX, clampedY, boxWidth, boxHeight);
            return true;
        }

        // Outside placements stay anchored outside their vertical guide lines and never relocate into the main chart when overflowing.
        float outsideX = placement switch
        {
            RangeStatsBoxPlacement.OutsideLeftTop or RangeStatsBoxPlacement.OutsideLeftBottom
                => rangeLeft - margin - boxWidth,
            _ => rangeRight + margin
        };

        if (outsideX + boxWidth <= clip.Left || outsideX >= clip.Right)
        {
            boxRect = default;
            return false;
        }

        boxRect = SKRect.Create(outsideX, clampedY, boxWidth, boxHeight);
        return true;
    }
}
