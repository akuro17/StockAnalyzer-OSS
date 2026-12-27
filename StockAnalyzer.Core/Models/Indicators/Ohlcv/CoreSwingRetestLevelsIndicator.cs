using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.SwingRetestLevels)]
public sealed class CoreSwingRetestLevelsIndicator : CoreIndicatorBase
{
    private IReadOnlyList<decimal?> _retest = Array.Empty<decimal?>(), _testedBottom = Array.Empty<decimal?>();
    public override string Name => IndicatorType.SwingRetestLevels.GetDescription();
    public override bool IsOverlay => true;
    public IReadOnlyList<decimal?> Retest => Values.Count == 0 ? Array.Empty<decimal?>() : _retest;
    public IReadOnlyList<decimal?> TestedTop => Values;
    public IReadOnlyList<decimal?> TestedBottom => Values.Count == 0 ? Array.Empty<decimal?>() : _testedBottom;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.SwingRetestLevels,
        Category = CoreIndicatorCategory.Trend,
        IsEnabled = false,
        IsOverlay = true,
        ParameterObject = new CoreSwingRetestLevelsParameter(),
        Color = IndicatorDefaultConstants.Blue,
        Thickness = IndicatorDefaultConstants.DefaultSubPanelThickness,
        Style = CoreLineStyle.Solid,
        SeriesColors =
        [
            new() { Name = nameof(TestedTop), DisplayName = nameof(TestedTop), Color = IndicatorDefaultConstants.Blue, RenderPrimitive = SeriesPrimitiveType.Dot, TargetSeries = [nameof(TestedTop)] },
            new() { Name = nameof(TestedBottom), DisplayName = nameof(TestedBottom), Color = IndicatorDefaultConstants.Cyan, RenderPrimitive = SeriesPrimitiveType.Dot, TargetSeries = [nameof(TestedBottom)] }
        ]
    };

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles) => CalculateCore(candles, default);

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.SwingRetestLevels));

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? default));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var proof = candles as FullHistoryIndicatorInput<CoreCandleData>;
        if (proof is not null)
        {
            if (!FullHistoryIndicatorInput<CoreCandleData>.IsExactSuffix(proof.Window, proof.History))
                return IndicatorResult.Failure(FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(IndicatorType.SwingRetestLevels));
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

        var retests = new decimal?[count];
        var testedTop = new decimal?[count];
        var testedBottom = new decimal?[count];
        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        bool valid;
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = candles[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }
            valid = SwingRetestLevelsMath.Fill(new PatternSeriesContext(bars, count), retests, testedTop, testedBottom, token);
        }
        finally { ArrayPool<CandleData>.Shared.Return(bars); }

        token.ThrowIfCancellationRequested();
        if (!valid)
            return IndicatorResult.Failure("FailedSwingZone source invariant violated: signed retest missing predecessor zone bounds.");

        if (proof is { StartIndex: > 0 })
        {
            retests = retests[proof.StartIndex..];
            testedTop = testedTop[proof.StartIndex..];
            testedBottom = testedBottom[proof.StartIndex..];
        }

        _values.AddRange(testedTop);
        _retest = retests;
        _testedBottom = testedBottom;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = testedTop,
            [nameof(Retest)] = retests,
            [nameof(TestedTop)] = testedTop,
            [nameof(TestedBottom)] = testedBottom
        });
    }
}
