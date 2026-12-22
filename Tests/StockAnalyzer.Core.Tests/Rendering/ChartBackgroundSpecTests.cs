using System;
using System.Collections.Generic;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

/// <summary>
/// Contract tests for CMT03: strict <see cref="ChartBackgroundSpec"/> grammar,
/// 3-color-only <see cref="ChartRenderPalette"/> override without luminance inference,
/// sparse <c>styleHash</c> differentiation (omitted vs <c>#FFFFFF</c>), and rendered PNG pixel verification.
/// </summary>
public sealed class ChartBackgroundSpecTests
{
    [Fact]
    public void TryParse_AcceptsPresetsAndStrictSixDigitHex_NormalizedToUppercase()
    {
        Assert.True(ChartBackgroundSpec.TryParse(null, out var def));
        Assert.Equal(ChartBackgroundSpecKind.Default, def.Kind);
        Assert.Null(def.StyleHashBackgroundMode);

        Assert.True(ChartBackgroundSpec.TryParse("White", out var white));
        Assert.Equal(ChartBackgroundSpecKind.NamedWhite, white.Kind);
        Assert.Null(white.StyleHashBackgroundMode);

        Assert.True(ChartBackgroundSpec.TryParse("LightGray", out var lg));
        Assert.Equal(ChartBackgroundSpecKind.NamedLightGray, lg.Kind);
        Assert.Null(lg.StyleHashBackgroundMode);

        Assert.True(ChartBackgroundSpec.TryParse("Transparent", out var trans));
        Assert.Equal(ChartBackgroundSpecKind.Transparent, trans.Kind);
        Assert.Equal("Transparent", trans.StyleHashBackgroundMode);

        Assert.True(ChartBackgroundSpec.TryParse("#f7eee3", out var custom));
        Assert.Equal(ChartBackgroundSpecKind.CustomOpaqueHex, custom.Kind);
        Assert.Equal("#F7EEE3", custom.UppercaseHex);
        Assert.Equal("#F7EEE3", custom.StyleHashBackgroundMode);
        Assert.Equal(IndicatorColor.FromArgb(255, 0xF7, 0xEE, 0xE3), custom.CustomColor);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" #F7EEE3")]
    [InlineData("#F7EEE3 ")]
    [InlineData(" White")]
    [InlineData("white")]
    [InlineData("lightgray")]
    [InlineData("transparent")]
    [InlineData("#FFF")]
    [InlineData("#FFFFFFFF")]
    [InlineData("#FF112233")]
    [InlineData("112233")]
    [InlineData("#11223G")]
    [InlineData("red")]
    public void TryParse_RejectsNonCanonicalHexAndWhitespaceAndCssNames(string input)
    {
        Assert.False(ChartBackgroundSpec.TryParse(input, out _));
    }

    [Theory]
    [InlineData(AppThemeMode.Dark, 0xFF, 0xFF, 0xFF)]
    [InlineData(AppThemeMode.Light, 0x10, 0x14, 0x1A)]
    public void PaletteOverride_ChangesOnlyBackgroundHeaderBackgroundAndLegendFill_WithoutInferringThemePolarity(
        AppThemeMode themeMode,
        byte r,
        byte g,
        byte b)
    {
        ThemeColors themeColors = themeMode == AppThemeMode.Dark ? ThemeColors.Dark : ThemeColors.Light;
        var snapshot = new ChartAppearanceSnapshot(
            new GlobalChartSettings(),
            themeMode,
            themeColors,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());

        ChartRenderPalette basePalette = ChartRenderPalette.FromUserAppearance(snapshot, AiChartBackground.White);
        ChartBackgroundSpec customSpec = ChartBackgroundSpec.FromRgb(r, g, b);
        ChartRenderPalette overridden = ChartRenderPalette.FromUserAppearance(snapshot, customSpec);

        IndicatorColor expectedOpaque = IndicatorColor.FromArgb(255, r, g, b);
        Assert.Equal(expectedOpaque, overridden.Background);
        Assert.Equal(expectedOpaque, overridden.HeaderBackground);
        Assert.Equal(expectedOpaque.WithAlpha(230), overridden.LegendFill);

        // Theme polarity and all foreground/border/header text colors stay untouched
        Assert.Equal(basePalette.IsDark, overridden.IsDark);
        Assert.Equal(basePalette.Up, overridden.Up);
        Assert.Equal(basePalette.Down, overridden.Down);
        Assert.Equal(basePalette.Doji, overridden.Doji);
        Assert.Equal(basePalette.Text, overridden.Text);
        Assert.Equal(basePalette.Grid, overridden.Grid);
        Assert.Equal(basePalette.HeaderBorder, overridden.HeaderBorder);
        Assert.Equal(basePalette.HeaderPrimaryText, overridden.HeaderPrimaryText);
        Assert.Equal(basePalette.HeaderSecondaryText, overridden.HeaderSecondaryText);
        Assert.Equal(basePalette.SavedDrawing, overridden.SavedDrawing);

        // Render real PNG with custom background and verify top-left pixel matches exact opaque RGB
        var candles = new[]
        {
            new CandleData(new DateTime(2024, 1, 2), 100m, 105m, 95m, 102m, 1000L),
            new CandleData(new DateTime(2024, 1, 3), 102m, 106m, 98m, 104m, 1200L),
        };
        using ChartRenderProfile profile = ChartRenderProfile.CreateUserSettings(snapshot, null, includeHeader: true, customSpec);
        AiChartImageResult rendered = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 640, 400, customSpec.ToAiChartBackground(), IncludeVolume: false,
                HeaderMetadata: new AiChartHeaderMetadata("7203-T", "Toyota")),
            profile);

        using SKBitmap bitmap = SKBitmap.Decode(rendered.Png);
        SKColor corner = bitmap.GetPixel(1, 1);
        Assert.Equal(255, corner.Alpha);
        Assert.Equal(r, corner.Red);
        Assert.Equal(g, corner.Green);
        Assert.Equal(b, corner.Blue);
    }

    [Fact]
    public void StyleHash_CustomWhiteHexDiffersFromOmittedDefault()
    {
        ChartRenderPalette whitePalette = ChartRenderPalette.FromUserAppearance(
            new ChartAppearanceSnapshot(new GlobalChartSettings(), AppThemeMode.Light, ThemeColors.Light, new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()),
            ChartBackgroundSpec.FromRgb(255, 255, 255));

        ChartStyleHashSnapshot omitted = new(
            "UserSettings", "Light", true, false, false, false, 640, 400, 60,
            whitePalette.Background, whitePalette.Grid, whitePalette.Text,
            whitePalette.Up, whitePalette.Down, whitePalette.Doji,
            whitePalette.VolumeUp, whitePalette.VolumeDown,
            Array.Empty<ChartStyleHashIndicatorEntry>(),
            BackgroundMode: ChartBackgroundSpec.Default.StyleHashBackgroundMode);

        ChartStyleHashSnapshot explicitWhiteHex = omitted with
        {
            BackgroundMode = ChartBackgroundSpec.FromRgb(255, 255, 255).StyleHashBackgroundMode,
        };

        Assert.NotEqual(ChartStyleHashBuilder.ComputeHash(omitted), ChartStyleHashBuilder.ComputeHash(explicitWhiteHex));
    }
}
