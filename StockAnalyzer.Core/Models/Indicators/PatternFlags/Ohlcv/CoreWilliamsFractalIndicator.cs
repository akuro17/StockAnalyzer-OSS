using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.PatternFlags.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.WilliamsFractal)]
public sealed class CoreWilliamsFractalIndicator : CorePatternFlagFullSeriesIndicatorBase
{
    private PatternDirectionMode _mode = PatternDirectionMode.Both;

    public CoreWilliamsFractalIndicator() : base(PatternFlagIndicatorCatalog.Get(IndicatorType.WilliamsFractal)) { }

    public IReadOnlyList<decimal?> Main => Values;
    public IReadOnlyList<decimal?> Direction => DirectionValues;
    public IReadOnlyList<decimal?> BullishWilliamsFractal => BullishValues;
    public IReadOnlyList<decimal?> BearishWilliamsFractal => BearishValues;

    protected override PatternDirectionMode DirectionMode => _mode;
    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreWilliamsFractalParameter p) _mode = p.DirectionMode;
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
        int ready = 0;
        for (int t = 0; t < count; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!bars[t].IsValid() || bars[t].Low <= 0m) // Low > 0 plus valid OHLC proves every price positive.
            {
                ready = 0;
                continue;
            }
            if (ready < minBars) ready++;
            if (ready < minBars) continue;

            (bool high, bool low) = WilliamsFractalMath.StrictAt(bars, t);
            low &= DirectionMode != PatternDirectionMode.BearishOnly;
            high &= DirectionMode != PatternDirectionMode.BullishOnly;
            main[t] = low || high ? 1m : 0m;
            direction![t] = low ? 1m : high ? -1m : 0m;
            WriteSides(t, bullish, bearish, low, high);
        }
    }
}
