using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.ReturnHistogram)]
public sealed class CoreReturnHistogramIndicator : CoreIndicatorBase
{
    public int SelectedBin { get; private set; } = CoreReturnHistogramParameter.DefaultBin;
    public override string Name => $"Return Histogram ({SelectedBin})";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Count => Values;
    public IReadOnlyList<decimal?> Frequency { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> CurrentBin { get; private set; } = Array.Empty<decimal?>();

    public override void Configure(CoreIndicatorParameterBase parameters)
    {
        if (parameters is CoreReturnHistogramParameter p)
        {
            p.Validate();
            SelectedBin = p.SelectedBin;
        }
    }

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.ReturnHistogram,
        Category = CoreIndicatorCategory.Math,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreReturnHistogramParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(Count), DisplayName = nameof(Count), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Count)] }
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

        var counts = new decimal?[count];
        var frequency = new decimal?[count];
        var currentBin = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                CoreCandleData c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }

            Span<decimal> ring = stackalloc decimal[CoreReturnHistogramParameter.ReturnCount];
            Span<int> bins = stackalloc int[CoreReturnHistogramParameter.BinCount];
            ReturnHistogramMath.Fill(bars, count, ring, bins, SelectedBin, counts, frequency, currentBin, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(counts);
        Frequency = frequency;
        CurrentBin = currentBin;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>()
        {
            [IndicatorResult.MainSeriesName] = counts,
            [nameof(Count)] = counts,
            [nameof(Frequency)] = frequency,
            [nameof(CurrentBin)] = currentBin
        });
    }
}
