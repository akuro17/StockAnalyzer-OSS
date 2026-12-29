using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using SkiaSharp;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Drawing.Objects;

/// <summary>
/// Range regime diagnostic card: a single-surface tabular panel at the left edge of the range showing
/// profitability, risk, stationarity, and optional regime test statistics between the two anchors
/// (<see cref="RangeRegimeDiagnosticCardValues"/> owns the calculation, Data-tab rows, and canvas catalog).
/// </summary>
public sealed class RangeRegimeDiagnosticCardObject : RangeAnalysisObjectBase, IIndependentStrokeAlpha
{
    private const float PanelMargin = 6f;
    private const float PanelPadding = 8f;
    private const float PanelCornerRadius = 4f;
    private const float AccentStripeHeight = 2f;
    private const float ColumnGapPx = 16f;
    private const float LineSpacingFactor = 1.35f;
    private const byte PanelFillAlpha = 240;
    private const byte PanelHairlineAlpha = 42;
    private const byte SelectedBorderAlpha = 220;
    private const byte DividerAlpha = 50;

    private enum CardEntryKind : byte
    {
        Header = 0,
        TruncatedWarning = 1,
        GroupHeader = 2,
        Metric = 3
    }

    private readonly record struct CardDisplayEntry(
        CardEntryKind Kind,
        string LeftText,
        string RightText,
        MetricDisplaySeverity Severity);

    private int _periodsPerYear = RangeRegimeDiagnosticCardValues.DefaultPeriodsPerYear;

    private RegimeCardSection _sections;
    private MultipleTestingMethod _method = MultipleTestingMethod.Holm;
    private List<MetricLayoutItemRecord> _metricLayout = new();
    private int _metricLayoutRevision;
    private RangeStatsBoxPlacement _statsPlacement = RangeStatsBoxPlacement.InsideTop;
    private uint? _statsFontColorArgb;
    private uint? _statsBackgroundColorArgb;
    private bool _dragging;
    private RegimeExtendedResult? _extended;
    private CoreCandleData[] _snapshot = [];
    private int? _snapshotBudget;
    private DateTime _start, _end;
    private float _measuredWidth, _measuredSize, _measuredScaleX, _measuredScaleY;
    private SKTypeface? _measuredFace;
    private bool _measured;
    private SKPicture? _picture;
    private readonly record struct PanelKey(
        SKRect Clip,
        float Left,
        float Right,
        SKMatrix Matrix,
        SKColor ChartBackground,
        SKColor Color,
        SKColor Text,
        SKColor SecondaryText,
        float Size,
        SKTypeface Face,
        bool IsDark,
        bool IsSelected,
        int LayoutRevision,
        RegimeCardSection Sections,
        int PeriodsPerYear,
        RangeStatsBoxPlacement StatsPlacement,
        uint? StatsFontColorArgb,
        uint? StatsBackgroundColorArgb);
    private PanelKey _pictureKey;
    private const int MaxOverflowLabel = 32;
    private static readonly string[] OverflowLabels = MakeOverflowLabels();

    private static string[] MakeOverflowLabels()
    {
        var labels = new string[MaxOverflowLabel + 2];
        for (int i = 1; i <= MaxOverflowLabel; ++i) labels[i] = string.Create(DrawingValueFormat.Culture, $"+{i} more");
        labels[^1] = "+32+ more";
        return labels;
    }

    private RangeRegimeDiagnosticCard _card = RangeRegimeDiagnosticCard.Empty;
    private CardDisplayEntry[] _displayEntries = Array.Empty<CardDisplayEntry>();
    private IReadOnlyList<DrawingCalculatedValue> _cachedValues = Array.Empty<DrawingCalculatedValue>();
    private IndicatorColor _cachedValuesColor;
    private bool _hasCachedValues;
    private SKRect _panel;

    private readonly SKPaint _panelFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _panelBorderPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 1f };
    private readonly SKPaint _accentPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = false };
    private readonly SKPaint _dividerPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false, StrokeWidth = 1f };
    private readonly SKPaint _linePaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _valuePaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _groupPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };

    public RangeRegimeDiagnosticCardObject()
    {
    }

    public RangeRegimeDiagnosticCardObject(ChartPoint start, ChartPoint end)
    {
        Points.Add(start);
        Points.Add(end);
    }

    public override ChartObjectType Type => ChartObjectType.RangeRegimeDiagnosticCard;

    /// <summary>Suppresses the outer range-band fill so the card renders as a single unified surface between vertical edge guides.</summary>
    protected override bool DrawRangeBandFill => false;

    /// <summary>Bars per year of the annualised rows (Sharpe, Sortino, CAGR). Never derived from the chart time frame: choose 52 for weekly bars.</summary>
    [Category("Parameters")]
    [DisplayName("Periods Per Year")]
    [Range(RangeRegimeDiagnosticCardValues.MinPeriodsPerYear, RangeRegimeDiagnosticCardValues.MaxPeriodsPerYear)]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public int PeriodsPerYear
    {
        get => _periodsPerYear;
        set
        {
            lock (SyncRoot)
            {
                int effective = Math.Clamp(value, RangeRegimeDiagnosticCardValues.MinPeriodsPerYear, RangeRegimeDiagnosticCardValues.MaxPeriodsPerYear);
                if (IsDisposed || effective == _periodsPerYear)
                {
                    return;
                }

                _periodsPerYear = effective;
                InvalidateComputedResult();
            }
        }
    }

    [Category("Parameters"), DisplayName("Visible Sections"), ParameterTag(DrawingParameterTags.Analysis)]
    public RegimeCardSection VisibleSections
    {
        get => _sections;
        set { lock (SyncRoot) ApplySettings(_periodsPerYear, value, _method); }
    }

    [Category("Parameters"), DisplayName("P Adjust Method"), ParameterTag(DrawingParameterTags.Analysis)]
    public MultipleTestingMethod PAdjustMethod
    {
        get => _method;
        set { lock (SyncRoot) ApplySettings(_periodsPerYear, _sections, value); }
    }

    [Browsable(false)]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public List<MetricLayoutItemRecord> MetricLayout
    {
        get
        {
            lock (SyncRoot)
            {
                return _metricLayout;
            }
        }
        set
        {
            lock (SyncRoot)
            {
                if (IsDisposed) return;
                ApplyMetricLayoutLocked(value);
            }
        }
    }

    [Browsable(false)]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public RangeStatsBoxPlacement StatsPlacement
    {
        get
        {
            lock (SyncRoot)
            {
                return _statsPlacement;
            }
        }
        set
        {
            lock (SyncRoot)
            {
                if (IsDisposed || !Enum.IsDefined(value) || _statsPlacement == value) return;
                _statsPlacement = value;
                _picture?.Dispose();
                _picture = null;
            }
        }
    }

    [Browsable(false)]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public uint? StatsFontColorArgb
    {
        get
        {
            lock (SyncRoot)
            {
                return _statsFontColorArgb;
            }
        }
        set
        {
            lock (SyncRoot)
            {
                if (IsDisposed || _statsFontColorArgb == value) return;
                _statsFontColorArgb = value;
                _picture?.Dispose();
                _picture = null;
            }
        }
    }

    [Browsable(false)]
    [ParameterTag(DrawingParameterTags.Analysis)]
    public uint? StatsBackgroundColorArgb
    {
        get
        {
            lock (SyncRoot)
            {
                return _statsBackgroundColorArgb;
            }
        }
        set
        {
            lock (SyncRoot)
            {
                if (IsDisposed || _statsBackgroundColorArgb == value) return;
                _statsBackgroundColorArgb = value;
                _picture?.Dispose();
                _picture = null;
            }
        }
    }

    internal void ApplySettings(
        int periods,
        RegimeCardSection sections,
        MultipleTestingMethod method,
        IReadOnlyList<MetricLayoutItemRecord>? metricLayout = null,
        RangeStatsBoxPlacement? statsPlacement = null,
        uint? statsFontColorArgb = null,
        uint? statsBackgroundColorArgb = null,
        bool applyStatsStyle = false)
    {
        lock (SyncRoot)
        {
            periods = Math.Clamp(periods, RangeRegimeDiagnosticCardValues.MinPeriodsPerYear, RangeRegimeDiagnosticCardValues.MaxPeriodsPerYear);
            sections &= RangeRegimeDiagnosticCardValues.SectionMask;
            method = RangeRegimeDiagnosticCardValues.NormalizeMethod(method);
            if (IsDisposed) return;

            RangeStatsBoxPlacement nextPlacement = statsPlacement.HasValue && Enum.IsDefined(statsPlacement.Value)
                ? statsPlacement.Value
                : _statsPlacement;
            bool styleChanged = nextPlacement != _statsPlacement
                || (applyStatsStyle && (_statsFontColorArgb != statsFontColorArgb || _statsBackgroundColorArgb != statsBackgroundColorArgb));
            bool layoutChanged = metricLayout != null && UpdateMetricLayoutIfChangedLocked(metricLayout);
            bool statsChanged = (periods, sections, method) != (_periodsPerYear, _sections, _method);
            if (!statsChanged && !layoutChanged && !styleChanged) return;

            bool affectsRows = periods != _periodsPerYear || sections != _sections || (statsChanged && sections != RegimeCardSection.None);
            (_periodsPerYear, _sections, _method) = (periods, sections, method);
            _statsPlacement = nextPlacement;
            if (applyStatsStyle)
            {
                _statsFontColorArgb = statsFontColorArgb;
                _statsBackgroundColorArgb = statsBackgroundColorArgb;
            }
            if (sections == RegimeCardSection.None) _dragging = false;
            if (affectsRows)
            {
                InvalidateComputedResult();
            }
            else if (layoutChanged || styleChanged)
            {
                if (layoutChanged)
                {
                    RebuildCardDisplayRowsLocked();
                    _measured = false;
                }
                _picture?.Dispose();
                _picture = null;
            }
        }
    }

    private void ApplyMetricLayoutLocked(IReadOnlyList<MetricLayoutItemRecord>? value)
    {
        if (UpdateMetricLayoutIfChangedLocked(value))
        {
            RebuildCardDisplayRowsLocked();
            _picture?.Dispose();
            _picture = null;
            _measured = false;
        }
    }

    private bool UpdateMetricLayoutIfChangedLocked(IReadOnlyList<MetricLayoutItemRecord>? candidate)
    {
        var currentNormalized = CanvasMetricLayoutHelper.NormalizeLayout(_metricLayout, RangeRegimeDiagnosticCardValues.CanvasCatalog);
        var nextNormalized = CanvasMetricLayoutHelper.NormalizeLayout(candidate, RangeRegimeDiagnosticCardValues.CanvasCatalog);
        if (currentNormalized.Count == nextNormalized.Count)
        {
            bool equal = true;
            for (int i = 0; i < currentNormalized.Count; i++)
            {
                if (!currentNormalized[i].Equals(nextNormalized[i]))
                {
                    equal = false;
                    break;
                }
            }
            if (equal) return false;
        }

        _metricLayout = CanvasMetricLayoutHelper.IsDefaultLayout(nextNormalized, RangeRegimeDiagnosticCardValues.CanvasCatalog)
            ? new List<MetricLayoutItemRecord>()
            : nextNormalized;
        _metricLayoutRevision++;
        return true;
    }

    internal void BeginExtendedDrag()
    {
        lock (SyncRoot)
        {
            if (IsDisposed || _dragging || _sections == RegimeCardSection.None) return;
            _dragging = true;
            InvalidateComputedResult();
        }
    }

    internal void CompleteExtendedDrag()
    {
        lock (SyncRoot) _dragging = false;
    }

    /// <summary>The cached card (tests read it; it is not persisted).</summary>
    internal RangeRegimeDiagnosticCard Card
    {
        get
        {
            lock (SyncRoot)
            {
                return _card;
            }
        }
    }

    protected override string? OverlayText => null;

    private protected override bool TryRecalculateSpecialRange(IReadOnlyList<CoreCandleData> candles, DateTime start,
        DateTime end, int? maxExecutionOps, out bool ready)
    {
        ready = false;
        if (_sections == RegimeCardSection.None) return false;
        if (_dragging) return true;
        try
        {
            var window = StatisticalRangeWindow.Resolve(candles, start, end);
            if (window.Count == 0) { InvalidateComputedResult(); return true; }
            if (_extended != null && _snapshotBudget == maxExecutionOps && start == _start && end == _end
                && start.Kind == _start.Kind && end.Kind == _end.Kind && _extended.Window.RequestedBars == window.RequestedBars
                && _snapshot.Length == window.Count)
            {
                ready = true;
                for (int i = 0; i < window.Count; ++i)
                {
                    var bar = window[i];
                    if (bar != _snapshot[i] || bar.Timestamp.Kind != _snapshot[i].Timestamp.Kind) { ready = false; break; }
                }
                if (ready) return true;
            }
            var owned = new CoreCandleData[window.Count];
            for (int i = 0; i < owned.Length; ++i) owned[i] = window[i];
            var result = RangeRegimeDiagnosticCardValues.CalculateExtended(window, _periodsPerYear, _sections, _method, maxExecutionOps);
            for (int i = 0; i < owned.Length; ++i)
            {
                var current = window[i];
                if (current != owned[i] || current.Timestamp.Kind != owned[i].Timestamp.Kind) { InvalidateComputedResult(); return true; }
            }
            InvalidateComputedResult();
            _extended = result;
            _card = result.Prefix;
            _snapshot = owned;
            _snapshotBudget = maxExecutionOps;
            _start = start;
            _end = end;
            RebuildCardDisplayRowsLocked();
            ready = true;
            return true;
        }
        catch
        {
            InvalidateComputedResult();
            throw;
        }
    }

    protected override void ComputeRange(IReadOnlyList<CoreCandleData> candles, int firstIndex, int lastIndex)
    {
        _card = RangeRegimeDiagnosticCardValues.Calculate(candles, firstIndex, lastIndex, _periodsPerYear);
        _hasCachedValues = false;
        _picture?.Dispose();
        _picture = null;
        _measured = false;
        RebuildCardDisplayRowsLocked();
    }

    protected override void ClearResult()
    {
        _extended = null;
        _snapshot = [];
        _picture?.Dispose(); _picture = null;
        _measured = false;
        _card = RangeRegimeDiagnosticCard.Empty;
        _displayEntries = Array.Empty<CardDisplayEntry>();
        _cachedValues = Array.Empty<DrawingCalculatedValue>();
        _hasCachedValues = false;
        _panel = default;
    }

    private void RebuildCardDisplayRowsLocked()
    {
        if (!_card.HasRange)
        {
            _displayEntries = Array.Empty<CardDisplayEntry>();
            return;
        }

        int returnCount = _extended?.ReturnCount ?? Math.Max(0, _card.RangeBars - 1);
        var entries = new List<CardDisplayEntry>(24)
        {
            new(CardEntryKind.Header, RangeRegimeDiagnosticCardValues.FormatCanvasHeader(_card, _sections, returnCount), string.Empty, MetricDisplaySeverity.Neutral)
        };

        if (_extended?.Window.IsTruncated == true)
        {
            entries.Add(new(CardEntryKind.TruncatedWarning, DistributionRangeValues.TruncationText(_extended.Window), string.Empty, MetricDisplaySeverity.Caution));
        }

        var metricRows = RangeRegimeDiagnosticCardValues.BuildCanvasRows(_card, _extended, _metricLayout);
        int transitions = CanvasMetricLayoutHelper.CountGroupTransitions(metricRows);
        bool showGroupHeaders = transitions >= 1 && transitions <= 4;

        for (int i = 0; i < metricRows.Count; i++)
        {
            var row = metricRows[i];
            if (showGroupHeaders && (i == 0 || row.Group != metricRows[i - 1].Group))
            {
                entries.Add(new(CardEntryKind.GroupHeader, CanvasMetricLayoutHelper.GetGroupTitle(row.Group), string.Empty, MetricDisplaySeverity.Neutral));
            }
            entries.Add(new(CardEntryKind.Metric, row.Label, row.ValueText, row.Severity));
        }

        _displayEntries = entries.ToArray();
    }

    protected override void RenderResult(SKCanvas canvas, ICoordinateTransform transform, float leftX, float rightX, SKColor color)
    {
        if (_displayEntries.Length == 0)
        {
            _panel = default;
            return;
        }

        SKRect clip = canvas.LocalClipBounds;
        if (canvas.TotalMatrix.TryInvert(out var inverse)) clip = inverse.MapRect(canvas.DeviceClipBounds);

        float size = DrawingThemeContext.DetailFontSize > 0f ? DrawingThemeContext.DetailFontSize : DrawingThemeContext.DrawingFontSize;
        var face = DrawingThemeContext.DefaultTextTypeface;

        var key = new PanelKey(
            clip,
            leftX,
            rightX,
            canvas.TotalMatrix,
            DrawingThemeContext.ChartBackground,
            color,
            DrawingThemeContext.MainTextSkColor,
            DrawingThemeContext.TextColor,
            size,
            face,
            DrawingThemeContext.IsDark,
            IsSelected,
            _metricLayoutRevision,
            _sections,
            _periodsPerYear,
            _statsPlacement,
            _statsFontColorArgb,
            _statsBackgroundColorArgb);

        if (_picture == null || !_pictureKey.Equals(key))
        {
            using var recorder = new SKPictureRecorder();
            var recording = recorder.BeginRecording(clip);
            DrawCardPanel(recording, leftX, rightX, color, clip, key.Matrix, size, face);
            var next = recorder.EndRecording();
            _picture?.Dispose();
            _picture = next;
            _pictureKey = key;
        }

        canvas.DrawPicture(_picture);
    }

    private void DrawCardPanel(SKCanvas canvas, float leftX, float rightX, SKColor color, SKRect clip, SKMatrix matrix, float size, SKTypeface face)
    {
        float h = size * LineSpacingFactor;
        _linePaint.TextSize = size;
        _linePaint.Typeface = face;
        _valuePaint.TextSize = size;
        _valuePaint.Typeface = face;
        _valuePaint.TextAlign = SKTextAlign.Right;
        _groupPaint.TextSize = MathF.Max(8f, size * 0.85f);
        _groupPaint.Typeface = face;

        SKRect innerClip = clip;
        innerClip.Inflate(-PanelMargin, -PanelMargin);
        int capacity = h > 0 ? (int)MathF.Floor((innerClip.Height - 2 * PanelPadding) / h) : 0;
        if (innerClip.Width <= 2 * PanelPadding || capacity < 1)
        {
            _panel = default;
            return;
        }

        if (!_measured || !ReferenceEquals(_measuredFace, face) || _measuredSize != size || _measuredScaleX != matrix.ScaleX || _measuredScaleY != matrix.ScaleY)
        {
            float maxFullWidth = 0f;
            float maxLeftCol = 0f;
            float maxRightCol = 0f;
            for (int i = 0; i < _displayEntries.Length; i++)
            {
                ref readonly var entry = ref _displayEntries[i];
                switch (entry.Kind)
                {
                    case CardEntryKind.Header:
                    case CardEntryKind.TruncatedWarning:
                        maxFullWidth = MathF.Max(maxFullWidth, _linePaint.MeasureText(entry.LeftText));
                        break;
                    case CardEntryKind.GroupHeader:
                        maxFullWidth = MathF.Max(maxFullWidth, _groupPaint.MeasureText(entry.LeftText));
                        break;
                    case CardEntryKind.Metric:
                        maxLeftCol = MathF.Max(maxLeftCol, _linePaint.MeasureText(entry.LeftText));
                        maxRightCol = MathF.Max(maxRightCol, _valuePaint.MeasureText(entry.RightText));
                        break;
                }
            }

            float tableWidth = maxRightCol > 0f ? maxLeftCol + ColumnGapPx + maxRightCol : maxLeftCol;
            _measuredWidth = MathF.Max(maxFullWidth, tableWidth);
            for (int i = 1; i < OverflowLabels.Length; ++i)
            {
                _measuredWidth = MathF.Max(_measuredWidth, _linePaint.MeasureText(OverflowLabels[i]));
            }

            _measuredFace = face;
            _measuredSize = size;
            _measuredScaleX = matrix.ScaleX;
            _measuredScaleY = matrix.ScaleY;
            _measured = true;
        }

        int rows = Math.Min(capacity, _displayEntries.Length);
        float width = MathF.Min(innerClip.Width, _measuredWidth + 2 * PanelPadding);
        float height = rows * h + 2 * PanelPadding;
        if (!RangeStatsBoxLayout.TryComputeBoxRect(_statsPlacement, centerInside: false, clip, leftX, rightX, width, height, PanelMargin, out _panel))
        {
            return;
        }

        SKColor bgColor = DrawingThemeContext.GetCardBackgroundColor(_statsBackgroundColorArgb, PanelFillAlpha);
        SKColor neutralFontColor = DrawingThemeContext.ResolveCardLabelColor(_statsFontColorArgb, bgColor, _statsBackgroundColorArgb.HasValue);

        canvas.Save();
        try
        {
            canvas.ClipRect(clip);

            _panelFillPaint.Color = bgColor;
            canvas.DrawRoundRect(_panel, PanelCornerRadius, PanelCornerRadius, _panelFillPaint);

            _panelBorderPaint.Color = IsSelected ? color.WithAlpha(SelectedBorderAlpha) : DrawingThemeContext.GetCardHairlineColor(PanelHairlineAlpha);
            _panelBorderPaint.StrokeWidth = IsSelected ? 1.5f : 1f;
            canvas.DrawRoundRect(_panel, PanelCornerRadius, PanelCornerRadius, _panelBorderPaint);

            // Top accent stripe provides visual tool identity without a nested inner frame.
            canvas.Save();
            canvas.ClipRect(new SKRect(_panel.Left, _panel.Top, _panel.Right, _panel.Top + AccentStripeHeight));
            _accentPaint.Color = color.WithAlpha(SelectedBorderAlpha);
            canvas.DrawRoundRect(_panel, PanelCornerRadius, PanelCornerRadius, _accentPaint);
            canvas.Restore();

            var inner = _panel;
            inner.Inflate(-PanelPadding, -PanelPadding);
            canvas.ClipRect(inner);

            _dividerPaint.Color = DrawingThemeContext.GetCardHairlineColor(DividerAlpha);

            for (int i = 0; i < rows; ++i)
            {
                bool overflow = i == rows - 1 && _displayEntries.Length > rows;
                float baselineY = inner.Top + i * h + size;
                if (overflow)
                {
                    string overflowText = OverflowLabels[Math.Min(_displayEntries.Length - rows + 1, MaxOverflowLabel + 1)];
                    _linePaint.Color = neutralFontColor;
                    canvas.DrawText(overflowText, inner.Left, baselineY, _linePaint);
                    break;
                }

                ref readonly var entry = ref _displayEntries[i];
                switch (entry.Kind)
                {
                    case CardEntryKind.Header:
                        _linePaint.Color = neutralFontColor;
                        canvas.DrawText(entry.LeftText, inner.Left, baselineY, _linePaint);
                        if (rows > 1)
                        {
                            float divY = inner.Top + (i + 1) * h - (h - size) * 0.35f;
                            canvas.DrawLine(inner.Left, divY, inner.Right, divY, _dividerPaint);
                        }
                        break;

                    case CardEntryKind.TruncatedWarning:
                        _linePaint.Color = new SKColor(230, 159, 0);
                        canvas.DrawText(entry.LeftText, inner.Left, baselineY, _linePaint);
                        break;

                    case CardEntryKind.GroupHeader:
                        if (i > 1)
                        {
                            float divY = inner.Top + i * h + 1f;
                            canvas.DrawLine(inner.Left, divY, inner.Right, divY, _dividerPaint);
                        }
                        _groupPaint.Color = neutralFontColor.WithAlpha(185);
                        canvas.DrawText(entry.LeftText, inner.Left, baselineY, _groupPaint);
                        break;

                    case CardEntryKind.Metric:
                        _linePaint.Color = neutralFontColor;
                        canvas.DrawText(entry.LeftText, inner.Left, baselineY, _linePaint);
                        _valuePaint.Color = DrawingThemeContext.GetMetricSeverityTextColor(entry.Severity, bgColor, _statsFontColorArgb, _statsBackgroundColorArgb.HasValue);
                        canvas.DrawText(entry.RightText, inner.Right, baselineY, _valuePaint);
                        break;
                }
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    protected override IReadOnlyList<DrawingCalculatedValue> BuildValues(IndicatorColor color)
    {
        if (!_hasCachedValues || _cachedValuesColor != color)
        {
            _cachedValues = _extended is null ? RangeRegimeDiagnosticCardValues.Calculate(_card, color)
                : RangeRegimeDiagnosticCardValues.RowsExtended(_extended, color);
            _cachedValuesColor = color;
            _hasCachedValues = true;
        }

        return _cachedValues;
    }

    protected override bool HitTestResult(global::Avalonia.Point screenPoint, ICoordinateTransform transform, double tolerance)
        => _displayEntries.Length > 0
            && !_panel.IsEmpty
            && screenPoint.X >= _panel.Left && screenPoint.X < _panel.Right
            && screenPoint.Y >= _panel.Top && screenPoint.Y < _panel.Bottom;

    protected override void DisposeNativeResources()
    {
        InvalidateComputedResult();
        _panelFillPaint.Dispose();
        _panelBorderPaint.Dispose();
        _accentPaint.Dispose();
        _dividerPaint.Dispose();
        _linePaint.Dispose();
        _valuePaint.Dispose();
        _groupPaint.Dispose();
    }
}
