using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity; // Added for RoutingStrategies
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using StockAnalyzer.Avalonia.ViewModels;
using System;
using System.Collections.Specialized;
using System.Linq;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using Avalonia.Reactive;
using Avalonia.ReactiveUI;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using System.Reactive.Linq;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Indicators.MovingAverages;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using System.Collections.Generic;

using StockAnalyzer.Avalonia.Models; // Ensure Models usage
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Utilities;
using ColorHelper = StockAnalyzer.Avalonia.Utilities.ColorHelper;
// using StockAnalyzer.Core.Models; // Removed duplicate
using StockAnalyzer.Core.Models.Analysis;
using System.Diagnostics;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using global::Avalonia.Threading;
using global::Avalonia.VisualTree;

namespace StockAnalyzer.Avalonia.Views.Chart;

/// <summary>
/// High-performance chart drawing base control.
/// Uses SkiaSharp and ICustomDrawOperation pattern for
/// efficient rendering of large time-series data.
/// </summary>
public partial class ChartBaseControl : Control, ICustomHitTest
{
    public static readonly StyledProperty<double> RlFontSizeProperty = AvaloniaProperty.Register<ChartBaseControl, double>(nameof(RlFontSize));
    public static readonly StyledProperty<global::Avalonia.Media.IBrush?> RlTextBrushProperty = AvaloniaProperty.Register<ChartBaseControl, global::Avalonia.Media.IBrush?>(nameof(RlTextBrush));
    public double RlFontSize { get => GetValue(RlFontSizeProperty); set => SetValue(RlFontSizeProperty, value); }
    public global::Avalonia.Media.IBrush? RlTextBrush { get => GetValue(RlTextBrushProperty); set => SetValue(RlTextBrushProperty, value); }
    private SKColor _rlForeground;
    #region Effective Layout Margins

    protected float EffectiveMarginLeft => (float)ChartMarginLeft;
    protected float EffectiveMarginRight => (float)ChartMarginRight;
    protected float EffectiveMarginTop => (float)ChartMarginTop;
    protected float EffectiveMarginBottom => (float)ChartMarginBottom;
    protected float EffectiveMarginHorizontal => EffectiveMarginLeft + EffectiveMarginRight;

    #endregion

    #region Styled Properties

    public static readonly StyledProperty<ChartViewModel?> ViewModelProperty =
        AvaloniaProperty.Register<ChartBaseControl, ChartViewModel?>(nameof(ViewModel));

    public ChartViewModel? ViewModel
    {
        get => GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    /// <summary>
    /// Candle data under mouse cursor. For TwoWay binding with ViewModel.
    /// </summary>
    public static readonly StyledProperty<CoreCandleData?> HoveredCandleProperty =
        AvaloniaProperty.Register<ChartBaseControl, CoreCandleData?>(
            nameof(HoveredCandle),
            defaultBindingMode: BindingMode.TwoWay);

    public CoreCandleData? HoveredCandle
    {
        get => GetValue(HoveredCandleProperty);
        set => SetValue(HoveredCandleProperty, value);
    }

    public static readonly StyledProperty<float> ChartMarginTopProperty =
        AvaloniaProperty.Register<ChartBaseControl, float>(nameof(ChartMarginTop), StockAnalyzer.Core.ChartConstants.MarginTop);

    public float ChartMarginTop
    {
        get => GetValue(ChartMarginTopProperty);
        set => SetValue(ChartMarginTopProperty, value);
    }

    public static readonly StyledProperty<float> ChartMarginBottomProperty =
        AvaloniaProperty.Register<ChartBaseControl, float>(nameof(ChartMarginBottom), StockAnalyzer.Core.ChartConstants.MarginBottom);

    public float ChartMarginBottom
    {
        get => GetValue(ChartMarginBottomProperty);
        set => SetValue(ChartMarginBottomProperty, value);
    }

    public static readonly StyledProperty<float> ChartMarginRightProperty =
        AvaloniaProperty.Register<ChartBaseControl, float>(nameof(ChartMarginRight), StockAnalyzer.Core.ChartConstants.MarginRight);

    public float ChartMarginRight
    {
        get => GetValue(ChartMarginRightProperty);
        set => SetValue(ChartMarginRightProperty, value);
    }

    public static readonly StyledProperty<float> ChartMarginLeftProperty =
        AvaloniaProperty.Register<ChartBaseControl, float>(nameof(ChartMarginLeft), StockAnalyzer.Core.ChartConstants.MarginLeft);

    public float ChartMarginLeft
    {
        get => GetValue(ChartMarginLeftProperty);
        set => SetValue(ChartMarginLeftProperty, value);
    }

    public static readonly StyledProperty<bool> IsSubWindowVisibleProperty =
        AvaloniaProperty.Register<ChartBaseControl, bool>(nameof(IsSubWindowVisible), true);

    public bool IsSubWindowVisible
    {
        get => GetValue(IsSubWindowVisibleProperty);
        set => SetValue(IsSubWindowVisibleProperty, value);
    }

    #endregion

    #region Fields

    /// <summary>
    /// Current snapshot for rendering - Delegated to ChartDataCoordinator (Phase 3.5).
    /// </summary>
    private ChartDataSnapshot _currentSnapshot => _dataCoordinator.CurrentSnapshot;

    /// <summary>
    /// Current mouse position for crosshair.
    /// </summary>
    private global::Avalonia.Point _currentMousePosition;

    /// <summary>
    /// Whether the crosshair is currently visible.
    /// </summary>
    private bool _isCrosshairVisible;

    /// <summary>
    /// Phase 70-12-Fix: Lifecycle flag to suppress all messaging during ViewModel re-attachment.
    /// When true, ALL UpdateSnapshot calls will force suppressMessages=true to prevent
    /// render-pass invalidation caused by cascading PropertyChanged/CollectionChanged events.
    /// </summary>
    private bool _isReattaching;

    /// <summary>
    /// Phase 70-12-Fix: Ensures viewport initialization happens exactly once when layout is ready.
    /// </summary>
    private bool _isViewInitialized = false;

    /// <summary>
    /// Tracks whether a non-dragging crosshair invalidation is already queued for the next Render tick.
    /// UI-thread only.
    /// </summary>
    private bool _pointerInvalidateQueued;

    internal bool IsPointerInvalidateQueued => _pointerInvalidateQueued;

    /// <summary>
    /// True only while <see cref="Render"/> is executing. Its Layout Sync Guard can call
    /// UpdateSnapshot synchronously, which mutates ViewModel properties (e.g. VisibleStartIndex)
    /// and re-enters OnViewModelPropertyChanged. Calling InvalidateVisual from that reentrant
    /// path throws "Visual was invalidated during the render pass", since the frame being
    /// painted right now already reflects the just-applied state.
    /// </summary>
    private bool _isRendering;

    /// <summary>
    /// Phase 70-12-Fix: Strict event-unsubscription tracking to prevent ghost control leaks.
    /// </summary>
    private ChartViewModel? _subscribedViewModel;

    /// <summary>
    /// Manages PointerMoved event subscription.
    /// </summary>
    private IDisposable? _pointerMovedSubscription;



    // New Architecture
    // _coordinateTransform is now managed by _dataCoordinator


    // Drawing State - Delegated to ChartInteractionController (Phase 3.5)
    private readonly StockAnalyzer.Avalonia.Drawing.LayeredDrawingScene _layeredScene = new();
    private IDisposable? _sceneRetirementBinding;
    private long _lastLayerRevision = -1;
    private long _lastObjectRevision = -1;
    private int _lastPanelRevision = -1;
    private StockAnalyzer.Avalonia.Drawing.ChartDrawingContextType? _lastDrawingContext;
    private readonly Dictionary<Guid, StockAnalyzer.Avalonia.Drawing.IChartObject> _cachedObjectsDict = new();
    private readonly FreehandPointerAdapter _freehandAdapter;

    private StockAnalyzer.Avalonia.Drawing.IChartObject? _currentDrawingObject
    {
        get => _freehandAdapter.IsActive ? _freehandAdapter.PreviewObject : _interactionController.CurrentDrawingObject;
        set => _interactionController.CurrentDrawingObject = value;
    }
    private bool _isDrawingNewShape
    {
        get => _interactionController.IsDrawingNewShape;
        set => _interactionController.IsDrawingNewShape = value;
    }
    private StockAnalyzer.Avalonia.Drawing.IChartObject? _draggedObject
    {
        get => _interactionController.DraggedObject;
        set => _interactionController.DraggedObject = value;
    }
    private int _draggedHandleIndex
    {
        get => _interactionController.DraggedHandleIndex;
        set => _interactionController.DraggedHandleIndex = value;
    }
    private int _drawingStep
    {
        get => _interactionController.DrawingStep;
        set => _interactionController.DrawingStep = value;
    }

    // Zoom/Pan State - Delegated to ChartDataCoordinator (Phase 3.5)
    private int _startIndex => _dataCoordinator.StartIndex;
    private int _visibleCandleCount => _dataCoordinator.VisibleCandleCount;


    // ReverseWatch specific data - Delegated to ChartDataCoordinator (Phase 3.5)
    private ReverseWatchCurveData? _reverseWatchData => _dataCoordinator.ReverseWatchData;

    // RelativePerformance specific data
    private ComparisonAlignedData? _comparisonData => _dataCoordinator.ComparisonData;

    // Delegated Controllers (Phase 3.5 Decomposition)
    private readonly ChartInteractionController _interactionController;
    private readonly ChartDataCoordinator _dataCoordinator;
    private readonly ChartRendererRegistry _rendererRegistry = new();
    private readonly ChartRenderPipeline _pipeline;
    private readonly VolumeProfileViewportCoordinator _vpCoordinator;
    private readonly TimeAtPriceViewportCoordinator _tapCoordinator;

    // Layout from the most recent render pass, used to route pointer events to sub-window panels.
    private Renderers.ChartLayoutContext? _currentLayout;
    private bool _lastLeftAxisVisible;
    private bool _lastTopAxisVisible;

    // Interactive Y/X-Axis Drag Scaling & 2D Pan State
    private AxisHitResult _hoveredAxis = AxisHitResult.None;
    private AxisHitZone _axisDragZone = AxisHitZone.None;
    private int _axisDragPanelIndex = ChartLayoutExtensions.MainChartPanelIndex;
    private StockAnalyzer.Core.Models.Drawing.PanelKey? _axisDragPanelKey;
    private PriceScaleType _axisDragPanelScaleType = PriceScaleType.Linear;
    private global::Avalonia.Point _axisDragStartPos;
    private bool _axisDragStartedBeyondDeadzone;
    private bool _axisDragInitialIsManual;
    private decimal _axisDragInitialMinPrice;
    private decimal _axisDragInitialMaxPrice;
    private double _axisDragInitialPixelsPerUnit;
    private double _axisDragInitialStartUnit;
    private double _axisDragInitialEndUnit;
    private IPointer? _capturedAxisPointer;
    private global::Avalonia.Point _panStartPos;
    private decimal _panInitialMinPrice;
    private decimal _panInitialMaxPrice;
    private StockAnalyzer.Core.Models.Drawing.PanelKey? _panPanelKey;
    private Rect _panPanelArea;
    private PriceScaleType _panPanelScaleType = PriceScaleType.Linear;
    private bool _suppressVmSnapshotSync;

    private Cursor? _cursorSizeNS;
    private Cursor? _cursorSizeWE;
    private Cursor? _cursorHand;

    private Cursor CursorSizeNS => _cursorSizeNS ??= new Cursor(StandardCursorType.SizeNorthSouth);
    private Cursor CursorSizeWE => _cursorSizeWE ??= new Cursor(StandardCursorType.SizeWestEast);
    private Cursor CursorHand => _cursorHand ??= new Cursor(StandardCursorType.Hand);

    private bool IsAxisScalingEligible()
        => ViewModel != null && ViewModel.CanUseManualYScale && _currentSnapshot.Candles.Count > 0;

    private bool IsActiveDrawingOrDragInProgress()
        => _freehandAdapter.IsActive
           || _interactionController.IsDrawingNewShape
           || _interactionController.DraggedObject != null
           || _interactionController.IsDrawingRuler
           || _interactionController.IsRubberBandSelecting;

    private AxisHitResult ResolveAxisHit(global::Avalonia.Point position)
    {
        if (!IsAxisScalingEligible() || _currentLayout is not { } layout)
        {
            return AxisHitResult.None;
        }

        var hit = AxisHitTest.HitTest(position, layout, _lastLeftAxisVisible, _lastTopAxisVisible);
        if (hit.Zone == AxisHitZone.None)
        {
            return AxisHitResult.None;
        }

        if (hit.PanelIndex >= 0
            && !DrawingPanelResolver.TryResolvePanelKey(
                hit.PanelIndex,
                ViewModel?.Indicators,
                ViewModel?.EffectiveIsSubWindowVisible ?? false).HasValue)
        {
            return AxisHitResult.None;
        }

        return hit;
    }

    private Cursor CursorForAxisZone(AxisHitZone zone) => zone switch
    {
        AxisHitZone.RightYAxis or AxisHitZone.LeftYAxis => CursorSizeNS,
        AxisHitZone.BottomXAxis or AxisHitZone.TopXAxis => CursorSizeWE,
        _ => Cursor.Default
    };

    private void ApplyManualYRangeFromControl(StockAnalyzer.Core.Models.Drawing.PanelKey? panelKey, decimal minPrice, decimal maxPrice)
    {
        _suppressVmSnapshotSync = true;
        try
        {
            if (panelKey is { Kind: not StockAnalyzer.Core.Models.Drawing.PanelKind.Main } subKey)
            {
                ViewModel?.SetManualPanelYRange(subKey, minPrice, maxPrice);
            }
            else
            {
                ViewModel?.SetManualYRange(minPrice, maxPrice);
            }
        }
        finally
        {
            _suppressVmSnapshotSync = false;
        }
    }

    private void RestoreManualYScaleFromControl(
        StockAnalyzer.Core.Models.Drawing.PanelKey? panelKey,
        bool wasManual,
        decimal? minPrice,
        decimal? maxPrice)
    {
        _suppressVmSnapshotSync = true;
        try
        {
            if (panelKey is { Kind: not StockAnalyzer.Core.Models.Drawing.PanelKind.Main } subKey)
            {
                ViewModel?.RestorePanelYScale(subKey, wasManual, minPrice, maxPrice);
            }
            else
            {
                ViewModel?.RestoreManualYScale(wasManual, minPrice, maxPrice);
            }
        }
        finally
        {
            _suppressVmSnapshotSync = false;
        }
    }

    private void ResetPanelOrMainYScaleFromControl(StockAnalyzer.Core.Models.Drawing.PanelKey? panelKey)
    {
        _suppressVmSnapshotSync = true;
        try
        {
            if (panelKey is { Kind: not StockAnalyzer.Core.Models.Drawing.PanelKind.Main } subKey)
            {
                ViewModel?.ResetPanelYScale(subKey);
            }
            else
            {
                ViewModel?.ResetMainYScale();
            }
        }
        finally
        {
            _suppressVmSnapshotSync = false;
        }
    }

    private void ResetAllYScalesFromControl()
    {
        _suppressVmSnapshotSync = true;
        try
        {
            ViewModel?.ResetMainYScale();
            ViewModel?.ResetAllPanelYScales();
        }
        finally
        {
            _suppressVmSnapshotSync = false;
        }
    }

    /// <summary>
    /// Freezes the Y-axis start state (panel key, Auto/Manual flag, current range, price-scale type) of the panel at
    /// <paramref name="panelIndex"/> (<c>-1</c> = main chart, <c>0..K-1</c> = sub-panel). Shared by the axis-strip drag and the
    /// hold-key scale drag. Returns false when a sub-panel cannot be resolved or has no current range.
    /// </summary>
    private bool TryCaptureYAxisDragInit(int panelIndex, out AxisHoldYDragInit init)
    {
        init = default;
        if (ViewModel is null)
        {
            return false;
        }

        if (panelIndex >= 0)
        {
            var panelKey = DrawingPanelResolver.TryResolvePanelKey(
                panelIndex,
                ViewModel.Indicators,
                ViewModel.EffectiveIsSubWindowVisible);
            if (!panelKey.HasValue
                || !Renderers.PanelValueRangeCalculator.TryResolveCurrentPanelRange(
                    _currentSnapshot,
                    panelKey.Value,
                    ViewModel.EffectiveIsSubWindowVisible,
                    out decimal panelMin,
                    out decimal panelMax))
            {
                return false;
            }

            init = new AxisHoldYDragInit(
                panelKey.Value,
                ViewModel.TryGetManualPanelRange(panelKey.Value, out _),
                panelMin,
                panelMax,
                Renderers.AxisScaleMath.ResolveSubPanelScaleType(
                    _currentSnapshot.PriceScale,
                    ViewModel.InvertOscillator));
            return true;
        }

        init = new AxisHoldYDragInit(
            StockAnalyzer.Core.Models.Drawing.PanelKey.Main,
            ViewModel.IsManualYScale,
            _currentSnapshot.MinPrice,
            _currentSnapshot.MaxPrice,
            ViewModel.PriceScale);
        return true;
    }

    private void ClearAxisDragState(bool releasePointer = true)
    {
        _axisDragZone = AxisHitZone.None;
        _axisDragPanelIndex = ChartLayoutExtensions.MainChartPanelIndex;
        _axisDragPanelKey = null;
        _axisDragPanelScaleType = PriceScaleType.Linear;
        _axisDragStartedBeyondDeadzone = false;
        if (releasePointer && _capturedAxisPointer != null)
        {
            _capturedAxisPointer.Capture(null);
        }
        _capturedAxisPointer = null;
    }

    internal static bool IsEventSourceInsideTextBox(object? source)
        => source is TextBox
           || (source is Visual visual && visual.FindAncestorOfType<TextBox>(includeSelf: true) != null);

    private void OnContextRequestedHandler(object? sender, ContextRequestedEventArgs e)
    {
        if (ViewModel == null) return;

        if (e.TryGetPosition(this, out var pos))
        {
            var hit = ResolveAxisHit(pos);
            bool isYAxis = hit.Zone is AxisHitZone.RightYAxis or AxisHitZone.LeftYAxis;
            ViewModel.SetContextMenuAxisTarget(isYAxis, hit.PanelIndex);
        }
        else
        {
            ViewModel.SetContextMenuAxisTarget(false);
        }
    }

    #endregion



    public ChartBaseControl()
    {
        // Initialize InteractionController with DI service if available (Design-time fallback)
        var services = (Application.Current as App)?.Services;
        var strokeCapacity = services?.GetService<StockAnalyzer.Core.Services.IStockAnalyzerSettings>()?.DrawingInteraction.MaxStrokeSamples;
        var presetService = services?.GetService<Services.IDrawingToolPresetService>() ?? Services.DrawingToolPresetService.Shared;
        _freehandAdapter = strokeCapacity.HasValue ? new FreehandPointerAdapter(strokeCapacity.Value, presetService) : new FreehandPointerAdapter(presetService: presetService);
        var magnetService = services?.GetService<Services.Drawing.IMagnetSnapService>();
        var dialogService = services?.GetService<Services.IDialogService>();
        var smartGuideService = services?.GetService<Services.Drawing.ISmartGuideService>();

        var indicatorRenderer = services?.GetService<IndicatorRenderer>() ?? new IndicatorRenderer();
        _vpCoordinator = services?.GetService<VolumeProfileViewportCoordinator>() ?? new VolumeProfileViewportCoordinator(services?.GetService<IDispatcherService>());
        indicatorRenderer.ViewportCoordinator = _vpCoordinator;
        _vpCoordinator.ResultReady += _ => InvalidateVisual();

        _tapCoordinator = services?.GetService<TimeAtPriceViewportCoordinator>() ?? new TimeAtPriceViewportCoordinator(services?.GetService<IDispatcherService>());
        indicatorRenderer.TimeAtPriceCoordinator = _tapCoordinator;
        _tapCoordinator.ResultReady += _ => InvalidateVisual();

        _pipeline = new ChartRenderPipeline(indicatorRenderer);

        _interactionController = (magnetService != null && dialogService != null)
            ? new ChartInteractionController(magnetService, dialogService, smartGuideService, presetService)
            : new ChartInteractionController(
                new Services.Drawing.MagnetSnapService(),
                new Services.DialogService(),
                new Services.Drawing.SmartGuideService(),
                presetService);
        _interactionController.LayeredScene = _layeredScene;

        // Resolve IPythonService for Coordinator (Phase 2 Component Coupling Fix)
        var pythonService = services?.GetService<IPythonService>();
        _dataCoordinator = new ChartDataCoordinator(pythonService);
        _dataCoordinator.SnapshotUpdated += UpdateVolumeProfileCoordinator;
        _dataCoordinator.SnapshotUpdated += UpdateTimeAtPriceCoordinator;

        // Repaint when drawing object settings change (color, thickness, etc.)
        _interactionController.OnObjectEdited = () => InvalidateVisual();

        // Repaint when the selection-idle timer auto-deselects an object (hides its handles)
        _interactionController.OnSelectionIdleTimeout = () => InvalidateVisual();

        // The bars a fixed-period range drawing snaps to when its placement finishes
        _interactionController.RangeSnapCandlesProvider = () => ViewModel?.CreateDrawingCalculationContext().Candles;

        // Forward drawing finished event to ViewModel for tool-specific actions (e.g., DTW search)
        _interactionController.OnDrawingFinished = (obj) =>
        {
            if (ViewModel != null)
            {
                ViewModel.OnDrawingFinished(obj);
            }
        };

        _interactionController.OnObjectDragged = (obj) =>
        {
            if (ViewModel != null && (obj is StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.KalmanFilterProjectionObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.ClothoidCurveProjectionObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.ArimaProjectionObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.FftProjectionObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.HmmProjectionObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.SsaMultiComponentObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.SsaSupportResistanceObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.SsaAnomalyHighlightObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.AutoTimeCycleObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.HarmonicPatternObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.HoughAutoLinesObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.HoughParabolicCurveObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.HoughKeyLevelsObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.HoughResonantFanObject
                || obj is StockAnalyzer.Avalonia.Drawing.Objects.HoughMagneticLineObject
                || obj is StockAnalyzer.Avalonia.Drawing.RelativePerformanceLineObject))
            {
                // Re-trigger search/detection upon drop
                ViewModel.OnDrawingFinished(obj);
            }
        };

        // Enable SkiaSharp rendering

        ClipToBounds = true;
        // _rulerRenderer is now in InteractionController


        // Enable Focus for Key Events
        Focusable = true;

        _interactionController.PixelColorSampler = SamplePixelColor;

        DoubleTapped += OnDoubleTappedHandler;
        ContextRequested += OnContextRequestedHandler;
    }

    /// <summary>
    /// Samples the pixel color from an offscreen snapshot of the current chart render pipeline.
    /// Used by the Eyedropper tool to sample rendered pixel colors without platform GPU lease limitations.
    /// </summary>
    public SKColor? SamplePixelColor(global::Avalonia.Point screenPoint)
    {
        if (ViewModel == null) return null;

        int x = (int)Math.Round(screenPoint.X);
        int y = (int)Math.Round(screenPoint.Y);
        if (x < 0 || y < 0 || x >= Bounds.Width || y >= Bounds.Height)
            return null;

        int width = (int)Math.Max(1, Bounds.Width);
        int height = (int)Math.Max(1, Bounds.Height);

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surface == null) return null;

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        if (_currentLayout != null && _pipeline != null && _dataCoordinator.Transform != null)
        {
            var profile = ChartTypeProfileRegistry.Get(ViewModel.ChartType);
            var mainRenderer = _rendererRegistry.GetRenderer(ViewModel.ChartType);
            var config = profile.CreateRenderConfig(
                ViewModel,
                ViewModel.Candles?.LastOrDefault()?.Close ?? 0,
                _startIndex,
                _visibleCandleCount,
                new StockAnalyzer.Core.Models.Point(_currentMousePosition.X, _currentMousePosition.Y),
                _dataCoordinator.Transform,
                TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0,
                _reverseWatchData,
                _comparisonData);

            _pipeline.Execute(
                canvas,
                _currentLayout.Value,
                _currentSnapshot,
                mainRenderer,
                config,
                ViewModel.ChartType,
                _dataCoordinator.Transform,
                ViewModel.ObjectManager,
                _interactionController.RulerRenderer,
                _currentMousePosition,
                _isCrosshairVisible,
                new Rect(Bounds.Size),
                snapPoint: null,
                _currentDrawingObject,
                _layeredScene,
                ViewModel.RlPresentation,
                (float)RlFontSize,
                _rlForeground);

            using var image = surface.Snapshot();
            using var pixmap = image.PeekPixels();
            if (pixmap != null)
            {
                return pixmap.GetPixelColor(x, y);
            }
        }

        return null;
    }

    // === Hit Test Fix: Ensure this control ALWAYS receives pointer events ===
    // Control (without Background property) does not hit-test in empty areas.
    // Implement ICustomHitTest to make the entire control area interactive.
    public bool HitTest(global::Avalonia.Point point)
    {
        return true; // Always accept hits within the control bounds
    }

    // The chart surface is drawn directly (no child controls), so the base Control returns a
    // NoneAutomationPeer, which the UIA bridge omits from the automation tree together with the
    // wrapper Border/Grid above it. Return a real peer so the chart area is a single addressable
    // node for assistive tech and UI automation (AutomationProperties.AutomationId="ChartCanvas").
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

    #region Constructor

    static ChartBaseControl()
    {
        ViewModelProperty.Changed.AddClassHandler<ChartBaseControl>((control, e) =>
        {
            control.OnViewModelChanged(e.OldValue as ChartViewModel, e.NewValue as ChartViewModel);
        });
    }

    #endregion

    #region ViewModel Change Handling

    private void UnsubscribeFromViewModel()
    {
        if (_subscribedViewModel != null)
        {
            _subscribedViewModel.Indicators.CollectionChanged -= OnIndicatorsCollectionChanged;
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel.ObjectManager.Synced -= OnObjectManagerChanged;
            _subscribedViewModel.LayerService.LayerStateChanged -= QueuePinUpdate;
            _subscribedViewModel.ObjectManager.Projections.Changed -= OnProjectionChanged;
            _subscribedViewModel.ObjectManager.Projections.Clear();
            _subscribedViewModel.ResetViewRequested -= OnResetViewRequested;
            _subscribedViewModel.PanelTransformResolver = null;

            // Critical Fix: Clear large buffers when VM is detached to prevent memory bloat
            // Especially important since ChartBaseControl may be cached by Avalonia's ViewSwitcher.
            _dataCoordinator.ClearAllBuffers();

            _subscribedViewModel = null;
        }
    }

    private void SubscribeToViewModel(ChartViewModel? vm)
    {
        UnsubscribeFromViewModel();
        if (vm != null)
        {
            _subscribedViewModel = vm;
            _subscribedViewModel.Indicators.CollectionChanged += OnIndicatorsCollectionChanged;
            _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            _subscribedViewModel.ObjectManager.Synced += OnObjectManagerChanged;
            _subscribedViewModel.LayerService.LayerStateChanged += QueuePinUpdate;
            _subscribedViewModel.ObjectManager.Projections.Changed += OnProjectionChanged;
            _subscribedViewModel.ResetViewRequested += OnResetViewRequested;
            _subscribedViewModel.PanelTransformResolver = panelIndex =>
                panelIndex < 0 ? _dataCoordinator.Transform : _pipeline.SubWindowTransformCoordinator.GetTransform(panelIndex);
        }
    }

    private void OnResetViewRequested()
    {
        if (ViewModel == null) return;
        _dataCoordinator.ResetXAxisToDefault(ViewModel);
        UpdateSnapshot();
        InvalidateImmediate();
    }

    private readonly SubWindowTransformCoordinator _pinSubPanels = new();
    private bool _pinUpdateQueued;

    private void OnProjectionChanged()
    {
        if (_subscribedViewModel?.ObjectManager.InformationObject is { } hud)
            hud.Snapshot = null;
        SafeInvalidateVisual();
    }

    private void QueuePinUpdate()
    {
        if (_pinUpdateQueued) return;
        _pinUpdateQueued = true;
        global::Avalonia.Threading.Dispatcher.UIThread.Post(RefreshPinnedDrawings, global::Avalonia.Threading.DispatcherPriority.Render);
    }

    private void RefreshPinnedDrawings()
    {
        _pinUpdateQueued = false;
        if (_isRendering) { QueuePinUpdate(); return; }
        if (_subscribedViewModel is not { } vm) return;
        var manager = vm.ObjectManager;
        var projections = manager.Projections;
        projections.BeginFrame();
        var objects = manager.ActiveDrawings;
        var current = _currentDrawingObject;
        bool subPanelsReady = false;
        DrawingCalculationContext? context = null;
        var eligibility = vm.CreateViewportEligibilityContext(_currentSnapshot?.SameAxisComparison != null);
        for (int i = 0; i <= objects.Count; i++)
        {
            bool preview = i == objects.Count;
            var source = preview ? current : objects[i];
            if (source == null || !source.IsVisible || !DrawingPinPolicy.NeedsProjection(source)) continue;
            bool screen = preview ? _interactionController.IsCurrentDrawingEffectiveScreenSpace(vm, source)
                : ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(source, vm.LayerService);
            if (!preview) DrawingPinPolicy.SetDomain(source, screen);
            bool trackMain = DrawingPlacementPolicy.IsMainVisibleStartEnabled(source);
            if (!screen && !trackMain) continue;
            context ??= vm.CreateProjectionContext();
            if (source.PanelIndex >= 0 && !subPanelsReady && _currentSnapshot != null)
            {
                var layout = ChartTypeProfileRegistry.Get(vm.ChartType).LayoutProvider.CreateLayout(
                    new Rect(Bounds.Size), vm.Indicators, vm.EffectiveIsSubWindowVisible, vm.IsMainWindowVisible,
                    EffectiveMarginTop, EffectiveMarginBottom, EffectiveMarginRight, EffectiveMarginLeft);
                _pinSubPanels.UpdateTransforms(layout, _currentSnapshot, _dataCoordinator.Transform,
                    vm.EffectiveIsSubWindowVisible, vm.InvertOscillator);
                subPanelsReady = true;
            }
            ICoordinateTransform? panel = source.PanelIndex < 0 ? _dataCoordinator.Transform :
                subPanelsReady ? _pinSubPanels.GetTransform(source.PanelIndex) : null;
            if (trackMain)
            {
                projections.UpdateMainVisibleStart(source, panel, context.Value,
                    vm.DataRevision, vm.LayerService.Revision, vm.SelectedTimeFrame, vm.IsApplyingRlReplay || vm.RlPresentation != null,
                    eligibility, isEffectiveScreenSpace: screen, special: vm.CalculateSpecialProjectionAsync);
            }
            else
            {
                projections.Update(source, panel, context.Value,
                    vm.DataRevision, vm.LayerService.Revision, vm.SelectedTimeFrame, vm.IsApplyingRlReplay || vm.RlPresentation != null,
                    vm.CalculateSpecialProjectionAsync);
            }
        }
        projections.EndFrame();
    }

    private void OnObjectManagerChanged()
    {
        QueuePinUpdate();
        SafeInvalidateVisual();
    }

    private void OnViewModelChanged(ChartViewModel? oldVm, ChartViewModel? newVm)
    {
        // A replaced view model invalidates any hold-key scale snapshot: end the mode now, without restoring.
        _axisHold?.OnViewModelContextChanged();

        // The scene keeps references to the objects of the manager between frames, so the manager must tell it about every removal before it disposes
        // (D-3). Bound for as long as this control has this view model (not only while attached: the control is cached across tab switches, and a frame
        // queued before a detach may still draw the scene). The old binding goes first, so an old manager never reaches the scene again.
        _sceneRetirementBinding?.Dispose();
        _sceneRetirementBinding = newVm?.ObjectManager.AttachRetirementListener(_layeredScene);

        SubscribeToViewModel(newVm);
        _pipeline.PrepareRlHud(newVm?.RlPresentation, (float)RlFontSize);

        if (newVm != null)
        {
            // Phase 70-12-Fix: Set reattaching flag BEFORE logic execution.
            _isReattaching = true;

            // Reset view on new ViewModel
            if (newVm.ChartType == ChartType.ReverseWatch)
            {
                _dataCoordinator.CalculateReverseWatch(newVm);
            }

            if (newVm.Candles.Count > 0)
            {
                _dataCoordinator.ResetView(newVm.Candles.Count);
            }
            else
            {
                _dataCoordinator.ResetView(0);
            }

            // Sync layout properties
            ChartMarginTop = newVm.ChartMarginTop;
            ChartMarginBottom = newVm.ChartMarginBottom;
            ChartMarginRight = newVm.ChartMarginRight;
            ChartMarginLeft = newVm.ChartMarginLeft;
            IsSubWindowVisible = newVm.EffectiveIsSubWindowVisible;

            UpdateSnapshot(suppressMessages: true);

            _isReattaching = false;
        }

        InvalidateImmediate();
    }



    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // Identity changes (symbol, chart type, time frame, price scale, data availability) end the hold-key scale mode
        // at the moment they happen, without restoring a snapshot that no longer applies.
        _axisHold?.OnViewModelContextChanged();

        if (e.PropertyName == nameof(ChartViewModel.RlPresentation))
            _pipeline.PrepareRlHud(ViewModel?.RlPresentation, (float)RlFontSize);
        // Properties handled specially by Control (interaction/view logic)
        if (e.PropertyName == nameof(ChartViewModel.CurrentTool))
        {
            // Tool logic...
            if (ViewModel?.CurrentTool != DrawingTool.Ruler)
            {
                _interactionController.RulerRenderer.IsActive = false;
            }

            if (_isDrawingNewShape && _currentDrawingObject != null)
            {
                ViewModel?.ObjectManager.RemoveObject(_currentDrawingObject.Id);
                _currentDrawingObject = null;
                _isDrawingNewShape = false;
                _drawingStep = 0;
            }
            _drawingStep = 0;

            // Ensure the chart receives Key events (e.g. Escape) as soon as a drawing
            // tool is selected, without requiring a prior click on the chart area.
            if (ViewModel != null && ViewModel.CurrentTool != DrawingTool.Pointer)
            {
                Focus();
            }

            SafeInvalidateVisual();
        }

        else if (e.PropertyName == nameof(ChartViewModel.IsLoading)) // Handle IsLoading completion
        {
            if (ViewModel != null && !ViewModel.IsLoading)
            {
                // Data loading finished -> Force full update (Logic similar to OnCandlesCollectionChanged but for bulk)
                _dataCoordinator.SyncEffectiveValues(ViewModel); // Ensure ATR/BoxSize based on full data

                // Reset view or Adjust?
                // If new data loaded, we generally want to show the latest.
                // But for P&F, if Box Size changed, we might need full reset.
                // Let's use ResetView logic if count changed significantly, or Adjust.
                // For safety with P&F, let's use AdjustForNewCandles with "AtEnd=true" assumption for new load.
                if (ViewModel.Candles.Count > 0)
                {
                    _dataCoordinator.ResetView(ViewModel.Candles.Count); // Reset to end on fresh load
                }

                SafeUpdateSnapshot();
                _dataCoordinator.CalculateReverseWatch(ViewModel);
                _interactionController.ResetSnapState();
                SafeInvalidateVisual();
            }
        }
        else if (e.PropertyName == nameof(ChartViewModel.IsSubWindowVisible) || e.PropertyName == nameof(ChartViewModel.EffectiveIsSubWindowVisible))
        {
            // Plain StyledProperty mirror: safe to keep in sync even mid-render (no
            // re-entrant coordinator call), only the repaint request needs guarding.
            InvalidateGroupPanelMap();
            IsSubWindowVisible = ViewModel?.EffectiveIsSubWindowVisible ?? true;
            SafeInvalidateVisual();
        }
        else if (e.PropertyName == nameof(ChartViewModel.ChartMarginTop))
        {
            ChartMarginTop = ViewModel?.ChartMarginTop ?? StockAnalyzer.Core.ChartConstants.MarginTop;
            SafeInvalidateVisual();
        }
        else if (e.PropertyName == nameof(ChartViewModel.ChartMarginBottom))
        {
            ChartMarginBottom = ViewModel?.ChartMarginBottom ?? StockAnalyzer.Core.ChartConstants.MarginBottom;
            SafeInvalidateVisual();
        }
        else if (e.PropertyName == nameof(ChartViewModel.ChartMarginRight))
        {
            ChartMarginRight = ViewModel?.ChartMarginRight ?? StockAnalyzer.Core.ChartConstants.MarginRight;
            SafeInvalidateVisual();
        }
        else if (e.PropertyName == nameof(ChartViewModel.ChartMarginLeft))
        {
            ChartMarginLeft = ViewModel?.ChartMarginLeft ?? StockAnalyzer.Core.ChartConstants.MarginLeft;
            SafeInvalidateVisual();
        }
        else if (e.PropertyName == nameof(ChartViewModel.Candles))
        {
            OnCandlesUpdated();
        }
        else
        {
            if (_suppressVmSnapshotSync &&
                (e.PropertyName == nameof(ChartViewModel.IsManualYScale) ||
                 e.PropertyName == nameof(ChartViewModel.ManualScaleRevision)))
            {
                return;
            }

            // Delegate logic to DataCoordinator
            var updateAction = _dataCoordinator.OnViewModelPropertyChanged(e.PropertyName, ViewModel);

            if (updateAction.HasFlag(ChartUpdateAction.UpdateSnapshot))
            {
                SafeUpdateSnapshot();
            }

            // InvalidateVisual is practically always needed if we are here (property changed on VM)
            SafeInvalidateVisual();
        }
    }

    /// <summary>
    /// Guards against re-entrant snapshot recomputation while <see cref="Render"/> is on the
    /// call stack: Render's Layout Sync Guard already calls UpdateSnapshot once for the
    /// current frame, and a nested call here would re-enter ChartDataCoordinator.UpdateSnapshot
    /// while its own fields are still being mutated by the outer call.
    /// </summary>
    private void SafeUpdateSnapshot()
    {
        if (_isRendering) return;
        UpdateSnapshot();
    }

    /// <summary>
    /// Guards against calling InvalidateVisual while <see cref="Render"/> is on the call stack,
    /// which Avalonia disallows ("Visual was invalidated during the render pass"). The frame
    /// currently being painted already reflects the state that triggered this call.
    /// </summary>
    private void SafeInvalidateVisual()
    {
        if (_isRendering) return;
        if (!global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            global::Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateImmediate, DispatcherPriority.Render);
            return;
        }
        InvalidateImmediate();
    }

    private void InvalidateImmediate()
    {
        _pointerInvalidateQueued = false;
        InvalidateVisual();
    }

    private void ScheduleCrosshairInvalidate()
    {
        if (_pointerInvalidateQueued || _isRendering)
        {
            return;
        }

        _pointerInvalidateQueued = true;
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _pointerInvalidateQueued = false;
            if (!this.IsAttachedToVisualTree() || _isRendering)
            {
                return;
            }

            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    private void InvalidateGroupPanelMap()
    {
        if(!_layeredScene.HasBoundLeaves)return;
        _lastPanelRevision=-1;
        _layeredScene.InvalidateCache();
    }

    private void OnIndicatorsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        InvalidateGroupPanelMap();
        UpdateSnapshot();
        InvalidateImmediate();
    }

    private void OnCandlesUpdated()
    {
        if (ViewModel?.Candles == null) return;

        // Fix: Suppress updates during bulk data loading (prevent flicker/instability)
        if (ViewModel.IsLoading) return;

        // Always reset logic or keep pos logic
        bool wasAtEnd = (_startIndex + _visibleCandleCount >= _currentSnapshot.Candles.Count);
        if (_currentSnapshot.Candles.Count == 0 && ViewModel.Candles.Count > 0) wasAtEnd = true;

        if (ViewModel != null)
        {
            // Fix: Ensure Box/Brick sizes are recalculated based on new data (ATR)
            _dataCoordinator.SyncEffectiveValues(ViewModel);
            _dataCoordinator.AdjustForNewCandles(ViewModel.Candles.Count, wasAtEnd);
        }

        SafeUpdateSnapshot();
        _dataCoordinator.CalculateReverseWatch(ViewModel); // Recalc RW
        _interactionController.ResetSnapState(); // Clear snap marker on data reload
        SafeInvalidateVisual();
    }

    protected void UpdateSnapshot(bool suppressMessages = false)
    {
        // Phase 70-12-Fix: Force suppression during re-attachment lifecycle
        bool effectiveSuppression = suppressMessages || _isReattaching;

        if (ViewModel == null) return;
        // Phase 3.5: Delegate to ChartDataCoordinator
        _dataCoordinator.UpdateSnapshot(ViewModel, new Rect(Bounds.Size), effectiveSuppression);
        if (_isRendering) QueuePinUpdate();
        else RefreshPinnedDrawings();

        if (ViewModel != null && ViewModel.ChartType == ChartType.ReverseWatch)
        {
            ViewModel.LatestReverseWatchPoint = _reverseWatchData?.Points?.LastOrDefault();
        }

        UpdateVolumeProfileCoordinator();
        UpdateTimeAtPriceCoordinator();
    }





    #endregion

    #region Rendering

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        _isRendering = true;
        try
        {
            if (ViewModel == null) return;
            ViewModel.LastRenderWidth = Bounds.Width;
            ViewModel.LastRenderHeight = Bounds.Height;

            if (ViewModel.IsDisplayOff)
            {
                var text = "Display is OFF";
                var typeface = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
                var formattedText = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 24, Brushes.Gray);
                var textPos = new global::Avalonia.Point((Bounds.Width - formattedText.Width) / 2, (Bounds.Height - formattedText.Height) / 2);
                context.DrawText(formattedText, textPos);
                return;
            }

            if (_currentSnapshot == null || _currentSnapshot.Candles == null || _currentSnapshot.Candles.Count == 0)
            {
                return;
            }

            if (_dataCoordinator.Transform is GenericCoordinateTransform gct)
            {
                // WebAI Fix: Comprehensive Layout Sync Guard
                // Check for Margin, Base Chart Type, and Physical Dimension changes.
                // This ensures that if Bounds change (Startup/Flyout) or Margins change (User Settings),
                // the Transform and Snapshot are immediately synchronized before the DrawCall.
                if (gct.Metadata.IsSubWindowVisible != ViewModel.EffectiveIsSubWindowVisible ||
                    gct.Metadata.IsMainWindowVisible != ViewModel.IsMainWindowVisible ||
                    gct.Metadata.BaseChartType != ViewModel.ChartType ||
                    Math.Abs(gct.ViewportX - EffectiveMarginLeft) > 0.5 ||
                    Math.Abs(gct.ViewportY - EffectiveMarginTop) > 0.5 ||
                    Math.Abs(gct.CanvasWidth - Bounds.Width) > 0.5 ||
                    Math.Abs(gct.CanvasHeight - Bounds.Height) > 0.5)
                {
                    UpdateSnapshot(true);
                    // Reference 'gct' may now be stale (new transform built in UpdateSnapshot). Re-fetch.
                    if (_dataCoordinator.Transform is GenericCoordinateTransform gctNew)
                    {
                        gct = gctNew;
                    }
                }
            }

            // Phase 5: Get Profile and create Renderer/Layout/Config via Profile
            var profile = ChartTypeProfileRegistry.Get(ViewModel.ChartType);

            var config = profile.CreateRenderConfig(
                ViewModel,
                ViewModel.Candles.LastOrDefault()?.Close ?? 0,
                _startIndex,
                _visibleCandleCount,
                new StockAnalyzer.Core.Models.Point(_currentMousePosition.X, _currentMousePosition.Y),
                _dataCoordinator.Transform,
                TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0,
                _reverseWatchData,
                _comparisonData);

            // Create Layout Context (Centralized Layout Logic)
            // FIX: Pass actual effective margins (synchronized with ViewModel) to the layout provider.
            // This ensures the RENDERING layout matches the COORDINATOR layout and the TRANSFORM.
            var layout = profile.LayoutProvider.CreateLayout(new Rect(Bounds.Size), ViewModel.Indicators, config.IsSubWindowVisible,
                ViewModel.IsMainWindowVisible,
                EffectiveMarginTop, EffectiveMarginBottom, EffectiveMarginRight, EffectiveMarginLeft);
            _currentLayout = layout;
            _lastLeftAxisVisible = config.LeftYAxisScale is { IsVisible: true };
            _lastTopAxisVisible = config.TopXAxisScale is { IsVisible: true };

            // Get Renderer from Registry
            var mainRenderer = _rendererRegistry.GetRenderer(ViewModel.ChartType);

            if (ViewModel.ObjectManager?.InformationObject is { Snapshot: null, IsVisible: true } info &&
                ViewModel.Candles != null && ViewModel.Candles.Count > 0)
            {
                var targetCandle = ViewModel.Candles.LastOrDefault();
                if (targetCandle != null)
                {
                    info.Snapshot = StockAnalyzer.Avalonia.Drawing.ChartInformationDataProvider.Extract(
                        ViewModel, targetCandle.Timestamp, targetCandle.Close);
                }
            }

            UpdateLayeredScene();

            context.Custom(new ChartDrawOperation(
                new Rect(Bounds.Size),
                _currentSnapshot,
                ViewModel.ChartType,
                mainRenderer,
                _pipeline,
                _currentMousePosition,
                _isCrosshairVisible,
                new Rect(Bounds.Size),
                _interactionController.RulerRenderer,

                ViewModel.ObjectManager,
                _dataCoordinator.Transform,
                config,
                layout, // Passed Layout
                _lastSnapChartPoint.HasValue && _dataCoordinator.Transform != null ?
                    new global::Avalonia.Point(
                        // Pixel Snap X to match CandleStickRenderer (Math.Floor(x) + 0.5f)
                        Math.Floor(_dataCoordinator.Transform.ChartToScreen(_lastSnapChartPoint.Value).X) + 0.5,
                        _dataCoordinator.Transform.ChartToScreen(_lastSnapChartPoint.Value).Y
                    ) : null,
                _currentDrawingObject, // Pass Current Drawing Object (evaluated via property: Freehand/Highlighter or Controller)
                _layeredScene, ViewModel.RlPresentation, (float)RlFontSize, _rlForeground,
                _hoveredAxis,
                _currentDrawingObject != null && _interactionController.IsCurrentDrawingEffectiveScreenSpace(ViewModel, _currentDrawingObject),
                ViewModel.AiOverlayStore.CurrentSnapshot
                ));
        }
        finally
        {
            _isRendering = false;
        }
    }

    private void UpdateLayeredScene()
    {
        if (ViewModel == null) return;

        var layerService = ViewModel.LayerService;
        var currentContext = ViewModel.ObjectManager.CurrentContext;
        long layerRevision = layerService.Revision;
        long objectRevision = ViewModel.ObjectManager.Revision;
        int panelRevision = ViewModel.Indicators?.Count ?? 0;

        // Warm-path fast exit: If revisions and context have not changed, zero allocation and zero work!
        if (layerRevision == _lastLayerRevision &&
            objectRevision == _lastObjectRevision &&
            panelRevision == _lastPanelRevision &&
            currentContext == _lastDrawingContext)
        {
            return;
        }

        var objects = ViewModel.ObjectManager.Objects;
        _cachedObjectsDict.Clear();

        for (int i = 0; i < objects.Count; i++)
        {
            var obj = objects[i];
            _cachedObjectsDict[obj.Id] = obj;

            // Zero-allocation registration check
            if (!layerService.IsObjectRegistered(obj.Id))
            {
                var panelKey = obj.PanelIndex == -1
                    ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main
                    : DrawingPanelResolver.TryResolvePanelKey(obj.PanelIndex, ViewModel.Indicators, ViewModel.IsSubWindowVisible)
                      ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(obj.PanelIndex);
                layerService.AddObjectToLayer(obj.Id, panelKey);
            }
        }

        // Re-read layer revision in case any unassigned objects were registered
        layerRevision = layerService.Revision;

        _layeredScene.UpdateScene(
            currentContext,
            layerRevision,
            objectRevision,
            panelRevision,
            layerService.GetAllLayers(),
            _cachedObjectsDict,
            panelKey => DrawingPanelResolver.IsPanelPresent(panelKey, ViewModel.Indicators, ViewModel.IsSubWindowVisible),includeGroups:true);

        _lastLayerRevision = layerRevision;
        _lastObjectRevision = objectRevision;
        _lastPanelRevision = panelRevision;
        _lastDrawingContext = currentContext;
    }

    #endregion

    #region Pointer Events

    private float GetRenderMarginTop()
    {
        return EffectiveMarginTop;
    }

    /// <summary>
    /// Chooses which panel governs a pointer event: the origin panel of an in-progress gesture when
    /// one is active (<paramref name="activeGesturePanelIndex"/> is non-null), otherwise the panel
    /// currently under the pointer. The pin is symmetric — it covers the main chart
    /// (<c>-1</c>) exactly as it covers a sub-panel (<c>0..K-1</c>) — so straying the pointer over a
    /// different panel never swaps the coordinate transform mid-gesture, which would write the point
    /// back in the wrong value scale (indicator magnitude vs. price).
    /// </summary>
    internal static int ResolveGesturePanelIndex(int? activeGesturePanelIndex, int pointerPanelIndex)
        => activeGesturePanelIndex ?? pointerPanelIndex;

    /// <summary>
    /// Resolves which panel a pointer position targets and returns the coordinates + transform to
    /// hand to <see cref="ChartInteractionController"/>. When the target is the main chart (or a
    /// panel has no transform yet), this returns the existing main-chart values unchanged so
    /// main-chart interaction is byte-for-byte identical. <paramref name="activeGestureObject"/>,
    /// when set, pins the whole gesture to the panel it started on — the main chart included — for
    /// the gesture's entire lifetime, regardless of where the pointer strays.
    /// </summary>
    private (int PanelIndex, global::Avalonia.Point ChartPos, Drawing.ICoordinateTransform Transform, float MarginTop) ResolvePointerTarget(
        global::Avalonia.Point position, float renderMarginTop, Drawing.IChartObject? activeGestureObject)
    {
        var mainPos = new global::Avalonia.Point(position.X - EffectiveMarginLeft, position.Y - renderMarginTop);

        if (_currentLayout is not { } layout || layout.PanelAreas == null || layout.PanelAreas.Count == 0)
            return (-1, mainPos, _dataCoordinator.Transform, renderMarginTop);

        int panel = ResolveGesturePanelIndex(activeGestureObject?.PanelIndex, layout.ResolvePanelIndex(position));

        if (panel < 0 || panel >= layout.PanelAreas.Count)
            return (-1, mainPos, _dataCoordinator.Transform, renderMarginTop);

        var subTransform = _pipeline.SubWindowTransformCoordinator.GetTransform(panel);
        if (subTransform == null)
            return (-1, mainPos, _dataCoordinator.Transform, renderMarginTop);

        var pa = layout.PanelAreas[panel];
        var panelPos = new global::Avalonia.Point(position.X - EffectiveMarginLeft, position.Y - (float)pa.Top);
        return (panel, panelPos, subTransform, (float)pa.Top);
    }

    /// <summary>
    /// True for pointer classifications that are visible chart regions but NOT drawing surfaces —
    /// currently the reserved-but-empty volume band. Drawing hit-test, hover and shape creation are
    /// suppressed there; panning and the crosshair are not.
    /// </summary>
    private static bool IsNonDrawingSurface(int panelClass)
        => panelClass == ChartLayoutExtensions.VolumeAreaPanelIndex;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        try
        {
            base.OnSizeChanged(e);
            if (ViewModel != null)
            {
                if (!_isViewInitialized && e.NewSize.Width > 0 && ViewModel.Candles.Count > 0)
                {
                    // WebAI Fix: ScreenBounds must be populated via UpdateSnapshot before ResetView works
                    UpdateSnapshot(suppressMessages: true);
                    _dataCoordinator.ResetView(ViewModel.Candles.Count);
                    _isViewInitialized = true;
                    UpdateSnapshot(suppressMessages: true);
                }
                else
                {
                    UpdateSnapshot(suppressMessages: true);
                }
                InvalidateVisual();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChartBaseControl] OnSizeChanged Error: {ex}");
            throw; // Re-throw to ensure we don't hide it, but we logged it!
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        try
        {
            base.OnAttachedToVisualTree(e);
            AttachAxisHoldWindow();
            if (ViewModel != null)
            {
                SubscribeToViewModel(ViewModel);

                UpdateSnapshot(suppressMessages: true);
                InvalidateVisual();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChartBaseControl] OnAttached Error: {ex}");
            throw;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _pointerInvalidateQueued = false;
        base.OnDetachedFromVisualTree(e);
        DetachAxisHoldWindow();

        if (_freehandAdapter.IsActive)
        {
            _freehandAdapter.HandleCancel(DrawingCancelReason.ContextChanged, out _);
            _isDrawingNewShape = false;
        }

        _pointerMovedSubscription?.Dispose();
        _pointerMovedSubscription = null;

        UnsubscribeFromViewModel();

        // Phase 70-12-Fix: DO NOT dispose renderers/pipeline here.
        // ViewSwitcher caches this control and re-attaches it on tab switch.
        // Disposing native SkiaSharp resources (SKPaint, etc.) here causes
        // 0xc0000005 Access Violation when Render() accesses them after re-attachment.
        // These resources are owned by the control instance and should live as long as it does.
    }

    // Drawing State - Delegated to ChartInteractionController (continued)
    // private bool _isDrawingRuler - Moved to InteractionController
    // private bool _isDrawingRuler - Moved to InteractionController
    private ChartPoint? _lastSnapChartPoint
    {
        get => _interactionController.LastSnapChartPoint;
        set => _interactionController.LastSnapChartPoint = value;
    }


    // NOTE: GetMagnetSnap logic has been delegated to ChartInteractionController.
    // The inline method has been removed to reduce code duplication.

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RlTextBrushProperty && RlTextBrush is global::Avalonia.Media.ISolidColorBrush rlBrush)
        { var c = rlBrush.Color; _rlForeground = new SKColor(c.R, c.G, c.B, c.A); InvalidateVisual(); }
        if (change.Property == RlFontSizeProperty) { _pipeline?.PrepareRlHud(ViewModel?.RlPresentation, (float)RlFontSize); InvalidateVisual(); }

        if (change.Property == ChartMarginTopProperty ||
            change.Property == ChartMarginBottomProperty ||
            change.Property == ChartMarginRightProperty ||
            change.Property == ChartMarginLeftProperty ||
            change.Property == IsSubWindowVisibleProperty)
        {
            UpdateSnapshot(suppressMessages: true);
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_draggedObject != null || _currentDrawingObject != null) QueuePinUpdate();

        var position = e.GetPosition(this);
        var renderMarginTop = GetRenderMarginTop();
        var chartX = position.X - EffectiveMarginLeft;
        var chartWidth = Bounds.Width - EffectiveMarginLeft - EffectiveMarginRight;

        // Hold-key axis scale mode (Alt+1/2/3): consumes the drag step; ends itself when Alt is no longer held.
        if (HandleAxisHoldPointerMoved(position, e.KeyModifiers))
        {
            e.Handled = true;
            return;
        }

        // Captured samples use the same panel coordinates as Press and Release.
        // Clipping belongs to rendering; clamping here would alter the stroke.
        if (_freehandAdapter.IsActive)
        {
            _currentMousePosition = position;
            var freehandTarget = ResolvePointerTarget(position, renderMarginTop, _freehandAdapter.PreviewObject);

            if (_freehandAdapter.HandlePointerMoved(position, freehandTarget.ChartPos, e.Pointer.Id, freehandTarget.Transform, out bool freehandNeedsUpdate))
            {
                if (freehandNeedsUpdate)
                {
                    InvalidateImmediate();
                }
                e.Handled = true;
                return;
            }
            e.Handled = true;
            return;
        }

        if (_axisDragZone != AxisHitZone.None && ViewModel != null)
        {
            _isCrosshairVisible = false;
            HoveredCandle = null;

            if (_axisDragZone is AxisHitZone.RightYAxis or AxisHitZone.LeftYAxis)
            {
                double dy = position.Y - _axisDragStartPos.Y;
                if (Math.Abs(dy) >= Common.ChartConstants.AxisDragDeadzonePx)
                {
                    _axisDragStartedBeyondDeadzone = true;
                }

                if (_axisDragStartedBeyondDeadzone)
                {
                    if (Math.Abs(dy) < Common.ChartConstants.AxisDragDeadzonePx)
                    {
                        RestoreManualYScaleFromControl(
                            _axisDragPanelKey,
                            _axisDragInitialIsManual,
                            _axisDragInitialMinPrice,
                            _axisDragInitialMaxPrice);
                    }
                    else if (Common.AxisRangeMath.ComputeScaledYRange(
                        _axisDragInitialMinPrice,
                        _axisDragInitialMaxPrice,
                        dy,
                        Common.ChartConstants.AxisDragDeadzonePx,
                        Common.ChartConstants.YAxisDragSensitivity,
                        _axisDragPanelScaleType) is { } scaledY)
                    {
                        ApplyManualYRangeFromControl(_axisDragPanelKey, scaledY.Min, scaledY.Max);
                    }

                    UpdateSnapshot();
                    InvalidateImmediate();
                }
            }
            else if (_axisDragZone is AxisHitZone.BottomXAxis or AxisHitZone.TopXAxis)
            {
                double dx = position.X - _axisDragStartPos.X;
                if (Math.Abs(dx) >= Common.ChartConstants.AxisDragDeadzonePx)
                {
                    _axisDragStartedBeyondDeadzone = true;
                }

                if (_axisDragStartedBeyondDeadzone)
                {
                    if (Math.Abs(dx) < Common.ChartConstants.AxisDragDeadzonePx)
                    {
                        _dataCoordinator.Viewport.ForceVisibleRange(_axisDragInitialStartUnit, _axisDragInitialEndUnit);
                    }
                    else
                    {
                        _dataCoordinator.ApplyXAxisDragZoom(
                            _axisDragInitialPixelsPerUnit,
                            _axisDragInitialEndUnit,
                            dx,
                            ViewModel.ChartType);
                    }

                    UpdateSnapshot();
                    InvalidateImmediate();
                }
            }

            e.Handled = true;
            return;
        }

        if (!_interactionController.IsDragging && !IsActiveDrawingOrDragInProgress())
        {
            var hoverAxis = ResolveAxisHit(position);
            if (hoverAxis.Zone != AxisHitZone.None)
            {
                bool hoverChanged = hoverAxis != _hoveredAxis;
                _hoveredAxis = hoverAxis;
                Cursor = CursorForAxisZone(hoverAxis.Zone);
                if (hoverAxis.Zone is AxisHitZone.BottomXAxis or AxisHitZone.TopXAxis)
                {
                    // Preserve horizontal column/candle tracking across top and bottom X-axis strips
                    // while keeping the axis strip cursor and hover highlight active.
                    UpdateCrosshairAtPointer(position);
                    _isCrosshairVisible = false;
                }
                else
                {
                    HoveredCandle = null;
                    _isCrosshairVisible = false;
                    _interactionController.ClearCrosshairPosition(ViewModel?.Symbol ?? string.Empty);
                }
                if (hoverChanged)
                {
                    InvalidateImmediate();
                }
                return;
            }

            if (_hoveredAxis.Zone != AxisHitZone.None)
            {
                _hoveredAxis = AxisHitResult.None;
                Cursor = Cursor.Default;
                InvalidateImmediate();
            }
        }

        // Clamp chartX to [0, chartWidth] to prevent interaction in margins
        if (chartX < 0 || chartX > chartWidth)
        {
            HoveredCandle = null;
            _isCrosshairVisible = false;
            _interactionController.ClearCrosshairPosition(ViewModel?.Symbol ?? string.Empty);
            InvalidateImmediate();
            return;
        }

        _currentMousePosition = position;
        _isCrosshairVisible = true;
        UpdateCrosshairAnchor(position, chartX);

        var chartPosition = new global::Avalonia.Point(chartX, position.Y - renderMarginTop); // Adjust for Chart Area

        // Route the move to the panel of the in-progress gesture, or the panel under the pointer.
        var moveTarget = ResolvePointerTarget(position, renderMarginTop, _currentDrawingObject ?? _draggedObject);

        // The reserved-but-empty volume band (and true outside-gaps) are not drawing surfaces: skip
        // drawing hit-test / hover there so no phantom handle reacts on a main-chart object using a
        // volume-band Y. Panning (when already dragging) and the crosshair still run below.
        int panelClass = _currentLayout is { } moveLayout
            ? moveLayout.ResolvePanelIndex(position)
            : ChartLayoutExtensions.MainChartPanelIndex;
        bool suppressDrawingInteraction = IsNonDrawingSurface(panelClass)
            && _currentDrawingObject is null && _draggedObject is null
            && !_interactionController.IsDragging;

        // Delegate to Controller
        bool interactionHandled = false;
        bool needsUpdate = false;
        if (!suppressDrawingInteraction)
        {
            interactionHandled = _interactionController.HandlePointerMoved(
                position,
                moveTarget.ChartPos,
                ViewModel,
                moveTarget.Transform,
                _currentSnapshot,
                new Rect(Bounds.Size),
                EffectiveMarginLeft,
                moveTarget.MarginTop,
                out needsUpdate,
                e.KeyModifiers,
                moveTarget.PanelIndex);
        }

        // Panning Application (Controller manages state, Control applies)
        if (!interactionHandled && _interactionController.IsDragging)
        {
            var deltaX = position.X - _interactionController.LastDragPoint.X;

            // Delegate pan calculation vs chart width
            chartWidth = Bounds.Width - EffectiveMarginLeft - EffectiveMarginRight;
            int totalCandles = ViewModel?.Candles?.Count ?? 0;

            var futureOffset = ViewModel?.RequiredFutureOffset ?? 0;
            bool xPanned = _dataCoordinator.ApplyPan(deltaX, chartWidth, totalCandles, ViewModel?.ChartType ?? ChartType.Candlestick, futureOffset);
            bool yPanned = false;

            if (ViewModel != null
                && ViewModel.CanUseManualYScale
                && _panPanelKey is { } panKey
                && _currentLayout is { } panLayout)
            {
                double totalDeltaY = position.Y - _panStartPos.Y;
                if (panKey.Kind == StockAnalyzer.Core.Models.Drawing.PanelKind.Main)
                {
                    if (ViewModel.IsManualYScale
                        && panLayout.ChartArea.Height > 0
                        && Common.AxisRangeMath.ComputePannedYRange(
                            _panInitialMinPrice,
                            _panInitialMaxPrice,
                            totalDeltaY,
                            panLayout.ChartArea.Height,
                            StockAnalyzer.Core.ChartConstants.AxisPaddingY,
                            ViewModel.PriceScale) is { } pannedMainY)
                    {
                        ApplyManualYRangeFromControl(panKey, pannedMainY.Min, pannedMainY.Max);
                        yPanned = true;
                    }
                }
                else if (ViewModel.TryGetManualPanelRange(panKey, out _)
                         && _panPanelArea.Height > 0
                         && Common.AxisRangeMath.ComputePannedYRange(
                             _panInitialMinPrice,
                             _panInitialMaxPrice,
                             totalDeltaY,
                             _panPanelArea.Height,
                             StockAnalyzer.Core.ChartConstants.AxisPaddingY,
                             _panPanelScaleType) is { } pannedSubY)
                {
                    ApplyManualYRangeFromControl(panKey, pannedSubY.Min, pannedSubY.Max);
                    yPanned = true;
                }
            }

            if (xPanned || yPanned)
            {
                _interactionController.LastDragPoint = position; // Commit the move
                UpdateSnapshot();
                needsUpdate = true;
            }
        }

        // Update Crosshair Data immediately (never delay DataWindow / HoveredCandle updates)
        UpdateCrosshairAtPointer(position);

        if (_interactionController.IsDragging || needsUpdate)
        {
            InvalidateImmediate();
        }
        else
        {
            ScheduleCrosshairInvalidate();
        }
    }

    private void UpdateCrosshairAtPointer(global::Avalonia.Point position)
    {
        var chartX = position.X - EffectiveMarginLeft;
        var chartWidth = Bounds.Width - EffectiveMarginLeft - EffectiveMarginRight;

        if (chartX < 0 || chartX > chartWidth)
        {
            HoveredCandle = null;
            _isCrosshairVisible = false;
            _interactionController.ClearCrosshairPosition(ViewModel?.Symbol ?? string.Empty);
            return;
        }

        _currentMousePosition = position;
        _isCrosshairVisible = true;
        UpdateCrosshairAnchor(position, chartX);

        if (_currentSnapshot.Candles.Count > 0)
        {
            var renderMarginTop = GetRenderMarginTop();
            int index = _dataCoordinator.GetCandleIndexAt(chartX, new Rect(Bounds.Size));

            CoreCandleData? hoveredCandle = null;
            if (index >= 0 && index < _currentSnapshot.Candles.Count)
            {
                // The column under the pointer is chosen by the horizontal position alone, on every chart type.
                hoveredCandle = _currentSnapshot.Candles[index];
            }

            HoveredCandle = hoveredCandle;
            var symbol = ViewModel?.Symbol ?? string.Empty;
            var tlbCount = _dataCoordinator.GetThreeLineBreakCount(index);
            StockAnalyzer.Core.Models.Analysis.ReverseWatchCurvePoint? rwPoint = null;
            if (ViewModel?.ChartType == ChartType.ReverseWatch)
            {
                rwPoint = _dataCoordinator.GetNearestReverseWatchPoint(chartX, position.Y - renderMarginTop, new Rect(Bounds.Size));
                if (ViewModel != null)
                {
                    ViewModel.LatestReverseWatchPoint = _reverseWatchData?.Points?.LastOrDefault();
                }
            }
            _interactionController.UpdateCrosshairPosition(index, hoveredCandle, symbol, tlbCount, rwPoint, position.Y, position.X, position.Y);
        }
    }



    private void UpdateCrosshairAnchor(global::Avalonia.Point position, double chartX)
    {
        if (ViewModel == null
            || _currentLayout is not { } curLayout
            || curLayout.ChartArea.Width <= 0
            || curLayout.ChartArea.Height <= 0
            || _dataCoordinator.Transform == null)
        {
            return;
        }

        var area = curLayout.ChartArea;
        var localPoint = new global::Avalonia.Point(position.X - area.X, position.Y - area.Y);
        var chartPt = _dataCoordinator.Transform.ScreenToChart(localPoint);
        double nx = Math.Clamp((position.X - area.X) / area.Width, 0.0, 1.0);
        double ny = Math.Clamp((position.Y - area.Y) / area.Height, 0.0, 1.0);
        DateTime? anchorTime = (ViewModel.ChartType == ChartType.ReverseWatch || chartPt.Time == DateTime.MinValue)
            ? null
            : chartPt.Time;
        int anchorIndex = _currentSnapshot.Candles.Count > 0
            ? _dataCoordinator.GetCandleIndexAt(chartX, new Rect(Bounds.Size))
            : -1;
        ViewModel.LastCrosshairAnchor = new StockAnalyzer.Core.Models.Export.ExportCrosshairAnchor(
            anchorTime,
            chartPt.Price,
            anchorIndex,
            nx,
            ny);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        QueuePinUpdate();

        // Hold-key axis scale mode (Alt+1/2/3) goes first: a press with Alt missing ends the mode (rollback) and falls through
        // to the normal handling below; a press with Alt held starts/ignores the scale drag and is consumed here.
        if (HandleAxisHoldPointerPressed(e))
        {
            e.Handled = true;
            return;
        }

        // Before hit-testing: pick up drawings another tab persisted so the pressed object is a current one.
        // Not while a shape is being created: the preview is held by the interaction controller and only enters the
        // manager when the shape is completed, so that completing edit refreshes through DrawingEditCoordinator instead.
        if (!_interactionController.IsDrawingNewShape && !_freehandAdapter.IsActive)
        {
            ViewModel?.RefreshDrawingsIfStale();
        }

        Focus(); // Ensure control receives Key events

        // CANCEL DRAWING LOGIC (Ctrl + Click) - REMOVED
        // Replaced by OnKeyDown (Ctrl Key Press)

        var point = e.GetCurrentPoint(this);
        var position = e.GetPosition(this);

        // Match Render margin logic
        // Match Render margin logic
        float renderMarginTop = GetRenderMarginTop();

        // CRITICAL FIX (WebAI Review): e.GetPosition(this) returns control-LOCAL coordinates.
        // Do NOT subtract Bounds.X/Y - that was the cause of the offset mismatch.
        // Only subtract chart margins to get Chart Area relative coordinates.
        var chartPosition = new global::Avalonia.Point(
            position.X - EffectiveMarginLeft,
            position.Y - renderMarginTop);


        // Important: Clamp chartPosition or handle out-of-bounds in Transform?
        // Transform assumes relative to ChartArea (0,0 is TopLeft of Chart).

        if (point.Properties.IsLeftButtonPressed)
        {
            if (!IsActiveDrawingOrDragInProgress() && ViewModel != null)
            {
                var axisHit = ResolveAxisHit(position);
                if (axisHit.Zone != AxisHitZone.None)
                {
                    _axisDragZone = axisHit.Zone;
                    _axisDragPanelIndex = axisHit.PanelIndex;
                    _axisDragStartPos = position;
                    _axisDragStartedBeyondDeadzone = false;
                    _hoveredAxis = axisHit;

                    if (axisHit.Zone is AxisHitZone.RightYAxis or AxisHitZone.LeftYAxis)
                    {
                        if (!TryCaptureYAxisDragInit(axisHit.PanelIndex, out var yInit))
                        {
                            ClearAxisDragState(releasePointer: false);
                            return;
                        }

                        _axisDragPanelKey = yInit.PanelKey;
                        _axisDragInitialIsManual = yInit.IsManual;
                        _axisDragInitialMinPrice = yInit.Min;
                        _axisDragInitialMaxPrice = yInit.Max;
                        _axisDragPanelScaleType = yInit.ScaleType;
                    }
                    else
                    {
                        _axisDragPanelKey = null;
                        _axisDragInitialPixelsPerUnit = _dataCoordinator.Viewport.PixelsPerUnit;
                        _axisDragInitialStartUnit = _dataCoordinator.Viewport.VisibleStartUnit;
                        _axisDragInitialEndUnit = _dataCoordinator.Viewport.VisibleEndUnit;
                    }

                    _capturedAxisPointer = e.Pointer;
                    _isCrosshairVisible = false;
                    HoveredCandle = null;
                    Cursor = CursorForAxisZone(axisHit.Zone);
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    return;
                }
            }

            // Route the press to the panel under the pointer (main chart when panel < 0).
            var target = ResolvePointerTarget(position, renderMarginTop, _currentDrawingObject ?? _draggedObject);

            // A press on the reserved-but-empty volume band is not a drawing action: fall straight
            // through to Pan instead of a phantom pick/create (no gesture is in progress here).
            int pressPanelClass = _currentLayout is { } pressLayout
                ? pressLayout.ResolvePanelIndex(position)
                : ChartLayoutExtensions.MainChartPanelIndex;
            bool allowDrawingInteraction = !(IsNonDrawingSurface(pressPanelClass)
                && _currentDrawingObject is null && _draggedObject is null);

            // Shift-click object deletion / modifier override takes precedence before drawing tools
            if (allowDrawingInteraction && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                if (_freehandAdapter.IsActive)
                {
                    var shiftPanelKey = target.PanelIndex < 0
                        ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main
                        : (StockAnalyzer.Avalonia.Drawing.DrawingPanelResolver.TryResolvePanelKey(target.PanelIndex, ViewModel?.Indicators, ViewModel?.IsSubWindowVisible ?? false)
                           ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(target.PanelIndex));

                    if (_freehandAdapter.HandleModifierComplete(ViewModel, target.PanelIndex, shiftPanelKey, out bool freehandNeedsUpdate))
                    {
                        _isDrawingNewShape = false;
                        if (ViewModel?.ObjectManager != null)
                        {
                            _interactionController.ArmOrResetSelectionIdleTimer(ViewModel.ObjectManager);
                        }
                        if (freehandNeedsUpdate)
                        {
                            InvalidateVisual();
                        }
                        e.Handled = true;
                        return;
                    }
                }
                else if (_interactionController.HandlePointerPressed(
                    position,
                    target.ChartPos,
                    ViewModel,
                    target.Transform,
                    e.KeyModifiers,
                    e.ClickCount,
                    target.PanelIndex))
                {
                    _isDrawingNewShape = _interactionController.IsDrawingNewShape;
                    _currentDrawingObject = _interactionController.CurrentDrawingObject;
                    _draggedObject = _interactionController.DraggedObject;
                    _drawingStep = _interactionController.DrawingStep;

                    InvalidateVisual();
                    e.Handled = true;
                    return;
                }
            }

            // Freehand interaction routing:
            // 1. Existing selection handle drag takes precedence
            // 2. If no handle hit, route to FreehandPointerAdapter
            if (allowDrawingInteraction && (ViewModel?.CurrentTool == DrawingTool.Freehand || ViewModel?.CurrentTool == DrawingTool.Highlighter))
            {
                if (_interactionController.TryHandleSelectionHandle(position, target.ChartPos, ViewModel, target.Transform))
                {
                    _draggedObject = _interactionController.DraggedObject;
                    _draggedHandleIndex = _interactionController.DraggedHandleIndex;
                    InvalidateVisual();
                    e.Handled = true;
                    return;
                }

                var panelKey = target.PanelIndex < 0
                    ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main
                    : (StockAnalyzer.Avalonia.Drawing.DrawingPanelResolver.TryResolvePanelKey(target.PanelIndex, ViewModel.Indicators, ViewModel.IsSubWindowVisible)
                       ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(target.PanelIndex));

                if (_freehandAdapter.HandlePointerPressed(
                    position,
                    target.ChartPos,
                    e.Pointer.Id,
                    ViewModel,
                    target.Transform,
                    target.PanelIndex,
                    panelKey))
                {
                    _isDrawingNewShape = true;
                    e.Pointer.Capture(this);
                    InvalidateVisual();
                    e.Handled = true;
                    return;
                }
                else
                {
                    // R2-01: When CurrentTool is Freehand, adapter rejection or failure must NEVER fall
                    // through to legacy _interactionController.HandlePointerPressed or Pan.
                    // Consume the event strictly to prevent split/corrupted drawing state.
                    e.Handled = true;
                    return;
                }
            }

            // Delegate all "Start Drawing" / "Pick" logic to Controller
            if (allowDrawingInteraction && _interactionController.HandlePointerPressed(
                position,
                target.ChartPos,
                ViewModel,
                target.Transform,
                e.KeyModifiers,
                e.ClickCount,
                target.PanelIndex))
            {
                // Sync state
                _isDrawingNewShape = _interactionController.IsDrawingNewShape;
                _currentDrawingObject = _interactionController.CurrentDrawingObject;
                _draggedObject = _interactionController.DraggedObject;
                // _isDragging removed
                _drawingStep = _interactionController.DrawingStep;

                InvalidateVisual();
                e.Handled = true;
                return;
            }

            // Fallback: Pan
            _interactionController.IsDragging = true;
            _interactionController.LastDragPoint = position;
            _panStartPos = position;
            _panPanelKey = null;
            if (ViewModel != null && ViewModel.CanUseManualYScale)
            {
                if (target.PanelIndex >= 0
                    && _currentLayout is { } layoutAtPress
                    && target.PanelIndex < layoutAtPress.PanelAreas.Count
                    && DrawingPanelResolver.TryResolvePanelKey(
                        target.PanelIndex,
                        ViewModel.Indicators,
                        ViewModel.EffectiveIsSubWindowVisible) is { } subPanelKey
                    && ViewModel.TryGetManualPanelRange(subPanelKey, out var subPanelRange))
                {
                    _panPanelKey = subPanelKey;
                    _panPanelArea = layoutAtPress.PanelAreas[target.PanelIndex];
                    _panInitialMinPrice = subPanelRange.Min;
                    _panInitialMaxPrice = subPanelRange.Max;
                    _panPanelScaleType = Renderers.AxisScaleMath.ResolveSubPanelScaleType(
                        _currentSnapshot.PriceScale,
                        ViewModel.InvertOscillator);
                    Cursor = CursorHand;
                }
                else if (target.PanelIndex == ChartLayoutExtensions.MainChartPanelIndex && ViewModel.IsManualYScale)
                {
                    _panPanelKey = StockAnalyzer.Core.Models.Drawing.PanelKey.Main;
                    _panInitialMinPrice = _currentSnapshot.MinPrice;
                    _panInitialMaxPrice = _currentSnapshot.MaxPrice;
                    Cursor = CursorHand;
                }
            }
            _vpCoordinator.IsPointerCaptured = true;
            _tapCoordinator.IsPointerCaptured = true;
            e.Pointer.Capture(this);
            e.Handled = true;
        }









    }

    private void UpdateVolumeProfileCoordinator()
    {
        if (_currentSnapshot?.IndicatorSettings == null)
        {
            _vpCoordinator.Reset();
            return;
        }

        // F05 fix: the previous FirstOrDefault picked only ONE VolumeProfile setting even when several
        // were registered, so every VP instance rendered that single one's result regardless of its own
        // Period/RowCount/Color (sa_analysis_report_VolumeProfile_PostImplementation_StrictReview_20260914.md
        // F05/A12). The coordinator now tracks one independent result per setting.Id, so every enabled VP
        // setting is requested here, and any Id no longer present (removed/disabled) is pruned so its
        // per-key timer/CTS does not leak forever.
        var vpSettings = _currentSnapshot.IndicatorSettings
            .Where(s => s.TypeEnum == IndicatorType.VolumeProfile && s.IsEnabled && s.ParameterObject is CoreVolumeProfileParameter)
            .ToList();

        _vpCoordinator.PruneStaleKeys(vpSettings.Select(s => s.Id));

        if (vpSettings.Count == 0)
        {
            _vpCoordinator.Reset();
            return;
        }

        // F06 fix: pass the ViewModel's data-generation counter through so an explicit reload/
        // correction that leaves the candle count and visible window unchanged still busts the
        // coordinator's per-key computation cache (sa_analysis_report_..._20260914.md F06).
        long dataRevision = ViewModel?.DataRevision ?? 0;
        foreach (var vpSetting in vpSettings)
        {
            _vpCoordinator.RequestUpdate(_currentSnapshot, vpSetting, dataRevision);
        }
    }

    private void UpdateTimeAtPriceCoordinator()
    {
        if (_currentSnapshot?.IndicatorSettings == null)
        {
            _tapCoordinator.Reset();
            return;
        }

        var tapSettings = _currentSnapshot.IndicatorSettings
            .Where(s => s.TypeEnum == IndicatorType.TimeAtPrice && s.IsEnabled && s.ParameterObject is CoreTimeAtPriceParameter)
            .ToList();

        _tapCoordinator.PruneStaleKeys(tapSettings.Select(s => s.Id));

        if (tapSettings.Count == 0)
        {
            _tapCoordinator.Reset();
            return;
        }

        long dataRevision = ViewModel?.DataRevision ?? 0;
        foreach (var tapSetting in tapSettings)
        {
            _tapCoordinator.RequestUpdate(_currentSnapshot, tapSetting, dataRevision);
        }
    }

    private void OnDoubleTappedHandler(object? sender, TappedEventArgs e)
    {
        if (_axisHold is { IsActive: true } holdSession && holdSession.OnDoubleTapped())
        {
            e.Handled = true;
            return;
        }

        var pos = e.GetPosition(this);

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            && !e.KeyModifiers.HasFlag(KeyModifiers.Control)
            && !IsActiveDrawingOrDragInProgress()
            && ViewModel != null)
        {
            var axisHit = ResolveAxisHit(pos);
            if (axisHit.Zone is AxisHitZone.RightYAxis or AxisHitZone.LeftYAxis)
            {
                StockAnalyzer.Core.Models.Drawing.PanelKey? resetKey = axisHit.PanelIndex >= 0
                    ? DrawingPanelResolver.TryResolvePanelKey(
                        axisHit.PanelIndex,
                        ViewModel.Indicators,
                        ViewModel.EffectiveIsSubWindowVisible)
                    : StockAnalyzer.Core.Models.Drawing.PanelKey.Main;
                ClearAxisDragState();
                ResetPanelOrMainYScaleFromControl(resetKey);
                UpdateSnapshot();
                InvalidateImmediate();
                e.Handled = true;
                return;
            }

            if (axisHit.Zone is AxisHitZone.BottomXAxis or AxisHitZone.TopXAxis)
            {
                ClearAxisDragState();
                _dataCoordinator.ResetXAxisToDefault(ViewModel);
                UpdateSnapshot();
                InvalidateImmediate();
                e.Handled = true;
                return;
            }
        }

        float renderMarginTop = GetRenderMarginTop();
        var dblTarget = ResolvePointerTarget(pos, renderMarginTop, _currentDrawingObject ?? _draggedObject);

        if (_interactionController.HandleDoubleTap(pos, dblTarget.ChartPos, ViewModel, dblTarget.Transform, _currentSnapshot, e.KeyModifiers, dblTarget.PanelIndex))
        {
            _isDrawingNewShape = _interactionController.IsDrawingNewShape;
            _currentDrawingObject = _interactionController.CurrentDrawingObject;
            InvalidateVisual();
            e.Handled = true;
        }
        // Visual update handled by observable or eventual invalidation from VM change
    }

    private void CancelCurrentDrawing()
    {
        if (_freehandAdapter.IsActive)
        {
            _freehandAdapter.HandleCancel(DrawingCancelReason.ContextChanged, out _);
            _isDrawingNewShape = false;
        }

        // Same finalize-or-cancel logic as the physical Ctrl key press: for
        // variable-length tools (e.g. Elliott Wave/Polyline) this finalizes the
        // shape drawn so far (keeping it on the chart) instead of discarding it.
        if (ViewModel?.ObjectManager != null)
        {
            _interactionController.HandleCancelRequest(ViewModel.ObjectManager);
        }
        else
        {
            _interactionController.CancelDrawing();
        }

        // Sync state
        _isDrawingNewShape = _interactionController.IsDrawingNewShape;
        _currentDrawingObject = _interactionController.CurrentDrawingObject;

        if (ViewModel != null) ViewModel.CurrentTool = DrawingTool.Pointer; // Reset tool
        InvalidateImmediate();
    }


    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Key == Key.Escape && _axisDragZone != AxisHitZone.None)
        {
            if (_axisDragZone is AxisHitZone.RightYAxis or AxisHitZone.LeftYAxis)
            {
                RestoreManualYScaleFromControl(
                    _axisDragPanelKey,
                    _axisDragInitialIsManual,
                    _axisDragInitialMinPrice,
                    _axisDragInitialMaxPrice);
            }
            else if (_axisDragZone is AxisHitZone.BottomXAxis or AxisHitZone.TopXAxis)
            {
                _dataCoordinator.Viewport.ForceVisibleRange(_axisDragInitialStartUnit, _axisDragInitialEndUnit);
            }

            ClearAxisDragState();
            Cursor = Cursor.Default;
            UpdateSnapshot();
            InvalidateImmediate();
            e.Handled = true;
            return;
        }

        // Alt+1/2/3 hold-key axis scale mode (see ChartBaseControl.AxisHoldScale.cs). Alt+R below is unaffected: it resolves to None.
        if (HandleAxisHoldKeyDown(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.R
            && e.KeyModifiers.HasFlag(KeyModifiers.Alt)
            && !e.KeyModifiers.HasFlag(KeyModifiers.Control)
            && !IsEventSourceInsideTextBox(e.Source)
            && ViewModel != null
            && ViewModel.CanUseManualYScale)
        {
            ResetAllYScalesFromControl();
            _dataCoordinator.ResetXAxisToDefault(ViewModel);
            UpdateSnapshot();
            InvalidateImmediate();
            e.Handled = true;
            return;
        }

        if (_freehandAdapter.IsActive && (e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl || e.Key == Key.Escape))
        {
            var position = _currentMousePosition;
            float renderMarginTop = GetRenderMarginTop();
            var target = ResolvePointerTarget(position, renderMarginTop, _freehandAdapter.PreviewObject);
            var panelKey = target.PanelIndex < 0
                ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main
                : (StockAnalyzer.Avalonia.Drawing.DrawingPanelResolver.TryResolvePanelKey(target.PanelIndex, ViewModel?.Indicators, ViewModel?.IsSubWindowVisible ?? false)
                   ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(target.PanelIndex));

            if (_freehandAdapter.HandleModifierComplete(ViewModel, target.PanelIndex, panelKey, out bool freehandNeedsUpdate))
            {
                _isDrawingNewShape = false;
                if (ViewModel?.ObjectManager != null)
                {
                    _interactionController.ArmOrResetSelectionIdleTimer(ViewModel.ObjectManager);
                }
                if (freehandNeedsUpdate)
                {
                    InvalidateVisual();
                }
                e.Handled = true;
                return;
            }
        }

        if (_interactionController.HandleKeyDown(e, ViewModel, coordinateTransform: _dataCoordinator.Transform))
        {
            InvalidateVisual();
            return;
        }

        // Cancel / Finalize Drawing on Ctrl or Enter Key Press
        if (e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl || e.Key == Key.Enter)
        {
            if (ViewModel?.ObjectManager != null)
            {
                if (_interactionController.HandleCancelRequest(ViewModel.ObjectManager, ViewModel.LayerService, ViewModel.DrawingEditCoordinator))
                {
                    // Sync local state
                    _isDrawingNewShape = _interactionController.IsDrawingNewShape;
                    _currentDrawingObject = _interactionController.CurrentDrawingObject;
                    if (ViewModel != null && StockAnalyzer.Avalonia.Drawing.DrawingThemeContext.DrawingToolContinuationMode != StockAnalyzer.Core.Models.DrawingToolContinuationMode.ContinueDrawing)
                    {
                        ViewModel.CurrentTool = DrawingTool.Pointer;
                    }
                    InvalidateVisual();
                    e.Handled = true;
                }
            }
        }
        // Escape: Revert to Pointer tool (cancels in-progress drawing, or simply deselects the active tool)
        else if (e.Key == Key.Escape)
        {
            CancelCurrentDrawing();
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        QueuePinUpdate();
        _vpCoordinator.IsPointerCaptured = false;
        _vpCoordinator.NotifyPointerReleased(_currentSnapshot);
        _tapCoordinator.IsPointerCaptured = false;
        _tapCoordinator.NotifyPointerReleased(_currentSnapshot);

        if (_axisHold is { IsDragging: true } holdSession && holdSession.OnPointerReleased())
        {
            e.Handled = true;
            return;
        }

        if (_axisDragZone != AxisHitZone.None)
        {
            ClearAxisDragState(releasePointer: true);
            var releasePos = e.GetPosition(this);
            var hoverAfterRelease = ResolveAxisHit(releasePos);
            _hoveredAxis = hoverAfterRelease;
            Cursor = CursorForAxisZone(hoverAfterRelease.Zone);
            InvalidateImmediate();
            e.Handled = true;
            return;
        }

        if (_freehandAdapter.IsActive)
        {
            var releasePos = e.GetPosition(this);
            float renderMarginTop = GetRenderMarginTop();
            var releaseTarget = ResolvePointerTarget(releasePos, renderMarginTop, _freehandAdapter.PreviewObject);
            var panelKey = releaseTarget.PanelIndex < 0
                ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main
                : (StockAnalyzer.Avalonia.Drawing.DrawingPanelResolver.TryResolvePanelKey(releaseTarget.PanelIndex, ViewModel?.Indicators, ViewModel?.IsSubWindowVisible ?? false)
                   ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(releaseTarget.PanelIndex));

            bool freehandNeedsUpdate = false;
            try
            {
                if (_freehandAdapter.HandlePointerReleased(
                    releasePos,
                    releaseTarget.ChartPos,
                    e.Pointer.Id,
                    ViewModel,
                    releaseTarget.Transform,
                    releaseTarget.PanelIndex,
                    panelKey,
                    out freehandNeedsUpdate))
                {
                    _isDrawingNewShape = false;
                    if (ViewModel?.ObjectManager != null)
                    {
                        _interactionController.ArmOrResetSelectionIdleTimer(ViewModel.ObjectManager);
                    }
                    if (freehandNeedsUpdate)
                    {
                        InvalidateVisual();
                    }
                    e.Handled = true;
                    return;
                }
            }
            finally
            {
                if (!_freehandAdapter.IsActive)
                {
                    e.Pointer.Capture(null);
                }
            }
        }

        if (_interactionController.HandlePointerReleased(ViewModel, _dataCoordinator?.Transform))
        {
            // Sync State
            _isDrawingNewShape = _interactionController.IsDrawingNewShape;
            _currentDrawingObject = _interactionController.CurrentDrawingObject;
            _draggedObject = _interactionController.DraggedObject;
            // _isDragging removed

            InvalidateVisual();
            e.Handled = true;
        }
        // Fix for Eraser Bug: Reset state when eraser interaction ends
        else if (ViewModel?.CurrentTool == DrawingTool.Eraser)
        {
            // Eraser doesn't draw a shape, but uses the flag? 
            // It seems Eraser logic is handled in OnPointerPressed, so this might be redundant fallback
            _isDrawingNewShape = false;
            if (ViewModel != null) ViewModel.CurrentTool = DrawingTool.Pointer;
            InvalidateVisual();
        }


        if (_interactionController.IsDragging || _draggedObject != null)
        {
            _interactionController.IsDragging = false;
            _draggedObject = null;
            _draggedHandleIndex = -1; // Reset
            _panPanelKey = null;
            Cursor = Cursor.Default;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _vpCoordinator.IsPointerCaptured = false;
        _vpCoordinator.NotifyPointerReleased(_currentSnapshot);
        _tapCoordinator.IsPointerCaptured = false;
        _tapCoordinator.NotifyPointerReleased(_currentSnapshot);

        _axisHold?.OnPointerCaptureLost();

        if (_axisDragZone != AxisHitZone.None)
        {
            ClearAxisDragState(releasePointer: false);
            Cursor = Cursor.Default;
        }
        else if (_interactionController.IsDragging)
        {
            _interactionController.IsDragging = false;
            _panPanelKey = null;
            Cursor = Cursor.Default;
        }

        // Only the pointer that owns the stroke can cancel it; another contact losing its capture is not the owner's capture loss.
        if (_freehandAdapter.IsActive && e.Pointer.Id == _freehandAdapter.Controller.OwnedPointerId)
        {
            _freehandAdapter.HandleCancel(DrawingCancelReason.CaptureLost, out bool needsUpdate);
            _isDrawingNewShape = false;
            if (needsUpdate)
            {
                InvalidateVisual();
            }
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        if (_freehandAdapter.IsActive)
        {
            e.Handled = true;
            return;
        }

        if (ViewModel?.Candles == null || ViewModel.Candles.Count == 0) return;

        // DebugLog($"[ChartBaseControl] Wheel Event: Delta={e.Delta.Y}, ChartType={ViewModel.ChartType}");

        // Calculate mouse relative position for zoom-at-cursor
        var mousePos = e.GetPosition(this);
        double chartWidth = Bounds.Width - EffectiveMarginLeft - EffectiveMarginRight;
        if (chartWidth <= 0) return;

        // Support horizontal scrolling via tilt wheel (e.Delta.X) or Shift + vertical wheel (e.Delta.Y)
        bool isHorizontalWheel = Math.Abs(e.Delta.X) > 0.001;
        bool isShiftScroll = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && Math.Abs(e.Delta.Y) > 0.001;

        if (isHorizontalWheel || isShiftScroll)
        {
            double horizontalDelta = isHorizontalWheel ? e.Delta.X : e.Delta.Y;
            double panPixels = horizontalDelta * 50.0;
            int totalCount = ViewModel.Candles.Count;
            var futureOffset = ViewModel.RequiredFutureOffset;
            if (_dataCoordinator.ApplyPan(panPixels, chartWidth, totalCount, ViewModel.ChartType, futureOffset))
            {
                UpdateSnapshot();
                UpdateCrosshairAtPointer(mousePos);
                InvalidateImmediate();
            }
            e.Handled = true;
            return;
        }

        double mouseRel = (mousePos.X - EffectiveMarginLeft) / chartWidth;
        // Clamp 0..1
        if (mouseRel < 0) mouseRel = 0;
        if (mouseRel > 1) mouseRel = 1;

        // Delegate zoom to ChartDataCoordinator (Phase 3.5)
        int totalCandles = ViewModel.Candles.Count;
        _dataCoordinator.ApplyZoom(e.Delta.Y, mouseRel, totalCandles, ViewModel.ChartType);

        // Update UI
        UpdateSnapshot();
        UpdateCrosshairAtPointer(mousePos);
        InvalidateImmediate();

        e.Handled = true;
    }

    // OnPointerMovedThrottled was replaced by direct invocation in OnPointerMoved

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        HoveredCandle = null;
        _isCrosshairVisible = false;

        // Publish cursor-exit event (null candle) via InteractionController
        var symbol = ViewModel?.Symbol ?? string.Empty;
        _interactionController.ClearCrosshairPosition(symbol);

        if (_axisDragZone == AxisHitZone.None && _hoveredAxis.Zone != AxisHitZone.None)
        {
            _hoveredAxis = AxisHitResult.None;
            Cursor = Cursor.Default;
        }

        InvalidateImmediate();
    }

    #endregion

    #region ChartDrawOperation

    // ChartDrawOperation has been extracted to ChartDrawOperation.cs
    // for improved maintainability and readability.

    #endregion



    // ParseColorSafe has been moved to StockAnalyzer.Core.Utilities.ColorHelper
}
