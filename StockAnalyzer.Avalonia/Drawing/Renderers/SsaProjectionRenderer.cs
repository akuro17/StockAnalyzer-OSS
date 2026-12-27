using System;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing.Objects;

namespace StockAnalyzer.Avalonia.Drawing.Renderers;

public class SsaProjectionRenderer : IDisposable
{
    private static readonly SKPathEffect BoundaryDashEffect = SKPathEffect.CreateDash([3f, 3f], 0);
    private static readonly SKPathEffect ProjectedPathDashEffect = SKPathEffect.CreateDash([5f, 5f], 0);
    private readonly NativeResourceGate _gate = new();
    private readonly SKPaint _background = new() { IsAntialias = true };
    private readonly SKPaint _bounds = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
    private readonly SKPaint _reconstructed = new() { Style = SKPaintStyle.Stroke, IsAntialias = true };
    private readonly SKPaint _bandFill = new() { IsAntialias = true };
    private readonly SKPaint _bandEdge = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, PathEffect = BoundaryDashEffect };
    private readonly SKPaint _forecast = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, PathEffect = ProjectedPathDashEffect };
    private readonly SKPath _reconPath = new(), _fillPath = new(), _upperPath = new(), _lowerPath = new(), _forecastPath = new();
    private float[] _lowerX = [], _lowerY = [];

    private void RewindPaths()
    {
        _reconPath.Rewind(); _fillPath.Rewind(); _upperPath.Rewind(); _lowerPath.Rewind(); _forecastPath.Rewind();
    }

    public void InvalidateCache()
    {
        lock (_gate.SyncRoot)
        {
            if (!_gate.IsDisposed) RewindPaths();
        }
    }

    public void Dispose()
    {
        lock (_gate.SyncRoot)
        {
            if (!_gate.TryMarkDisposed()) return;
            _background.Dispose(); _bounds.Dispose(); _reconstructed.Dispose(); _bandFill.Dispose(); _bandEdge.Dispose(); _forecast.Dispose();
            _reconPath.Dispose(); _fillPath.Dispose(); _upperPath.Dispose(); _lowerPath.Dispose(); _forecastPath.Dispose();
            _lowerX = []; _lowerY = [];
        }
    }

    public void Render(SKCanvas canvas, IChartObject obj, ICoordinateTransform transform, bool isSelected)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || obj is not SsaProjectionObject s || s.Points.Count < 2) return;
            RewindPaths();
            float x1 = (float)transform.ChartToScreen(s.Points[0]).X;
            float x2 = (float)transform.ChartToScreen(s.Points[1]).X;
            var clip = canvas.LocalClipBounds;
            var active = s.SkiaColor;
            _background.Color = s.SkiaFillColor.WithAlpha((byte)(255 * s.FillOpacity / 100.0));
            canvas.DrawRect(new SKRect(Math.Min(x1, x2), clip.Top, Math.Max(x1, x2), clip.Bottom), _background);
            _bounds.Color = isSelected ? active : active.WithAlpha(180);
            _bounds.StrokeWidth = isSelected ? (float)s.Thickness + 1 : (float)s.Thickness;
            canvas.DrawLine(x1, clip.Top, x1, clip.Bottom, _bounds);
            canvas.DrawLine(x2, clip.Top, x2, clip.Bottom, _bounds);
            if (isSelected)
            {
                SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x1, clip.MidY), s.AnchorPointIndex == 0 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
                SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x2, clip.MidY), s.AnchorPointIndex == 1 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
            }

            if (s.ShowReconstructedPath && s.ReconstructedPath is { Count: > 1 } recon)
            {
                _reconstructed.Color = active.WithAlpha(210);
                _reconstructed.StrokeWidth = (float)Math.Max(1.0, s.Thickness);
                SsaRenderPath.AppendLine(_reconPath, recon, transform);
                canvas.DrawPath(_reconPath, _reconstructed);
            }
            if (s.ShowConfidenceBand && s.UpperBandPath is { Count: > 1 } upper && s.LowerBandPath is { Count: > 1 } lower)
            {
                int n = lower.Count;
                if (n > _lowerX.Length)
                {
                    int capacity = checked((int)Math.Max(n, 2L * _lowerX.Length));
                    var xs = new float[capacity];
                    var ys = new float[capacity];
                    _lowerX = xs; _lowerY = ys;
                }

                var p = SsaRenderPath.Screen(upper[0], transform);
                _upperPath.MoveTo(p); _fillPath.MoveTo(p);
                for (int i = 1; i < upper.Count; i++)
                {
                    p = SsaRenderPath.Screen(upper[i], transform);
                    _upperPath.LineTo(p); _fillPath.LineTo(p);
                }
                for (int i = 0; i < n; i++)
                {
                    p = SsaRenderPath.Screen(lower[i], transform);
                    if (i == 0) _lowerPath.MoveTo(p); else _lowerPath.LineTo(p);
                    _lowerX[i] = p.X; _lowerY[i] = p.Y;
                }
                for (int i = n - 1; i >= 0; i--)
                    _fillPath.LineTo(_lowerX[i], _lowerY[i]);
                _fillPath.Close();
                _bandFill.Color = _background.Color;
                canvas.DrawPath(_fillPath, _bandFill);
                _bandEdge.Color = active.WithAlpha(160);
                _bandEdge.StrokeWidth = (float)Math.Max(1.0, s.Thickness * 0.75);
                canvas.DrawPath(_upperPath, _bandEdge);
                canvas.DrawPath(_lowerPath, _bandEdge);
            }
            if (s.ProjectedPath is { Count: > 1 } forecast)
            {
                _forecast.Color = active;
                _forecast.StrokeWidth = isSelected ? (float)s.Thickness + 1.5f : (float)s.Thickness + 0.5f;
                SsaRenderPath.AppendLine(_forecastPath, forecast, transform);
                canvas.DrawPath(_forecastPath, _forecast);
            }
        }
    }
}
