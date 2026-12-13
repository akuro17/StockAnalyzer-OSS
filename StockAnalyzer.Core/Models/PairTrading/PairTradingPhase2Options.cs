#nullable enable

using System;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.PairTrading;

/// <summary>
/// Hedge ratio estimation strategy for pair spread construction and backtesting.
/// </summary>
public enum HedgeEstimationMethod
{
    StaticFormationOls = 0,
    KalmanFilter2State = 1,
    RollingOls = 2,
    RollingTls = 3,
}

/// <summary>
/// Nested configuration for dynamic hedge ratio estimation and deadband rebalancing.
/// </summary>
public sealed record HedgeModelOptions
{
    public HedgeEstimationMethod Method { get; init; } = HedgeEstimationMethod.StaticFormationOls;

    public double KalmanDelta { get; init; } = PairTradingDefaults.DefaultKalmanDelta;

    public double? KalmanObservationVarianceOverride { get; init; }

    /// <summary>
    /// Optional explicit scalar process variance override for the 2-state Kalman filter.
    /// When specified, this value takes precedence over <see cref="KalmanDelta"/> and sets
    /// the state transition covariance matrix to Q = q_override * I_2.
    /// </summary>
    public double? KalmanProcessVarianceOverride { get; init; }

    public bool UseFormationMle { get; init; }

    public int RollingWindow { get; init; } = PairTradingDefaults.DefaultRollingHedgeWindow;

    public double? RebalanceDeadband { get; init; }
}

/// <summary>
/// Mathematical definition of the pair spread series.
/// </summary>
public enum SpreadFormulaType
{
    LogPriceResidual = 0,
    PriceLevelResidual = 1,
    PriceRatio = 2,
    SimplePriceDifference = 3,
}

/// <summary>
/// Z-score normalization method applied to the pair spread.
/// </summary>
public enum ZScoreMethodType
{
    StrictlyLagged = 0,
    FormationStatic = 1,
    OuSScore = 2,
}

/// <summary>
/// Position sizing neutrality criterion across the two pair legs.
/// </summary>
public enum NeutralizationMode
{
    CointegrationRatioNeutral = 0,
    DollarNeutral = 1,
    MarketBetaNeutral = 2,
}

/// <summary>
/// Nested configuration for spread formula, Z-score method, and neutralization mode.
/// </summary>
public sealed record SpreadModelOptions
{
    public SpreadFormulaType Formula { get; init; } = SpreadFormulaType.LogPriceResidual;

    public ZScoreMethodType ZScoreMethod { get; init; } = ZScoreMethodType.StrictlyLagged;

    public NeutralizationMode Neutralization { get; init; } = NeutralizationMode.CointegrationRatioNeutral;

    public string? BenchmarkSymbol { get; init; }
}

/// <summary>
/// Nested configuration for optional rolling regime-break monitors during backtesting.
/// </summary>
public sealed record RegimeMonitorOptions
{
    public bool EnableBetaDriftMonitor { get; init; }

    public double BetaDriftThreshold { get; init; } = PairTradingDefaults.DefaultBetaDriftThreshold;

    public bool EnableRollingEgMonitor { get; init; }

    public int RollingEgWindow { get; init; } = PairTradingDefaults.DefaultRollingEgWindow;

    public double RollingEgPValueThreshold { get; init; } = PairTradingDefaults.DefaultRollingEgPValueThreshold;

    public bool EnableRollingOuMonitor { get; init; }

    public int RollingOuWindow { get; init; } = PairTradingDefaults.DefaultRollingOuWindow;

    public int DebounceDays { get; init; } = PairTradingDefaults.DefaultRegimeDebounceDays;
}

/// <summary>
/// Trading-day annualization basis for performance ratios and turnover.
/// </summary>
public enum AnnualizationMode
{
    Fixed252 = 0,
    MarketProfile = 1,
}

/// <summary>
/// Day-count convention for short-borrow fee accrual.
/// </summary>
public enum BorrowDayCountBasis
{
    TradingDays252 = 0,
    CalendarDays365 = 1,
}

/// <summary>
/// Residual orientation policy when bidirectional Engle-Granger selects XOnY.
/// </summary>
public enum EgResidualDirectionPolicy
{
    ForceYOnX = 0,
    FollowSelectedDirection = 1,
}

/// <summary>
/// Nested configuration for market-specific annualization, borrow accrual, and dividend withholding.
/// </summary>
public sealed record MarketConventionsOptions
{
    public AnnualizationMode AnnualizationMode { get; init; } = AnnualizationMode.Fixed252;

    public BorrowDayCountBasis BorrowDayCountBasis { get; init; } = BorrowDayCountBasis.TradingDays252;

    public decimal DividendWithholdingFactor { get; init; } = PairTradingDefaults.DefaultDividendWithholdingFactor;
}

/// <summary>
/// Theoretical optimal entry/exit threshold objective (Bertram 2010).
/// </summary>
public enum OptimalThresholdMethod
{
    None = 0,
    BertramExpectedReturn = 1,
    BertramSharpe = 2,
}

/// <summary>
/// Nested configuration for Bertram (2010) optimal threshold diagnostics and causal application.
/// </summary>
public sealed record OptimalThresholdOptions
{
    public OptimalThresholdMethod Method { get; init; } = OptimalThresholdMethod.None;

    public bool ApplyCausallyToBacktest { get; init; }

    public double? OneWayCostBpsOverride { get; init; }

    public double? RiskFreeRateAnnualPercentOverride { get; init; }
}

/// <summary>
/// Lag-order selection information criterion for ADF and Engle-Granger tests.
/// </summary>
public enum InformationCriterionMode
{
    Aic = 0,
    Bic = 1,
}

/// <summary>
/// Deterministic trend specification for unit-root and cointegration tests.
/// </summary>
public enum DeterministicTrendMode
{
    Constant = 0,
    ConstantAndTrend = 1,
}

/// <summary>
/// Structural break model specification for Gregory-Hansen (1996) cointegration testing.
/// </summary>
public enum GregoryHansenModelType
{
    LevelShift = 0,
    LevelShiftWithTrend = 1,
    RegimeShift = 2,
}

/// <summary>
/// Nested configuration for auxiliary statistical and structural-break diagnostics.
/// </summary>
public sealed record AuxiliaryTestsOptions
{
    public InformationCriterionMode InformationCriterion { get; init; } = InformationCriterionMode.Aic;

    public DeterministicTrendMode DeterministicTrend { get; init; } = DeterministicTrendMode.Constant;

    public bool IncludeKpssTrend { get; init; }

    public bool IncludeVarianceRatio { get; init; }

    public ImmutableArray<int> VarianceRatioLags { get; init; } = ImmutableArray<int>.Empty;

    public bool IncludeDfaHurst { get; init; }

    public bool IncludeCusumSq { get; init; }

    public bool IncludeChowTest { get; init; }

    public DateOnly? ChowBreakDate { get; init; }

    public bool IncludeGregoryHansen { get; init; }

    public GregoryHansenModelType GregoryHansenModel { get; init; } = GregoryHansenModelType.LevelShift;
}

/// <summary>
/// Single trailing bar in a pair spread diagnostic time series.
/// </summary>
public sealed record PairSpreadSeriesBar(
    DateOnly TradingDate,
    HonestValue<double?> SpreadValue,
    HonestValue<double?> ZScore,
    HonestValue<double?> HedgeRatio);

/// <summary>
/// Lo-MacKinlay variance ratio test result for a single aggregation horizon q.
/// </summary>
public sealed record VarianceRatioTestResult(
    int LagQ,
    HonestValue<double?> VarianceRatio,
    HonestValue<double?> ZStatistic,
    HonestValue<double?> PValue,
    int SampleSize);

/// <summary>
/// Detrended Fluctuation Analysis (DFA) Hurst exponent diagnostic result on differenced spread.
/// </summary>
public sealed record DfaHurstResult(
    HonestValue<double?> Exponent,
    int SampleSize);

/// <summary>
/// Brown-Durbin-Evans recursive-residual CUSUMSQ structural stability test result.
/// </summary>
public sealed record CusumSqResult(
    HonestValue<double?> MaxStatistic,
    HonestValue<double?> CriticalValue5Percent,
    bool RejectsStabilityAt5Percent,
    int SampleSize);

/// <summary>
/// Chow F-test structural break diagnostic at a specified or midpoint split index.
/// </summary>
public sealed record ChowTestResult(
    DateOnly? BreakDate,
    int BreakIndex,
    HonestValue<double?> FStatistic,
    HonestValue<double?> PValue,
    bool RejectsStabilityAt5Percent,
    int SampleSize);

/// <summary>
/// Gregory-Hansen (1996) residual-based cointegration test with endogenous structural break.
/// </summary>
public sealed record GregoryHansenResult(
    GregoryHansenModelType Model,
    HonestValue<double?> MinAdfStatistic,
    DateOnly? EstimatedBreakDate,
    int? EstimatedBreakIndex,
    int SelectedLag,
    HonestValue<double?> CriticalValue5Percent,
    bool RejectsNullAt5Percent,
    int SampleSize);

/// <summary>
/// Container for optional Phase 2 auxiliary statistical and structural-break diagnostics.
/// </summary>
public sealed record PairAuxiliaryTestsResult
{
    public KpssResult? KpssTrend { get; init; }

    public ImmutableArray<VarianceRatioTestResult> VarianceRatios { get; init; } =
        ImmutableArray<VarianceRatioTestResult>.Empty;

    public DfaHurstResult? DfaHurst { get; init; }

    public CusumSqResult? CusumSq { get; init; }

    public ChowTestResult? ChowTest { get; init; }

    public GregoryHansenResult? GregoryHansen { get; init; }
}

/// <summary>
/// Bertram (2010) symmetric optimal trading threshold solution for an OU log-price spread.
/// </summary>
public sealed record BertramThresholdResult(
    OptimalThresholdMethod Method,
    HonestValue<double?> OptimalEntryZ,
    HonestValue<double?> OptimalExitZ,
    HonestValue<double?> ExpectedTradeDurationDays,
    HonestValue<double?> ExpectedObjectiveValue,
    HonestValue<double?> DimensionlessCost,
    ImmutableArray<string> Warnings);

/// <summary>
/// Extended backtest diagnostics covering holding duration, drawdown duration, utilization, and tail loss.
/// </summary>
public sealed record PairBacktestExtendedMetrics(
    HonestValue<double?> AvgHoldingDays,
    HonestValue<int?> MddDurationDays,
    HonestValue<double?> CapitalUtilization,
    HonestValue<decimal?> WorstTradePnl,
    HonestValue<double?> WorstDailyReturn,
    HonestValue<double?> Cvar95DailyReturn);
