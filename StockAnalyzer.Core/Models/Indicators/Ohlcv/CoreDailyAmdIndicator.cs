using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.DailyAmd)]
public sealed class CoreDailyAmdIndicator : CoreIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    public override string Name => "AMD D1_BAR_APPROX";

    public override bool IsOverlay => false;

    public IReadOnlyList<decimal?> Phase => this.Values;

    public IReadOnlyList<decimal?> Side { get; private set; } = Array.Empty<decimal?>();

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.DailyAmd,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreDailyAmdParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(this.Phase), DisplayName = nameof(this.Phase), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(this.Phase)] },
            new() { Name = nameof(this.Side), DisplayName = nameof(this.Side), Color = IndicatorDefaultConstants.Orange, TargetSeries = [nameof(this.Side)] },
        ],
    };

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(this.CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs() => this.Side = Array.Empty<decimal?>();

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => this.CalculateCore(candles, default);

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (candles is not CanonicalDailyIndicatorInput<CoreCandleData> evidence)
        {
            return IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);
        }

        var history = evidence.History;
        int count = history.Count;
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            DateTime previous = default;
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = history[i];
                if (c is null || (i > 0 && c.Timestamp <= previous))
                {
                    return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
                }

                previous = c.Timestamp;
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }

            var phases = new decimal?[candles.Count];
            var sides = new decimal?[candles.Count];
            DailyAmdMath.Fill(bars.AsSpan(0, count), evidence.StartIndex, phases, sides, token);
            token.ThrowIfCancellationRequested();
            this._values.AddRange(phases);
            this.Side = sides;
            return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
            {
                [IndicatorResult.MainSeriesName] = phases,
                [nameof(this.Phase)] = phases,
                [nameof(this.Side)] = sides,
            });
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }
    }
}
