using System;
using System.Collections.Generic;
using SkiaSharp;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Rendering context passed to <see cref="IPrimarySeriesRenderer"/> implementations.
/// Confined to the internal Skia rendering layer so SkiaSharp types are never exposed publicly.
/// </summary>
internal readonly ref struct PrimarySeriesRenderContext
{
    public IReadOnlyList<CandleData> Candles { get; init; }
    public ReadOnlySpan<decimal> SeriesValues { get; init; }
    public IReadOnlyList<AiChartBarPosition> Bars { get; init; }
    public AiChartPanelRect Panel { get; init; }
    public AiChartPlotTransform Transform { get; init; }
    public ChartRenderPalette Palette { get; init; }
    public SKPaint FillPaint { get; init; }
    public int BodyWidthPx { get; init; }
    public AiChartPrimarySeriesType SeriesType { get; init; }
    public bool UseSubpixelX { get; init; }
    public bool ExplicitInvertedCandlestick { get; init; }
    public decimal? ResolvedBaseline { get; init; }
    public AiChartBaselineOptions? BaselineOptions { get; init; }
    public ChartTypeSeries? TypedSeries { get; init; }
    public CancellationToken CancellationToken { get; init; }
}

/// <summary>
/// Internal strategy for drawing the primary series on the price panel (zero SkiaSharp leakage in public API).
/// </summary>
internal interface IPrimarySeriesRenderer
{
    void Draw(SKCanvas canvas, PrimarySeriesRenderContext context);
}

/// <summary>Draws standard OHLC candlesticks with bit-exact whole-pixel geometry.</summary>
internal sealed class CandlestickSeriesRenderer : IPrimarySeriesRenderer
{
    public static readonly CandlestickSeriesRenderer Instance = new();

    private CandlestickSeriesRenderer()
    {
    }

    public void Draw(SKCanvas canvas, PrimarySeriesRenderContext context)
    {
        SKColor up = context.Palette.Up.ToSKColor();
        SKColor down = context.Palette.Down.ToSKColor();
        SKColor doji = context.Palette.Doji.ToSKColor();
        int bodyWidth = context.BodyWidthPx;
        int half = (bodyWidth - 1) / 2;
        IReadOnlyList<CandleData> candles = context.Candles;
        IReadOnlyList<AiChartBarPosition> bars = context.Bars;
        SKPaint fill = context.FillPaint;

        for (int i = 0; i < candles.Count; i++)
        {
            CandleData c = candles[i];
            AiChartBarPosition bar = bars[i];
            SKColor color = c.Close > c.Open ? up : c.Close < c.Open ? down : doji;
            int column = AiChartPlotTransform.PixelOf(bar.XPx);
            if (context.ExplicitInvertedCandlestick)
            {
                // Inversion flips screen Y, not the meaning of high/low or open/close.
                // Intersect with the existing plot before narrowing extreme off-panel Y to integer rows.
                DrawClippedSpan(canvas, fill, context.Panel, column, AiChartImageStyle.WickWidthPx, bar.HighYPx, bar.LowYPx, color);
                DrawClippedSpan(canvas, fill, context.Panel, column - half, bodyWidth, bar.OpenYPx, bar.CloseYPx, color);
                continue;
            }

            int highRow = AiChartPlotTransform.PixelOf(bar.HighYPx);
            int lowRow = AiChartPlotTransform.PixelOf(bar.LowYPx);
            int openRow = AiChartPlotTransform.PixelOf(bar.OpenYPx);
            int closeRow = AiChartPlotTransform.PixelOf(bar.CloseYPx);
            int bodyTop = Math.Min(openRow, closeRow);
            int bodyBottom = Math.Max(openRow, closeRow);

            FillRect(canvas, fill, column, highRow, AiChartImageStyle.WickWidthPx, lowRow - highRow + 1, color);
            FillRect(canvas, fill, column - half, bodyTop, bodyWidth, bodyBottom - bodyTop + 1, color);
        }
    }

    private static void DrawClippedSpan(SKCanvas canvas, SKPaint fill, AiChartPanelRect panel, int column,
        int width, double firstY, double lastY, SKColor color)
    {
        double top = Math.Min(firstY, lastY);
        double bottom = Math.Max(firstY, lastY);
        if (bottom < panel.TopPx || top >= panel.BottomPx)
            return;

        int row1 = AiChartPlotTransform.PixelOf(Math.Max(panel.TopPx, top));
        int row2 = Math.Min(panel.BottomPx - 1, AiChartPlotTransform.PixelOf(Math.Min(panel.BottomPx, bottom)));
        FillRect(canvas, fill, column, row1, width, row2 - row1 + 1, color);
    }

    private static void FillRect(SKCanvas canvas, SKPaint paint, int left, int top, int width, int height, SKColor color)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        paint.Color = color;
        canvas.DrawRect(left, top, width, height, paint);
    }
}

/// <summary>Draws a single-color close-price line series without baseline splitting.</summary>
internal sealed class CloseLineSeriesRenderer : IPrimarySeriesRenderer
{
    private const float PrimaryLineWidthPx = 1.5f;

    public static readonly CloseLineSeriesRenderer Instance = new();

    private CloseLineSeriesRenderer()
    {
    }

    public void Draw(SKCanvas canvas, PrimarySeriesRenderContext context)
    {
        ReadOnlySpan<decimal> values = context.SeriesValues;
        if (values.IsEmpty)
        {
            return;
        }

        SKColor lineColor = context.Palette.Signal.ToSKColor();
        if (values.Length == 1)
        {
            using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true, Color = lineColor };
            canvas.DrawCircle(
                PrimarySeriesCoordHelper.PointX(context, 0),
                PrimarySeriesCoordHelper.PointY(context, values[0]),
                PrimaryLineWidthPx / 2f,
                dotPaint);
            return;
        }

        using var path = new SKPath();
        path.Rewind();
        path.MoveTo(PrimarySeriesCoordHelper.PointX(context, 0), PrimarySeriesCoordHelper.PointY(context, values[0]));
        for (int i = 1; i < values.Length; i++)
        {
            path.LineTo(PrimarySeriesCoordHelper.PointX(context, i), PrimarySeriesCoordHelper.PointY(context, values[i]));
        }

        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeWidth = PrimaryLineWidthPx,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = lineColor,
        };
        canvas.DrawPath(path, strokePaint);
    }
}

/// <summary>Draws a single-color close-price area chart (fill to panel bottom + stroke) without baseline splitting.</summary>
internal sealed class CloseAreaSeriesRenderer : IPrimarySeriesRenderer
{
    private const float PrimaryLineWidthPx = 1.5f;

    public static readonly CloseAreaSeriesRenderer Instance = new();

    private CloseAreaSeriesRenderer()
    {
    }

    public void Draw(SKCanvas canvas, PrimarySeriesRenderContext context)
    {
        ReadOnlySpan<decimal> values = context.SeriesValues;
        if (values.IsEmpty)
        {
            return;
        }

        SKColor lineColor = context.Palette.Signal.ToSKColor();
        if (values.Length == 1)
        {
            using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true, Color = lineColor };
            canvas.DrawCircle(
                PrimarySeriesCoordHelper.PointX(context, 0),
                PrimarySeriesCoordHelper.PointY(context, values[0]),
                PrimaryLineWidthPx / 2f,
                dotPaint);
            return;
        }

        byte fillAlpha = context.BaselineOptions?.FillAlpha ?? AiChartBaselineOptions.DefaultFillAlpha;
        float bottomY = context.Panel.BottomPx;
        float firstX = PrimarySeriesCoordHelper.PointX(context, 0);
        float firstY = PrimarySeriesCoordHelper.PointY(context, values[0]);
        float lastX = firstX;

        using var linePath = new SKPath();
        linePath.Rewind();
        linePath.MoveTo(firstX, firstY);

        using SKPath? areaPath = fillAlpha > 0 ? new SKPath() : null;
        if (areaPath is not null)
        {
            areaPath.Rewind();
            areaPath.MoveTo(firstX, bottomY);
            areaPath.LineTo(firstX, firstY);
        }

        // Single pass computes each point coordinate once for both stroke and area fill.
        for (int i = 1; i < values.Length; i++)
        {
            float x = PrimarySeriesCoordHelper.PointX(context, i);
            float y = PrimarySeriesCoordHelper.PointY(context, values[i]);
            linePath.LineTo(x, y);
            areaPath?.LineTo(x, y);
            lastX = x;
        }

        if (areaPath is not null)
        {
            areaPath.LineTo(lastX, bottomY);
            areaPath.Close();

            using var areaPaint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                IsAntialias = true,
                Color = lineColor.WithAlpha(fillAlpha),
            };
            canvas.DrawPath(areaPath, areaPaint);
        }

        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeWidth = PrimaryLineWidthPx,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = lineColor,
        };
        canvas.DrawPath(linePath, strokePaint);
    }
}

/// <summary>
/// Draws a close-price line or area series split across a horizontal baseline using exact two-path crossing math
/// (<see cref="BaselineCrossingMath.TryComputeCrossingT"/>) without canvas clipping.
/// </summary>
internal sealed class BaselineSplitSeriesRenderer : IPrimarySeriesRenderer
{
    private const float PrimaryLineWidthPx = 1.5f;
    private const float BaselineLineWidthPx = 1.0f;

    private static readonly float[] DashIntervals = [6f, 3f];
    private static readonly float[] DotIntervals = [2f, 3f];

    public static readonly BaselineSplitSeriesRenderer Instance = new();

    private BaselineSplitSeriesRenderer()
    {
    }

    public void Draw(SKCanvas canvas, PrimarySeriesRenderContext context)
    {
        ReadOnlySpan<decimal> values = context.SeriesValues;
        if (values.IsEmpty || context.ResolvedBaseline is not { } baseline)
        {
            return;
        }

        AiChartBaselineOptions options = context.BaselineOptions ?? new AiChartBaselineOptions(Mode: AiChartBaselineMode.Auto);
        SKColor aboveColor = ResolveColor(options.AboveColorHex, AiChartBaselineOptions.DefaultAboveColorHex);
        SKColor belowColor = ResolveColor(options.BelowColorHex, AiChartBaselineOptions.DefaultBelowColorHex);
        SKColor lineColor = ResolveColor(options.LineColorHex, AiChartBaselineOptions.DefaultLineColorHex);
        float yB = context.Transform.SubpixelYPx(baseline);

        // 1. Horizontal baseline guide line (1.0f px, IsAntialias = false, exact subpixel yB).
        if (options.ShowLine)
        {
            DrawBaselineGuide(canvas, context.Transform, yB, lineColor, options.LineStyle);
        }

        // 2. Single-point fallback: DrawCircle only, skip area fill.
        if (values.Length == 1)
        {
            SKColor pointColor = values[0] >= baseline ? aboveColor : belowColor;
            using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true, Color = pointColor };
            canvas.DrawCircle(
                PrimarySeriesCoordHelper.PointX(context, 0),
                PrimarySeriesCoordHelper.PointY(context, values[0]),
                PrimaryLineWidthPx / 2f,
                dotPaint);
            return;
        }

        bool drawArea = context.SeriesType == AiChartPrimarySeriesType.CloseArea && options.FillAlpha > 0;

        using var aboveLinePath = new SKPath();
        using var belowLinePath = new SKPath();
        aboveLinePath.Rewind();
        belowLinePath.Rewind();

        bool aboveOpen = false;
        float aboveLastX = 0f;
        float aboveLastY = 0f;
        bool belowOpen = false;
        float belowLastX = 0f;
        float belowLastY = 0f;

        using SKPath? aboveAreaPath = drawArea ? new SKPath() : null;
        using SKPath? belowAreaPath = drawArea ? new SKPath() : null;
        aboveAreaPath?.Rewind();
        belowAreaPath?.Rewind();

        for (int i = 0; i + 1 < values.Length; i++)
        {
            decimal v0 = values[i];
            decimal v1 = values[i + 1];
            float x0 = PrimarySeriesCoordHelper.PointX(context, i);
            float y0 = PrimarySeriesCoordHelper.PointY(context, v0);
            float x1 = PrimarySeriesCoordHelper.PointX(context, i + 1);
            float y1 = PrimarySeriesCoordHelper.PointY(context, v1);

            // Horizontal segment lying directly on the baseline: draw on aboveLinePath only and skip zero-area polygon.
            if (v0 == baseline && v1 == baseline)
            {
                AppendLineSegment(aboveLinePath, ref aboveOpen, ref aboveLastX, ref aboveLastY, x0, yB, x1, yB);
                continue;
            }

            if (BaselineCrossingMath.TryComputeCrossingT(v0, v1, baseline, out decimal t))
            {
                float xc = x0 + ((x1 - x0) * (float)t);
                bool firstAbove = v0 > baseline;

                if (firstAbove)
                {
                    AppendLineSegment(aboveLinePath, ref aboveOpen, ref aboveLastX, ref aboveLastY, x0, y0, xc, yB);
                    AppendLineSegment(belowLinePath, ref belowOpen, ref belowLastX, ref belowLastY, xc, yB, x1, y1);
                }
                else
                {
                    AppendLineSegment(belowLinePath, ref belowOpen, ref belowLastX, ref belowLastY, x0, y0, xc, yB);
                    AppendLineSegment(aboveLinePath, ref aboveOpen, ref aboveLastX, ref aboveLastY, xc, yB, x1, y1);
                }

                if (drawArea)
                {
                    SKPath firstArea = firstAbove ? aboveAreaPath! : belowAreaPath!;
                    AddTriangle(firstArea, x0, yB, x0, y0, xc, yB);

                    SKPath secondArea = firstAbove ? belowAreaPath! : aboveAreaPath!;
                    AddTriangle(secondArea, xc, yB, x1, y1, x1, yB);
                }
            }
            else
            {
                bool isAbove = v0 > baseline || v1 > baseline;
                if (isAbove)
                {
                    AppendLineSegment(aboveLinePath, ref aboveOpen, ref aboveLastX, ref aboveLastY, x0, y0, x1, y1);
                }
                else
                {
                    AppendLineSegment(belowLinePath, ref belowOpen, ref belowLastX, ref belowLastY, x0, y0, x1, y1);
                }

                if (drawArea)
                {
                    SKPath targetArea = isAbove ? aboveAreaPath! : belowAreaPath!;
                    AddQuad(targetArea, x0, yB, x0, y0, x1, y1, x1, yB);
                }
            }
        }

        if (drawArea)
        {
            using var areaPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
            if (!aboveAreaPath!.IsEmpty)
            {
                areaPaint.Color = aboveColor.WithAlpha(options.FillAlpha);
                canvas.DrawPath(aboveAreaPath, areaPaint);
            }

            if (!belowAreaPath!.IsEmpty)
            {
                areaPaint.Color = belowColor.WithAlpha(options.FillAlpha);
                canvas.DrawPath(belowAreaPath, areaPaint);
            }
        }

        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeWidth = PrimaryLineWidthPx,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
        };

        if (!aboveLinePath.IsEmpty)
        {
            strokePaint.Color = aboveColor;
            canvas.DrawPath(aboveLinePath, strokePaint);
        }

        if (!belowLinePath.IsEmpty)
        {
            strokePaint.Color = belowColor;
            canvas.DrawPath(belowLinePath, strokePaint);
        }
    }

    private static void AppendLineSegment(
        SKPath path,
        ref bool isOpen,
        ref float lastX,
        ref float lastY,
        float x0,
        float y0,
        float x1,
        float y1)
    {
        if (!isOpen || lastX != x0 || lastY != y0)
        {
            path.MoveTo(x0, y0);
        }

        path.LineTo(x1, y1);
        isOpen = true;
        lastX = x1;
        lastY = y1;
    }

    private static void DrawBaselineGuide(
        SKCanvas canvas,
        AiChartPlotTransform transform,
        float yB,
        SKColor color,
        AiChartBaselineLineStyle lineStyle)
    {
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = false,
            Color = color,
            StrokeWidth = BaselineLineWidthPx,
        };

        using SKPathEffect? effect = lineStyle switch
        {
            AiChartBaselineLineStyle.Dashed => SKPathEffect.CreateDash(DashIntervals, 0f),
            AiChartBaselineLineStyle.Dotted => SKPathEffect.CreateDash(DotIntervals, 0f),
            _ => null,
        };

        paint.PathEffect = effect;
        try
        {
            canvas.DrawLine(transform.PlotLeftPx, yB, transform.PlotLeftPx + transform.PlotWidthPx, yB, paint);
        }
        finally
        {
            paint.PathEffect = null;
        }
    }

    private static SKColor ResolveColor(string? candidate, string fallbackHex)
    {
        if (!string.IsNullOrWhiteSpace(candidate) && HexColorParser.TryParse(candidate, out IndicatorColor parsed, out _))
        {
            return parsed.ToSKColor();
        }

        HexColorParser.TryParse(fallbackHex, out IndicatorColor fallback, out _);
        return fallback.ToSKColor();
    }

    private static void AddTriangle(SKPath path, float x0, float y0, float x1, float y1, float x2, float y2)
    {
        path.MoveTo(x0, y0);
        path.LineTo(x1, y1);
        path.LineTo(x2, y2);
        path.Close();
    }

    private static void AddQuad(SKPath path, float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3)
    {
        path.MoveTo(x0, y0);
        path.LineTo(x1, y1);
        path.LineTo(x2, y2);
        path.LineTo(x3, y3);
        path.Close();
    }
}

/// <summary>No-op primary series renderer used for standalone indicator export.</summary>
internal sealed class NoneSeriesRenderer : IPrimarySeriesRenderer
{
    public static readonly NoneSeriesRenderer Instance = new();

    private NoneSeriesRenderer()
    {
    }

    public void Draw(SKCanvas canvas, PrimarySeriesRenderContext context)
    {
        // Intentionally empty: indicator-only mode renders no primary price series.
    }
}

internal static class PrimarySeriesCoordHelper
{
    public static float PointX(in PrimarySeriesRenderContext context, int index)
        => context.UseSubpixelX
            ? context.Transform.SubpixelXPx(index)
            : AiChartPlotTransform.PixelOf(context.Bars[index].XPx) + AiChartImageStyle.PixelCentreOffsetPx;

    public static float PointY(in PrimarySeriesRenderContext context, decimal value)
        => context.UseSubpixelX
            ? context.Transform.SubpixelYPx(value)
            : AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(context.Transform.YPx(value))) + AiChartImageStyle.PixelCentreOffsetPx;
}
