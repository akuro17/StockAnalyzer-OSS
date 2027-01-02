using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

public sealed class NoteBulkWriteToolsTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(5, "msft", "7203.T");
    private readonly List<McpServerRuntime> _runtimes = new();
    private int _requestId = 500;

    private string NotesDirectory => Path.Combine(_fixture.Root, "Notes");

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

    private async Task<McpServerRuntime> StartAsync(
        bool enableNotesWrite = true,
        bool progressiveDiscovery = false,
        int? maxBulkItems = null,
        params (string Key, string Value)[] settings)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        if (maxBulkItems is { } limit)
        {
            values[$"{McpLimits.SectionName}:{nameof(McpLimits.MaxBulkNoteItems)}"] = limit.ToString();
        }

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
        JsonElement structured = McpTestSupport.Structured(response).Clone();
        Assert.DoesNotContain(_fixture.Root, structured.ToString(), StringComparison.OrdinalIgnoreCase);
        return structured;
    }

    private async Task<JsonElement> FailAsync(McpServerRuntime runtime, string expectedCode, string tool, object arguments, string? expectedParam = null)
    {
        using JsonDocument response = await CallAsync(runtime, tool, arguments);
        Assert.True(McpTestSupport.IsError(response), $"{tool} succeeded unexpectedly.");
        JsonElement error = McpTestSupport.Structured(response);
        Assert.Equal(expectedCode, error.GetProperty("code").GetString());
        if (expectedParam is not null)
        {
            Assert.Equal(expectedParam, error.GetProperty("param").GetString());
        }

        Assert.DoesNotContain(_fixture.Root, error.ToString(), StringComparison.OrdinalIgnoreCase);
        return error.Clone();
    }

    [Fact]
    public async Task WithoutFlag_ToolIsAbsent_AndCallReturnsMethodNotFound()
    {
        McpServerRuntime runtime = await StartAsync(enableNotesWrite: false);
        string toolsListJson = (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        Assert.DoesNotContain("sa_upsert_notes_bulk", toolsListJson, StringComparison.Ordinal);

        string callJson = (await runtime.Dispatcher.DispatchAsync(
            McpTestSupport.CallMessage(3, "sa_upsert_notes_bulk", JsonSerializer.Serialize(new { items = new[] { new { noteId = Guid.NewGuid(), body = "x" } } })),
            CancellationToken.None))!;
        using JsonDocument doc = JsonDocument.Parse(callJson);
        Assert.Equal(-32602, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task PreLockValidation_RejectsInvalidAndOverLimitInputsBeforeTouchingDatabase()
    {
        // Deliberately do NOT create notes.db: any attempt to reach SQLite fails with DATA_UNAVAILABLE instead of INVALID_ARGUMENT/LIMIT_EXCEEDED.
        McpServerRuntime runtime = await StartAsync(maxBulkItems: 2);

        foreach (string mode in new[] { "atomic", "bestEffort" })
        foreach (bool dryRun in new[] { false, true })
        {
            await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new { mode, dryRun, items = Array.Empty<object>() }, "items");
            var oversized = Enumerable.Range(0,3).Select(_ => new { noteId = Guid.NewGuid(), body = "x" }).ToArray();
            await FailAsync(runtime, "LIMIT_EXCEEDED", "sa_upsert_notes_bulk", new { mode, dryRun, items = oversized }, "items");
        }

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new { });
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new { items = Array.Empty<object>() }, "items");

        await FailAsync(runtime, "LIMIT_EXCEEDED", "sa_upsert_notes_bulk", new
        {
            items = new[]
            {
                new { noteId = Guid.NewGuid(), body = "a" },
                new { noteId = Guid.NewGuid(), body = "b" },
                new { noteId = Guid.NewGuid(), body = "c" },
            },
        }, "items");

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new
        {
            items = new[] { new { noteId = "not-a-uuid", body = "a" } },
        }, "items[0].noteId");

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new
        {
            items = new[] { new { noteId = Guid.NewGuid(), body = "   " } },
        }, "items[0].body");

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new
        {
            items = new[] { new { noteId = Guid.NewGuid(), body = "a", expectedRevision = "" } },
        }, "items[0].expectedRevision");

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new
        {
            items = new[] { new { noteId = Guid.NewGuid(), body = "a", catalystDate = "2026-99-99" } },
        }, "items[0].catalystDate");

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new
        {
            items = new[] { new { noteId = Guid.NewGuid(), body = "a", chartTimeFrame = "M1" } },
        }, "items[0].chartTimeFrame");

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new
        {
            items = new[] { new { noteId = Guid.NewGuid(), body = "a", clearFields = new[] { "body" } } },
        }, "items[0].clearFields");

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new
        {
            items = new[] { new { noteId = Guid.NewGuid(), body = "a", relatedTicker = "MSFT", clearFields = new[] { "relatedTicker" } } },
        }, "items[0].relatedTicker");

        var dupId = Guid.NewGuid();
        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_upsert_notes_bulk", new
        {
            items = new[]
            {
                new { noteId = dupId, body = "first" },
                new { noteId = dupId, body = "second" },
            },
        }, "items[1].noteId");

        Assert.False(File.Exists(Path.Combine(NotesDirectory, NoteDatabaseConnectionManager.DatabaseFileName)));
    }

    [Fact]
    public async Task PerItemSymbolNotFound_AndImageTokens_ProduceExactWireResults()
    {
        await CreateDatabaseAsync();
        Guid imgId = Guid.NewGuid();
        Guid appWithImgId = Guid.NewGuid();
        await Repository.CreateAsync(new Note(appWithImgId, $"kept [[note-image:{imgId}]]", DateTime.Now, DateTime.Now)
        {
            AttachmentIds = ImmutableArray.Create(imgId),
        });
        string appRev = NoteRevision.Of((await Repository.GetByIdAsync(appWithImgId))!);

        McpServerRuntime runtime = await StartAsync(settings: ("AiIntegration:NotesWrite:AllowModifyAppNotes", "true"));

        Guid createGoodId = Guid.NewGuid();
        Guid badTickerId = Guid.NewGuid();
        Guid newImageId = Guid.NewGuid();
        Guid badTokenUpdateId = appWithImgId;

        JsonElement res = await SucceedAsync(runtime, "sa_upsert_notes_bulk", new
        {
            mode = "bestEffort",
            items = new object[]
            {
                new { noteId = createGoodId, body = "valid secret text #ai", relatedTicker = "7203.t" },
                new { noteId = badTickerId, body = "unknown ticker text", relatedTicker = "ZZZZ-T" },
                new { noteId = newImageId, body = $"new [[note-image:{imgId}]]" },
                new { noteId = badTokenUpdateId, body = "updated without token", expectedRevision = appRev },
            },
        });

        Assert.True(res.GetProperty("committed").GetBoolean());
        Assert.Equal("bestEffort", res.GetProperty("mode").GetString());
        Assert.False(res.GetProperty("dryRun").GetBoolean());

        // Body is never echoed back in bulk output.
        Assert.DoesNotContain("valid secret text", res.ToString(), StringComparison.Ordinal);

        JsonElement summary = res.GetProperty("summary");
        Assert.Equal(4, summary.GetProperty("total").GetInt32());
        Assert.Equal(1, summary.GetProperty("created").GetInt32());
        Assert.Equal(0, summary.GetProperty("updated").GetInt32());
        Assert.Equal(0, summary.GetProperty("unchanged").GetInt32());
        Assert.Equal(0, summary.GetProperty("rolledBack").GetInt32());
        Assert.Equal(0, summary.GetProperty("conflict").GetInt32());
        Assert.Equal(0, summary.GetProperty("forbidden").GetInt32());
        Assert.Equal(3, summary.GetProperty("failed").GetInt32());

        JsonElement[] items = res.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal("created", items[0].GetProperty("status").GetString());
        Assert.True(items[0].TryGetProperty("revision", out _));
        Assert.True(items[0].TryGetProperty("updatedAt", out _));
        Assert.Matches("^[0-9a-f]{64}$", items[0].GetProperty("contentSha256").GetString()!);
        Assert.False(items[0].TryGetProperty("reason", out _));
        Assert.False(items[0].TryGetProperty("errorCode", out _));
        Assert.Equal("7203-T", (await Repository.GetByIdAsync(createGoodId))!.RelatedTicker);

        Assert.Equal("failed", items[1].GetProperty("status").GetString());
        Assert.Equal("SYMBOL_NOT_FOUND", items[1].GetProperty("errorCode").GetString());
        Assert.False(items[1].TryGetProperty("contentSha256", out _));

        Assert.Equal("failed", items[2].GetProperty("status").GetString());
        Assert.Equal("INVALID_ARGUMENT", items[2].GetProperty("errorCode").GetString());
        Assert.Equal("ImageTokenViolation", items[2].GetProperty("reason").GetString());

        Assert.Equal("failed", items[3].GetProperty("status").GetString());
        Assert.Equal("INVALID_ARGUMENT", items[3].GetProperty("errorCode").GetString());
        Assert.Equal("ImageTokenViolation", items[3].GetProperty("reason").GetString());

        // Keeping the exact image token set on an existing note succeeds when allowed.
        JsonElement keepImgRes = await SucceedAsync(runtime, "sa_upsert_notes_bulk", new
        {
            items = new[]
            {
                new { noteId = appWithImgId, body = $"edited [[note-image:{imgId}]]", expectedRevision = appRev },
            },
        });
        Assert.True(keepImgRes.GetProperty("committed").GetBoolean());
        Assert.Equal("updated", keepImgRes.GetProperty("results")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task AtomicRollback_DryRun_AllowOverwrite_Trash_Retired_And_ProgressiveDiscovery_WorkAsSpecified()
    {
        await CreateDatabaseAsync();
        var appNote = new Note(Guid.NewGuid(), "app note", DateTime.Now, DateTime.Now);
        await Repository.CreateAsync(appNote);

        var trashedId = Guid.NewGuid();
        var retiredId = Guid.NewGuid();
        var seededId = Guid.NewGuid();
        var unchangedId = Guid.NewGuid();

        McpServerRuntime runtime = await StartAsync();

        // Seed trashed, retired, seeded, unchanged notes through MCP.
        JsonElement seed = await SucceedAsync(runtime, "sa_upsert_notes_bulk", new
        {
            items = new object[]
            {
                new { noteId = trashedId, body = "to trash" },
                new { noteId = retiredId, body = "to permanently delete" },
                new { noteId = seededId, body = "before update" },
                new { noteId = unchangedId, body = "stays same", relatedTicker = "msft" },
            },
        });
        string trashRev = seed.GetProperty("results")[0].GetProperty("revision").GetString()!;
        string retiredRev = seed.GetProperty("results")[1].GetProperty("revision").GetString()!;
        string seededRev = seed.GetProperty("results")[2].GetProperty("revision").GetString()!;
        string unchangedRev = seed.GetProperty("results")[3].GetProperty("revision").GetString()!;

        await SucceedAsync(runtime, "sa_delete_note", new { noteId = trashedId, expectedRevision = trashRev });
        await SucceedAsync(runtime, "sa_delete_note", new { noteId = retiredId, expectedRevision = retiredRev });
        await Repository.PermanentlyDeleteAsync(retiredId);

        // dryRun with atomic & rejections: never rolledBack, never emits post-write fields, writes nothing.
        JsonElement dry = await SucceedAsync(runtime, "sa_upsert_notes_bulk", new
        {
            dryRun = true,
            mode = "atomic",
            items = new object[]
            {
                new { noteId = Guid.NewGuid(), body = "would create" },
                new { noteId = seededId, body = "would update", expectedRevision = seededRev },
                new { noteId = unchangedId, body = "stays same", relatedTicker = "MSFT" },
                new { noteId = retiredId, body = "retired" },
                new { noteId = trashedId, body = "in trash" },
                new { noteId = appNote.Id, body = "forbidden" },
            },
        });
        Assert.False(dry.GetProperty("committed").GetBoolean());
        Assert.Equal(0, dry.GetProperty("summary").GetProperty("rolledBack").GetInt32());
        JsonElement[] dryResults = dry.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal("created", dryResults[0].GetProperty("status").GetString());
        Assert.Equal("updated", dryResults[1].GetProperty("status").GetString());
        Assert.Equal("unchanged", dryResults[2].GetProperty("status").GetString());
        Assert.Equal("conflict", dryResults[3].GetProperty("status").GetString());
        Assert.Equal("RetiredNoteId", dryResults[3].GetProperty("reason").GetString());
        Assert.Equal("conflict", dryResults[4].GetProperty("status").GetString());
        Assert.Equal("InTrash", dryResults[4].GetProperty("reason").GetString());
        Assert.Equal("forbidden", dryResults[5].GetProperty("status").GetString());
        foreach (JsonElement r in dryResults)
        {
            Assert.False(r.TryGetProperty("revision", out _));
            Assert.False(r.TryGetProperty("updatedAt", out _));
            Assert.False(r.TryGetProperty("contentSha256", out _));
        }

        // Live atomic rollback: would-writes -> rolledBack without metadata; unchanged keeps metadata.
        JsonElement rollback = await SucceedAsync(runtime, "sa_upsert_notes_bulk", new
        {
            mode = "atomic",
            items = new object[]
            {
                new { noteId = seededId, body = "new text without revision" }, // RevisionRequired conflict
                new { noteId = unchangedId, body = "stays same", relatedTicker = "MSFT" },
                new { noteId = Guid.NewGuid(), body = "would roll back" },
            },
        });
        Assert.False(rollback.GetProperty("committed").GetBoolean());
        Assert.Equal("conflict", rollback.GetProperty("results")[0].GetProperty("status").GetString());
        Assert.Equal("RevisionRequired", rollback.GetProperty("results")[0].GetProperty("reason").GetString());
        Assert.Equal("unchanged", rollback.GetProperty("results")[1].GetProperty("status").GetString());
        Assert.Equal(unchangedRev, rollback.GetProperty("results")[1].GetProperty("revision").GetString());
        Assert.True(rollback.GetProperty("results")[1].TryGetProperty("contentSha256", out _));
        Assert.Equal("rolledBack", rollback.GetProperty("results")[2].GetProperty("status").GetString());
        Assert.False(rollback.GetProperty("results")[2].TryGetProperty("reason", out _));
        Assert.False(rollback.GetProperty("results")[2].TryGetProperty("revision", out _));
        Assert.False(rollback.GetProperty("results")[2].TryGetProperty("contentSha256", out _));

        // allowOverwriteWithoutRevision: true permits omitted expectedRevision, but explicit mismatch still conflicts.
        JsonElement overwrite = await SucceedAsync(runtime, "sa_upsert_notes_bulk", new
        {
            mode = "bestEffort",
            allowOverwriteWithoutRevision = true,
            items = new object[]
            {
                new { noteId = seededId, body = "overwritten without revision" },
                new { noteId = unchangedId, body = "wrong rev edit", expectedRevision = "stale-rev" },
            },
        });
        Assert.True(overwrite.GetProperty("committed").GetBoolean());
        Assert.Equal("updated", overwrite.GetProperty("results")[0].GetProperty("status").GetString());
        Assert.Equal("conflict", overwrite.GetProperty("results")[1].GetProperty("status").GetString());
        Assert.Equal("RevisionMismatch", overwrite.GetProperty("results")[1].GetProperty("reason").GetString());

        // Progressive discovery routes writes through sa_invoke_action only.
        McpServerRuntime pdRuntime = await StartAsync(progressiveDiscovery: true);
        await FailAsync(pdRuntime, "INVALID_ARGUMENT", "sa_invoke_tool", new
        {
            toolName = "sa_upsert_notes_bulk",
            arguments = new { items = new[] { new { noteId = Guid.NewGuid(), body = "pd" } } },
        });
        Guid pdId = Guid.NewGuid();
        JsonElement pdRes = await SucceedAsync(pdRuntime, "sa_invoke_action", new
        {
            toolName = "sa_upsert_notes_bulk",
            arguments = new { items = new[] { new { noteId = pdId, body = "via action proxy" } } },
        });
        Assert.True(pdRes.GetProperty("committed").GetBoolean());
        Assert.Equal("created", pdRes.GetProperty("results")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task T12_BulkUpsert_BodyUtf8ByteLimit_Allows65536AndRejects65537()
    {
        string overBody = new('A', NoteRepository.BodyHardLimitUtf8Bytes + 1);
        McpServerRuntime noDbRuntime = await StartAsync();
        await FailAsync(
            noDbRuntime,
            "INVALID_ARGUMENT",
            "sa_upsert_notes_bulk",
            new { items = new[] { new { noteId = Guid.NewGuid(), body = overBody } } },
            "items[0].body");
        Assert.False(File.Exists(Path.Combine(NotesDirectory, NoteDatabaseConnectionManager.DatabaseFileName)));

        await CreateDatabaseAsync();
        McpServerRuntime runtime = await StartAsync();
        string maxBody = new('A', NoteRepository.BodyHardLimitUtf8Bytes);
        Guid maxId = Guid.NewGuid();
        JsonElement ok = await SucceedAsync(
            runtime,
            "sa_upsert_notes_bulk",
            new { items = new[] { new { noteId = maxId, body = maxBody } } });
        Assert.True(ok.GetProperty("committed").GetBoolean());
        Assert.Equal("created", ok.GetProperty("results")[0].GetProperty("status").GetString());
        Assert.Equal(maxBody, (await Repository.GetByIdAsync(maxId))!.Body);
    }
}
