using SkiaSharp;
using StockAnalyzer.Core.Drawing;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Draws the saved drawings of a request on the price panel in the fixed colour and width of the active profile (the user's per-drawing colour, width and line pattern are never used), clipped to the
/// panel, and says where each one went. A point is a position in drawn-bar units and a price; both go through <see cref="AiChartPlotTransform"/>, so no pixel coordinate is ever mixed
/// with a price. The geometry follows the application's objects: a trend line is a segment that the extend mode prolongs to the border of the panel, a ray starts at its first point and runs
/// through the second, a channel is the polygon of its base edge and the opposite edge (parallel through the third point, or flat at its price) with a dashed centre line.
/// </summary>
internal static class AiChartSavedDrawingRenderer
{
    private const double MinSegmentLength = 1e-9;

    internal readonly record struct Stroke(double X1, double Y1, double X2, double Y2, bool Dashed);

    private readonly record struct Geometry(IReadOnlyList<AiChartPixelPoint> ControlPoints, IReadOnlyList<Stroke> Strokes);

    public static IReadOnlyList<AiChartDrawingPlacement> Draw(
        SKCanvas canvas,
        AiChartPanelRect panel,
        AiChartPlotTransform transform,
        IReadOnlyList<AiChartDrawing> drawings,
        SKColor drawingColor,
        CancellationToken cancellationToken,
        IReadOnlyList<Models.CandleData>? candles = null,
        Models.PriceScaleType priceScale = Models.PriceScaleType.Linear)
    {
        if (drawings.Count == 0)
        {
            return Array.Empty<AiChartDrawingPlacement>();
        }

        var placements = new List<AiChartDrawingPlacement>(drawings.Count);
        double left = transform.PlotLeftPx;
        double right = left + transform.PlotWidthPx;
        double top = panel.TopPx;
        double bottom = panel.BottomPx;
        double reach = AiChartImageStyle.SavedDrawingReachFactor * ((right - left) + (bottom - top));

        using var solid = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            Color = drawingColor,
            StrokeWidth = AiChartImageStyle.SavedDrawingWidthPx,
            StrokeCap = SKStrokeCap.Butt,
            StrokeJoin = SKStrokeJoin.Round,
        };
        using SKPathEffect? dash = AiChartImageRenderer.DashEffect(AiChartLineStyle.Dash);
        using var dashed = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            Color = solid.Color,
            StrokeWidth = AiChartImageStyle.SavedDrawingWidthPx,
            StrokeCap = SKStrokeCap.Butt,
            PathEffect = dash,
        };

        canvas.Save();
        canvas.ClipRect(new SKRect((float)left, (float)top, (float)right, (float)bottom));
        try
        {
            for (int i = 0; i < drawings.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (drawings[i].Declaration is { } declared)
                {
                    placements.Add(DrawingDeclarationRenderer.Draw(i,canvas,declared,drawings[i].Points,transform,
                        new SKRect((float)left,(float)top,(float)right,(float)bottom),candles,priceScale,cancellationToken,drawings[i].UserPaint));
                    continue;
                }
                Geometry geometry = Build(drawings[i], transform, left, right, top, bottom, reach);
                bool visible = false;
                for (int s = 0; s < geometry.Strokes.Count; s++)
                {
                    Stroke st = geometry.Strokes[s];
                    if (Intersects(left, top, right, bottom, st.X1, st.Y1, st.X2, st.Y2))
                    {
                        visible = true;
                        break;
                    }
                }

                placements.Add(new AiChartDrawingPlacement(i, geometry.ControlPoints, visible));
                if (!visible)
                {
                    continue;
                }

                for (int s = 0; s < geometry.Strokes.Count; s++)
                {
                    Stroke stroke = geometry.Strokes[s];
                    canvas.DrawLine((float)stroke.X1, (float)stroke.Y1, (float)stroke.X2, (float)stroke.Y2, stroke.Dashed ? dashed : solid);
                }
            }
        }
        finally
        {
            canvas.Restore();
        }

        return placements;
    }

    /// <summary>Paints the isolated saved-styles route after validating and classifying the entire snapshot.</summary>
    /// <remarks>Cancellation can interrupt painting. An owning caller must discard its transient surface rather than publish it.</remarks>
    internal static SavedObjectRenderResult DrawSavedStyles(
        SKCanvas canvas, AiChartPanelRect panel, AiChartPlotTransform transform, SavedObjectRenderRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(transform);
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<SavedObjectPlanItem> plan = SavedObjectRenderContract.Resolve(request);
        var ready = new List<(Guid Id, SavedObjectStrokeStyle Style, Geometry Shape)>(plan.Count);
        var omissions = new List<SavedObjectOmission>();
        var counts = new Dictionary<SavedObjectOmissionReason, int>();
        double left = transform.PlotLeftPx;
        double right = left + transform.PlotWidthPx;
        double top = panel.TopPx;
        double bottom = panel.BottomPx;
        double normalReach = AiChartImageStyle.SavedDrawingReachFactor * ((right - left) + (bottom - top));

        foreach (var item in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Omission is { } initial)
            {
                AddOmission(item, initial);
                continue;
            }

            var drawing = item.Drawing!;
            double reach = normalReach;
            // Existing geometry extends by its supplied reach. For this route ensure that a distant
            // anchor can reach every viewport corner without replacing the existing ray/line solver.
            foreach (var point in drawing.Points)
            {
                double x = transform.CenterXPx(point.BarIndex);
                double y = transform.YPx(point.Price);
                double h = Math.Max(Math.Abs(x - left), Math.Abs(x - right));
                double v = Math.Max(Math.Abs(y - top), Math.Abs(y - bottom));
                reach = Math.Max(reach, double.Hypot(h, v));
            }
            if (!double.IsFinite(reach))
                throw new ArgumentException("A saved drawing has nonfinite projected geometry.", nameof(request));

            Geometry geometry = Build(drawing, transform, left, right, top, bottom, reach);
            bool visible = false;
            foreach (Stroke stroke in geometry.Strokes)
            {
                if (!float.IsFinite((float)stroke.X1) || !float.IsFinite((float)stroke.Y1)
                    || !float.IsFinite((float)stroke.X2) || !float.IsFinite((float)stroke.Y2))
                    throw new ArgumentException("A saved drawing cannot be represented by the drawing surface.", nameof(request));
                visible |= Intersects(left, top, right, bottom, stroke.X1, stroke.Y1, stroke.X2, stroke.Y2);
            }
            if (!visible)
            {
                AddOmission(item, SavedObjectOmissionReason.OutsideViewport);
                continue;
            }
            ready.Add((item.Id, item.Style, geometry));
        }

        var report = new SavedObjectRenderResult(plan.Count, Array.AsReadOnly(ready.Select(item => item.Id).ToArray()),
            omissions.AsReadOnly(), new System.Collections.ObjectModel.ReadOnlyDictionary<SavedObjectOmissionReason, int>(counts),
            Painted: !request.Strict || omissions.Count == 0);
        if (!report.Painted)
            throw new SavedObjectParityException(report);

        cancellationToken.ThrowIfCancellationRequested();
        if (ready.Count == 0)
            return report;

        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Butt,
            StrokeJoin = SKStrokeJoin.Round,
        };
        using var centerDash = AiChartImageRenderer.DashEffect(AiChartLineStyle.Dash);
        canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect((float)left, (float)top, (float)right, (float)bottom));
            foreach (var item in ready)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var pattern = AiChartImageRenderer.DashEffect(item.Style.LineStyle);
                paint.Color = item.Style.Color.ToSKColor();
                paint.StrokeWidth = item.Style.WidthPx;
                foreach (var stroke in item.Shape.Strokes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    paint.PathEffect = stroke.Dashed ? centerDash : pattern;
                    canvas.DrawLine((float)stroke.X1, (float)stroke.Y1, (float)stroke.X2, (float)stroke.Y2, paint);
                }
                paint.PathEffect = null;
            }
        }
        finally
        {
            canvas.Restore();
        }

        cancellationToken.ThrowIfCancellationRequested();
        return report;

        void AddOmission(SavedObjectPlanItem item, SavedObjectOmissionReason reason)
        {
            omissions.Add(new SavedObjectOmission(item.Id, item.Type, reason));
            counts.TryGetValue(reason, out int count);
            counts[reason] = count + 1;
        }
    }

    private static Geometry Build(AiChartDrawing drawing, AiChartPlotTransform transform, double left, double right, double top, double bottom, double reach)
    {
        int pointCount = drawing.Points.Count;
        Span<(double X, double Y)> p = pointCount <= 3
            ? stackalloc (double X, double Y)[pointCount]
            : new (double X, double Y)[pointCount];
        var controls = new AiChartPixelPoint[pointCount];

        for (int i = 0; i < pointCount; i++)
        {
            AiChartDrawingPoint point = drawing.Points[i];
            double x = transform.CenterXPx(point.BarIndex);
            double y = transform.YPx(point.Price);
            p[i] = (x, y);
            controls[i] = new AiChartPixelPoint(AiChartPlotTransform.Snap(x), AiChartPlotTransform.Snap(y));
        }

        return Build(drawing.Kind,drawing.Extend,drawing.ChannelMode,p,controls,left,right,top,bottom,reach);
    }

    // A cold, detached edge set. GUI hit testing and painting share these same transformed endpoints.
    internal sealed class GroupEdges
    {
        private readonly Stroke[] _edges;
        internal readonly AiChartPixelPoint[] Controls;
        internal readonly bool Visible;
        internal GroupEdges(Stroke[] edges,AiChartPixelPoint[] controls,SKRect clip)
        {
            _edges=edges;Controls=controls;
            foreach(var e in edges) if(Intersects(clip.Left,clip.Top,clip.Right,clip.Bottom,e.X1,e.Y1,e.X2,e.Y2)){Visible=true;break;}
        }
        internal bool Hit(double x,double y,double tolerance)
        {
            double limit=tolerance*tolerance;
            foreach(var e in _edges)
            {
                double dx=e.X2-e.X1,dy=e.Y2-e.Y1,den=dx*dx+dy*dy;
                double t=den==0?0:Math.Clamp(((x-e.X1)*dx+(y-e.Y1)*dy)/den,0,1);
                double px=e.X1+t*dx-x,py=e.Y1+t*dy-y;
                if(px*px+py*py<=limit)return true;
            }
            return false;
        }
        internal void Paint(SKCanvas canvas, SKPaint solid,SKPaint centre)
        {
            foreach(var s in _edges)
                canvas.DrawLine((float)s.X1,(float)s.Y1,(float)s.X2,(float)s.Y2,s.Dashed?centre:solid);
        }
        internal void FillChannel(SKCanvas canvas,SKPaint fill,SKPath polygon)
        {
            if(_edges.Length!=5)return;
            polygon.Rewind();polygon.MoveTo((float)_edges[0].X1,(float)_edges[0].Y1);
            for(int i=0;i<3;i++)polygon.LineTo((float)_edges[i].X2,(float)_edges[i].Y2);
            polygon.Close();canvas.DrawPath(polygon,fill);
        }
    }

    internal static GroupEdges BuildGroup(AiChartDrawingKind kind,LineExtendMode extend,ChannelMode mode,ReadOnlySpan<(double X,double Y)> points,SKMatrix matrix,SKRect clip)
    {
        int needed=kind switch{AiChartDrawingKind.HorizontalLine or AiChartDrawingKind.VerticalLine=>1,AiChartDrawingKind.ParallelChannel=>3,_=>2};
        if(points.Length!=needed || !matrix.TryInvert(out var inverse)) throw new ArgumentException("Invalid group geometry or drawing controls.");
        // The original infinite horizontal/vertical or extended geometry must cover the inverse panel,
        // not be shortened at the old panel before its rotation.
        var bounds=inverse.MapRect(clip);
        return BuildGroupCore(kind,extend,mode,points,bounds,clip,(x,y)=>matrix.MapPoint((float)x,(float)y));
    }

    // On a log axis no pixel-affine matrix represents price translation. Build the original five
    // primitives in bar/-price coordinates, clip transformed segments in price units and only then project.
    internal static GroupEdges BuildLog(AiChartDrawingKind kind,LineExtendMode extend,ChannelMode mode,ReadOnlySpan<(double X,double Y)> local,Models.Drawing.DrawingGroupWorld world,
        SKRect clip,double first,double last,double minPrice,double maxPrice,Func<double,double> xPx,Func<decimal,double> yPx)
    {
        if(!world.Matrix.TryInvert(out var inverse)||!(minPrice>0 && maxPrice>minPrice))throw new ArgumentException("Invalid logarithmic group axis.");
        var a=inverse.TransformPoint(first,minPrice);var b=inverse.TransformPoint(last,maxPrice);
        var bounds=new SKRect((float)Math.Min(a.X,b.X),(float)Math.Min(-a.Y,-b.Y),(float)Math.Max(a.X,b.X),(float)Math.Max(-a.Y,-b.Y));
        SKPoint Project(double x,double y){var pt=world.Matrix.TransformPoint(x,-y);return new((float)xPx(pt.X),(float)yPx((decimal)pt.Y));}
        Stroke? Segment(Stroke edge)
        {
            var p=world.Matrix.TransformPoint(edge.X1,-edge.Y1);var q=world.Matrix.TransformPoint(edge.X2,-edge.Y2);
            double dx=q.X-p.X,dy=q.Y-p.Y,lo=0,hi=1;
            if(!ClipEdge(-dx,p.X-first,ref lo,ref hi)||!ClipEdge(dx,last-p.X,ref lo,ref hi)||!ClipEdge(-dy,p.Y-minPrice,ref lo,ref hi)||!ClipEdge(dy,maxPrice-p.Y,ref lo,ref hi))return null;
            return new(xPx(p.X+lo*dx),yPx((decimal)(p.Y+lo*dy)),xPx(p.X+hi*dx),yPx((decimal)(p.Y+hi*dy)),edge.Dashed);
        }
        return BuildGroupCore(kind,extend,mode,local,bounds,clip,Project,Segment);
    }

    private static GroupEdges BuildGroupCore(AiChartDrawingKind kind,LineExtendMode extend,ChannelMode mode,ReadOnlySpan<(double X,double Y)> points,
        SKRect bounds,SKRect clip,Func<double,double,SKPoint> project,Func<Stroke,Stroke?>? projectSegment=null)
    {
        double reach=AiChartImageStyle.SavedDrawingReachFactor*(bounds.Width+bounds.Height);
        foreach(var p in points)
        {
            if(!double.IsFinite(p.X+p.Y))throw new ArgumentException("Invalid group control.");
            reach=Math.Max(reach,2*double.Hypot(Math.Max(Math.Abs(p.X-bounds.Left),Math.Abs(p.X-bounds.Right)),Math.Max(Math.Abs(p.Y-bounds.Top),Math.Abs(p.Y-bounds.Bottom))));
        }
        var controls=new AiChartPixelPoint[points.Length];
        for(int i=0;i<points.Length;i++){var p=project(points[i].X,points[i].Y);controls[i]=new(AiChartPlotTransform.Snap(p.X),AiChartPlotTransform.Snap(p.Y));}
        var geometry=Build(kind,extend,mode,points,controls,bounds.Left,bounds.Right,bounds.Top,bounds.Bottom,reach);
        var edges=new List<Stroke>(geometry.Strokes.Count);
        for(int i=0;i<geometry.Strokes.Count;i++)
        {
            var s=geometry.Strokes[i];
            if(projectSegment is not null){if(projectSegment(s) is {} visible)edges.Add(visible);continue;}
            var a=project(s.X1,s.Y1);var b=project(s.X2,s.Y2);
            if(!float.IsFinite(a.X+a.Y+b.X+b.Y))throw new ArgumentException("Invalid transformed group geometry.");
            edges.Add(new(a.X,a.Y,b.X,b.Y,s.Dashed));
        }
        return new(edges.ToArray(),controls,clip);
    }

    internal static AiChartDrawingPlacement DrawGroup(int index,SKCanvas canvas,AiChartPlotTransform tf,SKRect clip,AiChartDrawing item,SKColor color,CancellationToken token,Models.PriceScaleType scale)
    {
        token.ThrowIfCancellationRequested();var w=item.GroupWorld!;bool normalized=w.Domain==Models.Drawing.GroupCoordinateDomain.NormalizedScreenOverlay;
        bool log=!normalized && scale==Models.PriceScaleType.Log;
        var matrix=normalized?w.ForViewport(clip.Left,clip.Top,clip.Width,clip.Height):log?SKMatrix.Identity:w.ForAxes(tf.CenterXPx((double)-w.WindowStart),tf.YPx(0),tf.BarSpacingPx,tf.YPx(1)-tf.YPx(0));
        Span<(double X,double Y)> local=stackalloc (double,double)[3];if(item.Points.Count>3)throw new ArgumentException("Invalid group control count.");
        for(int i=0;i<item.Points.Count;i++)
        {
            var p=item.Points[i];
            if(!normalized && !w.TryData(w.FullTimeMap,p.BarIndex+w.WindowStart,p.Price,out _,out _))throw new ArgumentException("Group exceeds time axis.");
            local[i]=normalized?(clip.Left+p.BarIndex*clip.Width,clip.Top+(double)p.Price*clip.Height):log?(p.BarIndex+w.WindowStart,-(double)p.Price):(tf.CenterXPx(p.BarIndex),tf.YPx(p.Price));
        }
        double start=w.WindowStart-.5;
        var edges=log?BuildLog(item.Kind,item.Extend,item.ChannelMode,local[..item.Points.Count],w,clip,start,start+clip.Width/tf.BarSpacingPx,(double)tf.ValueAt(clip.Bottom),(double)tf.ValueAt(clip.Top),x=>tf.CenterXPx(x-w.WindowStart),tf.YPx)
            :BuildGroup(item.Kind,item.Extend,item.ChannelMode,local[..item.Points.Count],matrix,clip);
        using var solid=new SKPaint{Style=SKPaintStyle.Stroke,IsAntialias=true,Color=item.UserPaint is {} style?new SKColor(style.StrokeArgb):color,
            StrokeWidth=(float)(item.UserPaint?.StrokeWidthPx??AiChartImageStyle.SavedDrawingWidthPx),StrokeCap=SKStrokeCap.Butt,StrokeJoin=SKStrokeJoin.Round};
        using var effect=AiChartImageRenderer.DashEffect(AiChartLineStyle.Dash);
        using var centre=new SKPaint{Style=SKPaintStyle.Stroke,IsAntialias=true,Color=solid.Color,StrokeWidth=solid.StrokeWidth,StrokeCap=SKStrokeCap.Butt,PathEffect=effect};
        if(edges.Visible)edges.Paint(canvas,solid,centre);
        return new(index,edges.Controls,edges.Visible);
    }

    private static Geometry Build(AiChartDrawingKind kind,LineExtendMode extend,ChannelMode mode,ReadOnlySpan<(double X,double Y)> p,AiChartPixelPoint[] controls,double left,double right,double top,double bottom,double reach)
    {
        var strokes = new List<Stroke>(kind == AiChartDrawingKind.ParallelChannel ? 5 : 1);

        switch (kind)
        {
            case AiChartDrawingKind.HorizontalLine:
                strokes.Add(new Stroke(left, p[0].Y, right, p[0].Y, false));
                break;
            case AiChartDrawingKind.VerticalLine:
                strokes.Add(new Stroke(p[0].X, top, p[0].X, bottom, false));
                break;
            case AiChartDrawingKind.TrendLine:
                strokes.Add(TrendLine(p[0], p[1], extend, reach));
                break;
            case AiChartDrawingKind.Ray:
                strokes.Add(Ray(p[0], p[1], reach));
                break;
            case AiChartDrawingKind.ParallelChannel:
                Channel(strokes, p[0], p[1], p[2], mode);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown drawing kind.");
        }

        return new Geometry(controls, strokes);
    }

    /// <summary>The segment, prolonged at the screen-left end (smaller x, for a vertical line the upper end) and/or the screen-right end as the mode says; the panel clip cuts it at the border.</summary>
    private static Stroke TrendLine((double X, double Y) a, (double X, double Y) b, LineExtendMode mode, double reach)
    {
        bool firstIsLeft = !(a.X > b.X || (a.X == b.X && a.Y > b.Y));
        (double X, double Y) leftEnd = firstIsLeft ? a : b;
        (double X, double Y) rightEnd = firstIsLeft ? b : a;
        double dx = rightEnd.X - leftEnd.X;
        double dy = rightEnd.Y - leftEnd.Y;
        double length = double.Hypot(dx, dy);
        if (mode == LineExtendMode.None || length <= MinSegmentLength)
        {
            return new Stroke(leftEnd.X, leftEnd.Y, rightEnd.X, rightEnd.Y, false);
        }

        double k = reach / length;
        if (!double.IsFinite(k))
        {
            return new Stroke(leftEnd.X, leftEnd.Y, rightEnd.X, rightEnd.Y, false);
        }

        double startT = mode is LineExtendMode.Left or LineExtendMode.Both ? -k : 0;
        double endT = mode is LineExtendMode.Right or LineExtendMode.Both ? 1 + k : 1;
        return new Stroke(leftEnd.X + (startT * dx), leftEnd.Y + (startT * dy), leftEnd.X + (endT * dx), leftEnd.Y + (endT * dy), false);
    }

    private static Stroke Ray((double X, double Y) from, (double X, double Y) through, double reach)
    {
        double dx = through.X - from.X;
        double dy = through.Y - from.Y;
        double length = double.Hypot(dx, dy);
        if (length <= MinSegmentLength)
        {
            return new Stroke(from.X, from.Y, from.X, from.Y, false);
        }

        double k = reach / length;
        if (!double.IsFinite(k))
        {
            return new Stroke(from.X, from.Y, from.X, from.Y, false);
        }

        return new Stroke(from.X, from.Y, from.X + (k * dx), from.Y + (k * dy), false);
    }

    /// <summary>
    /// The four edges of the channel and its dashed centre line. The opposite edge lies at the x of the first and the second point: on the line through the third point with the slope of
    /// the base edge (a vertical or near-vertical base edge is moved sideways), or flat at the price of the third point.
    /// </summary>
    private static void Channel(List<Stroke> strokes, (double X, double Y) s1, (double X, double Y) s2, (double X, double Y) s3, ChannelMode mode)
    {
        (double X, double Y) o1;
        (double X, double Y) o2;
        if (mode == ChannelMode.FlatOpposite)
        {
            o1 = (s1.X, s3.Y);
            o2 = (s2.X, s3.Y);
        }
        else
        {
            double dx = s2.X - s1.X;
            double slope = Math.Abs(dx) <= MinSegmentLength ? double.NaN : (s2.Y - s1.Y) / dx;
            if (!double.IsFinite(slope))
            {
                double shift = s3.X - s1.X;
                o1 = (s1.X + shift, s1.Y);
                o2 = (s2.X + shift, s2.Y);
            }
            else
            {
                o1 = (s1.X, (slope * (s1.X - s3.X)) + s3.Y);
                o2 = (s2.X, (slope * (s2.X - s3.X)) + s3.Y);
            }
        }

        strokes.Add(new Stroke(s1.X, s1.Y, s2.X, s2.Y, false));
        strokes.Add(new Stroke(s2.X, s2.Y, o2.X, o2.Y, false));
        strokes.Add(new Stroke(o2.X, o2.Y, o1.X, o1.Y, false));
        strokes.Add(new Stroke(o1.X, o1.Y, s1.X, s1.Y, false));
        strokes.Add(new Stroke((s1.X + o1.X) / 2, (s1.Y + o1.Y) / 2, (s2.X + o2.X) / 2, (s2.Y + o2.Y) / 2, true));
    }

    /// <summary>Liang-Barsky: true when any part of the segment lies inside the rectangle (the border included).</summary>
    private static bool Intersects(double left, double top, double right, double bottom, double x1, double y1, double x2, double y2)
    {
        if (!(double.IsFinite(x1) && double.IsFinite(y1) && double.IsFinite(x2) && double.IsFinite(y2)))
        {
            return false;
        }

        double enter = 0;
        double exit = 1;
        double dx = x2 - x1;
        double dy = y2 - y1;
        return ClipEdge(-dx, x1 - left, ref enter, ref exit)
               && ClipEdge(dx, right - x1, ref enter, ref exit)
               && ClipEdge(-dy, y1 - top, ref enter, ref exit)
               && ClipEdge(dy, bottom - y1, ref enter, ref exit);
    }

    private static bool ClipEdge(double p, double q, ref double enter, ref double exit)
    {
        if (p == 0)
        {
            return q >= 0;
        }

        double r = q / p;
        if (p < 0)
        {
            if (r > exit)
            {
                return false;
            }

            enter = Math.Max(enter, r);
        }
        else
        {
            if (r < enter)
            {
                return false;
            }

            exit = Math.Min(exit, r);
        }

        return true;
    }
}
