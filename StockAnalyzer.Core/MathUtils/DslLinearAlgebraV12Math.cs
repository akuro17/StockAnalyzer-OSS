using System;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Stage A v12 linear algebra kernels (<c>mat_cov_shrink_lw</c>, <c>mat_sqrtm</c>,
/// <c>mat_logm</c>, <c>mat_geig_sym_vals</c>).
/// All matrices use row-major layout (<c>row * cols + col</c>) with <c>1 &lt;= n &lt;= 22</c>.
/// Scratch buffers larger than <see cref="MathBufferLimits.StackAllocThreshold"/> are rented from
/// <see cref="LargeBufferPool{T}"/> to keep 256 KiB worker threads stack-safe.
/// </summary>
public static class DslLinearAlgebraV12Math
{
    private const double MinSpdEigenvalue = 1e-12;
    private const double SqrtZeroTolerance = 1e-12;

    private enum SymmetricSpectralTransform : byte
    {
        Sqrt = 0,
        Log = 1,
    }

    /// <summary>
    /// Computes the Ledoit-Wolf (2004) analytical shrinkage covariance estimator toward the scaled identity
    /// <c>mu * I</c> for a row-major observation matrix <paramref name="observations"/> of shape <c>rows x cols</c>
    /// (<c>rows &gt;= 2</c>, <c>1 &lt;= cols &lt;= 22</c>).
    /// </summary>
    public static MathErrorCode MatCovShrinkLw(
        scoped ReadOnlySpan<double> observations,
        int rows,
        int cols,
        scoped Span<double> covarianceOut,
        ref DslExecutionBudget budget)
    {
        if (rows < 2 || cols < 1 || cols > DslV12MathLimits.MaxSquareArrayMatrixDim)
        {
            return MathErrorCode.DimensionMismatch;
        }

        long totalObsLong = (long)rows * cols;
        int pp = cols * cols;
        if (totalObsLong > observations.Length || covarianceOut.Length < pp)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int totalObs = (int)totalObsLong;
        if (!DslV12MathLimits.TryValidateFinite(observations.Slice(0, totalObs)))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (!budget.TryConsumeOps((long)rows * pp))
        {
            return MathErrorCode.BudgetExceeded;
        }

        int workLen = pp + (2 * cols);
        double[]? rented = workLen > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(workLen)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, workLen)
                : stackalloc double[workLen];
            Span<double> sampleCov = work.Slice(0, pp);
            Span<double> means = work.Slice(pp, cols);
            Span<double> centered = work.Slice(pp + cols, cols);

            means.Clear();
            for (int t = 0; t < rows; t++)
            {
                int rowOff = t * cols;
                for (int j = 0; j < cols; j++)
                {
                    means[j] += observations[rowOff + j];
                }
            }

            double invT = 1.0 / rows;
            for (int j = 0; j < cols; j++)
            {
                means[j] *= invT;
            }

            sampleCov.Clear();
            for (int t = 0; t < rows; t++)
            {
                int rowOff = t * cols;
                for (int j = 0; j < cols; j++)
                {
                    centered[j] = observations[rowOff + j] - means[j];
                }

                for (int i = 0; i < cols; i++)
                {
                    double xi = centered[i];
                    int covRow = i * cols;
                    for (int j = i; j < cols; j++)
                    {
                        sampleCov[covRow + j] += xi * centered[j];
                    }
                }
            }

            for (int i = 0; i < cols; i++)
            {
                for (int j = i; j < cols; j++)
                {
                    double v = sampleCov[i * cols + j] * invT;
                    sampleCov[i * cols + j] = v;
                    sampleCov[j * cols + i] = v;
                }
            }

            double trace = 0.0;
            double sFrobSq = 0.0;
            for (int i = 0; i < cols; i++)
            {
                trace += sampleCov[i * cols + i];
                for (int j = 0; j < cols; j++)
                {
                    double s = sampleCov[i * cols + j];
                    sFrobSq += s * s;
                }
            }

            double mu = trace / cols;
            double deltaSq = 0.0;
            for (int i = 0; i < cols; i++)
            {
                for (int j = 0; j < cols; j++)
                {
                    double diff = sampleCov[i * cols + j] - (i == j ? mu : 0.0);
                    deltaSq += diff * diff;
                }
            }

            // ||x_t x_t^T - S||_F^2 = (||x_t||_2^2)^2 - 2 x_t^T S x_t + ||S||_F^2
            double betaBarSum = 0.0;
            for (int t = 0; t < rows; t++)
            {
                int rowOff = t * cols;
                double normSq = 0.0;
                for (int j = 0; j < cols; j++)
                {
                    double c = observations[rowOff + j] - means[j];
                    centered[j] = c;
                    normSq += c * c;
                }

                double quad = 0.0;
                for (int i = 0; i < cols; i++)
                {
                    double rowDot = 0.0;
                    int covRow = i * cols;
                    for (int j = 0; j < cols; j++)
                    {
                        rowDot += sampleCov[covRow + j] * centered[j];
                    }

                    quad += centered[i] * rowDot;
                }

                double term = (normSq * normSq) - (2.0 * quad) + sFrobSq;
                if (term > 0.0)
                {
                    betaBarSum += term;
                }
            }

            double betaBarSq = betaBarSum * invT * invT;
            double shrinkage = 0.0;
            if (deltaSq > 0.0)
            {
                double betaSq = Math.Min(betaBarSq, deltaSq);
                shrinkage = Math.Clamp(betaSq / deltaSq, 0.0, 1.0);
            }

            double keep = 1.0 - shrinkage;
            for (int i = 0; i < cols; i++)
            {
                for (int j = 0; j < cols; j++)
                {
                    double val = (keep * sampleCov[i * cols + j]) + (i == j ? shrinkage * mu : 0.0);
                    if (!double.IsFinite(val))
                    {
                        return MathErrorCode.NonFiniteResult;
                    }

                    covarianceOut[i * cols + j] = val;
                }
            }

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

    /// <summary>
    /// Computes the principal symmetric positive-semidefinite square root <c>S</c> (<c>S * S = A</c>)
    /// of a real symmetric matrix <paramref name="a"/> of dimension <c>1 &lt;= n &lt;= 22</c>.
    /// </summary>
    public static MathErrorCode MatSqrtm(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> result,
        ref DslExecutionBudget budget)
    {
        return EvaluateSymmetricSpectralFunction(a, n, result, SymmetricSpectralTransform.Sqrt, ref budget);
    }

    /// <summary>
    /// Computes the principal symmetric matrix logarithm <c>L</c> (<c>expm(L) = A</c>)
    /// of a real symmetric positive-definite matrix <paramref name="a"/> of dimension <c>1 &lt;= n &lt;= 22</c>.
    /// </summary>
    public static MathErrorCode MatLogm(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> result,
        ref DslExecutionBudget budget)
    {
        return EvaluateSymmetricSpectralFunction(a, n, result, SymmetricSpectralTransform.Log, ref budget);
    }

    /// <summary>
    /// Computes all generalized eigenvalues (<c>A * v = lambda * B * v</c>) in descending order
    /// for real symmetric <paramref name="a"/> and real symmetric positive-definite <paramref name="b"/>
    /// of dimension <c>1 &lt;= n &lt;= 22</c>.
    /// </summary>
    public static MathErrorCode MatGeigSymVals(
        scoped ReadOnlySpan<double> a,
        scoped ReadOnlySpan<double> b,
        int n,
        scoped Span<double> eigenvaluesOut,
        ref DslExecutionBudget budget)
    {
        if (n < 1 || n > DslV12MathLimits.MaxSquareArrayMatrixDim)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = n * n;
        if (a.Length < nn || b.Length < nn || eigenvaluesOut.Length < n)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!DslV12MathLimits.TryValidateFinite(a.Slice(0, nn)) ||
            !DslV12MathLimits.TryValidateFinite(b.Slice(0, nn)))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (!IsSymmetric(a, n) || !IsSymmetric(b, n))
        {
            return MathErrorCode.DomainError;
        }

        if (!budget.TryConsumeOps((long)n * nn))
        {
            return MathErrorCode.BudgetExceeded;
        }

        int workLen = 3 * nn;
        double[]? rented = workLen > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(workLen)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, workLen)
                : stackalloc double[workLen];
            Span<double> cholL = work.Slice(0, nn);
            Span<double> y = work.Slice(nn, nn);
            Span<double> c = work.Slice(2 * nn, nn);

            MathErrorCode cholErr = DslLargeLinearAlgebraMath.MatChol(
                b.Slice(0, nn),
                n,
                cholL,
                ref budget,
                maxDim: DslV12MathLimits.MaxSquareArrayMatrixDim);
            if (cholErr != MathErrorCode.None)
            {
                return cholErr;
            }

            // Solve L * Y = A (column by column)
            for (int col = 0; col < n; col++)
            {
                for (int row = 0; row < n; row++)
                {
                    double sum = a[row * n + col];
                    int lRow = row * n;
                    for (int k = 0; k < row; k++)
                    {
                        sum -= cholL[lRow + k] * y[k * n + col];
                    }

                    double diag = cholL[lRow + row];
                    if (Math.Abs(diag) <= DslLinearAlgebraMath.PivotTolerance)
                    {
                        return MathErrorCode.SingularMatrix;
                    }

                    y[row * n + col] = sum / diag;
                }
            }

            // Solve L * C^T = Y^T => C = L^{-1} A L^{-T}
            for (int i = 0; i < n; i++)
            {
                int rowOff = i * n;
                for (int j = 0; j < n; j++)
                {
                    double sum = y[rowOff + j];
                    int lRow = j * n;
                    for (int k = 0; k < j; k++)
                    {
                        sum -= cholL[lRow + k] * c[rowOff + k];
                    }

                    c[rowOff + j] = sum / cholL[lRow + j];
                }
            }

            // Enforce exact symmetry of C = L^{-1} A L^{-T}
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    double avg = 0.5 * (c[i * n + j] + c[j * n + i]);
                    c[i * n + j] = avg;
                    c[j * n + i] = avg;
                }
            }

            if (!DslV12MathLimits.TryValidateFinite(c))
            {
                return MathErrorCode.NonFiniteResult;
            }

            // Reuse cholL buffer for eigenvectors (no longer needed after forming C)
            return DslLargeLinearAlgebraMath.MatEigenSym(
                c,
                n,
                eigenvaluesOut.Slice(0, n),
                cholL,
                ref budget,
                maxDim: DslV12MathLimits.MaxSquareArrayMatrixDim);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static MathErrorCode EvaluateSymmetricSpectralFunction(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> result,
        SymmetricSpectralTransform transform,
        ref DslExecutionBudget budget)
    {
        if (n < 1 || n > DslV12MathLimits.MaxSquareArrayMatrixDim)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = n * n;
        if (a.Length < nn || result.Length < nn)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!DslV12MathLimits.TryValidateFinite(a.Slice(0, nn)))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (!IsSymmetric(a, n))
        {
            return MathErrorCode.DomainError;
        }

        int workLen = nn + (2 * n);
        double[]? rented = workLen > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(workLen)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, workLen)
                : stackalloc double[workLen];
            Span<double> eigVecs = work.Slice(0, nn);
            Span<double> eigVals = work.Slice(nn, n);
            Span<double> mapped = work.Slice(nn + n, n);

            MathErrorCode eigErr = DslLargeLinearAlgebraMath.MatEigenSym(
                a.Slice(0, nn),
                n,
                eigVals,
                eigVecs,
                ref budget,
                maxDim: DslV12MathLimits.MaxSquareArrayMatrixDim);
            if (eigErr != MathErrorCode.None)
            {
                return eigErr;
            }

            double spectralNorm = Math.Max(Math.Abs(eigVals[0]), Math.Abs(eigVals[n - 1]));
            for (int k = 0; k < n; k++)
            {
                double lam = eigVals[k];
                if (transform == SymmetricSpectralTransform.Log)
                {
                    if (spectralNorm == 0.0 || lam <= 0.0 || lam <= MinSpdEigenvalue * spectralNorm)
                    {
                        return MathErrorCode.DomainError;
                    }

                    mapped[k] = Math.Log(lam);
                }
                else
                {
                    if (lam < -SqrtZeroTolerance * spectralNorm)
                    {
                        return MathErrorCode.DomainError;
                    }

                    mapped[k] = lam <= 0.0 ? 0.0 : Math.Sqrt(lam);
                }
            }

            if (!budget.TryConsumeOps((long)n * nn))
            {
                return MathErrorCode.BudgetExceeded;
            }

            for (int i = 0; i < n; i++)
            {
                int viRow = i * n;
                for (int j = i; j < n; j++)
                {
                    int vjRow = j * n;
                    double sum = 0.0;
                    for (int k = 0; k < n; k++)
                    {
                        sum += eigVecs[viRow + k] * mapped[k] * eigVecs[vjRow + k];
                    }

                    if (!double.IsFinite(sum))
                    {
                        return MathErrorCode.NonFiniteResult;
                    }

                    result[i * n + j] = sum;
                    result[j * n + i] = sum;
                }
            }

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

    private static bool IsSymmetric(ReadOnlySpan<double> a, int n)
    {
        double maxAbs = 0.0;
        int nn = n * n;
        for (int i = 0; i < nn; i++)
        {
            double abs = Math.Abs(a[i]);
            if (abs > maxAbs)
            {
                maxAbs = abs;
            }
        }

        double tol = DslLinearAlgebraMath.SymmetryTolerance * Math.Max(1.0, maxAbs);
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                if (Math.Abs(a[i * n + j] - a[j * n + i]) > tol)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
