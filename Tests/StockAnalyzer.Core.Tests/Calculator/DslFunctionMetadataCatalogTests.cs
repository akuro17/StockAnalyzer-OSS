using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public sealed class DslFunctionMetadataCatalogTests
{
    [Fact]
    public void MetadataCatalog_CoversEveryFunctionInExpressionCalculatorWithNoMissingOrExtraEntries()
    {
        IReadOnlyList<CalculatorFunctionInfo> functions = ExpressionCalculator.Functions;
        IReadOnlyDictionary<string, DslFunctionMetadata> catalog = DslFunctionMetadataCatalog.Entries;

        var functionNames = functions.Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
        var missing = functionNames.Where(name => !catalog.ContainsKey(name)).OrderBy(static n => n, StringComparer.Ordinal).ToList();
        var extra = catalog.Keys.Where(name => !functionNames.Contains(name)).OrderBy(static n => n, StringComparer.Ordinal).ToList();

        Assert.True(missing.Count == 0, $"Missing metadata entries ({missing.Count}): {string.Join(", ", missing)}");
        Assert.True(extra.Count == 0, $"Extra metadata entries ({extra.Count}): {string.Join(", ", extra)}");
        Assert.Equal(functions.Count, catalog.Count);
    }

    [Fact]
    public void MetadataCatalog_AllEntriesHaveValidCategorySummaryExampleAndReturnKindSsot()
    {
        foreach (CalculatorFunctionInfo fn in ExpressionCalculator.Functions)
        {
            Assert.True(DslFunctionMetadataCatalog.TryGetMetadata(fn.Name, out DslFunctionMetadata meta), $"Missing metadata for '{fn.Name}'.");
            Assert.Equal(fn.Name, meta.Name);
            Assert.NotEqual(DslFunctionCategory.All, meta.Category);
            Assert.False(string.IsNullOrWhiteSpace(meta.Summary), $"Empty summary for '{fn.Name}'.");
            Assert.False(string.IsNullOrWhiteSpace(meta.Example), $"Empty example for '{fn.Name}'.");

            DslFunctionReturnKind expectedKind = CalculatorArrayFunctions.ReturnsArray(fn.Name)
                ? DslFunctionReturnKind.Array
                : fn.Name is "if_gt" or "if_ge" or "if_eq"
                    ? DslFunctionReturnKind.ScalarOrArray
                    : DslFunctionReturnKind.Scalar;

            Assert.Equal(expectedKind, meta.ReturnKind);
            Assert.Equal(expectedKind, fn.ReturnKind);
        }

        Assert.False(DslFunctionMetadataCatalog.TryGetMetadata(null, out _));
        Assert.False(DslFunctionMetadataCatalog.TryGetMetadata(string.Empty, out _));
        Assert.False(DslFunctionMetadataCatalog.TryGetMetadata("no_such_function", out _));
    }

    [Fact]
    public void MetadataCatalog_CorrectedEntriesMatchImplementationContractsAndUseSevenBitAscii()
    {
        var expectedFragments = new (string Name, string Fragment)[]
        {
            ("anova_1way", "[fStat, pValue, dfBetween, dfWithin]"),
            ("chi2_gof", "[chi2Stat, pValue, df]"),
            ("granger_test", "[fStat, pValue, df1, df2]"),
            ("tri_right", "[hyp, area, perim, degA, degB, alt]"),
            ("tri_scalene", "[area, perim, degA, degB, degC, inradius, circumradius]"),
            ("rt_tri_from_angle_base_deg", "[hyp, height]"),
            ("circle_inscribed_reg_poly", "[side, perim, area]"),
            ("bit_and", "53-bit"),
            ("bit_or", "53-bit"),
            ("bit_xor", "53-bit"),
            ("bit_not", "53-bit"),
            ("bit_shl", "53-bit"),
            ("bit_shr", "logical right shift"),
            ("p_adjust", "3=BY"),
            ("arr_sort", "0=asc, 1=desc"),
            ("arr_rank", "1-based average ranks"),
            ("rdp_simplify", "0-based"),
            ("diff_pct", "Scalar"),
            ("adf_test", "[tau, rho, halfLife, crit5Pct]"),
            ("johansen_test", "spreadZScore"),
            ("mat_norm", "1=Inf, 2=L1, 3=Spectral"),
            ("ols_stats", "[r2, adjR2, fStat, fPval, rmse]"),
            ("interp2d_bicubic", "PCHIP-based bicubic Hermite"),
            ("goertzel", "amplitude"),
            ("interp_cubic_spline", "S''=0"),
        };

        foreach ((string name, string fragment) in expectedFragments)
        {
            Assert.True(DslFunctionMetadataCatalog.TryGetMetadata(name, out DslFunctionMetadata meta), $"Missing metadata for '{name}'.");
            Assert.Contains(fragment, meta.Summary, StringComparison.Ordinal);
            Assert.All(meta.Summary, static ch => Assert.True(ch < 128, $"Non-ASCII char in summary: U+{(int)ch:X4}"));
        }
    }
}
