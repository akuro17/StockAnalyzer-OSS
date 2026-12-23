using System;
using System.Threading;
using global::Avalonia.Controls;
using global::Avalonia.Input;
using global::Avalonia.Interactivity;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Views.Chart;

/// <summary>
/// Hold-key axis drag scaling (<c>Alt+1</c> X / <c>Alt+2</c> Y / <c>Alt+3</c> XY) integration of <see cref="ChartBaseControl"/>.
/// The state machine lives in <see cref="AxisHoldScaleSession"/>; this file only routes input into it and implements the
/// control-side effects (<see cref="IAxisHoldScaleHost"/>). It never reuses the axis-strip drag state (<c>_axisDrag*</c>).
/// </summary>
public partial class ChartBaseControl : IAxisHoldScaleHost
{
    /// <summary>Created once for the process (static lazy), never per control instance.</summary>
    private static readonly Lazy<Cursor> s_cursorSizeAll =
        new(() => new Cursor(StandardCursorType.SizeAll), LazyThreadSafetyMode.PublicationOnly);

    // Read-only presentation projection. The session owns all mode and lifetime state.
    public static readonly global::Avalonia.DirectProperty<ChartBaseControl, string> AxisHoldHintProperty =
        global::Avalonia.AvaloniaProperty.RegisterDirect<ChartBaseControl, string>(nameof(AxisHoldHint), c => c.AxisHoldHint);
    private string _axisHoldHint = string.Empty;
    public string AxisHoldHint => _axisHoldHint;

    private void RefreshAxisHoldHint()
    {
        var key = _axisHold?.Mode switch
        {
            AxisHoldScaleMode.X => "AxisHold_HintX",
            AxisHoldScaleMode.Y => "AxisHold_HintY",
            AxisHoldScaleMode.XY => "AxisHold_HintXY",
            _ => null
        };
        SetAndRaise(AxisHoldHintProperty, ref _axisHoldHint,
            key is null ? string.Empty : Services.LocalizationManager.Instance.Get(key));
    }

    private void OnAxisHoldLocaleChanged(object? sender, EventArgs args)
    {
        if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) RefreshAxisHoldHint();
        else global::Avalonia.Threading.Dispatcher.UIThread.Post(RefreshAxisHoldHint);
    }

    private AxisHoldScaleSession? _axisHold;
    private IPointer? _axisHoldCapturedPointer;
    private WindowBase? _axisHoldWindow;

    /// <summary>True while the hold-key scale mode is armed or dragging (test surface, like <c>IsPointerInvalidateQueued</c>).</summary>
    internal bool IsAxisHoldActive => _axisHold is { IsActive: true };

    /// <summary>Layout of the most recent render pass (test surface: axis-strip coordinates).</summary>
    internal ChartLayoutContext? CurrentLayout => _currentLayout;

    /// <summary>Data coordinator that owns the viewport and the current snapshot (test surface).</summary>
    internal ChartDataCoordinator DataCoordinator => _dataCoordinator;

    private AxisHoldScaleSession AxisHold => _axisHold ??= new AxisHoldScaleSession(_dataCoordinator, this);

    /// <summary>
    /// Key-down routing. Returns true when the key was consumed. Entry requires manual scaling to be available, no drawing or
    /// drag in progress (including the axis-strip drag and panning) and the key not originating inside a text box.
    /// </summary>
    private bool HandleAxisHoldKeyDown(KeyEventArgs e)
    {
        if (!IsAxisHoldActive && AxisHoldScaleKeyMap.Resolve(e.Key, e.KeyModifiers) == AxisHoldScaleMode.None)
        {
            return false;
        }

        bool wasActive = IsAxisHoldActive;
        bool canEnter = ViewModel != null
                        && IsAxisScalingEligible()
                        && !IsActiveDrawingOrDragInProgress()
                        && !_interactionController.IsDragging
                        && _axisDragZone == AxisHitZone.None
                        && !IsEventSourceInsideTextBox(e.Source);

        bool handled = AxisHold.OnKeyDown(e.Key, e.KeyModifiers, canEnter);
        if (handled && !wasActive)
        {
            _hoveredAxis = AxisHitResult.None;
            _isCrosshairVisible = false;
            HoveredCandle = null;
            InvalidateImmediate();
        }

        return handled;
    }

    /// <summary>Pointer-press routing; true when the press was consumed by the hold-key drag (pointer is captured here).</summary>
    private bool HandleAxisHoldPointerPressed(PointerPressedEventArgs e)
    {
        if (_axisHold is not { IsActive: true } session)
        {
            return false;
        }

        var properties = e.GetCurrentPoint(this).Properties;
        if (!session.OnPointerPressed(e.GetPosition(this), e.KeyModifiers, properties.IsLeftButtonPressed))
        {
            return false;
        }

        Focus();
        if (session.IsDragging && _axisHoldCapturedPointer is null)
        {
            _axisHoldCapturedPointer = e.Pointer;
            e.Pointer.Capture(this);
        }

        return true;
    }

    /// <summary>Pointer-move routing; true when the move was consumed (drag step applied or hover suppressed while armed).</summary>
    private bool HandleAxisHoldPointerMoved(global::Avalonia.Point position, KeyModifiers modifiers)
    {
        if (_axisHold is not { IsActive: true } session)
        {
            return false;
        }

        if (session.OnPointerMoved(position, modifiers))
        {
            return true;
        }

        if (!session.IsActive)
        {
            return false;
        }

        // Armed (key held, no drag): keep the mode cursor, suppress axis-strip hover and crosshair.
        Cursor = CursorForAxisHoldMode(session.Mode);
        if (_hoveredAxis.Zone != AxisHitZone.None)
        {
            _hoveredAxis = AxisHitResult.None;
            InvalidateImmediate();
        }

        _isCrosshairVisible = false;
        HoveredCandle = null;
        return true;
    }

    internal Cursor CursorForAxisHoldMode(AxisHoldScaleMode mode) => mode switch
    {
        AxisHoldScaleMode.X => CursorSizeWE,
        AxisHoldScaleMode.Y => CursorSizeNS,
        AxisHoldScaleMode.XY => s_cursorSizeAll.Value,
        _ => Cursor.Default
    };

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        _axisHold?.OnKeyUp(e.Key);
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        _axisHold?.OnInputLost();
    }

    private void AttachAxisHoldWindow()
    {
        DetachAxisHoldWindow();
        Services.LocalizationManager.Instance.LocaleChanged += OnAxisHoldLocaleChanged;
        if (TopLevel.GetTopLevel(this) is WindowBase window)
        {
            _axisHoldWindow = window;
            window.Deactivated += OnAxisHoldWindowDeactivated;
        }
    }

    private void DetachAxisHoldWindow()
    {
        Services.LocalizationManager.Instance.LocaleChanged -= OnAxisHoldLocaleChanged;
        if (_axisHoldWindow is { } window)
        {
            window.Deactivated -= OnAxisHoldWindowDeactivated;
            _axisHoldWindow = null;
        }

        _axisHold?.OnInputLost();
    }

    internal void OnAxisHoldWindowDeactivated(object? sender, EventArgs e) => _axisHold?.OnInputLost();

    #region IAxisHoldScaleHost

    ChartViewModel? IAxisHoldScaleHost.ViewModel => ViewModel;

    bool IAxisHoldScaleHost.TryResolveYDragInit(global::Avalonia.Point position, out AxisHoldYDragInit init)
    {
        init = default;
        if (_currentLayout is not { } layout)
        {
            return false;
        }

        // Order is fixed: the panel under the pointer first; only when that is "outside" (axis strips lie outside every
        // plot area) fall back to the axis-strip hit-test. The volume band never falls back.
        int panelIndex = layout.ResolvePanelIndex(position);
        if (panelIndex == ChartLayoutExtensions.OutsidePanelsIndex)
        {
            var hit = AxisHitTest.HitTest(position, layout, _lastLeftAxisVisible, _lastTopAxisVisible);
            panelIndex = hit.Zone switch
            {
                AxisHitZone.RightYAxis or AxisHitZone.LeftYAxis => hit.PanelIndex,
                AxisHitZone.BottomXAxis or AxisHitZone.TopXAxis => ChartLayoutExtensions.MainChartPanelIndex,
                _ => panelIndex
            };
        }

        return panelIndex >= ChartLayoutExtensions.MainChartPanelIndex
               && TryCaptureYAxisDragInit(panelIndex, out init);
    }

    void IAxisHoldScaleHost.ApplyYRange(PanelKey panelKey, decimal minPrice, decimal maxPrice)
        => ApplyManualYRangeFromControl(panelKey, minPrice, maxPrice);

    void IAxisHoldScaleHost.RestoreYRange(PanelKey panelKey, bool wasManual, decimal minPrice, decimal maxPrice)
        => RestoreManualYScaleFromControl(panelKey, wasManual, minPrice, maxPrice);

    /// <summary>
    /// ONE suppression guard around the whole rollback. <see cref="AxisViewSnapshot.Restore"/> calls the view model and viewport
    /// directly; the nested <c>*FromControl</c> helpers must not be used here because each clears the flag in its own finally.
    /// </summary>
    void IAxisHoldScaleHost.RestoreSnapshot(AxisViewSnapshot snapshot)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        bool previous = _suppressVmSnapshotSync;
        _suppressVmSnapshotSync = true;
        try
        {
            snapshot.Restore(vm, _dataCoordinator.Viewport);
        }
        finally
        {
            _suppressVmSnapshotSync = previous;
        }
    }

    void IAxisHoldScaleHost.SetCursor(AxisHoldScaleMode mode)
    {
        Cursor = CursorForAxisHoldMode(mode);
        RefreshAxisHoldHint(); // Called on entry, axis switches, and every termination; no per-frame work.
    }

    void IAxisHoldScaleHost.ReleasePointerCapture()
    {
        var pointer = _axisHoldCapturedPointer;
        _axisHoldCapturedPointer = null;
        pointer?.Capture(null);
    }

    void IAxisHoldScaleHost.RefreshAfterDragStep()
    {
        _isCrosshairVisible = false;
        HoveredCandle = null;
        UpdateSnapshot();
        InvalidateImmediate();
    }

    void IAxisHoldScaleHost.RefreshAfterTerminate(bool recomputeSnapshot)
    {
        if (recomputeSnapshot)
        {
            UpdateSnapshot();
            InvalidateImmediate();
        }
        else
        {
            SafeInvalidateVisual();
        }
    }

    #endregion
}
