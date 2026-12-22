using System;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Evaluator dispatch for DSL v13 equity index and model-free volatility functions (<c>[1080..1091]</c>).
/// </summary>
internal static partial class CalculatorArrayFunctions
{
    /// <summary>Dispatches DSL v13 equity index and volatility functions by name.</summary>
    public static bool TryEvaluateV13(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena,
        out DslEvalOutcome outcome)
    {
        switch (name)
        {
            case "idx_divisor_adjust":
                outcome = EvalIdxDivisorAdjust(position, name, args[0], args[1], args[2], ref budget);
                return true;

            case "idx_cap_weights":
                outcome = EvalIdxCapWeights(position, name, args[0], args[1], ref budget, ref arena);
                return true;

            case "idx_weight_drift_return":
                outcome = EvalIdxWeightDriftReturn(position, name, args[0], args[1], ref budget, ref arena);
                return true;

            case "idx_futures_fv_div":
                outcome = EvalIdxFuturesFvDiv(position, name, args[0], args[1], args[2], args[3], args[4], ref budget, in arena);
                return true;

            case "idx_futures_fv_div_simple":
                outcome = EvalIdxFuturesFvDivSimple(position, name, args[0], args[1], args[2], args[3], args[4], ref budget, in arena);
                return true;

            case "idx_implied_div_pv":
                outcome = EvalIdxImpliedDivPv(position, name, args[0], args[1], args[2], args[3], ref budget);
                return true;

            case "idx_calendar_roll_carry":
                outcome = EvalIdxCalendarRollCarry(position, name, args[0], args[1], args[2], args[3], ref budget);
                return true;

            case "idx_total_return_points":
                outcome = EvalIdxTotalReturnPoints(position, name, args[0], args[1], args[2], ref budget, ref arena);
                return true;

            case "idx_total_return_yield":
                outcome = EvalIdxTotalReturnYield(position, name, args[0], args[1], args[2], ref budget, ref arena);
                return true;

            case "idx_vix_forward":
                outcome = EvalIdxVixForward(position, name, args[0], args[1], args[2], args[3], args[4], ref budget, in arena);
                return true;

            case "idx_mf_variance":
                outcome = EvalIdxMfVariance(position, name, args[0], args[1], args[2], args[3], args[4], ref budget, in arena);
                return true;

            case "idx_vix_interp":
                outcome = EvalIdxVixInterp(position, name, args[0], args[1], args[2], args[3], args[4], ref budget);
                return true;

            default:
                outcome = default;
                return false;
        }
    }

    private static DslEvalOutcome MapV13ScalarResult(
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

    private static DslEvalOutcome MapV13ArrayResult(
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

    private static DslEvalOutcome EvalIdxDivisorAdjust(
        int position,
        string name,
        DslValue oldDivisorArg,
        DslValue oldTotalMcapArg,
        DslValue newTotalMcapArg,
        ref DslExecutionBudget budget)
    {
        if (oldDivisorArg.IsArray || oldTotalMcapArg.IsArray || newTotalMcapArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires scalar arguments (old_divisor, old_total_mcap, new_total_mcap).",
                name);
        }

        MathResult<decimal> res = DslIndexMath.IdxDivisorAdjust(
            oldDivisorArg.Scalar,
            oldTotalMcapArg.Scalar,
            newTotalMcapArg.Scalar,
            ref budget);
        return res.IsOk
            ? DslEvalOutcome.Ok(res.Value)
            : CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }

    private static DslEvalOutcome EvalIdxCapWeights(
        int position,
        string name,
        DslValue rawWeightsArg,
        DslValue maxWeightArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!rawWeightsArg.IsArray || maxWeightArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires (raw_weights_array, max_weight).",
                name);
        }

        ReadOnlySpan<decimal> rawWeights = arena.GetSlice(rawWeightsArg.Array);
        MathResult<DslArrayHandle> res = DslIndexMath.IdxCapWeights(rawWeights, maxWeightArg.Scalar, ref budget, ref arena);
        return MapV13ArrayResult(res, position, name, rawWeights.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalIdxWeightDriftReturn(
        int position,
        string name,
        DslValue weightsArg,
        DslValue periodReturnsArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!weightsArg.IsArray || !periodReturnsArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires (weights_array, period_returns_array).",
                name);
        }

        ReadOnlySpan<decimal> weights = arena.GetSlice(weightsArg.Array);
        ReadOnlySpan<decimal> periodReturns = arena.GetSlice(periodReturnsArg.Array);
        MathResult<DslArrayHandle> res = DslIndexMath.IdxWeightDriftReturn(weights, periodReturns, ref budget, ref arena);
        return MapV13ArrayResult(res, position, name, weights.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalIdxFuturesFvDiv(
        int position,
        string name,
        DslValue spotArg,
        DslValue rArg,
        DslValue tArg,
        DslValue divAmountsArg,
        DslValue divTimesArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (spotArg.IsArray || rArg.IsArray || tArg.IsArray || !divAmountsArg.IsArray || !divTimesArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires (spot, r, T, div_amounts_array, div_times_array).",
                name);
        }

        ReadOnlySpan<decimal> divAmounts = arena.GetSlice(divAmountsArg.Array);
        ReadOnlySpan<decimal> divTimes = arena.GetSlice(divTimesArg.Array);
        MathResult<decimal> res = DslIndexMath.IdxFuturesFvDiv(
            spotArg.Scalar,
            rArg.Scalar,
            tArg.Scalar,
            divAmounts,
            divTimes,
            ref budget,
            arena.EffectiveMaxArrayLength);
        return MapV13ScalarResult(res, position, name, divAmounts.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalIdxFuturesFvDivSimple(
        int position,
        string name,
        DslValue spotArg,
        DslValue rArg,
        DslValue tArg,
        DslValue divAmountsArg,
        DslValue divTimesArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (spotArg.IsArray || rArg.IsArray || tArg.IsArray || !divAmountsArg.IsArray || !divTimesArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires (spot, r, T, div_amounts_array, div_times_array).",
                name);
        }

        ReadOnlySpan<decimal> divAmounts = arena.GetSlice(divAmountsArg.Array);
        ReadOnlySpan<decimal> divTimes = arena.GetSlice(divTimesArg.Array);
        MathResult<decimal> res = DslIndexMath.IdxFuturesFvDivSimple(
            spotArg.Scalar,
            rArg.Scalar,
            tArg.Scalar,
            divAmounts,
            divTimes,
            ref budget,
            arena.EffectiveMaxArrayLength);
        return MapV13ScalarResult(res, position, name, divAmounts.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalIdxImpliedDivPv(
        int position,
        string name,
        DslValue spotArg,
        DslValue futuresArg,
        DslValue rArg,
        DslValue tArg,
        ref DslExecutionBudget budget)
    {
        if (spotArg.IsArray || futuresArg.IsArray || rArg.IsArray || tArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires scalar arguments (spot, futures, r, T).",
                name);
        }

        MathResult<decimal> res = DslIndexMath.IdxImpliedDivPv(
            spotArg.Scalar,
            futuresArg.Scalar,
            rArg.Scalar,
            tArg.Scalar,
            ref budget);
        return res.IsOk
            ? DslEvalOutcome.Ok(res.Value)
            : CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }

    private static DslEvalOutcome EvalIdxCalendarRollCarry(
        int position,
        string name,
        DslValue f1Arg,
        DslValue t1Arg,
        DslValue f2Arg,
        DslValue t2Arg,
        ref DslExecutionBudget budget)
    {
        if (f1Arg.IsArray || t1Arg.IsArray || f2Arg.IsArray || t2Arg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires scalar arguments (f1, T1, f2, T2).",
                name);
        }

        MathResult<decimal> res = DslIndexMath.IdxCalendarRollCarry(
            f1Arg.Scalar,
            t1Arg.Scalar,
            f2Arg.Scalar,
            t2Arg.Scalar,
            ref budget);
        return res.IsOk
            ? DslEvalOutcome.Ok(res.Value)
            : CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }

    private static DslEvalOutcome EvalIdxTotalReturnPoints(
        int position,
        string name,
        DslValue priceLevelsArg,
        DslValue divPointsArg,
        DslValue baseTrArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!priceLevelsArg.IsArray || !divPointsArg.IsArray || baseTrArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires (price_levels_array, div_points_array, base_tr).",
                name);
        }

        ReadOnlySpan<decimal> priceLevels = arena.GetSlice(priceLevelsArg.Array);
        ReadOnlySpan<decimal> divPoints = arena.GetSlice(divPointsArg.Array);
        MathResult<DslArrayHandle> res = DslIndexMath.IdxTotalReturnPoints(
            priceLevels,
            divPoints,
            baseTrArg.Scalar,
            ref budget,
            ref arena);
        return MapV13ArrayResult(res, position, name, priceLevels.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalIdxTotalReturnYield(
        int position,
        string name,
        DslValue priceLevelsArg,
        DslValue periodYieldsArg,
        DslValue baseTrArg,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!priceLevelsArg.IsArray || !periodYieldsArg.IsArray || baseTrArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires (price_levels_array, period_yields_array, base_tr).",
                name);
        }

        ReadOnlySpan<decimal> priceLevels = arena.GetSlice(priceLevelsArg.Array);
        ReadOnlySpan<decimal> periodYields = arena.GetSlice(periodYieldsArg.Array);
        MathResult<DslArrayHandle> res = DslIndexMath.IdxTotalReturnYield(
            priceLevels,
            periodYields,
            baseTrArg.Scalar,
            ref budget,
            ref arena);
        return MapV13ArrayResult(res, position, name, priceLevels.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalIdxVixForward(
        int position,
        string name,
        DslValue strikesArg,
        DslValue callMidsArg,
        DslValue putMidsArg,
        DslValue rArg,
        DslValue tArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!strikesArg.IsArray || !callMidsArg.IsArray || !putMidsArg.IsArray || rArg.IsArray || tArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires (strikes_array, call_mids_array, put_mids_array, r, T).",
                name);
        }

        ReadOnlySpan<decimal> strikes = arena.GetSlice(strikesArg.Array);
        ReadOnlySpan<decimal> callMids = arena.GetSlice(callMidsArg.Array);
        ReadOnlySpan<decimal> putMids = arena.GetSlice(putMidsArg.Array);
        MathResult<decimal> res = DslIndexMath.IdxVixForward(
            strikes,
            callMids,
            putMids,
            rArg.Scalar,
            tArg.Scalar,
            ref budget,
            arena.EffectiveMaxArrayLength);
        return MapV13ScalarResult(res, position, name, strikes.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalIdxMfVariance(
        int position,
        string name,
        DslValue strikesArg,
        DslValue otmMidsArg,
        DslValue forwardArg,
        DslValue rArg,
        DslValue tArg,
        ref DslExecutionBudget budget,
        in DslArrayArena arena)
    {
        if (!strikesArg.IsArray || !otmMidsArg.IsArray || forwardArg.IsArray || rArg.IsArray || tArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires (strikes_array, otm_mids_array, forward, r, T).",
                name);
        }

        ReadOnlySpan<decimal> strikes = arena.GetSlice(strikesArg.Array);
        ReadOnlySpan<decimal> otmMids = arena.GetSlice(otmMidsArg.Array);
        MathResult<decimal> res = DslIndexMath.IdxMfVariance(
            strikes,
            otmMids,
            forwardArg.Scalar,
            rArg.Scalar,
            tArg.Scalar,
            ref budget,
            arena.EffectiveMaxArrayLength);
        return MapV13ScalarResult(res, position, name, strikes.Length, in budget, in arena);
    }

    private static DslEvalOutcome EvalIdxVixInterp(
        int position,
        string name,
        DslValue var1Arg,
        DslValue t1Arg,
        DslValue var2Arg,
        DslValue t2Arg,
        DslValue targetTArg,
        ref DslExecutionBudget budget)
    {
        if (var1Arg.IsArray || t1Arg.IsArray || var2Arg.IsArray || t2Arg.IsArray || targetTArg.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"'{name}' requires scalar arguments (var1, T1, var2, T2, target_T).",
                name);
        }

        MathResult<decimal> res = DslIndexMath.IdxVixInterp(
            var1Arg.Scalar,
            t1Arg.Scalar,
            var2Arg.Scalar,
            t2Arg.Scalar,
            targetTArg.Scalar,
            ref budget);
        return res.IsOk
            ? DslEvalOutcome.Ok(res.Value)
            : CalculatorMatrixFunctions.FailMath(res.Error, position, name);
    }
}
