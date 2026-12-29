using System.Globalization;
using System.Reflection;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services.Watchlist;

/// <summary>Distinguishes why a watchlist filter operand was treated as missing during evaluation.</summary>
public enum FilterRuleMissingReason
{
    None = 0,
    NullItem = 1,
    UnknownOrUnreadableField = 2,
    NullValue = 3,
    WhitespaceText = 4,
    UnfilledPriceBar = 5,
    NonFiniteNumber = 6,
    MissingCompareTarget = 7,
}

/// <summary>
/// Pure static evaluation engine for watchlist filter rules and settings.
/// Evaluates <see cref="FilterSettings"/> and <see cref="FilterRule"/> against any <see cref="IFilterableSymbol"/>.
/// </summary>
public static class FilterRuleEvaluator
{
    /// <summary>The value a rule compares; null when the row has none, including a price column that was never filled.</summary>
    public static object? GetPropertyValue(IFilterableSymbol item, string? propertyName)
    {
        if (item == null || string.IsNullOrEmpty(propertyName)) return null;
        var val = ReadRawPropertyValue(item, propertyName);
        return val != null && IsUnfilledPriceColumn(item, propertyName, val) ? null : val;
    }

    private static object? ReadRawPropertyValue(IFilterableSymbol item, string propertyName)
    {
        object? val = item.GetPropertyValue(propertyName);
        if (val is not null) return val;
        if (string.Equals(propertyName, nameof(IFilterableSymbol.Tag), StringComparison.OrdinalIgnoreCase))
        {
            return item.Tag;
        }

        return item.GetType().GetProperty(propertyName)?.GetValue(item);
    }

    /// <summary>
    /// Reads a filter operand while classifying any missing state in <paramref name="missingReason"/>.
    /// Existing callers of <see cref="GetPropertyValue"/> keep their exact return behavior.
    /// </summary>
    public static bool TryGetPropertyValue(
        IFilterableSymbol? item,
        string? propertyName,
        out object? value,
        out FilterRuleMissingReason missingReason)
    {
        if (item is null)
        {
            value = null;
            missingReason = FilterRuleMissingReason.NullItem;
            return false;
        }

        if (string.IsNullOrEmpty(propertyName))
        {
            value = null;
            missingReason = FilterRuleMissingReason.UnknownOrUnreadableField;
            return false;
        }

        object? raw = ReadRawPropertyValue(item, propertyName);
        if (raw is null)
        {
            bool known = string.Equals(propertyName, nameof(IFilterableSymbol.Tag), StringComparison.OrdinalIgnoreCase)
                || TickerRow.IsKnownField(propertyName)
                || item.GetType().GetProperty(propertyName) is not null;
            value = null;
            missingReason = known ? FilterRuleMissingReason.NullValue : FilterRuleMissingReason.UnknownOrUnreadableField;
            return false;
        }

        if (IsUnfilledPriceColumn(item, propertyName, raw))
        {
            value = null;
            missingReason = FilterRuleMissingReason.UnfilledPriceBar;
            return false;
        }

        if (IsNonFiniteNumber(raw))
        {
            value = null;
            missingReason = FilterRuleMissingReason.NonFiniteNumber;
            return false;
        }

        if (raw is string text && string.IsNullOrWhiteSpace(text))
        {
            value = null;
            missingReason = FilterRuleMissingReason.WhitespaceText;
            return false;
        }

        value = raw;
        missingReason = FilterRuleMissingReason.None;
        return true;
    }

    internal static bool IsNonFiniteNumber(object? value)
        => (value is double d && !double.IsFinite(d)) || (value is float f && !float.IsFinite(f));

    internal static bool IsMissingValue(object? value)
        => value is null || IsNonFiniteNumber(value) || (value is string text && string.IsNullOrWhiteSpace(text));

    // A price or volume column that was never filled holds 0. A price of 0 is never a measurement (the grid shows it as "-");
    // a volume or change of 0 is one as long as the row has a bar.
    private static bool IsUnfilledPriceColumn(IFilterableSymbol item, string propertyName, object value)
    {
        // Most values are not zero: answer before resolving the column name.
        if (!IsZero(value)) return false;

        string? column = TickerRow.PriceColumnOf(propertyName);
        if (column is null) return false;

        return column is nameof(TickerRow.Open) or nameof(TickerRow.High) or nameof(TickerRow.Low) or nameof(TickerRow.Close)
            || !HasPriceBar(item);
    }

    /// <summary>
    /// True when the row holds a daily bar: its open, high or low is not zero. A row whose three prices are all zero has none,
    /// so its volume and change columns hold no value either. The single definition used by the filter and by the app rows
    /// that decide whether a row has been loaded.
    /// </summary>
    public static bool HasPriceBar(IFilterableSymbol item) =>
        !(IsZero(item.GetPropertyValue(nameof(TickerRow.Open)))
          && IsZero(item.GetPropertyValue(nameof(TickerRow.High)))
          && IsZero(item.GetPropertyValue(nameof(TickerRow.Low))));

    private static bool IsZero(object? value) => value is 0m or 0L or 0d;

    /// <summary>
    /// The text a value is compared as by the text operators (equals, contains, starts with, ends with, in, compare to field).
    /// It never depends on the culture of the calling thread: the GUI sets en-US as its default culture and the MCP server does not,
    /// so a date would otherwise read differently in the two. The culture is <see cref="StockAnalyzer.Core.Drawing.DrawingValueFormat.Culture"/>,
    /// the one definition of the culture the GUI formats value texts with.
    /// </summary>
    internal static string ToFilterText(object? value) => value switch
    {
        null => string.Empty,
        IFormattable formattable => formattable.ToString(null, StockAnalyzer.Core.Drawing.DrawingValueFormat.Culture),
        _ => value.ToString() ?? string.Empty
    };

    /// <summary>
    /// True when <paramref name="targetTag"/> is one of the comma- or semicolon-separated tokens of <paramref name="tags"/>.
    /// Uses <see cref="TagMatcher.Contains"/> as the single shared implementation.
    /// </summary>
    public static bool ContainsTag(string tags, string targetTag) => TagMatcher.Contains(tags, targetTag);

    public static bool TryGetDecimalValue(object? value, out decimal result)
    {
        if (value is decimal d) { result = d; return true; }
        if (value is double dbl)
        {
            var dec = Models.Indicators.IndicatorCalculationHelper.ToDecimalOrNull(dbl);
            if (dec.HasValue) { result = dec.Value; return true; }
            result = 0;
            return false;
        }
        if (value is float f)
        {
            var dec = Models.Indicators.IndicatorCalculationHelper.ToDecimalOrNull(f);
            if (dec.HasValue) { result = dec.Value; return true; }
            result = 0;
            return false;
        }
        if (value is int i) { result = i; return true; }
        if (value is long l) { result = l; return true; }
        if (value is string s && decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var p)) { result = p; return true; }
        result = 0;
        return false;
    }

    public static bool Evaluate(IFilterableSymbol item, FilterSettings? settings)
    {
        if (item == null) return false;
        if (settings?.Rules == null || settings.Rules.Count == 0) return true;

        foreach (var rule in settings.Rules)
        {
            if (!EvaluateRule(item, rule))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Evaluates <paramref name="rule"/> against <paramref name="item"/> while failing closed with a structured
    /// <see cref="FilterRuleProblem"/> when the item, rule, or operator is invalid.
    /// </summary>
    public static bool TryEvaluateRule(
        IFilterableSymbol? item,
        FilterRule? rule,
        out bool matched,
        out FilterRuleProblem? problem)
    {
        if (item is null || rule is null)
        {
            matched = false;
            problem = new FilterRuleProblem(
                FilterRuleProblemPart.Field,
                "Filter item and rule must not be null.",
                FilterRuleProblemReason.NullRule);
            return false;
        }

        FilterFieldKind kind = ResolveFieldKindForEvaluation(item, rule);
        if (!FilterOperatorCatalog.IsAcceptedOperator(rule.Operator, kind))
        {
            matched = false;
            problem = new FilterRuleProblem(
                FilterRuleProblemPart.Operator,
                $"Operator '{rule.Operator}' is not valid for the {kind.ToString().ToLowerInvariant()} field '{rule.Field}'. Valid: {string.Join(", ", FilterOperatorCatalog.AcceptedSpellingsFor(kind))}.",
                FilterRuleProblemReason.OperatorNotValid);
            return false;
        }

        matched = EvaluateRule(item, rule);
        problem = null;
        return true;
    }

    /// <summary>
    /// Evaluates <paramref name="rule"/> against <paramref name="item"/> and additionally distinguishes missing operands
    /// via <paramref name="missingReason"/> when a valid non-unary rule fails because an operand is missing.
    /// </summary>
    public static bool TryEvaluateRuleWithDiagnostics(
        IFilterableSymbol? item,
        FilterRule? rule,
        out bool matched,
        out FilterRuleProblem? problem,
        out FilterRuleMissingReason missingReason)
    {
        if (!TryEvaluateRule(item, rule, out matched, out problem))
        {
            missingReason = item is null ? FilterRuleMissingReason.NullItem : FilterRuleMissingReason.None;
            return false;
        }

        if (matched || FilterOperatorCatalog.GetArity(rule!.Operator) == FilterOperatorArity.Unary)
        {
            missingReason = FilterRuleMissingReason.None;
            return true;
        }

        string? field = string.Equals(rule.Field, nameof(IFilterableSymbol.Tag), StringComparison.OrdinalIgnoreCase)
            ? nameof(IFilterableSymbol.Tag)
            : rule.Field;
        if (!TryGetPropertyValue(item, field, out _, out FilterRuleMissingReason leftMissing))
        {
            missingReason = leftMissing;
            return true;
        }

        if (rule.IsCompareToField && !TryGetPropertyValue(item, rule.Value, out _, out _))
        {
            missingReason = FilterRuleMissingReason.MissingCompareTarget;
            return true;
        }

        missingReason = FilterRuleMissingReason.None;
        return true;
    }

    /// <summary>
    /// Evaluates all rules in <paramref name="settings"/> against <paramref name="item"/>, validating operator
    /// validity across every rule so an earlier non-matching rule cannot mask an invalid operator.
    /// </summary>
    public static bool TryEvaluate(
        IFilterableSymbol? item,
        FilterSettings? settings,
        out bool matched,
        out FilterRuleProblem? problem)
    {
        if (item is null)
        {
            matched = false;
            problem = new FilterRuleProblem(
                FilterRuleProblemPart.Field,
                "Filter item must not be null.",
                FilterRuleProblemReason.NullRule);
            return false;
        }

        if (settings?.Rules is null || settings.Rules.Count == 0)
        {
            matched = true;
            problem = null;
            return true;
        }

        bool allMatched = true;
        for (int i = 0; i < settings.Rules.Count; i++)
        {
            if (!TryEvaluateRule(item, settings.Rules[i], out bool ruleMatched, out FilterRuleProblem? ruleProblem))
            {
                matched = false;
                problem = ruleProblem;
                return false;
            }

            allMatched &= ruleMatched;
        }

        matched = allMatched;
        problem = null;
        return true;
    }

    private static FilterFieldKind ResolveFieldKindForEvaluation(IFilterableSymbol item, FilterRule rule)
    {
        if (FilterRuleValidator.TryGetFieldKind(rule.Field, out FilterFieldKind knownKind))
        {
            return knownKind;
        }

        if (FilterOperatorCatalog.GetArity(rule.Operator) == FilterOperatorArity.Range)
        {
            return FilterFieldKind.Numeric;
        }

        object? val = GetPropertyValue(item, rule.Field);
        if (val is not null)
        {
            return val is decimal or double or float or int or long || TryGetDecimalValue(val, out _)
                ? FilterFieldKind.Numeric
                : FilterFieldKind.Text;
        }

        if (!string.IsNullOrEmpty(rule.Field))
        {
            PropertyInfo? prop = item.GetType().GetProperty(rule.Field);
            if (prop is not null)
            {
                Type underlying = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
                if (underlying == typeof(decimal) || underlying == typeof(double) || underlying == typeof(float)
                    || underlying == typeof(int) || underlying == typeof(long))
                {
                    return FilterFieldKind.Numeric;
                }
            }
        }

        return FilterFieldKind.Text;
    }

    public static bool EvaluateRule(IFilterableSymbol item, FilterRule? rule)
    {
        if (item == null || rule == null) return false;
        if (FilterRuleExtendedEvaluator.TryEvaluate(item, rule, out bool extendedResult)) return extendedResult;

        if (string.Equals(rule.Field, "Tag", StringComparison.OrdinalIgnoreCase))
        {
            var value = item.Tag;
            if (IsMissingValue(value))
            {
                return false;
            }

            string filterVal;
            if (rule.IsCompareToField)
            {
                var targetVal = GetPropertyValue(item, rule.Value);
                if (IsMissingValue(targetVal))
                {
                    return false;
                }

                filterVal = ToFilterText(targetVal);
            }
            else
            {
                filterVal = rule.Value ?? string.Empty;
            }

            var op = FilterRuleValidator.NormalizeOperator(rule.Operator);
            if (string.Equals(op, "*=", StringComparison.OrdinalIgnoreCase) || string.Equals(op, "ContainsTag", StringComparison.OrdinalIgnoreCase))
            {
                return ContainsTag(value!, filterVal);
            }
            if (string.Equals(op, "!*=", StringComparison.OrdinalIgnoreCase) || string.Equals(op, "NotContains", StringComparison.OrdinalIgnoreCase) || string.Equals(op, "!Contains", StringComparison.OrdinalIgnoreCase))
            {
                return !ContainsTag(value!, filterVal);
            }
            if (string.Equals(op, "==", StringComparison.OrdinalIgnoreCase) || string.Equals(op, "=", StringComparison.OrdinalIgnoreCase) || string.Equals(op, "Equals", StringComparison.OrdinalIgnoreCase))
            {
                return value!.AsSpan().Trim().Equals(filterVal.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase);
            }
            if (string.Equals(op, "!=", StringComparison.OrdinalIgnoreCase) || string.Equals(op, "NotEquals", StringComparison.OrdinalIgnoreCase))
            {
                return !value!.AsSpan().Trim().Equals(filterVal.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }
        else
        {
            var val = GetPropertyValue(item, rule.Field);
            if (!IsMissingValue(val))
            {
                if (rule.IsCompareToField)
                {
                    var targetVal = GetPropertyValue(item, rule.Value);
                    if (IsMissingValue(targetVal)) return false;

                    if (TryGetDecimalValue(val, out var valDec) && TryGetDecimalValue(targetVal, out var targetDec))
                    {
                        return EvaluateNumericOp(valDec, targetDec, rule.Operator);
                    }
                    else
                    {
                        if (val is double or float || targetVal is double or float)
                        {
                            return false;
                        }
                        var strVal = ToFilterText(val);
                        var targetStr = ToFilterText(targetVal);
                        return EvaluateTextOp(strVal, targetStr, rule.Operator);
                    }
                }
                else
                {
                    if (TryGetDecimalValue(val, out var decVal))
                    {
                        if (decimal.TryParse(rule.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var filterDec))
                        {
                            return EvaluateNumericOp(decVal, filterDec, rule.Operator);
                        }
                    }
                    else
                    {
                        if (val is double or float)
                        {
                            return false;
                        }
                        var strVal = ToFilterText(val);
                        var filterStr = rule.Value ?? string.Empty;
                        return EvaluateTextOp(strVal, filterStr, rule.Operator);
                    }
                }
            }
        }
        return false;
    }

    public static bool EvaluateNumericOp(decimal a, decimal b, string? op)
    {
        var cleanOp = FilterRuleValidator.NormalizeOperator(op);
        if (string.Equals(cleanOp, "==", StringComparison.OrdinalIgnoreCase) || string.Equals(cleanOp, "=", StringComparison.OrdinalIgnoreCase) || string.Equals(cleanOp, "Equals", StringComparison.OrdinalIgnoreCase))
            return a == b;
        if (string.Equals(cleanOp, "!=", StringComparison.OrdinalIgnoreCase) || string.Equals(cleanOp, "NotEquals", StringComparison.OrdinalIgnoreCase))
            return a != b;
        if (string.Equals(cleanOp, ">", StringComparison.OrdinalIgnoreCase))
            return a > b;
        if (string.Equals(cleanOp, ">=", StringComparison.OrdinalIgnoreCase))
            return a >= b;
        if (string.Equals(cleanOp, "<", StringComparison.OrdinalIgnoreCase))
            return a < b;
        if (string.Equals(cleanOp, "<=", StringComparison.OrdinalIgnoreCase))
            return a <= b;
        return false;
    }

    public static bool EvaluateTextOp(string strVal, string filterStr, string? op)
    {
        var cleanOp = FilterRuleValidator.NormalizeOperator(op);
        if (string.Equals(cleanOp, "*=", StringComparison.OrdinalIgnoreCase))
            return strVal.Contains(filterStr, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(cleanOp, "!*=", StringComparison.OrdinalIgnoreCase) || string.Equals(cleanOp, "NotContains", StringComparison.OrdinalIgnoreCase) || string.Equals(cleanOp, "!Contains", StringComparison.OrdinalIgnoreCase))
            return !strVal.Contains(filterStr, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(cleanOp, "==", StringComparison.OrdinalIgnoreCase) || string.Equals(cleanOp, "=", StringComparison.OrdinalIgnoreCase) || string.Equals(cleanOp, "Equals", StringComparison.OrdinalIgnoreCase))
            return string.Equals(strVal, filterStr, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(cleanOp, "!=", StringComparison.OrdinalIgnoreCase) || string.Equals(cleanOp, "NotEquals", StringComparison.OrdinalIgnoreCase))
            return !string.Equals(strVal, filterStr, StringComparison.OrdinalIgnoreCase);
        return false;
    }
}
