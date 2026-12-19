using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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
    private const string ActiveNewestIndexName = "IX_Notes_Active_Newest_Keyset";
    private const string TickerNewestIndexName = "IX_Notes_CanonicalTicker_Newest";
    private const string CreateActiveNewestIndexSql =
        "CREATE INDEX " + ActiveNewestIndexName + " ON Notes(CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0;";
    private const string CreateTickerNewestIndexSql =
        "CREATE INDEX " + TickerNewestIndexName + " ON Notes(CanonicalTicker, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0 AND CanonicalTicker IS NOT NULL;";

    // Match exactly the proven predicates (allowing whitespace, case and identifier quoting).
    private static readonly Regex ChronologicalIndexPredicate = new(
        """\A\s*WHERE\s+(?:IsDeleted|"IsDeleted"|\[IsDeleted\]|`IsDeleted`)\s*=\s*0(?:\s+(?<ticker>AND\s+(?:CanonicalTicker|"CanonicalTicker"|\[CanonicalTicker\]|`CanonicalTicker`)\s+IS\s+NOT\s+NULL))?\s*;?\s*\z""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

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

    /// <summary>
    /// Creates or migrates the Notes/Attachments/NoteHashtags/NotesFts tables (and supporting indexes)
    /// if the database's user_version is behind <see cref="CurrentSchemaVersion"/>.
    /// Safe to call on every application startup.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var connection = await _connectionManager.OpenConnectionAsync(ct).ConfigureAwait(false);

            var currentVersion = await GetUserVersionAsync(connection, null, ct).ConfigureAwait(false);
            if (currentVersion > CurrentSchemaVersion)
            {
                var reason = $"Notes database schema version {currentVersion} is newer than supported version {CurrentSchemaVersion}.";
                _schemaState?.MarkDegradedReadOnly(reason);
                throw new NoteSchemaUnsupportedException(currentVersion, CurrentSchemaVersion);
            }

            if (currentVersion == CurrentSchemaVersion)
            {
                _logger?.LogDebug("notes.db schema already at version {Version}; checking incremental auto_vacuum.", currentVersion);
                await TryConfigureIncrementalAutoVacuumAsync(connection, ct).ConfigureAwait(false);
                await TryEnsureChronologicalIndexesAsync(connection, ct).ConfigureAwait(false);
                return;
            }

            string dbPath = _connectionManager.DatabasePath;
            string? backupPath = null;
            if (currentVersion >= 1 && !string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath))
            {
                backupPath = await CreatePreMigrationBackupAsync(connection, dbPath, _logger, ct).ConfigureAwait(false);
            }

            bool shouldConfigureAutoVacuum = false;
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                try
                {
                    currentVersion = await GetUserVersionAsync(connection, transaction, ct).ConfigureAwait(false);
                    if (currentVersion > CurrentSchemaVersion)
                    {
                        transaction.Rollback();
                        var reason = $"Notes database schema version {currentVersion} is newer than supported version {CurrentSchemaVersion}.";
                        _schemaState?.MarkDegradedReadOnly(reason);
                        throw new NoteSchemaUnsupportedException(currentVersion, CurrentSchemaVersion);
                    }

                    if (currentVersion == CurrentSchemaVersion)
                    {
                        _logger?.LogDebug("notes.db schema already at version {Version}; skipping initialization.", currentVersion);
                        transaction.Commit();
                        shouldConfigureAutoVacuum = true;
                    }
                    else
                    {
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

                        transaction.Commit();
                        shouldConfigureAutoVacuum = true;
                        _logger?.LogInformation("notes.db schema initialized to version {Version}.", CurrentSchemaVersion);
                    }
                }
                catch (NoteSchemaUnsupportedException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    try
                    {
                        transaction.Rollback();
                    }
                    catch
                    {
                        // Ignore rollback failures when SQLite has already aborted the transaction.
                    }

                    transaction.Dispose();
                    connection.Close();
                    SqliteConnection.ClearPool(connection);

                    if (backupPath is not null && File.Exists(backupPath))
                    {
                        try
                        {
                            DeleteWalSidecars(dbPath);
                            File.Copy(backupPath, dbPath, overwrite: true);
                            _schemaState?.MarkDegradedReadOnly($"Notes database migration to v{CurrentSchemaVersion} failed and was rolled back: {ex.Message}");
                        }
                        catch (Exception restoreEx)
                        {
                            _schemaState?.MarkDegradedReadOnly($"Failed to restore notes.db after migration failure: {restoreEx.Message}");
                        }
                    }
                    else if (currentVersion >= 1)
                    {
                        _schemaState?.MarkDegradedReadOnly($"Notes database migration to v{CurrentSchemaVersion} failed: {ex.Message}");
                    }

                    throw;
                }
            }

            if (shouldConfigureAutoVacuum)
            {
                await TryConfigureIncrementalAutoVacuumAsync(connection, ct).ConfigureAwait(false);
            }

            await TryEnsureChronologicalIndexesAsync(connection, ct).ConfigureAwait(false);
        }
        finally
        {
            _initLock.Release();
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

            bool activeExists = await HasCompatibleChronologicalIndexAsync(connection, transaction, ActiveNewestIndexName, tickerScoped: false, ct).ConfigureAwait(false);
            bool tickerExists = await HasCompatibleChronologicalIndexAsync(connection, transaction, TickerNewestIndexName, tickerScoped: true, ct).ConfigureAwait(false);
            if (activeExists && tickerExists) return;

            if (!CanEnsureChronologicalIndexes) return;
            if (!activeExists) await ExecuteAsync(connection, transaction, CreateActiveNewestIndexSql, ct).ConfigureAwait(false);
            if (!tickerExists) await ExecuteAsync(connection, transaction, CreateTickerNewestIndexSql, ct).ConfigureAwait(false);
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
        SqliteConnection connection, SqliteTransaction transaction, string name, bool tickerScoped, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT s.tbl_name, s.sql, i."unique", i.origin, i.partial
            FROM sqlite_schema s
            LEFT JOIN pragma_index_list('Notes') i ON i.name = s.name
            WHERE s.name = $name COLLATE NOCASE AND s.type IN ('index', 'table', 'view');
            """;
        command.Parameters.AddWithValue("$name", name);
        using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return false;
            if (!string.Equals(reader.GetString(0), "Notes", StringComparison.OrdinalIgnoreCase) || reader.IsDBNull(1) ||
                reader.IsDBNull(2) || reader.GetInt64(2) != 0 || reader.GetString(3) != "c" || reader.GetInt64(4) != 1)
                throw IncompatibleChronologicalIndex(name);

            string sql = reader.GetString(1);
            int keyListEnd = sql.IndexOf(')');
            if (keyListEnd < 0) throw IncompatibleChronologicalIndex(name);
            var match = ChronologicalIndexPredicate.Match(sql[(keyListEnd + 1)..]);
            if (!match.Success || match.Groups["ticker"].Success != tickerScoped)
                throw IncompatibleChronologicalIndex(name);
        }

        command.CommandText = "SELECT name, \"desc\", coll FROM pragma_index_xinfo($name) WHERE \"key\" = 1 ORDER BY seqno;";
        using var columns = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if ((tickerScoped && !await ReadExpectedKeyAsync("CanonicalTicker", descending: false).ConfigureAwait(false)) ||
            !await ReadExpectedKeyAsync("CreatedAtUtcTicks", descending: true).ConfigureAwait(false) ||
            !await ReadExpectedKeyAsync("Id", descending: true).ConfigureAwait(false) ||
            await columns.ReadAsync(ct).ConfigureAwait(false))
            throw IncompatibleChronologicalIndex(name);

        return true;

        async Task<bool> ReadExpectedKeyAsync(string column, bool descending) =>
            await columns.ReadAsync(ct).ConfigureAwait(false) && !columns.IsDBNull(0) &&
            string.Equals(columns.GetString(0), column, StringComparison.OrdinalIgnoreCase) &&
            columns.GetBoolean(1) == descending && string.Equals(columns.GetString(2), "BINARY", StringComparison.OrdinalIgnoreCase);
    }

    private static InvalidOperationException IncompatibleChronologicalIndex(string name) =>
        new($"Existing Notes schema object '{name}' conflicts with its optional index definition.");

    private static async Task<string> CreatePreMigrationBackupAsync(
        SqliteConnection connection,
        string dbPath,
        ILogger<NoteSchemaInitializer>? logger,
        CancellationToken ct)
    {
        using (var checkpointCmd = connection.CreateCommand())
        {
            checkpointCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            using var reader = await checkpointCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                long busy = reader.GetInt64(0);
                if (busy != 0)
                {
                    logger?.LogWarning("wal_checkpoint(TRUNCATE) reported busy={Busy} before creating v4 backup.", busy);
                }
            }
        }

        string bakTmpPath = dbPath + ".v4.bak.tmp";
        string bakPath = dbPath + ".v4.bak";

        if (File.Exists(bakTmpPath))
        {
            File.Delete(bakTmpPath);
        }

        File.Copy(dbPath, bakTmpPath, overwrite: true);
        var tmpInfo = new FileInfo(bakTmpPath);
        if (!tmpInfo.Exists || tmpInfo.Length <= 0)
        {
            throw new IOException($"Pre-migration backup file was empty: {bakTmpPath}");
        }

        File.Move(bakTmpPath, bakPath, overwrite: true);
        return bakPath;
    }

    private static void DeleteWalSidecars(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
        {
            return;
        }

        string walPath = dbPath + "-wal";
        string shmPath = dbPath + "-shm";
        if (File.Exists(walPath))
        {
            File.Delete(walPath);
        }

        if (File.Exists(shmPath))
        {
            File.Delete(shmPath);
        }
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
