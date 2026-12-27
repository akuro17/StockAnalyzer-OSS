using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.MarketPhaseTransitions)]
public sealed class CoreMarketPhaseTransitionsIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _fromPhase = Array.Empty<decimal?>();
    private IReadOnlyList<decimal?> _toPhase = Array.Empty<decimal?>();
    private IReadOnlyList<decimal?> _priorBars = Array.Empty<decimal?>();
    public override string Name => IndicatorType.MarketPhaseTransitions.GetDescription();
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Changed => Values;
    public IReadOnlyList<decimal?> FromPhase => Values.Count == 0 ? Array.Empty<decimal?>() : _fromPhase;
    public IReadOnlyList<decimal?> ToPhase => Values.Count == 0 ? Array.Empty<decimal?>() : _toPhase;
    public IReadOnlyList<decimal?> PriorBars => Values.Count == 0 ? Array.Empty<decimal?>() : _priorBars;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.MarketPhaseTransitions,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreMarketPhaseTransitionsParameter(),
        Color = IndicatorDefaultConstants.PatternRecognitionFlagColor,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        MinValue = IndicatorDefaultConstants.PatternFlagMinValue,
        MaxValue = IndicatorDefaultConstants.PatternFlagMaxValue,
        SeriesColors =
        [
            new() { Name = nameof(Changed), DisplayName = nameof(Changed), Color = IndicatorDefaultConstants.PatternRecognitionFlagColor, TargetSeries = [nameof(Changed)] },
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.MarketPhaseTransitions));
    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var proof = candles as FullHistoryIndicatorInput<CoreCandleData>;
        if (proof is not null)
        {
            if (!FullHistoryIndicatorInput<CoreCandleData>.IsExactSuffix(proof.Window, proof.History))
                return IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.MarketPhaseTransitions));
            candles = proof.History;
        }
        int count = candles.Count;
        DateTime previous = default;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var c = candles[i];
            if (c is null || (i != 0 && c.Timestamp <= previous))
                return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
            previous = c.Timestamp;
        }
        var changed = new decimal?[count];
        var fromPhase = new decimal?[count];
        var toPhase = new decimal?[count];
        var priorBars = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            MarketPhaseTransitionsMath.Fill(bars.AsSpan(0, count), changed, fromPhase, toPhase, priorBars, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        if (proof is { StartIndex: > 0 })
        {
            changed = changed[proof.StartIndex..];
            fromPhase = fromPhase[proof.StartIndex..];
            toPhase = toPhase[proof.StartIndex..];
            priorBars = priorBars[proof.StartIndex..];
        }
        _values.AddRange(changed);
        _fromPhase = fromPhase;
        _toPhase = toPhase;
        _priorBars = priorBars;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = changed,
            [nameof(Changed)] = changed,
            [nameof(FromPhase)] = fromPhase,
            [nameof(ToPhase)] = toPhase,
            [nameof(PriorBars)] = priorBars
        });
    }
}
