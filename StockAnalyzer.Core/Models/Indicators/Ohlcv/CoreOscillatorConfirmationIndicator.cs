using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.OscillatorConfirmation)]
public sealed class CoreOscillatorConfirmationIndicator : CoreIndicatorBase
{
    public override string Name => "Oscillator Confirmation";
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Converges => Values;
    public IReadOnlyList<decimal?> Reentry { get; private set; } = Array.Empty<decimal?>();

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.OscillatorConfirmation,
        Category = CoreIndicatorCategory.Oscillator,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreOscillatorConfirmationParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(Reentry), DisplayName = nameof(Reentry), Color = IndicatorDefaultConstants.Purple, TargetSeries = [nameof(Reentry)], RenderPrimitive = SeriesPrimitiveType.Histogram },
            new() { Name = nameof(Converges), DisplayName = nameof(Converges), Color = IndicatorDefaultConstants.Blue, TargetSeries = [nameof(Converges)], RenderPrimitive = SeriesPrimitiveType.Dot }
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

        var owner = (CoreRsiIndicator)IndicatorFactory.CreateStatic(IndicatorType.RSI,
            new CoreRsiParameter { Period = CoreOscillatorConfirmationParameter.RsiPeriod })!;
        var converges = new decimal?[count];
        var reentry = new decimal?[count];
        // Invocation-local RSI samples are indexed by the original bar. A
        // confirmation may lag its pivot arbitrarily, so a fixed ring is unsafe.
        var rsi = new decimal?[count];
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
            OscillatorConfirmationMath.Fill(ctx, owner, rsi, converges, reentry, token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(converges);
        Reentry = reentry;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>()
        {
            [IndicatorResult.MainSeriesName] = converges,
            [nameof(Converges)] = converges,
            [nameof(Reentry)] = reentry
        });
    }
}
