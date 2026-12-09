using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models.Screener;

namespace StockAnalyzer.Core.Services.Watchlist;

/// <summary>
/// Single source of truth for watchlist filter operator spellings, canonical editor operator lists,
/// and alias-to-symbol normalization shared by <see cref="FilterRuleValidator"/> and rule editors.
/// </summary>
public static class FilterOperatorCatalog
{
    private static readonly (string Spelling, string Canonical)[] NumericEntries =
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

    private static readonly (string Spelling, string Canonical)[] TextEntries =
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

    private static readonly (string Spelling, string Canonical)[] TagEntries =
        new (string Spelling, string Canonical)[]
        {
            ("*=", "*="),
            (nameof(ComparisonOperator.Contains), "*="),
            ("ContainsTag", "*="),
        }.Concat(TextEntries.Skip(2)).ToArray();

    private static readonly IReadOnlyList<string> NumericAcceptedSpellings = BuildSpellingList(NumericEntries);
    private static readonly IReadOnlyList<string> TextAcceptedSpellings = BuildSpellingList(TextEntries);
    private static readonly IReadOnlyList<string> TagAcceptedSpellings = BuildSpellingList(TagEntries);

    private static readonly Dictionary<string, string> NumericAliases = BuildAliasMap(NumericEntries);
    private static readonly Dictionary<string, string> TextAliases = BuildAliasMap(TextEntries);
    private static readonly Dictionary<string, string> TagAliases = BuildAliasMap(TagEntries);

    private static readonly IReadOnlyList<string> NumericEditorOperators = Array.AsReadOnly(new[]
    {
        "==", "!=", ">", ">=", "<", "<="
    });

    private static readonly IReadOnlyList<string> TextEditorOperators = Array.AsReadOnly(new[]
    {
        "*=", "!*=", "==", "!="
    });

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
