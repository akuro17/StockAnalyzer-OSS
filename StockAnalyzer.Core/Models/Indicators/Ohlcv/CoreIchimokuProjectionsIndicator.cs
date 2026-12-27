using System.Buffers;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

public sealed class CoreIchimokuProjectionsIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _n = Array.Empty<decimal?>(), _v = Array.Empty<decimal?>(),
        _e = Array.Empty<decimal?>(), _nt = Array.Empty<decimal?>(), _timeHit = Array.Empty<decimal?>();
    public override string Name => "Ichimoku Projections";
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> Wave => Values;
    public IReadOnlyList<decimal?> NTarget => Values.Count == 0 ? Array.Empty<decimal?>() : _n;
    public IReadOnlyList<decimal?> VTarget => Values.Count == 0 ? Array.Empty<decimal?>() : _v;
    public IReadOnlyList<decimal?> ETarget => Values.Count == 0 ? Array.Empty<decimal?>() : _e;
    public IReadOnlyList<decimal?> NTTarget => Values.Count == 0 ? Array.Empty<decimal?>() : _nt;
    public IReadOnlyList<decimal?> TimeHit => Values.Count == 0 ? Array.Empty<decimal?>() : _timeHit;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.IchimokuProjections,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = true,
        ParameterObject = new CoreIchimokuProjectionsParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(NTarget), DisplayName = nameof(NTarget), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(NTarget)] },
            new() { Name = nameof(VTarget), DisplayName = nameof(VTarget), Color = IndicatorDefaultConstants.Cyan, TargetSeries = [nameof(VTarget)] },
            new() { Name = nameof(ETarget), DisplayName = nameof(ETarget), Color = IndicatorDefaultConstants.Purple, TargetSeries = [nameof(ETarget)] },
            new() { Name = nameof(NTTarget), DisplayName = nameof(NTTarget), Color = IndicatorDefaultConstants.Orange, TargetSeries = [nameof(NTTarget)] },
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.IchimokuProjections));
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
        var wave = new decimal?[count];
        var n = new decimal?[count];
        var v = new decimal?[count];
        var e = new decimal?[count];
        var nt = new decimal?[count];
        var timeHit = new decimal?[count];
        var scratch = new ProjectionTargetResult[TargetPriceProjectionValues.MaxTargets];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            IchimokuProjectionsMath.Fill(new PatternSeriesContext(bars, count), wave, n, v, e, nt, timeHit, scratch, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(wave);
        _n = n;
        _v = v;
        _e = e;
        _nt = nt;
        _timeHit = timeHit;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = wave,
            [nameof(Wave)] = wave,
            [nameof(NTarget)] = n,
            [nameof(VTarget)] = v,
            [nameof(ETarget)] = e,
            [nameof(NTTarget)] = nt,
            [nameof(TimeHit)] = timeHit
        });
    }
}
