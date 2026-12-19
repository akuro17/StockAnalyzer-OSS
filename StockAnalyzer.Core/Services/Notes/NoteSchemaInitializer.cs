using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>
/// Ensures the Ticker Note SQLite database (notes.db) has the expected schema, using
/// PRAGMA user_version to track the applied version and skip re-initialization on
/// subsequent application starts.
/// </summary>
public sealed class NoteSchemaInitializer
{
    public const long CurrentSchemaVersion = 5;
    internal const long JournalSchemaVersion = 4;

    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
    private const long AutoVacuumIncremental = 2;
    private static readonly SemaphoreSlim _initLock = new(1, 1);

    private readonly NoteDatabaseConnectionManager _connectionManager;
    private readonly ILogger<NoteSchemaInitializer>? _logger;
    private readonly INoteSchemaState? _schemaState;

    internal Func<SqliteConnection, CancellationToken, Task>? PostCommitVacuumOverride { get; set; }
    internal Func<CancellationToken, Task>? BeforeChronologicalIndexCommitAsync { get; set; }

    public NoteSchemaInitializer(
        NoteDatabaseConnectionManager connectionManager,
        ILogger<NoteSchemaInitializer>? logger = null,
        INoteSchemaState? schemaState = null)
    {
        _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
        _logger = logger ?? NullLogger<NoteSchemaInitializer>.Instance;
        _schemaState = schemaState;
    }

    // Instance-local seams exercise failures at real provider boundaries; production leaves them unset.
    internal Func<Guid>? MigrationAttemptIdFactory { get; set; }
    internal Func<string, SqliteConnection, CancellationToken, Task>? MigrationCheckpointAsync { get; set; }
    internal Action<string>? MigrationCleanupCompleted { get; set; }

    /// <summary>
    /// Creates or migrates the Notes/Attachments/NoteHashtags/NotesFts tables (and supporting indexes)
    /// if the database's user_version is behind <see cref="CurrentSchemaVersion"/>.
    /// Safe to call on every application startup.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        SqliteConnection? connection = null;
        Exception? failure = null;
        var attempt = new MigrationAttempt();
        bool migrationBoundary = true;
        try
        {
            connection = await _connectionManager.OpenConnectionAsync(ct).ConfigureAwait(false);
            attempt.Stage = "ReadVersion";
            attempt.SourceVersion = await GetUserVersionAsync(connection, null, ct).ConfigureAwait(false);
            RejectFutureVersion(attempt.SourceVersion);
            if (attempt.SourceVersion != CurrentSchemaVersion)
                await MigrateAsync(connection, attempt, ct).ConfigureAwait(false);
            // Optional maintenance retains its independent transaction/error behavior.
            migrationBoundary = false;
            await TryConfigureIncrementalAutoVacuumAsync(connection, ct).ConfigureAwait(false);
            await TryEnsureChronologicalIndexesAsync(connection, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = migrationBoundary && ex is not DataStorageReadOnlyException
                ? SafeMigrationFailure(ex, attempt, ct) : ex;
            if (migrationBoundary && ex is not DataStorageReadOnlyException)
            {
                if (ex is not OperationCanceledException || attempt.MigrationStarted)
                    _schemaState?.MarkDegradedReadOnly(failure.Message);
                LogMigrationDiagnostic(LogLevel.Warning, "{MigrationFailure}", failure.Message);
            }
        }
        finally
        {
            try
            {
                if (connection is not null)
                {
                    Cleanup("ConnectionClose", connection.Close, attempt, ref failure);
                    Cleanup("ConnectionDispose", connection.Dispose, attempt, ref failure);
                }
            }
            finally
            {
                _initLock.Release();
            }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void RejectFutureVersion(long version)
    {
        if (version <= CurrentSchemaVersion) return;
        var error = new NoteSchemaUnsupportedException(version, CurrentSchemaVersion);
        _schemaState?.MarkDegradedReadOnly(error.Message);
        throw error;
    }

    private async Task CheckpointAsync(string stage, SqliteConnection connection, MigrationAttempt attempt, CancellationToken ct)
    {
        attempt.Stage = stage;
        if (MigrationCheckpointAsync is not null)
            await MigrationCheckpointAsync(stage, connection, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    private async Task MigrateAsync(SqliteConnection connection, MigrationAttempt attempt, CancellationToken ct)
    {
        bool exactBackupPublished = false;
        if (attempt.SourceVersion >= 1)
        {
            attempt.Id = (MigrationAttemptIdFactory?.Invoke() ?? Guid.NewGuid()).ToString("N");
            attempt.BackupName = $"{NoteDatabaseConnectionManager.DatabaseFileName}.v{attempt.SourceVersion}.{attempt.Id}.bak";
            exactBackupPublished = await CreatePreMigrationBackupAsync(connection, attempt, ct).ConfigureAwait(false);
        }
        SqliteTransaction? transaction = null;
        Exception? failure = null;
        bool committed = false;
        try
        {
            await CheckpointAsync("BeforeMigration", connection, attempt, ct).ConfigureAwait(false);
            transaction = connection.BeginTransaction(deferred: false);
            attempt.Stage = "RecheckVersion";
            long currentVersion = await GetUserVersionAsync(connection, transaction, ct).ConfigureAwait(false);
            RejectFutureVersion(currentVersion);
            if (currentVersion != CurrentSchemaVersion && currentVersion != attempt.SourceVersion)
                throw new InvalidOperationException("SourceVersionChanged");
            if (currentVersion != CurrentSchemaVersion)
            {
                // A version may have changed again since the snapshot. Never apply DDL against
                // an existing schema without an independently verified backup of that exact version.
                if (currentVersion >= 1 && !exactBackupPublished)
                    throw new InvalidOperationException("SourceVersionBackupUnavailable");
                attempt.MigrationStarted = true;
                attempt.Stage = "Migration";
                if (currentVersion < 1)
                {
                    await ExecuteAsync(connection, transaction, CreateNotesTableSql, ct).ConfigureAwait(false);
                    await ExecuteAsync(connection, transaction, CreateAttachmentsTableSql, ct).ConfigureAwait(false);
                    await ExecuteAsync(connection, transaction, CreateNotesRelatedTickerIndexSql, ct).ConfigureAwait(false);
                    await ExecuteAsync(connection, transaction, CreateNotesCreatedAtIndexSql, ct).ConfigureAwait(false);
                }

                if (currentVersion < 2)
                {
                    if (currentVersion >= 1)
                    {
                        // Notes table already existed at v1 (without the thread columns); add them in place
                        // so existing rows and their data are preserved (SQLite ALTER TABLE ADD COLUMN is non-destructive).
                        await ExecuteAsync(connection, transaction, AddQuotedNoteIdColumnSql, ct).ConfigureAwait(false);
                        await ExecuteAsync(connection, transaction, AddParentNoteIdColumnSql, ct).ConfigureAwait(false);
                    }

                    await ExecuteAsync(connection, transaction, CreateNotesQuotedNoteIdIndexSql, ct).ConfigureAwait(false);
                    await ExecuteAsync(connection, transaction, CreateNotesParentNoteIdIndexSql, ct).ConfigureAwait(false);
                }

                if (currentVersion < 3)
                {
                    if (currentVersion >= 1)
                    {
                        await ExecuteAsync(connection, transaction, AddCatalystDateColumnSql, ct).ConfigureAwait(false);
                    }

                    await ExecuteAsync(connection, transaction, CreateNotesCatalystDateIndexSql, ct).ConfigureAwait(false);
                }

                if (currentVersion < 4)
                {
                    await ExecuteAsync(connection, transaction, CreateExternalChangesTableSql, ct).ConfigureAwait(false);
                    await ExecuteAsync(connection, transaction, CreateExternalChangesNoteIdIndexSql, ct).ConfigureAwait(false);
                    await ExecuteAsync(connection, transaction, CreateExternalChangesPendingIndexSql, ct).ConfigureAwait(false);
                }

                if (currentVersion < 5)
                {
                    await ApplyVersion5MigrationAsync(connection, transaction, currentVersion, ct).ConfigureAwait(false);
                }

                await SetUserVersionAsync(connection, transaction, CurrentSchemaVersion, ct).ConfigureAwait(false);
            }
            await CheckpointAsync("BeforeCommit", connection, attempt, ct).ConfigureAwait(false);
            transaction.Commit();
            committed = true;
            if (attempt.MigrationStarted)
                LogMigrationDiagnostic(LogLevel.Information, "notes.db schema initialized to version {Version}.", CurrentSchemaVersion);
        }
        catch (Exception ex) { failure = SafeMigrationFailure(ex, attempt, ct); }
        finally
        {
            if (transaction is not null)
            {
                if (!committed) Cleanup("Rollback", transaction.Rollback, attempt, ref failure);
                Cleanup("TransactionDispose", transaction.Dispose, attempt, ref failure);
            }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class MigrationAttempt
    {
        public string Stage { get; set; } = "OpenConnection";
        public long SourceVersion { get; set; } = -1;
        public string Id { get; set; } = "none";
        public string BackupName { get; set; } = NoteDatabaseConnectionManager.DatabaseFileName;
        public bool MigrationStarted { get; set; }
        public bool TemporaryHandlesReleased { get; set; } = true;
    }

    private sealed class SafeMigrationException : InvalidOperationException
    {
        public SafeMigrationException(string message) : base(message) { }
        public override string ToString() => $"Notes migration: {Message}";
    }

    private static Exception SafeMigrationFailure(Exception error, MigrationAttempt attempt, CancellationToken ct = default)
    {
        if (error is SafeMigrationException or NoteSchemaUnsupportedException) return error;
        // Never retain provider text, Data dictionaries, filesystem messages or an inner exception chain.
        string message = $"Notes migration stage={attempt.Stage}; category={FailureCategory(error)}; backup={attempt.BackupName}; source={attempt.SourceVersion}; target={CurrentSchemaVersion}; attempt={attempt.Id}.";
        return error is OperationCanceledException
            ? new OperationCanceledException(message, innerException: null, ct)
            : new SafeMigrationException(message);
    }

    private static string FailureCategory(Exception error) => error switch
    {
        OperationCanceledException => "Cancelled",
        UnauthorizedAccessException => "AccessDenied",
        SqliteException sqlite when sqlite.SqliteErrorCode is SqliteBusy or SqliteLocked => "Busy",
        SqliteException => "Sqlite",
        IOException => "IO",
        FormatException => "InvalidData",
        _ => "Validation"
    };

    private void LogMigrationDiagnostic(LogLevel level, string template, params object?[] values)
    {
        // A customer-configured logging provider must not alter a committed outcome,
        // supersede the primary failure, or interrupt independent resource cleanup.
        try { _logger?.Log(level, template, values); }
        catch (Exception) { /* Diagnostics are best effort; never retry the same sink here. */ }
    }

    private bool Cleanup(string stage, Action action, MigrationAttempt attempt, ref Exception? failure)
    {
        try
        {
            action();
            MigrationCleanupCompleted?.Invoke(stage);
            return true;
        }
        catch (Exception ex)
        {
            string previousStage = attempt.Stage;
            attempt.Stage = stage;
            var safe = SafeMigrationFailure(ex, attempt);
            attempt.Stage = previousStage;
            LogMigrationDiagnostic(LogLevel.Warning, "Notes migration cleanup: {CleanupFailure}", safe.Message);
            if (failure is null)
            {
                failure = safe;
                _schemaState?.MarkDegradedReadOnly(safe.Message);
            }
            return false;
        }
    }

    private bool CanEnsureChronologicalIndexes => _connectionManager.IsAvailable && _schemaState?.IsDegradedReadOnly != true;

    private async Task TryEnsureChronologicalIndexesAsync(SqliteConnection connection, CancellationToken ct)
    {
        if (!CanEnsureChronologicalIndexes) return;
        ct.ThrowIfCancellationRequested();

        // This timeout applies only to the optional transaction, not initialization or ordinary migrations.
        int previousTimeout = connection.DefaultTimeout;
        int notesTimeout = NoteDatabaseConnectionManager.ConnectionBusyTimeoutMs / 1000;
        connection.DefaultTimeout = previousTimeout > 0 ? Math.Min(previousTimeout, notesTimeout) : notesTimeout;
        try
        {
            // Outside migration recovery: failure here can only roll back this optional transaction.
            using var transaction = connection.BeginTransaction(deferred: false);
            if (!CanEnsureChronologicalIndexes || await GetUserVersionAsync(connection, transaction, ct).ConfigureAwait(false) != CurrentSchemaVersion)
                return;

            bool activeExists = await HasCompatibleChronologicalIndexAsync(connection, transaction, NoteChronologicalIndexContract.ActiveNewest, ct).ConfigureAwait(false);
            bool tickerExists = await HasCompatibleChronologicalIndexAsync(connection, transaction, NoteChronologicalIndexContract.TickerNewest, ct).ConfigureAwait(false);
            if (activeExists && tickerExists) return;

            if (!CanEnsureChronologicalIndexes) return;
            if (!activeExists) await ExecuteAsync(connection, transaction, NoteChronologicalIndexContract.ActiveNewest.CreateSql, ct).ConfigureAwait(false);
            if (!tickerExists) await ExecuteAsync(connection, transaction, NoteChronologicalIndexContract.TickerNewest.CreateSql, ct).ConfigureAwait(false);
            if (BeforeChronologicalIndexCommitAsync is { } beforeCommit)
                await beforeCommit(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (CanEnsureChronologicalIndexes) transaction.Commit();
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
            ct.ThrowIfCancellationRequested();
            _logger?.LogWarning(ex, "Optional Notes chronological indexes were not added; existing schema preserved. {Reason}", ex.Message);
        }
        finally
        {
            connection.DefaultTimeout = previousTimeout;
        }
    }

    private static async Task<bool> HasCompatibleChronologicalIndexAsync(
        SqliteConnection connection, SqliteTransaction transaction, NoteChronologicalIndexContract.Definition index, CancellationToken ct)
    {
        return await NoteChronologicalIndexContract.InspectAsync(connection, transaction, index, ct).ConfigureAwait(false) switch
        {
            NoteChronologicalIndexContract.Match.Compatible => true,
            NoteChronologicalIndexContract.Match.Missing => false,
            _ => throw IncompatibleChronologicalIndex(index.Name),
        };
    }

    private static InvalidOperationException IncompatibleChronologicalIndex(string name) =>
        new($"Existing Notes schema object '{name}' conflicts with its optional index definition.");

    private async Task<bool> CreatePreMigrationBackupAsync(SqliteConnection source, MigrationAttempt attempt, CancellationToken ct)
    {
        string backupPath = Path.Combine(Path.GetDirectoryName(_connectionManager.DatabasePath)!, attempt.BackupName);
        string temporaryPath = backupPath + ".tmp";
        bool owned = false;
        bool published = false;
        Exception? failure = null;
        try
        {
            await CheckpointAsync("BeforeBackup", source, attempt, ct).ConfigureAwait(false);
            // Do not adopt another attempt's files, including a forced GUID collision.
            RequireNoSnapshotSidecars(backupPath);
            RequireNoSnapshotSidecars(temporaryPath);
            using (new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            owned = true;
            await WithTemporaryConnectionAsync(temporaryPath, SqliteOpenMode.ReadWrite, attempt, ct, async destination =>
            {
                await CheckpointAsync("Backup", source, attempt, ct).ConfigureAwait(false);
                source.BackupDatabase(destination); // Synchronous: cancellation cannot interrupt this native call.
                ct.ThrowIfCancellationRequested();
                using var journal = destination.CreateCommand();
                journal.CommandText = "PRAGMA journal_mode=DELETE;";
                if (!string.Equals(await journal.ExecuteScalarAsync(ct).ConfigureAwait(false) as string, "delete", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("SnapshotJournalMode");
            }).ConfigureAwait(false);
            await CheckpointAsync("BeforeBackupVerification", source, attempt, ct).ConfigureAwait(false);
            if (new FileInfo(temporaryPath).Length <= 0) throw new InvalidOperationException("EmptySnapshot");
            RequireNoSnapshotSidecars(temporaryPath);
            long snapshotVersion = -1;
            await WithTemporaryConnectionAsync(temporaryPath, SqliteOpenMode.ReadOnly, attempt, ct, async verifier =>
            {
                attempt.Stage = "BackupVerification";
                using (var check = verifier.CreateCommand())
                {
                    check.CommandText = "PRAGMA quick_check;";
                    using var rows = await check.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    if (!await rows.ReadAsync(ct).ConfigureAwait(false) || rows.GetString(0) != "ok" || await rows.ReadAsync(ct).ConfigureAwait(false))
                        throw new InvalidOperationException("SnapshotIntegrity");
                }
                snapshotVersion = await GetUserVersionAsync(verifier, null, ct).ConfigureAwait(false);
                // A future schema cannot be validated against today's table layout. Its standalone
                // integrity must still be readable; only the live locked version classifies the attempt.
                if (snapshotVersion > CurrentSchemaVersion) return;
                using var tables = verifier.CreateCommand();
                tables.CommandText = snapshotVersion >= JournalSchemaVersion
                    ? "SELECT COUNT(*) FROM Notes; SELECT COUNT(*) FROM Attachments; SELECT COUNT(*) FROM NoteExternalChanges;"
                    : "SELECT COUNT(*) FROM Notes; SELECT COUNT(*) FROM Attachments;";
                using var tableRows = await tables.ExecuteReaderAsync(ct).ConfigureAwait(false);
                do { while (await tableRows.ReadAsync(ct).ConfigureAwait(false)) _ = tableRows.GetInt64(0); }
                while (await tableRows.NextResultAsync(ct).ConfigureAwait(false));
            }).ConfigureAwait(false);
            RequireNoSnapshotSidecars(temporaryPath);
            // A verified version mismatch is not a valid backup for this attempt. Clean it up and
            // defer the live version decision to the immediate transaction; other faults still fail.
            if (snapshotVersion == attempt.SourceVersion)
            {
                await CheckpointAsync("BeforeBackupPublish", source, attempt, ct).ConfigureAwait(false);
                RequireNoSnapshotSidecars(temporaryPath);
                RequireNoSnapshotSidecars(backupPath);
                File.Move(temporaryPath, backupPath, overwrite: false);
                published = true;
                LogMigrationDiagnostic(LogLevel.Information, "Notes snapshot published: backup={Backup}; source={Source}; target={Target}; attempt={Attempt}.", attempt.BackupName, attempt.SourceVersion, CurrentSchemaVersion, attempt.Id);
            }
        }
        catch (Exception ex) { failure = SafeMigrationFailure(ex, attempt, ct); }
        finally
        {
            if (owned && !published && attempt.TemporaryHandlesReleased)
            {
                // Exact owned paths only; both temporary connections have completed close/dispose attempts.
                foreach (string suffix in new[] { "-journal", "-wal", "-shm", "" })
                    Cleanup("UnpublishedCleanup", () => File.Delete(temporaryPath + suffix), attempt, ref failure);
            }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        return published;
    }

    private async Task WithTemporaryConnectionAsync(string path, SqliteOpenMode mode, MigrationAttempt attempt,
        CancellationToken ct, Func<SqliteConnection, Task> operation)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());
        Exception? failure = null;
        attempt.TemporaryHandlesReleased = false;
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await operation(connection).ConfigureAwait(false);
        }
        catch (Exception ex) { failure = SafeMigrationFailure(ex, attempt, ct); }
        finally
        {
            bool closed = Cleanup(mode == SqliteOpenMode.ReadOnly ? "VerifierClose" : "DestinationClose", connection.Close, attempt, ref failure);
            bool disposed = Cleanup(mode == SqliteOpenMode.ReadOnly ? "VerifierDispose" : "DestinationDispose", connection.Dispose, attempt, ref failure);
            attempt.TemporaryHandlesReleased = closed && disposed;
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RequireNoSnapshotSidecars(string path)
    {
        RequireAbsent(path + "-wal");
        RequireAbsent(path + "-shm");
        RequireAbsent(path + "-journal");
    }

    private static void RequireAbsent(string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        // Access failures are failures, never evidence of absence.
        throw new IOException("SnapshotArtifactExists");
    }

    private static async Task ApplyVersion5MigrationAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long currentVersion,
        CancellationToken ct)
    {
        if (currentVersion >= 1)
        {
            var existingColumns = await GetExistingColumnNamesAsync(connection, transaction, "Notes", ct).ConfigureAwait(false);
            if (!existingColumns.Contains("NormalizedBody"))
            {
                await ExecuteAsync(connection, transaction, AddNormalizedBodyColumnSql, ct).ConfigureAwait(false);
            }
            if (!existingColumns.Contains("CanonicalTicker"))
            {
                await ExecuteAsync(connection, transaction, AddCanonicalTickerColumnSql, ct).ConfigureAwait(false);
            }
            if (!existingColumns.Contains("CreatedAtUtcTicks"))
            {
                await ExecuteAsync(connection, transaction, AddCreatedAtUtcTicksColumnSql, ct).ConfigureAwait(false);
            }
            if (!existingColumns.Contains("UpdatedAtUtcTicks"))
            {
                await ExecuteAsync(connection, transaction, AddUpdatedAtUtcTicksColumnSql, ct).ConfigureAwait(false);
            }
        }

        await ExecuteAsync(connection, transaction, CreateNoteHashtagsTableSql, ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNoteHashtagsTagIndexSql, ct).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, "DROP TRIGGER IF EXISTS Notes_AfterInsert_NotesFts;", ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "DROP TRIGGER IF EXISTS Notes_AfterUpdate_NotesFts;", ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "DROP TRIGGER IF EXISTS Notes_AfterDelete_NotesFts;", ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "DROP TABLE IF EXISTS NotesFts;", ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNotesFtsTableSql, ct).ConfigureAwait(false);

        if (currentVersion >= 1)
        {
            await BackfillVersion5DerivedDataAsync(connection, transaction, ct).ConfigureAwait(false);
        }

        await ExecuteAsync(connection, transaction, RebuildNotesFtsSql, ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNotesFtsInsertTriggerSql, ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNotesFtsDeleteTriggerSql, ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNotesFtsUpdateTriggerSql, ct).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, "DROP INDEX IF EXISTS IX_Notes_ParentNoteId;", ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNotesActiveRootKeysetIndexSql, ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNotesActiveFlatKeysetIndexSql, ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNotesCanonicalTickerActiveIndexSql, ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNotesParentNoteIdPartialIndexSql, ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateNotesUpdatedAtUtcTicksIndexSql, ct).ConfigureAwait(false);
    }

    private static async Task<HashSet<string>> GetExistingColumnNamesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string tableName,
        CancellationToken ct)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    private static async Task BackfillVersion5DerivedDataAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken ct)
    {
        var rows = new List<(string Id, string Body, string? RelatedTicker, string CreatedAt, string UpdatedAt)>();
        using (var selectCmd = connection.CreateCommand())
        {
            selectCmd.Transaction = transaction;
            selectCmd.CommandText = "SELECT Id, Body, RelatedTicker, CreatedAt, UpdatedAt FROM Notes;";
            using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4)));
            }
        }

        if (rows.Count == 0)
        {
            return;
        }

        using var updateCmd = connection.CreateCommand();
        updateCmd.Transaction = transaction;
        updateCmd.CommandText = """
            UPDATE Notes
            SET NormalizedBody = $normBody,
                CanonicalTicker = $canonTicker,
                CreatedAtUtcTicks = $createdTicks,
                UpdatedAtUtcTicks = $updatedTicks
            WHERE Id = $id;
            """;
        var pNormBody = updateCmd.Parameters.Add("$normBody", SqliteType.Text);
        var pCanonTicker = updateCmd.Parameters.Add("$canonTicker", SqliteType.Text);
        var pCreatedTicks = updateCmd.Parameters.Add("$createdTicks", SqliteType.Integer);
        var pUpdatedTicks = updateCmd.Parameters.Add("$updatedTicks", SqliteType.Integer);
        var pId = updateCmd.Parameters.Add("$id", SqliteType.Text);

        using var tagCmd = connection.CreateCommand();
        tagCmd.Transaction = transaction;
        tagCmd.CommandText = "INSERT OR IGNORE INTO NoteHashtags (NoteId, NormalizedTag) VALUES ($noteId, $tag);";
        var pNoteId = tagCmd.Parameters.Add("$noteId", SqliteType.Text);
        var pTag = tagCmd.Parameters.Add("$tag", SqliteType.Text);

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();

            pNormBody.Value = NoteRowCodec.NormalizeBody(row.Body);
            string? canonicalTicker = NoteRowCodec.CanonicalizeTicker(row.RelatedTicker);
            pCanonTicker.Value = canonicalTicker is null ? DBNull.Value : canonicalTicker;
            pCreatedTicks.Value = NoteRowCodec.ToUtcTicks(NoteRowCodec.DeserializeDateTime(row.CreatedAt));
            pUpdatedTicks.Value = NoteRowCodec.ToUtcTicks(NoteRowCodec.DeserializeDateTime(row.UpdatedAt));
            pId.Value = row.Id;
            await updateCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            ImmutableArray<string> tags = NoteRowCodec.ExtractDistinctNormalizedTags(row.Body);
            for (int i = 0; i < tags.Length; i++)
            {
                pNoteId.Value = row.Id;
                pTag.Value = tags[i];
                await tagCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private async Task TryConfigureIncrementalAutoVacuumAsync(SqliteConnection connection, CancellationToken ct)
    {
        try
        {
            if (PostCommitVacuumOverride is not null)
            {
                await PostCommitVacuumOverride(connection, ct).ConfigureAwait(false);
                return;
            }

            long autoVacuum;
            using (var checkCmd = connection.CreateCommand())
            {
                checkCmd.CommandText = "PRAGMA auto_vacuum;";
                object? result = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                autoVacuum = result is long value ? value : 0;
            }

            if (autoVacuum == AutoVacuumIncremental)
            {
                return;
            }

            using var vacuumCmd = connection.CreateCommand();
            vacuumCmd.CommandText = "PRAGMA auto_vacuum = INCREMENTAL; VACUUM;";
            await vacuumCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteBusy or SqliteLocked)
        {
            _logger?.LogWarning(ex, "Skipped post-migration VACUUM for auto_vacuum=INCREMENTAL because notes.db is busy.");
        }
    }

    internal static async Task<long> GetUserVersionAsync(SqliteConnection connection, SqliteTransaction? transaction = null, CancellationToken ct = default)
    {
        using var command = connection.CreateCommand();
        if (transaction != null)
        {
            command.Transaction = transaction;
        }
        command.CommandText = "PRAGMA user_version;";
        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is long version ? version : 0;
    }

    private static async Task SetUserVersionAsync(SqliteConnection connection, SqliteTransaction transaction, long version, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // PRAGMA does not support parameter binding; the value is a compile-time constant, not user input.
        command.CommandText = $"PRAGMA user_version = {version};";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private const string CreateNotesTableSql = """
        CREATE TABLE IF NOT EXISTS Notes (
            Id TEXT PRIMARY KEY NOT NULL,
            Body TEXT NOT NULL,
            CreatedAt TEXT NOT NULL,
            UpdatedAt TEXT NOT NULL,
            ChartAnchorDate TEXT NULL,
            ChartTimeframe INTEGER NULL,
            RelatedTicker TEXT NULL,
            HashtagsJson TEXT NOT NULL DEFAULT '[]',
            AttachmentIdsJson TEXT NOT NULL DEFAULT '[]',
            LinkUrlsJson TEXT NOT NULL DEFAULT '[]',
            IsPinned INTEGER NOT NULL DEFAULT 0,
            IsDeleted INTEGER NOT NULL DEFAULT 0,
            QuotedNoteId TEXT NULL,
            ParentNoteId TEXT NULL,
            CatalystDate TEXT NULL,
            NormalizedBody TEXT NOT NULL DEFAULT '',
            CanonicalTicker TEXT NULL,
            CreatedAtUtcTicks INTEGER NOT NULL DEFAULT 0,
            UpdatedAtUtcTicks INTEGER NOT NULL DEFAULT 0
        );
        """;

    private const string CreateAttachmentsTableSql = """
        CREATE TABLE IF NOT EXISTS Attachments (
            Id TEXT PRIMARY KEY NOT NULL,
            StoredFileName TEXT NOT NULL,
            OriginalFileName TEXT NOT NULL,
            MimeType TEXT NOT NULL,
            Width INTEGER NOT NULL,
            Height INTEGER NOT NULL,
            FileSizeBytes INTEGER NOT NULL,
            CreatedAt TEXT NOT NULL
        );
        """;

    private const string CreateNotesRelatedTickerIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_RelatedTicker ON Notes(RelatedTicker);";

    private const string CreateNotesCreatedAtIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_CreatedAt ON Notes(CreatedAt);";

    private const string AddQuotedNoteIdColumnSql =
        "ALTER TABLE Notes ADD COLUMN QuotedNoteId TEXT NULL;";

    private const string AddParentNoteIdColumnSql =
        "ALTER TABLE Notes ADD COLUMN ParentNoteId TEXT NULL;";

    private const string CreateNotesQuotedNoteIdIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_QuotedNoteId ON Notes(QuotedNoteId);";

    private const string CreateNotesParentNoteIdIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_ParentNoteId ON Notes(ParentNoteId);";

    private const string AddCatalystDateColumnSql =
        "ALTER TABLE Notes ADD COLUMN CatalystDate TEXT NULL;";

    private const string CreateNotesCatalystDateIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_CatalystDate ON Notes(CatalystDate);";

    // The journal of writes made outside the GUI process (see NoteExternalWriteService / ExternalNoteChangeApplier).
    private const string CreateExternalChangesTableSql = """
        CREATE TABLE IF NOT EXISTS NoteExternalChanges (
            Seq INTEGER PRIMARY KEY AUTOINCREMENT,
            NoteId TEXT NOT NULL,
            Operation TEXT NOT NULL CHECK (Operation IN ('create','update','delete')),
            ClientName TEXT NULL,
            ChangedAt TEXT NOT NULL,
            TickerBefore TEXT NULL,
            TickerAfter TEXT NULL,
            RowBeforeJson TEXT NULL,
            IsApplied INTEGER NOT NULL DEFAULT 0
        );
        """;

    private const string CreateExternalChangesNoteIdIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_NoteExternalChanges_NoteId ON NoteExternalChanges(NoteId);";

    private const string CreateExternalChangesPendingIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_NoteExternalChanges_Pending ON NoteExternalChanges(Seq) WHERE IsApplied = 0;";

    private const string AddNormalizedBodyColumnSql =
        "ALTER TABLE Notes ADD COLUMN NormalizedBody TEXT NOT NULL DEFAULT '';";

    private const string AddCanonicalTickerColumnSql =
        "ALTER TABLE Notes ADD COLUMN CanonicalTicker TEXT NULL;";

    private const string AddCreatedAtUtcTicksColumnSql =
        "ALTER TABLE Notes ADD COLUMN CreatedAtUtcTicks INTEGER NOT NULL DEFAULT 0;";

    private const string AddUpdatedAtUtcTicksColumnSql =
        "ALTER TABLE Notes ADD COLUMN UpdatedAtUtcTicks INTEGER NOT NULL DEFAULT 0;";

    private const string CreateNoteHashtagsTableSql = """
        CREATE TABLE IF NOT EXISTS NoteHashtags (
            NoteId TEXT NOT NULL,
            NormalizedTag TEXT NOT NULL,
            PRIMARY KEY (NoteId, NormalizedTag),
            FOREIGN KEY (NoteId) REFERENCES Notes(Id) ON DELETE CASCADE
        );
        """;

    private const string CreateNoteHashtagsTagIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_NoteHashtags_NormalizedTag_NoteId ON NoteHashtags(NormalizedTag, NoteId);";

    private const string CreateNotesFtsTableSql = """
        CREATE VIRTUAL TABLE IF NOT EXISTS NotesFts USING fts5(
            NormalizedBody,
            content='Notes',
            content_rowid='rowid',
            tokenize='trigram case_sensitive 1'
        );
        """;

    private const string RebuildNotesFtsSql =
        "INSERT INTO NotesFts(NotesFts) VALUES('rebuild');";

    private const string CreateNotesFtsInsertTriggerSql = """
        CREATE TRIGGER IF NOT EXISTS Notes_AfterInsert_NotesFts AFTER INSERT ON Notes BEGIN
            INSERT INTO NotesFts(rowid, NormalizedBody) VALUES (new.rowid, new.NormalizedBody);
        END;
        """;

    private const string CreateNotesFtsDeleteTriggerSql = """
        CREATE TRIGGER IF NOT EXISTS Notes_AfterDelete_NotesFts AFTER DELETE ON Notes BEGIN
            INSERT INTO NotesFts(NotesFts, rowid, NormalizedBody) VALUES ('delete', old.rowid, old.NormalizedBody);
        END;
        """;

    private const string CreateNotesFtsUpdateTriggerSql = """
        CREATE TRIGGER IF NOT EXISTS Notes_AfterUpdate_NotesFts AFTER UPDATE OF NormalizedBody ON Notes BEGIN
            INSERT INTO NotesFts(NotesFts, rowid, NormalizedBody) VALUES ('delete', old.rowid, old.NormalizedBody);
            INSERT INTO NotesFts(rowid, NormalizedBody) VALUES (new.rowid, new.NormalizedBody);
        END;
        """;

    private const string CreateNotesActiveRootKeysetIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_Active_Root_Keyset ON Notes(IsPinned DESC, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0 AND ParentNoteId IS NULL;";

    private const string CreateNotesActiveFlatKeysetIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_Active_Flat_Keyset ON Notes(IsPinned DESC, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0;";

    private const string CreateNotesCanonicalTickerActiveIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_CanonicalTicker_Active ON Notes(CanonicalTicker, IsPinned DESC, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0 AND CanonicalTicker IS NOT NULL;";

    private const string CreateNotesParentNoteIdPartialIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_ParentNoteId_Partial ON Notes(ParentNoteId, CreatedAtUtcTicks ASC) WHERE ParentNoteId IS NOT NULL;";

    private const string CreateNotesUpdatedAtUtcTicksIndexSql =
        "CREATE INDEX IF NOT EXISTS IX_Notes_UpdatedAtUtcTicks ON Notes(UpdatedAtUtcTicks DESC);";
}
