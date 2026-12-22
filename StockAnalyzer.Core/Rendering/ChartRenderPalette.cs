using System;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Platform-agnostic color palette for headless chart rendering.
/// Holds only <see cref="IndicatorColor"/> values and theme polarity so callers outside the Skia rendering layer never depend on SkiaSharp types.
/// </summary>
public readonly record struct ChartRenderPalette(
    bool IsDark,
    IndicatorColor Background,
    IndicatorColor Up,
    IndicatorColor Down,
    IndicatorColor Doji,
    IndicatorColor Signal,
    IndicatorColor Grid,
    IndicatorColor ZeroLine,
    IndicatorColor Text,
    IndicatorColor Border,
    IndicatorColor VolumeUp,
    IndicatorColor VolumeDown,
    IndicatorColor VolumeNeutral,
    IndicatorColor LegendFill,
    IndicatorColor HistogramNonNegative,
    IndicatorColor HistogramNegative,
    IndicatorColor CloudBullish,
    IndicatorColor CloudBearish,
    IndicatorColor SavedDrawing,
    IndicatorColor HeaderBackground,
    IndicatorColor HeaderBorder,
    IndicatorColor HeaderPrimaryText,
    IndicatorColor HeaderSecondaryText)
{
    private const byte UserLegendFillAlpha = 230;

    private static readonly ChartRenderPalette AiRecognitionWhite = BuildAiRecognitionV1(AiChartBackground.White);
    private static readonly ChartRenderPalette AiRecognitionLightGray = BuildAiRecognitionV1(AiChartBackground.LightGray);

    /// <summary>Indicates whether the chart background is fully transparent (alpha == 0).</summary>
    public bool IsTransparentBackground => Background.A == 0;

    /// <summary>
    /// Returns a copy of this palette configured for transparent PNG export:
    /// canvas and header background fills become fully transparent while the legend backdrop retains alpha 230.
    /// </summary>
    public ChartRenderPalette WithTransparentBackground()
    {
        IndicatorColor transparent = IndicatorColor.FromArgb(0, 0, 0, 0);
        return this with
        {
            Background = transparent,
            HeaderBackground = transparent,
            LegendFill = LegendFill.WithAlpha(UserLegendFillAlpha),
        };
    }

    /// <summary>
    /// Returns a copy of this palette with canvas background, header background, and legend fill set to the specified opaque color
    /// (legend fill preserves alpha 230), leaving every series, candle, grid, text, border, and header label color untouched.
    /// </summary>
    public ChartRenderPalette WithOpaqueBackground(IndicatorColor color)
    {
        IndicatorColor opaque = IndicatorColor.FromArgb(255, color.R, color.G, color.B);
        return this with
        {
            Background = opaque,
            HeaderBackground = opaque,
            LegendFill = opaque.WithAlpha(UserLegendFillAlpha),
        };
    }

    /// <summary>Returns the pre-cached fixed palette of <see cref="AiChartImageStyle.Name"/> ("AiRecognitionV1").</summary>
    public static ChartRenderPalette FromAiRecognitionV1(AiChartBackground background)
    {
        if (!Enum.IsDefined(background) || background == AiChartBackground.Transparent)
        {
            throw new ArgumentOutOfRangeException(
                nameof(background),
                background,
                "AiRecognitionV1 only supports White and LightGray backgrounds.");
        }

        return background == AiChartBackground.LightGray ? AiRecognitionLightGray : AiRecognitionWhite;
    }

    /// <summary>Builds a palette from an immutable read-only user appearance snapshot.</summary>
    public static ChartRenderPalette FromUserAppearance(ChartAppearanceSnapshot snapshot)
        => FromUserAppearance(snapshot, AiChartBackground.White);

    /// <summary>Builds a palette from an immutable read-only user appearance snapshot with an explicit <see cref="ChartBackgroundSpec"/>.</summary>
    public static ChartRenderPalette FromUserAppearance(ChartAppearanceSnapshot snapshot, ChartBackgroundSpec backgroundSpec)
    {
        ChartRenderPalette palette = FromUserAppearance(snapshot, backgroundSpec.ToAiChartBackground());
        return backgroundSpec.IsCustomOpaqueHex
            ? palette.WithOpaqueBackground(backgroundSpec.CustomColor)
            : palette;
    }

    /// <summary>Builds a palette from an immutable read-only user appearance snapshot with optional background override.</summary>
    public static ChartRenderPalette FromUserAppearance(ChartAppearanceSnapshot snapshot, AiChartBackground background)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        ThemeColors theme = snapshot.ThemeColors ?? (snapshot.EffectiveThemeMode == AppThemeMode.Light ? ThemeColors.Light : ThemeColors.Dark);
        IndicatorColor up = ParseOrFallback(snapshot.ChartSettings?.CandlestickBullishColor, theme.Bullish);
        IndicatorColor down = ParseOrFallback(snapshot.ChartSettings?.CandlestickBearishColor, theme.Bearish);
        IndicatorColor doji = ParseOrFallback(snapshot.ChartSettings?.CandlestickNeutralColor, theme.Neutral);

        if (!Enum.IsDefined(background))
        {
            throw new ArgumentOutOfRangeException(nameof(background), background, "Unknown chart background mode.");
        }

        var palette = new ChartRenderPalette(
            IsDark: theme.IsDark,
            Background: theme.ChartBackground,
            Up: up,
            Down: down,
            Doji: doji,
            Signal: theme.ShellText,
            Grid: theme.GridLine,
            ZeroLine: theme.ZeroLine,
            Text: theme.AxisText,
            Border: theme.ShellBorder,
            VolumeUp: theme.VolumeUp,
            VolumeDown: theme.VolumeDown,
            VolumeNeutral: doji,
            LegendFill: theme.ChartBackground.WithAlpha(UserLegendFillAlpha),
            HistogramNonNegative: up.WithAlpha(AiChartImageStyle.HistogramAlpha),
            HistogramNegative: down.WithAlpha(AiChartImageStyle.HistogramAlpha),
            CloudBullish: up.WithAlpha(AiChartImageStyle.CloudAlpha),
            CloudBearish: down.WithAlpha(AiChartImageStyle.CloudAlpha),
            SavedDrawing: theme.ShellText,
            HeaderBackground: theme.ShellBackground,
            HeaderBorder: theme.ShellBorder,
            HeaderPrimaryText: theme.ShellText,
            HeaderSecondaryText: theme.ShellSecondaryText);

        return background == AiChartBackground.Transparent
            ? palette.WithTransparentBackground()
            : palette;
    }

    private static ChartRenderPalette BuildAiRecognitionV1(AiChartBackground background)
    {
        IndicatorColor bg = ParseRequired(AiChartImageStyle.BackgroundHex(background));
        IndicatorColor up = ParseRequired(AiChartImageStyle.UpHex);
        IndicatorColor down = ParseRequired(AiChartImageStyle.DownHex);
        IndicatorColor doji = ParseRequired(AiChartImageStyle.DojiHex);
        IndicatorColor signal = ParseRequired(AiChartImageStyle.SignalHex);
        IndicatorColor grid = ParseRequired(AiChartImageStyle.GridHex);
        IndicatorColor text = ParseRequired(AiChartImageStyle.TextHex);
        IndicatorColor border = ParseRequired(AiChartImageStyle.BorderHex);
        IndicatorColor volume = ParseRequired(AiChartImageStyle.VolumeHex);
        IndicatorColor legendFill = ParseRequired(AiChartImageStyle.LegendFillHex).WithAlpha(AiChartImageStyle.LegendFillAlpha);
        IndicatorColor histNonNeg = ParseRequired(AiChartImageStyle.HistogramNonNegativeHex).WithAlpha(AiChartImageStyle.HistogramAlpha);
        IndicatorColor histNeg = ParseRequired(AiChartImageStyle.HistogramNegativeHex).WithAlpha(AiChartImageStyle.HistogramAlpha);
        IndicatorColor cloudBull = ParseRequired(AiChartImageStyle.CloudBullishHex).WithAlpha(AiChartImageStyle.CloudAlpha);
        IndicatorColor cloudBear = ParseRequired(AiChartImageStyle.CloudBearishHex).WithAlpha(AiChartImageStyle.CloudAlpha);
        IndicatorColor savedDrawing = ParseRequired(AiChartImageStyle.SavedDrawingHex);

        return new ChartRenderPalette(
            IsDark: false,
            Background: bg,
            Up: up,
            Down: down,
            Doji: doji,
            Signal: signal,
            Grid: grid,
            ZeroLine: grid,
            Text: text,
            Border: border,
            VolumeUp: volume,
            VolumeDown: volume,
            VolumeNeutral: volume,
            LegendFill: legendFill,
            HistogramNonNegative: histNonNeg,
            HistogramNegative: histNeg,
            CloudBullish: cloudBull,
            CloudBearish: cloudBear,
            SavedDrawing: savedDrawing,
            HeaderBackground: bg,
            HeaderBorder: border,
            HeaderPrimaryText: text,
            HeaderSecondaryText: text);
    }

    private static IndicatorColor ParseRequired(string hex)
    {
        if (!ChartColorParser.TryParse(hex, out IndicatorColor color, out string reason))
        {
            throw new InvalidOperationException($"Invalid built-in chart color '{hex}': {reason}");
        }

        return color;
    }

    private static IndicatorColor ParseOrFallback(string? raw, IndicatorColor fallback)
    {
        return ChartColorParser.TryParse(raw, out IndicatorColor parsed, out _) ? parsed : fallback;
    }
}

/// <summary>Internal SkiaSharp and hex conversion helpers confined to the rendering namespace.</summary>
internal static class ChartRenderColorExtensions
{
    public static SKColor ToSKColor(this IndicatorColor color)
        => new(color.R, color.G, color.B, color.A);

    public static string ToHexString(this IndicatorColor color)
        => color.A == 255
            ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
}
