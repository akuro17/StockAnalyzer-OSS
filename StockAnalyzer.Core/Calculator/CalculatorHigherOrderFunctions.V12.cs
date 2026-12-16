using System;
using System.Collections.Generic;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Evaluator dispatch for DSL v12 AST-bound higher-order functions
/// (<c>calc_grad_nd</c>, <c>calc_hessian_nd</c>, <c>opt_nlls</c>).
/// </summary>
internal static partial class CalculatorHigherOrderFunctions
{
    private const int DefaultNllsMaxIter = 50;
    private const int MaxNllsMaxIter = 200;

    /// <summary>
    /// Zero-allocation <see cref="INdResidualFunction"/> bridge evaluating
    /// <c>modelExpr(x_i; params) - y_i</c> over pooled observation buffers.
    /// </summary>
    private readonly struct AstCurveFitResidualFunction : INdResidualFunction
    {
        private readonly CalcNode _body;
        private readonly string _xVarName;
        private readonly IReadOnlyList<string> _paramNames;
        private readonly decimal[] _xs;
        private readonly double[] _ys;
        private readonly int _observationCount;
        private readonly DslEvalScope _scope;
        private readonly CalculatorLimits _limits;
        private readonly BoundVariableScope _parentScope;

        public AstCurveFitResidualFunction(
            CalcNode body,
            string xVarName,
            IReadOnlyList<string> paramNames,
            decimal[] xs,
            double[] ys,
            int observationCount,
            in DslEvalScope scope,
            CalculatorLimits limits,
            in BoundVariableScope parentScope)
        {
            _body = body;
            _xVarName = xVarName;
            _paramNames = paramNames;
            _xs = xs;
            _ys = ys;
            _observationCount = observationCount;
            _scope = scope;
            _limits = limits;
            _parentScope = parentScope;
        }

        public int ParamCount => _paramNames.Count;

        public int ObservationCount => _observationCount;

        public bool TryEvaluateResiduals(
            scoped ReadOnlySpan<double> parameters,
            scoped Span<double> residuals,
            ref DslExecutionBudget budget)
        {
            int p = _paramNames.Count;
            if (parameters.Length != p || residuals.Length < _observationCount)
            {
                budget.LastError = MathErrorCode.DimensionMismatch;
                return false;
            }

            BoundVariableScope paramScope = _parentScope;
            for (int j = 0; j < p; j++)
            {
                decimal? decParam = IndicatorCalculationHelper.ToDecimalOrNull(parameters[j]);
                if (decParam is not { } validParam)
                {
                    budget.LastError = double.IsNaN(parameters[j])
                        ? MathErrorCode.NonFiniteResult
                        : MathErrorCode.ArithmeticOverflow;
                    return false;
                }

                if (!paramScope.TryPush(_paramNames[j], validParam, out BoundVariableScope nextParamScope))
                {
                    budget.LastError = MathErrorCode.BudgetExceeded;
                    return false;
                }

                paramScope = nextParamScope;
            }

            for (int i = 0; i < _observationCount; i++)
            {
                if (!paramScope.TryPush(_xVarName, _xs[i], out BoundVariableScope obsScope))
                {
                    budget.LastError = MathErrorCode.BudgetExceeded;
                    return false;
                }

                CalculatorOutcome outcome = CalculatorEvaluator.EvaluateWithScope(
                    _body,
                    in _scope,
                    _limits,
                    ref budget,
                    in obsScope);
                if (outcome.Error is { } err)
                {
                    FunctorFailureBridge.Record(ref budget, err);
                    return false;
                }

                double r = (double)outcome.Value!.Value - _ys[i];
                if (!double.IsFinite(r))
                {
                    budget.LastError = double.IsNaN(r)
                        ? MathErrorCode.NonFiniteResult
                        : MathErrorCode.ArithmeticOverflow;
                    return false;
                }

                residuals[i] = r;
            }

            return true;
        }
    }

    private static DslEvalOutcome EvaluateCalcGradNd(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        IReadOnlyList<CalcNode> args = call.Arguments;
        if (args[1] is not ArrayLiteralNode varsLiteral ||
            varsLiteral.Elements.Count < 1 ||
            varsLiteral.Elements.Count > DslCalculusV12Math.MaxGradHessDim)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[1]),
                $"'{call.Name}' requires a literal array of 1..{DslCalculusV12Math.MaxGradHessDim} variable identifiers.",
                call.Name);
        }

        int dim = varsLiteral.Elements.Count;
        if (!TryReadIdentifierList(call, varsLiteral, null, out string[] varNames, out DslEvalOutcome nameFailure))
        {
            return nameFailure;
        }

        DslEvalOutcome x0Outcome = CalculatorEvaluator.EvaluateValue(args[2], in scope, limits, ref budget, in boundScope, ref arena);
        if (x0Outcome.Error is not null)
        {
            return x0Outcome;
        }

        if (!x0Outcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[2]),
                $"'{call.Name}' requires a 1D evaluation point array as its third argument.",
                call.Name);
        }

        if (x0Outcome.Value.Array.Length != dim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        double h = 0.0;
        if (args.Count >= 4)
        {
            if (!TryEvaluateScalarArg(args[3], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal hDec, out CalculatorOutcome hErr))
            {
                return CalculatorArrayFunctions.ToEvalOutcome(hErr);
            }

            h = (double)hDec;
            if (h <= 0.0)
            {
                return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, call.NamePosition, call.Name);
            }
        }

        Span<double> x0Buf = stackalloc double[dim];
        ReadOnlySpan<decimal> x0Slice = arena.GetSlice(x0Outcome.Value.Array);
        for (int i = 0; i < dim; i++)
        {
            x0Buf[i] = (double)x0Slice[i];
        }

        Span<double> gradOut = stackalloc double[dim];
        DslEvalScope bodyScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
        var functor = new AstNdScalarFunction(args[0], varNames, in bodyScope, limits, in boundScope);

        MathErrorCode err = DslCalculusV12Math.CalcGradNd(functor, x0Buf, h, gradOut, ref budget);
        if (err != MathErrorCode.None)
        {
            return CalculatorArrayFunctions.ToEvalOutcome(
                FunctorFailureBridge.ToOutcome(err, ref budget, call.NamePosition, call.Name));
        }

        return CalculatorMatrixFunctions.NarrowArrayResult(gradOut, call.NamePosition, call.Name, ref arena);
    }

    private static DslEvalOutcome EvaluateCalcHessianNd(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        IReadOnlyList<CalcNode> args = call.Arguments;
        if (args[1] is not ArrayLiteralNode varsLiteral ||
            varsLiteral.Elements.Count < 1 ||
            varsLiteral.Elements.Count > DslCalculusV12Math.MaxGradHessDim)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[1]),
                $"'{call.Name}' requires a literal array of 1..{DslCalculusV12Math.MaxGradHessDim} variable identifiers.",
                call.Name);
        }

        int dim = varsLiteral.Elements.Count;
        if (!TryReadIdentifierList(call, varsLiteral, null, out string[] varNames, out DslEvalOutcome nameFailure))
        {
            return nameFailure;
        }

        DslEvalOutcome x0Outcome = CalculatorEvaluator.EvaluateValue(args[2], in scope, limits, ref budget, in boundScope, ref arena);
        if (x0Outcome.Error is not null)
        {
            return x0Outcome;
        }

        if (!x0Outcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[2]),
                $"'{call.Name}' requires a 1D evaluation point array as its third argument.",
                call.Name);
        }

        if (x0Outcome.Value.Array.Length != dim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        double h = 0.0;
        if (args.Count >= 4)
        {
            if (!TryEvaluateScalarArg(args[3], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal hDec, out CalculatorOutcome hErr))
            {
                return CalculatorArrayFunctions.ToEvalOutcome(hErr);
            }

            h = (double)hDec;
            if (h <= 0.0)
            {
                return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, call.NamePosition, call.Name);
            }
        }

        Span<double> x0Buf = stackalloc double[dim];
        ReadOnlySpan<decimal> x0Slice = arena.GetSlice(x0Outcome.Value.Array);
        for (int i = 0; i < dim; i++)
        {
            x0Buf[i] = (double)x0Slice[i];
        }

        // dim <= 8 => dim * dim <= 64
        Span<double> hessOut = stackalloc double[dim * dim];
        DslEvalScope bodyScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
        var functor = new AstNdScalarFunction(args[0], varNames, in bodyScope, limits, in boundScope);

        MathErrorCode err = DslCalculusV12Math.CalcHessianNd(functor, x0Buf, h, hessOut, ref budget);
        if (err != MathErrorCode.None)
        {
            return CalculatorArrayFunctions.ToEvalOutcome(
                FunctorFailureBridge.ToOutcome(err, ref budget, call.NamePosition, call.Name));
        }

        return CalculatorMatrixFunctions.NarrowArrayResult(hessOut, call.NamePosition, call.Name, ref arena);
    }

    private static DslEvalOutcome EvaluateOptNlls(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        IReadOnlyList<CalcNode> args = call.Arguments;
        if (args[1] is not IdentifierNode xVar || xVar.Name is "nan" or "inf")
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[1]),
                $"'{call.Name}' requires a finite x-variable identifier as its second argument.",
                call.Name);
        }

        if (args[2] is not ArrayLiteralNode paramVarsLiteral ||
            paramVarsLiteral.Elements.Count < 1 ||
            paramVarsLiteral.Elements.Count > DslOptimizationV12Math.MaxNllsParams)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[2]),
                $"'{call.Name}' requires a literal array of 1..{DslOptimizationV12Math.MaxNllsParams} parameter identifiers.",
                call.Name);
        }

        int p = paramVarsLiteral.Elements.Count;
        if (!TryReadIdentifierList(call, paramVarsLiteral, xVar.Name, out string[] paramNames, out DslEvalOutcome nameFailure))
        {
            return nameFailure;
        }

        DslEvalOutcome xsOutcome = CalculatorEvaluator.EvaluateValue(args[3], in scope, limits, ref budget, in boundScope, ref arena);
        if (xsOutcome.Error is not null)
        {
            return xsOutcome;
        }

        DslEvalOutcome ysOutcome = CalculatorEvaluator.EvaluateValue(args[4], in scope, limits, ref budget, in boundScope, ref arena);
        if (ysOutcome.Error is not null)
        {
            return ysOutcome;
        }

        DslEvalOutcome p0Outcome = CalculatorEvaluator.EvaluateValue(args[5], in scope, limits, ref budget, in boundScope, ref arena);
        if (p0Outcome.Error is not null)
        {
            return p0Outcome;
        }

        if (!xsOutcome.Value.IsArray || !ysOutcome.Value.IsArray || !p0Outcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                call.NamePosition,
                $"'{call.Name}' requires 1D arrays for xs, ys, and p0.",
                call.Name);
        }

        int m = xsOutcome.Value.Array.Length;
        if (m != ysOutcome.Value.Array.Length || p0Outcome.Value.Array.Length != p)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        if (m < p || m > DslOptimizationV12Math.MaxNllsObservations || m > arena.EffectiveMaxArrayLength)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, call.NamePosition, call.Name);
        }

        double tol = DslTolerance.DefaultTol;
        if (args.Count >= 7)
        {
            if (!TryEvaluateScalarArg(args[6], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal tolDec, out CalculatorOutcome tolErr))
            {
                return CalculatorArrayFunctions.ToEvalOutcome(tolErr);
            }

            tol = (double)tolDec;
        }

        int maxIter = DefaultNllsMaxIter;
        if (args.Count >= 8)
        {
            if (!TryEvaluateScalarArg(args[7], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal maxIterDec, out CalculatorOutcome maxIterErr))
            {
                return CalculatorArrayFunctions.ToEvalOutcome(maxIterErr);
            }

            if (!DslMathValidation.TryReadInt32InRange(maxIterDec, 1, MaxNllsMaxIter, out maxIter))
            {
                return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, call.NamePosition, call.Name);
            }
        }

        Span<double> p0Buf = stackalloc double[p];
        ReadOnlySpan<decimal> p0Slice = arena.GetSlice(p0Outcome.Value.Array);
        for (int j = 0; j < p; j++)
        {
            p0Buf[j] = (double)p0Slice[j];
        }

        decimal[]? xsPool = null;
        double[]? ysPool = null;
        try
        {
            xsPool = LargeBufferPool<decimal>.Rent(m);
            ysPool = LargeBufferPool<double>.Rent(m);
            arena.GetSlice(xsOutcome.Value.Array).CopyTo(xsPool);
            ReadOnlySpan<decimal> ysSlice = arena.GetSlice(ysOutcome.Value.Array);
            for (int i = 0; i < m; i++)
            {
                ysPool[i] = (double)ysSlice[i];
            }

            Span<double> pOut = stackalloc double[p];
            DslEvalScope bodyScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
            var residualFunc = new AstCurveFitResidualFunction(
                args[0],
                xVar.Name,
                paramNames,
                xsPool,
                ysPool,
                m,
                in bodyScope,
                limits,
                in boundScope);

            MathErrorCode err = DslOptimizationV12Math.OptNlls(residualFunc, p0Buf, tol, maxIter, pOut, ref budget);
            if (err != MathErrorCode.None)
            {
                return CalculatorArrayFunctions.ToEvalOutcome(
                    FunctorFailureBridge.ToOutcome(err, ref budget, call.NamePosition, call.Name));
            }

            return CalculatorMatrixFunctions.NarrowArrayResult(pOut, call.NamePosition, call.Name, ref arena);
        }
        finally
        {
            if (ysPool is not null)
            {
                LargeBufferPool<double>.Return(ysPool);
            }
            if (xsPool is not null)
            {
                LargeBufferPool<decimal>.Return(xsPool);
            }
        }
    }
}
