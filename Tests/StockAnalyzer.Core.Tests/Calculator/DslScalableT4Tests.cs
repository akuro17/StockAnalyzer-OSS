using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("LargeBufferPoolSerial")]
public sealed class DslScalableT4Tests
{
    private readonly struct QuadraticScalar : IScalarFunction
    {
        public bool TryEvaluate(double x, ref DslExecutionBudget budget, out double y)
        {
            y = x * x;
            return true;
        }
    }

    private static CalculatorLimits CreateExpandedLimits(
        int maxArrayLength = 524_288,
        int maxArenaElements = 4_194_304,
        int maxOps = 10_000_000,
        int maxDepth = 64)
    {
        var resources = new ResolvedPerformanceResources(
            ActiveProfileId: "custom:t4-expanded",
            ActiveProfileName: "T4 Expanded",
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
    public void MonteCarloScalesAbove2048InProfileExpandedAndPreservesStandardContract()
    {
        var expanded = CreateExpandedLimits();

        var expandedRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(),
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("mc1d_sobol", "mc_integrate(x^2, x, 0, 1, 65536, 42, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("mc1d_se", "mc_integrate_se(x^2, x, 0, 1, 32768, 42, 1)"),
                new ExpressionCalculator.CalculatorBatchItem("mcnd_halton", "mc_integrate_nd(x * y, [x, y], [0, 0], [1, 1], 65536, 7, 2)"),
                new ExpressionCalculator.CalculatorBatchItem("mcnd_se", "mc_integrate_nd_se(x + y, [x, y], [0, 0], [1, 1], 32768, 7, 1)"),
                new ExpressionCalculator.CalculatorBatchItem("mc_over_max", "mc_integrate(x, x, 0, 1, 1048577, 1, 0)"),
            },
            expanded);

        Assert.True(expandedRes[0].IsOk, expandedRes[0].Error?.Message);
        Assert.InRange(expandedRes[0].ScalarValue, 0.330m, 0.336m);

        Assert.True(expandedRes[1].IsOk, expandedRes[1].Error?.Message);
        Assert.True(expandedRes[1].ScalarValue > 0m && expandedRes[1].ScalarValue < 0.01m);

        Assert.True(expandedRes[2].IsOk, expandedRes[2].Error?.Message);
        Assert.InRange(expandedRes[2].ScalarValue, 0.245m, 0.255m);

        Assert.True(expandedRes[3].IsOk, expandedRes[3].Error?.Message);
        Assert.True(expandedRes[3].ScalarValue >= 0m && expandedRes[3].ScalarValue < 0.02m);

        Assert.False(expandedRes[4].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, expandedRes[4].Error!.Code);

        // Verify direct MathUtils execution at exact ExpandedMaxSamples (1_048_576).
        var fullBudget = DslExecutionBudget.Create(2_000_000, 64);
        MathResult<McIntegrateResult> fullRes = DslMonteCarloMath.McIntegrate(
            default(QuadraticScalar),
            0.0,
            1.0,
            DslMonteCarloMath.ExpandedMaxSamples,
            123UL,
            MonteCarloMode.QuasiSobol,
            ref fullBudget,
            requireStandardError: false,
            maxSamples: DslMonteCarloMath.ExpandedMaxSamples);
        Assert.True(fullRes.IsOk);
        Assert.InRange(fullRes.Value.Value, 0.333, 0.334);

        // StandardContract strictly caps samples at 2,048.
        var stdRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(),
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("std_ok", "mc_integrate(x, x, 0, 1, 2048, 42, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("std_over", "mc_integrate(x, x, 0, 1, 2049, 42, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("std_nd_over", "mc_integrate_nd(x + y, [x, y], [0, 0], [1, 1], 2049, 7, 0)"),
            },
            CalculatorLimits.Default);

        Assert.True(stdRes[0].IsOk, stdRes[0].Error?.Message);
        Assert.False(stdRes[1].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, stdRes[1].Error!.Code);
        Assert.False(stdRes[2].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, stdRes[2].Error!.Code);
    }

    [Fact]
    public void MonteCarloRespectsCancellationToken()
    {
        var expanded = CreateExpandedLimits();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(),
                new Dictionary<string, IReadOnlyList<decimal>>(),
                new[] { new ExpressionCalculator.CalculatorBatchItem("mc_cancel", "mc_integrate(x, x, 0, 1, 65536, 1, 0)") },
                expanded,
                cts.Token));
    }

    [Fact]
    public void OptimizersSupportOptionalMaxIterWithDualModeBounds()
    {
        var expanded = CreateExpandedLimits();

        // Coupled Rosenbrock requires more than 5 iterations, succeeds with maxIter = 1500 under ProfileExpanded.
        var expandedRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(),
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("nm_low_iter", "opt_nelder_mead((1 - x)^2 + 100*(y - x^2)^2, [x, y], [-1.2, 1.0], 1e-6, 5)"),
                new ExpressionCalculator.CalculatorBatchItem("nm_high_iter", "opt_nelder_mead((1 - x)^2 + 100*(y - x^2)^2, [x, y], [-1.2, 1.0], 1e-6, 1500)"),
                new ExpressionCalculator.CalculatorBatchItem("bfgs_high_iter", "opt_bfgs((1 - x)^2 + 100*(y - x^2)^2, [x, y], [-1.2, 1.0], 1e-6, 1500)"),
                new ExpressionCalculator.CalculatorBatchItem("lbfgsb_high_iter", "opt_lbfgsb((1 - x)^2 + 100*(y - x^2)^2, [x, y], [-1.2, 1.0], [-5, -5], [5, 5], 1e-6, 2000)"),
                new ExpressionCalculator.CalculatorBatchItem("nm_over_cap", "opt_nelder_mead(x^2 + y^2, [x, y], [1, 1], 1e-6, 2001)"),
                new ExpressionCalculator.CalculatorBatchItem("lbfgsb_zero_iter", "opt_lbfgsb(x^2 + y^2, [x, y], [1, 1], [-5, -5], [5, 5], 1e-6, 0)"),
            },
            expanded);

        Assert.False(expandedRes[0].IsOk);
        Assert.Equal(CalculatorErrorCode.ConvergenceFailure, expandedRes[0].Error!.Code);

        Assert.True(expandedRes[1].IsOk, expandedRes[1].Error?.Message);
        Assert.InRange(expandedRes[1].ArrayValues![0], 0.99m, 1.01m);
        Assert.InRange(expandedRes[1].ArrayValues![1], 0.99m, 1.01m);

        Assert.True(expandedRes[2].IsOk, expandedRes[2].Error?.Message);
        Assert.InRange(expandedRes[2].ArrayValues![0], 0.99m, 1.01m);
        Assert.InRange(expandedRes[2].ArrayValues![1], 0.99m, 1.01m);

        Assert.True(expandedRes[3].IsOk, expandedRes[3].Error?.Message);
        Assert.InRange(expandedRes[3].ArrayValues![0], 0.99m, 1.01m);
        Assert.InRange(expandedRes[3].ArrayValues![1], 0.99m, 1.01m);

        Assert.False(expandedRes[4].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, expandedRes[4].Error!.Code);

        Assert.False(expandedRes[5].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, expandedRes[5].Error!.Code);

        // StandardContract allows up to 500 iterations and rejects 501.
        var stdRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(),
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("std_default", "opt_bfgs((x - 1)^2 + (y - 2)^2, [x, y], [0, 0])"),
                new ExpressionCalculator.CalculatorBatchItem("std_500", "opt_lbfgsb((x - 1)^2 + (y - 2)^2, [x, y], [0, 0], [-5, -5], [5, 5], 1e-6, 500)"),
                new ExpressionCalculator.CalculatorBatchItem("std_nm_501", "opt_nelder_mead(x^2 + y^2, [x, y], [1, 1], 1e-6, 501)"),
                new ExpressionCalculator.CalculatorBatchItem("std_bfgs_501", "opt_bfgs(x^2 + y^2, [x, y], [1, 1], 1e-6, 501)"),
                new ExpressionCalculator.CalculatorBatchItem("std_lbfgsb_501", "opt_lbfgsb(x^2 + y^2, [x, y], [1, 1], [-5, -5], [5, 5], 1e-6, 501)"),
            },
            CalculatorLimits.Default);

        Assert.True(stdRes[0].IsOk, stdRes[0].Error?.Message);
        Assert.True(stdRes[1].IsOk, stdRes[1].Error?.Message);
        Assert.False(stdRes[2].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, stdRes[2].Error!.Code);
        Assert.False(stdRes[3].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, stdRes[3].Error!.Code);
        Assert.False(stdRes[4].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, stdRes[4].Error!.Code);

        // Tight budget rejects cleanly, CancellationToken aborts cleanly.
        var tinyBudgetLimits = CreateExpandedLimits(maxOps: 5);
        var budgetRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(),
            new[] { new ExpressionCalculator.CalculatorBatchItem("nm_budget", "opt_nelder_mead((1 - x)^2 + 100*(y - x^2)^2, [x, y], [-1.2, 1.0], 1e-6, 1500)") },
            tinyBudgetLimits);
        Assert.False(budgetRes[0].IsOk);
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, budgetRes[0].Error!.Code);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(),
                new Dictionary<string, IReadOnlyList<decimal>>(),
                new[] { new ExpressionCalculator.CalculatorBatchItem("bfgs_cancel", "opt_bfgs((1 - x)^2 + 100*(y - x^2)^2, [x, y], [-1.2, 1.0], 1e-6, 1500)") },
                expanded,
                cts.Token));
    }

    [Fact]
    public void BinomialOptionPricingScalesViaLargeBufferPoolWithBudgetAndCancellation()
    {
        var expanded = CreateExpandedLimits();
        LargeBufferPoolSnapshot before = LargeBufferPool<double>.GetSnapshot();

        var expandedRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(),
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("bs_ref", "bs_price(100, 100, 1, 0.05, 0.2, 1, 0.02)"),
                new ExpressionCalculator.CalculatorBatchItem("crr_2048", "binomial_option_price(100, 100, 1, 0.05, 0.2, 1, 0, 2048)"),
                new ExpressionCalculator.CalculatorBatchItem("crr_div_2048", "binomial_option_price_div(100, 100, 1, 0.05, 0.02, 0.2, 2048, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("crr_over_max", "binomial_option_price(100, 100, 1, 0.05, 0.2, 1, 0, 16385)"),
            },
            expanded);

        LargeBufferPoolSnapshot after = LargeBufferPool<double>.GetSnapshot();
        Assert.Equal(0, after.ActiveLargeLeases);
        Assert.True(after.SharedRents > before.SharedRents);
        Assert.Equal(after.SharedRents - before.SharedRents, after.SharedReturns - before.SharedReturns);

        Assert.True(expandedRes[0].IsOk, expandedRes[0].Error?.Message);
        Assert.True(expandedRes[1].IsOk, expandedRes[1].Error?.Message);
        Assert.True(expandedRes[2].IsOk, expandedRes[2].Error?.Message);
        Assert.InRange(Math.Abs(expandedRes[2].ScalarValue - expandedRes[0].ScalarValue), 0m, 0.01m);

        Assert.False(expandedRes[3].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, expandedRes[3].Error!.Code);

        // Tight budget on large steps rejects via workOps pre-check without renting pooled buffers.
        long rentsBeforeTight = LargeBufferPool<double>.GetSnapshot().SharedRents;
        var tightLimits = CreateExpandedLimits(maxOps: 5_000);
        var tightRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(),
            new[] { new ExpressionCalculator.CalculatorBatchItem("crr_budget", "binomial_option_price(100, 100, 1, 0.05, 0.2, 1, 0, 4096)") },
            tightLimits);
        Assert.False(tightRes[0].IsOk);
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, tightRes[0].Error!.Code);
        Assert.Equal(rentsBeforeTight, LargeBufferPool<double>.GetSnapshot().SharedRents);
        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);

        // CancellationToken throws cleanly and leaves no active leases.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(),
                new Dictionary<string, IReadOnlyList<decimal>>(),
                new[] { new ExpressionCalculator.CalculatorBatchItem("crr_cancel", "binomial_option_price(100, 100, 1, 0.05, 0.2, 1, 0, 1024)") },
                expanded,
                cts.Token));
        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);

        // StandardContract preserves 256 limit.
        var stdRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(),
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("std_256", "binomial_option_price(100, 100, 1, 0.05, 0.2, 1, 0, 256)"),
                new ExpressionCalculator.CalculatorBatchItem("std_257", "binomial_option_price(100, 100, 1, 0.05, 0.2, 1, 0, 257)"),
                new ExpressionCalculator.CalculatorBatchItem("std_div_257", "binomial_option_price_div(100, 100, 1, 0.05, 0.02, 0.2, 257, 0)"),
            },
            CalculatorLimits.Default);

        Assert.True(stdRes[0].IsOk, stdRes[0].Error?.Message);
        Assert.False(stdRes[1].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, stdRes[1].Error!.Code);
        Assert.False(stdRes[2].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, stdRes[2].Error!.Code);
        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);
    }

    [Fact]
    public void Pde1DScalesGridAndStepsWithPooledBuffersAndPreservesStandardContract()
    {
        var expanded = CreateExpandedLimits();
        var uConst = new decimal[512];
        Array.Fill(uConst, 10m);

        var uLarge = new decimal[10_000];
        Array.Fill(uLarge, 10m);

        var uSmallOver = new decimal[129];
        Array.Fill(uSmallOver, 10m);

        LargeBufferPoolSnapshot before = LargeBufferPool<double>.GetSnapshot();
        var expandedRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>
            {
                ["u512"] = uConst,
                ["u10000"] = uLarge,
            },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("cn_512_600", "fd_pde_1d(u512, 0.01, 0.05, 0.001, 600, 2, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("ftcs_512_600", "fd_pde_1d(u512, 0.01, 0.1, 0.01, 600, 0, 1)"),
                new ExpressionCalculator.CalculatorBatchItem("btcs_512_600", "fd_pde_1d(u512, 0.01, 0.05, 0.001, 600, 1, 2)"),
                new ExpressionCalculator.CalculatorBatchItem("cn_10000_20", "fd_pde_1d(u10000, 0.01, 0.05, 0.001, 20, 2, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("pde_over_steps", "fd_pde_1d(u512, 0.01, 0.05, 0.001, 10001, 2, 0)"),
            },
            expanded);

        LargeBufferPoolSnapshot after = LargeBufferPool<double>.GetSnapshot();
        Assert.Equal(0, after.ActiveLargeLeases);
        Assert.True(after.LargeRents > before.LargeRents);

        for (int idx = 0; idx < 3; idx++)
        {
            Assert.True(expandedRes[idx].IsOk, expandedRes[idx].Error?.Message);
            Assert.Equal(512, expandedRes[idx].ArrayValues!.Count);
            Assert.InRange(expandedRes[idx].ArrayValues![256], 9.999999m, 10.000001m);
        }

        Assert.True(expandedRes[3].IsOk, expandedRes[3].Error?.Message);
        Assert.Equal(10_000, expandedRes[3].ArrayValues!.Count);

        Assert.False(expandedRes[4].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, expandedRes[4].Error!.Code);

        // Tight budget rejects cleanly without leaking leases.
        var tightLimits = CreateExpandedLimits(maxOps: 500);
        var tightRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["u512"] = uConst },
            new[] { new ExpressionCalculator.CalculatorBatchItem("pde_budget", "fd_pde_1d(u512, 0.01, 0.05, 0.001, 1000, 2, 0)") },
            tightLimits);
        Assert.False(tightRes[0].IsOk);
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, tightRes[0].Error!.Code);
        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);

        // CancellationToken throws cleanly and returns rented buffers.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(),
                new Dictionary<string, IReadOnlyList<decimal>> { ["u512"] = uConst },
                new[] { new ExpressionCalculator.CalculatorBatchItem("pde_cancel", "fd_pde_1d(u512, 0.01, 0.05, 0.001, 600, 2, 0)") },
                expanded,
                cts.Token));
        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);

        // StandardContract maintains MaxGridPoints=128 and MaxPdeSteps=500.
        var u128 = new decimal[128];
        Array.Fill(u128, 10m);
        var stdRes = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>
            {
                ["u128"] = u128,
                ["u129"] = uSmallOver,
            },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("std_ok", "fd_pde_1d(u128, 0.01, 0.05, 0.001, 500, 2, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("std_over_grid", "fd_pde_1d(u129, 0.01, 0.05, 0.001, 10, 2, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("std_over_steps", "fd_pde_1d(u128, 0.01, 0.05, 0.001, 501, 2, 0)"),
            },
            CalculatorLimits.Default);

        Assert.True(stdRes[0].IsOk, stdRes[0].Error?.Message);
        Assert.False(stdRes[1].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, stdRes[1].Error!.Code);
        Assert.False(stdRes[2].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, stdRes[2].Error!.Code);
        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);
    }
}
