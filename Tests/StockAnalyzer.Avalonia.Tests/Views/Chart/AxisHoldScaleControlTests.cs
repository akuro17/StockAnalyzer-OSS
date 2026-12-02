using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;
using Point = Avalonia.Point;
using AxisRangeMath = StockAnalyzer.Avalonia.Common.AxisRangeMath;
using ChartUiConstants = StockAnalyzer.Avalonia.Common.ChartConstants;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart;

/// <summary>
/// Real <see cref="ChartBaseControl"/> in a headless window. Contains the characterization tests of the existing
/// axis-strip drag (written BEFORE the Y-capture extraction, guarding that it stays byte-identical) and the
/// hold-key (<c>Alt+1/2/3</c>) control integration tests.
/// </summary>
public class AxisHoldScaleControlTests
{
    private static readonly PanelKey KeyRsi = PanelKey.Indicator("rsi_1");

    private sealed class ChartRig : IDisposable
    {
        public Window Window { get; init; } = null!;
        public ChartBaseControl Chart { get; init; } = null!;
        public ChartViewModel Vm { get; init; } = null!;

        public ChartLayoutContext Layout => Chart.CurrentLayout ?? throw new InvalidOperationException("No render pass has produced a layout yet.");
        public ChartDataCoordinator Coordinator => Chart.DataCoordinator;
        public ViewportManager Viewport => Coordinator.Viewport;
        public ChartDataSnapshot Snapshot => Coordinator.CurrentSnapshot;

        public void Render()
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        public Point RightStrip(double yFraction = 0.5)
        {
            var l = Layout;
            return new Point(l.ChartArea.Right + l.MarginRight / 2, l.ChartArea.Top + l.ChartArea.Height * yFraction);
        }

        public Point RightStripOfPanel(int panelIndex)
        {
            var l = Layout;
            var pa = l.PanelAreas[panelIndex];
            return new Point(l.ChartArea.Right + l.MarginRight / 2, pa.Top + pa.Height / 2);
        }

        public Point BottomStrip()
        {
            var l = Layout;
            return new Point(l.ChartArea.Left + l.ChartArea.Width / 2, l.TotalBounds.Bottom - l.MarginBottom / 2);
        }

        public Point PlotCenter()
        {
            var l = Layout;
            return new Point(l.ChartArea.Left + l.ChartArea.Width / 2, l.ChartArea.Top + l.ChartArea.Height / 2);
        }

        public void Dispose()
        {
            Window.MouseMove(new Point(-1, -1));
            Window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static ChartRig CreateChart(bool withPanel = false)
    {
        var vm = new ChartViewModel { Symbol = "AAPL", Candles = AxisScaleInteractionTests.CreateCandles(150) };
        if (withPanel)
        {
            vm.IsSubWindowVisible = true;
            vm.Indicators.Add(AxisScaleInteractionTests.CreateSubPanelIndicator("rsi_1", IndicatorType.RSI, 0m, 100m));
        }

        var chart = new ChartBaseControl { ViewModel = vm };
        var window = new Window { Width = 800, Height = 600, Content = chart };
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var rig = new ChartRig { Window = window, Chart = chart, Vm = vm };
        Assert.True(rig.Layout.ChartArea.Width > 0);
        return rig;
    }

    private static void KeyDown(ChartRig rig, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        rig.Window.KeyPressQwerty(key, modifiers);
        rig.Render();
    }

    private static void KeyUp(ChartRig rig, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        rig.Window.KeyReleaseQwerty(key, modifiers);
        rig.Render();
    }

    private static void Drag(ChartRig rig, Point from, double dx, double dy, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        rig.Window.MouseMove(from, modifiers);
        rig.Window.MouseDown(from, MouseButton.Left, modifiers);
        rig.Window.MouseMove(new Point(from.X + dx / 2, from.Y + dy / 2), modifiers);
        rig.Window.MouseMove(new Point(from.X + dx, from.Y + dy), modifiers);
        rig.Render();
    }

    private static void Release(ChartRig rig, Point at, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        rig.Window.MouseUp(at, MouseButton.Left, modifiers);
        rig.Render();
    }

    #region Characterization of the existing axis-strip drag (must stay identical after the Y-capture extraction)

    [AvaloniaFact]
    public void Existing_RightYStripDrag_ScalesMainRangeLikeComputeScaledYRange()
    {
        using var rig = CreateChart();
        var snap = rig.Snapshot;
        decimal initMin = snap.MinPrice, initMax = snap.MaxPrice;
        var from = rig.RightStrip();

        Drag(rig, from, 0, 40);

        var expected = AxisRangeMath.ComputeScaledYRange(
            initMin, initMax, 40, ChartUiConstants.AxisDragDeadzonePx, ChartUiConstants.YAxisDragSensitivity, rig.Vm.PriceScale);
        Assert.NotNull(expected);
        Assert.True(rig.Vm.IsManualYScale);
        Assert.Equal(expected!.Value.Min, rig.Vm.ManualMinPrice);
        Assert.Equal(expected.Value.Max, rig.Vm.ManualMaxPrice);

        Release(rig, new Point(from.X, from.Y + 40));
        Assert.True(rig.Vm.IsManualYScale); // values stay after release
    }

    [AvaloniaFact]
    public void Existing_RightYStripDrag_EscapeRollsBackToAutoFit()
    {
        using var rig = CreateChart();
        var from = rig.RightStrip();

        Drag(rig, from, 0, 40);
        Assert.True(rig.Vm.IsManualYScale);
        KeyDown(rig, PhysicalKey.Escape);

        Assert.False(rig.Vm.IsManualYScale);
        Release(rig, from);
        Assert.False(rig.Vm.IsManualYScale);
    }

    [AvaloniaFact]
    public void Existing_BottomXStripDrag_ZoomsViewportAndEscapeRestoresIt()
    {
        using var rig = CreateChart();
        double start = rig.Viewport.VisibleStartUnit;
        double end = rig.Viewport.VisibleEndUnit;
        var from = rig.BottomStrip();

        Drag(rig, from, 60, 0);
        Assert.NotEqual(start, rig.Viewport.VisibleStartUnit);
        Assert.Equal(end, rig.Viewport.VisibleEndUnit, precision: 6); // right edge is the frozen anchor

        KeyDown(rig, PhysicalKey.Escape);
        Assert.Equal(start, rig.Viewport.VisibleStartUnit, precision: 6);
        Assert.Equal(end, rig.Viewport.VisibleEndUnit, precision: 6);
        Release(rig, from);
    }

    [AvaloniaFact]
    public void Existing_SubPanelStripDrag_ScalesOnlyThatPanel()
    {
        using var rig = CreateChart(withPanel: true);
        Assert.NotEmpty(rig.Layout.PanelAreas);
        var from = rig.RightStripOfPanel(0);

        Drag(rig, from, 0, 40);

        Assert.True(rig.Vm.TryGetManualPanelRange(KeyRsi, out var range));
        Assert.True(range.Max - range.Min > 100m);
        Assert.False(rig.Vm.IsManualYScale);

        KeyDown(rig, PhysicalKey.Escape);
        Assert.False(rig.Vm.TryGetManualPanelRange(KeyRsi, out _));
        Release(rig, from);
    }

    #endregion

    #region Hold-key (Alt+1/2/3) control integration

    private static void HoldAlt(ChartRig rig, PhysicalKey digit)
    {
        rig.Chart.Focus();
        rig.Window.KeyPressQwerty(PhysicalKey.AltLeft, RawInputModifiers.Alt);
        rig.Window.KeyPressQwerty(digit, RawInputModifiers.Alt);
        rig.Render();
    }

    private static void ReleaseDigit(ChartRig rig, PhysicalKey digit)
    {
        rig.Window.KeyReleaseQwerty(digit, RawInputModifiers.Alt);
        rig.Render();
    }

    private static void ReleaseAlt(ChartRig rig)
    {
        rig.Window.KeyReleaseQwerty(PhysicalKey.AltLeft, RawInputModifiers.None);
        rig.Render();
    }

    private static bool IsHoldActive(ChartBaseControl chart) => chart.IsAxisHoldActive;

    private static bool IsHoldActive(ChartRig rig) => IsHoldActive(rig.Chart);

    private static Cursor? CursorOf(ChartRig rig) => rig.Chart.Cursor;

    private static Cursor ModeCursor(ChartRig rig, AxisHoldScaleMode mode) => rig.Chart.CursorForAxisHoldMode(mode);

    [AvaloniaFact]
    public void HoldY_DragInPlot_ScalesMainRangeAndKeyReleaseRollsBackToAutoFit()
    {
        using var rig = CreateChart();
        decimal initMin = rig.Snapshot.MinPrice, initMax = rig.Snapshot.MaxPrice;
        var from = rig.PlotCenter();

        HoldAlt(rig, PhysicalKey.Digit2);
        Assert.True(IsHoldActive(rig));
        Assert.Same(ModeCursor(rig, AxisHoldScaleMode.Y), CursorOf(rig));
        Drag(rig, from, 0, 40, RawInputModifiers.Alt);

        var expected = AxisRangeMath.ComputeScaledYRange(
            initMin, initMax, 40, ChartUiConstants.AxisDragDeadzonePx, ChartUiConstants.YAxisDragSensitivity, rig.Vm.PriceScale);
        Assert.True(rig.Vm.IsManualYScale);
        Assert.Equal(expected!.Value.Min, rig.Vm.ManualMinPrice);
        Assert.Equal(expected.Value.Max, rig.Vm.ManualMaxPrice);

        Release(rig, new Point(from.X, from.Y + 40), RawInputModifiers.Alt);
        Assert.True(rig.Vm.IsManualYScale); // pointer release keeps the scaled values
        ReleaseDigit(rig, PhysicalKey.Digit2);

        Assert.False(IsHoldActive(rig));
        Assert.False(rig.Vm.IsManualYScale);
        Assert.Equal(initMin, rig.Snapshot.MinPrice);
        Assert.Equal(initMax, rig.Snapshot.MaxPrice);
        Assert.NotSame(ModeCursor(rig, AxisHoldScaleMode.Y), CursorOf(rig));
        ReleaseAlt(rig);
    }

    [AvaloniaFact]
    public void HoldX_DragInPlot_ZoomsViewportAndRollsBackExactlyOnKeyRelease_WithoutPanningOrDrawing()
    {
        using var rig = CreateChart();
        double start = rig.Viewport.VisibleStartUnit;
        double end = rig.Viewport.VisibleEndUnit;
        var from = rig.PlotCenter();

        HoldAlt(rig, PhysicalKey.Digit1);
        Drag(rig, from, 60, 25, RawInputModifiers.Alt);

        Assert.NotEqual(start, rig.Viewport.VisibleStartUnit);
        Assert.Equal(end, rig.Viewport.VisibleEndUnit, precision: 6);
        Assert.False(rig.Vm.IsManualYScale);
        Assert.Empty(rig.Vm.ObjectManager.Objects);

        Release(rig, new Point(from.X + 60, from.Y + 25), RawInputModifiers.Alt);
        ReleaseDigit(rig, PhysicalKey.Digit1);

        Assert.Equal(start, rig.Viewport.VisibleStartUnit, precision: 9);
        Assert.Equal(end, rig.Viewport.VisibleEndUnit, precision: 9);
        ReleaseAlt(rig);
    }

    [AvaloniaFact]
    public void HoldXY_DragScalesBothAxes_AltReleasedFirstAlsoRollsBack()
    {
        using var rig = CreateChart();
        double start = rig.Viewport.VisibleStartUnit;
        var from = rig.PlotCenter();

        HoldAlt(rig, PhysicalKey.Digit3);
        Assert.Same(ModeCursor(rig, AxisHoldScaleMode.XY), CursorOf(rig));
        Drag(rig, from, 50, 40, RawInputModifiers.Alt);

        Assert.True(rig.Vm.IsManualYScale);
        Assert.NotEqual(start, rig.Viewport.VisibleStartUnit);

        ReleaseAlt(rig); // Alt first, digit still down

        Assert.False(IsHoldActive(rig));
        Assert.False(rig.Vm.IsManualYScale);
        Assert.Equal(start, rig.Viewport.VisibleStartUnit, precision: 9);
        Release(rig, new Point(from.X + 50, from.Y + 40));
        ReleaseDigit(rig, PhysicalKey.Digit3);
    }

    [AvaloniaFact]
    public void HoldKey_DragFromRightAxisStrip_AndFromSubPanelStrip_Works()
    {
        using var rig = CreateChart(withPanel: true);
        Assert.NotEmpty(rig.Layout.PanelAreas);

        HoldAlt(rig, PhysicalKey.Digit2);

        var mainStrip = rig.RightStrip();
        Drag(rig, mainStrip, 0, 40, RawInputModifiers.Alt);
        Assert.True(rig.Vm.IsManualYScale);
        Release(rig, new Point(mainStrip.X, mainStrip.Y + 40), RawInputModifiers.Alt);

        var panelStrip = rig.RightStripOfPanel(0);
        Drag(rig, panelStrip, 0, 40, RawInputModifiers.Alt);
        Assert.True(rig.Vm.TryGetManualPanelRange(KeyRsi, out var range));
        Assert.True(range.Max - range.Min > 100m);
        Release(rig, new Point(panelStrip.X, panelStrip.Y + 40), RawInputModifiers.Alt);

        ReleaseDigit(rig, PhysicalKey.Digit2);
        Assert.False(rig.Vm.IsManualYScale);
        Assert.False(rig.Vm.TryGetManualPanelRange(KeyRsi, out _));
        ReleaseAlt(rig);
    }

    [AvaloniaFact]
    public void HoldY_DragFromBottomXStrip_TargetsMainChart()
    {
        using var rig = CreateChart();
        HoldAlt(rig, PhysicalKey.Digit2);

        var strip = rig.BottomStrip();
        Drag(rig, strip, 0, 40, RawInputModifiers.Alt);

        Assert.True(rig.Vm.IsManualYScale);
        Release(rig, new Point(strip.X, strip.Y + 40), RawInputModifiers.Alt);
        ReleaseDigit(rig, PhysicalKey.Digit2);
        Assert.False(rig.Vm.IsManualYScale);
        ReleaseAlt(rig);
    }

    [AvaloniaFact]
    public void ModeSwitchWhileHeld_UpdatesCursorImmediately_AndKeepsOriginalSnapshot()
    {
        using var rig = CreateChart();
        HoldAlt(rig, PhysicalKey.Digit1);
        Assert.Same(ModeCursor(rig, AxisHoldScaleMode.X), CursorOf(rig));

        rig.Window.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.Alt);
        rig.Render();
        Assert.Same(ModeCursor(rig, AxisHoldScaleMode.XY), CursorOf(rig));

        var from = rig.PlotCenter();
        Drag(rig, from, 0, 40, RawInputModifiers.Alt);
        Assert.True(rig.Vm.IsManualYScale);
        Release(rig, new Point(from.X, from.Y + 40), RawInputModifiers.Alt);

        ReleaseDigit(rig, PhysicalKey.Digit3);
        Assert.False(rig.Vm.IsManualYScale);
        ReleaseAlt(rig);
    }

    [AvaloniaFact]
    public void SizeAllCursor_IsCreatedOnceForTheProcess_NotPerInstance()
    {
        using var first = CreateChart();
        using var second = CreateChart();

        Assert.Same(ModeCursor(first, AxisHoldScaleMode.XY), ModeCursor(second, AxisHoldScaleMode.XY));
    }

    [AvaloniaFact]
    public void PressWithoutAlt_AfterLostKeyUp_RollsBackAndPressProceedsAsNormalClick()
    {
        using var rig = CreateChart();
        var from = rig.PlotCenter();

        HoldAlt(rig, PhysicalKey.Digit2);
        Drag(rig, from, 0, 40, RawInputModifiers.Alt);
        Release(rig, new Point(from.X, from.Y + 40), RawInputModifiers.Alt);
        Assert.True(rig.Vm.IsManualYScale);

        // The key-up never arrived; the next press carries no Alt.
        rig.Window.MouseDown(from, MouseButton.Left);
        rig.Render();

        Assert.False(IsHoldActive(rig));
        Assert.False(rig.Vm.IsManualYScale);
        rig.Window.MouseUp(from, MouseButton.Left);
        rig.Render();
    }

    [AvaloniaFact]
    public void PointerMoveWithoutAlt_RollsBack()
    {
        using var rig = CreateChart();
        HoldAlt(rig, PhysicalKey.Digit2);
        rig.Vm.SetManualYRange(90m, 160m);

        rig.Window.MouseMove(rig.PlotCenter());
        rig.Render();

        Assert.False(IsHoldActive(rig));
        Assert.False(rig.Vm.IsManualYScale);
    }

    [AvaloniaFact]
    public void FocusLoss_RollsBack()
    {
        var vm = new ChartViewModel { Symbol = "AAPL", Candles = AxisScaleInteractionTests.CreateCandles(150) };
        var chart = new ChartBaseControl { ViewModel = vm };
        var other = new TextBox
        {
            Width = 20,
            Height = 20,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top
        };
        var grid = new Grid();
        grid.Children.Add(chart);
        grid.Children.Add(other);
        var window = new Window { Width = 800, Height = 600, Content = grid };
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        try
        {
            chart.Focus();
            window.KeyPressQwerty(PhysicalKey.AltLeft, RawInputModifiers.Alt);
            window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Alt);
            vm.SetManualYRange(90m, 160m);
            Assert.True(IsHoldActive(chart));

            other.Focus();
            Dispatcher.UIThread.RunJobs();

            Assert.False(IsHoldActive(chart));
            Assert.False(vm.IsManualYScale);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void WindowDeactivated_RollsBack()
    {
        using var rig = CreateChart();
        HoldAlt(rig, PhysicalKey.Digit2);
        rig.Vm.SetManualYRange(90m, 160m);

        rig.Chart.OnAxisHoldWindowDeactivated(rig.Window, EventArgs.Empty);

        Assert.False(IsHoldActive(rig));
        Assert.False(rig.Vm.IsManualYScale);
    }

    [AvaloniaFact]
    public void PriceScaleChangeWhileHeld_EndsImmediatelyWithoutRestoringOldRange()
    {
        using var rig = CreateChart();
        var from = rig.PlotCenter();
        HoldAlt(rig, PhysicalKey.Digit2);
        Drag(rig, from, 0, 40, RawInputModifiers.Alt);
        Assert.True(rig.Vm.IsManualYScale);

        rig.Vm.PriceScale = PriceScaleType.Log;

        Assert.False(IsHoldActive(rig)); // ended at the moment of the change, no further input needed
        Assert.NotSame(ModeCursor(rig, AxisHoldScaleMode.Y), CursorOf(rig));
        Release(rig, new Point(from.X, from.Y + 40), RawInputModifiers.Alt);
        ReleaseDigit(rig, PhysicalKey.Digit2);
        ReleaseAlt(rig);
        Assert.True(rig.Vm.IsManualYScale); // not rolled back: the snapshot no longer applied
    }

    [AvaloniaFact]
    public void SymbolChangeWhileHeld_EndsImmediately()
    {
        using var rig = CreateChart();
        HoldAlt(rig, PhysicalKey.Digit1);

        rig.Vm.Symbol = "NVDA";

        Assert.False(IsHoldActive(rig));
    }

    [AvaloniaFact]
    public void ViewModelReplacedWhileHeld_EndsImmediately()
    {
        using var rig = CreateChart();
        HoldAlt(rig, PhysicalKey.Digit1);

        rig.Chart.ViewModel = new ChartViewModel { Symbol = "MSFT", Candles = AxisScaleInteractionTests.CreateCandles(80) };

        Assert.False(IsHoldActive(rig));
    }

    [AvaloniaFact]
    public void NoData_DoesNotEnterMode()
    {
        var vm = new ChartViewModel { Symbol = "AAPL" };
        var chart = new ChartBaseControl { ViewModel = vm };
        var window = new Window { Width = 800, Height = 600, Content = chart };
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        try
        {
            chart.Focus();
            window.KeyPressQwerty(PhysicalKey.AltLeft, RawInputModifiers.Alt);
            window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Alt);

            Assert.False(IsHoldActive(chart));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void AltR_StillResetsAllScales_WhenNoHoldModeIsActive()
    {
        using var rig = CreateChart();
        rig.Vm.SetManualYRange(90m, 160m);
        rig.Chart.Focus();

        rig.Window.KeyPressQwerty(PhysicalKey.AltLeft, RawInputModifiers.Alt);
        rig.Window.KeyPressQwerty(PhysicalKey.R, RawInputModifiers.Alt);
        rig.Render();

        Assert.False(rig.Vm.IsManualYScale);
        Assert.False(IsHoldActive(rig));
        rig.Window.KeyReleaseQwerty(PhysicalKey.R, RawInputModifiers.Alt);
        ReleaseAlt(rig);
    }

    [AvaloniaFact]
    public void KeyEvents_ForAltAndDigit_NeverArriveAsKeySystemInHeadlessInput()
    {
        using var rig = CreateChart();
        var seen = new List<Key>();
        rig.Window.AddHandler(InputElement.KeyDownEvent, (_, e) => seen.Add(e.Key), global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        rig.Window.AddHandler(InputElement.KeyUpEvent, (_, e) => seen.Add(e.Key), global::Avalonia.Interactivity.RoutingStrategies.Tunnel);

        HoldAlt(rig, PhysicalKey.Digit2);
        ReleaseDigit(rig, PhysicalKey.Digit2);
        ReleaseAlt(rig);

        // Headless input documents the contract the hold-key map relies on (Alt as LeftAlt, digit as D2).
        // Real Windows delivery of Key.System is verified by the owner (manual check M-10).
        Assert.DoesNotContain(Key.System, seen);
        Assert.Contains(Key.LeftAlt, seen);
        Assert.Contains(Key.D2, seen);
    }

    #endregion
}
