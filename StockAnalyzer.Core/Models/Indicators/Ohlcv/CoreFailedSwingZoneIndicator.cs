using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

public sealed class CoreFailedSwingZoneIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _bottom = Array.Empty<decimal?>(), _retest = Array.Empty<decimal?>();
    public override string Name => "Failed Swing Zone";
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> Top => Values;
    public IReadOnlyList<decimal?> Bottom => Values.Count == 0 ? Array.Empty<decimal?>() : _bottom;
    public IReadOnlyList<decimal?> Retest => Values.Count == 0 ? Array.Empty<decimal?>() : _retest;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.FailedSwingZone,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = true,
        ParameterObject = new CoreFailedSwingZoneParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(Top), DisplayName = nameof(Top), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Top)] },
            new() { Name = nameof(Bottom), DisplayName = nameof(Bottom), Color = IndicatorDefaultConstants.BollingerBandsColor, TargetSeries = [nameof(Bottom)] }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.FailedSwingZone));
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
        var top = new decimal?[count];
        var bottom = new decimal?[count];
        var retests = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            FailedSwingZoneMath.Fill(new PatternSeriesContext(bars, count), top, bottom, retests, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(top);
        _bottom = bottom;
        _retest = retests;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = top,
            [nameof(Top)] = top,
            [nameof(Bottom)] = bottom,
            [nameof(Retest)] = retests
        });
    }
}
