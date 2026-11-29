using System;
using System.Collections.Generic;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart.Renderers;

public class CrosshairRendererTests
{
    private static readonly DateTime BaseDate = new(2026, 3, 2); // Monday

    private static IReadOnlyList<CoreCandleData> BuildCandles(int count, bool intraday = false)
    {
        var list = new List<CoreCandleData>(count);
        for (int i = 0; i < count; i++)
        {
            var ts = intraday ? BaseDate.AddHours(i) : BaseDate.AddDays(i);
            decimal close = 100m + i * 2m;
            list.Add(new CoreCandleData(ts, close - 1m, close + 2m, close - 2m, close, 1000 + i));
        }
        return list;
    }

    private static CandlestickRenderConfig CreateConfig(
        ICoordinateTransform transform,
        ChartType chartType = ChartType.Candlestick,
        bool crosshairLabelVisible = true)
    {
        var themeManager = new FakeThemeManager();
        return new CandlestickRenderConfig(
            ThemeManager: themeManager,
            ChartType: chartType,
            CurrentPrice: 110.0,
            BullishColor: new IndicatorColor(255, 0, 200, 0),
            BearishColor: new IndicatorColor(255, 200, 0, 0),
            NeutralColor: new IndicatorColor(255, 128, 128, 128),
            ReversalLabelColor: new NamedColor("Green", "#00C800"),
            PriceLabelColor: new NamedColor("Red", "#C80000"),
            VisibleStartIndex: 0,
            VisibleCandleCount: 10,
            Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false,
            ShowGhostProjections: false,
            GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: true,
            RenderScaling: 1.0,
            IsSubWindowVisible: true,
            InvertOscillator: false,
            DefaultDrawingThickness: 1.0,
            CrosshairLabelVisible: crosshairLabelVisible,
            MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null,
            MultiWaveBearishColor: null);
    }

    private static bool HasNonBackgroundPixel(SKBitmap bitmap, SKRectI region, SKColor background)
    {
        int left = Math.Clamp(region.Left, 0, bitmap.Width - 1);
        int right = Math.Clamp(region.Right, 0, bitmap.Width);
        int top = Math.Clamp(region.Top, 0, bitmap.Height - 1);
        int bottom = Math.Clamp(region.Bottom, 0, bitmap.Height);

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                if (bitmap.GetPixel(x, y) != background)
                {
                    return true;
                }
            }
        }
        return false;
    }

    [Fact]
    public void ResolveDateAt_TimeSeriesBoundaries_SnapsSingleLeftRightAndFutureSpace()
    {
        var single = BuildCandles(1);
        var singleTransform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, 500, 300);
        singleTransform.UpdateCanvasSize(500, 300, 0, 0, 500, 300);
        singleTransform.SetTimeMap(new[] { single[0].Timestamp });
        singleTransform.SetTimeRange(single[0].Timestamp.AddDays(-2), single[0].Timestamp.AddDays(5));
        singleTransform.SetPriceRange(90m, 110m);
        var singleSnapshot = new ChartDataSnapshot(single);

        Assert.Equal(single[0].Timestamp, CrosshairDateResolver.ResolveDateAt(singleSnapshot, ChartType.Candlestick, singleTransform, 0));
        Assert.Equal(single[0].Timestamp, CrosshairDateResolver.ResolveDateAt(singleSnapshot, ChartType.Candlestick, singleTransform, 250));
        Assert.Equal(single[0].Timestamp, CrosshairDateResolver.ResolveDateAt(singleSnapshot, ChartType.Candlestick, singleTransform, 500));

        var multi = BuildCandles(5);
        var multiTransform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, 500, 300);
        var timeMap = new DateTime[multi.Count];
        for (int i = 0; i < multi.Count; i++) timeMap[i] = multi[i].Timestamp;
        multiTransform.UpdateCanvasSize(500, 300, 0, 0, 500, 300);
        multiTransform.SetTimeMap(timeMap);
        // GaplessTime starts at first candle and includes future projection space after last candle;
        // localX = 0 lies left of AxisPaddingX so ScreenToChart yields < multi[0].Timestamp.
        multiTransform.SetTimeRange(multi[0].Timestamp, multi[^1].Timestamp.AddDays(4));
        multiTransform.SetPriceRange(90m, 120m);
        var multiSnapshot = new ChartDataSnapshot(multi);

        // Left of first bar clamps to first candle
        Assert.Equal(multi[0].Timestamp, CrosshairDateResolver.ResolveDateAt(multiSnapshot, ChartType.Candlestick, multiTransform, 0));
        // Right of last bar (future space) clamps to last candle
        Assert.Equal(multi[^1].Timestamp, CrosshairDateResolver.ResolveDateAt(multiSnapshot, ChartType.Candlestick, multiTransform, 495));

        // Linear Time axis with explicit space before first bar also clamps to first/last candles
        var timeTransform = new GenericCoordinateTransform(ChartAxisMode.Time, 500, 300);
        timeTransform.UpdateCanvasSize(500, 300, 0, 0, 500, 300);
        timeTransform.SetTimeRange(multi[0].Timestamp.AddDays(-2), multi[^1].Timestamp.AddDays(4));
        timeTransform.SetPriceRange(90m, 120m);
        Assert.Equal(multi[0].Timestamp, CrosshairDateResolver.ResolveDateAt(multiSnapshot, ChartType.Candlestick, timeTransform, 0));
        Assert.Equal(multi[^1].Timestamp, CrosshairDateResolver.ResolveDateAt(multiSnapshot, ChartType.Candlestick, timeTransform, 495));
    }

    [Theory]
    [InlineData(ChartType.Renko)]
    [InlineData(ChartType.PointAndFigure)]
    [InlineData(ChartType.Kagi)]
    [InlineData(ChartType.ThreeLineBreak)]
    public void ResolveDateAt_IndexCharts_MatchesCoordinatorAndDataWindowFormat(ChartType chartType)
    {
        var vm = new ChartViewModel
        {
            Candles = SwingingCandles.Create(),
            EffectiveRenkoBrickSize = 1m,
            EffectivePnfBoxSize = 1m,
            EffectiveKagiReversalAmount = 2m,
            KagiReversalAmount = 2m,
            ChartType = chartType
        };
        var coordinator = new ChartDataCoordinator();
        var bounds = new Rect(0, 0, 900, 500);
        coordinator.UpdateSnapshot(vm, bounds, suppressMessages: true);

        var snapshot = coordinator.CurrentSnapshot;
        Assert.True(snapshot.Candles.Count > 0);

        double probeX = coordinator.Transform.ViewportWidth * 0.45;
        int coordIdx = coordinator.GetCandleIndexAt(probeX, bounds);
        DateTime? resolved = CrosshairDateResolver.ResolveDateAt(snapshot, chartType, coordinator.Transform, probeX);

        Assert.True(coordIdx >= 0);
        Assert.NotNull(resolved);
        Assert.Equal(snapshot.Candles[coordIdx].Timestamp, resolved!.Value);
        Assert.Equal(
            DisplayFormat.Timestamp(snapshot.Candles[coordIdx].Timestamp),
            DisplayFormat.Timestamp(resolved.Value));
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Inverted)]
    public void Render_MainChartPriceAndBottomDate_RoundTripsTransformOrigin(PriceScaleType priceScale)
    {
        var candles = BuildCandles(10);
        var bounds = new Rect(0, 0, 800, 450);
        var chartArea = new Rect(10, 0, 725, 420);
        var snapshot = new ChartDataSnapshot(candles, paddingTopPx: 0m, paddingBottomPx: 0m, chartHeightPx: (decimal)chartArea.Height, priceScale: priceScale);

        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, bounds.Width, bounds.Height);
        transform.PriceScale = priceScale;
        transform.UpdateCanvasSize(bounds.Width, bounds.Height, chartArea.X, chartArea.Y, chartArea.Width, chartArea.Height);
        var timeMap = new DateTime[candles.Count];
        for (int i = 0; i < candles.Count; i++) timeMap[i] = candles[i].Timestamp;
        transform.SetTimeMap(timeMap);
        transform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);

        // Verify ChartToScreen -> ScreenToChart round-trip using chartArea-local origin (0, 0)
        decimal targetPrice = (snapshot.MinPrice + snapshot.MaxPrice) / 2m;
        double localY = transform.ChartToScreen(new ChartPoint(DateTime.MinValue, targetPrice)).Y;
        double controlY = chartArea.Top + localY;
        decimal roundTrip = transform.ScreenToChart(new global::Avalonia.Point(0, controlY - chartArea.Top)).Price;
        Assert.InRange(Math.Abs(roundTrip - targetPrice), 0m, 0.01m);

        double localX = transform.ChartToScreen(new ChartPoint(candles[4].Timestamp, 0)).X;
        double controlX = chartArea.Left + localX;

        using var renderer = new CrosshairRenderer();
        using var bitmap = new SKBitmap((int)bounds.Width, (int)bounds.Height);
        using var canvas = new SKCanvas(bitmap);
        var bg = ThemeColors.Dark.ChartBackground.ToSkColor();
        canvas.Clear(bg);

        var config = CreateConfig(transform, ChartType.Candlestick, crosshairLabelVisible: true);
        renderer.Render(canvas, chartArea, default, new global::Avalonia.Point(controlX, controlY), snapshot, bounds, config, (float)chartArea.Bottom);

        // Bottom X-axis region should receive the date badge
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI((int)chartArea.Left, (int)chartArea.Bottom + 1, (int)chartArea.Right, (int)bounds.Bottom), bg));
        // Right Y-axis region should receive the price badge
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI((int)chartArea.Right + 1, (int)chartArea.Top, (int)bounds.Right, (int)chartArea.Bottom), bg));
    }

    [Fact]
    public void Render_WhenCrosshairLabelDisabled_DrawsOnlyLinesAndNoMarginBadges()
    {
        var candles = BuildCandles(10);
        var bounds = new Rect(0, 0, 800, 450);
        var chartArea = new Rect(10, 0, 725, 420);
        var snapshot = new ChartDataSnapshot(candles);
        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, bounds.Width, bounds.Height);
        transform.UpdateCanvasSize(bounds.Width, bounds.Height, chartArea.X, chartArea.Y, chartArea.Width, chartArea.Height);
        transform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);

        using var renderer = new CrosshairRenderer();
        using var bitmap = new SKBitmap((int)bounds.Width, (int)bounds.Height);
        using var canvas = new SKCanvas(bitmap);
        var bg = ThemeColors.Dark.ChartBackground.ToSkColor();
        canvas.Clear(bg);

        var config = CreateConfig(transform, ChartType.Candlestick, crosshairLabelVisible: false);
        renderer.Render(canvas, chartArea, default, new global::Avalonia.Point(300, 200), snapshot, bounds, config, (float)chartArea.Bottom);

        Assert.False(HasNonBackgroundPixel(bitmap, new SKRectI(0, (int)chartArea.Bottom + 1, (int)bounds.Right, (int)bounds.Bottom), bg));
        Assert.False(HasNonBackgroundPixel(bitmap, new SKRectI((int)chartArea.Right + 1, 0, (int)bounds.Right, (int)bounds.Bottom), bg));
    }

    [Fact]
    public void Render_WhenBottomMarginIsZero_ClampsDateBadgeInsideControlBounds()
    {
        var candles = BuildCandles(8);
        var bounds = new Rect(0, 0, 800, 400);
        var chartArea = new Rect(10, 0, 725, 400);
        var snapshot = new ChartDataSnapshot(candles);
        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, bounds.Width, bounds.Height);
        transform.UpdateCanvasSize(bounds.Width, bounds.Height, chartArea.X, chartArea.Y, chartArea.Width, chartArea.Height);
        transform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);

        using var renderer = new CrosshairRenderer();
        using var bitmap = new SKBitmap((int)bounds.Width, (int)bounds.Height);
        using var canvas = new SKCanvas(bitmap);
        var bg = ThemeColors.Dark.ChartBackground.ToSkColor();
        canvas.Clear(bg);

        var config = CreateConfig(transform);
        renderer.Render(canvas, chartArea, default, new global::Avalonia.Point(250, 150), snapshot, bounds, config, (float)chartArea.Bottom);

        // Badge must be clamped above bottom edge inside controlBounds
        int labelTopMin = (int)bounds.Height - (int)ChartTheme.CrosshairLabelHeight - 2;
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI(150, labelTopMin, 350, (int)bounds.Height), bg));
    }

    [Fact]
    public void RenderPanel_UsesPanelRangeNotMainTransform()
    {
        // Main chart transform has price range [1000, 2000], while panel has [0, 100].
        var mainTransform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 500);
        mainTransform.UpdateCanvasSize(800, 500, 10, 0, 725, 350);
        mainTransform.SetPriceRange(1000m, 2000m);

        var panelYTransform = new GenericCoordinateTransform(ChartAxisMode.Time, 725, 100);
        panelYTransform.UpdateCanvasSize(725, 100, 0, 0, 725, 100);
        panelYTransform.SetPriceRange(0m, 100m);
        var subTransform = new SubWindowCoordinateTransform(mainTransform, panelYTransform);

        var panelArea = new Rect(10, 360, 725, 100);
        var config = CreateConfig(mainTransform);

        using var renderer = new CrosshairRenderer();
        using var bitmapA = new SKBitmap(800, 500);
        using var canvasA = new SKCanvas(bitmapA);
        canvasA.Clear(ThemeColors.Dark.ChartBackground.ToSkColor());
        renderer.RenderPanel(canvasA, panelArea, new global::Avalonia.Point(200, 410), 0m, 100m, "RSI", config, subTransform);

        // Now change mainTransform to [50000, 60000] and render again: panel bitmap must be pixel-identical!
        mainTransform.SetPriceRange(50000m, 60000m);
        using var bitmapB = new SKBitmap(800, 500);
        using var canvasB = new SKCanvas(bitmapB);
        canvasB.Clear(ThemeColors.Dark.ChartBackground.ToSkColor());
        renderer.RenderPanel(canvasB, panelArea, new global::Avalonia.Point(200, 410), 0m, 100m, "RSI", config, subTransform);

        Assert.Equal(bitmapA.Bytes, bitmapB.Bytes);
    }

    [Fact]
    public void Render_SwitchesBetweenReverseWatchAndTimeAndIndexCharts_WithoutStaleCacheOrCrash()
    {
        var candles = BuildCandles(10);
        var bounds = new Rect(0, 0, 800, 450);
        var chartArea = new Rect(10, 0, 725, 420);
        var snapshot = new ChartDataSnapshot(candles);

        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, bounds.Width, bounds.Height);
        transform.UpdateCanvasSize(bounds.Width, bounds.Height, chartArea.X, chartArea.Y, chartArea.Width, chartArea.Height);
        transform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);

        var rwData = new ReverseWatchCurveData
        {
            StockCode = "TEST",
            Period = 25,
            Points = new List<ReverseWatchCurvePoint>
            {
                new()
                {
                    Date = candles[0].Timestamp,
                    PriceAverage = 100m,
                    VolumeAverage = 1000m,
                    Open = 99m,
                    High = 101m,
                    Low = 99m,
                    Close = 100m,
                    Volume = 1000m,
                    Index = 0,
                    Phase = ReverseWatchPhase.Phase1
                },
                new()
                {
                    Date = candles[1].Timestamp,
                    PriceAverage = 105m,
                    VolumeAverage = 2000m,
                    Open = 100m,
                    High = 106m,
                    Low = 100m,
                    Close = 105m,
                    Volume = 2000m,
                    Index = 1,
                    Phase = ReverseWatchPhase.Phase2
                }
            },
            Bounds = new ReverseWatchCurveBounds
            {
                MinPrice = 100m,
                MaxPrice = 105m,
                MinVolume = 1000m,
                MaxVolume = 2000m
            }
        };

        using var renderer = new CrosshairRenderer();
        using var bitmap = new SKBitmap((int)bounds.Width, (int)bounds.Height);
        using var canvas = new SKCanvas(bitmap);
        var bg = ThemeColors.Dark.ChartBackground.ToSkColor();

        // 1. Candlestick
        canvas.Clear(bg);
        renderer.Render(canvas, chartArea, default, new global::Avalonia.Point(250, 200), snapshot, bounds, CreateConfig(transform, ChartType.Candlestick), (float)chartArea.Bottom);
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI(150, (int)chartArea.Bottom + 1, 350, (int)bounds.Bottom), bg));

        // 2. ReverseWatch (volume X-axis preserved)
        canvas.Clear(bg);
        renderer.RenderReverseWatch(canvas, chartArea, new global::Avalonia.Point(250, 200), rwData, CreateConfig(transform, ChartType.ReverseWatch), bounds);
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI(150, (int)chartArea.Bottom + 1, 350, (int)bounds.Bottom), bg));

        // 3. Index chart (Renko)
        var indexTransform = new GenericCoordinateTransform(ChartAxisMode.Index, bounds.Width, bounds.Height);
        indexTransform.UpdateCanvasSize(bounds.Width, bounds.Height, chartArea.X, chartArea.Y, chartArea.Width, chartArea.Height);
        indexTransform.SetIndexRange(-0.5, 9.5);
        indexTransform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);

        canvas.Clear(bg);
        renderer.Render(canvas, chartArea, default, new global::Avalonia.Point(250, 200), snapshot, bounds, CreateConfig(indexTransform, ChartType.Renko), (float)chartArea.Bottom);
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI(150, (int)chartArea.Bottom + 1, 350, (int)bounds.Bottom), bg));
    }
}
