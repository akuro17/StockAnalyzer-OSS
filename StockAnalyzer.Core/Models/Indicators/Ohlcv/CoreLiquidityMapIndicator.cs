using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.LiquidityMap)]
public sealed class CoreLiquidityMapIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _sell = [], _high = [], _low = [], _illiquidity = [];
    public override string Name => "Liquidity Map";
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> BuyLevel => Values;
    public IReadOnlyList<decimal?> SellLevel => Values.Count == 0 ? Array.Empty<decimal?>() : _sell;
    public IReadOnlyList<decimal?> EqualHigh => Values.Count == 0 ? Array.Empty<decimal?>() : _high;
    public IReadOnlyList<decimal?> EqualLow => Values.Count == 0 ? Array.Empty<decimal?>() : _low;
    public IReadOnlyList<decimal?> Illiquidity => Values.Count == 0 ? Array.Empty<decimal?>() : _illiquidity;
    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.LiquidityMap, Category = CoreIndicatorCategory.Volume,
        IsEnabled = false, IsOverlay = true, ParameterObject = new CoreLiquidityMapParameter(),
        Color = IndicatorDefaultConstants.Blue, Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(BuyLevel), DisplayName = nameof(BuyLevel), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(BuyLevel)] },
            new() { Name = nameof(SellLevel), DisplayName = nameof(SellLevel), Color = IndicatorDefaultConstants.BollingerBandsColor, TargetSeries = [nameof(SellLevel)] }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.LiquidityMap));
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
            var bar = candles[i];
            if (bar is null || (i != 0 && bar.Timestamp <= previous))
                return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
            previous = bar.Timestamp;
        }
        var buys = new decimal?[count];
        var sells = new decimal?[count];
        var highs = new decimal?[count];
        var lows = new decimal?[count];
        var illiquidity = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var b = candles[i];
                bars[i] = new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume);
            }
            LiquidityMapMath.Fill(bars, count, buys, sells, highs, lows, illiquidity, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(buys);
        (_sell, _high, _low, _illiquidity) = (sells, highs, lows, illiquidity);
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = buys, [nameof(BuyLevel)] = buys, [nameof(SellLevel)] = sells,
            [nameof(EqualHigh)] = highs, [nameof(EqualLow)] = lows, [nameof(Illiquidity)] = illiquidity
        });
    }
}
