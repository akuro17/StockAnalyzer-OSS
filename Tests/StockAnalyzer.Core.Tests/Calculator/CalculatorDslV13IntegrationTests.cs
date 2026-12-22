#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public sealed class CalculatorDslV13IntegrationTests
{
    private static readonly string[] ExpectedV13Names =
    {
        "idx_divisor_adjust",
        "idx_cap_weights",
        "idx_weight_drift_return",
        "idx_futures_fv_div",
        "idx_futures_fv_div_simple",
        "idx_implied_div_pv",
        "idx_calendar_roll_carry",
        "idx_total_return_points",
        "idx_total_return_yield",
        "idx_vix_forward",
        "idx_mf_variance",
        "idx_vix_interp",
    };

    private static readonly HashSet<string> ExpectedV13ArrayFunctions = new(StringComparer.Ordinal)
    {
        "idx_cap_weights",
        "idx_weight_drift_return",
        "idx_total_return_points",
        "idx_total_return_yield",
    };

    private static ExpressionCalculator.CalculatorBatchResult EvalOne(
        string expression,
        Dictionary<string, decimal>? scalars = null,
        Dictionary<string, IReadOnlyList<decimal>>? arrays = null,
        CalculatorLimits? limits = null)
    {
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(
            scalars ?? new Dictionary<string, decimal>(StringComparer.Ordinal),
            arrays ?? new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal),
            new[] { new ExpressionCalculator.CalculatorBatchItem("r", expression) },
            limits ?? CalculatorLimits.Default);
        Assert.Single(results);
        return results[0];
    }

    private static decimal[] BuildSingleCapPerPassWeights(int n, int capCount, decimal maxWeight)
    {
        var raw = new decimal[n];
        for (int i = 0; i < n; i++)
        {
            raw[i] = 1m;
        }

        decimal tailSum = n - capCount;
        for (int k = capCount - 1; k >= 0; k--)
        {
            decimal remNext = 1m - (k + 1) * maxWeight;
            decimal alphaNext = remNext / tailSum;
            decimal req = maxWeight / alphaNext;
            if (k < capCount - 1)
            {
                decimal req2 = (((1m - k * maxWeight) * raw[k + 1]) / maxWeight) - tailSum;
                if (req2 > req)
                {
                    req = req2;
                }
            }

            decimal rk = Math.Round(req * 1.0001m, 6, MidpointRounding.AwayFromZero);
            raw[k] = rk;
            tailSum += rk;
        }

        return raw;
    }

    [Fact]
    public void Registry_Has1092FunctionsWithAppendOnlyV13PartitionAndAsciiMetadata()
    {
        IReadOnlyList<CalculatorFunctionInfo> functions = ExpressionCalculator.Functions;
        Assert.Equal(1092, functions.Count);
        Assert.Equal(12, ExpectedV13Names.Length);

        int arrayCount = 0;
        for (int i = 0; i < ExpectedV13Names.Length; i++)
        {
            CalculatorFunctionInfo fn = functions[1080 + i];
            Assert.Equal(ExpectedV13Names[i], fn.Name);

            bool expectedIsArray = ExpectedV13ArrayFunctions.Contains(fn.Name);
            Assert.Equal(expectedIsArray, CalculatorArrayFunctions.ReturnsArray(fn.Name));
            if (expectedIsArray)
            {
                arrayCount++;
            }

            Assert.True(DslFunctionMetadataCatalog.TryGetMetadata(fn.Name, out DslFunctionMetadata meta));
            Assert.Equal(DslFunctionCategory.FinanceAndRisk, meta.Category);
            Assert.StartsWith("[Causal]", meta.Summary, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(meta.Example));
            Assert.All(meta.Summary, ch => Assert.True(ch <= 0x7F, $"Non-ASCII in summary of '{fn.Name}'."));
            Assert.All(meta.Example, ch => Assert.True(ch <= 0x7F, $"Non-ASCII in example of '{fn.Name}'."));
        }

        Assert.Equal(4, arrayCount);
    }

    [Fact]
    public void GoldenOracles_All12V13FunctionsMatchExpectedValues()
    {
        // 1080 idx_divisor_adjust (including 1e20 ratio-first overflow avoidance)
        ExpressionCalculator.CalculatorBatchResult r1080a = EvalOne("idx_divisor_adjust(10000, 5e14, 5.25e14)");
        Assert.True(r1080a.IsOk, r1080a.Error?.Message);
        Assert.Equal(10500m, r1080a.ScalarValue);

        ExpressionCalculator.CalculatorBatchResult r1080b = EvalOne("idx_divisor_adjust(1e20, 1e20, 1.2e20)");
        Assert.True(r1080b.IsOk, r1080b.Error?.Message);
        Assert.Equal(1.2e20m, r1080b.ScalarValue);

        // 1081 idx_cap_weights (standard + uncapped zero-sum equal share + wide dynamic range)
        ExpressionCalculator.CalculatorBatchResult r1081a = EvalOne("idx_cap_weights([60, 30, 10], 0.50)");
        Assert.True(r1081a.IsOk, r1081a.Error?.Message);
        Assert.Equal(3, r1081a.ArrayValues!.Count);
        Assert.InRange(Math.Abs(r1081a.ArrayValues[0] - 0.5m), 0m, 1e-27m);
        Assert.InRange(Math.Abs(r1081a.ArrayValues[1] - 0.375m), 0m, 1e-27m);
        Assert.InRange(Math.Abs(r1081a.ArrayValues[2] - 0.125m), 0m, 1e-27m);

        ExpressionCalculator.CalculatorBatchResult r1081b = EvalOne("idx_cap_weights([100, 0, 0], 0.40)");
        Assert.True(r1081b.IsOk, r1081b.Error?.Message);
        Assert.InRange(Math.Abs(r1081b.ArrayValues![0] - 0.4m), 0m, 1e-27m);
        Assert.InRange(Math.Abs(r1081b.ArrayValues[1] - 0.3m), 0m, 1e-27m);
        Assert.InRange(Math.Abs(r1081b.ArrayValues[2] - 0.3m), 0m, 1e-27m);

        var wideArrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["w_wide"] = new decimal[] { 1e28m, 0.4m, 0.4m },
        };
        ExpressionCalculator.CalculatorBatchResult r1081c = EvalOne("idx_cap_weights(w_wide, 0.50)", arrays: wideArrays);
        Assert.True(r1081c.IsOk, r1081c.Error?.Message);
        Assert.Equal(0.5m, r1081c.ArrayValues![0]);
        Assert.Equal(0.25m, r1081c.ArrayValues[1]);
        Assert.Equal(0.25m, r1081c.ArrayValues[2]);

        // 1082 idx_weight_drift_return
        ExpressionCalculator.CalculatorBatchResult r1082a = EvalOne("idx_weight_drift_return([0.6, 0.4], [0.10, -0.05])");
        Assert.True(r1082a.IsOk, r1082a.Error?.Message);
        Assert.InRange(Math.Abs((double)r1082a.ArrayValues![0] - (0.66 / 1.04)), 0.0, 1e-15);
        Assert.InRange(Math.Abs((double)r1082a.ArrayValues[1] - (0.38 / 1.04)), 0.0, 1e-15);

        ExpressionCalculator.CalculatorBatchResult r1082b = EvalOne("idx_weight_drift_return([0.6, 0.4], [-1, 0])");
        Assert.True(r1082b.IsOk, r1082b.Error?.Message);
        Assert.Equal(0m, r1082b.ArrayValues![0]);
        Assert.Equal(1m, r1082b.ArrayValues[1]);

        // 1083 idx_futures_fv_div (with dividends + PA-01 empty [])
        ExpressionCalculator.CalculatorBatchResult r1083a = EvalOne("idx_futures_fv_div(40000, 0.05, 0.5, [200, 300], [0.2, 0.4])");
        Assert.True(r1083a.IsOk, r1083a.Error?.Message);
        Assert.InRange(Math.Abs((double)r1083a.ScalarValue - 40508.078451796187), 0.0, 1e-9);

        ExpressionCalculator.CalculatorBatchResult r1083b = EvalOne("idx_futures_fv_div(40000, 0.05, 0.5, [], [])");
        Assert.True(r1083b.IsOk, r1083b.Error?.Message);
        Assert.InRange(Math.Abs((double)r1083b.ScalarValue - 41012.604820977154), 0.0, 1e-9);

        // 1084 idx_futures_fv_div_simple
        ExpressionCalculator.CalculatorBatchResult r1084 = EvalOne("idx_futures_fv_div_simple(40000, 0.05, 0.5, [200, 300], [0.2, 0.4])");
        Assert.True(r1084.IsOk, r1084.Error?.Message);
        Assert.Equal(40495.5m, r1084.ScalarValue);

        ExpressionCalculator.CalculatorBatchResult r1084Empty = EvalOne("idx_futures_fv_div_simple(40000, 0.05, 0.5, [], [])");
        Assert.True(r1084Empty.IsOk, r1084Empty.Error?.Message);
        Assert.Equal(41000m, r1084Empty.ScalarValue);

        // 1085 idx_implied_div_pv (positive & negative + small r*T cancellation resistance)
        ExpressionCalculator.CalculatorBatchResult r1085a = EvalOne("idx_implied_div_pv(40000, 40500, 0.05, 0.5)");
        Assert.True(r1085a.IsOk, r1085a.Error?.Message);
        Assert.InRange(Math.Abs((double)r1085a.ScalarValue - 499.948562852527), 0.0, 1e-9);

        ExpressionCalculator.CalculatorBatchResult r1085b = EvalOne("idx_implied_div_pv(40000, 40000.5, 1e-6, 0.25)");
        Assert.True(r1085b.IsOk, r1085b.Error?.Message);
        Assert.InRange(Math.Abs((double)r1085b.ScalarValue - (-0.489999876250016)), 0.0, 1e-9);

        // 1086 idx_calendar_roll_carry
        ExpressionCalculator.CalculatorBatchResult r1086 = EvalOne("idx_calendar_roll_carry(40000, 0.25, 40400, 0.5)");
        Assert.True(r1086.IsOk, r1086.Error?.Message);
        Assert.InRange(Math.Abs((double)r1086.ScalarValue - 0.039801323413), 0.0, 1e-11);

        // 1087 idx_total_return_points (oracle + PA-03 chunk overlap + 1e16 division-first)
        ExpressionCalculator.CalculatorBatchResult r1087 = EvalOne("idx_total_return_points([100, 105, 102], [1, 2, 0], 1000)");
        Assert.True(r1087.IsOk, r1087.Error?.Message);
        Assert.Equal(1000m, r1087.ArrayValues![0]);
        Assert.Equal(1070m, r1087.ArrayValues[1]);
        Assert.InRange(Math.Abs(r1087.ArrayValues[2] - 1039.4285714285714285714285714m), 0m, 1e-24m);

        var largeTrArrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["pr"] = new decimal[] { 1e16m, 1e16m },
            ["dv"] = new decimal[] { 0m, 0m },
        };
        ExpressionCalculator.CalculatorBatchResult r1087Large = EvalOne("idx_total_return_points(pr, dv, 1e16)", arrays: largeTrArrays);
        Assert.True(r1087Large.IsOk, r1087Large.Error?.Message);
        Assert.Equal(1e16m, r1087Large.ArrayValues![1]);

        // 1088 idx_total_return_yield
        ExpressionCalculator.CalculatorBatchResult r1088 = EvalOne("idx_total_return_yield([100, 105, 102], [0.01, 0.02, 0], 1000)");
        Assert.True(r1088.IsOk, r1088.Error?.Message);
        Assert.Equal(1000m, r1088.ArrayValues![0]);
        Assert.Equal(1070m, r1088.ArrayValues[1]);
        Assert.InRange(Math.Abs(r1088.ArrayValues[2] - 1039.4285714285714285714285714m), 0m, 1e-24m);

        // 1089 idx_vix_forward
        ExpressionCalculator.CalculatorBatchResult r1089 = EvalOne("idx_vix_forward([90, 100, 110], [12, 5.5, 1.5], [1.5, 5.0, 11.0], 0.05, 0.25)");
        Assert.True(r1089.IsOk, r1089.Error?.Message);
        Assert.InRange(Math.Abs((double)r1089.ScalarValue - 100.506289225770), 0.0, 1e-10);

        // 1090 idx_mf_variance (interior F + boundary F==K_min)
        ExpressionCalculator.CalculatorBatchResult r1090a = EvalOne("idx_mf_variance([90, 100, 110], [1.5, 5.25, 1.5], 100.5, 0.05, 0.25)");
        Assert.True(r1090a.IsOk, r1090a.Error?.Message);
        Assert.InRange(Math.Abs((double)r1090a.ScalarValue - 0.067471557556), 0.0, 1e-11);

        ExpressionCalculator.CalculatorBatchResult r1090b = EvalOne("idx_mf_variance([90, 100, 110], [1.5, 5.25, 1.5], 90, 0.05, 0.25)");
        Assert.True(r1090b.IsOk, r1090b.Error?.Message);
        Assert.InRange(Math.Abs((double)r1090b.ScalarValue - 0.067571557556), 0.0, 1e-11);

        // 1091 idx_vix_interp (interior + exact endpoints)
        ExpressionCalculator.CalculatorBatchResult r1091a = EvalOne("idx_vix_interp(0.04, 0.05, 0.09, 0.15, 0.08)");
        Assert.True(r1091a.IsOk, r1091a.Error?.Message);
        Assert.Equal(0.068125m, r1091a.ScalarValue);

        Assert.Equal(0.04m, EvalOne("idx_vix_interp(0.04, 0.05, 0.09, 0.15, 0.05)").ScalarValue);
        Assert.Equal(0.09m, EvalOne("idx_vix_interp(0.04, 0.05, 0.09, 0.15, 0.15)").ScalarValue);
    }

    [Fact]
    public void NumericalStability_ExtremeSmallAndLargeInputsAvoidCancellationAndNaN()
    {
        // Implied dividend PV at r*T = 1e-12 matches exact Taylor/expm1 behavior.
        ExpressionCalculator.CalculatorBatchResult smallRt = EvalOne("idx_implied_div_pv(40000, 40000, 1e-12, 1)");
        Assert.True(smallRt.IsOk, smallRt.Error?.Message);
        Assert.InRange(Math.Abs((double)smallRt.ScalarValue - 4e-8), 0.0, 1e-18);

        // Calendar roll carry with T2 - T1 = 1e-20m (where (double)T2 == (double)T1) must not divide by zero / NaN.
        var tinyDtScalars = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["t1"] = 1m,
            ["t2"] = 1m + 1e-20m,
        };
        ExpressionCalculator.CalculatorBatchResult tinyDt = EvalOne("idx_calendar_roll_carry(100, t1, 100.00000000000000000001, t2)", scalars: tinyDtScalars);
        Assert.True(tinyDt.IsOk, tinyDt.Error?.Message);
        Assert.InRange(Math.Abs((double)tinyDt.ScalarValue - 0.01), 0.0, 1e-6);

        // Overflow before zero-difference multiplication must return ARITHMETIC_OVERFLOW, never NON_FINITE_RESULT (NaN).
        Assert.Equal(CalculatorErrorCode.ArithmeticOverflow, EvalOne("idx_futures_fv_div(100, 800, 1, [0], [0.5])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.ArithmeticOverflow, EvalOne("idx_futures_fv_div(100, -800, 1, [0], [1])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.ArithmeticOverflow, EvalOne("idx_vix_forward([100], [5], [5], 800, 1)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.ArithmeticOverflow, EvalOne("idx_futures_fv_div_simple(100, 1e20, 1e20, [], [])").Error?.Code);
    }

    [Fact]
    public void DomainAndValidationPriority_RespectsDeterministic9StepOrder()
    {
        // Step 4 (DimensionMismatch) beats Step 5 (BudgetExceeded > 512) and Step 6 (DomainError).
        var over512A = Enumerable.Repeat(-1m, 513).ToArray();
        var over512B = Enumerable.Repeat(-1m, 514).ToArray();
        var over512BEqual = Enumerable.Repeat(-1m, 513).ToArray();

        var defaultBudget = DslExecutionBudget.CreateDefault();
        var stdArena = new DslArrayArena(DslArrayArena.DefaultMaxArenaElements);
        try
        {
            Assert.Equal(
                MathErrorCode.DimensionMismatch,
                DslIndexMath.IdxWeightDriftReturn(over512A, over512B, ref defaultBudget, ref stdArena).Error);

            // Step 5 (BudgetExceeded > EffectiveMaxArrayLength) beats Step 6 (DomainError).
            Assert.Equal(
                MathErrorCode.BudgetExceeded,
                DslIndexMath.IdxWeightDriftReturn(over512A, over512BEqual, ref defaultBudget, ref stdArena).Error);
        }
        finally
        {
            stdArena.Dispose();
        }

        Assert.Equal(
            CalculatorErrorCode.DimensionMismatch,
            EvalOne("idx_weight_drift_return([-1, -1], [-1, -1, -1])").Error?.Code);

        // [1082] Step 6 DomainError MUST beat Step 7 (BudgetExceeded) and Step 8 (ArrayArenaExceeded) at kernel level.
        var badWeights = new decimal[] { -0.1m, 1.1m };
        var goodReturns = new decimal[] { 0.05m, 0.05m };
        var tightBudget = DslExecutionBudget.Create(maxOps: 1);
        var zeroArena = new DslArrayArena(DslArrayArena.DefaultMaxArenaElements);
        try
        {
            // Exhaust arena to leave 0 capacity.
            Assert.True(zeroArena.TryAllocate(512, out _, out _));
            for (int i = 0; i < 7; i++)
            {
                Assert.True(zeroArena.TryAllocate(512, out _, out _));
            }

            MathResult<DslArrayHandle> driftBadWeight = DslIndexMath.IdxWeightDriftReturn(badWeights, goodReturns, ref tightBudget, ref zeroArena);
            Assert.Equal(MathErrorCode.DomainError, driftBadWeight.Error);

            var goodWeights = new decimal[] { 0.5m, 0.5m };
            var badReturns = new decimal[] { -1.1m, 0.05m };
            MathResult<DslArrayHandle> driftBadRet = DslIndexMath.IdxWeightDriftReturn(goodWeights, badReturns, ref tightBudget, ref zeroArena);
            Assert.Equal(MathErrorCode.DomainError, driftBadRet.Error);
        }
        finally
        {
            zeroArena.Dispose();
        }

        // Dividend boundaries, VIX bounds, and cap-weight bounds.
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_futures_fv_div(100, 0.01, 0.5, [1], [0])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_futures_fv_div_simple(100, 1e20, 1e20, [1], [0])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_futures_fv_div(100, 0.01, 0, [1], [0])").Error?.Code);
        Assert.Equal(100m, EvalOne("idx_futures_fv_div(100, 0.01, 0, [], [])").ScalarValue);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_futures_fv_div(100, 0.01, 1, [150], [0.5])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_futures_fv_div_simple(100, 0.01, 1, [150], [0.5])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_cap_weights([1, 1, 1], 0.33)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_vix_forward([100, 100], [5, 5], [5, 5], 0.01, 0.25)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_vix_forward([10], [1], [20], 0.05, 0.25)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_mf_variance([100], [5], 100, 0.05, 0.25)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_mf_variance([90, 100], [5, 5], 89.9, 0.05, 0.25)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_mf_variance([90, 100], [5, 5], 100.1, 0.05, 0.25)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_mf_variance([90, 100, 110], [0, 0, 0], 100.5, 0.05, 0.25)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("idx_vix_interp(0.04, 0.05, 0.09, 0.15, 0.20)").Error?.Code);
    }

    [Fact]
    public void CapWeights_OptionBBudgetAndArenaRollback_On512Elements()
    {
        // 1. Default budget (10,000): 512-element 20-cap cascade (21 passes = 352 units) completes in single call,
        //    while 30 repeated calls via sigma (10,560 > 10,000 ops, arena expanded above 4,096) fail with BUDGET_EXCEEDED.
        decimal[] cascade20 = BuildSingleCapPerPassWeights(512, 20, 0.04m);
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["c20"] = cascade20,
        };

        ExpressionCalculator.CalculatorBatchResult singleOk = EvalOne("idx_cap_weights(c20, 0.04)", arrays: arrays);
        Assert.True(singleOk.IsOk, singleOk.Error?.Message);
        Assert.Equal(512, singleOk.ArrayValues!.Count);
        Assert.InRange(Math.Abs(singleOk.ArrayValues.Sum() - 1m), 0m, 1e-24m);

        CalculatorLimits largeArenaLimits = CalculatorLimits.Default with
        {
            MaxArenaElements = DslArrayArena.MaxAllowedArenaElements,
        };
        ExpressionCalculator.CalculatorBatchResult chainedFail = EvalOne(
            "sigma(sum(idx_cap_weights(c20, 0.04)), i, 1, 30)",
            arrays: arrays,
            limits: largeArenaLimits);
        Assert.False(chainedFail.IsOk);
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, chainedFail.Error?.Code);

        // 2. Restricted budget maxOps = 319: initial (16) + 18 passes (288) = 304 <= 319 succeeds;
        //    19th pass (320 > 319) fails with BudgetExceeded and restores arena.Cursor without leaking.
        decimal[] cascade17 = BuildSingleCapPerPassWeights(512, 17, 0.04m);
        decimal[] cascade18 = BuildSingleCapPerPassWeights(512, 18, 0.04m);

        var arena = new DslArrayArena(DslArrayArena.DefaultMaxArenaElements);
        try
        {
            var budgetPass18 = DslExecutionBudget.Create(maxOps: 319);
            MathResult<DslArrayHandle> ok18 = DslIndexMath.IdxCapWeights(cascade17, 0.04m, ref budgetPass18, ref arena);
            Assert.True(ok18.IsOk, $"18-pass 512-element run should fit in 304 <= 319 units, got {ok18.Error}.");
            Assert.Equal(512, arena.Cursor);

            int cursorBeforeFail = arena.Cursor;
            var budgetFail19 = DslExecutionBudget.Create(maxOps: 319);
            MathResult<DslArrayHandle> fail19 = DslIndexMath.IdxCapWeights(cascade18, 0.04m, ref budgetFail19, ref arena);
            Assert.Equal(MathErrorCode.BudgetExceeded, fail19.Error);
            Assert.Equal(cursorBeforeFail, arena.Cursor);
        }
        finally
        {
            arena.Dispose();
        }
    }
}
