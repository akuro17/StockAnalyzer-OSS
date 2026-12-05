using System.Collections.Frozen;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Advanced;
using StockAnalyzer.Core.Models.Indicators.Chart;
using StockAnalyzer.Core.Models.Indicators.Mathematical;
using StockAnalyzer.Core.Models.Indicators.MovingAverages;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Formations;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Harmonics;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Rules;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Smc;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Structure;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Waves;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Indicators.Volatility;
using StockAnalyzer.Core.Models.Indicators.Volume;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// The rows of the DSL indicator bridge (data only) and their lookups. A row is admitted only when the contract tests prove it causal,
/// timestamp independent and identical to a direct engine call. This type must not read <see cref="ExpressionCalculator.Functions"/>:
/// that list is built from <see cref="FunctionInfos"/> (static-initialisation order).
/// </summary>
internal static class DslIndicatorBindingCatalog
{
    private static readonly DslIndicatorInputRole[] SeriesInput = { DslIndicatorInputRole.Series };

    private static readonly DslIndicatorInputRole[] HighLowCloseInput =
    {
        DslIndicatorInputRole.High,
        DslIndicatorInputRole.Low,
        DslIndicatorInputRole.Close,
    };

    private static readonly DslIndicatorInputRole[] VolumeInput =
    {
        DslIndicatorInputRole.Volume,
    };

    private static readonly DslIndicatorInputRole[] SeriesVolumeInput =
    {
        DslIndicatorInputRole.Series,
        DslIndicatorInputRole.Volume,
    };

    private static readonly DslIndicatorInputRole[] HighLowCloseVolumeInput =
    {
        DslIndicatorInputRole.High,
        DslIndicatorInputRole.Low,
        DslIndicatorInputRole.Close,
        DslIndicatorInputRole.Volume,
    };

    private static readonly DslIndicatorInputRole[] OpenHighLowCloseInput =
    {
        DslIndicatorInputRole.Open,
        DslIndicatorInputRole.High,
        DslIndicatorInputRole.Low,
        DslIndicatorInputRole.Close,
    };

    private static readonly DslIndicatorInputRole[] OpenHighLowCloseVolumeInput =
    {
        DslIndicatorInputRole.Open,
        DslIndicatorInputRole.High,
        DslIndicatorInputRole.Low,
        DslIndicatorInputRole.Close,
        DslIndicatorInputRole.Volume,
    };

    private const decimal ConfidenceLevelMaxOverride = 0.999m;

    private static readonly DslIndicatorParameter[] PeriodIntParameters =
    {
        new(nameof(CoreSmaParameter.Period), DslIndicatorParameterKind.Int),
    };

    private static readonly DslIndicatorParameter[] BollingerParameters =
    {
        new(nameof(CoreBollingerBandsParameter.Period), DslIndicatorParameterKind.Int),
        new(nameof(CoreBollingerBandsParameter.StdDevMultiplier), DslIndicatorParameterKind.Decimal),
    };

    private static readonly DslIndicatorParameter[] PpoParameters =
    {
        new(nameof(CorePpoParameter.FastPeriod), DslIndicatorParameterKind.Int),
        new(nameof(CorePpoParameter.SlowPeriod), DslIndicatorParameterKind.Int),
    };

    private static readonly DslIndicatorParameter[] VarConfidenceParameters =
    {
        new(nameof(CoreCVarParameter.Period), DslIndicatorParameterKind.Int),
        new(nameof(CoreCVarParameter.ConfidenceLevel), DslIndicatorParameterKind.Double, MaxOverride: ConfidenceLevelMaxOverride),
    };

    private static readonly DslIndicatorParameter[] GranvilleSignalParameters =
    {
        new(nameof(CoreGranvilleSignalParameter.MaPeriod), DslIndicatorParameterKind.Int),
        new(nameof(CoreGranvilleSignalParameter.SlopePeriod), DslIndicatorParameterKind.Int),
    };

    private static readonly DslIndicatorParameter[] StructureShiftParameters =
    {
        new(nameof(CoreStructureShiftParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
        new(nameof(CoreStructureShiftParameter.MinSwingAtrMultiplier), DslIndicatorParameterKind.Decimal),
    };

    private static readonly DslIndicatorParameter[] StructureTrendParameters =
    {
        new(nameof(CoreStructureTrendParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
        new(nameof(CoreStructureTrendParameter.MinSwingAtrMultiplier), DslIndicatorParameterKind.Decimal),
        new(nameof(CoreStructureTrendParameter.MinStepUpPercent), DslIndicatorParameterKind.Decimal),
    };

    private static readonly DslIndicatorParameter[] HarmonicPatternParameters =
    {
        new(nameof(CoreHarmonicPatternParameter.MinLegSwingPercent), DslIndicatorParameterKind.Decimal),
        new(nameof(CoreHarmonicPatternParameter.MinLegAtrMultiplier), DslIndicatorParameterKind.Decimal),
    };

    private static readonly DslIndicatorOutput[] MainSameAsInput =
    {
        new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
    };

    private static readonly DslIndicatorOutput[] MainBooleanFlag =
    {
        new(IndicatorResult.MainSeriesName, DslIndicatorUnit.BooleanFlag),
    };

    /// <summary>Wave-1 indicator-bridge rows frozen at ExpressionCalculator.Functions[785..793].</summary>
    private static readonly DslIndicatorBinding[] Wave1Rows =
    {
        new(
            "sma",
            IndicatorType.SMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "ema",
            IndicatorType.EMA,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreEmaParameter.Period), DslIndicatorParameterKind.Int) },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "rsi",
            IndicatorType.RSI,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreRsiParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Light),
        new(
            "macd",
            IndicatorType.MACD,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreMacdParameter.ShortPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreMacdParameter.LongPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreMacdParameter.SignalPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(CoreMacdIndicator.MacdSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreMacdIndicator.SignalSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreMacdIndicator.HistogramSeriesName, DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Light)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 0, GreaterIndex: 1),
        },
        new(
            "bb",
            IndicatorType.BB,
            SeriesInput,
            BollingerParameters,
            new DslIndicatorOutput[]
            {
                new(CoreBollingerBandsIndicator.MiddleSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreBollingerBandsIndicator.UpperSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreBollingerBandsIndicator.LowerSeriesName, DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Medium),
        new(
            "atr",
            IndicatorType.ATR,
            HighLowCloseInput,
            new DslIndicatorParameter[] { new(nameof(CoreAtrParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light),
        new(
            "adx",
            IndicatorType.ADX,
            HighLowCloseInput,
            new DslIndicatorParameter[] { new(nameof(CoreAdxParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100),
                new(nameof(CoreAdxIndicator.PlusDI), DslIndicatorUnit.Percent0To100),
                new(nameof(CoreAdxIndicator.MinusDI), DslIndicatorUnit.Percent0To100),
            },
            DslIndicatorCostClass.Light),
        new(
            "stoch",
            IndicatorType.Stoch,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreStochasticParameter.KPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreStochasticParameter.DPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreStochasticParameter.Smooth), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100),
                new(CoreStochasticIndicator.SlowDSeriesName, DslIndicatorUnit.Percent0To100),
            },
            DslIndicatorCostClass.Medium),
        new(
            "obv",
            IndicatorType.OBV,
            SeriesVolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.VolumeCount) },
            DslIndicatorCostClass.Light),
    };

    /// <summary>Wave-2 indicator-bridge rows pinned after mat_cov_cols/mat_corr_cols at ExpressionCalculator.Functions[796..803].</summary>
    private static readonly DslIndicatorBinding[] Wave2Rows =
    {
        new(
            "wma",
            IndicatorType.WMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "dema",
            IndicatorType.DEMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "tema",
            IndicatorType.TEMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "roc",
            IndicatorType.ROC,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreRocParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Light),
        new(
            "mom",
            IndicatorType.Momentum,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "cci",
            IndicatorType.CCI,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "willr",
            IndicatorType.WilliamsR,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PercentMinus100To0) },
            DslIndicatorCostClass.Medium),
        new(
            "natr",
            IndicatorType.NATR,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Light),
    };

    /// <summary>Wave 3 Sub-Batch W3-1: Simple Series MA Pt1 (11 pure-decimal / window-average single-series MAs).</summary>
    private static readonly DslIndicatorBinding[] Wave3_1Rows =
    {
        new(
            "dma",
            IndicatorType.Dma,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreDmaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreDmaParameter.Displacement), DslIndicatorParameterKind.Int, MinOverride: 0m),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "gma",
            IndicatorType.GMA,
            SeriesInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new("EMA5", DslIndicatorUnit.SameAsInput),
                new("EMA8", DslIndicatorUnit.SameAsInput),
                new("EMA10", DslIndicatorUnit.SameAsInput),
                new("EMA12", DslIndicatorUnit.SameAsInput),
                new("EMA15", DslIndicatorUnit.SameAsInput),
                new("EMA30", DslIndicatorUnit.SameAsInput),
                new("EMA35", DslIndicatorUnit.SameAsInput),
                new("EMA40", DslIndicatorUnit.SameAsInput),
                new("EMA45", DslIndicatorUnit.SameAsInput),
                new("EMA50", DslIndicatorUnit.SameAsInput),
                new("EMA60", DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Medium),
        new(
            "geometric_ma",
            IndicatorType.GeometricMA,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreGeometricMaParameter.Period), DslIndicatorParameterKind.Int) },
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "harmonic_ma",
            IndicatorType.HarmonicMA,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreHarmonicMaParameter.Period), DslIndicatorParameterKind.Int) },
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "kama",
            IndicatorType.KAMA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKamaParameter.Period), DslIndicatorParameterKind.Int, MinOverride: 2m),
                new(nameof(CoreKamaParameter.Fast), DslIndicatorParameterKind.Int),
                new(nameof(CoreKamaParameter.Slow), DslIndicatorParameterKind.Int),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "kalman_filter",
            IndicatorType.KalmanFilter,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKalmanFilterParameter.Q), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreKalmanFilterParameter.R), DslIndicatorParameterKind.Decimal),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "lrma",
            IndicatorType.LRMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "lsma",
            IndicatorType.LSMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "mcginley_dynamic",
            IndicatorType.McGinleyDynamic,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreMcGinleyDynamicParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreMcGinleyDynamicParameter.Constant), DslIndicatorParameterKind.Decimal),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "smma",
            IndicatorType.SMMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "t3",
            IndicatorType.T3,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreT3Parameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreT3Parameter.VolumeFactor), DslIndicatorParameterKind.Decimal),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
    };

    /// <summary>Wave 3 Sub-Batch W3-2: Simple Series MA Pt2 &amp; Price/Extreme (11 single-series indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave3_2Rows =
    {
        new(
            "tma",
            IndicatorType.TMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "trimmed_ma",
            IndicatorType.TrimmedMA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreTrimmedMaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreTrimmedMaParameter.Alpha), DslIndicatorParameterKind.Decimal),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "vidya",
            IndicatorType.VIDYA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreVidyaParameter.SmoothPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreVidyaParameter.CmoPeriod), DslIndicatorParameterKind.Int),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "wilder_smoothing",
            IndicatorType.WilderSmoothing,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "zlema",
            IndicatorType.ZLEMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "mtf_lagged_ema",
            IndicatorType.MtfLaggedEma,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreMtfLaggedEmaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreMtfLaggedEmaParameter.TimeFrameMultiplier), DslIndicatorParameterKind.Int),
                new(nameof(CoreMtfLaggedEmaParameter.Lag), DslIndicatorParameterKind.Int),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "highest",
            IndicatorType.Highest,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "lowest",
            IndicatorType.Lowest,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "price",
            IndicatorType.Price,
            SeriesInput,
            Array.Empty<DslIndicatorParameter>(),
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "linear_regression",
            IndicatorType.LinearRegression,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "regression_slope",
            IndicatorType.RegressionSlope,
            SeriesInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 3 Sub-Batch W3-3: Simple Series Oscillators Pt1 (11 single-series indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave3_3Rows =
    {
        new(
            "cmo",
            IndicatorType.CMO,
            SeriesInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
        new(
            "connors_rsi",
            IndicatorType.ConnorsRsi,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreConnorsRsiParameter.RsiPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreConnorsRsiParameter.StreakPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreConnorsRsiParameter.PercentRankPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Medium),
        new(
            "coppock_curve",
            IndicatorType.CoppockCurve,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreCoppockCurveParameter.LongRocPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreCoppockCurveParameter.ShortRocPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreCoppockCurveParameter.WmaPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "dpo",
            IndicatorType.DPO,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "efficiency_ratio",
            IndicatorType.EfficiencyRatio,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreEfficiencyRatioParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "fdi",
            IndicatorType.FDI,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreFDIParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreFDIParameter.SmoothingPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "ppo",
            IndicatorType.PPO,
            SeriesInput,
            PpoParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Light),
        new(
            "price_oscillator",
            IndicatorType.PriceOscillator,
            SeriesInput,
            PpoParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Light),
        new(
            "psychological_line",
            IndicatorType.PsychologicalLine,
            SeriesInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Medium),
        new(
            "rci",
            IndicatorType.RCI,
            SeriesInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
        new(
            "schaff_trend_cycle",
            IndicatorType.SchaffTrendCycle,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSchaffTrendCycleParameter.CyclePeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreSchaffTrendCycleParameter.ShortPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreSchaffTrendCycleParameter.LongPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreSchaffTrendCycleParameter.SmoothPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Medium)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 1, GreaterIndex: 2),
        },
    };

    /// <summary>Wave 3 Sub-Batch W3-4: Complex Series Math &amp; MultiOut Oscillators (9 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave3_4Rows =
    {
        new(
            "envelope",
            IndicatorType.Envelope,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreEnvelopeParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreEnvelopeParameter.Deviation), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new("Upper", DslIndicatorUnit.SameAsInput),
                new("Lower", DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Light),
        new(
            "moving_average_cross",
            IndicatorType.MovingAverageCross,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreMovingAverageCrossParameter.ShortPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreMovingAverageCrossParameter.LongPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreMovingAverageCrossIndicator.ShortMA), DslIndicatorUnit.SameAsInput),
                new(nameof(CoreMovingAverageCrossIndicator.LongMA), DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Light),
        new(
            "elder_impulse",
            IndicatorType.ElderImpulse,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreElderImpulseParameter.EmaPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreElderImpulseParameter.MacdFastPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreElderImpulseParameter.MacdSlowPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreElderImpulseParameter.MacdSignalPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SignalFlag) },
            DslIndicatorCostClass.Light),
        new(
            "trix",
            IndicatorType.TRIX,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreTrixParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Light),
        new(
            "variance",
            IndicatorType.Variance,
            SeriesInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "tsi",
            IndicatorType.TSI,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreTsiParameter.LongPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreTsiParameter.ShortPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreTsiParameter.SignalPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreTsiIndicator.Signal), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreTsiIndicator.Histogram), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Light),
        new(
            "stoch_rsi",
            IndicatorType.StochRSI,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreStochRsiParameter.RsiPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreStochRsiParameter.StochPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreStochRsiParameter.KPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreStochRsiParameter.DPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100),
                new(nameof(CoreStochRsiIndicator.PercentD), DslIndicatorUnit.Percent0To100),
            },
            DslIndicatorCostClass.Medium),
        new(
            "band_width",
            IndicatorType.BandWidth,
            SeriesInput,
            BollingerParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
        new(
            "bollinger_bands_ratio",
            IndicatorType.BollingerBandsRatio,
            SeriesInput,
            BollingerParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 3 Sub-Batch W3-5: Double-Kernel Volatility, MAs &amp; Moments (9 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave3_5Rows =
    {
        new(
            "bipower_variation",
            IndicatorType.BipowerVariation,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreBipowerVariationParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreBipowerVariationIndicator.TotalVolatilitySeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreBipowerVariationIndicator.JumpComponentHistogramSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreBipowerVariationIndicator.JumpRatioSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "biweight_ma",
            IndicatorType.BiweightMA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreBiweightMaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreBiweightMaParameter.TuningC), DslIndicatorParameterKind.Decimal),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Heavy),
        new(
            "historical_volatility",
            IndicatorType.HistoricalVolatility,
            SeriesInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
        new(
            "huber_ma",
            IndicatorType.HuberMA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreHuberMaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreHuberMaParameter.TuningK), DslIndicatorParameterKind.Decimal),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Heavy),
        new(
            "ulcer_index",
            IndicatorType.UlcerIndex,
            SeriesInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
        new(
            "vama",
            IndicatorType.VAMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "variance_ratio",
            IndicatorType.VarianceRatio,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreVarianceRatioParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreVarianceRatioParameter.AggregationHorizon), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreVarianceRatioIndicator.RandomWalkLineSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreVarianceRatioIndicator.ZStarStatisticSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreVarianceRatioIndicator.PValueSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "winsorized_ma",
            IndicatorType.WinsorizedMA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreWinsorizedMaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreWinsorizedMaParameter.Alpha), DslIndicatorParameterKind.Decimal),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "zscore",
            IndicatorType.ZScore,
            SeriesInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 3 Sub-Batch W3-6: Complex Adaptive/Polar &amp; HMA (5 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave3_6Rows =
    {
        new(
            "hma",
            IndicatorType.HMA,
            SeriesInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "mesa",
            IndicatorType.MESA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreMesaParameter.FastLimit), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreMesaParameter.SlowLimit), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new(nameof(CoreMesaIndicator.Fama), DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Heavy)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 1, GreaterIndex: 0, AllowEqual: true),
        },
        new(
            "polar_cycle_angular_frequency",
            IndicatorType.PolarCycleAngularFrequency,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CorePolarCycleAngularFrequencyParameter.DefaultPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePolarCycleAngularFrequencyParameter.MinPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePolarCycleAngularFrequencyParameter.MaxPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePolarCycleAngularFrequencyParameter.SmoothBeta), DslIndicatorParameterKind.Decimal),
                new(nameof(CorePolarCycleAngularFrequencyParameter.DeltaLimit), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CorePolarCycleAngularFrequencyIndicator.PhaseAngularVelocity), DslIndicatorUnit.IndexPoints),
                new(nameof(CorePolarCycleAngularFrequencyIndicator.PhaseFrequencyError), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 1, GreaterIndex: 2),
        },
        new(
            "polar_phase",
            IndicatorType.PolarPhase,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CorePolarPhaseParameter.DefaultPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePolarPhaseParameter.MinPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePolarPhaseParameter.MaxPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePolarPhaseParameter.SmoothBeta), DslIndicatorParameterKind.Decimal),
                new(nameof(CorePolarPhaseParameter.DeltaLimit), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CorePolarPhaseIndicator.NormalizedInPhase), DslIndicatorUnit.IndexPoints),
                new(nameof(CorePolarPhaseIndicator.NormalizedQuadrature), DslIndicatorUnit.IndexPoints),
                new(nameof(CorePolarPhaseIndicator.PhaseStability), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 1, GreaterIndex: 2),
        },
        new(
            "rvi_volatility",
            IndicatorType.RviVolatility,
            SeriesInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 4 Sub-Batch W4-1: Volume &amp; Close+Volume Pure Decimal (10 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave4_1Rows =
    {
        new(
            "volume",
            IndicatorType.Volume,
            VolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.VolumeCount) },
            DslIndicatorCostClass.Light),
        new(
            "volume_ma",
            IndicatorType.VolumeMA,
            VolumeInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.VolumeCount) },
            DslIndicatorCostClass.Light),
        new(
            "volume_roc",
            IndicatorType.VolumeROC,
            VolumeInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Light),
        new(
            "pvt",
            IndicatorType.PVT,
            SeriesVolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "vpt",
            IndicatorType.VPT,
            SeriesVolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "vwma",
            IndicatorType.VWMA,
            SeriesVolumeInput,
            PeriodIntParameters,
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "force_index",
            IndicatorType.ForceIndex,
            SeriesVolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "elder_force_index",
            IndicatorType.ElderForceIndex,
            SeriesVolumeInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "negative_volume_index",
            IndicatorType.NegativeVolumeIndex,
            SeriesVolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "pvi",
            IndicatorType.PVI,
            SeriesVolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
    };

    /// <summary>Wave 4 Sub-Batch W4-2: HLCV Money Flow &amp; Illiquidity (9 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave4_2Rows =
    {
        new(
            "adl",
            IndicatorType.ADL,
            HighLowCloseVolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "cmf",
            IndicatorType.CMF,
            HighLowCloseVolumeInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "eom",
            IndicatorType.EOM,
            HighLowCloseVolumeInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "mfi",
            IndicatorType.MFI,
            HighLowCloseVolumeInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Medium),
        new(
            "chaikin_oscillator",
            IndicatorType.ChaikinOscillator,
            HighLowCloseVolumeInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreChaikinOscillatorParameter.FastPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreChaikinOscillatorParameter.SlowPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "kvo",
            IndicatorType.KVO,
            HighLowCloseVolumeInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKvoParameter.FastPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreKvoParameter.SlowPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreKvoIndicator.Signal), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreKvoIndicator.Histogram), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Light),
        new(
            "rolling_vwap",
            IndicatorType.RollingVWAP,
            HighLowCloseVolumeInput,
            new DslIndicatorParameter[] { new(nameof(CoreRollingVwapParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light)
        {
            PriceSourceMode = DslIndicatorPriceSourceMode.PreserveEngineDefault,
        },
        new(
            "amihud_illiquidity",
            IndicatorType.AmihudIlliquidity,
            SeriesVolumeInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "kyles_lambda",
            IndicatorType.KylesLambda,
            SeriesVolumeInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 4 Sub-Batch W4-3: HLC Simple Range &amp; Volatility (10 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave4_3Rows =
    {
        new(
            "chaikin_volatility",
            IndicatorType.ChaikinVolatility,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreChaikinVolatilityParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreChaikinVolatilityParameter.RocPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Light),
        new(
            "choppiness_index",
            IndicatorType.ChoppinessIndex,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Medium),
        new(
            "de_marker",
            IndicatorType.DeMarker,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "fisher_transform",
            IndicatorType.FisherTransform,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreFisherTransformIndicator.Signal), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "mass_index",
            IndicatorType.MassIndex,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreMassIndexParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreMassIndexParameter.EmaPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "true_high",
            IndicatorType.TrueHigh,
            HighLowCloseInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light),
        new(
            "true_low",
            IndicatorType.TrueLow,
            HighLowCloseInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light),
        new(
            "true_range",
            IndicatorType.TrueRange,
            HighLowCloseInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light),
        new(
            "ultimate_oscillator",
            IndicatorType.UltimateOscillator,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreUltimateOscillatorParameter.Period1), DslIndicatorParameterKind.Int),
                new(nameof(CoreUltimateOscillatorParameter.Period2), DslIndicatorParameterKind.Int),
                new(nameof(CoreUltimateOscillatorParameter.Period3), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Medium),
        new(
            "williams_vix_fix",
            IndicatorType.WilliamsVixFix,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 4 Sub-Batch W4-4: HLC Trend &amp; Momentum Signals (10 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave4_4Rows =
    {
        new(
            "adxr",
            IndicatorType.ADXR,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreAdxrParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreAdxrParameter.AdxrPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Light),
        new(
            "acceleration_oscillator",
            IndicatorType.AccelerationOscillator,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreAcceleratorOscillatorParameter.FastPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreAcceleratorOscillatorParameter.SlowPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreAcceleratorOscillatorParameter.SmoothPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "awesome_oscillator",
            IndicatorType.AwesomeOscillator,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreAwesomeOscillatorParameter.FastPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreAwesomeOscillatorParameter.SlowPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "darvas_box_signal",
            IndicatorType.DarvasBoxSignal,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreDarvasBoxSignalParameter.HighPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreDarvasBoxSignalParameter.ConfirmationPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SignalFlag) },
            DslIndicatorCostClass.Medium),
        new(
            "expected_move",
            IndicatorType.ExpectedMove,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreExpectedMoveParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreExpectedMoveParameter.Multiplier), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light),
        new(
            "frama",
            IndicatorType.FRAMA,
            HighLowCloseInput,
            new DslIndicatorParameter[] { new(nameof(CoreFRAMAParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Medium),
        new(
            "polar_amplitude_ratio",
            IndicatorType.PolarAmplitudeRatio,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CorePolarAmplitudeRatioParameter.AtrPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePolarAmplitudeRatioParameter.DefaultPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePolarAmplitudeRatioParameter.MinPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePolarAmplitudeRatioParameter.MaxPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 2, GreaterIndex: 3),
        },
        new(
            "smi",
            IndicatorType.SMI,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSmiParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreSmiParameter.Smooth1), DslIndicatorParameterKind.Int),
                new(nameof(CoreSmiParameter.Smooth2), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreSmiIndicator.SignalLine), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "super_trend",
            IndicatorType.SuperTrend,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSuperTrendParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreSuperTrendParameter.Multiplier), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light),
        new(
            "vortex_signal",
            IndicatorType.VortexSignal,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SignalFlag) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 4 Sub-Batch W4-5: HLC Multi-Output Channels Pt1 (6 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave4_5Rows =
    {
        new(
            "aroon",
            IndicatorType.Aroon,
            HighLowCloseInput,
            new DslIndicatorParameter[] { new(nameof(CoreAroonParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreAroonIndicator.AroonUp), DslIndicatorUnit.Percent0To100),
                new(nameof(CoreAroonIndicator.AroonDown), DslIndicatorUnit.Percent0To100),
            },
            DslIndicatorCostClass.Medium),
        new(
            "chandelier_exit",
            IndicatorType.ChandelierExit,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreChandelierExitParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreChandelierExitParameter.Multiplier), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(nameof(CoreChandelierExitIndicator.ShortStop), DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Medium),
        new(
            "dmi",
            IndicatorType.DMI,
            HighLowCloseInput,
            new DslIndicatorParameter[] { new(nameof(CoreDmiParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100),
                new(nameof(CoreDmiIndicator.PlusDI), DslIndicatorUnit.Percent0To100),
                new(nameof(CoreDmiIndicator.MinusDI), DslIndicatorUnit.Percent0To100),
            },
            DslIndicatorCostClass.Light),
        new(
            "donchian",
            IndicatorType.Donchian,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(nameof(CoreDonchianChannelIndicator.UpperBand), DslIndicatorUnit.PriceNative),
                new(nameof(CoreDonchianChannelIndicator.LowerBand), DslIndicatorUnit.PriceNative),
                new(nameof(CoreDonchianChannelIndicator.Position), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "elder_ray",
            IndicatorType.ElderRay,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(nameof(CoreElderRayIndicator.BullPower), DslIndicatorUnit.PriceNative),
                new(nameof(CoreElderRayIndicator.BearPower), DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Light),
        new(
            "vortex",
            IndicatorType.Vortex,
            HighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreVortexIndicator.VIPlus), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreVortexIndicator.VIMinus), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 4 Sub-Batch W4-6: HLC Multi-Output Channels &amp; Q-B4 PSAR (6 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave4_6Rows =
    {
        new(
            "ichimoku",
            IndicatorType.Ichimoku,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreIchimokuParameter.TenkanSample), DslIndicatorParameterKind.Int),
                new(nameof(CoreIchimokuParameter.KijunSample), DslIndicatorParameterKind.Int),
                new(nameof(CoreIchimokuParameter.SenkouBSample), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(CoreIchimokuIndicator.KijunSenSeriesName, DslIndicatorUnit.PriceNative),
                new(CoreIchimokuIndicator.SenkouSpanASeriesName, DslIndicatorUnit.PriceNative),
                new(CoreIchimokuIndicator.SenkouSpanBSeriesName, DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Medium)
        {
            AllowProjectedFutureTail = true,
        },
        new(
            "keltner",
            IndicatorType.Keltner,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKeltnerParameter.EmaPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreKeltnerParameter.AtrPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreKeltnerParameter.Multiplier), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(nameof(CoreKeltnerChannelIndicator.UpperBand), DslIndicatorUnit.PriceNative),
                new(nameof(CoreKeltnerChannelIndicator.LowerBand), DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Light),
        new(
            "murrey_math",
            IndicatorType.MurreyMath,
            HighLowCloseInput,
            new DslIndicatorParameter[] { new(nameof(CoreMurreyMathParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(nameof(CoreMurreyMathIndicator.Level0_8), DslIndicatorUnit.PriceNative),
                new(nameof(CoreMurreyMathIndicator.Level1_8), DslIndicatorUnit.PriceNative),
                new(nameof(CoreMurreyMathIndicator.Level2_8), DslIndicatorUnit.PriceNative),
                new(nameof(CoreMurreyMathIndicator.Level3_8), DslIndicatorUnit.PriceNative),
                new(nameof(CoreMurreyMathIndicator.Level4_8), DslIndicatorUnit.PriceNative),
                new(nameof(CoreMurreyMathIndicator.Level5_8), DslIndicatorUnit.PriceNative),
                new(nameof(CoreMurreyMathIndicator.Level6_8), DslIndicatorUnit.PriceNative),
                new(nameof(CoreMurreyMathIndicator.Level7_8), DslIndicatorUnit.PriceNative),
                new(nameof(CoreMurreyMathIndicator.Level8_8), DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Medium),
        new(
            "parabolic_sar",
            IndicatorType.ParabolicSAR,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreParabolicSarParameter.AccelerationStart), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreParabolicSarParameter.AccelerationStep), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreParabolicSarParameter.AccelerationMax), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new("IsUpTrend", DslIndicatorUnit.BooleanFlag),
            },
            DslIndicatorCostClass.Light)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 0, GreaterIndex: 2, AllowEqual: true),
        },
        new(
            "prime_number_bands",
            IndicatorType.PrimeNumberBands,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CorePrimeNumberBandsParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CorePrimeNumberBandsParameter.ScaleMultiplier), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(CorePrimeNumberBandsIndicator.MiddleSeriesName, DslIndicatorUnit.PriceNative),
                new(CorePrimeNumberBandsIndicator.UpperSeriesName, DslIndicatorUnit.PriceNative),
                new(CorePrimeNumberBandsIndicator.LowerSeriesName, DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Medium),
        new(
            "prime_number_oscillator",
            IndicatorType.PrimeNumberOscillator,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CorePrimeNumberOscillatorParameter.ScaleMultiplier), DslIndicatorParameterKind.Decimal),
                new(nameof(CorePrimeNumberOscillatorParameter.ConsecutiveExtremaPeriods), DslIndicatorParameterKind.Int),
                new(nameof(CorePrimeNumberOscillatorParameter.LookbackPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CorePrimeNumberOscillatorParameter.Tolerance), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 5 Sub-Batch W5-1: OHLC Body &amp; Range Volatility (6 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave5_1Rows =
    {
        new(
            "bop",
            IndicatorType.BOP,
            OpenHighLowCloseInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Light),
        new(
            "qstick",
            IndicatorType.QStick,
            OpenHighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Medium),
        new(
            "rvi",
            IndicatorType.RVI,
            OpenHighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreRviIndicator.SignalLine), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "garman_klass_volatility",
            IndicatorType.GarmanKlassVolatility,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreGarmanKlassVolatilityParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreGarmanKlassVolatilityParameter.Annualize), DslIndicatorParameterKind.Bool),
                new(nameof(CoreGarmanKlassVolatilityParameter.PeriodsPerYear), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "rogers_satchell_volatility",
            IndicatorType.RogersSatchellVolatility,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreRogersSatchellVolatilityParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreRogersSatchellVolatilityParameter.Annualize), DslIndicatorParameterKind.Bool),
                new(nameof(CoreRogersSatchellVolatilityParameter.PeriodsPerYear), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
        new(
            "yang_zhang_volatility",
            IndicatorType.YangZhangVolatility,
            OpenHighLowCloseInput,
            PeriodIntParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 5 Sub-Batch W5-2: Adaptive MAs &amp; Moments (10 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave5_2Rows =
    {
        new(
            "alma",
            IndicatorType.ALMA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreAlmaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreAlmaParameter.Offset), DslIndicatorParameterKind.Double),
                new(nameof(CoreAlmaParameter.Sigma), DslIndicatorParameterKind.Double),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "bsma",
            IndicatorType.BSMA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreBSmaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreBSmaParameter.Degree), DslIndicatorParameterKind.Int),
                new(nameof(CoreBSmaParameter.Offset), DslIndicatorParameterKind.Double),
                new(nameof(CoreBSmaParameter.Sigma), DslIndicatorParameterKind.Double),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "clothoid_moving_average",
            IndicatorType.ClothoidMovingAverage,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreClothoidMovingAverageParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreClothoidMovingAverageParameter.Offset), DslIndicatorParameterKind.Double),
                new(nameof(CoreClothoidMovingAverageParameter.Sigma), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new(nameof(CoreClothoidMovingAverageIndicator.EffectiveLag), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreClothoidMovingAverageIndicator.EffectiveSampleSize), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "clothoid_oscillator",
            IndicatorType.ClothoidOscillator,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreClothoidOscillatorParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreClothoidOscillatorParameter.DecayAlpha), DslIndicatorParameterKind.Double),
                new(nameof(CoreClothoidOscillatorParameter.SignalPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreClothoidOscillatorIndicator.SignalSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreClothoidOscillatorIndicator.HistogramSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreClothoidOscillatorIndicator.RawCurvatureRate), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "jma",
            IndicatorType.JMA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreJmaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreJmaParameter.Phase), DslIndicatorParameterKind.Double),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "ma_deviation_rate",
            IndicatorType.MaDeviationRate,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreMaDeviationRateParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreMaDeviationRateParameter.MaType), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
        new(
            "kurtosis",
            IndicatorType.Kurtosis,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKurtosisParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreKurtosisParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "skewness",
            IndicatorType.Skewness,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSkewnessParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreSkewnessParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "skewness_kurtosis",
            IndicatorType.SkewnessKurtosis,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSkewnessKurtosisParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreSkewnessKurtosisParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreSkewnessKurtosisIndicator.ExcessKurtosisSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "standard_deviation",
            IndicatorType.StandardDeviation,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreStandardDeviationParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreStandardDeviationParameter.IsPopulation), DslIndicatorParameterKind.Bool),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 5 Sub-Batch W5-3: Risk &amp; Tail Volatility (7 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave5_3Rows =
    {
        new(
            "cvar",
            IndicatorType.CVaR,
            SeriesInput,
            VarConfidenceParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "cornish_fisher_var",
            IndicatorType.CornishFisherVaR,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreCornishFisherVarParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreCornishFisherVarParameter.ConfidenceLevel), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreCornishFisherVarIndicator.GaussianVarSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreCornishFisherVarIndicator.ProbabilisticSharpeRatioSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "downside_deviation",
            IndicatorType.DownsideDeviation,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreDownsideDeviationParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreDownsideDeviationParameter.TargetReturn), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreDownsideDeviationIndicator.UpsideDeviationSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreDownsideDeviationIndicator.RollingSortinoSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreDownsideDeviationIndicator.SemivarianceAsymmetrySeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "parkinson_volatility",
            IndicatorType.ParkinsonVolatility,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreParkinsonVolatilityParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreParkinsonVolatilityParameter.Annualize), DslIndicatorParameterKind.Bool),
                new(nameof(CoreParkinsonVolatilityParameter.PeriodsPerYear), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
        new(
            "rolling_max_drawdown",
            IndicatorType.RollingMaxDrawdown,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreRollingMaxDrawdownParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreRollingMaxDrawdownParameter.AsPercent), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.Medium),
        new(
            "rolling_sharpe",
            IndicatorType.RollingSharpe,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreRollingSharpeParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreRollingSharpeParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
                new(nameof(CoreRollingSharpeParameter.Annualize), DslIndicatorParameterKind.Bool),
                new(nameof(CoreRollingSharpeParameter.PeriodsPerYear), DslIndicatorParameterKind.Int),
                new(nameof(CoreRollingSharpeParameter.AnnualRiskFreeRate), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
        new(
            "var",
            IndicatorType.VaR,
            SeriesInput,
            VarConfidenceParameters,
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 5 Sub-Batch W5-4: Hilbert &amp; Quantile Multi-Output (4 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave5_4Rows =
    {
        new(
            "hilbert_sine",
            IndicatorType.HilbertSine,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreHilbertSineParameter.DefaultPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertSineParameter.MinPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertSineParameter.MaxPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertSineParameter.SmoothBeta), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreHilbertSineParameter.DeltaLimit), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreHilbertSineIndicator.Sine), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreHilbertSineIndicator.LeadSine), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Light)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 1, GreaterIndex: 2),
        },
        new(
            "hilbert_transform",
            IndicatorType.HilbertTransform,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreHilbertTransformParameter.DefaultPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTransformParameter.MinPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTransformParameter.MaxPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTransformParameter.SmoothBeta), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreHilbertTransformParameter.DeltaLimit), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreHilbertTransformIndicator.InPhase), DslIndicatorUnit.SameAsInput),
                new(nameof(CoreHilbertTransformIndicator.Quadrature), DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Light)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 1, GreaterIndex: 2),
        },
        new(
            "hilbert_trendline",
            IndicatorType.HilbertTrendline,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreHilbertTrendlineParameter.DefaultPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTrendlineParameter.MinPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTrendlineParameter.MaxPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTrendlineParameter.SmoothBeta), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreHilbertTrendlineParameter.DeltaLimit), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreHilbertTrendlineParameter.DetrendMode), DslIndicatorParameterKind.Enum),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Medium)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 1, GreaterIndex: 2),
        },
        new(
            "quantile_bands",
            IndicatorType.QuantileBands,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreQuantileBandsParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreQuantileBandsParameter.UpperQuantile), DslIndicatorParameterKind.Double),
                new(nameof(CoreQuantileBandsParameter.LowerQuantile), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreQuantileBandsIndicator.UpperBandSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreQuantileBandsIndicator.LowerBandSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreQuantileBandsIndicator.IqrSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreQuantileBandsIndicator.MadSeriesName, DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 6 Sub-Batch W6-1: Date-Free Special Modes - VWAP &amp; Pivots (4 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave6_1Rows =
    {
        new(
            "vwap",
            IndicatorType.VWAP,
            HighLowCloseVolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light)
        {
            PriceSourceMode = DslIndicatorPriceSourceMode.PreserveEngineDefault,
        },
        new(
            "anchored_vwap",
            IndicatorType.AnchoredVWAP,
            HighLowCloseVolumeInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreAnchoredVwapParameter.AnchorIndex), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light),
        new(
            "classic_pivot_points",
            IndicatorType.ClassicPivotPoints,
            HighLowCloseInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(CoreClassicPivotPointsIndicator.R1SeriesName, DslIndicatorUnit.PriceNative),
                new(CoreClassicPivotPointsIndicator.R2SeriesName, DslIndicatorUnit.PriceNative),
                new(CoreClassicPivotPointsIndicator.R3SeriesName, DslIndicatorUnit.PriceNative),
                new(CoreClassicPivotPointsIndicator.S1SeriesName, DslIndicatorUnit.PriceNative),
                new(CoreClassicPivotPointsIndicator.S2SeriesName, DslIndicatorUnit.PriceNative),
                new(CoreClassicPivotPointsIndicator.S3SeriesName, DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Light),
        new(
            "pivot_points_advanced",
            IndicatorType.PivotPointsAdvanced,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CorePivotPointsAdvancedParameter.PivotType), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(CorePivotPointsAdvancedIndicator.R1SeriesName, DslIndicatorUnit.PriceNative),
                new(CorePivotPointsAdvancedIndicator.R2SeriesName, DslIndicatorUnit.PriceNative),
                new(CorePivotPointsAdvancedIndicator.R3SeriesName, DslIndicatorUnit.PriceNative),
                new(CorePivotPointsAdvancedIndicator.S1SeriesName, DslIndicatorUnit.PriceNative),
                new(CorePivotPointsAdvancedIndicator.S2SeriesName, DslIndicatorUnit.PriceNative),
                new(CorePivotPointsAdvancedIndicator.S3SeriesName, DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Light),
    };

    /// <summary>Wave 6 Sub-Batch W6-2: Date-Free Special Modes - Block Charts (4 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave6_2Rows =
    {
        new(
            "kagi",
            IndicatorType.Kagi,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKagiChartParameter.SizingMode), DslIndicatorParameterKind.Enum),
                new(nameof(CoreKagiChartParameter.ManualSize), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreKagiChartParameter.AtrPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(nameof(CoreBlockChartOverlayIndicatorBase.Reversal), DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Light),
        new(
            "point_and_figure",
            IndicatorType.PointAndFigure,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CorePointAndFigureChartParameter.SizingMode), DslIndicatorParameterKind.Enum),
                new(nameof(CorePointAndFigureChartParameter.ManualSize), DslIndicatorParameterKind.Decimal),
                new(nameof(CorePointAndFigureChartParameter.ReversalBoxes), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(nameof(CoreBlockChartOverlayIndicatorBase.Reversal), DslIndicatorUnit.PriceNative),
                new(CoreBlockChartOverlayIndicatorBase.UpdateSeriesName, DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Light),
        new(
            "renko",
            IndicatorType.Renko,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreRenkoChartParameter.SizingMode), DslIndicatorParameterKind.Enum),
                new(nameof(CoreRenkoChartParameter.ManualSize), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreRenkoChartParameter.ReversalBricks), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(nameof(CoreBlockChartOverlayIndicatorBase.Reversal), DslIndicatorUnit.PriceNative),
                new(CoreBlockChartOverlayIndicatorBase.UpdateSeriesName, DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Light),
        new(
            "three_line_break",
            IndicatorType.ThreeLineBreak,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreThreeLineBreakChartParameter.NumberOfLines), DslIndicatorParameterKind.Int),
                new(nameof(CoreThreeLineBreakChartParameter.MinimumMove), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative),
                new(nameof(CoreBlockChartOverlayIndicatorBase.Reversal), DslIndicatorUnit.PriceNative),
            },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 6 Sub-Batch W6-3: FFT / Goertzel / IFFT Spectral Family (6 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave6_3Rows =
    {
        new(
            "fft_cycle",
            IndicatorType.FFTCycle,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreFFTCycleParameter.WindowSize), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreFFTCycleIndicator.CycleStrength), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreFFTCycleIndicator.Oscillator), DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "fft_trend_filter",
            IndicatorType.FFTTrendFilter,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreFFTTrendFilterParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreFFTTrendFilterParameter.NumHarmonics), DslIndicatorParameterKind.Int),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Heavy),
        new(
            "fourier_transform",
            IndicatorType.FourierTransform,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreFourierTransformParameter.TargetPeriod), DslIndicatorParameterKind.Int),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Medium),
        new(
            "ifft_band_pass_filter",
            IndicatorType.IFFTBandPassFilter,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreIfftBandPassFilterParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreIfftBandPassFilterParameter.BandWidthBins), DslIndicatorParameterKind.Int),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Heavy),
        new(
            "ifft_instantaneous_amplitude",
            IndicatorType.IFFTInstantaneousAmplitude,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreIfftInstantaneousAmplitudeParameter.WindowSize), DslIndicatorParameterKind.Int),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Heavy),
        new(
            "ifft_instantaneous_phase",
            IndicatorType.IFFTInstantaneousPhase,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreIfftInstantaneousPhaseParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreIfftInstantaneousPhaseParameter.LeadSineShiftDegrees), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreIfftInstantaneousPhaseIndicator.SineWave), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreIfftInstantaneousPhaseIndicator.LeadSine), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreIfftInstantaneousPhaseIndicator.PhaseDelta), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreIfftInstantaneousPhaseIndicator.LocalPeriod), DslIndicatorUnit.IndexPoints),
                new(nameof(CoreIfftInstantaneousPhaseIndicator.PhaseStability), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
    };

    /// <summary>Wave 6 Sub-Batch W6-4: SSA Family Pt1 (5 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave6_4Rows =
    {
        new(
            "ssa",
            IndicatorType.SSA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSSAParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAParameter.EmbeddingDimension), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAParameter.NumComponents), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAParameter.AutoRank), DslIndicatorParameterKind.Bool),
                new(nameof(CoreSSAParameter.RankMethod), DslIndicatorParameterKind.Enum),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Heavy),
        new(
            "ssa_cycle",
            IndicatorType.SSACycle,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSSACycleParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSACycleParameter.EmbeddingDimension), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSACycleParameter.DeltaPair), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreSSACycleIndicator.InPhaseSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreSSACycleIndicator.QuadratureSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreSSACycleIndicator.PhaseSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreSSACycleIndicator.DominantPeriodSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "ssa_entropy",
            IndicatorType.SSAEntropy,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSSAEntropyParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAEntropyParameter.EmbeddingDimension), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAEntropyParameter.DetrendMode), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Heavy),
        new(
            "ssa_residual_band",
            IndicatorType.SSAResidualBand,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSSAResidualBandParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAResidualBandParameter.EmbeddingDimension), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAResidualBandParameter.NumComponents), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAResidualBandParameter.Multiplier), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreSSAResidualBandParameter.SigmaMode), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreSSAResidualBandIndicator.UpperSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreSSAResidualBandIndicator.LowerSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreSSAResidualBandIndicator.BandWidthSeriesName, DslIndicatorUnit.Percent),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "ssa_snr",
            IndicatorType.SSASNR,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSSASNRParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSASNRParameter.EmbeddingDimension), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSASNRParameter.NumComponents), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSASNRParameter.ThresholdHigh), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreSSASNRParameter.ThresholdLow), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreSSASNRIndicator.SignalPuritySeriesName, DslIndicatorUnit.Percent0To100),
                new(CoreSSASNRIndicator.ThresholdHighScoreSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreSSASNRIndicator.ThresholdLowScoreSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 4, GreaterIndex: 3, AllowEqual: true),
        },
    };

    /// <summary>Wave 6 Sub-Batch W6-5: Adaptive, Cycle &amp; SSA Anomaly/Squeeze Family (6 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave6_5Rows =
    {
        new(
            "adaptive_rsi",
            IndicatorType.AdaptiveRSI,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreAdaptiveRsiParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreAdaptiveRsiParameter.DefaultPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreAdaptiveRsiParameter.MinPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreAdaptiveRsiParameter.MaxPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100),
                new(nameof(CoreAdaptiveRsiIndicator.DominantPeriod), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 2, GreaterIndex: 3, AllowEqual: true),
        },
        new(
            "autocorrelation",
            IndicatorType.Autocorrelation,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreAutocorrelationParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreAutocorrelationParameter.Lag), DslIndicatorParameterKind.Int),
                new(nameof(CoreAutocorrelationParameter.MinLag), DslIndicatorParameterKind.Int),
                new(nameof(CoreAutocorrelationParameter.MaxLag), DslIndicatorParameterKind.Int),
                new(nameof(CoreAutocorrelationParameter.CalculationMode), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreAutocorrelationIndicator.DominantPeriodSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreAutocorrelationIndicator.RawPeriodSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 2, GreaterIndex: 3),
        },
        new(
            "hilbert_trend_mode",
            IndicatorType.HilbertTrendMode,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreHilbertTrendModeParameter.DefaultPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTrendModeParameter.MinPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTrendModeParameter.MaxPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTrendModeParameter.StabilityWindow), DslIndicatorParameterKind.Int),
                new(nameof(CoreHilbertTrendModeParameter.StabilityThreshold), DslIndicatorParameterKind.Double),
                new(nameof(CoreHilbertTrendModeParameter.DetrendMode), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.BooleanFlag) },
            DslIndicatorCostClass.Medium)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 1, GreaterIndex: 2),
        },
        new(
            "pacf",
            IndicatorType.PACF,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CorePacfParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CorePacfParameter.Lag), DslIndicatorParameterKind.Int),
                new(nameof(CorePacfParameter.CalculationMode), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CorePacfIndicator.UpperConfidenceBandSeriesName, DslIndicatorUnit.IndexPoints),
                new(CorePacfIndicator.LowerConfidenceBandSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "ssa_anomaly",
            IndicatorType.SSAAnomaly,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSSAAnomalyParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAAnomalyParameter.EmbeddingDimension), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAAnomalyParameter.NumComponents), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSAAnomalyParameter.AutoRank), DslIndicatorParameterKind.Bool),
                new(nameof(CoreSSAAnomalyParameter.DetrendMethod), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreSSAAnomalyIndicator.AnomalyStateSeriesName, DslIndicatorUnit.SignalFlag),
                new(CoreSSAAnomalyIndicator.EnterThresholdSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreSSAAnomalyIndicator.ExitThresholdSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.VeryHeavy),
        new(
            "ssa_squeeze",
            IndicatorType.SSASqueeze,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSSASqueezeParameter.WindowSize), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSASqueezeParameter.EmbeddingDimension), DslIndicatorParameterKind.Int),
                new(nameof(CoreSSASqueezeParameter.NumComponents), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreSSASqueezeIndicator.SqueezeStatusSeriesName, DslIndicatorUnit.BooleanFlag),
                new(CoreSSASqueezeIndicator.SqueezeRatioSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
    };

    /// <summary>Wave 6 Sub-Batch W6-6: Stationarity, Normality, Serial Dependence, Entropy &amp; Hurst (6 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave6_6Rows =
    {
        new(
            "adf_stationarity",
            IndicatorType.ADFStationarity,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreAdfStationarityParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreAdfStationarityParameter.LagOrder), DslIndicatorParameterKind.Int),
                new(nameof(CoreAdfStationarityParameter.UseLogPrice), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreAdfStationarityIndicator.CriticalValue5PctSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreAdfStationarityIndicator.HalfLifeSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreAdfStationarityIndicator.RhoSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "entropy",
            IndicatorType.Entropy,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreEntropyParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreEntropyParameter.BinCount), DslIndicatorParameterKind.Int),
                new(nameof(CoreEntropyParameter.EmbeddingDimension), DslIndicatorParameterKind.Int),
                new(nameof(CoreEntropyParameter.SampleEntropyDimension), DslIndicatorParameterKind.Int),
                new(nameof(CoreEntropyParameter.ToleranceMultiplier), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreEntropyIndicator.PermutationEntropySeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreEntropyIndicator.SampleEntropySeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "hurst_exponent",
            IndicatorType.HurstExponent,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreHurstExponentParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreHurstExponentParameter.NeweyWestLag), DslIndicatorParameterKind.Int),
                new(nameof(CoreHurstExponentParameter.VarianceRatioLag), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreHurstExponentIndicator.ModifiedHurstSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreHurstExponentIndicator.VarianceRatioSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreHurstExponentIndicator.VarianceRatioZScoreSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreHurstExponentIndicator.DfaAlphaSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "jarque_bera",
            IndicatorType.JarqueBera,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreJarqueBeraParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreJarqueBeraParameter.Alpha), DslIndicatorParameterKind.Double),
                new(nameof(CoreJarqueBeraParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreJarqueBeraIndicator.SignificanceLevelSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreJarqueBeraIndicator.JBStatisticSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "kpss_stationarity",
            IndicatorType.KpssStationarity,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKpssStationarityParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreKpssStationarityParameter.UseReturns), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreKpssStationarityIndicator.CriticalValue5PctSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreKpssStationarityIndicator.CriticalValue1PctSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "ljung_box_q",
            IndicatorType.LjungBoxQ,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreLjungBoxQParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreLjungBoxQParameter.MaxLag), DslIndicatorParameterKind.Int),
                new(nameof(CoreLjungBoxQParameter.Alpha), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreLjungBoxQIndicator.SignificanceLevelSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreLjungBoxQIndicator.QStatisticSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
    };

    /// <summary>Wave 6 Sub-Batch W6-7: Return Hypothesis Tests Pt2 &amp; Non-Linear Distance (7 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave6_7Rows =
    {
        new(
            "kl_divergence",
            IndicatorType.KlDivergence,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKlDivergenceParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreKlDivergenceParameter.BaselinePeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreKlDivergenceParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
                new(nameof(CoreKlDivergenceParameter.BinCount), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Heavy),
        new(
            "ks_two_sample_test",
            IndicatorType.KsTwoSampleTest,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKsTwoSampleTestParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreKsTwoSampleTestParameter.BaselinePeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreKsTwoSampleTestParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreKsTwoSampleTestIndicator.PValueSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "mann_whitney_u_test",
            IndicatorType.MannWhitneyUTest,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreMannWhitneyUTestParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreMannWhitneyUTestParameter.BaselinePeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreMannWhitneyUTestParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreMannWhitneyUTestIndicator.PValueSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "one_sample_t_test",
            IndicatorType.OneSampleTTest,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreOneSampleTTestParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreOneSampleTTestParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
                new(nameof(CoreOneSampleTTestParameter.NullMean), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreOneSampleTTestIndicator.PValueSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "two_sample_t_test",
            IndicatorType.TwoSampleTTest,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreTwoSampleTTestParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreTwoSampleTTestParameter.BaselinePeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreTwoSampleTTestParameter.UseLogReturn), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreTwoSampleTTestIndicator.PValueSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "frechet_oscillator",
            IndicatorType.FrechetOscillator,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreFrechetOscillatorParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreFrechetOscillatorParameter.Lag), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.Heavy),
        new(
            "structural_dtw",
            IndicatorType.StructuralDtw,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreStructuralDtwParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreStructuralDtwParameter.Lag), DslIndicatorParameterKind.Int),
                new(nameof(CoreStructuralDtwParameter.WarpingRadius), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints) },
            DslIndicatorCostClass.VeryHeavy),
    };

    /// <summary>Wave 6 Sub-Batch W6-8: Econometric MLE, Autoregressive &amp; Regime Switching (6 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave6_8Rows =
    {
        new(
            "arima",
            IndicatorType.ARIMA,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreArimaParameter.P), DslIndicatorParameterKind.Int),
                new(nameof(CoreArimaParameter.D), DslIndicatorParameterKind.Int),
                new(nameof(CoreArimaParameter.Q), DslIndicatorParameterKind.Int),
                new(nameof(CoreArimaParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreArimaParameter.AutoOrderSelection), DslIndicatorParameterKind.Bool),
                new(nameof(CoreArimaParameter.OrderRefitInterval), DslIndicatorParameterKind.Int),
            },
            MainSameAsInput,
            DslIndicatorCostClass.VeryHeavy),
        new(
            "bocpd",
            IndicatorType.Bocpd,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreBocpdParameter.HazardLambda), DslIndicatorParameterKind.Double),
                new(nameof(CoreBocpdParameter.MaxRunLength), DslIndicatorParameterKind.Int),
                new(nameof(CoreBocpdParameter.WarmupPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreBocpdParameter.CusumDrift), DslIndicatorParameterKind.Double),
                new(nameof(CoreBocpdParameter.CusumThreshold), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreBocpdIndicator.ExpectedRunLengthSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreBocpdIndicator.MapRunLengthSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreBocpdIndicator.CusumUpSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreBocpdIndicator.CusumDownSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.VeryHeavy),
        new(
            "egarch",
            IndicatorType.Egarch,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreEgarchParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreEgarchParameter.RefitInterval), DslIndicatorParameterKind.Int),
                new(nameof(CoreEgarchParameter.P), DslIndicatorParameterKind.Int),
                new(nameof(CoreEgarchParameter.Q), DslIndicatorParameterKind.Int),
                new(nameof(CoreEgarchParameter.MaxIterations), DslIndicatorParameterKind.Int),
                new(nameof(CoreEgarchParameter.MaxSigmaRatio), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.VeryHeavy),
        new(
            "garch11",
            IndicatorType.Garch11,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreGarch11Parameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreGarch11Parameter.RefitInterval), DslIndicatorParameterKind.Int),
                new(nameof(CoreGarch11Parameter.MaxIterations), DslIndicatorParameterKind.Int),
                new(nameof(CoreGarch11Parameter.EnableGjrLeverage), DslIndicatorParameterKind.Bool),
                new(nameof(CoreGarch11Parameter.Annualize), DslIndicatorParameterKind.Bool),
                new(nameof(CoreGarch11Parameter.PeriodsPerYear), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent) },
            DslIndicatorCostClass.VeryHeavy),
        new(
            "har_rv",
            IndicatorType.HarRv,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreHarRvParameter.EstimationWindow), DslIndicatorParameterKind.Int),
                new(nameof(CoreHarRvParameter.BaseEstimator), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent),
                new(CoreHarRvIndicator.RvShortSeriesName, DslIndicatorUnit.Percent),
                new(CoreHarRvIndicator.RvMediumSeriesName, DslIndicatorUnit.Percent),
                new(CoreHarRvIndicator.RvLongSeriesName, DslIndicatorUnit.Percent),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "hidden_markov_model",
            IndicatorType.HiddenMarkovModel,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreHmmParameter.States), DslIndicatorParameterKind.Int),
                new(nameof(CoreHmmParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreHmmParameter.MaxIterations), DslIndicatorParameterKind.Int),
                new(nameof(CoreHmmParameter.Tolerance), DslIndicatorParameterKind.Double),
            },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.VeryHeavy),
    };

    /// <summary>Wave 6 Sub-Batch W6-9: Regressions, KST, Granville's Law &amp; Volume Profile Levels (6 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave6_9Rows =
    {
        new(
            "nonlinear_regression",
            IndicatorType.NonlinearRegression,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreNonlinearRegressionParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreNonlinearRegressionParameter.ModelType), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreNonlinearRegressionIndicator.ParameterBSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreNonlinearRegressionIndicator.RSquaredSeriesName, DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "polynomial_regression",
            IndicatorType.PolynomialRegression,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CorePolynomialRegressionParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CorePolynomialRegressionParameter.Degree), DslIndicatorParameterKind.Int),
                new(nameof(CorePolynomialRegressionParameter.ForecastHorizon), DslIndicatorParameterKind.Int),
            },
            MainSameAsInput,
            DslIndicatorCostClass.Heavy),
        new(
            "theil_sen_regression",
            IndicatorType.TheilSenRegression,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreTheilSenRegressionParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreTheilSenRegressionParameter.BandMultiplier), DslIndicatorParameterKind.Double),
                new(nameof(CoreTheilSenRegressionParameter.UseSiegelMedian), DslIndicatorParameterKind.Bool),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreTheilSenRegressionIndicator.UpperBandSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreTheilSenRegressionIndicator.LowerBandSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreTheilSenRegressionIndicator.SlopeSeriesName, DslIndicatorUnit.IndexPoints),
                new(CoreTheilSenRegressionIndicator.InterceptSeriesName, DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Heavy),
        new(
            "kst",
            IndicatorType.KST,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreKstParameter.Roc1), DslIndicatorParameterKind.Int),
                new(nameof(CoreKstParameter.Roc2), DslIndicatorParameterKind.Int),
                new(nameof(CoreKstParameter.Roc3), DslIndicatorParameterKind.Int),
                new(nameof(CoreKstParameter.Roc4), DslIndicatorParameterKind.Int),
                new(nameof(CoreKstParameter.SignalPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.IndexPoints),
                new(nameof(CoreKstIndicator.Signal), DslIndicatorUnit.IndexPoints),
            },
            DslIndicatorCostClass.Medium),
        new(
            "granville_law",
            IndicatorType.GranvilleLaw,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreGranvilleLawParameter.MaPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreGranvilleLawParameter.SlopePeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreGranvilleLawParameter.DeviationThreshold), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreGranvilleLawIndicator.Signals), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreGranvilleLawIndicator.MA), DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Light),
        new(
            "volume_profile_levels",
            IndicatorType.VolumeProfileLevels,
            HighLowCloseVolumeInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreVolumeProfileLevelsParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreVolumeProfileLevelsParameter.RowCount), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
                new(nameof(CoreVolumeProfileLevelsIndicator.VAH), DslIndicatorUnit.SameAsInput),
                new(nameof(CoreVolumeProfileLevelsIndicator.VAL), DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 7A Sub-Batch W7A-1: Candlestick Flags Pt1 (11 indicators; BearishMarubozu reads Volume too).</summary>
    private static readonly DslIndicatorBinding[] Wave7A_1Rows =
    {
        new("candle_advance_block", IndicatorType.CandleAdvanceBlock, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_abandoned_baby", IndicatorType.CandleBearishAbandonedBaby, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_gap_three_methods", IndicatorType.CandleBearishGapThreeMethods, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_harami", IndicatorType.CandleBearishHarami, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_kicking", IndicatorType.CandleBearishKicking, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_marubozu", IndicatorType.CandleBearishMarubozu, OpenHighLowCloseVolumeInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_side_by_side_white_lines", IndicatorType.CandleBearishSideBySideWhiteLines, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_tasuki_gap", IndicatorType.CandleBearishTasukiGap, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_three_line_strike", IndicatorType.CandleBearishThreeLineStrike, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bullish_abandoned_baby", IndicatorType.CandleBullishAbandonedBaby, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bullish_breakaway", IndicatorType.CandleBullishBreakaway, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 7A Sub-Batch W7A-2: Candlestick Flags Pt2 (11 indicators; BullishMarubozu reads Volume too).</summary>
    private static readonly DslIndicatorBinding[] Wave7A_2Rows =
    {
        new("candle_bullish_gap_three_methods", IndicatorType.CandleBullishGapThreeMethods, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bullish_harami", IndicatorType.CandleBullishHarami, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bullish_kicking", IndicatorType.CandleBullishKicking, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bullish_marubozu", IndicatorType.CandleBullishMarubozu, OpenHighLowCloseVolumeInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bullish_side_by_side_white_lines", IndicatorType.CandleBullishSideBySideWhiteLines, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bullish_tasuki_gap", IndicatorType.CandleBullishTasukiGap, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bullish_three_line_strike", IndicatorType.CandleBullishThreeLineStrike, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_concealing_baby_swallow", IndicatorType.CandleConcealingBabySwallow, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_cross_doji", IndicatorType.CandleCrossDoji, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_dark_cloud_cover", IndicatorType.CandleDarkCloudCover, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_deliberation", IndicatorType.CandleDeliberation, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 7A Sub-Batch W7A-3: Candlestick Flags Pt3 (11 indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave7A_3Rows =
    {
        new("candle_dragonfly_doji", IndicatorType.CandleDragonflyDoji, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_evening_star", IndicatorType.CandleEveningStar, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_gravestone_doji", IndicatorType.CandleGravestoneDoji, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_hammer", IndicatorType.CandleHammer, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_hanging_man", IndicatorType.CandleHangingMan, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_homing_pigeon", IndicatorType.CandleHomingPigeon, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_identical_three_crows", IndicatorType.CandleIdenticalThreeCrows, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_inverted_hammer", IndicatorType.CandleInvertedHammer, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_ladder_bottom", IndicatorType.CandleLadderBottom, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_mat_hold", IndicatorType.CandleMatHold, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_morning_star", IndicatorType.CandleMorningStar, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 7A Sub-Batch W7A-4: Candlestick Flags Pt4 (10 remaining price-only OHLC patterns; default RequireVolumeConfirmation = false).</summary>
    private static readonly DslIndicatorBinding[] Wave7A_4Rows =
    {
        new("candle_piercing_line", IndicatorType.CandlePiercingLine, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_shooting_star", IndicatorType.CandleShootingStar, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_stick_sandwich", IndicatorType.CandleStickSandwich, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_three_black_crows", IndicatorType.CandleThreeBlackCrows, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_three_white_soldiers", IndicatorType.CandleThreeWhiteSoldiers, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_breakaway", IndicatorType.CandleBearishBreakaway, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bearish_engulfing", IndicatorType.CandleBearishEngulfing, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_bullish_engulfing", IndicatorType.CandleBullishEngulfing, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_falling_three_methods", IndicatorType.CandleFallingThreeMethods, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
        new("candle_rising_three_methods", IndicatorType.CandleRisingThreeMethods, OpenHighLowCloseInput, Array.Empty<DslIndicatorParameter>(), MainBooleanFlag, DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 7B Sub-Batch W7B-1: Algorithmic Trading Rules &amp; Market Structure PatternFlags (6 indicators; Q-C4 &lt;= 8 args).</summary>
    private static readonly DslIndicatorBinding[] Wave7B_1Rows =
    {
        new(
            "granville_buy_signal",
            IndicatorType.GranvilleBuySignal,
            OpenHighLowCloseInput,
            GranvilleSignalParameters,
            new DslIndicatorOutput[]
            {
                new(nameof(CoreGranvilleBuySignalIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(CoreGranvilleIndicatorBase.RuleCodeSeriesName, DslIndicatorUnit.SignalFlag),
                new(nameof(CoreGranvilleBuySignalIndicator.Buy1), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreGranvilleBuySignalIndicator.Buy2), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreGranvilleBuySignalIndicator.Buy3), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreGranvilleBuySignalIndicator.Buy4), DslIndicatorUnit.BooleanFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "granville_sell_signal",
            IndicatorType.GranvilleSellSignal,
            OpenHighLowCloseInput,
            GranvilleSignalParameters,
            new DslIndicatorOutput[]
            {
                new(nameof(CoreGranvilleSellSignalIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(CoreGranvilleIndicatorBase.RuleCodeSeriesName, DslIndicatorUnit.SignalFlag),
                new(nameof(CoreGranvilleSellSignalIndicator.Sell1), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreGranvilleSellSignalIndicator.Sell2), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreGranvilleSellSignalIndicator.Sell3), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreGranvilleSellSignalIndicator.Sell4), DslIndicatorUnit.BooleanFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "market_structure_bos",
            IndicatorType.MarketStructureBos,
            OpenHighLowCloseInput,
            StructureShiftParameters,
            new DslIndicatorOutput[]
            {
                new(nameof(CoreMarketStructureBosIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreMarketStructureBosIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreMarketStructureBosIndicator.BullishBos), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreMarketStructureBosIndicator.BearishBos), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "market_structure_choch",
            IndicatorType.MarketStructureChoch,
            OpenHighLowCloseInput,
            StructureShiftParameters,
            new DslIndicatorOutput[]
            {
                new(nameof(CoreMarketStructureChochIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreMarketStructureChochIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreMarketStructureChochIndicator.BullishChoch), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreMarketStructureChochIndicator.BearishChoch), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "market_structure_hh_hl",
            IndicatorType.MarketStructureHhHl,
            OpenHighLowCloseInput,
            StructureTrendParameters,
            MainBooleanFlag,
            DslIndicatorCostClass.Medium),
        new(
            "market_structure_ll_lh",
            IndicatorType.MarketStructureLlLh,
            OpenHighLowCloseInput,
            StructureTrendParameters,
            MainBooleanFlag,
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 7B Sub-Batch W7B-2: Chart Formations &amp; Elliott Wave PatternFlags (5 indicators; Q-C4 &lt;= 8 args, O/H/L/C/V when volume confirmation is enabled).</summary>
    private static readonly DslIndicatorBinding[] Wave7B_2Rows =
    {
        new(
            "pattern_double_top_bottom",
            IndicatorType.PatternDoubleTopBottom,
            OpenHighLowCloseVolumeInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreDoubleTopBottomParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CorePatternDoubleTopBottomIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CorePatternDoubleTopBottomIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CorePatternDoubleTopBottomIndicator.DoubleBottom), DslIndicatorUnit.SignalFlag),
                new(nameof(CorePatternDoubleTopBottomIndicator.DoubleTop), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "pattern_flag",
            IndicatorType.PatternFlag,
            OpenHighLowCloseVolumeInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreFlagPatternParameter.MinPoleMovePercent), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CorePatternFlagIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CorePatternFlagIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CorePatternFlagIndicator.BullishFlag), DslIndicatorUnit.SignalFlag),
                new(nameof(CorePatternFlagIndicator.BearishFlag), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.VeryHeavy),
        new(
            "pattern_head_and_shoulders",
            IndicatorType.PatternHeadAndShoulders,
            OpenHighLowCloseVolumeInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreHeadAndShouldersParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CorePatternHeadAndShouldersIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CorePatternHeadAndShouldersIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CorePatternHeadAndShouldersIndicator.InverseBottom), DslIndicatorUnit.SignalFlag),
                new(nameof(CorePatternHeadAndShouldersIndicator.Top), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.VeryHeavy),
        new(
            "elliott_wave_corrective",
            IndicatorType.ElliottWaveCorrective,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreElliottCorrectiveParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreElliottCorrectiveParameter.MinSwingAtrMultiplier), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreElliottWaveCorrectiveIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreElliottWaveCorrectiveIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreElliottWaveCorrectiveIndicator.BullishCorrective), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreElliottWaveCorrectiveIndicator.BearishCorrective), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "elliott_wave_impulse",
            IndicatorType.ElliottWaveImpulse,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreElliottImpulseParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreElliottImpulseParameter.MinSwingAtrMultiplier), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreElliottWaveImpulseIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreElliottWaveImpulseIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreElliottWaveImpulseIndicator.BullishImpulse), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreElliottWaveImpulseIndicator.BearishImpulse), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 7B Sub-Batch W7B-3: Harmonic &amp; SMC Structure/Liquidity PatternFlags (5 indicators; Q-C4 &lt;= 8 args, no volume read).</summary>
    private static readonly DslIndicatorBinding[] Wave7B_3Rows =
    {
        new(
            "harmonic_bat",
            IndicatorType.HarmonicBat,
            OpenHighLowCloseInput,
            HarmonicPatternParameters,
            new DslIndicatorOutput[]
            {
                new(nameof(CoreHarmonicBatIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreHarmonicBatIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreHarmonicBatIndicator.BullishBat), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreHarmonicBatIndicator.BearishBat), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "harmonic_butterfly",
            IndicatorType.HarmonicButterfly,
            OpenHighLowCloseInput,
            HarmonicPatternParameters,
            new DslIndicatorOutput[]
            {
                new(nameof(CoreHarmonicButterflyIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreHarmonicButterflyIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreHarmonicButterflyIndicator.BullishButterfly), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreHarmonicButterflyIndicator.BearishButterfly), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "harmonic_gartley",
            IndicatorType.HarmonicGartley,
            OpenHighLowCloseInput,
            HarmonicPatternParameters,
            new DslIndicatorOutput[]
            {
                new(nameof(CoreHarmonicGartleyIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreHarmonicGartleyIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreHarmonicGartleyIndicator.BullishGartley), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreHarmonicGartleyIndicator.BearishGartley), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "smc_market_structure_shift",
            IndicatorType.SmcMarketStructureShift,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSmcMssParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreSmcMssParameter.DisplacementAtrMultiplier), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreSmcMarketStructureShiftIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreSmcMarketStructureShiftIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcMarketStructureShiftIndicator.BullishMss), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcMarketStructureShiftIndicator.BearishMss), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "smc_liquidity_sweep",
            IndicatorType.SmcLiquiditySweep,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSmcLiquiditySweepParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreSmcLiquiditySweepParameter.MaxSweepLookbackBars), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreSmcLiquiditySweepIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreSmcLiquiditySweepIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcLiquiditySweepIndicator.BullishSweep), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcLiquiditySweepIndicator.BearishSweep), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>Wave 7B Sub-Batch W7B-4: SMC Institutional Zones (4 indicators; completes all 264 Q-C1 target indicators).</summary>
    private static readonly DslIndicatorBinding[] Wave7B_4Rows =
    {
        new(
            "smc_order_block",
            IndicatorType.SmcOrderBlock,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSmcOrderBlockParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreSmcOrderBlockParameter.ObSignalMode), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreSmcOrderBlockIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreSmcOrderBlockIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcOrderBlockIndicator.DemandOb), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcOrderBlockIndicator.SupplyOb), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "smc_breaker_block",
            IndicatorType.SmcBreakerBlock,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSmcBreakerBlockParameter.ZigZagThresholdPercent), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreSmcBreakerBlockParameter.BreakerSignalMode), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreSmcBreakerBlockIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreSmcBreakerBlockIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcBreakerBlockIndicator.BullishBreaker), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcBreakerBlockIndicator.BearishBreaker), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "smc_fair_value_gap",
            IndicatorType.SmcFairValueGap,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSmcFvgParameter.FvgMinAtrMultiplier), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreSmcFvgParameter.FvgSignalMode), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreSmcFairValueGapIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreSmcFairValueGapIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcFairValueGapIndicator.BullishFvg), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcFairValueGapIndicator.BearishFvg), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
        new(
            "smc_inversion_fvg",
            IndicatorType.SmcInversionFvg,
            OpenHighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreSmcInversionFvgParameter.FvgMinAtrMultiplier), DslIndicatorParameterKind.Decimal),
                new(nameof(CoreSmcInversionFvgParameter.IfvgSignalMode), DslIndicatorParameterKind.Enum),
            },
            new DslIndicatorOutput[]
            {
                new(nameof(CoreSmcInversionFvgIndicator.Main), DslIndicatorUnit.BooleanFlag),
                new(nameof(CoreSmcInversionFvgIndicator.Direction), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcInversionFvgIndicator.BullishIfvg), DslIndicatorUnit.SignalFlag),
                new(nameof(CoreSmcInversionFvgIndicator.BearishIfvg), DslIndicatorUnit.SignalFlag),
            },
            DslIndicatorCostClass.Medium),
    };

    /// <summary>
    /// Append-only extended indicator-bridge rows registered after mat_cov_cols/mat_corr_cols (from index 796).
    /// Subsequent waves (W3-1..W7B-4) concatenate onto this array in sub-batch order without altering [785..803].
    /// </summary>
    private static readonly DslIndicatorBinding[] ExtendedRows = ComposeExtendedRows(Wave2Rows, Wave3_1Rows, Wave3_2Rows, Wave3_3Rows, Wave3_4Rows, Wave3_5Rows, Wave3_6Rows, Wave4_1Rows, Wave4_2Rows, Wave4_3Rows, Wave4_4Rows, Wave4_5Rows, Wave4_6Rows, Wave5_1Rows, Wave5_2Rows, Wave5_3Rows, Wave5_4Rows, Wave6_1Rows, Wave6_2Rows, Wave6_3Rows, Wave6_4Rows, Wave6_5Rows, Wave6_6Rows, Wave6_7Rows, Wave6_8Rows, Wave6_9Rows, Wave7A_1Rows, Wave7A_2Rows, Wave7A_3Rows, Wave7A_4Rows, Wave7B_1Rows, Wave7B_2Rows, Wave7B_3Rows, Wave7B_4Rows);

    private static DslIndicatorBinding[] ComposeExtendedRows(params DslIndicatorBinding[][] waves)
        => waves.SelectMany(static wave => wave).ToArray();

    /// <summary>All indicator-bridge rows in catalog order (Wave-1 followed by append-only extended rows).</summary>
    internal static IReadOnlyList<DslIndicatorBinding> Rows { get; } = Wave1Rows.Concat(ExtendedRows).ToArray();

    private static readonly FrozenDictionary<string, DslIndicatorBinding> ByFunctionName =
        Rows.ToFrozenDictionary(static row => row.FunctionName, StringComparer.Ordinal);

    /// <summary>The <see cref="CalculatorFunctionInfo"/> of the frozen Wave-1 rows ([785..793]).</summary>
    internal static IReadOnlyList<CalculatorFunctionInfo> Wave1FunctionInfos { get; } = ToFunctionInfos(Wave1Rows);

    /// <summary>The <see cref="CalculatorFunctionInfo"/> of the append-only extended rows ([796..]).</summary>
    internal static IReadOnlyList<CalculatorFunctionInfo> ExtendedFunctionInfos { get; } = ToFunctionInfos(ExtendedRows);

    /// <summary>The <see cref="CalculatorFunctionInfo"/> of every row, in row order, with the signature produced by <see cref="DslIndicatorBinding.FormatSignature"/>.</summary>
    internal static IReadOnlyList<CalculatorFunctionInfo> FunctionInfos { get; } = Wave1FunctionInfos.Concat(ExtendedFunctionInfos).ToArray();

    private static CalculatorFunctionInfo[] ToFunctionInfos(IReadOnlyList<DslIndicatorBinding> rows)
        => rows.Select(static row => new CalculatorFunctionInfo(row.FunctionName, row.MinArguments, row.MaxArguments, row.FormatSignature())).ToArray();

    /// <summary>True (and the row) when <paramref name="functionName"/> is an <c>ind_*</c> bridge function.</summary>
    internal static bool TryGet(string functionName, out DslIndicatorBinding row)
    {
        if (ByFunctionName.TryGetValue(functionName, out DslIndicatorBinding? found))
        {
            row = found;
            return true;
        }

        row = null!;
        return false;
    }

    /// <summary>True when <paramref name="functionName"/> names a bridge function (the array-return decision of <c>CalculatorArrayFunctions.ReturnsArray</c>).</summary>
    internal static bool IsIndicatorFunction(string functionName) => ByFunctionName.ContainsKey(functionName);
}
