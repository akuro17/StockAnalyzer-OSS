using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public class DslDualPathExpansionTests
{
    private static ResolvedPerformanceResources CreateDslBudget(
        bool expandedDslEnabled,
        int dslMaxArrayLength = 2_000,
        int dslMaxArenaElements = 64_000,
        int dslMaxOps = 200_000,
        int dslMaxDepth = 64)
    {
        return new ResolvedPerformanceResources(
            ActiveProfileId: expandedDslEnabled ? "custom:expanded-dsl" : "builtin:standard",
            ActiveProfileName: expandedDslEnabled ? "Expanded DSL" : "Standard",
            EffectiveParallelism: new ResourceValueWithSource<int>(4, EffectiveResourceSource.PerformanceProfile),
            MaxWorkingMemoryBudgetBytes: new ResourceValueWithSource<long>(1024L * 1024L * 1024L, EffectiveResourceSource.PerformanceProfile),
            MaxGpuResourceSizeBytes: new ResourceValueWithSource<long>(256L * 1024L * 1024L, EffectiveResourceSource.PerformanceProfile),
            ExpandedDslEnabled: new ResourceValueWithSource<bool>(expandedDslEnabled, EffectiveResourceSource.PerformanceProfile),
            DslMaxExecutionOps: new ResourceValueWithSource<int>(dslMaxOps, EffectiveResourceSource.PerformanceProfile),
            DslMaxNestingDepth: new ResourceValueWithSource<int>(dslMaxDepth, EffectiveResourceSource.PerformanceProfile),
            DslMaxArenaElements: new ResourceValueWithSource<int>(dslMaxArenaElements, EffectiveResourceSource.PerformanceProfile),
            DslMaxArrayLength: new ResourceValueWithSource<int>(dslMaxArrayLength, EffectiveResourceSource.PerformanceProfile),
            HeavyIndicatorSoftWarningPeriod: new ResourceValueWithSource<int>(2_000, EffectiveResourceSource.PerformanceProfile),
            MaxIndicatorPeriod: new ResourceValueWithSource<int>(10_000, EffectiveResourceSource.PerformanceProfile),
            AsyncOffloadThresholdElements: new ResourceValueWithSource<int>(1_024, EffectiveResourceSource.PerformanceProfile));
    }

    [Fact]
    public void StandardContract_PreservesStrict512CeilingAndDefaultContracts()
    {
        var defaults = CalculatorLimits.Default;
        Assert.Equal(DslExpansionMode.StandardContract, defaults.ExpansionMode);
        Assert.Equal(DslArrayArena.MaxArrayLength, defaults.MaxArrayLength);
        Assert.Equal(512, DslArrayArena.MaxArrayLength);

        var arena = new DslArrayArena(DslArrayArena.DefaultMaxArenaElements);
        Assert.Equal(DslExpansionMode.StandardContract, arena.ExpansionMode);
        Assert.Equal(512, arena.EffectiveMaxArrayLength);
        Assert.True(arena.TryAllocate(512, out _, out _));
        Assert.False(arena.TryAllocate(513, out _, out _));
        arena.Dispose();

        // Even when resources pass larger array limits, StandardContract stays locked if ExpandedDslEnabled == false.
        var lockedLimits = CalculatorLimits.CreateFromResources(CreateDslBudget(expandedDslEnabled: false, dslMaxArrayLength: 4_000, dslMaxArenaElements: 64_000));
        lockedLimits.Validate();
        Assert.Equal(DslExpansionMode.StandardContract, lockedLimits.ExpansionMode);
        Assert.Equal(512, lockedLimits.MaxArrayLength);
        Assert.Equal(32_768, lockedLimits.MaxArenaElements);

        var oversizedArray = new Dictionary<string, IReadOnlyList<decimal>>
        {
            ["big"] = new decimal[513]
        };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(),
                oversizedArray,
                new[] { new ExpressionCalculator.CalculatorBatchItem("r", "sum(big)") },
                lockedLimits));
    }

    [Fact]
    public void ProfileExpanded_SupportsArraysAbove512AcrossSequencesSortRankFilterMapAndIndicatorBridge()
    {
        var expandedLimits = CalculatorLimits.CreateFromResources(
            CreateDslBudget(expandedDslEnabled: true, dslMaxArrayLength: 2_000, dslMaxArenaElements: 64_000, dslMaxOps: 500_000));
        expandedLimits.Validate();
        Assert.Equal(DslExpansionMode.ProfileExpanded, expandedLimits.ExpansionMode);
        Assert.Equal(2_000, expandedLimits.MaxArrayLength);
        Assert.Equal(64_000, expandedLimits.MaxArenaElements);

        var series = new decimal[1_200];
        for (int i = 0; i < series.Length; i++)
        {
            series[i] = 100m + (i % 17);
        }

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("generated", "arange(0, 1200)"),
            new ExpressionCalculator.CalculatorBatchItem("zeros", "arr_zeros(1100)"),
            new ExpressionCalculator.CalculatorBatchItem("lin", "linspace(0, 100, 1000)"),
            new ExpressionCalculator.CalculatorBatchItem("joined", "arr_concat(arr_zeros(600), arr_ones(600))"),
            new ExpressionCalculator.CalculatorBatchItem("ranked", "arr_rank(series)"),
            new ExpressionCalculator.CalculatorBatchItem("uniq", "arr_unique(series)"),
            new ExpressionCalculator.CalculatorBatchItem("mapped", "arr_map(x * 2, x, series)"),
            new ExpressionCalculator.CalculatorBatchItem("filtered", "arr_filter(x >= 108, x, series)"),
            new ExpressionCalculator.CalculatorBatchItem("total", "sum(mapped)"),
            new ExpressionCalculator.CalculatorBatchItem("sma", "ind_sma(series, 20)")
        };

        var results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["series"] = series },
            items,
            expandedLimits);

        Assert.All(results, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        Assert.Equal(1_200, results[0].ArrayValues!.Count);
        Assert.Equal(1_100, results[1].ArrayValues!.Count);
        Assert.Equal(1_000, results[2].ArrayValues!.Count);
        Assert.Equal(1_200, results[3].ArrayValues!.Count);
        Assert.Equal(1_200, results[4].ArrayValues!.Count);
        Assert.Equal(17, results[5].ArrayValues!.Count);
        Assert.Equal(1_200, results[6].ArrayValues!.Count);
        Assert.True(results[7].ArrayValues!.Count > 512);
        Assert.Equal(1_200, results[9].ArrayValues!.Count);
    }

    [Fact]
    public void ProfileExpanded_LegacyFixed512KernelFailsSafelyWithoutStackOverflowAndHonorsCancellation()
    {
        var expandedLimits = CalculatorLimits.CreateFromResources(
            CreateDslBudget(expandedDslEnabled: true, dslMaxArrayLength: 2_000, dslMaxArenaElements: 64_000, dslMaxOps: 500_000));

        var series = new decimal[1_200];
        for (int i = 0; i < series.Length; i++)
        {
            series[i] = 50m + i * 0.1m;
        }

        // Fixed-512 diagnostic kernel (acf uses stackalloc assuming <= 512) must fail with DimensionMismatch cleanly.
        var results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["series"] = series },
            new[] { new ExpressionCalculator.CalculatorBatchItem("acf_over", "acf(series, 5)") },
            expandedLimits);

        Assert.Single(results);
        Assert.False(results[0].IsOk);
        Assert.Equal(CalculatorErrorCode.DimensionMismatch, results[0].Error!.Code);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(),
                new Dictionary<string, IReadOnlyList<decimal>> { ["series"] = series },
                new[] { new ExpressionCalculator.CalculatorBatchItem("sum_cancelled", "sum(series)") },
                expandedLimits,
                cts.Token));
    }

    [Fact]
    public void CreateFromResourcesDoesNotInflateArenaOrExceedNestingCap()
    {
        var snapshot = new HardwareCapabilitySnapshot(8, 32L * 1024L * 1024L * 1024L, Is64BitProcess: true);
        var bounds = DynamicResourceBoundsCalculator.CreateBounds(snapshot);
        var budget = CreateDslBudget(
            expandedDslEnabled: true,
            dslMaxArrayLength: 60_000,
            dslMaxArenaElements: 40_000,
            dslMaxOps: 200_000,
            dslMaxDepth: 512);

        var limits = CalculatorLimits.CreateFromResources(budget);
        limits.Validate();

        Assert.Equal(40_000, limits.MaxArenaElements);
        Assert.Equal(40_000, limits.MaxArrayLength);
        Assert.Equal(DynamicResourceBoundsCalculator.MaxDslNestingDepthHardLimit, limits.MaxNestingDepth);
        Assert.Equal(DynamicResourceBoundsCalculator.MaxDslNestingDepthHardLimit, bounds.DslMaxNestingDepthBand.HardMax);

        // Deeply nested expression past MaxNestingDepth fails cleanly instead of overflowing the stack
        string expr = "1";
        for (int i = 0; i < DynamicResourceBoundsCalculator.MaxDslNestingDepthHardLimit + 10; i++)
        {
            expr = $"({expr}+1)";
        }

        var results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(),
            new[] { new ExpressionCalculator.CalculatorBatchItem("deep", expr) },
            limits);
        Assert.Single(results);
        Assert.False(results[0].IsOk);
    }
}
