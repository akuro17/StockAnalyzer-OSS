#nullable enable

using System;
using System.Buffers;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Pure bivariate Johansen (1988, 1991) maximum-likelihood cointegration kernel
/// for N = 2 variables and deterministic order 0 (unrestricted constant in VECM).
/// </summary>
internal static class JohansenKernel
{
    /// <summary>
    /// 95% trace test critical value for r = 0 (N = 2, deterministic order = 0).
    /// Matches Osterwald-Lenum (1992) Table 1 / statsmodels coint_johansen(det_order=0).
    /// </summary>
    internal const double TraceCritical95Rank0 = 15.4943;

    /// <summary>
    /// 95% maximum-eigenvalue test critical value for r = 0 (N = 2, deterministic order = 0).
    /// </summary>
    internal const double MaxEigenCritical95Rank0 = 14.2639;

    /// <summary>
    /// 95% trace test critical value for r &lt;= 1 (N = 2, deterministic order = 0).
    /// </summary>
    internal const double Rank1TraceCritical95 = 3.8415;

    /// <summary>
    /// 95% maximum-eigenvalue test critical value for r &lt;= 1 (N = 2, deterministic order = 0).
    /// </summary>
    internal const double Rank1MaxEigenCritical95 = 3.8415;

    internal const string LengthMismatchReason = "LENGTH_MISMATCH";
    internal const string InsufficientSampleReason = "INSUFFICIENT_SAMPLE";
    internal const string NonFiniteInputReason = "NON_FINITE_INPUT";
    internal const string DesignMatrixTooLargeReason = "DESIGN_MATRIX_TOO_LARGE";
    internal const string SingularDesignMatrixReason = "SINGULAR_DESIGN_MATRIX";
    internal const string SingularCovarianceMatrixReason = "SINGULAR_COVARIANCE_MATRIX";
    internal const string NonFiniteEigenproblemReason = "NON_FINITE_EIGENPROBLEM";
    internal const string EigenvalueOutOfDomainReason = "EIGENVALUE_OUT_OF_DOMAIN";
    internal const string CollinearSeriesReason = "COLLINEAR_SERIES";
    internal const string NonFiniteStatisticReason = "NON_FINITE_STATISTIC";
    internal const string DegenerateEigenvectorReason = "DEGENERATE_EIGENVECTOR";

    private const double EigenvalueDomainTolerance = 1e-12;
    private const double EigenvalueCollinearThreshold = 1.0 - 1e-15;
    private const double EigenvectorZeroTolerance = 1e-12;
    private const double CovarianceZeroTolerance = 1e-15;

    /// <summary>
    /// Runs the bivariate Johansen cointegration test on log-price series A and B
    /// with deterministic order 0 (unrestricted constant) and <paramref name="arDiffLags"/>
    /// lagged first-difference terms.
    /// </summary>
    internal static JohansenResult RunBivariate(
        ReadOnlySpan<double> logPricesA,
        ReadOnlySpan<double> logPricesB,
        int arDiffLags = PairTradingDefaults.DefaultJohansenArDiffLags)
    {
        PairTradingDefaults.ValidateJohansenArDiffLags(arDiffLags);

        if (logPricesA.Length != logPricesB.Length)
        {
            return CreateUnassessed(
                arDiffLags,
                Math.Min(logPricesA.Length, logPricesB.Length),
                LengthMismatchReason);
        }

        int n = logPricesA.Length;
        int effectiveSampleSize = n - arDiffLags - 1;
        if (effectiveSampleSize <= (2 * arDiffLags) + 3)
        {
            return CreateUnassessed(
                arDiffLags,
                Math.Max(0, effectiveSampleSize),
                InsufficientSampleReason);
        }

        if (!AllFinite(logPricesA) || !AllFinite(logPricesB))
        {
            return CreateUnassessed(
                arDiffLags,
                effectiveSampleSize,
                NonFiniteInputReason);
        }

        int regressorCount = 1 + (2 * arDiffLags);
        long matrixSizeLong = (long)effectiveSampleSize * regressorCount;
        if (matrixSizeLong > int.MaxValue)
        {
            return CreateUnassessed(
                arDiffLags,
                effectiveSampleSize,
                DesignMatrixTooLargeReason);
        }

        int matrixSize = (int)matrixSizeLong;
        double[] designBasePool = ArrayPool<double>.Shared.Rent(matrixSize);
        double[] designWorkPool = ArrayPool<double>.Shared.Rent(matrixSize);
        double[] rhsWorkPool = ArrayPool<double>.Shared.Rent(effectiveSampleSize);
        double[] depWorkPool = ArrayPool<double>.Shared.Rent(effectiveSampleSize);
        double[] betaPool = ArrayPool<double>.Shared.Rent(regressorCount);
        double[] r0APool = ArrayPool<double>.Shared.Rent(effectiveSampleSize);
        double[] r0BPool = ArrayPool<double>.Shared.Rent(effectiveSampleSize);
        double[] r1APool = ArrayPool<double>.Shared.Rent(effectiveSampleSize);
        double[] r1BPool = ArrayPool<double>.Shared.Rent(effectiveSampleSize);

        try
        {
            Span<double> designBase = designBasePool.AsSpan(0, matrixSize);
            Span<double> designWork = designWorkPool.AsSpan(0, matrixSize);
            Span<double> rhsWork = rhsWorkPool.AsSpan(0, effectiveSampleSize);
            Span<double> depWork = depWorkPool.AsSpan(0, effectiveSampleSize);
            Span<double> beta = betaPool.AsSpan(0, regressorCount);
            Span<double> r0A = r0APool.AsSpan(0, effectiveSampleSize);
            Span<double> r0B = r0BPool.AsSpan(0, effectiveSampleSize);
            Span<double> r1A = r1APool.AsSpan(0, effectiveSampleSize);
            Span<double> r1B = r1BPool.AsSpan(0, effectiveSampleSize);

            // Build concentration regressor matrix Z: [1, dA_{t-1}, dB_{t-1}, ..., dA_{t-k}, dB_{t-k}]
            for (int row = 0; row < effectiveSampleSize; row++)
            {
                int t = arDiffLags + 1 + row;
                int rowOffset = row * regressorCount;
                designBase[rowOffset] = 1.0;

                for (int lag = 1; lag <= arDiffLags; lag++)
                {
                    int colBase = 1 + (2 * (lag - 1));
                    designBase[rowOffset + colBase] = logPricesA[t - lag] - logPricesA[t - lag - 1];
                    designBase[rowOffset + colBase + 1] = logPricesB[t - lag] - logPricesB[t - lag - 1];
                }
            }

            // Concentrate out Z from dA_t
            for (int row = 0; row < effectiveSampleSize; row++)
            {
                int t = arDiffLags + 1 + row;
                depWork[row] = logPricesA[t] - logPricesA[t - 1];
            }

            if (!TryConcentrateColumn(designBase, designWork, rhsWork, beta, effectiveSampleSize, regressorCount, depWork, r0A))
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, SingularDesignMatrixReason);
            }

            // Concentrate out Z from dB_t
            for (int row = 0; row < effectiveSampleSize; row++)
            {
                int t = arDiffLags + 1 + row;
                depWork[row] = logPricesB[t] - logPricesB[t - 1];
            }

            if (!TryConcentrateColumn(designBase, designWork, rhsWork, beta, effectiveSampleSize, regressorCount, depWork, r0B))
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, SingularDesignMatrixReason);
            }

            // Concentrate out Z from yA_{t-1}
            for (int row = 0; row < effectiveSampleSize; row++)
            {
                int t = arDiffLags + 1 + row;
                depWork[row] = logPricesA[t - 1];
            }

            if (!TryConcentrateColumn(designBase, designWork, rhsWork, beta, effectiveSampleSize, regressorCount, depWork, r1A))
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, SingularDesignMatrixReason);
            }

            // Concentrate out Z from yB_{t-1}
            for (int row = 0; row < effectiveSampleSize; row++)
            {
                int t = arDiffLags + 1 + row;
                depWork[row] = logPricesB[t - 1];
            }

            if (!TryConcentrateColumn(designBase, designWork, rhsWork, beta, effectiveSampleSize, regressorCount, depWork, r1B))
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, SingularDesignMatrixReason);
            }

            // Compute 2x2 residual product-moment matrices S00, S01, S11
            double invT = 1.0 / effectiveSampleSize;
            double s00_00 = Dot(r0A, r0A) * invT;
            double s00_01 = Dot(r0A, r0B) * invT;
            double s00_11 = Dot(r0B, r0B) * invT;

            double s01_00 = Dot(r0A, r1A) * invT;
            double s01_01 = Dot(r0A, r1B) * invT;
            double s01_10 = Dot(r0B, r1A) * invT;
            double s01_11 = Dot(r0B, r1B) * invT;

            double s11_00 = Dot(r1A, r1A) * invT;
            double s11_01 = Dot(r1A, r1B) * invT;
            double s11_11 = Dot(r1B, r1B) * invT;

            // Validate positive-definiteness of S00 and invert analytically
            double detS00 = (s00_00 * s00_11) - (s00_01 * s00_01);
            double s00Scale = Math.Max(s00_00 * s00_11, CovarianceZeroTolerance);
            if (!double.IsFinite(detS00)
                || s00_00 <= CovarianceZeroTolerance
                || s00_11 <= CovarianceZeroTolerance
                || detS00 <= CovarianceZeroTolerance * s00Scale)
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, SingularCovarianceMatrixReason);
            }

            double invDetS00 = 1.0 / detS00;
            double invS00_00 = s00_11 * invDetS00;
            double invS00_01 = -s00_01 * invDetS00;
            double invS00_11 = s00_00 * invDetS00;

            // Validate positive-definiteness of S11 and factor S11 = L * L^T
            if (!double.IsFinite(s11_00)
                || !double.IsFinite(s11_01)
                || !double.IsFinite(s11_11)
                || s11_00 <= CovarianceZeroTolerance
                || s11_11 <= CovarianceZeroTolerance)
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, SingularCovarianceMatrixReason);
            }

            double l00 = Math.Sqrt(s11_00);
            double l10 = s11_01 / l00;
            double diag1 = s11_11 - (l10 * l10);
            double s11Scale = Math.Max(s11_11, CovarianceZeroTolerance);
            if (!double.IsFinite(diag1) || diag1 <= CovarianceZeroTolerance * s11Scale)
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, SingularCovarianceMatrixReason);
            }

            double l11 = Math.Sqrt(diag1);

            // Inverse of lower-triangular Cholesky factor L
            double linv00 = 1.0 / l00;
            double linv10 = -l10 / (l00 * l11);
            double linv11 = 1.0 / l11;

            // Compute M = S10 * S00^-1 * S01 where S10 = S01^T
            double t00 = (invS00_00 * s01_00) + (invS00_01 * s01_10);
            double t01 = (invS00_00 * s01_01) + (invS00_01 * s01_11);
            double t10 = (invS00_01 * s01_00) + (invS00_11 * s01_10);
            double t11 = (invS00_01 * s01_01) + (invS00_11 * s01_11);

            double m00 = (s01_00 * t00) + (s01_10 * t10);
            double m01 = (s01_00 * t01) + (s01_10 * t11);
            double m10 = (s01_01 * t00) + (s01_11 * t10);
            double m11 = (s01_01 * t01) + (s01_11 * t11);
            double mOff = 0.5 * (m01 + m10);

            // Form A = L^-1 * M * (L^-1)^T
            double u00 = linv00 * m00;
            double u01 = linv00 * mOff;
            double u10 = (linv10 * m00) + (linv11 * mOff);
            double u11 = (linv10 * mOff) + (linv11 * m11);

            double a00 = u00 * linv00;
            double a01 = (u00 * linv10) + (u01 * linv11);
            double a10 = u10 * linv00;
            double a11 = (u10 * linv10) + (u11 * linv11);
            double aOff = 0.5 * (a01 + a10);

            if (!double.IsFinite(a00) || !double.IsFinite(aOff) || !double.IsFinite(a11))
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, NonFiniteEigenproblemReason);
            }

            // Analytical 2x2 symmetric eigen-decomposition (rawLambda1 >= rawLambda2)
            double traceA = a00 + a11;
            double diffA = a00 - a11;
            double disc = Math.Sqrt((diffA * diffA) + (4.0 * aOff * aOff));
            double rawLambda1 = 0.5 * (traceA + disc);
            double rawLambda2 = 0.5 * (traceA - disc);

            // Validate eigenvalue domain strictly without blind clamping
            if (!double.IsFinite(rawLambda1)
                || !double.IsFinite(rawLambda2)
                || rawLambda1 < -EigenvalueDomainTolerance
                || rawLambda1 > 1.0 + EigenvalueDomainTolerance
                || rawLambda2 < -EigenvalueDomainTolerance
                || rawLambda2 > 1.0 + EigenvalueDomainTolerance)
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, EigenvalueOutOfDomainReason);
            }

            if (rawLambda1 >= EigenvalueCollinearThreshold || rawLambda2 >= EigenvalueCollinearThreshold)
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, CollinearSeriesReason);
            }

            // Round only tiny negative floating-point noise in [-1e-12, 0.0) to 0.0
            double lambda1 = rawLambda1 < 0.0 ? 0.0 : rawLambda1;
            double lambda2 = rawLambda2 < 0.0 ? 0.0 : rawLambda2;

            // Eigenvector u1 corresponding to rawLambda1
            double vecU0;
            double vecU1;
            if (Math.Abs(aOff) > CovarianceZeroTolerance)
            {
                double c1x = aOff;
                double c1y = rawLambda1 - a00;
                double norm1Sq = (c1x * c1x) + (c1y * c1y);

                double c2x = rawLambda1 - a11;
                double c2y = aOff;
                double norm2Sq = (c2x * c2x) + (c2y * c2y);

                if (norm1Sq >= norm2Sq)
                {
                    double invNorm = 1.0 / Math.Sqrt(norm1Sq);
                    vecU0 = c1x * invNorm;
                    vecU1 = c1y * invNorm;
                }
                else
                {
                    double invNorm = 1.0 / Math.Sqrt(norm2Sq);
                    vecU0 = c2x * invNorm;
                    vecU1 = c2y * invNorm;
                }
            }
            else if (a00 >= a11)
            {
                vecU0 = 1.0;
                vecU1 = 0.0;
            }
            else
            {
                vecU0 = 0.0;
                vecU1 = 1.0;
            }

            // Transform back to original coordinates: v1 = (L^-1)^T * u1
            double v1A = (linv00 * vecU0) + (linv10 * vecU1);
            double v1B = linv11 * vecU1;

            double maxEigenRank0 = -effectiveSampleSize * Math.Log(1.0 - lambda1);
            double rank1MaxEigen = -effectiveSampleSize * Math.Log(1.0 - lambda2);
            double traceRank0 = maxEigenRank0 + rank1MaxEigen;
            double rank1Trace = rank1MaxEigen;

            if (!double.IsFinite(traceRank0)
                || !double.IsFinite(maxEigenRank0)
                || !double.IsFinite(rank1Trace)
                || !double.IsFinite(rank1MaxEigen))
            {
                return CreateUnassessed(arDiffLags, effectiveSampleSize, NonFiniteStatisticReason);
            }

            int rank95 = 0;
            if (traceRank0 > TraceCritical95Rank0 && maxEigenRank0 > MaxEigenCritical95Rank0)
            {
                rank95 = (rank1Trace > Rank1TraceCritical95 && rank1MaxEigen > Rank1MaxEigenCritical95) ? 2 : 1;
            }

            // Relative eigenvector degeneracy guard
            double vecNorm = double.Hypot(v1A, v1B);
            HonestValue<double?> normalizedHedgeRatio;
            if (!double.IsFinite(vecNorm) || vecNorm <= 0.0 || Math.Abs(v1A) <= EigenvectorZeroTolerance * vecNorm)
            {
                normalizedHedgeRatio = HonestValue<double?>.Unassessed(DegenerateEigenvectorReason);
            }
            else
            {
                double ratio = -v1B / v1A;
                normalizedHedgeRatio = double.IsFinite(ratio)
                    ? HonestValue<double?>.Calculated(ratio)
                    : HonestValue<double?>.Unassessed(DegenerateEigenvectorReason);
            }

            return new JohansenResult(
                ArDiffLags: arDiffLags,
                DeterministicOrder: PairTradingDefaults.JohansenDeterministicOrder,
                CointegrationRank95: rank95,
                TraceStatRank0: HonestValue<double?>.Calculated(traceRank0),
                TraceCritical95Rank0: HonestValue<double?>.Calculated(TraceCritical95Rank0),
                MaxEigenStatRank0: HonestValue<double?>.Calculated(maxEigenRank0),
                MaxEigenCritical95Rank0: HonestValue<double?>.Calculated(MaxEigenCritical95Rank0),
                Rank1TraceStatistic: HonestValue<double?>.Calculated(rank1Trace),
                Rank1MaxEigenStatistic: HonestValue<double?>.Calculated(rank1MaxEigen),
                Rank1TraceCritical95: Rank1TraceCritical95,
                Rank1MaxEigenCritical95: Rank1MaxEigenCritical95,
                NormalizedHedgeRatio: normalizedHedgeRatio,
                SampleSize: effectiveSampleSize);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(designBasePool);
            ArrayPool<double>.Shared.Return(designWorkPool);
            ArrayPool<double>.Shared.Return(rhsWorkPool);
            ArrayPool<double>.Shared.Return(depWorkPool);
            ArrayPool<double>.Shared.Return(betaPool);
            ArrayPool<double>.Shared.Return(r0APool);
            ArrayPool<double>.Shared.Return(r0BPool);
            ArrayPool<double>.Shared.Return(r1APool);
            ArrayPool<double>.Shared.Return(r1BPool);
        }
    }

    private static bool TryConcentrateColumn(
        ReadOnlySpan<double> designBase,
        Span<double> designWork,
        Span<double> rhsWork,
        Span<double> beta,
        int rows,
        int cols,
        ReadOnlySpan<double> dependent,
        Span<double> residuals)
    {
        designBase.CopyTo(designWork);
        dependent.CopyTo(rhsWork);

        if (!SmallMatrixMath.TryHouseholderQr(designWork, rows, cols, rhsWork, out _))
        {
            return false;
        }

        SmallMatrixMath.SolveUpperTriangular(designWork, cols, rhsWork, beta);

        for (int c = 0; c < cols; c++)
        {
            if (!double.IsFinite(beta[c]))
            {
                return false;
            }
        }

        for (int row = 0; row < rows; row++)
        {
            int rowOffset = row * cols;
            double fitted = 0.0;
            for (int c = 0; c < cols; c++)
            {
                fitted += designBase[rowOffset + c] * beta[c];
            }

            double resid = dependent[row] - fitted;
            if (!double.IsFinite(resid))
            {
                return false;
            }

            residuals[row] = resid;
        }

        return true;
    }

    private static double Dot(ReadOnlySpan<double> left, ReadOnlySpan<double> right)
    {
        double sum = 0.0;
        for (int i = 0; i < left.Length; i++)
        {
            sum += left[i] * right[i];
        }

        return sum;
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

    private static JohansenResult CreateUnassessed(int arDiffLags, int sampleSize, string reason) =>
        new(
            ArDiffLags: arDiffLags,
            DeterministicOrder: PairTradingDefaults.JohansenDeterministicOrder,
            CointegrationRank95: 0,
            TraceStatRank0: HonestValue<double?>.Unassessed(reason),
            TraceCritical95Rank0: HonestValue<double?>.Calculated(TraceCritical95Rank0),
            MaxEigenStatRank0: HonestValue<double?>.Unassessed(reason),
            MaxEigenCritical95Rank0: HonestValue<double?>.Calculated(MaxEigenCritical95Rank0),
            Rank1TraceStatistic: HonestValue<double?>.Unassessed(reason),
            Rank1MaxEigenStatistic: HonestValue<double?>.Unassessed(reason),
            Rank1TraceCritical95: Rank1TraceCritical95,
            Rank1MaxEigenCritical95: Rank1MaxEigenCritical95,
            NormalizedHedgeRatio: HonestValue<double?>.Unassessed(reason),
            SampleSize: sampleSize);
}
