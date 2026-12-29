using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services.Watchlist;

/// <summary>The operator family a ticker field belongs to, as <see cref="FilterRuleEvaluator"/> evaluates it.</summary>
public enum FilterFieldKind
{
    /// <summary>The field holds a number (decimal, double, float, int, long): ordering and equality operators.</summary>
    Numeric,

    /// <summary>The field holds text, a flag or a date-time (compared through its text): contains and equality operators.</summary>
    Text,

    /// <summary>The Tag field: comma- or semicolon-separated tokens, contains and equality operators.</summary>
    Tag,
}

/// <summary>Which part of a <see cref="FilterRule"/> a <see cref="FilterRuleProblem"/> is about.</summary>
public enum FilterRuleProblemPart
{
    Field,
    Operator,
    Value,
    Ancestry,
}

/// <summary>The specific cause of a <see cref="FilterRuleProblem"/>, for callers that show their own message.</summary>
public enum FilterRuleProblemReason
{
    UnknownField,
    OperatorNotValid,
    ValueNotNumber,
    TargetFieldUnknown,
    TargetFieldKindMismatch,
    EmptyPattern,
    UnaryCompareNotAllowed,
    UnaryValueMustBeEmpty,
    BetweenCompareNotAllowed,
    BetweenBoundsInvalid,
    InCompareNotAllowed,
    InListEmpty,
    NullRule,
    InvalidAncestry,
}

/// <summary>Why a rule cannot be evaluated meaningfully.</summary>
public sealed record FilterRuleProblem(FilterRuleProblemPart Part, string Message, FilterRuleProblemReason? Reason = null);

/// <summary>The first saved rule refused in stored order, or a structural refusal with no rule index. Display fields are bounded.</summary>
public sealed record SavedFilterRefusal(Guid FilterId, string FilterName, int RuleIndex, string Field, string Operator,
    string Value, FilterRuleProblemPart Part, FilterRuleProblemReason Reason)
{
    public string Describe() => Part == FilterRuleProblemPart.Ancestry
        ? $"Saved filter '{FilterName}' ({FilterId}) has invalid ancestry: {Reason}."
        : $"Saved filter '{FilterName}' ({FilterId}) refused rule index {RuleIndex}: {Part}/{Reason}.";
}

/// <summary>Why a saved rule's result can change under unified missing/whitespace semantics.</summary>
public enum FilterRuleMissingMigrationReason
{
    TagNegationOrEmpty,
    TextEmptyLiteralComparison,
    MissingAwareFieldComparison,
}

/// <summary>A saved or inline rule whose outcome can change under unified missing/whitespace evaluation.</summary>
public sealed record FilterRuleMissingMigrationWarning(int RuleIndex, string Field, string Operator, FilterRuleMissingMigrationReason Reason);

public sealed record SavedFilterAdmission(FilterSettings? Snapshot, SavedFilterRefusal? Refusal);

/// <summary>
/// Strict check of a <see cref="FilterRule"/> before it is evaluated. <see cref="FilterRuleEvaluator"/> fails closed (returns <c>false</c>)
/// on empty or unknown operators, and its <see cref="FilterRuleEvaluator.TryEvaluateRule"/> entry point returns structured rejection reasons
/// for direct callers; <see cref="FilterRuleValidator"/> validates field names, cross-field types, and value operands upfront. The operator
/// tables below are the spellings the evaluator implements for each family; <c>FilterRuleValidatorTests</c> pins every spelling to the
/// evaluator's measured behaviour, so the two cannot drift apart unnoticed.
/// </summary>
public static class FilterRuleValidator
{
    // The evaluator takes the Tag branch for exactly this field name (ignoring case).
    private static readonly string TagFieldName = nameof(TickerRow.Tag);

    // The evaluator treats these CLR types as numbers (FilterRuleEvaluator.TryGetDecimalValue); every other type is compared as text.
    private static readonly HashSet<Type> NumericTypes = new() { typeof(decimal), typeof(double), typeof(float), typeof(int), typeof(long) };

    /// <summary>
    /// Resolves <see cref="ComparisonOperator"/> enum names (case-insensitive) to their canonical symbol
    /// via <see cref="ComparisonOperatorExtensions.ToSymbolString"/>; passes other spellings through trimmed.
    /// </summary>
    public static string NormalizeOperator(string? op)
    {
        string trimmed = op?.Trim() ?? string.Empty;
        if (trimmed.Length > 0
            && char.IsLetter(trimmed[0])
            && Enum.TryParse<ComparisonOperator>(trimmed, ignoreCase: true, out ComparisonOperator parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed.ToSymbolString();
        }

        return trimmed;
    }

    /// <summary>The operator spellings (case-insensitive, surrounding spaces ignored) accepted for a field family.</summary>
    public static IReadOnlyList<string> OperatorsFor(FilterFieldKind kind) => FilterOperatorCatalog.AcceptedSpellingsFor(kind);

    /// <summary>The family of a known field or alias; false for an unknown name.</summary>
    public static bool TryGetFieldKind(string? field, out FilterFieldKind kind)
    {
        kind = FilterFieldKind.Text;
        if (!TickerRow.TryGetFieldType(field, out Type type))
        {
            return false;
        }

        kind = string.Equals(field, TagFieldName, StringComparison.OrdinalIgnoreCase)
            ? FilterFieldKind.Tag
            : NumericTypes.Contains(type) ? FilterFieldKind.Numeric : FilterFieldKind.Text;
        return true;
    }

    /// <summary>Null when the rule is meaningful; otherwise the first problem found, checked in the order field, operator, value.</summary>
    public static FilterRuleProblem? Validate(FilterRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (!TryGetFieldKind(rule.Field, out FilterFieldKind kind))
        {
            return new FilterRuleProblem(FilterRuleProblemPart.Field, $"'{rule.Field}' is not a known ticker field.", FilterRuleProblemReason.UnknownField);
        }

        string op = rule.Operator?.Trim() ?? string.Empty;
        if (!FilterOperatorCatalog.IsAcceptedOperator(op, kind))
        {
            return new FilterRuleProblem(
                FilterRuleProblemPart.Operator,
                $"Operator '{rule.Operator}' is not valid for the {kind.ToString().ToLowerInvariant()} field '{rule.Field}'. Valid: {string.Join(", ", OperatorsFor(kind))}.",
                FilterRuleProblemReason.OperatorNotValid);
        }

        switch (FilterOperatorCatalog.GetArity(op))
        {
            case FilterOperatorArity.Unary:
                return ValidateUnary(rule);
            case FilterOperatorArity.Range:
                return ValidateRange(rule);
        }

        if (FilterOperatorCatalog.IsListOperator(op))
        {
            return ValidateList(rule);
        }

        if (rule.IsCompareToField)
        {
            if (!TickerRow.TryGetFieldType(rule.Value, out Type targetType))
            {
                return new FilterRuleProblem(FilterRuleProblemPart.Value, $"'{rule.Value}' is not a known ticker field to compare with.", FilterRuleProblemReason.TargetFieldUnknown);
            }

            bool targetIsNumeric = NumericTypes.Contains(targetType);
            if (kind != FilterFieldKind.Tag && (kind == FilterFieldKind.Numeric) != targetIsNumeric)
            {
                return new FilterRuleProblem(
                    FilterRuleProblemPart.Value,
                    $"'{rule.Field}' is a {kind.ToString().ToLowerInvariant()} field and '{rule.Value}' is not; compare fields of the same kind.",
                    FilterRuleProblemReason.TargetFieldKindMismatch);
            }

            return null;
        }

        // A blank prefix or suffix would match every value, so it is refused; other blanks are part of the pattern.
        if (FilterOperatorCatalog.IsExtendedOperator(op, kind) && string.IsNullOrWhiteSpace(rule.Value))
        {
            return new FilterRuleProblem(FilterRuleProblemPart.Value, $"Operator '{rule.Operator}' needs a non-blank pattern.", FilterRuleProblemReason.EmptyPattern);
        }

        if (kind == FilterFieldKind.Numeric
            && !decimal.TryParse(rule.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
        {
            return new FilterRuleProblem(FilterRuleProblemPart.Value, $"'{rule.Value}' is not a number, but '{rule.Field}' is a numeric field.", FilterRuleProblemReason.ValueNotNumber);
        }

        return null;
    }

    /// <summary>Captures primitive state once, without altering the persisted rule or the existing editor/inline validator.</summary>
    public static SavedFilterAdmission AdmitSaved(Guid id, string? name, IReadOnlyList<FilterRule>? rules)
    {
        var snapshot = new FilterSettings { Id = id, Name = name ?? string.Empty };
        if (rules is null) return new(snapshot, null);
        for (int i = 0; i < rules.Count; i++)
        {
            FilterRule? rule = rules[i]?.Clone();
            if (rule is null)
                return Refused(i, rule, FilterRuleProblemPart.Field, FilterRuleProblemReason.NullRule);
            FilterRuleProblem? problem = Validate(rule);
            if (!rule.HasSpecifiedOperator && problem?.Part != FilterRuleProblemPart.Field)
                return Refused(i, rule, FilterRuleProblemPart.Operator, FilterRuleProblemReason.OperatorNotValid);
            if (problem?.Reason is { } reason)
                return Refused(i, rule, problem.Part, reason);
            snapshot.Rules.Add(rule);
        }
        return new(snapshot, null);

        SavedFilterAdmission Refused(int index, FilterRule? rule, FilterRuleProblemPart part, FilterRuleProblemReason reason)
            => new(null, new(id, BoundedSavedLabel(name), index, BoundedSavedLabel(rule?.Field),
                BoundedSavedLabel(rule?.HasSpecifiedOperator == true ? rule.Operator : null),
                BoundedSavedLabel(rule?.Value), part, reason));
    }

    public static SavedFilterRefusal RefuseSavedAncestry(Guid id, string? name)
        => new(id, BoundedSavedLabel(name), -1, string.Empty, string.Empty, string.Empty,
            FilterRuleProblemPart.Ancestry, FilterRuleProblemReason.InvalidAncestry);

    private static string BoundedSavedLabel(string? value)
    {
        const int maxDisplayChars = 64;
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var part = value.AsSpan(0, Math.Min(value.Length, maxDisplayChars));
        // Do not echo path-like or multiline values in notices or tool failures.
        if (part.Contains('/') || part.Contains('\\') || ContainsControl(part)) return "[hidden]";
        return value.Length <= maxDisplayChars ? value : part.ToString() + "…";
    }

    private static bool ContainsControl(ReadOnlySpan<char> part)
    {
        foreach (char c in part) if (char.IsControl(c)) return true;
        return false;
    }

    private static FilterRuleProblem? ValidateRange(FilterRule rule)
    {
        if (rule.IsCompareToField)
        {
            return new FilterRuleProblem(FilterRuleProblemPart.Value, $"Operator '{rule.Operator}' cannot compare with another field.", FilterRuleProblemReason.BetweenCompareNotAllowed);
        }

        return FilterRuleExtendedEvaluator.TryParseRange(rule, out _, out _)
            ? null
            : new FilterRuleProblem(
                FilterRuleProblemPart.Value,
                $"Operator '{rule.Operator}' needs a number in value (lower bound) and in secondaryValue (upper bound), with the lower bound not above the upper bound; got '{rule.Value}' and '{rule.SecondaryValue}'.",
                FilterRuleProblemReason.BetweenBoundsInvalid);
    }

    private static FilterRuleProblem? ValidateList(FilterRule rule)
    {
        if (rule.IsCompareToField)
        {
            return new FilterRuleProblem(FilterRuleProblemPart.Value, $"Operator '{rule.Operator}' cannot compare with another field.", FilterRuleProblemReason.InCompareNotAllowed);
        }

        return FilterRuleExtendedEvaluator.SplitList(rule.Value).Length > 0
            ? null
            : new FilterRuleProblem(FilterRuleProblemPart.Value, $"Operator '{rule.Operator}' needs at least one value, separated by ',' or ';'.", FilterRuleProblemReason.InListEmpty);
    }

    private static FilterRuleProblem? ValidateUnary(FilterRule rule)
    {
        if (rule.IsCompareToField)
        {
            return new FilterRuleProblem(FilterRuleProblemPart.Value, $"Operator '{rule.Operator}' cannot compare with another field.", FilterRuleProblemReason.UnaryCompareNotAllowed);
        }

        return string.IsNullOrWhiteSpace(rule.Value)
            ? null
            : new FilterRuleProblem(FilterRuleProblemPart.Value, $"Operator '{rule.Operator}' takes no value; leave it empty instead of '{rule.Value}'.", FilterRuleProblemReason.UnaryValueMustBeEmpty);
    }

    /// <summary>
    /// Detects rules whose result can change under unified missing/whitespace evaluation (including Tag negations/empty checks,
    /// non-Tag text comparisons against empty/whitespace literals, and field comparisons involving Tag).
    /// Non-blocking: callers emit migration warnings recommending <c>IsEmpty</c> or <c>IsNotEmpty</c>.
    /// </summary>
    public static IReadOnlyList<FilterRuleMissingMigrationWarning> FindMissingValueAffectedRules(IReadOnlyList<FilterRule>? rules)
    {
        if (rules is null || rules.Count == 0)
        {
            return Array.Empty<FilterRuleMissingMigrationWarning>();
        }

        var warnings = new List<FilterRuleMissingMigrationWarning>();
        for (int i = 0; i < rules.Count; i++)
        {
            FilterRule? rule = rules[i];
            if (rule is null || !TryGetFieldKind(rule.Field, out FilterFieldKind kind))
            {
                continue;
            }

            string canonical = FilterOperatorCatalog.ToEditorOperator(rule.Operator, kind);
            if (!FilterOperatorCatalog.IsAcceptedOperator(canonical, kind))
            {
                continue;
            }

            if (rule.IsCompareToField)
            {
                bool involvesTag = kind == FilterFieldKind.Tag || string.Equals(rule.Value?.Trim(), TagFieldName, StringComparison.OrdinalIgnoreCase);
                if (involvesTag && canonical is "==" or "!=" or "*=" or "!*=" or "StartsWith" or "EndsWith")
                {
                    warnings.Add(new FilterRuleMissingMigrationWarning(i, rule.Field, canonical, FilterRuleMissingMigrationReason.MissingAwareFieldComparison));
                }

                continue;
            }

            if (kind == FilterFieldKind.Tag && (canonical is "!=" or "!*=" or "NotIn" || (canonical is "==" or "*=" && string.IsNullOrWhiteSpace(rule.Value))))
            {
                warnings.Add(new FilterRuleMissingMigrationWarning(i, rule.Field, canonical, FilterRuleMissingMigrationReason.TagNegationOrEmpty));
                continue;
            }

            if (kind == FilterFieldKind.Text && canonical is "==" or "!=" or "*=" or "!*=" && string.IsNullOrWhiteSpace(rule.Value))
            {
                warnings.Add(new FilterRuleMissingMigrationWarning(i, rule.Field, canonical, FilterRuleMissingMigrationReason.TextEmptyLiteralComparison));
            }
        }

        return warnings;
    }
}
