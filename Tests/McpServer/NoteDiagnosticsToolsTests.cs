using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// <c>sa_get_notes_status</c> and <c>sa_list_note_changes</c> (<c>--enable-notes-write</c> only) through the real composition.
/// </summary>
public sealed class NoteDiagnosticsToolsTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(5, "msft", "7203.T");
    private readonly List<McpServerRuntime> _runtimes = new();
    private int _requestId = 200;

    private string NotesDirectory => Path.Combine(_fixture.Root, "Notes");
    private string DatabasePath => Path.Combine(NotesDirectory, NoteDatabaseConnectionManager.DatabaseFileName);

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        SqliteConnection.ClearAllPools();
        _fixture.Dispose();
    }

    private static NoteDatabaseConnectionManager Connections(string directory)
        => new(NullLogger<NoteDatabaseConnectionManager>.Instance, directory, pooling: false);

    private Task CreateDatabaseAsync() => new NoteSchemaInitializer(Connections(NotesDirectory)).InitializeAsync();

    private async Task ExecuteSqlAsync(string sql)
    {
        using var connection = await Connections(NotesDirectory).OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<McpServerRuntime> StartAsync(
        bool enableNotesWrite = true,
        bool progressiveDiscovery = false,
        params (string Key, string Value)[] settings)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        foreach ((string key, string value) in settings)
        {
            values[key] = value;
        }

        McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(new StringWriter()),
            progressiveDiscovery: progressiveDiscovery,
            enableNotesWrite: enableNotesWrite,
            notesDirectory: NotesDirectory);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime;
    }

    private async Task<JsonDocument> CallAsync(McpServerRuntime runtime, string tool, object arguments)
        => (await McpTestSupport.CallAsync(runtime.Dispatcher, tool, JsonSerializer.Serialize(arguments), Interlocked.Increment(ref _requestId)))!;

    private async Task<JsonElement> SucceedAsync(McpServerRuntime runtime, string tool, object arguments)
    {
        using JsonDocument response = await CallAsync(runtime, tool, arguments);
        Assert.False(McpTestSupport.IsError(response), $"{tool}: {McpTestSupport.Structured(response)}");
        return McpTestSupport.Structured(response).Clone();
    }

    private async Task<JsonElement> FailAsync(McpServerRuntime runtime, string expectedCode, string tool, object arguments)
    {
        using JsonDocument response = await CallAsync(runtime, tool, arguments);
        Assert.True(McpTestSupport.IsError(response), $"{tool} succeeded: {McpTestSupport.Structured(response)}");
        JsonElement error = McpTestSupport.Structured(response);
        Assert.Equal(expectedCode, error.GetProperty("code").GetString());
        Assert.DoesNotContain(_fixture.Root, error.ToString(), StringComparison.OrdinalIgnoreCase);
        return error.Clone();
    }

    private static async Task<string[]> ListedToolNamesAsync(McpServerRuntime runtime)
    {
        string json = (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()!).ToArray();
    }

    [Fact]
    public async Task WithoutFlag_ToolsAreAbsentAndUnlisted_AndDefaultToolsListIsUnchanged()
    {
        McpServerRuntime runtime = await StartAsync(enableNotesWrite: false);
        string[] names = await ListedToolNamesAsync(runtime);

        Assert.DoesNotContain("sa_get_notes_status", names);
        Assert.DoesNotContain("sa_list_note_changes", names);
        Assert.DoesNotContain("sa_list_trashed_notes", names);

        foreach (string tool in new[] { "sa_get_notes_status", "sa_list_note_changes", "sa_list_trashed_notes" })
        {
            using JsonDocument response = await CallAsync(runtime, tool, new { });
            Assert.Equal(-32602, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }
    }

    [Fact]
    public async Task NDB07_ChronologicalReadinessIsAnAdditiveBooleanAndNameAloneIsNotReady()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();
        const string tool = "sa_get_notes_status";
        JsonElement ready = await SucceedAsync(runtime, tool, new { });
        Assert.True(ready.GetProperty("chronologicalIndexesReady").GetBoolean());
        Assert.Equal(new[]
        {
            "databaseExists", "schemaVersion", "requiredSchemaVersion", "schemaReady", "writeFlagEnabled",
            "allowModifyAppNotes", "activeNoteCount", "trashedNoteCount", "pendingExternalChangeCount",
            "latestJournalSeq", "remediation", "chronologicalIndexesReady",
        }, ready.EnumerateObject().Select(p => p.Name));

        await ExecuteSqlAsync("""
            DROP INDEX IX_Notes_Active_Newest_Keyset;
            CREATE INDEX IX_Notes_Active_Newest_Keyset
                ON Notes(CreatedAtUtcTicks ASC, Id DESC) WHERE IsDeleted = 0;
            """);
        JsonElement incompatible = await SucceedAsync(runtime, tool, new { });
        Assert.False(incompatible.GetProperty("chronologicalIndexesReady").GetBoolean());
        Assert.Equal(ready.EnumerateObject().Where(p => p.Name != "chronologicalIndexesReady").Select(p => p.ToString()),
            incompatible.EnumerateObject().Where(p => p.Name != "chronologicalIndexesReady").Select(p => p.ToString()));
        Assert.Equal(incompatible.GetRawText(), (await SucceedAsync(runtime, tool, new { })).GetRawText());
    }

    [Fact]
    public async Task GetNotesStatus_CoversMissingV3V5V6AndDamagedWithoutEmittingPaths()
    {
        McpServerRuntime runtimeDefault = await StartAsync();
        McpServerRuntime runtimeAllowed = await StartAsync(settings: (NoteWriteSettings.SectionName + ":AllowModifyAppNotes", "true"));

        // 1. Missing database
        JsonElement missing = await SucceedAsync(runtimeDefault, "sa_get_notes_status", new { });
        Assert.False(File.Exists(DatabasePath));
        Assert.False(missing.GetProperty("databaseExists").GetBoolean());
        Assert.Equal(0, missing.GetProperty("schemaVersion").GetInt64());
        Assert.Equal(5, missing.GetProperty("requiredSchemaVersion").GetInt64());
        Assert.False(missing.GetProperty("schemaReady").GetBoolean());
        Assert.False(missing.GetProperty("chronologicalIndexesReady").GetBoolean());
        Assert.True(missing.GetProperty("writeFlagEnabled").GetBoolean());
        Assert.False(missing.GetProperty("allowModifyAppNotes").GetBoolean());
        Assert.Equal(0, missing.GetProperty("activeNoteCount").GetInt64());
        Assert.Equal(0, missing.GetProperty("trashedNoteCount").GetInt64());
        Assert.Equal(0, missing.GetProperty("pendingExternalChangeCount").GetInt64());
        Assert.Equal(0, missing.GetProperty("latestJournalSeq").GetInt64());
        Assert.Equal("Start the current StockAnalyzer application once to create notes.db.", missing.GetProperty("remediation").GetString());
        Assert.DoesNotContain(_fixture.Root, missing.ToString(), StringComparison.OrdinalIgnoreCase);

        // 2. Version 5 (ready) with active, trashed, and pending rows
        await CreateDatabaseAsync();
        var repo = new NoteRepository(Connections(NotesDirectory));
        await repo.CreateAsync(new Note(Guid.NewGuid(), "app note", DateTime.Now, DateTime.Now));
        var created = await SucceedAsync(runtimeDefault, "sa_create_note", new { body = "mcp note" });
        await SucceedAsync(runtimeDefault, "sa_create_note", new { body = "to trash" });
        await repo.SoftDeleteAsync(Guid.Parse(created.GetProperty("noteId").GetString()!));

        JsonElement v5 = await SucceedAsync(runtimeAllowed, "sa_get_notes_status", new { });
        Assert.True(v5.GetProperty("databaseExists").GetBoolean());
        Assert.Equal(5, v5.GetProperty("schemaVersion").GetInt64());
        Assert.Equal(5, v5.GetProperty("requiredSchemaVersion").GetInt64());
        Assert.True(v5.GetProperty("schemaReady").GetBoolean());
        Assert.True(v5.GetProperty("chronologicalIndexesReady").GetBoolean());
        Assert.True(v5.GetProperty("writeFlagEnabled").GetBoolean());
        Assert.True(v5.GetProperty("allowModifyAppNotes").GetBoolean());
        Assert.Equal(2, v5.GetProperty("activeNoteCount").GetInt64());
        Assert.Equal(1, v5.GetProperty("trashedNoteCount").GetInt64());
        Assert.Equal(2, v5.GetProperty("pendingExternalChangeCount").GetInt64());
        Assert.Equal(2, v5.GetProperty("latestJournalSeq").GetInt64());
        Assert.Equal(JsonValueKind.Null, v5.GetProperty("remediation").ValueKind);
        Assert.DoesNotContain(_fixture.Root, v5.ToString(), StringComparison.OrdinalIgnoreCase);

        // 3. Version 6 (newer)
        await ExecuteSqlAsync("PRAGMA user_version = 6;");
        JsonElement v6 = await SucceedAsync(runtimeDefault, "sa_get_notes_status", new { });
        Assert.True(v6.GetProperty("databaseExists").GetBoolean());
        Assert.Equal(6, v6.GetProperty("schemaVersion").GetInt64());
        Assert.False(v6.GetProperty("schemaReady").GetBoolean());
        Assert.Equal(2, v6.GetProperty("activeNoteCount").GetInt64());
        Assert.Equal(2, v6.GetProperty("latestJournalSeq").GetInt64());
        Assert.Equal("Update StockAnalyzer.McpServer to match the newer notes.db.", v6.GetProperty("remediation").GetString());

        // 4. Version 3 (older, no journal table)
        await ExecuteSqlAsync("DROP TABLE NoteExternalChanges; PRAGMA user_version = 3;");
        JsonElement v3 = await SucceedAsync(runtimeDefault, "sa_get_notes_status", new { });
        Assert.True(v3.GetProperty("databaseExists").GetBoolean());
        Assert.Equal(3, v3.GetProperty("schemaVersion").GetInt64());
        Assert.False(v3.GetProperty("schemaReady").GetBoolean());
        Assert.Equal(2, v3.GetProperty("activeNoteCount").GetInt64());
        Assert.Equal(1, v3.GetProperty("trashedNoteCount").GetInt64());
        Assert.Equal(0, v3.GetProperty("pendingExternalChangeCount").GetInt64());
        Assert.Equal(0, v3.GetProperty("latestJournalSeq").GetInt64());
        Assert.Equal("Start the current StockAnalyzer application once to migrate notes.db.", v3.GetProperty("remediation").GetString());

        // 5. Damaged database -> DATA_UNAVAILABLE without path leak
        string damaged = Path.Combine(_fixture.Root, "Damaged");
        Directory.CreateDirectory(damaged);
        File.WriteAllText(Path.Combine(damaged, NoteDatabaseConnectionManager.DatabaseFileName), new string('x', 4096));
        McpServerRuntime broken = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(_fixture)).Build(),
            new LogSink(new StringWriter()),
            enableNotesWrite: true,
            notesDirectory: damaged);
        _runtimes.Add(broken);
        await broken.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        await FailAsync(broken, "DATA_UNAVAILABLE", "sa_get_notes_status", new { });
        await FailAsync(broken, "DATA_UNAVAILABLE", "sa_list_note_changes", new { });
    }

    [Fact]
    public async Task ExclusiveDatabaseLock_ReturnsServerBusyForBothDiagnosticTools()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();

        // In WAL mode, regular writes do not block readers; PRAGMA locking_mode = EXCLUSIVE blocks read-only probes.
        using (var holder = await Connections(NotesDirectory).OpenConnectionAsync())
        {
            using (var lockCmd = holder.CreateCommand())
            {
                lockCmd.CommandText = "PRAGMA locking_mode = EXCLUSIVE;";
                await lockCmd.ExecuteNonQueryAsync();
            }

            using var tx = holder.BeginTransaction(deferred: false);
            await FailAsync(runtime, "SERVER_BUSY", "sa_get_notes_status", new { });
            await FailAsync(runtime, "SERVER_BUSY", "sa_list_note_changes", new { });
            await FailAsync(runtime, "SERVER_BUSY", "sa_list_trashed_notes", new { });
        }
    }

    [Theory]
    [InlineData("ready", "ready")]
    [InlineData("ready", "missing")]
    [InlineData("ready", "incompatible")]
    [InlineData("missing", "ready")]
    [InlineData("missing", "missing")]
    [InlineData("missing", "incompatible")]
    [InlineData("incompatible", "ready")]
    [InlineData("incompatible", "missing")]
    [InlineData("incompatible", "incompatible")]
    public async Task IndexDiagnostics_ReportsEachDefinitionAndDoesNotWrite(string active, string ticker)
    {
        await CreateDatabaseAsync();
        await UseRollbackJournalAsync();
        await using (var setup = OpenFixture())
        {
            await setup.OpenAsync();
            await ApplyIndexFixtureAsync(setup, NoteChronologicalIndexContract.ActiveNewest, active);
            await ApplyIndexFixtureAsync(setup, NoteChronologicalIndexContract.TickerNewest, ticker);
        }

        byte[] database = await File.ReadAllBytesAsync(DatabasePath);
        string[] files = Directory.GetFiles(NotesDirectory).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        McpServerRuntime runtime = await StartAsync();
        const string tool = "sa_get_notes_status";
        JsonElement omitted = await SucceedAsync(runtime, tool, new { });
        JsonElement disabled = await SucceedAsync(runtime, tool, new { includeIndexDiagnostics = false });
        JsonElement enabled = await SucceedAsync(runtime, tool, new { includeIndexDiagnostics = true });
        Assert.Equal(omitted.GetRawText(), disabled.GetRawText());
        Assert.False(omitted.TryGetProperty("indexDiagnostics", out _));
        Assert.Equal(active == "ready" && ticker == "ready", omitted.GetProperty("chronologicalIndexesReady").GetBoolean());
        AssertIndexDiagnostics(enabled, active, ticker);
        Assert.Equal(omitted.EnumerateObject().Select(p => p.ToString()),
            enabled.EnumerateObject().Where(p => p.Name != "indexDiagnostics").Select(p => p.ToString()));
        Assert.Equal(database, await File.ReadAllBytesAsync(DatabasePath));
        Assert.Equal(files, Directory.GetFiles(NotesDirectory).OrderBy(name => name, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(null, "databaseMissing")]
    [InlineData(4, "unsupportedSchema")]
    [InlineData(6, "unsupportedSchema")]
    public async Task IndexDiagnostics_DoesNotInspectUnsupportedOrCreateMissing(int? version, string reason)
    {
        byte[]? bytes = null;
        if (version.HasValue)
        {
            if (version == 6)
            {
                await CreateDatabaseAsync();
                await UseRollbackJournalAsync();
            }
            else
            {
                Directory.CreateDirectory(NotesDirectory);
            }
            await using (var setup = OpenFixture())
            {
                await setup.OpenAsync();
                await using var command = setup.CreateCommand();
                command.CommandText = version == 4
                    ? "CREATE TABLE Notes(IsDeleted INTEGER); CREATE TABLE NoteExternalChanges(Seq INTEGER, IsApplied INTEGER); PRAGMA user_version = 4;"
                    : "PRAGMA user_version = 6;";
                await command.ExecuteNonQueryAsync();
            }
            bytes = await File.ReadAllBytesAsync(DatabasePath);
        }

        McpServerRuntime runtime = await StartAsync();
        JsonElement result = await SucceedAsync(runtime, "sa_get_notes_status", new { includeIndexDiagnostics = true });
        Assert.Equal(version ?? 0, result.GetProperty("schemaVersion").GetInt32());
        Assert.False(result.GetProperty("chronologicalIndexesReady").GetBoolean());
        AssertIndexDiagnostics(result, reason, reason);
        if (bytes is null)
            Assert.False(Directory.Exists(NotesDirectory));
        else
        {
            Assert.Equal(bytes, await File.ReadAllBytesAsync(DatabasePath));
            Assert.Equal(DatabasePath, Assert.Single(Directory.GetFiles(NotesDirectory)));
        }
    }

    [Fact]
    public async Task IndexDiagnostics_UsesExistingErrorAndCancellationPaths()
    {
        await CreateDatabaseAsync();
        await UseRollbackJournalAsync();
        McpServerRuntime runtime = await StartAsync();
        var source = new StockAnalyzer.Core.ReadOnly.SqliteNoteStatusSource(DatabasePath);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.GetStatusAsync(canceled.Token));
        var args = new { includeIndexDiagnostics = true };

        await using (var holder = OpenFixture())
        {
            await holder.OpenAsync();
            await using var command = holder.CreateCommand();
            command.CommandText = "BEGIN EXCLUSIVE;";
            await command.ExecuteNonQueryAsync();
            await FailAsync(runtime, "SERVER_BUSY", "sa_get_notes_status", args);
            command.CommandText = "ROLLBACK;";
            await command.ExecuteNonQueryAsync();
        }
        AssertIndexDiagnostics(await SucceedAsync(runtime, "sa_get_notes_status", args), "ready", "ready");

        await File.WriteAllTextAsync(DatabasePath, new string('x', 4096));
        await FailAsync(runtime, "DATA_UNAVAILABLE", "sa_get_notes_status", args);
    }

    [Fact]
    public async Task IndexDiagnostics_CancellationDuringIndexInspectionDisposesSnapshot()
    {
        await CreateDatabaseAsync();
        await UseRollbackJournalAsync();
        byte[] bytes = await File.ReadAllBytesAsync(DatabasePath);
        using var cancellation = new CancellationTokenSource();
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString()))
        {
            await connection.OpenAsync();
            bool inspected = false;
            SQLitePCL.raw.sqlite3_trace(connection.Handle!, (SQLitePCL.strdelegate_trace)((_, sql) =>
            {
                if (!sql.Contains("pragma_index_xinfo", StringComparison.Ordinal)) return;
                inspected = true;
                cancellation.Cancel();
            }), null);
            try
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    StockAnalyzer.Core.ReadOnly.SqliteNoteStatusSource.ReadChronologicalIndexDiagnosticsAsync(connection, cancellation.Token));
                Assert.True(inspected);
                // The same handle can immediately start another transaction because the cancelled one was disposed.
                await using var next = connection.BeginTransaction(deferred: true);
            }
            finally
            {
                SQLitePCL.raw.sqlite3_trace(connection.Handle!, (SQLitePCL.strdelegate_trace?)null!, null);
            }
        }
        Assert.Equal(bytes, await File.ReadAllBytesAsync(DatabasePath));
    }

    private SqliteConnection OpenFixture()
        => new(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString());

    private async Task UseRollbackJournalAsync()
    {
        // Match the supported read-only contract without counting the optional SQLite WAL sidecars as app writes.
        await using var connection = OpenFixture();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=DELETE;";
        Assert.Equal("delete", await command.ExecuteScalarAsync());
    }

    private static async Task ApplyIndexFixtureAsync(SqliteConnection connection, NoteChronologicalIndexContract.Definition index, string state)
    {
        if (state == "ready") return;
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP INDEX {index.Name};";
        await command.ExecuteNonQueryAsync();
        if (state == "incompatible")
        {
            // Same name and key columns, wrong BINARY sort direction. The definition matcher must look beyond the name.
            command.CommandText = index.CreateSql.Replace("CreatedAtUtcTicks DESC", "CreatedAtUtcTicks ASC", StringComparison.Ordinal);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static void AssertIndexDiagnostics(JsonElement result, string active, string ticker)
    {
        var indexes = result.GetProperty("indexDiagnostics");
        Assert.Equal(JsonValueKind.Array, indexes.ValueKind);
        Assert.Equal(new[] { NoteChronologicalIndexContract.ActiveNewest.Name, NoteChronologicalIndexContract.TickerNewest.Name },
            indexes.EnumerateArray().Select(index => index.GetProperty("name").GetString()));
        Assert.Equal(new[] { active, ticker }, indexes.EnumerateArray().Select(index => index.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task ListNoteChanges_PaginatesFiltersAndNeverExposesBodyOrRowBeforeJson()
    {
        McpServerRuntime runtime = await StartAsync();

        // Missing DB -> empty
        JsonElement missing = await SucceedAsync(runtime, "sa_list_note_changes", new { });
        Assert.Equal(0, missing.GetProperty("latestSeq").GetInt64());
        Assert.Equal(0, missing.GetProperty("returnedCount").GetInt32());
        Assert.False(missing.GetProperty("hasMore").GetBoolean());
        Assert.Empty(missing.GetProperty("changes").EnumerateArray());
        Assert.False(File.Exists(DatabasePath));

        await CreateDatabaseAsync();
        const string secretOne = "CONFIDENTIAL_BODY_TOKEN_ALPHA";
        const string secretTwo = "CONFIDENTIAL_BODY_TOKEN_BETA";
        var n1 = await SucceedAsync(runtime, "sa_create_note", new { body = secretOne, relatedTicker = "7203.t" });
        var n2 = await SucceedAsync(runtime, "sa_create_note", new { body = secretTwo, relatedTicker = "msft" });
        await SucceedAsync(runtime, "sa_update_note", new { noteId = n1.GetProperty("noteId").GetString()!, expectedRevision = n1.GetProperty("revision").GetString()!, body = "CONFIDENTIAL_UPDATED", relatedTicker = "msft" });
        await ExecuteSqlAsync("UPDATE NoteExternalChanges SET IsApplied = 1 WHERE Seq = 1;");

        // hasMore boundary: limit = 2 out of 3 -> hasMore true, then afterSeq = 2 -> hasMore false
        JsonElement page1 = await SucceedAsync(runtime, "sa_list_note_changes", new { afterSeq = 0, limit = 2 });
        Assert.Equal(3, page1.GetProperty("latestSeq").GetInt64());
        Assert.Equal(2, page1.GetProperty("returnedCount").GetInt32());
        Assert.True(page1.GetProperty("hasMore").GetBoolean());

        JsonElement page2 = await SucceedAsync(runtime, "sa_list_note_changes", new { afterSeq = 2, limit = 2 });
        Assert.Equal(3, page2.GetProperty("latestSeq").GetInt64());
        Assert.Equal(1, page2.GetProperty("returnedCount").GetInt32());
        Assert.False(page2.GetProperty("hasMore").GetBoolean());
        JsonElement row3 = page2.GetProperty("changes")[0];
        Assert.Equal(3, row3.GetProperty("seq").GetInt64());
        Assert.Equal("update", row3.GetProperty("operation").GetString());
        Assert.Equal("7203-T", row3.GetProperty("tickerBefore").GetString());
        Assert.Equal("MSFT", row3.GetProperty("tickerAfter").GetString());
        Assert.False(row3.GetProperty("isApplied").GetBoolean());
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$", row3.GetProperty("changedAt").GetString()!);

        // Never expose note body, RowBeforeJson, or filesystem paths
        string combinedText = page1.ToString() + page2.ToString();
        Assert.DoesNotContain(secretOne, combinedText, StringComparison.Ordinal);
        Assert.DoesNotContain(secretTwo, combinedText, StringComparison.Ordinal);
        Assert.DoesNotContain("CONFIDENTIAL_UPDATED", combinedText, StringComparison.Ordinal);
        Assert.DoesNotContain("rowBeforeJson", combinedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_fixture.Root, combinedText, StringComparison.OrdinalIgnoreCase);

        // onlyPending & ticker filters
        JsonElement pending = await SucceedAsync(runtime, "sa_list_note_changes", new { onlyPending = true });
        Assert.Equal(new[] { 2L, 3L }, pending.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("seq").GetInt64()).ToArray());

        JsonElement toyota = await SucceedAsync(runtime, "sa_list_note_changes", new { ticker = "7203.t" });
        Assert.Equal(new[] { 1L, 3L }, toyota.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("seq").GetInt64()).ToArray());

        // Bad arguments
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_list_note_changes", new { afterSeq = -1 });
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_list_note_changes", new { limit = 0 });
        await FailAsync(runtime, "LIMIT_EXCEEDED", "sa_list_note_changes", new { limit = 101 });
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_list_note_changes", new { ticker = "../bad" });

        // v3 DB -> DATA_UNAVAILABLE with start-app remediation hint (and zero path leak)
        await ExecuteSqlAsync("DROP TABLE NoteExternalChanges; PRAGMA user_version = 3;");
        JsonElement v3Error = await FailAsync(runtime, "DATA_UNAVAILABLE", "sa_list_note_changes", new { });
        Assert.Contains("Start the current StockAnalyzer application once", v3Error.GetProperty("hint").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListTrashedNotes_PaginatesNormalizesTickerHandlesMissingV3AndNeverExposesBody()
    {
        McpServerRuntime runtime = await StartAsync();

        // Missing DB -> empty without creating notes.db
        JsonElement missing = await SucceedAsync(runtime, "sa_list_trashed_notes", new { });
        Assert.Equal(0, missing.GetProperty("totalMatched").GetInt64());
        Assert.Equal(0, missing.GetProperty("returnedCount").GetInt32());
        Assert.False(missing.GetProperty("hasMore").GetBoolean());
        Assert.False(missing.TryGetProperty("offset", out _));
        Assert.Empty(missing.GetProperty("trashedNotes").EnumerateArray());
        Assert.False(File.Exists(DatabasePath));

        await CreateDatabaseAsync();
        const string secretActive = "CONFIDENTIAL_ACTIVE_BODY";
        const string secretTrash1 = "CONFIDENTIAL_TRASH_BODY_ONE";
        const string secretTrash2 = "CONFIDENTIAL_TRASH_BODY_TWO";

        var repo = new NoteRepository(Connections(NotesDirectory));
        var baseTime = new DateTime(2026, 12, 7, 11, 0, 0, DateTimeKind.Local);
        await repo.CreateAsync(new Note(Guid.NewGuid(), secretActive, baseTime, baseTime) { RelatedTicker = "7203-T" });
        var t1 = new Note(Guid.NewGuid(), secretTrash1, baseTime.AddMinutes(1), baseTime.AddMinutes(1)) { RelatedTicker = "7203.t", CatalystDate = new DateTime(2026, 12, 18) };
        var t2 = new Note(Guid.NewGuid(), secretTrash2, baseTime.AddMinutes(2), baseTime.AddMinutes(2)) { RelatedTicker = "msft" };
        await repo.CreateAsync(t1);
        await repo.CreateAsync(t2);
        await repo.SoftDeleteAsync(t1.Id);
        await repo.SoftDeleteAsync(t2.Id);

        JsonElement page1 = await SucceedAsync(runtime, "sa_list_trashed_notes", new { offset = 0, limit = 1 });
        Assert.Equal(2, page1.GetProperty("totalMatched").GetInt64());
        Assert.Equal(1, page1.GetProperty("returnedCount").GetInt32());
        Assert.True(page1.GetProperty("hasMore").GetBoolean());
        Assert.False(page1.TryGetProperty("offset", out _));

        JsonElement page2 = await SucceedAsync(runtime, "sa_list_trashed_notes", new { offset = 1, limit = 1 });
        Assert.Equal(2, page2.GetProperty("totalMatched").GetInt64());
        Assert.Equal(1, page2.GetProperty("returnedCount").GetInt32());
        Assert.Equal(1, page2.GetProperty("offset").GetInt32());
        Assert.False(page2.GetProperty("hasMore").GetBoolean());

        JsonElement emptyPage = await SucceedAsync(runtime, "sa_list_trashed_notes", new { offset = 2, limit = 10 });
        Assert.Equal(2, emptyPage.GetProperty("totalMatched").GetInt64());
        Assert.Equal(0, emptyPage.GetProperty("returnedCount").GetInt32());
        Assert.Equal(2, emptyPage.GetProperty("offset").GetInt32());
        Assert.False(emptyPage.GetProperty("hasMore").GetBoolean());
        Assert.Empty(emptyPage.GetProperty("trashedNotes").EnumerateArray());

        JsonElement toyota = await SucceedAsync(runtime, "sa_list_trashed_notes", new { ticker = "7203-T" });
        Assert.Equal(1, toyota.GetProperty("totalMatched").GetInt64());
        JsonElement toyotaRow = toyota.GetProperty("trashedNotes")[0];
        Assert.Equal(t1.Id.ToString(), toyotaRow.GetProperty("noteId").GetString());
        Assert.Equal("2026-12-18", toyotaRow.GetProperty("catalystDate").GetString());
        Assert.False(toyotaRow.TryGetProperty("body", out _));

        string combined = page1.ToString() + page2.ToString() + toyota.ToString();
        Assert.DoesNotContain(secretActive, combined, StringComparison.Ordinal);
        Assert.DoesNotContain(secretTrash1, combined, StringComparison.Ordinal);
        Assert.DoesNotContain(secretTrash2, combined, StringComparison.Ordinal);
        Assert.DoesNotContain(_fixture.Root, combined, StringComparison.OrdinalIgnoreCase);

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_list_trashed_notes", new { offset = -1 });
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_list_trashed_notes", new { limit = 0 });
        await FailAsync(runtime, "LIMIT_EXCEEDED", "sa_list_trashed_notes", new { limit = 101 });
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_list_trashed_notes", new { ticker = "../bad" });

        // v3 DB -> DATA_UNAVAILABLE with start-app remediation hint (and zero path leak)
        await ExecuteSqlAsync("DROP TABLE NoteExternalChanges; PRAGMA user_version = 3;");
        JsonElement v3TrashError = await FailAsync(runtime, "DATA_UNAVAILABLE", "sa_list_trashed_notes", new { });
        Assert.Contains("Start the current StockAnalyzer application once", v3TrashError.GetProperty("hint").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProgressiveDiscovery_RoutesDiagnosticToolsThroughReadOnlyProxy()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync(progressiveDiscovery: true);

        JsonElement status = await SucceedAsync(runtime, "sa_invoke_tool", new { toolName = "sa_get_notes_status", arguments = new { } });
        JsonElement changes = await SucceedAsync(runtime, "sa_invoke_tool", new { toolName = "sa_list_note_changes", arguments = new { } });
        JsonElement trashed = await SucceedAsync(runtime, "sa_invoke_tool", new { toolName = "sa_list_trashed_notes", arguments = new { } });

        Assert.True(status.GetProperty("schemaReady").GetBoolean());
        Assert.Equal(0, changes.GetProperty("returnedCount").GetInt32());
        Assert.Equal(0, trashed.GetProperty("returnedCount").GetInt32());
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_invoke_action", new { toolName = "sa_get_notes_status", arguments = new { } });
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_invoke_action", new { toolName = "sa_list_note_changes", arguments = new { } });
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_invoke_action", new { toolName = "sa_list_trashed_notes", arguments = new { } });
    }
}
