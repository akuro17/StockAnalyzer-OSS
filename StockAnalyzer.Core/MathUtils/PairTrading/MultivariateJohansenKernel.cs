#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Pure multivariate Johansen (1988, 1991) maximum-likelihood VECM cointegration kernel
/// supporting 2 to 10 assets (default cap 5), deterministic orders <c>-1, 0, 1</c>,
/// Osterwald-Lenum (1992) Table 0/1/2 critical values (90%/95%/99%), L1-normalized
/// cointegrating vectors, and adjustment speed matrices.
/// </summary>
internal static class MultivariateJohansenKernel
{
    public const int MinAssets = 2;
    public const int DefaultMaxAssets = PairTradingDefaults.DefaultMaxJohansenAssets;
    public const int MaxSupportedAssets = 10;

    private const double EigenvalueDomainTolerance = 1e-12;
    private const double EigenvalueCollinearThreshold = 1.0 - 1e-15;
    private const double QrRelativePivotTolerance = 1e-12;

    // Osterwald-Lenum (1992) / statsmodels coint_tables.py critical values.
    // Indexed by [p - r - 1][levelIndex] where p - r in 1..10 and levelIndex in {0: 90%, 1: 95%, 2: 99%}.
    private static readonly double[,] TraceCritTable0 =
    {
        { 2.9762, 4.1296, 6.9406 },
        { 10.4741, 12.3212, 16.3640 },
        { 21.7781, 24.2761, 29.5147 },
        { 37.0339, 40.1749, 46.5716 },
        { 56.2839, 60.0627, 67.6367 },
        { 79.5329, 83.9383, 92.7136 },
        { 106.7351, 111.7797, 121.7375 },
        { 137.9954, 143.6691, 154.7977 },
        { 173.2292, 179.5199, 191.8122 },
        { 212.4721, 219.4051, 232.8291 },
    };

    private static readonly double[,] TraceCritTable1 =
    {
        { 2.7055, 3.8415, 6.6349 },
        { 13.4294, 15.4943, 19.9349 },
        { 27.0669, 29.7961, 35.4628 },
        { 44.4929, 47.8545, 54.6815 },
        { 65.8202, 69.8189, 77.8202 },
        { 91.1090, 95.7542, 104.9637 },
        { 120.3673, 125.6185, 135.9825 },
        { 153.6341, 159.5290, 171.0905 },
        { 190.8714, 197.3772, 210.0366 },
        { 232.1030, 239.2468, 253.2526 },
    };

    private static readonly double[,] TraceCritTable2 =
    {
        { 2.7055, 3.8415, 6.6349 },
        { 16.1619, 18.3985, 23.1485 },
        { 32.0645, 35.0116, 41.0815 },
        { 51.6492, 55.2459, 62.5202 },
        { 75.1027, 79.3422, 87.7748 },
        { 102.4674, 107.3429, 116.9829 },
        { 133.7852, 139.2780, 150.0778 },
        { 169.0618, 175.1584, 187.1891 },
        { 208.3582, 215.1268, 228.2226 },
        { 251.6293, 259.0267, 273.3838 },
    };

    private static readonly double[,] MaxEigenCritTable0 =
    {
        { 2.9762, 4.1296, 6.9406 },
        { 9.4748, 11.2246, 15.0923 },
        { 15.7175, 17.7961, 22.2519 },
        { 21.8370, 24.1592, 29.0609 },
        { 27.9160, 30.4428, 35.7359 },
        { 33.9271, 36.6301, 42.2333 },
        { 39.9085, 42.7679, 48.6606 },
        { 45.8930, 48.8795, 55.0335 },
        { 51.8528, 54.9629, 61.3449 },
        { 57.7954, 61.0404, 67.6415 },
    };

    private static readonly double[,] MaxEigenCritTable1 =
    {
        { 2.7055, 3.8415, 6.6349 },
        { 12.2971, 14.2639, 18.5200 },
        { 18.8928, 21.1314, 25.8650 },
        { 25.1236, 27.5858, 32.7172 },
        { 31.2379, 33.8777, 39.3693 },
        { 37.2786, 40.0763, 45.8662 },
        { 43.2947, 46.2299, 52.3069 },
        { 49.2855, 52.3622, 58.6634 },
        { 55.2412, 58.4332, 64.9960 },
        { 61.2041, 64.5040, 71.2525 },
    };

    private static readonly double[,] MaxEigenCritTable2 =
    {
        { 2.7055, 3.8415, 6.6349 },
        { 15.0006, 17.1481, 21.7465 },
        { 21.8731, 24.2522, 29.2631 },
        { 28.2398, 30.8151, 36.1930 },
        { 34.4202, 37.1646, 42.8612 },
        { 40.5244, 43.4183, 49.4095 },
        { 46.5583, 49.5875, 55.8171 },
        { 52.5858, 55.7302, 62.1741 },
        { 58.5316, 61.8051, 68.5030 },
        { 64.5292, 67.9040, 74.7434 },
    };

    /// <summary>
    /// Returns the Osterwald-Lenum (1992) Trace critical values <c>(90%, 95%, 99%)</c>
    /// for <paramref name="detOrder"/> in <c>{-1, 0, 1}</c> and <paramref name="dimensionMinusRank"/> in <c>1..10</c>.
    /// </summary>
    public static (double Crit90, double Crit95, double Crit99) GetTraceCriticalValues(
        int detOrder,
        int dimensionMinusRank)
    {
        double[,] table = SelectTraceTable(detOrder);
        int row = ValidateDimensionMinusRank(dimensionMinusRank);
        return (table[row, 0], table[row, 1], table[row, 2]);
    }

    /// <summary>
    /// Returns the Osterwald-Lenum (1992) Max-Eigenvalue critical values <c>(90%, 95%, 99%)</c>
    /// for <paramref name="detOrder"/> in <c>{-1, 0, 1}</c> and <paramref name="dimensionMinusRank"/> in <c>1..10</c>.
    /// </summary>
    public static (double Crit90, double Crit95, double Crit99) GetMaxEigenCriticalValues(
        int detOrder,
        int dimensionMinusRank)
    {
        double[,] table = SelectMaxEigenTable(detOrder);
        int row = ValidateDimensionMinusRank(dimensionMinusRank);
        return (table[row, 0], table[row, 1], table[row, 2]);
    }

    /// <summary>
    /// Runs the multivariate Johansen cointegration test on a row-major log-price matrix
    /// (<paramref name="observationCount"/> rows by <paramref name="assetCount"/> columns).
    /// </summary>
    public static MultivariateJohansenResult Run(
        IReadOnlyList<string> symbols,
        ReadOnlySpan<double> logPricesRowMajor,
        int observationCount,
        int assetCount,
        int detOrder = PairTradingDefaults.JohansenDeterministicOrder,
        int arDiffLags = PairTradingDefaults.DefaultJohansenArDiffLags)
    {
        ArgumentNullException.ThrowIfNull(symbols);

        if (assetCount < MinAssets || assetCount > MaxSupportedAssets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(assetCount),
                assetCount,
                FormattableString.Invariant($"Multivariate Johansen asset count must be between {MinAssets} and {MaxSupportedAssets}."));
        }

        if (symbols.Count != assetCount)
        {
            throw new ArgumentException("Symbol list count must match assetCount.", nameof(symbols));
        }

        if (detOrder < -1 || detOrder > 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(detOrder),
                detOrder,
                "Johansen deterministic order must be -1, 0, or 1.");
        }

        PairTradingDefaults.ValidateJohansenArDiffLags(arDiffLags);

        if (observationCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(observationCount), observationCount, "Observation count must be non-negative.");
        }

        long expectedLenLong = (long)observationCount * assetCount;
        if (expectedLenLong > int.MaxValue || logPricesRowMajor.Length < expectedLenLong)
        {
            throw new ArgumentException("logPricesRowMajor length is smaller than observationCount * assetCount.", nameof(logPricesRowMajor));
        }

        ImmutableArray<string> symbolArray = CopySymbols(symbols);
        int n = assetCount;
        int k = arDiffLags;
        int dCols = detOrder + 1;
        int minRequiredT = (n * (k + 1)) + k + dCols + 2;
        int tEff = Math.Max(0, observationCount - k - 1);

        if (observationCount < minRequiredT)
        {
            return CreateUnassessed(
                symbolArray,
                n,
                observationCount,
                tEff,
                detOrder,
                k,
                minRequiredT,
                PairTradingReasonCodes.JohansenInsufficientDof);
        }

        int totalCells = (int)expectedLenLong;
        for (int i = 0; i < totalCells; i++)
        {
            if (!double.IsFinite(logPricesRowMajor[i]))
            {
                return CreateUnassessed(
                    symbolArray,
                    n,
                    observationCount,
                    tEff,
                    detOrder,
                    k,
                    minRequiredT,
                    PairTradingReasonCodes.NonFiniteInput);
            }
        }

        int zCols = dCols + (n * k);
        int rSize = tEff * n;
        int zSize = tEff * zCols;
        int nn = n * n;

        double[] r0Pool = ArrayPool<double>.Shared.Rent(rSize);
        double[] r1Pool = ArrayPool<double>.Shared.Rent(rSize);
        double[] zPool = zSize > 0 ? ArrayPool<double>.Shared.Rent(zSize) : Array.Empty<double>();
        double[] s00Pool = ArrayPool<double>.Shared.Rent(nn);
        double[] s01Pool = ArrayPool<double>.Shared.Rent(nn);
        double[] s11Pool = ArrayPool<double>.Shared.Rent(nn);
        double[] l00Pool = ArrayPool<double>.Shared.Rent(nn);
        double[] xPool = ArrayPool<double>.Shared.Rent(nn);
        double[] mPool = ArrayPool<double>.Shared.Rent(nn);
        double[] eigvalsPool = ArrayPool<double>.Shared.Rent(n);
        double[] eigvecsPool = ArrayPool<double>.Shared.Rent(nn);
        double[] betaPool = ArrayPool<double>.Shared.Rent(nn);
        double[] gramPool = ArrayPool<double>.Shared.Rent(nn);
        double[] gramInvPool = ArrayPool<double>.Shared.Rent(nn);
        double[] alphaPool = ArrayPool<double>.Shared.Rent(nn);
        double[] colWorkPool = ArrayPool<double>.Shared.Rent(n);
        double[] colOutPool = ArrayPool<double>.Shared.Rent(n);

        try
        {
            Span<double> r0 = r0Pool.AsSpan(0, rSize);
            Span<double> r1 = r1Pool.AsSpan(0, rSize);
            Span<double> z = zSize > 0 ? zPool.AsSpan(0, zSize) : Span<double>.Empty;
            Span<double> s00 = s00Pool.AsSpan(0, nn);
            Span<double> s01 = s01Pool.AsSpan(0, nn);
            Span<double> s11 = s11Pool.AsSpan(0, nn);
            Span<double> l00 = l00Pool.AsSpan(0, nn);
            Span<double> xMat = xPool.AsSpan(0, nn);
            Span<double> mMat = mPool.AsSpan(0, nn);
            Span<double> eigvals = eigvalsPool.AsSpan(0, n);
            Span<double> eigvecs = eigvecsPool.AsSpan(0, nn);
            Span<double> betaMat = betaPool.AsSpan(0, nn);
            Span<double> gram = gramPool.AsSpan(0, nn);
            Span<double> gramInv = gramInvPool.AsSpan(0, nn);
            Span<double> alphaMat = alphaPool.AsSpan(0, nn);
            Span<double> colWork = colWorkPool.AsSpan(0, n);
            Span<double> colOut = colOutPool.AsSpan(0, n);

            // Populate Y_diff (r0), Y_{t-1} (r1), and Z_t for t = k+1 .. T-1 (row = 0 .. tEff-1).
            for (int row = 0; row < tEff; row++)
            {
                int tPrev = k + row;
                int tCurr = tPrev + 1;
                int rowOffset = row * n;

                for (int j = 0; j < n; j++)
                {
                    double yPrev = logPricesRowMajor[(tPrev * n) + j];
                    double yCurr = logPricesRowMajor[(tCurr * n) + j];
                    r0[rowOffset + j] = yCurr - yPrev;
                    r1[rowOffset + j] = yPrev;
                }

                if (zCols > 0)
                {
                    int zRowOffset = row * zCols;
                    int colCursor = 0;
                    if (detOrder == 0)
                    {
                        z[zRowOffset + colCursor] = 1.0;
                        colCursor++;
                    }
                    else if (detOrder == 1)
                    {
                        z[zRowOffset + colCursor] = 1.0;
                        colCursor++;
                        z[zRowOffset + colCursor] = row;
                        colCursor++;
                    }

                    for (int lag = 1; lag <= k; lag++)
                    {
                        int dyIdx = k - lag + row;
                        int yBefore = dyIdx * n;
                        int yAfter = (dyIdx + 1) * n;
                        for (int j = 0; j < n; j++)
                        {
                            z[zRowOffset + colCursor] = logPricesRowMajor[yAfter + j] - logPricesRowMajor[yBefore + j];
                            colCursor++;
                        }
                    }
                }
            }

            if (zCols > 0)
            {
                if (!SmallDenseLinearAlgebra.TryHouseholderQrProjectResiduals(z, tEff, zCols, r0, n, QrRelativePivotTolerance)
                    || !SmallDenseLinearAlgebra.TryHouseholderQrProjectResiduals(z, tEff, zCols, r1, n, QrRelativePivotTolerance))
                {
                    return CreateUnassessed(
                        symbolArray,
                        n,
                        observationCount,
                        tEff,
                        detOrder,
                        k,
                        minRequiredT,
                        PairTradingReasonCodes.SingularCovarianceMatrix);
                }
            }

            // Compute S00 = R0^T R0 / tEff, S01 = R0^T R1 / tEff, S11 = R1^T R1 / tEff.
            s00.Clear();
            s01.Clear();
            s11.Clear();
            double invTEff = 1.0 / tEff;

            for (int row = 0; row < tEff; row++)
            {
                int rowOffset = row * n;
                for (int i = 0; i < n; i++)
                {
                    double r0i = r0[rowOffset + i];
                    double r1i = r1[rowOffset + i];
                    int matRow = i * n;
                    for (int j = 0; j < n; j++)
                    {
                        double r0j = r0[rowOffset + j];
                        double r1j = r1[rowOffset + j];
                        s00[matRow + j] += r0i * r0j;
                        s01[matRow + j] += r0i * r1j;
                        s11[matRow + j] += r1i * r1j;
                    }
                }
            }

            for (int i = 0; i < n; i++)
            {
                int rowI = i * n;
                for (int j = 0; j < n; j++)
                {
                    s01[rowI + j] *= invTEff;
                }

                s00[rowI + i] *= invTEff;
                s11[rowI + i] *= invTEff;
                for (int j = i + 1; j < n; j++)
                {
                    double sym00 = 0.5 * (s00[rowI + j] + s00[(j * n) + i]) * invTEff;
                    double sym11 = 0.5 * (s11[rowI + j] + s11[(j * n) + i]) * invTEff;
                    s00[rowI + j] = sym00;
                    s00[(j * n) + i] = sym00;
                    s11[rowI + j] = sym11;
                    s11[(j * n) + i] = sym11;
                }
            }

            // Verify S00 SPD via Cholesky (S11 SPD is validated inside TryGeneralizedSymmetricEigen).
            if (!SmallDenseLinearAlgebra.TryCholesky(s00, n, l00))
            {
                return CreateUnassessed(
                    symbolArray,
                    n,
                    observationCount,
                    tEff,
                    detOrder,
                    k,
                    minRequiredT,
                    PairTradingReasonCodes.SingularCovarianceMatrix);
            }

            // Solve L00 * X = S01 column by column, then M = X^T * X (symmetrized).
            for (int col = 0; col < n; col++)
            {
                for (int row = 0; row < n; row++)
                {
                    colWork[row] = s01[(row * n) + col];
                }

                if (!SmallDenseLinearAlgebra.TryForwardSolve(l00, n, colWork, colOut))
                {
                    return CreateUnassessed(
                        symbolArray,
                        n,
                        observationCount,
                        tEff,
                        detOrder,
                        k,
                        minRequiredT,
                        PairTradingReasonCodes.SingularCovarianceMatrix);
                }

                for (int row = 0; row < n; row++)
                {
                    xMat[(row * n) + col] = colOut[row];
                }
            }

            for (int i = 0; i < n; i++)
            {
                for (int j = i; j < n; j++)
                {
                    double sum = 0.0;
                    for (int r = 0; r < n; r++)
                    {
                        sum += xMat[(r * n) + i] * xMat[(r * n) + j];
                    }

                    mMat[(i * n) + j] = sum;
                    mMat[(j * n) + i] = sum;
                }
            }

            if (!SmallDenseLinearAlgebra.TryGeneralizedSymmetricEigen(mMat, s11, n, eigvals, eigvecs))
            {
                return CreateUnassessed(
                    symbolArray,
                    n,
                    observationCount,
                    tEff,
                    detOrder,
                    k,
                    minRequiredT,
                    PairTradingReasonCodes.SingularCovarianceMatrix);
            }

            // Eigenvalue domain guards.
            for (int i = 0; i < n; i++)
            {
                double ev = eigvals[i];
                if (!double.IsFinite(ev) || ev < -EigenvalueDomainTolerance || ev >= 1.0)
                {
                    return CreateUnassessed(
                        symbolArray,
                        n,
                        observationCount,
                        tEff,
                        detOrder,
                        k,
                        minRequiredT,
                        PairTradingReasonCodes.EigenvalueOutOfDomain);
                }

                if (ev < 0.0)
                {
                    eigvals[i] = 0.0;
                }
            }

            if (eigvals[0] >= EigenvalueCollinearThreshold)
            {
                return CreateUnassessed(
                    symbolArray,
                    n,
                    observationCount,
                    tEff,
                    detOrder,
                    k,
                    minRequiredT,
                    PairTradingReasonCodes.CollinearSeries);
            }

            // Normalize beta columns (L1 = 1, largest-abs component > 0).
            for (int col = 0; col < n; col++)
            {
                for (int row = 0; row < n; row++)
                {
                    colWork[row] = eigvecs[(row * n) + col];
                }

                if (!SmallDenseLinearAlgebra.TryNormalizeL1SignPositive(colWork))
                {
                    return CreateUnassessed(
                        symbolArray,
                        n,
                        observationCount,
                        tEff,
                        detOrder,
                        k,
                        minRequiredT,
                        PairTradingReasonCodes.SingularCovarianceMatrix);
                }

                for (int row = 0; row < n; row++)
                {
                    betaMat[(row * n) + col] = colWork[row];
                }
            }

            // Compute adjustment speeds alpha = S01 * beta * (beta^T * S11 * beta)^-1.
            // First compute xMat = S11 * beta (reuse xMat buffer).
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    double sum = 0.0;
                    for (int r = 0; r < n; r++)
                    {
                        sum += s11[(i * n) + r] * betaMat[(r * n) + j];
                    }

                    xMat[(i * n) + j] = sum;
                }
            }

            // Gram = beta^T * (S11 * beta), symmetrized.
            for (int i = 0; i < n; i++)
            {
                for (int j = i; j < n; j++)
                {
                    double sum = 0.0;
                    for (int r = 0; r < n; r++)
                    {
                        sum += betaMat[(r * n) + i] * xMat[(r * n) + j];
                    }

                    gram[(i * n) + j] = sum;
                    gram[(j * n) + i] = sum;
                }
            }

            if (!SmallDenseLinearAlgebra.TryInvertSymmetricPositiveDefinite(gram, n, gramInv))
            {
                return CreateUnassessed(
                    symbolArray,
                    n,
                    observationCount,
                    tEff,
                    detOrder,
                    k,
                    minRequiredT,
                    PairTradingReasonCodes.SingularCovarianceMatrix);
            }

            // Reuse xMat = S01 * beta.
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    double sum = 0.0;
                    for (int r = 0; r < n; r++)
                    {
                        sum += s01[(i * n) + r] * betaMat[(r * n) + j];
                    }

                    xMat[(i * n) + j] = sum;
                }
            }

            // alpha = (S01 * beta) * gramInv.
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    double sum = 0.0;
                    for (int r = 0; r < n; r++)
                    {
                        sum += xMat[(i * n) + r] * gramInv[(r * n) + j];
                    }

                    alphaMat[(i * n) + j] = sum;
                }
            }

            // Compute Trace and Max-Eigen statistics and sequential 95% ranks.
            double[] logTerms = new double[n];
            for (int i = 0; i < n; i++)
            {
                logTerms[i] = Math.Log(1.0 - eigvals[i]);
            }

            int traceRank = 0;
            bool traceBroken = false;
            int maxEigenRank = 0;
            bool maxEigenBroken = false;

            var eigenRows = ImmutableArray.CreateBuilder<MultivariateJohansenEigenResult>(n);
            for (int r = 0; r < n; r++)
            {
                double sumLog = 0.0;
                for (int i = r; i < n; i++)
                {
                    sumLog += logTerms[i];
                }

                double traceStat = -tEff * sumLog;
                double maxEigenStat = -tEff * logTerms[r];
                int dimMinusR = n - r;
                (double tr90, double tr95, double tr99) = GetTraceCriticalValues(detOrder, dimMinusR);
                (double me90, double me95, double me99) = GetMaxEigenCriticalValues(detOrder, dimMinusR);

                if (!traceBroken)
                {
                    if (traceStat > tr95)
                    {
                        traceRank = r + 1;
                    }
                    else
                    {
                        traceBroken = true;
                    }
                }

                if (!maxEigenBroken)
                {
                    if (maxEigenStat > me95)
                    {
                        maxEigenRank = r + 1;
                    }
                    else
                    {
                        maxEigenBroken = true;
                    }
                }

                var betaBuilder = ImmutableArray.CreateBuilder<double>(n);
                var alphaBuilder = ImmutableArray.CreateBuilder<double>(n);
                for (int row = 0; row < n; row++)
                {
                    betaBuilder.Add(betaMat[(row * n) + r]);
                    alphaBuilder.Add(alphaMat[(row * n) + r]);
                }

                eigenRows.Add(new MultivariateJohansenEigenResult(
                    RankHypothesis: r,
                    Eigenvalue: HonestValue<double?>.Calculated(eigvals[r]),
                    TraceStatistic: HonestValue<double?>.Calculated(traceStat),
                    TraceCriticalValue90: tr90,
                    TraceCriticalValue95: tr95,
                    TraceCriticalValue99: tr99,
                    MaxEigenStatistic: HonestValue<double?>.Calculated(maxEigenStat),
                    MaxEigenCriticalValue90: me90,
                    MaxEigenCriticalValue95: me95,
                    MaxEigenCriticalValue99: me99,
                    CointegratingVectorL1: betaBuilder.MoveToImmutable(),
                    AdjustmentSpeeds: alphaBuilder.MoveToImmutable()));
            }

            int consensusRank = Math.Min(traceRank, maxEigenRank);

            return new MultivariateJohansenResult(
                Symbols: symbolArray,
                AssetCount: n,
                TotalObservations: observationCount,
                EffectiveSampleSize: tEff,
                DetOrder: detOrder,
                ArDiffLags: k,
                MinRequiredObservations: minRequiredT,
                TraceRank95: HonestValue<int?>.Calculated(traceRank),
                MaxEigenRank95: HonestValue<int?>.Calculated(maxEigenRank),
                ConsensusRank95: HonestValue<int?>.Calculated(consensusRank),
                EigenResults: eigenRows.MoveToImmutable(),
                Warnings: ImmutableArray<string>.Empty);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(r0Pool);
            ArrayPool<double>.Shared.Return(r1Pool);
            if (zPool.Length > 0)
            {
                ArrayPool<double>.Shared.Return(zPool);
            }

            ArrayPool<double>.Shared.Return(s00Pool);
            ArrayPool<double>.Shared.Return(s01Pool);
            ArrayPool<double>.Shared.Return(s11Pool);
            ArrayPool<double>.Shared.Return(l00Pool);
            ArrayPool<double>.Shared.Return(xPool);
            ArrayPool<double>.Shared.Return(mPool);
            ArrayPool<double>.Shared.Return(eigvalsPool);
            ArrayPool<double>.Shared.Return(eigvecsPool);
            ArrayPool<double>.Shared.Return(betaPool);
            ArrayPool<double>.Shared.Return(gramPool);
            ArrayPool<double>.Shared.Return(gramInvPool);
            ArrayPool<double>.Shared.Return(alphaPool);
            ArrayPool<double>.Shared.Return(colWorkPool);
            ArrayPool<double>.Shared.Return(colOutPool);
        }
    }

    private static double[,] SelectTraceTable(int detOrder) => detOrder switch
    {
        -1 => TraceCritTable0,
        0 => TraceCritTable1,
        1 => TraceCritTable2,
        _ => throw new ArgumentOutOfRangeException(nameof(detOrder), detOrder, "Johansen deterministic order must be -1, 0, or 1."),
    };

    private static double[,] SelectMaxEigenTable(int detOrder) => detOrder switch
    {
        -1 => MaxEigenCritTable0,
        0 => MaxEigenCritTable1,
        1 => MaxEigenCritTable2,
        _ => throw new ArgumentOutOfRangeException(nameof(detOrder), detOrder, "Johansen deterministic order must be -1, 0, or 1."),
    };

    private static int ValidateDimensionMinusRank(int dimensionMinusRank)
    {
        if (dimensionMinusRank < 1 || dimensionMinusRank > MaxSupportedAssets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dimensionMinusRank),
                dimensionMinusRank,
                FormattableString.Invariant($"Dimension minus rank must be between 1 and {MaxSupportedAssets}."));
        }

        return dimensionMinusRank - 1;
    }

    private static ImmutableArray<string> CopySymbols(IReadOnlyList<string> symbols)
    {
        var builder = ImmutableArray.CreateBuilder<string>(symbols.Count);
        for (int i = 0; i < symbols.Count; i++)
        {
            builder.Add(symbols[i]);
        }

        return builder.MoveToImmutable();
    }

    private static MultivariateJohansenResult CreateUnassessed(
        ImmutableArray<string> symbols,
        int assetCount,
        int totalObservations,
        int effectiveSampleSize,
        int detOrder,
        int arDiffLags,
        int minRequiredObservations,
        string reasonCode)
    {
        var rows = ImmutableArray.CreateBuilder<MultivariateJohansenEigenResult>(assetCount);
        for (int r = 0; r < assetCount; r++)
        {
            int dimMinusR = assetCount - r;
            (double tr90, double tr95, double tr99) = GetTraceCriticalValues(detOrder, dimMinusR);
            (double me90, double me95, double me99) = GetMaxEigenCriticalValues(detOrder, dimMinusR);
            rows.Add(new MultivariateJohansenEigenResult(
                RankHypothesis: r,
                Eigenvalue: HonestValue<double?>.Unassessed(reasonCode),
                TraceStatistic: HonestValue<double?>.Unassessed(reasonCode),
                TraceCriticalValue90: tr90,
                TraceCriticalValue95: tr95,
                TraceCriticalValue99: tr99,
                MaxEigenStatistic: HonestValue<double?>.Unassessed(reasonCode),
                MaxEigenCriticalValue90: me90,
                MaxEigenCriticalValue95: me95,
                MaxEigenCriticalValue99: me99,
                CointegratingVectorL1: ImmutableArray<double>.Empty,
                AdjustmentSpeeds: ImmutableArray<double>.Empty));
        }

        return new MultivariateJohansenResult(
            Symbols: symbols,
            AssetCount: assetCount,
            TotalObservations: totalObservations,
            EffectiveSampleSize: effectiveSampleSize,
            DetOrder: detOrder,
            ArDiffLags: arDiffLags,
            MinRequiredObservations: minRequiredObservations,
            TraceRank95: HonestValue<int?>.Unassessed(reasonCode),
            MaxEigenRank95: HonestValue<int?>.Unassessed(reasonCode),
            ConsensusRank95: HonestValue<int?>.Unassessed(reasonCode),
            EigenResults: rows.MoveToImmutable(),
            Warnings: ImmutableArray<string>.Empty);
    }
}
