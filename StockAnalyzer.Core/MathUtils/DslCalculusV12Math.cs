using System;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Stage A v12 calculus and causal signal-processing kernels (<c>calc_grad_nd</c>,
/// <c>calc_hessian_nd</c>, <c>calc_arr_trapz</c>, <c>calc_arr_cumtrapz</c>, <c>calc_savgol</c>).
/// </summary>
public static class DslCalculusV12Math
{
    public const int MaxGradHessDim = 8;
    public const int MaxSavgolWindow = 31;
    public const int MaxSavgolPolyOrder = 6;

    private const double MinGradStep = 1e-9;
    private const double MaxGradStep = 1e-2;
    private const double MinHessStep = 1e-6;
    private const double MaxHessStep = 1e-1;

    /// <summary>
    /// Computes the central finite-difference gradient of <paramref name="f"/> at <paramref name="x"/>.
    /// Pass <c>h = 0.0</c> for per-coordinate adaptive step <c>max(1e-6, 1e-5 * |x_i|)</c>;
    /// explicit <paramref name="h"/> must lie in <c>[1e-9, 1e-2]</c>.
    /// </summary>
    public static MathErrorCode CalcGradNd<TFunc>(
        TFunc f,
        scoped ReadOnlySpan<double> x,
        double h,
        scoped Span<double> gradOut,
        ref DslExecutionBudget budget)
        where TFunc : struct, INdScalarFunction
    {
        int n = f.Dimension;
        if (n < 1 || n > MaxGradHessDim || x.Length < n || gradOut.Length < n)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!DslV12MathLimits.TryValidateFinite(x.Slice(0, n)) || !double.IsFinite(h))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (h != 0.0 && (h < MinGradStep || h > MaxGradStep))
        {
            return MathErrorCode.DomainError;
        }

        Span<double> work = stackalloc double[n];
        x.Slice(0, n).CopyTo(work);

        for (int i = 0; i < n; i++)
        {
            double xi = x[i];
            double hi = h > 0.0 ? h : Math.Max(1e-6, 1e-5 * Math.Abs(xi));
            double xPlus = xi + hi;
            double xMinus = xi - hi;
            if (!double.IsFinite(xPlus) || !double.IsFinite(xMinus))
            {
                return MathErrorCode.NonFiniteResult;
            }

            if (xPlus == xi || xMinus == xi)
            {
                return MathErrorCode.DomainError;
            }

            if (!budget.TryConsume(2))
            {
                return MathErrorCode.BudgetExceeded;
            }

            work[i] = xPlus;
            if (!f.TryEvaluate(work, ref budget, out double fPlus))
            {
                return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
            }

            work[i] = xMinus;
            if (!f.TryEvaluate(work, ref budget, out double fMinus))
            {
                return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
            }

            work[i] = xi;

            double g = (fPlus - fMinus) / (xPlus - xMinus);
            if (!double.IsFinite(g))
            {
                return MathErrorCode.NonFiniteResult;
            }

            gradOut[i] = g;
        }

        return MathErrorCode.None;
    }

    /// <summary>
    /// Computes the symmetric central finite-difference Hessian (<c>n x n</c>, row-major) of
    /// <paramref name="f"/> at <paramref name="x"/>.
    /// Pass <c>h = 0.0</c> for per-coordinate adaptive step <c>max(1e-4, 1e-4 * |x_i|)</c>;
    /// explicit <paramref name="h"/> must lie in <c>[1e-6, 1e-1]</c>.
    /// </summary>
    public static MathErrorCode CalcHessianNd<TFunc>(
        TFunc f,
        scoped ReadOnlySpan<double> x,
        double h,
        scoped Span<double> hessianOut,
        ref DslExecutionBudget budget)
        where TFunc : struct, INdScalarFunction
    {
        int n = f.Dimension;
        int nn = n * n;
        if (n < 1 || n > MaxGradHessDim || x.Length < n || hessianOut.Length < nn)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!DslV12MathLimits.TryValidateFinite(x.Slice(0, n)) || !double.IsFinite(h))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (h != 0.0 && (h < MinHessStep || h > MaxHessStep))
        {
            return MathErrorCode.DomainError;
        }

        Span<double> steps = stackalloc double[n];
        for (int i = 0; i < n; i++)
        {
            double xi = x[i];
            double hi = h > 0.0 ? h : Math.Max(1e-4, 1e-4 * Math.Abs(xi));
            if (!double.IsFinite(xi + hi) || !double.IsFinite(xi - hi))
            {
                return MathErrorCode.NonFiniteResult;
            }

            if (xi + hi == xi || xi - hi == xi)
            {
                return MathErrorCode.DomainError;
            }

            steps[i] = hi;
        }

        Span<double> work = stackalloc double[n];
        x.Slice(0, n).CopyTo(work);

        if (!budget.TryConsume(1))
        {
            return MathErrorCode.BudgetExceeded;
        }

        if (!f.TryEvaluate(work, ref budget, out double fCenter))
        {
            return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
        }

        for (int i = 0; i < n; i++)
        {
            double xi = x[i];
            double hi = steps[i];

            if (!budget.TryConsume(2))
            {
                return MathErrorCode.BudgetExceeded;
            }

            work[i] = xi + hi;
            if (!f.TryEvaluate(work, ref budget, out double fPlus))
            {
                return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
            }

            work[i] = xi - hi;
            if (!f.TryEvaluate(work, ref budget, out double fMinus))
            {
                return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
            }

            work[i] = xi;

            double diag = (fPlus - (2.0 * fCenter) + fMinus) / (hi * hi);
            if (!double.IsFinite(diag))
            {
                return MathErrorCode.NonFiniteResult;
            }

            hessianOut[i * n + i] = diag;

            for (int j = i + 1; j < n; j++)
            {
                double xj = x[j];
                double hj = steps[j];

                if (!budget.TryConsume(4))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                work[i] = xi + hi;
                work[j] = xj + hj;
                if (!f.TryEvaluate(work, ref budget, out double fpp))
                {
                    return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
                }

                work[j] = xj - hj;
                if (!f.TryEvaluate(work, ref budget, out double fpm))
                {
                    return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
                }

                work[i] = xi - hi;
                work[j] = xj + hj;
                if (!f.TryEvaluate(work, ref budget, out double fmp))
                {
                    return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
                }

                work[j] = xj - hj;
                if (!f.TryEvaluate(work, ref budget, out double fmm))
                {
                    return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
                }

                work[i] = xi;
                work[j] = xj;

                double mixed = (fpp - fpm - fmp + fmm) / (4.0 * hi * hj);
                if (!double.IsFinite(mixed))
                {
                    return MathErrorCode.NonFiniteResult;
                }

                hessianOut[i * n + j] = mixed;
                hessianOut[j * n + i] = mixed;
            }
        }

        return MathErrorCode.None;
    }

    /// <summary>
    /// Computes the exact <see cref="decimal"/> (D1) trapezoidal integral of <paramref name="y"/>.
    /// Pass empty <paramref name="x"/> for unit spacing (<c>dx = 1</c>); otherwise <paramref name="x"/>
    /// must match <paramref name="y"/> in length and be strictly increasing.
    /// </summary>
    public static MathResult<decimal> CalcArrTrapz(
        scoped ReadOnlySpan<decimal> y,
        scoped ReadOnlySpan<decimal> x,
        ref DslExecutionBudget budget)
    {
        if (y.Length < 2)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        bool hasX = !x.IsEmpty;
        if (hasX && x.Length != y.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (!budget.TryConsumeOps(y.Length))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        decimal total = 0m;
        try
        {
            checked
            {
                for (int i = 1; i < y.Length; i++)
                {
                    decimal dx = hasX ? (x[i] - x[i - 1]) : 1m;
                    if (dx <= 0m)
                    {
                        return MathResult<decimal>.Fail(MathErrorCode.DomainError);
                    }

                    total += 0.5m * (y[i - 1] + y[i]) * dx;
                }
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        return MathResult<decimal>.Ok(total == 0m ? 0m : total);
    }

    /// <summary>
    /// Computes the exact <see cref="decimal"/> (D1) causal cumulative trapezoidal integral of
    /// <paramref name="y"/> with <c>result[0] = 0</c>.
    /// </summary>
    public static MathErrorCode CalcArrCumtrapz(
        scoped ReadOnlySpan<decimal> y,
        scoped ReadOnlySpan<decimal> x,
        scoped Span<decimal> resultOut,
        ref DslExecutionBudget budget)
    {
        if (y.Length < 1)
        {
            return MathErrorCode.DomainError;
        }

        bool hasX = !x.IsEmpty;
        if ((hasX && x.Length != y.Length) || resultOut.Length < y.Length)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!budget.TryConsumeOps(y.Length))
        {
            return MathErrorCode.BudgetExceeded;
        }

        resultOut[0] = 0m;
        decimal running = 0m;
        try
        {
            checked
            {
                for (int i = 1; i < y.Length; i++)
                {
                    decimal dx = hasX ? (x[i] - x[i - 1]) : 1m;
                    if (dx <= 0m)
                    {
                        return MathErrorCode.DomainError;
                    }

                    running += 0.5m * (y[i - 1] + y[i]) * dx;
                    resultOut[i] = running == 0m ? 0m : running;
                }
            }
        }
        catch (OverflowException)
        {
            return MathErrorCode.ArithmeticOverflow;
        }

        return MathErrorCode.None;
    }

    /// <summary>
    /// Applies a strictly causal one-sided Savitzky-Golay smoothing filter evaluated at the trailing
    /// (current) sample of each past window. Never accesses future indices (<c>j &gt; i</c>).
    /// Requires odd <paramref name="windowLength"/> in <c>[3, 31]</c> and
    /// <c>0 &lt;= polyOrder &lt; windowLength</c> with <c>polyOrder &lt;= 6</c>.
    /// </summary>
    public static MathErrorCode CalcSavgolCausal(
        scoped ReadOnlySpan<double> y,
        int windowLength,
        int polyOrder,
        scoped Span<double> resultOut,
        ref DslExecutionBudget budget)
    {
        if (y.Length < 1)
        {
            return MathErrorCode.DomainError;
        }

        if (resultOut.Length < y.Length)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (windowLength < 3 ||
            windowLength > MaxSavgolWindow ||
            (windowLength & 1) == 0 ||
            polyOrder < 0 ||
            polyOrder > MaxSavgolPolyOrder ||
            polyOrder >= windowLength)
        {
            return MathErrorCode.DomainError;
        }

        if (!DslV12MathLimits.TryValidateFinite(y))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (!budget.TryConsumeOps((long)y.Length * windowLength))
        {
            return MathErrorCode.BudgetExceeded;
        }

        // Causal warm-up prefix (0 .. windowLength - 2): fit exact causal polynomial on available samples 0..i
        Span<double> prefixWeights = stackalloc double[windowLength];
        int warmEnd = Math.Min(y.Length, windowLength - 1);
        for (int i = 0; i < warmEnd; i++)
        {
            int curWin = i + 1;
            int curOrder = Math.Min(polyOrder, curWin - 1);
            if (curOrder == curWin - 1)
            {
                resultOut[i] = y[i];
                continue;
            }

            MathErrorCode pErr = ComputeOneSidedSavgolWeights(curWin, curOrder, prefixWeights.Slice(0, curWin), ref budget);
            if (pErr != MathErrorCode.None)
            {
                return pErr;
            }

            double acc = 0.0;
            for (int k = 0; k < curWin; k++)
            {
                acc += prefixWeights[k] * y[k];
            }

            if (!double.IsFinite(acc))
            {
                return MathErrorCode.NonFiniteResult;
            }

            resultOut[i] = acc;
        }

        if (y.Length < windowLength)
        {
            return MathErrorCode.None;
        }

        Span<double> weights = stackalloc double[windowLength];
        MathErrorCode wErr = ComputeOneSidedSavgolWeights(windowLength, polyOrder, weights, ref budget);
        if (wErr != MathErrorCode.None)
        {
            return wErr;
        }

        // Steady-state causal convolution: output[i] = sum_{k=0}^{W-1} weights[k] * y[i - (W - 1) + k]
        for (int i = windowLength - 1; i < y.Length; i++)
        {
            int start = i - windowLength + 1;
            double acc = 0.0;
            for (int k = 0; k < windowLength; k++)
            {
                acc += weights[k] * y[start + k];
            }

            if (!double.IsFinite(acc))
            {
                return MathErrorCode.NonFiniteResult;
            }

            resultOut[i] = acc;
        }

        return MathErrorCode.None;
    }

    private static MathErrorCode ComputeOneSidedSavgolWeights(
        int windowLength,
        int polyOrder,
        scoped Span<double> weightsOut,
        ref DslExecutionBudget budget)
    {
        if (polyOrder == 0)
        {
            double inv = 1.0 / windowLength;
            for (int k = 0; k < windowLength; k++)
            {
                weightsOut[k] = inv;
            }

            return MathErrorCode.None;
        }

        // Centered design points u_k in [-1, 1] for strong numerical conditioning up to polyOrder = 6;
        // evaluate fitted polynomial at right endpoint u = +1 => rhs = [1, 1, ..., 1]^T.
        int m = polyOrder + 1;
        Span<double> gram = stackalloc double[m * m];
        gram.Clear();

        Span<double> powers = stackalloc double[m];
        double scale = 2.0 / (windowLength - 1);
        for (int k = 0; k < windowLength; k++)
        {
            double u = (k * scale) - 1.0;
            double p = 1.0;
            for (int j = 0; j < m; j++)
            {
                powers[j] = p;
                p *= u;
            }

            for (int r = 0; r < m; r++)
            {
                int rowOff = r * m;
                double pr = powers[r];
                for (int c = r; c < m; c++)
                {
                    gram[rowOff + c] += pr * powers[c];
                }
            }
        }

        for (int r = 0; r < m; r++)
        {
            for (int c = r + 1; c < m; c++)
            {
                gram[c * m + r] = gram[r * m + c];
            }
        }

        Span<double> rhs = stackalloc double[m];
        for (int j = 0; j < m; j++)
        {
            rhs[j] = 1.0;
        }

        Span<double> sol = stackalloc double[m];
        MathErrorCode solveErr = DslLinearAlgebraMath.MatSolve(gram, m, rhs, sol, ref budget);
        if (solveErr != MathErrorCode.None)
        {
            return solveErr;
        }

        for (int k = 0; k < windowLength; k++)
        {
            double u = (k * scale) - 1.0;
            double w = 0.0;
            double p = 1.0;
            for (int j = 0; j < m; j++)
            {
                w += sol[j] * p;
                p *= u;
            }

            if (!double.IsFinite(w))
            {
                return MathErrorCode.NonFiniteResult;
            }

            weightsOut[k] = w;
        }

        return MathErrorCode.None;
    }
}
