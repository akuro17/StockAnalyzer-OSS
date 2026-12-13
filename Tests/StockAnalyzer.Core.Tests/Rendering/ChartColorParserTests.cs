#nullable enable
using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Rendering;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class ChartColorParserTests
{
    [Theory]
    [InlineData("#F0A", 255, 255, 0, 170)]
    [InlineData("#00B050", 255, 0, 176, 80)]
    [InlineData("  #ff0000\t", 255, 255, 0, 0)]
    [InlineData("#80112233", 128, 17, 34, 51)]
    [InlineData("Red", 255, 255, 0, 0)]
    [InlineData("dodgerblue", 255, 30, 144, 255)]
    [InlineData("RebeccaPurple", 255, 102, 51, 153)]
    [InlineData("DarkSlateGray", 255, 47, 79, 79)]
    [InlineData("darkslategrey", 255, 47, 79, 79)]
    [InlineData(" \r\nCornflowerBlue ", 255, 100, 149, 237)]
    public void TryParse_ValidHexAndCssNamedColors_Succeeds(string input, byte a, byte r, byte g, byte b)
    {
        bool ok = ChartColorParser.TryParse(input, out IndicatorColor color, out string error);

        Assert.True(ok, error);
        Assert.Equal(string.Empty, error);
        Assert.Equal(IndicatorColor.FromArgb(a, r, g, b), color);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\r\n  ")]
    [InlineData("transparent")]
    [InlineData("Transparent")]
    [InlineData("#00FFFFFF")]
    [InlineData("#00000000")]
    [InlineData("#12")]
    [InlineData("#1234")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#123456789")]
    [InlineData("#GGGGGG")]
    [InlineData("NotAColor")]
    [InlineData("\u3000#FF0000")]
    [InlineData("#FF0000\u3000")]
    [InlineData("red blue")]
    [InlineData("\uD83D\uDE00")]
    [InlineData("#\uD83D\uDE00")]
    public void TryParse_InvalidOrTransparentOrFullWidthOrSurrogate_ReturnsFalse(string? input)
    {
        bool ok = ChartColorParser.TryParse(input, out IndicatorColor color, out string error);

        Assert.False(ok);
        Assert.Equal(default, color);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TryParse_Exact64CharsSucceeds_And65CharsIsRejected()
    {
        string exact64 = new string(' ', 64 - 7) + "#FF0000";
        string length65 = new string(' ', 65 - 7) + "#FF0000";

        Assert.Equal(64, exact64.Length);
        Assert.Equal(65, length65.Length);

        bool ok64 = ChartColorParser.TryParse(exact64.AsSpan(), out IndicatorColor color64, out string err64);
        bool ok65 = ChartColorParser.TryParse(length65.AsSpan(), out _, out string err65);

        Assert.True(ok64, err64);
        Assert.Equal(IndicatorColor.FromRgb(255, 0, 0), color64);
        Assert.False(ok65);
        Assert.Contains("64", err65, StringComparison.Ordinal);
    }

    [Fact]
    public void StyleHashBuilder_FormatDouble_NormalizesNegativeZeroAndRejectsNonFinite()
    {
        Assert.Equal("0", ChartStyleHashBuilder.FormatDouble(-0.0d));
        Assert.Equal("0", ChartStyleHashBuilder.FormatDouble(+0.0d));
        Assert.Equal(ChartStyleHashBuilder.FormatDouble(-0.0d), ChartStyleHashBuilder.FormatDouble(+0.0d));
        Assert.Equal("2.5", ChartStyleHashBuilder.FormatDouble(2.5d));

        Assert.Throws<ArgumentException>(() => ChartStyleHashBuilder.FormatDouble(double.NaN));
        Assert.Throws<ArgumentException>(() => ChartStyleHashBuilder.FormatDouble(double.PositiveInfinity));
        Assert.Throws<ArgumentException>(() => ChartStyleHashBuilder.FormatDouble(double.NegativeInfinity));
    }

    [Fact]
    public void StyleHashBuilder_ComputesDeterministicLowerHex64AndTieBreaksDuplicateKeys()
    {
        var snapshotA = CreateSampleSnapshot(
            new[]
            {
                new KeyValuePair<string, string>("Period", "25"),
                new KeyValuePair<string, string>("Tag", "B"),
                new KeyValuePair<string, string>("Tag", "A")
            });
        var snapshotB = CreateSampleSnapshot(
            new[]
            {
                new KeyValuePair<string, string>("Tag", "A"),
                new KeyValuePair<string, string>("Period", "25"),
                new KeyValuePair<string, string>("Tag", "B")
            });

        string hashA = ChartStyleHashBuilder.ComputeHash(snapshotA);
        string hashB = ChartStyleHashBuilder.ComputeHash(snapshotB);
        string canonical = ChartStyleHashBuilder.BuildCanonicalText(snapshotA);

        Assert.True(ContentHash.IsLowerHex64(hashA));
        Assert.Equal(hashA, hashB);
        Assert.DoesNotContain("\r", canonical, StringComparison.Ordinal);
        Assert.Contains("indicator[0].param.Tag=A\nindicator[0].param.Tag=B\n", canonical, StringComparison.Ordinal);
    }

    [Fact]
    public void StyleHashBuilder_EscapesNewlinesAndBackslashesToPreventCollision()
    {
        var injected = CreateSampleSnapshot(
            new[]
            {
                new KeyValuePair<string, string>("A", "1\nindicator[0].param.B=2")
            });
        var separate = CreateSampleSnapshot(
            new[]
            {
                new KeyValuePair<string, string>("A", "1"),
                new KeyValuePair<string, string>("B", "2")
            });

        string canonicalInjected = ChartStyleHashBuilder.BuildCanonicalText(injected);
        Assert.Contains(@"indicator[0].param.A=1\nindicator[0].param.B\=2", canonicalInjected, StringComparison.Ordinal);
        Assert.NotEqual(
            ChartStyleHashBuilder.ComputeHash(injected),
            ChartStyleHashBuilder.ComputeHash(separate));
    }

    [Fact]
    public void StyleHashBuilder_EscapesEqualsSignToPreventKeyValueBoundaryCollision()
    {
        var keyHasEquals = CreateSampleSnapshot(
            new[]
            {
                new KeyValuePair<string, string>("A=1", "2")
            });
        var valueHasEquals = CreateSampleSnapshot(
            new[]
            {
                new KeyValuePair<string, string>("A", "1=2")
            });

        string canonicalKey = ChartStyleHashBuilder.BuildCanonicalText(keyHasEquals);
        string canonicalValue = ChartStyleHashBuilder.BuildCanonicalText(valueHasEquals);

        Assert.Contains(@"indicator[0].param.A\=1=2", canonicalKey, StringComparison.Ordinal);
        Assert.Contains(@"indicator[0].param.A=1\=2", canonicalValue, StringComparison.Ordinal);
        Assert.NotEqual(
            ChartStyleHashBuilder.ComputeHash(keyHasEquals),
            ChartStyleHashBuilder.ComputeHash(valueHasEquals));
    }

    [Fact]
    public void StyleHashBuilder_NullIndicatorEntry_ThrowsArgumentException()
    {
        var snapshot = CreateSampleSnapshot(Array.Empty<KeyValuePair<string, string>>()) with
        {
            Indicators = new ChartStyleHashIndicatorEntry[] { null! }
        };

        Assert.Throws<ArgumentException>(() => ChartStyleHashBuilder.BuildCanonicalText(snapshot));
    }

    private static ChartStyleHashSnapshot CreateSampleSnapshot(IReadOnlyList<KeyValuePair<string, string>> parameters)
        => new(
            StyleName: "UserSettings",
            ThemeMode: "Dark",
            IncludeHeader: true,
            IncludeVolume: true,
            IncludeHistogram: false,
            IncludeSavedDrawings: false,
            Width: 1200,
            Height: 800,
            BarCount: 200,
            Background: IndicatorColor.FromUInt(0xFF181A20),
            Grid: IndicatorColor.FromUInt(0xFF2A2E39),
            AxisText: IndicatorColor.FromUInt(0xFF787B86),
            Bullish: IndicatorColor.FromUInt(0xFF00B050),
            Bearish: IndicatorColor.FromUInt(0xFFFF0000),
            Doji: IndicatorColor.FromUInt(0xFF808080),
            VolumeUp: IndicatorColor.FromUInt(0xFF4CAF50),
            VolumeDown: IndicatorColor.FromUInt(0xFFF44336),
            Indicators: new[]
            {
                new ChartStyleHashIndicatorEntry(
                    Id: "sma25",
                    Type: "SMA",
                    Panel: "Price",
                    Parameters: parameters,
                    ResolvedColors: new[] { IndicatorColor.FromUInt(0xFF1E90FF) })
            });
}
