using System;
using StockAnalyzer.Core.Models.Export;

namespace StockAnalyzer.Avalonia.Services.Export;

internal readonly record struct ExportSurfaceGeometry(
    double LogicalWidth,
    double LogicalHeight,
    int PixelWidth,
    int PixelHeight,
    float RenderScale,
    float HeaderHeight,
    bool NeedsLayoutReflow);

/// <summary>
/// Single Source of Truth for export and preview surface pixel dimensions, logical canvas bounds, and scaling factors.
/// </summary>
internal static class ChartImageExportGeometry
{
    internal const float HeaderBannerHeight = ChartImageExportLimits.HeaderBannerHeight;
    internal const int MaxDimensionLimit = ChartImageExportLimits.MaxDimensionLimit;
    private const double FallbackBaseWidth = ChartImageExportLimits.FallbackBaseWidth;
    private const double FallbackBaseHeight = ChartImageExportLimits.FallbackBaseHeight;
    private const float MinScale = 0.1f;
    private const float MaxScale = 10.0f;
    private const double ReflowEpsilon = 0.5;

    public static (double BaseWidth, double BaseHeight, float HeaderHeight, double TotalBaseHeight) ResolveEffectiveBaseDimensions(
        double baseWidth,
        double baseHeight,
        bool includeVisualHeader)
    {
        double effBaseW = (double.IsFinite(baseWidth) && baseWidth > 0) ? baseWidth : FallbackBaseWidth;
        double effBaseH = (double.IsFinite(baseHeight) && baseHeight > 0) ? baseHeight : FallbackBaseHeight;
        float headerH = includeVisualHeader ? HeaderBannerHeight : 0f;
        return (effBaseW, effBaseH, headerH, effBaseH + headerH);
    }

    public static (int Width, int Height, float Scale) FitWithinBounds(
        double baseWidth,
        double totalBaseHeight,
        int targetWidth,
        int targetHeight)
    {
        double scale = Math.Min(targetWidth / baseWidth, targetHeight / totalBaseHeight);
        int w = Math.Max(ChartImageExportLimits.MinServiceDimension, (int)Math.Round(baseWidth * scale));
        int h = Math.Max(ChartImageExportLimits.MinServiceDimension, (int)Math.Round(totalBaseHeight * scale));
        return (w, h, (float)scale);
    }

    public static ExportSurfaceGeometry Compute(
        double baseWidth,
        double baseHeight,
        ChartImageExportOptions options,
        int? previewMaxWidth = null)
    {
        var (effBaseW, effBaseH, headerH, _) = ResolveEffectiveBaseDimensions(baseWidth, baseHeight, options.IncludeVisualHeader);

        double logicalW;
        double logicalH;
        float targetScale;
        int fullPixelW;
        int fullPixelH;
        bool needsLayoutReflow;

        if (options.CustomWidth.HasValue || options.CustomHeight.HasValue)
        {
            logicalW = Math.Clamp(options.CustomWidth ?? (int)Math.Round(effBaseW), 1, MaxDimensionLimit);
            logicalH = Math.Clamp(options.CustomHeight ?? (int)Math.Round(effBaseH + headerH), 1, MaxDimensionLimit);
            targetScale = 1.0f;
            fullPixelW = (int)Math.Round(logicalW);
            fullPixelH = (int)Math.Round(logicalH);
            needsLayoutReflow = Math.Abs(logicalW - effBaseW) > ReflowEpsilon
                || Math.Abs((logicalH - headerH) - effBaseH) > ReflowEpsilon;
        }
        else
        {
            logicalW = effBaseW;
            logicalH = effBaseH + headerH;
            targetScale = Math.Clamp(options.Scale, MinScale, MaxScale);
            fullPixelW = Math.Max(1, (int)Math.Round(logicalW * targetScale));
            fullPixelH = Math.Max(1, (int)Math.Round(logicalH * targetScale));

            if (fullPixelW > MaxDimensionLimit || fullPixelH > MaxDimensionLimit)
            {
                double downscale = Math.Min((double)MaxDimensionLimit / fullPixelW, (double)MaxDimensionLimit / fullPixelH);
                fullPixelW = Math.Max(1, (int)Math.Round(fullPixelW * downscale));
                fullPixelH = Math.Max(1, (int)Math.Round(fullPixelH * downscale));
                targetScale = (float)(targetScale * downscale);
            }

            needsLayoutReflow = false;
        }

        int pixelW;
        int pixelH;
        float renderScale;

        if (previewMaxWidth.HasValue)
        {
            int pMax = Math.Max(1, previewMaxWidth.Value);
            double previewRatio = Math.Min(1.0, (double)pMax / fullPixelW);
            pixelW = Math.Max(1, (int)Math.Round(fullPixelW * previewRatio));
            pixelH = Math.Max(1, (int)Math.Round(fullPixelH * previewRatio));
            renderScale = (float)(targetScale * previewRatio);
        }
        else
        {
            pixelW = fullPixelW;
            pixelH = fullPixelH;
            renderScale = targetScale;
        }

        return new ExportSurfaceGeometry(
            logicalW,
            logicalH,
            pixelW,
            pixelH,
            renderScale,
            headerH,
            needsLayoutReflow);
    }
}
