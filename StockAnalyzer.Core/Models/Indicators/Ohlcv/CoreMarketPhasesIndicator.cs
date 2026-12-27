using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.MarketPhases)]
public sealed class CoreMarketPhasesIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _durations = Array.Empty<decimal?>();
    public override string Name => "Market Phases";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Phase => Values;
    public IReadOnlyList<decimal?> BarsInState => Values.Count == 0 ? Array.Empty<decimal?>() : _durations;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.MarketPhases,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreMarketPhasesParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        MinValue = (int)MarketPhasesMath.Phase.Unknown,
        MaxValue = (int)MarketPhasesMath.Phase.Markdown,
        SeriesColors =
        [
            new() { Name = nameof(Phase), DisplayName = nameof(Phase), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Phase)] },
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.MarketPhases));
    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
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
        var phases = new decimal?[count];
        var durations = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            MarketPhasesMath.Fill(bars.AsSpan(0, count), phases, durations, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(phases);
        _durations = durations;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = phases,
            [nameof(Phase)] = phases,
            [nameof(BarsInState)] = durations
        });
    }
}
