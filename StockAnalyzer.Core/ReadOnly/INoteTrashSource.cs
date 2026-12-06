namespace StockAnalyzer.Core.ReadOnly;

/// <summary>Metadata of one Ticker Note in the trash (never includes the note body).</summary>
public sealed record TrashedNoteRecord(
    Guid NoteId,
    string? RelatedTicker,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? CatalystDate);

/// <summary>One paged slice of trashed Ticker Note metadata.</summary>
public sealed record NoteTrashPage(
    long TotalMatched,
    IReadOnlyList<TrashedNoteRecord> Notes,
    bool HasMore);

/// <summary>Read-only access to trashed Ticker Note metadata (never creates or migrates anything).</summary>
public interface INoteTrashSource
{
    /// <exception cref="DataUnavailableException">The database schema is older than version 4, locked, or cannot be read.</exception>
    Task<NoteTrashPage> ListTrashedAsync(
        int offset,
        int limit,
        string? ticker = null,
        CancellationToken cancellationToken = default);
}
