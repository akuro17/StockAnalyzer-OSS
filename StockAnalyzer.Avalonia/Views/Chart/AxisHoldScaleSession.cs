using System;
using global::Avalonia.Input;
using Point = global::Avalonia.Point;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Views.Chart;

/// <summary>
/// Frozen start state of the Y axis of one panel at the moment a hold-key drag begins.
/// </summary>
internal readonly record struct AxisHoldYDragInit(
    PanelKey PanelKey,
    bool IsManual,
    decimal Min,
    decimal Max,
    PriceScaleType ScaleType);

/// <summary>
/// Side effects the <see cref="AxisHoldScaleSession"/> needs from its hosting control. Every view model write that goes
/// through the control (and therefore its notification-suppression guard) is routed through this interface.
/// </summary>
internal interface IAxisHoldScaleHost
{
    /// <summary>The view model the hosting control currently renders.</summary>
    ChartViewModel? ViewModel { get; }

    /// <summary>
    /// Resolves the Y axis target at <paramref name="position"/> (panel order: <c>ResolvePanelIndex</c>, then the axis
    /// strip hit-test only for the outside-panels index) and its frozen start state. False disables the Y component of
    /// the drag that is starting.
    /// </summary>
    bool TryResolveYDragInit(Point position, out AxisHoldYDragInit init);

    /// <summary>Writes a manual Y range of one panel during a drag (non-nested guarded write).</summary>
    void ApplyYRange(PanelKey panelKey, decimal minPrice, decimal maxPrice);

    /// <summary>Restores the drag-start Y state of one panel (used when the pointer re-enters the dead zone).</summary>
    void RestoreYRange(PanelKey panelKey, bool wasManual, decimal minPrice, decimal maxPrice);

    /// <summary>Rolls the whole view back to <paramref name="snapshot"/> inside ONE notification-suppression guard.</summary>
    void RestoreSnapshot(AxisViewSnapshot snapshot);

    /// <summary>Shows the cursor of <paramref name="mode"/>; <see cref="AxisHoldScaleMode.None"/> restores the default cursor.</summary>
    void SetCursor(AxisHoldScaleMode mode);

    /// <summary>Releases pointer capture held for the drag, if any.</summary>
    void ReleasePointerCapture();

    /// <summary>One frame after a drag step: hide crosshair, recompute the snapshot once, invalidate once.</summary>
    void RefreshAfterDragStep();

    /// <summary>
    /// One refresh after the session ended. <paramref name="recomputeSnapshot"/> is false when the end was triggered from a
    /// view model event (re-entrancy: only a safe invalidate is allowed there).
    /// </summary>
    void RefreshAfterTerminate(bool recomputeSnapshot);
}

/// <summary>
/// State machine of the hold-key axis scale mode (<c>Alt+1</c> X, <c>Alt+2</c> Y, <c>Alt+3</c> XY).
/// <para>
/// States: <see cref="AxisHoldScaleState.Idle"/> -> <see cref="AxisHoldScaleState.Armed"/> (key held, whole-view snapshot
/// taken) -> <see cref="AxisHoldScaleState.Dragging"/> (pointer pressed). Leaving the mode always goes through
/// <c>Terminate</c>, which rolls back to the snapshot (key released, Alt released, focus lost, Alt missing on a pointer event)
/// or discards it (the snapshot context became invalid).
/// </para>
/// <para>
/// <b>Drag-init rule (pinned by tests):</b> a press freezes the drag-start state only for the axes included in the mode at
/// press time. A mode switch during a drag never re-freezes: an axis newly included stays inactive until the next press
/// (so the whole accumulated pointer distance cannot make it jump); an axis that was dropped keeps its current value
/// until the key is released.
/// </para>
/// All scaling math is delegated to the existing <see cref="AxisRangeMath.ComputeScaledYRange"/>,
/// <see cref="ChartDataCoordinator.ApplyXAxisDragZoom"/> and <see cref="ViewportManager.ForceVisibleRange"/>.
/// </summary>
internal sealed class AxisHoldScaleSession
{
    private readonly ChartDataCoordinator _coordinator;
    private readonly IAxisHoldScaleHost _host;

    private AxisViewSnapshot? _snapshot;
    private Key _activeKey;
    private Point _startPosition;

    private bool _hasXInit;
    private bool _latchedX;
    private double _initialPixelsPerUnit;
    private double _initialStartUnit;
    private double _initialEndUnit;

    private bool _hasYInit;
    private bool _latchedY;
    private AxisHoldYDragInit _yInit;

    public AxisHoldScaleSession(ChartDataCoordinator coordinator, IAxisHoldScaleHost host)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public AxisHoldScaleState State { get; private set; } = AxisHoldScaleState.Idle;

    public AxisHoldScaleMode Mode { get; private set; } = AxisHoldScaleMode.None;

    public bool IsActive => State != AxisHoldScaleState.Idle;

    public bool IsDragging => State == AxisHoldScaleState.Dragging;

    /// <summary>Whether an X component was frozen by the current press (test and diagnostics surface).</summary>
    internal bool HasXDragInit => _hasXInit;

    /// <summary>Whether a Y component was frozen by the current press (test and diagnostics surface).</summary>
    internal bool HasYDragInit => _hasYInit;

    /// <summary>
    /// Key-down. Returns true when the key is consumed (mode entered, mode switched or auto-repeat swallowed).
    /// <paramref name="canEnter"/> carries the host-side entry conditions (eligible, no drawing in progress, not in a text box).
    /// </summary>
    public bool OnKeyDown(Key key, KeyModifiers modifiers, bool canEnter)
    {
        var mode = AxisHoldScaleKeyMap.Resolve(key, modifiers);
        if (mode == AxisHoldScaleMode.None)
        {
            return false;
        }

        if (State == AxisHoldScaleState.Idle)
        {
            var vm = _host.ViewModel;
            if (!canEnter || vm is null)
            {
                return false;
            }

            _snapshot = AxisViewSnapshot.Capture(vm, _coordinator.Viewport);
            Mode = mode;
            _activeKey = key;
            State = AxisHoldScaleState.Armed;
            _host.SetCursor(mode);
            return true;
        }

        if (!EnsureContextValid(fromViewModelEvent: false))
        {
            return false;
        }

        if (key == _activeKey)
        {
            return true;
        }

        // An axis that leaves the mode loses its frozen drag start; including it again later counts as newly included
        // (inactive until the next press), so the accumulated pointer distance can never make it jump.
        if (!AxisHoldScaleKeyMap.IncludesX(mode))
        {
            _hasXInit = false;
            _latchedX = false;
        }

        if (!AxisHoldScaleKeyMap.IncludesY(mode))
        {
            _hasYInit = false;
            _latchedY = false;
        }

        Mode = mode;
        _activeKey = key;
        _host.SetCursor(mode);
        return true;
    }

    /// <summary>Key-up: the active digit or any Alt key ends the mode with a rollback; other keys are ignored.</summary>
    public void OnKeyUp(Key key)
    {
        if (!IsActive)
        {
            return;
        }

        if (key == _activeKey || AxisHoldScaleKeyMap.IsAltKey(key))
        {
            Terminate(rollback: true, fromViewModelEvent: false);
        }
    }

    /// <summary>Focus lost, window deactivated or control detached: the key-up can no longer arrive, so roll back.</summary>
    public void OnInputLost()
    {
        if (IsActive)
        {
            Terminate(rollback: true, fromViewModelEvent: false);
        }
    }

    /// <summary>
    /// Called from the view model property-changed / view model replaced handlers. Ends the session immediately, without
    /// restoring, when the snapshot context is no longer valid.
    /// </summary>
    public void OnViewModelContextChanged() => EnsureContextValid(fromViewModelEvent: true);

    /// <summary>
    /// Pointer pressed. Returns true when the press is consumed (starts or ignores a drag). A press without Alt ends the mode
    /// with a rollback and is NOT consumed so it proceeds through normal handling.
    /// </summary>
    public bool OnPointerPressed(Point position, KeyModifiers modifiers, bool isLeftButton)
    {
        if (!IsActive || !EnsureContextValid(fromViewModelEvent: false))
        {
            return false;
        }

        if (!modifiers.HasFlag(KeyModifiers.Alt))
        {
            Terminate(rollback: true, fromViewModelEvent: false);
            return false;
        }

        if (!isLeftButton)
        {
            return false;
        }

        if (State == AxisHoldScaleState.Dragging)
        {
            return true;
        }

        BeginDrag(position);
        return true;
    }

    /// <summary>
    /// Pointer moved. Returns true when a drag step was applied (event consumed). A move without Alt ends the mode with a
    /// rollback (lost key-up fail-safe) and is not consumed.
    /// </summary>
    public bool OnPointerMoved(Point position, KeyModifiers modifiers)
    {
        if (!IsActive || !EnsureContextValid(fromViewModelEvent: false))
        {
            return false;
        }

        if (!modifiers.HasFlag(KeyModifiers.Alt))
        {
            Terminate(rollback: true, fromViewModelEvent: false);
            return false;
        }

        if (State != AxisHoldScaleState.Dragging)
        {
            return false;
        }

        ApplyDrag(position);
        _host.RefreshAfterDragStep();
        return true;
    }

    /// <summary>Pointer released: the drag ends, the scaled values stay until the key is released.</summary>
    public bool OnPointerReleased()
    {
        if (State != AxisHoldScaleState.Dragging)
        {
            return false;
        }

        EndDrag();
        _host.ReleasePointerCapture();
        return true;
    }

    /// <summary>Pointer capture lost: same as release, without touching the (already lost) capture.</summary>
    public void OnPointerCaptureLost()
    {
        if (State == AxisHoldScaleState.Dragging)
        {
            EndDrag();
        }
    }

    /// <summary>Double-tap is swallowed while the mode is active.</summary>
    public bool OnDoubleTapped() => IsActive;

    private bool EnsureContextValid(bool fromViewModelEvent)
    {
        if (!IsActive)
        {
            return false;
        }

        if (_snapshot is { } snapshot && snapshot.IsContextValid(_host.ViewModel))
        {
            return true;
        }

        Terminate(rollback: false, fromViewModelEvent);
        return false;
    }

    private void BeginDrag(Point position)
    {
        var viewport = _coordinator.Viewport;
        _startPosition = position;
        _latchedX = false;
        _latchedY = false;

        _hasXInit = AxisHoldScaleKeyMap.IncludesX(Mode);
        if (_hasXInit)
        {
            _initialPixelsPerUnit = viewport.PixelsPerUnit;
            _initialStartUnit = viewport.VisibleStartUnit;
            _initialEndUnit = viewport.VisibleEndUnit;
        }

        _hasYInit = AxisHoldScaleKeyMap.IncludesY(Mode) && _host.TryResolveYDragInit(position, out _yInit);
        State = AxisHoldScaleState.Dragging;
    }

    private void EndDrag()
    {
        _hasXInit = false;
        _hasYInit = false;
        _latchedX = false;
        _latchedY = false;
        State = AxisHoldScaleState.Armed;
    }

    private void ApplyDrag(Point position)
    {
        var vm = _host.ViewModel;
        if (vm is null)
        {
            return;
        }

        double deadzone = ChartConstants.AxisDragDeadzonePx;

        if (_hasXInit && AxisHoldScaleKeyMap.IncludesX(Mode))
        {
            double dx = position.X - _startPosition.X;
            if (Math.Abs(dx) >= deadzone)
            {
                _latchedX = true;
            }

            if (_latchedX)
            {
                if (Math.Abs(dx) < deadzone)
                {
                    _coordinator.Viewport.ForceVisibleRange(_initialStartUnit, _initialEndUnit);
                }
                else
                {
                    _coordinator.ApplyXAxisDragZoom(_initialPixelsPerUnit, _initialEndUnit, dx, vm.ChartType);
                }
            }
        }

        if (_hasYInit && AxisHoldScaleKeyMap.IncludesY(Mode))
        {
            double dy = position.Y - _startPosition.Y;
            if (Math.Abs(dy) >= deadzone)
            {
                _latchedY = true;
            }

            if (_latchedY)
            {
                if (Math.Abs(dy) < deadzone)
                {
                    _host.RestoreYRange(_yInit.PanelKey, _yInit.IsManual, _yInit.Min, _yInit.Max);
                }
                else if (AxisRangeMath.ComputeScaledYRange(
                    _yInit.Min,
                    _yInit.Max,
                    dy,
                    deadzone,
                    ChartConstants.YAxisDragSensitivity,
                    _yInit.ScaleType) is { } scaled)
                {
                    _host.ApplyYRange(_yInit.PanelKey, scaled.Min, scaled.Max);
                }
            }
        }
    }

    /// <summary>
    /// Leaves the mode. Idempotent and re-entrancy safe (the state is cleared before any side effect, so a capture-lost
    /// callback raised by <see cref="IAxisHoldScaleHost.ReleasePointerCapture"/> finds an idle session).
    /// </summary>
    private void Terminate(bool rollback, bool fromViewModelEvent)
    {
        if (!IsActive)
        {
            return;
        }

        var snapshot = _snapshot;
        State = AxisHoldScaleState.Idle;
        Mode = AxisHoldScaleMode.None;
        _snapshot = null;
        _activeKey = Key.None;
        _hasXInit = false;
        _hasYInit = false;
        _latchedX = false;
        _latchedY = false;

        _host.ReleasePointerCapture();

        if (rollback && snapshot is not null && snapshot.IsContextValid(_host.ViewModel))
        {
            _host.RestoreSnapshot(snapshot);
        }

        _host.SetCursor(AxisHoldScaleMode.None);
        _host.RefreshAfterTerminate(recomputeSnapshot: !fromViewModelEvent);
    }
}

/// <summary>State of an <see cref="AxisHoldScaleSession"/>.</summary>
internal enum AxisHoldScaleState
{
    Idle = 0,
    Armed = 1,
    Dragging = 2
}
