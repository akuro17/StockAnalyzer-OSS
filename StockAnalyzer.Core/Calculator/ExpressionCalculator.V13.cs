namespace StockAnalyzer.Core.Calculator;

public static partial class ExpressionCalculator
{
    /// <summary>
    /// DSL v13 equity index and model-free volatility functions appended at indices
    /// <c>[1080..1091]</c> in canonical append-only order.
    /// </summary>
    internal static CalculatorFunctionInfo[] CreateV13FunctionInfos() => new CalculatorFunctionInfo[]
    {
        new("idx_divisor_adjust", 3, 3, "idx_divisor_adjust(old_divisor, old_total_mcap, new_total_mcap)"),
        new("idx_cap_weights", 2, 2, "idx_cap_weights(raw_weights, max_weight)"),
        new("idx_weight_drift_return", 2, 2, "idx_weight_drift_return(weights, period_returns)"),
        new("idx_futures_fv_div", 5, 5, "idx_futures_fv_div(spot, r, T, div_amounts, div_times)"),
        new("idx_futures_fv_div_simple", 5, 5, "idx_futures_fv_div_simple(spot, r, T, div_amounts, div_times)"),
        new("idx_implied_div_pv", 4, 4, "idx_implied_div_pv(spot, futures, r, T)"),
        new("idx_calendar_roll_carry", 4, 4, "idx_calendar_roll_carry(f1, T1, f2, T2)"),
        new("idx_total_return_points", 3, 3, "idx_total_return_points(price_levels, div_points, base_tr)"),
        new("idx_total_return_yield", 3, 3, "idx_total_return_yield(price_levels, period_yields, base_tr)"),
        new("idx_vix_forward", 5, 5, "idx_vix_forward(strikes, call_mids, put_mids, r, T)"),
        new("idx_mf_variance", 5, 5, "idx_mf_variance(strikes, otm_mids, forward, r, T)"),
        new("idx_vix_interp", 5, 5, "idx_vix_interp(var1, T1, var2, T2, target_T)"),
    };
}
