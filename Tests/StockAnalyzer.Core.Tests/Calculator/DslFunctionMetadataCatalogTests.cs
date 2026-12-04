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
}
