using System;
using System.Buffers;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Evaluator dispatch for Phase 3 scalar matrix projections (<c>det2</c>, <c>det3</c>, <c>solve2_x</c>, <c>solve2_y</c>)
/// and v4 matrix diagnostics, correlation/covariance validation, weighted statistics, and regression/PCA projections.
/// </summary>
internal static partial class CalculatorMatrixFunctions
{
    public static bool TryEvaluate(
        string name,
        int position,
        scoped ReadOnlySpan<decimal> args,
        out CalculatorOutcome outcome)
    {
        switch (name)
        {
            case "det2":
                outcome = CalculatorElementaryFunctions.FromMathResult(
                    DslLinearAlgebraMath.Det2(args[0], args[1], args[2], args[3]),
                    position,
                    name);
                return true;

            case "det3":
                outcome = CalculatorElementaryFunctions.FromMathResult(
                    DslLinearAlgebraMath.Det3(
                        args[0], args[1], args[2],
                        args[3], args[4], args[5],
                        args[6], args[7], args[8]),
                    position,
                    name);
                return true;

            case "solve2_x":
            case "solve2_y":
                MathErrorCode err = DslLinearAlgebraMath.SolveLinearSystem2x2(
                    args[0], args[1], args[2], args[3], args[4], args[5],
                    out decimal x,
                    out decimal y);
                outcome = err == MathErrorCode.None
                    ? CalculatorEvaluator.Ok(name == "solve2_x" ? x : y)
                    : CalculatorElementaryFunctions.FromMathError(err, position, name);
                return true;

            default:
                outcome = default;
                return false;
        }
    }

    public static bool TryEvaluateValue(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena,
        out DslEvalOutcome outcome)
    {
        switch (name)
        {
            case "mat_cond":
            case "mat_rcond":
                outcome = EvaluateConditionNumber(name, position, args, ref budget, in arena, reciprocal: name == "mat_rcond");
                return true;

            case "mat_validate_corr":
            case "mat_is_corr":
                outcome = EvaluateValidateCorr(name, position, args, ref budget, in arena, asBool: name == "mat_is_corr");
                return true;

            case "mat_nearest_corr":
                outcome = EvaluateNearestCorr(name, position, args, ref budget, ref arena);
                return true;

            case "mat_validate_cov":
                outcome = EvaluateValidateCov(name, position, args, ref budget, in arena);
                return true;

            case "mat_cov_to_corr":
                outcome = EvaluateCovToCorr(name, position, args, ref budget, ref arena);
                return true;

            case "mat_cov_cols":
                outcome = EvaluateCovCols(name, position, args, ref budget, ref arena);
                return true;

            case "mat_corr_cols":
                outcome = EvaluateCorrCols(name, position, args, ref budget, ref arena);
                return true;

            case "weighted_mean":
            case "weighted_var":
                outcome = EvaluateWeightedStat(name, position, args, in arena, isVariance: name == "weighted_var");
                return true;

            case "mahalanobis":
                outcome = EvaluateMahalanobis(name, position, args, ref budget, in arena);
                return true;

            case "ols_fit":
                outcome = EvaluateLinearFit(name, position, args, isRidge: false, ref budget, ref arena);
                return true;

            case "ridge_fit":
                outcome = EvaluateLinearFit(name, position, args, isRidge: true, ref budget, ref arena);
                return true;

            case "ols_predict":
                outcome = EvaluateOlsPredict(name, position, args, in arena);
                return true;

            case "wls_fit":
                outcome = EvaluateWlsFit(name, position, args, ref budget, ref arena);
                return true;

            case "wls_predict":
                outcome = EvaluateOlsPredict(name, position, args, in arena);
                return true;

            case "wls_stats":
                outcome = EvaluateWlsStats(name, position, args, ref budget, ref arena);
                return true;

            case "reg_exp_fit":
            case "reg_log_fit":
            case "reg_pow_fit":
                outcome = EvaluateTransformedRegression(name, position, args, ref budget, ref arena);
                return true;

            case "reg_logistic_fit":
                outcome = EvaluateLogisticFit(name, position, args, ref budget, ref arena);
                return true;

            case "poly_project":
                outcome = EvaluatePolyProject(name, position, args, ref budget, in arena);
                return true;

            case "pca_project":
                outcome = EvaluatePcaProject(name, position, args, ref budget, ref arena);
                return true;

            default:
                return TryEvaluateGeneralLinearAlgebra(name, position, args, ref budget, ref arena, out outcome);
        }
    }

    private static DslEvalOutcome EvaluateConditionNumber(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena,
        bool reciprocal)
    {
        if (!args[0].IsArray || args[1].IsArray || args[2].IsArray || (args.Length == 4 && args[3].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (matrixArray, rows, cols[, normKind]).", name);
        }

        int maxDim = GetMaxMatrixDim(in arena);
        if (!DslMathValidation.TryReadInt32InRange(args[1].Scalar, 1, maxDim, out int rows) ||
            !DslMathValidation.TryReadInt32InRange(args[2].Scalar, 1, maxDim, out int cols))
        {
            return FailAxis(MathErrorCode.DimensionMismatch, position, name, in arena, args[1], args[2]);
        }

        int normKind = 2;
        if (args.Length == 4)
        {
            if (!DslMathValidation.TryReadInt32InRange(args[3].Scalar, 1, 3, out normKind))
            {
                return FailMath(MathErrorCode.DomainError, position, name);
            }
        }

        ReadOnlySpan<decimal> src = arena.GetSlice(args[0].Array);
        long countLong = (long)rows * cols;
        if (countLong > arena.EffectiveMaxArrayLength || src.Length != countLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, rows, cols);
        }

        int count = (int)countLong;
        double[]? rented = count <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent(count);
        Span<double> buf = rented is null ? stackalloc double[count] : rented.AsSpan(0, count);
        try
        {
            CopyToDouble(src, buf);
            MathResult<double> res = reciprocal
                ? DslLargeLinearAlgebraMath.MatRCond(buf, rows, cols, ref budget, normKind, maxDim)
                : DslLargeLinearAlgebraMath.MatCond(buf, rows, cols, ref budget, normKind, maxDim);
            return NarrowScalarResult(res, position, name);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateValidateCorr(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena,
        bool asBool)
    {
        if (!args[0].IsArray ||
            (args.Length >= 2 && args[1].IsArray) ||
            (args.Length >= 3 && args[2].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (corrArray[, tol[, requirePd]]).", name);
        }

        int maxDim = GetMaxMatrixDim(in arena);
        ReadOnlySpan<decimal> src = arena.GetSlice(args[0].Array);
        if (!TryInferSquareDim(src.Length, 2, maxDim, out int n))
        {
            var failure = FailMath(MathErrorCode.DimensionMismatch, position, name);
            return TryInferSquareDim(src.Length, 2, int.MaxValue, out int requested)
                ? WithShapeIfExceeded(failure, in arena, requested, requested)
                : failure;
        }

        double tol = args.Length >= 2 ? (double)args[1].Scalar : DslLinearAlgebraMath.DefaultMatrixTolerance;
        bool requirePd = false;
        if (asBool && args.Length >= 3 && !TryReadBoolBit(args[2].Scalar, out requirePd))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        double[]? rented = src.Length <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent(src.Length);
        Span<double> buf = rented is null ? stackalloc double[src.Length] : rented.AsSpan(0, src.Length);
        try
        {
            CopyToDouble(src, buf);

            if (asBool)
            {
                MathResult<bool> boolRes = DslLargeLinearAlgebraMath.MatIsCorr(buf, n, n, tol, ref budget, requirePd, maxDim);
                return boolRes.IsOk
                    ? DslEvalOutcome.Ok(boolRes.Value ? 1m : 0m)
                    : FailMath(boolRes.Error, position, name);
            }

            MathErrorCode err = DslLargeLinearAlgebraMath.MatValidateCorr(buf, n, n, tol, out MatrixValidationFlags flags, ref budget, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            return DslEvalOutcome.Ok((ushort)flags);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateNearestCorr(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || (args.Length == 2 && args[1].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (corrArray[, tol]).", name);
        }

        int maxDim = GetMaxMatrixDim(in arena);
        ReadOnlySpan<decimal> src = arena.GetSlice(args[0].Array);
        if (!TryInferSquareDim(src.Length, 2, maxDim, out int n))
        {
            var failure = FailMath(MathErrorCode.DimensionMismatch, position, name);
            return TryInferSquareDim(src.Length, 2, int.MaxValue, out int requested)
                ? WithShapeIfExceeded(failure, in arena, requested, requested)
                : failure;
        }

        double tol = args.Length == 2 ? (double)args[1].Scalar : DslLinearAlgebraMath.DefaultMatrixTolerance;
        if (n > DslLinearAlgebraMath.MaxMatrixDim)
        {
            long estOps = Math.Max(1L, (long)n * n * n);
            if (!HasRemainingOpsFor(in budget, estOps))
            {
                budget.TryConsumeOps(estOps);
                return FailMath(MathErrorCode.BudgetExceeded, position, name);
            }
        }

        long total = (long)src.Length * 2L;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> buf = work.Slice(0, src.Length);
            Span<double> outBuf = work.Slice(src.Length, src.Length);
            CopyToDouble(src, buf);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatNearestCorr(buf, n, outBuf, ref budget, tol, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            return NarrowArrayResult(outBuf, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateValidateCov(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!args[0].IsArray || (args.Length >= 2 && args[1].IsArray) || (args.Length == 3 && args[2].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (covArray[, requirePd, tol]).", name);
        }

        int maxDim = GetMaxMatrixDim(in arena);
        ReadOnlySpan<decimal> src = arena.GetSlice(args[0].Array);
        if (!TryInferSquareDim(src.Length, 1, maxDim, out int n))
        {
            var failure = FailMath(MathErrorCode.DimensionMismatch, position, name);
            return TryInferSquareDim(src.Length, 1, int.MaxValue, out int requested)
                ? WithShapeIfExceeded(failure, in arena, requested, requested)
                : failure;
        }

        bool requirePd = false;
        if (args.Length >= 2)
        {
            if (!TryReadBoolBit(args[1].Scalar, out requirePd))
            {
                return FailMath(MathErrorCode.DomainError, position, name);
            }
        }

        double tol = args.Length == 3 ? (double)args[2].Scalar : DslLinearAlgebraMath.DefaultMatrixTolerance;
        double[]? rented = src.Length <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent(src.Length);
        Span<double> buf = rented is null ? stackalloc double[src.Length] : rented.AsSpan(0, src.Length);
        try
        {
            CopyToDouble(src, buf);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatValidateCov(buf, n, n, requirePd, tol, out MatrixValidationFlags flags, ref budget, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            return DslEvalOutcome.Ok((ushort)flags);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateCovToCorr(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects a square covariance array.", name);
        }

        int maxDim = GetMaxMatrixDim(in arena);
        ReadOnlySpan<decimal> src = arena.GetSlice(args[0].Array);
        if (!TryInferSquareDim(src.Length, 1, maxDim, out int n))
        {
            var failure = FailMath(MathErrorCode.DimensionMismatch, position, name);
            return TryInferSquareDim(src.Length, 1, int.MaxValue, out int requested)
                ? WithShapeIfExceeded(failure, in arena, requested, requested)
                : failure;
        }

        long total = (long)src.Length * 2L;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> buf = work.Slice(0, src.Length);
            Span<double> outBuf = work.Slice(src.Length, src.Length);
            CopyToDouble(src, buf);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatCovToCorr(buf, n, outBuf, ref budget, maxDim);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            return NarrowArrayResult(outBuf, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateCovCols(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || args[1].IsArray || args[2].IsArray || (args.Length >= 4 && args[3].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (X, rows, cols[, ddof]).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(args[1].Scalar, 1, int.MaxValue, out int rows) ||
            !DslMathValidation.TryReadInt32InRange(args[2].Scalar, 1, int.MaxValue, out int cols))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        int ddof = 1;
        if (args.Length >= 4 && !DslMathValidation.TryReadInt32InRange(args[3].Scalar, 0, 1, out ddof))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        int maxArrayLen = arena.EffectiveMaxArrayLength;
        int maxCols = GetMaxMatrixDim(in arena);
        long inLenLong = (long)rows * cols;
        long outLenLong = (long)cols * cols;
        ReadOnlySpan<decimal> src = arena.GetSlice(args[0].Array);
        if (cols > maxCols ||
            inLenLong > maxArrayLen ||
            outLenLong > maxArrayLen ||
            src.Length != inLenLong)
        {
            var failure = FailMath(MathErrorCode.DimensionMismatch, position, name);
            // Observations (rows) are not variables and have no per-axis guard here.
            if (cols > maxCols || inLenLong > maxArrayLen) return WithShapeIfExceeded(failure, in arena, rows, cols);
            return outLenLong > maxArrayLen ? WithShapeIfExceeded(failure, in arena, cols, cols) : failure;
        }

        if (rows <= ddof)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        // Pre-allocation O(T * K^2 / 2) budget check occurs inside MatCovCols before renting scratch buffers,
        // so check total buffer length and also avoid copying decimal->double if budget already fails.
        long opCount = (long)rows * cols * (cols + 1) / 2L;
        if (!budget.TryConsumeOps(opCount))
        {
            return FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        int inLen = (int)inLenLong;
        int outLen = (int)outLenLong;
        long total = inLenLong + outLenLong;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> xBuf = work.Slice(0, inLen);
            Span<double> outBuf = work.Slice(inLen, outLen);
            CopyToDouble(src, xBuf);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatCovCols(xBuf, rows, cols, ddof, outBuf, ref budget, chargeBudget: false);
            return err != MathErrorCode.None
                ? FailMath(err, position, name)
                : NarrowArrayResult(outBuf, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateCorrCols(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || args[1].IsArray || args[2].IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (X, rows, cols).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(args[1].Scalar, 1, int.MaxValue, out int rows) ||
            !DslMathValidation.TryReadInt32InRange(args[2].Scalar, 1, int.MaxValue, out int cols))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        int maxArrayLen = arena.EffectiveMaxArrayLength;
        int maxCols = GetMaxMatrixDim(in arena);
        long inLenLong = (long)rows * cols;
        long outLenLong = (long)cols * cols;
        ReadOnlySpan<decimal> src = arena.GetSlice(args[0].Array);
        if (cols > maxCols ||
            inLenLong > maxArrayLen ||
            outLenLong > maxArrayLen ||
            src.Length != inLenLong)
        {
            var failure = FailMath(MathErrorCode.DimensionMismatch, position, name);
            // Observations (rows) are not variables and have no per-axis guard here.
            if (cols > maxCols || inLenLong > maxArrayLen) return WithShapeIfExceeded(failure, in arena, rows, cols);
            return outLenLong > maxArrayLen ? WithShapeIfExceeded(failure, in arena, cols, cols) : failure;
        }

        if (rows < 2)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        long opCount = (long)rows * cols * (cols + 1) / 2L;
        if (!budget.TryConsumeOps(opCount))
        {
            return FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        int inLen = (int)inLenLong;
        int outLen = (int)outLenLong;
        long total = inLenLong + outLenLong;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> xBuf = work.Slice(0, inLen);
            Span<double> outBuf = work.Slice(inLen, outLen);
            CopyToDouble(src, xBuf);

            MathErrorCode err = DslLargeLinearAlgebraMath.MatCorrCols(xBuf, rows, cols, outBuf, ref budget, chargeBudget: false);
            return err != MathErrorCode.None
                ? FailMath(err, position, name)
                : NarrowArrayResult(outBuf, position, name, ref arena);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateWeightedStat(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        in DslArrayArena arena,
        bool isVariance)
    {
        if (!args[0].IsArray || !args[1].IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (weightsArray, valuesArray).", name);
        }

        ReadOnlySpan<decimal> w = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> x = arena.GetSlice(args[1].Array);
        int maxObs = arena.EffectiveMaxArrayLength;
        MathResult<decimal> res = isVariance
            ? DslRegressionMath.WeightedVariance(w, x, maxObs)
            : DslRegressionMath.WeightedMean(w, x, maxObs);
        return CalculatorArrayFunctions.ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
    }

    internal static int GetMaxFeatures(in DslArrayArena arena)
        => arena.ExpansionMode == DslExpansionMode.ProfileExpanded
            ? arena.EffectiveMaxArrayLength
            : DslRegressionMath.MaxFeatures;

    private static DslEvalOutcome EvaluateMahalanobis(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || !args[2].IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (xArray, muArray, covInvArray).", name);
        }

        ReadOnlySpan<decimal> xDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> muDec = arena.GetSlice(args[1].Array);
        ReadOnlySpan<decimal> covInvDec = arena.GetSlice(args[2].Array);
        int maxDim = GetMaxMatrixDim(in arena);
        int p = xDec.Length;
        long ppLong = (long)p * p;
        if (p < 1 || p > maxDim || ppLong > arena.EffectiveMaxArrayLength || muDec.Length != p || covInvDec.Length != ppLong)
        {
            return WithShapeIfExceeded(FailMath(MathErrorCode.DimensionMismatch, position, name), in arena, p, p);
        }

        int pp = (int)ppLong;
        long total = (p * 2L) + ppLong;
        if (total > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rented = total <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent((int)total);
        Span<double> work = rented is null ? stackalloc double[(int)total] : rented.AsSpan(0, (int)total);
        try
        {
            Span<double> x = work.Slice(0, p);
            Span<double> mu = work.Slice(p, p);
            Span<double> covInv = work.Slice(p * 2, pp);
            CopyToDouble(xDec, x);
            CopyToDouble(muDec, mu);
            CopyToDouble(covInvDec, covInv);

            MathResult<double> res = DslRegressionMath.Mahalanobis(x, mu, covInv, p, ref budget, maxDim);
            return NarrowScalarResult(res, position, name);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluateLinearFit(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        bool isRidge,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || (isRidge && args[2].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects array design matrix X and target vector y.", name);
        }

        ReadOnlySpan<decimal> xDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> yDec = arena.GetSlice(args[1].Array);
        int n = yDec.Length;
        if (n < 1 || xDec.Length == 0 || xDec.Length % n != 0)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int p = xDec.Length / n;
        int maxFeatures = GetMaxFeatures(in arena);
        if (p < 1 || p > maxFeatures)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rentedX = null;
        double[]? rentedY = null;
        double[]? rentedBeta = null;
        Span<double> xBuf = xDec.Length <= MathBufferLimits.StackAllocThreshold ? stackalloc double[xDec.Length] : default;
        Span<double> yBuf = n <= MathBufferLimits.StackAllocThreshold ? stackalloc double[n] : default;
        Span<double> beta = (p + 1) <= MathBufferLimits.StackAllocThreshold ? stackalloc double[p + 1] : default;

        try
        {
            if (xDec.Length > MathBufferLimits.StackAllocThreshold)
            {
                rentedX = LargeBufferPool<double>.Rent(xDec.Length);
                xBuf = rentedX.AsSpan(0, xDec.Length);
            }

            if (n > MathBufferLimits.StackAllocThreshold)
            {
                rentedY = LargeBufferPool<double>.Rent(n);
                yBuf = rentedY.AsSpan(0, n);
            }

            if (p + 1 > MathBufferLimits.StackAllocThreshold)
            {
                rentedBeta = LargeBufferPool<double>.Rent(p + 1);
                beta = rentedBeta.AsSpan(0, p + 1);
            }

            CopyToDouble(xDec, xBuf);
            CopyToDouble(yDec, yBuf);

            int maxObs = arena.EffectiveMaxArrayLength;
            MathErrorCode err = isRidge
                ? DslRegressionMath.RidgeFit(xBuf, n, p, yBuf, (double)args[2].Scalar, beta, ref budget, maxObs, maxFeatures)
                : DslRegressionMath.OlsFit(xBuf, n, p, yBuf, beta, ref budget, maxObs, maxFeatures);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            return NarrowArrayResult(beta, position, name, ref arena);
        }
        finally
        {
            if (rentedX is not null) LargeBufferPool<double>.Return(rentedX);
            if (rentedY is not null) LargeBufferPool<double>.Return(rentedY);
            if (rentedBeta is not null) LargeBufferPool<double>.Return(rentedBeta);
        }
    }

    private static DslEvalOutcome EvaluateOlsPredict(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        in DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (xNewArray, betaArray).", name);
        }

        ReadOnlySpan<decimal> xNew = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> beta = arena.GetSlice(args[1].Array);
        int maxFeatures = GetMaxFeatures(in arena);
        return CalculatorArrayFunctions.ToEvalOutcome(
            CalculatorElementaryFunctions.FromMathResult(DslRegressionMath.OlsPredict(xNew, beta, maxFeatures), position, name));
    }

    private static DslEvalOutcome EvaluatePolyProject(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!args[0].IsArray || args[1].IsArray || args[2].IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (seriesArray, degree, horizon).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(args[1].Scalar, 1, DslRegressionMath.MaxPolyDegree, out int deg) ||
            !DslMathValidation.TryReadInt32InRange(args[2].Scalar, 0, DslRegressionMath.MaxPolyHorizon, out int horizon))
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> src = arena.GetSlice(args[0].Array);
        if (src.Length < deg + 2)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        int n = src.Length;
        double[]? rented = n <= MathBufferLimits.StackAllocThreshold ? null : LargeBufferPool<double>.Rent(n);
        Span<double> buf = rented is null ? stackalloc double[n] : rented.AsSpan(0, n);
        try
        {
            CopyToDouble(src, buf);
            MathResult<double> res = DslRegressionMath.PolyProject(buf, deg, horizon, ref budget, arena.EffectiveMaxArrayLength);
            return NarrowScalarResult(res, position, name);
        }
        finally
        {
            if (rented is not null) LargeBufferPool<double>.Return(rented);
        }
    }

    private static DslEvalOutcome EvaluatePcaProject(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || args[1].IsArray || args[2].IsArray || args[3].IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (matrixArray, nRows, nCols, k).", name);
        }

        int maxObs = arena.EffectiveMaxArrayLength;
        int maxFeatures = GetMaxFeatures(in arena);
        if (!DslMathValidation.TryReadInt32InRange(args[1].Scalar, 1, maxObs, out int nRows) ||
            !DslMathValidation.TryReadInt32InRange(args[2].Scalar, 1, maxFeatures, out int nCols) ||
            !DslMathValidation.TryReadInt32InRange(args[3].Scalar, 1, nCols, out int k))
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        if (nRows < 2)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> src = arena.GetSlice(args[0].Array);
        if (src.Length != (long)nRows * nCols || (long)nCols * nCols > maxObs)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        long outLenLong = (long)nRows * k;
        if (outLenLong > maxObs)
        {
            return FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        int outLen = (int)outLenLong;
        double[]? rentedX = null;
        double[]? rentedZ = null;
        Span<double> xBuf = src.Length <= MathBufferLimits.StackAllocThreshold ? stackalloc double[src.Length] : default;
        Span<double> zBuf = outLen <= MathBufferLimits.StackAllocThreshold ? stackalloc double[outLen] : default;

        try
        {
            if (src.Length > MathBufferLimits.StackAllocThreshold)
            {
                rentedX = LargeBufferPool<double>.Rent(src.Length);
                xBuf = rentedX.AsSpan(0, src.Length);
            }

            if (outLen > MathBufferLimits.StackAllocThreshold)
            {
                rentedZ = LargeBufferPool<double>.Rent(outLen);
                zBuf = rentedZ.AsSpan(0, outLen);
            }

            CopyToDouble(src, xBuf);
            MathErrorCode err = DslRegressionMath.PcaProject(xBuf, nRows, nCols, k, zBuf, ref budget, maxObs, maxFeatures);
            if (err != MathErrorCode.None)
            {
                return FailMath(err, position, name);
            }

            return NarrowArrayResult(zBuf, position, name, ref arena);
        }
        finally
        {
            if (rentedX is not null) LargeBufferPool<double>.Return(rentedX);
            if (rentedZ is not null) LargeBufferPool<double>.Return(rentedZ);
        }
    }

    internal static void CopyToDouble(scoped ReadOnlySpan<decimal> src, scoped Span<double> dst)
    {
        for (int i = 0; i < src.Length; i++)
        {
            dst[i] = (double)src[i];
        }
    }

    internal static DslEvalOutcome NarrowScalarResult(MathResult<double> raw, int position, string name)
    {
        if (!raw.IsOk)
        {
            return FailMath(raw.Error, position, name);
        }

        return CalculatorArrayFunctions.ToEvalOutcome(
            CalculatorElementaryFunctions.FromMathResult(DslElementaryMath.NarrowDouble(raw.Value), position, name));
    }

    internal static DslEvalOutcome NarrowArrayResult(scoped ReadOnlySpan<double> raw, int position, string name, ref DslArrayArena arena)
    {
        int savedCursor = arena.Cursor;
        if (!arena.TryAllocate(raw.Length, out DslArrayHandle handle, out Span<decimal> dst))
        {
            return FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        for (int i = 0; i < raw.Length; i++)
        {
            MathResult<decimal> narrowed = DslElementaryMath.NarrowDouble(raw[i]);
            if (!narrowed.IsOk)
            {
                arena.RestoreCursor(savedCursor);
                return FailMath(narrowed.Error, position, name);
            }

            dst[i] = narrowed.Value;
        }

        return DslEvalOutcome.OkArray(handle);
    }

    internal static DslEvalOutcome FailMath(MathErrorCode error, int position, string name)
        => CalculatorArrayFunctions.ToEvalOutcome(CalculatorElementaryFunctions.FromMathError(error, position, name));

    private static bool TryInferSquareDim(int length, int minN, int maxN, out int n)
    {
        long minLen = (long)minN * minN;
        long maxLen = (long)maxN * maxN;
        if (length < minLen || length > maxLen)
        {
            n = 0;
            return false;
        }

        int root = (int)Math.Round(Math.Sqrt(length));
        if ((long)root * root != length || root < minN || root > maxN)
        {
            n = 0;
            return false;
        }

        n = root;
        return true;
    }

    private static bool TryReadBoolBit(decimal value, out bool flag)
    {
        if (value == 0m)
        {
            flag = false;
            return true;
        }

        if (value == 1m)
        {
            flag = true;
            return true;
        }

        flag = false;
        return false;
    }

    private static DslEvalOutcome EvaluateWlsFit(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || !args[2].IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (X, y, w) 1D arrays.", name);
        }

        ReadOnlySpan<decimal> xDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> yDec = arena.GetSlice(args[1].Array);
        ReadOnlySpan<decimal> wDec = arena.GetSlice(args[2].Array);
        int n = yDec.Length;
        if (n < 1 || xDec.Length == 0 || xDec.Length % n != 0 || wDec.Length != n)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int p = xDec.Length / n;
        int maxFeatures = GetMaxFeatures(in arena);
        if (p < 1 || p > maxFeatures)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rentedX = null;
        double[]? rentedY = null;
        double[]? rentedW = null;
        double[]? rentedBeta = null;
        Span<double> xBuf = xDec.Length <= MathBufferLimits.StackAllocThreshold ? stackalloc double[xDec.Length] : default;
        Span<double> yBuf = n <= MathBufferLimits.StackAllocThreshold ? stackalloc double[n] : default;
        Span<double> wBuf = n <= MathBufferLimits.StackAllocThreshold ? stackalloc double[n] : default;
        Span<double> beta = (p + 1) <= MathBufferLimits.StackAllocThreshold ? stackalloc double[p + 1] : default;

        try
        {
            if (xDec.Length > MathBufferLimits.StackAllocThreshold)
            {
                rentedX = LargeBufferPool<double>.Rent(xDec.Length);
                xBuf = rentedX.AsSpan(0, xDec.Length);
            }

            if (n > MathBufferLimits.StackAllocThreshold)
            {
                rentedY = LargeBufferPool<double>.Rent(n);
                yBuf = rentedY.AsSpan(0, n);
                rentedW = LargeBufferPool<double>.Rent(n);
                wBuf = rentedW.AsSpan(0, n);
            }

            if (p + 1 > MathBufferLimits.StackAllocThreshold)
            {
                rentedBeta = LargeBufferPool<double>.Rent(p + 1);
                beta = rentedBeta.AsSpan(0, p + 1);
            }

            CopyToDouble(xDec, xBuf);
            CopyToDouble(yDec, yBuf);
            CopyToDouble(wDec, wBuf);

            MathErrorCode err = DslRegressionMath.WlsFit(xBuf, n, p, yBuf, wBuf, beta, ref budget, arena.EffectiveMaxArrayLength, maxFeatures);
            return err == MathErrorCode.None
                ? NarrowArrayResult(beta, position, name, ref arena)
                : FailMath(err, position, name);
        }
        finally
        {
            if (rentedX is not null) LargeBufferPool<double>.Return(rentedX);
            if (rentedY is not null) LargeBufferPool<double>.Return(rentedY);
            if (rentedW is not null) LargeBufferPool<double>.Return(rentedW);
            if (rentedBeta is not null) LargeBufferPool<double>.Return(rentedBeta);
        }
    }

    private static DslEvalOutcome EvaluateWlsStats(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        bool hasWeights = args.Length >= 4;
        if (!args[0].IsArray || !args[1].IsArray || !args[2].IsArray || (hasWeights && !args[3].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (X, y, beta[, w]) 1D arrays.", name);
        }

        ReadOnlySpan<decimal> xDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> yDec = arena.GetSlice(args[1].Array);
        ReadOnlySpan<decimal> betaDec = arena.GetSlice(args[2].Array);
        ReadOnlySpan<decimal> wDec = hasWeights ? arena.GetSlice(args[3].Array) : ReadOnlySpan<decimal>.Empty;

        int n = yDec.Length;
        if (n < 1 || xDec.Length == 0 || xDec.Length % n != 0 || (hasWeights && wDec.Length != n))
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int p = xDec.Length / n;
        int maxFeatures = GetMaxFeatures(in arena);
        if (p < 1 || p > maxFeatures || betaDec.Length != p + 1)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double[]? rentedX = null;
        double[]? rentedY = null;
        double[]? rentedW = null;
        double[]? rentedBeta = null;
        Span<double> xBuf = xDec.Length <= MathBufferLimits.StackAllocThreshold ? stackalloc double[xDec.Length] : default;
        Span<double> yBuf = n <= MathBufferLimits.StackAllocThreshold ? stackalloc double[n] : default;
        Span<double> wBuf = hasWeights && n <= MathBufferLimits.StackAllocThreshold ? stackalloc double[n] : default;
        Span<double> betaBuf = (p + 1) <= MathBufferLimits.StackAllocThreshold ? stackalloc double[p + 1] : default;

        try
        {
            if (xDec.Length > MathBufferLimits.StackAllocThreshold)
            {
                rentedX = LargeBufferPool<double>.Rent(xDec.Length);
                xBuf = rentedX.AsSpan(0, xDec.Length);
            }

            if (n > MathBufferLimits.StackAllocThreshold)
            {
                rentedY = LargeBufferPool<double>.Rent(n);
                yBuf = rentedY.AsSpan(0, n);
                if (hasWeights)
                {
                    rentedW = LargeBufferPool<double>.Rent(n);
                    wBuf = rentedW.AsSpan(0, n);
                }
            }

            if (p + 1 > MathBufferLimits.StackAllocThreshold)
            {
                rentedBeta = LargeBufferPool<double>.Rent(p + 1);
                betaBuf = rentedBeta.AsSpan(0, p + 1);
            }

            CopyToDouble(xDec, xBuf);
            CopyToDouble(yDec, yBuf);
            CopyToDouble(betaDec, betaBuf);
            if (hasWeights)
            {
                CopyToDouble(wDec, wBuf);
            }

            Span<double> output = stackalloc double[5];
            MathErrorCode err = DslRegressionMath.WlsStats(xBuf, n, p, yBuf, betaBuf, wBuf, hasWeights, output, ref budget, arena.EffectiveMaxArrayLength, maxFeatures);
            return err == MathErrorCode.None
                ? NarrowArrayResult(output, position, name, ref arena)
                : FailMath(err, position, name);
        }
        finally
        {
            if (rentedX is not null) LargeBufferPool<double>.Return(rentedX);
            if (rentedY is not null) LargeBufferPool<double>.Return(rentedY);
            if (rentedW is not null) LargeBufferPool<double>.Return(rentedW);
            if (rentedBeta is not null) LargeBufferPool<double>.Return(rentedBeta);
        }
    }

    private static DslEvalOutcome EvaluateTransformedRegression(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        bool hasWeights = args.Length >= 3;
        if (!args[0].IsArray || !args[1].IsArray || (hasWeights && !args[2].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (x, y[, w]) 1D arrays.", name);
        }

        ReadOnlySpan<decimal> xDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> yDec = arena.GetSlice(args[1].Array);
        ReadOnlySpan<decimal> wDec = hasWeights ? arena.GetSlice(args[2].Array) : ReadOnlySpan<decimal>.Empty;

        int n = xDec.Length;
        if (yDec.Length != n || (hasWeights && wDec.Length != n))
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int maxObs = arena.EffectiveMaxArrayLength;
        if (n < 3 || n > maxObs)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        long neededLong = hasWeights ? (long)n * 3L : (long)n * 2L;
        if (neededLong > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int needed = (int)neededLong;
        double[]? rented = needed <= MathBufferLimits.StackAllocThreshold
            ? null
            : LargeBufferPool<double>.Rent(needed);
        Span<double> work = rented is null
            ? stackalloc double[needed]
            : rented.AsSpan(0, needed);
        try
        {
            Span<double> xBuf = work.Slice(0, n);
            Span<double> yBuf = work.Slice(n, n);
            Span<double> wBuf = hasWeights ? work.Slice(n * 2, n) : default;
            CopyToDouble(xDec, xBuf);
            CopyToDouble(yDec, yBuf);
            if (hasWeights)
            {
                CopyToDouble(wDec, wBuf);
            }

            Span<double> output = stackalloc double[3];
            MathErrorCode err = name switch
            {
                "reg_exp_fit" => DslRegressionMath.RegExpFit(xBuf, yBuf, wBuf, hasWeights, output, ref budget, maxObs),
                "reg_log_fit" => DslRegressionMath.RegLogFit(xBuf, yBuf, wBuf, hasWeights, output, ref budget, maxObs),
                _ => DslRegressionMath.RegPowFit(xBuf, yBuf, wBuf, hasWeights, output, ref budget, maxObs),
            };

            return err == MathErrorCode.None
                ? NarrowArrayResult(output, position, name, ref arena)
                : FailMath(err, position, name);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvaluateLogisticFit(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || (args.Length >= 3 && args[2].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' expects (x, y[, tol]).", name);
        }

        ReadOnlySpan<decimal> xDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> yDec = arena.GetSlice(args[1].Array);
        if (xDec.Length != yDec.Length)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int n = xDec.Length;
        int maxObs = arena.EffectiveMaxArrayLength;
        if (n < 3 || n > maxObs)
        {
            return FailMath(MathErrorCode.DomainError, position, name);
        }

        double tol = args.Length >= 3 ? (double)args[2].Scalar : DslTolerance.DefaultTol;
        long neededLong = (long)n * 2L;
        if (neededLong > int.MaxValue)
        {
            return FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int needed = (int)neededLong;
        double[]? rented = needed <= MathBufferLimits.StackAllocThreshold
            ? null
            : LargeBufferPool<double>.Rent(needed);
        Span<double> work = rented is null
            ? stackalloc double[needed]
            : rented.AsSpan(0, needed);
        try
        {
            Span<double> xBuf = work.Slice(0, n);
            Span<double> yBuf = work.Slice(n, n);
            CopyToDouble(xDec, xBuf);
            CopyToDouble(yDec, yBuf);

            Span<double> output = stackalloc double[3];
            MathErrorCode err = DslRegressionMath.RegLogisticFit(xBuf, yBuf, tol, output, ref budget, maxObs);
            return err == MathErrorCode.None
                ? NarrowArrayResult(output, position, name, ref arena)
                : FailMath(err, position, name);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }
}
