using System.Buffers;
using System.Collections;
using System.Collections.ObjectModel;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Indicators.Chart;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Utilities;
using StockAnalyzer.ZeroAllocation;

namespace StockAnalyzer.Core.Rendering;

/// <summary>Per-render snapshot of the converted elements. Holds the shared work reservation until consumed.</summary>
public sealed class ChartTypeSeries : IDisposable
{
    private IDisposable? _reservation;

    internal ChartTypeSeries(
        CandleData[] candles, ChartImageSeriesMetadata metadata, IDisposable reservation,
        int[]? columns = null, bool[]? yang = null, decimal[]? horizontalValues = null,
        ReverseWatchCurveBounds? xyBounds = null, ComparisonSeriesResult? comparison = null,
        decimal? precedingDotClose = null)
    {
        Candles = Array.AsReadOnly(candles);
        Metadata = metadata;
        _reservation = reservation;
        Columns = columns;
        Yang = yang;
        HorizontalValues = horizontalValues;
        XYBounds = xyBounds;
        Comparison = comparison;
        PrecedingDotClose = precedingDotClose;
    }

    public ReadOnlyCollection<CandleData> Candles { get; }
    public ChartImageSeriesMetadata Metadata { get; }
    internal int[]? Columns { get; }
    internal bool[]? Yang { get; }
    internal decimal[]? HorizontalValues { get; }
    internal ReverseWatchCurveBounds? XYBounds { get; }
    internal ComparisonSeriesResult? Comparison { get; }
    internal decimal? PrecedingDotClose { get; }

    public void Dispose() => Interlocked.Exchange(ref _reservation, null)?.Dispose();
}

/// <summary>A viewport captured in converted element indices, never raw bar indices.</summary>
public readonly record struct ChartElementWindow(int Start, int Count, int FullCount);

/// <summary>Builds a single chart generation from admitted chronological bars; never caches by count.</summary>
public static class ChartTypeSeriesBuilder
{
    public const string LimitExceededCode = "LIMIT_EXCEEDED";

    public static ChartTypeSeries Build(
        ResolvedChartRenderSpec spec,
        IReadOnlyList<CandleData> source,
        int sourceStart,
        int sourceCount,
        IResourceBudgetCoordinator coordinator,
        CancellationToken cancellationToken = default,
        ComparisonAlignedData? comparison = null,
        ChartElementWindow? elementWindow = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(sourceStart);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceCount);
        if (sourceCount == 0 || sourceStart > source.Count - sourceCount)
            throw new AiChartRenderException(AiChartRenderException.InsufficientBarsCode, "There is no source window to render.");

        // The visible end bounds all calculations; when a physical loader holds later bars they are never read here.
        int causalCount = sourceStart + sourceCount;
        if (causalCount < 2)
            throw new AiChartRenderException(AiChartRenderException.InsufficientBarsCode, "At least two source bars are required.");
        int maximum = ChartSeriesCalculationService.MaxGeneratedElements;
        int outputBound = spec.ChartType switch
        {
            ChartType.Renko => (int)Math.Min(maximum, (long)(causalCount - 1) * ChartConstants.MaxIteratedRenkoBricksPerBar),
            ChartType.Kagi => checked(2 * causalCount),
            _ => causalCount,
        };

        // Source conversion buffers, its chronological index, converted elements, output/provenance
        // and list growth capacity can be simultaneously live. Account conservatively using the
        // actual managed elements and the capacities of their buffers, not the eventual PNG length.
        long candleBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<CandleData>();
        long coreBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<CoreCandleData>();
        long adapterSlotBytes = sizeof(long) * 2L + sizeof(decimal) * 4L +
            System.Runtime.CompilerServices.Unsafe.SizeOf<OriginalIndexRange>() + System.Runtime.CompilerServices.Unsafe.SizeOf<ElementDates>();
        long outputStride = checked(
            4 * adapterSlotBytes + coreBytes * 4 + candleBytes * 2 +
            (2L * (System.Runtime.CompilerServices.Unsafe.SizeOf<ChartImageElementSource>() + 4L * IntPtr.Size)) +
            sizeof(decimal) * 2 + sizeof(int) + IntPtr.Size * 8L);
        long sourceStride = checked(coreBytes * 3 + candleBytes * 2 + sizeof(long) * 2 + IntPtr.Size * 2L);
        long comparisonOutputBytes = comparison is null ? 0L : checked((long)comparison.Series.Count * sourceCount *
            System.Runtime.CompilerServices.Unsafe.SizeOf<decimal?>());
        long estimatedBytes = checked((long)causalCount * sourceStride + outputBound * outputStride + comparisonOutputBytes);
        if (!coordinator.TryAcquire(estimatedBytes, out IDisposable? lease) || lease is null)
            throw new AiChartRenderException(LimitExceededCode, "Shared working-memory budget refused chart conversion.");

        try
        {
            var core = new CoreCandleData[causalCount];
            for (int i = 0; i < core.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CandleData c = source[i];
                if (i > 0 && c.Timestamp <= core[i - 1].Timestamp)
                    throw new ArgumentException("Chart source dates must be strictly chronological.", nameof(source));
                core[i] = new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }

            var guarded = new CancellableCoreSource(core, cancellationToken);
            IReadOnlyList<CoreCandleData> converted = core;
            ChartSegmentAdapter? kagiAdapter = null;
            ReadOnlyMemory<OriginalIndexRange> originalRanges = default;
            List<ElementDates>? dates = null;
            ReverseWatchCurveData? reverse = null;
            ComparisonSeriesResult? compared = null;
            decimal? effectiveSize = null;
            switch (spec.ChartType)
            {
                case ChartType.HeikinAshi:
                    converted = HeikinAshiConverter.Convert(guarded);
                    break;
                case ChartType.Renko:
                case ChartType.Kagi:
                {
                    var sizing = spec.Sizing!.Value;
                    effectiveSize = ResolveSize(sizing, guarded);
                    ChartSegmentAdapter adapter = BuildGuiSegments(spec, guarded, effectiveSize.Value, outputBound, cancellationToken);
                    var output = new CoreCandleData[adapter.Count];
                    var times = adapter.Timestamps.Span;
                    var opens = adapter.Opens.Span;
                    var highs = adapter.Highs.Span;
                    var lows = adapter.Lows.Span;
                    var closes = adapter.Closes.Span;
                    var volumes = adapter.Volumes.Span;
                    for (int i = 0; i < output.Length; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output[i] = new(times[i], opens[i], highs[i], lows[i], closes[i], volumes[i]);
                    }
                    converted = output;
                    originalRanges = adapter.OriginalRanges;
                    if (spec.ChartType == ChartType.Kagi)
                    {
                        kagiAdapter = adapter;
                        dates = adapter.ElementDates.ToArray().ToList();
                    }
                    break;
                }
                case ChartType.PointAndFigure:
                {
                    var output = new List<CoreCandleData>();
                    dates = new List<ElementDates>();
                    effectiveSize = ResolveSize(spec.Sizing!.Value, guarded);
                    PointAndFigureConverter.Convert(guarded, effectiveSize.Value, spec.Reversal!.Value, output, spec.Sizing.Value.Rounding, dates);
                    converted = output;
                    break;
                }
                case ChartType.ThreeLineBreak:
                {
                    var blocks = ThreeLineBreakConverter.Convert(guarded, spec.LineCount!.Value, spec.Tolerance!.Value, spec.MinimumMove!.Value);
                    converted = blocks.Select(b => new CoreCandleData(b.EndDate, b.OpenPrice, b.High, b.Low, b.ClosePrice, 0)).ToArray();
                    break;
                }
                case ChartType.ReverseWatch:
                {
                    var rw = spec.ReverseWatch!;
                    if (causalCount < rw.Period)
                        throw new AiChartRenderException(AiChartRenderException.InsufficientBarsCode, "The source window is shorter than the Reverse Watch period.");
                    reverse = new ReverseWatchAnalysisService().Calculate(CausalCandles(source, causalCount, cancellationToken),
                        rw.Period, isMaBased: rw.IsMaBased, isLogScaleVolume: rw.IsLogScaleVolume, dataCount: Math.Min(sourceCount, rw.DataCount));
                    converted = reverse.Points.Select(x => new CoreCandleData(x.Date, x.PriceAverage, x.PriceAverage, x.PriceAverage, x.PriceAverage, 0)).ToArray();
                    break;
                }
                case ChartType.RelativePerformance:
                {
                    if (comparison is null)
                        throw new AiChartRenderException(AiChartRenderException.InsufficientBarsCode, "A comparison source snapshot is required.");
                    compared = ComparisonSeriesCalculator.Calculate(comparison, sourceStart, sourceCount,
                        spec.ComparisonMode!.Value, spec.ComparisonZScorePeriod!.Value);
                    break;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var convertedStart = 0;
            DateTime earliestVisible = core[sourceStart].Timestamp;
            while (convertedStart < converted.Count && converted[convertedStart].Timestamp < earliestVisible)
            {
                cancellationToken.ThrowIfCancellationRequested();
                convertedStart++;
            }
            if (reverse is not null)
                convertedStart = Math.Max(convertedStart, converted.Count - spec.ReverseWatch!.DataCount);
            int visibleCount = converted.Count - convertedStart;
            if (elementWindow is { } window)
            {
                if (window.FullCount != converted.Count || window.Start < 0 || window.Count <= 0 ||
                    window.Count > converted.Count || window.Start > converted.Count - window.Count)
                    throw new AiChartRenderException(AiChartRenderException.InsufficientBarsCode,
                        "The converted chart does not match the captured visible element window.");
                convertedStart = window.Start;
                visibleCount = window.Count;
            }
            if (visibleCount == 0)
                throw new AiChartRenderException(AiChartRenderException.InsufficientBarsCode, "No converted elements are present in the requested source window.");

            var candles = new CandleData[visibleCount];
            var sources = new ChartImageElementSource[visibleCount];
            bool[]? yang = kagiAdapter is null ? null : new bool[visibleCount];
            decimal[]? horizontal = reverse is null ? null : new decimal[visibleCount];
            int[]? columns = null;
            if (kagiAdapter is not null)
            {
                var map = new List<int>(converted.Count);
                KagiColumns.BuildColumnMap(converted, spec.InitialColumn ?? 0, map);
                columns = map.GetRange(convertedStart, visibleCount).ToArray();
            }

            int sourceIndex = 0;
            for (int i = 0; i < visibleCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int slot = convertedStart + i;
                CoreCandleData c = converted[slot];
                DateTime date = dates is null || slot >= dates.Count ? c.Timestamp : dates[slot].End;
                while (sourceIndex + 1 < core.Length && core[sourceIndex + 1].Timestamp <= date)
                    sourceIndex++;
                OriginalIndexRange? range = originalRanges.IsEmpty ? null : originalRanges.Span[slot];
                sources[i] = new(sourceIndex, core[sourceIndex].Timestamp, range?.Start, range?.Length,
                    columns is null ? null : columns[i], reverse?.Points[slot].VolumeAverage, reverse?.Points[slot].PriceAverage);
                candles[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, checked((long)c.Volume));
                if (yang is not null) yang[i] = kagiAdapter!.Volumes.Span[slot] == 1L;
                if (horizontal is not null) horizontal[i] = reverse!.Points[slot].VolumeAverage;
            }

            return new ChartTypeSeries(candles,
                new(spec.AxisKind, causalCount, converted.Count, convertedStart, visibleCount, Array.AsReadOnly(sources), spec, effectiveSize, sourceCount, reverse?.Bounds.MinVolume, reverse?.Bounds.MaxVolume),
                lease, columns, yang, horizontal, reverse?.Bounds, compared,
                spec.ChartType == ChartType.Dot && convertedStart > 0 ? converted[convertedStart - 1].Close : null);
        }
        catch (ChartKernelLimitException ex)
        {
            lease.Dispose();
            throw new AiChartRenderException(LimitExceededCode, ex.Message);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static ChartSegmentAdapter BuildGuiSegments(ResolvedChartRenderSpec spec,
        IReadOnlyList<CoreCandleData> source, decimal size, int outputBound, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rented = ArrayPool<ZeroAllocCandleData>.Shared.Rent(source.Count);
        try
        {
            for (int i = 0; i < source.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var item = source[i];
                rented[i] = new ZeroAllocCandleData(item.Timestamp, item.Open, item.High, item.Low, item.Close, checked((long)item.Volume));
            }
            var input = rented.AsMemory(0, source.Count);
            var rounding = spec.Sizing!.Value.Rounding;
            return spec.ChartType == ChartType.Renko
                ? RenkoCalculator.CalculateStrict(input, new(size, spec.Reversal!.Value, rounding), outputBound, token)
                : KagiCalculator.CalculateStrict(input, new(size, rounding), outputBound, token);
        }
        finally
        {
            ArrayPool<ZeroAllocCandleData>.Shared.Return(rented, clearArray: true);
        }
    }

    private static decimal ResolveSize(BlockChartSizingSpec s, IReadOnlyList<CoreCandleData> source) =>
        AutoBoxSizeCalculator.Calculate(s.Mode, source, s.ManualSize, s.AtrPeriod, s.AtrMultiplier, s.Rounding, s.Fallback, source[^1].Close, s.Percentage);

    private static IEnumerable<CandleData> CausalCandles(IReadOnlyList<CandleData> input, int count, CancellationToken token)
    {
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            yield return input[i];
        }
    }

    private sealed class CancellableCoreSource(CoreCandleData[] values, CancellationToken token) : IReadOnlyList<CoreCandleData>
    {
        public int Count => values.Length;
        public CoreCandleData this[int index] { get { token.ThrowIfCancellationRequested(); return values[index]; } }
        public IEnumerator<CoreCandleData> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
