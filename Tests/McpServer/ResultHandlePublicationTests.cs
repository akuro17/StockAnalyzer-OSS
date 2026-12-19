using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

public sealed class ResultHandlePublicationTests
{
    private const string Screen = "sa_run_screener";
    private const string Filter = "sa_filter_tickers";
    private const string Attach = "sa_discussion_attach_analysis";
    private const string Always = """{"left":{"price":"Close"},"comparison":"GreaterThan","right":0}""";
    private static readonly TimeSpan TestWait = TimeSpan.FromSeconds(10);

    [Fact]
    public void ImmutableDetailKeepsPositionsAndNullDistinctFromZeroAndPresenceDistinctFromEmptiness()
    {
        var store = new McpResultHandleStore();
        string[] symbols = ["ABC", "XYZ", "DEF"];
        var scores = new Dictionary<string, decimal?> { ["ABC"] = 4.5m, ["XYZ"] = 0m, ["DEF"] = null };
        var staged = store.Prepare(Screen, symbols, captureRows: true, scores, inputResultId: null);
        Assert.Null(store.ReadPageSnapshot(staged.Entry.ResultId));
        Assert.Equal(0, store.DetailBytes);
        symbols[0] = "CHANGED";
        scores["XYZ"] = 111m;

        Assert.Equal(ResultHandlePublication.Published, staged.TryPublish(CancellationToken.None));
        var snapshot = Assert.IsType<ResultHandlePageSnapshot>(store.ReadPageSnapshot(staged.Entry.ResultId));
        Assert.Equal(new[] { "ABC", "XYZ", "DEF" }, snapshot.Entry.Symbols);
        var rows = Assert.IsType<StoredResultRows>(snapshot.Rows);
        Assert.True(rows.HasSortValues);
        Assert.Equal(4.5m, rows.GetSortValue(0));
        Assert.Equal(0m, rows.GetSortValue(1));
        Assert.Null(rows.GetSortValue(2));
        Assert.Equal(248L, store.DetailBytes);
        Assert.Throws<InvalidOperationException>(() => staged.TryPublish(CancellationToken.None));

        var empty = store.Prepare(Screen, Array.Empty<string>(), captureRows: true, sortValues: null, inputResultId: null);
        empty.TryPublish(CancellationToken.None);
        var retainedEmpty = Assert.IsType<ResultHandlePageSnapshot>(store.ReadPageSnapshot(empty.Entry.ResultId));
        Assert.Empty(retainedEmpty.Entry.Symbols);
        Assert.False(Assert.IsType<StoredResultRows>(retainedEmpty.Rows).HasSortValues);
        var symbolOnly = store.Store(Filter, new[] { "DEF" });
        Assert.Null(store.ReadPageSnapshot(symbolOnly.ResultId)!.Rows);
        Assert.Equal(376L, store.DetailBytes);
    }

    [Fact]
    public void Exact32MiBFitsAndOversizedDetailNeverEvictsABudgetedSnapshot()
    {
        const int exactRowsPerCapture = 209_712; // 4 * (128 + 40 * 209,712) = 33,554,432.
        var store = new McpResultHandleStore();
        var symbols = Enumerable.Repeat("ABC", exactRowsPerCapture).ToArray();
        var existing = new string[4];
        for (int i = 0; i < existing.Length; i++)
        {
            var saved = store.Prepare(Screen, symbols, captureRows: true, sortValues: null, inputResultId: null);
            saved.TryPublish(CancellationToken.None);
            existing[i] = saved.Entry.ResultId;
        }

        Assert.Equal(33_554_432L, store.DetailBytes);
        var tooLarge = store.Prepare(Screen, Enumerable.Repeat("ABC", 838_858).ToArray(), captureRows: true, sortValues: null, inputResultId: null);
        tooLarge.TryPublish(CancellationToken.None);
        Assert.Null(store.ReadPageSnapshot(tooLarge.Entry.ResultId)!.Rows);
        Assert.Equal(838_858, store.ReadPageSnapshot(tooLarge.Entry.ResultId)!.Entry.Symbols.Count);
        Assert.Equal(33_554_432L, store.DetailBytes);
        Assert.All(existing, id => Assert.NotNull(store.ReadPageSnapshot(id)!.Rows));

        var originalView = store.ReadPageSnapshot(existing[1])!;
        var newEmpty = store.Prepare(Screen, Array.Empty<string>(), captureRows: true, sortValues: null, inputResultId: existing[0]);
        newEmpty.TryPublish(CancellationToken.None);
        Assert.NotNull(store.ReadPageSnapshot(existing[0])!.Rows);
        Assert.Null(store.ReadPageSnapshot(existing[1])!.Rows);
        Assert.Equal(exactRowsPerCapture, store.ReadPageSnapshot(existing[1])!.Entry.Symbols.Count);
        Assert.NotNull(originalView.Rows);
        Assert.Equal(33_554_432L - (128L + 40L * exactRowsPerCapture) + 128L, store.DetailBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedActualProducersDoNotRefreshOrEvictAnInputHandleInEitherRoute(bool progressive)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(20, "MSFT");
        using var runtime = await StartAsync(fixture, progressive: progressive);
        string[] before = await FillAsync(runtime);
        Assert.Equal(McpResultHandleStore.MaxHandles, before.Length);
        string source = before[^1];

        string filter = $$"""{"symbolsFromResultId":"{{source}}","storeResult":true}""";
        string screen = $$$"""{"symbolsFromResultId":"{{{source}}}","conditionTree":{{{Always}}},"storeResult":true,"sortBy":{"price":"Close"}}""";
        foreach ((string tool, string arguments) in new[] { (Screen, screen), (Filter, filter) })
        {
            (string method, string args) = Route(progressive, tool, arguments);
            using var narrowByBytes = MakeExecutor(new McpLimits { MaxResponseBytes = 164 }, runtime.Tools, progressive);
            Assert.Equal(ToolErrorCodes.LimitExceeded, Error(await ExecuteAsync(narrowByBytes, GetTool(runtime, method), args)));
            using var narrowByTokens = MakeExecutor(new McpLimits { MaxResponseTokens = 24 }, runtime.Tools, progressive);
            Assert.Equal(ToolErrorCodes.LimitExceeded, Error(await ExecuteAsync(narrowByTokens, GetTool(runtime, method), args)));
            Assert.Equal(before, await ListAsync(runtime));
        }

        using JsonDocument accepted = await CallAsync(runtime, Filter, filter);
        string acceptedId = Body(accepted).GetProperty("resultId").GetString()!;
        string[] final = await ListAsync(runtime);
        Assert.Equal(acceptedId, final[0]);
        Assert.Equal(source, final[1]);
        Assert.DoesNotContain(before[^2], final);
        Assert.Equal(McpResultHandleStore.MaxHandles, final.Length);
    }

    [Fact]
    public async Task EveryAdvertisedResultHandleProducerUsesTheOnePublicationBoundary()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(20, "MSFT");
        using var runtime = await StartAsync(fixture);
        RegisteredTool[] producers = runtime.Tools.CallableTools.Where(tool =>
            tool.Schema.GetProperty("properties").TryGetProperty(McpResultHandleStore.StoreResultArgument, out _)).ToArray();
        Assert.Equal(new[] { Filter, "sa_query_knowledge", Screen, "sa_screen_cointegrated_pairs", "sa_search_tickers" },
            producers.Select(tool => tool.Tool.Name));
        // The pair screen owns PairScreeningResultStore, not this shared symbol LRU.
        Assert.Single(producers, producer => producer.Tool is ScreenCointegratedPairsTool);
        Assert.All(producers.Where(producer => producer.Tool is not ScreenCointegratedPairsTool),
            producer => Assert.IsAssignableFrom<IPreparedResultHandleTool>(producer.Tool));
    }

    [Theory]
    [InlineData("sa_search_tickers", "\"query\":\"MSFT\",\"searchFields\":[\"symbol\"]", true)]
    [InlineData("sa_search_tickers", "\"query\":\"symbol:MSFT\",\"querySyntax\":\"advanced\",\"searchFields\":[\"symbol\"]", true)]
    [InlineData("sa_query_knowledge", "\"mode\":\"relations\"", true)]
    [InlineData("sa_query_knowledge", "\"mode\":\"tags\"", false)]
    [InlineData("sa_query_knowledge", "\"mode\":\"entities\"", false)]
    public async Task OtherAdvertisedProducersRejectWithoutChangingExistingHandles(string tool, string specific, bool useSeed)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(20, "MSFT");
        using var runtime = await StartAsync(fixture, progressive: true);
        for (int i = 1; i < McpResultHandleStore.MaxHandles; i++)
        {
            using JsonDocument old = await CallAsync(runtime, Filter, """{"symbols":["MSFT"],"storeResult":true}""");
            Assert.True(Body(old).TryGetProperty("resultId", out _));
        }

        using JsonDocument empty = await CallAsync(runtime, Screen, """{"conditionTree":{"left":{"price":"Close"},"comparison":"LessThan","right":0},"storeResult":true}""");
        string emptySource = Body(empty).GetProperty("resultId").GetString()!;
        string[] before = await ListAsync(runtime);
        string? seed = tool == "sa_query_knowledge" ? emptySource : before[^1];
        string args = "{\"storeResult\":true," + specific + (useSeed ? ",\"symbolsFromResultId\":\"" + seed + "\"" : "") + "}";
        (string method, string sent) = Route(true, tool, args);
        using var narrow = MakeExecutor(new McpLimits { MaxResponseBytes = 164 }, runtime.Tools, progressive: true);
        Assert.Equal(ToolErrorCodes.LimitExceeded, Error(await ExecuteAsync(narrow, GetTool(runtime, method), sent)));
        Assert.Equal(before, await ListAsync(runtime));

        using JsonDocument accepted = await CallAsync(runtime, tool, args);
        string acceptedId = Body(accepted).GetProperty("resultId").GetString()!;
        string[] final = await ListAsync(runtime);
        Assert.Equal(acceptedId, final[0]);
        Assert.Equal(McpResultHandleStore.MaxHandles, final.Length);
        if (useSeed)
        {
            Assert.Equal(seed, final[1]);
        }
    }

    [Fact]
    public async Task DiscussionPreservesExactBoardSnapshotAndOnlyPublishesAHandleAfterOuterSuccess()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(20, "MSFT");
        using var runtime = await StartAsync(fixture, enableDiscussion: true);
        string[] before = await FillAsync(runtime);

        using JsonDocument created = await CallAsync(runtime, "sa_discussion_create", """{"title":"fixture"}""");
        string session = Body(created).GetProperty("sessionId").GetString()!;
        using JsonDocument joined = await CallAsync(runtime, "sa_discussion_join", $$"""{"sessionId":"{{session}}","displayName":"Fixture"}""");
        string token = Body(joined).GetProperty("participantToken").GetString()!;
        string argument = $$$"""{"sessionId":"{{{session}}}","participantToken":"{{{token}}}","tool":"sa_filter_tickers","arguments":{"symbolsFromResultId":"{{{before[^1]}}}","storeResult":true}}""";
        string invalidNote = argument.Insert(argument.Length - 1, ",\"note\":\"" + new string('N', 501) + "\"");
        using JsonDocument refused = await CallAsync(runtime, Attach, invalidNote);
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(refused));
        Assert.Equal(before, await ListAsync(runtime));

        using var narrow = MakeExecutor(new McpLimits { MaxResponseBytes = 164 }, runtime.Tools);
        Assert.Equal(ToolErrorCodes.LimitExceeded, Error(await ExecuteAsync(narrow, GetTool(runtime, Attach), argument)));
        Assert.Equal(before, await ListAsync(runtime));
        string GetContext(int id) => $$"""{"sessionId":"{{session}}","participantToken":"{{token}}","contextId":{{id}}}""";
        using JsonDocument failedOuterContext = await CallAsync(runtime, "sa_discussion_get_analysis", GetContext(1));
        JsonElement boardBody = Body(failedOuterContext).GetProperty("result");
        string unavailableId = boardBody.GetProperty("resultId").GetString()!;
        Assert.DoesNotContain(unavailableId, await ListAsync(runtime));
        Assert.Equal("MSFT", boardBody.GetProperty("matches")[0].GetProperty("symbol").GetString());

        using JsonDocument accepted = await CallAsync(runtime, Attach, argument);
        JsonElement receipt = Body(accepted);
        Assert.Equal(2, receipt.GetProperty("contextId").GetInt32());
        using JsonDocument acceptedContext = await CallAsync(runtime, "sa_discussion_get_analysis", GetContext(2));
        string acceptedId = Body(acceptedContext).GetProperty("result").GetProperty("resultId").GetString()!;
        string[] final = await ListAsync(runtime);
        Assert.Equal(acceptedId, final[0]);
        Assert.Equal(before[^1], final[1]);
        Assert.DoesNotContain(before[^2], final);
        Assert.Equal(receipt.GetProperty("sha256").GetString(), Body(acceptedContext).GetProperty("sha256").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FinalAcceptanceCheckDoesNotPublishCancelledOrExpiredWork(bool cancel)
    {
        var store = new McpResultHandleStore();
        string old = store.Store(Filter, new[] { "OLD" }).ResultId;
        var staged = store.Prepare(Screen, new[] { "NEW" }, captureRows: true, sortValues: null, inputResultId: old);
        var clock = new DeadlineTestClock();
        using var cts = new CancellationTokenSource();
        using var executor = MakeExecutor(new McpLimits { ToolTimeoutSeconds = 30 }, timeProvider: clock);
        var tool = new PreparedFixtureTool(_ =>
        {
            Assert.Null(store.ReadPageSnapshot(staged.Entry.ResultId));
            clock.NextTimestamp = cancel ? cts.Cancel : () => clock.SetTime(TimeSpan.FromSeconds(30));
            return Task.FromResult(new PreparedResultHandleOutput("""{"valid":true}""", staged));
        });
        string? result = await ExecuteAsync(executor, Register(tool), "{}", cts.Token);
        if (cancel)
        {
            Assert.Null(result);
        }
        else
        {
            Assert.Equal(ToolErrorCodes.ExecutionTimeout, Error(result));
        }

        Assert.Equal(old, Assert.Single(store.SnapshotMostRecentFirst()).ResultId);
        Assert.Equal(0L, store.DetailBytes);
    }

    [Fact]
    public async Task AbandonedWorkerThatLaterProducesAValidPayloadCannotPublish()
    {
        var store = new McpResultHandleStore();
        string old = store.Store(Filter, new[] { "OLD" }).ResultId;
        var staged = store.Prepare(Screen, new[] { "NEW" }, captureRows: true, sortValues: null, inputResultId: old);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var executor = MakeExecutor(new McpLimits { ToolTimeoutSeconds = 30, QueueWaitSeconds = 5 });
        var tool = new PreparedFixtureTool(async _ =>
        {
            ready.TrySetResult();
            await resume.Task;
            return new PreparedResultHandleOutput("{}", staged);
        });
        using var cts = new CancellationTokenSource();
        Task<string?> waiting = ExecuteAsync(executor, Register(tool), "{}", cts.Token);
        await ready.Task.WaitAsync(TestWait);
        cts.Cancel();
        Assert.Null(await waiting.WaitAsync(TestWait));
        Assert.Equal(1, executor.AbandonedCallCount);
        resume.SetResult();
        var outOfBand = new FakeTool("sa_test_next", (_, _) => Task.FromResult("{}"), isHeavy: true);
        string? next = await ExecuteAsync(executor, Register(outOfBand), "{}", id: "next").WaitAsync(TestWait);
        using JsonDocument nextEnvelope = JsonDocument.Parse(next!);
        Assert.False(nextEnvelope.RootElement.GetProperty("isError").GetBoolean());
        Assert.Equal(0, executor.AbandonedCallCount);
        Assert.Equal(old, Assert.Single(store.SnapshotMostRecentFirst()).ResultId);
        Assert.Null(store.ReadPageSnapshot(staged.Entry.ResultId));
    }

    private static (string Tool, string Arguments) Route(bool progressive, string tool, string arguments)
        => progressive ? (InvokeToolProxyTool.ToolName, $$"""{"toolName":"{{tool}}","arguments":{{arguments}}}""") : (tool, arguments);

    private static async Task<McpServerRuntime> StartAsync(ReadOnlyDataTreeFixture fixture, bool progressive = false, bool enableDiscussion = false)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()), progressiveDiscovery: progressive, enableDiscussion: enableDiscussion);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime;
    }

    private static async Task<JsonDocument> CallAsync(McpServerRuntime runtime, string tool, string args)
    {
        bool progressive = runtime.Tools.TryGet(InvokeToolProxyTool.ToolName, out _);
        (string method, string arguments) = Route(progressive, tool, args);
        return (await McpTestSupport.CallAsync(runtime.Dispatcher, method, arguments))!;
    }

    private static async Task<string[]> ListAsync(McpServerRuntime runtime)
    {
        using var args = JsonDocument.Parse("{}");
        string json = await GetTool(runtime, ListResultHandlesTool.ToolName).Tool.InvokeAsync(args.RootElement, CancellationToken.None);
        using JsonDocument parsed = JsonDocument.Parse(json);
        return parsed.RootElement.GetProperty("handles").EnumerateArray().Select(row => row.GetProperty("resultId").GetString()!).ToArray();
    }

    private static async Task<string[]> FillAsync(McpServerRuntime runtime)
    {
        for (int i = 0; i < McpResultHandleStore.MaxHandles; i++)
        {
            using JsonDocument reply = await CallAsync(runtime, Filter, """{"symbols":["MSFT"],"storeResult":true}""");
            Assert.True(Body(reply).TryGetProperty("resultId", out _));
        }

        return await ListAsync(runtime);
    }

    private static JsonElement Body(JsonDocument response)
    {
        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Result(response).GetRawText());
        return McpTestSupport.Structured(response);
    }

    private static string? Error(string? result)
    {
        Assert.NotNull(result);
        using JsonDocument envelope = JsonDocument.Parse(result!);
        Assert.True(envelope.RootElement.GetProperty("isError").GetBoolean(), result);
        return envelope.RootElement.GetProperty("structuredContent").GetProperty("code").GetString();
    }

    private static ToolExecutor MakeExecutor(McpLimits limits, McpToolRegistry? tools = null, bool progressive = false, TimeProvider? timeProvider = null)
        => new(limits, new ErrorMessageSanitizer(Array.Empty<string?>()), new LogSink(new StringWriter()),
            registry: tools, progressiveDiscovery: progressive, timeProvider: timeProvider);

    private static RegisteredTool Register(IMcpTool tool) => new McpToolRegistry(new[] { tool }).Tools.Single();

    private static RegisteredTool GetTool(McpServerRuntime runtime, string tool)
    {
        Assert.True(runtime.Tools.TryGetCallable(tool, out var entry), tool);
        return entry;
    }

    private static async Task<string?> ExecuteAsync(ToolExecutor executor, RegisteredTool tool, string args, CancellationToken cancellationToken = default, string id = "test")
    {
        using JsonDocument arguments = JsonDocument.Parse(args);
        // Production args outlive the worker when the call is abandoned.
        return await executor.ExecuteAsync(id, tool, arguments.RootElement.Clone(), cancellationToken);
    }

    private sealed class DeadlineTestClock : TimeProvider
    {
        private long _timestamp;
        internal Action? NextTimestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        internal void SetTime(TimeSpan elapsed) => Interlocked.Exchange(ref _timestamp, elapsed.Ticks);

        public override long GetTimestamp()
        {
            Interlocked.Exchange(ref NextTimestamp, null)?.Invoke();
            return Interlocked.Read(ref _timestamp);
        }
    }

    private sealed class PreparedFixtureTool(Func<CancellationToken, Task<PreparedResultHandleOutput>> call) : IMcpTool, IPreparedResultHandleTool
    {
        public string Name => "sa_prepared_fixture";
        public string Description => "Exercises finalization with controlled delays.";
        public string InputSchemaJson => ToolSchema.Object().Build();
        public bool IsHeavy => false;

        public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
            => (await PrepareResultAsync(arguments, cancellationToken)).CompleteDirectCall(cancellationToken);

        public Task<PreparedResultHandleOutput> PrepareResultAsync(JsonElement arguments, CancellationToken cancellationToken) => call(cancellationToken);
    }
}
