using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Chart object representing a freehand stroke captured as an exact sequence of raw points.
/// Default behavior (<see cref="StrokeSmoothingMode.None"/>, <c>SimplificationEpsilonPx == 0</c>)
/// guarantees zero smoothing, zero point elimination, and zero-allocation rendering.
/// Opt-in smoothing/simplification preserves raw <see cref="Points"/> immutably and caches
/// visual geometry by <c>(PointsSignature, SmoothingSettings, TransformSignature)</c>.
/// </summary>
public class FreehandObject : RelativeGeometricRenderer, IAabbDeformableObject
{
    public override ChartObjectType Type => ChartObjectType.Freehand;

    private readonly NativeResourceGate _gate = new();
    private SKPaint _cachedFillPaint;
    private SKPath _cachedSmoothedPath;
    private SKPath _cachedHitTestStrokePath;
    private SKPaint _cachedHitTestPaint;

    private int _cachedRawPointCount = -1;
    private ulong _cachedRawPointsHash;
    private StrokeSmoothingSettings _cachedSmoothingSettings;
    private double _cachedViewportX = double.NaN;
    private double _cachedScaleX = double.NaN;
    private double _cachedCanvasWidth = double.NaN;
    private double _cachedCanvasHeight = double.NaN;
    private Core.Models.PriceScaleType _cachedPriceScale;
    private global::Avalonia.Point _cachedProbeStart;
    private global::Avalonia.Point _cachedProbeMid;
    private global::Avalonia.Point _cachedProbeEnd;
    private int _cachedRenderedCount;
    private SKPoint _cachedSinglePoint;
    private int _cacheRebuildCount;

    private StrokeSmoothingMode _smoothingMode = StrokeSmoothingMode.None;
    private StrokeSimplificationDomain _simplificationDomain = StrokeSimplificationDomain.ScreenPixels;
    private double _simplificationEpsilonPx = 0.0;
    private double _smoothingTension = 0.0;
    private double? _cornerAngleThresholdDeg;

    [Category("Smoothing")]
    [DisplayName("Smoothing Mode")]
    [ParameterTag(DrawingParameterTags.Common)]
    public StrokeSmoothingMode SmoothingMode
    {
        get => _smoothingMode;
        set => _smoothingMode = Enum.IsDefined(value) ? value : StrokeSmoothingMode.None;
    }

    [Category("Smoothing")]
    [DisplayName("Simplification Domain")]
    [ParameterTag(DrawingParameterTags.Common)]
    public StrokeSimplificationDomain SimplificationDomain
    {
        get => _simplificationDomain;
        set => _simplificationDomain = Enum.IsDefined(value) ? value : StrokeSimplificationDomain.ScreenPixels;
    }

    [Category("Smoothing")]
    [DisplayName("Simplification Epsilon (px)")]
    [Range(0.0, 50.0)]
    [ParameterTag(DrawingParameterTags.Common)]
    public double SimplificationEpsilonPx
    {
        get => _simplificationEpsilonPx;
        set => _simplificationEpsilonPx = double.IsFinite(value)
            ? Math.Clamp(value, StrokeSmoothingLimits.MinEpsilonPx, StrokeSmoothingLimits.MaxEpsilonPx)
            : 0.0;
    }

    [Category("Smoothing")]
    [DisplayName("Smoothing Tension")]
    [Range(0.0, 1.0)]
    [ParameterTag(DrawingParameterTags.Common)]
    public double SmoothingTension
    {
        get => _smoothingTension;
        set => _smoothingTension = double.IsFinite(value)
            ? Math.Clamp(value, StrokeSmoothingLimits.MinTension, StrokeSmoothingLimits.MaxTension)
            : 0.0;
    }

    [Category("Smoothing")]
    [DisplayName("Corner Angle Threshold (deg)")]
    [ParameterTag(DrawingParameterTags.Common)]
    public double? CornerAngleThresholdDeg
    {
        get => _cornerAngleThresholdDeg;
        set => _cornerAngleThresholdDeg = (value.HasValue && double.IsFinite(value.Value) &&
            value.Value > StrokeSmoothingLimits.MinCornerAngleDeg &&
            value.Value < StrokeSmoothingLimits.MaxCornerAngleDeg)
            ? value.Value
            : null;
    }

    [JsonIgnore]
    internal int CacheRebuildCount => _cacheRebuildCount;

    [JsonIgnore]
    internal int LastRenderedSimplifiedPointCount => _cachedRenderedCount;

    public StrokeSmoothingSettings GetSmoothingSettings() => new(
        SmoothingMode,
        SimplificationDomain,
        SimplificationEpsilonPx,
        SmoothingTension,
        CornerAngleThresholdDeg);

    public void ApplySmoothingSettings(StrokeSmoothingSettings settings)
    {
        settings.Validate();
        _smoothingMode = settings.Mode;
        _simplificationDomain = settings.Domain;
        _simplificationEpsilonPx = settings.SimplificationEpsilonPx;
        _smoothingTension = settings.Tension;
        _cornerAngleThresholdDeg = settings.CornerAngleThresholdDeg;
    }

    private SKPaint EnsureFillPaint()
    {
        var fillPaint = _cachedFillPaint;
        if (fillPaint == null || fillPaint.Handle == IntPtr.Zero)
        {
            fillPaint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                IsAntialias = true
            };
            _cachedFillPaint = fillPaint;
        }
        return fillPaint;
    }

    public FreehandObject()
    {
        Color = DrawingThemeContext.DefaultColor;
        Thickness = DrawingThemeContext.DefaultStrokeThickness;

        var paint = EnsurePaint();
        paint.StrokeCap = SKStrokeCap.Round;
        paint.StrokeJoin = SKStrokeJoin.Round;

        _cachedFillPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };
        _cachedSmoothedPath = new SKPath();
        _cachedHitTestStrokePath = new SKPath();
        _cachedHitTestPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = false,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };
    }

    public FreehandObject(IEnumerable<ChartPoint> points) : this()
    {
        if (points == null)
        {
            throw new ArgumentNullException(nameof(points));
        }
        Points.AddRange(points);
    }

    protected override void DrawGeometry(SKCanvas canvas, ICoordinateTransform transform)
    {
        if (Points.Count == 0)
        {
            return;
        }

        StrokeSmoothingSettings settings = GetSmoothingSettings();
        if (settings.IsDefaultLegacy)
        {
            DrawLegacyRawGeometry(canvas, transform);
            return;
        }

        DrawOptInSmoothedGeometry(canvas, transform, settings);
    }

    private void DrawLegacyRawGeometry(SKCanvas canvas, ICoordinateTransform transform)
    {
        if (Points.Count == 1)
        {
            DrawSinglePoint(canvas, transform, Points[0]);
            return;
        }

        bool allIdentical = true;
        var first = Points[0];
        for (int i = 1; i < Points.Count; i++)
        {
            if (Points[i].Time != first.Time || Points[i].Price != first.Price)
            {
                allIdentical = false;
                break;
            }
        }

        if (allIdentical)
        {
            DrawSinglePoint(canvas, transform, first);
            return;
        }

        var paint = EnsurePaint();
        var path = EnsurePath();

        paint.StrokeCap = SKStrokeCap.Round;
        paint.StrokeJoin = SKStrokeJoin.Round;

        path.Reset();
        var startPt = transform.ChartToScreen(Points[0]);
        path.MoveTo((float)startPt.X, (float)startPt.Y);

        for (int i = 1; i < Points.Count; i++)
        {
            var nextPt = transform.ChartToScreen(Points[i]);
            path.LineTo((float)nextPt.X, (float)nextPt.Y);
        }

        canvas.DrawPath(path, paint);
    }

    private void DrawOptInSmoothedGeometry(SKCanvas canvas, ICoordinateTransform transform, StrokeSmoothingSettings settings)
    {
        EnsureSmoothedCache(transform, settings);

        if (_cachedRenderedCount == 0)
        {
            return;
        }

        if (_cachedRenderedCount == 1)
        {
            var fillPaint = EnsureFillPaint();
            fillPaint.Color = SkiaColor;
            float radius = (float)(Thickness / 2.0);
            canvas.DrawCircle(_cachedSinglePoint.X, _cachedSinglePoint.Y, radius, fillPaint);
            return;
        }

        var paint = EnsurePaint();
        paint.StrokeCap = SKStrokeCap.Round;
        paint.StrokeJoin = SKStrokeJoin.Round;
        canvas.DrawPath(_cachedSmoothedPath!, paint);
    }

    private void EnsureSmoothedCache(ICoordinateTransform transform, StrokeSmoothingSettings settings)
    {
        int count = Math.Min(Points.Count, DrawingInteractionLimits.MaxStrokeSamples);
        if (count == 0)
        {
            _cachedRenderedCount = 0;
            return;
        }

        ulong pointsHash = ComputeRawPointsHash(count);
        global::Avalonia.Point probeStart = transform.ChartToScreen(Points[0]);
        global::Avalonia.Point probeMid = transform.ChartToScreen(Points[count / 2]);
        global::Avalonia.Point probeEnd = transform.ChartToScreen(Points[count - 1]);

        if (_cachedSmoothedPath.Handle != IntPtr.Zero &&
            _cachedRawPointCount == count &&
            _cachedRawPointsHash == pointsHash &&
            _cachedSmoothingSettings == settings &&
            _cachedViewportX.Equals(transform.ViewportX) &&
            _cachedScaleX.Equals(transform.ScaleX) &&
            _cachedCanvasWidth.Equals(transform.CanvasWidth) &&
            _cachedCanvasHeight.Equals(transform.CanvasHeight) &&
            _cachedPriceScale == transform.PriceScale &&
            _cachedProbeStart == probeStart &&
            _cachedProbeMid == probeMid &&
            _cachedProbeEnd == probeEnd)
        {
            return;
        }

        _cachedSmoothedPath.Rewind();

        SKPoint[]? rentedRaw = null;
        SKPoint[]? rentedSimplified = null;
        bool[]? rentedCorners = null;

        Span<SKPoint> screenPoints = count <= DrawingBufferLimits.StackAllocElementThreshold
            ? stackalloc SKPoint[count]
            : (rentedRaw = ArrayPool<SKPoint>.Shared.Rent(count)).AsSpan(0, count);

        Span<SKPoint> simplified = count <= DrawingBufferLimits.StackAllocElementThreshold
            ? stackalloc SKPoint[count]
            : (rentedSimplified = ArrayPool<SKPoint>.Shared.Rent(count)).AsSpan(0, count);

        Span<bool> cornerFlags = count <= DrawingBufferLimits.StackAllocElementThreshold
            ? stackalloc bool[count]
            : (rentedCorners = ArrayPool<bool>.Shared.Rent(count)).AsSpan(0, count);

        try
        {
            bool normalizeViewport = settings.Domain == StrokeSimplificationDomain.NormalizedViewport &&
                                     transform.CanvasWidth > 1.0 &&
                                     transform.CanvasHeight > 1.0;

            double scaleW = normalizeViewport ? transform.CanvasWidth : 1.0;
            double scaleH = normalizeViewport ? transform.CanvasHeight : 1.0;
            double effectiveEpsilon = settings.SimplificationEpsilonPx;
            if (normalizeViewport && effectiveEpsilon > 0.0)
            {
                effectiveEpsilon = effectiveEpsilon / Math.Max(1.0, Math.Min(scaleW, scaleH));
            }

            int validCount = 0;
            for (int i = 0; i < count; i++)
            {
                global::Avalonia.Point pt = transform.ChartToScreen(Points[i]);
                if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
                {
                    continue;
                }

                float sx = (float)(pt.X / scaleW);
                float sy = (float)(pt.Y / scaleH);
                var candidate = new SKPoint(sx, sy);

                if (validCount == 0 || BezierSplineMath.DistanceSquared(screenPoints[validCount - 1], candidate) >= BezierSplineMath.EpsilonSquared)
                {
                    screenPoints[validCount++] = candidate;
                }
            }

            if (validCount == 0)
            {
                _cachedRenderedCount = 0;
            }
            else if (validCount == 1)
            {
                _cachedRenderedCount = 1;
                _cachedSinglePoint = new SKPoint(
                    (float)(screenPoints[0].X * scaleW),
                    (float)(screenPoints[0].Y * scaleH));
            }
            else
            {
                int m = StrokeSimplifier.Simplify(
                    screenPoints.Slice(0, validCount),
                    simplified.Slice(0, validCount),
                    effectiveEpsilon,
                    settings.CornerAngleThresholdDeg,
                    cornerFlags.Slice(0, validCount));

                if (normalizeViewport)
                {
                    for (int i = 0; i < m; i++)
                    {
                        simplified[i] = new SKPoint(
                            (float)(simplified[i].X * scaleW),
                            (float)(simplified[i].Y * scaleH));
                    }
                }

                _cachedRenderedCount = m;
                if (m == 1)
                {
                    _cachedSinglePoint = simplified[0];
                }
                else if (m >= 2)
                {
                    BuildSmoothedPath(_cachedSmoothedPath, simplified.Slice(0, m), cornerFlags.Slice(0, m), settings);
                }
            }

            _cachedRawPointCount = count;
            _cachedRawPointsHash = pointsHash;
            _cachedSmoothingSettings = settings;
            _cachedViewportX = transform.ViewportX;
            _cachedScaleX = transform.ScaleX;
            _cachedCanvasWidth = transform.CanvasWidth;
            _cachedCanvasHeight = transform.CanvasHeight;
            _cachedPriceScale = transform.PriceScale;
            _cachedProbeStart = probeStart;
            _cachedProbeMid = probeMid;
            _cachedProbeEnd = probeEnd;
            _cacheRebuildCount++;
        }
        finally
        {
            if (rentedRaw is not null) ArrayPool<SKPoint>.Shared.Return(rentedRaw);
            if (rentedSimplified is not null) ArrayPool<SKPoint>.Shared.Return(rentedSimplified);
            if (rentedCorners is not null) ArrayPool<bool>.Shared.Return(rentedCorners);
        }
    }

    private static void BuildSmoothedPath(
        SKPath targetPath,
        ReadOnlySpan<SKPoint> points,
        ReadOnlySpan<bool> cornerFlags,
        StrokeSmoothingSettings settings)
    {
        if (points.Length < 2)
        {
            return;
        }

        if (settings.Mode == StrokeSmoothingMode.None || points.Length == 2)
        {
            targetPath.MoveTo(points[0]);
            for (int i = 1; i < points.Length; i++)
            {
                targetPath.LineTo(points[i]);
            }
            return;
        }

        int runStart = 0;
        bool isFirstRun = true;
        for (int i = 1; i < points.Length; i++)
        {
            bool splitAtCorner = settings.CornerAngleThresholdDeg.HasValue && i < points.Length - 1 && cornerFlags[i];
            if (splitAtCorner || i == points.Length - 1)
            {
                ReadOnlySpan<SKPoint> run = points.Slice(runStart, i - runStart + 1);
                if (settings.Mode == StrokeSmoothingMode.CatmullRomCentripetal)
                {
                    BezierSplineMath.BuildCentripetalCatmullRomSplinePath(targetPath, run, settings.Tension, emitInitialMoveTo: isFirstRun);
                }
                else
                {
                    BezierSplineMath.AppendUniformCatmullRomSplineRun(targetPath, run, settings.Tension, emitInitialMoveTo: isFirstRun);
                }

                isFirstRun = false;
                runStart = i;
            }
        }
    }

    private ulong ComputeRawPointsHash(int count)
    {
        unchecked
        {
            ulong hash = 14695981039346656037UL;
            for (int i = 0; i < count; i++)
            {
                ChartPoint p = Points[i];
                hash ^= (ulong)p.Time.Ticks;
                hash *= 1099511628211UL;
                hash ^= (ulong)p.Price.GetHashCode();
                hash *= 1099511628211UL;
            }
            return hash;
        }
    }

    public override void Render(SKCanvas canvas, ICoordinateTransform transform)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || !IsVisible || canvas == null || transform == null) return;

            var paint = EnsurePaint();
            var path = EnsurePath();

            paint.Color = SkiaColor;
            paint.StrokeWidth = (float)Thickness;
            paint.PathEffect = StrokeStyle.ToSkPathEffect();
            path.Reset();

            DrawGeometry(canvas, transform);

            if (IsSelected && Points.Count > 0)
            {
                EnsureDataBounds();
                var pMin = transform.ChartToScreen(new ChartPoint(_minTime, _maxPrice));
                var pMax = transform.ChartToScreen(new ChartPoint(_maxTime, _minPrice));
                double left = Math.Min(pMin.X, pMax.X);
                double right = Math.Max(pMin.X, pMax.X);
                double top = Math.Min(pMin.Y, pMax.Y);
                double bottom = Math.Max(pMin.Y, pMax.Y);
                var aabbRect = new global::Avalonia.Rect(left, top, Math.Max(1.0, right - left), Math.Max(1.0, bottom - top));
                SelectionHandleRenderer.DrawAabbHandles(
                    canvas,
                    aabbRect,
                    handleColor: DrawingThemeContext.HandleColor,
                    anchorColor: DrawingThemeContext.AnchorPointColor,
                    frameColor: DrawingThemeContext.DefaultSkColor,
                    anchorHandleIndex: AnchorPointIndex);
            }
        }
    }

    private void DrawSinglePoint(SKCanvas canvas, ICoordinateTransform transform, ChartPoint chartPoint)
    {
        var fillPaint = EnsureFillPaint();
        fillPaint.Color = SkiaColor;
        var screenPt = transform.ChartToScreen(chartPoint);
        float radius = (float)(Thickness / 2.0);
        canvas.DrawCircle((float)screenPt.X, (float)screenPt.Y, radius, fillPaint);
    }

    private DateTime _minTime = DateTime.MaxValue;
    private DateTime _maxTime = DateTime.MinValue;
    private decimal _minPrice = decimal.MaxValue;
    private decimal _maxPrice = decimal.MinValue;
    private int _boundsPointCount = -1;

    private void EnsureDataBounds()
    {
        if (_boundsPointCount == Points.Count) return;
        if (Points.Count == 0)
        {
            _minTime = _maxTime = DateTime.MinValue;
            _minPrice = _maxPrice = 0m;
            _boundsPointCount = 0;
            return;
        }

        DateTime minT = Points[0].Time;
        DateTime maxT = Points[0].Time;
        decimal minP = Points[0].Price;
        decimal maxP = Points[0].Price;

        for (int i = 1; i < Points.Count; i++)
        {
            var p = Points[i];
            if (p.Time < minT) minT = p.Time;
            if (p.Time > maxT) maxT = p.Time;
            if (p.Price < minP) minP = p.Price;
            if (p.Price > maxP) maxP = p.Price;
        }

        _minTime = minT;
        _maxTime = maxT;
        _minPrice = minP;
        _maxPrice = maxP;
        _boundsPointCount = Points.Count;
    }

    /// <summary>
    /// Gets the axis-aligned bounding box of the freehand stroke in chart coordinates.
    /// </summary>
    public void GetDataBounds(out DateTime minTime, out DateTime maxTime, out decimal minPrice, out decimal maxPrice)
    {
        EnsureDataBounds();
        minTime = _minTime;
        maxTime = _maxTime;
        minPrice = _minPrice;
        maxPrice = _maxPrice;
    }

    /// <summary>
    /// Computes the 8 deformation handle positions in screen coordinates:
    /// 0=TopLeft, 1=TopCenter, 2=TopRight, 3=RightCenter,
    /// 4=BottomRight, 5=BottomCenter, 6=BottomLeft, 7=LeftCenter.
    /// </summary>
    public global::Avalonia.Point[] GetAabbHandlePositions(ICoordinateTransform transform)
    {
        EnsureDataBounds();
        var pMin = transform.ChartToScreen(new ChartPoint(_minTime, _maxPrice));
        var pMax = transform.ChartToScreen(new ChartPoint(_maxTime, _minPrice));
        double left = Math.Min(pMin.X, pMax.X);
        double right = Math.Max(pMin.X, pMax.X);
        double top = Math.Min(pMin.Y, pMax.Y);
        double bottom = Math.Max(pMin.Y, pMax.Y);
        double midX = (left + right) * 0.5;
        double midY = (top + bottom) * 0.5;

        return new global::Avalonia.Point[]
        {
            new global::Avalonia.Point(left, top),
            new global::Avalonia.Point(midX, top),
            new global::Avalonia.Point(right, top),
            new global::Avalonia.Point(right, midY),
            new global::Avalonia.Point(right, bottom),
            new global::Avalonia.Point(midX, bottom),
            new global::Avalonia.Point(left, bottom),
            new global::Avalonia.Point(left, midY)
        };
    }

    public override bool HitTest(global::Avalonia.Point screenPoint, ICoordinateTransform transform, double tolerance = ChartConstants.DefaultHitTestTolerance)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || Points.Count == 0 || !IsVisible || transform == null)
            {
                return false;
            }

            double effectiveTolerance = Math.Max(tolerance, Thickness / 2.0);
            StrokeSmoothingSettings settings = GetSmoothingSettings();

            if (!settings.IsDefaultLegacy)
            {
                EnsureSmoothedCache(transform, settings);
                if (_cachedRenderedCount == 0)
                {
                    return false;
                }

                if (_cachedRenderedCount == 1)
                {
                    double dx = screenPoint.X - _cachedSinglePoint.X;
                    double dy = screenPoint.Y - _cachedSinglePoint.Y;
                    return ((dx * dx) + (dy * dy)) <= (effectiveTolerance * effectiveTolerance);
                }

                _cachedHitTestPaint.StrokeWidth = (float)Math.Max(1.0, effectiveTolerance * 2.0);
                _cachedHitTestStrokePath.Rewind();

                return _cachedHitTestPaint.GetFillPath(_cachedSmoothedPath, _cachedHitTestStrokePath) &&
                       _cachedHitTestStrokePath.Contains((float)screenPoint.X, (float)screenPoint.Y);
            }

        if (Points.Count == 1)
        {
            var p = transform.ChartToScreen(Points[0]);
            double dx = screenPoint.X - p.X;
            double dy = screenPoint.Y - p.Y;
            return (dx * dx + dy * dy) <= (effectiveTolerance * effectiveTolerance);
        }

        EnsureDataBounds();
        var pMin = transform.ChartToScreen(new ChartPoint(_minTime, _maxPrice));
        var pMax = transform.ChartToScreen(new ChartPoint(_maxTime, _minPrice));
        double left = Math.Min(pMin.X, pMax.X) - effectiveTolerance;
        double right = Math.Max(pMin.X, pMax.X) + effectiveTolerance;
        double top = Math.Min(pMin.Y, pMax.Y) - effectiveTolerance;
        double bottom = Math.Max(pMin.Y, pMax.Y) + effectiveTolerance;

        if (screenPoint.X < left || screenPoint.X > right || screenPoint.Y < top || screenPoint.Y > bottom)
        {
            return false;
        }

        SKPoint target = new SKPoint((float)screenPoint.X, (float)screenPoint.Y);
        var prevScreen = transform.ChartToScreen(Points[0]);
        SKPoint skPrev = new SKPoint((float)prevScreen.X, (float)prevScreen.Y);

        for (int i = 1; i < Points.Count; i++)
        {
            var currScreen = transform.ChartToScreen(Points[i]);
            SKPoint skCurr = new SKPoint((float)currScreen.X, (float)currScreen.Y);

            if (BezierSplineMath.DistancePointToSegment(target, skPrev, skCurr) <= effectiveTolerance)
            {
                return true;
            }

            skPrev = skCurr;
        }

        return false;
        }
    }

    /// <summary>
    /// Translates all freehand points rigidly by the specified time and price deltas.
    /// Invalidates cached data bounds.
    /// </summary>
    public override void Translate(TimeSpan timeDelta, decimal priceDelta)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed) return;

            for (int i = 0; i < Points.Count; i++)
            {
                Points[i] = new ChartPoint(Points[i].Time.Add(timeDelta), Points[i].Price + priceDelta);
            }
            _boundsPointCount = -1;
        }
    }

    /// <summary>
    /// Deforms the freehand stroke to fit the new axis-aligned bounding box.
    /// Applies normalized affine mapping per Section 1.2.1 with zero-span guards.
    /// </summary>
    public void TransformAabb(DateTime newMinTime, DateTime newMaxTime, decimal newMinPrice, decimal newMaxPrice)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || Points.Count == 0) return;

            EnsureDataBounds();

        if (Points.Count == 1)
        {
            Points[0] = new ChartPoint(newMinTime, newMinPrice);
            _boundsPointCount = -1;
            EnsureDataBounds();
            return;
        }

        TimeSpan currentDeltaT = _maxTime - _minTime;
        decimal currentDeltaP = _maxPrice - _minPrice;
        TimeSpan targetDeltaT = newMaxTime - newMinTime;
        decimal targetDeltaP = newMaxPrice - newMinPrice;

        for (int i = 0; i < Points.Count; i++)
        {
            var p = Points[i];
            DateTime newTime;
            if (currentDeltaT.Ticks > 0)
            {
                double ratioT = (double)(p.Time.Ticks - _minTime.Ticks) / (double)currentDeltaT.Ticks;
                long newTicks = newMinTime.Ticks + (long)Math.Round(ratioT * targetDeltaT.Ticks);
                newTime = new DateTime(newTicks, DateTimeKind.Utc);
            }
            else
            {
                newTime = newMinTime;
            }

            decimal newPrice;
            if (currentDeltaP > 0m)
            {
                decimal ratioP = (p.Price - _minPrice) / currentDeltaP;
                newPrice = newMinPrice + ratioP * targetDeltaP;
            }
            else
            {
                newPrice = newMinPrice;
            }

            Points[i] = new ChartPoint(newTime, newPrice);
        }

        _boundsPointCount = -1;
        EnsureDataBounds();
        }
    }

    public override void Dispose()
    {
        lock (_gate.SyncRoot)
        {
            if (!_gate.TryMarkDisposed())
            {
                return;
            }

            var fill = _cachedFillPaint;
            _cachedFillPaint = null!;
            fill?.Dispose();

            _cachedSmoothedPath.Dispose();
            _cachedHitTestStrokePath.Dispose();
            _cachedHitTestPaint.Dispose();

            base.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
