#nullable enable

using System;
using System.Buffers;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Pure C# small dense linear algebra primitives over row-major <see cref="Span{T}"/> buffers.
/// Self-contained with zero DSL budget dependency; never throws on non-SPD, singular, or non-finite matrices.
/// </summary>
internal static class SmallDenseLinearAlgebra
{
    public const int MaxSupportedDimension = 64;

    private const double CholeskyPivotTolerance = 1e-15;
    private const double JacobiConvergenceTolerance = 1e-15;
    private const int JacobiMaxSweeps = 100;
    private const double OneSidedJacobiTolerance = 1e-15;
    private const int OneSidedJacobiMaxSweeps = 64;

    /// <summary>
    /// Computes the lower-triangular Cholesky factor <c>L</c> such that <c>L * L^T = A</c>
    /// for a symmetric positive-definite matrix <paramref name="symmetricMatrix"/>.
    /// </summary>
    public static bool TryCholesky(ReadOnlySpan<double> symmetricMatrix, int n, Span<double> lowerL)
    {
        if (n <= 0 || n > MaxSupportedDimension)
        {
            return false;
        }

        int size = n * n;
        if (symmetricMatrix.Length < size || lowerL.Length < size)
        {
            return false;
        }

        double maxDiag = 0.0;
        for (int i = 0; i < size; i++)
        {
            if (!double.IsFinite(symmetricMatrix[i]))
            {
                return false;
            }
        }

        for (int i = 0; i < n; i++)
        {
            double d = symmetricMatrix[(i * n) + i];
            if (d <= 0.0)
            {
                return false;
            }

            if (d > maxDiag)
            {
                maxDiag = d;
            }
        }

        if (maxDiag <= 0.0 || !double.IsFinite(maxDiag))
        {
            return false;
        }

        double pivotFloor = CholeskyPivotTolerance * maxDiag;
        lowerL.Slice(0, size).Clear();

        for (int i = 0; i < n; i++)
        {
            int rowI = i * n;
            for (int j = 0; j <= i; j++)
            {
                int rowJ = j * n;
                double sum = 0.0;
                for (int k = 0; k < j; k++)
                {
                    sum += lowerL[rowI + k] * lowerL[rowJ + k];
                }

                if (i == j)
                {
                    double diag = symmetricMatrix[rowI + i] - sum;
                    if (!double.IsFinite(diag) || diag <= pivotFloor)
                    {
                        return false;
                    }

                    lowerL[rowI + i] = Math.Sqrt(diag);
                }
                else
                {
                    double symVal = 0.5 * (symmetricMatrix[rowI + j] + symmetricMatrix[rowJ + i]);
                    double ljj = lowerL[rowJ + j];
                    if (ljj <= 0.0)
                    {
                        return false;
                    }

                    double val = (symVal - sum) / ljj;
                    if (!double.IsFinite(val))
                    {
                        return false;
                    }

                    lowerL[rowI + j] = val;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Solves <c>L * x = b</c> where <paramref name="lowerL"/> is lower-triangular with positive diagonal.
    /// </summary>
    public static bool TryForwardSolve(
        ReadOnlySpan<double> lowerL,
        int n,
        ReadOnlySpan<double> b,
        Span<double> x)
    {
        if (n <= 0 || n > MaxSupportedDimension || lowerL.Length < n * n || b.Length < n || x.Length < n)
        {
            return false;
        }

        for (int i = 0; i < n; i++)
        {
            int row = i * n;
            double diag = lowerL[row + i];
            if (!double.IsFinite(diag) || Math.Abs(diag) <= CholeskyPivotTolerance)
            {
                return false;
            }

            double sum = b[i];
            if (!double.IsFinite(sum))
            {
                return false;
            }

            for (int k = 0; k < i; k++)
            {
                sum -= lowerL[row + k] * x[k];
            }

            double xi = sum / diag;
            if (!double.IsFinite(xi))
            {
                return false;
            }

            x[i] = xi;
        }

        return true;
    }

    /// <summary>
    /// Solves <c>L^T * x = y</c> where <paramref name="lowerL"/> is lower-triangular with positive diagonal.
    /// </summary>
    public static bool TryBackwardSolveTranspose(
        ReadOnlySpan<double> lowerL,
        int n,
        ReadOnlySpan<double> y,
        Span<double> x)
    {
        if (n <= 0 || n > MaxSupportedDimension || lowerL.Length < n * n || y.Length < n || x.Length < n)
        {
            return false;
        }

        for (int i = n - 1; i >= 0; i--)
        {
            double diag = lowerL[(i * n) + i];
            if (!double.IsFinite(diag) || Math.Abs(diag) <= CholeskyPivotTolerance)
            {
                return false;
            }

            double sum = y[i];
            if (!double.IsFinite(sum))
            {
                return false;
            }

            for (int k = i + 1; k < n; k++)
            {
                sum -= lowerL[(k * n) + i] * x[k];
            }

            double xi = sum / diag;
            if (!double.IsFinite(xi))
            {
                return false;
            }

            x[i] = xi;
        }

        return true;
    }

    /// <summary>
    /// Computes <c>L^{-1}</c> for a lower-triangular matrix <paramref name="lowerL"/>.
    /// </summary>
    public static bool TryInvertLowerTriangular(ReadOnlySpan<double> lowerL, int n, Span<double> lowerInv)
    {
        if (n <= 0 || n > MaxSupportedDimension)
        {
            return false;
        }

        int size = n * n;
        if (lowerL.Length < size || lowerInv.Length < size)
        {
            return false;
        }

        lowerInv.Slice(0, size).Clear();

        for (int i = 0; i < n; i++)
        {
            int rowI = i * n;
            double lii = lowerL[rowI + i];
            if (!double.IsFinite(lii) || Math.Abs(lii) <= CholeskyPivotTolerance)
            {
                return false;
            }

            double invDiag = 1.0 / lii;
            if (!double.IsFinite(invDiag))
            {
                return false;
            }

            lowerInv[rowI + i] = invDiag;

            for (int j = 0; j < i; j++)
            {
                double sum = 0.0;
                for (int k = j; k < i; k++)
                {
                    sum += lowerL[rowI + k] * lowerInv[(k * n) + j];
                }

                double val = -sum * invDiag;
                if (!double.IsFinite(val))
                {
                    return false;
                }

                lowerInv[rowI + j] = val;
            }
        }

        return true;
    }

    /// <summary>
    /// Computes the inverse <c>A^{-1}</c> of a symmetric positive-definite matrix via Cholesky factorization.
    /// </summary>
    public static bool TryInvertSymmetricPositiveDefinite(
        ReadOnlySpan<double> symmetricMatrix,
        int n,
        Span<double> inverseOut)
    {
        if (n <= 0 || n > MaxSupportedDimension)
        {
            return false;
        }

        int size = n * n;
        if (symmetricMatrix.Length < size || inverseOut.Length < size)
        {
            return false;
        }

        double[] lPool = ArrayPool<double>.Shared.Rent(size);
        double[] lInvPool = ArrayPool<double>.Shared.Rent(size);
        try
        {
            Span<double> l = lPool.AsSpan(0, size);
            Span<double> lInv = lInvPool.AsSpan(0, size);

            if (!TryCholesky(symmetricMatrix, n, l))
            {
                return false;
            }

            if (!TryInvertLowerTriangular(l, n, lInv))
            {
                return false;
            }

            // A^-1 = L^-T * L^-1
            for (int i = 0; i < n; i++)
            {
                for (int j = i; j < n; j++)
                {
                    double sum = 0.0;
                    int kStart = j; // Since L^-1 is lower-triangular, lInv[k, j] == 0 for k < j.
                    for (int k = kStart; k < n; k++)
                    {
                        sum += lInv[(k * n) + i] * lInv[(k * n) + j];
                    }

                    if (!double.IsFinite(sum))
                    {
                        return false;
                    }

                    inverseOut[(i * n) + j] = sum;
                    inverseOut[(j * n) + i] = sum;
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(lPool);
            ArrayPool<double>.Shared.Return(lInvPool);
        }
    }

    /// <summary>
    /// Computes all eigenvalues (sorted descending) and orthonormal eigenvectors (columns of
    /// <paramref name="eigenvectorsRowMajor"/>) of a real symmetric matrix using the cyclic Jacobi method.
    /// </summary>
    public static bool TrySymmetricEigen(
        ReadOnlySpan<double> symmetricMatrix,
        int n,
        Span<double> eigenvaluesDesc,
        Span<double> eigenvectorsRowMajor)
    {
        if (n <= 0 || n > MaxSupportedDimension)
        {
            return false;
        }

        int size = n * n;
        if (symmetricMatrix.Length < size || eigenvaluesDesc.Length < n || eigenvectorsRowMajor.Length < size)
        {
            return false;
        }

        for (int i = 0; i < size; i++)
        {
            if (!double.IsFinite(symmetricMatrix[i]))
            {
                return false;
            }
        }

        if (n == 1)
        {
            eigenvaluesDesc[0] = symmetricMatrix[0];
            eigenvectorsRowMajor[0] = 1.0;
            return true;
        }

        double[] aPool = ArrayPool<double>.Shared.Rent(size);
        double[] vPool = ArrayPool<double>.Shared.Rent(size);
        int[] orderPool = ArrayPool<int>.Shared.Rent(n);
        try
        {
            Span<double> a = aPool.AsSpan(0, size);
            Span<double> v = vPool.AsSpan(0, size);
            Span<int> order = orderPool.AsSpan(0, n);

            // Symmetrize into working copy and initialize V = I.
            v.Clear();
            double scale = 0.0;
            for (int i = 0; i < n; i++)
            {
                v[(i * n) + i] = 1.0;
                double di = symmetricMatrix[(i * n) + i];
                a[(i * n) + i] = di;
                scale = Math.Max(scale, Math.Abs(di));
                for (int j = i + 1; j < n; j++)
                {
                    double sym = 0.5 * (symmetricMatrix[(i * n) + j] + symmetricMatrix[(j * n) + i]);
                    a[(i * n) + j] = sym;
                    a[(j * n) + i] = sym;
                    scale = Math.Max(scale, Math.Abs(sym));
                }
            }

            if (scale == 0.0)
            {
                eigenvaluesDesc.Slice(0, n).Clear();
                eigenvectorsRowMajor.Slice(0, size).Clear();
                for (int i = 0; i < n; i++)
                {
                    eigenvectorsRowMajor[(i * n) + i] = 1.0;
                }

                return true;
            }

            double tol = JacobiConvergenceTolerance * scale;
            bool converged = false;

            for (int sweep = 0; sweep < JacobiMaxSweeps; sweep++)
            {
                double maxOffDiag = 0.0;
                for (int p = 0; p < n - 1; p++)
                {
                    int rowP = p * n;
                    for (int q = p + 1; q < n; q++)
                    {
                        double absApq = Math.Abs(a[rowP + q]);
                        if (absApq > maxOffDiag)
                        {
                            maxOffDiag = absApq;
                        }
                    }
                }

                if (maxOffDiag <= tol)
                {
                    converged = true;
                    break;
                }

                for (int p = 0; p < n - 1; p++)
                {
                    int rowP = p * n;
                    for (int q = p + 1; q < n; q++)
                    {
                        double apq = a[rowP + q];
                        if (Math.Abs(apq) <= tol * 0.1)
                        {
                            continue;
                        }

                        double app = a[rowP + p];
                        double aqq = a[(q * n) + q];
                        double tau = (aqq - app) / (2.0 * apq);
                        double t = tau >= 0.0
                            ? 1.0 / (tau + double.Hypot(1.0, tau))
                            : -1.0 / (-tau + double.Hypot(1.0, tau));
                        double c = 1.0 / Math.Sqrt(1.0 + (t * t));
                        double s = t * c;

                        a[rowP + p] = app - (t * apq);
                        a[(q * n) + q] = aqq + (t * apq);
                        a[rowP + q] = 0.0;
                        a[(q * n) + p] = 0.0;

                        for (int r = 0; r < n; r++)
                        {
                            if (r == p || r == q)
                            {
                                continue;
                            }

                            int rowR = r * n;
                            double arp = a[rowR + p];
                            double arq = a[rowR + q];
                            double newArp = (c * arp) - (s * arq);
                            double newArq = (s * arp) + (c * arq);
                            a[rowR + p] = newArp;
                            a[rowP + r] = newArp;
                            a[rowR + q] = newArq;
                            a[(q * n) + r] = newArq;
                        }

                        for (int r = 0; r < n; r++)
                        {
                            int rowR = r * n;
                            double vrp = v[rowR + p];
                            double vrq = v[rowR + q];
                            v[rowR + p] = (c * vrp) - (s * vrq);
                            v[rowR + q] = (s * vrp) + (c * vrq);
                        }
                    }
                }
            }

            if (!converged)
            {
                return false;
            }

            for (int i = 0; i < n; i++)
            {
                double ev = a[(i * n) + i];
                if (!double.IsFinite(ev))
                {
                    return false;
                }

                order[i] = i;
            }

            // Deterministic descending sort (selection sort for small n <= 64).
            for (int i = 0; i < n - 1; i++)
            {
                int best = i;
                double bestVal = a[(order[i] * n) + order[i]];
                for (int j = i + 1; j < n; j++)
                {
                    double candVal = a[(order[j] * n) + order[j]];
                    if (candVal > bestVal)
                    {
                        best = j;
                        bestVal = candVal;
                    }
                }

                if (best != i)
                {
                    int tmp = order[i];
                    order[i] = order[best];
                    order[best] = tmp;
                }
            }

            for (int col = 0; col < n; col++)
            {
                int srcCol = order[col];
                eigenvaluesDesc[col] = a[(srcCol * n) + srcCol];
                for (int row = 0; row < n; row++)
                {
                    eigenvectorsRowMajor[(row * n) + col] = v[(row * n) + srcCol];
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(aPool);
            ArrayPool<double>.Shared.Return(vPool);
            ArrayPool<int>.Shared.Return(orderPool);
        }
    }

    /// <summary>
    /// Solves the symmetric generalized eigenproblem <c>A * v = lambda * B * v</c> where <c>A</c> is symmetric
    /// and <c>B</c> is symmetric positive definite, returning eigenvalues descending and eigenvectors in columns.
    /// </summary>
    public static bool TryGeneralizedSymmetricEigen(
        ReadOnlySpan<double> matrixA,
        ReadOnlySpan<double> matrixB,
        int n,
        Span<double> eigenvaluesDesc,
        Span<double> eigenvectorsRowMajor)
    {
        if (n <= 0 || n > MaxSupportedDimension)
        {
            return false;
        }

        int size = n * n;
        if (matrixA.Length < size
            || matrixB.Length < size
            || eigenvaluesDesc.Length < n
            || eigenvectorsRowMajor.Length < size)
        {
            return false;
        }

        double[] lPool = ArrayPool<double>.Shared.Rent(size);
        double[] lInvPool = ArrayPool<double>.Shared.Rent(size);
        double[] tmpPool = ArrayPool<double>.Shared.Rent(size);
        double[] symPool = ArrayPool<double>.Shared.Rent(size);
        double[] uPool = ArrayPool<double>.Shared.Rent(size);
        try
        {
            Span<double> l = lPool.AsSpan(0, size);
            Span<double> lInv = lInvPool.AsSpan(0, size);
            Span<double> tmp = tmpPool.AsSpan(0, size);
            Span<double> sym = symPool.AsSpan(0, size);
            Span<double> u = uPool.AsSpan(0, size);

            if (!TryCholesky(matrixB, n, l))
            {
                return false;
            }

            if (!TryInvertLowerTriangular(l, n, lInv))
            {
                return false;
            }

            // tmp = L^-1 * A
            for (int i = 0; i < n; i++)
            {
                int rowI = i * n;
                for (int j = 0; j < n; j++)
                {
                    double sum = 0.0;
                    for (int k = 0; k <= i; k++)
                    {
                        sum += lInv[rowI + k] * matrixA[(k * n) + j];
                    }

                    tmp[rowI + j] = sum;
                }
            }

            // sym = tmp * L^-T, symmetrized
            for (int i = 0; i < n; i++)
            {
                int rowI = i * n;
                for (int j = i; j < n; j++)
                {
                    int rowJ = j * n;
                    double sum = 0.0;
                    for (int k = 0; k <= j; k++)
                    {
                        sum += tmp[rowI + k] * lInv[rowJ + k];
                    }

                    sym[rowI + j] = sum;
                    sym[rowJ + i] = sum;
                }
            }

            if (!TrySymmetricEigen(sym, n, eigenvaluesDesc, u))
            {
                return false;
            }

            // V = L^-T * U
            for (int i = 0; i < n; i++)
            {
                int rowI = i * n;
                for (int j = 0; j < n; j++)
                {
                    double sum = 0.0;
                    for (int k = i; k < n; k++)
                    {
                        sum += lInv[(k * n) + i] * u[(k * n) + j];
                    }

                    if (!double.IsFinite(sum))
                    {
                        return false;
                    }

                    eigenvectorsRowMajor[rowI + j] = sum;
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(lPool);
            ArrayPool<double>.Shared.Return(lInvPool);
            ArrayPool<double>.Shared.Return(tmpPool);
            ArrayPool<double>.Shared.Return(symPool);
            ArrayPool<double>.Shared.Return(uPool);
        }
    }

    /// <summary>
    /// Projects out the column space of <paramref name="designZ"/> (<paramref name="rows"/> x <paramref name="cols"/>)
    /// from <paramref name="targetY"/> (<paramref name="rows"/> x <paramref name="targetCols"/>) in-place using
    /// Householder QR, replacing <paramref name="targetY"/> with <c>Y - Q * (Q^T * Y)</c>.
    /// </summary>
    public static bool TryHouseholderQrProjectResiduals(
        ReadOnlySpan<double> designZ,
        int rows,
        int cols,
        Span<double> targetY,
        int targetCols,
        double relativePivotTolerance = 1e-12)
    {
        if (rows <= 0 || cols < 0 || targetCols <= 0 || cols > rows)
        {
            return false;
        }

        if (cols == 0)
        {
            return true;
        }

        long zSizeLong = (long)rows * cols;
        long ySizeLong = (long)rows * targetCols;
        if (zSizeLong > int.MaxValue || ySizeLong > int.MaxValue)
        {
            return false;
        }

        int zSize = (int)zSizeLong;
        int ySize = (int)ySizeLong;
        if (designZ.Length < zSize || targetY.Length < ySize)
        {
            return false;
        }

        double[] rPool = ArrayPool<double>.Shared.Rent(zSize);
        double[] betaPool = ArrayPool<double>.Shared.Rent(cols);
        double[] vPool = ArrayPool<double>.Shared.Rent(rows);
        double[] qtYPool = ArrayPool<double>.Shared.Rent(ySize);
        try
        {
            Span<double> r = rPool.AsSpan(0, zSize);
            Span<double> betas = betaPool.AsSpan(0, cols);
            Span<double> v = vPool.AsSpan(0, rows);
            Span<double> qtY = qtYPool.AsSpan(0, ySize);

            designZ.Slice(0, zSize).CopyTo(r);
            targetY.Slice(0, ySize).CopyTo(qtY);

            for (int i = 0; i < ySize; i++)
            {
                if (!double.IsFinite(qtY[i]))
                {
                    return false;
                }
            }

            double maxDiag = 0.0;
            double minDiag = double.PositiveInfinity;

            for (int k = 0; k < cols; k++)
            {
                double normSq = 0.0;
                for (int i = k; i < rows; i++)
                {
                    double val = r[(i * cols) + k];
                    if (!double.IsFinite(val))
                    {
                        return false;
                    }

                    normSq += val * val;
                }

                double norm = Math.Sqrt(normSq);
                if (!double.IsFinite(norm) || norm <= 0.0)
                {
                    return false;
                }

                double x0 = r[(k * cols) + k];
                double alpha = x0 >= 0.0 ? -norm : norm;
                double v0 = x0 - alpha;

                v[k] = 1.0;
                double vNormSq = 1.0;
                for (int i = k + 1; i < rows; i++)
                {
                    double vi = r[(i * cols) + k] / v0;
                    v[i] = vi;
                    vNormSq += vi * vi;
                }

                double beta = 2.0 / vNormSq;
                betas[k] = beta;

                r[(k * cols) + k] = alpha;
                for (int i = k + 1; i < rows; i++)
                {
                    r[(i * cols) + k] = v[i];
                }

                double absDiag = Math.Abs(alpha);
                if (absDiag > maxDiag)
                {
                    maxDiag = absDiag;
                }

                if (absDiag < minDiag)
                {
                    minDiag = absDiag;
                }

                // Apply H_k to remaining columns of R.
                for (int j = k + 1; j < cols; j++)
                {
                    double dot = r[(k * cols) + j];
                    for (int i = k + 1; i < rows; i++)
                    {
                        dot += v[i] * r[(i * cols) + j];
                    }

                    double factor = beta * dot;
                    r[(k * cols) + j] -= factor;
                    for (int i = k + 1; i < rows; i++)
                    {
                        r[(i * cols) + j] -= factor * v[i];
                    }
                }

                // Apply H_k to qtY = Q^T * Y.
                for (int c = 0; c < targetCols; c++)
                {
                    double dot = qtY[(k * targetCols) + c];
                    for (int i = k + 1; i < rows; i++)
                    {
                        dot += v[i] * qtY[(i * targetCols) + c];
                    }

                    double factor = beta * dot;
                    qtY[(k * targetCols) + c] -= factor;
                    for (int i = k + 1; i < rows; i++)
                    {
                        qtY[(i * targetCols) + c] -= factor * v[i];
                    }
                }
            }

            if (maxDiag <= 0.0 || minDiag <= relativePivotTolerance * maxDiag)
            {
                return false;
            }

            // Zero out top `cols` rows of qtY (leaving (I - Q_1 Q_1^T) components in Q-basis),
            // then apply H_0 ... H_{cols-1} in reverse order to map back to standard basis.
            qtY.Slice(0, cols * targetCols).Clear();

            for (int k = cols - 1; k >= 0; k--)
            {
                double beta = betas[k];
                for (int c = 0; c < targetCols; c++)
                {
                    double dot = qtY[(k * targetCols) + c];
                    for (int i = k + 1; i < rows; i++)
                    {
                        dot += r[(i * cols) + k] * qtY[(i * targetCols) + c];
                    }

                    double factor = beta * dot;
                    qtY[(k * targetCols) + c] -= factor;
                    for (int i = k + 1; i < rows; i++)
                    {
                        qtY[(i * targetCols) + c] -= factor * r[(i * cols) + k];
                    }
                }
            }

            qtY.CopyTo(targetY.Slice(0, ySize));
            return true;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(rPool);
            ArrayPool<double>.Shared.Return(betaPool);
            ArrayPool<double>.Shared.Return(vPool);
            ArrayPool<double>.Shared.Return(qtYPool);
        }
    }

    /// <summary>
    /// Solves linear least squares <c>min ||X * beta - y||_2</c> via Householder QR and computes the exact
    /// 2-norm condition number <c>kappa_2(X) = sigma_max(R) / sigma_min(R)</c> via one-sided Jacobi SVD on <c>R</c>.
    /// </summary>
    public static bool TryHouseholderQrOls(
        ReadOnlySpan<double> designX,
        int rows,
        int cols,
        ReadOnlySpan<double> y,
        Span<double> coefficients,
        out double conditionNumber)
    {
        conditionNumber = double.PositiveInfinity;

        if (rows <= 0 || cols <= 0 || cols > MaxSupportedDimension || cols > rows)
        {
            return false;
        }

        long xSizeLong = (long)rows * cols;
        if (xSizeLong > int.MaxValue)
        {
            return false;
        }

        int xSize = (int)xSizeLong;
        if (designX.Length < xSize || y.Length < rows || coefficients.Length < cols)
        {
            return false;
        }

        double[] rPool = ArrayPool<double>.Shared.Rent(xSize);
        double[] qtYPool = ArrayPool<double>.Shared.Rent(rows);
        double[] vPool = ArrayPool<double>.Shared.Rent(rows);
        double[] rSquarePool = ArrayPool<double>.Shared.Rent(cols * cols);
        try
        {
            Span<double> r = rPool.AsSpan(0, xSize);
            Span<double> qtY = qtYPool.AsSpan(0, rows);
            Span<double> v = vPool.AsSpan(0, rows);
            Span<double> rSquare = rSquarePool.AsSpan(0, cols * cols);

            designX.Slice(0, xSize).CopyTo(r);
            y.Slice(0, rows).CopyTo(qtY);

            for (int i = 0; i < rows; i++)
            {
                if (!double.IsFinite(qtY[i]))
                {
                    return false;
                }
            }

            for (int k = 0; k < cols; k++)
            {
                double normSq = 0.0;
                for (int i = k; i < rows; i++)
                {
                    double val = r[(i * cols) + k];
                    if (!double.IsFinite(val))
                    {
                        return false;
                    }

                    normSq += val * val;
                }

                double norm = Math.Sqrt(normSq);
                if (!double.IsFinite(norm) || norm <= 0.0)
                {
                    conditionNumber = double.PositiveInfinity;
                    return false;
                }

                double x0 = r[(k * cols) + k];
                double alpha = x0 >= 0.0 ? -norm : norm;
                double v0 = x0 - alpha;

                v[k] = 1.0;
                double vNormSq = 1.0;
                for (int i = k + 1; i < rows; i++)
                {
                    double vi = r[(i * cols) + k] / v0;
                    v[i] = vi;
                    vNormSq += vi * vi;
                }

                double beta = 2.0 / vNormSq;
                r[(k * cols) + k] = alpha;
                for (int i = k + 1; i < rows; i++)
                {
                    r[(i * cols) + k] = 0.0;
                }

                for (int j = k + 1; j < cols; j++)
                {
                    double dot = r[(k * cols) + j];
                    for (int i = k + 1; i < rows; i++)
                    {
                        dot += v[i] * r[(i * cols) + j];
                    }

                    double factor = beta * dot;
                    r[(k * cols) + j] -= factor;
                    for (int i = k + 1; i < rows; i++)
                    {
                        r[(i * cols) + j] -= factor * v[i];
                    }
                }

                double yDot = qtY[k];
                for (int i = k + 1; i < rows; i++)
                {
                    yDot += v[i] * qtY[i];
                }

                double yFactor = beta * yDot;
                qtY[k] -= yFactor;
                for (int i = k + 1; i < rows; i++)
                {
                    qtY[i] -= yFactor * v[i];
                }
            }

            // Copy upper-triangular cols x cols R for exact 2-norm condition number via one-sided Jacobi SVD.
            rSquare.Clear();
            for (int i = 0; i < cols; i++)
            {
                for (int j = i; j < cols; j++)
                {
                    rSquare[(i * cols) + j] = r[(i * cols) + j];
                }
            }

            conditionNumber = ComputeConditionNumberOneSidedJacobi(rSquare, cols);
            if (!double.IsFinite(conditionNumber))
            {
                return false;
            }

            // Back-substitution on R * beta = Q^T * y.
            for (int i = cols - 1; i >= 0; i--)
            {
                double diag = r[(i * cols) + i];
                if (!double.IsFinite(diag) || Math.Abs(diag) <= CholeskyPivotTolerance)
                {
                    return false;
                }

                double sum = qtY[i];
                for (int j = i + 1; j < cols; j++)
                {
                    sum -= r[(i * cols) + j] * coefficients[j];
                }

                double ci = sum / diag;
                if (!double.IsFinite(ci))
                {
                    return false;
                }

                coefficients[i] = ci;
            }

            return true;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(rPool);
            ArrayPool<double>.Shared.Return(qtYPool);
            ArrayPool<double>.Shared.Return(vPool);
            ArrayPool<double>.Shared.Return(rSquarePool);
        }
    }

    /// <summary>
    /// Normalizes <paramref name="vector"/> in-place so that <c>sum(|v_i|) == 1</c> and the element
    /// with the largest absolute value (smallest index on exact ties) is strictly positive.
    /// </summary>
    public static bool TryNormalizeL1SignPositive(Span<double> vector)
    {
        if (vector.IsEmpty)
        {
            return false;
        }

        double l1 = 0.0;
        for (int i = 0; i < vector.Length; i++)
        {
            double val = vector[i];
            if (!double.IsFinite(val))
            {
                return false;
            }

            l1 += Math.Abs(val);
        }

        if (!double.IsFinite(l1) || l1 <= 0.0)
        {
            return false;
        }

        int maxIdx = 0;
        double maxAbs = -1.0;
        for (int i = 0; i < vector.Length; i++)
        {
            double scaled = vector[i] / l1;
            vector[i] = scaled;
            double absVal = Math.Abs(scaled);
            if (absVal > maxAbs)
            {
                maxAbs = absVal;
                maxIdx = i;
            }
        }

        if (vector[maxIdx] < 0.0)
        {
            for (int i = 0; i < vector.Length; i++)
            {
                vector[i] = -vector[i];
            }
        }

        return true;
    }

    /// <summary>
    /// Normalizes <paramref name="vector"/> in-place so that <c>sum(|v_i|) == 1</c> while preserving
    /// the original sign of every non-zero element.
    /// </summary>
    public static bool TryNormalizeL1PreservingSign(Span<double> vector)
    {
        if (vector.IsEmpty)
        {
            return false;
        }

        double l1 = 0.0;
        for (int i = 0; i < vector.Length; i++)
        {
            double val = vector[i];
            if (!double.IsFinite(val))
            {
                return false;
            }

            l1 += Math.Abs(val);
        }

        if (!double.IsFinite(l1) || l1 <= 0.0)
        {
            return false;
        }

        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] /= l1;
        }

        return true;
    }

    /// <summary>
    /// Normalizes <paramref name="vector"/> in-place to unit Euclidean (L2) norm with the element
    /// of largest absolute value (smallest index on exact ties) strictly positive.
    /// </summary>
    public static bool TryNormalizeL2SignPositive(Span<double> vector)
    {
        if (vector.IsEmpty)
        {
            return false;
        }

        double sumSq = 0.0;
        for (int i = 0; i < vector.Length; i++)
        {
            double val = vector[i];
            if (!double.IsFinite(val))
            {
                return false;
            }

            sumSq += val * val;
        }

        double l2 = Math.Sqrt(sumSq);
        if (!double.IsFinite(l2) || l2 <= 0.0)
        {
            return false;
        }

        int maxIdx = 0;
        double maxAbs = -1.0;
        for (int i = 0; i < vector.Length; i++)
        {
            double scaled = vector[i] / l2;
            vector[i] = scaled;
            double absVal = Math.Abs(scaled);
            if (absVal > maxAbs)
            {
                maxAbs = absVal;
                maxIdx = i;
            }
        }

        if (vector[maxIdx] < 0.0)
        {
            for (int i = 0; i < vector.Length; i++)
            {
                vector[i] = -vector[i];
            }
        }

        return true;
    }

    /// <summary>
    /// Computes the 2-norm condition number <c>sigma_max / sigma_min</c> of a small square matrix
    /// <paramref name="mat"/> (<paramref name="n"/> x <paramref name="n"/>) in-place using one-sided Jacobi SVD.
    /// </summary>
    private static double ComputeConditionNumberOneSidedJacobi(Span<double> mat, int n)
    {
        if (n == 1)
        {
            double s = Math.Abs(mat[0]);
            return s > 0.0 && double.IsFinite(s) ? 1.0 : double.PositiveInfinity;
        }

        bool converged = false;
        for (int sweep = 0; sweep < OneSidedJacobiMaxSweeps; sweep++)
        {
            bool rotated = false;
            for (int p = 0; p < n - 1; p++)
            {
                for (int q = p + 1; q < n; q++)
                {
                    double alpha = 0.0;
                    double beta = 0.0;
                    double gamma = 0.0;
                    for (int i = 0; i < n; i++)
                    {
                        double rip = mat[(i * n) + p];
                        double riq = mat[(i * n) + q];
                        alpha += rip * rip;
                        beta += riq * riq;
                        gamma += rip * riq;
                    }

                    double denom = Math.Sqrt(alpha) * Math.Sqrt(beta);
                    if (!double.IsFinite(denom) || denom <= 0.0 || Math.Abs(gamma) <= OneSidedJacobiTolerance * denom)
                    {
                        continue;
                    }

                    rotated = true;
                    double zeta = (beta - alpha) / (2.0 * gamma);
                    double t = zeta >= 0.0
                        ? 1.0 / (zeta + double.Hypot(1.0, zeta))
                        : -1.0 / (-zeta + double.Hypot(1.0, zeta));
                    double c = 1.0 / double.Hypot(1.0, t);
                    double s = c * t;

                    for (int i = 0; i < n; i++)
                    {
                        double rip = mat[(i * n) + p];
                        double riq = mat[(i * n) + q];
                        mat[(i * n) + p] = (c * rip) - (s * riq);
                        mat[(i * n) + q] = (s * rip) + (c * riq);
                    }
                }
            }

            if (!rotated)
            {
                converged = true;
                break;
            }
        }

        if (!converged)
        {
            return double.PositiveInfinity;
        }

        double sMax = 0.0;
        double sMin = double.PositiveInfinity;
        for (int j = 0; j < n; j++)
        {
            double normSq = 0.0;
            for (int i = 0; i < n; i++)
            {
                double val = mat[(i * n) + j];
                normSq += val * val;
            }

            double sigma = Math.Sqrt(normSq);
            if (!double.IsFinite(sigma))
            {
                return double.PositiveInfinity;
            }

            if (sigma > sMax)
            {
                sMax = sigma;
            }

            if (sigma < sMin)
            {
                sMin = sigma;
            }
        }

        if (sMin <= 0.0 || !double.IsFinite(sMax))
        {
            return double.PositiveInfinity;
        }

        return sMax / sMin;
    }
}
