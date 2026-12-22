using System;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Rendering;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class FontFallbackDiagnosticsTests
{
    [Fact]
    public void SkiaSystemFontResolver_UnknownFamily_ReportsTruthfulFallbackWithoutSpoofingName()
    {
        using var resolver = new SkiaSystemFontResolver();
        const string fakeFamily = "NonExistent_Diagnostic_Font_XYZ_98765";

        (TypefaceLease lease, FontResolutionReport report) = resolver.ResolveWithDiagnostics("Price Alert 123", fakeFamily);
        using (lease)
        {
            Assert.Equal(fakeFamily, report.RequestedFamily);
            Assert.True(report.IsFamilyFallback);
            Assert.NotEqual(fakeFamily, report.ResolvedFamily);
            Assert.False(string.IsNullOrWhiteSpace(report.ResolvedFamily));
            Assert.Equal(0, report.MissingGlyphCount);
        }
    }

    [Fact]
    public void SkiaSystemFontResolver_ReportsMissingGlyphsForUnassignedPrivateCodePoint()
    {
        using var resolver = new SkiaSystemFontResolver();
        // U+FFFF8 in Supplementary PUA-B should have no OS font glyph coverage.
        string text = "OK \U000FFFF8";

        (TypefaceLease lease, FontResolutionReport report) = resolver.ResolveWithDiagnostics(text, null);
        using (lease)
        {
            Assert.Null(report.RequestedFamily);
            Assert.False(report.IsFamilyFallback);
            Assert.True(report.MissingGlyphCount >= 1);
            Assert.Contains(0xFFFF8, report.MissingCodePointsSample);
        }
    }

    [Fact]
    public void UnicodeTextPolicy_MeasureAndWrapBlock_WrapsAtMaxWidthWithoutSplittingSurrogates()
    {
        using var policy = new UnicodeChartTextPolicy(new SkiaSystemFontResolver(), preferredFontFamily: null, ownsResolver: true);
        string longText = "Apple Banana Cherry\n\uD83D\uDE00\uD83D\uDE00\uD83D\uDE00\uD83D\uDE00\uD83D\uDE00";

        TextBlockLayoutResult result = policy.MeasureAndWrapBlock(
            longText,
            fontSizePx: 12f,
            bold: false,
            italic: false,
            lineSpacingFactor: 1.4f,
            maxWidthPx: 60f,
            letterSpacingPx: 1.0f);

        Assert.True(result.Lines.Count >= 3);
        foreach (string line in result.Lines)
        {
            for (int i = 0; i < line.Length; i++)
            {
                if (char.IsHighSurrogate(line[i]))
                {
                    Assert.True(i + 1 < line.Length && char.IsLowSurrogate(line[i + 1]));
                    i++;
                }
                else
                {
                    Assert.False(char.IsLowSurrogate(line[i]));
                }
            }
        }
    }

    [Fact]
    public void TextStyleContract_Validate_RejectsOutOfRangeValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TextStyleContract { FontSizePx = 0.5f }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TextStyleContract { LineSpacingFactor = 3.5f }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TextStyleContract { MaxWidthPx = 8.0f }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TextStyleContract { RotationDegrees = float.NaN }.Validate());
    }
}
