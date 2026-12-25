using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.SwingChannel)]
public sealed class CoreSwingChannelIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _upper = Array.Empty<decimal?>(), _break = Array.Empty<decimal?>();
    public override string Name => "Swing Channel";
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> Support => Values;
    public IReadOnlyList<decimal?> Upper => Values.Count == 0 ? Array.Empty<decimal?>() : _upper;
    public IReadOnlyList<decimal?> Break => Values.Count == 0 ? Array.Empty<decimal?>() : _break;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.SwingChannel, Category = CoreIndicatorCategory.Trend,
        IsEnabled = false, IsOverlay = true, ParameterObject = new CoreSwingChannelParameter(),
        Color = IndicatorDefaultConstants.Blue, Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(Support), DisplayName = nameof(Support), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Support)] },
            new() { Name = nameof(Upper), DisplayName = nameof(Upper), Color = IndicatorDefaultConstants.BollingerBandsColor, TargetSeries = [nameof(Upper)] }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.SwingChannel));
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
        var support = new decimal?[count];
        var upper = new decimal?[count];
        var breaks = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            SwingChannelMath.Fill(new PatternSeriesContext(bars, count), support, upper, breaks, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(support);
        _upper = upper;
        _break = breaks;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = support, [nameof(Support)] = support,
            [nameof(Upper)] = upper, [nameof(Break)] = breaks
        });
    }
}
