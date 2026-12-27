using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Utilities;
using Xunit;

namespace StockAnalyzer.Core.Tests.Analysis;

public class ArimaProjectionAnalysisTests
{
    private static List<CoreCandleData> WavyCandles(int count)
    {
        var candles = new List<CoreCandleData>(count);
        for (int i = 0; i < count; i++)
        {
            decimal open = 100m + (i % 7) * 1.5m + i * 0.3m;
            decimal close = open + ((i % 5) - 2) * 1.25m;
            decimal high = Math.Max(open, close) + 1m + (i % 4) * 0.5m;
            decimal low = Math.Min(open, close) - 1m - (i % 3) * 0.25m;
            candles.Add(new CoreCandleData(new DateTime(2020, 1, 1).AddDays(i), open, high, low, close, 1000));
        }

        return candles;
    }

    // A Heikin-Ashi source on the raw candles must equal the matching plain field of the converter's Heikin-Ashi candles
    // (Open/High/Low/Close need no previous close), for a window that starts at the first bar and for one that does not.
    [Theory]
    [InlineData(PriceType.HeikinAshiOpen, PriceType.Open, 0)]
    [InlineData(PriceType.HeikinAshiHigh, PriceType.High, 0)]
    [InlineData(PriceType.HeikinAshiLow, PriceType.Low, 0)]
    [InlineData(PriceType.HeikinAshiClose, PriceType.Close, 0)]
    [InlineData(PriceType.HeikinAshiOpen, PriceType.Open, 15)]
    [InlineData(PriceType.HeikinAshiHigh, PriceType.High, 15)]
    [InlineData(PriceType.HeikinAshiLow, PriceType.Low, 15)]
    [InlineData(PriceType.HeikinAshiClose, PriceType.Close, 15)]
    public void HeikinAshiSource_EqualsPlainFieldOfConvertedCandles(PriceType haSource, PriceType plainField, int startIndex)
    {
        var raw = WavyCandles(70);
        var converted = HeikinAshiConverter.Convert(raw);
        int endIndex = raw.Count - 1;

        var actual = ArimaProjectionAnalysis.CalculateProjection(raw, startIndex, endIndex, priceSource: haSource);
        var expected = ArimaProjectionAnalysis.CalculateProjection(converted, startIndex, endIndex, priceSource: plainField);

        Assert.NotEqual(ArimaProjectionResult.Empty, actual);
        Assert.Equal(expected.ProjectedPoints, actual.ProjectedPoints);
        Assert.Equal(expected.UpperBandPoints, actual.UpperBandPoints);
        Assert.Equal(expected.LowerBandPoints, actual.LowerBandPoints);
        Assert.Equal(expected.TargetPrice, actual.TargetPrice);
    }

    [Theory]
    [InlineData(PriceType.Close)]
    [InlineData(PriceType.Median)]
    [InlineData(PriceType.TrueHigh)]
    [InlineData(PriceType.TrueLow)]
    public void NonHeikinAshiSource_StillProjects(PriceType source)
    {
        var raw = WavyCandles(70);

        var result = ArimaProjectionAnalysis.CalculateProjection(raw, 10, raw.Count - 1, priceSource: source);

        Assert.NotEqual(ArimaProjectionResult.Empty, result);
        Assert.Equal(raw.Count - 1 - 10 + 1, result.SampleCount);
        Assert.NotEmpty(result.ProjectedPoints);
    }

    [Fact]
    public void AutoSelectOrder_ReportsSelectedOrder_WhileFalsePreservesFixedOrder()
    {
        var candles = WavyCandles(60);

        var fixedResult = ArimaProjectionAnalysis.CalculateProjection(candles, 0, 59, p: 1, d: 1, q: 1, autoSelectOrder: false);
        Assert.Equal(1, fixedResult.SelectedP);
        Assert.Equal(1, fixedResult.SelectedD);
        Assert.Equal(1, fixedResult.SelectedQ);

        var autoResult = ArimaProjectionAnalysis.CalculateProjection(candles, 0, 59, autoSelectOrder: true, maxAutoP: 3, maxAutoQ: 3);
        Assert.NotEqual(ArimaProjectionResult.Empty, autoResult);
        Assert.InRange(autoResult.SelectedP, 0, 3);
        Assert.InRange(autoResult.SelectedD, 0, 2);
        Assert.InRange(autoResult.SelectedQ, 0, 3);
        Assert.Equal(autoResult.SelectedP, autoResult.P);
        Assert.Equal(autoResult.SelectedD, autoResult.D);
        Assert.Equal(autoResult.SelectedQ, autoResult.Q);
    }

    [Fact]
    public void T10_SolvedAndFlatSubstitutionAreDifferentOutcomes()
    {
        var wavy = WavyCandles(80);
        var fit = ArimaProjectionAnalysis.CalculateProjection(wavy, 0, 79, p: 1, d: 0, q: 0);
        Assert.False(fit.FallbackUsed);
        Assert.True(fit.IsConverged);
        var flat = wavy.Select(c => new CoreCandleData(c.Timestamp, 100, 100, 100, 100, 1000)).ToList();
        var substitute = ArimaProjectionAnalysis.CalculateProjection(flat, 0, 79);
        Assert.True(substitute.FallbackUsed);
        Assert.False(substitute.IsConverged);
        Assert.NotEmpty(substitute.ProjectedPoints);
        var refused = ArimaProjectionAnalysis.CalculateProjection(flat, 0, 0);
        Assert.False(refused.FallbackUsed);
        Assert.False(refused.IsConverged);
    }

    [Fact]
    public void T10_CoreExactPopulationVarianceFlatnessOwnsTheSharedDiagnostic()
    {
        Assert.True(StockAnalyzer.Core.MathUtils.ArimaMath.IsFlatProjectionWindow(new[] { 1m, 1.000002m }));
        Assert.False(StockAnalyzer.Core.MathUtils.ArimaMath.IsFlatProjectionWindow(new[] { 1m, 1.000003m }));
        Assert.True(StockAnalyzer.Core.MathUtils.ArimaMath.IsFlatProjectionWindow(new[] { decimal.MaxValue, decimal.MaxValue }));
        Assert.False(StockAnalyzer.Core.MathUtils.ArimaMath.IsFlatProjectionWindow(new[] { decimal.MinValue, decimal.MaxValue }));
        Assert.False(StockAnalyzer.Core.MathUtils.ArimaMath.IsFlatProjectionWindow(Array.Empty<decimal>()));
    }
}
