using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Reflection;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Models.Drawing;
using Avalonia.Media;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Tests.Common;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Core.Models.GeometricPattern;
using StockAnalyzer.Core.Theme;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

[Collection("DrawingThemeContext State")]
public sealed class DrawingAllocationAndRenderParityTests
{
    private const int Width = 800;
    private const int Height = 600;
    private static readonly DateTime T1 = new(2026, 1, 1);
    private static readonly DateTime T2 = new(2026, 1, 11);
    private static readonly DateTime T3 = new(2026, 1, 8, 12, 0, 0);
    private static readonly DateTime QueryTime = new(2026, 1, 6, 12, 0, 0);
    private static readonly Color TestColor = Color.FromArgb(255, 64, 160, 240);

    private readonly ITestOutputHelper _output;

    public DrawingAllocationAndRenderParityTests(ITestOutputHelper output) => _output = output;

    private static GenericCoordinateTransform CreateGenericTransform()
    {
        var transform = new GenericCoordinateTransform(ChartAxisMode.Time, Width, Height);
        transform.UpdateRange(T1.AddDays(-5), T1.AddDays(60), 80m, 140m);
        return transform;
    }

    private static LinearCoordinateTransform CreateLinearTransform() =>
        new(T1.AddDays(-5), T1.AddDays(60), 80m, 140m, Width, Height);

    private static List<CoreCandleData> CreateSampleCandles()
    {
        var candles = new List<CoreCandleData>(10);
        for (int i = 0; i < 10; i++)
        {
            decimal p = 100m + i * 2m;
            candles.Add(new CoreCandleData(T1.AddDays(i), p, p + 3m, p - 2m, p + 1m, 1000 + i * 100));
        }
        return candles;
    }

    private static PitchforkObject CreatePitchfork() =>
        new(new ChartPoint(T1, 100m), new ChartPoint(T1.AddDays(10), 130m), new ChartPoint(T1.AddDays(20), 90m))
        {
            Color = TestColor,
            Thickness = 2.0,
            PitchforkType = PitchforkType.Schiff
        };

    private static AnchoredVwapObject CreateAnchoredVwap()
    {
        var obj = new AnchoredVwapObject(new ChartPoint(T1, 100m))
        {
            Color = TestColor,
            Thickness = 2.0
        };
        obj.Recalculate(CreateSampleCandles());
        return obj;
    }

    private static HorizontalLineObject CreateHorizontalLine(DrawingStrokeStyle strokeStyle = DrawingStrokeStyle.Dash) =>
        new(new ChartPoint(T1, 110m))
        {
            Color = TestColor,
            Thickness = 2.0,
            StrokeStyle = strokeStyle
        };

    private static FibonacciTimeZoneObject CreateFibonacciTimeZone() =>
        new(new ChartPoint(T1, 100m), new ChartPoint(T1.AddDays(5), 110m))
        {
            Color = TestColor,
            Thickness = 2.0
        };

    private static string RenderPngSha256(IChartObject obj, ICoordinateTransform transform)
    {
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);
        obj.Render(canvas, transform);
        using var image = surface.Snapshot();
        using var pngData = image.Encode(SKEncodedImageFormat.Png, 100);
        return Convert.ToHexString(SHA256.HashData(pngData.AsSpan()));
    }

    private const int FrameWidth = 240, FrameHeight = 160, Warmup = 32, Frames = 256;
    private static readonly SKRect ProbeClip = new(9, 7, 229, 153);
    private static LinearCoordinateTransform ProbeTransform() =>
        new(T1.AddDays(-1), T1.AddDays(16), 75m, 135m, FrameWidth, FrameHeight);

    private static List<StockAnalyzer.Core.Models.Point> Line(int n, int offset)
    {
        var points = new List<StockAnalyzer.Core.Models.Point>(n);
        for (int i = 0; i < n; i++)
            points.Add(new(T1.AddDays(i * 2).Ticks, 100 + offset + i * (i % 2 == 0 ? 1 : -1)));
        return points;
    }

    private static IChartObject CreateProbeObject(string kind) => kind switch
    {
        "Multi" => new SsaMultiComponentObject(),
        "Projection" => new SsaProjectionObject(),
        _ => new GeometricPatternObject()
    };

    private static void SetProbeData(IChartObject obj, string paths, bool dark, bool selected)
    {
        var theme = dark ? ThemeColors.Dark : ThemeColors.Light;
        static Color ColorOf(IndicatorColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);
        obj.Color = ColorOf(theme.AxisText);
        obj.IsSelected = selected;
        obj.AnchorPointIndex = dark ? 1 : 0;
        obj.Thickness = dark ? 0.8 : 2.75;
        int n = paths == "Empty" ? 0 : 6;
        int lower = paths switch { "ShortLower" => 3, "LongLower" => 8, "SingleLower" => 1, _ => n };
        bool band = paths != "Off";
        if (obj.Points.Count == 0)
        {
            obj.Points.Add(new(T1, 109m));
            if (obj is not GeometricPatternObject) obj.Points.Add(new(T2, 105m));
        }
        switch (obj)
        {
            case SsaMultiComponentObject multi:
                multi.FillOpacity = dark ? 44 : 18;
                multi.FillColor = ColorOf(theme.Bullish);
                multi.ShowNoiseBand = band;
                multi.TrendColor = ColorOf(theme.Bearish);
                multi.PrimaryCycleColor = ColorOf(theme.Bullish);
                multi.CompositeColor = ColorOf(theme.Crosshair);
                multi.NoiseBandColor = ColorOf(theme.AxisText);
                multi.TrendPath = Line(n, 1); multi.PrimaryCyclePath = Line(n, 4);
                multi.CompositePath = Line(n, -1);
                multi.UpperNoiseBandPath = Line(n, 8); multi.LowerNoiseBandPath = Line(lower, -7);
                break;
            case SsaProjectionObject projection:
                projection.FillOpacity = dark ? 44 : 18;
                projection.FillColor = ColorOf(theme.Bullish);
                projection.ShowConfidenceBand = band;
                projection.ReconstructedPath = Line(n, 3); projection.ProjectedPath = Line(n, 0);
                projection.UpperBandPath = Line(n, 8); projection.LowerBandPath = Line(lower, -7);
                break;
            case GeometricPatternObject geometry:
                geometry.Formations = n == 0 ? Array.Empty<DetectedFormation>() :
                [
                    new(GeometricFormationType.Pennant, 0, 10, -0.25, 114, 0.3, 102, 0.83, false, T1, T2) { IsBrokenOut = true },
                    new(GeometricFormationType.AscendingChannel, 0, 8, 0.3, 108, 0.3, 96, 0.75, false, T1.AddDays(4), T1.AddDays(12)) { IsBrokenOut = true }
                ];
                break;
        }
    }

    private const BindingFlags InstanceFields = BindingFlags.NonPublic | BindingFlags.Instance;
    private static object ResourceOwner(IChartObject obj) =>
        obj.GetType().GetField("_renderer", InstanceFields)?.GetValue(obj) ?? obj;

    private static SKNativeObject[] Handles(object owner, BindingFlags flags) =>
        owner.GetType().GetFields(flags).Where(f => typeof(SKNativeObject).IsAssignableFrom(f.FieldType))
            .Select(f => (SKNativeObject)f.GetValue(owner)!).ToArray();

    private static nint[] Addresses(IEnumerable<SKNativeObject> handles) => handles.Select(h => h.Handle).ToArray();

    private static void Invalidate(IChartObject obj)
    {
        switch (obj)
        {
            case SsaMultiComponentObject multi: multi.InvalidateCache(); break;
            case SsaProjectionObject projection: projection.InvalidateCache(); break;
            case GeometricPatternObject geometry: geometry.InvalidateCache(); break;
            default: throw new ArgumentOutOfRangeException(nameof(obj));
        }
    }

    [Theory]
    [InlineData("Multi")]
    [InlineData("Projection")]
    [InlineData("Geometry")]
    public void NativeOwners_ManagerRemovalAndDocumentDisposalReleaseAllHandles(string kind)
    {
        var obj = CreateProbeObject(kind);
        using var cleanup = (IDisposable)obj;
        SetProbeData(obj, "Equal", false, true);
        var manager = new ChartObjectManager();
        Assert.True(manager.AddObject(obj));
        var state = DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("TEST", TimeframeType.Daily), 1);
        using var document = DrawingDocumentCodec.Materialize(state);
        var restored = Assert.Single(document.Objects[ChartDrawingContextType.Standard]);
        var origHandles = Handles(ResourceOwner(obj), InstanceFields);
        var otherHandles = Handles(ResourceOwner(restored), InstanceFields);
        var shared = Handles(ResourceOwner(obj), BindingFlags.NonPublic | BindingFlags.Static);
        var effects = Addresses(shared);
        Assert.All(effects, h => Assert.NotEqual(0, h));
        Assert.Empty(Addresses(origHandles).Intersect(Addresses(otherHandles)));
        using var surface = SKSurface.Create(new SKImageInfo(FrameWidth, FrameHeight));
        var t = ProbeTransform();
        obj.Render(surface.Canvas, t);
        Invalidate(obj);
        Assert.All(origHandles.OfType<SKPath>(), p => Assert.Equal(0, p.PointCount));
        obj.Render(surface.Canvas, t);
        Assert.Contains(origHandles.OfType<SKPath>(), p => p.PointCount > 0);
        Assert.True(manager.RemoveObject(obj.Id));
        Assert.All(origHandles, h => Assert.Equal(0, h.Handle));
        Assert.All(otherHandles, h => Assert.NotEqual(0, h.Handle));
        document.Dispose();
        document.Dispose();
        Assert.All(otherHandles, h => Assert.Equal(0, h.Handle));
        Assert.Equal(effects, Addresses(shared));
        foreach (var disposed in new[] { obj, restored })
        {
            ((IDisposable)disposed).Dispose();
            Invalidate(disposed);
            disposed.Render(null!, null!); // Must return before touching the canvas or transform.
        }
    }

    // The production transform is used for all math. The seam counts visits and can pause the first synchronous call.
    private sealed class ObservedTransform(Action<ChartPoint> observe) : LinearCoordinateTransform(
        T1.AddDays(-1), T1.AddDays(16), 75m, 135m, FrameWidth, FrameHeight), ICoordinateTransform
    {
        global::Avalonia.Point ICoordinateTransform.ChartToScreen(ChartPoint point)
        {
            observe(point);
            return base.ChartToScreen(point);
        }
    }

    [Fact]
    public void ProjectionBand_TransformsEachSampleOnceAndOnlyGrowsBelowCapacity()
    {
        using var obj = new SsaProjectionObject();
        using var surface = SKSurface.Create(new SKImageInfo(FrameWidth, FrameHeight));
        var visited = new List<ChartPoint>();
        var transform = new ObservedTransform(visited.Add);
        var owner = ResourceOwner(obj);
        float[] Buffer(string name) => (float[])owner.GetType().GetField(name, InstanceFields)!.GetValue(owner)!;
        int previousCapacity = 0;
        foreach ((int lower, bool enabled) in new[] { (3, true), (2, true), (5, true), (15, true), (60, false), (1, true) })
        {
            SetProbeData(obj, "Equal", false, false);
            obj.ShowConfidenceBand = enabled;
            obj.LowerBandPath = Line(lower, -7);
            var before = Buffer("_lowerX");
            visited.Clear();
            obj.Render(surface.Canvas, transform);
            var expected = new List<ChartPoint>(obj.Points);
            void Append(List<StockAnalyzer.Core.Models.Point> samples) => expected.AddRange(samples.Select(
                p => new ChartPoint(new DateTime((long)p.X), (decimal)p.Y)));
            Append(obj.ReconstructedPath);
            if (enabled && lower > 1) { Append(obj.UpperBandPath); Append(obj.LowerBandPath); }
            Append(obj.ProjectedPath);
            Assert.Equal(expected, visited);
            int capacity = enabled && lower > 1 ? Math.Max(lower, lower > previousCapacity ? previousCapacity * 2 : previousCapacity) : previousCapacity;
            Assert.Equal(capacity, Buffer("_lowerX").Length);
            Assert.Equal(capacity, Buffer("_lowerY").Length);
            if (capacity == previousCapacity) Assert.Same(before, Buffer("_lowerX"));
            previousCapacity = capacity;
        }
        obj.Dispose();
        Assert.Empty(Buffer("_lowerX"));
        Assert.Empty(Buffer("_lowerY"));
    }

    [Theory]
    [InlineData("Multi")]
    [InlineData("Projection")]
    [InlineData("Geometry")]
    public async Task NativeOwners_ConcurrentInvalidateAndDisposeRespectActiveRender(string kind)
    {
        var obj = CreateProbeObject(kind);
        using var lifetime = (IDisposable)obj;
        SetProbeData(obj, "Equal", false, true);
        var owner = ResourceOwner(obj);
        var gate = (NativeResourceGate)owner.GetType().GetField("_gate", InstanceFields)!.GetValue(owner)!;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var ready = new CountdownEvent(2);
        var timeout = TimeSpan.FromSeconds(10);
        using var surface = SKSurface.Create(new SKImageInfo(FrameWidth, FrameHeight));
        var transform = new ObservedTransform(_ =>
        {
            if (entered.IsSet) return;
            entered.Set();
            if (!release.Wait(timeout)) throw new TimeoutException("Test did not release render");
        });
        var render = Task.Run(() => obj.Render(surface.Canvas, transform));
        Task? invalidate = null, dispose = null;
        try
        {
            Assert.True(entered.Wait(timeout));
            bool available = Monitor.TryEnter(gate.SyncRoot);
            if (available) Monitor.Exit(gate.SyncRoot);
            Assert.False(available);
            invalidate = Task.Run(() => { ready.Signal(); Invalidate(obj); });
            dispose = Task.Run(() => { ready.Signal(); lifetime.Dispose(); });
            Assert.True(ready.Wait(timeout));
            Assert.False(gate.IsDisposed);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(render, invalidate ?? Task.CompletedTask, dispose ?? Task.CompletedTask).WaitAsync(timeout);
        }
        Assert.True(gate.IsDisposed);
        Invalidate(obj); lifetime.Dispose(); obj.Render(null!, null!);
    }

    [Fact]
    public void NativeOwners_CompareFixedFrames()
    {
        var info = new SKImageInfo(FrameWidth, FrameHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        var transform = ProbeTransform();
        canvas.ClipRect(ProbeClip);
        string environment = $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription}|{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}|{typeof(SKPaint).Assembly.GetName().Version}|{SkiaSharpVersion.Native}";
        _output.WriteLine($"P03ENV|{environment}|CPU raster BGRA8888/Premul {FrameWidth}x{FrameHeight} clip={ProbeClip} identity scale (96 DPI), PNG quality 100, warmup={Warmup}, measured={Frames}");
        var caseHashes = new System.Text.StringBuilder();
        bool savedTheme = DrawingThemeContext.IsDark;
        try
        {
            foreach (string kind in new[] { "Multi", "Projection", "Geometry" })
            {
                var obj = CreateProbeObject(kind);
                using var lifetime = obj as IDisposable;
                foreach (bool dark in new[] { false, true })
                foreach (bool selected in new[] { false, true })
                foreach (string paths in kind == "Geometry" ? new[] { "Equal", "Empty" } :
                         new[] { "Equal", "Off", "ShortLower", "LongLower", "SingleLower", "Empty" })
                {
                    DrawingThemeContext.SetIsDarkForTesting(dark);
                    var bg = (dark ? ThemeColors.Dark : ThemeColors.Light).ChartBackground;
                    var background = new SKColor(bg.R, bg.G, bg.B, bg.A);
                    SetProbeData(obj, paths, dark, selected);
                    void Draw() { canvas.Clear(background); obj.Render(canvas, transform); }
                    for (int i = 0; i < Warmup; i++) Draw();
                    var owner = ResourceOwner(obj);
                    var handles = Handles(owner, InstanceFields);
                    var dashes = Handles(owner, BindingFlags.NonPublic | BindingFlags.Static);
                    var ids = Addresses(handles.Concat(dashes));
                    Assert.Equal(kind == "Geometry" ? 3 : 6, handles.OfType<SKPaint>().Count());
                    Assert.Equal(kind switch { "Multi" => 4, "Projection" => 5, _ => 1 }, handles.OfType<SKPath>().Count());
                    Assert.Equal(kind == "Projection" ? 2 : 1, dashes.OfType<SKPathEffect>().Count());
                    Assert.All(ids, id => Assert.NotEqual(0, id));
                    long bytes = AllocationProbe.InCollectionFreeWindow(() => { for (int i = 0; i < Frames; i++) Draw(); });
                    Assert.True(bytes >= 0);
                    using var image = surface.Snapshot();
                    using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                    string sha = Convert.ToHexString(SHA256.HashData(png.AsSpan()));
                    _output.WriteLine($"P03|{kind}|{dark}|{selected}|{paths}|{bytes}|{Frames}|{sha}");
                    caseHashes.Append(sha);
                    Assert.Equal(0, bytes);
                    Assert.Equal(ids, Addresses(Handles(owner, InstanceFields).Concat(Handles(owner, BindingFlags.NonPublic | BindingFlags.Static))));

                    // Every backend can compare a mutable, warmed instance to a fresh one on the same surface.
                    var fresh = CreateProbeObject(kind);
                    using var freshLifetime = (IDisposable)fresh;
                    SetProbeData(fresh, paths, dark, selected);
                    canvas.Clear(background);
                    fresh.Render(canvas, transform);
                    using var reference = surface.Snapshot();
                    using var referencePng = reference.Encode(SKEncodedImageFormat.Png, 100);
                    Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(referencePng.AsSpan())));
                }
            }
            // Only this measured OS/backend has a pre-optimization golden. Never reuse it across platforms.
            if (environment == "Microsoft Windows 10.0.22631|X64|2.88.0.0|88.1")
                Assert.Equal("3253421B06189E4D37AE207FD900A4015EAE72FFF7B9793AD550F9AC953EBA29",
                    Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(caseHashes.ToString()))));
        }
        finally { DrawingThemeContext.SetIsDarkForTesting(savedTheme); }
    }


    [Fact]
    public void MeasureRenderAllocations_AndReportPngHashes()
    {
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height));
        SKCanvas canvas = surface.Canvas;
        var genericTransform = CreateGenericTransform();
        var linearTransform = CreateLinearTransform();

        var targets = new (string Name, IChartObject Obj, ICoordinateTransform Transform, long BaselineBytes, string ExpectedPngSha256)[]
        {
            ("PitchforkObject", CreatePitchfork(), genericTransform, 1688, "8C3E702660AA02CD90EE9CF7864F74F74958DCB367D3310A457C3EEEF267BAA0"),
            ("AnchoredVwapObject", CreateAnchoredVwap(), genericTransform, 1768, "2AC641451F163322E7882824C4585E113454B5E96587D13100FCAB677AFC86B1"),
            ("HorizontalLineObject", CreateHorizontalLine(DrawingStrokeStyle.Dash), genericTransform, 1688, "CD1C760EBFD1D14679F7EA6E80BFC8BCB7C399C795087200DDC17C7A04085FDA"),
            ("FibonacciTimeZoneObject", CreateFibonacciTimeZone(), linearTransform, 6056, "C39A8980780760782766BAFE61D26BACDC0F68B0D80BE9EB342327F756A552D4"),
        };

        foreach (var (name, obj, transform, baselineBytes, expectedPngSha256) in targets)
        {
            try
            {
                // Warmup JIT / static caches outside measurement.
                canvas.Clear(SKColors.Black);
                obj.Render(canvas, transform);

                long bytes = AllocationProbe.InCollectionFreeWindow(
                    () => obj.Render(canvas, transform),
                    () => canvas.Clear(SKColors.Black));

                string pngHash = RenderPngSha256(obj, transform);
                _output.WriteLine($"RENDER_PROBE | {name} | Before={baselineBytes} | After={bytes} | PNG_SHA256={pngHash}");
                Assert.True(bytes >= 0, $"Collection overlapped every sample for {name}");
                Assert.True(bytes < baselineBytes, $"{name} allocation ({bytes} B) should be less than baseline ({baselineBytes} B)");
                Assert.Equal(expectedPngSha256, pngHash);
            }
            finally
            {
                (obj as IDisposable)?.Dispose();
            }
        }
    }

    [Fact]
    public void CachedPaintRender_UpdatesMutablePropertiesBetweenFrames()
    {
        var genericTransform = CreateGenericTransform();
        using var line = CreateHorizontalLine(DrawingStrokeStyle.Solid);
        string solidHash = RenderPngSha256(line, genericTransform);

        line.StrokeStyle = DrawingStrokeStyle.Dash;
        string dashHash = RenderPngSha256(line, genericTransform);
        Assert.NotEqual(solidHash, dashHash);
        Assert.Equal("CD1C760EBFD1D14679F7EA6E80BFC8BCB7C399C795087200DDC17C7A04085FDA", dashHash);

        using var vwap = CreateAnchoredVwap();
        string firstVwapHash = RenderPngSha256(vwap, genericTransform);
        vwap.Color = Colors.Yellow;
        vwap.Thickness = 4.0;
        string secondVwapHash = RenderPngSha256(vwap, genericTransform);
        Assert.NotEqual(firstVwapHash, secondVwapHash);
    }

    [Fact]
    public void MeasureGetCalculatedValuesAllocations()
    {
        var p1 = new ChartPoint(T1, 100m);
        var p2 = new ChartPoint(T2, 150m);
        var p3 = new ChartPoint(T3, 130m);

        var pivot = new ClassicPivotPointsObject(new ChartPoint(new DateTime(2026, 9, 22, 10, 0, 0), 105m))
        {
            Period = PivotPeriod.Day
        };
        pivot.Recalculate(new List<CoreCandleData>
        {
            new(new DateTime(2026, 9, 21), 95m, 110m, 90m, 100m, 1000),
            new(new DateTime(2026, 9, 22), 100m, 115m, 98m, 105m, 1200),
            new(new DateTime(2026, 9, 23), 105m, 120m, 102m, 118m, 1500),
        });

        var targets = new (string Name, IDrawingCalculatedValuesProvider Provider, DateTime Ts, long BaselineBytes)[]
        {
            ("RayObject", new RayObject(p1, p2), QueryTime, 560),
            ("ArrowObject", new ArrowObject(p1, p2), QueryTime, 512),
            ("PriceLabelObject", new PriceLabelObject(p1), QueryTime, 360),
            ("VerticalLineObject", new VerticalLineObject(p1), QueryTime, 264),
            ("FibonacciRetracementObject", new FibonacciRetracementObject(p1, p2), QueryTime, 2408),
            ("FibonacciFanObject", new FibonacciFanObject(p1, p2), QueryTime, 1024),
            ("FibonacciExpansionObject", new FibonacciExpansionObject(p1, p2, p3), QueryTime, 1544),
            ("FibonacciChannelObject", new FibonacciChannelObject(p1, p2, p3), QueryTime, 1728),
            ("ParallelChannelObject", new ParallelChannelObject(p1, p2, p3), QueryTime, 696),
            ("GannFanObject", new GannFanObject(p1, p2), QueryTime, 2056),
            ("GannBoxObject", new GannBoxObject(p1, p2), QueryTime, 1992),
            ("ClassicPivotPointsObject", pivot, new DateTime(2026, 9, 22, 10, 0, 0), 1112),
        };

        foreach (var (name, provider, ts, baselineBytes) in targets)
        {
            try
            {
                // Warmup
                var warmupResult = provider.GetCalculatedValues(ts, 120m);
                Assert.IsType<DrawingCalculatedValue[]>(warmupResult);

                long bytes = AllocationProbe.InCollectionFreeWindow(
                    () => _ = provider.GetCalculatedValues(ts, 120m));

                _output.WriteLine($"VALUES_PROBE | {name} | Before={baselineBytes} | After={bytes}");
                Assert.True(bytes >= 0, $"Collection overlapped every sample for {name}");
                Assert.True(bytes < baselineBytes, $"{name} allocation ({bytes} B) should be less than baseline ({baselineBytes} B)");
            }
            finally
            {
                (provider as IDisposable)?.Dispose();
            }
        }
    }
}
