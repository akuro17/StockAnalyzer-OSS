using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Point = Avalonia.Point;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Tests.Drawing;

public sealed class DrawingViewportRangeResolverTests
{
    private static readonly DateTime BaseTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static CoreCandleData[] BuildCandles(int count, decimal startPrice = 100m, decimal step = 1m)
    {
        var candles = new CoreCandleData[count];
        for (int i = 0; i < count; i++)
        {
            decimal open = startPrice + i * step;
            decimal close = open + 0.5m;
            candles[i] = new CoreCandleData(BaseTime.AddDays(i), open, open + 2m, open - 1m, close, 1000 + i * 10);
        }
        return candles;
    }

    private static GenericCoordinateTransform BuildGaplessTransform(
        IReadOnlyList<CoreCandleData> candles,
        int visibleStartIdx,
        int visibleEndIdx,
        double viewportWidth = 800,
        double viewportHeight = 600,
        ChartType chartType = ChartType.Candlestick,
        bool isMainVisible = true)
    {
        var gct = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, viewportWidth + 80, viewportHeight + 40);
        gct.UpdateCanvasSize(viewportWidth + 80, viewportHeight + 40, 20, 10, viewportWidth, viewportHeight);
        gct.Metadata = new TransformMetadata(false, isMainVisible, chartType);
        gct.SetTimeMap(candles.Select(c => c.Timestamp).ToArray());
        gct.SetTimeRange(candles[visibleStartIdx].Timestamp, candles[visibleEndIdx].Timestamp);
        gct.SetPriceRange(50m, 500m);
        return gct;
    }

    private sealed class GuardedWindowList : IReadOnlyList<CoreCandleData>
    {
        private readonly CoreCandleData[] _backing;
        private readonly int _allowedCount;
        public List<int> ReadIndices { get; } = new();

        public GuardedWindowList(CoreCandleData[] backing, int allowedCount)
        {
            _backing = backing;
            _allowedCount = allowedCount;
        }

        public int Count => _allowedCount;

        public CoreCandleData this[int index]
        {
            get
            {
                if (index < 0 || index >= _allowedCount)
                    throw new InvalidOperationException($"Out-of-window access at index {index} (allowed 0..{_allowedCount - 1}).");
                ReadIndices.Add(index);
                return _backing[index];
            }
        }

        public IEnumerator<CoreCandleData> GetEnumerator()
        {
            for (int i = 0; i < _allowedCount; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class CustomCenterTransform : ICoordinateTransform
    {
        private readonly Func<DateTime, double> _xOf;
        public CustomCenterTransform(Func<DateTime, double> xOf, double viewportWidth = 20, ChartType chartType = ChartType.Candlestick, bool mainVisible = true, IReadOnlyList<DateTime>? timeMap = null)
        {
            _xOf = xOf;
            ViewportWidth = viewportWidth;
            CanvasWidth = viewportWidth;
            CanvasHeight = 600;
            Metadata = new TransformMetadata(false, mainVisible, chartType);
            TimeMap = timeMap;
        }
        public double GetXFromTime(DateTime time) => _xOf(time);
        public Point ChartToScreen(ChartPoint chartPoint) => new(_xOf(chartPoint.Time), 100);
        public ChartPoint ScreenToChart(Point screenPoint) => new(BaseTime, 100m);
        public Point NumericToScreen(double x, double y) => new(x, y);
        public (double x, double y) ScreenToNumeric(Point screenPoint) => (screenPoint.X, screenPoint.Y);
        public void UpdateRange(DateTime minTime, DateTime maxTime, decimal minPrice, decimal maxPrice, double? newCanvasWidth = null, double? newCanvasHeight = null) { }
        public void SetTimeMap(IReadOnlyList<DateTime> timeMap) => TimeMap = timeMap;
        public IReadOnlyList<DateTime>? TimeMap { get; private set; }
        public double CanvasWidth { get; }
        public double CanvasHeight { get; }
        public Rect ScreenRect => new(0, 0, CanvasWidth, CanvasHeight);
        public double ViewportX => 0;
        public double ViewportWidth { get; }
        public double ScaleX => 1.0;
        public double GetXFromIndex(double index) => index;
        public double GetYFromPrice(decimal price) => (double)price;
        public PriceScaleType PriceScale => PriceScaleType.Linear;
        public TransformMetadata Metadata { get; }
    }

    [Fact]
    public void LowerBound_ExactSpecExample_CentersInLeftClosedRightOpenInterval()
    {
        double[] centers = [-1, 0, 10, 20, 30];
        Assert.True(DrawingViewportRangeResolver.TryResolveVisibleRange(centers, 0, 20, out int s1, out int e1, out var status1));
        Assert.Equal(MainVisibleStartStatus.Eligible, status1);
        Assert.Equal(1, s1);
        Assert.Equal(2, e1);

        var candles = BuildCandles(5);
        var transform = new CustomCenterTransform(t => centers[(int)(t - BaseTime).TotalDays], viewportWidth: 20);

        // 1. Frame tool visual anchors stay untouched (never moved to s) while calcStart tracks s + offset
        using var frvp = new FixedRangeVolumeProfileObject(new ChartPoint(candles[2].Timestamp, 100m), new ChartPoint(candles[4].Timestamp, 110m));
        Assert.True(DrawingPlacementPolicy.TryActivate(frvp, candles, false, null, transform, out var actStatus));
        Assert.Equal(MainVisibleStartStatus.Eligible, actStatus);

        // In [0, 20): s=1 -> calc range [candles[1], candles[2]] under default StartBoundary (1-B), visual Points stay [2, 4]
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(frvp, candles, transform, false, null, out var win1));
        Assert.False(win1.IsEmptyRange);
        Assert.Equal(candles[1].Timestamp, win1.CalcStartTime);
        Assert.Equal(candles[2].Timestamp, win1.CalcEndTime);
        Assert.True(DrawingViewportRangeResolver.TryResolveVisualAnchors(frvp, transform, false, out var vis1));
        Assert.Equal(candles[2].Timestamp, vis1![0].Time);
        Assert.Equal(candles[4].Timestamp, vis1[1].Time);

        // Switch to EndBoundary (1-A) -> calc range ends at candles[4] while visual Points still [2, 4]
        frvp.MainVisibleStartEndTarget = MainVisibleStartEndTarget.EndBoundary;
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(frvp, candles, transform, false, null, out var win1A));
        Assert.Equal(candles[1].Timestamp, win1A.CalcStartTime);
        Assert.Equal(candles[4].Timestamp, win1A.CalcEndTime);
    }

    [Fact]
    public void BarOffset_Positive_NegativeClamp_And_EmptyFrameRange_HandledCorrectly()
    {
        var candles = BuildCandles(10);
        // s = 3 visible
        double[] centers = [-30, -20, -10, 0, 10, 20, 30, 40, 50, 60];
        var transform = new CustomCenterTransform(t => centers[(int)(t - BaseTime).TotalDays], viewportWidth: 40);

        using var frvp = new FixedRangeVolumeProfileObject(new ChartPoint(candles[5].Timestamp, 100m), new ChartPoint(candles[8].Timestamp, 110m))
        {
            TrackMainVisibleStart = true,
            MainVisibleStartEndTarget = MainVisibleStartEndTarget.StartBoundary // t_left = 5
        };

        // Negative offset (-10): s + (-10) = -7 -> clamped to 0, stored offset remains -10
        frvp.MainVisibleStartBarOffset = -10;
        Assert.Equal(-10, frvp.MainVisibleStartBarOffset);
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(frvp, candles, transform, false, null, out var negWin));
        Assert.False(negWin.IsEmptyRange);
        Assert.Equal(0, negWin.CalcStartIndex);
        Assert.Equal(candles[0].Timestamp, negWin.CalcStartTime);
        Assert.Equal(candles[5].Timestamp, negWin.CalcEndTime);
        Assert.Equal(-10, frvp.MainVisibleStartBarOffset);

        // Positive offset (+1): s + 1 = 4 -> [4, 5]
        frvp.MainVisibleStartBarOffset = 1;
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(frvp, candles, transform, false, null, out var posWin));
        Assert.False(posWin.IsEmptyRange);
        Assert.Equal(4, posWin.CalcStartIndex);
        Assert.Equal(candles[4].Timestamp, posWin.CalcStartTime);
        Assert.Equal(candles[5].Timestamp, posWin.CalcEndTime);

        // Offset pushes calcStart past t_left (s + 3 = 6 > 5) -> IsEmptyRange=true (keep frame, empty data, InsufficientData!)
        frvp.MainVisibleStartBarOffset = 3;
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(frvp, candles, transform, false, null, out var emptyWin));
        Assert.True(emptyWin.IsEmptyRange);
        Assert.Equal(MainVisibleStartStatus.InsufficientData, emptyWin.Status);

        // Clamped within SSoT [-10000, +10000]
        frvp.MainVisibleStartBarOffset = -99999;
        Assert.Equal(DrawingStoredOptions.MinMainVisibleStartBarOffset, frvp.MainVisibleStartBarOffset);
        frvp.MainVisibleStartBarOffset = 99999;
        Assert.Equal(DrawingStoredOptions.MaxMainVisibleStartBarOffset, frvp.MainVisibleStartBarOffset);
    }

    [Fact]
    public void Activation_SupportsOnlyFiveTargetTools_ExcludesAllOthers_AndRejectsUnsupportedChartsIncludingKagi()
    {
        var candles = BuildCandles(20);

        // All 5 target tools succeed
        foreach (IChartObject target in new IChartObject[]
        {
            new FixedRangeVolumeProfileObject(new ChartPoint(candles[1].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 110m)),
            new TimeAtPriceObject(new ChartPoint(candles[1].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 110m)),
            new DistributionRangeObject(new ChartPoint(candles[1].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 110m)),
            new AnchoredVwapObject(new ChartPoint(candles[3].Timestamp, 100m)),
            new GeometricPatternObject(new ChartPoint(candles[3].Timestamp, 100m))
        })
        {
            try
            {
                Assert.True(DrawingPlacementPolicy.TryActivate(target, candles, false, null, null, out var okStatus), target.GetType().Name);
                Assert.Equal(MainVisibleStartStatus.Eligible, okStatus);
            }
            finally
            {
                (target as IDisposable)?.Dispose();
            }
        }

        // Former M3 / ③ / ④ / pure viewport tools MUST be rejected
        foreach (IChartObject nonTarget in new IChartObject[]
        {
            new AutoElliottWaveObject(),
            new HarmonicPatternObject(),
            new TrendLineObject(new ChartPoint(candles[0].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 105m)),
            new RegressionTrendObject(new ChartPoint(candles[0].Timestamp, 100m), new ChartPoint(candles[5].Timestamp, 105m)),
            new LongShortPositionObject(new ChartPoint(candles[0].Timestamp, 100m), new ChartPoint(candles[0].Timestamp, 95m), new ChartPoint(candles[0].Timestamp, 110m), true),
            new ElliottWaveObject(),
            new BarPatternObject(new ChartPoint(candles[0].Timestamp, 100m)),
            new InformationObject()
        })
        {
            try
            {
                Assert.False(DrawingPlacementPolicy.TryActivate(nonTarget, candles, false, null, null, out var unsupportedStatus), nonTarget.GetType().Name);
                Assert.Equal(MainVisibleStartStatus.UnsupportedTool, unsupportedStatus);
            }
            finally
            {
                (nonTarget as IDisposable)?.Dispose();
            }
        }

        // Unsupported chart types (explicitly including Kagi!)
        using var vwap = new AnchoredVwapObject(new ChartPoint(candles[0].Timestamp, 100m));
        foreach (var badType in new[]
        {
            ChartType.Renko, ChartType.PointAndFigure, ChartType.ThreeLineBreak,
            ChartType.Kagi, ChartType.ReverseWatch, ChartType.RelativePerformance, ChartType.Invisible
        })
        {
            var ctx = new DrawingViewportEligibilityContext(badType, true, false, false);
            Assert.False(DrawingPlacementPolicy.TryActivate(vwap, candles, false, ctx, null, out var chartStatus));
            Assert.Equal(MainVisibleStartStatus.UnsupportedChart, chartStatus);
        }

        // Synthetic, SameAxisComparison, sub-panel, hidden main panel
        Assert.Equal(MainVisibleStartStatus.UnsupportedChart,
            DrawingViewportRangeResolver.ValidateEligibility(vwap, candles, false, new(ChartType.Candlestick, true, true, false), null));
        Assert.Equal(MainVisibleStartStatus.UnsupportedChart,
            DrawingViewportRangeResolver.ValidateEligibility(vwap, candles, false, new(ChartType.Candlestick, true, false, true), null));
        vwap.PanelIndex = 0;
        Assert.Equal(MainVisibleStartStatus.UnsupportedPanel,
            DrawingViewportRangeResolver.ValidateEligibility(vwap, candles, false, new(ChartType.Candlestick, true, false, false), null));
        vwap.PanelIndex = -1;
        Assert.Equal(MainVisibleStartStatus.UnsupportedPanel,
            DrawingViewportRangeResolver.ValidateEligibility(vwap, candles, false, new(ChartType.Candlestick, false, false, false), null));
    }

    [Fact]
    public void NonMonotonicTimestamps_DuplicateCenters_NonFiniteCenters_AndNonOneToOneTimeMap_AreRejected()
    {
        var valid = BuildCandles(5);
        var dupTime = BuildCandles(5);
        dupTime[2] = dupTime[1];
        Assert.False(DrawingViewportRangeResolver.TryValidateSeries(dupTime, null, out var dupStatus));
        Assert.Equal(MainVisibleStartStatus.NonMonotonicData, dupStatus);

        var decTime = BuildCandles(5);
        (decTime[2], decTime[3]) = (decTime[3], decTime[2]);
        Assert.False(DrawingViewportRangeResolver.TryValidateSeries(decTime, null, out var decStatus));
        Assert.Equal(MainVisibleStartStatus.NonMonotonicData, decStatus);

        var badMap = valid.Select(c => c.Timestamp).Take(4).ToArray();
        Assert.False(DrawingViewportRangeResolver.TryValidateSeries(valid, badMap, out var mapStatus));
        Assert.Equal(MainVisibleStartStatus.NonOneToOneMapping, mapStatus);

        Assert.False(DrawingViewportRangeResolver.TryResolveVisibleRange([0d, 10d, 10d, 20d], 0, 20, out _, out _, out var dupCenter));
        Assert.Equal(MainVisibleStartStatus.NonMonotonicData, dupCenter);
        Assert.False(DrawingViewportRangeResolver.TryResolveVisibleRange([0d, 15d, 10d, 20d], 0, 20, out _, out _, out var decCenter));
        Assert.Equal(MainVisibleStartStatus.NonMonotonicData, decCenter);
        Assert.False(DrawingViewportRangeResolver.TryResolveVisibleRange([0d, double.NaN, 20d], 0, 20, out _, out _, out var nanCenter));
        Assert.Equal(MainVisibleStartStatus.NonMonotonicData, nanCenter);
    }

    [Fact]
    public void ReplayIsolation_GuardedWindow_NeverReadsOutsideAuthorizedPrefix_AndProducesIdenticalOutputs()
    {
        var historyA = BuildCandles(40, startPrice: 100m);
        var historyB = BuildCandles(40, startPrice: 100m);
        for (int i = 20; i < 40; i++)
        {
            historyB[i] = new CoreCandleData(BaseTime.AddDays(i), 999m, 1010m, 990m, 1005m, 99999);
        }

        var guardedA = new GuardedWindowList(historyA, 20);
        var guardedB = new GuardedWindowList(historyB, 20);
        var transformA = BuildGaplessTransform(guardedA, 5, 19);
        var transformB = BuildGaplessTransform(guardedB, 5, 19);

        using var vwap = new AnchoredVwapObject(new ChartPoint(historyA[16].Timestamp, 102m))
        {
            MainVisibleStartBarOffset = -2
        };
        Assert.True(DrawingPlacementPolicy.TryActivate(vwap, guardedA, false, null, transformA, out _));
        guardedA.ReadIndices.Clear();
        guardedB.ReadIndices.Clear();

        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(vwap, guardedA, transformA, false, null, out var winA));
        Assert.True(DrawingViewportRangeResolver.TryResolveTrackedRangeWindow(vwap, guardedB, transformB, false, null, out var winB));
        Assert.Equal(winA, winB);
        Assert.Equal(3, winA.CalcStartIndex); // s=5 + (-2) = 3
        Assert.Equal(historyA[19].Timestamp, winA.CalcEndTime);
        Assert.Equal(guardedA.ReadIndices, guardedB.ReadIndices);
    }

    [Fact]
    public void CodecRoundTrip_PersistsFiveToolOptions_AndIgnoresLegacySpanAndNonTargetTrackKeys()
    {
        var candles = BuildCandles(30);
        var manager = new ChartObjectManager();
        var layerService = new DrawingLayerService();
        var layer = layerService.EnsureDefaultLayer(PanelKey.Main);

        var frvp = new FixedRangeVolumeProfileObject(new ChartPoint(candles[5].Timestamp, 100m), new ChartPoint(candles[15].Timestamp, 115m))
        {
            MainVisibleStartEndTarget = MainVisibleStartEndTarget.EndBoundary,
            MainVisibleStartBarOffset = -12
        };
        Assert.True(DrawingPlacementPolicy.TryActivate(frvp, candles, false, null, null, out _));

        // Disabling tracking preserves EndTarget & BarOffset preferences (Q-7)
        DrawingPlacementPolicy.DisableMainVisibleStart(frvp, manager, candles);
        Assert.False(frvp.TrackMainVisibleStart);
        Assert.Equal(MainVisibleStartEndTarget.EndBoundary, frvp.MainVisibleStartEndTarget);
        Assert.Equal(-12, frvp.MainVisibleStartBarOffset);
        Assert.True(DrawingPlacementPolicy.TryActivate(frvp, candles, false, null, null, out _));

        var ew = new AutoElliottWaveObject();
        ew.Points.Add(new ChartPoint(candles[3].Timestamp, 103m));
        ew.Points.Add(new ChartPoint(candles[15].Timestamp, 115m));

        manager.AddObject(frvp);
        manager.AddObject(ew);
        layerService.AddObjectToLayer(frvp.Id, PanelKey.Main, layer.LayerId);
        layerService.AddObjectToLayer(ew.Id, PanelKey.Main, layer.LayerId);

        var state = DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("7203", TimeframeType.Daily), 1, layers: layerService.GetAllLayers());
        string json = DrawingDocumentCodec.SerializeToJson(state);
        Assert.DoesNotContain("mainVisibleStartBarSpan", json, StringComparison.OrdinalIgnoreCase);

        var reloaded = DrawingDocumentCodec.DeserializeFromJson(json);
        var frvpRecord = reloaded.Contexts[0].Objects.Single(o => o.TypeName == nameof(FixedRangeVolumeProfileObject));
        Assert.True(DrawingStoredOptions.IsMainVisibleStartTracked(frvpRecord.StyleAndParameters));
        Assert.Equal(MainVisibleStartEndTarget.EndBoundary, DrawingStoredOptions.ReadMainVisibleStartEndTarget(frvpRecord.StyleAndParameters));
        Assert.Equal(-12, DrawingStoredOptions.ReadMainVisibleStartBarOffset(frvpRecord.StyleAndParameters));

        // Inject legacy "trackMainVisibleStart": true & "mainVisibleStartBarSpan": 5 onto non-target AutoElliottWaveObject -> loads without R06 error!
        string legacyJson = json.Replace("\"typeName\": \"AutoElliottWaveObject\",\r\n        \"styleAndParameters\": {", "\"typeName\": \"AutoElliottWaveObject\",\r\n        \"styleAndParameters\": {\r\n          \"trackMainVisibleStart\": true,\r\n          \"mainVisibleStartBarSpan\": 5,");
        if (legacyJson == json)
        {
            legacyJson = json.Replace("\"styleAndParameters\": {", "\"styleAndParameters\": {\n          \"trackMainVisibleStart\": true,\n          \"mainVisibleStartBarSpan\": 5,");
        }
        using var materialized = DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(legacyJson));
        var restoredFrvp = Assert.IsType<FixedRangeVolumeProfileObject>(materialized.Objects[ChartDrawingContextType.Standard][0]);
        Assert.Equal(MainVisibleStartEndTarget.EndBoundary, restoredFrvp.MainVisibleStartEndTarget);
        Assert.Equal(-12, restoredFrvp.MainVisibleStartBarOffset);
        Assert.True(restoredFrvp.TrackMainVisibleStart);
    }
}
