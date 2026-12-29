using System;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;

namespace StockAnalyzer.Avalonia.Drawing.Renderers;

public sealed class ClothoidCurveProjectionRenderer
{
    [ThreadStatic] private static ScopedRenderScratch? t_scratch;

    public void Render(SKCanvas canvas, IChartObject obj, ICoordinateTransform transform, bool isSelected)
    {
        if (obj is not ClothoidCurveProjectionObject clothoidObj || clothoidObj.Points.Count < 2) return;

        using var scratchLease = ScopedRenderScratch.Rent(canvas, ref t_scratch);
        var scratch = scratchLease.Value;

        var p1 = transform.ChartToScreen(clothoidObj.Points[0]);
        var p2 = transform.ChartToScreen(clothoidObj.Points[1]);

        var clip = canvas.LocalClipBounds;
        float x1 = (float)p1.X;
        float x2 = (float)p2.X;
        float left = Math.Min(x1, x2);
        float right = Math.Max(x1, x2);

        var activeColor = clothoidObj.SkiaColor;

        // 1. Draw Selection Range Background Band
        var bandRect = new SKRect(left, clip.Top, right, clip.Bottom);
        var bgPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Fill);
        bgPaint.Style = SKPaintStyle.Fill;
        bgPaint.IsAntialias = true;
        bgPaint.Color = clothoidObj.SkiaFillColor.WithAlpha((byte)(255 * clothoidObj.FillOpacity / 100.0));
        canvas.DrawRect(bandRect, bgPaint);

        // 2. Draw Vertical Lines at Start (x1) and End (x2)
        var linePaint = scratch.Paint(ScopedRenderScratch.PaintRole.Stroke);
        linePaint.Style = SKPaintStyle.Stroke;
        linePaint.IsAntialias = false;
        linePaint.Color = isSelected ? activeColor : activeColor.WithAlpha(180);
        linePaint.StrokeWidth = isSelected ? (float)clothoidObj.Thickness + 1 : (float)clothoidObj.Thickness;
        canvas.DrawLine(x1, clip.Top, x1, clip.Bottom, linePaint);
        canvas.DrawLine(x2, clip.Top, x2, clip.Bottom, linePaint);

        // 3. Draw Handles on the vertical lines if selected
        if (isSelected)
        {
            float midY = clip.MidY;
            SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x1, midY), clothoidObj.AnchorPointIndex == 0 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
            SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x2, midY), clothoidObj.AnchorPointIndex == 1 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
        }

        // 4. Draw Confidence Band (if enabled)
        if (clothoidObj.ShowConfidenceBand &&
            clothoidObj.UpperBandPath != null && clothoidObj.UpperBandPath.Count > 1 &&
            clothoidObj.LowerBandPath != null && clothoidObj.LowerBandPath.Count > 1)
        {
            var bandPath = scratch.Path(ScopedRenderScratch.PathRole.Band);
            var firstUpper = clothoidObj.UpperBandPath[0];
            var startScreen = transform.ChartToScreen(new ChartPoint(new DateTime((long)firstUpper.X), (decimal)firstUpper.Y));
            bandPath.MoveTo((float)startScreen.X, (float)startScreen.Y);

            for (int i = 1; i < clothoidObj.UpperBandPath.Count; i++)
            {
                var pt = clothoidObj.UpperBandPath[i];
                var sPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)pt.X), (decimal)pt.Y));
                bandPath.LineTo((float)sPt.X, (float)sPt.Y);
            }

            for (int i = clothoidObj.LowerBandPath.Count - 1; i >= 0; i--)
            {
                var pt = clothoidObj.LowerBandPath[i];
                var sPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)pt.X), (decimal)pt.Y));
                bandPath.LineTo((float)sPt.X, (float)sPt.Y);
            }
            bandPath.Close();

            var bandFillPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Fill);
            bandFillPaint.Style = SKPaintStyle.Fill;
            bandFillPaint.IsAntialias = true;
            bandFillPaint.Color = clothoidObj.SkiaFillColor.WithAlpha((byte)(255 * clothoidObj.FillOpacity / 100.0));
            canvas.DrawPath(bandPath, bandFillPaint);

            // Upper & Lower boundary dashed lines
            var boundaryPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Dash);
            boundaryPaint.Style = SKPaintStyle.Stroke;
            boundaryPaint.IsAntialias = true;
            boundaryPaint.PathEffect = scratch.Dash(3f);
            boundaryPaint.Color = activeColor.WithAlpha(160);
            boundaryPaint.StrokeWidth = (float)Math.Max(1.0, clothoidObj.Thickness * 0.75);

            var upperPath = scratch.Path(ScopedRenderScratch.PathRole.Upper);
            upperPath.MoveTo((float)startScreen.X, (float)startScreen.Y);
            for (int i = 1; i < clothoidObj.UpperBandPath.Count; i++)
            {
                var pt = clothoidObj.UpperBandPath[i];
                var sPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)pt.X), (decimal)pt.Y));
                upperPath.LineTo((float)sPt.X, (float)sPt.Y);
            }
            canvas.DrawPath(upperPath, boundaryPaint);

            var firstLower = clothoidObj.LowerBandPath[0];
            var lowerStartScreen = transform.ChartToScreen(new ChartPoint(new DateTime((long)firstLower.X), (decimal)firstLower.Y));
            var lowerPath = scratch.Path(ScopedRenderScratch.PathRole.Lower);
            lowerPath.MoveTo((float)lowerStartScreen.X, (float)lowerStartScreen.Y);
            for (int i = 1; i < clothoidObj.LowerBandPath.Count; i++)
            {
                var pt = clothoidObj.LowerBandPath[i];
                var sPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)pt.X), (decimal)pt.Y));
                lowerPath.LineTo((float)sPt.X, (float)sPt.Y);
            }
            canvas.DrawPath(lowerPath, boundaryPaint);
        }

        // 5. Draw Projected Path
        if (clothoidObj.ProjectedPath != null && clothoidObj.ProjectedPath.Count > 1)
        {
            var pathPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Accent);
            pathPaint.Style = SKPaintStyle.Stroke;
            pathPaint.IsAntialias = true;
            pathPaint.PathEffect = scratch.Dash(5f);
            pathPaint.Color = clothoidObj.SkiaColor;
            pathPaint.StrokeWidth = isSelected ? (float)clothoidObj.Thickness + 1.5f : (float)clothoidObj.Thickness + 0.5f;

            var projectedPath = scratch.Path(ScopedRenderScratch.PathRole.Projected);
            var firstVal = clothoidObj.ProjectedPath[0];
            var startScreen = transform.ChartToScreen(new ChartPoint(new DateTime((long)firstVal.X), (decimal)firstVal.Y));
            projectedPath.MoveTo((float)startScreen.X, (float)startScreen.Y);

            for (int i = 1; i < clothoidObj.ProjectedPath.Count; i++)
            {
                var val = clothoidObj.ProjectedPath[i];
                var screenPt = transform.ChartToScreen(new ChartPoint(new DateTime((long)val.X), (decimal)val.Y));
                projectedPath.LineTo((float)screenPt.X, (float)screenPt.Y);
            }

            canvas.DrawPath(projectedPath, pathPaint);
        }
    }
}
