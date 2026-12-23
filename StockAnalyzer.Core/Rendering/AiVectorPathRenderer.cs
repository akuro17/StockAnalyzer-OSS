using System;
using System.Collections.Generic;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Struct-friendly coordinate projector used to build <see cref="SKPath"/> geometry without delegate
/// allocations inside frame render loops.
/// </summary>
public interface IVectorPathPointProjector
{
    bool TryProject(VectorPathPoint point, out float px, out float py);
    void ResolveArcRadiiPx(VectorPathCommand command, VectorPathPoint? currentDataPoint, out double rxPx, out double ryPx);
}

/// <summary>
/// Shared Skia <see cref="SKPath"/> builder used by both <see cref="AiVectorPathRenderer"/> and
/// Avalonia <c>VectorPathObject</c>. Guarantees validation-first execution and W3C SVG F.6.5/F.6.6 arc handling.
/// </summary>
public static class VectorPathSkiaBuilder
{
    public static bool TryBuildPath<TProjector>(
        VectorPathDocument document,
        ref TProjector projector,
        PriceScaleType priceScale,
        SKPath targetPath,
        out VectorPathValidationResult validation,
        CancellationToken cancellationToken = default)
        where TProjector : struct, IVectorPathPointProjector
    {
        ArgumentNullException.ThrowIfNull(targetPath);
        targetPath.Rewind();

        validation = VectorPathValidator.Validate(document, priceScale);
        if (!validation.IsValid)
        {
            return false;
        }

        targetPath.FillType = document.Style.FillRule == VectorPathFillRule.EvenOdd
            ? SKPathFillType.EvenOdd
            : SKPathFillType.Winding;

        bool hasCurrent = false;
        float curX = 0f;
        float curY = 0f;
        float subpathStartX = 0f;
        float subpathStartY = 0f;
        VectorPathPoint? currentDataPoint = null;
        VectorPathPoint? subpathStartDataPoint = null;

        IReadOnlyList<VectorPathCommand> commands = document.Commands;
        for (int i = 0; i < commands.Count; i++)
        {
            if ((i & 63) == 0 && cancellationToken.IsCancellationRequested)
            {
                targetPath.Rewind();
                return false;
            }

            VectorPathCommand cmd = commands[i];
            switch (cmd.Kind)
            {
                case VectorPathCommandKind.MoveTo:
                {
                    if (!projector.TryProject(cmd.Point!, out float x, out float y) || !float.IsFinite(x) || !float.IsFinite(y))
                    {
                        targetPath.Rewind();
                        return false;
                    }

                    targetPath.MoveTo(x, y);
                    curX = x;
                    curY = y;
                    subpathStartX = x;
                    subpathStartY = y;
                    currentDataPoint = cmd.Point;
                    subpathStartDataPoint = cmd.Point;
                    hasCurrent = true;
                    break;
                }

                case VectorPathCommandKind.LineTo:
                {
                    if (!hasCurrent || !projector.TryProject(cmd.Point!, out float x, out float y) || !float.IsFinite(x) || !float.IsFinite(y))
                    {
                        targetPath.Rewind();
                        return false;
                    }

                    targetPath.LineTo(x, y);
                    curX = x;
                    curY = y;
                    currentDataPoint = cmd.Point;
                    break;
                }

                case VectorPathCommandKind.QuadTo:
                {
                    if (!hasCurrent ||
                        !projector.TryProject(cmd.Control1!, out float cx, out float cy) ||
                        !projector.TryProject(cmd.Point!, out float x, out float y) ||
                        !float.IsFinite(cx) || !float.IsFinite(cy) || !float.IsFinite(x) || !float.IsFinite(y))
                    {
                        targetPath.Rewind();
                        return false;
                    }

                    targetPath.QuadTo(cx, cy, x, y);
                    curX = x;
                    curY = y;
                    currentDataPoint = cmd.Point;
                    break;
                }

                case VectorPathCommandKind.CubicTo:
                {
                    if (!hasCurrent ||
                        !projector.TryProject(cmd.Control1!, out float cx1, out float cy1) ||
                        !projector.TryProject(cmd.Control2!, out float cx2, out float cy2) ||
                        !projector.TryProject(cmd.Point!, out float x, out float y) ||
                        !float.IsFinite(cx1) || !float.IsFinite(cy1) ||
                        !float.IsFinite(cx2) || !float.IsFinite(cy2) ||
                        !float.IsFinite(x) || !float.IsFinite(y))
                    {
                        targetPath.Rewind();
                        return false;
                    }

                    targetPath.CubicTo(cx1, cy1, cx2, cy2, x, y);
                    curX = x;
                    curY = y;
                    currentDataPoint = cmd.Point;
                    break;
                }

                case VectorPathCommandKind.ArcTo:
                {
                    if (!hasCurrent ||
                        !projector.TryProject(cmd.Point!, out float x, out float y) ||
                        !float.IsFinite(x) || !float.IsFinite(y))
                    {
                        targetPath.Rewind();
                        return false;
                    }

                    projector.ResolveArcRadiiPx(cmd, currentDataPoint, out double rxPx, out double ryPx);
                    VectorPathArcResolution arc = VectorPathArcMath.NormalizeEndpointArc(
                        curX, curY, x, y, rxPx, ryPx, cmd.XAxisRotationDeg);

                    if (arc.Kind == VectorPathArcResolutionKind.NoOp)
                    {
                        break;
                    }

                    if (arc.Kind == VectorPathArcResolutionKind.LineTo)
                    {
                        targetPath.LineTo(x, y);
                    }
                    else
                    {
                        if (!float.IsFinite((float)arc.Rx) || !float.IsFinite((float)arc.Ry))
                        {
                            targetPath.Rewind();
                            return false;
                        }

                        targetPath.ArcTo(
                            (float)arc.Rx,
                            (float)arc.Ry,
                            (float)cmd.XAxisRotationDeg,
                            cmd.LargeArc ? SKPathArcSize.Large : SKPathArcSize.Small,
                            cmd.SweepClockwise ? SKPathDirection.Clockwise : SKPathDirection.CounterClockwise,
                            x,
                            y);
                    }

                    curX = x;
                    curY = y;
                    currentDataPoint = cmd.Point;
                    break;
                }

                case VectorPathCommandKind.Close:
                {
                    if (!hasCurrent)
                    {
                        targetPath.Rewind();
                        return false;
                    }

                    targetPath.Close();
                    curX = subpathStartX;
                    curY = subpathStartY;
                    currentDataPoint = subpathStartDataPoint;
                    break;
                }
            }
        }

        return true;
    }

    public static SKStrokeCap ToSkStrokeCap(VectorPathLineCap cap) => cap switch
    {
        VectorPathLineCap.Round => SKStrokeCap.Round,
        VectorPathLineCap.Square => SKStrokeCap.Square,
        _ => SKStrokeCap.Butt
    };

    public static SKStrokeJoin ToSkStrokeJoin(VectorPathLineJoin join) => join switch
    {
        VectorPathLineJoin.Round => SKStrokeJoin.Round,
        VectorPathLineJoin.Bevel => SKStrokeJoin.Bevel,
        _ => SKStrokeJoin.Miter
    };

    public static SKColor WithOpacity(uint argb, double opacity)
    {
        var baseColor = new SKColor(argb);
        double clamped = Math.Clamp(opacity, 0.0, 1.0);
        byte alpha = (byte)Math.Clamp(Math.Round(baseColor.Alpha * clamped, MidpointRounding.AwayFromZero), 0.0, 255.0);
        return baseColor.WithAlpha(alpha);
    }
}

/// <summary>
/// Stateless headless Skia renderer for declarative <see cref="VectorPathDocument"/> specs.
/// Supports both <see cref="VectorPathCoordinateDomain.NormalizedViewport"/> and
/// <see cref="VectorPathCoordinateDomain.DataTimePrice"/> with strict validation prior to rendering.
/// </summary>
public static class AiVectorPathRenderer
{
    private static readonly SKPathEffect _dashEffect = SKPathEffect.CreateDash(VectorPathLimits.DashIntervals, 0f);
    private static readonly SKPathEffect _dotEffect = SKPathEffect.CreateDash(VectorPathLimits.DotIntervals, 0f);

    public static VectorPathValidationResult Render(
        SKCanvas canvas,
        VectorPathDocument document,
        AiChartLayout layout,
        AiChartPanelRect panelRect,
        IReadOnlyList<CandleData>? candles = null,
        AiChartPlotTransform? dataTransform = null,
        PriceScaleType priceScale = PriceScaleType.Linear,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var viewportRect = new SKRect(layout.PlotLeftPx, panelRect.TopPx, layout.PlotRightPx, panelRect.BottomPx);
        return Render(canvas, document, viewportRect, candles, dataTransform, priceScale, cancellationToken);
    }

    public static VectorPathValidationResult Render(
        SKCanvas canvas,
        VectorPathDocument document,
        SKRect viewportRect,
        IReadOnlyList<CandleData>? candles = null,
        AiChartPlotTransform? dataTransform = null,
        PriceScaleType priceScale = PriceScaleType.Linear,
        CancellationToken cancellationToken = default)
    {
        return RenderProjected(canvas,document,viewportRect,candles,dataTransform,priceScale,cancellationToken,null);
    }

    internal static VectorPathValidationResult RenderProjected(SKCanvas canvas,VectorPathDocument document,SKRect viewportRect,
        IReadOnlyList<CandleData>? candles,AiChartPlotTransform? dataTransform,PriceScaleType priceScale,CancellationToken cancellationToken,DrawingGroupWorld? group)
    {
        ArgumentNullException.ThrowIfNull(canvas);

        using var path = new SKPath();
        var projector = new HeadlessProjector(document.Domain, document.Transform, viewportRect, candles, dataTransform,group);

        if (!VectorPathSkiaBuilder.TryBuildPath(document, ref projector, priceScale, path, out var validation, cancellationToken))
        {
            return validation;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return validation;
        }

        if(group is {Domain:GroupCoordinateDomain.DataTimePriceLinear} && priceScale==PriceScaleType.Log)
        {
            var logProjector=new HeadlessProjector(document.Domain,document.Transform,viewportRect,candles,dataTransform,group,true);
            if(!VectorPathSkiaBuilder.TryBuildPath(document,ref logProjector,priceScale,path,out validation,cancellationToken) || cancellationToken.IsCancellationRequested) return validation;
        }
        else if(group is not null)
        {
            var matrix=group.Domain==GroupCoordinateDomain.NormalizedScreenOverlay
                ?group.ForViewport(viewportRect.Left,viewportRect.Top,viewportRect.Width,viewportRect.Height)
                :group.ForAxes(dataTransform!.CenterXPx(-1d*group.WindowStart),dataTransform.YPx(0),dataTransform.BarSpacingPx,dataTransform.YPx(1)-dataTransform.YPx(0));
            path.Transform(matrix);
        }
        VectorPathStyle style = document.Style;
        if (style.IsFilled && style.FillOpacity > 0.0)
        {
            using var fillPaint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                IsAntialias = true,
                Color = VectorPathSkiaBuilder.WithOpacity(style.FillArgb, style.FillOpacity)
            };
            canvas.DrawPath(path, fillPaint);
        }

        if (style.StrokeOpacity > 0.0)
        {
            using var strokePaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                IsAntialias = true,
                Color = VectorPathSkiaBuilder.WithOpacity(style.StrokeArgb, style.StrokeOpacity),
                StrokeWidth = (float)style.StrokeWidthPx,
                StrokeCap = VectorPathSkiaBuilder.ToSkStrokeCap(style.LineCap),
                StrokeJoin = VectorPathSkiaBuilder.ToSkStrokeJoin(style.LineJoin),
                StrokeMiter = style.MiterLimit,
                PathEffect = style.StrokeDash switch
                {
                    VectorPathStrokeDash.Dash => _dashEffect,
                    VectorPathStrokeDash.Dot => _dotEffect,
                    _ => null
                }
            };
            canvas.DrawPath(path, strokePaint);
        }

        return validation;
    }

    public static bool TryComputeBounds(
        VectorPathDocument document,
        SKRect viewportRect,
        out SKRect bounds,
        IReadOnlyList<CandleData>? candles = null,
        AiChartPlotTransform? dataTransform = null,
        PriceScaleType priceScale = PriceScaleType.Linear,
        CancellationToken cancellationToken = default)
    {
        bounds = SKRect.Empty;
        using var path = new SKPath();
        var projector = new HeadlessProjector(document.Domain, document.Transform, viewportRect, candles, dataTransform);
        if (!VectorPathSkiaBuilder.TryBuildPath(document, ref projector, priceScale, path, out _, cancellationToken))
        {
            return false;
        }

        bounds = path.TightBounds;
        return true;
    }

    private readonly struct HeadlessProjector : IVectorPathPointProjector
    {
        private readonly VectorPathCoordinateDomain _domain;
        private readonly VectorPathTransform _transform;
        private readonly SKRect _viewportRect;
        private readonly IReadOnlyList<CandleData>? _candles;
        private readonly AiChartPlotTransform? _dataTransform;
        private readonly DrawingGroupWorld? _group;
        private readonly bool _projectWorldBeforeLog;

        public HeadlessProjector(
            VectorPathCoordinateDomain domain,
            VectorPathTransform transform,
            SKRect viewportRect,
            IReadOnlyList<CandleData>? candles,
            AiChartPlotTransform? dataTransform,DrawingGroupWorld? group=null,bool projectWorldBeforeLog=false)
        {
            _group=group;_projectWorldBeforeLog=projectWorldBeforeLog;
            _domain = domain;
            _transform = transform;
            _viewportRect = viewportRect;
            _candles = candles;
            _dataTransform = dataTransform;
        }

        public bool TryProject(VectorPathPoint point, out float px, out float py)
        {
            if (_domain == VectorPathCoordinateDomain.NormalizedViewport)
            {
                (double u, double v) = _transform.Apply(point.X, point.Y);
                double x = _viewportRect.Left + (u * _viewportRect.Width);
                double y = _viewportRect.Top + (v * _viewportRect.Height);
                px = (float)x;
                py = (float)y;
                return true;
            }

            if (_dataTransform is null || _candles is null || _candles.Count == 0 || !point.Time.HasValue || !point.Price.HasValue)
            {
                px = 0f;
                py = 0f;
                return false;
            }

            double barPos = ResolveBarPosition(_candles, point.Time.Value);
            decimal price=point.Price.Value;
            if(_projectWorldBeforeLog)
            {
                var w=_group!;
                if(!w.TryData(w.FullTimeMap,barPos+w.WindowStart,price,out var fullX,out price)){px=py=0;return false;}
                barPos=fullX-w.WindowStart;
            }
            double xPx = _dataTransform.CenterXPx(barPos);
            double yPx = _dataTransform.YPx(price);

            if (!_transform.IsIdentity)
            {
                xPx = (_transform.M11 * xPx) + _transform.OffsetX;
                yPx = (_transform.M22 * yPx) + _transform.OffsetY;
            }

            px = (float)xPx;
            py = (float)yPx;
            return true;
        }

        public void ResolveArcRadiiPx(VectorPathCommand command, VectorPathPoint? currentDataPoint, out double rxPx, out double ryPx)
        {
            if (_domain == VectorPathCoordinateDomain.NormalizedViewport)
            {
                double sx = Math.Sqrt((_transform.M11 * _transform.M11) + (_transform.M21 * _transform.M21));
                double sy = Math.Sqrt((_transform.M12 * _transform.M12) + (_transform.M22 * _transform.M22));
                rxPx = Math.Abs(command.Rx) * _viewportRect.Width * sx;
                ryPx = Math.Abs(command.Ry) * _viewportRect.Height * sy;
                return;
            }

            if (_dataTransform is null || _candles is null || _candles.Count == 0 || currentDataPoint?.Time is null || !currentDataPoint.Price.HasValue)
            {
                rxPx = 0.0;
                ryPx = 0.0;
                return;
            }

            DateTime t0 = currentDataPoint.Time.Value;
            decimal p0 = currentDataPoint.Price.Value;
            double x0 = _dataTransform.CenterXPx(ResolveBarPosition(_candles, t0));
            double y0 = _dataTransform.YPx(p0);
            decimal? ryDec = IndicatorCalculationHelper.ToDecimalOrNull(Math.Abs(command.Ry));
            if (!ryDec.HasValue)
            {
                rxPx = 0.0;
                ryPx = 0.0;
                return;
            }

            try
            {
                DateTime t1 = t0.AddSeconds(Math.Abs(command.Rx));
                decimal p1 = p0 + ryDec.Value;
                double x1 = _dataTransform.CenterXPx(ResolveBarPosition(_candles, t1));
                double y1 = _dataTransform.YPx(p1);
                rxPx = Math.Abs(x1 - x0) * Math.Abs(_transform.M11);
                ryPx = Math.Abs(y1 - y0) * Math.Abs(_transform.M22);
            }
            catch (ArgumentOutOfRangeException)
            {
                rxPx = 0.0;
                ryPx = 0.0;
            }
            catch (OverflowException)
            {
                rxPx = 0.0;
                ryPx = 0.0;
            }
        }

        private double ResolveBarPosition(IReadOnlyList<CandleData> candles, DateTime utcTime)
        {
            if(_group is {Domain:GroupCoordinateDomain.DataTimePriceLinear,FullTimeMap:{} full}) return AiChartTimeAxis.BarPosition(full,utcTime)-_group.WindowStart;
            int count = candles.Count;
            if (count == 1)
            {
                long firstTicks = candles[0].Timestamp.Ticks;
                return utcTime.Ticks == firstTicks ? 0.0 : (utcTime.Ticks - firstTicks) / (double)TimeSpan.TicksPerDay;
            }

            if (utcTime <= candles[0].Timestamp)
            {
                long stepTicks = Math.Max(1L, candles[1].Timestamp.Ticks - candles[0].Timestamp.Ticks);
                return (utcTime.Ticks - candles[0].Timestamp.Ticks) / (double)stepTicks;
            }

            if (utcTime >= candles[count - 1].Timestamp)
            {
                long stepTicks = Math.Max(1L, candles[count - 1].Timestamp.Ticks - candles[count - 2].Timestamp.Ticks);
                return (count - 1) + ((utcTime.Ticks - candles[count - 1].Timestamp.Ticks) / (double)stepTicks);
            }

            int lo = 0;
            int hi = count - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) / 2);
                DateTime midTime = candles[mid].Timestamp;
                if (midTime == utcTime)
                {
                    return mid;
                }

                if (midTime < utcTime)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            int prevIdx = Math.Clamp(hi, 0, count - 2);
            long tPrev = candles[prevIdx].Timestamp.Ticks;
            long tNext = candles[prevIdx + 1].Timestamp.Ticks;
            long span = Math.Max(1L, tNext - tPrev);
            return prevIdx + ((utcTime.Ticks - tPrev) / (double)span);
        }
    }
}
