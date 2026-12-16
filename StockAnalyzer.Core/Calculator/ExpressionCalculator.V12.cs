namespace StockAnalyzer.Core.Calculator;

public static partial class ExpressionCalculator
{
    /// <summary>
    /// DSL v12 math functions appended at indices <c>[1051..1079]</c> in canonical append-only order.
    /// </summary>
    internal static CalculatorFunctionInfo[] CreateV12FunctionInfos() => new CalculatorFunctionInfo[]
    {
        // Linear Algebra (4: [1051..1054])
        new("mat_cov_shrink_lw", 3, 3, "mat_cov_shrink_lw(X, rows, cols)"),
        new("mat_sqrtm", 2, 2, "mat_sqrtm(A, n)"),
        new("mat_logm", 2, 2, "mat_logm(A, n)"),
        new("mat_geig_sym_vals", 3, 3, "mat_geig_sym_vals(A, B, n)"),

        // Calculus & Signal Processing (5: [1055..1059])
        new("calc_grad_nd", 3, 4, "calc_grad_nd(expr, vars, x0[, h])"),
        new("calc_hessian_nd", 3, 4, "calc_hessian_nd(expr, vars, x0[, h])"),
        new("calc_arr_trapz", 1, 2, "calc_arr_trapz(y[, x])"),
        new("calc_arr_cumtrapz", 1, 2, "calc_arr_cumtrapz(y[, x])"),
        new("calc_savgol", 3, 3, "calc_savgol(y, win, polyOrder)"),

        // Statistics, Probability & Regression (10: [1060..1069])
        new("stat_psr", 1, 2, "stat_psr(returns[, srBenchmark])"),
        new("stat_beta_down", 2, 2, "stat_beta_down(asset, bench)"),
        new("stat_beta_up", 2, 2, "stat_beta_up(asset, bench)"),
        new("stat_dcc_corr", 2, 2, "stat_dcc_corr(r1, r2)"),
        new("stat_matrix_profile", 2, 3, "stat_matrix_profile(prices, m[, fill])"),
        new("stat_frechet_dist", 2, 2, "stat_frechet_dist(p, q)"),
        new("stat_copula_t_cdf", 4, 4, "stat_copula_t_cdf(u, v, rho, nu)"),
        new("stat_copula_clayton_cdf", 3, 3, "stat_copula_clayton_cdf(u, v, theta)"),
        new("stat_wasserstein_1d", 2, 2, "stat_wasserstein_1d(x, y)"),
        new("reg_lasso_fit", 3, 5, "reg_lasso_fit(X, y, lambda[, tol, maxIter])"),

        // Optimization & Portfolio Construction (4: [1070..1073])
        new("opt_qp_ineq", 7, 8, "opt_qp_ineq(H, c, A, b, nEq, lb, ub[, tol])"),
        new("opt_nlls", 6, 8, "opt_nlls(modelExpr, xVar, paramVars, xs, ys, p0[, tol, maxIter])"),
        new("port_risk_parity", 2, 4, "port_risk_parity(cov, n[, budget, tol])"),
        new("port_max_sharpe", 4, 7, "port_max_sharpe(mu, cov, rf, n[, lb, ub, tol])"),

        // Discrete Math & Graph Algorithms (6: [1074..1079])
        new("graph_mst_weight", 2, 2, "graph_mst_weight(dist, n)"),
        new("graph_mst_edges", 2, 2, "graph_mst_edges(dist, n)"),
        new("graph_shortest_path", 3, 3, "graph_shortest_path(dist, n, src)"),
        new("graph_components", 2, 2, "graph_components(adj, n)"),
        new("dm_ext_gcd", 2, 2, "dm_ext_gcd(a, b)"),
        new("dm_crt", 2, 2, "dm_crt(rems, mods)"),
    };
}
