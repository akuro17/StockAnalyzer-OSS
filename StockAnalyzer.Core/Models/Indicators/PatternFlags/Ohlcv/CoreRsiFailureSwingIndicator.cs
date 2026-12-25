using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.PatternFlags.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.RsiFailureSwing)]
public sealed class CoreRsiFailureSwingIndicator : CorePatternFlagFullSeriesIndicatorBase
{
    private PatternDirectionMode _mode = PatternDirectionMode.Both;

    public CoreRsiFailureSwingIndicator() : base(PatternFlagIndicatorCatalog.Get(IndicatorType.RsiFailureSwing)) { }

    public IReadOnlyList<decimal?> Main => Values;
    public IReadOnlyList<decimal?> Direction => DirectionValues;
    public IReadOnlyList<decimal?> BullishRsiFailureSwing => BullishValues;
    public IReadOnlyList<decimal?> BearishRsiFailureSwing => BearishValues;

    protected override PatternDirectionMode DirectionMode => _mode;
    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreRsiFailureSwingParameter p) _mode = p.DirectionMode;
    }

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DateTime previous = default;
        for (int i = 0; i < candles.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            CoreCandleData? bar = candles[i];
            if (bar is null || (i > 0 && bar.Timestamp <= previous))
                return IndicatorResult.Failure($"Invalid candle at index {i}: null or non-increasing timestamp.");
            previous = bar.Timestamp;
        }
        return base.CalculateCore(candles, token);
    }

    protected override void FillSeries(CandleData[] bars, int count, int minBars, decimal?[] main,
        decimal?[]? direction, decimal?[]? bullish, decimal?[]? bearish, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rsi = (CoreRsiIndicator)IndicatorFactory.CreateStatic(IndicatorType.RSI,
            new CoreRsiParameter { Period = CoreRsiFailureSwingParameter.RsiPeriod })!;
        CoreRsiIndicator.WilderState wilder = default;
        RsiFailureSwingMath.State swing = default;
        int ready = 0;
        decimal previous = 0m;

        for (int t = 0; t < count; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!bars[t].IsValid() || bars[t].Low <= 0m)
            {
                ready = 0;
                wilder = default;
                swing = default;
                continue;
            }

            decimal close = bars[t].Close;
            decimal? value;
            try
            {
                value = ready == 0 ? null : rsi.AdvanceWilder(ref wilder, close - previous);
            }
            catch (OverflowException)
            {
                // The overflowing bar separates two segments; keep every published
                // prefix and do not include this bar in the next Wilder seed.
                ready = 0;
                wilder = default;
                swing = default;
                continue;
            }

            previous = close;
            if (ready < minBars) ready++;

            var (bull, bear) = swing.Advance(value, t);
            if (ready < minBars || !value.HasValue) continue;

            bull &= DirectionMode != PatternDirectionMode.BearishOnly;
            bear &= DirectionMode != PatternDirectionMode.BullishOnly;
            main[t] = bull || bear ? 1m : 0m;
            direction![t] = bull ? 1m : bear ? -1m : 0m;
            WriteSides(t, bullish, bearish, bull, bear);
        }
    }
}
