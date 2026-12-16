using System;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Evaluator dispatch for DSL v12 non-higher-order mathematical functions (26 functions across
/// Linear Algebra, Calculus, Statistics/Regression, Optimization/Portfolio, and Discrete Math).
/// </summary>
internal static partial class CalculatorArrayFunctions
{
    private const int DefaultLassoMaxIter = 1000;

    /// <summary>Dispatches DSL v12 non-higher-order functions by name.</summary>
    public static bool TryEvaluateV12(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena,
        out DslEvalOutcome outcome)
    {
        switch (name)
        {
            // ---- Linear Algebra (4) ----
            case "mat_cov_shrink_lw":
                outcome = EvalMatCovShrinkLw(position, name, args[0], args[1], args[2], ref budget, ref arena);
                return true;

            case "mat_sqrtm":
                outcome = EvalMatSqrtm(position, name, args[0], args[1], ref budget, ref arena);
                return true;

            case "mat_logm":
                outcome = EvalMatLogm(position, name, args[0], args[1], ref budget, ref arena);
                return true;

            case "mat_geig_sym_vals":
                outcome = EvalMatGeigSymVals(position, name, args[0], args[1], args[2], ref budget, ref arena);
                return true;

            // ---- Calculus & Signal Processing (3 non-higher-order) ----
            case "calc_arr_trapz":
                outcome = EvalCalcArrTrapz(position, name, args, ref budget, in arena);
                return true;

            case "calc_arr_cumtrapz":
                outcome = EvalCalcArrCumtrapz(position, name, args, ref budget, ref arena);
                return true;

            case "calc_savgol":
                outcome = EvalCalcSavgol(position, name, args[0], args[1], args[2], ref budget, ref arena);
                return true;

            // ---- Statistics, Probability & Regression (10) ----
            case "stat_psr":
                outcome = EvalStatPsr(position, name, args, ref budget, in arena);
                return true;

            case "stat_beta_down":
                outcome = EvalStatBetaDown(position, name, args[0], args[1], ref budget, in arena);
                return true;

            case "stat_beta_up":
                outcome = EvalStatBetaUp(position, name, args[0], args[1], ref budget, in arena);
                return true;

            case "stat_dcc_corr":
                outcome = EvalStatDccCorr(position, name, args[0], args[1], ref budget, in arena);
                return true;

            case "stat_matrix_profile":
                outcome = EvalStatMatrixProfile(position, name, args, ref budget, ref arena);
                return true;

            case "stat_frechet_dist":
                outcome = EvalStatFrechetDist(position, name, args[0], args[1], ref budget, in arena);
                return true;

            case "stat_copula_t_cdf":
                outcome = EvalStatCopulaTCdf(position, name, args[0], args[1], args[2], args[3], ref budget);
                return true;

            case "stat_copula_clayton_cdf":
                outcome = EvalStatCopulaClaytonCdf(position, name, args[0], args[1], args[2]);
                return true;

            case "stat_wasserstein_1d":
                outcome = EvalStatWasserstein1d(position, name, args[0], args[1], ref budget, in arena);
                return true;

            case "reg_lasso_fit":
                outcome = EvalRegLassoFit(position, name, args, ref budget, ref arena);
                return true;

            // ---- Optimization & Portfolio (3 non-higher-order) ----
            case "opt_qp_ineq":
                outcome = EvalOptQpIneq(position, name, args, ref budget, ref arena);
                return true;

            case "port_risk_parity":
                outcome = EvalPortRiskParity(position, name, args, ref budget, ref arena);
                return true;

            case "port_max_sharpe":
                outcome = EvalPortMaxSharpe(position, name, args, ref budget, ref arena);
                return true;

            // ---- Discrete Math & Graph Algorithms (6) ----
            case "graph_mst_weight":
                outcome = EvalGraphMstWeight(position, name, args[0], args[1], ref budget, in arena);
                return true;

            case "graph_mst_edges":
                outcome = EvalGraphMstEdges(position, name, args[0], args[1], ref budget, ref arena);
                return true;

            case "graph_shortest_path":
                outcome = EvalGraphShortestPath(position, name, args[0], args[1], args[2], ref budget, ref arena);
                return true;

            case "graph_components":
                outcome = EvalGraphComponents(position, name, args[0], args[1], ref budget, ref arena);
                return true;

            case "dm_ext_gcd":
                outcome = EvalDmExtGcd(position, name, args[0], args[1], ref arena);
                return true;

            case "dm_crt":
                outcome = EvalDmCrt(position, name, args[0], args[1], ref budget, ref arena);
                return true;

            default:
                outcome = default;
                return false;
        }
    }

    // ---- Shared Helpers ----

    private static void CopyDecimalsToDoubles(ReadOnlySpan<decimal> src, Span<double> dst)
    {
        for (int i = 0; i < src.Length; i++)
        {
            dst[i] = (double)src[i];
        }
    }

    private static bool TryReadBoundVector(
        DslValue arg,
        int n,
        in DslArrayArena arena,
        Span<double> dst,
        out MathErrorCode error)
    {
        if (!arg.IsArray)
        {
            double val = (double)arg.Scalar;
            if (!double.IsFinite(val))
            {
                error = MathErrorCode.NonFiniteResult;
                return false;
            }

            dst.Slice(0, n).Fill(val);
            error = MathErrorCode.None;
            return true;
        }

        ReadOnlySpan<decimal> slice = arena.GetSlice(arg.Array);
        if (slice.Length != n)
        {
            error = MathErrorCode.DimensionMismatch;
            return false;
        }

        CopyDecimalsToDoubles(slice, dst);
        error = MathErrorCode.None;
        return true;
    }

    // ---- 1. Linear Algebra ----

    private static DslEvalOutcome EvalMatCovShrinkLw(
        int position,
        string name,
        DslValue xArg,
        DslValue rowsArg,
        DslValue colsArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!xArg.IsArray || rowsArg.IsArray || colsArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (X_array, rows, cols).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(rowsArg.Scalar, 2, arena.EffectiveMaxArrayLength, out int rows) ||
            !DslMathValidation.TryReadInt32InRange(colsArg.Scalar, 1, DslV12MathLimits.MaxSquareArrayMatrixDim, out int cols))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> xDec = arena.GetSlice(xArg.Array);
        if ((long)xDec.Length != (long)rows * cols)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int outLen = cols * cols;
        int totalWork = xDec.Length + outLen;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> xBuf = work.Slice(0, xDec.Length);
            Span<double> outBuf = work.Slice(xDec.Length, outLen);
            CopyDecimalsToDoubles(xDec, xBuf);

            MathErrorCode err = DslLinearAlgebraV12Math.MatCovShrinkLw(xBuf, rows, cols, outBuf, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(outBuf, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalMatSqrtm(
        int position,
        string name,
        DslValue aArg,
        DslValue nArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!aArg.IsArray || nArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (A_array, n).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(nArg.Scalar, 1, DslV12MathLimits.MaxSquareArrayMatrixDim, out int n))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        ReadOnlySpan<decimal> aDec = arena.GetSlice(aArg.Array);
        int nn = n * n;
        if (aDec.Length != nn)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int totalWork = 2 * nn;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> aBuf = work.Slice(0, nn);
            Span<double> outBuf = work.Slice(nn, nn);
            CopyDecimalsToDoubles(aDec, aBuf);

            MathErrorCode err = DslLinearAlgebraV12Math.MatSqrtm(aBuf, n, outBuf, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(outBuf, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalMatLogm(
        int position,
        string name,
        DslValue aArg,
        DslValue nArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!aArg.IsArray || nArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (A_array, n).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(nArg.Scalar, 1, DslV12MathLimits.MaxSquareArrayMatrixDim, out int n))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        ReadOnlySpan<decimal> aDec = arena.GetSlice(aArg.Array);
        int nn = n * n;
        if (aDec.Length != nn)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int totalWork = 2 * nn;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> aBuf = work.Slice(0, nn);
            Span<double> outBuf = work.Slice(nn, nn);
            CopyDecimalsToDoubles(aDec, aBuf);

            MathErrorCode err = DslLinearAlgebraV12Math.MatLogm(aBuf, n, outBuf, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(outBuf, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalMatGeigSymVals(
        int position,
        string name,
        DslValue aArg,
        DslValue bArg,
        DslValue nArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!aArg.IsArray || !bArg.IsArray || nArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (A_array, B_array, n).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(nArg.Scalar, 1, DslV12MathLimits.MaxSquareArrayMatrixDim, out int n))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        ReadOnlySpan<decimal> aDec = arena.GetSlice(aArg.Array);
        ReadOnlySpan<decimal> bDec = arena.GetSlice(bArg.Array);
        int nn = n * n;
        if (aDec.Length != nn || bDec.Length != nn)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int totalWork = 2 * nn + n;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> aBuf = work.Slice(0, nn);
            Span<double> bBuf = work.Slice(nn, nn);
            Span<double> eigOut = work.Slice(2 * nn, n);
            CopyDecimalsToDoubles(aDec, aBuf);
            CopyDecimalsToDoubles(bDec, bBuf);

            MathErrorCode err = DslLinearAlgebraV12Math.MatGeigSymVals(aBuf, bBuf, n, eigOut, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            // DSL contract specifies ascending eigenvalues.
            eigOut.Sort();
            return CalculatorMatrixFunctions.NarrowArrayResult(eigOut, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    // ---- 2. Calculus & Signal Processing ----

    private static DslEvalOutcome EvalCalcArrTrapz(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!args[0].IsArray || (args.Length >= 2 && !args[1].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires array argument(s).", name);
        }

        ReadOnlySpan<decimal> y = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> x = args.Length >= 2 ? arena.GetSlice(args[1].Array) : ReadOnlySpan<decimal>.Empty;
        MathResult<decimal> res = DslCalculusV12Math.CalcArrTrapz(y, x, ref budget);
        return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
    }

    private static DslEvalOutcome EvalCalcArrCumtrapz(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || (args.Length >= 2 && !args[1].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires array argument(s).", name);
        }

        int n = args[0].Array.Length;
        if (n < 1)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        if (args.Length >= 2 && args[1].Array.Length != n)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int savedCursor = arena.Cursor;
        if (!arena.TryAllocate(n, out DslArrayHandle handle, out Span<decimal> dst))
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, name, n, in arena);
        }

        ReadOnlySpan<decimal> y = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> x = args.Length >= 2 ? arena.GetSlice(args[1].Array) : ReadOnlySpan<decimal>.Empty;
        MathErrorCode err = DslCalculusV12Math.CalcArrCumtrapz(y, x, dst, ref budget);
        if (err != MathErrorCode.None)
        {
            arena.RestoreCursor(savedCursor);
            return CalculatorMatrixFunctions.FailMath(err, position, name);
        }

        return DslEvalOutcome.OkArray(handle);
    }

    private static DslEvalOutcome EvalCalcSavgol(
        int position,
        string name,
        DslValue yArg,
        DslValue winArg,
        DslValue polyOrderArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!yArg.IsArray || winArg.IsArray || polyOrderArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (y_array, win, polyOrder).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(winArg.Scalar, 3, DslCalculusV12Math.MaxSavgolWindow, out int win) ||
            !DslMathValidation.TryReadInt32InRange(polyOrderArg.Scalar, 0, DslCalculusV12Math.MaxSavgolPolyOrder, out int polyOrder))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> yDec = arena.GetSlice(yArg.Array);
        int n = yDec.Length;
        if (n < 1)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        int totalWork = 2 * n;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> yBuf = work.Slice(0, n);
            Span<double> outBuf = work.Slice(n, n);
            CopyDecimalsToDoubles(yDec, yBuf);

            MathErrorCode err = DslCalculusV12Math.CalcSavgolCausal(yBuf, win, polyOrder, outBuf, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(outBuf, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    // ---- 3. Statistics, Probability & Regression ----

    private static DslEvalOutcome EvalStatPsr(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!args[0].IsArray || (args.Length >= 2 && args[1].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (returns_array[, srBenchmark]).", name);
        }

        double srBenchmark = args.Length >= 2 ? (double)args[1].Scalar : 0.0;
        ReadOnlySpan<decimal> retDec = arena.GetSlice(args[0].Array);
        int n = retDec.Length;
        double[]? rented = n > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(n)
            : null;
        try
        {
            Span<double> retBuf = rented is not null
                ? rented.AsSpan(0, n)
                : stackalloc double[n];
            CopyDecimalsToDoubles(retDec, retBuf);

            MathResult<decimal> res = DslStatsV12Math.StatPsr(retBuf, srBenchmark, ref budget);
            return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalStatBetaDown(
        int position,
        string name,
        DslValue assetArg,
        DslValue benchArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!assetArg.IsArray || !benchArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (asset_array, bench_array).", name);
        }

        MathResult<decimal> res = DslStatsV12Math.StatBetaDown(arena.GetSlice(assetArg.Array), arena.GetSlice(benchArg.Array), ref budget);
        return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
    }

    private static DslEvalOutcome EvalStatBetaUp(
        int position,
        string name,
        DslValue assetArg,
        DslValue benchArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!assetArg.IsArray || !benchArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (asset_array, bench_array).", name);
        }

        MathResult<decimal> res = DslStatsV12Math.StatBetaUp(arena.GetSlice(assetArg.Array), arena.GetSlice(benchArg.Array), ref budget);
        return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
    }

    private static DslEvalOutcome EvalStatDccCorr(
        int position,
        string name,
        DslValue r1Arg,
        DslValue r2Arg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!r1Arg.IsArray || !r2Arg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (r1_array, r2_array).", name);
        }

        ReadOnlySpan<decimal> r1Dec = arena.GetSlice(r1Arg.Array);
        ReadOnlySpan<decimal> r2Dec = arena.GetSlice(r2Arg.Array);
        if (r1Dec.Length != r2Dec.Length)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int n = r1Dec.Length;
        int totalWork = 2 * n;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> r1Buf = work.Slice(0, n);
            Span<double> r2Buf = work.Slice(n, n);
            CopyDecimalsToDoubles(r1Dec, r1Buf);
            CopyDecimalsToDoubles(r2Dec, r2Buf);

            MathResult<decimal> res = DslStatsV12Math.StatDccCorr(r1Buf, r2Buf, ref budget);
            return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalStatMatrixProfile(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || args[1].IsArray || (args.Length >= 3 && args[2].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (prices_array, m[, fill]).", name);
        }

        ReadOnlySpan<decimal> pricesDec = arena.GetSlice(args[0].Array);
        int n = pricesDec.Length;
        if (n > DslV12MathLimits.MaxMatrixProfileLength)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        if (n < 8 || !DslMathValidation.TryReadInt32InRange(args[1].Scalar, 4, n / 2, out int m))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        decimal fill = args.Length >= 3 ? args[2].Scalar : 0m;
        int outLen = n - m + 1;
        int savedCursor = arena.Cursor;
        if (!arena.TryAllocate(outLen, out DslArrayHandle handle, out Span<decimal> dst))
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, name, outLen, in arena);
        }

        // n <= MaxMatrixProfileLength (384) <= StackAllocThreshold (512)
        Span<double> pricesBuf = stackalloc double[n];
        CopyDecimalsToDoubles(arena.GetSlice(args[0].Array), pricesBuf);

        MathErrorCode err = DslStatsV12Math.StatMatrixProfile(pricesBuf, m, fill, dst, ref budget);
        if (err != MathErrorCode.None)
        {
            arena.RestoreCursor(savedCursor);
            return CalculatorMatrixFunctions.FailMath(err, position, name);
        }

        return DslEvalOutcome.OkArray(handle);
    }

    private static DslEvalOutcome EvalStatFrechetDist(
        int position,
        string name,
        DslValue pArg,
        DslValue qArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!pArg.IsArray || !qArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (p_array, q_array).", name);
        }

        ReadOnlySpan<decimal> pDec = arena.GetSlice(pArg.Array);
        ReadOnlySpan<decimal> qDec = arena.GetSlice(qArg.Array);
        int totalWork = pDec.Length + qDec.Length;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> pBuf = work.Slice(0, pDec.Length);
            Span<double> qBuf = work.Slice(pDec.Length, qDec.Length);
            CopyDecimalsToDoubles(pDec, pBuf);
            CopyDecimalsToDoubles(qDec, qBuf);

            MathResult<decimal> res = DslStatsV12Math.StatFrechetDist(pBuf, qBuf, ref budget);
            return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalStatCopulaTCdf(
        int position,
        string name,
        DslValue uArg,
        DslValue vArg,
        DslValue rhoArg,
        DslValue nuArg,
        ref DslExecutionBudget budget)
    {
        if (uArg.IsArray || vArg.IsArray || rhoArg.IsArray || nuArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires scalar arguments (u, v, rho, nu).", name);
        }

        MathResult<decimal> res = DslStatsV12Math.StatCopulaTCdf(uArg.Scalar, vArg.Scalar, rhoArg.Scalar, nuArg.Scalar, ref budget);
        return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
    }

    private static DslEvalOutcome EvalStatCopulaClaytonCdf(
        int position,
        string name,
        DslValue uArg,
        DslValue vArg,
        DslValue thetaArg)
    {
        if (uArg.IsArray || vArg.IsArray || thetaArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires scalar arguments (u, v, theta).", name);
        }

        MathResult<decimal> res = DslStatsV12Math.StatCopulaClaytonCdf(uArg.Scalar, vArg.Scalar, thetaArg.Scalar);
        return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
    }

    private static DslEvalOutcome EvalStatWasserstein1d(
        int position,
        string name,
        DslValue xArg,
        DslValue yArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!xArg.IsArray || !yArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (x_array, y_array).", name);
        }

        ReadOnlySpan<decimal> xDec = arena.GetSlice(xArg.Array);
        ReadOnlySpan<decimal> yDec = arena.GetSlice(yArg.Array);
        int totalWork = xDec.Length + yDec.Length;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> xBuf = work.Slice(0, xDec.Length);
            Span<double> yBuf = work.Slice(xDec.Length, yDec.Length);
            CopyDecimalsToDoubles(xDec, xBuf);
            CopyDecimalsToDoubles(yDec, yBuf);

            MathResult<decimal> res = DslStatsV12Math.StatWasserstein1d(xBuf, yBuf, ref budget);
            return ToEvalOutcome(CalculatorElementaryFunctions.FromMathResult(res, position, name));
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalRegLassoFit(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || args[2].IsArray ||
            (args.Length >= 4 && args[3].IsArray) ||
            (args.Length >= 5 && args[4].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (X_array, y_array, lambda[, tol, maxIter]).", name);
        }

        ReadOnlySpan<decimal> xDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> yDec = arena.GetSlice(args[1].Array);
        int n = yDec.Length;
        if (n < 2)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        if (xDec.Length == 0 || xDec.Length % n != 0)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int p = xDec.Length / n;
        if (p < 1 || p > DslLinearAlgebraMath.MaxMatrixDim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        double lambda = (double)args[2].Scalar;
        double tol = args.Length >= 4 ? (double)args[3].Scalar : DslTolerance.DefaultTol;
        int maxIter = DefaultLassoMaxIter;
        if (args.Length >= 5 && !DslMathValidation.TryReadInt32InRange(args[4].Scalar, 1, 5000, out maxIter))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        int totalWork = xDec.Length + n + (p + 1);
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> xBuf = work.Slice(0, xDec.Length);
            Span<double> yBuf = work.Slice(xDec.Length, n);
            Span<double> betaOut = work.Slice(xDec.Length + n, p + 1);
            CopyDecimalsToDoubles(xDec, xBuf);
            CopyDecimalsToDoubles(yDec, yBuf);

            MathErrorCode err = DslStatsV12Math.RegLassoFit(xBuf, yBuf, n, p, lambda, tol, maxIter, betaOut, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(betaOut, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    // ---- 4. Optimization & Portfolio ----

    private static DslEvalOutcome EvalOptQpIneq(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || !args[2].IsArray || !args[3].IsArray ||
            args[4].IsArray || (args.Length >= 8 && args[7].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (H, c, A, b, nEq, lb, ub[, tol]).", name);
        }

        ReadOnlySpan<decimal> hDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> cDec = arena.GetSlice(args[1].Array);
        ReadOnlySpan<decimal> aDec = arena.GetSlice(args[2].Array);
        ReadOnlySpan<decimal> bDec = arena.GetSlice(args[3].Array);

        int n = cDec.Length;
        int m = bDec.Length;
        if (n < 1 || n > DslV12MathLimits.MaxQpVars || m < 0 || m > DslV12MathLimits.MaxQpConstraints)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        if (!DslMathValidation.TryReadInt32InRange(args[4].Scalar, 0, m, out int nEq))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        if (hDec.Length != n * n || aDec.Length != m * n)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double tol = args.Length >= 8 ? (double)args[7].Scalar : DslTolerance.DefaultTol;
        int totalWork = hDec.Length + n + aDec.Length + m + 3 * n;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            int offset = 0;
            Span<double> hBuf = work.Slice(offset, hDec.Length); offset += hDec.Length;
            Span<double> cBuf = work.Slice(offset, n); offset += n;
            Span<double> aBuf = work.Slice(offset, aDec.Length); offset += aDec.Length;
            Span<double> bBuf = work.Slice(offset, m); offset += m;
            Span<double> lbBuf = work.Slice(offset, n); offset += n;
            Span<double> ubBuf = work.Slice(offset, n); offset += n;
            Span<double> xOut = work.Slice(offset, n);

            CopyDecimalsToDoubles(hDec, hBuf);
            CopyDecimalsToDoubles(cDec, cBuf);
            CopyDecimalsToDoubles(aDec, aBuf);
            CopyDecimalsToDoubles(bDec, bBuf);

            if (!TryReadBoundVector(args[5], n, in arena, lbBuf, out MathErrorCode lbErr))
            {
                return CalculatorMatrixFunctions.FailMath(lbErr, position, name);
            }

            if (!TryReadBoundVector(args[6], n, in arena, ubBuf, out MathErrorCode ubErr))
            {
                return CalculatorMatrixFunctions.FailMath(ubErr, position, name);
            }

            MathErrorCode err = DslOptimizationV12Math.OptQpIneq(
                hBuf, cBuf, aBuf, bBuf, n, m, nEq, lbBuf, ubBuf, tol, xOut, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(xOut, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalPortRiskParity(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || args[1].IsArray ||
            (args.Length >= 3 && !args[2].IsArray) ||
            (args.Length >= 4 && args[3].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (cov_array, n[, budget_array, tol]).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(args[1].Scalar, 1, DslV12MathLimits.MaxQpVars, out int n))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> covDec = arena.GetSlice(args[0].Array);
        int nn = n * n;
        if (covDec.Length != nn)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        ReadOnlySpan<decimal> budgetDec = args.Length >= 3 ? arena.GetSlice(args[2].Array) : ReadOnlySpan<decimal>.Empty;
        if (!budgetDec.IsEmpty && budgetDec.Length != n)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double tol = args.Length >= 4 ? (double)args[3].Scalar : DslTolerance.DefaultTol;
        int totalWork = nn + budgetDec.Length + n;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> covBuf = work.Slice(0, nn);
            Span<double> budgetBuf = budgetDec.IsEmpty ? Span<double>.Empty : work.Slice(nn, n);
            Span<double> weightsOut = work.Slice(nn + budgetDec.Length, n);
            CopyDecimalsToDoubles(covDec, covBuf);
            if (!budgetDec.IsEmpty)
            {
                CopyDecimalsToDoubles(budgetDec, budgetBuf);
            }

            MathErrorCode err = DslOptimizationV12Math.PortRiskParity(covBuf, n, budgetBuf, tol, weightsOut, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(weightsOut, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalPortMaxSharpe(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || !args[1].IsArray || args[2].IsArray || args[3].IsArray ||
            (args.Length >= 7 && args[6].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (mu_array, cov_array, rf, n[, lb, ub, tol]).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(args[3].Scalar, 2, DslV12MathLimits.MaxQpVars, out int n))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> muDec = arena.GetSlice(args[0].Array);
        ReadOnlySpan<decimal> covDec = arena.GetSlice(args[1].Array);
        int nn = n * n;
        if (muDec.Length != n || covDec.Length != nn)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        double rf = (double)args[2].Scalar;
        double tol = args.Length >= 7 ? (double)args[6].Scalar : DslTolerance.DefaultTol;

        int totalWork = n + nn + 3 * n;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> muBuf = work.Slice(0, n);
            Span<double> covBuf = work.Slice(n, nn);
            Span<double> lbBuf = work.Slice(n + nn, n);
            Span<double> ubBuf = work.Slice(n + nn + n, n);
            Span<double> weightsOut = work.Slice(n + nn + 2 * n, n);

            CopyDecimalsToDoubles(muDec, muBuf);
            CopyDecimalsToDoubles(covDec, covBuf);

            if (args.Length >= 5)
            {
                if (!TryReadBoundVector(args[4], n, in arena, lbBuf, out MathErrorCode lbErr))
                {
                    return CalculatorMatrixFunctions.FailMath(lbErr, position, name);
                }
            }
            else
            {
                lbBuf.Fill(0.0);
            }

            if (args.Length >= 6)
            {
                if (!TryReadBoundVector(args[5], n, in arena, ubBuf, out MathErrorCode ubErr))
                {
                    return CalculatorMatrixFunctions.FailMath(ubErr, position, name);
                }
            }
            else
            {
                ubBuf.Fill(1.0);
            }

            MathErrorCode err = DslOptimizationV12Math.PortMaxSharpe(
                muBuf, covBuf, rf, n, lbBuf, ubBuf, tol, weightsOut, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(weightsOut, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    // ---- 5. Discrete Math & Graph Algorithms ----

    private static DslEvalOutcome EvalGraphMstWeight(
        int position,
        string name,
        DslValue distArg,
        DslValue nArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!distArg.IsArray || nArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (dist_array, n).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(nArg.Scalar, 1, DslV12MathLimits.MaxGraphNodes, out int n))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        ReadOnlySpan<decimal> distDec = arena.GetSlice(distArg.Array);
        int nn = n * n;
        if (distDec.Length != nn)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        // n <= 22 => nn <= 484 <= 512 (always fits in stackalloc)
        Span<double> distBuf = stackalloc double[nn];
        CopyDecimalsToDoubles(distDec, distBuf);

        MathResult<double> res = DslDiscreteMathV12Math.GraphMstWeight(distBuf, n, ref budget);
        return CalculatorMatrixFunctions.NarrowScalarResult(res, position, name);
    }

    private static DslEvalOutcome EvalGraphMstEdges(
        int position,
        string name,
        DslValue distArg,
        DslValue nArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!distArg.IsArray || nArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (dist_array, n).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(nArg.Scalar, 1, DslV12MathLimits.MaxGraphNodes, out int n))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        if (n < 2)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> distDec = arena.GetSlice(distArg.Array);
        int nn = n * n;
        if (distDec.Length != nn)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        int outLen = 3 * (n - 1);
        int totalWork = nn + outLen;
        double[]? rented = totalWork > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWork)
            : null;
        try
        {
            Span<double> work = rented is not null
                ? rented.AsSpan(0, totalWork)
                : stackalloc double[totalWork];
            Span<double> distBuf = work.Slice(0, nn);
            Span<double> edgesOut = work.Slice(nn, outLen);
            CopyDecimalsToDoubles(distDec, distBuf);

            MathErrorCode err = DslDiscreteMathV12Math.GraphMstEdges(distBuf, n, edgesOut, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorMatrixFunctions.FailMath(err, position, name);
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(edgesOut, position, name, ref arena);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static DslEvalOutcome EvalGraphShortestPath(
        int position,
        string name,
        DslValue distArg,
        DslValue nArg,
        DslValue srcArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!distArg.IsArray || nArg.IsArray || srcArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (dist_array, n, src).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(nArg.Scalar, 1, DslV12MathLimits.MaxGraphNodes, out int n))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        if (!DslMathValidation.TryReadInt32InRange(srcArg.Scalar, 0, n - 1, out int src))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        ReadOnlySpan<decimal> distDec = arena.GetSlice(distArg.Array);
        int nn = n * n;
        if (distDec.Length != nn)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        // n <= 22 => nn + n <= 506 <= 512 (always fits in stackalloc)
        Span<double> distBuf = stackalloc double[nn];
        Span<double> outBuf = stackalloc double[n];
        CopyDecimalsToDoubles(distDec, distBuf);

        MathErrorCode err = DslDiscreteMathV12Math.GraphShortestPath(distBuf, n, src, outBuf, ref budget);
        if (err != MathErrorCode.None)
        {
            return CalculatorMatrixFunctions.FailMath(err, position, name);
        }

        return CalculatorMatrixFunctions.NarrowArrayResult(outBuf, position, name, ref arena);
    }

    private static DslEvalOutcome EvalGraphComponents(
        int position,
        string name,
        DslValue adjArg,
        DslValue nArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!adjArg.IsArray || nArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (adj_array, n).", name);
        }

        if (!DslMathValidation.TryReadInt32InRange(nArg.Scalar, 1, DslV12MathLimits.MaxGraphNodes, out int n))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        ReadOnlySpan<decimal> adjDec = arena.GetSlice(adjArg.Array);
        int nn = n * n;
        if (adjDec.Length != nn)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
        }

        Span<double> adjBuf = stackalloc double[nn];
        Span<int> labels = stackalloc int[n];
        CopyDecimalsToDoubles(adjDec, adjBuf);

        MathErrorCode err = DslDiscreteMathV12Math.GraphComponents(adjBuf, n, labels, ref budget);
        if (err != MathErrorCode.None)
        {
            return CalculatorMatrixFunctions.FailMath(err, position, name);
        }

        if (!arena.TryAllocate(n, out DslArrayHandle handle, out Span<decimal> dst))
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, name, n, in arena);
        }

        for (int i = 0; i < n; i++)
        {
            dst[i] = labels[i];
        }

        return DslEvalOutcome.OkArray(handle);
    }

    private static DslEvalOutcome EvalDmExtGcd(
        int position,
        string name,
        DslValue aArg,
        DslValue bArg,
        ref DslArrayArena arena)
    {
        if (aArg.IsArray || bArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires scalar integer arguments (a, b).", name);
        }

        MathErrorCode err = DslDiscreteMathV12Math.DmExtGcd(aArg.Scalar, bArg.Scalar, out long g, out long x, out long y);
        if (err != MathErrorCode.None)
        {
            return CalculatorMatrixFunctions.FailMath(err, position, name);
        }

        if (!arena.TryAllocate(3, out DslArrayHandle handle, out Span<decimal> dst))
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, name, 3, in arena);
        }

        dst[0] = g;
        dst[1] = x;
        dst[2] = y;
        return DslEvalOutcome.OkArray(handle);
    }

    private static DslEvalOutcome EvalDmCrt(
        int position,
        string name,
        DslValue remsArg,
        DslValue modsArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!remsArg.IsArray || !modsArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (rems_array, mods_array).", name);
        }

        ReadOnlySpan<decimal> rems = arena.GetSlice(remsArg.Array);
        ReadOnlySpan<decimal> mods = arena.GetSlice(modsArg.Array);
        MathErrorCode err = DslDiscreteMathV12Math.DmCrt(rems, mods, out long xOut, out long modOut, ref budget);
        if (err != MathErrorCode.None)
        {
            return CalculatorMatrixFunctions.FailMath(err, position, name);
        }

        if (!arena.TryAllocate(2, out DslArrayHandle handle, out Span<decimal> dst))
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, name, 2, in arena);
        }

        dst[0] = xOut;
        dst[1] = modOut;
        return DslEvalOutcome.OkArray(handle);
    }
}
