using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.PatternFlags.Formations;

[StockAnalyzerIndicator(IndicatorType.TripleReversal)]
public sealed class CoreTripleReversalIndicator : CorePatternFlagFullSeriesIndicatorBase
{
    private int _minTopBars = CoreTripleReversalParameter.RequiredPivotCount;
    private int _minBottomBars = CoreTripleReversalParameter.RequiredPivotCount;
    private PatternDirectionMode _mode = PatternDirectionMode.Both;
    public CoreTripleReversalIndicator() : base(PatternFlagIndicatorCatalog.Get(IndicatorType.TripleReversal)) { }
    public IReadOnlyList<decimal?> Main => Values;
    public IReadOnlyList<decimal?> Direction => Values.Count == 0 ? Array.Empty<decimal?>() : DirectionValues;
    public IReadOnlyList<decimal?> BullishTripleReversal => Values.Count == 0 ? Array.Empty<decimal?>() : BullishValues;
    public IReadOnlyList<decimal?> BearishTripleReversal => Values.Count == 0 ? Array.Empty<decimal?>() : BearishValues;

    protected override PatternDirectionMode DirectionMode => _mode;
    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        base.Configure(parameters);
        if (parameters is CoreTripleReversalParameter p)
        {
            _mode = p.DirectionMode;
            _minTopBars = p.MinTripleTopFormationBars;
            _minBottomBars = p.MinTripleBottomFormationBars;
        }
    }

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.TripleReversal));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        DateTime previous = default;
        for (int i = 0; i < candles.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var bar = candles[i];
            if (bar is null || (i > 0 && bar.Timestamp <= previous))
                return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
            previous = bar.Timestamp;
        }
        return base.CalculateCore(candles, token);
    }

    protected override void FillSeries(CandleData[] bars, int count, int minBars, decimal?[] main,
        decimal?[]? direction, decimal?[]? bullish, decimal?[]? bearish, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ctx = new PatternSeriesContext(bars, count);
        var state = new TripleReversalMath.State();
        for (int t = 0; t < count; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (state.Step(ctx, t, _minTopBars, _minBottomBars) is not { } side) continue;
            WriteOutcome(ApplyDirectionMode(side switch
            {
                > 0 => PatternFlagOutcome.Bullish,
                < 0 => PatternFlagOutcome.Bearish,
                _ => PatternFlagOutcome.None
            }), t, main, direction, bullish, bearish);
        }
    }
}
