#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Pure statistical arbitrage kernels for Phase 2B PCA eigenportfolios (Correlation default / Covariance)
/// and explicit ETF factor residual regression with cumulative-residual OU s-score estimation.
/// </summary>
internal static class PcaAndFactorResidualKernel
{
    public const int MinPcaAssets = 3;
    public const int DefaultMaxPcaAssets = PairTradingDefaults.DefaultMaxPcaAssets;
    public const int MaxSupportedPcaAssets = 50;
    public const int MinPcaObservationsFloor = 30;

    public const int MinFactorCount = 1;
    public const int MaxFactorCount = 5;

    public const double ZeroVarianceTolerance = 1e-12;
    public const double NearDegenerateRelativeGapThreshold = 1e-8;
    public const double FactorConditionNumberThreshold = 1e10;

    public const string PcaNearDegenerateEigenvalueWarning = "PCA_NEAR_DEGENERATE_EIGENVALUE";

    /// <summary>
    /// Computes PCA eigenportfolios from a row-major return matrix (<paramref name="observationCount"/> rows
    /// by <paramref name="assetCount"/> columns) using unbiased sample standard deviations/covariances (<c>ddof=1</c>).
    /// </summary>
    public static PcaEigenportfolioResult RunPcaEigenportfolios(
        IReadOnlyList<string> symbols,
        ReadOnlySpan<double> returnsRowMajor,
        int observationCount,
        int assetCount,
        PcaMatrixMode mode = PcaMatrixMode.Correlation,
        int? topComponents = null,
        int maxAssets = DefaultMaxPcaAssets)
    {
        ArgumentNullException.ThrowIfNull(symbols);

        int effectiveMaxAssets = Math.Min(maxAssets, MaxSupportedPcaAssets);
        if (assetCount < MinPcaAssets || assetCount > effectiveMaxAssets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(assetCount),
                assetCount,
                FormattableString.Invariant($"PCA asset count must be between {MinPcaAssets} and {effectiveMaxAssets}."));
        }

        if (symbols.Count != assetCount)
        {
            throw new ArgumentException("Symbol list count must match assetCount.", nameof(symbols));
        }

        if (observationCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(observationCount), observationCount, "Observation count must be non-negative.");
        }

        long expectedLenLong = (long)observationCount * assetCount;
        if (expectedLenLong > int.MaxValue || returnsRowMajor.Length < expectedLenLong)
        {
            throw new ArgumentException("returnsRowMajor length is smaller than observationCount * assetCount.", nameof(returnsRowMajor));
        }

        int effectiveTop = topComponents ?? Math.Min(3, assetCount);
        if (effectiveTop < 1 || effectiveTop > assetCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(topComponents),
                effectiveTop,
                FormattableString.Invariant($"PCA topComponents must be between 1 and {assetCount}."));
        }

        ImmutableArray<string> symbolArray = CopySymbols(symbols);
        int minRequiredObs = Math.Max(MinPcaObservationsFloor, assetCount + 1);
        if (observationCount < minRequiredObs)
        {
            return CreateUnassessedPca(
                symbolArray,
                assetCount,
                observationCount,
                mode,
                effectiveTop,
                PairTradingReasonCodes.InsufficientSample);
        }

        int totalCells = (int)expectedLenLong;
        for (int i = 0; i < totalCells; i++)
        {
            if (!double.IsFinite(returnsRowMajor[i]))
            {
                return CreateUnassessedPca(
                    symbolArray,
                    assetCount,
                    observationCount,
                    mode,
                    effectiveTop,
                    PairTradingReasonCodes.NonFiniteInput);
            }
        }

        int n = assetCount;
        int nn = n * n;
        double[] meansPool = ArrayPool<double>.Shared.Rent(n);
        double[] stdsPool = ArrayPool<double>.Shared.Rent(n);
        double[] matPool = ArrayPool<double>.Shared.Rent(nn);
        double[] eigvalsPool = ArrayPool<double>.Shared.Rent(n);
        double[] eigvecsPool = ArrayPool<double>.Shared.Rent(nn);
        double[] vecWorkPool = ArrayPool<double>.Shared.Rent(n);
        double[] weightWorkPool = ArrayPool<double>.Shared.Rent(n);

        try
        {
            Span<double> means = meansPool.AsSpan(0, n);
            Span<double> stds = stdsPool.AsSpan(0, n);
            Span<double> mat = matPool.AsSpan(0, nn);
            Span<double> eigvals = eigvalsPool.AsSpan(0, n);
            Span<double> eigvecs = eigvecsPool.AsSpan(0, nn);
            Span<double> vecWork = vecWorkPool.AsSpan(0, n);
            Span<double> weightWork = weightWorkPool.AsSpan(0, n);

            means.Clear();
            for (int t = 0; t < observationCount; t++)
            {
                int rowOffset = t * n;
                for (int j = 0; j < n; j++)
                {
                    means[j] += returnsRowMajor[rowOffset + j];
                }
            }

            double invT = 1.0 / observationCount;
            for (int j = 0; j < n; j++)
            {
                means[j] *= invT;
            }

            double invDof = 1.0 / (observationCount - 1);
            stds.Clear();
            for (int t = 0; t < observationCount; t++)
            {
                int rowOffset = t * n;
                for (int j = 0; j < n; j++)
                {
                    double diff = returnsRowMajor[rowOffset + j] - means[j];
                    stds[j] += diff * diff;
                }
            }

            for (int j = 0; j < n; j++)
            {
                double std = Math.Sqrt(stds[j] * invDof);
                stds[j] = std;
                if (mode == PcaMatrixMode.Correlation && (!double.IsFinite(std) || std <= ZeroVarianceTolerance))
                {
                    return CreateUnassessedPca(
                        symbolArray,
                        n,
                        observationCount,
                        mode,
                        effectiveTop,
                        PairTradingReasonCodes.ZeroVarianceAsset);
                }
            }

            // Build sample correlation or covariance matrix (ddof = 1).
            mat.Clear();
            if (mode == PcaMatrixMode.Correlation)
            {
                for (int t = 0; t < observationCount; t++)
                {
                    int rowOffset = t * n;
                    for (int i = 0; i < n; i++)
                    {
                        double zi = (returnsRowMajor[rowOffset + i] - means[i]) / stds[i];
                        int matRow = i * n;
                        for (int j = i; j < n; j++)
                        {
                            double zj = (returnsRowMajor[rowOffset + j] - means[j]) / stds[j];
                            mat[matRow + j] += zi * zj;
                        }
                    }
                }
            }
            else
            {
                for (int t = 0; t < observationCount; t++)
                {
                    int rowOffset = t * n;
                    for (int i = 0; i < n; i++)
                    {
                        double xi = returnsRowMajor[rowOffset + i] - means[i];
                        int matRow = i * n;
                        for (int j = i; j < n; j++)
                        {
                            double xj = returnsRowMajor[rowOffset + j] - means[j];
                            mat[matRow + j] += xi * xj;
                        }
                    }
                }
            }

            for (int i = 0; i < n; i++)
            {
                int matRow = i * n;
                mat[matRow + i] *= invDof;
                for (int j = i + 1; j < n; j++)
                {
                    double val = mat[matRow + j] * invDof;
                    mat[matRow + j] = val;
                    mat[(j * n) + i] = val;
                }
            }

            if (!SmallDenseLinearAlgebra.TrySymmetricEigen(mat, n, eigvals, eigvecs))
            {
                return CreateUnassessedPca(
                    symbolArray,
                    n,
                    observationCount,
                    mode,
                    effectiveTop,
                    PairTradingReasonCodes.SingularCovarianceMatrix);
            }

            double totalVariance = 0.0;
            for (int i = 0; i < n; i++)
            {
                if (eigvals[i] < 0.0)
                {
                    eigvals[i] = 0.0;
                }

                totalVariance += eigvals[i];
            }

            if (!double.IsFinite(totalVariance) || totalVariance <= 0.0)
            {
                return CreateUnassessedPca(
                    symbolArray,
                    n,
                    observationCount,
                    mode,
                    effectiveTop,
                    PairTradingReasonCodes.ZeroVariance);
            }

            var stdsBuilder = ImmutableArray.CreateBuilder<double>(n);
            var eigvalsBuilder = ImmutableArray.CreateBuilder<double>(n);
            var ratiosBuilder = ImmutableArray.CreateBuilder<double>(n);
            for (int i = 0; i < n; i++)
            {
                stdsBuilder.Add(stds[i]);
                eigvalsBuilder.Add(eigvals[i]);
                ratiosBuilder.Add(eigvals[i] / totalVariance);
            }

            var nearDegBuilder = ImmutableArray.CreateBuilder<int>();
            for (int j = 0; j < n - 1; j++)
            {
                double denom = Math.Max(eigvals[j], totalVariance * 1e-12);
                double relGap = (eigvals[j] - eigvals[j + 1]) / denom;
                if (relGap < NearDegenerateRelativeGapThreshold)
                {
                    nearDegBuilder.Add(j);
                }
            }

            ImmutableArray<int> nearDegIndices = nearDegBuilder.ToImmutable();
            bool hasNearDeg = nearDegIndices.Length > 0;
            ImmutableArray<string> warnings = hasNearDeg
                ? ImmutableArray.Create(PcaNearDegenerateEigenvalueWarning)
                : ImmutableArray<string>.Empty;

            var componentsBuilder = ImmutableArray.CreateBuilder<PcaComponentResult>(effectiveTop);
            for (int comp = 0; comp < effectiveTop; comp++)
            {
                for (int row = 0; row < n; row++)
                {
                    vecWork[row] = eigvecs[(row * n) + comp];
                }

                if (!SmallDenseLinearAlgebra.TryNormalizeL2SignPositive(vecWork))
                {
                    return CreateUnassessedPca(
                        symbolArray,
                        n,
                        observationCount,
                        mode,
                        effectiveTop,
                        PairTradingReasonCodes.SingularCovarianceMatrix);
                }

                if (mode == PcaMatrixMode.Correlation)
                {
                    for (int row = 0; row < n; row++)
                    {
                        weightWork[row] = vecWork[row] / stds[row];
                    }
                }
                else
                {
                    vecWork.CopyTo(weightWork);
                }

                // Preserve RawEigenvectorL2's canonical sign orientation instead of re-canonicalizing independently.
                if (!SmallDenseLinearAlgebra.TryNormalizeL1PreservingSign(weightWork))
                {
                    return CreateUnassessedPca(
                        symbolArray,
                        n,
                        observationCount,
                        mode,
                        effectiveTop,
                        PairTradingReasonCodes.SingularCovarianceMatrix);
                }

                var rawVec = ImmutableArray.CreateBuilder<double>(n);
                var wVec = ImmutableArray.CreateBuilder<double>(n);
                for (int row = 0; row < n; row++)
                {
                    rawVec.Add(vecWork[row]);
                    wVec.Add(weightWork[row]);
                }

                componentsBuilder.Add(new PcaComponentResult(
                    ComponentIndex: comp,
                    Eigenvalue: eigvals[comp],
                    ExplainedVarianceRatio: eigvals[comp] / totalVariance,
                    RawEigenvectorL2: rawVec.MoveToImmutable(),
                    PortfolioWeightsL1: wVec.MoveToImmutable()));
            }

            return new PcaEigenportfolioResult(
                Symbols: symbolArray,
                AssetCount: n,
                ReturnObservationCount: observationCount,
                Mode: mode,
                TopComponents: effectiveTop,
                TotalVariance: HonestValue<double?>.Calculated(totalVariance),
                AssetStdDevs: stdsBuilder.MoveToImmutable(),
                AllEigenvalues: eigvalsBuilder.MoveToImmutable(),
                AllExplainedVarianceRatios: ratiosBuilder.MoveToImmutable(),
                Components: componentsBuilder.MoveToImmutable(),
                HasNearDegenerateEigenvalue: hasNearDeg,
                NearDegeneratePairIndices: nearDegIndices,
                Warnings: warnings);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(meansPool);
            ArrayPool<double>.Shared.Return(stdsPool);
            ArrayPool<double>.Shared.Return(matPool);
            ArrayPool<double>.Shared.Return(eigvalsPool);
            ArrayPool<double>.Shared.Return(eigvecsPool);
            ArrayPool<double>.Shared.Return(vecWorkPool);
            ArrayPool<double>.Shared.Return(weightWorkPool);
        }
    }

    /// <summary>
    /// Runs intercept-included OLS factor residual regression (<c>1 &lt;= K &lt;= 5</c>) for a single asset,
    /// checks design-matrix condition number <c>kappa(X) &lt;= 1e10</c>, builds the cumulative residual
    /// spread <c>S_t = sum_{s=0}^t eps_hat_s</c>, and applies <see cref="OuHalfLifeKernel.Estimate"/>.
    /// </summary>
    public static FactorResidualAssetResult RunSingleAssetFactorResidual(
        string symbol,
        ReadOnlySpan<double> assetReturns,
        ReadOnlySpan<double> factorReturnsRowMajor,
        int observationCount,
        int factorCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);

        if (factorCount < MinFactorCount || factorCount > MaxFactorCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(factorCount),
                factorCount,
                FormattableString.Invariant($"Factor count must be between {MinFactorCount} and {MaxFactorCount}."));
        }

        if (observationCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(observationCount), observationCount, "Observation count must be non-negative.");
        }

        long expectedFactorLen = (long)observationCount * factorCount;
        if (assetReturns.Length < observationCount
            || expectedFactorLen > int.MaxValue
            || factorReturnsRowMajor.Length < expectedFactorLen)
        {
            throw new ArgumentException("Input return spans are smaller than expected dimensions.");
        }

        int cols = factorCount + 1;
        if (observationCount < Math.Max(4, cols + 2))
        {
            return CreateUnassessedFactorAsset(
                symbol,
                observationCount,
                factorCount,
                PairTradingReasonCodes.InsufficientSample);
        }

        for (int t = 0; t < observationCount; t++)
        {
            if (!double.IsFinite(assetReturns[t]))
            {
                return CreateUnassessedFactorAsset(
                    symbol,
                    observationCount,
                    factorCount,
                    PairTradingReasonCodes.NonFiniteInput);
            }
        }

        int factorCells = (int)expectedFactorLen;
        for (int i = 0; i < factorCells; i++)
        {
            if (!double.IsFinite(factorReturnsRowMajor[i]))
            {
                return CreateUnassessedFactorAsset(
                    symbol,
                    observationCount,
                    factorCount,
                    PairTradingReasonCodes.NonFiniteInput);
            }
        }

        int xSize = observationCount * cols;
        double[] designPool = ArrayPool<double>.Shared.Rent(xSize);
        double[] coeffsPool = ArrayPool<double>.Shared.Rent(cols);
        double[] residualsPool = ArrayPool<double>.Shared.Rent(observationCount);
        double[] cumSpreadPool = ArrayPool<double>.Shared.Rent(observationCount);

        try
        {
            Span<double> design = designPool.AsSpan(0, xSize);
            Span<double> coeffs = coeffsPool.AsSpan(0, cols);
            Span<double> residuals = residualsPool.AsSpan(0, observationCount);
            Span<double> cumSpread = cumSpreadPool.AsSpan(0, observationCount);

            for (int t = 0; t < observationCount; t++)
            {
                int xRow = t * cols;
                int fRow = t * factorCount;
                design[xRow] = 1.0;
                for (int k = 0; k < factorCount; k++)
                {
                    design[xRow + 1 + k] = factorReturnsRowMajor[fRow + k];
                }
            }

            bool ok = SmallDenseLinearAlgebra.TryHouseholderQrOls(
                design,
                observationCount,
                cols,
                assetReturns.Slice(0, observationCount),
                coeffs,
                out double kappa);

            if (!ok || !double.IsFinite(kappa) || kappa > FactorConditionNumberThreshold)
            {
                return CreateUnassessedFactorAsset(
                    symbol,
                    observationCount,
                    factorCount,
                    PairTradingReasonCodes.CollinearFactors);
            }

            double alpha = coeffs[0];
            var betaBuilder = ImmutableArray.CreateBuilder<double>(factorCount);
            for (int k = 0; k < factorCount; k++)
            {
                betaBuilder.Add(coeffs[1 + k]);
            }

            double residMean = 0.0;
            double runningSum = 0.0;
            var spreadBuilder = ImmutableArray.CreateBuilder<double>(observationCount);
            for (int t = 0; t < observationCount; t++)
            {
                int fRow = t * factorCount;
                double pred = alpha;
                for (int k = 0; k < factorCount; k++)
                {
                    pred += coeffs[1 + k] * factorReturnsRowMajor[fRow + k];
                }

                double eps = assetReturns[t] - pred;
                residuals[t] = eps;
                residMean += eps;
                runningSum += eps;
                cumSpread[t] = runningSum;
                spreadBuilder.Add(runningSum);
            }

            residMean /= observationCount;
            double sumSq = 0.0;
            for (int t = 0; t < observationCount; t++)
            {
                double diff = residuals[t] - residMean;
                sumSq += diff * diff;
            }

            double residStd = Math.Sqrt(sumSq / (observationCount - 1));
            OuHalfLifeResult ou = OuHalfLifeKernel.Estimate(cumSpread);

            return new FactorResidualAssetResult(
                Symbol: symbol,
                ReturnObservationCount: observationCount,
                FactorCount: factorCount,
                ConditionNumber: HonestValue<double?>.Calculated(kappa),
                Alpha: HonestValue<double?>.Calculated(alpha),
                FactorBetas: betaBuilder.MoveToImmutable(),
                ResidualStdDev: HonestValue<double?>.Calculated(residStd),
                LastCumulativeSpread: HonestValue<double?>.Calculated(cumSpread[observationCount - 1]),
                OuDiagnostics: ou,
                CumulativeSpreadSeries: spreadBuilder.MoveToImmutable());
        }
        finally
        {
            ArrayPool<double>.Shared.Return(designPool);
            ArrayPool<double>.Shared.Return(coeffsPool);
            ArrayPool<double>.Shared.Return(residualsPool);
            ArrayPool<double>.Shared.Return(cumSpreadPool);
        }
    }

    /// <summary>
    /// Runs ETF factor residual regression across multiple target assets sharing a common factor return matrix.
    /// </summary>
    public static FactorResidualRegressionResult RunFactorResidualRegression(
        IReadOnlyList<string> symbols,
        ReadOnlySpan<double> assetReturnsRowMajor,
        IReadOnlyList<string> factorSymbols,
        ReadOnlySpan<double> factorReturnsRowMajor,
        int observationCount)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(factorSymbols);

        int assetCount = symbols.Count;
        int factorCount = factorSymbols.Count;
        if (assetCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(symbols), assetCount, "At least one asset symbol is required.");
        }

        if (factorCount < MinFactorCount || factorCount > MaxFactorCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(factorSymbols),
                factorCount,
                FormattableString.Invariant($"Factor count must be between {MinFactorCount} and {MaxFactorCount}."));
        }

        if (observationCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(observationCount), observationCount, "Observation count must be non-negative.");
        }

        long expectedAssetLen = (long)observationCount * assetCount;
        if (expectedAssetLen > int.MaxValue || assetReturnsRowMajor.Length < expectedAssetLen)
        {
            throw new ArgumentException("assetReturnsRowMajor length is smaller than observationCount * assetCount.", nameof(assetReturnsRowMajor));
        }

        double[] colBufferPool = ArrayPool<double>.Shared.Rent(Math.Max(1, observationCount));
        try
        {
            Span<double> colBuffer = colBufferPool.AsSpan(0, observationCount);
            var resultsBuilder = ImmutableArray.CreateBuilder<FactorResidualAssetResult>(assetCount);

            for (int a = 0; a < assetCount; a++)
            {
                for (int t = 0; t < observationCount; t++)
                {
                    colBuffer[t] = assetReturnsRowMajor[(t * assetCount) + a];
                }

                resultsBuilder.Add(RunSingleAssetFactorResidual(
                    symbols[a],
                    colBuffer,
                    factorReturnsRowMajor,
                    observationCount,
                    factorCount));
            }

            return new FactorResidualRegressionResult(
                Symbols: CopySymbols(symbols),
                FactorSymbols: CopySymbols(factorSymbols),
                ReturnObservationCount: observationCount,
                AssetResults: resultsBuilder.MoveToImmutable(),
                Warnings: ImmutableArray<string>.Empty);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(colBufferPool);
        }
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

    private static PcaEigenportfolioResult CreateUnassessedPca(
        ImmutableArray<string> symbols,
        int assetCount,
        int observationCount,
        PcaMatrixMode mode,
        int topComponents,
        string reasonCode) =>
        new(
            Symbols: symbols,
            AssetCount: assetCount,
            ReturnObservationCount: observationCount,
            Mode: mode,
            TopComponents: topComponents,
            TotalVariance: HonestValue<double?>.Unassessed(reasonCode),
            AssetStdDevs: ImmutableArray<double>.Empty,
            AllEigenvalues: ImmutableArray<double>.Empty,
            AllExplainedVarianceRatios: ImmutableArray<double>.Empty,
            Components: ImmutableArray<PcaComponentResult>.Empty,
            HasNearDegenerateEigenvalue: false,
            NearDegeneratePairIndices: ImmutableArray<int>.Empty,
            Warnings: ImmutableArray<string>.Empty);

    private static FactorResidualAssetResult CreateUnassessedFactorAsset(
        string symbol,
        int observationCount,
        int factorCount,
        string reasonCode) =>
        new(
            Symbol: symbol,
            ReturnObservationCount: observationCount,
            FactorCount: factorCount,
            ConditionNumber: HonestValue<double?>.Unassessed(reasonCode),
            Alpha: HonestValue<double?>.Unassessed(reasonCode),
            FactorBetas: ImmutableArray<double>.Empty,
            ResidualStdDev: HonestValue<double?>.Unassessed(reasonCode),
            LastCumulativeSpread: HonestValue<double?>.Unassessed(reasonCode),
            OuDiagnostics: null,
            CumulativeSpreadSeries: ImmutableArray<double>.Empty);
}
