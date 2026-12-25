using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.FibonacciMap)]
public sealed class CoreFibonacciMapIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _extension = Array.Empty<decimal?>(), _timeHit = Array.Empty<decimal?>();
    public decimal RetracementRatio { get; private set; } = CoreFibonacciMapParameter.DefaultRetracement;
    public decimal ExtensionRatio { get; private set; } = CoreFibonacciMapParameter.DefaultExtension;
    public override string Name => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Fibonacci Map ({RetracementRatio}, {ExtensionRatio})");
    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreFibonacciMapParameter p)
        {
            p.Validate();
            RetracementRatio = p.RetracementRatio;
            ExtensionRatio = p.ExtensionRatio;
        }
    }
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> Retrace => Values;
    public IReadOnlyList<decimal?> Extension => Values.Count == 0 ? Array.Empty<decimal?>() : _extension;
    public IReadOnlyList<decimal?> TimeHit => Values.Count == 0 ? Array.Empty<decimal?>() : _timeHit;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.FibonacciMap, Category = CoreIndicatorCategory.Trend,
        IsEnabled = false, IsOverlay = true, ParameterObject = new CoreFibonacciMapParameter(),
        Color = IndicatorDefaultConstants.Blue, Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(Retrace), DisplayName = nameof(Retrace), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Retrace)] },
            new() { Name = nameof(Extension), DisplayName = nameof(Extension), Color = IndicatorDefaultConstants.BollingerBandsColor, TargetSeries = [nameof(Extension)] }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.FibonacciMap));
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
        var retrace = new decimal?[count];
        var extension = new decimal?[count];
        var timeHit = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            FibonacciMapMath.Fill(new PatternSeriesContext(bars, count), RetracementRatio, ExtensionRatio, retrace, extension, timeHit, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(retrace);
        _extension = extension;
        _timeHit = timeHit;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = retrace, [nameof(Retrace)] = retrace,
            [nameof(Extension)] = extension, [nameof(TimeHit)] = timeHit
        });
    }
}
