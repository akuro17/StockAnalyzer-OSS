using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.RangeImpulse)]
public sealed class CoreRangeImpulseIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _position = [], _side = [], _impulse = [];
    public override string Name => "Range Impulse";
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> Equilibrium => Values;
    public IReadOnlyList<decimal?> Position => Values.Count == 0 ? Array.Empty<decimal?>() : _position;
    public IReadOnlyList<decimal?> PremiumSide => Values.Count == 0 ? Array.Empty<decimal?>() : _side;
    public IReadOnlyList<decimal?> Impulse => Values.Count == 0 ? Array.Empty<decimal?>() : _impulse;
    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.RangeImpulse, Category = CoreIndicatorCategory.Trend,
        IsEnabled = false, IsOverlay = true, ParameterObject = new CoreRangeImpulseParameter(),
        Color = IndicatorDefaultConstants.Blue, Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors = [new() { Name = nameof(Equilibrium), DisplayName = nameof(Equilibrium),
            Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Equilibrium)] }]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.RangeImpulse));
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
        var eq = new decimal?[count];
        var pos = new decimal?[count];
        var side = new decimal?[count];
        var impulse = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var b = candles[i];
                bars[i] = new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume);
            }
            RangeImpulseMath.Fill(new PatternSeriesContext(bars, count), eq, pos, side, impulse, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(eq);
        (_position, _side, _impulse) = (pos, side, impulse);
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = eq, [nameof(Equilibrium)] = eq,
            [nameof(Position)] = pos, [nameof(PremiumSide)] = side, [nameof(Impulse)] = impulse
        });
    }
}
