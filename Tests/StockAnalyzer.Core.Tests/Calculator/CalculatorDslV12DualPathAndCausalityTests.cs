using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("LargeBufferPoolSerial")]
public sealed class CalculatorDslV12DualPathAndCausalityTests
{
    private static CalculatorLimits CreateExpandedLimits(
        int maxArrayLength = 10_000,
        int maxArenaElements = 100_000,
        int maxOps = 2_000_000,
        int maxDepth = 64)
    {
        var resources = new ResolvedPerformanceResources(
            ActiveProfileId: "custom:v12-expanded",
            ActiveProfileName: "V12 Expanded",
            EffectiveParallelism: new ResourceValueWithSource<int>(4, EffectiveResourceSource.PerformanceProfile),
            MaxWorkingMemoryBudgetBytes: new ResourceValueWithSource<long>(2L * 1024L * 1024L * 1024L, EffectiveResourceSource.PerformanceProfile),
            MaxGpuResourceSizeBytes: new ResourceValueWithSource<long>(256L * 1024L * 1024L, EffectiveResourceSource.PerformanceProfile),
            ExpandedDslEnabled: new ResourceValueWithSource<bool>(true, EffectiveResourceSource.PerformanceProfile),
            DslMaxExecutionOps: new ResourceValueWithSource<int>(maxOps, EffectiveResourceSource.PerformanceProfile),
            DslMaxNestingDepth: new ResourceValueWithSource<int>(maxDepth, EffectiveResourceSource.PerformanceProfile),
            DslMaxArenaElements: new ResourceValueWithSource<int>(maxArenaElements, EffectiveResourceSource.PerformanceProfile),
            DslMaxArrayLength: new ResourceValueWithSource<int>(maxArrayLength, EffectiveResourceSource.PerformanceProfile),
            HeavyIndicatorSoftWarningPeriod: new ResourceValueWithSource<int>(2_000, EffectiveResourceSource.PerformanceProfile),
            MaxIndicatorPeriod: new ResourceValueWithSource<int>(10_000, EffectiveResourceSource.PerformanceProfile),
            AsyncOffloadThresholdElements: new ResourceValueWithSource<int>(1_024, EffectiveResourceSource.PerformanceProfile));
        return CalculatorLimits.CreateFromResources(resources);
    }

    private static void AssertZeroLargeBufferLeases()
    {
        Assert.Equal(0L, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);
        Assert.Equal(0L, LargeBufferPool<decimal>.GetSnapshot().ActiveLargeLeases);
        Assert.Equal(0L, LargeBufferPool<int>.GetSnapshot().ActiveLargeLeases);
    }

    [Fact]
    public void StandardVsProfileExpanded_BitIdenticalParity_AndZeroLargeBufferLeaks()
    {
        var y = new decimal[64];
        var x = new decimal[64];
        for (int i = 0; i < 64; i++)
        {
            x[i] = i * 0.5m;
            y[i] = 100m + ((i % 9) * 0.75m) + (i * 0.1m);
        }

        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["x"] = x,
            ["y"] = y,
            ["dist3"] = new decimal[] { 0m, 1m, 4m, 1m, 0m, 2m, 4m, 2m, 0m },
        };

        var items = new ExpressionCalculator.CalculatorBatchItem[]
        {
            new("trapz", "calc_arr_trapz(y, x)"),
            new("cumtrapz", "calc_arr_cumtrapz(y, x)"),
            new("savgol", "calc_savgol(y, 7, 2)"),
            new("mp", "stat_matrix_profile(y, 6, 0)"),
            new("wass", "stat_wasserstein_1d(y, x)"),
            new("sp", "graph_shortest_path(dist3, 3, 0)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> stdRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            arrays,
            items,
            CalculatorLimits.Default);

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> expRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            arrays,
            items,
            CreateExpandedLimits());

        for (int i = 0; i < items.Length; i++)
        {
            Assert.True(stdRes[i].IsOk, stdRes[i].Error?.Message);
            Assert.True(expRes[i].IsOk, expRes[i].Error?.Message);
            Assert.Equal(stdRes[i].IsArray, expRes[i].IsArray);
            if (stdRes[i].IsArray)
            {
                Assert.Equal(stdRes[i].ArrayValues!, expRes[i].ArrayValues!);
            }
            else
            {
                Assert.Equal(stdRes[i].ScalarValue, expRes[i].ScalarValue);
            }
        }

        AssertZeroLargeBufferLeases();
    }

    [Fact]
    public void ProfileExpanded_LargeSeriesAbove512_SucceedsWithZeroLargeBufferLeaks()
    {
        const int n = 2_000;
        var r1 = new decimal[n];
        var r2 = new decimal[n];
        var prices = new decimal[n];
        for (int i = 0; i < n; i++)
        {
            decimal wave = ((i % 13) - 6) * 0.0025m;
            r1[i] = wave + 0.0005m;
            r2[i] = (wave * 0.8m) - 0.0002m;
            prices[i] = 100m + (i * 0.05m) + ((i % 11) * 0.3m);
        }

        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["r1"] = r1,
            ["r2"] = r2,
            ["prices"] = prices,
        };

        var items = new ExpressionCalculator.CalculatorBatchItem[]
        {
            new("trapz", "calc_arr_trapz(prices)"),
            new("cumtrapz", "calc_arr_cumtrapz(prices)"),
            new("savgol", "calc_savgol(prices, 9, 2)"),
            new("psr", "stat_psr(r1, 0)"),
            new("bdown", "stat_beta_down(r1, r2)"),
            new("bup", "stat_beta_up(r1, r2)"),
            new("dcc", "stat_dcc_corr(r1, r2)"),
            new("wass", "stat_wasserstein_1d(r1, r2)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            arrays,
            items,
            CreateExpandedLimits());

        Assert.All(results, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        Assert.Equal(n, results[1].ArrayValues!.Count);
        Assert.Equal(n, results[2].ArrayValues!.Count);
        Assert.InRange(results[3].ScalarValue, 0m, 1m);
        Assert.InRange(results[6].ScalarValue, -1m, 1m);

        AssertZeroLargeBufferLeases();
    }

    [Fact]
    public void StandardContract_RejectsOversizedArray_AndZeroLargeBufferLeaksOnFailure()
    {
        var oversized = new decimal[600];
        for (int i = 0; i < oversized.Length; i++)
        {
            oversized[i] = i + 1m;
        }

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(StringComparer.Ordinal),
                new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["big"] = oversized },
                new[] { new ExpressionCalculator.CalculatorBatchItem("sg", "calc_savgol(big, 5, 2)") },
                CalculatorLimits.Default));

        CalculatorLimits tightExpanded = CreateExpandedLimits(maxOps: 10);
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> budgetFail = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["big"] = oversized },
            new[] { new ExpressionCalculator.CalculatorBatchItem("sg", "calc_savgol(big, 5, 2)") },
            tightExpanded);

        Assert.False(budgetFail[0].IsOk);
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, budgetFail[0].Error!.Code);
        AssertZeroLargeBufferLeases();
    }

    // ------------------------------------------------------------------
    // 11 Causal Prefix-Invariance Tests (covering all 10 [Causal] v12 functions)
    // ------------------------------------------------------------------

    [Fact]
    public void Causality_01_CalcArrCumtrapz_UnitSpacing_PrefixInvariant()
    {
        decimal[] baseY = { 1m, 3m, 2m, 5m, 4m, 6m, 8m, 7m, 9m, 10m };
        decimal[] mutatedY = (decimal[])baseY.Clone();
        const int cutoff = 5;
        for (int i = cutoff + 1; i < mutatedY.Length; i++)
        {
            mutatedY[i] = 999m + i;
        }

        IReadOnlyList<decimal> r1 = EvalArray("calc_arr_cumtrapz(y)", new() { ["y"] = baseY });
        IReadOnlyList<decimal> r2 = EvalArray("calc_arr_cumtrapz(y)", new() { ["y"] = mutatedY });

        for (int i = 0; i <= cutoff; i++)
        {
            Assert.Equal(r1[i], r2[i]);
        }
    }

    [Fact]
    public void Causality_02_CalcArrCumtrapz_NonUniformX_PrefixInvariant()
    {
        decimal[] baseX = { 0m, 0.5m, 1.2m, 2.0m, 3.5m, 4.0m, 5.1m, 7.0m };
        decimal[] baseY = { 2m, 4m, 3m, 6m, 5m, 8m, 7m, 9m };
        decimal[] mutatedX = (decimal[])baseX.Clone();
        decimal[] mutatedY = (decimal[])baseY.Clone();
        const int cutoff = 4;
        mutatedX[5] = 4.9m;
        mutatedX[6] = 8.5m;
        mutatedX[7] = 15.0m;
        mutatedY[5] = -100m;
        mutatedY[6] = 500m;
        mutatedY[7] = 1234m;

        IReadOnlyList<decimal> r1 = EvalArray("calc_arr_cumtrapz(y, x)", new() { ["x"] = baseX, ["y"] = baseY });
        IReadOnlyList<decimal> r2 = EvalArray("calc_arr_cumtrapz(y, x)", new() { ["x"] = mutatedX, ["y"] = mutatedY });

        for (int i = 0; i <= cutoff; i++)
        {
            Assert.Equal(r1[i], r2[i]);
        }
    }

    [Fact]
    public void Causality_03_CalcSavgol_OneSidedTrailing_PrefixInvariant()
    {
        decimal[] baseY = { 10m, 11m, 13m, 12m, 15m, 17m, 16m, 19m, 21m, 20m, 24m, 25m };
        decimal[] mutatedY = (decimal[])baseY.Clone();
        const int cutoff = 7;
        for (int i = cutoff + 1; i < mutatedY.Length; i++)
        {
            mutatedY[i] = -500m * i;
        }

        IReadOnlyList<decimal> r1 = EvalArray("calc_savgol(y, 5, 2)", new() { ["y"] = baseY });
        IReadOnlyList<decimal> r2 = EvalArray("calc_savgol(y, 5, 2)", new() { ["y"] = mutatedY });

        for (int i = 0; i <= cutoff; i++)
        {
            Assert.Equal(r1[i], r2[i]);
        }
    }

    [Fact]
    public void Causality_04_StatMatrixProfile_LeftCausal_PrefixInvariant()
    {
        decimal[] baseP = { 100m, 102m, 101m, 105m, 103m, 108m, 106m, 112m, 111m, 115m, 113m, 118m, 120m, 119m };
        decimal[] mutatedP = (decimal[])baseP.Clone();
        const int m = 4;
        const int cutoffBar = 9;
        for (int i = cutoffBar + 1; i < mutatedP.Length; i++)
        {
            mutatedP[i] = 5000m + (i * 37m);
        }

        IReadOnlyList<decimal> r1 = EvalArray("stat_matrix_profile(p, 4, 0)", new() { ["p"] = baseP });
        IReadOnlyList<decimal> r2 = EvalArray("stat_matrix_profile(p, 4, 0)", new() { ["p"] = mutatedP });

        // Output index k uses subsequence prices[k .. k + m - 1], so k <= cutoffBar - m + 1 only depends on bars <= cutoffBar.
        int maxUnaffectedOutIdx = cutoffBar - m + 1;
        for (int k = 0; k <= maxUnaffectedOutIdx; k++)
        {
            Assert.Equal(r1[k], r2[k]);
        }
    }

    [Fact]
    public void Causality_05_StatDccCorr_PrefixEvaluation_PrefixInvariant()
    {
        decimal[] r1Full =
        {
            0.010m, -0.008m, 0.015m, -0.012m, 0.009m, -0.004m, 0.018m, -0.011m, 0.007m, -0.006m,
            0.014m, -0.009m, 0.011m, -0.005m, 0.016m, -0.013m,
        };
        decimal[] r2Full =
        {
            0.008m, -0.006m, 0.012m, -0.010m, 0.007m, -0.003m, 0.014m, -0.009m, 0.005m, -0.005m,
            0.011m, -0.007m, 0.009m, -0.004m, 0.013m, -0.011m,
        };
        decimal[] r1Mut = (decimal[])r1Full.Clone();
        decimal[] r2Mut = (decimal[])r2Full.Clone();
        for (int i = 12; i < r1Mut.Length; i++)
        {
            r1Mut[i] = -0.25m;
            r2Mut[i] = 0.25m;
        }

        decimal c1 = EvalScalar("stat_dcc_corr(arr_slice(a, 0, 12), arr_slice(b, 0, 12))", new() { ["a"] = r1Full, ["b"] = r2Full });
        decimal c2 = EvalScalar("stat_dcc_corr(arr_slice(a, 0, 12), arr_slice(b, 0, 12))", new() { ["a"] = r1Mut, ["b"] = r2Mut });

        Assert.Equal(c1, c2);
    }

    [Fact]
    public void Causality_06_CalcGradNd_PointwiseAtBarT_PrefixInvariant()
    {
        decimal[] baseS = { 1m, 2m, 3m, 4m, 5m, 6m };
        decimal[] mutS = { 1m, 2m, 3m, 4m, 999m, -888m };

        IReadOnlyList<decimal> g1 = EvalArray("calc_grad_nd(x^2 + arr_get(s, 3)*y^2, [x, y], [arr_get(s, 1), arr_get(s, 2)])", new() { ["s"] = baseS });
        IReadOnlyList<decimal> g2 = EvalArray("calc_grad_nd(x^2 + arr_get(s, 3)*y^2, [x, y], [arr_get(s, 1), arr_get(s, 2)])", new() { ["s"] = mutS });

        Assert.Equal(g1, g2);
    }

    [Fact]
    public void Causality_07_CalcHessianNd_PointwiseAtBarT_PrefixInvariant()
    {
        decimal[] baseS = { 1m, 2m, 3m, 4m, 5m, 6m };
        decimal[] mutS = { 1m, 2m, 3m, 4m, 999m, -888m };

        IReadOnlyList<decimal> h1 = EvalArray("calc_hessian_nd(x^2 + arr_get(s, 2)*x*y + y^2, [x, y], [arr_get(s, 1), arr_get(s, 3)])", new() { ["s"] = baseS });
        IReadOnlyList<decimal> h2 = EvalArray("calc_hessian_nd(x^2 + arr_get(s, 2)*x*y + y^2, [x, y], [arr_get(s, 1), arr_get(s, 3)])", new() { ["s"] = mutS });

        Assert.Equal(h1, h2);
    }

    [Fact]
    public void Causality_08_StatCopulaTCdf_PointwiseAtBarT_PrefixInvariant()
    {
        decimal[] baseU = { 0.2m, 0.4m, 0.6m, 0.8m, 0.9m };
        decimal[] mutU = { 0.2m, 0.4m, 0.6m, 0.05m, 0.99m };

        decimal c1 = EvalScalar("stat_copula_t_cdf(arr_get(u, 2), arr_get(u, 1), 0.5, 4)", new() { ["u"] = baseU });
        decimal c2 = EvalScalar("stat_copula_t_cdf(arr_get(u, 2), arr_get(u, 1), 0.5, 4)", new() { ["u"] = mutU });

        Assert.Equal(c1, c2);
    }

    [Fact]
    public void Causality_09_StatCopulaClaytonCdf_PointwiseAtBarT_PrefixInvariant()
    {
        decimal[] baseU = { 0.2m, 0.4m, 0.6m, 0.8m, 0.9m };
        decimal[] mutU = { 0.2m, 0.4m, 0.6m, 0.05m, 0.99m };

        decimal c1 = EvalScalar("stat_copula_clayton_cdf(arr_get(u, 2), arr_get(u, 1), 2.5)", new() { ["u"] = baseU });
        decimal c2 = EvalScalar("stat_copula_clayton_cdf(arr_get(u, 2), arr_get(u, 1), 2.5)", new() { ["u"] = mutU });

        Assert.Equal(c1, c2);
    }

    [Fact]
    public void Causality_10_DmExtGcd_PointwiseAtBarT_PrefixInvariant()
    {
        decimal[] baseA = { 240m, 46m, 18m, 99m, 123m };
        decimal[] mutA = { 240m, 46m, 18m, 777m, 888m };

        IReadOnlyList<decimal> r1 = EvalArray("dm_ext_gcd(arr_get(a, 0), arr_get(a, 1))", new() { ["a"] = baseA });
        IReadOnlyList<decimal> r2 = EvalArray("dm_ext_gcd(arr_get(a, 0), arr_get(a, 1))", new() { ["a"] = mutA });

        Assert.Equal(r1, r2);
    }

    [Fact]
    public void Causality_11_DmCrt_PointwiseAtBarT_PrefixInvariant()
    {
        decimal[] baseRems = { 2m, 3m, 2m, 4m, 5m };
        decimal[] mutRems = { 2m, 3m, 2m, 99m, 100m };

        IReadOnlyList<decimal> r1 = EvalArray("dm_crt(arr_slice(r, 0, 3), [3, 5, 7])", new() { ["r"] = baseRems });
        IReadOnlyList<decimal> r2 = EvalArray("dm_crt(arr_slice(r, 0, 3), [3, 5, 7])", new() { ["r"] = mutRems });

        Assert.Equal(r1, r2);
    }

    private static IReadOnlyList<decimal> EvalArray(string expr, Dictionary<string, IReadOnlyList<decimal>> arrays)
    {
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> res = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            arrays,
            new[] { new ExpressionCalculator.CalculatorBatchItem("r", expr) },
            CalculatorLimits.Default);
        Assert.True(res[0].IsOk, $"{expr} failed: {res[0].Error?.Message}");
        Assert.True(res[0].IsArray, $"{expr} expected array result");
        return res[0].ArrayValues!;
    }

    private static decimal EvalScalar(string expr, Dictionary<string, IReadOnlyList<decimal>> arrays)
    {
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> res = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(StringComparer.Ordinal),
            arrays,
            new[] { new ExpressionCalculator.CalculatorBatchItem("r", expr) },
            CalculatorLimits.Default);
        Assert.True(res[0].IsOk, $"{expr} failed: {res[0].Error?.Message}");
        Assert.False(res[0].IsArray, $"{expr} expected scalar result");
        return res[0].ScalarValue;
    }
}
