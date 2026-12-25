using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.ThrustContinuity)]
public sealed class CoreThrustContinuityIndicator : CoreIndicatorBase
{
    public override string Name => "Thrust Continuity";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> UpRun => Values;
    public IReadOnlyList<decimal?> DownRun { get; private set; } = Array.Empty<decimal?>();
    public IReadOnlyList<decimal?> BodyRatio { get; private set; } = Array.Empty<decimal?>();

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.ThrustContinuity,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreThrustContinuityParameter(),
        Color = IndicatorDefaultConstants.PatternFlagBullishColor,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(UpRun), DisplayName = nameof(UpRun), Color = IndicatorDefaultConstants.PatternFlagBullishColor, TargetSeries = [nameof(UpRun)] },
            new() { Name = nameof(DownRun), DisplayName = nameof(DownRun), Color = IndicatorDefaultConstants.PatternFlagBearishColor, TargetSeries = [nameof(DownRun)] }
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

        var up = new decimal?[count];
        var down = new decimal?[count];
        var ratio = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                CoreCandleData c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            Span<decimal> ring = stackalloc decimal[CoreThrustContinuityParameter.BodyWindow];
            Span<decimal> scratch = stackalloc decimal[CoreThrustContinuityParameter.BodyWindow];
            ThrustContinuityMath.Fill(bars, count, ring, scratch, up, down, ratio, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(up);
        DownRun = down;
        BodyRatio = ratio;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>()
        {
            [IndicatorResult.MainSeriesName] = up,
            [nameof(UpRun)] = up,
            [nameof(DownRun)] = down,
            [nameof(BodyRatio)] = ratio
        });
    }
}
