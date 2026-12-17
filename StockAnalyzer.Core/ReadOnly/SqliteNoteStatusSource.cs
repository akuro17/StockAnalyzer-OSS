using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Reads Ticker Notes database existence, schema version, and table counts using a non-pooled read-only connection.
/// Never creates directories, files, or schema migrations.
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
        if (!File.Exists(_databasePath))
        {
            return new NoteDatabaseStatus(
                DatabaseExists: false,
                SchemaVersion: 0,
                RequiredSchemaVersion: NoteSchemaInitializer.CurrentSchemaVersion,
                SchemaReady: false,
                ActiveNoteCount: 0,
                TrashedNoteCount: 0,
                PendingExternalChangeCount: 0,
                LatestJournalSeq: 0);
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

            return new NoteDatabaseStatus(
                DatabaseExists: true,
                SchemaVersion: version,
                RequiredSchemaVersion: NoteSchemaInitializer.CurrentSchemaVersion,
                SchemaReady: version == NoteSchemaInitializer.CurrentSchemaVersion,
                ActiveNoteCount: activeCount,
                TrashedNoteCount: trashedCount,
                PendingExternalChangeCount: pendingCount,
                LatestJournalSeq: latestSeq);
        }, cancellationToken).ConfigureAwait(false);
    }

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