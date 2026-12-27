namespace StockAnalyzer.Core.Calculator;

public static partial class ExpressionCalculator
{
    /// <summary>
    /// DSL v14 Excel-compatible stock-analysis functions appended at indices
    /// <c>[1092..1119]</c> in canonical append-only order.
    /// </summary>
    internal static CalculatorFunctionInfo[] CreateV14FunctionInfos() => new CalculatorFunctionInfo[]
    {
        new("ols_slope", 2, 2, "ols_slope(y, x)"),
        new("ols_intercept", 2, 2, "ols_intercept(y, x)"),
        new("ols_rsq", 2, 2, "ols_rsq(y, x)"),
        new("ols_forecast", 3, 3, "ols_forecast(xNew, y, x)"),
        new("mirr", 3, 3, "mirr(cf, financeRate, reinvestRate)"),
        new("xl_npv", 2, 2, "xl_npv(rate, cf)"),
        new("xl_yearfrac", 2, 3, "xl_yearfrac(d1, d2[, basis])"),
        new("arr_rank_eq", 1, 2, "arr_rank_eq(a[, order])"),
        new("arr_percent_rank", 2, 3, "arr_percent_rank(a, x[, significance])"),
        new("arr_large", 2, 2, "arr_large(a, k)"),
        new("arr_small", 2, 2, "arr_small(a, k)"),
        new("stat_percentile_exc", 2, 2, "stat_percentile_exc(p, a)"),
        new("xl_trimmean", 2, 2, "xl_trimmean(a, percent)"),
        new("arr_sum_where", 2, 2, "arr_sum_where(values, mask)"),
        new("arr_count_where", 1, 1, "arr_count_where(mask)"),
        new("arr_avg_where", 2, 2, "arr_avg_where(values, mask)"),
        new("arr_match_exact", 2, 3, "arr_match_exact(target, a[, notFoundValue])"),
        new("round_up", 2, 2, "round_up(x, digits)"),
        new("round_down", 2, 2, "round_down(x, digits)"),
        new("mround", 2, 2, "mround(x, multiple)"),
        new("date_from_excel", 1, 1, "date_from_excel(excelSerial)"),
        new("date_to_excel", 1, 1, "date_to_excel(serial)"),
        new("date_year", 1, 1, "date_year(serial)"),
        new("date_month", 1, 1, "date_month(serial)"),
        new("date_day", 1, 1, "date_day(serial)"),
        new("date_weekday", 1, 2, "date_weekday(serial[, returnType])"),
        new("date_edate", 2, 2, "date_edate(serial, months)"),
        new("date_eomonth", 2, 2, "date_eomonth(serial, months)"),
    };
}
