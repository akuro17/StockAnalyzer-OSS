using System;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services.Watchlist;
using Xunit;

namespace StockAnalyzer.Core.Tests.Watchlist;

/// <summary>The unary and prefix/suffix operators: what they match, and that no other spelling reaches their evaluator.</summary>
public sealed class FilterRuleExtendedEvaluatorTests
{
    private static FilterRule Rule(string field, string op, string value = "", bool compareToField = false)
        => new() { Field = field, Operator = op, Value = value, IsCompareToField = compareToField };

    private static bool Matches(TickerRow row, string field, string op, string value = "", bool compareToField = false)
        => FilterRuleEvaluator.EvaluateRule(row, Rule(field, op, value, compareToField));

    // ---- the comparison spellings stay with FilterRuleEvaluator ----------------------------------------------------------------------

    private static readonly string[] NumericComparisons =
    {
        "==", "=", "Equals", "Equal", "!=", "NotEquals", "NotEqual", ">", "GreaterThan", ">=", "GreaterThanOrEqual", "<", "LessThan", "<=", "LessThanOrEqual"
    };

    private static readonly string[] TextComparisons =
    {
        "*=", "Contains", "!*=", "NotContains", "!Contains", "DoesNotContain", "==", "=", "Equals", "Equal", "!=", "NotEquals", "NotEqual"
    };

    private static readonly string[] TagComparisons = TextComparisons.Append("ContainsTag").ToArray();

    [Theory]
    [InlineData("Close", FilterFieldKind.Numeric)]
    [InlineData("Sector", FilterFieldKind.Text)]
    [InlineData("Tag", FilterFieldKind.Tag)]
    [InlineData("NoSuchColumn", FilterFieldKind.Text)]
    public void ComparisonSpellingsAreNotHandled(string field, FilterFieldKind kind)
    {
        string[] spellings = kind switch
        {
            FilterFieldKind.Numeric => NumericComparisons,
            FilterFieldKind.Tag => TagComparisons,
            _ => TextComparisons
        };
        var row = new TickerRow { Symbol = "X", Close = 1m, Sector = "Tech", Tag = "AI" };

        foreach (string spelling in spellings.Append("BOGUS").Append(""))
        {
            Assert.False(FilterOperatorCatalog.IsExtendedOperator(spelling, kind), spelling);
            Assert.False(FilterRuleExtendedEvaluator.TryEvaluate(row, Rule(field, spelling, "1"), out bool result), spelling);
            Assert.False(result);
        }
    }

    [Fact]
    public void ANullRowOrRuleIsNotHandled()
    {
        Assert.False(FilterRuleExtendedEvaluator.TryEvaluate(null, Rule("Tag", "IsEmpty"), out _));
        Assert.False(FilterRuleExtendedEvaluator.TryEvaluate(new TickerRow { Symbol = "X" }, null, out _));
    }

    // ---- IsEmpty / IsNotEmpty --------------------------------------------------------------------------------------------------------

    private static void AssertEmptiness(TickerRow row, string field, bool isEmpty)
    {
        foreach (string op in new[] { "IsEmpty", "Empty", "IsNull", "  isempty  " })
        {
            Assert.Equal(isEmpty, Matches(row, field, op));
        }

        foreach (string op in new[] { "IsNotEmpty", "NotEmpty", "IsNotNull", "ISNOTNULL" })
        {
            Assert.Equal(!isEmpty, Matches(row, field, op));
        }
    }

    [Fact]
    public void MissingAndBlankValuesAreEmpty()
    {
        var row = new TickerRow { Symbol = "X", Sector = "", Notes = "   ", Reminder = null, Tag = null, TrailingPE = null, IsLong = null, LastUpdatedUtc = null };

        foreach (string field in new[] { "Sector", "Notes", "Reminder", "Tag", "tag", "TrailingPE", "Trailing P/E", "IsLong", "LastUpdatedUtc" })
        {
            AssertEmptiness(row, field, isEmpty: true);
        }

        AssertEmptiness(new TickerRow { Symbol = "X", Tag = "  " }, "Tag", isEmpty: true);
    }

    [Fact]
    public void ZeroFalseAndTextAreValues()
    {
        var row = new TickerRow
        {
            Symbol = "X",
            // The row has a bar, so its zero volume and change were measured.
            Open = 1m,
            High = 1m,
            Low = 1m,
            Close = 1m,
            Volume = 0,
            ChangePercent = 0d,
            Beta = 0m,
            RsRating = 0,
            IsLong = false,
            Notes = "x",
            Tag = "AI",
            MetadataLastUpdated = new DateTime(2026, 1, 1)
        };

        foreach (string field in new[] { "Beta", "Volume", "ChangePercent", "RsRating", "IsLong", "Notes", "Tag", "MetadataLastUpdated" })
        {
            AssertEmptiness(row, field, isEmpty: false);
        }
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ANonFiniteNumberIsEmpty(double value)
    {
        AssertEmptiness(new TickerRow { Symbol = "X", ChangePercent = value }, "ChangePercent", isEmpty: true);
    }

    [Fact]
    public void AUnaryOperatorIgnoresTheValueAndNeverMatchesAsAFieldComparison()
    {
        var row = new TickerRow { Symbol = "X", Notes = null, Sector = "Tech" };

        Assert.True(Matches(row, "Notes", "IsEmpty", "false"));
        Assert.False(Matches(row, "Notes", "IsEmpty", "Sector", compareToField: true));
        Assert.False(Matches(row, "Sector", "IsNotEmpty", "Notes", compareToField: true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TheValidatorAcceptsABlankUnaryValue(string? value)
    {
        Assert.Null(FilterRuleValidator.Validate(Rule("Close", "IsEmpty", value!)));
        Assert.Null(FilterRuleValidator.Validate(Rule("Tag", "NotEmpty", value!)));
    }

    // ---- StartsWith / EndsWith -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("StartsWith", "acme", true)]
    [InlineData("^=", "ACME ", true)]
    [InlineData("StartsWith", " Acme", false)]
    [InlineData("EndsWith", " Inc", true)]
    [InlineData("$=", "inc", true)]
    [InlineData("EndsWith", "Inc ", false)]
    [InlineData("StartsWith", "Inc", false)]
    [InlineData("StartsWith", "", false)]
    [InlineData("EndsWith", "   ", false)]
    public void ATextPatternIsUsedAsTyped(string op, string pattern, bool expected)
    {
        Assert.Equal(expected, Matches(new TickerRow { Symbol = "X", Name = "Acme Inc" }, "Name", op, pattern));
    }

    [Fact]
    public void TheSpaceOfAPatternMustBeInTheText()
    {
        Assert.False(Matches(new TickerRow { Symbol = "X", Name = "AcmeInc" }, "Name", "EndsWith", " Inc"));
    }

    [Theory]
    [InlineData("StartsWith", "cl", true)]
    [InlineData("StartsWith", "  Big ", true)]
    [InlineData("StartsWith", "Data", false)]
    [InlineData("StartsWith", "AI, C", false)]
    [InlineData("EndsWith", "data", true)]
    [InlineData("EndsWith", "I", true)]
    [InlineData("EndsWith", "Big", false)]
    [InlineData("StartsWith", " ", false)]
    public void ATagPatternIsMatchedAgainstEachToken(string op, string pattern, bool expected)
    {
        Assert.Equal(expected, Matches(new TickerRow { Symbol = "X", Tag = "AI, Cloud; Big Data" }, "Tag", op, pattern));
    }

    [Fact]
    public void AMissingValueHasNoPrefixOrSuffix()
    {
        var row = new TickerRow { Symbol = "X", Notes = null, Tag = null };

        Assert.False(Matches(row, "Notes", "StartsWith", "a"));
        Assert.False(Matches(row, "Tag", "EndsWith", "a"));
    }

    [Fact]
    public void AFieldComparisonTakesThePatternFromTheOtherField()
    {
        var row = new TickerRow { Symbol = "X", Name = "Tech Holdings", Sector = "tech", Industry = "Holdings", Notes = null, Tag = "Technology" };

        Assert.True(Matches(row, "Name", "StartsWith", "Sector", compareToField: true));
        Assert.True(Matches(row, "Name", "EndsWith", "Industry", compareToField: true));
        Assert.True(Matches(row, "Tag", "StartsWith", "Sector", compareToField: true));
        Assert.False(Matches(row, "Name", "StartsWith", "Notes", compareToField: true));
        Assert.Null(FilterRuleValidator.Validate(Rule("Name", "StartsWith", "Sector", compareToField: true)));
    }

    [Fact]
    public void ANumericFieldHasNoPrefixOrSuffixOperator()
    {
        Assert.False(Matches(new TickerRow { Symbol = "X", Close = 100m }, "Close", "StartsWith", "1"));
    }

    // ---- Between / NotBetween --------------------------------------------------------------------------------------------------------

    private static FilterRule Range(string field, string op, string? minimum, string? maximum, bool compareToField = false)
        => new() { Field = field, Operator = op, Value = minimum!, SecondaryValue = maximum, IsCompareToField = compareToField };

    private static (bool Between, bool NotBetween) Ranges(IFilterableSymbol row, string field, string? minimum, string? maximum, bool compareToField = false)
        => (FilterRuleEvaluator.EvaluateRule(row, Range(field, "Between", minimum, maximum, compareToField)),
            FilterRuleEvaluator.EvaluateRule(row, Range(field, " notbetween ", minimum, maximum, compareToField)));

    [Theory]
    [InlineData("99.99", false)]
    [InlineData("100", true)]
    [InlineData("150", true)]
    [InlineData("200", true)]
    [InlineData("200.01", false)]
    public void BothBoundsAreInclusive(string close, bool inside)
    {
        var row = new TickerRow { Symbol = "X", Close = decimal.Parse(close, System.Globalization.CultureInfo.InvariantCulture) };

        Assert.Equal((inside, !inside), Ranges(row, "Close", "100", "200"));
    }

    [Fact]
    public void EqualBoundsMatchThatValueAlone()
    {
        Assert.Equal((true, false), Ranges(new TickerRow { Symbol = "X", Close = 5m }, "Close", "5", "5"));
    }

    [Theory]
    [InlineData("200", "100", false)]
    [InlineData(null, "100", false)]
    [InlineData("100", null, false)]
    [InlineData("a", "100", false)]
    [InlineData("1", "2", true)]
    public void UnusableBoundsOrAFieldComparisonMatchNeitherOperator(string? minimum, string? maximum, bool compareToField)
    {
        Assert.Equal((false, false), Ranges(new TickerRow { Symbol = "X", Close = 150m }, "Close", minimum, maximum, compareToField));
    }

    [Fact]
    public void AMissingNumberMatchesNeitherOperator()
    {
        var row = new TickerRow { Symbol = "X", TrailingPE = null, ChangePercent = double.NaN };

        Assert.Equal((false, false), Ranges(row, "TrailingPE", "0", "10"));
        Assert.Equal((false, false), Ranges(row, "ChangePercent", "0", "10"));
    }

    private sealed class CustomRow : IFilterableSymbol
    {
        public string Symbol => "X";

        public string? Tag => null;

        public object? GetPropertyValue(string propertyName) => propertyName == "Custom" ? 5m : null;
    }

    [Fact]
    public void AnUnknownFieldIsReadAsANumberByARangeAndAsTextByAList()
    {
        Assert.Equal((true, false), Ranges(new CustomRow(), "Custom", "1", "10"));
        Assert.True(FilterRuleEvaluator.EvaluateRule(new CustomRow(), Rule("Custom", "In", "4, 5")));
    }

    // ---- In / NotIn ------------------------------------------------------------------------------------------------------------------

    private static (bool In, bool NotIn) Lists(TickerRow row, string field, string list, bool compareToField = false)
        => (Matches(row, field, "In", list, compareToField), Matches(row, field, "notin", list, compareToField));

    [Theory]
    [InlineData("Tech, Energy", true)]
    [InlineData("energy;  TECH ", true)]
    [InlineData(" ,Tech,; ", true)]
    [InlineData("Tec, Energy", false)]
    [InlineData("Technology", false)]
    public void ATextFieldMustEqualOneEntry(string list, bool matched)
    {
        Assert.Equal((matched, !matched), Lists(new TickerRow { Symbol = "X", Sector = "Tech" }, "Sector", list));
    }

    [Theory]
    [InlineData("Cloud, Oil", true)]
    [InlineData("ai", true)]
    [InlineData("Clou", false)]
    [InlineData("Oil; Gas", false)]
    public void ATagMatchesWhenAnyTokenIsListed(string list, bool matched)
    {
        Assert.Equal((matched, !matched), Lists(new TickerRow { Symbol = "X", Tag = "AI; Cloud" }, "Tag", list));
    }

    [Fact]
    public void AMissingOrBlankTagMatchesNeitherListOperatorJustLikeOtherMissingText()
    {
        var nullRow = new TickerRow { Symbol = "X", Tag = null, Notes = null };
        var blankRow = new TickerRow { Symbol = "X", Tag = "   ", Notes = "" };

        Assert.Equal((false, false), Lists(nullRow, "Tag", "AI, Cloud"));
        Assert.Equal((false, false), Lists(nullRow, "Notes", "AI, Cloud"));
        Assert.Equal((false, false), Lists(blankRow, "Tag", "AI, Cloud"));
        Assert.Equal((false, false), Lists(blankRow, "Notes", "AI, Cloud"));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(" , ; ", false)]
    [InlineData("Industry", true)]
    public void AnEmptyListOrAFieldComparisonMatchesNeitherOperator(string list, bool compareToField)
    {
        var row = new TickerRow { Symbol = "X", Sector = "Tech", Industry = "Tech", Tag = "AI" };

        Assert.Equal((false, false), Lists(row, "Sector", list, compareToField));
        Assert.Equal((false, false), Lists(row, "Tag", list, compareToField));
    }

    [Fact]
    public void RangeAndListOperatorsBelongToTheirFieldKinds()
    {
        Assert.True(FilterOperatorCatalog.IsExtendedOperator("Between", FilterFieldKind.Numeric));
        Assert.False(FilterOperatorCatalog.IsExtendedOperator("Between", FilterFieldKind.Text));
        Assert.True(FilterOperatorCatalog.IsExtendedOperator("NotIn", FilterFieldKind.Tag));
        Assert.False(FilterOperatorCatalog.IsExtendedOperator("In", FilterFieldKind.Numeric));
        Assert.All(new[] { "In", " notin ", "Between", "IsEmpty" }, op => Assert.False(FilterOperatorCatalog.SupportsFieldComparison(op), op));
        Assert.All(new[] { "==", "*=", ">", "StartsWith" }, op => Assert.True(FilterOperatorCatalog.SupportsFieldComparison(op), op));
    }

    [Fact]
    public void RangeAndListBoundaryRulesPassTheValidator()
    {
        Assert.Null(FilterRuleValidator.Validate(Range("Close", "Between", "5", "5")));
        Assert.Null(FilterRuleValidator.Validate(Range("Close", "NotBetween", "-1.5", "1e3")));
        Assert.Null(FilterRuleValidator.Validate(Rule("Tag", "In", "AI;")));
    }

    // ---- the rule model --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void CloneCarriesEveryProperty()
    {
        var rule = new FilterRule { Field = "Close", Operator = "Between", Value = "1", SecondaryValue = "2", IsCompareToField = true, CompareMode = "Indicator" };

        FilterRule copy = rule.Clone();

        Assert.NotSame(rule, copy);
        Assert.All(typeof(FilterRule).GetProperties(), property => Assert.Equal(property.GetValue(rule), property.GetValue(copy)));
    }

    [Fact]
    public void TheUpperBoundIsPersistedOnlyWhenThereIsOne()
    {
        Assert.DoesNotContain("SecondaryValue", JsonSerializer.Serialize(new FilterRule()));
        string json = JsonSerializer.Serialize(new FilterRule { Operator = "Between", Value = "1", SecondaryValue = "2" });

        Assert.Equal("2", JsonSerializer.Deserialize<FilterRule>(json)!.SecondaryValue);
        Assert.Null(JsonSerializer.Deserialize<FilterRule>("""{"Field":"Close","Operator":">","Value":"1"}""")!.SecondaryValue);
    }

    // ---- validator reasons -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("NoSuchColumn", ">", "1", false, FilterRuleProblemReason.UnknownField)]
    [InlineData("Close", "StartsWith", "1", false, FilterRuleProblemReason.OperatorNotValid)]
    [InlineData("Close", ">", "abc", false, FilterRuleProblemReason.ValueNotNumber)]
    [InlineData("Close", ">", "NoSuchColumn", true, FilterRuleProblemReason.TargetFieldUnknown)]
    [InlineData("Name", "StartsWith", "Close", true, FilterRuleProblemReason.TargetFieldKindMismatch)]
    [InlineData("Name", "StartsWith", "", false, FilterRuleProblemReason.EmptyPattern)]
    [InlineData("Tag", "$=", "  ", false, FilterRuleProblemReason.EmptyPattern)]
    [InlineData("Name", "IsEmpty", "Sector", true, FilterRuleProblemReason.UnaryCompareNotAllowed)]
    [InlineData("Tag", "IsEmpty", "false", false, FilterRuleProblemReason.UnaryValueMustBeEmpty)]
    [InlineData("Close", "Between", "Open", true, FilterRuleProblemReason.BetweenCompareNotAllowed)]
    [InlineData("Close", "Between", "1", false, FilterRuleProblemReason.BetweenBoundsInvalid)]
    [InlineData("Name", "Between", "1", false, FilterRuleProblemReason.OperatorNotValid)]
    [InlineData("Close", "In", "1", false, FilterRuleProblemReason.OperatorNotValid)]
    [InlineData("Name", "In", "Sector", true, FilterRuleProblemReason.InCompareNotAllowed)]
    [InlineData("Name", "In", "", false, FilterRuleProblemReason.InListEmpty)]
    [InlineData("Tag", "NotIn", " ; ", false, FilterRuleProblemReason.InListEmpty)]
    public void EveryProblemStatesItsReason(string field, string op, string value, bool compareToField, FilterRuleProblemReason reason)
    {
        FilterRuleProblem? problem = FilterRuleValidator.Validate(Rule(field, op, value, compareToField));

        Assert.NotNull(problem);
        Assert.Equal(reason, problem.Reason);
    }

    // ---- catalog ---------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("IsEmpty", FilterOperatorArity.Unary)]
    [InlineData(" isnotnull ", FilterOperatorArity.Unary)]
    [InlineData("Between", FilterOperatorArity.Range)]
    [InlineData("StartsWith", FilterOperatorArity.Binary)]
    [InlineData("==", FilterOperatorArity.Binary)]
    [InlineData("BOGUS", FilterOperatorArity.Binary)]
    [InlineData(null, FilterOperatorArity.Binary)]
    public void ArityFollowsTheSpelling(string? op, FilterOperatorArity expected)
    {
        Assert.Equal(expected, FilterOperatorCatalog.GetArity(op));
    }

    [Fact]
    public void BinaryEditorOperatorsAreTheEditorOperatorsWithoutTheUnaryOnes()
    {
        Assert.Equal(new[] { "==", "!=", ">", ">=", "<", "<=" }, FilterOperatorCatalog.BinaryEditorOperatorsFor(FilterFieldKind.Numeric));
        Assert.Equal(new[] { "*=", "!*=", "==", "!=", "StartsWith", "EndsWith" }, FilterOperatorCatalog.BinaryEditorOperatorsFor(FilterFieldKind.Text));
        Assert.Equal(new[] { "*=", "!*=", "==", "!=", "StartsWith", "EndsWith" }, FilterOperatorCatalog.BinaryEditorOperatorsFor(FilterFieldKind.Tag));
        Assert.Same(FilterOperatorCatalog.BinaryEditorOperatorsFor(FilterFieldKind.Tag), FilterOperatorCatalog.BinaryEditorOperatorsFor(FilterFieldKind.Tag));
    }
}
