using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Avalonia.Tests.Views;

[Collection("LocalizationSharedState")]
public sealed class ChartDataCoordinatorRangeShrinkTests(ITestOutputHelper output)
{
    private static readonly Rect Bounds = new(0, 0, 1200, 700);
    internal static readonly TimeSpan TimeoutLimit = TimeSpan.FromSeconds(15);
    internal const int ThreeYears = 720;
    internal const int SixMonths = 120;

    internal static ChartViewModel CreateChart(IReadOnlyList<CandleData> history, IDispatcherService? dispatcher = null)
    {
        var data = new SpyDataService((_, _, count) =>
            Task.FromResult<IReadOnlyList<CandleData>>(history.TakeLast(count).ToArray()));
        return CreateChart(data, dispatcher ?? new SynchronousDispatcherService());
    }

    private static ChartViewModel CreateChart(SpyDataService data, IDispatcherService dispatcher)
    {
        return new ChartViewModel(data, new DialogService(), null!,
            new MockStockAnalyzerSettings(), new TimeFrameManager(data), null!,
            new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(),
            dispatcher, null!, new StockAnalyzer.Core.Services.Analysis.AnalysisPipelineService(),
            messenger: new StrongReferenceMessenger());
    }

    [Fact]
    public async Task ThreeYearsToSixMonths_ShowsNewestOnFirstReadySnapshot()
    {
        using var vm = CreateChart(SpyDataService.GenerateCandles(ThreeYears, TimeFrame.D1));
        var chart = new ChartDataCoordinator();
        var trace = new List<string>();
        var lists = new List<object>();
        int requested = 0;
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void Record(string name)
        {
            int id = lists.FindIndex(x => ReferenceEquals(x, vm.Candles));
            if (id < 0) { id = lists.Count; lists.Add(vm.Candles); }
            trace.Add(FormattableString.Invariant($"{trace.Count} {name} {vm.Symbol}/{vm.SelectedTimeFrame} request={requested} cap={vm.MaxCandleCount} list={id} count={vm.Candles.Count} rev={vm.DataRevision} loading={vm.IsLoading} bounds={chart.Viewport.VisibleStartUnit:R}..{chart.Viewport.VisibleEndUnit:R}"));
        }
        // Observe real publications and replay the bulk completion route of ChartBaseControl.
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(vm.Candles) or nameof(vm.MaxCandleCount) or nameof(vm.IsLoading))
                Record(e.PropertyName);
            if (e.PropertyName != nameof(vm.IsLoading) || vm.IsLoading) return;
            chart.SyncEffectiveValues(vm);
            if (vm.Candles.Count > 0) chart.ResetView(vm.Candles.Count);
            Record("ResetView");
            chart.UpdateSnapshot(vm, Bounds, true);
            Record("UpdateSnapshot");
            ready.TrySetResult();
        };
        foreach (int cap in new[] { ThreeYears, SixMonths })
        {
            requested = cap;
            ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.SetCandleCountCommand.Execute(cap.ToString(CultureInfo.InvariantCulture));
            await ready.Task.WaitAsync(TimeoutLimit);
            Assert.Equal(cap, vm.Candles.Count);
        }

        AssertDailyBounds(vm, chart, 1);
        double width = chart.Transform.ViewportWidth;
        var xs = vm.Candles.Select(c => chart.Transform.GetXFromTime(c.Timestamp)).ToArray();
        string report = string.Join(Environment.NewLine, trace) +
            FormattableString.Invariant($"\nX={xs.Min()}..{xs.Max()} W={width} requestedOffset={vm.RequiredFutureOffset}");
        output.WriteLine(report);
        Assert.NotEmpty(chart.CurrentSnapshot.Candles);
        Assert.All(xs, x => Assert.True(double.IsFinite(x)));
        Assert.True(xs.Any(x => x >= 0 && x <= width), report);
        Assert.InRange(xs[^1], 0, width);
        AssertFresh(vm, chart);
    }

    [Theory]
    [InlineData(TimeframeType.Weekly, false)]
    [InlineData(TimeframeType.Monthly, false)]
    [InlineData(TimeframeType.Weekly, true)]
    [InlineData(TimeframeType.Monthly, true)]
    public async Task ReturnToDaily_FitsFirstSnapshotWithoutScrolling(TimeframeType from, bool intermediate)
    {
        var history = SpyDataService.GenerateCandles(ThreeYears * 6, TimeFrame.D1)
            .Where(c => c.Time.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).ToArray();
        var dispatcher = new QueuedDispatcherService { HasAccess = false };
        using var vm = CreateChart(history, dispatcher);
        var initial = NextCompletion(vm, new ChartDataCoordinator());
        vm.MaxCandleCount = SixMonths;
        vm.SelectedTimeFrame = from;
        await dispatcher.RunUntilAsync(initial.Task, TimeoutLimit);
        Assert.Equal(SixMonths, vm.Candles.Count);
        vm.SetManualYRange(50m, 5000m);
        var chart = new ChartDataCoordinator();
        void Refresh() => chart.UpdateSnapshot(vm, Bounds, true);
        Refresh();
        var oldBars = vm.Candles;
        var oldStart = chart.Viewport.VisibleStartUnit;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (intermediate && e.PropertyName == nameof(vm.Candles) && vm.IsLoading)
                Refresh();
            if (e.PropertyName != nameof(vm.IsLoading) || vm.IsLoading) return;
            chart.SyncEffectiveValues(vm);
            chart.ResetView(vm.Candles.Count);
            Refresh();
            ready.TrySetResult();
        };
        vm.SelectedTimeFrame = TimeframeType.Daily;
        if (intermediate)
        {
            Refresh();
            Assert.Same(oldBars, vm.Candles);
            Assert.Equal(oldStart, chart.Viewport.VisibleStartUnit);
        }
        await dispatcher.RunUntilAsync(ready.Task, TimeoutLimit);
        Assert.NotSame(oldBars, vm.Candles);
        Assert.Equal(SixMonths, vm.Candles.Count);
        AssertDailyBounds(vm, chart, 1);
        var first = vm.Candles[0].Timestamp;
        double actualX = chart.Transform.GetXFromTime(first);
        output.WriteLine(FormattableString.Invariant($"{from} -> Daily: first X={actualX:R}, width={chart.Transform.ViewportWidth}"));
        AssertFresh(vm, chart);
        Assert.True(vm.IsManualYScale);
        Assert.Equal(50m, vm.ManualMinPrice);
        Assert.Equal(5000m, vm.ManualMaxPrice);
        chart.ApplyZoom(1, 0.5, vm.Candles.Count);
        Assert.True(chart.ApplyPan(1, chart.Viewport.ScreenBounds.Width, vm.Candles.Count));
        var start = chart.Viewport.VisibleStartUnit;
        Refresh();
        Assert.Equal(start, chart.Viewport.VisibleStartUnit);
    }

    [Theory]
    [InlineData(TimeframeType.Daily)]
    [InlineData(TimeframeType.Weekly)]
    public async Task QueuedPublication_OnlyLatestRequestReachesChart(TimeframeType from)
    {
        var dispatcher = new QueuedDispatcherService { HasAccess = false };
        var history = SpyDataService.GenerateCandles(ThreeYears * 6, TimeFrame.D1);
        var endpoints = new List<DateTime>();
        var published = new List<DateTime>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var successor = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var data = new SpyDataService(async (symbol, frame, count) =>
        {
            // The loader serializes fetches. Separate their endpoints by more than a week.
            var rows = history.SkipLast((2 - endpoints.Count) * 14).TakeLast(count).ToArray();
            endpoints.Add(rows[^1].Time);
            output.WriteLine(FormattableString.Invariant($"fetch {symbol}/{frame} count={count} last={rows[^1].Time:O}"));
            if (endpoints.Count == 3) successor.TrySetResult();
            if (endpoints.Count == 2)
            {
                started.TrySetResult();
                await release.Task;
            }
            output.WriteLine(FormattableString.Invariant($"returned last={rows[^1].Time:O}"));
            return rows;
        });
        using var vm = CreateChart(data, dispatcher);
        var chart = new ChartDataCoordinator();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(vm.Candles) || vm.Candles.Count == 0) return;
            published.Add(vm.Candles[^1].Timestamp);
            output.WriteLine(FormattableString.Invariant($"published last={published[^1]:O}"));
        };
        var first = NextCompletion(vm, chart);
        vm.MaxCandleCount = from == TimeframeType.Daily ? ThreeYears : SixMonths;
        vm.SelectedTimeFrame = from;
        await dispatcher.RunUntilAsync(first.Task, TimeoutLimit);
        Assert.Single(published);
        var original = vm.Candles;
        var revision = vm.DataRevision;
        var left = chart.Viewport.VisibleStartUnit;
        // An explicit refresh of unchanged settings completes but stays queued.
        var stale = vm.LoadDataAsync();
        try
        {
            await started.Task.WaitAsync(TimeoutLimit);
            dispatcher.RunAll();
            Assert.True(vm.IsLoading);
        }
        finally { release.TrySetResult(); }
        await stale.WaitAsync(TimeoutLimit);
        var latest = NextCompletion(vm, chart);
        if (from == TimeframeType.Daily) vm.MaxCandleCount = SixMonths;
        else vm.SelectedTimeFrame = TimeframeType.Daily;
        chart.UpdateSnapshot(vm, Bounds, true);
        Assert.Same(original, vm.Candles);
        Assert.Equal(left, chart.Viewport.VisibleStartUnit);
        // Do not drain the stale completion until the successor owns the load sequence.
        await successor.Task.WaitAsync(TimeoutLimit);
        await dispatcher.RunUntilAsync(latest.Task, TimeoutLimit);
        Assert.False(vm.IsLoading);
        Assert.Equal(3, endpoints.Distinct().Count());
        Assert.Equal(2, published.Count);
        Assert.DoesNotContain(endpoints[1], published);
        Assert.Equal(endpoints[2], published[1]);
        Assert.NotSame(original, vm.Candles);
        Assert.Equal(revision + 1, vm.DataRevision);
        Assert.Equal(SixMonths, vm.Candles.Count);
        AssertDailyBounds(vm, chart, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedPublication_CancelledFetchThenCompletionPreservesOrFitsWidth(bool fail)
    {
        var dispatcher = new QueuedDispatcherService { HasAccess = false };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var successor = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var data = new SpyDataService(async (_, _, count) =>
        {
            if (count == 240)
            {
                started.TrySetResult();
                await release.Task;
            }
            if (count == SixMonths)
            {
                successor.TrySetResult();
                if (fail) throw new InvalidOperationException("Controlled load failure");
            }
            return SpyDataService.GenerateCandles(count, TimeFrame.D1);
        });
        using var vm = CreateChart(data, dispatcher);
        var original = new ChartDataCoordinator();
        var first = NextCompletion(vm, original);
        vm.MaxCandleCount = ThreeYears;
        await dispatcher.RunUntilAsync(first.Task, TimeoutLimit);
        var bars = vm.Candles;
        var revision = vm.DataRevision;
        var chart = new ChartDataCoordinator();
        var viewport = chart.Viewport;
        var ready = NextCompletion(vm, chart);
        double start, end;
        int scaleChanges = 0;
        void CountScaleChanges(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(viewport.PixelsPerUnit)) scaleChanges++;
        }
        try
        {
            vm.MaxCandleCount = 240;
            await started.Task.WaitAsync(TimeoutLimit);
            dispatcher.RunAll();
            Assert.True(vm.IsLoading);
            chart.UpdateSnapshot(vm, Bounds, true);
            chart.ApplyZoom(1, 0.5, bars.Count);
            Assert.True(chart.ApplyPan(1, viewport.ScreenBounds.Width, bars.Count));
            chart.UpdateSnapshot(vm, Bounds, true);
            start = viewport.VisibleStartUnit;
            end = viewport.VisibleEndUnit;
            Assert.True(end < viewport.FutureEndUnit);
            viewport.PropertyChanged += CountScaleChanges;
            vm.MaxCandleCount = SixMonths;
        }
        finally { release.TrySetResult(); }
        await successor.Task.WaitAsync(TimeoutLimit);
        await dispatcher.RunUntilAsync(ready.Task, TimeoutLimit);
        chart.UpdateSnapshot(vm, Bounds, true);
        viewport.PropertyChanged -= CountScaleChanges;
        Assert.Equal(fail ? 0 : 1, scaleChanges);
        Assert.False(vm.IsLoading);
        Assert.Equal(3, data.CallCount);
        if (fail)
        {
            Assert.Same(bars, vm.Candles);
            Assert.Equal(revision, vm.DataRevision);
            Assert.Equal(viewport.FutureEndUnit, viewport.VisibleEndUnit);
            Assert.True(viewport.VisibleStartUnit > start);
            Assert.Equal(end - start, viewport.VisibleEndUnit - viewport.VisibleStartUnit);
        }
        else
        {
            Assert.Equal(revision + 1, vm.DataRevision);
            Assert.Equal(SixMonths, vm.Candles.Count);
            AssertDailyBounds(vm, chart, 1);
        }
        chart.ApplyZoom(1, 0.5, vm.Candles.Count);
        var moved = (viewport.VisibleStartUnit, viewport.VisibleEndUnit);
        chart.UpdateSnapshot(vm, Bounds, true);
        Assert.Equal(moved, (viewport.VisibleStartUnit, viewport.VisibleEndUnit));
    }

    [Fact]
    public void QueuedDispatcher_AccessIsScopedToDrainEvenOnFailure()
    {
        var dispatcher = new QueuedDispatcherService { HasAccess = false };
        Assert.Throws<InvalidOperationException>(dispatcher.VerifyAccess);
        dispatcher.Post(() =>
        {
            Assert.True(dispatcher.CheckAccess());
            dispatcher.VerifyAccess();
            dispatcher.Post(dispatcher.VerifyAccess);
            dispatcher.RunAll();
            dispatcher.VerifyAccess();
            throw new ArgumentException();
        });
        Assert.Throws<ArgumentException>(dispatcher.RunAll);
        Assert.False(dispatcher.CheckAccess());
        Assert.Throws<InvalidOperationException>(dispatcher.VerifyAccess);
    }

    private static TaskCompletionSource NextCompletion(ChartViewModel vm, ChartDataCoordinator chart)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(vm.IsLoading) || vm.IsLoading) return;
            vm.PropertyChanged -= OnChanged;
            chart.SyncEffectiveValues(vm);
            if (vm.Candles.Count > 0) chart.ResetView(vm.Candles.Count);
            chart.UpdateSnapshot(vm, Bounds, true);
            ready.TrySetResult();
        }
        vm.PropertyChanged += OnChanged;
        return ready;
    }

    [Theory]
    [InlineData(TimeframeType.Daily, ThreeYears)]
    [InlineData(TimeframeType.Weekly, SixMonths)]
    [InlineData(TimeframeType.Monthly, SixMonths)]
    [InlineData(TimeframeType.Daily, 90)]
    public async Task LateJoin_UsesPublishedSourceWhileNextFetchIsBlocked(TimeframeType from, int available)
    {
        var history = SpyDataService.GenerateCandles(available == 90 ? available : ThreeYears * 6, TimeFrame.D1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var data = new SpyDataService(async (_, _, count) =>
        {
            if (count == SixMonths)
            {
                started.TrySetResult();
                await release.Task;
            }
            return history.TakeLast(count).ToArray();
        });
        using var vm = CreateChart(data, new SynchronousDispatcherService());
        var original = new ChartDataCoordinator();
        var first = NextCompletion(vm, original);
        vm.MaxCandleCount = from == TimeframeType.Daily ? ThreeYears : SixMonths;
        vm.SelectedTimeFrame = from;
        await first.Task.WaitAsync(TimeoutLimit);
        var bars = vm.Candles;
        Assert.Equal(available, bars.Count);
        var late = new ChartDataCoordinator();
        var ready = NextCompletion(vm, late);
        double width;
        try
        {
            if (from == TimeframeType.Daily) vm.MaxCandleCount = SixMonths;
            else vm.SelectedTimeFrame = TimeframeType.Daily;
            await started.Task.WaitAsync(TimeoutLimit);
            Assert.True(vm.IsLoading);
            Assert.Same(bars, vm.Candles);
            late.UpdateSnapshot(vm, Bounds, true);
            late.ApplyZoom(1, 0.5, bars.Count);
            width = late.Viewport.VisibleEndUnit - late.Viewport.VisibleStartUnit;
            output.WriteLine(FormattableString.Invariant($"{from} old={bars.Count} requested={vm.SelectedTimeFrame}/{vm.MaxCandleCount} width={width:R}"));
        }
        finally { release.TrySetResult(); }
        await ready.Task.WaitAsync(TimeoutLimit);
        Assert.Equal(2, data.CallCount);
        Assert.NotSame(bars, vm.Candles);
        Assert.Equal(Math.Min(available, SixMonths), vm.Candles.Count);
        if (available < SixMonths)
            Assert.Equal(width, late.Viewport.VisibleEndUnit - late.Viewport.VisibleStartUnit);
        else
        {
            AssertDailyBounds(vm, late, 1);
            AssertFresh(vm, late);
        }
    }

    private static void AssertDailyBounds(ChartViewModel vm, ChartDataCoordinator chart, int futureDays)
        => AssertDailyBounds(vm, chart.Viewport.VisibleStartUnit, chart.Viewport.VisibleEndUnit, futureDays);

    internal static void AssertDailyBounds(ChartViewModel vm, double left, double right, int futureDays)
    {
        Assert.Equal(TimeframeType.Daily, vm.SelectedTimeFrame);
        double start = vm.Candles[0].Timestamp.AddDays(-1).Ticks;
        double end = vm.Candles[^1].Timestamp.AddDays(futureDays).Ticks;
        Assert.InRange(left, Math.BitDecrement(start), Math.BitIncrement(start));
        Assert.InRange(right, Math.BitDecrement(end), Math.BitIncrement(end));
    }

    [Theory]
    [InlineData("chart", TimeframeType.Daily)]
    [InlineData("empty", TimeframeType.Daily)]
    [InlineData("comparison", TimeframeType.Daily)]
    [InlineData("chart", TimeframeType.Weekly)]
    [InlineData("empty", TimeframeType.Monthly)]
    [InlineData("comparison", TimeframeType.Weekly)]
    public async Task ReentryWithSameList_PreservesNextFit(string route, TimeframeType from)
    {
        var dispatcher = new QueuedDispatcherService { HasAccess = false };
        using var vm = CreateChart(SpyDataService.GenerateCandles(ThreeYears * 6, TimeFrame.D1), dispatcher);
        var initial = NextCompletion(vm, new ChartDataCoordinator());
        vm.MaxCandleCount = from == TimeframeType.Daily ? ThreeYears : SixMonths;
        vm.SelectedTimeFrame = from;
        await dispatcher.RunUntilAsync(initial.Task, TimeoutLimit);
        var chart = new ChartDataCoordinator();
        void Refresh() => chart.UpdateSnapshot(vm, Bounds, true);
        Refresh();
        var bars = vm.Candles;
        chart.ApplyZoom(1, 0.5, bars.Count);
        Refresh();
        var zoomedStart = chart.Viewport.VisibleStartUnit;
        switch (route)
        {
            case "chart":
                vm.ChartType = ChartType.Line;
                break;
            case "empty":
                vm.Candles = Array.Empty<CoreCandleData>();
                Refresh();
                vm.Candles = bars;
                break;
            case "comparison":
                vm.IsSameAxisComparisonEnabled = true;
                Refresh();
                vm.IsSameAxisComparisonEnabled = false;
                break;
        }
        Refresh();
        Assert.Same(bars, vm.Candles);
        // The existing empty-to-loaded path initializes its own viewport.
        if (route != "empty") Assert.Equal(zoomedStart, chart.Viewport.VisibleStartUnit);
        var completion = NextCompletion(vm, chart);
        if (from == TimeframeType.Daily) vm.MaxCandleCount = SixMonths;
        else vm.SelectedTimeFrame = TimeframeType.Daily;
        Refresh();
        Assert.Same(bars, vm.Candles);
        await dispatcher.RunUntilAsync(completion.Task, TimeoutLimit);
        Assert.NotSame(bars, vm.Candles);
        Assert.Equal(SixMonths, vm.Candles.Count);
        AssertDailyBounds(vm, chart, 1);
        chart.ApplyZoom(1, 0.5, vm.Candles.Count);
        Assert.True(chart.ApplyPan(1, chart.Viewport.ScreenBounds.Width, vm.Candles.Count));
        double moved = chart.Viewport.VisibleStartUnit;
        Refresh();
        Assert.Equal(moved, chart.Viewport.VisibleStartUnit);
    }

    private static void AssertFresh(ChartViewModel vm, ChartDataCoordinator chart)
    {
        var fresh = new ChartDataCoordinator();
        fresh.UpdateSnapshot(vm, Bounds, true);
        Assert.Equal(fresh.CurrentSnapshot.StartIndex, chart.CurrentSnapshot.StartIndex);
        Assert.Equal(fresh.VisibleCandleCount, chart.VisibleCandleCount);
        Assert.Equal(fresh.CurrentSnapshot.Candles.Select(c => c.Timestamp),
            chart.CurrentSnapshot.Candles.Select(c => c.Timestamp));
        Assert.Equal(fresh.Viewport.VisibleStartUnit, chart.Viewport.VisibleStartUnit);
        Assert.Equal(fresh.Viewport.VisibleEndUnit, chart.Viewport.VisibleEndUnit);
        Assert.True(double.IsFinite(chart.Viewport.PixelsPerUnit) && chart.Viewport.PixelsPerUnit > 0);
        double previous = double.NegativeInfinity;
        foreach (var candle in vm.Candles)
        {
            double expected = fresh.Transform.GetXFromTime(candle.Timestamp);
            double actual = chart.Transform.GetXFromTime(candle.Timestamp);
            Assert.True(double.IsFinite(actual));
            Assert.Equal(expected, actual, 6);
            Assert.InRange(expected, 0, fresh.Transform.ViewportWidth);
            Assert.InRange(actual, 0, chart.Transform.ViewportWidth);
            Assert.True(actual > previous);
            previous = actual;
        }
    }

    [Theory]
    [InlineData(ChartType.Candlestick, 1)]
    [InlineData(ChartType.HeikinAshi, 26)]
    [InlineData(ChartType.Line, 100)]
    [InlineData(ChartType.OHLCBar, 1)]
    [InlineData(ChartType.Dot, 26)]
    [InlineData(ChartType.Area, 100)]
    public async Task ShrinkOverridesZoomOnceAndPreservesManualY(ChartType type, int offset)
    {
        var history = SpyDataService.GenerateCandles(ThreeYears, TimeFrame.D1)
            .Where(c => c.Time.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).ToArray();
        var dispatcher = new QueuedDispatcherService { HasAccess = false };
        using var vm = CreateChart(history, dispatcher);
        vm.ChartType = type;
        var initial = NextCompletion(vm, new ChartDataCoordinator());
        vm.MaxCandleCount = 240;
        await dispatcher.RunUntilAsync(initial.Task, TimeoutLimit);
        Assert.Equal(240, vm.Candles.Count);
        var chart = new ChartDataCoordinator();
        void Refresh() => chart.UpdateSnapshot(vm, Bounds, true);
        vm.RequiredFutureOffset = offset;
        vm.SetManualYRange(50m, 900m);
        Assert.True(vm.IsManualYScale);
        var revision = vm.ManualScaleRevision;
        void AssertManual()
        {
            Assert.True(vm.IsManualYScale);
            Assert.Equal(50m, vm.ManualMinPrice);
            Assert.Equal(900m, vm.ManualMaxPrice);
            Assert.Equal(revision, vm.ManualScaleRevision);
            Assert.Equal(50m, chart.CurrentSnapshot.MinPrice);
            Assert.Equal(900m, chart.CurrentSnapshot.MaxPrice);
        }
        Refresh();
        var viewport = chart.Viewport;
        double width = viewport.ScreenBounds.Width;
        chart.ApplyZoom(1, 1, vm.Candles.Count, type);
        Assert.True(chart.ApplyPan(1, width, vm.Candles.Count, type));
        Refresh();
        AssertManual();
        double oldDuration = viewport.VisibleEndUnit - viewport.VisibleStartUnit;
        Assert.InRange(chart.Transform.GetXFromTime(vm.Candles[^1].Timestamp), 0, width);
        var ready = NextCompletion(vm, chart);
        vm.MaxCandleCount = 60;
        Refresh(); // cap notification with the old list
        Assert.Equal(240, vm.Candles.Count);
        await dispatcher.RunUntilAsync(ready.Task, TimeoutLimit);
        Assert.Equal(60, vm.Candles.Count);
        vm.RequiredFutureOffset = offset;
        Refresh();
        AssertManual();
        Assert.NotEqual(oldDuration, viewport.VisibleEndUnit - viewport.VisibleStartUnit);
        AssertDailyBounds(vm, chart, offset);
        AssertFresh(vm, chart);

        (double, double) Edges() => (viewport.VisibleStartUnit, viewport.VisibleEndUnit);
        void AssertStable()
        {
            var edges = Edges();
            Refresh();
            Refresh();
            Assert.Equal(edges, Edges());
            AssertManual();
        }
        var fitted = Edges();
        chart.ApplyZoom(1, 0.5, vm.Candles.Count, type);
        Assert.NotEqual(fitted, Edges());
        AssertStable();
        Assert.True(chart.ApplyPan(1, width, vm.Candles.Count, type));
        AssertStable();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(87)]
    [InlineData(SixMonths)]
    public async Task PendingFitSurvivesLoadingAndMissingLayout(int available)
    {
        using var vm = CreateChart(SpyDataService.GenerateCandles(ThreeYears, TimeFrame.D1));
        vm.MaxCandleCount = ThreeYears;
        await vm.LoadDataAsync();
        var chart = new ChartDataCoordinator();
        var other = new ChartDataCoordinator();
        chart.UpdateSnapshot(vm, Bounds, true);
        other.UpdateSnapshot(vm, Bounds, true);
        vm.MaxCandleCount = 240;
        vm.MaxCandleCount = SixMonths;
        await vm.LoadDataAsync();
        Assert.Equal(SixMonths, vm.Candles.Count);
        vm.IsLoading = true;
        vm.Candles = vm.Candles.TakeLast(available).ToArray();
        double oldStart = chart.Viewport.VisibleStartUnit;
        chart.UpdateSnapshot(vm, Bounds, true);
        Assert.Equal(oldStart, chart.Viewport.VisibleStartUnit);
        vm.IsLoading = false;
        chart.ResetView(available);
        chart.UpdateSnapshot(vm, default, true);
        chart.UpdateSnapshot(vm, Bounds, true);
        AssertDailyBounds(vm, chart, 1);
        AssertFresh(vm, chart);
        other.UpdateSnapshot(vm, Bounds, true);
        AssertDailyBounds(vm, other, 1);
        AssertFresh(vm, other);
    }

    [Fact]
    public async Task BackgroundTruncationAndUnchangedShortHistoryPreserveZoom()
    {
        using var vm = CreateChart(SpyDataService.GenerateCandles(90, TimeFrame.D1));
        await vm.LoadDataAsync();
        var chart = new ChartDataCoordinator();
        void Refresh() => chart.UpdateSnapshot(vm, Bounds, true);
        Refresh();
        chart.ApplyZoom(1, 0.5, vm.Candles.Count);
        Refresh();
        var start = chart.Viewport.VisibleStartUnit;
        vm.MaxCandleCount = SixMonths;
        await vm.LoadDataAsync();
        Refresh();
        Assert.Equal(90, vm.Candles.Count);
        Assert.Equal(start, chart.Viewport.VisibleStartUnit);
        await vm.LoadDataAsync();
        Refresh();
        Assert.Equal(start, chart.Viewport.VisibleStartUnit);
        vm.Candles = vm.Candles.TakeLast(60).ToArray();
        Refresh();
        Assert.Equal(start, chart.Viewport.VisibleStartUnit);
        vm.MaxCandleCount = ThreeYears;
        await vm.LoadDataAsync();
        Refresh();
        Assert.Equal(start, chart.Viewport.VisibleStartUnit);
    }

    [Fact]
    public async Task EmptyPublicationClearsPendingFitBeforeTheNextSeries()
    {
        using var vm = CreateChart(SpyDataService.GenerateCandles(ThreeYears, TimeFrame.D1));
        await vm.LoadDataAsync();
        var chart = new ChartDataCoordinator();
        chart.UpdateSnapshot(vm, Bounds, true);
        vm.MaxCandleCount = SixMonths;
        await vm.LoadDataAsync();
        vm.IsLoading = true;
        chart.UpdateSnapshot(vm, Bounds, true);
        var bars = vm.Candles;
        vm.Candles = Array.Empty<CoreCandleData>();
        chart.UpdateSnapshot(vm, Bounds, true);
        Assert.Empty(chart.CurrentSnapshot.Candles);
        vm.Candles = bars;
        chart.UpdateSnapshot(vm, Bounds, true);
        chart.ApplyZoom(1, 0.5, bars.Count);
        double start = chart.Viewport.VisibleStartUnit;
        vm.IsLoading = false;
        chart.UpdateSnapshot(vm, Bounds, true);
        Assert.Equal(start, chart.Viewport.VisibleStartUnit);
    }

    [Theory]
    [InlineData("symbol")]
    [InlineData("timeframe")]
    [InlineData("owner")]
    [InlineData("comparison")]
    public async Task SourceChangesDoNotConsumeRangeFit(string change)
    {
        var data = SpyDataService.GenerateCandles(ThreeYears, TimeFrame.D1);
        using var original = CreateChart(data);
        using var replacement = CreateChart(data);
        await original.LoadDataAsync();
        var chart = new ChartDataCoordinator();
        chart.UpdateSnapshot(original, Bounds, true);
        chart.ApplyZoom(1, 0.5, original.Candles.Count);
        var vm = original;
        switch (change)
        {
            case "symbol": vm.Symbol = "MSFT"; break;
            case "timeframe": vm.SelectedTimeFrame = TimeframeType.Weekly; break;
            case "owner": vm = replacement; break;
            case "comparison": vm.IsSameAxisComparisonEnabled = true; break;
        }
        // The new symbol/frame can be visible while the previous list is still bound.
        if (vm == original) chart.UpdateSnapshot(vm, Bounds, true);
        double start = chart.Viewport.VisibleStartUnit;
        vm.MaxCandleCount = SixMonths;
        await vm.LoadDataAsync();
        Assert.InRange(vm.Candles.Count, 1, SixMonths);
        chart.UpdateSnapshot(vm, Bounds, true);
        Assert.Equal(start, chart.Viewport.VisibleStartUnit);
    }
}

[Collection("MessengerSharedState")]
public sealed class ChartControlRangeShrinkTests
{
    private const int ShortRange = ChartDataCoordinatorRangeShrinkTests.SixMonths;

    private sealed class ObservedChart : ChartBaseControl
    {
        public override void Render(global::Avalonia.Media.DrawingContext context)
        {
            base.Render(context);
            // Identify the completed publication in the compositor bitmap, outside the price plot.
            if (ViewModel is { IsLoading: false } vm && vm.PublishedRange is { } source)
                context.FillRectangle(source.Frame == TimeframeType.Monthly ? global::Avalonia.Media.Brushes.Red :
                    source.Cap == ShortRange ? global::Avalonia.Media.Brushes.Lime :
                    global::Avalonia.Media.Brushes.Blue, new Rect(0, 0, 4, 4));
        }
    }

    [AvaloniaTheory]
    [InlineData(ChartDataCoordinatorRangeShrinkTests.ThreeYears, false, false)]
    [InlineData(ChartDataCoordinatorRangeShrinkTests.ThreeYears, true, false)]
    [InlineData(240, false, false)]
    [InlineData(ShortRange, false, true)]
    [InlineData(ShortRange, true, true)]
    [InlineData(ChartDataCoordinatorRangeShrinkTests.ThreeYears, true, true)]
    public async Task ShorterRangePaintsCandlesWithoutInput(int initial, bool navigate, bool monthly)
    {
        var history = SpyDataService.GenerateCandles(monthly ? ChartDataCoordinatorRangeShrinkTests.ThreeYears * 6 : initial, TimeFrame.D1);
        // The navigation case also spans real weekend gaps, starting on a Monday.
        if (navigate)
            history = history.Select((c, i) => c with { Timestamp = c.Timestamp.AddDays(2 * (i / 5)) }).ToArray();
        using var vm = ChartDataCoordinatorRangeShrinkTests.CreateChart(history, new DispatcherService());
        // A distinct opaque body color distinguishes the price layer from grid lines and labels.
        vm.BullishColor = new(1, 300, 1, 1);
        var chart = new ObservedChart { ViewModel = vm };
        var window = new Window { Width = 1200, Height = 700, Content = chart };
        try
        {
            window.Show();
            var transitions = monthly
                ? new[] { TimeframeType.Monthly, TimeframeType.Daily, TimeframeType.Monthly, TimeframeType.Daily }
                : new[] { TimeframeType.Daily, TimeframeType.Daily };
            for (int i = 0; i < transitions.Length; i++)
            {
                int cap = i == 0 || monthly ? initial : ShortRange;
                var target = transitions[i];
                if (i > 0 && target == TimeframeType.Daily && navigate)
                {
                    var center = chart.Bounds.Center;
                    var original = vm.ExportViewport;
                    window.MouseWheel(center, new Vector(0, 1));
                    var zoomed = vm.ExportViewport;
                    Assert.True(zoomed.End - zoomed.Start < original.End - original.Start);
                    window.MouseWheel(center, new Vector(1, 0));
                    Assert.True(vm.ExportViewport.Start < zoomed.Start);
                }
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnChange(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(vm.IsLoading) && !vm.IsLoading) ready.TrySetResult();
                }
                vm.PropertyChanged += OnChange;
                if (!monthly || i == 0)
                    vm.SetCandleCountCommand.Execute(cap.ToString(CultureInfo.InvariantCulture));
                if (i == 3)
                {
                    // Supersede both requests during debounce, ending on Daily.
                    vm.SelectedTimeFrame = TimeframeType.Daily;
                    vm.SelectedTimeFrame = TimeframeType.Monthly;
                }
                vm.SelectedTimeFrame = target;
                await ready.Task.WaitAsync(ChartDataCoordinatorRangeShrinkTests.TimeoutLimit);
                vm.PropertyChanged -= OnChange;
                Assert.Equal(target, vm.PublishedRange?.Frame);
                Assert.Equal(cap, vm.PublishedRange?.Cap);
                using var image = await FirstPublishedFrame(window,
                    target == TimeframeType.Monthly ? SkiaSharp.SKColors.Red :
                    cap == ShortRange ? SkiaSharp.SKColors.Lime : SkiaSharp.SKColors.Blue);
                if (target == TimeframeType.Monthly)
                {
                    Assert.InRange(vm.Candles.Count, 1, cap);
                    continue;
                }
                Assert.Equal(cap, vm.Candles.Count);
                var transform = Assert.IsType<StockAnalyzer.Avalonia.Drawing.GenericCoordinateTransform>(
                    vm.ResolvePanelTransform(-1));
                double x = transform.GetXFromTime(vm.Candles[^1].Timestamp);
                Assert.InRange(x, 0, transform.ViewportWidth);
                Assert.Equal(vm.DataRevision, vm.ExportViewport.Revision);
                Assert.Equal(vm.Candles.Select(c => c.Timestamp),
                    vm.ExportViewport.Snapshot.Candles.Select(c => c.Timestamp));
                ChartDataCoordinatorRangeShrinkTests.AssertDailyBounds(vm, vm.ExportViewport.Start, vm.ExportViewport.End, 1);
                // Check inside confirmed bodies at the new coordinates, excluding the translucent tail.
                bool painted = vm.Candles.SkipLast(2).Any(c =>
                {
                    var point = transform.ChartToScreen(new(c.Timestamp, (c.Open + c.Close) / 2m));
                    return image.GetPixel((int)(point.X + transform.ViewportX),
                        (int)(point.Y + transform.ViewportY)) == SkiaSharp.SKColors.Magenta;
                });
                Assert.True(painted, $"cap={cap} X={x} W={transform.ViewportWidth}");
            }
        }
        finally { window.Close(); chart.ViewModel = null; }
    }

    private static async Task<SkiaSharp.SKBitmap> FirstPublishedFrame(Window window, SkiaSharp.SKColor marker)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (elapsed.Elapsed < ChartDataCoordinatorRangeShrinkTests.TimeoutLimit)
        {
            await global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                () => { }, global::Avalonia.Threading.DispatcherPriority.Background);
            using var frame = window.CaptureRenderedFrame();
            if (frame == null) continue;
            using var stream = new System.IO.MemoryStream();
            frame.Save(stream);
            var image = SkiaSharp.SKBitmap.Decode(stream.ToArray());
            if (image.GetPixel(1, 1) == marker) return image;
            image.Dispose();
        }
        throw new TimeoutException("No frame submitted for the completed Range publication.");
    }
}
