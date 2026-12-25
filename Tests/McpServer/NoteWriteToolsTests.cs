using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// The note tools of <c>--enable-notes-write</c> through the real composition, on a notes database that the application's own classes created
/// below a throw-away data tree.
/// </summary>
public sealed class NoteWriteToolsTests : IDisposable
{
    private static readonly string[] NoteTools = { "sa_create_note", "sa_delete_note", "sa_get_note", "sa_get_notes_status", "sa_list_note_changes", "sa_list_trashed_notes", "sa_update_note", "sa_upsert_notes_bulk" };

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(5, "msft", "7203.T");
    private readonly List<McpServerRuntime> _runtimes = new();
    private int _requestId = 100;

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

    private NoteRepository Repository => new(Connections(NotesDirectory));

    private async Task CreateDatabaseAsync() => await new NoteSchemaInitializer(Connections(NotesDirectory)).InitializeAsync();

    private async Task ExecuteSqlAsync(string sql, string? directory = null)
    {
        using var connection = await Connections(directory ?? NotesDirectory).OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        using var connection = await Connections(NotesDirectory).OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private async Task<McpServerRuntime> StartAsync(bool enableNotesWrite = true, bool enableDiscussion = false, bool progressiveDiscovery = false,
        IReadOnlyList<string>? toolsets = null, string? notesDirectory = null, params (string Key, string Value)[] settings)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        foreach ((string key, string value) in settings)
        {
            values[key] = value;
        }

        McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(new StringWriter()),
            enableDiscussion: enableDiscussion,
            toolsets: toolsets,
            progressiveDiscovery: progressiveDiscovery,
            enableNotesWrite: enableNotesWrite,
            notesDirectory: notesDirectory ?? NotesDirectory);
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
        Assert.True(error.GetProperty("code").GetString() == expectedCode, $"{tool}: {error}");
        Assert.DoesNotContain(_fixture.Root, error.ToString(), StringComparison.OrdinalIgnoreCase);
        return error.Clone();
    }

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    private static async Task<JsonElement> ListToolsAsync(McpServerRuntime runtime)
    {
        string json = (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("result").GetProperty("tools").Clone();
    }

    private static string[] Names(JsonElement tools) => tools.EnumerateArray().Select(tool => Text(tool, "name")).ToArray();

    /// <summary>The data tree without the three files the writer is allowed to change.</summary>
    private IReadOnlyList<string> SnapshotWithoutNotesDatabase()
        => _fixture.Snapshot().Where(entry => !entry.Contains("notes.db", StringComparison.Ordinal)).ToList();

    // ---- M-1: without the flag nothing changes ---------------------------------------------------------------------------------------

    [Fact]
    public async Task WithoutTheFlag_TheToolsDoNotExist_NothingIsWritten_AndTheSettingIsNotRead()
    {
        await CreateDatabaseAsync();
        var before = _fixture.Snapshot();
        McpServerRuntime runtime = await StartAsync(enableNotesWrite: false,
            settings: (NoteWriteSettings.SectionName + ":AllowModifyAppNotes", "not a boolean"));

        Assert.Empty(Names(await ListToolsAsync(runtime)).Intersect(NoteTools));
        foreach (string tool in NoteTools)
        {
            using JsonDocument response = await CallAsync(runtime, tool, new { noteId = Guid.NewGuid(), body = "x" });
            Assert.Equal(-32602, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        Assert.Null(runtime.Services.GetService<INoteExternalWriteService>());
        Assert.Equal(before, _fixture.Snapshot());
    }

    // ---- M-2 and M-8: a whole life of a note ------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateReadUpdateDelete_ChangeOnlyTheNotesDatabase_AndTheRevisionPassesUnchanged()
    {
        await CreateDatabaseAsync();
        var before = SnapshotWithoutNotesDatabase();
        McpServerRuntime runtime = await StartAsync();
        var noteId = Guid.NewGuid();
        var create = new { noteId, body = "決算メモ #Earnings https://example.com/a", relatedTicker = "7203.t", catalystDate = "2026-12-18", chartTimeFrame = "D1" };

        JsonElement created = await SucceedAsync(runtime, "sa_create_note", create);
        Assert.Equal("created", Text(created, "status"));
        Assert.Equal(noteId.ToString(), Text(created, "noteId"));
        Assert.Equal(1, created.GetProperty("hashtagCount").GetInt32());
        Assert.Equal(1, created.GetProperty("linkUrlCount").GetInt32());
        Assert.False(created.TryGetProperty("body", out _));
        Assert.Equal("alreadyExists", Text(await SucceedAsync(runtime, "sa_create_note", create), "status"));
        await FailAsync(runtime, "CONFLICT", "sa_create_note", new { noteId, body = "something else" });

        JsonElement read = await SucceedAsync(runtime, "sa_get_note", new { noteId });
        Assert.True(read.GetProperty("createdByMcp").GetBoolean());
        Assert.Equal(Text(created, "revision"), Text(read, "revision"));
        Assert.Equal("7203-T", Text(read.GetProperty("note"), "relatedTicker"));
        Assert.Equal("test", await ScalarAsync("SELECT ClientName FROM NoteExternalChanges ORDER BY Seq LIMIT 1;"));

        var update = new { noteId, expectedRevision = Text(read, "revision"), body = "修正 #new", clearFields = new[] { "catalystDate", "catalystDate" } };
        JsonElement updated = await SucceedAsync(runtime, "sa_update_note", update);
        Assert.Equal("updated", Text(updated, "status"));
        Assert.Equal("unchanged", Text(await SucceedAsync(runtime, "sa_update_note", update), "status"));
        await FailAsync(runtime, "CONFLICT", "sa_update_note", new { noteId, expectedRevision = Text(read, "revision"), body = "stale" });
        JsonElement afterUpdate = await SucceedAsync(runtime, "sa_get_note", new { noteId });
        Assert.False(afterUpdate.GetProperty("note").TryGetProperty("catalystDate", out _));
        Assert.Equal("7203-T", Text(afterUpdate.GetProperty("note"), "relatedTicker"));

        var delete = new { noteId, expectedRevision = Text(updated, "revision") };
        Assert.Equal("deleted", Text(await SucceedAsync(runtime, "sa_delete_note", delete), "status"));
        Assert.Equal("alreadyDeleted", Text(await SucceedAsync(runtime, "sa_delete_note", delete), "status"));
        await FailAsync(runtime, "NOTE_NOT_FOUND", "sa_get_note", new { noteId });
        JsonElement trashed = await FailAsync(runtime, "CONFLICT", "sa_update_note", new { noteId, expectedRevision = Text(updated, "revision"), body = "x" });
        Assert.Contains("trash", trashed.ToString(), StringComparison.Ordinal);
        Assert.True((await Repository.GetByIdAsync(noteId))!.IsDeleted); // in the trash, not removed

        Assert.Equal(before, SnapshotWithoutNotesDatabase());
    }

    // ---- M-3: refusals ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task BadArguments_AreRefused_AndWriteNothing()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();
        var id = Guid.NewGuid();
        string revision = "r";

        foreach (object arguments in new object[]
        {
            new { body = "" },
            new { body = "  \n " },
            new { body = "a\u0000b" },
            new { body = "x [[note-image:3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b]]" },
            new { body = "x", noteId = "not-a-uuid" },
            new { body = "x", noteId = Guid.Empty },
            new { body = "x", relatedTicker = "" },
            new { body = "x", relatedTicker = "../x" },
            new { body = "x", catalystDate = "2026/12/18" },
            new { body = "x", chartAnchorDate = "" },
            new { body = "x", chartTimeFrame = "" },
            new { body = "x", hashtags = new[] { "a" } },
            new { },
        })
        {
            await FailAsync(runtime, "INVALID_ARGUMENT", "sa_create_note", arguments);
        }

        // A lone surrogate cannot be produced by the serializer, so the escape is written by hand.
        using (JsonDocument surrogate = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_create_note", "{\"body\":\"a\\ud800b\"}", 7))!)
        {
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(surrogate));
        }

        await FailAsync(runtime, "SYMBOL_NOT_FOUND", "sa_create_note", new { body = "x", relatedTicker = "NOSUCH" });

        foreach (object arguments in new object[]
        {
            new { noteId = id, expectedRevision = revision },
            new { noteId = id, expectedRevision = revision, clearFields = Array.Empty<string>() },
            new { noteId = id, expectedRevision = "", body = "x" },
            new { noteId = id, body = "x" },
            new { noteId = id, expectedRevision = revision, clearFields = new[] { "body" } },
            new { noteId = id, expectedRevision = revision, catalystDate = "2026-12-18", clearFields = new[] { "catalystDate" } },
        })
        {
            await FailAsync(runtime, "INVALID_ARGUMENT", "sa_update_note", arguments);
        }

        await FailAsync(runtime, "NOTE_NOT_FOUND", "sa_update_note", new { noteId = id, expectedRevision = revision, body = "x" });
        await FailAsync(runtime, "NOTE_NOT_FOUND", "sa_delete_note", new { noteId = id, expectedRevision = revision });
        await FailAsync(runtime, "NOTE_NOT_FOUND", "sa_get_note", new { noteId = id });
        Assert.Equal(0L, await ScalarAsync("SELECT (SELECT COUNT(*) FROM Notes) + (SELECT COUNT(*) FROM NoteExternalChanges);"));
    }

    /// <summary>Raw JSON that no argument of a note tool except the note text may accept, written as a client would send it.</summary>
    private static IEnumerable<string> HostileValues()
    {
        yield return new string('[', 500) + new string(']', 500);
        yield return string.Concat(Enumerable.Repeat("{\"a\":", 500)) + "1" + new string('}', 500);
        yield return "[[[[[[[[1]]]]]]]]";
        yield return "{\"a\":{\"b\":\"c\"}}";
        yield return "[\"../x\"]";
        yield return "true";
        yield return "-1";
        yield return "1e400";
        yield return "99999999999999999999";
        foreach (string text in new[] { "../x", "..\\x", "C:\\Windows\\win.ini", "\\\\server\\share\\x", "/etc/passwd", "x\u0000", new string('A', 5000) })
        {
            yield return JsonSerializer.Serialize(text);
        }
    }

    // M-3: every argument the tools declare is tried with every hostile value, beside otherwise valid arguments.
    [Fact]
    public async Task AHostileValueInAnyArgument_IsRefused_AndChangesNothing()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();
        var id = Guid.NewGuid();
        string revision = Text(await SucceedAsync(runtime, "sa_create_note", new { noteId = id, body = "x" }), "revision");
        var before = SnapshotWithoutNotesDatabase();

        string noteId = JsonSerializer.Serialize(id), expected = JsonSerializer.Serialize(revision);
        var valid = new Dictionary<string, (string Name, string Value)[]>
        {
            ["sa_get_note"] = new[] { ("noteId", noteId) },
            ["sa_get_notes_status"] = Array.Empty<(string Name, string Value)>(),
            ["sa_list_note_changes"] = Array.Empty<(string Name, string Value)>(),
            ["sa_list_trashed_notes"] = Array.Empty<(string Name, string Value)>(),
            ["sa_create_note"] = new[] { ("body", "\"hostile\"") },
            ["sa_update_note"] = new[] { ("noteId", noteId), ("expectedRevision", expected), ("body", "\"y\"") },
            ["sa_delete_note"] = new[] { ("noteId", noteId), ("expectedRevision", expected) },
            ["sa_upsert_notes_bulk"] = new[] { ("items", $"[{{\"noteId\":{noteId},\"body\":\"bulk\"}}]") },
        };
        var failures = new List<string>();
        int calls = 0;
        foreach (JsonElement tool in (await ListToolsAsync(runtime)).EnumerateArray().Where(tool => NoteTools.Contains(Text(tool, "name"))))
        {
            string name = Text(tool, "name");
            // Taken from the schema, so a new argument is covered without a change here.
            string[] declared = tool.GetProperty("inputSchema").GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            foreach (string argument in declared.Append("path"))
            {
                foreach (string value in HostileValues())
                {
                    // Any text is a legal note text (its own test below); U+0000 is not. Boolean true is valid for boolean flags.
                    if ((argument == "body" && value.StartsWith('"') && !value.Contains("\\u0000", StringComparison.Ordinal))
                        || ((argument is "onlyPending" or "dryRun" or "allowOverwriteWithoutRevision" or "includeIndexDiagnostics") && value == "true"))
                    {
                        continue;
                    }

                    var arguments = valid[name].ToDictionary(pair => pair.Name, pair => pair.Value);
                    arguments[argument] = value;
                    string json = "{" + string.Join(",", arguments.Select(pair => $"\"{pair.Key}\":{pair.Value}")) + "}";
                    string response = (await runtime.Dispatcher.DispatchAsync(McpTestSupport.CallMessage(++calls, name, json), CancellationToken.None))!;

                    using JsonDocument document = JsonDocument.Parse(response);
                    bool refused = document.RootElement.TryGetProperty("error", out _)
                        || (McpTestSupport.IsError(document) && McpTestSupport.ErrorCodeOf(document) != "INTERNAL_ERROR");
                    if (!refused || response.Contains(_fixture.Root, StringComparison.OrdinalIgnoreCase))
                    {
                        failures.Add($"{name}.{argument} = {value[..Math.Min(value.Length, 40)]}: {response[..Math.Min(response.Length, 200)]}");
                    }
                }
            }
        }

        Assert.True(calls > 0);
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.Equal(revision, Text(await SucceedAsync(runtime, "sa_get_note", new { noteId = id }), "revision"));
        Assert.Equal(2L, await ScalarAsync("SELECT (SELECT COUNT(*) FROM Notes) + (SELECT COUNT(*) FROM NoteExternalChanges);"));
        Assert.Equal(before, SnapshotWithoutNotesDatabase());
    }

    [Fact]
    public async Task PathLikeNoteText_IsStoredAsText_AndTouchesNoOtherFile()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();
        var before = SnapshotWithoutNotesDatabase();

        foreach (string text in new[] { "../x", "..\\..\\x", "C:\\Windows\\win.ini", "\\\\server\\share\\x", "/etc/passwd", new string('A', 65_000) })
        {
            var id = Guid.NewGuid();
            string revision = Text(await SucceedAsync(runtime, "sa_create_note", new { noteId = id, body = text }), "revision");
            Assert.Equal(text, (await Repository.GetByIdAsync(id))!.Body);
            await SucceedAsync(runtime, "sa_update_note", new { noteId = id, expectedRevision = revision, body = text + " #more" });
            Assert.Equal(text + " #more", (await Repository.GetByIdAsync(id))!.Body);
        }

        Assert.Equal(before, SnapshotWithoutNotesDatabase());
    }

    [Fact]
    public async Task T12_BodyUtf8ByteLimit_Allows65536AndRejects65537()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();
        string maxBody = new('A', NoteRepository.BodyHardLimitUtf8Bytes);
        string overBody = new('A', NoteRepository.BodyHardLimitUtf8Bytes + 1);
        string multiByteMaxBody = new string('\u3042', 21_845) + "A"; // 21845 * 3 + 1 = 65536 UTF-8 bytes
        string multiByteOverBody = new string('\u3042', 21_845) + "AA"; // 21845 * 3 + 2 = 65537 UTF-8 bytes

        var id = Guid.NewGuid();
        JsonElement created = await SucceedAsync(runtime, "sa_create_note", new { noteId = id, body = maxBody });
        string rev = Text(created, "revision");
        JsonElement updatedAscii = await SucceedAsync(runtime, "sa_update_note", new { noteId = id, expectedRevision = rev, body = maxBody });
        rev = Text(updatedAscii, "revision");

        var multiByteId = Guid.NewGuid();
        JsonElement createdMultiByte = await SucceedAsync(runtime, "sa_create_note", new { noteId = multiByteId, body = multiByteMaxBody });
        string multiByteRev = Text(createdMultiByte, "revision");
        await SucceedAsync(runtime, "sa_update_note", new { noteId = multiByteId, expectedRevision = multiByteRev, body = multiByteMaxBody });

        JsonElement createTooBig = await FailAsync(runtime, "INVALID_ARGUMENT", "sa_create_note", new { noteId = Guid.NewGuid(), body = overBody });
        Assert.Equal("body", Text(createTooBig, "param"));

        JsonElement createMultiByteTooBig = await FailAsync(runtime, "INVALID_ARGUMENT", "sa_create_note", new { noteId = Guid.NewGuid(), body = multiByteOverBody });
        Assert.Equal("body", Text(createMultiByteTooBig, "param"));

        JsonElement updateTooBig = await FailAsync(runtime, "INVALID_ARGUMENT", "sa_update_note", new { noteId = id, expectedRevision = rev, body = overBody });
        Assert.Equal("body", Text(updateTooBig, "param"));

        Assert.Equal(2L, await ScalarAsync("SELECT COUNT(*) FROM Notes;"));
    }

    [Fact]
    public async Task AJsonNullForAnOptionalArgument_MeansOmitted()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();

        JsonElement created = await SucceedAsync(runtime, "sa_create_note",
            new { body = "x", noteId = (string?)null, relatedTicker = (string?)null, catalystDate = (string?)null });

        Assert.Equal("created", Text(created, "status"));
    }

    [Fact]
    public async Task AnApplicationNote_NeedsTheOwnersSetting_AndItsImageTokensAreKept()
    {
        await CreateDatabaseAsync();
        var attachmentId = Guid.NewGuid();
        string token = NoteImageTokenExtractor.Build(attachmentId);
        var note = new Note(Guid.NewGuid(), $"typed in the app {token}", DateTime.Now, DateTime.Now);
        await Repository.CreateAsync(note);
        McpServerRuntime refusing = await StartAsync();
        JsonElement read = await SucceedAsync(refusing, "sa_get_note", new { noteId = note.Id });
        Assert.False(read.GetProperty("createdByMcp").GetBoolean());
        string revision = Text(read, "revision");

        JsonElement forbidden = await FailAsync(refusing, "FORBIDDEN_OPERATION", "sa_update_note", new { noteId = note.Id, expectedRevision = revision, body = $"y {token}" });
        Assert.Contains(NoteWriteSettings.SectionName, forbidden.ToString(), StringComparison.Ordinal);
        await FailAsync(refusing, "FORBIDDEN_OPERATION", "sa_delete_note", new { noteId = note.Id, expectedRevision = revision });

        McpServerRuntime allowing = await StartAsync(settings: (NoteWriteSettings.SectionName + ":AllowModifyAppNotes", "true"));
        await FailAsync(allowing, "INVALID_ARGUMENT", "sa_update_note", new { noteId = note.Id, expectedRevision = revision, body = "the image is gone" });

        // A pin in the application counts as a change: the old revision no longer matches.
        await Repository.SetPinnedAsync(note.Id, true);
        await FailAsync(allowing, "CONFLICT", "sa_update_note", new { noteId = note.Id, expectedRevision = revision, body = $"y {token}" });
        string current = Text(await SucceedAsync(allowing, "sa_get_note", new { noteId = note.Id }), "revision");
        Assert.Equal("updated", Text(await SucceedAsync(allowing, "sa_update_note", new { noteId = note.Id, expectedRevision = current, body = $"y {token}" }), "status"));
        Assert.True((await Repository.GetByIdAsync(note.Id))!.IsPinned);
    }

    [Fact]
    public async Task ACreateConflict_SaysTheIdCannotBeUsedAgain_WhileOtherConflictsAskToReadTheRevision()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();
        var id = Guid.NewGuid();
        JsonElement created = await SucceedAsync(runtime, "sa_create_note", new { noteId = id, body = "x" });

        JsonElement stale = await FailAsync(runtime, "CONFLICT", "sa_update_note", new { noteId = id, expectedRevision = "stale", body = "y" });
        Assert.Contains("retry with its revision", Text(stale, "hint"), StringComparison.Ordinal);

        await SucceedAsync(runtime, "sa_delete_note", new { noteId = id, expectedRevision = Text(created, "revision") });
        JsonElement trashed = await FailAsync(runtime, "CONFLICT", "sa_create_note", new { noteId = id, body = "x" });
        await Repository.PermanentlyDeleteAsync(id);
        JsonElement purged = await FailAsync(runtime, "CONFLICT", "sa_create_note", new { noteId = id, body = "x" });

        foreach (JsonElement error in new[] { trashed, purged })
        {
            Assert.Equal("This noteId has already been used.", Text(error, "message"));
            Assert.Contains("cannot be reused", Text(error, "hint"), StringComparison.Ordinal);
            Assert.Contains("new UUID", Text(error, "hint"), StringComparison.Ordinal);
            Assert.DoesNotContain("revision", Text(error, "hint"), StringComparison.Ordinal);
            // A note in the trash still exists but is not read, so the hint must not let the caller recreate it.
            Assert.Contains("moved to the trash", Text(error, "hint"), StringComparison.Ordinal);
            Assert.Contains("do not bring back a deleted note under a new one", Text(error, "hint"), StringComparison.Ordinal);
        }

        Assert.Equal(0L, await ScalarAsync("SELECT COUNT(*) FROM Notes;"));
    }

    [Fact]
    public async Task ASettingThatIsNotABoolean_IsReportedAsAConfigurationError()
    {
        await CreateDatabaseAsync();

        Exception error = await Assert.ThrowsAnyAsync<Exception>(
            () => StartAsync(settings: (NoteWriteSettings.SectionName + ":AllowModifyAppNotes", "not a boolean")));

        Assert.Equal("NotesWriteSettingsException", error.GetType().Name);
        Assert.Equal($"{NoteWriteSettings.SectionName}:AllowModifyAppNotes must be true or false.", error.Message);
    }

    // M-2: a write that times out may or may not have happened, so each write tool says how to find out.
    [Fact]
    public async Task AWriteThatTimesOut_SaysHowToFindOutWhetherItWasSaved()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync(settings: new[]
        {
            ("AiIntegration:ToolTimeoutSeconds", "1"),
            ("AiIntegration:MaxConcurrentReadOnlyCalls", "1"), // each call below waits until the abandoned one before it ended
        });
        var id = Guid.NewGuid();
        var revision = Text(await SucceedAsync(runtime, "sa_create_note", new { noteId = id, body = "x" }), "revision");

        using (var holder = await Connections(NotesDirectory).OpenConnectionAsync())
        using (holder.BeginTransaction(deferred: false)) // another writer keeps the database locked
        {
            JsonElement create = await FailAsync(runtime, "EXECUTION_TIMEOUT", "sa_create_note", new { noteId = Guid.NewGuid(), body = "new" });
            JsonElement update = await FailAsync(runtime, "EXECUTION_TIMEOUT", "sa_update_note", new { noteId = id, expectedRevision = revision, body = "y" });
            JsonElement delete = await FailAsync(runtime, "EXECUTION_TIMEOUT", "sa_delete_note", new { noteId = id, expectedRevision = revision });

            Assert.Equal("The note may or may not have been saved. Repeating the call with the same noteId is safe; without a noteId, check with sa_search_notes first.", Text(create, "hint"));
            Assert.Equal("The change may or may not have been saved. Read the note with sa_get_note before retrying.", Text(update, "hint"));
            Assert.Equal("The note may or may not have been moved to the trash. Repeating the same call is safe; sa_get_note answers NOTE_NOT_FOUND when it was.", Text(delete, "hint"));
        }

        await SucceedAsync(runtime, "sa_get_note", new { noteId = id }); // takes the one slot, so nothing is running any more
        Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM Notes WHERE IsDeleted = 0 AND Body = 'x';"));
    }

    [Fact]
    public async Task AnAbsentDatabase_IsNeverCreated()
    {
        McpServerRuntime runtime = await StartAsync();
        var before = _fixture.Snapshot();

        await FailAsync(runtime, "DATA_UNAVAILABLE", "sa_create_note", new { body = "x" });
        await FailAsync(runtime, "DATA_UNAVAILABLE", "sa_delete_note", new { noteId = Guid.NewGuid(), expectedRevision = "r" });
        await FailAsync(runtime, "NOTE_NOT_FOUND", "sa_get_note", new { noteId = Guid.NewGuid() });

        Assert.Equal(before, _fixture.Snapshot());
        Assert.False(Directory.Exists(NotesDirectory));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public async Task AnotherSchemaVersion_IsNotWritten_ButStillRead(int version)
    {
        await CreateDatabaseAsync();
        var note = new Note(Guid.NewGuid(), "text", DateTime.Now, DateTime.Now);
        await Repository.CreateAsync(note);
        await ExecuteSqlAsync($"PRAGMA user_version = {version};");
        McpServerRuntime runtime = await StartAsync();

        await FailAsync(runtime, "DATA_UNAVAILABLE", "sa_create_note", new { body = "x" });
        JsonElement read = await SucceedAsync(runtime, "sa_get_note", new { noteId = note.Id });

        Assert.Equal("text", Text(read.GetProperty("note"), "body"));
        Assert.Equal((long)version, await ScalarAsync("PRAGMA user_version;"));
    }

    [Fact]
    public async Task ALockedDatabase_IsServerBusy_AndADamagedOneIsUnavailable()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();
        using (var holder = await Connections(NotesDirectory).OpenConnectionAsync())
        using (holder.BeginTransaction(deferred: false))
        {
            await FailAsync(runtime, "SERVER_BUSY", "sa_create_note", new { body = "x" });
        }

        string damaged = Path.Combine(_fixture.Root, "Damaged");
        Directory.CreateDirectory(damaged);
        File.WriteAllText(Path.Combine(damaged, NoteDatabaseConnectionManager.DatabaseFileName), new string('x', 4096));
        McpServerRuntime broken = await StartAsync(notesDirectory: damaged);

        await FailAsync(broken, "DATA_UNAVAILABLE", "sa_create_note", new { body = "x" });
        await FailAsync(broken, "DATA_UNAVAILABLE", "sa_get_note", new { noteId = Guid.NewGuid() });
    }

    // ---- M-4: classification --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheAnnotations_SayWhichToolsWrite_AndWhichReplaceOrRemove()
    {
        McpServerRuntime runtime = await StartAsync();
        Dictionary<string, (bool ReadOnly, bool Destructive, bool Idempotent)> annotations = (await ListToolsAsync(runtime)).EnumerateArray().ToDictionary(
            tool => Text(tool, "name"),
            tool =>
            {
                JsonElement a = tool.GetProperty("annotations");
                return (a.GetProperty("readOnlyHint").GetBoolean(), a.GetProperty("destructiveHint").GetBoolean(), a.GetProperty("idempotentHint").GetBoolean());
            });

        Assert.Equal((true, false, true), annotations["sa_get_note"]);
        Assert.Equal((true, false, true), annotations["sa_get_notes_status"]);
        Assert.Equal((true, false, true), annotations["sa_list_note_changes"]);
        Assert.Equal((true, false, true), annotations["sa_list_trashed_notes"]);
        Assert.Equal((false, false, false), annotations["sa_create_note"]);
        Assert.Equal((false, true, false), annotations["sa_update_note"]);
        Assert.Equal((false, true, false), annotations["sa_delete_note"]);
        Assert.Equal((false, true, false), annotations["sa_upsert_notes_bulk"]);
        Assert.Equal(new[] { "sa_delete_note", "sa_update_note", "sa_upsert_notes_bulk" }, annotations.Where(a => a.Value.Destructive).Select(a => a.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AToolsetKeepsTheNoteTools()
    {
        McpServerRuntime runtime = await StartAsync(toolsets: new[] { "core" });

        Assert.Equal(NoteTools, Names(await ListToolsAsync(runtime)).Intersect(NoteTools).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ProgressiveDiscovery_RoutesWritesThroughTheActionProxyOnly()
    {
        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync(progressiveDiscovery: true);
        Assert.Contains("sa_invoke_action", Names(await ListToolsAsync(runtime)));

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_invoke_tool", new { toolName = "sa_create_note", arguments = new { body = "x" } });
        JsonElement created = await SucceedAsync(runtime, "sa_invoke_action", new { toolName = "sa_create_note", arguments = new { body = "x" } });
        JsonElement read = await SucceedAsync(runtime, "sa_invoke_tool", new { toolName = "sa_get_note", arguments = new { noteId = Text(created, "noteId") } });

        Assert.Equal("x", Text(read.GetProperty("note"), "body"));
    }

    [Fact]
    public async Task TheNoteTools_CannotBeAttachedToADiscussion()
    {
        McpServerRuntime runtime = await StartAsync(enableDiscussion: true);
        string sessionId = Text(await SucceedAsync(runtime, "sa_discussion_create", new { title = "notes " + Guid.NewGuid() }), "sessionId");
        string token = Text(await SucceedAsync(runtime, "sa_discussion_join", new { sessionId, displayName = "a" }), "participantToken");

        foreach (string tool in NoteTools)
        {
            JsonElement refused = await FailAsync(runtime, "INVALID_ARGUMENT", "sa_discussion_attach_analysis",
                new { sessionId, participantToken = token, tool, arguments = new { noteId = Guid.NewGuid() } });
            Assert.Contains("not an analysis tool", refused.ToString(), StringComparison.Ordinal);
        }
    }

    // ---- M-7: the existing note readers are not affected by the new table -------------------------------------------------------------

    [Fact]
    public async Task SearchNotes_AnswersTheSameBytes_ForAVersion3AndAVersion4Database()
    {
        await CreateDatabaseAsync();
        var created = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Local);
        await Repository.CreateAsync(new Note(Guid.NewGuid(), "first #a", created, created) { RelatedTicker = "MSFT" });
        await Repository.CreateAsync(new Note(Guid.NewGuid(), "second", created.AddHours(1), created.AddHours(1)));
        string version3 = Path.Combine(_fixture.Root, "NotesV3");
        Directory.CreateDirectory(version3);
        await ExecuteSqlAsync($"VACUUM INTO '{Path.Combine(version3, NoteDatabaseConnectionManager.DatabaseFileName).Replace("'", "''")}';");
        await ExecuteSqlAsync("DROP TABLE NoteExternalChanges; PRAGMA user_version = 3;", version3);

        async Task<string> SearchAsync(string directory)
        {
            McpServerRuntime runtime = await StartAsync(enableNotesWrite: false, notesDirectory: directory);
            return (await runtime.Dispatcher.DispatchAsync(McpTestSupport.CallMessage(1, "sa_search_notes", "{}"), CancellationToken.None))!;
        }

        string current = await SearchAsync(NotesDirectory);

        Assert.Contains("second", current, StringComparison.Ordinal);
        Assert.Equal(await SearchAsync(version3), current);
    }

    // ---- the command line and the help ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(new[] { "--enable-notes-write" }, true)]
    [InlineData(new[] { "--enable-notes-write", "--enable-notes-write", "--enable-discussion" }, true)]
    [InlineData(new[] { "--toolset", "core", "--enable-notes-write" }, true)]
    [InlineData(new[] { "--enable-discussion" }, false)]
    public void TheFlagIsReadInAnyPosition(string[] args, bool expected)
    {
        McpCommandLineResult result = McpCommandLine.Parse(args);

        Assert.IsType<McpCommand.Run>(result.Command);
        Assert.Equal(expected, result.EnableNotesWrite);
    }

    [Fact]
    public async Task TheHelpListsTheFlagAndItsTools()
    {
        McpServerRuntime runtime = await StartAsync();

        string help = McpHelpText.Overview(runtime.Tools, includeExecutionTools: false);

        Assert.Contains(McpCommandLine.EnableNotesWriteToken, help, StringComparison.Ordinal);
        Assert.All(NoteTools, tool => Assert.Contains(tool, help, StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoadConfiguration_UserSettingsOverridesAppSettings_AndFallsBackWhenAbsent()
    {
        string baseDir = Path.Combine(_fixture.Root, "AppBase");
        Directory.CreateDirectory(baseDir);
        string appSettingsPath = Path.Combine(baseDir, McpServerComposition.ConfigurationFileName);
        string userSettingsPath = Path.Combine(_fixture.Root, PathDiscovery.ConfigFolderName, StockAnalyzer.Core.Models.Settings.McpServerSettings.UserConfigFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(userSettingsPath)!);

        await File.WriteAllTextAsync(appSettingsPath, """{"AiIntegration":{"NotesWrite":{"AllowModifyAppNotes":false}}}""");
        await File.WriteAllTextAsync(userSettingsPath, """{"AiIntegration":{"NotesWrite":{"AllowModifyAppNotes":true}}}""");

        IConfiguration overridden = McpServerComposition.LoadConfiguration(baseDir, userSettingsPath);
        Assert.True(overridden.GetSection(NoteWriteSettings.SectionName).Get<NoteWriteSettings>()?.AllowModifyAppNotes);

        using (McpServerRuntime runtime = McpServerComposition.Create(
            overridden,
            new LogSink(new StringWriter()),
            enableNotesWrite: true,
            notesDirectory: NotesDirectory))
        {
            _runtimes.Add(runtime);
            await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
            JsonElement status = await SucceedAsync(runtime, "sa_get_notes_status", new { });
            Assert.True(status.GetProperty("allowModifyAppNotes").GetBoolean());
        }

        File.Delete(userSettingsPath);
        IConfiguration fallback = McpServerComposition.LoadConfiguration(baseDir, userSettingsPath);
        Assert.False(fallback.GetSection(NoteWriteSettings.SectionName).Get<NoteWriteSettings>()?.AllowModifyAppNotes);
    }

    [Fact]
    public async Task StandaloneServer_ReadsAllowModifyAppNotesFromUserConfig_WithoutGui()
    {
        string configDir = Path.Combine(_fixture.Root, PathDiscovery.ConfigFolderName);
        Directory.CreateDirectory(configDir);
        string userSettingsPath = Path.Combine(configDir, StockAnalyzer.Core.Models.Settings.McpServerSettings.UserConfigFileName);
        await File.WriteAllTextAsync(userSettingsPath, """{"AiIntegration":{"NotesWrite":{"AllowModifyAppNotes":true}}}""");

        using Process process = McpServerHostTests.StartIsolatedServer(_fixture.Root, McpCommandLine.EnableNotesWriteToken);
        try
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            await process.StandardInput.WriteLineAsync(McpTestSupport.InitializeMessage);
            string? initLine = await process.StandardOutput.ReadLineAsync(cancellation.Token);
            Assert.NotNull(initLine);

            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await process.StandardInput.WriteLineAsync(McpTestSupport.CallMessage(2, "sa_get_notes_status", "{}"));
            string? statusLine = await process.StandardOutput.ReadLineAsync(cancellation.Token);
            Assert.NotNull(statusLine);

            using JsonDocument response = JsonDocument.Parse(statusLine!);
            Assert.False(McpTestSupport.IsError(response), statusLine);
            JsonElement structured = McpTestSupport.Structured(response);
            Assert.True(structured.GetProperty("allowModifyAppNotes").GetBoolean());

            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellation.Token);
            Assert.Equal(0, process.ExitCode);
            await McpServerHostTests.ErrorOutputAsync(process);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
