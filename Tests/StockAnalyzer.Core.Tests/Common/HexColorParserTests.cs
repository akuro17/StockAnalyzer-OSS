using System;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Rendering;
using Xunit;

namespace StockAnalyzer.Core.Tests.Common;

public class HexColorParserTests
{
    [Theory]
    [InlineData("#F0A", 255, 255, 0, 170)]
    [InlineData("#123456", 255, 18, 52, 86)]
    [InlineData("#80123456", 128, 18, 52, 86)]
    [InlineData("  #aAbBcC  ", 255, 170, 187, 204)]
    [InlineData("CornflowerBlue", 255, 100, 149, 237)]
    [InlineData("rebeccapurple", 255, 102, 51, 153)]
    public void TryParse_ValidInputs_ReturnsExpectedIndicatorColor(string input, byte a, byte r, byte g, byte b)
    {
        bool ok = HexColorParser.TryParse(input, out IndicatorColor color, out string error);

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
        Assert.Equal(IndicatorColor.FromArgb(a, r, g, b), color);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("transparent")]
    [InlineData("TRANSPARENT")]
    [InlineData("#00FFFFFF")]
    [InlineData("#1234")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#GGGGGG")]
    [InlineData("notacolor")]
    [InlineData("\u3000#FFFFFF")]
    [InlineData("#FFFFFF\u00A0")]
    public void TryParse_InvalidOrTransparentInputs_ReturnsFalse(string? input)
    {
        bool ok = HexColorParser.TryParse(input, out IndicatorColor color, out string error);

        Assert.False(ok);
        Assert.Equal(default, color);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void TryParse_InputAtMaxLength_SucceedsAndOverMaxLength_Fails()
    {
        string exactMax = new string(' ', HexColorParser.MaxInputLength - 7) + "#112233";
        string overMax = new string(' ', HexColorParser.MaxInputLength - 6) + "#112233";

        Assert.Equal(HexColorParser.MaxInputLength, exactMax.Length);
        Assert.Equal(HexColorParser.MaxInputLength + 1, overMax.Length);

        Assert.True(HexColorParser.TryParse(exactMax, out IndicatorColor parsed, out _));
        Assert.Equal(IndicatorColor.FromArgb(0xFF, 0x11, 0x22, 0x33), parsed);

        Assert.False(HexColorParser.TryParse(overMax, out _, out string error));
        Assert.Contains("maximum length", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryParse_SpanOverload_MatchesStringOverload()
    {
        ReadOnlySpan<char> span = "#FF102030".AsSpan();
        bool ok = HexColorParser.TryParse(span, out IndicatorColor color, out string error);

        Assert.True(ok);
        Assert.Equal(string.Empty, error);
        Assert.Equal(IndicatorColor.FromArgb(0xFF, 0x10, 0x20, 0x30), color);
    }

    [Fact]
    public void ChartColorParser_ForwardsToHexColorParser()
    {
        Assert.Equal(HexColorParser.MaxInputLength, ChartColorParser.MaxInputLength);

        bool directOk = HexColorParser.TryParse("#40224466", out IndicatorColor directColor, out string directError);
        bool wrapperOk = ChartColorParser.TryParse("#40224466", out IndicatorColor wrapperColor, out string wrapperError);

        Assert.Equal(directOk, wrapperOk);
        Assert.Equal(directColor, wrapperColor);
        Assert.Equal(directError, wrapperError);

        bool spanOk = ChartColorParser.TryParse("crimson".AsSpan(), out IndicatorColor spanColor, out string spanError);
        Assert.True(spanOk);
        Assert.Equal(string.Empty, spanError);
        Assert.Equal(IndicatorColor.FromArgb(255, 220, 20, 60), spanColor);
    }
}
