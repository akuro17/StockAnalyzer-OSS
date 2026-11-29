using System.Text.Json;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Core.Tests.Models;

public class GlobalChartSettingsLeftMarginTests
{
    [Fact]
    public void LeftMargin_DefaultsToChartConstantsMarginLeft()
    {
        var settings = new GlobalChartSettings();
        Assert.Equal(ChartConstants.MarginLeft, settings.LeftMargin);
    }

    [Fact]
    public void DeserializingLegacyJsonWithoutLeftMargin_PreservesDefaultMargin()
    {
        const string legacyJson = """
            {
              "TopMargin": 5,
              "BottomMargin": 30,
              "RightMargin": 65
            }
            """;

        var loaded = JsonSerializer.Deserialize<GlobalChartSettings>(legacyJson);

        Assert.NotNull(loaded);
        Assert.Equal(ChartConstants.MarginLeft, loaded!.LeftMargin);
        Assert.Equal(5f, loaded.TopMargin);
        Assert.Equal(30f, loaded.BottomMargin);
        Assert.Equal(65f, loaded.RightMargin);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void Validate_NonFiniteMargins_RecoverToDefaults(float invalidValue)
    {
        var dirty = new GlobalChartSettings
        {
            TopMargin = invalidValue,
            BottomMargin = invalidValue,
            RightMargin = invalidValue,
            LeftMargin = invalidValue
        };

        var validated = dirty.Validate();

        Assert.Equal(ChartConstants.MarginTop, validated.TopMargin);
        Assert.Equal(ChartConstants.MarginBottom, validated.BottomMargin);
        Assert.Equal(ChartConstants.MarginRight, validated.RightMargin);
        Assert.Equal(ChartConstants.MarginLeft, validated.LeftMargin);
    }

    [Theory]
    [InlineData(-50f, 0f)]
    [InlineData(0f, 0f)]
    [InlineData(75f, 75f)]
    [InlineData(200f, 200f)]
    [InlineData(500f, 200f)]
    public void Validate_OutOfRangeMargins_ClampAcrossAllFourEdges(float input, float expected)
    {
        var dirty = new GlobalChartSettings
        {
            TopMargin = input,
            BottomMargin = input,
            RightMargin = input,
            LeftMargin = input
        };

        var validated = dirty.Validate();

        Assert.Equal(expected, validated.TopMargin);
        Assert.Equal(expected, validated.BottomMargin);
        Assert.Equal(expected, validated.RightMargin);
        Assert.Equal(expected, validated.LeftMargin);
    }
}
