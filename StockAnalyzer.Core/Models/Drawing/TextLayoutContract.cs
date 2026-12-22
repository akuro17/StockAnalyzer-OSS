using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Models.Drawing;

public static class TextLayoutLimits
{
    public const int MaxTextLength = 4_096;
    public const int MaxMissingGlyphSamples = 8;

    public const float MinFontSizePx = 1.0f;
    public const float MaxFontSizePx = 120.0f;
    public const float DefaultFontSizePx = 12.0f;

    public const float MinLineSpacingFactor = 0.5f;
    public const float MaxLineSpacingFactor = 3.0f;
    public const float DefaultLineSpacingFactor = 1.2f;

    public const float MinMaxWidthPx = 16.0f;
    public const float MaxMaxWidthPx = 4_096.0f;

    public const float MinRotationDegrees = -360.0f;
    public const float MaxRotationDegrees = 360.0f;

    public const float MinLetterSpacingPx = -10.0f;
    public const float MaxLetterSpacingPx = 100.0f;

    public const float DefaultBackgroundPaddingPx = 8.0f;
    public const float DefaultCornerRadiusPx = 4.0f;
    public const float SyntheticItalicSkewX = -0.25f;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TextBlockAlignment
{
    Left = 0,
    Center = 1,
    Right = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TextWrapMode
{
    NoWrap = 0,
    WordOrGrapheme = 1
}

/// <summary>
/// Truthful diagnostic summary describing how a requested font family resolved on the OS
/// and how many Unicode scalar values lack glyph coverage in both the resolved typeface and OS fallbacks.
/// </summary>
public sealed record FontResolutionReport(
    string? RequestedFamily,
    string ResolvedFamily,
    bool IsFamilyFallback,
    int MissingGlyphCount,
    IReadOnlyList<int> MissingCodePointsSample);

public sealed record TextStyleContract
{
    public float FontSizePx { get; init; } = TextLayoutLimits.DefaultFontSizePx;
    public string? FontFamily { get; init; }
    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
    public float LetterSpacingPx { get; init; }
    public float LineSpacingFactor { get; init; } = TextLayoutLimits.DefaultLineSpacingFactor;
    public float? MaxWidthPx { get; init; }
    public float RotationDegrees { get; init; }
    public TextBlockAlignment Alignment { get; init; } = TextBlockAlignment.Left;
    public float BackgroundPaddingPx { get; init; } = TextLayoutLimits.DefaultBackgroundPaddingPx;

    public void Validate()
    {
        if (!float.IsFinite(FontSizePx) || FontSizePx < TextLayoutLimits.MinFontSizePx || FontSizePx > TextLayoutLimits.MaxFontSizePx)
        {
            throw new ArgumentOutOfRangeException(
                nameof(FontSizePx),
                FontSizePx,
                $"FontSizePx must be within [{TextLayoutLimits.MinFontSizePx}, {TextLayoutLimits.MaxFontSizePx}].");
        }

        if (!float.IsFinite(LineSpacingFactor) ||
            LineSpacingFactor < TextLayoutLimits.MinLineSpacingFactor ||
            LineSpacingFactor > TextLayoutLimits.MaxLineSpacingFactor)
        {
            throw new ArgumentOutOfRangeException(
                nameof(LineSpacingFactor),
                LineSpacingFactor,
                $"LineSpacingFactor must be within [{TextLayoutLimits.MinLineSpacingFactor}, {TextLayoutLimits.MaxLineSpacingFactor}].");
        }

        if (!float.IsFinite(LetterSpacingPx) ||
            LetterSpacingPx < TextLayoutLimits.MinLetterSpacingPx ||
            LetterSpacingPx > TextLayoutLimits.MaxLetterSpacingPx)
        {
            throw new ArgumentOutOfRangeException(
                nameof(LetterSpacingPx),
                LetterSpacingPx,
                $"LetterSpacingPx must be within [{TextLayoutLimits.MinLetterSpacingPx}, {TextLayoutLimits.MaxLetterSpacingPx}].");
        }

        if (!float.IsFinite(RotationDegrees) ||
            RotationDegrees < TextLayoutLimits.MinRotationDegrees ||
            RotationDegrees > TextLayoutLimits.MaxRotationDegrees)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RotationDegrees),
                RotationDegrees,
                $"RotationDegrees must be within [{TextLayoutLimits.MinRotationDegrees}, {TextLayoutLimits.MaxRotationDegrees}].");
        }

        if (MaxWidthPx.HasValue &&
            (!float.IsFinite(MaxWidthPx.Value) ||
             MaxWidthPx.Value < TextLayoutLimits.MinMaxWidthPx ||
             MaxWidthPx.Value > TextLayoutLimits.MaxMaxWidthPx))
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxWidthPx),
                MaxWidthPx,
                $"MaxWidthPx must be finite and within [{TextLayoutLimits.MinMaxWidthPx}, {TextLayoutLimits.MaxMaxWidthPx}].");
        }

        if (!float.IsFinite(BackgroundPaddingPx) || BackgroundPaddingPx < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(BackgroundPaddingPx), BackgroundPaddingPx, "BackgroundPaddingPx must be non-negative and finite.");
        }

        if (!Enum.IsDefined(Alignment))
        {
            throw new ArgumentOutOfRangeException(nameof(Alignment), Alignment, "Undefined TextBlockAlignment.");
        }
    }
}

public sealed record TextBlockLayoutResult(
    IReadOnlyList<string> Lines,
    float BlockWidthPx,
    float BlockHeightPx,
    float LineHeightPx);
