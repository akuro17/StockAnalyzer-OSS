using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.DailyAmdRange)]
public sealed class CoreDailyAmdRangeIndicator : CoreIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    private IReadOnlyList<decimal?> _rangeLow = Array.Empty<decimal?>(), _phaseAge = Array.Empty<decimal?>();

    public override string Name => IndicatorType.DailyAmdRange.GetDescription();
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> RangeHigh => Values;
    public IReadOnlyList<decimal?> RangeLow => Values.Count == 0 ? Array.Empty<decimal?>() : _rangeLow;
    public IReadOnlyList<decimal?> PhaseAge => Values.Count == 0 ? Array.Empty<decimal?>() : _phaseAge;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.DailyAmdRange,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = true,
        ParameterObject = new CoreDailyAmdRangeParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(RangeHigh), DisplayName = nameof(RangeHigh), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(RangeHigh)] },
            new() { Name = nameof(RangeLow), DisplayName = nameof(RangeLow), Color = IndicatorDefaultConstants.Cyan, TargetSeries = [nameof(RangeLow)] },
        ],
    };

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs()
    {
        _rangeLow = Array.Empty<decimal?>();
        _phaseAge = Array.Empty<decimal?>();
    }

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);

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
        bool valid;
        var rangeHigh = new decimal?[candles.Count];
        var rangeLow = new decimal?[candles.Count];
        var phaseAge = new decimal?[candles.Count];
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

            valid = DailyAmdRangeMath.Fill(bars.AsSpan(0, count), evidence.StartIndex, rangeHigh, rangeLow, phaseAge, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        if (!valid)
        {
            return IndicatorResult.Failure("DailyAmd phase transition invariant violated.");
        }

        _values.AddRange(rangeHigh);
        _rangeLow = rangeLow;
        _phaseAge = phaseAge;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = rangeHigh,
            [nameof(RangeHigh)] = rangeHigh,
            [nameof(RangeLow)] = rangeLow,
            [nameof(PhaseAge)] = phaseAge,
        });
    }
}
