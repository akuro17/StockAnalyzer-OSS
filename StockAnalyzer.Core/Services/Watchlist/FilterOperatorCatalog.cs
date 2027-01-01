using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models.Screener;

namespace StockAnalyzer.Core.Services.Watchlist;

/// <summary>How many operands a filter operator takes besides the field itself.</summary>
public enum FilterOperatorArity
{
    /// <summary>The operator inspects the field alone; the rule value stays empty.</summary>
    Unary,

    /// <summary>The operator compares the field with one operand.</summary>
    Binary,

    /// <summary>The operator compares the field with a lower and an upper bound.</summary>
    Range,
}

/// <summary>
/// Single source of truth for watchlist filter operator spellings, canonical editor operator lists,
/// and alias-to-symbol normalization shared by <see cref="FilterRuleValidator"/> and rule editors.
/// </summary>
public static class FilterOperatorCatalog
{
    // Unary operators apply to every field kind, range operators to Numeric, affix and list operators to Text and Tag. All are
    // evaluated by FilterRuleExtendedEvaluator. The entry tables below them are composed from these, so their declaration order matters.
    private static readonly (string Spelling, string Canonical)[] UnaryEntries =
    {
        ("IsEmpty", "IsEmpty"),
        ("Empty", "IsEmpty"),
        ("IsNull", "IsEmpty"),
        ("IsNotEmpty", "IsNotEmpty"),
        ("NotEmpty", "IsNotEmpty"),
        ("IsNotNull", "IsNotEmpty"),
    };

    private static readonly (string Spelling, string Canonical)[] AffixEntries =
    {
        ("StartsWith", "StartsWith"),
        ("^=", "StartsWith"),
        ("EndsWith", "EndsWith"),
        ("$=", "EndsWith"),
    };

    private static readonly (string Spelling, string Canonical)[] RangeEntries =
    {
        ("Between", "Between"),
        ("NotBetween", "NotBetween"),
    };

    private static readonly (string Spelling, string Canonical)[] ListEntries =
    {
        ("In", "In"),
        ("NotIn", "NotIn"),
    };

    private static readonly HashSet<string> UnarySpellings = BuildSpellingSet(UnaryEntries);
    private static readonly HashSet<string> RangeSpellings = BuildSpellingSet(RangeEntries);
    private static readonly HashSet<string> ListSpellings = BuildSpellingSet(ListEntries);
    private static readonly HashSet<string> NumericExtendedSpellings = BuildSpellingSet(UnaryEntries.Concat(RangeEntries));
    private static readonly HashSet<string> TextExtendedSpellings = BuildSpellingSet(AffixEntries.Concat(UnaryEntries).Concat(ListEntries));

    private static readonly (string Spelling, string Canonical)[] NumericComparisonEntries =
    {
        ("==", "=="),
        ("=", "=="),
        ("Equals", "=="),
        (nameof(ComparisonOperator.Equal), "=="),
        ("!=", "!="),
        ("NotEquals", "!="),
        (nameof(ComparisonOperator.NotEqual), "!="),
        (">", ">"),
        (nameof(ComparisonOperator.GreaterThan), ">"),
        (">=", ">="),
        (nameof(ComparisonOperator.GreaterThanOrEqual), ">="),
        ("<", "<"),
        (nameof(ComparisonOperator.LessThan), "<"),
        ("<=", "<="),
        (nameof(ComparisonOperator.LessThanOrEqual), "<="),
    };

    private static readonly (string Spelling, string Canonical)[] TextComparisonEntries =
    {
        ("*=", "*="),
        (nameof(ComparisonOperator.Contains), "*="),
        ("!*=", "!*="),
        ("NotContains", "!*="),
        ("!Contains", "!*="),
        (nameof(ComparisonOperator.DoesNotContain), "!*="),
        ("==", "=="),
        ("=", "=="),
        ("Equals", "=="),
        (nameof(ComparisonOperator.Equal), "=="),
        ("!=", "!="),
        ("NotEquals", "!="),
        (nameof(ComparisonOperator.NotEqual), "!="),
    };

    private static readonly (string Spelling, string Canonical)[] TagComparisonEntries =
        new (string Spelling, string Canonical)[]
        {
            ("*=", "*="),
            (nameof(ComparisonOperator.Contains), "*="),
            ("ContainsTag", "*="),
        }.Concat(TextComparisonEntries.Skip(2)).ToArray();

    private static readonly (string Spelling, string Canonical)[] NumericEntries =
        NumericComparisonEntries.Concat(UnaryEntries).Concat(RangeEntries).ToArray();

    private static readonly (string Spelling, string Canonical)[] TextEntries =
        TextComparisonEntries.Concat(AffixEntries).Concat(UnaryEntries).Concat(ListEntries).ToArray();

    private static readonly (string Spelling, string Canonical)[] TagEntries =
        TagComparisonEntries.Concat(AffixEntries).Concat(UnaryEntries).Concat(ListEntries).ToArray();

    private static readonly IReadOnlyList<string> NumericAcceptedSpellings = BuildSpellingList(NumericEntries);
    private static readonly IReadOnlyList<string> TextAcceptedSpellings = BuildSpellingList(TextEntries);
    private static readonly IReadOnlyList<string> TagAcceptedSpellings = BuildSpellingList(TagEntries);

    private static readonly HashSet<string> NumericAcceptedSet = BuildSpellingSet(NumericEntries);
    private static readonly HashSet<string> TextAcceptedSet = BuildSpellingSet(TextEntries);
    private static readonly HashSet<string> TagAcceptedSet = BuildSpellingSet(TagEntries);

    private static readonly Dictionary<string, string> NumericAliases = BuildAliasMap(NumericEntries);
    private static readonly Dictionary<string, string> TextAliases = BuildAliasMap(TextEntries);
    private static readonly Dictionary<string, string> TagAliases = BuildAliasMap(TagEntries);

    private static readonly IReadOnlyList<string> NumericEditorOperators = Array.AsReadOnly(new[]
    {
        "==", "!=", ">", ">=", "<", "<=", "IsEmpty", "IsNotEmpty", "Between", "NotBetween"
    });

    private static readonly IReadOnlyList<string> TextEditorOperators = Array.AsReadOnly(new[]
    {
        "*=", "!*=", "==", "!=", "StartsWith", "EndsWith", "IsEmpty", "IsNotEmpty", "In", "NotIn"
    });

    internal const string LabelKeyPrefix = "Filter_Operator_";
    internal readonly record struct LabelMetadata(string Canonical, string? Symbol, string LocaleKey);

    // The storage/editor tokens remain the keys; no translation enters the Core evaluation path.
    internal static readonly FrozenDictionary<string, LabelMetadata> Labels =
        Enum.GetValues<ComparisonOperator>()
            .Select(op => new LabelMetadata(op.ToSymbolString(), op.ToSymbolString(), LabelKeyPrefix + op))
            .Concat(NumericEditorOperators.Concat(TextEditorOperators).Distinct(StringComparer.Ordinal)
                .Where(token => char.IsLetter(token[0]))
                .Select(token => new LabelMetadata(token, null, LabelKeyPrefix + token)))
            .ToFrozenDictionary(meta => meta.Canonical, StringComparer.Ordinal);

    private static readonly IReadOnlyList<string> NumericBinaryEditorOperators = OnlyFieldComparisons(NumericEditorOperators);
    private static readonly IReadOnlyList<string> TextBinaryEditorOperators = OnlyFieldComparisons(TextEditorOperators);

    /// <summary>
    /// True when <paramref name="op"/> (trimmed, case-insensitive) is an accepted operator spelling for <paramref name="kind"/>.
    /// </summary>
    internal static bool IsAcceptedOperator(string? op, FilterFieldKind kind)
    {
        HashSet<string> accepted = kind switch
        {
            FilterFieldKind.Numeric => NumericAcceptedSet,
            FilterFieldKind.Text => TextAcceptedSet,
            FilterFieldKind.Tag => TagAcceptedSet,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };

        string trimmed = op?.Trim() ?? string.Empty;
        return trimmed.Length > 0 && accepted.Contains(trimmed);
    }

    /// <summary>
    /// Returns all accepted operator spellings (canonical symbols and aliases) for <paramref name="kind"/>.
    /// </summary>
    public static IReadOnlyList<string> AcceptedSpellingsFor(FilterFieldKind kind) => kind switch
    {
        FilterFieldKind.Numeric => NumericAcceptedSpellings,
        FilterFieldKind.Text => TextAcceptedSpellings,
        FilterFieldKind.Tag => TagAcceptedSpellings,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>
    /// Returns the canonical editor operator symbols in display order for <paramref name="kind"/>.
    /// </summary>
    public static IReadOnlyList<string> EditorOperatorsFor(FilterFieldKind kind) => kind switch
    {
        FilterFieldKind.Numeric => NumericEditorOperators,
        FilterFieldKind.Text => TextEditorOperators,
        FilterFieldKind.Tag => TextEditorOperators,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>
    /// Returns the editor operators of <paramref name="kind"/> that can compare one field with another
    /// (<see cref="SupportsFieldComparison"/>), in display order.
    /// </summary>
    public static IReadOnlyList<string> BinaryEditorOperatorsFor(FilterFieldKind kind) => kind switch
    {
        FilterFieldKind.Numeric => NumericBinaryEditorOperators,
        FilterFieldKind.Text => TextBinaryEditorOperators,
        FilterFieldKind.Tag => TextBinaryEditorOperators,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>The operand count of an operator spelling (trimmed, case-insensitive); unrecognized spellings are binary.</summary>
    public static FilterOperatorArity GetArity(string? op)
    {
        string trimmed = op?.Trim() ?? string.Empty;
        if (UnarySpellings.Contains(trimmed))
        {
            return FilterOperatorArity.Unary;
        }

        return RangeSpellings.Contains(trimmed) ? FilterOperatorArity.Range : FilterOperatorArity.Binary;
    }

    /// <summary>True for the operators whose operand is a list of values (In, NotIn).</summary>
    public static bool IsListOperator(string? op) => ListSpellings.Contains(op?.Trim() ?? string.Empty);

    /// <summary>True when the operand of <paramref name="op"/> may name another field: one operand that is not a list of values.</summary>
    public static bool SupportsFieldComparison(string? op) => GetArity(op) == FilterOperatorArity.Binary && !IsListOperator(op);

    /// <summary>
    /// True when <paramref name="op"/> is an operator of <paramref name="kind"/> that <see cref="FilterRuleExtendedEvaluator"/>
    /// evaluates; false for every comparison spelling and for operators the kind does not offer.
    /// </summary>
    public static bool IsExtendedOperator(string? op, FilterFieldKind kind)
    {
        HashSet<string> extended = kind switch
        {
            FilterFieldKind.Numeric => NumericExtendedSpellings,
            FilterFieldKind.Text => TextExtendedSpellings,
            FilterFieldKind.Tag => TextExtendedSpellings,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };

        return extended.Contains(op?.Trim() ?? string.Empty);
    }

    /// <summary>
    /// Maps an accepted operator alias for <paramref name="kind"/> (trimmed, case-insensitive) to its
    /// canonical editor symbol. Unrecognized spellings are returned trimmed verbatim.
    /// </summary>
    public static string ToEditorOperator(string? op, FilterFieldKind kind)
    {
        Dictionary<string, string> aliases = kind switch
        {
            FilterFieldKind.Numeric => NumericAliases,
            FilterFieldKind.Text => TextAliases,
            FilterFieldKind.Tag => TagAliases,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };

        string trimmed = op?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        return aliases.TryGetValue(trimmed, out string? canonical) ? canonical : trimmed;
    }

    private static IReadOnlyList<string> BuildSpellingList((string Spelling, string Canonical)[] entries)
        => Array.AsReadOnly(entries.Select(e => e.Spelling).ToArray());

    private static HashSet<string> BuildSpellingSet(IEnumerable<(string Spelling, string Canonical)> entries)
        => new(entries.Select(e => e.Spelling), StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<string> OnlyFieldComparisons(IReadOnlyList<string> operators)
        => Array.AsReadOnly(operators.Where(SupportsFieldComparison).ToArray());

    private static Dictionary<string, string> BuildAliasMap((string Spelling, string Canonical)[] entries)
    {
        var map = new Dictionary<string, string>(entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach ((string spelling, string canonical) in entries)
        {
            map[spelling] = canonical;
        }
        return map;
    }
}
