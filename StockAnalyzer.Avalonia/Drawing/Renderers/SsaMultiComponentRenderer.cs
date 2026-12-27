using System;
using System.Collections.Generic;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing.Objects;
using Sample = StockAnalyzer.Core.Models.Point;

namespace StockAnalyzer.Avalonia.Drawing.Renderers;

public class SsaMultiComponentRenderer : IDisposable
{
    private static readonly SKPathEffect CompositeDash = SKPathEffect.CreateDash([4f, 4f], 0);
    private readonly NativeResourceGate _gate = new();
    private readonly SKPaint _background = new() { IsAntialias = true };
    private readonly SKPaint _noise = new() { IsAntialias = true };
    private readonly SKPaint _composite = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 1.2f, PathEffect = CompositeDash };
    private readonly SKPaint _cycle = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 1.8f };
    private readonly SKPaint _trend = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 2.5f };
    private readonly SKPaint _bounds = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
    private readonly SKPath _bandPath = new(), _compositePath = new(), _cyclePath = new(), _trendPath = new();

    private void RewindPaths()
    {
        _bandPath.Rewind(); _compositePath.Rewind(); _cyclePath.Rewind(); _trendPath.Rewind();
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
            _background.Dispose(); _noise.Dispose(); _composite.Dispose(); _cycle.Dispose(); _trend.Dispose(); _bounds.Dispose();
            _bandPath.Dispose(); _compositePath.Dispose(); _cyclePath.Dispose(); _trendPath.Dispose();
        }
    }

    public void Render(SKCanvas canvas, IChartObject obj, ICoordinateTransform transform, bool isSelected)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || obj is not SsaMultiComponentObject s || s.Points.Count < 2) return;
            RewindPaths();
            float x1 = (float)transform.ChartToScreen(s.Points[0]).X;
            float x2 = (float)transform.ChartToScreen(s.Points[1]).X;
            var clip = canvas.LocalClipBounds;
            _background.Color = s.SkiaFillColor.WithAlpha((byte)(255 * s.FillOpacity / 100.0));
            canvas.DrawRect(new SKRect(Math.Min(x1, x2), clip.Top, Math.Max(x1, x2), clip.Bottom), _background);

            if (s.ShowNoiseBand && s.UpperNoiseBandPath is { Count: > 1 } upper && s.LowerNoiseBandPath is { Count: > 1 } lower)
            {
                SsaRenderPath.AppendLine(_bandPath, upper, transform);
                for (int i = lower.Count - 1; i >= 0; i--)
                    _bandPath.LineTo(SsaRenderPath.Screen(lower[i], transform));
                _bandPath.Close();
                var c = s.NoiseBandColor;
                _noise.Color = new SKColor(c.R, c.G, c.B, 63);
                canvas.DrawPath(_bandPath, _noise);
            }
            if (s.ShowCompositeLayer && s.CompositePath is { Count: > 1 } composite)
            {
                var c = s.CompositeColor;
                _composite.Color = new SKColor(c.R, c.G, c.B, 220);
                SsaRenderPath.AppendLine(_compositePath, composite, transform);
                canvas.DrawPath(_compositePath, _composite);
            }
            if (s.ShowPrimaryCycleLayer && s.PrimaryCyclePath is { Count: > 1 } cycle)
            {
                var c = s.PrimaryCycleColor;
                _cycle.Color = new SKColor(c.R, c.G, c.B, 230);
                SsaRenderPath.AppendLine(_cyclePath, cycle, transform);
                canvas.DrawPath(_cyclePath, _cycle);
            }
            if (s.ShowTrendLayer && s.TrendPath is { Count: > 1 } trend)
            {
                var c = s.TrendColor;
                _trend.Color = new SKColor(c.R, c.G, c.B);
                SsaRenderPath.AppendLine(_trendPath, trend, transform);
                canvas.DrawPath(_trendPath, _trend);
            }

            _bounds.Color = isSelected ? s.SkiaColor : s.SkiaColor.WithAlpha(180);
            _bounds.StrokeWidth = isSelected ? (float)s.Thickness + 1 : (float)s.Thickness;
            canvas.DrawLine(x1, clip.Top, x1, clip.Bottom, _bounds);
            canvas.DrawLine(x2, clip.Top, x2, clip.Bottom, _bounds);
            if (isSelected)
            {
                SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x1, clip.MidY), s.AnchorPointIndex == 0 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
                SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x2, clip.MidY), s.AnchorPointIndex == 1 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
            }
        }
    }
}

// Both SSA drawings store samples as ticks/price. All paths use the same chart transform and float narrowing.
internal static class SsaRenderPath
{
    internal static SKPoint Screen(Sample sample, ICoordinateTransform transform)
    {
        var p = transform.ChartToScreen(new ChartPoint(new DateTime((long)sample.X), (decimal)sample.Y));
        return new SKPoint((float)p.X, (float)p.Y);
    }

    internal static void AppendLine(SKPath path, List<Sample> samples, ICoordinateTransform transform)
    {
        path.MoveTo(Screen(samples[0], transform));
        for (int i = 1; i < samples.Count; i++)
            path.LineTo(Screen(samples[i], transform));
    }
}
