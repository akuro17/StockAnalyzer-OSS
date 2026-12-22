using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Rendering;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class VectorPathObjectTests
{
    [Fact]
    public void ChartObjectTypeRegistry_ResolvesVectorPathObject()
    {
        Type? resolved = ChartObjectTypeRegistry.Resolve(nameof(VectorPathObject));
        Assert.Equal(typeof(VectorPathObject), resolved);

        IChartObject instance = ChartObjectInstanceFactory.Create(resolved!);
        var vector = Assert.IsType<VectorPathObject>(instance);
        Assert.Equal(ChartObjectType.VectorPath, vector.Type);
    }

    [Fact]
    public void DrawingDocumentCodec_CaptureAndMaterialize_RoundtripsVectorPathObject()
    {
        var manager = new ChartObjectManager();
        var original = new VectorPathObject
        {
            CustomName = "Wave Envelope",
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Color = Colors.Orange,
            Thickness = 2.5,
            FillColor = Colors.DodgerBlue,
            FillOpacity = 0.4,
            IsFilled = true,
            FillRule = VectorPathFillRule.EvenOdd,
            LineCap = VectorPathLineCap.Round,
            LineJoin = VectorPathLineJoin.Bevel,
            MiterLimit = 6.0f,
            LineStyle = DrawingStrokeStyle.Dash,
            PanelIndex = -1,
            Transform = new VectorPathTransform(0.9, 0.0, 0.0, 0.9, 0.05, 0.05),
            Commands = new List<VectorPathCommand>
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.5)),
                VectorPathCommand.CubicTo(
                    VectorPathPoint.Viewport(0.3, 0.1),
                    VectorPathPoint.Viewport(0.7, 0.9),
                    VectorPathPoint.Viewport(0.9, 0.5)),
                VectorPathCommand.ArcTo(0.2, 0.2, 0.0, false, true, VectorPathPoint.Viewport(0.1, 0.5)),
                VectorPathCommand.Close()
            }
        };
        manager.AddObject(original);

        var key = new DrawingDocumentKey("NVDA", TimeframeType.Daily);
        DrawingDocumentState captured = DrawingDocumentCodec.Capture(manager, key, revision: 1);
        string json = DrawingDocumentCodec.SerializeToJson(captured);
        DrawingDocumentState roundtripped = DrawingDocumentCodec.DeserializeFromJson(json);

        using MaterializedDrawingDocument materialized = DrawingDocumentCodec.Materialize(roundtripped);
        IChartObject restoredBase = Assert.Single(materialized.Objects[ChartDrawingContextType.Standard]);
        VectorPathObject restored = Assert.IsType<VectorPathObject>(restoredBase);
        Assert.Equal("Wave Envelope", restored.CustomName);
        Assert.Equal(VectorPathCoordinateDomain.NormalizedViewport, restored.Domain);
        Assert.Equal(original.Thickness, restored.Thickness);
        Assert.Equal(VectorPathFillRule.EvenOdd, restored.FillRule);
        Assert.Equal(VectorPathLineCap.Round, restored.LineCap);
        Assert.Equal(VectorPathLineJoin.Bevel, restored.LineJoin);
        Assert.Equal(6.0f, restored.MiterLimit);
        Assert.Equal(DrawingStrokeStyle.Dash, restored.LineStyle);
        Assert.Equal(original.Transform, restored.Transform);
        Assert.Equal(4, restored.Commands.Count);
        Assert.Equal(VectorPathCommandKind.CubicTo, restored.Commands[1].Kind);
        Assert.Equal(VectorPathCommandKind.ArcTo, restored.Commands[2].Kind);
    }

    [Fact]
    public void RenderParity_VectorPathObjectMatchesAiVectorPathRenderer()
    {
        var pathObj = new VectorPathObject
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Color = Colors.Lime,
            Thickness = 2.0,
            FillColor = Colors.Lime,
            FillOpacity = 1.0,
            IsFilled = true,
            StrokeOpacity = 1.0,
            Commands = new List<VectorPathCommand>
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.2, 0.2)),
                VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.8, 0.2)),
                VectorPathCommand.ArcTo(0.15, 0.15, 0.0, false, true, VectorPathPoint.Viewport(0.8, 0.8)),
                VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.2, 0.8)),
                VectorPathCommand.Close()
            }
        };

        DateTime start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var transform = new LinearCoordinateTransform(start, start.AddDays(10), 100m, 200m, 120, 120);
        var viewportRect = new SKRect(0, 0, 120, 120);

        using var objBitmap = new SKBitmap(120, 120);
        using (var canvas = new SKCanvas(objBitmap))
        {
            canvas.Clear(SKColors.Black);
            pathObj.Render(canvas, transform);
        }

        using var headlessBitmap = new SKBitmap(120, 120);
        using (var canvas = new SKCanvas(headlessBitmap))
        {
            canvas.Clear(SKColors.Black);
            var res = AiVectorPathRenderer.Render(canvas, pathObj.ToDocument(), viewportRect);
            Assert.True(res.IsValid);
        }

        ReadOnlySpan<byte> a = objBitmap.GetPixelSpan();
        ReadOnlySpan<byte> b = headlessBitmap.GetPixelSpan();
        Assert.True(a.SequenceEqual(b));
    }

    [Fact]
    public void HitTestAndTranslate_SupportLargeCommandStreamsOverStackThreshold()
    {
        DateTime t0 = new(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var commands = new List<VectorPathCommand>(200)
        {
            VectorPathCommand.MoveTo(VectorPathPoint.Data(t0, 100m))
        };
        for (int i = 1; i < 200; i++)
        {
            commands.Add(VectorPathCommand.LineTo(VectorPathPoint.Data(t0.AddDays(i), 100m + (i % 10))));
        }

        using var pathObj = new VectorPathObject(VectorPathCoordinateDomain.DataTimePrice, commands)
        {
            Thickness = 2.0
        };
        var transform = new LinearCoordinateTransform(t0, t0.AddDays(200), 90m, 120m, 400, 200);

        global::Avalonia.Point onStart = transform.ChartToScreen(new ChartPoint(t0, 100m));
        Assert.True(pathObj.HitTest(onStart, transform, tolerance: 6.0));
        Assert.False(pathObj.HitTest(new global::Avalonia.Point(onStart.X, onStart.Y - 100.0), transform, tolerance: 4.0));

        pathObj.Translate(TimeSpan.FromDays(5), 10m);
        Assert.Equal(t0.AddDays(5), pathObj.Commands[0].Point!.Time);
        Assert.Equal(110m, pathObj.Commands[0].Point!.Price);
    }

    [Fact]
    public async Task ConcurrentRenderAndDispose_RespectsNativeResourceGate()
    {
        using var pathObj = new VectorPathObject
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Commands = new List<VectorPathCommand>
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.1)),
                VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.9, 0.9))
            }
        };

        DateTime start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var transform = new LinearCoordinateTransform(start, start.AddDays(5), 10m, 20m, 100, 100);

        using var surface = SKSurface.Create(new SKImageInfo(100, 100));
        Task renderLoop = Task.Run(() =>
        {
            for (int i = 0; i < 200; i++)
            {
                pathObj.Render(surface.Canvas, transform);
            }
        });
        Task disposeTask = Task.Run(() => pathObj.Dispose());

        await Task.WhenAll(renderLoop, disposeTask);
        pathObj.Render(surface.Canvas, transform);
    }

    [Fact]
    public void InPlaceCommandReplacement_WithSameCount_InvalidatesCachedPath()
    {
        using var pathObj = new VectorPathObject
        {
            Domain = VectorPathCoordinateDomain.NormalizedViewport,
            Color = Colors.Lime,
            Thickness = 4.0,
            Commands = new List<VectorPathCommand>
            {
                VectorPathCommand.MoveTo(VectorPathPoint.Viewport(0.1, 0.2)),
                VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.9, 0.2))
            }
        };

        DateTime start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var transform = new LinearCoordinateTransform(start, start.AddDays(5), 10m, 20m, 100, 100);

        using var firstBmp = new SKBitmap(100, 100);
        using (var c1 = new SKCanvas(firstBmp))
        {
            c1.Clear(SKColors.Transparent);
            pathObj.Render(c1, transform);
        }

        // Mutate element in-place without changing List<VectorPathCommand>.Count
        pathObj.Commands[1] = VectorPathCommand.LineTo(VectorPathPoint.Viewport(0.9, 0.8));

        using var secondBmp = new SKBitmap(100, 100);
        using (var c2 = new SKCanvas(secondBmp))
        {
            c2.Clear(SKColors.Transparent);
            pathObj.Render(c2, transform);
        }

        Assert.False(firstBmp.GetPixelSpan().SequenceEqual(secondBmp.GetPixelSpan()));
        Assert.True(pathObj.HitTest(new global::Avalonia.Point(50, 50), transform, tolerance: 6.0));
    }
}
