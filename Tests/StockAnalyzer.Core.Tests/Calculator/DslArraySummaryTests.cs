using System;
using StockAnalyzer.Core.Calculator;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public sealed class DslArraySummaryTests
{
    [Fact]
    public void Calculate_NullAndEmpty_ReturnsZeroAndNullMetrics()
    {
        DslArraySummaryResult nullResult = DslArraySummary.Calculate(null);
        Assert.Equal(new DslArraySummaryResult(0, null, null, null, null, false), nullResult);

        DslArraySummaryResult emptyResult = DslArraySummary.Calculate(Array.Empty<decimal>());
        Assert.Equal(new DslArraySummaryResult(0, null, null, null, null, false), emptyResult);
    }

    [Fact]
    public void Calculate_SingleElement_ReturnsExactElementForAllMetrics()
    {
        DslArraySummaryResult result = DslArraySummary.Calculate(new[] { -42.125m });
        Assert.Equal(new DslArraySummaryResult(1, -42.125m, -42.125m, -42.125m, -42.125m, false), result);
    }

    [Fact]
    public void Calculate_MultipleValues_ComputesExactDecimalMetrics()
    {
        var values = new[] { 10.5m, -2.5m, 100.0m, 4.0m };
        DslArraySummaryResult result = DslArraySummary.Calculate(values);

        Assert.Equal(4, result.Count);
        Assert.Equal(-2.5m, result.Min);
        Assert.Equal(100.0m, result.Max);
        Assert.Equal(28.0m, result.Mean);
        Assert.Equal(4.0m, result.Latest);
        Assert.False(result.MeanOverflowed);
    }

    [Fact]
    public void Calculate_DecimalSumOverflow_PreservesExtremaAndFlagsOverflow()
    {
        decimal huge = decimal.MaxValue / 2m + 1m;
        var values = new[] { huge, huge - 5m, huge };
        DslArraySummaryResult result = DslArraySummary.Calculate(values);

        Assert.Equal(3, result.Count);
        Assert.Equal(huge - 5m, result.Min);
        Assert.Equal(huge, result.Max);
        Assert.Equal(huge, result.Latest);
        Assert.Null(result.Mean);
        Assert.True(result.MeanOverflowed);
    }
}
