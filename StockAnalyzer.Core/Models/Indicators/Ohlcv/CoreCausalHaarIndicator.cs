using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.CausalHaar)]
public sealed class CoreCausalHaarIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _detail = Array.Empty<decimal?>();
    public int Level { get; private set; } = CoreCausalHaarParameter.DefaultLevel;
    public override string Name => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Causal Undecimated Haar ({Level})");
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> Approximation => Values;
    public IReadOnlyList<decimal?> Detail => Values.Count == 0 ? Array.Empty<decimal?>() : _detail;

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreCausalHaarParameter p) { p.Validate(); Level = p.Level; }
    }

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.CausalHaar, Category = CoreIndicatorCategory.Math,
        IsEnabled = false, IsOverlay = true, ParameterObject = new CoreCausalHaarParameter(),
        Color = IndicatorDefaultConstants.Blue, Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors = [new() { Name = nameof(Approximation), DisplayName = nameof(Approximation),
            Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Approximation)] }]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.CausalHaar));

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
            CoreCandleData? c = candles[i];
            if (c is null || (i != 0 && c.Timestamp <= previous))
                return IndicatorResult.Failure(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Invalid candle at index {i}: null or non-increasing timestamp."));
            previous = c.Timestamp;
        }

        var approximation = new decimal?[count];
        var detail = new decimal?[count];
        int age = 0, chunk = Math.Min(CoreCausalHaarParameter.MaxChunkLength, count);
        var bars = ArrayPool<CandleData>.Shared.Rent(chunk);
        try
        {
            var history = ArrayPool<decimal>.Shared.Rent((1 << Level) - 1);
            try
            {
                for (int start = 0; start < count;)
                {
                    int length = Math.Min(chunk, count - start);
                    for (int i = 0; i < length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var c = candles[start + i];
                        bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
                    }
                    CausalHaarMath.FillChunk(bars, length, Level, history, ref age,
                        approximation.AsSpan(start, length), detail.AsSpan(start, length), token);
                    start += length;
                }
            }
            finally { ArrayPool<decimal>.Shared.Return(history); }
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }
        token.ThrowIfCancellationRequested();
        _values.AddRange(approximation);
        _detail = detail;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = approximation,
            [nameof(Approximation)] = approximation, [nameof(Detail)] = detail
        });
    }
}
