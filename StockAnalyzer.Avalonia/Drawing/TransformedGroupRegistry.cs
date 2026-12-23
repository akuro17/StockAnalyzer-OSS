using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Drawing;

public readonly record struct FlattenedGroupObject(
    Guid ObjectId,
    AffineMatrix2D WorldTransform,
    int Depth);

/// <summary>
/// Pure-logic hierarchical registry for transformed groups (<see cref="TransformedGroupRecord"/>).
/// Validates DAG structure, max depth (8), max children (64), max flattened objects (512),
/// invertible affine matrices, domain isolation, and AI/User ownership atomically before commit.
/// Keeps legacy <see cref="ObjectLinkGroupRegistry"/> untouched.
/// </summary>
public sealed class TransformedGroupRegistry
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IChartObject,GroupFrame> LeafWorld=new();
    internal static void BindCommittedLeaf(IChartObject leaf,DrawingGroupWorld world,Guid persistentId) =>
        LeafWorld.Add(leaf,new GroupFrame(world,persistentId));
    internal static GroupFrame? Binding(IChartObject leaf)=>LeafWorld.TryGetValue(leaf,out var frame)?frame:null;
    internal static void RenderLeaf(SkiaSharp.SKCanvas canvas,IChartObject leaf,ICoordinateTransform transform)
    {
        if(Binding(leaf) is {} f) f.Render(canvas,leaf,transform);else leaf.Render(canvas,transform);
    }
    internal static bool HitLeaf(IChartObject leaf,global::Avalonia.Point p,ICoordinateTransform tf,double tol) =>
        Binding(leaf) is {} f ? f.Hit(leaf,p,tf,tol) : leaf.HitTest(p,tf,tol);

    internal sealed class GroupFrame : ICoordinateTransform
    {
        internal DrawingGroupWorld World {get;}
        internal Guid PersistentId {get;}
        private readonly AffineMatrix2D _inverse;
        private readonly bool _valid;
        private ICoordinateTransform _tf=null!;
        private double _ox=double.NaN,_oy,_sx,_sy;
        internal SkiaSharp.SKMatrix Pixels {get;private set;}
        internal int AxisVersion {get;private set;}
        internal bool ProjectWorldBeforeLog => World.Domain==GroupCoordinateDomain.DataTimePriceLinear && _tf.PriceScale==PriceScaleType.Log;
        private IReadOnlyList<DateTime>? _map;
        internal GroupFrame(DrawingGroupWorld world,Guid id)
        {World=world;PersistentId=id;_valid=world.Matrix.TryInvert(out _inverse);}
        private bool Prepare(ICoordinateTransform tf)
        {
            _tf=tf;
            if(!_valid || tf.CanvasWidth<=0 || tf.CanvasHeight<=0) return false;
            bool screen=World.Domain==GroupCoordinateDomain.NormalizedScreenOverlay;
            if(!screen && (tf.TimeMap is not {Count:>0} || tf.PriceScale!=PriceScaleType.Linear &&
                (Math.Abs(World.Matrix.M12)>1e-9 || Math.Abs(World.Matrix.M21)>1e-9 || Math.Abs(World.Matrix.M11-World.Matrix.M22)>1e-9))) return false;
            bool log=ProjectWorldBeforeLog;
            double ox=screen?0:tf.GetXFromIndex(0),oy=screen?0:tf.GetYFromPrice(log?1:0),sx=screen?tf.CanvasWidth:tf.ScaleX,sy=screen?tf.CanvasHeight:tf.GetYFromPrice(log?10:1)-oy;
            if(!double.IsFinite(ox+oy+sx+sy) || sx==0 || sy==0) return false;
            if(ox!=_ox || oy!=_oy || sx!=_sx || sy!=_sy || !ReferenceEquals(_map,tf.TimeMap))
            {Pixels=log?SkiaSharp.SKMatrix.Identity:World.ForAxes(ox,oy,sx,sy);_ox=ox;_oy=oy;_sx=sx;_sy=sy;_map=tf.TimeMap;AxisVersion++;}
            return true;
        }
        private Core.Rendering.AiChartSavedDrawingRenderer.GroupEdges? _legacy;
        private int _legacyAxis=-1;
        private ChartPoint _l0,_l1,_l2;
        private LineExtendMode _extend;
        private ChannelMode _channel;
        private double _legacyW,_legacyH;
        // Same per-render-thread, bounded brush lifetime as the chart's standard SelectionHandleRenderer.
        [ThreadStatic] private static SkiaSharp.SKPaint? _linePaint,_centerPaint,_fillPaint;
        [ThreadStatic] private static SkiaSharp.SKPath? _channelPath;
        [ThreadStatic] private static SkiaSharp.SKPathEffect? _centerEffect;
        private static bool Same(ChartPoint a,ChartPoint b)=>a.Time==b.Time && a.Price==b.Price;
        private static bool LegacyKind(IChartObject o,out Core.Rendering.AiChartDrawingKind kind)
        {
            kind=o switch{HorizontalLineObject=>Core.Rendering.AiChartDrawingKind.HorizontalLine,VerticalLineObject=>Core.Rendering.AiChartDrawingKind.VerticalLine,
                TrendLineObject=>Core.Rendering.AiChartDrawingKind.TrendLine,RayObject=>Core.Rendering.AiChartDrawingKind.Ray,ParallelChannelObject=>Core.Rendering.AiChartDrawingKind.ParallelChannel,_=>Core.Rendering.AiChartDrawingKind.Declaration};
            return kind!=Core.Rendering.AiChartDrawingKind.Declaration;
        }
        private Core.Rendering.AiChartSavedDrawingRenderer.GroupEdges? Legacy(IChartObject o,Core.Rendering.AiChartDrawingKind kind)
        {
            int needed=kind switch {Core.Rendering.AiChartDrawingKind.HorizontalLine or Core.Rendering.AiChartDrawingKind.VerticalLine=>1,Core.Rendering.AiChartDrawingKind.ParallelChannel=>3,_=>2};
            if(o.Points.Count!=needed)return null;
            var p0=o.Points[0];var p1=needed>1?o.Points[1]:default;var p2=needed>2?o.Points[2]:default;
            var extend=o is TrendLineObject trend?trend.ExtendMode:LineExtendMode.None;
            var mode=o is ParallelChannelObject channel?channel.ChannelMode:ChannelMode.Parallel;
            if(_legacyAxis==AxisVersion && _legacyW==CanvasWidth && _legacyH==CanvasHeight && Same(p0,_l0)&&Same(p1,_l1)&&Same(p2,_l2)&&_extend==extend&&_channel==mode)return _legacy;
            _legacyAxis=AxisVersion;_legacyW=CanvasWidth;_legacyH=CanvasHeight;_l0=p0;_l1=p1;_l2=p2;_extend=extend;_channel=mode;_legacy=null;
            Span<(double X,double Y)> pts=stackalloc (double,double)[3];
            var clip=new SkiaSharp.SKRect(0,0,(float)CanvasWidth,(float)CanvasHeight);
            bool screen=World.Domain==GroupCoordinateDomain.NormalizedScreenOverlay,log=ProjectWorldBeforeLog;
            for(int i=0;i<needed;i++)
            {
                var p=o.Points[i];
                if(screen)pts[i]=((double)(p.Time-ScreenSpaceCoordinateTransform.NormalizedTimeBase).Ticks/ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks*CanvasWidth,(double)p.Price*CanvasHeight);
                else {
                    var x=Core.Rendering.AiChartTimeAxis.BarPosition(TimeMap!,p.Time);
                    if(!World.TryData(TimeMap,x,p.Price,out _,out _))return null;
                    pts[i]=log?(x,-(double)p.Price):(_tf.GetXFromIndex(x),_tf.GetYFromPrice(p.Price));
                }
            }
            if(log)
            {
                var a=_tf.ScreenToNumeric(new(clip.Left,clip.Top));var b=_tf.ScreenToNumeric(new(clip.Right,clip.Bottom));
                _legacy=Core.Rendering.AiChartSavedDrawingRenderer.BuildLog(kind,extend,mode,pts[..needed],World,clip,Math.Min(a.x,b.x),Math.Max(a.x,b.x),Math.Min(a.y,b.y),Math.Max(a.y,b.y),_tf.GetXFromIndex,_tf.GetYFromPrice);
            }
            else _legacy=Core.Rendering.AiChartSavedDrawingRenderer.BuildGroup(kind,extend,mode,pts[..needed],Pixels,clip);
            return _legacy;
        }
        private void PaintLegacy(SkiaSharp.SKCanvas c,IChartObject obj,Core.Rendering.AiChartSavedDrawingRenderer.GroupEdges shape)
        {
            var solid=_linePaint??=new(){Style=SkiaSharp.SKPaintStyle.Stroke,IsAntialias=true,StrokeCap=SkiaSharp.SKStrokeCap.Butt,StrokeJoin=SkiaSharp.SKStrokeJoin.Round};
            var center=_centerPaint??=new(){Style=SkiaSharp.SKPaintStyle.Stroke,IsAntialias=true,StrokeCap=SkiaSharp.SKStrokeCap.Butt,
                PathEffect=_centerEffect??=Core.Rendering.AiChartImageRenderer.DashEffect(Core.Rendering.AiChartLineStyle.Dash)};
            solid.Color=center.Color=obj.SkiaColor;solid.StrokeWidth=center.StrokeWidth=(float)obj.Thickness;
            solid.PathEffect=(obj switch{HorizontalLineObject h=>h.StrokeStyle,VerticalLineObject v=>v.StrokeStyle,ParallelChannelObject p=>p.StrokeStyle,RelativeGeometricRenderer g=>g.StrokeStyle,_=>DrawingStrokeStyle.Solid}).ToSkPathEffect();
            if(obj is ParallelChannelObject {IsFilled:true})
            {
                var fill=_fillPaint??=new(){Style=SkiaSharp.SKPaintStyle.Fill};
                fill.Color=obj.SkiaColor.WithAlpha(Common.ChartConstants.ChannelFillAlpha);
                shape.FillChannel(c,fill,_channelPath??=new());
            }
            shape.Paint(c,solid,center);
            if(obj.IsSelected)for(int i=0;i<shape.Controls.Length;i++){
                var p=shape.Controls[i];SelectionHandleRenderer.Draw(c,new global::Avalonia.Point(p.XPx,p.YPx),obj.AnchorPointIndex==i?DrawingThemeContext.AnchorPointColor:null,radius:Common.ChartConstants.SelectedHandleRadius);}
        }
        internal void Render(SkiaSharp.SKCanvas c,IChartObject obj,ICoordinateTransform tf)
        {
            lock(this)
            {
                if(!Prepare(tf)) return;
                c.Save();try{
                    c.ClipRect(new(0,0,(float)tf.CanvasWidth,(float)tf.CanvasHeight));
                    if(LegacyKind(obj,out var kind)){if(Legacy(obj,kind) is {} shape)PaintLegacy(c,obj,shape);}
                    else obj.Render(c,this);
                }finally{c.Restore();}
            }
        }
        internal bool Hit(IChartObject obj,global::Avalonia.Point p,ICoordinateTransform tf,double tol)
        {
            lock(this) {
                if(!Prepare(tf)||p.X<0||p.Y<0||p.X>tf.CanvasWidth||p.Y>tf.CanvasHeight)return false;
                return LegacyKind(obj,out var kind)?Legacy(obj,kind)?.Hit(p.X,p.Y,tol)==true:obj.HitTest(p,this,tol);
            }
        }
        internal global::Avalonia.Point Project(DrawingStoredPoint p)=>p.Kind==DrawingCoordinateKind.ViewportNormalized ?
            Normal((double)p.XValue!.Value,(double)p.YValue) : ChartToScreen(new ChartPoint(p.UtcTime!.Value,p.YValue));
        private global::Avalonia.Point Normal(double u,double v)
        {var (x,y)=World.Matrix.TransformPoint(u,v);return new(Math.Round(x*CanvasWidth),Math.Round(y*CanvasHeight));}
        internal global::Avalonia.Point RawData(ChartPoint p)
        {
            double x=Core.Rendering.AiChartTimeAxis.BarPosition(TimeMap!,p.Time);
            return World.TryData(TimeMap,x,p.Price,out _,out _)?new(_tf.GetXFromIndex(x),_tf.GetYFromPrice(p.Price)):new(double.NaN,double.NaN);
        }
        public global::Avalonia.Point ChartToScreen(ChartPoint p)
        {
            if(World.Domain==GroupCoordinateDomain.NormalizedScreenOverlay) return Normal((double)(p.Time-ScreenSpaceCoordinateTransform.NormalizedTimeBase).Ticks/ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks,(double)p.Price);
            double x=Core.Rendering.AiChartTimeAxis.BarPosition(TimeMap!,p.Time);
            return World.TryData(TimeMap,x,p.Price,out var pos,out var price)?new(_tf.GetXFromIndex(pos),_tf.GetYFromPrice(price)):new(double.NaN,double.NaN);
        }
        public ChartPoint ScreenToChart(global::Avalonia.Point p)
        {
            if(World.Domain==GroupCoordinateDomain.NormalizedScreenOverlay)
            {
                var (x,y)=_inverse.TransformPoint(p.X/CanvasWidth,p.Y/CanvasHeight);
                return new(ScreenSpaceCoordinateTransform.NormalizedTimeBase.AddTicks(checked((long)Math.Round(x*ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks))),checked((decimal)y));
            }
            var (ix,iy)=_tf.ScreenToNumeric(p);var (localX,localY)=_inverse.TransformPoint(ix,iy);
            if(!Core.Rendering.AiChartTimeAxis.TryTimeAt(TimeMap!,localX,out var time))throw new ArgumentOutOfRangeException(nameof(p));
            return new(time,checked((decimal)localY));
        }
        public global::Avalonia.Point NumericToScreen(double x,double y){var (u,v)=World.Matrix.TransformPoint(x,y);return _tf.NumericToScreen(u,v);}
        public (double x,double y) ScreenToNumeric(global::Avalonia.Point p){var (x,y)=_tf.ScreenToNumeric(p);return _inverse.TransformPoint(x,y);}
        public double GetXFromTime(DateTime t)=>ChartToScreen(new(t,0)).X;
        public double GetXFromIndex(double x)=>_tf.GetXFromIndex(x);
        public double GetYFromPrice(decimal y)=>_tf.GetYFromPrice(y);
        public IReadOnlyList<DateTime>? TimeMap=>_tf.TimeMap;
        public double CanvasWidth=>_tf.CanvasWidth;public double CanvasHeight=>_tf.CanvasHeight;
        public global::Avalonia.Rect ScreenRect=>_tf.ScreenRect;
        public double ViewportX=>_tf.ViewportX;public double ViewportWidth=>_tf.ViewportWidth;public double ScaleX=>_tf.ScaleX;
        public PriceScaleType PriceScale=>_tf.PriceScale;public TransformMetadata Metadata=>_tf.Metadata;
        public void SetTimeMap(IReadOnlyList<DateTime> map)=>throw new NotSupportedException();
        public void UpdateRange(DateTime a,DateTime b,decimal c,decimal d,double? w=null,double? h=null)=>throw new NotSupportedException();
    }

    private readonly object _gate = new();
    private readonly Dictionary<Guid, TransformedGroupRecord> _groups = new();
    private readonly Dictionary<Guid, Guid> _parentByChild = new();

    public int GroupCount
    {
        get
        {
            lock (_gate)
            {
                return _groups.Count;
            }
        }
    }

    public IReadOnlyList<TransformedGroupRecord> SnapshotGroups()
    {
        lock (_gate)
        {
            return _groups.Values.ToArray();
        }
    }

    public bool TryGetGroup(Guid groupId, out TransformedGroupRecord? group)
    {
        lock (_gate)
        {
            return _groups.TryGetValue(groupId, out group);
        }
    }

    public TransformedGroupValidationResult TryAddOrUpdateGroup(
        TransformedGroupRecord record,
        PriceScaleType priceScale = PriceScaleType.Linear)
    {
        ArgumentNullException.ThrowIfNull(record);

        lock (_gate)
        {
            var candidateList = new List<TransformedGroupRecord>(_groups.Count + 1);
            foreach (var existing in _groups.Values)
            {
                if (existing.GroupId != record.GroupId)
                {
                    candidateList.Add(existing);
                }
            }
            candidateList.Add(record);

            TransformedGroupValidationResult validation = TransformedGroupValidator.ValidateGraph(candidateList, priceScale);
            if (!validation.IsValid)
            {
                return validation;
            }

            if (_groups.TryGetValue(record.GroupId, out TransformedGroupRecord? oldRecord))
            {
                foreach (TransformedGroupChildRef oldChild in oldRecord.Children)
                {
                    _parentByChild.Remove(oldChild.ChildId);
                }
            }

            _groups[record.GroupId] = record;
            foreach (TransformedGroupChildRef child in record.Children)
            {
                _parentByChild[child.ChildId] = record.GroupId;
            }

            return validation;
        }
    }

    public bool TryRemoveGroup(Guid groupId)
    {
        lock (_gate)
        {
            if (!_groups.Remove(groupId, out TransformedGroupRecord? removed))
            {
                return false;
            }

            foreach (TransformedGroupChildRef child in removed.Children)
            {
                _parentByChild.Remove(child.ChildId);
            }

            return true;
        }
    }

    public bool TryResolveWorldTransform(Guid nodeId, out AffineMatrix2D worldTransform)
    {
        lock (_gate)
        {
            worldTransform = AffineMatrix2D.Identity;
            if (nodeId == Guid.Empty)
            {
                return false;
            }

            // Collect ancestor chain [nodeGroup -> ... -> root] up to MaxNestingDepth + 2 hops.
            Span<AffineMatrix2D> chain = stackalloc AffineMatrix2D[TransformedGroupLimits.MaxNestingDepth + 2];
            int count = 0;

            if (_groups.TryGetValue(nodeId, out TransformedGroupRecord? selfGroup))
            {
                chain[count++] = selfGroup.Transform.ToMatrix();
            }

            Guid current = nodeId;
            while (_parentByChild.TryGetValue(current, out Guid parentId) &&
                   _groups.TryGetValue(parentId, out TransformedGroupRecord? parentGroup))
            {
                if (count >= chain.Length)
                {
                    return false;
                }

                chain[count++] = parentGroup.Transform.ToMatrix();
                current = parentId;
            }

            if (count == 0)
            {
                return false;
            }

            AffineMatrix2D composed = AffineMatrix2D.Identity;
            for (int i = count - 1; i >= 0; i--)
            {
                composed = AffineMatrix2D.Multiply(composed, chain[i]);
            }

            worldTransform = composed;
            return true;
        }
    }

    public bool TryHitTestInverseTransform(
        Guid nodeId,
        double worldX,
        double worldY,
        out double localX,
        out double localY)
    {
        localX = 0.0;
        localY = 0.0;
        if (!TryResolveWorldTransform(nodeId, out AffineMatrix2D world))
        {
            return false;
        }

        if (!world.TryInvert(out AffineMatrix2D inverse))
        {
            return false;
        }

        (localX, localY) = inverse.TransformPoint(worldX, worldY);
        return double.IsFinite(localX) && double.IsFinite(localY);
    }

    public IReadOnlyList<FlattenedGroupObject> FlattenObjects(Guid rootGroupId)
    {
        lock (_gate)
        {
            if (!_groups.TryGetValue(rootGroupId, out TransformedGroupRecord? root))
            {
                return Array.Empty<FlattenedGroupObject>();
            }

            var output = new List<FlattenedGroupObject>();
            FlattenPreOrder(root, root.Transform.ToMatrix(), depth: 0, output);
            return output;
        }
    }

    private void FlattenPreOrder(
        TransformedGroupRecord group,
        AffineMatrix2D groupWorld,
        int depth,
        List<FlattenedGroupObject> output)
    {
        if (depth > TransformedGroupLimits.MaxNestingDepth ||
            output.Count >= TransformedGroupLimits.MaxFlattenedObjects)
        {
            return;
        }

        foreach (TransformedGroupChildRef child in group.Children)
        {
            if (output.Count >= TransformedGroupLimits.MaxFlattenedObjects)
            {
                return;
            }

            if (child.IsSubgroup)
            {
                if (_groups.TryGetValue(child.ChildId, out TransformedGroupRecord? subgroup))
                {
                    AffineMatrix2D childWorld = AffineMatrix2D.Multiply(groupWorld, subgroup.Transform.ToMatrix());
                    FlattenPreOrder(subgroup, childWorld, depth + 1, output);
                }
            }
            else
            {
                output.Add(new FlattenedGroupObject(child.ChildId, groupWorld, depth));
            }
        }
    }
}
