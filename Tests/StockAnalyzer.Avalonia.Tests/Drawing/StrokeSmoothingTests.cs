using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Settings;
using Xunit;
using Point = global::Avalonia.Point;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class StrokeSmoothingTests
{
    private static ICoordinateTransform CreateTransform(int width = 400, int height = 300)
    {
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return new LinearCoordinateTransform(start, start.AddDays(100), 100m, 200m, width, height);
    }

    [Fact]
    public void LegacyDefaultMode_MatchesRawStrokeRendering_WithZeroSmoothing()
    {
        ICoordinateTransform transform = CreateTransform();
        var rawPoints = new[]
        {
            transform.ScreenToChart(new Point(20, 40)),
            transform.ScreenToChart(new Point(80, 120)),
            transform.ScreenToChart(new Point(140, 45)),
            transform.ScreenToChart(new Point(220, 180))
        };

        using var objDefault = new FreehandObject(rawPoints);
        using var objExplicitNone = new FreehandObject(rawPoints)
        {
            SmoothingMode = StrokeSmoothingMode.None,
            SimplificationEpsilonPx = 0.0
        };

        Assert.Equal(StrokeSmoothingMode.None, objDefault.SmoothingMode);
        Assert.Equal(0.0, objDefault.SimplificationEpsilonPx);

        using var bmpA = new SKBitmap(400, 300);
        using var bmpB = new SKBitmap(400, 300);

        using (var canvas = new SKCanvas(bmpA))
        {
            canvas.Clear(SKColors.Transparent);
            objDefault.Render(canvas, transform);
        }
        using (var canvas = new SKCanvas(bmpB))
        {
            canvas.Clear(SKColors.Transparent);
            objExplicitNone.Render(canvas, transform);
        }

        Assert.Equal(bmpA.Pixels, bmpB.Pixels);
        Assert.Equal(0, objDefault.CacheRebuildCount);
    }

    [Fact]
    public void OptInSmoothing_PreservesRawPointsImmutably_AndToggleBackToNoneRestoresRawPixels()
    {
        ICoordinateTransform transform = CreateTransform();
        var rawPoints = new[]
        {
            transform.ScreenToChart(new Point(20, 200)),
            transform.ScreenToChart(new Point(90, 201)),
            transform.ScreenToChart(new Point(150, 199)),
            transform.ScreenToChart(new Point(220, 60)),
            transform.ScreenToChart(new Point(320, 180))
        };
        ChartPoint[] snapshot = rawPoints.ToArray();

        using var obj = new FreehandObject(rawPoints);
        using var rawBitmap = new SKBitmap(400, 300);
        using var smoothedBitmap = new SKBitmap(400, 300);
        using var revertedBitmap = new SKBitmap(400, 300);

        using (var canvas = new SKCanvas(rawBitmap))
        {
            canvas.Clear(SKColors.Transparent);
            obj.Render(canvas, transform);
        }

        obj.ApplySmoothingSettings(new StrokeSmoothingSettings(
            StrokeSmoothingMode.CatmullRomCentripetal,
            StrokeSimplificationDomain.ScreenPixels,
            SimplificationEpsilonPx: 4.0,
            Tension: 0.0,
            CornerAngleThresholdDeg: null));

        using (var canvas = new SKCanvas(smoothedBitmap))
        {
            canvas.Clear(SKColors.Transparent);
            obj.Render(canvas, transform);
        }

        Assert.Equal(snapshot, obj.Points);
        Assert.True(obj.LastRenderedSimplifiedPointCount < snapshot.Length);
        Assert.NotEqual(rawBitmap.Pixels, smoothedBitmap.Pixels);

        obj.ApplySmoothingSettings(StrokeSmoothingSettings.Default);
        using (var canvas = new SKCanvas(revertedBitmap))
        {
            canvas.Clear(SKColors.Transparent);
            obj.Render(canvas, transform);
        }

        Assert.Equal(rawBitmap.Pixels, revertedBitmap.Pixels);
        Assert.Equal(snapshot, obj.Points);
    }

    [Fact]
    public void IterativeRdpSimplifier_HandlesCollinearNoiseAndMaxStrokeSamplesWithoutRecursionOverflow()
    {
        int n = DrawingInteractionLimits.MaxStrokeSamples;
        var input = new SKPoint[n];
        var output = new SKPoint[n];

        for (int i = 0; i < n; i++)
        {
            float y = i % 2 == 0 ? 50.0f : 50.5f;
            input[i] = new SKPoint(i * 0.1f, y);
        }

        int simplifiedCount = StrokeSimplifier.Simplify(input, output, epsilonPx: 2.0);
        Assert.Equal(2, simplifiedCount);
        Assert.Equal(input[0], output[0]);
        Assert.Equal(input[^1], output[simplifiedCount - 1]);
    }

    [Fact]
    public void CornerPreservation_MaintainsSharpVertexInsteadOfOvershooting()
    {
        var input = new SKPoint[]
        {
            new(10, 100),
            new(40, 100),
            new(70, 100),
            new(100, 100), // Sharp 90-degree corner
            new(100, 70),
            new(100, 40),
            new(100, 10)
        };

        var output = new SKPoint[input.Length];
        var isCorner = new bool[input.Length];
        int kept = StrokeSimplifier.Simplify(input, output, epsilonPx: 0.5, cornerAngleThresholdDeg: 110.0, isCorner);

        Assert.Equal(3, kept);
        Assert.Equal(new SKPoint(100, 100), output[1]);
        Assert.True(isCorner[1]);

        using var path = new SKPath();
        BezierSplineMath.BuildCentripetalCatmullRomSplinePath(path, output.AsSpan(0, 2), tension: 0.0, emitInitialMoveTo: true);
        BezierSplineMath.BuildCentripetalCatmullRomSplinePath(path, output.AsSpan(1, 2), tension: 0.0, emitInitialMoveTo: false);
        Assert.Equal(new SKRect(10, 10, 100, 100), path.TightBounds);
    }

    [Fact]
    public void CentripetalCatmullRom_EliminatesOvershootLoopOnUnevenSpacing()
    {
        // Tight cluster followed by a wide jump triggers a loop in uniform Catmull-Rom, whereas centripetal stays bounded.
        var uneven = new SKPoint[]
        {
            new(10, 50),
            new(12, 50),
            new(13, 52),
            new(200, 52)
        };

        using var centripetal = new SKPath();
        BezierSplineMath.BuildCentripetalCatmullRomSplinePath(centripetal, uneven, tension: 0.0);
        SKRect bounds = centripetal.TightBounds;
        Assert.True(bounds.Left >= 9.0f && bounds.Right <= 201.0f);
        Assert.True(bounds.Top >= 45.0f && bounds.Bottom <= 58.0f);
    }

    [Fact]
    public void CacheReuseAndInvalidation_RebuildsOnlyOnPointsSettingsOrTransformChange()
    {
        ICoordinateTransform transform = CreateTransform(400, 300);
        using var obj = new FreehandObject(new[]
        {
            transform.ScreenToChart(new Point(20, 40)),
            transform.ScreenToChart(new Point(80, 120)),
            transform.ScreenToChart(new Point(140, 45)),
            transform.ScreenToChart(new Point(220, 180))
        })
        {
            SmoothingMode = StrokeSmoothingMode.CatmullRomCentripetal,
            SimplificationEpsilonPx = 1.5
        };

        using var surface = SKSurface.Create(new SKImageInfo(400, 300));
        obj.Render(surface.Canvas, transform);
        Assert.Equal(1, obj.CacheRebuildCount);

        // Second render on identical state hits cache with 0 rebuilds.
        obj.Render(surface.Canvas, transform);
        Assert.Equal(1, obj.CacheRebuildCount);

        // Zoom/resize invalidates cache cleanly.
        ICoordinateTransform zoomed = CreateTransform(800, 600);
        obj.Render(surface.Canvas, zoomed);
        Assert.Equal(2, obj.CacheRebuildCount);

        // Setting change invalidates cache.
        obj.SmoothingMode = StrokeSmoothingMode.CatmullRomUniform;
        obj.Render(surface.Canvas, zoomed);
        Assert.Equal(3, obj.CacheRebuildCount);

        // HitTest uses cached smoothed geometry without false rebuilds on same transform.
        Point nearCurve = zoomed.ChartToScreen(obj.Points[1]);
        Assert.True(obj.HitTest(nearCurve, zoomed, tolerance: 8.0));
        Assert.Equal(3, obj.CacheRebuildCount);
    }

    [Fact]
    public void DrawingDocumentCodec_RoundtripsFreehandSmoothingProperties()
    {
        ICoordinateTransform transform = CreateTransform();
        var manager = new ChartObjectManager();
        var obj = new FreehandObject(new[]
        {
            transform.ScreenToChart(new Point(10, 50)),
            transform.ScreenToChart(new Point(60, 80)),
            transform.ScreenToChart(new Point(120, 30))
        });
        obj.ApplySmoothingSettings(new StrokeSmoothingSettings(
            StrokeSmoothingMode.CatmullRomCentripetal,
            StrokeSimplificationDomain.NormalizedViewport,
            SimplificationEpsilonPx: 3.5,
            Tension: 0.25,
            CornerAngleThresholdDeg: 105.0));
        manager.AddObject(obj);

        DrawingDocumentState captured = DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("AAPL", TimeframeType.Daily), revision: 2);
        string json = DrawingDocumentCodec.SerializeToJson(captured);
        DrawingDocumentState deserialized = DrawingDocumentCodec.DeserializeFromJson(json);

        using MaterializedDrawingDocument materialized = DrawingDocumentCodec.Materialize(deserialized);
        FreehandObject restored = Assert.IsType<FreehandObject>(Assert.Single(materialized.Objects[ChartDrawingContextType.Standard]));
        Assert.Equal(StrokeSmoothingMode.CatmullRomCentripetal, restored.SmoothingMode);
        Assert.Equal(StrokeSimplificationDomain.NormalizedViewport, restored.SimplificationDomain);
        Assert.Equal(3.5, restored.SimplificationEpsilonPx);
        Assert.Equal(0.25, restored.SmoothingTension);
        Assert.Equal(105.0, restored.CornerAngleThresholdDeg);
        Assert.Equal(3, restored.Points.Count);
    }
}
