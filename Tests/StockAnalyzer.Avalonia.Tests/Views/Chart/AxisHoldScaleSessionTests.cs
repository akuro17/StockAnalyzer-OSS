using System.Collections.Generic;
using Avalonia;
using Avalonia.Input;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;
using Point = Avalonia.Point;
using AxisRangeMath = StockAnalyzer.Avalonia.Common.AxisRangeMath;
using ChartUiConstants = StockAnalyzer.Avalonia.Common.ChartConstants;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart;

/// <summary>
/// State machine of the hold-key axis scale mode: transition table, drag math parity with the existing scaling
/// functions, drag-init rule, context invalidation and terminate exactness.
/// </summary>
public class AxisHoldScaleSessionTests
{
    private static readonly PanelKey KeyRsi = PanelKey.Indicator("rsi_1");
    private static readonly Point Start = new(400, 300);
    private static readonly Rect ControlBounds = new(0, 0, 1000, 600);

    /// <summary>Hand-written host: applies every write to the real view model / viewport and records the calls.</summary>
    private sealed class RecordingHost : IAxisHoldScaleHost
    {
        public ChartViewModel? ViewModel { get; set; }
        public ChartDataCoordinator Coordinator { get; init; } = null!;
        public bool YAvailable { get; set; } = true;
        public PanelKey YPanel { get; set; } = PanelKey.Main;
        public AxisHoldScaleSession? Session { get; set; }
        public bool CaptureLostReentersSession { get; set; }

        public List<AxisHoldScaleMode> Cursors { get; } = new();
        public int RestoreSnapshotCalls { get; private set; }
        public int ReleaseCaptureCalls { get; private set; }
        public int DragRefreshCalls { get; private set; }
        public List<bool> TerminateRefreshes { get; } = new();
        public int RestoreYCalls { get; private set; }

        public bool TryResolveYDragInit(Point position, out AxisHoldYDragInit init)
        {
            init = default;
            var vm = ViewModel;
            if (!YAvailable || vm is null) return false;

            if (YPanel.Kind == PanelKind.Main)
            {
                var snap = Coordinator.CurrentSnapshot;
                init = new AxisHoldYDragInit(PanelKey.Main, vm.IsManualYScale, snap.MinPrice, snap.MaxPrice, vm.PriceScale);
            }
            else
            {
                bool manual = vm.TryGetManualPanelRange(YPanel, out var range);
                init = new AxisHoldYDragInit(YPanel, manual, manual ? range.Min : 0m, manual ? range.Max : 100m, PriceScaleType.Linear);
            }
            return true;
        }

        public void ApplyYRange(PanelKey panelKey, decimal minPrice, decimal maxPrice)
            => ViewModel!.SetManualPanelYRange(panelKey, minPrice, maxPrice);

        public void RestoreYRange(PanelKey panelKey, bool wasManual, decimal minPrice, decimal maxPrice)
        {
            RestoreYCalls++;
            ViewModel!.RestorePanelYScale(panelKey, wasManual, minPrice, maxPrice);
        }

        public void RestoreSnapshot(AxisViewSnapshot snapshot)
        {
            RestoreSnapshotCalls++;
            snapshot.Restore(ViewModel!, Coordinator.Viewport);
        }

        public void SetCursor(AxisHoldScaleMode mode) => Cursors.Add(mode);

        public void ReleasePointerCapture()
        {
            ReleaseCaptureCalls++;
            if (CaptureLostReentersSession) Session?.OnPointerCaptureLost();
        }

        // Mirrors the control: after every drag step the snapshot is recomputed so the next press freezes current values.
        public void RefreshAfterDragStep()
        {
            DragRefreshCalls++;
            Coordinator.UpdateSnapshot(ViewModel!, ControlBounds);
        }

        public void RefreshAfterTerminate(bool recomputeSnapshot)
        {
            TerminateRefreshes.Add(recomputeSnapshot);
            if (recomputeSnapshot && ViewModel is not null)
            {
                Coordinator.UpdateSnapshot(ViewModel, ControlBounds);
            }
        }
    }

    private sealed class Rig
    {
        public ChartViewModel Vm { get; init; } = null!;
        public ChartDataCoordinator Coordinator { get; init; } = null!;
        public RecordingHost Host { get; init; } = null!;
        public AxisHoldScaleSession Session { get; init; } = null!;
    }

    private static Rig CreateRig(bool withPanels = false)
    {
        var vm = AxisScaleInteractionTests.CreateTestViewModel();
        vm.Symbol = "AAPL";
        vm.Candles = AxisScaleInteractionTests.CreateCandles(150);
        if (withPanels)
        {
            vm.IsSubWindowVisible = true;
            vm.Indicators.Add(AxisScaleInteractionTests.CreateSubPanelIndicator("rsi_1", IndicatorType.RSI, 0m, 100m));
        }

        var coordinator = new ChartDataCoordinator();
        coordinator.UpdateSnapshot(vm, ControlBounds);
        Assert.True(coordinator.Viewport.PixelsPerUnit > 0);

        var host = new RecordingHost { ViewModel = vm, Coordinator = coordinator };
        var session = new AxisHoldScaleSession(coordinator, host);
        host.Session = session;
        return new Rig { Vm = vm, Coordinator = coordinator, Host = host, Session = session };
    }

    private static void Enter(Rig rig, Key key = Key.D2)
        => Assert.True(rig.Session.OnKeyDown(key, KeyModifiers.Alt, canEnter: true));

    private static void Press(Rig rig, Point? at = null)
        => Assert.True(rig.Session.OnPointerPressed(at ?? Start, KeyModifiers.Alt, isLeftButton: true));

    private static bool Move(Rig rig, double dx, double dy)
        => rig.Session.OnPointerMoved(new Point(Start.X + dx, Start.Y + dy), KeyModifiers.Alt);

    #region Entry and key handling

    [Fact]
    public void KeyDown_EntersArmedWithModeCursorAndSnapshot()
    {
        var rig = CreateRig();

        Assert.True(rig.Session.OnKeyDown(Key.D2, KeyModifiers.Alt, canEnter: true));

        Assert.Equal(AxisHoldScaleState.Armed, rig.Session.State);
        Assert.Equal(AxisHoldScaleMode.Y, rig.Session.Mode);
        Assert.Equal(new[] { AxisHoldScaleMode.Y }, rig.Host.Cursors);
    }

    [Theory]
    [InlineData(Key.D1, KeyModifiers.Alt, false)]       // entry conditions not met
    [InlineData(Key.NumPad1, KeyModifiers.Alt, true)]   // not a hold key
    [InlineData(Key.D1, KeyModifiers.None, true)]
    [InlineData(Key.D1, KeyModifiers.Alt | KeyModifiers.Shift, true)]
    [InlineData(Key.R, KeyModifiers.Alt, true)]
    public void KeyDown_NotEntered_AndNotConsumed(Key key, KeyModifiers modifiers, bool canEnter)
    {
        var rig = CreateRig();

        Assert.False(rig.Session.OnKeyDown(key, modifiers, canEnter));

        Assert.Equal(AxisHoldScaleState.Idle, rig.Session.State);
        Assert.Empty(rig.Host.Cursors);
    }

    [Fact]
    public void KeyDown_WithoutViewModel_IsNotEntered()
    {
        var rig = CreateRig();
        rig.Host.ViewModel = null;

        Assert.False(rig.Session.OnKeyDown(Key.D1, KeyModifiers.Alt, canEnter: true));
        Assert.False(rig.Session.IsActive);
    }

    [Fact]
    public void KeyDown_AutoRepeatOfActiveKey_IsSwallowedWithoutNewSnapshotOrCursor()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        rig.Vm.SetManualYRange(90m, 160m);

        Assert.True(rig.Session.OnKeyDown(Key.D2, KeyModifiers.Alt, canEnter: true));

        Assert.Single(rig.Host.Cursors);
        rig.Session.OnKeyUp(Key.D2);
        Assert.False(rig.Vm.IsManualYScale); // original snapshot (Auto-Fit) was retained
    }

    [Fact]
    public void KeyDown_OtherModeKey_SwitchesModeKeepsSnapshotAndUpdatesCursorImmediately()
    {
        var rig = CreateRig();
        Enter(rig, Key.D1);
        rig.Vm.SetManualYRange(90m, 160m);

        Assert.True(rig.Session.OnKeyDown(Key.D3, KeyModifiers.Alt, canEnter: false)); // canEnter only gates entry

        Assert.Equal(AxisHoldScaleMode.XY, rig.Session.Mode);
        Assert.Equal(new[] { AxisHoldScaleMode.X, AxisHoldScaleMode.XY }, rig.Host.Cursors);

        rig.Session.OnKeyUp(Key.D3);
        Assert.False(rig.Vm.IsManualYScale); // snapshot of the first key press
    }

    #endregion

    #region Termination

    [Theory]
    [InlineData(Key.D2)]
    [InlineData(Key.LeftAlt)]
    [InlineData(Key.RightAlt)]
    public void KeyUp_ActiveKeyOrAlt_TerminatesWithRollbackExactlyOnce(Key released)
    {
        var rig = CreateRig();
        double start = rig.Coordinator.Viewport.VisibleStartUnit;
        Enter(rig, Key.D2);
        rig.Vm.SetManualYRange(90m, 160m);
        rig.Coordinator.Viewport.ForceVisibleRange(start + 5, rig.Coordinator.Viewport.VisibleEndUnit - 5);

        rig.Session.OnKeyUp(released);

        Assert.Equal(AxisHoldScaleState.Idle, rig.Session.State);
        Assert.Equal(AxisHoldScaleMode.None, rig.Session.Mode);
        Assert.False(rig.Vm.IsManualYScale);
        Assert.Equal(start, rig.Coordinator.Viewport.VisibleStartUnit);
        Assert.Equal(1, rig.Host.RestoreSnapshotCalls);
        Assert.Equal(new[] { true }, rig.Host.TerminateRefreshes);
        Assert.Equal(AxisHoldScaleMode.None, rig.Host.Cursors[^1]);
    }

    [Theory]
    [InlineData(Key.D1)]
    [InlineData(Key.D3)]
    [InlineData(Key.LeftCtrl)]
    [InlineData(Key.R)]
    public void KeyUp_OtherKey_IsIgnored(Key released)
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);

        rig.Session.OnKeyUp(released);

        Assert.True(rig.Session.IsActive);
        Assert.Equal(0, rig.Host.RestoreSnapshotCalls);
    }

    [Fact]
    public void KeyUp_WhenIdle_DoesNothing()
    {
        var rig = CreateRig();

        rig.Session.OnKeyUp(Key.D2);
        rig.Session.OnKeyUp(Key.LeftAlt);

        Assert.Equal(0, rig.Host.RestoreSnapshotCalls);
        Assert.Empty(rig.Host.TerminateRefreshes);
    }

    [Fact]
    public void InputLost_FocusLossDeactivationOrDetach_RollsBack()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        rig.Vm.SetManualYRange(90m, 160m);

        rig.Session.OnInputLost();

        Assert.False(rig.Session.IsActive);
        Assert.False(rig.Vm.IsManualYScale);
        Assert.Equal(1, rig.Host.RestoreSnapshotCalls);
    }

    [Fact]
    public void PointerMoved_WithoutAlt_RollsBackAndIsNotConsumed()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        rig.Vm.SetManualYRange(90m, 160m);

        bool consumed = rig.Session.OnPointerMoved(new Point(10, 10), KeyModifiers.None);

        Assert.False(consumed);
        Assert.False(rig.Session.IsActive);
        Assert.False(rig.Vm.IsManualYScale);
    }

    [Fact]
    public void PointerPressed_WithoutAlt_RollsBackAndPressIsNotConsumed()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        rig.Vm.SetManualYRange(90m, 160m);

        bool consumed = rig.Session.OnPointerPressed(Start, KeyModifiers.None, isLeftButton: true);

        Assert.False(consumed);
        Assert.False(rig.Session.IsActive);
        Assert.False(rig.Vm.IsManualYScale);
        Assert.Equal(1, rig.Host.RestoreSnapshotCalls);
    }

    [Fact]
    public void Terminate_IsReentrancySafe_WhenCaptureReleaseRaisesCaptureLost()
    {
        var rig = CreateRig();
        rig.Host.CaptureLostReentersSession = true;
        Enter(rig, Key.D2);
        Press(rig);
        Move(rig, 0, 40);

        rig.Session.OnKeyUp(Key.D2);

        Assert.Equal(1, rig.Host.RestoreSnapshotCalls);
        Assert.Single(rig.Host.TerminateRefreshes);
        Assert.False(rig.Vm.IsManualYScale);
    }

    #endregion

    #region Pointer press and release

    [Fact]
    public void PointerPressed_InArmed_StartsDragAndIsConsumed_SecondPressIsConsumedWithoutReinit()
    {
        var rig = CreateRig();
        Enter(rig, Key.D3);

        Press(rig);
        Assert.Equal(AxisHoldScaleState.Dragging, rig.Session.State);
        Assert.True(rig.Session.HasXDragInit);
        Assert.True(rig.Session.HasYDragInit);

        Assert.True(rig.Session.OnPointerPressed(new Point(5, 5), KeyModifiers.Alt, isLeftButton: true));
        Assert.Equal(AxisHoldScaleState.Dragging, rig.Session.State);
    }

    [Fact]
    public void PointerPressed_NonLeftButton_IsNotConsumedAndStateUnchanged()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);

        Assert.False(rig.Session.OnPointerPressed(Start, KeyModifiers.Alt, isLeftButton: false));

        Assert.Equal(AxisHoldScaleState.Armed, rig.Session.State);
    }

    [Fact]
    public void PointerPressed_WhenIdle_IsNotConsumed()
    {
        var rig = CreateRig();

        Assert.False(rig.Session.OnPointerPressed(Start, KeyModifiers.Alt, isLeftButton: true));
        Assert.False(rig.Session.OnPointerMoved(Start, KeyModifiers.Alt));
        Assert.False(rig.Session.OnPointerReleased());
        Assert.False(rig.Session.OnDoubleTapped());
    }

    [Fact]
    public void PointerReleased_EndsDragButKeepsScaledValuesUntilKeyUp()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        Press(rig);
        Move(rig, 0, 40);
        Assert.True(rig.Vm.IsManualYScale);
        decimal? scaledMin = rig.Vm.ManualMinPrice;

        Assert.True(rig.Session.OnPointerReleased());

        Assert.Equal(AxisHoldScaleState.Armed, rig.Session.State);
        Assert.Equal(1, rig.Host.ReleaseCaptureCalls);
        Assert.Equal(scaledMin, rig.Vm.ManualMinPrice);

        rig.Session.OnKeyUp(Key.D2);
        Assert.False(rig.Vm.IsManualYScale);
    }

    [Fact]
    public void PointerCaptureLost_DuringDrag_ReturnsToArmed()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        Press(rig);

        rig.Session.OnPointerCaptureLost();

        Assert.Equal(AxisHoldScaleState.Armed, rig.Session.State);
        Assert.Equal(0, rig.Host.ReleaseCaptureCalls);
    }

    [Fact]
    public void DoubleTapped_IsSwallowedWhileActive()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);

        Assert.True(rig.Session.OnDoubleTapped());
    }

    #endregion

    #region Drag math parity

    [Fact]
    public void Drag_YMode_MatchesComputeScaledYRange_AndRollsBackToAutoFit()
    {
        var rig = CreateRig();
        var snap = rig.Coordinator.CurrentSnapshot;
        decimal initMin = snap.MinPrice, initMax = snap.MaxPrice;
        Enter(rig, Key.D2);
        Press(rig);

        Assert.True(Move(rig, 0, 40));

        var expected = AxisRangeMath.ComputeScaledYRange(
            initMin, initMax, 40, ChartUiConstants.AxisDragDeadzonePx, ChartUiConstants.YAxisDragSensitivity, rig.Vm.PriceScale);
        Assert.NotNull(expected);
        Assert.True(rig.Vm.IsManualYScale);
        Assert.Equal(expected!.Value.Min, rig.Vm.ManualMinPrice);
        Assert.Equal(expected.Value.Max, rig.Vm.ManualMaxPrice);
        Assert.Equal(1, rig.Host.DragRefreshCalls);

        rig.Session.OnKeyUp(Key.D2);
        Assert.False(rig.Vm.IsManualYScale);
    }

    [Fact]
    public void Drag_XMode_MatchesApplyXAxisDragZoom_AndLeavesYUntouched()
    {
        var rig = CreateRig();
        var twin = CreateRig();
        double startUnit = rig.Coordinator.Viewport.VisibleStartUnit;
        double endUnit = rig.Coordinator.Viewport.VisibleEndUnit;
        twin.Coordinator.ApplyXAxisDragZoom(
            twin.Coordinator.Viewport.PixelsPerUnit, twin.Coordinator.Viewport.VisibleEndUnit, 50, twin.Vm.ChartType);

        Enter(rig, Key.D1);
        Press(rig);
        Assert.True(Move(rig, 50, 200));

        Assert.Equal(twin.Coordinator.Viewport.VisibleStartUnit, rig.Coordinator.Viewport.VisibleStartUnit, precision: 6);
        Assert.Equal(twin.Coordinator.Viewport.VisibleEndUnit, rig.Coordinator.Viewport.VisibleEndUnit, precision: 6);
        Assert.NotEqual(startUnit, rig.Coordinator.Viewport.VisibleStartUnit);
        Assert.False(rig.Vm.IsManualYScale);
        Assert.False(rig.Session.HasYDragInit);

        rig.Session.OnKeyUp(Key.D1);
        Assert.Equal(startUnit, rig.Coordinator.Viewport.VisibleStartUnit);
        Assert.Equal(endUnit, rig.Coordinator.Viewport.VisibleEndUnit);
    }

    [Fact]
    public void Drag_XYMode_AppliesBothAxesIndependentlyAndRollsBackBoth()
    {
        var rig = CreateRig();
        double startUnit = rig.Coordinator.Viewport.VisibleStartUnit;
        double endUnit = rig.Coordinator.Viewport.VisibleEndUnit;
        Enter(rig, Key.D3);
        Press(rig);

        Assert.True(Move(rig, 50, 40));

        Assert.True(rig.Vm.IsManualYScale);
        Assert.NotEqual(startUnit, rig.Coordinator.Viewport.VisibleStartUnit);

        rig.Session.OnKeyUp(Key.D3);

        Assert.False(rig.Vm.IsManualYScale);
        Assert.Equal(startUnit, rig.Coordinator.Viewport.VisibleStartUnit);
        Assert.Equal(endUnit, rig.Coordinator.Viewport.VisibleEndUnit);
    }

    [Fact]
    public void Drag_InsideDeadzone_ChangesNothing_AndEachAxisLatchesIndependently()
    {
        var rig = CreateRig();
        double startUnit = rig.Coordinator.Viewport.VisibleStartUnit;
        Enter(rig, Key.D3);
        Press(rig);

        Move(rig, ChartUiConstants.AxisDragDeadzonePx - 1, ChartUiConstants.AxisDragDeadzonePx - 1);
        Assert.False(rig.Vm.IsManualYScale);
        Assert.Equal(startUnit, rig.Coordinator.Viewport.VisibleStartUnit);

        // Only Y leaves its dead zone: X stays untouched.
        Move(rig, 1, 40);
        Assert.True(rig.Vm.IsManualYScale);
        Assert.Equal(startUnit, rig.Coordinator.Viewport.VisibleStartUnit);
    }

    [Fact]
    public void Drag_ReturningIntoDeadzone_RestoresDragStartState()
    {
        var rig = CreateRig();
        double startUnit = rig.Coordinator.Viewport.VisibleStartUnit;
        double endUnit = rig.Coordinator.Viewport.VisibleEndUnit;
        Enter(rig, Key.D3);
        Press(rig);
        Move(rig, 60, 40);
        Assert.True(rig.Vm.IsManualYScale);

        Move(rig, 1, 1);

        Assert.False(rig.Vm.IsManualYScale); // drag-start state was Auto-Fit
        Assert.Equal(1, rig.Host.RestoreYCalls);
        Assert.Equal(startUnit, rig.Coordinator.Viewport.VisibleStartUnit);
        Assert.Equal(endUnit, rig.Coordinator.Viewport.VisibleEndUnit);
    }

    [Fact]
    public void Drag_YUnavailable_DisablesYComponentButKeepsX()
    {
        var rig = CreateRig();
        rig.Host.YAvailable = false;
        double startUnit = rig.Coordinator.Viewport.VisibleStartUnit;
        Enter(rig, Key.D3);
        Press(rig);

        Move(rig, 50, 40);

        Assert.False(rig.Session.HasYDragInit);
        Assert.False(rig.Vm.IsManualYScale);
        Assert.NotEqual(startUnit, rig.Coordinator.Viewport.VisibleStartUnit);
    }

    [Fact]
    public void Drag_SubPanelTarget_ScalesOnlyThatPanelAndRollsBack()
    {
        var rig = CreateRig(withPanels: true);
        rig.Host.YPanel = KeyRsi;
        Enter(rig, Key.D2);
        Press(rig);

        Move(rig, 0, 40);

        Assert.True(rig.Vm.TryGetManualPanelRange(KeyRsi, out var range));
        Assert.True(range.Max - range.Min > 100m);
        Assert.False(rig.Vm.IsManualYScale);

        rig.Session.OnKeyUp(Key.D2);

        Assert.False(rig.Vm.TryGetManualPanelRange(KeyRsi, out _));
    }

    [Fact]
    public void SecondDragInOneHold_StartsFromCurrentValues_AndRollbackTargetsEntrySnapshot()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        Press(rig);
        Move(rig, 0, 40);
        rig.Session.OnPointerReleased();
        decimal afterFirst = rig.Vm.ManualMaxPrice!.Value - rig.Vm.ManualMinPrice!.Value;

        Press(rig);
        Move(rig, 0, 40);
        decimal afterSecond = rig.Vm.ManualMaxPrice!.Value - rig.Vm.ManualMinPrice!.Value;

        Assert.True(afterSecond > afterFirst);

        rig.Session.OnKeyUp(Key.D2);
        Assert.False(rig.Vm.IsManualYScale);
    }

    #endregion

    #region Drag-init rule on mode switch (T4a / T4b / T4c)

    [Fact]
    public void T4a_SwitchXToXY_DuringDrag_NewlyIncludedYStaysInactiveUntilNextPress()
    {
        var rig = CreateRig();
        Enter(rig, Key.D1);
        Press(rig);
        Move(rig, 50, 0);
        Assert.False(rig.Session.HasYDragInit);

        Assert.True(rig.Session.OnKeyDown(Key.D3, KeyModifiers.Alt, canEnter: true));
        Move(rig, 50, 200);

        Assert.False(rig.Session.HasYDragInit);
        Assert.False(rig.Vm.IsManualYScale);
    }

    [Fact]
    public void T4b_SwitchXYToX_DuringDrag_DroppedYKeepsCurrentValueUntilKeyUp()
    {
        var rig = CreateRig();
        Enter(rig, Key.D3);
        Press(rig);
        Move(rig, 50, 40);
        decimal? min = rig.Vm.ManualMinPrice;
        decimal? max = rig.Vm.ManualMaxPrice;
        Assert.True(rig.Vm.IsManualYScale);

        Assert.True(rig.Session.OnKeyDown(Key.D1, KeyModifiers.Alt, canEnter: true));
        Move(rig, 80, 200);

        Assert.Equal(min, rig.Vm.ManualMinPrice);
        Assert.Equal(max, rig.Vm.ManualMaxPrice);

        rig.Session.OnKeyUp(Key.D1);
        Assert.False(rig.Vm.IsManualYScale);
    }

    [Fact]
    public void T4d_ReincludingADroppedAxis_CountsAsNewlyIncluded_AndStaysInactiveUntilNextPress()
    {
        var rig = CreateRig();
        Enter(rig, Key.D3);
        Press(rig);
        Move(rig, 50, 40);
        Assert.True(rig.Session.HasYDragInit);

        // Drop Y (XY -> X): it keeps its value, then move the pointer far away along Y.
        Assert.True(rig.Session.OnKeyDown(Key.D1, KeyModifiers.Alt, canEnter: true));
        Move(rig, 80, 200);
        decimal? min = rig.Vm.ManualMinPrice;
        decimal? max = rig.Vm.ManualMaxPrice;
        Assert.False(rig.Session.HasYDragInit);

        // Re-include Y (X -> XY): no jump by the whole accumulated dy, Y stays until the next press.
        Assert.True(rig.Session.OnKeyDown(Key.D3, KeyModifiers.Alt, canEnter: true));
        Move(rig, 80, 300);

        Assert.False(rig.Session.HasYDragInit);
        Assert.Equal(min, rig.Vm.ManualMinPrice);
        Assert.Equal(max, rig.Vm.ManualMaxPrice);

        rig.Session.OnPointerReleased();
        Press(rig);
        Assert.True(rig.Session.HasYDragInit);
    }

    [Fact]
    public void T4c_NextPressAfterSwitch_ActivatesNewlyIncludedComponent()
    {
        var rig = CreateRig();
        Enter(rig, Key.D1);
        Press(rig);
        Move(rig, 50, 0);
        rig.Session.OnKeyDown(Key.D3, KeyModifiers.Alt, canEnter: true);
        rig.Session.OnPointerReleased();
        Assert.False(rig.Session.HasYDragInit);

        Press(rig);

        Assert.True(rig.Session.HasXDragInit);
        Assert.True(rig.Session.HasYDragInit);
        Move(rig, 0, 40);
        Assert.True(rig.Vm.IsManualYScale);
    }

    #endregion

    #region Context invalidation

    [Fact]
    public void ViewModelContextChange_EndsImmediatelyWithoutRestoreOrSnapshotRecompute()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        Press(rig);
        Move(rig, 0, 40);
        decimal? scaledMin = rig.Vm.ManualMinPrice;

        rig.Vm.PriceScale = PriceScaleType.Log;
        rig.Session.OnViewModelContextChanged();

        Assert.False(rig.Session.IsActive);
        Assert.Equal(0, rig.Host.RestoreSnapshotCalls);
        Assert.Equal(new[] { false }, rig.Host.TerminateRefreshes);
        Assert.Equal(AxisHoldScaleMode.None, rig.Host.Cursors[^1]);
        Assert.Equal(1, rig.Host.ReleaseCaptureCalls);
        Assert.True(rig.Vm.IsManualYScale);
        Assert.Equal(scaledMin, rig.Vm.ManualMinPrice);
    }

    [Fact]
    public void ViewModelContextChange_WhileContextStillValid_IsIgnored()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);

        rig.Vm.SetManualYRange(90m, 160m); // own write
        rig.Session.OnViewModelContextChanged();

        Assert.True(rig.Session.IsActive);
        Assert.Empty(rig.Host.TerminateRefreshes);
    }

    [Theory]
    [InlineData("symbol")]
    [InlineData("chartType")]
    [InlineData("candlesEmpty")]
    public void ContextInvalidAtPointerEvent_TerminatesWithoutRollback_AndRecomputesSnapshot(string change)
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        rig.Vm.SetManualYRange(90m, 160m);

        switch (change)
        {
            case "symbol": rig.Vm.Symbol = "NVDA"; break;
            case "chartType": rig.Vm.ChartType = ChartType.Invisible; break;
            default: rig.Vm.Candles = new List<CoreCandleData>(); break;
        }

        bool consumed = rig.Session.OnPointerMoved(Start, KeyModifiers.Alt);

        Assert.False(consumed);
        Assert.False(rig.Session.IsActive);
        Assert.Equal(0, rig.Host.RestoreSnapshotCalls);
        Assert.Equal(new[] { true }, rig.Host.TerminateRefreshes);
    }

    [Fact]
    public void Terminate_ContextInvalidAtRollbackTime_SkipsRestore()
    {
        var rig = CreateRig();
        Enter(rig, Key.D2);
        rig.Vm.PriceScale = PriceScaleType.Log; // no OnViewModelContextChanged delivered

        rig.Session.OnKeyUp(Key.D2);

        Assert.False(rig.Session.IsActive);
        Assert.Equal(0, rig.Host.RestoreSnapshotCalls);
    }

    #endregion
}
