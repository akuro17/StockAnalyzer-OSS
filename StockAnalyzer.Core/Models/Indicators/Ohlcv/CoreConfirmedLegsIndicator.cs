using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.ConfirmedLegs)]
public sealed class CoreConfirmedLegsIndicator : CoreIndicatorBase
{
    public override string Name => "Confirmed Legs";
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> PivotPrice => Values;
    public IReadOnlyList<decimal?> PivotSide { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> PriceRatio { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> TimeRatio { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> Symmetric { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> Depth { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> RecoveryBars { get; private set; } = Array.Empty<decimal?>();

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.ConfirmedLegs,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = true,
        ParameterObject = new CoreConfirmedLegsParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(PivotPrice), DisplayName = nameof(PivotPrice), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(PivotPrice)], RenderPrimitive = SeriesPrimitiveType.Dot }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateCore(candles, CancellationToken.None);

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int count = candles.Count;
        DateTime previous = default;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            CoreCandleData? bar = candles[i];
            if (bar is null || (i > 0 && bar.Timestamp <= previous))
                return IndicatorResult.Failure($"Invalid candle at index {i}: null or non-increasing timestamp.");
            previous = bar.Timestamp;
        }

        var price = new decimal?[count];
        var side = new decimal?[count];
        var priceRatio = new decimal?[count];
        var timeRatio = new decimal?[count];
        var symmetric = new decimal?[count];
        var depth = new decimal?[count];
        var recovery = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                CoreCandleData c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            var ctx = new PatternSeriesContext(bars, count);
            ConfirmedLegsMath.Fill(ctx, price, side, priceRatio, timeRatio, symmetric, depth, recovery, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(price);
        PivotSide = side;
        PriceRatio = priceRatio;
        TimeRatio = timeRatio;
        Symmetric = symmetric;
        Depth = depth;
        RecoveryBars = recovery;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>()
        {
            [IndicatorResult.MainSeriesName] = price,
            [nameof(PivotPrice)] = price,
            [nameof(PivotSide)] = side,
            [nameof(PriceRatio)] = priceRatio,
            [nameof(TimeRatio)] = timeRatio,
            [nameof(Symmetric)] = symmetric,
            [nameof(Depth)] = depth,
            [nameof(RecoveryBars)] = recovery
        });
    }
}
