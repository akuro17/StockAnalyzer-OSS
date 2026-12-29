using System;
using SkiaSharp;
using StockAnalyzer.Avalonia.Views.Chart;

namespace StockAnalyzer.Avalonia.Drawing.Renderers;

/// <summary>
/// The paints and paths one projection-drawing renderer reuses between frames instead of creating them in <c>Render()</c>
/// (SA_RENDERING_PERFORMANCE: no <c>new SKPaint</c> / <c>new SKPath</c> inside <c>Render()</c>). A renderer keeps one instance
/// per thread in a <c>[ThreadStatic]</c> field, so every drawing object of that type shares it without owning native handles
/// (the pattern of <c>SelectionHandleRenderer</c>). Each field has one role; the renderer sets the properties that differ per
/// call (color, stroke width) right before it draws with it, and calls <c>Reset()</c> on a path before building it.
/// </summary>
internal sealed class ProjectionRenderScratch : IDisposable
{
    private static readonly SKPathEffect BoundaryDashEffect = Dash(ChartTheme.ProjectionBandBoundaryDashLength);
    private static readonly SKPathEffect HighlightBorderDashEffect = Dash(ChartTheme.ProjectionMatchBorderDashLength);

    private readonly SKPathEffect _pathDashEffect;
    private bool _disposed;

    /// <summary>Fills (range background, confidence band); color set per use.</summary>
    public SKPaint FillPaint { get; } = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };

    /// <summary>Vertical range lines; color and stroke width set per use.</summary>
    public SKPaint RangeLinePaint { get; } = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = false };

    /// <summary>Dashed confidence-band boundary; color and stroke width set per use.</summary>
    public SKPaint BoundaryPaint { get; }

    /// <summary>Dashed projected path; color and stroke width set per use.</summary>
    public SKPaint PathPaint { get; }

    /// <summary>Matched-pattern highlight fill; its color is set per use.</summary>
    public SKPaint HighlightFillPaint { get; } = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false };

    /// <summary>Dashed matched-pattern highlight border; color and stroke width set per use.</summary>
    public SKPaint HighlightBorderPaint { get; }

    public SKPath BandPath { get; } = new SKPath();
    public SKPath UpperPath { get; } = new SKPath();
    public SKPath LowerPath { get; } = new SKPath();
    public SKPath ProjectedPath { get; } = new SKPath();

    /// <param name="projectedPathDashLength">Dash length (= gap) of the projected path, in pixels.</param>
    public ProjectionRenderScratch(float projectedPathDashLength)
    {
        _pathDashEffect = Dash(projectedPathDashLength);
        BoundaryPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            PathEffect = BoundaryDashEffect
        };
        PathPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            PathEffect = _pathDashEffect
        };
        HighlightBorderPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            PathEffect = HighlightBorderDashEffect
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        FillPaint.Dispose();
        RangeLinePaint.Dispose();
        BoundaryPaint.Dispose();
        PathPaint.Dispose();
        HighlightFillPaint.Dispose();
        HighlightBorderPaint.Dispose();
        _pathDashEffect.Dispose();
        BandPath.Dispose();
        UpperPath.Dispose();
        LowerPath.Dispose();
        ProjectedPath.Dispose();
    }

    private static SKPathEffect Dash(float length) => SKPathEffect.CreateDash(new[] { length, length }, 0f);
}

/// <summary>
/// Scratch for the renderers migrated by T08. Only an outer production compositor frame on
/// its exact lease canvas is allowed to borrow the per-renderer, per-thread cache. All
/// reentrant and offscreen draws own a private scratch for the duration of their call.
/// </summary>
internal sealed class ScopedRenderScratch : IDisposable
{
    internal enum PaintRole { Fill, Stroke, Dash, Accent, Text, Count }
    internal enum PathRole { Band, Upper, Lower, Projected, Count }

    // Dash lengths are the existing source lengths. One owner holds one effect per length.
    private const int MinDashLength = 2;
    private const int MaxDashLength = 5;

    [ThreadStatic] private static SKCanvas? t_frameCanvas;
    [ThreadStatic] private static int t_frameDepth;
    [ThreadStatic] private static int t_drawDepth;
    [ThreadStatic] private static long t_paintCreations, t_pathCreations, t_dashCreations;
    [ThreadStatic] private static long t_cachedLeases, t_privateLeases, t_privateReturns;

    private readonly SKPaint?[] _paints = new SKPaint?[(int)PaintRole.Count];
    private readonly SKPath?[] _paths = new SKPath?[(int)PathRole.Count];
    private readonly SKPathEffect?[] _effects = new SKPathEffect?[MaxDashLength - MinDashLength + 1];
    private SKFont? _font;
    private bool _disposed;

    internal readonly record struct Counts(long Paint, long Path, long Dash, long Cached, long Private, long Returned);
    internal static Counts ResourceCounts => new(t_paintCreations, t_pathCreations, t_dashCreations, t_cachedLeases, t_privateLeases, t_privateReturns);
    internal static int FrameDepth => t_frameDepth;
    internal static int DrawDepth => t_drawDepth;
    internal static bool HasFrameCanvas => t_frameCanvas != null;

    internal static FrameScope EnterFrame(SKCanvas canvas)
    {
        if (t_frameDepth++ == 0) t_frameCanvas = canvas;
        return new FrameScope();
    }

    internal readonly struct FrameScope : IDisposable
    {
        public void Dispose()
        {
            if (--t_frameDepth == 0) t_frameCanvas = null;
        }
    }

    internal static Lease Rent(SKCanvas canvas, ref ScopedRenderScratch? cache)
    {
        bool reusable = t_frameDepth == 1 && t_drawDepth == 0 && ReferenceEquals(t_frameCanvas, canvas);
        // Do not increment depth until construction has succeeded.
        var scratch = reusable ? cache ??= new ScopedRenderScratch() : new ScopedRenderScratch();
        t_drawDepth++;
        if (reusable) t_cachedLeases++;
        else t_privateLeases++;
        return new Lease(scratch, !reusable);
    }

    internal readonly struct Lease(ScopedRenderScratch scratch, bool isPrivate) : IDisposable
    {
        internal ScopedRenderScratch Value => scratch;

        public void Dispose()
        {
            try
            {
                if (isPrivate)
                {
                    scratch.Dispose();
                    t_privateReturns++;
                }
                else scratch.DetachEffects();
            }
            finally
            {
                t_drawDepth--;
            }
        }
    }

    internal SKPaint Paint(PaintRole role)
    {
        int index = (int)role;
        var paint = _paints[index];
        if (paint == null)
        {
            paint = _paints[index] = new SKPaint();
            t_paintCreations++;
        }
        else paint.Reset();
        return paint;
    }

    internal SKPath Path(PathRole role)
    {
        int index = (int)role;
        var path = _paths[index];
        if (path == null)
        {
            path = _paths[index] = new SKPath();
            t_pathCreations++;
        }
        else path.Reset();
        return path;
    }

    internal SKPathEffect Dash(float length)
    {
        int index = checked((int)length) - MinDashLength;
        if (length != index + MinDashLength || (uint)index >= (uint)_effects.Length)
            throw new ArgumentOutOfRangeException(nameof(length));

        var effect = _effects[index];
        if (effect == null)
        {
            effect = _effects[index] = SKPathEffect.CreateDash(new[] { length, length }, 0f);
            t_dashCreations++;
        }
        return effect;
    }

    internal SKFont Font => _font ??= new SKFont();

    private void DetachEffects()
    {
        foreach (var paint in _paints)
            if (paint != null) paint.PathEffect = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        DetachEffects();
        DisposeResources();
        GC.SuppressFinalize(this);
    }

    private void DisposeResources()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var paint in _paints) paint?.Dispose();
        foreach (var path in _paths) path?.Dispose();
        foreach (var effect in _effects) effect?.Dispose();
        _font?.Dispose();
    }

    // A cached owner is rooted only by a thread-static field. Every borrow already detached
    // its effects. On collection, release the wrappers without calling a paint property
    // setter (the wrappers themselves may have been finalized first).
    ~ScopedRenderScratch() => DisposeResources();
}
