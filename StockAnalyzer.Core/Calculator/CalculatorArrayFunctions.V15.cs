using System;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Calculator;

internal static partial class CalculatorArrayFunctions
{
    public static bool TryEvaluateV15(string name, int position, scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget, ref DslArrayArena arena, out DslEvalOutcome outcome)
    {
        MathResult<decimal> scalar;
        MathResult<DslArrayHandle> array;
        switch (name)
        {
            case "mat_logdet":
                if (!V15KindsMatch(args, "As")) break;
                scalar = DslV15AdvancedStatsMath.MatLogDet(arena.GetSlice(args[0].Array), args[1].Scalar, ref budget);
                outcome = scalar.IsOk ? DslEvalOutcome.Ok(scalar.Value) : CalculatorMatrixFunctions.FailMath(scalar.Error, position, name);
                return true;

            case "mat_geig_sym_vecs":
                if (!V15KindsMatch(args, "AAs")) break;
                array = DslV15AdvancedStatsMath.MatGeigSymVecs(arena.GetSlice(args[0].Array), arena.GetSlice(args[1].Array), args[2].Scalar, ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, args[0].Array.Length, in budget, in arena);
                return true;

            case "stat_log_sum_exp":
                if (!V15KindsMatch(args, "A")) break;
                scalar = DslV15AdvancedStatsMath.StatLogSumExp(arena.GetSlice(args[0].Array), ref budget);
                outcome = scalar.IsOk ? DslEvalOutcome.Ok(scalar.Value) : CalculatorMatrixFunctions.FailMath(scalar.Error, position, name);
                return true;

            case "stat_newey_west_se":
                if (!V15KindsMatch(args, "As")) break;
                scalar = DslV15AdvancedStatsMath.StatNeweyWestSe(arena.GetSlice(args[0].Array), args[1].Scalar, ref budget);
                outcome = scalar.IsOk ? DslEvalOutcome.Ok(scalar.Value) : CalculatorMatrixFunctions.FailMath(scalar.Error, position, name);
                return true;

            case "stat_arch_lm":
                if (!V15KindsMatch(args, "As")) break;
                array = DslV15AdvancedStatsMath.StatArchLm(arena.GetSlice(args[0].Array), args[1].Scalar, ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, 4, in budget, in arena);
                return true;

            case "stat_shapiro_wilk":
                if (!V15KindsMatch(args, "A")) break;
                array = DslV15AdvancedStatsMath.StatShapiroWilk(arena.GetSlice(args[0].Array), ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, 4, in budget, in arena);
                return true;

            case "stat_wilcoxon_signed":
                if (!V15KindsMatch(args, "AA")) break;
                array = DslV15AdvancedStatsMath.StatWilcoxonSigned(arena.GetSlice(args[0].Array), arena.GetSlice(args[1].Array), ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, 4, in budget, in arena);
                return true;

            case "stat_dsr":
                if (!V15KindsMatch(args, "Ass")) break;
                array = DslV15AdvancedStatsMath.StatDsr(arena.GetSlice(args[0].Array), args[1].Scalar, args[2].Scalar, ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, 4, in budget, in arena);
                return true;

            case "ts_var_coef":
                if (!V15KindsMatch(args, "Asss")) break;
                array = DslV15AdvancedStatsMath.TsVarCoef(arena.GetSlice(args[0].Array), args[1].Scalar, args[2].Scalar, args[3].Scalar, ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, array.Error == MathErrorCode.BudgetExceeded && budget.LastError != MathErrorCode.BudgetExceeded
                    ? (int)args[2].Scalar * (1 + (int)args[2].Scalar * (int)args[3].Scalar) : 0, in budget, in arena);
                return true;

            case "ts_var_ic":
                if (!V15KindsMatch(args, "Asss")) break;
                array = DslV15AdvancedStatsMath.TsVarIc(arena.GetSlice(args[0].Array), args[1].Scalar, args[2].Scalar, args[3].Scalar, ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, 4, in budget, in arena);
                return true;

            case "ts_eg_coint":
                if (!V15KindsMatch(args, "AAs")) break;
                array = DslV15AdvancedStatsMath.TsEgCoint(arena.GetSlice(args[0].Array), arena.GetSlice(args[1].Array), args[2].Scalar, ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, 4, in budget, in arena);
                return true;

            case "ssm_kalman_1d_smooth":
                if (!V15KindsMatch(args, "Assss")) break;
                array = DslV15AdvancedStatsMath.SsmKalman1DSmooth(arena.GetSlice(args[0].Array), args[1].Scalar, args[2].Scalar, args[3].Scalar, args[4].Scalar, ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, args[0].Array.Length, in budget, in arena);
                return true;

            case "ssm_kf_loglik":
                if (!V15KindsMatch(args, "AsAAAs")) break;
                scalar = DslV15AdvancedStatsMath.SsmKfLoglik(arena.GetSlice(args[0].Array), args[1].Scalar, arena.GetSlice(args[2].Array), arena.GetSlice(args[3].Array), arena.GetSlice(args[4].Array), args[5].Scalar, ref budget);
                outcome = scalar.IsOk ? DslEvalOutcome.Ok(scalar.Value) : CalculatorMatrixFunctions.FailMath(scalar.Error, position, name);
                return true;

            case "rob_scale_qn":
                if (!V15KindsMatch(args, "A")) break;
                scalar = DslV15AdvancedStatsMath.RobScaleQn(arena.GetSlice(args[0].Array), ref budget);
                outcome = scalar.IsOk ? DslEvalOutcome.Ok(scalar.Value) : CalculatorMatrixFunctions.FailMath(scalar.Error, position, name);
                return true;

            case "rob_scale_sn":
                if (!V15KindsMatch(args, "A")) break;
                scalar = DslV15AdvancedStatsMath.RobScaleSn(arena.GetSlice(args[0].Array), ref budget);
                outcome = scalar.IsOk ? DslEvalOutcome.Ok(scalar.Value) : CalculatorMatrixFunctions.FailMath(scalar.Error, position, name);
                return true;

            case "rob_quantile_reg":
                if (!V15KindsMatch(args, "AAsss")) break;
                array = DslV15AdvancedStatsMath.RobQuantileReg(arena.GetSlice(args[0].Array), arena.GetSlice(args[1].Array), args[2].Scalar, args[3].Scalar, args[4].Scalar, ref budget, ref arena);
                outcome = MapV14ArrayResult(array, position, name, array.Error == MathErrorCode.BudgetExceeded && budget.LastError != MathErrorCode.BudgetExceeded
                    ? (int)args[3].Scalar + 1 : 0, in budget, in arena);
                return true;

            default:
                outcome = default;
                return false;
        }

        outcome = DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, position,
            $"Invalid scalar/array argument kind for '{name}'.", name);
        return true;
    }

    // Fixed arity was checked by the evaluator. Match argument kinds in source order.
    private static bool V15KindsMatch(scoped ReadOnlySpan<DslValue> args, string pattern)
    {
        for (int i = 0; i < pattern.Length; i++)
            if (args[i].IsArray != (pattern[i] == 'A')) return false;
        return true;
    }
}
