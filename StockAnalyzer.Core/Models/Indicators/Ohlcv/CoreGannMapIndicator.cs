using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.GannMap)]
public sealed class CoreGannMapIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _balance = [], _cross = [], _up = [], _down = [];
    public int TimeRatio { get; private set; } = CoreGannMapParameter.DefaultTimeRatio;
    public int PriceRatio { get; private set; } = CoreGannMapParameter.DefaultPriceRatio;
    public int SquareStep { get; private set; } = CoreGannMapParameter.DefaultSquareStep;
    public override string Name => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Gann Map ({TimeRatio}:{PriceRatio}, {SquareStep})");
    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreGannMapParameter p)
        {
            p.Validate();
            (TimeRatio, PriceRatio, SquareStep) = (p.TimeRatio, p.PriceRatio, p.SquareStep);
        }
    }
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> Ray => Values;
    public IReadOnlyList<decimal?> Balance => Values.Count == 0 ? Array.Empty<decimal?>() : _balance;
    public IReadOnlyList<decimal?> Cross => Values.Count == 0 ? Array.Empty<decimal?>() : _cross;
    public IReadOnlyList<decimal?> SquareUp => Values.Count == 0 ? Array.Empty<decimal?>() : _up;
    public IReadOnlyList<decimal?> SquareDown => Values.Count == 0 ? Array.Empty<decimal?>() : _down;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.GannMap, Category = CoreIndicatorCategory.Trend,
        IsEnabled = false, IsOverlay = true, ParameterObject = new CoreGannMapParameter(),
        Color = IndicatorDefaultConstants.Blue, Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(Ray), DisplayName = nameof(Ray), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Ray)] },
            new() { Name = nameof(SquareUp), DisplayName = nameof(SquareUp), Color = IndicatorDefaultConstants.BollingerBandsColor, TargetSeries = [nameof(SquareUp)] },
            new() { Name = nameof(SquareDown), DisplayName = nameof(SquareDown), Color = IndicatorDefaultConstants.BollingerBandsColor, TargetSeries = [nameof(SquareDown)] }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.GannMap));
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
        var ray = new decimal?[count];
        var balance = new decimal?[count];
        var cross = new decimal?[count];
        var up = new decimal?[count];
        var down = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            GannMapMath.Fill(new PatternSeriesContext(bars, count), TimeRatio, PriceRatio, SquareStep,
                ray, balance, cross, up, down, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(ray);
        (_balance, _cross, _up, _down) = (balance, cross, up, down);
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = ray, [nameof(Ray)] = ray,
            [nameof(Balance)] = balance, [nameof(Cross)] = cross,
            [nameof(SquareUp)] = up, [nameof(SquareDown)] = down
        });
    }
}
