using System;
using System.Buffers;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Zero-allocation weighted statistics, Mahalanobis distance, centered/column-scaled OLS and Ridge regression
/// (delegating to <see cref="SmallMatrixMath"/>), causal polynomial extrapolation, and PCA projection
/// (delegating to <see cref="DslLinearAlgebraMath.MatEigenSym"/>).
/// All flattened 2D matrices use Row-Major layout (<c>row * cols + col</c>).
/// </summary>
public static partial class DslRegressionMath
{
    public const int MaxFeatures = DslLinearAlgebraMath.MaxMatrixDim; // 16
    public const int MaxObservations = DslArrayArena.MaxArrayLength;  // 512
    public const int MaxPolyDegree = 6;
    public const int MaxPolyHorizon = 10;
    public const double MinRidgeLambda = 1e-12;

    // ---- Weighted Mean & Variance ----

    private static MathErrorCode TryGetMaxNonNegativeWeight(ReadOnlySpan<decimal> weights, out decimal maxW)
    {
        maxW = 0m;
        for (int i = 0; i < weights.Length; i++)
        {
            decimal w = weights[i];
            if (w < 0m)
            {
                return MathErrorCode.DomainError;
            }

            if (w > maxW)
            {
                maxW = w;
            }
        }

        if (maxW <= 0m)
        {
            return MathErrorCode.DivisionByZero;
        }

        return MathErrorCode.None;
    }

    public static MathResult<decimal> WeightedMean(
        ReadOnlySpan<decimal> weights,
        ReadOnlySpan<decimal> values,
        int maxObservations = MaxObservations)
    {
        if (weights.Length != values.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        int n = weights.Length;
        if (n < 1 || n > maxObservations)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        MathErrorCode wErr = TryGetMaxNonNegativeWeight(weights, out decimal maxW);
        if (wErr != MathErrorCode.None)
        {
            return MathResult<decimal>.Fail(wErr);
        }

        try
        {
            decimal sumW = 0m;
            decimal sumWx = 0m;
            for (int i = 0; i < n; i++)
            {
                decimal nw = weights[i] / maxW;
                sumW = checked(sumW + nw);
                sumWx = checked(sumWx + checked(nw * values[i]));
            }

            decimal mean = checked(sumWx / sumW);
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(mean));
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    public static MathResult<decimal> WeightedVariance(
        ReadOnlySpan<decimal> weights,
        ReadOnlySpan<decimal> values,
        int maxObservations = MaxObservations)
    {
        MathResult<decimal> meanRes = WeightedMean(weights, values, maxObservations);
        if (!meanRes.IsOk)
        {
            return meanRes;
        }

        MathErrorCode wErr = TryGetMaxNonNegativeWeight(weights, out decimal maxW);
        if (wErr != MathErrorCode.None)
        {
            return MathResult<decimal>.Fail(wErr);
        }

        decimal mean = meanRes.Value;
        int n = weights.Length;
        try
        {
            decimal sumW = 0m;
            decimal sumWDevSq = 0m;
            for (int i = 0; i < n; i++)
            {
                decimal nw = weights[i] / maxW;
                decimal dev = checked(values[i] - mean);
                sumW = checked(sumW + nw);
                sumWDevSq = checked(sumWDevSq + checked(nw * checked(dev * dev)));
            }

            decimal variance = checked(sumWDevSq / sumW);
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(variance));
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    // ---- Mahalanobis Distance ----

    public static MathResult<double> Mahalanobis(
        scoped ReadOnlySpan<double> x,
        scoped ReadOnlySpan<double> mu,
        scoped ReadOnlySpan<double> covInv,
        int p,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        long ppLong = (long)p * p;
        if (p < 1 || p > maxDim || ppLong > int.MaxValue || x.Length != p || mu.Length != p || covInv.Length != ppLong)
        {
            return MathResult<double>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (DslLinearAlgebraMath.ValidateFinite(x) != MathErrorCode.None ||
            DslLinearAlgebraMath.ValidateFinite(mu) != MathErrorCode.None ||
            DslLinearAlgebraMath.ValidateFinite(covInv) != MathErrorCode.None)
        {
            return MathResult<double>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (p <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            if (!budget.TryConsume(Math.Max(1, p * p)))
            {
                return MathResult<double>.Fail(MathErrorCode.BudgetExceeded);
            }
        }
        else if (!budget.TryConsumeOps(ppLong))
        {
            return MathResult<double>.Fail(MathErrorCode.BudgetExceeded);
        }

        double normInf = DslLinearAlgebraMath.ComputeInfinityNorm(covInv, p, p);
        double symTol = DslLinearAlgebraMath.DefaultMatrixTolerance * (normInf > 0.0 ? normInf : 1.0);
        for (int i = 0; i < p; i++)
        {
            for (int j = i + 1; j < p; j++)
            {
                if (Math.Abs(covInv[i * p + j] - covInv[j * p + i]) > symTol)
                {
                    return MathResult<double>.Fail(MathErrorCode.DomainError);
                }
            }
        }

        int pp = (int)ppLong;
        long total = (ppLong * 2L) + p;
        if (total > int.MaxValue)
        {
            return MathResult<double>.Fail(MathErrorCode.DimensionMismatch);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> sym = work.Slice(0, pp);
            Span<double> chol = work.Slice(pp, pp);
            Span<double> diff = work.Slice(pp * 2, p);

            for (int i = 0; i < p; i++)
            {
                sym[i * p + i] = covInv[i * p + i];
                for (int j = i + 1; j < p; j++)
                {
                    double symVal = 0.5 * (covInv[i * p + j] + covInv[j * p + i]);
                    sym[i * p + j] = symVal;
                    sym[j * p + i] = symVal;
                }
            }

            MathErrorCode cholErr = DslLargeLinearAlgebraMath.MatChol(sym, p, chol, ref budget, maxDim);
            if (cholErr != MathErrorCode.None)
            {
                return MathResult<double>.Fail(
                    cholErr == MathErrorCode.SingularMatrix ? MathErrorCode.DomainError : cholErr);
            }

            double normSq = 0.0;
            for (int i = 0; i < p; i++)
            {
                double d = x[i] - mu[i];
                diff[i] = d;
                normSq += d * d;
            }

            double quad = 0.0;
            for (int i = 0; i < p; i++)
            {
                double rowDot = 0.0;
                for (int j = 0; j < p; j++)
                {
                    rowDot += sym[i * p + j] * diff[j];
                }

                quad += diff[i] * rowDot;
            }

            if (!double.IsFinite(quad))
            {
                return MathResult<double>.Fail(MathErrorCode.ArithmeticOverflow);
            }

            double negTol = DslLinearAlgebraMath.PivotTolerance * normInf * Math.Max(1.0, normSq);
            if (quad < -negTol)
            {
                return MathResult<double>.Fail(MathErrorCode.DomainError);
            }

            double dist = Math.Sqrt(Math.Max(0.0, quad));
            return double.IsFinite(dist)
                ? MathResult<double>.Ok(dist == 0.0 ? 0.0 : dist)
                : MathResult<double>.Fail(MathErrorCode.ArithmeticOverflow);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    // ---- OLS & Ridge Regression (Centered + Column-Scaled Householder QR) ----

    /// <summary>
    /// Fits OLS regression <c>y = beta_0 + sum_{j=1..p} beta_j x_j</c> using column centering,
    /// standard-deviation scaling, and <see cref="SmallMatrixMath.TryHouseholderQr"/>.
    /// Outputs <c>[beta_0, beta_1, ..., beta_p]</c> into <paramref name="betaOut"/> (length <c>p + 1</c>).
    /// </summary>
    public static MathErrorCode OlsFit(
        scoped ReadOnlySpan<double> x,
        int nRows,
        int nCols,
        scoped ReadOnlySpan<double> y,
        scoped Span<double> betaOut,
        ref DslExecutionBudget budget,
        int maxObservations = MaxObservations,
        int maxFeatures = MaxFeatures)
    {
        if (nCols < 1 || nCols > maxFeatures || nRows > maxObservations ||
            x.Length != (long)nRows * nCols || y.Length != nRows || betaOut.Length < nCols + 1)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (nRows < nCols + 2)
        {
            return MathErrorCode.DomainError;
        }

        return FitLinearCore(x, nRows, nCols, y, ridgeLambda: 0.0, isRidge: false, betaOut, ref budget);
    }

    /// <summary>
    /// Fits Ridge regression <c>min ||y - (beta_0 + X beta)||_2^2 + lambda ||beta||_2^2</c> with
    /// column centering/scaling and augmented Householder QR (intercept unpenalized).
    /// </summary>
    public static MathErrorCode RidgeFit(
        scoped ReadOnlySpan<double> x,
        int nRows,
        int nCols,
        scoped ReadOnlySpan<double> y,
        double lambda,
        scoped Span<double> betaOut,
        ref DslExecutionBudget budget,
        int maxObservations = MaxObservations,
        int maxFeatures = MaxFeatures)
    {
        if (nCols < 1 || nCols > maxFeatures || nRows > maxObservations ||
            x.Length != (long)nRows * nCols || y.Length != nRows || betaOut.Length < nCols + 1)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!double.IsFinite(lambda))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (nRows < 2 || lambda < MinRidgeLambda)
        {
            return MathErrorCode.DomainError;
        }

        return FitLinearCore(x, nRows, nCols, y, ridgeLambda: lambda, isRidge: true, betaOut, ref budget);
    }

    public static MathResult<decimal> OlsPredict(ReadOnlySpan<decimal> xNew, ReadOnlySpan<decimal> beta, int maxFeatures = MaxFeatures)
    {
        int p = xNew.Length;
        if (p < 1 || p > maxFeatures || beta.Length != p + 1)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        try
        {
            decimal acc = beta[0];
            for (int j = 0; j < p; j++)
            {
                acc = checked(acc + checked(beta[j + 1] * xNew[j]));
            }

            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(acc));
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    private static MathErrorCode FitLinearCore(
        scoped ReadOnlySpan<double> x,
        int nRows,
        int nCols,
        scoped ReadOnlySpan<double> y,
        double ridgeLambda,
        bool isRidge,
        scoped Span<double> betaOut,
        ref DslExecutionBudget budget)
    {
        if (DslLinearAlgebraMath.ValidateFinite(x) != MathErrorCode.None ||
            DslLinearAlgebraMath.ValidateFinite(y) != MathErrorCode.None)
        {
            return MathErrorCode.NonFiniteResult;
        }

        long totalRowsLong = isRidge ? (long)nRows + nCols : nRows;
        long matrixLenLong = totalRowsLong * nCols;
        long neededLong = matrixLenLong + totalRowsLong + (nCols * 3L);
        if (neededLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        long opCostLong = Math.Max(1L, matrixLenLong * nCols / 4L);
        if (nCols <= MaxFeatures)
        {
            if (opCostLong > budget.RemainingOps || !budget.TryConsume((int)opCostLong))
            {
                return MathErrorCode.BudgetExceeded;
            }
        }
        else if (!budget.TryConsumeOps(matrixLenLong * nCols))
        {
            return MathErrorCode.BudgetExceeded;
        }

        int totalRows = (int)totalRowsLong;
        int matrixLen = (int)matrixLenLong;
        int needed = (int)neededLong;
        double[]? rented = needed <= MathBufferLimits.StackAllocThreshold
            ? null
            : LargeBufferPool<double>.Rent(needed);
        Span<double> work = rented is null
            ? stackalloc double[needed]
            : rented.AsSpan(0, needed);

        try
        {
            Span<double> mat = work.Slice(0, matrixLen);
            Span<double> rhs = work.Slice(matrixLen, totalRows);
            Span<double> xMean = work.Slice(matrixLen + totalRows, nCols);
            Span<double> xScale = work.Slice(matrixLen + totalRows + nCols, nCols);
            Span<double> scaledSlopes = work.Slice(matrixLen + totalRows + (nCols * 2), nCols);
            mat.Clear();
            rhs.Clear();
            xMean.Clear();
            xScale.Clear();

            double ySum = 0.0;
            for (int i = 0; i < nRows; i++)
            {
                ySum += y[i];
                int rowBase = i * nCols;
                for (int j = 0; j < nCols; j++)
                {
                    xMean[j] += x[rowBase + j];
                }
            }

            double yMean = ySum / nRows;
            for (int j = 0; j < nCols; j++)
            {
                xMean[j] /= nRows;
            }

            for (int i = 0; i < nRows; i++)
            {
                int rowBase = i * nCols;
                for (int j = 0; j < nCols; j++)
                {
                    double d = x[rowBase + j] - xMean[j];
                    xScale[j] += d * d;
                }
            }

            for (int j = 0; j < nCols; j++)
            {
                double popDev = Math.Sqrt(xScale[j] / nRows);
                double flatThreshold = Math.Max(
                    ComparisonSeriesDefaults.FlatWindowDeviationEpsilon,
                    WindowMoments.SeriesRelativeFlatEpsilon * Math.Abs(xMean[j]));
                if (!double.IsFinite(popDev) || popDev < flatThreshold)
                {
                    if (!isRidge)
                    {
                        return MathErrorCode.SingularMatrix;
                    }

                    xScale[j] = 0.0;
                }
                else
                {
                    xScale[j] = popDev;
                }
            }

            for (int i = 0; i < nRows; i++)
            {
                int rowBase = i * nCols;
                for (int j = 0; j < nCols; j++)
                {
                    mat[rowBase + j] = xScale[j] > 0.0
                        ? (x[rowBase + j] - xMean[j]) / xScale[j]
                        : 0.0;
                }

                rhs[i] = y[i] - yMean;
            }

            if (isRidge)
            {
                double sqrtLambda = Math.Sqrt(ridgeLambda);
                for (int j = 0; j < nCols; j++)
                {
                    mat[(nRows + j) * nCols + j] = sqrtLambda;
                }
            }

            if (!SmallMatrixMath.TryHouseholderQr(mat, totalRows, nCols, rhs, out _))
            {
                return MathErrorCode.SingularMatrix;
            }

            SmallMatrixMath.SolveUpperTriangular(mat, nCols, rhs, scaledSlopes);

            double intercept = yMean;
            for (int j = 0; j < nCols; j++)
            {
                double slope = xScale[j] > 0.0 ? scaledSlopes[j] / xScale[j] : 0.0;
                if (!double.IsFinite(slope))
                {
                    return MathErrorCode.ArithmeticOverflow;
                }

                betaOut[j + 1] = slope == 0.0 ? 0.0 : slope;
                intercept -= slope * xMean[j];
            }

            if (!double.IsFinite(intercept))
            {
                return MathErrorCode.ArithmeticOverflow;
            }

            betaOut[0] = intercept == 0.0 ? 0.0 : intercept;
            return MathErrorCode.None;
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    // ---- Causal Polynomial Extrapolation ----

    /// <summary>
    /// Fits a degree-<paramref name="degree"/> (<c>1..6</c>) polynomial to causal historical series
    /// mapped onto normalized coordinates <c>[-1, 1]</c> and extrapolates <paramref name="horizon"/> (<c>0..10</c>) steps ahead.
    /// </summary>
    public static MathResult<double> PolyProject(
        scoped ReadOnlySpan<double> series,
        int degree,
        int horizon,
        ref DslExecutionBudget budget,
        int maxObservations = MaxObservations)
    {
        int n = series.Length;
        if (degree < 1 || degree > MaxPolyDegree || horizon < 0 || horizon > MaxPolyHorizon || n < degree + 2 || n > maxObservations)
        {
            return MathResult<double>.Fail(MathErrorCode.DomainError);
        }

        if (DslLinearAlgebraMath.ValidateFinite(series) != MathErrorCode.None)
        {
            return MathResult<double>.Fail(MathErrorCode.NonFiniteResult);
        }

        int cols = degree + 1;
        long opCostLong = Math.Max(1L, (long)n * cols);
        if (opCostLong > budget.RemainingOps || !budget.TryConsume((int)opCostLong))
        {
            return MathResult<double>.Fail(MathErrorCode.BudgetExceeded);
        }

        long matrixLenLong = (long)n * cols;
        long neededLong = matrixLenLong + n;
        if (neededLong > int.MaxValue)
        {
            return MathResult<double>.Fail(MathErrorCode.DimensionMismatch);
        }

        int matrixLen = (int)matrixLenLong;
        int needed = (int)neededLong;
        double[]? rented = needed <= MathBufferLimits.StackAllocThreshold
            ? null
            : LargeBufferPool<double>.Rent(needed);
        Span<double> work = rented is null
            ? stackalloc double[needed]
            : rented.AsSpan(0, needed);

        try
        {
            Span<double> vandermonde = work.Slice(0, matrixLen);
            Span<double> rhs = work.Slice(matrixLen, n);

            double invSpan = 2.0 / (n - 1);
            for (int i = 0; i < n; i++)
            {
                double t = i * invSpan - 1.0;
                double pow = 1.0;
                int rowBase = i * cols;
                for (int d = 0; d <= degree; d++)
                {
                    vandermonde[rowBase + d] = pow;
                    pow *= t;
                }

                rhs[i] = series[i];
            }

            if (!SmallMatrixMath.TryHouseholderQr(vandermonde, n, cols, rhs, out _))
            {
                return MathResult<double>.Fail(MathErrorCode.SingularMatrix);
            }

            Span<double> coeffs = stackalloc double[cols];
            SmallMatrixMath.SolveUpperTriangular(vandermonde, cols, rhs, coeffs);

            double tTarget = (n - 1 + horizon) * invSpan - 1.0;
            double value = coeffs[degree];
            for (int d = degree - 1; d >= 0; d--)
            {
                value = value * tTarget + coeffs[d];
            }

            return double.IsFinite(value)
                ? MathResult<double>.Ok(value == 0.0 ? 0.0 : value)
                : MathResult<double>.Fail(MathErrorCode.ArithmeticOverflow);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    // ---- Principal Component Analysis (PCA) Projection ----

    /// <summary>
    /// Centers columns of row-major <paramref name="x"/> (<c>nRows x nCols</c>), computes the descending
    /// eigensystem of the sample covariance matrix via <see cref="DslLinearAlgebraMath.MatEigenSym"/>,
    /// enforces deterministic column-sign normalization, and writes the <c>nRows x k</c> score matrix into <paramref name="zOut"/>.
    /// </summary>
    public static MathErrorCode PcaProject(
        scoped ReadOnlySpan<double> x,
        int nRows,
        int nCols,
        int k,
        scoped Span<double> zOut,
        ref DslExecutionBudget budget,
        int maxObservations = MaxObservations,
        int maxFeatures = MaxFeatures)
    {
        long nnColsLong = (long)nCols * nCols;
        if (nCols < 1 || nCols > maxFeatures || nRows > maxObservations ||
            k < 1 || k > nCols || x.Length != (long)nRows * nCols || zOut.Length < (long)nRows * k ||
            nnColsLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (nRows < 2)
        {
            return MathErrorCode.DomainError;
        }

        if (DslLinearAlgebraMath.ValidateFinite(x) != MathErrorCode.None)
        {
            return MathErrorCode.NonFiniteResult;
        }

        long opCostLong = Math.Max(1L, (long)nRows * nCols * nCols / 4L);
        if (nCols <= MaxFeatures)
        {
            if (opCostLong > budget.RemainingOps || !budget.TryConsume((int)opCostLong))
            {
                return MathErrorCode.BudgetExceeded;
            }
        }
        else if (!budget.TryConsumeOps((long)nRows * nCols * nCols))
        {
            return MathErrorCode.BudgetExceeded;
        }

        int nnCols = (int)nnColsLong;
        long totalLong = (nnColsLong * 2L) + (nCols * 2L);
        if (totalLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int total = (int)totalLong;
        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent(total);
        Span<double> work = rented is null ? stackalloc double[total] : rented.AsSpan(0, total);
        try
        {
            Span<double> cov = work.Slice(0, nnCols);
            Span<double> evecs = work.Slice(nnCols, nnCols);
            Span<double> means = work.Slice(nnCols * 2, nCols);
            Span<double> evals = work.Slice((nnCols * 2) + nCols, nCols);
            means.Clear();
            cov.Clear();

            for (int i = 0; i < nRows; i++)
            {
                int rowBase = i * nCols;
                for (int j = 0; j < nCols; j++)
                {
                    means[j] += x[rowBase + j];
                }
            }

            for (int j = 0; j < nCols; j++)
            {
                means[j] /= nRows;
            }

            double invNMinus1 = 1.0 / (nRows - 1);
            for (int i = 0; i < nRows; i++)
            {
                int rowBase = i * nCols;
                for (int c1 = 0; c1 < nCols; c1++)
                {
                    double d1 = x[rowBase + c1] - means[c1];
                    for (int c2 = c1; c2 < nCols; c2++)
                    {
                        cov[c1 * nCols + c2] += d1 * (x[rowBase + c2] - means[c2]);
                    }
                }
            }

            for (int c1 = 0; c1 < nCols; c1++)
            {
                for (int c2 = c1; c2 < nCols; c2++)
                {
                    double val = cov[c1 * nCols + c2] * invNMinus1;
                    cov[c1 * nCols + c2] = val;
                    cov[c2 * nCols + c1] = val;
                }
            }

            MathErrorCode eigErr = DslLargeLinearAlgebraMath.MatEigenSym(cov, nCols, evals, evecs, ref budget, maxFeatures);
            if (eigErr != MathErrorCode.None)
            {
                return eigErr;
            }

            // Deterministic eigenvector sign convention: largest-magnitude loading per component is positive.
            for (int comp = 0; comp < k; comp++)
            {
                int maxRow = 0;
                double maxAbs = Math.Abs(evecs[comp]);
                for (int r = 1; r < nCols; r++)
                {
                    double cand = Math.Abs(evecs[r * nCols + comp]);
                    if (cand > maxAbs * (1.0 + 1e-12))
                    {
                        maxAbs = cand;
                        maxRow = r;
                    }
                }

                if (evecs[maxRow * nCols + comp] < 0.0)
                {
                    for (int r = 0; r < nCols; r++)
                    {
                        evecs[r * nCols + comp] = -evecs[r * nCols + comp];
                    }
                }
            }

            for (int i = 0; i < nRows; i++)
            {
                int rowBase = i * nCols;
                int outBase = i * k;
                for (int comp = 0; comp < k; comp++)
                {
                    double sum = 0.0;
                    for (int j = 0; j < nCols; j++)
                    {
                        sum += (x[rowBase + j] - means[j]) * evecs[j * nCols + comp];
                    }

                    if (!double.IsFinite(sum))
                    {
                        return MathErrorCode.ArithmeticOverflow;
                    }

                    zOut[outBase + comp] = sum == 0.0 ? 0.0 : sum;
                }
            }

            return MathErrorCode.None;
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }
}
