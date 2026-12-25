using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.ResidualChannel)]
public sealed class CoreResidualChannelIndicator : CoreIndicatorBase
{
    public override string Name => "Residual Channel";
    public override bool IsOverlay => true;
    private IReadOnlyList<decimal?> _upper = Array.Empty<decimal?>();
    private IReadOnlyList<decimal?> _lower = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> Fit => Values;

    // The base clears Values before even null/empty/cancelled calls can reach CalculateCore.
    // Publish the bands only when that same calculation has published its fit.
    public IReadOnlyList<decimal?> Upper => Values.Count == 0 ? Array.Empty<decimal?>() : _upper;
    public IReadOnlyList<decimal?> Lower => Values.Count == 0 ? Array.Empty<decimal?>() : _lower;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.ResidualChannel,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = true,
        ParameterObject = new CoreResidualChannelParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(Fit), DisplayName = nameof(Fit), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Fit)] },
            new() { Name = "Bands", DisplayName = "Bands (Upper/Lower)", Color = IndicatorDefaultConstants.BollingerBandsColor, TargetSeries = [nameof(Upper), nameof(Lower)] }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateCore(candles, CancellationToken.None);

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.Required);

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var evidence = candles as FullHistoryIndicatorInput<CoreCandleData>;
        if (evidence is not null && !FullHistoryIndicatorInput<CoreCandleData>.IsExactSuffix(evidence.Window, evidence.History))
            return IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.Required);
        if (evidence is not null) candles = evidence.History;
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
        var fit = new decimal?[count];
        var upper = new decimal?[count];
        var lower = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                CoreCandleData c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            ResidualChannelMath.Fill(bars, count, CoreResidualChannelParameter.Window,
                CoreResidualChannelParameter.Multiplier, fit, upper, lower, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }

        token.ThrowIfCancellationRequested();
        if (evidence is { StartIndex: > 0 })
        {
            fit = fit[evidence.StartIndex..];
            upper = upper[evidence.StartIndex..];
            lower = lower[evidence.StartIndex..];
        }
        var result = IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = fit, [nameof(Fit)] = fit,
            [nameof(Upper)] = upper, [nameof(Lower)] = lower
        });
        _values.AddRange(fit);
        _upper = upper;
        _lower = lower;
        return result;
    }
}
