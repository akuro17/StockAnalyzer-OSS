#nullable enable

using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Calculator;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public sealed class CalculatorDslV14ExcelOracleTests
{
    private const decimal D1RelativeTolerance = 1e-12m;
    private const double D2ClosedFormRelativeTolerance = 1e-10;
    private const double D2ClosedFormAbsoluteTolerance = 1e-12;

    private static ExpressionCalculator.CalculatorBatchResult EvalOne(string expression)
    {
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal),
            new[] { new ExpressionCalculator.CalculatorBatchItem("r", expression) },
            CalculatorLimits.Default);
        Assert.Single(results);
        Assert.True(results[0].IsOk, $"Expression '{expression}' failed: {results[0].Error?.Code} {results[0].Error?.Message}");
        return results[0];
    }

    private static void AssertCloseD2(double expected, decimal actual)
    {
        double act = (double)actual;
        double absErr = Math.Abs(act - expected);
        double relTol = Math.Max(D2ClosedFormAbsoluteTolerance, Math.Abs(expected) * D2ClosedFormRelativeTolerance);
        Assert.True(absErr <= relTol, $"Expected {expected:G17}, got {act:G17} (absErr={absErr:E3}, tol={relTol:E3}).");
    }

    [Fact]
    public void D2Oracles_RegressionAndFinance_MatchClosedFormExcelValues()
    {
        // OLS: x=[1,2,3,4,5], y=[2,3,5,4,6] => slope=0.9, intercept=1.3, rsq=0.81, forecast(6)=6.7.
        AssertCloseD2(0.9, EvalOne("ols_slope([2, 3, 5, 4, 6], [1, 2, 3, 4, 5])").ScalarValue);
        AssertCloseD2(1.3, EvalOne("ols_intercept([2, 3, 5, 4, 6], [1, 2, 3, 4, 5])").ScalarValue);
        AssertCloseD2(0.81, EvalOne("ols_rsq([2, 3, 5, 4, 6], [1, 2, 3, 4, 5])").ScalarValue);
        AssertCloseD2(6.7, EvalOne("ols_forecast(6, [2, 3, 5, 4, 6], [1, 2, 3, 4, 5])").ScalarValue);

        // Excel MIRR textbook oracle: 0.1260941303651595.
        double expectedMirr = Math.Pow(217297.49504 / 120000.0, 1.0 / 5.0) - 1.0;
        AssertCloseD2(expectedMirr, EvalOne("mirr([-120000, 39000, 30000, 21000, 37000, 46000], 0.10, 0.12)").ScalarValue);

        // Excel NPV (t=1 start, D1 checked decimal): 100/1.05 + 200/1.05^2 + 300/1.05^3.
        decimal u = 1m / 1.05m;
        decimal expectedXlNpv = (100m * u) + (200m * u * u) + (300m * u * u * u);
        decimal actualXlNpv = EvalOne("xl_npv(0.05, [100, 200, 300])").ScalarValue;
        Assert.InRange(Math.Abs(actualXlNpv - expectedXlNpv), 0m, expectedXlNpv * D1RelativeTolerance);
    }

    [Fact]
    public void D1Oracles_StatsMasksRoundingAndDates_MatchExactDecimalContracts()
    {
        // Ranking & Order Statistics.
        Assert.Equal(new decimal[] { 1m, 2m, 2m, 4m }, EvalOne("arr_rank_eq([10, 20, 20, 30], 0)").ArrayValues!);
        Assert.Equal(new decimal[] { 4m, 2m, 2m, 1m }, EvalOne("arr_rank_eq([10, 20, 20, 30], 1)").ArrayValues!);
        Assert.Equal(0.333m, EvalOne("arr_percent_rank([10, 20, 20, 30], 20, 3)").ScalarValue);
        Assert.Equal(0.75m, EvalOne("arr_percent_rank([10, 20, 30], 25, 3)").ScalarValue);
        Assert.Equal(30m, EvalOne("arr_large([10, 50, 30, 20], 2)").ScalarValue);
        Assert.Equal(20m, EvalOne("arr_small([10, 50, 30, 20], 2)").ScalarValue);
        Assert.Equal(10m, EvalOne("stat_percentile_exc(0.20, [10, 20, 30, 40])").ScalarValue);
        Assert.Equal(12.5m, EvalOne("stat_percentile_exc(0.25, [10, 20, 30, 40])").ScalarValue);
        Assert.Equal(37.5m, EvalOne("stat_percentile_exc(0.75, [10, 20, 30, 40])").ScalarValue);
        Assert.Equal(40m, EvalOne("stat_percentile_exc(0.80, [10, 20, 30, 40])").ScalarValue);
        Assert.Equal(5.625m, EvalOne("xl_trimmean([1, 2, 3, 4, 5, 6, 7, 8, 10, 100], 0.2)").ScalarValue);

        // Conditional Mask Aggregation & Exact Match.
        Assert.Equal(90m, EvalOne("arr_sum_where([10, 20, 30, 40], arr_map(x >= 20, x, [10, 20, 30, 40]))").ScalarValue);
        Assert.Equal(3m, EvalOne("arr_count_where(arr_map(x >= 20, x, [10, 20, 30, 40]))").ScalarValue);
        Assert.Equal(30m, EvalOne("arr_avg_where([10, 20, 30, 40], arr_map(x >= 20, x, [10, 20, 30, 40]))").ScalarValue);
        Assert.Equal(1m, EvalOne("arr_match_exact(20, [10, 20, 20, 30])").ScalarValue);

        // Rounding.
        Assert.Equal(123.46m, EvalOne("round_up(123.451, 2)").ScalarValue);
        Assert.Equal(-2m, EvalOne("round_up(-1.1, 0)").ScalarValue);
        Assert.Equal(-1m, EvalOne("round_down(-1.9, 0)").ScalarValue);
        Assert.Equal(1300m, EvalOne("round_up(1234, -2)").ScalarValue);
        Assert.Equal(1200m, EvalOne("round_down(1234, -2)").ScalarValue);
        Assert.Equal(1235m, EvalOne("mround(1234, 5)").ScalarValue);
        Assert.Equal(-8m, EvalOne("mround(-6, -4)").ScalarValue);

        // Excel Dates & Calendar.
        Assert.Equal(20468m, EvalOne("date_from_excel(46037)").ScalarValue);
        Assert.Equal(46037m, EvalOne("date_to_excel(date_serial(2026, 1, 15))").ScalarValue);
        Assert.Equal(2026m, EvalOne("date_year(date_serial(2026, 1, 15))").ScalarValue);
        Assert.Equal(1m, EvalOne("date_month(date_serial(2026, 1, 15))").ScalarValue);
        Assert.Equal(15m, EvalOne("date_day(date_serial(2026, 1, 15))").ScalarValue);
        Assert.Equal(5m, EvalOne("date_weekday(date_serial(2026, 1, 15), 1)").ScalarValue);
        Assert.Equal(4m, EvalOne("date_weekday(date_serial(2026, 1, 15), 2)").ScalarValue);
        Assert.Equal(3m, EvalOne("date_weekday(date_serial(2026, 1, 15), 3)").ScalarValue);
        Assert.Equal(EvalOne("date_serial(2024, 2, 29)").ScalarValue, EvalOne("date_edate(date_serial(2024, 1, 31), 1)").ScalarValue);
        Assert.Equal(EvalOne("date_serial(2025, 2, 28)").ScalarValue, EvalOne("date_edate(date_serial(2025, 1, 31), 1)").ScalarValue);
        Assert.Equal(EvalOne("date_serial(2024, 2, 29)").ScalarValue, EvalOne("date_eomonth(date_serial(2024, 1, 10), 1)").ScalarValue);

        // xl_yearfrac basis=1 multi-year division check within D1 relative tolerance.
        decimal actualMulti = EvalOne("xl_yearfrac(date_serial(2024, 1, 1), date_serial(2025, 7, 1), 1)").ScalarValue;
        decimal expectedMulti = 547m / 365.5m;
        Assert.InRange(Math.Abs(actualMulti - expectedMulti), 0m, expectedMulti * D1RelativeTolerance);
    }

    [Fact]
    public void SilentMiscalculationContrast_ExistingDslFunctionsDifferFromExcelHelpers()
    {
        // 1. npv (t=0, binary64) vs xl_npv (t=1, D1 checked decimal).
        decimal dslNpv = EvalOne("npv(0.05, [100, 200, 300])").ScalarValue;
        decimal xlNpv = EvalOne("xl_npv(0.05, [100, 200, 300])").ScalarValue;
        Assert.NotEqual(dslNpv, xlNpv);
        Assert.InRange(Math.Abs((dslNpv / 1.05m) - xlNpv), 0m, 1e-11m);

        // 2. trimmed_mean (one-sided alpha) vs xl_trimmean (two-sided percent).
        decimal dslTrim = EvalOne("trimmed_mean([1, 2, 3, 4, 5, 6, 7, 8, 10, 100], 0.2)").ScalarValue;
        decimal xlTrim = EvalOne("xl_trimmean([1, 2, 3, 4, 5, 6, 7, 8, 10, 100], 0.2)").ScalarValue;
        Assert.Equal(5.5m, dslTrim);
        Assert.Equal(5.625m, xlTrim);

        // 3. yearfrac basis=1 (ISDA) vs xl_yearfrac basis=1 (Excel average-year).
        decimal dslYf = EvalOne("yearfrac(date_serial(2024, 1, 1), date_serial(2025, 7, 1), 1)").ScalarValue;
        decimal xlYf = EvalOne("xl_yearfrac(date_serial(2024, 1, 1), date_serial(2025, 7, 1), 1)").ScalarValue;
        Assert.NotEqual(dslYf, xlYf);

        // 4. quantile (Type-7 / INC) vs stat_percentile_exc (Type-6 / EXC).
        Assert.Equal(17.5m, EvalOne("quantile(0.25, [10, 20, 30, 40])").ScalarValue);
        Assert.Equal(12.5m, EvalOne("stat_percentile_exc(0.25, [10, 20, 30, 40])").ScalarValue);

        // 5. arr_rank (mean tie rank) vs arr_rank_eq (minimum tie rank), and 0=asc vs Excel 0=desc.
        Assert.Equal(new decimal[] { 1m, 2.5m, 2.5m, 4m }, EvalOne("arr_rank([10, 20, 20, 30], 0)").ArrayValues!);
        Assert.Equal(new decimal[] { 1m, 2m, 2m, 4m }, EvalOne("arr_rank_eq([10, 20, 20, 30], 0)").ArrayValues!);

        // 6. date_serial (1970=0) vs date_from_excel (1900 serial).
        Assert.NotEqual(46037m, EvalOne("date_serial(2026, 1, 15)").ScalarValue);
        Assert.Equal(EvalOne("date_serial(2026, 1, 15)").ScalarValue, EvalOne("date_from_excel(46037)").ScalarValue);
    }
}
