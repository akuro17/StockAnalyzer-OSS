using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// Adapts an injected <see cref="IReadOnlyNoteSource"/> (typically a test double) to <see cref="INoteQueryService"/>
/// while preserving <see cref="DataUnavailableException"/> propagation and <see cref="NoteFilterEngine"/> semantics.
/// </summary>
internal sealed class ReadOnlyNoteSourceQueryAdapter : INoteQueryService
{
    private const int MaxRecursiveThreadDepth = 64;
    private const int MaxSearchTerms = SearchNotesTool.MaxQueryWords;

    private readonly IReadOnlyNoteSource _source;

    public ReadOnlyNoteSourceQueryAdapter(IReadOnlyNoteSource source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public async Task<NotePageResult> QueryPageAsync(
        NoteQueryCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        if (criteria.DeletionScope == NoteDeletionScope.DeletedOnly)
        {
            return new NotePageResult(
                Array.Empty<Note>(),
                Array.Empty<Note>(),
                NextCursor: null,
                HasMore: false,
                TotalMatchedCount: criteria.CountMode == NoteCountMode.ExactTotal ? 0 : null,
                IsSearchTruncated: false);
        }

        IReadOnlyList<Note> activeNotes = await _source.GetActiveNotesAsync(cancellationToken).ConfigureAwait(false);
        List<string> normalizedTerms = NormalizeSearchTerms(criteria.NormalizedSearchTerms);
        bool hasTextFilter = normalizedTerms.Count > 0;

        string? normalizedHashtag = string.IsNullOrWhiteSpace(criteria.NormalizedHashtag)
            ? null
            : NoteRowCodec.NormalizeTag(criteria.NormalizedHashtag);
        if (string.IsNullOrEmpty(normalizedHashtag))
        {
            normalizedHashtag = null;
        }

        string? canonicalFilterTicker = criteria.CanonicalTicker is not null
            ? NoteRowCodec.CanonicalizeTicker(criteria.CanonicalTicker)
            : null;
        bool impossibleTicker = criteria.CanonicalTicker is not null && canonicalFilterTicker is null;

        var filterCriteria = new NoteFilterCriteria
        {
            ScopeTickers = CanonicalizeTickerSet(criteria.ScopeTickers),
            RegisteredTagTickers = CanonicalizeTickerSet(criteria.RegisteredTagTickers),
            SelectedTickers = CanonicalizeTickerSet(criteria.SelectedTickers),
            NoTickerOnly = criteria.TickerFilterScope == NoteTickerFilterScope.UntickeredOnly,
            PeriodStartInclusive = criteria.PeriodStartInclusive,
            PeriodEndInclusive = criteria.PeriodEndInclusive,
        };

        long? updatedAfterTicks = criteria.UpdatedAfterExclusive is { } ua ? NoteRowCodec.ToUtcTicks(ua) : null;
        bool requireRoot = criteria.ContextMode == NoteContextMode.TimelineRootsWithDescendants && !hasTextFilter;

        var matched = new List<Note>();
        if (!impossibleTicker)
        {
            foreach (Note note in activeNotes)
            {
                if (requireRoot && note.ParentNoteId is not null)
                {
                    continue;
                }

                if (!NoteFilterEngine.Matches(note, filterCriteria))
                {
                    continue;
                }

                if (canonicalFilterTicker is not null &&
                    !string.Equals(NoteRowCodec.CanonicalizeTicker(note.RelatedTicker), canonicalFilterTicker, StringComparison.Ordinal))
                {
                    continue;
                }

                if (updatedAfterTicks is { } uaTicks && NoteRowCodec.ToUtcTicks(note.UpdatedAt) <= uaTicks)
                {
                    continue;
                }

                if (normalizedHashtag is not null && !HasNormalizedTag(note, normalizedHashtag))
                {
                    continue;
                }

                if (hasTextFilter && !MatchesNormalizedTerms(note.Body, normalizedTerms, criteria.TextMatchMode))
                {
                    continue;
                }

                matched.Add(note);
            }
        }

        matched.Sort((a, b) => CompareNotes(a, b, criteria.SortOrder));

        int? totalMatchedCount = criteria.CountMode == NoteCountMode.ExactTotal ? matched.Count : null;
        int pageSize = Math.Max(1, criteria.PageSize);
        int offset = Math.Max(0, criteria.Offset);

        IEnumerable<Note> sliced = matched;
        if (criteria.Cursor is { } cursor)
        {
            sliced = matched.Where(n => IsAfterCursor(n, cursor, criteria.SortOrder));
        }
        else if (offset > 0)
        {
            sliced = matched.Skip(offset);
        }

        List<Note> fetched = sliced.Take(pageSize + 1).ToList();
        bool hasMore = fetched.Count > pageSize;
        IReadOnlyList<Note> pageItems = hasMore ? fetched.Take(pageSize).ToList() : fetched;
        NoteQueryCursor? nextCursor = hasMore && pageItems.Count > 0
            ? new NoteQueryCursor(
                pageItems[^1].IsPinned,
                NoteRowCodec.ToUtcTicks(pageItems[^1].CreatedAt),
                pageItems[^1].Id.ToString("D"))
            : null;

        IReadOnlyList<Note> descendants = criteria.ContextMode == NoteContextMode.TimelineRootsWithDescendants && pageItems.Count > 0
            ? CollectDescendants(activeNotes, pageItems)
            : Array.Empty<Note>();

        return new NotePageResult(
            pageItems,
            descendants,
            nextCursor,
            hasMore,
            totalMatchedCount,
            IsSearchTruncated: false);
    }

    public async Task<Note?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        IReadOnlyDictionary<Guid, Note> found = await _source.GetByIdsAsync(new[] { id }, cancellationToken).ConfigureAwait(false);
        return found.TryGetValue(id, out Note? note) ? note : null;
    }

    public async Task<IReadOnlyList<Note>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Guid[] distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0)
        {
            return Array.Empty<Note>();
        }

        IReadOnlyDictionary<Guid, Note> found = await _source.GetByIdsAsync(distinct, cancellationToken).ConfigureAwait(false);
        return found.Values.ToList();
    }

    public Task<int> CountDeletedAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(0);

    public async Task<IReadOnlyList<Note>> GetAncestorChainAsync(Guid noteId, CancellationToken cancellationToken = default)
    {
        var visited = new HashSet<Guid> { noteId };
        var chain = new List<Note>();

        Note? current = await GetByIdAsync(noteId, cancellationToken).ConfigureAwait(false);
        while (current?.ParentNoteId is { } parentId &&
               chain.Count < MaxRecursiveThreadDepth &&
               visited.Add(parentId))
        {
            Note? parent = await GetByIdAsync(parentId, cancellationToken).ConfigureAwait(false);
            if (parent is null)
            {
                break;
            }

            chain.Add(parent);
            current = parent;
        }

        chain.Reverse();
        return chain;
    }

    public Task<IReadOnlyList<Note>> GetDeletedNotesReferencedAsParentAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Note>>(Array.Empty<Note>());

    public async Task<IReadOnlyList<string>> GetAllUsedHashtagsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Note> activeNotes = await _source.GetActiveNotesAsync(cancellationToken).ConfigureAwait(false);
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (Note note in activeNotes)
        {
            foreach (string tag in note.Hashtags)
            {
                string normalized = NoteRowCodec.NormalizeTag(tag);
                if (normalized.Length > 0)
                {
                    tags.Add(normalized);
                }
            }

            foreach (string tag in NoteRowCodec.ExtractDistinctNormalizedTags(note.Body))
            {
                tags.Add(tag);
            }
        }

        var sorted = tags.ToList();
        sorted.Sort(StringComparer.Ordinal);
        return sorted;
    }

    public async Task<IReadOnlyList<Note>> GetUpcomingCatalystsAsync(
        CatalystQueryCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        if (criteria.DeletionScope == NoteDeletionScope.DeletedOnly)
        {
            return Array.Empty<Note>();
        }

        string? canonicalTicker = null;
        if (criteria.CanonicalTicker is not null)
        {
            canonicalTicker = NoteRowCodec.CanonicalizeTicker(criteria.CanonicalTicker);
            if (canonicalTicker is null)
            {
                return Array.Empty<Note>();
            }
        }

        IReadOnlyList<Note> catalystNotes = await _source.GetCatalystNotesAsync(cancellationToken).ConfigureAwait(false);
        var matched = new List<Note>();
        foreach (Note note in catalystNotes)
        {
            if (note.CatalystDate is not { } catalyst)
            {
                continue;
            }

            DateOnly date = DateOnly.FromDateTime(catalyst);
            if (date < criteria.FromDateInclusive || date > criteria.ToDateInclusive)
            {
                continue;
            }

            if (canonicalTicker is not null &&
                !string.Equals(NoteRowCodec.CanonicalizeTicker(note.RelatedTicker), canonicalTicker, StringComparison.Ordinal))
            {
                continue;
            }

            matched.Add(note);
        }

        matched.Sort(static (a, b) =>
        {
            int dateCompare = Nullable.Compare(a.CatalystDate?.Date, b.CatalystDate?.Date);
            if (dateCompare != 0)
            {
                return dateCompare;
            }

            int ticksCompare = NoteRowCodec.ToUtcTicks(b.CreatedAt).CompareTo(NoteRowCodec.ToUtcTicks(a.CreatedAt));
            if (ticksCompare != 0)
            {
                return ticksCompare;
            }

            return string.CompareOrdinal(b.Id.ToString("D"), a.Id.ToString("D"));
        });

        return matched;
    }

    public async Task<NoteLatestBodyProjection?> GetLatestBodyForTickerAsync(
        string canonicalTicker,
        CancellationToken cancellationToken = default)
    {
        string? normalized = NoteRowCodec.CanonicalizeTicker(canonicalTicker);
        if (normalized is null)
        {
            return null;
        }

        IReadOnlyDictionary<string, NoteLatestBodyProjection> map =
            await GetLatestBodiesByTickerAsync(new[] { normalized }, cancellationToken).ConfigureAwait(false);
        return map.TryGetValue(normalized, out NoteLatestBodyProjection? found) ? found : null;
    }

    public async Task<IReadOnlyDictionary<string, NoteLatestBodyProjection>> GetLatestBodiesByTickerAsync(
        IReadOnlyCollection<string> canonicalTickers,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(canonicalTickers);

        var targetSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (string ticker in canonicalTickers)
        {
            string? canonical = NoteRowCodec.CanonicalizeTicker(ticker);
            if (canonical is not null)
            {
                targetSet.Add(canonical);
            }
        }

        if (targetSet.Count == 0)
        {
            return ImmutableDictionary<string, NoteLatestBodyProjection>.Empty;
        }

        IReadOnlyList<Note> activeNotes = await _source.GetActiveNotesAsync(cancellationToken).ConfigureAwait(false);
        var results = new Dictionary<string, NoteLatestBodyProjection>(targetSet.Count, StringComparer.Ordinal);
        var latestIds = new Dictionary<string, string>(targetSet.Count, StringComparer.Ordinal);

        foreach (Note note in activeNotes)
        {
            string? canonical = NoteRowCodec.CanonicalizeTicker(note.RelatedTicker);
            if (canonical is null || !targetSet.Contains(canonical))
            {
                continue;
            }

            long ticks = NoteRowCodec.ToUtcTicks(note.CreatedAt);
            string id = note.Id.ToString("D");
            if (!results.TryGetValue(canonical, out NoteLatestBodyProjection? existing) ||
                ticks > existing.CreatedAtUtcTicks ||
                (ticks == existing.CreatedAtUtcTicks && string.CompareOrdinal(id, latestIds[canonical]) > 0))
            {
                results[canonical] = new NoteLatestBodyProjection(canonical, note.Body, ticks);
                latestIds[canonical] = id;
            }
        }

        return results;
    }

    private static List<string> NormalizeSearchTerms(ImmutableArray<string> rawTerms)
    {
        if (rawTerms.IsDefaultOrEmpty)
        {
            return new List<string>();
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        for (int i = 0; i < rawTerms.Length; i++)
        {
            string normalized = NoteRowCodec.NormalizeBody(rawTerms[i]);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                continue;
            }

            string[] tokens = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int j = 0; j < tokens.Length; j++)
            {
                if (seen.Add(tokens[j]))
                {
                    result.Add(tokens[j]);
                    if (result.Count >= MaxSearchTerms)
                    {
                        return result;
                    }
                }
            }
        }

        return result;
    }

    private static bool HasNormalizedTag(Note note, string normalizedHashtag)
    {
        foreach (string tag in note.Hashtags)
        {
            if (string.Equals(NoteRowCodec.NormalizeTag(tag), normalizedHashtag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return NoteRowCodec.ExtractDistinctNormalizedTags(note.Body).Contains(normalizedHashtag, StringComparer.Ordinal);
    }

    private static bool MatchesNormalizedTerms(
        string body,
        IReadOnlyList<string> normalizedTerms,
        NoteTextMatchMode matchMode)
    {
        string normalizedBody = NoteRowCodec.NormalizeBody(body);
        if (matchMode == NoteTextMatchMode.All)
        {
            for (int i = 0; i < normalizedTerms.Count; i++)
            {
                if (!normalizedBody.Contains(normalizedTerms[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        for (int i = 0; i < normalizedTerms.Count; i++)
        {
            if (normalizedBody.Contains(normalizedTerms[i], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ImmutableHashSet<string>? CanonicalizeTickerSet(ImmutableHashSet<string>? tickers)
    {
        if (tickers is null)
        {
            return null;
        }

        var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string ticker in tickers)
        {
            string? canonical = NoteRowCodec.CanonicalizeTicker(ticker);
            if (canonical is not null)
            {
                builder.Add(canonical);
            }
        }

        return builder.ToImmutable();
    }

    private static int CompareNotes(Note a, Note b, NoteQuerySortOrder sortOrder)
    {
        if (sortOrder == NoteQuerySortOrder.PinnedThenNewest)
        {
            int pinCompare = b.IsPinned.CompareTo(a.IsPinned);
            if (pinCompare != 0)
            {
                return pinCompare;
            }
        }

        int ticksCompare = NoteRowCodec.ToUtcTicks(b.CreatedAt).CompareTo(NoteRowCodec.ToUtcTicks(a.CreatedAt));
        if (ticksCompare != 0)
        {
            return ticksCompare;
        }

        return string.CompareOrdinal(b.Id.ToString("D"), a.Id.ToString("D"));
    }

    private static bool IsAfterCursor(Note note, NoteQueryCursor cursor, NoteQuerySortOrder sortOrder)
    {
        long noteTicks = NoteRowCodec.ToUtcTicks(note.CreatedAt);
        string noteId = note.Id.ToString("D");

        if (sortOrder == NoteQuerySortOrder.PinnedThenNewest)
        {
            int notePinned = note.IsPinned ? 1 : 0;
            int cursorPinned = cursor.IsPinned ? 1 : 0;
            if (notePinned != cursorPinned)
            {
                return notePinned < cursorPinned;
            }
        }

        if (noteTicks != cursor.CreatedAtUtcTicks)
        {
            return noteTicks < cursor.CreatedAtUtcTicks;
        }

        return string.CompareOrdinal(noteId, cursor.Id) < 0;
    }

    private static IReadOnlyList<Note> CollectDescendants(IReadOnlyList<Note> allActive, IReadOnlyList<Note> roots)
    {
        var byParent = new Dictionary<Guid, List<Note>>();
        foreach (Note note in allActive)
        {
            if (note.ParentNoteId is { } parentId)
            {
                if (!byParent.TryGetValue(parentId, out List<Note>? list))
                {
                    list = new List<Note>();
                    byParent[parentId] = list;
                }

                list.Add(note);
            }
        }

        var visited = new HashSet<Guid>();
        var queue = new Queue<(Guid Id, int Depth)>();
        foreach (Note root in roots)
        {
            visited.Add(root.Id);
            queue.Enqueue((root.Id, 0));
        }

        var descendants = new List<Note>();
        while (queue.Count > 0)
        {
            (Guid currentId, int depth) = queue.Dequeue();
            if (depth >= MaxRecursiveThreadDepth || !byParent.TryGetValue(currentId, out List<Note>? children))
            {
                continue;
            }

            foreach (Note child in children)
            {
                if (visited.Add(child.Id))
                {
                    descendants.Add(child);
                    queue.Enqueue((child.Id, depth + 1));
                }
            }
        }

        return descendants;
    }
}
