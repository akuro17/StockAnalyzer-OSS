using StockAnalyzer.Core.MathUtils.OhlcvExpansion;

namespace StockAnalyzer.Core.Models.Indicators.PatternFlags.Formations;

[StockAnalyzerIndicator(IndicatorType.CupHandle)]
public sealed class CoreCupHandleIndicator : CorePatternFlagFullSeriesIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    public CoreCupHandleIndicator() : base(PatternFlagIndicatorCatalog.Get(IndicatorType.CupHandle)) { }

    // The base clears Main before every call; this unidirectional flag has no auxiliary series.
    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs() { }
    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (candles is not CanonicalDailyIndicatorInput<CoreCandleData> input)
            return IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

        var history = input.History;
        DateTime previous = default;
        for (int i = 0; i < history.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var bar = history[i];
            if (bar is null || (i > 0 && bar.Timestamp <= previous))
                return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
            previous = bar.Timestamp;
        }

        var full = base.CalculateCore(history, token);
        if (input.StartIndex == 0) return full;
        _values.RemoveRange(0, input.StartIndex);
        return IndicatorResult.Success(_values.ToArray());
    }

    protected override void FillSeries(CandleData[] bars, int count, int minBars, decimal?[] main,
        decimal?[]? direction, decimal?[]? bullish, decimal?[]? bearish, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (count < minBars) return;
        CupHandleMath.Fill(bars, count, main, new CupHandleMath.Scratch(), cancellationToken);
    }
}
