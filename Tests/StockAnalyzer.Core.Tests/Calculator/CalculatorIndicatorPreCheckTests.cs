#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Models;
using static StockAnalyzer.Core.Tests.Calculator.CalculatorIndicatorTestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>
/// The two checks that run before the budget and the arena: High/Low/Close consistency of the rows that read all three, and the
/// <c>ShortPeriod &lt; LongPeriod</c> order of MACD judged on the default-completed parameters.
/// </summary>
public sealed class CalculatorIndicatorPreCheckTests
{
    private const int BarCount = 20;

    public static IEnumerable<object[]> HighLowCloseRowIds()
        => DslIndicatorBindingCatalog.Rows.Where(row => row.HasHighLowCloseInputs).Select(row => new object[] { row.Id });

    /// <summary>Bars (h, l, c) by name: each is a complete, valid-or-invalid bar that replaces one bar of a valid series.</summary>
    public static IEnumerable<object[]> InvalidBars()
    {
        yield return new object[] { "high-below-low", 10m, 11m, 10.5m };
        yield return new object[] { "close-below-low", 12m, 10m, 9.5m };
        yield return new object[] { "close-above-high", 12m, 10m, 12.5m };
        yield return new object[] { "negative-high-below-low", -3m, -1m, -2m };
        yield return new object[] { "negative-close-above-high", -1m, -3m, -0.5m };
    }

    /// <summary>Valid bars that a positive-price rule would wrongly reject (or that sit exactly on a boundary).</summary>
    public static IEnumerable<object[]> ValidBars()
    {
        yield return new object[] { "high-equals-low-equals-close", 10m, 10m, 10m };
        yield return new object[] { "close-on-low", 12m, 10m, 10m };
        yield return new object[] { "close-on-high", 12m, 10m, 12m };
        yield return new object[] { "negative-bar", -1m, -3m, -2m };
        yield return new object[] { "zero-bar", 0m, 0m, 0m };
        yield return new object[] { "bar-spanning-zero", 2m, -2m, 0m };
    }

    private static string FullCall(DslIndicatorBinding row, string fill)
    {
        var args = new List<string>();
        foreach (DslIndicatorInputRole role in row.Inputs)
        {
            args.Add(role switch
            {
                DslIndicatorInputRole.High => "h",
                DslIndicatorInputRole.Low => "l",
                DslIndicatorInputRole.Close => "c",
                DslIndicatorInputRole.Volume => "v",
                _ => "c",
            });
        }

        args.Add(fill);
        return $"{row.FunctionName}({string.Join(", ", args)})";
    }

    private static (decimal[] High, decimal[] Low, decimal[] Close) ValidSeries()
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(BarCount);
        return (bars.High, bars.Low, bars.Close);
    }

    private static ExpressionCalculator.CalculatorBatchResult Eval(
        string expression,
        decimal[] high,
        decimal[] low,
        decimal[] close,
        CalculatorLimits? limits = null)
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["h"] = high,
            ["l"] = low,
            ["c"] = close,
            ["v"] = Enumerable.Repeat(1000m, close.Length).ToArray(),
        };
        var items = new[] { new ExpressionCalculator.CalculatorBatchItem("r", expression) };
        return ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, limits ?? CalculatorLimits.Default)[0];
    }

    private static void AssertDomainError(ExpressionCalculator.CalculatorBatchResult result, string functionName)
    {
        Assert.False(result.IsOk, "The call unexpectedly succeeded.");
        Assert.Equal(CalculatorErrorCode.DomainError, result.Error!.Code);
        Assert.Equal(functionName, result.Error.Token);
    }

    [Theory]
    [MemberData(nameof(HighLowCloseRowIds))]
    public void AnInvalidBarAtAnyPositionIsADomainError(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        string call = FullCall(row, "0");

        foreach (object[] bar in InvalidBars())
        {
            foreach (int index in new[] { 0, BarCount / 2, BarCount - 1 })
            {
                (decimal[] high, decimal[] low, decimal[] close) = ValidSeries();
                high[index] = (decimal)bar[1];
                low[index] = (decimal)bar[2];
                close[index] = (decimal)bar[3];
                AssertDomainError(Eval(call, high, low, close), row.FunctionName);
            }
        }
    }

    [Theory]
    [MemberData(nameof(HighLowCloseRowIds))]
    public void ValidBoundaryBarsIncludingNegativeAndZeroAreAcceptedAndMatchTheBridge(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        string call = FullCall(row, DistinctiveFill.ToString(CultureInfo.InvariantCulture));

        foreach (object[] bar in ValidBars())
        {
            (decimal[] high, decimal[] low, decimal[] close) = ValidSeries();
            int index = BarCount / 2;
            high[index] = (decimal)bar[1];
            low[index] = (decimal)bar[2];
            close[index] = (decimal)bar[3];

            ExpressionCalculator.CalculatorBatchResult result = Eval(call, high, low, close);

            Assert.True(result.IsOk, $"{bar[0]}: {result.Error?.Code}");
            var bars = new IndicatorTestBars(close, high, low, close, Enumerable.Repeat(1000m, BarCount).ToArray());
            Assert.Equal(
                CalculatorIndicatorTestSupport.RunBridge(row, bars, Array.Empty<decimal>(), 0, DistinctiveFill),
                result.ArrayValues!.ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(HighLowCloseRowIds))]
    public void AnInvalidBarIsRejectedBeforeTheBudgetIsConsumed(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        (decimal[] high, decimal[] low, decimal[] close) = ValidSeries();
        high[BarCount - 1] = 1m;
        low[BarCount - 1] = 2m;
        close[BarCount - 1] = 1.5m;

        // A budget that cannot pay for the call (see the contract tests: 40 units reach the function): the validity answer must still win.
        var tinyBudget = new CalculatorLimits { MaxExecutionOps = 40 };
        AssertDomainError(Eval(FullCall(row, "0"), high, low, close, tinyBudget), row.FunctionName);
    }

    [Fact]
    public void TheBridgePredicateEqualsTheSharedCandleDefinitionOnAGrid()
    {
        decimal[] levels = { -3m, -1m, -0.5m, 0m, 0.5m, 1m, 3m };
        foreach (decimal high in levels)
        {
            foreach (decimal low in levels)
            {
                foreach (decimal close in levels)
                {
                    bool shared = new CandleData(DslIndicatorBridge.SyntheticTimestampOrigin, close, high, low, close, 0L).IsValid();
                    bool expected = high >= low && low <= close && close <= high;
                    Assert.Equal(expected, shared);
                    Assert.Equal(shared, DslIndicatorBridge.AreValidHighLowClose(new[] { high }, new[] { low }, new[] { close }));
                }
            }
        }
    }

    [Fact]
    public void OnlyRowsThatReadHighLowAndCloseCarryTheValidityCheck()
    {
        Assert.Equal(
            new[] { "adx", "atr", "stoch" },
            DslIndicatorBindingCatalog.Rows.Where(row => row.HasHighLowCloseInputs).Select(row => row.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }

    private static ExpressionCalculator.CalculatorBatchResult EvalSeries(string expression, CalculatorLimits? limits = null)
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        return Eval(expression, bars.High, bars.Low, bars.Close, limits);
    }

    [Fact]
    public void MacdRequiresShortBelowLongOnTheDefaultCompletedParameters()
    {
        DslIndicatorBinding macd = CalculatorIndicatorTestSupport.Row("macd");
        DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(macd);
        decimal defaultShort = compiled.DefaultParameterValues[0];
        decimal defaultLong = compiled.DefaultParameterValues[1];
        Assert.Equal(new[] { 12m, 26m, 9m }, compiled.DefaultParameterValues);

        string Call(params decimal[] parameters)
            => $"ind_macd(c, 0{string.Concat(parameters.Select(p => ", " + p.ToString(CultureInfo.InvariantCulture)))})";

        // Rejected: the short period equals or exceeds the (possibly defaulted) long period.
        foreach (string expression in new[]
        {
            Call(defaultLong),
            Call(defaultLong + 4m),
            Call(12m, 12m),
            Call(13m, 12m),
            Call(12m, 12m, 9m),
            Call(30m, 26m, 9m),
        })
        {
            AssertDomainError(EvalSeries(expression), "ind_macd");
        }

        // Accepted: strictly below, with and without the optional parameters and the output selector.
        foreach (string expression in new[]
        {
            Call(),
            Call(defaultShort),
            Call(5m),
            Call(defaultLong - 1m),
            Call(12m, 13m),
            Call(5m, 13m, 4m),
            Call(5m, 13m, 4m, 2m),
        })
        {
            Assert.True(EvalSeries(expression).IsOk, expression);
        }
    }

    [Fact]
    public void AnOrderViolationIsRejectedBeforeTheBudgetAndEveryOutputIsChecked()
    {
        var tinyBudget = new CalculatorLimits { MaxExecutionOps = 40 };
        AssertDomainError(EvalSeries("ind_macd(c, 0, 26)", tinyBudget), "ind_macd");

        for (int output = 0; output < 3; output++)
        {
            AssertDomainError(EvalSeries($"ind_macd(c, 0, 26, 26, 9, {output})"), "ind_macd");
        }
    }

    [Fact]
    public void OnlyMacdDeclaresAnOrderConstraintAndItsIndicesAreValid()
    {
        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows)
        {
            Assert.Null(DslIndicatorBridge.GetCompiled(row).Error);
            Assert.Equal(row.Id == "macd", row.OrderConstraint is not null);
        }

        DslIndicatorParameterOrder order = CalculatorIndicatorTestSupport.Row("macd").OrderConstraint!.Value;
        Assert.Equal("ShortPeriod", CalculatorIndicatorTestSupport.Row("macd").Parameters[order.LessIndex].PropertyName);
        Assert.Equal("LongPeriod", CalculatorIndicatorTestSupport.Row("macd").Parameters[order.GreaterIndex].PropertyName);
    }

    [Fact]
    public void OtherRowsAreNeverRejectedByTheOrderCheck()
    {
        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows.Where(row => row.Id != "macd"))
        {
            Assert.True(DslIndicatorBridge.TryValidateParameterOrder(row, CalculatorIndicatorTestSupport.OverridesOf(row)));
            Assert.True(DslIndicatorBridge.TryValidateParameterOrder(row, ReadOnlySpan<decimal>.Empty));
        }
    }
}
