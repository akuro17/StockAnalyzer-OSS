using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Threading;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services.Search.Query;

namespace StockAnalyzer.Core.Services.Search;

public sealed class TickerSearchEngine
{
    public const int MaxSnippetsPerTicker = 3;
    public const int SnippetContextGraphemes = 40;
    public const int SnippetMaxMergedGraphemes = 100;
    public const int SnippetMaxMergedOrigUtf16Units = 78;
    public const int SnippetMaxUtf16Units = 80;

    private const string Ellipsis = "\u2026";
    private const int MaxBitmaskTokens = 32;

    public ImmutableArray<TickerSearchMatch> Search(
        IReadOnlyList<string> universeSymbols,
        IReadOnlyDictionary<string, TickerSearchRecord> recordsBySymbol,
        TickerSearchRequest request,
        IReadOnlyList<Note>? notes = null,
        CancellationToken cancellationToken = default)
    {
        if (universeSymbols is null)
        {
            throw new ArgumentNullException(nameof(universeSymbols));
        }

        if (recordsBySymbol is null)
        {
            throw new ArgumentNullException(nameof(recordsBySymbol));
        }

        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        if (universeSymbols.Count == 0
            || request.NormalizedTokens.IsDefaultOrEmpty
            || request.SearchFields.IsDefaultOrEmpty)
        {
            return ImmutableArray<TickerSearchMatch>.Empty;
        }

        if (request.NormalizedTokens.Length > MaxBitmaskTokens)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                $"NormalizedTokens count exceeds the supported maximum of {MaxBitmaskTokens}.");
        }

        List<TickerSearchField> activeFields = DeduplicateFields(
            request.SearchFields,
            out _,
            out bool includesNotes,
            out bool includesHashtags);
        if (activeFields.Count == 0)
        {
            return ImmutableArray<TickerSearchMatch>.Empty;
        }

        ImmutableArray<string> hashtagTokens = TickerSearchTextNormalizer.PrepareHashtagTokens(request.NormalizedTokens);
        bool isHashtagsOnly = activeFields.Count == 1 && activeFields[0] == TickerSearchField.Hashtags;
        if (isHashtagsOnly && hashtagTokens.IsEmpty)
        {
            return ImmutableArray<TickerSearchMatch>.Empty;
        }

        uint[]? hashtagTokenMasks = hashtagTokens.Length > 0
            ? BuildHashtagTokenOriginalMasks(request.NormalizedTokens, hashtagTokens)
            : null;

        Dictionary<string, List<Note>>? notesBySymbol = (includesNotes || includesHashtags) && notes is not null && notes.Count > 0
            ? BuildNotesBySymbol(notes)
            : null;

        uint allTokensMask = request.NormalizedTokens.Length == MaxBitmaskTokens
            ? uint.MaxValue
            : (1u << request.NormalizedTokens.Length) - 1u;

        var seenSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matches = new List<TickerSearchMatch>();

        for (int i = 0; i < universeSymbols.Count; i++)
        {
            if ((i & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            string rawSymbol = universeSymbols[i];
            if (string.IsNullOrWhiteSpace(rawSymbol))
            {
                continue;
            }

            string canonicalSymbol = TickerSymbol.Canonicalize(rawSymbol);
            if (!seenSymbols.Add(canonicalSymbol))
            {
                continue;
            }

            recordsBySymbol.TryGetValue(canonicalSymbol, out TickerSearchRecord? record);
            List<Note>? symbolNotes = null;
            if (notesBySymbol is not null)
            {
                notesBySymbol.TryGetValue(canonicalSymbol, out symbolNotes);
            }

            TickerSearchMatch? match = EvaluateTicker(
                canonicalSymbol,
                record,
                symbolNotes,
                activeFields,
                request,
                hashtagTokens,
                hashtagTokenMasks,
                allTokensMask);

            if (match is not null)
            {
                matches.Add(match);
            }
        }

        if (matches.Count == 0)
        {
            return ImmutableArray<TickerSearchMatch>.Empty;
        }

        matches.Sort(request.SortBy switch
        {
            TickerSearchSortBy.Symbol => CompareBySymbol,
            TickerSearchSortBy.Relevance => CompareByRelevance,
            _ => CompareByMatchCount
        });

        return ToImmutableArray(matches);
    }

    public ImmutableArray<TickerSearchMatch> SearchAdvanced(
        IReadOnlyList<string> universeSymbols,
        IReadOnlyDictionary<string, TickerSearchRecord> recordsBySymbol,
        TickerSearchRequest request,
        AndQueryNode root,
        IReadOnlyList<Note>? notes,
        bool metadataAvailable,
        bool notesAvailable,
        IReadOnlySet<string> unreadableMetadataSymbols,
        IReadOnlySet<string>? unreadableLongTextSymbols,
        CancellationToken cancellationToken,
        out AdvancedSearchIssue issue)
    {
        issue = AdvancedSearchIssue.None;
        List<TickerSearchField> fields = DeduplicateFields(request.SearchFields, out _, out bool includesNotes, out bool includesHashtags);
        if (universeSymbols.Count == 0 || fields.Count == 0)
        {
            return ImmutableArray<TickerSearchMatch>.Empty;
        }

        Dictionary<string, List<Note>>? notesBySymbol = notesAvailable && (includesNotes || includesHashtags) && notes is { Count: > 0 }
            ? BuildNotesBySymbol(notes)
            : null;
        var matches = new List<TickerSearchMatch>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] scoringTokens = ArrayPool<string>.Shared.Rent(AstQueryParser.MaxLeafTerms);
        try
        {
            foreach (string rawSymbol in universeSymbols)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(rawSymbol))
                {
                    continue;
                }

                string symbol = TickerSymbol.Canonicalize(rawSymbol);
                if (!seen.Add(symbol))
                {
                    continue;
                }

                recordsBySymbol.TryGetValue(symbol, out TickerSearchRecord? record);
                List<Note>? symbolNotes = null;
                notesBySymbol?.TryGetValue(symbol, out symbolNotes);
                List<string>? hashtags = includesHashtags && symbolNotes is not null ? CollectUniqueSortedHashtags(symbolNotes) : null;
                TickerSearchMatch? match = AstQueryEvaluator.EvaluateTicker(
                    root, symbol, record, symbolNotes, hashtags, fields,
                    metadataAvailable && !unreadableMetadataSymbols.Contains(symbol),
                    unreadableLongTextSymbols?.Contains(symbol) != true,
                    notesAvailable, scoringTokens, cancellationToken, out AdvancedSearchIssue tickerIssue);
                issue |= tickerIssue;
                if (match is not null)
                {
                    matches.Add(match);
                }
            }
        }
        finally
        {
            ArrayPool<string>.Shared.Return(scoringTokens, clearArray: true);
        }

        // Callers must not receive a partial list if any ticker could change membership or rank.
        if (issue != AdvancedSearchIssue.None)
        {
            return ImmutableArray<TickerSearchMatch>.Empty;
        }

        matches.Sort(request.SortBy switch
        {
            TickerSearchSortBy.Symbol => CompareBySymbol,
            TickerSearchSortBy.Relevance => CompareByRelevance,
            _ => CompareByMatchCount,
        });
        return ToImmutableArray(matches);
    }

    /// <summary>
    /// Extracts snippets for a single ticker on demand so callers can run Search with
    /// SnippetOptions = null, sort and page the matches, and extract snippets only for the visible slice.
    /// </summary>
    public ImmutableArray<TickerSearchSnippet> ExtractSnippets(
        TickerSearchRecord? record,
        string symbol,
        TickerSearchRequest request,
        IReadOnlyList<Note>? symbolNotes = null)
    {
        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        if (string.IsNullOrWhiteSpace(symbol)
            || request.NormalizedTokens.IsDefaultOrEmpty
            || request.SearchFields.IsDefaultOrEmpty)
        {
            return ImmutableArray<TickerSearchSnippet>.Empty;
        }

        string canonicalSymbol = TickerSymbol.Canonicalize(symbol);
        List<TickerSearchField> activeFields = DeduplicateFields(
            request.SearchFields,
            out int activeFieldMask,
            out bool includesNotes,
            out bool includesHashtags);
        if (activeFields.Count == 0)
        {
            return ImmutableArray<TickerSearchSnippet>.Empty;
        }

        ImmutableArray<string> hashtagTokens = TickerSearchTextNormalizer.PrepareHashtagTokens(request.NormalizedTokens);
        bool isHashtagsOnly = activeFields.Count == 1 && activeFields[0] == TickerSearchField.Hashtags;
        if (isHashtagsOnly && hashtagTokens.IsEmpty)
        {
            return ImmutableArray<TickerSearchSnippet>.Empty;
        }

        List<Note>? filteredSortedNotes = null;
        List<string>? sortedHashtags = null;
        if ((includesNotes || includesHashtags) && symbolNotes is not null && symbolNotes.Count > 0)
        {
            filteredSortedNotes = FilterAndSortNotesForSymbol(symbolNotes, canonicalSymbol);
            if (includesHashtags && filteredSortedNotes.Count > 0 && hashtagTokens.Length > 0)
            {
                sortedHashtags = CollectUniqueSortedHashtags(filteredSortedNotes);
            }
        }

        TickerSearchSnippetOptions options = request.SnippetOptions ?? TickerSearchSnippetOptions.Default;
        return ExtractSnippetsForTicker(
            canonicalSymbol,
            record,
            filteredSortedNotes,
            sortedHashtags,
            activeFieldMask,
            request.NormalizedTokens,
            hashtagTokens,
            options);
    }

    internal static int SaturateToInt32(long value)
    {
        if (value >= int.MaxValue)
        {
            return int.MaxValue;
        }

        if (value <= int.MinValue)
        {
            return int.MinValue;
        }

        return (int)value;
    }

    internal static ImmutableArray<string> ExtractSnippetsForText(
        string? originalText,
        ImmutableArray<string> tokens,
        int maxSnippets = MaxSnippetsPerTicker)
    {
        if (maxSnippets <= 0 || string.IsNullOrEmpty(originalText) || tokens.IsDefaultOrEmpty)
        {
            return ImmutableArray<string>.Empty;
        }

        TickerSearchSnippetOptions options = maxSnippets == MaxSnippetsPerTicker
            ? TickerSearchSnippetOptions.Default
            : TickerSearchSnippetOptions.Default with { MaxSnippetsPerTicker = maxSnippets };

        var results = new List<string>(maxSnippets);
        AppendSnippetsForText(originalText, tokens, maxSnippets, options, results);
        return results.Count == 0
            ? ImmutableArray<string>.Empty
            : ToImmutableArray(results);
    }

    private static TickerSearchMatch? EvaluateTicker(
        string canonicalSymbol,
        TickerSearchRecord? record,
        List<Note>? symbolNotes,
        List<TickerSearchField> activeFields,
        TickerSearchRequest request,
        ImmutableArray<string> hashtagTokens,
        uint[]? hashtagTokenMasks,
        uint allTokensMask)
    {
        uint matchedMask = 0u;
        int matchedFieldMask = 0;
        long totalMatchCountLong = 0;
        long structuredMatchCountLong = 0;
        Dictionary<TickerSearchField, int>? fieldMatchCounts = null;
        List<TickerSearchField>? matchedFields = null;
        List<string>? cachedSortedHashtags = null;

        for (int i = 0; i < activeFields.Count; i++)
        {
            TickerSearchField field = activeFields[i];
            long fieldCount = 0;

            switch (field)
            {
                case TickerSearchField.Symbol:
                    fieldCount = EvaluateSingleText(canonicalSymbol, request.NormalizedTokens, ref matchedMask);
                    break;
                case TickerSearchField.ShortName:
                    fieldCount = EvaluateSingleText(record?.ShortName, request.NormalizedTokens, ref matchedMask);
                    break;
                case TickerSearchField.LongName:
                    fieldCount = EvaluateSingleText(record?.LongName, request.NormalizedTokens, ref matchedMask);
                    break;
                case TickerSearchField.Sector:
                    fieldCount = EvaluateSingleText(record?.Sector, request.NormalizedTokens, ref matchedMask);
                    break;
                case TickerSearchField.Industry:
                    fieldCount = EvaluateSingleText(record?.Industry, request.NormalizedTokens, ref matchedMask);
                    break;
                case TickerSearchField.LongBusinessSummary:
                    fieldCount = EvaluateSingleText(record?.LongBusinessSummary, request.NormalizedTokens, ref matchedMask);
                    break;
                case TickerSearchField.Reminder:
                    fieldCount = EvaluateSingleText(record?.Reminder, request.NormalizedTokens, ref matchedMask);
                    break;
                case TickerSearchField.Tag:
                    fieldCount = EvaluateTagField(record?.Tag, request.NormalizedTokens, ref matchedMask);
                    break;
                case TickerSearchField.Notes:
                    fieldCount = EvaluateNotesField(symbolNotes, request.NormalizedTokens, ref matchedMask);
                    break;
                case TickerSearchField.Hashtags:
                    if (symbolNotes is not null && hashtagTokens.Length > 0)
                    {
                        cachedSortedHashtags = CollectUniqueSortedHashtags(symbolNotes);
                        fieldCount = EvaluateHashtagsField(cachedSortedHashtags, hashtagTokens, hashtagTokenMasks, ref matchedMask);
                    }
                    break;
                case TickerSearchField.NotesCache:
                    fieldCount = EvaluateSingleText(record?.NotesCache, request.NormalizedTokens, ref matchedMask);
                    break;
            }

            if (fieldCount > 0)
            {
                fieldMatchCounts ??= new Dictionary<TickerSearchField, int>(activeFields.Count);
                matchedFields ??= new List<TickerSearchField>(activeFields.Count);

                fieldMatchCounts[field] = SaturateToInt32(fieldCount);
                matchedFields.Add(field);
                matchedFieldMask |= 1 << (int)field;

                totalMatchCountLong += fieldCount;
                if (IsStructuredSearchField(field))
                {
                    structuredMatchCountLong += fieldCount;
                }
            }
        }

        bool isMatch = request.MatchMode == TickerSearchMatchMode.All
            ? matchedMask == allTokensMask
            : matchedMask != 0u;

        if (!isMatch || fieldMatchCounts is null || matchedFields is null || totalMatchCountLong <= 0)
        {
            return null;
        }

        ImmutableArray<TickerSearchSnippet> snippets = request.SnippetOptions is not null
            ? ExtractSnippetsForTicker(
                canonicalSymbol,
                record,
                symbolNotes,
                cachedSortedHashtags,
                matchedFieldMask,
                request.NormalizedTokens,
                hashtagTokens,
                request.SnippetOptions)
            : ImmutableArray<TickerSearchSnippet>.Empty;

        return new TickerSearchMatch(
            Symbol: canonicalSymbol,
            ShortName: record?.ShortName,
            LongName: record?.LongName,
            Sector: record?.Sector,
            Industry: record?.Industry,
            MatchedFields: ToImmutableArray(matchedFields),
            MatchCount: SaturateToInt32(totalMatchCountLong),
            StructuredMatchCount: SaturateToInt32(structuredMatchCountLong),
            FieldMatchCounts: fieldMatchCounts,
            Snippets: snippets);
    }

    private static long EvaluateSingleText(
        string? rawValue,
        ImmutableArray<string> tokens,
        ref uint matchedMask)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return 0;
        }

        string normalized = TickerSearchTextNormalizer.NormalizeText(rawValue);
        return CountNonOverlappingMatches(normalized.AsSpan(), tokens.AsSpan(), tokenOriginalMasks: null, ref matchedMask);
    }

    private static long EvaluateTagField(
        string? rawTags,
        ImmutableArray<string> tokens,
        ref uint matchedMask)
    {
        if (string.IsNullOrWhiteSpace(rawTags))
        {
            return 0;
        }

        long count = 0;
        foreach (ReadOnlySpan<char> tagSpan in new TagTokenEnumerator(rawTags.AsSpan()))
        {
            if (Ascii.IsValid(tagSpan))
            {
                count += CountNonOverlappingMatches(tagSpan, tokens.AsSpan(), tokenOriginalMasks: null, ref matchedMask);
            }
            else
            {
                string normalizedTag = TickerSearchTextNormalizer.NormalizeText(tagSpan.ToString());
                count += CountNonOverlappingMatches(normalizedTag.AsSpan(), tokens.AsSpan(), tokenOriginalMasks: null, ref matchedMask);
            }
        }

        return count;
    }

    private static long EvaluateNotesField(
        List<Note>? symbolNotes,
        ImmutableArray<string> tokens,
        ref uint matchedMask)
    {
        if (symbolNotes is null || symbolNotes.Count == 0)
        {
            return 0;
        }

        long count = 0;
        for (int i = 0; i < symbolNotes.Count; i++)
        {
            string body = symbolNotes[i].Body;
            if (string.IsNullOrWhiteSpace(body))
            {
                continue;
            }

            string normalizedBody = TickerSearchTextNormalizer.NormalizeText(body);
            count += CountNonOverlappingMatches(normalizedBody.AsSpan(), tokens.AsSpan(), tokenOriginalMasks: null, ref matchedMask);
        }

        return count;
    }

    private static long EvaluateHashtagsField(
        List<string> sortedHashtags,
        ImmutableArray<string> hashtagTokens,
        uint[]? hashtagTokenMasks,
        ref uint matchedMask)
    {
        if (sortedHashtags.Count == 0 || hashtagTokens.Length == 0)
        {
            return 0;
        }

        long count = 0;
        for (int i = 0; i < sortedHashtags.Count; i++)
        {
            string normalizedTag = TickerSearchTextNormalizer.NormalizeText(sortedHashtags[i]);
            count += CountNonOverlappingMatches(normalizedTag.AsSpan(), hashtagTokens.AsSpan(), hashtagTokenMasks, ref matchedMask);
        }

        return count;
    }

    internal static bool IsStructuredSearchField(TickerSearchField field) =>
        field is TickerSearchField.LongBusinessSummary or TickerSearchField.ShortName or TickerSearchField.LongName;

    internal static long CountAdvancedPositiveHits(ReadOnlySpan<char> normalizedText, ReadOnlySpan<string> tokens)
    {
        uint unused = 0;
        return CountNonOverlappingMatches(normalizedText, tokens, tokenOriginalMasks: null, ref unused);
    }

    private static long CountNonOverlappingMatches(
        ReadOnlySpan<char> normalizedText,
        ReadOnlySpan<string> tokens,
        uint[]? tokenOriginalMasks,
        ref uint matchedMask)
    {
        if (normalizedText.IsEmpty || tokens.IsEmpty)
        {
            return 0;
        }

        long count = 0;
        int pos = 0;
        int textLength = normalizedText.Length;

        while (pos < textLength)
        {
            int bestStart = int.MaxValue;
            int bestLength = 0;
            int bestTokenIndex = -1;
            ReadOnlySpan<char> remaining = normalizedText.Slice(pos);

            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i];
                if (token.Length == 0)
                {
                    continue;
                }

                int relIndex = remaining.IndexOf(token.AsSpan(), StringComparison.OrdinalIgnoreCase);
                if (relIndex < 0)
                {
                    continue;
                }

                int index = pos + relIndex;

                // On the first pass from pos == 0, every token that appears anywhere in the text
                // satisfies Hit(x, f, w) even if a longer or earlier token wins the greedy overlap.
                if (pos == 0)
                {
                    matchedMask |= tokenOriginalMasks is not null
                        ? tokenOriginalMasks[i]
                        : (1u << i);
                }

                if (index < bestStart || (index == bestStart && token.Length > bestLength))
                {
                    bestStart = index;
                    bestLength = token.Length;
                    bestTokenIndex = i;
                }
            }

            if (bestTokenIndex < 0)
            {
                break;
            }

            count++;
            matchedMask |= tokenOriginalMasks is not null
                ? tokenOriginalMasks[bestTokenIndex]
                : (1u << bestTokenIndex);

            pos = bestStart + Math.Max(1, bestLength);
        }

        return count;
    }

    private static ImmutableArray<TickerSearchSnippet> ExtractSnippetsForTicker(
        string canonicalSymbol,
        TickerSearchRecord? record,
        List<Note>? symbolNotes,
        List<string>? cachedSortedHashtags,
        int eligibleFieldMask,
        ImmutableArray<string> tokens,
        ImmutableArray<string> hashtagTokens,
        TickerSearchSnippetOptions options)
    {
        int maxSnippets = options.MaxSnippetsPerTicker;
        var snippets = new List<TickerSearchSnippet>(maxSnippets);
        var fieldTexts = new List<string>(maxSnippets);

        ImmutableArray<TickerSearchField> priorityOrder = TickerSearchFieldNames.SnippetPriorityOrder;
        for (int i = 0; i < priorityOrder.Length && snippets.Count < maxSnippets; i++)
        {
            TickerSearchField field = priorityOrder[i];
            if ((eligibleFieldMask & (1 << (int)field)) == 0)
            {
                continue;
            }

            int remaining = maxSnippets - snippets.Count;
            fieldTexts.Clear();

            switch (field)
            {
                case TickerSearchField.LongBusinessSummary:
                    AppendSnippetsForText(record?.LongBusinessSummary, tokens, remaining, options, fieldTexts);
                    break;
                case TickerSearchField.Notes:
                    if (symbolNotes is not null)
                    {
                        for (int n = 0; n < symbolNotes.Count && fieldTexts.Count < remaining; n++)
                        {
                            AppendSnippetsForText(
                                symbolNotes[n].Body,
                                tokens,
                                remaining - fieldTexts.Count,
                                options,
                                fieldTexts);
                        }
                    }
                    break;
                case TickerSearchField.NotesCache:
                    AppendSnippetsForText(record?.NotesCache, tokens, remaining, options, fieldTexts);
                    break;
                case TickerSearchField.Reminder:
                    AppendSnippetsForText(record?.Reminder, tokens, remaining, options, fieldTexts);
                    break;
                case TickerSearchField.LongName:
                    AppendSnippetsForText(record?.LongName, tokens, remaining, options, fieldTexts);
                    break;
                case TickerSearchField.ShortName:
                    AppendSnippetsForText(record?.ShortName, tokens, remaining, options, fieldTexts);
                    break;
                case TickerSearchField.Sector:
                    AppendSnippetsForText(record?.Sector, tokens, remaining, options, fieldTexts);
                    break;
                case TickerSearchField.Industry:
                    AppendSnippetsForText(record?.Industry, tokens, remaining, options, fieldTexts);
                    break;
                case TickerSearchField.Tag:
                    if (!string.IsNullOrWhiteSpace(record?.Tag))
                    {
                        foreach (ReadOnlySpan<char> tagSpan in new TagTokenEnumerator(record.Tag.AsSpan()))
                        {
                            if (fieldTexts.Count >= remaining)
                            {
                                break;
                            }

                            AppendSnippetsForText(
                                tagSpan.ToString(),
                                tokens,
                                remaining - fieldTexts.Count,
                                options,
                                fieldTexts);
                        }
                    }
                    break;
                case TickerSearchField.Hashtags:
                    if (cachedSortedHashtags is not null && hashtagTokens.Length > 0)
                    {
                        for (int h = 0; h < cachedSortedHashtags.Count && fieldTexts.Count < remaining; h++)
                        {
                            AppendSnippetsForText(
                                cachedSortedHashtags[h],
                                hashtagTokens,
                                remaining - fieldTexts.Count,
                                options,
                                fieldTexts);
                        }
                    }
                    break;
                case TickerSearchField.Symbol:
                    AppendSnippetsForText(canonicalSymbol, tokens, remaining, options, fieldTexts);
                    break;
            }

            if (fieldTexts.Count > 0)
            {
                string fieldName = TickerSearchFieldNames.ToJsonName(field);
                for (int s = 0; s < fieldTexts.Count && snippets.Count < maxSnippets; s++)
                {
                    snippets.Add(new TickerSearchSnippet(field, fieldName, fieldTexts[s]));
                }
            }
        }

        return snippets.Count == 0
            ? ImmutableArray<TickerSearchSnippet>.Empty
            : ToImmutableArray(snippets);
    }

    private static void AppendSnippetsForText(
        string? originalText,
        ImmutableArray<string> tokens,
        int maxSnippets,
        TickerSearchSnippetOptions options,
        List<string> destination)
    {
        if (maxSnippets <= 0 || string.IsNullOrEmpty(originalText) || tokens.IsDefaultOrEmpty)
        {
            return;
        }

        // Fast path: pure ASCII without CR has 1:1 grapheme-to-UTF-16 mapping (no CRLF grapheme pair).
        ReadOnlySpan<char> origSpan = originalText.AsSpan();
        if (Ascii.IsValid(origSpan) && origSpan.IndexOf('\r') < 0)
        {
            AppendAsciiSnippetsForText(originalText, origSpan, tokens, maxSnippets, options, destination);
            return;
        }

        var gOrigStart = new List<int>();
        var gOrigEnd = new List<int>();
        var normBuilder = new StringBuilder(originalText.Length);
        var normToGrapheme = new List<int>(originalText.Length);

        int offset = 0;
        while (offset < origSpan.Length)
        {
            int elemLen = StringInfo.GetNextTextElementLength(origSpan.Slice(offset));
            if (elemLen <= 0)
            {
                break;
            }

            int elemEnd = offset + elemLen;
            int graphemeIndex = gOrigStart.Count;

            gOrigStart.Add(offset);
            gOrigEnd.Add(elemEnd);

            ReadOnlySpan<char> elemSpan = origSpan.Slice(offset, elemLen);
            if (Ascii.IsValid(elemSpan))
            {
                normBuilder.Append(elemSpan);
                for (int k = 0; k < elemLen; k++)
                {
                    normToGrapheme.Add(graphemeIndex);
                }
            }
            else
            {
                string normElem = TickerSearchTextNormalizer.NormalizeText(originalText.Substring(offset, elemLen));
                for (int k = 0; k < normElem.Length; k++)
                {
                    normBuilder.Append(normElem[k]);
                    normToGrapheme.Add(graphemeIndex);
                }
            }

            offset = elemEnd;
        }

        int graphemeCount = gOrigStart.Count;
        if (graphemeCount == 0 || normToGrapheme.Count == 0)
        {
            return;
        }

        string normalizedFull = normBuilder.ToString();
        ReadOnlySpan<char> normSpan = normalizedFull.AsSpan();
        var windows = new List<(int Ws, int We, int MatchStart, int MatchEnd)>(maxSnippets);

        int pos = 0;
        int normLength = normSpan.Length;
        while (pos < normLength)
        {
            int bestStart = int.MaxValue;
            int bestLength = 0;
            int bestTokenIndex = -1;
            ReadOnlySpan<char> remaining = normSpan.Slice(pos);

            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i];
                if (token.Length == 0)
                {
                    continue;
                }

                int relIndex = remaining.IndexOf(token.AsSpan(), StringComparison.OrdinalIgnoreCase);
                if (relIndex < 0)
                {
                    continue;
                }

                int index = pos + relIndex;
                if (index < bestStart || (index == bestStart && token.Length > bestLength))
                {
                    bestStart = index;
                    bestLength = token.Length;
                    bestTokenIndex = i;
                }
            }

            if (bestTokenIndex < 0)
            {
                break;
            }

            int matchEndNorm = Math.Min(normToGrapheme.Count, bestStart + bestLength);
            int gStart = normToGrapheme[bestStart];
            int gEnd = Math.Min(graphemeCount, normToGrapheme[matchEndNorm - 1] + 1);

            int ws = Math.Max(0, gStart - options.ContextGraphemes);
            int we = Math.Min(graphemeCount, gEnd + options.ContextGraphemes);

            if (windows.Count > 0)
            {
                (int prevWs, int prevWe, int prevMatchStart, int prevMatchEnd) = windows[windows.Count - 1];
                if (ws <= prevWe)
                {
                    int mergedWe = Math.Max(prevWe, we);
                    int mergedGraphemes = mergedWe - prevWs;
                    int mergedUtf16Units = gOrigEnd[mergedWe - 1] - gOrigStart[prevWs];
                    if (mergedGraphemes <= options.MaxMergedGraphemes
                        && mergedUtf16Units <= options.MaxMergedOrigUtf16Units)
                    {
                        windows[windows.Count - 1] = (prevWs, mergedWe, prevMatchStart, prevMatchEnd);
                    }
                    else if (windows.Count < maxSnippets)
                    {
                        windows.Add((ws, we, gStart, gEnd));
                    }
                    else
                    {
                        break;
                    }
                }
                else if (windows.Count < maxSnippets)
                {
                    windows.Add((ws, we, gStart, gEnd));
                }
                else
                {
                    break;
                }
            }
            else
            {
                windows.Add((ws, we, gStart, gEnd));
            }

            pos = bestStart + Math.Max(1, bestLength);
        }

        for (int i = 0; i < windows.Count; i++)
        {
            (int ws, int we, int matchStart, int matchEnd) = windows[i];
            destination.Add(FormatSnippetWindow(
                originalText,
                gOrigStart,
                gOrigEnd,
                graphemeCount,
                ws,
                we,
                matchStart,
                matchEnd,
                options.MaxUtf16Units));
        }
    }

    private static void AppendAsciiSnippetsForText(
        string originalText,
        ReadOnlySpan<char> origSpan,
        ImmutableArray<string> tokens,
        int maxSnippets,
        TickerSearchSnippetOptions options,
        List<string> destination)
    {
        int textLength = origSpan.Length;
        var windows = new List<(int Ws, int We, int MatchStart, int MatchEnd)>(maxSnippets);

        int pos = 0;
        while (pos < textLength)
        {
            int bestStart = int.MaxValue;
            int bestLength = 0;
            int bestTokenIndex = -1;
            ReadOnlySpan<char> remaining = origSpan.Slice(pos);

            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i];
                if (token.Length == 0)
                {
                    continue;
                }

                int relIndex = remaining.IndexOf(token.AsSpan(), StringComparison.OrdinalIgnoreCase);
                if (relIndex < 0)
                {
                    continue;
                }

                int index = pos + relIndex;
                if (index < bestStart || (index == bestStart && token.Length > bestLength))
                {
                    bestStart = index;
                    bestLength = token.Length;
                    bestTokenIndex = i;
                }
            }

            if (bestTokenIndex < 0)
            {
                break;
            }

            int gStart = bestStart;
            int gEnd = Math.Min(textLength, bestStart + bestLength);
            int ws = Math.Max(0, gStart - options.ContextGraphemes);
            int we = Math.Min(textLength, gEnd + options.ContextGraphemes);

            if (windows.Count > 0)
            {
                (int prevWs, int prevWe, int prevMatchStart, int prevMatchEnd) = windows[windows.Count - 1];
                if (ws <= prevWe)
                {
                    int mergedWe = Math.Max(prevWe, we);
                    int mergedLength = mergedWe - prevWs;
                    if (mergedLength <= options.MaxMergedGraphemes
                        && mergedLength <= options.MaxMergedOrigUtf16Units)
                    {
                        windows[windows.Count - 1] = (prevWs, mergedWe, prevMatchStart, prevMatchEnd);
                    }
                    else if (windows.Count < maxSnippets)
                    {
                        windows.Add((ws, we, gStart, gEnd));
                    }
                    else
                    {
                        break;
                    }
                }
                else if (windows.Count < maxSnippets)
                {
                    windows.Add((ws, we, gStart, gEnd));
                }
                else
                {
                    break;
                }
            }
            else
            {
                windows.Add((ws, we, gStart, gEnd));
            }

            pos = bestStart + Math.Max(1, bestLength);
        }

        for (int i = 0; i < windows.Count; i++)
        {
            (int ws, int we, int matchStart, int matchEnd) = windows[i];
            destination.Add(FormatAsciiSnippetWindow(
                originalText,
                textLength,
                ws,
                we,
                matchStart,
                matchEnd,
                options.MaxUtf16Units));
        }
    }

    private static string FormatAsciiSnippetWindow(
        string originalText,
        int textLength,
        int ws,
        int we,
        int matchStart,
        int matchEnd,
        int maxUtf16Units)
    {
        int curWs = ws;
        int curWe = we;

        bool hasPrefix = curWs > 0;
        bool hasSuffix = curWe < textLength;
        int totalLength = (hasPrefix ? 1 : 0) + (curWe - curWs) + (hasSuffix ? 1 : 0);

        while (totalLength > maxUtf16Units && curWe > matchEnd)
        {
            curWe--;
            hasSuffix = curWe < textLength;
            totalLength = (hasPrefix ? 1 : 0) + (curWe - curWs) + (hasSuffix ? 1 : 0);
        }

        while (totalLength > maxUtf16Units && curWs < matchStart)
        {
            curWs++;
            hasPrefix = curWs > 0;
            totalLength = (hasPrefix ? 1 : 0) + (curWe - curWs) + (hasSuffix ? 1 : 0);
        }

        while (totalLength > maxUtf16Units && curWe > curWs + 1)
        {
            curWe--;
            hasSuffix = curWe < textLength;
            totalLength = (hasPrefix ? 1 : 0) + (curWe - curWs) + (hasSuffix ? 1 : 0);
        }

        if (totalLength > maxUtf16Units)
        {
            hasPrefix = false;
            hasSuffix = false;
            curWe = Math.Min(textLength, curWs + maxUtf16Units);
        }

        string slice = originalText.Substring(curWs, curWe - curWs);
        if (hasPrefix && hasSuffix)
        {
            return string.Concat(Ellipsis, slice, Ellipsis);
        }

        if (hasPrefix)
        {
            return string.Concat(Ellipsis, slice);
        }

        if (hasSuffix)
        {
            return string.Concat(slice, Ellipsis);
        }

        return slice;
    }

    private static string FormatSnippetWindow(
        string originalText,
        List<int> gOrigStart,
        List<int> gOrigEnd,
        int graphemeCount,
        int ws,
        int we,
        int matchStart,
        int matchEnd,
        int maxUtf16Units)
    {
        int curWs = ws;
        int curWe = we;

        bool hasPrefix = curWs > 0;
        bool hasSuffix = curWe < graphemeCount;
        int origStart = gOrigStart[curWs];
        int origEnd = gOrigEnd[curWe - 1];
        int totalLength = (hasPrefix ? 1 : 0) + (origEnd - origStart) + (hasSuffix ? 1 : 0);

        // (a) Shrink right context first down to MatchEnd so the matched token stays intact.
        while (totalLength > maxUtf16Units && curWe > matchEnd)
        {
            curWe--;
            hasSuffix = curWe < graphemeCount;
            origEnd = gOrigEnd[curWe - 1];
            totalLength = (hasPrefix ? 1 : 0) + (origEnd - origStart) + (hasSuffix ? 1 : 0);
        }

        // (b) If still over budget, advance left context up to MatchStart so the matched token stays intact.
        while (totalLength > maxUtf16Units && curWs < matchStart)
        {
            curWs++;
            hasPrefix = curWs > 0;
            origStart = gOrigStart[curWs];
            totalLength = (hasPrefix ? 1 : 0) + (origEnd - origStart) + (hasSuffix ? 1 : 0);
        }

        // (c) Only if the match itself still exceeds budget, trim right on grapheme boundaries.
        while (totalLength > maxUtf16Units && curWe > curWs + 1)
        {
            curWe--;
            hasSuffix = curWe < graphemeCount;
            origEnd = gOrigEnd[curWe - 1];
            totalLength = (hasPrefix ? 1 : 0) + (origEnd - origStart) + (hasSuffix ? 1 : 0);
        }

        if (totalLength > maxUtf16Units)
        {
            int singleLength = gOrigEnd[curWs] - origStart;
            if (singleLength <= maxUtf16Units)
            {
                hasPrefix = false;
                hasSuffix = false;
                origEnd = gOrigEnd[curWs];
            }
            else
            {
                return Ellipsis;
            }
        }

        string slice = originalText.Substring(origStart, origEnd - origStart);
        if (hasPrefix && hasSuffix)
        {
            return string.Concat(Ellipsis, slice, Ellipsis);
        }

        if (hasPrefix)
        {
            return string.Concat(Ellipsis, slice);
        }

        if (hasSuffix)
        {
            return string.Concat(slice, Ellipsis);
        }

        return slice;
    }

    private static List<TickerSearchField> DeduplicateFields(
        ImmutableArray<TickerSearchField> fields,
        out int fieldMask,
        out bool includesNotes,
        out bool includesHashtags)
    {
        fieldMask = 0;
        includesNotes = false;
        includesHashtags = false;

        var result = new List<TickerSearchField>(fields.Length);
        for (int i = 0; i < fields.Length; i++)
        {
            TickerSearchField field = fields[i];
            if ((uint)field > (uint)TickerSearchField.NotesCache)
            {
                throw new ArgumentOutOfRangeException(nameof(fields), field, "Unsupported ticker search field.");
            }

            int bit = 1 << (int)field;
            if ((fieldMask & bit) != 0)
            {
                continue;
            }

            fieldMask |= bit;
            result.Add(field);

            if (field == TickerSearchField.Notes)
            {
                includesNotes = true;
            }
            else if (field == TickerSearchField.Hashtags)
            {
                includesHashtags = true;
            }
        }

        return result;
    }

    private static uint[] BuildHashtagTokenOriginalMasks(
        ImmutableArray<string> normalizedTokens,
        ImmutableArray<string> hashtagTokens)
    {
        var masks = new uint[hashtagTokens.Length];
        for (int h = 0; h < hashtagTokens.Length; h++)
        {
            string hToken = hashtagTokens[h];
            uint mask = 0u;
            for (int t = 0; t < normalizedTokens.Length; t++)
            {
                string stripped = normalizedTokens[t].TrimStart('#');
                if (stripped.Length > 0 && string.Equals(stripped, hToken, StringComparison.OrdinalIgnoreCase))
                {
                    mask |= 1u << t;
                }
            }

            masks[h] = mask;
        }

        return masks;
    }

    private static Dictionary<string, List<Note>> BuildNotesBySymbol(IReadOnlyList<Note> notes)
    {
        var map = new Dictionary<string, List<Note>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < notes.Count; i++)
        {
            Note note = notes[i];
            if (note is null || note.IsDeleted || string.IsNullOrWhiteSpace(note.RelatedTicker))
            {
                continue;
            }

            string canonical = TickerSymbol.Canonicalize(note.RelatedTicker);
            if (!map.TryGetValue(canonical, out List<Note>? list))
            {
                list = new List<Note>();
                map[canonical] = list;
            }

            list.Add(note);
        }

        foreach (KeyValuePair<string, List<Note>> entry in map)
        {
            if (entry.Value.Count > 1)
            {
                entry.Value.Sort(CompareNotesForSearch);
            }
        }

        return map;
    }

    private static List<Note> FilterAndSortNotesForSymbol(IReadOnlyList<Note> notes, string canonicalSymbol)
    {
        var list = new List<Note>();
        for (int i = 0; i < notes.Count; i++)
        {
            Note note = notes[i];
            if (note is null || note.IsDeleted || string.IsNullOrWhiteSpace(note.RelatedTicker))
            {
                continue;
            }

            if (string.Equals(TickerSymbol.Canonicalize(note.RelatedTicker), canonicalSymbol, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(note);
            }
        }

        if (list.Count > 1)
        {
            list.Sort(CompareNotesForSearch);
        }

        return list;
    }

    private static List<string> CollectUniqueSortedHashtags(List<Note> symbolNotes)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();

        for (int i = 0; i < symbolNotes.Count; i++)
        {
            ImmutableArray<string> hashtags = symbolNotes[i].Hashtags;
            if (hashtags.IsDefaultOrEmpty)
            {
                continue;
            }

            for (int j = 0; j < hashtags.Length; j++)
            {
                string tag = hashtags[j];
                if (string.IsNullOrWhiteSpace(tag))
                {
                    continue;
                }

                string trimmed = tag.Trim();
                if (trimmed.Length > 0 && seen.Add(trimmed))
                {
                    list.Add(trimmed);
                }
            }
        }

        if (list.Count > 1)
        {
            list.Sort(StringComparer.Ordinal);
        }

        return list;
    }

    private static int CompareNotesForSearch(Note a, Note b)
    {
        int updatedComparison = b.UpdatedAt.CompareTo(a.UpdatedAt);
        if (updatedComparison != 0)
        {
            return updatedComparison;
        }

        return a.Id.CompareTo(b.Id);
    }

    private static int CompareByMatchCount(TickerSearchMatch a, TickerSearchMatch b)
    {
        int matchComparison = b.MatchCount.CompareTo(a.MatchCount);
        if (matchComparison != 0)
        {
            return matchComparison;
        }

        int structuredComparison = b.StructuredMatchCount.CompareTo(a.StructuredMatchCount);
        if (structuredComparison != 0)
        {
            return structuredComparison;
        }

        return string.CompareOrdinal(a.Symbol, b.Symbol);
    }

    private static int CompareBySymbol(TickerSearchMatch a, TickerSearchMatch b) =>
        string.CompareOrdinal(a.Symbol, b.Symbol);

    /// <summary>
    /// 6-element strict total order for relevance (Phase 2 Section 3.4):
    /// MatchTier DESC, MinProximityGap ASC, MatchedFieldCount DESC,
    /// min(MatchCount, 100) DESC, StructuredMatchCount DESC, Symbol Ordinal ASC.
    /// </summary>
    public static int CompareByRelevance(TickerSearchMatch a, TickerSearchMatch b)
    {
        int cmp = b.MatchTier.CompareTo(a.MatchTier);
        if (cmp != 0) return cmp;
        cmp = a.MinProximityGap.CompareTo(b.MinProximityGap);
        if (cmp != 0) return cmp;
        cmp = b.MatchedFields.Length.CompareTo(a.MatchedFields.Length);
        if (cmp != 0) return cmp;
        int capA = Math.Min(a.MatchCount, 100);
        int capB = Math.Min(b.MatchCount, 100);
        cmp = capB.CompareTo(capA);
        if (cmp != 0) return cmp;
        cmp = b.StructuredMatchCount.CompareTo(a.StructuredMatchCount);
        if (cmp != 0) return cmp;
        return string.CompareOrdinal(a.Symbol, b.Symbol);
    }

    private static ImmutableArray<T> ToImmutableArray<T>(List<T> list)
    {
        if (list.Count == 0)
        {
            return ImmutableArray<T>.Empty;
        }

        ImmutableArray<T>.Builder builder = ImmutableArray.CreateBuilder<T>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            builder.Add(list[i]);
        }

        return builder.MoveToImmutable();
    }
}
