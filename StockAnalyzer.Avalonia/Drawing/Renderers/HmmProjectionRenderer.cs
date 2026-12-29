using System;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;

namespace StockAnalyzer.Avalonia.Drawing.Renderers;

public class HmmProjectionRenderer
{
    [ThreadStatic] private static ScopedRenderScratch? t_scratch;

    public void Render(SKCanvas canvas, IChartObject obj, ICoordinateTransform transform, bool isSelected)
    {
        if (obj is not HmmProjectionObject hmmObj || hmmObj.Points.Count < 2) return;

        using var scratchLease = ScopedRenderScratch.Rent(canvas, ref t_scratch);
        var scratch = scratchLease.Value;

        var p1 = transform.ChartToScreen(hmmObj.Points[0]);
        var p2 = transform.ChartToScreen(hmmObj.Points[1]);

        var clip = canvas.LocalClipBounds;
        float x1 = (float)p1.X;
        float x2 = (float)p2.X;
        float left = Math.Min(x1, x2);
        float right = Math.Max(x1, x2);

        var activeColor = hmmObj.SkiaColor;

        // 1. Draw Selection Range Background Band
        var bandRect = new SKRect(left, clip.Top, right, clip.Bottom);
        {
            var bgPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Fill);
            bgPaint.Color = hmmObj.SkiaFillColor.WithAlpha((byte)(255 * hmmObj.FillOpacity / 100.0));
            bgPaint.Style = SKPaintStyle.Fill;
            bgPaint.IsAntialias = true;
            canvas.DrawRect(bandRect, bgPaint);
        }

        // 2. Draw Vertical Lines at Start (x1) and End (x2)
        {
            var linePaint = scratch.Paint(ScopedRenderScratch.PaintRole.Stroke);
            linePaint.Color = isSelected ? activeColor : activeColor.WithAlpha(180);
            linePaint.Style = SKPaintStyle.Stroke;
            linePaint.StrokeWidth = isSelected ? (float)hmmObj.Thickness + 1 : (float)hmmObj.Thickness;
            linePaint.IsAntialias = false;
            canvas.DrawLine(x1, clip.Top, x1, clip.Bottom, linePaint);
            canvas.DrawLine(x2, clip.Top, x2, clip.Bottom, linePaint);
        }

        // 3. Draw Handles on the vertical lines if selected
        if (isSelected)
        {
            float midY = clip.MidY;
            SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x1, midY), hmmObj.AnchorPointIndex == 0 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
            SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x2, midY), hmmObj.AnchorPointIndex == 1 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
        }

        // 4. Draw Confidence Band (if enabled)
        if (hmmObj.ShowConfidenceBand &&
            hmmObj.UpperBandPath != null && hmmObj.UpperBandPath.Count > 1 &&
            hmmObj.LowerBandPath != null && hmmObj.LowerBandPath.Count > 1)
        {
            // Filled fan area
            var bandPath = scratch.Path(ScopedRenderScratch.PathRole.Band);
            var firstUpper = hmmObj.UpperBandPath[0];
            var startScreen = transform.ChartToScreen(new ChartPoint(new DateTime((long)firstUpper.X), (decimal)firstUpper.Y));
            bandPath.MoveTo((float)startScreen.X, (float)startScreen.Y);

            for (int i = 1; i < hmmObj.UpperBandPath.Count; i++)
            {
                var pt = hmmObj.UpperBandPath[i];
                var sPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)pt.X), (decimal)pt.Y));
                bandPath.LineTo((float)sPt.X, (float)sPt.Y);
            }

            for (int i = hmmObj.LowerBandPath.Count - 1; i >= 0; i--)
            {
                var pt = hmmObj.LowerBandPath[i];
                var sPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)pt.X), (decimal)pt.Y));
                bandPath.LineTo((float)sPt.X, (float)sPt.Y);
            }
            bandPath.Close();

            {
                var bandFillPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Fill);
                bandFillPaint.Color = hmmObj.SkiaFillColor.WithAlpha((byte)(255 * hmmObj.FillOpacity / 100.0));
                bandFillPaint.Style = SKPaintStyle.Fill;
                bandFillPaint.IsAntialias = true;
                canvas.DrawPath(bandPath, bandFillPaint);
            }

            // Upper & Lower boundary dashed lines
            var boundaryPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Dash);
            boundaryPaint.Color = activeColor.WithAlpha(160);
            boundaryPaint.Style = SKPaintStyle.Stroke;
            boundaryPaint.StrokeWidth = (float)Math.Max(1.0, hmmObj.Thickness * 0.75);
            boundaryPaint.IsAntialias = true;
            boundaryPaint.PathEffect = scratch.Dash(3f);

            var upperPath = scratch.Path(ScopedRenderScratch.PathRole.Upper);
            upperPath.MoveTo((float)startScreen.X, (float)startScreen.Y);
            for (int i = 1; i < hmmObj.UpperBandPath.Count; i++)
            {
                var pt = hmmObj.UpperBandPath[i];
                var sPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)pt.X), (decimal)pt.Y));
                upperPath.LineTo((float)sPt.X, (float)sPt.Y);
            }
            canvas.DrawPath(upperPath, boundaryPaint);

            var firstLower = hmmObj.LowerBandPath[0];
            var lowerStartScreen = transform.ChartToScreen(new ChartPoint(new DateTime((long)firstLower.X), (decimal)firstLower.Y));
            var lowerPath = scratch.Path(ScopedRenderScratch.PathRole.Lower);
            lowerPath.MoveTo((float)lowerStartScreen.X, (float)lowerStartScreen.Y);
            for (int i = 1; i < hmmObj.LowerBandPath.Count; i++)
            {
                var pt = hmmObj.LowerBandPath[i];
                var sPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)pt.X), (decimal)pt.Y));
                lowerPath.LineTo((float)sPt.X, (float)sPt.Y);
            }
            canvas.DrawPath(lowerPath, boundaryPaint);
        }

        // 5. Draw Projected Path
        if (hmmObj.ProjectedPath != null && hmmObj.ProjectedPath.Count > 1)
        {
            var pathPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Accent);
            pathPaint.Color = hmmObj.SkiaColor;
            pathPaint.Style = SKPaintStyle.Stroke;
            pathPaint.StrokeWidth = isSelected ? (float)hmmObj.Thickness + 1.5f : (float)hmmObj.Thickness + 0.5f;
            pathPaint.IsAntialias = true;
            pathPaint.PathEffect = scratch.Dash(5f);

            var path = scratch.Path(ScopedRenderScratch.PathRole.Projected);
            var firstVal = hmmObj.ProjectedPath[0];
            var startScreen = transform.ChartToScreen(new ChartPoint(new DateTime((long)firstVal.X), (decimal)firstVal.Y));
            path.MoveTo((float)startScreen.X, (float)startScreen.Y);

            for (int i = 1; i < hmmObj.ProjectedPath.Count; i++)
            {
                var val = hmmObj.ProjectedPath[i];
                var screenPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)val.X), (decimal)val.Y));
                path.LineTo((float)screenPt.X, (float)screenPt.Y);
            }

            canvas.DrawPath(path, pathPaint);
        }
    }
}
