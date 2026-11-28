using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using Avalonia;
using Moq;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Core.Utilities;
using Xunit;
using Xunit.Abstractions;
using CoreCandle = StockAnalyzer.Core.Models.CoreCandleData;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart.Renderers;

/// <summary>
/// The Renko, Kagi and Point and Figure renderers draw geometry only: bricks, Kagi lines, X and O marks. The values of these charts (counts, reversal
/// prices) are shown in the Data tab, never as canvas text. The tests render a fixed data set to a bitmap and require that something is drawn and that
/// drawing twice gives the same pixels (a renderer must not depend on state left by the previous frame). The pixel digest is written to the test output
/// so a refactoring of a renderer can be compared against the digest of the code before it (digests differ between platforms and are not asserted).
/// </summary>
public class SpecialChartRendererTests
{
    private const int Width = 600;
    private const int Height = 300;
    private const int PointCount = 40;

    private readonly ITestOutputHelper _output;

    public SpecialChartRendererTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static readonly IndicatorColor Bullish = IndicatorColor.FromRgb(0, 160, 0);
    private static readonly IndicatorColor Bearish = IndicatorColor.FromRgb(200, 0, 0);

    private static List<CoreCandle> ZigZag(int count, decimal step, Func<int, bool> isUp, Func<int, long> volume)
    {
        var candles = new List<CoreCandle>(count);
        decimal level = 100m;
        var start = new DateTime(2026, 1, 1);
        for (int i = 0; i < count; i++)
        {
            bool up = isUp(i);
            decimal open = level;
            decimal close = up ? level + step : level - step;
            level = close;
            candles.Add(new CoreCandle(start.AddDays(i), open, Math.Max(open, close), Math.Min(open, close), close, volume(i)));
        }

        return candles;
    }

    private static GenericCoordinateTransform CreateTransform(ChartDataSnapshot snapshot, int columns)
    {
        var transform = new GenericCoordinateTransform(ChartAxisMode.Index, Width, Height);
        transform.UpdateCanvasSize(Width, Height, 0, 0, Width, Height);
        transform.SetIndexRange(0, columns);
        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);
        return transform;
    }

    private static Mock<T> BaseConfig<T>(ChartType type, ICoordinateTransform transform) where T : class, IChartRenderConfig
    {
        var config = new Mock<T>();
        config.SetupGet(c => c.ThemeManager).Returns(new ThemeManager());
        config.SetupGet(c => c.ChartType).Returns(type);
        config.SetupGet(c => c.Transform).Returns(transform);
        config.SetupGet(c => c.CurrentPrice).Returns(123.45);
        config.SetupGet(c => c.RenderScaling).Returns(1.0);
        return config;
    }

    private static string RenderDigest(Action<SKCanvas> render, out int drawnPixels)
    {
        using var bitmap = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        render(canvas);

        byte[] pixels = bitmap.Bytes;
        drawnPixels = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 255 || pixels[i + 1] != 255 || pixels[i + 2] != 255) drawnPixels++;
        }

        return Convert.ToHexString(SHA256.HashData(pixels));
    }

    private (string Digest, int Drawn) RenderTwiceAndCompare(string name, Action<SKCanvas> render)
    {
        string first = RenderDigest(render, out int drawn);
        string second = RenderDigest(render, out _);

        _output.WriteLine($"{name}: drawn pixels {drawn}, SHA-256 {first}");
        Assert.True(drawn > 0, $"{name} drew nothing.");
        Assert.Equal(first, second);
        return (first, drawn);
    }

    // --- Three Line Break: reversal line and axis label (one definition, newest block, one visibility condition) ---------------------------------

    private const int TlbBlockCount = 8;
    private const int TlbLineCount = 3;
    private const decimal TlbNewestLevel = 105m;   // up blocks with lows 100..107: the lowest low of the last three blocks (5..7) is 105
    private const decimal TlbBottom = 99m;
    private const decimal TlbTop = 110m;

    private static List<CoreCandle> TlbUpBlocks(int count)
    {
        var start = new DateTime(2026, 1, 1);
        var list = new List<CoreCandle>(count);
        for (int i = 0; i < count; i++)
        {
            decimal open = 100m + i;
            decimal close = 101m + i;
            list.Add(new CoreCandle(start.AddDays(i), open, close, open, close, 0));
        }

        return list;
    }

    private static (ChartDataSnapshot Snapshot, GenericCoordinateTransform Transform, Mock<IThreeLineBreakRenderConfig> Config) TlbArrange(int startIndex, int count, bool showLine, bool showPrice)
    {
        var blocks = TlbUpBlocks(TlbBlockCount);
        var snapshot = new ChartDataSnapshot(coreCandles: blocks, startIndex: startIndex, count: count, allCandles: blocks, chartType: ChartType.ThreeLineBreak,
            overrideMinPrice: TlbBottom, overrideMaxPrice: TlbTop);
        var transform = CreateTransform(snapshot, TlbBlockCount);
        var config = BaseConfig<IThreeLineBreakRenderConfig>(ChartType.ThreeLineBreak, transform);
        config.SetupGet(c => c.ThreeLineBreakBullishColor).Returns(Bullish);
        config.SetupGet(c => c.ThreeLineBreakBearishColor).Returns(Bearish);
        config.SetupGet(c => c.ThreeLineBreakLineCount).Returns(TlbLineCount);
        config.SetupGet(c => c.ShowReversalLine).Returns(showLine);
        config.SetupGet(c => c.ShowReversalPrice).Returns(showPrice);
        config.SetupGet(c => c.ReversalLineColor).Returns(IndicatorColor.FromRgb(0, 0, 255));
        return (snapshot, transform, config);
    }

    private static string TlbDigest(int startIndex, int count, bool showLine)
    {
        var (snapshot, _, config) = TlbArrange(startIndex, count, showLine, showPrice: false);
        using var renderer = new ThreeLineBreakRenderer();
        return RenderDigest(canvas => renderer.Render(canvas, new Rect(0, 0, Width, Height), snapshot, config.Object), out _);
    }

    [Fact]
    public void ThreeLineBreak_AxisLabel_IsTheLevelTheNextCloseHasToBreak_OfTheNewestBlock()
    {
        var (snapshot, _, config) = TlbArrange(startIndex: 3, count: 5, showLine: true, showPrice: true);
        using var renderer = new ThreeLineBreakRenderer();

        var projections = renderer.GetAxisProjections(snapshot, config.Object).ToList();

        var label = Assert.Single(projections);
        Assert.Equal(TlbNewestLevel, label.Value);
    }

    [Fact]
    public void ThreeLineBreak_AxisLabel_IsLeftOutWhileTheNewestBlockIsOutsideTheView()
    {
        var (snapshot, _, config) = TlbArrange(startIndex: 0, count: 5, showLine: true, showPrice: true);
        using var renderer = new ThreeLineBreakRenderer();

        Assert.Empty(renderer.GetAxisProjections(snapshot, config.Object));
    }

    [Fact]
    public void ThreeLineBreak_AxisLabel_IsLeftOutWhenItIsSwitchedOff()
    {
        var (snapshot, _, config) = TlbArrange(startIndex: 3, count: 5, showLine: true, showPrice: false);
        using var renderer = new ThreeLineBreakRenderer();

        Assert.Empty(renderer.GetAxisProjections(snapshot, config.Object));
    }

    [Fact]
    public void ThreeLineBreak_Line_IsDrawnOnlyWhileTheNewestBlockIsInView_LikeTheLabel()
    {
        Assert.NotEqual(TlbDigest(startIndex: 3, count: 5, showLine: true), TlbDigest(startIndex: 3, count: 5, showLine: false));
        Assert.Equal(TlbDigest(startIndex: 0, count: 5, showLine: true), TlbDigest(startIndex: 0, count: 5, showLine: false));
    }

    [Fact]
    public void ThreeLineBreak_Line_ReachesTheLeftEdgeAtTheLevelOfTheNewestBlock_WhenItsOriginBlockIsLeftOfTheView()
    {
        // Only the newest block (7) is in view; the block that holds the level (5) is not. The level is that of the newest block (105), not of the visible slice (107).
        var (snapshot, transform, config) = TlbArrange(startIndex: 7, count: 1, showLine: true, showPrice: false);
        transform.SetIndexRange(7, 8);   // the view shows block 7 only, so block 5 lies left of the chart area
        using var renderer = new ThreeLineBreakRenderer();
        using var bitmap = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            renderer.Render(canvas, new Rect(0, 0, Width, Height), snapshot, config.Object);
        }

        int y = (int)Math.Round(transform.ChartToScreen(new ChartPoint(DateTime.MinValue, TlbNewestLevel)).Y);
        bool drawn = false;
        for (int dy = -2; dy <= 2 && !drawn; dy++)
        {
            for (int x = 1; x <= 3 && !drawn; x++)
            {
                SKColor pixel = bitmap.GetPixel(x, y + dy);
                drawn = pixel.Red != 255 || pixel.Green != 255 || pixel.Blue != 255;
            }
        }

        Assert.True(drawn, "The line has to reach the left edge of the chart area.");
    }

    [Fact]
    public void Renko_RendersBricksAndIsRepeatable()
    {
        var candles = ZigZag(PointCount, 2m, i => i % 7 < 4, _ => 0);
        var snapshot = new ChartDataSnapshot(coreCandles: candles, chartType: ChartType.Renko);
        var transform = CreateTransform(snapshot, PointCount);
        var config = BaseConfig<IRenkoRenderConfig>(ChartType.Renko, transform);
        config.SetupGet(c => c.RenkoBullishColor).Returns(Bullish);
        config.SetupGet(c => c.RenkoBearishColor).Returns(Bearish);
        config.SetupGet(c => c.RenkoBrickSize).Returns(2.0);
        using var renderer = new RenkoRenderer();

        RenderTwiceAndCompare("Renko", canvas => renderer.Render(canvas, new Rect(0, 0, Width, Height), snapshot, config.Object));
    }

    [Fact]
    public void Kagi_RendersLinesAndIsRepeatable()
    {
        // Volume carries the Yang (1) / Yin (0) state of a Kagi segment.
        var candles = ZigZag(PointCount, 3m, i => i % 5 < 3, i => i % 4 < 2 ? 1 : 0);
        var snapshot = new ChartDataSnapshot(coreCandles: candles, chartType: ChartType.Kagi);
        var transform = CreateTransform(snapshot, PointCount);
        var config = BaseConfig<IKagiRenderConfig>(ChartType.Kagi, transform);
        config.SetupGet(c => c.KagiBullishColor).Returns(Bullish);
        config.SetupGet(c => c.KagiBearishColor).Returns(Bearish);
        config.SetupGet(c => c.KagiReversalAmount).Returns(3.0);
        config.SetupGet(c => c.KagiReversalPercent).Returns(4.0);
        config.SetupGet(c => c.KagiLineThickness).Returns(2f);
        using var renderer = new KagiRenderer();

        RenderTwiceAndCompare("Kagi", canvas => renderer.Render(canvas, new Rect(0, 0, Width, Height), snapshot, config.Object));
    }

    [Fact]
    public void PointAndFigure_RendersMarksAndIsRepeatable()
    {
        var candles = ZigZag(12, 4m, i => i % 2 == 0, _ => 0);
        var analysis = new PnfAnalysisResult(new List<PnfSignal>(), new List<PnfTrendline>());
        var snapshot = new ChartDataSnapshot(coreCandles: candles, chartType: ChartType.PointAndFigure, pnfAnalysis: analysis, minBrickSize: 1m, maxBrickSize: 1m);
        var transform = CreateTransform(snapshot, candles.Count);
        var config = BaseConfig<IPnfRenderConfig>(ChartType.PointAndFigure, transform);
        config.SetupGet(c => c.PnfBullishColor).Returns(Bullish);
        config.SetupGet(c => c.PnfBearishColor).Returns(Bearish);
        config.SetupGet(c => c.PnfBoxSize).Returns(1m);
        config.SetupGet(c => c.PnfReversalAmount).Returns(3);
        using var renderer = new PointAndFigureRenderer();

        RenderTwiceAndCompare("PointAndFigure", canvas => renderer.Render(canvas, new Rect(0, 0, Width, Height), snapshot, config.Object));
    }
}
