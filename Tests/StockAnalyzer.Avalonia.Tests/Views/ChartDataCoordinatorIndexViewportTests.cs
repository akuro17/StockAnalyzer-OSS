using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// After a symbol switch the viewport of a chart that is not a time series (Renko, Point and Figure, Three Line Break) has to stand where a manual scroll to the right ends:
/// the right edge is the future end of the viewport, (blocks - 1) + future offset, the newest block is inside the view and the width of the previous view is kept
/// (never narrower than the width that keeps the newest block in view, never wider than the scrollable range).
/// </summary>
public class ChartDataCoordinatorIndexViewportTests
{
    private const int ManyCandles = 400;
    private const int FewCandles = 150;
    private const int HugeCandles = 1500;
    private const int SmallOffset = 1;
    private const int LargeOffset = 26;
    private const double NarrowWidth = 10d;
    private const double MinVisibleUnits = 2d;
    private const int Precision = 6;
    private const int OldSeriesCandles = 1500;
    private const double BoundTolerance = 1e-9;
    private const decimal SmallBrick = 1m;
    private const decimal LargeBrick = 6m;
    private const double LeftEdgeBeforeSwitch = 5d;
    private const double HugePanPixels = -100000d;

    private static readonly Rect ControlBounds = new(0, 0, 1200, 700);

    public static TheoryData<ChartType> IndexCharts => new()
    {
        ChartType.ThreeLineBreak,
        ChartType.Renko,
        ChartType.PointAndFigure,
    };

    private static ChartViewModel CreateViewModel(ChartType chartType, CoreCandleData[] candles) => new()
    {
        Symbol = "AAA",
        Candles = candles,
        EffectiveRenkoBrickSize = 1m,
        EffectivePnfBoxSize = 1m,
        EffectiveKagiReversalAmount = 2m,
        KagiReversalAmount = 2m,
        ChartType = chartType,
    };

    /// <summary>
    /// Rebuilds the snapshot through the public API only. The chart control does not tell the coordinator that the candles were replaced (it routes a Candles change to OnCandlesUpdated),
    /// so the tests of the symbol and time-frame switch must not either: the coordinator has to find out from the view model by itself.
    /// </summary>
    private static void Refresh(ChartViewModel vm, ChartDataCoordinator coordinator, int futureOffset)
    {
        vm.RequiredFutureOffset = futureOffset;
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
    }

    private static (ChartViewModel Vm, ChartDataCoordinator Coordinator) Arrange(ChartType chartType, int candleCount, int futureOffset)
    {
        var vm = CreateViewModel(chartType, SwingingCandles.Create(candleCount));
        var coordinator = new ChartDataCoordinator();
        Refresh(vm, coordinator, futureOffset);
        return (vm, coordinator);
    }

    /// <summary>The order of a real symbol switch: the symbol changes first and a snapshot is built while the candles are still the old ones, then the new candles arrive.</summary>
    private static void SwitchSymbol(ChartViewModel vm, ChartDataCoordinator coordinator, string symbol, CoreCandleData[] candles, int futureOffset)
    {
        vm.Symbol = symbol;
        Refresh(vm, coordinator, futureOffset);
        vm.Candles = candles;
        Refresh(vm, coordinator, futureOffset);
    }

    private static int BlockCount(ChartDataCoordinator coordinator) => coordinator.CurrentSnapshot.AllCandles!.Count;

    private static double PreviousWidth(ChartDataCoordinator coordinator) => coordinator.Viewport.VisibleEndUnit - coordinator.Viewport.VisibleStartUnit;

    private static double ExpectedWidth(double previousWidth, int blocks, int futureOffset)
    {
        double rightEnd = (blocks - 1) + futureOffset;
        double minWidth = Math.Min(rightEnd, Math.Max(MinVisibleUnits, futureOffset + 1));
        return Math.Clamp(previousWidth, minWidth, rightEnd);
    }

    private static void AssertAnchoredToTheFutureEnd(ChartDataCoordinator coordinator, ChartViewModel vm, double expectedWidth, int futureOffset)
    {
        int blocks = BlockCount(coordinator);
        double rightEnd = (blocks - 1) + futureOffset;
        var viewport = coordinator.Viewport;

        Assert.Equal(rightEnd, viewport.VisibleEndUnit, Precision);
        Assert.Equal(expectedWidth, viewport.VisibleEndUnit - viewport.VisibleStartUnit, Precision);
        Assert.True(viewport.VisibleStartUnit < blocks, "The newest block has to be inside the view.");
        Assert.Equal(blocks - 1, coordinator.CurrentSnapshot.EndIndex);
        Assert.InRange(vm.VisibleStartIndex, 0, blocks - 1);
        Assert.True(vm.VisibleCandleCount >= 1);
    }

    private static void AssertPanToTheFutureChangesNothing(ChartDataCoordinator coordinator, ChartType chartType, int blocks, int futureOffset)
    {
        double start = coordinator.Viewport.VisibleStartUnit;
        double end = coordinator.Viewport.VisibleEndUnit;

        coordinator.ApplyPan(HugePanPixels, ControlBounds.Width, blocks, chartType, futureOffset);

        Assert.Equal(start, coordinator.Viewport.VisibleStartUnit, Precision);
        Assert.Equal(end, coordinator.Viewport.VisibleEndUnit, Precision);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void SymbolSwitch_ToFewerBlocks_AnchorsToTheFutureEnd(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, SmallOffset);
        int blocksBefore = BlockCount(coordinator);
        double previousWidth = PreviousWidth(coordinator);

        SwitchSymbol(vm, coordinator, "BBB", SwingingCandles.Create(FewCandles), SmallOffset);

        int blocks = BlockCount(coordinator);
        Assert.True(blocks < blocksBefore, "The test needs fewer blocks than before.");
        AssertAnchoredToTheFutureEnd(coordinator, vm, ExpectedWidth(previousWidth, blocks, SmallOffset), SmallOffset);
        AssertPanToTheFutureChangesNothing(coordinator, chartType, blocks, SmallOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void SymbolSwitch_ToMoreBlocks_AnchorsToTheFutureEnd(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, FewCandles, SmallOffset);
        int blocksBefore = BlockCount(coordinator);
        double previousWidth = PreviousWidth(coordinator);

        SwitchSymbol(vm, coordinator, "BBB", SwingingCandles.Create(ManyCandles), SmallOffset);

        int blocks = BlockCount(coordinator);
        Assert.True(blocks > blocksBefore, "The test needs more blocks than before.");
        AssertAnchoredToTheFutureEnd(coordinator, vm, ExpectedWidth(previousWidth, blocks, SmallOffset), SmallOffset);
        AssertPanToTheFutureChangesNothing(coordinator, chartType, blocks, SmallOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void SymbolSwitch_ToAScaledSeriesOfTheSameLength_AnchorsToTheFutureEnd(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, LargeOffset);
        double previousWidth = PreviousWidth(coordinator);
        var otherSymbol = SwingingCandles.Create(ManyCandles)
            .Select(c => new CoreCandleData(c.Timestamp, c.Open * 2m, c.High * 2m, c.Low * 2m, c.Close * 2m, c.Volume))
            .ToArray();

        SwitchSymbol(vm, coordinator, "BBB", otherSymbol, LargeOffset);

        AssertAnchoredToTheFutureEnd(coordinator, vm, ExpectedWidth(previousWidth, BlockCount(coordinator), LargeOffset), LargeOffset);
        AssertPanToTheFutureChangesNothing(coordinator, chartType, BlockCount(coordinator), LargeOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void SymbolSwitch_AfterZoomingInAndScrollingLeft_KeepsTheWidthAndAnchorsToTheFutureEnd(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, SmallOffset);
        coordinator.Viewport.ForceVisibleRange(LeftEdgeBeforeSwitch, LeftEdgeBeforeSwitch + NarrowWidth);
        double previousWidth = PreviousWidth(coordinator);
        Assert.Equal(NarrowWidth, previousWidth, Precision);

        SwitchSymbol(vm, coordinator, "BBB", SwingingCandles.Create(HugeCandles), SmallOffset);

        AssertAnchoredToTheFutureEnd(coordinator, vm, ExpectedWidth(previousWidth, BlockCount(coordinator), SmallOffset), SmallOffset);
        AssertPanToTheFutureChangesNothing(coordinator, chartType, BlockCount(coordinator), SmallOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void SymbolSwitch_WhenThePreviousWidthIsNarrowerThanTheFutureOffset_KeepsTheNewestBlockInView(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, LargeOffset);
        coordinator.Viewport.ForceVisibleRange(LeftEdgeBeforeSwitch, LeftEdgeBeforeSwitch + NarrowWidth);
        double previousWidth = PreviousWidth(coordinator);
        Assert.True(previousWidth < LargeOffset);

        SwitchSymbol(vm, coordinator, "BBB", SwingingCandles.Create(FewCandles), LargeOffset);

        int blocks = BlockCount(coordinator);
        double expectedWidth = ExpectedWidth(previousWidth, blocks, LargeOffset);
        Assert.True(expectedWidth >= LargeOffset + 1 || expectedWidth == (blocks - 1) + LargeOffset);
        AssertAnchoredToTheFutureEnd(coordinator, vm, expectedWidth, LargeOffset);
        AssertPanToTheFutureChangesNothing(coordinator, chartType, blocks, LargeOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void SymbolSwitch_WhenThePreviousWidthIsNotUsable_FallsBackToTheDefaultVisibleCount(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, SmallOffset);
        coordinator.Viewport.VisibleEndUnit = coordinator.Viewport.VisibleStartUnit;
        Assert.Equal(0d, PreviousWidth(coordinator));

        SwitchSymbol(vm, coordinator, "BBB", SwingingCandles.Create(HugeCandles), SmallOffset);

        AssertAnchoredToTheFutureEnd(coordinator, vm, ExpectedWidth(ChartConstants.DefaultVisibleCandleCount, BlockCount(coordinator), SmallOffset), SmallOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void FutureOffsetGrowingAfterTheSwitch_KeepsTheNewestBlockInViewAndTheViewInsideTheNewBounds(ChartType chartType)
    {
        // Indicator results arrive after the candles and can raise the future offset (for example 1 -> 26 for an Ichimoku): the view is not moved again (owner decision D-8 (a)).
        var (vm, coordinator) = Arrange(chartType, ManyCandles, SmallOffset);
        SwitchSymbol(vm, coordinator, "BBB", SwingingCandles.Create(FewCandles), SmallOffset);
        int blocks = BlockCount(coordinator);
        double endBefore = coordinator.Viewport.VisibleEndUnit;

        vm.RequiredFutureOffset = LargeOffset;
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);

        double newRightEnd = (blocks - 1) + LargeOffset;
        Assert.Equal(endBefore, coordinator.Viewport.VisibleEndUnit, Precision);
        Assert.True(coordinator.Viewport.VisibleEndUnit <= newRightEnd);
        Assert.True(coordinator.Viewport.VisibleStartUnit < blocks);
        Assert.Equal(blocks - 1, coordinator.CurrentSnapshot.EndIndex);
    }

    [Fact]
    public void SymbolSwitch_ToASingleBlock_DoesNotThrowAndShowsThatBlock()
    {
        var (vm, coordinator) = Arrange(ChartType.ThreeLineBreak, ManyCandles, SmallOffset);
        var start = new DateTime(2024, 1, 1);
        var singleBlock = new[]
        {
            new CoreCandleData(start, 100m, 101m, 99m, 100m, 1),
            new CoreCandleData(start.AddDays(1), 100m, 111m, 99m, 110m, 1),
        };

        SwitchSymbol(vm, coordinator, "BBB", singleBlock, SmallOffset);

        Assert.Equal(1, BlockCount(coordinator));
        AssertAnchoredToTheFutureEnd(coordinator, vm, expectedWidth: 1d, SmallOffset);
        Assert.Equal(1, vm.VisibleCandleCount);
        Assert.Equal(0, vm.VisibleStartIndex);
    }

    [Fact]
    public void SymbolSwitch_ToNoBlocks_DoesNotThrow()
    {
        var (vm, coordinator) = Arrange(ChartType.ThreeLineBreak, ManyCandles, SmallOffset);
        var start = new DateTime(2024, 1, 1);
        var flat = Enumerable.Range(0, 5).Select(i => new CoreCandleData(start.AddDays(i), 100m, 100m, 100m, 100m, 1)).ToArray();

        var exception = Record.Exception(() => SwitchSymbol(vm, coordinator, "BBB", flat, SmallOffset));

        Assert.Null(exception);
        Assert.Equal(0, BlockCount(coordinator));
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void BackgroundRefresh_OfTheSameSymbol_KeepsThePanAndZoomOfTheUser(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, SmallOffset);
        coordinator.Viewport.ForceVisibleRange(LeftEdgeBeforeSwitch, LeftEdgeBeforeSwitch + NarrowWidth);
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        double start = coordinator.Viewport.VisibleStartUnit;
        double end = coordinator.Viewport.VisibleEndUnit;

        vm.Candles = SwingingCandles.Create(ManyCandles);
        Refresh(vm, coordinator, SmallOffset);

        Assert.Equal(start, coordinator.Viewport.VisibleStartUnit, Precision);
        Assert.Equal(end, coordinator.Viewport.VisibleEndUnit, Precision);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void ChartTypeTransition_IntoTheIndexChart_StillShowsTheFullRange(ChartType chartType)
    {
        var vm = CreateViewModel(ChartType.Candlestick, SwingingCandles.Create(ManyCandles));
        var coordinator = new ChartDataCoordinator();
        Refresh(vm, coordinator, SmallOffset);

        vm.ChartType = chartType;
        coordinator.OnViewModelPropertyChanged(nameof(ChartViewModel.ChartType), vm);
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);

        Assert.Equal(0d, coordinator.Viewport.VisibleStartUnit, Precision);
        Assert.Equal(Math.Max(1, BlockCount(coordinator)), coordinator.Viewport.VisibleEndUnit, Precision);
    }

    public static TheoryData<ChartType> TlbAndRenko => new()
    {
        ChartType.ThreeLineBreak,
        ChartType.Renko,
    };

    private static CoreIndicatorSettings EnabledSma()
    {
        var setting = DefaultCoreIndicatorSettings.GetDefault().Single(d => d.TypeEnum == IndicatorType.SMA);
        setting.IsEnabled = true;
        return setting;
    }

    private static IReadOnlyDictionary<string, IIndicatorResult> SmaResults(CoreIndicatorSettings setting, CoreCandleData[] candles)
    {
        var result = IndicatorFactory.CreateStatic(IndicatorType.SMA, setting.ParameterObject!)!.Calculate(candles);
        return new Dictionary<string, IIndicatorResult> { { setting.Id, result } };
    }

    private static IReadOnlyDictionary<string, IIndicatorResult> SmaResults(CoreCandleData[] candles) => SmaResults(EnabledSma(), candles);

    private static string Describe(string step, ChartViewModel vm, ChartDataCoordinator coordinator) =>
        $"{step}: blocks={BlockCount(coordinator)} start={coordinator.Viewport.VisibleStartUnit:F3} end={coordinator.Viewport.VisibleEndUnit:F3} " +
        $"snapshot={coordinator.CurrentSnapshot.StartIndex}..{coordinator.CurrentSnapshot.EndIndex} vm.StartIndex={vm.VisibleStartIndex}";

    /// <summary>
    /// The order of the real chart control on a symbol switch: (1) the loading flag ends while the candles are still the old ones, (2) the candles change while the indicator results of
    /// the previous symbol are still attached, (3) the stale results are cleared, (4) the results of the new candles arrive. Every step rebuilds the snapshot.
    /// </summary>
    private static string LiveOrderSwitch(ChartViewModel vm, ChartDataCoordinator coordinator, string symbol, CoreCandleData[] newCandles, IReadOnlyDictionary<string, IIndicatorResult> newResults)
    {
        var log = new StringBuilder();
        void Step(string step)
        {
            coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
            log.AppendLine(Describe(step, vm, coordinator));
        }

        vm.Symbol = symbol;
        coordinator.SyncEffectiveValues(vm);
        coordinator.ResetView(vm.Candles.Count);
        Step("1 loading finished");

        vm.Candles = newCandles;
        coordinator.SyncEffectiveValues(vm);
        coordinator.AdjustForNewCandles(newCandles.Length, wasAtEnd: true);
        Step("2 candles changed");

        vm.IndicatorResults = null;
        coordinator.OnViewModelPropertyChanged(nameof(ChartViewModel.IndicatorResults), vm);
        Step("3 results cleared");

        vm.IndicatorResults = newResults;
        coordinator.OnViewModelPropertyChanged(nameof(ChartViewModel.IndicatorResults), vm);
        Step("4 results arrived");
        return log.ToString();
    }

    private static void AssertInsideTheScrollableRange(ChartDataCoordinator coordinator, ChartViewModel vm, int futureOffset, string because)
    {
        int blocks = BlockCount(coordinator);
        double rightEnd = (blocks - 1) + futureOffset;
        var viewport = coordinator.Viewport;

        Assert.True(viewport.VisibleEndUnit <= rightEnd + BoundTolerance, $"end {viewport.VisibleEndUnit} is beyond {rightEnd}. {because}");
        Assert.True(viewport.VisibleStartUnit >= -BoundTolerance, $"start {viewport.VisibleStartUnit} is left of the first block. {because}");
        Assert.True(viewport.VisibleStartUnit < blocks, $"The newest block is out of view. {because}");
        Assert.Equal(blocks - 1, coordinator.CurrentSnapshot.EndIndex);
        Assert.Equal(vm.VisibleStartIndex, coordinator.CurrentSnapshot.StartIndex);
    }

    [Theory]
    [MemberData(nameof(TlbAndRenko))]
    public void LiveOrderSwitch_ToASymbolWithFewerBars_LeavesNoBlankBeyondTheFutureEnd(ChartType chartType)
    {
        var oldCandles = SwingingCandles.Create(OldSeriesCandles);
        var vm = CreateViewModel(chartType, oldCandles);
        vm.IndicatorResults = SmaResults(oldCandles);
        var coordinator = new ChartDataCoordinator();
        Refresh(vm, coordinator, SmallOffset);
        coordinator.Viewport.PanToLatest();
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        var newCandles = SwingingCandles.Create(FewCandles);

        string log = LiveOrderSwitch(vm, coordinator, "BBB", newCandles, SmaResults(newCandles));

        AssertInsideTheScrollableRange(coordinator, vm, SmallOffset, log);
        Assert.True(coordinator.Viewport.VisibleEndUnit >= BlockCount(coordinator) - 1 - BoundTolerance, "The view has to end at the newest block or later. " + log);
    }

    /// <summary>The future offset in force, read through the public API: a pan far to the right stops at the right bound (blocks - 1) + future offset.</summary>
    private static double MeasureFutureOffset(ChartDataCoordinator coordinator, ChartType chartType)
    {
        int blocks = BlockCount(coordinator);
        coordinator.ApplyPan(HugePanPixels, ControlBounds.Width, blocks, chartType, 0);
        return coordinator.Viewport.VisibleEndUnit - (blocks - 1);
    }

    [Theory]
    [MemberData(nameof(TlbAndRenko))]
    public void IndicatorResultsOfThePreviousSymbol_InflateTheFutureOffsetOfTheNewCandles_UntilTheyAreCleared(ChartType chartType)
    {
        // The premise of clearing IndicatorResults BEFORE Candles is assigned (ChartViewModel.LoadDataInternalAsync): while the change notification of Candles runs,
        // the series of the old results are longer than the new candles, and the future offset is derived from that difference (capped at 100).
        var oldCandles = SwingingCandles.Create(OldSeriesCandles);
        var vm = CreateViewModel(chartType, oldCandles);
        var sma = EnabledSma();
        vm.Indicators.Add(sma); // with an enabled indicator the view model does not replace the results at once (it computes them asynchronously), as in the application
        vm.IndicatorResults = SmaResults(sma, oldCandles);
        var coordinator = new ChartDataCoordinator();
        Refresh(vm, coordinator, SmallOffset);

        vm.Symbol = "BBB";
        vm.Candles = SwingingCandles.Create(FewCandles);
        coordinator.SyncEffectiveValues(vm);
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        double withStaleResults = MeasureFutureOffset(coordinator, chartType);

        vm.IndicatorResults = null;
        coordinator.OnViewModelPropertyChanged(nameof(ChartViewModel.IndicatorResults), vm);
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        double afterClearing = MeasureFutureOffset(coordinator, chartType);

        Assert.True(withStaleResults > afterClearing, $"future offset with the stale results {withStaleResults}, after clearing {afterClearing}");
        Assert.Equal(SmallOffset, afterClearing, Precision);
    }

    [Theory]
    [MemberData(nameof(TlbAndRenko))]
    public void FutureOffsetShrinking_WhileTheViewIsAtTheRightEnd_PullsTheViewBackInsideTheNewBounds(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, LargeOffset);
        coordinator.Viewport.PanToLatest();
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        int blocks = BlockCount(coordinator);
        Assert.Equal((blocks - 1) + LargeOffset, coordinator.Viewport.VisibleEndUnit, Precision);
        double width = PreviousWidth(coordinator);

        vm.RequiredFutureOffset = 0;
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);

        string log = Describe("after the future offset shrank", vm, coordinator);
        AssertInsideTheScrollableRange(coordinator, vm, SmallOffset, log);
        Assert.Equal((blocks - 1) + SmallOffset, coordinator.Viewport.VisibleEndUnit, Precision);
        Assert.Equal(Math.Min(width, (blocks - 1) + SmallOffset), PreviousWidth(coordinator), Precision);
    }

    [Theory]
    [MemberData(nameof(TlbAndRenko))]
    public void BlockCountShrinkingWithTheSameSymbol_WhileTheViewIsAtTheRightEnd_PullsTheViewBackInsideTheNewBounds(ChartType chartType)
    {
        var vm = CreateViewModel(chartType, SwingingCandles.Create(ManyCandles));
        vm.RenkoSizingMode = ChartSizingMode.Fixed;
        vm.RenkoBrickSize = SmallBrick;
        var coordinator = new ChartDataCoordinator();
        coordinator.SyncEffectiveValues(vm);
        Refresh(vm, coordinator, SmallOffset);
        coordinator.Viewport.PanToLatest();
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        int blocksBefore = BlockCount(coordinator);

        // The size / line count changes while the view sits at the old right end; no re-adaptation request reaches the coordinator on this path.
        vm.ThreeLineBreakLineCount = ChartConstants.DefaultThreeLineBreakLineCount + 9;
        vm.RenkoBrickSize = LargeBrick;
        coordinator.SyncEffectiveValues(vm);
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);

        string log = Describe($"blocks {blocksBefore} -> {BlockCount(coordinator)}", vm, coordinator);
        Assert.True(BlockCount(coordinator) < blocksBefore, "The test needs fewer blocks than before. " + log);
        AssertInsideTheScrollableRange(coordinator, vm, SmallOffset, log);
    }

    [Theory]
    [MemberData(nameof(TlbAndRenko))]
    public void ViewInsideTheBounds_IsNotMovedByRepeatedSnapshots(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, LargeOffset);
        coordinator.Viewport.PanToLatest();
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        double start = coordinator.Viewport.VisibleStartUnit;
        double end = coordinator.Viewport.VisibleEndUnit;

        for (int i = 0; i < 5; i++)
        {
            coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
            Assert.Equal(start, coordinator.Viewport.VisibleStartUnit, Precision + 3);
            Assert.Equal(end, coordinator.Viewport.VisibleEndUnit, Precision + 3);
        }

        coordinator.ApplyPan(ControlBounds.Width / 4, ControlBounds.Width, BlockCount(coordinator), chartType, LargeOffset);
        double scrolledStart = coordinator.Viewport.VisibleStartUnit;
        double scrolledEnd = coordinator.Viewport.VisibleEndUnit;
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        Assert.Equal(scrolledStart, coordinator.Viewport.VisibleStartUnit, Precision + 3);
        Assert.Equal(scrolledEnd, coordinator.Viewport.VisibleEndUnit, Precision + 3);
    }

    private const int AddedCandles = 40;

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void TimeFrameSwitch_ToMoreBlocks_AnchorsToTheFutureEnd(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, FewCandles, SmallOffset);
        int blocksBefore = BlockCount(coordinator);
        double previousWidth = PreviousWidth(coordinator);

        vm.SelectedTimeFrame = TimeframeType.Weekly;
        Refresh(vm, coordinator, SmallOffset);
        vm.Candles = SwingingCandles.Create(ManyCandles);
        Refresh(vm, coordinator, SmallOffset);

        int blocks = BlockCount(coordinator);
        Assert.True(blocks > blocksBefore, "The test needs more blocks than before.");
        AssertAnchoredToTheFutureEnd(coordinator, vm, ExpectedWidth(previousWidth, blocks, SmallOffset), SmallOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void SymbolChangedBeforeTheCandles_DoesNotMoveTheView_AndTheNewCandlesAnchorIt(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, SmallOffset);
        coordinator.Viewport.ForceVisibleRange(LeftEdgeBeforeSwitch, LeftEdgeBeforeSwitch + NarrowWidth);
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        double start = coordinator.Viewport.VisibleStartUnit;
        double end = coordinator.Viewport.VisibleEndUnit;

        vm.Symbol = "BBB";
        Refresh(vm, coordinator, SmallOffset);

        Assert.Equal(start, coordinator.Viewport.VisibleStartUnit, Precision);
        Assert.Equal(end, coordinator.Viewport.VisibleEndUnit, Precision);

        vm.Candles = SwingingCandles.Create(FewCandles);
        Refresh(vm, coordinator, SmallOffset);

        AssertAnchoredToTheFutureEnd(coordinator, vm, ExpectedWidth(NarrowWidth, BlockCount(coordinator), SmallOffset), SmallOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void RefreshAddingBlocks_WhileTheViewIsAtTheRightEnd_FollowsTheNewestBlocks(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, SmallOffset);
        coordinator.Viewport.PanToLatest();
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        int blocksBefore = BlockCount(coordinator);
        double width = PreviousWidth(coordinator);

        vm.Candles = SwingingCandles.Create(ManyCandles + AddedCandles);
        Refresh(vm, coordinator, SmallOffset);

        Assert.True(BlockCount(coordinator) > blocksBefore, "The test needs more blocks than before.");
        AssertAnchoredToTheFutureEnd(coordinator, vm, width, SmallOffset);
        AssertPanToTheFutureChangesNothing(coordinator, chartType, BlockCount(coordinator), SmallOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void RefreshAddingBlocks_WhileTheUserScrolledLeft_DoesNotMoveTheView(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, SmallOffset);
        coordinator.Viewport.ForceVisibleRange(LeftEdgeBeforeSwitch, LeftEdgeBeforeSwitch + NarrowWidth);
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        int blocksBefore = BlockCount(coordinator);
        double start = coordinator.Viewport.VisibleStartUnit;
        double end = coordinator.Viewport.VisibleEndUnit;

        vm.Candles = SwingingCandles.Create(ManyCandles + AddedCandles);
        Refresh(vm, coordinator, SmallOffset);

        Assert.True(BlockCount(coordinator) > blocksBefore, "The test needs more blocks than before.");
        Assert.Equal(start, coordinator.Viewport.VisibleStartUnit, Precision);
        Assert.Equal(end, coordinator.Viewport.VisibleEndUnit, Precision);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void RefreshAddingBlocksAndRaisingTheFutureOffset_ShiftsByTheAddedBlocksOnly(ChartType chartType)
    {
        var (vm, coordinator) = Arrange(chartType, ManyCandles, SmallOffset);
        coordinator.Viewport.PanToLatest();
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        int blocksBefore = BlockCount(coordinator);
        double endBefore = coordinator.Viewport.VisibleEndUnit;

        vm.Candles = SwingingCandles.Create(ManyCandles + AddedCandles);
        Refresh(vm, coordinator, LargeOffset);

        int blocks = BlockCount(coordinator);
        Assert.True(blocks > blocksBefore, "The test needs more blocks than before.");
        Assert.Equal(endBefore + (blocks - blocksBefore), coordinator.Viewport.VisibleEndUnit, Precision);
        Assert.True(coordinator.Viewport.VisibleEndUnit <= (blocks - 1) + LargeOffset + BoundTolerance);
        Assert.Equal(blocks - 1, coordinator.CurrentSnapshot.EndIndex);
    }

    [Fact]
    public void SymbolSwitch_ThroughASeriesWithoutBlocks_AndBack_AnchorsAgain()
    {
        var (vm, coordinator) = Arrange(ChartType.ThreeLineBreak, ManyCandles, SmallOffset);
        double previousWidth = PreviousWidth(coordinator);
        var start = new DateTime(2024, 1, 1);
        var flat = Enumerable.Range(0, 5).Select(i => new CoreCandleData(start.AddDays(i), 100m, 100m, 100m, 100m, 1)).ToArray();

        SwitchSymbol(vm, coordinator, "XXX", flat, SmallOffset);
        Assert.Equal(0, BlockCount(coordinator));

        SwitchSymbol(vm, coordinator, "AAA", SwingingCandles.Create(ManyCandles + AddedCandles), SmallOffset);

        AssertAnchoredToTheFutureEnd(coordinator, vm, ExpectedWidth(previousWidth, BlockCount(coordinator), SmallOffset), SmallOffset);
    }

    [Theory]
    [MemberData(nameof(IndexCharts))]
    public void TypeTransitionFromATimeSeries_AfterSymbolSwitchesThere_ShowsTheFullRangeAndIsNotAnchoredAgain(ChartType chartType)
    {
        var vm = CreateViewModel(ChartType.Candlestick, SwingingCandles.Create(ManyCandles));
        var coordinator = new ChartDataCoordinator();
        Refresh(vm, coordinator, LargeOffset);
        SwitchSymbol(vm, coordinator, "BBB", SwingingCandles.Create(FewCandles), LargeOffset);

        vm.ChartType = chartType;
        coordinator.OnViewModelPropertyChanged(nameof(ChartViewModel.ChartType), vm);
        Refresh(vm, coordinator, LargeOffset);

        int blocks = BlockCount(coordinator);
        double start = coordinator.Viewport.VisibleStartUnit;
        double end = coordinator.Viewport.VisibleEndUnit;
        Assert.Equal(0d, start, Precision);
        Assert.Equal(Math.Max(1, blocks), end, Precision);

        Refresh(vm, coordinator, LargeOffset);
        Assert.Equal(start, coordinator.Viewport.VisibleStartUnit, Precision);
        Assert.Equal(end, coordinator.Viewport.VisibleEndUnit, Precision);
    }

    [Fact]
    public void Kagi_SymbolSwitch_IsNotTouchedByTheIndexChartAnchoring()
    {
        // Characterization (owner decision U-1 = A): Kagi manages its own view and keeps it on a symbol switch, exactly as before the anchoring of the other index charts.
        var (vm, coordinator) = Arrange(ChartType.Kagi, ManyCandles, SmallOffset);
        coordinator.Viewport.ForceVisibleRange(LeftEdgeBeforeSwitch, LeftEdgeBeforeSwitch + NarrowWidth);
        coordinator.UpdateSnapshot(vm, ControlBounds, suppressMessages: true);
        double start = coordinator.Viewport.VisibleStartUnit;
        double end = coordinator.Viewport.VisibleEndUnit;

        SwitchSymbol(vm, coordinator, "BBB", SwingingCandles.Create(FewCandles), SmallOffset);

        Assert.Equal(start, coordinator.Viewport.VisibleStartUnit, Precision);
        Assert.Equal(end, coordinator.Viewport.VisibleEndUnit, Precision);
    }
}
