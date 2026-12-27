using System.Buffers;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.Ohlcv;

[StockAnalyzerIndicator(IndicatorType.SpreadVolumeEvidence)]
public sealed class CoreSpreadVolumeEvidenceIndicator : CoreIndicatorBase, ICanonicalDailyIndicatorOutputs
{
    private IReadOnlyList<decimal?> _spreadRatio = Array.Empty<decimal?>();
    private IReadOnlyList<decimal?> _volumeRatio = Array.Empty<decimal?>();
    private IReadOnlyList<decimal?> _closeLocation = Array.Empty<decimal?>();

    public override string Name => IndicatorType.SpreadVolumeEvidence.GetDescription();
    public override bool IsOverlay => false;
    public IReadOnlyList<decimal?> Direction => Values;
    public IReadOnlyList<decimal?> SpreadRatio => Values.Count == 0 ? Array.Empty<decimal?>() : _spreadRatio;
    public IReadOnlyList<decimal?> VolumeRatio => Values.Count == 0 ? Array.Empty<decimal?>() : _volumeRatio;
    public IReadOnlyList<decimal?> CloseLocation => Values.Count == 0 ? Array.Empty<decimal?>() : _closeLocation;

    public override CoreIndicatorSettings GetDefaultSettings() => new()
    {
        TypeEnum = IndicatorType.SpreadVolumeEvidence,
        Category = CoreIndicatorCategory.PatternRecognition,
        IsEnabled = false,
        IsOverlay = false,
        ParameterObject = new CoreSpreadVolumeEvidenceParameter(),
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
            new() { Name = nameof(Direction), DisplayName = nameof(Direction), Color = IndicatorDefaultConstants.MacdHistogramColor, TargetSeries = [nameof(Direction)] },
        ]
    };

    public override Task<IIndicatorResult> CalculateAsync(IReadOnlyList<CoreCandleData> candles, IExecutionContext context)
        => Task.FromResult(CalculateGuarded(candles, (context as ICancellableExecutionContext)?.CancellationToken ?? CancellationToken.None));

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateCore(candles, CancellationToken.None);

    protected override IIndicatorResult CalculateSeriesCore(IReadOnlyList<decimal?> series, IReadOnlyList<decimal?>? dynamicPeriods = null)
        => IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

    void ICanonicalDailyIndicatorOutputs.ResetDailyOutputs()
    {
        _spreadRatio = Array.Empty<decimal?>();
        _volumeRatio = Array.Empty<decimal?>();
        _closeLocation = Array.Empty<decimal?>();
    }

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (candles is not CanonicalDailyIndicatorInput<CoreCandleData> evidence)
            return IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);

        var parent = IndicatorFactory.CreateStatic(IndicatorType.SpreadVolume);
        if (parent is null)
            return IndicatorResult.Failure("SpreadVolume indicator is not registered.");

        var parentResult = parent.CalculateAsync(evidence, new CoreExecutionContext(null, token)).GetAwaiter().GetResult();
        if (!parentResult.IsSuccessful)
            return IndicatorResult.Failure(parentResult.ErrorMessage ?? "SpreadVolume calculation failed.");

        var parentDirections = parentResult.GetSeries(IndicatorSeriesNames.PatternDirection);
        var history = evidence.History;
        int count = history.Count;
        int length = candles.Count;
        var directions = new decimal?[length];
        var spreadRatios = new decimal?[length];
        var volumeRatios = new decimal?[length];
        var closeLocations = new decimal?[length];

        var bars = ArrayPool<CandleData>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = history[i];
                bars[i] = new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
            }

            SpreadVolumeEvidenceMath.Fill(
                new PatternSeriesContext(bars, count),
                evidence.StartIndex,
                parentDirections,
                directions,
                spreadRatios,
                volumeRatios,
                closeLocations,
                token);
        }
        finally
        {
            ArrayPool<CandleData>.Shared.Return(bars);
        }

        token.ThrowIfCancellationRequested();
        _values.AddRange(directions);
        _spreadRatio = spreadRatios;
        _volumeRatio = volumeRatios;
        _closeLocation = closeLocations;
        return IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = directions,
            [nameof(Direction)] = directions,
            [nameof(SpreadRatio)] = spreadRatios,
            [nameof(VolumeRatio)] = volumeRatios,
            [nameof(CloseLocation)] = closeLocations,
        });
    }
}
