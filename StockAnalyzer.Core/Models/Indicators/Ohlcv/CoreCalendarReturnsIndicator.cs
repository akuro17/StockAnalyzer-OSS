using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.CalendarReturns)]
public sealed class CoreCalendarReturnsIndicator : CoreIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    public override string Name => "Calendar Returns";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Samples => Values;
    public IReadOnlyList<decimal?> Mean { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> WinRate { get; private set; } = Array.Empty<decimal?>();

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.CalendarReturns,
        Category = CoreIndicatorCategory.Math,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreCalendarReturnsParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(Samples), DisplayName = nameof(Samples), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Samples)] },
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateCore(candles, CancellationToken.None);

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs()
        => Mean = WinRate = Array.Empty<decimal?>();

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

        var samples = new decimal?[length];
        var means = new decimal?[length];
        var winRates = new decimal?[length];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = history[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            CalendarReturnsMath.Fill(bars, count, evidence.StartIndex, samples, means, winRates, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(samples);
        Mean = means;
        WinRate = winRates;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = samples,
            [nameof(Samples)] = samples,
            [nameof(Mean)] = means,
            [nameof(WinRate)] = winRates,
        });
    }
}
