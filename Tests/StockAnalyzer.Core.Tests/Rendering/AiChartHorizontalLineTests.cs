using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class AiChartHorizontalLineTests
{
    private static List<CandleData> Candles(int count, decimal basePrice = 100m)
    {
        var candles = new List<CandleData>(count);
        for (int i = 0; i < count; i++)
        {
            decimal open = basePrice + (i % 7);
            decimal close = open + (i % 2 == 0 ? 2m : -1m);
            decimal high = Math.Max(open, close) + 2m;
            decimal low = Math.Min(open, close) - 2m;
            candles.Add(new CandleData(new DateTime(2026, 1, 1).AddDays(i), open, high, low, close, 1000 + (i * 25)));
        }

        return candles;
    }

    private static ChartRenderProfile UserProfile()
    {
        var snapshot = new ChartAppearanceSnapshot(
            new GlobalChartSettings(),
            AppThemeMode.Light,
            ThemeColors.Light,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(),
            Array.Empty<string>());
        return ChartRenderProfile.CreateUserSettings(snapshot, preferredFontFamily: null, includeHeader: false);
    }

    [Fact]
    public void HorizontalLines_Omitted_IsBitIdenticalToLegacyRenderAndStyleHash()
    {
        List<CandleData> candles = Candles(40);
        var baselineReq = new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, IncludeVolume: true);
        var explicitNullReq = baselineReq with { HorizontalLines = null };
        var emptyReq = baselineReq with { HorizontalLines = Array.Empty<AiChartHorizontalLine>() };

        AiChartImageResult r0 = AiChartImageRenderer.Render(baselineReq);
        AiChartImageResult r1 = AiChartImageRenderer.Render(explicitNullReq);
        AiChartImageResult r2 = AiChartImageRenderer.Render(emptyReq);

        Assert.Null(r0.HorizontalLines);
        Assert.Equal(r0.Png, r1.Png);
        Assert.Equal(r0.Png, r2.Png);
        Assert.Null(ChartStyleHashBuilder.FormatHorizontalLinesForHash(null));
        Assert.Null(ChartStyleHashBuilder.FormatHorizontalLinesForHash(Array.Empty<AiChartHorizontalLine>()));
    }

    [Fact]
    public void HorizontalLines_InRange_SolidDashedDottedAndCustomColor_RenderAndReportPlacements()
    {
        List<CandleData> candles = Candles(40, basePrice: 100m);
        var lines = new AiChartHorizontalLine[]
        {
            new(102m, "Support", AiChartHorizontalLineStyle.Solid, "#2E7D32"),
            new(105m, "Pivot", AiChartHorizontalLineStyle.Dashed),
            new(108m, null, AiChartHorizontalLineStyle.Dotted, "#C62828")
        };

        var baseline = AiChartImageRenderer.Render(new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, IncludeVolume: false));
        var withLines = AiChartImageRenderer.Render(new AiChartImageRequest(
            candles, 640, 400, AiChartBackground.White, IncludeVolume: false, HorizontalLines: lines));

        Assert.NotNull(withLines.HorizontalLines);
        Assert.Equal(3, withLines.HorizontalLines!.Count);
        for (int i = 0; i < 3; i++)
        {
            AiChartHorizontalLinePlacement p = withLines.HorizontalLines[i];
            Assert.Equal(i, p.Index);
            Assert.Equal(lines[i].Price, p.Price);
            Assert.True(p.IsVisible);
            Assert.Null(p.ClipReason);
            Assert.InRange(p.YPx, withLines.Axes.PricePlotTopPx, withLines.Axes.PricePlotBottomPx);
        }

        Assert.False(baseline.Png.AsSpan().SequenceEqual(withLines.Png));
        using SKBitmap bmp = SKBitmap.Decode(withLines.Png);
        int row0 = AiChartPlotTransform.PixelOf(withLines.HorizontalLines[0].YPx);
        int xSample = (int)((withLines.Axes.PricePlotLeftPx + withLines.Axes.PricePlotRightPx) / 4.0);
        SKColor sampled = bmp.GetPixel(xSample, row0);
        Assert.Equal(new SKColor(0x2E, 0x7D, 0x32), sampled);
    }

    [Fact]
    public void HorizontalLines_OutOfRange_Hide_ReportsAboveMaxAndBelowMin()
    {
        List<CandleData> candles = Candles(40, basePrice: 100m);
        var lines = new AiChartHorizontalLine[]
        {
            new(500m, "High", OutOfRange: AiChartHorizontalLineOutOfRangeMode.Hide),
            new(10m, "Low", OutOfRange: AiChartHorizontalLineOutOfRangeMode.Hide)
        };

        var baseline = AiChartImageRenderer.Render(new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, IncludeVolume: false));
        var withHidden = AiChartImageRenderer.Render(new AiChartImageRequest(
            candles, 640, 400, AiChartBackground.White, IncludeVolume: false, HorizontalLines: lines));

        Assert.Equal(2, withHidden.HorizontalLines!.Count);
        Assert.False(withHidden.HorizontalLines[0].IsVisible);
        Assert.Equal("AboveMax", withHidden.HorizontalLines[0].ClipReason);
        Assert.False(withHidden.HorizontalLines[1].IsVisible);
        Assert.Equal("BelowMin", withHidden.HorizontalLines[1].ClipReason);
        Assert.Equal(baseline.Png, withHidden.Png);
    }

    [Fact]
    public void HorizontalLines_PinToEdge_ReversesDirectionOnInvertedAxis()
    {
        CandleData[] candles = Enumerable.Range(0, 20)
            .Select(i => new CandleData(new DateTime(2026, 1, 1).AddDays(i), 100m + i, 102m + i, 99m + i, 101m + i, 1000))
            .ToArray();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using ChartRenderProfile profile = UserProfile();
        var spec = ChartTypeRenderContract.Resolve(ChartType.Line, null, new GlobalChartSettings());
        using ChartTypeSeries typed = ChartTypeSeriesBuilder.Build(spec, candles, 0, candles.Length, budget);

        var lines = new AiChartHorizontalLine[]
        {
            new(500m, "Target", OutOfRange: AiChartHorizontalLineOutOfRangeMode.PinToEdge),
            new(10m, "Stop", OutOfRange: AiChartHorizontalLineOutOfRangeMode.PinToEdge)
        };
        var layout = new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.CloseLine, IncludeHeader: false);
        var req = new AiChartImageRequest(
            candles, 640, 400, AiChartBackground.White, IncludeVolume: false,
            LayoutOptions: layout, TypedSeries: typed, HorizontalLines: lines);

        AiChartImageResult linear = AiChartImageRenderer.RenderPresentation(req, profile, new(PriceScaleType.Linear));
        Assert.Equal("PinnedTop", linear.HorizontalLines![0].ClipReason);
        Assert.Equal("PinnedBottom", linear.HorizontalLines[1].ClipReason);
        Assert.True(linear.HorizontalLines[0].YPx < linear.HorizontalLines[1].YPx);

        AiChartImageResult inverted = AiChartImageRenderer.RenderPresentation(req, profile, new(PriceScaleType.Inverted));
        Assert.Equal("PinnedBottom", inverted.HorizontalLines![0].ClipReason);
        Assert.Equal("PinnedTop", inverted.HorizontalLines[1].ClipReason);
        Assert.True(inverted.HorizontalLines[0].YPx > inverted.HorizontalLines[1].YPx);
    }

    [Fact]
    public void HorizontalLines_ExpandRange_WidensLinearLogAndReverseWatchAfterXyBounds()
    {
        CandleData[] candles = Enumerable.Range(0, 30)
            .Select(i => new CandleData(new DateTime(2026, 1, 1).AddDays(i), 100m + (i % 5), 106m + (i % 5), 98m, 102m + (i % 5), 1000 + (i * 50)))
            .ToArray();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using ChartRenderProfile profile = UserProfile();

        // 1. Log scale expansion
        var lineSpec = ChartTypeRenderContract.Resolve(ChartType.Line, null, new GlobalChartSettings());
        using ChartTypeSeries lineSeries = ChartTypeSeriesBuilder.Build(lineSpec, candles, 0, candles.Length, budget);
        var expandLines = new AiChartHorizontalLine[]
        {
            new(250m, "HighTarget", OutOfRange: AiChartHorizontalLineOutOfRangeMode.ExpandRange),
            new(50m, "LowSupport", OutOfRange: AiChartHorizontalLineOutOfRangeMode.ExpandRange)
        };
        var logLayout = new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.CloseLine, IncludeHeader: false);
        AiChartImageResult logResult = AiChartImageRenderer.RenderPresentation(
            new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, IncludeVolume: false,
                LayoutOptions: logLayout, TypedSeries: lineSeries, HorizontalLines: expandLines),
            profile,
            new(PriceScaleType.Log));
        Assert.True(logResult.Axes.PriceMin <= 50m);
        Assert.True(logResult.Axes.PriceMax >= 250m);
        Assert.All(logResult.HorizontalLines!, h =>
        {
            Assert.True(h.IsVisible);
            Assert.Null(h.ClipReason);
        });

        // 2. ReverseWatch XYBounds post-override expansion
        var rwSpec = ChartTypeRenderContract.Resolve(ChartType.ReverseWatch, null, new GlobalChartSettings());
        using ChartTypeSeries rwSeries = ChartTypeSeriesBuilder.Build(rwSpec, candles, 0, candles.Length, budget);
        var rwLayout = new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.Candlestick, IncludeHeader: false);
        AiChartImageResult rwResult = AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, IncludeVolume: false,
                LayoutOptions: rwLayout, TypedSeries: rwSeries, HorizontalLines: expandLines),
            profile);
        Assert.True(rwResult.Axes.PriceMin < 50m);
        Assert.True(rwResult.Axes.PriceMax > 250m);
        Assert.All(rwResult.HorizontalLines!, h => Assert.True(h.IsVisible && h.ClipReason is null));
    }

    [Fact]
    public void HorizontalLines_InvalidCombinations_ThrowArgumentException()
    {
        CandleData[] candles = Candles(30).ToArray();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using ChartRenderProfile profile = UserProfile();
        var line = new AiChartHorizontalLine[] { new(100m, "Test") };
        var expandLine = new AiChartHorizontalLine[] { new(200m, "Expand", OutOfRange: AiChartHorizontalLineOutOfRangeMode.ExpandRange) };

        // seriesType == None
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, false,
                LayoutOptions: new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.None, IncludeHeader: false),
                HorizontalLines: line),
            profile));

        // Normalization != None
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, false,
                LayoutOptions: new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.CloseLine, Normalization: ChartNormalizationMode.Index100, IncludeHeader: false),
                HorizontalLines: line),
            profile));

        // PriceScaleType.Percent (direct request and RenderPresentation Line Percent)
        var lineSpec = ChartTypeRenderContract.Resolve(ChartType.Line, null, new GlobalChartSettings());
        using ChartTypeSeries typedLine = ChartTypeSeriesBuilder.Build(lineSpec, candles, 0, candles.Length, budget);
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.Render(
            new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, false,
                PriceScale: PriceScaleType.Percent, HorizontalLines: line),
            profile));
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderRawPercentLine(
            new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, false,
                TypedSeries: typedLine, HorizontalLines: line),
            profile,
            new(PriceScaleType.Percent)));

        // ManualBounds + ExpandRange
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderPresentation(
            new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, false,
                LayoutOptions: new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.CloseLine, IncludeHeader: false),
                TypedSeries: typedLine, HorizontalLines: expandLine),
            profile,
            new(PriceScaleType.Linear, ManualBounds: new(90m, 120m))));

        // Log + Non-positive price
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderPresentation(
            new AiChartImageRequest(candles, 640, 400, AiChartBackground.White, false,
                LayoutOptions: new AiChartLayoutOptions(SeriesType: AiChartPrimarySeriesType.CloseLine, IncludeHeader: false),
                TypedSeries: typedLine, HorizontalLines: new AiChartHorizontalLine[] { new(0m) }),
            profile,
            new(PriceScaleType.Log)));
    }

    [Fact]
    public void FormatHorizontalLinesForHash_NormalizesDecimalScaleAndColorCase()
    {
        var unnormalized = new AiChartHorizontalLine[]
        {
            new(100.00m, "Support", AiChartHorizontalLineStyle.Solid, "#2e7d32")
        };
        var normalized = new AiChartHorizontalLine[]
        {
            new(100m, "Support", AiChartHorizontalLineStyle.Solid, "#FF2E7D32")
        };

        string? h1 = ChartStyleHashBuilder.FormatHorizontalLinesForHash(unnormalized);
        string? h2 = ChartStyleHashBuilder.FormatHorizontalLinesForHash(normalized);

        Assert.NotNull(h1);
        Assert.Equal(h2, h1);
    }

    [Fact]
    public void AiChartHorizontalLineValidator_RejectsUndefinedEnumValuesConsistently()
    {
        var badStyle = new AiChartHorizontalLine(100m, "BadStyle", (AiChartHorizontalLineStyle)99);
        Assert.False(AiChartHorizontalLineValidator.ValidateLine(
            badStyle, 0, PriceScaleType.Linear, hasManualBounds: false, out string? styleErr, out string? styleProp));
        Assert.Equal("lineStyle", styleProp);
        Assert.Contains("lineStyle", styleErr, StringComparison.Ordinal);

        var badOor = new AiChartHorizontalLine(100m, "BadOor", OutOfRange: (AiChartHorizontalLineOutOfRangeMode)99);
        Assert.False(AiChartHorizontalLineValidator.ValidateLine(
            badOor, 0, PriceScaleType.Linear, hasManualBounds: false, out string? oorErr, out string? oorProp));
        Assert.Equal("outOfRange", oorProp);
        Assert.Contains("outOfRange", oorErr, StringComparison.Ordinal);
    }
}
