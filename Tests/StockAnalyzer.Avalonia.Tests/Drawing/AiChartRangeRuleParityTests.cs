using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Rendering;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

/// <summary>
/// Plan 15, remediation M-2: the value ranges of the frozen AI image panels (Core <see cref="AiChartPriceRange"/>) follow the application's geometry.
/// Price ranges use separate exact expectations for <see cref="ChartDataSnapshot"/> and the frozen image, because decimal operation order can round
/// the final digit differently without changing the padding rule. The chart and image padding constants are both pinned to 10 pixels (owner decision E-1 = P-B).
/// The oscillator ranges are still compared directly against <see cref="PanelValueRangeCalculator"/> on the same series.
/// </summary>
public sealed class AiChartRangeRuleParityTests
{
    private const int PanelHeight = 240;

    /// <summary>What a failure of a padding test means: the style AiRecognitionV1 is frozen, so the way out is a decision, not a number change.</summary>
    private const string PaddingChangedMessage =
        "The padding above and below the price range changed. AiRecognitionV1 is a frozen style that follows the chart's geometry as it was defined: do not change one value to make this test pass. "
        + "Either keep AiRecognitionV1 frozen and separate this test from the chart's constant, or give the image a new style name, and ask the owner first.";

    [Fact]
    public void TheChartPaddingAndTheImagePaddingAreTheSameTenPixels()
    {
        Assert.True(ChartDataCoordinator.StandardPricePaddingPx == 10m, $"Chart padding is {ChartDataCoordinator.StandardPricePaddingPx}. {PaddingChangedMessage}");
        Assert.True(AiChartImageStyle.PricePaddingPx == 10, $"Image padding is {AiChartImageStyle.PricePaddingPx}. {PaddingChangedMessage}");
        Assert.Equal(ChartDataCoordinator.StandardPricePaddingPx, (decimal)AiChartImageStyle.PricePaddingPx);
    }
    private static readonly DateTime FirstDay = new(2025, 1, 6);

    private static (List<CandleData> Core, List<CoreCandleData> App) Bars(params (decimal Low, decimal High)[] ranges)
    {
        var core = new List<CandleData>();
        var app = new List<CoreCandleData>();
        for (int i = 0; i < ranges.Length; i++)
        {
            (decimal low, decimal high) = ranges[i];
            decimal open = low + ((high - low) / 4m);
            decimal close = high - ((high - low) / 4m);
            core.Add(new CandleData(FirstDay.AddDays(i), open, high, low, close, 1000 + i));
            app.Add(new CoreCandleData(FirstDay.AddDays(i), open, high, low, close, 1000 + i));
        }

        return (core, app);
    }

    private static (decimal Min, decimal Max) ApplicationPriceRange(List<CoreCandleData> bars, decimal?[]? overlay)
    {
        var settings = new List<CoreIndicatorSettings>();
        var results = new Dictionary<string, IIndicatorResult>();
        if (overlay is not null)
        {
            var setting = new CoreIndicatorSettings { Id = "ov", TypeEnum = IndicatorType.SMA, IsOverlay = true, IsEnabled = true };
            settings.Add(setting);
            results[setting.Id] = IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>> { { "Main", overlay } });
        }

        var snapshot = new ChartDataSnapshot(
            candles: bars,
            indicatorResults: results,
            indicatorSettings: settings,
            startIndex: 0,
            count: bars.Count,
            paddingTopPx: ChartDataCoordinator.StandardPricePaddingPx,
            paddingBottomPx: ChartDataCoordinator.StandardPricePaddingPx,
            chartHeightPx: PanelHeight);
        return (snapshot.MinPrice, snapshot.MaxPrice);
    }

    private static IEnumerable<(
        string Name, (decimal Low, decimal High)[] Ranges, decimal?[]? Overlay,
        (decimal Min, decimal Max) Desktop, (decimal Min, decimal Max) FrozenImage)> PriceCases()
    {
        (decimal Low, decimal High)[] candleRanges = [(95m, 105m), (97m, 112m), (90m, 108m), (99m, 120m)];
        // Image ranges are frozen golden literals. Desktop literals pin its own 10-pixel geometry
        // without demanding that a different decimal operation order produce the same final digit.
        yield return ("candles only", candleRanges, null, (88.75m, 121.25m), (88.75m, 121.25m));
        yield return ("an overlay above and below the candles widens both sides", candleRanges, [80m, 100m, 130m, 101m],
            (77.916666666666666666666666667m, 132.08333333333333333333333333m),
            (77.916666666666666666666666666m, 132.08333333333333333333333333m));
        yield return ("warm-up gaps of an overlay count for nothing", candleRanges, [null, null, 100m, 101m],
            (88.75m, 121.25m), (88.75m, 121.25m));
        yield return ("an overlay inside the candles changes nothing", candleRanges, [100m, 100m, 100m, 100m],
            (88.75m, 121.25m), (88.75m, 121.25m));
        yield return ("flat candles", [(50m, 50m), (50m, 50m), (50m, 50m)], null,
            (49.958333333333333333333333333m, 50.041666666666666666666666667m),
            (49.958333333333333333333333334m, 50.041666666666666666666666666m));
        yield return ("a single bar", [(0.0003m, 0.0009m)], null, (0.000275m, 0.000925m), (0.000275m, 0.000925m));
    }

    public static IEnumerable<object?[]> DesktopPriceCases()
        => PriceCases().Select(c => new object?[] { c.Name, c.Ranges, c.Overlay, c.Desktop.Min, c.Desktop.Max });

    public static IEnumerable<object?[]> FrozenImagePriceCases()
        => PriceCases().Select(c => new object?[] { c.Name, c.Ranges, c.Overlay, c.FrozenImage.Min, c.FrozenImage.Max });

    [Theory]
    [MemberData(nameof(DesktopPriceCases))]
    public void TheDesktopPricePanelKeepsItsTenPixelGeometry(
        string name, (decimal Low, decimal High)[] ranges, decimal?[]? overlay, decimal expectedMin, decimal expectedMax)
    {
        (_, List<CoreCandleData> appBars) = Bars(ranges);
        (decimal actualMin, decimal actualMax) = ApplicationPriceRange(appBars, overlay);
        Assert.True(actualMin == expectedMin && actualMax == expectedMax,
            $"{name}: desktop expected {expectedMin}..{expectedMax}, got {actualMin}..{actualMax}.");
    }

    [Theory]
    [MemberData(nameof(FrozenImagePriceCases))]
    public void TheFrozenAiRecognitionV1PricePanelMatchesItsGoldenRange(
        string name, (decimal Low, decimal High)[] ranges, decimal?[]? overlay, decimal expectedMin, decimal expectedMax)
    {
        (List<CandleData> coreBars, _) = Bars(ranges);
        (decimal actualMin, decimal actualMax) = AiChartPriceRange.Compute(
            coreBars, overlay is null ? null : new IReadOnlyList<decimal?>[] { overlay }, PanelHeight);
        Assert.True(actualMin == expectedMin && actualMax == expectedMax,
            $"{name}: frozen AiRecognitionV1 expected {expectedMin}..{expectedMax}, got {actualMin}..{actualMax}.");
    }

    private static (decimal Min, decimal Max) ApplicationOscillatorRange(decimal?[] values, decimal? fixedMin, decimal? fixedMax, bool zeroBaseline)
    {
        var setting = new CoreIndicatorSettings
        {
            Id = "osc",
            TypeEnum = IndicatorType.RSI,
            IsOverlay = false,
            IsEnabled = true,
            MinValue = fixedMin,
            MaxValue = fixedMax,
            IncludeZeroBaseline = zeroBaseline,
        };
        var results = new Dictionary<string, IIndicatorResult>
        {
            [setting.Id] = IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>> { { "Main", values } }),
        };
        (_, List<CoreCandleData> bars) = Bars(values.Select(_ => (95m, 105m)).ToArray());
        var snapshot = new ChartDataSnapshot(candles: bars, indicatorResults: results, indicatorSettings: new[] { setting }, startIndex: 0, count: bars.Count);
        return PanelValueRangeCalculator.Calculate(snapshot, setting);
    }

    public static IEnumerable<object?[]> OscillatorCases()
    {
        yield return new object?[] { "spread values", new decimal?[] { 20m, 55m, 80m, 35m }, null, null, false };
        yield return new object?[] { "warm-up gaps", new decimal?[] { null, null, 40m, 60m }, null, null, false };
        yield return new object?[] { "a successful result without any value", new decimal?[] { null, null, null }, null, null, false };
        yield return new object?[] { "a successful result without any value, zero baseline asked", new decimal?[] { null, null, null }, null, null, true };
        yield return new object?[] { "all positive, zero baseline asked", new decimal?[] { 10m, 20m, 30m }, null, null, true };
        yield return new object?[] { "all negative, zero baseline asked", new decimal?[] { -30m, -20m, -10m }, null, null, true };
        yield return new object?[] { "around zero, zero baseline asked", new decimal?[] { -0.2m, 0m, 0.15m, 0.2m }, null, null, true };
        yield return new object?[] { "flat non-zero", new decimal?[] { 5m, 5m, 5m }, null, null, false };
        yield return new object?[] { "flat zero", new decimal?[] { 0m, 0m, 0m }, null, null, false };
        yield return new object?[] { "a fixed range wins over the values", new decimal?[] { 20m, 55m, 80m }, 0m, 100m, false };
    }

    [Theory]
    [MemberData(nameof(OscillatorCases))]
    public void TheOscillatorPanelRangeEqualsTheRangeTheChartComputesForTheSameSeries(string name, decimal?[] values, decimal? fixedMin, decimal? fixedMax, bool zeroBaseline)
    {
        (decimal appMin, decimal appMax) = ApplicationOscillatorRange(values, fixedMin, fixedMax, zeroBaseline);
        (decimal imageMin, decimal imageMax) = AiChartPriceRange.ComputeOscillator(new IReadOnlyList<decimal?>[] { values }, fixedMin, fixedMax, zeroBaseline);

        Assert.True(appMin == imageMin && appMax == imageMax, $"{name}: chart {appMin}..{appMax}, image {imageMin}..{imageMax}");
    }

    // The names are pinned by value: the two sets are what the user sees (the data window and the chart information line leave out the four directional series and show the
    // GranvilleLaw "Signals"; the panel scale, the price scale and the AI image treat all five as signals). PanelValueRangeCalculator.IsSignalSeries delegates to the Core set.
    [Theory]
    [InlineData("BullishSignals", true, true)]
    [InlineData("BearishSignals", true, true)]
    [InlineData("BuySignals", true, true)]
    [InlineData("SellSignals", true, true)]
    [InlineData("Signals", false, true)]
    [InlineData("Main", false, false)]
    [InlineData("Upper", false, false)]
    [InlineData("SignalLine", false, false)]
    [InlineData("signals", false, false)]
    [InlineData("", false, false)]
    public void TheSignalSeriesNamesAreTheTwoSetsTheUserSees(string seriesName, bool directional, bool signal)
    {
        Assert.Equal(directional, IndicatorSeriesNames.IsDirectionalSignalSeries(seriesName));
        Assert.Equal(signal, IndicatorSeriesNames.IsSignalSeries(seriesName));
        Assert.Equal(signal, PanelValueRangeCalculator.IsSignalSeries(seriesName));
    }
}
