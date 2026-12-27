#nullable enable
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Indicators.Advanced;
using StockAnalyzer.Core.Models.Indicators.Chart;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Indicators.Statistics;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Indicators.Volatility;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Models.Indicators;

/// <summary>Transformation rule applied to an indicator output series in a normalized same-axis comparison chart.</summary>
public enum ComparisonIndicatorTransformKind
{
    Unknown = 0,
    PriceLevel = 1,
    PriceDifference = 2,
    Invariant = 3,
}

/// <summary>
/// Single source of truth for canonical indicator output units across Core and MCP capabilities.
/// Reuses <see cref="DslIndicatorBindingCatalog.Rows"/> for the 264 DSL-bound single-ticker indicators
/// and supplements only display-series aliases plus the 26 non-DSL registered indicators.
/// </summary>
public static class IndicatorOutputUnitCatalog
{
    /// <summary>Indicator-level sentinel unit emitted when <see cref="GetSeriesUnits"/> contains two or more distinct canonical units.</summary>
    public const string MixedUnitToken = "mixed";

    private static readonly FrozenDictionary<IndicatorType, DslIndicatorBinding> DslBindingByType =
        DslIndicatorBindingCatalog.Rows.ToFrozenDictionary(static row => row.Type);

    // Display-series aliases exposed by IndicatorOutputSeriesResolver.GetDisplayNames whose names differ from DslIndicatorBindingCatalog.Outputs.
    private static readonly FrozenDictionary<(IndicatorType Type, string SeriesName), DslIndicatorUnit> DisplaySeriesUnitOverrides =
        new Dictionary<(IndicatorType, string), DslIndicatorUnit>
        {
            [(IndicatorType.Autocorrelation, CoreAutocorrelationIndicator.PeakCorrelationSeriesName)] = DslIndicatorUnit.Ratio,
            [(IndicatorType.BB, nameof(CoreBollingerBandsIndicator.UpperBand))] = DslIndicatorUnit.SameAsInput,
            [(IndicatorType.BB, nameof(CoreBollingerBandsIndicator.LowerBand))] = DslIndicatorUnit.SameAsInput,
            [(IndicatorType.Ichimoku, CoreIchimokuIndicator.TenkanSenSeriesName)] = DslIndicatorUnit.PriceNative,
            [(IndicatorType.Ichimoku, CoreIchimokuIndicator.ChikouSpanSeriesName)] = DslIndicatorUnit.PriceNative,
            [(IndicatorType.PrimeNumberBands, nameof(CorePrimeNumberBandsIndicator.UpperBand))] = DslIndicatorUnit.PriceNative,
            [(IndicatorType.PrimeNumberBands, nameof(CorePrimeNumberBandsIndicator.LowerBand))] = DslIndicatorUnit.PriceNative,
            [(IndicatorType.SSAAnomaly, "AnomalyState")] = DslIndicatorUnit.SignalFlag,
            [(IndicatorType.SSAAnomaly, nameof(CoreSSAAnomalyIndicator.AnomalyStateSeries))] = DslIndicatorUnit.SignalFlag,
            [(IndicatorType.SSAAnomaly, nameof(CoreSSAAnomalyIndicator.EnterThresholdSeries))] = DslIndicatorUnit.Dimensionless,
            [(IndicatorType.SSAAnomaly, nameof(CoreSSAAnomalyIndicator.ExitThresholdSeries))] = DslIndicatorUnit.Dimensionless,
            [(IndicatorType.SSAResidualBand, nameof(CoreSSAResidualBandIndicator.UpperBand))] = DslIndicatorUnit.SameAsInput,
            [(IndicatorType.SSAResidualBand, nameof(CoreSSAResidualBandIndicator.LowerBand))] = DslIndicatorUnit.SameAsInput,
            [(IndicatorType.SSAResidualBand, nameof(CoreSSAResidualBandIndicator.Center))] = DslIndicatorUnit.SameAsInput,
            [(IndicatorType.SSASNR, nameof(CoreSSASNRIndicator.SNR_dB))] = DslIndicatorUnit.Dimensionless,
            [(IndicatorType.SSASNR, nameof(CoreSSASNRIndicator.ThresholdHighSeries))] = DslIndicatorUnit.Dimensionless,
            [(IndicatorType.SSASNR, nameof(CoreSSASNRIndicator.ThresholdLowSeries))] = DslIndicatorUnit.Dimensionless,
            [(IndicatorType.Stoch, nameof(CoreStochasticIndicator.PercentK))] = DslIndicatorUnit.Percent0To100,
            [(IndicatorType.Stoch, nameof(CoreStochasticIndicator.PercentD))] = DslIndicatorUnit.Percent0To100,
        }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, DslIndicatorUnit> BoundaryPatternSeriesUnits = SingleSeriesMap(new (string, DslIndicatorUnit)[]
    {
        (IndicatorResult.MainSeriesName, DslIndicatorUnit.SignalFlag),
        (nameof(Ohlcv.CoreBoundaryPatternIndicatorBase.Breakout), DslIndicatorUnit.SignalFlag),
        (nameof(Ohlcv.CoreBoundaryPatternIndicatorBase.Formation), DslIndicatorUnit.BooleanFlag),
    });

    // Exact per-series units for registered IndicatorTypes not present in DslIndicatorBindingCatalog (cross-ticker, breadth, chart-structure).
    private static readonly FrozenDictionary<IndicatorType, FrozenDictionary<string, DslIndicatorUnit>> NonDslSeriesUnits =
        BuildNonDslSeriesUnits();

    private static FrozenDictionary<IndicatorType, FrozenDictionary<string, DslIndicatorUnit>> BuildNonDslSeriesUnits()
    {
        var map = new Dictionary<IndicatorType, FrozenDictionary<string, DslIndicatorUnit>>
        {
            [IndicatorType.CupHandle] = SingleSeriesMap(new (string, DslIndicatorUnit)[] { (IndicatorResult.MainSeriesName, DslIndicatorUnit.BooleanFlag) }),
            [IndicatorType.IchimokuProjections] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreIchimokuProjectionsIndicator.Wave), DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreIchimokuProjectionsIndicator.NTarget), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreIchimokuProjectionsIndicator.VTarget), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreIchimokuProjectionsIndicator.ETarget), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreIchimokuProjectionsIndicator.NTTarget), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreIchimokuProjectionsIndicator.TimeHit), DslIndicatorUnit.BooleanFlag),
            }),
            [IndicatorType.DowConfirmation] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreDowConfirmationIndicator.Trend), DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreDowConfirmationIndicator.VolumeConfirmed), DslIndicatorUnit.BooleanFlag),
            }),
            [IndicatorType.MarketPhaseTransitions] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreMarketPhaseTransitionsIndicator.Changed), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreMarketPhaseTransitionsIndicator.FromPhase), DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreMarketPhaseTransitionsIndicator.ToPhase), DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreMarketPhaseTransitionsIndicator.PriorBars), DslIndicatorUnit.PeriodCount),
            }),
            [IndicatorType.MarketPhases] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreMarketPhasesIndicator.Phase), DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreMarketPhasesIndicator.BarsInState), DslIndicatorUnit.PeriodCount),
            }),
            [IndicatorType.ReversalEvidence] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreReversalEvidenceIndicator.LowerWick), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreReversalEvidenceIndicator.UpperWick), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreReversalEvidenceIndicator.Body), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreReversalEvidenceIndicator.Reversal), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.ReversalContext] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreReversalContextIndicator.Setup), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreReversalContextIndicator.Reversal), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.StructureConfluence] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreStructureConfluenceIndicator.Structure), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreStructureConfluenceIndicator.Liquidity), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreStructureConfluenceIndicator.Imbalance), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreStructureConfluenceIndicator.Agreement), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.OrderedStructureEvidence] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreOrderedStructureEvidenceIndicator.Event), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreOrderedStructureEvidenceIndicator.Stage), DslIndicatorUnit.Dimensionless),
            }),
            [IndicatorType.NominalCycles] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreNominalCyclesIndicator.ObservedPeriod), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreNominalCyclesIndicator.Phase), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreNominalCyclesIndicator.FLD), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreNominalCyclesIndicator.VtlLow), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreNominalCyclesIndicator.VtlHigh), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreNominalCyclesIndicator.Signal), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreNominalCyclesIndicator.Target), DslIndicatorUnit.PriceNative),
            }),
            [IndicatorType.DailyAmd] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreDailyAmdIndicator.Phase), DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreDailyAmdIndicator.Side), DslIndicatorUnit.Dimensionless),
            }),
            [IndicatorType.DailyAmdRange] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreDailyAmdRangeIndicator.RangeHigh), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreDailyAmdRangeIndicator.RangeLow), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreDailyAmdRangeIndicator.PhaseAge), DslIndicatorUnit.PeriodCount),
            }),
            [IndicatorType.FailedSwingZone] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreFailedSwingZoneIndicator.Top), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreFailedSwingZoneIndicator.Bottom), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreFailedSwingZoneIndicator.Retest), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.SwingRetestLevels] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreSwingRetestLevelsIndicator.Retest), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreSwingRetestLevelsIndicator.TestedTop), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreSwingRetestLevelsIndicator.TestedBottom), DslIndicatorUnit.PriceNative),
            }),
            [IndicatorType.TripleReversal] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.BooleanFlag),
                (IndicatorSeriesNames.PatternDirection, DslIndicatorUnit.SignalFlag),
                (nameof(PatternFlags.Formations.CoreTripleReversalIndicator.BullishTripleReversal), DslIndicatorUnit.SignalFlag),
                (nameof(PatternFlags.Formations.CoreTripleReversalIndicator.BearishTripleReversal), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.SpreadVolume] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.BooleanFlag),
                (IndicatorSeriesNames.PatternDirection, DslIndicatorUnit.SignalFlag),
                (nameof(PatternFlags.Ohlcv.CoreSpreadVolumeIndicator.BullishSpreadVolume), DslIndicatorUnit.SignalFlag),
                (nameof(PatternFlags.Ohlcv.CoreSpreadVolumeIndicator.BearishSpreadVolume), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.SpreadVolumeEvidence] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreSpreadVolumeEvidenceIndicator.Direction), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreSpreadVolumeEvidenceIndicator.SpreadRatio), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreSpreadVolumeEvidenceIndicator.VolumeRatio), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreSpreadVolumeEvidenceIndicator.CloseLocation), DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.RsiFailureSwing] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.BooleanFlag),
                (IndicatorSeriesNames.PatternDirection, DslIndicatorUnit.SignalFlag),
                (nameof(PatternFlags.Ohlcv.CoreRsiFailureSwingIndicator.BullishRsiFailureSwing), DslIndicatorUnit.SignalFlag),
                (nameof(PatternFlags.Ohlcv.CoreRsiFailureSwingIndicator.BearishRsiFailureSwing), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.WilliamsFractal] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.BooleanFlag),
                (IndicatorSeriesNames.PatternDirection, DslIndicatorUnit.SignalFlag),
                (nameof(PatternFlags.Ohlcv.CoreWilliamsFractalIndicator.BullishWilliamsFractal), DslIndicatorUnit.SignalFlag),
                (nameof(PatternFlags.Ohlcv.CoreWilliamsFractalIndicator.BearishWilliamsFractal), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.LiquidityMap] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreLiquidityMapIndicator.BuyLevel), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreLiquidityMapIndicator.SellLevel), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreLiquidityMapIndicator.EqualHigh), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreLiquidityMapIndicator.EqualLow), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreLiquidityMapIndicator.Illiquidity), DslIndicatorUnit.InverseTradedValue),
            }),
            [IndicatorType.BoundaryBreakout] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreBoundaryBreakoutIndicator.Shape), DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreBoundaryBreakoutIndicator.Break), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreBoundaryBreakoutIndicator.Rectangle), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreBoundaryBreakoutIndicator.RisingWedge), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreBoundaryBreakoutIndicator.FallingWedge), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreBoundaryBreakoutIndicator.AscendingTriangle), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreBoundaryBreakoutIndicator.DescendingTriangle), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreBoundaryBreakoutIndicator.SymmetricTriangle), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreBoundaryBreakoutIndicator.Pennant), DslIndicatorUnit.BooleanFlag),
            }),
            [IndicatorType.RangeImpulse] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreRangeImpulseIndicator.Equilibrium), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreRangeImpulseIndicator.Position), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreRangeImpulseIndicator.PremiumSide), DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreRangeImpulseIndicator.Impulse), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.GannMap] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreGannMapIndicator.Ray), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreGannMapIndicator.Balance), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreGannMapIndicator.Cross), DslIndicatorUnit.SignalFlag),
                (nameof(Ohlcv.CoreGannMapIndicator.SquareUp), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreGannMapIndicator.SquareDown), DslIndicatorUnit.PriceNative),
            }),
            [IndicatorType.FibonacciMap] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreFibonacciMapIndicator.Retrace), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreFibonacciMapIndicator.Extension), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreFibonacciMapIndicator.TimeHit), DslIndicatorUnit.BooleanFlag),
            }),
            [IndicatorType.SwingChannel] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreSwingChannelIndicator.Support), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreSwingChannelIndicator.Upper), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreSwingChannelIndicator.Break), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.CalendarReturns] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreCalendarReturnsIndicator.Samples), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreCalendarReturnsIndicator.Mean), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreCalendarReturnsIndicator.WinRate), DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.CalendarMarginals] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreCalendarMarginalsIndicator.MonthSamples), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreCalendarMarginalsIndicator.MonthMean), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreCalendarMarginalsIndicator.MonthWinRate), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreCalendarMarginalsIndicator.WeekdaySamples), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreCalendarMarginalsIndicator.WeekdayMean), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreCalendarMarginalsIndicator.WeekdayWinRate), DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.CausalHaar] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreCausalHaarIndicator.Approximation), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreCausalHaarIndicator.Detail), DslIndicatorUnit.PriceNative),
            }),
            [IndicatorType.ResidualChannel] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreResidualChannelIndicator.Fit), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreResidualChannelIndicator.Upper), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreResidualChannelIndicator.Lower), DslIndicatorUnit.PriceNative),
            }),
            [IndicatorType.BreakoutPersistence] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreBreakoutPersistenceIndicator.HighRate), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreBreakoutPersistenceIndicator.LowRate), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreBreakoutPersistenceIndicator.AdverseRatio), DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.ReturnHistogram] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreReturnHistogramIndicator.Count), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreReturnHistogramIndicator.Frequency), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreReturnHistogramIndicator.CurrentBin), DslIndicatorUnit.Dimensionless),
            }),
            [IndicatorType.GapRecovery] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreGapRecoveryIndicator.FilledCount), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreGapRecoveryIndicator.NewestFillAge), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreGapRecoveryIndicator.ActiveCount), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreGapRecoveryIndicator.MaturedHit), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreGapRecoveryIndicator.Probability), DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.OscillatorConfirmation] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreOscillatorConfirmationIndicator.Converges), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreOscillatorConfirmationIndicator.Reentry), DslIndicatorUnit.SignalFlag),
            }),
            [IndicatorType.ConfirmedLegs] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreConfirmedLegsIndicator.PivotPrice), DslIndicatorUnit.PriceNative),
                (nameof(Ohlcv.CoreConfirmedLegsIndicator.PivotSide), DslIndicatorUnit.Dimensionless),
                (nameof(Ohlcv.CoreConfirmedLegsIndicator.PriceRatio), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreConfirmedLegsIndicator.TimeRatio), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreConfirmedLegsIndicator.Symmetric), DslIndicatorUnit.BooleanFlag),
                (nameof(Ohlcv.CoreConfirmedLegsIndicator.Depth), DslIndicatorUnit.Ratio),
                (nameof(Ohlcv.CoreConfirmedLegsIndicator.RecoveryBars), DslIndicatorUnit.PeriodCount),
            }),
            [IndicatorType.ThrustContinuity] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (IndicatorResult.MainSeriesName, DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreThrustContinuityIndicator.UpRun), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreThrustContinuityIndicator.DownRun), DslIndicatorUnit.PeriodCount),
                (nameof(Ohlcv.CoreThrustContinuityIndicator.BodyRatio), DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.CointegrationSpread] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (nameof(IndicatorType.CointegrationSpread), DslIndicatorUnit.PriceNative),
                (CoreCointegrationSpreadIndicator.ZScoreSeriesName, DslIndicatorUnit.Dimensionless),
                (CoreCointegrationSpreadIndicator.HedgeRatioSeriesName, DslIndicatorUnit.Ratio),
                (CoreCointegrationSpreadIndicator.InterceptSeriesName, DslIndicatorUnit.PriceNative),
                (CoreCointegrationSpreadIndicator.ADFStatisticSeriesName, DslIndicatorUnit.Dimensionless),
                (CoreCointegrationSpreadIndicator.HalfLifeSeriesName, DslIndicatorUnit.PeriodCount),
            }),
            [IndicatorType.Correlation] = MainOnlyMap(nameof(IndicatorType.Correlation), DslIndicatorUnit.Ratio),
            [IndicatorType.CrossCorrelation] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (nameof(IndicatorType.CrossCorrelation), DslIndicatorUnit.Ratio),
                (CoreCrossCorrelationIndicator.OptimalLagSeriesName, DslIndicatorUnit.PeriodCount),
            }),
            [IndicatorType.CrossTickerDtw] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (CoreCrossTickerDtwIndicator.NormalizedDistanceSeriesName, DslIndicatorUnit.Dimensionless),
                (CoreCrossTickerDtwIndicator.SimilarityScoreSeriesName, DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.GrangerCausality] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (nameof(IndicatorType.GrangerCausality), DslIndicatorUnit.Dimensionless),
                (CoreGrangerCausalityIndicator.ReverseFStatSeriesName, DslIndicatorUnit.Dimensionless),
                (CoreGrangerCausalityIndicator.DirectionalDiffSeriesName, DslIndicatorUnit.Dimensionless),
                (CoreGrangerCausalityIndicator.DccCorrelationSeriesName, DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.HoughTrendAngle] = MainOnlyMap(nameof(IndicatorType.HoughTrendAngle), DslIndicatorUnit.Degrees),
            [IndicatorType.HoughTrendStrength] = MainOnlyMap(nameof(IndicatorType.HoughTrendStrength), DslIndicatorUnit.Percent0To100),
            [IndicatorType.InformationRatio] = MainOnlyMap(nameof(IndicatorType.InformationRatio), DslIndicatorUnit.Ratio),
            [IndicatorType.JohansenCointegration] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (nameof(IndicatorType.JohansenCointegration), DslIndicatorUnit.Dimensionless),
                (CoreJohansenCointegrationIndicator.MaxEigenStatSeriesName, DslIndicatorUnit.Dimensionless),
                (CoreJohansenCointegrationIndicator.CriticalValue95SeriesName, DslIndicatorUnit.Dimensionless),
                (CoreJohansenCointegrationIndicator.CointegrationSpreadZScoreSeriesName, DslIndicatorUnit.Dimensionless),
            }),
            [IndicatorType.MansfieldRS] = MainOnlyMap(nameof(IndicatorType.MansfieldRS), DslIndicatorUnit.Percent),
            // MarketBreadth defaults to MetricMode.AdRatio (percentage %); other MetricMode settings select count, ratio, or cumulative volume.
            [IndicatorType.MarketBreadth] = MainOnlyMap(nameof(IndicatorType.MarketBreadth), DslIndicatorUnit.Percent),
            [IndicatorType.MarketStructureShift] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (nameof(CoreMarketStructureShiftIndicator.BOS_Lines), DslIndicatorUnit.PriceNative),
                (nameof(CoreMarketStructureShiftIndicator.CHoCH_Lines), DslIndicatorUnit.PriceNative),
            }),
            [IndicatorType.McClellanOscillator] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (nameof(IndicatorType.McClellanOscillator), DslIndicatorUnit.IndexPoints),
                (CoreMcClellanOscillatorIndicator.SummationIndexSeriesName, DslIndicatorUnit.IndexPoints),
                (CoreMcClellanOscillatorIndicator.AdLineSeriesName, DslIndicatorUnit.IndexPoints),
            }),
            [IndicatorType.PairRatio] = MainOnlyMap(nameof(IndicatorType.PairRatio), DslIndicatorUnit.Ratio),
            [IndicatorType.PairSpread] = MainOnlyMap(nameof(IndicatorType.PairSpread), DslIndicatorUnit.PriceNative),
            [IndicatorType.RankCorrelation] = MainOnlyMap(nameof(CoreRankCorrelationIndicator.RankCorrelation), DslIndicatorUnit.Ratio),
            [IndicatorType.Ratiocator] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (nameof(IndicatorType.Ratiocator), DslIndicatorUnit.Ratio),
                (CoreRatiocatorIndicator.SignalSeriesName, DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.RollingAlpha] = MainOnlyMap(nameof(IndicatorType.RollingAlpha), DslIndicatorUnit.Ratio),
            [IndicatorType.RollingBeta] = SingleSeriesMap(new (string, DslIndicatorUnit)[]
            {
                (nameof(IndicatorType.RollingBeta), DslIndicatorUnit.Ratio),
                (CoreRollingBetaIndicator.CorrelationSeriesName, DslIndicatorUnit.Ratio),
            }),
            [IndicatorType.RollingCovariance] = MainOnlyMap(nameof(IndicatorType.RollingCovariance), DslIndicatorUnit.Dimensionless),
            [IndicatorType.RollingRSquared] = MainOnlyMap(nameof(IndicatorType.RollingRSquared), DslIndicatorUnit.Ratio),
            [IndicatorType.TimeAtPrice] = MainOnlyMap(nameof(IndicatorType.TimeAtPrice), DslIndicatorUnit.PriceNative),
            [IndicatorType.TrackingError] = MainOnlyMap(nameof(IndicatorType.TrackingError), DslIndicatorUnit.Percent),
            [IndicatorType.TreynorRatio] = MainOnlyMap(nameof(IndicatorType.TreynorRatio), DslIndicatorUnit.Ratio),
            [IndicatorType.VolumeProfile] = MainOnlyMap(nameof(IndicatorType.VolumeProfile), DslIndicatorUnit.PriceNative),
            [IndicatorType.ZigZag] = MainOnlyMap(nameof(IndicatorType.ZigZag), DslIndicatorUnit.PriceNative),
        };

        foreach (IndicatorType boundaryType in Ohlcv.CoreBoundaryPatternIndicatorBase.OrderedTypes)
        {
            map[boundaryType] = BoundaryPatternSeriesUnits;
        }

        return map.ToFrozenDictionary();
    }

    /// <summary>Converts a <see cref="DslIndicatorUnit"/> member to its canonical lowercase MCP string token.</summary>
    public static string ToCanonicalToken(DslIndicatorUnit unit) => unit switch
    {
        DslIndicatorUnit.SameAsInput => "same_as_input",
        DslIndicatorUnit.Percent0To100 => "percent_0_100",
        DslIndicatorUnit.PriceNative => "price",
        DslIndicatorUnit.VolumeCount => "volume",
        DslIndicatorUnit.Percent => "percent",
        DslIndicatorUnit.PercentMinus100To0 => "percent_minus100_0",
        DslIndicatorUnit.IndexPoints => "index_points",
        DslIndicatorUnit.BooleanFlag => "boolean",
        DslIndicatorUnit.SignalFlag => "signal",
        DslIndicatorUnit.Ratio => "ratio",
        DslIndicatorUnit.PeriodCount => "bars",
        DslIndicatorUnit.Radians => "radians",
        DslIndicatorUnit.Degrees => "degrees",
        DslIndicatorUnit.Dimensionless => "dimensionless",
        DslIndicatorUnit.InverseTradedValue => "inverse_traded_value",
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, $"Unsupported {nameof(DslIndicatorUnit)} value."),
    };

    /// <summary>
    /// Returns the exact 1:1 map of display series name (matching <see cref="IndicatorOutputSeriesResolver.GetDisplayNames"/>)
    /// to canonical unit token for a registered indicator, or <see langword="null"/> when <paramref name="type"/> is unregistered.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? GetSeriesUnits(IndicatorType type, IIndicatorFactory? indicatorFactory = null)
    {
        IIndicatorFactory factory = indicatorFactory ?? IndicatorFactory.Default;
        if (!factory.IsRegistered(type))
        {
            return null;
        }

        IReadOnlyList<string> displayNames = IndicatorOutputSeriesResolver.GetDisplayNames(type, factory);
        var result = new Dictionary<string, string>(displayNames.Count, StringComparer.Ordinal);
        foreach (string seriesName in displayNames)
        {
            DslIndicatorUnit unit = ResolveSeriesUnit(type, seriesName, factory);
            result[seriesName] = ToCanonicalToken(unit);
        }

        return result;
    }

    /// <summary>
    /// Derives the indicator-level canonical unit string from a non-empty <paramref name="seriesUnits"/> dictionary:
    /// the single shared unit token when all series share one unit, or <see cref="MixedUnitToken"/> when two or more distinct units appear.
    /// </summary>
    public static string? GetIndicatorUnit(IReadOnlyDictionary<string, string>? seriesUnits)
    {
        if (seriesUnits is null || seriesUnits.Count == 0)
        {
            return null;
        }

        string? first = null;
        foreach (string token in seriesUnits.Values)
        {
            if (first is null)
            {
                first = token;
            }
            else if (!string.Equals(first, token, StringComparison.Ordinal))
            {
                return MixedUnitToken;
            }
        }

        return first;
    }

    /// <summary>
    /// Classifies how one indicator output series must be scaled in a normalized multi-symbol comparison chart
    /// using <see cref="DslIndicatorUnit"/>, overlay placement, and upstream chain input provenance.
    /// </summary>
    public static ComparisonIndicatorTransformKind ClassifyForComparison(
        IndicatorType type,
        string seriesName,
        bool isOverlay,
        ComparisonIndicatorTransformKind? upstreamInputKind = null,
        IIndicatorFactory? indicatorFactory = null)
    {
        IIndicatorFactory factory = indicatorFactory ?? IndicatorFactory.Default;
        if (!factory.IsRegistered(type))
        {
            return ComparisonIndicatorTransformKind.Unknown;
        }

        DslIndicatorUnit unit;
        try
        {
            unit = ResolveSeriesUnit(type, seriesName, factory);
        }
        catch (InvalidOperationException)
        {
            return ComparisonIndicatorTransformKind.Unknown;
        }

        if (type == IndicatorType.LiquidityMap && unit == DslIndicatorUnit.PriceNative)
            return ComparisonIndicatorTransformKind.PriceLevel;

        // The two Haar outputs have the same physical unit but different rebasing rules.
        if (type == IndicatorType.CausalHaar && unit == DslIndicatorUnit.PriceNative)
            return string.Equals(seriesName, nameof(Ohlcv.CoreCausalHaarIndicator.Detail), StringComparison.OrdinalIgnoreCase)
                ? ComparisonIndicatorTransformKind.PriceDifference : ComparisonIndicatorTransformKind.PriceLevel;

        return unit switch
        {
            DslIndicatorUnit.SameAsInput => upstreamInputKind switch
            {
                null or ComparisonIndicatorTransformKind.PriceLevel => isOverlay
                    ? ComparisonIndicatorTransformKind.PriceLevel
                    : ComparisonIndicatorTransformKind.PriceDifference,
                ComparisonIndicatorTransformKind.PriceDifference => ComparisonIndicatorTransformKind.PriceDifference,
                ComparisonIndicatorTransformKind.Invariant => ComparisonIndicatorTransformKind.Invariant,
                _ => ComparisonIndicatorTransformKind.Unknown,
            },
            DslIndicatorUnit.PriceNative => isOverlay
                ? ComparisonIndicatorTransformKind.PriceLevel
                : ComparisonIndicatorTransformKind.PriceDifference,
            DslIndicatorUnit.Ratio
                or DslIndicatorUnit.Percent
                or DslIndicatorUnit.Percent0To100
                or DslIndicatorUnit.PercentMinus100To0
                or DslIndicatorUnit.VolumeCount
                or DslIndicatorUnit.IndexPoints
                or DslIndicatorUnit.PeriodCount
                or DslIndicatorUnit.Radians
                or DslIndicatorUnit.Degrees
                or DslIndicatorUnit.Dimensionless
                or DslIndicatorUnit.BooleanFlag
                or DslIndicatorUnit.SignalFlag => ComparisonIndicatorTransformKind.Invariant,
            DslIndicatorUnit.InverseTradedValue => ComparisonIndicatorTransformKind.Unknown,
            _ => ComparisonIndicatorTransformKind.Unknown,
        };
    }

    private static DslIndicatorUnit ResolveSeriesUnit(IndicatorType type, string seriesName, IIndicatorFactory factory)
    {
        if (DisplaySeriesUnitOverrides.TryGetValue((type, seriesName), out DslIndicatorUnit over))
        {
            return over;
        }

        if (NonDslSeriesUnits.TryGetValue(type, out FrozenDictionary<string, DslIndicatorUnit>? nonDslMap))
        {
            if (nonDslMap.TryGetValue(seriesName, out DslIndicatorUnit mapped))
            {
                return mapped;
            }

            string normalizedNonDsl = IndicatorOutputSeriesResolver.Normalize(type, seriesName, null, factory);
            if (nonDslMap.TryGetValue(normalizedNonDsl, out DslIndicatorUnit normalizedMapped))
            {
                return normalizedMapped;
            }

            throw new InvalidOperationException($"Indicator {type} display series '{seriesName}' is missing from {nameof(NonDslSeriesUnits)}.");
        }

        if (!DslBindingByType.TryGetValue(type, out DslIndicatorBinding? binding))
        {
            throw new InvalidOperationException($"Registered indicator {type} is missing from both {nameof(DslIndicatorBindingCatalog)} and {nameof(NonDslSeriesUnits)}.");
        }

        foreach (DslIndicatorOutput output in binding.Outputs)
        {
            if (string.Equals(output.SeriesName, seriesName, StringComparison.OrdinalIgnoreCase))
            {
                return output.Unit;
            }
        }

        string normalized = IndicatorOutputSeriesResolver.Normalize(type, seriesName, null, factory);
        foreach (DslIndicatorOutput output in binding.Outputs)
        {
            if (string.Equals(output.SeriesName, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return output.Unit;
            }
        }

        throw new InvalidOperationException($"Indicator {type} display series '{seriesName}' (normalized '{normalized}') could not be mapped to a {nameof(DslIndicatorUnit)}.");
    }

    private static FrozenDictionary<string, DslIndicatorUnit> MainOnlyMap(string seriesName, DslIndicatorUnit unit)
        => new Dictionary<string, DslIndicatorUnit>(StringComparer.OrdinalIgnoreCase) { [seriesName] = unit }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static FrozenDictionary<string, DslIndicatorUnit> SingleSeriesMap((string Series, DslIndicatorUnit Unit)[] items)
        => items.ToFrozenDictionary(static x => x.Series, static x => x.Unit, StringComparer.OrdinalIgnoreCase);
}
