#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

public sealed class DslExcelAliasCatalogTests
{
    private static readonly string[] ExpectedSilentWarningFunctions =
    {
        "npv",
        "log",
        "trimmed_mean",
        "yearfrac",
        "date_serial",
        "quantile",
        "arr_rank_eq",
    };

    private static readonly string[] ExpectedUnsupportedExcelNames =
    {
        "IFERROR",
        "IFNA",
        "STOCKHISTORY",
        "TODAY",
        "NOW",
        "RAND",
        "SLN",
        "DDB",
        "SYD",
        "MODE",
        "WORKDAY",
        "NETWORKDAYS",
    };

    [Fact]
    public void CatalogEntries_AreValidAndReferenceExistingDslFunctionsAndFixedUnsupportedSet()
    {
        var registered = ExpressionCalculator.Functions.Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<DslExcelAliasEntry> entries = DslExcelAliasCatalog.Entries;
        Assert.NotEmpty(entries);

        var unsupportedNames = new List<string>();
        foreach (DslExcelAliasEntry entry in entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.ExcelName));
            Assert.False(string.IsNullOrWhiteSpace(entry.NormalizedKey));

            if (entry.Kind == DslExcelCompatibility.Unsupported)
            {
                Assert.Null(entry.DslFunctionName);
                unsupportedNames.Add(entry.ExcelName);
            }
            else
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.DslFunctionName));
                Assert.True(registered.Contains(entry.DslFunctionName!), $"Unknown DSL function '{entry.DslFunctionName}' in DslExcelAliasCatalog.");
            }
        }

        Assert.Equal(ExpectedUnsupportedExcelNames.OrderBy(static n => n, StringComparer.Ordinal), unsupportedNames.OrderBy(static n => n, StringComparer.Ordinal));
        Assert.Equal(
            ExpectedSilentWarningFunctions.OrderBy(static n => n, StringComparer.Ordinal),
            DslExcelAliasCatalog.SemanticWarningsByDslFunction.Keys.OrderBy(static n => n, StringComparer.Ordinal));

        // Verify all 4 dotted existing-DSL aliases and key V14 entries resolve.
        Assert.True(DslExcelAliasCatalog.TryLookup("STDEV.S", out DslExcelAliasEntry stdevS) && stdevS.DslFunctionName == "stdev_s");
        Assert.True(DslExcelAliasCatalog.TryLookup("STDEV.P", out DslExcelAliasEntry stdevP) && stdevP.DslFunctionName == "stdev_p");
        Assert.True(DslExcelAliasCatalog.TryLookup("VAR.S", out DslExcelAliasEntry varS) && varS.DslFunctionName == "var_s");
        Assert.True(DslExcelAliasCatalog.TryLookup("VAR.P", out DslExcelAliasEntry varP) && varP.DslFunctionName == "var_p");
        Assert.True(DslExcelAliasCatalog.TryLookup("RANK.EQ", out DslExcelAliasEntry rankEq) && rankEq.DslFunctionName == "arr_rank_eq" && rankEq.Kind == DslExcelCompatibility.SemanticDiff);
        Assert.True(DslExcelAliasCatalog.TryLookup("PERCENTILE.EXC", out DslExcelAliasEntry pExc) && pExc.DslFunctionName == "stat_percentile_exc");
    }

    [Fact]
    public void LocaleFiles_ContainAllWarningHintAndCompatibilityKeysSymmetrically()
    {
        string repoRoot = TestRepositoryRoot.Find();
        string enPath = Path.Combine(repoRoot, "StockAnalyzer.Avalonia", "Resources", "Locales", "en.json");
        string jaPath = Path.Combine(repoRoot, "StockAnalyzer.Avalonia", "Resources", "Locales", "ja.json");

        using JsonDocument enDoc = JsonDocument.Parse(File.ReadAllBytes(enPath));
        using JsonDocument jaDoc = JsonDocument.Parse(File.ReadAllBytes(jaPath));

        var requiredKeys = new List<string>
        {
            DslExcelAliasCatalog.HintUseFunctionKey,
            DslExcelAliasCatalog.HintUseSyntaxKey,
            DslExcelAliasCatalog.HintUnsupportedKey,
            "Enum_DslExcelCompatibility_ExactMatch",
            "Enum_DslExcelCompatibility_SyntaxDiff",
            "Enum_DslExcelCompatibility_SemanticDiff",
            "Enum_DslExcelCompatibility_Unsupported",
            "Enum_DslSymbolSeriesField_Close",
            "Enum_DslSymbolSeriesField_Open",
            "Enum_DslSymbolSeriesField_High",
            "Enum_DslSymbolSeriesField_Low",
            "Enum_DslSymbolSeriesField_Volume",
            "Enum_DslSymbolSeriesField_DateSerial",
        };
        requiredKeys.AddRange(DslExcelAliasCatalog.SemanticWarningsByDslFunction.Values.Select(static e => e.WarningKey!));
        Assert.Equal(20, requiredKeys.Count);

        foreach (string key in requiredKeys)
        {
            Assert.True(enDoc.RootElement.TryGetProperty(key, out JsonElement enVal) && !string.IsNullOrWhiteSpace(enVal.GetString()), $"Missing en.json key '{key}'.");
            Assert.True(jaDoc.RootElement.TryGetProperty(key, out JsonElement jaVal) && !string.IsNullOrWhiteSpace(jaVal.GetString()), $"Missing ja.json key '{key}'.");
        }
    }

    [Fact]
    public void NormalizationAndLookup_AreTurkishLocaleSafeAndHandleOver64CharInputs()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        try
        {
            Assert.Equal("inter_i", DslExcelAliasCatalog.NormalizeSearchKey("INTER.I"));
            Assert.True(DslExcelAliasCatalog.TryLookup("INTERCEPT", out DslExcelAliasEntry intercept));
            Assert.Equal("ols_intercept", intercept.DslFunctionName);

            string longQuery = new string('A', 80) + ".B";
            Assert.Equal(new string('a', 80) + "_b", DslExcelAliasCatalog.NormalizeSearchKey(longQuery));
            Assert.False(DslExcelAliasCatalog.TryLookup(longQuery, out _));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void FilterAndRankFunctions_RanksExactAliasPrefixAndSubstringDeterministically()
    {
        var results = new List<CalculatorFunctionInfo>();
        string Summary(string name) => DslFunctionMetadataCatalog.TryGetMetadata(name, out DslFunctionMetadata m) ? m.Summary : string.Empty;
        string Example(string name) => DslFunctionMetadataCatalog.TryGetMetadata(name, out DslFunctionMetadata m) ? m.Example : string.Empty;

        DslExcelAliasCatalog.FilterAndRankFunctions(
            ExpressionCalculator.Functions,
            DslFunctionCategory.All,
            "STDEV.S",
            Summary,
            Example,
            results);
        Assert.NotEmpty(results);
        Assert.Equal("stdev_s", results[0].Name);

        results.Clear();
        DslExcelAliasCatalog.FilterAndRankFunctions(
            ExpressionCalculator.Functions,
            DslFunctionCategory.All,
            "PERCENTILE.EXC",
            Summary,
            Example,
            results);
        Assert.NotEmpty(results);
        Assert.Equal("stat_percentile_exc", results[0].Name);

        results.Clear();
        DslExcelAliasCatalog.FilterAndRankFunctions(
            ExpressionCalculator.Functions,
            DslFunctionCategory.All,
            "NPV",
            Summary,
            Example,
            results);
        Assert.Contains(results, f => f.Name == "npv");
        Assert.Contains(results, f => f.Name == "xl_npv");
        Assert.Equal("npv", results[0].Name);
    }

    [Fact]
    public void TryFormatErrorHint_MatchesUnknownFunctionAndUnexpectedCharacterSafely()
    {
        // UnknownFunction: e.g. IFERROR(...) or RANK_EQ(...)
        var unknownIfError = new CalculatorError(CalculatorErrorCode.UnknownFunction, 0, "Unknown function 'IFERROR'.", "IFERROR");
        Assert.True(DslExcelAliasCatalog.TryFormatErrorHint(unknownIfError, "IFERROR(1, 0)", out DslExcelHintSpec ifErrorHint));
        Assert.Equal(DslExcelAliasCatalog.HintUnsupportedKey, ifErrorHint.HintKey);

        // UnexpectedCharacter on dotted Excel calls: STDEV.S(px), RANK.EQ(px), PERCENTILE.EXC(px, 0.5)
        foreach (string expr in new[] { "STDEV.S([1, 2, 3])", "RANK.EQ([1, 2, 3])", "PERCENTILE.EXC([1, 2, 3], 0.5)" })
        {
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> batch = ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(StringComparer.Ordinal),
                new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal),
                new[] { new ExpressionCalculator.CalculatorBatchItem("x", expr) },
                CalculatorLimits.Default);
            Assert.False(batch[0].IsOk);
            Assert.Equal(CalculatorErrorCode.UnexpectedCharacter, batch[0].Error?.Code);
            Assert.True(DslExcelAliasCatalog.TryFormatErrorHint(batch[0].Error, expr, out DslExcelHintSpec hint), $"Expected hint for '{expr}'.");
            Assert.False(string.IsNullOrEmpty(hint.DslFunctionName));
        }

        // Negative cases: malformed numeric 1.2.3, @ symbol, and out-of-range error position must NOT false-match.
        var numericErr = new CalculatorError(CalculatorErrorCode.UnexpectedCharacter, 3, "Unexpected '.'");
        Assert.False(DslExcelAliasCatalog.TryFormatErrorHint(numericErr, "1.2.3", out _));

        var atErr = new CalculatorError(CalculatorErrorCode.UnexpectedCharacter, 0, "Unexpected '@'");
        Assert.False(DslExcelAliasCatalog.TryFormatErrorHint(atErr, "@STDEV.S", out _));

        var oobErr = new CalculatorError(CalculatorErrorCode.UnexpectedCharacter, 999, "Out of bounds");
        Assert.False(DslExcelAliasCatalog.TryFormatErrorHint(oobErr, "STDEV.S(1)", out _));
    }
}
