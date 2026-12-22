using System;

namespace StockAnalyzer.Core.MathUtils;

public static partial class DslLargeLinearAlgebraMath
{
    private const int DefaultEigenMaxIterationsPerValue = 60;
    private const int DefaultSvdMaxIterationsPerValue = 60;
    private const double MachineEps = 2.220446049250313e-16;

    // ---- Cholesky & Householder QR ----

    public static MathErrorCode MatChol(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> lower,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (n <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatChol(a, n, lower, ref budget);
        }

        long nnLong = (long)n * n;
        if (!IsValidDim(n, maxDim) || nnLong > int.MaxValue || a.Length < nnLong || lower.Length < nnLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = (int)nnLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, nn), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        if (!budget.TryConsumeOps(Math.Max(1L, ((long)n * n * n) / 3L)))
        {
            return MathErrorCode.BudgetExceeded;
        }

        double normF = ComputeFrobeniusNormWithCancellation(a, nn, ref budget);
        if (normF == 0.0)
        {
            return MathErrorCode.SingularMatrix;
        }

        if (ValidateSymmetric(a, n, normF, ref budget) > 0.0)
        {
            return MathErrorCode.DomainError;
        }

        double[] rented = LargeBufferPool<double>.Rent(nn);
        try
        {
            Span<double> work = rented.AsSpan(0, nn);
            budget.ThrowIfCancellationRequested();
            work.Clear();

            for (int i = 0; i < n; i++)
            {
                if (!budget.TryConsume(1))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                int rowI = i * n;
                for (int j = 0; j <= i; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    int rowJ = j * n;
                    double sum = j == i ? a[rowI + i] : 0.5 * (a[rowI + j] + a[rowJ + i]);
                    for (int k = 0; k < j; k++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        sum -= work[rowI + k] * work[rowJ + k];
                    }

                    if (i == j)
                    {
                        if (!double.IsFinite(sum))
                        {
                            return MathErrorCode.ArithmeticOverflow;
                        }

                        double pivotScale = Math.Max(normF, Math.Abs(a[rowI + i]));
                        if (sum <= DslLinearAlgebraMath.PivotTolerance * pivotScale)
                        {
                            return MathErrorCode.SingularMatrix;
                        }

                        work[rowI + i] = Math.Sqrt(sum);
                    }
                    else
                    {
                        work[rowI + j] = sum / work[rowJ + j];
                    }
                }
            }

            budget.ThrowIfCancellationRequested();
            work.CopyTo(lower);
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    public static MathErrorCode MatQr(
        scoped ReadOnlySpan<double> a,
        int rows,
        int cols,
        scoped Span<double> q,
        scoped Span<double> r,
        ref DslExecutionBudget budget,
        bool fullQ = false,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (IsSmallDims(rows, cols))
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatQr(a, rows, cols, q, r, ref budget, fullQ);
        }

        int qCols = fullQ ? rows : cols;
        int rRows = fullQ ? rows : cols;
        long rLenLong = (long)rows * cols;
        long qLenLong = (long)rows * qCols;
        long outRLenLong = (long)rRows * cols;
        if (!IsValidDims(rows, cols, maxDim) ||
            rows < cols ||
            rLenLong > int.MaxValue ||
            qLenLong > int.MaxValue ||
            outRLenLong > int.MaxValue ||
            a.Length < rLenLong ||
            q.Length < qLenLong ||
            r.Length < outRLenLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int rLen = (int)rLenLong;
        int qLen = (int)qLenLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, rLen), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        if (!budget.TryConsumeOps(Math.Max(1L, (long)rows * cols * cols)))
        {
            return MathErrorCode.BudgetExceeded;
        }

        long bufLong = rLenLong + qLenLong + (cols * 3L);
        if (bufLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rented = LargeBufferPool<double>.Rent((int)bufLong);
        try
        {
            Span<double> rWork = rented.AsSpan(0, rLen);
            Span<double> qWork = rented.AsSpan(rLen, qLen);
            Span<double> vHead = rented.AsSpan(rLen + qLen, cols);
            Span<double> betas = rented.AsSpan(rLen + qLen + cols, cols);
            Span<double> diagR = rented.AsSpan(rLen + qLen + (cols * 2), cols);

            budget.ThrowIfCancellationRequested();
            a.Slice(0, rLen).CopyTo(rWork);
            double frob = ComputeFrobeniusNormWithCancellation(rWork, rLen, ref budget);
            double zeroScale = SmallMatrixMath.RankTolerance * frob;

            for (int k = 0; k < cols; k++)
            {
                if (!budget.TryConsume(1))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                double normSq = 0.0;
                for (int i = k; i < rows; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double val = rWork[i * cols + k];
                    normSq += val * val;
                }

                double norm = Math.Sqrt(normSq);
                if (norm <= zeroScale || norm == 0.0)
                {
                    vHead[k] = 0.0;
                    betas[k] = 0.0;
                    diagR[k] = 0.0;
                    for (int i = k + 1; i < rows; i++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        rWork[i * cols + k] = 0.0;
                    }

                    continue;
                }

                double alpha = rWork[k * cols + k] >= 0.0 ? -norm : norm;
                double head = rWork[k * cols + k] - alpha;
                double vNormSq = head * head;
                for (int i = k + 1; i < rows; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double val = rWork[i * cols + k];
                    vNormSq += val * val;
                }

                vHead[k] = head;
                diagR[k] = alpha;
                if (vNormSq > 0.0)
                {
                    double beta = 2.0 / vNormSq;
                    betas[k] = beta;
                    for (int j = k + 1; j < cols; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        double dot = head * rWork[k * cols + j];
                        for (int i = k + 1; i < rows; i++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            dot += rWork[i * cols + k] * rWork[i * cols + j];
                        }

                        double factor = beta * dot;
                        rWork[k * cols + j] -= factor * head;
                        for (int i = k + 1; i < rows; i++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            rWork[i * cols + j] -= factor * rWork[i * cols + k];
                        }
                    }
                }
                else
                {
                    betas[k] = 0.0;
                }
            }

            budget.ThrowIfCancellationRequested();
            qWork.Clear();
            for (int i = 0; i < qCols; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                qWork[i * qCols + i] = 1.0;
            }

            for (int k = cols - 1; k >= 0; k--)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double beta = betas[k];
                if (beta <= 0.0)
                {
                    continue;
                }

                double head = vHead[k];
                for (int j = k; j < qCols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double dot = head * qWork[k * qCols + j];
                    for (int i = k + 1; i < rows; i++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        dot += rWork[i * cols + k] * qWork[i * qCols + j];
                    }

                    double factor = beta * dot;
                    qWork[k * qCols + j] -= factor * head;
                    for (int i = k + 1; i < rows; i++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        qWork[i * qCols + j] -= factor * rWork[i * cols + k];
                    }
                }
            }

            budget.ThrowIfCancellationRequested();
            qWork.CopyTo(q);
            budget.ThrowIfCancellationRequested();
            r.Slice(0, (int)outRLenLong).Clear();
            for (int i = 0; i < cols; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                r[i * cols + i] = diagR[i];
                for (int j = i + 1; j < cols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    r[i * cols + j] = rWork[i * cols + j];
                }
            }

            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    // ---- Symmetric Eigenvalue Decomposition (Householder Tridiagonal + Implicit QL, Descending) ----

    /// <summary>
    /// Computes all eigenvalues and orthonormal eigenvectors (<c>A * V = V * diag(lambda)</c>, <c>V^T V = I</c>)
    /// of a real symmetric <c>n x n</c> matrix via Householder tridiagonalization and implicit QL with Wilkinson shifts.
    /// Eigenvalues and eigenvector columns are returned in descending order (<c>lambda_0 &gt;= ... &gt;= lambda_{n-1}</c>).
    /// </summary>
    public static MathErrorCode MatEigenSym(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> eigenvalues,
        scoped Span<double> eigenvectors,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim,
        int maxIterationsPerValue = DefaultEigenMaxIterationsPerValue)
    {
        int workSinceCancellationCheck = 0;
        if (n <= DslLinearAlgebraMath.MaxMatrixDim && maxIterationsPerValue == DefaultEigenMaxIterationsPerValue)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatEigenSym(a, n, eigenvalues, eigenvectors, ref budget);
        }

        long nnLong = (long)n * n;
        if (!IsValidDim(n, maxDim) ||
            maxIterationsPerValue < 1 ||
            nnLong > int.MaxValue ||
            a.Length < nnLong ||
            eigenvalues.Length < n ||
            eigenvectors.Length < nnLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = (int)nnLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, nn), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        double normF = ComputeFrobeniusNormWithCancellation(a, nn, ref budget);
        if (ValidateSymmetric(a, n, normF, ref budget) > 0.0)
        {
            return MathErrorCode.DomainError;
        }

        if (!budget.TryConsumeOps(Math.Max(1L, (long)n * n * n)))
        {
            return MathErrorCode.BudgetExceeded;
        }

        if (normF == 0.0)
        {
            budget.ThrowIfCancellationRequested();
            eigenvalues.Slice(0, n).Clear();
            SetIdentity(eigenvectors, n, ref budget);
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }

        long bufLong = nnLong + (n * 2L);
        if (bufLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rented = LargeBufferPool<double>.Rent((int)bufLong);
        try
        {
            Span<double> z = rented.AsSpan(0, nn);
            Span<double> d = rented.AsSpan(nn, n);
            Span<double> e = rented.AsSpan(nn + n, n);

            double invScale = 1.0 / normF;
            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                z[i * n + i] = a[i * n + i] * invScale;
                for (int j = i + 1; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double sym = 0.5 * (a[i * n + j] + a[j * n + i]) * invScale;
                    z[i * n + j] = sym;
                    z[j * n + i] = sym;
                }
            }

            // Householder tridiagonalization (tred2).
            for (int i = n - 1; i >= 1; i--)
            {
                if (!budget.TryConsume(1))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                int l = i - 1;
                double h = 0.0;
                double scale = 0.0;
                int rowI = i * n;
                if (l > 0)
                {
                    for (int k = 0; k <= l; k++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        scale += Math.Abs(z[rowI + k]);
                    }

                    if (scale == 0.0)
                    {
                        e[i] = z[rowI + l];
                    }
                    else
                    {
                        double invS = 1.0 / scale;
                        for (int k = 0; k <= l; k++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            double val = z[rowI + k] * invS;
                            z[rowI + k] = val;
                            h += val * val;
                        }

                        double f = z[rowI + l];
                        double g = f >= 0.0 ? -Math.Sqrt(h) : Math.Sqrt(h);
                        e[i] = scale * g;
                        h -= f * g;
                        z[rowI + l] = f - g;
                        f = 0.0;
                        for (int j = 0; j <= l; j++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            z[j * n + i] = z[rowI + j] / h;
                            g = 0.0;
                            int rowJ = j * n;
                            for (int k = 0; k <= j; k++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                g += z[rowJ + k] * z[rowI + k];
                            }

                            for (int k = j + 1; k <= l; k++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                g += z[k * n + j] * z[rowI + k];
                            }

                            e[j] = g / h;
                            f += e[j] * z[rowI + j];
                        }

                        double hh = f / (h + h);
                        for (int j = 0; j <= l; j++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            f = z[rowI + j];
                            g = e[j] - hh * f;
                            e[j] = g;
                            int rowJ = j * n;
                            for (int k = 0; k <= j; k++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                z[rowJ + k] -= f * e[k] + g * z[rowI + k];
                            }
                        }
                    }
                }
                else
                {
                    e[i] = z[rowI + l];
                }

                d[i] = h;
            }

            d[0] = 0.0;
            e[0] = 0.0;
            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowI = i * n;
                if (d[i] != 0.0)
                {
                    for (int j = 0; j < i; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        double g = 0.0;
                        for (int k = 0; k < i; k++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            g += z[rowI + k] * z[k * n + j];
                        }

                        for (int k = 0; k < i; k++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            z[k * n + j] -= g * z[k * n + i];
                        }
                    }
                }

                d[i] = z[rowI + i];
                z[rowI + i] = 1.0;
                for (int j = 0; j < i; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    z[j * n + i] = 0.0;
                    z[rowI + j] = 0.0;
                }
            }

            // Implicit QL with Wilkinson shift (tqli).
            for (int i = 1; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                e[i - 1] = e[i];
            }

            e[n - 1] = 0.0;
            for (int l = 0; l < n; l++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int iter = 0;
                while (true)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    int m = l;
                    for (; m < n - 1; m++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        double dd = Math.Abs(d[m]) + Math.Abs(d[m + 1]);
                        if (Math.Abs(e[m]) <= MachineEps * Math.Max(1e-30, dd))
                        {
                            break;
                        }
                    }

                    if (m == l)
                    {
                        break;
                    }

                    if (iter++ >= maxIterationsPerValue)
                    {
                        return MathErrorCode.ConvergenceFailure;
                    }

                    if (!budget.TryConsume(1))
                    {
                        return MathErrorCode.BudgetExceeded;
                    }

                    double g = (d[l + 1] - d[l]) / (2.0 * e[l]);
                    double r = Hypot(g, 1.0);
                    g = d[m] - d[l] + e[l] / (g + (g >= 0.0 ? Math.Abs(r) : -Math.Abs(r)));
                    double s = 1.0;
                    double c = 1.0;
                    double p = 0.0;
                    int i;
                    for (i = m - 1; i >= l; i--)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        double f = s * e[i];
                        double b = c * e[i];
                        r = Hypot(f, g);
                        e[i + 1] = r;
                        if (r == 0.0)
                        {
                            d[i + 1] -= p;
                            e[m] = 0.0;
                            break;
                        }

                        s = f / r;
                        c = g / r;
                        g = d[i + 1] - p;
                        r = (d[i] - g) * s + 2.0 * c * b;
                        p = s * r;
                        d[i + 1] = g + p;
                        g = c * r - b;
                        for (int k = 0; k < n; k++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            int rowK = k * n;
                            f = z[rowK + (i + 1)];
                            z[rowK + (i + 1)] = s * z[rowK + i] + c * f;
                            z[rowK + i] = c * z[rowK + i] - s * f;
                        }
                    }

                    if (r == 0.0 && i >= l)
                    {
                        continue;
                    }

                    d[l] -= p;
                    e[l] = g;
                    e[m] = 0.0;
                }
            }

            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double val = d[i] * normF;
                if (!double.IsFinite(val))
                {
                    return MathErrorCode.ArithmeticOverflow;
                }

                d[i] = val == 0.0 ? 0.0 : val;
            }

            // Sort descending and permute eigenvector columns to match.
            for (int i = 0; i < n - 1; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int best = i;
                for (int j = i + 1; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    if (d[j] > d[best])
                    {
                        best = j;
                    }
                }

                if (best != i)
                {
                    (d[i], d[best]) = (d[best], d[i]);
                    for (int rIdx = 0; rIdx < n; rIdx++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        int rowR = rIdx * n;
                        (z[rowR + i], z[rowR + best]) = (z[rowR + best], z[rowR + i]);
                    }
                }
            }

            budget.ThrowIfCancellationRequested();
            d.CopyTo(eigenvalues);
            budget.ThrowIfCancellationRequested();
            z.CopyTo(eigenvectors);
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    // ---- Singular Value Decomposition (Golub-Reinsch Bidiagonalization + Implicit QR) ----

    public static MathErrorCode MatSvd(
        scoped ReadOnlySpan<double> a,
        int rows,
        int cols,
        scoped Span<double> u,
        scoped Span<double> singularValues,
        scoped Span<double> vt,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim,
        int maxIterationsPerValue = DefaultSvdMaxIterationsPerValue)
    {
        int workSinceCancellationCheck = 0;
        if (IsSmallDims(rows, cols) && maxIterationsPerValue == DefaultSvdMaxIterationsPerValue)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatSvd(a, rows, cols, u, singularValues, vt, ref budget);
        }

        int k = Math.Min(rows, cols);
        long inLenLong = (long)rows * cols;
        long uLenLong = (long)rows * k;
        long vtLenLong = (long)k * cols;
        if (!IsValidDims(rows, cols, maxDim) ||
            maxIterationsPerValue < 1 ||
            inLenLong > int.MaxValue ||
            uLenLong > int.MaxValue ||
            vtLenLong > int.MaxValue ||
            a.Length < inLenLong ||
            u.Length < uLenLong ||
            singularValues.Length < k ||
            vt.Length < vtLenLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int inLen = (int)inLenLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, inLen), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        bool transposed = rows < cols;
        int m = transposed ? cols : rows;
        int n = transposed ? rows : cols;

        if (!budget.TryConsumeOps(Math.Max(1L, (long)m * n * n)))
        {
            return MathErrorCode.BudgetExceeded;
        }

        double scaleF = ComputeFrobeniusNormWithCancellation(a, inLen, ref budget);
        if (scaleF == 0.0)
        {
            budget.ThrowIfCancellationRequested();
            singularValues.Slice(0, k).Clear();
            budget.ThrowIfCancellationRequested();
            u.Slice(0, (int)uLenLong).Clear();
            for (int i = 0; i < k; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                u[i * k + i] = 1.0;
            }

            budget.ThrowIfCancellationRequested();
            vt.Slice(0, (int)vtLenLong).Clear();
            for (int i = 0; i < k; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                vt[i * cols + i] = 1.0;
            }

            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }

        long bufLong = ((long)m * n) + ((long)n * n) + (n * 2L);
        if (bufLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rented = LargeBufferPool<double>.Rent((int)bufLong);
        try
        {
            Span<double> w = rented.AsSpan(0, m * n);
            Span<double> v = rented.AsSpan(m * n, n * n);
            Span<double> d = rented.AsSpan(m * n + n * n, n);
            Span<double> rv1 = rented.AsSpan(m * n + n * n + n, n);

            double invScaleF = 1.0 / scaleF;
            if (transposed)
            {
                for (int i = 0; i < rows; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    int rowOff = i * cols;
                    for (int j = 0; j < cols; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        w[j * n + i] = a[rowOff + j] * invScaleF;
                    }
                }
            }
            else
            {
                for (int i = 0; i < inLen; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    w[i] = a[i] * invScaleF;
                }
            }

            // Householder bidiagonalization.
            double g = 0.0;
            double scale = 0.0;
            double anorm = 0.0;
            for (int i = 0; i < n; i++)
            {
                if (!budget.TryConsume(1))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                int l = i + 1;
                rv1[i] = scale * g;
                g = 0.0;
                double s = 0.0;
                scale = 0.0;
                if (i < m)
                {
                    for (int row = i; row < m; row++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        scale += Math.Abs(w[row * n + i]);
                    }

                    if (scale != 0.0)
                    {
                        double invS = 1.0 / scale;
                        for (int row = i; row < m; row++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            double val = w[row * n + i] * invS;
                            w[row * n + i] = val;
                            s += val * val;
                        }

                        double f = w[i * n + i];
                        g = f >= 0.0 ? -Math.Sqrt(s) : Math.Sqrt(s);
                        double h = f * g - s;
                        w[i * n + i] = f - g;
                        for (int j = l; j < n; j++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            s = 0.0;
                            for (int row = i; row < m; row++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                s += w[row * n + i] * w[row * n + j];
                            }

                            f = s / h;
                            for (int row = i; row < m; row++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                w[row * n + j] += f * w[row * n + i];
                            }
                        }

                        for (int row = i; row < m; row++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            w[row * n + i] *= scale;
                        }
                    }
                }

                d[i] = scale * g;
                g = 0.0;
                s = 0.0;
                scale = 0.0;
                if (i < m && i != n - 1)
                {
                    int rowI = i * n;
                    for (int col = l; col < n; col++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        scale += Math.Abs(w[rowI + col]);
                    }

                    if (scale != 0.0)
                    {
                        double invS = 1.0 / scale;
                        for (int col = l; col < n; col++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            double val = w[rowI + col] * invS;
                            w[rowI + col] = val;
                            s += val * val;
                        }

                        double f = w[rowI + l];
                        g = f >= 0.0 ? -Math.Sqrt(s) : Math.Sqrt(s);
                        double h = f * g - s;
                        w[rowI + l] = f - g;
                        for (int col = l; col < n; col++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            rv1[col] = w[rowI + col] / h;
                        }

                        for (int j = l; j < m; j++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            int rowJ = j * n;
                            s = 0.0;
                            for (int col = l; col < n; col++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                s += w[rowJ + col] * w[rowI + col];
                            }

                            for (int col = l; col < n; col++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                w[rowJ + col] += s * rv1[col];
                            }
                        }

                        for (int col = l; col < n; col++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            w[rowI + col] *= scale;
                        }
                    }
                }

                anorm = Math.Max(anorm, Math.Abs(d[i]) + Math.Abs(rv1[i]));
            }

            // Accumulate right-hand orthogonal transformations V.
            for (int i = n - 1; i >= 0; i--)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                if (i < n - 1)
                {
                    int l = i + 1;
                    if (g != 0.0)
                    {
                        double denom = w[i * n + l] * g;
                        for (int j = l; j < n; j++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            v[j * n + i] = w[i * n + j] / denom;
                        }

                        for (int j = l; j < n; j++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            double s = 0.0;
                            for (int col = l; col < n; col++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                s += w[i * n + col] * v[col * n + j];
                            }

                            for (int col = l; col < n; col++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                v[col * n + j] += s * v[col * n + i];
                            }
                        }
                    }

                    for (int j = l; j < n; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        v[i * n + j] = 0.0;
                        v[j * n + i] = 0.0;
                    }
                }

                v[i * n + i] = 1.0;
                g = rv1[i];
            }

            // Accumulate left-hand orthogonal transformations U in w.
            for (int i = n - 1; i >= 0; i--)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int l = i + 1;
                g = d[i];
                for (int j = l; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    w[i * n + j] = 0.0;
                }

                if (g != 0.0)
                {
                    g = 1.0 / g;
                    for (int j = l; j < n; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        double s = 0.0;
                        for (int row = l; row < m; row++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            s += w[row * n + i] * w[row * n + j];
                        }

                        double f = (s / w[i * n + i]) * g;
                        for (int row = i; row < m; row++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            w[row * n + j] += f * w[row * n + i];
                        }
                    }

                    for (int row = i; row < m; row++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        w[row * n + i] *= g;
                    }
                }
                else
                {
                    for (int row = i; row < m; row++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        w[row * n + i] = 0.0;
                    }
                }

                w[i * n + i] += 1.0;
            }

            // Diagonalize bidiagonal form via Golub-Kahan implicit QR.
            double epsAnorm = MachineEps * Math.Max(1e-30, anorm);
            for (int svIdx = n - 1; svIdx >= 0; svIdx--)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                bool converged = false;
                for (int its = 0; its < maxIterationsPerValue; its++)
                {
                    if (!budget.TryConsume(1))
                    {
                        return MathErrorCode.BudgetExceeded;
                    }

                    bool flag = true;
                    int l = svIdx;
                    int nm = 0;
                    for (; l >= 0; l--)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        nm = l - 1;
                        if (l == 0 || Math.Abs(rv1[l]) <= epsAnorm)
                        {
                            flag = false;
                            break;
                        }

                        if (Math.Abs(d[nm]) <= epsAnorm)
                        {
                            break;
                        }
                    }

                    if (flag)
                    {
                        double c = 0.0;
                        double s = 1.0;
                        for (int i = l; i <= svIdx; i++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            double f = s * rv1[i];
                            rv1[i] = c * rv1[i];
                            if (Math.Abs(f) <= epsAnorm)
                            {
                                break;
                            }

                            double g2 = d[i];
                            double h = Hypot(f, g2);
                            d[i] = h;
                            h = 1.0 / h;
                            c = g2 * h;
                            s = -f * h;
                            for (int row = 0; row < m; row++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                int rowOff = row * n;
                                double y = w[rowOff + nm];
                                double z = w[rowOff + i];
                                w[rowOff + nm] = y * c + z * s;
                                w[rowOff + i] = z * c - y * s;
                            }
                        }
                    }

                    double zVal = d[svIdx];
                    if (l == svIdx)
                    {
                        if (zVal < 0.0)
                        {
                            d[svIdx] = -zVal;
                            for (int row = 0; row < n; row++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                v[row * n + svIdx] = -v[row * n + svIdx];
                            }
                        }

                        converged = true;
                        break;
                    }

                    // Guard d[0] == 0 before Wilkinson shift division by x = d[l].
                    if (Math.Abs(d[l]) <= epsAnorm)
                    {
                        double cZero = 0.0;
                        double sZero = 1.0;
                        double fZero = rv1[l + 1];
                        rv1[l + 1] = 0.0;
                        for (int i = l + 1; i <= svIdx; i++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            double f = sZero * fZero;
                            double g2 = d[i];
                            double h = Hypot(f, g2);
                            d[i] = h;
                            h = 1.0 / h;
                            cZero = g2 * h;
                            sZero = -f * h;
                            if (i < svIdx)
                            {
                                fZero = rv1[i + 1];
                                rv1[i + 1] = cZero * fZero;
                            }

                            for (int row = 0; row < n; row++)
                            {
                                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                                int rowOff = row * n;
                                double vx = v[rowOff + l];
                                double vi = v[rowOff + i];
                                v[rowOff + l] = vx * cZero + vi * sZero;
                                v[rowOff + i] = vi * cZero - vx * sZero;
                            }
                        }

                        continue;
                    }

                    double x = d[l];
                    nm = svIdx - 1;
                    double yVal = d[nm];
                    double gVal = rv1[nm];
                    double hVal = rv1[svIdx];
                    double fVal = ((yVal - zVal) * (yVal + zVal) + (gVal - hVal) * (gVal + hVal)) / (2.0 * hVal * yVal);
                    double gHyp = Hypot(fVal, 1.0);
                    fVal = ((x - zVal) * (x + zVal) + hVal * ((yVal / (fVal + (fVal >= 0.0 ? gHyp : -gHyp))) - hVal)) / x;

                    double cRot = 1.0;
                    double sRot = 1.0;
                    for (int j = l; j <= nm; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        int i = j + 1;
                        gVal = rv1[i];
                        yVal = d[i];
                        hVal = sRot * gVal;
                        gVal = cRot * gVal;
                        double zNorm = Hypot(fVal, hVal);
                        rv1[j] = zNorm;
                        cRot = fVal / zNorm;
                        sRot = hVal / zNorm;
                        fVal = x * cRot + gVal * sRot;
                        gVal = gVal * cRot - x * sRot;
                        hVal = yVal * sRot;
                        yVal *= cRot;
                        for (int row = 0; row < n; row++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            int rowOff = row * n;
                            double vx = v[rowOff + j];
                            double vz = v[rowOff + i];
                            v[rowOff + j] = vx * cRot + vz * sRot;
                            v[rowOff + i] = vz * cRot - vx * sRot;
                        }

                        zNorm = Hypot(fVal, hVal);
                        d[j] = zNorm;
                        if (zNorm != 0.0)
                        {
                            zNorm = 1.0 / zNorm;
                            cRot = fVal * zNorm;
                            sRot = hVal * zNorm;
                        }

                        fVal = cRot * gVal + sRot * yVal;
                        x = cRot * yVal - sRot * gVal;
                        for (int row = 0; row < m; row++)
                        {
                            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                            int rowOff = row * n;
                            double uy = w[rowOff + j];
                            double uz = w[rowOff + i];
                            w[rowOff + j] = uy * cRot + uz * sRot;
                            w[rowOff + i] = uz * cRot - uy * sRot;
                        }
                    }

                    rv1[l] = 0.0;
                    rv1[svIdx] = fVal;
                    d[svIdx] = x;
                }

                if (!converged)
                {
                    return MathErrorCode.ConvergenceFailure;
                }
            }

            for (int j = 0; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double val = d[j] * scaleF;
                if (!double.IsFinite(val))
                {
                    return MathErrorCode.ArithmeticOverflow;
                }

                d[j] = val == 0.0 ? 0.0 : val;
            }

            // Sort singular values descending and permute columns of U (w) and V (v).
            for (int i = 0; i < n - 1; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int best = i;
                for (int j = i + 1; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    if (d[j] > d[best])
                    {
                        best = j;
                    }
                }

                if (best != i)
                {
                    (d[i], d[best]) = (d[best], d[i]);
                    for (int row = 0; row < m; row++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        int rowOff = row * n;
                        (w[rowOff + i], w[rowOff + best]) = (w[rowOff + best], w[rowOff + i]);
                    }

                    for (int row = 0; row < n; row++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        int rowOff = row * n;
                        (v[rowOff + i], v[rowOff + best]) = (v[rowOff + best], v[rowOff + i]);
                    }
                }
            }

            budget.ThrowIfCancellationRequested();
            d.CopyTo(singularValues);
            if (!transposed)
            {
                budget.ThrowIfCancellationRequested();
                w.CopyTo(u);
                for (int i = 0; i < n; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    int rowI = i * n;
                    for (int j = 0; j < n; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        vt[rowI + j] = v[j * n + i];
                    }
                }
            }
            else
            {
                budget.ThrowIfCancellationRequested();
                v.CopyTo(u);
                for (int i = 0; i < n; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    int rowI = i * m;
                    for (int j = 0; j < m; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        vt[rowI + j] = w[j * n + i];
                    }
                }
            }

            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    // ---- General Real Eigenvalues (Householder Hessenberg + Francis Double-Shift QR) ----

    public static MathErrorCode MatEigenGeneral(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> realEigenvalues,
        scoped Span<double> imagEigenvalues,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        if (n <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatEigenGeneral(a, n, realEigenvalues, imagEigenvalues, ref budget);
        }

        long nnLong = (long)n * n;
        if (!IsValidDim(n, maxDim) || nnLong > int.MaxValue || a.Length < nnLong || realEigenvalues.Length < n || imagEigenvalues.Length < n)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = (int)nnLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, nn), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        if (!budget.TryConsumeOps(Math.Max(1L, (long)n * n * n)))
        {
            return MathErrorCode.BudgetExceeded;
        }

        double[] rented = LargeBufferPool<double>.Rent(nn);
        try
        {
            Span<double> h = rented.AsSpan(0, nn);
            budget.ThrowIfCancellationRequested();
            a.Slice(0, nn).CopyTo(h);

            BalanceRadix2(h, n, ref budget);
            MathErrorCode hessErr = ReduceToUpperHessenberg(h, n, ref budget);
            if (hessErr != MathErrorCode.None)
            {
                return hessErr;
            }

            return FrancisDoubleShiftQr(h, n, realEigenvalues, imagEigenvalues, ref budget);
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    private static void BalanceRadix2(scoped Span<double> a, int n, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        const double radix = 2.0;
        const double radixSq = radix * radix;
        const double factor = 0.95;
        const double maxMagnitudeGuard = 1e150;

        for (int sweep = 0; sweep < 10; sweep++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            bool converged = true;
            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double c = 0.0;
                double r = 0.0;
                for (int j = 0; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    if (j != i)
                    {
                        c += Math.Abs(a[j * n + i]);
                        r += Math.Abs(a[i * n + j]);
                    }
                }

                if (c == 0.0 || r == 0.0 || !double.IsFinite(c) || !double.IsFinite(r))
                {
                    continue;
                }

                double g = r / radix;
                double f = 1.0;
                double s = c + r;
                while (c < g && c < maxMagnitudeGuard && f < maxMagnitudeGuard)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    f *= radix;
                    c *= radixSq;
                }

                g = r * radix;
                while (c > g && f > 1.0 / maxMagnitudeGuard)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    f /= radix;
                    c /= radixSq;
                }

                if ((c + r) / f < factor * s)
                {
                    double invF = 1.0 / f;
                    if (!double.IsFinite(f) || !double.IsFinite(invF) || f == 0.0)
                    {
                        continue;
                    }

                    converged = false;
                    int rowI = i * n;
                    for (int j = 0; j < n; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        a[rowI + j] *= invF;
                    }

                    for (int j = 0; j < n; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        a[j * n + i] *= f;
                    }
                }
            }

            if (converged)
            {
                break;
            }
        }
        budget.ThrowIfCancellationRequested();
    }

    private static MathErrorCode ReduceToUpperHessenberg(scoped Span<double> h, int n, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        for (int k = 0; k < n - 2; k++)
        {
            if (!budget.TryConsume(1))
            {
                return MathErrorCode.BudgetExceeded;
            }

            double scale = 0.0;
            for (int i = k + 1; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                scale += Math.Abs(h[i * n + k]);
            }

            if (scale == 0.0)
            {
                continue;
            }

            double invScale = 1.0 / scale;
            double normSq = 0.0;
            for (int i = k + 1; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double scaled = h[i * n + k] * invScale;
                h[i * n + k] = scaled;
                normSq += scaled * scaled;
            }

            double f = h[(k + 1) * n + k];
            double g = f >= 0.0 ? -Math.Sqrt(normSq) : Math.Sqrt(normSq);
            double denom = normSq - f * g;
            h[(k + 1) * n + k] = f - g;

            for (int j = k + 1; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double dot = 0.0;
                for (int i = k + 1; i < n; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    dot += h[i * n + k] * h[i * n + j];
                }

                double factor = dot / denom;
                for (int i = k + 1; i < n; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    h[i * n + j] -= factor * h[i * n + k];
                }
            }

            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowI = i * n;
                double dot = 0.0;
                for (int j = k + 1; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    dot += h[rowI + j] * h[j * n + k];
                }

                double factor = dot / denom;
                for (int j = k + 1; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    h[rowI + j] -= factor * h[j * n + k];
                }
            }

            h[(k + 1) * n + k] = scale * g;
            for (int i = k + 2; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                h[i * n + k] = 0.0;
            }
        }

        budget.ThrowIfCancellationRequested();
        return MathErrorCode.None;
    }

    private static MathErrorCode FrancisDoubleShiftQr(
        scoped Span<double> h,
        int n,
        scoped Span<double> wr,
        scoped Span<double> wi,
        ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        const double decompEps = 1e-14;
        double normF = ComputeFrobeniusNormWithCancellation(h, n * n, ref budget);
        int maxTotalIterations = 40 * n;
        int totalIterations = 0;
        int localIterations = 0;
        int nn = n - 1;
        double tShift = 0.0;

        while (nn >= 0)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            int l = nn;
            while (l > 0)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double s = Math.Abs(h[(l - 1) * n + (l - 1)]) + Math.Abs(h[l * n + l]);
                if (s == 0.0)
                {
                    s = normF;
                }

                if (Math.Abs(h[l * n + (l - 1)]) <= decompEps * Math.Max(1e-30, s))
                {
                    h[l * n + (l - 1)] = 0.0;
                    break;
                }

                l--;
            }

            if (l == nn)
            {
                double val = h[nn * n + nn];
                wr[nn] = val == 0.0 ? 0.0 : val;
                wi[nn] = 0.0;
                nn--;
                localIterations = 0;
                continue;
            }

            if (l == nn - 1)
            {
                double p = 0.5 * (h[(nn - 1) * n + (nn - 1)] - h[nn * n + nn]);
                double q = p * p + h[(nn - 1) * n + nn] * h[nn * n + (nn - 1)];
                double avg = h[nn * n + nn] + p;
                if (q >= 0.0)
                {
                    double z = Math.Sqrt(q);
                    z = p >= 0.0 ? p + z : p - z;
                    double r1 = h[nn * n + nn] + z;
                    double r2 = z != 0.0 ? h[nn * n + nn] - (h[(nn - 1) * n + nn] * h[nn * n + (nn - 1)]) / z : r1;
                    wr[nn - 1] = r1 == 0.0 ? 0.0 : r1;
                    wr[nn] = r2 == 0.0 ? 0.0 : r2;
                    wi[nn - 1] = 0.0;
                    wi[nn] = 0.0;
                }
                else
                {
                    double z = Math.Sqrt(-q);
                    wr[nn - 1] = avg == 0.0 ? 0.0 : avg;
                    wr[nn] = wr[nn - 1];
                    wi[nn - 1] = z;
                    wi[nn] = -z;
                }

                nn -= 2;
                localIterations = 0;
                continue;
            }

            if (++totalIterations > maxTotalIterations)
            {
                return MathErrorCode.ConvergenceFailure;
            }

            if (!budget.TryConsume(Math.Max(1, (nn - l + 1) / DslExecutionBudget.CheapOperationsPerUnit)))
            {
                return MathErrorCode.BudgetExceeded;
            }

            double x = h[nn * n + nn];
            double y = h[(nn - 1) * n + (nn - 1)];
            double w = h[nn * n + (nn - 1)] * h[(nn - 1) * n + nn];

            localIterations++;
            if (localIterations % 10 == 0)
            {
                tShift += x;
                for (int i = 0; i <= nn; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    h[i * n + i] -= x;
                }

                double adhoc = Math.Abs(h[nn * n + (nn - 1)]) + Math.Abs(h[(nn - 1) * n + (nn - 2)]);
                x = 0.75 * adhoc;
                y = x;
                w = -0.4375 * adhoc * adhoc;
            }

            int m = nn - 2;
            double pVal = 0.0;
            double qVal = 0.0;
            double rVal = 0.0;
            while (m >= l)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double z = h[m * n + m];
                double rShift = x - z;
                double sShift = y - z;
                pVal = (rShift * sShift - w) / h[(m + 1) * n + m] + h[m * n + (m + 1)];
                qVal = h[(m + 1) * n + (m + 1)] - z - rShift - sShift;
                rVal = h[(m + 2) * n + (m + 1)];
                double sNorm = Math.Abs(pVal) + Math.Abs(qVal) + Math.Abs(rVal);
                if (sNorm == 0.0)
                {
                    if (m == l)
                    {
                        pVal = 1.0;
                        qVal = 0.0;
                        rVal = 0.0;
                        break;
                    }

                    m--;
                    continue;
                }

                pVal /= sNorm;
                qVal /= sNorm;
                rVal /= sNorm;
                if (m == l)
                {
                    break;
                }

                double uCheck = Math.Abs(h[m * n + (m - 1)]) * (Math.Abs(qVal) + Math.Abs(rVal));
                double vCheck = Math.Abs(pVal) * (Math.Abs(h[(m - 1) * n + (m - 1)]) + Math.Abs(z) + Math.Abs(h[(m + 1) * n + (m + 1)]));
                if (uCheck <= decompEps * vCheck)
                {
                    break;
                }

                m--;
            }

            for (int i = m + 2; i <= nn; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                h[i * n + (i - 2)] = 0.0;
                if (i != m + 2)
                {
                    h[i * n + (i - 3)] = 0.0;
                }
            }

            for (int k = m; k <= nn - 1; k++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                bool notLast = k != nn - 1;
                if (k != m)
                {
                    pVal = h[k * n + (k - 1)];
                    qVal = h[(k + 1) * n + (k - 1)];
                    rVal = notLast ? h[(k + 2) * n + (k - 1)] : 0.0;
                    double scaleX = Math.Abs(pVal) + Math.Abs(qVal) + Math.Abs(rVal);
                    if (scaleX == 0.0)
                    {
                        continue;
                    }

                    pVal /= scaleX;
                    qVal /= scaleX;
                    rVal /= scaleX;
                    double sSign = Math.Sqrt(pVal * pVal + qVal * qVal + rVal * rVal);
                    if (pVal < 0.0)
                    {
                        sSign = -sSign;
                    }

                    h[k * n + (k - 1)] = -sSign * scaleX;
                    ApplyBulgeStep(h, n, nn, l, k, notLast, pVal, qVal, rVal, sSign, ref budget);
                }
                else
                {
                    double sSign = Math.Sqrt(pVal * pVal + qVal * qVal + rVal * rVal);
                    if (sSign == 0.0)
                    {
                        continue;
                    }

                    if (pVal < 0.0)
                    {
                        sSign = -sSign;
                    }

                    ApplyBulgeStep(h, n, nn, l, k, notLast, pVal, qVal, rVal, sSign, ref budget);
                }
            }
        }

        if (tShift != 0.0)
        {
            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                wr[i] += tShift;
            }
        }

        budget.ThrowIfCancellationRequested();
        return MathErrorCode.None;
    }

    private static void ApplyBulgeStep(
        scoped Span<double> h,
        int n,
        int nn,
        int l,
        int k,
        bool notLast,
        double pVal,
        double qVal,
        double rVal,
        double sSign, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        double pPlusS = pVal + sSign;
        if (pPlusS == 0.0)
        {
            return;
        }

        double x = qVal / pPlusS;
        double y = rVal / pPlusS;
        double px = pPlusS / sSign;
        double qPx = x * px;
        double rPx = y * px;

        for (int j = k; j <= nn; j++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            double p = h[k * n + j] + x * h[(k + 1) * n + j];
            if (notLast)
            {
                p += y * h[(k + 2) * n + j];
                h[(k + 2) * n + j] -= p * rPx;
            }

            h[(k + 1) * n + j] -= p * qPx;
            h[k * n + j] -= p * px;
        }

        int rowEnd = Math.Min(nn, k + 3);
        for (int i = l; i <= rowEnd; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            int rowOff = i * n;
            double p = px * h[rowOff + k] + qPx * h[rowOff + (k + 1)];
            if (notLast)
            {
                p += rPx * h[rowOff + (k + 2)];
                h[rowOff + (k + 2)] -= p * y;
            }

            h[rowOff + (k + 1)] -= p * x;
            h[rowOff + k] -= p;
        }
        budget.ThrowIfCancellationRequested();
    }

    // ---- Matrix Exponential (Higham Padé [13/13]) ----

    public static MathErrorCode MatExpm(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> result,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (n <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatExpm(a, n, result, ref budget);
        }

        const double theta13 = 5.371920351148152;
        const int maxScalingPower = 30;
        const double b0 = 64764752532480000.0;
        const double b1 = 32382376266240000.0;
        const double b2 = 7771770303897600.0;
        const double b3 = 1187353796428800.0;
        const double b4 = 129060195264000.0;
        const double b5 = 10559470521600.0;
        const double b6 = 670442572800.0;
        const double b7 = 33522128640.0;
        const double b8 = 1323241920.0;
        const double b9 = 40840800.0;
        const double b10 = 960960.0;
        const double b11 = 16380.0;
        const double b12 = 182.0;
        const double b13 = 1.0;

        long nnLong = (long)n * n;
        if (!IsValidDim(n, maxDim) || nnLong > int.MaxValue || a.Length < nnLong || result.Length < nnLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = (int)nnLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, nn), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        double traceSum = 0.0;
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            traceSum += a[i * n + i];
        }

        double mu = traceSum / n;
        if (!double.IsFinite(mu))
        {
            return MathErrorCode.ArithmeticOverflow;
        }

        // Compute ||A - mu*I||_1 before renting large scratch matrices.
        double norm1 = 0.0;
        for (int j = 0; j < n; j++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            double colSum = 0.0;
            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double val = a[i * n + j];
                if (i == j)
                {
                    val -= mu;
                }

                colSum += Math.Abs(val);
            }

            if (colSum > norm1)
            {
                norm1 = colSum;
            }
        }

        if (!double.IsFinite(norm1))
        {
            return MathErrorCode.DomainError;
        }

        int s = norm1 > theta13 ? Math.Max(0, (int)Math.Ceiling(Math.Log2(norm1 / theta13))) : 0;
        if (s > maxScalingPower)
        {
            return MathErrorCode.DomainError;
        }

        long mulOps = (6L + s) * n * n * n;
        if (!budget.TryConsumeOps(mulOps))
        {
            return MathErrorCode.BudgetExceeded;
        }

        // 11 square buffers + 3 vector buffers.
        long bufLong = (nnLong * 11L) + (n * 3L);
        if (bufLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rentedD = LargeBufferPool<double>.Rent((int)bufLong);
        int[] rentedI = LargeBufferPool<int>.Rent(n);
        try
        {
            Span<double> b = rentedD.AsSpan(0, nn);
            Span<double> b2Mat = rentedD.AsSpan(nn, nn);
            Span<double> b4Mat = rentedD.AsSpan(nn * 2, nn);
            Span<double> b6Mat = rentedD.AsSpan(nn * 3, nn);
            Span<double> w1 = rentedD.AsSpan(nn * 4, nn);
            Span<double> w2 = rentedD.AsSpan(nn * 5, nn);
            Span<double> uMat = rentedD.AsSpan(nn * 6, nn);
            Span<double> vMat = rentedD.AsSpan(nn * 7, nn);
            Span<double> lu = rentedD.AsSpan(nn * 8, nn);
            Span<double> rCur = rentedD.AsSpan(nn * 9, nn);
            Span<double> rNext = rentedD.AsSpan(nn * 10, nn);
            Span<double> colRhs = rentedD.AsSpan(nn * 11, n);
            Span<double> colSol = rentedD.AsSpan(nn * 11 + n, n);
            Span<double> yScratch = rentedD.AsSpan(nn * 11 + (n * 2), n);
            Span<int> perm = rentedI.AsSpan(0, n);

            double scale = Math.Pow(2.0, -s);
            for (int i = 0; i < nn; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                b[i] = a[i] * scale;
            }

            double scaledMu = mu * scale;
            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                b[i * n + i] -= scaledMu;
            }

            MultiplySquareNoBudget(b, b, b2Mat, n, ref budget);
            MultiplySquareNoBudget(b2Mat, b2Mat, b4Mat, n, ref budget);
            MultiplySquareNoBudget(b4Mat, b2Mat, b6Mat, n, ref budget);

            for (int i = 0; i < nn; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                w1[i] = (b13 * b6Mat[i]) + (b11 * b4Mat[i]) + (b9 * b2Mat[i]);
            }

            MultiplySquareNoBudget(b6Mat, w1, w2, n, ref budget);
            for (int i = 0; i < nn; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                w2[i] += (b7 * b6Mat[i]) + (b5 * b4Mat[i]) + (b3 * b2Mat[i]);
            }

            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                w2[i * n + i] += b1;
            }

            MultiplySquareNoBudget(b, w2, uMat, n, ref budget);

            for (int i = 0; i < nn; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                w1[i] = (b12 * b6Mat[i]) + (b10 * b4Mat[i]) + (b8 * b2Mat[i]);
            }

            MultiplySquareNoBudget(b6Mat, w1, vMat, n, ref budget);
            for (int i = 0; i < nn; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                vMat[i] += (b6 * b6Mat[i]) + (b4 * b4Mat[i]) + (b2 * b2Mat[i]);
            }

            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                vMat[i * n + i] += b0;
            }

            // Reuse w1 = lhs (V - U), w2 = rhs (V + U).
            for (int i = 0; i < nn; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                w1[i] = vMat[i] - uMat[i];
                w2[i] = vMat[i] + uMat[i];
            }

            MathErrorCode luErr = FactorLuLarge(w1, n, lu, perm, out _, ref budget);
            if (luErr != MathErrorCode.None)
            {
                return luErr;
            }

            for (int j = 0; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                for (int i = 0; i < n; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    colRhs[i] = w2[i * n + j];
                }

                MathErrorCode solveErr = SolveLuFactoredLarge(lu, n, perm, colRhs, colSol, yScratch, ref budget);
                if (solveErr != MathErrorCode.None)
                {
                    return solveErr;
                }

                for (int i = 0; i < n; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    rCur[i * n + j] = colSol[i];
                }
            }

            for (int sq = 0; sq < s; sq++)
            {
                if (!budget.TryConsume(1))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                MultiplySquareNoBudget(rCur, rCur, rNext, n, ref budget);
                budget.ThrowIfCancellationRequested();
                rNext.CopyTo(rCur);
            }

            double maxAbsR = 0.0;
            for (int i = 0; i < nn; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                if (!double.IsFinite(rCur[i]))
                {
                    return MathErrorCode.ArithmeticOverflow;
                }

                maxAbsR = Math.Max(maxAbsR, Math.Abs(rCur[i]));
            }

            if (maxAbsR == 0.0)
            {
                budget.ThrowIfCancellationRequested();
                result.Slice(0, nn).Clear();
                budget.ThrowIfCancellationRequested();
                return MathErrorCode.None;
            }

            double logMax = Math.Log(maxAbsR) + mu;
            if (logMax < -745.0)
            {
                budget.ThrowIfCancellationRequested();
                result.Slice(0, nn).Clear();
                budget.ThrowIfCancellationRequested();
                return MathErrorCode.None;
            }

            if (mu >= -709.0 && mu <= 709.0)
            {
                double expMu = Math.Exp(mu);
                for (int i = 0; i < nn; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double val = rCur[i] * expMu;
                    if (!double.IsFinite(val))
                    {
                        return MathErrorCode.ArithmeticOverflow;
                    }

                    result[i] = val == 0.0 ? 0.0 : val;
                }

                budget.ThrowIfCancellationRequested();
                return MathErrorCode.None;
            }

            double halfExp = Math.Exp(0.5 * mu);
            if (!double.IsFinite(halfExp))
            {
                return MathErrorCode.ArithmeticOverflow;
            }

            for (int i = 0; i < nn; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double val = (rCur[i] * halfExp) * halfExp;
                if (!double.IsFinite(val))
                {
                    return MathErrorCode.ArithmeticOverflow;
                }

                result[i] = val == 0.0 ? 0.0 : val;
            }

            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rentedD);
            LargeBufferPool<int>.Return(rentedI);
        }
    }

    // ---- Shared Helpers ----

    private static double Hypot(double a, double b)
    {
        double absA = Math.Abs(a);
        double absB = Math.Abs(b);
        if (absA > absB)
        {
            double r = absB / absA;
            return absA * Math.Sqrt(1.0 + r * r);
        }

        if (absB == 0.0)
        {
            return 0.0;
        }

        double r2 = absA / absB;
        return absB * Math.Sqrt(1.0 + r2 * r2);
    }

    private static double ValidateSymmetric(scoped ReadOnlySpan<double> a, int n, double normF, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        double symLimit = DslLinearAlgebraMath.SymmetryTolerance * normF;
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            int rowI = i * n;
            for (int j = i + 1; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double diff = Math.Abs(a[rowI + j] - a[j * n + i]);
                if (diff > symLimit)
                {
                    return diff;
                }
            }
        }

        budget.ThrowIfCancellationRequested();
        return 0.0;
    }

    private static void SetIdentity(scoped Span<double> matrix, int n, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        matrix.Slice(0, n * n).Clear();
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            matrix[i * n + i] = 1.0;
        }
        budget.ThrowIfCancellationRequested();
    }

    private static void MultiplySquareNoBudget(scoped ReadOnlySpan<double> a, scoped ReadOnlySpan<double> b, scoped Span<double> c, int n, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        c.Slice(0, n * n).Clear();
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            int rowA = i * n;
            for (int k = 0; k < n; k++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double aik = a[rowA + k];
                int rowB = k * n;
                for (int j = 0; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    c[rowA + j] += aik * b[rowB + j];
                }
            }
        }
        budget.ThrowIfCancellationRequested();
    }
}
