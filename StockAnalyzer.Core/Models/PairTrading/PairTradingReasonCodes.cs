#nullable enable

using System;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.PairTrading;

/// <summary>
/// Closed ASCII UPPER_SNAKE_CASE reason code catalog for Phase 2 HonestValue diagnostics.
/// </summary>
public static class PairTradingReasonCodes
{
    // Unassessed (44)
    public const string InsufficientSample = "INSUFFICIENT_SAMPLE";
    public const string NonFiniteInput = "NON_FINITE_INPUT";
    public const string ZeroVariance = "ZERO_VARIANCE";
    public const string ZeroResidualVariance = "ZERO_RESIDUAL_VARIANCE";
    public const string NumericOverflow = "NUMERIC_OVERFLOW";
    public const string PriceReconstructionFailed = "PRICE_RECONSTRUCTION_FAILED";
    public const string MissingObservation = "MISSING_OBSERVATION";
    public const string KalmanInitSingular = "KALMAN_INIT_SINGULAR";
    public const string KalmanStateDiverged = "KALMAN_STATE_DIVERGED";
    public const string KalmanMleNonConvergent = "KALMAN_MLE_NON_CONVERGENT";
    public const string InsufficientRollingWindow = "INSUFFICIENT_ROLLING_WINDOW";
    public const string SingularRollingWindow = "SINGULAR_ROLLING_WINDOW";
    public const string MarketBetaNeutralInfeasible = "MARKET_BETA_NEUTRAL_INFEASIBLE";
    public const string NonMeanRevertingPhi = "NON_MEAN_REVERTING_PHI";
    public const string OscillatoryNegativePhi = "OSCILLATORY_NEGATIVE_PHI";
    public const string NearUnitRootPhi = "NEAR_UNIT_ROOT_PHI";
    public const string InsufficientSampleForOuExtended = "INSUFFICIENT_SAMPLE_FOR_OU_EXTENDED";
    public const string DfaInsufficientOrFlatSeries = "DFA_INSUFFICIENT_OR_FLAT_SERIES";
    public const string CusumSqDegenerateRecursiveResiduals = "CUSUMSQ_DEGENERATE_RECURSIVE_RESIDUALS";
    public const string GregoryHansenSampleOutOfRange = "GREGORY_HANSEN_SAMPLE_OUT_OF_RANGE";
    public const string InvalidOuParameters = "INVALID_OU_PARAMETERS";
    public const string BertramCostExceedsDomain = "BERTRAM_COST_EXCEEDS_DOMAIN";
    public const string OptimalThresholdNonConvergent = "OPTIMAL_THRESHOLD_NON_CONVERGENT";
    public const string BertramThresholdOutOfFsmBounds = "BERTRAM_THRESHOLD_OUT_OF_FSM_BOUNDS";
    public const string TrialCountRequired = "TRIAL_COUNT_REQUIRED";
    public const string TrialSharpeVarianceRequired = "TRIAL_SHARPE_VARIANCE_REQUIRED";
    public const string ZeroTrialsSharpeVariance = "ZERO_TRIALS_SHARPE_VARIANCE";
    public const string ZeroOrInsufficientReturnVariance = "ZERO_OR_INSUFFICIENT_RETURN_VARIANCE";
    public const string InvalidDsrDenominator = "INVALID_DSR_DENOMINATOR";
    public const string InsufficientPlaceboUniverse = "INSUFFICIENT_PLACEBO_UNIVERSE";
    public const string ObservedSharpeUnassessed = "OBSERVED_SHARPE_UNASSESSED";
    public const string InsufficientValidPlaceboRuns = "INSUFFICIENT_VALID_PLACEBO_RUNS";
    public const string InsufficientWalkForwardWindows = "INSUFFICIENT_WALK_FORWARD_WINDOWS";
    public const string InsufficientObservationsForRegimeSplit = "INSUFFICIENT_OBSERVATIONS_FOR_REGIME_SPLIT";
    public const string DegenerateVolatilityRegimes = "DEGENERATE_VOLATILITY_REGIMES";
    public const string NoCompletedTrades = "NO_COMPLETED_TRADES";
    public const string NonPositivePreTransactionPnl = "NON_POSITIVE_PRE_TRANSACTION_PNL";
    public const string JohansenInsufficientDof = "JOHANSEN_INSUFFICIENT_DOF";
    public const string SingularCovarianceMatrix = "SINGULAR_COVARIANCE_MATRIX";
    public const string EigenvalueOutOfDomain = "EIGENVALUE_OUT_OF_DOMAIN";
    public const string CollinearSeries = "COLLINEAR_SERIES";
    public const string ZeroVarianceAsset = "ZERO_VARIANCE_ASSET";
    public const string CollinearFactors = "COLLINEAR_FACTORS";
    public const string NoActivePositions = "NO_ACTIVE_POSITIONS";

    // NotApplicable (5)
    public const string GregoryHansenNotRequested = "GREGORY_HANSEN_NOT_REQUESTED";
    public const string BertramRequiresLogPriceResidual = "BERTRAM_REQUIRES_LOG_PRICE_RESIDUAL";
    public const string PlaceboNotRequested = "PLACEBO_NOT_REQUESTED";
    public const string CostDependentThresholdNonMonotonic = "COST_DEPENDENT_THRESHOLD_NON_MONOTONIC";
    public const string MultivariateNotRequested = "MULTIVARIATE_NOT_REQUESTED";

    // Parameterized (4)
    public const string KalmanParameterizedQr = "KALMAN_PARAMETERIZED_QR";
    public const string DsrSingleTrialPsrEquivalent = "DSR_SINGLE_TRIAL_PSR_EQUIVALENT";
    public const string DsrFromParameterizedTrialCount = "DSR_FROM_PARAMETERIZED_TRIAL_COUNT";
    public const string EstimatedFromParameterizedBorrowRate = "ESTIMATED_FROM_PARAMETERIZED_BORROW_RATE";

    // Unacquired (2)
    public const string SymbolDataUnacquired = "SYMBOL_DATA_UNACQUIRED";
    public const string BorrowRateDataUnacquired = "BORROW_RATE_DATA_UNACQUIRED";

    public static ImmutableHashSet<string> UnassessedCodes { get; } = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        InsufficientSample,
        NonFiniteInput,
        ZeroVariance,
        ZeroResidualVariance,
        NumericOverflow,
        PriceReconstructionFailed,
        MissingObservation,
        KalmanInitSingular,
        KalmanStateDiverged,
        KalmanMleNonConvergent,
        InsufficientRollingWindow,
        SingularRollingWindow,
        MarketBetaNeutralInfeasible,
        NonMeanRevertingPhi,
        OscillatoryNegativePhi,
        NearUnitRootPhi,
        InsufficientSampleForOuExtended,
        DfaInsufficientOrFlatSeries,
        CusumSqDegenerateRecursiveResiduals,
        GregoryHansenSampleOutOfRange,
        InvalidOuParameters,
        BertramCostExceedsDomain,
        OptimalThresholdNonConvergent,
        BertramThresholdOutOfFsmBounds,
        TrialCountRequired,
        TrialSharpeVarianceRequired,
        ZeroTrialsSharpeVariance,
        ZeroOrInsufficientReturnVariance,
        InvalidDsrDenominator,
        InsufficientPlaceboUniverse,
        ObservedSharpeUnassessed,
        InsufficientValidPlaceboRuns,
        InsufficientWalkForwardWindows,
        InsufficientObservationsForRegimeSplit,
        DegenerateVolatilityRegimes,
        NoCompletedTrades,
        NonPositivePreTransactionPnl,
        JohansenInsufficientDof,
        SingularCovarianceMatrix,
        EigenvalueOutOfDomain,
        CollinearSeries,
        ZeroVarianceAsset,
        CollinearFactors,
        NoActivePositions);

    public static ImmutableHashSet<string> NotApplicableCodes { get; } = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        GregoryHansenNotRequested,
        BertramRequiresLogPriceResidual,
        PlaceboNotRequested,
        CostDependentThresholdNonMonotonic,
        MultivariateNotRequested);

    public static ImmutableHashSet<string> ParameterizedCodes { get; } = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        KalmanParameterizedQr,
        DsrSingleTrialPsrEquivalent,
        DsrFromParameterizedTrialCount,
        EstimatedFromParameterizedBorrowRate);

    public static ImmutableHashSet<string> UnacquiredCodes { get; } = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        SymbolDataUnacquired,
        BorrowRateDataUnacquired);

    public static ImmutableArray<string> All { get; } = ImmutableArray.Create(
        InsufficientSample,
        NonFiniteInput,
        ZeroVariance,
        ZeroResidualVariance,
        NumericOverflow,
        PriceReconstructionFailed,
        MissingObservation,
        KalmanInitSingular,
        KalmanStateDiverged,
        KalmanMleNonConvergent,
        InsufficientRollingWindow,
        SingularRollingWindow,
        MarketBetaNeutralInfeasible,
        NonMeanRevertingPhi,
        OscillatoryNegativePhi,
        NearUnitRootPhi,
        InsufficientSampleForOuExtended,
        DfaInsufficientOrFlatSeries,
        CusumSqDegenerateRecursiveResiduals,
        GregoryHansenSampleOutOfRange,
        InvalidOuParameters,
        BertramCostExceedsDomain,
        OptimalThresholdNonConvergent,
        BertramThresholdOutOfFsmBounds,
        TrialCountRequired,
        TrialSharpeVarianceRequired,
        ZeroTrialsSharpeVariance,
        ZeroOrInsufficientReturnVariance,
        InvalidDsrDenominator,
        InsufficientPlaceboUniverse,
        ObservedSharpeUnassessed,
        InsufficientValidPlaceboRuns,
        InsufficientWalkForwardWindows,
        InsufficientObservationsForRegimeSplit,
        DegenerateVolatilityRegimes,
        NoCompletedTrades,
        NonPositivePreTransactionPnl,
        JohansenInsufficientDof,
        SingularCovarianceMatrix,
        EigenvalueOutOfDomain,
        CollinearSeries,
        ZeroVarianceAsset,
        CollinearFactors,
        NoActivePositions,
        GregoryHansenNotRequested,
        BertramRequiresLogPriceResidual,
        PlaceboNotRequested,
        CostDependentThresholdNonMonotonic,
        MultivariateNotRequested,
        KalmanParameterizedQr,
        DsrSingleTrialPsrEquivalent,
        DsrFromParameterizedTrialCount,
        EstimatedFromParameterizedBorrowRate,
        SymbolDataUnacquired,
        BorrowRateDataUnacquired);
}
