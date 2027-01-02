using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;

using System.Reactive.Subjects;
using StockAnalyzer.Avalonia.Common;

using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;


using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.Core.Strategies;
using StockAnalyzer.ZeroAllocation;
using System.Collections.ObjectModel;
using System.Threading;
// using Avalonia; // Removed for UI-Agnosticism
// using Avalonia.Threading; // Removed for UI-Agnosticism
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Generic;
using StockAnalyzer.Core;
using StockAnalyzer.Core.Theme;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;


namespace StockAnalyzer.Avalonia.ViewModels;

public partial class ChartViewModel : ViewModelBase, IChartRenderSettings, IRecipient<TickerSelectedMessage>, IRecipient<TickerRowClickedMessage>, IRecipient<TickerDataRefreshedMessage>, IRecipient<ChartPeriodChangedMessage>, IRecipient<ChartTimeframeChangedMessage>, IRecipient<PredictionConfigurationChangedMessage>, IDisposable
{
    /// <summary>
    /// Session-volatile unique identifier for this chart surface instance.
    /// Changes on application restart or tab recreation; callers must re-query ListChartTargets.
    /// </summary>
    public Guid InstanceId { get; } = Guid.NewGuid();

    internal bool IsDisposed => _isDisposed;
    internal bool IsDrawingEditInProgress => _drawingEditCoordinator?.IsEditing == true;
    internal long DrawingBaseRevision => _drawingsBaseRevision;
    internal bool CheckDrawingsStale() => IsDrawingsStale();

    /// <summary>
    /// Isolated read-only storage for pending AI-owned drawings rendered as a live overlay.
    /// Never stored inside <see cref="ObjectManager"/> and never mutates user drawings.
    /// </summary>
    public Drawing.AiDrawingOverlayStore AiOverlayStore { get; } = new();

    internal Core.Interfaces.IAiDrawingWriteService? AiDrawingWriteService { get; set; }
    private long _aiOverlayRefreshSequence;

    private sealed class AiOverlayCaptureState
    {
        public AiOverlayCaptureState(ChartViewModel viewModel) => ViewModel = viewModel;
        public ChartViewModel ViewModel { get; }
        public bool ShouldProceed { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public TimeframeType DrawingTimeFrame { get; set; }
        public ChartDrawingContextType Context { get; set; }
        public Core.Services.SymbolLookupSnapshot? LookupSnapshot { get; set; }
        public Core.Interfaces.IAiDrawingWriteService? Service { get; set; }
        public long Sequence { get; set; }
    }

    private AiOverlayCaptureState CaptureAiOverlayStateOnUiThread()
    {
        var state = new AiOverlayCaptureState(this);
        if (Volatile.Read(ref _disposeClaimed) != 0)
        {
            return state;
        }

        state.Symbol = Symbol;
        state.DrawingTimeFrame = SelectedTimeFrame;
        if (string.IsNullOrWhiteSpace(state.Symbol)
            || IsSymbolSynthetic(state.Symbol)
            || !Core.Services.MonitoringTimeframes.IsSupported(state.DrawingTimeFrame))
        {
            AiOverlayStore.Clear();
            _dispatcherService.Post(static vm => vm.RequestRender(RenderReason.OverlayChanged), this);
            return state;
        }

        Core.Interfaces.IAiDrawingWriteService? service = AiDrawingWriteService
            ?? App.Current?.Services?.GetService<Core.Interfaces.IAiDrawingWriteService>();
        if (service is null)
        {
            return state;
        }

        state.Service = service;
        state.Context = _currentContextType;
        state.LookupSnapshot = _currentLookupSnapshot;
        state.Sequence = Interlocked.Increment(ref _aiOverlayRefreshSequence);
        state.ShouldProceed = true;
        return state;
    }

    /// <summary>
    /// Captures chart state strictly on the UI thread, reads the current symbol/timeframe AI drawing
    /// document off the UI thread, publishes an immutable snapshot via <see cref="AiDrawingOverlayStore"/>
    /// guarded by a monotonic sequence counter, and notifies the UI thread via a zero-allocation static lambda.
    /// </summary>
    public async Task RefreshAiOverlayAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposeClaimed) != 0)
        {
            return;
        }

        AiOverlayCaptureState capture;
        if (_dispatcherService.CheckAccess())
        {
            capture = CaptureAiOverlayStateOnUiThread();
        }
        else
        {
            var box = new AiOverlayCaptureState(this);
            await _dispatcherService.PostAsync(static s =>
            {
                AiOverlayCaptureState captured = s.ViewModel.CaptureAiOverlayStateOnUiThread();
                s.ShouldProceed = captured.ShouldProceed;
                s.Symbol = captured.Symbol;
                s.DrawingTimeFrame = captured.DrawingTimeFrame;
                s.Context = captured.Context;
                s.LookupSnapshot = captured.LookupSnapshot;
                s.Service = captured.Service;
                s.Sequence = captured.Sequence;
                return Task.CompletedTask;
            }, box).ConfigureAwait(false);
            capture = box;
        }

        if (!capture.ShouldProceed || capture.Service is null)
        {
            return;
        }

        TimeFrame coreTf = capture.DrawingTimeFrame.ToCoreTimeFrame();
        DrawingDocumentKey key = new(capture.Symbol, capture.DrawingTimeFrame);

        AiDrawingDocumentState? doc;
        try
        {
            (doc, _) = await Task.Run(
                () => capture.Service.ReadSnapshotAsync(capture.Symbol, coreTf, auditLimit: 0, capture.LookupSnapshot, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to refresh AI drawing overlay for {Symbol} ({TimeFrame}).", capture.Symbol, coreTf);
            return;
        }

        if (Volatile.Read(ref _disposeClaimed) != 0 || capture.Sequence != Volatile.Read(ref _aiOverlayRefreshSequence))
        {
            return;
        }

        AiOverlayStore.PublishFromDocument(key, capture.Context, doc);
        _dispatcherService.Post(static vm => vm.RequestRender(RenderReason.OverlayChanged), this);
    }

    private static int _dtwRequestIdCounter = 0;
    private CancellationTokenSource? _dtwSearchCts;
    private long _relLineRequestIdCounter;
    private CancellationTokenSource? _relLineSearchCts;
    private readonly Microsoft.Extensions.Logging.ILogger<ChartViewModel>? _logger;
    private readonly IDataService _dataService;
    private readonly Core.Services.IOhlcQuarantineStore? _quarantineStore;
    private readonly ITimeFrameManager? _timeFrameManager;
    private readonly IChartStrategyFactory? _strategyFactory; // Injected Factory
    private readonly IStockAnalyzerSettings? _settings; // Added settings
    private readonly Core.Services.MarketStructureService? _marketStructureService; // Used for DTW projection
    private readonly Core.Services.IDispatcherService _dispatcherService;
    private readonly Core.Services.IPredictionService? _predictionService;
    private readonly Core.Models.Indicators.IIndicatorFactory? _indicatorFactory;
    private int _predictionRequestId;
    private readonly Core.Services.IPythonService? _pythonService;
    private readonly Core.Services.IMarketDataProvider? _marketDataProvider;
    private readonly Core.Services.IComparisonDataAligner? _comparisonDataAligner;
    private readonly Core.Services.IChartSettingsManager _chartSettingsManager;
    private readonly Core.Services.Analysis.IAnalysisPipelineService _analysisPipelineService;
    private readonly Services.Drawing.IChartDrawingRepository? _drawingRepository;
    private readonly Services.Drawing.DrawingDocumentSessionStore? _sessionStore;
    private readonly ISpiralAnalysisDataSource? _spiralAnalysisDataSource;
    private readonly ISeasonalityChartDataSource? _seasonalityChartDataSource;
    private readonly Lazy<Services.IUniverseSuggestionProvider>? _universeSuggestionProvider;
    private string? _drawingsOwnerSymbol;
    private TimeframeType _drawingsOwnerTimeFrame;
    // Whether THIS instance has, since it started owning _drawingsOwnerSymbol/_drawingsOwnerTimeFrame,
    // itself observed real (non-empty) drawing content - either restored via Load or added by the
    // user. See ShouldPersistDrawingsSnapshot for why this matters.
    private bool _drawingsHasEverBeenNonEmptyForOwner;
    // Repository revision of the drawings file this instance last loaded or saved for the current owner key.
    // A different repository revision means another tab persisted in the meantime (this instance is stale).
    private long _drawingsBaseRevision;
    private Task<Core.Drawing.GroupAdoptionFileTransaction.Image> _groupBaseImage=Task.FromResult(Core.Drawing.GroupAdoptionFileTransaction.Image.Missing);
    private Services.Drawing.DrawingDocumentSession? _activeDrawingSession;
    private Services.Drawing.DrawingDocumentSession? _syntheticDrawingSession;
    private bool _hasLeftSyntheticOwner;
    private Core.Services.SymbolLookupSnapshot? _currentLookupSnapshot;
    private bool _drawingsOwnerIsSynthetic;
    private readonly Dictionary<ChartDrawingContextType, List<DrawingLayerRecord>> _contextLayersStore = new();
    private ChartDrawingContextType _currentContextType = ChartDrawingContextType.Standard;
    private bool _workspaceInfoHudInitialized;
    private readonly IMessenger _messenger;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private long _ownedLoadSequence;
    private CancellationTokenSource? _loadCts; // Cancellation for timeframe switching
    private CancellationTokenSource? _chartUpdateCts;
    private int _chartUpdateId = 0;
    private TypedChartExportGeneration? _typedBlockExportGeneration;

    private readonly Subject<ChartType> _displayModeSubject = new();

    /// <summary>
    /// Observable that emits the chart type whenever it changes.
    /// Used by IndicatorMediator to trigger recalculations.
    /// </summary>
    public IObservable<ChartType> DisplayModeChanges => _displayModeSubject;

    /// <summary>
    /// Controls whether the UI (e.g. indicator settings) is enabled.
    /// Disabled during long-running recalculations to prevent race conditions.
    /// </summary>
    [ObservableProperty]
    private bool _isUiEnabled = true;


    public IDialogService DialogService { get; set; }

    [ObservableProperty]
    private Core.Theme.IThemeManager _themeManager = default!;

    private string _symbol = StockAnalyzer.Core.ChartConstants.DefaultSymbol;
    public string Symbol
    {
        get=>_symbol;
        set
        {
            if (ObjectManager.Adoption is { } pending)
            {
                var requested=value;pending.Defer(nameof(Symbol),()=>{if(!_isDisposed) Symbol=requested;},false);
                return;
            }
            if(_symbol==value) return;
            OnPropertyChanging(nameof(Symbol));_symbol=value;OnSymbolChanged(value);
            OnPropertyChanged(nameof(Symbol));OnPropertyChanged(nameof(TabHeaderText));
        }
    }

    private TimeframeType _selectedTimeFrame = TimeframeType.Daily;
    public TimeframeType SelectedTimeFrame
    {
        get=>_selectedTimeFrame;
        set
        {
            if (ObjectManager.Adoption is { } pending)
            {
                var requested=value;bool fromSync=_isReceivingTimeframeSync;
                pending.Defer(nameof(SelectedTimeFrame),()=>{
                    if(_isDisposed || (fromSync && !IsSyncEnabled)) return;
                    bool wasSync=_isReceivingTimeframeSync;_isReceivingTimeframeSync=fromSync;
                    try { SelectedTimeFrame=requested; } finally { _isReceivingTimeframeSync=wasSync; }
                },false);
                return;
            }
            if(_selectedTimeFrame==value) return;
            OnPropertyChanging(nameof(SelectedTimeFrame));_selectedTimeFrame=value;OnSelectedTimeFrameChanged(value);
            OnPropertyChanged(nameof(SelectedTimeFrame));
        }
    }

    private ChartType _chartType = ChartType.Candlestick;
    public ChartType ChartType
    {
        get=>_chartType;
        set
        {
            if (ObjectManager.Adoption is { } pending)
            {
                var requested=value;pending.Defer(nameof(ChartType),()=>{if(!_isDisposed) ChartType=requested;},false);
                return;
            }
            if(_chartType==value) return;
            OnChartTypeChanging(_chartType,value);
            OnPropertyChanging(nameof(ChartType));_chartType=value;OnChartTypeChanged(value);
            OnPropertyChanged(nameof(ChartType));OnPropertyChanged(nameof(TabHeaderText));
        }
    }

    public string TabHeaderText => ComputeTabHeaderLabel();

    private string ComputeTabHeaderLabel()
    {
        string symbol = string.IsNullOrEmpty(Symbol) ? "---" : Symbol;
        int maxLength = StockAnalyzer.Avalonia.Common.ChartConstants.TabHeaderMaxSymbolLength;

        bool needsPrefix = !IsSyncEnabled;
        int prefixLength = needsPrefix ? 1 : 0;

        int totalLogicalLength = prefixLength + symbol.Length;
        bool needsTruncation = totalLogicalLength > maxLength;
        int finalLength = needsTruncation ? maxLength : totalLogicalLength;

        return string.Create(finalLength, (symbol, needsPrefix, needsTruncation, prefixLength, finalLength),
            static (span, state) =>
        {
            int currentIndex = 0;
            if (state.needsPrefix)
            {
                span[currentIndex++] = '★';
            }

            int charsToCopy = state.needsTruncation
                ? state.finalLength - state.prefixLength - 1
                : state.symbol.Length;

            state.symbol.AsSpan(0, charsToCopy).CopyTo(span.Slice(currentIndex));
            currentIndex += charsToCopy;

            if (state.needsTruncation)
            {
                span[currentIndex] = '…';
            }
        });
    }

    [ObservableProperty]
    private int _renderTrigger;

    private int _accumulatedRenderReason;

    /// <summary>
    /// Requests a UI redraw by incrementing the RenderTrigger with a specific reason.
    /// Centralized point for all rendering requests.
    /// </summary>
    public void RequestRender(RenderReason reason)
    {
        Interlocked.Or(ref _accumulatedRenderReason, (int)reason);
        unchecked { Interlocked.Increment(ref _renderTrigger); }

        if (_dispatcherService.CheckAccess())
        {
            OnPropertyChanged(nameof(RenderTrigger));
        }
        else
        {
            _dispatcherService.Post(() => OnPropertyChanged(nameof(RenderTrigger)));
        }
    }


    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadDataCommand))]
    private bool _isLoading;

    [ObservableProperty]
    private CoreCandleData? _currentHoveredCandle;

    private bool _isDisposed;

    /// <summary>One-shot teardown guard: 0 = live, 1 = <see cref="Dispose"/> already claimed by a caller.</summary>
    private int _disposeClaimed;

    [ObservableProperty]
    private IReadOnlyList<CoreCandleData> _candles = Array.Empty<CoreCandleData>();
    // The exact published raw D1 list; replacing Candles does not preserve evidence.
    private (IReadOnlyList<CoreCandleData> Candles, string Symbol)? _canonicalDailyLoaded;
    private IReadOnlyList<CoreCandleData>? _lastDailyProofSnapshot;
    private (IReadOnlyList<CoreCandleData> Candles, string Symbol, TimeFrame Frame, object Provider)? _loadedFullHistoryWindow;
    private IReadOnlyList<CoreCandleData>? _lastFullHistoryProofSnapshot;
    private (IReadOnlyList<CoreCandleData> Candles, DateTime? Cutoff, string Symbol, TimeframeType Frame, int Cap)? _loadedSource;

    // A newly attached chart may see the previous list while the next request is in flight.
    internal (string Symbol, TimeframeType Frame, int Cap)? PublishedRange =>
        _loadedSource is { } source && ReferenceEquals(source.Candles, Candles)
            ? (source.Symbol, source.Frame, source.Cap) : null;

    /// <summary>
    /// Increments every time <see cref="Candles"/> is reassigned with freshly-fetched data (initial
    /// load, symbol/timeframe switch, or an explicit forceRefresh reload) -- LoadDataInternalAsync is
    /// the sole call site that reassigns Candles. Consumers that cache a computation keyed partly on
    /// Candles.Count (e.g. VolumeProfileViewportCoordinator) must also key on this revision, since a
    /// data correction/reload can replace every OHLCV value while leaving the candle COUNT unchanged,
    /// which a Count-only cache key would silently miss (F06:
    /// sa_analysis_report_VolumeProfile_PostImplementation_StrictReview_20260914.md).
    /// </summary>
    public long DataRevision { get; private set; }

    internal Services.Export.ExportViewport ExportViewport { get; set; }
    internal Func<int, ICoordinateTransform?>? PanelTransformResolver { get; set; }
    internal ICoordinateTransform? ResolvePanelTransform(int panelIndex) => PanelTransformResolver?.Invoke(panelIndex);
    internal IReadOnlyList<CoreCandleData>? ExportLookback => _extendedCalculationCandles;
    internal int ExportLookbackCount => _extendedLookbackBarCount;
    internal Core.Services.SymbolLookupSnapshot? CurrentLookupSnapshot => _currentLookupSnapshot;

    internal bool HasCanonicalDailyProof(IReadOnlyList<CoreCandleData>? candles)
        => candles is not null
           && _canonicalDailyLoaded is { } proof
           && ReferenceEquals(candles, proof.Candles)
           && string.Equals(Symbol, proof.Symbol, StringComparison.Ordinal);

    internal bool HasFullHistoryProof(IReadOnlyList<CoreCandleData>? candles, TimeFrame frame)
        => candles is not null
           && _loadedFullHistoryWindow is { } loadedProof
           && ReferenceEquals(candles, loadedProof.Candles)
           && string.Equals(Symbol, loadedProof.Symbol, StringComparison.Ordinal)
           && loadedProof.Frame == frame
           && ReferenceEquals((object?)_timeFrameManager ?? _dataService, loadedProof.Provider);
    internal string? ExportUniverseGroup => _clickedUniverseGroupId;
    internal static List<string> ExportComparisonSymbols(IEnumerable<CoreIndicatorSettings> settings)
        => ExtractComparisonSymbols(settings);

    [ObservableProperty]
    private IReadOnlyList<CoreCandleData>? _convertedKagiCandles;

    [ObservableProperty]
    private PredictionResult? _currentPrediction;

    [ObservableProperty]
    private string? _predictionDisplay;

    public bool HasPredictionDisplay => !string.IsNullOrEmpty(PredictionDisplay);

    partial void OnPredictionDisplayChanged(string? value) => OnPropertyChanged(nameof(HasPredictionDisplay));

    /// <summary>Why no prediction is shown when the owner can correct it (the model's window differs from the configured one); null otherwise.</summary>
    [ObservableProperty]
    private string? _predictionNotice;

    public bool HasPredictionNotice => !string.IsNullOrEmpty(PredictionNotice);

    partial void OnPredictionNoticeChanged(string? value) => OnPropertyChanged(nameof(HasPredictionNotice));

    /// <summary>
    /// The model, ensemble or window the predictions use changed: predict again for the candles already held (no data reload), so the change is
    /// visible at once. A chart that shows a reinforcement-learning replay, holds no candles or is disposed ignores it.
    /// </summary>
    public void Receive(PredictionConfigurationChangedMessage message) => _dispatcherService.Post(RefreshPrediction);

    private void RefreshPrediction()
    {
        if (_isDisposed || _predictionService is null || Candles.Count == 0 || RlPresentation is not null) return;
        var candles = Candles.ToArray();
        var symbol = Symbol;
        var timeframe = SelectedTimeFrame;
        var revision = DataRevision;
        var requestId = ++_predictionRequestId; // an older request can no longer publish
        var token = _loadCts?.Token ?? CancellationToken.None;
        PredictionUpdateTask = Task.Run(() => UpdatePredictionAsync(candles, symbol, timeframe, revision, requestId, token), token);
    }

    /// <summary>The localized window-mismatch text of a failed model load, or null when the fallback has no such cause.</summary>
    private string? BuildPredictionNotice(PredictionResult result) =>
        result.IsFallback && _predictionService?.LoadIssue is { } issue && LocalizeOrNull("Prediction_Notice_WindowMismatch") is { } template
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
                template, issue.ModelWindow, issue.ConfiguredWindow)
            : null;

    /// <summary>
    /// Whether the result was produced by what is active now: the saved ensemble (compared by fingerprint, as the attention of an ensemble is)
    /// for an ensemble result, otherwise the active generation. A result of something that was replaced meanwhile is not shown.
    /// </summary>
    private bool IsFromActivePredictionSource(PredictionResult result) =>
        result.Ensemble is { } ensemble
            ? IsSavedEnsemble(ensemble.Fingerprint())
            : result.ModelId == _predictionService?.ActiveModelId;

    /// <summary>True while the ensemble saved in Settings has this fingerprint: the rule that keeps an ensemble result or its attention current.</summary>
    /// <summary>
    /// The template of a key, or null when the key is unknown. <see cref="LocalizationManager.Get"/> cannot be used for this: it answers an unknown key with
    /// the bracketed text, which the formatter would take for a template and show as prediction text.
    /// </summary>
    private static string? LocalizeOrNull(string key) => LocalizationManager.Instance.TryGet(key, out var template) ? template : null;

    private bool IsSavedEnsemble(string fingerprint) => _ensembleSettings?.Current is { } current && current.Fingerprint() == fingerprint;

    private async Task UpdatePredictionAsync(CoreCandleData[] candles, string symbol,
        TimeframeType timeframe, long revision, int requestId, CancellationToken token)
    {
        if (_predictionService is null || candles.Length == 0) return;
        try
        {
            var history = candles.Select(c => new CandleData(c.Timestamp, c.Open, c.High,
                c.Low, c.Close, c.Volume)).ToArray();
            var result = await _predictionService.PredictAsync(history);
            ModelAnalysisSnapshot? analysis = null;
            try
            {
                if (result.ModelId is { } modelId && !result.IsFallback && _modelAnalysisService is not null)
                    analysis = await _modelAnalysisService.LoadAsync(modelId, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { _logger?.LogWarning(ex, "Model analysis is unavailable for this chart request."); }
            if (analysis is not null && !analysis.Analysis.Timeframe.Equals(timeframe.ToString(), StringComparison.OrdinalIgnoreCase))
                analysis = null;
            var regime = analysis is not null ? _modelAnalysisService!.Assign(analysis, history, timeframe) : null;
            if (token.IsCancellationRequested) return;
            var attention = BeginAttention(result, symbol, timeframe, history[^1], revision);
            var notice = BuildPredictionNotice(result);
            _dispatcherService.Post(() =>
            {
                if (_isDisposed || token.IsCancellationRequested || requestId != _predictionRequestId
                    || Symbol != symbol || SelectedTimeFrame != timeframe || DataRevision != revision
                    || Candles.Count == 0 || Candles[^1].Timestamp != candles[^1].Timestamp)
                    return;

                // A fallback carries no model id, so the generation check below would drop it and the previous prediction text would stay:
                // a fallback is applied (it formats to nothing) together with the explanation of why there is no prediction.
                PredictionNotice = notice;
                if (!result.IsFallback && !IsFromActivePredictionSource(result)) return;

                var display = PredictionDisplayFormatter.Format(result, timeframe,
                    System.Globalization.CultureInfo.CurrentCulture, LocalizeOrNull, _settings?.PredictionConfidenceThreshold);
                CurrentPrediction = display is null ? null : result;
                PredictionDisplay = display;
                if (display is not null)
                    MonitoringUpdateTask = StartPersistPrediction(result, symbol, timeframe, history, token);
                ModelAnalysis = analysis;
                RegimeDisplay = regime is not null && LocalizeOrNull("ModelAnalysis_Regime") is { } regimeTemplate
                    ? string.Format(System.Globalization.CultureInfo.CurrentCulture, regimeTemplate, regime.Id)
                    : null;
            });
            if (attention is not null && requestId == _predictionRequestId && !_isDisposed)
                await PublishAttentionAsync(attention, history, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Chart prediction could not be produced.");
        }
    }

    [ObservableProperty]
    private decimal _currentPrice;

    public bool HasData => Candles?.Count > 0;

    // Viewport State (Managed by Coordinator, exposed for Renderers)
    [ObservableProperty] private int _visibleStartIndex;
    [ObservableProperty] private int _visibleCandleCount = StockAnalyzer.Core.ChartConstants.DefaultVisibleCandleCount;

    [ObservableProperty] private StockAnalyzer.Core.Models.Analysis.ReverseWatchCurvePoint? _latestReverseWatchPoint;

    public ObservableCollection<CoreIndicatorSettings> Indicators { get; } = new DynamicPeriodSettingsCollection();
    internal DynamicPeriodSettingsCollection PeriodSettings => (DynamicPeriodSettingsCollection)Indicators;

    /// <summary>Snapshot of the data drawing objects need for (re)calculation: candles, indicator results/settings and symbol.</summary>
    public Drawing.DrawingCalculationContext CreateDrawingCalculationContext()
        => new(Candles, IndicatorResults, Indicators, Symbol);

    [ObservableProperty]
    private ObservableCollection<string> _comparisonTargets = new();

    [ObservableProperty]
    private SeriesColorIndex _seriesColorIndex = new();

    [ObservableProperty] private bool _showVolume = true;
    [ObservableProperty] private bool _showPriceLabels = true;
    [ObservableProperty] private bool _showCrosshair = true;
    [ObservableProperty] private bool _showLegend = true;
    [ObservableProperty] private bool _showHeaderInfo = true;

    // Step 68-1-4: Visibility Control (User preference, Default OFF as per policy)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveIsSubWindowVisible))]
    [NotifyPropertyChangedFor(nameof(IsDisplayOff))]
    private bool _isSubWindowVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisplayOff))]
    private bool _isMainWindowVisible = true;

    [ObservableProperty]
    private bool _enableExtendedLookbackForIndicators = false;

    public bool IsDisplayOff => !IsMainWindowVisible && !EffectiveIsSubWindowVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveIsSubWindowVisible))]
    [NotifyPropertyChangedFor(nameof(IsDisplayOff))]
    [NotifyPropertyChangedFor(nameof(HasActiveSubWindowIndicators))]
    private bool _canToggleIndicators = false; // Safe default; set from ChartTypeCapabilitiesRegistry in OnChartTypeChanged

    private void VerifyStateInvariants()
    {
        bool expectedEffective = CanToggleIndicators && IsSubWindowVisible;
        if (EffectiveIsSubWindowVisible != expectedEffective)
        {
            throw new InvalidOperationException(
                $"Invariant violation detected in chart rendering state. " +
                $"EffectiveIsSubWindowVisible ({EffectiveIsSubWindowVisible}) " +
                $"does not match expected mathematical state ({expectedEffective}).");
        }

        bool expectedDisplayOff = !IsMainWindowVisible && !EffectiveIsSubWindowVisible;
        if (IsDisplayOff != expectedDisplayOff)
        {
            throw new InvalidOperationException(
                $"Invariant violation: Display status state corrupted. " +
                $"Mismatch between core logic and rendering engine signals.");
        }
    }

    partial void OnIsMainWindowVisibleChanged(bool value)
    {
        VerifyStateInvariants();
        RequestRender(RenderReason.ForceRedraw);
    }

    partial void OnIsSubWindowVisibleChanged(bool value)
    {
        PruneStalePanelRanges(notify: false);
        VerifyStateInvariants();
        RequestRender(RenderReason.ForceRedraw);
    }

    partial void OnCanToggleIndicatorsChanged(bool value)
    {
        VerifyStateInvariants();
        RequestRender(RenderReason.ForceRedraw);
    }


    public IMessenger Messenger => _messenger;
    public IDispatcherService DispatcherService => _dispatcherService;

    // Effective visibility determines if the indicator sub-window should be rendered.
    // If the chart type supports indicators, we honor the user preference.
    public bool EffectiveIsSubWindowVisible => CanToggleIndicators ? IsSubWindowVisible : false;

    /// <summary>
    /// Indicates whether at least one active, enabled sub-window indicator is present
    /// and supported by the current chart type. Used to dynamically show/enable the Sub-Chart toggle button.
    /// </summary>
    public bool HasActiveSubWindowIndicators =>
        CanToggleIndicators &&
        Views.Chart.Renderers.PanelLayoutEnumerator.CountPanels(Indicators, isSubWindowVisible: true) > 0;

    IReadOnlyList<string> IChartRenderSettings.ComparisonTargets => ComparisonTargets;
    SeriesColorIndex IChartRenderSettings.SeriesColorIndex => SeriesColorIndex;
    bool IChartRenderSettings.IsSubWindowVisible => EffectiveIsSubWindowVisible;
    bool IChartRenderSettings.InvertOscillator => InvertOscillator;
    double IChartRenderSettings.DefaultDrawingThickness => _chartSettingsManager?.Current.DefaultStrokeThickness ?? 1.0;
    bool IChartRenderSettings.CrosshairLabelVisible => _chartSettingsManager?.Current.CrosshairLabelVisible ?? true;
    bool IChartRenderSettings.ShowTickerInsteadOfValue => ShowTickerInsteadOfValue;
    public event Action? SettingsChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabHeaderText))]
    private bool _isSyncEnabled = true;
    private bool _isReceivingTimeframeSync;
    private bool _isReceivingPeriodSync;

    partial void OnIsSyncEnabledChanged(bool value)
    {
        if (value)
        {
            // Sync was turned ON: Immediately fetch current state from Main Chart
            PerformInitialSync();
        }
    }

    private void PerformInitialSync()
    {
        var request = new CurrentTickerRequestMessage();
        _messenger.Send(request);
        if (request.HasReceivedResponse)
        {
            var newSymbol = request.Response;
            if (!string.IsNullOrEmpty(newSymbol) && !string.Equals(Symbol, newSymbol, StringComparison.OrdinalIgnoreCase))
            {
                Symbol = newSymbol;
            }
        }

        var periodReq = new CurrentPeriodRequestMessage();
        _messenger.Send(periodReq);
        if (periodReq.HasReceivedResponse)
        {
            if (MaxCandleCount != periodReq.Response)
            {
                _isReceivingPeriodSync = true;
                try
                {
                    MaxCandleCount = periodReq.Response;
                }
                finally
                {
                    _isReceivingPeriodSync = false;
                }
            }
        }

        var tfReq = new CurrentTimeframeRequestMessage();
        _messenger.Send(tfReq);
        if (tfReq.HasReceivedResponse)
        {
            if (SelectedTimeFrame != tfReq.Response)
            {
                _isReceivingTimeframeSync = true;
                try
                {
                    SelectedTimeFrame = tfReq.Response;
                }
                finally
                {
                    _isReceivingTimeframeSync = false;
                }
            }
        }

        _ = LoadDataCommand.ExecuteAsync(null);
    }

    // Zero-Allocation collections for ComboBoxes
    public static IReadOnlyList<TimeframeType> TimeframeOptions { get; } = new[]
    {
        TimeframeType.Daily,
        TimeframeType.Weekly,
        TimeframeType.Monthly
    };
    public static IReadOnlyList<ChartType> ChartTypeOptions { get; } = Enum.GetValues<ChartType>();

    // Tickers will be populated from data provider
    [ObservableProperty]
    private ObservableCollection<string> _availableTickers = new();



    public void Receive(TickerSelectedMessage message)
    {
        if(ObjectManager.Adoption is { } pending && IsSyncEnabled)
        { var request=message; pending.Defer(nameof(Symbol),()=>{if(!_isDisposed) Receive(request);},false);return; }
        if (IsSyncEnabled && !string.IsNullOrEmpty(message.Value) && !string.Equals(Symbol, message.Value, StringComparison.OrdinalIgnoreCase))
        {
            Symbol = message.Value;
        }
    }

    public void Receive(TickerRowClickedMessage message)
    {
        if (!IsSyncEnabled || message == null) return;

        var provider = _universeSuggestionProvider?.Value ?? App.Current?.Services?.GetService<Services.IUniverseSuggestionProvider>();
        Guid? resolvedId = provider?.ResolveTargetGroupId(message);
        string? nextGroupId = resolvedId?.ToString("D");

        if (string.Equals(_clickedUniverseGroupId, nextGroupId, StringComparison.Ordinal))
        {
            return;
        }

        _clickedUniverseGroupId = nextGroupId;
        if (Indicators.Any(HasEmptyUniverseGroupId))
        {
            CalculateIndicatorsAsync();
        }
    }

    /// <summary>
    /// Handles bulk sync completion notifications from TickerListViewModel.
    /// When the currently displayed symbol's data is refreshed via MultiSync,
    /// the chart is reloaded to display the latest candles.
    /// </summary>
    public void Receive(TickerDataRefreshedMessage message)
    {
        if (!string.IsNullOrEmpty(message.Value)
            && string.Equals(Symbol, message.Value, StringComparison.OrdinalIgnoreCase))
        {
            _dispatcherService.Post(async () => await LoadDataAsync());
        }
    }

    public void Receive(ChartPeriodChangedMessage message)
    {
        if (ReferenceEquals(message.Sender, this)) return;
        if (!IsSyncEnabled) return;
        if (message.Sender is ChartViewModel senderVm && !senderVm.IsSyncEnabled) return;

        if (MaxCandleCount != message.Value)
        {
            _isReceivingPeriodSync = true;
            try
            {
                MaxCandleCount = message.Value;
            }
            finally
            {
                _isReceivingPeriodSync = false;
            }
        }
    }

    public void Receive(ChartTimeframeChangedMessage message)
    {
        if(ObjectManager.Adoption is { } pending && !ReferenceEquals(message.Sender,this) && IsSyncEnabled)
        { var request=message; pending.Defer(nameof(SelectedTimeFrame),()=>{if(!_isDisposed) Receive(request);},false);return; }
        if (ReferenceEquals(message.Sender, this)) return;
        if (!IsSyncEnabled) return;
        if (message.Sender is ChartViewModel senderVm && !senderVm.IsSyncEnabled) return;

        if (SelectedTimeFrame != message.Value)
        {
            _isReceivingTimeframeSync = true;
            try
            {
                SelectedTimeFrame = message.Value;
            }
            finally
            {
                _isReceivingTimeframeSync = false;
            }
        }
    }

    [RelayCommand]
    private async Task OpenIndicatorSettingsAsync()
    {
        await DialogService.ShowIndicatorSettingsDialogAsync(Indicators, ApplyIndicators);
    }

    [RelayCommand]
    private async Task ExportChartImageAsync()
    {
        if (DialogService != null)
        {
            await DialogService.ShowExportChartImageDialogAsync(this);
        }
    }

    [RelayCommand]
    private void SetPriceScale(PriceScaleType scaleType)
    {
        PriceScale = scaleType;
    }

    [RelayCommand]
    private void ToggleInvertOscillator()
    {
        InvertOscillator = !InvertOscillator;
    }

    [RelayCommand]
    private Task SyncCurrentSymbolAsync()
    {
        var symbol = Symbol;
        if (string.IsNullOrEmpty(symbol) || _pythonService == null || _settings == null) return Task.CompletedTask;

        var syncService = App.Current?.Services?.GetService(typeof(ITickerSyncService)) as ITickerSyncService;
        if (syncService == null) return Task.CompletedTask;

        return syncService.SyncSingleTickerAsync(symbol, () => LoadDataAsync());
    }

    internal void ApplyIndicators(IEnumerable<CoreIndicatorSettings> newIndicators)
    {
        if (!_dispatcherService.CheckAccess())
        {
            _dispatcherService.Post(() => ApplyIndicators(newIndicators));
            return;
        }

        var pendingPeriodApply = PeriodSettings.Consume(newIndicators);
        Indicators.Clear();
        var idMap = new Dictionary<string, string>();
        var clonedList = new List<CoreIndicatorSettings>();

        foreach (var indicator in newIndicators)
        {
            var oldId = indicator.Id;
            var clone = indicator.Clone();
            idMap[oldId] = clone.Id;
            clonedList.Add(clone);
        }

        // Remap foreign key references (SourceIndicatorId / DynamicPeriodIndicatorId)
        foreach (var clone in clonedList)
        {
            if (!string.IsNullOrEmpty(clone.SourceIndicatorId) && idMap.TryGetValue(clone.SourceIndicatorId, out var newSourceId))
            {
                clone.SourceIndicatorId = newSourceId;
            }
            if (!string.IsNullOrEmpty(clone.DynamicPeriodIndicatorId) && idMap.TryGetValue(clone.DynamicPeriodIndicatorId, out var newDriverId))
            {
                clone.DynamicPeriodIndicatorId = newDriverId;
            }
            Indicators.Add(clone);
        }

        FinishDynamicPeriodApply(pendingPeriodApply, idMap);
        RequestRender(RenderReason.DataChanged);
    }

    [RelayCommand]
    private void ToggleSubWindow()
    {
        IsSubWindowVisible = !IsSubWindowVisible;
    }

    [RelayCommand]
    private async Task ShowIndicatorPropertiesAsync(CoreIndicatorSettings? indicator)
    {
        if (indicator == null) return;
        await DialogService.ShowIndicatorPropertiesDialogAsync(indicator, ApplySingleIndicator, Indicators);
    }

    internal void ApplySingleIndicator(CoreIndicatorSettings changedIndicator)
    {
        if (changedIndicator == null) throw new ArgumentNullException(nameof(changedIndicator));
        if (Indicators == null) return;

        if (!_dispatcherService.CheckAccess())
        {
            _dispatcherService.Post(() => ApplySingleIndicator(changedIndicator));
            return;
        }

        var pendingPeriodApply = PeriodSettings.Consume(changedIndicator);
        var existing = Indicators.FirstOrDefault(i => i != null && i.Id == changedIndicator.Id);
        if (existing != null)
        {
            bool isMathChange = changedIndicator.MathematicalVersion > 0
                || changedIndicator.PriceSource != existing.PriceSource
                || changedIndicator.SourceIndicatorId != existing.SourceIndicatorId
                || changedIndicator.DynamicPeriodIndicatorId != existing.DynamicPeriodIndicatorId;

            if (isMathChange)
            {
                int index = Indicators.IndexOf(existing);
                if (index >= 0)
                {
                    changedIndicator.MathematicalVersion = Math.Max(existing.MathematicalVersion + 1, existing.MathematicalVersion + changedIndicator.MathematicalVersion);
                    Indicators[index] = changedIndicator;
                }
            }
            else
            {
                string? mainZeroSeries = IndicatorResult.MainSeriesName;
                bool prevOverlay = existing.IsOverlay;
                bool nextOverlay = changedIndicator.IsOverlay;
                bool rangeMembershipChanged =
                    existing.IsEnabled != changedIndicator.IsEnabled ||
                    prevOverlay != nextOverlay ||
                    !string.Equals(existing.OverlayPanelId, changedIndicator.OverlayPanelId, StringComparison.Ordinal) ||
                    existing.IsMainSeriesVisible != changedIndicator.IsMainSeriesVisible ||
                    SeriesRenderStyleCatalog.RequiresZeroBaselineInYRange(existing, mainZeroSeries, PriceScaleType.Linear) !=
                    SeriesRenderStyleCatalog.RequiresZeroBaselineInYRange(changedIndicator, mainZeroSeries, PriceScaleType.Linear);

                existing.Color = changedIndicator.Color;
                existing.Thickness = changedIndicator.Thickness;
                existing.DotSize = changedIndicator.DotSize;
                existing.Style = changedIndicator.Style;
                existing.IsEnabled = changedIndicator.IsEnabled;
                existing.IsOverlay = changedIndicator.IsOverlay;
                existing.OverlayPanelId = changedIndicator.OverlayPanelId;
                existing.UseUpDownColors = changedIndicator.UseUpDownColors;
                existing.UpColor = changedIndicator.UpColor;
                existing.DownColor = changedIndicator.DownColor;
                existing.ShowCrossMarkers = changedIndicator.ShowCrossMarkers;
                existing.ShowAxisLabel = changedIndicator.ShowAxisLabel;
                existing.IsMainSeriesVisible = changedIndicator.IsMainSeriesVisible;
                existing.MainRenderPrimitive = changedIndicator.MainRenderPrimitive;

                if (existing.SeriesColors != null && changedIndicator.SeriesColors != null)
                {
                    foreach (var src in changedIndicator.SeriesColors)
                    {
                        var dst = FindMatchingSeriesColor(existing.TypeEnum, existing.SeriesColors, src);
                        if (dst != null)
                        {
                            string probeSeries = dst.TargetSeries is { Count: > 0 } ? dst.TargetSeries[0] : (src.TargetSeries is { Count: > 0 } ? src.TargetSeries[0] : dst.Name);
                            bool prevRequiresZero = !prevOverlay && SeriesRenderStyleCatalog.IsZeroBaselinePrimitive(
                                (dst.RenderPrimitive is { } dstP && SeriesRenderStyleCatalog.IsSelectablePrimitive(dstP))
                                    ? dstP
                                    : SeriesRenderStyleCatalog.ResolveDefaultPrimitive(existing, probeSeries),
                                existing.IncludeZeroBaseline);
                            bool nextRequiresZero = !nextOverlay && SeriesRenderStyleCatalog.IsZeroBaselinePrimitive(
                                (src.RenderPrimitive is { } srcP && SeriesRenderStyleCatalog.IsSelectablePrimitive(srcP))
                                    ? srcP
                                    : SeriesRenderStyleCatalog.ResolveDefaultPrimitive(changedIndicator, probeSeries),
                                changedIndicator.IncludeZeroBaseline);

                            if (dst.IsVisible != src.IsVisible || prevRequiresZero != nextRequiresZero)
                            {
                                rangeMembershipChanged = true;
                            }

                            dst.Color = src.Color;
                            dst.IsVisible = src.IsVisible;
                            dst.RenderPrimitive = src.RenderPrimitive;
                        }
                        else
                        {
                            existing.SeriesColors.Add(src.Duplicate());
                            rangeMembershipChanged = true;
                        }
                    }

                    for (int i = existing.SeriesColors.Count - 1; i >= 0; i--)
                    {
                        if (FindMatchingSeriesColor(existing.TypeEnum, changedIndicator.SeriesColors, existing.SeriesColors[i]) == null)
                        {
                            existing.SeriesColors.RemoveAt(i);
                            rangeMembershipChanged = true;
                        }
                    }
                }
                RequestRender(rangeMembershipChanged ? RenderReason.DataChanged : RenderReason.VisualChanged);
            }
            FinishDynamicPeriodApply(pendingPeriodApply);
        }
    }

    internal void FinishDynamicPeriodApply(DynamicPeriodSettingsCollection.PendingApply? pending,
        IReadOnlyDictionary<string, string>? remap = null)
    {
        if (PeriodSettings.Finish(pending, remap)) CalculateIndicatorsAsync();
    }

    private static SeriesColorConfig? FindMatchingSeriesColor(
        IndicatorType? indicatorType,
        IEnumerable<SeriesColorConfig> candidates,
        SeriesColorConfig target)
    {
        if (!string.IsNullOrEmpty(target.Name))
        {
            foreach (var c in candidates)
            {
                if (!string.IsNullOrEmpty(c.Name) && string.Equals(c.Name, target.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return c;
                }
            }
        }

        if (target.TargetSeries is { Count: > 0 })
        {
            foreach (var c in candidates)
            {
                if (c.TargetSeries == null || c.TargetSeries.Count == 0) continue;
                for (int i = 0; i < target.TargetSeries.Count; i++)
                {
                    for (int j = 0; j < c.TargetSeries.Count; j++)
                    {
                        if (SeriesRenderStyleCatalog.AreSeriesNamesEquivalent(indicatorType, c.TargetSeries[j], target.TargetSeries[i]))
                        {
                            return c;
                        }
                    }
                }
            }
        }

        return null;
    }

    public void Dispose()
    {
        if(ObjectManager.Adoption is { } pending) { pending.RequestClose(Dispose);return; }
        // Repeat-safe: only the first caller runs the teardown below; later calls touch no resource.
        if (Interlocked.Exchange(ref _disposeClaimed, 1) != 0) return;

        _isDisposed = true;
        Interlocked.Increment(ref _aiOverlayRefreshSequence);
        AiOverlayStore.Clear();
        _predictionRequestId++;
        _attentionHeatmap?.Dispose();

        _messenger?.UnregisterAll(this);

        if (_chartSettingsManager != null)
        {
            _chartSettingsManager.SettingsChanged -= OnGlobalSettingsChanged;
        }

        if (_performanceProfileService != null)
        {
            _performanceProfileService.ActiveProfileChanged -= OnPerformanceProfileChanged;
        }

        _drawingEditCoordinator?.Dispose();
        _drawingEditCoordinator = null;
        _syntheticDrawingSession = null;

        FlushPendingDrawings();

        if (_themeManager != null)
        {
            _themeManager.PropertyChanged -= OnThemeManagerPropertyChanged;
        }

        if (Indicators != null)
        {
            Indicators.CollectionChanged -= OnIndicatorsCollectionChanged;

            // Critical Fix: Unsubscribe from individual indicator settings to prevent reference leaks
            foreach (var item in _subscribedIndicators)
            {
                item.PropertyChanged -= IndicatorSetting_PropertyChanged;
            }
            _subscribedIndicators.Clear();
        }

        if (ComparisonTargets != null)
        {
            ComparisonTargets.CollectionChanged -= OnComparisonTargetsChanged;
        }

        SameAxisComparisonSeries.CollectionChanged -= OnSameAxisComparisonSeriesChanged;
        SetSameAxisComparisonPrepared(null);

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        _chartUpdateCts?.Cancel();
        _chartUpdateCts?.Dispose();
        _chartUpdateCts = null;

        _indicatorCalcCts?.Cancel();
        _indicatorCalcCts?.Dispose();
        _indicatorCalcCts = null;

        var deferredCts = Interlocked.Exchange(ref _deferredRecalcCts, null);
        if (deferredCts != null)
        {
            try { deferredCts.Cancel(); } catch (ObjectDisposedException) { }
            deferredCts.Dispose();
        }

        CancelPreviousDtwCts(replacement: null);
        CancelPreviousRelLineCts(replacement: null);

        _displayModeSubject.OnCompleted();
        _displayModeSubject.Dispose();

        // _loadLock is deliberately NOT disposed: a load that still holds it releases it in its finally block, and a disposed
        // SemaphoreSlim would throw there (and would not wake waiters that are already queued). It owns no unmanaged resource.

        // Clear collections to release references
        Candles = Array.Empty<CoreCandleData>();

        GC.SuppressFinalize(this);
    }

    [ObservableProperty]
    private ComparisonMode _comparisonMode = ComparisonMode.Performance;

    partial void OnComparisonModeChanged(ComparisonMode value)
    {
        if (ChartType == ChartType.RelativePerformance)
        {
            ResetMainYScale();
            ResetAllPanelYScales();
        }
        RequestRender(RenderReason.DataChanged);
    }

    [ObservableProperty]
    private int _comparisonZScorePeriod = ComparisonSeriesDefaults.DefaultZScorePeriod;

    partial void OnComparisonZScorePeriodChanged(int value) => RequestRender(RenderReason.DataChanged);

    partial void OnComparisonTargetsChanged(ObservableCollection<string> value)
    {
        if (value != null)
        {
            // Ensure no duplicate or self-comparison on initial assignment
            var toRemove = value.FirstOrDefault(t => string.Equals(t, Symbol, StringComparison.OrdinalIgnoreCase));
            if (toRemove != null) value.Remove(toRemove);

            value.CollectionChanged += OnComparisonTargetsChanged;
            CalculateComparisonDataAsync();
        }
    }

    /// <summary>
    /// Triggered by CommunityToolkit.Mvvm when the Symbol property changes.
    /// Ensures that the new base symbol is not present in the comparison targets.
    /// </summary>
    private void OnSymbolChanged(string value)
    {
        InvalidateHilbertDiagnostics();
        ClearIndicatorSoftWarning();
        ResetMainYScale();
        ResetAllPanelYScales();
        LastCrosshairAnchor = null;
        if (!_applyingRlReplay) ClearRlPresentation();
        HasOhlcWarning = false;
        OhlcWarningText = string.Empty;
        if (string.IsNullOrEmpty(value)) return;
        _predictionRequestId++;
        CurrentPrediction = null;
        ClearModelAnalysis();
        PredictionDisplay = null;

        // Security validation to prevent Directory Traversal or injection
        string candidateSymbol = value.Trim();
        if (candidateSymbol.Contains('%'))
        {
            try
            {
                candidateSymbol = Uri.UnescapeDataString(candidateSymbol);
            }
            catch (UriFormatException)
            {
                // Fallback to raw string if percent-encoding is malformed
            }
        }

        Core.Services.SymbolLookupSnapshot? activeSnapshot = _currentLookupSnapshot ?? Core.Services.SymbolLookupSnapshotScope.Current;
        bool isAmbiguous = Core.Services.SymbolLookupSnapshot.IsAmbiguousHyphenatedCandidate(candidateSymbol);
        bool handledAsSynthetic = false;
        if (isAmbiguous)
        {
            if (activeSnapshot != null)
            {
                Core.Services.SymbolClassification classified = activeSnapshot.Classify(candidateSymbol);
                if (classified.IsSynthetic && classified.ParsedExpression is { } parsedExpr)
                {
                    handledAsSynthetic = true;
                    if (!ApplySyntheticSymbolNormalization(value, candidateSymbol, parsedExpr))
                    {
                        return;
                    }
                }
                else if (classified.IsLiteral)
                {
                    if (!_isNormalizingSymbol && value != classified.CanonicalSymbol)
                    {
                        _isNormalizingSymbol = true;
                        try
                        {
                            Symbol = classified.CanonicalSymbol;
                            return;
                        }
                        finally
                        {
                            _isNormalizingSymbol = false;
                        }
                    }
                }
            }
            else if (Core.Models.TickerSymbol.TryCanonicalizeNonSynthetic(candidateSymbol, out string literalCanonical))
            {
                // Snapshot not loaded yet: preserve literal canonical form without inserting spaces; LoadDataInternalAsync will classify authoritatively.
                if (!_isNormalizingSymbol && value != literalCanonical)
                {
                    _isNormalizingSymbol = true;
                    try
                    {
                        Symbol = literalCanonical;
                        return;
                    }
                    finally
                    {
                        _isNormalizingSymbol = false;
                    }
                }
            }
        }
        else if (StockAnalyzer.Core.Helpers.SyntheticSymbolParser.TryParse(candidateSymbol, out var syntheticExpr))
        {
            handledAsSynthetic = true;
            if (!ApplySyntheticSymbolNormalization(value, candidateSymbol, syntheticExpr))
            {
                return;
            }
        }

        if (!isAmbiguous && !handledAsSynthetic)
        {
            if (!StockAnalyzer.Core.Models.TickerSymbol.IsAcceptedSymbolFormat(candidateSymbol, StockAnalyzer.Core.Models.TickerSymbolLimits.ChartMaxLength))
            {
                _logger?.LogWarning("Invalid symbol format detected: {Symbol}", candidateSymbol);
                Symbol = _previousSymbol ?? StockAnalyzer.Core.ChartConstants.DefaultSymbol;
                return;
            }

            string upperSymbol = candidateSymbol.ToUpperInvariant();
            if (!_isNormalizingSymbol && value != upperSymbol)
            {
                _isNormalizingSymbol = true;
                try
                {
                    Symbol = upperSymbol;
                    return;
                }
                finally
                {
                    _isNormalizingSymbol = false;
                }
            }
        }

        // Broadcast change for title synchronization (Phase 3 remediation).
        // Deferred via dispatcher: sending this synchronously here re-enters the messenger
        // (tab title sync in MainWindowViewModel/DetachedTabManager) inside the Symbol
        // setter's own call stack, which can race with ViewSwitcher's cached-view
        // reattachment and trigger Avalonia's "Visual already has a parent" crash.
        // Symbol itself stays synchronous so startup code (TryLoadDefaultWorkspaceAsync)
        // that reads Symbol right after workspace restoration still sees the correct value.
        _dispatcherService.Post(() =>
        {
            if (_isDisposed) return;
            _messenger.Send(new ChartSymbolChangedMessage(this, value));
        });

        if (_drawingsOwnerSymbol != null && !string.Equals(_drawingsOwnerSymbol, value, StringComparison.OrdinalIgnoreCase))
        {
            _hasLeftSyntheticOwner = true;
        }

        _previousSymbol = value;

        // Drive the seasonality overlay only from an actual symbol change (user pick or a restored
        // workspace symbol) - never from the startup default-symbol auto-load, which fires
        // OnCandlesChanged but not this. Keeps a freshly opened / restored Seasonality Chart tab idle
        // until the user has actually chosen a symbol.
        _seasonalityChartDataSource?.SetActiveSymbol(value);

        SyncSameAxisPrimarySymbol(value);
        if (IsSameAxisComparisonEnabled && IsSupportedSameAxisChartType(ChartType))
        {
            _ = CalculateSameAxisComparisonDataAsync();
        }

        if (!_applyingRlReplay) _ = LoadDataCommand.ExecuteAsync(null);
    }

    [ObservableProperty]
    private IReadOnlyDictionary<string, IIndicatorResult>? _indicatorResults;

    [ObservableProperty]
    private bool _isHeavyIndicatorCalculating;

    [ObservableProperty]
    private string _heavyIndicatorProgressText = string.Empty;

    [ObservableProperty]
    private string _indicatorSoftWarningText = string.Empty;

    [ObservableProperty]
    private bool _hasIndicatorSoftWarning;

    [ObservableProperty]
    private string _ohlcWarningText = string.Empty;

    [ObservableProperty]
    private bool _hasOhlcWarning;

    [RelayCommand]
    private void DismissOhlcWarning()
    {
        OhlcWarningText = string.Empty;
        HasOhlcWarning = false;
    }

    [RelayCommand]
    private void CancelIndicatorCalculation()
    {
        InvalidateHilbertDiagnostics();
        Interlocked.Increment(ref _indicatorCalcId);
        try { _indicatorCalcCts?.Cancel(); } catch (ObjectDisposedException) { }
        IsHeavyIndicatorCalculating = false;
        HeavyIndicatorProgressText = string.Empty;
    }

    [RelayCommand]
    private void DismissIndicatorWarning() => ClearIndicatorSoftWarning();

    internal void ClearIndicatorSoftWarning()
    {
        IndicatorSoftWarningText = string.Empty;
        HasIndicatorSoftWarning = false;
    }

    internal static bool ShouldTriggerHeavyProgressGate(bool featureEnabled, long estimatedOps)
        => featureEnabled && estimatedOps >= Core.Services.Analysis.IndicatorWorkloadEstimator.HeavyCalculationOpsThreshold;

    private sealed class HeavyProgressGateState
    {
        private int _completed;
        public bool IsCompleted => Volatile.Read(ref _completed) != 0;
        public void MarkCompleted() => Interlocked.Exchange(ref _completed, 1);
    }

    private void OnPerformanceProfileChanged(object? sender, Core.Models.Settings.PerformanceProfile profile)
    {
        if (!profile.Parameters.EnableHeavyCalculationProgressAndWarning)
        {
            _dispatcherService.Post(static state =>
            {
                var vm = (ChartViewModel)state!;
                if (!vm._isDisposed)
                {
                    vm.ClearIndicatorSoftWarning();
                }
            }, this);
        }
    }

    private int _indicatorCalcId = 0;
    private Dictionary<string, long> _lastMathVersions = new();
    private long _lastPeriodGeneration = -1;
    private int _lastCandleCount = 0;
    private string? _lastSymbol;
    private string? _previousSymbol;
    private bool _isNormalizingSymbol;
    private TimeframeType? _lastTimeFrame;
    private ChartType? _lastChartType;
    private decimal _lastEffectiveSize = 0m;
    private int _lastAdapterCount = 0;
    private int _lastExtendedLookbackBarCount = 0;
    private string? _clickedUniverseGroupId;
    private string? _lastDynamicUniverseGroupId;
    private CancellationTokenSource? _indicatorCalcCts;
    private CancellationTokenSource? _deferredRecalcCts;
    private long _deferredRecalcGeneration;
    private readonly Core.Services.IPerformanceProfileService? _performanceProfileService;

    // Extended-Lookback (Warm-up) Calculation Control: when EnableExtendedLookbackForIndicators is
    // active and the current chart type is eligible, LoadDataInternalAsync fetches extra leading
    // historical bars beyond MaxCandleCount and stashes the full fetched array here. Candles keeps
    // exactly MaxCandleCount bars (rendered/scrollable range is never extended). CalculateIndicatorsAsync
    // calculates over this extended array and trims the results back to Candles.Count.
    private IReadOnlyList<CoreCandleData>? _extendedCalculationCandles;
    private int _extendedLookbackBarCount = 0;

    // Buffer reuse to prevent heap allocations in hot-path (ZeroAllocation)
    private readonly List<CoreIndicatorSettings> _subscribedIndicators = new();

    private sealed record HilbertRows(CoreIndicatorSettings Settings, long Version, IIndicatorResult Result,
        IReadOnlyList<CoreCandleData> Candles, int Generation, IReadOnlyList<DrawingCalculatedValue> Rows);
    private Dictionary<string, HilbertRows>? _hilbertRows;
    private long _hilbertContextRevision;

    private void InvalidateHilbertDiagnostics()
    {
        _hilbertContextRevision++;
        if (_hilbertRows == null) return;
        _hilbertRows = null;
        OnPropertyChanged(nameof(HilbertDiagnosticsRevision));
    }

    internal long HilbertDiagnosticsRevision => _hilbertContextRevision;

    private static bool SupportsHilbertDiagnostics(ChartType chartType) =>
        chartType is ChartType.Candlestick or ChartType.Line or ChartType.Area or ChartType.Dot or ChartType.OHLCBar or ChartType.Invisible;

    // The caller must reject a historical index before entering this latest-only lookup.
    internal IReadOnlyList<DrawingCalculatedValue>? GetHilbertDiagnosticRows(CoreIndicatorSettings setting,
        IIndicatorResult? chosenResult, int index)
    {
        if (index < 0 || index != Candles.Count - 1 || !SupportsHilbertDiagnostics(ChartType)
            || IsSameAxisComparisonEnabled || !setting.IsEnabled || chosenResult is not IndicatorResult
            || _hilbertRows == null || !_hilbertRows.TryGetValue(setting.Id, out var entry)
            || !ReferenceEquals(entry.Settings, setting) || entry.Version != setting.MathematicalVersion
            || !ReferenceEquals(entry.Result, chosenResult) || !ReferenceEquals(entry.Candles, Candles)
            || entry.Generation != _indicatorCalcId)
            return null;
        return entry.Rows;
    }

    private void PublishHilbertDiagnostics(int generation, long contextRevision,
        IReadOnlyList<CoreCandleData> candles, string symbol, TimeframeType timeFrame, ChartType chartType,
        bool confirmed, (CoreIndicatorSettings Setting, long Version)[] settings,
        IReadOnlyDictionary<string, IIndicatorResult>? previous,
        IReadOnlyDictionary<string, IIndicatorResult> results)
    {
        if (!confirmed || generation != _indicatorCalcId || contextRevision != _hilbertContextRevision
            || !ReferenceEquals(candles, Candles) || Symbol != symbol || SelectedTimeFrame != timeFrame
            || ChartType != chartType || IsSameAxisComparisonEnabled || !ReferenceEquals(results, IndicatorResults))
            return;

        Dictionary<string, HilbertRows>? published = null;
        foreach (var (setting, version) in settings)
        {
            if (!setting.IsEnabled || setting.TypeEnum != IndicatorType.HilbertTransform || version != setting.MathematicalVersion || !Indicators.Contains(setting)
                || !results.TryGetValue(setting.Id, out var result) || result is not IndicatorResult
                || !result.IsSuccessful || result.Count != candles.Count
                || (previous?.TryGetValue(setting.Id, out var old) == true && ReferenceEquals(old, result))
                || result.CustomData is not Core.Analysis.HilbertPolarSnapshot sample || sample.FinalIndex != candles.Count - 1)
                continue;
            var rows = new List<DrawingCalculatedValue>(4);
            Core.Drawing.HilbertPolarCalculatedValueRows.AppendSnapshot(sample.Hilbert, sample.Polar, rows);
            (published ??= new(StringComparer.Ordinal)).Add(setting.Id, new(setting, version, result, candles, generation, rows.AsReadOnly()));
        }
        _hilbertRows = published;
    }

    private void CalculateIndicatorsAsync()
    {
        var currentId = Interlocked.Increment(ref _indicatorCalcId);
        InvalidateHilbertDiagnostics();
        long hilbertContextRevision = _hilbertContextRevision;

        // Debounce: Cancel previous pending task if any
        _indicatorCalcCts?.Cancel();
        _indicatorCalcCts = new CancellationTokenSource();
        var cts = _indicatorCalcCts;
        IsHeavyIndicatorCalculating = false;
        HeavyIndicatorProgressText = string.Empty;

        var snapshotCandles = Candles;
        bool canonicalDailyLoaded = _canonicalDailyLoaded is { } proof && ReferenceEquals(snapshotCandles, proof.Candles)
            && string.Equals(Symbol, proof.Symbol, StringComparison.Ordinal);
        object? historyProvider = (object?)_timeFrameManager ?? _dataService;
        bool loadedHistoryWindow = _loadedFullHistoryWindow is { } loadedProof
            && ReferenceEquals(snapshotCandles, loadedProof.Candles)
            && string.Equals(Symbol, loadedProof.Symbol, StringComparison.Ordinal)
            && loadedProof.Frame == SelectedTimeFrame.ToCoreTimeFrame()
            && ReferenceEquals(historyProvider, loadedProof.Provider);
        long periodGeneration = PeriodSettings.Generation;
        var periodBindings = PeriodSettings.Bindings;
        var snapshotSettings = Indicators.ToList(); // Still need a stable list for BG calculation
        var hilbertSettings = snapshotSettings.Where(s => s.IsEnabled && s.TypeEnum == IndicatorType.HilbertTransform)
            .Select(s => (s, s.MathematicalVersion)).ToArray();
        var priorResultsForHilbert = IndicatorResults;
        bool confirmedHilbert = loadedHistoryWindow && snapshotCandles.Count > 0 && SupportsHilbertDiagnostics(ChartType)
            && !IsSameAxisComparisonEnabled && (_loadedSource is { } cutoffProof && ReferenceEquals(cutoffProof.Candles, snapshotCandles))
            && (SelectedTimeFrame.ToCoreTimeFrame() == TimeFrame.D1
                || (TimeFrameAggregator.IsPeriodFrame(SelectedTimeFrame.ToCoreTimeFrame()) && cutoffProof.Cutoff is DateTime cutoff
                    && !TimeFrameAggregator.IsPartialPeriod(snapshotCandles[^1].Timestamp, SelectedTimeFrame.ToCoreTimeFrame(), TimeFrameAggregator.ReferenceDate(cutoff, null))));
        string? effectiveDynamicGroupId = snapshotSettings.Any(s => s.IsEnabled && HasEmptyUniverseGroupId(s))
            ? _clickedUniverseGroupId
            : null;

        var chartType = ChartType;
        var symbol = Symbol;
        var timeFrame = SelectedTimeFrame;

        var effectiveSize = chartType switch
        {
            ChartType.Renko => EffectiveRenkoBrickSize,
            ChartType.PointAndFigure => EffectivePnfBoxSize,
            ChartType.Kagi => EffectiveKagiReversalAmount,
            _ => 0m
        };

        // Capture active adapter references and dispatcher before passing into Task
        var renkoAdapter = _renkoDataAdapter;
        var pnfAdapter = _pnfDataAdapter;
        var kagiAdapter = _kagiDataAdapter;
        var extendedCandlesSnapshot = _extendedCalculationCandles;
        var extendedLookbackSnapshot = _extendedLookbackBarCount;
        var dispatcher = _dispatcherService;
        var dataService = _dataService;

        if (snapshotCandles.Count == 0 || snapshotSettings.Count == 0)
        {
            dispatcher.Post<(ChartViewModel vm, int id)>((state) =>
            {
                if (state.id != state.vm._indicatorCalcId || state.vm._isDisposed ||
                    state.vm.PeriodSettings.Generation != periodGeneration) return;

                state.vm.IsHeavyIndicatorCalculating = false;
                state.vm.HeavyIndicatorProgressText = string.Empty;
                state.vm.ClearIndicatorSoftWarning();
                state.vm.IndicatorResults = new Dictionary<string, IIndicatorResult>();
                state.vm.PeriodSettings.PublishProof(periodGeneration, state.vm.IndicatorResults);
                state.vm.RequestRender(RenderReason.DataChanged);
                state.vm._messenger.Send(new StockAnalyzer.Avalonia.Common.IndicatorResultsUpdatedMessage());
            }, (this, currentId));
            return;
        }

        _ = Task.Run(async () =>
        {
            // Debounce delay to batch rapid property changes (e.g. slider drag)
            try { await Task.Delay(StockAnalyzer.Avalonia.Common.ChartConstants.IndicatorCalculationDebounceDelay, cts.Token); }
            catch (OperationCanceledException) { return; }

            IReadOnlyList<CoreCandleData> targetCandles = snapshotCandles;
            CoreCandleData[]? pooledArray = null;

            try
            {
                // [Data Adapter Extraction Logic]
                StockAnalyzer.ZeroAllocation.IZeroAllocChartDataAdapter? activeAdapter = chartType switch
                {
                    ChartType.Renko => renkoAdapter,
                    ChartType.PointAndFigure => pnfAdapter,
                    ChartType.Kagi => kagiAdapter,
                    _ => null
                };

                if (activeAdapter != null && activeAdapter.Count > 0)
                {
                    var count = activeAdapter.Count;
                    pooledArray = System.Buffers.ArrayPool<CoreCandleData>.Shared.Rent(count);

                    var tsMem = activeAdapter.Timestamps;
                    var opensMem = activeAdapter.Opens;
                    var highsMem = activeAdapter.Highs;
                    var lowsMem = activeAdapter.Lows;
                    var closesMem = activeAdapter.Closes;
                    var volsMem = activeAdapter.Volumes;

                    for (int i = 0; i < count; i++)
                    {
                        pooledArray[i] = new CoreCandleData(
                            tsMem.Span[i],
                            opensMem.Span[i],
                            highsMem.Span[i],
                            lowsMem.Span[i],
                            closesMem.Span[i],
                            volsMem.Span[i]);
                    }
                    targetCandles = new ArraySegment<CoreCandleData>(pooledArray, 0, count);
                }

                // Extended-Lookback (Warm-up) Calculation Control: when active (never for
                // Renko/Kagi/PointAndFigure, which already replaced targetCandles above with their
                // brick/column series), calculate over the extended candle array so long-period
                // indicators get their full warm-up input; the result is trimmed back to
                // snapshotCandles.Count below via the existing SlicedIndicatorResult mechanism.
                bool extensionActive = activeAdapter == null && extendedCandlesSnapshot != null && extendedLookbackSnapshot > 0;
                if (extensionActive)
                {
                    targetCandles = extendedCandlesSnapshot!;
                }

                // 1. PERFORMANCE OPTIMIZATION: Skip math if only visual properties (Color, Thickness) changed.
                bool needsFullRecalc = true;
                int adapterCount = activeAdapter?.Count ?? 0;
                if (snapshotCandles.Count == _lastCandleCount &&
                    symbol == _lastSymbol &&
                    timeFrame == _lastTimeFrame &&
                    chartType == _lastChartType &&
                    effectiveSize == _lastEffectiveSize &&
                    adapterCount == _lastAdapterCount &&
                    extendedLookbackSnapshot == _lastExtendedLookbackBarCount &&
                    string.Equals(effectiveDynamicGroupId, _lastDynamicUniverseGroupId, StringComparison.Ordinal) &&
                    periodGeneration == _lastPeriodGeneration &&
                    snapshotSettings.Count == _lastMathVersions.Count)
                {
                    bool mathChanged = false;
                    foreach (var s in snapshotSettings)
                    {
                        if (!_lastMathVersions.TryGetValue(s.Id, out var lastVersion) || s.MathematicalVersion != lastVersion)
                        {
                            mathChanged = true;
                            break;
                        }
                    }
                    if (!mathChanged) needsFullRecalc = false;
                }

                var resolvedSettings = snapshotSettings.Any(IndicatorTimeframePolicy.HasOwnChainInput)
                    && _analysisPipelineService is Core.Services.Analysis.AnalysisPipelineService proofPipeline
                    ? proofPipeline.ResolveAllSettings(snapshotSettings) : snapshotSettings;
                var dailySettings = resolvedSettings.Where(s => s.IsEnabled && s.TypeEnum is { } type && IndicatorTimeframePolicy.RequiresCanonicalDaily(type)).ToList();
                bool hasDailyOnly = dailySettings.Count != 0;
                var fullHistorySettings = resolvedSettings.Where(s => s.IsEnabled && ScreenerHistoryRequirements.NeedsVerifiedHistory(s.TypeEnum)).ToList();
                bool hasFullHistory = fullHistorySettings.Count > 0;
                bool validFullHistoryWindow = loadedHistoryWindow && chartType.IsTimeBased() && activeAdapter == null;
                if (hasFullHistory && validFullHistoryWindow && !ReferenceEquals(snapshotCandles, _lastFullHistoryProofSnapshot))
                    needsFullRecalc = true;
                HashSet<string>? refusedCached = null;
                if (!needsFullRecalc && hasDailyOnly)
                {
                    bool proven = canonicalDailyLoaded && chartType.IsTimeBased() && activeAdapter == null
                        && ReferenceEquals(snapshotCandles, _lastDailyProofSnapshot);
                    foreach (var s in dailySettings)
                        if (!IndicatorTimeframePolicy.CanCalculateCanonicalDaily(s.TypeEnum!.Value, proven, timeFrame.ToCoreTimeFrame(), s.Timeframe)
                            || IndicatorTimeframePolicy.HasOwnChainInput(s))
                            (refusedCached ??= new(StringComparer.Ordinal)).Add(s.Id);
                    if (refusedCached is not null)
                    {
                        int count;
                        do
                        {
                            count = refusedCached.Count;
                            foreach (var s in resolvedSettings)
                                if (refusedCached.Contains(s.SourceIndicatorId ?? string.Empty) || refusedCached.Contains(s.DynamicPeriodIndicatorId ?? string.Empty))
                                    refusedCached.Add(s.Id);
                        } while (refusedCached.Count != count);
                    }
                }
                Dictionary<string, string>? refusedFullHistory = null;
                if (!needsFullRecalc && hasFullHistory)
                {
                    foreach (var s in fullHistorySettings)
                        if (!validFullHistoryWindow || !ReferenceEquals(snapshotCandles, _lastFullHistoryProofSnapshot)
                            || IndicatorTimeframePolicy.HasOwnChainInput(s))
                            (refusedFullHistory ??= new(StringComparer.Ordinal))[s.Id] = FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(s.TypeEnum);
                    if (refusedFullHistory is not null)
                    {
                        int count;
                        do
                        {
                            count = refusedFullHistory.Count;
                            foreach (var s in resolvedSettings)
                                if (refusedFullHistory.TryGetValue(s.SourceIndicatorId ?? string.Empty, out string? reason)
                                    || refusedFullHistory.TryGetValue(s.DynamicPeriodIndicatorId ?? string.Empty, out reason))
                                    refusedFullHistory.TryAdd(s.Id, reason);
                        } while (refusedFullHistory.Count != count);
                    }
                }
                IReadOnlyDictionary<string, IIndicatorResult> results;
                IReadOnlyList<CoreIndicatorSettings>? ignoredTimeframeForUi = null;
                if (!needsFullRecalc && IndicatorResults != null)
                {
                    // OPTIMIZED: Re-use previous math results, only visual properties changed.
                    if (refusedCached is null && refusedFullHistory is null) results = IndicatorResults;
                    else
                    {
                        var retained = IndicatorResults.ToDictionary(pair => pair.Key, pair => pair.Value);
                        if (refusedCached is not null)
                            foreach (string id in refusedCached)
                                retained[id] = IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);
                        if (refusedFullHistory is not null)
                            foreach (var (id, reason) in refusedFullHistory)
                                retained[id] = IndicatorResult.Failure(reason);
                        results = retained;
                    }
                }
                else
                {
                    // A chart type that draws no time-based bars ignores the indicator time frame: the pipeline gets Same as Chart clones and the originals are flagged.
                    var timeframeSettings = ApplyChartTypeTimeframePolicy(snapshotSettings, chartType, out var ignoredTimeframeSettings);
                    ignoredTimeframeForUi = ignoredTimeframeSettings;
                    var pipelineSettings = ApplyDynamicUniverseGroupId(timeframeSettings, effectiveDynamicGroupId);

                    Dictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol = null;
                    Dictionary<string, IReadOnlyList<CoreCandleData>>? rawSecondaryCandlesBySymbol = null;
                    var coreTimeFrame = timeFrame.ToCoreTimeFrame();
                    if (hasDailyOnly && canonicalDailyLoaded && chartType.IsTimeBased() && activeAdapter == null && coreTimeFrame == TimeFrame.D1)
                    {
                        try
                        {
                            using IDisposable? scopeGuard = _currentLookupSnapshot is not null
                                ? Core.Services.SymbolLookupSnapshotScope.Enter(_currentLookupSnapshot)
                                : null;
                            var history = historyProvider is ITimeFrameManager manager
                                ? await manager.GetCandlesAsync(symbol, TimeFrame.D1, 0, cts.Token).ConfigureAwait(false)
                                : await dataService.LoadCandlesAsync(symbol, TimeFrame.D1, 0).ConfigureAwait(false);
                            cts.Token.ThrowIfCancellationRequested();
                            DateTime cutoff = targetCandles[^1].Timestamp;
                            var full = history.Where(c => c.Timestamp <= cutoff)
                                .Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
                            targetCandles = CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(targetCandles, full, coreTimeFrame);
                        }
                        catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw; }
                        catch (Exception ex) { _logger?.LogWarning(ex, "Canonical D1 history unavailable for {Symbol}", symbol); }
                    }
                    if (hasFullHistory && validFullHistoryWindow)
                    {
                        try
                        {
                            // This chart requested the latest snapshot, not a historical period-start cut.
                            // Reuse the actual provider/frame and prove that its full list still ends in the exact loaded window.
                            using IDisposable? scopeGuard = _currentLookupSnapshot is not null
                                ? Core.Services.SymbolLookupSnapshotScope.Enter(_currentLookupSnapshot)
                                : null;
                            var history = historyProvider is ITimeFrameManager manager
                                ? await manager.GetCandlesAsync(symbol, coreTimeFrame, 0, cts.Token).ConfigureAwait(false)
                                : await dataService.LoadCandlesAsync(symbol, coreTimeFrame, 0).ConfigureAwait(false);
                            cts.Token.ThrowIfCancellationRequested();
                            var full = history.Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
                            targetCandles = FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(
                                targetCandles, full, historyProvider!, symbol, coreTimeFrame, null);
                        }
                        catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw; }
                        catch (Exception ex) { _logger?.LogWarning(ex, "Full indicator history unavailable for {Symbol}", symbol); }
                    }
                    bool pipelineSupportsRawMtf = _analysisPipelineService is Core.Services.Analysis.ICrossTickerTimeFrameCalculation;
                    HashSet<string>? chainParticipants = null;
                    if (pipelineSettings.Any(s => s.IsEnabled
                        && s.Timeframe != IndicatorTimeframe.SameAsChart
                        && s.ParameterObject is StockAnalyzer.Core.Models.Parameters.ICrossTickerParameter ctp
                        && !string.IsNullOrWhiteSpace(ctp.ComparisonSymbol)))
                    {
                        chainParticipants = Core.Services.Analysis.IndicatorTimeframePlan.CollectChainParticipants(pipelineSettings);
                    }

                    var comparisonSymbols = ExtractComparisonSymbols(
                        pipelineSupportsRawMtf ? pipelineSettings : snapshotSettings,
                        pipelineSupportsRawMtf && chainParticipants is not null
                            ? s => Core.Services.Analysis.IndicatorTimeframePlan.Classify(s, coreTimeFrame, chainParticipants).Mode != Core.Services.Analysis.IndicatorTimeframeMode.Aligned
                            : null);

                    if (comparisonSymbols.Count > 0 && !string.IsNullOrEmpty(symbol))
                    {
                        secondaryCandlesBySymbol = new Dictionary<string, IReadOnlyList<CoreCandleData?>>(StringComparer.OrdinalIgnoreCase);

                        // 1. Check for self-comparison symbols (same ticker as current chart, supporting ^ and ./- aliases)
                        var selfSource = extensionActive ? targetCandles : snapshotCandles;
                        var selfCandles = new List<CoreCandleData?>(selfSource.Count);
                        for (int i = 0; i < selfSource.Count; i++)
                        {
                            selfCandles.Add(selfSource[i]);
                        }

                        var externalSymbols = new List<string>();
                        foreach (var sym in comparisonSymbols)
                        {
                            if (SymbolHelper.IsSameSymbol(sym, symbol))
                            {
                                secondaryCandlesBySymbol[sym] = selfCandles;
                                secondaryCandlesBySymbol[symbol] = selfCandles;
                            }
                            else
                            {
                                externalSymbols.Add(sym);
                            }
                        }


                        // 2. Load external comparison symbols (if any): their own stored bars, the whole history (a symbol that trades on more days than the
                        // chart's needs more bars to cover the same dates). The pipeline calculates on the dates both symbols have; nothing is filled in.
                        if (externalSymbols.Count > 0)
                        {
                            var requested = externalSymbols
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .Take(Core.Models.Watchlist.WatchlistConstants.MaxRelativePerformanceTargets)
                                .ToList();
                            try
                            {
                                var loaded = await ScreenerSecondaryCandles.LoadForSpellingsAsync(
                                    dataService,
                                    requested,
                                    coreTimeFrame,
                                    0,
                                    cts.Token,
                                    onSymbolError: static (sym, ex) => System.Diagnostics.Debug.WriteLine($"Error loading indicator comparison data for {sym}: {ex.Message}")).ConfigureAwait(false);
                                foreach (var sym in requested)
                                {
                                    if (loaded.Get(sym) is { } bars)
                                    {
                                        secondaryCandlesBySymbol[sym] = bars;
                                    }
                                }
                            }
                            catch (OperationCanceledException) { return; }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"Error loading indicator comparison data: {ex.Message}");
                            }
                        }
                    }

                    // 3. Load un-forward-filled raw D1 comparison candles for higher-timeframe cross-ticker indicators
                    if (pipelineSupportsRawMtf
                        && !string.IsNullOrEmpty(symbol)
                        && targetCandles.Count > 0
                        && chainParticipants is not null)
                    {
                        var mtfComparisonSymbols = ExtractComparisonSymbols(
                            pipelineSettings,
                            s => Core.Services.Analysis.IndicatorTimeframePlan.Classify(s, coreTimeFrame, chainParticipants).Mode == Core.Services.Analysis.IndicatorTimeframeMode.Aligned);

                        if (mtfComparisonSymbols.Count > 0)
                        {
                            rawSecondaryCandlesBySymbol = new Dictionary<string, IReadOnlyList<CoreCandleData>>(StringComparer.OrdinalIgnoreCase);
                            DateTime primaryEndDate = targetCandles[^1].Timestamp.Date;
                            var selfSource = extensionActive ? targetCandles : snapshotCandles;
                            var externalMtf = new List<string>(mtfComparisonSymbols.Count);

                            foreach (var sym in mtfComparisonSymbols)
                            {
                                cts.Token.ThrowIfCancellationRequested();
                                if (SymbolHelper.IsSameSymbol(sym, symbol))
                                {
                                    rawSecondaryCandlesBySymbol[sym] = selfSource;
                                    rawSecondaryCandlesBySymbol[symbol] = selfSource;
                                }
                                else
                                {
                                    externalMtf.Add(sym);
                                }
                            }

                            if (externalMtf.Count > 0)
                            {
                                var loadedMtfArrays = new CoreCandleData[externalMtf.Count][];
                                int maxParallel = Math.Clamp(Environment.ProcessorCount, 2, 4);
                                using var mtfGate = new SemaphoreSlim(maxParallel, maxParallel);
                                var loadTasks = new Task[externalMtf.Count];
                                for (int idx = 0; idx < externalMtf.Count; idx++)
                                {
                                    int slotIdx = idx;
                                    string sym = externalMtf[slotIdx];
                                    loadTasks[slotIdx] = Task.Run(async () =>
                                    {
                                        await mtfGate.WaitAsync(cts.Token).ConfigureAwait(false);
                                        try
                                        {
                                            cts.Token.ThrowIfCancellationRequested();
                                            var loadedRaw = await dataService.LoadCandlesAsync(sym, TimeFrame.D1, 0).ConfigureAwait(false);
                                            loadedMtfArrays[slotIdx] = SliceRawCandlesUpToDate(loadedRaw, primaryEndDate);
                                        }
                                        catch (OperationCanceledException)
                                        {
                                            throw;
                                        }
                                        catch (Exception ex)
                                        {
                                            System.Diagnostics.Debug.WriteLine($"Error loading raw comparison data for {sym}: {ex.Message}");
                                            loadedMtfArrays[slotIdx] = Array.Empty<CoreCandleData>();
                                        }
                                        finally
                                        {
                                            mtfGate.Release();
                                        }
                                    }, cts.Token);
                                }

                                try
                                {
                                    await Task.WhenAll(loadTasks).ConfigureAwait(false);
                                }
                                catch (OperationCanceledException)
                                {
                                    return;
                                }

                                // Always register the requested key (even when empty) so missing market data yields all-nulls rather than a contract error.
                                for (int i = 0; i < externalMtf.Count; i++)
                                {
                                    rawSecondaryCandlesBySymbol[externalMtf[i]] = loadedMtfArrays[i];
                                }
                            }
                        }
                    }

                    dispatcher.Post<(ChartViewModel vm, int id, CancellationTokenSource cts)>(static state =>
                    {
                        if (state.id != state.vm._indicatorCalcId || state.cts.IsCancellationRequested || state.vm._isDisposed) return;
                        state.vm.ClearIndicatorSoftWarning();
                    }, (this, currentId, cts));

                    bool showHeavyUi = _performanceProfileService?.ResolveEffectiveResources().IsHeavyCalculationProgressAndWarningEnabled ?? true;
                    long estimatedOps = showHeavyUi
                        ? Core.Services.Analysis.IndicatorWorkloadEstimator.EstimateTotalWorkloadOps(targetCandles.Count, pipelineSettings)
                        : 0L;

                    CancellationTokenSource? progressGateCts = null;
                    var progressGateState = new HeavyProgressGateState();
                    if (ShouldTriggerHeavyProgressGate(showHeavyUi, estimatedOps))
                    {
                        progressGateCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                        _ = Task.Delay(Core.Services.Analysis.IndicatorWorkloadEstimator.ProgressBannerShowDelayMs, progressGateCts.Token)
                            .ContinueWith(
                                t =>
                                {
                                    if (t.IsCanceled || progressGateState.IsCompleted || currentId != Volatile.Read(ref _indicatorCalcId) || _isDisposed)
                                    {
                                        return;
                                    }

                                    dispatcher.Post<(ChartViewModel vm, int id, CancellationTokenSource cts, HeavyProgressGateState gate)>(static s =>
                                    {
                                        if (s.gate.IsCompleted || s.id != s.vm._indicatorCalcId || s.cts.IsCancellationRequested || s.vm._isDisposed) return;
                                        s.vm.HeavyIndicatorProgressText = StockAnalyzer.Avalonia.Services.LocalizationManager.Instance["Chart_HeavyIndicator_Calculating"];
                                        s.vm.IsHeavyIndicatorCalculating = true;
                                    }, (this, currentId, cts, progressGateState));
                                },
                                CancellationToken.None,
                                TaskContinuationOptions.ExecuteSynchronously,
                                TaskScheduler.Default);
                    }

                    IEnumerable<CoreIndicatorSettings> calculationSettings = periodBindings.Count == 0 ? pipelineSettings
                        : new DynamicPeriodCalculationSettings(pipelineSettings, periodBindings);
                    string? aggregatedWarningText = null;
                    try
                    {
                        if (_analysisPipelineService is Core.Services.Analysis.AnalysisPipelineService diagPipeline)
                        {
                            var diagRun = await diagPipeline.CalculateChartIndicatorsWithDiagnosticsAsync(
                                targetCandles,
                                calculationSettings,
                                secondaryCandlesBySymbol,
                                rawSecondaryCandlesBySymbol,
                                timeFrame.ToCoreTimeFrame(),
                                endDate: null,
                                cts.Token).ConfigureAwait(false);
                            results = diagRun.Results;
                            if (showHeavyUi && diagRun.Diagnostics.Warnings.Count > 0)
                            {
                                aggregatedWarningText = string.Join(Environment.NewLine, diagRun.Diagnostics.Warnings);
                            }
                        }
                        else
                        {
                            results = _analysisPipelineService is Core.Services.Analysis.ICrossTickerTimeFrameCalculation crossTickerPipeline
                                ? await crossTickerPipeline.CalculateIndicatorsAsync(
                                    targetCandles,
                                    calculationSettings,
                                    secondaryCandlesBySymbol,
                                    rawSecondaryCandlesBySymbol,
                                    timeFrame.ToCoreTimeFrame(),
                                    endDate: null,
                                    cts.Token).ConfigureAwait(false)
                                : _analysisPipelineService is Core.Services.Analysis.ITimeFrameAwareIndicatorCalculation tfPipeline
                                    ? await tfPipeline.CalculateIndicatorsAsync(targetCandles, calculationSettings, secondaryCandlesBySymbol, timeFrame.ToCoreTimeFrame(), cts.Token).ConfigureAwait(false)
                                    : await _analysisPipelineService.CalculateIndicatorsAsync(targetCandles, calculationSettings, secondaryCandlesBySymbol);
                        }
                    }
                    finally
                    {
                        progressGateState.MarkCompleted();
                        if (progressGateCts != null)
                        {
                            try { progressGateCts.Cancel(); } catch (ObjectDisposedException) { }
                            progressGateCts.Dispose();
                        }

                        dispatcher.Post<(ChartViewModel vm, int id)>(static s =>
                        {
                            if (s.id != s.vm._indicatorCalcId || s.vm._isDisposed) return;
                            s.vm.IsHeavyIndicatorCalculating = false;
                            s.vm.HeavyIndicatorProgressText = string.Empty;
                        }, (this, currentId));
                    }

                    if (extensionActive)
                    {
                        // Trim the warm-up prefix back off so every downstream consumer (rendering,
                        // pan/zoom slicing, drawing recalculation) keeps seeing a result length equal
                        // to snapshotCandles.Count, exactly as when extension is inactive. Some
                        // indicators (e.g. Ichimoku's SenkouSpanA/B) legitimately emit a series longer
                        // than targetCandles.Count to carry a forward-shifted future projection; for
                        // those, CalculateRetainedCount extends the retained window so that trailing
                        // future data survives the trim instead of being discarded.
                        var trimmed = new Dictionary<string, IIndicatorResult>(results.Count);
                        foreach (var kvp in results)
                        {
                            int retainedCount = ExtendedLookbackHelper.CalculateRetainedCount(
                                kvp.Value, snapshotCandles.Count, targetCandles.Count);
                            trimmed[kvp.Key] = new StockAnalyzer.Avalonia.Views.Chart.SlicedIndicatorResult(
                                kvp.Value, extendedLookbackSnapshot, retainedCount);
                        }
                        results = trimmed;
                    }

                    // Update cache on successful full recalc
                    var newVersions = new Dictionary<string, long>();
                    foreach (var s in snapshotSettings) newVersions[s.Id] = s.MathematicalVersion;


                    // Commit results and aggregated soft warning banner together on UI dispatcher
                    dispatcher.Post<(ChartViewModel vm, int id, IReadOnlyDictionary<string, IIndicatorResult> results, CancellationTokenSource cts, IReadOnlyList<CoreIndicatorSettings>? ignoredTimeframe, string? warningText)>((state) =>
                    {
                        if (state.id != state.vm._indicatorCalcId || state.cts.IsCancellationRequested || state.vm._isDisposed ||
                            state.vm.PeriodSettings.Generation != periodGeneration) return;

                        state.vm._lastFullHistoryProofSnapshot = targetCandles is FullHistoryIndicatorInput<CoreCandleData> ? snapshotCandles : null;
                        state.vm._lastDailyProofSnapshot = FullHistoryIndicatorInput<CoreCandleData>.Original(targetCandles) is CanonicalDailyIndicatorInput<CoreCandleData> ? snapshotCandles : null;
                        state.vm._lastMathVersions = newVersions;
                        state.vm._lastCandleCount = snapshotCandles.Count;
                        state.vm._lastSymbol = symbol;
                        state.vm._lastTimeFrame = timeFrame;
                        state.vm._lastChartType = chartType;
                        state.vm._lastEffectiveSize = effectiveSize;
                        state.vm._lastAdapterCount = adapterCount;
                        state.vm._lastExtendedLookbackBarCount = extendedLookbackSnapshot;
                        state.vm._lastDynamicUniverseGroupId = effectiveDynamicGroupId;
                        state.vm._lastPeriodGeneration = periodGeneration;
                        state.vm.IndicatorResults = state.results;
                        state.vm.PeriodSettings.PublishProof(periodGeneration, state.results);
                        state.vm.PublishHilbertDiagnostics(currentId, hilbertContextRevision, snapshotCandles, symbol, timeFrame, chartType,
                            confirmedHilbert && !extensionActive && ReferenceEquals(CanonicalDailyIndicatorInput<CoreCandleData>.Original(FullHistoryIndicatorInput<CoreCandleData>.Original(targetCandles)), snapshotCandles),
                            hilbertSettings, priorResultsForHilbert, state.results);
                        bool showWarningNow = state.vm._performanceProfileService?.ResolveEffectiveResources().IsHeavyCalculationProgressAndWarningEnabled ?? true;
                        if (showWarningNow && !string.IsNullOrEmpty(state.warningText))
                        {
                            state.vm.IndicatorSoftWarningText = state.warningText;
                            state.vm.HasIndicatorSoftWarning = true;
                        }
                        else
                        {
                            state.vm.ClearIndicatorSoftWarning();
                        }

                        if (state.ignoredTimeframe != null)
                        {
                            foreach (var ignored in state.ignoredTimeframe)
                            {
                                ignored.ErrorMessage = IndicatorTimeframeMessages.ChartTypeNotApplicable;
                            }
                        }

                        if (state.vm.Candles != null && state.vm.ObjectManager != null)
                        {
                            state.vm.ScheduleDeferredRecalculations(
                                state.vm.ObjectManager.Objects,
                                state.vm.Candles,
                                state.results,
                                state.vm.Indicators,
                                state.vm.Symbol);
                        }
                        state.vm.RequestRender(RenderReason.DataChanged); // Trigger redraw
                        state.vm._messenger.Send(new StockAnalyzer.Avalonia.Common.IndicatorResultsUpdatedMessage());
                    }, (this, currentId, results, cts, ignoredTimeframeForUi, aggregatedWarningText));
                    return;
                }


                // ID check moved to dispatcher callback to avoid 'this' capture in Task.Run closure
                dispatcher.Post<(ChartViewModel vm, int id, IReadOnlyDictionary<string, IIndicatorResult> results, CancellationTokenSource cts, IReadOnlyList<CoreIndicatorSettings>? ignoredTimeframe)>((state) =>
                {
                    if (state.id != state.vm._indicatorCalcId || state.cts.IsCancellationRequested || state.vm._isDisposed ||
                        state.vm.PeriodSettings.Generation != periodGeneration) return;

                    state.vm.IndicatorResults = state.results;
                    state.vm.PeriodSettings.PublishProof(periodGeneration, state.results);
                    if (state.ignoredTimeframe != null)
                    {
                        foreach (var ignored in state.ignoredTimeframe)
                        {
                            ignored.ErrorMessage = IndicatorTimeframeMessages.ChartTypeNotApplicable;
                        }
                    }

                    if (state.vm.Candles != null && state.vm.ObjectManager != null)
                    {
                        state.vm.ScheduleDeferredRecalculations(
                            state.vm.ObjectManager.Objects,
                            state.vm.Candles,
                            state.results,
                            state.vm.Indicators,
                            state.vm.Symbol);
                    }
                    state.vm.RequestRender(RenderReason.DataChanged); // Trigger redraw
                    state.vm._messenger.Send(new StockAnalyzer.Avalonia.Common.IndicatorResultsUpdatedMessage());
                }, (this, currentId, results, cts, ignoredTimeframeForUi));
            }
            catch (OperationCanceledException)
            {
                // Expected behavior during rapid updates or timeframe switching
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "[ChartViewModel] Indicator calculation pipeline error: {Message}", ex.Message);
            }
            finally
            {
                if (pooledArray != null)
                {
                    System.Buffers.ArrayPool<CoreCandleData>.Shared.Return(pooledArray);
                }
            }
        });
    }

    /// <summary>
    /// On a chart type that draws no time-based indicator bars (<see cref="IndicatorTimeframePolicy.IsApplicable"/> is false) an indicator time frame has no meaning:
    /// every enabled setting that would use one is replaced by a Same as Chart snapshot (same Id, so results stay keyed by the original) and listed in
    /// <paramref name="ignored"/> so the caller can flag the originals. On an applicable chart type the input list is returned unchanged and <paramref name="ignored"/> is null.
    /// </summary>
    internal static IReadOnlyList<CoreIndicatorSettings> ApplyChartTypeTimeframePolicy(
        IReadOnlyList<CoreIndicatorSettings> settings,
        ChartType chartType,
        out IReadOnlyList<CoreIndicatorSettings>? ignored)
    {
        ignored = null;
        if (IndicatorTimeframePolicy.IsApplicable(chartType))
        {
            return settings;
        }

        List<CoreIndicatorSettings>? replaced = null;
        List<CoreIndicatorSettings>? affected = null;
        for (int i = 0; i < settings.Count; i++)
        {
            var setting = settings[i];
            bool usesTimeframe = setting.IsEnabled
                && setting.Timeframe != IndicatorTimeframe.SameAsChart
                && setting.TypeEnum is { } type
                && IndicatorTimeframePolicy.SupportsIndicatorTimeframe(type, setting.ParameterObject);
            if (!usesTimeframe)
            {
                replaced?.Add(setting);
                continue;
            }

            if (replaced == null)
            {
                replaced = new List<CoreIndicatorSettings>(settings.Count);
                for (int j = 0; j < i; j++)
                {
                    replaced.Add(settings[j]);
                }
            }

            var snapshot = setting.Snapshot();
            snapshot.Timeframe = IndicatorTimeframe.SameAsChart;
            replaced.Add(snapshot);
            (affected ??= new List<CoreIndicatorSettings>()).Add(setting);
        }

        ignored = affected;
        return replaced ?? settings;
    }

    private static List<string> ExtractComparisonSymbols(
        IEnumerable<CoreIndicatorSettings> settings,
        Func<CoreIndicatorSettings, bool>? predicate = null)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in settings)
        {
            if (!s.IsEnabled || (predicate is not null && !predicate(s)))
            {
                continue;
            }

            if (s.ParameterObject is StockAnalyzer.Core.Models.Parameters.ICrossTickerParameter ctp
                && !string.IsNullOrWhiteSpace(ctp.ComparisonSymbol))
            {
                string trimmed = ctp.ComparisonSymbol.Trim().ToUpperInvariant();
                if (!string.IsNullOrEmpty(trimmed) && seen.Add(SymbolHelper.NormalizeSymbol(trimmed)))
                {
                    result.Add(trimmed);
                }
            }
        }

        return result;
    }

    private static bool HasEmptyUniverseGroupId(CoreIndicatorSettings setting) =>
        setting.ParameterObject is IUniverseBreadthParameter breadthParam
        && string.IsNullOrWhiteSpace(breadthParam.UniverseGroupId);

    internal static IReadOnlyList<CoreIndicatorSettings> ApplyDynamicUniverseGroupId(
        IReadOnlyList<CoreIndicatorSettings> settings,
        string? dynamicGroupId)
    {
        if (string.IsNullOrWhiteSpace(dynamicGroupId))
        {
            return settings;
        }

        List<CoreIndicatorSettings>? cloned = null;
        for (int i = 0; i < settings.Count; i++)
        {
            var setting = settings[i];
            if (!HasEmptyUniverseGroupId(setting))
            {
                cloned?.Add(setting);
                continue;
            }

            if (cloned == null)
            {
                cloned = new List<CoreIndicatorSettings>(settings.Count);
                for (int j = 0; j < i; j++)
                {
                    cloned.Add(settings[j]);
                }
            }

            var snapshot = setting.Snapshot();
            if (snapshot.ParameterObject is IUniverseBreadthParameter breadthParam)
            {
                breadthParam.UniverseGroupId = dynamicGroupId;
            }

            cloned.Add(snapshot);
        }

        return cloned ?? settings;
    }

    [ObservableProperty]
    private ComparisonAlignedData? _comparisonData;

    /// <summary>
    /// The latest data snapshot used for rendering.
    /// Updated by ChartDataCoordinator.
    /// </summary>
    public ChartDataSnapshot? CurrentSnapshot { get; set; }

    /// <summary>
    /// Latest Reverse Watch curve data computed by ChartDataCoordinator (for export alignment).
    /// </summary>
    public StockAnalyzer.Core.Models.Analysis.ReverseWatchCurveData? CurrentReverseWatchData { get; internal set; }

    /// <summary>
    /// Latest control width in DIPs observed during rendering (fallback for export dialog bounds).
    /// </summary>
    public double LastRenderWidth { get; internal set; }

    /// <summary>
    /// Latest control height in DIPs observed during rendering (fallback for export dialog bounds).
    /// </summary>
    public double LastRenderHeight { get; internal set; }

    /// <summary>
    /// Latest pointer crosshair position in data and normalized ChartArea coordinates (preserved across pointer exit).
    /// </summary>
    public StockAnalyzer.Core.Models.Export.ExportCrosshairAnchor? LastCrosshairAnchor { get; internal set; }

    private int _comparisonCalcId = 0;
    private int _sameAxisComparisonCalcId = 0;
    // The editor lives on this tab only; target selections are never written to indicator/global/workspace settings.
    private readonly Dictionary<string,string> _comparisonIndicatorTargets = new(StringComparer.Ordinal);
    [ObservableProperty] private CoreIndicatorSettings? _comparisonEditIndicator;
    [ObservableProperty] private Core.Models.Settings.ComparisonSeriesSettingItem? _comparisonEditMember;
    private int _comparisonOutputGeneration;
    private static readonly IReadOnlyDictionary<string,IIndicatorResult> EmptyComparisonOutputs = new Dictionary<string,IIndicatorResult>();
    internal IReadOnlyDictionary<string,IIndicatorResult> ComparisonOutputs { get; private set; } = EmptyComparisonOutputs;

    [RelayCommand]
    private void ApplyComparisonIndicatorTarget()
    {
        if (ComparisonEditIndicator is not { } setting) return;
        SetComparisonIndicatorTarget(setting.Id, ComparisonEditMember?.Symbol);
    }

    internal void SetComparisonIndicatorTarget(string id, string? requested)
    {
        if (!IsSameAxisComparisonEnabled || _sameAxisComparisonPrepared is not { } cmp) return;
        if (requested is null) _comparisonIndicatorTargets.Remove(id);
        else
        {
            try { _ = Core.Rendering.ComparisonMemberProjection.MemberIndex(cmp,requested); }
            catch (ArgumentException ex) { IndicatorSoftWarningText = ex.Message; HasIndicatorSoftWarning = true; return; }
            _comparisonIndicatorTargets[id] = requested;
        }
        _ = RefreshComparisonOutputsAsync();
    }

    partial void OnIndicatorResultsChanged(IReadOnlyDictionary<string,IIndicatorResult>? value)
    {
        if (_hilbertRows != null) InvalidateHilbertDiagnostics();
        if (IsSameAxisComparisonEnabled) _ = RefreshComparisonOutputsAsync();
    }

    [ObservableProperty] private bool _comparisonIncludeSavedDrawings;
    [ObservableProperty] private Core.Models.Settings.ComparisonSeriesSettingItem? _comparisonDrawingMember;
    private string? _comparisonDrawingRequest;
    private int _comparisonDrawingGeneration;
    internal Core.ReadOnly.IReadOnlyDrawingDocumentSource? ComparisonDrawingSource { get; set; }
    internal IReadOnlyList<Core.Rendering.ComparisonDrawingAxis.Placed> ComparisonSavedDrawings { get; private set; } = Array.Empty<Core.Rendering.ComparisonDrawingAxis.Placed>();

    [RelayCommand]
    private Task ApplyComparisonDrawingTargetAsync() => SetComparisonDrawingRequestAsync(ComparisonIncludeSavedDrawings,ComparisonDrawingMember?.Symbol);

    internal Task SetComparisonDrawingRequestAsync(bool include,string? target)
    {
        if ((!IsSameAxisComparisonEnabled && target is not null) || (!include && target is not null) || (include && IsSameAxisComparisonEnabled && target is null))
        {
            IndicatorSoftWarningText="Comparison saved drawings require enabled inclusion and one explicit comparison target.";HasIndicatorSoftWarning=true;
            return Task.CompletedTask;
        }
        if (target is not null && _sameAxisComparisonPrepared is { } current)
        {
            try { _=Core.Rendering.ComparisonMemberProjection.MemberIndex(current,target); }
            catch(ArgumentException ex){IndicatorSoftWarningText=ex.Message;HasIndicatorSoftWarning=true;return Task.CompletedTask;}
        }
        _comparisonDrawingRequest=target;
        return RefreshComparisonDrawingsAsync();
    }

    private Task RefreshComparisonDrawingsAsync()
    {
        int generation=Interlocked.Increment(ref _comparisonDrawingGeneration);
        ComparisonSavedDrawings=Array.Empty<Core.Rendering.ComparisonDrawingAxis.Placed>();
        if (_isDisposed || !IsSameAxisComparisonEnabled || _sameAxisComparisonPrepared is not {ErrorCode:null} cmp || _comparisonDrawingRequest is not {} target || cmp.Dates.Count==0)
            return Task.CompletedTask;
        int index;
        try{index=Core.Rendering.ComparisonMemberProjection.MemberIndex(cmp,target);}
        catch(ArgumentException ex){IndicatorSoftWarningText=ex.Message;HasIndicatorSoftWarning=true;return Task.CompletedTask;}
        var owner=cmp.Series[index].CanonicalSymbol; var tf=SelectedTimeFrame.ToCoreTimeFrame(); var cut=cmp.Dates[^1];
        return LoadAsync();
        async Task LoadAsync()
        {
            var notes=new List<string>();var warnings=new List<string>();IReadOnlyList<Core.Rendering.ComparisonDrawingAxis.Placed> result=Array.Empty<Core.Rendering.ComparisonDrawingAxis.Placed>();
            try
            {
                var source=ComparisonDrawingSource ?? Core.ReadOnly.FileReadOnlyDrawingDocumentSource.ForApplicationData();
                var doc=await source.ReadAsync(owner,tf).ConfigureAwait(false);
                var axis=new Core.Rendering.ComparisonDrawingAxis(cmp,index);
                result=axis.Select(doc,cut,Core.Services.Export.ChartBatchExportLimits.GuiDefaults.MaxImageSavedDrawings,notes,warnings,out int after);
                if(after>0)warnings.Add(FormattableString.Invariant($"{after} saved drawings omitted after endDate."));
            }
            catch(Exception ex) when(ex is not OperationCanceledException){warnings.Add(ex.Message);}
            _dispatcherService.Post(() =>
            {
                if(_isDisposed || generation!=_comparisonDrawingGeneration || !ReferenceEquals(cmp,_sameAxisComparisonPrepared))return;
                ComparisonSavedDrawings=result;
                if(notes.Count+warnings.Count>0){IndicatorSoftWarningText=string.Join(" ",notes.Concat(warnings));HasIndicatorSoftWarning=true;}
                RequestRender(RenderReason.DataChanged);
            });
        }
    }

    internal Task RefreshComparisonOutputsAsync()
    {
        int generation = Interlocked.Increment(ref _comparisonOutputGeneration);
        ComparisonOutputs = EmptyComparisonOutputs;
        if (_isDisposed || _sameAxisComparisonPrepared is not { ErrorCode:null } cmp || !IsSameAxisComparisonEnabled)
            return Task.CompletedTask;
        long periodGeneration = PeriodSettings.Generation;
        var periodBindings = PeriodSettings.Bindings;
        var settings = Indicators.Where(s=>s.IsEnabled).Select(s=>s.Snapshot()).ToArray();
        if (settings.Length == 0) return Task.CompletedTask;
        var targets = new Dictionary<string,string>(_comparisonIndicatorTargets,StringComparer.Ordinal);
        var frame = SelectedTimeFrame.ToCoreTimeFrame();
        var pipeline = _analysisPipelineService;
        var dispatcher = _dispatcherService;
        return Task.Run(async () =>
        {
            var output = new Dictionary<string,IIndicatorResult>(StringComparer.Ordinal);
            var warnings = new List<string>();
            try
            {
                var owners = settings.ToDictionary(s=>s.Id,s=>Core.Rendering.ComparisonMemberProjection.MemberIndex(cmp,targets.GetValueOrDefault(s.Id)),StringComparer.Ordinal);
                var byId = settings.ToDictionary(s=>s.Id,StringComparer.Ordinal);
                foreach (var s in settings)
                {
                    foreach (string? source in new[]{s.SourceIndicatorId,s.DynamicPeriodIndicatorId})
                        if (!string.IsNullOrEmpty(source) && owners.TryGetValue(source,out int owner) && owner != owners[s.Id])
                            throw new ArgumentException("Comparison indicator chains require one member.");
                }
                Core.Models.Indicators.ComparisonIndicatorTransformKind Upstream(CoreIndicatorSettings s, HashSet<string> seen)
                {
                    if (string.IsNullOrWhiteSpace(s.SourceIndicatorId)) return Core.Models.Indicators.ComparisonIndicatorTransformKind.PriceLevel;
                    if (!seen.Add(s.Id) || !byId.TryGetValue(s.SourceIndicatorId,out var source) || source.TypeEnum is not { } type)
                        return Core.Models.Indicators.ComparisonIndicatorTransformKind.Unknown;
                    return Core.Models.Indicators.IndicatorOutputUnitCatalog.ClassifyForComparison(type,
                        string.IsNullOrWhiteSpace(s.SourceOutputSeriesName) ? Core.Models.Indicators.IndicatorResult.MainSeriesName : s.SourceOutputSeriesName,
                        source.IsOverlay,Upstream(source,seen));
                }
                foreach (var group in settings.GroupBy(s=>owners[s.Id]))
                {
                    if (generation != Volatile.Read(ref _comparisonOutputGeneration)) return;
                    var member=cmp.Series[group.Key];
                    if (member.Omission is not null || member.Basis is not { } basis) { warnings.Add($"Comparison member '{member.CanonicalSymbol}' has no valid basis.");continue; }
                    var bars=Core.Rendering.ComparisonMemberProjection.SourceCandles(member);
                    var idx=Core.Rendering.ComparisonMemberProjection.BuildIndices(cmp.Dates,member);
                    IEnumerable<CoreIndicatorSettings> input = periodBindings.Count == 0 ? group
                        : new DynamicPeriodCalculationSettings(group.ToArray(), periodBindings);
                    var raw=pipeline is Core.Services.Analysis.ITimeFrameAwareIndicatorCalculation tf
                        ? await tf.CalculateIndicatorsAsync(bars,input,null,frame,cmp.Dates.Count==0 ? null : cmp.Dates[^1],CancellationToken.None).ConfigureAwait(false)
                        : await pipeline.CalculateIndicatorsAsync(bars,input).ConfigureAwait(false);
                    foreach (var s in group)
                    {
                        if (s.TypeEnum is not { } type || !raw.TryGetValue(s.Id,out var result) || !result.IsSuccessful)
                        { warnings.Add($"Comparison indicator '{s.Id}' has no successful result.");continue; }
                        var series = new Dictionary<string,IReadOnlyList<decimal?>>(StringComparer.OrdinalIgnoreCase);
                        var upstream = Upstream(s,new HashSet<string>(StringComparer.Ordinal));
                        foreach (string name in result.SeriesNames)
                        {
                            var kind = Core.Models.Indicators.IndicatorOutputUnitCatalog.ClassifyForComparison(type,name,s.IsOverlay,upstream);
                            if (kind == Core.Models.Indicators.ComparisonIndicatorTransformKind.Unknown)
                                throw new ArgumentException($"Indicator '{s.Id}' output '{name}' has an unsupported same-axis unit.");
                            if (result.GetSeries(name) is not { } source) continue;
                            if (Core.Rendering.ComparisonMemberProjection.TryScale(source,idx,basis.Close,cmp.Unit,kind,out var values,out _)) series[name]=values;
                            else warnings.Add(Core.Rendering.ComparisonMemberProjection.OverflowWarning(s.Id,name));
                        }
                        if (series.Count==0) continue;
                        var projected=Core.Models.Indicators.IndicatorResult.Success(series);
                        projected.ApplyMetadata(s.DisplayName??s.Id); output[s.Id]=projected;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { output.Clear();warnings.Add(ex.Message); }
            dispatcher.Post(() =>
            {
                if (_isDisposed || generation!=_comparisonOutputGeneration || !ReferenceEquals(cmp,_sameAxisComparisonPrepared) ||
                    PeriodSettings.Generation != periodGeneration) return;
                ComparisonOutputs=output;
                if(warnings.Count>0){IndicatorSoftWarningText=string.Join(" ",warnings);HasIndicatorSoftWarning=true;}
                RequestRender(RenderReason.DataChanged);
            });
        });
    }

    private bool _isSyncingSameAxisSeries = false;
    private Core.Rendering.PreparedNormalizedComparison? _sameAxisComparisonPrepared;

    [ObservableProperty]
    private bool _isSameAxisComparisonEnabled;

    public ObservableCollection<Core.Models.Settings.ComparisonSeriesSettingItem> SameAxisComparisonSeries { get; } = new();

    [ObservableProperty]
    private Core.Rendering.ChartNormalizationMode _sameAxisComparisonNormalization = Core.Rendering.ChartNormalizationMode.Index100;

    internal Core.Rendering.PreparedNormalizedComparison? SameAxisComparisonPrepared => _sameAxisComparisonPrepared;

    internal static bool IsSupportedSameAxisChartType(ChartType type) =>
        Core.Rendering.ChartTypeRenderContract.AxisKind(type) == Core.Rendering.ChartRenderAxisKind.Time
        && type != ChartType.RelativePerformance;

    partial void OnIsSameAxisComparisonEnabledChanged(bool value)
    {
        InvalidateHilbertDiagnostics();
        if (value)
        {
            SyncSameAxisPrimarySymbol(Symbol);
            if (!IsSupportedSameAxisChartType(ChartType))
            {
                SetSameAxisComparisonPrepared(null);
                IndicatorSoftWarningText = "INCOMPATIBLE_AXIS_KIND: Same-axis comparison requires a time-domain chart type.";
                HasIndicatorSoftWarning = true;
            }
            else
            {
                if (IndicatorSoftWarningText.StartsWith("INCOMPATIBLE_AXIS_KIND", StringComparison.Ordinal))
                {
                    ClearIndicatorSoftWarning();
                }

                _ = CalculateSameAxisComparisonDataAsync();
            }
        }
        else
        {
            Interlocked.Increment(ref _sameAxisComparisonCalcId);
            if (IndicatorSoftWarningText.StartsWith("INCOMPATIBLE_AXIS_KIND", StringComparison.Ordinal)
                || IndicatorSoftWarningText.StartsWith("NO_COMPARABLE_SERIES", StringComparison.Ordinal))
            {
                ClearIndicatorSoftWarning();
            }

            SetSameAxisComparisonPrepared(null);
        }

        UpdateChartData();
        RequestRender(RenderReason.DataChanged);
    }

    partial void OnSameAxisComparisonNormalizationChanged(Core.Rendering.ChartNormalizationMode value)
    {
        if (value is not (Core.Rendering.ChartNormalizationMode.Index100 or Core.Rendering.ChartNormalizationMode.PercentChange))
        {
            SameAxisComparisonNormalization = Core.Rendering.ChartNormalizationMode.Index100;
            return;
        }

        if (IsSameAxisComparisonEnabled && IsSupportedSameAxisChartType(ChartType))
        {
            _ = CalculateSameAxisComparisonDataAsync();
        }
    }

    [RelayCommand]
    private void ToggleSameAxisComparison() => IsSameAxisComparisonEnabled = !IsSameAxisComparisonEnabled;

    [RelayCommand]
    private void SetSameAxisComparisonNormalization(Core.Rendering.ChartNormalizationMode mode)
    {
        if (mode is Core.Rendering.ChartNormalizationMode.Index100 or Core.Rendering.ChartNormalizationMode.PercentChange)
        {
            SameAxisComparisonNormalization = mode;
        }
    }

    public void ConfigureSameAxisComparison(
        bool enabled,
        IReadOnlyList<Core.Models.Settings.ComparisonSeriesSettingItem>? series = null,
        Core.Rendering.ChartNormalizationMode? normalization = null)
    {
        if (normalization is { } norm && norm is Core.Rendering.ChartNormalizationMode.Index100 or Core.Rendering.ChartNormalizationMode.PercentChange)
        {
            _sameAxisComparisonNormalization = norm;
            OnPropertyChanged(nameof(SameAxisComparisonNormalization));
        }

        if (series != null)
        {
            _isSyncingSameAxisSeries = true;
            try
            {
                SameAxisComparisonSeries.Clear();
                foreach (var item in series)
                {
                    if (!string.IsNullOrWhiteSpace(item.Symbol))
                    {
                        SameAxisComparisonSeries.Add(new Core.Models.Settings.ComparisonSeriesSettingItem(
                            item.Symbol.Trim().ToUpperInvariant(),
                            item.ChartType, item.Color, item.Visible));
                    }
                }
            }
            finally
            {
                _isSyncingSameAxisSeries = false;
            }
        }

        SyncSameAxisPrimarySymbol(Symbol);
        if (IsSameAxisComparisonEnabled == enabled)
        {
            OnIsSameAxisComparisonEnabledChanged(enabled);
        }
        else
        {
            IsSameAxisComparisonEnabled = enabled;
        }
    }

    internal void SetSameAxisComparisonPrepared(Core.Rendering.PreparedNormalizedComparison? prepared)
    {
        var previous = Interlocked.Exchange(ref _sameAxisComparisonPrepared, prepared);
        if (!ReferenceEquals(previous, prepared))
        {
            previous?.Dispose();
            _ = RefreshComparisonOutputsAsync();
            _ = RefreshComparisonDrawingsAsync();
        }
    }

    private void SyncSameAxisPrimarySymbol(string? symbol)
    {
        if (_isSyncingSameAxisSeries || string.IsNullOrWhiteSpace(symbol)) return;

        Core.Services.SymbolLookupSnapshot? activeSnapshot = _currentLookupSnapshot ?? Core.Services.SymbolLookupSnapshotScope.Current;
        string canonical = activeSnapshot != null
            ? activeSnapshot.Classify(symbol.Trim()).CanonicalSymbol
            : symbol.Trim().ToUpperInvariant();

        _isSyncingSameAxisSeries = true;
        try
        {
            if (SameAxisComparisonSeries.Count == 0)
            {
                ChartType primaryType = IsSupportedSameAxisChartType(ChartType) ? ChartType : ChartType.Candlestick;
                SameAxisComparisonSeries.Add(new Core.Models.Settings.ComparisonSeriesSettingItem(canonical, primaryType));
                return;
            }

            SameAxisComparisonSeries[0] = SameAxisComparisonSeries[0] with { Symbol = canonical };
            for (int i = SameAxisComparisonSeries.Count - 1; i >= 1; i--)
            {
                if (string.Equals(SameAxisComparisonSeries[i].Symbol, canonical, StringComparison.OrdinalIgnoreCase))
                {
                    SameAxisComparisonSeries.RemoveAt(i);
                }
            }
        }
        finally
        {
            _isSyncingSameAxisSeries = false;
        }
    }

    private void OnSameAxisComparisonSeriesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncingSameAxisSeries) return;
        if (IsSameAxisComparisonEnabled && IsSupportedSameAxisChartType(ChartType))
        {
            _ = CalculateSameAxisComparisonDataAsync();
        }
    }

    internal bool SetSameAxisComparisonDataFromMemory(
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData>> candlesBySymbol,
        IReadOnlyDictionary<string, string>? currencies = null,
        DateOnly? windowStart = null,
        DateOnly? windowEnd = null,
        Core.Services.IResourceBudgetCoordinator? budgetCoordinator = null)
    {
        Interlocked.Increment(ref _sameAxisComparisonCalcId);
        if (!IsSameAxisComparisonEnabled)
        {
            SetSameAxisComparisonPrepared(null);
            return false;
        }

        if (!IsSupportedSameAxisChartType(ChartType))
        {
            SetSameAxisComparisonPrepared(null);
            IndicatorSoftWarningText = "INCOMPATIBLE_AXIS_KIND: Same-axis comparison requires a time-domain chart type.";
            HasIndicatorSoftWarning = true;
            return false;
        }

        SyncSameAxisPrimarySymbol(Symbol);
        if (SameAxisComparisonSeries.Count == 0)
        {
            SetSameAxisComparisonPrepared(null);
            return false;
        }

        bool isSettingsMissing = _chartSettingsManager == null;
        var chartSettings = _chartSettingsManager?.Current ?? new Core.Models.Settings.GlobalChartSettings();
        var sources = System.Collections.Immutable.ImmutableArray.CreateBuilder<Core.Rendering.ComparisonRenderSource>(SameAxisComparisonSeries.Count);

        for (int i = 0; i < SameAxisComparisonSeries.Count; i++)
        {
            var entry = SameAxisComparisonSeries[i];
            if (Core.Rendering.ChartTypeRenderContract.AxisKind(entry.ChartType) != Core.Rendering.ChartRenderAxisKind.Time
                || entry.ChartType == ChartType.RelativePerformance)
            {
                SetSameAxisComparisonPrepared(null);
                IndicatorSoftWarningText = $"INCOMPATIBLE_AXIS_KIND: Member '{entry.Symbol}' chartType '{entry.ChartType}' is incompatible with same-axis comparison.";
                HasIndicatorSoftWarning = true;
                return false;
            }

            var spec = Core.Rendering.ChartTypeRenderContract.Resolve(entry.ChartType, null, chartSettings, isSettingsMissing);
            IReadOnlyList<CoreCandleData> bars = candlesBySymbol.TryGetValue(entry.Symbol, out var found) ? found : Array.Empty<CoreCandleData>();
            var obsBuilder = System.Collections.Immutable.ImmutableArray.CreateBuilder<Core.Models.ComparisonObservation>(bars.Count);
            for (int b = 0; b < bars.Count; b++)
            {
                var c = bars[b];
                obsBuilder.Add(new Core.Models.ComparisonObservation(DateOnly.FromDateTime(c.Timestamp), new Core.Models.CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)));
            }

            string currency = currencies != null && currencies.TryGetValue(entry.Symbol, out var cur) ? cur : string.Empty;
            sources.Add(new Core.Rendering.ComparisonRenderSource(entry.Symbol, spec, currency, obsBuilder.MoveToImmutable(), entry.Color, entry.Visible));
        }

        using var fallbackBudget = budgetCoordinator == null ? new Core.Services.ResourceBudgetCoordinator() : null;
        var budget = budgetCoordinator ?? fallbackBudget!;
        var prepared = Core.Rendering.ComparisonRenderContract.Prepare(
            sources.MoveToImmutable(),
            windowStart,
            windowEnd,
            budget,
            SameAxisComparisonNormalization);

        if (prepared.ErrorCode != null)
        {
            string err = prepared.ErrorCode;
            prepared.Dispose();
            SetSameAxisComparisonPrepared(null);
            IndicatorSoftWarningText = $"{err}: No comparable series have a positive prior-observation basis.";
            HasIndicatorSoftWarning = true;
            return false;
        }

        if (IndicatorSoftWarningText.StartsWith("INCOMPATIBLE_AXIS_KIND", StringComparison.Ordinal)
            || IndicatorSoftWarningText.StartsWith("NO_COMPARABLE_SERIES", StringComparison.Ordinal))
        {
            ClearIndicatorSoftWarning();
        }

        SetSameAxisComparisonPrepared(prepared);
        return true;
    }

    private Task CalculateSameAxisComparisonDataAsync()
    {
        var currentId = Interlocked.Increment(ref _sameAxisComparisonCalcId);
        if (!IsSameAxisComparisonEnabled || !IsSupportedSameAxisChartType(ChartType))
        {
            return Task.CompletedTask;
        }

        SyncSameAxisPrimarySymbol(Symbol);
        var entries = SameAxisComparisonSeries.ToArray();
        if (entries.Length == 0 || _dataService == null)
        {
            return Task.CompletedTask;
        }

        var tf = SelectedTimeFrame.ToCoreTimeFrame();
        var candleCount = MaxCandleCount;
        var primarySymbol = Symbol;
        var primaryCandlesSnapshot = Candles;
        var dataService = _dataService;
        var marketDataProvider = _marketDataProvider;
        var dispatcher = _dispatcherService;
        var norm = SameAxisComparisonNormalization;
        var chartSettings = _chartSettingsManager?.Current ?? new Core.Models.Settings.GlobalChartSettings();

        return Task.Run(async () =>
        {
            try
            {
                var candlesBySymbol = new Dictionary<string, IReadOnlyList<CoreCandleData>>(StringComparer.OrdinalIgnoreCase);
                var currencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < entries.Length; i++)
                {
                    string sym = entries[i].Symbol;
                    IReadOnlyList<CoreCandleData> raw;
                    if (i == 0 && string.Equals(sym, primarySymbol, StringComparison.OrdinalIgnoreCase) && primaryCandlesSnapshot is { Count: > 0 })
                    {
                        raw = primaryCandlesSnapshot;
                    }
                    else
                    {
                        var loaded = await dataService.LoadCandlesAsync(sym, tf, candleCount).ConfigureAwait(false);
                        if (loaded is { Count: > 0 })
                        {
                            var converted = new CoreCandleData[loaded.Count];
                            for (int b = 0; b < loaded.Count; b++)
                            {
                                var c = loaded[b];
                                converted[b] = new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
                            }
                            raw = converted;
                        }
                        else
                        {
                            raw = Array.Empty<CoreCandleData>();
                        }
                    }

                    candlesBySymbol[sym] = raw;

                    if (marketDataProvider != null)
                    {
                        try
                        {
                            var meta = await marketDataProvider.GetMetadataAsync(sym).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(meta.Currency))
                            {
                                currencies[sym] = meta.Currency;
                            }
                        }
                        catch
                        {
                            // Optional currency display metadata.
                        }
                    }
                }

                dispatcher.Post(() =>
                {
                    if (_isDisposed || currentId != _sameAxisComparisonCalcId || !IsSameAxisComparisonEnabled || !IsSupportedSameAxisChartType(ChartType)) return;
                    SetSameAxisComparisonDataFromMemory(candlesBySymbol, currencies);
                    UpdateChartData();
                    RequestRender(RenderReason.DataChanged);
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogDebug(ex, "Same-axis comparison calculation failed.");
            }
        });
    }

    private void CalculateComparisonDataAsync()
    {
        var currentId = Interlocked.Increment(ref _comparisonCalcId);

        var primarySymbol = Symbol;
        var targets = ComparisonTargets?.ToArray() ?? Array.Empty<string>();
        var timeFrame = SelectedTimeFrame;
        var candleCount = MaxCandleCount;

        // Capture services to avoid 'this' capture in Task.Run closure
        var alignerService = _comparisonDataAligner;
        var dataService = _dataService;
        var dispatcher = _dispatcherService;

        if (string.IsNullOrEmpty(primarySymbol) || ChartType != ChartType.RelativePerformance)
        {
            dispatcher.Post<(ChartViewModel vm, int id)>(static (state) =>
            {
                if (state.id != state.vm._comparisonCalcId) return;
                state.vm.ComparisonData = null;
            }, (this, currentId));
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var aligner = alignerService ?? new ComparisonDataAligner(dataService);

                // Map TimeframeType to TimeFrame (Using Extension Method)
                TimeFrame coreTimeFrame = timeFrame.ToCoreTimeFrame();

                var data = await aligner.AlignAsync(primarySymbol, targets, coreTimeFrame, candleCount);

                // ID check moved to dispatcher callback to avoid 'this' capture in Task.Run closure
                dispatcher.Post<(ChartViewModel vm, int id, ComparisonAlignedData data)>(static (state) =>
                {
                    if (state.id != state.vm._comparisonCalcId || state.vm._isDisposed) return;
                    state.vm.ComparisonData = state.data;
                    state.vm.RequestRender(RenderReason.DataChanged);
                }, (this, currentId, data));
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Comparison data alignment error: {ex}");
                dispatcher.Post<(ChartViewModel vm, int id)>(static (state) =>
                {
                    if (state.id != state.vm._comparisonCalcId) return;
                    state.vm.ComparisonData = null;
                }, (this, currentId));
            }
        });
    }



    private void OnIndicatorsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
        {
            foreach (var item in _subscribedIndicators)
            {
                item.PropertyChanged -= IndicatorSetting_PropertyChanged;
            }
            _subscribedIndicators.Clear();
        }
        else
        {
            // For Replace action, if the instance is the same, avoid re-subscribing 
            // to prevent Add then Remove from the same instance which leaves it without a handler.
            bool isSameInstanceReplace = e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Replace
                                       && e.NewItems != null && e.OldItems != null
                                       && e.NewItems.Count > 0 && e.OldItems.Count > 0
                                       && ReferenceEquals(e.NewItems[0], e.OldItems[0]);

            if (!isSameInstanceReplace)
            {
                if (e.OldItems != null)
                {
                    foreach (CoreIndicatorSettings item in e.OldItems)
                    {
                        item.PropertyChanged -= IndicatorSetting_PropertyChanged;
                        _subscribedIndicators.Remove(item);
                    }
                }
                if (e.NewItems != null)
                {
                    foreach (CoreIndicatorSettings item in e.NewItems)
                    {
                        item.PropertyChanged += IndicatorSetting_PropertyChanged;
                        _subscribedIndicators.Add(item);
                    }
                }
            }
        }

        OnPropertyChanged(nameof(HasActiveSubWindowIndicators));
        CalculateIndicatorsAsync();
        RequestRender(RenderReason.DataChanged); // Force immediate layout sync
    }

    private void IndicatorSetting_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CoreIndicatorSettings.IsEnabled) ||
            e.PropertyName == nameof(CoreIndicatorSettings.IsOverlay) ||
            e.PropertyName == nameof(CoreIndicatorSettings.OverlayPanelId))
        {
            OnPropertyChanged(nameof(HasActiveSubWindowIndicators));
        }

        if (e.PropertyName == nameof(CoreIndicatorSettings.DynamicPeriodOutputSeriesName) &&
            sender is CoreIndicatorSettings rebound && PeriodSettings.RemoveConsumerBinding(rebound.Id))
        {
            CalculateIndicatorsAsync();
        }

        // Only trigger full recalculation for mathematical parameter changes.
        // Visual-only property changes (Color, Thickness, Style) do NOT need action here.
        // Rendering for visual changes is handled by:
        //   - MainWindowViewModel.Receive → direct RenderTrigger++ (dialog edits)
        //   - OnIndicatorsCollectionChanged → CalculateIndicatorsAsync → RenderTrigger++ (init/add/remove)
        if (e.PropertyName == nameof(CoreIndicatorSettings.MathematicalVersion) ||
            e.PropertyName == nameof(CoreIndicatorSettings.IsEnabled))
        {
            if (sender is CoreIndicatorSettings setting)
                PeriodSettings.ValidateLiveBinding(setting);
            CalculateIndicatorsAsync();
            RequestRender(RenderReason.DataChanged); // SYNC: Ensure UI layout and panels update immediately
        }
    }


    // Chart Settings

    [ObservableProperty]
    private float _chartMarginTop = StockAnalyzer.Core.ChartConstants.MarginTop;

    partial void OnChartMarginTopChanged(float value)
    {
        UpdateChartData();
    }

    [ObservableProperty]
    private float _chartMarginBottom = StockAnalyzer.Core.ChartConstants.MarginBottom;

    partial void OnChartMarginBottomChanged(float value)
    {
        UpdateChartData();
    }

    [ObservableProperty]
    private float _chartMarginRight = StockAnalyzer.Core.ChartConstants.MarginRight;

    partial void OnChartMarginRightChanged(float value)
    {
        UpdateChartData();
        RecalculateFutureOffset();
    }

    [ObservableProperty]
    private float _chartMarginLeft = StockAnalyzer.Core.ChartConstants.MarginLeft;

    partial void OnChartMarginLeftChanged(float value)
    {
        UpdateChartData();
    }

    // Chart Type Specific Color Settings

    // --- Chart Color Customization (Relocated from Theme Settings) ---
    [ObservableProperty] private HsvData _bullishColor = new(1, 120, 1, 1); // Default Green
    [ObservableProperty] private HsvData _bearishColor = new(1, 0, 1, 1);   // Default Red
    [ObservableProperty] private HsvData _neutralColor = new(1, 0, 0, 0.5); // Default Gray

    [ObservableProperty] private HsvData _heikinBullishColor = new(1, 120, 1, 1);
    [ObservableProperty] private HsvData _heikinBearishColor = new(1, 0, 1, 1);

    [ObservableProperty] private HsvData _ohlcBullishColor = new(1, 120, 1, 1);
    [ObservableProperty] private HsvData _ohlcBearishColor = new(1, 0, 1, 1);

    [ObservableProperty] private HsvData _lineChartColor = new(1, 210, 1, 1); // DodgerBlue approx
    [ObservableProperty] private HsvData _areaChartColor = new(1, 210, 1, 1);

    [ObservableProperty] private bool _showLineMarkers = false;
    partial void OnShowLineMarkersChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    [ObservableProperty] private bool _showAreaMarkers = false;
    partial void OnShowAreaMarkersChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    [ObservableProperty] private HsvData _dotUpColor = new(1, 120, 1, 1);
    [ObservableProperty] private HsvData _dotDownColor = new(1, 0, 1, 1);
    [ObservableProperty] private HsvData _dotNaturalColor = new(1, 0, 0, 0.5);
    [ObservableProperty] private double _dotBaseRadius = ChartSettingsConstants.DefaultDotBaseRadius;
    [ObservableProperty] private DotShapeType _dotShape = DotShapeType.Circle;
    [ObservableProperty] private PriceType _dotPriceType = PriceType.Close;

    partial void OnDotUpColorChanged(HsvData value) => RequestRender(RenderReason.VisualChanged);
    partial void OnDotDownColorChanged(HsvData value) => RequestRender(RenderReason.VisualChanged);
    partial void OnDotNaturalColorChanged(HsvData value) => RequestRender(RenderReason.VisualChanged);
    partial void OnDotBaseRadiusChanged(double value) => RequestRender(RenderReason.VisualChanged);
    partial void OnDotShapeChanged(DotShapeType value) => RequestRender(RenderReason.VisualChanged);
    partial void OnDotPriceTypeChanged(PriceType value) => RequestRender(RenderReason.DataChanged);

    [ObservableProperty] private HsvData _renkoBullishColor = new(1, 120, 1, 1);
    [ObservableProperty] private HsvData _renkoBearishColor = new(1, 0, 1, 1);

    [ObservableProperty] private HsvData _pnfBullishColor = new(1, 120, 1, 1);
    [ObservableProperty] private HsvData _pnfBearishColor = new(1, 0, 1, 1);
    [ObservableProperty] private HsvData _pnfBreakoutBullishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor);
    [ObservableProperty] private HsvData _pnfBreakoutBearishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor);

    [ObservableProperty] private HsvData _kagiBullishColor = new(1, 120, 1, 1);
    [ObservableProperty] private HsvData _kagiBearishColor = new(1, 0, 1, 1);

    [ObservableProperty] private HsvData _threeLineBreakBullishColor = new(1, 120, 1, 1);
    [ObservableProperty] private HsvData _threeLineBreakBearishColor = new(1, 0, 1, 1);
    [ObservableProperty] private bool _showThreeLineBreakReversalLine = true;
    [ObservableProperty] private bool _showThreeLineBreakReversalPrice = true;
    [ObservableProperty] private HsvData _threeLineBreakReversalLineColor = new(1, 15, 1, 1); // Default OrangeRed approx

    // Chart Type Specific Settings
    [ObservableProperty]
    private decimal _effectiveRenkoBrickSize = StockAnalyzer.Core.ChartConstants.DefaultRenkoBrickSize;

    [ObservableProperty]
    private decimal _effectivePnfBoxSize = StockAnalyzer.Core.ChartConstants.DefaultPnfBoxSize;

    [ObservableProperty]
    private decimal _effectiveKagiReversalAmount = StockAnalyzer.Core.ChartConstants.DefaultKagiReversalAmount;

    [ObservableProperty]
    private ChartSizingMode _kagiReversalMode = ChartSizingMode.AutoAtr;

    [ObservableProperty]
    private decimal _kagiReversalPercent = StockAnalyzer.Core.ChartConstants.DefaultKagiReversalPercent; // 1% (user requested default)

    // Renko
    [ObservableProperty] private ChartSizingMode _renkoSizingMode = ChartSizingMode.AutoAtr;
    [ObservableProperty] private decimal _renkoBrickSize = StockAnalyzer.Core.ChartConstants.DefaultRenkoBrickSize;
    [ObservableProperty] private decimal _renkoBrickPercent = StockAnalyzer.Core.ChartConstants.DefaultRenkoBrickPercent;
    [ObservableProperty] private decimal _renkoAtrMultiplier = StockAnalyzer.Core.ChartConstants.DefaultAtrMultiplier;
    [ObservableProperty] private int _renkoAtrPeriod = StockAnalyzer.Core.ChartConstants.DefaultAtrPeriod;
    [ObservableProperty] private int _renkoReversal = 2;
    [ObservableProperty] private int _renkoRoundingMode = 0;
    [ObservableProperty] private int _renkoFallbackMode = 0;
    [ObservableProperty] private float _renkoGhostProjectionFontSize = 10.0f;
    [ObservableProperty] private bool _renkoShowGhostLabelsOnHoverOnly = false;

    // Renko Breakout Pattern Toggles
    [ObservableProperty] private bool _renkoShowMultiWavePatterns = false;
    [ObservableProperty] private int _renkoMultiWaveMaxLines = 5;
    [ObservableProperty] private HsvData _renkoMultiWaveBullishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor);
    [ObservableProperty] private HsvData _renkoMultiWaveBearishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor);
    [ObservableProperty] private bool _renkoShowGhostProjections = false;

    // P&F
    [ObservableProperty] private ChartSizingMode _pnfSizingMode = ChartSizingMode.AutoAtr;
    [ObservableProperty] private decimal _pnfBoxSize = StockAnalyzer.Core.ChartConstants.DefaultPnfBoxSize; // User setting
    [ObservableProperty] private decimal _pnfAtrMultiplier = StockAnalyzer.Core.ChartConstants.DefaultAtrMultiplier;
    [ObservableProperty] private int _pnfAtrPeriod = StockAnalyzer.Core.ChartConstants.DefaultAtrPeriod;
    [ObservableProperty] private int _pnfRoundingMode = 0;
    [ObservableProperty] private int _pnfFallbackMode = 0;
    [ObservableProperty] private int _pnfReversal = 3;
    [ObservableProperty] private decimal _pnfBoxPercent = 1.0m;
    [ObservableProperty] private float _pnfGhostProjectionFontSize = 10.0f;
    [ObservableProperty] private bool _pnfShowGhostLabelsOnHoverOnly = false;

    // P&F Breakout Pattern Toggles
    [ObservableProperty] private bool _pnfShowDoubleBreakout = false;
    [ObservableProperty] private bool _pnfShowTripleBreakout = false;
    [ObservableProperty] private bool _pnfShowTrendlineBreakout = false;
    [ObservableProperty] private bool _pnfShowTriangleBreakout = false;
    [ObservableProperty] private bool _pnfShowCatapultBreakout = false;

    // P&F Multi-Wave Toggles
    [ObservableProperty] private bool _pnfShowMultiWavePatterns = false;
    [ObservableProperty] private int _pnfMultiWaveMaxLines = 5;
    [ObservableProperty] private bool _pnfShowGhostProjections = false;

    // Kagi
    [ObservableProperty] private decimal _kagiReversalAmount = StockAnalyzer.Core.ChartConstants.DefaultKagiReversalAmount; // User setting
    [ObservableProperty] private decimal _kagiAtrMultiplier = StockAnalyzer.Core.ChartConstants.DefaultAtrMultiplier;
    [ObservableProperty] private int _kagiAtrPeriod = StockAnalyzer.Core.ChartConstants.DefaultAtrPeriod;
    [ObservableProperty] private int _kagiRoundingMode = 0;
    [ObservableProperty] private int _kagiInitialColumn = 0;
    [ObservableProperty] private int _kagiFallbackMode = 0;
    [ObservableProperty] private float _kagiLineThickness = 1.0f;
    [ObservableProperty] private float _kagiGhostProjectionFontSize = 10.0f;
    [ObservableProperty] private bool _kagiShowGhostLabelsOnHoverOnly = false;

    // Kagi Multi-Wave Toggles
    [ObservableProperty] private bool _kagiShowMultiWavePatterns = false;
    [ObservableProperty] private int _kagiMultiWaveMaxLines = 5;
    [ObservableProperty] private HsvData _kagiMultiWaveBullishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor);
    [ObservableProperty] private HsvData _kagiMultiWaveBearishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor);
    [ObservableProperty] private bool _kagiShowGhostProjections = false;

    [ObservableProperty]
    private int _threeLineBreakLineCount = StockAnalyzer.Core.ChartConstants.DefaultThreeLineBreakLineCount;

    [ObservableProperty]
    private decimal _threeLineBreakMinMove = 0m;

    // TLB Multi-Wave Toggles
    [ObservableProperty] private bool _tlbShowMultiWavePatterns = false;
    partial void OnTlbShowMultiWavePatternsChanged(bool value) => UpdateChartData();

    [ObservableProperty] private int _tlbMultiWaveMaxLines = 5;
    partial void OnTlbMultiWaveMaxLinesChanged(int value) => RequestRender(RenderReason.VisualChanged);

    [ObservableProperty] private HsvData _tlbMultiWaveBullishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor);
    [ObservableProperty] private HsvData _tlbMultiWaveBearishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor);
    [ObservableProperty] private bool _tlbShowGhostProjections = false;
    partial void OnTlbShowGhostProjectionsChanged(bool value) => UpdateChartData();

    [ObservableProperty] private float _tlbGhostProjectionFontSize = 10.0f;
    partial void OnTlbGhostProjectionFontSizeChanged(float value) => RequestRender(RenderReason.VisualChanged);

    [ObservableProperty] private bool _tlbShowGhostLabelsOnHoverOnly = false;
    partial void OnTlbShowGhostLabelsOnHoverOnlyChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    // Color Options
    public IReadOnlyList<string> AvailableColors => SettingsConstants.AvailableColors;

    public IReadOnlyList<NamedColor> ReverseWatchColorOptions => SettingsConstants.ReverseWatchColorOptions;

    // Reverse Watch
    [ObservableProperty]
    private int _reverseWatchPeriod = StockAnalyzer.Core.ChartConstants.DefaultReverseWatchPeriod;
    partial void OnReverseWatchPeriodChanged(int value) => RequestRender(RenderReason.DataChanged);

    [ObservableProperty]
    private int _reverseWatchDataCount = StockAnalyzer.Core.ChartConstants.DefaultReverseWatchDataCount;
    partial void OnReverseWatchDataCountChanged(int value) => RequestRender(RenderReason.DataChanged);

    [ObservableProperty]
    private bool _showReverseWatchGrid = true;
    partial void OnShowReverseWatchGridChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    [ObservableProperty]
    private bool _reverseWatchIsMaBased = true;
    partial void OnReverseWatchIsMaBasedChanged(bool value) => RequestRender(RenderReason.DataChanged);

    [ObservableProperty]
    private bool _reverseWatchIsLogScaleVolume = false;
    partial void OnReverseWatchIsLogScaleVolumeChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    [ObservableProperty]
    private float _reverseWatchLineThickness = 1.5f;
    partial void OnReverseWatchLineThicknessChanged(float value) => RequestRender(RenderReason.VisualChanged);

    // Ghost Projection Settings
    [ObservableProperty] private float _ghostProjectionFontSize = 11.0f;
    partial void OnGhostProjectionFontSizeChanged(float value) => RequestRender(RenderReason.VisualChanged);

    [ObservableProperty] private bool _showGhostLabelsOnHoverOnly = true;
    partial void OnShowGhostLabelsOnHoverOnlyChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    // Comparison Chart Floating Tooltip (FR-39-15)
    [ObservableProperty] private bool _showFloatingTooltip = false;
    partial void OnShowFloatingTooltipChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    // Show Ticker instead of numeric value on Comparison Chart Y-Axis
    [ObservableProperty] private bool _showTickerInsteadOfValue = false;
    partial void OnShowTickerInsteadOfValueChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    [ObservableProperty]
    private PriceScaleType _priceScale = PriceScaleType.Linear;

    [ObservableProperty]
    private bool _invertOscillator = false;
    partial void OnInvertOscillatorChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoYScale))]
    [NotifyPropertyChangedFor(nameof(IsContextMenuTargetAutoFit))]
    private bool _isManualYScale = false;

    [ObservableProperty]
    private long _manualScaleRevision;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContextMenuTargetAutoFit))]
    private bool _isContextMenuOnYAxis;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContextMenuTargetAutoFit))]
    private int _contextMenuPanelIndex = -1;

    /// <summary>Frozen manual lower price bound for the main chart when <see cref="IsManualYScale"/> is true.</summary>
    public decimal? ManualMinPrice { get; private set; }

    /// <summary>Frozen manual upper price bound for the main chart when <see cref="IsManualYScale"/> is true.</summary>
    public decimal? ManualMaxPrice { get; private set; }

    /// <summary>True when manual Y-axis scaling is supported for the current chart type and non-empty data.</summary>
    public bool CanUseManualYScale => HasData && ChartType != ChartType.ReverseWatch && ChartType != ChartType.Invisible;

    /// <summary>Inverse of <see cref="IsManualYScale"/> bound to the bottom-right Auto Fit toggle button.</summary>
    public bool IsAutoYScale
    {
        get => !IsManualYScale;
        set
        {
            if (value == !IsManualYScale) return;

            if (value)
            {
                ResetMainYScale();
            }
            else
            {
                if (!CanUseManualYScale
                    || CurrentSnapshot is not { Candles.Count: > 0 } snap
                    || snap.MaxPrice <= snap.MinPrice)
                {
                    PostAutoYScaleRevertNotification();
                    return;
                }

                decimal min = snap.MinPrice;
                decimal max = snap.MaxPrice;
                if (PriceScale == PriceScaleType.Log
                    && !Common.AxisRangeMath.TrySanitizeForLogScale(min, max, out min, out max))
                {
                    PostAutoYScaleRevertNotification();
                    return;
                }

                SetManualYRange(min, max);
            }
        }
    }

    private readonly Dictionary<PanelKey, (decimal Min, decimal Max)> _manualPanelRanges = new();

    /// <summary>True when the pane targeted by the right-click Y-axis context menu is currently in Auto Fit mode.</summary>
    public bool IsContextMenuTargetAutoFit => !HasManualYScaleForPanel(ContextMenuPanelIndex);

    /// <summary>Raised when the user requests a full chart view reset (e.g. via Y-axis context menu).</summary>
    public event Action? ResetViewRequested;

    public bool HasManualYScaleForPanel(int panelIndex)
    {
        if (panelIndex < 0) return IsManualYScale;

        var key = DrawingPanelResolver.TryResolvePanelKey(panelIndex, Indicators, EffectiveIsSubWindowVisible);
        return key.HasValue && _manualPanelRanges.ContainsKey(key.Value);
    }

    public bool TryGetManualPanelRange(PanelKey key, out (decimal Min, decimal Max) range)
    {
        if (key.Kind == PanelKind.Main)
        {
            if (IsManualYScale && ManualMinPrice.HasValue && ManualMaxPrice.HasValue)
            {
                range = (ManualMinPrice.Value, ManualMaxPrice.Value);
                return true;
            }

            range = default;
            return false;
        }

        return _manualPanelRanges.TryGetValue(key, out range);
    }

    public System.Collections.Immutable.ImmutableDictionary<PanelKey, (decimal Min, decimal Max)>? CreateManualPanelRangesSnapshot()
    {
        PruneStalePanelRanges(notify: false);
        return _manualPanelRanges.Count > 0
            ? System.Collections.Immutable.ImmutableDictionary.CreateRange(_manualPanelRanges)
            : null;
    }

    public void PruneStalePanelRanges(bool notify = true)
    {
        if (_manualPanelRanges.Count == 0) return;

        List<PanelKey>? toRemove = null;
        foreach (var key in _manualPanelRanges.Keys)
        {
            if (!DrawingPanelResolver.IsPanelPresent(key, Indicators, EffectiveIsSubWindowVisible))
            {
                toRemove ??= new List<PanelKey>();
                toRemove.Add(key);
            }
        }

        if (toRemove == null) return;

        for (int i = 0; i < toRemove.Count; i++)
        {
            _manualPanelRanges.Remove(toRemove[i]);
        }

        if (notify)
        {
            ManualScaleRevision++;
            OnPropertyChanged(nameof(IsContextMenuTargetAutoFit));
        }
    }

    public void SetManualYRange(decimal minPrice, decimal maxPrice)
    {
        if (!CanUseManualYScale || maxPrice <= minPrice)
        {
            return;
        }

        if (PriceScale == PriceScaleType.Log
            && !Common.AxisRangeMath.TrySanitizeForLogScale(minPrice, maxPrice, out minPrice, out maxPrice))
        {
            return;
        }

        ManualMinPrice = minPrice;
        ManualMaxPrice = maxPrice;
        if (_isManualYScale)
        {
            ManualScaleRevision++;
        }
        else
        {
            IsManualYScale = true;
        }
    }

    public void SetManualPanelYRange(PanelKey key, decimal minPrice, decimal maxPrice)
    {
        if (key.Kind == PanelKind.Main)
        {
            SetManualYRange(minPrice, maxPrice);
            return;
        }

        if (!CanUseManualYScale || maxPrice <= minPrice)
        {
            return;
        }

        _manualPanelRanges[key] = (minPrice, maxPrice);
        ManualScaleRevision++;
        OnPropertyChanged(nameof(IsContextMenuTargetAutoFit));
    }

    public void ResetMainYScale()
    {
        ManualMinPrice = null;
        ManualMaxPrice = null;
        if (_isManualYScale)
        {
            IsManualYScale = false;
        }
    }

    public void ResetPanelYScale(PanelKey key)
    {
        if (key.Kind == PanelKind.Main)
        {
            ResetMainYScale();
            return;
        }

        if (_manualPanelRanges.Remove(key))
        {
            ManualScaleRevision++;
            OnPropertyChanged(nameof(IsContextMenuTargetAutoFit));
        }
    }

    public void ResetAllPanelYScales()
    {
        if (_manualPanelRanges.Count == 0) return;

        _manualPanelRanges.Clear();
        ManualScaleRevision++;
        OnPropertyChanged(nameof(IsContextMenuTargetAutoFit));
    }

    /// <summary>
    /// Replaces the complete set of sub-panel manual Y ranges with <paramref name="ranges"/> (<c>null</c> = every sub-panel Auto-Fit)
    /// in one step: a single <see cref="ManualScaleRevision"/> increment and one context-menu notification, and none at all when the
    /// resulting content equals the current content. Entries for panels that are no longer present, with an empty range or for
    /// <see cref="PanelKind.Main"/> are skipped. Used to roll a whole view back to a previously captured
    /// <see cref="CreateManualPanelRangesSnapshot"/>; the per-panel setters above stay unchanged.
    /// </summary>
    public void RestoreManualPanelRanges(System.Collections.Immutable.ImmutableDictionary<PanelKey, (decimal Min, decimal Max)>? ranges)
    {
        if (ranges is { Count: > 0 } && !CanUseManualYScale)
        {
            return;
        }

        var target = new Dictionary<PanelKey, (decimal Min, decimal Max)>();
        if (ranges != null)
        {
            foreach (var entry in ranges)
            {
                if (entry.Key.Kind != PanelKind.Main
                    && entry.Value.Max > entry.Value.Min
                    && DrawingPanelResolver.IsPanelPresent(entry.Key, Indicators, EffectiveIsSubWindowVisible))
                {
                    target[entry.Key] = entry.Value;
                }
            }
        }

        bool unchanged = target.Count == _manualPanelRanges.Count;
        if (unchanged)
        {
            foreach (var entry in target)
            {
                if (!_manualPanelRanges.TryGetValue(entry.Key, out var current) || current != entry.Value)
                {
                    unchanged = false;
                    break;
                }
            }
        }

        if (unchanged)
        {
            return;
        }

        _manualPanelRanges.Clear();
        foreach (var entry in target)
        {
            _manualPanelRanges[entry.Key] = entry.Value;
        }

        ManualScaleRevision++;
        OnPropertyChanged(nameof(IsContextMenuTargetAutoFit));
    }

    public void RestoreManualYScale(bool wasManual, decimal? initialMin, decimal? initialMax)
    {
        if (!wasManual || !initialMin.HasValue || !initialMax.HasValue || initialMax.Value <= initialMin.Value)
        {
            ResetMainYScale();
            return;
        }

        SetManualYRange(initialMin.Value, initialMax.Value);
    }

    public void RestorePanelYScale(PanelKey key, bool wasManual, decimal? initialMin, decimal? initialMax)
    {
        if (key.Kind == PanelKind.Main)
        {
            RestoreManualYScale(wasManual, initialMin, initialMax);
            return;
        }

        if (!wasManual || !initialMin.HasValue || !initialMax.HasValue || initialMax.Value <= initialMin.Value)
        {
            ResetPanelYScale(key);
            return;
        }

        SetManualPanelYRange(key, initialMin.Value, initialMax.Value);
    }

    public void SetContextMenuAxisTarget(bool isOnYAxis, int panelIndex = -1)
    {
        IsContextMenuOnYAxis = isOnYAxis;
        ContextMenuPanelIndex = isOnYAxis ? panelIndex : -1;
    }

    [RelayCommand(CanExecute = nameof(CanUseManualYScale))]
    private void ToggleAutoYScale()
    {
        IsAutoYScale = !IsAutoYScale;
    }

    [RelayCommand]
    private void ToggleContextMenuPaneAutoFit()
    {
        if (ContextMenuPanelIndex < 0)
        {
            IsAutoYScale = !IsAutoYScale;
            return;
        }

        var panelKey = DrawingPanelResolver.TryResolvePanelKey(
            ContextMenuPanelIndex,
            Indicators,
            EffectiveIsSubWindowVisible);
        if (!panelKey.HasValue)
        {
            return;
        }

        if (_manualPanelRanges.ContainsKey(panelKey.Value))
        {
            ResetPanelYScale(panelKey.Value);
            return;
        }

        if (CanUseManualYScale
            && CurrentSnapshot != null
            && CurrentSnapshot.TryResolvePanelRange(
                panelKey.Value,
                EffectiveIsSubWindowVisible,
                out decimal minVal,
                out decimal maxVal))
        {
            SetManualPanelYRange(panelKey.Value, minVal, maxVal);
        }
    }

    private void PostAutoYScaleRevertNotification()
    {
        _dispatcherService.Post(
            static vm => vm.OnPropertyChanged(nameof(IsAutoYScale)),
            this);
    }

    [RelayCommand]
    private void ResetChartView()
    {
        ResetMainYScale();
        ResetAllPanelYScales();
        ResetViewRequested?.Invoke();
    }

    public string PriceScaleCode => PriceScale switch
    {
        PriceScaleType.Linear => "L",
        PriceScaleType.Log => "G",
        PriceScaleType.Percent => "%",
        PriceScaleType.Inverted => "I",
        _ => "L"
    };

    partial void OnPriceScaleChanged(PriceScaleType value)
    {
        if (value == PriceScaleType.Log && IsManualYScale)
        {
            if (Common.AxisRangeMath.TrySanitizeForLogScale(ManualMinPrice, ManualMaxPrice, out decimal clampedMin, out decimal clampedMax))
            {
                SetManualYRange(clampedMin, clampedMax);
            }
            else
            {
                ResetMainYScale();
            }
        }

        OnPropertyChanged(nameof(PriceScaleCode));
        RequestRender(RenderReason.VisualChanged);
    }

    // Phase Colors mapping to UI labels:
    // UI "1: Bullish Reversal" binds to Phase8Color -> Lime Green
    // UI "2: Buy Signal" binds to Phase1Color -> Green
    // UI "3: Buy Continuation" binds to Phase2Color -> Dark Green
    // UI "4: Caution" binds to Phase3Color -> Yellow
    // UI "5: Bearish Reversal" binds to Phase4Color -> Salmon
    // UI "6: Sell Signal" binds to Phase5Color -> Red
    // UI "7: Sell Continuation" binds to Phase6Color -> Dark Red
    // UI "8: Bottoming Out" binds to Phase7Color -> Blue Gray
    [ObservableProperty] private HsvData _reverseWatchPhase1Color = new(120, 0.8, 0.8, 1); // Green (UI label 2)
    [ObservableProperty] private HsvData _reverseWatchPhase2Color = new(120, 1, 0.4, 1);   // Dark Green (UI label 3)
    [ObservableProperty] private HsvData _reverseWatchPhase3Color = new(50, 1, 1, 1);     // Yellow (UI label 4)
    [ObservableProperty] private HsvData _reverseWatchPhase4Color = new(0, 0.4, 1, 1);    // Salmon (UI label 5)
    [ObservableProperty] private HsvData _reverseWatchPhase5Color = new(0, 1, 1, 1);      // Red (UI label 6)
    [ObservableProperty] private HsvData _reverseWatchPhase6Color = new(0, 1, 0.5, 1);    // Dark Red (UI label 7)
    [ObservableProperty] private HsvData _reverseWatchPhase7Color = new(200, 0.3, 0.5, 1); // Blue Gray (UI label 8)
    [ObservableProperty] private HsvData _reverseWatchPhase8Color = new(90, 0.4, 1, 1);    // Lime Green (UI label 1)


    // Drawing State
    [ObservableProperty]
    private DrawingTool _currentTool = DrawingTool.Pointer;

    [ObservableProperty]
    private DrawingTool _lastDrawingTool = DrawingTool.Pointer;

    [ObservableProperty]
    private DrawingMoveAxisMode _moveAxisMode = DrawingMoveAxisMode.XY;

    public ChartObjectManager ObjectManager { get; } = new();

    /// <summary>
    /// Independent drawing layer management service for this chart session.
    /// </summary>
    public Services.Drawing.IDrawingLayerService LayerService { get; } = new Services.Drawing.DrawingLayerService();

    /// <summary>
    /// Floating contextual style bar for quick modification of selected drawing objects.
    /// </summary>
    public Chart.FloatingStyleBarViewModel FloatingStyleBar { get; }

    /// <summary>
    /// Direct in-place text editor for TextObject annotations.
    /// </summary>
    public Chart.InPlaceTextEditViewModel InPlaceTextEdit { get; } = new();

    private Services.Drawing.DrawingEditCoordinator? _drawingEditCoordinator;

    /// <summary>
    /// Transaction coordinator bridging drawing mutations, in-memory undo/redo history, and persistence.
    /// </summary>
    public Services.Drawing.IDrawingEditCoordinator? DrawingEditCoordinator => _drawingEditCoordinator;

    /// <summary>
    /// Re-binds or initializes the drawing coordinator for the active symbol and timeframe.
    /// </summary>
    internal bool IsSymbolSyntheticPublic => IsSymbolSynthetic(Symbol);

    [ObservableProperty]
    private string? _drawingTrackingNotice;

    internal Drawing.DrawingViewportEligibilityContext CreateViewportEligibilityContext(bool hasSameAxisComparison = false) =>
        new(ChartType, IsMainWindowVisible, IsSymbolSynthetic(Symbol), hasSameAxisComparison);

    internal void DisableMainVisibleStartOnTimeframeChange()
    {
        foreach (var obj in ObjectManager.GetAllManagedObjects())
        {
            if (Drawing.DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj))
            {
                Drawing.DrawingPlacementPolicy.DisableMainVisibleStart(obj, ObjectManager, Candles, GetConfiguredDslExecutionOps());
            }
        }
        DrawingTrackingNotice = null;
    }

    private void OnProjectionStatusChanged(Drawing.IChartObject source, Drawing.MainVisibleStartStatus status)
    {
        DrawingTrackingNotice = status == Drawing.MainVisibleStartStatus.Eligible
            ? null
            : Drawing.DrawingPlacementPolicy.GetLocalizedReason(status);
    }

    private bool IsSymbolSynthetic(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return false;
        Core.Services.SymbolLookupSnapshot? snapshot = _currentLookupSnapshot ?? Core.Services.SymbolLookupSnapshotScope.Current;
        if (snapshot is not null)
        {
            return snapshot.Classify(symbol).IsSynthetic;
        }

        return StockAnalyzer.Core.Helpers.SyntheticSymbolParser.IsSyntheticExpression(symbol);
    }

    private bool ApplySyntheticSymbolNormalization(string originalValue, string candidateSymbol, StockAnalyzer.Core.Models.SyntheticSymbolExpression syntheticExpr)
    {
        if (!syntheticExpr.IsOperatorSupported)
        {
            _logger?.LogWarning("Unsupported operator in synthetic symbol: {Symbol}", candidateSymbol);
            Symbol = _previousSymbol ?? StockAnalyzer.Core.ChartConstants.DefaultSymbol;
            return false;
        }

        if (!_isNormalizingSymbol && originalValue != syntheticExpr.CanonicalExpression)
        {
            _isNormalizingSymbol = true;
            try
            {
                Symbol = syntheticExpr.CanonicalExpression;
                return false;
            }
            finally
            {
                _isNormalizingSymbol = false;
            }
        }

        return true;
    }

    public void UpdateDrawingCoordinator()
    {
        if(ObjectManager.Adoption is { } pending) { pending.Defer("coordinator",UpdateDrawingCoordinator);return; }
        _drawingEditCoordinator?.Dispose();
        _drawingEditCoordinator = null;

        if (string.IsNullOrWhiteSpace(Symbol)) return;

        var key = new DrawingDocumentKey(Symbol, SelectedTimeFrame);
        bool isSynthetic = IsSymbolSynthetic(Symbol);
        Services.Drawing.DrawingDocumentSession session;
        if (isSynthetic)
        {
            if (_syntheticDrawingSession == null || _syntheticDrawingSession.Key != key)
            {
                _syntheticDrawingSession = new Services.Drawing.DrawingDocumentSession(key);
            }
            session = _syntheticDrawingSession;
        }
        else
        {
            _syntheticDrawingSession = null;
            session = _sessionStore?.GetOrCreate(key) ?? new Services.Drawing.DrawingDocumentSession(key);
        }

        _activeDrawingSession=session;
        var history = session.GetOrCreateHistory(_currentContextType);

        _drawingEditCoordinator = new Services.Drawing.DrawingEditCoordinator(
            ObjectManager,
            history,
            session,
            LayerService,
            candlesProvider: () => Candles,
            sessionStore: isSynthetic ? null : _sessionStore,
            beforeMutation: () => RefreshDrawingsIfStale(),
            symbolProvider: () => Symbol);

        _drawingEditCoordinator.CommitSucceeded += (_, _) => PersistCurrentDrawings();
        _drawingEditCoordinator.SnapshotRestored += (_, _) => RefreshRelativePerformanceLineDrawingsAsync();
        OnPropertyChanged(nameof(DrawingEditCoordinator));
    }

    // Legacy support for ChartBaseControl
    public System.Collections.Generic.IReadOnlyList<IChartObject> Drawings => ObjectManager.Objects;

    /// <summary>
    /// Persists the current drawing state for the currently-displayed symbol+timeframe.
    /// Called by ChartInteractionController after any operation that adds, removes, or
    /// edits a drawing object (discrete state persistence, per SA_ARCHITECTURE_RULES.md).
    /// </summary>
    public void PersistCurrentDrawings()
    {
        if(ObjectManager.Adoption is { } pending)
        {
            pending.Defer("save",()=>{if(pending.PersistedAtRevision!=ObjectManager.Revision) PersistCurrentDrawings();});return;
        }
        if (_drawingRepository == null || _drawingsOwnerSymbol == null) return;
        if (_drawingsOwnerIsSynthetic) return;
        var snapshot = ObjectManager.GetSnapshot();
        if (!ShouldPersistDrawingsSnapshot(snapshot)) return;

        var outcome = SaveDrawingsIfCurrent(_drawingsOwnerSymbol, _drawingsOwnerTimeFrame, BuildDrawingsPayload(snapshot));
        if (!outcome.IsAccepted)
        {
            // Another tab persisted first: keep its file, adopt it here. This tab's rejected state is preserved
            // by the repository as a ".conflict" file, so nothing is destroyed silently.
            ReloadDrawingsFromRepository(_drawingsOwnerSymbol, _drawingsOwnerTimeFrame);
        }
    }

    /// <summary>
    /// Reloads this instance's drawings from the repository when another tab persisted a newer version of the same
    /// ticker+timeframe file. Called before this instance starts an edit, so the edit is applied on top of the latest state.
    /// </summary>
    /// <returns>True when the drawings were reloaded.</returns>
    public bool RefreshDrawingsIfStale()
    {
        if(ObjectManager.Adoption is { } pending) { pending.Defer("refresh",()=>RefreshDrawingsIfStale());return false; }
        if (_drawingsOwnerSymbol == null || !IsDrawingsStale()) return false;
        if (_drawingEditCoordinator?.IsEditing == true) return false; // never replace objects under an open transaction

        ReloadDrawingsFromRepository(_drawingsOwnerSymbol, _drawingsOwnerTimeFrame);
        return true;
    }

    // Entry used by the existing GUI adoption service through this tab's real manager.
    private ChartObjectManager.AdoptionHost? ReserveDrawingAdoption(DrawingDocumentKey key)=>ReserveDrawingAdoption(key,false);
    private ChartObjectManager.AdoptionHost? ReserveDrawingAdoption(DrawingDocumentKey key,bool grouping)
    {
        var coordinator=_drawingEditCoordinator;
        bool Current()=>!_isDisposed && coordinator is not null && ReferenceEquals(_drawingEditCoordinator,coordinator) &&
            coordinator.Key==key && _drawingsOwnerSymbol is not null && !_drawingsOwnerIsSynthetic &&
            new DrawingDocumentKey(_drawingsOwnerSymbol,_drawingsOwnerTimeFrame)==key &&
            new DrawingDocumentKey(Symbol,SelectedTimeFrame)==key;
        if(!Current() || Volatile.Read(ref _activeDrawingLoads)!=0 || IsDrawingsStale() || _drawingRepository is null) return null;
        var session=_activeDrawingSession; Guid groupOwner=Guid.Empty;
        Action? release;
        if(grouping)
        {
            if(session is null || session.Key!=key || coordinator!.IsEditing || !session.TryAcquireEdit(out groupOwner)) return null;
            release=()=>session.ReleaseEdit(groupOwner);
        }
        else release=coordinator!.TryReserveAdoption();
        if(release is null) return null;
        Task PersistAccepted()
        {
            if(!Current() || IsDrawingsStale()) throw new InvalidOperationException("The adopted copy's user document changed.");
            var result=SaveDrawingsIfCurrent(key.Ticker,key.Timeframe,BuildDrawingsPayload(ObjectManager.GetSnapshot()));
            if(!result.IsAccepted) throw new InvalidOperationException("The adopted copy could not be saved at the expected user revision.");
            _drawingsHasEverBeenNonEmptyForOwner=true;
            ObjectManager.Adoption!.PersistedAtRevision=ObjectManager.Revision;
            return result.Completion;
        }
        ChartObjectManager.GroupHost? group=null;
        if(grouping && _drawingRepository is Services.Drawing.ChartDrawingRepository repository)
        {
            DrawingDocumentState Capture()
            {
                if(!Current() || IsDrawingsStale()) throw new InvalidOperationException("The user base changed.");
                _contextLayersStore[_currentContextType]=LayerService.GetAllLayers().ToList();
                return Drawing.Serialization.DrawingDocumentCodec.CaptureAdopted(ObjectManager,ObjectManager.GetSnapshot(),key,
                    checked(Math.Max(_drawingsBaseRevision,session!.Revision)+1),_contextLayersStore,true)!.Value;
            }
            group=new(Capture,(doc,draft,ai,snapshot,ct)=>repository.CommitGroup(key,_drawingsBaseRevision,_groupBaseImage,doc,draft,ai,snapshot,ct),
                (doc,staged,commit)=>
                {
                    if(!Current() || repository.GetRevision(key.Ticker,key.Timeframe)!=commit.Revision) throw new InvalidOperationException("Committed user drawing tab or file generation changed.");
                    _drawingsBaseRevision=commit.Revision;
                    _groupBaseImage=Task.FromResult(commit.Image);
                    ObjectManager.PublishGroup(ObjectManager.Adoption!,staged,()=>
                    {
                        _contextLayersStore.Clear();
                        foreach(var (ctx,layers) in staged.Layers) _contextLayersStore[ctx]=new(layers);
                        LayerService.InitializeLayers(_contextLayersStore.GetValueOrDefault(_currentContextType));
                        _drawingsHasEverBeenNonEmptyForOwner=true;
                        ObjectManager.Adoption!.PersistedAtRevision=ObjectManager.Revision;
                        session!.PublishAdoptedGraph(doc,groupOwner,staged.RuntimeToPersistentIds);
                    });
                });
        }
        return new ChartObjectManager.AdoptionHost(Current,release,PersistAccepted,group);
    }

    internal bool IsRecoveryTab(DrawingDocumentKey key) => !_isDisposed && ObjectManager.Adoption is null &&
        _drawingEditCoordinator?.IsEditing!=true && !IsSymbolSynthetic(Symbol) && new DrawingDocumentKey(Symbol,SelectedTimeFrame)==key;
    internal bool HasPendingGroup(DrawingDocumentKey key,Core.Services.Drawing.AiDrawingWriteService ai) =>
        IsRecoveryTab(key) && _drawingRepository is Services.Drawing.ChartDrawingRepository repo && repo.HasPendingGroup(key,ai);
    internal async Task RecoverGroupAsync(DrawingDocumentKey key,Core.Services.Drawing.AiDrawingWriteService ai,
        Func<bool> writable,CancellationToken ct)
    {
        if(!IsRecoveryTab(key) || !writable() || _drawingRepository is not Services.Drawing.ChartDrawingRepository repo)
            throw new InvalidOperationException("No active writable drawing tab.");
        var generation=_drawingEditCoordinator;
        var session=_sessionStore?.GetOrCreate(key) ?? _activeDrawingSession;
        if(session is null || session.Key!=key || !session.TryAcquireEdit(out var owner))
            throw new InvalidOperationException("Drawing session busy.");
        try
        {
            await repo.RecoverGroup(key,ai,writable,ct);
            ct.ThrowIfCancellationRequested();
            if(!IsRecoveryTab(key) || !ReferenceEquals(_drawingEditCoordinator,generation)) throw new OperationCanceledException();
            ReloadDrawingsFromRepository(key.Ticker,key.Timeframe);
            _drawingsOwnerSymbol=key.Ticker;_drawingsOwnerTimeFrame=key.Timeframe;_drawingsOwnerIsSynthetic=false;
            if(_activeDrawingSession!=session) UpdateDrawingCoordinator();
            if(_activeDrawingSession!=session) throw new InvalidOperationException("Recovered drawing session changed.");
            _contextLayersStore[_currentContextType]=LayerService.GetAllLayers().ToList();
            var snapshot=ObjectManager.GetSnapshot();
            var doc=Drawing.Serialization.DrawingDocumentCodec.CaptureAdopted(ObjectManager,snapshot,key,_drawingsBaseRevision,_contextLayersStore,true)!.Value;
            var ids=new Dictionary<Guid,Guid>();
            foreach(var c in doc.Contexts) if(Enum.TryParse<ChartDrawingContextType>(c.ContextName,out var ctx) && snapshot.TryGetValue(ctx,out var objects))
                for(int i=0;i<objects.Count;i++) ids[objects[i].Id]=c.Objects[i].ObjectId;
            session.PublishAdoptedGraph(doc,owner,ids);
        }
        finally {session.ReleaseEdit(owner);}
    }

    private bool IsDrawingsStale() =>
        _drawingRepository != null && _drawingsOwnerSymbol != null &&
        !_drawingsOwnerIsSynthetic &&
        _drawingRepository.GetRevision(_drawingsOwnerSymbol, _drawingsOwnerTimeFrame) != _drawingsBaseRevision;

    private Services.Drawing.ChartDrawingPayload BuildDrawingsPayload(Dictionary<ChartDrawingContextType, List<IChartObject>> snapshot)
    {
        _contextLayersStore[_currentContextType] = LayerService.GetAllLayers().ToList();

        // InformationObject is persisted solely in WorkspaceSettings (D2-A), never in per-ticker DrawingRepository files.
        var excludedInfoIds = new HashSet<Guid>();
        var filteredObjects = new Dictionary<ChartDrawingContextType, List<IChartObject>>(snapshot.Count);
        foreach (var (ctx, list) in snapshot)
        {
            var filtered = new List<IChartObject>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is Drawing.Objects.InformationObject info)
                {
                    excludedInfoIds.Add(info.Id);
                }
                else
                {
                    filtered.Add(list[i]);
                }
            }
            filteredObjects[ctx] = filtered;
        }

        Dictionary<ChartDrawingContextType, List<DrawingLayerRecord>> filteredLayers;
        if (excludedInfoIds.Count == 0)
        {
            filteredLayers = new Dictionary<ChartDrawingContextType, List<DrawingLayerRecord>>(_contextLayersStore);
        }
        else
        {
            filteredLayers = new Dictionary<ChartDrawingContextType, List<DrawingLayerRecord>>(_contextLayersStore.Count);
            foreach (var (ctx, layers) in _contextLayersStore)
            {
                var mapped = new List<DrawingLayerRecord>(layers.Count);
                for (int i = 0; i < layers.Count; i++)
                {
                    var l = layers[i];
                    var keptIds = l.ObjectIds.Where(id => !excludedInfoIds.Contains(id)).ToList();
                    mapped.Add(new DrawingLayerRecord(l.LayerId, l.Name, l.Panel, l.IsVisible, l.IsEditLocked, keptIds, l.IsScreenSpace));
                }
                filteredLayers[ctx] = mapped;
            }
        }

        return new Services.Drawing.ChartDrawingPayload
        {
            ExpectedImage=_groupBaseImage,
            AdoptedDocument=_drawingsOwnerSymbol is not null && !_drawingsOwnerIsSynthetic
                ? Drawing.Serialization.DrawingDocumentCodec.CaptureAdopted(ObjectManager,filteredObjects,
                    new DrawingDocumentKey(_drawingsOwnerSymbol,_drawingsOwnerTimeFrame),checked(_drawingsBaseRevision+1),filteredLayers) : null,
            Objects = filteredObjects,
            Layers = filteredLayers,
            LinkGroups = ObjectManager.GetLinkGroupIndexRecords()
        };
    }

    public StockAnalyzer.Core.Models.Drawing.InformationHudSettings? CaptureInformationHud()
    {
        var info = ObjectManager.InformationObject;
        if (info == null) return null;

        var hud = info.ToHudSettings();
        if (LayerService.GetLayerForObject(info.Id)?.IsScreenSpace == true)
        {
            hud.IsPinnedToChart = true;
        }
        return hud;
    }

    public void ApplyInformationHud(StockAnalyzer.Core.Models.Drawing.InformationHudSettings? hud)
    {
        _workspaceInfoHudInitialized = true;
        var existing = ObjectManager.DetachInformationObject();
        if (existing != null)
        {
            LayerService.RemoveObjectFromLayer(existing.Id);
            ObjectManager.RetireDetachedObject(existing);
        }

        if (hud is not { IsActive: true })
        {
            return;
        }

        var infoObj = Drawing.Objects.InformationObject.FromHudSettings(hud);
        infoObj.Snapshot = null;
        if (!infoObj.IsPinnedToChart)
        {
            infoObj.ClampToViewportOnSymbolSwitch = true;
        }

        ObjectManager.RestoreInformationObject(infoObj);
        var defaultLayer = LayerService.EnsureDefaultLayer(PanelKey.Main);
        LayerService.AddObjectToLayer(infoObj.Id, PanelKey.Main, defaultLayer.LayerId);
    }

    private Services.Drawing.DrawingSaveOutcome SaveDrawingsIfCurrent(string symbol, TimeframeType timeframe, Services.Drawing.ChartDrawingPayload payload)
    {
        var outcome = _drawingRepository!.SavePayloadIfCurrent(symbol, timeframe, payload, _drawingsBaseRevision);
        if (outcome.IsAccepted) { _drawingsBaseRevision=outcome.Revision; if(outcome.WrittenImage is not null) _groupBaseImage=outcome.WrittenImage; }
        return outcome;
    }

    /// <summary>
    /// Replaces this instance's in-memory drawings and layers with the repository content for the key and records the
    /// revision that content corresponds to.
    /// </summary>
    private void ReloadDrawingsFromRepository(string symbol, TimeframeType timeframe)
    {
        bool isSymbolSwitch = !string.IsNullOrEmpty(_drawingsOwnerSymbol) &&
                              !string.Equals(_drawingsOwnerSymbol, symbol, StringComparison.OrdinalIgnoreCase);

        var carriedHud = CaptureInformationHud();
        StockAnalyzer.Core.Models.Drawing.InformationHudSettings? legacyMigratedHud = null;

        ObjectManager.Clear();
        _contextLayersStore.Clear();
        _drawingsHasEverBeenNonEmptyForOwner = false;
        _syntheticDrawingSession = null;

        if (_drawingRepository != null)
        {
            var restoredPayload = _drawingRepository.LoadPayload(symbol, timeframe, out var revision);
            _drawingsBaseRevision = revision;
            _groupBaseImage=Task.FromResult(restoredPayload?.SourceImage??Core.Drawing.GroupAdoptionFileTransaction.Image.Missing);
            if (restoredPayload != null)
            {
                if (restoredPayload.Objects != null)
                {
                    var legacyInfoIds = new HashSet<Guid>();
                    foreach (var (ctx, objList) in restoredPayload.Objects)
                    {
                        for (int i = objList.Count - 1; i >= 0; i--)
                        {
                            if (objList[i] is Drawing.Objects.InformationObject legacyInfo)
                            {
                                legacyInfoIds.Add(legacyInfo.Id);
                                if (carriedHud == null && !_workspaceInfoHudInitialized && legacyMigratedHud == null)
                                {
                                    legacyMigratedHud = legacyInfo.ToHudSettings();
                                }
                                objList.RemoveAt(i);
                                legacyInfo.Dispose();
                            }
                        }
                    }

                    if (legacyInfoIds.Count > 0 && restoredPayload.Layers != null)
                    {
                        foreach (var layerList in restoredPayload.Layers.Values)
                        {
                            for (int i = 0; i < layerList.Count; i++)
                            {
                                var l = layerList[i];
                                if (l.ObjectIds.Any(legacyInfoIds.Contains))
                                {
                                    layerList[i] = new DrawingLayerRecord(
                                        l.LayerId, l.Name, l.Panel, l.IsVisible, l.IsEditLocked,
                                        l.ObjectIds.Where(id => !legacyInfoIds.Contains(id)).ToList(),
                                        l.IsScreenSpace);
                                }
                            }
                        }
                    }

                    ObjectManager.LoadSnapshot(restoredPayload.Objects);
                    if (restoredPayload.LinkGroups != null)
                    {
                        foreach (var (linkContext, linkRecords) in restoredPayload.LinkGroups)
                        {
                            ObjectManager.LoadLinkGroupIndexRecords(linkContext, linkRecords);
                        }
                    }
                    if (restoredPayload.Objects.Values.Any(list => list.Count > 0))
                    {
                        _drawingsHasEverBeenNonEmptyForOwner = true;
                    }
                }

                if (restoredPayload.Layers != null)
                {
                    foreach (var (ctx, layers) in restoredPayload.Layers)
                    {
                        _contextLayersStore[ctx] = new List<DrawingLayerRecord>(layers);
                    }

                    if (restoredPayload.Layers.Values.Any(list => list.Count > 1 || list.Any(l => l.Panel.Kind != PanelKind.Main)))
                    {
                        _drawingsHasEverBeenNonEmptyForOwner = true;
                    }
                }
            }
        }

        _currentContextType = GetContextType(ChartType);
        if (_contextLayersStore.TryGetValue(_currentContextType, out var currentLayers))
        {
            LayerService.InitializeLayers(currentLayers);
        }
        else
        {
            LayerService.InitializeLayers(null);
        }

        var hudToRestore = carriedHud ?? legacyMigratedHud;
        if (hudToRestore != null)
        {
            var infoObj = Drawing.Objects.InformationObject.FromHudSettings(hudToRestore);
            infoObj.Snapshot = null;
            if (isSymbolSwitch && !infoObj.IsPinnedToChart)
            {
                infoObj.ClampToViewportOnSymbolSwitch = true;
            }
            ObjectManager.RestoreInformationObject(infoObj);
            var defaultLayer = LayerService.EnsureDefaultLayer(PanelKey.Main);
            LayerService.AddObjectToLayer(infoObj.Id, PanelKey.Main, defaultLayer.LayerId);
        }
        _workspaceInfoHudInitialized = true;
    }

    /// <summary>
    /// Flushes any not-yet-persisted drawing changes synchronously. PersistCurrentDrawings'
    /// fire-and-forget Save() could otherwise be abandoned mid-write if the process shuts down
    /// before its background Task.Run completes. Called from Dispose() (best-effort, reached only
    /// if the DI container's cascading disposal runs during desktop.ShutdownRequested) and from
    /// MainWindowViewModel.ForceSaveOnShutdown() (deterministic, runs during Window.OnClosing
    /// before the process begins tearing down - the same reasoning already applied there to
    /// workspace/DetachedTabs persistence).
    /// </summary>
    public void FlushPendingDrawings()
    {
        if(ObjectManager.Adoption is { } pending)
        {
            pending.Defer("save",()=>{if(pending.PersistedAtRevision!=ObjectManager.Revision) FlushPendingDrawings();});return;
        }
        if (_drawingRepository == null || _drawingsOwnerSymbol == null) return;
        if (_drawingsOwnerIsSynthetic) return;
        if (IsDrawingsStale()) return; // holds no unsaved edits; must not overwrite the newer file
        var snapshot = ObjectManager.GetSnapshot();
        if (!ShouldPersistDrawingsSnapshot(snapshot)) return;

        try
        {
            SaveDrawingsIfCurrent(_drawingsOwnerSymbol, _drawingsOwnerTimeFrame, BuildDrawingsPayload(snapshot))
                .Completion.GetAwaiter().GetResult();
        }
        catch
        {
            // Best-effort shutdown flush; must never block or crash app exit.
        }
    }

    /// <summary>
    /// Multiple ChartViewModel instances (the main chart plus any synced panel/detached charts -
    /// IsSyncEnabled defaults to true, so a ticker selection is broadcast to and reloaded by all
    /// of them independently) can each load/save the same ticker+timeframe drawings file. An
    /// instance whose own Load raced ahead of another instance's real save (getting an empty
    /// read back), or that was simply never drawn on, must not be allowed to persist "nothing"
    /// for that key and silently destroy the other instance's real content. An instance that DID
    /// observe real content at some point while owning the current key (loaded or user-added) is
    /// still allowed to save empty, since that correctly reflects the user deleting their last
    /// drawing on this particular chart.
    /// </summary>
    private bool ShouldPersistDrawingsSnapshot(Dictionary<ChartDrawingContextType, List<IChartObject>> snapshot)
    {
        if (snapshot.Values.Any(list => list.Any(o => o is not Drawing.Objects.InformationObject)))
        {
            _drawingsHasEverBeenNonEmptyForOwner = true;
            return true;
        }

        var allLayers = LayerService.GetAllLayers();
        if (allLayers.Count > 1 || allLayers.Any(l => l.Panel.Kind != PanelKind.Main))
        {
            _drawingsHasEverBeenNonEmptyForOwner = true;
            return true;
        }

        return _drawingsHasEverBeenNonEmptyForOwner;
    }





    public ChartViewModel(IDataService dataService, IDialogService dialogService, IChartStrategyFactory strategyFactory, IStockAnalyzerSettings settings, ITimeFrameManager timeFrameManager, Core.Services.MarketStructureService marketStructureService, Core.Theme.IThemeManager themeManager, Core.Services.IChartSettingsManager chartSettingsManager, Core.Services.IDispatcherService dispatcherService, Core.Services.IPredictionService? predictionService, Core.Services.Analysis.IAnalysisPipelineService analysisPipelineService, Core.Services.IMarketDataProvider? marketDataProvider = null, Core.Services.IPythonService? pythonService = null, Core.Services.IComparisonDataAligner? comparisonDataAligner = null, IMessenger? messenger = null, Services.Drawing.IChartDrawingRepository? drawingRepository = null, Microsoft.Extensions.Logging.ILogger<ChartViewModel>? logger = null, ISpiralAnalysisDataSource? spiralAnalysisDataSource = null, ISeasonalityChartDataSource? seasonalityChartDataSource = null, Services.Drawing.DrawingDocumentSessionStore? sessionStore = null, Core.Services.IModelAnalysisService? modelAnalysisService = null, Core.Services.IPredictionLogService? predictionLog = null, TimeProvider? timeProvider = null, Services.IMonitoringWorkOwner? monitoringWork = null, Services.IAttestedMonitoringRefresher? attestedMonitoring = null, Core.Services.IAttentionService? attentionService = null, Core.Services.IEnsembleAttentionService? ensembleAttentionService = null, Core.Services.IEnsembleSettingsManager? ensembleSettings = null, Core.Models.Indicators.IIndicatorFactory? indicatorFactory = null, Lazy<Services.IUniverseSuggestionProvider>? universeSuggestionProvider = null, Core.Services.IPerformanceProfileService? performanceProfileService = null, Core.Services.IOhlcQuarantineStore? quarantineStore = null)
    {
        _quarantineStore = quarantineStore;
        ObjectManager.ReserveAdoptionHost=ReserveDrawingAdoption;
        ObjectManager.ReserveGroupHost=key=>ReserveDrawingAdoption(key,true);
        ObjectManager.ReportGroupRefusal=message=>{_ = dialogService.ShowAlertAsync(Services.LocalizationManager.Instance["Objects_AI_Title"],message);};
        _performanceProfileService = performanceProfileService ?? App.Current?.Services?.GetService<Core.Services.IPerformanceProfileService>();
        _attentionService = attentionService;
        _ensembleAttentionService = ensembleAttentionService;
        _ensembleSettings = ensembleSettings;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _monitoringWork = monitoringWork;
        _attestedMonitoring = attestedMonitoring;
        _logger = logger;
        _drawingRepository = drawingRepository;
        _sessionStore = sessionStore;
        _modelAnalysisService = modelAnalysisService;
        _predictionLog = predictionLog;
        _spiralAnalysisDataSource = spiralAnalysisDataSource;
        _seasonalityChartDataSource = seasonalityChartDataSource;
        _universeSuggestionProvider = universeSuggestionProvider;
        _dataService = dataService;
        _marketDataProvider = marketDataProvider;
        _timeFrameManager = timeFrameManager;
        DialogService = dialogService;
        _strategyFactory = strategyFactory;
        _settings = settings;
        _marketStructureService = marketStructureService;
        _themeManager = themeManager;
        _chartSettingsManager = chartSettingsManager;
        _dispatcherService = dispatcherService;
        _predictionService = predictionService;
        _indicatorFactory = indicatorFactory ?? App.Current?.Services?.GetService<Core.Models.Indicators.IIndicatorFactory>();
        _pythonService = pythonService;
        _analysisPipelineService = analysisPipelineService;
        _comparisonDataAligner = comparisonDataAligner;
        _messenger = messenger ?? WeakReferenceMessenger.Default;

        _chartSettingsManager.SettingsChanged += OnGlobalSettingsChanged;
        if (_performanceProfileService != null)
        {
            _performanceProfileService.ActiveProfileChanged += OnPerformanceProfileChanged;
        }

        // Register for messages
        _messenger.RegisterAll(this);

        _comparisonTargets = new();

        // Initialize symbol from externalized settings
        _symbol = _settings.DefaultSymbol;

        // Reverse Watch Phase Colors
        _reverseWatchPhase1Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(2)); // UI 2 -> Phase 2 (Green)
        _reverseWatchPhase2Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(3)); // UI 3 -> Phase 3 (Dark Green)
        _reverseWatchPhase3Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(4)); // UI 4 -> Phase 4 (Yellow)
        _reverseWatchPhase4Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(5)); // UI 5 -> Phase 5 (Salmon)
        _reverseWatchPhase5Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(6)); // UI 6 -> Phase 6 (Red)
        _reverseWatchPhase6Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(7)); // UI 7 -> Phase 7 (Dark Red)
        _reverseWatchPhase7Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(8)); // UI 8 -> Phase 8 (Blue Gray)
        _reverseWatchPhase8Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(1)); // UI 1 -> Phase 1 (Lime Green)

        Indicators.CollectionChanged += OnIndicatorsCollectionChanged;
        ComparisonTargets.CollectionChanged += OnComparisonTargetsChanged;
        SameAxisComparisonSeries.CollectionChanged += OnSameAxisComparisonSeriesChanged;
        _themeManager.PropertyChanged += OnThemeManagerPropertyChanged;
        ObjectManager.Projections.StatusChanged += OnProjectionStatusChanged;

        ApplyGlobalSameAxisSettings(_chartSettingsManager.Current);

        UpdateColorsFromTheme();
        UpdateColorsFromSettings(); // Settings override theme defaults
        FloatingStyleBar = new Chart.FloatingStyleBarViewModel(this);
        UpdateParametersFromSettings();
        OnChartTypeChanged(ChartType); // Initial capability sync

        // Populate available tickers for in-tab selection
        if (_marketDataProvider != null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var tickers = await _marketDataProvider.GetAvailableTickersAsync();
                    if (tickers == null) return;

                    _dispatcherService.Post<(ChartViewModel vm, IReadOnlyList<string> tickers)>(static (state) =>
                    {
                        if (state.vm._isDisposed) return;
                        state.vm.AvailableTickers.Clear();
                        foreach (var ticker in state.tickers)
                        {
                            state.vm.AvailableTickers.Add(ticker);
                        }
                    }, (this, tickers));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error fetching available tickers: {ex.Message}");
                }
            });
        }

        // Fetch initial state for synced tabs
        if (IsSyncEnabled)
        {
            PerformInitialSync();
        }

        UpdateDrawingCoordinator();
    }

    private void OnGlobalSettingsChanged()
    {
        _dispatcherService.Post<ChartViewModel>(static (vm) =>
        {
            if (vm._isDisposed) return;
            vm.UpdateColorsFromSettings();
            vm.UpdateParametersFromSettings();
            vm.RequestRender(RenderReason.ForceRedraw);
            vm.SettingsChanged?.Invoke();
        }, this);
    }

    private void UpdateParametersFromSettings()
    {
        var s = _chartSettingsManager.Current;

        // --- Renko ---
        RenkoSizingMode = s.RenkoSizingMode;
        RenkoBrickSize = s.RenkoBrickSize;
        RenkoBrickPercent = s.RenkoBrickPercent;
        RenkoAtrPeriod = s.RenkoAtrPeriod;
        RenkoAtrMultiplier = s.RenkoAtrMultiplier;
        RenkoReversal = s.RenkoReversal;
        RenkoRoundingMode = (int)s.RenkoRoundingMode;
        RenkoFallbackMode = (int)s.RenkoFallbackMode;
        RenkoShowMultiWavePatterns = s.RenkoShowMultiWavePatterns;
        RenkoMultiWaveMaxLines = s.RenkoMultiWaveMaxLines;
        RenkoShowGhostProjections = s.RenkoShowGhostProjections;
        RenkoGhostProjectionFontSize = s.RenkoGhostProjectionFontSize;
        RenkoShowGhostLabelsOnHoverOnly = s.RenkoShowGhostLabelsOnHoverOnly;

        // --- Kagi ---
        KagiReversalMode = s.KagiReversalMode;
        KagiReversalAmount = s.KagiReversalAmount;
        KagiReversalPercent = s.KagiReversalPercent;
        KagiAtrPeriod = s.KagiAtrPeriod;
        KagiAtrMultiplier = s.KagiAtrMultiplier;
        KagiRoundingMode = (int)s.KagiRoundingMode;
        KagiFallbackMode = (int)s.KagiFallbackMode;
        KagiLineThickness = s.KagiLineThickness;
        KagiInitialColumn = s.KagiInitialColumn;
        KagiShowMultiWavePatterns = s.KagiShowMultiWavePatterns;
        KagiMultiWaveMaxLines = s.KagiMultiWaveMaxLines;
        KagiShowGhostProjections = s.KagiShowGhostProjections;
        KagiGhostProjectionFontSize = s.KagiGhostProjectionFontSize;
        KagiShowGhostLabelsOnHoverOnly = s.KagiShowGhostLabelsOnHoverOnly;

        // --- P&F ---
        PnfSizingMode = s.PnfSizingMode;
        PnfBoxSize = s.PnfBoxSize;
        PnfBoxPercent = s.PnfBoxPercent;
        PnfAtrPeriod = s.PnfAtrPeriod;
        PnfAtrMultiplier = s.PnfAtrMultiplier;
        PnfRoundingMode = (int)s.PnfRoundingMode;
        PnfFallbackMode = (int)s.PnfFallbackMode;
        PnfReversal = s.PnfReversal;
        PnfShowDoubleBreakout = s.PnfShowDoubleBreakout;
        PnfShowTripleBreakout = s.PnfShowTripleBreakout;
        PnfShowTrendlineBreakout = s.PnfShowTrendlineBreakout;
        PnfShowTriangleBreakout = s.PnfShowTriangleBreakout;
        PnfShowCatapultBreakout = s.PnfShowCatapultBreakout;
        PnfShowMultiWavePatterns = s.PnfShowMultiWavePatterns;
        PnfMultiWaveMaxLines = s.PnfMultiWaveMaxLines;
        PnfShowGhostProjections = s.PnfShowGhostProjections;
        PnfGhostProjectionFontSize = s.PnfGhostProjectionFontSize;
        PnfShowGhostLabelsOnHoverOnly = s.PnfShowGhostLabelsOnHoverOnly;

        // --- Line / Area ---
        ShowLineMarkers = s.ShowLineMarkers;
        ShowAreaMarkers = s.ShowAreaMarkers;

        // --- Reverse Watch ---
        ShowReverseWatchGrid = s.ShowReverseWatchGrid;
        ReverseWatchPeriod = s.ReverseWatchPeriod;
        ReverseWatchIsMaBased = s.ReverseWatchIsMaBased;
        ReverseWatchIsLogScaleVolume = s.ReverseWatchIsLogScaleVolume;
        ReverseWatchDataCount = s.ReverseWatchDataCount;
        ReverseWatchLineThickness = s.ReverseWatchLineThickness;

        // --- Three Line Break ---
        TlbShowMultiWavePatterns = s.ThreeLineBreakShowMultiWavePatterns;
        TlbMultiWaveMaxLines = s.ThreeLineBreakMultiWaveMaxLines;
        TlbShowGhostProjections = s.ThreeLineBreakShowGhostProjections;
        TlbGhostProjectionFontSize = s.ThreeLineBreakGhostProjectionFontSize;
        TlbShowGhostLabelsOnHoverOnly = s.ThreeLineBreakShowGhostLabelsOnHoverOnly;

        // --- Relative Performance ---
        if (!Enumerable.SequenceEqual(ComparisonTargets, s.ComparisonTargets))
        {
            ComparisonTargets.Clear();
            foreach (var t in s.ComparisonTargets) ComparisonTargets.Add(t);
        }
        ComparisonMode = s.RelativePerformanceMode;
        ComparisonZScorePeriod = s.ComparisonZScorePeriod;
        ShowTickerInsteadOfValue = s.ShowTickerInsteadOfValue;

        // --- Opt-in Same-Axis Comparison ---
        ApplyGlobalSameAxisSettings(s);

        // --- Interaction ---
        ShowFloatingTooltip = s.ShowFloatingTooltip;

        // --- Layout & Visuals ---
        ChartMarginTop = s.TopMargin;
        ChartMarginBottom = s.BottomMargin;
        ChartMarginRight = s.RightMargin;
        ChartMarginLeft = s.LeftMargin;
        IsSubWindowVisible = s.IsSubWindowVisible;
        EnableExtendedLookbackForIndicators = s.EnableExtendedLookbackForIndicators;

        // --- Generic / Other ---
        GhostProjectionFontSize = s.GhostProjectionFontSize;
        ShowGhostLabelsOnHoverOnly = s.ShowGhostLabelsOnHoverOnly;
    }

    private void ApplyGlobalSameAxisSettings(Core.Models.Settings.GlobalChartSettings s)
    {
        _isSyncingSameAxisSeries = true;
        try
        {
            SameAxisComparisonSeries.Clear();
            foreach (var item in s.ComparisonSeries)
            {
                if (!string.IsNullOrWhiteSpace(item.Symbol))
                {
                    SameAxisComparisonSeries.Add(new Core.Models.Settings.ComparisonSeriesSettingItem(item.Symbol, item.ChartType));
                }
            }
        }
        finally
        {
            _isSyncingSameAxisSeries = false;
        }

        SameAxisComparisonNormalization = s.ComparisonNormalization is Core.Rendering.ChartNormalizationMode.Index100 or Core.Rendering.ChartNormalizationMode.PercentChange
            ? s.ComparisonNormalization
            : Core.Rendering.ChartNormalizationMode.Index100;
        IsSameAxisComparisonEnabled = s.UseSameAxisComparison;
        SyncSameAxisPrimarySymbol(Symbol);
    }

    private void UpdateColorsFromSettings()
    {
        var s = _chartSettingsManager.Current;

        // --- Candlestick ---
        BullishColor = HsvData.FromHtmlSafe(s.CandlestickBullishColor);
        BearishColor = HsvData.FromHtmlSafe(s.CandlestickBearishColor);
        NeutralColor = HsvData.FromHtmlSafe(s.CandlestickNeutralColor);

        // --- OHLC Bar ---
        OhlcBullishColor = HsvData.FromHtmlSafe(s.OhlcBullishColor);
        OhlcBearishColor = HsvData.FromHtmlSafe(s.OhlcBearishColor);

        // --- Heikin Ashi ---
        HeikinBullishColor = HsvData.FromHtmlSafe(s.HeikinBullishColor);
        HeikinBearishColor = HsvData.FromHtmlSafe(s.HeikinBearishColor);

        // --- Renko ---
        RenkoBullishColor = HsvData.FromHtmlSafe(s.RenkoBullishColor);
        RenkoBearishColor = HsvData.FromHtmlSafe(s.RenkoBearishColor);
        RenkoMultiWaveBullishColor = HsvData.FromHtmlSafe(s.RenkoMultiWaveBullishColor, HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor));
        RenkoMultiWaveBearishColor = HsvData.FromHtmlSafe(s.RenkoMultiWaveBearishColor, HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor));

        // --- P&F ---
        PnfBullishColor = HsvData.FromHtmlSafe(s.PnfBullishColor);
        PnfBearishColor = HsvData.FromHtmlSafe(s.PnfBearishColor);
        PnfBreakoutBullishColor = HsvData.FromHtmlSafe(s.PnfBreakoutBullishColor, HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor));
        PnfBreakoutBearishColor = HsvData.FromHtmlSafe(s.PnfBreakoutBearishColor, HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor));

        // --- Kagi ---
        KagiBullishColor = HsvData.FromHtmlSafe(s.KagiBullishColor);
        KagiBearishColor = HsvData.FromHtmlSafe(s.KagiBearishColor);
        KagiMultiWaveBullishColor = HsvData.FromHtmlSafe(s.KagiMultiWaveBullishColor, HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor));
        KagiMultiWaveBearishColor = HsvData.FromHtmlSafe(s.KagiMultiWaveBearishColor, HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor));

        // --- Three Line Break ---
        ThreeLineBreakBullishColor = HsvData.FromHtmlSafe(s.ThreeLineBreakBullishColor);
        ThreeLineBreakBearishColor = HsvData.FromHtmlSafe(s.ThreeLineBreakBearishColor);
        TlbMultiWaveBullishColor = HsvData.FromHtmlSafe(s.ThreeLineBreakMultiWaveBullishColor, HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor));
        TlbMultiWaveBearishColor = HsvData.FromHtmlSafe(s.ThreeLineBreakMultiWaveBearishColor, HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor));

        // --- Line / Area ---
        LineChartColor = HsvData.FromHtmlSafe(s.LineColor);
        AreaChartColor = HsvData.FromHtmlSafe(s.AreaBaseColor);

        // --- Dot ---
        DotUpColor = HsvData.FromHtmlSafe(s.DotUpColor);
        DotDownColor = HsvData.FromHtmlSafe(s.DotDownColor);
        DotNaturalColor = HsvData.FromHtmlSafe(s.DotNaturalColor);
        DotBaseRadius = s.DotBaseRadius;
        DotShape = s.DotShape;
        DotPriceType = s.DotPriceType;

        // --- Reverse Watch ---
        ReverseWatchPhase1Color = HsvData.FromHtmlSafe(s.ReverseWatchPhase1Color);
        ReverseWatchPhase2Color = HsvData.FromHtmlSafe(s.ReverseWatchPhase2Color);
        ReverseWatchPhase3Color = HsvData.FromHtmlSafe(s.ReverseWatchPhase3Color);
        ReverseWatchPhase4Color = HsvData.FromHtmlSafe(s.ReverseWatchPhase4Color);
        ReverseWatchPhase5Color = HsvData.FromHtmlSafe(s.ReverseWatchPhase5Color);
        ReverseWatchPhase6Color = HsvData.FromHtmlSafe(s.ReverseWatchPhase6Color);
        ReverseWatchPhase7Color = HsvData.FromHtmlSafe(s.ReverseWatchPhase7Color);
        ReverseWatchPhase8Color = HsvData.FromHtmlSafe(s.ReverseWatchPhase8Color);
    }

    private void OnThemeManagerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Core.Theme.IThemeManager.CurrentTheme))
        {
            InvalidateHilbertDiagnostics();
            UpdateColorsFromTheme();
            UpdateColorsFromSettings(); // Settings override theme defaults
            RequestRender(RenderReason.ForceRedraw);
        }
    }

    private void OnComparisonTargetsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        CalculateComparisonDataAsync();
    }

    private void UpdateColorsFromTheme()
    {
        var theme = _themeManager.CurrentTheme;

        // Use dispatcher to ensure properties are updated on UI thread if needed, 
        // but since these are observable properties, staying on current thread (usually UI) is best.
        BullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        BearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        HeikinBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        HeikinBearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        OhlcBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        OhlcBearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        LineChartColor = HsvData.FromIndicatorColor(theme.LineChartLine);
        AreaChartColor = HsvData.FromIndicatorColor(theme.AreaChartFillBase);

        DotUpColor = HsvData.FromIndicatorColor(theme.Bullish);
        DotDownColor = HsvData.FromIndicatorColor(theme.Bearish);
        DotNaturalColor = HsvData.FromIndicatorColor(theme.Neutral);

        RenkoBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        RenkoBearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        PnfBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        PnfBearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        KagiBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        KagiBearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        ThreeLineBreakBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        ThreeLineBreakBearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        // Update RW colors if they are not explicitly customized 
        // (For now, just reset them to match theme-specific logic if desired, 
        // but RW usually has fixed phase colors. Let's stick to base colors for now).
    }



    public ChartViewModel()
    {
        ObjectManager.ReserveAdoptionHost=ReserveDrawingAdoption;
        ObjectManager.ReserveGroupHost=key=>ReserveDrawingAdoption(key,true);
        _messenger = WeakReferenceMessenger.Default;
        _dataService = new StockAnalyzer.Avalonia.Services.MockDataService();
        _dispatcherService = new StockAnalyzer.Avalonia.Services.Mocks.DesignTimeDispatcher();
        _timeFrameManager = new StockAnalyzer.Core.Services.TimeFrameManager(_dataService);
        DialogService = new StockAnalyzer.Avalonia.Services.DialogService();
        _themeManager = new Core.Theme.ThemeManager();
        _chartSettingsManager = new Services.MockChartSettingsManager();
        _analysisPipelineService = new Core.Services.Analysis.AnalysisPipelineService();
        _indicatorFactory = App.Current?.Services?.GetService<Core.Models.Indicators.IIndicatorFactory>();
        _universeSuggestionProvider = null;

        _settings = new Services.MockStockAnalyzerSettings();
        _symbol = _settings.DefaultSymbol;

        Indicators.CollectionChanged += OnIndicatorsCollectionChanged;
        ComparisonTargets.CollectionChanged += OnComparisonTargetsChanged;
        SameAxisComparisonSeries.CollectionChanged += OnSameAxisComparisonSeriesChanged;
        _themeManager.PropertyChanged += OnThemeManagerPropertyChanged;
        ObjectManager.Projections.StatusChanged += OnProjectionStatusChanged;

        ApplyGlobalSameAxisSettings(_chartSettingsManager.Current);
        _chartSettingsManager.SettingsChanged += OnGlobalSettingsChanged;
        if (_performanceProfileService != null)
        {
            _performanceProfileService.ActiveProfileChanged += OnPerformanceProfileChanged;
        }
        FloatingStyleBar = new Chart.FloatingStyleBarViewModel(this);
        OnChartTypeChanged(ChartType);
    }

    [ObservableProperty]
    private int _maxCandleCount = 200;

    [ObservableProperty]
    private int _maxCandleCountStep = 60; // Initial step based on 200 count

    [ObservableProperty]
    private string _newComparisonSymbol = string.Empty;

    // Calendar-based snap targets for Hybrid step calculation
    private static int[] SnapTargets => StockAnalyzer.Avalonia.Common.ChartConstants.ViewportSnapTargets;

    partial void OnMaxCandleCountChanged(int value)
    {
        // Hybrid step calculation based on webai.txt
        // 1. Calculate 25% of current value as base step
        double baseStep = value * 0.25;

        // Minimum step is 20
        if (baseStep < 20)
        {
            MaxCandleCountStep = 20;
        }
        else
        {
            // 3. Find closest snap target (ZeroAllocation: no LINQ or new arrays)
            int closestStep = SnapTargets[0];
            double minDiff = Math.Abs(SnapTargets[0] - baseStep);

            for (int i = 1; i < SnapTargets.Length; i++)
            {
                double diff = Math.Abs(SnapTargets[i] - baseStep);
                if (diff < minDiff)
                {
                    minDiff = diff;
                    closestStep = SnapTargets[i];
                }
            }

            MaxCandleCountStep = closestStep;
        }

        if (IsSyncEnabled && !_isReceivingPeriodSync)
        {
            _messenger.Send(new ChartPeriodChangedMessage(this, value));
        }

        // On Spinner Up/Down, reload data automatically with cache invalidation
        if (ChartType == ChartType.RelativePerformance)
        {
            _ = LoadRelativePerformanceDataAsync();
        }
        else
        {
            _ = LoadDataInternalAsync(true);
        }
    }


    [RelayCommand]
    private void SetCandleCount(string countStr)
    {
        if (int.TryParse(countStr, out int count))
        {
            if (MaxCandleCount == count)
            {
                // If it's the exact same count, manually trigger since OnMaxCandleCountChanged won't fire
                if (IsSyncEnabled)
                {
                    _messenger.Send(new ChartPeriodChangedMessage(this, count));
                }
                _ = LoadDataInternalAsync(true);
            }
            else
            {
                // This triggers OnMaxCandleCountChanged, which now has the load trigger
                MaxCandleCount = count;
            }
        }
    }

    public bool IsKagiPercentageMode => KagiReversalMode == ChartSizingMode.Percentage;
    public bool IsRenkoPercentageMode => RenkoSizingMode == ChartSizingMode.Percentage;

    private async Task LoadRelativePerformanceDataAsync()
    {
        await LoadDataInternalAsync(true);
        // Only trigger comparison alignment after the primary data (Candles) is fully updated
        CalculateComparisonDataAsync();
    }

    private bool CanLoadData() => !IsLoading;

    [RelayCommand(CanExecute = nameof(CanLoadData))]
    public Task LoadDataAsync() => LoadDataInternalAsync(true);

    private int _activeDrawingLoads;
    private long _drawingLoadRequest;
    private async Task LoadDataInternalAsync(bool forceRefresh)
    {
        var request=Interlocked.Increment(ref _drawingLoadRequest);
        if(ObjectManager.Adoption is { } pending)
        {
            var key=(Symbol,SelectedTimeFrame,ChartType);
            await pending.Released;
            if(_isDisposed || request!=Volatile.Read(ref _drawingLoadRequest) || key!=(Symbol,SelectedTimeFrame,ChartType)) return;
        }
        Interlocked.Increment(ref _activeDrawingLoads);
        try { await LoadDataOwnedAsync(forceRefresh); }
        finally { Interlocked.Decrement(ref _activeDrawingLoads); }
    }

    private async Task LoadDataOwnedAsync(bool forceRefresh)
    {
        if (_applyingRlReplay) return;
        ClearRlPresentation();
        LastCrosshairAnchor = null;
        _predictionRequestId++;
        CurrentPrediction = null;
        ClearModelAnalysis();
        PredictionDisplay = null;
        // Cancel any previous load operation
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;

        // Debounce: Wait to ensure no newer requests are queued from rapid UI interactions (e.g. holding Increment)
        try
        {
            await Task.Delay(StockAnalyzer.Avalonia.Common.ChartConstants.DataLoadDebounceDelay, token);
        }
        catch (OperationCanceledException)
        {
            // A newer request superseded this one
            return;
        }

        try
        {
            await _loadLock.WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        long ownedLoadSequence = Interlocked.Increment(ref _ownedLoadSequence);
        bool isLoadingClearedByPostedPublish = false;
        try
        {
            token.ThrowIfCancellationRequested();

            // No symbol (empty Chart:DefaultSymbol on first launch, before the user enters one):
            // there is nothing to fetch, and drawings/cache are keyed by symbol, so skip the whole load.
            if (string.IsNullOrWhiteSpace(Symbol))
            {
                _dispatcherService.Post(static vm =>
                {
                    if (vm._isDisposed || !string.IsNullOrWhiteSpace(vm.Symbol)) return;
                    vm.HasOhlcWarning = false;
                    vm.OhlcWarningText = string.Empty;
                }, this);
                return;
            }

            if (_dispatcherService is { } entryDispatcher && !entryDispatcher.CheckAccess())
            {
                entryDispatcher.Post(static state =>
                {
                    var (vm, sequence) = state;
                    if (!vm._isDisposed && Volatile.Read(ref vm._ownedLoadSequence) == sequence)
                    {
                        vm.IsLoading = true;
                    }
                }, (this, ownedLoadSequence));
            }
            else
            {
                IsLoading = true;
            }

            Core.Services.SymbolLookupSnapshot? lookupSnapshot = null;
            if (_marketDataProvider != null)
            {
                try
                {
                    var availableTickers = await _marketDataProvider.GetAvailableTickersAsync();
                    if (availableTickers != null)
                    {
                        lookupSnapshot = new Core.Services.SymbolLookupSnapshot(availableTickers);
                        _currentLookupSnapshot = lookupSnapshot;
                        (_drawingRepository as Services.Drawing.ChartDrawingRepository)?.SetLookupSnapshot(lookupSnapshot);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.LogDebug(ex, "Failed to load symbol lookup snapshot during chart load.");
                }
            }
            else if (AvailableTickers.Count > 0)
            {
                lookupSnapshot = new Core.Services.SymbolLookupSnapshot(AvailableTickers);
                _currentLookupSnapshot = lookupSnapshot;
                (_drawingRepository as Services.Drawing.ChartDrawingRepository)?.SetLookupSnapshot(lookupSnapshot);
            }

            lookupSnapshot ??= _currentLookupSnapshot;
            using IDisposable? snapshotScope = lookupSnapshot is not null
                ? Core.Services.SymbolLookupSnapshotScope.Enter(lookupSnapshot)
                : null;

            Core.Services.SymbolClassification incomingClassification = lookupSnapshot is not null
                ? lookupSnapshot.Classify(Symbol)
                : (StockAnalyzer.Core.Helpers.SyntheticSymbolParser.TryParse(Symbol, out var fallbackExpr)
                    ? new Core.Services.SymbolClassification(Core.Services.SymbolClassificationKind.Synthetic, fallbackExpr.CanonicalExpression, fallbackExpr)
                    : new Core.Services.SymbolClassification(Core.Services.SymbolClassificationKind.LiteralStored, Symbol, null));

            // --- LIFECYCLE MANAGEMENT: PERSIST DRAWINGS PER SYMBOL+TIMEFRAME ON LOAD ---
            // When loading new data (symbol/timeframe change or refresh), the drawings belonging to
            // the previously-displayed symbol+timeframe are saved (Day/Week/Monthly are independent
            // sets, per drawing persistence design), all in-memory contexts are cleared, and any
            // drawings previously saved for the new symbol+timeframe are restored.
            bool isOutgoingSynthetic = _drawingsOwnerSymbol != null && _drawingsOwnerIsSynthetic;
            bool isIncomingSynthetic = incomingClassification.IsSynthetic;
            string effectiveOwnerSymbol = incomingClassification.Kind != Core.Services.SymbolClassificationKind.Unresolved
                ? incomingClassification.CanonicalSymbol
                : Symbol;
            bool isSameSyntheticOwner = isIncomingSynthetic &&
                !_hasLeftSyntheticOwner &&
                _drawingsOwnerSymbol != null &&
                string.Equals(_drawingsOwnerSymbol, effectiveOwnerSymbol, StringComparison.OrdinalIgnoreCase) &&
                _drawingsOwnerTimeFrame == SelectedTimeFrame;

            if (_drawingRepository != null && _drawingsOwnerSymbol != null && !isOutgoingSynthetic)
            {
                var outgoingSnapshot = ObjectManager.GetSnapshot();
                // A stale instance holds no unsaved edits (every edit persists on commit), so it must not write
                // its outdated state over the newer file another tab saved.
                if (!IsDrawingsStale() && ShouldPersistDrawingsSnapshot(outgoingSnapshot))
                {
                    // Awaited (not fire-and-forget): the Load() for the new symbol/timeframe below
                    // must not race this write, or a quick switch-away-and-back can read a stale/
                    // missing file.
                    await SaveDrawingsIfCurrent(_drawingsOwnerSymbol, _drawingsOwnerTimeFrame, BuildDrawingsPayload(outgoingSnapshot)).Completion;
                }
            }

            if (!isSameSyntheticOwner)
            {
                ReloadDrawingsFromRepository(effectiveOwnerSymbol, SelectedTimeFrame);

                _drawingsOwnerSymbol = effectiveOwnerSymbol;
                _drawingsOwnerIsSynthetic = isIncomingSynthetic;
                _drawingsOwnerTimeFrame = SelectedTimeFrame;
                _hasLeftSyntheticOwner = false;
                UpdateDrawingCoordinator();
            }
            else if (_drawingEditCoordinator == null)
            {
                UpdateDrawingCoordinator();
            }
            // ----------------------------------------------------

            // Optimization: Start AI model loading in background as soon as we know we are loading data
            _ = _predictionService?.InitializeAsync();

            if (forceRefresh)
            {
                _timeFrameManager?.InvalidateCache(Symbol, lookupSnapshot);
            }

            var sourceTimeframe = SelectedTimeFrame;
            var tf = sourceTimeframe.ToCoreTimeFrame();

            // Extended-Lookback (Warm-up) Calculation Control: when enabled and the chart type is
            // eligible (time-series charts + ThreeLineBreak; Renko/Kagi/PointAndFigure calculate on
            // a derived brick/column series and are excluded), fetch extra leading historical bars
            // sized to the largest active single-Period indicator, purely as calculation warm-up.
            int requiredLookback = (EnableExtendedLookbackForIndicators && ExtendedLookbackHelper.IsEligibleChartType(ChartType))
                ? ExtendedLookbackHelper.CalculateRequiredLookback(Indicators, tf, applyTimeframeScaling: IndicatorTimeframePolicy.IsApplicable(ChartType))
                : 0;
            int sourceCap = MaxCandleCount;
            int fetchCount = sourceCap + requiredLookback;

            object? sourceProvider = (object?)_timeFrameManager ?? _dataService;
            string sourceSymbol = Symbol;
            var batch = _timeFrameManager is ITimeFrameSourceCutoff capable
                ? await Task.Run(() =>
                {
                    using IDisposable? bgScope = lookupSnapshot is not null
                        ? Core.Services.SymbolLookupSnapshotScope.Enter(lookupSnapshot) : null;
                    return capable.GetCandlesWithSourceCutoffAsync(sourceSymbol, tf, fetchCount, token);
                }, token) : default(CandleBatchWithSourceCutoff?);
            var data = batch?.Candles ?? (_timeFrameManager != null
                ? await Task.Run(() =>
                {
                    using IDisposable? bgScope = lookupSnapshot is not null
                        ? Core.Services.SymbolLookupSnapshotScope.Enter(lookupSnapshot)
                        : null;
                    return _timeFrameManager.GetCandlesAsync(sourceSymbol, tf, fetchCount, token);
                }, token)
                : await Task.Run(() =>
                {
                    using IDisposable? bgScope = lookupSnapshot is not null
                        ? Core.Services.SymbolLookupSnapshotScope.Enter(lookupSnapshot)
                        : null;
                    return _dataService.LoadCandlesAsync(sourceSymbol, tf, fetchCount);
                }, token));

            token.ThrowIfCancellationRequested();

            // Zero Allocation / Batch Update Optimization:
            // Pre-allocate a fixed array and perform an atomic swap on the UI thread.
            var candleCount = data.Count;
            var newCandles = new CoreCandleData[candleCount];
            for (int i = 0; i < candleCount; i++)
            {
                var c = data[i];
                newCandles[i] = new CoreCandleData(c.Time, c.Open, c.High, c.Low, c.Close, (long)c.Volume);
            }

            string? ohlcWarning = null;
            if (_quarantineStore is not null)
            {
                try
                {
                    Core.Services.OhlcQuarantineStatus qStatus = await _quarantineStore.EvaluateSymbolAsync(sourceSymbol, token);
                    if (qStatus.IsQuarantined && qStatus.Entry is { } entry)
                    {
                        string qTemplate = Services.LocalizationManager.Instance["Chart_OhlcQuarantineWarning_Format"]
                            ?? "OHLCV warning ({0}): {1} invalid bar(s), {2} non-monotonic timestamp(s) (first: {3}). Re-fetch data before evaluation.";
                        ohlcWarning = string.Format(System.Globalization.CultureInfo.CurrentCulture, qTemplate,
                            entry.Symbol, entry.InvalidBarCount, entry.NonMonotonicBarCount, entry.FirstInvalidDate ?? "-");
                    }
                }
                catch (Core.Services.QuarantineManifestCorruptException ex)
                {
                    ohlcWarning = ex.Message;
                }
            }

            if (ohlcWarning is null && data.Count > 0)
            {
                CandleInvariant.CandleSeriesDiagnostics diag = CandleInvariant.DiagnoseSeries(sourceSymbol, data);
                if (diag.HasIssues)
                {
                    string wTemplate = Services.LocalizationManager.Instance["Chart_OhlcQuarantineWarning_Format"]
                        ?? "OHLCV warning ({0}): {1} invalid bar(s), {2} non-monotonic timestamp(s) (first: {3}). Re-fetch data before evaluation.";
                    ohlcWarning = string.Format(System.Globalization.CultureInfo.CurrentCulture, wTemplate,
                        sourceSymbol, diag.InvalidBarCount, diag.NonMonotonicBarCount, diag.FirstInvalidTimestamp?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "-");
                }
            }

            // The rendered/scrollable range always stays exactly MaxCandleCount bars (never shows
            // extra candles); any surplus leading bars (fewer than requested if the data source has
            // less history, e.g. a recent IPO) are kept only for indicator warm-up input.
            int actualExtraLookback = Math.Max(0, candleCount - sourceCap);
            CoreCandleData[] renderedCandles = actualExtraLookback > 0
                ? newCandles[actualExtraLookback..]
                : newCandles;
            CoreCandleData[]? extendedCandlesForCalc = actualExtraLookback > 0 ? newCandles : null;

            var dispatcher = _dispatcherService;
            var predictionSymbol = sourceSymbol;
            var predictionTimeframe = sourceTimeframe;
            var publishState = (vm: this, candles: renderedCandles, extendedCandles: extendedCandlesForCalc, extraLookback: actualExtraLookback,
                symbol: predictionSymbol, timeframe: predictionTimeframe, cap: sourceCap, loadedFrame: tf, provider: sourceProvider,
                cutoff: batch?.LastSourceDailyTimestamp, ohlcWarningText: ohlcWarning, loadToken: token);

            static void ApplyPublishedLoadResult((ChartViewModel vm, CoreCandleData[] candles, CoreCandleData[]? extendedCandles, int extraLookback,
                string symbol, TimeframeType timeframe, int cap, TimeFrame loadedFrame, object? provider, DateTime? cutoff, string? ohlcWarningText, CancellationToken loadToken) state)
            {
                var (vm, candles, extendedCandles, extraLookback, symbol, timeframe, cap, loadedFrame, provider, cutoff, ohlcWarningText, loadToken) = state;
                if (vm._isDisposed || loadToken.IsCancellationRequested || vm.Symbol != symbol
                    || vm.SelectedTimeFrame != timeframe || vm.MaxCandleCount != cap) return;

                vm.OhlcWarningText = ohlcWarningText ?? string.Empty;
                vm.HasOhlcWarning = !string.IsNullOrEmpty(ohlcWarningText);

                // Clear stale indicators immediately to prevent ghosting, and BEFORE the candles are published: the change notification of Candles rebuilds the snapshot, and the
                // future offset of the chart is derived from the length of the indicator series against the candle count, which is meaningless for the results of the previous symbol.
                vm.IndicatorResults = null;
                // This array was allocated, filled and transferred by this load; no writer revisits it.
                // Publish read-only ownership without a second history allocation.
                IReadOnlyList<CoreCandleData> published = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(candles);
                vm._canonicalDailyLoaded = loadedFrame == TimeFrame.D1 && timeframe.ToCoreTimeFrame() == loadedFrame ? (published, symbol) : null;
                vm._loadedFullHistoryWindow = provider is not null && timeframe.ToCoreTimeFrame() == loadedFrame
                    ? (published, symbol, loadedFrame, provider) : null;
                vm._loadedSource = (published, cutoff, symbol, timeframe, cap);
                vm._extendedCalculationCandles = extendedCandles;
                vm._extendedLookbackBarCount = extraLookback;
                vm.Candles = published;
                vm.DataRevision++;
                vm.MonitoringObservationTask = vm.StartRefreshMonitoring(symbol, timeframe, candles, loadToken);
                var predictionRequestId = vm._predictionRequestId;
                var predictionRevision = vm.DataRevision;
                vm.PredictionUpdateTask = Task.Run(() => vm.UpdatePredictionAsync(candles, symbol, timeframe,
                    predictionRevision, predictionRequestId, loadToken), loadToken);

                // Drawing tools with expensive-ish per-candle derived state (regression
                // fit, spline point extraction, volume histogram) defer computing it out
                // of their constructor into Recalculate(), which every interactive path
                // (creation, drag-then-release) remembers to call. ChartObjectManager.
                // LoadSnapshot() (used above to restore drawings for this symbol/
                // timeframe) only restores Points[] via JSON deserialization and never
                // calls Recalculate(), so a restored object's derived state stays
                // permanently empty until the user happens to drag it. For
                // RangeSplineObject this made HitTest() (which early-returns false when
                // its extracted points are empty) fail, so the restored object couldn't
                // even be selected -- let alone dragged or deleted -- until touched.
                RecalculateRestoredDeferredComputationObjects(vm.ObjectManager, candles, vm.IndicatorResults, vm.Indicators, vm.Symbol, vm.GetConfiguredDslExecutionOps());
                vm.RefreshRelativePerformanceLineDrawingsAsync();
                vm.RequestRender(RenderReason.DataChanged);

                if (vm.Candles.Count > 0)
                {
                    vm.CurrentPrice = vm.Candles[vm.Candles.Count - 1].Close;
                }

                if (vm.IsKagiChart || vm.ChartType == ChartType.Renko || vm.ChartType == ChartType.PointAndFigure)
                {
                    vm.UpdateChartData();
                }
                else
                {
                    // Recalculate indicators after data is fully updated
                    vm.CalculateIndicatorsAsync();
                }

                // Recalculate comparison data if in RelativePerformance mode
                // This is critical for startup: comparison targets are restored before candle data loads,
                // so earlier CalculateComparisonDataAsync calls fail with empty data.
                if (vm.ChartType == ChartType.RelativePerformance)
                {
                    vm.CalculateComparisonDataAsync();
                }
            }

            if (dispatcher is not null && !dispatcher.CheckAccess())
            {
                isLoadingClearedByPostedPublish = true;
                dispatcher.Post(static state =>
                {
                    try
                    {
                        ApplyPublishedLoadResult(state.PublishState);
                    }
                    finally
                    {
                        if (!state.PublishState.vm._isDisposed && Volatile.Read(ref state.PublishState.vm._ownedLoadSequence) == state.Sequence)
                        {
                            state.PublishState.vm.IsLoading = false;
                        }
                    }
                }, (PublishState: publishState, Sequence: ownedLoadSequence));
            }
            else
            {
                ApplyPublishedLoadResult(publishState);
            }
        }
        catch (OperationCanceledException)
        {
            // Timeframe switch or rapid input cancelled this load - expected behavior
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to load data for symbol {Symbol}", Symbol);
            _dispatcherService?.Post(static state =>
            {
                var (vm, loadToken) = state;
                if (vm._isDisposed || loadToken.IsCancellationRequested) return;
                vm.HasOhlcWarning = false;
                vm.OhlcWarningText = string.Empty;
            }, (this, token));
        }
        finally
        {
            try
            {
                if (!isLoadingClearedByPostedPublish)
                {
                    if (_dispatcherService is { } dispatcher && !dispatcher.CheckAccess())
                    {
                        dispatcher.Post(static state =>
                        {
                            var (vm, sequence) = state;
                            if (!vm._isDisposed && Volatile.Read(ref vm._ownedLoadSequence) == sequence)
                            {
                                vm.IsLoading = false;
                            }
                        }, (this, ownedLoadSequence));
                    }
                    else
                    {
                        IsLoading = false;
                    }
                }
            }
            finally
            {
                _loadLock.Release();
            }
        }
    }

    /// <summary>
    /// Recalculates the derived state of drawing objects whose expensive-ish per-candle
    /// computation (regression fit, spline point extraction, volume histogram, pattern
    /// detection) is deferred out of their constructor into Recalculate(). Called after
    /// restoring drawings via ObjectManager.LoadSnapshot(), which only restores Points[]
    /// and never triggers this, so a restored object's derived state would otherwise stay
    /// empty until the user happens to drag it. Covers every object type handled by
    /// <see cref="Drawing.DeferredComputationRecalculator"/> (RegressionTrendObject /
    /// RangeSplineObject / FixedRangeVolumeProfileObject / KalmanFilterProjectionObject /
    /// HarmonicPatternObject / AutoElliottWaveObject / GeometricPatternObject).
    /// </summary>
    private int? GetConfiguredDslExecutionOps()
    {
        var resources = _performanceProfileService?.ResolveEffectiveResources();
        return resources is null ? null : Core.Calculator.CalculatorLimits.ResolveMaxExecutionOps(resources);
    }

    private static void RecalculateRestoredDeferredComputationObjects(Drawing.ChartObjectManager objectManager, IReadOnlyList<CoreCandleData> candles, IReadOnlyDictionary<string, IIndicatorResult>? indicatorResults = null, IReadOnlyList<CoreIndicatorSettings>? indicatorSettings = null, string symbol = "", int? maxDslExecutionOps = null)
    {
        if (candles.Count == 0) return;

        var context = new Drawing.DrawingCalculationContext(candles, indicatorResults, indicatorSettings, symbol, maxDslExecutionOps);
        foreach (var obj in objectManager.Objects)
        {
            Drawing.DeferredComputationRecalculator.TryRecalculate(obj, context);
        }
    }

    /// <summary>
    /// Reloads data when the selected timeframe changes.
    /// Cancels any in-progress load to prevent stale data.
    /// </summary>
    private void OnSelectedTimeFrameChanged(TimeframeType value)
    {
        DisableMainVisibleStartOnTimeframeChange();
        InvalidateHilbertDiagnostics();
        ClearIndicatorSoftWarning();
        if (!_applyingRlReplay) ClearRlPresentation();
        _predictionRequestId++;
        CurrentPrediction = null;
        ClearModelAnalysis();
        PredictionDisplay = null;
        if (IsSyncEnabled && !_isReceivingTimeframeSync)
        {
            _messenger.Send(new ChartTimeframeChangedMessage(this, value));
        }
        if (!_applyingRlReplay) _ = LoadDataInternalAsync(true);
        if (ChartType == ChartType.RelativePerformance)
        {
            CalculateComparisonDataAsync();
        }
    }


    [RelayCommand]
    private void SetChartType(string typeName)
    {
        if (System.Enum.TryParse<ChartType>(typeName, out var type))
        {
            ChartType = type;
        }
    }

    [RelayCommand]
    private void SetTimeframe(string timeframeName)
    {
        if (System.Enum.TryParse<TimeframeType>(timeframeName, out var timeframe))
        {
            SelectedTimeFrame = timeframe;
        }
    }


    // Dynamic Future Offset
    [ObservableProperty]
    private int _requiredFutureOffset = 0; // No default buffer; expanded dynamically by RecalculateFutureOffset

    public void RecalculateFutureOffset()
    {
        // Allow scrolling into future by default (approx 20 candles or user preference)
        // P&F Fixed: Add default right margin for P&F to allow 45-degree trendline projections
        // and prevent overlap with Y-axis labels.
        // TLB Fixed: Add default right margin so the latest block isn't hidden by the right edge.
        int maxOffset = 0;

        foreach (var indicator in Indicators)
        {
            // Indicators whose output extends past the last candle (e.g. the Ichimoku Kumo) declare how far; the margin follows the parameter.
            int projection = indicator.ParameterObject?.GetFutureProjectionBars() ?? 0;
            if (projection > 0)
            {
                maxOffset = System.Math.Max(maxOffset, projection + StockAnalyzer.Core.ChartConstants.FutureProjectionBuffer);
            }

            // Allow scrolling based on generic Offset property
            if (indicator.Offset > 0)
            {
                maxOffset = System.Math.Max(maxOffset, indicator.Offset + 1);
            }
        }
        RequiredFutureOffset = maxOffset;
    }

    // ZeroAllocation Kagi Integration
    [ObservableProperty]
    private StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? _kagiDataAdapter;

    [ObservableProperty]
    private StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? _renkoDataAdapter;

    [ObservableProperty]
    private StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? _pnfDataAdapter;

    partial void OnKagiDataAdapterChanged(StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? value) => CalculateIndicatorsAsync();
    partial void OnRenkoDataAdapterChanged(StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? value) => CalculateIndicatorsAsync();
    partial void OnPnfDataAdapterChanged(StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? value) => CalculateIndicatorsAsync();

    [ObservableProperty]
    private decimal _maxPrice = 1000m;

    [ObservableProperty]
    private decimal _minPrice = 0m;

    [ObservableProperty]
    private int? _threeLineBreakCount;

    public bool IsKagiChart => ChartType == ChartType.Kagi;

    private void OnChartTypeChanging(ChartType oldValue, ChartType newValue)
    {
        if (oldValue is ChartType.ReverseWatch or ChartType.RelativePerformance or ChartType.Invisible
            || newValue is ChartType.ReverseWatch or ChartType.RelativePerformance or ChartType.Invisible)
        {
            ResetMainYScale();
            ResetAllPanelYScales();
        }
    }

    private void OnChartTypeChanged(ChartType value)
    {
        InvalidateHilbertDiagnostics();
        OnPropertyChanged(nameof(CanUseManualYScale));
        ToggleAutoYScaleCommand.NotifyCanExecuteChanged();
        if (_dispatcherService is not null) AttentionHeatmap.SetChartType(value);
        var caps = Core.Models.ChartTypeCapabilitiesRegistry.Get(value);
        CanToggleIndicators = caps.CanToggleIndicators;

        _displayModeSubject?.OnNext(value);

        // Switch drawing object context and partitioned layers based on the new chart type.
        var newContext = GetContextType(value);
        if (newContext != _currentContextType)
        {
            var carriedHud = CaptureInformationHud();
            var detachedInfo = ObjectManager.DetachInformationObject();
            if (detachedInfo != null)
            {
                LayerService.RemoveObjectFromLayer(detachedInfo.Id);
                ObjectManager.RetireDetachedObject(detachedInfo);
            }

            _contextLayersStore[_currentContextType] = LayerService.GetAllLayers().ToList();
            ObjectManager.SwitchContext(newContext);
            _currentContextType = newContext;

            if (_contextLayersStore.TryGetValue(newContext, out var storedLayers))
            {
                LayerService.InitializeLayers(storedLayers);
            }
            else
            {
                LayerService.InitializeLayers(null);
            }

            if (carriedHud != null)
            {
                ApplyInformationHud(carriedHud);
            }

            UpdateDrawingCoordinator();
        }
        else
        {
            ObjectManager.SwitchContext(newContext);
            if (ObjectManager.InformationObject is { } sameCtxInfo)
            {
                sameCtxInfo.Snapshot = null;
            }
        }

        if (value == ChartType.RelativePerformance)
        {
            CalculateComparisonDataAsync();
        }
        else if (value.IsTimeBased() && Candles.Count > 0)
        {
            RefreshRelativePerformanceLineDrawingsAsync();
        }

        if (IsSameAxisComparisonEnabled)
        {
            if (!IsSupportedSameAxisChartType(value))
            {
                Interlocked.Increment(ref _sameAxisComparisonCalcId);
                SetSameAxisComparisonPrepared(null);
                IndicatorSoftWarningText = "INCOMPATIBLE_AXIS_KIND: Same-axis comparison requires a time-domain chart type.";
                HasIndicatorSoftWarning = true;
            }
            else
            {
                if (IndicatorSoftWarningText.StartsWith("INCOMPATIBLE_AXIS_KIND", StringComparison.Ordinal))
                {
                    ClearIndicatorSoftWarning();
                }

                _ = CalculateSameAxisComparisonDataAsync();
            }
        }

        if (value == ChartType.Renko || value == ChartType.Kagi || value == ChartType.PointAndFigure || value == ChartType.ThreeLineBreak)
        {
            UpdateChartData();
        }

        if (value != ChartType.Renko && value != ChartType.Kagi && value != ChartType.PointAndFigure)
        {
            // Recalculate indicators on chart type change if not deferred by adapter updates.
            // Index-based charts (Kagi, Renko, etc.) compute indicators against their converted blocks (~30 items),
            // while time-series charts use raw candles (~200+ items). Without recalculation on every transition,
            // switching Kagi->Candlestick leaves stale 30-point results, causing indicator lines to stop early.
            CalculateIndicatorsAsync();
        }

        RequestRender(RenderReason.DataChanged);
    }

    // Trigger update when candles change
    partial void OnCandlesChanged(IReadOnlyList<CoreCandleData> value)
    {
        InvalidateHilbertDiagnostics();
        if (_isDisposed) return;

        _spiralAnalysisDataSource?.SetCandles(value);

        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(CanUseManualYScale));
        ToggleAutoYScaleCommand.NotifyCanExecuteChanged();

        if (value == null || value.Count == 0)
        {
            ResetMainYScale();
            ResetAllPanelYScales();
            // Clear indicators and state when data is empty; a pending result must not restore old proof.
            Interlocked.Increment(ref _indicatorCalcId);
            _indicatorCalcCts?.Cancel();
            PeriodSettings.ClearCalculationProof();
            IndicatorResults = null;
            CurrentPrice = 0;
            return;
        }

        UpdateChartData();
        if (ChartType != ChartType.Renko && ChartType != ChartType.Kagi && ChartType != ChartType.PointAndFigure)
        {
            CalculateIndicatorsAsync();
        }

        if (ChartType == ChartType.RelativePerformance)
        {
            CalculateComparisonDataAsync();
        }
    }

    internal TypedChartExportGeneration? GetTypedBlockExportGeneration(ChartType expectedType,
        StockAnalyzer.ZeroAllocation.ChartSegmentAdapter? adapter)
    {
        var generation = _typedBlockExportGeneration;
        return !_isDisposed && generation is not null && generation.Generation == _chartUpdateId
            && generation.Spec.ChartType == expectedType
            && ReferenceEquals(generation.SourceIdentity, Candles)
            && ReferenceEquals(generation.Adapter, adapter) ? generation : null;
    }

    private void UpdateChartData()
    {
        var currentId = Interlocked.Increment(ref _chartUpdateId);
        _chartUpdateCts?.Cancel();
        _chartUpdateCts?.Dispose();
        _chartUpdateCts = new CancellationTokenSource();
        var token = _chartUpdateCts.Token;

        // Capture necessary state for background thread
        var chartType = ChartType;
        var candles = Candles;
        var strategyFactory = _strategyFactory;
        var dispatcher = _dispatcherService;

        if (candles == null || candles.Count == 0 || strategyFactory == null)
        {
            _typedBlockExportGeneration = null;
            KagiDataAdapter = null;
            RenkoDataAdapter = null;
            PnfDataAdapter = null;
            return;
        }

        Task.Run(async () =>
        {
            try
            {
                // Debounce to prevent flickering during rapid parameter changes
                await Task.Delay(100, token);

                var strategy = strategyFactory.GetStrategy(chartType);
                if (strategy == null) return;

                // Build parameters (This must be thread-safe or captured)
                // Note: Build() might access ViewModel properties. For safety, we should ideally capture them or run Build on UI thread.
                // Since this is a Minimal Fix, we'll assume Build is safe or handle it if it fails.
                var parameters = StockAnalyzer.Avalonia.Services.ChartParameterBuilder.Build(chartType, this);

                // Record the accepted source generation, but do not duplicate a history for an unopened export.
                var result = strategy.Calculate(candles, parameters);
                token.ThrowIfCancellationRequested();
                var typed = result.Adapter is ChartSegmentAdapter adapter
                    ? new TypedChartExportGeneration(
                        new StockAnalyzer.Core.Rendering.ResolvedChartRenderSpec(
                            chartType, StockAnalyzer.Core.Rendering.ChartRenderAxisKind.Index,
                            Sizing: new(parameters.Mode, parameters.ManualSize, parameters.Percentage,
                                parameters.AtrPeriod, parameters.AtrMultiplier, (ChartRoundingMode)parameters.RoundingMode,
                                (AutoFallbackMode)parameters.FallbackMode),
                            Reversal: chartType == ChartType.Renko ? parameters.RenkoReversal
                                : chartType == ChartType.PointAndFigure ? parameters.PnfReversal : null,
                            ParameterOrigin: "GuiSnapshot"),
                        candles)
                    {
                        Generation = currentId,
                        EffectiveSize = result.EffectiveSize,
                        StrategyParameters = parameters,
                        Adapter = adapter,
                        SourceIdentity = candles,
                        Lifetime = token,
                        SourceOwner = this,
                        CanPublish = () => !_isDisposed && !token.IsCancellationRequested
                            && ChartType == chartType && ReferenceEquals(Candles, candles),
                    }
                    : null;

                dispatcher.Post<(ChartViewModel vm, int id, ChartStrategyResult result, TypedChartExportGeneration? typed,
                    ChartType chartType, IReadOnlyList<CoreCandleData> source, CancellationToken token)>(static (state) =>
                {
                    var (vm, id, res, generation, calculatedType, source, calculationToken) = state;
                    if (vm._isDisposed || id != vm._chartUpdateId || calculationToken.IsCancellationRequested
                        || vm.ChartType != calculatedType || !ReferenceEquals(vm.Candles, source)) return;

                    vm._typedBlockExportGeneration = generation;

                    // Update type-specific adapters
                    if (vm.ChartType == ChartType.Kagi)
                    {
                        vm.KagiDataAdapter = res.Adapter as ChartSegmentAdapter;
                        vm.EffectiveKagiReversalAmount = res.EffectiveSize;
                    }
                    else if (vm.ChartType == ChartType.Renko)
                    {
                        vm.RenkoDataAdapter = res.Adapter as ChartSegmentAdapter;
                        vm.EffectiveRenkoBrickSize = res.EffectiveSize;
                    }
                    else if (vm.ChartType == ChartType.PointAndFigure)
                    {
                        vm.PnfDataAdapter = res.Adapter as ChartSegmentAdapter;
                        vm.EffectivePnfBoxSize = res.EffectiveSize;
                    }

                    if (res.Adapter != null)
                    {
                        var count = res.Adapter.Count;
                        if (vm.VisibleStartIndex >= count)
                        {
                            vm.VisibleStartIndex = System.Math.Max(0, count - vm.VisibleCandleCount);
                        }

                        var (max, min) = res.Adapter.GetPriceRange();
                        vm.MaxPrice = max;
                        vm.MinPrice = min;
                    }

                    vm.RequestRender(RenderReason.DataChanged);
                }, (this, currentId, result, typed, chartType, candles, token));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Async Chart Update Error: {ex.Message}");
            }
        }, token);
    }

    /// <summary>
    /// Centers the visible chart range on <paramref name="anchorDate"/> for the currently loaded
    /// <see cref="Candles"/> series (spec section 6.2 - Note-to-chart navigation). Resolves the
    /// nearest matching candle via <see cref="ChartAnchorDateResolver"/> (exact date match, or the
    /// nearest earlier trading day, or the nearest later one), then sets
    /// <see cref="VisibleStartIndex"/> to <c>AnchorIndex - VisibleCandleCount / 2</c>, clamped to
    /// the series bounds so the range never runs past either end.
    /// </summary>
    /// <returns>
    /// True if a candle was resolved and <see cref="VisibleStartIndex"/> was updated; false when
    /// no candles are loaded (caller should wait for data loading to finish before calling this,
    /// per spec section 6.2's "Handling unloaded periods").
    /// </returns>
    public bool JumpToAnchorDate(DateTime anchorDate, TimeFrame timeframe)
    {
        if (Candles is null || Candles.Count == 0)
        {
            return false;
        }

        // ChartAnchorDateResolver operates on the shared Core CandleData type; Candles here is the
        // Avalonia-side CoreCandleData record (structurally identical OHLCV fields, but a distinct
        // type), so a one-off mapping is needed. This is a user-initiated, once-per-click
        // navigation action, not part of the Skia render loop, so the Zero-Allocation rendering
        // invariant does not apply.
        var coreCandles = Candles
            .Select(c => new StockAnalyzer.Core.Models.CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume))
            .ToList();

        var anchorIndex = ChartAnchorDateResolver.Resolve(coreCandles, anchorDate, timeframe);
        if (anchorIndex is null)
        {
            return false;
        }

        var maxStartIndex = Math.Max(0, Candles.Count - VisibleCandleCount);
        var centeredStartIndex = anchorIndex.Value - (VisibleCandleCount / 2);
        VisibleStartIndex = Math.Clamp(centeredStartIndex, 0, maxStartIndex);
        return true;
    }

    // Trigger update when parameters change
    partial void OnKagiReversalModeChanged(ChartSizingMode value) => UpdateChartData();
    partial void OnKagiReversalAmountChanged(decimal value) => UpdateChartData();
    partial void OnKagiAtrMultiplierChanged(decimal value) => UpdateChartData();
    partial void OnKagiAtrPeriodChanged(int value) => UpdateChartData();
    partial void OnKagiReversalPercentChanged(decimal value) => UpdateChartData();
    partial void OnKagiRoundingModeChanged(int value) => UpdateChartData();
    partial void OnKagiFallbackModeChanged(int value) => UpdateChartData();
    partial void OnKagiShowMultiWavePatternsChanged(bool value) { UpdateChartData(); RequestRender(RenderReason.VisualChanged); }
    partial void OnKagiMultiWaveMaxLinesChanged(int value) => RequestRender(RenderReason.VisualChanged);
    partial void OnKagiShowGhostProjectionsChanged(bool value) { UpdateChartData(); RequestRender(RenderReason.VisualChanged); }
    partial void OnKagiLineThicknessChanged(float value) => RequestRender(RenderReason.VisualChanged);
    partial void OnKagiGhostProjectionFontSizeChanged(float value) => RequestRender(RenderReason.VisualChanged);
    partial void OnKagiShowGhostLabelsOnHoverOnlyChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    // Trigger update for Renko/P&F parameters
    partial void OnRenkoSizingModeChanged(ChartSizingMode value)
    {
        OnPropertyChanged(nameof(IsRenkoPercentageMode));
        UpdateChartData();
    }
    partial void OnRenkoBrickSizeChanged(decimal value) => UpdateChartData();
    partial void OnRenkoBrickPercentChanged(decimal value) => UpdateChartData();
    partial void OnRenkoAtrMultiplierChanged(decimal value) => UpdateChartData();
    partial void OnRenkoAtrPeriodChanged(int value) => UpdateChartData();
    partial void OnRenkoReversalChanged(int value) => UpdateChartData();
    partial void OnRenkoRoundingModeChanged(int value) => UpdateChartData();
    partial void OnRenkoFallbackModeChanged(int value) => UpdateChartData();
    partial void OnRenkoShowMultiWavePatternsChanged(bool value) { UpdateChartData(); RequestRender(RenderReason.VisualChanged); }
    partial void OnRenkoMultiWaveMaxLinesChanged(int value) => RequestRender(RenderReason.VisualChanged);
    partial void OnRenkoShowGhostProjectionsChanged(bool value) { UpdateChartData(); RequestRender(RenderReason.VisualChanged); }
    partial void OnRenkoGhostProjectionFontSizeChanged(float value) => RequestRender(RenderReason.VisualChanged);
    partial void OnRenkoShowGhostLabelsOnHoverOnlyChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    partial void OnPnfSizingModeChanged(ChartSizingMode value) => UpdateChartData();
    partial void OnPnfBoxSizeChanged(decimal value) => UpdateChartData();
    partial void OnPnfAtrMultiplierChanged(decimal value) => UpdateChartData();
    partial void OnPnfAtrPeriodChanged(int value) => UpdateChartData();
    partial void OnPnfReversalChanged(int value) => UpdateChartData();
    partial void OnPnfShowDoubleBreakoutChanged(bool value) => UpdateChartData();
    partial void OnPnfShowTripleBreakoutChanged(bool value) => UpdateChartData();
    partial void OnPnfShowTrendlineBreakoutChanged(bool value) => UpdateChartData();
    partial void OnPnfShowTriangleBreakoutChanged(bool value) => UpdateChartData();
    partial void OnPnfShowCatapultBreakoutChanged(bool value) => UpdateChartData();
    partial void OnPnfShowMultiWavePatternsChanged(bool value) { UpdateChartData(); RequestRender(RenderReason.VisualChanged); }
    partial void OnPnfMultiWaveMaxLinesChanged(int value) => RequestRender(RenderReason.VisualChanged);
    partial void OnPnfShowGhostProjectionsChanged(bool value) { UpdateChartData(); RequestRender(RenderReason.VisualChanged); }
    partial void OnPnfBoxPercentChanged(decimal value) => UpdateChartData();
    partial void OnPnfRoundingModeChanged(int value) => UpdateChartData();
    partial void OnPnfFallbackModeChanged(int value) => UpdateChartData();
    partial void OnPnfGhostProjectionFontSizeChanged(float value) => RequestRender(RenderReason.VisualChanged);
    partial void OnPnfShowGhostLabelsOnHoverOnlyChanged(bool value) => RequestRender(RenderReason.VisualChanged);

    public void OnDrawingFinished(IChartObject obj)
    {
        if (_isDisposed || Drawing.ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(obj, LayerService)) return;

        if (obj is Drawing.Objects.DtwProjectionObject dtwObj)
        {
            // The user finished drawing the DTW projection box.
            // Increment the request ID and cancel any in-flight search CTS.
            var currentRequestId = Interlocked.Increment(ref _dtwRequestIdCounter);
            var cancellationToken = CancelAndReplaceDtwCts();
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            // Start the ML search using the selected timeframe. Use Task.Run to prevent UI deadlock/freeze during Python initialization.
            Task.Run(() => ExecuteDtwSearchAsync(dtwObj, currentRequestId, cancellationToken), cancellationToken);
        }
        else if (obj is Drawing.RelativePerformanceLineObject relLine)
        {
            relLine.Recalculate(_candles, Symbol);
            RequestRender(RenderReason.DataChanged);
            if (ChartType.IsTimeBased() && ChartType != ChartType.RelativePerformance && relLine.ComparisonSymbols.Count > 0)
            {
                RefreshRelativePerformanceLineDrawingsAsync();
            }
        }
        else if (_candles != null && _candles.Count > 0 && IsHeavyDeferredDrawingObject(obj))
        {
            ScheduleSingleObjectRecalculation(obj, _candles, SelectedTimeFrame.ToTimeSpan());
        }
    }

    private int GetAsyncOffloadThreshold()
        => _performanceProfileService?.ResolveEffectiveResources().AsyncOffloadThresholdElements.Value ?? 1_024;

    private (long Generation, CancellationToken Token) BeginDeferredRecalculationWork()
    {
        var nextCts = new CancellationTokenSource();
        var prevCts = Interlocked.Exchange(ref _deferredRecalcCts, nextCts);
        if (prevCts != null)
        {
            try { prevCts.Cancel(); } catch (ObjectDisposedException) { }
            prevCts.Dispose();
        }
        long generation = Interlocked.Increment(ref _deferredRecalcGeneration);
        if (_isDisposed)
        {
            nextCts.Cancel();
        }
        return (generation, nextCts.Token);
    }

    private static bool IsBoundedSsaDrawing(Drawing.IChartObject obj) =>
        obj is Drawing.Objects.SsaMultiComponentObject or Drawing.Objects.SsaProjectionObject or Drawing.Objects.SsaSupportResistanceObject;

    private static Drawing.Objects.SsaPreparedRequest? PrepareSsaDrawing(Drawing.IChartObject obj,
        IReadOnlyList<CoreCandleData> candles, Drawing.Objects.SsaRequestScheduling scheduling) => obj switch
    {
        Drawing.Objects.SsaMultiComponentObject multi => multi.PrepareBoundedRequest(candles, scheduling),
        Drawing.Objects.SsaProjectionObject projection => projection.PrepareBoundedRequest(candles, scheduling),
        Drawing.Objects.SsaSupportResistanceObject support => support.PrepareBoundedRequest(candles, scheduling),
        _ => null
    };

    private bool TryPublishSsaDrawing(Drawing.Objects.SsaPreparedRequest request, IReadOnlyList<CoreCandleData> original,
        string symbol, TimeframeType timeframe)
    {
        return !_isDisposed && ReferenceEquals(Candles, original) && Symbol == symbol && SelectedTimeFrame == timeframe
            && ObjectManager.Objects.Contains(request.Owner) && request.TryPublish();
    }

    internal void ScheduleDeferredRecalculations(
        IReadOnlyList<Drawing.IChartObject> objects,
        IReadOnlyList<CoreCandleData> candles,
        IReadOnlyDictionary<string, IIndicatorResult>? indicatorResults,
        IReadOnlyList<CoreIndicatorSettings>? indicatorSettings,
        string symbol)
    {
        if (objects.Count == 0 || candles.Count == 0 || _isDisposed) return;

        int threshold = GetAsyncOffloadThreshold();
        bool shouldOffload = candles.Count >= threshold;
        if (!shouldOffload)
        {
            for (int i = 0; i < objects.Count; i++)
            {
                if (ShouldOffloadDeferredObject(objects[i], candles.Count, threshold))
                {
                    shouldOffload = true;
                    break;
                }
            }
        }

        if (!shouldOffload)
        {
            var context = new Drawing.DrawingCalculationContext(candles, indicatorResults, indicatorSettings, symbol, GetConfiguredDslExecutionOps());
            var synchronousTimeframe = SelectedTimeFrame;
            foreach (var obj in objects)
            {
                if (Drawing.DrawingPinPolicy.IsViewport(obj) || Drawing.DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj)) continue;
                if (IsBoundedSsaDrawing(obj))
                {
                    var request = PrepareSsaDrawing(obj, candles, Drawing.Objects.SsaRequestScheduling.Synchronous);
                    if (request != null)
                    {
                        request.Calculate(candles, default);
                        TryPublishSsaDrawing(request, candles, symbol, synchronousTimeframe);
                    }
                }
                else Drawing.DeferredComputationRecalculator.TryRecalculate(obj, context);
            }
            return;
        }

        List<Drawing.Objects.SsaPreparedRequest>? ssaRequests = null;
        bool hasLegacy = false;
        bool hasSsa = false;
        for (int i = 0; i < objects.Count; i++)
        {
            var obj = objects[i];
            if (Drawing.DrawingPinPolicy.IsViewport(obj) || Drawing.DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj)) continue;
            if (IsBoundedSsaDrawing(obj))
            {
                hasSsa = true;
                var request = PrepareSsaDrawing(obj, candles, Drawing.Objects.SsaRequestScheduling.Deferred);
                if (request != null) (ssaRequests ??= new()).Add(request);
            }
            else hasLegacy = true;
        }
        if (hasSsa) RequestRender(RenderReason.DataChanged);
        if (!hasLegacy && ssaRequests == null) return;
        StartAcceptedDeferredBatch(objects, candles, indicatorResults, indicatorSettings, symbol, ssaRequests, GetConfiguredDslExecutionOps());
    }

    // Captures for a worker must not be created on a wholly rejected bounded request.
    private void StartAcceptedDeferredBatch(
        IReadOnlyList<Drawing.IChartObject> objects,
        IReadOnlyList<CoreCandleData> candles,
        IReadOnlyDictionary<string, IIndicatorResult>? indicatorResults,
        IReadOnlyList<CoreIndicatorSettings>? indicatorSettings,
        string symbol,
        List<Drawing.Objects.SsaPreparedRequest>? ssaRequests,
        int? maxDslOps)
    {
        var (generation, ct) = BeginDeferredRecalculationWork();
        if (ct.IsCancellationRequested) return;

        var objectSnapshot = objects.ToArray();
        var candleSnapshot = candles.ToArray();
        var requestTimeframe = SelectedTimeFrame;
        var settingsSnapshot = indicatorSettings?.ToArray();
        Task.Run(() =>
        {
            if (ct.IsCancellationRequested || _isDisposed) return;
            var context = new Drawing.DrawingCalculationContext(candleSnapshot, indicatorResults, settingsSnapshot, symbol, maxDslOps);
            foreach (var obj in objectSnapshot)
            {
                if (ct.IsCancellationRequested || _isDisposed || generation != Volatile.Read(ref _deferredRecalcGeneration))
                {
                    return;
                }
                if (Drawing.DrawingPinPolicy.IsViewport(obj) || Drawing.DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj)) continue;
                if (IsBoundedSsaDrawing(obj))
                {
                    if (ssaRequests != null)
                        for (int i = 0; i < ssaRequests.Count; i++)
                            if (ReferenceEquals(ssaRequests[i].Owner, obj))
                            {
                                ssaRequests[i].Calculate(candleSnapshot, default);
                                break;
                            }
                }
                else Drawing.DeferredComputationRecalculator.TryRecalculate(obj, context);
            }
            if (!ct.IsCancellationRequested && !_isDisposed && generation == Volatile.Read(ref _deferredRecalcGeneration))
            {
                _dispatcherService.Post(() =>
                {
                    if (!_isDisposed && !ct.IsCancellationRequested && generation == Volatile.Read(ref _deferredRecalcGeneration))
                    {
                        if (ssaRequests != null)
                            foreach (var request in ssaRequests)
                                TryPublishSsaDrawing(request, candles, symbol, requestTimeframe);
                        RequestRender(RenderReason.DataChanged);
                    }
                });
            }
        }, ct);
    }

    private void ScheduleSingleObjectRecalculation(Drawing.IChartObject obj, IReadOnlyList<CoreCandleData> candles, TimeSpan timeframeSpan)
    {
        if (Drawing.DrawingPinPolicy.IsViewport(obj) || Drawing.DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj)) return;
        if (IsBoundedSsaDrawing(obj))
        {
            bool offload = ShouldOffloadDeferredObject(obj, candles.Count, GetAsyncOffloadThreshold());
            var request = PrepareSsaDrawing(obj, candles, offload ? Drawing.Objects.SsaRequestScheduling.Deferred : Drawing.Objects.SsaRequestScheduling.Synchronous);
            if (request == null) { RequestRender(RenderReason.DataChanged); return; }
            string symbol = Symbol;
            var timeframe = SelectedTimeFrame;
            if (!offload)
            {
                request.Calculate(candles, timeframeSpan);
                if (TryPublishSsaDrawing(request, candles, symbol, timeframe)) RequestRender(RenderReason.DataChanged);
                return;
            }
            RequestRender(RenderReason.DataChanged);
            StartAcceptedSsaRecalculation(request, candles, timeframeSpan, symbol, timeframe);
            return;
        }
        int? maxDslOps = GetConfiguredDslExecutionOps();
        if (!ShouldOffloadDeferredObject(obj, candles.Count, GetAsyncOffloadThreshold()))
        {
            if (TryRecalculateSingleObject(obj, candles, timeframeSpan, maxDslOps))
            {
                RequestRender(RenderReason.DataChanged);
            }
            return;
        }

        StartLegacyDeferredRecalculation(obj, candles, timeframeSpan, maxDslOps);
    }

    private void StartAcceptedSsaRecalculation(Drawing.Objects.SsaPreparedRequest request,
        IReadOnlyList<CoreCandleData> candles, TimeSpan timeframeSpan, string symbol, TimeframeType timeframe)
    {
        var (ssaGeneration, ssaToken) = BeginDeferredRecalculationWork();
        if (ssaToken.IsCancellationRequested) return;
        var snapshot = candles.ToArray();
        Task.Run(() =>
        {
            if (ssaToken.IsCancellationRequested || _isDisposed || ssaGeneration != Volatile.Read(ref _deferredRecalcGeneration)) return;
            request.Calculate(snapshot, timeframeSpan);
            if (ssaToken.IsCancellationRequested || _isDisposed || ssaGeneration != Volatile.Read(ref _deferredRecalcGeneration)) return;
            _dispatcherService.Post(() =>
            {
                if (!ssaToken.IsCancellationRequested && ssaGeneration == Volatile.Read(ref _deferredRecalcGeneration)
                    && TryPublishSsaDrawing(request, candles, symbol, timeframe))
                    RequestRender(RenderReason.DataChanged);
            });
        }, ssaToken);
    }

    private void StartLegacyDeferredRecalculation(Drawing.IChartObject obj,
        IReadOnlyList<CoreCandleData> candles, TimeSpan timeframeSpan, int? maxDslOps)
    {
        var (generation, ct) = BeginDeferredRecalculationWork();
        if (ct.IsCancellationRequested) return;

        var candleSnapshot = candles.ToArray();
        Task.Run(() =>
        {
            if (ct.IsCancellationRequested || _isDisposed || generation != Volatile.Read(ref _deferredRecalcGeneration))
            {
                return;
            }

            if (TryRecalculateSingleObject(obj, candleSnapshot, timeframeSpan, maxDslOps)
                && !ct.IsCancellationRequested
                && !_isDisposed
                && generation == Volatile.Read(ref _deferredRecalcGeneration))
            {
                _dispatcherService.Post(() =>
                {
                    if (!_isDisposed && generation == Volatile.Read(ref _deferredRecalcGeneration))
                    {
                        RequestRender(RenderReason.DataChanged);
                    }
                });
            }
        }, ct);
    }

    internal static bool ShouldOffloadDeferredObject(Drawing.IChartObject obj, int candleCount, int asyncThreshold)
    {
        if (candleCount <= 0)
        {
            return false;
        }

        if (candleCount >= asyncThreshold)
        {
            return true;
        }

        if (obj is Drawing.IComputationalCostAware costAware)
        {
            return costAware.EstimateComputationalCost(candleCount) >= asyncThreshold;
        }

        return false;
    }

    private static bool IsHeavyDeferredDrawingObject(Drawing.IChartObject obj)
        => obj is Drawing.Objects.KalmanFilterProjectionObject or
            Drawing.Objects.ClothoidCurveProjectionObject or
            Drawing.Objects.ArimaProjectionObject or
            Drawing.Objects.FftProjectionObject or
            Drawing.Objects.HmmProjectionObject or
            Drawing.Objects.PearsonProjectionObject or
            Drawing.Objects.FrechetProjectionObject or
            Drawing.Objects.SsaProjectionObject or
            Drawing.Objects.SsaMultiComponentObject or
            Drawing.Objects.SsaSupportResistanceObject or
            Drawing.Objects.SsaAnomalyHighlightObject or
            Drawing.Objects.AutoTimeCycleObject or
            Drawing.Objects.HarmonicPatternObject or
            Drawing.Objects.HoughAutoLinesObject or
            Drawing.Objects.HoughParabolicCurveObject or
            Drawing.Objects.HoughKeyLevelsObject or
            Drawing.Objects.HoughResonantFanObject or
            Drawing.Objects.HoughMagneticLineObject or
            Drawing.DistributionRangeObject or
            Drawing.InterpolationCurveObjectBase or
            Drawing.IRangeAnalysisDrawing;

    private static bool TryRecalculateSingleObject(Drawing.IChartObject obj, IReadOnlyList<CoreCandleData> candles, TimeSpan timeframeSpan, int? maxDslOps = null)
    {
        switch (obj)
        {
            case Drawing.Objects.KalmanFilterProjectionObject kalmanObj:
                kalmanObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.ClothoidCurveProjectionObject clothoidObj:
                clothoidObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.ArimaProjectionObject arimaObj:
                arimaObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.FftProjectionObject fftObj:
                fftObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.HmmProjectionObject hmmObj:
                hmmObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.PearsonProjectionObject pearsonObj:
                pearsonObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.FrechetProjectionObject frechetObj:
                frechetObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.SsaProjectionObject ssaObj:
                ssaObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.SsaMultiComponentObject ssaMultiObj:
                ssaMultiObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.SsaSupportResistanceObject ssaSnrObj:
                ssaSnrObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.SsaAnomalyHighlightObject ssaAnomalyObj:
                ssaAnomalyObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.AutoTimeCycleObject autoCycleObj:
                autoCycleObj.Recalculate(candles, timeframeSpan);
                return true;
            case Drawing.Objects.HarmonicPatternObject harmonicObj:
                var coreCandles = candles.Select(c =>
                    CandleData.CreateUnchecked(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToList();
                harmonicObj.Recalculate(coreCandles);
                return true;
            case Drawing.Objects.HoughAutoLinesObject:
            case Drawing.Objects.HoughParabolicCurveObject:
            case Drawing.Objects.HoughKeyLevelsObject:
            case Drawing.Objects.HoughResonantFanObject:
            case Drawing.Objects.HoughMagneticLineObject:
            case Drawing.DistributionRangeObject:
            case Drawing.InterpolationCurveObjectBase:
            case Drawing.IRangeAnalysisDrawing:
                Drawing.DeferredComputationRecalculator.TryRecalculate(obj, new Drawing.DrawingCalculationContext(candles, MaxDslExecutionOps: maxDslOps));
                return true;
            default:
                return false;
        }
    }

    private CancellationToken CancelAndReplaceDtwCts()
    {
        var nextCts = new CancellationTokenSource();
        CancelPreviousDtwCts(nextCts);
        if (_isDisposed)
        {
            CancelPreviousDtwCts(null);
            return new CancellationToken(canceled: true);
        }
        return nextCts.Token;
    }

    private void CancelPreviousDtwCts(CancellationTokenSource? replacement)
    {
        var prevCts = Interlocked.Exchange(ref _dtwSearchCts, replacement);
        if (prevCts != null)
        {
            try { prevCts.Cancel(); } catch (ObjectDisposedException) { }
            prevCts.Dispose();
        }
    }

    private CancellationToken CancelAndReplaceRelLineCts()
    {
        var nextCts = new CancellationTokenSource();
        CancelPreviousRelLineCts(nextCts);
        if (_isDisposed)
        {
            CancelPreviousRelLineCts(null);
            return new CancellationToken(canceled: true);
        }
        return nextCts.Token;
    }

    private void CancelPreviousRelLineCts(CancellationTokenSource? replacement)
    {
        var prevCts = Interlocked.Exchange(ref _relLineSearchCts, replacement);
        if (prevCts != null)
        {
            try { prevCts.Cancel(); } catch (ObjectDisposedException) { }
            prevCts.Dispose();
        }
    }

    internal void RefreshRelativePerformanceLineDrawingsAsync()
    {
        if (_isDisposed)
        {
            return;
        }

        var candlesSnapshot = Candles;
        var symbol = Symbol;
        var timeFrame = SelectedTimeFrame;
        var chartType = ChartType;
        var dataRevision = DataRevision;

        if (string.IsNullOrWhiteSpace(symbol) || candlesSnapshot == null || candlesSnapshot.Count == 0 ||
            !chartType.IsTimeBased() || chartType == ChartType.RelativePerformance)
        {
            return;
        }

        var targetsList = new List<(Drawing.RelativePerformanceLineObject Obj, string[] Symbols, int FetchCount)>();
        foreach (var obj in ObjectManager.Objects)
        {
            if (!Drawing.DrawingPinPolicy.IsViewport(obj) && obj is Drawing.RelativePerformanceLineObject relLine && relLine.ComparisonSymbols.Count > 0)
            {
                targetsList.Add((relLine, relLine.ComparisonSymbols.ToArray(), relLine.ComputeRequiredFetchCount(candlesSnapshot)));
            }
        }

        if (targetsList.Count == 0)
        {
            return;
        }

        long requestId = Interlocked.Increment(ref _relLineRequestIdCounter);
        CancellationToken ct = CancelAndReplaceRelLineCts();
        if (ct.IsCancellationRequested)
        {
            return;
        }

        var alignerService = _comparisonDataAligner;
        var dataService = _dataService;
        var dispatcher = _dispatcherService;
        TimeFrame coreTimeFrame = timeFrame.ToCoreTimeFrame();

        _ = Task.Run(async () =>
        {
            try
            {
                var aligner = alignerService ?? new ComparisonDataAligner(dataService);
                var results = new List<(Drawing.RelativePerformanceLineObject Obj, ComparisonAlignedData Data)>(targetsList.Count);
                var cache = new Dictionary<string, ComparisonAlignedData>(StringComparer.Ordinal);

                foreach ((Drawing.RelativePerformanceLineObject relObj, string[] syms, int fetchCount) in targetsList)
                {
                    if (ct.IsCancellationRequested || _isDisposed)
                    {
                        return;
                    }

                    string cacheKey = $"{fetchCount}|{string.Join(",", syms)}";
                    if (!cache.TryGetValue(cacheKey, out var aligned))
                    {
                        aligned = await aligner.AlignAsync(symbol, syms, coreTimeFrame, fetchCount, ct).ConfigureAwait(false);
                        cache[cacheKey] = aligned;
                    }

                    results.Add((relObj, aligned));
                }

                dispatcher.Post(static state =>
                {
                    var (vm, reqId, expectedSymbol, expectedTf, expectedRev, candlesSnap, items, token) = state;
                    if (vm._isDisposed || token.IsCancellationRequested ||
                        reqId != Volatile.Read(ref vm._relLineRequestIdCounter) ||
                        vm.Symbol != expectedSymbol || vm.SelectedTimeFrame != expectedTf || vm.DataRevision != expectedRev)
                    {
                        return;
                    }

                    foreach ((Drawing.RelativePerformanceLineObject relObj, ComparisonAlignedData aligned) in items)
                    {
                        relObj.SetAlignedData(aligned, expectedSymbol, candlesSnap);
                    }

                    vm.RequestRender(RenderReason.DataChanged);
                }, (this, requestId, symbol, timeFrame, dataRevision, candlesSnapshot, results, ct));
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "RelativePerformanceLine comparison alignment failed.");
            }
        }, ct);
    }

    internal Drawing.DrawingCalculationContext CreateProjectionContext()
        => new(Candles, IndicatorResults, Indicators, Symbol, GetConfiguredDslExecutionOps());

    internal async Task<bool> CalculateSpecialProjectionAsync(Drawing.IChartObject copy,
        Drawing.DrawingCalculationContext context, TimeframeType timeframe, bool replay, CancellationToken token)
    {
        if (context.Candles is not { Count: > 0 } bars || _isDisposed) return false;
        if (copy is Drawing.RelativePerformanceLineObject relative)
        {
            if (relative.ComparisonSymbols.Count == 0)
                return Drawing.PinnedDrawingProjection.Calculate(copy, context);
            // Alignment can fetch additional history. A replay cannot authorize that fetch.
            if (replay || !ChartType.IsTimeBased() || ChartType == ChartType.RelativePerformance) return false;
            var aligner = _comparisonDataAligner ?? new ComparisonDataAligner(_dataService);
            var aligned = await aligner.AlignAsync(context.Symbol, relative.ComparisonSymbols.ToArray(),
                timeframe.ToCoreTimeFrame(), relative.ComputeRequiredFetchCount(bars), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            relative.SetAlignedData(aligned, context.Symbol, bars);
            return true;
        }
        if (copy is not Drawing.Objects.DtwProjectionObject dtw || _marketStructureService == null || dtw.Points.Count < 2)
            return false;
        await Task.Delay(Common.ChartConstants.DtwSearchDebounceDelay, token).ConfigureAwait(false);
        var t1 = dtw.Points[0].Time;
        var t2 = dtw.Points[1].Time;
        if (t1 > t2) (t1, t2) = (t2, t1);
        if (t1 < bars[0].Timestamp || t2 > bars[^1].Timestamp) return false;
        int start = 0, end = bars.Count - 1;
        while (start < bars.Count && bars[start].Timestamp < t1) start++;
        while (end >= 0 && bars[end].Timestamp > t2) end--;
        if (start >= end) return false;
        var result = await SearchDrawingPatternsAsync(dtw, bars, start, end - start + 1, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!result.IsSuccessful || result.Patterns?.FirstOrDefault() is not { } top) return false;
        var active = dtw.UseDbaEnsemble && result.DbaBarycenterPercentChange.Count > 0
            ? result.DbaBarycenterPercentChange : top.FuturePercentChange;
        if (active is not { Count: > 0 }) return false;
        var paths = BuildDtwPaths(dtw, bars, end, timeframe.ToTimeSpan(), result, top, active);
        dtw.ProjectedPath = paths.Main;
        dtw.UpperBandPath = paths.Upper;
        dtw.LowerBandPath = paths.Lower;
        dtw.MatchedStartTime = paths.Start;
        dtw.MatchedEndTime = paths.End;
        dtw.BestMatchDistance = top.Distance;
        dtw.BestMatchSimilarity = top.Probability * IndicatorDefaultConstants.PercentScale;
        dtw.IsUnmatched = false;
        return true;
    }

    private Task<Core.Models.MarketStructure.PatternOverlayResult> SearchDrawingPatternsAsync(
        Drawing.Objects.DtwProjectionObject dtwObj, IReadOnlyList<CoreCandleData> candles,
        int startIndex, int queryLength, CancellationToken cancellationToken)
    {
        var mlCandles = candles.Select(c => CandleData.CreateUnchecked(
            c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToList();

        return _marketStructureService!.SearchSimilarPatternsAsync(
            candles: mlCandles,
            lookback: 0,
            topK: 5,
            futureSteps: dtwObj.FutureSteps,
            threshold: 0.3, // We can lower this if it still doesn't hit
            queryLength: queryLength,
            queryStartIndex: startIndex,
            useStructural: true,
            useDbaEnsemble: dtwObj.UseDbaEnsemble,
            topKMatches: dtwObj.TopKMatches,
            cancellationToken: cancellationToken);
    }

    private static (List<Core.Models.Point> Main, List<Core.Models.Point> Upper, List<Core.Models.Point> Lower,
        DateTime? Start, DateTime? End) BuildDtwPaths(Drawing.Objects.DtwProjectionObject dtwObj,
        IReadOnlyList<CoreCandleData> candles, int endIndex, TimeSpan timeframeSpan,
        Core.Models.MarketStructure.PatternOverlayResult result, Core.Models.MarketStructure.OverlayPattern topOverlay,
        IReadOnlyList<double> activePct)
    {
        // Map the relative percentage changes to absolute chart coordinates starting from the end of the selection
        var projectedPoints = new List<StockAnalyzer.Core.Models.Point>(activePct.Count);
        var upperPoints = new List<StockAnalyzer.Core.Models.Point>();
        var lowerPoints = new List<StockAnalyzer.Core.Models.Point>();
        var lastCandle = candles[endIndex];
        var basePrice = (double)lastCandle.Close;
        bool hasEnsembleBand = dtwObj.UseDbaEnsemble
            && result.DbaUpperBandPercentChange.Count == activePct.Count
            && result.DbaLowerBandPercentChange.Count == activePct.Count;


        for (int i = 0; i < activePct.Count; i++)
        {
            var targetIndex = endIndex + i + 1; // +1 to start after the selection
            DateTime targetTime;
            if (targetIndex < candles.Count)
            {
                targetTime = candles[targetIndex].Timestamp;
            }
            else
            {
                // Extrapolate future timestamps if we run out of real candle data
                int extendedSteps = targetIndex - candles.Count + 1;
                targetTime = candles[^1].Timestamp + (timeframeSpan * extendedSteps);
            }

            double xTicks = targetTime.Ticks;
            projectedPoints.Add(new StockAnalyzer.Core.Models.Point(xTicks, basePrice * (1.0 + activePct[i] / 100.0)));
            if (hasEnsembleBand)
            {
                upperPoints.Add(new StockAnalyzer.Core.Models.Point(xTicks, basePrice * (1.0 + result.DbaUpperBandPercentChange[i] / 100.0)));
                lowerPoints.Add(new StockAnalyzer.Core.Models.Point(xTicks, basePrice * (1.0 + result.DbaLowerBandPercentChange[i] / 100.0)));
            }
        }

        // Resolve matched pattern timestamps for chart highlight
        DateTime? matchStart = null;
        DateTime? matchEnd = null;
        if (topOverlay.StartIndex >= 0 && topOverlay.StartIndex < candles.Count)
            matchStart = candles[topOverlay.StartIndex].Timestamp;
        if (topOverlay.EndIndex >= 0 && topOverlay.EndIndex < candles.Count)
            matchEnd = candles[topOverlay.EndIndex].Timestamp;
        return (projectedPoints, upperPoints, lowerPoints, matchStart, matchEnd);
    }

    private async Task ExecuteDtwSearchAsync(
        Drawing.Objects.DtwProjectionObject dtwObj,
        int requestId,
        CancellationToken cancellationToken)
    {
        var dispatcher = _dispatcherService;

        try
        {
            // Debounce: Wait 250ms to let subsequent drag events (if any) cancel this request
            await Task.Delay(StockAnalyzer.Avalonia.Common.ChartConstants.DtwSearchDebounceDelay, cancellationToken);

            if (cancellationToken.IsCancellationRequested || requestId != _dtwRequestIdCounter || _isDisposed)
            {
                return; // Ignore obsolete or cancelled request before hitting the ML pipeline
            }

            if (_marketStructureService == null)
            {
                return;
            }

            if (_candles == null || _candles.Count == 0 || dtwObj.Points.Count < 2)
            {
                return;
            }

            // Determine the start and end indices for the selected region
            var t1 = dtwObj.Points[0].Time;
            var t2 = dtwObj.Points[1].Time;

            var startTime = t1 < t2 ? t1 : t2;
            var endTime = t1 > t2 ? t1 : t2;

            var candlesList = _candles.ToList();
            var startIndex = candlesList.FindIndex(c => c.Timestamp >= startTime);
            var endIndex = candlesList.FindLastIndex(c => c.Timestamp <= endTime);

            if (startIndex < 0 || endIndex < 0 || startIndex >= endIndex)
            {
                dispatcher.Post<(ChartViewModel vm, Drawing.Objects.DtwProjectionObject dtwObj)>(static (state) =>
                {
                    var (vm, dtwObj) = state;
                    if (vm._isDisposed) return;
                    dtwObj.ProjectedPath?.Clear();
                    dtwObj.MatchedStartTime = null;
                    dtwObj.MatchedEndTime = null;
                    dtwObj.IsUnmatched = true;
                    vm.RequestRender(RenderReason.DataChanged);
                }, (this, dtwObj));
                return; // Invalid selection range
            }

            var queryLength = endIndex - startIndex + 1;

            // Note: We are currently passing the whole candle history and giving the length of the query.
            // SearchSimilarPatternsAsync currently takes the whole history and considers the *last* queryLength candles
            // as the query. If the framework expects arbitrary historical queries, the service logic might need adapting.
            // For now, we'll try sending the whole dataset and using queryLength.
            // Convert visible candles to ML-compatible CandleData
            var result = await SearchDrawingPatternsAsync(dtwObj, _candles, startIndex, queryLength, cancellationToken);

            if (cancellationToken.IsCancellationRequested || requestId != _dtwRequestIdCounter || _isDisposed)
            {
                return;
            }

            if (result.IsSuccessful && result.Patterns != null && result.Patterns.Count > 0)
            {
                // Take the most similar pattern (top 1) or the DBA ensemble barycenter when enabled
                var topOverlay = result.Patterns.FirstOrDefault();
                IReadOnlyList<double>? activePct =
                    (dtwObj.UseDbaEnsemble && result.DbaBarycenterPercentChange.Count > 0)
                        ? result.DbaBarycenterPercentChange
                        : topOverlay?.FuturePercentChange;

                if (topOverlay != null && activePct != null && activePct.Count > 0)
                {
                    var (projectedPoints, upperPoints, lowerPoints, matchStart, matchEnd) =
                        BuildDtwPaths(dtwObj, _candles, endIndex, SelectedTimeFrame.ToTimeSpan(), result, topOverlay, activePct);

                    // Dispatch to UI thread to update the object and request redraw
                    dispatcher.Post<(ChartViewModel vm, Drawing.Objects.DtwProjectionObject dtwObj, List<StockAnalyzer.Core.Models.Point> points, List<StockAnalyzer.Core.Models.Point> upper, List<StockAnalyzer.Core.Models.Point> lower, DateTime? start, DateTime? end, double distance, double similarityPercent)>(static (state) =>
                    {
                        var (vm, dtwObj, points, upper, lower, start, end, distance, similarityPercent) = state;
                        if (vm._isDisposed) return;

                        dtwObj.ProjectedPath = points;
                        dtwObj.UpperBandPath = upper;
                        dtwObj.LowerBandPath = lower;
                        dtwObj.MatchedStartTime = start;
                        dtwObj.MatchedEndTime = end;
                        dtwObj.BestMatchDistance = distance;
                        dtwObj.BestMatchSimilarity = similarityPercent;
                        dtwObj.IsUnmatched = false;
                        vm.RequestRender(RenderReason.DataChanged);
                    }, (this, dtwObj, projectedPoints, upperPoints, lowerPoints, matchStart, matchEnd, topOverlay.Distance, topOverlay.Probability * StockAnalyzer.Core.Models.IndicatorDefaultConstants.PercentScale));
                    return;
                }
            }

            // No match found
            dispatcher.Post<(ChartViewModel vm, Drawing.Objects.DtwProjectionObject dtwObj)>(static (state) =>
            {
                var (vm, dtwObj) = state;
                if (vm._isDisposed) return;

                dtwObj.ProjectedPath?.Clear();
                dtwObj.UpperBandPath?.Clear();
                dtwObj.LowerBandPath?.Clear();
                dtwObj.MatchedStartTime = null;
                dtwObj.MatchedEndTime = null;
                dtwObj.IsUnmatched = true;
                vm.RequestRender(RenderReason.DataChanged);
            }, (this, dtwObj));
        }
        catch (OperationCanceledException)
        {
            // Expected on cancellation
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error during DTW search: {ex.Message}");
            dispatcher.Post<(ChartViewModel vm, Drawing.Objects.DtwProjectionObject dtwObj)>(static (state) =>
            {
                var (vm, dtwObj) = state;
                if (vm._isDisposed) return;

                dtwObj.ProjectedPath?.Clear();
                dtwObj.UpperBandPath?.Clear();
                dtwObj.LowerBandPath?.Clear();
                dtwObj.MatchedStartTime = null;
                dtwObj.MatchedEndTime = null;
                dtwObj.IsUnmatched = true;
                vm.RequestRender(RenderReason.DataChanged);
            }, (this, dtwObj));
        }
    }


    [RelayCommand]
    public void ResetSettingsToDefault()
    {
        var theme = ThemeManager.CurrentTheme;
        BullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        BearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        HeikinBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        HeikinBearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        // Match OHLC Bar colors to Candlestick colors as requested
        OhlcBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        OhlcBearishColor = HsvData.FromIndicatorColor(theme.Bearish);

        LineChartColor = HsvData.FromIndicatorColor(theme.LineChartLine);
        AreaChartColor = HsvData.FromIndicatorColor(theme.AreaChartFillBase);

        DotUpColor = HsvData.FromIndicatorColor(theme.Bullish);
        DotDownColor = HsvData.FromIndicatorColor(theme.Bearish);
        DotNaturalColor = HsvData.FromIndicatorColor(theme.Neutral);

        RenkoBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        RenkoBearishColor = HsvData.FromIndicatorColor(theme.Bearish);
        RenkoMultiWaveBullishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor);
        RenkoMultiWaveBearishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor);

        PnfBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        PnfBearishColor = HsvData.FromIndicatorColor(theme.Bearish);
        PnfBreakoutBullishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor);
        PnfBreakoutBearishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor);

        KagiBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        KagiBearishColor = HsvData.FromIndicatorColor(theme.Bearish);
        KagiMultiWaveBullishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor);
        KagiMultiWaveBearishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor);

        ThreeLineBreakBullishColor = HsvData.FromIndicatorColor(theme.Bullish);
        ThreeLineBreakBearishColor = HsvData.FromIndicatorColor(theme.Bearish);
        TlbMultiWaveBullishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBullishColor);
        TlbMultiWaveBearishColor = HsvData.FromHtmlSafe(ChartSettingsConstants.DefaultBreakoutBearishColor);

        if (_settings != null)
        {
            ReverseWatchPhase1Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(2)); // UI 2
            ReverseWatchPhase2Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(3)); // UI 3
            ReverseWatchPhase3Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(4)); // UI 4
            ReverseWatchPhase4Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(5)); // UI 5
            ReverseWatchPhase5Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(6)); // UI 6
            ReverseWatchPhase6Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(7)); // UI 7
            ReverseWatchPhase7Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(8)); // UI 8
            ReverseWatchPhase8Color = HsvData.FromHtmlSafe(_settings.GetReverseWatchPhaseColor(1)); // UI 1
        }

        RequestRender(RenderReason.ForceRedraw);
    }



    [RelayCommand]
    public async Task AddComparisonTargetAsync(string ticker)
    {
        if (string.IsNullOrEmpty(ticker)) return;

        // Don't add if it's the primary symbol
        if (string.Equals(ticker, Symbol, StringComparison.OrdinalIgnoreCase)) return;

        if (_marketDataProvider != null)
        {
            var available = await _marketDataProvider.GetAvailableTickersAsync();
            if (!available.Any(t => string.Equals(t, ticker, StringComparison.OrdinalIgnoreCase)))
            {
                await DialogService.ShowAlertAsync("Warning", $"Ticker '{ticker}' not found in available data.");
                return;
            }
        }

        if (!ComparisonTargets.Any(t => string.Equals(t, ticker, StringComparison.OrdinalIgnoreCase)))
        {
            ComparisonTargets.Add(ticker.ToUpperInvariant());
        }
        NewComparisonSymbol = string.Empty;
    }

    [RelayCommand]
    public void RemoveComparisonTarget(string ticker)
    {
        if (ComparisonTargets.Contains(ticker))
        {
            ComparisonTargets.Remove(ticker);
        }
    }

    /// <summary>
    /// Maps ChartType to ChartDrawingContextType.
    /// Defines which chart types share the same drawing objects.
    /// </summary>
    private ChartDrawingContextType GetContextType(ChartType type)
    {
        return type switch
        {
            ChartType.Candlestick => ChartDrawingContextType.Standard,
            ChartType.HeikinAshi => ChartDrawingContextType.Standard,
            ChartType.OHLCBar => ChartDrawingContextType.Standard, // Added OHLCBar to Standard group

            ChartType.Line => ChartDrawingContextType.Linear,
            ChartType.Area => ChartDrawingContextType.Linear,
            ChartType.Dot => ChartDrawingContextType.Linear,

            ChartType.Kagi => ChartDrawingContextType.Kagi,
            ChartType.Renko => ChartDrawingContextType.Renko,
            ChartType.PointAndFigure => ChartDrawingContextType.PointAndFigure,
            ChartType.ThreeLineBreak => ChartDrawingContextType.ThreeLineBreak,
            ChartType.ReverseWatch => ChartDrawingContextType.ReverseWatch,

            _ => ChartDrawingContextType.Standard // Default fallback
        };
    }


    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (IsDisplaySetting(e.PropertyName))
        {
            _messenger.Send(
                new Common.ChartSettingsChangedMessage(
                    new Common.ChartSettingChange(e.PropertyName ?? string.Empty, null)));
        }
    }

    private static bool IsDisplaySetting(string? propertyName)
    {
        return propertyName is
            nameof(ShowHeaderInfo) or
            nameof(ShowVolume) or
            nameof(ShowPriceLabels) or
            nameof(ShowCrosshair) or
            nameof(ShowLegend) or
            nameof(IsSubWindowVisible) or
            nameof(ChartType);
    }

    /// <summary>
    /// Consumes (reads and resets) the accumulated render reasons.
    /// </summary>
    public RenderReason ConsumeRenderReason()
    {
        return (RenderReason)Interlocked.Exchange(ref _accumulatedRenderReason, 0);
    }

    internal static CoreCandleData[] SliceRawCandlesUpToDate(IReadOnlyList<CandleData>? loadedRaw, DateTime primaryEndDate)
    {
        if (loadedRaw == null || loadedRaw.Count == 0)
        {
            return Array.Empty<CoreCandleData>();
        }

        int n = loadedRaw.Count;
        // Fast path when chronologically ascending (standard Parquet storage order): binary search for cutoff and allocate exact-sized array once.
        if (loadedRaw[0].Timestamp.Date <= loadedRaw[n - 1].Timestamp.Date)
        {
            int count;
            if (loadedRaw[n - 1].Timestamp.Date <= primaryEndDate)
            {
                count = n;
            }
            else if (loadedRaw[0].Timestamp.Date > primaryEndDate)
            {
                return Array.Empty<CoreCandleData>();
            }
            else
            {
                int lo = 0;
                int hi = n;
                while (lo < hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    if (loadedRaw[mid].Timestamp.Date <= primaryEndDate)
                    {
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid;
                    }
                }
                count = lo;
            }

            if (count == 0)
            {
                return Array.Empty<CoreCandleData>();
            }

            var exact = new CoreCandleData[count];
            for (int i = 0; i < count; i++)
            {
                var c = loadedRaw[i];
                exact[i] = new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            return exact;
        }

        var filtered = new List<CoreCandleData>(n);
        for (int i = 0; i < n; i++)
        {
            var c = loadedRaw[i];
            if (c.Timestamp.Date <= primaryEndDate)
            {
                filtered.Add(new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume));
            }
        }
        return filtered.Count == 0 ? Array.Empty<CoreCandleData>() : filtered.ToArray();
    }
}

