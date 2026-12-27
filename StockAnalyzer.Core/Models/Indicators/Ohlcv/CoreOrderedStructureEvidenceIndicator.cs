using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.OrderedStructureEvidence)]
public sealed class CoreOrderedStructureEvidenceIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _stage = Array.Empty<decimal?>();

    public override string Name => IndicatorType.OrderedStructureEvidence.GetDescription();
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Event => Values;
    public IReadOnlyList<decimal?> Stage => Values.Count == 0 ? Array.Empty<decimal?>() : _stage;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.OrderedStructureEvidence,
        Category = CoreIndicatorCategory.MarketStructure,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreOrderedStructureEvidenceParameter(),
        Color = IndicatorDefaultConstants.MacdHistogramColor,
        UpColor = IndicatorDefaultConstants.MacdHistogramUpColor,
        DownColor = IndicatorDefaultConstants.MacdHistogramDownColor,
        UseUpDownColors = true,
        IncludeZeroBaseline = true,
        MinValue = IndicatorDefaultConstants.PatternFlagBidirectionalMinValue,
        MaxValue = IndicatorDefaultConstants.PatternFlagMaxValue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(Event), DisplayName = nameof(Event), Color = IndicatorDefaultConstants.MacdHistogramColor, TargetSeries = [nameof(Event)] },
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.OrderedStructureEvidence));

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var proof = candles as FullHistoryIndicatorInput<CoreCandleData>;
        if (proof is not null)
        {
            if (!FullHistoryIndicatorInput<CoreCandleData>.IsExactSuffix(proof.Window, proof.History))
                return IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.OrderedStructureEvidence));
            candles = proof.History;
        }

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

        var events = new decimal?[count];
        var stages = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }

            var calc = new StructureConfluenceMath.Calculation(bars, count);
            OrderedStructureEvidenceMath.Fill(bars, count, calc, events, stages, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        if (proof is { StartIndex: > 0 })
        {
            events = events[proof.StartIndex..];
            stages = stages[proof.StartIndex..];
        }

        _values.AddRange(events);
        _stage = stages;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = events,
            [nameof(Event)] = events,
            [nameof(Stage)] = stages,
        });
    }
}
