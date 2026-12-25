using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.PatternFlags.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.SpreadVolume)]
public sealed class CoreSpreadVolumeIndicator : CorePatternFlagFullSeriesIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    private PatternDirectionMode _mode = PatternDirectionMode.Both;
    protected override PatternDirectionMode DirectionMode => _mode;

    public CoreSpreadVolumeIndicator() : base(PatternFlagIndicatorCatalog.Get(IndicatorType.SpreadVolume)) { }

    public IReadOnlyList<decimal?> Main => Values;
    public IReadOnlyList<decimal?> Direction => DirectionValues;
    public IReadOnlyList<decimal?> BullishSpreadVolume => BullishValues;
    public IReadOnlyList<decimal?> BearishSpreadVolume => BearishValues;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreSpreadVolumeParameter p) _mode = p.DirectionMode;
    }

    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs()
    {
        DirectionValues.Clear();
        BullishValues.Clear();
        BearishValues.Clear();
    }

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

        // Let the flag owner convert candles and run on the whole proven history, not the display suffix.
        var full = base.CalculateCore(history, token);
        int skip = input.StartIndex;
        if (skip == 0) return full;
        var result = new Dictionary<string, IReadOnlyList<decimal?>>(full.SeriesNamesList.Count);
        foreach (string key in full.SeriesNamesList)
            result.Add(key, full.GetSeries(key).Skip(skip).ToArray());
        _values.RemoveRange(0, skip);
        DirectionValues.RemoveRange(0, skip);
        BullishValues.RemoveRange(0, skip);
        BearishValues.RemoveRange(0, skip);
        return IndicatorResult.Success(result);
    }

    protected override void FillSeries(CandleData[] bars, int count, int minBars, decimal?[] main,
        decimal?[]? direction, decimal?[]? bullish, decimal?[]? bearish, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ctx = new PatternSeriesContext(bars, count);
        int ready = 0;
        for (int t = 0; t < count; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ctx.IsValid(t)) { ready = 0; continue; }
            if (ready < minBars) ready++;
            if (ready < minBars) continue;
            try
            {
                if (SpreadVolumeMath.At(ctx, t) is { } result)
                    WriteOutcome(ApplyDirectionMode(result), t, main, direction, bullish, bearish);
            }
            catch (OverflowException)
            {
                ready = 0;
            }
        }
    }
}
