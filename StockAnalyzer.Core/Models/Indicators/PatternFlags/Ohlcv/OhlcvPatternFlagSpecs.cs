using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Models.Indicators.PatternFlags.Ohlcv;

internal static class OhlcvPatternFlagSpecs
{
    internal static PatternFlagSpec[] CreateSpecs() =>
    [
        new PatternFlagSpec(
            IndicatorType.WilliamsFractal,
            CoreIndicatorCategory.PatternRecognition,
            CoreWilliamsFractalParameter.WindowBars,
            PatternFlagEvaluationModel.FullSeries,
            HasDirection: true,
            IndicatorDefaultConstants.PatternRecognitionFlagColor,
            typeof(CoreWilliamsFractalParameter),
            BullishSeries: nameof(CoreWilliamsFractalIndicator.BullishWilliamsFractal),
            BearishSeries: nameof(CoreWilliamsFractalIndicator.BearishWilliamsFractal)),
        new PatternFlagSpec(
            IndicatorType.RsiFailureSwing,
            CoreIndicatorCategory.PatternRecognition,
            CoreRsiFailureSwingParameter.MinBars,
            PatternFlagEvaluationModel.FullSeries,
            HasDirection: true,
            IndicatorDefaultConstants.PatternRecognitionFlagColor,
            typeof(CoreRsiFailureSwingParameter),
            BullishSeries: nameof(CoreRsiFailureSwingIndicator.BullishRsiFailureSwing),
            BearishSeries: nameof(CoreRsiFailureSwingIndicator.BearishRsiFailureSwing)),
        new PatternFlagSpec(
            IndicatorType.SpreadVolume,
            CoreIndicatorCategory.PatternRecognition,
            CoreSpreadVolumeParameter.MinBars,
            PatternFlagEvaluationModel.FullSeries,
            HasDirection: true,
            IndicatorDefaultConstants.PatternRecognitionFlagColor,
            typeof(CoreSpreadVolumeParameter),
            BullishSeries: nameof(CoreSpreadVolumeIndicator.BullishSpreadVolume),
            BearishSeries: nameof(CoreSpreadVolumeIndicator.BearishSpreadVolume))
    ];
}
