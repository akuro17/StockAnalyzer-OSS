using System;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Rendering;

/// <summary>Discriminated kind of chart rendering background specification.</summary>
public enum ChartBackgroundSpecKind
{
    Default = 0,
    NamedWhite = 1,
    NamedLightGray = 2,
    Transparent = 3,
    CustomOpaqueHex = 4,
}

/// <summary>
/// Immutable specification for chart background rendering across Core, MCP Single/Batch, and CLI paths.
/// Supports omitted default, named legacy presets (<c>White</c>, <c>LightGray</c>, <c>Transparent</c>),
/// and strict 6-digit opaque hex <c>#RRGGBB</c> normalized to uppercase.
/// </summary>
public readonly record struct ChartBackgroundSpec(
    ChartBackgroundSpecKind Kind,
    IndicatorColor CustomColor,
    string? UppercaseHex)
{
    public static ChartBackgroundSpec Default => new(ChartBackgroundSpecKind.Default, default, null);
    public static ChartBackgroundSpec White => new(ChartBackgroundSpecKind.NamedWhite, default, null);
    public static ChartBackgroundSpec LightGray => new(ChartBackgroundSpecKind.NamedLightGray, default, null);
    public static ChartBackgroundSpec Transparent => new(ChartBackgroundSpecKind.Transparent, default, null);

    public bool IsTransparent => Kind == ChartBackgroundSpecKind.Transparent;
    public bool IsNamedOpaque => Kind is ChartBackgroundSpecKind.NamedWhite or ChartBackgroundSpecKind.NamedLightGray;
    public bool IsCustomOpaqueHex => Kind == ChartBackgroundSpecKind.CustomOpaqueHex;

    /// <summary>
    /// Creates an opaque <see cref="ChartBackgroundSpecKind.CustomOpaqueHex"/> specification normalized to <c>#RRGGBB</c>.
    /// </summary>
    public static ChartBackgroundSpec FromRgb(byte r, byte g, byte b)
        => new(
            ChartBackgroundSpecKind.CustomOpaqueHex,
            IndicatorColor.FromArgb(255, r, g, b),
            $"#{r:X2}{g:X2}{b:X2}");

    /// <summary>Converts to the legacy 3-value <see cref="AiChartBackground"/> enum.</summary>
    public AiChartBackground ToAiChartBackground() => Kind switch
    {
        ChartBackgroundSpecKind.NamedLightGray => AiChartBackground.LightGray,
        ChartBackgroundSpecKind.Transparent => AiChartBackground.Transparent,
        _ => AiChartBackground.White,
    };

    /// <summary>
    /// Returns the sparse <c>BackgroundMode</c> token for <see cref="ChartStyleHashSnapshot"/>:
    /// <see langword="null"/> for omitted/White/LightGray (bit-identical legacy hashes),
    /// <c>"Transparent"</c> for transparent, or normalized <c>"#RRGGBB"</c> for custom hex (including <c>"#FFFFFF"</c>).
    /// </summary>
    public string? StyleHashBackgroundMode => Kind switch
    {
        ChartBackgroundSpecKind.Transparent => "Transparent",
        ChartBackgroundSpecKind.CustomOpaqueHex => UppercaseHex,
        _ => null,
    };

    /// <summary>
    /// Parses a chart background string according to strict grammar:
    /// <see langword="null"/> -> <see cref="Default"/>, exact ordinal named tokens (<c>White</c>, <c>LightGray</c>, <c>Transparent</c>),
    /// or strict 7-character opaque hex matching <c>^#[0-9A-Fa-f]{6}$</c> with zero leading/trailing whitespace.
    /// Rejects shorthand <c>#RGB</c>, alpha hex <c>#AARRGGBB</c>/<c>#FFRRGGBB</c>, CSS names, and any whitespace.
    /// </summary>
    public static bool TryParse(string? raw, out ChartBackgroundSpec spec)
    {
        if (raw is null)
        {
            spec = Default;
            return true;
        }

        if (string.Equals(raw, "White", StringComparison.Ordinal))
        {
            spec = White;
            return true;
        }

        if (string.Equals(raw, "LightGray", StringComparison.Ordinal))
        {
            spec = LightGray;
            return true;
        }

        if (string.Equals(raw, "Transparent", StringComparison.Ordinal))
        {
            spec = Transparent;
            return true;
        }

        if (raw.Length == 7 && raw[0] == '#' &&
            TryParseHexByte(raw[1], raw[2], out byte r) &&
            TryParseHexByte(raw[3], raw[4], out byte g) &&
            TryParseHexByte(raw[5], raw[6], out byte b))
        {
            spec = FromRgb(r, g, b);
            return true;
        }

        spec = default;
        return false;
    }

    /// <summary>
    /// Resolves effective <see cref="ChartBackgroundSpec"/> applying precedence:
    /// explicit non-default argument &gt; UserSettings <c>UseTransparentBackground</c> &gt; <see cref="Default"/>.
    /// </summary>
    public static ChartBackgroundSpec ResolveEffective(
        bool isUserSettings,
        ChartBackgroundSpec? explicitBackgroundSpec,
        GlobalChartSettings? chartSettings)
    {
        if (explicitBackgroundSpec.HasValue && explicitBackgroundSpec.Value.Kind != ChartBackgroundSpecKind.Default)
        {
            return explicitBackgroundSpec.Value;
        }

        if (isUserSettings && chartSettings?.ExportExtension?.UseTransparentBackground == true)
        {
            return Transparent;
        }

        return Default;
    }

    private static bool TryParseHexByte(char high, char low, out byte value)
    {
        if (!TryParseHexNibble(high, out int h) || !TryParseHexNibble(low, out int l))
        {
            value = 0;
            return false;
        }

        value = (byte)((h << 4) | l);
        return true;
    }

    private static bool TryParseHexNibble(char c, out int nibble)
    {
        if (c is >= '0' and <= '9')
        {
            nibble = c - '0';
            return true;
        }

        if (c is >= 'A' and <= 'F')
        {
            nibble = c - 'A' + 10;
            return true;
        }

        if (c is >= 'a' and <= 'f')
        {
            nibble = c - 'a' + 10;
            return true;
        }

        nibble = 0;
        return false;
    }
}
