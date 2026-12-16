using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Evaluator dispatch for Phase 4 AST-bound 1D higher-order numerical analysis and quadrature functions
/// (<c>diff_central</c>, <c>root_brent</c>, <c>root_newton</c>, <c>root_secant</c>,
/// <c>quad_trapz</c>, <c>quad_simpson</c>, <c>quad_de</c>, <c>quad_gauss_legendre</c>, <c>quad_gk21</c>, <c>quad_romberg</c>).
/// Argument 0 is an expression AST and argument 1 is the dummy variable identifier.
/// </summary>
internal static partial class CalculatorHigherOrderFunctions
{
    internal const double DefaultTolerance = 1e-10;
    internal const decimal DefaultToleranceDecimal = 1e-10m;

    public static bool IsHigherOrderFunction(string name) => name is
        "diff_central" or
        "root_brent" or
        "root_newton" or
        "root_secant" or
        "quad_trapz" or
        "quad_simpson" or
        "quad_de" or
        "quad_gauss_legendre" or
        "quad_gk21" or
        "quad_romberg" or
        "mc_integrate" or
        "mc_integrate_se" or
        "mc_integrate_nd" or
        "mc_integrate_nd_se" or
        "fd_forward" or
        "fd_backward" or
        "fd_central" or
        "fd_second" or
        "fd_richardson" or
        "quad_gauss_chebyshev" or
        "quad_gauss_laguerre" or
        "quad_gauss_hermite" or
        "quad_gauss_jacobi" or
        "quad_gauss_lobatto" or
        "ode_rk4" or
        "ode_rk45" or
        "opt_brent" or
        "opt_golden" or
        "opt_nelder_mead" or
        "opt_bfgs" or
        "sigma" or
        "prod_over" or
        "arr_map" or
        "arr_filter" or
        "arr_reduce" or
        "arr_scan" or
        "arr_zip_map" or
        "arr_scan_state" or
        "arr_reduce_state" or
        "arr_rolling_map" or
        "quad2d_gk" or
        "opt_lbfgsb" or
        "fsolve" or
        "ode_bdf2" or
        "inv_func" or
        "arr_zip_rolling_map" or
        "calc_grad_nd" or
        "calc_hessian_nd" or
        "opt_nlls";

    /// <summary>True for the higher-order functions whose argument 2 is a literal array declaring the state variables (<c>yVars</c>).</summary>
    public static bool DeclaresStateVariables(string name) => name is "ode_rk4" or "ode_rk45" or "ode_bdf2" or "opt_nlls";

    /// <summary>
    /// Evaluates a higher-order call. Scalar-valued functions return a scalar; <c>ode_rk4</c>, <c>ode_rk45</c>,
    /// <c>opt_nelder_mead</c> and <c>opt_bfgs</c> return a 1D array allocated in <paramref name="arena"/>.
    /// </summary>
    public static DslEvalOutcome Evaluate(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        // A failure detail left by an earlier call must never be read as the result of this one.
        FunctorFailureBridge.Clear(ref budget);

        switch (call.Name)
        {
            case "ode_rk4":
            case "ode_rk45":
                return EvaluateOde(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "opt_nelder_mead":
            case "opt_bfgs":
                return EvaluateMultivariateOptimization(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "sigma":
            case "prod_over":
                return EvaluateBoundedSeriesCombinator(call, in scope, limits, ref budget, in boundScope, ref arena, isProduct: call.Name == "prod_over");

            case "arr_map":
            case "arr_filter":
                return EvaluateArrayMapOrFilter(call, in scope, limits, ref budget, in boundScope, ref arena, isFilter: call.Name == "arr_filter");

            case "arr_reduce":
                return EvaluateArrayReduce(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "arr_scan":
                return EvaluateArrayScan(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "arr_zip_map":
                return EvaluateArrayZipMap(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "arr_scan_state":
            case "arr_reduce_state":
                return EvaluateArrayScanOrReduceState(call, in scope, limits, ref budget, in boundScope, ref arena, isScan: call.Name == "arr_scan_state");

            case "arr_rolling_map":
                return EvaluateArrayRollingMap(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "arr_zip_rolling_map":
                return EvaluateArrayZipRollingMap(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "quad2d_gk":
                return EvaluateQuad2dGk(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "opt_lbfgsb":
                return EvaluateLbfgsb(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "fsolve":
                return EvaluateFsolve(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "ode_bdf2":
                return EvaluateOdeBdf2(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "calc_grad_nd":
                return EvaluateCalcGradNd(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "calc_hessian_nd":
                return EvaluateCalcHessianNd(call, in scope, limits, ref budget, in boundScope, ref arena);

            case "opt_nlls":
                return EvaluateOptNlls(call, in scope, limits, ref budget, in boundScope, ref arena);

            default:
                return CalculatorArrayFunctions.ToEvalOutcome(
                    EvaluateScalarResult(call, in scope, limits, ref budget, in boundScope, ref arena));
        }
    }

    private static CalculatorOutcome EvaluateScalarResult(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        IReadOnlyList<CalcNode> rawArgs = call.Arguments;
        if (call.Name is "mc_integrate_nd" or "mc_integrate_nd_se")
        {
            return EvaluateMcNd(call, in scope, limits, ref budget, in boundScope, ref arena);
        }

        if (rawArgs[1] is not IdentifierNode dummyVar)
        {
            return CalculatorEvaluator.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(rawArgs[1]),
                $"Higher-order function '{call.Name}' requires a dummy variable identifier as its second argument.",
                call.Name);
        }

        if (dummyVar.Name is "nan" or "inf")
        {
            return CalculatorEvaluator.Fail(
                CalculatorErrorCode.DomainError,
                dummyVar.Position,
                $"Non-finite identifier '{dummyVar.Name}' cannot be used as a bound variable.",
                dummyVar.Name);
        }

        int scalarCount = rawArgs.Count - 2;
        Span<decimal> scalars = stackalloc decimal[scalarCount];
        for (int i = 0; i < scalarCount; i++)
        {
            if (!TryEvaluateScalarArg(rawArgs[i + 2], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out scalars[i], out CalculatorOutcome argErr))
            {
                return argErr;
            }
        }

        DslEvalScope functorScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
        var fn = new AstScalarFunction(rawArgs[0], dummyVar.Name, in functorScope, limits, in boundScope);

        MathResult<double> rawResult;
        switch (call.Name)
        {
            case "diff_central":
            case "fd_central":
            {
                double x = (double)scalars[0];
                double h = scalarCount >= 2 ? (double)scalars[1] : 0.0;
                if (scalarCount >= 2 && scalars[1] <= 0m)
                {
                    return CalculatorEvaluator.Fail(
                        CalculatorErrorCode.DomainError,
                        call.NamePosition,
                        $"Step size h must be within [1e-9, 1e-2] in '{call.Name}'.",
                        call.Name);
                }

                rawResult = DslNumericalAnalysisMath.DiffCentral(fn, x, h, ref budget);
                break;
            }

            case "fd_forward":
                rawResult = DslFiniteDifferenceMath.FdForward(fn, (double)scalars[0], (double)scalars[1], ref budget);
                break;

            case "fd_backward":
                rawResult = DslFiniteDifferenceMath.FdBackward(fn, (double)scalars[0], (double)scalars[1], ref budget);
                break;

            case "fd_second":
                rawResult = DslFiniteDifferenceMath.FdSecond(fn, (double)scalars[0], (double)scalars[1], ref budget);
                break;

            case "fd_richardson":
            {
                int order = 2;
                if (scalarCount >= 3 && !DslMathValidation.TryReadInt32InRange(scalars[2], 1, DslFiniteDifferenceMath.MaxDiffOrder, out order))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                rawResult = DslFiniteDifferenceMath.FdRichardson(fn, (double)scalars[0], (double)scalars[1], order, ref budget);
                break;
            }

            case "mc_integrate":
            case "mc_integrate_se":
            {
                int maxSamples = limits.ExpansionMode == DslExpansionMode.ProfileExpanded
                    ? DslMonteCarloMath.ExpandedMaxSamples
                    : DslMonteCarloMath.MaxSamples;
                if (!DslMathValidation.TryReadInt32InRange(scalars[2], DslMonteCarloMath.MinSamples, maxSamples, out int nSamples) ||
                    !DslMathValidation.TryReadUInt64Seed(scalars[3], out ulong seed))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                int modeCode = 0;
                if (scalarCount >= 5 && !DslMathValidation.TryReadInt32InRange(scalars[4], 0, (int)MonteCarloMode.QuasiHalton, out modeCode))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                MathResult<McIntegrateResult> mcRes = DslMonteCarloMath.McIntegrate(
                    fn,
                    (double)scalars[0],
                    (double)scalars[1],
                    nSamples,
                    seed,
                    (MonteCarloMode)modeCode,
                    ref budget,
                    requireStandardError: call.Name == "mc_integrate_se",
                    maxSamples: maxSamples);
                rawResult = mcRes.IsOk
                    ? MathResult<double>.Ok(call.Name == "mc_integrate_se" ? mcRes.Value.StandardError : mcRes.Value.Value)
                    : MathResult<double>.Fail(mcRes.Error);
                break;
            }

            case "root_brent":
            {
                double a = (double)scalars[0];
                double b = (double)scalars[1];
                double tol = scalarCount >= 3 ? (double)scalars[2] : DefaultTolerance;
                rawResult = DslNumericalAnalysisMath.RootBrent(fn, a, b, tol, ref budget);
                break;
            }

            case "inv_func":
            {
                double yTarget = (double)scalars[0];
                double a = (double)scalars[1];
                double b = (double)scalars[2];
                double tol = scalarCount >= 4 ? (double)scalars[3] : DefaultTolerance;
                var shifted = new ShiftedAstScalarFunction(fn, yTarget);
                rawResult = DslNumericalAnalysisMath.RootBrent(shifted, a, b, tol, ref budget);
                break;
            }

            case "root_newton":
            {
                double x0 = (double)scalars[0];
                double tol = scalarCount >= 2 ? (double)scalars[1] : DefaultTolerance;
                rawResult = DslNumericalAnalysisMath.RootNewtonNumeric(fn, x0, tol, ref budget);
                break;
            }

            case "root_secant":
            {
                double x0 = (double)scalars[0];
                double x1 = (double)scalars[1];
                double tol = scalarCount >= 3 ? (double)scalars[2] : DefaultTolerance;
                rawResult = DslNumericalAnalysisMath.RootSecant(fn, x0, x1, tol, ref budget);
                break;
            }

            case "quad_trapz":
            {
                if (!TryGetPositiveInt(scalars[2], out int n))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                rawResult = DslQuadratureMath.QuadTrapz(fn, (double)scalars[0], (double)scalars[1], n, ref budget);
                break;
            }

            case "quad_simpson":
            {
                if (!TryGetPositiveInt(scalars[2], out int n))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                rawResult = DslQuadratureMath.QuadSimpson(fn, (double)scalars[0], (double)scalars[1], n, ref budget);
                break;
            }

            case "quad_de":
            {
                double tol = scalarCount >= 3 ? (double)scalars[2] : DefaultTolerance;
                rawResult = DslQuadratureMath.QuadDe(fn, (double)scalars[0], (double)scalars[1], tol, ref budget);
                break;
            }

            case "quad_gauss_legendre":
            {
                if (!TryGetPositiveInt(scalars[2], out int n))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                rawResult = DslQuadratureMath.QuadGaussLegendre(fn, (double)scalars[0], (double)scalars[1], n, ref budget);
                break;
            }

            case "quad_gk21":
            {
                double tol = scalarCount >= 3 ? (double)scalars[2] : DefaultTolerance;
                rawResult = DslQuadratureMath.QuadGk21(fn, (double)scalars[0], (double)scalars[1], tol, ref budget);
                break;
            }

            case "quad_romberg":
            {
                double tol = scalarCount >= 3 ? (double)scalars[2] : DefaultTolerance;
                rawResult = DslQuadratureMath.QuadRomberg(fn, (double)scalars[0], (double)scalars[1], tol, ref budget);
                break;
            }

            case "quad_gauss_chebyshev":
            {
                if (!DslMathValidation.TryReadInt32InRange(scalars[0], 1, 2, out int kind) ||
                    !DslMathValidation.TryReadInt32InRange(scalars[1], 1, DslQuadratureMath.MaxChebyshevOrder, out int n))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                rawResult = DslQuadratureMath.QuadGaussChebyshevDsl(fn, kind, n, ref budget);
                break;
            }

            case "quad_gauss_laguerre":
            {
                if (!DslMathValidation.TryReadInt32InRange(scalars[1], 1, DslQuadratureMath.MaxDslGaussOrder, out int n))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                rawResult = DslQuadratureMath.QuadGaussLaguerreDsl(fn, (double)scalars[0], n, ref budget);
                break;
            }

            case "quad_gauss_hermite":
            {
                if (!DslMathValidation.TryReadInt32InRange(scalars[0], 1, DslQuadratureMath.MaxDslGaussOrder, out int n))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                rawResult = DslQuadratureMath.QuadGaussHermiteDsl(fn, n, ref budget);
                break;
            }

            case "quad_gauss_jacobi":
            {
                if (!DslMathValidation.TryReadInt32InRange(scalars[2], 1, DslQuadratureMath.MaxDslGaussOrder, out int n))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                rawResult = DslQuadratureMath.QuadGaussJacobiDsl(fn, (double)scalars[0], (double)scalars[1], n, ref budget);
                break;
            }

            case "quad_gauss_lobatto":
            {
                if (!DslMathValidation.TryReadInt32InRange(scalars[2], DslQuadratureMath.MinLobattoOrder, DslQuadratureMath.MaxDslGaussOrder, out int n))
                {
                    return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }

                rawResult = DslQuadratureMath.QuadGaussLobattoDsl(fn, (double)scalars[0], (double)scalars[1], n, ref budget);
                break;
            }

            case "opt_brent":
            {
                double tol = scalarCount >= 3 ? (double)scalars[2] : DslTolerance.DefaultTol;
                rawResult = DslOptimizationMath.OptBrent(fn, (double)scalars[0], (double)scalars[1], tol, ref budget);
                break;
            }

            case "opt_golden":
            {
                double tol = scalarCount >= 3 ? (double)scalars[2] : DslTolerance.DefaultTol;
                rawResult = DslOptimizationMath.OptGolden(fn, (double)scalars[0], (double)scalars[1], tol, ref budget);
                break;
            }

            default:
                throw new InvalidOperationException($"Unsupported higher-order function '{call.Name}'.");
        }

        if (!rawResult.IsOk)
        {
            return FunctorFailureBridge.ToOutcome(rawResult.Error, ref budget, call.NamePosition, call.Name);
        }

        return CalculatorElementaryFunctions.FromMathResult(
            DslElementaryMath.NarrowDouble(rawResult.Value),
            call.NamePosition,
            call.Name);
    }

    /// <summary>
    /// <c>ode_rk4(rhsExprs, tVar, yVars, t0, t1, y0, nSteps)</c> and <c>ode_rk45(rhsExprs, tVar, yVars, t0, t1, y0[, tol])</c>.
    /// The kernels reject <c>t0 == t1</c>; the DSL contract returns <c>y0</c> unchanged after all other arguments validated, so that case is answered here.
    /// </summary>
    private static DslEvalOutcome EvaluateOde(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        IReadOnlyList<CalcNode> args = call.Arguments;
        bool isRk4 = call.Name == "ode_rk4";

        if (args[0] is not ArrayLiteralNode rhsLiteral ||
            rhsLiteral.Elements.Count < 1 ||
            rhsLiteral.Elements.Count > DslNumericalAnalysisMath.MaxOdeDimension)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[0]),
                $"'{call.Name}' requires a literal array of 1..{DslNumericalAnalysisMath.MaxOdeDimension} right-hand-side expressions as its first argument.",
                call.Name);
        }

        int dim = rhsLiteral.Elements.Count;
        if (args[1] is not IdentifierNode tVar || tVar.Name is "nan" or "inf")
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[1]),
                $"'{call.Name}' requires a valid finite identifier as its independent variable (second argument).",
                call.Name);
        }

        if (args[2] is not ArrayLiteralNode stateLiteral)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[2]),
                $"'{call.Name}' requires a literal array of state variable identifiers as its third argument.",
                call.Name);
        }

        if (stateLiteral.Elements.Count != dim)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DimensionMismatch,
                CalculatorEvaluator.GetNodePosition(args[2]),
                $"'{call.Name}' has {dim} right-hand sides but {stateLiteral.Elements.Count} state variables.",
                call.Name);
        }

        if (!TryReadIdentifierList(call, stateLiteral, tVar.Name, out string[] stateNames, out DslEvalOutcome nameFailure))
        {
            return nameFailure;
        }

        if (!TryEvaluateScalarArg(args[3], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal t0, out CalculatorOutcome t0Error))
        {
            return CalculatorArrayFunctions.ToEvalOutcome(t0Error);
        }

        if (!TryEvaluateScalarArg(args[4], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal t1, out CalculatorOutcome t1Error))
        {
            return CalculatorArrayFunctions.ToEvalOutcome(t1Error);
        }

        DslEvalOutcome y0Outcome = CalculatorEvaluator.EvaluateValue(args[5], in scope, limits, ref budget, in boundScope, ref arena);
        if (y0Outcome.Error is not null)
        {
            return y0Outcome;
        }

        if (!y0Outcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[5]),
                $"'{call.Name}' requires a 1D initial state array as its sixth argument.",
                call.Name);
        }

        DslArrayHandle y0Handle = y0Outcome.Value.Array;
        if (y0Handle.Length != dim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        // ode_rk45 uses the DSL tolerance contract (DslTolerance): range [MinTol, MaxTol], default DefaultTol.
        int nSteps = 0;
        double tol = DslTolerance.DefaultTol;
        if (args.Count >= 7)
        {
            if (!TryEvaluateScalarArg(args[6], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal lastArg, out CalculatorOutcome lastError))
            {
                return CalculatorArrayFunctions.ToEvalOutcome(lastError);
            }

            if (isRk4)
            {
                if (!DslMathValidation.TryReadInt32InRange(lastArg, 1, DslNumericalAnalysisMath.MaxOdeSteps, out nSteps))
                {
                    return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }
            }
            else
            {
                tol = (double)lastArg;
                if (tol < DslTolerance.MinTol || tol > DslTolerance.MaxTol)
                {
                    return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, call.NamePosition, call.Name);
                }
            }
        }
        else if (isRk4)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.WrongArgumentCount,
                call.NamePosition,
                $"Function '{call.Name}' expects 7 arguments, got {args.Count}.",
                call.Name);
        }

        if (t0 == t1)
        {
            if (!arena.TryAllocate(dim, out DslArrayHandle copyHandle, out Span<decimal> copy))
            {
                return CalculatorMatrixFunctions.FailMath(MathErrorCode.BudgetExceeded, call.NamePosition, call.Name);
            }

            ReadOnlySpan<decimal> srcY0 = arena.GetSlice(y0Handle);
            for (int i = 0; i < dim; i++)
            {
                copy[i] = srcY0[i] == 0m ? 0m : srcY0[i];
            }
            return DslEvalOutcome.OkArray(copyHandle);
        }

        Span<double> y0 = stackalloc double[DslNumericalAnalysisMath.MaxOdeDimension];
        Span<double> yOut = stackalloc double[DslNumericalAnalysisMath.MaxOdeDimension];
        CalculatorMatrixFunctions.CopyToDouble(arena.GetSlice(y0Handle), y0.Slice(0, dim));

        DslEvalScope functorScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
        var system = new AstOdeSystem(rhsLiteral.Elements, tVar.Name, stateNames, in functorScope, limits, in boundScope);
        MathErrorCode err = isRk4
            ? DslNumericalAnalysisMath.OdeRk4(system, (double)t0, (double)t1, y0.Slice(0, dim), nSteps, yOut.Slice(0, dim), ref budget)
            : DslNumericalAnalysisMath.OdeRk45(system, (double)t0, (double)t1, y0.Slice(0, dim), tol, yOut.Slice(0, dim), ref budget);
        if (err != MathErrorCode.None)
        {
            return CalculatorArrayFunctions.ToEvalOutcome(FunctorFailureBridge.ToOutcome(err, ref budget, call.NamePosition, call.Name));
        }

        return CalculatorMatrixFunctions.NarrowArrayResult(yOut.Slice(0, dim), call.NamePosition, call.Name, ref arena);
    }

    /// <summary><c>opt_nelder_mead(expr, vars, x0[, tol])</c> and <c>opt_bfgs(expr, vars, x0[, tol])</c>; the result is the minimizer as a 1D array.</summary>
    private static DslEvalOutcome EvaluateMultivariateOptimization(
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
            varsLiteral.Elements.Count > DslOptimizationMath.MaxOptDimensions)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[1]),
                $"'{call.Name}' requires a literal array of 1..{DslOptimizationMath.MaxOptDimensions} dummy variable identifiers.",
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
                $"'{call.Name}' requires a 1D start vector as its third argument.",
                call.Name);
        }

        if (x0Outcome.Value.Array.Length != dim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        double tol = DslTolerance.DefaultTol;
        if (args.Count >= 4)
        {
            if (!TryEvaluateScalarArg(args[3], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal tolDecimal, out CalculatorOutcome tolError))
            {
                return CalculatorArrayFunctions.ToEvalOutcome(tolError);
            }

            tol = (double)tolDecimal;
        }

        if (!TryEvaluateMaxIterArg(
                args.Count >= 5 ? args[4] : null,
                in scope,
                limits,
                ref budget,
                in boundScope,
                ref arena,
                call.Name,
                call.NamePosition,
                out int maxIter,
                out int maxAllowedIter,
                out DslEvalOutcome maxIterFailure))
        {
            return maxIterFailure;
        }

        Span<double> x0 = stackalloc double[DslOptimizationMath.MaxOptDimensions];
        Span<double> xOut = stackalloc double[DslOptimizationMath.MaxOptDimensions];
        CalculatorMatrixFunctions.CopyToDouble(arena.GetSlice(x0Outcome.Value.Array), x0.Slice(0, dim));

        DslEvalScope functorScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
        var objective = new AstNdScalarFunction(args[0], varNames, in functorScope, limits, in boundScope);
        MathErrorCode err = call.Name == "opt_bfgs"
            ? DslOptimizationMath.OptBfgs(objective, x0.Slice(0, dim), tol, xOut.Slice(0, dim), ref budget, maxIter, maxAllowedIter)
            : DslOptimizationMath.OptNelderMead(objective, x0.Slice(0, dim), tol, xOut.Slice(0, dim), ref budget, maxIter, maxAllowedIter);
        if (err != MathErrorCode.None)
        {
            return CalculatorArrayFunctions.ToEvalOutcome(FunctorFailureBridge.ToOutcome(err, ref budget, call.NamePosition, call.Name));
        }

        return CalculatorMatrixFunctions.NarrowArrayResult(xOut.Slice(0, dim), call.NamePosition, call.Name, ref arena);
    }

    private static bool TryEvaluateMaxIterArg(
        CalcNode? maxIterNode,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena,
        string functionName,
        int position,
        out int maxIter,
        out int maxAllowedIter,
        out DslEvalOutcome failure)
    {
        maxAllowedIter = limits.ExpansionMode == DslExpansionMode.ProfileExpanded
            ? DslOptimizationMath.ExpandedMaxNdIterations
            : DslOptimizationMath.MaxNdIterations;
        maxIter = DslOptimizationMath.MaxNdIterations;
        failure = default;

        if (maxIterNode is null)
        {
            return true;
        }

        if (!TryEvaluateScalarArg(maxIterNode, in scope, limits, ref budget, in boundScope, ref arena, functionName, out decimal maxIterDecimal, out CalculatorOutcome maxIterErr))
        {
            failure = CalculatorArrayFunctions.ToEvalOutcome(maxIterErr);
            return false;
        }

        if (!DslMathValidation.TryReadInt32InRange(maxIterDecimal, 1, maxAllowedIter, out maxIter))
        {
            failure = DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                position,
                $"Function '{functionName}' maxIter must be an integer in [1, {maxAllowedIter}].");
            return false;
        }

        return true;
    }

    /// <summary>Reads a literal array of pairwise distinct, finite identifiers (optionally also distinct from <paramref name="reservedName"/>).</summary>
    private static bool TryReadIdentifierList(
        CallNode call,
        ArrayLiteralNode literal,
        string? reservedName,
        out string[] names,
        out DslEvalOutcome failure)
    {
        int count = literal.Elements.Count;
        names = new string[count];
        for (int i = 0; i < count; i++)
        {
            if (literal.Elements[i] is not IdentifierNode id || id.Name is "nan" or "inf")
            {
                failure = DslEvalOutcome.Fail(
                    CalculatorErrorCode.DomainError,
                    CalculatorEvaluator.GetNodePosition(literal.Elements[i]),
                    $"Dummy variable {i} in '{call.Name}' must be a valid finite identifier.",
                    call.Name);
                return false;
            }

            bool duplicate = reservedName is not null && string.Equals(reservedName, id.Name, StringComparison.Ordinal);
            for (int prev = 0; prev < i && !duplicate; prev++)
            {
                duplicate = string.Equals(names[prev], id.Name, StringComparison.Ordinal);
            }

            if (duplicate)
            {
                failure = DslEvalOutcome.Fail(
                    CalculatorErrorCode.DomainError,
                    id.Position,
                    $"Duplicate dummy variable '{id.Name}' in '{call.Name}'.",
                    id.Name);
                return false;
            }

            names[i] = id.Name;
        }

        failure = default;
        return true;
    }

    private static CalculatorOutcome EvaluateMcNd(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        IReadOnlyList<CalcNode> rawArgs = call.Arguments;
        if (rawArgs[1] is not ArrayLiteralNode varsLiteral ||
            varsLiteral.Elements.Count < 1 ||
            varsLiteral.Elements.Count > DslMonteCarloMath.MaxDimensions)
        {
            return CalculatorEvaluator.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(rawArgs[1]),
                $"Higher-order function '{call.Name}' requires a literal array of 1..{DslMonteCarloMath.MaxDimensions} dummy variable identifiers.",
                call.Name);
        }

        int dim = varsLiteral.Elements.Count;
        var varNames = new string[dim];
        for (int i = 0; i < dim; i++)
        {
            if (varsLiteral.Elements[i] is not IdentifierNode id || id.Name is "nan" or "inf")
            {
                return CalculatorEvaluator.Fail(
                    CalculatorErrorCode.DomainError,
                    CalculatorEvaluator.GetNodePosition(varsLiteral.Elements[i]),
                    $"Dummy variable {i} in '{call.Name}' must be a valid finite identifier.",
                    call.Name);
            }

            for (int prev = 0; prev < i; prev++)
            {
                if (string.Equals(varNames[prev], id.Name, StringComparison.Ordinal))
                {
                    return CalculatorEvaluator.Fail(
                        CalculatorErrorCode.DomainError,
                        id.Position,
                        $"Duplicate dummy variable '{id.Name}' in '{call.Name}'.",
                        id.Name);
                }
            }

            varNames[i] = id.Name;
        }

        DslEvalOutcome loOutcome = CalculatorEvaluator.EvaluateValue(rawArgs[2], in scope, limits, ref budget, in boundScope, ref arena);
        if (loOutcome.Error is { } loErr) return new CalculatorOutcome(null, loErr);
        DslEvalOutcome hiOutcome = CalculatorEvaluator.EvaluateValue(rawArgs[3], in scope, limits, ref budget, in boundScope, ref arena);
        if (hiOutcome.Error is { } hiErr) return new CalculatorOutcome(null, hiErr);

        if (!loOutcome.Value.IsArray || !hiOutcome.Value.IsArray)
        {
            return CalculatorEvaluator.Fail(
                CalculatorErrorCode.DomainError,
                call.NamePosition,
                $"'{call.Name}' requires 1D lower and upper bound arrays.",
                call.Name);
        }

        ReadOnlySpan<decimal> loDec = arena.GetSlice(loOutcome.Value.Array);
        ReadOnlySpan<decimal> hiDec = arena.GetSlice(hiOutcome.Value.Array);
        if (loDec.Length != dim || hiDec.Length != dim)
        {
            return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        int tailCount = rawArgs.Count - 4;
        Span<decimal> tail = stackalloc decimal[tailCount];
        for (int i = 0; i < tailCount; i++)
        {
            if (!TryEvaluateScalarArg(rawArgs[4 + i], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out tail[i], out CalculatorOutcome tailErr))
            {
                return tailErr;
            }
        }

        int maxSamples = limits.ExpansionMode == DslExpansionMode.ProfileExpanded
            ? DslMonteCarloMath.ExpandedMaxSamples
            : DslMonteCarloMath.MaxSamples;
        if (!DslMathValidation.TryReadInt32InRange(tail[0], DslMonteCarloMath.MinSamples, maxSamples, out int nSamples) ||
            !DslMathValidation.TryReadUInt64Seed(tail[1], out ulong seed))
        {
            return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
        }

        int modeCode = 0;
        if (tailCount >= 3 && !DslMathValidation.TryReadInt32InRange(tail[2], 0, (int)MonteCarloMode.QuasiHalton, out modeCode))
        {
            return CalculatorElementaryFunctions.FromMathError(MathErrorCode.DomainError, call.NamePosition, call.Name);
        }

        Span<double> lower = stackalloc double[dim];
        Span<double> upper = stackalloc double[dim];
        CalculatorMatrixFunctions.CopyToDouble(loDec, lower);
        CalculatorMatrixFunctions.CopyToDouble(hiDec, upper);

        DslEvalScope functorScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
        var fnNd = new AstNdScalarFunction(rawArgs[0], varNames, in functorScope, limits, in boundScope);
        MathResult<McIntegrateResult> mcRes = DslMonteCarloMath.McIntegrateNd(
            fnNd,
            lower,
            upper,
            nSamples,
            seed,
            (MonteCarloMode)modeCode,
            ref budget,
            requireStandardError: call.Name == "mc_integrate_nd_se",
            maxSamples: maxSamples);
        if (!mcRes.IsOk)
        {
            return FunctorFailureBridge.ToOutcome(mcRes.Error, ref budget, call.NamePosition, call.Name);
        }

        double val = call.Name == "mc_integrate_nd_se" ? mcRes.Value.StandardError : mcRes.Value.Value;
        return CalculatorElementaryFunctions.FromMathResult(
            DslElementaryMath.NarrowDouble(val),
            call.NamePosition,
            call.Name);
    }

    private static bool TryEvaluateScalarArg(
        CalcNode node,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena,
        string callerName,
        out decimal value,
        out CalculatorOutcome errorOutcome)
    {
        DslEvalOutcome outcome = CalculatorEvaluator.EvaluateValue(node, in scope, limits, ref budget, in boundScope, ref arena);
        if (outcome.Error is { } err)
        {
            value = 0m;
            errorOutcome = new CalculatorOutcome(null, err);
            return false;
        }

        if (outcome.Value.IsArray)
        {
            value = 0m;
            errorOutcome = CalculatorEvaluator.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(node),
                $"Scalar argument in '{callerName}' cannot evaluate to an array.",
                callerName);
            return false;
        }

        value = outcome.Value.Scalar;
        errorOutcome = default;
        return true;
    }

    private static bool TryGetPositiveInt(decimal value, out int integer)
    {
        if (value == decimal.Truncate(value) && value >= 1m && value <= int.MaxValue)
        {
            integer = (int)value;
            return true;
        }

        integer = 0;
        return false;
    }

    private const int MaxSeriesBoundMagnitude = 1_000_000;

    private static bool TryReadDummyIdentifier(
        CalcNode node,
        string callerName,
        out string identifier,
        out DslEvalOutcome errorOutcome)
    {
        if (node is not IdentifierNode id || id.Name is "nan" or "inf")
        {
            identifier = string.Empty;
            errorOutcome = DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(node),
                $"'{callerName}' requires a valid finite dummy variable identifier.",
                callerName);
            return false;
        }

        identifier = id.Name;
        errorOutcome = default;
        return true;
    }

    private static DslEvalOutcome EvaluateBoundedSeriesCombinator(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena,
        bool isProduct)
    {
        if (!TryReadDummyIdentifier(call.Arguments[1], call.Name, out string varName, out DslEvalOutcome idErr))
        {
            return idErr;
        }

        if (!TryEvaluateScalarArg(call.Arguments[2], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal startDec, out CalculatorOutcome startErr))
        {
            return CalculatorArrayFunctions.ToEvalOutcome(startErr);
        }

        if (!TryEvaluateScalarArg(call.Arguments[3], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal endDec, out CalculatorOutcome endErr))
        {
            return CalculatorArrayFunctions.ToEvalOutcome(endErr);
        }

        if (!DslMathValidation.TryReadInt32InRange(startDec, -MaxSeriesBoundMagnitude, MaxSeriesBoundMagnitude, out int start) ||
            !DslMathValidation.TryReadInt32InRange(endDec, -MaxSeriesBoundMagnitude, MaxSeriesBoundMagnitude, out int end))
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                call.NamePosition,
                $"'{call.Name}' bounds must be integers within [{-MaxSeriesBoundMagnitude}, {MaxSeriesBoundMagnitude}].",
                call.Name);
        }

        if (start > end)
        {
            return DslEvalOutcome.Ok(isProduct ? 1m : 0m);
        }

        int maxIterations = arena.EffectiveMaxArrayLength;
        if ((long)end - start + 1L > maxIterations)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                call.NamePosition,
                $"'{call.Name}' iteration count exceeds {maxIterations}.",
                call.Name);
        }

        decimal acc = isProduct ? 1m : 0m;
        for (int idx = start; idx <= end; idx++)
        {
            if (!budget.TryConsume(1))
            {
                return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Execution budget exceeded.", call.Name);
            }

            if (!boundScope.TryPush(varName, idx, out BoundVariableScope iterScope))
            {
                return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Bound variable depth exceeded.", call.Name);
            }

            int stepCursor = arena.Cursor;
            DslEvalOutcome stepOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[0], in scope, limits, ref budget, in iterScope, ref arena);
            arena.RestoreCursor(stepCursor);
            if (stepOutcome.Error is not null)
            {
                return stepOutcome;
            }

            if (stepOutcome.Value.IsArray)
            {
                return DslEvalOutcome.Fail(
                    CalculatorErrorCode.DomainError,
                    CalculatorEvaluator.GetNodePosition(call.Arguments[0]),
                    $"'{call.Name}' body must evaluate to a scalar.",
                    call.Name);
            }

            try
            {
                acc = isProduct
                    ? checked(acc * stepOutcome.Value.Scalar)
                    : checked(acc + stepOutcome.Value.Scalar);
            }
            catch (OverflowException)
            {
                return DslEvalOutcome.Fail(CalculatorErrorCode.ArithmeticOverflow, call.NamePosition, $"Arithmetic overflow in '{call.Name}'.", call.Name);
            }
        }

        return DslEvalOutcome.Ok(acc);
    }

    private static DslEvalOutcome EvaluateArrayMapOrFilter(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena,
        bool isFilter)
    {
        if (!TryReadDummyIdentifier(call.Arguments[1], call.Name, out string varName, out DslEvalOutcome idErr))
        {
            return idErr;
        }

        DslEvalOutcome arrOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[2], in scope, limits, ref budget, in boundScope, ref arena);
        if (arrOutcome.Error is not null)
        {
            return arrOutcome;
        }

        if (!arrOutcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(call.Arguments[2]),
                $"'{call.Name}' requires a 1D array as its third argument.",
                call.Name);
        }

        int count = arrOutcome.Value.Array.Length;
        if (count == 0)
        {
            if (!arena.TryAllocate(0, out DslArrayHandle emptyHandle, out _))
            {
                return DslEvalOutcome.ArrayArenaExceeded(call.NamePosition, call.Name, 0, in arena);
            }

            return DslEvalOutcome.OkArray(emptyHandle);
        }

        decimal[]? rentedScratch = count > MathBufferLimits.StackAllocThreshold
            ? ArrayPool<decimal>.Shared.Rent(checked(2 * count))
            : null;
        try
        {
            Span<decimal> sourceCopy = rentedScratch is null
                ? stackalloc decimal[count]
                : rentedScratch.AsSpan(0, count);
            arena.GetSlice(arrOutcome.Value.Array).CopyTo(sourceCopy);

            Span<decimal> results = rentedScratch is null
                ? stackalloc decimal[count]
                : rentedScratch.AsSpan(count, count);
            int outCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (!budget.TryConsume(1))
                {
                    return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Execution budget exceeded.", call.Name);
                }

                if (!boundScope.TryPush(varName, sourceCopy[i], out BoundVariableScope iterScope))
                {
                    return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Bound variable depth exceeded.", call.Name);
                }

                int stepCursor = arena.Cursor;
                DslEvalOutcome stepOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[0], in scope, limits, ref budget, in iterScope, ref arena);
                arena.RestoreCursor(stepCursor);
                if (stepOutcome.Error is not null)
                {
                    return stepOutcome;
                }

                if (stepOutcome.Value.IsArray)
                {
                    return DslEvalOutcome.Fail(
                        CalculatorErrorCode.DomainError,
                        CalculatorEvaluator.GetNodePosition(call.Arguments[0]),
                        $"'{call.Name}' body must evaluate to a scalar.",
                        call.Name);
                }

                if (isFilter)
                {
                    if (stepOutcome.Value.Scalar != 0m)
                    {
                        results[outCount++] = sourceCopy[i];
                    }
                }
                else
                {
                    results[outCount++] = stepOutcome.Value.Scalar;
                }
            }

            if (!arena.TryAllocate(outCount, out DslArrayHandle outHandle, out Span<decimal> outSlice))
            {
                return DslEvalOutcome.ArrayArenaExceeded(call.NamePosition, call.Name, outCount, in arena);
            }

            results.Slice(0, outCount).CopyTo(outSlice);
            return DslEvalOutcome.OkArray(outHandle);
        }
        finally
        {
            if (rentedScratch is not null)
            {
                ArrayPool<decimal>.Shared.Return(rentedScratch, clearArray: true);
            }
        }
    }

    private static DslEvalOutcome EvaluateArrayReduce(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        if (!TryReadDummyIdentifier(call.Arguments[1], call.Name, out string accVar, out DslEvalOutcome accErr))
        {
            return accErr;
        }

        if (!TryReadDummyIdentifier(call.Arguments[2], call.Name, out string itemVar, out DslEvalOutcome itemErr))
        {
            return itemErr;
        }

        if (string.Equals(accVar, itemVar, StringComparison.Ordinal))
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(call.Arguments[2]),
                $"Duplicate dummy variable '{itemVar}' in '{call.Name}'.",
                itemVar);
        }

        DslEvalOutcome arrOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[3], in scope, limits, ref budget, in boundScope, ref arena);
        if (arrOutcome.Error is not null)
        {
            return arrOutcome;
        }

        if (!arrOutcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(call.Arguments[3]),
                $"'{call.Name}' requires a 1D array as its fourth argument.",
                call.Name);
        }

        if (!TryEvaluateScalarArg(call.Arguments[4], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal acc, out CalculatorOutcome initErr))
        {
            return CalculatorArrayFunctions.ToEvalOutcome(initErr);
        }

        int count = arrOutcome.Value.Array.Length;
        if (count == 0)
        {
            return DslEvalOutcome.Ok(acc);
        }

        decimal[]? rentedSource = count > MathBufferLimits.StackAllocThreshold
            ? ArrayPool<decimal>.Shared.Rent(count)
            : null;
        try
        {
            Span<decimal> sourceCopy = rentedSource is null
                ? stackalloc decimal[count]
                : rentedSource.AsSpan(0, count);
            arena.GetSlice(arrOutcome.Value.Array).CopyTo(sourceCopy);

            for (int i = 0; i < count; i++)
            {
                if (!budget.TryConsume(1))
                {
                    return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Execution budget exceeded.", call.Name);
                }

                if (!boundScope.TryPush(accVar, acc, out BoundVariableScope iterScope1) ||
                    !iterScope1.TryPush(itemVar, sourceCopy[i], out BoundVariableScope iterScope2))
                {
                    return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Bound variable depth exceeded.", call.Name);
                }

                int stepCursor = arena.Cursor;
                DslEvalOutcome stepOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[0], in scope, limits, ref budget, in iterScope2, ref arena);
                arena.RestoreCursor(stepCursor);
                if (stepOutcome.Error is not null)
                {
                    return stepOutcome;
                }

                if (stepOutcome.Value.IsArray)
                {
                    return DslEvalOutcome.Fail(
                        CalculatorErrorCode.DomainError,
                        CalculatorEvaluator.GetNodePosition(call.Arguments[0]),
                        $"'{call.Name}' body must evaluate to a scalar.",
                        call.Name);
                }

                acc = stepOutcome.Value.Scalar;
            }

            return DslEvalOutcome.Ok(acc);
        }
        finally
        {
            if (rentedSource is not null)
            {
                ArrayPool<decimal>.Shared.Return(rentedSource, clearArray: true);
            }
        }
    }

    /// <summary>
    /// <c>arr_scan(expr, accVar, itemVar, arr, init)</c>: running fold returning every intermediate accumulator (length <c>len(arr)</c>).
    /// <c>init</c> is validated even when <c>arr</c> is empty; the body then runs zero times.
    /// </summary>
    private static DslEvalOutcome EvaluateArrayScan(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        if (!TryReadDistinctDummyPair(call, out string accVar, out string itemVar, out DslEvalOutcome pairErr))
        {
            return pairErr;
        }

        DslEvalOutcome arrOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[3], in scope, limits, ref budget, in boundScope, ref arena);
        if (arrOutcome.Error is not null)
        {
            return arrOutcome;
        }

        if (!arrOutcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(call.Arguments[3]),
                $"'{call.Name}' requires a 1D array as its fourth argument.",
                call.Name);
        }

        if (!TryEvaluateScalarArg(call.Arguments[4], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal acc, out CalculatorOutcome initErr))
        {
            return CalculatorArrayFunctions.ToEvalOutcome(initErr);
        }

        DslArrayHandle arrHandle = arrOutcome.Value.Array;
        int count = arrHandle.Length;
        if (count == 0)
        {
            return AllocateCombinatorResult(call, ref arena, ReadOnlySpan<decimal>.Empty);
        }

        // The input array sits below every allocation the body can make; only the result buffer uses stack/pool scratch.
        int loopBaseCursor = arena.Cursor;
        Debug.Assert(arrHandle.Offset + arrHandle.Length <= loopBaseCursor);
        decimal[]? rentedResults = count > MathBufferLimits.StackAllocThreshold
            ? ArrayPool<decimal>.Shared.Rent(count)
            : null;
        try
        {
            Span<decimal> results = rentedResults is null
                ? stackalloc decimal[count]
                : rentedResults.AsSpan(0, count);

            for (int i = 0; i < count; i++)
            {
                if (!budget.TryConsume(1))
                {
                    return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Execution budget exceeded.", call.Name);
                }

                decimal item = arena.GetSlice(arrHandle)[i];
                if (!boundScope.TryPush(accVar, acc, out BoundVariableScope iterScope1) ||
                    !iterScope1.TryPush(itemVar, item, out BoundVariableScope iterScope2))
                {
                    return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Bound variable depth exceeded.", call.Name);
                }

                int stepCursor = arena.Cursor;
                DslEvalOutcome stepOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[0], in scope, limits, ref budget, in iterScope2, ref arena);
                arena.RestoreCursor(stepCursor);
                if (stepOutcome.Error is not null)
                {
                    return stepOutcome;
                }

                if (stepOutcome.Value.IsArray)
                {
                    return BodyMustBeScalarFailure(call);
                }

                acc = stepOutcome.Value.Scalar;
                results[i] = CalculatorArrayFunctions.NormalizeZero(acc);
            }

            return AllocateCombinatorResult(call, ref arena, results);
        }
        finally
        {
            if (rentedResults is not null)
            {
                ArrayPool<decimal>.Shared.Return(rentedResults, clearArray: true);
            }
        }
    }

    /// <summary>
    /// <c>arr_zip_map(expr, aVar, bVar, a, b)</c>: element-wise combination of two equal-length arrays through a two-variable body.
    /// </summary>
    private static DslEvalOutcome EvaluateArrayZipMap(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        if (!TryReadDistinctDummyPair(call, out string aVar, out string bVar, out DslEvalOutcome pairErr))
        {
            return pairErr;
        }

        DslEvalOutcome aOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[3], in scope, limits, ref budget, in boundScope, ref arena);
        if (aOutcome.Error is not null)
        {
            return aOutcome;
        }

        if (!aOutcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(call.Arguments[3]),
                $"'{call.Name}' requires a 1D array as its fourth argument.",
                call.Name);
        }

        DslEvalOutcome bOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[4], in scope, limits, ref budget, in boundScope, ref arena);
        if (bOutcome.Error is not null)
        {
            return bOutcome;
        }

        if (!bOutcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(call.Arguments[4]),
                $"'{call.Name}' requires a 1D array as its fifth argument.",
                call.Name);
        }

        DslArrayHandle aHandle = aOutcome.Value.Array;
        DslArrayHandle bHandle = bOutcome.Value.Array;
        int count = aHandle.Length;
        if (count != bHandle.Length)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DimensionMismatch,
                call.NamePosition,
                string.Create(CultureInfo.InvariantCulture, $"Array length mismatch in '{call.Name}' ({count} vs {bHandle.Length})."),
                call.Name);
        }

        if (count == 0)
        {
            return AllocateCombinatorResult(call, ref arena, ReadOnlySpan<decimal>.Empty);
        }

        int loopBaseCursor = arena.Cursor;
        Debug.Assert(aHandle.Offset + aHandle.Length <= loopBaseCursor && bHandle.Offset + bHandle.Length <= loopBaseCursor);
        decimal[]? rentedResults = count > MathBufferLimits.StackAllocThreshold
            ? ArrayPool<decimal>.Shared.Rent(count)
            : null;
        try
        {
            Span<decimal> results = rentedResults is null
                ? stackalloc decimal[count]
                : rentedResults.AsSpan(0, count);

            for (int i = 0; i < count; i++)
            {
                if (!budget.TryConsume(1))
                {
                    return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Execution budget exceeded.", call.Name);
                }

                decimal aItem = arena.GetSlice(aHandle)[i];
                decimal bItem = arena.GetSlice(bHandle)[i];
                if (!boundScope.TryPush(aVar, aItem, out BoundVariableScope iterScope1) ||
                    !iterScope1.TryPush(bVar, bItem, out BoundVariableScope iterScope2))
                {
                    return DslEvalOutcome.Fail(CalculatorErrorCode.BudgetExceeded, call.NamePosition, "Bound variable depth exceeded.", call.Name);
                }

                int stepCursor = arena.Cursor;
                DslEvalOutcome stepOutcome = CalculatorEvaluator.EvaluateValue(call.Arguments[0], in scope, limits, ref budget, in iterScope2, ref arena);
                arena.RestoreCursor(stepCursor);
                if (stepOutcome.Error is not null)
                {
                    return stepOutcome;
                }

                if (stepOutcome.Value.IsArray)
                {
                    return BodyMustBeScalarFailure(call);
                }

                results[i] = CalculatorArrayFunctions.NormalizeZero(stepOutcome.Value.Scalar);
            }

            return AllocateCombinatorResult(call, ref arena, results);
        }
        finally
        {
            if (rentedResults is not null)
            {
                ArrayPool<decimal>.Shared.Return(rentedResults, clearArray: true);
            }
        }
    }

    /// <summary>
    /// Reads the two dummy-variable identifiers at argument positions 1 and 2 of <c>arr_scan</c> / <c>arr_zip_map</c>
    /// and rejects a repeated name. Validation order: first identifier, second identifier, duplicate check.
    /// </summary>
    private static bool TryReadDistinctDummyPair(
        CallNode call,
        out string first,
        out string second,
        out DslEvalOutcome error)
    {
        second = string.Empty;
        if (!TryReadDummyIdentifier(call.Arguments[1], call.Name, out first, out error))
        {
            return false;
        }

        if (!TryReadDummyIdentifier(call.Arguments[2], call.Name, out second, out error))
        {
            return false;
        }

        if (string.Equals(first, second, StringComparison.Ordinal))
        {
            error = DuplicateDummyFailure(call, second);
            return false;
        }

        error = default;
        return true;
    }

    private static DslEvalOutcome DuplicateDummyFailure(CallNode call, string duplicateName)
        => DslEvalOutcome.Fail(
            CalculatorErrorCode.DomainError,
            CalculatorEvaluator.GetNodePosition(call.Arguments[2]),
            $"Duplicate dummy variable '{duplicateName}' in '{call.Name}'.",
            duplicateName);

    private static DslEvalOutcome BodyMustBeScalarFailure(CallNode call)
        => DslEvalOutcome.Fail(
            CalculatorErrorCode.DomainError,
            CalculatorEvaluator.GetNodePosition(call.Arguments[0]),
            $"'{call.Name}' body must evaluate to a scalar.",
            call.Name);

    /// <summary>Copies the finished (already zero-normalized) stack result buffer into one arena allocation.</summary>
    private static DslEvalOutcome AllocateCombinatorResult(CallNode call, ref DslArrayArena arena, scoped ReadOnlySpan<decimal> results)
    {
        if (!arena.TryAllocate(results.Length, out DslArrayHandle handle, out Span<decimal> output))
        {
            return DslEvalOutcome.ArrayArenaExceeded(call.NamePosition, call.Name, results.Length, in arena);
        }

        results.CopyTo(output);
        return DslEvalOutcome.OkArray(handle);
    }

    private static DslEvalOutcome EvaluateLbfgsb(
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
            varsLiteral.Elements.Count > DslOptimizationMath.MaxOptDimensions)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[1]),
                $"'{call.Name}' requires a literal array of 1..{DslOptimizationMath.MaxOptDimensions} dummy variable identifiers.",
                call.Name);
        }

        int dim = varsLiteral.Elements.Count;
        if (!TryReadIdentifierList(call, varsLiteral, null, out string[] varNames, out DslEvalOutcome nameFailure))
        {
            return nameFailure;
        }

        DslEvalOutcome x0Out = CalculatorEvaluator.EvaluateValue(args[2], in scope, limits, ref budget, in boundScope, ref arena);
        if (x0Out.Error is not null) return x0Out;
        DslEvalOutcome lbOut = CalculatorEvaluator.EvaluateValue(args[3], in scope, limits, ref budget, in boundScope, ref arena);
        if (lbOut.Error is not null) return lbOut;
        DslEvalOutcome ubOut = CalculatorEvaluator.EvaluateValue(args[4], in scope, limits, ref budget, in boundScope, ref arena);
        if (ubOut.Error is not null) return ubOut;

        if (!x0Out.Value.IsArray || !lbOut.Value.IsArray || !ubOut.Value.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, call.NamePosition, $"'{call.Name}' requires 1D arrays for x0, lb, ub.", call.Name);
        }

        if (x0Out.Value.Array.Length != dim || lbOut.Value.Array.Length != dim || ubOut.Value.Array.Length != dim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        double tol = DslTolerance.DefaultTol;
        if (args.Count >= 6)
        {
            if (!TryEvaluateScalarArg(args[5], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal tolDec, out CalculatorOutcome tolErr))
            {
                return CalculatorArrayFunctions.ToEvalOutcome(tolErr);
            }

            tol = (double)tolDec;
        }

        if (!TryEvaluateMaxIterArg(
                args.Count >= 7 ? args[6] : null,
                in scope,
                limits,
                ref budget,
                in boundScope,
                ref arena,
                call.Name,
                call.NamePosition,
                out int maxIter,
                out int maxAllowedIter,
                out DslEvalOutcome maxIterFailure))
        {
            return maxIterFailure;
        }

        Span<double> x0 = stackalloc double[dim];
        Span<double> lb = stackalloc double[dim];
        Span<double> ub = stackalloc double[dim];
        Span<double> xRes = stackalloc double[dim];
        CalculatorMatrixFunctions.CopyToDouble(arena.GetSlice(x0Out.Value.Array), x0);
        CalculatorMatrixFunctions.CopyToDouble(arena.GetSlice(lbOut.Value.Array), lb);
        CalculatorMatrixFunctions.CopyToDouble(arena.GetSlice(ubOut.Value.Array), ub);

        DslEvalScope functorScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
        var objective = new AstNdScalarFunction(args[0], varNames, in functorScope, limits, in boundScope);
        MathErrorCode err = DslOptimizationMath.OptLbfgsb(objective, x0, lb, ub, tol, xRes, ref budget, maxIter, maxAllowedIter);
        if (err != MathErrorCode.None)
        {
            return CalculatorArrayFunctions.ToEvalOutcome(FunctorFailureBridge.ToOutcome(err, ref budget, call.NamePosition, call.Name));
        }

        return CalculatorMatrixFunctions.NarrowArrayResult(xRes, call.NamePosition, call.Name, ref arena);
    }

    private static DslEvalOutcome EvaluateFsolve(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        IReadOnlyList<CalcNode> args = call.Arguments;
        if (args[0] is not ArrayLiteralNode exprsLiteral ||
            exprsLiteral.Elements.Count < 1 ||
            exprsLiteral.Elements.Count > DslNumericalAnalysisMath.MaxOdeDimension)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[0]),
                $"'{call.Name}' requires a literal array of 1..{DslNumericalAnalysisMath.MaxOdeDimension} expressions.",
                call.Name);
        }

        int dim = exprsLiteral.Elements.Count;
        if (args[1] is not ArrayLiteralNode varsLiteral)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[1]),
                $"'{call.Name}' requires a literal array of dummy variable identifiers.",
                call.Name);
        }

        if (varsLiteral.Elements.Count != dim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        if (!TryReadIdentifierList(call, varsLiteral, null, out string[] varNames, out DslEvalOutcome nameFailure))
        {
            return nameFailure;
        }

        DslEvalOutcome x0Out = CalculatorEvaluator.EvaluateValue(args[2], in scope, limits, ref budget, in boundScope, ref arena);
        if (x0Out.Error is not null) return x0Out;
        if (!x0Out.Value.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, CalculatorEvaluator.GetNodePosition(args[2]), $"'{call.Name}' requires a 1D start vector x0.", call.Name);
        }

        if (x0Out.Value.Array.Length != dim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        double tol = DslTolerance.DefaultTol;
        if (args.Count >= 4)
        {
            if (!TryEvaluateScalarArg(args[3], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal tolDec, out CalculatorOutcome tolErr))
            {
                return CalculatorArrayFunctions.ToEvalOutcome(tolErr);
            }

            tol = (double)tolDec;
        }

        Span<double> x0 = stackalloc double[dim];
        Span<double> xRes = stackalloc double[dim];
        CalculatorMatrixFunctions.CopyToDouble(arena.GetSlice(x0Out.Value.Array), x0);

        DslEvalScope functorScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
        var system = new AstVectorFunction(exprsLiteral.Elements, varNames, in functorScope, limits, in boundScope);
        MathErrorCode err = DslNumericalAnalysisMath.Fsolve(system, x0, tol, xRes, ref budget);
        if (err != MathErrorCode.None)
        {
            return CalculatorArrayFunctions.ToEvalOutcome(FunctorFailureBridge.ToOutcome(err, ref budget, call.NamePosition, call.Name));
        }

        return CalculatorMatrixFunctions.NarrowArrayResult(xRes, call.NamePosition, call.Name, ref arena);
    }

    private static DslEvalOutcome EvaluateOdeBdf2(
        CallNode call,
        in DslEvalScope scope,
        CalculatorLimits limits,
        ref DslExecutionBudget budget,
        in BoundVariableScope boundScope,
        ref DslArrayArena arena)
    {
        IReadOnlyList<CalcNode> args = call.Arguments;
        if (args[0] is not ArrayLiteralNode rhsLiteral ||
            rhsLiteral.Elements.Count < 1 ||
            rhsLiteral.Elements.Count > DslNumericalAnalysisMath.MaxOdeDimension)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[0]),
                $"'{call.Name}' requires a literal array of 1..{DslNumericalAnalysisMath.MaxOdeDimension} right-hand-side expressions.",
                call.Name);
        }

        int dim = rhsLiteral.Elements.Count;
        if (args[1] is not IdentifierNode tVar || tVar.Name is "nan" or "inf")
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[1]),
                $"'{call.Name}' requires a valid finite identifier as its independent variable.",
                call.Name);
        }

        if (args[2] is not ArrayLiteralNode stateLiteral)
        {
            return DslEvalOutcome.Fail(
                CalculatorErrorCode.DomainError,
                CalculatorEvaluator.GetNodePosition(args[2]),
                $"'{call.Name}' requires a literal array of state variable identifiers.",
                call.Name);
        }

        if (stateLiteral.Elements.Count != dim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        if (!TryReadIdentifierList(call, stateLiteral, tVar.Name, out string[] stateNames, out DslEvalOutcome nameFailure))
        {
            return nameFailure;
        }

        if (!TryEvaluateScalarArg(args[3], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal t0, out CalculatorOutcome t0Err))
        {
            return CalculatorArrayFunctions.ToEvalOutcome(t0Err);
        }

        if (!TryEvaluateScalarArg(args[4], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal t1, out CalculatorOutcome t1Err))
        {
            return CalculatorArrayFunctions.ToEvalOutcome(t1Err);
        }

        DslEvalOutcome y0Outcome = CalculatorEvaluator.EvaluateValue(args[5], in scope, limits, ref budget, in boundScope, ref arena);
        if (y0Outcome.Error is not null) return y0Outcome;
        if (!y0Outcome.Value.IsArray)
        {
            return DslEvalOutcome.Fail(CalculatorErrorCode.DomainError, CalculatorEvaluator.GetNodePosition(args[5]), $"'{call.Name}' requires a 1D initial state array.", call.Name);
        }

        DslArrayHandle y0Handle = y0Outcome.Value.Array;
        if (y0Handle.Length != dim)
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DimensionMismatch, call.NamePosition, call.Name);
        }

        if (!TryEvaluateScalarArg(args[6], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal nStepsDec, out CalculatorOutcome stepsErr))
        {
            return CalculatorArrayFunctions.ToEvalOutcome(stepsErr);
        }

        if (!DslMathValidation.TryReadInt32InRange(nStepsDec, 1, DslNumericalAnalysisMath.MaxBdf2Steps, out int nSteps))
        {
            return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, call.NamePosition, call.Name);
        }

        double tol = DslTolerance.DefaultTol;
        if (args.Count >= 8)
        {
            if (!TryEvaluateScalarArg(args[7], in scope, limits, ref budget, in boundScope, ref arena, call.Name, out decimal tolDec, out CalculatorOutcome tolErr))
            {
                return CalculatorArrayFunctions.ToEvalOutcome(tolErr);
            }

            tol = (double)tolDec;
            if (tol < DslTolerance.MinTol || tol > DslTolerance.MaxTol)
            {
                return CalculatorMatrixFunctions.FailMath(MathErrorCode.DomainError, call.NamePosition, call.Name);
            }
        }

        if (t0 == t1)
        {
            if (!arena.TryAllocate(dim, out DslArrayHandle copyHandle, out Span<decimal> copy))
            {
                return CalculatorMatrixFunctions.FailMath(MathErrorCode.BudgetExceeded, call.NamePosition, call.Name);
            }

            ReadOnlySpan<decimal> srcY0 = arena.GetSlice(y0Handle);
            for (int i = 0; i < dim; i++)
            {
                copy[i] = srcY0[i] == 0m ? 0m : srcY0[i];
            }
            return DslEvalOutcome.OkArray(copyHandle);
        }

        Span<double> y0 = stackalloc double[dim];
        Span<double> yOut = stackalloc double[dim];
        CalculatorMatrixFunctions.CopyToDouble(arena.GetSlice(y0Handle), y0);

        DslEvalScope functorScope = scope with { ArenaSnapshot = arena.CreateSnapshot() };
        var system = new AstOdeSystem(rhsLiteral.Elements, tVar.Name, stateNames, in functorScope, limits, in boundScope);
        MathErrorCode err = DslNumericalAnalysisMath.OdeBdf2(system, (double)t0, (double)t1, y0, nSteps, tol, yOut, ref budget);
        if (err != MathErrorCode.None)
        {
            return CalculatorArrayFunctions.ToEvalOutcome(FunctorFailureBridge.ToOutcome(err, ref budget, call.NamePosition, call.Name));
        }

        return CalculatorMatrixFunctions.NarrowArrayResult(yOut, call.NamePosition, call.Name, ref arena);
    }

    private readonly struct ShiftedAstScalarFunction(AstScalarFunction inner, double target) : IScalarFunction
    {
        public bool TryEvaluate(double x, ref DslExecutionBudget budget, out double y)
        {
            if (!inner.TryEvaluate(x, ref budget, out double raw))
            {
                y = double.NaN;
                return false;
            }

            y = raw - target;
            return true;
        }
    }
}
