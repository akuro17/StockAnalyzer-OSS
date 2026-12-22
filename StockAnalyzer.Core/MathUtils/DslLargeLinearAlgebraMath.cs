using System;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Pooled large-matrix (<c>N &gt; 16</c>, up to <see cref="DslArrayArena.EffectiveMaxArrayLength"/>) linear algebra
/// and multivariate covariance/correlation kernels backed by <see cref="LargeBufferPool{T}"/>.
/// Matrices with dimensions <c>&lt;= </c><see cref="DslLinearAlgebraMath.MaxMatrixDim"/> delegate directly
/// to the zero-allocation <see cref="DslLinearAlgebraMath"/> fast path.
/// </summary>
public static partial class DslLargeLinearAlgebraMath
{
    internal static bool IsValidDim(int dim, int maxDim) => dim >= 1 && dim <= maxDim;

    internal static bool IsValidDims(int rows, int cols, int maxDim)
        => IsValidDim(rows, maxDim) && IsValidDim(cols, maxDim);

    internal static bool IsSmallDims(int rows, int cols)
        => rows <= DslLinearAlgebraMath.MaxMatrixDim && cols <= DslLinearAlgebraMath.MaxMatrixDim;

    // The same bound applies to preparation and to inner arithmetic loops. Polling
    // neither consumes a budget unit nor changes the order of the reduction.
    private const int MatrixCancellationInterval = 1024;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static void CheckMatrixCancellation(ref int work, ref DslExecutionBudget budget)
    {
        if (++work == MatrixCancellationInterval)
        {
            work = 0;
            budget.ThrowIfCancellationRequested();
        }
    }

    private static MathErrorCode ValidateFiniteWithCancellation(scoped ReadOnlySpan<double> source, ref DslExecutionBudget budget)
    {
        while (!source.IsEmpty)
        {
            budget.ThrowIfCancellationRequested();
            int count = Math.Min(MatrixCancellationInterval, source.Length);
            MathErrorCode error = DslLinearAlgebraMath.ValidateFinite(source.Slice(0, count));
            if (error != MathErrorCode.None)
            {
                return error;
            }

            source = source.Slice(count);
        }

        return MathErrorCode.None;
    }

    private static double ComputeInfinityNormWithCancellation(scoped ReadOnlySpan<double> matrix, int rows, int cols,
        ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int work = 0;
        double maxRowSum = 0.0;
        for (int i = 0; i < rows; i++)
        {
            CheckMatrixCancellation(ref work, ref budget);
            double rowSum = 0.0;
            int rowOffset = i * cols;
            for (int j = 0; j < cols; j++)
            {
                CheckMatrixCancellation(ref work, ref budget);
                rowSum += Math.Abs(matrix[rowOffset + j]);
            }

            if (rowSum > maxRowSum)
            {
                maxRowSum = rowSum;
            }
        }

        budget.ThrowIfCancellationRequested();
        return maxRowSum;
    }

    private static double ComputeFrobeniusNormWithCancellation(scoped ReadOnlySpan<double> matrix, int count,
        ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int work = 0;
        double maxAbs = 0.0;
        for (int i = 0; i < count; i++)
        {
            CheckMatrixCancellation(ref work, ref budget);
            double a = Math.Abs(matrix[i]);
            if (a > maxAbs)
            {
                maxAbs = a;
            }
        }

        if (maxAbs == 0.0)
        {
            return 0.0;
        }

        double sumSq = 0.0;
        double inv = 1.0 / maxAbs;
        for (int i = 0; i < count; i++)
        {
            CheckMatrixCancellation(ref work, ref budget);
            double scaled = matrix[i] * inv;
            sumSq += scaled * scaled;
        }

        budget.ThrowIfCancellationRequested();
        return maxAbs * Math.Sqrt(sumSq);
    }

    // ---- Matrix Transforms & Basic Operations ----

    public static MathErrorCode MatTranspose(
        scoped ReadOnlySpan<double> a,
        int rows,
        int cols,
        scoped Span<double> transposed,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (IsSmallDims(rows, cols))
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatTranspose(a, rows, cols, transposed);
        }

        long countLong = (long)rows * cols;
        if (!IsValidDims(rows, cols, maxDim) || countLong > int.MaxValue || a.Length < countLong || transposed.Length < countLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int count = (int)countLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, count), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        if (!budget.TryConsumeOps(countLong))
        {
            return MathErrorCode.BudgetExceeded;
        }

        double[] rented = LargeBufferPool<double>.Rent(count);
        try
        {
            Span<double> work = rented.AsSpan(0, count);
            for (int i = 0; i < rows; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowOff = i * cols;
                for (int j = 0; j < cols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    work[j * rows + i] = a[rowOff + j];
                }
            }

            budget.ThrowIfCancellationRequested();
            work.CopyTo(transposed);
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    public static MathErrorCode MatMul(
        scoped ReadOnlySpan<double> a,
        int rowsA,
        int colsA,
        scoped ReadOnlySpan<double> b,
        int rowsB,
        int colsB,
        scoped Span<double> c,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (IsSmallDims(rowsA, colsA) && IsSmallDims(rowsB, colsB))
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatMul(a, rowsA, colsA, b, rowsB, colsB, c, ref budget);
        }

        long countALong = (long)rowsA * colsA;
        long countBLong = (long)rowsB * colsB;
        long countCLong = (long)rowsA * colsB;
        if (!IsValidDims(rowsA, colsA, maxDim) ||
            !IsValidDims(rowsB, colsB, maxDim) ||
            colsA != rowsB ||
            countALong > int.MaxValue ||
            countBLong > int.MaxValue ||
            countCLong > int.MaxValue ||
            a.Length < countALong ||
            b.Length < countBLong ||
            c.Length < countCLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int countA = (int)countALong;
        int countB = (int)countBLong;
        int countC = (int)countCLong;
        MathErrorCode errA = ValidateFiniteWithCancellation(a.Slice(0, countA), ref budget);
        if (errA != MathErrorCode.None)
        {
            return errA;
        }

        MathErrorCode errB = ValidateFiniteWithCancellation(b.Slice(0, countB), ref budget);
        if (errB != MathErrorCode.None)
        {
            return errB;
        }

        long opCount = (long)rowsA * colsA * colsB;
        if (!budget.TryConsumeOps(opCount))
        {
            return MathErrorCode.BudgetExceeded;
        }

        double[] rented = LargeBufferPool<double>.Rent(countC);
        try
        {
            Span<double> work = rented.AsSpan(0, countC);
            budget.ThrowIfCancellationRequested();
            work.Clear();

            // i-k-j loop order keeps both B and C accesses contiguous in memory for large matrices.
            for (int i = 0; i < rowsA; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowOffsetA = i * colsA;
                int rowOffsetC = i * colsB;
                for (int k = 0; k < colsA; k++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double aik = a[rowOffsetA + k];
                    int rowOffsetB = k * colsB;
                    for (int j = 0; j < colsB; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        work[rowOffsetC + j] += aik * b[rowOffsetB + j];
                    }
                }

                for (int j = 0; j < colsB; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double val = work[rowOffsetC + j];
                    if (!double.IsFinite(val))
                    {
                        return MathErrorCode.ArithmeticOverflow;
                    }

                    if (val == 0.0)
                    {
                        work[rowOffsetC + j] = 0.0;
                    }
                }
            }

            budget.ThrowIfCancellationRequested();
            work.CopyTo(c);
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    // ---- LU, Determinant, Inverse, Solve & Least Squares ----

    public static MathResult<double> MatDet(
        scoped ReadOnlySpan<double> a,
        int n,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (n <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatDet(a, n, ref budget);
        }

        long nnLong = (long)n * n;
        if (!IsValidDim(n, maxDim) || nnLong > int.MaxValue || a.Length < nnLong)
        {
            return MathResult<double>.Fail(MathErrorCode.DimensionMismatch);
        }

        int nn = (int)nnLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, nn), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return MathResult<double>.Fail(finiteErr);
        }

        if (!budget.TryConsumeOps(Math.Max(1L, ((long)n * n * n) / 3L)))
        {
            return MathResult<double>.Fail(MathErrorCode.BudgetExceeded);
        }

        double normInf = ComputeInfinityNormWithCancellation(a, n, n, ref budget);
        if (normInf == 0.0)
        {
            budget.ThrowIfCancellationRequested();
            return MathResult<double>.Ok(0.0);
        }

        double[] rented = LargeBufferPool<double>.Rent(nn + n);
        try
        {
            Span<double> work = rented.AsSpan(0, nn);
            Span<double> rowNorms = rented.AsSpan(nn, n);
            budget.ThrowIfCancellationRequested();
            a.Slice(0, nn).CopyTo(work);

            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double rowMax = 0.0;
                int rowBase = i * n;
                for (int j = 0; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double abs = Math.Abs(work[rowBase + j]);
                    if (abs > rowMax)
                    {
                        rowMax = abs;
                    }
                }

                rowNorms[i] = rowMax;
            }

            double det = 1.0;
            for (int k = 0; k < n; k++)
            {
                if (!budget.TryConsume(1))
                {
                    return MathResult<double>.Fail(MathErrorCode.BudgetExceeded);
                }

                int pivotRow = k;
                double maxAbs = Math.Abs(work[k * n + k]);
                for (int i = k + 1; i < n; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double cand = Math.Abs(work[i * n + k]);
                    if (cand > maxAbs)
                    {
                        maxAbs = cand;
                        pivotRow = i;
                    }
                }

                if (maxAbs == 0.0 || maxAbs < DslLinearAlgebraMath.PivotTolerance * rowNorms[pivotRow])
                {
                    budget.ThrowIfCancellationRequested();
                    return MathResult<double>.Ok(0.0);
                }

                if (pivotRow != k)
                {
                    SwapRows(work, n, k, pivotRow, ref budget);
                    (rowNorms[k], rowNorms[pivotRow]) = (rowNorms[pivotRow], rowNorms[k]);
                    det = -det;
                }

                double pivot = work[k * n + k];
                det *= pivot;
                if (!double.IsFinite(det))
                {
                    return MathResult<double>.Fail(MathErrorCode.ArithmeticOverflow);
                }

                int rowK = k * n;
                for (int i = k + 1; i < n; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    int rowI = i * n;
                    double factor = work[rowI + k] / pivot;
                    for (int j = k + 1; j < n; j++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        work[rowI + j] -= factor * work[rowK + j];
                    }
                }
            }

            budget.ThrowIfCancellationRequested();
            return double.IsFinite(det)
                ? MathResult<double>.Ok(det == 0.0 ? 0.0 : det)
                : MathResult<double>.Fail(MathErrorCode.ArithmeticOverflow);
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    public static MathErrorCode MatLu(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> l,
        scoped Span<double> u,
        scoped Span<int> perm,
        out int parity,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (n <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatLu(a, n, l, u, perm, out parity, ref budget);
        }

        parity = 1;
        long nnLong = (long)n * n;
        if (!IsValidDim(n, maxDim) || nnLong > int.MaxValue || a.Length < nnLong || l.Length < nnLong || u.Length < nnLong || perm.Length < n)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = (int)nnLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, nn), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        double[] rented = LargeBufferPool<double>.Rent(nn);
        try
        {
            Span<double> lu = rented.AsSpan(0, nn);
            MathErrorCode err = FactorLuLarge(a, n, lu, perm, out parity, ref budget);
            if (err != MathErrorCode.None)
            {
                return err;
            }

            budget.ThrowIfCancellationRequested();
            l.Slice(0, nn).Clear();
            budget.ThrowIfCancellationRequested();
            u.Slice(0, nn).Clear();
            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowOff = i * n;
                l[rowOff + i] = 1.0;
                for (int j = 0; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double val = lu[rowOff + j];
                    if (i > j)
                    {
                        l[rowOff + j] = val;
                    }
                    else
                    {
                        u[rowOff + j] = val;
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

    public static MathErrorCode MatSolve(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped ReadOnlySpan<double> b,
        scoped Span<double> x,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        if (n <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatSolve(a, n, b, x, ref budget);
        }

        long nnLong = (long)n * n;
        if (!IsValidDim(n, maxDim) || nnLong > int.MaxValue || a.Length < nnLong || b.Length < n || x.Length < n)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = (int)nnLong;
        MathErrorCode errA = ValidateFiniteWithCancellation(a.Slice(0, nn), ref budget);
        if (errA != MathErrorCode.None)
        {
            return errA;
        }

        MathErrorCode errB = ValidateFiniteWithCancellation(b.Slice(0, n), ref budget);
        if (errB != MathErrorCode.None)
        {
            return errB;
        }

        double[] rentedD = LargeBufferPool<double>.Rent(nn + 2 * n);
        int[] rentedI = LargeBufferPool<int>.Rent(n);
        try
        {
            Span<double> lu = rentedD.AsSpan(0, nn);
            Span<double> sol = rentedD.AsSpan(nn, n);
            Span<double> yScratch = rentedD.AsSpan(nn + n, n);
            Span<int> perm = rentedI.AsSpan(0, n);

            MathErrorCode luErr = FactorLuLarge(a, n, lu, perm, out _, ref budget);
            if (luErr != MathErrorCode.None)
            {
                return luErr;
            }

            MathErrorCode solveErr = SolveLuFactoredLarge(lu, n, perm, b, sol, yScratch, ref budget);
            if (solveErr != MathErrorCode.None)
            {
                return solveErr;
            }

            budget.ThrowIfCancellationRequested();
            sol.CopyTo(x);
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rentedD);
            LargeBufferPool<int>.Return(rentedI);
        }
    }

    public static MathErrorCode MatInv(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> inverse,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (n <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatInv(a, n, inverse, ref budget);
        }

        long nnLong = (long)n * n;
        if (!IsValidDim(n, maxDim) || nnLong > int.MaxValue || a.Length < nnLong || inverse.Length < nnLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = (int)nnLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, nn), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        long totalBufferLong = nnLong * 2L + (long)n * 3L;
        if (totalBufferLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rentedD = LargeBufferPool<double>.Rent((int)totalBufferLong);
        int[] rentedI = LargeBufferPool<int>.Rent(n);
        try
        {
            Span<double> lu = rentedD.AsSpan(0, nn);
            Span<double> workInv = rentedD.AsSpan(nn, nn);
            Span<double> rhs = rentedD.AsSpan(nn * 2, n);
            Span<double> col = rentedD.AsSpan(nn * 2 + n, n);
            Span<double> yScratch = rentedD.AsSpan(nn * 2 + 2 * n, n);
            Span<int> perm = rentedI.AsSpan(0, n);

            MathErrorCode luErr = FactorLuLarge(a, n, lu, perm, out _, ref budget);
            if (luErr != MathErrorCode.None)
            {
                return luErr;
            }

            if (!budget.TryConsumeOps((long)n * n * n))
            {
                return MathErrorCode.BudgetExceeded;
            }

            for (int j = 0; j < n; j++)
            {
                if (!budget.TryConsume(1))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                budget.ThrowIfCancellationRequested();
                rhs.Clear();
                rhs[j] = 1.0;
                MathErrorCode solveErr = SolveLuFactoredLarge(lu, n, perm, rhs, col, yScratch, ref budget);
                if (solveErr != MathErrorCode.None)
                {
                    return solveErr;
                }

                for (int i = 0; i < n; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    workInv[i * n + j] = col[i];
                }
            }

            budget.ThrowIfCancellationRequested();
            workInv.CopyTo(inverse);
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rentedD);
            LargeBufferPool<int>.Return(rentedI);
        }
    }

    public static MathErrorCode MatLstSq(
        scoped ReadOnlySpan<double> a,
        int rows,
        int cols,
        scoped ReadOnlySpan<double> b,
        scoped Span<double> x,
        out double residualSumOfSquares,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (IsSmallDims(rows, cols))
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatLstSq(a, rows, cols, b, x, out residualSumOfSquares, ref budget);
        }

        residualSumOfSquares = double.NaN;
        long countLong = (long)rows * cols;
        long neededLong = countLong + rows + cols;
        if (!IsValidDims(rows, cols, maxDim) ||
            rows < cols ||
            neededLong > int.MaxValue ||
            a.Length < countLong ||
            b.Length < rows ||
            x.Length < cols)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int count = (int)countLong;
        MathErrorCode errA = ValidateFiniteWithCancellation(a.Slice(0, count), ref budget);
        if (errA != MathErrorCode.None)
        {
            return errA;
        }

        MathErrorCode errB = ValidateFiniteWithCancellation(b.Slice(0, rows), ref budget);
        if (errB != MathErrorCode.None)
        {
            return errB;
        }

        if (!budget.TryConsumeOps(Math.Max(1L, (long)rows * cols * cols)))
        {
            return MathErrorCode.BudgetExceeded;
        }

        double[] rented = LargeBufferPool<double>.Rent((int)neededLong);
        try
        {
            Span<double> qrWork = rented.AsSpan(0, count);
            Span<double> rhsWork = rented.AsSpan(count, rows);
            Span<double> sol = rented.AsSpan(count + rows, cols);
            budget.ThrowIfCancellationRequested();
            a.Slice(0, count).CopyTo(qrWork);
            budget.ThrowIfCancellationRequested();
            b.Slice(0, rows).CopyTo(rhsWork);

            budget.ThrowIfCancellationRequested();
            if (!SmallMatrixMath.TryHouseholderQr(qrWork, rows, cols, rhsWork, out residualSumOfSquares, ref budget))
            {
                return MathErrorCode.SingularMatrix;
            }

            budget.ThrowIfCancellationRequested();
            SmallMatrixMath.SolveUpperTriangular(qrWork, cols, rhsWork, sol, ref budget);
            for (int j = 0; j < cols; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                if (!double.IsFinite(sol[j]))
                {
                    return MathErrorCode.ArithmeticOverflow;
                }
            }

            if (!double.IsFinite(residualSumOfSquares))
            {
                return MathErrorCode.ArithmeticOverflow;
            }

            budget.ThrowIfCancellationRequested();
            sol.CopyTo(x);
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    // ---- Condition Number, Validation & Higham Nearest Correlation ----

    public static MathResult<double> MatRCond(
        scoped ReadOnlySpan<double> a,
        int rows,
        int cols,
        ref DslExecutionBudget budget,
        int normKind = 2,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        if (IsSmallDims(rows, cols))
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatRCond(a, rows, cols, ref budget, normKind);
        }

        long countLong = (long)rows * cols;
        if (!IsValidDims(rows, cols, maxDim) || countLong > int.MaxValue || a.Length < countLong)
        {
            return MathResult<double>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (normKind is not (1 or 2 or 3))
        {
            return MathResult<double>.Fail(MathErrorCode.DomainError);
        }

        if (normKind != 2 && rows != cols)
        {
            return MathResult<double>.Fail(MathErrorCode.DimensionMismatch);
        }

        int count = (int)countLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(a.Slice(0, count), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return MathResult<double>.Fail(finiteErr);
        }

        if (normKind == 2)
        {
            int k = Math.Min(rows, cols);
            long svdBufLong = ((long)rows * k) + k + ((long)k * cols);
            if (svdBufLong > int.MaxValue)
            {
                return MathResult<double>.Fail(MathErrorCode.DimensionMismatch);
            }

            double[] rentedSvd = LargeBufferPool<double>.Rent((int)svdBufLong);
            try
            {
                Span<double> u = rentedSvd.AsSpan(0, rows * k);
                Span<double> s = rentedSvd.AsSpan(rows * k, k);
                Span<double> vt = rentedSvd.AsSpan(rows * k + k, k * cols);
                MathErrorCode svdErr = MatSvd(a, rows, cols, u, s, vt, ref budget, maxDim);
                if (svdErr != MathErrorCode.None)
                {
                    return MathResult<double>.Fail(svdErr);
                }

                double sMax = s[0];
                double sMin = s[k - 1];
                if (sMax == 0.0 || !(sMin > 0.0))
                {
                    budget.ThrowIfCancellationRequested();
                    return MathResult<double>.Ok(0.0);
                }

                double rcond = sMin / sMax;
                budget.ThrowIfCancellationRequested();
                return double.IsFinite(rcond)
                    ? MathResult<double>.Ok(Math.Clamp(rcond, 0.0, 1.0))
                    : MathResult<double>.Ok(0.0);
            }
            finally
            {
                LargeBufferPool<double>.Return(rentedSvd);
            }
        }

        double normA = normKind == 1
            ? ComputeOneNorm(a, rows, cols, ref budget)
            : ComputeInfinityNormWithCancellation(a, rows, cols, ref budget);
        if (normA == 0.0)
        {
            budget.ThrowIfCancellationRequested();
            return MathResult<double>.Ok(0.0);
        }

        double[] rentedInv = LargeBufferPool<double>.Rent(count);
        try
        {
            Span<double> inv = rentedInv.AsSpan(0, count);
            MathErrorCode invErr = MatInv(a, rows, inv, ref budget, maxDim);
            if (invErr == MathErrorCode.SingularMatrix || invErr == MathErrorCode.ArithmeticOverflow)
            {
                budget.ThrowIfCancellationRequested();
                return MathResult<double>.Ok(0.0);
            }

            if (invErr != MathErrorCode.None)
            {
                return MathResult<double>.Fail(invErr);
            }

            double normInv = normKind == 1
                ? ComputeOneNorm(inv, rows, cols, ref budget)
                : ComputeInfinityNormWithCancellation(inv, rows, cols, ref budget);
            if (!double.IsFinite(normInv) || normInv <= 0.0)
            {
                budget.ThrowIfCancellationRequested();
                return MathResult<double>.Ok(0.0);
            }

            double cond = normA * normInv;
            if (!double.IsFinite(cond))
            {
                budget.ThrowIfCancellationRequested();
                return MathResult<double>.Ok(0.0);
            }

            double rcondP = 1.0 / cond;
            budget.ThrowIfCancellationRequested();
            return MathResult<double>.Ok(Math.Clamp(rcondP, 0.0, 1.0));
        }
        finally
        {
            LargeBufferPool<double>.Return(rentedInv);
        }
    }

    public static MathResult<double> MatCond(
        scoped ReadOnlySpan<double> a,
        int rows,
        int cols,
        ref DslExecutionBudget budget,
        int normKind = 2,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        if (IsSmallDims(rows, cols))
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatCond(a, rows, cols, ref budget, normKind);
        }

        MathResult<double> rcondRes = MatRCond(a, rows, cols, ref budget, normKind, maxDim);
        if (!rcondRes.IsOk)
        {
            return rcondRes;
        }

        if (rcondRes.Value <= DslLinearAlgebraMath.RCondThreshold)
        {
            return MathResult<double>.Fail(MathErrorCode.SingularMatrix);
        }

        double cond = 1.0 / rcondRes.Value;
        budget.ThrowIfCancellationRequested();
        return double.IsFinite(cond)
            ? MathResult<double>.Ok(cond)
            : MathResult<double>.Fail(MathErrorCode.SingularMatrix);
    }

    public static MathErrorCode MatValidateCorr(
        scoped ReadOnlySpan<double> r,
        int rows,
        int cols,
        double tol,
        out MatrixValidationFlags flags,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (rows <= DslLinearAlgebraMath.MaxMatrixDim && cols <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatValidateCorr(r, rows, cols, tol, out flags, ref budget);
        }

        flags = MatrixValidationFlags.Valid;
        if (!double.IsFinite(tol) || tol < DslLinearAlgebraMath.MinMatrixTolerance || tol > DslLinearAlgebraMath.MaxMatrixTolerance)
        {
            return MathErrorCode.DomainError;
        }

        if (rows != cols)
        {
            flags |= MatrixValidationFlags.NotSquare;
        }

        if (rows < 2 || cols < 2 || rows > maxDim || cols > maxDim)
        {
            flags |= MatrixValidationFlags.DimensionOver;
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }

        long countLong = (long)rows * cols;
        if (countLong > int.MaxValue || r.Length < countLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int count = (int)countLong;
        if (ValidateFiniteWithCancellation(r.Slice(0, count), ref budget) != MathErrorCode.None)
        {
            flags |= MatrixValidationFlags.NonFinite;
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }

        if (rows != cols)
        {
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }

        int n = rows;
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            if (Math.Abs(r[i * n + i] - 1.0) > tol)
            {
                flags |= MatrixValidationFlags.InvalidDiag;
            }

            for (int j = 0; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double val = r[i * n + j];
                if (Math.Abs(val) > 1.0 + tol)
                {
                    flags |= MatrixValidationFlags.OutOfRange;
                }

                if (j > i && Math.Abs(val - r[j * n + i]) > tol)
                {
                    flags |= MatrixValidationFlags.Asymmetric;
                }
            }
        }

        long bufLong = (countLong * 2L) + n;
        if (bufLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rented = LargeBufferPool<double>.Rent((int)bufLong);
        try
        {
            Span<double> sym = rented.AsSpan(0, count);
            Span<double> evecs = rented.AsSpan(count, count);
            Span<double> evals = rented.AsSpan(count * 2, n);
            Symmetrize(r, n, sym, ref budget);

            MathErrorCode eigErr = MatEigenSym(sym, n, evals, evecs, ref budget, maxDim);
            if (eigErr != MathErrorCode.None)
            {
                return eigErr;
            }

            double maxEval = evals[0];
            double minEval = evals[n - 1];
            if (minEval < -tol)
            {
                flags |= MatrixValidationFlags.NotPsd | MatrixValidationFlags.NotPd;
            }
            else if (minEval <= DslLinearAlgebraMath.RCondThreshold * Math.Max(1.0, maxEval))
            {
                flags |= MatrixValidationFlags.NotPd | MatrixValidationFlags.IllConditioned;
            }

            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    public static MathResult<bool> MatIsCorr(
        scoped ReadOnlySpan<double> r,
        int rows,
        int cols,
        double tol,
        ref DslExecutionBudget budget,
        bool requirePd = false,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        MathErrorCode err = MatValidateCorr(r, rows, cols, tol, out MatrixValidationFlags flags, ref budget, maxDim);
        if (err != MathErrorCode.None)
        {
            return MathResult<bool>.Fail(err);
        }

        bool valid = requirePd
            ? flags == MatrixValidationFlags.Valid
            : (flags & ~(MatrixValidationFlags.NotPd | MatrixValidationFlags.IllConditioned)) == MatrixValidationFlags.Valid;
        budget.ThrowIfCancellationRequested();
        return MathResult<bool>.Ok(valid);
    }

    public static MathErrorCode MatNearestCorr(
        scoped ReadOnlySpan<double> r,
        int n,
        scoped Span<double> rPsd,
        ref DslExecutionBudget budget,
        double tol = DslLinearAlgebraMath.DefaultMatrixTolerance,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim,
        int maxIterations = DslLinearAlgebraMath.MaxNearestCorrIterations)
    {
        int workSinceCancellationCheck = 0;
        if (n <= DslLinearAlgebraMath.MaxMatrixDim && maxIterations == DslLinearAlgebraMath.MaxNearestCorrIterations)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatNearestCorr(r, n, rPsd, ref budget, tol);
        }

        long nnLong = (long)n * n;
        if (n < 2 || n > maxDim || nnLong > int.MaxValue || r.Length < nnLong || rPsd.Length < nnLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!double.IsFinite(tol) || tol < DslLinearAlgebraMath.MinMatrixTolerance || tol > DslLinearAlgebraMath.MaxMatrixTolerance)
        {
            return MathErrorCode.DomainError;
        }

        int nn = (int)nnLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(r.Slice(0, nn), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        if (!budget.TryConsumeOps(Math.Max(1L, (long)n * n * n)))
        {
            return MathErrorCode.BudgetExceeded;
        }

        long bufLong = (nnLong * 7L) + (n * 2L);
        if (bufLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rented = LargeBufferPool<double>.Rent((int)bufLong);
        try
        {
            Span<double> y = rented.AsSpan(0, nn);
            Span<double> ds = rented.AsSpan(nn, nn);
            Span<double> rk = rented.AsSpan(nn * 2, nn);
            Span<double> x = rented.AsSpan(nn * 3, nn);
            Span<double> yNext = rented.AsSpan(nn * 4, nn);
            Span<double> diff = rented.AsSpan(nn * 5, nn);
            Span<double> evecs = rented.AsSpan(nn * 6, nn);
            Span<double> evals = rented.AsSpan(nn * 7, n);
            Span<double> invSqrt = rented.AsSpan(nn * 7 + n, n);

            Symmetrize(r, n, y, ref budget);
            budget.ThrowIfCancellationRequested();
            ds.Clear();

            for (int iter = 0; iter < maxIterations; iter++)
            {
                if (!budget.TryConsume(1))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                for (int i = 0; i < nn; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    rk[i] = y[i] - ds[i];
                }

                MathErrorCode eigErr = MatEigenSym(rk, n, evals, evecs, ref budget, maxDim);
                if (eigErr != MathErrorCode.None)
                {
                    return eigErr;
                }

                ReconstructPsd(evecs, evals, n, x, ref budget);
                for (int i = 0; i < nn; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    ds[i] = x[i] - rk[i];
                }

                ProjectUnitDiagonalSym(x, n, yNext, ref budget);

                double normY = Math.Max(1.0, ComputeInfinityNormWithCancellation(yNext, n, n, ref budget));
                for (int i = 0; i < nn; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    diff[i] = yNext[i] - y[i];
                }

                double deltaY = ComputeInfinityNormWithCancellation(diff, n, n, ref budget) / normY;
                for (int i = 0; i < nn; i++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    diff[i] = x[i] - yNext[i];
                }

                double gap = ComputeInfinityNormWithCancellation(diff, n, n, ref budget) / normY;
                budget.ThrowIfCancellationRequested();
                yNext.CopyTo(y);

                if (Math.Max(deltaY, gap) <= tol)
                {
                    NormalizeToCorrelation(x, n, rPsd, invSqrt, ref budget);
                    budget.ThrowIfCancellationRequested();
                    return MathErrorCode.None;
                }
            }

            return MathErrorCode.ConvergenceFailure;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    public static MathErrorCode MatValidateCov(
        scoped ReadOnlySpan<double> s,
        int rows,
        int cols,
        bool requirePd,
        double tol,
        out MatrixValidationFlags flags,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (rows <= DslLinearAlgebraMath.MaxMatrixDim && cols <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatValidateCov(s, rows, cols, requirePd, tol, out flags, ref budget);
        }

        flags = MatrixValidationFlags.Valid;
        if (!double.IsFinite(tol) || tol < DslLinearAlgebraMath.MinMatrixTolerance || tol > DslLinearAlgebraMath.MaxMatrixTolerance)
        {
            return MathErrorCode.DomainError;
        }

        if (rows != cols)
        {
            flags |= MatrixValidationFlags.NotSquare;
        }

        if (rows < 1 || cols < 1 || rows > maxDim || cols > maxDim)
        {
            flags |= MatrixValidationFlags.DimensionOver;
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }

        long countLong = (long)rows * cols;
        if (countLong > int.MaxValue || s.Length < countLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int count = (int)countLong;
        if (ValidateFiniteWithCancellation(s.Slice(0, count), ref budget) != MathErrorCode.None)
        {
            flags |= MatrixValidationFlags.NonFinite;
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }

        if (rows != cols)
        {
            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }

        int n = rows;
        double normInf = ComputeInfinityNormWithCancellation(s, n, n, ref budget);
        if (normInf == 0.0)
        {
            flags |= MatrixValidationFlags.NotPd | MatrixValidationFlags.IllConditioned;
            if (requirePd)
            {
                flags |= MatrixValidationFlags.InvalidDiag;
            }

            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }

        double scale = normInf;
        double symTol = tol * scale;

        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            double sii = s[i * n + i];
            if (sii < 0.0 || (requirePd && sii <= DslLinearAlgebraMath.PivotTolerance * scale))
            {
                flags |= MatrixValidationFlags.InvalidDiag;
            }

            for (int j = i + 1; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double sij = s[i * n + j];
                double sji = s[j * n + i];
                if (Math.Abs(sij - sji) > symTol)
                {
                    flags |= MatrixValidationFlags.Asymmetric;
                }

                double sjj = s[j * n + j];
                if (sii >= 0.0 && sjj >= 0.0)
                {
                    double symVal = 0.5 * (sij + sji);
                    double rhs = (1.0 + tol) * sii * sjj;
                    if (symVal * symVal > rhs + (tol * tol * scale * scale * DslLinearAlgebraMath.PivotTolerance))
                    {
                        flags |= MatrixValidationFlags.OutOfRange;
                    }
                }
            }
        }

        long bufLong = (countLong * 3L) + n;
        if (bufLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rented = LargeBufferPool<double>.Rent((int)bufLong);
        try
        {
            Span<double> sym = rented.AsSpan(0, count);
            Span<double> evecs = rented.AsSpan(count, count);
            Span<double> cholWork = rented.AsSpan(count * 2, count);
            Span<double> evals = rented.AsSpan(count * 3, n);
            Symmetrize(s, n, sym, ref budget);

            MathErrorCode eigErr = MatEigenSym(sym, n, evals, evecs, ref budget, maxDim);
            if (eigErr != MathErrorCode.None)
            {
                return eigErr;
            }

            double maxEval = evals[0];
            double minEval = evals[n - 1];
            if (minEval < -tol * scale)
            {
                flags |= MatrixValidationFlags.NotPsd | MatrixValidationFlags.NotPd;
            }

            if (!CheckCholeskyDiagonal(sym, n, DslLinearAlgebraMath.PivotTolerance * Math.Sqrt(normInf), cholWork, ref budget))
            {
                flags |= MatrixValidationFlags.NotPd;
            }

            if (maxEval <= 0.0 || minEval < DslLinearAlgebraMath.RCondThreshold * maxEval)
            {
                flags |= MatrixValidationFlags.IllConditioned;
            }

            budget.ThrowIfCancellationRequested();
            return MathErrorCode.None;
        }
        finally
        {
            LargeBufferPool<double>.Return(rented);
        }
    }

    public static MathErrorCode MatCovToCorr(
        scoped ReadOnlySpan<double> s,
        int n,
        scoped Span<double> rOut,
        ref DslExecutionBudget budget,
        int maxDim = DslLinearAlgebraMath.MaxMatrixDim)
    {
        int workSinceCancellationCheck = 0;
        if (n <= DslLinearAlgebraMath.MaxMatrixDim)
        {
            budget.ThrowIfCancellationRequested();
            return DslLinearAlgebraMath.MatCovToCorr(s, n, rOut);
        }

        long nnLong = (long)n * n;
        if (!IsValidDim(n, maxDim) || nnLong > int.MaxValue || s.Length < nnLong || rOut.Length < nnLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = (int)nnLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(s.Slice(0, nn), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        if (!budget.TryConsumeOps(nnLong))
        {
            return MathErrorCode.BudgetExceeded;
        }

        double normInf = ComputeInfinityNormWithCancellation(s, n, n, ref budget);
        if (normInf == 0.0)
        {
            return MathErrorCode.DivisionByZero;
        }

        double symTol = DslLinearAlgebraMath.DefaultMatrixTolerance * normInf;
        double diagMin = Math.Max(1e-300, (DslLinearAlgebraMath.PivotTolerance * DslLinearAlgebraMath.PivotTolerance) * normInf);
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            if (s[i * n + i] <= diagMin)
            {
                return MathErrorCode.DivisionByZero;
            }

            for (int j = i + 1; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                if (Math.Abs(s[i * n + j] - s[j * n + i]) > symTol)
                {
                    return MathErrorCode.DomainError;
                }
            }
        }

        double[] rented = LargeBufferPool<double>.Rent(n);
        try
        {
            Span<double> invStd = rented.AsSpan(0, n);
            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                invStd[i] = 1.0 / Math.Sqrt(s[i * n + i]);
            }

            for (int i = 0; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                rOut[i * n + i] = 1.0;
                for (int j = i + 1; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double symCov = 0.5 * (s[i * n + j] + s[j * n + i]);
                    double corr = Math.Clamp(symCov * invStd[i] * invStd[j], -1.0, 1.0);
                    if (corr == 0.0)
                    {
                        corr = 0.0;
                    }

                    rOut[i * n + j] = corr;
                    rOut[j * n + i] = corr;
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

    // ---- Column-Wise Sample Covariance & Pearson Correlation (T x K -> K x K) ----

    /// <summary>
    /// Computes the <c>cols x cols</c> column-wise sample (<paramref name="ddof"/> = 1) or population
    /// (<paramref name="ddof"/> = 0) covariance matrix of row-major <paramref name="x"/> (<c>rows x cols</c>).
    /// Pre-consumes <c>rows * cols * (cols + 1) / 2</c> operations via <see cref="DslExecutionBudget.TryConsumeOps"/>
    /// before renting pooled scratch buffers.
    /// </summary>
    public static MathErrorCode MatCovCols(
        scoped ReadOnlySpan<double> x,
        int rows,
        int cols,
        int ddof,
        scoped Span<double> covOut,
        ref DslExecutionBudget budget,
        bool chargeBudget = true)
    {
        int workSinceCancellationCheck = 0;
        if (ddof is not (0 or 1) || rows <= ddof)
        {
            return MathErrorCode.DomainError;
        }

        long inLenLong = (long)rows * cols;
        long outLenLong = (long)cols * cols;
        if (rows < 1 || cols < 1 || inLenLong > int.MaxValue || outLenLong > int.MaxValue ||
            x.Length < inLenLong || covOut.Length < outLenLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int inLen = (int)inLenLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(x.Slice(0, inLen), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        long opCount = (long)rows * cols * (cols + 1) / 2L;
        if (chargeBudget && !budget.TryConsumeOps(opCount))
        {
            return MathErrorCode.BudgetExceeded;
        }

        long bufLong = cols + inLenLong + outLenLong;
        if (bufLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rented = LargeBufferPool<double>.Rent((int)bufLong);
        try
        {
            Span<double> means = rented.AsSpan(0, cols);
            Span<double> centered = rented.AsSpan(cols, inLen);
            Span<double> accum = rented.AsSpan(cols + inLen, (int)outLenLong);
            budget.ThrowIfCancellationRequested();
            means.Clear();
            budget.ThrowIfCancellationRequested();
            accum.Clear();

            for (int i = 0; i < rows; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowBase = i * cols;
                for (int j = 0; j < cols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    means[j] += x[rowBase + j];
                }
            }

            double invRows = 1.0 / rows;
            for (int j = 0; j < cols; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double mean = means[j] * invRows;
                if (!double.IsFinite(mean))
                {
                    return MathErrorCode.ArithmeticOverflow;
                }

                means[j] = mean;
            }

            for (int i = 0; i < rows; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowBase = i * cols;
                for (int j = 0; j < cols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    centered[rowBase + j] = x[rowBase + j] - means[j];
                }
            }

            for (int i = 0; i < rows; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowBase = i * cols;
                for (int j = 0; j < cols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double dj = centered[rowBase + j];
                    int outRow = j * cols;
                    for (int k = j; k < cols; k++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        accum[outRow + k] += dj * centered[rowBase + k];
                    }
                }
            }

            double invDenom = 1.0 / (rows - ddof);
            for (int j = 0; j < cols; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowJ = j * cols;
                for (int k = j; k < cols; k++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double val = accum[rowJ + k] * invDenom;
                    if (!double.IsFinite(val))
                    {
                        return MathErrorCode.ArithmeticOverflow;
                    }

                    if (val == 0.0)
                    {
                        val = 0.0;
                    }

                    covOut[rowJ + k] = val;
                    covOut[k * cols + j] = val;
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

    /// <summary>
    /// Computes the <c>cols x cols</c> column-wise Pearson correlation matrix of row-major <paramref name="x"/> (<c>rows x cols</c>).
    /// Diagonal entries are strictly <c>1.0</c>; off-diagonal entries are clamped to <c>[-1.0, 1.0]</c>;
    /// any flat column per <see cref="FlatWindowRule.Series"/> returns <see cref="MathErrorCode.DivisionByZero"/>.
    /// </summary>
    public static MathErrorCode MatCorrCols(
        scoped ReadOnlySpan<double> x,
        int rows,
        int cols,
        scoped Span<double> corrOut,
        ref DslExecutionBudget budget,
        bool chargeBudget = true)
    {
        int workSinceCancellationCheck = 0;
        if (rows < 2)
        {
            return MathErrorCode.DomainError;
        }

        long inLenLong = (long)rows * cols;
        long outLenLong = (long)cols * cols;
        if (cols < 1 || inLenLong > int.MaxValue || outLenLong > int.MaxValue ||
            x.Length < inLenLong || corrOut.Length < outLenLong)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int inLen = (int)inLenLong;
        MathErrorCode finiteErr = ValidateFiniteWithCancellation(x.Slice(0, inLen), ref budget);
        if (finiteErr != MathErrorCode.None)
        {
            return finiteErr;
        }

        long opCount = (long)rows * cols * (cols + 1) / 2L;
        if (chargeBudget && !budget.TryConsumeOps(opCount))
        {
            return MathErrorCode.BudgetExceeded;
        }

        long bufLong = (cols * 3L) + inLenLong + outLenLong;
        if (bufLong > int.MaxValue)
        {
            return MathErrorCode.DimensionMismatch;
        }

        double[] rented = LargeBufferPool<double>.Rent((int)bufLong);
        try
        {
            Span<double> means = rented.AsSpan(0, cols);
            Span<double> m2 = rented.AsSpan(cols, cols);
            Span<double> invSqrtM2 = rented.AsSpan(cols * 2, cols);
            Span<double> normalized = rented.AsSpan(cols * 3, inLen);
            Span<double> accum = rented.AsSpan(cols * 3 + inLen, (int)outLenLong);
            budget.ThrowIfCancellationRequested();
            means.Clear();
            budget.ThrowIfCancellationRequested();
            m2.Clear();
            budget.ThrowIfCancellationRequested();
            accum.Clear();

            for (int i = 0; i < rows; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowBase = i * cols;
                for (int j = 0; j < cols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    means[j] += x[rowBase + j];
                }
            }

            double invRows = 1.0 / rows;
            for (int j = 0; j < cols; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double mean = means[j] * invRows;
                if (!double.IsFinite(mean))
                {
                    return MathErrorCode.ArithmeticOverflow;
                }

                means[j] = mean;
            }

            for (int i = 0; i < rows; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowBase = i * cols;
                for (int j = 0; j < cols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double d = x[rowBase + j] - means[j];
                    normalized[rowBase + j] = d;
                    m2[j] += d * d;
                }
            }

            for (int j = 0; j < cols; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double colM2 = m2[j];
                if (!double.IsFinite(colM2))
                {
                    return MathErrorCode.ArithmeticOverflow;
                }

                double popDev = Math.Sqrt(colM2 * invRows);
                double flatThreshold = Math.Max(
                    ComparisonSeriesDefaults.FlatWindowDeviationEpsilon,
                    WindowMoments.SeriesRelativeFlatEpsilon * Math.Abs(means[j]));
                if (!double.IsFinite(popDev) || !(popDev >= flatThreshold))
                {
                    return MathErrorCode.DivisionByZero;
                }

                invSqrtM2[j] = 1.0 / Math.Sqrt(colM2);
            }

            for (int i = 0; i < rows; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowBase = i * cols;
                for (int j = 0; j < cols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    normalized[rowBase + j] *= invSqrtM2[j];
                }
            }

            for (int i = 0; i < rows; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowBase = i * cols;
                for (int j = 0; j < cols; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double zj = normalized[rowBase + j];
                    int outRow = j * cols;
                    for (int k = j + 1; k < cols; k++)
                    {
                        CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                        accum[outRow + k] += zj * normalized[rowBase + k];
                    }
                }
            }

            for (int j = 0; j < cols; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowJ = j * cols;
                corrOut[rowJ + j] = 1.0;
                for (int k = j + 1; k < cols; k++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double raw = accum[rowJ + k];
                    if (!double.IsFinite(raw))
                    {
                        return MathErrorCode.ArithmeticOverflow;
                    }

                    double r = Math.Clamp(raw, -1.0, 1.0);
                    if (r == 0.0)
                    {
                        r = 0.0;
                    }

                    corrOut[rowJ + k] = r;
                    corrOut[k * cols + j] = r;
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

    // ---- Shared Pooled LU & Diagnostics Helpers ----

    internal static MathErrorCode FactorLuLarge(
        scoped ReadOnlySpan<double> a,
        int n,
        scoped Span<double> lu,
        scoped Span<int> perm,
        out int parity,
        ref DslExecutionBudget budget)
    {
        int workSinceCancellationCheck = 0;
        parity = 1;
        int nn = n * n;
        if (!budget.TryConsumeOps(Math.Max(1L, ((long)n * n * n) / 3L)))
        {
            return MathErrorCode.BudgetExceeded;
        }

        double normInf = ComputeInfinityNormWithCancellation(a, n, n, ref budget);
        if (normInf == 0.0)
        {
            return MathErrorCode.SingularMatrix;
        }

        budget.ThrowIfCancellationRequested();
        a.Slice(0, nn).CopyTo(lu);
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            perm[i] = i;
        }

        double pivotLimit = DslLinearAlgebraMath.PivotTolerance * normInf;
        for (int k = 0; k < n; k++)
        {
            if (!budget.TryConsume(1))
            {
                return MathErrorCode.BudgetExceeded;
            }

            int pivotRow = k;
            double maxAbs = Math.Abs(lu[k * n + k]);
            for (int i = k + 1; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double cand = Math.Abs(lu[i * n + k]);
                if (cand > maxAbs)
                {
                    maxAbs = cand;
                    pivotRow = i;
                }
            }

            if (maxAbs < pivotLimit || maxAbs == 0.0)
            {
                return MathErrorCode.SingularMatrix;
            }

            if (pivotRow != k)
            {
                SwapRows(lu, n, k, pivotRow, ref budget);
                (perm[k], perm[pivotRow]) = (perm[pivotRow], perm[k]);
                parity = -parity;
            }

            int rowK = k * n;
            double pivot = lu[rowK + k];
            for (int i = k + 1; i < n; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowI = i * n;
                double factor = lu[rowI + k] / pivot;
                lu[rowI + k] = factor;
                for (int j = k + 1; j < n; j++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    lu[rowI + j] -= factor * lu[rowK + j];
                }
            }
        }

        budget.ThrowIfCancellationRequested();
        return MathErrorCode.None;
    }

    internal static MathErrorCode SolveLuFactoredLarge(
        scoped ReadOnlySpan<double> lu,
        int n,
        scoped ReadOnlySpan<int> perm,
        scoped ReadOnlySpan<double> b,
        scoped Span<double> x,
        scoped Span<double> yScratch, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            double sum = b[perm[i]];
            int rowOffset = i * n;
            for (int j = 0; j < i; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                sum -= lu[rowOffset + j] * yScratch[j];
            }

            yScratch[i] = sum;
        }

        for (int i = n - 1; i >= 0; i--)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            double sum = yScratch[i];
            int rowOffset = i * n;
            for (int j = i + 1; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                sum -= lu[rowOffset + j] * x[j];
            }

            double val = sum / lu[rowOffset + i];
            if (!double.IsFinite(val))
            {
                return MathErrorCode.ArithmeticOverflow;
            }

            x[i] = val == 0.0 ? 0.0 : val;
        }

        budget.ThrowIfCancellationRequested();
        return MathErrorCode.None;
    }

    private static void SwapRows(scoped Span<double> matrix, int cols, int r1, int r2, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        int off1 = r1 * cols;
        int off2 = r2 * cols;
        for (int j = 0; j < cols; j++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            (matrix[off1 + j], matrix[off2 + j]) = (matrix[off2 + j], matrix[off1 + j]);
        }
        budget.ThrowIfCancellationRequested();
    }

    private static double ComputeOneNorm(scoped ReadOnlySpan<double> matrix, int rows, int cols, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        double maxColSum = 0.0;
        for (int j = 0; j < cols; j++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            double colSum = 0.0;
            for (int i = 0; i < rows; i++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                colSum += Math.Abs(matrix[i * cols + j]);
            }

            if (colSum > maxColSum)
            {
                maxColSum = colSum;
            }
        }

        budget.ThrowIfCancellationRequested();
        return maxColSum;
    }

    private static void Symmetrize(scoped ReadOnlySpan<double> a, int n, scoped Span<double> sym, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            sym[i * n + i] = a[i * n + i];
            for (int j = i + 1; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double val = 0.5 * (a[i * n + j] + a[j * n + i]);
                sym[i * n + j] = val;
                sym[j * n + i] = val;
            }
        }
        budget.ThrowIfCancellationRequested();
    }

    private static void ReconstructPsd(scoped ReadOnlySpan<double> evecs, scoped ReadOnlySpan<double> evals, int n, scoped Span<double> psd, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            for (int j = i; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double sum = 0.0;
                for (int k = 0; k < n; k++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    double lam = evals[k] > 0.0 ? evals[k] : 0.0;
                    sum += lam * evecs[i * n + k] * evecs[j * n + k];
                }

                psd[i * n + j] = sum;
                psd[j * n + i] = sum;
            }
        }
        budget.ThrowIfCancellationRequested();
    }

    private static void ProjectUnitDiagonalSym(scoped ReadOnlySpan<double> x, int n, scoped Span<double> y, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            y[i * n + i] = 1.0;
            for (int j = i + 1; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double val = 0.5 * (x[i * n + j] + x[j * n + i]);
                y[i * n + j] = val;
                y[j * n + i] = val;
            }
        }
        budget.ThrowIfCancellationRequested();
    }

    private static void NormalizeToCorrelation(scoped ReadOnlySpan<double> psd, int n, scoped Span<double> rOut, scoped Span<double> invSqrt, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            double diag = psd[i * n + i];
            invSqrt[i] = diag > 1e-15 ? 1.0 / Math.Sqrt(diag) : 1.0;
        }

        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            rOut[i * n + i] = 1.0;
            for (int j = i + 1; j < n; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                double symVal = 0.5 * (psd[i * n + j] + psd[j * n + i]);
                double corr = Math.Clamp(symVal * invSqrt[i] * invSqrt[j], -1.0, 1.0);
                if (corr == 0.0)
                {
                    corr = 0.0;
                }

                rOut[i * n + j] = corr;
                rOut[j * n + i] = corr;
            }
        }
        budget.ThrowIfCancellationRequested();
    }

    private static bool CheckCholeskyDiagonal(scoped ReadOnlySpan<double> sym, int n, double minDiag, scoped Span<double> l, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int workSinceCancellationCheck = 0;
        double minDiagSq = minDiag * minDiag;
        for (int i = 0; i < n; i++)
        {
            CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
            int rowI = i * n;
            for (int j = 0; j <= i; j++)
            {
                CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                int rowJ = j * n;
                double sum = sym[rowI + j];
                for (int k = 0; k < j; k++)
                {
                    CheckMatrixCancellation(ref workSinceCancellationCheck, ref budget);
                    sum -= l[rowI + k] * l[rowJ + k];
                }

                if (i == j)
                {
                    if (!double.IsFinite(sum) || sum <= minDiagSq)
                    {
                        return false;
                    }

                    l[rowI + i] = Math.Sqrt(sum);
                }
                else
                {
                    l[rowI + j] = sum / l[rowJ + j];
                }
            }
        }

        budget.ThrowIfCancellationRequested();
        return true;
    }
}
