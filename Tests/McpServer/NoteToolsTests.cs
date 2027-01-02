using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// sa_search_notes and sa_list_upcoming_catalysts (owner decisions U-08, U-09) through the real composition on a notes database written by the application's own classes.
/// </summary>
public sealed class NoteToolsTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(5, "MSFT");
    private readonly string _notesRoot = Path.Combine(Path.GetTempPath(), "sa_note_tools_" + Guid.NewGuid().ToString("N"));
    private readonly List<McpServerRuntime> _runtimes = new();
    private NoteRepository? _repository;

    public NoteToolsTests()
    {
        Directory.CreateDirectory(_notesRoot);
    }

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        SqliteConnection.ClearAllPools();
        _fixture.Dispose();
        Directory.Delete(_notesRoot, recursive: true);
    }

    private string DatabasePath => Path.Combine(_notesRoot, NoteDatabaseConnectionManager.DatabaseFileName);

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class UnavailableNoteSource : IReadOnlyNoteSource
    {
        public Task<IReadOnlyList<Note>> GetActiveNotesAsync(CancellationToken cancellationToken = default) => throw new DataUnavailableException("locked");

        public Task<IReadOnlyList<Note>> GetCatalystNotesAsync(CancellationToken cancellationToken = default) => throw new DataUnavailableException("locked");

        public Task<IReadOnlyDictionary<Guid, Note>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) => throw new DataUnavailableException("locked");
    }

    private sealed class BusyNoteSource : IReadOnlyNoteSource
    {
        public Task<IReadOnlyList<Note>> GetActiveNotesAsync(CancellationToken cancellationToken = default) => throw new DataUnavailableException("busy", isBusy: true);

        public Task<IReadOnlyList<Note>> GetCatalystNotesAsync(CancellationToken cancellationToken = default) => throw new DataUnavailableException("busy", isBusy: true);

        public Task<IReadOnlyDictionary<Guid, Note>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) => throw new DataUnavailableException("busy", isBusy: true);
    }

    private async Task<Note> AddAsync(string body, int day, Func<Note, Note>? shape = null, int hour = 9)
    {
        if (_repository is null)
        {
            var manager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, _notesRoot);
            await new NoteSchemaInitializer(manager, NullLogger<NoteSchemaInitializer>.Instance).InitializeAsync();
            _repository = new NoteRepository(manager, NullLogger<NoteRepository>.Instance);
        }

        var created = new DateTime(2024, 3, day, hour, 0, 0, DateTimeKind.Local);
        Note note = new Note(Guid.NewGuid(), body, created, created);
        note = shape is null ? note : shape(note);
        await _repository.CreateAsync(note);
        return note;
    }

    private async Task<McpMessageDispatcher> StartAsync(IReadOnlyNoteSource? source = null, TimeProvider? time = null, params (string Key, string Value)[] limits)
    {
        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };
        foreach ((string key, string value) in limits)
        {
            values[$"AiIntegration:{key}"] = value;
        }

        McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(new StringWriter()),
            timeProvider: time,
            noteSource: source ?? new SqliteReadOnlyNoteSource(DatabasePath));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static async Task<JsonDocument> CallAsync(McpMessageDispatcher dispatcher, string tool, string arguments = "{}")
        => (await McpTestSupport.CallAsync(dispatcher, tool, arguments))!;

    private static string[] Bodies(JsonDocument response)
        => McpTestSupport.Structured(response).GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("body").GetString()!).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleWritePreview_ThreeToolsMatchCommitInBothDiscoveryModes(bool progressive)
    {
        await AddAsync("fixture", 1);
        var values = McpTestSupport.DataTreeConfiguration(_fixture);
        using var runtime = McpServerComposition.Create(new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(TextWriter.Null), enableNotesWrite: true, progressiveDiscovery: progressive, notesDirectory: _notesRoot);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        async Task<JsonElement> Run(string tool, object args, string? error = null)
        {
            string name = progressive ? "sa_invoke_action" : tool;
            string json = progressive ? JsonSerializer.Serialize(new { toolName = tool, arguments = args }) : JsonSerializer.Serialize(args);
            using var response = await CallAsync(runtime.Dispatcher, name, json);
            var value = McpTestSupport.Structured(response).Clone();
            Assert.Equal(error is not null, McpTestSupport.IsError(response));
            if (error is not null) Assert.Equal(error, value.GetProperty("code").GetString());
            return value;
        }
        void Project(JsonElement value, string op, string status, Guid? id, params string[] fields)
        {
            Assert.Equal(new[] { "dryRun", "committed", "operation", "status", "noteId", "serverAssignedOnCommit", "changedFields" },
                value.EnumerateObject().Select(p => p.Name));
            Assert.True(value.GetProperty("dryRun").GetBoolean());
            Assert.False(value.GetProperty("committed").GetBoolean());
            Assert.Equal(op, value.GetProperty("operation").GetString());
            Assert.Equal(status, value.GetProperty("status").GetString());
            Assert.Equal(id?.ToString("D"), value.GetProperty("noteId").GetString());
            Assert.Equal(id is null, value.GetProperty("serverAssignedOnCommit").GetBoolean());
            Assert.Equal(fields, value.GetProperty("changedFields").EnumerateArray().Select(v => v.GetString()));
        }

        Project(await Run("sa_create_note", new { body = "new", dryRun = true }), "create", "Created", null, "body");
        foreach (var invalid in new object[] { "true", 1, Array.Empty<int>(), new { value = true } })
        foreach (string op in new[] { "create", "update", "delete" })
        {
            var args = new Dictionary<string, object?> { ["noteId"] = Guid.NewGuid(), ["dryRun"] = invalid };
            if (op != "delete") args["body"] = "never";
            if (op != "create") args["expectedRevision"] = "stale";
            var failure = await Run($"sa_{op}_note", args, "INVALID_ARGUMENT");
            Assert.EndsWith("dryRun", failure.GetProperty("param").GetString());
        }

        foreach (string flag in new[] { "absent", "null", "false" })
        {
            var id = Guid.NewGuid();
            var args = new Dictionary<string,object?> { ["noteId"] = id, ["body"] = "one" };
            if (flag != "absent") args["dryRun"] = flag == "false" ? false : null;
            var preview = new Dictionary<string,object?>(args) { ["dryRun"] = true };
            Project(await Run("sa_create_note", preview), "create", "Created", id, "body");
            var created = await Run("sa_create_note", args);
            Assert.Equal("created", created.GetProperty("status").GetString());
            Project(await Run("sa_create_note", preview), "create", "AlreadyExists", id);
            async Task SameRejection(string operation, Dictionary<string,object?> bad, string code)
            {
                var expected = await Run(operation, bad, code);
                var simulated = await Run(operation, new Dictionary<string,object?>(bad) { ["dryRun"] = true }, code);
                Assert.Equal(expected.GetRawText(), simulated.GetRawText());
            }
            var badUpdate = new Dictionary<string,object?>
            {
                ["noteId"] = id, ["expectedRevision"] = "stale", ["body"] = $"new [[note-image:{Guid.NewGuid():D}]]"
            };
            await SameRejection("sa_update_note", badUpdate, "INVALID_ARGUMENT"); // Image validation before stale revision.
            await SameRejection("sa_create_note", new() { ["noteId"] = id, ["body"] = "different" }, "CONFLICT");
            await SameRejection("sa_update_note", new() { ["noteId"] = id, ["expectedRevision"] = "stale", ["relatedTicker"] = "MSFT", ["clearFields"] = new[] { "relatedTicker" } }, "INVALID_ARGUMENT");
            await SameRejection("sa_create_note", new() { ["body"] = new string('x', NoteRepository.BodyHardLimitUtf8Bytes + 1) }, "INVALID_ARGUMENT");
            await SameRejection("sa_create_note", new() { ["body"] = "ok", ["relatedTicker"] = "UNKNOWNFIXTURE" }, "SYMBOL_NOT_FOUND");

            args["expectedRevision"] = created.GetProperty("revision").GetString();
            args["body"] = "two";
            preview = new(args) { ["dryRun"] = true };
            Project(await Run("sa_update_note", preview), "update", "Updated", id, "body");
            var updated = await Run("sa_update_note", args);
            Assert.Equal("updated", updated.GetProperty("status").GetString());
            Project(await Run("sa_update_note", preview), "update", "Unchanged", id);
            args.Remove("body");
            args["expectedRevision"] = updated.GetProperty("revision").GetString();
            preview = new(args) { ["dryRun"] = true };
            Project(await Run("sa_delete_note", preview), "delete", "Deleted", id, "isDeleted");
            Assert.Equal("deleted", (await Run("sa_delete_note", args)).GetProperty("status").GetString());
            Project(await Run("sa_delete_note", preview), "delete", "AlreadyDeleted", id);
        }
    }

    // ---- sa_search_notes ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Search_WordsMatchAsPlainTextIgnoringCase_AllNeedsEveryWordAndAnyNeedsOne()
    {
        await AddAsync("Toyota earnings beat guidance", 1);
        await AddAsync("TOYOTA supplier risk", 2);
        await AddAsync("unrelated entry", 3);
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument all = await CallAsync(dispatcher, "sa_search_notes", """{"query":"toyota EARNINGS"}""");
        using JsonDocument any = await CallAsync(dispatcher, "sa_search_notes", """{"query":"earnings supplier","matchMode":"Any"}""");
        using JsonDocument none = await CallAsync(dispatcher, "sa_search_notes", """{"query":"toyota missing"}""");
        using JsonDocument everything = await CallAsync(dispatcher, "sa_search_notes");

        Assert.Equal(new[] { "Toyota earnings beat guidance" }, Bodies(all));
        Assert.Equal(new[] { "TOYOTA supplier risk", "Toyota earnings beat guidance" }, Bodies(any)); // newest first
        Assert.Empty(Bodies(none));
        Assert.Equal(3, McpTestSupport.Structured(everything).GetProperty("totalMatched").GetInt32());
        Assert.Equal("All", McpTestSupport.Structured(all).GetProperty("matchMode").GetString());
    }

    [Theory]
    [InlineData("100%", "margin 100% sure")]
    [InlineData("a_b", "ticker a_b note")]
    [InlineData("c:\\\\temp", "see c:\\temp folder")]
    [InlineData("%", "margin 100% sure")]
    public async Task Search_PercentUnderscoreAndBackslashAreOrdinaryCharacters(string queryJson, string expectedBody)
    {
        await AddAsync("margin 100% sure", 1);
        await AddAsync("margin 100x sure", 2);
        await AddAsync("ticker a_b note", 3);
        await AddAsync("ticker axb note", 4);
        await AddAsync("see c:\\temp folder", 5);
        await AddAsync("see c:xtemp folder", 6);
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_search_notes", $$"""{"query":"{{queryJson}}"}""");

        Assert.Equal(new[] { expectedBody }, Bodies(response));
    }

    [Fact]
    public async Task Search_TickerHashtagAndCreationDatesNarrowTheResult_AndTheTrashIsNeverReturned()
    {
        await AddAsync("a", 1, n => n with { RelatedTicker = "7203-T", Hashtags = ImmutableArray.Create("earnings") });
        await AddAsync("b", 10, n => n with { RelatedTicker = "7203-T", Hashtags = ImmutableArray.Create("risk") });
        await AddAsync("c", 20, n => n with { RelatedTicker = "MSFT", Hashtags = ImmutableArray.Create("earnings") });
        Note trashed = await AddAsync("d", 25, n => n with { RelatedTicker = "7203-T" });
        await _repository!.SoftDeleteAsync(trashed.Id);
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument byTicker = await CallAsync(dispatcher, "sa_search_notes", """{"ticker":"7203.t"}""");
        using JsonDocument byHashtag = await CallAsync(dispatcher, "sa_search_notes", """{"hashtag":"#Earnings"}""");
        using JsonDocument byDates = await CallAsync(dispatcher, "sa_search_notes", """{"createdFrom":"2024-03-10","createdTo":"2024-03-20"}""");
        using JsonDocument combined = await CallAsync(dispatcher, "sa_search_notes", """{"ticker":"7203-T","hashtag":"earnings"}""");

        Assert.Equal(new[] { "b", "a" }, Bodies(byTicker));
        Assert.Equal(new[] { "c", "a" }, Bodies(byHashtag));
        Assert.Equal(new[] { "c", "b" }, Bodies(byDates)); // both end dates inclusive: the 20th at 09:00 is inside
        Assert.Equal(new[] { "a" }, Bodies(combined));
    }

    [Fact]
    public async Task Search_LimitCutsTheListAndTheAnswerSaysSo()
    {
        for (int day = 1; day <= 5; day++)
        {
            await AddAsync($"note {day}", day);
        }

        McpMessageDispatcher dispatcher = await StartAsync(limits: ("MaxReturnedNotes", "3"));

        using JsonDocument defaulted = await CallAsync(dispatcher, "sa_search_notes");
        using JsonDocument two = await CallAsync(dispatcher, "sa_search_notes", """{"limit":2}""");
        using JsonDocument tooMany = await CallAsync(dispatcher, "sa_search_notes", """{"limit":4}""");

        JsonElement result = McpTestSupport.Structured(defaulted);
        Assert.Equal(5, result.GetProperty("totalMatched").GetInt32());
        Assert.Equal(3, result.GetProperty("returnedCount").GetInt32());
        Assert.True(result.GetProperty("truncated").GetBoolean());
        Assert.Equal(new[] { "note 5", "note 4" }, Bodies(two));
        Assert.Equal("LIMIT_EXCEEDED", McpTestSupport.ErrorCodeOf(tooMany));
    }

    [Fact]
    public async Task NDB06_RawTenAndFirstBodyOccurrenceDetermineSnippet()
    {
        string body = new string('x', 400) + " zulu " + new string('x', 430) +
            " ａｌｐｈａ bravo charlie delta echo fox golf hotel india";
        await AddAsync(body, 1);
        McpMessageDispatcher dispatcher = await StartAsync();
        using JsonDocument rawTen = await CallAsync(dispatcher, "sa_search_notes",
            """{"query":"ａｌｐｈａ bravo charlie delta echo fox golf hotel india zulu","snippetOnly":true}""");
        using JsonDocument reversed = await CallAsync(dispatcher, "sa_search_notes",
            """{"query":"zulu ａｌｐｈａ","snippetOnly":true}""");
        using JsonDocument normalizedOnly = await CallAsync(dispatcher, "sa_search_notes",
            """{"query":"alpha","snippetOnly":true}""");
        string snippet = Assert.Single(Bodies(rawTen));
        Assert.Contains("zulu", snippet);
        Assert.DoesNotContain("ａｌｐｈａ", snippet);
        Assert.Equal(snippet, Assert.Single(Bodies(reversed)));
        Assert.DoesNotContain("zulu", Assert.Single(Bodies(normalizedOnly)));
    }

    [Fact]
    public async Task Search_ParentContext_ShowsAPreviewOfTheRepliedToNoteAndOnlyTheFactForADeletedOrMissingOne()
    {
        Note parent = await AddAsync(new string('p', 250), 1);
        Note quoted = await AddAsync("quoted text", 2);
        Note trashedParent = await AddAsync("secret", 3);
        await AddAsync("reply", 4, n => n with { ParentNoteId = parent.Id, QuotedNoteId = quoted.Id });
        await AddAsync("orphan reply", 5, n => n with { ParentNoteId = trashedParent.Id, QuotedNoteId = Guid.NewGuid() });
        await _repository!.SoftDeleteAsync(trashedParent.Id);
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument with = await CallAsync(dispatcher, "sa_search_notes", """{"query":"reply","includeParentContext":true}""");
        using JsonDocument without = await CallAsync(dispatcher, "sa_search_notes", """{"query":"reply"}""");

        JsonElement[] notes = McpTestSupport.Structured(with).GetProperty("notes").EnumerateArray().ToArray();
        JsonElement orphan = notes[0];
        JsonElement reply = notes[1];
        Assert.Equal(200, reply.GetProperty("parentContext").GetProperty("bodyPreview").GetString()!.Length);
        Assert.True(reply.GetProperty("parentContext").GetProperty("bodyCut").GetBoolean());
        Assert.Equal("quoted text", reply.GetProperty("quotedContext").GetProperty("bodyPreview").GetString());
        Assert.True(orphan.GetProperty("parentContext").GetProperty("isDeleted").GetBoolean());
        Assert.False(orphan.GetProperty("parentContext").TryGetProperty("bodyPreview", out _));
        Assert.False(orphan.GetProperty("quotedContext").GetProperty("exists").GetBoolean());
        Assert.DoesNotContain("secret", McpTestSupport.Structured(with).GetRawText());
        Assert.False(McpTestSupport.Structured(without).GetProperty("notes")[0].TryGetProperty("parentContext", out _));
    }

    [Theory]
    [InlineData("""{"query":"a b c d e f g h i j k"}""", "LIMIT_EXCEEDED", "query")]
    [InlineData("""{"query":"a b c d e f g h i j ａ"}""", "LIMIT_EXCEEDED", "query")]
    [InlineData("""{"createdFrom":"2024-03-10","createdTo":"2024-03-01"}""", "INVALID_ARGUMENT", "createdFrom")]
    [InlineData("""{"ticker":"bad/ticker"}""", "INVALID_ARGUMENT", "ticker")]
    [InlineData("""{"hashtag":"#"}""", "INVALID_ARGUMENT", "hashtag")]
    [InlineData("""{"matchMode":"Some"}""", "INVALID_ARGUMENT", "matchMode")]
    [InlineData("""{"limit":0}""", "INVALID_ARGUMENT", "limit")]
    public async Task Search_RefusesBadArguments(string arguments, string code, string parameter)
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_search_notes", arguments);

        Assert.Equal(code, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(parameter, McpTestSupport.Structured(response).GetProperty("param").GetString());
    }

    [Theory]
    [InlineData("sa_search_notes")]
    [InlineData("sa_list_upcoming_catalysts")]
    public async Task NoDatabaseIsNoNotesAndNothingIsCreated_AnUnreadableOneIsDataUnavailable(string tool)
    {
        McpMessageDispatcher none = await StartAsync();
        McpMessageDispatcher unavailable = await StartAsync(new UnavailableNoteSource());

        using JsonDocument empty = await CallAsync(none, tool);
        using JsonDocument failed = await CallAsync(unavailable, tool);

        Assert.False(McpTestSupport.IsError(empty));
        Assert.Equal(0, McpTestSupport.Structured(empty).GetProperty("totalMatched").GetInt32());
        Assert.False(File.Exists(DatabasePath));
        Assert.Equal("DATA_UNAVAILABLE", McpTestSupport.ErrorCodeOf(failed));
    }

    // ---- sa_list_upcoming_catalysts ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Catalysts_AreTheNotesInsideTheWindowEarliestFirst_WithDaysUntilAndTheEchoedWindow()
    {
        await AddAsync("before", 1, n => n with { CatalystDate = new DateTime(2024, 4, 9), RelatedTicker = "MSFT" });
        await AddAsync("first day", 2, n => n with { CatalystDate = new DateTime(2024, 4, 10), RelatedTicker = "7203-T" });
        await AddAsync("later", 3, n => n with { CatalystDate = new DateTime(2024, 4, 20), RelatedTicker = "7203-T" });
        await AddAsync("last day", 4, n => n with { CatalystDate = new DateTime(2024, 4, 15), RelatedTicker = "MSFT" });
        await AddAsync("after", 5, n => n with { CatalystDate = new DateTime(2024, 4, 16) });
        await AddAsync("no catalyst", 6);
        Note trashed = await AddAsync("trashed", 7, n => n with { CatalystDate = new DateTime(2024, 4, 12) });
        await _repository!.SoftDeleteAsync(trashed.Id);
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument window = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"fromDate":"2024-04-10","horizonDays":5}""");
        using JsonDocument byTicker = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"fromDate":"2024-04-10","horizonDays":30,"ticker":"7203.T"}""");

        JsonElement result = McpTestSupport.Structured(window);
        Assert.Equal("2024-04-10", result.GetProperty("fromDate").GetString());
        Assert.Equal("2024-04-15", result.GetProperty("toDate").GetString());
        JsonElement[] catalysts = result.GetProperty("catalysts").EnumerateArray().ToArray();
        Assert.Equal(new[] { "first day", "last day" }, catalysts.Select(c => c.GetProperty("note").GetProperty("body").GetString()));
        Assert.Equal(new[] { 0, 5 }, catalysts.Select(c => c.GetProperty("daysUntil").GetInt32()));
        Assert.Equal("2024-04-10", catalysts[0].GetProperty("note").GetProperty("catalystDate").GetString());
        Assert.Equal(new[] { "first day", "later" }, McpTestSupport.Structured(byTicker).GetProperty("catalysts").EnumerateArray().Select(c => c.GetProperty("note").GetProperty("body").GetString()));
    }

    [Fact]
    public async Task Catalysts_FromDateDefaultsToTodaysLocalDateAndIsEchoed()
    {
        await AddAsync("today", 1, n => n with { CatalystDate = new DateTime(2024, 4, 10) });
        await AddAsync("yesterday", 2, n => n with { CatalystDate = new DateTime(2024, 4, 9) });
        McpMessageDispatcher dispatcher = await StartAsync(time: new FixedClock(new DateTimeOffset(2024, 4, 10, 23, 30, 0, TimeSpan.Zero)));

        using JsonDocument response = await CallAsync(dispatcher, "sa_list_upcoming_catalysts");

        JsonElement result = McpTestSupport.Structured(response);
        Assert.Equal("2024-04-10", result.GetProperty("fromDate").GetString());
        Assert.Equal("2025-04-10", result.GetProperty("toDate").GetString());
        Assert.Equal(365, result.GetProperty("horizonDays").GetInt32());
        Assert.Equal("today", Assert.Single(result.GetProperty("catalysts").EnumerateArray()).GetProperty("note").GetProperty("body").GetString());
    }

    [Theory]
    [InlineData("""{"horizonDays":366}""", "LIMIT_EXCEEDED", "horizonDays")]
    [InlineData("""{"horizonDays":0}""", "INVALID_ARGUMENT", "horizonDays")]
    [InlineData("""{"fromDate":"10/04/2024"}""", "INVALID_ARGUMENT", "fromDate")]
    [InlineData("""{"limit":101}""", "LIMIT_EXCEEDED", "limit")]
    public async Task Catalysts_RefusesBadArguments(string arguments, string code, string parameter)
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", arguments);

        Assert.Equal(code, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(parameter, McpTestSupport.Structured(response).GetProperty("param").GetString());
    }

    [Fact]
    public async Task OmittedOffsetAndUpdatedAfter_EmitPreChangeByteIdenticalJson()
    {
        var created = new DateTime(2024, 3, 10, 9, 30, 0, DateTimeKind.Local);
        var note = new Note(Guid.Parse("3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b"), "catalyst note #tag", created, created)
        {
            RelatedTicker = "MSFT",
            Hashtags = ImmutableArray.Create("tag"),
            CatalystDate = new DateTime(2024, 4, 15),
        };
        var manager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, _notesRoot);
        await new NoteSchemaInitializer(manager, NullLogger<NoteSchemaInitializer>.Instance).InitializeAsync();
        await new NoteRepository(manager, NullLogger<NoteRepository>.Instance).CreateAsync(note);
        McpMessageDispatcher dispatcher = await StartAsync(time: new FixedClock(new DateTimeOffset(2024, 4, 10, 9, 0, 0, TimeSpan.Zero)));

        string searchRaw = (await dispatcher.DispatchAsync(McpTestSupport.CallMessage(101, "sa_search_notes", "{}"), CancellationToken.None))!;
        string catalystRaw = (await dispatcher.DispatchAsync(McpTestSupport.CallMessage(102, "sa_list_upcoming_catalysts", "{}"), CancellationToken.None))!;

        const string expectedNote = "{\"id\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"createdAt\":\"2024-03-10T09:30:00\",\"updatedAt\":\"2024-03-10T09:30:00\",\"relatedTicker\":\"MSFT\",\"isPinned\":false,\"catalystDate\":\"2024-04-15\",\"hashtags\":[\"tag\"],\"linkUrls\":[],\"attachmentCount\":0,\"body\":\"catalyst note #tag\"}";
        const string expectedSearchStructured = "{\"matchMode\":\"All\",\"totalMatched\":1,\"returnedCount\":1,\"limit\":100,\"truncated\":false,\"notes\":[" + expectedNote + "]}";
        const string expectedCatalystStructured = "{\"fromDate\":\"2024-04-10\",\"toDate\":\"2025-04-10\",\"horizonDays\":365,\"totalMatched\":1,\"returnedCount\":1,\"limit\":100,\"truncated\":false,\"catalysts\":[{\"daysUntil\":5,\"note\":" + expectedNote + "}]}";

        using JsonDocument searchDoc = JsonDocument.Parse(searchRaw);
        using JsonDocument catalystDoc = JsonDocument.Parse(catalystRaw);
        Assert.Equal(expectedSearchStructured, McpTestSupport.Structured(searchDoc).GetRawText());
        Assert.Equal(expectedSearchStructured, searchDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Equal(expectedCatalystStructured, McpTestSupport.Structured(catalystDoc).GetRawText());
        Assert.Equal(expectedCatalystStructured, catalystDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task SearchAndCatalysts_OffsetPagesAreDisjointAndHandleBoundaries()
    {
        for (int day = 1; day <= 5; day++)
        {
            await AddAsync($"note {day}", day, n => n with { CatalystDate = new DateTime(2024, 4, 10 + day) });
        }

        McpMessageDispatcher dispatcher = await StartAsync(time: new FixedClock(new DateTimeOffset(2024, 4, 10, 9, 0, 0, TimeSpan.Zero)));

        // sa_search_notes: newest first -> 5, 4, 3, 2, 1
        using JsonDocument s0 = await CallAsync(dispatcher, "sa_search_notes", """{"limit":2,"offset":0}""");
        using JsonDocument s1 = await CallAsync(dispatcher, "sa_search_notes", """{"limit":2,"offset":2}""");
        using JsonDocument s2 = await CallAsync(dispatcher, "sa_search_notes", """{"limit":2,"offset":4}""");
        using JsonDocument sAtEnd = await CallAsync(dispatcher, "sa_search_notes", """{"limit":2,"offset":5}""");
        using JsonDocument sPastEnd = await CallAsync(dispatcher, "sa_search_notes", """{"limit":2,"offset":99}""");

        Assert.False(McpTestSupport.Structured(s0).TryGetProperty("offset", out _));
        Assert.True(McpTestSupport.Structured(s0).GetProperty("truncated").GetBoolean());
        Assert.Equal(2, McpTestSupport.Structured(s1).GetProperty("offset").GetInt32());
        Assert.True(McpTestSupport.Structured(s1).GetProperty("truncated").GetBoolean());
        Assert.Equal(4, McpTestSupport.Structured(s2).GetProperty("offset").GetInt32());
        Assert.False(McpTestSupport.Structured(s2).GetProperty("truncated").GetBoolean());
        Assert.Equal(new[] { "note 5", "note 4", "note 3", "note 2", "note 1" }, Bodies(s0).Concat(Bodies(s1)).Concat(Bodies(s2)));

        Assert.Equal(5, McpTestSupport.Structured(sAtEnd).GetProperty("totalMatched").GetInt32());
        Assert.Equal(0, McpTestSupport.Structured(sAtEnd).GetProperty("returnedCount").GetInt32());
        Assert.False(McpTestSupport.Structured(sAtEnd).GetProperty("truncated").GetBoolean());
        Assert.Empty(Bodies(sAtEnd));
        Assert.Empty(Bodies(sPastEnd));

        // sa_list_upcoming_catalysts: earliest catalyst first -> 1, 2, 3, 4, 5
        using JsonDocument c0 = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"limit":2}""");
        using JsonDocument c1 = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"limit":2,"offset":2}""");
        using JsonDocument c2 = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"limit":2,"offset":4}""");
        using JsonDocument cAtEnd = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"limit":2,"offset":5}""");

        static string[] CatalystBodies(JsonDocument doc) =>
            McpTestSupport.Structured(doc).GetProperty("catalysts").EnumerateArray().Select(c => c.GetProperty("note").GetProperty("body").GetString()!).ToArray();

        Assert.False(McpTestSupport.Structured(c0).TryGetProperty("offset", out _));
        Assert.True(McpTestSupport.Structured(c0).GetProperty("truncated").GetBoolean());
        Assert.Equal(2, McpTestSupport.Structured(c1).GetProperty("offset").GetInt32());
        Assert.False(McpTestSupport.Structured(c2).GetProperty("truncated").GetBoolean());
        Assert.Equal(new[] { "note 1", "note 2", "note 3", "note 4", "note 5" }, CatalystBodies(c0).Concat(CatalystBodies(c1)).Concat(CatalystBodies(c2)));
        Assert.Equal(5, McpTestSupport.Structured(cAtEnd).GetProperty("totalMatched").GetInt32());
        Assert.Equal(0, McpTestSupport.Structured(cAtEnd).GetProperty("returnedCount").GetInt32());
        Assert.False(McpTestSupport.Structured(cAtEnd).GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task Search_UpdatedAfter_RespectsTickBoundaryDateOnlyAndSecondsEcho()
    {
        var baseTime = new DateTime(2024, 3, 5, 10, 20, 30, DateTimeKind.Local);
        var midnight = new DateTime(2024, 3, 5, 0, 0, 0, DateTimeKind.Local);
        await AddAsync("at-midnight", 1, n => n with { CreatedAt = midnight, UpdatedAt = midnight });
        await AddAsync("midnight-plus-1tick", 1, n => n with { CreatedAt = midnight.AddTicks(1), UpdatedAt = midnight.AddTicks(1) });
        await AddAsync("subsecond", 5, n => n with { CreatedAt = baseTime, UpdatedAt = baseTime.AddTicks(1_234_567) });
        McpMessageDispatcher dispatcher = await StartAsync();

        // Date-only means 00:00:00.0000000: equal excluded, +1 tick included
        using JsonDocument dateOnly = await CallAsync(dispatcher, "sa_search_notes", """{"updatedAfter":"2024-03-05"}""");
        Assert.Equal(new[] { "subsecond", "midnight-plus-1tick" }, Bodies(dateOnly));

        // Exact tick excluded, +1 tick earlier included
        using JsonDocument exactSubsecond = await CallAsync(dispatcher, "sa_search_notes", """{"updatedAfter":"2024-03-05T10:20:30.1234567"}""");
        using JsonDocument oneTickBefore = await CallAsync(dispatcher, "sa_search_notes", """{"updatedAfter":"2024-03-05T10:20:30.1234566"}""");
        Assert.Empty(Bodies(exactSubsecond));
        Assert.Equal(new[] { "subsecond" }, Bodies(oneTickBefore));

        // Seconds-echo case: printed updatedAt ("2024-03-05T10:20:30") passed back returns the subsecond note again
        string printedUpdatedAt = McpTestSupport.Structured(oneTickBefore).GetProperty("notes")[0].GetProperty("updatedAt").GetString()!;
        Assert.Equal("2024-03-05T10:20:30", printedUpdatedAt);
        using JsonDocument echoed = await CallAsync(dispatcher, "sa_search_notes", $$"""{"updatedAfter":"{{printedUpdatedAt}}"}""");
        Assert.Equal(new[] { "subsecond" }, Bodies(echoed));

        // Fractional 1 digit accepted
        using JsonDocument oneFractionDigit = await CallAsync(dispatcher, "sa_search_notes", """{"updatedAfter":"2024-03-05T10:20:30.1"}""");
        Assert.Equal(new[] { "subsecond" }, Bodies(oneFractionDigit));
    }

    [Theory]
    [InlineData("""{"updatedAfter":"2024-03-05 10:20:30"}""", "INVALID_ARGUMENT", "updatedAfter")]
    [InlineData("""{"updatedAfter":"2024-03-05T10:20:30Z"}""", "INVALID_ARGUMENT", "updatedAfter")]
    [InlineData("""{"updatedAfter":"2024-03-05T10:20:30+09:00"}""", "INVALID_ARGUMENT", "updatedAfter")]
    [InlineData("""{"updatedAfter":"2024-03-05T10:20:30.12345678"}""", "INVALID_ARGUMENT", "updatedAfter")]
    [InlineData("""{"updatedAfter":"2024-03-05T10:20:30."}""", "INVALID_ARGUMENT", "updatedAfter")]
    [InlineData("""{"updatedAfter":""}""", "INVALID_ARGUMENT", "updatedAfter")]
    [InlineData("""{"offset":-1}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"offset":"1"}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"offset":1.5}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"createdFrom":"2024-03-05T10:20:30"}""", "INVALID_ARGUMENT", "createdFrom")]
    public async Task Search_RefusesInvalidUpdatedAfterOffsetAndDateTimeInDateOnlyArg(string arguments, string code, string parameter)
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument response = await CallAsync(dispatcher, "sa_search_notes", arguments);

        Assert.Equal(code, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(parameter, McpTestSupport.Structured(response).GetProperty("param").GetString());
    }

    [Fact]
    public async Task Catalysts_RefusesNegativeOffset_AndDateOnlyArgRemainsUnchanged()
    {
        McpMessageDispatcher dispatcher = await StartAsync();

        using JsonDocument badOffset = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"offset":-1}""");
        using JsonDocument nonIntOffset = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"offset":"1"}""");
        using JsonDocument badDate = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"fromDate":"2024-04-10T00:00:00"}""");

        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(badOffset));
        Assert.Equal("offset", McpTestSupport.Structured(badOffset).GetProperty("param").GetString());
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(nonIntOffset));
        Assert.Equal("offset", McpTestSupport.Structured(nonIntOffset).GetProperty("param").GetString());
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(badDate));
        Assert.Equal("fromDate", McpTestSupport.Structured(badDate).GetProperty("param").GetString());
    }

    [Fact]
    public async Task SearchAndCatalysts_MatchGuiDotAndMcpHyphenTickersInterchangeably()
    {
        await AddAsync("gui dot note", 1, n => n with { RelatedTicker = "7203.T", CatalystDate = new DateTime(2024, 4, 15) });
        await AddAsync("mcp hyphen note", 2, n => n with { RelatedTicker = "7203-T", CatalystDate = new DateTime(2024, 4, 20) });
        await AddAsync("other note", 3, n => n with { RelatedTicker = "MSFT", CatalystDate = new DateTime(2024, 4, 25) });
        McpMessageDispatcher dispatcher = await StartAsync(time: new FixedClock(new DateTimeOffset(2024, 4, 10, 9, 0, 0, TimeSpan.Zero)));

        using JsonDocument searchByDot = await CallAsync(dispatcher, "sa_search_notes", """{"ticker":"7203.t"}""");
        using JsonDocument searchByHyphen = await CallAsync(dispatcher, "sa_search_notes", """{"ticker":"7203-T"}""");
        Assert.Equal(new[] { "mcp hyphen note", "gui dot note" }, Bodies(searchByDot));
        Assert.Equal(new[] { "mcp hyphen note", "gui dot note" }, Bodies(searchByHyphen));

        using JsonDocument catByDot = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"ticker":"7203.t"}""");
        using JsonDocument catByHyphen = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", """{"ticker":"7203-T"}""");
        string[] CatBodies(JsonDocument doc) => McpTestSupport.Structured(doc).GetProperty("catalysts").EnumerateArray()
            .Select(c => c.GetProperty("note").GetProperty("body").GetString()!).ToArray();
        Assert.Equal(new[] { "gui dot note", "mcp hyphen note" }, CatBodies(catByDot));
        Assert.Equal(new[] { "gui dot note", "mcp hyphen note" }, CatBodies(catByHyphen));
    }

    [Fact]
    public async Task SearchAndCatalysts_WhenSourceThrowsBusy_ReturnServerBusy()
    {
        McpMessageDispatcher dispatcher = await StartAsync(source: new BusyNoteSource());

        using JsonDocument search = await CallAsync(dispatcher, "sa_search_notes", "{}");
        using JsonDocument catalysts = await CallAsync(dispatcher, "sa_list_upcoming_catalysts", "{}");

        Assert.Equal("SERVER_BUSY", McpTestSupport.ErrorCodeOf(search));
        Assert.Equal("SERVER_BUSY", McpTestSupport.ErrorCodeOf(catalysts));
    }

    private async Task<McpMessageDispatcher> StartDirectQueryServiceAsync(TimeProvider? time = null)
    {
        Dictionary<string, string?> values = new()
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };

        McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(new StringWriter()),
            timeProvider: time,
            notesDirectory: _notesRoot);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    [Fact]
    public async Task T11_SearchNotes_ViaNoteQueryService_NormalizesHashtagsAndKeywordsAndUpdatedAfter()
    {
        var t1 = new DateTime(2024, 3, 1, 9, 0, 0, DateTimeKind.Local);
        var t2 = new DateTime(2024, 3, 2, 10, 0, 0, DateTimeKind.Local);
        Note parent = await AddAsync("Parent thesis \u6C7A\u7B97 #ev", 1, n => n with
        {
            RelatedTicker = "7203-T",
            Hashtags = ImmutableArray.Create("ev"),
            CreatedAt = t1,
            UpdatedAt = t1,
        });
        await AddAsync("Follow-up \uFF25\uFF36\u6295\u8CC7 #\uFF25\uFF36", 2, n => n with
        {
            RelatedTicker = "7203.t",
            Hashtags = ImmutableArray.Create("ev"),
            ParentNoteId = parent.Id,
            CreatedAt = t2,
            UpdatedAt = t2,
        });

        McpMessageDispatcher dispatcher = await StartDirectQueryServiceAsync();

        using JsonDocument byFullwidthTag = await CallAsync(dispatcher, "sa_search_notes", """{"hashtag":"#\uFF25\uFF36"}""");
        Assert.Equal(2, McpTestSupport.Structured(byFullwidthTag).GetProperty("totalMatched").GetInt32());

        using JsonDocument byNfkcWord = await CallAsync(dispatcher, "sa_search_notes", """{"query":"ev\u6295\u8CC7","includeParentContext":true}""");
        JsonElement[] matched = McpTestSupport.Structured(byNfkcWord).GetProperty("notes").EnumerateArray().ToArray();
        Assert.Single(matched);
        Assert.Equal("7203.t", matched[0].GetProperty("relatedTicker").GetString());
        Assert.Equal("Parent thesis \u6C7A\u7B97 #ev", matched[0].GetProperty("parentContext").GetProperty("bodyPreview").GetString());

        using JsonDocument byShortWordAndUpdatedAfter = await CallAsync(
            dispatcher,
            "sa_search_notes",
            """{"query":"ev","updatedAfter":"2024-03-01T09:00:00"}""");
        Assert.Single(Bodies(byShortWordAndUpdatedAfter));
    }
}
