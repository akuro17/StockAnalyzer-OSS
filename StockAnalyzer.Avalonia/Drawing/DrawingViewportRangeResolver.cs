using System;
using System.Collections.Generic;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Avalonia.Drawing;

internal enum MainVisibleStartStatus
{
    Eligible = 0,
    UnsupportedTool,
    UnsupportedPanel,
    UnsupportedChart,
    ConflictWithPin,
    LockedOrGrouped,
    NoData,
    NonMonotonicData,
    NonOneToOneMapping,
    NoVisibleBars,
    InvalidBarSpan,
    InsufficientData
}

public readonly record struct DrawingViewportEligibilityContext(
    ChartType ChartType,
    bool IsMainWindowVisible,
    bool IsSymbolSynthetic,
    bool HasSameAxisComparison);

internal readonly record struct DrawingTrackedRangeWindow(
    bool IsEmptyRange,
    int CalcStartIndex,
    DateTime CalcStartTime,
    DateTime? CalcEndTime,
    DateTime AnchorTime,
    MainVisibleStartStatus Status);

internal interface IMainVisibleStartTrackable : IChartObject
{
    bool TrackMainVisibleStart { get; set; }
    int MainVisibleStartBarOffset { get; set; }
    void ClearDerivedState() { }
}

internal interface IMainVisibleStartFrameTool : IMainVisibleStartTrackable
{
    MainVisibleStartEndTarget MainVisibleStartEndTarget { get; set; }
    void ClearProjectedResultForEmptyRange();
    void ApplyPendingRangeBarsSnap(IReadOnlyList<CoreCandleData> candles);
}

internal static class DrawingPlacementPolicy
{
    /// <summary>
    /// Strictly governs the 5 tools supporting MainVisibleStart tracking (separate from M2 Pin 89-type MarketAnchors):
    /// Frame tools (FixedRangeVolumeProfile, TimeAtPrice, DistributionRange) and 1-point tools (AnchoredVWAP, GeometricPattern).
    /// </summary>
    public static bool IsSupportedTool(IChartObject? source) =>
        source is IMainVisibleStartTrackable
        && !DrawingDocumentCodec.IsGroupMember(source);

    public static bool IsFrameTool(IChartObject? source) =>
        source is IMainVisibleStartFrameTool;

    public static bool IsMainVisibleStartEnabled(IChartObject? source) =>
        source is IMainVisibleStartTrackable { TrackMainVisibleStart: true };

    public static bool TryActivate(
        IChartObject source,
        IReadOnlyList<CoreCandleData>? candles,
        bool isEffectiveScreenSpace,
        DrawingViewportEligibilityContext? context,
        ICoordinateTransform? transform,
        out MainVisibleStartStatus status,
        bool isPrototype = false)
    {
        if (source is not IMainVisibleStartTrackable trackable || !IsSupportedTool(source))
        {
            status = MainVisibleStartStatus.UnsupportedTool;
            return false;
        }

        status = DrawingViewportRangeResolver.ValidateEligibility(
            source, candles, isEffectiveScreenSpace, context, transform, isPrototype, forActivation: true);
        if (status != MainVisibleStartStatus.Eligible) return false;

        trackable.TrackMainVisibleStart = true;
        if (!isPrototype)
        {
            trackable.ClearDerivedState();
        }
        return true;
    }

    /// <summary>
    /// Shared restoration exit for both manual OFF and timeframe auto-OFF.
    /// Canonical Points and user calculation preferences (EndTarget, BarOffset) remain untouched; derived output is cleared.
    /// </summary>
    public static void DisableMainVisibleStart(
        IChartObject source,
        ChartObjectManager? manager = null,
        IReadOnlyList<CoreCandleData>? candles = null,
        int? maxDslExecutionOps = null)
    {
        if (source == null) return;
        manager?.Projections.InvalidateObject(source);

        if (source is IMainVisibleStartTrackable trackable)
        {
            trackable.TrackMainVisibleStart = false;
            trackable.ClearDerivedState();
        }

        if (candles is { Count: > 0 }
            && !DrawingPinPolicy.IsViewport(source)
            && !DrawingToolPresetService.IsPrototype(source))
        {
            DeferredComputationRecalculator.TryRecalculate(
                source,
                new DrawingCalculationContext(candles, MaxDslExecutionOps: maxDslExecutionOps));
        }
    }

    public static string GetLocalizedReason(MainVisibleStartStatus status)
    {
        string? key = status switch
        {
            MainVisibleStartStatus.ConflictWithPin => "Drawing_MainVisibleStart_ConflictWithPin",
            MainVisibleStartStatus.UnsupportedPanel => "Drawing_MainVisibleStart_UnsupportedPanel",
            MainVisibleStartStatus.UnsupportedChart => "Drawing_MainVisibleStart_UnsupportedChart",
            MainVisibleStartStatus.NonMonotonicData => "Drawing_MainVisibleStart_NonMonotonicData",
            MainVisibleStartStatus.NonOneToOneMapping => "Drawing_MainVisibleStart_NonOneToOneMapping",
            MainVisibleStartStatus.InvalidBarSpan => "Drawing_MainVisibleStart_InvalidBarSpan",
            MainVisibleStartStatus.InsufficientData => "Drawing_MainVisibleStart_InsufficientData",
            MainVisibleStartStatus.LockedOrGrouped => "Drawing_MainVisibleStart_LockedOrGrouped",
            MainVisibleStartStatus.NoVisibleBars => "Drawing_MainVisibleStart_NoVisibleBars",
            MainVisibleStartStatus.NoData => "Drawing_MainVisibleStart_NoData",
            _ => null
        };
        return key != null ? LocalizationManager.Instance.Get(key) : string.Empty;
    }
}

internal static class DrawingViewportRangeResolver
{
    internal sealed class RangeValidationCache
    {
        private IReadOnlyList<CoreCandleData>? _seriesCandles;
        private IReadOnlyList<DateTime>? _seriesTimeMap;
        private long _seriesRevision = long.MinValue;
        private int _seriesCount = -1;
        private MainVisibleStartStatus _seriesStatus;

        private IReadOnlyList<CoreCandleData>? _rangeCandles;
        private IReadOnlyList<DateTime>? _rangeTimeMap;
        private long _rangeRevision = long.MinValue;
        private int _rangeCount = -1;
        private double _viewportX;
        private double _viewportWidth;
        private double _scaleX;
        private ChartType _chartType;
        private double _firstX;
        private double _lastX;
        private bool _rangeValid;
        private int _startIndex;
        private int _endIndex;
        private MainVisibleStartStatus _rangeStatus;

        public bool TryGetSeriesStatus(
            IReadOnlyList<CoreCandleData> candles,
            IReadOnlyList<DateTime>? timeMap,
            long dataRevision,
            out MainVisibleStartStatus status)
        {
            if (ReferenceEquals(_seriesCandles, candles)
                && ReferenceEquals(_seriesTimeMap, timeMap)
                && _seriesRevision == dataRevision
                && _seriesCount == candles.Count)
            {
                status = _seriesStatus;
                return true;
            }
            status = default;
            return false;
        }

        public void StoreSeriesStatus(
            IReadOnlyList<CoreCandleData> candles,
            IReadOnlyList<DateTime>? timeMap,
            long dataRevision,
            MainVisibleStartStatus status)
        {
            _seriesCandles = candles;
            _seriesTimeMap = timeMap;
            _seriesRevision = dataRevision;
            _seriesCount = candles.Count;
            _seriesStatus = status;
        }

        public bool TryGetRange(
            IReadOnlyList<CoreCandleData> candles,
            ICoordinateTransform transform,
            long dataRevision,
            double firstX,
            double lastX,
            out bool valid,
            out int startIndex,
            out int endIndex,
            out MainVisibleStartStatus status)
        {
            if (ReferenceEquals(_rangeCandles, candles)
                && ReferenceEquals(_rangeTimeMap, transform.TimeMap)
                && _rangeRevision == dataRevision
                && _rangeCount == candles.Count
                && _viewportX == transform.ViewportX
                && _viewportWidth == transform.ViewportWidth
                && _scaleX == transform.ScaleX
                && _chartType == transform.Metadata.BaseChartType
                && _firstX == firstX
                && _lastX == lastX)
            {
                valid = _rangeValid;
                startIndex = _startIndex;
                endIndex = _endIndex;
                status = _rangeStatus;
                return true;
            }

            valid = false;
            startIndex = -1;
            endIndex = -1;
            status = default;
            return false;
        }

        public void StoreRange(
            IReadOnlyList<CoreCandleData> candles,
            ICoordinateTransform transform,
            long dataRevision,
            double firstX,
            double lastX,
            bool valid,
            int startIndex,
            int endIndex,
            MainVisibleStartStatus status)
        {
            _rangeCandles = candles;
            _rangeTimeMap = transform.TimeMap;
            _rangeRevision = dataRevision;
            _rangeCount = candles.Count;
            _viewportX = transform.ViewportX;
            _viewportWidth = transform.ViewportWidth;
            _scaleX = transform.ScaleX;
            _chartType = transform.Metadata.BaseChartType;
            _firstX = firstX;
            _lastX = lastX;
            _rangeValid = valid;
            _startIndex = startIndex;
            _endIndex = endIndex;
            _rangeStatus = status;
        }
    }

    public static bool IsSupportedChartType(ChartType chartType) =>
        chartType is ChartType.Candlestick or ChartType.OHLCBar or ChartType.Line
            or ChartType.Area or ChartType.Dot or ChartType.HeikinAshi;

    public static MainVisibleStartStatus ValidateEligibility(
        IChartObject? source,
        IReadOnlyList<CoreCandleData>? candles,
        bool isEffectiveScreenSpace,
        DrawingViewportEligibilityContext? context,
        ICoordinateTransform? transform,
        bool isPrototype = false,
        bool forActivation = false)
    {
        _ = isEffectiveScreenSpace;
        if (source == null || !DrawingPlacementPolicy.IsSupportedTool(source))
        {
            return MainVisibleStartStatus.UnsupportedTool;
        }

        if (source.IsLocked || DrawingDocumentCodec.IsGroupMember(source))
        {
            return MainVisibleStartStatus.LockedOrGrouped;
        }

        if (!isPrototype && source.PanelIndex != -1)
        {
            return MainVisibleStartStatus.UnsupportedPanel;
        }

        if (context is { } ctx)
        {
            if (ctx.IsSymbolSynthetic || ctx.HasSameAxisComparison || !IsSupportedChartType(ctx.ChartType))
            {
                return MainVisibleStartStatus.UnsupportedChart;
            }
            if (!ctx.IsMainWindowVisible)
            {
                return MainVisibleStartStatus.UnsupportedPanel;
            }
        }

        if (transform is GenericCoordinateTransform)
        {
            if (!IsSupportedChartType(transform.Metadata.BaseChartType))
            {
                return MainVisibleStartStatus.UnsupportedChart;
            }
            if (!transform.Metadata.IsMainWindowVisible)
            {
                return MainVisibleStartStatus.UnsupportedPanel;
            }
        }

        if (isPrototype)
        {
            return MainVisibleStartStatus.Eligible;
        }

        if (candles == null || candles.Count == 0)
        {
            return MainVisibleStartStatus.NoData;
        }

        if (!TryValidateSeries(candles, transform?.TimeMap, out var seriesStatus))
        {
            return seriesStatus;
        }

        if (forActivation)
        {
            if (source.Points.Count < 1
                || (source is IMainVisibleStartFrameTool && source.Points.Count < 2))
            {
                return MainVisibleStartStatus.NoData;
            }
        }

        return MainVisibleStartStatus.Eligible;
    }

    public static bool TryValidateSeries(
        IReadOnlyList<CoreCandleData> candles,
        IReadOnlyList<DateTime>? timeMap,
        out MainVisibleStartStatus status)
    {
        if (candles == null || candles.Count == 0)
        {
            status = MainVisibleStartStatus.NoData;
            return false;
        }

        if (timeMap != null && timeMap.Count != candles.Count)
        {
            status = MainVisibleStartStatus.NonOneToOneMapping;
            return false;
        }

        DateTime prev = candles[0].Timestamp;
        if (timeMap != null && timeMap[0] != prev)
        {
            status = MainVisibleStartStatus.NonOneToOneMapping;
            return false;
        }

        for (int i = 1; i < candles.Count; i++)
        {
            DateTime ts = candles[i].Timestamp;
            if (ts <= prev)
            {
                status = MainVisibleStartStatus.NonMonotonicData;
                return false;
            }
            if (timeMap != null && timeMap[i] != ts)
            {
                status = MainVisibleStartStatus.NonOneToOneMapping;
                return false;
            }
            prev = ts;
        }

        status = MainVisibleStartStatus.Eligible;
        return true;
    }

    public static int FindExactTimestampIndex(IReadOnlyList<CoreCandleData> candles, DateTime timestamp)
    {
        int lo = 0;
        int hi = candles.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            DateTime midTime = candles[mid].Timestamp;
            if (midTime == timestamp) return mid;
            if (midTime < timestamp) lo = mid + 1;
            else hi = mid - 1;
        }
        return -1;
    }

    public static int LowerBound(IReadOnlyList<double> centers, double edge)
    {
        int lo = 0;
        int hi = centers.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (centers[mid] < edge) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static int LowerBound(int count, Func<int, double> centerAt, double edge)
    {
        int lo = 0;
        int hi = count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (centerAt(mid) < edge) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    internal static double GetBarCenterX(ICoordinateTransform transform, DateTime timestamp)
    {
        try
        {
            return transform.GetXFromTime(timestamp);
        }
        catch (NotSupportedException)
        {
            return transform.ChartToScreen(new ChartPoint(timestamp, 1m)).X;
        }
    }

    public static bool TryResolveVisibleRange(
        IReadOnlyList<double> centers,
        double left,
        double right,
        out int startIndex,
        out int endIndex,
        out MainVisibleStartStatus status)
    {
        startIndex = -1;
        endIndex = -1;
        if (centers == null || centers.Count == 0)
        {
            status = MainVisibleStartStatus.NoData;
            return false;
        }
        if (!double.IsFinite(left) || !double.IsFinite(right) || right <= left)
        {
            status = MainVisibleStartStatus.NonMonotonicData;
            return false;
        }

        double prev = centers[0];
        if (!double.IsFinite(prev))
        {
            status = MainVisibleStartStatus.NonMonotonicData;
            return false;
        }
        for (int i = 1; i < centers.Count; i++)
        {
            double x = centers[i];
            if (!double.IsFinite(x) || x <= prev)
            {
                status = MainVisibleStartStatus.NonMonotonicData;
                return false;
            }
            prev = x;
        }

        int s = LowerBound(centers, left);
        int e = LowerBound(centers, right) - 1;
        if (s > e)
        {
            status = MainVisibleStartStatus.NoVisibleBars;
            return false;
        }

        startIndex = s;
        endIndex = e;
        status = MainVisibleStartStatus.Eligible;
        return true;
    }

    public static bool TryResolveVisibleRange(
        IReadOnlyList<CoreCandleData>? candles,
        ICoordinateTransform? transform,
        out int startIndex,
        out int endIndex,
        out MainVisibleStartStatus status,
        DrawingViewportEligibilityContext? context = null,
        RangeValidationCache? cache = null,
        long dataRevision = 0)
    {
        startIndex = -1;
        endIndex = -1;

        if (candles == null || candles.Count == 0)
        {
            status = MainVisibleStartStatus.NoData;
            return false;
        }

        if (context is { } ctx)
        {
            if (ctx.IsSymbolSynthetic || ctx.HasSameAxisComparison || !IsSupportedChartType(ctx.ChartType))
            {
                status = MainVisibleStartStatus.UnsupportedChart;
                return false;
            }
            if (!ctx.IsMainWindowVisible)
            {
                status = MainVisibleStartStatus.UnsupportedPanel;
                return false;
            }
        }

        if (transform == null
            || transform is ScreenSpaceCoordinateTransform
            || !double.IsFinite(transform.CanvasWidth) || transform.CanvasWidth <= 0
            || !double.IsFinite(transform.CanvasHeight) || transform.CanvasHeight <= 0
            || !double.IsFinite(transform.ViewportWidth) || transform.ViewportWidth <= 0)
        {
            status = MainVisibleStartStatus.NoData;
            return false;
        }

        if (transform is GenericCoordinateTransform)
        {
            if (!IsSupportedChartType(transform.Metadata.BaseChartType))
            {
                status = MainVisibleStartStatus.UnsupportedChart;
                return false;
            }
            if (!transform.Metadata.IsMainWindowVisible)
            {
                status = MainVisibleStartStatus.UnsupportedPanel;
                return false;
            }
        }

        if (cache == null || !cache.TryGetSeriesStatus(candles, transform.TimeMap, dataRevision, out var seriesStatus))
        {
            TryValidateSeries(candles, transform.TimeMap, out seriesStatus);
            cache?.StoreSeriesStatus(candles, transform.TimeMap, dataRevision, seriesStatus);
        }
        if (seriesStatus != MainVisibleStartStatus.Eligible)
        {
            status = seriesStatus;
            return false;
        }

        int count = candles.Count;
        double firstX = GetBarCenterX(transform, candles[0].Timestamp);
        double lastX = GetBarCenterX(transform, candles[count - 1].Timestamp);
        if (cache != null && cache.TryGetRange(candles, transform, dataRevision, firstX, lastX,
            out bool cachedValid, out int cachedStart, out int cachedEnd, out var cachedStatus))
        {
            startIndex = cachedStart;
            endIndex = cachedEnd;
            status = cachedStatus;
            return cachedValid;
        }

        double prevX = firstX;
        if (!double.IsFinite(prevX))
        {
            status = MainVisibleStartStatus.NonMonotonicData;
            cache?.StoreRange(candles, transform, dataRevision, firstX, lastX, false, -1, -1, status);
            return false;
        }

        for (int i = 1; i < count; i++)
        {
            double x = i == count - 1 ? lastX : GetBarCenterX(transform, candles[i].Timestamp);
            if (!double.IsFinite(x) || x <= prevX)
            {
                status = MainVisibleStartStatus.NonMonotonicData;
                cache?.StoreRange(candles, transform, dataRevision, firstX, lastX, false, -1, -1, status);
                return false;
            }
            prevX = x;
        }

        const double left = 0.0;
        double right = transform.ViewportWidth;
        if (!double.IsFinite(right) || right <= left)
        {
            status = MainVisibleStartStatus.NoData;
            cache?.StoreRange(candles, transform, dataRevision, firstX, lastX, false, -1, -1, status);
            return false;
        }

        int s = LowerBound(count, idx => GetBarCenterX(transform, candles[idx].Timestamp), left);
        int e = LowerBound(count, idx => GetBarCenterX(transform, candles[idx].Timestamp), right) - 1;
        if (s > e)
        {
            status = MainVisibleStartStatus.NoVisibleBars;
            cache?.StoreRange(candles, transform, dataRevision, firstX, lastX, false, -1, -1, status);
            return false;
        }

        startIndex = s;
        endIndex = e;
        status = MainVisibleStartStatus.Eligible;
        cache?.StoreRange(candles, transform, dataRevision, firstX, lastX, true, s, e, status);
        return true;
    }

    public static int FindLastIndexAtOrBefore(IReadOnlyList<CoreCandleData> candles, DateTime timestamp)
    {
        int lo = 0;
        int hi = candles.Count - 1;
        int result = -1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (candles[mid].Timestamp <= timestamp)
            {
                result = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return result;
    }

    public static bool TryResolveVisualAnchors(
        IChartObject source,
        ICoordinateTransform? transform,
        bool isEffectiveScreenSpace,
        out ChartPoint[]? visualAnchors,
        ScreenSpaceCoordinateTransform? viewport = null,
        ChartPoint[]? pinnedAnchors = null)
    {
        visualAnchors = null;
        if (source.Points.Count < 1)
        {
            return false;
        }

        if (isEffectiveScreenSpace)
        {
            if (transform == null) return false;
            try
            {
                visualAnchors = pinnedAnchors ?? PinnedDrawingProjection.ProjectAnchors(source, transform, viewport);
                return visualAnchors.Length == source.Points.Count;
            }
            catch
            {
                return false;
            }
        }

        visualAnchors = new ChartPoint[source.Points.Count];
        for (int i = 0; i < source.Points.Count; i++)
        {
            visualAnchors[i] = source.Points[i];
        }
        return true;
    }

    private static bool TryResolveStoredPointScreenCoords(
        ChartPoint stored,
        ScreenSpaceCoordinateTransform viewport,
        out global::Avalonia.Point screenPt)
    {
        long ticks = stored.Time.Ticks - ScreenSpaceCoordinateTransform.NormalizedTimeBase.Ticks;
        if (ticks < 0 || ticks > ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks || stored.Price is < 0 or > 1)
        {
            screenPt = default;
            return false;
        }
        screenPt = viewport.ChartToScreen(stored);
        return double.IsFinite(screenPt.X) && double.IsFinite(screenPt.Y);
    }

    public static bool TryResolveTrackedRangeWindow(
        IChartObject? source,
        IReadOnlyList<CoreCandleData>? candles,
        ICoordinateTransform? transform,
        bool isEffectiveScreenSpace,
        ScreenSpaceCoordinateTransform? viewport,
        out DrawingTrackedRangeWindow window,
        DrawingViewportEligibilityContext? context = null,
        RangeValidationCache? cache = null,
        long dataRevision = 0,
        bool? trackOverride = null,
        int? barOffsetOverride = null,
        MainVisibleStartEndTarget? endTargetOverride = null)
    {
        window = default;
        if (source is not IMainVisibleStartTrackable trackable
            || !(trackOverride ?? trackable.TrackMainVisibleStart)
            || !DrawingPlacementPolicy.IsSupportedTool(source))
        {
            window = new DrawingTrackedRangeWindow(false, -1, default, null, default, MainVisibleStartStatus.UnsupportedTool);
            return false;
        }

        if (source.PanelIndex != -1)
        {
            window = new DrawingTrackedRangeWindow(false, -1, default, null, default, MainVisibleStartStatus.UnsupportedPanel);
            return false;
        }

        if (!TryResolveVisibleRange(candles, transform, out int startIndex, out _, out var rangeStatus, context, cache, dataRevision))
        {
            window = new DrawingTrackedRangeWindow(false, -1, default, null, default, rangeStatus);
            return false;
        }

        var authorizedCandles = candles!;
        if (source.Points.Count < 1 || (source is IMainVisibleStartFrameTool && source.Points.Count < 2))
        {
            window = new DrawingTrackedRangeWindow(false, -1, default, null, default, MainVisibleStartStatus.NoData);
            return false;
        }

        int clampedOffset = DrawingStoredOptions.ClampMainVisibleStartBarOffset(barOffsetOverride ?? trackable.MainVisibleStartBarOffset);
        long rawStart = (long)startIndex + clampedOffset;
        int calcStartIdx = rawStart < 0 ? 0 : rawStart >= authorizedCandles.Count ? authorizedCandles.Count : (int)rawStart;

        double firstBarCenterX = GetBarCenterX(transform!, authorizedCandles[0].Timestamp);
        double lastBarCenterX = GetBarCenterX(transform!, authorizedCandles[^1].Timestamp);
        if (!double.IsFinite(firstBarCenterX) || !double.IsFinite(lastBarCenterX))
        {
            window = new DrawingTrackedRangeWindow(false, -1, default, null, default, MainVisibleStartStatus.NonMonotonicData);
            return false;
        }

        if (isEffectiveScreenSpace)
        {
            viewport ??= new ScreenSpaceCoordinateTransform(transform!.CanvasWidth, transform.CanvasHeight);
        }

        if (source is IMainVisibleStartFrameTool frameTool)
        {
            var effectiveEndTarget = endTargetOverride ?? frameTool.MainVisibleStartEndTarget;
            DateTime rawEndTime;
            bool leftOfData = false;
            if (isEffectiveScreenSpace)
            {
                if (!TryResolveStoredPointScreenCoords(source.Points[0], viewport!, out var sp0)
                    || !TryResolveStoredPointScreenCoords(source.Points[1], viewport!, out var sp1))
                {
                    window = new DrawingTrackedRangeWindow(false, -1, default, null, default, MainVisibleStartStatus.NoData);
                    return false;
                }

                var boundaryPt = effectiveEndTarget == MainVisibleStartEndTarget.StartBoundary
                    ? (sp0.X <= sp1.X ? sp0 : sp1)
                    : (sp0.X >= sp1.X ? sp0 : sp1);

                if (boundaryPt.X < firstBarCenterX)
                {
                    leftOfData = true;
                    rawEndTime = default;
                }
                else if (boundaryPt.X >= lastBarCenterX)
                {
                    // RM-A right-margin clamp: bypass GenericCoordinateTransform extrapolation fallback to _minTime.
                    rawEndTime = authorizedCandles[^1].Timestamp;
                }
                else
                {
                    rawEndTime = transform!.ScreenToChart(boundaryPt).Time;
                }
            }
            else
            {
                DateTime t0 = source.Points[0].Time;
                DateTime t1 = source.Points[1].Time;
                rawEndTime = effectiveEndTarget == MainVisibleStartEndTarget.StartBoundary
                    ? (t0 <= t1 ? t0 : t1)
                    : (t0 >= t1 ? t0 : t1);
            }

            if (leftOfData || calcStartIdx >= authorizedCandles.Count || rawEndTime < authorizedCandles[0].Timestamp)
            {
                window = new DrawingTrackedRangeWindow(
                    IsEmptyRange: true,
                    CalcStartIndex: calcStartIdx,
                    CalcStartTime: calcStartIdx < authorizedCandles.Count ? authorizedCandles[calcStartIdx].Timestamp : authorizedCandles[^1].Timestamp,
                    CalcEndTime: null,
                    AnchorTime: default,
                    Status: MainVisibleStartStatus.InsufficientData);
                return true;
            }

            DateTime clampedEnd = rawEndTime > authorizedCandles[^1].Timestamp ? authorizedCandles[^1].Timestamp : rawEndTime;
            int endIdx = FindLastIndexAtOrBefore(authorizedCandles, clampedEnd);
            if (endIdx < 0 || endIdx < calcStartIdx)
            {
                window = new DrawingTrackedRangeWindow(
                    IsEmptyRange: true,
                    CalcStartIndex: calcStartIdx,
                    CalcStartTime: authorizedCandles[calcStartIdx].Timestamp,
                    CalcEndTime: endIdx >= 0 ? authorizedCandles[endIdx].Timestamp : clampedEnd,
                    AnchorTime: clampedEnd,
                    Status: MainVisibleStartStatus.InsufficientData);
                return true;
            }

            window = new DrawingTrackedRangeWindow(
                IsEmptyRange: false,
                CalcStartIndex: calcStartIdx,
                CalcStartTime: authorizedCandles[calcStartIdx].Timestamp,
                CalcEndTime: authorizedCandles[endIdx].Timestamp,
                AnchorTime: clampedEnd,
                Status: MainVisibleStartStatus.Eligible);
            return true;
        }

        // 1-Point Cumulative & Pattern tools (2-B1)
        DateTime anchorTime;
        if (isEffectiveScreenSpace)
        {
            if (!TryResolveStoredPointScreenCoords(source.Points[0], viewport!, out var sp))
            {
                window = new DrawingTrackedRangeWindow(false, -1, default, null, default, MainVisibleStartStatus.NoData);
                return false;
            }

            if (sp.X < firstBarCenterX)
            {
                window = new DrawingTrackedRangeWindow(false, -1, default, null, default, MainVisibleStartStatus.InsufficientData);
                return false;
            }

            anchorTime = sp.X >= lastBarCenterX
                ? authorizedCandles[^1].Timestamp
                : transform!.ScreenToChart(sp).Time;
        }
        else
        {
            anchorTime = source.Points[0].Time;
        }

        if (calcStartIdx >= authorizedCandles.Count)
        {
            window = new DrawingTrackedRangeWindow(false, -1, default, null, default, MainVisibleStartStatus.InsufficientData);
            return false;
        }

        window = new DrawingTrackedRangeWindow(
            IsEmptyRange: false,
            CalcStartIndex: calcStartIdx,
            CalcStartTime: authorizedCandles[calcStartIdx].Timestamp,
            CalcEndTime: authorizedCandles[^1].Timestamp,
            AnchorTime: anchorTime,
            Status: MainVisibleStartStatus.Eligible);
        return true;
    }
}
