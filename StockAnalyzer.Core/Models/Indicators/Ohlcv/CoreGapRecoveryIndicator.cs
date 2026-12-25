using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.GapRecovery)]
public sealed class CoreGapRecoveryIndicator : CoreIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    public override string Name => "Gap Recovery";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> FilledCount => Values;
    public IReadOnlyList<decimal?> NewestFillAge { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> ActiveCount { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> MaturedHit { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> Probability { get; private set; } = Array.Empty<decimal?>();

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.GapRecovery,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreGapRecoveryParameter(),
        Color = IndicatorDefaultConstants.PatternFlagBullishColor,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(FilledCount), DisplayName = nameof(FilledCount), Color = IndicatorDefaultConstants.PatternFlagBullishColor, TargetSeries = [nameof(FilledCount)] },
            new() { Name = nameof(ActiveCount), DisplayName = nameof(ActiveCount), Color = IndicatorDefaultConstants.PatternFlagBearishColor, TargetSeries = [nameof(ActiveCount)] }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateCore(candles, CancellationToken.None);

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs()
        => NewestFillAge = ActiveCount = MaturedHit = Probability = Array.Empty<decimal?>();

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (candles is not CanonicalDailyIndicatorInput<CoreCandleData> evidence)
            return IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

        var history = evidence.History;
        int count = history.Count, length = candles.Count;
        DateTime previous = default;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            CoreCandleData? bar = history[i];
            if (bar is null || (i > 0 && bar.Timestamp <= previous))
                return IndicatorResult.Failure($"Invalid candle at index {i}: null or non-increasing timestamp.");
            previous = bar.Timestamp;
        }

        var filled = new decimal?[length];
        var age = new decimal?[length];
        var active = new decimal?[length];
        var matured = new decimal?[length];
        var probability = new decimal?[length];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = history[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            Span<GapRecoveryMath.Gap> ring = stackalloc GapRecoveryMath.Gap[CoreGapRecoveryParameter.MaxAge + 1];
            GapRecoveryMath.Fill(bars, count, evidence.StartIndex, ring, filled, age, active, matured, probability, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(filled);
        NewestFillAge = age;
        ActiveCount = active;
        MaturedHit = matured;
        Probability = probability;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>()
        {
            [IndicatorResult.MainSeriesName] = filled,
            [nameof(FilledCount)] = filled,
            [nameof(NewestFillAge)] = age,
            [nameof(ActiveCount)] = active,
            [nameof(MaturedHit)] = matured,
            [nameof(Probability)] = probability,
        });
    }
}
