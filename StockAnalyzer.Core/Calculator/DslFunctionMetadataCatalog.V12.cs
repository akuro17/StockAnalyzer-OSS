using System;

namespace StockAnalyzer.Core.Calculator;

public static partial class DslFunctionMetadataCatalog
{
    private static void AddV12Entries(Action<string, DslFunctionCategory, string, string> add)
    {
        // ---- DSL v12: Linear Algebra (4) ----
        add(
            "mat_cov_shrink_lw",
            DslFunctionCategory.MatricesAndLinearAlgebra,
            "[Non-Causal] Ledoit-Wolf shrinkage covariance matrix (cols*cols row-major) from rows*cols observations X.",
            "mat_cov_shrink_lw([1,2,2,4,3,5,4,8], 4, 2)");
        add(
            "mat_sqrtm",
            DslFunctionCategory.MatricesAndLinearAlgebra,
            "[Non-Causal] Symmetric positive semi-definite matrix principal square root (n*n row-major).",
            "mat_sqrtm([4,0,0,9], 2)");
        add(
            "mat_logm",
            DslFunctionCategory.MatricesAndLinearAlgebra,
            "[Non-Causal] Symmetric positive definite matrix natural logarithm (n*n row-major).",
            "mat_logm([1,0,0,2.718281828], 2)");
        add(
            "mat_geig_sym_vals",
            DslFunctionCategory.MatricesAndLinearAlgebra,
            "[Non-Causal] Ascending eigenvalues (length n) of symmetric generalized eigenproblem A*v = lambda*B*v (B SPD).",
            "mat_geig_sym_vals([2,0,0,6], [1,0,0,2], 2)");

        // ---- DSL v12: Calculus & Signal Processing (5) ----
        add(
            "calc_grad_nd",
            DslFunctionCategory.NumericalAndOptimization,
            "[Causal] Central-difference gradient vector (length d) of scalar expression expr at x0 over vars (1<=d<=8).",
            "calc_grad_nd(x^2 + 3*y, [x, y], [2, 1])");
        add(
            "calc_hessian_nd",
            DslFunctionCategory.NumericalAndOptimization,
            "[Causal] Symmetric central-difference Hessian matrix (d*d row-major) of expr at x0 over vars (1<=d<=8).",
            "calc_hessian_nd(x^2 + x*y + y^2, [x, y], [1, 1])");
        add(
            "calc_arr_trapz",
            DslFunctionCategory.NumericalAndOptimization,
            "[Non-Causal] Exact decimal trapezoidal integral of y over unit spacing or strictly increasing x.",
            "calc_arr_trapz([0, 1, 2, 3])");
        add(
            "calc_arr_cumtrapz",
            DslFunctionCategory.NumericalAndOptimization,
            "[Causal] Exact decimal cumulative trapezoidal integral of y with result[0] = 0.",
            "calc_arr_cumtrapz([0, 1, 2, 3])");
        add(
            "calc_savgol",
            DslFunctionCategory.NumericalAndOptimization,
            "[Causal] One-sided causal Savitzky-Golay smoothing filter evaluated at trailing sample of odd window win.",
            "calc_savgol([1, 2, 3, 4, 5, 6], 5, 2)");

        // ---- DSL v12: Statistics, Probability & Regression (10) ----
        add(
            "stat_psr",
            DslFunctionCategory.StatisticsAndProbability,
            "[Non-Causal] Probabilistic Sharpe Ratio P(SR > srBenchmark) adjusted for skewness and excess kurtosis.",
            "stat_psr([0.01, 0.02, -0.005, 0.015, 0.012], 0)");
        add(
            "stat_beta_down",
            DslFunctionCategory.StatisticsAndProbability,
            "[Non-Causal] Exact decimal downside beta of asset vs bench restricted to strictly negative bench periods.",
            "stat_beta_down([-0.02, -0.04, -0.01, 0.03], [-0.01, -0.02, -0.005, 0.02])");
        add(
            "stat_beta_up",
            DslFunctionCategory.StatisticsAndProbability,
            "[Non-Causal] Exact decimal upside beta of asset vs bench restricted to strictly positive bench periods.",
            "stat_beta_up([0.02, 0.04, 0.01, -0.03], [0.01, 0.02, 0.005, -0.02])");
        add(
            "stat_dcc_corr",
            DslFunctionCategory.StatisticsAndProbability,
            "[Causal] Dynamic Conditional Correlation (DCC-GARCH(1,1)) terminal correlation in [-1, 1].",
            "stat_dcc_corr([0.01, -0.02, 0.03, -0.01, 0.02], [0.012, -0.018, 0.025, -0.008, 0.019])");
        add(
            "stat_matrix_profile",
            DslFunctionCategory.StatisticsAndProbability,
            "[Causal] Left-causal z-normalized STOMP matrix profile (length n-m+1; warmup/flat filled with fill, default 0).",
            "stat_matrix_profile([1, 2, 3, 2, 1, 2, 3, 2, 1, 2], 4, 0)");
        add(
            "stat_frechet_dist",
            DslFunctionCategory.StatisticsAndProbability,
            "[Non-Causal] Discrete Frechet distance between 1D series p and q (p.Length * q.Length <= 65536).",
            "stat_frechet_dist([1, 2, 3], [1, 2.5, 3])");
        add(
            "stat_copula_t_cdf",
            DslFunctionCategory.StatisticsAndProbability,
            "[Causal] Bivariate Student-t copula CDF C_t(u, v; rho, nu) for u,v in [0,1], rho in (-1,1), nu > 0.",
            "stat_copula_t_cdf(0.5, 0.5, 0.5, 5)");
        add(
            "stat_copula_clayton_cdf",
            DslFunctionCategory.StatisticsAndProbability,
            "[Causal] Bivariate Clayton copula CDF C(u, v; theta) for u,v in [0,1] and theta >= 0.",
            "stat_copula_clayton_cdf(0.5, 0.5, 2)");
        add(
            "stat_wasserstein_1d",
            DslFunctionCategory.StatisticsAndProbability,
            "[Non-Causal] 1D Wasserstein-1 (Earth Mover's) distance between empirical distributions x and y.",
            "stat_wasserstein_1d([1, 2, 3], [2, 3, 4])");
        add(
            "reg_lasso_fit",
            DslFunctionCategory.MatricesAndLinearAlgebra,
            "[Non-Causal] L1-penalized LASSO regression returning [beta_0, beta_1..beta_p] via coordinate descent.",
            "reg_lasso_fit([1, 2, 3, 4], [2, 4, 6, 8], 0.1)");

        // ---- DSL v12: Optimization & Portfolio Construction (4) ----
        add(
            "opt_qp_ineq",
            DslFunctionCategory.NumericalAndOptimization,
            "[Non-Causal] Convex QP solver min 0.5*x'Hx + c'x s.t. first nEq equalities, inequalities A*x<=b, lb<=x<=ub.",
            "opt_qp_ineq([2,0,0,2], [-2,-4], [1,1], [2], 1, 0, 2)");
        add(
            "opt_nlls",
            DslFunctionCategory.NumericalAndOptimization,
            "[Non-Causal] Levenberg-Marquardt nonlinear least squares fitting modelExpr(xVar; paramVars) to (xs, ys) from p0.",
            "opt_nlls(a*x + b, x, [a, b], [1, 2, 3], [3, 5, 7], [1, 0])");
        add(
            "port_risk_parity",
            DslFunctionCategory.FinanceAndRisk,
            "[Non-Causal] Long-only risk-parity portfolio weights (sum=1, w>0) for n*n SPD covariance matrix.",
            "port_risk_parity([0.04, 0.01, 0.01, 0.09], 2)");
        add(
            "port_max_sharpe",
            DslFunctionCategory.FinanceAndRisk,
            "[Non-Causal] Maximum Sharpe ratio portfolio weights (sum=1, lb<=w<=ub) given mu, SPD cov, rf, n.",
            "port_max_sharpe([0.08, 0.12], [0.04, 0.01, 0.01, 0.09], 0.02, 2)");

        // ---- DSL v12: Discrete Math & Graph Algorithms (6) ----
        add(
            "graph_mst_weight",
            DslFunctionCategory.MatricesAndLinearAlgebra,
            "[Non-Causal] Minimum spanning tree total weight of connected undirected n*n graph (0=no edge, 1<=n<=22).",
            "graph_mst_weight([0,1,4,1,0,2,4,2,0], 3)");
        add(
            "graph_mst_edges",
            DslFunctionCategory.MatricesAndLinearAlgebra,
            "[Non-Causal] MST edges [u0,v0,w0,...] (length 3*(n-1), u<v, sorted by (w,u,v)) for connected graph (2<=n<=22).",
            "graph_mst_edges([0,1,4,1,0,2,4,2,0], 3)");
        add(
            "graph_shortest_path",
            DslFunctionCategory.MatricesAndLinearAlgebra,
            "[Non-Causal] Single-source Dijkstra shortest path distances (length n; unreachable = -1) from 0-based src.",
            "graph_shortest_path([0,2,0,0,0,3,0,0,0], 3, 0)");
        add(
            "graph_components",
            DslFunctionCategory.MatricesAndLinearAlgebra,
            "[Non-Causal] Undirected graph connected component labels (length n, deterministic 0-based BFS IDs).",
            "graph_components([0,1,0,1,0,0,0,0,0], 3)");
        add(
            "dm_ext_gcd",
            DslFunctionCategory.ElementaryAndBitwise,
            "[Causal] Exact 53-bit extended Euclidean algorithm returning [g, x, y] with g >= 0 and a*x + b*y = g.",
            "dm_ext_gcd(240, 46)");
        add(
            "dm_crt",
            DslFunctionCategory.ElementaryAndBitwise,
            "[Causal] Exact 53-bit generalized Chinese Remainder Theorem returning [x, M] with 0 <= x < M = lcm(mods).",
            "dm_crt([2, 3, 2], [3, 5, 7])");
    }
}
