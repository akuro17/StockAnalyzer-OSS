using System;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// DSL v5 general linear algebra (<c>vec_*</c>, <c>cross3d</c>, <c>mat_transpose</c> .. <c>mat_svd_vt</c>, <c>mat_rot2d</c>).
/// Matrices are row-major 1D arrays with explicit integer dimensions. General dimensions use the active arena; dedicated operations retain their own guards.
/// Every result is computed in <see cref="double"/> by <see cref="DslLinearAlgebraMath"/> and narrowed exactly once to <see cref="decimal"/>.
/// </summary>
internal static partial class CalculatorMatrixFunctions
{
    /// <summary>Entries with a magnitude at or below this value are ignored when picking the sign-defining entry of an eigen/singular vector.</summary>
    private const double SignCanonicalizationThreshold = 1e-12;

    /// <summary>Largest square matrix dimension (<c>n * n &lt;= DslArrayArena.MaxArrayLength</c>) representable in a 1D DSL array (<c>floor(sqrt(512)) = 22</c>).</summary>
    internal const int MaxSquareArrayMatrixDim = DslV12MathLimits.MaxSquareArrayMatrixDim;

    private static bool TryEvaluateGeneralLinearAlgebra(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena,
        out DslEvalOutcome outcome)
    {
        switch (name)
        {
            case "vec_dot":
                outcome = EvaluateVecDot(name, position, args, ref budget, in arena);
                return true;

            case "vec_norm":
            case "vec_normalize":
                outcome = EvaluateVecNorm(name, position, args, ref arena);
                return true;

            case "cross3d":
                outcome = EvaluateCross3D(name, position, args, ref arena);
                return true;

            case "mat_transpose":
                outcome = EvaluateTranspose(name, position, args, ref budget, ref arena);
                return true;

            case "mat_mul":
                outcome = EvaluateMultiply(name, position, args, ref budget, ref arena);
                return true;

            case "mat_det":
                outcome = EvaluateDeterminant(name, position, args, ref budget, in arena);
                return true;

            case "mat_solve":
            case "mat_inv":
            case "mat_chol":
                outcome = EvaluateSquareSystem(name, position, args, ref budget, ref arena);
                return true;

            case "mat_lstsq":
                outcome = EvaluateLeastSquares(name, position, args, ref budget, ref arena);
                return true;

            case "mat_qr_q":
            case "mat_qr_r":
                outcome = EvaluateQr(name, position, args, ref budget, ref arena);
                return true;

            case "mat_eig_sym_vals":
            case "mat_eig_sym_vecs":
                outcome = EvaluateSymmetricEigen(name, position, args, ref budget, ref arena);
                return true;

            case "mat_svd_s":
            case "mat_svd_u":
            case "mat_svd_vt":
                outcome = EvaluateSvd(name, position, args, ref budget, ref arena);
                return true;

            case "mat_rot2d":
                outcome = EvaluateRotation2D(name, position, args, ref arena);
                return true;

            case "mat_lu_l":
            case "mat_lu_u":
            case "mat_lu_p":
                outcome = EvaluateLuDecomposition(name, position, args, ref budget, ref arena);
                return true;

            case "mat_eig_re":
            case "mat_eig_im":
                outcome = EvaluateGeneralEigenvalues(name, position, args, ref budget, ref arena);
                return true;

            case "mat_pinv":
                outcome = EvaluatePseudoinverse(name, position, args, ref budget, ref arena);
                return true;

            case "mat_rank":
                outcome = EvaluateMatrixRank(name, position, args, ref budget, in arena);
                return true;

            case "mat_trace":
                outcome = EvaluateMatrixTrace(name, position, args, in arena);
                return true;

            case "mat_norm":
                outcome = EvaluateMatrixNorm(name, position, args, ref budget, in arena);
                return true;

            case "mat_expm":
                outcome = EvaluateMatrixExp(name, position, args, ref budget, ref arena);
                return true;

            case "mat_kron":
                outcome = EvaluateKroneckerProduct(name, position, args, ref arena);
                return true;

            case "opt_qp":
                outcome = EvaluateOptQp(name, position, args, ref budget, ref arena);
                return true;

            case "opt_lp":
                outcome = EvaluateOptLp(name, position, args, ref budget, ref arena);
                return true;

            case "opt_qp_eq":
                outcome = EvaluateOptQpEq(name, position, args, ref budget, ref arena);
                return true;

            default:
                outcome = default;
                return false;
        }
    }

    private static DslEvalOutcome FailArguments(int position, string name, string expected)
        => DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects {expected}.", name);

    internal static int GetMaxMatrixDim(in DslArrayArena arena)
        => CalculatorLimits.GetGeneralMatrixAxisGuard(arena.ExpansionMode, arena.EffectiveMaxArrayLength);

    // Call only at existing shape refusals. All successful evaluations retain their original guards.
    internal static DslEvalOutcome WithShapeIfExceeded(DslEvalOutcome failure, in DslArrayArena arena, int rows, int cols)
    {
        long elements = (long)rows * cols;
        int maxAxis = CalculatorLimits.GetGeneralMatrixAxisGuard(arena.ExpansionMode, arena.EffectiveMaxArrayLength);
        if (rows <= 0 || cols <= 0 ||
            (rows <= maxAxis && cols <= maxAxis && elements <= arena.EffectiveMaxArrayLength))
            return failure;

        var shape = CalculatorLimits.GetGeneralMatrixShapeLimits(arena.ExpansionMode, arena.EffectiveMaxArrayLength);
        long squareElements = (long)shape.MaxSquareDimension * shape.MaxSquareDimension;
        var error = failure.Error!;
        string message = FormattableString.Invariant($"{error.Message} requested={rows}x{cols}, elements={elements}, maxAxis={shape.MaxAxisLength}, maxArrayElements={shape.EffectiveMaxArrayLength}, maxSquare={shape.MaxSquareDimension}, maxSquareElements={squareElements}");
        return DslEvalOutcome.Fail(error.Code, error.Position, message, error.Token);
    }

    private static DslEvalOutcome FailAxis(MathErrorCode code, int position, string name, in DslArrayArena arena, DslValue row, DslValue col)
    {
        var failure = FailMath(code, position, name);
        int maxAxis = CalculatorLimits.GetGeneralMatrixAxisGuard(arena.ExpansionMode, arena.EffectiveMaxArrayLength);
        if (!TryReadDimension(row, int.MaxValue, out int r) || !TryReadDimension(col, int.MaxValue, out int c) ||
            (r <= maxAxis && c <= maxAxis)) return failure;
        return WithShapeIfExceeded(failure, in arena, r, c);
    }

    internal static bool HasRemainingOpsFor(in DslExecutionBudget budget, long opCount)
    {
        long units = opCount <= 0L ? 1L : Math.Max(1L, opCount / DslExecutionBudget.CheapOperationsPerUnit);
        return units <= budget.RemainingOps;
    }

    /// <summary>Reads an integer matrix dimension in <c>[1, maxDim]</c>; a non-integer or out-of-range value is a domain error of the caller.</summary>
    private static bool TryReadDimension(DslValue arg, int maxDim, out int dimension)
    {
        dimension = 0;
        return !arg.IsArray &&
               DslMathValidation.TryReadInt32InRange(arg.Scalar, 1, maxDim, out dimension);
    }

    /// <summary>Reads a legacy integer matrix dimension in <c>[1, 16]</c> for fixed-16 constrained optimization solvers.</summary>
    private static bool TryReadLegacyDimension(DslValue arg, out int dimension)
        => TryReadDimension(arg, DslLinearAlgebraMath.MaxMatrixDim, out dimension);

    // ---- Vectors ----

    private static DslEvalOutcome EvaluateVecDot(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray)
        {
            return FailArguments(position, name, "(a, b) 1D arrays");
        }

        ReadOnlySpan<decimal> a = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> b = arena.GetSlice(args[1].Array);
        if (a.Length == 0 || b.Length == 0)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        if (a.Length != b.Length)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int n = a.Length;
        long total = (long)n * 2L;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> da = work.Slice(0, n);
            Span<double> db = work.Slice(n, n);
            CopyToDouble(a, da);
            CopyToDouble(b, db);
            return NarrowScalarResult(DslLinearAlgebraMath.VecDotGeneral(da, db, ref budget, arena.EffectiveMaxArrayLength), position, name);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvaluateVecNorm(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray)
        {
            return FailArguments(position, name, "(v) a 1D array");
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        if (source.Length == 0)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        int n = source.Length;
        bool isNormOnly = name == "vec_norm";
        long total = isNormOnly ? n : (long)n * 2L;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> v = work.Slice(0, n);
            CopyToDouble(source, v);
            int maxLength = arena.EffectiveMaxArrayLength;
            if (isNormOnly)
            {
                return NarrowScalarResult(DslLinearAlgebraMath.VecNormGeneral(v, maxLength), position, name);
            }

            Span<double> unit = work.Slice(n, n);
            MathErrorCode err = DslLinearAlgebraMath.VecNormalizeGeneral(v, unit, maxLength);
            return err != MathErrorCode.None
                ? FailMath(err, position, name)
                : NarrowArrayResult(unit, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvaluateCross3D(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray)
        {
            return FailArguments(position, name, "(u, v) 1D arrays of length 3");
        }

        ReadOnlySpan<decimal> u = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> v = arena.GetSlice(args[1].Array);
        if (u.Length != 3 || v.Length != 3)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        Span<double> du = stackalloc double[3];
        Span<double> dv = stackalloc double[3];
        Span<double> cross = stackalloc double[3];
        CopyToDouble(u, du);
        CopyToDouble(v, dv);
        MathErrorCode err = DslLinearAlgebraMath.Cross3D(du, dv, cross);
        return err != MathErrorCode.None
            ? FailMath(err, position, name)
            : NarrowArrayResult(cross, position, name, ref arena);
    }

    // ---- Matrix Products & Transforms ----

    private static DslEvalOutcome EvaluateTranspose(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int rows) || !TryReadDimension(args[2], maxDim, out int cols))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[2])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long countLong = (long)rows * cols;
        if (countLong > arena.EffectiveMaxArrayLength || source.Length != countLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, rows, cols);
        }

        int count = (int)countLong;
        long total = countLong * 2L;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, count);
            Span<double> transposed = work.Slice(count, count);
            CopyToDouble(source, a);
            MathErrorCode err = DslLargeLinearAlgebraMath.MatTranspose(a, rows, cols, transposed, ref budget, maxDim);
            return err != MathErrorCode.None
                ? FailMath(err, position, name)
                : NarrowArrayResult(transposed, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateMultiply(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !args[3].IsArray ||
            !TryReadDimension(args[1], int.MaxValue, out int rowsA) || !TryReadDimension(args[2], int.MaxValue, out int colsA) ||
            !TryReadDimension(args[4], int.MaxValue, out int rowsB) || !TryReadDimension(args[5], int.MaxValue, out int colsB))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        if (rowsA > maxDim || colsA > maxDim || rowsB > maxDim || colsB > maxDim)
        {
            var failure = arena.ExpansionMode == DslExpansionMode.StandardContract
                ? DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' exceeds the standard matrix axis limit of {maxDim}.", name)
                : FailMath(MathErrorCode.DomainError, position, name);
            return rowsA > maxDim || colsA > maxDim
                ? WithShapeIfExceeded(failure, in arena, rowsA, colsA)
                : WithShapeIfExceeded(failure, in arena, rowsB, colsB);
        }

        ReadOnlySpan<decimal> sourceA = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> sourceB = arena.GetSlice(args[3].Array);
        long lenA = (long)rowsA * colsA;
        long lenB = (long)rowsB * colsB;
        long lenC = (long)rowsA * colsB;
        if (colsA != rowsB ||
            lenA > arena.EffectiveMaxArrayLength ||
            lenB > arena.EffectiveMaxArrayLength ||
            lenC > arena.EffectiveMaxArrayLength ||
            sourceA.Length != lenA ||
            sourceB.Length != lenB)
        {
            var failure = FailMath(MathErrorCode.DimensionMismatch, position, name);
            if (colsA != rowsB) return failure;
            if (lenA > arena.EffectiveMaxArrayLength) return WithShapeIfExceeded(failure, in arena, rowsA, colsA);
            if (lenB > arena.EffectiveMaxArrayLength) return WithShapeIfExceeded(failure, in arena, rowsB, colsB);
            return WithShapeIfExceeded(failure, in arena, rowsA, colsB);
        }

        long total = lenA + lenB + lenC;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, (int)lenA);
            Span<double> b = work.Slice((int)lenA, (int)lenB);
            Span<double> product = work.Slice((int)(lenA + lenB), (int)lenC);
            CopyToDouble(sourceA, a);
            CopyToDouble(sourceB, b);
            MathErrorCode err = DslLargeLinearAlgebraMath.MatMul(a, rowsA, colsA, b, rowsB, colsB, product, ref budget, maxDim);
            return err != MathErrorCode.None
                ? FailMath(err, position, name)
                : NarrowArrayResult(product, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateRotation2D(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslArrayArena arena)
    {
        if (args[0].IsArray)
        {
            return FailArguments(position, name, "(angleRad) a scalar");
        }

        if (Math.Abs(args[0].Scalar) > DslElementaryMath.RadianTrigRangeLimit)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        Span<double> rotation = stackalloc double[4];
        MathErrorCode err = DslLinearAlgebraMath.MatRot2D((double)args[0].Scalar, rotation);
        return err != MathErrorCode.None
            ? FailMath(err, position, name)
            : NarrowArrayResult(rotation, position, name, ref arena);
    }

    // ---- Square Systems ----

    private static DslEvalOutcome EvaluateDeterminant(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int n))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[1])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long nnLong = (long)n * n;
        if (nnLong > arena.EffectiveMaxArrayLength || source.Length != nnLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, n, n);
        }

        int nn = (int)nnLong;
        if (n > DslLinearAlgebraMath.MaxMatrixDim && !HasRemainingOpsFor(in budget, Math.Max(1L, ((long)n * n * n) / 3L)))
        {
            budget.TryConsumeOps(Math.Max(1L, ((long)n * n * n) / 3L));
            return FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        double[]? rented = nn <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent(nn);
        Span<double> a = rented is null ? stackalloc double[nn] : rented.AsSpan(0, nn);
        try
        {
            CopyToDouble(source, a);
            return NarrowScalarResult(DslLargeLinearAlgebraMath.MatDet(a, n, ref budget, maxDim), position, name);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    /// <summary><c>mat_solve(A, n, b)</c>, <c>mat_inv(A, n)</c> and <c>mat_chol(A, n)</c>. <c>mat_chol</c> reports a non-positive-definite matrix as a domain error.</summary>
    private static DslEvalOutcome EvaluateSquareSystem(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        bool isSolve = name == "mat_solve";
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int n) || (isSolve && !args[2].IsArray))
        {
            return args[0].IsArray && (!isSolve || args[2].IsArray)
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[1])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long nnLong = (long)n * n;
        if (nnLong > arena.EffectiveMaxArrayLength || source.Length != nnLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, n, n);
        }

        int nn = (int)nnLong;
        if (n > DslLinearAlgebraMath.MaxMatrixDim && !HasRemainingOpsFor(in budget, Math.Max(1L, ((long)n * n * n) / 3L)))
        {
            budget.TryConsumeOps(Math.Max(1L, ((long)n * n * n) / 3L));
            return FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        if (isSolve)
        {
            ReadOnlySpan<decimal> rhs = arena.GetSlice(args[2].Array);
            if (rhs.Length != n)
            {
                return FailMath(MathErrorCode.DimensionMismatch, position, name);
            }

            long total = nnLong + (n * 2L);
            if (total > int.MaxValue)
            {
                return FailMath(MathErrorCode.DimensionMismatch, position, name);
            }

            double[]? rentedSolve = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
            Span<double> workSolve = rentedSolve is null ? stackalloc double[(int)total] : rentedSolve.AsSpan(0, (int)total);
            try
            {
                Span<double> aSolve = workSolve.Slice(0, nn);
                Span<double> b = workSolve.Slice(nn, n);
                Span<double> x = workSolve.Slice(nn + n, n);
                CopyToDouble(source, aSolve);
                CopyToDouble(rhs, b);
                MathErrorCode solveErr = DslLargeLinearAlgebraMath.MatSolve(aSolve, n, b, x, ref budget, maxDim);
                return solveErr != MathErrorCode.None
                    ? FailMath(solveErr, position, name)
                    : NarrowArrayResult(x, position, name, ref arena);
            }
            finally
            {
                if (rentedSolve is not null) LargeBufferPool<double>.Return(rentedSolve);
            }
        }

        long totalMat = nnLong * 2L;
        if (totalMat > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = totalMat <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)totalMat);
        Span<double> work = rented is null ? stackalloc double[(int)totalMat] : rented.AsSpan(0, (int)totalMat);
        try
        {
            Span<double> a = work.Slice(0, nn);
            Span<double> result = work.Slice(nn, nn);
            CopyToDouble(source, a);
            MathErrorCode err = name == "mat_inv"
                ? DslLargeLinearAlgebraMath.MatInv(a, n, result, ref budget, maxDim)
                : DslLargeLinearAlgebraMath.MatChol(a, n, result, ref budget, maxDim);
            if (name == "mat_chol" && err == MathErrorCode.SingularMatrix)
            {
                err = MathErrorCode.DomainError;
            }

            return err != MathErrorCode.None
                ? FailMath(err, position, name)
                : NarrowArrayResult(result, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateLeastSquares(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !args[3].IsArray ||
            !TryReadDimension(args[1], maxDim, out int rows) || !TryReadDimension(args[2], maxDim, out int cols) ||
            rows < cols)
        {
            return args[0].IsArray && args[3].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[2])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> rhs = arena.GetSlice(args[3].Array);
        long lenLong = (long)rows * cols;
        if (lenLong > arena.EffectiveMaxArrayLength || source.Length != lenLong || rhs.Length != rows)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, rows, cols);
        }

        int len = (int)lenLong;
        long total = lenLong + rows + cols;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, len);
            Span<double> b = work.Slice(len, rows);
            Span<double> x = work.Slice(len + rows, cols);
            CopyToDouble(source, a);
            CopyToDouble(rhs, b);
            MathErrorCode err = DslLargeLinearAlgebraMath.MatLstSq(a, rows, cols, b, x, out _, ref budget, maxDim);
            return err != MathErrorCode.None
                ? FailMath(err, position, name)
                : NarrowArrayResult(x, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    // ---- Decompositions ----

    private static DslEvalOutcome EvaluateQr(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int rows) || !TryReadDimension(args[2], maxDim, out int cols) || rows < cols)
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[2])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long lenLong = (long)rows * cols;
        long rLenLong = (long)cols * cols;
        if (lenLong > arena.EffectiveMaxArrayLength || rLenLong > arena.EffectiveMaxArrayLength || source.Length != lenLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, rows, cols);
        }

        int len = (int)lenLong;
        int rLen = (int)rLenLong;
        long total = lenLong * 2L + rLenLong;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, len);
            Span<double> q = work.Slice(len, len);
            Span<double> r = work.Slice(len * 2, rLen);
            CopyToDouble(source, a);
            MathErrorCode err = DslLargeLinearAlgebraMath.MatQr(a, rows, cols, q, r, ref budget, fullQ: false, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            return NarrowArrayResult(name == "mat_qr_q" ? q : r, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateSymmetricEigen(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int n))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[1])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long nnLong = (long)n * n;
        if (nnLong > arena.EffectiveMaxArrayLength || source.Length != nnLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, n, n);
        }

        int nn = (int)nnLong;
        if (n > DslLinearAlgebraMath.MaxMatrixDim && !HasRemainingOpsFor(in budget, Math.Max(1L, (long)n * n * n)))
        {
            budget.TryConsumeOps(Math.Max(1L, (long)n * n * n));
            return FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        long total = nnLong * 2L + n;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, nn);
            Span<double> vectors = work.Slice(nn, nn);
            Span<double> values = work.Slice(nn * 2, n);
            CopyToDouble(source, a);
            MathErrorCode err = DslLargeLinearAlgebraMath.MatEigenSym(a, n, values, vectors, ref budget, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            if (name == "mat_eig_sym_vals")
            {
                return NarrowArrayResult(values, position, name, ref arena);
            }

            CanonicalizeColumnSigns(vectors, n, n, default, 0);
            return NarrowArrayResult(vectors, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateSvd(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int rows) || !TryReadDimension(args[2], maxDim, out int cols))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[2])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        int k = Math.Min(rows, cols);
        long lenLong = (long)rows * cols;
        long uLenLong = (long)rows * k;
        long vtLenLong = (long)k * cols;
        if (lenLong > arena.EffectiveMaxArrayLength ||
            uLenLong > arena.EffectiveMaxArrayLength ||
            vtLenLong > arena.EffectiveMaxArrayLength ||
            source.Length != lenLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, rows, cols);
        }

        int len = (int)lenLong;
        int uLen = (int)uLenLong;
        int vtLen = (int)vtLenLong;
        if ((rows > DslLinearAlgebraMath.MaxMatrixDim || cols > DslLinearAlgebraMath.MaxMatrixDim))
        {
            int mSvd = Math.Max(rows, cols);
            int nSvd = Math.Min(rows, cols);
            long svdOps = Math.Max(1L, (long)mSvd * nSvd * nSvd);
            if (!HasRemainingOpsFor(in budget, svdOps))
            {
                budget.TryConsumeOps(svdOps);
                return FailMath(MathErrorCode.BudgetExceeded, position, name);
            }
        }

        long total = lenLong + uLenLong + k + vtLenLong;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, len);
            Span<double> u = work.Slice(len, uLen);
            Span<double> s = work.Slice(len + uLen, k);
            Span<double> vt = work.Slice(len + uLen + k, vtLen);
            CopyToDouble(source, a);
            MathErrorCode err = DslLargeLinearAlgebraMath.MatSvd(a, rows, cols, u, s, vt, ref budget, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            if (name == "mat_svd_s")
            {
                return NarrowArrayResult(s, position, name, ref arena);
            }

            // Column j of U and row j of V^T flip together, so A = U diag(S) V^T keeps holding exactly.
            CanonicalizeColumnSigns(u, rows, k, vt, cols);
            return NarrowArrayResult(name == "mat_svd_u" ? u : vt, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    /// <summary>
    /// Makes the column signs of a row-major <paramref name="rows"/> x <paramref name="columns"/> matrix deterministic: the first entry of every column
    /// (top to bottom) whose magnitude exceeds <see cref="SignCanonicalizationThreshold"/> becomes positive. When <paramref name="pairedRows"/> is given
    /// (row-major, <paramref name="pairedWidth"/> entries per row), row <c>j</c> is negated together with column <c>j</c>.
    /// </summary>
    private static void CanonicalizeColumnSigns(
        scoped Span<double> matrix,
        int rows,
        int columns,
        scoped Span<double> pairedRows,
        int pairedWidth)
    {
        for (int j = 0; j < columns; j++)
        {
            for (int r = 0; r < rows; r++)
            {
                double entry = matrix[r * columns + j];
                if (Math.Abs(entry) <= SignCanonicalizationThreshold)
                {
                    continue;
                }

                if (entry < 0.0)
                {
                    for (int i = 0; i < rows; i++)
                    {
                        matrix[i * columns + j] = -matrix[i * columns + j];
                    }

                    for (int c = 0; c < pairedWidth; c++)
                    {
                        pairedRows[j * pairedWidth + c] = -pairedRows[j * pairedWidth + c];
                    }
                }

                break;
            }
        }
    }

    // ---- DSL v6 Domain 4: Extended Linear Algebra & Matrix Functions ----

    private static DslEvalOutcome EvaluateLuDecomposition(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int n))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[1])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long nnLong = (long)n * n;
        if (nnLong > arena.EffectiveMaxArrayLength || source.Length != nnLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, n, n);
        }

        int nn = (int)nnLong;
        long totalD = nnLong * 3L;
        if (totalD > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rentedD = totalD <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)totalD);
        int[]? rentedI = n <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<int>.Rent(n);
        Span<double> work = rentedD is null ? stackalloc double[(int)totalD] : rentedD.AsSpan(0, (int)totalD);
        Span<int> perm = rentedI is null ? stackalloc int[n] : rentedI.AsSpan(0, n);
        try
        {
            Span<double> a = work.Slice(0, nn);
            Span<double> l = work.Slice(nn, nn);
            Span<double> u = work.Slice(nn * 2, nn);
            CopyToDouble(source, a);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatLu(a, n, l, u, perm, out _, ref budget, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            if (name == "mat_lu_p")
            {
                if (!arena.TryAllocate(n, out DslArrayHandle pHandle, out Span<decimal> pOut))
                {
                    return FailMath(MathErrorCode.BudgetExceeded, position, name);
                }

                for (int i = 0; i < n; i++)
                {
                    pOut[i] = perm[i];
                }

                return DslEvalOutcome.OkArray(pHandle);
            }

            return NarrowArrayResult(name == "mat_lu_l" ? l : u, position, name, ref arena);
        }
        finally
        {
            if (rentedD is not null) LargeBufferPool<double>.Return(rentedD);
            if (rentedI is not null) LargeBufferPool<int>.Return(rentedI);
        }
    }

    private static DslEvalOutcome EvaluateGeneralEigenvalues(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int n))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[1])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long nnLong = (long)n * n;
        if (nnLong > arena.EffectiveMaxArrayLength || source.Length != nnLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, n, n);
        }

        int nn = (int)nnLong;
        long total = nnLong + (n * 2L);
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, nn);
            Span<double> re = work.Slice(nn, n);
            Span<double> im = work.Slice(nn + n, n);
            CopyToDouble(source, a);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatEigenGeneral(a, n, re, im, ref budget, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            DslLinearAlgebraMath.SortComplexPairsCanonical(re, im, n);
            return NarrowArrayResult(name == "mat_eig_re" ? re : im, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluatePseudoinverse(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int rows) || !TryReadDimension(args[2], maxDim, out int cols))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[2])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        if (args.Length >= 4 && (args[3].IsArray || args[3].Scalar < 0m))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long lenLong = (long)rows * cols;
        int k = Math.Min(rows, cols);
        long uLenLong = (long)rows * k;
        long vtLenLong = (long)k * cols;
        if (lenLong > arena.EffectiveMaxArrayLength || source.Length != lenLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, rows, cols);
        }

        long total = (lenLong * 2L) + uLenLong + k + vtLenLong;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int len = (int)lenLong;
        int uLen = (int)uLenLong;
        int vtLen = (int)vtLenLong;
        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, len);
            Span<double> u = work.Slice(len, uLen);
            Span<double> s = work.Slice(len + uLen, k);
            Span<double> vt = work.Slice(len + uLen + k, vtLen);
            Span<double> pinv = work.Slice(len + uLen + k + vtLen, len);
            CopyToDouble(source, a);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatSvd(a, rows, cols, u, s, vt, ref budget, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            if ((rows > DslLinearAlgebraMath.MaxMatrixDim || cols > DslLinearAlgebraMath.MaxMatrixDim) &&
                !budget.TryConsumeOps((long)cols * rows * k))
            {
                return FailMath(MathErrorCode.BudgetExceeded, position, name);
            }

            double rcond = args.Length >= 4
                ? (double)args[3].Scalar
                : Math.Max(rows, cols) * MathConstants.MachineEpsilon;
            double cutoff = rcond * s[0];

            pinv.Clear();
            for (int j = 0; j < cols; j++)
            {
                int pinvRow = j * rows;
                for (int r = 0; r < k; r++)
                {
                    if (s[r] > cutoff)
                    {
                        double factor = vt[r * cols + j] / s[r];
                        for (int i = 0; i < rows; i++)
                        {
                            pinv[pinvRow + i] += factor * u[i * k + r];
                        }
                    }
                }
            }

            return NarrowArrayResult(pinv, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateMatrixRank(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int rows) || !TryReadDimension(args[2], maxDim, out int cols))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[2])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        if (args.Length >= 4 && (args[3].IsArray || args[3].Scalar < 0m))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long lenLong = (long)rows * cols;
        if (lenLong > arena.EffectiveMaxArrayLength || source.Length != lenLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, rows, cols);
        }

        int k = Math.Min(rows, cols);
        long uLenLong = (long)rows * k;
        long vtLenLong = (long)k * cols;
        long total = lenLong + uLenLong + k + vtLenLong;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int len = (int)lenLong;
        int uLen = (int)uLenLong;
        int vtLen = (int)vtLenLong;
        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, len);
            Span<double> u = work.Slice(len, uLen);
            Span<double> s = work.Slice(len + uLen, k);
            Span<double> vt = work.Slice(len + uLen + k, vtLen);
            CopyToDouble(source, a);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatSvd(a, rows, cols, u, s, vt, ref budget, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            double cutoff = args.Length >= 4
                ? (double)args[3].Scalar
                : Math.Max(rows, cols) * MathConstants.MachineEpsilon * s[0];
            int rank = 0;
            for (int r = 0; r < k; r++)
            {
                if (s[r] > cutoff)
                {
                    rank++;
                }
            }

            return DslEvalOutcome.Ok(rank);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateMatrixTrace(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        in DslArrayArena arena)
    {
        int maxTraceDim = arena.ExpansionMode == DslExpansionMode.ProfileExpanded
            ? arena.EffectiveMaxArrayLength
            : MaxSquareArrayMatrixDim;
        if (!args[0].IsArray || args[1].IsArray || !DslMathValidation.TryReadInt32InRange(args[1].Scalar, 1, maxTraceDim, out int n))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long nnLong = (long)n * n;
        if (nnLong > arena.EffectiveMaxArrayLength || source.Length != nnLong)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        try
        {
            decimal sum = 0m;
            for (int i = 0; i < n; i++)
            {
                sum = checked(sum + source[i * n + i]);
            }

            return DslEvalOutcome.Ok(sum);
        }
        catch (OverflowException)
        {
            return FailMath(MathErrorCode.ArithmeticOverflow, position, name);
        }
    }

    private static DslEvalOutcome EvaluateMatrixNorm(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int rows) || !TryReadDimension(args[2], maxDim, out int cols))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[2])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        int kind = 0;
        if (args.Length >= 4 && (args[3].IsArray || !DslMathValidation.TryReadInt32InRange(args[3].Scalar, 0, 3, out kind)))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long lenLong = (long)rows * cols;
        if (lenLong > arena.EffectiveMaxArrayLength || source.Length != lenLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, rows, cols);
        }

        int len = (int)lenLong;
        int k = Math.Min(rows, cols);
        long svdExtra = kind == 3 ? ((long)rows * k) + k + ((long)k * cols) : 0L;
        long total = lenLong + svdExtra;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, len);
            CopyToDouble(source, a);
            MathErrorCode finiteErr = DslLinearAlgebraMath.ValidateFinite(a);
            if (finiteErr != MathErrorCode.None)
            {
                return FailMath(finiteErr, position, name);
            }

            if (len > DslLinearAlgebraMath.MaxMatrixDim * DslLinearAlgebraMath.MaxMatrixDim &&
                kind != 3 &&
                !budget.TryConsumeOps(lenLong))
            {
                return FailMath(MathErrorCode.BudgetExceeded, position, name);
            }

            double norm;
            switch (kind)
            {
                case 0:
                    norm = DslLinearAlgebraMath.ComputeFrobeniusNorm(a, len);
                    break;

                case 1:
                    norm = DslLinearAlgebraMath.ComputeInfinityNorm(a, rows, cols);
                    break;

                case 2:
                    norm = 0.0;
                    for (int j = 0; j < cols; j++)
                    {
                        double colSum = 0.0;
                        for (int i = 0; i < rows; i++)
                        {
                            colSum += Math.Abs(a[i * cols + j]);
                        }

                        if (colSum > norm)
                        {
                            norm = colSum;
                        }
                    }

                    break;

                default:
                {
                    int uLen = rows * k;
                    int vtLen = k * cols;
                    Span<double> u = work.Slice(len, uLen);
                    Span<double> s = work.Slice(len + uLen, k);
                    Span<double> vt = work.Slice(len + uLen + k, vtLen);
                    MathErrorCode svdErr = DslLargeLinearAlgebraMath.MatSvd(a, rows, cols, u, s, vt, ref budget, maxDim);
                    if (svdErr != MathErrorCode.None)
                    {
                        return FailMath(svdErr, position, name);
                    }

                    norm = s[0];
                    break;
                }
            }

            return NarrowScalarResult(
                double.IsFinite(norm) ? MathResult<double>.Ok(norm) : MathResult<double>.Fail(MathErrorCode.ArithmeticOverflow),
                position,
                name);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateMatrixExp(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int maxDim = GetMaxMatrixDim(in arena);
        if (!args[0].IsArray || !TryReadDimension(args[1], maxDim, out int n))
        {
            return args[0].IsArray
                ? FailAxis(MathErrorCode.DomainError, position, name, in arena, args[1], args[1])
                : FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> source = arena.GetSlice(args[0].Array);
        long nnLong = (long)n * n;
        if (nnLong > arena.EffectiveMaxArrayLength || source.Length != nnLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, n, n);
        }

        int nn = (int)nnLong;
        long total = nnLong * 2L;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> a = work.Slice(0, nn);
            Span<double> res = work.Slice(nn, nn);
            CopyToDouble(source, a);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatExpm(a, n, res, ref budget, maxDim);
            return err != MathErrorCode.None
                ? FailMath(err, position, name)
                : NarrowArrayResult(res, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateKroneckerProduct(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslArrayArena arena)
    {
        int maxArrayLen = arena.EffectiveMaxArrayLength;
        if (!args[0].IsArray || !args[3].IsArray ||
            args[1].IsArray || args[2].IsArray || args[4].IsArray || args[5].IsArray ||
            !DslMathValidation.TryReadInt32InRange(args[1].Scalar, 1, maxArrayLen, out int rA) ||
            !DslMathValidation.TryReadInt32InRange(args[2].Scalar, 1, maxArrayLen, out int cA) ||
            !DslMathValidation.TryReadInt32InRange(args[4].Scalar, 1, maxArrayLen, out int rB) ||
            !DslMathValidation.TryReadInt32InRange(args[5].Scalar, 1, maxArrayLen, out int cB))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> a = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> b = arena.GetSlice(args[3].Array);
        if (a.Length != (long)rA * cA || b.Length != (long)rB * cB)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        long outRows = (long)rA * rB;
        long outCols = (long)cA * cB;
        long totalLong = outRows * outCols;
        if (totalLong > maxArrayLen)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int total = (int)totalLong;
        if (!arena.TryAllocate(total, out DslArrayHandle handle, out Span<decimal> result))
        {
            return FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        a = arena.GetSlice(args[0].Array);
        b = arena.GetSlice(args[3].Array);
        int outWidth = (int)outCols;
        try
        {
            for (int i = 0; i < rA; i++)
            {
                for (int j = 0; j < cA; j++)
                {
                    decimal aij = a[i * cA + j];
                    for (int p = 0; p < rB; p++)
                    {
                        int outRowOffset = (i * rB + p) * outWidth + (j * cB);
                        for (int q = 0; q < cB; q++)
                        {
                            decimal prod = checked(aij * b[p * cB + q]);
                            result[outRowOffset + q] = prod == 0m ? 0m : prod;
                        }
                    }
                }
            }
        }
        catch (OverflowException)
        {
            return FailMath(MathErrorCode.ArithmeticOverflow, position, name);
        }

        return DslEvalOutcome.OkArray(handle);
    }

    private static DslEvalOutcome EvaluateOptQp(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || !TryReadLegacyDimension(args[2], out int n) ||
            !args[3].IsArray || !args[4].IsArray || (args.Length >= 6 && args[5].IsArray))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> hDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> cDec = arena.GetSlice(args[1].Array);
        ReadOnlySpan<decimal> lbDec = arena.GetSlice(args[3].Array);
        ReadOnlySpan<decimal> ubDec = arena.GetSlice(args[4].Array);
        if (hDec.Length != n * n || cDec.Length != n || lbDec.Length != n || ubDec.Length != n)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double tol = args.Length >= 6 ? (double)args[5].Scalar : DslTolerance.DefaultTol;
        Span<double> h = stackalloc double[n * n];
        Span<double> c = stackalloc double[n];
        Span<double> lb = stackalloc double[n];
        Span<double> ub = stackalloc double[n];
        Span<double> xOut = stackalloc double[n];
        CopyToDouble(hDec, h);
        CopyToDouble(cDec, c);
        CopyToDouble(lbDec, lb);
        CopyToDouble(ubDec, ub);

        MathErrorCode err = DslOptimizationMath.OptQp(h, c, n, lb, ub, tol, xOut, ref budget);
        return err != MathErrorCode.None
            ? FailMath(err, position, name)
            : NarrowArrayResult(xOut, position, name, ref arena);
    }

    private static DslEvalOutcome EvaluateOptLp(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || !args[2].IsArray ||
            !args[3].IsArray || !args[4].IsArray || (args.Length >= 6 && args[5].IsArray))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> cDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> aDec = arena.GetSlice(args[1].Array);
        ReadOnlySpan<decimal> bDec = arena.GetSlice(args[2].Array);
        ReadOnlySpan<decimal> lbDec = arena.GetSlice(args[3].Array);
        ReadOnlySpan<decimal> ubDec = arena.GetSlice(args[4].Array);

        int n = cDec.Length;
        int m = bDec.Length;
        if (n == 0)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        if (n > DslLinearAlgebraMath.MaxMatrixDim ||
            m > DslLinearAlgebraMath.MaxMatrixDim ||
            lbDec.Length != n ||
            ubDec.Length != n ||
            aDec.Length != m * n)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double tol = args.Length >= 6 ? (double)args[5].Scalar : DslTolerance.DefaultTol;
        Span<double> c = stackalloc double[n];
        Span<double> a = m > 0 ? stackalloc double[m * n] : Span<double>.Empty;
        Span<double> b = m > 0 ? stackalloc double[m] : Span<double>.Empty;
        Span<double> lb = stackalloc double[n];
        Span<double> ub = stackalloc double[n];
        Span<double> xOut = stackalloc double[n];
        CopyToDouble(cDec, c);
        if (m > 0)
        {
            CopyToDouble(aDec, a);
            CopyToDouble(bDec, b);
        }
        CopyToDouble(lbDec, lb);
        CopyToDouble(ubDec, ub);

        MathErrorCode err = DslOptimizationMath.OptLp(c, a, b, lb, ub, n, m, tol, xOut, ref budget);
        return err != MathErrorCode.None
            ? FailMath(err, position, name)
            : NarrowArrayResult(xOut, position, name, ref arena);
    }

    private static DslEvalOutcome EvaluateOptQpEq(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || !args[2].IsArray || !args[3].IsArray ||
            !args[4].IsArray || !args[5].IsArray || (args.Length >= 7 && args[6].IsArray))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> hDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> cDec = arena.GetSlice(args[1].Array);
        ReadOnlySpan<decimal> aEqDec = arena.GetSlice(args[2].Array);
        ReadOnlySpan<decimal> bEqDec = arena.GetSlice(args[3].Array);
        ReadOnlySpan<decimal> lbDec = arena.GetSlice(args[4].Array);
        ReadOnlySpan<decimal> ubDec = arena.GetSlice(args[5].Array);

        int n = cDec.Length;
        int mEq = bEqDec.Length;
        if (n == 0 || mEq == 0)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        if (n > DslLinearAlgebraMath.MaxMatrixDim ||
            mEq > n ||
            hDec.Length != n * n ||
            aEqDec.Length != mEq * n ||
            lbDec.Length != n ||
            ubDec.Length != n)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double tol = args.Length >= 7 ? (double)args[6].Scalar : DslTolerance.DefaultTol;
        Span<double> h = stackalloc double[n * n];
        Span<double> c = stackalloc double[n];
        Span<double> aEq = stackalloc double[mEq * n];
        Span<double> bEq = stackalloc double[mEq];
        Span<double> lb = stackalloc double[n];
        Span<double> ub = stackalloc double[n];
        Span<double> xOut = stackalloc double[n];
        CopyToDouble(hDec, h);
        CopyToDouble(cDec, c);
        CopyToDouble(aEqDec, aEq);
        CopyToDouble(bEqDec, bEq);
        CopyToDouble(lbDec, lb);
        CopyToDouble(ubDec, ub);

        MathErrorCode err = DslOptimizationMath.OptQpEq(h, c, aEq, bEq, lb, ub, n, mEq, tol, xOut, ref budget);
        return err != MathErrorCode.None
            ? FailMath(err, position, name)
            : NarrowArrayResult(xOut, position, name, ref arena);
    }
}
