using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Media;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Rendering;

namespace StockAnalyzer.Avalonia.Drawing.Objects;

/// <summary>
/// Declarative vector path <see cref="IChartObject"/> supporting curves, quadratic/cubic Beziers,
/// W3C SVG elliptical arcs, fills, and strict domain isolation between
/// <see cref="VectorPathCoordinateDomain.DataTimePrice"/> and <see cref="VectorPathCoordinateDomain.NormalizedViewport"/>.
/// Reuses cached native Skia objects and cached document/path state for ZeroAllocation 60fps rendering.
/// </summary>
public sealed class VectorPathObject : IChartObject, IDisposable
{
    private readonly NativeResourceGate _gate = new();
    private readonly SKPath _cachedPath = new();
    private readonly SKPath _hitTestStrokePath = new();
    private readonly SKPaint _strokePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true };
    private readonly SKPaint _fillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _hitTestPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
    private readonly string _idString;

    private List<VectorPathCommand> _commands = new();
    private VectorPathDocument? _cachedDocument;
    private int _cachedCommandCount = -1;
    private ulong _cachedCommandHash;
    private VectorPathCoordinateDomain _cachedDomain;
    private VectorPathTransform _cachedDocTransform;
    private string? _cachedCustomName;
    private uint _cachedStrokeArgb;
    private uint _cachedFillArgb;
    private double _cachedThickness;
    private double _cachedStrokeOpacity;
    private double _cachedFillOpacity;
    private DrawingStrokeStyle _cachedLineStyle;
    private VectorPathLineCap _cachedLineCap;
    private VectorPathLineJoin _cachedLineJoin;
    private float _cachedMiterLimit;
    private bool _cachedIsFilled;
    private VectorPathFillRule _cachedFillRule;

    private bool _hasBuiltPath;
    private bool _cachedPathIsValid;
    private TransformedGroupRegistry.GroupFrame? _groupFrame;
    private int _groupAxisVersion;
    private double _cachedViewportX = double.NaN;
    private double _cachedScaleX = double.NaN;
    private double _cachedCanvasWidth = double.NaN;
    private double _cachedCanvasHeight = double.NaN;
    private global::Avalonia.Rect _cachedScreenRect;
    private PriceScaleType _cachedPriceScale;
    private global::Avalonia.Point _cachedDataProbeStart;
    private global::Avalonia.Point _cachedDataProbeEnd;

    public VectorPathObject()
    {
        Id = Guid.NewGuid();
        _idString = Id.ToString("N");
    }

    public VectorPathObject(VectorPathCoordinateDomain domain, IEnumerable<VectorPathCommand> commands)
        : this()
    {
        Domain = domain;
        if (commands is not null)
        {
            _commands = new List<VectorPathCommand>(commands);
        }
    }

    public Guid Id { get; }

    public ChartObjectType Type => ChartObjectType.VectorPath;

    public string? CustomName { get; set; }

    public List<ChartPoint> Points { get; } = new();

    [Category("Style")]
    [DisplayName("Color")]
    [ParameterTag(DrawingParameterTags.Common)]
    public Color Color { get; set; } = DrawingThemeContext.DefaultColor;

    [Category("Style")]
    [DisplayName("Thickness")]
    [Range(0.1, 50.0)]
    [ParameterTag(DrawingParameterTags.Common)]
    public double Thickness { get; set; } = DrawingThemeContext.DefaultStrokeThickness;

    [JsonIgnore]
    public bool IsSelected { get; set; }

    [Category("Style")]
    [DisplayName("Visible")]
    [ParameterTag(DrawingParameterTags.Common)]
    public bool IsVisible { get; set; } = true;

    [Category("Style")]
    [DisplayName("Locked")]
    [ParameterTag(DrawingParameterTags.Common)]
    public bool IsLocked { get; set; }
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Common)]
    public bool IsPinnedToChart { get; set; } = false;

    [Category("Style")]
    [DisplayName("Z-Index")]
    [Range(0, 100)]
    [ParameterTag(DrawingParameterTags.Common)]
    public int ZIndex { get; set; }

    public int Priority { get; set; }

    [Category("Coordinates")]
    [DisplayName("Move Axis Mode")]
    [ParameterTag(DrawingParameterTags.Geometry)]
    public DrawingMoveAxisMode MoveAxisMode { get; set; } = DrawingMoveAxisMode.XY;

    public bool IsMoveAxisModeExplicit { get; set; }

    public int AnchorPointIndex { get; set; }

    [Category("Coordinates")]
    [DisplayName("Panel Index")]
    [ParameterTag(DrawingParameterTags.Geometry)]
    public int PanelIndex { get; set; } = -1;

    [JsonIgnore]
    public SKColor SkiaColor => new(Color.R, Color.G, Color.B, Color.A);

    [Category("Coordinates")]
    [ParameterTag(DrawingParameterTags.Geometry)]
    public VectorPathCoordinateDomain Domain { get; set; } = VectorPathCoordinateDomain.NormalizedViewport;

    [Category("Geometry")]
    [ParameterTag(DrawingParameterTags.Geometry)]
    public List<VectorPathCommand> Commands
    {
        get => _commands;
        set
        {
            _commands = value is null ? new List<VectorPathCommand>() : new List<VectorPathCommand>(value);
            _cachedDocument = null;
            _hasBuiltPath = false;
        }
    }

    [Category("Geometry")]
    [ParameterTag(DrawingParameterTags.Geometry)]
    public VectorPathTransform Transform { get; set; } = VectorPathTransform.Identity;

    [Category("Style")]
    [ParameterTag(DrawingParameterTags.Common)]
    public DrawingStrokeStyle LineStyle { get; set; } = DrawingStrokeStyle.Solid;

    [Category("Style")]
    [ParameterTag(DrawingParameterTags.Common)]
    public DrawingBlendMode BlendMode { get; set; } = DrawingBlendMode.Normal;

    [Category("Style")]
    [ParameterTag(DrawingParameterTags.Common)]
    public VectorPathLineCap LineCap { get; set; } = VectorPathLineCap.Butt;

    [Category("Style")]
    [ParameterTag(DrawingParameterTags.Common)]
    public VectorPathLineJoin LineJoin { get; set; } = VectorPathLineJoin.Miter;

    [Category("Style")]
    [ParameterTag(DrawingParameterTags.Common)]
    public float MiterLimit { get; set; } = VectorPathLimits.DefaultMiterLimit;

    [Category("Style")]
    [ParameterTag(DrawingParameterTags.Common)]
    public double StrokeOpacity { get; set; } = 1.0;

    [Category("Fill")]
    [ParameterTag(DrawingParameterTags.Fill)]
    public bool IsFilled { get; set; }

    [Category("Fill")]
    [ParameterTag(DrawingParameterTags.Fill)]
    public Color FillColor { get; set; } = DrawingThemeContext.DefaultColor;

    [Category("Fill")]
    [ParameterTag(DrawingParameterTags.Fill)]
    public double FillOpacity { get; set; } = 0.25;

    [Category("Fill")]
    [ParameterTag(DrawingParameterTags.Fill)]
    public VectorPathFillRule FillRule { get; set; } = VectorPathFillRule.Winding;

    public VectorPathDocument ToDocument() => new()
    {
        Id = _idString,
        Label = CustomName,
        Domain = Domain,
        Commands = _commands,
        Transform = Transform,
        Style = new VectorPathStyle
        {
            StrokeArgb = ToArgb(Color),
            StrokeWidthPx = Thickness,
            StrokeOpacity = StrokeOpacity,
            StrokeDash = MapStrokeDash(LineStyle),
            LineCap = LineCap,
            LineJoin = LineJoin,
            MiterLimit = MiterLimit,
            IsFilled = IsFilled,
            FillArgb = ToArgb(FillColor),
            FillOpacity = FillOpacity,
            FillRule = FillRule
        }
    };

    public void Render(SKCanvas canvas, ICoordinateTransform transform)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || !IsVisible || canvas == null || transform == null)
            {
                return;
            }

            if (!EnsureBuiltPathLocked(transform, out VectorPathDocument doc))
            {
                return;
            }

            SKBlendMode skBlend = BlendMode.ToSkBlendMode();
            if (IsFilled && FillOpacity > 0.0)
            {
                _fillPaint.Color = VectorPathSkiaBuilder.WithOpacity(doc.Style.FillArgb, FillOpacity);
                _fillPaint.BlendMode = skBlend;
                canvas.DrawPath(_cachedPath, _fillPaint);
            }

            if (StrokeOpacity > 0.0)
            {
                _strokePaint.Color = VectorPathSkiaBuilder.WithOpacity(doc.Style.StrokeArgb, StrokeOpacity);
                _strokePaint.StrokeWidth = (float)Thickness;
                _strokePaint.StrokeCap = VectorPathSkiaBuilder.ToSkStrokeCap(LineCap);
                _strokePaint.StrokeJoin = VectorPathSkiaBuilder.ToSkStrokeJoin(LineJoin);
                _strokePaint.StrokeMiter = MiterLimit;
                _strokePaint.PathEffect = LineStyle.ToSkPathEffect();
                _strokePaint.BlendMode = skBlend;
                canvas.DrawPath(_cachedPath, _strokePaint);
            }

            if (IsSelected)
            {
                if (Points.Count > 0)
                {
                    for (int i = 0; i < Points.Count; i++)
                    {
                        global::Avalonia.Point screenAnchor = transform.ChartToScreen(Points[i]);
                        SelectionHandleRenderer.Draw(
                            canvas,
                            screenAnchor,
                            AnchorPointIndex == i ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
                    }
                }
                else
                {
                    SKRect bounds = _cachedPath.TightBounds;
                    if (!bounds.IsEmpty && float.IsFinite(bounds.Left) && float.IsFinite(bounds.Top))
                    {
                        var avaloniaBounds = new global::Avalonia.Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
                        SelectionHandleRenderer.DrawAabbHandles(canvas, avaloniaBounds);
                    }
                }
            }
        }
    }

    public bool HitTest(global::Avalonia.Point screenPoint, ICoordinateTransform transform, double tolerance = ChartConstants.DefaultHitTestTolerance)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || !IsVisible || transform == null)
            {
                return false;
            }

            if (!EnsureBuiltPathLocked(transform, out _))
            {
                return false;
            }

            float px = (float)screenPoint.X;
            float py = (float)screenPoint.Y;
            float effectiveTol = (float)Math.Max(tolerance, Thickness * 0.5);

            SKRect bounds = _cachedPath.TightBounds;
            if ((bounds.IsEmpty && transform is not TransformedGroupRegistry.GroupFrame) ||
                px < bounds.Left - effectiveTol ||
                px > bounds.Right + effectiveTol ||
                py < bounds.Top - effectiveTol ||
                py > bounds.Bottom + effectiveTol)
            {
                return false;
            }

            if (IsFilled && FillOpacity > 0.0 && _cachedPath.Contains(px, py))
            {
                return true;
            }

            _hitTestPaint.StrokeWidth = Math.Max(1.0f, effectiveTol * 2.0f);
            _hitTestPaint.StrokeCap = VectorPathSkiaBuilder.ToSkStrokeCap(LineCap);
            _hitTestPaint.StrokeJoin = VectorPathSkiaBuilder.ToSkStrokeJoin(LineJoin);
            _hitTestPaint.StrokeMiter = MiterLimit;

            _hitTestStrokePath.Rewind();
            if (_hitTestPaint.GetFillPath(_cachedPath, _hitTestStrokePath) && _hitTestStrokePath.Contains(px, py))
            {
                return true;
            }

            return HitTestSampledPolyline(px, py, effectiveTol);
        }
    }

    public void Translate(TimeSpan timeDelta, decimal priceDelta)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed)
            {
                return;
            }

            for (int i = 0; i < Points.Count; i++)
            {
                ChartPoint p = Points[i];
                Points[i] = new ChartPoint(p.Time.Add(timeDelta), p.Price + priceDelta);
            }

            if (Domain != VectorPathCoordinateDomain.DataTimePrice || _commands.Count == 0)
            {
                return;
            }

            for (int i = 0; i < _commands.Count; i++)
            {
                VectorPathCommand cmd = _commands[i];
                _commands[i] = cmd with
                {
                    Point = ShiftPoint(cmd.Point, timeDelta, priceDelta),
                    Control1 = ShiftPoint(cmd.Control1, timeDelta, priceDelta),
                    Control2 = ShiftPoint(cmd.Control2, timeDelta, priceDelta)
                };
            }

            _cachedDocument = null;
            _hasBuiltPath = false;
        }
    }

    public void Dispose()
    {
        lock (_gate.SyncRoot)
        {
            if (!_gate.TryMarkDisposed())
            {
                return;
            }

            _cachedPath.Dispose();
            _hitTestStrokePath.Dispose();
            _strokePaint.Dispose();
            _fillPaint.Dispose();
            _hitTestPaint.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private bool EnsureBuiltPathLocked(ICoordinateTransform transform, out VectorPathDocument document)
    {
        uint strokeArgb = ToArgb(Color);
        uint fillArgb = ToArgb(FillColor);
        int cmdCount = _commands.Count;
        ulong cmdHash = ComputeCommandsHash(_commands);

        bool docChanged = _cachedDocument is null
            || _cachedCommandCount != cmdCount
            || _cachedCommandHash != cmdHash
            || _cachedDomain != Domain
            || _cachedDocTransform != Transform
            || !string.Equals(_cachedCustomName, CustomName, StringComparison.Ordinal)
            || _cachedStrokeArgb != strokeArgb
            || _cachedFillArgb != fillArgb
            || !_cachedThickness.Equals(Thickness)
            || !_cachedStrokeOpacity.Equals(StrokeOpacity)
            || !_cachedFillOpacity.Equals(FillOpacity)
            || _cachedLineStyle != LineStyle
            || _cachedLineCap != LineCap
            || _cachedLineJoin != LineJoin
            || !_cachedMiterLimit.Equals(MiterLimit)
            || _cachedIsFilled != IsFilled
            || _cachedFillRule != FillRule;

        if (docChanged)
        {
            _cachedDocument = ToDocument();
            _cachedCommandCount = cmdCount;
            _cachedCommandHash = cmdHash;
            _cachedDomain = Domain;
            _cachedDocTransform = Transform;
            _cachedCustomName = CustomName;
            _cachedStrokeArgb = strokeArgb;
            _cachedFillArgb = fillArgb;
            _cachedThickness = Thickness;
            _cachedStrokeOpacity = StrokeOpacity;
            _cachedFillOpacity = FillOpacity;
            _cachedLineStyle = LineStyle;
            _cachedLineCap = LineCap;
            _cachedLineJoin = LineJoin;
            _cachedMiterLimit = MiterLimit;
            _cachedIsFilled = IsFilled;
            _cachedFillRule = FillRule;
            _hasBuiltPath = false;
        }

        document = _cachedDocument!;

        global::Avalonia.Point probeStart = default;
        global::Avalonia.Point probeEnd = default;
        if (Domain == VectorPathCoordinateDomain.DataTimePrice && cmdCount > 0)
        {
            VectorPathPoint? firstPt = _commands[0].Point;
            VectorPathPoint? lastPt = _commands[cmdCount - 1].Point;
            if (firstPt?.Time is not null && firstPt.Price.HasValue)
            {
                probeStart = transform.ChartToScreen(new ChartPoint(firstPt.Time.Value, firstPt.Price.Value));
            }
            if (lastPt?.Time is not null && lastPt.Price.HasValue)
            {
                probeEnd = transform.ChartToScreen(new ChartPoint(lastPt.Time.Value, lastPt.Price.Value));
            }
        }

        var grouped=transform as TransformedGroupRegistry.GroupFrame;
        bool transformSame = ReferenceEquals(grouped,_groupFrame) && (grouped==null || grouped.AxisVersion==_groupAxisVersion) && _hasBuiltPath
            && _cachedViewportX.Equals(transform.ViewportX)
            && _cachedScaleX.Equals(transform.ScaleX)
            && _cachedCanvasWidth.Equals(transform.CanvasWidth)
            && _cachedCanvasHeight.Equals(transform.CanvasHeight)
            && _cachedScreenRect == transform.ScreenRect
            && _cachedPriceScale == transform.PriceScale
            && _cachedDataProbeStart == probeStart
            && _cachedDataProbeEnd == probeEnd;

        if (transformSame)
        {
            return _cachedPathIsValid;
        }

        var projector = new AvaloniaProjector(Domain, Transform, transform);
        _cachedPathIsValid = VectorPathSkiaBuilder.TryBuildPath(document, ref projector, transform.PriceScale, _cachedPath, out _);
        if(_cachedPathIsValid && grouped is {ProjectWorldBeforeLog:true})
        {
            // q=a*p+b is generally not an affine transformation in log pixels.
            // The original builder has already validated the data-domain commands.
            var logProjector=new AvaloniaProjector(Domain,Transform,transform,projectWorldBeforeLog:true);
            _cachedPathIsValid=VectorPathSkiaBuilder.TryBuildPath(document,ref logProjector,transform.PriceScale,_cachedPath,out _);
        }
        else if(_cachedPathIsValid && grouped is not null) _cachedPath.Transform(grouped.Pixels);
        _groupFrame=grouped;_groupAxisVersion=grouped?.AxisVersion??0;
        _cachedViewportX = transform.ViewportX;
        _cachedScaleX = transform.ScaleX;
        _cachedCanvasWidth = transform.CanvasWidth;
        _cachedCanvasHeight = transform.CanvasHeight;
        _cachedScreenRect = transform.ScreenRect;
        _cachedPriceScale = transform.PriceScale;
        _cachedDataProbeStart = probeStart;
        _cachedDataProbeEnd = probeEnd;
        _hasBuiltPath = true;

        return _cachedPathIsValid;
    }

    private bool HitTestSampledPolyline(float px, float py, float tolerance)
    {
        int pointCount = _cachedPath.PointCount;
        if (pointCount <= 0)
        {
            return false;
        }

        int boundedCount = Math.Min(pointCount, VectorPathLimits.MaxControlPoints);
        SKPoint[]? pooled = null;
        Span<SKPoint> vertices = boundedCount <= DrawingBufferLimits.StackAllocElementThreshold
            ? stackalloc SKPoint[boundedCount]
            : (pooled = ArrayPool<SKPoint>.Shared.Rent(boundedCount)).AsSpan(0, boundedCount);

        try
        {
            for (int i = 0; i < boundedCount; i++)
            {
                vertices[i] = _cachedPath.GetPoint(i);
            }

            float tolSq = tolerance * tolerance;
            for (int i = 0; i < boundedCount; i++)
            {
                float dx = px - vertices[i].X;
                float dy = py - vertices[i].Y;
                if ((dx * dx) + (dy * dy) <= tolSq)
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            if (pooled is not null)
            {
                ArrayPool<SKPoint>.Shared.Return(pooled);
            }
        }
    }

    private static ulong ComputeCommandsHash(List<VectorPathCommand> commands)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < commands.Count; i++)
            {
                VectorPathCommand c = commands[i];
                h ^= (ulong)c.Kind;
                h *= 1099511628211UL;
                h = MixPoint(h, c.Point);
                h = MixPoint(h, c.Control1);
                h = MixPoint(h, c.Control2);
                h ^= (ulong)BitConverter.DoubleToInt64Bits(c.Rx);
                h *= 1099511628211UL;
                h ^= (ulong)BitConverter.DoubleToInt64Bits(c.Ry);
                h *= 1099511628211UL;
                h ^= (ulong)BitConverter.DoubleToInt64Bits(c.XAxisRotationDeg);
                h *= 1099511628211UL;
                h ^= c.LargeArc ? 1UL : 0UL;
                h ^= c.SweepClockwise ? 2UL : 0UL;
                h *= 1099511628211UL;
            }
            return h;
        }
    }

    private static ulong MixPoint(ulong h, VectorPathPoint? p)
    {
        if (p is null)
        {
            return (h ^ 0xFFUL) * 1099511628211UL;
        }

        unchecked
        {
            h ^= (ulong)p.Domain;
            h *= 1099511628211UL;
            h ^= (ulong)BitConverter.DoubleToInt64Bits(p.X);
            h *= 1099511628211UL;
            h ^= (ulong)BitConverter.DoubleToInt64Bits(p.Y);
            h *= 1099511628211UL;
            if (p.Time.HasValue)
            {
                h ^= (ulong)p.Time.Value.Ticks;
                h *= 1099511628211UL;
            }
            if (p.Price.HasValue)
            {
                h ^= (ulong)p.Price.Value.GetHashCode();
                h *= 1099511628211UL;
            }
            return h;
        }
    }

    private static VectorPathStrokeDash MapStrokeDash(DrawingStrokeStyle style) => style switch
    {
        DrawingStrokeStyle.Dash => VectorPathStrokeDash.Dash,
        DrawingStrokeStyle.Dot => VectorPathStrokeDash.Dot,
        _ => VectorPathStrokeDash.Solid
    };

    private static VectorPathPoint? ShiftPoint(VectorPathPoint? point, TimeSpan timeDelta, decimal priceDelta)
    {
        if (point is null || !point.Time.HasValue || !point.Price.HasValue)
        {
            return point;
        }

        return point with
        {
            Time = point.Time.Value.Add(timeDelta),
            Price = point.Price.Value + priceDelta
        };
    }

    private static uint ToArgb(Color color) =>
        ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    private readonly struct AvaloniaProjector : IVectorPathPointProjector
    {
        private readonly VectorPathCoordinateDomain _domain;
        private readonly VectorPathTransform _affine;
        private readonly ICoordinateTransform _chartTransform;
        private readonly global::Avalonia.Rect _viewportRect;
        private readonly bool _projectWorldBeforeLog;

        public AvaloniaProjector(
            VectorPathCoordinateDomain domain,
            VectorPathTransform affine,
            ICoordinateTransform chartTransform,bool projectWorldBeforeLog=false)
        {
            _projectWorldBeforeLog=projectWorldBeforeLog;
            _domain = domain;
            _affine = affine;
            _chartTransform = chartTransform;
            global::Avalonia.Rect rect = chartTransform.ScreenRect;
            _viewportRect = rect.Width > 0.0 && rect.Height > 0.0
                ? rect
                : new global::Avalonia.Rect(0.0, 0.0, chartTransform.CanvasWidth, chartTransform.CanvasHeight);
        }

        private global::Avalonia.Point Original(ChartPoint p)=>_chartTransform is TransformedGroupRegistry.GroupFrame f && !_projectWorldBeforeLog ? f.RawData(p) : _chartTransform.ChartToScreen(p);
        public bool TryProject(VectorPathPoint point, out float px, out float py)
        {
            if (_domain == VectorPathCoordinateDomain.NormalizedViewport)
            {
                (double u, double v) = _affine.Apply(point.X, point.Y);
                px = (float)(_viewportRect.Left + (u * _viewportRect.Width));
                py = (float)(_viewportRect.Top + (v * _viewportRect.Height));
                return true;
            }

            if (!point.Time.HasValue || !point.Price.HasValue)
            {
                px = 0f;
                py = 0f;
                return false;
            }

            global::Avalonia.Point screen = Original(new ChartPoint(point.Time.Value, point.Price.Value));
            double xPx = screen.X;
            double yPx = screen.Y;
            if (!_affine.IsIdentity)
            {
                xPx = (_affine.M11 * xPx) + _affine.OffsetX;
                yPx = (_affine.M22 * yPx) + _affine.OffsetY;
            }

            px = (float)xPx;
            py = (float)yPx;
            return true;
        }

        public void ResolveArcRadiiPx(VectorPathCommand command, VectorPathPoint? currentDataPoint, out double rxPx, out double ryPx)
        {
            if (_domain == VectorPathCoordinateDomain.NormalizedViewport)
            {
                double sx = Math.Sqrt((_affine.M11 * _affine.M11) + (_affine.M21 * _affine.M21));
                double sy = Math.Sqrt((_affine.M12 * _affine.M12) + (_affine.M22 * _affine.M22));
                rxPx = Math.Abs(command.Rx) * _viewportRect.Width * sx;
                ryPx = Math.Abs(command.Ry) * _viewportRect.Height * sy;
                return;
            }

            if (currentDataPoint?.Time is null || !currentDataPoint.Price.HasValue)
            {
                rxPx = 0.0;
                ryPx = 0.0;
                return;
            }

            DateTime t0 = currentDataPoint.Time.Value;
            decimal p0 = currentDataPoint.Price.Value;
            global::Avalonia.Point s0 = Original(new ChartPoint(t0, p0));
            decimal? ryDec = IndicatorCalculationHelper.ToDecimalOrNull(Math.Abs(command.Ry));
            if (!ryDec.HasValue)
            {
                rxPx = 0.0;
                ryPx = 0.0;
                return;
            }

            try
            {
                global::Avalonia.Point s1 = Original(new ChartPoint(
                    t0.AddSeconds(Math.Abs(command.Rx)),
                    p0 + ryDec.Value));
                rxPx = Math.Abs(s1.X - s0.X) * Math.Abs(_affine.M11);
                ryPx = Math.Abs(s1.Y - s0.Y) * Math.Abs(_affine.M22);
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
    }
}
