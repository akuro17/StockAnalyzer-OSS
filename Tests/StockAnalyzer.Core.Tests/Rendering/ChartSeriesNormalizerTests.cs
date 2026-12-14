using System;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Rendering;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public class ChartSeriesNormalizerTests
{
    private static CandleData Candle(int dayOffset, decimal close)
        => new(new DateTime(2026, 1, 1).AddDays(dayOffset), close, close, close, close, 1000L);

    [Fact]
    public void Normalize_None_CopiesRawCloseValuesIncludingNonPositiveBase()
    {
        CandleData[] candles = [Candle(0, 0m), Candle(1, -5m), Candle(2, 12.5m)];
        decimal[] dest = new decimal[3];

        ChartNormalizationResult result = ChartSeriesNormalizer.Normalize(
            candles, dest, ChartNormalizationMode.None, minBarsToRender: 2, requestedBarCount: 3);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.WrittenCount);
        Assert.Equal(0m, result.BaseClose);
        Assert.Null(result.FailureCode);
        Assert.Null(result.WarningCode);
        Assert.Equal([0m, -5m, 12.5m], dest);
    }

    [Fact]
    public void Normalize_Index100_ComputesExactDecimalValues()
    {
        CandleData[] candles = [Candle(0, 200m), Candle(1, 250m), Candle(2, 150m)];
        decimal[] dest = new decimal[3];

        ChartNormalizationResult result = ChartSeriesNormalizer.Normalize(
            candles, dest, ChartNormalizationMode.Index100, minBarsToRender: 2, requestedBarCount: null);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.WrittenCount);
        Assert.Equal(200m, result.BaseClose);
        Assert.Null(result.FailureCode);
        Assert.Null(result.WarningCode);
        Assert.Equal([100m, 125m, 75m], dest);
    }

    [Fact]
    public void Normalize_PercentChange_ComputesExactDecimalValues()
    {
        CandleData[] candles = [Candle(0, 80m), Candle(1, 100m), Candle(2, 60m)];
        decimal[] dest = new decimal[3];

        ChartNormalizationResult result = ChartSeriesNormalizer.Normalize(
            candles, dest, ChartNormalizationMode.PercentChange, minBarsToRender: 2, requestedBarCount: 3);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.WrittenCount);
        Assert.Equal(80m, result.BaseClose);
        Assert.Null(result.WarningCode);
        Assert.Equal([0m, 25m, -25m], dest);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void Normalize_NonPositiveBaseClose_ReturnsInvalidBaseValue(decimal baseClose)
    {
        CandleData[] candles = [Candle(0, baseClose), Candle(1, 100m)];
        decimal[] dest = new decimal[2];

        ChartNormalizationResult result = ChartSeriesNormalizer.Normalize(
            candles, dest, ChartNormalizationMode.Index100, minBarsToRender: 2, requestedBarCount: null);

        Assert.False(result.IsSuccess);
        Assert.Equal(0, result.WrittenCount);
        Assert.Null(result.BaseClose);
        Assert.Equal(ChartSeriesNormalizer.InvalidBaseValueCode, result.FailureCode);
    }

    [Fact]
    public void Normalize_InsufficientBars_ReturnsFailureWithoutZeroFillingDestination()
    {
        CandleData[] candles = [Candle(0, 100m)];
        decimal[] dest = [999m, 888m];

        ChartNormalizationResult result = ChartSeriesNormalizer.Normalize(
            candles, dest, ChartNormalizationMode.Index100, minBarsToRender: 2, requestedBarCount: 60);

        Assert.False(result.IsSuccess);
        Assert.Equal(0, result.WrittenCount);
        Assert.Equal(ChartSeriesNormalizer.InsufficientBarsCode, result.FailureCode);
        Assert.Equal(999m, dest[0]);
        Assert.Equal(888m, dest[1]);
    }

    [Fact]
    public void Normalize_FewerThanRequestedBarsButAtLeastMin_SetsPartialWarning()
    {
        CandleData[] candles = [Candle(0, 100m), Candle(1, 110m)];
        decimal[] dest = new decimal[2];

        ChartNormalizationResult result = ChartSeriesNormalizer.Normalize(
            candles, dest, ChartNormalizationMode.Index100, minBarsToRender: 2, requestedBarCount: 60);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.WrittenCount);
        Assert.Equal(ChartSeriesNormalizer.InsufficientBarsPartialWarningCode, result.WarningCode);
        Assert.Equal([100m, 110m], dest);
    }

    [Fact]
    public void Normalize_LargeValuesAboveMulSafeThreshold_UsesDivisionFirstPathWithoutOverflow()
    {
        decimal hugeBase = decimal.MaxValue / 4m;
        decimal hugeClose = decimal.MaxValue / 2m;
        CandleData[] candles = [Candle(0, hugeBase), Candle(1, hugeClose)];
        decimal[] dest = new decimal[2];

        ChartNormalizationResult result = ChartSeriesNormalizer.Normalize(
            candles, dest, ChartNormalizationMode.Index100, minBarsToRender: 2, requestedBarCount: null);

        Assert.True(result.IsSuccess);
        Assert.Equal(100m, dest[0]);
        Assert.Equal(200m, dest[1]);
    }

    [Fact]
    public void Normalize_ArithmeticOverflow_ReturnsInvalidBaseValue()
    {
        CandleData[] candles = [Candle(0, 0.0000000000000000000000000001m), Candle(1, decimal.MaxValue)];
        decimal[] dest = new decimal[2];

        ChartNormalizationResult result = ChartSeriesNormalizer.Normalize(
            candles, dest, ChartNormalizationMode.PercentChange, minBarsToRender: 2, requestedBarCount: null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ChartSeriesNormalizer.InvalidBaseValueCode, result.FailureCode);
    }

    [Fact]
    public void Normalize_InvalidArguments_ThrowExpectedExceptions()
    {
        CandleData[] candles = [Candle(0, 100m), Candle(1, 110m)];
        decimal[] dest = new decimal[2];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChartSeriesNormalizer.Normalize(candles, dest, (ChartNormalizationMode)99, 2, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChartSeriesNormalizer.Normalize(candles, dest, ChartNormalizationMode.Index100, 1, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChartSeriesNormalizer.Normalize(candles, dest, ChartNormalizationMode.Index100, 2, 0));
        Assert.Throws<ArgumentException>(() =>
            ChartSeriesNormalizer.Normalize(candles, new decimal[1], ChartNormalizationMode.Index100, 2, null));
    }
}
