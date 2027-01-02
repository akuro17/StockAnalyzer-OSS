#nullable enable
using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Rendering;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class ChartStyleHashSparseCompatTests
{
    private static ChartStyleHashSnapshot CreateLegacyBaselineSnapshot()
    {
        return new ChartStyleHashSnapshot(
            StyleName: "UserSettings",
            ThemeMode: "Dark",
            IncludeHeader: true,
            IncludeVolume: true,
            IncludeHistogram: false,
            IncludeSavedDrawings: false,
            Width: 1200,
            Height: 720,
            BarCount: 60,
            Background: IndicatorColor.FromRgb(0x1E, 0x1E, 0x1E),
            Grid: IndicatorColor.FromRgb(0x33, 0x33, 0x33),
            AxisText: IndicatorColor.FromRgb(0xE0, 0xE0, 0xE0),
            Bullish: IndicatorColor.FromRgb(0x26, 0xA6, 0x9A),
            Bearish: IndicatorColor.FromRgb(0xEF, 0x53, 0x50),
            Doji: IndicatorColor.FromRgb(0x9E, 0x9E, 0x9E),
            VolumeUp: IndicatorColor.FromRgb(0x26, 0xA6, 0x9A),
            VolumeDown: IndicatorColor.FromRgb(0xEF, 0x53, 0x50),
            Indicators: new[]
            {
                new ChartStyleHashIndicatorEntry(
                    Id: "sma20",
                    Type: "SMA",
                    Panel: "price",
                    Parameters: new[] { new KeyValuePair<string, string>("period", "20") },
                    ResolvedColors: new[] { IndicatorColor.FromRgb(0x21, 0x96, 0xF3) }),
            });
    }

    [Fact]
    public void LegacySnapshot_AndExplicitDefaultExtendedFields_ProduceBitForBitIdenticalCanonicalTextAndHash()
    {
        ChartStyleHashSnapshot legacy = CreateLegacyBaselineSnapshot();
        ChartStyleHashSnapshot explicitDefaults = legacy with
        {
            StartDate = null,
            EndDate = null,
            CompleteBarsOnly = false,
            Preset = null,
            SeriesType = "Candlestick",
            Normalize = "None",
            MinBarsToRender = 2,
            Baseline = "Off",
            Minimal = null,
            BackgroundMode = null,
            YAxisScaleMode = "IndicatorAuto",
            CompactVerticalPaddingPercent = 5.0m,
            IndicatorId = null,
            LookbackBars = null,
        };

        string legacyText = ChartStyleHashBuilder.BuildCanonicalText(legacy);
        string defaultsText = ChartStyleHashBuilder.BuildCanonicalText(explicitDefaults);

        Assert.Equal(legacyText, defaultsText);
        Assert.Equal(ChartStyleHashBuilder.ComputeHash(legacy), ChartStyleHashBuilder.ComputeHash(explicitDefaults));
        Assert.DoesNotContain("startDate=", legacyText, StringComparison.Ordinal);
        Assert.DoesNotContain("seriesType=", legacyText, StringComparison.Ordinal);
        Assert.DoesNotContain("compactVerticalPaddingPercent=", legacyText, StringComparison.Ordinal);
        Assert.DoesNotContain("lookbackBars=", legacyText, StringComparison.Ordinal);
    }

    [Fact]
    public void EachOfThe13SparseExtensionKeys_WhenNonDefault_ChangesCanonicalTextAndHash()
    {
        ChartStyleHashSnapshot baseline = CreateLegacyBaselineSnapshot();
        string baselineHash = ChartStyleHashBuilder.ComputeHash(baseline);

        var variants = new (string ExpectedKey, ChartStyleHashSnapshot Snapshot)[]
        {
            ("startDate=2026-01-01\n", baseline with { StartDate = "2026-01-01" }),
            ("endDate=2026-12-01\n", baseline with { EndDate = "2026-12-01" }),
            ("completeBarsOnly=true\n", baseline with { CompleteBarsOnly = true }),
            ("preset=Sparkline\n", baseline with { Preset = "Sparkline" }),
            ("seriesType=CloseLine\n", baseline with { SeriesType = "CloseLine" }),
            ("normalize=Index100\n", baseline with { Normalize = "Index100" }),
            ("minBarsToRender=5\n", baseline with { MinBarsToRender = 5 }),
            ("baseline=Auto|100|#2E7D32|#C62828|#757575|Dashed|64|true\n", baseline with { Baseline = "Auto|100|#2E7D32|#C62828|#757575|Dashed|64|true" }),
            ("minimal=false,false,false,false,2\n", baseline with { Minimal = "false,false,false,false,2" }),
            ("background=Transparent\n", baseline with { BackgroundMode = "Transparent" }),
            ("yAxisScaleMode=PriceRange\n", baseline with { YAxisScaleMode = "PriceRange" }),
            ("compactVerticalPaddingPercent=10\n", baseline with { CompactVerticalPaddingPercent = 10m }),
            ("indicatorId=rsi14\n", baseline with { IndicatorId = "rsi14" }),
        };

        var seenHashes = new HashSet<string>(StringComparer.Ordinal) { baselineHash };
        foreach ((string expectedFragment, ChartStyleHashSnapshot variant) in variants)
        {
            string text = ChartStyleHashBuilder.BuildCanonicalText(variant);
            string hash = ChartStyleHashBuilder.ComputeHash(variant);

            Assert.Contains(expectedFragment, text, StringComparison.Ordinal);
            Assert.NotEqual(baselineHash, hash);
            Assert.True(seenHashes.Add(hash), $"Duplicate hash produced for fragment: {expectedFragment}");
        }
    }

    [Fact]
    public void LookbackBars_WhenNonNull_ChangesCanonicalTextAndHash()
    {
        ChartStyleHashSnapshot baseline = CreateLegacyBaselineSnapshot();
        ChartStyleHashSnapshot withLookback = baseline with { LookbackBars = 200 };

        string text = ChartStyleHashBuilder.BuildCanonicalText(withLookback);
        Assert.Contains("lookbackBars=200\n", text, StringComparison.Ordinal);
        Assert.NotEqual(
            ChartStyleHashBuilder.ComputeHash(baseline),
            ChartStyleHashBuilder.ComputeHash(withLookback));
    }

    [Fact]
    public void CompactVerticalPaddingPercent_NormalizesTrailingZerosAndNegativeZero()
    {
        ChartStyleHashSnapshot baseline = CreateLegacyBaselineSnapshot();
        ChartStyleHashSnapshot integerTen = baseline with { CompactVerticalPaddingPercent = 10m };
        ChartStyleHashSnapshot fractionalTen = baseline with { CompactVerticalPaddingPercent = 10.0m };
        ChartStyleHashSnapshot doubleZeroTen = baseline with { CompactVerticalPaddingPercent = 10.00m };

        Assert.Equal(
            ChartStyleHashBuilder.BuildCanonicalText(integerTen),
            ChartStyleHashBuilder.BuildCanonicalText(fractionalTen));
        Assert.Equal(
            ChartStyleHashBuilder.ComputeHash(integerTen),
            ChartStyleHashBuilder.ComputeHash(fractionalTen));
        Assert.Equal(
            ChartStyleHashBuilder.ComputeHash(integerTen),
            ChartStyleHashBuilder.ComputeHash(doubleZeroTen));
        Assert.Contains("compactVerticalPaddingPercent=10\n", ChartStyleHashBuilder.BuildCanonicalText(fractionalTen), StringComparison.Ordinal);

        ChartStyleHashSnapshot zero = baseline with { CompactVerticalPaddingPercent = 0m };
        ChartStyleHashSnapshot negativeZero = baseline with { CompactVerticalPaddingPercent = -0.0m };
        Assert.Equal(
            ChartStyleHashBuilder.BuildCanonicalText(zero),
            ChartStyleHashBuilder.BuildCanonicalText(negativeZero));
        Assert.Equal(
            ChartStyleHashBuilder.ComputeHash(zero),
            ChartStyleHashBuilder.ComputeHash(negativeZero));
        Assert.Contains("compactVerticalPaddingPercent=0\n", ChartStyleHashBuilder.BuildCanonicalText(negativeZero), StringComparison.Ordinal);
    }

    [Fact]
    public void SparseExtensionValues_EscapeControlCharactersAndEqualsDeterministically()
    {
        ChartStyleHashSnapshot baseline = CreateLegacyBaselineSnapshot();
        ChartStyleHashSnapshot escaped = baseline with
        {
            IndicatorId = "ind=1\\a\nb",
        };

        string text = ChartStyleHashBuilder.BuildCanonicalText(escaped);
        Assert.Contains("indicatorId=ind\\=1\\\\a\\nb\n", text, StringComparison.Ordinal);
        Assert.Equal(ChartStyleHashBuilder.ComputeHash(escaped), ChartStyleHashBuilder.ComputeHash(escaped));
    }

    [Fact]
    public void OverlayVolumeMA_FalseMatchesLegacy_TrueAddsCanonicalFieldAndChangesHash()
    {
        ChartStyleHashSnapshot baseline = CreateLegacyBaselineSnapshot();
        ChartStyleHashSnapshot explicitFalse = baseline with { OverlayVolumeMA = false };
        ChartStyleHashSnapshot enabled = baseline with { OverlayVolumeMA = true };

        Assert.Equal(ChartStyleHashBuilder.BuildCanonicalText(baseline), ChartStyleHashBuilder.BuildCanonicalText(explicitFalse));
        Assert.Equal(ChartStyleHashBuilder.ComputeHash(baseline), ChartStyleHashBuilder.ComputeHash(explicitFalse));

        string enabledText = ChartStyleHashBuilder.BuildCanonicalText(enabled);
        Assert.Contains("overlayVolumeMA=true\n", enabledText, StringComparison.Ordinal);
        Assert.NotEqual(ChartStyleHashBuilder.ComputeHash(baseline), ChartStyleHashBuilder.ComputeHash(enabled));
    }
}
