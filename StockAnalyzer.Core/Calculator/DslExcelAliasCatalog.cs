using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// Compatibility classification between an Excel stock-analysis function name and its StockAnalyzer DSL equivalent.
/// </summary>
public enum DslExcelCompatibility : byte
{
    ExactMatch = 0,
    SyntaxDiff = 1,
    SemanticDiff = 2,
    Unsupported = 3,
}

/// <summary>
/// Immutable mapping entry between an Excel function name (or warning-tracked DSL function) and DSL v14 metadata.
/// </summary>
public sealed record DslExcelAliasEntry(
    string ExcelName,
    string NormalizedKey,
    string? DslFunctionName,
    DslExcelCompatibility Kind,
    string? ReplacementHint,
    string? WarningKey);

/// <summary>
/// Localization-agnostic hint payload emitted by <see cref="DslExcelAliasCatalog.TryFormatErrorHint"/>.
/// UI layers resolve <see cref="HintKey"/> via their active localization service.
/// </summary>
public readonly record struct DslExcelHintSpec(
    string HintKey,
    string ExcelName,
    string? DslFunctionName,
    string? ReplacementHint);

/// <summary>
/// Pure static Core single source of truth for Excel function aliases, deterministic UI search ranking,
/// lexer/evaluator error hints, and silent-miscalculation warnings.
/// </summary>
public static class DslExcelAliasCatalog
{
    public const string HintUseFunctionKey = "DslExcel_Hint_UseFunctionFormat";
    public const string HintUseSyntaxKey = "DslExcel_Hint_UseSyntaxFormat";
    public const string HintUnsupportedKey = "DslExcel_Hint_UnsupportedFormat";

    private const int StackNormalizeThreshold = ExpressionCalculator.MaxIdentifierLength; // 64

    private static readonly ImmutableArray<DslExcelAliasEntry> AllEntries = BuildEntries();
    private static readonly ImmutableArray<DslExcelAliasEntry> SortedEntries = BuildSortedEntries(AllEntries);
    private static readonly FrozenDictionary<string, DslExcelAliasEntry> WarningsByDslFunction = BuildWarningIndex(AllEntries);
    private static readonly FrozenDictionary<string, ImmutableArray<DslExcelAliasEntry>> EntriesByDslFunction = BuildFunctionIndex(AllEntries);

    /// <summary>Gets all registered Excel alias and semantic-warning entries.</summary>
    public static IReadOnlyList<DslExcelAliasEntry> Entries => AllEntries;

    /// <summary>Gets all silent-miscalculation warning entries keyed by canonical DSL function name.</summary>
    public static IReadOnlyDictionary<string, DslExcelAliasEntry> SemanticWarningsByDslFunction => WarningsByDslFunction;

    /// <summary>Normalizes an Excel/DSL name using ASCII-only lowercasing and <c>.</c> to <c>_</c> replacement.</summary>
    public static string NormalizeSearchKey(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        ReadOnlySpan<char> trimmed = input.AsSpan().Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (trimmed.Length <= StackNormalizeThreshold)
        {
            Span<char> buffer = stackalloc char[trimmed.Length];
            NormalizeChars(trimmed, buffer);
            return new string(buffer);
        }

        return string.Create(trimmed.Length, input, static (dest, raw) =>
        {
            ReadOnlySpan<char> span = raw.AsSpan().Trim();
            NormalizeChars(span, dest);
        });
    }

    /// <summary>Attempts a zero-allocation alias lookup by normalized Excel key.</summary>
    public static bool TryLookup(string? rawName, out DslExcelAliasEntry entry)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            entry = null!;
            return false;
        }

        return TryLookup(rawName.AsSpan(), out entry);
    }

    /// <summary>Attempts a zero-allocation alias lookup from a character span.</summary>
    public static bool TryLookup(ReadOnlySpan<char> rawName, out DslExcelAliasEntry entry)
    {
        ReadOnlySpan<char> trimmed = rawName.Trim();
        if (trimmed.Length == 0 || trimmed.Length > StackNormalizeThreshold)
        {
            entry = null!;
            return false;
        }

        Span<char> normalized = stackalloc char[trimmed.Length];
        NormalizeChars(trimmed, normalized);
        int lo = 0;
        int hi = SortedEntries.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            DslExcelAliasEntry candidate = SortedEntries[mid];
            int cmp = normalized.SequenceCompareTo(candidate.NormalizedKey.AsSpan());
            if (cmp == 0)
            {
                entry = candidate;
                return true;
            }

            if (cmp < 0)
            {
                hi = mid - 1;
            }
            else
            {
                lo = mid + 1;
            }
        }

        entry = null!;
        return false;
    }

    /// <summary>Returns the semantic warning resource key for a DSL function if one is registered.</summary>
    public static bool TryGetSemanticWarningKey(string? dslFunctionName, out string warningKey)
    {
        if (!string.IsNullOrEmpty(dslFunctionName) &&
            WarningsByDslFunction.TryGetValue(dslFunctionName, out DslExcelAliasEntry? entry) &&
            !string.IsNullOrEmpty(entry.WarningKey))
        {
            warningKey = entry.WarningKey;
            return true;
        }

        warningKey = string.Empty;
        return false;
    }

    /// <summary>
    /// Extracts an actionable localization-key hint from <see cref="CalculatorErrorCode.UnknownFunction"/>
    /// or <see cref="CalculatorErrorCode.UnexpectedCharacter"/> failures without mutating calculator error contracts.
    /// </summary>
    public static bool TryFormatErrorHint(
        CalculatorError? error,
        string? expressionText,
        out DslExcelHintSpec hint)
    {
        if (error is null)
        {
            hint = default;
            return false;
        }

        DslExcelAliasEntry? matched = null;
        if (error.Code == CalculatorErrorCode.UnknownFunction)
        {
            if (!string.IsNullOrEmpty(error.Token) && TryLookup(error.Token.AsSpan(), out DslExcelAliasEntry? found))
            {
                matched = found;
            }
        }
        else if (error.Code == CalculatorErrorCode.UnexpectedCharacter)
        {
            if (!string.IsNullOrEmpty(expressionText) && (uint)error.Position < (uint)expressionText.Length)
            {
                ReadOnlySpan<char> span = expressionText.AsSpan();
                int pos = error.Position;
                int left = pos;
                while (left > 0 && IsExcelIdentifierChar(span[left - 1]))
                {
                    left--;
                }

                int right = pos;
                while (right < span.Length && IsExcelIdentifierChar(span[right]))
                {
                    right++;
                }

                if (right > left)
                {
                    ReadOnlySpan<char> candidate = span.Slice(left, right - left);
                    if (IsAsciiLetter(candidate[0]) && TryLookup(candidate, out DslExcelAliasEntry? found))
                    {
                        matched = found;
                    }
                }
            }
        }

        if (matched is null)
        {
            hint = default;
            return false;
        }

        if (matched.Kind == DslExcelCompatibility.Unsupported || string.IsNullOrEmpty(matched.DslFunctionName))
        {
            hint = new DslExcelHintSpec(
                HintUnsupportedKey,
                matched.ExcelName,
                matched.DslFunctionName,
                matched.ReplacementHint ?? string.Empty);
            return true;
        }

        if ((matched.Kind == DslExcelCompatibility.SyntaxDiff || matched.Kind == DslExcelCompatibility.SemanticDiff) &&
            !string.IsNullOrEmpty(matched.ReplacementHint))
        {
            hint = new DslExcelHintSpec(
                HintUseSyntaxKey,
                matched.ExcelName,
                matched.DslFunctionName,
                matched.ReplacementHint);
            return true;
        }

        hint = new DslExcelHintSpec(
            HintUseFunctionKey,
            matched.ExcelName,
            matched.DslFunctionName,
            matched.ReplacementHint);
        return true;
    }

    /// <summary>
    /// Filters and deterministically ranks DSL catalog functions in 4 tiers:
    /// (1) normalized <c>fn.Name</c> exact match, (2) alias <c>NormalizedKey</c> exact match,
    /// (3) prefix match on <c>fn.Name</c> or alias <c>NormalizedKey</c>, (4) substring match across
    /// signature, localized summary, localized example, or alias <c>ExcelName</c>; ties break by ordinal name.
    /// </summary>
    public static void FilterAndRankFunctions(
        IReadOnlyList<CalculatorFunctionInfo> allFunctions,
        DslFunctionCategory activeCategory,
        string? rawQuery,
        Func<string, string> displaySummarySelector,
        Func<string, string> displayExampleSelector,
        ICollection<CalculatorFunctionInfo> destination)
    {
        ArgumentNullException.ThrowIfNull(allFunctions);
        ArgumentNullException.ThrowIfNull(displaySummarySelector);
        ArgumentNullException.ThrowIfNull(displayExampleSelector);
        ArgumentNullException.ThrowIfNull(destination);

        string trimmedQuery = rawQuery?.Trim() ?? string.Empty;
        if (trimmedQuery.Length == 0)
        {
            for (int i = 0; i < allFunctions.Count; i++)
            {
                CalculatorFunctionInfo fn = allFunctions[i];
                if (MatchesCategory(fn.Name, activeCategory))
                {
                    destination.Add(fn);
                }
            }

            return;
        }

        string normQuery = NormalizeSearchKey(trimmedQuery);
        var tier1 = new List<CalculatorFunctionInfo>();
        var tier2 = new List<CalculatorFunctionInfo>();
        var tier3 = new List<CalculatorFunctionInfo>();
        var tier4 = new List<CalculatorFunctionInfo>();

        for (int i = 0; i < allFunctions.Count; i++)
        {
            CalculatorFunctionInfo fn = allFunctions[i];
            if (!MatchesCategory(fn.Name, activeCategory))
            {
                continue;
            }

            int tier = ComputeSearchTier(fn, trimmedQuery, normQuery, displaySummarySelector, displayExampleSelector);
            switch (tier)
            {
                case 1: tier1.Add(fn); break;
                case 2: tier2.Add(fn); break;
                case 3: tier3.Add(fn); break;
                case 4: tier4.Add(fn); break;
            }
        }

        Comparison<CalculatorFunctionInfo> ordinalCompare = static (a, b) => string.CompareOrdinal(a.Name, b.Name);
        tier1.Sort(ordinalCompare);
        tier2.Sort(ordinalCompare);
        tier3.Sort(ordinalCompare);
        tier4.Sort(ordinalCompare);

        AppendRange(destination, tier1);
        AppendRange(destination, tier2);
        AppendRange(destination, tier3);
        AppendRange(destination, tier4);
    }

    private static int ComputeSearchTier(
        CalculatorFunctionInfo fn,
        string rawQuery,
        string normQuery,
        Func<string, string> displaySummarySelector,
        Func<string, string> displayExampleSelector)
    {
        if (normQuery.Length > 0 && string.Equals(fn.Name, normQuery, StringComparison.Ordinal))
        {
            return 1;
        }

        bool hasAliases = EntriesByDslFunction.TryGetValue(fn.Name, out ImmutableArray<DslExcelAliasEntry> aliases);
        if (normQuery.Length > 0 && hasAliases)
        {
            for (int i = 0; i < aliases.Length; i++)
            {
                if (string.Equals(aliases[i].NormalizedKey, normQuery, StringComparison.Ordinal))
                {
                    return 2;
                }
            }
        }

        if (normQuery.Length > 0)
        {
            if (fn.Name.StartsWith(normQuery, StringComparison.Ordinal))
            {
                return 3;
            }

            if (hasAliases)
            {
                for (int i = 0; i < aliases.Length; i++)
                {
                    if (aliases[i].NormalizedKey.StartsWith(normQuery, StringComparison.Ordinal))
                    {
                        return 3;
                    }
                }
            }
        }

        if (fn.Name.Contains(rawQuery, StringComparison.OrdinalIgnoreCase) ||
            fn.Signature.Contains(rawQuery, StringComparison.OrdinalIgnoreCase))
        {
            return 4;
        }

        if (DslFunctionMetadataCatalog.TryGetMetadata(fn.Name, out _))
        {
            string summary = displaySummarySelector(fn.Name);
            string example = displayExampleSelector(fn.Name);
            if (summary.Contains(rawQuery, StringComparison.OrdinalIgnoreCase) ||
                example.Contains(rawQuery, StringComparison.OrdinalIgnoreCase))
            {
                return 4;
            }
        }

        if (hasAliases)
        {
            for (int i = 0; i < aliases.Length; i++)
            {
                if (aliases[i].ExcelName.Contains(rawQuery, StringComparison.OrdinalIgnoreCase) ||
                    (normQuery.Length > 0 && aliases[i].NormalizedKey.Contains(normQuery, StringComparison.Ordinal)))
                {
                    return 4;
                }
            }
        }

        return 0;
    }

    private static bool MatchesCategory(string functionName, DslFunctionCategory activeCategory)
    {
        if (activeCategory == DslFunctionCategory.All)
        {
            return true;
        }

        return DslFunctionMetadataCatalog.TryGetMetadata(functionName, out DslFunctionMetadata meta) &&
               meta.Category == activeCategory;
    }

    private static void AppendRange(ICollection<CalculatorFunctionInfo> destination, List<CalculatorFunctionInfo> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            destination.Add(items[i]);
        }
    }

    private static void NormalizeChars(ReadOnlySpan<char> source, Span<char> destination)
    {
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (c is >= 'A' and <= 'Z')
            {
                destination[i] = (char)(c + 32);
            }
            else if (c == '.')
            {
                destination[i] = '_';
            }
            else
            {
                destination[i] = c;
            }
        }
    }

    private static bool IsAsciiLetter(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z');

    private static bool IsExcelIdentifierChar(char c)
        => IsAsciiLetter(c) || (c is >= '0' and <= '9') || c == '_' || c == '.';

    private static ImmutableArray<DslExcelAliasEntry> BuildEntries()
    {
        return ImmutableArray.Create(
            // ---- V14 New 28 Excel-Equivalent Functions ----
            new DslExcelAliasEntry("SLOPE", "slope", "ols_slope", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("INTERCEPT", "intercept", "ols_intercept", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("RSQ", "rsq", "ols_rsq", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("FORECAST", "forecast", "ols_forecast", DslExcelCompatibility.SyntaxDiff, "ols_forecast(xNew, y, x)", null),
            new DslExcelAliasEntry("MIRR", "mirr", "mirr", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("RANK.EQ", "rank_eq", "arr_rank_eq", DslExcelCompatibility.SemanticDiff, "arr_rank_eq(a, 1)", "DslExcel_Warn_arr_rank_eq"),
            new DslExcelAliasEntry("PERCENTRANK.INC", "percentrank_inc", "arr_percent_rank", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("LARGE", "large", "arr_large", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("SMALL", "small", "arr_small", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("PERCENTILE.EXC", "percentile_exc", "stat_percentile_exc", DslExcelCompatibility.SyntaxDiff, "stat_percentile_exc(p, a)", null),
            new DslExcelAliasEntry("TRIMMEAN", "trimmean", "xl_trimmean", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("SUMIF", "sumif", "arr_sum_where", DslExcelCompatibility.SyntaxDiff, "arr_sum_where(values, mask)", null),
            new DslExcelAliasEntry("COUNTIF", "countif", "arr_count_where", DslExcelCompatibility.SyntaxDiff, "arr_count_where(mask)", null),
            new DslExcelAliasEntry("AVERAGEIF", "averageif", "arr_avg_where", DslExcelCompatibility.SyntaxDiff, "arr_avg_where(values, mask)", null),
            new DslExcelAliasEntry("MATCH", "match", "arr_match_exact", DslExcelCompatibility.SyntaxDiff, "arr_match_exact(target, a)", null),
            new DslExcelAliasEntry("ROUNDUP", "roundup", "round_up", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("ROUNDDOWN", "rounddown", "round_down", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("MROUND", "mround", "mround", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("DATE", "date", "date_serial", DslExcelCompatibility.SyntaxDiff, "date_serial(yyyy, mm, dd)", null),
            new DslExcelAliasEntry("YEAR", "year", "date_year", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("MONTH", "month", "date_month", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("DAY", "day", "date_day", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("WEEKDAY", "weekday", "date_weekday", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("EDATE", "edate", "date_edate", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("EOMONTH", "eomonth", "date_eomonth", DslExcelCompatibility.ExactMatch, null, null),

            // ---- Dotted Existing-DSL Aliases (4) ----
            new DslExcelAliasEntry("STDEV.S", "stdev_s", "stdev_s", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("STDEV.P", "stdev_p", "stdev_p", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("VAR.S", "var_s", "var_s", DslExcelCompatibility.ExactMatch, null, null),
            new DslExcelAliasEntry("VAR.P", "var_p", "var_p", DslExcelCompatibility.ExactMatch, null, null),

            // ---- Silent-Miscalculation Semantic Warnings (7 canonical DSL functions) ----
            new DslExcelAliasEntry("NPV", "npv", "npv", DslExcelCompatibility.SemanticDiff, "xl_npv", "DslExcel_Warn_npv"),
            new DslExcelAliasEntry("LOG", "log", "log", DslExcelCompatibility.SemanticDiff, "log(base, x)", "DslExcel_Warn_log"),
            new DslExcelAliasEntry("TRIMMEAN", "trimmed_mean", "trimmed_mean", DslExcelCompatibility.SemanticDiff, "xl_trimmean", "DslExcel_Warn_trimmed_mean"),
            new DslExcelAliasEntry("YEARFRAC", "yearfrac", "yearfrac", DslExcelCompatibility.SemanticDiff, "xl_yearfrac", "DslExcel_Warn_yearfrac"),
            new DslExcelAliasEntry("DATE", "date_serial", "date_serial", DslExcelCompatibility.SemanticDiff, "date_from_excel / date_to_excel", "DslExcel_Warn_date_serial"),
            new DslExcelAliasEntry("PERCENTILE.INC", "percentile_inc", "quantile", DslExcelCompatibility.SemanticDiff, "quantile(p, a)", "DslExcel_Warn_quantile"),
            new DslExcelAliasEntry("PERCENTILE.INC", "quantile", "quantile", DslExcelCompatibility.SemanticDiff, "quantile(p, a)", "DslExcel_Warn_quantile"),
            new DslExcelAliasEntry("RANK.EQ", "arr_rank_eq", "arr_rank_eq", DslExcelCompatibility.SemanticDiff, "arr_rank_eq(a, 1)", "DslExcel_Warn_arr_rank_eq"),

            // ---- Unsupported Excel Functions (12 Fixed) ----
            new DslExcelAliasEntry("IFERROR", "iferror", null, DslExcelCompatibility.Unsupported, "cond ? expr : fallback", null),
            new DslExcelAliasEntry("IFNA", "ifna", null, DslExcelCompatibility.Unsupported, "arr_match_exact(..., notFoundValue) / ?:", null),
            new DslExcelAliasEntry("STOCKHISTORY", "stockhistory", null, DslExcelCompatibility.Unsupported, "DslSymbolSeriesBinding (DateSerial)", null),
            new DslExcelAliasEntry("TODAY", "today", null, DslExcelCompatibility.Unsupported, "date_serial(yyyy, mm, dd)", null),
            new DslExcelAliasEntry("NOW", "now", null, DslExcelCompatibility.Unsupported, "date_serial(yyyy, mm, dd)", null),
            new DslExcelAliasEntry("RAND", "rand", null, DslExcelCompatibility.Unsupported, "rand_unif(n, seed) / rand_norm(n, seed)", null),
            new DslExcelAliasEntry("SLN", "sln", null, DslExcelCompatibility.Unsupported, "Out of scope (depreciation)", null),
            new DslExcelAliasEntry("DDB", "ddb", null, DslExcelCompatibility.Unsupported, "Out of scope (depreciation)", null),
            new DslExcelAliasEntry("SYD", "syd", null, DslExcelCompatibility.Unsupported, "Out of scope (depreciation)", null),
            new DslExcelAliasEntry("MODE", "mode", null, DslExcelCompatibility.Unsupported, "median / arr_unique", null),
            new DslExcelAliasEntry("WORKDAY", "workday", null, DslExcelCompatibility.Unsupported, "Out of scope (business-day calendar)", null),
            new DslExcelAliasEntry("NETWORKDAYS", "networkdays", null, DslExcelCompatibility.Unsupported, "Out of scope (business-day calendar)", null));
    }

    private static ImmutableArray<DslExcelAliasEntry> BuildSortedEntries(ImmutableArray<DslExcelAliasEntry> entries)
    {
        var copy = new DslExcelAliasEntry[entries.Length];
        entries.CopyTo(copy);
        Array.Sort(copy, static (a, b) => string.CompareOrdinal(a.NormalizedKey, b.NormalizedKey));
        for (int i = 1; i < copy.Length; i++)
        {
            if (string.Equals(copy[i - 1].NormalizedKey, copy[i].NormalizedKey, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Duplicate Excel alias key '{copy[i].NormalizedKey}'.");
            }
        }

        return ImmutableArray.Create(copy);
    }

    private static FrozenDictionary<string, DslExcelAliasEntry> BuildWarningIndex(ImmutableArray<DslExcelAliasEntry> entries)
    {
        var dict = new Dictionary<string, DslExcelAliasEntry>(StringComparer.Ordinal);
        for (int i = 0; i < entries.Length; i++)
        {
            DslExcelAliasEntry e = entries[i];
            if (!string.IsNullOrEmpty(e.DslFunctionName) && !string.IsNullOrEmpty(e.WarningKey))
            {
                dict[e.DslFunctionName] = e;
            }
        }

        return dict.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, ImmutableArray<DslExcelAliasEntry>> BuildFunctionIndex(ImmutableArray<DslExcelAliasEntry> entries)
    {
        var temp = new Dictionary<string, List<DslExcelAliasEntry>>(StringComparer.Ordinal);
        static void AddTarget(Dictionary<string, List<DslExcelAliasEntry>> map, string? name, DslExcelAliasEntry entry)
        {
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            if (!map.TryGetValue(name, out List<DslExcelAliasEntry>? list))
            {
                list = new List<DslExcelAliasEntry>();
                map[name] = list;
            }

            if (!list.Contains(entry))
            {
                list.Add(entry);
            }
        }

        for (int i = 0; i < entries.Length; i++)
        {
            DslExcelAliasEntry e = entries[i];
            AddTarget(temp, e.DslFunctionName, e);
            if (e.Kind == DslExcelCompatibility.SemanticDiff &&
                !string.IsNullOrEmpty(e.ReplacementHint) &&
                e.ReplacementHint.IndexOfAny(new[] { '(', ' ', '/' }) < 0)
            {
                AddTarget(temp, e.ReplacementHint, e);
            }
        }

        var result = new Dictionary<string, ImmutableArray<DslExcelAliasEntry>>(temp.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, List<DslExcelAliasEntry>> kv in temp)
        {
            result[kv.Key] = kv.Value.ToImmutableArray();
        }

        return result.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
