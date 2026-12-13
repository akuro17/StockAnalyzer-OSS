#nullable enable

using System;
using System.Buffers;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Internal result of a single Augmented Dickey-Fuller regression with common-sample AIC/BIC lag selection.
/// </summary>
internal readonly record struct AdfEstimationResult(
    bool Succeeded,
    double Statistic,
    double PValue,
    double CriticalValue5Percent,
    int SelectedLag,
    int EffectiveSampleSize,
    string? FailureReason);

/// <summary>
/// Pure statistical kernel for univariate I(1) prechecks and bidirectional Engle-Granger
/// two-step cointegration tests using Householder QR decomposition and common-sample AIC/BIC lag selection.
/// Supports both constant ("c") and constant-plus-trend ("ct") deterministic specifications.
/// </summary>
internal static class EngleGrangerKernel
{
    private const double Alpha5Percent = 0.05;

    /// <summary>
    /// Runs a univariate I(1) precheck by applying constant-included ADF (MacKinnon N = 1, AIC)
    /// to both the level series and its first-difference series.
    /// </summary>
    internal static UnitRootPrecheckResult RunUnitRootPrecheck(
        string symbol,
        ReadOnlySpan<double> series,
        int? maxLagOverride = null)
    {
        return RunUnitRootPrecheck(
            symbol,
            series,
            maxLagOverride,
            InformationCriterionMode.Aic,
            DeterministicTrendMode.Constant);
    }

    /// <summary>
    /// Runs a univariate I(1) precheck with configurable lag selection criterion (AIC/BIC)
    /// and deterministic trend mode ("c" or "ct").
    /// </summary>
    internal static UnitRootPrecheckResult RunUnitRootPrecheck(
        string symbol,
        ReadOnlySpan<double> series,
        int? maxLagOverride,
        InformationCriterionMode criterion,
        DeterministicTrendMode trendMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        ValidateMaxLagOverride(maxLagOverride);
        ValidateCriterionAndTrend(criterion, trendMode);
        string trimmedSymbol = symbol.Trim();

        int length = series.Length;
        if (length < PairTradingDefaults.MinEngleGrangerSampleSize)
        {
            return CreateUnassessedPrecheck(
                trimmedSymbol,
                length,
                $"Insufficient sample size ({length} < {PairTradingDefaults.MinEngleGrangerSampleSize}).");
        }

        if (!AllFinite(series))
        {
            return CreateUnassessedPrecheck(trimmedSymbol, length, "Series contains non-finite values.");
        }

        AdfEstimationResult levelResult = RunAdfWithCommonSample(
            series,
            includeConstant: true,
            includeTrend: trendMode == DeterministicTrendMode.ConstantAndTrend,
            macKinnonVariables: 1,
            maxLagOverride: maxLagOverride,
            criterion: criterion,
            macKinnonTrendMode: trendMode);

        int diffLength = length - 1;
        double[]? diffBuffer = null;
        AdfEstimationResult diffResult;
        try
        {
            diffBuffer = ArrayPool<double>.Shared.Rent(diffLength);
            Span<double> diffSpan = diffBuffer.AsSpan(0, diffLength);
            for (int i = 0; i < diffLength; i++)
            {
                diffSpan[i] = series[i + 1] - series[i];
            }

            diffResult = RunAdfWithCommonSample(
                diffSpan,
                includeConstant: true,
                includeTrend: false,
                macKinnonVariables: 1,
                maxLagOverride: maxLagOverride,
                criterion: criterion,
                macKinnonTrendMode: DeterministicTrendMode.Constant);
        }
        finally
        {
            if (diffBuffer is not null)
            {
                ArrayPool<double>.Shared.Return(diffBuffer);
            }
        }

        HonestValue<double?> levelStat = levelResult.Succeeded
            ? HonestValue<double?>.Calculated(levelResult.Statistic)
            : HonestValue<double?>.Unassessed(levelResult.FailureReason ?? "Level ADF estimation failed.");

        HonestValue<double?> levelP = levelResult.Succeeded
            ? HonestValue<double?>.Calculated(levelResult.PValue)
            : HonestValue<double?>.Unassessed(levelResult.FailureReason ?? "Level ADF p-value unavailable.");

        HonestValue<double?> diffStat = diffResult.Succeeded
            ? HonestValue<double?>.Calculated(diffResult.Statistic)
            : HonestValue<double?>.Unassessed(diffResult.FailureReason ?? "First-difference ADF estimation failed.");

        HonestValue<double?> diffP = diffResult.Succeeded
            ? HonestValue<double?>.Calculated(diffResult.PValue)
            : HonestValue<double?>.Unassessed(diffResult.FailureReason ?? "First-difference ADF p-value unavailable.");

        bool isIntegratedOrderOne =
            levelResult.Succeeded &&
            diffResult.Succeeded &&
            levelResult.PValue > Alpha5Percent &&
            diffResult.PValue <= Alpha5Percent;

        return new UnitRootPrecheckResult(
            Symbol: trimmedSymbol,
            IsIntegratedOrderOne: isIntegratedOrderOne,
            LevelAdfStatistic: levelStat,
            LevelAdfPValue: levelP,
            DiffAdfStatistic: diffStat,
            DiffAdfPValue: diffP,
            SelectedLagLevel: levelResult.Succeeded ? levelResult.SelectedLag : 0,
            SelectedLagDiff: diffResult.Succeeded ? diffResult.SelectedLag : 0,
            SampleSize: length);
    }

    /// <summary>
    /// Runs the bidirectional two-step Engle-Granger cointegration test in both directions
    /// (Y on X and X on Y) using Phase 1 defaults (AIC, constant "c"), applying Bonferroni adjustment.
    /// </summary>
    internal static EngleGrangerResult RunBidirectional(
        ReadOnlySpan<double> seriesY,
        ReadOnlySpan<double> seriesX,
        int? maxLagOverride = null)
    {
        return RunBidirectional(
            seriesY,
            seriesX,
            maxLagOverride,
            InformationCriterionMode.Aic,
            DeterministicTrendMode.Constant);
    }

    /// <summary>
    /// Runs the bidirectional two-step Engle-Granger cointegration test in both directions
    /// with configurable lag selection criterion (AIC/BIC) and deterministic trend mode ("c" or "ct").
    /// </summary>
    internal static EngleGrangerResult RunBidirectional(
        ReadOnlySpan<double> seriesY,
        ReadOnlySpan<double> seriesX,
        int? maxLagOverride,
        InformationCriterionMode criterion,
        DeterministicTrendMode trendMode)
    {
        ValidateMaxLagOverride(maxLagOverride);
        ValidateCriterionAndTrend(criterion, trendMode);

        if (seriesY.Length != seriesX.Length)
        {
            const string reason = "Input series lengths do not match.";
            return CreateUnassessedBidirectional(seriesY.Length, reason);
        }

        int length = seriesY.Length;
        if (length < PairTradingDefaults.MinEngleGrangerSampleSize)
        {
            string reason = $"Insufficient sample size ({length} < {PairTradingDefaults.MinEngleGrangerSampleSize}).";
            return CreateUnassessedBidirectional(length, reason);
        }

        if (!AllFinite(seriesY) || !AllFinite(seriesX))
        {
            return CreateUnassessedBidirectional(length, "Input series contain non-finite values.");
        }

        EngleGrangerDirectionResult yOnX = RunSingleDirection(
            EngleGrangerDirection.YOnX,
            seriesY,
            seriesX,
            maxLagOverride,
            criterion,
            trendMode);

        EngleGrangerDirectionResult xOnY = RunSingleDirection(
            EngleGrangerDirection.XOnY,
            seriesX,
            seriesY,
            maxLagOverride,
            criterion,
            trendMode);

        bool yValid = yOnX.RawPValue.HasValue && yOnX.RawPValue.Value.HasValue &&
                      yOnX.AdfStatistic.HasValue && yOnX.AdfStatistic.Value.HasValue;
        bool xValid = xOnY.RawPValue.HasValue && xOnY.RawPValue.Value.HasValue &&
                      xOnY.AdfStatistic.HasValue && xOnY.AdfStatistic.Value.HasValue;

        if (yValid && xValid)
        {
            double pY = yOnX.RawPValue.Value!.Value;
            double pX = xOnY.RawPValue.Value!.Value;
            double minP = Math.Min(pY, pX);
            double bonferroni = Math.Min(1.0, 2.0 * minP);

            EngleGrangerDirection selectedDirection;
            if (pY < pX)
            {
                selectedDirection = EngleGrangerDirection.YOnX;
            }
            else if (pX < pY)
            {
                selectedDirection = EngleGrangerDirection.XOnY;
            }
            else
            {
                double tauY = yOnX.AdfStatistic.Value!.Value;
                double tauX = xOnY.AdfStatistic.Value!.Value;
                selectedDirection = tauX < tauY
                    ? EngleGrangerDirection.XOnY
                    : EngleGrangerDirection.YOnX;
            }

            return new EngleGrangerResult(
                SelectedDirection: selectedDirection,
                YOnX: yOnX,
                XOnY: xOnY,
                BonferroniPValue: HonestValue<double?>.Calculated(bonferroni),
                PassesAtAlpha5Percent: bonferroni <= Alpha5Percent);
        }

        EngleGrangerDirection fallbackDirection = !yValid && xValid
            ? EngleGrangerDirection.XOnY
            : EngleGrangerDirection.YOnX;

        string failReason = yValid || xValid
            ? "Bidirectional Engle-Granger requires both regression directions to be estimable."
            : "Both Engle-Granger directions failed estimation.";

        return new EngleGrangerResult(
            SelectedDirection: fallbackDirection,
            YOnX: yOnX,
            XOnY: xOnY,
            BonferroniPValue: HonestValue<double?>.Unassessed(failReason),
            PassesAtAlpha5Percent: false);
    }

    /// <summary>
    /// Runs an Augmented Dickey-Fuller test with common-sample AIC lag selection over p in [0, p_max].
    /// Preserves exact Phase 1 behavior for constant-only regressions.
    /// </summary>
    internal static AdfEstimationResult RunAdfWithCommonSampleAic(
        ReadOnlySpan<double> series,
        bool includeConstant,
        int macKinnonVariables,
        int? maxLagOverride = null)
    {
        return RunAdfWithCommonSample(
            series,
            includeConstant,
            includeTrend: false,
            macKinnonVariables: macKinnonVariables,
            maxLagOverride: maxLagOverride,
            criterion: InformationCriterionMode.Aic,
            macKinnonTrendMode: DeterministicTrendMode.Constant);
    }

    /// <summary>
    /// Runs an Augmented Dickey-Fuller test with common-sample AIC or BIC lag selection over p in [0, p_max].
    /// All candidate lags are scored on the exact same effective sample [p_max + 1 .. L - 1],
    /// and the final test statistic is estimated at the optimal lag p* on [p* + 1 .. L - 1].
    /// </summary>
    internal static AdfEstimationResult RunAdfWithCommonSample(
        ReadOnlySpan<double> series,
        bool includeConstant,
        bool includeTrend,
        int macKinnonVariables,
        int? maxLagOverride = null,
        InformationCriterionMode criterion = InformationCriterionMode.Aic,
        DeterministicTrendMode macKinnonTrendMode = DeterministicTrendMode.Constant)
    {
        ValidateMaxLagOverride(maxLagOverride);
        ValidateCriterionAndTrend(criterion, macKinnonTrendMode);

        int length = series.Length;
        int baseCols = 1 + (includeConstant ? 1 : 0) + (includeTrend ? 1 : 0);
        int minLength = baseCols + 4;
        if (length < minLength || !AllFinite(series))
        {
            return FailedAdf("Insufficient or non-finite series for ADF regression.");
        }

        if (!TryComputeAdfScratchSizes(
                length,
                includeConstant,
                includeTrend,
                maxLagOverride,
                out int maxMatrixSize,
                out int maxRhsSize,
                out int maxCols,
                out string? sizeFailureReason))
        {
            return FailedAdf(sizeFailureReason ?? "Insufficient degrees of freedom for common-sample lag selection.");
        }

        double[]? matrixPool = null;
        double[]? rhsPool = null;
        double[]? solutionPool = null;
        double[]? scratchPool = null;

        try
        {
            matrixPool = ArrayPool<double>.Shared.Rent(maxMatrixSize);
            rhsPool = ArrayPool<double>.Shared.Rent(maxRhsSize);
            solutionPool = ArrayPool<double>.Shared.Rent(maxCols);
            scratchPool = ArrayPool<double>.Shared.Rent(maxCols);

            if (!TryComputeAdfStatisticWithScratch(
                    series,
                    includeConstant,
                    includeTrend,
                    maxLagOverride,
                    criterion,
                    matrixPool.AsSpan(0, maxMatrixSize),
                    rhsPool.AsSpan(0, maxRhsSize),
                    solutionPool.AsSpan(0, maxCols),
                    scratchPool.AsSpan(0, maxCols),
                    out double tau,
                    out int bestLag,
                    out int finalRows,
                    out string? failureReason))
            {
                return FailedAdf(failureReason ?? "ADF estimation failed.");
            }

            double pValue = MacKinnonTables.GetPValue(tau, macKinnonVariables, macKinnonTrendMode);
            double criticalValue5 = MacKinnonTables.GetCriticalValue(
                macKinnonVariables,
                MacKinnonSignificanceLevel.FivePercent,
                finalRows,
                macKinnonTrendMode);

            if (!double.IsFinite(pValue) || !double.IsFinite(criticalValue5))
            {
                return FailedAdf("MacKinnon response-surface evaluation failed.");
            }

            return new AdfEstimationResult(
                Succeeded: true,
                Statistic: tau,
                PValue: pValue,
                CriticalValue5Percent: criticalValue5,
                SelectedLag: bestLag,
                EffectiveSampleSize: finalRows,
                FailureReason: null);
        }
        finally
        {
            if (matrixPool is not null)
            {
                ArrayPool<double>.Shared.Return(matrixPool);
            }

            if (rhsPool is not null)
            {
                ArrayPool<double>.Shared.Return(rhsPool);
            }

            if (solutionPool is not null)
            {
                ArrayPool<double>.Shared.Return(solutionPool);
            }

            if (scratchPool is not null)
            {
                ArrayPool<double>.Shared.Return(scratchPool);
            }
        }
    }

    /// <summary>
    /// Computes the required reusable scratch buffer lengths for
    /// <see cref="TryComputeAdfStatisticWithScratch"/> so hot loops (such as Gregory-Hansen)
    /// can rent buffers once outside the breakpoint iteration.
    /// </summary>
    internal static bool TryComputeAdfScratchSizes(
        int seriesLength,
        bool includeConstant,
        bool includeTrend,
        int? maxLagOverride,
        out int maxMatrixLength,
        out int maxRhsLength,
        out int maxCols,
        out string? failureReason)
    {
        ValidateMaxLagOverride(maxLagOverride);

        int baseCols = 1 + (includeConstant ? 1 : 0) + (includeTrend ? 1 : 0);
        int minLength = baseCols + 4;
        if (seriesLength < minLength)
        {
            maxMatrixLength = 0;
            maxRhsLength = 0;
            maxCols = 0;
            failureReason = "Insufficient or non-finite series for ADF regression.";
            return false;
        }

        int requestedMaxLag = maxLagOverride.HasValue
            ? Math.Min(maxLagOverride.Value, PairTradingDefaults.DefaultEngleGrangerMaxLagCap)
            : PairTradingDefaults.ComputeEngleGrangerMaxLag(
                Math.Clamp(
                    seriesLength,
                    PairTradingDefaults.MinEngleGrangerSampleSize,
                    PairTradingDefaults.MaxEngleGrangerSampleSize));
        int maxFeasibleLag = Math.Max(0, (seriesLength - baseCols - 2) / 2);
        int maxLag = Math.Min(requestedMaxLag, maxFeasibleLag);

        int commonStart = maxLag + 1;
        int commonRows = seriesLength - commonStart;
        maxCols = baseCols + maxLag;
        if (commonRows <= maxCols)
        {
            maxMatrixLength = 0;
            maxRhsLength = 0;
            maxCols = 0;
            failureReason = "Insufficient degrees of freedom for common-sample lag selection.";
            return false;
        }

        long maxMatrixSizeLong = (long)(seriesLength - 1) * maxCols;
        if (maxMatrixSizeLong > int.MaxValue)
        {
            maxMatrixLength = 0;
            maxRhsLength = 0;
            maxCols = 0;
            failureReason = "ADF design matrix exceeds maximum addressable size.";
            return false;
        }

        maxMatrixLength = (int)maxMatrixSizeLong;
        maxRhsLength = seriesLength - 1;
        failureReason = null;
        return true;
    }

    /// <summary>
    /// Computes the common-sample AIC/BIC ADF tau statistic and selected lag using caller-supplied
    /// reusable scratch buffers without computing MacKinnon p-values or critical values.
    /// </summary>
    internal static bool TryComputeAdfStatisticWithScratch(
        ReadOnlySpan<double> series,
        bool includeConstant,
        bool includeTrend,
        int? maxLagOverride,
        InformationCriterionMode criterion,
        Span<double> matrixBuffer,
        Span<double> rhsBuffer,
        Span<double> solutionBuffer,
        Span<double> scratchBuffer,
        out double tauStatistic,
        out int selectedLag,
        out int effectiveSampleSize,
        out string? failureReason)
    {
        ValidateMaxLagOverride(maxLagOverride);
        if (!Enum.IsDefined(criterion))
        {
            throw new ArgumentOutOfRangeException(
                nameof(criterion),
                criterion,
                "Unsupported information criterion mode.");
        }

        tauStatistic = double.NaN;
        selectedLag = 0;
        effectiveSampleSize = 0;

        int length = series.Length;
        int baseCols = 1 + (includeConstant ? 1 : 0) + (includeTrend ? 1 : 0);
        int minLength = baseCols + 4;
        if (length < minLength || !AllFinite(series))
        {
            failureReason = "Insufficient or non-finite series for ADF regression.";
            return false;
        }

        int requestedMaxLag = maxLagOverride.HasValue
            ? Math.Min(maxLagOverride.Value, PairTradingDefaults.DefaultEngleGrangerMaxLagCap)
            : PairTradingDefaults.ComputeEngleGrangerMaxLag(
                Math.Clamp(
                    length,
                    PairTradingDefaults.MinEngleGrangerSampleSize,
                    PairTradingDefaults.MaxEngleGrangerSampleSize));
        int maxFeasibleLag = Math.Max(0, (length - baseCols - 2) / 2);
        int maxLag = Math.Min(requestedMaxLag, maxFeasibleLag);

        int commonStart = maxLag + 1;
        int commonRows = length - commonStart;
        int maxCols = baseCols + maxLag;
        if (commonRows <= maxCols)
        {
            failureReason = "Insufficient degrees of freedom for common-sample lag selection.";
            return false;
        }

        long requiredMatrixSize = (long)(length - 1) * maxCols;
        if (matrixBuffer.Length < requiredMatrixSize
            || rhsBuffer.Length < length - 1
            || solutionBuffer.Length < maxCols
            || scratchBuffer.Length < maxCols)
        {
            throw new ArgumentException("Caller-supplied ADF scratch buffers are smaller than required.");
        }

        double bestScore = double.PositiveInfinity;
        int bestLag = -1;
        double logCommonRows = criterion == InformationCriterionMode.Bic
            ? Math.Log(commonRows)
            : 2.0;

        for (int p = 0; p <= maxLag; p++)
        {
            int cols = baseCols + p;
            Span<double> matrix = matrixBuffer.Slice(0, commonRows * cols);
            Span<double> rhs = rhsBuffer.Slice(0, commonRows);

            BuildAdfDesign(series, commonStart, p, includeConstant, includeTrend, matrix, rhs, out double depNormSq);

            if (depNormSq <= SmallMatrixMath.RankTolerance * SmallMatrixMath.RankTolerance)
            {
                failureReason = "Series first differences have zero variance.";
                return false;
            }

            if (!SmallMatrixMath.TryHouseholderQr(matrix, commonRows, cols, rhs, out double ssr))
            {
                continue;
            }

            double perfectFitLimit = SmallMatrixMath.RankTolerance * SmallMatrixMath.RankTolerance * depNormSq;
            if (!double.IsFinite(ssr) || ssr <= perfectFitLimit)
            {
                continue;
            }

            // AIC: T_com * ln(SSR / T_com) + 2 * k_p; BIC: T_com * ln(SSR / T_com) + k_p * ln(T_com).
            double score = (commonRows * Math.Log(ssr / commonRows)) + (logCommonRows * cols);
            if (double.IsFinite(score) && score < bestScore)
            {
                bestScore = score;
                bestLag = p;
            }
        }

        if (bestLag < 0)
        {
            failureReason = "All candidate ADF regressions were singular or exact-fit.";
            return false;
        }

        // Refit at selected lag p* on [p* + 1 .. L - 1] for final tau statistic.
        int finalStart = bestLag + 1;
        int finalRows = length - finalStart;
        int finalCols = baseCols + bestLag;
        if (finalRows <= finalCols)
        {
            failureReason = "Insufficient degrees of freedom for final ADF regression.";
            return false;
        }

        Span<double> finalMatrix = matrixBuffer.Slice(0, finalRows * finalCols);
        Span<double> finalRhs = rhsBuffer.Slice(0, finalRows);
        BuildAdfDesign(series, finalStart, bestLag, includeConstant, includeTrend, finalMatrix, finalRhs, out double finalDepNormSq);

        if (!SmallMatrixMath.TryHouseholderQr(finalMatrix, finalRows, finalCols, finalRhs, out double finalSsr))
        {
            failureReason = "Final ADF regression is rank-deficient.";
            return false;
        }

        double finalPerfectFitLimit = SmallMatrixMath.RankTolerance * SmallMatrixMath.RankTolerance * finalDepNormSq;
        if (!double.IsFinite(finalSsr) || finalSsr <= finalPerfectFitLimit)
        {
            failureReason = "Final ADF regression produced an exact fit with zero residual variance.";
            return false;
        }

        Span<double> solution = solutionBuffer.Slice(0, finalCols);
        Span<double> scratch = scratchBuffer.Slice(0, finalCols);
        SmallMatrixMath.SolveUpperTriangular(finalMatrix, finalCols, finalRhs, solution);

        double invDiag0 = SmallMatrixMath.InverseNormalDiagonal(finalMatrix, finalCols, 0, scratch);
        double sigma2 = finalSsr / (finalRows - finalCols);
        double varianceGamma = sigma2 * invDiag0;
        if (!double.IsFinite(varianceGamma) || varianceGamma <= 0.0)
        {
            failureReason = "Standard error for ADF level coefficient is non-positive.";
            return false;
        }

        double tau = solution[0] / Math.Sqrt(varianceGamma);
        if (!double.IsFinite(tau))
        {
            failureReason = "Computed ADF statistic is not finite.";
            return false;
        }

        tauStatistic = tau;
        selectedLag = bestLag;
        effectiveSampleSize = finalRows;
        failureReason = null;
        return true;
    }

    private static EngleGrangerDirectionResult RunSingleDirection(
        EngleGrangerDirection direction,
        ReadOnlySpan<double> dependent,
        ReadOnlySpan<double> independent,
        int? maxLagOverride,
        InformationCriterionMode criterion,
        DeterministicTrendMode trendMode)
    {
        int n = dependent.Length;
        bool includeTrend = trendMode == DeterministicTrendMode.ConstantAndTrend;
        int olsCols = includeTrend ? 3 : 2;
        double[]? matrixPool = null;
        double[]? rhsPool = null;
        double[]? residualsPool = null;

        try
        {
            matrixPool = ArrayPool<double>.Shared.Rent(n * olsCols);
            rhsPool = ArrayPool<double>.Shared.Rent(n);
            residualsPool = ArrayPool<double>.Shared.Rent(n);

            Span<double> matrix = matrixPool.AsSpan(0, n * olsCols);
            Span<double> rhs = rhsPool.AsSpan(0, n);

            if (!includeTrend)
            {
                for (int i = 0; i < n; i++)
                {
                    matrix[i * 2] = 1.0;
                    matrix[(i * 2) + 1] = independent[i];
                    rhs[i] = dependent[i];
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    int rowOffset = i * 3;
                    matrix[rowOffset] = 1.0;
                    matrix[rowOffset + 1] = independent[i];
                    matrix[rowOffset + 2] = i;
                    rhs[i] = dependent[i];
                }
            }

            if (!SmallMatrixMath.TryHouseholderQr(matrix, n, olsCols, rhs, out _))
            {
                return CreateUnassessedDirection(direction, n, "Step-1 OLS regression is rank-deficient (constant regressor).");
            }

            Span<double> beta = stackalloc double[3];
            Span<double> betaSlice = beta.Slice(0, olsCols);
            SmallMatrixMath.SolveUpperTriangular(matrix, olsCols, rhs, betaSlice);
            double intercept = betaSlice[0];
            double hedgeRatio = betaSlice[1];
            double trendSlope = includeTrend ? betaSlice[2] : 0.0;

            if (!double.IsFinite(intercept) || !double.IsFinite(hedgeRatio) || !double.IsFinite(trendSlope))
            {
                return CreateUnassessedDirection(direction, n, "Step-1 OLS produced non-finite parameters.");
            }

            Span<double> residuals = residualsPool.AsSpan(0, n);
            if (!includeTrend)
            {
                for (int i = 0; i < n; i++)
                {
                    residuals[i] = dependent[i] - (intercept + (hedgeRatio * independent[i]));
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    residuals[i] = dependent[i] - (intercept + (hedgeRatio * independent[i]) + (trendSlope * i));
                }
            }

            // Step 2: ADF on OLS residuals with no constant/trend and MacKinnon N = 2 under the selected trend mode.
            AdfEstimationResult adf = RunAdfWithCommonSample(
                residuals,
                includeConstant: false,
                includeTrend: false,
                macKinnonVariables: 2,
                maxLagOverride: maxLagOverride,
                criterion: criterion,
                macKinnonTrendMode: trendMode);

            if (!adf.Succeeded)
            {
                return new EngleGrangerDirectionResult(
                    Direction: direction,
                    Intercept: HonestValue<double?>.Calculated(intercept),
                    HedgeRatio: HonestValue<double?>.Calculated(hedgeRatio),
                    AdfStatistic: HonestValue<double?>.Unassessed(adf.FailureReason ?? "Residual ADF failed."),
                    RawPValue: HonestValue<double?>.Unassessed(adf.FailureReason ?? "Residual ADF p-value unavailable."),
                    CriticalValue5Percent: HonestValue<double?>.Unassessed(adf.FailureReason ?? "Residual ADF critical value unavailable."),
                    SelectedLag: 0,
                    SampleSize: n);
            }

            return new EngleGrangerDirectionResult(
                Direction: direction,
                Intercept: HonestValue<double?>.Calculated(intercept),
                HedgeRatio: HonestValue<double?>.Calculated(hedgeRatio),
                AdfStatistic: HonestValue<double?>.Calculated(adf.Statistic),
                RawPValue: HonestValue<double?>.Calculated(adf.PValue),
                CriticalValue5Percent: HonestValue<double?>.Calculated(adf.CriticalValue5Percent),
                SelectedLag: adf.SelectedLag,
                SampleSize: n);
        }
        finally
        {
            if (matrixPool is not null)
            {
                ArrayPool<double>.Shared.Return(matrixPool);
            }

            if (rhsPool is not null)
            {
                ArrayPool<double>.Shared.Return(rhsPool);
            }

            if (residualsPool is not null)
            {
                ArrayPool<double>.Shared.Return(residualsPool);
            }
        }
    }

    private static void BuildAdfDesign(
        ReadOnlySpan<double> series,
        int startIndex,
        int lag,
        bool includeConstant,
        bool includeTrend,
        Span<double> matrix,
        Span<double> rhs,
        out double dependentNormSquared)
    {
        int rows = series.Length - startIndex;
        int baseCols = 1 + (includeConstant ? 1 : 0) + (includeTrend ? 1 : 0);
        int cols = baseCols + lag;
        double depNormSq = 0.0;

        for (int r = 0; r < rows; r++)
        {
            int t = startIndex + r;
            double dy = series[t] - series[t - 1];
            rhs[r] = dy;
            depNormSq += dy * dy;

            int rowOffset = r * cols;
            int col = 0;
            matrix[rowOffset + col++] = series[t - 1];
            if (includeConstant)
            {
                matrix[rowOffset + col++] = 1.0;
            }

            if (includeTrend)
            {
                matrix[rowOffset + col++] = t;
            }

            for (int j = 1; j <= lag; j++)
            {
                matrix[rowOffset + baseCols + (j - 1)] = series[t - j] - series[t - j - 1];
            }
        }

        dependentNormSquared = depNormSq;
    }

    private static void ValidateMaxLagOverride(int? maxLagOverride)
    {
        if (maxLagOverride is < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxLagOverride),
                maxLagOverride,
                "Maximum lag override must be non-negative.");
        }
    }

    private static void ValidateCriterionAndTrend(
        InformationCriterionMode criterion,
        DeterministicTrendMode trendMode)
    {
        if (!Enum.IsDefined(criterion))
        {
            throw new ArgumentOutOfRangeException(nameof(criterion), criterion, "Unsupported information criterion mode.");
        }

        if (!Enum.IsDefined(trendMode))
        {
            throw new ArgumentOutOfRangeException(nameof(trendMode), trendMode, "Unsupported deterministic trend mode.");
        }
    }

    private static bool AllFinite(ReadOnlySpan<double> values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (!double.IsFinite(values[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static AdfEstimationResult FailedAdf(string reason) =>
        new(false, double.NaN, double.NaN, double.NaN, 0, 0, reason);

    private static UnitRootPrecheckResult CreateUnassessedPrecheck(string symbol, int sampleSize, string reason) =>
        new(
            Symbol: symbol,
            IsIntegratedOrderOne: false,
            LevelAdfStatistic: HonestValue<double?>.Unassessed(reason),
            LevelAdfPValue: HonestValue<double?>.Unassessed(reason),
            DiffAdfStatistic: HonestValue<double?>.Unassessed(reason),
            DiffAdfPValue: HonestValue<double?>.Unassessed(reason),
            SelectedLagLevel: 0,
            SelectedLagDiff: 0,
            SampleSize: sampleSize);

    private static EngleGrangerDirectionResult CreateUnassessedDirection(
        EngleGrangerDirection direction,
        int sampleSize,
        string reason) =>
        new(
            Direction: direction,
            Intercept: HonestValue<double?>.Unassessed(reason),
            HedgeRatio: HonestValue<double?>.Unassessed(reason),
            AdfStatistic: HonestValue<double?>.Unassessed(reason),
            RawPValue: HonestValue<double?>.Unassessed(reason),
            CriticalValue5Percent: HonestValue<double?>.Unassessed(reason),
            SelectedLag: 0,
            SampleSize: sampleSize);

    private static EngleGrangerResult CreateUnassessedBidirectional(int sampleSize, string reason) =>
        new(
            SelectedDirection: EngleGrangerDirection.YOnX,
            YOnX: CreateUnassessedDirection(EngleGrangerDirection.YOnX, sampleSize, reason),
            XOnY: CreateUnassessedDirection(EngleGrangerDirection.XOnY, sampleSize, reason),
            BonferroniPValue: HonestValue<double?>.Unassessed(reason),
            PassesAtAlpha5Percent: false);
}
