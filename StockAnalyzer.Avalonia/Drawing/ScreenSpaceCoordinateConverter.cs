using System;
using System.Collections.Generic;
using Avalonia;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Rendering;
using Point = global::Avalonia.Point;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Single Source of Truth for effective screen-space resolution and bidirectional
/// coordinate conversion between chart coordinates (time/index/volume, price) and
/// viewport-normalized screen coordinates ([0, 1]^2).
/// Guarantees atomic, pre-validated conversion with zero double-conversion.
/// </summary>
public static class ScreenSpaceCoordinateConverter
{
    public static bool IsEffectiveScreenSpace(IChartObject? obj, IDrawingLayerService? layerService)
    {
        if (obj == null) return false;
        if (obj.IsPinnedToChart) return true;
        return layerService?.GetLayerForObject(obj.Id)?.IsScreenSpace == true;
    }

    public static bool IsEffectiveScreenSpace(IChartObject? obj, DrawingLayerRecord? layer)
    {
        if (obj == null) return false;
        return obj.IsPinnedToChart || (layer?.IsScreenSpace == true);
    }

    public static bool CanConvertObject(IChartObject? obj, ICoordinateTransform? chartTransform)
    {
        if (obj == null || chartTransform == null) return false;
        if (obj.IsLocked) return false;
        if (DrawingDocumentCodec.IsGroupMember(obj)) return false;

        double w = chartTransform.CanvasWidth;
        double h = chartTransform.CanvasHeight;
        return double.IsFinite(w) && double.IsFinite(h) && w > 0.0 && h > 0.0;
    }

    public static Point ClampToCanvas(Point screenPoint, double canvasWidth, double canvasHeight)
    {
        double x = double.IsFinite(screenPoint.X) ? Math.Clamp(screenPoint.X, 0.0, canvasWidth) : 0.0;
        double y = double.IsFinite(screenPoint.Y) ? Math.Clamp(screenPoint.Y, 0.0, canvasHeight) : 0.0;
        return new Point(x, y);
    }

    /// <summary>
    /// Converts <paramref name="obj"/>'s coordinates between chart space and viewport-normalized
    /// screen space while keeping its current visual pixel position intact.
    /// Returns false without mutating the object if preconditions fail.
    /// </summary>
    public static bool TryConvertPoints(IChartObject? obj, ICoordinateTransform? chartTransform, bool toScreenSpace)
    {
        if (!CanConvertObject(obj, chartTransform))
        {
            return false;
        }

        double w = chartTransform!.CanvasWidth;
        double h = chartTransform.CanvasHeight;
        var screenTransform = new ScreenSpaceCoordinateTransform(w, h);

        if (obj is VectorPathObject vp)
        {
            return TryConvertVectorPath(vp, chartTransform, screenTransform, toScreenSpace, w, h);
        }

        int count = obj!.Points.Count;
        var converted = count > 0 ? new ChartPoint[count] : Array.Empty<ChartPoint>();

        if (toScreenSpace)
        {
            for (int i = 0; i < count; i++)
            {
                Point screenPt = chartTransform.ChartToScreen(obj.Points[i]);
                if (!double.IsFinite(screenPt.X) || !double.IsFinite(screenPt.Y))
                {
                    return false;
                }
                Point clamped = ClampToCanvas(screenPt, w, h);
                converted[i] = screenTransform.ScreenToChart(clamped);
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                Point screenPt = screenTransform.ChartToScreen(obj.Points[i]);
                if (!double.IsFinite(screenPt.X) || !double.IsFinite(screenPt.Y))
                {
                    return false;
                }
                converted[i] = chartTransform.ScreenToChart(screenPt);
            }
        }

        for (int i = 0; i < count; i++)
        {
            obj.Points[i] = converted[i];
        }

        if (obj is FreehandObject freehand)
        {
            freehand.OriginalControls = null;
            freehand.DeclarationViewport = toScreenSpace ? new ScreenSpaceCoordinateTransform(w, h) : null;
        }
        else if (obj is TextObject textObj)
        {
            textObj.OriginalControls = null;
            textObj.DeclarationViewport = toScreenSpace ? new ScreenSpaceCoordinateTransform(w, h) : null;
        }

        DrawingPinPolicy.SetDomain(obj, toScreenSpace);
        DrawingDocumentCodec.InvalidateTypedCache(obj);
        return true;
    }

    // Stage all conversions before a multi-object edit. The converter is the only place that
    // performs coordinate arithmetic, including path commands and declaration viewports.
    internal static bool TryStage(IChartObject source, ICoordinateTransform? transform, bool toScreen, out Action? apply)
    {
        apply = null;
        if (!CanConvertObject(source, transform)) return false;
        try
        {
            var staged = ChartObjectInstanceFactory.Create(source.GetType());
            using var lifetime = staged as IDisposable;
            staged.Points.Clear();
            staged.Points.AddRange(source.Points);
            if (source is VectorPathObject original && staged is VectorPathObject path)
            {
                path.Domain = original.Domain;
                path.Commands = original.Commands;
            }
            if (!TryConvertPoints(staged, transform, toScreen)) return false;
            apply = CaptureGeometry(staged, source, toScreen);
            return true;
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
            return false;
        }
    }

    internal static Action CaptureGeometry(IChartObject from, IChartObject to, bool screen)
    {
        var points = from.Points.ToArray();
        var commands = (from as VectorPathObject)?.Commands;
        var domain = (from as VectorPathObject)?.Domain;
        var controls = (from as FreehandObject)?.OriginalControls ?? (from as TextObject)?.OriginalControls;
        var viewport = (from as FreehandObject)?.DeclarationViewport ?? (from as TextObject)?.DeclarationViewport;
        return () =>
        {
            to.Points.Clear();
            to.Points.AddRange(points);
            if (to is VectorPathObject path && commands != null && domain.HasValue)
            {
                path.Commands = commands;
                path.Domain = domain.Value;
            }
            if (to is FreehandObject stroke)
            {
                stroke.OriginalControls = controls;
                stroke.DeclarationViewport = viewport;
            }
            if (to is TextObject text)
            {
                text.OriginalControls = controls;
                text.DeclarationViewport = viewport;
            }
            DrawingPinPolicy.SetDomain(to, screen);
            DrawingDocumentCodec.InvalidateTypedCache(to);
        };
    }

    private static bool TryConvertVectorPath(
        VectorPathObject vp,
        ICoordinateTransform chartTransform,
        ScreenSpaceCoordinateTransform screenTransform,
        bool toScreenSpace,
        double w,
        double h)
    {
        if (toScreenSpace && vp.Domain == VectorPathCoordinateDomain.NormalizedViewport)
        {
            return true;
        }
        if (!toScreenSpace && vp.Domain == VectorPathCoordinateDomain.DataTimePrice)
        {
            return true;
        }

        VectorPathPoint? ConvertPathPoint(VectorPathPoint? pt, out bool valid)
        {
            valid = true;
            if (pt == null) return null;

            if (toScreenSpace)
            {
                if (pt.Time is not { } time || pt.Price is not { } price)
                {
                    valid = false;
                    return null;
                }
                Point screenPt = chartTransform.ChartToScreen(new ChartPoint(time, price));
                if (!double.IsFinite(screenPt.X) || !double.IsFinite(screenPt.Y))
                {
                    valid = false;
                    return null;
                }
                var (nx, ny) = screenTransform.ScreenToNumeric(ClampToCanvas(screenPt, w, h));
                return VectorPathPoint.Viewport(nx, ny);
            }
            else
            {
                if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
                {
                    valid = false;
                    return null;
                }
                Point screenPt = screenTransform.NumericToScreen(pt.X, pt.Y);
                ChartPoint cp = chartTransform.ScreenToChart(screenPt);
                return VectorPathPoint.Data(cp.Time, cp.Price);
            }
        }

        var commands = vp.Commands;
        var convertedCommands = new List<VectorPathCommand>(commands.Count);
        for (int i = 0; i < commands.Count; i++)
        {
            var cmd = commands[i];
            var p = ConvertPathPoint(cmd.Point, out bool okP);
            var c1 = ConvertPathPoint(cmd.Control1, out bool okC1);
            var c2 = ConvertPathPoint(cmd.Control2, out bool okC2);
            if (!okP || !okC1 || !okC2)
            {
                return false;
            }
            convertedCommands.Add(cmd with { Point = p, Control1 = c1, Control2 = c2 });
        }

        var convertedPoints = new ChartPoint[vp.Points.Count];
        for (int i = 0; i < vp.Points.Count; i++)
        {
            Point s = toScreenSpace
                ? ClampToCanvas(chartTransform.ChartToScreen(vp.Points[i]), w, h)
                : screenTransform.ChartToScreen(vp.Points[i]);
            if (!double.IsFinite(s.X) || !double.IsFinite(s.Y))
            {
                return false;
            }
            convertedPoints[i] = toScreenSpace ? screenTransform.ScreenToChart(s) : chartTransform.ScreenToChart(s);
        }

        vp.Commands = convertedCommands;
        vp.Domain = toScreenSpace ? VectorPathCoordinateDomain.NormalizedViewport : VectorPathCoordinateDomain.DataTimePrice;
        for (int i = 0; i < convertedPoints.Length; i++)
        {
            vp.Points[i] = convertedPoints[i];
        }

        DrawingDocumentCodec.InvalidateTypedCache(vp);
        return true;
    }
}
