using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Notes;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>
/// Unified read-only query service for Notes across GUI timelines, MCP tools, and cache synchronization.
/// Automatically handles v5 FTS5/keyset/CTE queries and v4 read-only fallback without mutating the database
/// unless an FTS5 corruption rebuild is explicitly permitted on a writable, non-degraded connection.
/// </summary>
public interface INoteQueryService
{
    internal INoteQueryService ForDetailReads => this;

    Task<NoteTraversalResult> GetDescendantsAsync(Guid noteId, bool includeDeleted, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested ? Task.FromCanceled<NoteTraversalResult>(cancellationToken) : Task.FromResult(NoteTraversalResult.Unsupported);

    Task<NoteTraversalResult> GetAncestorsWithStatusAsync(Guid noteId, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested ? Task.FromCanceled<NoteTraversalResult>(cancellationToken) : Task.FromResult(NoteTraversalResult.Unsupported);

    /// <summary>
    /// Executes a structured and/or full-text Note query with keyset or offset paging,
    /// optionally loading descendant replies and exact total counts.
    /// </summary>
    Task<NotePageResult> QueryPageAsync(
        NoteQueryCriteria criteria,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves a single Note by its unique identifier, or <see langword="null"/> if not found.
    /// </summary>
    Task<Note?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves multiple Notes by their unique identifiers in a single query.
    /// </summary>
    Task<IReadOnlyList<Note>> GetByIdsAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the number of logically deleted Notes (<c>IsDeleted = 1</c>).
    /// </summary>
    Task<int> CountDeletedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Walks <c>ParentNoteId</c> upward from <paramref name="noteId"/> using a single recursive CTE
    /// (bounded to depth 64 with cycle protection), returning ancestors oldest-first (root first,
    /// immediate parent last) excluding <paramref name="noteId"/> itself.
    /// </summary>
    Task<IReadOnlyList<Note>> GetAncestorChainAsync(
        Guid noteId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns soft-deleted Notes that are still referenced as <c>ParentNoteId</c> by another Note
    /// so thread tombstones remain intact.
    /// </summary>
    Task<IReadOnlyList<Note>> GetDeletedNotesReferencedAsParentAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns all distinct normalized hashtags used by active (<c>IsDeleted = 0</c>) Notes,
    /// ordered ordinally ascending.
    /// </summary>
    Task<IReadOnlyList<string>> GetAllUsedHashtagsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns Notes whose <c>CatalystDate</c> falls within the requested inclusive date range,
    /// ordered by <c>CatalystDate ASC, CreatedAtUtcTicks DESC, Id DESC</c>.
    /// </summary>
    Task<IReadOnlyList<Note>> GetUpcomingCatalystsAsync(
        CatalystQueryCriteria criteria,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the newest active Note body projection for a single canonical ticker without
    /// deserializing JSON attachment/mention/tag columns.
    /// </summary>
    Task<NoteLatestBodyProjection?> GetLatestBodyForTickerAsync(
        string canonicalTicker,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the newest active Note body projection per canonical ticker in a single query without
    /// deserializing JSON attachment/mention/tag columns.
    /// </summary>
    Task<IReadOnlyDictionary<string, NoteLatestBodyProjection>> GetLatestBodiesByTickerAsync(
        IReadOnlyCollection<string> canonicalTickers,
        CancellationToken cancellationToken = default);
}
