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
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public DslDualPathExpansionTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(false, 511, 16, 16)]
    [InlineData(false, 512, 16, 16)]
    [InlineData(true, 1, 1, 1)]
    [InlineData(true, 250000, 250000, 500)]
    [InlineData(true, 251000, 251000, 500)]
    [InlineData(true, 251001, 251001, 501)]
    [InlineData(true, int.MaxValue, int.MaxValue, 46340)]
    public void GeneralShape_Query_UsesEffectiveBoundsAndExactIntegerBoundary(bool expanded, int length, int axis, int square)
    {
        var limits = CalculatorLimits.CreateFromResources(CreateDslBudget(expanded, length, Math.Max(4096, length)));
        var actual = limits.GetGeneralMatrixShapeLimits();
        Assert.Equal(limits.ExpansionMode, actual.ExpansionMode);
        Assert.Equal(length, actual.EffectiveMaxArrayLength);
        Assert.Equal(axis, actual.MaxAxisLength);
        Assert.Equal(square, actual.MaxSquareDimension);
        long s = actual.MaxSquareDimension;
        long lower = s * s, upper = (s + 1L) * (s + 1L);
        Assert.True(lower <= length && (s == axis || length < upper));
        Assert.Equal(square, Math.Min(axis, (int)Math.Floor(Math.Sqrt(length))));
        _output.WriteLine($"mode={actual.ExpansionMode}; L={length}; G={axis}; S={s}; lower={lower}; upper={upper}; expectedS={square}; delta={s-square}");
    }

    [Fact]
    public void GeneralShape_Query_PropagatesWholeConfigurationValidationBeforeGeometry()
    {
        var invalid = CalculatorLimits.Default with { MaxTokens = 0, MaxArrayLength = 0 };
        var original = Assert.Throws<ArgumentOutOfRangeException>(() => invalid.Validate());
        var actual = Assert.Throws<ArgumentOutOfRangeException>(() => invalid.GetGeneralMatrixShapeLimits());
        Assert.Equal(original.ParamName, actual.ParamName);
        Assert.Equal(original.ActualValue, actual.ActualValue);
        Assert.Equal(original.Message, actual.Message);
        _output.WriteLine($"validationParam={actual.ParamName}; actualValue={actual.ActualValue}; delta=0");
    }

    [Theory]
    [InlineData(false, 511, 16, 16)]
    [InlineData(false, 512, 16, 16)]
    [InlineData(true, 1, 1, 1)]
    [InlineData(true, 250000, 500, 500)]
    [InlineData(true, 251000, 1, 251000)]
    [InlineData(true, 251000, 500, 502)]
    [InlineData(true, 251001, 501, 501)]
    public void GeneralShape_TransposeRunsAtReportedBoundary(bool expanded, int length, int rows, int cols)
    {
        var limits = CalculatorLimits.CreateFromResources(CreateDslBudget(expanded, length, Math.Max(4096, 3 * length), 10_000_000));
        var input = new decimal[rows * cols];
        for (int i = 0; i < input.Length; i++) input[i] = i;
        var expr = $"mat_transpose(matrix,{rows},{cols})";
        var actual = Assert.Single(ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["matrix"] = input },
            new[] { new ExpressionCalculator.CalculatorBatchItem("t", expr) }, limits));
        Assert.True(actual.IsOk, actual.Error?.Message);
        Assert.Equal(input.Length, actual.ArrayValues!.Count);
        int mismatches = 0;
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                if (actual.ArrayValues[c * rows + r] != input[r * cols + c]) mismatches++;
        Assert.Equal(0, mismatches);
        _output.WriteLine($"expr={expr}; source=0..{input.Length - 1}; returnCount={actual.ArrayValues.Count}; first={actual.ArrayValues[0]}; last={actual.ArrayValues[^1]}; mismatches={mismatches}");
    }

    [Theory]
    [InlineData(false, 512, "mat_transpose([1],1,17)", CalculatorErrorCode.DomainError)]
    [InlineData(true, 20, "mat_transpose([1],1,21)", CalculatorErrorCode.DomainError)]
    [InlineData(true, 251000, "mat_transpose([1],501,501)", CalculatorErrorCode.DimensionMismatch)]
    [InlineData(true, 251001, "mat_transpose([1],501,501)", CalculatorErrorCode.DimensionMismatch)]
    [InlineData(true, 20, "mat_mul([1],5,5,[2],5,1)", CalculatorErrorCode.DimensionMismatch)]
    [InlineData(true, 20, "mat_mul([1],1,5,[2],5,5)", CalculatorErrorCode.DimensionMismatch)]
    [InlineData(true, 20, "mat_mul(arr_ones(5),5,1,arr_ones(5),1,5)", CalculatorErrorCode.DimensionMismatch)]
    [InlineData(true, 2000, "opt_qp(arr_ones(289),v,17,v,v)", CalculatorErrorCode.DomainError)]
    [InlineData(true, 2000, "opt_lp(v,v,[0],v,v)", CalculatorErrorCode.DimensionMismatch)]
    [InlineData(true, 2000, "opt_qp_eq(arr_ones(289),v,v,[0],v,v)", CalculatorErrorCode.DimensionMismatch)]
    public void GeneralShape_ActualFunctionsPreserveShapeAndSolverErrors(bool expanded, int length, string expr, CalculatorErrorCode expected)
    {
        var limits = CalculatorLimits.CreateFromResources(CreateDslBudget(expanded, length, Math.Max(4096, length)));
        var vars = new Dictionary<string, IReadOnlyList<decimal>> { ["v"] = new decimal[17] };
        var result = Assert.Single(ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(), vars,
            new[] { new ExpressionCalculator.CalculatorBatchItem("r", expr) }, limits));
        Assert.Equal(expected, result.Error?.Code);
        _output.WriteLine($"expr={expr}; L={length}; expected={expected}; actual={result.Error}; delta=0");
    }

    [Fact]
    public void GeneralShape_DedicatedExceptionsAndMultiplicationBudgetRemainIndependent()
    {
        var items = new[] { new ExpressionCalculator.CalculatorBatchItem("trace", "mat_trace(arange(0,484),22)"),
            new ExpressionCalculator.CalculatorBatchItem("kron", "mat_kron(arange(0,17),1,17,[2],1,1)"),
            new ExpressionCalculator.CalculatorBatchItem("multiply", "mat_mul([1,2,3,4],2,2,[5,6,7,8],2,2)") };
        var results = ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(), new Dictionary<string, IReadOnlyList<decimal>>(), items, CalculatorLimits.Default);
        Assert.All(results, r => Assert.True(r.IsOk, r.Error?.Message));
        Assert.Equal(5313m, results[0].ScalarValue); // sum diag = 23*(0+...+21)
        var kron = results[1].ArrayValues!;
        Assert.Equal(17, kron.Count);
        for (int i = 0; i < kron.Count; i++) Assert.Equal(2m * i, kron[i]);
        Assert.Equal(new decimal[] { 19, 22, 43, 50 }, results[2].ArrayValues);
        var limits = CalculatorLimits.CreateFromResources(CreateDslBudget(true, 1024, 8192, 32));
        Assert.Equal(32, limits.GetGeneralMatrixShapeLimits().MaxSquareDimension);
        var big = new decimal[1024];
        var expr = "mat_mul(a,32,32,a,32,32)";
        var result = Assert.Single(ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["a"] = big },
            new[] { new ExpressionCalculator.CalculatorBatchItem("m", expr) }, limits));
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, result.Error?.Code);
        _output.WriteLine($"trace={results[0].ScalarValue}; kron=[{string.Join(",",kron)}]; multiply=[{string.Join(",",results[2].ArrayValues!)}]; expectedMultiply=[19,22,43,50]; delta=0");
        _output.WriteLine($"expr={expr}; S=32; perArray=1024; doubleScratch=3*1024=3072 (not peak); executionOps=32; actual={result.Error}");
    }

    [Theory]
    [InlineData("mat_mul([1],21,1,[1],17,21)", "21x1", 21L, CalculatorErrorCode.DomainError)]
    [InlineData("mat_mul([1],1,2,[1],21,3)", "21x3", 63L, CalculatorErrorCode.DomainError)]
    [InlineData("mat_mul([1],5,5,[1],5,6)", "5x5", 25L, CalculatorErrorCode.DimensionMismatch)]
    [InlineData("mat_mul([1],1,5,[1],5,6)", "5x6", 30L, CalculatorErrorCode.DimensionMismatch)]
    [InlineData("mat_mul([1],5,1,[1],1,6)", "5x6", 30L, CalculatorErrorCode.DimensionMismatch)]
    [InlineData("mat_mul([1],5,5,[1],4,6)", null, 0L, CalculatorErrorCode.DimensionMismatch)]
    [InlineData("mat_mul([1],21,1,[1],0,3)", null, 0L, CalculatorErrorCode.DomainError)]
    [InlineData("mat_mul([1],1,2,[1],2,1)", null, 0L, CalculatorErrorCode.DimensionMismatch)]
    [InlineData("mat_transpose([1],2147483647,2147483647)", "2147483647x2147483647", 4611686014132420609L, CalculatorErrorCode.DomainError)]
    [InlineData("mat_transpose([1],2147483648,1)", null, 0L, CalculatorErrorCode.DomainError)]
    [InlineData("mat_transpose([1],1.5,21)", null, 0L, CalculatorErrorCode.DomainError)]
    [InlineData("mat_transpose(1,21,1)", null, 0L, CalculatorErrorCode.DomainError)]
    [InlineData("mat_transpose([1],5,5)", "5x5", 25L, CalculatorErrorCode.DimensionMismatch)]
    [InlineData("mat_det([1],5)", "5x5", 25L, CalculatorErrorCode.DimensionMismatch)]
    [InlineData("mat_cov_cols([1],2,5)", "5x5", 25L, CalculatorErrorCode.DimensionMismatch)]
    [InlineData("mat_corr_cols([1],2,5)", "5x5", 25L, CalculatorErrorCode.DimensionMismatch)]
    [InlineData("mat_validate_cov(arr_ones(19))", null, 0L, CalculatorErrorCode.DimensionMismatch)]
    public void ProfileErrorsRespectExistingPriorityAndPositiveInt32Arithmetic(
        string expression, string requested, long elements, CalculatorErrorCode code)
    {
        var limits = CalculatorLimits.CreateFromResources(CreateDslBudget(true, 20));
        var r = Assert.Single(ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>(), new[] { new ExpressionCalculator.CalculatorBatchItem("result", expression) }, limits));
        Assert.Equal(code, r.Error?.Code);
        if (requested is null)
            Assert.DoesNotContain("requested=", r.Error!.Message, StringComparison.Ordinal);
        else
            Assert.EndsWith(FormattableString.Invariant($"requested={requested}, elements={elements}, maxAxis=20, maxArrayElements=20, maxSquare=4, maxSquareElements=16"), r.Error!.Message, StringComparison.Ordinal);
    }

    // A general matrix may pass the axis check but exceed the element ceiling.
    // Each positive control also exercises that evaluator with a fitting, nonsingular shape.
    public static IEnumerable<object[]> ExpandedProductGuardCases()
    {
        foreach (string name in new[] { "mat_transpose", "mat_qr_q", "mat_qr_r", "mat_svd_s", "mat_svd_u", "mat_svd_vt",
                     "mat_pinv", "mat_rank", "mat_norm", "mat_cond", "mat_rcond" })
            yield return [name, $"{name}([1],5,5)", $"{name}([1],2,2)", $"{name}([1,0,0,1],2,2)"];
        // T*K exceeds L, but K*K fits; distinguish input from output refusal.
        foreach (string name in new[] { "mat_cov_cols", "mat_corr_cols" })
            yield return [name, $"{name}([1],7,3)", $"{name}([1],2,2)", $"{name}([1,0,0,1],2,2)"];
        foreach (string name in new[] { "mat_det", "mat_inv", "mat_chol", "mat_eig_sym_vals", "mat_eig_sym_vecs",
                     "mat_lu_l", "mat_lu_u", "mat_lu_p", "mat_eig_re", "mat_eig_im", "mat_expm" })
            yield return [name, $"{name}([1],5)", $"{name}([1],2)", $"{name}([1,0,0,1],2)"];
        yield return ["mat_solve", "mat_solve([1],5,[1,1,1,1,1])", "mat_solve([1],2,[1,1])", "mat_solve([1,0,0,1],2,[1,1])"];
        yield return ["mat_lstsq", "mat_lstsq([1],5,5,[1,1,1,1,1])", "mat_lstsq([1],2,2,[1,1])", "mat_lstsq([1,0,0,1],2,2,[1,1])"];
        foreach (string name in new[] { "mvnorm_logpdf", "mahalanobis" })
            yield return [name, $"{name}([1,1,1,1,1],[1,1,1,1,1],[1])", $"{name}([1,1],[1,1],[1])", $"{name}([1,1],[1,1],[1,0,0,1])"];
        foreach (string name in new[] { "port_variance", "port_vol", "port_mrc", "port_crc" })
            yield return [name, $"{name}([1,1,1,1,1],[1])", $"{name}([1,1],[1])", $"{name}([1,1],[1,0,0,1])"];
    }

    [Theory]
    [MemberData(nameof(ExpandedProductGuardCases))]
    public void ExpandedProductGuardPreservesOriginalErrorAndValidControl(
        string name, string oversize, string wrongLength, string valid)
    {
        var limits = CalculatorLimits.CreateFromResources(CreateDslBudget(true, 20));
        var results = ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(), new Dictionary<string, IReadOnlyList<decimal>>(),
            new[] { new ExpressionCalculator.CalculatorBatchItem("over", "  " + oversize),
                    new ExpressionCalculator.CalculatorBatchItem("length", "  " + wrongLength),
                    new ExpressionCalculator.CalculatorBatchItem("ok", valid) }, limits);

        string suffix = name is "mat_cov_cols" or "mat_corr_cols"
            ? "requested=7x3, elements=21, maxAxis=20, maxArrayElements=20, maxSquare=4, maxSquareElements=16"
            : "requested=5x5, elements=25, maxAxis=20, maxArrayElements=20, maxSquare=4, maxSquareElements=16";
        string original = $"Dimension mismatch in '{name}' at position 2.";
        Assert.Equal(new CalculatorError(CalculatorErrorCode.DimensionMismatch, 2, original + " " + suffix), results[0].Error);
        Assert.Equal(new CalculatorError(CalculatorErrorCode.DimensionMismatch, 2, original), results[1].Error);
        Assert.True(results[2].IsOk, results[2].Error?.Message);
        _output.WriteLine($"{oversize}: {results[0].Error}; {wrongLength}: {results[1].Error}; {valid}: ok={results[2].IsOk}; delta=0");
    }

    [Theory]
    [InlineData("mat_cov_cols")]
    [InlineData("mat_corr_cols")]
    public void ColumnStatisticsKeepObservationRowsOutsideTheGeneralAxisRule(string name)
    {
        // A=16,L=512. T=17 observations of two perfectly correlated nonconstant variables.
        var values = new decimal[34];
        for (int row = 0; row < 17; row++)
        {
            values[2 * row] = row;
            values[2 * row + 1] = row;
        }
        var variables = new Dictionary<string, IReadOnlyList<decimal>> { ["observations"] = values };
        var results = ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(), variables,
            new[] { new ExpressionCalculator.CalculatorBatchItem("ok", $"{name}(observations,17,2)"),
                    new ExpressionCalculator.CalculatorBatchItem("length", $"  {name}([1],17,2)") }, CalculatorLimits.Default);
        Assert.True(results[0].IsOk, results[0].Error?.Message);
        decimal expected = name == "mat_cov_cols" ? 25.5m : 1m;
        Assert.Equal(new[] { expected, expected, expected, expected }, results[0].ArrayValues);
        Assert.Equal(new CalculatorError(CalculatorErrorCode.DimensionMismatch, 2, $"Dimension mismatch in '{name}' at position 2."), results[1].Error);
        _output.WriteLine($"{name}: rows=17 columns=2 elements=34; expected={expected}; actual={string.Join(",", results[0].ArrayValues!)}; lengthOnly={results[1].Error}; delta=0");
    }

    [Theory]
    [InlineData("mat_cov_cols")]
    [InlineData("mat_corr_cols")]
    public void ColumnStatisticsReportTheSquareOutputWhenOnlyItExceedsTheCeiling(string name)
    {
        var limits = CalculatorLimits.CreateFromResources(CreateDslBudget(true, 20));
        var results = ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(), new Dictionary<string, IReadOnlyList<decimal>>(),
            new[] { new ExpressionCalculator.CalculatorBatchItem("over", $"  {name}([1,2,3,4,5,6,7,8,9,10],2,5)"),
                    new ExpressionCalculator.CalculatorBatchItem("ok", $"{name}([1,0,0,1],2,2)") }, limits);
        const string suffix = "requested=5x5, elements=25, maxAxis=20, maxArrayElements=20, maxSquare=4, maxSquareElements=16";
        Assert.Equal(new CalculatorError(CalculatorErrorCode.DimensionMismatch, 2, $"Dimension mismatch in '{name}' at position 2. {suffix}"), results[0].Error);
        Assert.True(results[1].IsOk, results[1].Error?.Message);
    }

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

        // T2 unlocked 1D diagnostics (acf on 1,200 elements), T3 unlocked N>16 linear algebra
        // (mat_cond on 25x25 executes cleanly without StackOverflowException, reporting SingularMatrix for rank-deficient arange),
        // and T4 unlocked binomial steps up to ExpandedMaxBinomialSteps (300 succeeds; >16,384 fails safely with DomainError).
        var results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["series"] = series },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("acf_ok", "acf(series, 5)"),
                new ExpressionCalculator.CalculatorBatchItem("mat_singular", "mat_cond(arange(0, 625), 25, 25)"),
                new ExpressionCalculator.CalculatorBatchItem("t4_ok", "binomial_option_price(100, 100, 1, 0.05, 0.2, 1, 0, 300)"),
                new ExpressionCalculator.CalculatorBatchItem("t4_over", "binomial_option_price(100, 100, 1, 0.05, 0.2, 1, 0, 20000)"),
            },
            expandedLimits);

        Assert.Equal(4, results.Count);
        Assert.True(results[0].IsOk, results[0].Error?.Message);
        Assert.False(results[1].IsOk);
        Assert.Equal(CalculatorErrorCode.SingularMatrix, results[1].Error!.Code);
        Assert.True(results[2].IsOk, results[2].Error?.Message);
        Assert.False(results[3].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[3].Error!.Code);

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

    [Fact]
    public void HighPerformancePreset_Supports500x500ScaleWithoutSoftWarnings_AndIndicatorsInheritExecutionBudget()
    {
        var snapshot = new HardwareCapabilitySnapshot(16, 32L * 1024L * 1024L * 1024L, Is64BitProcess: true);
        var bounds = DynamicResourceBoundsCalculator.CreateBounds(snapshot);
        var catalog = DynamicResourceBoundsCalculator.CreateBuiltInCatalog(snapshot);
        var highPerf = catalog[PerformanceProfile.BuiltInHighPerformanceId].Parameters;

        Assert.True(highPerf.ExpandedDslEnabled);
        Assert.True(highPerf.DslMaxArrayLength >= 250_000);
        Assert.True(highPerf.DslMaxArenaElements >= 1_000_000);
        Assert.True(highPerf.DslMaxExecutionOps >= 10_000_000);

        var validation = DynamicResourceBoundsCalculator.ValidateParameters(highPerf, bounds);
        Assert.True(validation.IsValid);
        Assert.DoesNotContain(validation.SoftWarnings, w => w.ParameterName.StartsWith("Dsl", StringComparison.Ordinal));

        var resources = CreateDslBudget(expandedDslEnabled: true, dslMaxArrayLength: highPerf.DslMaxArrayLength, dslMaxArenaElements: highPerf.DslMaxArenaElements, dslMaxOps: highPerf.DslMaxExecutionOps, dslMaxDepth: highPerf.DslMaxNestingDepth);
        Assert.Equal(highPerf.DslMaxExecutionOps, CalculatorLimits.ResolveMaxExecutionOps(resources));
        Assert.Equal(CalculatorLimits.Default.MaxExecutionOps, CalculatorLimits.ResolveMaxExecutionOps(null));

        // Verify profile-aware indicators calculate cleanly under resolved profile resources
        var candles = new List<StockAnalyzer.Core.Models.CoreCandleData>(60);
        var t0 = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 60; i++)
        {
            decimal c = 100m + i * 0.5m;
            candles.Add(new StockAnalyzer.Core.Models.CoreCandleData(t0.AddDays(i), c - 0.1m, c + 0.3m, c - 0.3m, c, 10_000L));
        }

        var poly = new StockAnalyzer.Core.Models.Indicators.Trend.CorePolynomialRegressionIndicator { Period = 20, Degree = 2, ForecastHorizon = 1 };
        var polyBaseline = poly.Calculate(candles);
        var polyProfile = ((StockAnalyzer.Core.Models.Indicators.IProfileAwareIndicator)poly).CalculateWithProfile(candles, resources);
        Assert.True(polyProfile.IsSuccessful);
        Assert.Equal(polyBaseline.MainValues[^1], polyProfile.MainValues[^1]);

        var nonlinear = new StockAnalyzer.Core.Models.Indicators.Trend.CoreNonlinearRegressionIndicator { Period = 20, ModelType = StockAnalyzer.Core.Models.Parameters.NonlinearRegressionModel.Exponential };
        var nlBaseline = nonlinear.Calculate(candles);
        var nlProfile = ((StockAnalyzer.Core.Models.Indicators.IProfileAwareIndicator)nonlinear).CalculateWithProfile(candles, resources);
        Assert.True(nlProfile.IsSuccessful);
        Assert.Equal(nlBaseline.MainValues[^1], nlProfile.MainValues[^1]);

        var huber = new StockAnalyzer.Core.Models.Indicators.MovingAverages.CoreHuberMaIndicator { Period = 20 };
        var huberBaseline = huber.Calculate(candles);
        var huberProfile = ((StockAnalyzer.Core.Models.Indicators.IProfileAwareIndicator)huber).CalculateWithProfile(candles, resources);
        Assert.True(huberProfile.IsSuccessful);
        Assert.Equal(huberBaseline.MainValues[^1], huberProfile.MainValues[^1]);

        // Verify drawing value calculators respect injected maxExecutionOps
        var constrainedPolyFit = StockAnalyzer.Core.Drawing.Values.PolynomialRegressionProjectionValues.Calculate(candles, 0, 59, 2, 5, 1.5m, maxExecutionOps: 1);
        Assert.False(constrainedPolyFit.IsOk);
        var expandedPolyFit = StockAnalyzer.Core.Drawing.Values.PolynomialRegressionProjectionValues.Calculate(candles, 0, 59, 2, 5, 1.5m, maxExecutionOps: highPerf.DslMaxExecutionOps);
        Assert.True(expandedPolyFit.IsOk);
    }
}
