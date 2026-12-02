using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using CommunityToolkit.Mvvm.Messaging;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;
using AvPoint = Avalonia.Point;
using AxisRangeMath = StockAnalyzer.Avalonia.Common.AxisRangeMath;
using ChartUiConstants = StockAnalyzer.Avalonia.Common.ChartConstants;

namespace StockAnalyzer.Avalonia.Tests.Views.Chart;

public class AxisScaleInteractionTests
{
    internal static ChartViewModel CreateTestViewModel(IDispatcherService? dispatcherService = null)
    {
        var settingsManager = new MockChartSettingsManager();
        settingsManager.UpdatePreview(new GlobalChartSettings { IsSubWindowVisible = false });

        return new ChartViewModel(
            new MockDataService(),
            new DialogService(),
            null!,
            new MockStockAnalyzerSettings(),
            new TimeFrameManager(new MockDataService()),
            null!,
            new ThemeManager(),
            settingsManager,
            dispatcherService ?? new SynchronousDispatcherService(),
            null,
            null!,
            null,
            null,
            null,
            messenger: new StrongReferenceMessenger());
    }

    internal static List<CoreCandleData> CreateCandles(int count, decimal basePrice = 100m, decimal step = 1m)
    {
        var list = new List<CoreCandleData>(count);
        var start = new DateTime(2024, 1, 1);
        for (int i = 0; i < count; i++)
        {
            decimal open = basePrice + i * step;
            decimal high = open + 5m;
            decimal low = Math.Max(1m, open - 3m);
            decimal close = open + 2m;
            list.Add(new CoreCandleData(start.AddDays(i), open, high, low, close, 1_000 + i));
        }

        return list;
    }

    private static ChartLayoutContext CreateLayout(
        bool withLeftAxis = false,
        bool withTopAxis = false,
        bool withSubPanels = false)
    {
        var total = new Rect(0, 0, 1000, 600);
        float marginLeft = withLeftAxis ? 65f : 10f;
        float marginRight = 65f;
        float marginTop = withTopAxis ? 28f : 0f;
        float marginBottom = 30f;

        if (!withSubPanels)
        {
            var chartArea = new Rect(marginLeft, marginTop, 1000 - marginLeft - marginRight, 600 - marginTop - marginBottom);
            return new ChartLayoutContext(
                total,
                chartArea,
                default,
                Array.Empty<Rect>(),
                marginTop,
                marginBottom,
                marginLeft,
                marginRight);
        }

        var mainArea = new Rect(marginLeft, marginTop, 1000 - marginLeft - marginRight, 350);
        var panel0 = new Rect(marginLeft, mainArea.Bottom, mainArea.Width, 100);
        var panel1 = new Rect(marginLeft, panel0.Bottom, mainArea.Width, 600 - marginBottom - panel0.Bottom);
        return new ChartLayoutContext(
            total,
            mainArea,
            default,
            new[] { panel0, panel1 },
            marginTop,
            marginBottom,
            marginLeft,
            marginRight);
    }

    #region AxisRangeMath

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.99)]
    [InlineData(-2.99)]
    public void ComputeScaledYRange_InsideDeadzone_ReturnsNull(double deltaY)
    {
        var result = AxisRangeMath.ComputeScaledYRange(
            100m,
            200m,
            deltaY,
            ChartUiConstants.AxisDragDeadzonePx,
            ChartUiConstants.YAxisDragSensitivity,
            PriceScaleType.Linear);

        Assert.Null(result);
    }

    [Fact]
    public void ComputeScaledYRange_JustPastDeadzone_IsContinuousAroundZero()
    {
        var up = AxisRangeMath.ComputeScaledYRange(100m, 200m, -3.001, 3.0, 0.005, PriceScaleType.Linear);
        var down = AxisRangeMath.ComputeScaledYRange(100m, 200m, 3.001, 3.0, 0.005, PriceScaleType.Linear);

        Assert.NotNull(up);
        Assert.NotNull(down);
        // Upward drag shrinks range (zoom in); downward drag expands range (zoom out), without a jump at deadzone boundary.
        decimal initialSpan = 100m;
        decimal upSpan = up.Value.Max - up.Value.Min;
        decimal downSpan = down.Value.Max - down.Value.Min;
        Assert.True(upSpan < initialSpan && initialSpan - upSpan < 0.01m);
        Assert.True(downSpan > initialSpan && downSpan - initialSpan < 0.01m);
    }

    [Theory]
    [InlineData(PriceScaleType.Linear)]
    [InlineData(PriceScaleType.Percent)]
    [InlineData(PriceScaleType.Inverted)]
    public void ComputeScaledYRange_LinearModes_ScaleSymmetricAroundMidpoint(PriceScaleType mode)
    {
        var zoomedIn = AxisRangeMath.ComputeScaledYRange(100m, 200m, -103.0, 3.0, 0.005, mode);
        var zoomedOut = AxisRangeMath.ComputeScaledYRange(100m, 200m, 103.0, 3.0, 0.005, mode);

        Assert.NotNull(zoomedIn);
        Assert.NotNull(zoomedOut);
        Assert.Equal(150m, (zoomedIn.Value.Min + zoomedIn.Value.Max) / 2m);
        Assert.Equal(150m, (zoomedOut.Value.Min + zoomedOut.Value.Max) / 2m);
        Assert.True(zoomedIn.Value.Max - zoomedIn.Value.Min < 100m);
        Assert.True(zoomedOut.Value.Max - zoomedOut.Value.Min > 100m);
    }

    [Fact]
    public void ComputeScaledYRange_LogMode_PreservesGeometricMidpointAndPositiveFloor()
    {
        var scaled = AxisRangeMath.ComputeScaledYRange(10m, 1000m, -53.0, 3.0, 0.005, PriceScaleType.Log);
        Assert.NotNull(scaled);
        Assert.True(scaled.Value.Min >= ChartUiConstants.MinLogScalePrice);
        Assert.True(scaled.Value.Max > scaled.Value.Min);

        double initialGeoMid = 0.5 * (Math.Log(10.0) + Math.Log(1000.0));
        double newGeoMid = 0.5 * (Math.Log((double)scaled.Value.Min) + Math.Log((double)scaled.Value.Max));
        Assert.InRange(Math.Abs(newGeoMid - initialGeoMid), 0.0, 1e-6);

        // Large zoom out still honors positive Log floor.
        var farOut = AxisRangeMath.ComputeScaledYRange(10m, 1000m, 2000.0, 3.0, 0.005, PriceScaleType.Log);
        Assert.NotNull(farOut);
        Assert.True(farOut.Value.Min >= ChartUiConstants.MinLogScalePrice);
    }

    [Fact]
    public void ComputeScaledYRange_DegenerateAndNonFiniteInputs_ReturnNullOrClamped()
    {
        Assert.Null(AxisRangeMath.ComputeScaledYRange(100m, 100m, -20.0, 3.0, 0.005, PriceScaleType.Linear));
        Assert.Null(AxisRangeMath.ComputeScaledYRange(200m, 100m, -20.0, 3.0, 0.005, PriceScaleType.Linear));
        Assert.Null(AxisRangeMath.ComputeScaledYRange(100m, 200m, double.NaN, 3.0, 0.005, PriceScaleType.Linear));
        Assert.Null(AxisRangeMath.ComputeScaledYRange(100m, 200m, double.PositiveInfinity, 3.0, 0.005, PriceScaleType.Linear));

        // Inverted sign respected during vertical pan; Linear increases price bounds on positive totalDeltaY.
        var panLinear = AxisRangeMath.ComputePannedYRange(100m, 200m, 50.0, 520.0, 5.0, PriceScaleType.Linear);
        var panInverted = AxisRangeMath.ComputePannedYRange(100m, 200m, 50.0, 520.0, 5.0, PriceScaleType.Inverted);
        Assert.NotNull(panLinear);
        Assert.NotNull(panInverted);
        Assert.True(panLinear.Value.Min > 100m);
        Assert.True(panInverted.Value.Min < 100m);

        var panLog = AxisRangeMath.ComputePannedYRange(10m, 100m, 50.0, 520.0, 5.0, PriceScaleType.Log);
        Assert.NotNull(panLog);
        Assert.True(panLog.Value.Min >= ChartUiConstants.MinLogScalePrice);
    }

    [Fact]
    public void TrySanitizeForLogScale_HandlesClampingAndUnrecoverableRanges()
    {
        Assert.True(AxisRangeMath.TrySanitizeForLogScale(-50m, 100m, out decimal sMin, out decimal sMax));
        Assert.Equal(ChartUiConstants.MinLogScalePrice, sMin);
        Assert.Equal(100m, sMax);

        Assert.False(AxisRangeMath.TrySanitizeForLogScale(-50m, 0m, out _, out _));
        Assert.False(AxisRangeMath.TrySanitizeForLogScale(null, 100m, out _, out _));
    }

    #endregion

    #region AxisHitTest

    [Fact]
    public void HitTest_ClassifiesRightYBottomXAndExcludesCorner()
    {
        var layout = CreateLayout(withLeftAxis: false, withTopAxis: false, withSubPanels: true);

        var mainRightY = AxisHitTest.HitTest(new AvPoint(950, 150), layout);
        Assert.Equal(AxisHitZone.RightYAxis, mainRightY.Zone);
        Assert.Equal(ChartLayoutExtensions.MainChartPanelIndex, mainRightY.PanelIndex);

        var subPanel0RightY = AxisHitTest.HitTest(new AvPoint(950, 400), layout);
        Assert.Equal(AxisHitZone.RightYAxis, subPanel0RightY.Zone);
        Assert.Equal(0, subPanel0RightY.PanelIndex);

        var bottomX = AxisHitTest.HitTest(new AvPoint(400, 585), layout);
        Assert.Equal(AxisHitZone.BottomXAxis, bottomX.Zone);

        // Bottom-right overlay corner must be excluded so gear / Auto Fit buttons receive pointer events cleanly.
        var corner = AxisHitTest.HitTest(new AvPoint(950, 585), layout);
        Assert.Equal(AxisHitZone.None, corner.Zone);

        // Hidden Left Y / Top X return None.
        Assert.Equal(AxisHitZone.None, AxisHitTest.HitTest(new AvPoint(5, 150), layout, isLeftAxisVisible: false, isTopAxisVisible: false).Zone);

        var visibleBoth = CreateLayout(withLeftAxis: true, withTopAxis: true, withSubPanels: false);
        Assert.Equal(AxisHitZone.LeftYAxis, AxisHitTest.HitTest(new AvPoint(25, 150), visibleBoth, isLeftAxisVisible: true, isTopAxisVisible: true).Zone);
        Assert.Equal(AxisHitZone.TopXAxis, AxisHitTest.HitTest(new AvPoint(400, 10), visibleBoth, isLeftAxisVisible: true, isTopAxisVisible: true).Zone);

        var rect = AxisHitTest.TryGetHighlightRect(new AxisHitResult(AxisHitZone.BottomXAxis, -1), visibleBoth);
        Assert.NotNull(rect);
        Assert.Equal(visibleBoth.ChartArea.Left, rect.Value.X);
        Assert.Equal(visibleBoth.ChartArea.Width, rect.Value.Width);
    }

    #endregion

    #region ViewportManager Anchored Zoom

    [Fact]
    public void ApplyAnchoredZoom_ReversibleAndHonorsPinnedAndBounds()
    {
        var vm = new ViewportManager();
        vm.ScreenBounds = new Rect(0, 0, 800, 500);
        vm.SetDataBounds(0, 200);
        vm.SetFutureOffsetUnits(10);
        vm.SetDataIntervalUnits(1);
        vm.ResetView(100);

        double initialScale = vm.PixelsPerUnit;
        double initialEnd = vm.VisibleEndUnit;

        vm.IsRightPinned = true;
        vm.ApplyAnchoredZoom(initialScale, initialEnd, 2.0);
        Assert.Equal(vm.FutureEndUnit, vm.VisibleEndUnit, precision: 6);
        Assert.Equal(initialScale * 2.0, vm.PixelsPerUnit, precision: 6);

        // Undo back to 1.0 returns exact start/end without incremental drift.
        vm.ApplyAnchoredZoom(initialScale, initialEnd, 1.0);
        Assert.Equal(initialScale, vm.PixelsPerUnit, precision: 6);
        Assert.Equal(initialEnd, vm.VisibleEndUnit, precision: 6);

        // Unpinned right-anchor stays pinned to initialVisibleEndUnit.
        vm.IsRightPinned = false;
        vm.Pan(-100);
        double unpinnedScale = vm.PixelsPerUnit;
        double unpinnedEnd = vm.VisibleEndUnit;
        vm.ApplyAnchoredZoom(unpinnedScale, unpinnedEnd, 1.5);
        Assert.Equal(unpinnedEnd, vm.VisibleEndUnit, precision: 6);
    }

    #endregion

    #region ChartViewModel & ChartDataCoordinator Lifecycle / Zero-Jump

    [Fact]
    public void AutoToManualTransition_HasZeroJumpAndZeroMultiFrameDrift()
    {
        var vm = CreateTestViewModel();
        var coordinator = new ChartDataCoordinator();
        var candles = CreateCandles(150);
        vm.Symbol = "TEST";
        vm.Candles = candles;
        var bounds = new Rect(0, 0, 1000, 600);

        coordinator.UpdateSnapshot(vm, bounds);
        var autoSnap = coordinator.CurrentSnapshot;
        Assert.False(vm.IsManualYScale);
        Assert.True(vm.IsAutoYScale);
        Assert.True(vm.CanUseManualYScale);
        Assert.True(autoSnap.MaxPrice > autoSnap.MinPrice);

        // Seed manual range directly from Auto Fit snapshot bounds (as UI does on Toggle OFF / Drag Start).
        vm.SetManualYRange(autoSnap.MinPrice, autoSnap.MaxPrice);
        Assert.True(vm.IsManualYScale);
        Assert.False(vm.IsAutoYScale);

        coordinator.UpdateSnapshot(vm, bounds);
        var manualFrame1 = coordinator.CurrentSnapshot;
        Assert.Equal(autoSnap.MinPrice, manualFrame1.MinPrice);
        Assert.Equal(autoSnap.MaxPrice, manualFrame1.MaxPrice);

        // Consecutive re-renders must NOT expand range by double-applying paddingTopPx / paddingBottomPx.
        coordinator.UpdateSnapshot(vm, bounds);
        var manualFrame2 = coordinator.CurrentSnapshot;
        Assert.Equal(manualFrame1.MinPrice, manualFrame2.MinPrice);
        Assert.Equal(manualFrame1.MaxPrice, manualFrame2.MaxPrice);
    }

    [Fact]
    public void LifecycleResets_PreserveSameSymbolTimeframe_AndResetOnSymbolEmptyScaleAndSpecialCharts()
    {
        var vm = CreateTestViewModel();
        vm.Symbol = "AAPL";
        vm.Candles = CreateCandles(60);
        vm.IsSubWindowVisible = true;

        vm.SetManualYRange(50m, 150m);
        Assert.True(vm.IsManualYScale);

        // Same-symbol TimeFrame switch preserves IsManualYScale (OQ-2).
        vm.SelectedTimeFrame = TimeframeType.Weekly;
        Assert.True(vm.IsManualYScale);

        // PriceScale -> Log clamps non-positive min when max > MinLogScalePrice.
        vm.SetManualYRange(-20m, 150m);
        vm.PriceScale = PriceScaleType.Log;
        Assert.True(vm.IsManualYScale);
        Assert.Equal(ChartUiConstants.MinLogScalePrice, vm.ManualMinPrice);
        Assert.Equal(150m, vm.ManualMaxPrice);

        // PriceScale -> Log with max <= MinLogScalePrice reverts to Auto Fit cleanly.
        vm.PriceScale = PriceScaleType.Linear;
        vm.SetManualYRange(-100m, -10m);
        vm.PriceScale = PriceScaleType.Log;
        Assert.False(vm.IsManualYScale);
        Assert.True(vm.IsAutoYScale);

        // Entering AND leaving RelativePerformance / ReverseWatch resets IsManualYScale bidirectionally.
        vm.PriceScale = PriceScaleType.Linear;
        vm.SetManualYRange(80m, 120m);
        vm.ChartType = ChartType.RelativePerformance;
        Assert.False(vm.IsManualYScale);

        vm.SetManualYRange(-5m, 15m);
        Assert.True(vm.IsManualYScale);
        vm.ComparisonMode = ComparisonMode.ZScore;
        Assert.False(vm.IsManualYScale);

        vm.SetManualYRange(-2m, 2m);
        vm.ChartType = ChartType.Candlestick;
        Assert.False(vm.IsManualYScale);

        // Non-applicable ChartTypes disable Auto toggle & ReverseWatch prevents manual entry.
        vm.ChartType = ChartType.ReverseWatch;
        Assert.False(vm.CanUseManualYScale);
        Assert.False(vm.ToggleAutoYScaleCommand.CanExecute(null));
        vm.SetManualYRange(10m, 20m);
        Assert.False(vm.IsManualYScale);

        vm.ChartType = ChartType.Candlestick;
        vm.SetManualYRange(80m, 120m);
        vm.Symbol = "MSFT";
        Assert.False(vm.IsManualYScale);

        // Empty candles disable manual mode.
        vm.SetManualYRange(80m, 120m);
        vm.Candles = new List<CoreCandleData>();
        Assert.False(vm.IsManualYScale);
        Assert.False(vm.CanUseManualYScale);
    }

    [Fact]
    public void ContextMenuAndResetCommands_TrackYAxisStateAndRaiseReset()
    {
        var vm = CreateTestViewModel();
        vm.Symbol = "TEST";
        vm.Candles = CreateCandles(60);
        vm.SetManualYRange(50m, 200m);

        vm.SetContextMenuAxisTarget(true, ChartLayoutExtensions.MainChartPanelIndex);
        Assert.True(vm.IsContextMenuOnYAxis);
        Assert.False(vm.IsContextMenuTargetAutoFit);

        vm.ToggleContextMenuPaneAutoFitCommand.Execute(null);
        Assert.False(vm.IsManualYScale);
        Assert.True(vm.IsContextMenuTargetAutoFit);

        // Keyboard fallback clears Y-axis menu visibility.
        vm.SetContextMenuAxisTarget(false);
        Assert.False(vm.IsContextMenuOnYAxis);

        vm.SetManualYRange(60m, 180m);
        bool resetRaised = false;
        vm.ResetViewRequested += () => resetRaised = true;
        vm.ResetChartViewCommand.Execute(null);
        Assert.False(vm.IsManualYScale);
        Assert.True(resetRaised);
    }

    [Fact]
    public void ResetXAxisToDefault_RestoresStandardVisibleBarCount()
    {
        var vm = CreateTestViewModel();
        vm.Symbol = "TEST";
        vm.Candles = CreateCandles(250);
        var coordinator = new ChartDataCoordinator();
        var bounds = new Rect(0, 0, 1000, 600);

        coordinator.UpdateSnapshot(vm, bounds);
        double initialScale = coordinator.Viewport.PixelsPerUnit;
        double initialEnd = coordinator.Viewport.VisibleEndUnit;

        Assert.True(coordinator.ApplyXAxisDragZoom(initialScale, initialEnd, 120.0, vm.ChartType));
        Assert.True(coordinator.Viewport.PixelsPerUnit > initialScale);

        coordinator.ResetXAxisToDefault(vm);
        coordinator.UpdateSnapshot(vm, bounds);
        Assert.InRange(coordinator.VisibleCandleCount, 95, 105);
    }

    #endregion

    #region Coexistence & Guards (Shift+Click Deletion, Alt+R TextBox Guard)

    [Fact]
    public void ShiftClickOnDrawing_StillDeletesObject_AndTextBoxGuardDetectsTextBoxSource()
    {
        var controller = new ChartInteractionController();
        var vm = new ChartViewModel();
        vm.Symbol = "TEST";
        vm.UpdateDrawingCoordinator();

        var transform = new LinearCoordinateTransform(
            new DateTime(2024, 1, 1),
            new DateTime(2024, 1, 10),
            0m,
            100m,
            800,
            600);
        var line = new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 2), 50m),
            new ChartPoint(new DateTime(2024, 1, 8), 50m));
        vm.ObjectManager.AddObject(line);
        Assert.Single(vm.ObjectManager.Objects);

        var midScreen = transform.ChartToScreen(new ChartPoint(new DateTime(2024, 1, 5), 50m));
        var pt = new AvPoint(midScreen.X, midScreen.Y);
        controller.HandlePointerPressed(pt, pt, vm, transform, KeyModifiers.Shift, clickCount: 1);

        Assert.Empty(vm.ObjectManager.Objects);
        Assert.False(ChartBaseControl.IsEventSourceInsideTextBox(null));
    }

    #endregion

    #region MP-3: Sub-Panel Y-Axis Scaling & SSoT

    internal static CoreIndicatorSettings CreateSubPanelIndicator(
        string id,
        IndicatorType type = IndicatorType.RSI,
        decimal? minVal = 0m,
        decimal? maxVal = 100m,
        string? overlayPanelId = null)
    {
        return new CoreIndicatorSettings
        {
            Id = id,
            TypeEnum = type,
            IsEnabled = true,
            IsOverlay = false,
            MinValue = minVal,
            MaxValue = maxVal,
            OverlayPanelId = overlayPanelId
        };
    }

    private static CandlestickRenderConfig CreateRenderConfig(
        ICoordinateTransform transform,
        bool isSubWindowVisible = true,
        bool invertOscillator = false)
    {
        return new CandlestickRenderConfig(
            ThemeManager: new FakeThemeManager(),
            ChartType: ChartType.Candlestick,
            CurrentPrice: 120.0,
            BullishColor: new IndicatorColor(255, 0, 200, 0),
            BearishColor: new IndicatorColor(255, 200, 0, 0),
            NeutralColor: new IndicatorColor(255, 128, 128, 128),
            ReversalLabelColor: new NamedColor("G", "#00FF00"),
            PriceLabelColor: new NamedColor("R", "#FF0000"),
            VisibleStartIndex: 0,
            VisibleCandleCount: 10,
            Transform: transform,
            MousePosition: new StockAnalyzer.Core.Models.Point(0, 0),
            ShowMultiWavePatterns: false,
            ShowGhostProjections: false,
            GhostProjectionFontSize: 12f,
            ShowGhostLabelsOnHoverOnly: true,
            RenderScaling: 1.0,
            IsSubWindowVisible: isSubWindowVisible,
            InvertOscillator: invertOscillator,
            DefaultDrawingThickness: 1.0,
            CrosshairLabelVisible: true,
            MultiWavePatternMaxLines: 0,
            MultiWaveBullishColor: null,
            MultiWaveBearishColor: null);
    }

    [Fact]
    public void SubPanelSSoT_ResolveEffectiveRange_HonorsManualAndAlignsCoordinatorAndLabels()
    {
        var candles = CreateCandles(30);
        var rsiSetting = CreateSubPanelIndicator("rsi_1", IndicatorType.RSI, 0m, 100m);
        var rsiKey = PanelKey.Indicator("rsi_1");

        var manualDict = ImmutableDictionary<PanelKey, (decimal Min, decimal Max)>.Empty
            .Add(rsiKey, (20m, 80m));
        var snapshot = new ChartDataSnapshot(
            candles,
            symbol: "TEST",
            timeframe: "Daily",
            indicatorSettings: new[] { rsiSetting },
            manualPanelRanges: manualDict);

        // 1. SSoT honors manual range and reports isManual == true
        var effective = PanelValueRangeCalculator.ResolveEffectiveRange(snapshot, rsiKey, rsiSetting, null, out bool isManual);
        Assert.True(isManual);
        Assert.Equal((20m, 80m), effective);

        // 2. TryResolveCurrentPanelRange returns the same range
        Assert.True(PanelValueRangeCalculator.TryResolveCurrentPanelRange(snapshot, rsiKey, isSubWindowVisible: true, out decimal curMin, out decimal curMax));
        Assert.Equal(20m, curMin);
        Assert.Equal(80m, curMax);

        // 3. SubWindowTransformCoordinator reflects manual range & InvertOscillator propagation
        var layout = CreateLayout(withSubPanels: true);
        var mainTransform = new GenericCoordinateTransform(ChartAxisMode.Time, layout.ChartArea.Width, layout.ChartArea.Height)
        {
            PriceScale = PriceScaleType.Inverted
        };
        mainTransform.SetTimeRange(candles[0].Timestamp, candles[^1].Timestamp);
        mainTransform.SetPriceRange(90m, 150m);

        var coordinator = new SubWindowTransformCoordinator();
        coordinator.UpdateTransforms(layout, snapshot, mainTransform, isSubWindowVisible: true, invertOscillator: true);
        var subTransform = coordinator.GetTransform(0);
        Assert.NotNull(subTransform);
        Assert.Equal(PriceScaleType.Inverted, subTransform.YTransform.PriceScale);

        // 4. AxisLabelRenderer matches AxisScaleMath (including AxisPaddingY and Inverted orientation)
        using var labelRenderer = new AxisLabelRenderer();
        var cfg = CreateRenderConfig(mainTransform, isSubWindowVisible: true, invertOscillator: true);
        var panelRanges = new Dictionary<int, (decimal Min, decimal Max)> { [0] = effective };
        var reqs = new[] { new AxisLabelRequest(30m, SKColors.White, "30.00", AxisLabelStyle.Default, PanelIndex: 0) };

        labelRenderer.ResolveLabels(layout, snapshot, cfg, reqs, panelRanges);
        var resolved = labelRenderer.GetResolvedLabels(AxisEdge.Right);
        Assert.Single(resolved);

        float expectedY = AxisScaleMath.ValueToScreenY(30m, layout.PanelAreas[0], new AxisScaleSpec(20m, 80m, PriceScaleType.Inverted));
        Assert.InRange(Math.Abs(resolved[0].OriginalY - expectedY), 0f, 0.01f);

        // Also check Transform ScreenToChart vs AxisScaleMath round-trip consistency inside panel 0
        double localY = expectedY - layout.PanelAreas[0].Top;
        decimal roundTrip = subTransform.ScreenToChart(new AvPoint(0, localY)).Price;
        Assert.InRange(Math.Abs(roundTrip - 30m), 0m, 0.05m);
    }

    [Fact]
    public void GridRenderer_SubPanelTickFormatting_UsesInvariantCultureUnderCommaDecimalCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("12.34", GridRenderer.FormatSubPanelTickLabel(12.34m, 5m));
            Assert.Equal("50", GridRenderer.FormatSubPanelTickLabel(50m, 100m));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void SubPanelManualRanges_ImmutableSnapshotIsolation_PerPanelIndependence_AndLifecycleCleanup()
    {
        var vm = CreateTestViewModel();
        vm.Symbol = "AAPL";
        vm.Candles = CreateCandles(60);
        vm.IsSubWindowVisible = true;

        var rsi1 = CreateSubPanelIndicator("rsi_1", IndicatorType.RSI, 0m, 100m);
        var macdGroup = CreateSubPanelIndicator("macd_1", IndicatorType.MACD, -10m, 10m, overlayPanelId: "group_osc");
        vm.Indicators.Add(rsi1);
        vm.Indicators.Add(macdGroup);

        var keyRsi = PanelKey.Indicator("rsi_1");
        var keyGroup = PanelKey.OverlayGroup("group_osc");

        var dataCoordinator = new ChartDataCoordinator();
        var bounds = new Rect(0, 0, 1000, 600);

        // Set manual range ONLY on panel 0 (RSI)
        vm.SetManualPanelYRange(keyRsi, 25m, 75m);
        dataCoordinator.UpdateSnapshot(vm, bounds);
        var snap1 = dataCoordinator.CurrentSnapshot;

        Assert.NotNull(snap1.ManualPanelRanges);
        Assert.Equal((25m, 75m), snap1.ManualPanelRanges![keyRsi]);
        Assert.False(snap1.ManualPanelRanges.ContainsKey(keyGroup));
        Assert.False(vm.IsManualYScale); // Main chart unaffected

        // Mutate ViewModel after snap1: snap1's immutable dictionary remains isolated for render-thread safety
        vm.SetManualPanelYRange(keyRsi, 10m, 90m);
        vm.SetManualPanelYRange(keyGroup, -5m, 5m);
        Assert.Equal((25m, 75m), snap1.ManualPanelRanges[keyRsi]);
        Assert.False(snap1.ManualPanelRanges.ContainsKey(keyGroup));

        // Context menu Auto Fit toggle on panel 0 affects only panel 0, leaving group_osc intact
        vm.SetContextMenuAxisTarget(true, panelIndex: 0);
        Assert.False(vm.IsContextMenuTargetAutoFit);
        vm.ToggleContextMenuPaneAutoFitCommand.Execute(null);
        Assert.False(vm.TryGetManualPanelRange(keyRsi, out _));
        Assert.True(vm.TryGetManualPanelRange(keyGroup, out _));
        Assert.True(vm.IsContextMenuTargetAutoFit);

        // Toggle panel 0 back to manual via ContextMenu command (seeds from current snapshot range)
        dataCoordinator.UpdateSnapshot(vm, bounds);
        vm.ToggleContextMenuPaneAutoFitCommand.Execute(null);
        Assert.True(vm.TryGetManualPanelRange(keyRsi, out _));

        // Alt+R / ResetChartView resets main + ALL panel ranges
        vm.SetManualYRange(90m, 160m);
        vm.ResetChartViewCommand.Execute(null);
        Assert.False(vm.IsManualYScale);
        Assert.False(vm.TryGetManualPanelRange(keyRsi, out _));
        Assert.False(vm.TryGetManualPanelRange(keyGroup, out _));

        // Symbol change clears all panel manual ranges
        vm.SetManualPanelYRange(keyRsi, 30m, 70m);
        vm.Symbol = "NVDA";
        Assert.False(vm.TryGetManualPanelRange(keyRsi, out _));

        // Bidirectional RelativePerformance transition clears all panel manual ranges
        vm.SetManualPanelYRange(keyRsi, 30m, 70m);
        vm.ChartType = ChartType.RelativePerformance;
        Assert.False(vm.TryGetManualPanelRange(keyRsi, out _));
        vm.ChartType = ChartType.Candlestick;

        // Pruning stale panel keys when an indicator is disabled
        vm.SetManualPanelYRange(keyRsi, 30m, 70m);
        vm.SetManualPanelYRange(keyGroup, -3m, 3m);
        rsi1.IsEnabled = false;
        var prunedSnapshot = vm.CreateManualPanelRangesSnapshot();
        Assert.NotNull(prunedSnapshot);
        Assert.False(prunedSnapshot!.ContainsKey(keyRsi));
        Assert.True(prunedSnapshot.ContainsKey(keyGroup));

        // Hiding sub-window prunes remaining panel ranges
        vm.IsSubWindowVisible = false;
        Assert.Null(vm.CreateManualPanelRangesSnapshot());
    }

    [Fact]
    public void AxisHitTest_WhenMainChartHiddenWithSubPanels_AllowsSubPanelYAndBottomXScaling()
    {
        var total = new Rect(0, 0, 1000, 600);
        var hiddenMain = new Rect(10, 0, 925, 0);
        var panel0 = new Rect(10, 0, 925, 570);
        var layout = new ChartLayoutContext(
            total,
            hiddenMain,
            default,
            new[] { panel0 },
            marginTop: 0f,
            marginBottom: 30f,
            marginLeft: 10f,
            marginRight: 65f);

        var subHit = AxisHitTest.HitTest(new AvPoint(950, 200), layout);
        Assert.Equal(AxisHitZone.RightYAxis, subHit.Zone);
        Assert.Equal(0, subHit.PanelIndex);
        Assert.NotNull(AxisHitTest.TryGetHighlightRect(subHit, layout));

        var bottomX = AxisHitTest.HitTest(new AvPoint(400, 585), layout);
        Assert.Equal(AxisHitZone.BottomXAxis, bottomX.Zone);
        Assert.NotNull(AxisHitTest.TryGetHighlightRect(bottomX, layout));

        // Left/Main Y remain disabled while main chart height is 0
        Assert.Equal(AxisHitZone.None, AxisHitTest.HitTest(new AvPoint(5, 200), layout, isLeftAxisVisible: true).Zone);
        Assert.Null(AxisHitTest.TryGetHighlightRect(new AxisHitResult(AxisHitZone.RightYAxis, ChartLayoutExtensions.MainChartPanelIndex), layout));
    }

    [Fact]
    public void SetManualYRange_TransitionFromAutoToManual_EmitsSingleSnapshotTrigger()
    {
        var vm = CreateTestViewModel();
        vm.Symbol = "AAPL";
        vm.Candles = CreateCandles(30);

        int syncTriggers = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChartViewModel.IsManualYScale) || e.PropertyName == nameof(ChartViewModel.ManualScaleRevision))
            {
                syncTriggers++;
            }
        };

        vm.SetManualYRange(90m, 150m);
        Assert.Equal(1, syncTriggers);

        vm.SetManualYRange(95m, 145m);
        Assert.Equal(2, syncTriggers);

        vm.ResetMainYScale();
        Assert.Equal(3, syncTriggers);
    }

    [Fact]
    public void IsAutoYScale_WhenManualTransitionRejected_DefersRevertNotificationThroughDispatcher()
    {
        var dispatcher = new QueuedDispatcherService();
        var vm = CreateTestViewModel(dispatcher);
        vm.Candles = CreateCandles(20);
        dispatcher.RunAll();

        int autoYScaleNotifications = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChartViewModel.IsAutoYScale))
            {
                autoYScaleNotifications++;
            }
        };

        // CurrentSnapshot is null -> manual transition must be rejected and revert notification queued asynchronously
        vm.IsAutoYScale = false;
        Assert.True(vm.IsAutoYScale);
        Assert.False(vm.IsManualYScale);
        Assert.Equal(0, autoYScaleNotifications);
        Assert.Equal(1, dispatcher.PendingCount);

        dispatcher.RunAll();
        Assert.Equal(1, autoYScaleNotifications);
    }

    #endregion
}
