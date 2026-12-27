using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Avalonia.Media;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// 1-click vertical-line drawing tool that plots normalized Relative Performance trajectories
/// before and after the anchor bar (falling back to the primary symbol's own N-period lookback
/// when no comparison symbols are configured), or a descending horizontal Rate-of-Change bar chart.
/// </summary>
public sealed class RelativePerformanceLineObject : IChartObject, IDisposable, IDrawingCalculatedValuesProvider
{
    private const float PlotMarginTopPx = 28f;
    private const float PlotMarginBottomPx = 18f;
    private const float MinPlotHeightPx = 20f;
    private const float EndpointDotRadiusPx = 3f;
    private const float BaselineDotRadiusPx = 3.5f;
    private const float BarTopMarginPx = 34f;
    private const float BarBottomMarginPx = 10f;
    private const float BarRowMaxStepPx = 24f;
    private const float BarRowGapPx = 4f;
    private const float BarMinExtentPx = 36f;
    private const float BarMaxExtentPx = 240f;
    private const float HorizontalPaddingPx = 8f;
    private const float LabelPaddingPx = 6f;
    private const byte BaselineAlpha = 140;
    private const byte BoundaryAlpha = 95;
    private const byte BarFillAlpha = 210;
    private const byte LabelBgAlpha = 195;

    private static readonly string[] NonTimeBasedNoticeLines = ["Time-based chart required"];

    private readonly NativeResourceGate _gate = new();
    private readonly SKPaint _anchorPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true };
    private readonly SKPaint _baselinePaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
    private readonly SKPaint _boundaryPaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
    private readonly SKPaint _seriesPaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _dotPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _barPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _barBorderPaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
    private readonly SKPaint _textPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _labelBgPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _labelBorderPaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
    private readonly SKPath _path = new();
    private readonly SKPathEffect _baseDashEffect = SKPathEffect.CreateDash(new[] { 4f, 4f }, 0f);
    private readonly SKPathEffect _boundaryDashEffect = SKPathEffect.CreateDash(new[] { 2f, 4f }, 0f);
    private DrawingStrokeStyle _cachedAnchorStrokeStyle = DrawingStrokeStyle.Solid;
    private SKPathEffect? _cachedAnchorStrokeEffect;
    private readonly List<SKRect> _lastBarRects = new(RelativePerformanceLineDefaults.MaxPlotSeries);
    private readonly string[] _barHeaderLines = new string[1];
    private readonly List<string> _cachedBarLabels = new(RelativePerformanceLineDefaults.MaxPlotSeries);
    private readonly string[] _cachedLineTags = new string[RelativePerformanceLineDefaults.MaxPlotSeries];
    private readonly int[] _cachedLineTagOffsets = new int[RelativePerformanceLineDefaults.MaxPlotSeries];

    private List<string> _comparisonSymbols = new();
    private RelativePerformanceDisplayMode _displayMode = RelativePerformanceDisplayMode.Line;
    private bool _showPreLine = true;
    private int _preLinePeriodBars = RelativePerformanceLineDefaults.DefaultPreLinePeriodBars;
    private bool _showPostLine = true;
    private int _postLinePeriodBars = RelativePerformanceLineDefaults.DefaultPostLinePeriodBars;
    private int _selfLookbackPeriodBars = RelativePerformanceLineDefaults.DefaultSelfLookbackPeriodBars;
    private int _rateOfChangePeriodBars = RelativePerformanceLineDefaults.DefaultRateOfChangePeriodBars;
    private RelativePerformanceBarDirection _barDirection = RelativePerformanceBarDirection.Forward;

    private string _primarySymbol = string.Empty;
    private IReadOnlyList<CoreCandleData>? _primaryCandles;
    private ComparisonAlignedData? _alignedData;
    private RelativePerformanceLineResult _cachedResult = RelativePerformanceLineResult.Empty;
    private DateTime _computedAnchorTime;
    private bool _hasComputed;

    public RelativePerformanceLineObject(ChartPoint p1)
    {
        Points.Add(p1);
        _baselinePaint.PathEffect = _baseDashEffect;
        _boundaryPaint.PathEffect = _boundaryDashEffect;
    }

    public string? CustomName { get; set; }
    public DrawingMoveAxisMode MoveAxisMode { get; set; } = DrawingMoveAxisMode.XY;
    public bool IsMoveAxisModeExplicit { get; set; }
    public Guid Id { get; } = Guid.NewGuid();
    public ChartObjectType Type => ChartObjectType.RelativePerformanceLine;
    public List<ChartPoint> Points { get; } = new(1);
    public Color Color { get; set; } = DrawingThemeContext.DefaultColor;
    public double Thickness { get; set; } = DrawingThemeContext.DefaultStrokeThickness;

    [Category("Style")]
    [DisplayName("Stroke Style")]
    [ParameterTag(DrawingParameterTags.Common)]
    public DrawingStrokeStyle StrokeStyle { get; set; } = DrawingStrokeStyle.Solid;

    public bool IsSelected { get; set; }
    public bool IsVisible { get; set; } = true;
    public bool IsLocked { get; set; }
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Common)]
    public bool IsPinnedToChart { get; set; } = false;
    public int ZIndex { get; set; }
    public int Priority { get; set; }
    public int AnchorPointIndex { get; set; }
    public int PanelIndex { get; set; } = -1;

    [Category("Parameters")]
    [DisplayName("Display Mode")]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public RelativePerformanceDisplayMode DisplayMode
    {
        get => _displayMode;
        set => _displayMode = Enum.IsDefined(value) ? value : RelativePerformanceDisplayMode.Line;
    }

    [Category("Parameters")]
    [DisplayName("Show Pre-Line")]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public bool ShowPreLine
    {
        get => _showPreLine;
        set => _showPreLine = value;
    }

    [Category("Parameters")]
    [DisplayName("Pre-Line Period (Bars)")]
    [Range(RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars)]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public int PreLinePeriodBars
    {
        get => _preLinePeriodBars;
        set => _preLinePeriodBars = Math.Clamp(value, RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars);
    }

    [Category("Parameters")]
    [DisplayName("Show Post-Line")]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public bool ShowPostLine
    {
        get => _showPostLine;
        set => _showPostLine = value;
    }

    [Category("Parameters")]
    [DisplayName("Post-Line Period (Bars)")]
    [Range(RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars)]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public int PostLinePeriodBars
    {
        get => _postLinePeriodBars;
        set => _postLinePeriodBars = Math.Clamp(value, RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars);
    }

    [Category("Parameters")]
    [DisplayName("Self Lookback (Bars)")]
    [Range(RelativePerformanceLineDefaults.MinSelfLookbackPeriodBars, RelativePerformanceLineDefaults.MaxSelfLookbackPeriodBars)]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public int SelfLookbackPeriodBars
    {
        get => _selfLookbackPeriodBars;
        set => _selfLookbackPeriodBars = Math.Clamp(value, RelativePerformanceLineDefaults.MinSelfLookbackPeriodBars, RelativePerformanceLineDefaults.MaxSelfLookbackPeriodBars);
    }

    [Category("Parameters")]
    [DisplayName("Comparison Period (Bars)")]
    [Range(RelativePerformanceLineDefaults.MinRateOfChangePeriodBars, RelativePerformanceLineDefaults.MaxRateOfChangePeriodBars)]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public int RateOfChangePeriodBars
    {
        get => _rateOfChangePeriodBars;
        set => _rateOfChangePeriodBars = Math.Clamp(value, RelativePerformanceLineDefaults.MinRateOfChangePeriodBars, RelativePerformanceLineDefaults.MaxRateOfChangePeriodBars);
    }

    [Category("Parameters")]
    [DisplayName("Bar Comparison Direction")]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public RelativePerformanceBarDirection BarDirection
    {
        get => _barDirection;
        set => _barDirection = Enum.IsDefined(value) ? value : RelativePerformanceBarDirection.Forward;
    }

    /// <summary>
    /// Value-copied list of comparison ticker symbols (max <see cref="RelativePerformanceLineDefaults.MaxComparisonTargets"/>).
    /// Setter defensively clones and normalizes so <c>DrawingToolPresetService</c> and <c>DrawingDocumentCodec</c>
    /// never alias mutable lists across instances or presets.
    /// </summary>
    [Browsable(false)]
    public List<string> ComparisonSymbols
    {
        get => _comparisonSymbols;
        set => _comparisonSymbols = new List<string>(RelativePerformanceLineValues.NormalizeComparisonSymbols(null, value));
    }

    [JsonIgnore]
    public SKColor SkiaColor => new(Color.R, Color.G, Color.B, Color.A);

    [JsonIgnore]
    internal RelativePerformanceLineResult CachedResult
    {
        get
        {
            lock (_gate.SyncRoot)
            {
                return _cachedResult;
            }
        }
    }

    /// <summary>
    /// Synchronous recalculation using the current primary candle buffer (and any already-cached aligned comparison data).
    /// </summary>
    public void Recalculate(IReadOnlyList<CoreCandleData>? candles, string? primarySymbol = null)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(primarySymbol))
            {
                _primarySymbol = primarySymbol.Trim().ToUpperInvariant();
            }

            _primaryCandles = candles;
            if (_comparisonSymbols.Count == 0)
            {
                _alignedData = null;
            }

            RecomputeLocked();
        }
    }

    /// <summary>
    /// Updates aligned multi-symbol data produced asynchronously by <see cref="Core.Services.IComparisonDataAligner"/>.
    /// </summary>
    public void SetAlignedData(ComparisonAlignedData? alignedData, string? primarySymbol = null, IReadOnlyList<CoreCandleData>? primaryCandles = null)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(primarySymbol))
            {
                _primarySymbol = primarySymbol.Trim().ToUpperInvariant();
            }

            if (primaryCandles != null)
            {
                _primaryCandles = primaryCandles;
            }

            _alignedData = alignedData;
            RecomputeLocked();
        }
    }

    /// <summary>
    /// Returns the required historical bar fetch depth for <see cref="Core.Services.IComparisonDataAligner.AlignAsync"/>
    /// so pre-line or self-lookback windows near the left edge of <paramref name="visibleCandles"/> remain populated.
    /// </summary>
    internal int ComputeRequiredFetchCount(IReadOnlyList<CoreCandleData> visibleCandles)
    {
        int baseCount = visibleCandles?.Count ?? 0;
        if (baseCount == 0 || Points.Count < 1)
        {
            return baseCount;
        }

        int lookbackNeed = Math.Max(
            _showPreLine ? _preLinePeriodBars : 0,
            Math.Max(_selfLookbackPeriodBars, _rateOfChangePeriodBars));

        int anchorIdx = RelativePerformanceLineValues.FindNearestAnchorIndex(visibleCandles, Points[0].Time);
        int extraLeading = anchorIdx >= 0 ? Math.Max(0, lookbackNeed - anchorIdx) : lookbackNeed;
        return baseCount + extraLeading;
    }

    private void RecomputeLocked()
    {
        if (Points.Count < 1 || ((_primaryCandles == null || _primaryCandles.Count == 0) && (_alignedData == null || _alignedData.Timestamps.Length == 0)))
        {
            _cachedResult = RelativePerformanceLineResult.Empty;
            _hasComputed = false;
            return;
        }

        DateTime anchorTime = Points[0].Time;
        var options = new RelativePerformanceLineOptions(
            DisplayMode: _displayMode,
            ShowPreLine: _showPreLine,
            PreLinePeriodBars: _preLinePeriodBars,
            ShowPostLine: _showPostLine,
            PostLinePeriodBars: _postLinePeriodBars,
            SelfLookbackPeriodBars: _selfLookbackPeriodBars,
            RateOfChangePeriodBars: _rateOfChangePeriodBars,
            BarDirection: _barDirection,
            ComparisonSymbols: _comparisonSymbols);

        _cachedResult = RelativePerformanceLineValues.Calculate(_primarySymbol, _primaryCandles, anchorTime, options, _alignedData);
        _computedAnchorTime = anchorTime;
        _hasComputed = true;

        Array.Fill(_cachedLineTagOffsets, -1);
        _barHeaderLines[0] = _cachedResult.BarContextLabel;
        _cachedBarLabels.Clear();
        for (int i = 0; i < _cachedResult.BarItems.Count; i++)
        {
            RelativePerformanceBarItem item = _cachedResult.BarItems[i];
            if (item.ChangePercent is { } pct)
            {
                _cachedBarLabels.Add($"{item.DisplayLabel} {FormatPercentShort(pct)}");
            }
            else
            {
                _cachedBarLabels.Add(item.DisplayLabel);
            }
        }
    }

    public void Render(SKCanvas canvas, ICoordinateTransform transform)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || !IsVisible || canvas == null || transform == null || Points.Count < 1)
            {
                return;
            }

            global::Avalonia.Point p1 = transform.ChartToScreen(Points[0]);
            if (!double.IsFinite(p1.X))
            {
                return;
            }

            float x0 = (float)p1.X;
            SKRect clip = canvas.LocalClipBounds;
            if (clip.Width <= 0f || clip.Height <= 0f)
            {
                return;
            }

            EnsureAnchorStrokeEffect();
            _anchorPaint.Color = SkiaColor;
            _anchorPaint.StrokeWidth = (float)Math.Max(0.5, Thickness);
            _anchorPaint.PathEffect = _cachedAnchorStrokeEffect;
            canvas.DrawLine(x0, clip.Top, x0, clip.Bottom, _anchorPaint);

            // Non-time-based chart guard (Kagi, Renko, P&F, ThreeLineBreak, ReverseWatch, RelativePerformance)
            ChartType baseChartType = transform.Metadata.BaseChartType;
            if (!baseChartType.IsTimeBased() || baseChartType == ChartType.RelativePerformance)
            {
                _lastBarRects.Clear();
                PrepareLabelPaints();
                DrawingLabelBoxRenderer.DrawCenteredBox(
                    canvas,
                    x0,
                    clip.Top + LabelPaddingPx,
                    placeAbove: false,
                    NonTimeBasedNoticeLines,
                    _labelBgPaint,
                    _labelBorderPaint,
                    _textPaint);

                DrawSelectionHandleIfSelected(canvas, x0, clip.MidY);
                return;
            }

            // Recompute on-demand only if anchor shifted and candles are cached
            if ((!_hasComputed || _computedAnchorTime != Points[0].Time) &&
                ((_primaryCandles != null && _primaryCandles.Count > 0) || (_alignedData != null && _alignedData.Timestamps.Length > 0)))
            {
                RecomputeLocked();
            }

            RelativePerformanceLineResult res = _cachedResult;
            if (!res.IsValid)
            {
                _lastBarRects.Clear();
                DrawSelectionHandleIfSelected(canvas, x0, clip.MidY);
                return;
            }

            if (res.DisplayMode == RelativePerformanceDisplayMode.Bar)
            {
                RenderBarMode(canvas, clip, x0, res);
            }
            else
            {
                _lastBarRects.Clear();
                RenderLineMode(canvas, transform, clip, x0, res);
            }

            DrawSelectionHandleIfSelected(canvas, x0, clip.MidY);
        }
    }

    private void RenderLineMode(
        SKCanvas canvas,
        ICoordinateTransform transform,
        SKRect clip,
        float x0,
        RelativePerformanceLineResult res)
    {
        float plotTop = clip.Top + PlotMarginTopPx;
        float plotBottom = clip.Bottom - PlotMarginBottomPx;
        float plotHeight = plotBottom - plotTop;
        if (plotHeight < MinPlotHeightPx || res.PlotTimestamps.Length == 0)
        {
            return;
        }

        int pointCount = res.PlotTimestamps.Length;
        float[] xs = ArrayPool<float>.Shared.Rent(pointCount);
        try
        {
            int minVisibleOffset = int.MaxValue;
            int maxVisibleOffset = int.MinValue;
            float leftMostFiniteX = float.MaxValue;
            float rightMostFiniteX = float.MinValue;

            for (int m = 0; m < pointCount; m++)
            {
                if (res.PlotTimestamps[m] is not { } ts)
                {
                    xs[m] = float.NaN;
                    continue;
                }

                double sx = transform.ChartToScreen(new ChartPoint(ts, 0m)).X;
                if (!double.IsFinite(sx))
                {
                    xs[m] = float.NaN;
                    continue;
                }

                float fx = (float)sx;
                xs[m] = fx;
                if (fx < leftMostFiniteX) leftMostFiniteX = fx;
                if (fx > rightMostFiniteX) rightMostFiniteX = fx;

                if (fx >= clip.Left && fx <= clip.Right)
                {
                    if (m < minVisibleOffset) minVisibleOffset = m;
                    if (m > maxVisibleOffset) maxVisibleOffset = m;
                }
            }

            decimal halfSpanPct = RelativePerformanceLineValues.ComputeVisibleSymmetricHalfSpan(
                res,
                minVisibleOffset,
                maxVisibleOffset);

            double halfSpanDouble = Math.Max((double)RelativePerformanceLineDefaults.MinPercentSpan, (double)halfSpanPct);
            float y0 = (plotTop + plotBottom) * 0.5f;
            float halfHeightPx = plotHeight * 0.5f;

            // Horizontal 0% baseline
            float baseLeft = float.IsFinite(leftMostFiniteX) && leftMostFiniteX < float.MaxValue
                ? MathF.Max(clip.Left, leftMostFiniteX)
                : clip.Left;
            float baseRight = float.IsFinite(rightMostFiniteX) && rightMostFiniteX > float.MinValue
                ? MathF.Min(clip.Right, rightMostFiniteX)
                : clip.Right;

            if (baseRight <= baseLeft)
            {
                baseLeft = clip.Left;
                baseRight = clip.Right;
            }

            _baselinePaint.Color = DrawingThemeContext.TextColor.WithAlpha(BaselineAlpha);
            canvas.DrawLine(baseLeft, y0, baseRight, y0, _baselinePaint);

            // Optional Pre / Post boundary vertical markers
            _boundaryPaint.Color = SkiaColor.WithAlpha(BoundaryAlpha);
            if (res.PreBars > 0 && float.IsFinite(xs[0]))
            {
                canvas.DrawLine(xs[0], plotTop, xs[0], plotBottom, _boundaryPaint);
            }
            if (res.PostBars > 0 && float.IsFinite(xs[pointCount - 1]))
            {
                canvas.DrawLine(xs[pointCount - 1], plotTop, xs[pointCount - 1], plotBottom, _boundaryPaint);
            }

            bool isDark = DrawingThemeContext.IsDark;
            _textPaint.TextSize = DrawingThemeContext.DrawingFontSize > 0f ? DrawingThemeContext.DrawingFontSize : 11f;
            _textPaint.Typeface = DrawingThemeContext.DefaultTextTypeface;

            // Draw "0%" label near anchor intersection
            _textPaint.Color = DrawingThemeContext.TextColor;
            canvas.DrawText("0%", x0 + 4f, y0 - 4f, _textPaint);

            // Draw series polylines (independent linear Y transform, ZeroAllocation)
            for (int s = 0; s < res.LineSeries.Count; s++)
            {
                RelativePerformanceLineSeries series = res.LineSeries[s];
                if (!series.HasValidBase)
                {
                    continue;
                }

                SKColor lineColor = ChartColorPalette.Get(series.ColorSlotIndex, isDark).ToSkColor();
                _seriesPaint.Color = lineColor;
                _dotPaint.Color = lineColor;
                _path.Reset();

                bool hasSegment = false;
                float lastVisibleX = float.NaN;
                float lastVisibleY = float.NaN;
                int lastVisibleOffset = -1;
                decimal? lastVisibleVal = null;

                decimal?[] vals = series.Values;
                int len = Math.Min(pointCount, vals.Length);
                for (int m = 0; m < len; m++)
                {
                    float sx = xs[m];
                    if (!float.IsFinite(sx) || vals[m] is not { } pct)
                    {
                        hasSegment = false;
                        continue;
                    }

                    float sy = y0 - (float)(((double)pct / halfSpanDouble) * halfHeightPx);
                    if (!float.IsFinite(sy))
                    {
                        hasSegment = false;
                        continue;
                    }

                    if (!hasSegment)
                    {
                        _path.MoveTo(sx, sy);
                        hasSegment = true;
                    }
                    else
                    {
                        _path.LineTo(sx, sy);
                    }

                    if (sx >= clip.Left && sx <= clip.Right)
                    {
                        lastVisibleX = sx;
                        lastVisibleY = sy;
                        lastVisibleOffset = m;
                        lastVisibleVal = pct;
                    }
                }

                canvas.DrawPath(_path, _seriesPaint);

                // 0% convergence dot on vertical anchor
                if (res.AnchorOffsetIndex >= 0 && res.AnchorOffsetIndex < len &&
                    float.IsFinite(xs[res.AnchorOffsetIndex]) && vals[res.AnchorOffsetIndex].HasValue)
                {
                    canvas.DrawCircle(xs[res.AnchorOffsetIndex], y0, BaselineDotRadiusPx, _dotPaint);
                }

                // Endpoint dot + compact legend label at last visible point (cached per series+offset for ZeroAllocation)
                if (lastVisibleVal.HasValue && lastVisibleOffset >= 0 && float.IsFinite(lastVisibleX) && float.IsFinite(lastVisibleY))
                {
                    canvas.DrawCircle(lastVisibleX, lastVisibleY, EndpointDotRadiusPx, _dotPaint);
                    _textPaint.Color = lineColor;
                    string tag;
                    if (s < _cachedLineTags.Length)
                    {
                        if (_cachedLineTagOffsets[s] != lastVisibleOffset)
                        {
                            _cachedLineTags[s] = $"{series.DisplayLabel} {FormatPercentShort(lastVisibleVal.Value)}";
                            _cachedLineTagOffsets[s] = lastVisibleOffset;
                        }
                        tag = _cachedLineTags[s];
                    }
                    else
                    {
                        tag = $"{series.DisplayLabel} {FormatPercentShort(lastVisibleVal.Value)}";
                    }

                    float textW = _textPaint.MeasureText(tag);
                    float labelX = (lastVisibleX + 6f + textW <= clip.Right) ? lastVisibleX + 6f : MathF.Max(clip.Left + 2f, lastVisibleX - textW - 6f);
                    float labelY = Math.Clamp(lastVisibleY + (_textPaint.TextSize * 0.35f), plotTop + _textPaint.TextSize, plotBottom);
                    canvas.DrawText(tag, labelX, labelY, _textPaint);
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(xs);
        }
    }

    private void RenderBarMode(SKCanvas canvas, SKRect clip, float x0, RelativePerformanceLineResult res)
    {
        _lastBarRects.Clear();
        PrepareLabelPaints();

        // Explicit direction & period badge (ZeroAllocation pre-allocated array)
        SKRect headerRect = DrawingLabelBoxRenderer.DrawCenteredBox(
            canvas,
            x0,
            clip.Top + LabelPaddingPx,
            placeAbove: false,
            _barHeaderLines,
            _labelBgPaint,
            _labelBorderPaint,
            _textPaint);

        if (res.BarItems.Count == 0)
        {
            return;
        }

        decimal maxAbsPct = RelativePerformanceLineDefaults.MinPercentSpan;
        for (int i = 0; i < res.BarItems.Count; i++)
        {
            if (res.BarItems[i].ChangePercent is { } pct)
            {
                decimal abs = pct == decimal.MinValue ? decimal.MaxValue : Math.Abs(pct);
                if (abs > maxAbsPct)
                {
                    maxAbsPct = abs;
                }
            }
        }

        float availLeft = MathF.Max(BarMinExtentPx, x0 - (clip.Left + HorizontalPaddingPx));
        float availRight = MathF.Max(BarMinExtentPx, (clip.Right - HorizontalPaddingPx) - x0);
        float maxBarExtent = MathF.Min(BarMaxExtentPx, MathF.Min(availLeft, availRight));
        double pxPerPct = maxBarExtent / Math.Max((double)RelativePerformanceLineDefaults.MinPercentSpan, (double)maxAbsPct);

        float startY = MathF.Max(clip.Top + BarTopMarginPx, headerRect.IsEmpty ? clip.Top + BarTopMarginPx : headerRect.Bottom + 8f);
        float availHeight = clip.Bottom - startY - BarBottomMarginPx;
        if (availHeight < 12f)
        {
            return;
        }

        int count = res.BarItems.Count;
        float rowStep = MathF.Min(BarRowMaxStepPx, availHeight / count);
        float barHeight = MathF.Max(4f, rowStep - BarRowGapPx);

        bool isDark = DrawingThemeContext.IsDark;
        _textPaint.TextSize = MathF.Min(DrawingThemeContext.DrawingFontSize > 0f ? DrawingThemeContext.DrawingFontSize : 11f, MathF.Max(9f, barHeight));
        _textPaint.Typeface = DrawingThemeContext.DefaultTextTypeface;

        for (int i = 0; i < count; i++)
        {
            RelativePerformanceBarItem item = res.BarItems[i];
            if (item.ChangePercent is not { } pct)
            {
                continue;
            }

            float top = startY + (i * rowStep);
            float bottom = top + barHeight;
            float width = MathF.Max(2f, (float)(Math.Abs((double)pct) * pxPerPct));
            bool isPositive = pct >= 0m;

            SKRect barRect = isPositive
                ? new SKRect(x0, top, MathF.Min(clip.Right - 2f, x0 + width), bottom)
                : new SKRect(MathF.Max(clip.Left + 2f, x0 - width), top, x0, bottom);

            _lastBarRects.Add(barRect);

            SKColor barColor = ChartColorPalette.Get(item.ColorSlotIndex, isDark).ToSkColor();
            _barPaint.Color = barColor.WithAlpha(BarFillAlpha);
            _barBorderPaint.Color = barColor;
            canvas.DrawRect(barRect, _barPaint);
            canvas.DrawRect(barRect, _barBorderPaint);

            string label = i < _cachedBarLabels.Count ? _cachedBarLabels[i] : item.DisplayLabel;
            float textW = _textPaint.MeasureText(label);
            float textY = top + (barHeight * 0.5f) + (_textPaint.TextSize * 0.35f);

            // Place label on opposite side of 0% line so bars never collide with text
            float textX = isPositive
                ? MathF.Max(clip.Left + 4f, x0 - textW - 6f)
                : MathF.Min(clip.Right - textW - 4f, x0 + 6f);

            _textPaint.Color = DrawingThemeContext.MainTextSkColor;
            canvas.DrawText(label, textX, textY, _textPaint);
        }
    }

    public bool HitTest(global::Avalonia.Point screenPoint, ICoordinateTransform transform, double tolerance = ChartConstants.DefaultHitTestTolerance)
    {
        if (_gate.IsDisposed || !IsVisible || transform == null || Points.Count < 1)
        {
            return false;
        }

        global::Avalonia.Point p1 = transform.ChartToScreen(Points[0]);
        if (double.IsFinite(p1.X) && Math.Abs(screenPoint.X - p1.X) <= tolerance)
        {
            return true;
        }

        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || _displayMode != RelativePerformanceDisplayMode.Bar)
            {
                return false;
            }

            float sx = (float)screenPoint.X;
            float sy = (float)screenPoint.Y;
            float tol = (float)tolerance;
            for (int i = 0; i < _lastBarRects.Count; i++)
            {
                SKRect r = _lastBarRects[i];
                if (sx >= r.Left - tol && sx <= r.Right + tol && sy >= r.Top - tol && sy <= r.Bottom + tol)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public void Translate(TimeSpan timeDelta, decimal priceDelta)
    {
        for (int i = 0; i < Points.Count; i++)
        {
            Points[i] = new ChartPoint(Points[i].Time.Add(timeDelta), Points[i].Price);
        }
    }

    public IReadOnlyList<DrawingCalculatedValue> GetCalculatedValues(DateTime timestamp, decimal? currentPrice = null)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || Points.Count < 1)
            {
                return Array.Empty<DrawingCalculatedValue>();
            }

            var objColor = new IndicatorColor(Color.A, Color.R, Color.G, Color.B);
            bool isDark = DrawingThemeContext.IsDark;
            return RelativePerformanceLineValues.BuildCalculatedValues(
                _cachedResult,
                Points[0].ToAnchor(),
                timestamp,
                objColor,
                slot => ChartColorPalette.Get(slot, isDark));
        }
    }

    public void Dispose()
    {
        lock (_gate.SyncRoot)
        {
            if (!_gate.TryMarkDisposed())
            {
                return;
            }

            _anchorPaint.Dispose();
            _baselinePaint.Dispose();
            _boundaryPaint.Dispose();
            _seriesPaint.Dispose();
            _dotPaint.Dispose();
            _barPaint.Dispose();
            _barBorderPaint.Dispose();
            _textPaint.Dispose();
            _labelBgPaint.Dispose();
            _labelBorderPaint.Dispose();
            _path.Dispose();
            _baseDashEffect.Dispose();
            _boundaryDashEffect.Dispose();
            _cachedAnchorStrokeEffect?.Dispose();
            _cachedAnchorStrokeEffect = null;
        }

        GC.SuppressFinalize(this);
    }

    private void PrepareLabelPaints()
    {
        _labelBgPaint.Color = DrawingThemeContext.ChartBackground.WithAlpha(LabelBgAlpha);
        _labelBorderPaint.Color = SkiaColor;
        _textPaint.Color = DrawingThemeContext.MainTextSkColor;
        _textPaint.TextSize = DrawingThemeContext.DetailFontSize > 0f ? DrawingThemeContext.DetailFontSize : DrawingThemeContext.DrawingFontSize;
        _textPaint.Typeface = DrawingThemeContext.DefaultTextTypeface;
    }

    private void DrawSelectionHandleIfSelected(SKCanvas canvas, float x0, float midY)
    {
        if (IsSelected)
        {
            SelectionHandleRenderer.Draw(
                canvas,
                new global::Avalonia.Point(x0, midY),
                AnchorPointIndex == 0 ? DrawingThemeContext.AnchorPointColor : null,
                radius: ChartConstants.SelectedHandleRadius);
        }
    }

    private void EnsureAnchorStrokeEffect()
    {
        if (_cachedAnchorStrokeStyle == StrokeStyle)
        {
            return;
        }

        _cachedAnchorStrokeEffect?.Dispose();
        _cachedAnchorStrokeEffect = StrokeStyle.ToSkPathEffect();
        _cachedAnchorStrokeStyle = StrokeStyle;
    }

    private static string FormatPercentShort(decimal value)
        => string.Create(DrawingValueFormat.Culture, $"{value.ToString("+0.00;-0.00;0.00", DrawingValueFormat.Culture)}%");
}
