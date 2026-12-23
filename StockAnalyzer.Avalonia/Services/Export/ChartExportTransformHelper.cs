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
            if (snapshot.UseExportColumnBounds && snapshot.KagiColumnMap is { Count: > 0 } columns)
                transform.SetIndexRange(columns[0] - ChartConstants.IndexSlotHalfWidth,
                    columns[^1] + ChartConstants.IndexSlotHalfWidth);
            else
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

    internal static StockAnalyzer.Core.Rendering.ChartTypeSeries CreateTypedExportSeries(
        ChartDataSnapshot snapshot, int sourceStart, int sourceCount,
        StockAnalyzer.Core.Services.IResourceBudgetCoordinator budget, System.Threading.CancellationToken token,
        StockAnalyzer.Core.Rendering.ChartElementWindow? elementWindow = null)
    {
        var generation = snapshot.TypedExportGeneration
            ?? throw new InvalidOperationException("No same-generation typed chart inputs are available.");
        CheckGeneration(generation, token);
        if (generation.Source is System.Collections.Immutable.ImmutableArray<CoreCandleData>)
            return Build(generation.Source); // Ownership transferred by the data loader; no new history allocation.

        // The legacy public setter also accepts borrowed sources (for example custom hosts).
        // Copy references to immutable candle records only on an explicit typed render, and
        // only after admitting the copy to the same process budget as the conversion.
        long bytes = checked(4L * IntPtr.Size + (long)generation.SourceCount * IntPtr.Size);
        if (!budget.TryAcquire(bytes, out var captureLease) || captureLease is null)
            throw new StockAnalyzer.Core.Rendering.AiChartRenderException(
                StockAnalyzer.Core.Rendering.ChartTypeSeriesBuilder.LimitExceededCode,
                "Shared working-memory budget refused the chart source snapshot.");
        using (captureLease)
        {
            CheckGeneration(generation, token);
            var captured = new CoreCandleData[generation.SourceCount];
            for (int i = 0; i < captured.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                captured[i] = generation.Source[i];
            }
            CheckGeneration(generation, token);
            for (int i = 0; i < captured.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (captured[i] != generation.Source[i])
                    throw new InvalidOperationException("The captured chart source changed during export admission.");
            }
            CheckGeneration(generation, token);
            return Build(captured);
        }

        StockAnalyzer.Core.Rendering.ChartTypeSeries Build(IReadOnlyList<CoreCandleData> source)
        {
            var built = StockAnalyzer.Core.Rendering.ChartTypeSeriesBuilder.Build(generation.Spec,
                new SnapshotCandleSource(source), sourceStart, sourceCount, budget, token, elementWindow: elementWindow);
            try
            {
                CheckGeneration(generation, token);
                return built;
            }
            catch
            {
                built.Dispose();
                throw;
            }
        }
    }

    private static void CheckGeneration(TypedChartExportGeneration generation, System.Threading.CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        generation.Lifetime.ThrowIfCancellationRequested();
        if (generation.CanPublish?.Invoke() == false || generation.Source.Count != generation.SourceCount)
            throw new InvalidOperationException("The source chart generation is no longer current.");
    }

    // Convert only as indexed by the admitted Core builder; never materialize a second CandleData history here.
    private sealed class SnapshotCandleSource(IReadOnlyList<CoreCandleData> source)
        : IReadOnlyList<CandleData>
    {
        public int Count => source.Count;

        public CandleData this[int index]
        {
            get
            {
                CoreCandleData c = source[index];
                return new(c.Timestamp, c.Open, c.High, c.Low, c.Close, checked((long)c.Volume));
            }
        }

        public IEnumerator<CandleData> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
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
        if (Enum.TryParse<TimeframeType>(snapshot.Timeframe, out var tf) && Enum.IsDefined(tf))
        {
            return ChartDataCoordinator.GetTimeInterval(tf);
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
