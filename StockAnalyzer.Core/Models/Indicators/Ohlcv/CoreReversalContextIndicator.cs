using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.ReversalContext)]
public sealed class CoreReversalContextIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _reversal = Array.Empty<decimal?>();

    public override string Name => IndicatorType.ReversalContext.GetDescription();
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Setup => Values;
    public IReadOnlyList<decimal?> Reversal => Values.Count == 0 ? Array.Empty<decimal?>() : _reversal;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.ReversalContext,
        Category = CoreIndicatorCategory.Oscillator,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreReversalContextParameter(),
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
            new() { Name = nameof(Setup), DisplayName = nameof(Setup), Color = IndicatorDefaultConstants.MacdHistogramColor, TargetSeries = [nameof(Setup)] },
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.ReversalContext));

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var proof = candles as FullHistoryIndicatorInput<CoreCandleData>;
        if (proof is not null)
        {
            if (!FullHistoryIndicatorInput<CoreCandleData>.IsExactSuffix(proof.Window, proof.History))
                return IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.ReversalContext));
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

        var setups = new decimal?[count];
        var reversals = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }

            ReversalContextMath.Fill(new PatternSeriesContext(bars, count), setups, reversals, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        if (proof is { StartIndex: > 0 })
        {
            setups = setups[proof.StartIndex..];
            reversals = reversals[proof.StartIndex..];
        }

        _values.AddRange(setups);
        _reversal = reversals;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = setups,
            [nameof(Setup)] = setups,
            [nameof(Reversal)] = reversals,
        });
    }
}
