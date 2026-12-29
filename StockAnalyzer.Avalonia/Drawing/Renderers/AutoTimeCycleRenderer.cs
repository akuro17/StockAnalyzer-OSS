using System;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;

namespace StockAnalyzer.Avalonia.Drawing.Renderers;

/// <summary>
/// Renderer for Auto Time Cycle Lines drawing tool.
/// Executes layered SkiaSharp rendering with quantitative parameters and early loop termination.
/// </summary>
public sealed class AutoTimeCycleRenderer
{
    [ThreadStatic] private static ScopedRenderScratch? t_scratch;

    public void Render(SKCanvas canvas, IChartObject obj, ICoordinateTransform transform, bool isSelected)
    {
        if (obj is not AutoTimeCycleObject cycleObj || cycleObj.Points.Count < 2) return;

        using var scratchLease = ScopedRenderScratch.Rent(canvas, ref t_scratch);
        var scratch = scratchLease.Value;

        var clip = canvas.LocalClipBounds;
        var p1 = transform.ChartToScreen(cycleObj.Points[0]);
        var p2 = transform.ChartToScreen(cycleObj.Points[1]);

        float x1 = (float)p1.X;
        float x2 = (float)p2.X;
        float left = Math.Min(x1, x2);
        float right = Math.Max(x1, x2);

        var baseColor = cycleObj.SkiaColor;
        var fillColor = cycleObj.SkiaFillColor;

        // Z0: In-sample selection range background band (Fill Band)
        byte alpha = (byte)Math.Clamp((int)Math.Round(cycleObj.FillOpacity * 2.55), 0, 255);
        {
            var bgPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Fill);
            bgPaint.Color = fillColor.WithAlpha(alpha);
            bgPaint.Style = SKPaintStyle.Fill;
            bgPaint.IsAntialias = true;
            canvas.DrawRect(new SKRect(left, clip.Top, right, clip.Bottom), bgPaint);
        }

        // Z1: Future cycle projection vertical lines (Dashed lines)
        if (cycleObj.IsCalculated)
        {
            var cyclePaint = scratch.Paint(ScopedRenderScratch.PaintRole.Dash);
            cyclePaint.Color = baseColor;
            cyclePaint.Style = SKPaintStyle.Stroke;
            cyclePaint.StrokeWidth = (float)cycleObj.Thickness;
            cyclePaint.PathEffect = scratch.Dash(4f);
            cyclePaint.IsAntialias = false;

            for (int i = 0; i < cycleObj.ProjectedBarIndices.Count; i++)
            {
                float projX = (float)transform.GetXFromIndex(cycleObj.ProjectedBarIndices[i]);

                // Loop early termination when exceeding viewport right boundary
                if (projX > clip.Right) break;

                if (projX >= clip.Left)
                {
                    canvas.DrawLine(projX, clip.Top, projX, clip.Bottom, cyclePaint);
                }
            }
        }

        // Z2: Selection boundary vertical lines at start (x1) and end (x2)
        {
            var borderPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Stroke);
            borderPaint.Color = isSelected ? baseColor : baseColor.WithAlpha(180);
            borderPaint.Style = SKPaintStyle.Stroke;
            borderPaint.StrokeWidth = isSelected ? (float)cycleObj.Thickness + 1.0f : (float)cycleObj.Thickness;
            borderPaint.IsAntialias = false;
            canvas.DrawLine(x1, clip.Top, x1, clip.Bottom, borderPaint);
            canvas.DrawLine(x2, clip.Top, x2, clip.Bottom, borderPaint);
        }

        // Z3: Selection handles on the vertical boundary lines if selected
        if (isSelected)
        {
            float midY = clip.MidY;
            SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x1, midY), cycleObj.AnchorPointIndex == 0 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
            SelectionHandleRenderer.Draw(canvas, new global::Avalonia.Point(x2, midY), cycleObj.AnchorPointIndex == 1 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null);
        }

        // Z4: Dominant cycle information badge
        if (cycleObj.ShowPeriodLabel && cycleObj.IsCalculated)
        {
            DrawPeriodBadge(canvas, clip, right, cycleObj.DominantPeriod, cycleObj.PowerShare, scratch);
        }
    }

    private static void DrawPeriodBadge(SKCanvas canvas, SKRect clip, float anchorX, double period, double powerShare, ScopedRenderScratch scratch)
    {
        string text = $"FFT Cycle: {period:F1}b ({powerShare:F0}%)";
        float fontSize = DrawingThemeContext.DetailFontSize > 0 ? DrawingThemeContext.DetailFontSize : 11.0f;
        var textPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Text);
        textPaint.Color = DrawingThemeContext.MainTextSkColor;
        textPaint.TextSize = fontSize;
        textPaint.IsAntialias = true;
        textPaint.Typeface = SKTypeface.Default;

        float textWidth = textPaint.MeasureText(text);
        float padX = 6.0f;
        float padY = 3.0f;
        float totalBadgeWidth = textWidth + padX * 2.0f;
        float badgeHeight = fontSize + padY * 2.0f + 2.0f;
        float badgeY = clip.Top + 8.0f;

        // Default anchor: right side of the selection boundary line (+6px)
        float badgeX = anchorX + 6.0f;

        // If badge extends beyond right viewport boundary, flip to inside (left of anchor line)
        if (badgeX + totalBadgeWidth > clip.Right)
        {
            badgeX = anchorX - totalBadgeWidth - 6.0f;
        }

        // Clamp to left viewport boundary to prevent left-side clipping
        if (badgeX < clip.Left)
        {
            badgeX = clip.Left + 6.0f;
        }

        var badgeRect = new SKRect(badgeX, badgeY, badgeX + totalBadgeWidth, badgeY + badgeHeight);

        if (badgeRect.Right <= clip.Right && badgeRect.Left >= clip.Left)
        {
            var bgSkColor = new SKColor(
                DrawingThemeContext.AppBackgroundColor.R,
                DrawingThemeContext.AppBackgroundColor.G,
                DrawingThemeContext.AppBackgroundColor.B,
                210);

            var bgPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Fill);
            bgPaint.Color = bgSkColor;
            bgPaint.Style = SKPaintStyle.Fill;
            bgPaint.IsAntialias = true;
            var borderPaint = scratch.Paint(ScopedRenderScratch.PaintRole.Stroke);
            borderPaint.Color = DrawingThemeContext.MainTextSkColor.WithAlpha(60);
            borderPaint.Style = SKPaintStyle.Stroke;
            borderPaint.StrokeWidth = 1.0f;
            borderPaint.IsAntialias = true;

            canvas.DrawRoundRect(badgeRect, 3.0f, 3.0f, bgPaint);
            canvas.DrawRoundRect(badgeRect, 3.0f, 3.0f, borderPaint);
            canvas.DrawText(text, badgeX + padX, badgeY + padY + fontSize - 1.0f, textPaint);
        }
    }
}
