using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Models;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class PinnedDrawingPublicationTests
{
    private static CoreCandleData[] BuildCandles(int count, DateTime? startOpt = null, decimal basePrice = 100m)
    {
        var start = startOpt ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var list = new CoreCandleData[count];
        for (int i = 0; i < count; i++)
        {
            decimal p = basePrice + i;
            list[i] = new CoreCandleData(start.AddDays(i), p, p + 2m, p - 1m, p + 0.5m, 1000 + i * 10);
        }
        return list;
    }

    private static GenericCoordinateTransform BuildTransform(IReadOnlyList<CoreCandleData> candles, int startIdx, int endIdx)
    {
        var gct = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, 800, 600);
        gct.UpdateCanvasSize(800, 600, 0, 0, 800, 600);
        gct.Metadata = new TransformMetadata(false, true, ChartType.Candlestick);
        gct.SetTimeMap(candles.Select(c => c.Timestamp).ToArray());
        gct.SetTimeRange(candles[startIdx].Timestamp, candles[endIdx].Timestamp);
        gct.SetPriceRange(50m, 300m);
        return gct;
    }

    [AvaloniaFact]
    public async Task SupersededA_ThenB_ThenA_OnlyLatestCanPublish()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var screen = new ScreenSpaceCoordinateTransform(800, 600);
        var source = new DtwProjectionObject { IsPinnedToChart = true };
        source.Points.Add(screen.ScreenToChart(new global::Avalonia.Point(0, 300)));
        source.Points.Add(screen.ScreenToChart(new global::Avalonia.Point(800, 300)));
        var manager = new ChartObjectManager();
        var cache = manager.Projections;
        var panel = new LinearCoordinateTransform(start, start.AddDays(1), 0, 200, 800, 600);
        var data = new DrawingCalculationContext(new CoreCandleData[]
        {
            new(start, 100, 101, 99, 100, 10),
            new(start.AddDays(1), 100, 101, 99, 100, 10)
        });
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0, publications = 0;
        CancellationToken firstToken = default;
        async Task<bool> Compute(IChartObject copy, DrawingCalculationContext input, TimeframeType frame,
            bool replay, CancellationToken token)
        {
            int ordinal = Interlocked.Increment(ref calls);
            copy.CustomName = ordinal.ToString();
            if (ordinal == 1)
            {
                firstToken = token;
                first.SetResult();
                await release.Task;
            }
            return true;
        }
        void Update(long revision) => cache.Update(source, panel, data, revision, 0, TimeframeType.Daily, true, Compute);
        cache.Changed += () =>
        {
            if (PinnedDrawingProjection.Resolve(source) == null) return;
            publications++;
            published.TrySetResult();
        };
        try
        {
            Update(1);
            await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Update(2);
            Update(1);
            Assert.True(firstToken.IsCancellationRequested);
            Assert.Null(PinnedDrawingProjection.Resolve(source));
            release.SetResult();
            await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, calls);
            Assert.Equal(1, publications);
            var visible = PinnedDrawingProjection.Resolve(source);
            Assert.Equal("2", visible!.CustomName);
            Assert.Equal(start, visible.Points[0].Time);
            Assert.NotEqual(start, source.Points[0].Time);
            Update(1);
            Assert.Same(visible, PinnedDrawingProjection.Resolve(source));
            cache.Update(source, panel, DrawingCalculationContext.Empty, 3, 0, TimeframeType.Daily, true);
            Assert.Null(PinnedDrawingProjection.Resolve(source));
        }
        finally
        {
            release.TrySetResult();
            cache.Clear();
        }
    }

    [AvaloniaFact]
    public async Task MainVisibleStart_AsyncPublication_Rewind_EqualLengthWindow_And_Suppression_WorkAtomically()
    {
        var candlesA = BuildCandles(40, basePrice: 100m);
        var candlesB = BuildCandles(40, basePrice: 200m); // equal-length replacement!
        var transformA = BuildTransform(candlesA, 5, 35);
        var transformB = BuildTransform(candlesB, 8, 38);

        var manager = new ChartObjectManager();
        var cache = manager.Projections;
        using var vwap = new AnchoredVwapObject(new ChartPoint(candlesA[30].Timestamp, 101m));
        Assert.True(DrawingPlacementPolicy.TryActivate(vwap, candlesA, false, null, transformA, out _));
        manager.AddObject(vwap);

        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cache.Changed += () =>
        {
            if (PinnedDrawingProjection.Resolve(vwap, screen: false) != null)
            {
                published.TrySetResult();
            }
        };

        try
        {
            var eligibility = new DrawingViewportEligibilityContext(ChartType.Candlestick, true, false, false);

            // Initially pending -> Resolve must be null (no un-projected stale curve)
            cache.UpdateMainVisibleStart(vwap, transformA, new DrawingCalculationContext(candlesA), 1, 0, TimeframeType.Daily, true, eligibility);
            Assert.Null(PinnedDrawingProjection.Resolve(vwap, screen: false));

            await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var visibleA = Assert.IsType<AnchoredVwapObject>(PinnedDrawingProjection.Resolve(vwap, screen: false));
            Assert.Equal(candlesA[30].Timestamp, visibleA.Points[0].Time); // visual anchor stays at placed bar 30!
            Assert.Equal(candlesA[30].Timestamp, visibleA.VwapCurve[0].Time);
            Assert.Equal(candlesA[^1].Timestamp, visibleA.VwapCurve[^1].Time);
            Assert.Equal(candlesA[30].Timestamp, vwap.Points[0].Time); // canonical untouched!

            // Replace with equal-length window B -> old result disappears immediately before B finishes
            published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cache.UpdateMainVisibleStart(vwap, transformB, new DrawingCalculationContext(candlesB), 1, 0, TimeframeType.Daily, true, eligibility);
            Assert.Null(PinnedDrawingProjection.Resolve(vwap, screen: false));

            await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var visibleB = Assert.IsType<AnchoredVwapObject>(PinnedDrawingProjection.Resolve(vwap, screen: false));
            Assert.Equal(candlesA[30].Timestamp, visibleB.Points[0].Time);
            Assert.True(visibleB.VwapCurve[0].Price >= 200m);

            // Rewind back to A -> publishes A and discards B
            published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cache.UpdateMainVisibleStart(vwap, transformA, new DrawingCalculationContext(candlesA), 2, 0, TimeframeType.Daily, true, eligibility);
            await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var rewound = Assert.IsType<AnchoredVwapObject>(PinnedDrawingProjection.Resolve(vwap, screen: false));
            Assert.Equal(candlesA[30].Timestamp, rewound.Points[0].Time);
            Assert.True(rewound.VwapCurve[0].Price < 150m);

            // Empty window clears published result immediately
            cache.UpdateMainVisibleStart(vwap, transformA, DrawingCalculationContext.Empty, 3, 0, TimeframeType.Daily, true, eligibility);
            Assert.Null(PinnedDrawingProjection.Resolve(vwap, screen: false));
            Assert.Equal(MainVisibleStartStatus.NoData, cache.GetStatus(vwap));
        }
        finally
        {
            cache.Clear();
        }
    }

    [AvaloniaFact]
    public void ManualOff_And_TimeframeChangeAutoOff_ShareSameRestorationPath_AndNeverReactivate()
    {
        var candles = BuildCandles(50);
        var transform = BuildTransform(candles, 10, 40);

        // 1. Manual OFF preserves EndTarget/BarOffset and canonical anchors while disabling tracking
        var p0 = new ChartPoint(candles[5].Timestamp, 105m);
        var p1 = new ChartPoint(candles[25].Timestamp, 125m);
        using var distManual = new DistributionRangeObject(p0, p1)
        {
            MainVisibleStartEndTarget = StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary,
            MainVisibleStartBarOffset = -5
        };
        Assert.True(DrawingPlacementPolicy.TryActivate(distManual, candles, false, null, transform, out _));
        Assert.True(distManual.TrackMainVisibleStart);

        var manager1 = new ChartObjectManager();
        manager1.AddObject(distManual);
        DrawingPlacementPolicy.DisableMainVisibleStart(distManual, manager1, candles);
        Assert.False(distManual.TrackMainVisibleStart);
        Assert.Equal(StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary, distManual.MainVisibleStartEndTarget);
        Assert.Equal(-5, distManual.MainVisibleStartBarOffset);
        Assert.Equal(p0, distManual.Points[0]);
        Assert.Equal(p1, distManual.Points[1]);

        // 2. Timeframe change Auto-OFF via ChartViewModel clears tracking, invalidates projection, restores originals, and stays OFF when switching back
        using var vm = new ChartViewModel();
        vm.Candles = candles;
        var vwap = new AnchoredVwapObject(new ChartPoint(candles[3].Timestamp, 103m));
        Assert.True(DrawingPlacementPolicy.TryActivate(vwap, candles, false, null, transform, out _));
        vm.ObjectManager.AddObject(vwap);

        vm.ObjectManager.Projections.UpdateMainVisibleStart(
            vwap, transform, vm.CreateProjectionContext(), vm.DataRevision, 0, vm.SelectedTimeFrame, false,
            vm.CreateViewportEligibilityContext());

        vm.SelectedTimeFrame = TimeframeType.H1;

        Assert.False(vwap.TrackMainVisibleStart);
        Assert.Equal(candles[3].Timestamp, vwap.Points[0].Time);
        Assert.Equal(103m, vwap.Points[0].Price);
        // Tracking disabled -> Resolve returns canonical source object (ordinary geometry), never a stale tracked copy
        Assert.Same(vwap, PinnedDrawingProjection.Resolve(vwap, screen: false));

        // Switching back to Daily must never auto-reactivate tracking
        vm.SelectedTimeFrame = TimeframeType.Daily;
        Assert.False(vwap.TrackMainVisibleStart);
    }

    [AvaloniaFact]
    public void MainVisibleStart_ChartInteractionController_AllowsNormalDragAndLockRangeWhileTracked()
    {
        var candles = BuildCandles(30);
        var transform = BuildTransform(candles, 5, 25);
        using var vm = new ChartViewModel { Candles = candles };
        var snapshot = new StockAnalyzer.Avalonia.Views.Chart.ChartDataSnapshot(candles);
        var frvp = new FixedRangeVolumeProfileObject(new ChartPoint(candles[10].Timestamp, 95m), new ChartPoint(candles[18].Timestamp, 120m))
        {
            LockRange = true,
            RangeBars = 9,
            TrackMainVisibleStart = true
        };
        vm.ObjectManager.AddObject(frvp);
        vm.ObjectManager.SelectObject(frvp.Id);

        var controller = new StockAnalyzer.Avalonia.Views.Chart.ChartInteractionController(
            new StockAnalyzer.Avalonia.Services.Drawing.MagnetSnapService(),
            new StockAnalyzer.Avalonia.Services.DialogService(),
            new StockAnalyzer.Avalonia.Services.Drawing.SmartGuideService());

        // Handle 0 & LockRange drag work normally while TrackMainVisibleStart is ON (Q-5a)
        var p0 = transform.ChartToScreen(frvp.Points[0]);
        Assert.True(controller.TryHandleSelectionHandle(p0, p0, vm, transform));
        Assert.Same(frvp, controller.DraggedObject);
        var draggedP0 = transform.ChartToScreen(new ChartPoint(candles[12].Timestamp, 95m));
        Assert.True(controller.HandleObjectDrag(draggedP0, snapshot, transform, 0, 0, allCandles: candles, layerService: vm.LayerService));
        Assert.Equal(candles[12].Timestamp, frvp.Points[0].Time);
        Assert.Equal(candles[20].Timestamp, frvp.Points[1].Time); // LockRange shifted both!
        controller.HandlePointerReleased(vm, transform);

        // Body move drag also works normally on tracked 1-point AnchoredVWAP
        var vwap = new AnchoredVwapObject(new ChartPoint(candles[10].Timestamp, 102m));
        Assert.True(DrawingPlacementPolicy.TryActivate(vwap, candles, false, null, transform, out _));
        vm.ObjectManager.AddObject(vwap);
        vm.ObjectManager.SelectObject(vwap.Id);
        var pt = transform.ChartToScreen(vwap.Points[0]);
        Assert.True(controller.HandlePointerPressed(pt, pt, vm, transform, global::Avalonia.Input.KeyModifiers.None, 1));
        Assert.Same(vwap, controller.DraggedObject);
        controller.HandlePointerReleased(vm, transform);

        // Composable (1, 1) + LockRange=true handle drag MUST keep normalized ScreenSpace coordinates (never corrupt to market dates)
        var screenTf = new ScreenSpaceCoordinateTransform(800, 600);
        var pinnedLockedFrvp = new FixedRangeVolumeProfileObject(
            screenTf.ScreenToChart(new global::Avalonia.Point(160, 200)),
            screenTf.ScreenToChart(new global::Avalonia.Point(320, 400)))
        {
            IsPinnedToChart = true,
            LockRange = true,
            RangeBars = 8,
            TrackMainVisibleStart = true
        };
        DrawingPinPolicy.SetDomain(pinnedLockedFrvp, true);
        vm.ObjectManager.AddObject(pinnedLockedFrvp);
        vm.ObjectManager.SelectObject(pinnedLockedFrvp.Id);
        var screenP0 = screenTf.ChartToScreen(pinnedLockedFrvp.Points[0]);
        Assert.True(controller.TryHandleSelectionHandle(screenP0, screenP0, vm, transform));
        var draggedScreenP0 = new global::Avalonia.Point(200, 200);
        Assert.True(controller.HandleObjectDrag(draggedScreenP0, snapshot, transform, 0, 0, allCandles: candles, layerService: vm.LayerService));
        Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, pinnedLockedFrvp.Points[0].Time.Date);
        Assert.Equal(ScreenSpaceCoordinateTransform.NormalizedTimeBase, pinnedLockedFrvp.Points[1].Time.Date);
        Assert.InRange(pinnedLockedFrvp.Points[0].Price, 0m, 1m);
        controller.HandlePointerReleased(vm, transform);
    }
}
