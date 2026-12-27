using System;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Evaluator dispatch for DSL v14 Excel-compatible stock-analysis functions (<c>[1092..1119]</c>).
/// </summary>
internal static partial class CalculatorArrayFunctions
{
    /// <summary>Dispatches DSL v14 Excel-compatible functions by name.</summary>
    public static bool TryEvaluateV14(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena,
        out DslEvalOutcome outcome)
    {
        switch (name)
        {
            case "ols_slope":
                outcome = EvalTwoArraysScalar(position, name, args[0], args[1], ref budget, in arena, static (ReadOnlySpan<decimal> y, ReadOnlySpan<decimal> x, ref DslExecutionBudget b) => DslExcelCompatMath.OlsSlope(y, x, ref b));
                return true;

            case "ols_intercept":
                outcome = EvalTwoArraysScalar(position, name, args[0], args[1], ref budget, in arena, static (ReadOnlySpan<decimal> y, ReadOnlySpan<decimal> x, ref DslExecutionBudget b) => DslExcelCompatMath.OlsIntercept(y, x, ref b));
                return true;

            case "ols_rsq":
                outcome = EvalTwoArraysScalar(position, name, args[0], args[1], ref budget, in arena, static (ReadOnlySpan<decimal> y, ReadOnlySpan<decimal> x, ref DslExecutionBudget b) => DslExcelCompatMath.OlsRsq(y, x, ref b));
                return true;

            case "ols_forecast":
                outcome = EvalOlsForecast(position, name, args[0], args[1], args[2], ref budget, in arena);
                return true;

            case "mirr":
                outcome = EvalMirr(position, name, args[0], args[1], args[2], ref budget, in arena);
                return true;

            case "xl_npv":
                outcome = EvalXlNpv(position, name, args[0], args[1], ref budget, in arena);
                return true;

            case "xl_yearfrac":
                outcome = EvalXlYearFrac(position, name, args, ref budget);
                return true;

            case "arr_rank_eq":
                outcome = EvalArrRankEq(position, name, args, ref budget, ref arena);
                return true;

            case "arr_percent_rank":
                outcome = EvalArrPercentRank(position, name, args, ref budget, in arena);
                return true;

            case "arr_large":
                outcome = EvalArrayAndScalar(position, name, args[0], args[1], ref budget, in arena, static (ReadOnlySpan<decimal> a, decimal k, ref DslExecutionBudget b) => DslExcelCompatMath.ArrLarge(a, k, ref b));
                return true;

            case "arr_small":
                outcome = EvalArrayAndScalar(position, name, args[0], args[1], ref budget, in arena, static (ReadOnlySpan<decimal> a, decimal k, ref DslExecutionBudget b) => DslExcelCompatMath.ArrSmall(a, k, ref b));
                return true;

            case "stat_percentile_exc":
                outcome = EvalScalarAndArray(position, name, args[0], args[1], ref budget, in arena, static (decimal p, ReadOnlySpan<decimal> a, ref DslExecutionBudget b) => DslExcelCompatMath.StatPercentileExc(p, a, ref b));
                return true;

            case "xl_trimmean":
                outcome = EvalArrayAndScalar(position, name, args[0], args[1], ref budget, in arena, static (ReadOnlySpan<decimal> a, decimal pct, ref DslExecutionBudget b) => DslExcelCompatMath.XlTrimMean(a, pct, ref b));
                return true;

            case "arr_sum_where":
                outcome = EvalTwoArraysScalar(position, name, args[0], args[1], ref budget, in arena, static (ReadOnlySpan<decimal> v, ReadOnlySpan<decimal> m, ref DslExecutionBudget b) => DslExcelCompatMath.ArrSumWhere(v, m, ref b));
                return true;

            case "arr_count_where":
                outcome = EvalArrCountWhere(position, name, args[0], ref budget, in arena);
                return true;

            case "arr_avg_where":
                outcome = EvalTwoArraysScalar(position, name, args[0], args[1], ref budget, in arena, static (ReadOnlySpan<decimal> v, ReadOnlySpan<decimal> m, ref DslExecutionBudget b) => DslExcelCompatMath.ArrAvgWhere(v, m, ref b));
                return true;

            case "arr_match_exact":
                outcome = EvalArrMatchExact(position, name, args, ref budget, in arena);
                return true;

            case "round_up":
                outcome = EvalTwoScalars(position, name, args[0], args[1], ref budget, static (decimal x, decimal d, ref DslExecutionBudget b) => DslExcelCompatMath.RoundUp(x, d, ref b));
                return true;

            case "round_down":
                outcome = EvalTwoScalars(position, name, args[0], args[1], ref budget, static (decimal x, decimal d, ref DslExecutionBudget b) => DslExcelCompatMath.RoundDown(x, d, ref b));
                return true;

            case "mround":
                outcome = EvalTwoScalars(position, name, args[0], args[1], ref budget, static (decimal x, decimal m, ref DslExecutionBudget b) => DslExcelCompatMath.Mround(x, m, ref b));
                return true;

            case "date_from_excel":
                outcome = EvalOneScalar(position, name, args[0], ref budget, static (decimal s, ref DslExecutionBudget b) => DslExcelCompatMath.DateFromExcel(s, ref b));
                return true;

            case "date_to_excel":
                outcome = EvalOneScalar(position, name, args[0], ref budget, static (decimal s, ref DslExecutionBudget b) => DslExcelCompatMath.DateToExcel(s, ref b));
                return true;

            case "date_year":
                outcome = EvalOneScalar(position, name, args[0], ref budget, static (decimal s, ref DslExecutionBudget b) => DslExcelCompatMath.DateYear(s, ref b));
                return true;

            case "date_month":
                outcome = EvalOneScalar(position, name, args[0], ref budget, static (decimal s, ref DslExecutionBudget b) => DslExcelCompatMath.DateMonth(s, ref b));
                return true;

            case "date_day":
                outcome = EvalOneScalar(position, name, args[0], ref budget, static (decimal s, ref DslExecutionBudget b) => DslExcelCompatMath.DateDay(s, ref b));
                return true;

            case "date_weekday":
                outcome = EvalDateWeekday(position, name, args, ref budget);
                return true;

            case "date_edate":
                outcome = EvalTwoScalars(position, name, args[0], args[1], ref budget, static (decimal s, decimal m, ref DslExecutionBudget b) => DslExcelCompatMath.DateEdate(s, m, ref b));
                return true;

            case "date_eomonth":
                outcome = EvalTwoScalars(position, name, args[0], args[1], ref budget, static (decimal s, decimal m, ref DslExecutionBudget b) => DslExcelCompatMath.DateEomonth(s, m, ref b));
                return true;

            default:
                outcome = default;
                return false;
        }
    }

    private delegate MathResult<decimal> OneScalarKernel(decimal a, ref DslExecutionBudget budget);
    private delegate MathResult<decimal> TwoScalarsKernel(decimal a, decimal b, ref DslExecutionBudget budget);
    private delegate MathResult<decimal> TwoArraysKernel(ReadOnlySpan<decimal> a, ReadOnlySpan<decimal> b, ref DslExecutionBudget budget);
    private delegate MathResult<decimal> ArrayAndScalarKernel(ReadOnlySpan<decimal> a, decimal b, ref DslExecutionBudget budget);
    private delegate MathResult<decimal> ScalarAndArrayKernel(decimal a, ReadOnlySpan<decimal> b, ref DslExecutionBudget budget);

    private static DslEvalOutcome MapV14ScalarResult(
        MathResult<decimal> res,
        int position,
        string name,
        int requestedLength,
        in DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (res.IsOk)
        {
            return DslEvalOutcome.Ok(res.Value);
        }

        if (res.Error == MathErrorCode.BudgetExceeded && budget.LastError != MathErrorCode.BudgetExceeded)
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, name, requestedLength, in arena);
        }

        return CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }

    private static DslEvalOutcome MapV14ArrayResult(
        MathResult<DslArrayHandle> res,
        int position,
        string name,
        int requestedLength,
        in DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (res.IsOk)
        {
            return DslEvalOutcome.OkArray(res.Value);
        }

        if (res.Error == MathErrorCode.BudgetExceeded && budget.LastError != MathErrorCode.BudgetExceeded)
        {
            return DslEvalOutcome.ArrayArenaExceeded(position, name, requestedLength, in arena);
        }

        return CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }

    private static DslEvalOutcome EvalOneScalar(
        int position,
        string name,
        DslValue arg0,
        ref DslExecutionBudget budget,
        OneScalarKernel kernel)
    {
        if (arg0.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires a scalar argument.", name);
        }

        MathResult<decimal> res = kernel(arg0.Scalar, ref budget);
        return res.IsOk ? DslEvalOutcome.Ok(res.Value) : CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }

    private static DslEvalOutcome EvalTwoScalars(
        int position,
        string name,
        DslValue arg0,
        DslValue arg1,
        ref DslExecutionBudget budget,
        TwoScalarsKernel kernel)
    {
        if (arg0.IsArray || arg1.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires scalar arguments.", name);
        }

        MathResult<decimal> res = kernel(arg0.Scalar, arg1.Scalar, ref budget);
        return res.IsOk ? DslEvalOutcome.Ok(res.Value) : CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }

    private static DslEvalOutcome EvalTwoArraysScalar(
        int position,
        string name,
        DslValue arg0,
        DslValue arg1,
        ref DslExecutionBudget budget,
        in DslArrayArena arena,
        TwoArraysKernel kernel)
    {
        if (!arg0.IsArray || !arg1.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires two 1D array arguments.", name);
        }

        ReadOnlySpan<decimal> span0 = arena.GetSlice(arg0.Array);
        ReadOnlySpan<decimal> span1 = arena.GetSlice(arg1.Array);
        MathResult<decimal> res = kernel(span0, span1, ref budget);
        return MapV14ScalarResult(res, position, name, span0.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalArrayAndScalar(
        int position,
        string name,
        DslValue arrayArg,
        DslValue scalarArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena,
        ArrayAndScalarKernel kernel)
    {
        if (!arrayArg.IsArray || scalarArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (array, scalar).", name);
        }

        ReadOnlySpan<decimal> arr = arena.GetSlice(arrayArg.Array);
        MathResult<decimal> res = kernel(arr, scalarArg.Scalar, ref budget);
        return MapV14ScalarResult(res, position, name, arr.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalScalarAndArray(
        int position,
        string name,
        DslValue scalarArg,
        DslValue arrayArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena,
        ScalarAndArrayKernel kernel)
    {
        if (scalarArg.IsArray || !arrayArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (scalar, array).", name);
        }

        ReadOnlySpan<decimal> arr = arena.GetSlice(arrayArg.Array);
        MathResult<decimal> res = kernel(scalarArg.Scalar, arr, ref budget);
        return MapV14ScalarResult(res, position, name, arr.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalOlsForecast(
        int position,
        string name,
        DslValue xNewArg,
        DslValue yArg,
        DslValue xArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (xNewArg.IsArray || !yArg.IsArray || !xArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (xNew_scalar, y_array, x_array).", name);
        }

        ReadOnlySpan<decimal> y = arena.GetSlice(yArg.Array);
        ReadOnlySpan<decimal> x = arena.GetSlice(xArg.Array);
        MathResult<decimal> res = DslExcelCompatMath.OlsForecast(xNewArg.Scalar, y, x, ref budget);
        return MapV14ScalarResult(res, position, name, x.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalMirr(
        int position,
        string name,
        DslValue cfArg,
        DslValue finRateArg,
        DslValue reinvRateArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!cfArg.IsArray || finRateArg.IsArray || reinvRateArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (cf_array, financeRate, reinvestRate).", name);
        }

        ReadOnlySpan<decimal> cf = arena.GetSlice(cfArg.Array);
        MathResult<decimal> res = DslExcelCompatMath.Mirr(cf, finRateArg.Scalar, reinvRateArg.Scalar, ref budget);
        return MapV14ScalarResult(res, position, name, cf.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalXlNpv(
        int position,
        string name,
        DslValue rateArg,
        DslValue cfArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (rateArg.IsArray || !cfArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (rate, cf_array).", name);
        }

        ReadOnlySpan<decimal> cf = arena.GetSlice(cfArg.Array);
        MathResult<decimal> res = DslExcelCompatMath.XlNpv(rateArg.Scalar, cf, ref budget);
        return MapV14ScalarResult(res, position, name, cf.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalXlYearFrac(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget)
    {
        if (args[0].IsArray || args[1].IsArray || (args.Length >= 3 && args[2].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires scalar arguments (d1, d2[, basis]).", name);
        }

        decimal basis = args.Length >= 3 ? args[2].Scalar : 0m;
        MathResult<decimal> res = DslExcelCompatMath.XlYearFrac(args[0].Scalar, args[1].Scalar, basis, ref budget);
        return res.IsOk ? DslEvalOutcome.Ok(res.Value) : CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }

    private static DslEvalOutcome EvalArrRankEq(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!args[0].IsArray || (args.Length >= 2 && args[1].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (array[, order]).", name);
        }

        ReadOnlySpan<decimal> arr = arena.GetSlice(args[0].Array);
        decimal order = args.Length >= 2 ? args[1].Scalar : DslExcelCompatMath.DefaultRankOrder;
        MathResult<DslArrayHandle> res = DslExcelCompatMath.ArrRankEq(arr, order, ref budget, ref arena);
        return MapV14ArrayResult(res, position, name, arr.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalArrPercentRank(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!args[0].IsArray || args[1].IsArray || (args.Length >= 3 && args[2].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (array, x[, significance]).", name);
        }

        ReadOnlySpan<decimal> arr = arena.GetSlice(args[0].Array);
        decimal significance = args.Length >= 3 ? args[2].Scalar : 3m;
        MathResult<decimal> res = DslExcelCompatMath.ArrPercentRank(arr, args[1].Scalar, significance, ref budget);
        return MapV14ScalarResult(res, position, name, arr.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalArrCountWhere(
        int position,
        string name,
        DslValue maskArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!maskArg.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires a 1D mask array.", name);
        }

        ReadOnlySpan<decimal> mask = arena.GetSlice(maskArg.Array);
        MathResult<decimal> res = DslExcelCompatMath.ArrCountWhere(mask, ref budget);
        return MapV14ScalarResult(res, position, name, mask.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalArrMatchExact(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (args[0].IsArray || !args[1].IsArray || (args.Length >= 3 && args[2].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires (target, array[, notFoundValue]).", name);
        }

        ReadOnlySpan<decimal> arr = arena.GetSlice(args[1].Array);
        decimal notFoundValue = args.Length >= 3 ? args[2].Scalar : -1m;
        MathResult<decimal> res = DslExcelCompatMath.ArrMatchExact(args[0].Scalar, arr, notFoundValue, ref budget);
        return MapV14ScalarResult(res, position, name, arr.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalDateWeekday(
        int position,
        string name,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget)
    {
        if (args[0].IsArray || (args.Length >= 2 && args[1].IsArray))
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position, $"'{name}' requires scalar arguments (serial[, returnType]).", name);
        }

        decimal returnType = args.Length >= 2 ? args[1].Scalar : DslExcelCompatMath.DefaultWeekdayReturnType;
        MathResult<decimal> res = DslExcelCompatMath.DateWeekday(args[0].Scalar, returnType, ref budget);
        return res.IsOk ? DslEvalOutcome.Ok(res.Value) : CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }
}
