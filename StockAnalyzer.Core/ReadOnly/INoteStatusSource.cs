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
    bool ChronologicalIndexesReady = false)
{
    /// <summary>Ordered per-index results from the same readiness check, if observed by the source.</summary>
    public NoteChronologicalIndexDiagnostics? IndexDiagnostics { get; init; }
}

/// <summary>Reason a particular chronological index is or is not ready.</summary>
public enum NoteChronologicalIndexReason
{
    Ready,
    Missing,
    Incompatible,
    DatabaseMissing,
    UnsupportedSchema,
}

public sealed record NoteChronologicalIndexDiagnostic(string Name, NoteChronologicalIndexReason Reason);

/// <summary>Active newest first, then canonical ticker newest.</summary>
public sealed record NoteChronologicalIndexDiagnostics(
    NoteChronologicalIndexDiagnostic ActiveNewest,
    NoteChronologicalIndexDiagnostic CanonicalTickerNewest)
{
    public bool AreReady => ActiveNewest.Reason == NoteChronologicalIndexReason.Ready
        && CanonicalTickerNewest.Reason == NoteChronologicalIndexReason.Ready;
}

/// <summary>Read-only diagnostic status of the Ticker Notes database (never creates or migrates anything).</summary>
public interface INoteStatusSource
{
    /// <exception cref="DataUnavailableException">The database exists but is locked or cannot be read.</exception>
    Task<NoteDatabaseStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}
