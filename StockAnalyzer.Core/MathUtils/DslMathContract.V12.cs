using System;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Shared v12 mathematical bounds, strict integer/decimal boundary validators, and zero-allocation
/// residual functor contracts for StockAnalyzer DSL kernels.
/// Positioned in <see cref="StockAnalyzer.Core.MathUtils"/> so both MathUtils and Calculator layers
/// reference these constants unidirectionally without circular dependencies.
/// </summary>
public static class DslV12MathLimits
{
    /// <summary>
    /// Largest square matrix dimension (<c>n * n &lt;= DslArrayArena.MaxArrayLength</c>) representable
    /// in a 1D DSL array (<c>floor(sqrt(512)) = 22</c>).
    /// </summary>
    public const int MaxSquareArrayMatrixDim = 22;

    /// <summary>Maximum number of graph nodes supported by dense adjacency-matrix graph kernels.</summary>
    public const int MaxGraphNodes = MaxSquareArrayMatrixDim;

    /// <summary>Maximum input series length for causal <c>stat_matrix_profile</c>.</summary>
    public const int MaxMatrixProfileLength = 384;

    /// <summary>Maximum DP grid cell count (<c>n * m</c>) for <c>stat_frechet_dist</c>.</summary>
    public const int MaxFrechetGridCells = 65_536;

    /// <summary>Maximum decision variable count (<c>n</c>) for <c>opt_qp_ineq</c>, aligned with <see cref="DslLinearAlgebraMath.MaxMatrixDim"/>.</summary>
    public const int MaxQpVars = DslLinearAlgebraMath.MaxMatrixDim;

    /// <summary>Maximum linear constraint count (<c>m</c>) for <c>opt_qp_ineq</c>.</summary>
    public const int MaxQpConstraints = MaxQpVars * 2;

    /// <summary>
    /// Maximum exact integer magnitude (<c>2^53 - 1</c>), aligned with v6 number-theory functions
    /// (<see cref="DslElementaryMath"/>).
    /// </summary>
    public const long MaxInt53Exact = 9_007_199_254_740_991L;

    /// <summary>
    /// Validates that <paramref name="raw"/> is an exact integer within <c>[-(2^53 - 1), 2^53 - 1]</c>.
    /// </summary>
    public static bool TryReadInt53Exact(decimal raw, out long value)
    {
        if (raw != decimal.Truncate(raw) || raw < -MaxInt53Exact || raw > MaxInt53Exact)
        {
            value = 0L;
            return false;
        }

        value = (long)raw;
        return true;
    }

    /// <summary>
    /// Validates that <paramref name="length"/> is a perfect square <c>dim * dim</c> with
    /// <c>1 &lt;= dim &lt;= maxDim</c>.
    /// </summary>
    public static bool TryValidateSquareMatrixLength(int length, int maxDim, out int dim)
    {
        if (length < 1 || maxDim < 1)
        {
            dim = 0;
            return false;
        }

        int candidate = (int)Math.Round(Math.Sqrt(length));
        if (candidate < 1 || candidate > maxDim || (long)candidate * candidate != length)
        {
            dim = 0;
            return false;
        }

        dim = candidate;
        return true;
    }

    /// <summary>
    /// Validates that every element in <paramref name="values"/> is finite (not NaN or Infinity),
    /// delegating to <see cref="DslLinearAlgebraMath.ValidateFinite"/>.
    /// </summary>
    public static bool TryValidateFinite(ReadOnlySpan<double> values)
        => DslLinearAlgebraMath.ValidateFinite(values) == MathErrorCode.None;

    /// <summary>
    /// Narrows a <see cref="double"/> to <see cref="decimal"/> using the repository SSoT
    /// (<see cref="DslElementaryMath.NarrowDouble"/>: <c>NaN</c> maps to <see cref="MathErrorCode.NonFiniteResult"/>,
    /// <c>Infinity</c> or <c>|x| &gt;= 7.9e27</c> maps to <see cref="MathErrorCode.ArithmeticOverflow"/>,
    /// and <c>-0.0</c> is normalized to <c>0m</c>).
    /// </summary>
    public static MathErrorCode TryNarrowToDecimal(double value, out decimal result)
    {
        MathResult<decimal> narrowed = DslElementaryMath.NarrowDouble(value);
        if (!narrowed.IsOk)
        {
            result = 0m;
            return narrowed.Error;
        }

        result = narrowed.Value;
        return MathErrorCode.None;
    }
}

/// <summary>
/// Zero-allocation residual vector functor interface for nonlinear least-squares (<c>opt_nlls</c>).
/// Implement as a <c>readonly struct</c> constrained by <c>where TFunc : struct, INdResidualFunction</c>.
/// Follows the <see cref="INdScalarFunction"/> / <see cref="INdVectorFunction"/> error convention:
/// returns <c>false</c> on failure with detail recorded in <see cref="DslExecutionBudget.LastError"/>
/// and <see cref="DslExecutionBudget.LastFunctorFailure"/> (resolved via <c>DslNumericalAnalysisMath.ResolveFunctorError</c>).
/// </summary>
public interface INdResidualFunction
{
    int ParamCount { get; }

    int ObservationCount { get; }

    bool TryEvaluateResiduals(
        scoped ReadOnlySpan<double> parameters,
        scoped Span<double> residuals,
        ref DslExecutionBudget budget);
}