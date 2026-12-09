using System;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services.Watchlist;

/// <summary>
/// Evaluates the filter operators listed by <see cref="FilterOperatorCatalog.IsExtendedOperator"/>.
/// <see cref="FilterRuleEvaluator.EvaluateRule"/> asks here first and keeps its own paths for every other spelling.
/// </summary>
public static class FilterRuleExtendedEvaluator
{
    private static readonly char[] ValueSeparators = { ',', ';' };

    /// <summary>
    /// Returns false when the rule's operator is not an extended one, leaving the rule to the caller.
    /// Returns true when it is, with the outcome in <paramref name="result"/>.
    /// </summary>
    public static bool TryEvaluate(IFilterableSymbol? item, FilterRule? rule, out bool result)
    {
        result = false;
        if (item == null || rule == null)
        {
            return false;
        }

        // Saved filters stay lenient: an unknown field is read as Text, except by a range operator, which only a number can satisfy.
        bool isKnownField = FilterRuleValidator.TryGetFieldKind(rule.Field, out FilterFieldKind kind);
        if (!isKnownField && FilterOperatorCatalog.GetArity(rule.Operator) == FilterOperatorArity.Range)
        {
            kind = FilterFieldKind.Numeric;
        }

        if (!FilterOperatorCatalog.IsExtendedOperator(rule.Operator, kind))
        {
            return false;
        }

        string canonical = FilterOperatorCatalog.ToEditorOperator(rule.Operator, kind);
        object? value = kind == FilterFieldKind.Tag ? item.Tag : FilterRuleEvaluator.GetPropertyValue(item, rule.Field);

        result = FilterOperatorCatalog.GetArity(canonical) switch
        {
            // A column that does not exist is not "empty": it matches nothing, as with every other operator.
            FilterOperatorArity.Unary => (isKnownField || value is not null) && EvaluateUnary(value, rule, canonical),
            FilterOperatorArity.Range => EvaluateRange(value, rule, canonical),
            _ when FilterOperatorCatalog.IsListOperator(canonical) => EvaluateList(value, rule, kind, canonical),
            _ => EvaluateAffix(item, value, rule, kind, canonical)
        };
        return true;
    }

    /// <summary>The closed bounds of a range rule; false when either is not a number or the lower one is above the upper one.</summary>
    internal static bool TryParseRange(FilterRule rule, out decimal minimum, out decimal maximum)
    {
        maximum = 0m;
        return decimal.TryParse(rule.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out minimum)
            && decimal.TryParse(rule.SecondaryValue, NumberStyles.Any, CultureInfo.InvariantCulture, out maximum)
            && minimum <= maximum;
    }

    /// <summary>The trimmed, non-empty entries of a comma- or semicolon-separated list.</summary>
    internal static string[] SplitList(string? text)
        => (text ?? string.Empty).Split(ValueSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // The rule value is ignored: a unary operator has no operand.
    private static bool EvaluateUnary(object? value, FilterRule rule, string canonical)
    {
        if (rule.IsCompareToField)
        {
            return false;
        }

        return canonical == "IsEmpty" ? IsEmptyValue(value) : !IsEmptyValue(value);
    }

    // A missing number or unusable bounds satisfy neither operator.
    private static bool EvaluateRange(object? value, FilterRule rule, string canonical)
    {
        if (rule.IsCompareToField
            || !FilterRuleEvaluator.TryGetDecimalValue(value, out decimal actual)
            || !TryParseRange(rule, out decimal minimum, out decimal maximum))
        {
            return false;
        }

        bool inRange = actual >= minimum && actual <= maximum;
        return canonical == "Between" ? inRange : !inRange;
    }

    private static bool EvaluateList(object? value, FilterRule rule, FilterFieldKind kind, string canonical)
    {
        if (rule.IsCompareToField)
        {
            return false;
        }

        string[] candidates = SplitList(rule.Value);
        if (candidates.Length == 0)
        {
            return false;
        }

        bool matched;
        if (kind == FilterFieldKind.Tag)
        {
            // Tag comes first: a missing Tag is an empty tag list, so NotIn holds for it.
            string tags = FilterRuleEvaluator.ToFilterText(value);
            matched = candidates.Any(candidate => TagMatcher.Contains(tags, candidate));
        }
        else
        {
            // Any other missing value satisfies neither operator.
            if (value is null || IsNonFinite(value))
            {
                return false;
            }

            string text = FilterRuleEvaluator.ToFilterText(value);
            matched = candidates.Any(candidate => string.Equals(text, candidate, StringComparison.OrdinalIgnoreCase));
        }

        return canonical == "In" ? matched : !matched;
    }

    private static bool EvaluateAffix(IFilterableSymbol item, object? value, FilterRule rule, FilterFieldKind kind, string canonical)
    {
        if (value is null || IsNonFinite(value))
        {
            return false;
        }

        string? pattern = rule.IsCompareToField
            ? (FilterRuleEvaluator.GetPropertyValue(item, rule.Value) is { } target ? FilterRuleEvaluator.ToFilterText(target) : null)
            : rule.Value;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        bool isPrefix = canonical == "StartsWith";
        string text = FilterRuleEvaluator.ToFilterText(value);

        // A Text pattern is used as typed (" Inc" keeps its space); a Tag pattern is trimmed like the tag tokens.
        return kind == FilterFieldKind.Tag
            ? AnyTagHasAffix(text, pattern.Trim(), isPrefix)
            : HasAffix(text, pattern, isPrefix);
    }

    private static bool AnyTagHasAffix(string tags, string pattern, bool isPrefix)
    {
        foreach (string token in SplitList(tags))
        {
            if (HasAffix(token, pattern, isPrefix))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAffix(string text, string pattern, bool isPrefix)
        => isPrefix
            ? text.StartsWith(pattern, StringComparison.OrdinalIgnoreCase)
            : text.EndsWith(pattern, StringComparison.OrdinalIgnoreCase);

    private static bool IsNonFinite(object value)
        => value is double d && !double.IsFinite(d) || value is float f && !float.IsFinite(f);

    // Zero and false are values, not absences.
    private static bool IsEmptyValue(object? value) => value switch
    {
        null => true,
        double or float => IsNonFinite(value),
        string text => string.IsNullOrWhiteSpace(text),
        decimal or int or long or bool or DateTime or DateTimeOffset => false,
        _ => string.IsNullOrWhiteSpace(value.ToString())
    };
}
