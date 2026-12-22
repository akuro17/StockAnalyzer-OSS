using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Reads Ticker Notes database existence, schema version, table counts, and chronological index definitions
/// using a non-pooled read-only connection. Does not create or repair indexes, or perform schema migrations.
/// </summary>
public sealed class SqliteNoteStatusSource : INoteStatusSource
{
    private readonly string _databasePath;

    public SqliteNoteStatusSource(string databasePath)
    {
        _databasePath = databasePath ?? throw new ArgumentNullException(nameof(databasePath));
    }

    public async Task<NoteDatabaseStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // File.Exists would turn an access failure into a misleading "database missing" result.
            _ = File.GetAttributes(_databasePath);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new NoteDatabaseStatus(
                DatabaseExists: false,
                SchemaVersion: 0,
                RequiredSchemaVersion: NoteSchemaInitializer.CurrentSchemaVersion,
                SchemaReady: false,
                ActiveNoteCount: 0,
                TrashedNoteCount: 0,
                PendingExternalChangeCount: 0,
                LatestJournalSeq: 0)
            {
                IndexDiagnostics = BothIndexes(NoteChronologicalIndexReason.DatabaseMissing),
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new DataUnavailableException("The notes database cannot be read.", error);
        }

        return await SqliteNoteReadOnlyHelper.RunAsync(_databasePath, async (connection, version) =>
        {
            long activeCount = 0;
            long trashedCount = 0;
            if (version >= 1)
            {
                (activeCount, trashedCount) = await ReadNoteCountsAsync(connection, cancellationToken).ConfigureAwait(false);
            }

            long pendingCount = 0;
            long latestSeq = 0;
            if (version >= NoteSchemaInitializer.JournalSchemaVersion)
            {
                pendingCount = await SqliteNoteReadOnlyHelper.ExecuteLongScalarAsync(
                    connection,
                    "SELECT COUNT(*) FROM NoteExternalChanges WHERE IsApplied = 0;",
                    cancellationToken).ConfigureAwait(false);
                latestSeq = await SqliteNoteReadOnlyHelper.ExecuteLongScalarAsync(
                    connection,
                    "SELECT COALESCE(MAX(Seq), 0) FROM NoteExternalChanges;",
                    cancellationToken).ConfigureAwait(false);
            }

            bool schemaReady = version == NoteSchemaInitializer.CurrentSchemaVersion;
            NoteChronologicalIndexDiagnostics indexes = schemaReady
                ? await ReadChronologicalIndexDiagnosticsAsync(connection, cancellationToken).ConfigureAwait(false)
                : BothIndexes(NoteChronologicalIndexReason.UnsupportedSchema);
            return new NoteDatabaseStatus(
                DatabaseExists: true,
                SchemaVersion: version,
                RequiredSchemaVersion: NoteSchemaInitializer.CurrentSchemaVersion,
                SchemaReady: schemaReady,
                ActiveNoteCount: activeCount,
                TrashedNoteCount: trashedCount,
                PendingExternalChangeCount: pendingCount,
                LatestJournalSeq: latestSeq,
                ChronologicalIndexesReady: indexes.AreReady)
            {
                IndexDiagnostics = indexes,
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<NoteChronologicalIndexDiagnostics> ReadChronologicalIndexDiagnosticsAsync(
        SqliteConnection connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The outer diagnostic counts retain their existing read behavior. The extra readiness check
        // sees a single snapshot of the version and both definitions on this read-only connection.
        await using var snapshot = connection.BeginTransaction(deferred: true);
        if (await NoteSchemaInitializer.GetUserVersionAsync(connection, snapshot, ct).ConfigureAwait(false) != NoteSchemaInitializer.CurrentSchemaVersion)
            return BothIndexes(NoteChronologicalIndexReason.UnsupportedSchema);

        var active = await NoteChronologicalIndexContract.InspectAsync(connection, snapshot, NoteChronologicalIndexContract.ActiveNewest, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var ticker = await NoteChronologicalIndexContract.InspectAsync(connection, snapshot, NoteChronologicalIndexContract.TickerNewest, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return new(new(NoteChronologicalIndexContract.ActiveNewest.Name, MapIndexMatch(active)),
            new(NoteChronologicalIndexContract.TickerNewest.Name, MapIndexMatch(ticker)));
    }

    private static NoteChronologicalIndexDiagnostics BothIndexes(NoteChronologicalIndexReason reason) =>
        new(new(NoteChronologicalIndexContract.ActiveNewest.Name, reason), new(NoteChronologicalIndexContract.TickerNewest.Name, reason));

    private static NoteChronologicalIndexReason MapIndexMatch(NoteChronologicalIndexContract.Match match) => match switch
    {
        NoteChronologicalIndexContract.Match.Compatible => NoteChronologicalIndexReason.Ready,
        NoteChronologicalIndexContract.Match.Missing => NoteChronologicalIndexReason.Missing,
        NoteChronologicalIndexContract.Match.Incompatible => NoteChronologicalIndexReason.Incompatible,
        _ => throw new ArgumentOutOfRangeException(nameof(match)),
    };

    private static async Task<(long ActiveCount, long TrashedCount)> ReadNoteCountsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(SUM(CASE WHEN IsDeleted = 0 THEN 1 ELSE 0 END), 0), COALESCE(SUM(CASE WHEN IsDeleted != 0 THEN 1 ELSE 0 END), 0) FROM Notes;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (0, 0);
        }

        return (reader.GetInt64(0), reader.GetInt64(1));
    }
}
