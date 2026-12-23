using System;
using System.Collections.Generic;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Avalonia.Views.Chart.Renderers;

/// <summary>
/// Renders opt-in same-axis normalized multi-symbol comparison overlays across time-domain ChartTypes
/// without altering the legacy 4-mode <see cref="ComparisonChartRenderer"/> path.
/// </summary>
public sealed class SameAxisComparisonRenderer : IChartRenderer, IDisposable
{
    private readonly SKPaint _strokePaint = new()
    {
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeJoin = SKStrokeJoin.Round,
        StrokeCap = SKStrokeCap.Round
    };

    private readonly SKPaint _fillPaint = new()
    {
        Style = SKPaintStyle.Fill,
        IsAntialias = false
    };

    private readonly SKPaint _dotPaint = new()
    {
        Style = SKPaintStyle.Fill,
        IsAntialias = true
    };

    private readonly SKPaint _barStrokePaint = new()
    {
        Style = SKPaintStyle.Stroke,
        IsAntialias = false
    };

    private readonly SKPaint _baselinePaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 1f,
        IsAntialias = false,
        PathEffect = SKPathEffect.CreateDash(new float[] { 4f, 4f }, 0f)
    };

    private readonly SKPaint _legendBgPaint = new()
    {
        Style = SKPaintStyle.Fill,
        IsAntialias = true
    };

    private readonly SKPaint _legendTextPaint = new()
    {
        IsAntialias = true,
        TextSize = 11f
    };

    private readonly SKPath _path = new();
    private readonly SKPath _fillPath = new();
    private readonly SKPath _diamondPath = new();
    private readonly List<(IndicatorColor Swatch, string Label)> _legendRows = new();
    private PreparedNormalizedComparison? _legendOwner;
    private string? _legendLanguage;
    private bool _legendDark;
    private bool _legendHasOhlc;

    // Shared by price-series geometry and saved drawings; never substitute the union date index for GUI time.
    internal static float StepPixels(ICoordinateTransform transform, ChartDataSnapshot snapshot)
    {
        TimeSpan interval = snapshot.Candles.Count > 1
            ? snapshot.Candles[1].Timestamp - snapshot.Candles[0].Timestamp
            : TimeSpan.FromDays(1);
        float x0 = (float)transform.ChartToScreen(new ChartPoint(snapshot.Candles[0].Timestamp, 0m)).X;
        float x1 = (float)transform.ChartToScreen(new ChartPoint(snapshot.Candles[0].Timestamp + interval, 0m)).X;
        float stepPx = Math.Abs(x1 - x0);
        if (stepPx < 1f) stepPx = 1f;
        return stepPx;
    }

    public void Render(SKCanvas canvas, Rect chartArea, ChartDataSnapshot snapshot, IChartRenderConfig baseConfig)
    {
        PreparedNormalizedComparison? comparison = snapshot.SameAxisComparison;
        if (comparison == null || comparison.ErrorCode != null || baseConfig.Transform is not ICoordinateTransform transform)
        {
            return;
        }

        int visibleCount = snapshot.Candles.Count;
        if (visibleCount == 0 || comparison.Dates.Count == 0)
        {
            return;
        }

        bool isDark = baseConfig.ThemeManager.CurrentTheme.IsDark;
        float chartTop = (float)chartArea.Top;
        float chartBottom = (float)chartArea.Bottom;

        float stepPx = StepPixels(transform, snapshot);
        float halfStep = stepPx * 0.5f;
        float bodyWidth = MathF.Max(2f, MathF.Min(20f, stepPx * 0.65f));

        // 1. Baseline dashed line (100 for Index100, 0 for PercentChange)
        decimal baselineValue = comparison.Unit == ChartNormalizationMode.Index100 ? 100m : 0m;
        float baselineY = MathF.Floor((float)transform.ChartToScreen(new ChartPoint(DateTime.MinValue, baselineValue)).Y + chartTop) + 0.5f;
        if (baselineY >= chartTop && baselineY <= chartBottom)
        {
            _baselinePaint.Color = SKColors.Gray.WithAlpha(110);
            canvas.DrawLine((float)chartArea.Left, baselineY, (float)chartArea.Right, baselineY, _baselinePaint);
        }

        string language = LocalizationManager.Instance.CurrentLanguage;
        if (!ReferenceEquals(_legendOwner, comparison) || _legendDark != isDark || !string.Equals(_legendLanguage, language, StringComparison.Ordinal))
        {
            bool hasOhlcBarType = false;
            for (int s = 0; s < comparison.Series.Count; s++)
            {
                NormalizedComparisonSeries member = comparison.Series[s];
                if (member.Visible && member.Omission is null && member.Chart.ChartType is ChartType.Candlestick or ChartType.HeikinAshi or ChartType.OHLCBar)
                {
                    hasOhlcBarType = true;
                    break;
                }
            }
    
            _legendRows.Clear();
            if (_legendRows.Capacity < comparison.Series.Count)
            {
                _legendRows.Capacity = comparison.Series.Count;
            }
            string omittedFormat = LocalizationManager.Instance.TryGet("Chart_Comparison_Legend_OmittedFormat", out string? omittedLoc)
                && !string.IsNullOrEmpty(omittedLoc)
                    ? omittedLoc
                    : "{0} [omitted: {1}]";
            string baseFormat = LocalizationManager.Instance.TryGet("Chart_Comparison_Legend_BaseFormat", out string? baseLoc)
                && !string.IsNullOrEmpty(baseLoc)
                    ? baseLoc
                    : "{0}{1} (Base {2}: {3}{4})";
    
            // 2. Render each member in original order using ChartColorPalette
            for (int mIdx = 0; mIdx < comparison.Series.Count; mIdx++)
            {
                NormalizedComparisonSeries rawMember = comparison.Series[mIdx];
                if (!rawMember.Visible) continue;
                IndicatorColor color = rawMember.ResolveColor(mIdx, isDark);
    
                if (rawMember.Omission is { } omission)
                {
                    _legendRows.Add((color, string.Format(System.Globalization.CultureInfo.InvariantCulture, omittedFormat, rawMember.CanonicalSymbol, omission)));
                    continue;
                }
    
                PriorObservationComparisonBasis basis = rawMember.Basis!.Value;
                string typeTag = hasOhlcBarType ? $" [{rawMember.Chart.ChartType}]" : string.Empty;
                string currencyTag = string.IsNullOrEmpty(rawMember.NativeCurrency) ? string.Empty : $" {rawMember.NativeCurrency}";
                _legendRows.Add((color, string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    baseFormat,
                    rawMember.CanonicalSymbol,
                    typeTag,
                    basis.SessionDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    basis.Close.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
                    currencyTag)));
            }
            _legendOwner = comparison;
            _legendDark = isDark;
            _legendLanguage = language;
            _legendHasOhlc = hasOhlcBarType;
        }

        for (int mIdx = 0; mIdx < comparison.Series.Count; mIdx++)
        {
            var rawMember = comparison.Series[mIdx];
            ChartType memberType = rawMember.Chart.ChartType;
            if (!rawMember.Visible || rawMember.Omission is not null || memberType == ChartType.Invisible) continue;
            var color = rawMember.ResolveColor(mIdx, isDark);
            SKColor skColor = color.ToSkColor();
            var member = comparison.DisplayMember(mIdx);
            switch (memberType)
            {
                case ChartType.Candlestick:
                case ChartType.HeikinAshi:
                    DrawCandles(canvas, chartTop, transform, halfStep, bodyWidth, comparison, member, visibleCount, snapshot.StartIndex, skColor);
                    break;
                case ChartType.OHLCBar:
                    DrawOhlcBars(canvas, chartTop, transform, halfStep, bodyWidth, comparison, member, visibleCount, snapshot.StartIndex, skColor);
                    break;
                case ChartType.Dot:
                    DrawDots(canvas, chartTop, transform, halfStep, stepPx, comparison, member, visibleCount, snapshot.StartIndex, skColor);
                    break;
                case ChartType.Area:
                    DrawLineOrArea(canvas, chartTop, chartBottom, transform, halfStep, comparison, member, visibleCount, snapshot.StartIndex, skColor, fillArea: true);
                    break;
                default:
                    DrawLineOrArea(canvas, chartTop, chartBottom, transform, halfStep, comparison, member, visibleCount, snapshot.StartIndex, skColor, fillArea: false);
                    break;
            }
        }

        // 3. Compact top-left legend
        if (_legendRows.Count > 0)
        {
            DrawLegend(canvas, chartArea, _legendRows, isDark, _legendHasOhlc);
        }
    }

    private void DrawLineOrArea(
        SKCanvas canvas,
        float chartTop,
        float chartBottom,
        ICoordinateTransform transform,
        float halfStep,
        PreparedNormalizedComparison comparison,
        NormalizedComparisonSeries member,
        int visibleCount,
        int startIndex,
        SKColor color,
        bool fillArea)
    {
        _strokePaint.Color = color;
        _strokePaint.StrokeWidth = 2f;
        _fillPaint.Color = color.WithAlpha(45);

        _path.Reset();
        _fillPath.Reset();

        bool segmentActive = false;
        float segStartX = 0f;
        float segLastX = 0f;

        void FlushAreaSegment()
        {
            if (fillArea && segmentActive)
            {
                _fillPath.LineTo(segLastX, chartBottom);
                _fillPath.LineTo(segStartX, chartBottom);
                _fillPath.Close();
                canvas.DrawPath(_fillPath, _fillPaint);
                _fillPath.Reset();
            }
            segmentActive = false;
        }

        for (int i = 0; i < visibleCount; i++)
        {
            int gIdx = startIndex + i;
            if (gIdx < 0 || gIdx >= comparison.Dates.Count)
            {
                FlushAreaSegment();
                continue;
            }

            DateOnly dt = comparison.Dates[gIdx];
            CandleData? rebased = member.At(dt);
            if (rebased is not { } bar)
            {
                FlushAreaSegment();
                continue;
            }

            DateTime ts = dt.ToDateTime(TimeOnly.MinValue);
            var pt = transform.ChartToScreen(new ChartPoint(ts, bar.Close));
            float x = (float)pt.X + halfStep;
            float y = (float)pt.Y + chartTop;
            if (!float.IsFinite(x) || !float.IsFinite(y))
            {
                FlushAreaSegment();
                continue;
            }

            if (!segmentActive)
            {
                _path.MoveTo(x, y);
                if (fillArea)
                {
                    _fillPath.MoveTo(x, y);
                    segStartX = x;
                }
                segmentActive = true;
            }
            else
            {
                _path.LineTo(x, y);
                if (fillArea)
                {
                    _fillPath.LineTo(x, y);
                }
            }
            segLastX = x;
        }

        FlushAreaSegment();
        if (!_path.IsEmpty)
        {
            canvas.DrawPath(_path, _strokePaint);
        }
    }

    private void DrawCandles(
        SKCanvas canvas,
        float chartTop,
        ICoordinateTransform transform,
        float halfStep,
        float bodyWidth,
        PreparedNormalizedComparison comparison,
        NormalizedComparisonSeries member,
        int visibleCount,
        int startIndex,
        SKColor color)
    {
        float halfBody = bodyWidth * 0.5f;
        float hollowStroke = MathF.Min(1.5f, MathF.Max(1.0f, bodyWidth * 0.25f));

        for (int i = 0; i < visibleCount; i++)
        {
            int gIdx = startIndex + i;
            if (gIdx < 0 || gIdx >= comparison.Dates.Count) continue;

            DateOnly dt = comparison.Dates[gIdx];
            if (member.At(dt) is not { } bar) continue;

            DateTime ts = dt.ToDateTime(TimeOnly.MinValue);
            float xCenter = (float)transform.ChartToScreen(new ChartPoint(ts, bar.Close)).X + halfStep;
            float yOpen = (float)transform.ChartToScreen(new ChartPoint(ts, bar.Open)).Y + chartTop;
            float yHigh = (float)transform.ChartToScreen(new ChartPoint(ts, bar.High)).Y + chartTop;
            float yLow = (float)transform.ChartToScreen(new ChartPoint(ts, bar.Low)).Y + chartTop;
            float yClose = (float)transform.ChartToScreen(new ChartPoint(ts, bar.Close)).Y + chartTop;

            float xWick = MathF.Floor(xCenter) + 0.5f;
            float left = MathF.Floor(xCenter - halfBody);
            float right = MathF.Ceiling(xCenter + halfBody);
            if (right <= left) right = left + 1f;

            float top = MathF.Min(yOpen, yClose);
            float bottom = MathF.Max(yOpen, yClose);

            _barStrokePaint.Color = color;
            _barStrokePaint.StrokeWidth = 1f;
            canvas.DrawLine(xWick, yHigh, xWick, yLow, _barStrokePaint);

            if (bar.Close == bar.Open || bottom - top < 1f)
            {
                float yDoji = MathF.Floor((top + bottom) * 0.5f) + 0.5f;
                canvas.DrawLine(left, yDoji, right, yDoji, _barStrokePaint);
            }
            else if (bar.Close > bar.Open)
            {
                // Bullish: hollow inset outline so narrow bars preserve interior clearance
                float inset = hollowStroke * 0.5f;
                if (right - left > hollowStroke * 2f && bottom - top > hollowStroke * 2f)
                {
                    _barStrokePaint.StrokeWidth = hollowStroke;
                    canvas.DrawRect(left + inset, top + inset, (right - left) - hollowStroke, (bottom - top) - hollowStroke, _barStrokePaint);
                }
                else
                {
                    _barStrokePaint.StrokeWidth = 1.0f;
                    canvas.DrawRect(left, top, MathF.Max(1f, right - left), MathF.Max(1f, bottom - top), _barStrokePaint);
                }
            }
            else
            {
                // Bearish: solid fill
                _fillPaint.Color = color;
                canvas.DrawRect(left, top, right - left, bottom - top, _fillPaint);
            }
        }
    }

    private void DrawOhlcBars(
        SKCanvas canvas,
        float chartTop,
        ICoordinateTransform transform,
        float halfStep,
        float bodyWidth,
        PreparedNormalizedComparison comparison,
        NormalizedComparisonSeries member,
        int visibleCount,
        int startIndex,
        SKColor color)
    {
        float tickLen = MathF.Max(2f, bodyWidth * 0.5f);
        _barStrokePaint.Color = color;

        for (int i = 0; i < visibleCount; i++)
        {
            int gIdx = startIndex + i;
            if (gIdx < 0 || gIdx >= comparison.Dates.Count) continue;

            DateOnly dt = comparison.Dates[gIdx];
            if (member.At(dt) is not { } bar) continue;

            DateTime ts = dt.ToDateTime(TimeOnly.MinValue);
            float xCenter = (float)transform.ChartToScreen(new ChartPoint(ts, bar.Close)).X + halfStep;
            float yOpen = (float)transform.ChartToScreen(new ChartPoint(ts, bar.Open)).Y + chartTop;
            float yHigh = (float)transform.ChartToScreen(new ChartPoint(ts, bar.High)).Y + chartTop;
            float yLow = (float)transform.ChartToScreen(new ChartPoint(ts, bar.Low)).Y + chartTop;
            float yClose = (float)transform.ChartToScreen(new ChartPoint(ts, bar.Close)).Y + chartTop;

            float strokeW = bar.Close < bar.Open ? 2.0f : 1.0f;
            _barStrokePaint.StrokeWidth = strokeW;

            float x = MathF.Floor(xCenter) + 0.5f;
            canvas.DrawLine(x, yHigh, x, yLow, _barStrokePaint);
            canvas.DrawLine(x - tickLen, yOpen, x, yOpen, _barStrokePaint);
            canvas.DrawLine(x, yClose, x + tickLen, yClose, _barStrokePaint);
        }
    }

    private void DrawDots(
        SKCanvas canvas,
        float chartTop,
        ICoordinateTransform transform,
        float halfStep,
        float stepPx,
        PreparedNormalizedComparison comparison,
        NormalizedComparisonSeries member,
        int visibleCount,
        int startIndex,
        SKColor color)
    {
        float baseRadius = member.Chart.DotAppearance?.BaseRadius is { } r and > 0
            ? r
            : (float)ChartSettingsConstants.DefaultDotBaseRadius;
        float effectiveRadius = DotPrimaryGeometry.CalculateRadius(baseRadius, stepPx);
        float diameter = effectiveRadius * 2f;
        float diamondR = DotPrimaryGeometry.CalculateDiamondRadius(effectiveRadius);
        DotShapeType shape = member.Chart.DotAppearance?.Shape ?? DotShapeType.Circle;
        _dotPaint.Color = color;
        var dotTarget = new DotTarget(canvas, _dotPaint, _diamondPath);

        for (int i = 0; i < visibleCount; i++)
        {
            int gIdx = startIndex + i;
            if (gIdx < 0 || gIdx >= comparison.Dates.Count) continue;

            DateOnly dt = comparison.Dates[gIdx];
            if (member.At(dt) is not { } bar) continue;

            DateTime ts = dt.ToDateTime(TimeOnly.MinValue);
            var pt = transform.ChartToScreen(new ChartPoint(ts, bar.Close));
            float x = (float)pt.X + halfStep;
            float y = (float)pt.Y + chartTop;
            if (float.IsFinite(x) && float.IsFinite(y))
            {
                DotPrimaryGeometry.Draw(dotTarget, shape, x, y, effectiveRadius, diameter, diamondR);
            }
        }
    }

    private readonly struct DotTarget(SKCanvas canvas, SKPaint paint, SKPath diamondPath) : IDotPrimaryGeometryTarget
    {
        public void Circle(float x, float y, float radius) => canvas.DrawCircle(x, y, radius, paint);
        public void Rectangle(float left, float top, float width, float height) => canvas.DrawRect(left, top, width, height, paint);
        public void Diamond(float x, float y, float top, float right, float bottom, float left)
        {
            diamondPath.Rewind();
            diamondPath.MoveTo(x, top);
            diamondPath.LineTo(right, y);
            diamondPath.LineTo(x, bottom);
            diamondPath.LineTo(left, y);
            diamondPath.Close();
            canvas.DrawPath(diamondPath, paint);
        }
    }

    private void DrawLegend(
        SKCanvas canvas,
        Rect chartArea,
        IReadOnlyList<(IndicatorColor Swatch, string Label)> rows,
        bool isDark,
        bool hasOhlcBarType)
    {
        const float padX = 8f;
        const float padY = 6f;
        const float rowHeight = 16f;
        float x = (float)chartArea.Left + 8f;
        float y = (float)chartArea.Top + 8f;

        float maxTextW = 0f;
        for (int i = 0; i < rows.Count; i++)
        {
            float w = _legendTextPaint.MeasureText(rows[i].Label);
            if (w > maxTextW) maxTextW = w;
        }

        string? polarityHint = hasOhlcBarType
            ? (LocalizationManager.Instance.TryGet("Chart_Comparison_Legend_PolarityHint", out string? locHint) && !string.IsNullOrEmpty(locHint)
                ? locHint
                : "Polarity: Hollow/1px = Up, Fill/2px = Down")
            : null;
        if (polarityHint != null)
        {
            float hw = _legendTextPaint.MeasureText(polarityHint);
            if (hw > maxTextW) maxTextW = hw;
        }

        int totalRows = rows.Count + (polarityHint != null ? 1 : 0);
        float boxW = padX * 2f + 14f + maxTextW;
        float boxH = padY * 2f + totalRows * rowHeight;

        _legendBgPaint.Color = isDark ? new SKColor(20, 24, 32, 200) : new SKColor(255, 255, 255, 215);
        canvas.DrawRoundRect(new SKRect(x, y, x + boxW, y + boxH), 4f, 4f, _legendBgPaint);

        _legendTextPaint.Color = isDark ? SKColors.White : new SKColor(30, 35, 45);
        for (int i = 0; i < rows.Count; i++)
        {
            float rowTop = y + padY + i * rowHeight;
            _fillPaint.Color = rows[i].Swatch.ToSkColor();
            canvas.DrawRect(x + padX, rowTop + 3f, 9f, 9f, _fillPaint);
            canvas.DrawText(rows[i].Label, x + padX + 14f, rowTop + 11.5f, _legendTextPaint);
        }

        if (polarityHint != null)
        {
            float rowTop = y + padY + rows.Count * rowHeight;
            _legendTextPaint.Color = isDark ? new SKColor(180, 190, 205) : new SKColor(90, 100, 115);
            canvas.DrawText(polarityHint, x + padX, rowTop + 11.5f, _legendTextPaint);
        }
    }

    public void Dispose()
    {
        _strokePaint.Dispose();
        _fillPaint.Dispose();
        _dotPaint.Dispose();
        _barStrokePaint.Dispose();
        _baselinePaint.Dispose();
        _legendBgPaint.Dispose();
        _legendTextPaint.Dispose();
        _path.Dispose();
        _fillPath.Dispose();
        _diamondPath.Dispose();
    }
}
