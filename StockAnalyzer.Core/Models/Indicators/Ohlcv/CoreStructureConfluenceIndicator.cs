using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.StructureConfluence)]
public sealed class CoreStructureConfluenceIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _liquidity = Array.Empty<decimal?>(), _imbalance = Array.Empty<decimal?>(), _agreement = Array.Empty<decimal?>();
    public override string Name => "Structure Confluence";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Structure => Values;
    public IReadOnlyList<decimal?> Liquidity => Values.Count == 0 ? Array.Empty<decimal?>() : _liquidity;
    public IReadOnlyList<decimal?> Imbalance => Values.Count == 0 ? Array.Empty<decimal?>() : _imbalance;
    public IReadOnlyList<decimal?> Agreement => Values.Count == 0 ? Array.Empty<decimal?>() : _agreement;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.StructureConfluence,
        Category = CoreIndicatorCategory.MarketStructure,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreStructureConfluenceParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        MinValue = -1m,
        MaxValue = 1m,
        SeriesColors =
        [
            new() { Name = nameof(Structure), DisplayName = nameof(Structure), Color = IndicatorDefaultConstants.Blue, RenderPrimitive = SeriesPrimitiveType.Histogram, TargetSeries = [nameof(Structure)] },
            new() { Name = nameof(Liquidity), DisplayName = nameof(Liquidity), Color = IndicatorDefaultConstants.Orange, RenderPrimitive = SeriesPrimitiveType.Histogram, TargetSeries = [nameof(Liquidity)] },
            new() { Name = nameof(Imbalance), DisplayName = nameof(Imbalance), Color = IndicatorDefaultConstants.Purple, RenderPrimitive = SeriesPrimitiveType.Histogram, TargetSeries = [nameof(Imbalance)] },
            new() { Name = nameof(Agreement), DisplayName = nameof(Agreement), Color = IndicatorDefaultConstants.Cyan, RenderPrimitive = SeriesPrimitiveType.Histogram, TargetSeries = [nameof(Agreement)] },
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);
    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.StructureConfluence));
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
        var structure = new decimal?[count];
        var liquidity = new decimal?[count];
        var imbalance = new decimal?[count];
        var agreement = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            var state = new StructureConfluenceMath.Calculation(bars, count);
            StructureConfluenceMath.Fill(bars, count, state, structure, liquidity, imbalance, agreement, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(structure);
        (_liquidity, _imbalance, _agreement) = (liquidity, imbalance, agreement);
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = structure,
            [nameof(Structure)] = structure,
            [nameof(Liquidity)] = liquidity,
            [nameof(Imbalance)] = imbalance,
            [nameof(Agreement)] = agreement
        });
    }
}
