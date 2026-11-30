using System;
using System.Globalization;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis; // Added for ReverseWatchCurveData
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Common;

namespace StockAnalyzer.Avalonia.Views.Chart.Renderers;

/// <summary>
/// Renders the crosshair overlay (mouse-tracking cursor lines and axis labels).
/// </summary>
public sealed class CrosshairRenderer : IDisposable
{
    private readonly SKPaint _linePaint;
    private readonly SKPaint _labelBackgroundPaint;
    private readonly SKPaint _labelTextPaint;
    private readonly SKPaint _markerPaint;
    private readonly SKFont _labelFont;

    // Use centralized constants
    private const float LabelPadding = ChartTheme.CrosshairLabelPadding;
    private const float LabelHeight = ChartTheme.CrosshairLabelHeight;
    private const float LabelEdgeGap = 2f;

    private readonly SKPaint _labelBorderPaint;

    // String caching to avoid per-frame allocations in mouse-tracking hot paths
    private decimal _lastPrice;
    private string _lastPriceText = string.Empty;
    private PriceScaleType? _lastPriceScale;

    private decimal _lastVol;
    private string _lastVolText = string.Empty;

    private decimal _lastRwPrice;
    private string _lastRwPriceText = string.Empty;

    private decimal _lastPanelValue;
    private string _lastPanelValueText = string.Empty;

    private decimal _lastCompValue;
    private ComparisonMode _lastCompMode;
    private string _lastCompValueText = string.Empty;

    private long _lastDateTicks = long.MinValue;
    private ChartType _lastDateChartType = (ChartType)(-1);
    private string _lastDateText = string.Empty;

    private decimal _lastLeftValue;
    private AxisScaleSpec _lastLeftSpec;
    private string _lastLeftValueText = string.Empty;

    private decimal _lastTopValue;
    private AxisScaleSpec _lastTopSpec;
    private string _lastTopValueText = string.Empty;

    public CrosshairRenderer()
    {
        _linePaint = new SKPaint
        {
            StrokeWidth = 1,
            Style = SKPaintStyle.Stroke,
            PathEffect = SKPathEffect.CreateDash(new float[] { 4, 4 }, 0)
        };

        _labelBackgroundPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill
        };

        _labelBorderPaint = new SKPaint
        {
            StrokeWidth = 1,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true
        };

        _labelTextPaint = new SKPaint
        {
            IsAntialias = true
        };

        _markerPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        _labelFont = new SKFont(SKTypeface.Default, 12);
    }

    private void UpdateTheme(IChartRenderConfig config)
    {
        var theme = config.ThemeManager.CurrentTheme;
        _linePaint.Color = theme.CrosshairLineAlpha.ToSkColor();
        _linePaint.StrokeWidth = 1.0f;
        _labelBackgroundPaint.Color = theme.ChartBackground.ToSkColor();
        _labelBorderPaint.Color = theme.CrosshairText.ToSkColor();
        _labelTextPaint.Color = theme.CrosshairText.ToSkColor();
    }

    /// <summary>
    /// Renders the crosshair at the specified mouse position.
    /// </summary>
    /// <param name="canvas">The SkiaSharp canvas to draw on.</param>
    /// <param name="chartArea">The chart drawing area.</param>
    /// <param name="volumeArea">The volume drawing area.</param>
    /// <param name="mousePosition">Current mouse position relative to control.</param>
    /// <param name="snapshot">The chart data snapshot.</param>
    /// <param name="controlBounds">The full control bounds.</param>
    public void Render(
        SKCanvas canvas,
        global::Avalonia.Rect chartArea,
        global::Avalonia.Rect volumeArea,
        global::Avalonia.Point mousePosition,
        ChartDataSnapshot snapshot,
        global::Avalonia.Rect controlBounds,
        IChartRenderConfig config,
        float? axisBottomY = null)
    {
        if (snapshot.Candles.Count == 0) return;
        if (chartArea.Width <= 0 || chartArea.Height <= 0) return;

        float mouseX = (float)mousePosition.X;
        float mouseY = (float)mousePosition.Y;
        if (mouseX < (float)chartArea.Left || mouseX > (float)chartArea.Right) return;

        UpdateTheme(config);

        // Draw vertical line (full height of chart + volume area)
        float lineTop = (float)chartArea.Y;
        float lineBottom = volumeArea.Height > 0 ? (float)(volumeArea.Y + volumeArea.Height) : (float)chartArea.Bottom;
        canvas.DrawLine(MathF.Floor(mouseX) + 0.5f, lineTop, MathF.Floor(mouseX) + 0.5f, lineBottom, _linePaint);

        // Draw horizontal line (only in chart area for price reference)
        if (mouseY >= chartArea.Y && mouseY <= chartArea.Y + chartArea.Height)
        {
            float snappedY = MathF.Floor(mouseY) + 0.5f;
            canvas.DrawLine((float)chartArea.X, snappedY, (float)(chartArea.X + chartArea.Width), snappedY, _linePaint);

            // Draw price label on the right side (Outside chart area on the Y-axis)
            decimal price = ResolveMainChartPrice(mouseY, chartArea, snapshot, config.Transform);
            var scale = config.Transform?.PriceScale ?? PriceScaleType.Linear;
            if (price != _lastPrice || scale != _lastPriceScale || string.IsNullOrEmpty(_lastPriceText))
            {
                _lastPrice = price;
                _lastPriceScale = scale;
                if (scale == PriceScaleType.Percent && snapshot.Candles.Count > 0)
                {
                    decimal referencePrice = snapshot.Candles[0].Close;
                    if (referencePrice != 0)
                    {
                        decimal percentChange = (price - referencePrice) / referencePrice * 100m;
                        _lastPriceText = percentChange.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "%";
                    }
                    else
                    {
                        _lastPriceText = price.ToString("F2", CultureInfo.InvariantCulture);
                    }
                }
                else
                {
                    _lastPriceText = price.ToString("F2", CultureInfo.InvariantCulture);
                }
            }

            float labelX = (float)chartArea.Right + LabelEdgeGap;
            float labelY = ClampVerticalLabelY(mouseY - LabelHeight / 2f, (float)chartArea.Top, (float)chartArea.Bottom);
            DrawLabel(canvas, _lastPriceText, labelX, labelY, true, config);

            DrawLeftAxisCrosshairBadge(canvas, chartArea, mouseY, config);
        }

        DrawBottomDateLabel(canvas, chartArea, volumeArea, mouseX, snapshot, controlBounds, config, axisBottomY);
        DrawTopAxisCrosshairBadge(canvas, chartArea, mouseX, config);
    }

    /// <summary>
    /// Renders the crosshair for Reverse Watch (XY Plot) charts.
    /// </summary>
    public void RenderReverseWatch(
        SKCanvas canvas,
        global::Avalonia.Rect chartArea,
        global::Avalonia.Point mousePosition,
        ReverseWatchCurveData data,
        IChartRenderConfig config,
        global::Avalonia.Rect? controlBounds = null)
    {
        if (data == null) return;
        if (chartArea.Width <= 0 || chartArea.Height <= 0) return;

        var bounds = data.Bounds;
        var volumeRange = bounds.MaxVolume - bounds.MinVolume;
        var priceRange = bounds.MaxPrice - bounds.MinPrice;
        if (volumeRange <= 0 || priceRange <= 0) return;

        float mouseX = (float)mousePosition.X;
        float mouseY = (float)mousePosition.Y;
        if (mouseX < (float)chartArea.Left || mouseX > (float)chartArea.Right) return;

        UpdateTheme(config);

        // Draw Crosshair Lines
        canvas.DrawLine(MathF.Floor(mouseX) + 0.5f, (float)chartArea.Top, MathF.Floor(mouseX) + 0.5f, (float)chartArea.Bottom, _linePaint);
        if (mouseY >= chartArea.Top && mouseY <= chartArea.Bottom)
        {
            float snappedYXY = MathF.Floor(mouseY) + 0.5f;
            canvas.DrawLine((float)chartArea.Left, snappedYXY, (float)chartArea.Right, snappedYXY, _linePaint);
        }

        // X-Axis Label (Volume)
        float drawX = (float)chartArea.X + 10f; // Margin match
        float drawWidth = (float)chartArea.Width - 20f; // Margin match
        if (drawWidth > 0)
        {
            float ratioX = (mouseX - drawX) / drawWidth;
            decimal volume = bounds.MinVolume + (decimal)ratioX * volumeRange;
            if (volume != _lastVol || string.IsNullOrEmpty(_lastVolText))
            {
                _lastVol = volume;
                _lastVolText = DisplayFormat.Volume(volume);
            }

            float textWidth = MeasureTextWidth(_lastVolText);
            float labelWidth = textWidth + LabelPadding * 2;
            float labelX = ClampHorizontalLabelX(mouseX, labelWidth, (float)chartArea.Left, (float)chartArea.Right);
            float labelY = ClampBottomLabelY((float)chartArea.Bottom + LabelEdgeGap, (float)chartArea.Top, controlBounds);

            DrawLabel(canvas, _lastVolText, labelX, labelY, false, config);
        }

        // Y-Axis Label (Price)
        float drawY = (float)chartArea.Y + 10f; // Margin match
        float drawHeight = (float)chartArea.Height - 20f; // Margin match
        if (drawHeight > 0 && mouseY >= chartArea.Top && mouseY <= chartArea.Bottom)
        {
            float ratioY = 1.0f - ((mouseY - drawY) / drawHeight);
            decimal price = bounds.MinPrice + (decimal)ratioY * priceRange;
            if (price != _lastRwPrice || string.IsNullOrEmpty(_lastRwPriceText))
            {
                _lastRwPrice = price;
                _lastRwPriceText = price.ToString("N0", CultureInfo.InvariantCulture);
            }

            float labelX = (float)chartArea.Right + LabelEdgeGap;
            float labelY = ClampVerticalLabelY(mouseY - LabelHeight / 2f, (float)chartArea.Top, (float)chartArea.Bottom);

            DrawLabel(canvas, _lastRwPriceText, labelX, labelY, true, config);
        }
    }

    private void DrawBottomDateLabel(
        SKCanvas canvas,
        global::Avalonia.Rect chartArea,
        global::Avalonia.Rect volumeArea,
        float mouseX,
        ChartDataSnapshot snapshot,
        global::Avalonia.Rect? controlBounds,
        IChartRenderConfig config,
        float? axisBottomY)
    {
        if (config.Transform is not ICoordinateTransform transform) return;
        if (snapshot.Candles.Count == 0) return;

        double localX = Math.Clamp(mouseX - chartArea.Left, 0.0, chartArea.Width);
        DateTime? resolvedDate = CrosshairDateResolver.ResolveDateAt(snapshot, config.ChartType, transform, localX);
        if (!resolvedDate.HasValue) return;

        DateTime date = resolvedDate.Value;
        if (date.Ticks != _lastDateTicks || config.ChartType != _lastDateChartType || string.IsNullOrEmpty(_lastDateText))
        {
            _lastDateTicks = date.Ticks;
            _lastDateChartType = config.ChartType;
            _lastDateText = DisplayFormat.Timestamp(date);
        }

        float resolvedAxisBottom = axisBottomY ?? MathF.Max((float)chartArea.Bottom, volumeArea.Height > 0 ? (float)volumeArea.Bottom : 0f);
        DrawAxisCrosshairBadge(canvas, _lastDateText, AxisEdge.Bottom, mouseX, chartArea, config, resolvedAxisBottom, controlBounds);
    }

    private void DrawLeftAxisCrosshairBadge(
        SKCanvas canvas,
        global::Avalonia.Rect chartArea,
        float mouseY,
        IChartRenderConfig config)
    {
        if (config.LeftYAxisScale is not { IsVisible: true } leftSpec) return;

        decimal? val = AxisScaleMath.TryScreenYToValue(mouseY, chartArea, leftSpec);
        if (!val.HasValue) return;

        if (val.Value != _lastLeftValue || !leftSpec.Equals(_lastLeftSpec) || string.IsNullOrEmpty(_lastLeftValueText))
        {
            _lastLeftValue = val.Value;
            _lastLeftSpec = leftSpec;
            _lastLeftValueText = AxisScaleMath.FormatSpecValue(val.Value, leftSpec);
        }

        DrawAxisCrosshairBadge(canvas, _lastLeftValueText, AxisEdge.Left, mouseY, chartArea, config);
    }

    private void DrawTopAxisCrosshairBadge(
        SKCanvas canvas,
        global::Avalonia.Rect chartArea,
        float mouseX,
        IChartRenderConfig config)
    {
        if (config.TopXAxisScale is not { IsVisible: true } topSpec) return;

        decimal? val = AxisScaleMath.TryScreenXToValue(mouseX, chartArea, topSpec);
        if (!val.HasValue) return;

        if (val.Value != _lastTopValue || !topSpec.Equals(_lastTopSpec) || string.IsNullOrEmpty(_lastTopValueText))
        {
            _lastTopValue = val.Value;
            _lastTopSpec = topSpec;
            _lastTopValueText = AxisScaleMath.FormatSpecValue(val.Value, topSpec);
        }

        DrawAxisCrosshairBadge(canvas, _lastTopValueText, AxisEdge.Top, mouseX, chartArea, config);
    }

    private void DrawAxisCrosshairBadge(
        SKCanvas canvas,
        string text,
        AxisEdge edge,
        float anchorCoord,
        global::Avalonia.Rect chartArea,
        IChartRenderConfig config,
        float? axisBottomY = null,
        global::Avalonia.Rect? controlBounds = null)
    {
        if (!config.CrosshairLabelVisible) return;

        float textWidth = MeasureTextWidth(text);
        float labelWidth = textWidth + LabelPadding * 2f;

        float x;
        float y;
        switch (edge)
        {
            case AxisEdge.Left:
                x = MathF.Max(0f, (float)chartArea.Left - LabelEdgeGap - labelWidth);
                y = ClampVerticalLabelY(anchorCoord - LabelHeight / 2f, (float)chartArea.Top, (float)chartArea.Bottom);
                break;
            case AxisEdge.Top:
                x = ClampHorizontalLabelX(anchorCoord, labelWidth, (float)chartArea.Left, (float)chartArea.Right);
                y = MathF.Max(0f, (float)chartArea.Top - LabelEdgeGap - LabelHeight);
                break;
            case AxisEdge.Bottom:
                x = ClampHorizontalLabelX(anchorCoord, labelWidth, (float)chartArea.Left, (float)chartArea.Right);
                float bottomBase = axisBottomY ?? (float)chartArea.Bottom;
                y = ClampBottomLabelY(bottomBase + LabelEdgeGap, (float)chartArea.Top, controlBounds);
                break;
            default:
                x = (float)chartArea.Right + LabelEdgeGap;
                y = ClampVerticalLabelY(anchorCoord - LabelHeight / 2f, (float)chartArea.Top, (float)chartArea.Bottom);
                break;
        }

        DrawLabel(canvas, text, x, y, edge is AxisEdge.Left or AxisEdge.Right, config);
    }

    private static float ClampHorizontalLabelX(float anchorX, float labelWidth, float left, float right)
    {
        float maxX = Math.Max(left, right - labelWidth);
        return Math.Clamp(anchorX - labelWidth / 2f, left, maxX);
    }

    private static float ClampVerticalLabelY(float rawY, float top, float bottom)
    {
        float maxY = MathF.Max(top, bottom - LabelHeight);
        return Math.Clamp(rawY, top, maxY);
    }

    private static float ClampBottomLabelY(float rawY, float minTop, global::Avalonia.Rect? controlBounds)
    {
        if (controlBounds is { Height: > 0 } bounds && rawY + LabelHeight > (float)bounds.Bottom)
        {
            return MathF.Max(minTop, (float)bounds.Bottom - LabelHeight - 1f);
        }
        return rawY;
    }

    private static decimal ResolveMainChartPrice(
        float mouseY,
        global::Avalonia.Rect chartArea,
        ChartDataSnapshot snapshot,
        ICoordinateTransform? transform)
    {
        if (transform != null)
        {
            try
            {
                return transform.ScreenToChart(new global::Avalonia.Point(0, mouseY - chartArea.Top)).Price;
            }
            catch (OverflowException)
            {
                // Fall back to snapshot range when extreme log bounds overflow decimal
            }
        }
        return YToPrice(mouseY, chartArea, snapshot);
    }

    private void DrawLabel(SKCanvas canvas, string text, float x, float y, bool isPriceLabel, IChartRenderConfig config)
    {
        if (!config.CrosshairLabelVisible) return;
        float textWidth = MeasureTextWidth(text);
        float labelWidth = textWidth + LabelPadding * 2;

        var rect = new SKRect(x, y, x + labelWidth, y + LabelHeight);
        canvas.DrawRoundRect(rect, 2, 2, _labelBackgroundPaint);
        canvas.DrawRoundRect(rect, 2, 2, _labelBorderPaint); // Draw border

        canvas.DrawText(text, x + LabelPadding, y + LabelHeight - LabelPadding, _labelFont, _labelTextPaint);
    }

    private float MeasureTextWidth(string text)
    {
        return _labelTextPaint.MeasureText(text);
    }

    private static decimal YToPrice(float y, global::Avalonia.Rect chartArea, ChartDataSnapshot snapshot)
    {
        if (snapshot.PriceRange == 0) return snapshot.MinPrice;

        float chartHeight = (float)chartArea.Height;
        float relativeY = y - (float)chartArea.Y;
        decimal normalizedY = 1m - (decimal)relativeY / (decimal)chartHeight;
        return snapshot.MinPrice + normalizedY * snapshot.PriceRange;
    }

    /// <summary>
    /// Renders the crosshair and hover markers for Relative Comparison charts.
    /// </summary>
    public void RenderComparison(
        SKCanvas canvas,
        global::Avalonia.Rect chartArea,
        global::Avalonia.Point mousePosition,
        ChartDataSnapshot snapshot,
        IComparisonRenderConfig config,
        global::Avalonia.Rect? controlBounds = null,
        float? axisBottomY = null)
    {
        if (snapshot.Candles.Count == 0 || config.ComparisonData == null) return;
        if (chartArea.Width <= 0 || chartArea.Height <= 0) return;

        float mouseX = (float)mousePosition.X;
        float mouseY = (float)mousePosition.Y;
        if (mouseX < (float)chartArea.Left || mouseX > (float)chartArea.Right) return;

        if (config.Transform is not ICoordinateTransform transform) return;
        UpdateTheme(config);

        // 1. Draw Vertical Crosshair Line
        canvas.DrawLine(MathF.Floor(mouseX) + 0.5f, (float)chartArea.Top, MathF.Floor(mouseX) + 0.5f, (float)chartArea.Bottom, _linePaint);

        // 2. Draw Horizontal Line and % Label
        if (mouseY >= chartArea.Y && mouseY <= chartArea.Y + chartArea.Height)
        {
            float snappedYComp = MathF.Floor(mouseY) + 0.5f;
            canvas.DrawLine((float)chartArea.X, snappedYComp, (float)(chartArea.X + chartArea.Width), snappedYComp, _linePaint);

            // Price in comparison chart is mode-aware
            decimal price = ResolveMainChartPrice(mouseY, chartArea, snapshot, transform);
            if (price != _lastCompValue || config.ComparisonMode != _lastCompMode || string.IsNullOrEmpty(_lastCompValueText))
            {
                _lastCompValue = price;
                _lastCompMode = config.ComparisonMode;
                _lastCompValueText = DisplayFormat.ComparisonValue(config.ComparisonMode, price);
            }
            float labelX = (float)chartArea.Right + LabelEdgeGap;
            float labelY = ClampVerticalLabelY(mouseY - LabelHeight / 2f, (float)chartArea.Top, (float)chartArea.Bottom);
            DrawLabel(canvas, _lastCompValueText, labelX, labelY, true, config);
            DrawLeftAxisCrosshairBadge(canvas, chartArea, mouseY, config);
        }

        DrawBottomDateLabel(
            canvas,
            chartArea,
            default,
            mouseX,
            snapshot,
            controlBounds,
            config,
            axisBottomY);
        DrawTopAxisCrosshairBadge(canvas, chartArea, mouseX, config);

        // 3. Identify Data Index at mouseX (accounting for halfCandleWidth offset used by line renderer)
        int candleCount = snapshot.Candles.Count;
        if (candleCount == 0) return;

        // Calculate halfCandleWidth to match ComparisonChartRenderer
        float halfCandleWidth = 0;
        if (candleCount > 1)
        {
            float firstX = (float)transform.ChartToScreen(new ChartPoint(snapshot.Candles[0].Timestamp, 0)).X;
            float secondX = (float)transform.ChartToScreen(new ChartPoint(snapshot.Candles[1].Timestamp, 0)).X;
            halfCandleWidth = (secondX - firstX) / 2f;
        }

        // Find the nearest data index by comparing mouseX to actual rendered X positions
        // RATIO-101 partial fix: Ratioモード時は比較基準銘柄（PrimarySymbol）のインデックスに合わせる必要があるため、
        // Snapshot.Candles（主銘柄）ではなく、比較データ側のインデックス解決ロジックに寄せる。
        float chartLeft = (float)chartArea.Left;
        int dataIndex = 0;
        float minDist = float.MaxValue;
        for (int i = 0; i < candleCount; i++)
        {
            float cx = (float)transform.ChartToScreen(new ChartPoint(snapshot.Candles[i].Timestamp, 0)).X + chartLeft + halfCandleWidth;
            float dist = Math.Abs(cx - mouseX);
            if (dist < minDist) { minDist = dist; dataIndex = i; }
        }

        if (dataIndex < 0 || dataIndex >= candleCount) return;

        // 4. Draw Hover Markers at the EXACT data point position (ZeroAllocation & SRP)
        if (snapshot.ComparisonSeries == null) return;

        int symbolIndex = 0;
        foreach (var kvp in snapshot.ComparisonSeries)
        {
            var symbol = kvp.Key;
            var values = kvp.Value;
            if (dataIndex < values.Length && values[dataIndex].HasValue)
            {
                decimal relativeValue = values[dataIndex]!.Value;
                // Use exact same Y formula as ComparisonChartRenderer.Render
                float markerY = (float)transform.ChartToScreen(new ChartPoint(DateTime.MinValue, relativeValue)).Y + (float)chartArea.Top;
                // Use exact same X formula as ComparisonChartRenderer.Render (snap to data point)
                float markerX = (float)transform.ChartToScreen(new ChartPoint(snapshot.Candles[dataIndex].Timestamp, 0)).X + chartLeft + halfCandleWidth;

                bool isDark = config.ThemeManager.CurrentTheme.IsDark;
                int colorIndex = config.SeriesColorIndex.GetOrAdd(symbol);
                _markerPaint.Color = ChartColorPalette.Get(colorIndex, isDark).ToSkColor();

                canvas.DrawCircle(markerX, markerY, 5, _markerPaint);
            }
            symbolIndex++;
        }
    }

    /// <summary>
    /// Renders crosshair for a sub-window panel with custom value range.
    /// Never uses main-chart <see cref="IChartRenderConfig.Transform"/> for Y-axis mapping.
    /// </summary>
    public void RenderPanel(
        SKCanvas canvas,
        global::Avalonia.Rect panelArea,
        global::Avalonia.Point mousePosition,
        decimal minVal,
        decimal priceRange,
        string indicatorName,
        IChartRenderConfig config,
        ICoordinateTransform? panelTransform = null)
    {
        if (panelArea.Width <= 0 || panelArea.Height <= 0) return;

        float mouseX = (float)mousePosition.X;
        float mouseY = (float)mousePosition.Y;
        if (mouseX < (float)panelArea.Left || mouseX > (float)panelArea.Right) return;

        UpdateTheme(config);

        // Always draw vertical line through panels (time sync)
        canvas.DrawLine(MathF.Floor(mouseX) + 0.5f, (float)panelArea.Top, MathF.Floor(mouseX) + 0.5f, (float)panelArea.Bottom, _linePaint);

        // Draw horizontal line and value label only if mouse is within this panel
        if (mouseY >= panelArea.Top && mouseY <= panelArea.Bottom)
        {
            float snappedYPanel = MathF.Floor(mouseY) + 0.5f;
            canvas.DrawLine((float)panelArea.Left, snappedYPanel, (float)panelArea.Right, snappedYPanel, _linePaint);

            // Calculate value at mouse Y position using panel-local transform or padded linear range
            if (priceRange > 0 || panelTransform != null)
            {
                decimal value;
                if (panelTransform != null)
                {
                    value = panelTransform.ScreenToChart(new global::Avalonia.Point(0, mouseY - panelArea.Top)).Price;
                }
                else
                {
                    decimal safeRange = priceRange > 0m ? priceRange : 1m;
                    var panelScaleType = AxisScaleMath.ResolveSubPanelScaleType(
                        config.Transform?.PriceScale ?? PriceScaleType.Linear,
                        config.InvertOscillator);
                    var panelSpec = new StockAnalyzer.Core.Models.Rendering.AxisScaleSpec(minVal, minVal + safeRange, panelScaleType);
                    value = AxisScaleMath.TryScreenYToValue(mouseY, panelArea, panelSpec) ?? minVal;
                }

                if (value != _lastPanelValue || string.IsNullOrEmpty(_lastPanelValueText))
                {
                    _lastPanelValue = value;
                    _lastPanelValueText = value.ToString("F2", CultureInfo.InvariantCulture);
                }

                // Draw label outside the right side of panel
                float labelX = (float)panelArea.Right + LabelEdgeGap;
                float labelY = ClampVerticalLabelY(mouseY - LabelHeight / 2f, (float)panelArea.Top, (float)panelArea.Bottom);
                DrawLabel(canvas, _lastPanelValueText, labelX, labelY, true, config);
            }
        }
    }

    public void Dispose()
    {
        _linePaint.Dispose();
        _labelBackgroundPaint.Dispose();
        _labelBorderPaint.Dispose();
        _labelTextPaint.Dispose();
        _markerPaint.Dispose();
        _labelFont.Dispose();
    }
}
