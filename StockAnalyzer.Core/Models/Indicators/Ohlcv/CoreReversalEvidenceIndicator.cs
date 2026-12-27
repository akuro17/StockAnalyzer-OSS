using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.ReversalEvidence)]
public sealed class CoreReversalEvidenceIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _upperWick = Array.Empty<decimal?>(), _body = Array.Empty<decimal?>(), _reversal = Array.Empty<decimal?>();
    public override string Name => "Reversal Evidence";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> LowerWick => Values;
    public IReadOnlyList<decimal?> UpperWick => Values.Count == 0 ? Array.Empty<decimal?>() : _upperWick;
    public IReadOnlyList<decimal?> Body => Values.Count == 0 ? Array.Empty<decimal?>() : _body;
    public IReadOnlyList<decimal?> Reversal => Values.Count == 0 ? Array.Empty<decimal?>() : _reversal;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.ReversalEvidence,
        Category = CoreIndicatorCategory.Oscillator,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreReversalEvidenceParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        MinValue = -1m,
        MaxValue = 1m,
        SeriesColors =
        [
            new() { Name = nameof(LowerWick), DisplayName = nameof(LowerWick), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(LowerWick)] },
            new() { Name = nameof(UpperWick), DisplayName = nameof(UpperWick), Color = IndicatorDefaultConstants.Orange, TargetSeries = [nameof(UpperWick)] },
            new() { Name = nameof(Body), DisplayName = nameof(Body), Color = IndicatorDefaultConstants.Purple, TargetSeries = [nameof(Body)] },
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.ReversalEvidence));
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
        var lowerWick = new decimal?[count];
        var upperWick = new decimal?[count];
        var body = new decimal?[count];
        var reversal = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            ReversalEvidenceMath.Fill(new PatternSeriesContext(bars, count), lowerWick, upperWick, body, reversal, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(lowerWick);
        (_upperWick, _body, _reversal) = (upperWick, body, reversal);
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = lowerWick,
            [nameof(LowerWick)] = lowerWick,
            [nameof(UpperWick)] = upperWick,
            [nameof(Body)] = body,
            [nameof(Reversal)] = reversal
        });
    }
}
