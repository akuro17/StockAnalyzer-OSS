using System;
using StockAnalyzer.Core.Models.Export;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Result of computing export image pixel dimensions from an anchor side and a <c>100:R</c> ratio.
/// </summary>
public readonly record struct AspectRatioSizeResult(
    int WidthPx,
    int HeightPx,
    bool WasClamped,
    decimal EffectiveRatioPer100,
    decimal RawWidthPx = 0m,
    decimal RawHeightPx = 0m);

/// <summary>
/// Single Source of Truth for canonical <c>Width : Height = 100 : R</c> aspect-ratio sizing.
/// </summary>
public static class ChartExportAspectRatioCalculator
{
    /// <summary>
    /// Computes exact integer pixel dimensions from <paramref name="anchorPx"/> on <paramref name="baseAxis"/>
    /// using <c>Width : Height = 100 : R</c> and clamps the derived side to [<paramref name="minDerivedPx"/>, <paramref name="maxDerivedPx"/>].
    /// </summary>
    public static AspectRatioSizeResult ComputeFromAnchor(
        int anchorPx,
        ChartExportRatioBaseAxis baseAxis,
        decimal ratioPer100,
        int minDerivedPx,
        int maxDerivedPx)
    {
        if (!Enum.IsDefined(baseAxis))
        {
            throw new ArgumentOutOfRangeException(nameof(baseAxis), baseAxis, "Base axis must be Width or Height.");
        }

        if (anchorPx < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(anchorPx), anchorPx, "Anchor dimension must be >= 1 px.");
        }

        if (minDerivedPx < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(minDerivedPx), minDerivedPx, "Minimum derived dimension must be >= 1 px.");
        }

        if (maxDerivedPx < minDerivedPx)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDerivedPx), maxDerivedPx, "Maximum derived dimension must be >= minimum derived dimension.");
        }

        if (ratioPer100 < ChartImageExportLimits.MinAspectRatioPercent ||
            ratioPer100 > ChartImageExportLimits.MaxAspectRatioPercent)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ratioPer100),
                ratioPer100,
                $"Aspect ratio R must be within [{ChartImageExportLimits.MinAspectRatioPercent}, {ChartImageExportLimits.MaxAspectRatioPercent}].");
        }

        int widthPx;
        int heightPx;
        decimal rawWidthPx;
        decimal rawHeightPx;
        bool wasClamped;

        if (baseAxis == ChartExportRatioBaseAxis.Width)
        {
            decimal rawHeight = (decimal)anchorPx * ratioPer100 / ChartImageExportLimits.AspectRatioBasePercent;
            decimal roundedHeight = Math.Round(rawHeight, 0, MidpointRounding.AwayFromZero);
            decimal clampedHeight = Math.Clamp(roundedHeight, (decimal)minDerivedPx, (decimal)maxDerivedPx);
            widthPx = anchorPx;
            heightPx = (int)clampedHeight;
            rawWidthPx = anchorPx;
            rawHeightPx = roundedHeight;
            wasClamped = roundedHeight != clampedHeight;
        }
        else
        {
            decimal rawWidth = (decimal)anchorPx * ChartImageExportLimits.AspectRatioBasePercent / ratioPer100;
            decimal roundedWidth = Math.Round(rawWidth, 0, MidpointRounding.AwayFromZero);
            decimal clampedWidth = Math.Clamp(roundedWidth, (decimal)minDerivedPx, (decimal)maxDerivedPx);
            widthPx = (int)clampedWidth;
            heightPx = anchorPx;
            rawWidthPx = roundedWidth;
            rawHeightPx = anchorPx;
            wasClamped = roundedWidth != clampedWidth;
        }

        decimal effectiveRatioPer100 = Math.Round(
            (decimal)heightPx * ChartImageExportLimits.AspectRatioBasePercent / (decimal)widthPx,
            ChartImageExportLimits.AspectRatioDecimalPlaces,
            MidpointRounding.AwayFromZero);

        return new AspectRatioSizeResult(widthPx, heightPx, wasClamped, effectiveRatioPer100, rawWidthPx, rawHeightPx);
    }

    /// <summary>
    /// Rounds and clamps a user or persisted <c>R</c> percentage to the canonical range and scale.
    /// </summary>
    public static decimal SanitizeRatioPercent(decimal ratioPer100)
    {
        decimal clamped = Math.Clamp(
            ratioPer100,
            ChartImageExportLimits.MinAspectRatioPercent,
            ChartImageExportLimits.MaxAspectRatioPercent);
        return Math.Round(clamped, ChartImageExportLimits.AspectRatioDecimalPlaces, MidpointRounding.AwayFromZero);
    }
}
