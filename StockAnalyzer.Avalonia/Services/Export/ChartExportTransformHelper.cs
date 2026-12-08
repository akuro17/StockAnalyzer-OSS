using System;
using System.Collections.Generic;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;

namespace StockAnalyzer.Avalonia.Services.Export;

/// <summary>
/// Shared helper that configures a standalone <see cref="GenericCoordinateTransform"/> for chart export
/// and layout reflow, keeping Time, Index, and ReverseWatch Volume ranges aligned with <see cref="ChartDataCoordinator"/>.
/// </summary>
internal static class ChartExportTransformHelper
{
    public static GenericCoordinateTransform CreateExportTransform(
        ChartLayoutContext layout,
        ChartDataSnapshot snapshot,
        ChartType chartType,
        IReadOnlyList<CoreCandleData>? allCandles,
        bool isSubWindowVisible,
        bool isMainWindowVisible,
        PriceScaleType priceScale,
        ReverseWatchCurveData? reverseWatchData = null)
    {
        var transform = new GenericCoordinateTransform(
            ChartAxisMode.GaplessTime,
            layout.TotalBounds.Width,
            layout.TotalBounds.Height);

        transform.PriceScale = priceScale;
        transform.UpdateCanvasSize(
            layout.TotalBounds.Width,
            layout.TotalBounds.Height,
            layout.ChartArea.X,
            layout.ChartArea.Y,
            layout.ChartArea.Width,
            layout.ChartArea.Height);
        transform.Metadata = new TransformMetadata(isSubWindowVisible, isMainWindowVisible, chartType);

        if (chartType == ChartType.ReverseWatch)
        {
            transform.SetMode(ChartAxisMode.Volume);
            if (reverseWatchData != null)
            {
                var b = reverseWatchData.Bounds;
                transform.SetVolumeRange(b.MinVolume, b.MaxVolume);
                transform.SetPriceRange(b.MinPrice, b.MaxPrice);
            }
            else
            {
                transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);
            }

            return transform;
        }

        if (chartType.IsIndexBased())
        {
            transform.SetMode(ChartAxisMode.Index);
            var indexSource = (snapshot.AllCandles != null && snapshot.AllCandles.Count > 0)
                ? snapshot.AllCandles
                : snapshot.Candles;
            transform.SetTimeMap(ExtractTimestamps(indexSource));
            transform.SetIndexRange(
                snapshot.StartIndex - ChartConstants.IndexSlotHalfWidth,
                snapshot.StartIndex + snapshot.VisibleCandleCount + ChartConstants.IndexSlotHalfWidth);
            transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);
            return transform;
        }

        transform.SetMode(ChartAxisMode.GaplessTime);
        var timeSource = (allCandles != null && allCandles.Count > 0)
            ? allCandles
            : snapshot.AllCandles ?? snapshot.Candles;
        transform.SetTimeMap(ExtractTimestamps(timeSource));

        if (snapshot.Candles.Count > 0)
        {
            TimeSpan interval = ResolveApproxInterval(snapshot);
            long halfTicks = interval.Ticks / 2;
            long startTicks = Math.Max(DateTime.MinValue.Ticks, snapshot.Candles[0].Timestamp.Ticks - halfTicks);
            long endTicks = Math.Min(DateTime.MaxValue.Ticks, snapshot.Candles[^1].Timestamp.Ticks + halfTicks);
            transform.SetTimeRange(new DateTime(startTicks), new DateTime(endTicks));
        }

        transform.SetPriceRange(snapshot.MinPrice, snapshot.MaxPrice);
        return transform;
    }

    private static DateTime[] ExtractTimestamps(IReadOnlyList<CoreCandleData> candles)
    {
        var result = new DateTime[candles.Count];
        for (int i = 0; i < candles.Count; i++)
        {
            result[i] = candles[i].Timestamp;
        }
        return result;
    }

    private static TimeSpan ResolveApproxInterval(ChartDataSnapshot snapshot)
    {
        if (Enum.TryParse<TimeframeType>(snapshot.Timeframe, out var tf))
        {
            return tf switch
            {
                TimeframeType.M1 => TimeSpan.FromMinutes(1),
                TimeframeType.M5 => TimeSpan.FromMinutes(5),
                TimeframeType.M15 => TimeSpan.FromMinutes(15),
                TimeframeType.H1 => TimeSpan.FromHours(1),
                TimeframeType.H4 => TimeSpan.FromHours(4),
                TimeframeType.Daily => TimeSpan.FromDays(1),
                TimeframeType.Weekly => TimeSpan.FromDays(7),
                TimeframeType.Monthly => TimeSpan.FromDays(30),
                _ => TimeSpan.FromDays(1)
            };
        }

        if (snapshot.Candles.Count > 1)
        {
            var diff = snapshot.Candles[1].Timestamp - snapshot.Candles[0].Timestamp;
            if (diff > TimeSpan.Zero)
            {
                return diff;
            }
        }

        return TimeSpan.FromDays(1);
    }
}
