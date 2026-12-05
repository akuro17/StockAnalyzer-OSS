using System;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Evaluator dispatch for the <c>ind_*</c> indicator-bridge functions (calculatorVersion 11). The rows live in
/// <see cref="DslIndicatorBindingCatalog"/>; the engine call lives in <see cref="DslIndicatorBridge"/>.
/// </summary>
internal static partial class CalculatorArrayFunctions
{
    /// <summary>
    /// Dispatches an <c>ind_&lt;id&gt;(inputs, fill[, parameters[, out]])</c> call. Check order (a contract, see the tests):
    /// argument kinds, equal lengths, <c>n &gt;= 1</c>, allocation-free decoding of parameters / out, the parameter order constraint
    /// (on default-completed values), volumes, High/Low/Close consistency, budget, arena, bridge.
    /// </summary>
    public static bool TryEvaluateIndicator(
        string name,
        int position,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena,
        out DslEvalOutcome outcome)
    {
        if (!DslIndicatorBindingCatalog.TryGet(name, out DslIndicatorBinding? row))
        {
            outcome = default;
            return false;
        }

        outcome = EvalIndicator(position, row, args, ref budget, ref arena);
        return true;
    }

    private static DslEvalOutcome EvalIndicator(
        int position,
        DslIndicatorBinding row,
        scoped ReadOnlySpan<DslValue> args,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        string name = row.FunctionName;
        int inputCount = row.Inputs.Count;
        if (args.Length < row.MinArguments || args.Length > row.MaxArguments)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        // 1. kinds: inputs are arrays; fill, parameters and out are scalars.
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].IsArray != (i < inputCount))
            {
                return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
            }
        }

        // 2. equal lengths, 3. n >= 1.
        int n = args[0].Array.Length;
        for (int i = 1; i < inputCount; i++)
        {
            if (args[i].Array.Length != n)
            {
                return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, position, name);
            }
        }

        if (n < 1)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        // 4. allocation-free decoding. After `fill` come the given parameters, then (only with all parameters given) `out`.
        int afterFill = args.Length - (inputCount + 1);
        int givenParameters = Math.Min(afterFill, row.Parameters.Count);
        bool hasOutputArgument = afterFill > row.Parameters.Count;
        if (hasOutputArgument && !row.HasOutputSelector)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        int outputIndex = 0;
        if (hasOutputArgument
            && !DslMathValidation.TryReadInt32InRange(args[^1].Scalar, 0, row.Outputs.Count - 1, out outputIndex))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        Span<decimal> parameterValues = stackalloc decimal[givenParameters];
        for (int i = 0; i < givenParameters; i++)
        {
            parameterValues[i] = args[inputCount + 1 + i].Scalar;
        }

        if (!DslIndicatorBridge.TryValidateParameterValues(row, parameterValues))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        // Order constraint on the default-completed parameters (MACD: short < long); the cheap scalar check comes first.
        if (!DslIndicatorBridge.TryValidateParameterOrder(row, parameterValues))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        int volumeIndex = IndexOfRole(row, DslIndicatorInputRole.Volume);
        if (volumeIndex >= 0 && !DslIndicatorBridge.AreValidVolumes(arena.GetSlice(args[volumeIndex].Array)))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        if (row.HasOpenHighLowCloseInputs)
        {
            if (!DslIndicatorBridge.AreValidOpenHighLowClose(
                    arena.GetSlice(args[IndexOfRole(row, DslIndicatorInputRole.Open)].Array),
                    arena.GetSlice(args[IndexOfRole(row, DslIndicatorInputRole.High)].Array),
                    arena.GetSlice(args[IndexOfRole(row, DslIndicatorInputRole.Low)].Array),
                    arena.GetSlice(args[IndexOfRole(row, DslIndicatorInputRole.Close)].Array)))
            {
                return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
            }
        }
        else if (row.HasHighLowCloseInputs
            && !DslIndicatorBridge.AreValidHighLowClose(
                arena.GetSlice(args[IndexOfRole(row, DslIndicatorInputRole.High)].Array),
                arena.GetSlice(args[IndexOfRole(row, DslIndicatorInputRole.Low)].Array),
                arena.GetSlice(args[IndexOfRole(row, DslIndicatorInputRole.Close)].Array)))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, position, name);
        }

        // 5. budget BEFORE any allocation (long multiplication), 6. arena.
        long ops = (long)n * DslIndicatorCostClasses.OpsPerBar(row.Cost);
        if (!budget.TryConsume(BudgetCostForOps(ops)))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        if (!arena.TryAllocate(n, out DslArrayHandle handle, out Span<decimal> output))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.BudgetExceeded, position, name);
        }

        // 7. bridge.
        var inputs = new DslIndicatorInputs(
            SliceOfRole(row, args, in arena, DslIndicatorInputRole.Series),
            SliceOfRole(row, args, in arena, DslIndicatorInputRole.High),
            SliceOfRole(row, args, in arena, DslIndicatorInputRole.Low),
            SliceOfRole(row, args, in arena, DslIndicatorInputRole.Close),
            SliceOfRole(row, args, in arena, DslIndicatorInputRole.Volume),
            SliceOfRole(row, args, in arena, DslIndicatorInputRole.Open));
        MathErrorCode error = DslIndicatorBridge.Run(row, in inputs, parameterValues, outputIndex, args[inputCount].Scalar, output);
        return error == MathErrorCode.None
            ? DslEvalOutcome.OkArray(handle)
            : CalculatorMatrixFunctions.FailMath(error, position, name);
    }

    private static int IndexOfRole(DslIndicatorBinding row, DslIndicatorInputRole role)
    {
        for (int i = 0; i < row.Inputs.Count; i++)
        {
            if (row.Inputs[i] == role)
            {
                return i;
            }
        }

        return -1;
    }

    private static ReadOnlySpan<decimal> SliceOfRole(
        DslIndicatorBinding row,
        scoped ReadOnlySpan<DslValue> args,
        in DslArrayArena arena,
        DslIndicatorInputRole role)
    {
        int index = IndexOfRole(row, role);
        return index < 0 ? ReadOnlySpan<decimal>.Empty : arena.GetSlice(args[index].Array);
    }
}
