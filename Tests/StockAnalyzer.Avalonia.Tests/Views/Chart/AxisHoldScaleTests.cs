using System.Collections.Immutable;
using Avalonia;
using Avalonia.Input;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart;

/// <summary>
/// Hold-key axis drag scaling (<c>Alt+1/2/3</c>): key map, whole-view snapshot / rollback and the atomic
/// sub-panel range restore. Uses real <see cref="ChartViewModel"/> and <see cref="ViewportManager"/> instances.
/// </summary>
public class AxisHoldScaleTests
{
    private static readonly PanelKey KeyRsi = PanelKey.Indicator("rsi_1");
    private static readonly PanelKey KeyGroup = PanelKey.OverlayGroup("group_osc");

    private static ChartViewModel CreateViewModelWithPanels()
    {
        var vm = AxisScaleInteractionTests.CreateTestViewModel();
        vm.Symbol = "AAPL";
        vm.Candles = AxisScaleInteractionTests.CreateCandles(60);
        vm.IsSubWindowVisible = true;
        vm.Indicators.Add(AxisScaleInteractionTests.CreateSubPanelIndicator("rsi_1", IndicatorType.RSI, 0m, 100m));
        vm.Indicators.Add(AxisScaleInteractionTests.CreateSubPanelIndicator("macd_1", IndicatorType.MACD, -10m, 10m, overlayPanelId: "group_osc"));
        return vm;
    }

    private static ViewportManager CreateViewport()
    {
        var viewport = new ViewportManager();
        viewport.ScreenBounds = new Rect(0, 0, 800, 500);
        viewport.SetDataBounds(0, 200);
        viewport.SetFutureOffsetUnits(10);
        viewport.SetDataIntervalUnits(1);
        viewport.ResetView(100);
        return viewport;
    }

    #region AxisHoldScaleKeyMap

    [Theory]
    [InlineData(Key.D1, KeyModifiers.Alt, AxisHoldScaleMode.X)]
    [InlineData(Key.D2, KeyModifiers.Alt, AxisHoldScaleMode.Y)]
    [InlineData(Key.D3, KeyModifiers.Alt, AxisHoldScaleMode.XY)]
    [InlineData(Key.D1, KeyModifiers.None, AxisHoldScaleMode.None)]
    [InlineData(Key.D2, KeyModifiers.Alt | KeyModifiers.Shift, AxisHoldScaleMode.None)]
    [InlineData(Key.D3, KeyModifiers.Alt | KeyModifiers.Control, AxisHoldScaleMode.None)]
    [InlineData(Key.D1, KeyModifiers.Alt | KeyModifiers.Meta, AxisHoldScaleMode.None)]
    [InlineData(Key.D1, KeyModifiers.Control, AxisHoldScaleMode.None)]
    [InlineData(Key.NumPad1, KeyModifiers.Alt, AxisHoldScaleMode.None)]
    [InlineData(Key.NumPad2, KeyModifiers.Alt, AxisHoldScaleMode.None)]
    [InlineData(Key.NumPad3, KeyModifiers.Alt, AxisHoldScaleMode.None)]
    [InlineData(Key.D4, KeyModifiers.Alt, AxisHoldScaleMode.None)]
    [InlineData(Key.R, KeyModifiers.Alt, AxisHoldScaleMode.None)]
    public void KeyMap_Resolve_RequiresExactAltAndTopRowDigit(Key key, KeyModifiers modifiers, AxisHoldScaleMode expected)
    {
        Assert.Equal(expected, AxisHoldScaleKeyMap.Resolve(key, modifiers));
    }

    [Theory]
    [InlineData(Key.LeftAlt, true)]
    [InlineData(Key.RightAlt, true)]
    [InlineData(Key.LeftCtrl, false)]
    [InlineData(Key.D1, false)]
    public void KeyMap_IsAltKey_MatchesOnlyPhysicalAltKeys(Key key, bool expected)
    {
        Assert.Equal(expected, AxisHoldScaleKeyMap.IsAltKey(key));
    }

    [Theory]
    [InlineData(AxisHoldScaleMode.None, false, false)]
    [InlineData(AxisHoldScaleMode.X, true, false)]
    [InlineData(AxisHoldScaleMode.Y, false, true)]
    [InlineData(AxisHoldScaleMode.XY, true, true)]
    public void KeyMap_Includes_ReportsAxesOfMode(AxisHoldScaleMode mode, bool x, bool y)
    {
        Assert.Equal(x, AxisHoldScaleKeyMap.IncludesX(mode));
        Assert.Equal(y, AxisHoldScaleKeyMap.IncludesY(mode));
    }

    #endregion

    #region RestoreManualPanelRanges

    [Fact]
    public void RestoreManualPanelRanges_ReplacesContentWithSingleRevisionAndNotifiesOnce()
    {
        var vm = CreateViewModelWithPanels();
        vm.SetManualPanelYRange(KeyRsi, 25m, 75m);
        var captured = vm.CreateManualPanelRangesSnapshot();
        Assert.NotNull(captured);

        vm.SetManualPanelYRange(KeyRsi, 10m, 90m);
        vm.SetManualPanelYRange(KeyGroup, -5m, 5m);

        int notifications = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChartViewModel.IsContextMenuTargetAutoFit)) notifications++;
        };
        long revisionBefore = vm.ManualScaleRevision;

        vm.RestoreManualPanelRanges(captured);

        Assert.Equal(revisionBefore + 1, vm.ManualScaleRevision);
        Assert.Equal(1, notifications);
        Assert.True(vm.TryGetManualPanelRange(KeyRsi, out var rsi));
        Assert.Equal((25m, 75m), rsi);
        Assert.False(vm.TryGetManualPanelRange(KeyGroup, out _));
    }

    [Fact]
    public void RestoreManualPanelRanges_UnchangedContent_DoesNotBumpRevisionOrNotify()
    {
        var vm = CreateViewModelWithPanels();
        vm.SetManualPanelYRange(KeyRsi, 25m, 75m);
        var captured = vm.CreateManualPanelRangesSnapshot();

        int notifications = 0;
        vm.PropertyChanged += (_, _) => notifications++;
        long revisionBefore = vm.ManualScaleRevision;

        vm.RestoreManualPanelRanges(captured);

        Assert.Equal(revisionBefore, vm.ManualScaleRevision);
        Assert.Equal(0, notifications);

        // Auto-Fit everywhere (null) on an already Auto-Fit view is also a no-op.
        var cleared = CreateViewModelWithPanels();
        long clearedRevision = cleared.ManualScaleRevision;
        cleared.RestoreManualPanelRanges(null);
        Assert.Equal(clearedRevision, cleared.ManualScaleRevision);
    }

    [Fact]
    public void RestoreManualPanelRanges_NullClearsEveryPanelInOneRevision()
    {
        var vm = CreateViewModelWithPanels();
        vm.SetManualPanelYRange(KeyRsi, 25m, 75m);
        vm.SetManualPanelYRange(KeyGroup, -5m, 5m);
        long revisionBefore = vm.ManualScaleRevision;

        vm.RestoreManualPanelRanges(null);

        Assert.Equal(revisionBefore + 1, vm.ManualScaleRevision);
        Assert.Null(vm.CreateManualPanelRangesSnapshot());
    }

    [Fact]
    public void RestoreManualPanelRanges_SkipsStalePanelsEmptyRangesAndMainKey()
    {
        var vm = CreateViewModelWithPanels();
        var builder = ImmutableDictionary.CreateBuilder<PanelKey, (decimal Min, decimal Max)>();
        builder[KeyRsi] = (30m, 70m);
        builder[KeyGroup] = (5m, 5m);                       // empty range
        builder[PanelKey.Indicator("gone_1")] = (1m, 2m);   // panel not present
        builder[PanelKey.Main] = (1m, 2m);                  // main never lives in the panel dictionary

        vm.RestoreManualPanelRanges(builder.ToImmutable());

        var result = vm.CreateManualPanelRangesSnapshot();
        Assert.NotNull(result);
        Assert.Single(result!);
        Assert.Equal((30m, 70m), result[KeyRsi]);
        Assert.False(vm.IsManualYScale);
    }

    [Fact]
    public void RestoreManualPanelRanges_WhenManualScaleUnavailable_IgnoresNonEmptyInput()
    {
        var vm = CreateViewModelWithPanels();
        vm.SetManualPanelYRange(KeyRsi, 25m, 75m);
        var captured = vm.CreateManualPanelRangesSnapshot();
        vm.ChartType = ChartType.Invisible;
        Assert.False(vm.CanUseManualYScale);
        long revisionBefore = vm.ManualScaleRevision;

        vm.RestoreManualPanelRanges(captured);

        Assert.Equal(revisionBefore, vm.ManualScaleRevision);
    }

    #endregion

    #region AxisViewSnapshot

    [Fact]
    public void Snapshot_RoundTrip_RestoresViewportMainManualAndPanelRangesExactly()
    {
        var vm = CreateViewModelWithPanels();
        var viewport = CreateViewport();
        vm.SetManualYRange(95.5m, 150.25m);
        vm.SetManualPanelYRange(KeyRsi, 25m, 75m);

        double start = viewport.VisibleStartUnit;
        double end = viewport.VisibleEndUnit;
        var snapshot = AxisViewSnapshot.Capture(vm, viewport);

        vm.SetManualYRange(10m, 500m);
        vm.SetManualPanelYRange(KeyRsi, 1m, 99m);
        vm.SetManualPanelYRange(KeyGroup, -1m, 1m);
        viewport.ForceVisibleRange(start + 10, end - 20);
        Assert.NotEqual(start, viewport.VisibleStartUnit);

        snapshot.Restore(vm, viewport);

        Assert.Equal(start, viewport.VisibleStartUnit);
        Assert.Equal(end, viewport.VisibleEndUnit);
        Assert.True(vm.IsManualYScale);
        Assert.Equal(95.5m, vm.ManualMinPrice);
        Assert.Equal(150.25m, vm.ManualMaxPrice);
        Assert.True(vm.TryGetManualPanelRange(KeyRsi, out var rsi));
        Assert.Equal((25m, 75m), rsi);
        Assert.False(vm.TryGetManualPanelRange(KeyGroup, out _));
    }

    [Fact]
    public void Snapshot_AutoFitMainAxis_ReturnsToAutoFitInsteadOfFreezingValues()
    {
        var vm = CreateViewModelWithPanels();
        var viewport = CreateViewport();
        Assert.False(vm.IsManualYScale);

        var snapshot = AxisViewSnapshot.Capture(vm, viewport);
        Assert.False(snapshot.MainIsManual);
        Assert.Null(snapshot.MainMin);
        Assert.Null(snapshot.MainMax);
        Assert.Null(snapshot.PanelRanges);

        vm.SetManualYRange(90m, 160m);
        vm.SetManualPanelYRange(KeyRsi, 20m, 80m);
        Assert.True(vm.IsManualYScale);

        snapshot.Restore(vm, viewport);

        Assert.False(vm.IsManualYScale);
        Assert.True(vm.IsAutoYScale);
        Assert.Null(vm.ManualMinPrice);
        Assert.Null(vm.ManualMaxPrice);
        Assert.Null(vm.CreateManualPanelRangesSnapshot());
    }

    [Fact]
    public void Snapshot_IsImmutableCopy_LaterEditsDoNotLeakIntoCapturedPanelRanges()
    {
        var vm = CreateViewModelWithPanels();
        var viewport = CreateViewport();
        vm.SetManualPanelYRange(KeyRsi, 25m, 75m);

        var snapshot = AxisViewSnapshot.Capture(vm, viewport);
        vm.SetManualPanelYRange(KeyRsi, 5m, 95m);

        Assert.NotNull(snapshot.PanelRanges);
        Assert.Equal((25m, 75m), snapshot.PanelRanges![KeyRsi]);
    }

    [Fact]
    public void Snapshot_CapturedIdentityMatchesViewModel()
    {
        var vm = CreateViewModelWithPanels();
        var snapshot = AxisViewSnapshot.Capture(vm, CreateViewport());

        Assert.Same(vm, snapshot.Owner);
        Assert.Equal("AAPL", snapshot.Symbol);
        Assert.Equal(vm.ChartType, snapshot.ChartType);
        Assert.Equal(vm.SelectedTimeFrame, snapshot.TimeFrame);
        Assert.Equal(vm.PriceScale, snapshot.PriceScale);
        Assert.True(snapshot.IsContextValid(vm));
    }

    [Fact]
    public void Snapshot_ContextRemainsValid_ForOwnManualWritesAndCandleGrowth()
    {
        var vm = CreateViewModelWithPanels();
        var snapshot = AxisViewSnapshot.Capture(vm, CreateViewport());

        vm.SetManualYRange(90m, 160m);
        vm.SetManualPanelYRange(KeyRsi, 20m, 80m);
        Assert.True(snapshot.IsContextValid(vm));

        vm.Candles = AxisScaleInteractionTests.CreateCandles(90);
        Assert.True(snapshot.IsContextValid(vm));
    }

    [Fact]
    public void Snapshot_ContextInvalid_WhenIdentityOrAvailabilityChanges()
    {
        var vm = CreateViewModelWithPanels();
        var viewport = CreateViewport();

        var other = CreateViewModelWithPanels();
        Assert.False(AxisViewSnapshot.Capture(vm, viewport).IsContextValid(other));
        Assert.False(AxisViewSnapshot.Capture(vm, viewport).IsContextValid(null));

        var symbolSnapshot = AxisViewSnapshot.Capture(vm, viewport);
        vm.Symbol = "NVDA";
        Assert.False(symbolSnapshot.IsContextValid(vm));
        vm.Symbol = "AAPL";
        vm.Candles = AxisScaleInteractionTests.CreateCandles(60);

        var timeFrameSnapshot = AxisViewSnapshot.Capture(vm, viewport);
        vm.SelectedTimeFrame = vm.SelectedTimeFrame == TimeframeType.Daily ? TimeframeType.Weekly : TimeframeType.Daily;
        Assert.False(timeFrameSnapshot.IsContextValid(vm));
        vm.SelectedTimeFrame = timeFrameSnapshot.TimeFrame;
        vm.Candles = AxisScaleInteractionTests.CreateCandles(60);

        var chartTypeSnapshot = AxisViewSnapshot.Capture(vm, viewport);
        vm.ChartType = ChartType.Invisible;
        Assert.False(chartTypeSnapshot.IsContextValid(vm));
        Assert.False(vm.CanUseManualYScale);
    }

    [Theory]
    [InlineData(PriceScaleType.Log)]
    [InlineData(PriceScaleType.Percent)]
    [InlineData(PriceScaleType.Inverted)]
    public void Snapshot_ContextInvalid_WhenPriceScaleChanges(PriceScaleType changedTo)
    {
        var vm = CreateViewModelWithPanels();
        vm.PriceScale = PriceScaleType.Linear;
        var snapshot = AxisViewSnapshot.Capture(vm, CreateViewport());
        Assert.True(snapshot.IsContextValid(vm));

        vm.PriceScale = changedTo;

        Assert.False(snapshot.IsContextValid(vm));
    }

    [Fact]
    public void Snapshot_ContextInvalid_WhenCandlesBecomeEmpty()
    {
        var vm = CreateViewModelWithPanels();
        var snapshot = AxisViewSnapshot.Capture(vm, CreateViewport());

        vm.Candles = new List<CoreCandleData>();

        Assert.False(snapshot.IsContextValid(vm));
    }

    #endregion
}
