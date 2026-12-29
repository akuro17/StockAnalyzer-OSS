using System;
using System.Collections.Generic;
using System.Text.Json;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services.Watchlist;
using Xunit;

namespace StockAnalyzer.Core.Tests.Watchlist;

public class FilterRuleEvaluatorTests
{
    private sealed class DummyFilterable : IFilterableSymbol
    {
        public string Symbol { get; init; } = "TEST";
        public string? Tag { get; init; }
        public Dictionary<string, object?> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);

        public object? GetPropertyValue(string propertyName)
        {
            if (string.Equals(propertyName, nameof(Symbol), StringComparison.OrdinalIgnoreCase)) return Symbol;
            if (string.Equals(propertyName, nameof(Tag), StringComparison.OrdinalIgnoreCase)) return Tag;
            return Properties.TryGetValue(propertyName, out var val) ? val : null;
        }
    }

    [Fact]
    public void Evaluate_NullItem_ReturnsFalse()
    {
        Assert.False(FilterRuleEvaluator.Evaluate(null!, new FilterSettings()));
    }

    [Fact]
    public void Evaluate_NullOrEmptySettings_ReturnsTrue()
    {
        var item = new DummyFilterable();
        Assert.True(FilterRuleEvaluator.Evaluate(item, null));
        Assert.True(FilterRuleEvaluator.Evaluate(item, new FilterSettings { Rules = new() }));
    }

    [Fact]
    public void Evaluate_AllRulesMustMatch_AndLogic()
    {
        var item = new DummyFilterable();
        item.Properties["Close"] = 100m;
        item.Properties["Volume"] = 5000L;

        var settings = new FilterSettings
        {
            Rules = new()
            {
                new FilterRule { Field = "Close", Operator = ">", Value = "50" },
                new FilterRule { Field = "Volume", Operator = ">=", Value = "1000" }
            }
        };

        Assert.True(FilterRuleEvaluator.Evaluate(item, settings));

        settings.Rules.Add(new FilterRule { Field = "Close", Operator = "<", Value = "80" });
        Assert.False(FilterRuleEvaluator.Evaluate(item, settings));
    }

    [Theory]
    [InlineData("==", "100", "100", true)]
    [InlineData("=", "100", "100", true)]
    [InlineData("Equals", "100", "100", true)]
    [InlineData("==", "100", "101", false)]
    [InlineData("!=", "100", "101", true)]
    [InlineData("NotEquals", "100", "100", false)]
    [InlineData(">", "100", "50", true)]
    [InlineData(">", "100", "100", false)]
    [InlineData("GreaterThan", "100", "99.99", true)]
    [InlineData(">=", "100", "100", true)]
    [InlineData("GreaterThanOrEqual", "100", "101", false)]
    [InlineData("<", "50", "100", true)]
    [InlineData("LessThan", "100", "100", false)]
    [InlineData("<=", "100", "100", true)]
    [InlineData("LessThanOrEqual", "100", "99", false)]
    [InlineData("UnknownOp", "100", "100", false)]
    public void NumericOperators_EvaluateCorrectly(string op, string itemVal, string ruleVal, bool expected)
    {
        var item = new DummyFilterable();
        item.Properties["Metric"] = decimal.Parse(itemVal);

        var rule = new FilterRule { Field = "Metric", Operator = op, Value = ruleVal };
        Assert.Equal(expected, FilterRuleEvaluator.EvaluateRule(item, rule));
    }

    [Theory]
    [InlineData("*=", "Technology", "Tech", true)]
    [InlineData("Contains", "Technology", "tech", true)]
    [InlineData("", "Technology", "nolo", false)]
    [InlineData("   ", "Technology", "nolo", false)]
    [InlineData("!*=", "Technology", "Bio", true)]
    [InlineData("NotContains", "Technology", "Tech", false)]
    [InlineData("!Contains", "Technology", "Tech", false)]
    [InlineData("==", "Tech", "tech", true)]
    [InlineData("=", "Tech", "tech", true)]
    [InlineData("Equals", "Tech", "Tech", true)]
    [InlineData("!=", "Tech", "Bio", true)]
    [InlineData("NotEquals", "Tech", "tech", false)]
    [InlineData("ContainsTag", "Technology", "tech", false)]
    [InlineData("UnknownOp", "Technology", "tech", false)]
    public void TextOperators_EvaluateCorrectly(string op, string itemVal, string ruleVal, bool expected)
    {
        var item = new DummyFilterable();
        item.Properties["Sector"] = itemVal;

        var rule = new FilterRule { Field = "Sector", Operator = op, Value = ruleVal };
        Assert.Equal(expected, FilterRuleEvaluator.EvaluateRule(item, rule));
    }

    [Theory]
    [InlineData("Tech, Core", "Tech", "Contains", true)]
    [InlineData("Tech, Core", "core", "*=", true)]
    [InlineData("Tech, Core", "Semiconductor", "ContainsTag", false)]
    [InlineData("Tech, Core", "Semiconductor", "!*=", true)]
    [InlineData("Tech, Core", "Tech", "NotContains", false)]
    [InlineData("Tech, Core", "Tech", "!Contains", false)]
    [InlineData("Tech", " tech ", "==", true)]
    [InlineData("Tech", "Tech", "=", true)]
    [InlineData("Tech", "Tech", "Equals", true)]
    [InlineData("Tech", "Bio", "!=", true)]
    [InlineData("Tech", "Tech", "NotEquals", false)]
    public void TagField_EvaluatesCorrectly(string tags, string ruleVal, string op, bool expected)
    {
        var item = new DummyFilterable { Tag = tags };
        var rule = new FilterRule { Field = "Tag", Operator = op, Value = ruleVal };
        Assert.Equal(expected, FilterRuleEvaluator.EvaluateRule(item, rule));
    }

    [Fact]
    public void CompareToField_Numeric_EvaluatesCorrectly()
    {
        var item = new DummyFilterable();
        item.Properties["Close"] = 120m;
        item.Properties["TargetPrice"] = 110m;

        var rule = new FilterRule
        {
            Field = "Close",
            Operator = ">",
            Value = "TargetPrice",
            IsCompareToField = true
        };

        Assert.True(FilterRuleEvaluator.EvaluateRule(item, rule));

        item.Properties["Close"] = 100m;
        Assert.False(FilterRuleEvaluator.EvaluateRule(item, rule));
    }

    [Fact]
    public void CompareToField_MissingField_ReturnsFalse()
    {
        var item = new DummyFilterable();
        item.Properties["Close"] = 120m;

        var rule = new FilterRule
        {
            Field = "Close",
            Operator = ">",
            Value = "NonExistentField",
            IsCompareToField = true
        };

        Assert.False(FilterRuleEvaluator.EvaluateRule(item, rule));
    }

    [Fact]
    public void LiteralNumeric_UnparsableValue_ReturnsFalse()
    {
        var item = new DummyFilterable();
        item.Properties["Close"] = 120m;

        var rule = new FilterRule
        {
            Field = "Close",
            Operator = ">",
            Value = "NotANumber",
            IsCompareToField = false
        };

        Assert.False(FilterRuleEvaluator.EvaluateRule(item, rule));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1e30)] // exceeds decimal.MaxValue
    public void DoubleProperty_NonFiniteOrOverflow_ReturnsFalseWithoutThrowing(double badValue)
    {
        var item = new DummyFilterable();
        item.Properties["Metric"] = badValue;
        var rule = new FilterRule { Field = "Metric", Operator = ">", Value = "0" };

        Assert.False(FilterRuleEvaluator.EvaluateRule(item, rule));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(1e30f)] // exceeds decimal.MaxValue
    public void FloatProperty_NonFiniteOrOverflow_ReturnsFalseWithoutThrowing(float badValue)
    {
        var item = new DummyFilterable();
        item.Properties["Metric"] = badValue;
        var rule = new FilterRule { Field = "Metric", Operator = "<", Value = "100" };

        Assert.False(FilterRuleEvaluator.EvaluateRule(item, rule));
    }

    private static bool Matches(IFilterableSymbol item, string field, string op, string value = "", string? secondary = null, bool compareToField = false)
        => FilterRuleEvaluator.EvaluateRule(item, new FilterRule { Field = field, Operator = op, Value = value, SecondaryValue = secondary, IsCompareToField = compareToField });

    [Fact]
    public void ASymbolWithoutPriceData_MatchesNoPriceRule_AndItsPricesAreEmpty()
    {
        var row = new TickerRow { Symbol = "X", Long = 100m, StopLossLong = 90m };

        Assert.False(Matches(row, "Long", ">", "Close", compareToField: true));
        Assert.False(Matches(row, "StopLossLong", ">", "Close", compareToField: true));
        Assert.False(Matches(row, "Close", "<", "100"));
        Assert.False(Matches(row, "close", "!=", "5"));
        Assert.False(Matches(row, "Close", "NotBetween", "55", "110"));
        Assert.False(Matches(row, "Volume", "<", "10"));
        Assert.False(Matches(row, "Change", "==", "0"));
        Assert.False(Matches(row, "Change %", "<=", "0"));
        foreach (string field in new[] { "Open", "High", "Low", "Close", "Volume", "Change", "ChangePercent" })
        {
            Assert.True(Matches(row, field, "IsEmpty"), field);
            Assert.False(Matches(row, field, "IsNotEmpty"), field);
        }
    }

    [Fact]
    public void AZeroOfASymbolWithABar_IsStillAValue()
    {
        var row = new TickerRow { Symbol = "X", Open = 100m, High = 101m, Low = 99m, Close = 100m };

        Assert.True(Matches(row, "Volume", "==", "0"));
        Assert.True(Matches(row, "Change", "==", "0"));
        Assert.True(Matches(row, "ChangePercent", "Between", "-1", "1"));
        Assert.False(Matches(row, "Volume", "IsEmpty"));
    }

    [Fact]
    public void APriceKnownWithoutABar_CountsOnItsOwn()
    {
        var row = new TickerRow { Symbol = "X", Close = 100m };

        Assert.True(Matches(row, "Close", ">", "50"));
        Assert.False(Matches(row, "Open", "<", "10"));
        Assert.False(Matches(row, "Volume", "==", "0"));
        Assert.True(Matches(row, "Open", "IsEmpty"));
    }

    [Theory]
    [InlineData("IsEmpty")]
    [InlineData("IsNotEmpty")]
    public void AUnaryOperatorOnAnUnknownField_MatchesNothing(string op)
    {
        Assert.False(Matches(new TickerRow { Symbol = "X" }, "NoSuchColumn", op));
    }

    [Theory]
    [InlineData(0, 0, 0, false)]
    [InlineData(1, 0, 0, true)]
    [InlineData(0, 1, 0, true)]
    [InlineData(0, 0, 1, true)]
    public void ARowHasABar_WhenItsOpenHighOrLowIsNotZero(int open, int high, int low, bool expected)
    {
        var row = new TickerRow { Symbol = "X", Open = open, High = high, Low = low, Volume = 500 };

        Assert.Equal(expected, FilterRuleEvaluator.HasPriceBar(row));
    }

    [Fact]
    public void ARowThatDoesNotListItsPrices_HasABar()
    {
        // A missing price is not a zero: only three zeros mean that the bars were never read.
        Assert.True(FilterRuleEvaluator.HasPriceBar(new DummyFilterable()));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ja-JP")]
    [InlineData("de-DE")]
    public void ADateIsComparedAsText_TheSameWhateverTheThreadCulture(string cultureName)
    {
        var updated = new DateTimeOffset(2026, 12, 9, 15, 4, 5, TimeSpan.Zero);
        var row = new TickerRow { Symbol = "X", LastUpdatedUtc = updated };
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(cultureName);

            // The text the GUI has always compared (its default culture is en-US).
            Assert.True(Matches(row, "LastUpdatedUtc", "StartsWith", "12/9/2026 3:04:05 PM"));
            Assert.True(Matches(row, "LastUpdatedUtc", "*=", "12/9/2026"));
            Assert.True(Matches(row, "LastUpdatedUtc", "In", "12/9/2026 3:04:05 PM +00:00"));
            Assert.False(Matches(row, "LastUpdatedUtc", "StartsWith", "2026/12/09"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("{\"Field\":\"Tag\",\"Value\":\"growth\"}")]
    [InlineData("{\"Field\":\"Tag\",\"Operator\":null,\"Value\":\"growth\"}")]
    [InlineData("{\"Field\":\"Tag\",\"Operator\":\"  \",\"Value\":\"growth\"}")]
    [InlineData("{\"Field\":\"Tag\",\"Operator\":\"42\",\"Value\":\"growth\"}")]
    [InlineData("{\"Field\":\"Tag\",\"Operator\":\"typo\",\"Value\":\"growth\"}")]
    public void SavedAdmissionAndDirectEvaluatorValidateExplicitOperators(string json)
    {
        var rule = JsonSerializer.Deserialize<FilterRule>(json)!;
        bool hasExplicitOp = json.Contains("Operator", StringComparison.Ordinal);
        var item = new DummyFilterable { Tag = "Growth" };
        // Omitted JSON "Operator" uses the C# property default "Contains", which evaluates cleanly while AdmitSaved rejects missing Operator.
        Assert.Equal(!hasExplicitOp, FilterRuleEvaluator.EvaluateRule(item, rule));
        Assert.Equal(!hasExplicitOp, FilterRuleEvaluator.TryEvaluateRule(item, rule, out bool matched, out FilterRuleProblem? problem));
        if (hasExplicitOp)
        {
            Assert.False(matched);
            Assert.NotNull(problem);
            Assert.Equal(FilterRuleProblemPart.Operator, problem!.Part);
            Assert.Equal(FilterRuleProblemReason.OperatorNotValid, problem.Reason);
        }
        else
        {
            Assert.True(matched);
            Assert.Null(problem);
            Assert.Equal("Contains", rule.Operator); // Observable default and serialization remain intact.
        }

        var outcome = FilterRuleValidator.AdmitSaved(Guid.NewGuid(), "Saved", new[] { rule });
        Assert.Null(outcome.Snapshot);
        Assert.Equal(0, outcome.Refusal!.RuleIndex);
        Assert.Equal(FilterRuleProblemReason.OperatorNotValid, outcome.Refusal.Reason);
        Assert.Equal(FilterRuleProblemPart.Operator, outcome.Refusal.Part);
    }

    [Theory]
    [InlineData("Sector", "BOGUS", "Tech", FilterFieldKind.Text)]
    [InlineData("Sector", "", "Tech", FilterFieldKind.Text)]
    [InlineData("Sector", "ContainsTag", "Tech", FilterFieldKind.Text)]
    [InlineData("Tag", "BOGUS", "AI", FilterFieldKind.Tag)]
    [InlineData("Tag", ">", "AI", FilterFieldKind.Tag)]
    [InlineData("Close", "Contains", "100", FilterFieldKind.Numeric)]
    [InlineData("Close", "BOGUS", "100", FilterFieldKind.Numeric)]
    public void TryEvaluateRule_RejectsInvalidOperatorsWithAllowedList(string field, string op, string value, FilterFieldKind expectedKind)
    {
        var row = new TickerRow { Symbol = "X", Close = 100m, Sector = "Technology", Tag = "AI" };
        var rule = new FilterRule { Field = field, Operator = op, Value = value };

        bool ok = FilterRuleEvaluator.TryEvaluateRule(row, rule, out bool matched, out FilterRuleProblem? problem);

        Assert.False(ok);
        Assert.False(matched);
        Assert.NotNull(problem);
        Assert.Equal(FilterRuleProblemPart.Operator, problem!.Part);
        Assert.Equal(FilterRuleProblemReason.OperatorNotValid, problem.Reason);
        foreach (string allowed in FilterOperatorCatalog.AcceptedSpellingsFor(expectedKind))
        {
            Assert.Contains(allowed, problem.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TryEvaluate_NullInputsAndMaskedLaterInvalidOperator_FailClosedWithReason()
    {
        var row = new TickerRow { Symbol = "X", Close = 100m, Sector = "Technology", Tag = "AI" };

        Assert.False(FilterRuleEvaluator.TryEvaluateRule(null, new FilterRule(), out bool m1, out FilterRuleProblem? p1));
        Assert.False(m1);
        Assert.Equal(FilterRuleProblemReason.NullRule, p1!.Reason);

        Assert.False(FilterRuleEvaluator.TryEvaluateRule(row, null, out bool m2, out FilterRuleProblem? p2));
        Assert.False(m2);
        Assert.Equal(FilterRuleProblemReason.NullRule, p2!.Reason);

        Assert.False(FilterRuleEvaluator.TryEvaluate(null, new FilterSettings(), out bool m3, out FilterRuleProblem? p3));
        Assert.False(m3);
        Assert.Equal(FilterRuleProblemReason.NullRule, p3!.Reason);

        // Rule 0 returns false for row, yet Rule 1's invalid operator must still be rejected rather than masked.
        var settings = new FilterSettings
        {
            Rules = new()
            {
                new FilterRule { Field = "Close", Operator = ">", Value = "999" },
                new FilterRule { Field = "Sector", Operator = "BOGUS", Value = "Tech" }
            }
        };
        Assert.False(FilterRuleEvaluator.TryEvaluate(row, settings, out bool m4, out FilterRuleProblem? p4));
        Assert.False(m4);
        Assert.Equal(FilterRuleProblemPart.Operator, p4!.Part);
        Assert.Equal(FilterRuleProblemReason.OperatorNotValid, p4.Reason);
    }

    [Theory]
    [InlineData("Tag", " cOnTaInStAg ", "growth")]
    [InlineData("Sector", " CoNtAiNs ", "Tech")]
    [InlineData("Close", " GreaterThanOrEqual ", "100")]
    public void SavedAdmissionPreservesAllowedSpellingAndSnapshotsRules(string field, string op, string value)
    {
        var row = new DummyFilterable { Tag = "Growth" };
        row.Properties["Close"] = 100m;
        row.Properties["Sector"] = "Technology";
        var rule = new FilterRule { Field = field, Operator = op, Value = value };
        var outcome = FilterRuleValidator.AdmitSaved(Guid.NewGuid(), "Saved", new[] { rule });
        Assert.Null(outcome.Refusal);
        Assert.True(FilterRuleEvaluator.Evaluate(row, outcome.Snapshot));
        rule.Operator = "now invalid";
        rule.Value = "different";
        Assert.Equal(op, Assert.Single(outcome.Snapshot!.Rules).Operator);
        Assert.True(FilterRuleEvaluator.Evaluate(row, outcome.Snapshot));
    }

    [Fact]
    public void SavedAdmissionReportsFirstRuleAndFieldBeforeOtherProblems()
    {
        var first = new FilterRule { Field = "Unknown", Operator = "bad", Value = "bad" };
        var result = FilterRuleValidator.AdmitSaved(Guid.NewGuid(), "Saved", new[] { first, null! });
        Assert.Equal((0, FilterRuleProblemPart.Field, FilterRuleProblemReason.UnknownField),
            (result.Refusal!.RuleIndex, result.Refusal.Part, result.Refusal.Reason));
        Assert.Equal(FilterRuleProblemReason.NullRule, FilterRuleValidator.AdmitSaved(Guid.NewGuid(), "Saved", new FilterRule[] { null! }).Refusal!.Reason);
        Assert.Empty(FilterRuleValidator.AdmitSaved(Guid.NewGuid(), "Saved", null).Snapshot!.Rules);
    }

    [Theory]
    [InlineData(null, "==")]
    [InlineData(null, "!=")]
    [InlineData(null, "*=")]
    [InlineData(null, "!*=")]
    [InlineData(null, "NotContains")]
    [InlineData(null, "NotIn")]
    [InlineData("", "==")]
    [InlineData("", "!=")]
    [InlineData("", "!*=")]
    [InlineData("   ", "!=")]
    [InlineData("   ", "NotIn")]
    public void MissingAndBlankTag_MatchesNoComparisonOperator(string? tag, string op)
    {
        var row = new TickerRow { Symbol = "X", Tag = tag };
        Assert.False(Matches(row, "Tag", op, ""));
        Assert.False(Matches(row, "Tag", op, "zzz"));
        Assert.True(Matches(row, "Tag", "IsEmpty"));
        Assert.False(Matches(row, "Tag", "IsNotEmpty"));
    }

    [Theory]
    [InlineData(null, "==")]
    [InlineData(null, "!=")]
    [InlineData(null, "!*=")]
    [InlineData("", "==")]
    [InlineData("", "!=")]
    [InlineData("   ", "!=")]
    [InlineData("   ", "NotIn")]
    public void MissingAndBlankText_MatchesNoComparisonOperator(string? sector, string op)
    {
        var row = new TickerRow { Symbol = "X", Sector = sector };
        Assert.False(Matches(row, "Sector", op, ""));
        Assert.False(Matches(row, "Sector", op, "zzz"));
        Assert.True(Matches(row, "Sector", "IsEmpty"));
        Assert.False(Matches(row, "Sector", "IsNotEmpty"));
    }

    [Fact]
    public void NonMissingTextOrTag_CanStillCompareAgainstEmptyLiteralWithNegation()
    {
        var row = new TickerRow { Symbol = "X", Sector = "Technology", Tag = "AI" };
        Assert.True(Matches(row, "Sector", "!=", ""));
        Assert.False(Matches(row, "Sector", "==", ""));
        Assert.True(Matches(row, "Tag", "!=", ""));
        Assert.False(Matches(row, "Tag", "==", ""));
    }

    [Fact]
    public void CompareToField_MissingRightOperandOrTag_ReturnsFalse()
    {
        var row = new TickerRow { Symbol = "X", Tag = null, Sector = "Technology", Notes = null, Reminder = "   " };
        Assert.False(Matches(row, "Tag", "==", "Notes", compareToField: true));
        Assert.False(Matches(row, "Tag", "!=", "Sector", compareToField: true));
        Assert.False(Matches(row, "Sector", "==", "Notes", compareToField: true));
        Assert.False(Matches(row, "Sector", "!=", "Reminder", compareToField: true));
    }

    [Fact]
    public void TryGetPropertyValue_And_TryEvaluateRuleWithDiagnostics_DistinguishMissingReasons()
    {
        var noBarRow = new TickerRow { Symbol = "X", Tag = null, Sector = "   ", Notes = null, ChangePercent = double.NaN };
        Assert.False(FilterRuleEvaluator.TryGetPropertyValue(null, "Close", out _, out FilterRuleMissingReason nullItem));
        Assert.Equal(FilterRuleMissingReason.NullItem, nullItem);

        Assert.False(FilterRuleEvaluator.TryGetPropertyValue(noBarRow, "NoSuchCol", out _, out FilterRuleMissingReason unknown));
        Assert.Equal(FilterRuleMissingReason.UnknownOrUnreadableField, unknown);

        Assert.False(FilterRuleEvaluator.TryGetPropertyValue(noBarRow, "Close", out _, out FilterRuleMissingReason unfilled));
        Assert.Equal(FilterRuleMissingReason.UnfilledPriceBar, unfilled);

        Assert.False(FilterRuleEvaluator.TryGetPropertyValue(noBarRow, "Notes", out _, out FilterRuleMissingReason nullVal));
        Assert.Equal(FilterRuleMissingReason.NullValue, nullVal);

        Assert.False(FilterRuleEvaluator.TryGetPropertyValue(noBarRow, "Sector", out _, out FilterRuleMissingReason whitespace));
        Assert.Equal(FilterRuleMissingReason.WhitespaceText, whitespace);

        Assert.False(FilterRuleEvaluator.TryGetPropertyValue(noBarRow, "ChangePercent", out _, out FilterRuleMissingReason nonFinite));
        Assert.Equal(FilterRuleMissingReason.NonFiniteNumber, nonFinite);

        Assert.True(FilterRuleEvaluator.TryEvaluateRuleWithDiagnostics(
            noBarRow,
            new FilterRule { Field = "Tag", Operator = "!=", Value = "zzz" },
            out bool mTag,
            out FilterRuleProblem? pTag,
            out FilterRuleMissingReason rTag));
        Assert.False(mTag);
        Assert.Null(pTag);
        Assert.Equal(FilterRuleMissingReason.NullValue, rTag);

        var rowWithSector = new TickerRow { Symbol = "X", Sector = "Technology", Notes = null };
        Assert.True(FilterRuleEvaluator.TryEvaluateRuleWithDiagnostics(
            rowWithSector,
            new FilterRule { Field = "Sector", Operator = "!=", Value = "Notes", IsCompareToField = true },
            out bool mCmp,
            out FilterRuleProblem? pCmp,
            out FilterRuleMissingReason rCmp));
        Assert.False(mCmp);
        Assert.Null(pCmp);
        Assert.Equal(FilterRuleMissingReason.MissingCompareTarget, rCmp);

        // Unary IsEmpty matches and reports None rather than a missing-operand failure.
        Assert.True(FilterRuleEvaluator.TryEvaluateRuleWithDiagnostics(
            noBarRow,
            new FilterRule { Field = "Tag", Operator = "IsEmpty" },
            out bool mUnary,
            out FilterRuleProblem? pUnary,
            out FilterRuleMissingReason rUnary));
        Assert.True(mUnary);
        Assert.Null(pUnary);
        Assert.Equal(FilterRuleMissingReason.None, rUnary);
    }

    [Fact]
    public void FindMissingValueAffectedRules_DetectsTagAndNonTagEmptyStringAndFieldRules()
    {
        var rules = new[]
        {
            new FilterRule { Field = "Tag", Operator = "NotContains", Value = "AI" },
            new FilterRule { Field = "Sector", Operator = "==", Value = "" },
            new FilterRule { Field = "Name", Operator = "!=", Value = "   " },
            new FilterRule { Field = "Tag", Operator = "==", Value = "Notes", IsCompareToField = true },
            new FilterRule { Field = "Sector", Operator = "IsEmpty", Value = "" },
            new FilterRule { Field = "Close", Operator = ">", Value = "100" },
        };

        var warnings = FilterRuleValidator.FindMissingValueAffectedRules(rules);

        Assert.Equal(4, warnings.Count);
        Assert.Equal((0, "Tag", "!*=", FilterRuleMissingMigrationReason.TagNegationOrEmpty),
            (warnings[0].RuleIndex, warnings[0].Field, warnings[0].Operator, warnings[0].Reason));
        Assert.Equal((1, "Sector", "==", FilterRuleMissingMigrationReason.TextEmptyLiteralComparison),
            (warnings[1].RuleIndex, warnings[1].Field, warnings[1].Operator, warnings[1].Reason));
        Assert.Equal((2, "Name", "!=", FilterRuleMissingMigrationReason.TextEmptyLiteralComparison),
            (warnings[2].RuleIndex, warnings[2].Field, warnings[2].Operator, warnings[2].Reason));
        Assert.Equal((3, "Tag", "==", FilterRuleMissingMigrationReason.MissingAwareFieldComparison),
            (warnings[3].RuleIndex, warnings[3].Field, warnings[3].Operator, warnings[3].Reason));
    }

    private sealed class TagPropertyOnlyFilterable(string? tag, string? sector = null) : IFilterableSymbol
    {
        public string Symbol => "CUSTOM";
        public string? Tag => tag;
        public object? GetPropertyValue(string propertyName)
            => string.Equals(propertyName, "Sector", StringComparison.OrdinalIgnoreCase) ? sector : null;
    }

    [Fact]
    public void TryGetPropertyValue_ReadsInterfaceTagPropertyCaseInsensitively()
    {
        var populated = new TagPropertyOnlyFilterable("AI, Cloud", "AI, Cloud");
        Assert.True(FilterRuleEvaluator.TryGetPropertyValue(populated, "tag", out object? val, out FilterRuleMissingReason reason));
        Assert.Equal("AI, Cloud", val);
        Assert.Equal(FilterRuleMissingReason.None, reason);
        Assert.True(Matches(populated, "Sector", "==", "tag", compareToField: true));

        var missing = new TagPropertyOnlyFilterable(null, "Tech");
        Assert.False(FilterRuleEvaluator.TryGetPropertyValue(missing, "tag", out _, out FilterRuleMissingReason missingReason));
        Assert.Equal(FilterRuleMissingReason.NullValue, missingReason);
        Assert.True(FilterRuleEvaluator.TryEvaluateRuleWithDiagnostics(
            missing,
            new FilterRule { Field = "tag", Operator = "!=", Value = "AI" },
            out bool matched,
            out FilterRuleProblem? problem,
            out FilterRuleMissingReason evalReason));
        Assert.False(matched);
        Assert.Null(problem);
        Assert.Equal(FilterRuleMissingReason.NullValue, evalReason);
    }

}
