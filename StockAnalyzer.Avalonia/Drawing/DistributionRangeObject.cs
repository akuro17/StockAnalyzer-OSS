using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Media;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Two-point vertical-range distribution drawing tool displaying a histogram, optional Gaussian KDE,
/// fitted continuous reference PDF, and empirical moment overlay (<c>N</c>, Skewness, Excess Kurtosis).
/// </summary>
public sealed class DistributionRangeObject : IChartObject, IDisposable, IDrawingCalculatedValuesProvider, StockAnalyzer.Avalonia.Drawing.IMainVisibleStartFrameTool, IIndependentStrokeAlpha
{
    public const float DefaultPlotHeightRatio = 0.45f;
    public const double MinPlotHeightRatio = 0.15;
    public const double MaxPlotHeightRatio = 0.90;
    public const int MinOpacityPercent = 0;
    public const int MaxOpacityPercent = 100;
    public const int DefaultFillOpacityPercent = 10;
    public const double DefaultBarOpacity = 0.35;
    public const int DefaultBarOpacityPercent = 35;
    public const float PlotBottomPaddingPx = 4f;
    public const float PlotTopLabelMarginPx = 6f;
    public const float MinPlotHeightPx = 24f;
    public const float AxisStripHeightPx = 14f;
    private const float SummaryColumnGapPx = 14f;
    private const float SummaryPairGapPx = 20f;
    private const float WideRangeTwoPairMinWidthPx = 320f;
    private const float MaxSummaryHeightRatio = 0.38f;
    private const float AccentStripeHeight = 2f;
    private const byte SummarySurfaceAlpha = 240;
    private const int MaxOverflowLabel = 32;

    private static readonly string[] OverflowLabels = MakeOverflowLabels();

    private static string[] MakeOverflowLabels()
    {
        var labels = new string[MaxOverflowLabel + 2];
        for (int i = 1; i <= MaxOverflowLabel; ++i) labels[i] = string.Create(DrawingValueFormat.Culture, $"+{i} more");
        labels[^1] = "+32+ more";
        return labels;
    }

    private enum SummaryEntryKind : byte
    {
        Header = 0,
        TruncatedWarning = 1,
        Banner = 2,
        Metric = 3
    }

    private readonly record struct SummaryEntry(
        SummaryEntryKind Kind,
        string LeftText,
        string RightText,
        MetricDisplaySeverity Severity);

    private readonly record struct PairLayoutRow(
        bool IsTwoPair,
        SummaryEntry First,
        SummaryEntry Second,
        bool LeftHalfOnly);

    public static readonly Color DefaultBarColor = Color.Parse("#90A4AE");
    public static readonly Color DefaultKdeColor = Color.Parse("#2196F3");
    public static readonly Color DefaultReferenceCurveColor = Color.Parse("#E69F00");

    private static readonly string[] IncompatibleModeLines =
    {
        "Horizontal Price Profile requires Data Mode = Price"
    };

    private readonly NativeResourceGate _gate = new();
    private readonly SKPaint _linePaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = false };
    private readonly SKPaint _backgroundPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _barFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = false };
    private readonly SKPaint _barStrokePaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = false };
    private readonly SKPaint _kdeCurvePaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1.75f, IsAntialias = true };
    private readonly SKPathEffect _refDashEffect = SKPathEffect.CreateDash(new[] { 6f, 4f }, 0f);
    private readonly SKPaint _refCurvePaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1.75f, IsAntialias = true };
    private readonly SKPaint _labelBgPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _labelBorderPaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
    private readonly SKPaint _labelTextPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _summaryValuePaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true, TextAlign = SKTextAlign.Right };
    private readonly SKPaint _summaryAccentPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = false };
    private readonly SKPaint _summaryDividerPaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = false };
    private readonly SKPathEffect _refLineDash = SKPathEffect.CreateDash(new[] { 4f, 4f }, 0f);
    private readonly SKPaint _refLinePaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = false };
    private readonly SKPaint _axisLabelPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPath _kdePath = new();
    private readonly SKPath _refPath = new();
    private readonly SKPath _ecdfPath = new();
    private readonly SKPathEffect _robustDash = SKPathEffect.CreateDash([4f, 3f], 0);
    private readonly SKPathEffect _tailDash = SKPathEffect.CreateDash([2f, 2f], 0);
    private readonly SKPathEffect _ecdfDash = SKPathEffect.CreateDash([3f, 3f], 0);
    private readonly SKPaint _markPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true };
    private readonly record struct FrameKey(SKRect Clip, SKMatrix Matrix, global::Avalonia.Point P1, global::Avalonia.Point P2,
        Color Line, Color Fill, Color Bars, Color Kde, Color Pdf, int FillOpacity, double BarOpacity, double Thickness,
        double PlotRatio, DistributionDisplayStyle Style, bool ShowLabel, bool Selected, int AnchorIndex,
        SKColor Text, SKColor SecondaryText, SKColor Background, SKColor Anchor, SKColor Handle, float FontSize, SKTypeface Face,
        bool IsDark, DistributionReferenceLineMode ReferenceLineMode, int LayoutRevision,
        RangeStatsBoxPlacement StatsPlacement, uint? StatsFontColorArgb, uint? StatsBackgroundColorArgb);
    private SKPicture? _framePicture;
    private FrameKey _frameKey;
    private DistributionRangeExtendedResult? _frameData;
    private SKPicture? _labelPicture;
    private (float Size, SKTypeface Typeface, SKColor Text, SKColor SecondaryText, SKColor Accent, SKColor Background,
        bool IsDark, bool IsSelected, bool Show, bool Banner, bool Truncated, float ClipHeight, float TwoPairBudgetWidth,
        RangeStatsBoxPlacement StatsPlacement, uint? StatsFontColorArgb, uint? StatsBackgroundColorArgb,
        int SummaryRevision, int LayoutRevision) _labelStyle;
    private SKSize _labelSize;
    private SKRect _summaryRect;
    private readonly List<PairLayoutRow> _pairLayoutRows = new(24);

    private DistributionRangeExtendedResult? _extended;
    private CoreCandleData[]? _snapshot;
    private int? _snapshotBudget;
    private bool _dragging;
    private int _rangeBars;
    private int? _pendingRangeBars;
    private IReadOnlyList<CoreCandleData>? _lastCandles;
    private DistributionRangeResult _cachedResult = DistributionRangeResult.Empty;
    private IReadOnlyList<DrawingCalculatedValue> _cachedValues = Array.Empty<DrawingCalculatedValue>();
    private SummaryEntry[] _summaryEntries = Array.Empty<SummaryEntry>();
    private int _summaryRevision;
    private string _cachedMinXText = string.Empty;
    private string _cachedMaxXText = string.Empty;
    private DrawingAnchor _cachedP1;
    private DrawingAnchor _cachedP2;
    private IndicatorColor _cachedColor;
    private DistributionRangeParameters? _cachedParameters;
    private bool _hasCalculated;

    public DistributionRangeObject()
    {
        _refCurvePaint.PathEffect = _refDashEffect;
        _refLinePaint.PathEffect = _refLineDash;
    }

    public DistributionRangeObject(ChartPoint p1, ChartPoint p2)
        : this()
    {
        Points = new List<ChartPoint> { p1, p2 };
    }

    public Guid Id { get; set; } = Guid.NewGuid();
    [JsonIgnore]
    public ChartObjectType Type => ChartObjectType.DistributionRange;
    public string? CustomName { get; set; }
    public List<ChartPoint> Points { get; set; } = new();

    public Color Color { get; set; } = DrawingThemeContext.DefaultColor;
    public double Thickness { get; set; } = DrawingThemeContext.DefaultStrokeThickness;
    public Color FillColor { get; set; } = DrawingThemeContext.DefaultColor;
    public int FillOpacity { get; set; } = DefaultFillOpacityPercent;
    public Color BarColor { get; set; } = DefaultBarColor;
    public double BarOpacity { get; set; } = DefaultBarOpacity;
    public Color KdeColor { get; set; } = DefaultKdeColor;
    public Color ReferenceCurveColor { get; set; } = DefaultReferenceCurveColor;

    private DistributionDataMode _dataMode = DistributionDataMode.LogReturn;
    public DistributionDataMode DataMode { get => _dataMode; set => SetParameter(ref _dataMode, value); }
    private PriceType _priceSource = PriceType.Close;
    public PriceType PriceSource { get => _priceSource; set => SetParameter(ref _priceSource, value); }
    public DistributionDisplayStyle DisplayStyle { get; set; } = DistributionDisplayStyle.HistogramWithCurve;
    private DistributionBinningRule _binningRule = DistributionBinningRule.FreedmanDiaconis;
    public DistributionBinningRule BinningRule { get => _binningRule; set => SetParameter(ref _binningRule, value); }
    private int _fixedBinCount = DistributionRangeParameters.DefaultFixedBinCount;
    public int FixedBinCount { get => _fixedBinCount; set => SetParameter(ref _fixedBinCount, value); }
    private ReferenceDistributionType _referenceDistribution = ReferenceDistributionType.Normal;
    public ReferenceDistributionType ReferenceDistribution { get => _referenceDistribution; set => SetParameter(ref _referenceDistribution, value); }
    private bool _overrideStudentTDegreesOfFreedom;
    public bool OverrideStudentTDegreesOfFreedom { get => _overrideStudentTDegreesOfFreedom; set => SetParameter(ref _overrideStudentTDegreesOfFreedom, value); }
    private decimal _studentTDegreesOfFreedom = DistributionRangeParameters.DefaultStudentTDegreesOfFreedom;
    public decimal StudentTDegreesOfFreedom { get => _studentTDegreesOfFreedom; set => SetParameter(ref _studentTDegreesOfFreedom, value); }
    private decimal _gevShapeParameter = DistributionRangeParameters.DefaultGevShapeParameter;
    public decimal GevShapeParameter { get => _gevShapeParameter; set => SetParameter(ref _gevShapeParameter, value); }
    private double _bandwidthMultiplier = DistributionRangeParameters.DefaultBandwidthMultiplier;
    public double BandwidthMultiplier { get => _bandwidthMultiplier; set => SetParameter(ref _bandwidthMultiplier, value); }
    private bool _includeKde = true;
    public bool IncludeKde { get => _includeKde; set => SetParameter(ref _includeKde, value); }
    private DistributionOverlayFlags _overlayFlags;
    public DistributionOverlayFlags OverlayFlags { get => _overlayFlags; set => SetParameter(ref _overlayFlags, value & DistributionRangeParameters.OverlayMask); }
    private bool _showExtendedStatistics;
    public bool ShowExtendedStatistics { get => _showExtendedStatistics; set => SetParameter(ref _showExtendedStatistics, value); }
    private decimal _trimFraction = DistributionRangeParameters.DefaultTrimFraction;
    public decimal TrimFraction { get => _trimFraction; set => SetParameter(ref _trimFraction, Math.Clamp(value, DistributionRangeParameters.MinTrimFraction, DistributionRangeParameters.MaxTrimFraction)); }
    private decimal _tailConfidence = DistributionRangeParameters.DefaultTailConfidence;
    public decimal TailConfidence { get => _tailConfidence; set => SetParameter(ref _tailConfidence, Math.Clamp(value, DistributionRangeParameters.MinTailConfidence, DistributionRangeParameters.MaxTailConfidence)); }
    private bool IsExtended => DistributionRangeParameters.UsesExtended(_showExtendedStatistics, _overlayFlags, _referenceDistribution);

    private void SetParameter<T>(ref T field, T value)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || EqualityComparer<T>.Default.Equals(field, value)) return;
            bool wasExtended = IsExtended;
            field = value;
            if (wasExtended || IsExtended) ClearExtended();
        }
    }

    private void ClearExtended()
    {
        _framePicture?.Dispose(); _framePicture = null; _frameData = null;
        _labelPicture?.Dispose(); _labelPicture = null;
        _extended = null;
        _snapshot = null;
        _snapshotBudget = null;
        _cachedResult = DistributionRangeResult.Empty;
        _cachedValues = Array.Empty<DrawingCalculatedValue>();
        _summaryEntries = Array.Empty<SummaryEntry>();
        _cachedMinXText = string.Empty;
        _cachedMaxXText = string.Empty;
        _summaryRect = default;
        _summaryRevision++;
        _hasCalculated = false;
    }

    internal static string DisplayMetricLabel(IDrawingCalculatedValuesProvider provider, in DrawingCalculatedValue row, Func<string, string>? localize)
    {
        if (provider is not DistributionRangeObject || row.Key != "EmpiricalCvar" || localize is null) return row.Label;
        const string key = "StatsRankCvar";
        string translated = localize(key);
        return string.IsNullOrWhiteSpace(translated) || translated is "StatsRankCvar" or "[StatsRankCvar]" ? row.Label : translated;
    }

    internal void CompleteExtendedDrag()
    {
        lock (_gate.SyncRoot) { if (!_gate.IsDisposed) _dragging = false; }
    }

    internal void BeginExtendedDrag()
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || !IsExtended || _dragging) return;
            ClearExtended();
            _dragging = true;
        }
    }

    public bool ShowStatsLabel { get; set; } = true;
    public double PlotHeightRatio { get; set; } = DefaultPlotHeightRatio;
    public bool RightToLeft { get; set; }
    public bool LockRange { get; set; }

    private DistributionReferenceLineMode _referenceLineMode = DistributionReferenceLineMode.Zero;
    public DistributionReferenceLineMode ReferenceLineMode
    {
        get => _referenceLineMode;
        set
        {
            lock (_gate.SyncRoot)
            {
                if (_gate.IsDisposed || !Enum.IsDefined(value) || _referenceLineMode == value) return;
                _referenceLineMode = value;
                _framePicture?.Dispose();
                _framePicture = null;
            }
        }
    }

    private List<MetricLayoutItemRecord> _metricLayout = new();
    private int _metricLayoutRevision;
    private RangeStatsBoxPlacement _statsPlacement = RangeStatsBoxPlacement.InsideTop;
    private uint? _statsFontColorArgb;
    private uint? _statsBackgroundColorArgb;

    [Browsable(false)]
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Analysis)]
    public RangeStatsBoxPlacement StatsPlacement
    {
        get
        {
            lock (_gate.SyncRoot)
            {
                return _statsPlacement;
            }
        }
        set
        {
            lock (_gate.SyncRoot)
            {
                if (_gate.IsDisposed || !Enum.IsDefined(value) || _statsPlacement == value) return;
                _statsPlacement = value;
                _labelPicture?.Dispose(); _labelPicture = null;
                _framePicture?.Dispose(); _framePicture = null;
            }
        }
    }

    [Browsable(false)]
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Analysis)]
    public uint? StatsFontColorArgb
    {
        get
        {
            lock (_gate.SyncRoot)
            {
                return _statsFontColorArgb;
            }
        }
        set
        {
            lock (_gate.SyncRoot)
            {
                if (_gate.IsDisposed || _statsFontColorArgb == value) return;
                _statsFontColorArgb = value;
                _labelPicture?.Dispose(); _labelPicture = null;
                _framePicture?.Dispose(); _framePicture = null;
            }
        }
    }

    [Browsable(false)]
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Analysis)]
    public uint? StatsBackgroundColorArgb
    {
        get
        {
            lock (_gate.SyncRoot)
            {
                return _statsBackgroundColorArgb;
            }
        }
        set
        {
            lock (_gate.SyncRoot)
            {
                if (_gate.IsDisposed || _statsBackgroundColorArgb == value) return;
                _statsBackgroundColorArgb = value;
                _labelPicture?.Dispose(); _labelPicture = null;
                _framePicture?.Dispose(); _framePicture = null;
            }
        }
    }

    [Browsable(false)]
    public List<MetricLayoutItemRecord> MetricLayout
    {
        get
        {
            lock (_gate.SyncRoot)
            {
                return _metricLayout;
            }
        }
        set
        {
            lock (_gate.SyncRoot)
            {
                if (_gate.IsDisposed) return;
                ApplyMetricLayoutLocked(value);
            }
        }
    }

    private bool ApplyMetricLayoutLocked(IReadOnlyList<MetricLayoutItemRecord>? value)
    {
        var currentNormalized = CanvasMetricLayoutHelper.NormalizeLayout(_metricLayout, DistributionRangeValues.CanvasCatalog);
        var nextNormalized = CanvasMetricLayoutHelper.NormalizeLayout(value, DistributionRangeValues.CanvasCatalog);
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

        _metricLayout = CanvasMetricLayoutHelper.IsDefaultLayout(nextNormalized, DistributionRangeValues.CanvasCatalog)
            ? new List<MetricLayoutItemRecord>()
            : nextNormalized;
        _metricLayoutRevision++;
        if (_hasCalculated)
        {
            RebuildSummaryEntriesLocked(_cachedResult, _cachedParameters ?? BuildParameters());
        }
        _labelPicture?.Dispose(); _labelPicture = null;
        _framePicture?.Dispose(); _framePicture = null;
        return true;
    }

    public int RangeBars
    {
        get => _rangeBars;
        set
        {
            if (_rangeBars != value)
            {
                _rangeBars = value;
                if (value > 0)
                {
                    _pendingRangeBars = value;
                }
            }
        }
    }

    [JsonIgnore]
    public SKColor SkiaColor => ToSkColor(Color);

    internal void ClearProjectedResultForEmptyRange()
    {
        lock (_gate.SyncRoot)
        {
            LockRange = false;
            _pendingRangeBars = null;
            _lastCandles = null;
            _rangeBars = 0;
            ClearExtended();
            _cachedParameters = BuildParameters();
            _cachedColor = new IndicatorColor(Color.A, Color.R, Color.G, Color.B);
            _cachedP1 = Points.Count >= 1 ? Points[0].ToAnchor() : default;
            _cachedP2 = Points.Count >= 2 ? Points[1].ToAnchor() : default;
            _hasCalculated = true;
        }
    }

    void StockAnalyzer.Avalonia.Drawing.IMainVisibleStartFrameTool.ClearProjectedResultForEmptyRange() => ClearProjectedResultForEmptyRange();

    internal bool RecalculateRange(IReadOnlyList<CoreCandleData> candles, DateTime rangeStart, DateTime rangeEnd)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || Points.Count < 2 || candles == null || candles.Count == 0 || rangeStart > rangeEnd)
            {
                ClearProjectedResultForEmptyRange();
                return false;
            }

            LockRange = false;
            _pendingRangeBars = null;
            _lastCandles = null;
            DistributionRangeParameters parameters = BuildParameters();
            var indColor = new IndicatorColor(Color.A, Color.R, Color.G, Color.B);

            if (IsExtended)
            {
                if (_dragging) return false;
                ComputeExtended(candles, rangeStart, rangeEnd, parameters, indColor);
                return _cachedResult.Bins.Count > 0;
            }
            _rangeBars = CountBarsInRange(candles, rangeStart, rangeEnd);
            DistributionRangeResult result = DistributionRangeCalculator.Calculate(candles, rangeStart, rangeEnd, parameters);

            _cachedResult = result;
            _cachedParameters = parameters;
            _cachedP1 = Points[0].ToAnchor();
            _cachedP2 = Points[1].ToAnchor();
            _cachedColor = indColor;
            _hasCalculated = true;
            _cachedValues = DistributionRangeValues.FromResult(result, parameters, indColor);
            RebuildSummaryEntriesLocked(result, parameters);
            return result.Bins.Count > 0;
        }
    }

    internal void SuspendLockRangeForProjection()
    {
        LockRange = false;
        _pendingRangeBars = null;
    }

    void StockAnalyzer.Avalonia.Drawing.IMainVisibleStartFrameTool.ApplyPendingRangeBarsSnap(IReadOnlyList<CoreCandleData> candles)
    {
        lock (_gate.SyncRoot)
        {
            if (!_gate.IsDisposed && !(_dragging && IsExtended) && _pendingRangeBars is int targetBars && targetBars > 0 && Points.Count >= 2 && candles is { Count: > 0 })
            {
                ApplyPendingRangeBarsSnapLocked(targetBars, candles);
            }
        }
    }

    void StockAnalyzer.Avalonia.Drawing.IMainVisibleStartTrackable.ClearDerivedState()
    {
        lock (_gate.SyncRoot)
        {
            _cachedResult = DistributionRangeResult.Empty;
            _cachedValues = Array.Empty<DrawingCalculatedValue>();
            _summaryEntries = Array.Empty<SummaryEntry>();
            _cachedMinXText = string.Empty;
            _cachedMaxXText = string.Empty;
            _summaryRevision++;
            ClearExtended();
            _lastCandles = null;
            _rangeBars = 0;
            _hasCalculated = false;
        }
    }

    private static SKColor ToSkColor(Color c) => new(c.R, c.G, c.B, c.A);

    [JsonIgnore]
    public bool IsSelected { get; set; }
    public bool IsVisible { get; set; } = true;
    public bool IsLocked { get; set; }
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Common)]
    public bool IsPinnedToChart { get; set; } = false;
    private int _mainVisibleStartBarOffset;

    [System.ComponentModel.Browsable(false)]
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Common)]
    public bool TrackMainVisibleStart { get; set; } = false;
    [System.ComponentModel.Browsable(false)]
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Common)]
    public StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget MainVisibleStartEndTarget { get; set; } = StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.StartBoundary;
    [System.ComponentModel.Browsable(false)]
    [StockAnalyzer.Core.Models.ParameterTag(StockAnalyzer.Core.Constants.DrawingParameterTags.Common)]
    public int MainVisibleStartBarOffset
    {
        get => _mainVisibleStartBarOffset;
        set => _mainVisibleStartBarOffset = StockAnalyzer.Core.Drawing.DrawingStoredOptions.ClampMainVisibleStartBarOffset(value);
    }
    public int PanelIndex { get; set; } = -1;
    public int ZIndex { get; set; }
    public int Priority { get; set; }
    public int AnchorPointIndex { get; set; }
    public DrawingMoveAxisMode MoveAxisMode { get; set; } = DrawingMoveAxisMode.XY;
    public bool IsMoveAxisModeExplicit { get; set; }

    [JsonIgnore]
    public DistributionRangeResult CachedResult
    {
        get
        {
            lock (_gate.SyncRoot)
            {
                return _cachedResult;
            }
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

            ClearExtended();
            _lastCandles = null;
            _linePaint.Dispose();
            _backgroundPaint.Dispose();
            _barFillPaint.Dispose();
            _barStrokePaint.Dispose();
            _kdeCurvePaint.Dispose();
            _refCurvePaint.Dispose();
            _refDashEffect.Dispose();
            _labelBgPaint.Dispose();
            _labelBorderPaint.Dispose();
            _labelTextPaint.Dispose();
            _kdePath.Dispose();
            _refPath.Dispose(); _ecdfPath.Dispose(); _markPaint.Dispose(); _robustDash.Dispose(); _tailDash.Dispose(); _ecdfDash.Dispose();
            _refLinePaint.Dispose(); _refLineDash.Dispose(); _axisLabelPaint.Dispose();
            _summaryValuePaint.Dispose(); _summaryAccentPaint.Dispose(); _summaryDividerPaint.Dispose();
            _labelPicture?.Dispose(); _labelPicture = null;
        }

        GC.SuppressFinalize(this);
    }

    public void AdjustRightPointToBars(int targetBars, IReadOnlyList<CoreCandleData> candles)
    {
        if (Points.Count < 2 || candles == null || candles.Count == 0) return;

        if (targetBars < 1) targetBars = 1;

        int leftIndex = Points[0].Time <= Points[1].Time ? 0 : 1;
        int rightIndex = 1 - leftIndex;

        int leftBarIdx = FindNearestBarIndex(Points[leftIndex].Time, candles);
        if (leftBarIdx < 0) return;

        int targetRightBarIdx = Math.Clamp(leftBarIdx + targetBars - 1, 0, candles.Count - 1);
        DateTime targetTime = candles[targetRightBarIdx].Timestamp;

        Points[rightIndex] = new ChartPoint(targetTime, Points[rightIndex].Price);
    }

    private void ApplyPendingRangeBarsSnapLocked(int targetBars, IReadOnlyList<CoreCandleData> candles)
    {
        if (IsExtended)
        {
            // Validate the source before the nearest-bar search can alter an anchor or consume the pending edit.
            try { _ = StatisticalRangeWindow.Resolve(candles, Points[0].Time, Points[1].Time); }
            catch { ClearExtended(); throw; }
        }

        _pendingRangeBars = null;
        AdjustRightPointToBars(targetBars, candles);
    }

    public void Recalculate(IEnumerable<CoreCandleData>? candles) => Recalculate(candles, null);

    internal void Recalculate(IEnumerable<CoreCandleData>? candles, int? maxExecutionOps)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || (_dragging && IsExtended)) return;
            if (Points.Count < 2 || candles == null)
            {
                if (IsExtended) ClearExtended();
                return;
            }

            var candleList = candles as IReadOnlyList<CoreCandleData> ?? new List<CoreCandleData>(candles);
            _lastCandles = candleList;

            if (candleList.Count == 0)
            {
                if (IsExtended) ClearExtended();
                _rangeBars = 0;
                _cachedResult = DistributionRangeResult.Empty;
                _cachedValues = Array.Empty<DrawingCalculatedValue>();
                _summaryEntries = Array.Empty<SummaryEntry>();
                _cachedMinXText = string.Empty;
                _cachedMaxXText = string.Empty;
                _summaryRevision++;
                _labelPicture?.Dispose();
                _labelPicture = null;
                _hasCalculated = false;
                return;
            }

            if (_pendingRangeBars.HasValue && _pendingRangeBars.Value > 0)
            {
                ApplyPendingRangeBarsSnapLocked(_pendingRangeBars.Value, candleList);
            }

            RecomputeWithCandleListLocked(candleList, maxExecutionOps);
        }
    }

    public void Render(SKCanvas canvas, ICoordinateTransform transform)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || !IsVisible || canvas == null || transform == null || Points.Count < 2) return;
            var data = _extended;
            if (data is null || DisplayStyle == DistributionDisplayStyle.HorizontalPriceProfile
                || _cachedP1 != Points[0].ToAnchor() || _cachedP2 != Points[1].ToAnchor())
            { RenderUncached(canvas, transform); return; }
            // A vertical plot depends only on the projected anchor positions and the canvas, not the price transform between them.
            SKRect clipBounds = GetExactClipBounds(canvas);
            var key = new FrameKey(clipBounds, canvas.TotalMatrix, transform.ChartToScreen(Points[0]), transform.ChartToScreen(Points[1]),
                Color, FillColor, BarColor, KdeColor, ReferenceCurveColor, FillOpacity, BarOpacity, Thickness, PlotHeightRatio, DisplayStyle, ShowStatsLabel,
                IsSelected, AnchorPointIndex, DrawingThemeContext.MainTextSkColor, DrawingThemeContext.TextColor, DrawingThemeContext.ChartBackground,
                DrawingThemeContext.AnchorPointColor, DrawingThemeContext.HandleColor, DrawingThemeContext.DetailFontSize, DrawingThemeContext.DefaultTextTypeface,
                DrawingThemeContext.IsDark, _referenceLineMode, _metricLayoutRevision,
                _statsPlacement, _statsFontColorArgb, _statsBackgroundColorArgb);
            if (_framePicture == null || !ReferenceEquals(data, _frameData) || key != _frameKey)
            {
                using var recorder = new SKPictureRecorder();
                var recording = recorder.BeginRecording(key.Clip);
                RenderUncached(recording, transform);
                var next = recorder.EndRecording();
                _framePicture?.Dispose();
                _framePicture = next; _frameData = data; _frameKey = key;
            }
            canvas.DrawPicture(_framePicture);
        }
    }

    private static SKRect GetExactClipBounds(SKCanvas canvas)
    {
        SKRect clip = canvas.LocalClipBounds;
        if (canvas.TotalMatrix.TryInvert(out var inverse))
        {
            SKRect devClip = inverse.MapRect(canvas.DeviceClipBounds);
            if (!devClip.IsEmpty)
            {
                clip = devClip;
            }
        }
        return clip;
    }

    private void RenderUncached(SKCanvas canvas, ICoordinateTransform transform)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || !IsVisible || canvas == null || transform == null || Points.Count < 2)
            {
                _summaryRect = default;
                return;
            }

            _summaryRect = default;
            var clip = GetExactClipBounds(canvas);
            var p1 = transform.ChartToScreen(Points[0]);
            var p2 = transform.ChartToScreen(Points[1]);

            float x1 = (float)p1.X;
            float x2 = (float)p2.X;
            float left = MathF.Min(x1, x2);
            float right = MathF.Max(x1, x2);
            float width = right - left;

            // 1. Range background band + boundary vertical lines
            if (width > 0f)
            {
                byte fillAlpha = (byte)Math.Clamp((int)(255 * (FillOpacity / 100.0)), 0, 255);
                _backgroundPaint.Color = new SKColor(FillColor.R, FillColor.G, FillColor.B, fillAlpha);
                canvas.DrawRect(new SKRect(left, clip.Top, right, clip.Bottom), _backgroundPaint);
            }

            byte lineAlpha = (byte)(IsSelected ? Color.A : 180);
            _linePaint.Color = new SKColor(Color.R, Color.G, Color.B, lineAlpha);
            _linePaint.StrokeWidth = (float)(Thickness + (IsSelected ? 1 : 0));
            canvas.DrawLine(x1, clip.Top, x1, clip.Bottom, _linePaint);
            canvas.DrawLine(x2, clip.Top, x2, clip.Bottom, _linePaint);

            _labelBgPaint.Color = DrawingThemeContext.ChartBackground;
            _labelBorderPaint.Color = _linePaint.Color;
            _labelTextPaint.Color = DrawingThemeContext.MainTextSkColor;
            _labelTextPaint.TextSize = DrawingThemeContext.DetailFontSize > 0f
                ? DrawingThemeContext.DetailFontSize
                : DrawingThemeContext.DrawingFontSize;
            _labelTextPaint.Typeface = DrawingThemeContext.DefaultTextTypeface;

            bool readyExtended = _extended != null && !_dragging && _cachedP1 == Points[0].ToAnchor() && _cachedP2 == Points[1].ToAnchor();
            // The incompatibility banner is static and does not depend on a Ready statistics result.
            // D-3 = A: HorizontalPriceProfile requires DataMode == Price (no unit-mismatched price-axis plot)
            if (DisplayStyle == DistributionDisplayStyle.HorizontalPriceProfile && DataMode != DistributionDataMode.Price)
            {
                DrawSummaryStrip(
                    canvas,
                    left,
                    right,
                    clip,
                    banner: true,
                    includeStats: readyExtended && ShowStatsLabel,
                    includeTruncWarning: readyExtended && _extended!.Window.IsTruncated);

                if (IsSelected)
                {
                    DrawHandles(canvas, p1, p2);
                }
                return;
            }

            if (IsExtended && !readyExtended)
            {
                if (IsSelected) DrawHandles(canvas, p1, p2);
                return;
            }

            float labelBottomY = clip.Top + PlotTopLabelMarginPx;
            bool includeTrunc = readyExtended && _extended!.Window.IsTruncated;
            bool showSummary = (ShowStatsLabel && _summaryEntries.Length > 0) || includeTrunc;
            if (showSummary)
            {
                labelBottomY = DrawSummaryStrip(
                    canvas,
                    left,
                    right,
                    clip,
                    banner: false,
                    includeStats: ShowStatsLabel,
                    includeTruncWarning: includeTrunc);
            }

            bool reserveTopInsidePlot = showSummary && !_summaryRect.IsEmpty && _statsPlacement == RangeStatsBoxPlacement.InsideTop;
            float insideTopReserve = reserveTopInsidePlot ? labelBottomY : (clip.Top + PlotTopLabelMarginPx);

            DistributionRangeResult res = _cachedResult;
            if ((readyExtended ? width > 0 : width >= 2f) && res.Bins.Count > 0 && res.MinValue.HasValue && res.MaxValue.HasValue && res.MaxValue.Value > res.MinValue.Value)
            {
                byte barAlpha = (byte)Math.Clamp((int)(255.0 * Math.Clamp(BarOpacity, 0.0, 1.0)), 0, 255);
                _barFillPaint.Color = new SKColor(BarColor.R, BarColor.G, BarColor.B, barAlpha);
                _barStrokePaint.Color = new SKColor(BarColor.R, BarColor.G, BarColor.B, (byte)Math.Min(255, barAlpha + 45));
                _kdeCurvePaint.Color = ToSkColor(KdeColor);
                _refCurvePaint.Color = ToSkColor(ReferenceCurveColor);

                if (DisplayStyle == DistributionDisplayStyle.HorizontalPriceProfile)
                {
                    float profileClipTop = reserveTopInsidePlot
                        ? MathF.Max(clip.Top, insideTopReserve + PlotTopLabelMarginPx)
                        : clip.Top;
                    RenderHorizontalPriceProfile(canvas, transform, res, clip, profileClipTop, left, right, width);
                }
                else
                {
                    // D-5 = A: Narrow-viewport guard preventing histogram/curve overlap with label box.
                    // Reserve AxisStripHeightPx below plotBottom before clipping so X-axis ticks and reference labels never clip or overlap bars.
                    float rawPlotBottom = clip.Bottom - PlotBottomPaddingPx;
                    float plotMinTop = reserveTopInsidePlot ? (insideTopReserve + PlotTopLabelMarginPx) : (clip.Top + PlotTopLabelMarginPx);
                    bool drawAxisStrip = width >= 80f && (rawPlotBottom - plotMinTop) >= (MinPlotHeightPx + AxisStripHeightPx);
                    float plotBottom = drawAxisStrip ? (rawPlotBottom - AxisStripHeightPx) : rawPlotBottom;
                    float desiredHeight = clip.Height * (float)Math.Clamp(PlotHeightRatio, MinPlotHeightRatio, MaxPlotHeightRatio);
                    float plotTop = MathF.Max(plotMinTop, plotBottom - desiredHeight);
                    float availHeight = plotBottom - plotTop;

                    if (availHeight >= MinPlotHeightPx)
                    {
                        RenderVerticalDistribution(canvas, res, left, right, width, plotTop, plotBottom, rawPlotBottom, insideTopReserve, availHeight, drawAxisStrip);
                    }
                }
            }

            if (IsSelected)
            {
                DrawHandles(canvas, p1, p2);
            }
        }
    }

    private void RenderVerticalDistribution(
        SKCanvas canvas,
        DistributionRangeResult res,
        float left,
        float right,
        float width,
        float plotTop,
        float plotBottom,
        float rawPlotBottom,
        float labelBottomY,
        float availHeight,
        bool drawAxisStrip)
    {
        bool drawCurves = DisplayStyle == DistributionDisplayStyle.HistogramWithCurve;
        double maxDensity = FindMaxDensity(res, drawCurves && IncludeKde, drawCurves);
        if (maxDensity <= 0.0 || !double.IsFinite(maxDensity))
        {
            return;
        }

        double minVal = (double)res.MinValue!.Value;
        double spanVal = (double)res.MaxValue!.Value - minVal;
        if (spanVal <= 0.0) return;

        float? drawnRefX = null;
        string? refLabel = null;

        canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(left, plotTop, right, plotBottom));

            for (int i = 0; i < res.Bins.Count; i++)
            {
                DistributionBin bin = res.Bins[i];
                float bx1 = left + (float)(((double)bin.LowerBound - minVal) / spanVal) * width;
                float bx2 = left + (float)(((double)bin.UpperBound - minVal) / spanVal) * width;
                float barH = (float)((double)bin.Density / maxDensity) * availHeight;
                float top = MathF.Max(plotTop, plotBottom - barH);
                if (bx2 > bx1 && barH > 0f)
                {
                    var rect = new SKRect(bx1, top, bx2, plotBottom);
                    canvas.DrawRect(rect, _barFillPaint);
                    canvas.DrawRect(rect, _barStrokePaint);
                }
            }

            if (_extended is { } e)
            {
                if ((_overlayFlags & DistributionOverlayFlags.RobustLocations) != 0)
                    for (int i = DistributionStatisticIndex.TrimmedMean; i <= DistributionStatisticIndex.BiweightLocation; i++) DrawMark(canvas, e.Cells[i].Value, minVal, spanVal, left, width, plotTop, plotBottom, _robustDash, new SKColor(38, 166, 154, 210), false);
                if ((_overlayFlags & DistributionOverlayFlags.TailLines) != 0 && DataMode != DistributionDataMode.Price)
                    for (int i = DistributionStatisticIndex.EmpiricalVar; i <= DistributionStatisticIndex.CornishFisherVar; i++) DrawMark(canvas, -e.Cells[i].Value, minVal, spanVal, left, width, plotTop, plotBottom, _tailDash, new SKColor(239, 83, 80, 220), false);
                if ((_overlayFlags & DistributionOverlayFlags.ZScoreMarker) != 0 && e.Cells[DistributionStatisticIndex.LastZScore].Value.HasValue)
                    DrawMark(canvas, e.LastObservation, minVal, spanVal, left, width, plotTop, plotBottom, null, DrawingThemeContext.MainTextSkColor.WithAlpha(200), true);
            }

            if (_referenceLineMode != DistributionReferenceLineMode.None)
            {
                double vRef = _referenceLineMode == DistributionReferenceLineMode.Zero
                    ? 0.0
                    : (res.Mean.HasValue ? (double)res.Mean.Value : double.NaN);
                refLabel = _referenceLineMode == DistributionReferenceLineMode.Zero ? "0" : "Mean";
                if (double.IsFinite(vRef) && vRef > minVal && vRef < maxVal(res))
                {
                    float rx = left + (float)((vRef - minVal) / spanVal) * width;
                    if (rx > left + 2f && rx < right - 2f)
                    {
                        _refLinePaint.Color = DrawingThemeContext.GetDistributionReferenceLineColor();
                        canvas.DrawLine(rx, plotTop, rx, plotBottom, _refLinePaint);
                        drawnRefX = rx;
                    }
                }
            }

            if (drawCurves)
            {
                if (IncludeKde && res.KdeCurve.Count > 1)
                {
                    BuildVerticalCurvePath(_kdePath, res.KdeCurve, minVal, spanVal, maxDensity, left, width, plotTop, plotBottom, availHeight);
                    canvas.DrawPath(_kdePath, _kdeCurvePaint);
                }

                if (res.ReferenceStatus == ReferenceFitStatus.Fitted && res.ReferenceCurve.Count > 1)
                {
                    BuildVerticalCurvePath(_refPath, res.ReferenceCurve, minVal, spanVal, maxDensity, left, width, plotTop, plotBottom, availHeight);
                    canvas.DrawPath(_refPath, _refCurvePaint);
                }
            }

            if (_extended is { Ecdf.Count: > 1 } extended && (_overlayFlags & DistributionOverlayFlags.CdfCurve) != 0)
            {
                _markPaint.Style = SKPaintStyle.Stroke;
                _markPaint.Color = new SKColor(171, 71, 188); _markPaint.StrokeWidth = 1.5f; _markPaint.PathEffect = _ecdfDash;
                BuildVerticalCurvePath(_ecdfPath, extended.Ecdf, minVal, spanVal, 1d, left, width, plotTop, plotBottom, availHeight);
                canvas.DrawPath(_ecdfPath, _markPaint);
                var align = _labelTextPaint.TextAlign;
                _labelTextPaint.TextAlign = SKTextAlign.Right;
                try { canvas.DrawText("1.0", right, plotTop + 10f, _labelTextPaint); canvas.DrawText("0.0", right, plotBottom - 2f, _labelTextPaint); }
                finally { _labelTextPaint.TextAlign = align; }
            }
        }
        finally { canvas.Restore(); }

        // Render X-axis scale ticks and reference-line label strictly outside the plot ClipRect.
        float axisTextSize = MathF.Max(8f, _labelTextPaint.TextSize * 0.85f);
        _axisLabelPaint.TextSize = axisTextSize;
        _axisLabelPaint.Typeface = _labelTextPaint.Typeface;
        _axisLabelPaint.Color = DrawingThemeContext.TextColor.WithAlpha(185);

        if (drawAxisStrip)
        {
            float axisBaselineY = rawPlotBottom - 2f;
            float minLabelRight = left;
            float maxLabelLeft = right;
            if (!string.IsNullOrEmpty(_cachedMinXText))
            {
                _axisLabelPaint.TextAlign = SKTextAlign.Left;
                canvas.DrawText(_cachedMinXText, left + 2f, axisBaselineY, _axisLabelPaint);
                minLabelRight = left + 2f + _axisLabelPaint.MeasureText(_cachedMinXText);
            }
            if (!string.IsNullOrEmpty(_cachedMaxXText))
            {
                _axisLabelPaint.TextAlign = SKTextAlign.Right;
                canvas.DrawText(_cachedMaxXText, right - 2f, axisBaselineY, _axisLabelPaint);
                maxLabelLeft = right - 2f - _axisLabelPaint.MeasureText(_cachedMaxXText);
            }
            if (drawnRefX is float rx && !string.IsNullOrEmpty(refLabel))
            {
                float halfW = _axisLabelPaint.MeasureText(refLabel) * 0.5f;
                float labelCenter = Math.Clamp(rx, left + 2f + halfW, right - 2f - halfW);
                if (labelCenter - halfW > minLabelRight + 4f && labelCenter + halfW < maxLabelLeft - 4f)
                {
                    _axisLabelPaint.TextAlign = SKTextAlign.Center;
                    canvas.DrawText(refLabel, labelCenter, axisBaselineY, _axisLabelPaint);
                }
            }
        }
        else if (drawnRefX is float rx && !string.IsNullOrEmpty(refLabel) && (plotTop - axisTextSize >= labelBottomY + 2f))
        {
            float halfW = _axisLabelPaint.MeasureText(refLabel) * 0.5f;
            float labelCenter = Math.Clamp(rx, left + 2f + halfW, right - 2f - halfW);
            _axisLabelPaint.TextAlign = SKTextAlign.Center;
            canvas.DrawText(refLabel, labelCenter, plotTop - 2f, _axisLabelPaint);
        }

        static double maxVal(DistributionRangeResult r) => (double)r.MaxValue!.Value;
    }

    private void DrawMark(SKCanvas canvas, decimal? value, double min, double span, float left, float width, float top, float bottom,
        SKPathEffect? dash, SKColor color, bool marker)
    {
        if (value is not { } v) return;
        double u = ((double)v - min) / span;
        if (u < 0 || u > 1) return;
        float x = left + (float)u * width;
        _markPaint.Style = SKPaintStyle.Stroke; _markPaint.PathEffect = dash; _markPaint.Color = color; _markPaint.StrokeWidth = marker ? 1.5f : 1.25f;
        canvas.DrawLine(x, top, x, bottom, _markPaint);
        if (marker) { _markPaint.Style = SKPaintStyle.Fill; canvas.DrawCircle(x, top + 2f, 3f, _markPaint); }
    }

    private float DrawSummaryStrip(SKCanvas canvas, float left, float right, SKRect clip, bool banner, bool includeStats, bool includeTruncWarning)
    {
        if (right < clip.Left || left > clip.Right)
        {
            _summaryRect = default;
            return clip.Top + PlotTopLabelMarginPx;
        }

        float size = _labelTextPaint.TextSize;
        var typeface = DrawingThemeContext.DefaultTextTypeface;
        float rangeWidth = MathF.Max(0f, right - left);
        float twoPairBudgetWidth = _statsPlacement == RangeStatsBoxPlacement.InsideTop && rangeWidth >= WideRangeTwoPairMinWidthPx
            ? MathF.Floor(MathF.Max(0f, MathF.Min(rangeWidth, clip.Width - 2f * PlotTopLabelMarginPx)))
            : 0f;

        var style = (
            size,
            typeface,
            DrawingThemeContext.MainTextSkColor,
            DrawingThemeContext.TextColor,
            _linePaint.Color,
            DrawingThemeContext.ChartBackground,
            DrawingThemeContext.IsDark,
            IsSelected,
            includeStats,
            banner,
            includeTruncWarning,
            clip.Height,
            twoPairBudgetWidth,
            _statsPlacement,
            _statsFontColorArgb,
            _statsBackgroundColorArgb,
            _summaryRevision,
            _metricLayoutRevision);

        if (_labelPicture == null || !_labelStyle.Equals(style))
        {
            _labelPicture?.Dispose();
            _labelPicture = null;
            _pairLayoutRows.Clear();

            float pad = ChartConstants.DefaultPriceLabelPadding;
            float topPad = pad + AccentStripeHeight;
            float h = size * 1.35f;
            float maxSummaryHeight = clip.Height > 0f ? MathF.Max(h * 2f + topPad + pad, clip.Height * MaxSummaryHeightRatio) : float.MaxValue;
            int capacity = h > 0f ? Math.Max(1, (int)MathF.Floor((maxSummaryHeight - topPad - pad) / h)) : 1;

            float maxFullWidth = 0f;
            if (includeStats && _summaryEntries.Length > 0)
            {
                _pairLayoutRows.Add(new PairLayoutRow(false, _summaryEntries[0], default, false));
                maxFullWidth = MathF.Max(maxFullWidth, _labelTextPaint.MeasureText(_summaryEntries[0].LeftText));
            }
            if (includeTruncWarning && _extended != null)
            {
                var truncEntry = new SummaryEntry(SummaryEntryKind.TruncatedWarning, DistributionRangeValues.TruncationText(_extended.Window), string.Empty, MetricDisplaySeverity.Caution);
                _pairLayoutRows.Add(new PairLayoutRow(false, truncEntry, default, false));
                maxFullWidth = MathF.Max(maxFullWidth, _labelTextPaint.MeasureText(truncEntry.LeftText));
            }

            bool useTwoPairs = false;
            float pairColW = 0f;
            float maxSingleLeftCol = 0f;
            float maxSingleRightCol = 0f;

            if (banner)
            {
                var bannerEntry = new SummaryEntry(SummaryEntryKind.Banner, IncompatibleModeLines[0], string.Empty, MetricDisplaySeverity.Neutral);
                _pairLayoutRows.Add(new PairLayoutRow(false, bannerEntry, default, false));
                maxFullWidth = MathF.Max(maxFullWidth, _labelTextPaint.MeasureText(bannerEntry.LeftText));
            }
            else if (includeStats && _summaryEntries.Length > 1)
            {
                float maxAllowedPairW = twoPairBudgetWidth > 0f
                    ? (twoPairBudgetWidth - 2f * pad - SummaryPairGapPx) * 0.5f
                    : 0f;

                int consecutivePairCount = 0;
                bool hasPrevEligible = false;
                if (maxAllowedPairW > 0f)
                {
                    for (int i = 1; i < _summaryEntries.Length; i++)
                    {
                        ref readonly var entry = ref _summaryEntries[i];
                        float pw = _labelTextPaint.MeasureText(entry.LeftText) + SummaryColumnGapPx + _summaryValuePaint.MeasureText(entry.RightText);
                        if (pw <= maxAllowedPairW)
                        {
                            if (hasPrevEligible)
                            {
                                consecutivePairCount++;
                                hasPrevEligible = false;
                            }
                            else
                            {
                                hasPrevEligible = true;
                            }
                        }
                        else
                        {
                            hasPrevEligible = false;
                        }
                    }
                }

                useTwoPairs = consecutivePairCount >= 1;
                SummaryEntry pending = default;
                bool hasPending = false;

                for (int i = 1; i < _summaryEntries.Length; i++)
                {
                    ref readonly var entry = ref _summaryEntries[i];
                    float lw = _labelTextPaint.MeasureText(entry.LeftText);
                    float rw = _summaryValuePaint.MeasureText(entry.RightText);
                    float pw = lw + SummaryColumnGapPx + rw;

                    if (useTwoPairs && pw <= maxAllowedPairW)
                    {
                        pairColW = MathF.Max(pairColW, pw);
                        if (hasPending)
                        {
                            _pairLayoutRows.Add(new PairLayoutRow(true, pending, entry, false));
                            hasPending = false;
                        }
                        else
                        {
                            pending = entry;
                            hasPending = true;
                        }
                    }
                    else
                    {
                        if (hasPending)
                        {
                            _pairLayoutRows.Add(new PairLayoutRow(false, pending, default, LeftHalfOnly: true));
                            hasPending = false;
                        }
                        _pairLayoutRows.Add(new PairLayoutRow(false, entry, default, LeftHalfOnly: false));
                        maxSingleLeftCol = MathF.Max(maxSingleLeftCol, lw);
                        maxSingleRightCol = MathF.Max(maxSingleRightCol, rw);
                    }
                }

                if (hasPending)
                {
                    _pairLayoutRows.Add(new PairLayoutRow(false, pending, default, LeftHalfOnly: true));
                }
            }

            int totalRows = _pairLayoutRows.Count;
            int visibleRows = Math.Min(capacity, totalRows);
            if (visibleRows < 1)
            {
                _labelSize = SKSize.Empty;
                _summaryRect = default;
                return clip.Top + PlotTopLabelMarginPx;
            }

            if (totalRows > visibleRows)
            {
                int rem = Math.Min(totalRows - visibleRows + 1, MaxOverflowLabel + 1);
                maxFullWidth = MathF.Max(maxFullWidth, _labelTextPaint.MeasureText(OverflowLabels[rem]));
            }

            float pairedTableW = useTwoPairs ? (2f * pairColW + SummaryPairGapPx) : 0f;
            float singleTableW = maxSingleRightCol > 0f ? maxSingleLeftCol + SummaryColumnGapPx + maxSingleRightCol : maxSingleLeftCol;
            float contentW = MathF.Max(maxFullWidth, MathF.Max(pairedTableW, singleTableW));
            _labelSize = new SKSize(contentW + 2f * pad, h * visibleRows + topPad + pad);

            using var recorder = new SKPictureRecorder();
            var bounds = new SKRect(0, 0, _labelSize.Width, _labelSize.Height);
            var recording = recorder.BeginRecording(bounds);

            SKColor bgColor = DrawingThemeContext.GetCardBackgroundColor(_statsBackgroundColorArgb, SummarySurfaceAlpha);
            SKColor neutralFontColor = DrawingThemeContext.ResolveCardLabelColor(_statsFontColorArgb, bgColor, _statsBackgroundColorArgb.HasValue);
            SKColor bannerFontColor = DrawingThemeContext.ResolveCardNeutralValueColor(_statsFontColorArgb, bgColor, _statsBackgroundColorArgb.HasValue);

            _labelBgPaint.Color = bgColor;
            recording.DrawRoundRect(bounds, 3f, 3f, _labelBgPaint);

            // Borderless by default to eliminate frame-within-frame; show outer border only when selected.
            if (IsSelected)
            {
                _labelBorderPaint.Color = _linePaint.Color;
                _labelBorderPaint.StrokeWidth = 1.5f;
                recording.DrawRoundRect(bounds, 3f, 3f, _labelBorderPaint);
            }

            // Top 2px accent stripe matches RangeRegimeDiagnosticCard visual language.
            recording.Save();
            recording.ClipRect(new SKRect(0, 0, _labelSize.Width, AccentStripeHeight));
            _summaryAccentPaint.Color = _linePaint.Color;
            recording.DrawRoundRect(bounds, 3f, 3f, _summaryAccentPaint);
            recording.Restore();

            float innerLeft = pad;
            float innerRight = _labelSize.Width - pad;
            _summaryDividerPaint.Color = DrawingThemeContext.GetCardHairlineColor(48);

            _summaryValuePaint.TextSize = size;
            _summaryValuePaint.Typeface = typeface;

            void DrawMetricItem(SummaryEntry entry, float colLeft, float colRight, float baselineY)
            {
                _labelTextPaint.Color = neutralFontColor;
                recording.DrawText(entry.LeftText, colLeft, baselineY, _labelTextPaint);
                _summaryValuePaint.Color = DrawingThemeContext.GetMetricSeverityTextColor(entry.Severity, bgColor, _statsFontColorArgb, _statsBackgroundColorArgb.HasValue);
                recording.DrawText(entry.RightText, colRight, baselineY, _summaryValuePaint);
            }

            for (int rowIdx = 0; rowIdx < visibleRows; rowIdx++)
            {
                float baselineY = topPad + size + rowIdx * h;
                if (rowIdx == visibleRows - 1 && totalRows > visibleRows)
                {
                    int rem = Math.Min(totalRows - visibleRows + 1, MaxOverflowLabel + 1);
                    _labelTextPaint.Color = neutralFontColor;
                    recording.DrawText(OverflowLabels[rem], innerLeft, baselineY, _labelTextPaint);
                    break;
                }

                var row = _pairLayoutRows[rowIdx];
                if (row.IsTwoPair)
                {
                    DrawMetricItem(row.First, innerLeft, innerLeft + pairColW, baselineY);
                    float pair2Left = innerLeft + pairColW + SummaryPairGapPx;
                    DrawMetricItem(row.Second, pair2Left, pair2Left + pairColW, baselineY);
                    continue;
                }

                switch (row.First.Kind)
                {
                    case SummaryEntryKind.Header:
                        _labelTextPaint.Color = neutralFontColor;
                        recording.DrawText(row.First.LeftText, innerLeft, baselineY, _labelTextPaint);
                        if (visibleRows > 1)
                        {
                            float divY = topPad + (rowIdx + 1) * h - (h - size) * 0.35f;
                            recording.DrawLine(innerLeft, divY, innerRight, divY, _summaryDividerPaint);
                        }
                        break;
                    case SummaryEntryKind.TruncatedWarning:
                        _labelTextPaint.Color = new SKColor(230, 159, 0);
                        recording.DrawText(row.First.LeftText, innerLeft, baselineY, _labelTextPaint);
                        break;
                    case SummaryEntryKind.Banner:
                        _labelTextPaint.Color = bannerFontColor;
                        recording.DrawText(row.First.LeftText, innerLeft, baselineY, _labelTextPaint);
                        break;
                    case SummaryEntryKind.Metric:
                        float colRight = row.LeftHalfOnly ? innerLeft + pairColW : innerRight;
                        DrawMetricItem(row.First, innerLeft, colRight, baselineY);
                        break;
                }
            }

            _labelPicture = recorder.EndRecording();
            _labelStyle = style;
        }

        if (_labelSize.IsEmpty || _labelPicture == null)
        {
            _summaryRect = default;
            return clip.Top + PlotTopLabelMarginPx;
        }

        if (!RangeStatsBoxLayout.TryComputeBoxRect(
                _statsPlacement,
                centerInside: true,
                clip,
                left,
                right,
                _labelSize.Width,
                _labelSize.Height,
                PlotTopLabelMarginPx,
                out _summaryRect))
        {
            return clip.Top + PlotTopLabelMarginPx;
        }

        canvas.Save();
        try
        {
            canvas.ClipRect(clip);
            canvas.Translate(_summaryRect.Left, _summaryRect.Top);
            canvas.DrawPicture(_labelPicture);
        }
        finally { canvas.Restore(); }
        return _summaryRect.Bottom;
    }

    private void RenderHorizontalPriceProfile(
        SKCanvas canvas,
        ICoordinateTransform transform,
        DistributionRangeResult res,
        SKRect clip,
        float profileClipTop,
        float left,
        float right,
        float width)
    {
        if (clip.Bottom <= profileClipTop)
        {
            return;
        }

        bool drawRef = res.ReferenceStatus == ReferenceFitStatus.Fitted && res.ReferenceCurve.Count > 1;
        double maxDensity = FindMaxDensity(res, includeKde: false, includeReference: drawRef);
        if (maxDensity <= 0.0 || !double.IsFinite(maxDensity))
        {
            return;
        }

        canvas.Save();
        try
        {
        canvas.ClipRect(new SKRect(left, profileClipTop, right, clip.Bottom));

        for (int i = 0; i < res.Bins.Count; i++)
        {
            DistributionBin bin = res.Bins[i];
            float y1 = (float)transform.GetYFromPrice(bin.UpperBound);
            float y2 = (float)transform.GetYFromPrice(bin.LowerBound);
            float barW = MathF.Min(width, (float)((double)bin.Density / maxDensity) * width);
            if (barW <= 0f) continue;

            float top = MathF.Min(y1, y2);
            float bottom = MathF.Max(y1, y2);
            SKRect rect = RightToLeft
                ? new SKRect(right - barW, top, right, bottom)
                : new SKRect(left, top, left + barW, bottom);

            canvas.DrawRect(rect, _barFillPaint);
            canvas.DrawRect(rect, _barStrokePaint);
        }

        if (drawRef)
        {
            _refPath.Reset();
            for (int i = 0; i < res.ReferenceCurve.Count; i++)
            {
                DistributionCurvePoint pt = res.ReferenceCurve[i];
                float pxLen = MathF.Min(width, (float)((double)pt.Density / maxDensity) * width);
                float px = RightToLeft ? (right - pxLen) : (left + pxLen);
                float py = (float)transform.GetYFromPrice(pt.X);
                if (i == 0) _refPath.MoveTo(px, py);
                else _refPath.LineTo(px, py);
            }
            canvas.DrawPath(_refPath, _refCurvePaint);
        }

        }
        finally { canvas.Restore(); }
    }

    private static double FindMaxDensity(DistributionRangeResult res, bool includeKde, bool includeReference)
    {
        double maxDensity = 0.0;
        for (int i = 0; i < res.Bins.Count; i++)
        {
            double d = (double)res.Bins[i].Density;
            if (d > maxDensity) maxDensity = d;
        }

        if (includeKde)
        {
            for (int i = 0; i < res.KdeCurve.Count; i++)
            {
                double d = (double)res.KdeCurve[i].Density;
                if (d > maxDensity) maxDensity = d;
            }
        }

        if (includeReference && res.ReferenceStatus == ReferenceFitStatus.Fitted)
        {
            for (int i = 0; i < res.ReferenceCurve.Count; i++)
            {
                double d = (double)res.ReferenceCurve[i].Density;
                if (d > maxDensity) maxDensity = d;
            }
        }

        return maxDensity;
    }

    private static void BuildVerticalCurvePath(
        SKPath path,
        IReadOnlyList<DistributionCurvePoint> points,
        double minVal,
        double spanVal,
        double maxDensity,
        float left,
        float width,
        float plotTop,
        float plotBottom,
        float availHeight)
    {
        path.Reset();
        for (int i = 0; i < points.Count; i++)
        {
            DistributionCurvePoint pt = points[i];
            float px = left + (float)(((double)pt.X - minVal) / spanVal) * width;
            float py = MathF.Max(plotTop, plotBottom - (float)((double)pt.Density / maxDensity) * availHeight);
            if (i == 0) path.MoveTo(px, py);
            else path.LineTo(px, py);
        }
    }

    private void DrawHandles(SKCanvas canvas, global::Avalonia.Point p1, global::Avalonia.Point p2)
    {
        SelectionHandleRenderer.Draw(
            canvas,
            p1,
            AnchorPointIndex == 0 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null,
            radius: ChartConstants.SelectedHandleRadius);
        SelectionHandleRenderer.Draw(
            canvas,
            p2,
            AnchorPointIndex == 1 ? DrawingThemeContext.AnchorPointColor : (SKColor?)null,
            radius: ChartConstants.SelectedHandleRadius);
    }

    public bool HitTest(
        global::Avalonia.Point screenPoint,
        ICoordinateTransform transform,
        double tolerance = ChartConstants.DefaultHitTestTolerance)
    {
        if (_gate.IsDisposed || !IsVisible || transform == null || Points.Count < 2)
        {
            return false;
        }

        if (!_summaryRect.IsEmpty
            && screenPoint.X >= _summaryRect.Left - tolerance
            && screenPoint.X <= _summaryRect.Right + tolerance
            && screenPoint.Y >= _summaryRect.Top - tolerance
            && screenPoint.Y <= _summaryRect.Bottom + tolerance)
        {
            return true;
        }

        double x1 = transform.ChartToScreen(Points[0]).X;
        double x2 = transform.ChartToScreen(Points[1]).X;
        double minX = Math.Min(x1, x2);
        double maxX = Math.Max(x1, x2);

        if (screenPoint.X < minX - tolerance || screenPoint.X > maxX + tolerance)
        {
            return false;
        }

        if (transform.ScreenRect.Height > 0)
        {
            return screenPoint.Y >= transform.ScreenRect.Top - tolerance
                && screenPoint.Y <= transform.ScreenRect.Bottom + tolerance;
        }

        return true;
    }

    public void Translate(TimeSpan timeDelta, decimal priceDelta)
    {
        for (int i = 0; i < Points.Count; i++)
        {
            Points[i] = new ChartPoint(Points[i].Time.Add(timeDelta), Points[i].Price);
        }
    }

    public void TranslateBars(int deltaBars, IReadOnlyList<CoreCandleData> candles)
    {
        if (Points.Count < 2 || candles == null || candles.Count == 0 || deltaBars == 0) return;

        int idx0 = FindNearestBarIndex(Points[0].Time, candles);
        int idx1 = FindNearestBarIndex(Points[1].Time, candles);
        if (idx0 < 0 || idx1 < 0) return;

        int minIdx = Math.Min(idx0, idx1);
        int maxIdx = Math.Max(idx0, idx1);

        int clampedDelta = Math.Clamp(deltaBars, -minIdx, candles.Count - 1 - maxIdx);
        if (clampedDelta == 0) return;

        Points[0] = new ChartPoint(candles[idx0 + clampedDelta].Timestamp, Points[0].Price);
        Points[1] = new ChartPoint(candles[idx1 + clampedDelta].Timestamp, Points[1].Price);
    }

    public static int FindNearestBarIndex(DateTime time, IReadOnlyList<CoreCandleData> candles)
    {
        if (candles == null || candles.Count == 0) return -1;
        int low = 0;
        int high = candles.Count - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) >> 1);
            int cmp = candles[mid].Timestamp.CompareTo(time);
            if (cmp == 0) return mid;
            if (cmp < 0) low = mid + 1;
            else high = mid - 1;
        }
        if (low >= candles.Count) return candles.Count - 1;
        if (high < 0) return 0;
        long diffLow = Math.Abs((candles[low].Timestamp - time).Ticks);
        long diffHigh = Math.Abs((candles[high].Timestamp - time).Ticks);
        return diffHigh <= diffLow ? high : low;
    }

    public IReadOnlyList<DrawingCalculatedValue> GetCalculatedValues(DateTime timestamp, decimal? currentPrice = null)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed || Points.Count < 2)
            {
                return Array.Empty<DrawingCalculatedValue>();
            }

            DrawingAnchor p1 = Points[0].ToAnchor();
            DrawingAnchor p2 = Points[1].ToAnchor();
            var color = new IndicatorColor(Color.A, Color.R, Color.G, Color.B);
            DistributionRangeParameters parameters = BuildParameters();

            if (parameters.IsExtended)
            {
                if (_dragging || _extended is null || !_hasCalculated || p1 != _cachedP1 || p2 != _cachedP2 || !Equals(parameters, _cachedParameters))
                    return Array.Empty<DrawingCalculatedValue>();
                if (color != _cachedColor)
                {
                    _cachedValues = DistributionRangeValues.FromResult(_extended, parameters, color);
                    _cachedColor = color;
                }
                return _cachedValues;
            }
            if (!_hasCalculated
                || p1 != _cachedP1
                || p2 != _cachedP2
                || color != _cachedColor
                || !Equals(parameters, _cachedParameters))
            {
                if (_lastCandles == null)
                {
                    return Array.Empty<DrawingCalculatedValue>();
                }

                RecomputeWithCandleListLocked(_lastCandles);
            }

            return _cachedValues;
        }
    }

    private void RecomputeWithCandleListLocked(IReadOnlyList<CoreCandleData> candleList, int? maxExecutionOps = null)
    {
        DistributionRangeParameters parameters = BuildParameters();
        var indColor = new IndicatorColor(Color.A, Color.R, Color.G, Color.B);
        DrawingAnchor p1 = Points[0].ToAnchor();
        DrawingAnchor p2 = Points[1].ToAnchor();

        if (parameters.IsExtended)
        {
            ComputeExtended(candleList, p1.Time, p2.Time, parameters, indColor, maxExecutionOps);
            return;
        }
        _rangeBars = CountBarsInRange(candleList, p1.Time, p2.Time);
        DistributionRangeResult result = DistributionRangeCalculator.Calculate(candleList, p1.Time, p2.Time, parameters);

        _cachedResult = result;
        _cachedParameters = parameters;
        _cachedP1 = p1;
        _cachedP2 = p2;
        _cachedColor = indColor;
        _hasCalculated = true;
        _cachedValues = DistributionRangeValues.FromResult(result, parameters, indColor);
        RebuildSummaryEntriesLocked(result, parameters);
    }

    private void ComputeExtended(IReadOnlyList<CoreCandleData> candles, DateTime a, DateTime b, DistributionRangeParameters p, IndicatorColor color, int? maxExecutionOps = null)
    {
        try
        {
            var window = StatisticalRangeWindow.Resolve(candles, a, b);
            _rangeBars = window.RequestedBars;
            if (window.Count == 0) { ClearExtended(); return; }
            bool equal = _snapshot != null && _snapshotBudget == maxExecutionOps && _snapshot.Length == window.Count && _extended?.Window.RequestedBars == window.RequestedBars
                && _cachedP1 == Points[0].ToAnchor() && _cachedP2 == Points[1].ToAnchor() && Equals(p, _cachedParameters);
            for (int i = 0; equal && i < window.Count; i++) equal = _snapshot![i] == window[i] && _snapshot[i].Timestamp.Kind == window[i].Timestamp.Kind;
            if (!equal)
            {
                ClearExtended();
                var ext = DistributionRangeExtendedCalculator.CalculateExtended(candles, a, b, p, operationLimit: maxExecutionOps);
                _snapshot = new CoreCandleData[window.Count];
                for (int i = 0; i < window.Count; i++) _snapshot[i] = window[i];
                _extended = ext;
                _snapshotBudget = maxExecutionOps;
                _cachedResult = ext.DisplayResult();
                _cachedP1 = Points[0].ToAnchor(); _cachedP2 = Points[1].ToAnchor(); _cachedParameters = p;
                RebuildSummaryEntriesLocked(_cachedResult, p);
            }
            if (!equal || color != _cachedColor)
                _cachedValues = DistributionRangeValues.FromResult(_extended!, p, color);
            _cachedColor = color;
            _hasCalculated = true;
        }
        catch { ClearExtended(); throw; }
    }

    private DistributionRangeParameters BuildParameters() => GetParameters().Normalize();

    internal DistributionRangeParameters GetParameters() => new DistributionRangeParameters
    {
        DataMode = DataMode,
        PriceSource = PriceSource,
        BinningRule = BinningRule,
        FixedBinCount = FixedBinCount,
        ReferenceDistribution = ReferenceDistribution,
        OverrideStudentTDegreesOfFreedom = OverrideStudentTDegreesOfFreedom,
        StudentTDegreesOfFreedom = StudentTDegreesOfFreedom,
        GevShapeParameter = GevShapeParameter,
        BandwidthMultiplier = BandwidthMultiplier,
        OverlayFlags = OverlayFlags, ShowExtendedStatistics = ShowExtendedStatistics, TrimFraction = TrimFraction, TailConfidence = TailConfidence,
        IncludeKde = IncludeKde
    };

    internal void ApplySettings(
        DistributionRangeParameters parameters,
        bool showStatsLabel,
        int? targetRangeBars = null,
        DistributionReferenceLineMode? referenceLineMode = null,
        IReadOnlyList<MetricLayoutItemRecord>? metricLayout = null,
        RangeStatsBoxPlacement? statsPlacement = null,
        uint? statsFontColorArgb = null,
        uint? statsBackgroundColorArgb = null,
        bool applyStatsStyle = false)
    {
        lock (_gate.SyncRoot)
        {
            if (_gate.IsDisposed) return;
            var previous = GetParameters();
            bool rangeChanged = targetRangeBars.HasValue && targetRangeBars.Value != RangeBars;
            DistributionReferenceLineMode nextRefLine = referenceLineMode ?? _referenceLineMode;
            bool refLineChanged = Enum.IsDefined(nextRefLine) && nextRefLine != _referenceLineMode;
            RangeStatsBoxPlacement nextPlacement = statsPlacement.HasValue && Enum.IsDefined(statsPlacement.Value)
                ? statsPlacement.Value
                : _statsPlacement;
            bool styleChanged = nextPlacement != _statsPlacement
                || (applyStatsStyle && (_statsFontColorArgb != statsFontColorArgb || _statsBackgroundColorArgb != statsBackgroundColorArgb));
            bool layoutChanged = metricLayout != null && ApplyMetricLayoutLocked(metricLayout);
            bool statsChanged = previous != parameters || ShowStatsLabel != showStatsLabel || rangeChanged;
            if (!statsChanged && !refLineChanged && !layoutChanged && !styleChanged) return;

            _dataMode = parameters.DataMode; _priceSource = parameters.PriceSource;
            _binningRule = parameters.BinningRule; _fixedBinCount = parameters.FixedBinCount;
            _referenceDistribution = parameters.ReferenceDistribution;
            _overrideStudentTDegreesOfFreedom = parameters.OverrideStudentTDegreesOfFreedom;
            _studentTDegreesOfFreedom = parameters.StudentTDegreesOfFreedom;
            _gevShapeParameter = parameters.GevShapeParameter; _bandwidthMultiplier = parameters.BandwidthMultiplier;
            _includeKde = parameters.IncludeKde; _showExtendedStatistics = parameters.ShowExtendedStatistics;
            _overlayFlags = parameters.OverlayFlags & DistributionRangeParameters.OverlayMask;
            _trimFraction = Math.Clamp(parameters.TrimFraction, DistributionRangeParameters.MinTrimFraction, DistributionRangeParameters.MaxTrimFraction);
            _tailConfidence = Math.Clamp(parameters.TailConfidence, DistributionRangeParameters.MinTailConfidence, DistributionRangeParameters.MaxTailConfidence);
            ShowStatsLabel = showStatsLabel;
            if (styleChanged)
            {
                _statsPlacement = nextPlacement;
                if (applyStatsStyle)
                {
                    _statsFontColorArgb = statsFontColorArgb;
                    _statsBackgroundColorArgb = statsBackgroundColorArgb;
                }
                _labelPicture?.Dispose();
                _labelPicture = null;
                _framePicture?.Dispose();
                _framePicture = null;
            }
            if (refLineChanged)
            {
                _referenceLineMode = nextRefLine;
                _framePicture?.Dispose();
                _framePicture = null;
            }
            if (rangeChanged) RangeBars = targetRangeBars!.Value;
            if ((previous.IsExtended || IsExtended) && (previous != parameters || rangeChanged))
            {
                ClearExtended();
            }
            else if (_hasCalculated && statsChanged)
            {
                RebuildSummaryEntriesLocked(_cachedResult, parameters);
            }
        }
    }

    private void RebuildSummaryEntriesLocked(DistributionRangeResult result, DistributionRangeParameters parameters)
    {
        var list = new List<SummaryEntry>(22)
        {
            new(SummaryEntryKind.Header, DistributionRangeValues.FormatCanvasHeader(result, parameters, _rangeBars), string.Empty, MetricDisplaySeverity.Neutral)
        };

        var rows = DistributionRangeValues.BuildCanvasRows(result, _extended, parameters, _metricLayout);
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            list.Add(new(SummaryEntryKind.Metric, r.Label, r.ValueText, r.Severity));
        }

        _summaryEntries = list.ToArray();
        _summaryRevision++;
        _labelPicture?.Dispose();
        _labelPicture = null;

        if (result.MinValue.HasValue && result.MaxValue.HasValue && result.MaxValue.Value > result.MinValue.Value)
        {
            string axisFmt = parameters.DataMode == DistributionDataMode.Price ? "F2" : "F4";
            _cachedMinXText = result.MinValue.Value.ToString(axisFmt, DrawingValueFormat.Culture);
            _cachedMaxXText = result.MaxValue.Value.ToString(axisFmt, DrawingValueFormat.Culture);
        }
        else
        {
            _cachedMinXText = string.Empty;
            _cachedMaxXText = string.Empty;
        }
    }

    private static int CountBarsInRange(IReadOnlyList<CoreCandleData> candles, DateTime t1, DateTime t2)
    {
        if (candles.Count == 0) return 0;
        DateTime start = t1 <= t2 ? t1 : t2;
        DateTime end = t1 <= t2 ? t2 : t1;

        int lo = 0;
        int hi = candles.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (candles[mid].Timestamp < start) lo = mid + 1;
            else hi = mid;
        }
        int startIdx = lo;

        lo = 0;
        hi = candles.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (candles[mid].Timestamp <= end) lo = mid + 1;
            else hi = mid;
        }
        int endIdx = lo - 1;

        return endIdx >= startIdx ? (endIdx - startIdx + 1) : 0;
    }
}
