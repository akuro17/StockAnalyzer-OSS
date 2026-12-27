using System;

namespace StockAnalyzer.Core.Calculator;

public static partial class DslFunctionMetadataCatalog
{
    private static void AddV14Entries(Action<string, DslFunctionCategory, string, string> add)
    {
        add(
            "ols_slope",
            DslFunctionCategory.StatisticsAndProbability,
            "Simple OLS regression slope Sxy / Sxx for y on x (y first; binary64).",
            "ols_slope([2, 4, 6], [1, 2, 3])");
        add(
            "ols_intercept",
            DslFunctionCategory.StatisticsAndProbability,
            "Simple OLS regression intercept mean(y) - slope * mean(x) (y first; binary64).",
            "ols_intercept([3, 5, 7], [1, 2, 3])");
        add(
            "ols_rsq",
            DslFunctionCategory.StatisticsAndProbability,
            "Simple OLS coefficient of determination R^2 in [0, 1] (y first; requires non-flat x and y).",
            "ols_rsq([2, 4, 6], [1, 2, 3])");
        add(
            "ols_forecast",
            DslFunctionCategory.StatisticsAndProbability,
            "Simple OLS point forecast at xNew for y on x (binary64).",
            "ols_forecast(4, [2, 4, 6], [1, 2, 3])");
        add(
            "mirr",
            DslFunctionCategory.FinanceAndRisk,
            "Modified internal rate of return using financeRate and reinvestRate (log-sum-exp binary64).",
            "mirr([-120000, 39000, 30000, 21000, 37000, 46000], 0.10, 0.12)");
        add(
            "xl_npv",
            DslFunctionCategory.FinanceAndRisk,
            "Excel-compatible net present value discounting cash flows starting at t = 1 (checked decimal).",
            "xl_npv(0.05, [100, 200, 300])");
        add(
            "xl_yearfrac",
            DslFunctionCategory.FinanceAndRisk,
            "Excel-compatible year fraction between DSL serial dates (swaps d2 < d1; basis 1 uses Excel average-year rule).",
            "xl_yearfrac(date_serial(2024, 1, 1), date_serial(2025, 1, 1), 1)");
        add(
            "arr_rank_eq",
            DslFunctionCategory.ArraysAndSeries,
            "1-based competition ranks with minimum tie rank (order: 0=asc, 1=desc; opposite to Excel RANK.EQ 0=desc).",
            "arr_rank_eq([10, 20, 20, 30], 0)");
        add(
            "arr_percent_rank",
            DslFunctionCategory.StatisticsAndProbability,
            "Inclusive percentage rank PERCENTRANK.INC in [0, 1] truncated to significance digits (1..10).",
            "arr_percent_rank([10, 20, 30, 40], 25, 3)");
        add(
            "arr_large",
            DslFunctionCategory.ArraysAndSeries,
            "k-th largest element in array a (1-based; k = 1 is maximum).",
            "arr_large([10, 50, 30, 20], 2)");
        add(
            "arr_small",
            DslFunctionCategory.ArraysAndSeries,
            "k-th smallest element in array a (1-based; k = 1 is minimum).",
            "arr_small([10, 50, 30, 20], 2)");
        add(
            "stat_percentile_exc",
            DslFunctionCategory.StatisticsAndProbability,
            "Exclusive percentile (Type-6 / PERCENTILE.EXC) with p first in [1/(n+1), n/(n+1)].",
            "stat_percentile_exc(0.25, [10, 20, 30, 40])");
        add(
            "xl_trimmean",
            DslFunctionCategory.StatisticsAndProbability,
            "Excel-compatible two-sided trimmed mean excluding total percent in [0, 0.98] (alpha = percent / 2).",
            "xl_trimmean([1, 2, 3, 4, 5, 6, 7, 8, 9, 100], 0.2)");
        add(
            "arr_sum_where",
            DslFunctionCategory.ArraysAndSeries,
            "Sum of values where mask[i] != 0 (0 on empty or zero matches).",
            "arr_sum_where([10, 20, 30], [1, 0, 1])");
        add(
            "arr_count_where",
            DslFunctionCategory.ArraysAndSeries,
            "Count of elements in mask where mask[i] != 0.",
            "arr_count_where([1, 0, 1, 0])");
        add(
            "arr_avg_where",
            DslFunctionCategory.ArraysAndSeries,
            "Mean of values where mask[i] != 0 (DomainError when zero elements match).",
            "arr_avg_where([10, 20, 30], [1, 0, 1])");
        add(
            "arr_match_exact",
            DslFunctionCategory.ArraysAndSeries,
            "0-based index of first exact match in array a, or notFoundValue (default -1).",
            "arr_match_exact(20, [10, 20, 30])");
        add(
            "round_up",
            DslFunctionCategory.ElementaryAndBitwise,
            "Rounds x away from zero to digits decimals (-28..10).",
            "round_up(123.451, 2)");
        add(
            "round_down",
            DslFunctionCategory.ElementaryAndBitwise,
            "Rounds x toward zero to digits decimals (-28..10).",
            "round_down(123.459, 2)");
        add(
            "mround",
            DslFunctionCategory.ElementaryAndBitwise,
            "Rounds x to nearest multiple of m (midpoint away from zero; same sign required).",
            "mround(1234, 5)");
        add(
            "date_from_excel",
            DslFunctionCategory.FinanceAndRisk,
            "Converts Excel 1900 serial (>= 61, 1900-03-01+) to DSL Unix serial days (1970-01-01 = 0).",
            "date_from_excel(46037)");
        add(
            "date_to_excel",
            DslFunctionCategory.FinanceAndRisk,
            "Converts DSL Unix serial days (>= -25508, 1900-03-01+) to Excel 1900 serial.",
            "date_to_excel(20468)");
        add(
            "date_year",
            DslFunctionCategory.FinanceAndRisk,
            "Extracts calendar year (1..9999) from DSL serial day.",
            "date_year(date_serial(2026, 1, 15))");
        add(
            "date_month",
            DslFunctionCategory.FinanceAndRisk,
            "Extracts calendar month (1..12) from DSL serial day.",
            "date_month(date_serial(2026, 1, 15))");
        add(
            "date_day",
            DslFunctionCategory.FinanceAndRisk,
            "Extracts day of month (1..31) from DSL serial day.",
            "date_day(date_serial(2026, 1, 15))");
        add(
            "date_weekday",
            DslFunctionCategory.FinanceAndRisk,
            "Day of week for DSL serial day (returnType: 1=Sun1..Sat7 default, 2=Mon1..Sun7, 3=Mon0..Sun6).",
            "date_weekday(date_serial(2026, 1, 15), 1)");
        add(
            "date_edate",
            DslFunctionCategory.FinanceAndRisk,
            "Adds integer months to DSL serial day with end-of-month clamping.",
            "date_edate(date_serial(2024, 1, 31), 1)");
        add(
            "date_eomonth",
            DslFunctionCategory.FinanceAndRisk,
            "Adds integer months to DSL serial day and returns month-end serial day.",
            "date_eomonth(date_serial(2024, 1, 15), 1)");
    }
}
