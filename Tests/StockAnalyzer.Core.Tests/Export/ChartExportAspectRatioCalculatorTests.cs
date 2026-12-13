using System;
using System.Globalization;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public class ChartExportAspectRatioCalculatorTests
{
    [Theory]
    [InlineData(1000, ChartExportRatioBaseAxis.Width, "50", 1000, 500, false, "50")]
    [InlineData(500, ChartExportRatioBaseAxis.Height, "50", 1000, 500, false, "50")]
    [InlineData(1920, ChartExportRatioBaseAxis.Width, "56.25", 1920, 1080, false, "56.25")]
    [InlineData(1080, ChartExportRatioBaseAxis.Height, "56.25", 1920, 1080, false, "56.25")]
    [InlineData(1600, ChartExportRatioBaseAxis.Width, "75", 1600, 1200, false, "75")]
    [InlineData(1200, ChartExportRatioBaseAxis.Height, "75", 1600, 1200, false, "75")]
    [InlineData(1000, ChartExportRatioBaseAxis.Width, "10", 1000, 100, false, "10")]
    [InlineData(800, ChartExportRatioBaseAxis.Width, "1000", 800, 8000, false, "1000")]
    [InlineData(205, ChartExportRatioBaseAxis.Width, "50", 205, 103, false, "50.24")]
    public void ComputeFromAnchor_ReturnsExpectedDimensions(
        int anchorPx,
        ChartExportRatioBaseAxis axis,
        string ratioText,
        int expectedWidth,
        int expectedHeight,
        bool expectedClamped,
        string expectedEffectiveText)
    {
        decimal ratio = decimal.Parse(ratioText, CultureInfo.InvariantCulture);
        decimal expectedEffective = decimal.Parse(expectedEffectiveText, CultureInfo.InvariantCulture);

        var result = ChartExportAspectRatioCalculator.ComputeFromAnchor(
            anchorPx,
            axis,
            ratio,
            ChartImageExportLimits.MinCustomDimension,
            ChartImageExportLimits.MaxDimensionLimit);

        Assert.Equal(expectedWidth, result.WidthPx);
        Assert.Equal(expectedHeight, result.HeightPx);
        Assert.Equal(expectedClamped, result.WasClamped);
        Assert.Equal(expectedEffective, result.EffectiveRatioPer100);
    }

    [Fact]
    public void ComputeFromAnchor_ClampsDerivedSideToMaxAndSetsWasClamped_ThenClearsInBounds()
    {
        var clampedHigh = ChartExportAspectRatioCalculator.ComputeFromAnchor(
            5000,
            ChartExportRatioBaseAxis.Width,
            200m,
            100,
            8192);

        Assert.Equal(5000, clampedHigh.WidthPx);
        Assert.Equal(8192, clampedHigh.HeightPx);
        Assert.Equal(5000, clampedHigh.RawWidthPx);
        Assert.Equal(10000, clampedHigh.RawHeightPx);
        Assert.True(clampedHigh.WasClamped);
        Assert.Equal(163.84m, clampedHigh.EffectiveRatioPer100);

        var clampedLow = ChartExportAspectRatioCalculator.ComputeFromAnchor(
            500,
            ChartExportRatioBaseAxis.Width,
            10m,
            100,
            8192);

        Assert.Equal(500, clampedLow.WidthPx);
        Assert.Equal(100, clampedLow.HeightPx);
        Assert.Equal(500, clampedLow.RawWidthPx);
        Assert.Equal(50, clampedLow.RawHeightPx);
        Assert.True(clampedLow.WasClamped);
        Assert.Equal(20m, clampedLow.EffectiveRatioPer100);

        var valid = ChartExportAspectRatioCalculator.ComputeFromAnchor(
            2000,
            ChartExportRatioBaseAxis.Width,
            200m,
            100,
            8192);

        Assert.Equal(2000, valid.WidthPx);
        Assert.Equal(4000, valid.HeightPx);
        Assert.False(valid.WasClamped);
        Assert.Equal(200m, valid.EffectiveRatioPer100);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    [InlineData(9.99)]
    [InlineData(1000.01)]
    public void ComputeFromAnchor_OutOfRangeRatio_ThrowsArgumentOutOfRangeException(double invalidRatio)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChartExportAspectRatioCalculator.ComputeFromAnchor(
                1000,
                ChartExportRatioBaseAxis.Width,
                (decimal)invalidRatio,
                100,
                8192));
    }

    [Fact]
    public void ComputeFromAnchor_InvalidBoundsOrAnchor_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChartExportAspectRatioCalculator.ComputeFromAnchor(0, ChartExportRatioBaseAxis.Width, 50m, 100, 8192));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChartExportAspectRatioCalculator.ComputeFromAnchor(1000, ChartExportRatioBaseAxis.Width, 50m, 0, 8192));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChartExportAspectRatioCalculator.ComputeFromAnchor(1000, ChartExportRatioBaseAxis.Width, 50m, 500, 400));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChartExportAspectRatioCalculator.ComputeFromAnchor(1000, (ChartExportRatioBaseAxis)99, 50m, 100, 8192));
    }

    [Theory]
    [InlineData(5, 10)]
    [InlineData(1500, 1000)]
    [InlineData(56.254, 56.25)]
    [InlineData(56.255, 56.26)]
    public void SanitizeRatioPercent_ClampsAndRoundsAwayFromZero(double input, double expected)
    {
        Assert.Equal((decimal)expected, ChartExportAspectRatioCalculator.SanitizeRatioPercent((decimal)input));
    }

    [Fact]
    public void ComputeFromAnchor_LargeAnchorBeyondIntMaxDerived_DoesNotOverflow()
    {
        var result = ChartExportAspectRatioCalculator.ComputeFromAnchor(
            int.MaxValue,
            ChartExportRatioBaseAxis.Width,
            ChartImageExportLimits.MaxAspectRatioPercent,
            100,
            8192);

        Assert.Equal(int.MaxValue, result.WidthPx);
        Assert.Equal(8192, result.HeightPx);
        Assert.True(result.WasClamped);
        Assert.Equal((decimal)int.MaxValue * 10m, result.RawHeightPx);
    }
}
