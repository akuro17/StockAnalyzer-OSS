using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SkiaSharp;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Single source of truth for multiline text normalization, word/CJK/grapheme wrapping,
/// letter/line spacing measurement and rendering, rotated local hit-testing, and
/// truthful <see cref="FontResolutionReport"/> diagnostics shared across Core and Avalonia.
/// </summary>
public static class TextBlockLayoutEngine
{
    public const string DefaultFontToken = "(Default)";
    private static readonly string[] s_emptyLines = { string.Empty };

    public static string SanitizeAndCap(string? text, int maxLength = TextLayoutLimits.MaxTextLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        int limit = Math.Min(normalized.Length, Math.Max(0, maxLength));
        if (limit > 0 && limit < normalized.Length && char.IsHighSurrogate(normalized[limit - 1]))
        {
            limit--;
        }

        bool needsRewrite = limit < normalized.Length;
        if (!needsRewrite)
        {
            for (int i = 0; i < limit; i++)
            {
                char c = normalized[i];
                if (IsDisallowedControl(c))
                {
                    needsRewrite = true;
                    break;
                }
            }
        }

        if (!needsRewrite)
        {
            return normalized;
        }

        var sb = new StringBuilder(limit);
        for (int i = 0; i < limit; i++)
        {
            char c = normalized[i];
            sb.Append(IsDisallowedControl(c) ? ' ' : c);
        }

        return sb.ToString();
    }

    public static string[] SplitLines(string? text)
    {
        string sanitized = SanitizeAndCap(text);
        if (sanitized.Length == 0)
        {
            return s_emptyLines;
        }

        return sanitized.Split('\n');
    }

    public static string[] SplitAndWrapLines(
        string? text,
        SKPaint paint,
        float? maxWidthPx = null,
        float letterSpacingPx = 0f)
    {
        ArgumentNullException.ThrowIfNull(paint);

        if (maxWidthPx.HasValue)
        {
            float mw = maxWidthPx.Value;
            if (!float.IsFinite(mw) || mw < TextLayoutLimits.MinMaxWidthPx || mw > TextLayoutLimits.MaxMaxWidthPx)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(maxWidthPx),
                    maxWidthPx,
                    $"MaxWidthPx must be within [{TextLayoutLimits.MinMaxWidthPx}, {TextLayoutLimits.MaxMaxWidthPx}].");
            }
        }

        string[] rawLines = SplitLines(text);
        if (!maxWidthPx.HasValue)
        {
            return rawLines;
        }

        float limitPx = maxWidthPx.Value;
        var wrapped = new List<string>(rawLines.Length);
        var bounds = new SKRect();

        for (int i = 0; i < rawLines.Length; i++)
        {
            string line = rawLines[i];
            if (line.Length == 0 || MeasureLineWidth(paint, line, letterSpacingPx, ref bounds) <= limitPx)
            {
                wrapped.Add(line);
                continue;
            }

            WrapSingleLine(line, paint, limitPx, letterSpacingPx, wrapped, ref bounds);
        }

        return wrapped.Count == 0 ? s_emptyLines : wrapped.ToArray();
    }

    public static TextBlockLayoutResult MeasureAndWrap(
        string? text,
        SKPaint paint,
        float lineSpacingFactor = TextLayoutLimits.DefaultLineSpacingFactor,
        float? maxWidthPx = null,
        float letterSpacingPx = 0f)
    {
        ArgumentNullException.ThrowIfNull(paint);
        ValidateLineSpacing(lineSpacingFactor);

        string[] lines = SplitAndWrapLines(text, paint, maxWidthPx, letterSpacingPx);
        SKSize size = MeasureLines(paint, lines, lineSpacingFactor, letterSpacingPx);
        float lineHeight = paint.FontSpacing * lineSpacingFactor;
        return new TextBlockLayoutResult(lines, size.Width, size.Height, lineHeight);
    }

    public static SKSize MeasureLines(
        SKPaint paint,
        IReadOnlyList<string>? lines,
        float lineSpacingFactor = 1.0f,
        float letterSpacingPx = 0f)
    {
        ArgumentNullException.ThrowIfNull(paint);
        ValidateLineSpacing(lineSpacingFactor);

        float lineHeight = paint.FontSpacing * lineSpacingFactor;
        if (lines is null || lines.Count == 0)
        {
            return new SKSize(0f, lineHeight);
        }

        float maxWidth = 0f;
        var bounds = new SKRect();
        for (int i = 0; i < lines.Count; i++)
        {
            float w = MeasureLineWidth(paint, lines[i], letterSpacingPx, ref bounds);
            if (w > maxWidth)
            {
                maxWidth = w;
            }
        }

        return new SKSize(maxWidth, lineHeight * lines.Count);
    }

    public static void DrawLines(
        SKCanvas canvas,
        IReadOnlyList<string>? lines,
        float leftX,
        float centerY,
        SKPaint paint,
        TextBlockAlignment alignment = TextBlockAlignment.Left,
        float blockWidth = 0f,
        float lineSpacingFactor = 1.0f,
        float letterSpacingPx = 0f)
    {
        if (canvas is null || paint is null || lines is null || lines.Count == 0)
        {
            return;
        }

        ValidateLineSpacing(lineSpacingFactor);

        float lineHeight = paint.FontSpacing * lineSpacingFactor;
        float totalHeight = lineHeight * lines.Count;
        float firstBaselineY = centerY - (totalHeight / 2f) - paint.FontMetrics.Ascent;

        float maxWidth = blockWidth > 0f
            ? blockWidth
            : MeasureLines(paint, lines, lineSpacingFactor, letterSpacingPx).Width;

        bool hasLetterSpacing = Math.Abs(letterSpacingPx) > 1e-6f;
        var bounds = new SKRect();

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            float lineWidth = MeasureLineWidth(paint, line, letterSpacingPx, ref bounds);
            float leftOffset = hasLetterSpacing ? 0f : bounds.Left;

            float lineX = alignment switch
            {
                TextBlockAlignment.Center => leftX + ((maxWidth - lineWidth) / 2f) - leftOffset,
                TextBlockAlignment.Right => leftX + (maxWidth - lineWidth) - leftOffset,
                _ => leftX - leftOffset
            };

            float lineY = firstBaselineY + (i * lineHeight);
            if (!hasLetterSpacing)
            {
                canvas.DrawText(line, lineX, lineY, paint);
            }
            else
            {
                DrawLineWithLetterSpacing(canvas, line, lineX, lineY, paint, letterSpacingPx);
            }
        }
    }

    public static bool ContainsRotatedBoxPoint(
        double pointX,
        double pointY,
        double centerX,
        double centerY,
        double boxWidth,
        double boxHeight,
        float rotationDegrees)
    {
        double dx = pointX - centerX;
        double dy = pointY - centerY;
        double localX = dx;
        double localY = dy;

        if (Math.Abs(rotationDegrees) > 1e-6f)
        {
            double rad = -rotationDegrees * MathConstants.DegToRad;
            (double sinTheta, double cosTheta) = Math.SinCos(rad);
            localX = (dx * cosTheta) - (dy * sinTheta);
            localY = (dx * sinTheta) + (dy * cosTheta);
        }

        double halfW = boxWidth * 0.5;
        double halfH = boxHeight * 0.5;
        return localX >= -halfW && localX <= halfW && localY >= -halfH && localY <= halfH;
    }

    public static FontResolutionReport EvaluateFontResolution(
        string? requestedFamily,
        SKTypeface resolvedTypeface,
        bool exactFamilyMatched,
        string? sampleText = null)
    {
        ArgumentNullException.ThrowIfNull(resolvedTypeface);

        string? trimmedRequest = NormalizeRequestedFamily(requestedFamily);
        string resolvedFamily = string.IsNullOrWhiteSpace(resolvedTypeface.FamilyName)
            ? SKTypeface.Default.FamilyName
            : resolvedTypeface.FamilyName;
        if (string.IsNullOrEmpty(resolvedFamily))
        {
            resolvedFamily = DefaultFontToken;
        }

        bool isFamilyFallback = trimmedRequest is not null && !exactFamilyMatched;

        int missingCount = 0;
        List<int>? missingSamples = null;

        if (!string.IsNullOrEmpty(sampleText))
        {
            SKFontManager fontManager = SKFontManager.Default;
            foreach (Rune rune in sampleText.EnumerateRunes())
            {
                int cp = rune.Value;
                if (cp == '\n' || cp == '\r' || cp == '\t' || cp == ' ')
                {
                    continue;
                }

                if (resolvedTypeface.GetGlyph(cp) != 0)
                {
                    continue;
                }

                bool hasOsFallback = false;
                using SKTypeface? matched = fontManager.MatchCharacter(cp);
                if (matched is not null && matched.GetGlyph(cp) != 0)
                {
                    hasOsFallback = true;
                }

                if (!hasOsFallback)
                {
                    missingCount++;
                    missingSamples ??= new List<int>(TextLayoutLimits.MaxMissingGlyphSamples);
                    if (missingSamples.Count < TextLayoutLimits.MaxMissingGlyphSamples && !missingSamples.Contains(cp))
                    {
                        missingSamples.Add(cp);
                    }
                }
            }
        }

        return new FontResolutionReport(
            trimmedRequest,
            resolvedFamily,
            isFamilyFallback,
            missingCount,
            (IReadOnlyList<int>?)missingSamples ?? Array.Empty<int>());
    }

    public static string? NormalizeRequestedFamily(string? familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName))
        {
            return null;
        }

        string trimmed = familyName.Trim();
        return string.Equals(trimmed, DefaultFontToken, StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }

    internal static float MeasureLineWidth(SKPaint paint, string line, float letterSpacingPx, ref SKRect bounds)
    {
        if (string.IsNullOrEmpty(line))
        {
            bounds = SKRect.Empty;
            return 0f;
        }

        if (Math.Abs(letterSpacingPx) <= 1e-6f)
        {
            return paint.MeasureText(line, ref bounds);
        }

        float total = 0f;
        int clusterCount = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(line);
        while (enumerator.MoveNext())
        {
            string element = enumerator.GetTextElement();
            total += paint.MeasureText(element);
            clusterCount++;
        }

        if (clusterCount > 1)
        {
            total += (clusterCount - 1) * letterSpacingPx;
        }

        paint.MeasureText(line, ref bounds);
        return Math.Max(0f, total);
    }

    private static void DrawLineWithLetterSpacing(
        SKCanvas canvas,
        string line,
        float startX,
        float baselineY,
        SKPaint paint,
        float letterSpacingPx)
    {
        float cursorX = startX;
        var enumerator = StringInfo.GetTextElementEnumerator(line);
        while (enumerator.MoveNext())
        {
            string element = enumerator.GetTextElement();
            canvas.DrawText(element, cursorX, baselineY, paint);
            cursorX += paint.MeasureText(element) + letterSpacingPx;
        }
    }

    private static void WrapSingleLine(
        string line,
        SKPaint paint,
        float maxWidthPx,
        float letterSpacingPx,
        List<string> output,
        ref SKRect bounds)
    {
        var graphemes = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(line);
        while (enumerator.MoveNext())
        {
            graphemes.Add(enumerator.GetTextElement());
        }

        var current = new StringBuilder();
        var pending = new StringBuilder();

        for (int i = 0; i < graphemes.Count; i++)
        {
            string g = graphemes[i];
            pending.Append(g);

            bool isBreakOpportunity = IsBreakBoundary(g) || i == graphemes.Count - 1;
            if (!isBreakOpportunity)
            {
                continue;
            }

            string token = pending.ToString();
            pending.Clear();

            string combined = current.Length == 0 ? token : current.ToString() + token;
            if (MeasureLineWidth(paint, combined, letterSpacingPx, ref bounds) <= maxWidthPx)
            {
                current.Append(token);
                continue;
            }

            if (current.Length > 0)
            {
                output.Add(current.ToString().TrimEnd(' '));
                current.Clear();
                string trimmedToken = token.TrimStart(' ');
                if (trimmedToken.Length == 0)
                {
                    continue;
                }

                if (MeasureLineWidth(paint, trimmedToken, letterSpacingPx, ref bounds) <= maxWidthPx)
                {
                    current.Append(trimmedToken);
                    continue;
                }

                token = trimmedToken;
            }

            // Single unbroken token exceeds maxWidthPx: split by grapheme cluster safely.
            AppendTokenByGraphemes(token, paint, maxWidthPx, letterSpacingPx, current, output, ref bounds);
        }

        if (current.Length > 0)
        {
            output.Add(current.ToString().TrimEnd(' '));
        }
    }

    private static void AppendTokenByGraphemes(
        string token,
        SKPaint paint,
        float maxWidthPx,
        float letterSpacingPx,
        StringBuilder current,
        List<string> output,
        ref SKRect bounds)
    {
        var enumToken = StringInfo.GetTextElementEnumerator(token);
        while (enumToken.MoveNext())
        {
            string g = enumToken.GetTextElement();
            string candidate = current.ToString() + g;
            if (current.Length > 0 && MeasureLineWidth(paint, candidate, letterSpacingPx, ref bounds) > maxWidthPx)
            {
                output.Add(current.ToString());
                current.Clear();
            }

            current.Append(g);
        }
    }

    private static bool IsBreakBoundary(string grapheme)
    {
        if (grapheme.Length == 1)
        {
            char c = grapheme[0];
            if (c == ' ' || c == '\t')
            {
                return true;
            }
        }

        Rune first = grapheme.EnumerateRunes().Current;
        int v = first.Value;
        return (v >= 0x3000 && v <= 0x303F)
            || (v >= 0x3040 && v <= 0x309F)
            || (v >= 0x30A0 && v <= 0x30FF)
            || (v >= 0x3400 && v <= 0x4DBF)
            || (v >= 0x4E00 && v <= 0x9FFF)
            || (v >= 0xFF00 && v <= 0xFFEF);
    }

    private static bool IsDisallowedControl(char c)
        => (char.IsControl(c) && c != '\n' && c != '\t') || c == '\u2028' || c == '\u2029';

    private static void ValidateLineSpacing(float lineSpacingFactor)
    {
        if (!float.IsFinite(lineSpacingFactor) ||
            lineSpacingFactor < TextLayoutLimits.MinLineSpacingFactor ||
            lineSpacingFactor > TextLayoutLimits.MaxLineSpacingFactor)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lineSpacingFactor),
                lineSpacingFactor,
                $"LineSpacingFactor must be within [{TextLayoutLimits.MinLineSpacingFactor}, {TextLayoutLimits.MaxLineSpacingFactor}].");
        }
    }
}
