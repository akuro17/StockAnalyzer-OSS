using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.Models.Indicators.PatternFlags.Smc;

/// <summary>Catalog specifications for Smart Money Concepts (SMC) pattern flag indicators.</summary>
internal static class SmcPatternFlagSpecs
{
    internal static PatternFlagSpec[] CreateSpecs() => new[]
    {
        new PatternFlagSpec(
            IndicatorType.SmcMarketStructureShift,
            CoreIndicatorCategory.MarketStructure,
            PatternSpecConstants.SmcMinBars,
            PatternFlagEvaluationModel.FullSeries,
            HasDirection: true,
            IndicatorDefaultConstants.MarketStructureFlagColor,
            typeof(CoreSmcMssParameter),
            BullishSeries: nameof(CoreSmcMarketStructureShiftIndicator.BullishMss),
            BearishSeries: nameof(CoreSmcMarketStructureShiftIndicator.BearishMss)),
        new PatternFlagSpec(
            IndicatorType.SmcLiquiditySweep,
            CoreIndicatorCategory.MarketStructure,
            PatternSpecConstants.SmcMinBars,
            PatternFlagEvaluationModel.FullSeries,
            HasDirection: true,
            IndicatorDefaultConstants.MarketStructureFlagColor,
            typeof(CoreSmcLiquiditySweepParameter),
            BullishSeries: nameof(CoreSmcLiquiditySweepIndicator.BullishSweep),
            BearishSeries: nameof(CoreSmcLiquiditySweepIndicator.BearishSweep)),
        new PatternFlagSpec(
            IndicatorType.SmcOrderBlock,
            CoreIndicatorCategory.MarketStructure,
            PatternSpecConstants.SmcMinBars,
            PatternFlagEvaluationModel.FullSeries,
            HasDirection: true,
            IndicatorDefaultConstants.MarketStructureFlagColor,
            typeof(CoreSmcOrderBlockParameter),
            BullishSeries: nameof(CoreSmcOrderBlockIndicator.DemandOb),
            BearishSeries: nameof(CoreSmcOrderBlockIndicator.SupplyOb)),
        new PatternFlagSpec(
            IndicatorType.SmcBreakerBlock,
            CoreIndicatorCategory.MarketStructure,
            PatternSpecConstants.SmcMinBars,
            PatternFlagEvaluationModel.FullSeries,
            HasDirection: true,
            IndicatorDefaultConstants.MarketStructureFlagColor,
            typeof(CoreSmcBreakerBlockParameter),
            BullishSeries: nameof(CoreSmcBreakerBlockIndicator.BullishBreaker),
            BearishSeries: nameof(CoreSmcBreakerBlockIndicator.BearishBreaker)),
        new PatternFlagSpec(
            IndicatorType.SmcFairValueGap,
            CoreIndicatorCategory.MarketStructure,
            PatternSpecConstants.SmcMinBars,
            PatternFlagEvaluationModel.FullSeries,
            HasDirection: true,
            IndicatorDefaultConstants.MarketStructureFlagColor,
            typeof(CoreSmcFvgParameter),
            BullishSeries: nameof(CoreSmcFairValueGapIndicator.BullishFvg),
            BearishSeries: nameof(CoreSmcFairValueGapIndicator.BearishFvg)),
        new PatternFlagSpec(
            IndicatorType.SmcInversionFvg,
            CoreIndicatorCategory.MarketStructure,
            PatternSpecConstants.SmcMinBars,
            PatternFlagEvaluationModel.FullSeries,
            HasDirection: true,
            IndicatorDefaultConstants.MarketStructureFlagColor,
            typeof(CoreSmcInversionFvgParameter),
            BullishSeries: nameof(CoreSmcInversionFvgIndicator.BullishIfvg),
            BearishSeries: nameof(CoreSmcInversionFvgIndicator.BearishIfvg)),
    };
}
