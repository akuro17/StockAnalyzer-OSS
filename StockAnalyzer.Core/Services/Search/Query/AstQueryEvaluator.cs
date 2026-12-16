using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Services.Search.Query;

/// <summary>
/// Evaluates advanced clauses over one ticker, without combining independent field values.
/// Proximity uses overlapping positional scans and two-pointer non-overlapping witnesses.
/// </summary>
public static class AstQueryEvaluator
{
    public const int MaxOccurrencesPerToken = 4096;
    public const int SlidingWindowChunkChars = 32768;
    public const int SlidingWindowOverlapChars = 512;
    public const int NoProximityGapSentinel = 201;

    internal static TickerSearchMatch? EvaluateTicker(
        AndQueryNode root,
        string symbol,
        TickerSearchRecord? record,
        IReadOnlyList<Note>? notes,
        IReadOnlyList<string>? hashtags,
        IReadOnlyList<TickerSearchField> fields,
        bool metadataAvailable,
        bool longTextAvailable,
        bool notesAvailable,
        string[] scoringTokens,
        CancellationToken cancellationToken,
        out AdvancedSearchIssue issue)
    {
        Span<ClauseEvidence> clauses = stackalloc ClauseEvidence[root.Clauses.Length];
        clauses.Clear();
        Span<long> fieldCounts = stackalloc long[fields.Count];
        int? minGap = null;
        bool unresolvedGap = false;

        for (int i = 0; i < fields.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TickerSearchField field = fields[i];
            long count = 0;
            bool available = field switch
            {
                TickerSearchField.Symbol => true,
                TickerSearchField.Notes or TickerSearchField.Hashtags => notesAvailable,
                TickerSearchField.LongBusinessSummary or TickerSearchField.Reminder or TickerSearchField.NotesCache
                    => metadataAvailable && longTextAvailable,
                _ => metadataAvailable,
            };

            if (!available)
            {
                MarkUnavailable(root, field, clauses);
            }
            else if (field == TickerSearchField.Notes)
            {
                if (notes is not null)
                {
                    foreach (Note note in notes)
                    {
                        count += EvaluateValue(root, field, note.Body, clauses, scoringTokens, ref minGap, ref unresolvedGap, cancellationToken);
                    }
                }
            }
            else if (field == TickerSearchField.Hashtags)
            {
                if (hashtags is not null)
                {
                    foreach (string hashtag in hashtags)
                    {
                        count += EvaluateValue(root, field, hashtag, clauses, scoringTokens, ref minGap, ref unresolvedGap, cancellationToken);
                    }
                }
            }
            else if (field == TickerSearchField.Tag)
            {
                foreach (ReadOnlySpan<char> tag in new TagTokenEnumerator((record?.Tag).AsSpan()))
                {
                    // ASCII tags are already normalized; don't allocate a string for each one.
                    count += System.Text.Ascii.IsValid(tag)
                        ? EvaluateNormalizedValue(root, field, tag, clauses, scoringTokens, ref minGap, ref unresolvedGap, cancellationToken)
                        : EvaluateValue(root, field, tag.ToString(), clauses, scoringTokens, ref minGap, ref unresolvedGap, cancellationToken);
                }
            }
            else
            {
                string? value = field switch
                {
                    TickerSearchField.Symbol => symbol,
                    TickerSearchField.ShortName => record?.ShortName,
                    TickerSearchField.LongName => record?.LongName,
                    TickerSearchField.Sector => record?.Sector,
                    TickerSearchField.Industry => record?.Industry,
                    TickerSearchField.LongBusinessSummary => record?.LongBusinessSummary,
                    TickerSearchField.Reminder => record?.Reminder,
                    TickerSearchField.NotesCache => record?.NotesCache,
                    _ => throw new ArgumentOutOfRangeException(nameof(fields)),
                };
                count = EvaluateValue(root, field, value, clauses, scoringTokens, ref minGap, ref unresolvedGap, cancellationToken);
            }

            fieldCounts[i] = count;
        }

        issue = AdvancedSearchIssue.None;
        for (int i = 0; i < clauses.Length; i++)
        {
            ClauseEvidence evidence = clauses[i];
            TruthValue value = evidence.HasWitness
                ? TruthValue.True
                : evidence.Incomplete == AdvancedSearchIssue.None ? TruthValue.False : TruthValue.Unknown;
            bool negated = root.Clauses[i] is NotQueryNode;
            if (negated)
            {
                value = value switch
                {
                    TruthValue.True => TruthValue.False,
                    TruthValue.False => TruthValue.True,
                    _ => TruthValue.Unknown,
                };
            }

            if (value == TruthValue.False)
            {
                // False dominates Unknown in the root AND. This ticker cannot affect the result or rank.
                issue = AdvancedSearchIssue.None;
                return null;
            }

            if (value == TruthValue.Unknown || !negated)
            {
                // A true positive may still have an unobserved field or hits required for its score.
                issue |= evidence.Incomplete;
            }
        }

        if (unresolvedGap && minGap != 0)
        {
            issue |= AdvancedSearchIssue.LimitExceeded;
        }

        if (issue != AdvancedSearchIssue.None)
        {
            return null;
        }

        var matchedFields = ImmutableArray.CreateBuilder<TickerSearchField>(fields.Count);
        var counts = new Dictionary<TickerSearchField, int>(fields.Count);
        long total = 0;
        long structured = 0;
        for (int i = 0; i < fieldCounts.Length; i++)
        {
            long count = fieldCounts[i];
            if (count == 0)
            {
                continue;
            }

            TickerSearchField field = fields[i];
            matchedFields.Add(field);
            counts.Add(field, TickerSearchEngine.SaturateToInt32(count));
            total += count;
            if (TickerSearchEngine.IsStructuredSearchField(field))
            {
                structured += count;
            }
        }

        return new TickerSearchMatch(
            symbol, record?.ShortName, record?.LongName, record?.Sector, record?.Industry,
            matchedFields.ToImmutable(), TickerSearchEngine.SaturateToInt32(total),
            TickerSearchEngine.SaturateToInt32(structured), counts, ImmutableArray<TickerSearchSnippet>.Empty,
            MinProximityGap: minGap ?? NoProximityGapSentinel);
    }

    private static void MarkUnavailable(AndQueryNode root, TickerSearchField field, Span<ClauseEvidence> clauses)
    {
        for (int i = 0; i < root.Clauses.Length; i++)
        {
            SearchQueryNode clause = Unwrap(root.Clauses[i]);
            if (GetFieldFilter(clause) is not { } filter || filter == field)
            {
                clauses[i].Incomplete |= AdvancedSearchIssue.DataUnavailable;
            }
        }
    }

    private static long EvaluateValue(
        AndQueryNode root,
        TickerSearchField field,
        string? rawValue,
        Span<ClauseEvidence> clauses,
        string[] scoringTokens,
        ref int? minGap,
        ref bool unresolvedGap,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(rawValue))
        {
            return 0;
        }

        cancellationToken.ThrowIfCancellationRequested();
        string normalized;
        try
        {
            normalized = TickerSearchTextNormalizer.NormalizeText(rawValue);
        }
        catch (ArgumentException)
        {
            // Invalid UTF-16 cannot be normalized. It is unavailable evidence, not an empty value.
            MarkUnavailable(root, field, clauses);
            return 0;
        }

        return EvaluateNormalizedValue(root, field, normalized.AsSpan(), clauses, scoringTokens,
            ref minGap, ref unresolvedGap, cancellationToken);
    }

    private static long EvaluateNormalizedValue(
        AndQueryNode root,
        TickerSearchField field,
        ReadOnlySpan<char> text,
        Span<ClauseEvidence> clauses,
        string[] scoringTokens,
        ref int? minGap,
        ref bool unresolvedGap,
        CancellationToken cancellationToken)
    {
        if (text.IsEmpty)
        {
            return 0;
        }

        int tokenCount = 0;
        for (int i = 0; i < root.Clauses.Length; i++)
        {
            SearchQueryNode original = root.Clauses[i];
            SearchQueryNode clause = Unwrap(original);
            bool negated = original is NotQueryNode;
            if ((negated && clauses[i].HasWitness) || (GetFieldFilter(clause) is { } filter && filter != field))
            {
                continue;
            }

            if (clause is TermQueryNode term)
            {
                string token = ForField(term.Text, field);
                if (token.Length > 0 && text.Contains(token.AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    clauses[i].HasWitness = true;
                    if (!negated)
                    {
                        AddScoringToken(scoringTokens, ref tokenCount, token);
                    }
                }
            }
            else if (clause is ProximityQueryNode proximity)
            {
                string left = ForField(proximity.Left.Text, field);
                string right = ForField(proximity.Right.Text, field);
                bool hit = EvaluateNormalizedProximity(text, left, right, proximity.Direction, proximity.MaxGapChars,
                    out int gap, out bool capped, cancellationToken);
                if (hit)
                {
                    clauses[i].HasWitness = true;
                    if (!negated)
                    {
                        minGap = Math.Min(minGap ?? gap, gap);
                        unresolvedGap |= capped && gap != 0;
                        AddScoringToken(scoringTokens, ref tokenCount, left);
                        AddScoringToken(scoringTokens, ref tokenCount, right);
                    }
                }
                else if (capped)
                {
                    clauses[i].Incomplete |= AdvancedSearchIssue.LimitExceeded;
                }
            }
        }

        // Reuse the plain engine's nonoverlapping hit definition, but only for positive
        // operands whose full clause was witnessed on this specific value.
        return TickerSearchEngine.CountAdvancedPositiveHits(text, scoringTokens.AsSpan(0, tokenCount));
    }

    private static SearchQueryNode Unwrap(SearchQueryNode node) => node is NotQueryNode not ? not.Inner : node;

    private static TickerSearchField? GetFieldFilter(SearchQueryNode node) => node switch
    {
        TermQueryNode term => term.FieldFilter,
        ProximityQueryNode proximity => proximity.Left.FieldFilter,
        _ => throw new ArgumentException("Expected an advanced term or proximity clause.", nameof(node)),
    };

    private static string ForField(string text, TickerSearchField field) =>
        field == TickerSearchField.Hashtags && text.StartsWith('#') ? text.TrimStart('#') : text;

    private static void AddScoringToken(string[] tokens, ref int count, string token)
    {
        for (int i = 0; i < count; i++)
        {
            if (string.Equals(tokens[i], token, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        tokens[count++] = token;
    }

    private enum TruthValue { False, True, Unknown }

    private struct ClauseEvidence
    {
        public bool HasWitness;
        public AdvancedSearchIssue Incomplete;
    }

    public static bool EvaluateProximity(
        string? rawText,
        string termA,
        string termB,
        ProximityDirection direction,
        int maxGap,
        out int minGap,
        out bool occurrenceCapReached,
        CancellationToken cancellationToken = default)
    {
        minGap = NoProximityGapSentinel;
        occurrenceCapReached = false;
        if (string.IsNullOrEmpty(rawText) || string.IsNullOrEmpty(termA) || string.IsNullOrEmpty(termB))
        {
            return false;
        }

        string norm = TickerSearchTextNormalizer.NormalizeText(rawText);
        if (norm.Length == 0)
        {
            return false;
        }

        return EvaluateNormalizedProximity(norm.AsSpan(), termA, termB, direction, maxGap,
            out minGap, out occurrenceCapReached, cancellationToken, reportRawCap: true);
    }

    private static bool EvaluateNormalizedProximity(
        ReadOnlySpan<char> text,
        string termA,
        string termB,
        ProximityDirection direction,
        int maxGap,
        out int minGap,
        out bool occurrenceCapReached,
        CancellationToken cancellationToken,
        bool reportRawCap = false)
    {
        minGap = NoProximityGapSentinel;
        occurrenceCapReached = false;
        if (termA.Length == 0 || termB.Length == 0)
        {
            return false;
        }

        int[] bufA = ArrayPool<int>.Shared.Rent(MaxOccurrencesPerToken);
        int[] bufB = ArrayPool<int>.Shared.Rent(MaxOccurrencesPerToken);
        try
        {
            int countA = CollectOccurrences(text, termA, bufA, out bool capA, cancellationToken);
            int countB = CollectOccurrences(text, termB, bufB, out bool capB, cancellationToken);
            occurrenceCapReached = capA || capB;

            if (countA == 0 || countB == 0)
            {
                // Exhaustively observing one operand is absent disproves a pair even if the other was capped.
                occurrenceCapReached &= reportRawCap;
                return false;
            }

            int best = NoProximityGapSentinel;
            if (FindMinOrderedGap(bufA, countA, termA.Length, bufB, countB, maxGap, out int gapAB))
            {
                best = Math.Min(best, gapAB);
            }

            if (direction == ProximityDirection.Undirected)
            {
                if (FindMinOrderedGap(bufB, countB, termB.Length, bufA, countA, maxGap, out int gapBA))
                {
                    best = Math.Min(best, gapBA);
                }
            }

            if (best <= maxGap)
            {
                minGap = best;
                return true;
            }

            return false;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(bufA);
            ArrayPool<int>.Shared.Return(bufB);
        }
    }

    private static int CollectOccurrences(
        ReadOnlySpan<char> normText,
        string term,
        int[] destination,
        out bool capReached,
        CancellationToken cancellationToken)
    {
        capReached = false;
        int count = 0;
        int totalLen = normText.Length;
        int lastRecorded = -1;

        int chunkStart = 0;
        while (chunkStart < totalLen)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int chunkLen = Math.Min(SlidingWindowChunkChars, totalLen - chunkStart);
            ReadOnlySpan<char> slice = normText.Slice(chunkStart, chunkLen);

            int localPos = 0;
            while (localPos < slice.Length)
            {
                int found = slice.Slice(localPos).IndexOf(term.AsSpan(), StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;

                int globalPos = chunkStart + localPos + found;
                if (globalPos > lastRecorded)
                {
                    if (count >= MaxOccurrencesPerToken)
                    {
                        capReached = true;
                        return count;
                    }

                    destination[count++] = globalPos;
                    lastRecorded = globalPos;
                }

                // Overlapping pos + 1 scan
                localPos += found + 1;
            }

            if (chunkStart + chunkLen >= totalLen) break;
            chunkStart += SlidingWindowChunkChars - SlidingWindowOverlapChars;
        }

        return count;
    }

    private static bool FindMinOrderedGap(
        int[] startsA,
        int countA,
        int lenA,
        int[] startsB,
        int countB,
        int maxGap,
        out int minGap)
    {
        minGap = NoProximityGapSentinel;
        int j = 0;
        for (int i = 0; i < countA; i++)
        {
            int endA = startsA[i] + lenA;
            while (j < countB && startsB[j] < endA)
            {
                j++;
            }

            if (j >= countB) break;

            int gap = startsB[j] - endA;
            if (gap <= maxGap && gap < minGap)
            {
                minGap = gap;
                if (minGap == 0)
                {
                    return true;
                }
            }
        }

        return minGap <= maxGap;
    }
}