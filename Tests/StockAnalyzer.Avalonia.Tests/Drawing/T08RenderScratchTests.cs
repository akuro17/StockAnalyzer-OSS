using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Renderers;
using StockAnalyzer.Avalonia.Drawing.Objects;
using Xunit;
using Xunit.Abstractions;
using DataPoint = StockAnalyzer.Core.Models.Point;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

[Collection("DrawingThemeContext State")]
public sealed class T08RenderScratchTests(ITestOutputHelper output)
{
    private static readonly DateTime Start = new(2026, 1, 1);
    private const int Width = 320;
    private const int Height = 180;

    private sealed class ReenteringTransform(Action? nested)
        : LinearCoordinateTransform(Start, Start.AddDays(20), 80m, 120m, Width, Height), ICoordinateTransform
    {
        private int _calls;
        global::Avalonia.Point ICoordinateTransform.ChartToScreen(ChartPoint point)
        {
            // After both anchors and two upper-band vertices have been projected.
            if (++_calls == 5) nested?.Invoke();
            return base.ChartToScreen(point);
        }
    }

    private static ClothoidCurveProjectionObject Create()
    {
        var obj = new ClothoidCurveProjectionObject
        {
            Color = global::Avalonia.Media.Colors.Lime,
            FillColor = global::Avalonia.Media.Colors.DodgerBlue,
            FillOpacity = 80,
            Thickness = 2,
            ShowConfidenceBand = true
        };
        obj.Points.Add(new ChartPoint(Start.AddDays(1), 90m));
        obj.Points.Add(new ChartPoint(Start.AddDays(4), 100m));
        for (int i = 0; i < 9; i++)
        {
            long ticks = Start.AddDays(5 + i).Ticks;
            int y = 98 + i % 3;
            obj.ProjectedPath.Add(new DataPoint(ticks, y));
            obj.UpperBandPath.Add(new DataPoint(ticks, y + 5));
            obj.LowerBandPath.Add(new DataPoint(ticks, y - 5));
        }
        return obj;
    }

    private static (byte[] Outer, byte[] Inner) Draw(bool nested, bool sameObject, bool cached)
    {
        var outer = Create();
        var inner = sameObject ? outer : Create();
        var shifted = new LinearCoordinateTransform(Start.AddDays(-8), Start.AddDays(18), 65m, 110m, Width, Height);
        using var outerBitmap = new SKBitmap(Width, Height);
        using var innerBitmap = new SKBitmap(Width, Height);
        using var outerCanvas = new SKCanvas(outerBitmap);
        using var innerCanvas = new SKCanvas(innerBitmap);
        outerCanvas.Clear(SKColors.Black);
        innerCanvas.Clear(SKColors.Black);
        void DrawInner() => inner.Render(innerCanvas, shifted);
        if (!nested) DrawInner();
        if (cached)
        {
            using (ScopedRenderScratch.EnterFrame(outerCanvas))
                outer.Render(outerCanvas, new ReenteringTransform(nested ? DrawInner : null));
        }
        else outer.Render(outerCanvas, new ReenteringTransform(nested ? DrawInner : null));
        return (outerBitmap.Bytes, innerBitmap.Bytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NestedClothoidOnSeparateCanvasDoesNotAlterOuterPixels(bool cached)
    {
        var sequential = Draw(false, true, cached);
        var distinct = Draw(true, false, cached);
        var shared = Draw(true, true, cached);
        Assert.Equal("B441827A592B5A9459B841F6F716AB7C7FC00604F8AA7B21EB9BAC49FA5A90DF", Convert.ToHexString(SHA256.HashData(shared.Outer)));
        Assert.Equal("3097010468C19BF8C979317FFC11EFFCB0E26BFE8CAD88670FA94A1E926AFA5C", Convert.ToHexString(SHA256.HashData(shared.Inner)));
        foreach (var (label, bytes) in new[]
        {
            ("sequentialOuter", sequential.Outer), ("distinctNestedOuter", distinct.Outer),
            ("sameNestedOuter", shared.Outer), ("sequentialInner", sequential.Inner),
            ("distinctNestedInner", distinct.Inner), ("sameNestedInner", shared.Inner)
        })
        {
            output.WriteLine($"{label}={Convert.ToHexString(SHA256.HashData(bytes))}");
            string? directory = Environment.GetEnvironmentVariable("SA_T08_CAPTURE");
            if (!string.IsNullOrEmpty(directory))
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(directory, $"distinctCanvas-{label}-{cached}.bgra"), bytes);
        }
        var pixels = Enumerable.Range(0, Width * Height).Where(i =>
            !sequential.Outer.AsSpan(i * 4, 4).SequenceEqual(shared.Outer.AsSpan(i * 4, 4))).ToArray();
        output.WriteLine($"Different outer pixels: {pixels.Length}/{Width * Height}; first pixel offset {pixels.FirstOrDefault(-1)}");
        Assert.True(sequential.Inner.AsSpan().SequenceEqual(distinct.Inner));
        Assert.True(sequential.Inner.AsSpan().SequenceEqual(shared.Inner));
        Assert.True(sequential.Outer.AsSpan().SequenceEqual(distinct.Outer));
        Assert.Empty(pixels);
    }

    // Owner-approved oracle: the old independent-instance interleaving on one canvas.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SameCanvasClothoidMatchesApprovedOracle(bool useOneInstance, bool cached)
    {
        var outer = Create();
        var inner = useOneInstance ? outer : Create();
        var shifted = new LinearCoordinateTransform(Start.AddDays(-8), Start.AddDays(18), 65m, 110m, Width, Height);
        using var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        if (cached)
        {
            using (ScopedRenderScratch.EnterFrame(canvas))
                outer.Render(canvas, new ReenteringTransform(() => inner.Render(canvas, shifted)));
        }
        else outer.Render(canvas, new ReenteringTransform(() => inner.Render(canvas, shifted)));
        byte[] bytes = bitmap.Bytes;
        string label = (useOneInstance ? "sameCanvas-oneInstance" : "sameCanvas-twoInstances") + (cached ? "-cached" : "-private");
        Assert.Equal("3AA673264325F36CAA7DFDCFFC62D2FDE6F9CA04D0EC62630CEADA5818AF1F8B", Convert.ToHexString(SHA256.HashData(bytes)));
        output.WriteLine($"{label}={Convert.ToHexString(SHA256.HashData(bytes))} ({Width}x{Height})");
        string? destination = Environment.GetEnvironmentVariable("SA_T08_CAPTURE");
        if (!string.IsNullOrEmpty(destination))
        {
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(destination, label + ".bgra"), bytes);
            using var image = SKImage.FromBitmap(bitmap);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(destination, label + ".png"), png.ToArray());
        }
    }

    // Run a real headless compositor render: not a direct call to a renderer from the UI dispatcher.
    private sealed class ContextProbeControl(Action<string> capture) : global::Avalonia.Controls.Control
    {
        public override void Render(global::Avalonia.Media.DrawingContext context)
        {
            context.Custom(new ContextProbeOperation(new global::Avalonia.Rect(Bounds.Size), capture));
        }
    }

    private sealed class ContextProbeOperation(global::Avalonia.Rect bounds, Action<string> capture)
        : global::Avalonia.Rendering.SceneGraph.ICustomDrawOperation
    {
        public global::Avalonia.Rect Bounds => bounds;
        public void Dispose() { }
        public bool Equals(global::Avalonia.Rendering.SceneGraph.ICustomDrawOperation? other) => false;
        public bool HitTest(global::Avalonia.Point p) => Bounds.Contains(p);
        public void Render(global::Avalonia.Media.ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature(typeof(global::Avalonia.Skia.ISkiaSharpApiLeaseFeature))
                as global::Avalonia.Skia.ISkiaSharpApiLeaseFeature;
            using var lease = feature!.Lease();
            capture(DescribeContext("actual-compositor", lease.SkCanvas));
            MeasureExistingRlPanelAndHud(lease.SkCanvas, capture);

            var obj = Create();
            obj.Render(lease.SkCanvas, new LinearCoordinateTransform(Start, Start.AddDays(20), 80m, 120m, Width, Height));
        }
    }

    private static string DescribeContext(string label, SKCanvas canvas)
    {
        var thread = System.Threading.Thread.CurrentThread;
        bool ui = global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess();
        return $"{label}: thread={thread.ManagedThreadId}, name={thread.Name ?? "<null>"}, pool={thread.IsThreadPoolThread}, dispatcherUi={ui}, canvas={canvas.GetType().FullName}, stack={new System.Diagnostics.StackTrace().ToString()}";
    }

    [global::Avalonia.Headless.XUnit.AvaloniaFact]
    public void ObserveActualCompositorContext()
    {
        var messages = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var window = new global::Avalonia.Controls.Window
        {
            Width = Width, Height = Height,
            Content = new ContextProbeControl(messages.Enqueue)
        };
        window.Show();
        try
        {
            using var frame = global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
            Assert.NotNull(frame);
            Assert.Contains(messages, s => s.StartsWith("actual-compositor:"));

            using var bitmap = new SKBitmap(Width, Height);
            using var canvas = new SKCanvas(bitmap);
            messages.Enqueue(DescribeContext("direct-offscreen-on-UI-thread", canvas));
            var worker = new System.Threading.Thread(() =>
            {
                using var workerBitmap = new SKBitmap(Width, Height);
                using var workerCanvas = new SKCanvas(workerBitmap);
                messages.Enqueue(DescribeContext("direct-background-dedicated-thread", workerCanvas));
            }) { IsBackground = true };
            worker.Start();
            Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
            Assert.Contains(messages, s => s.StartsWith("direct-background-dedicated-thread:"));
            foreach (string message in messages) output.WriteLine(message);
        }
        finally
        {
            window.Close();
        }
    }

    private static void MeasureExistingRlPanelAndHud(SKCanvas canvas, Action<string> capture)
    {
        var p = new StockAnalyzer.Avalonia.ViewModels.RlPresentation("model", "request", "maximum", "hold buy sell",
            "Q unit", "-1", "1", -1, 1, -0.1f, 0.5f, -0.5f, "Hold", "Buy", "Sell",
            StockAnalyzer.Core.Models.ReinforcementLearning.RlAction.Buy);
        using var renderer = new StockAnalyzer.Avalonia.Views.Chart.Renderers.RlQRenderer();
        var panelArea = new global::Avalonia.Rect(0, 0, Width, Height);
        var chartArea = new global::Avalonia.Rect(0, 0, Width, Height);
        renderer.PreparePanel(p, 14, 12);
        renderer.PrepareHud(p, 14);
        void Panel() => renderer.DrawPanel(canvas, panelArea, p, 14, 12, SKColors.White, SKColors.Gray, SKColors.Green, SKColors.Red);
        void Hud() => renderer.DrawHud(canvas, chartArea, p, 14, SKColors.White);
        Panel();
        Hud();
        var panelBytes = new long[5];
        var hudBytes = new long[5];
        for (int trial = 0; trial < panelBytes.Length; trial++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) Panel();
            panelBytes[trial] = GC.GetAllocatedBytesForCurrentThread() - start;
            start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) Hud();
            hudBytes[trial] = GC.GetAllocatedBytesForCurrentThread() - start;
        }
        capture($"existing-RL-Panel 100-draw managed B: {string.Join(",", panelBytes)}");
        capture($"existing-RL-HUD 100-draw managed B: {string.Join(",", hudBytes)}");
    }

    // Compare each exact image after implementation; the only exceptions are the two separately approved canonical Clothoid fixtures.
    private void CaptureMatrixImage(string label, byte[] pixels)
    {
        string digest = Convert.ToHexString(SHA256.HashData(pixels));
        output.WriteLine($"MATRIX {label}={digest} ({pixels.Length} bytes)");
        string? directory = Environment.GetEnvironmentVariable("SA_T08_MATRIX_CAPTURE");
        if (!string.IsNullOrEmpty(directory))
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(directory, label + ".bgra"), pixels);
        Assert.Equal(BeforePixels[label], digest);
        string? expected = Environment.GetEnvironmentVariable("SA_T08_MATRIX_EXPECTED");
        if (!string.IsNullOrEmpty(expected))
        {
            var prior = System.IO.File.ReadAllBytes(System.IO.Path.Combine(expected, label + ".bgra"));
            Assert.True(pixels.AsSpan().SequenceEqual(prior), $"{label} changed: {digest}");
        }
    }

    private static void AddPathData(List<DataPoint> projected, List<DataPoint> upper, List<DataPoint> lower, int count)
    {
        for (int i = 0; i < count; i++)
        {
            long ticks = Start.AddDays(9 + i).Ticks;
            int y = 98 + i % 3;
            projected.Add(new DataPoint(ticks, y));
            upper.Add(new DataPoint(ticks, y + 5));
            lower.Add(new DataPoint(ticks, y - 5));
        }
    }

    private static IChartObject MatrixObject(string kind, int anchors = 3, int pathCount = 9, bool alt = false)
    {
        IChartObject obj = kind switch
        {
            "Fibonacci" => new FibonacciExpansionObject(new ChartPoint(Start.AddDays(1), 90m), new ChartPoint(Start.AddDays(7), 110m), new ChartPoint(Start.AddDays(10), 98m)),
            "Ichimoku" => new IchimokuTimeLinesObject(new ChartPoint(Start.AddDays(1), 90m)),
            "ARIMA" => new ArimaProjectionObject { FillColor = global::Avalonia.Media.Colors.DodgerBlue, FillOpacity = 35, ShowConfidenceBand = true },
            "FFT" => new FftProjectionObject { FillColor = global::Avalonia.Media.Colors.DodgerBlue, FillOpacity = 35, ShowConfidenceBand = true,
                DominantHarmonics = new[] { new StockAnalyzer.Core.Analysis.FftHarmonicComponent(3, 0.05, 20.04, 5.0, 25.0, 0.1) } },
            "HMM" => new HmmProjectionObject { FillColor = global::Avalonia.Media.Colors.DodgerBlue, FillOpacity = 35, ShowConfidenceBand = true },
            "Kalman" => new KalmanFilterProjectionObject { FillColor = global::Avalonia.Media.Colors.DodgerBlue, FillOpacity = 35, ShowConfidenceBand = true },
            "Clothoid" => new ClothoidCurveProjectionObject { FillColor = global::Avalonia.Media.Colors.DodgerBlue, FillOpacity = 35, ShowConfidenceBand = true },
            "AutoTimeCycle" => new AutoTimeCycleObject { FillColor = global::Avalonia.Media.Colors.DodgerBlue, FillOpacity = 35, ShowPeriodLabel = true },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        if (obj.Points.Count == 0)
        {
            obj.Points.Add(new ChartPoint(Start.AddDays(1), 90m));
            obj.Points.Add(new ChartPoint(Start.AddDays(kind == "AutoTimeCycle" ? 32 : 8), 100m));
        }
        while (obj.Points.Count > anchors) obj.Points.RemoveAt(obj.Points.Count - 1);
        obj.Color = alt ? global::Avalonia.Media.Colors.OrangeRed : global::Avalonia.Media.Colors.Lime;
        obj.Thickness = alt ? 3.5 : 2;
        switch (obj)
        {
            case ArimaProjectionObject p: AddPathData(p.ProjectedPath, p.UpperBandPath, p.LowerBandPath, pathCount); break;
            case FftProjectionObject p: AddPathData(p.ProjectedPath, p.UpperBandPath, p.LowerBandPath, pathCount); break;
            case HmmProjectionObject p: AddPathData(p.ProjectedPath, p.UpperBandPath, p.LowerBandPath, pathCount); break;
            case KalmanFilterProjectionObject p: AddPathData(p.ProjectedPath, p.UpperBandPath, p.LowerBandPath, pathCount); break;
            case ClothoidCurveProjectionObject p: AddPathData(p.ProjectedPath, p.UpperBandPath, p.LowerBandPath, pathCount); break;
            case AutoTimeCycleObject cycle:
                var candles = new StockAnalyzer.Core.Models.CoreCandleData[64];
                for (int i = 0; i < candles.Length; i++)
                {
                    decimal price = 100m + (decimal)(10 * Math.Sin(i * 2 * Math.PI / 8));
                    candles[i] = new(Start.AddDays(i), price, price + 1m, price - 1m, price, 1000);
                }
                cycle.Recalculate(candles);
                if (anchors >= 2) Assert.True(cycle.IsCalculated);
                break;
        }
        return obj;
    }

    private static GenericCoordinateTransform MatrixTransform(string kind)
    {
        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, Width, Height);
        int days = kind == "AutoTimeCycle" ? 80 : 20;
        transform.SetTimeMap(Enumerable.Range(0, days + 1).Select(i => Start.AddDays(i)).ToArray());
        transform.UpdateRange(Start, Start.AddDays(days), 80m, 120m);
        transform.SetIndexRange(0, days);
        return transform;
    }

    private static byte[] MatrixRender(Action<SKCanvas> draw, float dpi = 1f, bool clipped = false, Action<SKCanvas>? cachedDraw = null)
    {
        byte[] Render(bool cached)
        {
            using var bitmap = new SKBitmap((int)(Width * dpi), (int)(Height * dpi));
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(new SKColor(24, 31, 47));
            canvas.Scale(dpi);
            if (clipped) canvas.ClipRect(new SKRect(15, 11, Width - 23, Height - 17));
            if (cached)
            {
                using (ScopedRenderScratch.EnterFrame(canvas)) (cachedDraw ?? draw)(canvas);
            }
            else draw(canvas);
            return bitmap.Bytes;
        }
        // Fixed pixel oracles use Japanese numeric formatting, independent of the host culture.
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ja-JP");
            byte[] isolated = Render(false);
            byte[] reusable = Render(true);
            Assert.True(isolated.AsSpan().SequenceEqual(reusable), "Private/cache image mismatch");
            return isolated;
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void DrawingMatrixPreservesAllBeforePixels()
    {
        var fontSize = typeof(DrawingThemeContext).GetProperty(nameof(DrawingThemeContext.FontSize))!;
        var drawingSize = typeof(DrawingThemeContext).GetProperty(nameof(DrawingThemeContext.DrawingFontSize))!;
        var textColor = typeof(DrawingThemeContext).GetProperty(nameof(DrawingThemeContext.MainTextSkColor))!;
        var background = typeof(DrawingThemeContext).GetProperty(nameof(DrawingThemeContext.AppBackgroundColor))!;
        var properties = new[] { fontSize, drawingSize, textColor, background };
        var original = properties.Select(p => p.GetValue(null)).ToArray();
        void ApplyTheme(bool switched)
        {
            fontSize.SetValue(null, switched ? 15f : 11f);
            drawingSize.SetValue(null, switched ? 16f : 12f);
            textColor.SetValue(null, switched ? SKColors.Black : SKColors.White);
            background.SetValue(null, switched ? global::Avalonia.Media.Colors.White : global::Avalonia.Media.Colors.DarkSlateGray);
        }

        try
        {
            foreach (string kind in new[] { "Fibonacci", "Ichimoku", "AutoTimeCycle", "ARIMA", "FFT", "HMM", "Kalman", "Clothoid" })
            {
                ApplyTheme(false);
                var transform = MatrixTransform(kind);
                var a = MatrixObject(kind);
                var b = MatrixObject(kind, alt: true);
                CaptureMatrixImage(kind + "-normal", MatrixRender(c => a.Render(c, transform)));
                a.IsSelected = true;
                CaptureMatrixImage(kind + "-selected", MatrixRender(c => a.Render(c, transform)));
                CaptureMatrixImage(kind + "-empty", MatrixRender(c => MatrixObject(kind, anchors: 0).Render(c, transform)));
                CaptureMatrixImage(kind + "-oneAnchor", MatrixRender(c => MatrixObject(kind, anchors: 1).Render(c, transform)));
                if (kind is "ARIMA" or "FFT" or "HMM" or "Kalman" or "Clothoid")
                {
                    CaptureMatrixImage(kind + "-emptyPaths", MatrixRender(c => MatrixObject(kind, pathCount: 0).Render(c, transform)));
                    CaptureMatrixImage(kind + "-onePointPaths", MatrixRender(c => MatrixObject(kind, pathCount: 1).Render(c, transform)));
                }
                CaptureMatrixImage(kind + "-alternating", MatrixRender(c => { a.Render(c, transform); b.Render(c, transform); a.Render(c, transform); }));
                ApplyTheme(true);
                CaptureMatrixImage(kind + "-themeDpiClip", MatrixRender(c => a.Render(c, transform), 1.5f, true));
                if (kind is "ARIMA" or "FFT" or "HMM" or "Kalman" or "Clothoid")
                {
                    var shifted = new LinearCoordinateTransform(Start.AddDays(-8), Start.AddDays(18), 65m, 110m, Width, Height);
                    CaptureMatrixImage(kind + "-nestedDifferentObject", MatrixRender(c => a.Render(c, new ReenteringTransform(() => b.Render(c, shifted)))));
                }
            }
        }
        finally
        {
            for (int i = 0; i < properties.Length; i++) properties[i].SetValue(null, original[i]);
        }
    }

    [Fact]
    public void RlMatrixPreservesAllBeforePixels()
    {
        // Each mode replays the same stateful sequence from a separate native owner.
        using var renderer = new StockAnalyzer.Avalonia.Views.Chart.Renderers.RlQRenderer();
        using var cachedRenderer = new StockAnalyzer.Avalonia.Views.Chart.Renderers.RlQRenderer();
        var p = new StockAnalyzer.Avalonia.ViewModels.RlPresentation("model", "request", "maximum", "hold buy sell",
            "Q unit", "-1", "1", -1, 1, -0.1f, 0.5f, -0.5f, "Hold", "Buy", "Sell",
            StockAnalyzer.Core.Models.ReinforcementLearning.RlAction.Buy)
        { AnchorDate = Start.AddDays(8), CurrentPrice = 100m, EntryPrice = 98m, StopPrice = 88m, PositionQuantity = 3m, ActionLabel = "Buy" };
        var transform = MatrixTransform("RL");
        var area = new global::Avalonia.Rect(0, 0, Width, Height);
        foreach (var style in new[] { false, true })
        {
            var theme = style ? StockAnalyzer.Core.Theme.ThemeColors.Light : StockAnalyzer.Core.Theme.ThemeColors.Dark;
            var foreground = style ? SKColors.Black : SKColors.White;
            var dpi = style ? 1.5f : 1f;
            string label = style ? "lightDpiClip" : "dark";
            renderer.PreparePanel(p, 14, 12);
            renderer.PrepareHud(p, 14);
            cachedRenderer.PreparePanel(p, 14, 12);
            cachedRenderer.PrepareHud(p, 14);
            CaptureMatrixImage("RL-panel-" + label, MatrixRender(c => renderer.DrawPanel(c, area, p, 14, 12, foreground, SKColors.Gray, SKColors.Green, SKColors.Red), dpi, style, c => cachedRenderer.DrawPanel(c, area, p, 14, 12, foreground, SKColors.Gray, SKColors.Green, SKColors.Red)));
            CaptureMatrixImage("RL-hud-" + label, MatrixRender(c => renderer.DrawHud(c, area, p, 14, foreground), dpi, style, c => cachedRenderer.DrawHud(c, area, p, 14, foreground)));
            CaptureMatrixImage("RL-overlay-" + label, MatrixRender(c => renderer.DrawOverlay(c, area, p, transform, theme), dpi, style, c => cachedRenderer.DrawOverlay(c, area, p, transform, theme)));
            var noGuides = p with { EntryPrice = null, StopPrice = null, PositionQuantity = 0m, SelectedAction = StockAnalyzer.Core.Models.ReinforcementLearning.RlAction.Sell };
            CaptureMatrixImage("RL-overlay-noGuides-" + label, MatrixRender(c => renderer.DrawOverlay(c, area, noGuides, transform, theme), dpi, style, c => cachedRenderer.DrawOverlay(c, area, noGuides, transform, theme)));
            CaptureMatrixImage("RL-overlay-noAnchor-" + label, MatrixRender(c => renderer.DrawOverlay(c, area, p with { AnchorDate = null }, transform, theme), dpi, style, c => cachedRenderer.DrawOverlay(c, area, p with { AnchorDate = null }, transform, theme)));
        }
    }

    private static readonly Dictionary<string, string> BeforePixels = new()
    {
        ["AutoTimeCycle-nestedDifferentObject"] = "4E4C5E0E39095C02A02BAD2222B870BFAB0ED6FF168F40F9BBD28D52ED2DE3DB",
        ["AutoTimeCycle-nestedSameObject"] = "26709A279C8B5A9071DB7CC30F8A3757D36F5FD3B4C977451525F40E710EEAA8",
        ["Fibonacci-nestedDifferentObject"] = "A36898CC3A2F6DAEB620D6539CFBEBF79DC1AD82ABDE6AB46EE2B1DAE48F35F0",
        ["Fibonacci-nestedSameObject"] = "5EA4DA638859FD039803F0F18A9E7E9BDFF7DDC3D049445C9F304A50BF3C454F",
        ["Ichimoku-nestedDifferentObject"] = "320E349ACABA4D6A6AF961777C64AE20857DAC661C10EFDC8B953514AE2B247E",
        ["Ichimoku-nestedSameObject"] = "AD38CAC75B925EB3EF320928214BB2DBD382DC49415C6B7E0A0D8168A721013E",
        ["RL-after-transform-exception"] = "3E6250B5EBB8C91C629E74B73CEC2B1491C1700B1B5FA1EC25A749C8A26BCAF8",
        ["RL-nested-overlay"] = "9EFE93F9CCFCF93833170C2D5CF43BD563F891DC973C2A17A178D22454C4764E",
        ["RL-nested-panel"] = "B5A3823F4DF7A30399EFD28B4DB0C120A5C0A1DD4D6362A6C0FF355F4F33CC46",
        ["ARIMA-alternating"] = "B6FDE5DBB98FC481EB706D29C2CDE2215C6B7484F0ADE3530D82CB0166C13ED0",
        ["ARIMA-empty"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["ARIMA-emptyPaths"] = "3D9B2C170D7DFED2B58AB9E15D3BAA70ECC1C1C1269DDE69CB3E6B67B4F47564",
        ["ARIMA-nestedDifferentObject"] = "A15F537B291CEE4A0275D54D11F36940CB98A58194C3B7626416DED7E7A76EA9",
        ["ARIMA-normal"] = "1806C94ED5DC1EA4EB79CDF4654F371B5B6073942905E696673D1BB97DE4B6CD",
        ["ARIMA-oneAnchor"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["ARIMA-onePointPaths"] = "3D9B2C170D7DFED2B58AB9E15D3BAA70ECC1C1C1269DDE69CB3E6B67B4F47564",
        ["ARIMA-selected"] = "78EC034542409D3ECB54B41790FFF71BA840E96890ADB85BE9257F2A06975C7C",
        ["ARIMA-themeDpiClip"] = "0DD1DA3E0C6FAE667463BD2573695C73A96655B22899583792D8496B91E9B6F7",
        ["AutoTimeCycle-alternating"] = "E4824F53E9B0A108E7D59C9EA20EECA1550161F2D2FB658B61C265AC18863471",
        ["AutoTimeCycle-empty"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["AutoTimeCycle-normal"] = "BC262966CA444A4024686942CA2B3E6C0AC8789F71064DE4FB700A983A93D732",
        ["AutoTimeCycle-oneAnchor"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["AutoTimeCycle-selected"] = "E62C1CE71ABC3F3D6098A429AA37EAAD3E07A20BB5E4630BCBC17D6D2FD691AC",
        ["AutoTimeCycle-themeDpiClip"] = "FCCC0F8669CB385D10AD24267BABC95B26223F44FEA45F68B3F275E92056E227",
        ["Clothoid-alternating"] = "B6FDE5DBB98FC481EB706D29C2CDE2215C6B7484F0ADE3530D82CB0166C13ED0",
        ["Clothoid-empty"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["Clothoid-emptyPaths"] = "3D9B2C170D7DFED2B58AB9E15D3BAA70ECC1C1C1269DDE69CB3E6B67B4F47564",
        ["Clothoid-nestedDifferentObject"] = "A15F537B291CEE4A0275D54D11F36940CB98A58194C3B7626416DED7E7A76EA9",
        ["Clothoid-normal"] = "1806C94ED5DC1EA4EB79CDF4654F371B5B6073942905E696673D1BB97DE4B6CD",
        ["Clothoid-oneAnchor"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["Clothoid-onePointPaths"] = "3D9B2C170D7DFED2B58AB9E15D3BAA70ECC1C1C1269DDE69CB3E6B67B4F47564",
        ["Clothoid-selected"] = "78EC034542409D3ECB54B41790FFF71BA840E96890ADB85BE9257F2A06975C7C",
        ["Clothoid-themeDpiClip"] = "0DD1DA3E0C6FAE667463BD2573695C73A96655B22899583792D8496B91E9B6F7",
        ["FFT-alternating"] = "68D3D7C8C704DFDEAAA3CB1B7EDB9DE0116C2A7425F390596209FC6F624536A3",
        ["FFT-empty"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["FFT-emptyPaths"] = "C45567A261B71AD2738727B9EED9C2FA9A5E826CA2C9EC96B4E71EDC8561B495",
        ["FFT-nestedDifferentObject"] = "B03922DC1558F958D0BB024C13A8740C1A9D24A11C259F6E6736C99335C6524B",
        ["FFT-normal"] = "546097E732C3C7AAAE5CEE4474D341F35BD68BE8EE4A82D2F500EC9EEB0B0541",
        ["FFT-oneAnchor"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["FFT-onePointPaths"] = "C45567A261B71AD2738727B9EED9C2FA9A5E826CA2C9EC96B4E71EDC8561B495",
        ["FFT-selected"] = "10BC54898A9A03EA30149947FA294DDDCB8D9C91DD3FE1446441609A1C02A288",
        ["FFT-themeDpiClip"] = "C4232362EF9E7A8E0C7306B6682D06A66710586D6E82A00C3B41C234818E9128",
        ["Fibonacci-alternating"] = "D779805DF544CD55706E9E76720FA68B2E67F2533BA338FBBFB0F9E53DC52586",
        ["Fibonacci-empty"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["Fibonacci-normal"] = "8B76B58856C0AA489E2F0CDA47AA1C5DC14DE7A0432E1533008C1EA1535FD8E0",
        ["Fibonacci-oneAnchor"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["Fibonacci-selected"] = "295ADBF6FE3895501738B030E1DBBFC770113F0B85C66994BCE0DEB08C792FBD",
        ["Fibonacci-themeDpiClip"] = "BA68F3F29EA848C99ADCDBD9E668CEE21412211D8C9E1BF6910DA4F07EEB0486",
        ["HMM-alternating"] = "B6FDE5DBB98FC481EB706D29C2CDE2215C6B7484F0ADE3530D82CB0166C13ED0",
        ["HMM-empty"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["HMM-emptyPaths"] = "3D9B2C170D7DFED2B58AB9E15D3BAA70ECC1C1C1269DDE69CB3E6B67B4F47564",
        ["HMM-nestedDifferentObject"] = "A15F537B291CEE4A0275D54D11F36940CB98A58194C3B7626416DED7E7A76EA9",
        ["HMM-normal"] = "1806C94ED5DC1EA4EB79CDF4654F371B5B6073942905E696673D1BB97DE4B6CD",
        ["HMM-oneAnchor"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["HMM-onePointPaths"] = "3D9B2C170D7DFED2B58AB9E15D3BAA70ECC1C1C1269DDE69CB3E6B67B4F47564",
        ["HMM-selected"] = "78EC034542409D3ECB54B41790FFF71BA840E96890ADB85BE9257F2A06975C7C",
        ["HMM-themeDpiClip"] = "0DD1DA3E0C6FAE667463BD2573695C73A96655B22899583792D8496B91E9B6F7",
        ["Ichimoku-alternating"] = "BFA8F3EAE830E10CB9A44F7251014EE09D81F4C33A5C87B516398CE511BA4C14",
        ["Ichimoku-empty"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["Ichimoku-normal"] = "DAF16991A17E8907EBAF3A24E52C23B8441B69282B6A776DA8BA0F192E2B3847",
        ["Ichimoku-oneAnchor"] = "DAF16991A17E8907EBAF3A24E52C23B8441B69282B6A776DA8BA0F192E2B3847",
        ["Ichimoku-selected"] = "6C3AF1955724D024476A2190D0403715F3AFB94821EF6D7749CA8BDA0D13A8E6",
        ["Ichimoku-themeDpiClip"] = "C200FE6C50F30809D5D643FFC865579C908367200D7202C1ED09D1CDBBD2FED5",
        ["Kalman-alternating"] = "B6FDE5DBB98FC481EB706D29C2CDE2215C6B7484F0ADE3530D82CB0166C13ED0",
        ["Kalman-empty"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["Kalman-emptyPaths"] = "3D9B2C170D7DFED2B58AB9E15D3BAA70ECC1C1C1269DDE69CB3E6B67B4F47564",
        ["Kalman-nestedDifferentObject"] = "A15F537B291CEE4A0275D54D11F36940CB98A58194C3B7626416DED7E7A76EA9",
        ["Kalman-normal"] = "1806C94ED5DC1EA4EB79CDF4654F371B5B6073942905E696673D1BB97DE4B6CD",
        ["Kalman-oneAnchor"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["Kalman-onePointPaths"] = "3D9B2C170D7DFED2B58AB9E15D3BAA70ECC1C1C1269DDE69CB3E6B67B4F47564",
        ["Kalman-selected"] = "78EC034542409D3ECB54B41790FFF71BA840E96890ADB85BE9257F2A06975C7C",
        ["Kalman-themeDpiClip"] = "0DD1DA3E0C6FAE667463BD2573695C73A96655B22899583792D8496B91E9B6F7",
        ["RL-hud-dark"] = "9CEF48DAAE41AEC82B48D49E2ADD20834C5435DCF8132368076BEEFA9E9C7B45",
        ["RL-hud-lightDpiClip"] = "50129D6140817895BEA86B493F7B87848C1EEC945D98DDFCE1CD0666AC707659",
        ["RL-overlay-dark"] = "B01C1EDA541399B4902D92A91BC18D153E84574452315C0787F87CB156456A58",
        ["RL-overlay-lightDpiClip"] = "47796171CA726B7A81545E14D7B29E9212E756B382FA9B29DCBDD987955F1FAB",
        ["RL-overlay-noAnchor-dark"] = "2F969DB6A5EFF235D5B69C19507A958E802ED19B9A31F155862E244EFBA0E2FF",
        ["RL-overlay-noAnchor-lightDpiClip"] = "D996D63331D78E5C936FEFE24FBF33E7F0BFA57CFC5B994EC979EA882ED4B877",
        ["RL-overlay-noGuides-dark"] = "75E5F3CBF94D060E1285D8CC32C297191E3FF8B160C846D00912DE2A0820CA48",
        ["RL-overlay-noGuides-lightDpiClip"] = "746829889BBC1F6AF0C14C708E6377E26031D272E3EBCB5CBD78FF61B7383992",
        ["RL-panel-dark"] = "8DE5F055FEBADC9BB433986E2070B44429B3C1D36654B6D4B650F2FFFEC04DCE",
        ["RL-panel-lightDpiClip"] = "05A9E063D1AC8440D292B8624C515AE70E27FC9A300D1E403390706912F4AC5E",
    };

    private sealed class FrameProbe(Action<SKCanvas> draw)
        : FibonacciExpansionObject(new ChartPoint(Start.AddDays(1), 90m), new ChartPoint(Start.AddDays(7), 110m), new ChartPoint(Start.AddDays(10), 98m)), IChartObject
    {
        void IChartObject.Render(SKCanvas canvas, ICoordinateTransform transform) => draw(canvas);
    }

    private static readonly string[] DrawingKinds = { "Fibonacci", "Ichimoku", "AutoTimeCycle", "ARIMA", "FFT", "HMM", "Kalman", "Clothoid" };

    private static StockAnalyzer.Avalonia.ViewModels.RlPresentation OverlayPresentation() =>
        new("model", "request", "maximum", "hold buy sell",
            "Q unit", "-1", "1", -1, 1, -0.1f, 0.5f, -0.5f, "Hold", "Buy", "Sell",
            StockAnalyzer.Core.Models.ReinforcementLearning.RlAction.Buy)
        { AnchorDate = Start.AddDays(8), CurrentPrice = 100m, EntryPrice = 98m, StopPrice = 88m, PositionQuantity = 3m, ActionLabel = "Buy" };

    private static void AssertCachedOnce(ScopedRenderScratch.Counts before, ScopedRenderScratch.Counts after, string kind)
    {
        Assert.True(after.Paint == before.Paint && after.Path == before.Path && after.Dash == before.Dash,
            $"{kind}: new native wrapper creations: Paint={after.Paint - before.Paint}, Path={after.Path - before.Path}, Dash={after.Dash - before.Dash}");
        Assert.Equal(before.Cached + 1, after.Cached);
        Assert.Equal(before.Private, after.Private);
        Assert.Equal(before.Returned, after.Returned);
    }

    [global::Avalonia.Headless.XUnit.AvaloniaFact]
    public void ProductionChartCompositorWarm100FramesAreAllocationFreePerRenderer()
    {
        using var vm = new StockAnalyzer.Avalonia.ViewModels.ChartViewModel
        {
            Candles = Enumerable.Range(0, 64).Select(i => new StockAnalyzer.Core.Models.CoreCandleData(Start.AddDays(i), 100m, 110m, 90m, 105m, 1000)).ToList(),
            CurrentTool = DrawingTool.Pointer
        };
        vm.UpdateDrawingCoordinator();
        var targets = DrawingKinds.Select(kind => (Kind: kind, Object: MatrixObject(kind), Transform: MatrixTransform(kind))).ToArray();
        using var rl = new StockAnalyzer.Avalonia.Views.Chart.Renderers.RlQRenderer();
        var overlay = OverlayPresentation();
        var area = new global::Avalonia.Rect(0, 0, Width, Height);
        var rlTransform = MatrixTransform("RL");
        foreach (var item in targets) item.Object.IsSelected = true;
        int frames = 0;
        Exception? problem = null;
        string? stack = null;

        void Probe(SKCanvas canvas)
        {
            if (frames >= 101 || problem != null) return;
            try
            {
                Assert.Equal(1, ScopedRenderScratch.FrameDepth);
                Assert.Equal(0, ScopedRenderScratch.DrawDepth);
                Assert.True(ScopedRenderScratch.HasFrameCanvas);
                if (frames == 0)
                {
                    stack = new System.Diagnostics.StackTrace().ToString();
                    Assert.Contains("ChartDrawOperation.Render", stack);
                    Assert.Contains("ServerCompositor", stack);
                }
                foreach (var item in targets)
                {
                    var before = ScopedRenderScratch.ResourceCounts;
                    item.Object.Render(canvas, item.Transform);
                    var after = ScopedRenderScratch.ResourceCounts;
                    if (frames == 0)
                    {
                        output.WriteLine($"{item.Kind} warm Paint={after.Paint - before.Paint} Path={after.Path - before.Path} Dash={after.Dash - before.Dash}, Cached={after.Cached - before.Cached}");
                        Assert.Equal(before.Cached + 1, after.Cached);
                    }
                    else AssertCachedOnce(before, after, item.Kind);
                }
                var rlBefore = ScopedRenderScratch.ResourceCounts;
                rl.DrawOverlay(canvas, area, overlay, rlTransform, StockAnalyzer.Core.Theme.ThemeColors.Dark);
                var rlAfter = ScopedRenderScratch.ResourceCounts;
                if (frames == 0)
                {
                    output.WriteLine($"RL overlay warm Paint={rlAfter.Paint - rlBefore.Paint} Path={rlAfter.Path - rlBefore.Path} Dash={rlAfter.Dash - rlBefore.Dash}, Cached={rlAfter.Cached - rlBefore.Cached}");
                    Assert.Equal(rlBefore.Cached + 1, rlAfter.Cached);
                }
                else AssertCachedOnce(rlBefore, rlAfter, "RL overlay");
                Assert.Equal(0, ScopedRenderScratch.DrawDepth);
                if (frames == 100) CheckPrivatePaths(canvas, targets);
                frames++;
            }
            catch (Exception ex)
            {
                problem = ex;
            }
        }

        var chart = new StockAnalyzer.Avalonia.Views.Chart.ChartBaseControl { ViewModel = vm };
        var window = new global::Avalonia.Controls.Window { Width = 800, Height = 600, Content = chart };
        var probe = new FrameProbe(Probe);
        window.Show();
        try
        {
            Assert.True(vm.ObjectManager.AddObject(probe));
            if (!vm.LayerService.IsObjectRegistered(probe.Id))
                vm.LayerService.AddObjectToLayer(probe.Id, StockAnalyzer.Core.Models.Drawing.PanelKey.Main);
            for (int attempt = 0; attempt < 150 && frames < 101 && problem == null; attempt++)
            {
                chart.InvalidateVisual();
                window.UpdateLayout();
                global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var image = global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
            }
            Assert.Null(problem);
            Assert.Equal(101, frames);
            Assert.NotNull(stack);
            output.WriteLine(stack);
            foreach (string kind in DrawingKinds.Append("RL overlay"))
                output.WriteLine($"{kind}: 1 warm +100 actual product compositor frames; each measured Paint=0 Path=0 Dash=0; 100 cached leases, 0 private");
            Assert.Equal(0, ScopedRenderScratch.FrameDepth);
            Assert.Equal(0, ScopedRenderScratch.DrawDepth);
            Assert.False(ScopedRenderScratch.HasFrameCanvas);
        }
        finally
        {
            window.Close();
            chart.ViewModel = null;
        }
    }

    private void CheckPrivatePaths(SKCanvas canvas, (string Kind, IChartObject Object, GenericCoordinateTransform Transform)[] targets)
    {
        Assert.Equal(1, ScopedRenderScratch.FrameDepth);
        var outer = targets.Single(t => t.Kind == "Clothoid").Object;
        var different = targets.Single(t => t.Kind == "ARIMA").Object;
        var shifted = new LinearCoordinateTransform(Start.AddDays(-8), Start.AddDays(18), 65m, 110m, Width, Height);
        using var bitmap = new SKBitmap(Width, Height);
        using var offscreen = new SKCanvas(bitmap);

        void Check(Action draw, long cached, long privateCount, string label)
        {
            var before = ScopedRenderScratch.ResourceCounts;
            draw();
            var after = ScopedRenderScratch.ResourceCounts;
            Assert.Equal(cached, after.Cached - before.Cached);
            Assert.Equal(privateCount, after.Private - before.Private);
            Assert.Equal(privateCount, after.Returned - before.Returned);
            Assert.Equal(0, ScopedRenderScratch.DrawDepth);
            Assert.Equal(1, ScopedRenderScratch.FrameDepth);
            output.WriteLine($"{label}: cached={cached} private={privateCount} disposed={after.Returned - before.Returned}; Paint={after.Paint - before.Paint} Path={after.Path - before.Path} Dash={after.Dash - before.Dash}");
        }

        Check(() => outer.Render(canvas, new ReenteringTransform(() => outer.Render(canvas, shifted))), 1, 1, "nested-same-kind-same-canvas");
        Check(() => outer.Render(canvas, new ReenteringTransform(() => outer.Render(offscreen, shifted))), 1, 1, "nested-same-kind-other-canvas");
        Check(() => outer.Render(canvas, new ReenteringTransform(() => different.Render(canvas, shifted))), 1, 1, "nested-other-kind-same-canvas");
        Check(() => different.Render(offscreen, shifted), 0, 1, "same-thread-offscreen");
        Check(() =>
        {
            using (ScopedRenderScratch.EnterFrame(offscreen))
            {
                Assert.Equal(2, ScopedRenderScratch.FrameDepth);
                different.Render(offscreen, shifted);
                different.Render(canvas, shifted);
            }
        }, 0, 2, "nested-compositor-scope-retains-outer");
        Assert.True(ScopedRenderScratch.HasFrameCanvas);

        Check(() => outer.Render(canvas, new ReenteringTransform(() =>
        {
            Assert.Throws<InvalidOperationException>(() => different.Render(offscreen,
                new ReenteringTransform(() => throw new InvalidOperationException("controlled nested render failure"))));
        })), 1, 1, "private-exception-cleanup");

        Check(() => Assert.Throws<InvalidOperationException>(() =>
            outer.Render(canvas, new ReenteringTransform(() => throw new InvalidOperationException("controlled outer render failure")))), 1, 0, "cached-exception-cleanup");

        var warmed = ScopedRenderScratch.ResourceCounts;
        outer.Render(canvas, shifted);
        AssertCachedOnce(warmed, ScopedRenderScratch.ResourceCounts, "normal draw after exception");

        ScopedRenderScratch.Counts workerDelta = default;
        Exception? workerError = null;
        var worker = new System.Threading.Thread(() =>
        {
            try
            {
                using var workerBitmap = new SKBitmap(Width, Height);
                using var workerCanvas = new SKCanvas(workerBitmap);
                Assert.Equal(0, ScopedRenderScratch.FrameDepth);
                Assert.False(ScopedRenderScratch.HasFrameCanvas);
                var before = ScopedRenderScratch.ResourceCounts;
                different.Render(workerCanvas, shifted);
                var after = ScopedRenderScratch.ResourceCounts;
                workerDelta = new(after.Paint - before.Paint, after.Path - before.Path, after.Dash - before.Dash,
                    after.Cached - before.Cached, after.Private - before.Private, after.Returned - before.Returned);
                Assert.Equal(0, ScopedRenderScratch.DrawDepth);
            }
            catch (Exception ex) { workerError = ex; }
        }) { IsBackground = true };
        Check(() => different.Render(canvas, new ReenteringTransform(() =>
        {
            worker.Start();
            Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        })), 1, 0, "worker-during-active-outer");
        Assert.Null(workerError);
        Assert.Equal(0, workerDelta.Cached);
        Assert.Equal(1, workerDelta.Private);
        Assert.Equal(1, workerDelta.Returned);
        Assert.True(workerDelta.Paint > 0 && workerDelta.Path > 0 && workerDelta.Dash > 0);
        output.WriteLine($"two-thread/private: {workerDelta}");
    }


    private sealed class CallbackTransform : GenericCoordinateTransform, ICoordinateTransform
    {
        private readonly int _trigger;
        private readonly Action _callback;
        private int _calls;

        public CallbackTransform(string kind, int trigger, Action callback)
            : base(ChartAxisMode.GaplessTime, Width, Height)
        {
            _trigger = trigger;
            _callback = callback;
            int days = kind == "AutoTimeCycle" ? 80 : 20;
            SetTimeMap(Enumerable.Range(0, days + 1).Select(i => Start.AddDays(i)).ToArray());
            UpdateRange(Start, Start.AddDays(days), 80m, 120m);
            SetIndexRange(0, days);
        }

        public bool Triggered => _calls >= _trigger;
        private void Tick() { if (++_calls == _trigger) _callback(); }
        global::Avalonia.Point ICoordinateTransform.ChartToScreen(ChartPoint point) { Tick(); return base.ChartToScreen(point); }
        double ICoordinateTransform.GetXFromIndex(double index) { Tick(); return base.GetXFromIndex(index); }
        double ICoordinateTransform.GetXFromTime(DateTime date) { Tick(); return base.GetXFromTime(date); }
        double ICoordinateTransform.GetYFromPrice(decimal price) { Tick(); return base.GetYFromPrice(price); }
    }

    [Fact]
    public void SupplementalNestedAndExceptionPixels()
    {
        foreach (string kind in new[] { "Fibonacci", "Ichimoku", "AutoTimeCycle" })
        {
            foreach (bool sameObject in new[] { false, true })
            {
                CaptureMatrixImage(kind + (sameObject ? "-nestedSameObject" : "-nestedDifferentObject"), MatrixRender(canvas =>
                {
                    var outer = MatrixObject(kind);
                    var inner = sameObject ? outer : MatrixObject(kind, alt: true);
                    var shifted = MatrixTransform(kind);
                    shifted.SetIndexRange(2, kind == "AutoTimeCycle" ? 82 : 22);
                    var trigger = new CallbackTransform(kind, kind == "AutoTimeCycle" ? 4 : 2, () => inner.Render(canvas, shifted));
                    outer.Render(canvas, trigger);
                    Assert.True(trigger.Triggered);
                }));
            }
        }

        var p = OverlayPresentation();
        var p2 = p with { CurrentPrice = 105m, SelectedAction = StockAnalyzer.Core.Models.ReinforcementLearning.RlAction.Sell, ActionLabel = "Sell" };
        var area = new global::Avalonia.Rect(0, 0, Width, Height);
        var theme = StockAnalyzer.Core.Theme.ThemeColors.Dark;
        foreach (bool nestedPanel in new[] { false, true })
        {
            CaptureMatrixImage("RL-nested-" + (nestedPanel ? "panel" : "overlay"), MatrixRender(canvas =>
            {
                using var renderer = new StockAnalyzer.Avalonia.Views.Chart.Renderers.RlQRenderer();
                renderer.PreparePanel(p, 14, 12);
                renderer.PrepareHud(p, 14);
                void Panel() => renderer.DrawPanel(canvas, area, p, 14, 12, SKColors.White, SKColors.Gray, SKColors.Green, SKColors.Red);
                var trigger = new CallbackTransform("RL", 3, () =>
                {
                    if (nestedPanel) Panel();
                    else
                    {
                        renderer.DrawOverlay(canvas, area, p2, MatrixTransform("RL"), theme);
                        Panel();
                    }
                });
                renderer.DrawOverlay(canvas, area, p, trigger, theme);
                Assert.True(trigger.Triggered);
                Panel();
            }));
        }

        CaptureMatrixImage("RL-after-transform-exception", MatrixRender(canvas =>
        {
            using var renderer = new StockAnalyzer.Avalonia.Views.Chart.Renderers.RlQRenderer();
            renderer.PreparePanel(p, 14, 12);
            renderer.PrepareHud(p, 14);
            var trigger = new CallbackTransform("RL", 3, () => throw new InvalidOperationException("controlled transform failure"));
            Assert.Throws<InvalidOperationException>(() => renderer.DrawOverlay(canvas, area, p, trigger, theme));
            Assert.True(trigger.Triggered);
            canvas.Restore(); // Both old and new overlay leave the same pre-existing canvas save on transform failure.
            renderer.DrawPanel(canvas, area, p, 14, 12, SKColors.White, SKColors.Gray, SKColors.Green, SKColors.Red);
        }));
    }
}
