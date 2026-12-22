using System;
using System.Collections.Generic;
using SkiaSharp;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Multiline text layout, measurement, wrapping, and deterministic alignment renderer.
/// Delegates layout and spacing math to Core <see cref="TextBlockLayoutEngine"/> SSoT while preserving
/// existing signatures cleanly.
/// </summary>
public static class MultilineTextRenderer
{
    public static string[] SplitLines(string? text) => TextBlockLayoutEngine.SplitLines(text);

    public static string[] SplitAndWrapLines(
        string? text,
        SKPaint paint,
        float? maxWidthPx = null,
        float letterSpacingPx = 0f) =>
        TextBlockLayoutEngine.SplitAndWrapLines(text, paint, maxWidthPx, letterSpacingPx);

    public static SKSize MeasureBlock(SKPaint paint, string[]? lines) =>
        TextBlockLayoutEngine.MeasureLines(paint, lines, lineSpacingFactor: 1.0f, letterSpacingPx: 0f);

    public static SKSize MeasureBlock(
        SKPaint paint,
        IReadOnlyList<string>? lines,
        float lineSpacingFactor,
        float letterSpacingPx = 0f) =>
        TextBlockLayoutEngine.MeasureLines(paint, lines, lineSpacingFactor, letterSpacingPx);

    public static void DrawBlock(
        SKCanvas canvas,
        string[]? lines,
        float leftX,
        float centerY,
        SKPaint paint,
        TextHorizontalAlignment alignment = TextHorizontalAlignment.Left,
        float blockWidth = 0f) =>
        TextBlockLayoutEngine.DrawLines(
            canvas,
            lines,
            leftX,
            centerY,
            paint,
            (TextBlockAlignment)alignment,
            blockWidth,
            lineSpacingFactor: 1.0f,
            letterSpacingPx: 0f);

    public static void DrawBlock(
        SKCanvas canvas,
        IReadOnlyList<string>? lines,
        float leftX,
        float centerY,
        SKPaint paint,
        TextHorizontalAlignment alignment,
        float blockWidth,
        float lineSpacingFactor,
        float letterSpacingPx = 0f) =>
        TextBlockLayoutEngine.DrawLines(
            canvas,
            lines,
            leftX,
            centerY,
            paint,
            (TextBlockAlignment)alignment,
            blockWidth,
            lineSpacingFactor,
            letterSpacingPx);
}
