using System;
using Avalonia;
using SkiaSharp;

namespace StockAnalyzer.Avalonia.Views.Chart.Renderers;

/// <summary>
/// Layout and formatting helper for the Information drawing tool.
/// Provides text truncation with ellipsis and viewport-clamped card positioning.
/// </summary>
public static class InformationRenderer
{
    /// <summary>
    /// Truncates text so that it fits within maxWidth when measured with paint, appending "..." if truncated.
    /// </summary>
    public static string TruncateWithEllipsis(string? text, float maxWidth, SKPaint paint)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0f) return string.Empty;
        if (paint.MeasureText(text) <= maxWidth) return text;

        const string ellipsis = "...";
        float ellipsisWidth = paint.MeasureText(ellipsis);
        float targetWidth = maxWidth - ellipsisWidth;
        if (targetWidth <= 0f) return ellipsis;

        int low = 0;
        int high = text.Length;
        int bestLen = 0;

        while (low <= high)
        {
            int mid = (low + high) / 2;
            float w = paint.MeasureText(text.Substring(0, mid));
            if (w <= targetWidth)
            {
                bestLen = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        string result = text.Substring(0, bestLen) + ellipsis;
        while (bestLen > 0 && paint.MeasureText(result) > maxWidth)
        {
            bestLen--;
            result = text.Substring(0, bestLen) + ellipsis;
        }

        return result;
    }

    /// <summary>
    /// Clamps a card's top-left position safely inside the given viewport bounds without altering anchor coordinates.
    /// </summary>
    public static SKPoint ClampCardPosition(global::Avalonia.Rect chartArea, float desiredX, float desiredY, float cardWidth, float cardHeight, float margin = 0f)
    {
        float minX = (float)chartArea.Left + margin;
        float minY = (float)chartArea.Top + margin;
        float maxX = Math.Max(minX, (float)chartArea.Right - cardWidth - margin);
        float maxY = Math.Max(minY, (float)chartArea.Bottom - cardHeight - margin);

        float boxX = float.IsFinite(desiredX) ? Math.Clamp(desiredX, minX, maxX) : minX;
        float boxY = float.IsFinite(desiredY) ? Math.Clamp(desiredY, minY, maxY) : minY;
        return new SKPoint(boxX, boxY);
    }

    /// <summary>
    /// Legacy helper preserved for tests/callers computing default top-left clamped position.
    /// </summary>
    public static SKPoint CalculateCardPosition(global::Avalonia.Rect chartArea, float cardWidth, float cardHeight)
        => ClampCardPosition(chartArea, (float)chartArea.Left + 10f, (float)chartArea.Top + 10f, cardWidth, cardHeight, 5f);
}
