using System;
using System.Collections.Generic;
using System.Reflection;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart.Renderers;

public class FourEdgeAxisRendererTests
{
    private static readonly DateTime BaseDate = new(2026, 5, 1);

    private static IReadOnlyList<CoreCandleData> BuildCandles(int count)
    {
        var list = new List<CoreCandleData>(count);
        for (int i = 0; i < count; i++)
        {
            decimal close = 100m + i * 5m;
            list.Add(new CoreCandleData(BaseDate.AddDays(i), close - 2m, close + 3m, close - 3m, close, 1000 + i));
        }
        return list;
    }

    private static CandlestickRenderConfig CreateConfig(
        ICoordinateTransform transform,
        AxisScaleSpec? leftYAxisScale = null,
        AxisScaleSpec? topXAxisScale = null)
    {
        return new CandlestickRenderConfig(
            ThemeManager: new FakeThemeManager(),
            ChartType: ChartType.Candlestick,
            CurrentPrice: 120.0,
            BullishColor: new IndicatorColor(255, 0, 200, 0),
            BearishColor: new IndicatorColor(255, 200, 0, 0),
            NeutralColor: new IndicatorColor(255, 128, 128, 128),
            ReversalLabelColor: new NamedColor("G", "#00FF00"),
            PriceLabelColor: new NamedColor("R", "#FF0000"),
            VisibleStartIndex: 0,
            VisibleCandleCount: 10,
            Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false,
            ShowGhostProjections: false,
            GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: true,
            RenderScaling: 1.0,
            IsSubWindowVisible: false,
            InvertOscillator: false,
            DefaultDrawingThickness: 1.0,
            CrosshairLabelVisible: true,
            MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null,
            MultiWaveBearishColor: null,
            LeftYAxisScale: leftYAxisScale,
            TopXAxisScale: topXAxisScale);
    }

    private static bool HasNonBackgroundPixel(SKBitmap bitmap, SKRectI region, SKColor bg)
    {
        int left = Math.Clamp(region.Left, 0, bitmap.Width);
        int right = Math.Clamp(region.Right, 0, bitmap.Width);
        int top = Math.Clamp(region.Top, 0, bitmap.Height);
        int bottom = Math.Clamp(region.Bottom, 0, bitmap.Height);

        for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
                if (bitmap.GetPixel(x, y) != bg) return true;
        return false;
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Inverted)]
    public void AxisScaleMath_MatchesGenericCoordinateTransformPaddingAndRoundTrips(PriceScaleType scaleType)
    {
        var area = new Rect(65, 30, 670, 340);
        var spec = new AxisScaleSpec(50m, 250m, scaleType);

        var gct = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 400);
        gct.PriceScale = scaleType;
        gct.UpdateCanvasSize(800, 400, area.X, area.Y, area.Width, area.Height);
        gct.SetPriceRange(50m, 250m);

        decimal probe = 125m;
        float axisY = AxisScaleMath.ValueToScreenY(probe, area, spec);
        float gctY = (float)gct.ChartToScreen(new ChartPoint(DateTime.MinValue, probe)).Y + (float)area.Top;
        Assert.InRange(MathF.Abs(axisY - gctY), 0f, 0.01f);

        decimal? invY = AxisScaleMath.TryScreenYToValue(axisY, area, spec);
        Assert.NotNull(invY);
        Assert.InRange(Math.Abs(invY!.Value - probe), 0m, 0.01m);

        float x = AxisScaleMath.ValueToScreenX(probe, area, spec);
        Assert.True(float.IsFinite(x));
        decimal? invX = AxisScaleMath.TryScreenXToValue(x, area, spec);
        Assert.NotNull(invX);
        Assert.InRange(Math.Abs(invX!.Value - probe), 0m, 0.01m);
    }

    [Fact]
    public void AxisScaleMath_LogBoundaries_GuardNonPositiveAndOverflowWithoutThrowing()
    {
        var area = new Rect(0, 0, 500, 300);

        // Non-positive min or value returns NaN cleanly
        Assert.True(float.IsNaN(AxisScaleMath.ValueToScreenY(10m, area, new AxisScaleSpec(0m, 100m, PriceScaleType.Log))));
        Assert.True(float.IsNaN(AxisScaleMath.ValueToScreenY(-5m, area, new AxisScaleSpec(-10m, 100m, PriceScaleType.Log))));
        Assert.True(float.IsNaN(AxisScaleMath.ValueToScreenY(0m, area, new AxisScaleSpec(1m, 100m, PriceScaleType.Log))));
        Assert.True(float.IsNaN(AxisScaleMath.ValueToScreenX(0m, area, new AxisScaleSpec(1m, 100m, PriceScaleType.Log))));

        Assert.Null(AxisScaleMath.TryScreenYToValue(100, area, new AxisScaleSpec(0m, 100m, PriceScaleType.Log)));
        // Extreme out-of-range coordinate triggers decimal overflow protection -> null
        Assert.Null(AxisScaleMath.TryScreenYToValue(-100000, area, new AxisScaleSpec(1m, 1000m, PriceScaleType.Log)));
    }

    [Fact]
    public void AxisScaleMath_PercentContract_HandlesReferenceAndPreNormalizedPercentages()
    {
        // Case 1: ReferenceValue provided -> (val - ref) / ref * 100%
        var withRef = new AxisScaleSpec(90m, 120m, PriceScaleType.Percent, ReferenceValue: 100m);
        Assert.Equal("+15.00%", AxisScaleMath.FormatSpecValue(115m, withRef));
        Assert.Equal("-5.00%", AxisScaleMath.FormatSpecValue(95m, withRef));

        // Case 2: ReferenceValue null -> MinValue/MaxValue are already percentage values
        var prePct = new AxisScaleSpec(-10m, 25m, PriceScaleType.Percent, IsPercentage: true);
        Assert.Equal("+12.50%", AxisScaleMath.FormatSpecValue(12.5m, prePct));
        Assert.Equal("-3.25%", AxisScaleMath.FormatSpecValue(-3.25m, prePct));

        // Case 3: All static format switch arms (0..6 decimal places) & Prefix handling
        Assert.Equal("$12", AxisScaleMath.FormatSpecValue(12.3m, new AxisScaleSpec(0m, 100m, Prefix: "$", FixedDecimalPlaces: 0)));
        Assert.Equal("12.345679", AxisScaleMath.FormatSpecValue(12.3456789m, new AxisScaleSpec(0m, 100m, FixedDecimalPlaces: 6)));
        Assert.Equal("RSI +5.000%", AxisScaleMath.FormatSpecValue(5m, new AxisScaleSpec(0m, 100m, PriceScaleType.Percent, Prefix: "RSI ", IsPercentage: true, FixedDecimalPlaces: 3)));
    }

    [Fact]
    public void AxisRenderer_WithNullSecondaryScales_IsByteIdenticalToLegacyRender()
    {
        var candles = BuildCandles(10);
        var bounds = new Rect(0, 0, 800, 450);
        var layout = ChartLayoutService.CreateLayout(bounds, ChartType.Candlestick);
        var snapshot = new ChartDataSnapshot(candles);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, bounds.Width, bounds.Height);
        transform.UpdateCanvasSize(bounds.Width, bounds.Height, layout.ChartArea.X, layout.ChartArea.Y, layout.ChartArea.Width, layout.ChartArea.Height);
        transform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);
        var config = CreateConfig(transform, leftYAxisScale: null, topXAxisScale: null);

        using var renderer = new AxisRenderer();
        using var bmpLegacy = new SKBitmap(800, 450);
        using var bmpLabels = new SKBitmap(800, 450);
        using var c1 = new SKCanvas(bmpLegacy);
        using var c2 = new SKCanvas(bmpLabels);
        var bg = ThemeColors.Dark.ChartBackground.ToSkColor();
        c1.Clear(bg);
        c2.Clear(bg);

        renderer.Render(c1, layout, snapshot, config, occlusions: null);
        renderer.Render(c2, layout, snapshot, config, labelRenderer: null);

        Assert.Equal(bmpLegacy.Bytes, bmpLabels.Bytes);
    }

    [Fact]
    public void AxisRenderer_LeftYAndTopX_DrawTicksWithoutMutatingSharedTextAlign()
    {
        var candles = BuildCandles(10);
        var bounds = new Rect(0, 0, 800, 450);
        var layout = ChartLayoutService.CreateLayout(
            bounds,
            ChartType.Candlestick,
            customMarginTop: 30f,
            customMarginBottom: 30f,
            customMarginRight: 65f,
            customMarginLeft: 65f);
        var snapshot = new ChartDataSnapshot(candles);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, bounds.Width, bounds.Height);
        transform.UpdateCanvasSize(bounds.Width, bounds.Height, layout.ChartArea.X, layout.ChartArea.Y, layout.ChartArea.Width, layout.ChartArea.Height);
        transform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);

        var config = CreateConfig(
            transform,
            leftYAxisScale: new AxisScaleSpec(0m, 100m),
            topXAxisScale: new AxisScaleSpec(0m, 10m));

        using var renderer = new AxisRenderer();
        using var bitmap = new SKBitmap(800, 450);
        using var canvas = new SKCanvas(bitmap);
        var bg = ThemeColors.Dark.ChartBackground.ToSkColor();
        canvas.Clear(bg);

        renderer.Render(canvas, layout, snapshot, config, labelRenderer: null);

        // Verify shared _textPaint.TextAlign stayed SKTextAlign.Left
        var textPaintField = typeof(AxisRenderer).GetField("_textPaint", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(textPaintField);
        var paint = (SKPaint)textPaintField!.GetValue(renderer)!;
        Assert.Equal(SKTextAlign.Left, paint.TextAlign);

        // Verify Left-Y and Top-X regions received rendered ticks/borders
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI(0, (int)layout.ChartArea.Top, (int)layout.ChartArea.Left + 1, (int)layout.ChartArea.Bottom), bg));
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI((int)layout.ChartArea.Left, 0, (int)layout.ChartArea.Right, (int)layout.ChartArea.Top + 1), bg));
    }

    [Fact]
    public void AxisRenderer_TopXInverted_DrawsTicksAcrossBothLeftAndRightHalves()
    {
        var candles = BuildCandles(10);
        var bounds = new Rect(0, 0, 800, 450);
        var layout = ChartLayoutService.CreateLayout(
            bounds,
            ChartType.Candlestick,
            customMarginTop: 30f,
            customMarginBottom: 30f,
            customMarginRight: 65f,
            customMarginLeft: 65f);
        var snapshot = new ChartDataSnapshot(candles);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, bounds.Width, bounds.Height);
        transform.UpdateCanvasSize(bounds.Width, bounds.Height, layout.ChartArea.X, layout.ChartArea.Y, layout.ChartArea.Width, layout.ChartArea.Height);
        transform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);

        var config = CreateConfig(
            transform,
            topXAxisScale: new AxisScaleSpec(0m, 100m, PriceScaleType.Inverted));

        using var renderer = new AxisRenderer();
        using var bitmap = new SKBitmap(800, 450);
        using var canvas = new SKCanvas(bitmap);
        var bg = ThemeColors.Dark.ChartBackground.ToSkColor();
        canvas.Clear(bg);

        renderer.Render(canvas, layout, snapshot, config, labelRenderer: null);

        int midX = (int)(layout.ChartArea.Left + layout.ChartArea.Width / 2.0);
        int textAreaBottom = (int)layout.ChartArea.Top - 2; // exclude top border line itself
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI((int)layout.ChartArea.Left, 0, midX, textAreaBottom), bg));
        Assert.True(HasNonBackgroundPixel(bitmap, new SKRectI(midX, 0, (int)layout.ChartArea.Right, textAreaBottom), bg));
    }

    [Fact]
    public void CrosshairRenderer_DrawsLeftYAndTopXBadgesOnlyWhenScalesEnabled()
    {
        var candles = BuildCandles(10);
        var bounds = new Rect(0, 0, 800, 450);
        var layout = ChartLayoutService.CreateLayout(
            bounds,
            ChartType.Candlestick,
            customMarginTop: 30f,
            customMarginBottom: 30f,
            customMarginRight: 65f,
            customMarginLeft: 65f);
        var snapshot = new ChartDataSnapshot(candles);
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, bounds.Width, bounds.Height);
        transform.UpdateCanvasSize(bounds.Width, bounds.Height, layout.ChartArea.X, layout.ChartArea.Y, layout.ChartArea.Width, layout.ChartArea.Height);
        transform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);

        var bg = ThemeColors.Dark.ChartBackground.ToSkColor();
        var mousePos = new global::Avalonia.Point(400, 200);

        using var renderer = new CrosshairRenderer();
        using var bmpOff = new SKBitmap(800, 450);
        using var cOff = new SKCanvas(bmpOff);
        cOff.Clear(bg);
        renderer.Render(cOff, layout.ChartArea, default, mousePos, snapshot, bounds, CreateConfig(transform, null, null), (float)layout.ChartArea.Bottom);

        Assert.False(HasNonBackgroundPixel(bmpOff, new SKRectI(0, (int)layout.ChartArea.Top, (int)layout.ChartArea.Left, (int)layout.ChartArea.Bottom), bg));
        Assert.False(HasNonBackgroundPixel(bmpOff, new SKRectI((int)layout.ChartArea.Left, 0, (int)layout.ChartArea.Right, (int)layout.ChartArea.Top), bg));

        using var bmpOn = new SKBitmap(800, 450);
        using var cOn = new SKCanvas(bmpOn);
        cOn.Clear(bg);
        var onConfig = CreateConfig(
            transform,
            leftYAxisScale: new AxisScaleSpec(0m, 100m),
            topXAxisScale: new AxisScaleSpec(0m, 10m));
        renderer.Render(cOn, layout.ChartArea, default, mousePos, snapshot, bounds, onConfig, (float)layout.ChartArea.Bottom);

        Assert.True(HasNonBackgroundPixel(bmpOn, new SKRectI(0, (int)layout.ChartArea.Top, (int)layout.ChartArea.Left, (int)layout.ChartArea.Bottom), bg));
        Assert.True(HasNonBackgroundPixel(bmpOn, new SKRectI((int)layout.ChartArea.Left, 0, (int)layout.ChartArea.Right, (int)layout.ChartArea.Top), bg));
    }
}
