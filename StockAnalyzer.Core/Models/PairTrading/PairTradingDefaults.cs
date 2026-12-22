#nullable enable

using System;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.PairTrading;

/// <summary>
/// Single source of truth for pair-trading default parameters, hard bounds,
/// and deterministic parameter validation rules across Phase 1 and Phase 2.
/// </summary>
public static class PairTradingDefaults
{
    public const int DefaultZScoreWindow = 20;
    public const int MinZScoreWindow = 5;
    public const int MaxZScoreWindow = 252;

    public const double DefaultEntryZ = 2.0;
    public const double DefaultExitZ = 0.5;
    public const double DefaultStopZ = 3.5;
    public const double DefaultBiasZ = 1.0;

    public const int DefaultCooldownTradingDays = 5;
    public const int MinCooldownTradingDays = 0;
    public const int MaxCooldownTradingDays = 60;

    public const double DefaultMaxLotErrorRatio = 0.05;
    public const double MaxAllowedLotErrorRatio = 0.50;

    public const int DefaultMaxLotStepDownSteps = 10;
    public const int MinLotStepDownSteps = 0;
    public const int MaxLotStepDownSteps = 50;

    public const decimal DefaultAllocatedGrossCapital = 2_000_000m;

    public const double DefaultOneWayCostBps = 15.0;
    public const double DefaultAnnualBorrowRatePercent = 3.0;

    public static ImmutableArray<double> SensitivityOneWayCostBps { get; } =
        ImmutableArray.Create(5.0, 15.0, 35.0);

    public static ImmutableArray<double> SensitivityAnnualBorrowRatesPercent { get; } =
        ImmutableArray.Create(1.0, 3.0, 10.0);

    public const double DefaultBhFdrAlpha = 0.05;

    public const int DefaultEngleGrangerMaxSampleSize = 1500;
    public const int MinEngleGrangerSampleSize = 30;
    public const int MaxEngleGrangerSampleSize = 1500;
    public const int DefaultEngleGrangerMaxLagCap = 24;

    public const int DefaultJohansenArDiffLags = 1;
    public const int MinJohansenArDiffLags = 1;
    public const int MaxJohansenArDiffLags = 10;
    public const int JohansenDeterministicOrder = 0;

    public const int DefaultFormationLookbackDays = 252;
    public const int DefaultTradingPeriodDays = 63;
    public const int DefaultMaxHoldingTradingDays = 40;

    // Promoted from PairTradingService and Phase 2 shared domain bounds.
    public const double MaxAllowedMissingRatio = 0.05;
    public const int MaxAllowedConsecutiveMissingDays = 3;
    public const int MinRiskLookbackDays = 30;
    public const int MaxStoredCandidatesPerHandle = 500;

    public const int JpxTseTradingDaysPerYear = 245;
    public const int UsEquitiesTradingDaysPerYear = 252;
    public const decimal CalendarDaysPerYear = 365m;

    public const decimal DefaultDividendWithholdingFactor = 1.00m;
    public const decimal JpxCreditDividendWithholdingFactor = 0.84685m;

    public const double DefaultKalmanDelta = 1e-4;
    public const double MinKalmanDelta = 1e-9;
    public const double MaxKalmanDelta = 1e-1;

    public const int DefaultRollingHedgeWindow = 60;
    public const int MinRollingHedgeWindow = 20;
    public const int MaxRollingHedgeWindow = 504;

    public const double DefaultRebalanceDeadband = 0.10;
    public const double MaxRebalanceDeadband = 1.0;

    public const int DefaultRegimeDebounceDays = 3;
    public const int MinRegimeDebounceDays = 1;
    public const int MaxRegimeDebounceDays = 20;

    public const double DefaultBetaDriftThreshold = 0.50;
    public const double MinBetaDriftThreshold = 0.05;
    public const double MaxBetaDriftThreshold = 5.0;

    public const int DefaultRollingEgWindow = 126;
    public const int MinRollingEgWindow = 30;
    public const int MaxRollingEgWindow = 504;
    public const double DefaultRollingEgPValueThreshold = 0.10;
    public const double MaxRollingEgPValueThreshold = 0.50;

    public const int DefaultRollingOuWindow = 63;
    public const int MinRollingOuWindow = 20;
    public const int MaxRollingOuWindow = 252;

    public const int DefaultGregoryHansenMaxLag = 12;
    public const int MinGregoryHansenSampleSize = 50;

    public const int DefaultMaxJohansenAssets = 5;
    public const int DefaultMaxPcaAssets = 20;
    public const int DefaultMaxPortfolioNettingPairs = 20;
    public const int DefaultPlaceboIterations = 50;
    public const int MinPlaceboUniversePairs = 6;
    public const int MinValidPlaceboRuns = 6;
    public const int MaxDsrTrialCount = 1_000_000_000;

    public static void ValidateZThresholds(double entryZ, double exitZ, double stopZ, double biasZ)
    {
        EnsureFinite(entryZ, nameof(entryZ));
        EnsureFinite(exitZ, nameof(exitZ));
        EnsureFinite(stopZ, nameof(stopZ));
        EnsureFinite(biasZ, nameof(biasZ));

        if (exitZ < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(exitZ),
                exitZ,
                "Exit Z-score threshold must be non-negative.");
        }

        if (biasZ <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(biasZ),
                biasZ,
                "Bias watch Z-score threshold must be strictly positive.");
        }

        if (entryZ <= exitZ)
        {
            throw new ArgumentOutOfRangeException(
                nameof(entryZ),
                entryZ,
                "Entry Z-score threshold must be strictly greater than exitZ.");
        }

        if (entryZ <= biasZ)
        {
            throw new ArgumentOutOfRangeException(
                nameof(entryZ),
                entryZ,
                "Entry Z-score threshold must be strictly greater than biasZ.");
        }

        if (stopZ <= entryZ)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stopZ),
                stopZ,
                "Stop Z-score threshold must be strictly greater than entryZ.");
        }
    }

    public static void ValidateZScoreWindow(int window)
    {
        if (window < MinZScoreWindow || window > MaxZScoreWindow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(window),
                window,
                $"Z-score window must be between {MinZScoreWindow} and {MaxZScoreWindow}.");
        }
    }

    public static void ValidateCooldownDays(int cooldownDays)
    {
        if (cooldownDays < MinCooldownTradingDays || cooldownDays > MaxCooldownTradingDays)
        {
            throw new ArgumentOutOfRangeException(
                nameof(cooldownDays),
                cooldownDays,
                $"Cooldown trading days must be between {MinCooldownTradingDays} and {MaxCooldownTradingDays}.");
        }
    }

    public static void ValidateLotParameters(double maxLotErrorRatio, int maxStepDownSteps)
    {
        EnsureFinite(maxLotErrorRatio, nameof(maxLotErrorRatio));

        if (maxLotErrorRatio <= 0.0 || maxLotErrorRatio > MaxAllowedLotErrorRatio)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxLotErrorRatio),
                maxLotErrorRatio,
                $"Maximum lot error ratio must be in (0, {MaxAllowedLotErrorRatio}].");
        }

        if (maxStepDownSteps < MinLotStepDownSteps || maxStepDownSteps > MaxLotStepDownSteps)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxStepDownSteps),
                maxStepDownSteps,
                $"Maximum lot step-down steps must be between {MinLotStepDownSteps} and {MaxLotStepDownSteps}.");
        }
    }

    public static void ValidateCostParameters(double oneWayCostBps, double annualBorrowRatePercent)
    {
        EnsureFinite(oneWayCostBps, nameof(oneWayCostBps));
        EnsureFinite(annualBorrowRatePercent, nameof(annualBorrowRatePercent));

        if (oneWayCostBps < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(oneWayCostBps),
                oneWayCostBps,
                "One-way transaction cost in basis points must be non-negative.");
        }

        if (annualBorrowRatePercent < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(annualBorrowRatePercent),
                annualBorrowRatePercent,
                "Annual borrow rate percentage must be non-negative.");
        }
    }

    public static void ValidateBhFdrAlpha(double alpha)
    {
        EnsureFinite(alpha, nameof(alpha));

        if (alpha <= 0.0 || alpha >= 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(alpha),
                alpha,
                "BH-FDR alpha must lie strictly in (0, 1).");
        }
    }

    public static void ValidateEngleGrangerSampleSize(int sampleSize)
    {
        if (sampleSize < MinEngleGrangerSampleSize || sampleSize > MaxEngleGrangerSampleSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleSize),
                sampleSize,
                $"Engle-Granger sample size must be between {MinEngleGrangerSampleSize} and {MaxEngleGrangerSampleSize}.");
        }
    }

    public static void ValidateJohansenArDiffLags(int arDiffLags)
    {
        if (arDiffLags < MinJohansenArDiffLags || arDiffLags > MaxJohansenArDiffLags)
        {
            throw new ArgumentOutOfRangeException(
                nameof(arDiffLags),
                arDiffLags,
                $"Johansen AR difference lags must be between {MinJohansenArDiffLags} and {MaxJohansenArDiffLags}.");
        }
    }

    public static void ValidateDividendWithholdingFactor(decimal factor)
    {
        if (factor < 0.0m || factor > 1.0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(factor),
                factor,
                FormattableString.Invariant($"Dividend withholding factor must be in [0.0, 1.0]."));
        }
    }

    public static void ValidateKalmanDelta(double delta)
    {
        EnsureFinite(delta, nameof(delta));

        if (delta < MinKalmanDelta || delta > MaxKalmanDelta)
        {
            throw new ArgumentOutOfRangeException(
                nameof(delta),
                delta,
                FormattableString.Invariant($"Kalman delta must be in [{MinKalmanDelta}, {MaxKalmanDelta}]."));
        }
    }

    public static void ValidateKalmanVarianceOverrides(double? observationVariance, double? processVariance)
    {
        if (observationVariance.HasValue)
        {
            EnsureFinite(observationVariance.Value, nameof(observationVariance));

            if (observationVariance.Value <= 0.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(observationVariance),
                    observationVariance.Value,
                    FormattableString.Invariant($"Kalman observation variance override must be strictly positive."));
            }
        }

        if (processVariance.HasValue)
        {
            EnsureFinite(processVariance.Value, nameof(processVariance));

            if (processVariance.Value <= 0.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(processVariance),
                    processVariance.Value,
                    FormattableString.Invariant($"Kalman process variance override must be strictly positive."));
            }
        }
    }

    public static void ValidateRollingHedgeWindow(int window)
    {
        if (window < MinRollingHedgeWindow || window > MaxRollingHedgeWindow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(window),
                window,
                FormattableString.Invariant($"Rolling hedge window must be between {MinRollingHedgeWindow} and {MaxRollingHedgeWindow}."));
        }
    }

    public static void ValidateRebalanceDeadband(double deadband)
    {
        EnsureFinite(deadband, nameof(deadband));

        if (deadband <= 0.0 || deadband > MaxRebalanceDeadband)
        {
            throw new ArgumentOutOfRangeException(
                nameof(deadband),
                deadband,
                FormattableString.Invariant($"Rebalance deadband must be in (0, {MaxRebalanceDeadband}]."));
        }
    }

    public static void ValidateRegimeDebounceDays(int debounceDays)
    {
        if (debounceDays < MinRegimeDebounceDays || debounceDays > MaxRegimeDebounceDays)
        {
            throw new ArgumentOutOfRangeException(
                nameof(debounceDays),
                debounceDays,
                FormattableString.Invariant($"Regime debounce days must be between {MinRegimeDebounceDays} and {MaxRegimeDebounceDays}."));
        }
    }

    public static void ValidateBetaDriftThreshold(double threshold)
    {
        EnsureFinite(threshold, nameof(threshold));

        if (threshold <= MinBetaDriftThreshold || threshold > MaxBetaDriftThreshold)
        {
            throw new ArgumentOutOfRangeException(
                nameof(threshold),
                threshold,
                FormattableString.Invariant($"Beta drift threshold must be in ({MinBetaDriftThreshold}, {MaxBetaDriftThreshold}]."));
        }
    }

    public static void ValidateRollingEgParameters(int window, double pValueThreshold)
    {
        if (window < MinRollingEgWindow || window > MaxRollingEgWindow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(window),
                window,
                FormattableString.Invariant($"Rolling Engle-Granger window must be between {MinRollingEgWindow} and {MaxRollingEgWindow}."));
        }

        EnsureFinite(pValueThreshold, nameof(pValueThreshold));

        if (pValueThreshold <= 0.0 || pValueThreshold > MaxRollingEgPValueThreshold)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pValueThreshold),
                pValueThreshold,
                FormattableString.Invariant($"Rolling Engle-Granger p-value threshold must be in (0, {MaxRollingEgPValueThreshold}]."));
        }
    }

    public static void ValidateRollingOuWindow(int window)
    {
        if (window < MinRollingOuWindow || window > MaxRollingOuWindow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(window),
                window,
                FormattableString.Invariant($"Rolling OU window must be between {MinRollingOuWindow} and {MaxRollingOuWindow}."));
        }
    }

    public static void ValidateGregoryHansenSampleSize(int sampleSize)
    {
        if (sampleSize < MinGregoryHansenSampleSize || sampleSize > MaxEngleGrangerSampleSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleSize),
                sampleSize,
                FormattableString.Invariant($"Gregory-Hansen sample size must be between {MinGregoryHansenSampleSize} and {MaxEngleGrangerSampleSize}."));
        }
    }

    public static void ValidateDsrParameters(int? trialCount, double? trialSharpeVariance)
    {
        if (trialCount.HasValue)
        {
            if (trialCount.Value < 1 || trialCount.Value > MaxDsrTrialCount)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(trialCount),
                    trialCount.Value,
                    FormattableString.Invariant($"DSR trial count must be between 1 and {MaxDsrTrialCount}."));
            }
        }

        if (trialSharpeVariance.HasValue)
        {
            EnsureFinite(trialSharpeVariance.Value, nameof(trialSharpeVariance));

            if (trialSharpeVariance.Value <= 0.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(trialSharpeVariance),
                    trialSharpeVariance.Value,
                    FormattableString.Invariant($"DSR trial Sharpe variance must be strictly positive."));
            }
        }
    }

    /// <summary>
    /// Computes the Schwert-capped maximum ADF lag order for an Engle-Granger test:
    /// min(ceil(12 * (sampleSize / 100.0)^0.25), 24, (sampleSize - 5) / 2).
    /// </summary>
    public static int ComputeEngleGrangerMaxLag(int sampleSize)
    {
        ValidateEngleGrangerSampleSize(sampleSize);

        int schwertLag = (int)Math.Ceiling(12.0 * Math.Pow(sampleSize / 100.0, 0.25));
        int degreesOfFreedomCap = (sampleSize - 5) / 2;
        return Math.Min(schwertLag, Math.Min(DefaultEngleGrangerMaxLagCap, degreesOfFreedomCap));
    }

    private static void EnsureFinite(double value, string paramName)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                value,
                $"Parameter '{paramName}' must be a finite number.");
        }
    }
}
