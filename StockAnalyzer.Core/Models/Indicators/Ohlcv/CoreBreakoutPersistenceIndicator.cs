using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.BreakoutPersistence)]
public sealed class CoreBreakoutPersistenceIndicator : CoreIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    public override string Name => "Breakout Persistence";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> HighRate => Values;
    public IReadOnlyList<decimal?> LowRate { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> AdverseRatio { get; private set; } = Array.Empty<decimal?>();

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.BreakoutPersistence,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreBreakoutPersistenceParameter(),
        Color = IndicatorDefaultConstants.PatternFlagBullishColor,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(HighRate), DisplayName = nameof(HighRate), Color = IndicatorDefaultConstants.PatternFlagBullishColor, TargetSeries = [nameof(HighRate)] },
            new() { Name = nameof(LowRate), DisplayName = nameof(LowRate), Color = IndicatorDefaultConstants.PatternFlagBearishColor, TargetSeries = [nameof(LowRate)] }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateCore(candles, CancellationToken.None);

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs()
        => LowRate = AdverseRatio = Array.Empty<decimal?>();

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

        var highs = new decimal?[length];
        var lows = new decimal?[length];
        var ratios = new decimal?[length];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = history[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            Span<(bool High, bool Low)> events = stackalloc (bool, bool)[CoreBreakoutPersistenceParameter.Window];
            BreakoutPersistenceMath.Fill(bars, count, evidence.StartIndex, CoreBreakoutPersistenceParameter.Lookback,
                events, highs, lows, ratios, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(highs);
        LowRate = lows;
        AdverseRatio = ratios;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = highs,
            [nameof(HighRate)] = highs,
            [nameof(LowRate)] = lows,
            [nameof(AdverseRatio)] = ratios,
        });
    }
}
