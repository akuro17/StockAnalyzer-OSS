using System;
using System.Collections.Generic;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Avalonia.Views.Chart;

/// <summary>
/// Single source of truth for snapping a chart-area-local horizontal pointer position
/// to the corresponding element index and timestamp across time-series and index-based charts.
/// </summary>
internal static class CrosshairDateResolver
{
    /// <summary>
    /// Resolves the index within <paramref name="candles"/> that corresponds to <paramref name="localX"/>
    /// (chart-area-local X coordinate in pixels). Returns -1 if <paramref name="candles"/> is empty,
    /// <paramref name="chartType"/> is <see cref="ChartType.ReverseWatch"/>, or the numeric coordinate is non-finite.
    /// </summary>
    public static int ResolveCandleIndex(
        IReadOnlyList<CoreCandleData>? candles,
        int snapshotStartIndex,
        IReadOnlyList<int>? kagiColumnMap,
        ChartType chartType,
        ICoordinateTransform? transform,
        double localX)
    {
        if (candles == null || candles.Count == 0 || transform == null) return -1;
        if (chartType == ChartType.ReverseWatch) return -1;

        bool isIndexMode = transform is GenericCoordinateTransform gct
            ? gct.Mode == ChartAxisMode.Index
            : chartType.IsIndexBased();

        if (isIndexMode)
        {
            double pointerColumn = transform is GenericCoordinateTransform numericAxis
                ? numericAxis.ScreenToNumeric(new global::Avalonia.Point(localX, 0)).x
                : (double)transform.ScreenToChart(new global::Avalonia.Point(localX, 0)).Time.Ticks;

            if (!double.IsFinite(pointerColumn)) return -1;

            int absoluteIdx = (chartType == ChartType.Renko || chartType == ChartType.ThreeLineBreak)
                ? (int)Math.Floor(pointerColumn)
                : (int)Math.Floor(pointerColumn + ChartConstants.IndexSlotHalfWidth);

            int localIdx;
            if (chartType == ChartType.Kagi && kagiColumnMap != null && kagiColumnMap.Count == candles.Count)
            {
                int low = 0;
                int high = kagiColumnMap.Count - 1;
                int bestMatch = 0;
                while (low <= high)
                {
                    int mid = low + (high - low) / 2;
                    if (kagiColumnMap[mid] <= absoluteIdx)
                    {
                        bestMatch = mid;
                        low = mid + 1;
                    }
                    else
                    {
                        high = mid - 1;
                    }
                }
                localIdx = bestMatch;
            }
            else
            {
                localIdx = absoluteIdx - snapshotStartIndex;
            }

            return Math.Clamp(localIdx, 0, candles.Count - 1);
        }

        var point = transform.ScreenToChart(new global::Avalonia.Point(localX, 0));
        return FindClosestIndex(candles, point.Time);
    }

    /// <summary>
    /// Resolves the snapped timestamp of the element in <paramref name="snapshot"/> at <paramref name="localX"/>.
    /// </summary>
    public static DateTime? ResolveDateAt(
        ChartDataSnapshot snapshot,
        ChartType chartType,
        ICoordinateTransform? transform,
        double localX)
    {
        int index = ResolveCandleIndex(
            snapshot.Candles,
            snapshot.StartIndex,
            snapshot.KagiColumnMap,
            chartType,
            transform,
            localX);

        if (index < 0 || index >= snapshot.Candles.Count) return null;
        return snapshot.Candles[index].Timestamp;
    }

    /// <summary>
    /// Finds the index in ascending chronological <paramref name="candles"/> whose timestamp is closest to <paramref name="targetTime"/>.
    /// </summary>
    public static int FindClosestIndex(IReadOnlyList<CoreCandleData>? candles, DateTime targetTime)
    {
        if (candles == null || candles.Count == 0) return -1;
        if (candles.Count == 1) return 0;

        int min = 0;
        int max = candles.Count - 1;

        if (targetTime <= candles[min].Timestamp) return min;
        if (targetTime >= candles[max].Timestamp) return max;

        while (min <= max)
        {
            int mid = min + (max - min) / 2;
            DateTime midTime = candles[mid].Timestamp;

            if (midTime == targetTime) return mid;
            if (midTime < targetTime) min = mid + 1;
            else max = mid - 1;
        }

        if (min >= candles.Count) return candles.Count - 1;
        if (min <= 0) return 0;

        DateTime t1 = candles[min - 1].Timestamp;
        DateTime t2 = candles[min].Timestamp;

        return (targetTime - t1) <= (t2 - targetTime) ? min - 1 : min;
    }
}
