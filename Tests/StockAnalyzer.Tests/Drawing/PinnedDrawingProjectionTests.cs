using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Core.Models;
using Xunit;

namespace StockAnalyzer.Tests.Drawing;

public sealed class PinnedDrawingProjectionTests
{
    private static readonly DateTime BaseTime = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

    private static CoreCandleData[] BuildWaveCandles(int count)
    {
        var candles = new CoreCandleData[count];
        for (int i = 0; i < count; i++)
        {
            // Smooth multi-swing zig-zag waveform so GeometricPattern / AutoElliottWave / HarmonicPattern / VWAP can compute
            double phase = i * 0.45;
            decimal mid = 100m + (decimal)(Math.Sin(phase) * 18.0 + i * 0.15);
            decimal high = mid + 2.5m;
            decimal low = mid - 2.5m;
            decimal open = mid - 0.8m;
            decimal close = mid + 0.8m;
            candles[i] = new CoreCandleData(BaseTime.AddDays(i), open, high, low, close, 5000 + i * 100);
        }
        return candles;
    }

    private static GenericCoordinateTransform BuildTransform(IReadOnlyList<CoreCandleData> candles, int startIdx, int endIdx, double width = 800)
    {
        var gct = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, width, 600);
        gct.UpdateCanvasSize(width, 600, 0, 0, width, 600);
        gct.Metadata = new TransformMetadata(false, true, ChartType.Candlestick);
        gct.SetTimeMap(candles.Select(c => c.Timestamp).ToArray());
        gct.SetTimeRange(candles[startIdx].Timestamp, candles[endIdx].Timestamp);
        gct.SetPriceRange(60m, 160m);
        return gct;
    }

    private sealed class GuardedCandleList : IReadOnlyList<CoreCandleData>
    {
        private readonly CoreCandleData[] _backing;
        private readonly int _startOffset;
        private readonly int _count;

        public GuardedCandleList(CoreCandleData[] backing, int startOffset, int count)
        {
            _backing = backing;
            _startOffset = startOffset;
            _count = count;
        }

        public int Count => _count;

        public CoreCandleData this[int index]
        {
            get
            {
                if (index < 0 || index >= _count)
                    throw new InvalidOperationException($"Guarded out-of-window read at {index} (allowed 0..{_count - 1}).");
                return _backing[_startOffset + index];
            }
        }

        public IEnumerator<CoreCandleData> GetEnumerator()
        {
            for (int i = 0; i < _count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void MainVisibleStart_AnchoredVwap_And_GeometricPattern_SeparateVisualAnchor_And_TrimOrFilterRange()
    {
        var candles = BuildWaveCandles(60);
        var transform = BuildTransform(candles, 15, 55);
        Assert.True(DrawingViewportRangeResolver.TryResolveVisibleRange(candles, transform, out int s, out _, out _));

        // 1. AnchoredVWAP (2-B1 + AW-A): placed at bar 40 with offset=-5 -> computes from s-5=10, trims curve < bar 40, keeps Points[0]=bar 40
        using var trackedVwap = new AnchoredVwapObject(new ChartPoint(candles[40].Timestamp, 95m))
        {
            ShowBand1 = true,
            Band1Multiplier = 1.5m,
            MainVisibleStartBarOffset = -5
        };
        Assert.True(DrawingPlacementPolicy.TryActivate(trackedVwap, candles, false, null, transform, out _));
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(trackedVwap, transform, false, out var vwapVisual));
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(trackedVwap, candles, transform, false, null, out var vwapWindow));
        Assert.Equal(s - 5, vwapWindow.CalcStartIndex);
        Assert.Equal(candles[40].Timestamp, vwapVisual![0].Time);

        using var transientVwap = (AnchoredVwapObject)PinnedDrawingProjection.CreateMainVisibleStartCopy(trackedVwap, vwapVisual);
        var ctx = new DrawingCalculationContext(candles);
        Assert.True(PinnedDrawingProjection.CalculateTracked(transientVwap, ctx, vwapWindow, out var vwapStatus));
        Assert.Equal(MainVisibleStartStatus.Eligible, vwapStatus);

        using var referenceVwap = new AnchoredVwapObject(new ChartPoint(candles[s - 5].Timestamp, 95m))
        {
            ShowBand1 = true,
            Band1Multiplier = 1.5m
        };
        referenceVwap.Recalculate(candles);
        int trimmedPrefix = referenceVwap.VwapCurve.TakeWhile(pt => pt.Time < candles[40].Timestamp).Count();
        Assert.True(trimmedPrefix > 0);
        Assert.Equal(referenceVwap.VwapCurve.Count - trimmedPrefix, transientVwap.VwapCurve.Count);
        Assert.Equal(candles[40].Timestamp, transientVwap.VwapCurve[0].Time);
        Assert.Equal(candles[40].Timestamp, transientVwap.Points[0].Time); // visual handle untouched!
        for (int i = 0; i < transientVwap.VwapCurve.Count; i++)
        {
            Assert.Equal(referenceVwap.VwapCurve[trimmedPrefix + i], transientVwap.VwapCurve[i]);
        }

        // Pre-anchor bar < bar 40 was trimmed, so HitTest at bar 25 on the reference VWAP curve price must NOT hit
        var trimmedCurvePt = transform.ChartToScreen(new ChartPoint(referenceVwap.VwapCurve[10].Time, referenceVwap.VwapCurve[10].Price));
        Assert.False(transientVwap.HitTest(trimmedCurvePt, transform));

        // AW-A: Anchor Date row reports true calculation origin candles[s-5], NOT visual anchor bar 40
        var anchorRow = Assert.Single(transientVwap.GetCalculatedValues(candles[^1].Timestamp), v => v.Key == "AnchorDate");
        Assert.Equal(
            candles[s - 5].Timestamp.ToString(StockAnalyzer.Core.Drawing.Values.AnchoredVwapValues.AnchorDateFormat, System.Globalization.CultureInfo.InvariantCulture),
            anchorRow.FormattedText);

        // Right margin pin -> trimmed curve < 2 points -> CalculateTracked returns false + InsufficientData
        var rightMarginTransform = BuildTransform(candles, 10, 59, width: 800);
        rightMarginTransform.SetIndexRange(10.0, 90.0);
        var screenTf = new ScreenSpaceCoordinateTransform(800, 600);
        using var pinnedRightVwap = new AnchoredVwapObject(screenTf.ScreenToChart(new global::Avalonia.Point(795, 300)))
        {
            IsPinnedToChart = true,
            TrackMainVisibleStart = true
        };
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(pinnedRightVwap, rightMarginTransform, true, out var rmVisual, screenTf));
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(pinnedRightVwap, candles, rightMarginTransform, true, screenTf, out var rmWindow));
        using var rmCopy = (AnchoredVwapObject)PinnedDrawingProjection.CreateMainVisibleStartCopy(pinnedRightVwap, rmVisual!);
        Assert.False(PinnedDrawingProjection.CalculateTracked(rmCopy, ctx, rmWindow, out var rmStatus));
        Assert.Equal(MainVisibleStartStatus.InsufficientData, rmStatus);
        Assert.Empty(rmCopy.VwapCurve);

        // 2. GeometricPattern (2-B1): computes from calcStart, filters Formations by EndTime >= anchorTime
        using var trackedGeo = new GeometricPatternObject(new ChartPoint(candles[40].Timestamp, 98m))
        {
            ZigZagThreshold = 3.0m
        };
        Assert.True(DrawingPlacementPolicy.TryActivate(trackedGeo, candles, false, null, transform, out _));
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(trackedGeo, transform, false, out var geoVisual));
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(trackedGeo, candles, transform, false, null, out var geoWindow));
        using var transientGeo = (GeometricPatternObject)PinnedDrawingProjection.CreateMainVisibleStartCopy(trackedGeo, geoVisual!);
        bool hasGeo = PinnedDrawingProjection.CalculateTracked(transientGeo, ctx, geoWindow, out var geoStatus);
        Assert.Equal(candles[40].Timestamp, transientGeo.Points[0].Time);
        Assert.All(transientGeo.Formations, f => Assert.True(f.EndTime >= candles[40].Timestamp));
        if (!hasGeo)
        {
            Assert.Equal(MainVisibleStartStatus.InsufficientData, geoStatus);
        }
    }

    [Fact]
    public void MainVisibleStart_FrameTools_SupportStartAndEndBoundary_NegativeClamp_RepeatDefault_And_EmptyFrame()
    {
        var candles = BuildWaveCandles(40);
        var transform = BuildTransform(candles, 15, 35); // s = 15

        // Canonical Frame has LockRange=true, RangeBars=8, RepeatMode=Session, placed [5..25]
        using var frvp = new FixedRangeVolumeProfileObject(new ChartPoint(candles[5].Timestamp, 90m), new ChartPoint(candles[25].Timestamp, 110m))
        {
            LockRange = true,
            RangeBars = 8,
            RepeatMode = VolumeProfileRepeatMode.RangeBar,
            TrackMainVisibleStart = true,
            MainVisibleStartEndTarget = StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary,
            MainVisibleStartBarOffset = -100 // clamps to bar 0 without mutating stored offset
        };
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(frvp, transform, false, out var visual1A));
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(frvp, candles, transform, false, null, out var window1A));
        Assert.Equal(0, window1A.CalcStartIndex);
        Assert.Equal(-100, frvp.MainVisibleStartBarOffset);
        Assert.Equal(candles[25].Timestamp, window1A.CalcEndTime);

        using var copy1A = (FixedRangeVolumeProfileObject)PinnedDrawingProjection.CreateMainVisibleStartCopy(frvp, visual1A!);
        Assert.True(PinnedDrawingProjection.CalculateTracked(copy1A, new DrawingCalculationContext(candles), window1A, out var status1A));
        Assert.Equal(MainVisibleStartStatus.Eligible, status1A);
        Assert.Equal(VolumeProfileRepeatMode.Default, copy1A.RepeatMode);
        Assert.False(copy1A.LockRange);
        Assert.Equal(candles[5].Timestamp, copy1A.Points[0].Time);
        Assert.Equal(candles[25].Timestamp, copy1A.Points[1].Time);
        Assert.Equal(26, copy1A.Segments[0].Count); // bars 0..25 inclusive!
        Assert.Equal(VolumeProfileRepeatMode.RangeBar, frvp.RepeatMode);

        // DistributionRange: 1-B StartBoundary with placed [22..30], s=15 -> computes [15..22], DataWindow does NOT fall back to [22..30]!
        using var dist = new DistributionRangeObject(new ChartPoint(candles[22].Timestamp, 90m), new ChartPoint(candles[30].Timestamp, 110m))
        {
            TrackMainVisibleStart = true,
            MainVisibleStartEndTarget = StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.StartBoundary,
            MainVisibleStartBarOffset = 0
        };
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(dist, transform, false, out var distVisual));
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(dist, candles, transform, false, null, out var distWindow));
        Assert.Equal(candles[15].Timestamp, distWindow.CalcStartTime);
        Assert.Equal(candles[22].Timestamp, distWindow.CalcEndTime);
        using var distCopy = (DistributionRangeObject)PinnedDrawingProjection.CreateMainVisibleStartCopy(dist, distVisual!);
        Assert.True(PinnedDrawingProjection.CalculateTracked(distCopy, new DrawingCalculationContext(candles), distWindow, out var distStatus));
        Assert.Equal(MainVisibleStartStatus.Eligible, distStatus);
        Assert.Equal(candles[22].Timestamp, distCopy.Points[0].Time);
        Assert.Equal(candles[30].Timestamp, distCopy.Points[1].Time);
        Assert.Equal(8, distCopy.RangeBars); // bars 15..22 inclusive!
        var distValues = distCopy.GetCalculatedValues(candles[25].Timestamp);
        Assert.NotEmpty(distValues);

        // Empty/inverted range (offset pushes calcStart past calcEnd): publishes cleared copy + InsufficientData, zero ghost data!
        frvp.MainVisibleStartBarOffset = 50;
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(frvp, candles, transform, false, null, out var emptyWindow));
        Assert.True(emptyWindow.IsEmptyRange);
        Assert.True(PinnedDrawingProjection.CalculateTracked(copy1A, new DrawingCalculationContext(candles), emptyWindow, out var emptyStatus));
        Assert.Equal(MainVisibleStartStatus.InsufficientData, emptyStatus);
        Assert.Empty(copy1A.ProfileData);
        Assert.Empty(copy1A.Segments);
        Assert.Equal(candles[5].Timestamp, copy1A.Points[0].Time);

        Assert.True(PinnedDrawingProjection.CalculateTracked(distCopy, new DrawingCalculationContext(candles), emptyWindow, out var distEmptyStatus));
        Assert.Equal(MainVisibleStartStatus.InsufficientData, distEmptyStatus);
        Assert.Empty(distCopy.GetCalculatedValues(candles[25].Timestamp));
    }

    [Fact]
    public void ReplayIsolation_CalculationInsideGuardedPrefix_NeverTouchesOutsideBars_AndIdenticalAcrossDifferentFutures()
    {
        var historyA = BuildWaveCandles(60);
        var historyB = BuildWaveCandles(60);
        for (int i = 30; i < 60; i++)
        {
            historyB[i] = new CoreCandleData(BaseTime.AddDays(i), 500m, 550m, 450m, 520m, 999999);
        }

        var guardedA = new GuardedCandleList(historyA, 0, 30);
        var guardedB = new GuardedCandleList(historyB, 0, 30);
        var tA = BuildTransform(guardedA, 5, 29);
        var tB = BuildTransform(guardedB, 5, 29);

        using var vwap = new AnchoredVwapObject(new ChartPoint(historyA[20].Timestamp, 100m))
        {
            TrackMainVisibleStart = true
        };
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(vwap, tA, false, out var va));
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(vwap, guardedA, tA, false, null, out var wa));
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(vwap, tB, false, out var vb));
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(vwap, guardedB, tB, false, null, out var wb));

        using var copy1 = (AnchoredVwapObject)PinnedDrawingProjection.CreateMainVisibleStartCopy(vwap, va!);
        using var copy2 = (AnchoredVwapObject)PinnedDrawingProjection.CreateMainVisibleStartCopy(vwap, vb!);
        Assert.True(PinnedDrawingProjection.CalculateTracked(copy1, new DrawingCalculationContext(guardedA), wa, out _));
        Assert.True(PinnedDrawingProjection.CalculateTracked(copy2, new DrawingCalculationContext(guardedB), wb, out _));
        Assert.Equal(copy1.VwapCurve, copy2.VwapCurve);

        // Export path for (1, 1) and non-1:1 rejection (Kagi)
        var manager = new ChartObjectManager();
        var screenTf = new ScreenSpaceCoordinateTransform(800, 600);
        using var pinnedTracked = new FixedRangeVolumeProfileObject(
            screenTf.ScreenToChart(new global::Avalonia.Point(100, 200)),
            screenTf.ScreenToChart(new global::Avalonia.Point(600, 400)))
        {
            IsPinnedToChart = true,
            TrackMainVisibleStart = true,
            MainVisibleStartEndTarget = StockAnalyzer.Core.Drawing.MainVisibleStartEndTarget.EndBoundary
        };
        var okCtx = new DrawingViewportEligibilityContext(ChartType.Candlestick, true, false, false);
        Assert.True(manager.Projections.PrepareMainVisibleStartExportAsync(
            pinnedTracked, tA, new DrawingCalculationContext(guardedA), okCtx, System.Threading.CancellationToken.None, isEffectiveScreenSpace: true).GetAwaiter().GetResult());
        Assert.NotNull(PinnedDrawingProjection.Resolve(pinnedTracked, screen: true));

        var badCtx = new DrawingViewportEligibilityContext(ChartType.Kagi, true, false, false);
        Assert.False(manager.Projections.PrepareMainVisibleStartExportAsync(
            pinnedTracked, tA, new DrawingCalculationContext(guardedA), badCtx, System.Threading.CancellationToken.None, isEffectiveScreenSpace: true).GetAwaiter().GetResult());

        // Empty window
        var emptyWin = new GuardedCandleList(historyA, 0, 0);
        Assert.False(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(vwap, emptyWin, tA, false, null, out var emptyWindow));
        Assert.Equal(MainVisibleStartStatus.NoData, emptyWindow.Status);
    }

    [Fact]
    public void DirectRecalculator_SkipsTrackedObjects_ToPreventCorruptingCanonicalState()
    {
        var candles = BuildWaveCandles(30);
        using var vwap = new AnchoredVwapObject(new ChartPoint(candles[0].Timestamp, 100m));
        Assert.True(DrawingPlacementPolicy.TryActivate(vwap, candles, false, null, null, out _));
        Assert.Empty(vwap.VwapCurve);
        Assert.False(DeferredComputationRecalculator.TryRecalculate(vwap, candles));
        Assert.Empty(vwap.VwapCurve);
    }
}
