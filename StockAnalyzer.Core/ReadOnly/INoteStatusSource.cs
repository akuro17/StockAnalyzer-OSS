namespace StockAnalyzer.Core.ReadOnly;

/// <summary>Health and schema summary of the Ticker Notes SQLite database.</summary>
public sealed record NoteDatabaseStatus(
    bool DatabaseExists,
    long SchemaVersion,
    long RequiredSchemaVersion,
    bool SchemaReady,
    long ActiveNoteCount,
    long TrashedNoteCount,
    long PendingExternalChangeCount,
    long LatestJournalSeq,
    bool ChronologicalIndexesReady = false);

/// <summary>Read-only diagnostic status of the Ticker Notes database (never creates or migrates anything).</summary>
public interface INoteStatusSource
{
    /// <exception cref="DataUnavailableException">The database exists but is locked or cannot be read.</exception>
    Task<NoteDatabaseStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}
