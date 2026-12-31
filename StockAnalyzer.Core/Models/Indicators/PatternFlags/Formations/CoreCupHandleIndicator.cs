using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.PatternFlags.Formations;

#pragma warning disable CS0618 // Deliberately retaining deprecated indicator implementation for unit/archive coverage while de-registered from IndicatorFactory
[Obsolete("De-registered from IndicatorFactory.")]
public sealed class CoreCupHandleIndicator : CorePatternFlagFullSeriesIndicatorBase
{
    private int _minCupBars = CoreCupHandleParameter.DefaultCup;
    private int _minHandleBars = CoreCupHandleParameter.DefaultHandle;
    private bool _requireVolumeConfirmation = CoreCupHandleParameter.DefaultRequireVolumeConfirmation;
    private decimal _maxHandleVolumePercent = CoreCupHandleParameter.DefaultHandleVolumePercent;

    public CoreCupHandleIndicator() : base(FormationPatternFlagSpecs.CupHandle()) { }

    protected override int MinBars => Math.Max(_minCupBars, _minHandleBars + 1) + _minHandleBars + 1;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreCupHandleParameter p)
        {
            _minCupBars = p.MinCupBars;
            _minHandleBars = p.MinHandleBars;
            _requireVolumeConfirmation = p.RequireVolumeConfirmation;
            _maxHandleVolumePercent = p.MaxHandleVolumePercent;
        }
    }

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.CupHandle));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var proof = candles as FullHistoryIndicatorInput<CoreCandleData>;
        if (proof is not null)
        {
            if (!FullHistoryIndicatorInput<CoreCandleData>.IsExactSuffix(proof.Window, proof.History))
                return IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.CupHandle));
            candles = proof.History;
        }
        DateTime previous = default;
        for (int i = 0; i < candles.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var bar = candles[i];
            if (bar is null || (i > 0 && bar.Timestamp <= previous))
                return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
            previous = bar.Timestamp;
        }

        var result = base.CalculateCore(candles, token);
        if (proof is { StartIndex: > 0 } && result.IsSuccessful)
        {
            result = proof.SliceResult(result, IndicatorType.CupHandle);
            if (result.IsSuccessful)
            {
                _values.Clear();
                _values.AddRange(result.MainValues);
            }
        }
        return result;
    }

    protected override void FillSeries(CandleData[] bars, int count, int minBars, decimal?[] main,
        decimal?[]? direction, decimal?[]? bullish, decimal?[]? bearish, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (count < minBars) return;
        CupHandleMath.Fill(bars, count, main, new CupHandleMath.Scratch(), cancellationToken,
            _minCupBars, _minHandleBars, _requireVolumeConfirmation, _maxHandleVolumePercent);
    }
}
#pragma warning restore CS0618
