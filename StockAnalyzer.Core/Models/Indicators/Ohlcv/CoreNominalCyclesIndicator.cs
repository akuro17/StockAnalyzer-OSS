using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.NominalCycles)]
public sealed class CoreNominalCyclesIndicator : CoreIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    private NominalCyclesMath.Columns? _columns;
    private NominalCyclePeriod _period;

    public override string Name => "Nominal Cycles";
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> ObservedPeriod => Values;
    public IReadOnlyList<decimal?> Phase => _columns?.Phase ?? Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> FLD => _columns?.FLD ?? Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> VtlLow => _columns?.VtlLow ?? Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> VtlHigh => _columns?.VtlHigh ?? Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> Signal => _columns?.Signal ?? Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> Target => _columns?.Target ?? Array.Empty<decimal?>();

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreNominalCyclesParameter p)
        {
            p.Validate();
            _period = p.CyclePeriod;
        }
    }

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.NominalCycles,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = true,
        ParameterObject = new CoreNominalCyclesParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(FLD), DisplayName = nameof(FLD), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(FLD)] },
            new() { Name = nameof(VtlLow), DisplayName = nameof(VtlLow), Color = IndicatorDefaultConstants.Cyan, TargetSeries = [nameof(VtlLow)] },
            new() { Name = nameof(VtlHigh), DisplayName = nameof(VtlHigh), Color = IndicatorDefaultConstants.Purple, TargetSeries = [nameof(VtlHigh)] },
            new() { Name = nameof(Target), DisplayName = nameof(Target), Color = IndicatorDefaultConstants.Orange, RenderPrimitive = SeriesPrimitiveType.Dot, TargetSeries = [nameof(Target)] },
        ],
    };

    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs() => _columns = null;

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (candles is not CanonicalDailyIndicatorInput<CoreCandleData> evidence)
            return IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

        var history = evidence.History;
        var bars = ArrayPool<CandleData>.Shared.Rent(history.Count);
        try
        {
            DateTime previous = default;
            for (int i = 0; i < history.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = history[i];
                if (c is null || (i > 0 && c.Timestamp <= previous))
                    return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
                previous = c.Timestamp;
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }

            var columns = new NominalCyclesMath.Columns(candles.Count);
            NominalCyclesMath.Fill(new PatternSeriesContext(bars, history.Count), _period, evidence.StartIndex, columns, token);
            token.ThrowIfCancellationRequested();
            _values.AddRange(columns.ObservedPeriod);
            _columns = columns;
            return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
            {
                [IndicatorResult.MainSeriesName] = columns.ObservedPeriod,
                [nameof(ObservedPeriod)] = columns.ObservedPeriod,
                [nameof(Phase)] = columns.Phase,
                [nameof(FLD)] = columns.FLD,
                [nameof(VtlLow)] = columns.VtlLow,
                [nameof(VtlHigh)] = columns.VtlHigh,
                [nameof(Signal)] = columns.Signal,
                [nameof(Target)] = columns.Target,
            });
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }
    }
}
