using System;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// Resolves pixel dimensions for chart rendering and batch export using either explicit bounds or canonical <c>100:R</c> aspect-ratio calculation.
/// Supports two-stage compact sizing validation while preserving standard 320x240 minimums for non-compact charts and AiRecognitionV1.
/// </summary>
internal static class ChartImageSizeResolver
{
    public const int SparklineDefaultWidthPx = 160;
    public const int SparklineDefaultHeightPx = 40;

    public static (int WidthPx, int HeightPx) Resolve(
        long? widthArg,
        long? heightArg,
        decimal? aspectRatioPer100,
        int defaultWidth,
        int minWidth,
        int maxWidth,
        int defaultHeight,
        int minHeight,
        int maxHeight,
        string widthParamName = "width",
        string heightParamName = "height",
        string ratioParamName = "aspectRatioPer100")
    {
        if (aspectRatioPer100 is null)
        {
            int explicitWidth = ValidateBound(widthArg, widthParamName, defaultWidth, minWidth, maxWidth);
            int explicitHeight = ValidateBound(heightArg, heightParamName, defaultHeight, minHeight, maxHeight);
            return (explicitWidth, explicitHeight);
        }

        decimal ratio = aspectRatioPer100.Value;
        if (ratio < ChartImageExportLimits.MinAspectRatioPercent ||
            ratio > ChartImageExportLimits.MaxAspectRatioPercent)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{ratioParamName}' ({ratio}) must be between {ChartImageExportLimits.MinAspectRatioPercent} and {ChartImageExportLimits.MaxAspectRatioPercent} (representing Width 100 : Height R).",
                ratioParamName,
                $"Use a value between {ChartImageExportLimits.MinAspectRatioPercent} and {ChartImageExportLimits.MaxAspectRatioPercent} (for example 50 for 2:1, or 56.25 for 16:9).");
        }

        if (widthArg is not null && heightArg is not null)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{widthParamName}' and '{heightParamName}' cannot both be specified when '{ratioParamName}' is used.",
                ratioParamName,
                $"Provide exactly one of '{widthParamName}' or '{heightParamName}'.");
        }

        if (widthArg is null && heightArg is null)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{ratioParamName}' requires specifying either '{widthParamName}' or '{heightParamName}' as the anchor dimension.",
                ratioParamName,
                $"Provide '{widthParamName}' or '{heightParamName}', not neither.");
        }

        if (widthArg is not null)
        {
            int anchorWidth = ValidateBound(widthArg, widthParamName, defaultWidth, minWidth, maxWidth);
            AspectRatioSizeResult result = ChartExportAspectRatioCalculator.ComputeFromAnchor(
                anchorWidth,
                ChartExportRatioBaseAxis.Width,
                ratio,
                minHeight,
                maxHeight);

            if (result.WasClamped)
            {
                if (result.RawHeightPx < minHeight)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Derived {heightParamName} ({result.RawHeightPx}) from {widthParamName} {anchorWidth} and '{ratioParamName}' {ratio} is below the minimum {minHeight} pixels.",
                        ratioParamName,
                        $"Increase '{widthParamName}' or '{ratioParamName}'.");
                }

                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Derived {heightParamName} ({result.RawHeightPx}) from {widthParamName} {anchorWidth} and '{ratioParamName}' {ratio} exceeds the limit {maxHeight} pixels.",
                    ratioParamName,
                    $"Reduce '{widthParamName}' or '{ratioParamName}'.");
            }

            return (result.WidthPx, result.HeightPx);
        }

        int anchorHeight = ValidateBound(heightArg, heightParamName, defaultHeight, minHeight, maxHeight);
        AspectRatioSizeResult widthResult = ChartExportAspectRatioCalculator.ComputeFromAnchor(
            anchorHeight,
            ChartExportRatioBaseAxis.Height,
            ratio,
            minWidth,
            maxWidth);

        if (widthResult.WasClamped)
        {
            if (widthResult.RawWidthPx < minWidth)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Derived {widthParamName} ({widthResult.RawWidthPx}) from {heightParamName} {anchorHeight} and '{ratioParamName}' {ratio} is below the minimum {minWidth} pixels.",
                    ratioParamName,
                    $"Increase '{heightParamName}' or reduce '{ratioParamName}'.");
            }

            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"Derived {widthParamName} ({widthResult.RawWidthPx}) from {heightParamName} {anchorHeight} and '{ratioParamName}' {ratio} exceeds the limit {maxWidth} pixels.",
                ratioParamName,
                $"Reduce '{heightParamName}' or increase '{ratioParamName}'.");
        }

        return (widthResult.WidthPx, widthResult.HeightPx);
    }

    /// <summary>
    /// Two-stage size resolution supporting compact charts and the Sparkline preset:
    /// Stage 1 resolves dimensions within <c>[MinCompactImageWidthPx..MaxChartImageWidth]</c> x <c>[MinCompactImageHeightPx..MaxChartImageHeight]</c>;
    /// Stage 2 classifies compact mode (<c>preset == Sparkline</c> or <c>preset == null &amp;&amp; w * h &lt;= CompactChartMaxPixels</c>)
    /// and enforces standard 320x240 minimums when non-compact or under <c>AiRecognitionV1</c>.
    /// </summary>
    public static (int WidthPx, int HeightPx, bool IsCompact) ResolveWithCompactMode(
        long? widthArg,
        long? heightArg,
        decimal? aspectRatioPer100,
        McpLimits limits,
        AiChartPreset? preset,
        bool isUserSettings,
        string widthParamName = "width",
        string heightParamName = "height",
        string ratioParamName = "aspectRatioPer100")
    {
        if (!isUserSettings)
        {
            (int stdWidth, int stdHeight) = Resolve(
                widthArg,
                heightArg,
                aspectRatioPer100,
                limits.DefaultChartImageWidth,
                AiChartImageStyle.MinImageWidthPx,
                limits.MaxChartImageWidth,
                limits.DefaultChartImageHeight,
                AiChartImageStyle.MinImageHeightPx,
                limits.MaxChartImageHeight,
                widthParamName,
                heightParamName,
                ratioParamName);
            return (stdWidth, stdHeight, false);
        }

        int defaultWidth = preset == AiChartPreset.Sparkline ? SparklineDefaultWidthPx : limits.DefaultChartImageWidth;
        int defaultHeight = preset == AiChartPreset.Sparkline ? SparklineDefaultHeightPx : limits.DefaultChartImageHeight;

        (int width, int height) = Resolve(
            widthArg,
            heightArg,
            aspectRatioPer100,
            defaultWidth,
            limits.MinCompactImageWidthPx,
            limits.MaxChartImageWidth,
            defaultHeight,
            limits.MinCompactImageHeightPx,
            limits.MaxChartImageHeight,
            widthParamName,
            heightParamName,
            ratioParamName);

        bool isCompact = preset == AiChartPreset.Sparkline
            || (preset is null && (long)width * height <= limits.CompactChartMaxPixels);

        if (!isCompact)
        {
            if (width < AiChartImageStyle.MinImageWidthPx)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{widthParamName}' ({width}) must be at least {AiChartImageStyle.MinImageWidthPx} pixels for non-compact charts.",
                    widthParamName,
                    $"Use {AiChartImageStyle.MinImageWidthPx} or more, or reduce dimensions so width x height <= {limits.CompactChartMaxPixels}.");
            }

            if (height < AiChartImageStyle.MinImageHeightPx)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{heightParamName}' ({height}) must be at least {AiChartImageStyle.MinImageHeightPx} pixels for non-compact charts.",
                    heightParamName,
                    $"Use {AiChartImageStyle.MinImageHeightPx} or more, or reduce dimensions so width x height <= {limits.CompactChartMaxPixels}.");
            }
        }

        return (width, height, isCompact);
    }

    private static int ValidateBound(long? value, string name, int defaultValue, int minimum, int maximum)
    {
        if (value is null)
        {
            return defaultValue;
        }

        if (value < minimum)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{name}' must be at least {minimum} pixels.", name, $"Use {minimum} or more.");
        }

        if (value > maximum)
        {
            throw new ToolException(ToolErrorCodes.LimitExceeded, $"'{name}' is larger than the limit {maximum}.", name, $"Use {maximum} or less.");
        }

        return (int)value;
    }
}
