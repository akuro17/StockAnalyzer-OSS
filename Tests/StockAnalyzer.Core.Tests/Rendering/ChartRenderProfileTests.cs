#nullable enable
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

public sealed class ChartRenderProfileTests
{
    private static readonly IReadOnlyList<decimal?> SampleValues = new decimal?[] { 100m, 101m, 102m };

    [Theory]
    [InlineData(AiChartBackground.White, 0xFF, 0xFF, 0xFF)]
    [InlineData(AiChartBackground.LightGray, 0xF5, 0xF5, 0xF5)]
    public void Palette_FromAiRecognitionV1_MatchesFixedStyle(AiChartBackground background, byte r, byte g, byte b)
    {
        ChartRenderPalette palette = ChartRenderPalette.FromAiRecognitionV1(background);

        Assert.False(palette.IsDark);
        Assert.Equal(IndicatorColor.FromRgb(r, g, b), palette.Background);
        Assert.Equal(IndicatorColor.FromRgb(0xD3, 0x2F, 0x2F), palette.Up);
        Assert.Equal(IndicatorColor.FromRgb(0x15, 0x65, 0xC0), palette.Down);
        Assert.Equal(IndicatorColor.FromRgb(0x54, 0x6E, 0x7A), palette.VolumeUp);
        Assert.Equal(palette.VolumeUp, palette.VolumeDown);
        Assert.Equal(AiChartImageStyle.LegendFillAlpha, palette.LegendFill.A);
        Assert.Equal(AiChartImageStyle.HistogramAlpha, palette.HistogramNonNegative.A);
        Assert.Equal(AiChartImageStyle.CloudAlpha, palette.CloudBullish.A);
    }

    [Fact]
    public void Palette_FromUserAppearance_UsesGlobalSettingsAndFallsBackOnInvalidHex()
    {
        var snapshot = new ChartAppearanceSnapshot(
            new GlobalChartSettings
            {
                CandlestickBullishColor = "#112233",
                CandlestickBearishColor = "not-a-color",
                CandlestickNeutralColor = "#445566",
            },
            AppThemeMode.Dark,
            ThemeColors.Dark,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());

        ChartRenderPalette palette = ChartRenderPalette.FromUserAppearance(snapshot);

        Assert.True(palette.IsDark);
        Assert.Equal(ThemeColors.Dark.ChartBackground, palette.Background);
        Assert.Equal(IndicatorColor.FromRgb(0x11, 0x22, 0x33), palette.Up);
        Assert.Equal(ThemeColors.Dark.Bearish, palette.Down);
        Assert.Equal(IndicatorColor.FromRgb(0x44, 0x55, 0x66), palette.Doji);
        Assert.Equal(ThemeColors.Dark.VolumeUp, palette.VolumeUp);
        Assert.Equal(ThemeColors.Dark.VolumeDown, palette.VolumeDown);
    }

    [Fact]
    public void UserSettingsSeriesStyleAssigner_EnforcesThreeTierPriorityAndDistinctDuplicateTypes()
    {
        var userDefaults = new Dictionary<IndicatorType, CoreIndicatorSettings>
        {
            [IndicatorType.SMA] = new CoreIndicatorSettings
            {
                TypeEnum = IndicatorType.SMA,
                Color = IndicatorColor.FromRgb(0xAA, 0xBB, 0xCC),
                Thickness = 2.0,
                Style = CoreLineStyle.Dash,
            },
        };

        var assigner = new UserSettingsSeriesStyleAssigner(userDefaults, isDark: true);

        var overlays = new[]
        {
            // First SMA: should use Priority 2 (user default #AABBCC).
            new AiChartOverlay("sma20", IndicatorType.SMA, 20, new[] { new AiChartLineSeries("Main", SampleValues) }),
            // Second SMA in same panel: must NOT reuse Priority 2; falls through to Priority 3 ChartColorPalette slot 1.
            new AiChartOverlay("sma50", IndicatorType.SMA, 50, new[] { new AiChartLineSeries("Main", SampleValues) }),
            // Third overlay with explicit Priority 1 override.
            new AiChartOverlay(
                "ema10",
                IndicatorType.EMA,
                10,
                new[] { new AiChartLineSeries("Main", SampleValues) },
                ColorHexOverride: "#123456"),
        };

        IReadOnlyList<AiChartStyledLine> lines = assigner.AssignOverlays(overlays);

        Assert.Equal(3, lines.Count);
        Assert.Equal("#AABBCC", lines[0].ColorHex);
        Assert.Equal(AiChartLineStyle.Dash, lines[0].LineStyle);
        Assert.Equal(2.0f, lines[0].WidthPx);

        string expectedSecondColor = ChartColorPalette.Get(1, isDark: true).ToHexString();
        Assert.Equal(expectedSecondColor, lines[1].ColorHex);
        Assert.NotEqual(lines[0].ColorHex, lines[1].ColorHex);

        Assert.Equal("#123456", lines[2].ColorHex);
    }

    [Fact]
    public void UserSettingsSeriesStyleAssigner_SeriesOverrideBeatsIndicatorOverride()
    {
        var assigner = new UserSettingsSeriesStyleAssigner(null, isDark: false);
        var overlay = new AiChartOverlay(
            "bb",
            IndicatorType.BB,
            20,
            new[]
            {
                new AiChartLineSeries("Main", SampleValues),
                new AiChartLineSeries("Upper", SampleValues),
            },
            ColorHexOverride: "#111111",
            SeriesColorHexOverrides: new Dictionary<string, string> { ["Upper"] = "#EE2200" });

        IReadOnlyList<AiChartStyledLine> lines = assigner.AssignOverlays(new[] { overlay });

        Assert.Equal("#111111", lines[0].ColorHex);
        Assert.Equal("#EE2200", lines[1].ColorHex);
    }

    [Theory]
    [InlineData(0, 302)]
    [InlineData(52, 354)]
    public void Layout_RequiredHeight_VolumeAndTwoOscillators_MatchesExactSpec(int headerHeightPx, int expectedMinHeightPx)
    {
        AiChartSizeCheck check = AiChartLayout.CheckSize(1200, expectedMinHeightPx, 20, includeVolume: true, oscillatorCount: 2, headerHeightPx: headerHeightPx);

        Assert.Equal(expectedMinHeightPx, check.MinHeightPx);
        Assert.True(check.IsValid);

        AiChartSizeCheck oneShort = AiChartLayout.CheckSize(1200, expectedMinHeightPx - 1, 20, includeVolume: true, oscillatorCount: 2, headerHeightPx: headerHeightPx);
        Assert.False(oneShort.IsValid);
        Assert.True(oneShort.HeightTooShort);

        AiChartLayout layout = AiChartLayout.Create(1200, expectedMinHeightPx, includeVolume: true, oscillatorCount: 2, headerHeightPx: headerHeightPx);
        Assert.Equal(headerHeightPx, layout.HeaderHeightPx);
        Assert.Equal(headerHeightPx + AiChartImageStyle.MarginTopPx, layout.PricePanel.TopPx);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(513)]
    public void Layout_InvalidHeaderHeight_ThrowsArgumentOutOfRangeException(int invalidHeaderHeightPx)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartLayout.CheckSize(800, 600, 10, includeVolume: false, oscillatorCount: 0, headerHeightPx: invalidHeaderHeightPx));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartLayout.Create(800, 600, includeVolume: false, oscillatorCount: 0, headerHeightPx: invalidHeaderHeightPx));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Layout_InvalidBarCount_ThrowsArgumentOutOfRangeException(int invalidBarCount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiChartLayout.CheckSize(800, 600, invalidBarCount, includeVolume: false, oscillatorCount: 0));
    }

    [Fact]
    public void Profile_MultipleDisposeCalls_AreIdempotentAndDisposeResolverOnce()
    {
        var fakeResolver = new CountingFontResolver();
        var textPolicy = new UnicodeChartTextPolicy(fakeResolver, preferredFontFamily: null, ownsResolver: true);
        var profile = new ChartRenderProfile(
            ChartRenderProfile.UserSettingsStyleName,
            ChartRenderPalette.FromAiRecognitionV1(AiChartBackground.White),
            AiRecognitionSeriesStyleAssigner.Instance,
            textPolicy,
            NullChartHeaderRenderer.Instance);

        profile.Dispose();
        profile.Dispose();

        Assert.Equal(1, fakeResolver.DisposeCount);
    }

    [Fact]
    public void SkiaSystemFontResolver_ConsolidatesLeadingSymbolAndEmojiWithCjkIntoSingleCacheBucket()
    {
        using var resolver = new SkiaSystemFontResolver();

        string[] samples =
        {
            "\u2014 \u30C8\u30E8\u30BF",
            "\u00B7 \u682A\u5F0F\u4F1A\u793E",
            "\uD83D\uDE00 \u3042\u3044\u3046",
            "\u65E5\u7D4C\u5E73\u5747",
        };

        for (int i = 0; i < samples.Length; i++)
        {
            Assert.Equal(SkiaSystemFontResolver.HiraganaProbeCodePoint, SkiaSystemFontResolver.FindBucketCodePoint(samples[i]));
            using TypefaceLease lease = resolver.AcquireForText(samples[i]);
            Assert.NotNull(lease.Typeface);
        }

        Assert.Equal(1, resolver.CacheCount);

        resolver.Dispose();
        Assert.Throws<ObjectDisposedException>(() => resolver.AcquireForText("ASCII"));
    }

    [Fact]
    public void UnicodeTextPolicy_TruncateWithEllipsis_PreservesSurrogatePairsAndHandlesCjk()
    {
        using var resolver = new CountingFontResolver();
        using var policy = new UnicodeChartTextPolicy(resolver, preferredFontFamily: null, ownsResolver: false);

        // Surrogate pair U+1F600 repeated to force mid-string truncation.
        string emojiText = "\uD83D\uDE00\uD83D\uDE00\uD83D\uDE00\uD83D\uDE00\uD83D\uDE00\uD83D\uDE00\uD83D\uDE00\uD83D\uDE00";
        string truncated = policy.TruncateWithEllipsis(emojiText, 12f, 40f);

        Assert.EndsWith("...", truncated, StringComparison.Ordinal);
        for (int i = 0; i < truncated.Length; i++)
        {
            if (char.IsHighSurrogate(truncated[i]))
            {
                Assert.True(i + 1 < truncated.Length && char.IsLowSurrogate(truncated[i + 1]));
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(truncated[i]));
            }
        }

        string cjk = "\u3042\u682A\u5F0F\u4F1A\u793E\u30C6\u30B9\u30C8\u9298\u67C4";
        string cjkTruncated = policy.TruncateWithEllipsis(cjk, 12f, 50f, bold: true);
        Assert.EndsWith("...", cjkTruncated, StringComparison.Ordinal);
    }

    [Fact]
    public void UserChartHeaderRenderer_BuildTitleText_PrefersShortNameOverLongName()
    {
        var withShort = new AiChartHeaderMetadata(Symbol: "7203.T", ShortName: "Toyota", LongName: "Toyota Motor Corp", Timeframe: "D1");
        Assert.Equal("7203.T Toyota [D1]", UserChartHeaderRenderer.BuildTitleText(withShort, AsciiChartTextPolicy.Instance));

        var withLongOnly = new AiChartHeaderMetadata(Symbol: "7203.T", ShortName: "  ", LongName: "Toyota Motor Corp", Timeframe: "W1");
        Assert.Equal("7203.T Toyota Motor Corp [W1]", UserChartHeaderRenderer.BuildTitleText(withLongOnly, AsciiChartTextPolicy.Instance));

        var symbolOnly = new AiChartHeaderMetadata(Symbol: "AAPL", Timeframe: "MN1");
        Assert.Equal("AAPL [MN1]", UserChartHeaderRenderer.BuildTitleText(symbolOnly, AsciiChartTextPolicy.Instance));
    }

    private sealed class CountingFontResolver : IChartFontResolver
    {
        public int DisposeCount { get; private set; }

        public TypefaceLease AcquireForText(string text, string? preferredFontFamily = null)
            => new(SKTypeface.Default, ownsTypeface: false);

        public void Dispose()
        {
            DisposeCount++;
        }
    }
}
