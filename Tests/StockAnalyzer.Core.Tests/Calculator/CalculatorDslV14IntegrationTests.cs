#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public sealed class CalculatorDslV14IntegrationTests
{
    private static readonly (string Name, int MinArgs, int MaxArgs, string Signature, DslFunctionReturnKind ReturnKind)[] ExpectedV14Specs =
    {
        ("ols_slope", 2, 2, "ols_slope(y, x)", DslFunctionReturnKind.Scalar),
        ("ols_intercept", 2, 2, "ols_intercept(y, x)", DslFunctionReturnKind.Scalar),
        ("ols_rsq", 2, 2, "ols_rsq(y, x)", DslFunctionReturnKind.Scalar),
        ("ols_forecast", 3, 3, "ols_forecast(xNew, y, x)", DslFunctionReturnKind.Scalar),
        ("mirr", 3, 3, "mirr(cf, financeRate, reinvestRate)", DslFunctionReturnKind.Scalar),
        ("xl_npv", 2, 2, "xl_npv(rate, cf)", DslFunctionReturnKind.Scalar),
        ("xl_yearfrac", 2, 3, "xl_yearfrac(d1, d2[, basis])", DslFunctionReturnKind.Scalar),
        ("arr_rank_eq", 1, 2, "arr_rank_eq(a[, order])", DslFunctionReturnKind.Array),
        ("arr_percent_rank", 2, 3, "arr_percent_rank(a, x[, significance])", DslFunctionReturnKind.Scalar),
        ("arr_large", 2, 2, "arr_large(a, k)", DslFunctionReturnKind.Scalar),
        ("arr_small", 2, 2, "arr_small(a, k)", DslFunctionReturnKind.Scalar),
        ("stat_percentile_exc", 2, 2, "stat_percentile_exc(p, a)", DslFunctionReturnKind.Scalar),
        ("xl_trimmean", 2, 2, "xl_trimmean(a, percent)", DslFunctionReturnKind.Scalar),
        ("arr_sum_where", 2, 2, "arr_sum_where(values, mask)", DslFunctionReturnKind.Scalar),
        ("arr_count_where", 1, 1, "arr_count_where(mask)", DslFunctionReturnKind.Scalar),
        ("arr_avg_where", 2, 2, "arr_avg_where(values, mask)", DslFunctionReturnKind.Scalar),
        ("arr_match_exact", 2, 3, "arr_match_exact(target, a[, notFoundValue])", DslFunctionReturnKind.Scalar),
        ("round_up", 2, 2, "round_up(x, digits)", DslFunctionReturnKind.Scalar),
        ("round_down", 2, 2, "round_down(x, digits)", DslFunctionReturnKind.Scalar),
        ("mround", 2, 2, "mround(x, multiple)", DslFunctionReturnKind.Scalar),
        ("date_from_excel", 1, 1, "date_from_excel(excelSerial)", DslFunctionReturnKind.Scalar),
        ("date_to_excel", 1, 1, "date_to_excel(serial)", DslFunctionReturnKind.Scalar),
        ("date_year", 1, 1, "date_year(serial)", DslFunctionReturnKind.Scalar),
        ("date_month", 1, 1, "date_month(serial)", DslFunctionReturnKind.Scalar),
        ("date_day", 1, 1, "date_day(serial)", DslFunctionReturnKind.Scalar),
        ("date_weekday", 1, 2, "date_weekday(serial[, returnType])", DslFunctionReturnKind.Scalar),
        ("date_edate", 2, 2, "date_edate(serial, months)", DslFunctionReturnKind.Scalar),
        ("date_eomonth", 2, 2, "date_eomonth(serial, months)", DslFunctionReturnKind.Scalar),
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

    [Fact]
    public void Registry_Has1120FunctionsWithAppendOnlyV14PartitionAndAsciiMetadata()
    {
        IReadOnlyList<CalculatorFunctionInfo> functions = ExpressionCalculator.Functions;
        Assert.Equal(1136, functions.Count);
        Assert.Equal(28, ExpectedV14Specs.Length);

        int arrayCount = 0;
        for (int i = 0; i < ExpectedV14Specs.Length; i++)
        {
            var spec = ExpectedV14Specs[i];
            CalculatorFunctionInfo fn = functions[1092 + i];
            Assert.Equal(spec.Name, fn.Name);
            Assert.Equal(spec.MinArgs, fn.MinArguments);
            Assert.Equal(spec.MaxArgs, fn.MaxArguments);
            Assert.Equal(spec.Signature, fn.Signature);
            Assert.Equal(spec.ReturnKind, fn.ReturnKind);

            bool expectedArray = spec.ReturnKind == DslFunctionReturnKind.Array;
            Assert.Equal(expectedArray, CalculatorArrayFunctions.ReturnsArray(fn.Name));
            if (expectedArray)
            {
                arrayCount++;
            }

            Assert.True(DslFunctionMetadataCatalog.TryGetMetadata(fn.Name, out DslFunctionMetadata meta));
            Assert.NotEqual(DslFunctionCategory.All, meta.Category);
            Assert.False(string.IsNullOrWhiteSpace(meta.Summary));
            Assert.False(string.IsNullOrWhiteSpace(meta.Example));
            Assert.All(meta.Summary, ch => Assert.True(ch <= 0x7F, $"Non-ASCII char in summary of '{fn.Name}'."));
            Assert.All(meta.Example, ch => Assert.True(ch <= 0x7F, $"Non-ASCII char in example of '{fn.Name}'."));
        }

        Assert.Equal(1, arrayCount);
    }

    [Fact]
    public void Ols_BoundaryFlatSeriesAndForecastInvariants()
    {
        Assert.Equal(CalculatorErrorCode.DimensionMismatch, EvalOne("ols_slope([1, 2], [1, 2, 3])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("ols_slope([1], [1])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("ols_slope([1, 2], [5, 5])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("ols_intercept([1, 2], [5, 5])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("ols_forecast(5, [1, 2], [5, 5])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("ols_forecast([1], [1, 2], [1, 2])").Error?.Code);

        // Flat y with non-flat x: slope=0, intercept=meanY, forecast=meanY, rsq=DomainError.
        ExpressionCalculator.CalculatorBatchResult slopeFlatY = EvalOne("ols_slope([7, 7, 7], [1, 2, 3])");
        Assert.True(slopeFlatY.IsOk);
        Assert.Equal(0m, slopeFlatY.ScalarValue);

        ExpressionCalculator.CalculatorBatchResult intFlatY = EvalOne("ols_intercept([7, 7, 7], [1, 2, 3])");
        Assert.True(intFlatY.IsOk);
        Assert.Equal(7m, intFlatY.ScalarValue);

        ExpressionCalculator.CalculatorBatchResult fcFlatY = EvalOne("ols_forecast(10, [7, 7, 7], [1, 2, 3])");
        Assert.True(fcFlatY.IsOk);
        Assert.Equal(7m, fcFlatY.ScalarValue);

        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("ols_rsq([7, 7, 7], [1, 2, 3])").Error?.Code);

        // Forecast at mean(x) equals mean(y).
        ExpressionCalculator.CalculatorBatchResult fcAtMean = EvalOne("ols_forecast(avg([1, 2, 4, 5]), [2, 5, 4, 9], [1, 2, 4, 5])");
        Assert.True(fcAtMean.IsOk);
        Assert.InRange(Math.Abs(fcAtMean.ScalarValue - 5m), 0m, 1e-12m);
    }

    [Fact]
    public void Mirr_And_XlNpv_DomainErrorsAndLogSumExp512()
    {
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("mirr([-100], 0.1, 0.1)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("mirr([100, 200], 0.1, 0.1)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("mirr([-100, -200], 0.1, 0.1)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("mirr([0, 0, 0], 0.1, 0.1)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("mirr([-100, 200], -1, 0.1)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("mirr([-100, 200], 0.1, -1)").Error?.Code);

        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("xl_npv(0.1, [])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("xl_npv(-1, [100, 200])").Error?.Code);

        // N = 512 with r_reinv = 4.0: naive 5^510 overflows double (~1e356), log-sum-exp remains finite and accurate.
        var cf512 = new decimal[512];
        cf512[0] = -1m;
        cf512[1] = 1m;
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["cf512"] = cf512 };
        ExpressionCalculator.CalculatorBatchResult mirr512 = EvalOne("mirr(cf512, 0.0, 4.0)", arrays: arrays);
        Assert.True(mirr512.IsOk, mirr512.Error?.Message);
        double expectedMirr = Math.Pow(5.0, 510.0 / 511.0) - 1.0;
        Assert.InRange(Math.Abs((double)mirr512.ScalarValue - expectedMirr), 0.0, 1e-10);
    }

    [Fact]
    public void XlYearFrac_SwapLeapBoundariesAndErrors()
    {
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("xl_yearfrac(100.5, 200, 0)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("xl_yearfrac(100, 200, 5)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("xl_yearfrac(-719163, 0, 0)").Error?.Code);

        // d2 < d1 swaps cleanly.
        ExpressionCalculator.CalculatorBatchResult swapped = EvalOne("xl_yearfrac(date_serial(2025, 3, 1), date_serial(2024, 2, 29), 1)");
        ExpressionCalculator.CalculatorBatchResult forward = EvalOne("xl_yearfrac(date_serial(2024, 2, 29), date_serial(2025, 3, 1), 1)");
        Assert.True(swapped.IsOk && forward.IsOk);
        Assert.Equal(forward.ScalarValue, swapped.ScalarValue);

        // 2024-02-29..2025-02-28 (<= 1 year, includes Feb 29) -> 365 / 366.
        ExpressionCalculator.CalculatorBatchResult withinLeap = EvalOne("xl_yearfrac(date_serial(2024, 2, 29), date_serial(2025, 2, 28), 1)");
        Assert.True(withinLeap.IsOk);
        Assert.InRange(Math.Abs(withinLeap.ScalarValue - (365m / 366m)), 0m, 1e-18m);

        // 2024-02-29..2025-03-01 (> 1 year, avg(366, 365) = 365.5) -> 366 / 365.5.
        ExpressionCalculator.CalculatorBatchResult overOneYear = EvalOne("xl_yearfrac(date_serial(2024, 2, 29), date_serial(2025, 3, 1), 1)");
        Assert.True(overOneYear.IsOk);
        Assert.InRange(Math.Abs(overOneYear.ScalarValue - (366m / 365.5m)), 0m, 1e-18m);
    }

    [Fact]
    public void RankPercentLargeSmallPercentileTrimMean_BoundariesAndArenaBudgetSeparation()
    {
        // arr_rank_eq: empty, invalid order, invariants, and ArrayArenaExceeded vs BudgetExceeded.
        ExpressionCalculator.CalculatorBatchResult emptyRank = EvalOne("arr_rank_eq([])");
        Assert.True(emptyRank.IsOk);
        Assert.Empty(emptyRank.ArrayValues!);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_rank_eq([1, 2], 2)").Error?.Code);

        ExpressionCalculator.CalculatorBatchResult rankRes = EvalOne("arr_rank_eq([10, 20, 20, 30])");
        Assert.True(rankRes.IsOk);
        Assert.Equal(new decimal[] { 1m, 2m, 2m, 4m }, rankRes.ArrayValues!);
        Assert.All(rankRes.ArrayValues!, r => Assert.InRange(r, 1m, 4m));
        Assert.True(rankRes.ArrayValues!.Sum() <= 4m * 5m / 2m);

        // Verify BudgetExceeded vs ArrayArenaExceeded separation via math kernel.
        var tinyArena = new DslArrayArena(DslArrayArena.DefaultMaxArenaElements);
        try
        {
            var data512 = Enumerable.Range(1, 512).Select(static i => (decimal)i).ToArray();
            var lowBudget = DslExecutionBudget.Create(maxOps: 1);
            MathResult<DslArrayHandle> budgetFail = DslExcelCompatMath.ArrRankEq(data512, 0m, ref lowBudget, ref tinyArena);
            Assert.Equal(MathErrorCode.BudgetExceeded, budgetFail.Error);
            Assert.Equal(MathErrorCode.BudgetExceeded, lowBudget.LastError);

            // Exhaust arena without exhausting budget -> budget.LastError remains None (mapped to ArrayArenaExceeded).
            var okBudget = DslExecutionBudget.Create(maxOps: 10_000);
            for (int i = 0; i < 8; i++)
            {
                Assert.True(tinyArena.TryAllocate(512, out _, out _));
            }

            MathResult<DslArrayHandle> arenaFail = DslExcelCompatMath.ArrRankEq(data512, 0m, ref okBudget, ref tinyArena);
            Assert.Equal(MathErrorCode.BudgetExceeded, arenaFail.Error);
            Assert.Equal(MathErrorCode.None, okBudget.LastError);
        }
        finally
        {
            tinyArena.Dispose();
        }

        // arr_percent_rank: uniform array [5, 5, 5], 5 -> 0m (zero-division free).
        ExpressionCalculator.CalculatorBatchResult uniformPr = EvalOne("arr_percent_rank([5, 5, 5], 5)");
        Assert.True(uniformPr.IsOk);
        Assert.Equal(0m, uniformPr.ScalarValue);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_percent_rank([5], 5)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_percent_rank([10, 20], 9)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_percent_rank([10, 20], 21)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_percent_rank([10, 20], 15, 0)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_percent_rank([10, 20], 15, 11)").Error?.Code);

        // arr_large / arr_small: n = 513 (ProfileExpanded -> Array.Sort path) & duality invariant.
        var arr513 = Enumerable.Range(1, 513).Select(static i => (decimal)(514 - i)).ToArray();
        var expandedLimits = CalculatorLimits.Default with
        {
            ExpansionMode = DslExpansionMode.ProfileExpanded,
            MaxArrayLength = 1024,
            MaxArenaElements = 8192,
        };
        var arrays513 = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["a513"] = arr513 };
        ExpressionCalculator.CalculatorBatchResult large10 = EvalOne("arr_large(a513, 10)", arrays: arrays513, limits: expandedLimits);
        ExpressionCalculator.CalculatorBatchResult small504 = EvalOne("arr_small(a513, 504)", arrays: arrays513, limits: expandedLimits);
        Assert.True(large10.IsOk && small504.IsOk);
        Assert.Equal(504m, large10.ScalarValue);
        Assert.Equal(large10.ScalarValue, small504.ScalarValue);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_large([], 1)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_small([1, 2], 3)").Error?.Code);

        // stat_percentile_exc: valid range [1/(n+1), n/(n+1)].
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("stat_percentile_exc(0.19, [10, 20, 30, 40])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("stat_percentile_exc(0.81, [10, 20, 30, 40])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("stat_percentile_exc(0.5, [])").Error?.Code);

        // xl_trimmean CF-01 Option A boundary: 0.98 succeeds, > 0.98 fails.
        var arr100 = Enumerable.Range(1, 100).Select(static i => (decimal)i).ToArray();
        var arrays100 = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["a100"] = arr100 };
        ExpressionCalculator.CalculatorBatchResult trimOk = EvalOne("xl_trimmean(a100, 0.98)", arrays: arrays100);
        Assert.True(trimOk.IsOk, trimOk.Error?.Message);
        Assert.Equal(50.5m, trimOk.ScalarValue);

        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("xl_trimmean(a100, 0.9800000001)", arrays: arrays100).Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("xl_trimmean(a100, 0.99)", arrays: arrays100).Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("xl_trimmean(a100, 1)", arrays: arrays100).Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("xl_trimmean(a100, -0.01)", arrays: arrays100).Error?.Code);
    }

    [Fact]
    public void ConditionalMasksRoundingAndDates_AllBoundariesAndInvariants()
    {
        // Conditional mask aggregation & match.
        Assert.Equal(0m, EvalOne("arr_sum_where([], [])").ScalarValue);
        Assert.Equal(0m, EvalOne("arr_count_where([])").ScalarValue);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_avg_where([], [])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("arr_avg_where([10, 20], [0, 0])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DimensionMismatch, EvalOne("arr_sum_where([10], [1, 0])").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DimensionMismatch, EvalOne("arr_avg_where([10], [1, 0])").Error?.Code);
        Assert.Equal(-1m, EvalOne("arr_match_exact(5, [])").ScalarValue);
        Assert.Equal(999m, EvalOne("arr_match_exact(5, [1, 2], 999)").ScalarValue);

        // Rounding: large integer + 10 fractional digits, 1e-28m underflow avoidance, overflow trap.
        var scalars = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["big"] = 1_0000000000000000000000000000m, // 1e28m
            ["tiny"] = 0.0000000000000000000000000001m, // 1e-28m
            ["maxd"] = decimal.MaxValue,
        };
        ExpressionCalculator.CalculatorBatchResult rBig = EvalOne("round_up(big, 10)", scalars: scalars);
        Assert.True(rBig.IsOk);
        Assert.Equal(1_0000000000000000000000000000m, rBig.ScalarValue);

        ExpressionCalculator.CalculatorBatchResult rTinyPos = EvalOne("round_up(tiny, -1)", scalars: scalars);
        Assert.True(rTinyPos.IsOk);
        Assert.Equal(10m, rTinyPos.ScalarValue);

        ExpressionCalculator.CalculatorBatchResult rTinyNeg = EvalOne("round_up(-tiny, -1)", scalars: scalars);
        Assert.True(rTinyNeg.IsOk);
        Assert.Equal(-10m, rTinyNeg.ScalarValue);

        ExpressionCalculator.CalculatorBatchResult rTinyDown = EvalOne("round_down(tiny, -1)", scalars: scalars);
        Assert.True(rTinyDown.IsOk);
        Assert.Equal(0m, rTinyDown.ScalarValue);

        Assert.Equal(CalculatorErrorCode.ArithmeticOverflow, EvalOne("round_up(maxd, -1)", scalars: scalars).Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("round_up(1, -29)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("round_up(1, 11)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("mround(6, -4)").Error?.Code);
        Assert.Equal(0m, EvalOne("mround(6, 0)").ScalarValue);

        // Date Excel boundaries: reject < 61 (including Lotus fake leap day 60), round-trip reversibility.
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("date_from_excel(0)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("date_from_excel(59)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("date_from_excel(60)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("date_from_excel(46037.5)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("date_to_excel(-25509)").Error?.Code);
        Assert.Equal(-25508m, EvalOne("date_from_excel(61)").ScalarValue);
        Assert.Equal(61m, EvalOne("date_to_excel(date_from_excel(61))").ScalarValue);
        Assert.Equal(46037m, EvalOne("date_to_excel(date_from_excel(46037))").ScalarValue);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("date_weekday(0, 4)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("date_edate(date_serial(1, 1, 15), -1)").Error?.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, EvalOne("date_eomonth(date_serial(9999, 12, 15), 1)").Error?.Code);
    }
}
