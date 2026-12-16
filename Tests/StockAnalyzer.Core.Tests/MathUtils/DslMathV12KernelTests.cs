using System;
using System.Globalization;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using Xunit;

namespace StockAnalyzer.Core.Tests.MathUtils;

/// <summary>
/// Standalone Stage A kernel and contract unit tests for StockAnalyzer DSL v12 math kernels.
/// </summary>
public class DslMathV12KernelTests
{
    [Fact]
    public void DslV12MathLimits_ConstantsMatchContractAndCalculatorDelegation()
    {
        Assert.Equal(22, DslV12MathLimits.MaxSquareArrayMatrixDim);
        Assert.Equal(DslV12MathLimits.MaxSquareArrayMatrixDim, CalculatorMatrixFunctions.MaxSquareArrayMatrixDim);
        Assert.Equal(22, DslV12MathLimits.MaxGraphNodes);
        Assert.Equal(384, DslV12MathLimits.MaxMatrixProfileLength);
        Assert.Equal(65_536, DslV12MathLimits.MaxFrechetGridCells);
        Assert.Equal(DslLinearAlgebraMath.MaxMatrixDim, DslV12MathLimits.MaxQpVars);
        Assert.Equal(16, DslV12MathLimits.MaxQpVars);
        Assert.Equal(32, DslV12MathLimits.MaxQpConstraints);
        Assert.Equal(9_007_199_254_740_991L, DslV12MathLimits.MaxInt53Exact);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(42L)]
    [InlineData(-42L)]
    [InlineData(9_007_199_254_740_991L)]
    [InlineData(-9_007_199_254_740_991L)]
    public void TryReadInt53Exact_AcceptsInRangeIntegers(long input)
    {
        bool ok = DslV12MathLimits.TryReadInt53Exact(input, out long value);

        Assert.True(ok);
        Assert.Equal(input, value);
    }

    [Fact]
    public void TryReadInt53Exact_AcceptsTrailingZeroDecimalAndNegativeZero()
    {
        Assert.True(DslV12MathLimits.TryReadInt53Exact(42.0m, out long v1));
        Assert.Equal(42L, v1);

        Assert.True(DslV12MathLimits.TryReadInt53Exact(-0.0m, out long v2));
        Assert.Equal(0L, v2);
    }

    [Fact]
    public void TryReadInt53Exact_RejectsFractionalAndOutOfRangeValues()
    {
        Assert.False(DslV12MathLimits.TryReadInt53Exact(1.5m, out long v1));
        Assert.Equal(0L, v1);

        Assert.False(DslV12MathLimits.TryReadInt53Exact(0.0000000000000000000000000001m, out long v2));
        Assert.Equal(0L, v2);

        Assert.False(DslV12MathLimits.TryReadInt53Exact((decimal)DslV12MathLimits.MaxInt53Exact + 1m, out long v3));
        Assert.Equal(0L, v3);

        Assert.False(DslV12MathLimits.TryReadInt53Exact(-(decimal)DslV12MathLimits.MaxInt53Exact - 1m, out long v4));
        Assert.Equal(0L, v4);

        Assert.False(DslV12MathLimits.TryReadInt53Exact(decimal.MaxValue, out long v5));
        Assert.Equal(0L, v5);

        Assert.False(DslV12MathLimits.TryReadInt53Exact(decimal.MinValue, out long v6));
        Assert.Equal(0L, v6);
    }

    [Theory]
    [InlineData(1, 22, true, 1)]
    [InlineData(4, 22, true, 2)]
    [InlineData(484, 22, true, 22)]
    [InlineData(0, 22, false, 0)]
    [InlineData(-4, 22, false, 0)]
    [InlineData(3, 22, false, 0)]
    [InlineData(529, 22, false, 0)]
    [InlineData(4, 0, false, 0)]
    [InlineData(int.MaxValue, int.MaxValue, false, 0)]
    [InlineData(int.MinValue, 22, false, 0)]
    [InlineData(2_147_395_600, 46_340, true, 46_340)]
    [InlineData(2_147_395_601, 46_341, false, 0)]
    public void TryValidateSquareMatrixLength_EnforcesPerfectSquareAndMaxDim(
        int length,
        int maxDim,
        bool expectedOk,
        int expectedDim)
    {
        bool ok = DslV12MathLimits.TryValidateSquareMatrixLength(length, maxDim, out int dim);

        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedDim, dim);
    }

    [Fact]
    public void TryValidateFinite_RejectsNanAndInfinity()
    {
        Assert.True(DslV12MathLimits.TryValidateFinite(ReadOnlySpan<double>.Empty));
        Assert.True(DslV12MathLimits.TryValidateFinite(new[] { double.MinValue, -1.5, -0.0, 0.0, double.Epsilon, double.MaxValue }));
        Assert.False(DslV12MathLimits.TryValidateFinite(new[] { double.NaN, 1.0 }));
        Assert.False(DslV12MathLimits.TryValidateFinite(new[] { 1.0, double.NaN }));
        Assert.False(DslV12MathLimits.TryValidateFinite(new[] { double.PositiveInfinity }));
        Assert.False(DslV12MathLimits.TryValidateFinite(new[] { 0.0, double.NegativeInfinity }));
    }

    [Fact]
    public void TryNarrowToDecimal_MatchesRepositoryNarrowDoubleContract()
    {
        Assert.Equal(MathErrorCode.None, DslV12MathLimits.TryNarrowToDecimal(12.5, out decimal okVal));
        Assert.Equal(12.5m, okVal);

        Assert.Equal(MathErrorCode.None, DslV12MathLimits.TryNarrowToDecimal(-0.0, out decimal negZeroVal));
        Assert.Equal(0m, negZeroVal);
        Assert.Equal("0", negZeroVal.ToString(CultureInfo.InvariantCulture));

        double belowLimit = IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude * 0.5;
        Assert.Equal(MathErrorCode.None, DslV12MathLimits.TryNarrowToDecimal(belowLimit, out decimal safeVal));
        Assert.True(safeVal > 0m);

        Assert.Equal(MathErrorCode.NonFiniteResult, DslV12MathLimits.TryNarrowToDecimal(double.NaN, out decimal nanVal));
        Assert.Equal(0m, nanVal);

        Assert.Equal(MathErrorCode.ArithmeticOverflow, DslV12MathLimits.TryNarrowToDecimal(double.PositiveInfinity, out decimal posInfVal));
        Assert.Equal(0m, posInfVal);

        Assert.Equal(MathErrorCode.ArithmeticOverflow, DslV12MathLimits.TryNarrowToDecimal(double.NegativeInfinity, out decimal negInfVal));
        Assert.Equal(0m, negInfVal);

        Assert.Equal(MathErrorCode.ArithmeticOverflow, DslV12MathLimits.TryNarrowToDecimal(IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude, out decimal posOvfVal));
        Assert.Equal(0m, posOvfVal);

        Assert.Equal(MathErrorCode.ArithmeticOverflow, DslV12MathLimits.TryNarrowToDecimal(-IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude, out decimal negOvfVal));
        Assert.Equal(0m, negOvfVal);
    }
}