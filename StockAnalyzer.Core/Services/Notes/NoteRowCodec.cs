using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services.Search;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>
/// Pure, stateless normalization and conversion helpers shared across Note schema migration,
/// repository persistence, and query execution without introducing cross-service dependencies.
/// </summary>
public static class NoteRowCodec
{
    /// <summary>
    /// Normalizes a Note body or query text using NFKC and Unicode invariant lowercase
    /// while leaving the original Note.Body untouched.
    /// </summary>
    public static string NormalizeBody(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return string.Empty;
        }

        return TickerSearchTextNormalizer.NormalizeText(body).ToLowerInvariant();
    }

    internal static IEnumerable<string> EnumerateDistinctNormalizedSearchTerms(ImmutableArray<string> rawTerms)
    {
        if (rawTerms.IsDefaultOrEmpty)
        {
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string rawTerm in rawTerms)
        {
            string normalized = NormalizeBody(rawTerm);
            foreach (string term in normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (seen.Add(term))
                {
                    yield return term;
                }
            }
        }
    }

    /// <summary>
    /// Normalizes a raw hashtag string (with or without leading '#' / fullwidth '#') using NFKC,
    /// invariant lowercase, and grapheme-safe truncation to <see cref="HashtagExtractor.MaxHashtagLength"/>.
    /// </summary>
    public static string NormalizeTag(string? rawTag)
    {
        if (string.IsNullOrWhiteSpace(rawTag))
        {
            return string.Empty;
        }

        string trimmed = rawTag.Trim().TrimStart('#', '\uFF03');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        string normalized = TickerSearchTextNormalizer.NormalizeText(trimmed).ToLowerInvariant();
        return TickerSearchTextNormalizer.TruncateByGraphemeUtf16(normalized, HashtagExtractor.MaxHashtagLength);
    }

    /// <summary>
    /// Extracts hashtags via <see cref="HashtagExtractor.Extract"/> (preserving its exact tokenization),
    /// normalizes each tag, and deduplicates with <see cref="StringComparer.Ordinal"/> to prevent
    /// NoteHashtags primary-key collisions (e.g. #ev and fullwidth #ev).
    /// </summary>
    public static ImmutableArray<string> ExtractDistinctNormalizedTags(string? body)
    {
        ImmutableArray<string> extracted = HashtagExtractor.Extract(body);
        if (extracted.IsDefaultOrEmpty)
        {
            return ImmutableArray<string>.Empty;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var builder = ImmutableArray.CreateBuilder<string>(extracted.Length);

        for (int i = 0; i < extracted.Length; i++)
        {
            string normalized = NormalizeTag(extracted[i]);
            if (normalized.Length > 0 && seen.Add(normalized))
            {
                builder.Add(normalized);
                if (builder.Count >= HashtagExtractor.MaxHashtagCount)
                {
                    break;
                }
            }
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Canonicalizes a nullable related ticker symbol while returning null for empty/whitespace input.
    /// </summary>
    public static string? CanonicalizeTicker(string? relatedTicker)
    {
        if (string.IsNullOrWhiteSpace(relatedTicker))
        {
            return null;
        }

        return TickerSymbol.Canonicalize(relatedTicker);
    }

    /// <summary>
    /// Converts a <see cref="DateTime"/> value to UTC ticks for DST-safe SQLite keyset ordering and range predicates.
    /// Callers must pass explicit <see cref="DateTimeKind.Utc"/> or <see cref="DateTimeKind.Local"/>;
    /// <see cref="DateTimeKind.Unspecified"/> is interpreted as local time per <see cref="DateTime.ToUniversalTime"/>.
    /// </summary>
    public static long ToUtcTicks(DateTime value)
    {
        return value.Kind == DateTimeKind.Utc ? value.Ticks : value.ToUniversalTime().Ticks;
    }

    /// <summary>
    /// Parses an ISO-8601 round-trip ("o") timestamp string using <see cref="CultureInfo.InvariantCulture"/>.
    /// </summary>
    public static DateTime DeserializeDateTime(string value)
    {
        return DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }
}
