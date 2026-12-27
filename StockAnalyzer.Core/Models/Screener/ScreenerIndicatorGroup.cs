using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;

namespace StockAnalyzer.Core.Models.Screener;

/// <summary>
/// Defines a named group of indicators / columns for the Screener registration tab.
/// Organized by Indicator Manager groups and Column Customization groups.
/// </summary>
public class ScreenerIndicatorGroup
{
    /// <summary>
    /// Display name of the group (e.g., "Trend", "Oscillator", "Price/Volume").
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Category / section type ("Indicator", "Column").
    /// </summary>
    public string CategoryType { get; }

    /// <summary>
    /// Localization key for the group name (e.g., "ScreenerGroup_Trend").
    /// </summary>
    public string? LocalizationKey { get; }

    /// <summary>
    /// The indicator types belonging to this group (for Indicator groups).
    /// </summary>
    public IReadOnlyList<IndicatorType> IndicatorTypes { get; }

    public ScreenerIndicatorGroup(string name, IReadOnlyList<IndicatorType> indicatorTypes, string categoryType = "Indicator", string? localizationKey = null)
    {
        Name = name;
        IndicatorTypes = indicatorTypes;
        CategoryType = categoryType;
        LocalizationKey = localizationKey;
    }

    /// <summary>
    /// Gets all predefined indicator and column groups for the screener.
    /// Combines Indicator Manager groups and Column Customization groups with zero duplicate indicator assignments.
    /// </summary>
    public static IReadOnlyList<ScreenerIndicatorGroup> GetDefaultGroups()
    {
        return new List<ScreenerIndicatorGroup>
        {
            // === Indicator Manager Groups ===
            new("Price", new[] { IndicatorType.Price }, "Indicator", "ScreenerGroup_Price"),
            new("Trend", new[]
            {
                IndicatorType.SMA, IndicatorType.EMA, IndicatorType.WMA,
                IndicatorType.DEMA, IndicatorType.TEMA,
                IndicatorType.KAMA, IndicatorType.HMA, IndicatorType.ZLEMA,
                IndicatorType.FRAMA, IndicatorType.ALMA, IndicatorType.JMA,
                IndicatorType.LSMA, IndicatorType.VWMA,
                IndicatorType.SuperTrend, IndicatorType.Ichimoku,
                IndicatorType.ParabolicSAR, IndicatorType.Aroon,
                IndicatorType.ADX, IndicatorType.ADXR, IndicatorType.ThrustContinuity, IndicatorType.ConfirmedLegs, IndicatorType.GapRecovery, IndicatorType.BreakoutPersistence, IndicatorType.ResidualChannel, IndicatorType.SwingChannel, IndicatorType.FailedSwingZone, IndicatorType.SwingRetestLevels, IndicatorType.DailyAmd, IndicatorType.DailyAmdRange, IndicatorType.MarketPhases, IndicatorType.MarketPhaseTransitions, IndicatorType.DowConfirmation, IndicatorType.IchimokuProjections, IndicatorType.NominalCycles, IndicatorType.FibonacciMap, IndicatorType.GannMap, IndicatorType.RangeImpulse, IndicatorType.BoundaryBreakout,
                IndicatorType.DMI, IndicatorType.Vortex,
                IndicatorType.TRIX, IndicatorType.SchaffTrendCycle,
                IndicatorType.LRMA, IndicatorType.TMA, IndicatorType.VAMA,
                IndicatorType.SMMA, IndicatorType.GMA, IndicatorType.Dma,
                IndicatorType.MESA, IndicatorType.KalmanFilter,
                IndicatorType.MtfLaggedEma, IndicatorType.MovingAverageCross,
                IndicatorType.FFTTrendFilter, IndicatorType.VIDYA,
                IndicatorType.ChandelierExit, IndicatorType.T3, IndicatorType.McGinleyDynamic,
                // DSL expansion run I-3: price-native window averages next to the other moving averages.
                IndicatorType.TrimmedMA, IndicatorType.WinsorizedMA, IndicatorType.HuberMA, IndicatorType.BiweightMA, IndicatorType.GeometricMA, IndicatorType.HarmonicMA
            }, "Indicator", "ScreenerGroup_Trend"),

            new("Oscillator", new[]
            {
                IndicatorType.RSI, IndicatorType.MACD, IndicatorType.OscillatorConfirmation,
                IndicatorType.Stoch, IndicatorType.SMI,
                IndicatorType.WilliamsR, IndicatorType.CCI,
                IndicatorType.ROC, IndicatorType.Momentum,
                IndicatorType.RCI, IndicatorType.UltimateOscillator,
                IndicatorType.PPO, IndicatorType.PriceOscillator,
                IndicatorType.ConnorsRsi, IndicatorType.CMO,
                IndicatorType.FisherTransform, IndicatorType.RVI,
                IndicatorType.DPO, IndicatorType.CoppockCurve,
                IndicatorType.KST, IndicatorType.ElderForceIndex,
                IndicatorType.EOM, IndicatorType.BOP, IndicatorType.ReversalEvidence, IndicatorType.ReversalContext,
                IndicatorType.AwesomeOscillator,
                IndicatorType.AccelerationOscillator,
                IndicatorType.ChaikinOscillator, IndicatorType.DeMarker,
                IndicatorType.ElderRay, IndicatorType.ElderImpulse,
                IndicatorType.MassIndex, IndicatorType.PsychologicalLine,
                IndicatorType.MaDeviationRate, IndicatorType.QStick,
                IndicatorType.StructuralDtw, IndicatorType.FrechetOscillator,
                IndicatorType.TSI, IndicatorType.StochRSI
            }, "Indicator", "ScreenerGroup_Oscillator"),

            new("Volume", new[]
            {
                IndicatorType.OBV, IndicatorType.VWAP,
                IndicatorType.ADL, IndicatorType.CMF, IndicatorType.MFI,
                IndicatorType.ForceIndex, IndicatorType.NegativeVolumeIndex,
                IndicatorType.PVI, IndicatorType.VolumeMA,
                IndicatorType.VolumeROC, IndicatorType.VPT,
                IndicatorType.PVT, IndicatorType.AnchoredVWAP,
                IndicatorType.RollingVWAP,
                IndicatorType.Volume, IndicatorType.AmihudIlliquidity, IndicatorType.LiquidityMap,
                IndicatorType.KylesLambda, IndicatorType.KVO
            }, "Indicator", "ScreenerGroup_Volume"),

            new("Volatility", new[]
            {
                IndicatorType.BB, IndicatorType.ATR, IndicatorType.NATR,
                IndicatorType.Keltner, IndicatorType.Donchian,
                IndicatorType.StandardDeviation, IndicatorType.HistoricalVolatility,
                IndicatorType.Envelope, IndicatorType.ChaikinVolatility,
                IndicatorType.UlcerIndex, IndicatorType.BandWidth,
                IndicatorType.BollingerBandsRatio, IndicatorType.YangZhangVolatility,
                IndicatorType.ChoppinessIndex, IndicatorType.WilliamsVixFix,
                IndicatorType.GarmanKlassVolatility, IndicatorType.RviVolatility,
                IndicatorType.Highest, IndicatorType.Lowest, IndicatorType.ExpectedMove,
                IndicatorType.TrueHigh, IndicatorType.TrueLow, IndicatorType.TrueRange,
                IndicatorType.ParkinsonVolatility, IndicatorType.RogersSatchellVolatility,
                IndicatorType.HarRv,
                // Statistical functions plan R4: nearest siblings Parkinson, Rogers-Satchell, HAR-RV (volatility estimators of a window of returns).
                IndicatorType.DownsideDeviation, IndicatorType.BipowerVariation,
                // Statistical functions plan R7: nearest siblings Donchian and Bollinger Bands (a channel of the window prices).
                IndicatorType.QuantileBands,
                // DSL expansion run I-1: nearest sibling UlcerIndex (a drawdown measure of a window of prices).
                IndicatorType.RollingMaxDrawdown
            }, "Indicator", "ScreenerGroup_Volatility"),

            new("Math", new[]
            {
                IndicatorType.LinearRegression, IndicatorType.RegressionSlope,
                IndicatorType.Correlation, IndicatorType.CrossCorrelation,
                IndicatorType.CrossTickerDtw, IndicatorType.PACF, IndicatorType.RankCorrelation,
                IndicatorType.ZScore, IndicatorType.FourierTransform,
                IndicatorType.FFTCycle, IndicatorType.HilbertTransform, IndicatorType.CausalHaar, IndicatorType.CalendarReturns, IndicatorType.CalendarMarginals,
                IndicatorType.IFFTInstantaneousPhase, IndicatorType.IFFTInstantaneousAmplitude,
                IndicatorType.IFFTBandPassFilter, IndicatorType.PolarAmplitudeRatio,
                IndicatorType.PolarPhase, IndicatorType.PolarCycleAngularFrequency,
                IndicatorType.Egarch, IndicatorType.Garch11, IndicatorType.HurstExponent, IndicatorType.Entropy,
                IndicatorType.WilderSmoothing,
                IndicatorType.Variance, IndicatorType.VaR, IndicatorType.CVaR,
                IndicatorType.HiddenMarkovModel, IndicatorType.ARIMA, IndicatorType.Bocpd,
                // The two-symbol indicators the Screener evaluates besides Correlation (see ScreenerIndicatorEligibility); the Backtest does not offer them.
                IndicatorType.RollingBeta, IndicatorType.RollingAlpha, IndicatorType.RollingRSquared,
                IndicatorType.CointegrationSpread, IndicatorType.PairRatio, IndicatorType.PairSpread, IndicatorType.Ratiocator,
                IndicatorType.GrangerCausality, IndicatorType.JohansenCointegration,
                IndicatorType.MansfieldRS, IndicatorType.McClellanOscillator, IndicatorType.MarketBreadth,
                // Statistics of a window of returns (statistical functions plan R3): nearest siblings Hurst, Entropy, PACF, Variance, VaR.
                IndicatorType.SkewnessKurtosis, IndicatorType.Skewness, IndicatorType.Kurtosis, IndicatorType.JarqueBera, IndicatorType.LjungBoxQ, IndicatorType.ReturnHistogram,
                // Statistical functions plan R5: nearest sibling CointegrationSpread (augmented Dickey-Fuller test).
                IndicatorType.ADFStationarity,
                // Statistical functions plan R6: nearest sibling HurstExponent (its VarianceRatio series).
                IndicatorType.VarianceRatio,
                // Statistical functions plan R7: nearest siblings LinearRegression (robust line) and VaR / CVaR (Cornish-Fisher VaR).
                IndicatorType.TheilSenRegression, IndicatorType.CornishFisherVaR,
                // DSL expansion run I-1: nearest siblings ADFStationarity (KPSS, the opposite null hypothesis) and CornishFisherVaR (rolling Sharpe ratio of a window of returns).
                IndicatorType.KpssStationarity, IndicatorType.RollingSharpe,
                // DSL expansion run I-2: the two-symbol statistics of returns next to the other two-symbol indicators (RollingBeta, RollingAlpha); the Screener evaluates them (see ScreenerIndicatorEligibility).
                IndicatorType.TreynorRatio, IndicatorType.InformationRatio, IndicatorType.TrackingError, IndicatorType.RollingCovariance,
                // DSL expansion run I-4: nearest sibling LinearRegression (a polynomial and a nonlinear curve of the window).
                IndicatorType.PolynomialRegression, IndicatorType.NonlinearRegression,
                // DSL expansion run I-5: nearest siblings JarqueBera, LjungBoxQ and VarianceRatio (tests of a window of returns).
                IndicatorType.OneSampleTTest, IndicatorType.TwoSampleTTest, IndicatorType.KsTwoSampleTest, IndicatorType.MannWhitneyUTest, IndicatorType.KlDivergence
            }, "Indicator", "ScreenerGroup_Math"),

            new("Chart", new[]
            {
                IndicatorType.PivotPointsAdvanced, IndicatorType.ClassicPivotPoints,
                IndicatorType.MurreyMath, IndicatorType.ZigZag,
                IndicatorType.Renko, IndicatorType.RenkoChart,
                IndicatorType.RenkoOverlay, IndicatorType.Kagi,
                IndicatorType.KagiChart, IndicatorType.KagiOverlay,
                IndicatorType.PointAndFigure, IndicatorType.PointAndFigureChart,
                IndicatorType.PointAndFigureOverlay, IndicatorType.ThreeLineBreak,
                IndicatorType.DarvasBox,
                IndicatorType.DarvasBoxSignal, IndicatorType.VortexSignal,
                IndicatorType.MarketStructureShift, IndicatorType.VolumeProfileLevels
            }, "Indicator", "ScreenerGroup_Chart"),

            // === Chart Pattern Flag Indicator Groups (6 categories backed by SSoT PatternFlagIndicatorCatalog, MP V2-11) ===
            CreatePatternFlagGroup(CoreIndicatorCategory.PatternRecognition, ScreenerGroupNames.PatternRecognition, "ScreenerGroup_PatternRecognition"),
            CreatePatternFlagGroup(CoreIndicatorCategory.MarketStructure, ScreenerGroupNames.MarketStructure, "ScreenerGroup_MarketStructure"),
            CreatePatternFlagGroup(CoreIndicatorCategory.Harmonic, ScreenerGroupNames.Harmonic, "ScreenerGroup_Harmonic"),
            CreatePatternFlagGroup(CoreIndicatorCategory.TradingRules, ScreenerGroupNames.TradingRules, "ScreenerGroup_TradingRules"),
            CreatePatternFlagGroup(CoreIndicatorCategory.WaveTheory, ScreenerGroupNames.WaveTheory, "ScreenerGroup_WaveTheory"),
            CreatePatternFlagGroup(CoreIndicatorCategory.CandlestickPatterns, ScreenerGroupNames.CandlestickPatterns, "ScreenerGroup_CandlestickPatterns"),

            // === Column Customization Groups ===
            new("Basic", System.Array.Empty<IndicatorType>(), "Column", "ScreenerGroup_Basic"),
            new("Price/Volume", System.Array.Empty<IndicatorType>(), "Column", "ScreenerGroup_PriceVolume"),
            new("Valuation", System.Array.Empty<IndicatorType>(), "Column", "ScreenerGroup_Valuation"),
            new("Profitability", System.Array.Empty<IndicatorType>(), "Column", "ScreenerGroup_Profitability"),
            new("Financial Health", System.Array.Empty<IndicatorType>(), "Column", "ScreenerGroup_FinancialHealth")
        };
    }

    private static ScreenerIndicatorGroup CreatePatternFlagGroup(CoreIndicatorCategory category, string groupName, string localizationKey)
    {
        IEnumerable<IndicatorType> types = PatternFlagIndicatorCatalog.Rows
            .Where(row => row.Category == category)
            .Select(row => row.Type);

        if (category == CoreIndicatorCategory.PatternRecognition)
        {
            types = types.Concat(Indicators.Ohlcv.CoreBoundaryPatternIndicatorBase.OrderedTypes)
                .Append(IndicatorType.SpreadVolumeEvidence);
        }
        else if (category == CoreIndicatorCategory.MarketStructure)
        {
            types = types.Append(IndicatorType.StructureConfluence)
                .Append(IndicatorType.OrderedStructureEvidence);
        }

        return new(groupName, types.ToArray(), "Indicator", localizationKey);
    }
}
