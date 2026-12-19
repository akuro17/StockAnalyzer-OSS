using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Services.Notes;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Notes;

public class NoteSchemaInitializerTests
{
    private const string Nt03ActiveIndex = "IX_Notes_Active_Newest_Keyset";
    private const string Nt03TickerIndex = "IX_Notes_CanonicalTicker_Newest";
    private const string Nt03DropOptionalIndexes = $"DROP INDEX {Nt03ActiveIndex}; DROP INDEX {Nt03TickerIndex};";

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task NT03_Initialize_AddsOnlyProvenIndexesAndIsIdempotent(int version)
    {
        using var fixture = new Nt03Fixture();
        var manager = fixture.Manager;
        var id = Guid.NewGuid().ToString("D");
        if (version >= 4) await SeedVersion4DatabaseAsync(manager, id, "preserved note", "2026-08-12T10:00:00Z", "2026-08-12T10:00:00Z", "NVDA");
        if (version == 5) await fixture.InitializeHistoricalV5Async();

        var original = version == 5 ? await Nt03IndexDefinitionsAsync(manager) : null;
        await new NoteSchemaInitializer(manager).InitializeAsync();
        var indexes = await Nt03IndexDefinitionsAsync(manager);
        Assert.Equal(5L, await GetUserVersionAsync(manager));
        Assert.Contains(Nt03ActiveIndex, indexes.Keys);
        Assert.Contains(Nt03TickerIndex, indexes.Keys);
        Assert.Equal(new[] { "CreatedAtUtcTicks", "Id" }, await GetIndexColumnsAsync(manager, Nt03ActiveIndex));
        Assert.Equal(new[] { "CanonicalTicker", "CreatedAtUtcTicks", "Id" }, await GetIndexColumnsAsync(manager, Nt03TickerIndex));
        Assert.Contains("IX_Notes_Active_Root_Keyset", indexes.Keys);
        Assert.Contains("IX_Notes_Active_Flat_Keyset", indexes.Keys);
        Assert.Contains("IX_Notes_CanonicalTicker_Active", indexes.Keys);
        if (original is not null)
        {
            Assert.Equal(original, indexes.Where(x => x.Key != Nt03ActiveIndex && x.Key != Nt03TickerIndex));
        }
        var schemaCookie = await Nt03ExecuteScalarAsync(manager, "PRAGMA schema_version;");
        await new NoteSchemaInitializer(manager).InitializeAsync();
        Assert.Equal(schemaCookie, await Nt03ExecuteScalarAsync(manager, "PRAGMA schema_version;"));
        Assert.Equal(indexes, await Nt03IndexDefinitionsAsync(manager));
        if (version >= 4) Assert.Equal("preserved note", await Nt03ExecuteScalarAsync(manager, "SELECT Body FROM Notes;"));
    }

    [Theory]
    [InlineData("CanonicalTicker, Body DESC, Id DESC", "IsDeleted = 0 AND CanonicalTicker IS NOT NULL")]
    [InlineData("CanonicalTicker, CreatedAtUtcTicks ASC, Id DESC", "IsDeleted = 0 AND CanonicalTicker IS NOT NULL")]
    [InlineData("CanonicalTicker, CreatedAtUtcTicks DESC, Id DESC", "IsDeleted = 1 AND CanonicalTicker IS NOT NULL")]
    public async Task NT03_Initialize_PreservesAndReportsIncompatibleSameName(string columns, string predicate)
    {
        using var fixture = new Nt03Fixture();
        var manager = fixture.Manager;
        await fixture.InitializeHistoricalV5Async();
        await Nt03ExecuteScalarAsync(manager, $"CREATE INDEX {Nt03TickerIndex} ON Notes({columns}) WHERE {predicate};");
        var before = await Nt03IndexDefinitionsAsync(manager);
        var logger = new CapturingLogger<NoteSchemaInitializer>();

        await new NoteSchemaInitializer(manager, logger).InitializeAsync();

        Assert.Equal(before, await Nt03IndexDefinitionsAsync(manager));
        Assert.DoesNotContain(Nt03ActiveIndex, before.Keys);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(Nt03TickerIndex, StringComparison.Ordinal));
        Assert.Equal(5L, await GetUserVersionAsync(manager));
    }

    [Fact]
    public async Task NT03_Initialize_KeepsExistingCompatibleDefinitionWithoutRedefinition()
    {
        using var fixture = new Nt03Fixture();
        var manager = fixture.Manager;
        await fixture.InitializeHistoricalV5Async();
        await Nt03ExecuteScalarAsync(manager, $"""
            CREATE INDEX "{Nt03TickerIndex}" ON "Notes"("CanonicalTicker" ASC, [CreatedAtUtcTicks] DESC, `Id` DESC)
            where [IsDeleted]=0 and "CanonicalTicker" is not null;
            """);
        var before = await Nt03IndexDefinitionsAsync(manager);
        await new NoteSchemaInitializer(manager).InitializeAsync();
        var after = await Nt03IndexDefinitionsAsync(manager);
        Assert.Contains(Nt03ActiveIndex, after.Keys);
        Assert.Equal(before[Nt03TickerIndex], after[Nt03TickerIndex]);
    }

    [Fact]
    public async Task NDB07_SharedIndexInspectorPreservesInitializerDiagnosticForNamedTable()
    {
        using var fixture = new Nt03Fixture();
        var manager = fixture.Manager;
        await fixture.InitializeHistoricalV5Async();
        await Nt03ExecuteScalarAsync(manager, $"CREATE TABLE {Nt03TickerIndex}(Id TEXT);");
        var before = await Nt03IndexDefinitionsAsync(manager);
        var schemaCookie = await Nt03ExecuteScalarAsync(manager, "PRAGMA schema_version;");
        var logger = new CapturingLogger<NoteSchemaInitializer>();

        await new NoteSchemaInitializer(manager, logger).InitializeAsync();

        Assert.Equal(before, await Nt03IndexDefinitionsAsync(manager));
        Assert.Equal(schemaCookie, await Nt03ExecuteScalarAsync(manager, "PRAGMA schema_version;"));
        Assert.Equal("table", await Nt03ExecuteScalarAsync(manager, $"SELECT type FROM sqlite_schema WHERE name = '{Nt03TickerIndex}';"));
        Assert.Equal(5L, await GetUserVersionAsync(manager));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning &&
            e.Message.Contains($"Existing Notes schema object '{Nt03TickerIndex}' conflicts with its optional index definition.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("read-only")]
    [InlineData("degraded")]
    [InlineData("future")]
    public async Task NT03_Initialize_IneligibleStorageAddsNoOptionalDdl(string condition)
    {
        using var fixture = new Nt03Fixture();
        var manager = fixture.Manager;
        await fixture.InitializeHistoricalV5Async();
        var before = await Nt03IndexDefinitionsAsync(manager);
        var schema = new NoteSchemaState();
        if (condition == "read-only")
        {
            var storage = new DataStorageState(new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, fixture.Root, null));
            var readOnlyManager = new NoteDatabaseConnectionManager(notesDirectoryOverride: fixture.Root, dataStorageState: storage, pooling: false);
            await Assert.ThrowsAsync<DataStorageReadOnlyException>(() => new NoteSchemaInitializer(readOnlyManager, schemaState: schema).InitializeAsync());
        }
        else if (condition == "future")
        {
            await Nt03ExecuteScalarAsync(manager, $"PRAGMA user_version = {NoteSchemaInitializer.CurrentSchemaVersion + 1};");
            await Assert.ThrowsAsync<NoteSchemaUnsupportedException>(() => new NoteSchemaInitializer(manager, schemaState: schema).InitializeAsync());
        }
        else
        {
            schema.MarkDegradedReadOnly("synthetic prior failure");
            await new NoteSchemaInitializer(manager, schemaState: schema).InitializeAsync();
        }
        Assert.Equal(before, await Nt03IndexDefinitionsAsync(manager));
        Assert.Equal(condition == "future" ? NoteSchemaInitializer.CurrentSchemaVersion + 1 : 5L, await GetUserVersionAsync(manager));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NT03_Initialize_OptionalTransactionRollsBackWithoutRestoringMigration(bool cancel)
    {
        using var fixture = new Nt03Fixture();
        var manager = fixture.Manager;
        await SeedVersion4DatabaseAsync(manager, Guid.NewGuid().ToString("D"), "migrated note", "2026-08-12T10:00:00Z", "2026-08-12T10:00:00Z", "NVDA");
        var logger = new CapturingLogger<NoteSchemaInitializer>();
        var state = new NoteSchemaState();
        using var cts = new CancellationTokenSource();
        int reachedCommit = 0;
        var initializer = new NoteSchemaInitializer(manager, logger, state)
        {
            BeforeChronologicalIndexCommitAsync = _ =>
            {
                reachedCommit++;
                if (!cancel) throw new SqliteException("synthetic optional index commit error", 1);
                cts.Cancel();
                return Task.CompletedTask;
            }
        };

        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initializer.InitializeAsync(cts.Token));
        else await initializer.InitializeAsync(cts.Token);

        Assert.Equal(1, reachedCommit);
        Assert.Equal(5L, await GetUserVersionAsync(manager));
        Assert.Equal("migrated note", await Nt03ExecuteScalarAsync(manager, "SELECT Body FROM Notes;"));
        var indexes = await Nt03IndexDefinitionsAsync(manager);
        Assert.DoesNotContain(Nt03ActiveIndex, indexes.Keys);
        Assert.DoesNotContain(Nt03TickerIndex, indexes.Keys);
        Assert.Contains("IX_Notes_Active_Root_Keyset", indexes.Keys);
        Assert.Contains("IX_Notes_Active_Flat_Keyset", indexes.Keys);
        Assert.Contains("IX_Notes_CanonicalTicker_Active", indexes.Keys);
        Assert.False(state.IsDegradedReadOnly);
        if (!cancel) Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("synthetic optional index commit error", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NT03_Initialize_SerializesInitializersAndGuardsOptionalWritesWithImmediateTransaction()
    {
        using var fixture = new Nt03Fixture();
        await fixture.InitializeHistoricalV5Async();
        var reachedCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new NoteSchemaInitializer(fixture.Manager)
        {
            BeforeChronologicalIndexCommitAsync = async ct =>
            {
                reachedCommit.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            }
        };
        var otherManager = new NoteDatabaseConnectionManager(notesDirectoryOverride: fixture.Root, pooling: false, defaultTimeoutSeconds: 1);
        var second = new NoteSchemaInitializer(otherManager);
        var firstTask = first.InitializeAsync();
        Task? secondTask = null;
        try
        {
            await reachedCommit.Task.WaitAsync(TimeSpan.FromSeconds(10));
            secondTask = second.InitializeAsync();
            Assert.False(secondTask.IsCompleted);
            await using var competitor = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = fixture.Manager.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 1,
            }.ToString());
            await competitor.OpenAsync();
            var busy = Assert.Throws<SqliteException>(() => competitor.BeginTransaction(deferred: false).Dispose());
            Assert.Contains(busy.SqliteErrorCode, new[] { 5, 6 });
        }
        finally
        {
            release.TrySetResult();
            await Task.WhenAll(firstTask, secondTask ?? Task.CompletedTask);
        }
        var indexes = await Nt03IndexDefinitionsAsync(fixture.Manager);
        Assert.Contains(Nt03ActiveIndex, indexes.Keys);
        Assert.Contains(Nt03TickerIndex, indexes.Keys);
    }

    private sealed class Nt03Fixture : IDisposable
    {
        public string Root { get; } = CreateIsolatedTempDirectory();
        public NoteDatabaseConnectionManager Manager { get; }

        public Nt03Fixture() => Manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: Root, pooling: false);

        public async Task InitializeHistoricalV5Async()
        {
            await new NoteSchemaInitializer(Manager).InitializeAsync();
            await Nt03ExecuteScalarAsync(Manager, Nt03DropOptionalIndexes);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { /* Temporary databases may still have a native handle. */ }
        }
    }

    private static async Task<object?> Nt03ExecuteScalarAsync(NoteDatabaseConnectionManager manager, string sql)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private static async Task<SortedDictionary<string, string>> Nt03IndexDefinitionsAsync(NoteDatabaseConnectionManager manager)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'Notes' AND sql IS NOT NULL;";
        using var reader = await command.ExecuteReaderAsync();
        var definitions = new SortedDictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync()) definitions.Add(reader.GetString(0), reader.GetString(1));
        return definitions;
    }

    private static string CreateIsolatedTempDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_notes_schema_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        return tempDir;
    }

    private static async Task<List<string>> GetTableNamesAsync(NoteDatabaseConnectionManager manager)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;";
        using var reader = await command.ExecuteReaderAsync();

        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }

    private static async Task<List<string>> GetIndexNamesAsync(NoteDatabaseConnectionManager manager)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type='index' ORDER BY name;";
        using var reader = await command.ExecuteReaderAsync();

        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }

    private static async Task<List<string>> GetIndexColumnsAsync(NoteDatabaseConnectionManager manager, string indexName)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA index_info('{indexName}');";
        using var reader = await command.ExecuteReaderAsync();

        var cols = new List<string>();
        while (await reader.ReadAsync())
        {
            cols.Add(reader.GetString(2));
        }
        return cols;
    }

    private static async Task<List<string>> GetTriggerNamesAsync(NoteDatabaseConnectionManager manager)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type='trigger' ORDER BY name;";
        using var reader = await command.ExecuteReaderAsync();

        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }

    private static async Task<long> GetUserVersionAsync(NoteDatabaseConnectionManager manager)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<long> GetAutoVacuumAsync(NoteDatabaseConnectionManager manager)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA auto_vacuum;";
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task SeedVersion4DatabaseAsync(NoteDatabaseConnectionManager manager, string noteId, string body, string createdAt, string updatedAt, string? relatedTicker)
    {
        using var connection = await manager.OpenConnectionAsync();
        using (var ddl = connection.CreateCommand())
        {
            ddl.CommandText = """
                CREATE TABLE Notes (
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
                    CatalystDate TEXT NULL
                );
                CREATE TABLE Attachments (
                    Id TEXT PRIMARY KEY NOT NULL,
                    StoredFileName TEXT NOT NULL,
                    OriginalFileName TEXT NOT NULL,
                    MimeType TEXT NOT NULL,
                    Width INTEGER NOT NULL,
                    Height INTEGER NOT NULL,
                    FileSizeBytes INTEGER NOT NULL,
                    CreatedAt TEXT NOT NULL
                );
                CREATE TABLE NoteExternalChanges (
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
                CREATE INDEX IX_Notes_RelatedTicker ON Notes(RelatedTicker);
                CREATE INDEX IX_Notes_CreatedAt ON Notes(CreatedAt);
                CREATE INDEX IX_Notes_QuotedNoteId ON Notes(QuotedNoteId);
                CREATE INDEX IX_Notes_ParentNoteId ON Notes(ParentNoteId);
                CREATE INDEX IX_Notes_CatalystDate ON Notes(CatalystDate);
                CREATE INDEX IX_NoteExternalChanges_NoteId ON NoteExternalChanges(NoteId);
                CREATE INDEX IX_NoteExternalChanges_Pending ON NoteExternalChanges(Seq) WHERE IsApplied = 0;
                PRAGMA user_version = 4;
                """;
            await ddl.ExecuteNonQueryAsync();
        }

        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO Notes (Id, Body, CreatedAt, UpdatedAt, RelatedTicker, HashtagsJson, AttachmentIdsJson, LinkUrlsJson, IsPinned, IsDeleted)
            VALUES ($id, $body, $createdAt, $updatedAt, $ticker, '[]', '[]', '[]', 0, 0);
            """;
        insert.Parameters.AddWithValue("$id", noteId);
        insert.Parameters.AddWithValue("$body", body);
        insert.Parameters.AddWithValue("$createdAt", createdAt);
        insert.Parameters.AddWithValue("$updatedAt", updatedAt);
        insert.Parameters.AddWithValue("$ticker", (object?)relatedTicker ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task InitializeAsync_CreatesNotesAndAttachmentsTables()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);

            await initializer.InitializeAsync();

            var tables = await GetTableNamesAsync(connectionManager);
            Assert.Contains("Notes", tables);
            Assert.Contains("Attachments", tables);
            Assert.Contains("NoteHashtags", tables);
            Assert.Contains("NotesFts", tables);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task InitializeAsync_SetsUserVersionToCurrentSchemaVersion()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);

            await initializer.InitializeAsync();

            var version = await GetUserVersionAsync(connectionManager);
            Assert.Equal(5, version);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task InitializeAsync_CalledTwice_IsIdempotentAndDoesNotThrow()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);

            await initializer.InitializeAsync();
            await initializer.InitializeAsync();

            var tables = await GetTableNamesAsync(connectionManager);
            Assert.Contains("Notes", tables);
            Assert.Contains("Attachments", tables);
            Assert.Contains("NoteHashtags", tables);
            Assert.Contains("NotesFts", tables);
            Assert.Equal(5, await GetUserVersionAsync(connectionManager));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task InitializeAsync_CreatesExpectedIndexes()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);

            await initializer.InitializeAsync();

            var indexNames = await GetIndexNamesAsync(connectionManager);

            Assert.Contains("IX_Notes_RelatedTicker", indexNames);
            Assert.Contains("IX_Notes_CreatedAt", indexNames);
            Assert.Contains("IX_Notes_QuotedNoteId", indexNames);
            Assert.Contains("IX_Notes_ParentNoteId_Partial", indexNames);
            Assert.DoesNotContain("IX_Notes_ParentNoteId", indexNames);
            Assert.Contains("IX_Notes_Active_Root_Keyset", indexNames);
            Assert.Contains("IX_Notes_Active_Flat_Keyset", indexNames);
            Assert.Contains("IX_Notes_CanonicalTicker_Active", indexNames);
            Assert.Contains("IX_Notes_UpdatedAtUtcTicks", indexNames);
            Assert.Contains("IX_NoteHashtags_NormalizedTag_NoteId", indexNames);

            Assert.Equal(new[] { "IsPinned", "CreatedAtUtcTicks", "Id" }, await GetIndexColumnsAsync(connectionManager, "IX_Notes_Active_Root_Keyset"));
            Assert.Equal(new[] { "IsPinned", "CreatedAtUtcTicks", "Id" }, await GetIndexColumnsAsync(connectionManager, "IX_Notes_Active_Flat_Keyset"));
            Assert.Equal(new[] { "CanonicalTicker", "IsPinned", "CreatedAtUtcTicks", "Id" }, await GetIndexColumnsAsync(connectionManager, "IX_Notes_CanonicalTicker_Active"));
            Assert.Equal(new[] { "ParentNoteId", "CreatedAtUtcTicks" }, await GetIndexColumnsAsync(connectionManager, "IX_Notes_ParentNoteId_Partial"));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task InitializeAsync_CreatesQuotedNoteIdAndParentNoteIdColumns()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);

            await initializer.InitializeAsync();

            var columns = await GetNotesColumnNamesAsync(connectionManager);
            Assert.Contains("QuotedNoteId", columns);
            Assert.Contains("ParentNoteId", columns);
            Assert.Contains("NormalizedBody", columns);
            Assert.Contains("CanonicalTicker", columns);
            Assert.Contains("CreatedAtUtcTicks", columns);
            Assert.Contains("UpdatedAtUtcTicks", columns);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task InitializeAsync_UpgradesFromVersion1_PreservesExistingRowsAndAddsThreadColumns()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir, pooling: false);

            // Simulate a pre-existing v1 database (schema without QuotedNoteId/ParentNoteId).
            var existingNoteId = Guid.NewGuid().ToString();
            using (var connection = await connectionManager.OpenConnectionAsync())
            {
                using (var createTable = connection.CreateCommand())
                {
                    createTable.CommandText = """
                        CREATE TABLE Notes (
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
                            IsDeleted INTEGER NOT NULL DEFAULT 0
                        );
                        CREATE TABLE Attachments (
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
                    await createTable.ExecuteNonQueryAsync();
                }

                using (var insert = connection.CreateCommand())
                {
                    insert.CommandText = """
                        INSERT INTO Notes (Id, Body, CreatedAt, UpdatedAt, RelatedTicker, HashtagsJson, AttachmentIdsJson, LinkUrlsJson, IsPinned, IsDeleted)
                        VALUES ($id, 'pre-migration note', '2026-08-12T10:00:00', '2026-08-12T10:00:00', '7203.T', '[]', '[]', '[]', 0, 0);
                        """;
                    insert.Parameters.AddWithValue("$id", existingNoteId);
                    await insert.ExecuteNonQueryAsync();
                }

                using (var setVersion = connection.CreateCommand())
                {
                    setVersion.CommandText = "PRAGMA user_version = 1;";
                    await setVersion.ExecuteNonQueryAsync();
                }
            }

            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await initializer.InitializeAsync();

            Assert.Equal(5, await GetUserVersionAsync(connectionManager));

            var columns = await GetNotesColumnNamesAsync(connectionManager);
            Assert.Contains("QuotedNoteId", columns);
            Assert.Contains("ParentNoteId", columns);
            Assert.Contains("CatalystDate", columns);
            Assert.Contains("NormalizedBody", columns);
            Assert.Contains("CanonicalTicker", columns);
            Assert.Contains("CreatedAtUtcTicks", columns);
            Assert.Contains("UpdatedAtUtcTicks", columns);

            using var verifyConnection = await connectionManager.OpenConnectionAsync();
            using var verifyCommand = verifyConnection.CreateCommand();
            verifyCommand.CommandText = "SELECT Body, QuotedNoteId, ParentNoteId, CanonicalTicker FROM Notes WHERE Id = $id;";
            verifyCommand.Parameters.AddWithValue("$id", existingNoteId);
            using var reader = await verifyCommand.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("pre-migration note", reader.GetString(0));
            Assert.True(await reader.IsDBNullAsync(1));
            Assert.True(await reader.IsDBNullAsync(2));
            Assert.Equal("7203-T", reader.GetString(3));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task InitializeAsync_UpgradesFromVersion4_CreatesBackupBackfillsDerivedColumnsAndMatchesFreshSchema()
    {
        var tempDir = CreateIsolatedTempDirectory();
        var freshDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir, pooling: false);
            var freshManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, freshDir, pooling: false);

            var noteId = Guid.NewGuid().ToString();
            const string body = "Check \uFF25\uFF36 demand #EV #\uFF25\uFF36 #TagOne";
            const string createdAt = "2026-08-12T10:00:00+09:00";
            const string updatedAt = "2026-08-12T11:30:00+09:00";

            await SeedVersion4DatabaseAsync(connectionManager, noteId, body, createdAt, updatedAt, "7203.t");

            var schemaState = new NoteSchemaState();
            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance, schemaState);
            await initializer.InitializeAsync();

            Assert.False(schemaState.IsDegradedReadOnly);
            Assert.Equal(5, await GetUserVersionAsync(connectionManager));

            string backupPath = Assert.Single(Directory.GetFiles(tempDir, "notes.db.v4.*.bak"));
            Assert.True(File.Exists(backupPath));
            Assert.True(new FileInfo(backupPath).Length > 0);

            using (var conn = await connectionManager.OpenConnectionAsync())
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT NormalizedBody, CanonicalTicker, CreatedAtUtcTicks, UpdatedAtUtcTicks FROM Notes WHERE Id = $id;";
                    cmd.Parameters.AddWithValue("$id", noteId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    Assert.True(await reader.ReadAsync());
                    Assert.Equal(NoteRowCodec.NormalizeBody(body), reader.GetString(0));
                    Assert.Equal("7203-T", reader.GetString(1));
                    Assert.Equal(NoteRowCodec.ToUtcTicks(NoteRowCodec.DeserializeDateTime(createdAt)), reader.GetInt64(2));
                    Assert.Equal(NoteRowCodec.ToUtcTicks(NoteRowCodec.DeserializeDateTime(updatedAt)), reader.GetInt64(3));
                }

                using (var tagCmd = conn.CreateCommand())
                {
                    tagCmd.CommandText = "SELECT NormalizedTag FROM NoteHashtags WHERE NoteId = $id ORDER BY NormalizedTag;";
                    tagCmd.Parameters.AddWithValue("$id", noteId);
                    using var tagReader = await tagCmd.ExecuteReaderAsync();
                    var tags = new List<string>();
                    while (await tagReader.ReadAsync())
                    {
                        tags.Add(tagReader.GetString(0));
                    }
                    Assert.Equal(new[] { "ev", "tagone" }, tags);
                }

                using (var ftsCmd = conn.CreateCommand())
                {
                    ftsCmd.CommandText = "SELECT COUNT(*) FROM NotesFts WHERE NotesFts MATCH '\"demand\"';";
                    var count = (long)(await ftsCmd.ExecuteScalarAsync())!;
                    Assert.Equal(1L, count);
                }

                // Verify FTS triggers stay synchronized on INSERT, UPDATE, and DELETE.
                var secondId = Guid.NewGuid().ToString();
                using (var insertCmd = conn.CreateCommand())
                {
                    insertCmd.CommandText = """
                        INSERT INTO Notes (Id, Body, CreatedAt, UpdatedAt, NormalizedBody)
                        VALUES ($id, 'AlphaSignal', '2026-08-12T12:00:00', '2026-08-12T12:00:00', 'alphasignal');
                        """;
                    insertCmd.Parameters.AddWithValue("$id", secondId);
                    await insertCmd.ExecuteNonQueryAsync();
                }

                using (var checkInsertFts = conn.CreateCommand())
                {
                    checkInsertFts.CommandText = "SELECT COUNT(*) FROM NotesFts WHERE NotesFts MATCH '\"alphasignal\"';";
                    Assert.Equal(1L, (long)(await checkInsertFts.ExecuteScalarAsync())!);
                }

                using (var updateCmd = conn.CreateCommand())
                {
                    updateCmd.CommandText = "UPDATE Notes SET NormalizedBody = 'betasignal' WHERE Id = $id;";
                    updateCmd.Parameters.AddWithValue("$id", secondId);
                    await updateCmd.ExecuteNonQueryAsync();
                }

                using (var checkUpdateFts = conn.CreateCommand())
                {
                    checkUpdateFts.CommandText = "SELECT COUNT(*) FROM NotesFts WHERE NotesFts MATCH '\"betasignal\"';";
                    Assert.Equal(1L, (long)(await checkUpdateFts.ExecuteScalarAsync())!);
                }

                using (var deleteCmd = conn.CreateCommand())
                {
                    deleteCmd.CommandText = "DELETE FROM Notes WHERE Id = $id;";
                    deleteCmd.Parameters.AddWithValue("$id", secondId);
                    await deleteCmd.ExecuteNonQueryAsync();
                }

                using (var checkDeleteFts = conn.CreateCommand())
                {
                    checkDeleteFts.CommandText = "SELECT COUNT(*) FROM NotesFts WHERE NotesFts MATCH '\"betasignal\"';";
                    Assert.Equal(0L, (long)(await checkDeleteFts.ExecuteScalarAsync())!);
                }
            }

            await new NoteSchemaInitializer(freshManager, NullLogger<NoteSchemaInitializer>.Instance).InitializeAsync();

            Assert.Equal(await GetTableNamesAsync(freshManager), await GetTableNamesAsync(connectionManager));
            Assert.Equal(
                (await GetNotesColumnNamesAsync(freshManager)).OrderBy(c => c, StringComparer.Ordinal),
                (await GetNotesColumnNamesAsync(connectionManager)).OrderBy(c => c, StringComparer.Ordinal));
            Assert.Equal(await GetIndexNamesAsync(freshManager), await GetIndexNamesAsync(connectionManager));
            Assert.Equal(await GetTriggerNamesAsync(freshManager), await GetTriggerNamesAsync(connectionManager));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
            try { Directory.Delete(freshDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task InitializeAsync_RollsBackWithoutRestoringBackupOnFailure_AndRejectsNewerSchema()
    {
        var tempDir = CreateIsolatedTempDirectory();
        var futureDir = CreateIsolatedTempDirectory();
        try
        {
            // Keep the production source pooling default; only snapshot handles must be unpooled.
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir, pooling: true);
            var noteId = Guid.NewGuid().ToString();
            await SeedVersion4DatabaseAsync(connectionManager, noteId, "corrupt row", "not-a-timestamp", "2026-08-12T10:00:00", "MSFT");

            var failedState = new NoteSchemaState();
            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance, failedState);

            var migrationFailure = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => initializer.InitializeAsync());
            Assert.Contains("category=InvalidData", migrationFailure.Message);
            Assert.Null(migrationFailure.InnerException);
            Assert.True(failedState.IsDegradedReadOnly);
            Assert.False(string.IsNullOrWhiteSpace(failedState.DegradedReason));
            Assert.Equal(4, await GetUserVersionAsync(connectionManager));
            Assert.Single(Directory.GetFiles(tempDir, "notes.db.v4.*.bak"));

            var futureManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, futureDir, pooling: false);
            using (var conn = await futureManager.OpenConnectionAsync())
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA user_version = 6;";
                await cmd.ExecuteNonQueryAsync();
            }

            var futureState = new NoteSchemaState();
            var futureInitializer = new NoteSchemaInitializer(futureManager, NullLogger<NoteSchemaInitializer>.Instance, futureState);
            var ex = await Assert.ThrowsAsync<NoteSchemaUnsupportedException>(() => futureInitializer.InitializeAsync());
            Assert.Equal(6, ex.DetectedVersion);
            Assert.Equal(5, ex.SupportedVersion);
            Assert.True(futureState.IsDegradedReadOnly);
            Assert.Equal(6, await GetUserVersionAsync(futureManager));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
            try { Directory.Delete(futureDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task InitializeAsync_WhenPostCommitAutoVacuumHitsBusy_LogsWarningAndKeepsVersion5_ThenRetriesOnNextStart()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir, pooling: false);
            var schemaState = new NoteSchemaState();
            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance, schemaState)
            {
                PostCommitVacuumOverride = (_, _) => throw new SqliteException("database is locked", 5),
            };

            await initializer.InitializeAsync();

            Assert.Equal(5, await GetUserVersionAsync(connectionManager));
            Assert.False(schemaState.IsDegradedReadOnly);
            Assert.NotEqual(2L, await GetAutoVacuumAsync(connectionManager));

            // Subsequent startup at user_version = 5 retries incremental auto_vacuum when auto_vacuum < 2.
            var retryInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance, schemaState);
            await retryInitializer.InitializeAsync();

            Assert.Equal(5, await GetUserVersionAsync(connectionManager));
            Assert.Equal(2L, await GetAutoVacuumAsync(connectionManager));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    private static async Task<List<string>> GetNotesColumnNamesAsync(NoteDatabaseConnectionManager manager)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(Notes);";
        using var reader = await command.ExecuteReaderAsync();

        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(1));
        }
        return names;
    }

    [Fact]
    public async Task InitializeAsync_NotesTableAcceptsInsertWithAllColumns()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            await initializer.InitializeAsync();

            using var connection = await connectionManager.OpenConnectionAsync();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Notes (Id, Body, CreatedAt, UpdatedAt, ChartAnchorDate, ChartTimeframe, RelatedTicker, HashtagsJson, AttachmentIdsJson, LinkUrlsJson, IsPinned, IsDeleted)
                VALUES ($id, 'test body', '2026-08-12T10:00:00', '2026-08-12T10:00:00', NULL, NULL, '7203.T', '[]', '[]', '[]', 0, 0);
                """;
            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());
            var rowsAffected = await command.ExecuteNonQueryAsync();

            Assert.Equal(1, rowsAffected);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task InitializeAsync_ConcurrentCalls_RunSafelyWithoutConflict()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            var initializer1 = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            var initializer2 = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
            var initializer3 = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);

            // Execute concurrent initializations
            var tasks = new[]
            {
                Task.Run(() => initializer1.InitializeAsync()),
                Task.Run(() => initializer2.InitializeAsync()),
                Task.Run(() => initializer3.InitializeAsync())
            };

            await Task.WhenAll(tasks);

            var version = await GetUserVersionAsync(connectionManager);
            Assert.Equal(5, version);

            var tables = await GetTableNamesAsync(connectionManager);
            Assert.Contains("Notes", tables);
            Assert.Contains("Attachments", tables);
            Assert.Contains("NoteHashtags", tables);
            Assert.Contains("NotesFts", tables);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }
}
