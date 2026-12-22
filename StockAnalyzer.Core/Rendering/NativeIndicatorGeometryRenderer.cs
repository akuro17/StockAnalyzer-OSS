using System.Collections.Immutable;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Chart;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Rendering;

/// <summary>A resolved dedicated volume-axis range and frozen colors. Range policy belongs to the viewport owner.</summary>
internal readonly record struct NativeVolumeGeometry(decimal Min, decimal Max, bool UseUpDownColors,
    IndicatorColor Color, IndicatorColor UpColor, IndicatorColor DownColor)
{
    internal SKColor ColorFor(CandleData candle) => (UseUpDownColors
        ? candle.Close >= candle.Open ? UpColor : DownColor
        : Color).ToSKColor();
}

internal sealed class NativeGranvilleGeometry(sbyte[] codes, SKColor[] colors, IDisposable lease) : IDisposable
{
    public const sbyte Missing = sbyte.MinValue;
    private IDisposable? _lease = lease;

    public ReadOnlySpan<sbyte> Codes => codes;
    public SKColor ColorAt(int slot) => colors[slot];
    public void Dispose() => Interlocked.Exchange(ref _lease, null)?.Dispose();
}

/// <summary>Only canonical dedicated time-bar prices and trend from admitted source and settings.</summary>
internal sealed class NativeBlockPriceGeometry(
    IReadOnlyList<decimal?> close, IReadOnlyList<decimal?> reversal, IReadOnlyList<decimal?> trend, IReadOnlyList<decimal?>? update,
    bool useUpDownColors, SKColor color, SKColor up, SKColor down, SKColor reversalColor, SKColor updateColor,
    float thickness, float dotRadius, IDisposable lease) : IDisposable
{
    private IDisposable? _lease = lease;

    public IReadOnlyList<decimal?> Close { get; } = close;
    public IReadOnlyList<decimal?> Reversal { get; } = reversal;
    public IReadOnlyList<decimal?>? Update { get; } = update;
    public SKColor ReversalColor { get; } = reversalColor;
    public SKColor UpdateColor { get; } = updateColor;
    public float Thickness { get; } = thickness;
    public float DotRadius { get; } = dotRadius;
    public SKColor ArrivingColor(int index) => !useUpDownColors || trend[index] is not { } flag
        ? color
        : flag >= IndicatorDefaultConstants.BlockChartOverlayUpTrendThreshold ? up : down;
    public void Dispose() => Interlocked.Exchange(ref _lease, null)?.Dispose();
}

/// <summary>One immutably owned source for a cropped Kagi overlay. Supplied price series are comparison evidence only.</summary>
internal sealed record NativeKagiHistory(ResolvedChartRenderSpec Spec, ImmutableArray<CoreCandleData> Source,
    int Start, int Count, NativeGeometryDomain Domain, NativeGeometryProvenance Provenance,
    ImmutableArray<decimal?> ExpectedClose, ImmutableArray<decimal?> ExpectedReversal, ImmutableArray<decimal?> ExpectedTrend);

internal sealed class NativeKagiHistoryImage(ChartTypeSeries typed, NativeBlockPriceGeometry overlay) : IDisposable
{
    public ChartTypeSeries Typed { get; } = typed;
    public NativeBlockPriceGeometry Overlay { get; } = overlay;
    public void Dispose()
    {
        Overlay.Dispose();
        Typed.Dispose();
    }
}

internal static class NativeIndicatorGeometryRenderer
{
    // The existing dedicated Volume histogram geometry. This is not the legacy image volume bar width.
    private const float HistogramWidthFraction = 0.8f;

    internal static AiChartRenderException Refuse(string detail) =>
        new(NativeGeometryDecision.NotRenderableCode, detail);

    internal static NativeVolumeGeometry PrepareVolume(ChartTypeSeries typed, NativeGeometryDomain domain,
        NativeGeometryInput input, CoreIndicatorSettings setting, decimal min, decimal max, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (setting.TypeEnum != IndicatorType.Volume || !setting.IsEnabled || setting.IsOverlay || setting.Offset != 0
            || !SeriesRenderStyleCatalog.IsSeriesVisible(setting, IndicatorResult.MainSeriesName)
            || SeriesRenderStyleCatalog.ResolveEffectivePrimitive(setting, IndicatorResult.MainSeriesName) != SeriesPrimitiveType.Histogram)
            throw Refuse("Unconnected Volume style or placement; a visible unshifted dedicated histogram is required.");

        cancellationToken.ThrowIfCancellationRequested();
        NativeGeometryDecision decision = IndicatorGeometryCatalog.Evaluate(IndicatorType.Volume,
            typed.Metadata.EffectiveParameters, domain, input);
        if (!decision.HasEligibleEvidence)
            throw Refuse($"Volume evidence refused: {decision.Disposition}.");

        if (max <= min || min < 0m && max > decimal.MaxValue + min)
            throw Refuse("The resolved volume-axis range is not representable.");

        IReadOnlyList<CoreCandleData> bars = input.TimeBars!;
        if (bars.Count != typed.Candles.Count || bars.Count < 2 || bars.Count != typed.Metadata.Sources.Count)
            throw Refuse("The Volume evidence does not identify the selected image window.");
        long spacing = bars[1].Timestamp.Ticks - bars[0].Timestamp.Ticks;
        for (int i = 0; i < bars.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CoreCandleData fromIndicator = bars[i];
            CandleData actual = typed.Candles[i];
            if (fromIndicator.Timestamp.Ticks != actual.Timestamp.Ticks
                || fromIndicator.Timestamp.Kind != actual.Timestamp.Kind
                || fromIndicator.Timestamp.Ticks != typed.Metadata.Sources[i].SourceDate.Ticks
                || fromIndicator.Timestamp.Kind != typed.Metadata.Sources[i].SourceDate.Kind
                || fromIndicator.Open != actual.Open || fromIndicator.High != actual.High
                || fromIndicator.Low != actual.Low || fromIndicator.Close != actual.Close
                || fromIndicator.Volume != actual.Volume)
                throw Refuse("The Volume evidence does not match the rendered bar source.");
            if (i > 0 && fromIndicator.Timestamp.Ticks - bars[i - 1].Timestamp.Ticks != spacing)
                throw Refuse("This Volume geometry binding requires an equal-spacing time window.");
        }

        return new(min, max, setting.UseUpDownColors, setting.Color, setting.UpColor, setting.DownColor);
    }

    internal static NativeBlockPriceGeometry PrepareBlockPriceOverlay(IndicatorType type, ChartTypeSeries typed,
        NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting, IResourceBudgetCoordinator budget,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        bool hasUpdate = type is IndicatorType.Renko or IndicatorType.PointAndFigure;
        CoreIndicatorParameterBase? parameters = setting.ParameterObject;
        if (setting.TypeEnum != type || !setting.IsEnabled || !setting.IsOverlay || setting.Offset != 0
            || (type switch
            {
                IndicatorType.Kagi => parameters is not CoreKagiChartParameter,
                IndicatorType.Renko => parameters is not CoreRenkoChartParameter { SizingMode: ChartSizingMode.Fixed },
                IndicatorType.PointAndFigure => parameters is not CorePointAndFigureChartParameter { SizingMode: ChartSizingMode.Fixed },
                IndicatorType.ThreeLineBreak => parameters is not CoreThreeLineBreakChartParameter,
                _ => true,
            }))
            throw Refuse($"The {type} overlay requires an enabled unshifted price-panel setting; Renko and Point and Figure require a fixed size.");

        float thickness = (float)setting.Thickness;
        if (!float.IsFinite(thickness) || thickness <= 0f)
            throw Refuse($"The {type} stroke thickness is not representable.");
        if (input.TimeBars is not { Count: >= 2 } source || source.Count != typed.Candles.Count
            || typed.Metadata.VisibleStart != 0 || typed.Metadata.VisibleCount != source.Count
            || typed.Metadata.SourceBarCount != source.Count || typed.Metadata.Sources.Count != source.Count)
            throw Refuse($"The {type} evidence does not identify the full selected source window.");

        NativeGeometryDecision decision = IndicatorGeometryCatalog.Evaluate(type,
            typed.Metadata.EffectiveParameters, domain, input);
        if (!decision.HasEligibleEvidence)
            throw Refuse($"{type} evidence refused: {decision.Disposition}.");

        NativeGeometryProvenance provenance = input.Provenance!;
        if (provenance.Start.Kind != source[0].Timestamp.Kind || provenance.End.Kind != source[^1].Timestamp.Kind
            || domain.Cutoff.Kind != source[^1].Timestamp.Kind)
            throw Refuse($"The {type} provenance timestamps do not match the source clock.");

        long spacing = source[1].Timestamp.Ticks - source[0].Timestamp.Ticks;
        for (int i = 0; i < source.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CoreCandleData bar = source[i];
            CandleData actual = typed.Candles[i];
            var owner = typed.Metadata.Sources[i];
            if (bar.Timestamp.Ticks != actual.Timestamp.Ticks || bar.Timestamp.Kind != actual.Timestamp.Kind
                || owner.SourceIndex != i || bar.Timestamp.Ticks != owner.SourceDate.Ticks
                || bar.Timestamp.Kind != owner.SourceDate.Kind || bar.Open != actual.Open
                || bar.High != actual.High || bar.Low != actual.Low || bar.Close != actual.Close || bar.Volume != actual.Volume)
                throw Refuse($"The {type} evidence does not match the rendered bar source.");
            if (i > 0 && bar.Timestamp.Ticks - source[i - 1].Timestamp.Ticks != spacing)
                throw Refuse($"This {type} geometry binding requires an equal-spacing time window.");
        }

        ICoreIndicator producer;
        long producerWindowBytes = 0;
        try
        {
            if (type == IndicatorType.Renko)
            {
                // The registered factory and producer apply the existing sizing/reversal
                // validation to a frozen parameter, rather than treating it as a primary chart.
                if (parameters!.Clone() is not CoreRenkoChartParameter { SizingMode: ChartSizingMode.Fixed } frozenParameters)
                    throw Refuse("The Renko overlay requires a frozen fixed-size setting.");
                producer = IndicatorFactory.Default.Create(type, frozenParameters) as CoreRenkoChartIndicator
                    ?? throw Refuse("The registered Renko time-series producer is unavailable.");
            }
            else if (type == IndicatorType.PointAndFigure)
            {
                if (parameters!.Clone() is not CorePointAndFigureChartParameter { SizingMode: ChartSizingMode.Fixed } frozenParameters)
                    throw Refuse("The Point and Figure overlay requires a frozen fixed-size setting.");
                producer = IndicatorFactory.Default.Create(type, frozenParameters) as CorePointAndFigureChartIndicator
                    ?? throw Refuse("The registered Point and Figure time-series producer is unavailable.");
            }
            else if (type == IndicatorType.ThreeLineBreak)
            {
                if (parameters!.Clone() is not CoreThreeLineBreakChartParameter frozenParameters)
                    throw Refuse("The Three Line Break overlay requires its own frozen setting.");
                producer = IndicatorFactory.Default.Create(type, frozenParameters) as CoreThreeLineBreakChartIndicator
                    ?? throw Refuse("The registered Three Line Break time-series producer is unavailable.");
                // The engine admits one temporary block before trimming to NumberOfLines.
                producerWindowBytes = checked((frozenParameters.NumberOfLines + 1L)
                    * System.Runtime.CompilerServices.Unsafe.SizeOf<ThreeLineBreakBlock>());
            }
            else
            {
                var kagi = new CoreKagiChartIndicator();
                kagi.Configure(parameters!);
                producer = kagi;
            }
        }
        catch (ArgumentException error)
        {
            throw Refuse($"Invalid {type} parameters: {error.Message}");
        }

        string reversalName = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        string trendName = IndicatorSeriesNames.UpTrendFlag;
        string updateName = CoreBlockChartOverlayIndicatorBase.UpdateSeriesName;
        BlockPriceStyle style = CaptureBlockPriceStyle(setting, thickness, hasUpdate);
        int count = source.Count;
        long payloadBytes = BlockOverlayPayloadBytes(count, count, hasUpdate, producerWindowBytes, copySource: true);
        if (!budget.TryAcquire(payloadBytes, out IDisposable? lease) || lease is null)
            throw new AiChartRenderException(ChartTypeSeriesBuilder.LimitExceededCode, $"Shared memory budget refused the {type} price overlay.");

        try
        {
            var frozen = new CoreCandleData[count];
            for (int i = 0; i < frozen.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CandleData c = typed.Candles[i];
                frozen[i] = new(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }

            IIndicatorResult calculated = producer.Calculate(new CancellableBlockBars(frozen, cancellationToken));
            // The synchronous producer can report any caught exception as failure.
            // Preserve cancellation identity before interpreting its result.
            cancellationToken.ThrowIfCancellationRequested();
            var close = calculated.MainValues;
            var reversal = calculated.GetSeries(reversalName);
            var trend = calculated.GetSeries(trendName);
            var update = hasUpdate ? calculated.GetSeries(updateName) : null;
            var supplied = input.Calculation!;
            var suppliedClose = supplied.MainValues;
            var suppliedReversal = supplied.GetSeries(reversalName);
            var suppliedTrend = supplied.GetSeries(trendName);
            var suppliedUpdate = hasUpdate ? supplied.GetSeries(updateName) : null;
            if (!calculated.IsSuccessful || close.Count != count || reversal.Count != count || trend.Count != count
                || suppliedClose.Count != count || suppliedReversal.Count != count || suppliedTrend.Count != count
                || calculated.HasSeries(updateName) != hasUpdate
                || (hasUpdate && (update?.Count != count || suppliedUpdate?.Count != count)))
                throw Refuse($"The canonical {type} series could not be calculated for the admitted source.");

            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (close[i] != suppliedClose[i] || reversal[i] != suppliedReversal[i] || trend[i] != suppliedTrend[i]
                    || (hasUpdate && update![i] != suppliedUpdate![i]))
                    throw Refuse($"The supplied {type} series do not match the current source and parameters.");
            }

            return style.Create(close, reversal, trend, update, lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private readonly record struct BlockPriceStyle(bool UseUpDown, SKColor Color, SKColor Up, SKColor Down,
        SKColor Reversal, SKColor Update, float Thickness, float Radius)
    {
        public NativeBlockPriceGeometry Create(IReadOnlyList<decimal?> close, IReadOnlyList<decimal?> reversal,
            IReadOnlyList<decimal?> trend, IReadOnlyList<decimal?>? update, IDisposable lease)
            => new(close, reversal, trend, update, UseUpDown, Color, Up, Down, Reversal, Update, Thickness, Radius, lease);
    }

    private static BlockPriceStyle CaptureBlockPriceStyle(CoreIndicatorSettings setting, float thickness, bool hasUpdate)
    {
        double diameter = double.IsFinite(setting.DotSize)
            ? setting.DotSize : IndicatorDefaultConstants.BlockChartOverlayDefaultDotSize;
        float radius = (float)(Math.Clamp(diameter, IndicatorDefaultConstants.BlockChartOverlayMinDotSize,
            IndicatorDefaultConstants.BlockChartOverlayMaxDotSize) / 2d);
        SKColor color = setting.Color.ToSKColor();
        SKColor reversal = SeriesRenderStyleCatalog.FindSeriesConfig(setting, nameof(CoreBlockChartOverlayIndicatorBase.Reversal))
            ?.Color.ToSKColor() ?? color;
        SKColor update = hasUpdate
            ? SeriesRenderStyleCatalog.FindSeriesConfig(setting, CoreBlockChartOverlayIndicatorBase.UpdateSeriesName)
                ?.Color.ToSKColor() ?? color
            : default;
        return new(setting.UseUpDownColors, color, setting.UpColor.ToSKColor(), setting.DownColor.ToSKColor(),
            reversal, update, thickness, radius);
    }

    private static long BlockOverlayPayloadBytes(int causalCount, int visibleCount, bool hasUpdate, long producerWindowBytes, bool copySource)
    {
        // The mapper's pooled valid bars and all canonical series use the causal
        // prefix. Only visible adjacent pairs can produce step vertices or dots.
        long pointLimit = 3L * (visibleCount - 1);
        long dotLimit = (hasUpdate ? 2L : 1L) * visibleCount;
        long seriesCount = hasUpdate ? 4L : 3L;
        long structBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<CoreCandleData>();
        long nullablePriceBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<decimal?>();
        return checked(((copySource ? causalCount : 0L) + Math.Max(16L, 2L * causalCount)) * structBytes
            + 3L * seriesCount * causalCount * nullablePriceBytes
            + pointLimit * (2L * sizeof(float) + sizeof(byte)) + dotLimit * 3L * sizeof(float)
            + System.Runtime.CompilerServices.Unsafe.SizeOf<AiChartPanelRect>() + producerWindowBytes);
    }

    internal static NativeKagiHistoryImage PrepareKagiHistory(NativeKagiHistory history, CoreIndicatorSettings setting,
        IResourceBudgetCoordinator budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        int causalCount = ValidateKagiHistoryWindow(history, cancellationToken);

        if (setting.TypeEnum != IndicatorType.Kagi || !setting.IsEnabled || !setting.IsOverlay || setting.Offset != 0
            || setting.ParameterObject?.Clone() is not CoreKagiChartParameter frozenParameters)
            throw Refuse("The warm Kagi overlay requires its own enabled unshifted price-panel setting.");
        float thickness = (float)setting.Thickness;
        if (!float.IsFinite(thickness) || thickness <= 0f)
            throw Refuse("The Kagi stroke thickness is not representable.");
        BlockPriceStyle style = CaptureBlockPriceStyle(setting, thickness, hasUpdate: false);

        ICoreIndicator producer;
        try
        {
            producer = IndicatorFactory.Default.Create(IndicatorType.Kagi, frozenParameters) as CoreKagiChartIndicator
                ?? throw Refuse("The registered Kagi time-series producer is unavailable.");
        }
        catch (ArgumentException error)
        {
            throw Refuse($"Invalid Kagi parameters: {error.Message}");
        }

        long payload = BlockOverlayPayloadBytes(causalCount, history.Count, hasUpdate: false, producerWindowBytes: 0, copySource: false);
        if (!budget.TryAcquire(payload, out IDisposable? lease) || lease is null)
            throw new AiChartRenderException(ChartTypeSeriesBuilder.LimitExceededCode, "Shared memory budget refused the Kagi causal price overlay.");

        ChartTypeSeries? typed = null;
        try
        {
            // Both views share one immutable array and expose only the admitted prefix.
            var prefix = new BoundedKagiHistory(history.Source, causalCount, cancellationToken);
            typed = ChartTypeSeriesBuilder.Build(history.Spec, prefix, history.Start, history.Count, budget, cancellationToken);
            IIndicatorResult calculated = producer.Calculate(prefix);
            cancellationToken.ThrowIfCancellationRequested();

            var close = calculated.MainValues;
            var reversal = calculated.GetSeries(nameof(CoreBlockChartOverlayIndicatorBase.Reversal));
            var trend = calculated.GetSeries(IndicatorSeriesNames.UpTrendFlag);
            if (!calculated.IsSuccessful || calculated.HasSeries(CoreBlockChartOverlayIndicatorBase.UpdateSeriesName)
                || close.Count != causalCount || reversal.Count != causalCount || trend.Count != causalCount)
                throw Refuse("The canonical warm Kagi series does not describe the admitted prefix.");

            for (int i = 0; i < causalCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (close[i] != history.ExpectedClose[i] || reversal[i] != history.ExpectedReversal[i]
                    || trend[i] != history.ExpectedTrend[i])
                    throw Refuse("Supplied warm Kagi evidence does not match the full admitted prefix and current parameters.");
            }

            if (typed.Metadata.SourceBarCount != causalCount || typed.Metadata.VisibleStart != history.Start
                || typed.Candles.Count != history.Count || typed.Metadata.Sources.Count != history.Count)
                throw Refuse("The warm Kagi visible window does not match the admitted prefix.");
            for (int i = 0; i < history.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int index = history.Start + i;
                CoreCandleData original = prefix[index];
                CandleData actual = typed.Candles[i];
                var provenance = typed.Metadata.Sources[i];
                if (provenance.SourceIndex != index || provenance.SourceDate.Ticks != original.Timestamp.Ticks
                    || provenance.SourceDate.Kind != original.Timestamp.Kind || actual.Timestamp.Ticks != original.Timestamp.Ticks
                    || actual.Timestamp.Kind != original.Timestamp.Kind || actual.Open != original.Open || actual.High != original.High
                    || actual.Low != original.Low || actual.Close != original.Close || actual.Volume != original.Volume)
                    throw Refuse("The warm Kagi visible candles do not match the authority.");
            }

            var overlay = style.Create(new KagiPriceSlice(close, history.Start, history.Count),
                new KagiPriceSlice(reversal, history.Start, history.Count), new KagiPriceSlice(trend, history.Start, history.Count),
                update: null, lease);
            return new(typed, overlay);
        }
        catch
        {
            typed?.Dispose();
            lease.Dispose();
            throw;
        }
    }

    private static int ValidateKagiHistoryWindow(NativeKagiHistory history, CancellationToken cancellationToken)
    {
        var source = history.Source;
        var domain = history.Domain;
        var provenance = history.Provenance;
        if (history.Spec is not { ChartType: ChartType.Candlestick, AxisKind: ChartRenderAxisKind.Time }
            || source.IsDefaultOrEmpty || history.Start <= 0 || history.Count < 2)
            throw Refuse("The warm Kagi overlay requires a genuine cropped candle window.");
        int end;
        try
        {
            end = checked(history.Start + history.Count);
        }
        catch (OverflowException)
        {
            throw Refuse("The warm Kagi visible window indices overflow.");
        }
        if (end > source.Length)
            throw Refuse("The warm Kagi visible window is outside the authority.");
        if (provenance.Type != IndicatorType.Kagi || provenance.Causality != NativeGeometryCausalEvidence.Causal
            || !Enum.IsDefined(domain.Timeframe) || provenance.Timeframe != domain.Timeframe
            || string.IsNullOrWhiteSpace(domain.CanonicalSymbol)
            || !string.Equals(provenance.CanonicalSymbol, domain.CanonicalSymbol, StringComparison.Ordinal))
            throw Refuse("The warm Kagi source owner or causal domain does not match.");
        if (provenance.Generation != domain.Generation)
            throw Refuse("The warm Kagi source generation does not match.");
        if (history.ExpectedClose.IsDefault || history.ExpectedReversal.IsDefault || history.ExpectedTrend.IsDefault
            || history.ExpectedClose.Length != end || history.ExpectedReversal.Length != end || history.ExpectedTrend.Length != end)
            throw Refuse("Warm Kagi evidence must cover the entire causal prefix.");
        if (provenance.Start.Kind != domain.Cutoff.Kind || provenance.End.Kind != domain.Cutoff.Kind
            || provenance.Start.Ticks != source[0].Timestamp.Ticks || provenance.End.Ticks != source[end - 1].Timestamp.Ticks)
            throw Refuse("The warm Kagi provenance dates do not match the selected clock.");

        long priorTicks = 0;
        long spacing = source[1].Timestamp.Ticks - source[0].Timestamp.Ticks;
        int causalCount = 0;
        for (int i = 0; i < source.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Only the timestamps of the suffix are consulted, never its prices.
            DateTime timestamp = source[i].Timestamp;
            if (timestamp.Kind != domain.Cutoff.Kind || (i > 0 && timestamp.Ticks <= priorTicks))
                throw Refuse("The warm Kagi source clock is not strictly chronological and consistent.");
            if (timestamp.Ticks <= domain.Cutoff.Ticks)
            {
                if (i > 0 && timestamp.Ticks - priorTicks != spacing)
                    throw Refuse("The warm Kagi causal prefix requires equal-spacing time bars.");
                causalCount++;
            }
            priorTicks = timestamp.Ticks;
        }

        if (causalCount != end)
            throw Refuse("The warm Kagi visible end does not equal the causal cutoff prefix.");
        return causalCount;
    }

    private sealed class BoundedKagiHistory(ImmutableArray<CoreCandleData> source, int count, CancellationToken token)
        : IReadOnlyList<CoreCandleData>, IReadOnlyList<CandleData>
    {
        public int Count => count;
        public CoreCandleData this[int i]
        {
            get
            {
                token.ThrowIfCancellationRequested();
                if ((uint)i >= (uint)count)
                    throw new ArgumentOutOfRangeException(nameof(i));
                return source[i];
            }
        }

        CandleData IReadOnlyList<CandleData>.this[int i] => ToImageBar(i);

        private CandleData ToImageBar(int i)
        {
            CoreCandleData bar = this[i];
            return new(bar.Timestamp, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume);
        }

        IEnumerator<CoreCandleData> IEnumerable<CoreCandleData>.GetEnumerator()
        {
            for (int i = 0; i < count; i++)
                yield return this[i];
        }

        IEnumerator<CandleData> IEnumerable<CandleData>.GetEnumerator()
        {
            for (int i = 0; i < count; i++)
                yield return ToImageBar(i);
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
            => ((IEnumerable<CoreCandleData>)this).GetEnumerator();
    }

    private sealed class KagiPriceSlice(IReadOnlyList<decimal?> source, int start, int count) : IReadOnlyList<decimal?>
    {
        public int Count => count;
        public decimal? this[int i] => (uint)i < (uint)count
            ? source[start + i] : throw new ArgumentOutOfRangeException(nameof(i));
        public IEnumerator<decimal?> GetEnumerator()
        {
            for (int i = 0; i < count; i++)
                yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class CancellableBlockBars(CoreCandleData[] bars, CancellationToken token) : IReadOnlyList<CoreCandleData>
    {
        public int Count => bars.Length;
        public CoreCandleData this[int index]
        {
            get
            {
                token.ThrowIfCancellationRequested();
                return bars[index];
            }
        }

        public IEnumerator<CoreCandleData> GetEnumerator()
        {
            for (int i = 0; i < bars.Length; i++)
                yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal static void DrawBlockPriceOverlay(SKCanvas canvas, AiChartPlotTransform transform, AiChartPanelRect panel,
        NativeBlockPriceGeometry geometry, CancellationToken cancellationToken)
    {
        using var dot = new SKPaint { Style = SKPaintStyle.Fill, Color = geometry.ReversalColor, IsAntialias = true };
        using var line = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = geometry.Thickness, IsAntialias = true };
        using var path = new SKPath();
        canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(transform.PlotLeftPx, panel.TopPx,
                transform.PlotLeftPx + transform.PlotWidthPx, panel.BottomPx));
            // The existing dedicated renderer order: Update, Reversal, then step runs.
            if (geometry.Update is { } updates)
                DrawDots(updates, geometry.UpdateColor);
            DrawDots(geometry.Reversal, geometry.ReversalColor);

            bool previous = false;
            bool run = false;
            float previousX = 0f, previousY = 0f;
            for (int i = 0; i < geometry.Close.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (geometry.Close[i] is not { } level)
                {
                    Flush();
                    previous = false;
                    continue;
                }

                float x = (float)transform.CenterXPx(i);
                float y = (float)transform.YPx(level);
                if (previous)
                {
                    SKColor color = geometry.ArrivingColor(i);
                    if (run && line.Color != color)
                        Flush();
                    if (!run)
                    {
                        path.MoveTo(previousX, previousY);
                        line.Color = color;
                        run = true;
                    }

                    path.LineTo(x, previousY);
                    path.LineTo(x, y);
                }

                previous = true;
                previousX = x;
                previousY = y;
            }

            Flush();

            void DrawDots(IReadOnlyList<decimal?> values, SKColor color)
            {
                dot.Color = color;
                for (int i = 0; i < values.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (values[i] is { } level)
                        canvas.DrawCircle((float)transform.CenterXPx(i), (float)transform.YPx(level), geometry.DotRadius, dot);
                }
            }

            void Flush()
            {
                if (!run)
                    return;
                canvas.DrawPath(path, line);
                path.Reset();
                run = false;
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    private static readonly SKColor[] GranvilleSlotColors =
    [
        IndicatorDefaultConstants.GranvilleBuy1Color.ToSKColor(),
        IndicatorDefaultConstants.GranvilleBuy2Color.ToSKColor(),
        IndicatorDefaultConstants.GranvilleBuy3Color.ToSKColor(),
        IndicatorDefaultConstants.GranvilleBuy4Color.ToSKColor(),
        IndicatorDefaultConstants.GranvilleSell1Color.ToSKColor(),
        IndicatorDefaultConstants.GranvilleSell2Color.ToSKColor(),
        IndicatorDefaultConstants.GranvilleSell3Color.ToSKColor(),
        IndicatorDefaultConstants.GranvilleSell4Color.ToSKColor(),
    ];

    internal static NativeGranvilleGeometry PrepareGranville(ChartTypeSeries typed, NativeGeometryDomain domain,
        NativeGeometryInput input, CoreIndicatorSettings setting, decimal min, decimal max,
        IResourceBudgetCoordinator budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        if (setting.TypeEnum != IndicatorType.GranvilleLaw || !setting.IsEnabled || setting.Offset != 0
            || setting.ParameterObject is not CoreGranvilleLawParameter { ShowSubWindowBar: true } parameters
            || input.Panel != NativeGeometryPanel.OptionalSignalSubwindow || input.AxisUnit != NativeGeometryUnit.SignalOrdinal)
            throw Refuse("The unshifted Granville signal subwindow is not visible or does not use signal ordinals.");
        if (max <= min || min < 0m && max > decimal.MaxValue + min)
            throw Refuse("The resolved Granville signal-axis range is not representable.");
        if (input.TimeBars is not { } bars || bars.Count < 2 || bars.Count != typed.Candles.Count
            || bars.Count != typed.Metadata.Sources.Count || typed.Metadata.VisibleStart != 0
            || typed.Metadata.SourceBarCount != bars.Count)
            throw Refuse("The Granville evidence does not identify the full selected source window.");

        NativeGeometryDecision decision = IndicatorGeometryCatalog.Evaluate(IndicatorType.GranvilleLaw,
            typed.Metadata.EffectiveParameters, domain, input);
        if (!decision.HasEligibleEvidence)
            throw Refuse($"Granville evidence refused: {decision.Disposition}.");

        // The current Time geometry uses equal candle spacing in this scoped route.
        long spacing = bars[1].Timestamp.Ticks - bars[0].Timestamp.Ticks;
        for (int i = 0; i < bars.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CoreCandleData source = bars[i];
            CandleData actual = typed.Candles[i];
            DateTime sourceDate = typed.Metadata.Sources[i].SourceDate;
            if (source.Timestamp.Ticks != actual.Timestamp.Ticks || source.Timestamp.Kind != actual.Timestamp.Kind
                || source.Timestamp.Ticks != sourceDate.Ticks || source.Timestamp.Kind != sourceDate.Kind
                || source.Open != actual.Open || source.High != actual.High || source.Low != actual.Low
                || source.Close != actual.Close || source.Volume != actual.Volume)
                throw Refuse("The Granville evidence does not match the rendered bar source.");
            if (i > 0 && source.Timestamp.Ticks - bars[i - 1].Timestamp.Ticks != spacing)
                throw Refuse("This Granville geometry binding requires an equal-spacing time window.");
        }

        var frozen = new CoreGranvilleLawParameter
        {
            MaPeriod = parameters.MaPeriod, SlopePeriod = parameters.SlopePeriod,
            DeviationThreshold = parameters.DeviationThreshold, BounceTolerance = parameters.BounceTolerance,
            FlatThreshold = parameters.FlatThreshold, ShowSubWindowBar = true,
        };
        try
        {
            frozen.Validate();
        }
        catch (ArgumentException error)
        {
            throw Refuse($"Invalid Granville parameters: {error.Message}");
        }

        // Account for immutable candle copies, canonical producer MA/signal list growth with
        // old and grown arrays live, the fixed SMA buffer, and the one-byte-per-bar snapshot.
        long perBarBytes = 4L * IntPtr.Size + 4L * sizeof(decimal) + 2L * sizeof(long)
            + 6L * System.Runtime.CompilerServices.Unsafe.SizeOf<decimal?>() + sizeof(decimal) + sizeof(sbyte);
        long payloadBytes = checked(bars.Count * perBarBytes + GranvilleSlotColors.Length * sizeof(uint));
        if (!budget.TryAcquire(payloadBytes, out IDisposable? lease) || lease is null)
            throw new AiChartRenderException(ChartTypeSeriesBuilder.LimitExceededCode, "Shared memory budget refused the Granville signal snapshot.");
        try
        {
            var frozenBars = new CoreCandleData[bars.Count];
            for (int i = 0; i < frozenBars.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CandleData bar = typed.Candles[i];
                frozenBars[i] = new(bar.Timestamp, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume);
            }
            var producer = new CoreGranvilleLawIndicator();
            producer.Configure(frozen);
            IIndicatorResult calculated = producer.Calculate(frozenBars);
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<decimal?> canonical = calculated.GetSeries("Signals");
            IReadOnlyList<decimal?> supplied = input.Calculation!.GetSeries("Signals");
            if (!calculated.IsSuccessful || canonical.Count != frozenBars.Length || supplied.Count != frozenBars.Length)
                throw Refuse("The Granville signal snapshot changed or could not be computed using the current source and parameters.");

            var codes = new sbyte[frozenBars.Length];
            for (int i = 0; i < codes.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                decimal? value = canonical[i];
                if (value != supplied[i])
                    throw Refuse("The supplied Granville signals do not match the current source and parameters.");
                if (value is null)
                    codes[i] = NativeGranvilleGeometry.Missing;
                else if (value.Value == decimal.Truncate(value.Value) && value.Value >= -4m && value.Value <= 4m
                    && Enum.IsDefined((GranvilleLawSignalType)(int)value.Value))
                    codes[i] = (sbyte)value.Value;
                else
                    throw Refuse("The Granville signal snapshot changed during admission.");
            }

            var colors = (SKColor[])GranvilleSlotColors.Clone();
            foreach (SeriesColorConfig sc in setting.SeriesColors)
            {
                int slot = sc.Name switch
                {
                    "Buy1" => 0, "Buy2" => 1, "Buy3" => 2, "Buy4" => 3,
                    "Sell1" => 4, "Sell2" => 5, "Sell3" => 6, "Sell4" => 7,
                    _ => -1,
                };
                if (slot >= 0)
                    colors[slot] = sc.Color.ToSKColor();
            }
            return new(codes, colors, lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    internal static void DrawGranville(SKCanvas canvas, AiChartPlotTransform transform, AiChartPanelRect panel,
        NativeGranvilleGeometry geometry, CancellationToken cancellationToken)
    {
        float width = Math.Max(1f, (float)transform.CenterXPx(1) - (float)transform.CenterXPx(0)) + 0.5f;
        float zeroY = (float)Math.Clamp(transform.YPx(0m), panel.TopPx, panel.BottomPx);
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = width, IsAntialias = false };
        canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(transform.PlotLeftPx, panel.TopPx,
                transform.PlotLeftPx + transform.PlotWidthPx, panel.BottomPx));
            ReadOnlySpan<sbyte> codes = geometry.Codes;
            for (int i = 0; i < codes.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int signal = codes[i];
                if (signal is 0 or NativeGranvilleGeometry.Missing)
                    continue;
                int slot = signal > 0 ? signal - 1 : 4 + (-signal - 1);
                float x = MathF.Floor((float)transform.CenterXPx(i)) + 0.5f;
                float y = (float)Math.Clamp(transform.YPx(signal), panel.TopPx, panel.BottomPx);
                if (y == zeroY)
                    continue;
                paint.Color = geometry.ColorAt(slot);
                canvas.DrawLine(x, zeroY, x, y, paint);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    internal static SKRect VolumeRect(AiChartPlotTransform transform, int index, long volume)
    {
        float x = (float)transform.CenterXPx(index);
        float width = (float)transform.BarSpacingPx * HistogramWidthFraction;
        double zeroY = transform.YPx(0m);
        double valueY = transform.YPx(volume);
        // Clip the vertical interval while coordinates are doubles: an extreme but valid manual
        // axis can project outside the finite float range before native canvas clipping.
        double panelTop = transform.PlotTopPx;
        double panelBottom = panelTop + transform.PlotHeightPx;
        float top = (float)Math.Clamp(Math.Min(valueY, zeroY), panelTop, panelBottom);
        float bottom = (float)Math.Clamp(Math.Max(valueY, zeroY), panelTop, panelBottom);
        float left = x - width / 2f;
        return new(left, top, left + width, bottom);
    }

    internal static void DrawVolume(SKCanvas canvas, IReadOnlyList<CandleData> candles, AiChartPlotTransform transform,
        AiChartPanelRect panel, NativeVolumeGeometry geometry, CancellationToken cancellationToken)
    {
        using var paint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
        canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(transform.PlotLeftPx, panel.TopPx,
                transform.PlotLeftPx + transform.PlotWidthPx, panel.BottomPx));
            for (int i = 0; i < candles.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CandleData candle = candles[i];
                if (candle.Volume == 0)
                    continue;
                SKRect rect = VolumeRect(transform, i, candle.Volume);
                if (rect.Top >= rect.Bottom)
                    continue;
                paint.Color = geometry.ColorFor(candle);
                canvas.DrawRect(rect, paint);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }
}
