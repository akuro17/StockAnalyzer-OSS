using System;
using System.Collections.Generic;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart.Renderers;

public class AxisLabelRendererTests
{
    [Fact]
    public void ResolveOverlaps_ShouldNotChangePositions_WhenNoOverlap()
    {
        // Arrange
        var labels = new List<AxisLabelRenderer.ResolvedLabel>
        {
            new AxisLabelRenderer.ResolvedLabel(10, 10, "A", SKColors.Red, AxisLabelStyle.Default, 0),
            new AxisLabelRenderer.ResolvedLabel(50, 50, "B", SKColors.Blue, AxisLabelStyle.Default, 0),
            new AxisLabelRenderer.ResolvedLabel(90, 90, "C", SKColors.Green, AxisLabelStyle.Default, 0)
        };

        // Act
        AxisLabelRenderer.ResolveOverlaps(labels, 0f, 1000f);

        // Assert
        Assert.Equal(10, labels[0].Y);
        Assert.Equal(50, labels[1].Y);
        Assert.Equal(90, labels[2].Y);
    }

    [Fact]
    public void ResolveOverlaps_ShouldShiftDown_WhenOverlapping()
    {
        // Arrange
        var labels = new List<AxisLabelRenderer.ResolvedLabel>
        {
            new AxisLabelRenderer.ResolvedLabel(10, 10, "A", SKColors.Red, AxisLabelStyle.Default, 0),
            new AxisLabelRenderer.ResolvedLabel(15, 15, "B", SKColors.Blue, AxisLabelStyle.Default, 0) // Overlaps with A
        };

        // Act
        AxisLabelRenderer.ResolveOverlaps(labels, 0f, 1000f);

        // Assert
        Assert.True(labels[0].Y < 15); // A should be shifted up
        Assert.True(labels[1].Y > labels[0].Y); // B should be below A
        Assert.True(labels[1].Y - labels[0].Y >= 18); // Minimum spacing (Height=18)
    }

    [Fact]
    public void ResolveOverlaps_ShouldHandleMultipleCascadingOverlaps()
    {
        // Arrange
        var labels = new List<AxisLabelRenderer.ResolvedLabel>
        {
            new AxisLabelRenderer.ResolvedLabel(10, 10, "A", SKColors.Red, AxisLabelStyle.Default, 0),
            new AxisLabelRenderer.ResolvedLabel(12, 12, "B", SKColors.Blue, AxisLabelStyle.Default, 0),
            new AxisLabelRenderer.ResolvedLabel(14, 14, "C", SKColors.Green, AxisLabelStyle.Default, 0)
        };

        // Act
        AxisLabelRenderer.ResolveOverlaps(labels, 0f, 1000f);

        // Assert
        Assert.True(labels[0].Y < 12); 
        Assert.True(labels[1].Y > labels[0].Y);
        Assert.True(labels[2].Y > labels[1].Y);
    }

    [Fact]
    public void ResolveHorizontalOverlaps_HandlesStackAndArrayPoolPathsWithoutOverlap()
    {
        var labels = new List<AxisLabelRenderer.ResolvedLabel>(80);
        for (int i = 0; i < 80; i++)
        {
            labels.Add(new AxisLabelRenderer.ResolvedLabel(100f + i * 2f, 100f + i * 2f, "123", SKColors.Cyan, AxisLabelStyle.Default, 20f));
        }

        AxisLabelRenderer.ResolveHorizontalOverlaps(labels, 0f, 5000f);

        float boxWidth = 20f + ChartTheme.AxisLabelPadding * 2f;
        for (int i = 1; i < labels.Count; i++)
        {
            Assert.True(labels[i].Y >= labels[i - 1].Y + boxWidth + 2f - 0.01f);
        }
        Assert.True(labels[0].Y >= 0f);
        Assert.True(labels[^1].Y + boxWidth <= 5000f);
    }

    [Fact]
    public void ResolveHorizontalOverlaps_RightClampNearLeftBoundary_PreservesSpacingAndBounds()
    {
        float paddingTotal = ChartTheme.AxisLabelPadding * 2f;
        float textWidth = 30f - paddingTotal;
        var labels = new List<AxisLabelRenderer.ResolvedLabel>
        {
            new AxisLabelRenderer.ResolvedLabel(0f, 0f, "A", SKColors.Red, AxisLabelStyle.Default, textWidth),
            new AxisLabelRenderer.ResolvedLabel(32f, 32f, "B", SKColors.Blue, AxisLabelStyle.Default, textWidth),
            new AxisLabelRenderer.ResolvedLabel(90f, 90f, "C", SKColors.Green, AxisLabelStyle.Default, textWidth)
        };

        AxisLabelRenderer.ResolveHorizontalOverlaps(labels, 0f, 100f);

        float boxWidth = textWidth + paddingTotal;
        Assert.True(labels[0].Y >= 0f);
        for (int i = 1; i < labels.Count; i++)
        {
            Assert.True(labels[i].Y >= labels[i - 1].Y + boxWidth + 2f - 0.01f);
        }
        Assert.True(labels[^1].Y + boxWidth <= 100f + 0.01f);
    }

    [Fact]
    public void ResolveAndDraw_SupportsAllFourEdgesIndependently()
    {
        var baseTime = new DateTime(2026, 4, 1);
        var candles = new[]
        {
            new CoreCandleData(baseTime, 100m, 105m, 95m, 102m, 1000),
            new CoreCandleData(baseTime.AddDays(5), 102m, 110m, 100m, 108m, 1200)
        };
        var snapshot = new ChartDataSnapshot(candles, paddingTopPx: 0m, paddingBottomPx: 0m, chartHeightPx: 300m);
        var layout = ChartLayoutService.CreateLayout(
            new Rect(0, 0, 800, 400),
            ChartType.Candlestick,
            customMarginTop: 30f,
            customMarginBottom: 30f,
            customMarginRight: 65f,
            customMarginLeft: 65f);

        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, 800, 400);
        transform.UpdateCanvasSize(800, 400, layout.ChartArea.X, layout.ChartArea.Y, layout.ChartArea.Width, layout.ChartArea.Height);
        transform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);

        var config = new CandlestickRenderConfig(
            ThemeManager: new FakeThemeManager(),
            ChartType: ChartType.Candlestick,
            CurrentPrice: 108.0,
            BullishColor: new IndicatorColor(255, 0, 200, 0),
            BearishColor: new IndicatorColor(255, 200, 0, 0),
            NeutralColor: new IndicatorColor(255, 128, 128, 128),
            ReversalLabelColor: new NamedColor("G", "#00FF00"),
            PriceLabelColor: new NamedColor("R", "#FF0000"),
            VisibleStartIndex: 0,
            VisibleCandleCount: 2,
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
            LeftYAxisScale: new AxisScaleSpec(0m, 100m),
            TopXAxisScale: new AxisScaleSpec(0m, 10m));

        var requests = new[]
        {
            new AxisLabelRequest(102m, SKColors.Green, "102.00", AxisLabelStyle.CurrentPrice, -1, AxisEdge.Right),
            new AxisLabelRequest(50m, SKColors.Orange, "50.00", AxisLabelStyle.Default, -1, AxisEdge.Left),
            new AxisLabelRequest(candles[0].Timestamp.AddDays(2).Ticks, SKColors.Yellow, "MID", AxisLabelStyle.Default, -1, AxisEdge.Bottom),
            new AxisLabelRequest(5m, SKColors.Cyan, "5.00", AxisLabelStyle.Default, -1, AxisEdge.Top)
        };

        using var renderer = new AxisLabelRenderer();
        renderer.ResolveLabels(layout, snapshot, config, requests);

        Assert.Single(renderer.GetResolvedLabels(AxisEdge.Right));
        Assert.Single(renderer.GetResolvedLabels(AxisEdge.Left));
        Assert.Single(renderer.GetResolvedLabels(AxisEdge.Bottom));
        Assert.Single(renderer.GetResolvedLabels(AxisEdge.Top));

        using var bitmap = new SKBitmap(800, 400);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        renderer.Draw(canvas, layout);

        Assert.True(HasInk(bitmap, 0, (int)layout.ChartArea.Left, (int)layout.ChartArea.Top, (int)layout.ChartArea.Bottom));
        Assert.True(HasInk(bitmap, (int)layout.ChartArea.Right, 800, (int)layout.ChartArea.Top, (int)layout.ChartArea.Bottom));
        Assert.True(HasInk(bitmap, (int)layout.ChartArea.Left, (int)layout.ChartArea.Right, (int)layout.ChartArea.Bottom, 400));
        Assert.True(HasInk(bitmap, (int)layout.ChartArea.Left, (int)layout.ChartArea.Right, 0, (int)layout.ChartArea.Top));
    }

    private static bool HasInk(SKBitmap bitmap, int left, int right, int top, int bottom)
    {
        for (int y = Math.Max(0, top); y < Math.Min(bitmap.Height, bottom); y++)
            for (int x = Math.Max(0, left); x < Math.Min(bitmap.Width, right); x++)
                if (bitmap.GetPixel(x, y) != SKColors.Black) return true;
        return false;
    }
}
