using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("LargeBufferPoolSerial")]
public sealed class DslScalableT2Tests
{
    private static CalculatorLimits CreateExpandedLimits(
        int maxArrayLength = 300_000,
        int maxArenaElements = 1_200_000,
        int maxOps = 10_000_000,
        int maxDepth = 64)
    {
        var resources = new ResolvedPerformanceResources(
            ActiveProfileId: "custom:t2-expanded",
            ActiveProfileName: "T2 Expanded",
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

    [Fact]
    public void IvSurface30x20_Interp2dBilinearAndBicubic_SucceedUnderProfileExpanded()
    {
        // 30 strikes x 20 tenors = 600 grid points (> StandardContract 512 ceiling).
        const int nx = 30;
        const int ny = 20;
        var xs = new decimal[nx];
        var ys = new decimal[ny];
        var z = new decimal[nx * ny];
        for (int i = 0; i < nx; i++)
        {
            xs[i] = 80m + (i * 2m);
        }

        for (int j = 0; j < ny; j++)
        {
            ys[j] = 0.1m + (j * 0.1m);
        }

        for (int j = 0; j < ny; j++)
        {
            for (int i = 0; i < nx; i++)
            {
                z[j * nx + i] = 0.20m + ((xs[i] - 100m) * 0.001m) + (ys[j] * 0.02m);
            }
        }

        // StandardContract rejects > 512 elements.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(),
                new Dictionary<string, IReadOnlyList<decimal>> { ["xs"] = xs, ["ys"] = ys, ["Z"] = z },
                new[] { new ExpressionCalculator.CalculatorBatchItem("iv", "interp2d_bilinear(xs, ys, Z, 105, 0.55)") },
                CalculatorLimits.Default));

        CalculatorLimits expanded = CreateExpandedLimits(maxArrayLength: 4_096, maxArenaElements: 32_768, maxOps: 500_000);
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["xs"] = xs, ["ys"] = ys, ["Z"] = z },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("bilinear", "interp2d_bilinear(xs, ys, Z, 105, 0.55)"),
                new ExpressionCalculator.CalculatorBatchItem("bicubic", "interp2d_bicubic(xs, ys, Z, 105, 0.55)"),
                new ExpressionCalculator.CalculatorBatchItem("cell", "mat_get(Z, 20, 30, 5, 10)"),
                new ExpressionCalculator.CalculatorBatchItem("trans", "mat_transpose_rect(Z, 20, 30)"),
            },
            expanded);

        Assert.All(results, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        decimal expected = 0.20m + ((105m - 100m) * 0.001m) + (0.55m * 0.02m);
        Assert.InRange(Math.Abs(results[0].ScalarValue - expected), 0m, 1e-10m);
        Assert.InRange(Math.Abs(results[1].ScalarValue - expected), 0m, 1e-10m);
        Assert.Equal(z[5 * nx + 10], results[2].ScalarValue);
        Assert.Equal(nx * ny, results[3].ArrayValues!.Count);
        Assert.Equal(z[5 * nx + 10], results[3].ArrayValues![10 * ny + 5]);
    }

    [Fact]
    public void Large1DArraysAndMatrixDataPipeline_Above512AndLohPoolThreshold_ZeroActivePoolLeases()
    {
        CalculatorLimits expanded = CreateExpandedLimits(maxArrayLength: 262_144, maxArenaElements: 1_500_000, maxOps: 10_000_000);

        const int n = 80_000; // > LargeBufferPool.LargeBufferThresholdElements (65,536)
        var x = new decimal[n];
        var y = new decimal[n];
        var w = new decimal[n];
        for (int i = 0; i < n; i++)
        {
            x[i] = 1m + (i * 0.01m);
            y[i] = 2m + (i * 0.02m) + ((i % 7) * 0.001m);
            w[i] = 1m;
        }

        // Rectangular 500x500 matrix (250,000 cells) verified through MatrixData ops.
        var results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["x"] = x, ["y"] = y, ["w"] = w },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("shifted", "arr_shift(x, 1024, -1)"),
                new ExpressionCalculator.CalculatorBatchItem("vnorm", "vec_norm(w)"),
                new ExpressionCalculator.CalculatorBatchItem("vdot", "vec_dot(w, w)"),
                new ExpressionCalculator.CalculatorBatchItem("vunit", "vec_normalize(w)"),
                new ExpressionCalculator.CalculatorBatchItem("spline", "interp_cubic_spline(x, y, 100.125)"),
                new ExpressionCalculator.CalculatorBatchItem("spearman", "corr_spearman(x, y)"),
                new ExpressionCalculator.CalculatorBatchItem("mad_v", "mad_scaled(y)"),
                new ExpressionCalculator.CalculatorBatchItem("fft_v", "fft_re(arange(0, 1024))"),
                new ExpressionCalculator.CalculatorBatchItem("ols_b", "ols_fit(x, y)"),
                new ExpressionCalculator.CalculatorBatchItem("big_mat", "mat_scale(arange(0, 250000), 500, 500, 2)"),
                new ExpressionCalculator.CalculatorBatchItem("diag", "mat_diag_extract(big_mat, 500)"),
                new ExpressionCalculator.CalculatorBatchItem("row0", "mat_row(big_mat, 500, 500, 1)"),
            },
            expanded);

        Assert.All(results, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        Assert.Equal(n, results[0].ArrayValues!.Count);
        Assert.Equal(-1m, results[0].ArrayValues![1023]);
        Assert.Equal(x[0], results[0].ArrayValues![1024]);
        Assert.InRange(Math.Abs((double)results[1].ScalarValue - Math.Sqrt(n)), 0.0, 1e-6);
        Assert.Equal((decimal)n, results[2].ScalarValue);
        Assert.Equal(n, results[3].ArrayValues!.Count);
        Assert.Equal(1024, results[7].ArrayValues!.Count);
        Assert.Equal(250_000, results[9].ArrayValues!.Count);
        Assert.Equal(500, results[10].ArrayValues!.Count);
        Assert.Equal(2m * (501m), results[10].ArrayValues![1]); // element (1,1) = 501 * 2
        Assert.Equal(500, results[11].ArrayValues!.Count);
        Assert.Equal(1000m, results[11].ArrayValues![0]); // element (1,0) = 500 * 2

        Assert.Equal(0L, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);
        Assert.Equal(0L, LargeBufferPool<decimal>.GetSnapshot().ActiveLargeLeases);
        Assert.Equal(0L, LargeBufferPool<int>.GetSnapshot().ActiveLargeLeases);
    }

    [Fact]
    public void QuadraticKernels_EnforcePreAllocationBudgetWithoutIntegerOverflow()
    {
        // Tight ops budget: O(N^2 / 32) for N = 2000 -> ~125,000 units > 10,000.
        CalculatorLimits tightOpsLimits = CreateExpandedLimits(maxArrayLength: 10_000, maxArenaElements: 40_000, maxOps: 10_000);
        var a = new decimal[2_000];
        var b = new decimal[2_000];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = i + 1m;
            b[i] = (2_000 - i) * 0.5m;
        }

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> rejected = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["a"] = a, ["b"] = b },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("conv", "convolve(a, b)"),
                new ExpressionCalculator.CalculatorBatchItem("kendall", "corr_kendall(a, b)"),
                new ExpressionCalculator.CalculatorBatchItem("dft", "dft_mag(a)"),
            },
            tightOpsLimits);

        Assert.All(rejected, r =>
        {
            Assert.False(r.IsOk);
            Assert.Equal(CalculatorErrorCode.BudgetExceeded, r.Error!.Code);
        });

        // Sufficient budget allows quadratic kernels cleanly.
        CalculatorLimits roomyLimits = CreateExpandedLimits(maxArrayLength: 10_000, maxArenaElements: 40_000, maxOps: 1_000_000);
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> ok = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["a"] = a, ["b"] = b },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("conv", "convolve(a, b)"),
                new ExpressionCalculator.CalculatorBatchItem("kendall", "corr_kendall(a, b)"),
                new ExpressionCalculator.CalculatorBatchItem("dft", "dft_mag(a)"),
            },
            roomyLimits);

        Assert.All(ok, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        Assert.Equal(3_999, ok[0].ArrayValues!.Count);
        Assert.Equal(-1m, ok[1].ScalarValue);
        Assert.Equal(1_001, ok[2].ArrayValues!.Count);
    }

    [Fact]
    public void StandardContract_PreservesExact512BoundsAndZeroRegressionAcrossT2Functions()
    {
        var arr512 = new decimal[512];
        var arr512b = new decimal[512];
        for (int i = 0; i < 512; i++)
        {
            arr512[i] = i + 1m;
            arr512b[i] = (i * 2m) + 3m;
        }

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> ok = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["a"] = arr512, ["b"] = arr512b },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("sh", "arr_shift(a, 512, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("madd", "mat_add(a, b, 16, 32)"),
                new ExpressionCalculator.CalculatorBatchItem("sp", "interp_cubic_spline(a, b, 256.5)"),
                new ExpressionCalculator.CalculatorBatchItem("mwu", "mann_whitney_u(arange(0, 200), arange(100, 300))"),
                new ExpressionCalculator.CalculatorBatchItem("kahan", "diag_kahan_sum(a)"),
            },
            CalculatorLimits.Default);

        Assert.All(ok, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        Assert.Equal(0m, ok[0].ArrayValues![511]);
        Assert.Equal(512, ok[1].ArrayValues!.Count);
        Assert.Equal((256.5m * 2m) + 1m, ok[2].ScalarValue);
    }
}
