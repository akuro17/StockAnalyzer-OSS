using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public sealed class CalculatorDslV12IntegrationTests
{
    private static readonly string[] ExpectedV12Names =
    {
        "mat_cov_shrink_lw",
        "mat_sqrtm",
        "mat_logm",
        "mat_geig_sym_vals",
        "calc_grad_nd",
        "calc_hessian_nd",
        "calc_arr_trapz",
        "calc_arr_cumtrapz",
        "calc_savgol",
        "stat_psr",
        "stat_beta_down",
        "stat_beta_up",
        "stat_dcc_corr",
        "stat_matrix_profile",
        "stat_frechet_dist",
        "stat_copula_t_cdf",
        "stat_copula_clayton_cdf",
        "stat_wasserstein_1d",
        "reg_lasso_fit",
        "opt_qp_ineq",
        "opt_nlls",
        "port_risk_parity",
        "port_max_sharpe",
        "graph_mst_weight",
        "graph_mst_edges",
        "graph_shortest_path",
        "graph_components",
        "dm_ext_gcd",
        "dm_crt",
    };

    private static readonly HashSet<string> ExpectedV12ArrayFunctions = new(StringComparer.Ordinal)
    {
        "mat_cov_shrink_lw",
        "mat_sqrtm",
        "mat_logm",
        "mat_geig_sym_vals",
        "calc_grad_nd",
        "calc_hessian_nd",
        "calc_arr_cumtrapz",
        "calc_savgol",
        "stat_matrix_profile",
        "reg_lasso_fit",
        "opt_qp_ineq",
        "opt_nlls",
        "port_risk_parity",
        "port_max_sharpe",
        "graph_mst_edges",
        "graph_shortest_path",
        "graph_components",
        "dm_ext_gcd",
        "dm_crt",
    };

    private static readonly HashSet<string> ExpectedV12CausalFunctions = new(StringComparer.Ordinal)
    {
        "calc_grad_nd",
        "calc_hessian_nd",
        "calc_arr_cumtrapz",
        "calc_savgol",
        "stat_dcc_corr",
        "stat_matrix_profile",
        "stat_copula_t_cdf",
        "stat_copula_clayton_cdf",
        "dm_ext_gcd",
        "dm_crt",
    };

    [Fact]
    public void Registry_HasExpectedTotalFunctionsWithAppendOnlyV12PartitionAndAsciiMetadata()
    {
        IReadOnlyList<CalculatorFunctionInfo> functions = ExpressionCalculator.Functions;
        Assert.Equal(1092, functions.Count);
        Assert.Equal(29, ExpectedV12Names.Length);
        Assert.Equal(19, ExpectedV12ArrayFunctions.Count);
        Assert.Equal(10, ExpectedV12CausalFunctions.Count);

        int arrayCount = 0;
        int causalCount = 0;

        for (int i = 0; i < ExpectedV12Names.Length; i++)
        {
            CalculatorFunctionInfo fn = functions[1051 + i];
            Assert.Equal(ExpectedV12Names[i], fn.Name);

            bool expectedIsArray = ExpectedV12ArrayFunctions.Contains(fn.Name);
            Assert.Equal(expectedIsArray, CalculatorArrayFunctions.ReturnsArray(fn.Name));
            if (expectedIsArray)
            {
                arrayCount++;
            }

            Assert.True(DslFunctionMetadataCatalog.TryGetMetadata(fn.Name, out DslFunctionMetadata meta));
            Assert.False(string.IsNullOrWhiteSpace(meta.Summary));
            Assert.False(string.IsNullOrWhiteSpace(meta.Example));
            Assert.All(meta.Summary, ch => Assert.True(ch <= 0x7F, $"Non-ASCII char in summary of '{fn.Name}'."));
            Assert.All(meta.Example, ch => Assert.True(ch <= 0x7F, $"Non-ASCII char in example of '{fn.Name}'."));

            bool expectedCausal = ExpectedV12CausalFunctions.Contains(fn.Name);
            if (expectedCausal)
            {
                Assert.StartsWith("[Causal]", meta.Summary, StringComparison.Ordinal);
                causalCount++;
            }
            else
            {
                Assert.StartsWith("[Non-Causal]", meta.Summary, StringComparison.Ordinal);
            }
        }

        Assert.Equal(19, arrayCount);
        Assert.Equal(10, causalCount);
    }

    [Fact]
    public void EvaluateBatch_All29V12FunctionsSucceedEndToEnd()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["obs"] = new decimal[]
            {
                0.012m, 0.008m,
                -0.015m, -0.010m,
                0.022m, 0.019m,
                -0.005m, -0.002m,
                0.018m, 0.015m,
                -0.009m, -0.011m,
            },
            ["spd2"] = new decimal[] { 4m, 1.2m, 1.2m, 2.5m },
            ["sym2"] = new decimal[] { 2m, 0.5m, 0.5m, -1m },
            ["r1"] = new decimal[]
            {
                0.010m, -0.008m, 0.015m, -0.012m, 0.009m, -0.004m, 0.018m, -0.011m, 0.007m, -0.006m,
                0.014m, -0.009m, 0.011m, -0.005m, 0.016m, -0.013m, 0.008m, -0.007m, 0.012m, -0.003m,
            },
            ["r2"] = new decimal[]
            {
                0.008m, -0.006m, 0.012m, -0.010m, 0.007m, -0.003m, 0.014m, -0.009m, 0.005m, -0.005m,
                0.011m, -0.007m, 0.009m, -0.004m, 0.013m, -0.011m, 0.006m, -0.006m, 0.010m, -0.002m,
            },
            ["prices"] = new decimal[] { 100m, 102m, 101m, 105m, 104m, 108m, 107m, 111m, 110m, 114m, 113m, 117m },
            ["x_lasso"] = new decimal[]
            {
                1m, 0m,
                2m, 1m,
                3m, 0m,
                4m, 1m,
                5m, 0m,
                6m, 1m,
            },
            ["y_lasso"] = new decimal[] { 2.1m, 4.9m, 6.2m, 8.8m, 10.1m, 12.9m },
            ["dist3"] = new decimal[]
            {
                0m, 1m, 4m,
                1m, 0m, 2m,
                4m, 2m, 0m,
            },
            ["adj4"] = new decimal[]
            {
                0m, 1m, 0m, 0m,
                1m, 0m, 0m, 0m,
                0m, 0m, 0m, 1m,
                0m, 0m, 1m, 0m,
            },
        };

        var items = new ExpressionCalculator.CalculatorBatchItem[]
        {
            new("f01", "mat_cov_shrink_lw(obs, 6, 2)"),
            new("f02", "mat_sqrtm(spd2, 2)"),
            new("f03", "mat_logm(spd2, 2)"),
            new("f04", "mat_geig_sym_vals(sym2, spd2, 2)"),
            new("f05", "calc_grad_nd(x^2 + 3*y^2, [x, y], [2, -1])"),
            new("f06", "calc_hessian_nd(x^2 + x*y + 2*y^2, [x, y], [1, 1])"),
            new("f07", "calc_arr_trapz([1, 2, 4])"),
            new("f08", "calc_arr_cumtrapz([1, 2, 4])"),
            new("f09", "calc_savgol([1, 2, 3, 4, 5, 6, 7], 5, 2)"),
            new("f10", "stat_psr(r1, 0)"),
            new("f11", "stat_beta_down(r1, r2)"),
            new("f12", "stat_beta_up(r1, r2)"),
            new("f13", "stat_dcc_corr(r1, r2)"),
            new("f14", "stat_matrix_profile(prices, 4, 0)"),
            new("f15", "stat_frechet_dist([0, 1, 2], [0, 1.5, 2])"),
            new("f16", "stat_copula_t_cdf(0.5, 0.5, 0.5, 4)"),
            new("f17", "stat_copula_clayton_cdf(0.5, 0.5, 2)"),
            new("f18", "stat_wasserstein_1d([1, 2, 3], [2, 3, 4])"),
            new("f19", "reg_lasso_fit(x_lasso, y_lasso, 0.05)"),
            new("f20", "opt_qp_ineq([2, 0, 0, 2], [-2, -4], [1, 1], [1], 1, [0, 0], [1, 1])"),
            new("f21", "opt_nlls(a * exp(-b * t), t, [a, b], [0, 1, 2, 3], [2, 1.213061, 0.735759, 0.44626], [1.5, 0.4])"),
            new("f22", "port_risk_parity(spd2, 2)"),
            new("f23", "port_max_sharpe([0.10, 0.06], spd2, 0.02, 2)"),
            new("f24", "graph_mst_weight(dist3, 3)"),
            new("f25", "graph_mst_edges(dist3, 3)"),
            new("f26", "graph_shortest_path(dist3, 3, 0)"),
            new("f27", "graph_components(adj4, 4)"),
            new("f28", "dm_ext_gcd(240, 46)"),
            new("f29", "dm_crt([2, 3, 2], [3, 5, 7])"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            arrays,
            items,
            CalculatorLimits.Default);

        Assert.Equal(29, results.Count);
        foreach (ExpressionCalculator.CalculatorBatchResult r in results)
        {
            Assert.True(r.IsOk, $"{r.Name} ({r.Expression}) failed: {r.Error?.Code} {r.Error?.Message}");
        }

        Assert.Equal(4, results[0].ArrayValues!.Count);
        Assert.Equal(4, results[1].ArrayValues!.Count);
        Assert.Equal(4, results[2].ArrayValues!.Count);
        Assert.Equal(2, results[3].ArrayValues!.Count);
        Assert.InRange(Math.Abs((double)results[4].ArrayValues![0] - 4.0), 0.0, 1e-5);
        Assert.InRange(Math.Abs((double)results[4].ArrayValues![1] - (-6.0)), 0.0, 1e-5);
        Assert.Equal(4, results[5].ArrayValues!.Count);
        Assert.Equal(4.5m, results[6].ScalarValue);
        Assert.Equal(new decimal[] { 0m, 1.5m, 4.5m }, results[7].ArrayValues!);
        Assert.Equal(7, results[8].ArrayValues!.Count);
        Assert.InRange(results[9].ScalarValue, 0m, 1m);
        Assert.InRange(results[12].ScalarValue, -1m, 1m);
        Assert.Equal(9, results[13].ArrayValues!.Count);
        Assert.Equal(0.5m, results[14].ScalarValue);
        Assert.InRange(results[15].ScalarValue, 0m, 1m);
        Assert.InRange(results[16].ScalarValue, 0m, 1m);
        Assert.Equal(1m, results[17].ScalarValue);
        Assert.Equal(3, results[18].ArrayValues!.Count);
        Assert.Equal(2, results[19].ArrayValues!.Count);
        Assert.InRange(Math.Abs((double)results[20].ArrayValues![0] - 2.0), 0.0, 1e-3);
        Assert.InRange(Math.Abs((double)results[20].ArrayValues![1] - 0.5), 0.0, 1e-3);
        Assert.InRange(Math.Abs((double)(results[21].ArrayValues![0] + results[21].ArrayValues![1]) - 1.0), 0.0, 1e-6);
        Assert.InRange(Math.Abs((double)(results[22].ArrayValues![0] + results[22].ArrayValues![1]) - 1.0), 0.0, 1e-6);
        Assert.Equal(3m, results[23].ScalarValue);
        Assert.Equal(new decimal[] { 0m, 1m, 1m, 1m, 2m, 2m }, results[24].ArrayValues!);
        Assert.Equal(new decimal[] { 0m, 1m, 3m }, results[25].ArrayValues!);
        Assert.Equal(new decimal[] { 0m, 0m, 1m, 1m }, results[26].ArrayValues!);
        Assert.Equal(new decimal[] { 2m, -9m, 47m }, results[27].ArrayValues!);
        Assert.Equal(new decimal[] { 23m, 105m }, results[28].ArrayValues!);
    }

    [Fact]
    public void HigherOrder_TwoStageAstVerification_MatchesStageBOracle()
    {
        string[] scalarExprs =
        {
            "x^3 - 3*x*y^2 + sin(y)",
            "x^2 + 2*y^2 + 3*z^2 + x*y - y*z + exp(0.5*z)",
            "x^2*y + cos(y*z) + z^3 - w^2 + ln(1 + x^2 + w^2)",
        };
        string[] scalarVarLists = { "[x, y]", "[x, y, z]", "[x, y, z, w]" };

        foreach (CalculatorDslV12ReferenceData.GradCase tc in CalculatorDslV12ReferenceData.CalcGradNdCases)
        {
            var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
            {
                ["x0"] = tc.X.Select(v => (decimal)v).ToArray(),
            };
            var scalars = new Dictionary<string, decimal>(StringComparer.Ordinal)
            {
                ["h"] = (decimal)tc.H,
            };
            string expr = $"calc_grad_nd({scalarExprs[tc.FuncId]}, {scalarVarLists[tc.FuncId]}, x0, h)";
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> res = ExpressionCalculator.EvaluateBatch(
                scalars,
                arrays,
                new[] { new ExpressionCalculator.CalculatorBatchItem("g", expr) },
                CalculatorLimits.Default);

            Assert.True(res[0].IsOk, $"{tc.Name}: {res[0].Error?.Message}");
            Assert.Equal(tc.ExpectedGrad.Length, res[0].ArrayValues!.Count);
            for (int i = 0; i < tc.ExpectedGrad.Length; i++)
            {
                double diff = Math.Abs((double)res[0].ArrayValues![i] - tc.ExpectedGrad[i]);
                Assert.True(diff <= 1e-5, $"{tc.Name}[{i}] expected {tc.ExpectedGrad[i]}, got {res[0].ArrayValues![i]}");
            }
        }

        foreach (CalculatorDslV12ReferenceData.HessCase tc in CalculatorDslV12ReferenceData.CalcHessianNdCases)
        {
            var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
            {
                ["x0"] = tc.X.Select(v => (decimal)v).ToArray(),
            };
            var scalars = new Dictionary<string, decimal>(StringComparer.Ordinal)
            {
                ["h"] = (decimal)tc.H,
            };
            string expr = $"calc_hessian_nd({scalarExprs[tc.FuncId]}, {scalarVarLists[tc.FuncId]}, x0, h)";
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> res = ExpressionCalculator.EvaluateBatch(
                scalars,
                arrays,
                new[] { new ExpressionCalculator.CalculatorBatchItem("hess", expr) },
                CalculatorLimits.Default);

            Assert.True(res[0].IsOk, $"{tc.Name}: {res[0].Error?.Message}");
            Assert.Equal(tc.ExpectedHess.Length, res[0].ArrayValues!.Count);
            for (int i = 0; i < tc.ExpectedHess.Length; i++)
            {
                double diff = Math.Abs((double)res[0].ArrayValues![i] - tc.ExpectedHess[i]);
                Assert.True(diff <= 1e-4, $"{tc.Name}[{i}] expected {tc.ExpectedHess[i]}, got {res[0].ArrayValues![i]}");
            }
        }

        string[] nllsExprs =
        {
            "a * exp(-b * t)",
            "(a * t) / (b + t)",
            "a * exp(-0.5 * ((t - b) / c)^2)",
        };
        string[] nllsParamLists = { "[a, b]", "[a, b]", "[a, b, c]" };
        for (int idx = 0; idx < CalculatorDslV12ReferenceData.OptNllsCases.Length; idx++)
        {
            CalculatorDslV12ReferenceData.NllsCase tc = CalculatorDslV12ReferenceData.OptNllsCases[idx];
            var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
            {
                ["xs"] = tc.T.Select(v => (decimal)v).ToArray(),
                ["ys"] = tc.Y.Select(v => (decimal)v).ToArray(),
                ["p0"] = tc.P0.Select(v => (decimal)v).ToArray(),
            };
            string expr = $"opt_nlls({nllsExprs[idx]}, t, {nllsParamLists[idx]}, xs, ys, p0, 1e-8, 120)";
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> res = ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(StringComparer.Ordinal),
                arrays,
                new[] { new ExpressionCalculator.CalculatorBatchItem("fit", expr) },
                CalculatorLimits.Default);

            Assert.True(res[0].IsOk, $"{tc.Name}: {res[0].Error?.Message}");
            Assert.Equal(tc.ExpectedP.Length, res[0].ArrayValues!.Count);
            for (int i = 0; i < tc.ExpectedP.Length; i++)
            {
                double diff = Math.Abs((double)res[0].ArrayValues![i] - tc.ExpectedP[i]);
                Assert.True(diff <= 1e-4, $"{tc.Name}[{i}] expected {tc.ExpectedP[i]}, got {res[0].ArrayValues![i]}");
            }
        }
    }

    [Fact]
    public void HigherOrder_ScopeCaptureShadowingAndUnresolvedIdentifierDetection()
    {
        var scalars = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["k"] = 3m,
            ["x"] = 999m,
        };

        var items = new ExpressionCalculator.CalculatorBatchItem[]
        {
            new("capture", "calc_grad_nd(k * x^2 + y, [x, y], [2, 1])"),
            new("shadow", "calc_grad_nd(x^2, [x], [3])"),
            new("undef_grad", "calc_grad_nd(x^2 + missing_var, [x], [1])"),
            new("undef_nlls", "opt_nlls(a * t + unknown_c, t, [a], [1, 2], [2, 4], [1])"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(
            scalars,
            null,
            items,
            CalculatorLimits.Default);

        Assert.True(results[0].IsOk, results[0].Error?.Message);
        Assert.InRange(Math.Abs((double)results[0].ArrayValues![0] - 12.0), 0.0, 1e-5);
        Assert.InRange(Math.Abs((double)results[0].ArrayValues![1] - 1.0), 0.0, 1e-5);

        Assert.True(results[1].IsOk, results[1].Error?.Message);
        Assert.InRange(Math.Abs((double)results[1].ArrayValues![0] - 6.0), 0.0, 1e-5);

        Assert.False(results[2].IsOk);
        Assert.Equal(CalculatorErrorCode.UndefinedName, results[2].Error!.Code);

        Assert.False(results[3].IsOk);
        Assert.Equal(CalculatorErrorCode.UndefinedName, results[3].Error!.Code);
    }

    [Fact]
    public void AbnormalInputsAndBudgetExhaustion_ReturnDeterministicErrorCodes()
    {
        var items = new ExpressionCalculator.CalculatorBatchItem[]
        {
            new("non_spd_logm", "mat_logm([1, 0, 0, -1], 2)"),
            new("neg_edge_dijkstra", "graph_shortest_path([0, -1, 0, -1, 0, 1, 0, 1, 0], 3, 0)"),
            new("even_savgol", "calc_savgol([1, 2, 3, 4, 5], 4, 2)"),
            new("inconsistent_crt", "dm_crt([1, 2], [4, 4])"),
            new("dim_mismatch_sqrtm", "mat_sqrtm([1, 2, 3], 2)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            null,
            items,
            CalculatorLimits.Default);

        Assert.Equal(CalculatorErrorCode.DomainError, results[0].Error!.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, results[1].Error!.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, results[2].Error!.Code);
        Assert.Equal(CalculatorErrorCode.DomainError, results[3].Error!.Code);
        Assert.Equal(CalculatorErrorCode.DimensionMismatch, results[4].Error!.Code);

        var tightLimits = new CalculatorLimits { MaxExecutionOps = 5 };
        var prices = Enumerable.Range(0, 40).Select(i => 100m + (i % 7)).ToArray();
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> budgetRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["p"] = prices },
            new[] { new ExpressionCalculator.CalculatorBatchItem("mp", "stat_matrix_profile(p, 5)") },
            tightLimits);

        Assert.False(budgetRes[0].IsOk);
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, budgetRes[0].Error!.Code);
    }
}
