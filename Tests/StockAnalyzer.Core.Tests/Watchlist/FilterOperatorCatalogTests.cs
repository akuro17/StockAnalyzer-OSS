using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services.Watchlist;
using Xunit;

namespace StockAnalyzer.Core.Tests.Watchlist;

public sealed class FilterOperatorCatalogTests
{
    public static TheoryData<FilterFieldKind> AllFieldKinds() => new()
    {
        FilterFieldKind.Numeric,
        FilterFieldKind.Text,
        FilterFieldKind.Tag
    };

    public static TheoryData<FilterFieldKind, string> ValidatorSpellings()
    {
        var data = new TheoryData<FilterFieldKind, string>();
        foreach (FilterFieldKind kind in new[] { FilterFieldKind.Numeric, FilterFieldKind.Text, FilterFieldKind.Tag })
        {
            foreach (string spelling in FilterRuleValidator.OperatorsFor(kind))
            {
                data.Add(kind, spelling);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(AllFieldKinds))]
    public void EditorOperatorsFor_EverySymbolIsAcceptedByValidator(FilterFieldKind kind)
    {
        IReadOnlyList<string> editorOps = FilterOperatorCatalog.EditorOperatorsFor(kind);
        IReadOnlyList<string> validOps = FilterRuleValidator.OperatorsFor(kind);

        Assert.NotEmpty(editorOps);
        foreach (string op in editorOps)
        {
            Assert.Contains(op, validOps, StringComparer.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [MemberData(nameof(ValidatorSpellings))]
    public void ToEditorOperator_SurjectiveOverAllValidatorSpellings(FilterFieldKind kind, string spelling)
    {
        string canonical = FilterOperatorCatalog.ToEditorOperator(spelling, kind);
        Assert.Contains(canonical, FilterOperatorCatalog.EditorOperatorsFor(kind), StringComparer.Ordinal);

        string paddedAndMixedCase = $"  {spelling.ToUpperInvariant()}  ";
        Assert.Equal(canonical, FilterOperatorCatalog.ToEditorOperator(paddedAndMixedCase, kind));
    }

    [Theory]
    [MemberData(nameof(ValidatorSpellings))]
    public void ToEditorOperator_PreservesEvaluatorOutcomeAcrossProbeRows(FilterFieldKind kind, string spelling)
    {
        string canonical = FilterOperatorCatalog.ToEditorOperator(spelling, kind);
        var rows = new[]
        {
            new TickerRow { Symbol = "A", Close = 50m, Sector = "Tech", Tag = "AI, Cloud" },
            new TickerRow { Symbol = "B", Close = 100m, Sector = "Technology", Tag = "Cloud" },
            new TickerRow { Symbol = "C", Close = 150m, Sector = "Finance", Tag = null }
        };

        (string field, string[] probeValues) = kind switch
        {
            FilterFieldKind.Numeric => ("Close", new[] { "50", "100", "150" }),
            FilterFieldKind.Text => ("Sector", new[] { "Tech", "Technology", "Energy" }),
            FilterFieldKind.Tag => ("Tag", new[] { "AI", "Cloud", "AI, Cloud", "" }),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };

        foreach (TickerRow row in rows)
        {
            foreach (string value in probeValues)
            {
                bool aliasResult = FilterRuleEvaluator.EvaluateRule(row, new FilterRule { Field = field, Operator = spelling, Value = value });
                bool canonicalResult = FilterRuleEvaluator.EvaluateRule(row, new FilterRule { Field = field, Operator = canonical, Value = value });
                Assert.Equal(aliasResult, canonicalResult);
            }
        }
    }

    [Fact]
    public void LabelMetadata_UsesOnlyCanonicalOrdinalKeysAndPreservesEnumSymbols()
    {
        var labels = FilterOperatorCatalog.Labels;
        var expected = AllFieldKinds().SelectMany(row => FilterOperatorCatalog.EditorOperatorsFor((FilterFieldKind)row[0]))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(16, labels.Count);
        Assert.Equal(expected, labels.Keys.Order(StringComparer.Ordinal));
        foreach (ComparisonOperator op in Enum.GetValues<ComparisonOperator>())
        {
            var meta = labels[op.ToSymbolString()];
            Assert.Equal(op.ToSymbolString(), meta.Canonical);
            Assert.Equal(meta.Canonical, meta.Symbol);
            Assert.Equal("Filter_Operator_" + op, meta.LocaleKey);
        }
        foreach (var token in expected.Where(t => char.IsLetter(t[0])))
        {
            Assert.Null(labels[token].Symbol);
            Assert.Equal("Filter_Operator_" + token, labels[token].LocaleKey);
        }
        Assert.False(labels.ContainsKey("between"));
        Assert.False(labels.ContainsKey("="));
    }

    [Fact]
    public void EditorOperatorsFor_ReturnsStableInstancesAndExactOrder()
    {
        Assert.Same(FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Numeric), FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Numeric));
        Assert.Same(FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Text), FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Text));
        Assert.Same(FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Tag), FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Tag));

        Assert.Equal(new[] { "==", "!=", ">", ">=", "<", "<=", "IsEmpty", "IsNotEmpty", "Between", "NotBetween" }, FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Numeric));
        Assert.Equal(new[] { "*=", "!*=", "==", "!=", "StartsWith", "EndsWith", "IsEmpty", "IsNotEmpty", "In", "NotIn" }, FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Text));
        Assert.Equal(new[] { "*=", "!*=", "==", "!=", "StartsWith", "EndsWith", "IsEmpty", "IsNotEmpty", "In", "NotIn" }, FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Tag));
    }

    [Fact]
    public void ToEditorOperator_UnknownNullOrMismatchedKind_ReturnsTrimmedVerbatim()
    {
        Assert.Equal(string.Empty, FilterOperatorCatalog.ToEditorOperator(null, FilterFieldKind.Numeric));
        Assert.Equal(string.Empty, FilterOperatorCatalog.ToEditorOperator("   ", FilterFieldKind.Text));
        Assert.Equal("Foo", FilterOperatorCatalog.ToEditorOperator("  Foo  ", FilterFieldKind.Numeric));
        Assert.Equal("Contains", FilterOperatorCatalog.ToEditorOperator("Contains", FilterFieldKind.Numeric));
        Assert.Equal("ContainsTag", FilterOperatorCatalog.ToEditorOperator("ContainsTag", FilterFieldKind.Text));
        Assert.Equal("GreaterThan", FilterOperatorCatalog.ToEditorOperator("GreaterThan", FilterFieldKind.Text));
    }

    [Fact]
    public void CatalogMethods_InvalidEnum_ThrowArgumentOutOfRangeException()
    {
        var invalidKind = (FilterFieldKind)999;
        Assert.Throws<ArgumentOutOfRangeException>(() => FilterOperatorCatalog.EditorOperatorsFor(invalidKind));
        Assert.Throws<ArgumentOutOfRangeException>(() => FilterOperatorCatalog.AcceptedSpellingsFor(invalidKind));
        Assert.Throws<ArgumentOutOfRangeException>(() => FilterOperatorCatalog.ToEditorOperator("==", invalidKind));
    }

    [Theory]
    [MemberData(nameof(AllFieldKinds))]
    public void ValidatorOperatorsFor_SharesSingleCatalogInstance(FilterFieldKind kind)
    {
        Assert.Same(FilterOperatorCatalog.AcceptedSpellingsFor(kind), FilterRuleValidator.OperatorsFor(kind));
    }

    [Fact]
    public void IsAcceptedOperator_RejectsNullEmptyAndCrossKindSpellings()
    {
        Assert.False(FilterOperatorCatalog.IsAcceptedOperator(null, FilterFieldKind.Text));
        Assert.False(FilterOperatorCatalog.IsAcceptedOperator(string.Empty, FilterFieldKind.Tag));
        Assert.False(FilterOperatorCatalog.IsAcceptedOperator("   ", FilterFieldKind.Numeric));
        Assert.False(FilterOperatorCatalog.IsAcceptedOperator("BOGUS", FilterFieldKind.Text));
        Assert.False(FilterOperatorCatalog.IsAcceptedOperator("ContainsTag", FilterFieldKind.Text));
        Assert.False(FilterOperatorCatalog.IsAcceptedOperator("Contains", FilterFieldKind.Numeric));
        Assert.True(FilterOperatorCatalog.IsAcceptedOperator("  ContainsTag ", FilterFieldKind.Tag));
        Assert.Throws<ArgumentOutOfRangeException>(() => FilterOperatorCatalog.IsAcceptedOperator("==", (FilterFieldKind)999));
    }
}
