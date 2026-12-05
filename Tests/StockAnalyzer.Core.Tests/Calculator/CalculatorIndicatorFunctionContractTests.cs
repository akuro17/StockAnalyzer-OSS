#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using static StockAnalyzer.Core.Tests.Calculator.CalculatorIndicatorTestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>The <c>ind_*</c> functions through <see cref="ExpressionCalculator"/>: grammar, error contract, budget, composition.</summary>
public sealed class CalculatorIndicatorFunctionContractTests
{
    public static IEnumerable<object[]> RowOutputs() => CalculatorIndicatorTestSupport.RowOutputs();

    public static IEnumerable<object[]> RowIds() => CalculatorIndicatorTestSupport.RowIds();

    private static Dictionary<string, IReadOnlyList<decimal>> Arrays(IndicatorTestBars bars) => new(StringComparer.Ordinal)
    {
        ["o"] = bars.Open,
        ["h"] = bars.High,
        ["l"] = bars.Low,
        ["c"] = bars.Close,
        ["v"] = bars.Volume,
        ["e"] = Array.Empty<decimal>(),
        ["one"] = new[] { 100m },
    };

    private static ExpressionCalculator.CalculatorBatchResult Eval(
        string expression,
        IndicatorTestBars? bars = null,
        CalculatorLimits? limits = null,
        Dictionary<string, IReadOnlyList<decimal>>? arrays = null)
    {
        bars ??= CalculatorIndicatorTestSupport.Generate();
        var items = new[] { new ExpressionCalculator.CalculatorBatchItem("r", expression) };
        return ExpressionCalculator.EvaluateBatch(NoScalars, arrays ?? Arrays(bars), items, limits ?? CalculatorLimits.Default)[0];
    }

    private static decimal[] Array_(string expression, IndicatorTestBars? bars = null)
    {
        ExpressionCalculator.CalculatorBatchResult result = Eval(expression, bars);
        Assert.True(result.IsOk, $"{expression} => {result.Error?.Code}: {result.Error?.Message}");
        Assert.True(result.IsArray, $"{expression} returned a scalar.");
        return result.ArrayValues!.ToArray();
    }

    /// <summary>Only DomainError and WrongArgumentCount carry the function name as the error token (the existing FromMathError contract).</summary>
    private static void AssertFails(string expression, CalculatorErrorCode expected, string? token = null, Dictionary<string, IReadOnlyList<decimal>>? arrays = null, CalculatorLimits? limits = null)
    {
        ExpressionCalculator.CalculatorBatchResult result = Eval(expression, null, limits, arrays);
        Assert.False(result.IsOk, $"{expression} unexpectedly succeeded.");
        Assert.Equal(expected, result.Error!.Code);
        if (token is not null)
        {
            Assert.Equal(token, result.Error.Token);
        }
    }

    /// <summary>The DSL text of a call with every parameter and the output selector (when the row has one).</summary>
    private static string FullCall(DslIndicatorBinding row, int outputIndex, decimal fill)
    {
        var args = new List<string>();
        foreach (DslIndicatorInputRole role in row.Inputs)
        {
            args.Add(role switch
            {
                DslIndicatorInputRole.Series => "c",
                DslIndicatorInputRole.Open => "o",
                DslIndicatorInputRole.High => "h",
                DslIndicatorInputRole.Low => "l",
                DslIndicatorInputRole.Close => "c",
                DslIndicatorInputRole.Volume => "v",
                _ => throw new InvalidOperationException(),
            });
        }

        args.Add(fill.ToString(CultureInfo.InvariantCulture));
        args.AddRange(CalculatorIndicatorTestSupport.OverridesOf(row).Select(value => value.ToString(CultureInfo.InvariantCulture)));
        if (row.HasOutputSelector)
        {
            args.Add(outputIndex.ToString(CultureInfo.InvariantCulture));
        }

        return $"{row.FunctionName}({string.Join(", ", args)})";
    }

    private static string MinimalCall(DslIndicatorBinding row)
    {
        string call = FullCall(row, 0, 0m);
        // Inputs + fill only: cut the parameters and the selector.
        string[] parts = call[(row.FunctionName.Length + 1)..^1].Split(", ");
        return $"{row.FunctionName}({string.Join(", ", parts.Take(row.MinArguments))})";
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void TheFunctionReturnsExactlyWhatTheBridgeReturns(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        decimal[] viaDsl = Array_(FullCall(row, outputIndex, DistinctiveFill), bars);
        decimal[] viaBridge = CalculatorIndicatorTestSupport.RunBridge(row, bars, CalculatorIndicatorTestSupport.OverridesOf(row), outputIndex, DistinctiveFill);
        Assert.Equal(viaBridge, viaDsl);
        Assert.Equal(bars.Count, viaDsl.Length);
    }

    [Theory]
    [MemberData(nameof(RowIds))]
    public void DefaultsApplyWhenNoParameterIsGivenAndEveryArityBoundaryIsEnforced(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        decimal[] viaDsl = Array_(MinimalCall(row), bars);
        decimal[] viaBridge = CalculatorIndicatorTestSupport.RunBridge(row, bars, Array.Empty<decimal>(), 0, 0m);
        Assert.Equal(viaBridge, viaDsl);

        string[] parts = FullCall(row, 0, 0m)[(row.FunctionName.Length + 1)..^1].Split(", ");
        string tooFew = $"{row.FunctionName}({string.Join(", ", parts.Take(row.MinArguments - 1))})";
        string tooMany = $"{row.FunctionName}({string.Join(", ", parts.Concat(new[] { "1" }))})";
        AssertFails(tooFew, CalculatorErrorCode.WrongArgumentCount, row.FunctionName);
        AssertFails(tooMany, CalculatorErrorCode.WrongArgumentCount, row.FunctionName);
    }

    [Theory]
    [MemberData(nameof(RowIds))]
    public void ArgumentKindsAreEnforcedForEveryPosition(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        string[] parts = FullCall(row, 0, 0m)[(row.FunctionName.Length + 1)..^1].Split(", ");
        for (int position = 0; position < parts.Length; position++)
        {
            bool isInput = position < row.Inputs.Count;
            string[] changed = (string[])parts.Clone();
            changed[position] = isInput ? "1" : "c";
            AssertFails($"{row.FunctionName}({string.Join(", ", changed)})", CalculatorErrorCode.DomainError, row.FunctionName);
        }
    }

    [Theory]
    [MemberData(nameof(RowIds))]
    public void LengthAndEmptyArrayErrorsFollowTheKindsThenLengthsThenEmptyPriority(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        int inputs = row.Inputs.Count;
        string Call(params string[] arrays) => $"{row.FunctionName}({string.Join(", ", arrays)}, 0)";

        // n = 0 for every input.
        AssertFails(Call(Enumerable.Repeat("e", inputs).ToArray()), CalculatorErrorCode.DomainError, row.FunctionName);

        if (inputs >= 2)
        {
            // [] with a non-empty array: a length mismatch beats the empty-array rule; a scalar in an input position beats the length rule.
            string[] mismatch = Enumerable.Repeat("c", inputs).ToArray();
            mismatch[0] = "e";
            AssertFails(Call(mismatch), CalculatorErrorCode.DimensionMismatch);

            string[] scalarAndMismatch = (string[])mismatch.Clone();
            scalarAndMismatch[1] = "1";
            AssertFails(Call(scalarAndMismatch), CalculatorErrorCode.DomainError, row.FunctionName);
        }
    }

    [Fact]
    public void ASingleBarYieldsTheFillForEveryWarmupBarWithoutAnError()
    {
        decimal[] result = Array_("ind_sma(one, 7, 5)");
        Assert.Equal(new[] { 7m }, result);
    }

    [Fact]
    public void ParameterAndOutputSelectorViolationsAreDomainErrors()
    {
        AssertFails("ind_sma(c, 0, 0)", CalculatorErrorCode.DomainError, "ind_sma");
        AssertFails("ind_sma(c, 0, -3)", CalculatorErrorCode.DomainError, "ind_sma");
        AssertFails("ind_sma(c, 0, 2.5)", CalculatorErrorCode.DomainError, "ind_sma");
        AssertFails("ind_sma(c, 0, 10001)", CalculatorErrorCode.DomainError, "ind_sma");
        AssertFails("ind_sma(c, 0, 5000000000)", CalculatorErrorCode.DomainError, "ind_sma");
        Assert.True(Eval("ind_sma(c, 0, 10000)").IsOk);
        Assert.True(Eval("ind_sma(c, 0, 1)").IsOk);

        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows.Where(r => r.HasOutputSelector))
        {
            string full = FullCall(row, 0, 0m);
            string withOut(string value) => full[..(full.LastIndexOf(", ", StringComparison.Ordinal))] + ", " + value + ")";
            AssertFails(withOut(row.Outputs.Count.ToString(CultureInfo.InvariantCulture)), CalculatorErrorCode.DomainError, row.FunctionName);
            AssertFails(withOut("-1"), CalculatorErrorCode.DomainError, row.FunctionName);
            AssertFails(withOut("0.5"), CalculatorErrorCode.DomainError, row.FunctionName);
            AssertFails(withOut("c"), CalculatorErrorCode.DomainError, row.FunctionName);
        }
    }

    [Fact]
    public void TheOfficialMaskIdiomMarksWarmupBarsThroughTheDsl()
    {
        decimal[] mask = Array_("arr_zip_sub(ind_rsi(c, 0, 14), ind_rsi(c, 1, 14))");
        Assert.All(mask, value => Assert.True(value is 0m or -1m));
        int firstValid = Array.FindIndex(mask, value => value == 0m);
        Assert.True(firstValid > 0, "RSI must have a warm-up prefix.");
        Assert.All(mask.Take(firstValid), value => Assert.Equal(-1m, value));
        Assert.All(mask.Skip(firstValid), value => Assert.Equal(0m, value));
    }

    [Fact]
    public void AnIndicatorOutputFeedsAnotherIndicatorAndTheOtherArrayFunctions()
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        decimal[] sma = Array_("ind_sma(c, 0, 5)", bars);
        decimal[] chained = Array_("ind_rsi(ind_sma(c, 0, 5), 0, 14)", bars);

        var smaAsClose = new IndicatorTestBars(bars.Open, bars.High, bars.Low, sma, bars.Volume);
        DslIndicatorBinding rsi = CalculatorIndicatorTestSupport.Row("rsi");
        Assert.Equal(CalculatorIndicatorTestSupport.RunBridge(rsi, smaAsClose, new[] { 14m }, 0, 0m), chained);

        Assert.Equal(bars.Count, Array_("cross_over(c, ind_sma(c, 0, 7))", bars).Length);
        Assert.Equal(bars.Count, Array_("arr_zip_sub(c, ind_ema(c, 0, 9))", bars).Length);
        ExpressionCalculator.CalculatorBatchResult scalar = Eval("arr_len(ind_sma(c, 0, 7))", bars);
        Assert.True(scalar.IsOk);
        Assert.Equal(bars.Count, (int)scalar.ScalarValue);
    }

    [Fact]
    public void TheExecutionBudgetAndTheArenaAreEnforced()
    {
        // n = 200, Light: 200 * 8 / 32 = 50 budget units per call.
        // The evaluator itself spends a few units on the nodes of the call, so 40 units reach the function and leave it too little.
        var tinyBudget = new CalculatorLimits { MaxExecutionOps = 40 };
        AssertFails("ind_sma(c, 0, 5)", CalculatorErrorCode.BudgetExceeded, limits: tinyBudget);
        Assert.True(Eval("ind_sma(c, 0, 5)", limits: new CalculatorLimits { MaxExecutionOps = 100 }).IsOk);
        Assert.True(Eval("ind_sma(c, 0, 5)").IsOk);

        // The arena holds 4096 elements: eight arrays of 512 leave no room for the result.
        var full = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal);
        for (int i = 0; i < 8; i++)
        {
            full["a" + i] = Enumerable.Repeat(100m, DslArrayArena.MaxArrayLength).ToArray();
        }

        AssertFails("ind_sma(a0, 0, 5)", CalculatorErrorCode.BudgetExceeded, arrays: full);
    }

    [Fact]
    public void EvaluationIsDeterministicAndTheNamesAreReserved()
    {
        Assert.Equal(Array_("ind_ema(c, 0, 12)"), Array_("ind_ema(c, 0, 12)"));
        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows)
        {
            Assert.True(ExpressionCalculator.IsReservedFunctionName(row.FunctionName));
        }
    }
}
