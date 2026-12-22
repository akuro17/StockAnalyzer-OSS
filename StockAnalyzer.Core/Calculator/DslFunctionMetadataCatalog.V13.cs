using System;

namespace StockAnalyzer.Core.Calculator;

public static partial class DslFunctionMetadataCatalog
{
    private static void AddV13Entries(Action<string, DslFunctionCategory, string, string> add)
    {
        add(
            "idx_divisor_adjust",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Adjust index divisor for constituent market cap change using ratio-first decimal arithmetic.",
            "idx_divisor_adjust(1000, 500000, 520000)");
        add(
            "idx_cap_weights",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Water-filling capped weight redistribution with n * max_weight >= 1 and equal-share fallback when uncapped sum is zero.",
            "idx_cap_weights([50, 30, 20], 0.40)");
        add(
            "idx_weight_drift_return",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Post-return drifted index weights from long-only weights and period returns >= -1.",
            "idx_weight_drift_return([0.6, 0.4], [0.10, -0.05])");
        add(
            "idx_futures_fv_div",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Continuous-compounded equity index futures fair value with discrete dividends (0 < t_i <= T).",
            "idx_futures_fv_div(40000, 0.01, 0.25, [300], [0.1])");
        add(
            "idx_futures_fv_div_simple",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Simple-interest equity index futures fair value with discrete dividends (0 < t_i <= T).",
            "idx_futures_fv_div_simple(40000, 0.01, 0.25, [300], [0.1])");
        add(
            "idx_implied_div_pv",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Implied discrete dividend present value spot - futures * exp(-r*T); negative values allowed.",
            "idx_implied_div_pv(40000, 39200, 0.01, 0.25)");
        add(
            "idx_calendar_roll_carry",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Annualized log calendar roll carry ln(f2/f1)/(T2 - T1) using log1p near unity.",
            "idx_calendar_roll_carry(40000, 0.25, 40100, 0.50)");
        add(
            "idx_total_return_points",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Cumulative total return index from price levels and dividend points (t=0 output equals base_tr).",
            "idx_total_return_points([100, 102, 101], [0, 1, 0.5], 1000)");
        add(
            "idx_total_return_yield",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Cumulative total return index from price levels and period dividend yields (t=0 output equals base_tr).",
            "idx_total_return_yield([100, 102, 101], [0, 0.01, 0.005], 1000)");
        add(
            "idx_vix_forward",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] VIX-style forward index level K* + exp(r*T)*(C* - P*) at strike minimizing |C - P|.",
            "idx_vix_forward([39000, 40000, 41000], [1500, 720, 210], [120, 310, 790], 0.005, 0.082192)");
        add(
            "idx_mf_variance",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] CBOE VIX-style model-free annualized variance sigma^2 (decimal unit; requires K_min <= F <= K_max and var > 0).",
            "idx_mf_variance([38000, 39000, 40000, 41000, 42000], [120, 350, 780, 310, 95], 40450, 0.005, 0.08219178)");
        add(
            "idx_vix_interp",
            DslFunctionCategory.FinanceAndRisk,
            "[Causal] Constant-maturity total-variance interpolation returning annualized variance sigma^2 (decimal unit, T1 <= target_T <= T2).",
            "idx_vix_interp(0.04, 0.068493, 0.0484, 0.095890, 0.082192)");
    }
}
