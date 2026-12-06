namespace StockAnalyzer.Core.ReadOnly;

/// <summary>One metadata row from <c>NoteExternalChanges</c> (never includes <c>RowBeforeJson</c> or note bodies).</summary>
public sealed record NoteExternalChangeRecord(
    long Seq,
    Guid NoteId,
    string Operation,
    string? ClientName,
    DateTime ChangedAt,
    string? TickerBefore,
    string? TickerAfter,
    bool IsApplied);

/// <summary>One forward page of external note changes.</summary>
public sealed record NoteJournalPage(
    long LatestSeq,
    IReadOnlyList<NoteExternalChangeRecord> Changes,
    bool HasMore);

/// <summary>Read-only access to the <c>NoteExternalChanges</c> journal (never creates or migrates anything).</summary>
public interface INoteJournalSource
{
    /// <exception cref="DataUnavailableException">The database schema is older than version 4, locked, or cannot be read.</exception>
    Task<NoteJournalPage> ListChangesAsync(
        long afterSeq,
        int limit,
        bool onlyPending = false,
        string? ticker = null,
        CancellationToken cancellationToken = default);
}
