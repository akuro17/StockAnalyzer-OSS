using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace StockAnalyzer.Core.Services.Search;

public static class TickerSearchTextNormalizer
{
    public const int MaxRawQueryLength = 512;
    public const int MaxNormalizedQueryLength = 256;
    public const int MaxTokenLength = 64;
    public const int MaxUniqueTokenCount = 10;

    private const char BomChar = '\uFEFF';
    private const char ZeroWidthSpaceChar = '\u200B';

    /// <summary>
    /// Normalizes text for case-insensitive OrdinalIgnoreCase matching.
    /// ASCII strings take a zero-allocation fast path. BOM (U+FEFF) and zero-width space (U+200B)
    /// are stripped while preserving ZWJ (U+200D) and IVS selectors (U+E0100..U+E01EF).
    /// </summary>
    public static string NormalizeText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (Ascii.IsValid(value))
        {
            return value;
        }

        string cleaned = StripIgnoredFormatChars(value);
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        if (Ascii.IsValid(cleaned))
        {
            return cleaned;
        }

        return cleaned.Normalize(NormalizationForm.FormKC);
    }

    /// <summary>
    /// Copy-on-difference NFKC normalization: returns the original string reference
    /// when already normalized (wasModified = false), avoiding duplicate allocations.
    /// </summary>
    public static string NormalizeTextCopyOnDifference(string? value, out bool wasModified)
    {
        if (string.IsNullOrEmpty(value))
        {
            wasModified = false;
            return value ?? string.Empty;
        }

        if (Ascii.IsValid(value))
        {
            wasModified = false;
            return value;
        }

        string normalized = NormalizeText(value);
        if (string.Equals(normalized, value, StringComparison.Ordinal))
        {
            wasModified = false;
            return value;
        }

        wasModified = true;
        return normalized;
    }

    /// <summary>
    /// Validates and parses a raw user query in strict order:
    /// 1) null -> InvalidArgument;
    /// 2) raw length > 512 -> LimitExceeded;
    /// 3) strip BOM/ZWSP -> NFKC before splitting -> normalized length > 256 -> InvalidArgument;
    /// 4) trim Unicode whitespace -> empty -> InvalidArgument;
    /// 5) split on Unicode whitespace skipping empty -> each token 1..64 chars (else InvalidArgument)
    ///    -> dedupe preserving first-occurrence order (OrdinalIgnoreCase) -> unique count > 10 -> LimitExceeded.
    /// </summary>
    public static TickerSearchQueryParseResult ParseQuery(string? rawQuery)
    {
        if (rawQuery is null)
        {
            return TickerSearchQueryParseResult.Failure(
                TickerSearchQueryValidationError.InvalidArgument,
                "Query must not be null.");
        }

        if (rawQuery.Length > MaxRawQueryLength)
        {
            return TickerSearchQueryParseResult.Failure(
                TickerSearchQueryValidationError.LimitExceeded,
                $"Query length exceeds the maximum allowed {MaxRawQueryLength} characters.");
        }

        string normalized = NormalizeText(rawQuery);
        if (normalized.Length > MaxNormalizedQueryLength)
        {
            return TickerSearchQueryParseResult.Failure(
                TickerSearchQueryValidationError.InvalidArgument,
                $"Normalized query length exceeds the maximum allowed {MaxNormalizedQueryLength} characters.");
        }

        string trimmed = normalized.Trim();
        if (trimmed.Length == 0)
        {
            return TickerSearchQueryParseResult.Failure(
                TickerSearchQueryValidationError.InvalidArgument,
                "Query must contain at least one non-whitespace character.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ImmutableArray<string>.Builder uniqueTokens = ImmutableArray.CreateBuilder<string>(MaxUniqueTokenCount);
        bool exceededUniqueLimit = false;

        int index = 0;
        int length = trimmed.Length;
        while (index < length)
        {
            while (index < length && char.IsWhiteSpace(trimmed[index]))
            {
                index++;
            }

            if (index >= length)
            {
                break;
            }

            int start = index;
            while (index < length && !char.IsWhiteSpace(trimmed[index]))
            {
                index++;
            }

            int tokenLength = index - start;
            if (tokenLength > MaxTokenLength)
            {
                return TickerSearchQueryParseResult.Failure(
                    TickerSearchQueryValidationError.InvalidArgument,
                    $"Query token length exceeds the maximum allowed {MaxTokenLength} characters.");
            }

            string token = trimmed.Substring(start, tokenLength);
            if (seen.Add(token))
            {
                if (uniqueTokens.Count >= MaxUniqueTokenCount)
                {
                    exceededUniqueLimit = true;
                }
                else
                {
                    uniqueTokens.Add(token);
                }
            }
        }

        if (exceededUniqueLimit)
        {
            return TickerSearchQueryParseResult.Failure(
                TickerSearchQueryValidationError.LimitExceeded,
                $"Query contains more than the maximum allowed {MaxUniqueTokenCount} unique terms.");
        }

        ImmutableArray<string> finalTokens = uniqueTokens.DrainToImmutable();
        string normalizedQuery = JoinWithSpace(finalTokens);
        return TickerSearchQueryParseResult.Success(finalTokens, normalizedQuery);
    }

    /// <summary>
    /// Strips leading '#' characters from normalized tokens for hashtag matching,
    /// omitting empty results and deduplicating with OrdinalIgnoreCase.
    /// Callers searching Hashtags exclusively should treat an empty result as invalid/no-match.
    /// </summary>
    public static ImmutableArray<string> PrepareHashtagTokens(ImmutableArray<string> normalizedTokens)
    {
        if (normalizedTokens.IsDefaultOrEmpty)
        {
            return ImmutableArray<string>.Empty;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ImmutableArray<string>.Builder builder = ImmutableArray.CreateBuilder<string>(normalizedTokens.Length);
        for (int i = 0; i < normalizedTokens.Length; i++)
        {
            string stripped = normalizedTokens[i].TrimStart('#');
            if (stripped.Length > 0 && seen.Add(stripped))
            {
                builder.Add(stripped);
            }
        }

        return builder.DrainToImmutable();
    }

    /// <summary>
    /// Truncates text to at most maxUtf16Units UTF-16 code units without splitting
    /// surrogate pairs, IVS selectors, ZWJ sequences, or combining marks.
    /// </summary>
    public static string TruncateByGraphemeUtf16(string? value, int maxUtf16Units)
    {
        if (string.IsNullOrEmpty(value) || maxUtf16Units <= 0)
        {
            return string.Empty;
        }

        if (value.Length <= maxUtf16Units)
        {
            return value;
        }

        ReadOnlySpan<char> span = value.AsSpan();
        int offset = 0;
        while (offset < span.Length)
        {
            int elemLen = StringInfo.GetNextTextElementLength(span.Slice(offset));
            if (elemLen <= 0 || offset + elemLen > maxUtf16Units)
            {
                break;
            }

            offset += elemLen;
        }

        return offset == 0 ? string.Empty : value.Substring(0, offset);
    }

    private static string JoinWithSpace(ImmutableArray<string> tokens)
    {
        if (tokens.IsDefaultOrEmpty)
        {
            return string.Empty;
        }

        if (tokens.Length == 1)
        {
            return tokens[0];
        }

        int totalLength = tokens.Length - 1;
        for (int i = 0; i < tokens.Length; i++)
        {
            totalLength += tokens[i].Length;
        }

        var builder = new StringBuilder(totalLength);
        builder.Append(tokens[0]);
        for (int i = 1; i < tokens.Length; i++)
        {
            builder.Append(' ');
            builder.Append(tokens[i]);
        }

        return builder.ToString();
    }

    private static string StripIgnoredFormatChars(string value)
    {
        int firstIgnored = -1;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == BomChar || c == ZeroWidthSpaceChar)
            {
                firstIgnored = i;
                break;
            }
        }

        if (firstIgnored < 0)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length - 1);
        builder.Append(value, 0, firstIgnored);
        for (int i = firstIgnored + 1; i < value.Length; i++)
        {
            char c = value[i];
            if (c != BomChar && c != ZeroWidthSpaceChar)
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
