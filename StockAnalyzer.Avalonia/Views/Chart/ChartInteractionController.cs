using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Avalonia;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.VisualTree;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Drawing.Behaviors;
using StockAnalyzer.Avalonia.Drawing.Objects;
using SkiaSharp;

namespace StockAnalyzer.Avalonia.Views.Chart;

/// <summary>
/// Controller for chart interaction logic including magnet snap,
/// drawing tool state, and object manipulation.
/// Extracted from ChartBaseControl to separate interaction responsibilities.
/// Uses IDrawingToolBehavior dispatch for tool-specific logic.
/// </summary>
public class ChartInteractionController
{
    #region Constants

    // Magnet radius
    private const double MagnetRadius = 4.0;


    #endregion

    #region State

    /// <summary>
    /// Whether a new shape is currently being drawn.
    /// </summary>
    public bool IsDrawingNewShape { get; set; }

    /// <summary>
    /// The current drawing object being created.
    /// </summary>
    public IChartObject? CurrentDrawingObject { get; set; }

    /// <summary>
    /// The current step in multi-step drawing tools (e.g., Parallel Channel).
    /// </summary>
    public int DrawingStep { get; set; }

    /// <summary>
    /// The object currently being dragged.
    /// </summary>
    public IChartObject? DraggedObject { get; set; }

    /// <summary>
    /// The index of the handle being dragged (-1 if none).
    /// </summary>
    public int DraggedHandleIndex { get; set; } = -1;

    /// <summary>
    /// Panel the current pointer gesture targets: -1 = Main Chart, >= 0 = sub-window panel.
    /// Set by the pointer entry points from the value <c>ChartBaseControl</c> resolves; new drawing
    /// objects are stamped with it and hit-testing is scoped to it.
    /// </summary>
    private int _activePanelIndex = -1;

    /// <summary>
    /// Layered drawing scene used for unified rendering and hit-testing sequence per S06 and G4.
    /// </summary>
    public StockAnalyzer.Avalonia.Drawing.LayeredDrawingScene? LayeredScene { get; set; }

    private StockAnalyzer.Core.Models.Drawing.PanelKey? _currentDrawingPanel;
    private Guid? _currentDrawingLayerId;

    /// <summary>
    /// Whether the ruler tool is actively being drawn.
    /// </summary>
    public bool IsDrawingRuler { get; set; }

    /// <summary>
    /// Whether the Eraser tool is actively erasing (kept separate from
    /// <see cref="IsDrawingNewShape"/> so that Shift/Ctrl modifier handling for
    /// deleting/reverting objects is not affected by Eraser usage).
    /// </summary>
    public bool IsEraserActive { get; set; }

    /// <summary>
    /// The last point snapped to by the magnet service (in Logical Chart Coordinates).
    /// Used for visual feedback (small circle).
    /// </summary>
    public ChartPoint? LastSnapChartPoint { get; set; }

    /// <summary>
    /// The last recorded mouse drag position.
    /// </summary>
    public global::Avalonia.Point LastDragPoint { get; set; }

    /// <summary>
    /// Whether a pan operation is currently active.
    /// </summary>
    public bool IsDragging { get; set; }

    /// <summary>
    /// Renderer for the Ruler tool.
    /// </summary>
    public RulerRenderer RulerRenderer { get; } = new RulerRenderer();

    /// <summary>
    /// Current axis constraint mode for moving drawing objects (XY = free, X = horizontal only, Y = vertical only).
    /// </summary>
    public DrawingMoveAxisMode MoveAxisMode { get; set; } = DrawingMoveAxisMode.XY;

    /// <summary>
    /// Whether rubber-band rectangular multi-selection is actively in progress.
    /// </summary>
    public bool IsRubberBandSelecting { get; private set; }

    /// <summary>
    /// Screen-relative starting point of the rubber-band selection rectangle.
    /// </summary>
    public global::Avalonia.Point RubberBandStartPoint { get; private set; }

    /// <summary>
    /// Screen-relative current point of the rubber-band selection rectangle.
    /// </summary>
    public global::Avalonia.Point RubberBandCurrentPoint { get; private set; }

    private KeyModifiers _rubberBandModifiers;

    // Freehand/Highlighter AABB handle drag anchor bounds
    private Core.Models.Drawing.DrawingStoredPoint[]? _normalizedGesture;
    private double _normalizedWidth,_normalizedHeight;
    private DateTime _freehandAnchorMinTime;
    private DateTime _freehandAnchorMaxTime;
    private decimal _freehandAnchorMinPrice;
    private decimal _freehandAnchorMaxPrice;

    /// <summary>
    /// Tracks the sequential numbering index for StepBadge stamps placed on the chart.
    /// Auto-increments with each placement (1..999).
    /// </summary>
    public int ActiveStepIndex { get; set; } = 1;

    // Multi-selection drag state
    private IChartObject[]? _multiSelectMoveMembers;
    private List<ChartPoint>[]? _multiSelectMoveAnchorPoints;

    #endregion

    private DateTime _lastInfoHoverTime;
    private readonly Services.Drawing.IMagnetSnapService _magnetSnapService;
    private readonly Services.Drawing.ISmartGuideService _smartGuideService;
    private readonly IDialogService _dialogService;
    private readonly List<SmartGuideLine> _activeSmartGuideLines = new();
    private ChartObjectManager? _activeObjectManager;

    /// <summary>
    /// Candles converted to the older CandleData type for Harmonic / AutoElliottWave / GeometricPattern recalculation, reused while a
    /// drawing or drag gesture repeats the recalculation on the same candle list. Invalidated whenever a gesture starts or ends.
    /// </summary>
    private readonly CandleDataConversionCache _candleDataCache = new();

    /// <summary>
    /// Snapshot of the dragged object's points at the start of a whole-object
    /// (Move) drag. Used as the fixed reference for computing each frame's total
    /// displacement, so Smart Guide corrections never accumulate across frames.
    /// </summary>
    private List<ChartPoint>? _moveDragAnchorPoints;
    private TimeSpan _moveDragAppliedTimeDelta;
    private decimal _moveDragAppliedPriceDelta;

    // Link-group members that follow the dragged object during a whole-object (Move) drag.
    // Resolved once at drag start so the per-frame path allocates nothing; null when the dragged object is not linked.
    private IChartObject[]? _linkedMoveMembers;
    private List<ChartPoint>[]? _linkedMoveAnchorPoints;
    private IReadOnlyList<IChartObject>? _linkedSmartGuideTargets;
    private TimeSpan _linkedAppliedTimeDelta;
    private decimal _linkedAppliedPriceDelta;
    private StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? _activeCoordinator;
    private StockAnalyzer.Core.Models.Drawing.DrawingEditToken? _activeDragToken;
    private readonly ScreenSpaceCoordinateTransform _screenSpaceTransform = new(0, 0);

    private ScreenSpaceCoordinateTransform GetScreenSpaceTransform(ICoordinateTransform chartTransform)
    {
        _screenSpaceTransform.UpdateRange(default, default, 0m, 0m, chartTransform.CanvasWidth, chartTransform.CanvasHeight);
        return _screenSpaceTransform;
    }

    private ICoordinateTransform ResolveEffectiveTransform(IChartObject? obj, ICoordinateTransform chartTransform, Services.Drawing.IDrawingLayerService? layerService)
    {
        if (ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(obj, layerService))
        {
            return GetScreenSpaceTransform(chartTransform);
        }
        return chartTransform;
    }

    private bool IsTargetLayerScreenSpace(ChartViewModel? viewModel)
    {
        if (viewModel?.LayerService == null) return false;
        if (_currentDrawingLayerId.HasValue && viewModel.LayerService.GetLayer(_currentDrawingLayerId.Value) is { } inProgressLayer)
        {
            return inProgressLayer.IsScreenSpace;
        }
        var panelKey = _activePanelIndex == -1
            ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main
            : DrawingPanelResolver.TryResolvePanelKey(_activePanelIndex, viewModel.Indicators, viewModel.IsSubWindowVisible)
              ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(_activePanelIndex);
        var activeLayerId = viewModel.LayerService.GetActiveLayerId(panelKey);
        return activeLayerId.HasValue && viewModel.LayerService.GetLayer(activeLayerId.Value)?.IsScreenSpace == true;
    }

    internal bool IsCurrentDrawingEffectiveScreenSpace(ChartViewModel? viewModel, IChartObject? obj)
    {
        if (obj == null) return false;
        if (ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(obj, viewModel?.LayerService)) return true;
        if (viewModel?.LayerService == null) return false;
        if (_currentDrawingLayerId.HasValue && viewModel.LayerService.GetLayer(_currentDrawingLayerId.Value) is { } inProgressLayer)
        {
            return inProgressLayer.IsScreenSpace;
        }
        var panelKey = obj.PanelIndex == -1
            ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main
            : DrawingPanelResolver.TryResolvePanelKey(obj.PanelIndex, viewModel.Indicators, viewModel.IsSubWindowVisible)
              ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(obj.PanelIndex);
        var activeLayerId = viewModel.LayerService.GetActiveLayerId(panelKey);
        return activeLayerId.HasValue && viewModel.LayerService.GetLayer(activeLayerId.Value)?.IsScreenSpace == true;
    }

    /// <summary>True once the pointer has moved the dragged object since the drag began (a press and release without movement must not snap anything).</summary>
    private bool _dragPointerMoved;
    private ICoordinateTransform? _lastCoordinateTransform;
    private global::Avalonia.Point? _lastChartPosition;

    /// <summary>
    /// Delegate providing pixel color sampling from the chart surface for the Eyedropper tool.
    /// </summary>
    public Func<global::Avalonia.Point, SkiaSharp.SKColor?>? PixelColorSampler { get; set; }

    private bool StartDragTransaction(ChartViewModel? viewModel, bool isHandleDrag)
    {
        if (viewModel?.DrawingEditCoordinator != null && !_activeDragToken.HasValue)
        {
            var kind = isHandleDrag
                ? StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.PointEdit
                : StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Move;
            var begin = viewModel.DrawingEditCoordinator.BeginEdit(kind);
            if (!begin.IsSuccess)
            {
                return false;
            }
            _activeDragToken = begin.Token;
            _activeCoordinator = viewModel.DrawingEditCoordinator;
        }
        return true;
    }

    private void TryUpdateBarLockedVerticalHandleDrag(
        IChartObject obj,
        bool lockRange,
        ChartPoint chartPoint,
        IReadOnlyList<CoreCandleData>? fullHistoryCandles)
    {
        if (obj.Points.Count < 2 || DraggedHandleIndex < 0 || DraggedHandleIndex >= 2)
        {
            return;
        }

        if (lockRange && fullHistoryCandles != null && fullHistoryCandles.Count > 0)
        {
            if (_moveDragAnchorPoints == null || _moveDragAnchorPoints.Count < 2)
            {
                _moveDragAnchorPoints = new List<ChartPoint>(obj.Points);
            }
            DateTime anchorTime = _moveDragAnchorPoints[DraggedHandleIndex].Time;
            obj.Points[0] = _moveDragAnchorPoints[0];
            obj.Points[1] = _moveDragAnchorPoints[1];
            BarLockedTranslation.TryTranslate(obj, anchorTime, chartPoint.Time, fullHistoryCandles);
        }
        else
        {
            obj.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, obj.Points[DraggedHandleIndex].Price);
        }
    }

    private bool BeginHandleDrag(IChartObject obj, int handleIndex, global::Avalonia.Point point, ChartViewModel? viewModel)
    {
        if (!StartDragTransaction(viewModel, isHandleDrag: true))
        {
            return false;
        }
        _candleDataCache.Invalidate();
        DraggedObject = obj;
        DraggedHandleIndex = handleIndex;
        LastDragPoint = point;
        _dragPointerMoved = false;

        if (obj is StockAnalyzer.Avalonia.Drawing.IAabbDeformableObject aabbObj)
        {
            aabbObj.GetDataBounds(out _freehandAnchorMinTime, out _freehandAnchorMaxTime, out _freehandAnchorMinPrice, out _freehandAnchorMaxPrice);
        }
        else if ((obj is FixedRangeVolumeProfileObject frvp && frvp.LockRange)
              || (obj is TimeAtPriceObject tap && tap.LockRange)
              || (obj is DistributionRangeObject dist && dist.LockRange))
        {
            _moveDragAnchorPoints = new List<ChartPoint>(obj.Points);
        }
        return true;
    }

    /// <summary>
    /// Checks if a pointer press hits a control handle of the currently selected object.
    /// If hit, initiates handle dragging and returns true.
    /// </summary>
    public bool TryHandleSelectionHandle(
        global::Avalonia.Point point,
        global::Avalonia.Point chartPosition,
        ChartViewModel viewModel,
        ICoordinateTransform coordinateTransform)
    {
        if (viewModel?.ObjectManager?.SelectedObject == null)
        {
            return false;
        }

        var selectedObject = viewModel.ObjectManager.SelectedObject;
        var marketTransform = coordinateTransform;
        coordinateTransform = ResolveEffectiveTransform(selectedObject, coordinateTransform, viewModel.LayerService);

        // IAabbDeformableObject objects (Freehand, Highlighter) support 8-point AABB deformation handle dragging.
        if (selectedObject is StockAnalyzer.Avalonia.Drawing.IAabbDeformableObject aabbSelected)
        {
            var handles = aabbSelected.GetAabbHandlePositions(coordinateTransform);
            for (int i = 0; i < handles.Length; i++)
            {
                if (Math.Abs(handles[i].X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                    Math.Abs(handles[i].Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                {
                    return BeginHandleDrag(selectedObject, i, point, viewModel);
                }
            }
            return false;
        }

        // Special handle mapping for objects defined by 2 points but rendered with 4 corner handles
        if (selectedObject is StockAnalyzer.Avalonia.Drawing.RectangleObject)
        {
            if (selectedObject.Points.Count >= 2)
            {
                var p1 = coordinateTransform.ChartToScreen(selectedObject.Points[0]);
                var p2 = coordinateTransform.ChartToScreen(selectedObject.Points[1]);

                var handles = new global::Avalonia.Point[] {
                    new global::Avalonia.Point(p1.X, p1.Y),
                    new global::Avalonia.Point(p2.X, p1.Y),
                    new global::Avalonia.Point(p2.X, p2.Y),
                    new global::Avalonia.Point(p1.X, p2.Y)
                };

                for (int i = 0; i < 4; i++)
                {
                    if (Math.Abs(handles[i].X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                        Math.Abs(handles[i].Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                    {
                        return BeginHandleDrag(selectedObject, i, point, viewModel);
                    }
                }
            }
        }
        else if (selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.KalmanFilterProjectionObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.ClothoidCurveProjectionObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.ArimaProjectionObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.FftProjectionObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HmmProjectionObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.PearsonProjectionObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.FrechetProjectionObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaMultiComponentObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaSupportResistanceObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaAnomalyHighlightObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.AutoTimeCycleObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HarmonicPatternObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.AutoElliottWaveObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughAutoLinesObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughParabolicCurveObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughKeyLevelsObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughResonantFanObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughMagneticLineObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.FixedRangeVolumeProfileObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.TimeAtPriceObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.DistributionRangeObject ||
                 selectedObject is StockAnalyzer.Avalonia.Drawing.IRangeAnalysisDrawing)
        {
            if (selectedObject.Points.Count >= 2)
            {
                var p0 = coordinateTransform.ChartToScreen(selectedObject.Points[0]);
                var p1 = coordinateTransform.ChartToScreen(selectedObject.Points[1]);

                if (Math.Abs(p0.X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx)
                {
                    return BeginHandleDrag(selectedObject, 0, point, viewModel);
                }
                if (Math.Abs(p1.X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx)
                {
                    return BeginHandleDrag(selectedObject, 1, point, viewModel);
                }
            }
        }
        else if (selectedObject is LongShortPositionObject ls1 && ls1.Points.Count >= 3)
        {
            var handles = GetLongShortPositionHandles(ls1, coordinateTransform);
            for (int i = 0; i < handles.Length; i++)
            {
                if (Math.Abs(handles[i].X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                    Math.Abs(handles[i].Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                {
                    return BeginHandleDrag(selectedObject, i, point, viewModel);
                }
            }
        }
        else if (selectedObject is EllipseObject ellipseHandles1)
        {
            var handles = ellipseHandles1.GetSelectionHandleScreenPositions(coordinateTransform);
            for (int i = handles.Length - 1; i >= 0; i--)
            {
                if (Math.Abs(handles[i].X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                    Math.Abs(handles[i].Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                {
                    return BeginHandleDrag(selectedObject, i, point, viewModel);
                }
            }
        }
        else
        {
            int handleCount = selectedObject is ElliottWaveObject manualElliott
                ? manualElliott.ActivePointCount
                : selectedObject.Points.Count;
            for (int i = 0; i < handleCount; i++)
            {
                var handleScreenPoint = coordinateTransform.ChartToScreen(selectedObject.Points[i]);
                if (Math.Abs(handleScreenPoint.X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                    Math.Abs(handleScreenPoint.Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                {
                    return BeginHandleDrag(selectedObject, i, point, viewModel);
                }
            }
        }

        return false;
    }

    private void CancelActiveDragTransaction(ChartViewModel? viewModel = null)
    {
        ClearLinkedMoveState();
        if (_activeDragToken.HasValue)
        {
            var token = _activeDragToken.Value;
            _activeDragToken = null;
            var coord = _activeCoordinator ?? viewModel?.DrawingEditCoordinator;
            _activeCoordinator = null;
            coord?.Cancel(token);
        }
    }

    /// <summary>
    /// Active smart guide lines generated during object or handle dragging.
    /// Renderers can inspect this collection to overlay visual alignment feedback.
    /// </summary>
    public IReadOnlyList<SmartGuideLine> ActiveSmartGuideLines => _activeSmartGuideLines;

    internal void SetActiveObjectManager(ChartObjectManager? objectManager) => _activeObjectManager = objectManager;

    /// <summary>
    /// The active behavior for the current drawing tool.
    /// Cached when a tool starts to avoid repeated lookups.
    /// </summary>
    private IDrawingToolBehavior? _activeBehavior;

    /// <summary>
    /// Callback invoked after a drawing object's settings dialog closes.
    /// Used by the owning control to trigger visual invalidation.
    /// </summary>
    public Action? OnObjectEdited { get; set; }
    public Action<IChartObject>? OnDrawingFinished { get; set; }
    public Action<IChartObject>? OnObjectDragged { get; set; }

    /// <summary>
    /// The bars the end-point snap of a fixed-period range drawing (<see cref="StockAnalyzer.Avalonia.Drawing.IPeriodSnappedRange"/>) works on when a placement finishes (the drag and settings paths have their own context).
    /// Null or an empty list means no snap.
    /// </summary>
    public Func<IReadOnlyList<CoreCandleData>?>? RangeSnapCandlesProvider { get; set; }

    /// <summary>
    /// Invoked (on the UI thread) after the selection-idle timer auto-deselects an object.
    /// Used by the owning control to trigger visual invalidation.
    /// </summary>
    public Action? OnSelectionIdleTimeout { get; set; }

    /// <summary>
    /// Debounce-style timer (mirrors LayoutSaveScheduler's System.Threading.Timer pattern):
    /// (re)armed on every pointer interaction while something is selected, cleared while nothing
    /// is selected. Fires once after SelectionIdleTimeoutMs of no such interaction.
    /// </summary>
    private System.Threading.Timer? _selectionIdleTimer;
    private ChartObjectManager? _selectionIdleObjectManager;

    private int? _selectionIdleTimeoutMsOverride;

    /// <summary>
    /// Reads the user-configured <see cref="StockAnalyzer.Avalonia.Drawing.DrawingThemeContext.ControlPointHideTimeoutMs"/>
    /// (Settings -> Chart -> Drawing) live on every access, so a settings change takes effect
    /// immediately on an already-open chart instead of only on newly-created ones.
    /// Testability seam: setting this pins a fixed value instead (tests shrink it to avoid
    /// waiting the real timeout).
    /// </summary>
    internal int SelectionIdleTimeoutMs
    {
        get => _selectionIdleTimeoutMsOverride ?? StockAnalyzer.Avalonia.Drawing.DrawingThemeContext.ControlPointHideTimeoutMs;
        set => _selectionIdleTimeoutMsOverride = value;
    }

    /// <summary>
    /// Arms/resets/clears the selection-idle timer based on the current selection state.
    /// Called from every pointer handler so any interaction counts as activity.
    /// Internal (not private) so tests can drive it directly instead of simulating a full
    /// pointer event with all of its unrelated hit-testing side effects.
    /// </summary>
    internal void ArmOrResetSelectionIdleTimer(ChartObjectManager objectManager)
    {
        // HasSelection (O(1), backed by a HashSet) instead of SelectedObject (LINQ scan): this
        // runs on every pointer move/press/release, a high-frequency input path.
        if (!objectManager.HasSelection)
        {
            _selectionIdleTimer?.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            return;
        }

        _selectionIdleObjectManager = objectManager;
        _selectionIdleTimer ??= new System.Threading.Timer(OnSelectionIdleTimerElapsed, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        _selectionIdleTimer.Change(SelectionIdleTimeoutMs, System.Threading.Timeout.Infinite);
    }

    /// <summary>Runs on a thread-pool timer thread; marshal to the UI thread before touching selection state.</summary>
    private void OnSelectionIdleTimerElapsed(object? state)
    {
        // Static lambda + state parameter (matches DispatcherService.Post<T>'s pattern) to avoid
        // a closure allocation from capturing 'this'.
        global::Avalonia.Threading.Dispatcher.UIThread.Post(static s =>
        {
            var self = (ChartInteractionController)s!;
            self._selectionIdleObjectManager?.DeselectAll();
            self.OnSelectionIdleTimeout?.Invoke();
        }, this);
    }

    private readonly Common.CrosshairPositionData _crosshairData = new();
    private readonly Common.CrosshairPositionChangedMessage _crosshairMessage;
    private readonly Services.IDrawingToolPresetService _presetService;

    public ChartInteractionController(
        Services.Drawing.IMagnetSnapService magnetSnapService,
        IDialogService dialogService,
        Services.Drawing.ISmartGuideService? smartGuideService = null,
        Services.IDrawingToolPresetService? presetService = null)
    {
        _magnetSnapService = magnetSnapService;
        _dialogService = dialogService;
        _smartGuideService = smartGuideService ?? new Services.Drawing.SmartGuideService();
        _presetService = presetService ?? Services.DrawingToolPresetService.Shared;
        _crosshairMessage = new Common.CrosshairPositionChangedMessage(_crosshairData);
        RulerRenderer.RubberBandAction = RenderRubberBand;
    }

    /// <summary>
    /// Default constructor for backwards compatibility or design time (if needed).
    /// </summary>
    public ChartInteractionController() : this(
        new Services.Drawing.MagnetSnapService(),
        new DialogService(),
        new Services.Drawing.SmartGuideService(),
        Services.DrawingToolPresetService.Shared)
    {
    }

    #region Public Methods

    /// <summary>
    /// Publishes a crosshair position change message to the event bus.
    /// Resets properties on the cached payload to enforce ZeroAllocation.
    /// </summary>
    public void UpdateCrosshairPosition(int index, CoreCandleData? candle, string symbol, int? tlbCount = null, StockAnalyzer.Core.Models.Analysis.ReverseWatchCurvePoint? rwPoint = null, double? mouseY = null, double? screenX = null, double? screenY = null)
    {
        _crosshairData.CandleIndex = index;
        _crosshairData.HoveredCandle = candle;
        _crosshairData.ChartSymbol = symbol;
        _crosshairData.ThreeLineBreakCount = tlbCount;
        _crosshairData.ReverseWatchPoint = rwPoint;
        _crosshairData.MouseY = mouseY;
        _crosshairData.ScreenX = screenX;
        _crosshairData.ScreenY = screenY;

        WeakReferenceMessenger.Default.Send(_crosshairMessage);
    }

    /// <summary>
    /// Clears the crosshair position on the event bus (e.g., when pointer leaves chart).
    /// </summary>
    public void ClearCrosshairPosition(string symbol)
    {
        _crosshairData.CandleIndex = -1;
        _crosshairData.HoveredCandle = null;
        _crosshairData.ChartSymbol = symbol;
        _crosshairData.ThreeLineBreakCount = null;
        _crosshairData.ReverseWatchPoint = null;
        _crosshairData.MouseY = null;
        _crosshairData.ScreenX = null;
        _crosshairData.ScreenY = null;

        WeakReferenceMessenger.Default.Send(_crosshairMessage);
    }

    /// <summary>
    /// Settings -> Chart -> Drawing: "Continue Drawing" keeps a finished fixed-point tool active
    /// so the next click starts a brand-new shape at that click's position, instead of reverting
    /// to Pointer. Used by every tool-completion path (click-to-place, multi-step, drag-to-draw
    /// release, Text dialog) so the setting applies consistently regardless of how a given tool
    /// finishes. Shift/Ctrl-driven cancel/delete are explicit "get me out" gestures and always
    /// revert to Pointer regardless of this setting (not gated by this helper).
    /// </summary>
    private static bool ShouldReturnToPointerAfterFinish()
        => StockAnalyzer.Avalonia.Drawing.DrawingThemeContext.DrawingToolContinuationMode
            != StockAnalyzer.Core.Models.DrawingToolContinuationMode.ContinueDrawing;

    /// <summary>
    /// Handles the Pointer Pressed event for chart interaction.
    /// Delegates to specific tool handlers based on the current tool and state.
    /// </summary>
    /// <param name="point">The pointer position relative to the control.</param>
    /// <param name="chartPosition">The pointer position relative to the chart area (margins subtracted).</param>
    /// <param name="viewModel">The chart view model.</param>
    /// <param name="coordinateTransform">The coordinate transform.</param>
    /// <param name="modifiers">Keyboard modifiers.</param>
    /// <param name="clickCount">Number of clicks (for double-click detection).</param>
    /// <returns>True if the event was handled.</returns>
    public bool HandlePointerPressed(
        global::Avalonia.Point point,
        global::Avalonia.Point chartPosition,
        ChartViewModel? viewModel,
        ICoordinateTransform coordinateTransform,
        KeyModifiers modifiers,
        int clickCount,
        int activePanelIndex = -1)
    {
        _activePanelIndex = activePanelIndex;
        _lastCoordinateTransform = coordinateTransform;
        _lastChartPosition = chartPosition;
        if (viewModel == null) return false;
        ArmOrResetSelectionIdleTimer(viewModel.ObjectManager);

        // 1. Double Click is handled by DoubleTapped event (HandleDoubleTap)

        var effectiveTool = viewModel.CurrentTool;
        var activePreset = !IsDrawingNewShape ? _presetService.GetOrCreatePresetObject(effectiveTool) : null;
        if (activePreset != null && DrawingPlacementPolicy.IsMainVisibleStartEnabled(activePreset) && activePanelIndex != -1)
        {
            return false;
        }

        bool useScreenSpaceForPlacement = IsDrawingNewShape
            ? (ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(CurrentDrawingObject, viewModel.LayerService) || IsTargetLayerScreenSpace(viewModel))
            : (IsTargetLayerScreenSpace(viewModel) || (activePreset?.IsPinnedToChart == true));
        var placementTransform = useScreenSpaceForPlacement ? GetScreenSpaceTransform(coordinateTransform) : coordinateTransform;
        var chartPoint = placementTransform.ScreenToChart(chartPosition);
        bool wasDrawing = IsDrawingNewShape;

        // Shift modifier overrides
        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            if (IsDrawingNewShape)
            {
                if (_activeBehavior?.RequiredSteps == 0)
                {
                    CommitOrCancelVariableShape(viewModel.ObjectManager, viewModel.LayerService, viewModel.DrawingEditCoordinator, dropTrailingPreview: true);
                    viewModel.CurrentTool = DrawingTool.Pointer;
                    return true;
                }
                else
                {
                    CancelDrawing();
                }
                viewModel.CurrentTool = DrawingTool.Pointer;
                return true;
            }

            var hitObject = GetObjectAt(chartPosition, coordinateTransform, viewModel);
            if (hitObject != null)
            {
                var layer = viewModel.LayerService.GetLayerForObject(hitObject.Id);
                bool isLayerLocked = layer?.IsEditLocked ?? false;
                if (!viewModel.ObjectManager.IsLocked(hitObject.Id) && !isLayerLocked)
                {
                    if(viewModel.ObjectManager.RefuseGroupRemoval(hitObject.Id)) return true;
                    if (viewModel.DrawingEditCoordinator != null)
                    {
                        viewModel.DrawingEditCoordinator.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Delete, () =>
                        {
                            if(viewModel.ObjectManager.RemoveObject(hitObject.Id)) viewModel.LayerService.RemoveObjectFromLayer(hitObject.Id);
                        });
                    }
                    else
                    {
                        if(viewModel.ObjectManager.RemoveObject(hitObject.Id)) viewModel.LayerService.RemoveObjectFromLayer(hitObject.Id);
                    }
                    return true;
                }
                else
                {
                    viewModel.ObjectManager.SelectObject(hitObject.Id);
                    return true;
                }
            }
            else
            {
                if (viewModel.CurrentTool != DrawingTool.Pointer)
                {
                    viewModel.CurrentTool = DrawingTool.Pointer;
                    return true;
                }
            }
        }

        // Ctrl modifier overrides
        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            if (IsDrawingNewShape)
            {
                if (_activeBehavior?.RequiredSteps == 0)
                {
                    CommitOrCancelVariableShape(viewModel.ObjectManager, viewModel.LayerService, viewModel.DrawingEditCoordinator, dropTrailingPreview: true);
                }
                else if (HandleCancelRequest(viewModel.ObjectManager, viewModel.LayerService, viewModel.DrawingEditCoordinator))
                {
                    viewModel.CurrentTool = DrawingTool.Pointer;
                    return true;
                }
                viewModel.CurrentTool = DrawingTool.Pointer;
                return true;
            }
            else if (viewModel.CurrentTool != DrawingTool.Pointer)
            {
                // Idle state (no drawing in progress): Ctrl+Click also reverts the active tool to Pointer.
                viewModel.CurrentTool = DrawingTool.Pointer;
                return true;
            }
        }

        var candleSource = viewModel.Candles?.Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume));

        // 1.5. Check if we hit an existing handle (to allow moving points even if the tool is selected)
        if (!IsDrawingNewShape && TryHandleSelectionHandle(point, chartPosition, viewModel, coordinateTransform))
        {
            return true;
        }

        // 2. Delegate Creation to Behavior (Lines, Shapes, Fibonacci, Gann, etc.)
        if (StartNewShape(
            effectiveTool,
            chartPoint,
            viewModel.ObjectManager,
            candleSource,
            viewModel.LastDrawingTool,
            modifiers.HasFlag(KeyModifiers.Shift),
            viewModel))
        {
            var behavior = DrawingToolBehaviorRegistry.GetBehavior(effectiveTool);
            if (behavior != null)
            {
                // Return to pointer if it's a multi-step tool that just finished,
                // OR if it's a single-step (click-to-place) tool that was just placed,
                // OR if it's a variable-step tool that just finished.
                bool justFinishedMultiStep = (behavior.RequiredSteps >= 2 || behavior.RequiredSteps == 0) && wasDrawing && !IsDrawingNewShape;
                bool justPlacedSingleStep = behavior.RequiredSteps == 1 && !wasDrawing && !IsDrawingNewShape;

                if ((justFinishedMultiStep || justPlacedSingleStep) && effectiveTool != DrawingTool.StepBadge && ShouldReturnToPointerAfterFinish())
                {
                    viewModel.CurrentTool = DrawingTool.Pointer;
                }
            }

            if ((effectiveTool == DrawingTool.LongPosition || effectiveTool == DrawingTool.ShortPosition) && ShouldReturnToPointerAfterFinish())
            {
                viewModel.CurrentTool = DrawingTool.Pointer;
            }
            return true;
        }

        // 3. Handle specific tools NOT handled by behaviors
        switch (effectiveTool)
        {
            case DrawingTool.Ruler:
                IsDrawingRuler = true;
                RulerRenderer.IsActive = true;
                RulerRenderer.StartPoint = point; // Ruler uses Control-Relative coordinates
                RulerRenderer.EndPoint = point;
                return true;

            case DrawingTool.Information:
                if (viewModel != null)
                {
                    var existing = viewModel.ObjectManager.InformationObject;
                    if (existing == null)
                    {
                        var infoObj = new StockAnalyzer.Avalonia.Drawing.Objects.InformationObject();
                        _presetService.ApplyPresetToNewObject(DrawingTool.Information, infoObj);
                        var infoTransform = ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(infoObj, viewModel.LayerService) || IsTargetLayerScreenSpace(viewModel)
                            ? GetScreenSpaceTransform(coordinateTransform)
                            : coordinateTransform;
                        infoObj.Points.Add(infoTransform.ScreenToChart(chartPosition));
                        var dataPoint = useScreenSpaceForPlacement ? coordinateTransform.ScreenToChart(chartPosition) : chartPoint;
                        infoObj.Snapshot = ChartInformationDataProvider.Extract(viewModel, dataPoint.Time, dataPoint.Price);
                        var mainLayerId = viewModel.LayerService?.GetActiveLayerId(StockAnalyzer.Core.Models.Drawing.PanelKey.Main);
                        if (viewModel.DrawingEditCoordinator != null)
                        {
                            viewModel.DrawingEditCoordinator.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Add, () =>
                            {
                                viewModel.ObjectManager.AddObject(infoObj);
                                viewModel.LayerService?.AddObjectToLayer(infoObj.Id, StockAnalyzer.Core.Models.Drawing.PanelKey.Main, mainLayerId);
                                viewModel.ObjectManager.SelectObject(infoObj.Id);
                            });
                        }
                        else
                        {
                            viewModel.ObjectManager.AddObject(infoObj);
                            viewModel.LayerService?.AddObjectToLayer(infoObj.Id, StockAnalyzer.Core.Models.Drawing.PanelKey.Main, mainLayerId);
                            viewModel.ObjectManager.SelectObject(infoObj.Id);
                        }
                    }
                    else
                    {
                        viewModel.ObjectManager.SelectObject(existing.Id);
                    }

                    viewModel.CurrentTool = DrawingTool.Pointer;
                }
                return true;

            case DrawingTool.Eyedropper:
                HandleEyedropper(point, viewModel);
                return true;

            case DrawingTool.Text:
                HandleTextTool(chartPoint, point, viewModel);
                return true;

            case DrawingTool.Eraser:
                HandleEraser(chartPosition, viewModel, coordinateTransform);
                return true;

            case DrawingTool.Pointer:
                return HandlePointerTool(point, chartPosition, viewModel, coordinateTransform, modifiers);
        }

        return false;
    }


    /// <summary>
    /// Handles the Pointer Released event.
    /// </summary>
    /// <param name="viewModel">The chart view model.</param>
    /// <returns>True if the event was handled and requires a visual update.</returns>
    public bool HandlePointerReleased(ChartViewModel? viewModel, ICoordinateTransform? coordinateTransform = null)
    {
        bool handled = false;

        if (viewModel != null) ArmOrResetSelectionIdleTimer(viewModel.ObjectManager);

        if (IsDrawingRuler)
        {
            IsDrawingRuler = false;
            handled = true;
        }

        if (IsRubberBandSelecting)
        {
            IsRubberBandSelecting = false;
            handled = true;

            var transform = coordinateTransform ?? _lastCoordinateTransform;
            if (viewModel?.ObjectManager != null && transform != null)
            {
                double minX = Math.Min(RubberBandStartPoint.X, RubberBandCurrentPoint.X);
                double maxX = Math.Max(RubberBandStartPoint.X, RubberBandCurrentPoint.X);
                double minY = Math.Min(RubberBandStartPoint.Y, RubberBandCurrentPoint.Y);
                double maxY = Math.Max(RubberBandStartPoint.Y, RubberBandCurrentPoint.Y);

                if ((maxX - minX) > 4.0 || (maxY - minY) > 4.0)
                {
                    var rect = new global::Avalonia.Rect(minX, minY, Math.Max(1.0, maxX - minX), Math.Max(1.0, maxY - minY));
                    var intersectingIds = new List<Guid>();

                    var objects = viewModel.ObjectManager.Objects;
                    for (int i = 0; i < objects.Count; i++)
                    {
                        var obj = objects[i];
                        if (!viewModel.ObjectManager.IsVisible(obj.Id)) continue;
                        if (_activePanelIndex >= 0 && obj.PanelIndex != _activePanelIndex) continue;

                        if (IsObjectIntersectingRect(obj, rect, transform))
                        {
                            intersectingIds.Add(obj.Id);
                        }
                    }

                    bool clearExisting = !_rubberBandModifiers.HasFlag(KeyModifiers.Control);
                    viewModel.ObjectManager.SelectObjects(intersectingIds, clearExisting: clearExisting);
                }
            }
        }

        if (DraggedObject != null)
        {
            var objToNotify = DraggedObject;

            // Recalculate patterns/analyses now that the drag has finished, instead of
            // on every PointerMoved frame during the drag (LINQ + regression/histogram/
            // pattern-detection recompute per frame caused visible drag stutter, and for
            // Harmonic/Elliott it also made large patterns flicker as candle subsets changed).
            var releaseContext = viewModel?.CreateDrawingCalculationContext() ?? DrawingCalculationContext.Empty;

            // End-point snap of a fixed-period range drawing: an explicit step of the confirmed edit, only when the pointer really moved something, and before the recalculation
            // and before the drag transaction is committed below (one undo step restores both the anchors and the period). A handle drag resizes or slides the range; a body move re-snaps it.
            bool snapRange = _dragPointerMoved;
            int releasedHandle = DraggedHandleIndex;
            if (snapRange)
            {
                DrawingRecalculation.SnapRangeAfterEdit(
                    objToNotify,
                    releaseContext.Candles,
                    releasedHandle >= 0 && releasedHandle < 2 ? StockAnalyzer.Core.Drawing.RangeSnapKind.HandleRelease : StockAnalyzer.Core.Drawing.RangeSnapKind.BodyMove,
                    releasedHandle);
            }

            DrawingRecalculation.AfterMoveCompleted(objToNotify, releaseContext);

            RelativePerformanceLineObject? movedRelPerfMember = null;
            if (_linkedMoveMembers != null)
            {
                for (int i = 0; i < _linkedMoveMembers.Length; i++)
                {
                    if (snapRange)
                    {
                        DrawingRecalculation.SnapRangeAfterEdit(_linkedMoveMembers[i], releaseContext.Candles, StockAnalyzer.Core.Drawing.RangeSnapKind.BodyMove);
                    }

                    DrawingRecalculation.AfterMoveCompleted(_linkedMoveMembers[i], releaseContext);
                    if (movedRelPerfMember == null && _linkedMoveMembers[i] is RelativePerformanceLineObject relLinked)
                    {
                        movedRelPerfMember = relLinked;
                    }
                }
            }
            ClearLinkedMoveState();

            if (_multiSelectMoveMembers != null)
            {
                for (int i = 0; i < _multiSelectMoveMembers.Length; i++)
                {
                    if (snapRange)
                    {
                        DrawingRecalculation.SnapRangeAfterEdit(_multiSelectMoveMembers[i], releaseContext.Candles, StockAnalyzer.Core.Drawing.RangeSnapKind.BodyMove);
                    }

                    DrawingRecalculation.AfterMoveCompleted(_multiSelectMoveMembers[i], releaseContext);
                    if (movedRelPerfMember == null && _multiSelectMoveMembers[i] is RelativePerformanceLineObject relMulti)
                    {
                        movedRelPerfMember = relMulti;
                    }
                }
            }
            ClearMultiSelectMoveState();
            _dragPointerMoved = false;

            _candleDataCache.Invalidate();
            _normalizedGesture=null;
            DraggedObject = null;
            DraggedHandleIndex = -1;
            _activeSmartGuideLines.Clear();
            _moveDragAnchorPoints = null;

            OnObjectDragged?.Invoke(objToNotify);
            if (movedRelPerfMember != null && objToNotify is not RelativePerformanceLineObject)
            {
                OnObjectDragged?.Invoke(movedRelPerfMember);
            }

            // Point/handle drags mutate an existing object's Points in place (no Add/Remove).
            // If an active drag transaction was opened, commit it; otherwise fall back to explicit persist.
            if (_activeDragToken.HasValue)
            {
                var token = _activeDragToken.Value;
                _activeDragToken = null;
                var coord = _activeCoordinator ?? viewModel?.DrawingEditCoordinator;
                _activeCoordinator = null;
                coord?.Commit(token);
            }
            else
            {
                viewModel?.PersistCurrentDrawings();
            }

            handled = true;
        }

        if (IsDragging)
        {
            IsDragging = false;
            handled = true;
        }

        if (IsDrawingNewShape && CurrentDrawingObject != null && viewModel?.ObjectManager != null)
        {
            // tools that finish on Release (Drag-to-Draw)
            if (_activeBehavior != null && _activeBehavior.FinishesOnRelease)
            {
                FinishDrawing(viewModel.ObjectManager, viewModel?.LayerService, viewModel?.DrawingEditCoordinator);
                if (viewModel != null && ShouldReturnToPointerAfterFinish()) viewModel.CurrentTool = DrawingTool.Pointer;
                handled = true;
            }
        }

        if (viewModel != null)
        {
            viewModel.FloatingStyleBar.IsVisible = false;
        }

        return handled;
    }

    private void HandleEditObject(IChartObject hitObject, ChartViewModel viewModel, ICoordinateTransform? transform = null)
    {
        var existingSnapshot = (hitObject as StockAnalyzer.Avalonia.Drawing.Objects.InformationObject)?.Snapshot
            ?? viewModel.ObjectManager.InformationObject?.Snapshot;

        CancelActiveDragTransaction(viewModel);
        _candleDataCache.Invalidate();
        DraggedObject = null;
        DraggedHandleIndex = -1;
        _activeSmartGuideLines.Clear();
        _moveDragAnchorPoints = null;
        ClearLinkedMoveState();
        ClearMultiSelectMoveState();

        _ = global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
        {
            // F01 fix: CancelActiveDragTransaction() above may have already run DrawingEditCoordinator
            // .Cancel -> RestoreContextState, which materializes brand-new runtime IChartObject instances
            // (new Id) via ChartObjectManager.LoadSnapshot and orphans the pre-cancel hitObject reference.
            // Re-resolve the live object identity before binding the dialog, or the dialog edits a
            // detached instance whose changes are never rendered or persisted (manager still holds the
            // untouched materialized copy). TryResolveCurrentRuntimeId returns false (with the original
            // Id echoed back) when no persistent mapping exists yet -- e.g. a just-drawn, never-committed
            // object -- so falling back to hitObject.Id in that case is correct, not a stale reference.
            var editTarget = hitObject;
            if (viewModel.DrawingEditCoordinator != null)
            {
                var liveId = hitObject.Id;
                if (viewModel.DrawingEditCoordinator.TryResolveCurrentRuntimeId(hitObject.Id, out var resolvedLiveId))
                {
                    liveId = resolvedLiveId;
                }
                var liveObject = viewModel.ObjectManager.GetObject(liveId);
                if (liveObject == null)
                {
                    // Object no longer exists under either identity: do not edit a stale reference.
                    return;
                }
                editTarget = liveObject;
            }

            if (editTarget is StockAnalyzer.Avalonia.Drawing.Objects.InformationObject infoTarget)
            {
                if (viewModel.Candles != null && viewModel.Candles.Count > 0)
                {
                    var inspectTime = (existingSnapshot ?? infoTarget.Snapshot)?.Timestamp ?? viewModel.Candles.Last().Timestamp;
                    infoTarget.Snapshot = ChartInformationDataProvider.Extract(
                        viewModel,
                        inspectTime,
                        viewModel.Candles.Last().Close);
                }
                else if (infoTarget.Snapshot == null)
                {
                    infoTarget.Snapshot = existingSnapshot;
                }
            }
            if (viewModel.ObjectManager.InformationObject is { } mgrInfo && mgrInfo.Snapshot == null)
            {
                mgrInfo.Snapshot = (editTarget as StockAnalyzer.Avalonia.Drawing.Objects.InformationObject)?.Snapshot
                    ?? existingSnapshot
                    ?? (viewModel.Candles != null && viewModel.Candles.Count > 0
                        ? ChartInformationDataProvider.Extract(
                            viewModel,
                            viewModel.Candles.Last().Timestamp,
                            viewModel.Candles.Last().Close)
                        : null);
            }

            var dtwSnapshot = (editTarget as StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject)?.CaptureSearchSettings();

            // Generic Apply-without-closing support: commits the just-edited Color/Thickness/panel-
            // specific settings and redraws immediately via the same NotifyObjectChanged path
            // DrawingObjectsViewModel.OpenSettingsForModelAsync uses for the Layers Panel entry
            // point. Deliberately does NOT replicate the type-specific recalculation performed below
            // on final "Changed" close (ZigZag threshold recompute, DTW re-search, Kalman recalc) --
            // those only matter for a handful of specialized tools and remain a known limitation of
            // Apply from this canvas-double-click entry point; the common case (Color/Thickness/
            // generic panel settings) now updates live regardless of which entry point opened the dialog.
            var result = await _dialogService.ShowDrawingSettingsWithPreviewAsync(editTarget, onApply: obj =>
            {
                if (viewModel.Candles != null)
                {
                    DeferredComputationRecalculator.TryRecalculate(obj, viewModel.Candles);
                }
                if (obj is RelativePerformanceLineObject)
                {
                    OnDrawingFinished?.Invoke(obj);
                }
                viewModel.ObjectManager.NotifyObjectChanged(obj.Id);
                if (viewModel.DrawingEditCoordinator == null)
                {
                    viewModel.PersistCurrentDrawings();
                }
                viewModel.RequestRender(RenderReason.DataChanged);
            }, coordinator: viewModel.DrawingEditCoordinator, candles: viewModel.Candles,
               transformResolver: panelIndex => viewModel.ResolvePanelTransform(panelIndex) ?? transform, layerService: viewModel.LayerService,
               eligibilityContext: viewModel.CreateViewportEligibilityContext(),
               redrawPreview: () => viewModel.RequestRender(RenderReason.DataChanged),
               resolveTarget: id =>
               {
                   var live = viewModel.ObjectManager.GetObject(id);
                   if (live == null || live.GetType() != editTarget.GetType()) return null;
                   return editTarget = live;
               });

            if (result == DrawingSettingsResult.Deleted)
            {
                var targetId = editTarget.Id;
                if(viewModel.ObjectManager.RefuseGroupRemoval(targetId)) return;
                if (viewModel.DrawingEditCoordinator != null)
                {
                    if (viewModel.DrawingEditCoordinator.TryResolveCurrentRuntimeId(editTarget.Id, out var resolvedId))
                    {
                        targetId = resolvedId;
                    }
                    viewModel.DrawingEditCoordinator.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Delete, () =>
                    {
                        if(viewModel.ObjectManager.RemoveObject(targetId)) viewModel.LayerService.RemoveObjectFromLayer(targetId);
                    });
                }
                else
                {
                    if(viewModel.ObjectManager.RemoveObject(targetId)) viewModel.LayerService.RemoveObjectFromLayer(targetId);
                }
            }
            else if (result == DrawingSettingsResult.Changed)
            {
                if (viewModel.Candles != null)
                {
                    DeferredComputationRecalculator.TryRecalculate(editTarget, viewModel.Candles);
                }

                if (editTarget is StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject dtwObj &&
                    dtwSnapshot.HasValue &&
                    dtwObj.HasSearchSettingsChanged(dtwSnapshot.Value))
                {
                    OnDrawingFinished?.Invoke(dtwObj);
                }
                else if (editTarget is RelativePerformanceLineObject)
                {
                    OnDrawingFinished?.Invoke(editTarget);
                }

                viewModel.ObjectManager.NotifyObjectChanged(editTarget.Id);
                viewModel.RequestRender(RenderReason.DataChanged);
            }

            // If coordinator is active, persistence is handled automatically via CommitSucceeded.
            if (viewModel.DrawingEditCoordinator == null)
            {
                viewModel.PersistCurrentDrawings();
            }
            OnObjectEdited?.Invoke();
        });
    }

    private void HandleEyedropper(global::Avalonia.Point screenPoint, ChartViewModel viewModel)
    {
        var sampled = PixelColorSampler?.Invoke(screenPoint);
        if (sampled.HasValue)
        {
            var color = sampled.Value;
            DrawingThemeContext.SetDefaultColor(color);

            if (viewModel.ObjectManager.SelectedObjects.Count > 0)
            {
                var avaloniaColor = global::Avalonia.Media.Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue);
                if (viewModel.DrawingEditCoordinator != null)
                {
                    viewModel.DrawingEditCoordinator.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.StyleChange, () =>
                    {
                        foreach (var obj in viewModel.ObjectManager.SelectedObjects)
                        {
                            obj.Color = avaloniaColor;
                        }
                    });
                }
                else
                {
                    foreach (var obj in viewModel.ObjectManager.SelectedObjects)
                    {
                        obj.Color = avaloniaColor;
                    }
                }
                viewModel.RequestRender(RenderReason.DataChanged);
            }
        }

        if (ShouldReturnToPointerAfterFinish()) viewModel.CurrentTool = DrawingTool.Pointer;
    }

    private void HandleTextTool(ChartPoint chartPoint, global::Avalonia.Point screenPoint, ChartViewModel viewModel)
    {
        int panelIndex = _activePanelIndex;
        var textObj = new TextObject(chartPoint, "Text") { PanelIndex = panelIndex };
        _presetService.ApplyPresetToNewObject(DrawingTool.Text, textObj);

        void AddAction()
        {
            viewModel.ObjectManager.AddObject(textObj);
            var panelKey = panelIndex >= 0 ? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(panelIndex) : StockAnalyzer.Core.Models.Drawing.PanelKey.Main;
            viewModel.LayerService?.AddObjectToLayer(textObj.Id, panelKey);
            viewModel.ObjectManager.SelectObject(textObj.Id);
        }

        if (viewModel.DrawingEditCoordinator != null)
        {
            viewModel.DrawingEditCoordinator.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Add, AddAction);
        }
        else
        {
            AddAction();
        }

        viewModel.RequestRender(RenderReason.DataChanged);
        if (ShouldReturnToPointerAfterFinish()) viewModel.CurrentTool = DrawingTool.Pointer;
    }

    private IChartObject? GetObjectAt(global::Avalonia.Point chartPosition, ICoordinateTransform transform, ChartViewModel viewModel)
    {
        if (LayeredScene != null)
        {
            var panelKey = _activePanelIndex == -1
                ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main
                : StockAnalyzer.Avalonia.Drawing.DrawingPanelResolver.TryResolvePanelKey(_activePanelIndex, viewModel.Indicators, viewModel.IsSubWindowVisible)
                  ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(_activePanelIndex);

            var hitId = LayeredScene.HitTest(panelKey, chartPosition, transform, screenSpaceTransform: GetScreenSpaceTransform(transform));
            if (hitId.HasValue)
            {
                return viewModel.ObjectManager.GetObject(LayeredScene.RuntimeId(panelKey,hitId.Value));
            }
            return null;
        }

        return viewModel.ObjectManager.GetObjectAt(chartPosition, transform, _activePanelIndex);
    }

    private bool HandleEraserInternal(global::Avalonia.Point chartPosition, ChartViewModel viewModel, ICoordinateTransform transform)
    {
        Guid? targetIdToRemove = null;
        if (LayeredScene != null)
        {
            var panelKey = _activePanelIndex == -1
                ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main
                : StockAnalyzer.Avalonia.Drawing.DrawingPanelResolver.TryResolvePanelKey(_activePanelIndex, viewModel.Indicators, viewModel.IsSubWindowVisible)
                  ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(_activePanelIndex);

            if (LayeredScene.HandleEraserAt(panelKey, chartPosition, transform, out var targetId, out _, screenSpaceTransform: GetScreenSpaceTransform(transform)))
            {
                targetIdToRemove = targetId is {} persistent ? LayeredScene.RuntimeId(panelKey,persistent) : null;
            }
        }
        else
        {
            var hitObject = viewModel.ObjectManager.GetObjectAt(chartPosition, transform, _activePanelIndex);
            if (hitObject != null && !viewModel.ObjectManager.IsLocked(hitObject.Id))
            {
                targetIdToRemove = hitObject.Id;
            }
        }

        if (targetIdToRemove.HasValue)
        {
            var id = targetIdToRemove.Value;
            if(viewModel.ObjectManager.RefuseGroupRemoval(id)) return false;

            if (viewModel.DrawingEditCoordinator != null)
            {
                viewModel.DrawingEditCoordinator.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Delete, () =>
                {
                    if(viewModel.ObjectManager.RemoveObject(id)) viewModel.LayerService.RemoveObjectFromLayer(id);
                });
            }
            else
            {
                if(viewModel.ObjectManager.RemoveObject(id)) viewModel.LayerService.RemoveObjectFromLayer(id);
            }
            return true;
        }

        return false;
    }

    private void HandleEraser(global::Avalonia.Point chartPosition, ChartViewModel viewModel, ICoordinateTransform transform)
    {
        HandleEraserInternal(chartPosition, viewModel, transform);
        IsEraserActive = true;
    }

    /// <summary>
    /// Captures the reference state for a whole-object (Move) drag: a snapshot of the
    /// object's points at this exact moment, and a zeroed "already applied" delta.
    /// See the anchor-based displacement comment in <see cref="HandleObjectDrag"/> for why.
    /// </summary>
    private bool BeginMoveDragAnchor(IChartObject obj, ChartViewModel? viewModel = null)
    {
        if (!StartDragTransaction(viewModel, isHandleDrag: false))
        {
            return false;
        }
        _moveDragAnchorPoints = new List<ChartPoint>(obj.Points);
        _moveDragAppliedTimeDelta = TimeSpan.Zero;
        _moveDragAppliedPriceDelta = 0m;
        var manager = viewModel?.ObjectManager ?? _activeObjectManager;
        BeginLinkedMove(obj, manager);
        BeginMultiSelectMove(obj, manager);
        return true;
    }

    private void ClearMultiSelectMoveState()
    {
        _multiSelectMoveMembers = null;
        _multiSelectMoveAnchorPoints = null;
    }

    private void BeginMultiSelectMove(IChartObject dragged, ChartObjectManager? manager)
    {
        ClearMultiSelectMoveState();
        if (manager == null || manager.SelectedIds.Count <= 1) return;

        var selected = manager.SelectedObjects;
        var members = new List<IChartObject>(selected.Count);
        for (int i = 0; i < selected.Count; i++)
        {
            var item = selected[i];
            if (item.Id == dragged.Id) continue;
            if (_linkedMoveMembers != null && Array.IndexOf(_linkedMoveMembers, item) >= 0) continue;
            members.Add(item);
        }

        if (members.Count == 0) return;

        _multiSelectMoveMembers = members.ToArray();
        _multiSelectMoveAnchorPoints = new List<ChartPoint>[members.Count];
        for (int i = 0; i < members.Count; i++)
        {
            _multiSelectMoveAnchorPoints[i] = new List<ChartPoint>(members[i].Points);
        }
    }

    private void ApplyMultiSelectMoveStep(TimeSpan totalTimeDelta, decimal totalPriceDelta)
    {
        var members = _multiSelectMoveMembers;
        var anchors = _multiSelectMoveAnchorPoints;
        if (members == null || anchors == null) return;

        for (int i = 0; i < members.Length; i++)
        {
            var member = members[i];
            var anchorPoints = anchors[i];
            for (int ptIdx = 0; ptIdx < member.Points.Count && ptIdx < anchorPoints.Count; ptIdx++)
            {
                var anchorPt = anchorPoints[ptIdx];
                member.Points[ptIdx] = new ChartPoint(anchorPt.Time.Add(totalTimeDelta), anchorPt.Price + totalPriceDelta);
            }
            if (member is StockAnalyzer.Avalonia.Drawing.RelativeGeometricRenderer geomR)
            {
                geomR.Translate(TimeSpan.Zero, 0m); // Invalidate cached bounds
            }
        }
    }

    private void ClearLinkedMoveState()
    {
        _linkedMoveMembers = null;
        _linkedMoveAnchorPoints = null;
        _linkedSmartGuideTargets = null;
        _linkedAppliedTimeDelta = TimeSpan.Zero;
        _linkedAppliedPriceDelta = 0m;
    }

    /// <summary>
    /// Resolves the link-group members that must follow <paramref name="dragged"/> and snapshots their start points.
    /// Leaves the linked state cleared (=> behavior identical to an unlinked drag) when the object is not linked.
    /// </summary>
    private void BeginLinkedMove(IChartObject dragged, ChartObjectManager? manager)
    {
        ClearLinkedMoveState();
        if (manager == null || !manager.TryGetLinkedMembers(dragged.Id, out var memberIds)) return;

        var members = new List<IChartObject>(memberIds.Count);
        for (int i = 0; i < memberIds.Count; i++)
        {
            if (memberIds[i] == dragged.Id) continue;
            var member = manager.GetObject(memberIds[i]);
            if (member != null && DrawingLinkEligibility.IsLinkableType(member)) members.Add(member);
        }
        if (members.Count == 0) return;

        _linkedMoveMembers = members.ToArray();
        _linkedMoveAnchorPoints = new List<ChartPoint>[members.Count];
        for (int i = 0; i < members.Count; i++)
        {
            _linkedMoveAnchorPoints[i] = new List<ChartPoint>(members[i].Points);
        }

        // Members move together with the dragged object, so they must not act as snap targets for it.
        var targets = new List<IChartObject>(manager.Objects.Count);
        foreach (var candidate in manager.Objects)
        {
            if (Array.IndexOf(_linkedMoveMembers, candidate) < 0) targets.Add(candidate);
        }
        _linkedSmartGuideTargets = targets;
    }

    /// <summary>
    /// Applies the dragged object's displacement to every linked member for the current frame.
    /// Members receive the same (time, price) displacement the dragged object experienced; a bar-locked
    /// dragged object contributes no price displacement. Bar-locked members translate by whole bars instead.
    /// </summary>
    private void ApplyLinkedMoveStep(
        bool draggedMovedByBars,
        TimeSpan totalTimeDelta,
        decimal totalPriceDelta,
        DateTime anchorTime,
        DateTime targetTime,
        IReadOnlyList<CoreCandleData>? fullHistoryCandles,
        ChartDataSnapshot snapshot)
    {
        var members = _linkedMoveMembers;
        var anchors = _linkedMoveAnchorPoints;
        if (members == null || anchors == null) return;

        var memberPriceDelta = draggedMovedByBars ? 0m : totalPriceDelta;
        var stepTime = totalTimeDelta - _linkedAppliedTimeDelta;
        var stepPrice = memberPriceDelta - _linkedAppliedPriceDelta;
        bool hasHistory = fullHistoryCandles != null && fullHistoryCandles.Count > 0;

        for (int i = 0; i < members.Length; i++)
        {
            var member = members[i];
            if (hasHistory && BarLockedTranslation.IsBarLocked(member) && anchors[i].Count >= 2)
            {
                member.Points[0] = anchors[i][0];
                member.Points[1] = anchors[i][1];
                BarLockedTranslation.TryTranslate(member, anchorTime, targetTime, fullHistoryCandles);
            }
            else
            {
                member.Translate(stepTime, stepPrice);
            }

            DrawingRecalculation.AfterMoveFrame(member, snapshot.Candles);
        }

        _linkedAppliedTimeDelta = totalTimeDelta;
        _linkedAppliedPriceDelta = memberPriceDelta;
    }

    private bool HandlePointerTool(global::Avalonia.Point point, global::Avalonia.Point chartPosition, ChartViewModel viewModel, ICoordinateTransform transform, KeyModifiers modifiers = KeyModifiers.None)
    {
        var selectedObject = viewModel.ObjectManager.SelectedObject;
        if (selectedObject != null)
        {
            var selectedTransform = ResolveEffectiveTransform(selectedObject, transform, viewModel.LayerService);
            if (selectedObject is StockAnalyzer.Avalonia.Drawing.IAabbDeformableObject aabbSelected)
            {
                var handles = aabbSelected.GetAabbHandlePositions(selectedTransform);
                for (int i = 0; i < handles.Length; i++)
                {
                    if (Math.Abs(handles[i].X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                        Math.Abs(handles[i].Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                    {
                        return BeginHandleDrag(selectedObject, i, point, viewModel);
                    }
                }
            }
            // 1. Check Handle Hit Test on Selected Object
            else if (selectedObject is StockAnalyzer.Avalonia.Drawing.RectangleObject)
            {
                if (selectedObject.Points.Count >= 2)
                {
                    var p1 = selectedTransform.ChartToScreen(selectedObject.Points[0]);
                    var p2 = selectedTransform.ChartToScreen(selectedObject.Points[1]);

                    var handles = new global::Avalonia.Point[] {
                        new global::Avalonia.Point(p1.X, p1.Y), // TopLeft or BottomLeft
                        new global::Avalonia.Point(p2.X, p1.Y), // TopRight or BottomRight
                        new global::Avalonia.Point(p2.X, p2.Y), // BottomRight or TopRight
                        new global::Avalonia.Point(p1.X, p2.Y)  // BottomLeft or TopLeft
                    };

                    for (int i = 0; i < 4; i++)
                    {
                        if (Math.Abs(handles[i].X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                            Math.Abs(handles[i].Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                        {
                            return BeginHandleDrag(selectedObject, i, point, viewModel);
                        }
                    }
                }
            }
            else if (selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.KalmanFilterProjectionObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.ClothoidCurveProjectionObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.ArimaProjectionObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.FftProjectionObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HmmProjectionObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.PearsonProjectionObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.FrechetProjectionObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaMultiComponentObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaSupportResistanceObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaAnomalyHighlightObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.AutoTimeCycleObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HarmonicPatternObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.AutoElliottWaveObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughAutoLinesObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughParabolicCurveObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughKeyLevelsObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughResonantFanObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughMagneticLineObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.FixedRangeVolumeProfileObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.TimeAtPriceObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.DistributionRangeObject ||
                     selectedObject is StockAnalyzer.Avalonia.Drawing.IRangeAnalysisDrawing)
            {
                if (selectedObject.Points.Count >= 2)
                {
                    var p0 = selectedTransform.ChartToScreen(selectedObject.Points[0]);
                    var p1 = selectedTransform.ChartToScreen(selectedObject.Points[1]);

                    if (Math.Abs(p0.X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx)
                    {
                        return BeginHandleDrag(selectedObject, 0, point, viewModel);
                    }
                    if (Math.Abs(p1.X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx)
                    {
                        return BeginHandleDrag(selectedObject, 1, point, viewModel);
                    }
                }
            }
            else if (selectedObject is LongShortPositionObject ls2 && ls2.Points.Count >= 3)
            {
                var handles = GetLongShortPositionHandles(ls2, selectedTransform);
                for (int i = 0; i < handles.Length; i++)
                {
                    if (Math.Abs(handles[i].X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                        Math.Abs(handles[i].Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                    {
                        return BeginHandleDrag(selectedObject, i, point, viewModel);
                    }
                }
            }
            else if (selectedObject is EllipseObject ellipseHandles2)
            {
                var handles = ellipseHandles2.GetSelectionHandleScreenPositions(selectedTransform);
                // See the matching loop above: scan highest-index-first so an overlapping circumference
                // handle (drawn on top of the corner) remains grabbable instead of being permanently
                // shadowed by the handle underneath it.
                for (int i = handles.Length - 1; i >= 0; i--)
                {
                    if (Math.Abs(handles[i].X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                        Math.Abs(handles[i].Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                    {
                        return BeginHandleDrag(selectedObject, i, point, viewModel);
                    }
                }
            }
            else
            {
                int handleCount = selectedObject is ElliottWaveObject manualElliott
                    ? manualElliott.ActivePointCount
                    : selectedObject.Points.Count;
                for (int i = 0; i < handleCount; i++)
                {
                    var handleScreenPoint = selectedTransform.ChartToScreen(selectedObject.Points[i]);

                    if (Math.Abs(handleScreenPoint.X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx &&
                        Math.Abs(handleScreenPoint.Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                    {
                        return BeginHandleDrag(selectedObject, i, point, viewModel);
                    }
                }
            }

            // 2. Check if we hit an object to Select or Drag it
            var hitObject = GetObjectAt(chartPosition, transform, viewModel);
            if (hitObject != null)
            {
                bool isCtrl = modifiers.HasFlag(KeyModifiers.Control);
                if (isCtrl)
                {
                    viewModel.ObjectManager.ToggleSelectObject(hitObject.Id);
                    return true;
                }

                bool isAlreadySelected = viewModel.ObjectManager.SelectedIds.Contains(hitObject.Id);
                if (!isAlreadySelected)
                {
                    viewModel.ObjectManager.SelectObject(hitObject.Id);
                }

                if (!BeginMoveDragAnchor(hitObject, viewModel))
                {
                    return false;
                }
                _candleDataCache.Invalidate();
                DraggedObject = hitObject;
                LastDragPoint = point;
                _dragPointerMoved = false;
                DraggedHandleIndex = -1;
                return true;
            }
        }
        else
        {
            // No selection: check if we hit an object to select or drag
            var hitObject = GetObjectAt(chartPosition, transform, viewModel);
            if (hitObject != null)
            {
                bool isCtrl = modifiers.HasFlag(KeyModifiers.Control);
                if (isCtrl)
                {
                    viewModel.ObjectManager.ToggleSelectObject(hitObject.Id);
                    return true;
                }

                viewModel.ObjectManager.SelectObject(hitObject.Id);
                if (!BeginMoveDragAnchor(hitObject, viewModel))
                {
                    return false;
                }
                _candleDataCache.Invalidate();
                DraggedObject = hitObject;
                LastDragPoint = point;
                _dragPointerMoved = false;
                DraggedHandleIndex = -1;
                return true;
            }
        }

        // Empty space clicked:
        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            // Ctrl pressed on empty space: start Rubber-Band rectangular multi-selection
            IsRubberBandSelecting = true;
            RubberBandStartPoint = chartPosition;
            RubberBandCurrentPoint = chartPosition;
            _rubberBandModifiers = modifiers;
            return true;
        }

        // Plain click on empty space: clear selection if present and allow chart Pan (horizontal scroll)
        if (viewModel.ObjectManager.HasSelection)
        {
            viewModel.ObjectManager.DeselectAll();
        }
        return false; // Allow Pan
    }

    /// <summary>
    /// Settings -> Chart -> Drawing: Alt bypasses magnet (candle/price-time) snapping during a
    /// handle drag, matching the "Rule of Zero Interference" already applied to Smart Guide
    /// (object-to-object) snapping. When bypassed, <see cref="LastSnapChartPoint"/> is cleared so
    /// no stale snap marker renders.
    /// Candle OHLC magnet snap is also skipped inside an indicator sub-panel
    /// (<see cref="_activePanelIndex"/> &gt;= 0): the candle price scale does not apply to an
    /// indicator axis (e.g. RSI 0..100), so the raw transformed point is used there.
    /// </summary>
    private ChartPoint GetMagnetSnappedOrRawPoint(global::Avalonia.Point chartRelativePos, ChartDataSnapshot snapshot, ICoordinateTransform transform, bool isAltBypass)
        => ResolveDrawingChartPoint(chartRelativePos, snapshot.Candles, transform, bypassSnap: isAltBypass);

    /// <summary>
    /// Resolves the chart point for a drawing gesture. Applies candle OHLC magnet snap only on the
    /// main chart with snapping enabled; inside a sub-panel (or when <paramref name="bypassSnap"/>)
    /// returns the raw transformed point and clears <see cref="LastSnapChartPoint"/>.
    /// </summary>
    private ChartPoint ResolveDrawingChartPoint(
        global::Avalonia.Point pointerPos,
        IReadOnlyList<CoreCandleData> candles,
        ICoordinateTransform transform,
        bool bypassSnap)
    {
        if (bypassSnap || _activePanelIndex >= 0 || transform is ScreenSpaceCoordinateTransform)
        {
            LastSnapChartPoint = null;
            return transform.ScreenToChart(pointerPos);
        }

        var snapResult = _magnetSnapService.GetMagnetSnap(pointerPos, candles, transform);
        LastSnapChartPoint = snapResult.IsSnapped ? snapResult.SnappedChartPoint : null;
        return snapResult.SnappedChartPoint;
    }

    /// <summary>
    /// Handles dragging logic for objects (move) or handles (resize).
    /// </summary>
    public bool HandleObjectDrag(
        global::Avalonia.Point mousePos,
        ChartDataSnapshot snapshot,
        ICoordinateTransform transform,
        double chartMarginTop,
        double chartMarginHorizontal,
        global::Avalonia.Rect bounds = default,
        KeyModifiers modifiers = KeyModifiers.None,
        IReadOnlyList<CoreCandleData>? allCandles = null,
        Services.Drawing.IDrawingLayerService? layerService = null)
    {
        // F11 fix: snapshot.Candles is only the currently-visible slice (thread-safe DTO for the
        // render pass), not the full history. A range-locked FixedRangeVolumeProfileObject drag
        // must resolve bar indices against the full, stable history so that panning the visible
        // window mid-drag (or an anchor sitting off-screen) never changes the resulting bar count.
        // Falls back to snapshot.Candles when the caller has no full history available (e.g. a
        // headless/isolated caller), matching the pre-fix behavior rather than failing outright.
        // See sa_analysis_report_VolumeProfile_PostImplementation_StrictReview_20260914.md F11.
        var fullHistoryCandles = allCandles != null && allCandles.Count > 0 ? allCandles : snapshot.Candles;
        var dragged = DraggedObject;
        if (dragged == null) return false;

        var marketTransform = transform;
        bool isScreenSpaceDrag = ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(dragged, layerService);
        if (isScreenSpaceDrag)
        {
            transform = GetScreenSpaceTransform(transform);
        }

        if (!_dragPointerMoved) _normalizedGesture=null;
        _dragPointerMoved = true;
        var chartRelativePos = new global::Avalonia.Point(mousePos.X - chartMarginHorizontal, mousePos.Y - chartMarginTop);

        bool isHandleDrag = DraggedHandleIndex >= 0 &&
                            ((dragged is StockAnalyzer.Avalonia.Drawing.IAabbDeformableObject && DraggedHandleIndex < 8) ||
                             DraggedHandleIndex < dragged.Points.Count ||
                             ((dragged is StockAnalyzer.Avalonia.Drawing.RectangleObject) && DraggedHandleIndex < 4));

        var activeMoveMode = (_activeObjectManager != null && _activeObjectManager.HasExplicitMoveAxisMode(dragged.Id))
            ? _activeObjectManager.GetMoveAxisMode(dragged.Id)
            : MoveAxisMode;

        if (dragged is FreehandObject { DeclarationViewport:not null, OriginalControls:{} } ||
            dragged is TextObject { DeclarationViewport:not null, OriginalControls:{} })
        {
            // A normalized gesture has no market time/price, magnet points or cross-domain smart guides.
            // Capture the same panel-local units once; recompute each frame from original decimal controls.
            var controls=dragged is FreehandObject f ? f.OriginalControls! : ((TextObject)dragged).OriginalControls!;
            if (_normalizedGesture is null)
            {
                _normalizedWidth=transform.CanvasWidth;_normalizedHeight=transform.CanvasHeight;
                _normalizedGesture=new Core.Models.Drawing.DrawingStoredPoint[dragged.Points.Count];
                for(int i=0;i<_normalizedGesture.Length;i++) _normalizedGesture[i]=controls.Read(dragged.Points[i],i);
            }
            var points=_normalizedGesture;
            if(points.Length==0 || _normalizedWidth<=0 || _normalizedHeight<=0) return false;
            decimal minX=1,maxX=0,minY=1,maxY=0;
            foreach(var p in points) {var x=p.XValue!.Value;minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,p.YValue);maxY=Math.Max(maxY,p.YValue);}
            decimal left=minX,right=maxX,top=minY,bottom=maxY;
            if(isHandleDrag && dragged is FreehandObject)
            {
                decimal x=Math.Clamp((decimal)chartRelativePos.X/(decimal)_normalizedWidth,0m,1m);
                decimal y=Math.Clamp((decimal)chartRelativePos.Y/(decimal)_normalizedHeight,0m,1m);
                if(activeMoveMode!=DrawingMoveAxisMode.Y)
                {
                    if(DraggedHandleIndex is 0 or 6 or 7)left=x;
                    if(DraggedHandleIndex is 2 or 3 or 4)right=x;
                }
                if(activeMoveMode!=DrawingMoveAxisMode.X)
                {
                    if(DraggedHandleIndex is 0 or 1 or 2)top=y;
                    if(DraggedHandleIndex is 4 or 5 or 6)bottom=y;
                }
            }
            else
            {
                var dx=activeMoveMode==DrawingMoveAxisMode.Y ? 0m : Math.Clamp((decimal)(mousePos.X-LastDragPoint.X)/(decimal)_normalizedWidth,-minX,1-maxX);
                var dy=activeMoveMode==DrawingMoveAxisMode.X ? 0m : Math.Clamp((decimal)(mousePos.Y-LastDragPoint.Y)/(decimal)_normalizedHeight,-minY,1-maxY);
                left+=dx;right+=dx;top+=dy;bottom+=dy;
            }
            for(int i=0;i<points.Length;i++)
            {
                var p=points[i];var x=p.XValue!.Value;var y=p.YValue;
                static decimal Map(decimal v,decimal a,decimal b,decimal c,decimal d) =>
                    d-c==b-a ? v+(c-a) : v==b ? d : v==a ? c : c+(v-a)/(b-a)*(d-c);
                controls.SetNormalized(dragged,i,Map(x,minX,maxX,left,right),Map(y,minY,maxY,top,bottom));
            }
            if(dragged is FreehandObject stroke)stroke.InvalidateDeclaredGeometry();
            _activeSmartGuideLines.Clear();LastSnapChartPoint=null;
            return true;
        }

        bool isAltBypass = isScreenSpaceDrag || modifiers.HasFlag(KeyModifiers.Alt);
        bool isSmartGuidesActive = !isScreenSpaceDrag && DrawingThemeContext.SmartGuidesEnabled && !isAltBypass;
        double snapDistance = DrawingThemeContext.SmartGuideSnapDistance;
        var chartArea = bounds.Width > 0 && bounds.Height > 0
            ? new global::Avalonia.Rect(0, 0, bounds.Width, bounds.Height)
            : transform.ScreenRect;

        if (isHandleDrag)
        {
            DrawingRecalculation.BeginExtendedDrag(dragged);
            // Handle Dragging (Resize) - Apply Smart Guides or Magnet Snap in XY mode, bypass and constrain in X/Y modes
            ChartPoint chartPoint;
            if (activeMoveMode == DrawingMoveAxisMode.XY)
            {
                if (isSmartGuidesActive && _activeObjectManager != null)
                {
                    var smartSnap = _smartGuideService.SnapHandleMove(
                        dragged,
                        DraggedHandleIndex,
                        chartRelativePos,
                        _activeObjectManager.Objects,
                        transform,
                        chartArea,
                        snapDistance,
                        _activeSmartGuideLines);

                    if (smartSnap.IsSnapped)
                    {
                        chartPoint = smartSnap.SnappedChartPoint;
                        LastSnapChartPoint = null;
                    }
                    else
                    {
                        _activeSmartGuideLines.Clear();
                        chartPoint = GetMagnetSnappedOrRawPoint(chartRelativePos, snapshot, transform, isAltBypass);
                    }
                }
                else
                {
                    _activeSmartGuideLines.Clear();
                    chartPoint = GetMagnetSnappedOrRawPoint(chartRelativePos, snapshot, transform, isAltBypass);
                }
            }
            else
            {
                _activeSmartGuideLines.Clear();
                LastSnapChartPoint = null;
                var rawPoint = transform.ScreenToChart(chartRelativePos);
                var origPoint = DraggedHandleIndex < DraggedObject.Points.Count ? DraggedObject.Points[DraggedHandleIndex] : rawPoint;
                chartPoint = activeMoveMode == DrawingMoveAxisMode.X
                    ? new ChartPoint(rawPoint.Time, origPoint.Price)
                    : new ChartPoint(origPoint.Time, rawPoint.Price);
            }

            if (DraggedObject is StockAnalyzer.Avalonia.Drawing.IAabbDeformableObject aabbDeformable)
            {
                // 8-point AABB deformation:
                // 0=TopLeft, 1=TopCenter, 2=TopRight, 3=RightCenter,
                // 4=BottomRight, 5=BottomCenter, 6=BottomLeft, 7=LeftCenter.
                DateTime newMinT = _freehandAnchorMinTime;
                DateTime newMaxT = _freehandAnchorMaxTime;
                decimal newMinP = _freehandAnchorMinPrice;
                decimal newMaxP = _freehandAnchorMaxPrice;

                switch (DraggedHandleIndex)
                {
                    case 0: // TopLeft
                        newMinT = chartPoint.Time;
                        newMaxP = chartPoint.Price;
                        break;
                    case 1: // TopCenter
                        newMaxP = chartPoint.Price;
                        break;
                    case 2: // TopRight
                        newMaxT = chartPoint.Time;
                        newMaxP = chartPoint.Price;
                        break;
                    case 3: // RightCenter
                        newMaxT = chartPoint.Time;
                        break;
                    case 4: // BottomRight
                        newMaxT = chartPoint.Time;
                        newMinP = chartPoint.Price;
                        break;
                    case 5: // BottomCenter
                        newMinP = chartPoint.Price;
                        break;
                    case 6: // BottomLeft
                        newMinT = chartPoint.Time;
                        newMinP = chartPoint.Price;
                        break;
                    case 7: // LeftCenter
                        newMinT = chartPoint.Time;
                        break;
                }

                DateTime finalMinT = newMinT <= newMaxT ? newMinT : newMaxT;
                DateTime finalMaxT = newMinT <= newMaxT ? newMaxT : newMinT;
                decimal finalMinP = Math.Min(newMinP, newMaxP);
                decimal finalMaxP = Math.Max(newMinP, newMaxP);

                aabbDeformable.TransformAabb(finalMinT, finalMaxT, finalMinP, finalMaxP);
            }
            else if (DraggedObject is LongShortPositionObject ls && ls.Points.Count >= 3)
            {
                if (isScreenSpaceDrag)
                {
                    // Apply price constraints in market units, then return the handle to viewport storage.
                    ChartPoint Market(ChartPoint point) => marketTransform.ScreenToChart(transform.ChartToScreen(point));
                    var entry = Market(ls.Points[0]);
                    var proposed = Market(chartPoint);
                    proposed.Price = DraggedHandleIndex switch
                    {
                        0 => LongShortPositionObject.ClampEntryPrice(proposed.Price, Market(ls.Points[1]).Price, Market(ls.Points[2]).Price, ls.IsLong),
                        1 => LongShortPositionObject.ClampStopPrice(proposed.Price, entry.Price, ls.IsLong),
                        _ => LongShortPositionObject.ClampTargetPrice(proposed.Price, entry.Price, ls.IsLong)
                    };
                    var normalized = transform.ScreenToChart(marketTransform.ChartToScreen(proposed));
                    if (DraggedHandleIndex == 0)
                    {
                        ls.Points[0] = normalized;
                        for (int i = 1; i < 3; i++) ls.Points[i] = new ChartPoint(normalized.Time, ls.Points[i].Price);
                    }
                    else
                    {
                        ls.Points[DraggedHandleIndex] = new ChartPoint(ls.Points[0].Time, normalized.Price);
                        ls.BoxWidth = ComputeLongShortBoxWidth(ls, chartRelativePos, transform);
                    }
                    return true;
                }
                decimal entryP = (DraggedHandleIndex == 0) ? chartPoint.Price : ls.Points[0].Price;
                if (DraggedHandleIndex == 0) // Entry
                {
                    var timeDelta = chartPoint.Time - ls.Points[0].Time;
                    decimal stopP = ls.Points[1].Price;
                    decimal targetP = ls.Points[2].Price;

                    // Clamp so Entry cannot cross past Stop/Target (mirrors the existing
                    // Stop/Target clamps below, which already prevent them from crossing Entry).
                    decimal newEntry = LongShortPositionObject.ClampEntryPrice(chartPoint.Price, stopP, targetP, ls.IsLong);

                    ls.Points[0] = new ChartPoint(chartPoint.Time, newEntry);
                    ls.Points[1] = new ChartPoint(ls.Points[1].Time.Add(timeDelta), ls.Points[1].Price);
                    ls.Points[2] = new ChartPoint(ls.Points[2].Time.Add(timeDelta), ls.Points[2].Price);
                }
                else if (DraggedHandleIndex == 1) // Stop
                {
                    decimal newStop = LongShortPositionObject.ClampStopPrice(chartPoint.Price, entryP, ls.IsLong);
                    ls.Points[1] = new ChartPoint(ls.Points[0].Time, newStop);
                    ls.BoxWidth = ComputeLongShortBoxWidth(ls, chartRelativePos, transform);
                }
                else if (DraggedHandleIndex == 2) // Target
                {
                    decimal newTarget = LongShortPositionObject.ClampTargetPrice(chartPoint.Price, entryP, ls.IsLong);
                    ls.Points[2] = new ChartPoint(ls.Points[0].Time, newTarget);
                    ls.BoxWidth = ComputeLongShortBoxWidth(ls, chartRelativePos, transform);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.GeometricPatternObject geom && DraggedHandleIndex == 0)
            {
                var prevPoint = geom.Points[0];
                var timeDelta = chartPoint.Time - prevPoint.Time;
                var priceDelta = chartPoint.Price - prevPoint.Price;
                geom.Translate(timeDelta, priceDelta);
                // Recalculation is deferred to HandlePointerReleased (see comment there);
                // per-frame LINQ + pattern re-detection here caused drag stutter.
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject dtwObj)
            {
                if (dtwObj.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    dtwObj.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, dtwObj.Points[DraggedHandleIndex].Price);
                    dtwObj.IsUnmatched = false;
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.KalmanFilterProjectionObject kalmanDrag)
            {
                if (kalmanDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    kalmanDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, kalmanDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.ClothoidCurveProjectionObject clothoidDrag)
            {
                if (clothoidDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    clothoidDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, clothoidDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.ArimaProjectionObject arimaDrag)
            {
                if (arimaDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    arimaDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, arimaDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.FftProjectionObject fftDrag)
            {
                if (fftDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    fftDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, fftDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.HmmProjectionObject hmmDrag)
            {
                if (hmmDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    hmmDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, hmmDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.PearsonProjectionObject pearsonDrag)
            {
                if (pearsonDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    pearsonDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, pearsonDrag.Points[DraggedHandleIndex].Price);
                    pearsonDrag.IsUnmatched = false;
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.FrechetProjectionObject frechetDrag)
            {
                if (frechetDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    frechetDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, frechetDrag.Points[DraggedHandleIndex].Price);
                    frechetDrag.IsUnmatched = false;
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject ssaDrag)
            {
                if (ssaDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    ssaDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, ssaDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.AutoTimeCycleObject autoCycleDrag)
            {
                if (autoCycleDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    autoCycleDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, autoCycleDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaMultiComponentObject ssaMultiDrag)
            {
                if (ssaMultiDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    ssaMultiDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, ssaMultiDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaSupportResistanceObject ssaSnrDrag)
            {
                if (ssaSnrDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    ssaSnrDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, ssaSnrDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaAnomalyHighlightObject ssaAnomalyDrag)
            {
                if (ssaAnomalyDrag.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    ssaAnomalyDrag.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, ssaAnomalyDrag.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.HarmonicPatternObject ||
                     DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.AutoElliottWaveObject ||
                     DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughAutoLinesObject ||
                     DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughParabolicCurveObject ||
                     DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughKeyLevelsObject ||
                     DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughResonantFanObject ||
                     DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.HoughMagneticLineObject)
            {
                if (DraggedObject.Points.Count >= 2 && DraggedHandleIndex >= 0 && DraggedHandleIndex < 2)
                {
                    DraggedObject.Points[DraggedHandleIndex] = new ChartPoint(chartPoint.Time, DraggedObject.Points[DraggedHandleIndex].Price);
                }
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.FixedRangeVolumeProfileObject frvp)
            {
                TryUpdateBarLockedVerticalHandleDrag(frvp, !isScreenSpaceDrag && frvp.LockRange, chartPoint, fullHistoryCandles);
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.TimeAtPriceObject tap)
            {
                TryUpdateBarLockedVerticalHandleDrag(tap, !isScreenSpaceDrag && tap.LockRange, chartPoint, fullHistoryCandles);
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.DistributionRangeObject dist)
            {
                TryUpdateBarLockedVerticalHandleDrag(dist, !isScreenSpaceDrag && dist.LockRange, chartPoint, fullHistoryCandles);
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.RectangleObject)
            {
                if (DraggedObject.Points.Count >= 2)
                {
                    var p0 = DraggedObject.Points[0];
                    var p1 = DraggedObject.Points[1];

                    if (DraggedHandleIndex == 0)
                    {
                        DraggedObject.Points[0] = chartPoint;
                    }
                    else if (DraggedHandleIndex == 2)
                    {
                        DraggedObject.Points[1] = chartPoint;
                    }
                    else if (DraggedHandleIndex == 1)
                    {
                        DraggedObject.Points[1] = new ChartPoint(chartPoint.Time, p1.Price);
                        DraggedObject.Points[0] = new ChartPoint(p0.Time, chartPoint.Price);
                    }
                    else if (DraggedHandleIndex == 3)
                    {
                        DraggedObject.Points[0] = new ChartPoint(chartPoint.Time, p0.Price);
                        DraggedObject.Points[1] = new ChartPoint(p1.Time, chartPoint.Price);
                    }
                }
            }
            else if (DraggedObject is CatenaryCurveObject catObj && catObj.Points.Count >= 3)
            {
                if (DraggedHandleIndex == 0) // Start point (P0)
                {
                    catObj.Points[0] = chartPoint;
                    catObj.SynchronizeMidpoint();
                }
                else if (DraggedHandleIndex == 1) // End point (P1)
                {
                    catObj.Points[1] = chartPoint;
                    catObj.SynchronizeMidpoint();
                }
                else if (DraggedHandleIndex == 2) // Sag control point (P2)
                {
                    long midTicks = catObj.Points[0].Time.Ticks + (catObj.Points[1].Time.Ticks - catObj.Points[0].Time.Ticks) / 2;
                    catObj.Points[2] = new ChartPoint(new DateTime(midTicks), chartPoint.Price);
                }
            }
            else if (DraggedObject is CurveTrendObject curveTrend && curveTrend.Points.Count >= 3)
            {
                if (DraggedHandleIndex == 0) // Start point (P0)
                {
                    long initialMidTicks = curveTrend.Points[0].Time.Ticks + (curveTrend.Points[1].Time.Ticks - curveTrend.Points[0].Time.Ticks) / 2;
                    long dTime = curveTrend.Points[2].Time.Ticks - initialMidTicks;
                    decimal dPrice = curveTrend.Points[2].Price - (curveTrend.Points[0].Price + curveTrend.Points[1].Price) / 2m;

                    curveTrend.Points[0] = chartPoint;
                    long newMidTicks = chartPoint.Time.Ticks + (curveTrend.Points[1].Time.Ticks - chartPoint.Time.Ticks) / 2;
                    long newTicks = Math.Clamp(newMidTicks + dTime, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
                    decimal newPrice = (chartPoint.Price + curveTrend.Points[1].Price) / 2m + dPrice;
                    curveTrend.Points[2] = new ChartPoint(new DateTime(newTicks), newPrice);
                }
                else if (DraggedHandleIndex == 1) // End point (P1)
                {
                    long initialMidTicks = curveTrend.Points[0].Time.Ticks + (curveTrend.Points[1].Time.Ticks - curveTrend.Points[0].Time.Ticks) / 2;
                    long dTime = curveTrend.Points[2].Time.Ticks - initialMidTicks;
                    decimal dPrice = curveTrend.Points[2].Price - (curveTrend.Points[0].Price + curveTrend.Points[1].Price) / 2m;

                    curveTrend.Points[1] = chartPoint;
                    long newMidTicks = curveTrend.Points[0].Time.Ticks + (chartPoint.Time.Ticks - curveTrend.Points[0].Time.Ticks) / 2;
                    long newTicks = Math.Clamp(newMidTicks + dTime, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
                    decimal newPrice = (curveTrend.Points[0].Price + chartPoint.Price) / 2m + dPrice;
                    curveTrend.Points[2] = new ChartPoint(new DateTime(newTicks), newPrice);
                }
                else if (DraggedHandleIndex == 2) // Control point (P2)
                {
                    curveTrend.Points[2] = chartPoint;
                }
            }
            else if (DraggedObject is CurveChannelObject curveChan && curveChan.Points.Count >= 4)
            {
                if (DraggedHandleIndex == 0) // Start point (P0)
                {
                    long initialMidTicks = curveChan.Points[0].Time.Ticks + (curveChan.Points[1].Time.Ticks - curveChan.Points[0].Time.Ticks) / 2;
                    long dTime = curveChan.Points[2].Time.Ticks - initialMidTicks;
                    decimal dPrice = curveChan.Points[2].Price - (curveChan.Points[0].Price + curveChan.Points[1].Price) / 2m;

                    curveChan.Points[0] = chartPoint;
                    long newMidTicks = chartPoint.Time.Ticks + (curveChan.Points[1].Time.Ticks - chartPoint.Time.Ticks) / 2;
                    long newTicks = Math.Clamp(newMidTicks + dTime, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
                    decimal newPrice = (chartPoint.Price + curveChan.Points[1].Price) / 2m + dPrice;
                    curveChan.Points[2] = new ChartPoint(new DateTime(newTicks), newPrice);
                }
                else if (DraggedHandleIndex == 1) // End point (P1)
                {
                    long initialMidTicks = curveChan.Points[0].Time.Ticks + (curveChan.Points[1].Time.Ticks - curveChan.Points[0].Time.Ticks) / 2;
                    long dTime = curveChan.Points[2].Time.Ticks - initialMidTicks;
                    decimal dPrice = curveChan.Points[2].Price - (curveChan.Points[0].Price + curveChan.Points[1].Price) / 2m;

                    curveChan.Points[1] = chartPoint;
                    long newMidTicks = curveChan.Points[0].Time.Ticks + (chartPoint.Time.Ticks - curveChan.Points[0].Time.Ticks) / 2;
                    long newTicks = Math.Clamp(newMidTicks + dTime, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
                    decimal newPrice = (curveChan.Points[0].Price + chartPoint.Price) / 2m + dPrice;
                    curveChan.Points[2] = new ChartPoint(new DateTime(newTicks), newPrice);
                }
                else if (DraggedHandleIndex == 2) // Control point (P2)
                {
                    curveChan.Points[2] = chartPoint;
                }
                else if (DraggedHandleIndex == 3) // Offset point (P3)
                {
                    curveChan.Points[3] = chartPoint;
                }
            }
            else if (DraggedObject is EllipseObject ellipseObj)
            {
                if (DraggedHandleIndex == 0) // Center: fixed pivot, dragging translates the whole shape
                {
                    var oldCenter = ellipseObj.Points[0];
                    ellipseObj.Translate(chartPoint.Time - oldCenter.Time, chartPoint.Price - oldCenter.Price);
                }
                else if (DraggedHandleIndex == 1) // Corner: defines Rx/Ry/rotation, drags freely
                {
                    // Circumference control points must rotate/resize rigidly together with the
                    // ellipse rather than staying fixed in absolute screen space while the ellipse
                    // changes under them — otherwise the arc visually "detaches" from the ellipse as
                    // soon as the corner is dragged. Preserve each point's local (ellipse-relative)
                    // parametric angle across the drag: capture it against the OLD center/corner
                    // frame, update the corner, then re-derive each point's absolute position at the
                    // SAME local angle against the NEW frame.
                    float[]? localAngles = null;
                    if (ellipseObj.Points.Count >= 4)
                    {
                        var (oldCenter, oldRotation, oldLocalRect) = ComputeEllipseLocalFrame(ellipseObj, transform);
                        localAngles = new float[2];
                        for (int i = 0; i < 2; i++)
                        {
                            var pointScreen = transform.ChartToScreen(ellipseObj.Points[2 + i]);
                            var localPoint = EllipseArcGeometry.RotatePoint(
                                new SKPoint((float)pointScreen.X, (float)pointScreen.Y), oldCenter, -oldRotation);
                            localAngles[i] = EllipseArcGeometry.AngleFromPoint(oldLocalRect, localPoint);
                        }
                    }

                    ellipseObj.Points[1] = chartPoint;

                    if (localAngles != null)
                    {
                        var (newCenter, newRotation, newLocalRect) = ComputeEllipseLocalFrame(ellipseObj, transform);
                        for (int i = 0; i < 2; i++)
                        {
                            var newLocalPoint = EllipseArcGeometry.PointOnEllipse(newLocalRect, localAngles[i]);
                            var newGlobalPoint = EllipseArcGeometry.RotatePoint(newLocalPoint, newCenter, newRotation);
                            ellipseObj.Points[2 + i] = transform.ScreenToChart(new global::Avalonia.Point(newGlobalPoint.X, newGlobalPoint.Y));
                        }
                    }
                }
                else if (DraggedHandleIndex == 2 || DraggedHandleIndex == 3)
                {
                    // Circumference-constrained angle handles: project the raw drag position onto the
                    // current (possibly rotated) ellipse boundary so these control points can only
                    // slide around it. The projection itself happens in the ellipse's local (unrotated)
                    // frame — matching EllipseObject's own Render/HitTest — since AngleFromPoint/
                    // PointOnEllipse operate on an axis-aligned rect; the drag point is mapped in and
                    // the resulting boundary point mapped back out via the same rotation angle.
                    var (centerPoint, rotationAngle, localRect) = ComputeEllipseLocalFrame(ellipseObj, transform);

                    var dragScreen = transform.ChartToScreen(chartPoint);
                    var dragPoint = new SKPoint((float)dragScreen.X, (float)dragScreen.Y);
                    var localDragPoint = EllipseArcGeometry.RotatePoint(dragPoint, centerPoint, -rotationAngle);

                    float angle = EllipseArcGeometry.AngleFromPoint(localRect, localDragPoint);
                    var localBoundary = EllipseArcGeometry.PointOnEllipse(localRect, angle);
                    var boundaryScreen = EllipseArcGeometry.RotatePoint(localBoundary, centerPoint, rotationAngle);
                    ellipseObj.Points[DraggedHandleIndex] = transform.ScreenToChart(new global::Avalonia.Point(boundaryScreen.X, boundaryScreen.Y));
                }
            }
            else
            {
                DraggedObject.Points[DraggedHandleIndex] = chartPoint;
            }

            // FixedRangeVolumeProfileObject recalculation is deferred to
            // HandlePointerReleased (see comment there); its 50-bin histogram recompute
            // there caused drag stutter.
            //
            // RangeSplineObject / RegressionTrendObject are exceptions: unlike FRVP's
            // histogram, their Recalculate() is cheap (RangeSplineObject: O(log N)
            // binary-search range lookup; RegressionTrendObject: a single O(N) LINQ filter
            // + O(k) least-squares fit over just the candles in range) -- as long as they're
            // given the real IReadOnlyList<CoreCandleData> snapshot, NOT the LINQ
            // .Select()-wrapped IEnumerable used at release time (which for RangeSplineObject
            // specifically degrades its binary search to an O(N) linear scan -- the actual
            // source of the original stutter concern for that tool). Running these live here
            // means the curve/line itself -- not just a straight-line placeholder connecting
            // the raw click points -- tracks the drag in real time, and the endpoint no
            // longer visibly snaps to a different position only once the mouse is released
            // (their isStale fallback in DrawGeometry()/Render() otherwise draws a raw
            // straight line, since it has no way to know the real shape without this
            // recalculation).
            //
            // The input is deliberately the visible slice, not fullHistoryCandles. Relative cost per
            // Recalculate on 20000 bars (Debug build, 300-bar slice vs full history): Frechet 10 ms vs
            // 2.3 s, Pearson 0.16 ms vs 17.6 ms, the other projection tools 0.1-1.6 ms vs 2.8-4.5 ms
            // (Kalman 0.07 ms vs 0.26 ms). Consequence: a Heikin-Ashi price source recurses from the
            // slice start while dragging (the seed difference halves per bar) and from candle 0 on release.
            if (isScreenSpaceDrag) return true;
            if (DraggedObject is RangeSplineObject rangeSplineDragged)
            {
                rangeSplineDragged.Recalculate(snapshot.Candles);
            }
            else if (DraggedObject is RegressionTrendObject regressionDragged)
            {
                regressionDragged.Recalculate(snapshot.Candles);
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaAnomalyHighlightObject ssaAnomalyDragged)
            {
                ssaAnomalyDragged.Recalculate(snapshot.Candles);
            }
            else if (DraggedObject is not AnchoredVwapObject &&
                     DraggedObject is not FixedRangeVolumeProfileObject &&
                     DraggedObject is not TimeAtPriceObject &&
                     DraggedObject is not DistributionRangeObject &&
                     DraggedObject is not IRangeAnalysisDrawing &&
                     DeferredComputationRecalculator.TryRecalculate(DraggedObject, snapshot.Candles, _candleDataCache))
            {
            }

            if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.DtwProjectionObject dtw)
            {
                dtw.ProjectedPath?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.KalmanFilterProjectionObject kalman)
            {
                kalman.ProjectedPath?.Clear();
                kalman.UpperBandPath?.Clear();
                kalman.LowerBandPath?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.ClothoidCurveProjectionObject clothoid)
            {
                clothoid.ProjectedPath?.Clear();
                clothoid.UpperBandPath?.Clear();
                clothoid.LowerBandPath?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.ArimaProjectionObject arima)
            {
                arima.ProjectedPath?.Clear();
                arima.UpperBandPath?.Clear();
                arima.LowerBandPath?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.FftProjectionObject fftObj)
            {
                fftObj.ProjectedPath?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.HmmProjectionObject hmmObj)
            {
                hmmObj.ProjectedPath?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.PearsonProjectionObject pearsonObj)
            {
                pearsonObj.ProjectedPath?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.FrechetProjectionObject frechetObj)
            {
                frechetObj.ProjectedPath?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaProjectionObject ssaObj)
            {
                ssaObj.ProjectedPath?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.AutoTimeCycleObject autoCycleObj)
            {
                autoCycleObj.ProjectedBarIndices?.Clear();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaMultiComponentObject ssaMultiObj)
            {
                ssaMultiObj.ClearPaths();
            }
            else if (DraggedObject is StockAnalyzer.Avalonia.Drawing.Objects.SsaSupportResistanceObject ssaSnrObj)
            {
                ssaSnrObj.InvalidateCache();
            }

            return true;
        }
        else
        {
            // Object Dragging (Move).
            // LastDragPoint is the mouse position at the START of this drag gesture
            // (set once in HandlePointerTool and intentionally never updated per-frame
            // here, mirroring how handle drags already treat it). Every frame recomputes
            // the total displacement since that anchor rather than accumulating
            // per-frame deltas, so a Smart Guide correction applied in one frame can
            // never permanently detach the object from the cursor once it is no longer
            // near a snap target.
            var anchorScreen = LastDragPoint;
            var anchorChartRel = new global::Avalonia.Point(anchorScreen.X - chartMarginHorizontal, anchorScreen.Y - chartMarginTop);
            var currChartRel = new global::Avalonia.Point(mousePos.X - chartMarginHorizontal, mousePos.Y - chartMarginTop);

            double deltaScreenX = currChartRel.X - anchorChartRel.X;
            double deltaScreenY = currChartRel.Y - anchorChartRel.Y;

            var anchorPoints = _moveDragAnchorPoints ?? dragged.Points;

            if (isSmartGuidesActive && _activeObjectManager != null && activeMoveMode == DrawingMoveAxisMode.XY)
            {
                // Bounding box of the object's position AT DRAG START (never includes a
                // previously-applied correction), shifted by the total mouse
                // displacement since the anchor.
                double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
                if (dragged is LongShortPositionObject ls && anchorPoints.Count >= 3)
                {
                    var ep = transform.ChartToScreen(anchorPoints[0]);
                    var sp = transform.ChartToScreen(anchorPoints[1]);
                    var tp = transform.ChartToScreen(anchorPoints[2]);
                    minX = ep.X;
                    maxX = ep.X + ls.BoxWidth;
                    minY = Math.Min(ep.Y, Math.Min(sp.Y, tp.Y));
                    maxY = Math.Max(ep.Y, Math.Max(sp.Y, tp.Y));
                }
                else
                {
                    int pointCount = dragged is ElliottWaveObject ew
                        ? Math.Min(anchorPoints.Count, ew.ActivePointCount)
                        : anchorPoints.Count;
                    for (int p = 0; p < pointCount; p++)
                    {
                        var sp = transform.ChartToScreen(anchorPoints[p]);
                        if (double.IsNaN(sp.X) || double.IsInfinity(sp.X) || double.IsNaN(sp.Y) || double.IsInfinity(sp.Y)) continue;
                        if (sp.X < minX) minX = sp.X;
                        if (sp.X > maxX) maxX = sp.X;
                        if (sp.Y < minY) minY = sp.Y;
                        if (sp.Y > maxY) maxY = sp.Y;
                    }
                }

                if (minX != double.MaxValue)
                {
                    var proposedBounds = new global::Avalonia.Rect(minX + deltaScreenX, minY + deltaScreenY, Math.Max(0.0, maxX - minX), Math.Max(0.0, maxY - minY));
                    var snapRes = _smartGuideService.SnapObjectMove(
                        dragged,
                        proposedBounds,
                        _linkedSmartGuideTargets ?? _activeObjectManager.Objects,
                        transform,
                        chartArea,
                        snapDistance,
                        _activeSmartGuideLines);

                    deltaScreenX += snapRes.CorrectionX;
                    deltaScreenY += snapRes.CorrectionY;
                }
                else
                {
                    _activeSmartGuideLines.Clear();
                }
            }
            else
            {
                _activeSmartGuideLines.Clear();
            }

            var anchorChart = transform.ScreenToChart(anchorChartRel);
            var targetChart = transform.ScreenToChart(new global::Avalonia.Point(anchorChartRel.X + deltaScreenX, anchorChartRel.Y + deltaScreenY));

            var totalTimeDelta = targetChart.Time - anchorChart.Time;
            var totalPriceDelta = targetChart.Price - anchorChart.Price;

            if (activeMoveMode == DrawingMoveAxisMode.X)
            {
                totalPriceDelta = 0m;
            }
            else if (activeMoveMode == DrawingMoveAxisMode.Y)
            {
                totalTimeDelta = TimeSpan.Zero;
            }

            bool draggedMovedByBars = false;
            if (!isScreenSpaceDrag && BarLockedTranslation.IsBarLocked(dragged) && fullHistoryCandles != null && fullHistoryCandles.Count > 0 && _moveDragAnchorPoints != null && _moveDragAnchorPoints.Count >= 2)
            {
                draggedMovedByBars = true;
                dragged.Points[0] = _moveDragAnchorPoints[0];
                dragged.Points[1] = _moveDragAnchorPoints[1];
                BarLockedTranslation.TryTranslate(dragged, anchorChart.Time, targetChart.Time, fullHistoryCandles);
                _moveDragAppliedTimeDelta = totalTimeDelta;
                _moveDragAppliedPriceDelta = 0m;
            }
            else
            {
                // Translate() is a relative shift (some overrides, e.g. RangeSplineObject,
                // invalidate caches as a side effect that must run on every call), so apply
                // only the incremental step beyond what this drag has already applied.
                var stepTimeDelta = totalTimeDelta - _moveDragAppliedTimeDelta;
                var stepPriceDelta = totalPriceDelta - _moveDragAppliedPriceDelta;
                dragged.Translate(stepTimeDelta, stepPriceDelta);
                _moveDragAppliedTimeDelta = totalTimeDelta;
                _moveDragAppliedPriceDelta = totalPriceDelta;
            }

            if (_linkedMoveMembers != null)
            {
                ApplyLinkedMoveStep(draggedMovedByBars, totalTimeDelta, totalPriceDelta, anchorChart.Time, targetChart.Time, fullHistoryCandles, snapshot);
            }

            if (_multiSelectMoveMembers != null)
            {
                ApplyMultiSelectMoveStep(totalTimeDelta, totalPriceDelta);
            }

            DrawingRecalculation.AfterMoveFrame(dragged, snapshot.Candles);

            // GeometricPatternObject / Harmonic pattern recalculation is deferred to
            // HandlePointerReleased (see comment there); per-frame LINQ + pattern
            // re-detection here caused drag stutter.

            return true;
        }
    }

    /// <summary>
    /// Computes the screen-space positions of a LongShortPositionObject's 3 handles,
    /// matching how they are drawn in LongShortPositionObject.Render(): Entry at the
    /// box's left edge, Stop/Target at the (BoxWidth-derived) right edge.
    /// </summary>
    internal static global::Avalonia.Point[] GetLongShortPositionHandles(
        LongShortPositionObject ls,
        ICoordinateTransform transform)
    {
        var entryScreen = transform.ChartToScreen(ls.Points[0]);
        var stopScreen = transform.ChartToScreen(ls.Points[1]);
        var targetScreen = transform.ChartToScreen(ls.Points[2]);
        double rightX = entryScreen.X + ls.BoxWidth;

        return new[]
        {
            new global::Avalonia.Point(entryScreen.X, entryScreen.Y), // 0: Entry (left edge)
            new global::Avalonia.Point(rightX, stopScreen.Y),         // 1: Stop (right edge)
            new global::Avalonia.Point(rightX, targetScreen.Y)        // 2: Target (right edge)
        };
    }

    /// <summary>
    /// Resolves an EllipseObject's current screen-space center, rotation angle, and local
    /// (unrotated) bounding rect from Points[0]/[1] — the same computation EllipseObject's own
    /// Render/HitTest use internally, duplicated here (rather than exposed publicly) since it is only
    /// ever needed for the drag-handle math below, mirroring GetLongShortPositionHandles's role for
    /// LongShortPositionObject.
    /// </summary>
    private static (SKPoint center, float rotationAngle, SKRect localRect) ComputeEllipseLocalFrame(EllipseObject ellipseObj, ICoordinateTransform transform)
    {
        var centerScreen = transform.ChartToScreen(ellipseObj.Points[0]);
        var cornerScreen = transform.ChartToScreen(ellipseObj.Points[1]);
        var centerPoint = new SKPoint((float)centerScreen.X, (float)centerScreen.Y);
        var cornerPoint = new SKPoint((float)cornerScreen.X, (float)cornerScreen.Y);

        SKPoint? referenceCornerScreen = null;
        if (ellipseObj.DynamicAspectRatioByDistance && ellipseObj.DynamicAspectRatioReferenceCorner is { } referenceCorner)
        {
            var refScreen = transform.ChartToScreen(referenceCorner);
            referenceCornerScreen = new SKPoint((float)refScreen.X, (float)refScreen.Y);
        }

        SKPoint? activationCornerScreen = null;
        if (ellipseObj.EllipticityActivationCorner is { } activationCorner)
        {
            var actScreen = transform.ChartToScreen(activationCorner);
            activationCornerScreen = new SKPoint((float)actScreen.X, (float)actScreen.Y);
        }

        float rotationAngle = EllipseArcGeometry.ComputeRotationAngle(centerPoint, cornerPoint);
        EllipseArcGeometry.ComputeRotatedSemiAxes(centerPoint, cornerPoint, ellipseObj.IsCircular, ellipseObj.AspectRatio, referenceCornerScreen, activationCornerScreen, out float rx, out float ry);
        var localRect = new SKRect(centerPoint.X - rx, centerPoint.Y - ry, centerPoint.X + rx, centerPoint.Y + ry);

        return (centerPoint, rotationAngle, localRect);
    }

    /// <summary>
    /// Computes the new BoxWidth for a LongShortPositionObject while dragging its
    /// Stop/Target handle (drawn at the box's right edge). Width is a fixed pixel
    /// quantity (independent of the time axis/zoom), so it is derived directly from
    /// the horizontal screen-space distance between the current pointer position and
    /// Entry's screen position, clamped to a minimum so the right edge cannot cross
    /// back past Entry (which would invert the box).
    /// </summary>
    internal static double ComputeLongShortBoxWidth(
        LongShortPositionObject ls,
        global::Avalonia.Point chartRelativePos,
        ICoordinateTransform transform)
    {
        var entryScreen = transform.ChartToScreen(ls.Points[0]);
        double newWidth = chartRelativePos.X - entryScreen.X;
        return Math.Max(ChartConstants.LongShortMinBoxWidth, newWidth);
    }

    /// <summary>
    /// Handles the Pointer Moved event.
    /// Updates drawing tools, handles panning, and manages object interaction.
    /// </summary>
    public bool HandlePointerMoved(
        global::Avalonia.Point point,
        global::Avalonia.Point chartPosition,
        ChartViewModel? viewModel,
        ICoordinateTransform transform,
        ChartDataSnapshot snapshot,
        global::Avalonia.Rect bounds,
        double chartMarginHorizontal,
        double chartMarginTop,
        out bool needsUpdate,
        KeyModifiers modifiers = KeyModifiers.None,
        int activePanelIndex = -1)
    {
        _activePanelIndex = activePanelIndex;
        _lastCoordinateTransform = transform;
        _lastChartPosition = chartPosition;
        needsUpdate = false;
        if (viewModel == null) return false;
        _activeObjectManager = viewModel.ObjectManager;
        MoveAxisMode = viewModel.MoveAxisMode;
        ArmOrResetSelectionIdleTimer(viewModel.ObjectManager);

        // Ruler Update
        if (IsDrawingRuler)
        {
            RulerRenderer.EndPoint = point;
            needsUpdate = true;
            return true;
        }

        // Rubber-Band Selection Update
        if (IsRubberBandSelecting)
        {
            RubberBandCurrentPoint = chartPosition;
            needsUpdate = true;
            return true;
        }

        // Eraser Drag Logic
        if (IsEraserActive && viewModel.CurrentTool == DrawingTool.Eraser)
        {
            if (HandleEraserInternal(chartPosition, viewModel, transform))
            {
                needsUpdate = true;
                return true;
            }
        }

        // Drawing New Shape Update
        if (IsDrawingNewShape && CurrentDrawingObject != null)
        {
            var newShapeTransform = (ScreenSpaceCoordinateConverter.IsEffectiveScreenSpace(CurrentDrawingObject, viewModel.LayerService) || IsTargetLayerScreenSpace(viewModel))
                ? GetScreenSpaceTransform(transform)
                : transform;
            if (UpdateNewShape(chartPosition, snapshot.Candles, newShapeTransform, chartMarginTop, chartMarginHorizontal))
            {
                needsUpdate = true;
                return true;
            }
        }

        // Dragging Existing Object
        if (DraggedObject != null)
        {
            if (HandleObjectDrag(point, snapshot, transform, chartMarginTop, chartMarginHorizontal, bounds, modifiers, viewModel.Candles, viewModel.LayerService))
            {
                needsUpdate = true;
                return true;
            }
        }

        // Panning Logic (if capturing mouse)
        if (IsDragging)
        {
            return false; // State managed, but actual pan application is in Control
        }

        // Harmonic Pattern / Elliott Wave label hover detection (idle state)
        foreach (var source in viewModel.ObjectManager.Objects)
        {
            var obj = PinnedDrawingProjection.Resolve(source);
            if (obj is HarmonicPatternObject hObj)
            {
                int hitIndex = hObj.HitTestLabel(chartPosition, transform);
                if (hitIndex != hObj.HoveredResultIndex)
                {
                    hObj.HoveredResultIndex = hitIndex;
                    needsUpdate = true;
                }
            }
            else if (obj is AutoElliottWaveObject ewObj)
            {
                int hitIndex = ewObj.HitTestLabel(chartPosition, transform);
                if (hitIndex != ewObj.HoveredResultIndex)
                {
                    ewObj.HoveredResultIndex = hitIndex;
                    needsUpdate = true;
                }
            }
        }

        // Information Object hover data update (Data tab parity)
        var infoObj = viewModel.ObjectManager.InformationObject;
        if (infoObj != null && infoObj.IsVisible)
        {
            var chartPoint = transform.ScreenToChart(chartPosition);
            if (infoObj.Snapshot == null || chartPoint.Time != _lastInfoHoverTime)
            {
                var newSnapshot = ChartInformationDataProvider.Extract(viewModel, chartPoint.Time, chartPoint.Price);
                if (newSnapshot != null)
                {
                    infoObj.Snapshot = newSnapshot;
                    _lastInfoHoverTime = chartPoint.Time;
                    needsUpdate = true;
                }
            }
        }

        LastDragPoint = point;
        return needsUpdate;
    }

    /// <summary>
    /// Handles the Double Tap event.
    /// Opens settings for the object under the cursor or finishes a polyline.
    /// </summary>
    public bool HandleDoubleTap(
        global::Avalonia.Point point,
        global::Avalonia.Point chartPosition,
        ChartViewModel? viewModel,
        ICoordinateTransform transform,
        ChartDataSnapshot snapshot,
        KeyModifiers modifiers = KeyModifiers.None,
        int activePanelIndex = -1)
    {
        _activePanelIndex = activePanelIndex;
        if (viewModel == null) return false;

        // Shift/Ctrl are reserved for delete/cancel semantics (see HandlePointerPressed).
        // Avalonia's double-tap gesture recognition is based purely on click position/timing
        // and ignores modifier keys, so a Shift+Click landing within the double-tap window of
        // a prior click on the same object can still raise DoubleTapped. In that case this must
        // NOT open the settings/edit dialog, or a delete attempt appears to silently "fail" and
        // pop up the editor instead.
        if (modifiers.HasFlag(KeyModifiers.Shift) || modifiers.HasFlag(KeyModifiers.Control))
        {
            return false;
        }

        // Finish variable-point tools (Polyline, CurveLineText, ClothoidArrow, ElliottWave, etc.) on double tap
        if (IsDrawingNewShape)
        {
            if (viewModel.ObjectManager != null)
            {
                if (_activeBehavior?.RequiredSteps == 0 && CurrentDrawingObject != null)
                {
                    CommitOrCancelVariableShape(viewModel.ObjectManager, viewModel.LayerService, viewModel.DrawingEditCoordinator, dropTrailingPreview: false);
                }
                else
                {
                    FinishDrawing(viewModel.ObjectManager, viewModel.LayerService, viewModel.DrawingEditCoordinator);
                }
                if (ShouldReturnToPointerAfterFinish())
                {
                    viewModel.CurrentTool = DrawingTool.Pointer;
                }
                return true;
            }
        }
        else
        {


            // Show Settings Dialog for Drawing Objects
            var hitObject = GetObjectAt(chartPosition, transform, viewModel);
            if (hitObject != null && viewModel.DialogService != null)
            {
                var layer = viewModel.LayerService.GetLayerForObject(hitObject.Id);
                if (layer == null || !layer.Value.IsEditLocked)
                {
                    HandleEditObject(hitObject, viewModel, transform);
                    return true;
                }
                return true;
            }

            // Fallback: Check if we double-clicked a handle on the currently selected object
            var selectedObject = viewModel.ObjectManager.SelectedObject;
            if (selectedObject != null && viewModel.DialogService != null)
            {
                if ((selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.HarmonicPatternObject || selectedObject is StockAnalyzer.Avalonia.Drawing.Objects.AutoElliottWaveObject) && selectedObject.Points.Count >= 2)
                {
                    var p1 = transform.ChartToScreen(selectedObject.Points[0]);
                    var p2 = transform.ChartToScreen(selectedObject.Points[1]);
                    var handles = new global::Avalonia.Point[] {
                         new global::Avalonia.Point(p1.X, p1.Y), new global::Avalonia.Point(p2.X, p1.Y),
                         new global::Avalonia.Point(p2.X, p2.Y), new global::Avalonia.Point(p1.X, p2.Y)
                     };
                    foreach (var h in handles)
                    {
                        if (Math.Abs(h.X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx && Math.Abs(h.Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                        {
                            HandleEditObject(selectedObject, viewModel, transform);
                            return true;
                        }
                    }
                }
                else
                {
                    foreach (var pt in selectedObject.Points)
                    {
                        var handleScreenPoint = transform.ChartToScreen(pt);
                        if (Math.Abs(handleScreenPoint.X - chartPosition.X) <= ChartConstants.HandleClickToleranceScreenPx && Math.Abs(handleScreenPoint.Y - chartPosition.Y) <= ChartConstants.HandleClickToleranceScreenPx)
                        {
                            HandleEditObject(selectedObject, viewModel, transform);
                            return true;
                        }
                    }
                }
            }
        }
        return false;
    }




    /// <summary>
    /// Updates the current drawing object with the new mouse position.
    /// </summary>
    public bool UpdateNewShape(
        global::Avalonia.Point chartPosition,
        IReadOnlyList<CoreCandleData> candles,
        ICoordinateTransform transform,
        double chartMarginTop,
        double chartMarginHorizontal)
    {
        var chartRelativePos = chartPosition;
        if (CurrentDrawingObject == null) return false;

        // Apply Magnet Snap for new shapes (skipped inside an indicator sub-panel).
        var chartPoint = ResolveDrawingChartPoint(chartRelativePos, candles, transform, bypassSnap: false);

        // Delegate to active behavior if available (New Architecture)
        if (_activeBehavior != null)
        {
            bool viewport = transform is ScreenSpaceCoordinateTransform;
            _activeBehavior.UpdatePoint(CurrentDrawingObject, DrawingStep, chartPoint, viewport ? null : candles);

            // Handled by the SSoT recalculator for every object type it knows (RegressionTrend / RangeSpline / FixedRangeVolumeProfile /
            // Harmonic / AutoElliottWave / GeometricPattern ...). The result is not needed here: the new shape was updated either way.
            // The range-analysis tools (IRangeAnalysisDrawing) calculate once the placement has finished (OnDrawingFinished): their kernels are too heavy for every pointer move.
            if (transform is not ScreenSpaceCoordinateTransform && CurrentDrawingObject is not IRangeAnalysisDrawing)
            {
                DeferredComputationRecalculator.TryRecalculate(CurrentDrawingObject, candles, _candleDataCache);
            }

            return true;
        }

        // Fallback Logic (Legacy - Update Last Point)
        if (CurrentDrawingObject.Points.Count > 0)
        {
            // Update the last point
            CurrentDrawingObject.Points[CurrentDrawingObject.Points.Count - 1] = chartPoint;

            // Recalculate if needed
            if (transform is ScreenSpaceCoordinateTransform) return true;
            if (CurrentDrawingObject is RegressionTrendObject reg)
            {
                reg.Recalculate(candles);
            }
            else if (CurrentDrawingObject is RangeSplineObject rangeSpline)
            {
                rangeSpline.Recalculate(candles);
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Resets the snap marker state.
    /// Should be called when data is reloaded or the chart context changes significantly.
    /// </summary>
    public void ResetSnapState()
    {
        _candleDataCache.Invalidate();
        LastSnapChartPoint = null;
    }



    /// <summary>
    /// Starts a new drawing operation or advances a multi-step drawing.
    /// Uses IDrawingToolBehavior dispatch for tool-specific logic.
    /// </summary>
    /// <param name="tool">The drawing tool to use.</param>
    /// <param name="chartPoint">The chart coordinates of the click.</param>
    /// <param name="objectManager">The object manager to add objects to.</param>
    /// <param name="candles">Candle data needed for pattern extraction (e.g. BarPattern).</param>
    /// <param name="lastDrawingTool">The last used tool (for Shift modifier support).</param>
    /// <param name="isShiftCheck">Whether Shift key is pressed (for Polyline finish).</param>
    /// <returns>True if the event was handled.</returns>
    public bool StartNewShape(
        DrawingTool tool,
        ChartPoint chartPoint,
        ChartObjectManager? objectManager,
        IEnumerable<CoreCandleData>? candles = null,
        DrawingTool? lastDrawingTool = null,
        bool isShiftCheck = false,
        ChartViewModel? viewModel = null)
    {
        if (objectManager == null) return false;

        // F09: Active Layer State Validation for New Drawings
        if (!IsDrawingNewShape && viewModel != null)
        {
            StockAnalyzer.Core.Models.Drawing.PanelKey panelKey;
            if (_activePanelIndex == -1)
            {
                panelKey = StockAnalyzer.Core.Models.Drawing.PanelKey.Main;
            }
            else
            {
                panelKey = StockAnalyzer.Avalonia.Drawing.DrawingPanelResolver.TryResolvePanelKey(_activePanelIndex, viewModel.Indicators, viewModel.IsSubWindowVisible)
                    ?? StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(_activePanelIndex);
            }

            var activeLayerId = viewModel.LayerService.GetActiveLayerId(panelKey);
            var activeLayer = activeLayerId.HasValue ? viewModel.LayerService.GetLayer(activeLayerId.Value) : null;
            if (activeLayer == null)
            {
                activeLayer = viewModel.LayerService.EnsureDefaultLayer(panelKey);
            }

            if (!activeLayer.Value.IsVisible || activeLayer.Value.IsEditLocked)
            {
                // Active layer is hidden or locked: reject drawing creation immediately
                return false;
            }

            _currentDrawingPanel = panelKey;
            _currentDrawingLayerId = activeLayer.Value.LayerId;
        }

        // Look up the behavior for this tool
        var behavior = DrawingToolBehaviorRegistry.GetBehavior(tool);
        if (behavior == null) return false;

        // Behaviors must not slice real history using viewport ticks. BarPattern converts its
        // capture endpoints separately, before recording the relative candle offsets.
        if (tool != DrawingTool.BarPattern && viewModel != null &&
            (IsTargetLayerScreenSpace(viewModel) || (IsDrawingNewShape ? CurrentDrawingObject?.IsPinnedToChart
                : _presetService.GetOrCreatePresetObject(tool)?.IsPinnedToChart) == true))
            candles = null;

        // --- Variable-point tools (Polyline/ElliottWave/NurbsTrendCurve/CurveLineText/ClothoidArrow): add points dynamically ---
        if (behavior.RequiredSteps == 0 && IsDrawingNewShape)
        {
            if (CurrentDrawingObject is PolylineObject existingPoly)
            {
                existingPoly.AddPoint(chartPoint);
                return true;
            }
            if (CurrentDrawingObject is NurbsTrendCurveObject existingNurbs)
            {
                existingNurbs.AddPoint(chartPoint);
                return true;
            }
            if (CurrentDrawingObject is CurveLineTextObject existingCurveText)
            {
                existingCurveText.AddPoint(chartPoint);
                return true;
            }
            if (CurrentDrawingObject is ClothoidArrowObject existingArrow)
            {
                existingArrow.AddPoint(chartPoint);
                return true;
            }
            if (CurrentDrawingObject is InterpolationCurveObjectBase existingCurve)
            {
                existingCurve.AddPoint(chartPoint);

                // The new anchor changes the signature of the curve: calculate it now, not at the next pointer move, so the curve never falls back to the straight polyline for a frame.
                if (viewModel?.Candles is { Count: > 0 } curveCandles)
                {
                    DeferredComputationRecalculator.TryRecalculate(existingCurve, curveCandles, _candleDataCache);
                }

                return true;
            }
            if (CurrentDrawingObject is ElliottWaveObject existingElliott && behavior is ElliottWaveBehavior ewBehavior)
            {
                if (ewBehavior.TryAdvanceClick(existingElliott, chartPoint))
                {
                    CommitOrCancelVariableShape(objectManager, viewModel?.LayerService, viewModel?.DrawingEditCoordinator, dropTrailingPreview: false);
                    if (viewModel != null && ShouldReturnToPointerAfterFinish())
                    {
                        viewModel.CurrentTool = DrawingTool.Pointer;
                    }
                }
                return true;
            }
        }

        // --- BarPattern: special multi-step with data extraction ---
        if (tool == DrawingTool.BarPattern)
        {
            return HandleBarPatternStep(behavior, chartPoint, objectManager, candles, viewModel?.LayerService, viewModel?.DrawingEditCoordinator, viewModel);
        }

        // --- Click-to-place tools (1 step): create and immediately finish ---
        if (behavior.RequiredSteps == 1)
        {
            bool pinned = viewModel != null && (IsTargetLayerScreenSpace(viewModel) ||
                _presetService.GetOrCreatePresetObject(tool)?.IsPinnedToChart == true);
            var panelTransform = pinned ? viewModel?.ResolvePanelTransform(_activePanelIndex) : null;
            bool marketPlacement = pinned && tool is DrawingTool.LongPosition or DrawingTool.ShortPosition;
            if (marketPlacement && panelTransform == null) return false;
            var initial = marketPlacement
                ? panelTransform!.ScreenToChart(GetScreenSpaceTransform(panelTransform).ChartToScreen(chartPoint))
                : chartPoint;
            var obj = behavior.CreateObject(initial, candles);
            _presetService.ApplyPresetToNewObject(tool, obj);
            if (marketPlacement && !ScreenSpaceCoordinateConverter.TryConvertPoints(obj, panelTransform, true))
            {
                objectManager.RetireDetachedObject(obj);
                return false;
            }
            if (pinned) DrawingPinPolicy.SetDomain(obj, true);
            if (obj is StockAnalyzer.Avalonia.Drawing.StepBadgeObject badge)
            {
                badge.StepNumber = ActiveStepIndex;
                ActiveStepIndex = Math.Clamp(ActiveStepIndex + 1, 1, 999);
            }

            // Enforce single instance for macro tools like Geometric Pattern
            if (behavior is StockAnalyzer.Avalonia.Drawing.Behaviors.GeometricPatternBehavior)
            {
                var existing = objectManager.Objects
                    .Where(o => o is StockAnalyzer.Avalonia.Drawing.Objects.GeometricPatternObject)
                    .ToList();

                if (viewModel?.DrawingEditCoordinator != null)
                {
                    var panel = _activePanelIndex == -1 ? StockAnalyzer.Core.Models.Drawing.PanelKey.Main : StockAnalyzer.Core.Models.Drawing.PanelKey.OverlayGroup(_activePanelIndex);
                    var layerId = viewModel.LayerService?.GetActiveLayerId(panel);

                    var result = viewModel.DrawingEditCoordinator.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Add, () =>
                    {
                        foreach (var oldObj in existing)
                        {
                            objectManager.RemoveObject(oldObj.Id);
                            viewModel?.LayerService?.RemoveObjectFromLayer(oldObj.Id);
                        }
                        objectManager.AddObject(obj);
                        if (viewModel?.LayerService != null)
                        {
                            viewModel.LayerService.AddObjectToLayer(obj.Id, panel, layerId);
                        }
                        objectManager.SelectObject(obj.Id);
                    });

                    if (result.IsSuccess)
                    {
                        OnDrawingFinished?.Invoke(obj);
                    }
                    return true;
                }
                else
                {
                    foreach (var oldObj in existing)
                    {
                        objectManager.RemoveObject(oldObj.Id);
                        viewModel?.LayerService?.RemoveObjectFromLayer(oldObj.Id);
                    }
                }
            }

            StartDrawingInternal(obj, behavior);
            FinishDrawing(objectManager, viewModel?.LayerService, viewModel?.DrawingEditCoordinator);
            return true;
        }

        // --- Multi-step tools (3+ steps): advance through steps ---
        if (behavior.RequiredSteps >= 3)
        {
            if (!IsDrawingNewShape)
            {
                var obj = behavior.CreateObject(chartPoint, candles);
                _presetService.ApplyPresetToNewObject(tool, obj);
                StartDrawingInternal(obj, behavior);
                DrawingStep = 1;
            }
            else
            {
                AdvanceDrawingStep();
                if (DrawingStep > behavior.RequiredSteps - 1)
                {
                    FinishDrawing(objectManager, viewModel?.LayerService, viewModel?.DrawingEditCoordinator);
                }
            }
            return true;
        }

        // --- 2-step tools (DragToDraw or TwoClick) ---
        if (!IsDrawingNewShape)
        {
            var obj = behavior.CreateObject(chartPoint, candles);
            _presetService.ApplyPresetToNewObject(tool, obj);
            StartDrawingInternal(obj, behavior);
            if (!behavior.FinishesOnRelease)
            {
                DrawingStep = 1; // P1 is moving, wait for next click to finish
            }
        }
        else
        {
            if (!behavior.FinishesOnRelease && DrawingStep == 1)
            {
                // Capture a pinned ghost feed once. A later viewport change only moves its origin.
                if (CurrentDrawingObject is GhostFeedObject ghost && viewModel != null &&
                    IsCurrentDrawingEffectiveScreenSpace(viewModel, ghost))
                {
                    var panel = viewModel.ResolvePanelTransform(ghost.PanelIndex);
                    if (panel == null || ghost.Points.Count < 2 || viewModel.Candles == null) return false;
                    var viewport = GetScreenSpaceTransform(panel);
                    var start = panel.ScreenToChart(viewport.ChartToScreen(ghost.Points[0]));
                    var end = panel.ScreenToChart(viewport.ChartToScreen(chartPoint));
                    var capture = new GhostFeedObject(start, end);
                    capture.UpdateEndPoint(end, viewModel.Candles);
                    if (capture.Candles.Count == 0) return false;
                    ghost.Candles = capture.Candles;
                    ghost.Points[1] = chartPoint;
                }
                // Second click for TwoClickBehavior
                FinishDrawing(objectManager, viewModel?.LayerService, viewModel?.DrawingEditCoordinator);
            }
            else if (behavior.FinishesOnRelease)
            {
                // This shouldn't be reached on click for DragToDraw (it finishes on release),
                // but if it is, finish it.
                FinishDrawing(objectManager, viewModel?.LayerService, viewModel?.DrawingEditCoordinator);
            }
        }
        return true;
    }

    /// <summary>
    /// Handles the special multi-step BarPattern tool.
    /// Step 1: Set range start. Step 2: Extract candle data. Step 3: Place anchor.
    /// </summary>
    private bool HandleBarPatternStep(
        IDrawingToolBehavior behavior,
        ChartPoint chartPoint,
        ChartObjectManager objectManager,
        IEnumerable<CoreCandleData>? candles,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? layerService = null,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? coordinator = null,
        ChartViewModel? owner = null)
    {
        if (!IsDrawingNewShape)
        {
            var obj = behavior.CreateObject(chartPoint, candles);
            _presetService.ApplyPresetToNewObject(DrawingTool.BarPattern, obj);
            StartDrawingInternal(obj, behavior);
            DrawingStep = 1;
        }
        else if (DrawingStep == 1)
        {
            // Step 1 -> 2: P2 Confirmed. Extract Data.
            if (candles != null)
            {
                var barPattern = CurrentDrawingObject as BarPatternObject;
                if (barPattern != null && barPattern.Points.Count > 1)
                {
                    DateTime t1 = barPattern.Points[0].Time;
                    DateTime t2 = chartPoint.Time;
                    if (owner != null && IsCurrentDrawingEffectiveScreenSpace(owner, barPattern))
                    {
                        var panel = owner.ResolvePanelTransform(barPattern.PanelIndex);
                        if (panel == null || panel.CanvasWidth <= 0 || panel.CanvasHeight <= 0) return false;
                        var screen = GetScreenSpaceTransform(panel);
                        t1 = panel.ScreenToChart(screen.ChartToScreen(barPattern.Points[0])).Time;
                        t2 = panel.ScreenToChart(screen.ChartToScreen(chartPoint)).Time;
                    }
                    if (t1 > t2) (t1, t2) = (t2, t1);

                    var source = candles
                        .Where(c => c.Timestamp >= t1 && c.Timestamp <= t2)
                        .OrderBy(c => c.Timestamp)
                        .ToList();

                    barPattern.Initialize(source);

                    barPattern.Points.Clear();
                    barPattern.Points.Add(chartPoint); // Anchor
                    AdvanceDrawingStep(); // To Step 2
                }
            }
        }
        else if (DrawingStep == 2)
        {
            // Step 2 -> Finish: P3 Confirmed.
            if (CurrentDrawingObject != null && CurrentDrawingObject.Points.Count > 0)
                CurrentDrawingObject.Points[0] = chartPoint;
            FinishDrawing(objectManager, layerService, coordinator);
        }
        return true;
    }

    /// <summary>
    /// Starts a new drawing operation (Internal helper).
    /// </summary>
    private void StartDrawingInternal(IChartObject drawingObject, IDrawingToolBehavior behavior)
    {
        drawingObject.PanelIndex = _activePanelIndex;
        _candleDataCache.Invalidate();
        CurrentDrawingObject = drawingObject;
        IsDrawingNewShape = true;
        DrawingStep = 0;
        _activeBehavior = behavior;
    }

    /// <summary>
    /// Advances to the next step in a multi-step drawing tool.
    /// </summary>
    public void AdvanceDrawingStep()
    {
        DrawingStep++;
    }

    /// <summary>
    /// Finishes the current drawing operation and registers the object.
    /// </summary>
    public void FinishDrawing(
        ChartObjectManager objectManager,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? layerService = null,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? coordinator = null)
    {
        if (CurrentDrawingObject != null)
        {
            var obj = CurrentDrawingObject;
            var panel = _currentDrawingPanel;
            var layerId = _currentDrawingLayerId;
            if (layerId.HasValue && layerService?.GetLayer(layerId.Value)?.IsScreenSpace == true)
                DrawingPinPolicy.SetDomain(obj, true);
            if (DrawingPlacementPolicy.IsMainVisibleStartEnabled(obj))
            {
                bool isEffectiveScreen = obj.IsPinnedToChart || (layerId.HasValue && layerService?.GetLayer(layerId.Value)?.IsScreenSpace == true);
                if (!DrawingPlacementPolicy.TryActivate(
                    obj,
                    RangeSnapCandlesProvider?.Invoke(),
                    isEffectiveScreenSpace: isEffectiveScreen,
                    context: null,
                    transform: null,
                    out _))
                {
                    DrawingPlacementPolicy.DisableMainVisibleStart(obj);
                }
            }

            if (coordinator != null)
            {
                var result = coordinator.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Add, () =>
                {
                    // End-point snap of a fixed-period range drawing, inside the transaction and before the object is added: undo removes the object, redo restores the snapped one.
                    DrawingRecalculation.SnapRangeAfterEdit(obj, RangeSnapCandlesProvider?.Invoke(), StockAnalyzer.Core.Drawing.RangeSnapKind.Placement);
                    objectManager.AddObject(obj);
                    if (layerService != null && panel.HasValue)
                    {
                        layerService.AddObjectToLayer(obj.Id, panel.Value, layerId);
                    }
                    objectManager.SelectObject(obj.Id);
                });

                if (result.IsSuccess)
                {
                    OnDrawingFinished?.Invoke(obj);
                }
            }
            else
            {
                DrawingRecalculation.SnapRangeAfterEdit(obj, RangeSnapCandlesProvider?.Invoke(), StockAnalyzer.Core.Drawing.RangeSnapKind.Placement);
                objectManager.AddObject(obj);
                if (layerService != null && panel.HasValue)
                {
                    layerService.AddObjectToLayer(obj.Id, panel.Value, layerId);
                }
                objectManager.SelectObject(obj.Id);
                OnDrawingFinished?.Invoke(obj);
            }
        }

        _candleDataCache.Invalidate();
        CurrentDrawingObject = null;
        IsDrawingNewShape = false;
        DrawingStep = 0;
        LastSnapChartPoint = null;
        _activeBehavior = null;
        _currentDrawingPanel = null;
        _currentDrawingLayerId = null;
    }

    /// <summary>
    /// Handles a cancellation request (e.g., Ctrl key press).
    /// For variable-step tools (RequiredSteps == 0), this finishes the shape if valid.
    /// For fixed-step tools, this cancels the operation.
    /// </summary>
    public bool HandleCancelRequest(
        ChartObjectManager objectManager,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? layerService = null,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? coordinator = null)
    {
        if (!IsDrawingNewShape || CurrentDrawingObject == null) return false;

        if (_activeBehavior?.RequiredSteps == 0)
        {
            CommitOrCancelVariableShape(objectManager, layerService, coordinator, dropTrailingPreview: true);
            return true;
        }

        CancelDrawing();
        return true;
    }

    private void CommitOrCancelVariableShape(
        ChartObjectManager objectManager,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingLayerService? layerService,
        StockAnalyzer.Avalonia.Services.Drawing.IDrawingEditCoordinator? coordinator,
        bool dropTrailingPreview)
    {
        if (CurrentDrawingObject is ElliottWaveObject manualElliott)
        {
            if (ElliottWaveBehavior.PrepareForFinalize(manualElliott, dropTrailingPreview))
            {
                FinishDrawing(objectManager, layerService, coordinator);
            }
            else
            {
                CancelDrawing();
            }
            return;
        }

        if (dropTrailingPreview)
        {
            if (CurrentDrawingObject?.Points.Count > 1)
            {
                CurrentDrawingObject.Points.RemoveAt(CurrentDrawingObject.Points.Count - 1);
            }
            FinishDrawing(objectManager, layerService, coordinator);
            return;
        }

        if (CurrentDrawingObject != null)
        {
            var pts = CurrentDrawingObject.Points;
            for (int i = pts.Count - 1; i > 0; i--)
            {
                if (pts[i].Time == pts[i - 1].Time && pts[i].Price == pts[i - 1].Price)
                {
                    pts.RemoveAt(i);
                }
            }

            if (pts.Count < 2)
            {
                CancelDrawing();
                return;
            }
        }

        FinishDrawing(objectManager, layerService, coordinator);
    }

    /// <summary>
    /// Cancels the current drawing operation.
    /// </summary>
    public void CancelDrawing()
    {
        CancelActiveDragTransaction();
        _candleDataCache.Invalidate();
        CurrentDrawingObject = null;
        IsDrawingNewShape = false;
        DrawingStep = 0;
        _activeSmartGuideLines.Clear();
        LastSnapChartPoint = null;
        _activeBehavior = null;
        _currentDrawingPanel = null;
        _currentDrawingLayerId = null;
    }

    /// <summary>
    /// Handles key down events for Undo (Ctrl+Z), Redo (Ctrl+Y / Ctrl+Shift+Z), Group (Ctrl+G), Ungroup (Ctrl+Shift+G),
    /// Copy (Ctrl+C), Paste (Ctrl+V), Cut (Ctrl+X), Duplicate (Ctrl+D),
    /// while preserving native editing inside text input controls.
    /// </summary>
    public bool HandleKeyDown(
        global::Avalonia.Input.KeyEventArgs e,
        ChartViewModel? viewModel,
        IDrawingEditCoordinator? coordinator = null,
        ICoordinateTransform? coordinateTransform = null)
    {
        if(e.Key==global::Avalonia.Input.Key.Delete && e.Source is not global::Avalonia.Controls.TextBox &&
            !(e.Source is global::Avalonia.Visual v && v.FindAncestorOfType<global::Avalonia.Controls.TextBox>(includeSelf:true)!=null) &&
            viewModel?.ObjectManager is {} deletionOwner && deletionOwner.RefuseGroupRemoval(deletionOwner.SelectedIds))
        {e.Handled=true;return true;}
        if (e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Control) && !e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Alt))
        {
            bool isInsideTextBox = e.Source is global::Avalonia.Controls.TextBox ||
                (e.Source is global::Avalonia.Visual visual && visual.FindAncestorOfType<global::Avalonia.Controls.TextBox>(includeSelf: true) != null);
            if (!isInsideTextBox)
            {
                var activeCoord = viewModel?.DrawingEditCoordinator ?? coordinator;
                if (e.Key == global::Avalonia.Input.Key.Z)
                {
                    if (e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Shift))
                    {
                        // Ctrl+Shift+Z = Redo
                        if (activeCoord != null && activeCoord.CanRedo)
                        {
                            var res = activeCoord.Redo();
                            if (res.IsSuccess)
                            {
                                viewModel?.RequestRender(RenderReason.DataChanged);
                                e.Handled = true;
                                return true;
                            }
                        }
                    }
                    else
                    {
                        // Ctrl+Z = Undo
                        if (activeCoord != null && activeCoord.CanUndo)
                        {
                            var res = activeCoord.Undo();
                            if (res.IsSuccess)
                            {
                                viewModel?.RequestRender(RenderReason.DataChanged);
                                e.Handled = true;
                                return true;
                            }
                        }
                    }
                }
                else if (e.Key == global::Avalonia.Input.Key.Y)
                {
                    // Ctrl+Y = Redo
                    if (activeCoord != null && activeCoord.CanRedo)
                    {
                        var res = activeCoord.Redo();
                        if (res.IsSuccess)
                        {
                            viewModel?.RequestRender(RenderReason.DataChanged);
                            e.Handled = true;
                            return true;
                        }
                    }
                }
                else if (e.Key == global::Avalonia.Input.Key.G)
                {
                    if (e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Shift))
                    {
                        // Ctrl+Shift+G = Ungroup
                        if (viewModel?.ObjectManager != null)
                        {
                            if (DrawingAlignHelper.UngroupSelected(viewModel.ObjectManager, activeCoord))
                            {
                                viewModel.RequestRender(RenderReason.DataChanged);
                                e.Handled = true;
                                return true;
                            }
                        }
                    }
                    else
                    {
                        // Ctrl+G = Group
                        if (viewModel?.ObjectManager != null)
                        {
                            if (DrawingAlignHelper.GroupSelected(viewModel.ObjectManager, activeCoord))
                            {
                                viewModel.RequestRender(RenderReason.DataChanged);
                                e.Handled = true;
                                return true;
                            }
                        }
                    }
                }
                else if (e.Key == global::Avalonia.Input.Key.C)
                {
                    // Ctrl+C = Copy
                    if (viewModel?.ObjectManager != null)
                    {
                        var selected = viewModel.ObjectManager.SelectedObjects.ToList();
                        if (selected.Count > 0)
                        {
                            _ = DrawingClipboardService.CopyAsync(
                                selected,
                                viewModel.ObjectManager.CurrentContext,
                                viewModel.Symbol,
                                viewModel.SelectedTimeFrame,
                                viewModel.ObjectManager);
                            e.Handled = true;
                            return true;
                        }
                    }
                }
                else if (e.Key == global::Avalonia.Input.Key.V)
                {
                    // Ctrl+V = Paste
                    var activeTransform = coordinateTransform ?? _lastCoordinateTransform;
                    if (viewModel != null && activeTransform != null)
                    {
                        _ = ProcessPasteAsync(viewModel, activeTransform);
                        e.Handled = true;
                        return true;
                    }
                }
                else if (e.Key == global::Avalonia.Input.Key.X)
                {
                    // Ctrl+X = Cut
                    var activeTransform = coordinateTransform ?? _lastCoordinateTransform;
                    if (viewModel != null)
                    {
                        var selected = viewModel.ObjectManager?.SelectedObjects.ToList();
                        if (selected != null && selected.Count > 0)
                        {
                            _ = ProcessCutAsync(viewModel, activeTransform);
                            e.Handled = true;
                            return true;
                        }
                    }
                }
                else if (e.Key == global::Avalonia.Input.Key.D)
                {
                    // Ctrl+D = Duplicate (in-place +20px offset, bypasses OS clipboard)
                    var activeTransform = coordinateTransform ?? _lastCoordinateTransform;
                    if (viewModel != null)
                    {
                        var selected = viewModel.ObjectManager?.SelectedObjects.ToList();
                        if (selected != null && selected.Count > 0)
                        {
                            DrawingClipboardService.DuplicateSelected(viewModel, activeTransform);
                            viewModel.RequestRender(RenderReason.DataChanged);
                            e.Handled = true;
                            return true;
                        }
                    }
                }
            }
        }
        return false;
    }

    private async Task ProcessPasteAsync(ChartViewModel viewModel, ICoordinateTransform transform)
    {
        bool pasted = await DrawingClipboardService.TryPasteAsync(
            viewModel,
            _lastChartPosition,
            transform);
        if (pasted)
        {
            viewModel.RequestRender(RenderReason.DataChanged);
        }
    }

    private async Task ProcessCutAsync(ChartViewModel viewModel, ICoordinateTransform? transform)
    {
        await DrawingClipboardService.CutAsync(viewModel, transform);
        viewModel.RequestRender(RenderReason.DataChanged);
    }

    /// <summary>
    /// Starts dragging an object.
    /// </summary>
    /// <param name="obj">The object to drag.</param>
    /// <param name="handleIndex">The handle index being dragged (-1 for whole object).</param>
    public void StartDragging(IChartObject obj, int handleIndex = -1)
    {
        _candleDataCache.Invalidate();
        DraggedObject = obj;
        DraggedHandleIndex = handleIndex;
    }



    /// <summary>
    /// Updates the current shape being drawn based on mouse position.
    /// Delegates to the active behavior for tool-specific update logic.
    /// </summary>
    /// <param name="mouseScreenPoint">The mouse position in chart-relative coordinates.</param>
    /// <param name="candleSource">Candle data for magnet snap and recalculations.</param>
    /// <param name="transform">Coordinate transform.</param>
    /// <returns>True if the shape was updated.</returns>
    public bool UpdateNewShape(
        global::Avalonia.Point mouseScreenPoint,
        IEnumerable<CoreCandleData>? candleSource,
        ICoordinateTransform transform)
    {
        if (!IsDrawingNewShape || CurrentDrawingObject == null) return false;

        var candlesList = (candleSource as IReadOnlyList<CoreCandleData>) ?? candleSource?.ToList() ?? new List<CoreCandleData>();

        // Magnet Snap (skipped inside an indicator sub-panel).
        var chartPoint = ResolveDrawingChartPoint(mouseScreenPoint, candlesList, transform, bypassSnap: false);

        // Delegate to active behavior for tool-specific point update
        if (_activeBehavior != null)
        {
            _activeBehavior.UpdatePoint(CurrentDrawingObject, DrawingStep, chartPoint, candlesList);
        }
        else
        {
            // Fallback: update last point directly (legacy path)
            UpdateDrawingPoint(chartPoint, candlesList);
        }

        return true;
    }

    /// <summary>
    /// Updates a drawing object's point based on current mouse position.
    /// Legacy fallback for cases where no behavior is active.
    /// </summary>
    /// <param name="chartPoint">The new chart point.</param>
    /// <param name="coreCandles">Core candles for regression recalculation (if needed).</param>
    public void UpdateDrawingPoint(ChartPoint chartPoint, IEnumerable<CoreCandleData>? coreCandles = null)
    {
        if (CurrentDrawingObject == null) return;

        // Simple default: update the last point
        if (CurrentDrawingObject.Points.Count > 0)
        {
            CurrentDrawingObject.Points[CurrentDrawingObject.Points.Count - 1] = chartPoint;

            if (DrawingPinPolicy.IsViewport(CurrentDrawingObject) || DrawingPlacementPolicy.IsMainVisibleStartEnabled(CurrentDrawingObject)) return;
            if (CurrentDrawingObject is RegressionTrendObject regression && coreCandles != null)
            {
                regression.Recalculate(coreCandles);
            }
            else if (CurrentDrawingObject is RangeSplineObject rangeSpline && coreCandles != null)
            {
                rangeSpline.Recalculate(coreCandles);
            }
            else if (CurrentDrawingObject is FixedRangeVolumeProfileObject frvp && coreCandles != null)
            {
                frvp.Recalculate(coreCandles);
            }
            else if (CurrentDrawingObject is TimeAtPriceObject tap && coreCandles != null)
            {
                tap.Recalculate(coreCandles);
            }
            // DistributionRangeObject intentionally defers heavy KDE/PDF recomputation to OnDrawingFinished.
        }
    }

    #endregion

    #region Rubber-Band Selection & AABB Hit-Testing

    [ThreadStatic] private static SKPaint? _rubberBandStrokePaint;
    [ThreadStatic] private static SKPaint? _rubberBandFillPaint;

    private static SKPaint RubberBandStrokePaint => _rubberBandStrokePaint ??= new SKPaint
    {
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
        StrokeWidth = 1f,
        PathEffect = SKPathEffect.CreateDash(new float[] { 4f, 4f }, 0f)
    };

    private static SKPaint RubberBandFillPaint => _rubberBandFillPaint ??= new SKPaint
    {
        Style = SKPaintStyle.Fill,
        IsAntialias = true
    };

    /// <summary>
    /// Renders the rubber-band selection dashed bounding box and semi-transparent fill onto the Skia canvas.
    /// </summary>
    public void RenderRubberBand(SKCanvas canvas)
    {
        if (!IsRubberBandSelecting) return;

        float minX = (float)Math.Min(RubberBandStartPoint.X, RubberBandCurrentPoint.X);
        float maxX = (float)Math.Max(RubberBandStartPoint.X, RubberBandCurrentPoint.X);
        float minY = (float)Math.Min(RubberBandStartPoint.Y, RubberBandCurrentPoint.Y);
        float maxY = (float)Math.Max(RubberBandStartPoint.Y, RubberBandCurrentPoint.Y);
        float width = maxX - minX;
        float height = maxY - minY;

        if (width <= 0f || height <= 0f) return;

        var defColor = StockAnalyzer.Avalonia.Drawing.DrawingThemeContext.DefaultSkColor;
        var fillPaint = RubberBandFillPaint;
        fillPaint.Color = new SKColor(defColor.Red, defColor.Green, defColor.Blue, 0x28); // 16% opacity theme fill
        canvas.DrawRect(minX, minY, width, height, fillPaint);

        var strokePaint = RubberBandStrokePaint;
        strokePaint.Color = new SKColor(defColor.Red, defColor.Green, defColor.Blue, 0xD0); // Theme dashed outline
        canvas.DrawRect(minX, minY, width, height, strokePaint);
    }

    /// <summary>
    /// Determines whether the specified drawing object's screen-space bounding box intersects the selection rectangle.
    /// Implements Section 1.2.4 Rubber-Band Selection Intersection.
    /// </summary>
    private static bool IsObjectIntersectingRect(IChartObject obj, global::Avalonia.Rect selectionRect, ICoordinateTransform transform)
    {
        if (obj == null || transform == null) return false;

        if (obj is StockAnalyzer.Avalonia.Drawing.IAabbDeformableObject aabbObj)
        {
            aabbObj.GetDataBounds(out var minTime, out var maxTime, out var minPrice, out var maxPrice);
            var pMin = transform.ChartToScreen(new ChartPoint(minTime, maxPrice));
            var pMax = transform.ChartToScreen(new ChartPoint(maxTime, minPrice));
            double bLeft = Math.Min(pMin.X, pMax.X);
            double bRight = Math.Max(pMin.X, pMax.X);
            double bTop = Math.Min(pMin.Y, pMax.Y);
            double bBottom = Math.Max(pMin.Y, pMax.Y);
            var objRect = new global::Avalonia.Rect(bLeft, bTop, Math.Max(1.0, bRight - bLeft), Math.Max(1.0, bBottom - bTop));
            return selectionRect.Intersects(objRect);
        }

        int pointCount = obj is ElliottWaveObject ew ? ew.ActivePointCount : obj.Points.Count;
        if (pointCount == 0) return false;

        if (pointCount == 1)
        {
            var pt = transform.ChartToScreen(obj.Points[0]);
            return selectionRect.Contains(pt);
        }

        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        for (int i = 0; i < pointCount; i++)
        {
            var pt = transform.ChartToScreen(obj.Points[i]);
            if (double.IsNaN(pt.X) || double.IsInfinity(pt.X) || double.IsNaN(pt.Y) || double.IsInfinity(pt.Y)) continue;
            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        if (minX == double.MaxValue) return false;

        var bounds = new global::Avalonia.Rect(minX, minY, Math.Max(1.0, maxX - minX), Math.Max(1.0, maxY - minY));
        return selectionRect.Intersects(bounds);
    }

    #endregion
}
