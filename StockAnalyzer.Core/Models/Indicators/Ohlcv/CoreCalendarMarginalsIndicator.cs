using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.CalendarMarginals)]
public sealed class CoreCalendarMarginalsIndicator : CoreIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    private IReadOnlyList<decimal?> _monthMean = Array.Empty<decimal?>();
    private IReadOnlyList<decimal?> _monthWinRate = Array.Empty<decimal?>();
    private IReadOnlyList<decimal?> _weekdaySamples = Array.Empty<decimal?>();
    private IReadOnlyList<decimal?> _weekdayMean = Array.Empty<decimal?>();
    private IReadOnlyList<decimal?> _weekdayWinRate = Array.Empty<decimal?>();

    public override string Name => IndicatorType.CalendarMarginals.GetDescription();
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> MonthSamples => Values;
    public IReadOnlyList<decimal?> MonthMean => Values.Count == 0 ? Array.Empty<decimal?>() : _monthMean;
    public IReadOnlyList<decimal?> MonthWinRate => Values.Count == 0 ? Array.Empty<decimal?>() : _monthWinRate;
    public IReadOnlyList<decimal?> WeekdaySamples => Values.Count == 0 ? Array.Empty<decimal?>() : _weekdaySamples;
    public IReadOnlyList<decimal?> WeekdayMean => Values.Count == 0 ? Array.Empty<decimal?>() : _weekdayMean;
    public IReadOnlyList<decimal?> WeekdayWinRate => Values.Count == 0 ? Array.Empty<decimal?>() : _weekdayWinRate;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.CalendarMarginals,
        Category = CoreIndicatorCategory.Math,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreCalendarMarginalsParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(MonthSamples), DisplayName = nameof(MonthSamples), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(MonthSamples)] },
            new() { Name = nameof(WeekdaySamples), DisplayName = nameof(WeekdaySamples), Color = IndicatorDefaultConstants.Cyan, TargetSeries = [nameof(WeekdaySamples)] },
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateCore(candles, CancellationToken.None);

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs()
    {
        _monthMean = Array.Empty<decimal?>();
        _monthWinRate = Array.Empty<decimal?>();
        _weekdaySamples = Array.Empty<decimal?>();
        _weekdayMean = Array.Empty<decimal?>();
        _weekdayWinRate = Array.Empty<decimal?>();
    }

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
                return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
            previous = bar.Timestamp;
        }

        var monthSamples = new decimal?[length];
        var monthMeans = new decimal?[length];
        var monthWinRates = new decimal?[length];
        var weekdaySamples = new decimal?[length];
        var weekdayMeans = new decimal?[length];
        var weekdayWinRates = new decimal?[length];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = history[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            CalendarMarginalsMath.Fill(bars, count, evidence.StartIndex,
                monthSamples, monthMeans, monthWinRates,
                weekdaySamples, weekdayMeans, weekdayWinRates, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(monthSamples);
        _monthMean = monthMeans;
        _monthWinRate = monthWinRates;
        _weekdaySamples = weekdaySamples;
        _weekdayMean = weekdayMeans;
        _weekdayWinRate = weekdayWinRates;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = monthSamples,
            [nameof(MonthSamples)] = monthSamples,
            [nameof(MonthMean)] = monthMeans,
            [nameof(MonthWinRate)] = monthWinRates,
            [nameof(WeekdaySamples)] = weekdaySamples,
            [nameof(WeekdayMean)] = weekdayMeans,
            [nameof(WeekdayWinRate)] = weekdayWinRates,
        });
    }
}
