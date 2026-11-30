#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using static StockAnalyzer.Core.Tests.Calculator.CalculatorIndicatorTestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>
/// Boundary behaviour of the <c>ind_*</c> rows with real engines: declared parameter bounds, constant series, decimal-range
/// inputs and the largest volumes. The bridge converts every engine failure into <see cref="MathErrorCode.DomainError"/>.
/// </summary>
public sealed class CalculatorIndicatorBoundaryTests
{
    private const int BoundaryBarCount = 60;
    private const int ConstantBarCount = 200;
    private const decimal ConstantPrice = 50m;
    private const decimal ConstantVolume = 1000m;

    /// <summary>A value that cannot be added to itself inside <see cref="decimal"/> (2 x this exceeds <see cref="decimal.MaxValue"/>).</summary>
    private const decimal AboveHalfOfDecimalMaximum = 5e28m;

    /// <summary>
    /// Bound cases that contradict <c>ShortPeriod &lt; LongPeriod</c>, which every meaningful MACD call needs; they are not boundary
    /// cases of one parameter but an invalid pair.
    /// </summary>
    private static readonly HashSet<(string Row, string Property, bool Maximum)> ContradictoryBounds = new()
    {
        ("macd", "ShortPeriod", true),
        ("macd", "LongPeriod", false),
    };

    public static IEnumerable<object[]> RowOutputs() => CalculatorIndicatorTestSupport.RowOutputs();

    public static IEnumerable<object[]> RowIds() => CalculatorIndicatorTestSupport.RowIds();

    public static IEnumerable<object[]> ParameterBounds()
    {
        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows)
        {
            DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(row);
            for (int i = 0; i < row.Parameters.Count; i++)
            {
                if (compiled.Minimums[i] is not null)
                {
                    yield return new object[] { row.Id, i, false };
                }

                if (compiled.Maximums[i] is not null)
                {
                    yield return new object[] { row.Id, i, true };
                }
            }
        }
    }

    private static IndicatorTestBars Constant(int count)
    {
        decimal[] Filled(decimal value) => Enumerable.Repeat(value, count).ToArray();
        return new IndicatorTestBars(Filled(ConstantPrice), Filled(ConstantPrice), Filled(ConstantPrice), Filled(ConstantPrice), Filled(ConstantVolume));
    }

    /// <summary>Calls the bridge directly so that the error code can be asserted (the shared helper requires success).</summary>
    private static MathErrorCode RunRaw(DslIndicatorBinding row, IndicatorTestBars bars, decimal[] parameterValues, int outputIndex, decimal fill, out decimal[] output)
    {
        bool hasSeries = row.Inputs.Contains(DslIndicatorInputRole.Series);
        bool hasVolume = row.Inputs.Contains(DslIndicatorInputRole.Volume);
        var inputs = new DslIndicatorInputs(
            hasSeries ? bars.Close : ReadOnlySpan<decimal>.Empty,
            !hasSeries ? bars.High : ReadOnlySpan<decimal>.Empty,
            !hasSeries ? bars.Low : ReadOnlySpan<decimal>.Empty,
            !hasSeries ? bars.Close : ReadOnlySpan<decimal>.Empty,
            hasVolume ? bars.Volume : ReadOnlySpan<decimal>.Empty);
        output = new decimal[bars.Count];
        return DslIndicatorBridge.Run(row, in inputs, parameterValues, outputIndex, fill, output);
    }

    [Theory]
    [MemberData(nameof(ParameterBounds))]
    public void EveryParameterRunsAtItsDeclaredMinimumAndMaximum(string id, int parameterIndex, bool maximum)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(row);
        string property = row.Parameters[parameterIndex].PropertyName;
        if (ContradictoryBounds.Contains((id, property, maximum)))
        {
            return;
        }

        decimal bound = (maximum ? compiled.Maximums[parameterIndex] : compiled.Minimums[parameterIndex])!.Value;
        decimal[] values = CalculatorIndicatorTestSupport.OverridesOf(row)[..(parameterIndex + 1)];
        values[parameterIndex] = bound;
        Assert.True(DslIndicatorBridge.TryValidateParameterValues(row, values), $"{row.FunctionName}.{property}={bound} is declared but rejected.");

        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(BoundaryBarCount);
        for (int output = 0; output < row.Outputs.Count; output++)
        {
            MathErrorCode error = RunRaw(row, bars, values, output, DistinctiveFill, out decimal[] result);
            Assert.True(error == MathErrorCode.None, $"{row.FunctionName}.{property}={bound} output {output}: {error}.");
            Assert.Equal(BoundaryBarCount, result.Length);
        }
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void ConstantInputGivesNoErrorAndOnlyFillOrFiniteValues(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);

        MathErrorCode error = RunRaw(row, Constant(ConstantBarCount), Array.Empty<decimal>(), outputIndex, DistinctiveFill, out decimal[] result);

        Assert.Equal(MathErrorCode.None, error);
        Assert.Equal(ConstantBarCount, result.Length);
    }

    /// <summary>Last-bar value of every output on a constant input whose defined value follows from the formula (null = no fixed claim).</summary>
    public static IEnumerable<object[]> ConstantInputExpectations()
    {
        yield return new object[] { "sma", 0, ConstantPrice };
        yield return new object[] { "ema", 0, ConstantPrice };
        yield return new object[] { "rsi", 0, 50m };
        yield return new object[] { "macd", 0, 0m };
        yield return new object[] { "macd", 1, 0m };
        yield return new object[] { "macd", 2, 0m };
        yield return new object[] { "bb", 0, ConstantPrice };
        yield return new object[] { "bb", 1, ConstantPrice };
        yield return new object[] { "bb", 2, ConstantPrice };
        yield return new object[] { "atr", 0, 0m };
        yield return new object[] { "stoch", 0, 50m };
        yield return new object[] { "stoch", 1, 50m };
    }

    [Theory]
    [MemberData(nameof(ConstantInputExpectations))]
    public void AConstantSeriesReachesTheValueTheFormulaDefines(string id, int outputIndex, decimal expected)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);

        MathErrorCode error = RunRaw(row, Constant(ConstantBarCount), Array.Empty<decimal>(), outputIndex, DistinctiveFill, out decimal[] result);

        Assert.Equal(MathErrorCode.None, error);
        Assert.Equal(expected, result[^1]);
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void DecimalRangeInputsEndInAValueOrADomainErrorNeverAnException(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        decimal[] Alternating(decimal high, decimal low) => Enumerable.Range(0, BoundaryBarCount).Select(i => i % 2 == 0 ? high : low).ToArray();
        decimal[] close = Alternating(AboveHalfOfDecimalMaximum, 0.01m);
        decimal[] volume = Enumerable.Repeat(ConstantVolume, BoundaryBarCount).ToArray();
        var bars = new IndicatorTestBars(close, close, close, close, volume);

        MathErrorCode error = RunRaw(row, bars, Array.Empty<decimal>(), outputIndex, DistinctiveFill, out decimal[] result);

        Assert.True(error is MathErrorCode.None or MathErrorCode.DomainError, $"{row.FunctionName} output {outputIndex}: {error}.");
        Assert.Equal(BoundaryBarCount, result.Length);
    }

    [Fact]
    public void ASumThatLeavesTheDecimalRangeIsADomainErrorThroughTheDsl()
    {
        decimal[] huge = Enumerable.Repeat(AboveHalfOfDecimalMaximum, BoundaryBarCount).ToArray();
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["c"] = huge };
        var items = new[] { new ExpressionCalculator.CalculatorBatchItem("r", "ind_sma(c, 0, 14)") };

        ExpressionCalculator.CalculatorBatchResult result = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default)[0];

        Assert.False(result.IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, result.Error!.Code);
        Assert.Equal("ind_sma", result.Error.Token);
    }

    [Fact]
    public void ObvAccumulatesTheLargestVolumeExactlyInDecimal()
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row("obv");
        decimal[] close = { 10m, 11m, 12m, 11m, 11m };
        decimal volume = long.MaxValue;
        var bars = new IndicatorTestBars(close, close, close, close, Enumerable.Repeat(volume, close.Length).ToArray());

        MathErrorCode error = RunRaw(row, bars, Array.Empty<decimal>(), 0, DistinctiveFill, out decimal[] result);

        Assert.Equal(MathErrorCode.None, error);
        Assert.Equal(new[] { 0m, volume, 2m * volume, volume, volume }, result);
    }
}
