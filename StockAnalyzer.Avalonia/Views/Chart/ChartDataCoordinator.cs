using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Linq;
using Avalonia;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.MovingAverages;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Utilities;
using StockAnalyzer.Core.Models.Confluence;
using StockAnalyzer.Avalonia.Views.Chart.Renderers; // Added
using StockAnalyzer.Avalonia.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Views.Chart;

[Flags]
public enum ChartUpdateAction
{
    None = 0,
    Invalidate = 1 << 0,
    UpdateSnapshot = 1 << 1,
    RecalculateReverseWatch = 1 << 2,
    FullRefresh = Invalidate | UpdateSnapshot
}

/// <summary>
/// Coordinates chart data management, zoom/pan state, and snapshot creation.
/// Extracted from ChartBaseControl to separate data management responsibilities.
/// </summary>
public class ChartDataCoordinator
{
    /// <summary>
    /// Gets the coordinate transform used for charting.
    /// </summary>
    public ICoordinateTransform Transform { get; private set; }

    private readonly Microsoft.Extensions.Logging.ILogger<ChartDataCoordinator>? _logger;

    private readonly Core.Services.Analysis.IAnalysisPipelineService _analysisService;

    /// <summary>
    /// Triggered whenever the chart data snapshot is recalculated.
    /// Subscribers use this to sync with the latest data.
    /// </summary>
    public event Action? SnapshotUpdated;

    /// <param name="analysisService">
    /// Optional analysis service. When omitted the coordinator builds its own <c>AnalysisPipelineService(pythonService)</c> exactly as before; it is
    /// deliberately not the DI singleton, which also carries the source-indicator and dynamic-period services this coordinator never had.
    /// </param>
    public ChartDataCoordinator(IPythonService? pythonService = null, Microsoft.Extensions.Logging.ILogger<ChartDataCoordinator>? logger = null,
        Core.Services.Analysis.IAnalysisPipelineService? analysisService = null)
    {
        _logger = logger;
        // Initialize with default transform
        Transform = new GenericCoordinateTransform(
            ChartAxisMode.Time,
            1000, 500);

        // The injected service when one is given (tests); otherwise the coordinator's own default instance.
        _analysisService = analysisService ?? new Core.Services.Analysis.AnalysisPipelineService(pythonService);
    }
    #region Constants (moved to ChartTheme)

    // Layout constants are now centralized in ChartTheme class
    // Use ChartLayoutService.CreateLayout() for layout generation

    #endregion

    #region State

    private int _startIndex;
    private int _visibleCandleCount = 100;
    private int _convertedCandleCount; // Actual candle count for special chart types

    // Phase 1 Zero Allocation Fix: Reusable buffers for special charts
    private readonly List<CoreCandleData> _renkoBuffer = new();
    private readonly List<CoreCandleData> _heikinAshiBuffer = new();
    private const int InitialKagiBufferCapacity = 2000; // segments; the Kagi buffers grow beyond it
    private readonly List<CoreCandleData> _kagiBuffer = new(InitialKagiBufferCapacity);
    private readonly List<int> _kagiColumnMapBuffer = new(InitialKagiBufferCapacity);
    private readonly List<ElementDates> _kagiDatesBuffer = new(InitialKagiBufferCapacity); // parallel to _kagiBuffer
    private ImmutableArray<ElementDates> _kagiDatesShared; // the immutable copy the last Kagi snapshot holds
    private readonly List<CoreCandleData> _tlbBuffer = new();

    // Phase 5 Zero Allocation: Caching for index-based conversions
    private int _lastTlbLineCount = -1;
    private decimal _lastTlbMinMove = -1m;
    private TypedChartExportGeneration? _typedTlbGeneration;
    private int _lastSourceCandleCount = -1;
    private IReadOnlyList<CoreCandleData>? _lastTlbSourceCandles; // identity of the candles the Three Line Break blocks were built from (the count alone cannot tell a replaced series from the same one)
    private string? _lastSymbol = null;
    private string? _lastTimeFrame = null;
    private IReadOnlyDictionary<string, IIndicatorResult>? _lastAlignedResults = null;
    private IReadOnlyDictionary<string, IIndicatorResult>? _lastSourceIndicatorResults = null;

    // Viewport conversion caching for Renko
    private string? _lastRenkoSymbol;
    private string? _lastRenkoTimeFrame;
    private int _lastRenkoSourceCandleCount = -1;
    private decimal _lastRenkoBrickSize = -1m;
    private int _lastRenkoRoundingMode = -1;
    private StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? _lastRenkoDataAdapter;
    private int _lastRenkoAdapterCount = -1;
    private bool _lastRenkoShowMultiWave;
    private bool _lastRenkoShowGhost;
    private IReadOnlyList<MultiWaveSignal>? _lastRenkoMwSignals;

    // Viewport conversion caching for Point & Figure
    private string? _lastPnfSymbol;
    private string? _lastPnfTimeFrame;
    private int _lastPnfSourceCandleCount = -1;
    private decimal _lastPnfBoxSize = -1m;
    private int _lastPnfReversal = -1;
    private int _lastPnfRoundingMode = -1;
    private StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? _lastPnfDataAdapter;
    private int _lastPnfAdapterCount = -1;
    private IReadOnlyDictionary<string, IIndicatorResult>? _lastPnfIndicatorResults;
    private PnfAnalysisResult? _lastPnfAnalysis;
    private bool _lastPnfShowMultiWave;
    private bool _lastPnfShowGhost;
    private IReadOnlyList<MultiWaveSignal>? _lastPnfMwSignals;

    // Viewport conversion caching for Kagi
    private string? _lastKagiSymbol;
    private string? _lastKagiTimeFrame;
    private int _lastKagiSourceCandleCount = -1;
    private decimal _lastKagiReversalAmount = -1m;
    private ChartSizingMode _lastKagiReversalMode = (ChartSizingMode)(-1);
    private int _lastKagiAtrPeriod = -1;
    private decimal _lastKagiAtrMultiplier = -1m;
    private int _lastKagiRoundingMode = -1;
    private int _lastKagiFallbackMode = -1;
    private StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? _lastKagiDataAdapter;
    private int _lastKagiAdapterCount = -1;
    private int _lastKagiInitialColumn = -1;
    private int _lastKagiTotalColumns;
    private int[]? _lastKagiColumnMapArray;
    private bool _lastKagiShowMultiWave;
    private bool _lastKagiShowGhost;
    private IReadOnlyList<MultiWaveSignal>? _lastKagiMwSignals;

    // Phase 1 Zero Allocation Fix: Reusable buffers for special charts
    private readonly List<CoreCandleData> _pnfBuffer = new();
    private readonly List<ElementDates> _pnfDatesBuffer = new(); // parallel to _pnfBuffer
    private ImmutableArray<ElementDates> _pnfDatesShared; // the immutable copy the last Point and Figure snapshot holds
    private readonly List<CoreCandleData> _standardCandleBuffer = new(5000);

    // Phase 2 Zero Allocation Fix: Intermediate buffers for converters returning specialized types
    private readonly List<KagiCandleData> _kagiIntermediateBuffer = new();
    private readonly List<ThreeLineBreakBlock> _tlbBlockBuffer = new();
    private readonly List<PnfSignal> _pnfSignalsBuffer = new(32);
    private readonly List<PnfTrendline> _pnfActiveLinesBuffer = new(32);


    private ChartDataSnapshot _currentSnapshot = ChartDataSnapshot.Empty;
    private ChartType _currentChartType = ChartType.Candlestick;
    private ReverseWatchCurveData? _reverseWatchData;
    private ComparisonAlignedData? _comparisonData;
    private static readonly IReadOnlyList<decimal?> EmptySeries = Array.Empty<decimal?>();
    private Rect _reverseWatchViewport = default; // Viewport for ReverseWatch (Volume/Price)
    private int _currentFutureOffset = 5; // Default buffer
    private bool _needsViewAdaptation; // Flag: only adapt view on data/chart-type changes
    private string? _lastDataSymbol; // Track symbol to detect genuine data source changes
    private string? _lastDataTimeFrame; // Track timeframe to detect genuine data source changes
    private IReadOnlyList<CoreCandleData>? _lastDataCandles; // The candle list the symbol / time frame record above belongs to (the symbol changes before the candles do)
    // Index charts can defer recording _lastDataCandles until a block exists. Keep the range
    // metadata and its original list together even when that separate record is delayed.
    private (ChartViewModel Owner, IReadOnlyList<CoreCandleData> Bars, string Symbol, TimeframeType Frame, int Cap)? _publishedRange;
    private bool _rangeWasEligible;
    private bool _rangeFitPending;
    private int _lastIndexBlockCount; // Blocks of the previous frame of an index chart; 0 while there is none

    /// <summary>
    /// Represents a persistent view state (zoom/pan) for a specific chart family.
    /// </summary>
    private struct ZoomSlot
    {
        public DateTime? StartTime;
        public DateTime? EndTime;
        public double StartUnit; // For index-based units
        public double EndUnit;   // For index-based units
        public double ItemCount; // Relative zoom factor (candles visible)
        public bool IsValid => StartTime.HasValue || ItemCount > 0;
    }

    private readonly Dictionary<ChartFamily, ZoomSlot> _familyZoomStore = new();

    /// <summary>
    /// Manages the viewport state (Time-based).
    /// </summary>
    public ViewportManager Viewport { get; } = new();

    internal const decimal StandardPricePaddingPx = 10.0m;

    #endregion

    #region Properties

    /// <summary>
    /// Gets the current chart data snapshot.
    /// </summary>
    public ChartDataSnapshot CurrentSnapshot => _currentSnapshot;

    /// <summary>
    /// Gets or sets the current start index for visible candles.
    /// </summary>
    /// <summary>
    /// Gets or sets the current start index for visible candles.
    /// Derived from Viewport state in UpdateSnapshot.
    /// </summary>
    public int StartIndex
    {
        get => _startIndex;
        private set => _startIndex = value;
    }

    /// <summary>
    /// Gets or sets the current visible candle count.
    /// Derived from Viewport state in UpdateSnapshot.
    /// </summary>
    public int VisibleCandleCount
    {
        get => _visibleCandleCount;
        private set => _visibleCandleCount = value;
    }

    /// <summary>
    /// Gets the ReverseWatch curve data (for XY plot mode).
    /// </summary>
    public ReverseWatchCurveData? ReverseWatchData => _reverseWatchData;

    /// <summary>
    /// Gets the RelativePerformance aligned data.
    /// </summary>
    public ComparisonAlignedData? ComparisonData => _comparisonData;

    #endregion

    #region Public Methods

    /// <summary>
    /// Resets the view to show the most recent candles.
    /// </summary>
    /// <param name="totalCandles">Total number of candles available.</param>
    public void ResetView(int totalCandles)
    {
        Viewport.PanToLatest();
    }

    private DateTime? _adaptationStartTime;
    private DateTime? _adaptationEndTime;

    // WebAI Fix: Item-Count based Zoom Memory (Coordinate Family Invariant)
    private double _lastVisibleItemCount = 100;

    // Cached engine for Zero-Allocation scanning
    private readonly MultiWavePatternEngine _mwEngine = new();


    private DateTime GetInterpolatedTime(double index, IReadOnlyList<CoreCandleData> candles)
    {
        if (candles == null || candles.Count == 0) return DateTime.MinValue;

        // WebAI Fix: Prevent massive time extrapolation (e.g. Year 3600) when index-based charts
        // have huge empty margins due to 1:1 aspect ratio locks (like P&F).
        // By clamping to the actual data indices, transitioning back to Time-Based charts will
        // safely anchor to the first or last available data point.
        index = Math.Clamp(index, 0, candles.Count - 1);

        int idxFlow = (int)Math.Floor(index);
        int idxCeil = (int)Math.Ceiling(index);

        if (idxFlow == idxCeil) return candles[idxFlow].Timestamp;

        long t1 = candles[idxFlow].Timestamp.Ticks;
        long t2 = candles[idxCeil].Timestamp.Ticks;

        double fraction = index - idxFlow;
        long tInterp = t1 + (long)((t2 - t1) * fraction);

        return new DateTime(Math.Max(DateTime.MinValue.Ticks, Math.Min(DateTime.MaxValue.Ticks, tInterp)));
    }

    private bool IsStandardChart(ChartType type) =>
        type == ChartType.Candlestick || type == ChartType.OHLCBar ||
        type == ChartType.Line || type == ChartType.Area || type == ChartType.Dot || type == ChartType.HeikinAshi ||
        type == ChartType.RelativePerformance;

    /// <summary>
    /// Updates the snapshot based on the current ViewModel state.
    /// </summary>
    public void UpdateSnapshot(ChartViewModel viewModel, Rect bounds, bool suppressMessages = false)
    {
        try
        {
            if (viewModel == null || viewModel.Candles == null || viewModel.Candles.Count == 0)
            {
                // A temporary empty snapshot can be followed by the exact same list.
                SuspendRangeFit(viewModel);
                _currentSnapshot = ChartDataSnapshot.Empty;
                return;
            }



            // Relative Performance: Hide if no comparison targets added
            // Removed: Early return for RP with 0 targets. 
            // We now allow rendering the primary ticker even without comparison targets
            // to provide a baseline and correct percentage scaling.

            ObserveRangePublication(viewModel);
            bool isInitialLoad = _currentSnapshot.Candles == null || _currentSnapshot.Candles.Count == 0;

            // WebAI Fix (Redock): On initial data load, always trigger view adaptation to ensure
            // ForceVisibleRange is called. Without this, redocked tabs get a blank chart because
            // the new ChartDataCoordinator never establishes an initial viewport range.
            if (isInitialLoad)
            {
                _needsViewAdaptation = true;
            }

            // The view of an index chart is anchored again when the candles were replaced by those of another symbol or time frame. The control routes a Candles change to
            // OnCandlesUpdated and never to OnViewModelPropertyChanged, so the coordinator finds out here. The other charts only keep the record up to date.
            if (IsAnchoredIndexChart(viewModel.ChartType))
            {
                if (DetectReplacedSource(viewModel))
                {
                    _needsViewAdaptation = true;
                }
            }
            else
            {
                RecordDataSource(viewModel);
            }

            // WebAI Fix: Capture structural zoom memory as a "Count of Items" instead of raw Units.
            var oldFamily = GetChartFamily(_currentChartType);
            var newFamily = GetChartFamily(viewModel.ChartType);
            bool isFamilyTransition = (oldFamily != newFamily) && !isInitialLoad;

            // WebAI Fix (Step 3): Refined reset detection. 
            // Always force a full-range fill reset when moving TO an IndexSeries (e.g., Renko, P&F) 
            // to ensure they always fill the screen correctly despite different brick/column counts.
            // WebAI Fix (Regression): Only reset if the ACTUAL type changed, otherwise we break manual zoom.
            bool forceReset = isFamilyTransition || (newFamily == ChartFamily.IndexSeries && _currentChartType != viewModel.ChartType);

            // WebAI Fix (Step 3): Persistent Zoom Memory Isolation
            // 1. Capture the current view state into the old family's slot before any changes
            if (!isInitialLoad)
            {
                // WebAI Fix: Capture structural zoom memory as a "Count of Items".
                // CRITICAL (V3): Use the *nominal* interval of the OLD snapshot (CurrentSnapshot) 
                // to correctly translate the OLD duration into an invariant ItemCount.
                var snapshotInterval = GetTimeIntervalFromSnapshot(_currentSnapshot);
                double preSwitchDuration = Viewport.VisibleEndUnit - Viewport.VisibleStartUnit;

                _familyZoomStore[oldFamily] = new ZoomSlot
                {
                    StartTime = (oldFamily == ChartFamily.TimeSeries) ? Viewport.VisibleStartTime : GetInterpolatedTime(Viewport.VisibleStartUnit, viewModel.Candles),
                    EndTime = (oldFamily == ChartFamily.TimeSeries) ? Viewport.VisibleEndTime : GetInterpolatedTime(Viewport.VisibleEndUnit, viewModel.Candles),
                    StartUnit = Viewport.VisibleStartUnit,
                    EndUnit = Viewport.VisibleEndUnit,
                    ItemCount = (oldFamily == ChartFamily.TimeSeries) ? (preSwitchDuration / (double)snapshotInterval.Ticks) : preSwitchDuration
                };
            }

            // Update state EARLY but keep the transition variables for downstream logic if needed
            var previousType = _currentChartType;
            _currentChartType = viewModel.ChartType;

            // 0. Calculate Indicators EARLY to determine future offset requirement
            var indicatorValues = viewModel.IndicatorResults;

            int maxDataCount = viewModel.Candles.Count;
            if (indicatorValues != null)
            {
                foreach (var result in indicatorValues.Values)
                {
                    if (result.IsSuccessful)
                    {
                        foreach (var seriesName in result.SeriesNames)
                        {
                            var series = result.GetSeries(seriesName);
                            // Indicators like Ichimoku might extend beyond candles
                            if (series.Count > maxDataCount) maxDataCount = series.Count;
                        }
                    }
                }
            }

            // 1. Update Viewport Bounds and Limits
            // CRITICAL: Layout and ScreenBounds MUST be computed BEFORE the adaptation block,
            // because ResetScale() → ForceVisibleRange() needs _screenBounds.Width > 0 to
            // compute a valid _pixelsPerUnit. Previously this was after the adaptation block,
            // causing ForceVisibleRange to silently skip PixelsPerUnit computation on redock.
            var profile = ChartTypeProfileRegistry.Get(viewModel.ChartType);
            var layout = profile.LayoutProvider.CreateLayout(bounds, viewModel.Indicators,
                viewModel.EffectiveIsSubWindowVisible,
                viewModel.IsMainWindowVisible,
                viewModel.ChartMarginTop, viewModel.ChartMarginBottom, viewModel.ChartMarginRight, viewModel.ChartMarginLeft);

            // WebAI Fix: Sync ScreenBounds IMMEDIATELY so any subsequent PixelsPerUnit or 
            // ForceVisibleRange calls use the correct physical width for the NEW layout.
            bool layoutBecameAvailable = layout.ChartArea.Width > 0 && Viewport.ScreenBounds.Width <= 0;
            Viewport.ScreenBounds = layout.ChartArea;
            if (layoutBecameAvailable)
            {
                _needsViewAdaptation = true;
            }

            // WebAI: Decouple from event-ordering by forcing adaptation on Family Switch or Internal Index Switch
            if (_needsViewAdaptation || forceReset)
            {
                // 2. Retrieve or initialize the adaptation state based on the Hybrid Zoom Policy:
                // - Within the same coordinate family (e.g. Candle <-> HeikinAshi): Restore Zoom exactly.
                // - Between different families (e.g. Candle <-> Renko): Reset to Full Range for stability.

                if (!forceReset && _familyZoomStore.TryGetValue(newFamily, out var savedSlot))
                {
                    _adaptationStartTime = savedSlot.StartTime;
                    _adaptationEndTime = savedSlot.EndTime;
                    _lastVisibleItemCount = savedSlot.ItemCount;
                }
                else
                {
                    // Inter-family transition or first time: Perform a clean reset.
                    _adaptationStartTime = null;
                    _adaptationEndTime = null;
                    _lastVisibleItemCount = 0;

                    // Reset scale flag to 0.0001 to trigger auto-calculation when ScreenBounds is next assigned
                    Viewport.ResetScale();

                    // WebAI Fix (Step 6): Use ForceVisibleRange to set logical units (Bypass "Width > 0" Gate in ResetView)
                    if (newFamily == ChartFamily.TimeSeries)
                    {
                        var interval = GetTimeInterval(viewModel.SelectedTimeFrame);
                        int count = Math.Max(200, viewModel.MaxCandleCount); // Default view
                        if (count > viewModel.Candles.Count) count = viewModel.Candles.Count;

                        double end = viewModel.Candles.Last().Timestamp.Ticks;
                        double duration = interval.Ticks * count;
                        Viewport.ForceVisibleRange(end - duration, end);
                        _visibleCandleCount = count; // SYNC BACK
                    }
                    else if (newFamily == ChartFamily.IndexSeries)
                    {
                        // For IndexSeries, we delay range initialization until AFTER conversion 
                        // (inside AdjustSpecialChartView) to use the correct brick/column count.
                        _visibleCandleCount = 0;
                    }
                    else if (newFamily == ChartFamily.Comparison)
                    {
                        _adaptationEndTime = null;
                        _lastVisibleItemCount = 0;

                    }
                }
            }

            // WebAI Fix: Clamp future offset to prevent excessive margins (especially on daily charts with weekend gaps).
            int requiredExtension = Math.Max(0, maxDataCount - viewModel.Candles.Count);
            int effectiveOffsetCount = Math.Min(100, Math.Max(1, Math.Max(viewModel.RequiredFutureOffset, requiredExtension)));

            // Comparison charts don't need future projection space (no indicators/ghost projections)
            if (viewModel.ChartType == ChartType.RelativePerformance)
            {
                effectiveOffsetCount = 0;
            }

            _currentFutureOffset = effectiveOffsetCount; // Update EARLY so AdjustSpecialChartView uses the latest value

            if (viewModel.ChartType.IsTimeBased())
            {
                var sameAxisCmp = viewModel.IsSameAxisComparisonEnabled
                    && ChartViewModel.IsSupportedSameAxisChartType(viewModel.ChartType)
                    && viewModel.SameAxisComparisonPrepared is { ErrorCode: null, Dates.Count: > 0 } cmpReady
                    ? cmpReady
                    : null;
                var firstCandle = viewModel.Candles.First();
                var lastCandle = viewModel.Candles.Last();
                DateTime boundsFirst = sameAxisCmp != null ? sameAxisCmp.Dates[0].ToDateTime(TimeOnly.MinValue) : firstCandle.Timestamp;
                DateTime boundsLast = sameAxisCmp != null ? sameAxisCmp.Dates[^1].ToDateTime(TimeOnly.MinValue) : lastCandle.Timestamp;
                Viewport.SetDataBounds(boundsFirst, boundsLast);

                // WebAI Fix (V3): Use strict nominal interval based on timeframe to prevent zoom crawl/drift.
                TimeSpan interval = GetTimeInterval(viewModel.SelectedTimeFrame);

                var futureOffset = TimeSpan.FromTicks(interval.Ticks * effectiveOffsetCount);
                _logger?.LogDebug("[FutureOffset] Interval={Interval:F2}d, OffsetCount={OffsetCount}, FutureOffset={FutureOffset:F2}d", interval.TotalDays, effectiveOffsetCount, futureOffset.TotalDays);
                Viewport.SetFutureOffset(futureOffset);
                Viewport.SetDataInterval(interval);

                // WebAI Fix: IsRightPinned MUST be set AFTER SetDataBounds and SetFutureOffset.
                // The setter triggers UpdateVisibleRange() which uses _futureEndUnit to clamp the viewport.
                // If set before data bounds exist, _futureEndUnit holds stale values from the previous chart type,
                // causing the viewport to show incorrect range on initial transition.
                Viewport.IsRightPinned = (viewModel.ChartType == ChartType.RelativePerformance);

                // Bulk completion pans with the previous scale. Fit once afterwards, ahead of saved zoom.
                bool fitRange = _rangeFitPending && !viewModel.IsLoading
                    && layout.ChartArea.Width > 0 && double.IsFinite(layout.ChartArea.Width)
                    && layout.ChartArea.Height > 0 && double.IsFinite(layout.ChartArea.Height);
                if (fitRange) _rangeFitPending = false;
                if (_needsViewAdaptation || isFamilyTransition || fitRange)
                {
                    // WebAI Fix: Comparison chart ALWAYS gets full range in adaptation block.
                    // ForceVisibleRange property changes trigger re-entry via _needsViewAdaptation,
                    // and without this guard, the `else if (_adaptationEndTime.HasValue)` path
                    // restores a stale zoom state from the previous chart type.
                    if (fitRange || isInitialLoad || newFamily == ChartFamily.Comparison || !_adaptationEndTime.HasValue)
                    {
                        // WebAI Fix: To show the FULL initial range, we must calculate the duration spanning from EXACTLY
                        // the first candle to the last. Due to weekends/holidays (GaplessTime), simply multiplying candle count 
                        // by interval grossly underestimates the calendar duration and cuts off the older half of the dataset. 
                        double start = firstCandle.Timestamp.Ticks - interval.Ticks;
                        double end = viewModel.Candles.Last().Timestamp.Ticks;
                        double offsetDuration = interval.Ticks * _currentFutureOffset;

                        Viewport.ForceVisibleRange(start, end + offsetDuration);
                    }
                    else if (_adaptationEndTime.HasValue)
                    {
                        // If we have a saved slot count, restore it perfectly
                        double restoredItemCount = (_lastVisibleItemCount > 0) ? _lastVisibleItemCount : 100;

                        // WebAI Fix (V3): Use NEW nominal interval to restore consistent bar count.
                        double preferredVisibleUnits = restoredItemCount * interval.Ticks;

                        // WebAI Fix: Ensure a sane minimum duration (at least 20 candles)
                        long minTicks = interval.Ticks * 20;
                        if (preferredVisibleUnits < minTicks) preferredVisibleUnits = minTicks;

                        // WebAI Fix: Prevent insane maximum durations
                        long maxTicks = interval.Ticks * Math.Max(500, viewModel.Candles.Count * 2);
                        if (preferredVisibleUnits > maxTicks) preferredVisibleUnits = maxTicks;

                        long targetEndTicks = _adaptationEndTime.Value.Ticks + (interval.Ticks / 2);
                        long targetStartTicks = targetEndTicks - (long)preferredVisibleUnits;

                        Viewport.ForceVisibleRange(targetStartTicks, targetEndTicks);

                    }
                    // Only clear the adaptation flag if the viewport was actually initialized
                    // with a valid scale. If ScreenBounds.Width was 0 (e.g., control not yet laid out),
                    // ForceVisibleRange silently skips PixelsPerUnit computation, leaving it at sentinel 0.0001.
                    // In that case, we MUST keep the flag set so the next pass (with valid bounds) retries.
                    if (Viewport.PixelsPerUnit > 0 && Viewport.PixelsPerUnit != 0.0001)
                    {
                        _needsViewAdaptation = false;
                    }
                }

                // Dynamic comparison chart rebase (WebAI/User Enhancement)
                // Comparison chart always renders ALL data points (full range rebase).
                // We force startIndex=0 and visibleCount=ALL regardless of viewport state.
                // The actual X-axis scaling is handled separately in the transform override below.
                // Removed: Forced startIndex=0 for RelativePerformance. 
                // Standard viewport-based indexing now applies, enabling dynamic 0% baseline re-basing to the leftmost visible candle.
            }
            else
            {
                // Index-based charts (Renko/P&F/Kagi/TLB)
                // Actual scaling is delayed until CreateChartTypeSnapshot finishes conversion.
                // We only set temporary interval here so Viewport isn't left fully uninitialized.
                Viewport.IsRightPinned = false; // Index charts never use right-pinning
                Viewport.SetDataIntervalUnits(1);

                if (!_needsViewAdaptation)
                {
                    // Only pull from Viewport if not adapting from a time-based chart
                    _startIndex = (int)Math.Floor(Viewport.VisibleStartUnit);
                    _visibleCandleCount = (int)Math.Ceiling(Viewport.VisibleEndUnit - Viewport.VisibleStartUnit) + 1;
                }
            }

            // 1. Calculate Effective Indices from Viewport Time for Time-Based Charts
            if (viewModel.ChartType.IsTimeBased())
            {
                var firstCandle = viewModel.Candles.First();
                var lastCandle = viewModel.Candles.Last();
                TimeSpan interval = GetTimeInterval(viewModel.SelectedTimeFrame);

                int newStartIndex = FindClosestIndex(viewModel.Candles, Viewport.VisibleStartTime);

                if (Viewport.VisibleStartTime < firstCandle.Timestamp)
                {
                    double diffTicks = (Viewport.VisibleStartTime - firstCandle.Timestamp).Ticks;
                    newStartIndex = (int)(diffTicks / interval.Ticks);
                }
                else if (Viewport.VisibleStartTime > lastCandle.Timestamp)
                {
                    double diffTicks = (Viewport.VisibleStartTime - lastCandle.Timestamp).Ticks;
                    newStartIndex = (int)(diffTicks / interval.Ticks) + (viewModel.Candles.Count - 1);
                }

                long visibleTicks = (long)(Viewport.VisibleEndUnit - Viewport.VisibleStartUnit);
                int newVisibleCount = (int)Math.Ceiling((double)visibleTicks / interval.Ticks) + 2;
                if (newVisibleCount < 5) newVisibleCount = 5;
                _startIndex = newStartIndex;
                _visibleCandleCount = newVisibleCount;
            }

            // 3. Create Snapshot (using pre-calculated indicators)
            // WebAI Fix (Step 3): Pass unified forceReset signal to ensure consistent zoom policy
            _currentSnapshot = CreateChartTypeSnapshot(viewModel, indicatorValues!, _visibleCandleCount, layout, forceReset);

            // P&F Viewport constraint (Data bounds clamping)
            // WebAI Fix (FR-PNF-04): Previously this snapped only VisibleEndUnit to an
            // integer (maxUnits) once the overshoot exceeded 1 unit, which abruptly changed
            // the visible duration (width) and produced a jitter/jump at the right edge.
            // Now we shift BOTH edges by the same overshoot amount, preserving the current
            // zoom width and keeping fractional (sub-pixel) positions intact for smooth scroll.
            if (viewModel.ChartType == ChartType.PointAndFigure)
            {
                double total = _convertedCandleCount > 0 ? _convertedCandleCount : viewModel.Candles.Count;
                // Deliberately not Viewport.FutureEndUnit ((total - 1) + offset): a Point and Figure column k is drawn around its slot centre, [k - 0.5, k + 0.5), so its bound is one unit further right.
                double maxUnits = total + effectiveOffsetCount;
                double overshoot = Viewport.VisibleEndUnit - maxUnits;
                if (overshoot > 0)
                {
                    Viewport.ForceVisibleRange(Viewport.VisibleStartUnit - overshoot, Viewport.VisibleEndUnit - overshoot);
                }
            }

            // 4. Update Transform BEFORE propagating Snapshot to ViewModel
            // This ensures the renderer sees the correct price range (percentages) for the new snapshot
            var finalCandle = viewModel.Candles.LastOrDefault();
            if (finalCandle != null)
            {
                UpdateCoordinateTransform(layout, Transform, viewModel.Candles, finalCandle.Timestamp,
                    viewModel.Candles.Count > 1 ? (finalCandle.Timestamp - viewModel.Candles[viewModel.Candles.Count - 2].Timestamp) : TimeSpan.FromDays(1),
                    viewModel.Candles.Count, viewModel.ChartType,
                    viewModel.EffectiveIsSubWindowVisible,
                    viewModel.IsMainWindowVisible,
                    viewModel.PriceScale,
                    _currentSnapshot.MinPrice, _currentSnapshot.MaxPrice);
            }

            viewModel.PeriodLegendLeft = layout.ChartArea.Left + Core.Models.Training.ModelAnalysisContract.LegendInset;
            viewModel.PeriodLegendTop = layout.ChartArea.Top + Core.Models.Training.ModelAnalysisContract.LegendInset;
            viewModel.AttentionHeatmap.SetLegendPosition(viewModel.PeriodLegendLeft, viewModel.PeriodLegendTop + Core.Models.Training.AttentionContract.LegendRowOffset);

            // Propagate to ViewModel for UI access (DataWindow, Tooltip)
            // Now renderers will get the Snapshot and have a Transform already synced with its range
            viewModel.VisibleStartIndex = _startIndex;
            viewModel.VisibleCandleCount = _visibleCandleCount;
            viewModel.IndicatorResults = indicatorValues;
            viewModel.ExportViewport = new(_currentSnapshot, viewModel.DataRevision,
                Viewport.VisibleStartUnit, Viewport.VisibleEndUnit, _reverseWatchViewport);
            viewModel.CurrentSnapshot = _currentSnapshot;
            viewModel.CurrentReverseWatchData = _reverseWatchData;

            // Notify subscribers that a new snapshot is available (Zero-Allocation Trigger)
            if (!suppressMessages)
            {
                SnapshotUpdated?.Invoke();
            }

            // DataBounds and FutureOffset for Index charts are now fully managed inside AdjustSpecialChartView 
            // (called during CreateChartTypeSnapshot if forceReset is true).
            // Standard TimeBased bounds are managed at the beginning of UpdateSnapshot.
            // Thus, the redundant SetDataBounds call here is removed to prevent extra layout cycles.

            // Update comparison data if applicable
            _comparisonData = viewModel.ComparisonData;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[Coordinator] UpdateSnapshot Error: {Message}", ex.Message);
            throw;
        }
    }

    private int FindClosestIndex(IReadOnlyList<CoreCandleData> candles, DateTime targetTime)
    {
        return CrosshairDateResolver.FindClosestIndex(candles, targetTime);
    }

    /// <summary>
    /// Applies zoom operation based on mouse wheel input.
    /// </summary>
    public void ApplyZoom(double deltaY, double mouseRelX, int totalCandles, ChartType chartType = ChartType.Candlestick)
    {
        if (chartType == ChartType.ReverseWatch) return;

        double chartWidth = Viewport.ScreenBounds.Width;
        if (chartWidth <= 0) return;

        double screenX = Viewport.ScreenBounds.X + mouseRelX * chartWidth;
        double zoomFactor = deltaY > 0 ? 1.1 : 0.9;

        Viewport.Zoom(zoomFactor, screenX);
    }

    /// <summary>
    /// Applies pan operation based on drag delta.
    /// </summary>
    public bool ApplyPan(double deltaX, double chartWidth, int totalCandles, ChartType chartType = ChartType.Candlestick, int futureOffset = 0)
    {
        if (chartWidth <= 0 || chartType == ChartType.ReverseWatch) return false;

        var oldStartValue = Viewport.VisibleStartUnit;
        Viewport.Pan(deltaX);
        if (Viewport.VisibleStartUnit != oldStartValue)
        {

            return true;
        }
        return false;
    }

    /// <summary>
    /// Applies horizontal X-axis drag scaling relative to a frozen initial scale and right edge.
    /// Rightward drag (<c>deltaX &gt; 0</c>) expands bar width (zoom in); leftward drag compresses.
    /// </summary>
    public bool ApplyXAxisDragZoom(
        double initialPixelsPerUnit,
        double initialVisibleEndUnit,
        double deltaX,
        ChartType chartType)
    {
        if (chartType is ChartType.ReverseWatch or ChartType.Invisible) return false;
        if (Viewport.ScreenBounds.Width <= 0 || initialPixelsPerUnit <= 0 || !double.IsFinite(deltaX)) return false;

        double deadzone = ChartConstants.AxisDragDeadzonePx;
        if (Math.Abs(deltaX) < deadzone) return false;

        double effectiveDeltaX = deltaX - Math.CopySign(deadzone, deltaX);
        double exponent = Math.Clamp(effectiveDeltaX * ChartConstants.XAxisDragSensitivity, -30.0, 30.0);
        double zoomFactor = Math.Exp(exponent);
        if (!double.IsFinite(zoomFactor) || zoomFactor <= 0.0) return false;

        Viewport.ApplyAnchoredZoom(initialPixelsPerUnit, initialVisibleEndUnit, zoomFactor);
        return true;
    }

    /// <summary>
    /// Resets the X-axis bar width and right margin to the standard default visible bar count
    /// (<see cref="StockAnalyzer.Core.ChartConstants.DefaultVisibleCandleCount"/> plus future offset) anchored to the latest data.
    /// </summary>
    public void ResetXAxisToDefault(ChartViewModel? viewModel)
    {
        if (viewModel?.Candles == null || viewModel.Candles.Count == 0) return;
        if (viewModel.ChartType is ChartType.ReverseWatch or ChartType.Invisible) return;
        if (Viewport.ScreenBounds.Width <= 0) return;

        int totalCount = viewModel.ChartType.IsIndexBased()
            ? (_convertedCandleCount > 0 ? _convertedCandleCount : viewModel.Candles.Count)
            : viewModel.Candles.Count;
        int defaultBars = Math.Max(1, Math.Min(totalCount, StockAnalyzer.Core.ChartConstants.DefaultVisibleCandleCount));
        double totalSlots = defaultBars + Math.Max(0, _currentFutureOffset);

        double visibleUnits = viewModel.ChartType.IsTimeBased()
            ? (double)GetTimeInterval(viewModel.SelectedTimeFrame).Ticks * totalSlots
            : totalSlots;

        Viewport.ResetView(visibleUnits);
    }

    /// <summary>
    /// Adjusts view to follow the most recent candle if user was already at the end.
    /// </summary>
    /// <param name="totalCandles">The new total candle count.</param>
    /// <param name="wasAtEnd">Whether the view was at the end before the update.</param>
    /// <summary>
    /// Adjusts view to follow the most recent candle if user was already at the end.
    /// </summary>
    public void AdjustForNewCandles(int totalCandles, bool wasAtEnd)
    {
        if (wasAtEnd)
        {
            Viewport.PanToLatest();
        }
    }

    /// <summary>
    /// Checks if the current view is at the end of the data (or close enough to auto-scroll).
    /// </summary>
    public bool IsAtEnd => _startIndex + _visibleCandleCount >= _currentSnapshot.Candles.Count;

    /// <summary>
    /// Recalculates ReverseWatch data from candles.
    /// </summary>
    /// <param name="viewModel">The chart view model.</param>
    public void CalculateReverseWatch(ChartViewModel? viewModel)
    {
        if (viewModel?.Candles == null || viewModel.Candles.Count == 0)
        {
            _reverseWatchData = null;
            if (viewModel != null)
            {
                viewModel.CurrentReverseWatchData = null;
            }
            return;
        }

        _reverseWatchData = _analysisService.CalculateReverseWatch(
            viewModel.Candles,
            viewModel.ReverseWatchPeriod,
            viewModel.Symbol,
            viewModel.ReverseWatchIsMaBased,
            viewModel.ReverseWatchIsLogScaleVolume,
            viewModel.ReverseWatchDataCount);
        viewModel.CurrentReverseWatchData = _reverseWatchData;

        // Reset viewport to default to enable auto-scaling on the next render
        _reverseWatchViewport = default;
    }

    /// <summary>
    /// Gets the index of the candle at the specified X coordinate.
    /// </summary>
    /// <param name="x">The X coordinate relative to the chart control.</param>
    /// <param name="bounds">The chart control bounds.</param>
    /// <returns>The index of the candle, or -1 if invalid.</returns>
    public int GetCandleIndexAt(double relativeX, Rect controlBounds)
    {
        if (_currentSnapshot.Candles == null || _currentSnapshot.Candles.Count == 0) return -1;

        // Handle ReverseWatch (No candle index concept essentially, returns -1)
        if (IsReverseWatchOutput()) return -1;

        // Strict boundary check: If relativeX is outside the Chart Area (Viewport), return -1
        if (relativeX < 0 || relativeX > Transform.ViewportWidth) return -1;

        return CrosshairDateResolver.ResolveCandleIndex(
            _currentSnapshot.Candles,
            _currentSnapshot.StartIndex,
            _currentSnapshot.KagiColumnMap,
            _currentChartType,
            Transform,
            relativeX);
    }

    private int FindClosestIndex(IEnumerable<CoreCandleData> candles, DateTime targetTime)
    {
        var list = candles as IReadOnlyList<CoreCandleData> ?? candles.ToList();
        return CrosshairDateResolver.FindClosestIndex(list, targetTime);
    }


    /// <summary>
    /// Gets the nearest ReverseWatch curve point to the specified coordinates.
    /// </summary>
    public ReverseWatchCurvePoint? GetNearestReverseWatchPoint(double chartX, double chartY, Rect bounds)
    {
        if (_reverseWatchData == null || _reverseWatchData.Points.Count == 0 || Transform == null) return null;

        var transform = Transform;
        double minDistSq = double.MaxValue;
        ReverseWatchCurvePoint? bestPoint = null;

        int pointCount = _reverseWatchData.Points.Count;
        int renderCount = Math.Min(pointCount, 120);
        int startIndex = pointCount - renderCount;

        for (int i = startIndex; i < pointCount; i++)
        {
            var point = _reverseWatchData.Points[i];
            var sp = transform.NumericToScreen((double)point.VolumeAverage, (double)point.PriceAverage);
            // chartX and chartY are already relative to ChartArea
            double dx = chartX - sp.X;
            double dy = chartY - sp.Y;
            double distSq = dx * dx + dy * dy;

            if (distSq < minDistSq)
            {
                minDistSq = distSq;
                bestPoint = point;
            }
        }

        if (minDistSq > 50 * 50) return _reverseWatchData.Points.LastOrDefault();
        return bestPoint ?? _reverseWatchData.Points.LastOrDefault();
    }
    /// <summary>
    /// Syncs user settings to effective values used by chart calculations.
    /// Accesses AtrCalculator to compute dynamic parameter values.
    /// </summary>
    /// <param name="viewModel">The ChartViewModel to update.</param>
    public void SyncEffectiveValues(ChartViewModel? viewModel)
    {
        if (viewModel == null || viewModel.Candles == null || !viewModel.Candles.Any()) return;

        // Renko
        if (viewModel.RenkoSizingMode == ChartSizingMode.Fixed)
        {
            viewModel.EffectiveRenkoBrickSize = viewModel.RenkoBrickSize;
        }
        else if (viewModel.RenkoSizingMode == ChartSizingMode.Percentage)
        {
            var lastPrice = viewModel.Candles.LastOrDefault()?.Close ?? 100m;
            viewModel.EffectiveRenkoBrickSize = lastPrice * (viewModel.RenkoBrickPercent / 100m);
        }
        else if (viewModel.RenkoSizingMode == ChartSizingMode.AutoAtr)
        {
            // Calculate ATR
            decimal atr = _analysisService.CalculateAtr(viewModel.Candles, viewModel.RenkoAtrPeriod);
            viewModel.EffectiveRenkoBrickSize = atr * viewModel.RenkoAtrMultiplier;
            if (viewModel.EffectiveRenkoBrickSize <= 0) viewModel.EffectiveRenkoBrickSize = 1m; // Safety
        }

        // P&F (SSoT AutoBoxSizeCalculator)
        viewModel.EffectivePnfBoxSize = AutoBoxSizeCalculator.Calculate(
            viewModel.PnfSizingMode,
            viewModel.Candles,
            viewModel.PnfBoxSize,
            viewModel.PnfAtrPeriod,
            viewModel.PnfAtrMultiplier,
            (ChartRoundingMode)viewModel.PnfRoundingMode,
            (AutoFallbackMode)viewModel.PnfFallbackMode,
            viewModel.Candles.LastOrDefault()?.Close ?? 100m,
            viewModel.PnfBoxPercent);

        // Kagi
        if (viewModel.KagiReversalMode == ChartSizingMode.Fixed)
        {
            viewModel.EffectiveKagiReversalAmount = viewModel.KagiReversalAmount;
        }
        else if (viewModel.KagiReversalMode == ChartSizingMode.Percentage)
        {
            // Percentage mode: Calculate from current price
            var lastPrice = viewModel.Candles.LastOrDefault()?.Close ?? 100m;
            viewModel.EffectiveKagiReversalAmount = lastPrice * (viewModel.KagiReversalPercent / 100m);
        }
        else if (viewModel.KagiReversalMode == ChartSizingMode.AutoAtr)
        {
            decimal atr = _analysisService.CalculateAtr(viewModel.Candles, viewModel.KagiAtrPeriod);
            viewModel.EffectiveKagiReversalAmount = atr * viewModel.KagiAtrMultiplier;
            if (viewModel.EffectiveKagiReversalAmount <= 0) viewModel.EffectiveKagiReversalAmount = 1m;
        }
    }

    #endregion


    /// <summary>
    /// Handles ViewModel property changes and determines necessary UI updates.
    /// Also executes internal data synchronization (e.g. SyncEffectiveValues).
    /// </summary>
    public ChartUpdateAction OnViewModelPropertyChanged(string? propertyName, ChartViewModel? viewModel)
    {
        if (string.IsNullOrEmpty(propertyName) || viewModel == null) return ChartUpdateAction.None;

        var action = ChartUpdateAction.None;

        if (propertyName == nameof(ChartViewModel.Candles))
        {
            // Candles changed -> Need full recalc
            _lastAlignedResults = null;
            _lastSourceIndicatorResults = null;
            SyncEffectiveValues(viewModel); // Fix: Determine effective values (ATR, etc.) for new data
            viewModel.RecalculateFutureOffset(); // Ensure future scroll offset is set for all charts

            // Only reset view adaptation when symbol or timeframe ACTUALLY changes.
            // Background data refreshes (same symbol/timeframe) should preserve user zoom/pan state.
            if (DetectReplacedSource(viewModel))
            {
                _needsViewAdaptation = true; // Genuine data source change -> reset view

                // An anchored index chart records the source when the anchoring is done (AdjustSpecialChartView), not here: with no block to anchor to the request stays open.
                if (!IsAnchoredIndexChart(viewModel.ChartType))
                {
                    RecordDataSource(viewModel);
                }
            }

            CalculateReverseWatch(viewModel);
            return ChartUpdateAction.FullRefresh;
        }

        if (propertyName == nameof(ChartViewModel.ModelAnalysis)) return ChartUpdateAction.FullRefresh;
        if (propertyName == nameof(ChartViewModel.AttentionSnapshot)) return ChartUpdateAction.FullRefresh;

        if (propertyName == nameof(ChartViewModel.IndicatorResults))
        {
            viewModel.RecalculateFutureOffset();
            action |= ChartUpdateAction.UpdateSnapshot;
        }

        // Check if property affects Effective Values (Settings)
        if (IsEffectiveValueProperty(propertyName))
        {
            _lastAlignedResults = null;
            _lastSourceIndicatorResults = null;
            SyncEffectiveValues(viewModel);

            // For Index-based charts (Renko, P&F, Kagi), changing parameters (Brick Size, ATR)
            // REQUIRES a full data recalculation (FullRefresh), not just a Snapshot update.
            // Snapshot update only re-slices existing converted data, but we need to RE-CONVERT.
            if (viewModel.ChartType.IsIndexBased())
            {
                action = ChartUpdateAction.FullRefresh;
                _needsViewAdaptation = true; // Re-adapt view to new data range
            }
            else
            {
                action |= ChartUpdateAction.UpdateSnapshot;
            }

            if (viewModel.ChartType == ChartType.ReverseWatch)
            {
                CalculateReverseWatch(viewModel);
                action = ChartUpdateAction.FullRefresh; // Reverse Watch also needs full recalc
            }
        }

        // Other properties that require snapshot update
        if (propertyName == nameof(ChartViewModel.ChartType))
        {
            _lastAlignedResults = null;
            _lastSourceIndicatorResults = null;
            SyncEffectiveValues(viewModel);

            // WebAI Fix: Prevent forced time-synchronization (which snaps floating-point zoom to integers)
            // when switching between chart types that share the exact same 1:1 index array.
            bool Is1To1Mapped(ChartType type) =>
                type == ChartType.Candlestick || type == ChartType.OHLCBar ||
                type == ChartType.Line || type == ChartType.Area || type == ChartType.Dot || type == ChartType.HeikinAshi;

            if (Is1To1Mapped(_currentChartType) && Is1To1Mapped(viewModel.ChartType))
            {
                _needsViewAdaptation = false;
            }
            else
            {
                _needsViewAdaptation = true; // Trigger view adaptation when crossing data structures (e.g. into Renko)
            }

            action |= ChartUpdateAction.UpdateSnapshot;

            if (viewModel.ChartType == ChartType.ReverseWatch)
            {
                CalculateReverseWatch(viewModel);
            }
        }

        // Specific ReverseWatch params
        if (propertyName == nameof(ChartViewModel.ReverseWatchPeriod) ||
            propertyName == nameof(ChartViewModel.ReverseWatchDataCount) ||
            propertyName == nameof(ChartViewModel.ReverseWatchIsMaBased) ||
            propertyName == nameof(ChartViewModel.ReverseWatchIsLogScaleVolume))
        {
            if (viewModel.ChartType == ChartType.ReverseWatch)
            {
                CalculateReverseWatch(viewModel);
            }
            action |= ChartUpdateAction.UpdateSnapshot;
        }

        if (propertyName == nameof(ChartViewModel.ChartMarginTop) ||
            propertyName == nameof(ChartViewModel.ChartMarginBottom) ||
            propertyName == nameof(ChartViewModel.ChartMarginRight) ||
            propertyName == nameof(ChartViewModel.ChartMarginLeft) ||
            propertyName == nameof(ChartViewModel.PriceScale) ||
            propertyName == nameof(ChartViewModel.IsManualYScale) ||
            propertyName == nameof(ChartViewModel.ManualScaleRevision) ||
            propertyName == nameof(ChartViewModel.ComparisonData) ||
            propertyName == nameof(ChartViewModel.ComparisonMode) ||
            propertyName == nameof(ChartViewModel.ComparisonZScorePeriod) ||
            propertyName == nameof(ChartViewModel.Indicators) ||
            propertyName == nameof(ChartViewModel.IndicatorResults) || // Trigger on new results arrival
            propertyName == nameof(ChartViewModel.IsSubWindowVisible) ||
            propertyName == nameof(ChartViewModel.EffectiveIsSubWindowVisible) ||
            propertyName == nameof(ChartViewModel.CanToggleIndicators) ||
            propertyName == nameof(ChartViewModel.ShowTickerInsteadOfValue) ||
            propertyName == nameof(ChartViewModel.ShowFloatingTooltip) ||
            propertyName == nameof(ChartViewModel.RenderTrigger))
        {
            action |= ChartUpdateAction.UpdateSnapshot;
        }

        return action;
    }

    private bool IsEffectiveValueProperty(string? prop)
    {
        if (string.IsNullOrEmpty(prop)) return false;

        switch (prop)
        {
            // Renko
            case nameof(ChartViewModel.RenkoSizingMode):
            case nameof(ChartViewModel.RenkoBrickSize):
            case nameof(ChartViewModel.RenkoBrickPercent):
            case nameof(ChartViewModel.RenkoAtrMultiplier):
            case nameof(ChartViewModel.RenkoAtrPeriod):
            case nameof(ChartViewModel.RenkoReversal):
            // P&F
            case nameof(ChartViewModel.PnfSizingMode):
            case nameof(ChartViewModel.PnfBoxSize):
            case nameof(ChartViewModel.PnfBoxPercent):
            case nameof(ChartViewModel.PnfAtrMultiplier):
            case nameof(ChartViewModel.PnfAtrPeriod):
            case nameof(ChartViewModel.PnfReversal):
            // Kagi
            case nameof(ChartViewModel.KagiReversalMode):
            case nameof(ChartViewModel.KagiReversalAmount):
            case nameof(ChartViewModel.KagiReversalPercent):
            case nameof(ChartViewModel.KagiAtrMultiplier):
            case nameof(ChartViewModel.KagiAtrPeriod):
            // Three Line Break
            case nameof(ChartViewModel.ThreeLineBreakLineCount):
            case nameof(ChartViewModel.ThreeLineBreakMinMove):
                return true;
        }
        return false;
    }

    #region Private Methods

    private static (decimal? Min, decimal? Max, decimal TopPad, decimal BottomPad) ResolveManualYRange(
        ChartViewModel viewModel,
        decimal defaultTopPad = StandardPricePaddingPx,
        decimal defaultBottomPad = StandardPricePaddingPx,
        decimal? defaultOverrideMin = null,
        decimal? defaultOverrideMax = null)
    {
        if (viewModel.IsManualYScale
            && viewModel.CanUseManualYScale
            && viewModel.ManualMinPrice.HasValue
            && viewModel.ManualMaxPrice.HasValue
            && viewModel.ManualMaxPrice.Value > viewModel.ManualMinPrice.Value)
        {
            if (viewModel.PriceScale == PriceScaleType.Log)
            {
                if (Common.AxisRangeMath.TrySanitizeForLogScale(viewModel.ManualMinPrice, viewModel.ManualMaxPrice, out decimal logMin, out decimal logMax))
                {
                    return (logMin, logMax, 0m, 0m);
                }
                return (defaultOverrideMin, defaultOverrideMax, defaultTopPad, defaultBottomPad);
            }

            // Pass 0px vertical padding so ChartDataSnapshot preserves manual bounds verbatim without per-frame drift.
            return (viewModel.ManualMinPrice.Value, viewModel.ManualMaxPrice.Value, 0m, 0m);
        }

        return (defaultOverrideMin, defaultOverrideMax, defaultTopPad, defaultBottomPad);
    }

    private ChartDataSnapshot CreateChartTypeSnapshot(
        ChartViewModel viewModel,
        IReadOnlyDictionary<string, IIndicatorResult> indicatorResults,
        int effectiveVisibleCount,
        ChartLayoutContext layout,
        bool isTransition)
    {
        if (viewModel.IsSameAxisComparisonEnabled
            && ChartViewModel.IsSupportedSameAxisChartType(viewModel.ChartType)
            && viewModel.SameAxisComparisonPrepared is { ErrorCode: null, Dates.Count: > 0 } sameAxisCmp)
        {
            return CreateSameAxisComparisonSnapshot(viewModel, sameAxisCmp, indicatorResults, layout);
        }

        switch (viewModel.ChartType)
        {
            case ChartType.HeikinAshi:
                return CreateHeikinAshiSnapshot(viewModel, indicatorResults, effectiveVisibleCount, layout, isTransition);

            case ChartType.Renko:
                return CreateRenkoSnapshot(viewModel, indicatorResults, effectiveVisibleCount, layout, isTransition);

            case ChartType.PointAndFigure:
                return CreatePointAndFigureSnapshot(viewModel, indicatorResults, effectiveVisibleCount, layout, isTransition);

            case ChartType.Kagi:
                return CreateKagiSnapshot(viewModel, indicatorResults, effectiveVisibleCount, layout, isTransition);

            case ChartType.ThreeLineBreak:
                return CreateThreeLineBreakSnapshot(viewModel, indicatorResults, effectiveVisibleCount, layout, isTransition);

            case ChartType.ReverseWatch:
                return CreateReverseWatchSnapshot(viewModel, indicatorResults, effectiveVisibleCount, layout, isTransition);

            case ChartType.RelativePerformance:
                return CreateRelativePerformanceSnapshot(viewModel, indicatorResults, effectiveVisibleCount, layout, isTransition);

            default:
                _standardCandleBuffer.Clear();
                if (_standardCandleBuffer.Capacity < viewModel.Candles.Count) _standardCandleBuffer.Capacity = viewModel.Candles.Count;
                foreach (var c in viewModel.Candles)
                {
                    _standardCandleBuffer.Add(new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume));
                }

                _convertedCandleCount = _standardCandleBuffer.Count;
                effectiveVisibleCount = _visibleCandleCount;

                var yRange = ResolveManualYRange(viewModel);
                return new ChartDataSnapshot(
                    _standardCandleBuffer,
                    viewModel.Symbol,
                    viewModel.SelectedTimeFrame.ToString(),
                    indicatorResults,
                    viewModel.Indicators,
                    _startIndex,
                    effectiveVisibleCount,
                    paddingTopPx: yRange.TopPad,
                    paddingBottomPx: yRange.BottomPad,
                    chartHeightPx: (decimal)layout.ChartArea.Height,
                    chartType: viewModel.ChartType,
                    allCandles: _standardCandleBuffer, // FIX: Use correct parameter name for IReadOnlyList ctor
                    priceRangeCalculator: ChartTypeProfileRegistry.Get(viewModel.ChartType).PriceRangeCalculator,
                    overrideMinPrice: yRange.Min,
                    overrideMaxPrice: yRange.Max,
                    priceScale: viewModel.PriceScale, modelAnalysis: viewModel.ModelAnalysis, attention: viewModel.AttentionSnapshot,
                    manualPanelRanges: viewModel.CreateManualPanelRangesSnapshot());
        }
    }

    private ChartDataSnapshot CreateHeikinAshiSnapshot(
        ChartViewModel viewModel,
        IReadOnlyDictionary<string, IIndicatorResult> indicatorResults,
        int effectiveVisibleCount,
        ChartLayoutContext layout,
        bool isTransition)
    {
        _heikinAshiBuffer.Clear();
        HeikinAshiConverter.Convert(viewModel.Candles, _heikinAshiBuffer);

        _convertedCandleCount = _heikinAshiBuffer.Count;
        effectiveVisibleCount = _visibleCandleCount;

        var yRange = ResolveManualYRange(viewModel);
        return new ChartDataSnapshot(
            _heikinAshiBuffer,
            viewModel.Symbol,
            viewModel.SelectedTimeFrame.ToString(),
            indicatorResults,
            viewModel.Indicators,
            _startIndex,
            effectiveVisibleCount,
            paddingTopPx: yRange.TopPad,
            paddingBottomPx: yRange.BottomPad,
            chartHeightPx: (decimal)layout.ChartArea.Height,
            chartType: ChartType.HeikinAshi,
            allCandles: _heikinAshiBuffer, // FIX: Use correct parameter name for IReadOnlyList ctor
            priceRangeCalculator: ChartTypeProfileRegistry.Get(ChartType.HeikinAshi).PriceRangeCalculator,
            overrideMinPrice: yRange.Min,
            overrideMaxPrice: yRange.Max,
            priceScale: viewModel.PriceScale, modelAnalysis: viewModel.ModelAnalysis, attention: viewModel.AttentionSnapshot,
            manualPanelRanges: viewModel.CreateManualPanelRangesSnapshot());
    }

    private void AdaptViewToTimeRange(ChartViewModel viewModel, IReadOnlyList<CoreCandleData> transformedCandles, DateTime endTime)
    {
        // Smoothly translates views when switching chart types by anchoring the RIGHT edge to the true time
        // while perfectly maintaining the exact Zoom Scale (VisibleUnits) to prevent UI distortion (zoom in/out bugs).

        if (transformedCandles.Count == 0 || endTime == DateTime.MaxValue)
        {
            _visibleCandleCount = 1;
            _startIndex = 0;
            return;
        }

        // Find the index of the candle that matches the RIGHT edge (endTime)
        int anchorIdx = -1;
        for (int i = transformedCandles.Count - 1; i >= 0; i--)
        {
            if (transformedCandles[i].Timestamp <= endTime)
            {
                anchorIdx = i;
                break;
            }
        }

        if (anchorIdx == -1) anchorIdx = 0;

        // Restore the exact mathematical zoom level using ITEM COUNT (invariant to coordinate families)
        double preferredVisibleUnits = _lastVisibleItemCount;
        if (IsStandardChart(_currentChartType))
        {
            preferredVisibleUnits *= GetTimeInterval(viewModel.SelectedTimeFrame).Ticks;
        }

        // WebAI Fix: Prevent astronomical zoom-outs (coordinate extrapolation bugs)
        // For Ticks (Standard), cap to 2x total data time. 
        // For Index (Special), cap to a tighter ratio (1.5x) to maintain visual clarity on transitions.
        double maxDurationUnits = IsStandardChart(_currentChartType)
            ? Math.Max(TimeSpan.FromDays(30).Ticks, (long)transformedCandles.Count * GetTimeInterval(viewModel.SelectedTimeFrame).Ticks * 2)
            : Math.Max(50, (double)transformedCandles.Count * 1.5);

        if (preferredVisibleUnits > maxDurationUnits) preferredVisibleUnits = maxDurationUnits;
        if (preferredVisibleUnits < 2) preferredVisibleUnits = 2; // Sanity minimum




        // Target End Unit (anchor to the right side, add a slight padding so candle isn't cut off)
        // WebAI Fix: If transferring into a TimeSeries map, the Viewport runs on raw absolute Ticks, not Array Indices.
        double targetEndUnit;
        if (IsStandardChart(_currentChartType))
        {
            long intervalTicks = GetTimeInterval(viewModel.SelectedTimeFrame).Ticks;
            targetEndUnit = transformedCandles[anchorIdx].Timestamp.Ticks + (intervalTicks / 2.0);
        }
        else
        {
            targetEndUnit = anchorIdx + 0.5;
        }

        double targetStartUnit = targetEndUnit - preferredVisibleUnits;

        // Removed soft left clamp. We want to preserve the right-aligned anchor (targetEndUnit).
        // If targetStartUnit is negative, the left half of the screen will naturally be empty, 
        // which perfectly simulates zooming out further than the available data.

        // WebAI Fix: Intentionally Force the range to securely mutate the Viewport bounds in one mathematical atomic wave.
        Viewport.ForceVisibleRange(targetStartUnit, targetEndUnit);

        // Update standard integer bounds for Snapshot slice generation
        _startIndex = Math.Max(0, (int)Math.Floor(targetStartUnit));
        _visibleCandleCount = (int)Math.Ceiling(preferredVisibleUnits + (targetStartUnit - _startIndex)) + 1;

        if (_startIndex + _visibleCandleCount > transformedCandles.Count)
        {
            _startIndex = Math.Max(0, transformedCandles.Count - Math.Max(1, _visibleCandleCount));
            if (_startIndex + _visibleCandleCount > transformedCandles.Count)
            {
                _visibleCandleCount = transformedCandles.Count - _startIndex;
            }
        }
    }

    /// <summary>
    /// Places the viewport of an index chart (Renko, Point and Figure, Three Line Break) where a manual scroll to the right ends: the right edge is the future end of the viewport,
    /// (blockCount - 1) + future offset, and the width of the previous view is kept. The width is never narrower than the one that keeps the newest block [blockCount - 1, blockCount)
    /// inside the view (future offset + 1) and never wider than the whole scrollable range. A previous width that is not a positive finite number (first load) falls back to
    /// <see cref="StockAnalyzer.Core.ChartConstants.DefaultVisibleCandleCount"/>.
    /// </summary>
    private void AnchorIndexViewToLatest(int blockCount)
    {
        if (blockCount <= 0)
        {
            _startIndex = 0;
            _visibleCandleCount = 1;
            return;
        }

        // The bounds of the viewport were set for this data at the top of AdjustSpecialChartView.
        double rightEnd = Viewport.FutureEndUnit;
        double minWidth = Math.Min(rightEnd, Math.Max(Viewport.MinVisibleDurationUnits, _currentFutureOffset + 1));
        double previousWidth = Viewport.VisibleEndUnit - Viewport.VisibleStartUnit;
        double width = double.IsFinite(previousWidth) && previousWidth > 0 ? previousWidth : StockAnalyzer.Core.ChartConstants.DefaultVisibleCandleCount;
        width = Math.Clamp(width, minWidth, rightEnd);

        // ForceVisibleRange fixes the scale of the new width; PanToLatest then moves the right edge to the future end.
        Viewport.ForceVisibleRange(0, width);
        Viewport.PanToLatest();

        SetSliceFromView(rightEnd - width, width, blockCount);
    }

    /// <summary>
    /// Sets the integer slice of the snapshot (_startIndex, _visibleCandleCount) for a view that starts at <paramref name="viewStart"/> and is <paramref name="visibleWidth"/> wide:
    /// the first block is the one that holds the left edge, the count reaches one block past the right edge and never goes beyond the last block. One block at least; no block gives (0, 1).
    /// </summary>
    private void SetSliceFromView(double viewStart, double visibleWidth, int blockCount)
    {
        if (blockCount <= 0)
        {
            _startIndex = 0;
            _visibleCandleCount = 1;
            return;
        }

        _startIndex = Math.Clamp((int)Math.Floor(viewStart), 0, blockCount - 1);
        _visibleCandleCount = Math.Max(1, Math.Min((int)Math.Ceiling(visibleWidth + (viewStart - _startIndex)) + 1, blockCount - _startIndex));
    }

    // A distance to the right bound smaller than this is the rounding noise of the pixel conversion: the view is at the bound, not beyond it (a correction would make it jitter every frame).
    private const double IndexViewBoundTolerance = 1e-9;

    /// <summary>The index charts whose view is anchored to the right bound (Kagi manages its own view).</summary>
    private static bool IsAnchoredIndexChart(ChartType chartType) => chartType is ChartType.Renko or ChartType.PointAndFigure or ChartType.ThreeLineBreak;

    /// <summary>
    /// True when the candles were replaced by those of another symbol or time frame: the candle list is a new one AND the symbol or time frame differs from the record. Both are needed:
    /// the symbol changes before the candles do, so a changed symbol with the old candles is not yet a replacement. A refresh of the same symbol never is.
    /// Pure; the record is written by <see cref="RecordDataSource"/>.
    /// </summary>
    private bool DetectReplacedSource(ChartViewModel viewModel)
    {
        string currentSymbol = viewModel.Symbol ?? "";
        string currentTimeFrame = viewModel.SelectedTimeFrame.ToString();
        return !ReferenceEquals(viewModel.Candles, _lastDataCandles)
            && (currentSymbol != _lastDataSymbol || currentTimeFrame != _lastDataTimeFrame);
    }

    private void SuspendRangeFit(ChartViewModel? owner)
    {
        if (owner == null || !ReferenceEquals(owner, _publishedRange?.Owner))
            _publishedRange = null;
        _rangeWasEligible = false;
        _rangeFitPending = false;
    }

    // A cap or timeframe notification can precede the replacement by several snapshots.
    // Advance the publication only when the corresponding candle list changes.
    private void ObserveRangePublication(ChartViewModel vm)
    {
        // RecordDataSource also runs on old-list snapshots with a newly selected symbol/frame.
        // Keep the source key attached to the publication until a new list actually arrives.
        var prior = _publishedRange.GetValueOrDefault();
        bool eligible = GetChartFamily(vm.ChartType) == ChartFamily.TimeSeries && !vm.IsSameAxisComparisonEnabled;
        // Direct assignments outside the loader retain their existing snapshot semantics.
        var (symbol, frame, cap) = vm.PublishedRange ?? (vm.Symbol, vm.SelectedTimeFrame, vm.MaxCandleCount);
        bool sameChart = eligible && _rangeWasEligible && ReferenceEquals(vm, prior.Owner)
            && vm.ChartType == _currentChartType && symbol == prior.Symbol && vm.Symbol == symbol;
        _rangeWasEligible = eligible;
        if (ReferenceEquals(vm.Candles, prior.Bars))
        {
            // Re-entry restores eligibility for the NEXT replacement. Never relabel the old
            // list with a requested cap or timeframe, or replay a previously pending fit.
            if (!ReferenceEquals(vm, prior.Owner)) SuspendRangeFit(vm);
            else if (!sameChart || vm.SelectedTimeFrame != prior.Frame) _rangeFitPending = false;
            return;
        }

        // Weekly and monthly durations can leave most of a daily plot empty even at the same cap.
        bool returningToDaily = frame == TimeframeType.Daily
            && prior.Frame is TimeframeType.Weekly or TimeframeType.Monthly;

        bool rangeShrank = frame == prior.Frame && cap < prior.Cap
            && prior.Bars is { } previous && vm.Candles.Count < previous.Count;
        _rangeFitPending = sameChart && (returningToDaily || rangeShrank)
            && cap > 0 && vm.Candles.Count <= cap
            && vm.Candles[0].Timestamp <= vm.Candles[^1].Timestamp;
        _publishedRange = (vm, vm.Candles, symbol, frame, cap);
    }

    private void RecordDataSource(ChartViewModel viewModel)
    {
        _lastDataSymbol = viewModel.Symbol ?? "";
        _lastDataTimeFrame = viewModel.SelectedTimeFrame.ToString();
        _lastDataCandles = viewModel.Candles;
    }

    /// <summary>
    /// Keeps the newest blocks in view after a refresh of the same symbol added blocks, but only when the view stood at the right bound before the refresh: both edges move by the number of
    /// ADDED blocks. A change of the future offset alone moves nothing (owner decision D-8). The state of the previous frame has to be read before the bounds are moved to the new data.
    /// </summary>
    private void FollowNewestBlocks(double previousRightEnd, double previousViewStart, double previousViewEnd, int previousBlockCount, int blockCount)
    {
        if (previousBlockCount < 1 || blockCount <= previousBlockCount || Viewport.ScreenBounds.Width <= 0)
        {
            return;
        }

        if (!double.IsFinite(previousRightEnd) || !double.IsFinite(previousViewStart) || !double.IsFinite(previousViewEnd)
            || Math.Abs(previousViewEnd - previousRightEnd) > IndexViewBoundTolerance)
        {
            return;
        }

        double shift = blockCount - previousBlockCount;
        Viewport.ForceVisibleRange(previousViewStart + shift, previousViewEnd + shift);
    }

    /// <summary>
    /// Keeps the right edge of an index chart (Renko, Three Line Break) inside the range a manual scroll is clamped to, (blockCount - 1) + future offset, when the bound moved
    /// to the left under a view that was at the old right end (fewer blocks after a data or parameter change, a smaller future offset). The width is kept; when it is wider than
    /// the whole range the view starts at the first block. Does nothing while the view is inside the bound, while the layout is not known or while there is no block.
    /// </summary>
    private void PullIndexViewBackInsideBounds(int blockCount)
    {
        if (blockCount < 1 || Viewport.ScreenBounds.Width <= 0)
        {
            return;
        }

        double rightEnd = Viewport.FutureEndUnit;
        double start = Viewport.VisibleStartUnit;
        double end = Viewport.VisibleEndUnit;
        double width = end - start;
        if (rightEnd <= 0 || !double.IsFinite(start) || !double.IsFinite(end) || !(width > 0) || end - rightEnd <= IndexViewBoundTolerance)
        {
            return;
        }

        Viewport.ForceVisibleRange(Math.Max(0d, rightEnd - width), rightEnd);
    }

    /// <summary>
    /// Adjusts _startIndex and _visibleCandleCount for special (non-time-based) charts.
    /// On data reload or chart-type switch (_needsViewAdaptation), adapts to the Viewport time range.
    /// Otherwise, simply clamps bounds to preserve user zoom/pan state.
    /// </summary>
    private void AdjustSpecialChartView(ChartViewModel viewModel, IReadOnlyList<CoreCandleData> transformedCandles, bool isTransition)
    {
        // The state of the previous frame, read BEFORE the bounds move to the new data: where the right bound was, where the view stood and how many blocks there were.
        double previousRightEnd = Viewport.FutureEndUnit;
        double previousViewStart = Viewport.VisibleStartUnit;
        double previousViewEnd = Viewport.VisibleEndUnit;
        int previousBlockCount = _lastIndexBlockCount;

        // Update true data bounds in Viewport based on converted count
        Viewport.SetDataBounds(0, Math.Max(1, transformedCandles.Count) - 1);
        // WebAI Fix: Set future offset for index charts so Pan/Zoom right-clamp works correctly.
        // Without this, _futureEndUnit == count-1 and any zoom clamps the chart to the left.
        Viewport.SetFutureOffsetUnits(_currentFutureOffset);

        if (_needsViewAdaptation || isTransition)
        {
            var newFamily = GetChartFamily(viewModel.ChartType);

            // WebAI Fix: Use "Full Range" for Index-Series on ACTUAL coordinate transitions (chart family switch)
            // ReverseWatch (Excluded) is an XY plot that NEVER supports zoom, so it MUST ALWAYS be forced to Full Range 
            // to ensure its PriceRangeCalculator sees all data points.
            if ((isTransition && newFamily == ChartFamily.IndexSeries) || newFamily == ChartFamily.Excluded)
            {
                _startIndex = 0;
                _visibleCandleCount = transformedCandles.Count;

                // Force viewport to cover the entire data set
                // WebAI Fix: Disable pinning to allow the chart to fill the screen from index 0 
                // without being shifted by the future offset margin.
                if (newFamily == ChartFamily.IndexSeries)
                {
                    Viewport.IsRightPinned = false;
                }

                double targetEnd = Math.Max(1, transformedCandles.Count);
                Viewport.ForceVisibleRange(0, targetEnd);


            }
            else if (_adaptationEndTime.HasValue && newFamily != ChartFamily.IndexSeries)
            {
                // Smoothly translate views when switching within the same family or time-based sync
                // WebAI Fix: NEVER call this for IndexSeries - time anchors don't map to index positions
                AdaptViewToTimeRange(viewModel, transformedCandles, _adaptationEndTime.Value);
            }
            else
            {
                // First load, symbol / time frame switch or parameter change of an index chart: anchor to the same right bound that manual scrolling clamps to.
                AnchorIndexViewToLatest(transformedCandles.Count);
            }

            // With no block there is nothing to anchor to: the request stays open (and the source is not recorded) until a frame with blocks completes it.
            if (transformedCandles.Count > 0)
            {
                _needsViewAdaptation = false;
                RecordDataSource(viewModel);
            }
        }
        else
        {
            // Normal operation: clamp to bounds (preserve user zoom/pan)
            // Both corrections run before the slice below is fixed, so that the snapshot of this frame and the viewport agree.
            FollowNewestBlocks(previousRightEnd, previousViewStart, previousViewEnd, previousBlockCount, transformedCandles.Count);

            // Point and Figure keeps its own overshoot rule (see UpdateSnapshot).
            if (viewModel.ChartType is ChartType.Renko or ChartType.ThreeLineBreak)
            {
                PullIndexViewBackInsideBounds(transformedCandles.Count);
            }

            if (transformedCandles.Count == 0)
            {
                _visibleCandleCount = 1;
                _startIndex = 0;
            }
            else
            {
                // WebAI Fix: Special chart bounds must include the Future Offset (maxOffset) 
                // to allow smooth right scrolling and visible right margins.
                // We use double-precision boundaries for clamping to prevent jitter.
                double effectiveTotalCount = transformedCandles.Count + _currentFutureOffset;

                // Validate _startIndex and _visibleCandleCount against effective bounds
                // but DO NOT force Viewport back to integer indices during normal operation.
                // This preserves sub-unit panning precision and eliminates jitter.

                double visibleDuration = Viewport.VisibleEndUnit - Viewport.VisibleStartUnit;
                if (visibleDuration > effectiveTotalCount) visibleDuration = effectiveTotalCount;
                if (visibleDuration < Viewport.MinVisibleDurationUnits) visibleDuration = Viewport.MinVisibleDurationUnits;

                double maxStart = effectiveTotalCount - visibleDuration;
                if (maxStart < 0) maxStart = 0;

                double currentStart = Viewport.VisibleStartUnit;
                if (currentStart > maxStart) currentStart = maxStart;
                if (currentStart < 0) currentStart = 0;

                // Update internal indices for SNAPSHOT creation (integer based). Snapshot indices don't include the future offset
                // (the renderer handles that via Transform) but they can go up to Count.
                SetSliceFromView(currentStart, visibleDuration, transformedCandles.Count);
            }
        }

        // REMOVED: Viewport.ForceVisibleRange(_startIndex, _startIndex + _visibleCandleCount - 1);
        // This was the cause of scrolling jitter as it snapped fractional panning back to integers.

        _lastIndexBlockCount = transformedCandles.Count;
    }

    private ChartDataSnapshot CreateRenkoSnapshot(
        ChartViewModel viewModel,
        IReadOnlyDictionary<string, IIndicatorResult> indicatorResults,
        int effectiveVisibleCount,
        ChartLayoutContext layout,
        bool isTransition)
    {
        bool needsReconvert = _renkoBuffer.Count == 0 ||
                              viewModel.Symbol != _lastRenkoSymbol ||
                              viewModel.SelectedTimeFrame.ToString() != _lastRenkoTimeFrame ||
                              viewModel.Candles.Count != _lastRenkoSourceCandleCount ||
                              viewModel.EffectiveRenkoBrickSize != _lastRenkoBrickSize ||
                              viewModel.RenkoRoundingMode != _lastRenkoRoundingMode ||
                              !ReferenceEquals(viewModel.RenkoDataAdapter, _lastRenkoDataAdapter) ||
                              (viewModel.RenkoDataAdapter != null && viewModel.RenkoDataAdapter.Count != _lastRenkoAdapterCount) ||
                              viewModel.RenkoShowMultiWavePatterns != _lastRenkoShowMultiWave ||
                              viewModel.RenkoShowGhostProjections != _lastRenkoShowGhost;

        if (needsReconvert)
        {
            _renkoBuffer.Clear();

            if (viewModel.RenkoDataAdapter != null)
            {
                int count = viewModel.RenkoDataAdapter.Count;
                var times = viewModel.RenkoDataAdapter.Timestamps.Span;
                var opens = viewModel.RenkoDataAdapter.Opens.Span;
                var highs = viewModel.RenkoDataAdapter.Highs.Span;
                var lows = viewModel.RenkoDataAdapter.Lows.Span;
                var closes = viewModel.RenkoDataAdapter.Closes.Span;
                var vols = viewModel.RenkoDataAdapter.Volumes.Span;

                // Pre-allocate capacity if needed
                if (_renkoBuffer.Capacity < count) _renkoBuffer.Capacity = count;

                for (int i = 0; i < count; i++)
                {
                    _renkoBuffer.Add(new CoreCandleData(times[i], opens[i], highs[i], lows[i], closes[i], vols[i]));
                }
            }
            else
            {
                RenkoConverter.Convert(viewModel.Candles, viewModel.EffectiveRenkoBrickSize, _renkoBuffer, (ChartRoundingMode)viewModel.RenkoRoundingMode);
            }

            _convertedCandleCount = _renkoBuffer.Count;

            // Execute Multi-Wave Pattern Engine on the whole buffer only if enabled
            IReadOnlyList<MultiWaveSignal>? mwSignals = null;
            if ((viewModel.RenkoShowMultiWavePatterns || viewModel.RenkoShowGhostProjections) && _renkoBuffer.Count > 0)
            {
                _mwEngine.Clear();
                foreach (var b in _renkoBuffer) _mwEngine.ProcessNextBlock(b);
                mwSignals = _mwEngine.Signals.ToArray(); // Materialize to a new array to prevent clearing
            }

            _lastRenkoSymbol = viewModel.Symbol;
            _lastRenkoTimeFrame = viewModel.SelectedTimeFrame.ToString();
            _lastRenkoSourceCandleCount = viewModel.Candles.Count;
            _lastRenkoBrickSize = viewModel.EffectiveRenkoBrickSize;
            _lastRenkoRoundingMode = viewModel.RenkoRoundingMode;
            _lastRenkoDataAdapter = viewModel.RenkoDataAdapter;
            _lastRenkoAdapterCount = viewModel.RenkoDataAdapter?.Count ?? -1;
            _lastRenkoShowMultiWave = viewModel.RenkoShowMultiWavePatterns;
            _lastRenkoShowGhost = viewModel.RenkoShowGhostProjections;
            _lastRenkoMwSignals = mwSignals;
        }

        _convertedCandleCount = _renkoBuffer.Count;

        // Adapt or clamp view
        AdjustSpecialChartView(viewModel, _renkoBuffer, isTransition);
        effectiveVisibleCount = _visibleCandleCount;

        var renkoY = ResolveManualYRange(viewModel);
        return new ChartDataSnapshot(
            _renkoBuffer,
            viewModel.Symbol,
            viewModel.SelectedTimeFrame.ToString(),
            indicatorResults,
            viewModel.Indicators,
            startIndex: _startIndex,
            count: effectiveVisibleCount,
            paddingTopPx: renkoY.TopPad,
            paddingBottomPx: renkoY.BottomPad,
            chartHeightPx: (decimal)layout.ChartArea.Height,
            minBrickSize: viewModel.EffectiveRenkoBrickSize,
            pnfAnalysis: null,
            multiWaveSignals: _lastRenkoMwSignals,
            allCandles: _renkoBuffer,
            chartType: ChartType.Renko,
            priceRangeCalculator: ChartTypeProfileRegistry.Get(ChartType.Renko).PriceRangeCalculator,
            overrideMinPrice: renkoY.Min,
            overrideMaxPrice: renkoY.Max,
            priceScale: viewModel.PriceScale, modelAnalysis: viewModel.ModelAnalysis, attention: viewModel.AttentionSnapshot,
            manualPanelRanges: viewModel.CreateManualPanelRangesSnapshot(),
            typedExportGeneration: viewModel.GetTypedBlockExportGeneration(ChartType.Renko, viewModel.RenkoDataAdapter));
    }




    private ChartDataSnapshot CreatePointAndFigureSnapshot(
        ChartViewModel viewModel,
        IReadOnlyDictionary<string, IIndicatorResult> indicatorResults,
        int effectiveVisibleCount,
        ChartLayoutContext layout,
        bool isTransition)
    {
        if (viewModel.EffectivePnfBoxSize <= 0 && viewModel.Candles.Count > 0)
        {
            viewModel.EffectivePnfBoxSize = AutoBoxSizeCalculator.Calculate(
                viewModel.PnfSizingMode,
                viewModel.Candles,
                viewModel.PnfBoxSize,
                viewModel.PnfAtrPeriod,
                viewModel.PnfAtrMultiplier,
                (ChartRoundingMode)viewModel.PnfRoundingMode,
                (AutoFallbackMode)viewModel.PnfFallbackMode,
                viewModel.Candles[^1].Close,
                viewModel.PnfBoxPercent);
        }

        bool needsReconvert = _pnfBuffer.Count == 0 ||
                              viewModel.Symbol != _lastPnfSymbol ||
                              viewModel.SelectedTimeFrame.ToString() != _lastPnfTimeFrame ||
                              viewModel.Candles.Count != _lastPnfSourceCandleCount ||
                              viewModel.EffectivePnfBoxSize != _lastPnfBoxSize ||
                              viewModel.PnfReversal != _lastPnfReversal ||
                              viewModel.PnfRoundingMode != _lastPnfRoundingMode ||
                              !ReferenceEquals(viewModel.PnfDataAdapter, _lastPnfDataAdapter) ||
                              (viewModel.PnfDataAdapter != null && viewModel.PnfDataAdapter.Count != _lastPnfAdapterCount) ||
                              !ReferenceEquals(indicatorResults, _lastPnfIndicatorResults) ||
                              viewModel.PnfShowMultiWavePatterns != _lastPnfShowMultiWave ||
                              viewModel.PnfShowGhostProjections != _lastPnfShowGhost;

        if (needsReconvert)
        {
            _pnfBuffer.Clear();
            _pnfDatesBuffer.Clear();

            if (viewModel.PnfDataAdapter != null)
            {
                int count = viewModel.PnfDataAdapter.Count;
                var times = viewModel.PnfDataAdapter.Timestamps.Span;
                var opens = viewModel.PnfDataAdapter.Opens.Span;
                var highs = viewModel.PnfDataAdapter.Highs.Span;
                var lows = viewModel.PnfDataAdapter.Lows.Span;
                var closes = viewModel.PnfDataAdapter.Closes.Span;
                var vols = viewModel.PnfDataAdapter.Volumes.Span;

                if (_pnfBuffer.Capacity < count) _pnfBuffer.Capacity = count;

                for (int i = 0; i < count; i++)
                {
                    _pnfBuffer.Add(new CoreCandleData(times[i], opens[i], highs[i], lows[i], closes[i], vols[i]));
                }

                _pnfDatesBuffer.AddRange(viewModel.PnfDataAdapter.ElementDates.Span);
            }
            else
            {
                PointAndFigureConverter.Convert(
                    viewModel.Candles, viewModel.EffectivePnfBoxSize, viewModel.PnfReversal, _pnfBuffer, (ChartRoundingMode)viewModel.PnfRoundingMode, _pnfDatesBuffer);
            }

            _convertedCandleCount = _pnfBuffer.Count;

            // Try to retrieve pre-calculated P&F analysis from indicator CustomData
            PnfAnalysisResult? pnfAnalysis = null;
            if (indicatorResults != null)
            {
                var pnfIndicator = indicatorResults.Values.FirstOrDefault(r => r.CustomData is PnfAnalysisResult);
                if (pnfIndicator != null)
                {
                    pnfAnalysis = (PnfAnalysisResult)pnfIndicator.CustomData!;
                }
            }

            // Fallback to manual analysis only if indicator is not present
            if (pnfAnalysis == null)
            {
                pnfAnalysis = PointAndFigurePatternEngine.Analyze(_pnfBuffer, viewModel.EffectivePnfBoxSize, _pnfSignalsBuffer, _pnfActiveLinesBuffer);
            }

            // Execute Multi-Wave Pattern Engine on P&F blocks
            IReadOnlyList<MultiWaveSignal>? mwSignals = null;
            if ((viewModel.PnfShowMultiWavePatterns || viewModel.PnfShowGhostProjections) && _pnfBuffer.Count > 0)
            {
                _mwEngine.Clear();
                foreach (var b in _pnfBuffer) _mwEngine.ProcessNextBlock(b);
                mwSignals = _mwEngine.Signals.ToArray(); // Materialize to a new array to prevent clearing
            }

            _lastPnfSymbol = viewModel.Symbol;
            _lastPnfTimeFrame = viewModel.SelectedTimeFrame.ToString();
            _lastPnfSourceCandleCount = viewModel.Candles.Count;
            _lastPnfBoxSize = viewModel.EffectivePnfBoxSize;
            _lastPnfReversal = viewModel.PnfReversal;
            _lastPnfRoundingMode = viewModel.PnfRoundingMode;
            _lastPnfDataAdapter = viewModel.PnfDataAdapter;
            _lastPnfAdapterCount = viewModel.PnfDataAdapter?.Count ?? -1;
            _lastPnfIndicatorResults = indicatorResults;
            _lastPnfAnalysis = pnfAnalysis;
            _lastPnfShowMultiWave = viewModel.PnfShowMultiWavePatterns;
            _lastPnfShowGhost = viewModel.PnfShowGhostProjections;
            _lastPnfMwSignals = mwSignals;
        }

        _convertedCandleCount = _pnfBuffer.Count;

        // Adapt or clamp view
        AdjustSpecialChartView(viewModel, _pnfBuffer, isTransition);
        effectiveVisibleCount = _visibleCandleCount;

        var pnfY = ResolveManualYRange(viewModel);
        return new ChartDataSnapshot(
            _pnfBuffer,
            viewModel.Symbol,
            viewModel.SelectedTimeFrame.ToString(),
            indicatorResults,
            viewModel.Indicators,
            startIndex: _startIndex,
            count: effectiveVisibleCount,
            paddingTopPx: pnfY.TopPad,
            paddingBottomPx: pnfY.BottomPad,
            chartHeightPx: (decimal)layout.ChartArea.Height,
            minBrickSize: viewModel.EffectivePnfBoxSize,
            maxBrickSize: viewModel.EffectivePnfBoxSize,
            pnfAnalysis: _lastPnfAnalysis,
            multiWaveSignals: _lastPnfMwSignals,
            allCandles: _pnfBuffer,
            chartType: ChartType.PointAndFigure,
            // FR-PNF-02: ボックスサイズに基づくマージン込み価格範囲（最高値+1ボックス、最安値はスナップ切り捨て）
            priceRangeCalculator: PnfProfile.GetPriceRangeCalculator(viewModel.EffectivePnfBoxSize),
            overrideMinPrice: pnfY.Min,
            overrideMaxPrice: pnfY.Max,
            priceScale: viewModel.PriceScale, modelAnalysis: viewModel.ModelAnalysis, attention: viewModel.AttentionSnapshot,
            elementDates: SharedDatesOrNull(_pnfDatesBuffer, _pnfBuffer.Count, ref _pnfDatesShared),
            manualPanelRanges: viewModel.CreateManualPanelRangesSnapshot(),
            typedExportGeneration: CapturePnfExportGeneration(viewModel));
    }

    /// <summary>
    /// The parallel dates as an immutable array when they match the element count; otherwise null (no wrong dates are ever shown).
    /// The array of the previous frame is handed out again while the dates are unchanged (zoom, scroll and hover rebuild the snapshot with the same
    /// elements), so a frame allocates the 16 bytes per element only when the elements change.
    /// </summary>
    private static IReadOnlyList<ElementDates>? SharedDatesOrNull(List<ElementDates> dates, int elementCount, ref ImmutableArray<ElementDates> shared)
    {
        if (dates.Count != elementCount)
        {
            shared = default;
            return null;
        }

        var current = CollectionsMarshal.AsSpan(dates);
        if (shared.IsDefault || !shared.AsSpan().SequenceEqual(current))
        {
            shared = ImmutableArray.Create(current);
        }

        return shared;
    }

    private ChartDataSnapshot CreateKagiSnapshot(
        ChartViewModel viewModel,
        IReadOnlyDictionary<string, IIndicatorResult> indicatorResults,
        int effectiveVisibleCount,
        ChartLayoutContext layout,
        bool isTransition)
    {
        bool needsReconvert = _kagiBuffer.Count == 0 ||
                              viewModel.Symbol != _lastKagiSymbol ||
                              viewModel.SelectedTimeFrame.ToString() != _lastKagiTimeFrame ||
                              viewModel.Candles.Count != _lastKagiSourceCandleCount ||
                              viewModel.KagiReversalAmount != _lastKagiReversalAmount ||
                              viewModel.KagiReversalMode != _lastKagiReversalMode ||
                              viewModel.KagiAtrPeriod != _lastKagiAtrPeriod ||
                              viewModel.KagiAtrMultiplier != _lastKagiAtrMultiplier ||
                              viewModel.KagiRoundingMode != _lastKagiRoundingMode ||
                              viewModel.KagiFallbackMode != _lastKagiFallbackMode ||
                              !ReferenceEquals(viewModel.KagiDataAdapter, _lastKagiDataAdapter) ||
                              (viewModel.KagiDataAdapter != null && viewModel.KagiDataAdapter.Count != _lastKagiAdapterCount) ||
                              viewModel.KagiInitialColumn != _lastKagiInitialColumn ||
                              viewModel.KagiShowMultiWavePatterns != _lastKagiShowMultiWave ||
                              viewModel.KagiShowGhostProjections != _lastKagiShowGhost;

        if (needsReconvert)
        {
            _kagiBuffer.Clear();
            _kagiDatesBuffer.Clear();

            if (viewModel.KagiDataAdapter != null)
            {
                int count = viewModel.KagiDataAdapter.Count;
                var times = viewModel.KagiDataAdapter.Timestamps.Span;
                var opens = viewModel.KagiDataAdapter.Opens.Span;
                var highs = viewModel.KagiDataAdapter.Highs.Span;
                var lows = viewModel.KagiDataAdapter.Lows.Span;
                var closes = viewModel.KagiDataAdapter.Closes.Span;
                var vols = viewModel.KagiDataAdapter.Volumes.Span;

                if (_kagiBuffer.Capacity < count) _kagiBuffer.Capacity = count;

                for (int i = 0; i < count; i++)
                {
                    _kagiBuffer.Add(new CoreCandleData(times[i], opens[i], highs[i], lows[i], closes[i], vols[i]));
                }

                _kagiDatesBuffer.AddRange(viewModel.KagiDataAdapter.ElementDates.Span);
            }
            else
            {
                var kagiType = viewModel.KagiReversalMode switch
                {
                    ChartSizingMode.Percentage => KagiConverter.ReversalType.Percent,
                    ChartSizingMode.AutoAtr => KagiConverter.ReversalType.ATR,
                    _ => KagiConverter.ReversalType.Fixed
                };

                KagiConverter.Convert(
                    viewModel.Candles,
                    viewModel.KagiReversalAmount,
                    kagiType,
                    viewModel.KagiAtrPeriod,
                    viewModel.KagiAtrMultiplier,
                    (ChartRoundingMode)viewModel.KagiRoundingMode,
                    (AutoFallbackMode)viewModel.KagiFallbackMode,
                    _kagiIntermediateBuffer,
                    _kagiDatesBuffer);

                if (_kagiBuffer.Capacity < _kagiIntermediateBuffer.Count) _kagiBuffer.Capacity = _kagiIntermediateBuffer.Count;
                for (int i = 0; i < _kagiIntermediateBuffer.Count; i++)
                {
                    var c = _kagiIntermediateBuffer[i];
                    // IMPORTANT: MultiWavePatternEngine requires real High/Low prices to calculate targets.
                    // We use Volume to store the IsYang (State) flag for the KagiRenderer.
                    _kagiBuffer.Add(new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.IsYang ? 1L : 0L));
                }
            }

            _convertedCandleCount = _kagiBuffer.Count;
            viewModel.ConvertedKagiCandles = _kagiBuffer;

            // Calculate total Columns for viewport adjustment & build ColumnMap
            _kagiColumnMapBuffer.Clear();
            KagiColumns.BuildColumnMap(_kagiBuffer, viewModel.KagiInitialColumn, _kagiColumnMapBuffer);
            _lastKagiTotalColumns = _kagiBuffer.Count > 0
                ? _kagiColumnMapBuffer[^1] - viewModel.KagiInitialColumn + 1
                : 0;
            _lastKagiColumnMapArray = _kagiColumnMapBuffer.ToArray();

            // Execute Multi-Wave Pattern Engine
            IReadOnlyList<MultiWaveSignal>? mwSignals = null;
            if ((viewModel.KagiShowMultiWavePatterns || viewModel.KagiShowGhostProjections) && _kagiBuffer.Count > 0)
            {
                _mwEngine.Clear();
                foreach (var b in _kagiBuffer) _mwEngine.ProcessNextBlock(b);
                mwSignals = _mwEngine.Signals.ToArray(); // Materialize to a new array to prevent clearing
            }

            _lastKagiSymbol = viewModel.Symbol;
            _lastKagiTimeFrame = viewModel.SelectedTimeFrame.ToString();
            _lastKagiSourceCandleCount = viewModel.Candles.Count;
            _lastKagiReversalAmount = viewModel.KagiReversalAmount;
            _lastKagiReversalMode = viewModel.KagiReversalMode;
            _lastKagiAtrPeriod = viewModel.KagiAtrPeriod;
            _lastKagiAtrMultiplier = viewModel.KagiAtrMultiplier;
            _lastKagiRoundingMode = viewModel.KagiRoundingMode;
            _lastKagiFallbackMode = viewModel.KagiFallbackMode;
            _lastKagiDataAdapter = viewModel.KagiDataAdapter;
            _lastKagiAdapterCount = viewModel.KagiDataAdapter?.Count ?? -1;
            _lastKagiInitialColumn = viewModel.KagiInitialColumn;
            _lastKagiShowMultiWave = viewModel.KagiShowMultiWavePatterns;
            _lastKagiShowGhost = viewModel.KagiShowGhostProjections;
            _lastKagiMwSignals = mwSignals;
        }

        _convertedCandleCount = _kagiBuffer.Count;
        viewModel.ConvertedKagiCandles = _kagiBuffer;

        int totalColumns = _lastKagiTotalColumns;

        // Kagi-specific viewport management: uses totalColumns (not segment count) for scroll bounds.
        // Cannot use AdjustSpecialChartView because it clamps against segment count, which is much 
        // larger than totalColumns and would allow scrolling past the actual Kagi data.
        int safeColumns = Math.Max(1, totalColumns);
        Viewport.SetDataBounds(0, safeColumns - 1);
        Viewport.SetFutureOffsetUnits(_currentFutureOffset);

        if (_needsViewAdaptation || isTransition)
        {
            var newFamily = GetChartFamily(viewModel.ChartType);
            if ((isTransition && newFamily == ChartFamily.IndexSeries) || newFamily == ChartFamily.Excluded)
            {
                Viewport.IsRightPinned = false;
            }
            Viewport.ForceVisibleRange(0, safeColumns);
            _needsViewAdaptation = false;
        }
        else
        {
            // Normal operation: clamp viewport to column-based bounds
            double effectiveTotal = safeColumns + _currentFutureOffset;
            double visibleDuration = Viewport.VisibleEndUnit - Viewport.VisibleStartUnit;
            if (visibleDuration > effectiveTotal) visibleDuration = effectiveTotal;
            if (visibleDuration < 2) visibleDuration = 2;

            double maxStart = effectiveTotal - visibleDuration;
            if (maxStart < 0) maxStart = 0;

            double currentStart = Viewport.VisibleStartUnit;
            if (currentStart > maxStart) currentStart = maxStart;
            if (currentStart < 0) currentStart = 0;

            // Only force if out of bounds to preserve sub-unit panning precision
            if (Viewport.VisibleStartUnit < 0 || Viewport.VisibleEndUnit > effectiveTotal)
            {
                Viewport.ForceVisibleRange(currentStart, currentStart + visibleDuration);
            }
        }

        // Kagi always renders ALL segments regardless of viewport zoom
        _startIndex = 0;
        _visibleCandleCount = _kagiBuffer.Count;
        effectiveVisibleCount = _visibleCandleCount;

        // Calculate absolute column index for the visible start
        int initialColumn = 0;
        for (int i = 1; i <= _startIndex && i < _kagiBuffer.Count; i++)
        {
            var curr = _kagiBuffer[i];
            var prev = _kagiBuffer[i - 1];
            bool currUp = curr.Close >= curr.Open;
            bool prevUp = prev.Close >= prev.Open;
            if (currUp != prevUp)
            {
                initialColumn++;
            }
        }
        viewModel.KagiInitialColumn = initialColumn;

        var kagiY = ResolveManualYRange(viewModel);
        return new ChartDataSnapshot(
            candles: _kagiBuffer,
            symbol: viewModel.Symbol,
            timeframe: viewModel.SelectedTimeFrame.ToString(),
            indicatorResults: indicatorResults,
            indicatorSettings: viewModel.Indicators,
            startIndex: _startIndex,
            count: effectiveVisibleCount,
            paddingTopPx: kagiY.TopPad,
            paddingBottomPx: kagiY.BottomPad,
            chartHeightPx: (decimal)layout.ChartArea.Height,
            minBrickSize: viewModel.EffectiveKagiReversalAmount,
            maxBrickSize: viewModel.EffectiveKagiReversalAmount,
            pnfAnalysis: null,
            multiWaveSignals: _lastKagiMwSignals,
            allPnfCandles: _kagiBuffer,
            chartType: ChartType.Kagi,
            threeLineBreakCount: null,
            priceRangeCalculator: ChartTypeProfileRegistry.Get(ChartType.Kagi).PriceRangeCalculator,
            renderingMetadata: null,
            comparisonSeries: null,
            overrideMinPrice: kagiY.Min,
            overrideMaxPrice: kagiY.Max,
            visibleCandleCount: effectiveVisibleCount,
            kagiColumnMap: _lastKagiColumnMapArray ?? _kagiColumnMapBuffer.ToArray(),
            priceScale: viewModel.PriceScale, modelAnalysis: viewModel.ModelAnalysis, attention: viewModel.AttentionSnapshot,
            elementDates: SharedDatesOrNull(_kagiDatesBuffer, _kagiBuffer.Count, ref _kagiDatesShared),
            manualPanelRanges: viewModel.CreateManualPanelRangesSnapshot(),
            typedExportGeneration: CaptureKagiExportGeneration(viewModel, initialColumn));
    }

    private static TypedChartExportGeneration? CapturePnfExportGeneration(ChartViewModel viewModel)
    {
        var generation = viewModel.GetTypedBlockExportGeneration(ChartType.PointAndFigure, viewModel.PnfDataAdapter);
        // Freeze appearance with this source/viewport snapshot, never at the later export call.
        return generation is null ? null : generation with
        {
            Spec = generation.Spec with
            {
                PnfAppearance = new(viewModel.PnfBullishColor.ToIndicatorColor(), viewModel.PnfBearishColor.ToIndicatorColor()),
            },
        };
    }

    private static TypedChartExportGeneration? CaptureKagiExportGeneration(ChartViewModel viewModel, int initialColumn)
    {
        var generation = viewModel.GetTypedBlockExportGeneration(ChartType.Kagi, viewModel.KagiDataAdapter);
        // The horizontal offset was used for this snapshot's column map, not for the numeric strategy.
        return generation is null ? null : generation with
        {
            Spec = generation.Spec with
            {
                InitialColumn = initialColumn,
                KagiAppearance = new(viewModel.KagiBullishColor.ToIndicatorColor(),
                    viewModel.KagiBearishColor.ToIndicatorColor(), viewModel.KagiLineThickness),
            },
        };
    }

    private ChartDataSnapshot CreateRelativePerformanceSnapshot(
        ChartViewModel viewModel,
        IReadOnlyDictionary<string, IIndicatorResult> indicatorResults,
        int effectiveVisibleCount,
        ChartLayoutContext layout,
        bool isTransition)
    {
        try
        {
            _standardCandleBuffer.Clear();
            if (_standardCandleBuffer.Capacity < viewModel.Candles.Count) _standardCandleBuffer.Capacity = viewModel.Candles.Count;
            foreach (var c in viewModel.Candles)
            {
                _standardCandleBuffer.Add(new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume));
            }

            _convertedCandleCount = _standardCandleBuffer.Count;
            decimal globalMin = decimal.MaxValue;
            decimal globalMax = decimal.MinValue;
            int safeStart = Math.Max(0, _startIndex);
            int visibleSliceCount = Math.Min(_visibleCandleCount, _standardCandleBuffer.Count - safeStart);
            if (visibleSliceCount <= 0) visibleSliceCount = 0;
            effectiveVisibleCount = visibleSliceCount;

            if (viewModel.ComparisonData != null)
            {
                var priceCalc = new ComparisonPriceRangeCalculator(viewModel.ComparisonData, _startIndex, viewModel.ComparisonMode, viewModel.ComparisonZScorePeriod);
                var comparisonSeries = new Dictionary<string, decimal?[]>();
                var comparisonData = viewModel.ComparisonData;
                var renderingMetadata = new Dictionary<string, string>();
                var symbols = comparisonData.Series.Keys.OrderBy(s => s).ToList();

                // The mode formulas live in ComparisonSeriesCalculator (shared with the MCP tool); this method keeps only the chart's own concerns.
                var calculated = ComparisonSeriesCalculator.Calculate(comparisonData, safeStart, visibleSliceCount, viewModel.ComparisonMode, viewModel.ComparisonZScorePeriod);

                foreach (var symbol in symbols)
                {
                    viewModel.SeriesColorIndex.GetOrAdd(symbol);
                    var series = comparisonData.Series[symbol];
                    if (series == null || series.Length == 0) continue;

                    // A window that runs past the aligned timeline keeps its full length; the missing bars stay undefined.
                    decimal?[] buffer = calculated.Series[symbol].Values;
                    if (buffer.Length != visibleSliceCount)
                    {
                        var padded = new decimal?[visibleSliceCount];
                        Array.Copy(buffer, padded, buffer.Length);
                        buffer = padded;
                    }

                    bool isStaticBase = (viewModel.ComparisonMode == ComparisonMode.Ratio || viewModel.ComparisonMode == ComparisonMode.Spread) && symbol == comparisonData.PrimarySymbol;
                    decimal? lastVisibleValue = null;
                    for (int i = 0; i < buffer.Length; i++)
                    {
                        if (buffer[i] is not { } val) continue;

                        lastVisibleValue = val;
                        if (!isStaticBase)
                        {
                            if (val < globalMin) globalMin = val;
                            if (val > globalMax) globalMax = val;
                        }
                    }

                    comparisonSeries[symbol] = buffer;

                    if (lastVisibleValue.HasValue)
                    {
                        renderingMetadata[symbol] = DisplayFormat.ComparisonValue(viewModel.ComparisonMode, lastVisibleValue.Value);
                    }
                }

                var rpY = ResolveManualYRange(
                    viewModel,
                    defaultTopPad: (decimal)layout.MarginTop,
                    defaultBottomPad: (decimal)layout.MarginBottom,
                    defaultOverrideMin: globalMin != decimal.MaxValue ? globalMin : null,
                    defaultOverrideMax: globalMax != decimal.MinValue ? globalMax : null);

                return new ChartDataSnapshot(
                    _standardCandleBuffer,
                    viewModel.Symbol,
                    viewModel.SelectedTimeFrame.ToString(),
                    indicatorResults,
                    viewModel.Indicators,
                    _startIndex,
                    effectiveVisibleCount,
                    paddingTopPx: rpY.TopPad,
                    paddingBottomPx: rpY.BottomPad,
                    chartHeightPx: (decimal)layout.ChartArea.Height,
                    chartType: viewModel.ChartType,
                    priceRangeCalculator: priceCalc,
                    renderingMetadata: renderingMetadata,
                    comparisonSeries: comparisonSeries,
                    overrideMinPrice: rpY.Min,
                    overrideMaxPrice: rpY.Max,
                    priceScale: viewModel.PriceScale, modelAnalysis: viewModel.ModelAnalysis, attention: viewModel.AttentionSnapshot,
                    manualPanelRanges: viewModel.CreateManualPanelRangesSnapshot());
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[ComparisonChart] Snapshot creation failed: {Message}", ex.Message);
            System.Diagnostics.Debug.WriteLine($"[ComparisonChart] Snapshot creation failed: {ex.Message}");
        }

        // FALLBACK: Return standard candle snapshot if comparison fails or is missing
        var fallbackY = ResolveManualYRange(viewModel);
        return new ChartDataSnapshot(
            _standardCandleBuffer,
            viewModel.Symbol,
            viewModel.SelectedTimeFrame.ToString(),
            indicatorResults,
            viewModel.Indicators,
            _startIndex,
            effectiveVisibleCount,
            paddingTopPx: fallbackY.TopPad,
            paddingBottomPx: fallbackY.BottomPad,
            chartHeightPx: (decimal)layout.ChartArea.Height,
            chartType: viewModel.ChartType,
            allCandles: _standardCandleBuffer,
            priceRangeCalculator: StandardPriceRangeCalculator.Instance,
            overrideMinPrice: fallbackY.Min,
            overrideMaxPrice: fallbackY.Max,
            priceScale: viewModel.PriceScale, modelAnalysis: viewModel.ModelAnalysis, attention: viewModel.AttentionSnapshot,
            manualPanelRanges: viewModel.CreateManualPanelRangesSnapshot());
    }

    private ChartDataSnapshot CreateSameAxisComparisonSnapshot(
        ChartViewModel viewModel,
        Core.Rendering.PreparedNormalizedComparison cmp,
        IReadOnlyDictionary<string, IIndicatorResult> indicatorResults,
        ChartLayoutContext layout)
    {
        _standardCandleBuffer.Clear();
        if (_standardCandleBuffer.Capacity < cmp.Dates.Count)
        {
            _standardCandleBuffer.Capacity = cmp.Dates.Count;
        }

        decimal flatFallback = cmp.Unit == Core.Rendering.ChartNormalizationMode.Index100 ? 100m : 0m;
        var primarySeries = cmp.Series[0];
        var effectivePrimary = cmp.DisplayMember(0);

        for (int t = 0; t < cmp.Dates.Count; t++)
        {
            DateOnly dt = cmp.Dates[t];
            if (effectivePrimary.At(dt) is { } bar)
            {
                _standardCandleBuffer.Add(new CoreCandleData(bar.Timestamp, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume));
            }
            else
            {
                _standardCandleBuffer.Add(new CoreCandleData(dt.ToDateTime(TimeOnly.MinValue), flatFallback, flatFallback, flatFallback, flatFallback, 0L));
            }
        }

        _convertedCandleCount = _standardCandleBuffer.Count;
        int safeStart = Math.Clamp(_startIndex, 0, Math.Max(0, _standardCandleBuffer.Count - 1));
        int visibleSliceCount = Math.Min(_visibleCandleCount, _standardCandleBuffer.Count - safeStart);
        if (visibleSliceCount < 0) visibleSliceCount = 0;

        decimal globalMin = decimal.MaxValue;
        decimal globalMax = decimal.MinValue;
        for (int m = 0; m < cmp.Series.Count; m++)
        {
            var member = cmp.Series[m];
            if (!member.Visible || member.Omission is not null) continue;
            var effectiveMember = cmp.DisplayMember(m);
            bool usesHighLow = member.Chart.ChartType is ChartType.Candlestick or ChartType.HeikinAshi or ChartType.OHLCBar or ChartType.Invisible;

            for (int k = 0; k < visibleSliceCount; k++)
            {
                DateOnly dt = cmp.Dates[safeStart + k];
                if (effectiveMember.At(dt) is not { } bar) continue;
                decimal hi = usesHighLow ? bar.High : bar.Close;
                decimal lo = usesHighLow ? bar.Low : bar.Close;
                if (hi > globalMax) globalMax = hi;
                if (lo < globalMin) globalMin = lo;
            }
        }

        if (globalMin == decimal.MaxValue || globalMax == decimal.MinValue)
        {
            globalMin = flatFallback - 1m;
            globalMax = flatFallback + 1m;
        }
        else if (globalMin == globalMax)
        {
            globalMin -= 1m;
            globalMax += 1m;
        }

        // Already calculated against actual member candles and mapped onto this comparison generation, never the host gap buffer.
        IReadOnlyDictionary<string, IIndicatorResult> scaledResults = viewModel.ComparisonOutputs;

        var yRange = ResolveManualYRange(
            viewModel,
            defaultTopPad: StandardPricePaddingPx,
            defaultBottomPad: StandardPricePaddingPx,
            defaultOverrideMin: globalMin,
            defaultOverrideMax: globalMax);

        return new ChartDataSnapshot(
            _standardCandleBuffer,
            viewModel.Symbol,
            viewModel.SelectedTimeFrame.ToString(),
            scaledResults,
            viewModel.Indicators,
            safeStart,
            _visibleCandleCount,
            paddingTopPx: yRange.TopPad,
            paddingBottomPx: yRange.BottomPad,
            chartHeightPx: (decimal)layout.ChartArea.Height,
            chartType: viewModel.ChartType,
            allCandles: _standardCandleBuffer,
            priceRangeCalculator: ChartTypeProfileRegistry.Get(viewModel.ChartType).PriceRangeCalculator,
            overrideMinPrice: yRange.Min,
            overrideMaxPrice: yRange.Max,
            priceScale: viewModel.PriceScale,
            modelAnalysis: viewModel.ModelAnalysis,
            attention: viewModel.AttentionSnapshot,
            manualPanelRanges: viewModel.CreateManualPanelRangesSnapshot())
        {
            SameAxisComparison = cmp,
            ComparisonSavedDrawings = viewModel.ComparisonSavedDrawings,
        };
    }

    private ChartDataSnapshot CreateThreeLineBreakSnapshot(
        ChartViewModel viewModel,
        IReadOnlyDictionary<string, IIndicatorResult> indicatorResults,
        int effectiveVisibleCount,
        ChartLayoutContext layout,
        bool isTransition)
    {
        bool needsReconvert = _tlbBuffer.Count == 0 ||
                             viewModel.Symbol != _lastSymbol ||
                             viewModel.SelectedTimeFrame.ToString() != _lastTimeFrame ||
                             viewModel.Candles.Count != _lastSourceCandleCount ||
                             !ReferenceEquals(viewModel.Candles, _lastTlbSourceCandles) ||
                             viewModel.ThreeLineBreakLineCount != _lastTlbLineCount ||
                             viewModel.ThreeLineBreakMinMove != _lastTlbMinMove;

        if (needsReconvert)
        {
            var source = viewModel.Candles;
            int lineCount = viewModel.ThreeLineBreakLineCount;
            decimal minimumMove = viewModel.ThreeLineBreakMinMove;
            ThreeLineBreakConverter.ConvertToCoreCandleData(source, _tlbBuffer, _tlbBlockBuffer, lineCount, minimumMove);
            _typedTlbGeneration = new TypedChartExportGeneration(
                new(ChartType.ThreeLineBreak, StockAnalyzer.Core.Rendering.ChartRenderAxisKind.Index,
                    LineCount: lineCount, MinimumMove: minimumMove, Tolerance: StockAnalyzer.Core.ChartConstants.ThreeLineBreakTrendThreshold,
                    ParameterOrigin: "GuiSnapshot"),
                source)
            {
                SourceOwner = viewModel,
                CanPublish = () => viewModel.ChartType == ChartType.ThreeLineBreak
                    && ReferenceEquals(viewModel.Candles, source)
                    && viewModel.ThreeLineBreakLineCount == lineCount
                    && viewModel.ThreeLineBreakMinMove == minimumMove,
            };

            _lastSymbol = viewModel.Symbol;
            _lastTimeFrame = viewModel.SelectedTimeFrame.ToString();
            _lastSourceCandleCount = viewModel.Candles.Count;
            _lastTlbSourceCandles = source;
            _lastTlbLineCount = lineCount;
            _lastTlbMinMove = minimumMove;

            // Invalidate indicator cache if blocks changed
            _lastAlignedResults = null;
            _lastSourceIndicatorResults = null;
        }

        _convertedCandleCount = _tlbBuffer.Count;

        // Adapt or clamp view
        AdjustSpecialChartView(viewModel, _tlbBuffer, isTransition);
        effectiveVisibleCount = _visibleCandleCount;

        // Execute Multi-Wave Pattern Engine
        IReadOnlyList<MultiWaveSignal>? mwSignals = null;
        if ((viewModel.TlbShowMultiWavePatterns || viewModel.TlbShowGhostProjections) && _tlbBuffer.Count > 0)
        {
            _mwEngine.Clear();
            foreach (var b in _tlbBuffer) _mwEngine.ProcessNextBlock(b);
            mwSignals = _mwEngine.Signals.ToArray(); // Materialize to a new array to prevent clearing
        }

        // Phase 5: Zero-Allocation Indicator Alignment Cache
        // Only re-align if indicator results changed or blocks were re-converted
        if (_lastAlignedResults == null || !ReferenceEquals(indicatorResults, _lastSourceIndicatorResults))
        {
            int[] blockToCandleMapping = CalculateIndexMapping(_tlbBuffer, viewModel.Candles);
            _lastAlignedResults = AlignIndicatorsToIndexBased(indicatorResults, _tlbBuffer, viewModel.Candles, blockToCandleMapping);
            _lastSourceIndicatorResults = indicatorResults;
        }

        var tlbY = ResolveManualYRange(viewModel);
        return new ChartDataSnapshot(
            _tlbBuffer,
            viewModel.Symbol,
            viewModel.SelectedTimeFrame.ToString(),
            _lastAlignedResults,
            viewModel.Indicators,
            startIndex: _startIndex,
            count: effectiveVisibleCount,
            paddingTopPx: tlbY.TopPad,
            paddingBottomPx: tlbY.BottomPad,
            chartHeightPx: (decimal)layout.ChartArea.Height,
            pnfAnalysis: null,
            multiWaveSignals: mwSignals,
            allCandles: _tlbBuffer,
            chartType: ChartType.ThreeLineBreak,
            priceRangeCalculator: ChartTypeProfileRegistry.Get(ChartType.ThreeLineBreak).PriceRangeCalculator,
            overrideMinPrice: tlbY.Min,
            overrideMaxPrice: tlbY.Max,
            priceScale: viewModel.PriceScale, modelAnalysis: viewModel.ModelAnalysis, attention: viewModel.AttentionSnapshot,
            manualPanelRanges: viewModel.CreateManualPanelRangesSnapshot(),
            typedExportGeneration: _typedTlbGeneration);
    }

    private int[] CalculateIndexMapping(IReadOnlyList<CoreCandleData> targetBlocks, IReadOnlyList<CoreCandleData> originalCandles)
    {
        if (targetBlocks.Count == 0 || originalCandles.Count == 0) return Array.Empty<int>();

        int[] mapping = new int[targetBlocks.Count];
        int candleIdx = 0;
        for (int i = 0; i < targetBlocks.Count; i++)
        {
            var blockTime = targetBlocks[i].Timestamp;
            while (candleIdx < originalCandles.Count - 1 && originalCandles[candleIdx + 1].Timestamp <= blockTime)
            {
                candleIdx++;
            }
            mapping[i] = candleIdx;
        }
        return mapping;
    }

    private IReadOnlyDictionary<string, IIndicatorResult>? AlignIndicatorsToIndexBased(
        IReadOnlyDictionary<string, IIndicatorResult>? originalResults,
        IReadOnlyList<CoreCandleData> targetBlocks,
        IReadOnlyList<CoreCandleData> originalCandles,
        int[] indexMapping)
    {
        if (originalResults == null || originalResults.Count == 0 || targetBlocks.Count == 0)
            return originalResults ?? new Dictionary<string, IIndicatorResult>();

        var alignedResults = new Dictionary<string, IIndicatorResult>(originalResults.Count);
        foreach (var kvp in originalResults)
        {
            alignedResults[kvp.Key] = new IndexAlignedIndicatorResult(kvp.Value, indexMapping);
        }
        return alignedResults;
    }

    private class IndexAlignedIndicatorResult : IIndicatorResult, IPrimitiveAwareIndicatorResult, IExtremeDisplayEvidence, IChartResultProjection
    {
        private readonly IIndicatorResult _original;
        private readonly int[] _indexMapping;
        private readonly Dictionary<string, IReadOnlyList<decimal?>> _listCache = new();

        public IndexAlignedIndicatorResult(IIndicatorResult original, int[] indexMapping)
        {
            _original = original;
            _indexMapping = indexMapping;
        }

        IIndicatorResult IChartResultProjection.ProjectionSource => _original;
        ExtremeObservation? IExtremeDisplayEvidence.ReadExtreme(int index, bool upper)
            => (uint)index < (uint)_indexMapping.Length && _original is IExtremeDisplayEvidence evidence
                ? evidence.ReadExtreme(_indexMapping[index], upper) : null;
        public bool IsSuccessful => _original.IsSuccessful;
        public string? ErrorMessage => _original.ErrorMessage;
        public IReadOnlyList<decimal?> MainValues => GetSeries("Main");
        public bool HasSeries(string name) => _original.HasSeries(name);
        public IReadOnlyList<decimal?> GetSeries(string name)
        {
            if (_listCache.TryGetValue(name, out var cached)) return cached;

            var originalSeries = _original.GetSeries(name);
            if (originalSeries.Count == 0) return originalSeries;

            var virtualList = new VirtualAlignedList(originalSeries, _indexMapping);
            _listCache[name] = virtualList;
            return virtualList;
        }
        public IEnumerable<string> SeriesNames => _original.SeriesNames;
        public IReadOnlyList<string> SeriesNamesList => _original.SeriesNamesList;
        public IReadOnlyDictionary<string, string> SeriesLabels => _original.SeriesLabels;
        public IReadOnlyList<StockAnalyzer.Core.Models.Rendering.SeriesPrimitiveDescriptor> PrimitiveDescriptors =>
            _original is IPrimitiveAwareIndicatorResult aware
                ? aware.PrimitiveDescriptors
                : Array.Empty<StockAnalyzer.Core.Models.Rendering.SeriesPrimitiveDescriptor>();
        public object? CustomData => _original.CustomData;
        public IConfluenceSignalProvider? SignalProvider => _original.SignalProvider;
        public IReadOnlyList<decimal?>? EffectiveDynamicPeriods =>
            _original.EffectiveDynamicPeriods is { } dp ? new VirtualAlignedList(dp, _indexMapping) : null;
        public decimal? this[int index] => MainValues[index];
        public int Count => MainValues.Count;
        public IEnumerator<decimal?> GetEnumerator() => MainValues.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private class VirtualAlignedList : IReadOnlyList<decimal?>
        {
            private readonly IReadOnlyList<decimal?> _original;
            private readonly int[] _indexMapping;

            public VirtualAlignedList(IReadOnlyList<decimal?> original, int[] indexMapping)
            {
                _original = original;
                _indexMapping = indexMapping;
            }

            public decimal? this[int index] => (index >= 0 && index < _indexMapping.Length)
                ? (_indexMapping[index] < _original.Count ? _original[_indexMapping[index]] : null)
                : null;

            public int Count => _indexMapping.Length;

            public IEnumerator<decimal?> GetEnumerator()
            {
                // WebAI Fix: Manual loop to avoid yield return overhead in hot path
                return new AlignedEnumerator(this);
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

            private struct AlignedEnumerator : IEnumerator<decimal?>
            {
                private readonly VirtualAlignedList _list;
                private int _index;
                public AlignedEnumerator(VirtualAlignedList list) { _list = list; _index = -1; }
                public decimal? Current => _list[_index];
                object? System.Collections.IEnumerator.Current => Current;
                public bool MoveNext() => ++_index < _list.Count;
                public void Reset() => _index = -1;
                public void Dispose() { }
            }
        }
    }

    public int GetThreeLineBreakCount(int index)
    {
        if (_tlbBuffer == null || index < 0 || index >= _tlbBuffer.Count) return 0;

        var targetBlock = _tlbBuffer[index];
        bool isUp = targetBlock.Close >= targetBlock.Open;
        int count = 0;

        // Count consecutive blocks of the same color backwards from the current index
        for (int i = index; i >= 0; i--)
        {
            var block = _tlbBuffer[i];
            bool currentIsUp = block.Close >= block.Open;
            if (currentIsUp == isUp)
            {
                count++;
            }
            else
            {
                break;
            }
        }
        return count;
    }

    private ChartDataSnapshot CreateReverseWatchSnapshot(
        ChartViewModel viewModel,
        IReadOnlyDictionary<string, IIndicatorResult> indicatorResults,
        int effectiveVisibleCount,
        ChartLayoutContext layout,
        bool isTransition)
    {
        // WebAI Fix: ReverseWatch is an XY plot that never supports zoom/pan subsets.
        // It must completely ignore the viewport-derived effectiveVisibleCount inherited from TimeBased charts.
        _startIndex = 0;
        _visibleCandleCount = viewModel.Candles.Count;
        effectiveVisibleCount = _visibleCandleCount;

        // ReverseWatch: XY plot (not time-series)
        _reverseWatchData = _analysisService.CalculateReverseWatch(
            viewModel.Candles,
            viewModel.ReverseWatchPeriod,
            viewModel.Symbol,
            viewModel.ReverseWatchIsMaBased,
            viewModel.ReverseWatchIsLogScaleVolume,
            viewModel.ReverseWatchDataCount);

        // Still need a minimal snapshot for other components
        return new ChartDataSnapshot(
            viewModel.Candles,
            viewModel.Symbol,
            viewModel.SelectedTimeFrame.ToString(),
            indicatorResults,
            viewModel.Indicators,
            _startIndex,
            effectiveVisibleCount,
            paddingTopPx: 0,
            paddingBottomPx: 0,
            chartHeightPx: (decimal)layout.ChartArea.Height,
            chartType: ChartType.ReverseWatch,
            priceRangeCalculator: ChartTypeProfileRegistry.Get(ChartType.ReverseWatch).PriceRangeCalculator,
            overrideMinPrice: _reverseWatchData?.Bounds.MinPrice,
            overrideMaxPrice: _reverseWatchData?.Bounds.MaxPrice,
            priceScale: viewModel.PriceScale, modelAnalysis: viewModel.ModelAnalysis, attention: viewModel.AttentionSnapshot)
        {
            // Populate ReverseWatch specific data in Snapshot (Requires Snapshot update or RenderContext update)
            // The Snapshot doesn't strictly have a RWData field, but ChartRenderContext DOES.
            // We need to ensure ChartBaseControl puts this _reverseWatchData into the context.
            // ChartDataCoordinator exposes _reverseWatchData via property ReverseWatchData.
            // ChartBaseControl reads coordinator.ReverseWatchData when creating context.
            // So this method just needs to ensure _reverseWatchData is updated (which it does above).
        };
    }

    private void UpdateCoordinateTransform(
        ChartLayoutContext layout,
        ICoordinateTransform coordinateTransform,
        IReadOnlyList<StockAnalyzer.Core.Models.CoreCandleData> allCandles,
        DateTime lastKnownTime,
        TimeSpan approxInterval,
        int totalCandles,
        ChartType chartType,
        bool isSubWindowVisible,
        bool isMainWindowVisible,
        PriceScaleType priceScale,
        decimal? overrideMinPrice = null,
        decimal? overrideMaxPrice = null)
    {
        var bounds = layout.ChartArea;
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            if (coordinateTransform is GenericCoordinateTransform gct)
            {
                gct.PriceScale = priceScale;

                // Pass BOTH the total canvas size and the inner ChartArea for scaling
                gct.UpdateCanvasSize(layout.TotalBounds.Width, layout.TotalBounds.Height,
                    layout.ChartArea.X, layout.ChartArea.Y, layout.ChartArea.Width, layout.ChartArea.Height);

                // Sync Metadata
                gct.Metadata = new TransformMetadata(isSubWindowVisible, isMainWindowVisible, chartType);

                // Configure based on ChartType
                if (chartType == ChartType.ReverseWatch)
                {
                    gct.SetMode(ChartAxisMode.Volume);
                    // Reverse Watch
                    ConfigureReverseWatchTransform(gct, overrideMinPrice, overrideMaxPrice);
                }
                else if (IsIndexBasedOutput(chartType))
                {
                    gct.SetMode(ChartAxisMode.Index);
                    if (_currentSnapshot.AllCandles != null && _currentSnapshot.AllCandles.Count > 0)
                    {
                        gct.SetTimeMap(new CandleTimeMapAdapter(_currentSnapshot.AllCandles));
                    }
                    else if (_currentSnapshot.Candles != null && _currentSnapshot.Candles.Count > 0)
                    {
                        gct.SetTimeMap(new CandleTimeMapAdapter(_currentSnapshot.Candles));
                    }
                    // Index Based (Renko, P&F, Kagi)
                    ConfigureIndexTransform(gct, chartType, layout, overrideMinPrice, overrideMaxPrice);
                }
                else
                {
                    gct.SetMode(ChartAxisMode.GaplessTime);
                    gct.SetTimeMap(new CandleTimeMapAdapter(allCandles));
                    // Time Based (Standard, HeikinAshi) - Now running via Gapless mathematical bridge
                    ConfigureTimeTransform(gct, lastKnownTime, approxInterval, totalCandles, overrideMinPrice, overrideMaxPrice);
                }
            }
        }
    }

    private bool IsReverseWatchOutput()
    {
        return _currentChartType == ChartType.ReverseWatch;
    }

    private bool IsIndexBasedOutput(ChartType type)
    {
        return type.IsIndexBased();
    }

    private void ConfigureReverseWatchTransform(GenericCoordinateTransform gct, decimal? overrideMinPrice = null, decimal? overrideMaxPrice = null)
    {
        if (_reverseWatchData == null) return;

        // Use Viewport if set, otherwise full bounds
        if (_reverseWatchViewport == default)
        {
            var b = _reverseWatchData.Bounds;
            gct.SetVolumeRange(b.MinVolume, b.MaxVolume);
            gct.SetPriceRange(overrideMinPrice ?? b.MinPrice, overrideMaxPrice ?? b.MaxPrice);
        }
        else
        {
            gct.SetVolumeRange((decimal)_reverseWatchViewport.X, (decimal)(_reverseWatchViewport.X + _reverseWatchViewport.Width));
            gct.SetPriceRange(overrideMinPrice ?? (decimal)_reverseWatchViewport.Y, overrideMaxPrice ?? (decimal)(_reverseWatchViewport.Y + _reverseWatchViewport.Height));
        }
    }

    private void ConfigureIndexTransform(GenericCoordinateTransform gct, ChartType chartType, ChartLayoutContext layout, decimal? overrideMinPrice = null, decimal? overrideMaxPrice = null)
    {
        // Use Viewport units (Absolute Index)
        // Pad by half a slot to align with bar centering logic
        gct.SetIndexRange(Viewport.VisibleStartUnit - ChartConstants.IndexSlotHalfWidth, Viewport.VisibleEndUnit + ChartConstants.IndexSlotHalfWidth);

        // Price Range from Snapshot
        decimal min = overrideMinPrice ?? _currentSnapshot.MinPrice;
        decimal max = overrideMaxPrice ?? _currentSnapshot.MaxPrice;

        gct.FixedPricePerIndex = null;
        gct.SetPriceRange(min, max);
    }

    private void ConfigureTimeTransform(GenericCoordinateTransform gct, DateTime lastKnownTime, TimeSpan approxInterval, int totalCandles, decimal? overrideMinPrice = null, decimal? overrideMaxPrice = null)
    {
        // Use Viewport units (Absolute Ticks)
        long startTicks = (long)Viewport.VisibleStartUnit;
        long endTicks = (long)Viewport.VisibleEndUnit;

        var halfIntervalTicks = approxInterval.Ticks / 2;

        long safeStartTicks = Math.Max(DateTime.MinValue.Ticks, Math.Min(DateTime.MaxValue.Ticks, startTicks - halfIntervalTicks));
        long safeEndTicks = Math.Max(DateTime.MinValue.Ticks, Math.Min(DateTime.MaxValue.Ticks, endTicks + halfIntervalTicks));

        gct.SetTimeRange(new DateTime(safeStartTicks), new DateTime(safeEndTicks));
        gct.SetPriceRange(overrideMinPrice ?? _currentSnapshot.MinPrice, overrideMaxPrice ?? _currentSnapshot.MaxPrice);
    }

    // Moved to AnalysisPipelineService
    // private static Dictionary<string, List<decimal?>> CalculateIndicators(...)


    private static TimeSpan GetTimeIntervalFromSnapshot(ChartDataSnapshot snapshot)
    {
        if (Enum.TryParse<TimeframeType>(snapshot.Timeframe, out var tf))
        {
            return GetTimeInterval(tf);
        }
        return TimeSpan.FromDays(1);
    }

    internal static TimeSpan GetTimeInterval(TimeframeType timeframe)
    {
        return timeframe switch
        {
            TimeframeType.M1 => TimeSpan.FromMinutes(1),
            TimeframeType.M5 => TimeSpan.FromMinutes(5),
            TimeframeType.M15 => TimeSpan.FromMinutes(15),
            TimeframeType.H1 => TimeSpan.FromHours(1),
            TimeframeType.H4 => TimeSpan.FromHours(4),
            TimeframeType.Daily => TimeSpan.FromDays(1),
            TimeframeType.Weekly => TimeSpan.FromDays(7),
            TimeframeType.Monthly => TimeSpan.FromDays(30),
            _ => TimeSpan.FromDays(1)
        };
    }

    private enum ChartFamily
    {
        TimeSeries,      // Standard (Candlestick, HeikinAshi, Line, Area, OHLC)
        IndexSeries,     // Renko, Kagi, P&F, TLB
        Comparison,      // RelativePerformance
        Excluded         // ReverseWatch, etc.
    }

    private static ChartFamily GetChartFamily(ChartType type)
    {
        return type switch
        {
            ChartType.Candlestick or ChartType.HeikinAshi or ChartType.Line or
            ChartType.Area or ChartType.Dot or ChartType.OHLCBar => ChartFamily.TimeSeries,

            ChartType.Renko or ChartType.Kagi or ChartType.PointAndFigure or
            ChartType.ThreeLineBreak => ChartFamily.IndexSeries,

            ChartType.RelativePerformance => ChartFamily.Comparison,

            ChartType.ReverseWatch => ChartFamily.Excluded,

            _ => ChartFamily.Excluded
        };
    }

    /// <summary>
    /// Explicitly releases internal buffers to prevent memory bloat in multi-tab scenarios.
    /// Called when the chart tab is closed or the view is disposed.
    /// </summary>
    public void ClearAllBuffers()
    {
        _typedTlbGeneration = null;
        _renkoBuffer.Clear();
        _heikinAshiBuffer.Clear();
        _kagiBuffer.Clear();
        _kagiDatesBuffer.Clear();
        _tlbBuffer.Clear();
        _pnfBuffer.Clear();
        _pnfDatesBuffer.Clear();
        _kagiDatesShared = default;
        _pnfDatesShared = default;
        _standardCandleBuffer.Clear();
        _kagiIntermediateBuffer.Clear();
        _tlbBlockBuffer.Clear();

        _lastAlignedResults = null;
        _lastSourceIndicatorResults = null;
        _currentSnapshot = ChartDataSnapshot.Empty;
        _reverseWatchData = null;
        _comparisonData = null;

        _lastSymbol = null;
        _lastSourceCandleCount = -1;
        _lastTlbSourceCandles = null;
        _lastDataCandles = null;
        SuspendRangeFit(null);
        _lastIndexBlockCount = 0;

        _lastRenkoSymbol = null;
        _lastRenkoTimeFrame = null;
        _lastRenkoSourceCandleCount = -1;
        _lastRenkoBrickSize = -1m;
        _lastRenkoRoundingMode = -1;
        _lastRenkoDataAdapter = null;
        _lastRenkoAdapterCount = -1;
        _lastRenkoShowMultiWave = false;
        _lastRenkoShowGhost = false;
        _lastRenkoMwSignals = null;

        _lastPnfSymbol = null;
        _lastPnfTimeFrame = null;
        _lastPnfSourceCandleCount = -1;
        _lastPnfBoxSize = -1m;
        _lastPnfReversal = -1;
        _lastPnfRoundingMode = -1;
        _lastPnfDataAdapter = null;
        _lastPnfAdapterCount = -1;
        _lastPnfIndicatorResults = null;
        _lastPnfAnalysis = null;
        _lastPnfShowMultiWave = false;
        _lastPnfShowGhost = false;
        _lastPnfMwSignals = null;

        _lastKagiSymbol = null;
        _lastKagiTimeFrame = null;
        _lastKagiSourceCandleCount = -1;
        _lastKagiReversalAmount = -1m;
        _lastKagiReversalMode = (ChartSizingMode)(-1);
        _lastKagiAtrPeriod = -1;
        _lastKagiAtrMultiplier = -1m;
        _lastKagiRoundingMode = -1;
        _lastKagiFallbackMode = -1;
        _lastKagiDataAdapter = null;
        _lastKagiAdapterCount = -1;
        _lastKagiInitialColumn = -1;
        _lastKagiTotalColumns = 0;
        _lastKagiColumnMapArray = null;
        _lastKagiShowMultiWave = false;
        _lastKagiShowGhost = false;
        _lastKagiMwSignals = null;
    }

    #endregion
}

file class CandleTimeMapAdapter : System.Collections.Generic.IReadOnlyList<System.DateTime>
{
    private readonly System.Collections.Generic.IReadOnlyList<StockAnalyzer.Core.Models.CoreCandleData> _candles;
    public CandleTimeMapAdapter(System.Collections.Generic.IReadOnlyList<StockAnalyzer.Core.Models.CoreCandleData> candles) => _candles = candles;
    public System.DateTime this[int index] => _candles[index].Timestamp;
    public int Count => _candles.Count;
    public System.Collections.Generic.IEnumerator<System.DateTime> GetEnumerator() => new CandleTimeEnumerator(_candles);
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    private struct CandleTimeEnumerator : System.Collections.Generic.IEnumerator<System.DateTime>
    {
        private readonly System.Collections.Generic.IReadOnlyList<StockAnalyzer.Core.Models.CoreCandleData> _candles;
        private int _index;
        public CandleTimeEnumerator(System.Collections.Generic.IReadOnlyList<StockAnalyzer.Core.Models.CoreCandleData> candles) { _candles = candles; _index = -1; }
        public System.DateTime Current => _candles[_index].Timestamp;
        object System.Collections.IEnumerator.Current => Current;
        public bool MoveNext() => ++_index < _candles.Count;
        public void Reset() => _index = -1;
        public void Dispose() { }
    }
}
