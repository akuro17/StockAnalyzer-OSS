#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Optimization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>Static invariants of every row of the DSL indicator binding catalogue (a new row is checked automatically).</summary>
public sealed class CalculatorIndicatorBindingCatalogTests
{
    /// <summary>The number of built-in functions of calculatorVersion 10; the bridge functions are appended after them.</summary>
    private const int FrozenFunctionCount = 785;

    public static IEnumerable<object[]> RowIds() => CalculatorIndicatorTestSupport.RowIds();

    [Fact]
    public void CatalogueHasRowsWithUniqueIndicatorPrefixedNames()
    {
        IReadOnlyList<DslIndicatorBinding> rows = DslIndicatorBindingCatalog.Rows;
        Assert.Equal("ind_", DslIndicatorBinding.FunctionPrefix);
        Assert.True(MatchesV15Catalog(ExpressionCalculator.Functions, rows), "Expected v15: 1136 total, 264 exact bridge names, 872 native, 264 rows.");
        Assert.NotEmpty(rows);
        Assert.Equal(rows.Count, rows.Select(row => row.FunctionName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(rows.Count, rows.Select(row => row.Type).Distinct().Count());
        Assert.All(rows, row =>
        {
            Assert.StartsWith(DslIndicatorBinding.FunctionPrefix, row.FunctionName, StringComparison.Ordinal);
            Assert.Matches("^ind_[a-z][a-z0-9_]*$", row.FunctionName);
        });
    }

    private static bool MatchesV15Catalog(IReadOnlyList<CalculatorFunctionInfo>? functions, IReadOnlyList<DslIndicatorBinding>? rows)
    {
        if (functions is null || rows is null)
            return false;

        var names = new HashSet<string>(StringComparer.Ordinal);
        var bridge = new HashSet<string>(StringComparer.Ordinal);
        var bindingNames = new HashSet<string>(StringComparer.Ordinal);
        int native = 0;
        foreach (var function in functions)
        {
            if (function is null || string.IsNullOrWhiteSpace(function.Name) || !names.Add(function.Name))
                return false;
            if (function.Name.StartsWith(DslIndicatorBinding.FunctionPrefix, StringComparison.Ordinal))
                bridge.Add(function.Name);
            else
                native++;
        }

        foreach (var row in rows)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.Id) || !bindingNames.Add(row.FunctionName))
                return false;
        }

        return (functions.Count, bridge.Count, native, rows.Count) == (1136, 264, 872, 264)
            && checked(native + bridge.Count) == functions.Count && bridge.SetEquals(bindingNames);
    }

    [Theory]
    [InlineData("duplicate row")]
    [InlineData("different row name")]
    [InlineData("wrong prefix case")]
    [InlineData("duplicate function")]
    [InlineData("null function")]
    [InlineData("null row")]
    [InlineData("blank function")]
    [InlineData("blank row")]
    [InlineData("null functions")]
    [InlineData("null rows")]
    [InlineData("empty")]
    [InlineData("singleton")]
    public void V15CatalogRejectsInvalidCopies(string mutation)
    {
        var functions = ExpressionCalculator.Functions.ToArray();
        var rows = DslIndicatorBindingCatalog.Rows.ToArray();
        switch (mutation)
        {
            case "duplicate row": rows[0] = rows[1]; break;
            case "different row name": rows[0] = rows[0] with { Id = rows[0].Id + "_renamed" }; break;
            case "wrong prefix case":
                int i = Array.FindIndex(functions, f => f.Name == rows[0].FunctionName);
                functions[i] = functions[i] with { Name = "IND_" + rows[0].Id };
                break;
            case "duplicate function": functions[0] = functions[1]; break;
            case "null function": functions[0] = null!; break;
            case "null row": rows[0] = null!; break;
            case "blank function": functions[0] = functions[0] with { Name = " " }; break;
            case "blank row": rows[0] = rows[0] with { Id = " " }; break;
            case "null functions": Assert.False(MatchesV15Catalog(null, rows)); return;
            case "null rows": Assert.False(MatchesV15Catalog(functions, null)); return;
            case "empty": Assert.False(MatchesV15Catalog([], [])); return;
            case "singleton": Assert.False(MatchesV15Catalog([functions[0]], [rows[0]])); return;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }
        Assert.False(MatchesV15Catalog(functions, rows));
    }

    [Fact]
    public void BridgeNamesNeverCollideWithTheFrozenFunctionsAndTheFrozenPrefixIsUnchanged()
    {
        IReadOnlyList<CalculatorFunctionInfo> functions = ExpressionCalculator.Functions;
        HashSet<string> frozenNames = functions.Take(FrozenFunctionCount).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(FrozenFunctionCount, frozenNames.Count);
        Assert.DoesNotContain(frozenNames, name => name.StartsWith(DslIndicatorBinding.FunctionPrefix, StringComparison.Ordinal));
        Assert.All(DslIndicatorBindingCatalog.Rows, row => Assert.DoesNotContain(row.FunctionName, frozenNames));

        // Two-partition catalog registration: Wave-1 at [785..793], mat_cov_cols/mat_corr_cols pinned at [794..795], Extended at [796..].
        Assert.Equal(9, DslIndicatorBindingCatalog.Wave1FunctionInfos.Count);
        Assert.Equal(
            DslIndicatorBindingCatalog.Wave1FunctionInfos,
            functions.Skip(FrozenFunctionCount).Take(DslIndicatorBindingCatalog.Wave1FunctionInfos.Count).ToArray());
        Assert.Equal("mat_cov_cols", functions[794].Name);
        Assert.Equal("mat_corr_cols", functions[795].Name);
        Assert.Equal(
            DslIndicatorBindingCatalog.ExtendedFunctionInfos,
            functions.Skip(796).Take(DslIndicatorBindingCatalog.ExtendedFunctionInfos.Count).ToArray());
        Assert.Equal(
            DslIndicatorBindingCatalog.FunctionInfos,
            DslIndicatorBindingCatalog.Wave1FunctionInfos.Concat(DslIndicatorBindingCatalog.ExtendedFunctionInfos).ToArray());
        Assert.Equal(
            DslIndicatorBindingCatalog.Rows.Select(r => r.FunctionName),
            DslIndicatorBindingCatalog.FunctionInfos.Select(f => f.Name));
        // DSL v12 (29 functions) + DSL v13 (12 functions) + DSL v14 (28 functions) + DSL v15 (16 functions) appended after ExtendedFunctionInfos.
        Assert.Equal(796 + DslIndicatorBindingCatalog.ExtendedFunctionInfos.Count + 85, functions.Count);
    }

    [Fact]
    public void DslIndicatorUnitDefinesAllExpectedUnits()
    {
        DslIndicatorUnit[] expected =
        {
            DslIndicatorUnit.SameAsInput,
            DslIndicatorUnit.Percent0To100,
            DslIndicatorUnit.PriceNative,
            DslIndicatorUnit.VolumeCount,
            DslIndicatorUnit.Percent,
            DslIndicatorUnit.PercentMinus100To0,
            DslIndicatorUnit.IndexPoints,
            DslIndicatorUnit.BooleanFlag,
            DslIndicatorUnit.SignalFlag,
            DslIndicatorUnit.Ratio,
            DslIndicatorUnit.PeriodCount,
            DslIndicatorUnit.Radians,
            DslIndicatorUnit.Degrees,
            DslIndicatorUnit.Dimensionless,
            DslIndicatorUnit.InverseTradedValue,
        };

        Assert.All(expected, unit => Assert.True(Enum.IsDefined(unit), $"{unit} is not defined."));
        Assert.Equal(expected, Enum.GetValues<DslIndicatorUnit>());
        Assert.Equal(14, (int)DslIndicatorUnit.InverseTradedValue);
    }

    [Fact]
    public void DslIndicatorCostClassesMatchBudgetArithmeticAtMaxArrayLength()
    {
        Assert.Equal(8, DslIndicatorCostClasses.OpsPerBar(DslIndicatorCostClass.Light));
        Assert.Equal(64, DslIndicatorCostClasses.OpsPerBar(DslIndicatorCostClass.Medium));
        Assert.Equal(256, DslIndicatorCostClasses.OpsPerBar(DslIndicatorCostClass.Heavy));
        Assert.Equal(512, DslIndicatorCostClasses.OpsPerBar(DslIndicatorCostClass.VeryHeavy));

        Assert.Equal(4_096, (DslArrayArena.MaxArrayLength * DslIndicatorCostClasses.OpsPerBar(DslIndicatorCostClass.Heavy)) / DslExecutionBudget.CheapOperationsPerUnit);
        Assert.Equal(8_192, (DslArrayArena.MaxArrayLength * DslIndicatorCostClasses.OpsPerBar(DslIndicatorCostClass.VeryHeavy)) / DslExecutionBudget.CheapOperationsPerUnit);
        Assert.Equal("open", DslIndicatorBinding.InputArgumentName(DslIndicatorInputRole.Open));
    }

    [Fact]
    public void VeryHeavyBudgetExamplesMatchTheStandardContract()
    {
        CalculatorLimits limits = CalculatorLimits.Default;
        Assert.Equal(10_000, limits.MaxExecutionOps);
        Assert.Equal(512, limits.MaxArrayLength);
        Assert.Equal(DslArrayArena.MaxArrayLength, limits.MaxArrayLength);
        Assert.Equal(4_096, DslArrayArena.DefaultMaxArenaElements);
        Assert.Equal(DslArrayArena.DefaultMaxArenaElements, limits.MaxArenaElements);

        int opsPerBar = DslIndicatorCostClasses.OpsPerBar(DslIndicatorCostClass.VeryHeavy);
        int Operations(int n) => checked(n * opsPerBar);
        int Units(int ops) => Math.Max(1, ops / DslExecutionBudget.CheapOperationsPerUnit);
        string Row(int n)
        {
            Assert.InRange(n, 1, limits.MaxArrayLength);
            int ops = Operations(n);
            int units = Units(ops);
            return FormattableString.Invariant($"| {n} | {ops:N0} | {units:N0} | {100m * units / limits.MaxExecutionOps:F2}% |");
        }

        int doubled = checked(2 * Units(Operations(limits.MaxArrayLength)));
        Assert.Equal(16_384, doubled);
        Assert.True(doubled > limits.MaxExecutionOps);
        string path = Path.Combine(StockAnalyzer.TestSupport.TestRepositoryRoot.Find(), "docs", "MCP", "tools", "sa_evaluate_expressions.md");
        byte[] bytes = File.ReadAllBytes(path);
        Assert.InRange(bytes.Length, 1, 131_072);
        Assert.True(Array.TrueForAll(bytes, b => b <= 0x7F), "The tool document must be ASCII.");
        string[] lines = Encoding.ASCII.GetString(bytes).ReplaceLineEndings("\n").Split('\n');
        const string header = "| n | ops | units | percent of default |";
        int index = Assert.Single(Enumerable.Range(0, lines.Length).Where(i => lines[i].Trim() == header));
        int budget = Array.FindIndex(lines, line => line.StartsWith("  - **Budget**:", StringComparison.Ordinal));
        int end = Array.FindIndex(lines, line => line.StartsWith("  - **Errors**", StringComparison.Ordinal));
        Assert.True(budget >= 0 && budget < index && index < end, "Expected the table in the bridge Budget section.");
        string[] expected = [header, "|---|---|---|---|", Row(128), Row(256), Row(limits.MaxArrayLength)];
        bool MatchesTable() => lines.Skip(index).Select(line => line.Trim()).TakeWhile(line => line.StartsWith('|')).SequenceEqual(expected);
        Assert.True(MatchesTable());
        string note = string.Join("\n", lines[budget..end]);
        Assert.Contains(FormattableString.Invariant($"default budget: {limits.MaxExecutionOps:N0} units per expression"), note, StringComparison.Ordinal);
        Assert.Contains(FormattableString.Invariant($"require {doubled:N0} units"), note, StringComparison.Ordinal);
        Assert.Contains(FormattableString.Invariant($"share the {limits.MaxArenaElements}-element MCP arena"), note, StringComparison.Ordinal);

        // Mutate only the last digit of one percentage, not the on-disk document.
        int digit = lines[index + 2].IndexOf('%') - 1;
        char[] changed = lines[index + 2].ToCharArray();
        changed[digit] = changed[digit] == '9' ? '0' : (char)(changed[digit] + 1);
        lines[index + 2] = new string(changed);
        Assert.False(MatchesTable());
    }


    [Theory]
    [MemberData(nameof(RowIds))]
    public void RowIsRegisteredAndCompilesWithoutDefect(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        Assert.True(IndicatorFactory.Default.IsRegistered(row.Type), $"{row.Type} is not registered.");
        DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(row);
        Assert.Null(compiled.Error);
        Assert.Same(compiled, DslIndicatorBridge.GetCompiled(row));
    }

    [Theory]
    [MemberData(nameof(RowIds))]
    public void OutputsResolveFromARealRunStartWithMainAndAreCausal(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        Assert.Equal(row.Outputs.Count, row.Outputs.Select(o => o.SeriesName).Distinct(StringComparer.Ordinal).Count());

        // The declared names are the engine's result series names (not the display aliases of the MCP catalogue): every one must resolve
        // from a real run and carry at least one value. Multi-output engines expose Main as index 0 unless they do not populate Main (e.g., MovingAverageCross).
        // Use 300 bars so long-period engines with Period=250 (e.g. Garch11, Egarch) produce non-null values on default Screener parameters.
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(300);
        CoreCandleData[] candles = CalculatorIndicatorTestSupport.RealCandles(bars, CalculatorIndicatorTestSupport.StandardTimestamp);
        ICoreIndicator indicator = IndicatorFactory.Default.Create(row.Type, CalculatorIndicatorTestSupport.DirectParameters(row, Array.Empty<decimal>()))!;
        IIndicatorResult result = indicator.Calculate(candles);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        if (result.HasSeries(IndicatorResult.MainSeriesName) && result.MainValues.Count > 0)
        {
            Assert.Equal(IndicatorResult.MainSeriesName, row.Outputs[0].SeriesName);
        }
        foreach (DslIndicatorOutput output in row.Outputs)
        {
            Assert.True(
                IndicatorOutputSeriesResolver.TryResolveSeries(result, row.Type, output.SeriesName, PriceType.Close, out IReadOnlyList<decimal?> series),
                $"{row.FunctionName}: '{output.SeriesName}' is not a series of {row.Type} (series: {string.Join(", ", result.SeriesNames)}).");
            if (row.AllowProjectedFutureTail)
            {
                Assert.True(
                    series.Count >= candles.Length,
                    $"{row.FunctionName}: '{output.SeriesName}' returned fewer than {candles.Length} values ({series.Count}).");
            }
            else
            {
                Assert.Equal(candles.Length, series.Count);
            }
            Assert.Contains(series, value => value.HasValue);
            Assert.Equal(BacktestIndicatorViolationReason.None, BacktestIndicatorEligibility.Check(row.Type, output.SeriesName));
            Assert.True(Enum.IsDefined(output.Unit));
        }

        Assert.True(Enum.IsDefined(row.Cost));
    }

    [Theory]
    [MemberData(nameof(RowIds))]
    public void ArityAndSignatureFollowTheGrammarAndTheArgumentCeiling(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        int expectedMax = row.Inputs.Count + 1 + row.Parameters.Count + (row.Outputs.Count >= 2 ? 1 : 0);
        Assert.Equal(row.Inputs.Count + 1, row.MinArguments);
        Assert.Equal(expectedMax, row.MaxArguments);
        Assert.True(
            row.MaxArguments <= CalculatorLimits.Default.MaxFunctionArguments,
            $"{row.FunctionName} has {row.MaxArguments} arguments; the design ceiling is {CalculatorLimits.Default.MaxFunctionArguments}.");

        CalculatorFunctionInfo info = DslIndicatorBindingCatalog.FunctionInfos.Single(f => f.Name == row.FunctionName);
        Assert.Equal(row.MinArguments, info.MinArguments);
        Assert.Equal(row.MaxArguments, info.MaxArguments);
        Assert.Equal(row.FormatSignature(), info.Signature);
        Assert.StartsWith(row.FunctionName + "(", info.Signature, StringComparison.Ordinal);
        Assert.Contains("fill", info.Signature, StringComparison.Ordinal);
        Assert.Equal(row.Outputs.Count >= 2, info.Signature.Contains("out", StringComparison.Ordinal));
        Assert.Contains(info, ExpressionCalculator.Functions);
        Assert.True(DslIndicatorBindingCatalog.IsIndicatorFunction(row.FunctionName));
        Assert.True(CalculatorArrayFunctions.ReturnsArray(row.FunctionName));
    }

    [Theory]
    [MemberData(nameof(RowIds))]
    public void ParameterTypesAreIsolatedByCloneAndReflectionIsCached(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(row);
        if (compiled.Prototype is null)
        {
            Assert.Empty(row.Parameters);
            return;
        }

        // A shallow Clone() isolates a call only when every settable public property is a value type or a string.
        foreach (PropertyInfo property in compiled.Prototype.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            Assert.True(
                type.IsValueType || type == typeof(string),
                $"{compiled.Prototype.GetType().Name}.{property.Name} ({type.Name}) is a reference type: a shallow clone would share it between calls.");
        }

        Assert.Equal(row.Parameters.Count, compiled.ParameterProperties.Length);
        for (int i = 0; i < row.Parameters.Count; i++)
        {
            Assert.Equal(row.Parameters[i].PropertyName, compiled.ParameterProperties[i].Name);
        }

        CoreIndicatorParameterBase first = compiled.Prototype.Clone();
        CoreIndicatorParameterBase second = compiled.Prototype.Clone();
        Assert.NotSame(first, second);
        Assert.NotSame(compiled.Prototype, first);
    }

    [Theory]
    [MemberData(nameof(RowIds))]
    public void DefaultsEqualTheScreenerDefaultSettings(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        CoreIndicatorParameterBase? expected = new ScreenerCatalogProvider().GetDefaultSettings(row.Type, IndicatorFactory.Default)?.ParameterObject;
        CoreIndicatorParameterBase? actual = DslIndicatorBridge.GetCompiled(row).Prototype;
        if (expected is null)
        {
            Assert.Null(actual);
            return;
        }

        Assert.NotNull(actual);
        Assert.Equal(expected.GetType(), actual!.GetType());
        foreach (PropertyInfo property in expected.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
        {
            Assert.Equal(property.GetValue(expected), property.GetValue(actual));
        }
    }

    [Fact]
    public void TheParallelEnginePathIsUnreachableForCalculatorArrays()
    {
        // CoreIndicatorBase.CalculateParallel splits work only from OptimizationContext.ParallelizationThreshold bars; the chunked EMA depends on the
        // chunk layout, so the bridge relies on every calculator array being shorter than the smallest threshold of every execution mode.
        int smallestThreshold = Enum.GetValues<ExecutionMode>()
            .Select(mode => new OptimizationContext(mode).ParallelizationThreshold)
            .Min();
        Assert.True(DslArrayArena.MaxArrayLength < smallestThreshold, $"MaxArrayLength {DslArrayArena.MaxArrayLength} must stay below {smallestThreshold}.");
    }

    [Fact]
    public void ReturnsArrayKeepsItsAnswerForEveryFrozenFunction()
    {
        // ReturnsArray was extended by one catalogue clause: no frozen function may change its answer.
        foreach (CalculatorFunctionInfo function in ExpressionCalculator.Functions.Take(FrozenFunctionCount))
        {
            bool expected = FrozenArrayReturningNames.Contains(function.Name);
            Assert.True(
                expected == CalculatorArrayFunctions.ReturnsArray(function.Name),
                $"ReturnsArray('{function.Name}') changed.");
        }
    }

    /// <summary>The names for which <c>ReturnsArray</c> answered true before the bridge existed (extracted from CalculatorArrayFunctions.ReturnsArray at HEAD before the edit: 189 names).</summary>
    private static readonly HashSet<string> FrozenArrayReturningNames = new(StringComparer.Ordinal)
    {
        "arr_slice", "arr_window", "arr_zip_add", "arr_zip_mul", "mat_nearest_corr", "mat_cov_to_corr", 
        "ols_fit", "ridge_fit", "pca_project", "acf_series", "pacf_series", "p_adjust", 
        "boot_ci", "diff_lag_series", "fd_pde_1d", "vec_normalize", "cross3d", "mat_transpose", 
        "mat_mul", "mat_solve", "mat_inv", "mat_lstsq", "mat_chol", "mat_qr_q", 
        "mat_qr_r", "mat_eig_sym_vals", "mat_eig_sym_vecs", "mat_svd_s", "mat_svd_u", "mat_svd_vt", 
        "mat_rot2d", "ode_rk4", "ode_rk45", "solve_cubic", "solve_quartic", "opt_nelder_mead", 
        "opt_bfgs", "arr_zip_sub", "arr_zip_div", "arr_scale", "arr_cumsum", "arr_cumprod", 
        "arr_sort", "arr_rank", "ttest_1samp", "ttest_2samp", "jb_test", "ljung_box", 
        "ks_2samp", "dft_mag", "arr_map", "arr_filter", "linspace", "arange", 
        "arr_zeros", "arr_ones", "arr_fill", "mat_eye", "mat_diag", "arr_concat", 
        "arr_reverse", "arr_unique", "arr_clip", "arr_add_scalar", "fft_re", "fft_im", 
        "fft_phase", "ifft_re", "ifft_im", "convolve", "window_hann", "window_hamming", 
        "ema_series", "mat_lu_l", "mat_lu_u", "mat_lu_p", "mat_eig_re", "mat_eig_im", 
        "mat_pinv", "mat_expm", "mat_kron", "opt_qp", "opt_lbfgsb", "fsolve", 
        "poly_roots_re", "poly_roots_im", "ode_bdf2", "rand_unif", "rand_norm", "rand_int", 
        "arr_shuffle", "anova_1way", "chi2_gof", "mann_whitney_u", "ols_stats", "adf_test", 
        "garch11_fit", "wls_fit", "wls_stats", "reg_exp_fit", "reg_log_fit", "reg_pow_fit", 
        "reg_logistic_fit", "loan_equal_principal_pmt", "port_mrc", "port_crc", "port_min_var_weights", "tri_equilateral", 
        "tri_right_isosceles", "tri_right", "tri_isosceles", "tri_scalene", "trapezoid_4sides", "trapezoid_3sides_h", 
        "circle_inscribed_reg_poly", "circle_circumscribed_reg_poly", "rt_tri_from_angle_base_deg", "rt_tri_from_angle_height_deg", "rt_tri_from_angle_hyp_deg", "rt_tri_from_base_height_deg", 
        "rt_tri_from_base_hyp_deg", "rt_tri_from_height_hyp_deg", "tri_angles_sss_deg", "line2d_2pts", "line2d_intercepts", "line2d_intersect", 
        "rot2d_pt", "rot2d_axis", "cart_to_polar", "polar_to_cart", "plane3d_3pts", "cart_to_sph", 
        "cart_to_cyl", "sph_to_cart", "sph_to_cyl", "cyl_to_cart", "cyl_to_sph", "mat_rot3d", 
        "rot3d_pt", "mat_row", "mat_col", "mat_diag_extract", "mat_submatrix", "mat_hstack", 
        "mat_set", "mat_transpose_rect", "mat_add", "mat_sub", "mat_scale", "arr_set", 
        "arr_take", "arr_shift", "arr_scan", "arr_zip_map", "arr_scan_state", "arr_reduce_state", 
        "arr_rolling_map", "arr_where", "mat_vstack", "opt_lp", "opt_qp_eq", "kalman_1d_filter", 
        "granger_test", "johansen_test", "arima_fit", "arima_forecast", "arr_argwhere", "arr_bars_since", 
        "arr_value_when", "arr_ffill", "cross_over", "cross_under", "arr_rolling_max", "arr_rolling_min", 
        "arr_rolling_bars_since_max", "arr_rolling_bars_since_min", "arr_rolling_corr", "arr_zip_rolling_map", "align_asof", "arr_session_range", 
        "pivot_high_causal", "pivot_low_causal", "zigzag_causal", "rdp_simplify", "pip_extract", "vp_bins", 
        "cusum_filter", "arr_interp_at", "vp_value_area",
    };
}
