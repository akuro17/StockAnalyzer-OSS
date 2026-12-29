namespace StockAnalyzer.Core.Calculator;

public static partial class ExpressionCalculator
{
    // Advanced statistics: append-only slots [1120..1135].
    internal static CalculatorFunctionInfo[] CreateV15FunctionInfos() =>
    [
        new("mat_logdet", 2, 2, "mat_logdet(a, n)"),
        new("mat_geig_sym_vecs", 3, 3, "mat_geig_sym_vecs(a, b, n)"),
        new("stat_log_sum_exp", 1, 1, "stat_log_sum_exp(values)"),
        new("stat_newey_west_se", 2, 2, "stat_newey_west_se(x, maxLag)"),
        new("stat_arch_lm", 2, 2, "stat_arch_lm(resid, lags)"),
        new("stat_shapiro_wilk", 1, 1, "stat_shapiro_wilk(x)"),
        new("stat_wilcoxon_signed", 2, 2, "stat_wilcoxon_signed(x, y)"),
        new("stat_dsr", 3, 3, "stat_dsr(returns, numTrials, srVar)"),
        new("ts_var_coef", 4, 4, "ts_var_coef(panel, rows, cols, lag)"),
        new("ts_var_ic", 4, 4, "ts_var_ic(panel, rows, cols, lag)"),
        new("ts_eg_coint", 3, 3, "ts_eg_coint(y, x, maxLag)"),
        new("ssm_kalman_1d_smooth", 5, 5, "ssm_kalman_1d_smooth(series, q, r, initX, initP)"),
        new("ssm_kf_loglik", 6, 6, "ssm_kf_loglik(y, m, f, h, q, r)"),
        new("rob_scale_qn", 1, 1, "rob_scale_qn(x)"),
        new("rob_scale_sn", 1, 1, "rob_scale_sn(x)"),
        new("rob_quantile_reg", 5, 5, "rob_quantile_reg(y, x, rows, cols, tau)"),
    ];
}
