using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Resources;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>MCP resources: the protocol methods on a dispatcher with plain resources, and the three real resources through the real composition.</summary>
public sealed class ResourceTests : IDisposable
{
    private const string Initialized = """{"jsonrpc":"2.0","method":"notifications/initialized"}""";

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(20, "msft", "7203.T");
    private readonly List<McpServerRuntime> _runtimes = new();

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
    }

    private static McpMessageDispatcher DispatcherWith(params McpResource[] resources)
    {
        var sink = new LogSink(new StringWriter());
        var executor = new ToolExecutor(new StockAnalyzer.McpServer.Limits.McpLimits(), new ErrorMessageSanitizer(Array.Empty<string?>()), sink);
        return new McpMessageDispatcher(sink, new McpToolRegistry(Array.Empty<IMcpTool>()), executor, resources.Length == 0 ? null : new McpResourceRegistry(resources));
    }

    private static McpResource Plain(string uri, string text = "{}") => new(uri, "Name " + uri, "Description of " + uri, McpResourceRegistry.JsonMimeType, () => text);

    private static async Task<JsonDocument> SendAsync(McpMessageDispatcher dispatcher, string method, string paramsJson = "{}", int id = 7)
        => JsonDocument.Parse((await dispatcher.DispatchAsync($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{{paramsJson}}}""", CancellationToken.None))!);

    private static async Task<McpMessageDispatcher> InitializedWithAsync(params McpResource[] resources)
    {
        McpMessageDispatcher dispatcher = DispatcherWith(resources);
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        await dispatcher.DispatchAsync(Initialized, CancellationToken.None);
        return dispatcher;
    }

    private async Task<McpMessageDispatcher> StartRealAsync(IReadOnlyList<string>? toolsets = null)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        }).Build();
        McpServerRuntime runtime = McpServerComposition.Create(configuration, new LogSink(new StringWriter()), toolsets: toolsets);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private static string ReadText(JsonDocument response) => response.RootElement.GetProperty("result").GetProperty("contents")[0].GetProperty("text").GetString()!;

    private static int ErrorCode(JsonDocument response) => response.RootElement.GetProperty("error").GetProperty("code").GetInt32();

    // ---- protocol -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task InitializeDeclaresTheResourcesCapabilityOnlyWhenThereAreResources()
    {
        using var with = await SendAsync(DispatcherWith(Plain("stockanalyzer://a")), "initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t"}}""");
        using var without = await SendAsync(DispatcherWith(), "initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t"}}""");

        Assert.Equal(new[] { "resources", "tools" }, with.RootElement.GetProperty("result").GetProperty("capabilities").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "tools" }, without.RootElement.GetProperty("result").GetProperty("capabilities").EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task ListReturnsEveryResourceWithUriNameDescriptionAndMimeType()
    {
        McpMessageDispatcher dispatcher = await InitializedWithAsync(Plain("stockanalyzer://a"), Plain("stockanalyzer://b"));

        using var response = await SendAsync(dispatcher, "resources/list");

        JsonElement[] resources = response.RootElement.GetProperty("result").GetProperty("resources").EnumerateArray().ToArray();
        Assert.Equal(new[] { "stockanalyzer://a", "stockanalyzer://b" }, resources.Select(r => r.GetProperty("uri").GetString()).ToArray());
        Assert.All(resources, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("name").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("description").GetString()));
            Assert.Equal("application/json", r.GetProperty("mimeType").GetString());
        });
    }

    [Fact]
    public async Task ReadReturnsTheContentWithItsUriAndMimeType()
    {
        McpMessageDispatcher dispatcher = await InitializedWithAsync(Plain("stockanalyzer://a", """{"x":1}"""));

        using var response = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://a"}""");

        JsonElement content = response.RootElement.GetProperty("result").GetProperty("contents")[0];
        Assert.Equal("stockanalyzer://a", content.GetProperty("uri").GetString());
        Assert.Equal("application/json", content.GetProperty("mimeType").GetString());
        Assert.Equal("""{"x":1}""", content.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("""{"uri":"stockanalyzer://nothing"}""")]
    [InlineData("""{"uri":"STOCKANALYZER://A"}""")]
    [InlineData("""{"uri":"file:///etc/passwd"}""")]
    [InlineData("""{"uri":"stockanalyzer://a/../a"}""")]
    public async Task AnUnknownUriIsResourceNotFound(string paramsJson)
    {
        McpMessageDispatcher dispatcher = await InitializedWithAsync(Plain("stockanalyzer://a"));

        using var response = await SendAsync(dispatcher, "resources/read", paramsJson);

        Assert.Equal(JsonRpcErrorCodes.ResourceNotFound, ErrorCode(response));
        Assert.Equal(-32002, ErrorCode(response));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"uri":""}""")]
    [InlineData("""{"uri":5}""")]
    [InlineData("""{"uri":null}""")]
    public async Task AReadWithoutAUsableUriIsInvalidParams(string paramsJson)
    {
        McpMessageDispatcher dispatcher = await InitializedWithAsync(Plain("stockanalyzer://a"));

        using var response = await SendAsync(dispatcher, "resources/read", paramsJson);

        Assert.Equal(JsonRpcErrorCodes.InvalidParams, ErrorCode(response));
    }

    [Theory]
    [InlineData("resources/list")]
    [InlineData("resources/templates/list")]
    public async Task ACursorIsInvalidBecauseThereIsNoPagination(string method)
    {
        McpMessageDispatcher dispatcher = await InitializedWithAsync(Plain("stockanalyzer://a"));

        using var response = await SendAsync(dispatcher, method, """{"cursor":"x"}""");

        Assert.Equal(JsonRpcErrorCodes.InvalidParams, ErrorCode(response));
    }

    [Fact]
    public async Task TheTemplateListIsEmpty()
    {
        McpMessageDispatcher dispatcher = await InitializedWithAsync(Plain("stockanalyzer://a"));

        using var response = await SendAsync(dispatcher, "resources/templates/list");

        Assert.Empty(response.RootElement.GetProperty("result").GetProperty("resourceTemplates").EnumerateArray());
    }

    [Theory]
    [InlineData("resources/list")]
    [InlineData("resources/read")]
    [InlineData("resources/templates/list")]
    public async Task BeforeInitializeTheResourceMethodsNeedTheHandshake(string method)
    {
        using var response = await SendAsync(DispatcherWith(Plain("stockanalyzer://a")), method, """{"uri":"stockanalyzer://a"}""");

        Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ErrorCode(response));
    }

    [Theory]
    [InlineData("resources/list")]
    [InlineData("resources/read")]
    [InlineData("resources/templates/list")]
    [InlineData("resources/subscribe")]
    public async Task WithoutResourcesTheResourceMethodsAreUnknown(string method)
    {
        McpMessageDispatcher dispatcher = await InitializedWithAsync();

        using var response = await SendAsync(dispatcher, method, """{"uri":"stockanalyzer://a"}""");

        Assert.Equal(JsonRpcErrorCodes.MethodNotFound, ErrorCode(response));
    }

    [Fact]
    public async Task AResourceThatThrowsIsAnInternalErrorWithoutTheMessage()
    {
        var failing = new McpResource("stockanalyzer://boom", "Boom", "Fails.", McpResourceRegistry.JsonMimeType, () => throw new InvalidOperationException(@"C:\secret\path"));
        McpMessageDispatcher dispatcher = await InitializedWithAsync(failing);

        using var response = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://boom"}""");

        Assert.Equal(JsonRpcErrorCodes.InternalError, ErrorCode(response));
        Assert.DoesNotContain("secret", response.RootElement.GetRawText());
    }

    // ---- a resource that reads a file is read asynchronously ----------------------------------------------------

    [Fact]
    public async Task AResourceThatIsStillReading_DoesNotBlockTheReadingLoop_AndIsAnsweredWhenItCompletes()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new McpResource("stockanalyzer://slow", "Slow", "Reads a file.", McpResourceRegistry.JsonMimeType, _ => gate.Task);
        McpMessageDispatcher dispatcher = await InitializedWithAsync(slow);

        DispatchOutcome outcome = dispatcher.Dispatch("""{"jsonrpc":"2.0","id":7,"method":"resources/read","params":{"uri":"stockanalyzer://slow"}}""", CancellationToken.None);

        Assert.Null(outcome.Immediate);
        Assert.NotNull(outcome.Deferred);
        Assert.False(outcome.Deferred!.IsCompleted); // the loop got its turn back while the document was still being read
        gate.SetResult("{\"a\":1}");
        using var response = JsonDocument.Parse((await outcome.Deferred)!);
        Assert.Equal("{\"a\":1}", ReadText(response));
    }

    [Fact]
    public async Task AnAsyncResourceThatThrows_IsAnInternalErrorWithoutTheMessage_AndAProtocolErrorKeepsItsCode()
    {
        var crashing = new McpResource("stockanalyzer://crash", "Crash", "Fails.", McpResourceRegistry.JsonMimeType, async _ => { await Task.Yield(); throw new InvalidOperationException(@"C:\secret\path"); });
        var unreadable = new McpResource("stockanalyzer://unreadable", "Unreadable", "Cannot be read now.", McpResourceRegistry.JsonMimeType, async _ => { await Task.Yield(); throw new JsonRpcException(JsonRpcErrorCodes.InternalError, "The document cannot be read now."); });
        McpMessageDispatcher dispatcher = await InitializedWithAsync(crashing, unreadable);

        using var crash = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://crash"}""");
        using var cannot = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://unreadable"}""");

        Assert.Equal(JsonRpcErrorCodes.InternalError, ErrorCode(crash));
        Assert.DoesNotContain("secret", crash.RootElement.GetRawText());
        Assert.Equal(JsonRpcErrorCodes.InternalError, ErrorCode(cannot));
        Assert.Equal("The document cannot be read now.", cannot.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task AReadThatIsCancelledByTheShutdown_GetsNoAnswer_AndABadRequestIsStillAnsweredAtOnce()
    {
        var waiting = new McpResource("stockanalyzer://wait", "Wait", "Waits.", McpResourceRegistry.JsonMimeType, async cancellationToken => { await Task.Delay(Timeout.Infinite, cancellationToken); return "{}"; });
        McpMessageDispatcher dispatcher = await InitializedWithAsync(waiting);
        using var shutdown = new CancellationTokenSource();

        Task<string?> read = dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":8,"method":"resources/read","params":{"uri":"stockanalyzer://wait"}}""", shutdown.Token);
        shutdown.Cancel();
        Assert.Null(await read);

        DispatchOutcome bad = dispatcher.Dispatch("""{"jsonrpc":"2.0","id":9,"method":"resources/read","params":{}}""", CancellationToken.None);
        Assert.NotNull(bad.Immediate);
        Assert.Null(bad.Deferred);
    }

    // ---- the real resources ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TheServerOffersTheCatalogueSettingsAndActiveWorkspaceResources()
    {
        McpMessageDispatcher dispatcher = await StartRealAsync();

        using var response = await SendAsync(dispatcher, "resources/list");

        Assert.Equal(
            new[]
            {
                "stockanalyzer://catalog/indicators",
                "stockanalyzer://catalog/screener",
                "stockanalyzer://settings/current",
                "stockanalyzer://workspace/active",
                "stockanalyzer://diagnostics/runtime",
            },
            response.RootElement.GetProperty("result").GetProperty("resources").EnumerateArray().Select(r => r.GetProperty("uri").GetString()).ToArray());
    }

    [Fact]
    public async Task TheIndicatorCatalogueResourceEqualsTheDetailedCapabilitiesResult()
    {
        McpMessageDispatcher dispatcher = await StartRealAsync();

        using var resource = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://catalog/indicators"}""");
        using var tool = (await McpTestSupport.CallAsync(dispatcher, "sa_get_capabilities", """{"includeDetails":true}"""))!;

        // The tool result carries one block more than the resource: whether (and what) the execution tools offer depends on how the server was started.
        JsonObject toolResult = JsonNode.Parse(McpTestSupport.Structured(tool).GetRawText())!.AsObject();
        Assert.True(toolResult.Remove("execution"));
        Assert.Equal(toolResult.ToJsonString(), ReadText(resource));
        JsonElement resourceJson = JsonDocument.Parse(ReadText(resource)).RootElement;
        Assert.True(resourceJson.GetProperty("indicatorCount").GetInt32() > 150);
        Assert.Empty(resourceJson.GetProperty("unitUndefined").EnumerateArray());
        JsonElement firstRegistered = resourceJson.GetProperty("indicators").EnumerateArray().First(i => i.GetProperty("isRegistered").GetBoolean());
        Assert.True(firstRegistered.TryGetProperty("unit", out _));
        Assert.True(firstRegistered.TryGetProperty("seriesUnits", out _));
    }

    [Fact]
    public async Task TheScreenerCatalogueResourceEqualsTheScreenerPartOfTheCapabilitiesResult()
    {
        McpMessageDispatcher dispatcher = await StartRealAsync();

        using var resource = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://catalog/screener"}""");
        using var tool = (await McpTestSupport.CallAsync(dispatcher, "sa_get_capabilities", """{"indicatorTypeFilter":["RSI"],"includeScreenerCatalog":true}"""))!;

        Assert.Equal(McpTestSupport.Structured(tool).GetProperty("screener").GetRawText(), ReadText(resource));
    }

    [Fact]
    public async Task TheSettingsResourceEqualsTheSettingsToolResultAndHoldsNoPathOrCredential()
    {
        McpMessageDispatcher dispatcher = await StartRealAsync();

        using var resource = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://settings/current"}""");
        using var tool = (await McpTestSupport.CallAsync(dispatcher, "sa_get_settings"))!;

        string text = ReadText(resource);
        Assert.Equal(McpTestSupport.Structured(tool).GetRawText(), text);
        Assert.DoesNotContain(_fixture.Root, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"[A-Za-z]:\\", text);
    }

    [Fact]
    public async Task ReadingEveryResourceIncludingAFailureLeavesTheDataTreeUnchanged()
    {
        var before = _fixture.Snapshot();
        McpMessageDispatcher dispatcher = await StartRealAsync();

        foreach (string uri in new[] { "stockanalyzer://catalog/indicators", "stockanalyzer://catalog/screener", "stockanalyzer://settings/current", "stockanalyzer://workspace/active", "stockanalyzer://diagnostics/runtime", "stockanalyzer://nothing" })
        {
            (await SendAsync(dispatcher, "resources/read", $$"""{"uri":"{{uri}}"}""")).Dispose();
        }

        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task EveryResourceFitsTheResponseLimit()
    {
        McpMessageDispatcher dispatcher = await StartRealAsync();
        int limit = new StockAnalyzer.McpServer.Limits.McpLimits().MaxResponseBytes;

        foreach (string uri in new[] { "stockanalyzer://catalog/indicators", "stockanalyzer://catalog/screener", "stockanalyzer://settings/current", "stockanalyzer://workspace/active", "stockanalyzer://diagnostics/runtime" })
        {
            string response = (await dispatcher.DispatchAsync($$$"""{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"{{{uri}}}"}}""", CancellationToken.None))!;
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(response) < limit, uri);
        }
    }

    [Fact]
    public async Task TheRuntimeDiagnosticsResource_ReturnsReadOnlyPathFreeSnapshot()
    {
        McpMessageDispatcher dispatcher = await StartRealAsync();

        using var response = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://diagnostics/runtime"}""");
        string text = ReadText(response);
        Assert.DoesNotContain(_fixture.Root, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"[A-Za-z]:\\", text);

        using JsonDocument doc = JsonDocument.Parse(text);
        JsonElement root = doc.RootElement;
        Assert.Equal(0, root.GetProperty("abandonedCallCount").GetInt32());
        Assert.Equal(0, root.GetProperty("abandonedExclusiveCallCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("oldestAbandonedAgeSeconds").ValueKind);
        Assert.Equal(2, root.GetProperty("maxAbandonedCalls").GetInt32());
        Assert.Equal(300, root.GetProperty("maxAbandonedAgeSeconds").GetInt32());
        Assert.Equal(30.0, root.GetProperty("exclusiveAbandonedGraceSeconds").GetDouble());
        Assert.Equal(0, root.GetProperty("inFlightCount").GetInt32());
        Assert.Equal("healthy", root.GetProperty("turnState").GetString());
        Assert.False(root.GetProperty("degraded").GetBoolean());

        JsonElement catalog = root.GetProperty("catalog");
        Assert.False(catalog.GetProperty("progressiveDiscovery").GetBoolean());
        Assert.Equal(new[] { "all" }, catalog.GetProperty("activeToolsets").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Empty(catalog.GetProperty("omittedReadOnlyProfiles").EnumerateArray());
        JsonElement optIns = catalog.GetProperty("activeOptIns");
        Assert.False(optIns.GetProperty("execution").GetBoolean());
        Assert.False(optIns.GetProperty("discussion").GetBoolean());
        Assert.False(optIns.GetProperty("notesWrite").GetBoolean());
        Assert.False(optIns.GetProperty("portfolioWrite").GetBoolean());
        Assert.False(optIns.GetProperty("chartExport").GetBoolean());
        Assert.True(catalog.GetProperty("reconnectRequiredForDisabledFeatures").GetBoolean());
    }

    [Fact]
    public async Task TheServerOffersToolDocumentationTemplate_AndWhitelistsActiveToolsOnly()
    {
        McpMessageDispatcher full = await StartRealAsync();
        using var templates = await SendAsync(full, "resources/templates/list");
        JsonElement[] list = templates.RootElement.GetProperty("result").GetProperty("resourceTemplates").EnumerateArray().ToArray();
        Assert.Equal(2, list.Length);
        var byUri = list.ToDictionary(t => t.GetProperty("uriTemplate").GetString()!, StringComparer.Ordinal);
        Assert.Equal(new[] { "stockanalyzer://catalog/functions/{locale}", "stockanalyzer://docs/tools/{name}" }, byUri.Keys.Order(StringComparer.Ordinal));
        JsonElement docTemplate = byUri["stockanalyzer://docs/tools/{name}"];
        Assert.Equal("Tool documentation", docTemplate.GetProperty("name").GetString());
        var localized = byUri["stockanalyzer://catalog/functions/{locale}"];
        Assert.Equal("Localized DSL function catalog", localized.GetProperty("name").GetString());
        Assert.Equal(McpResourceRegistry.JsonMimeType, localized.GetProperty("mimeType").GetString());
        Assert.Equal("stockanalyzer://docs/tools/{name}", docTemplate.GetProperty("uriTemplate").GetString());
        Assert.Equal(McpResourceRegistry.MarkdownMimeType, docTemplate.GetProperty("mimeType").GetString());

        using var readCandles = await SendAsync(full, "resources/read", """{"uri":"stockanalyzer://docs/tools/sa_get_candles"}""");
        JsonElement content = readCandles.RootElement.GetProperty("result").GetProperty("contents")[0];
        Assert.Equal("stockanalyzer://docs/tools/sa_get_candles", content.GetProperty("uri").GetString());
        Assert.Equal(McpResourceRegistry.MarkdownMimeType, content.GetProperty("mimeType").GetString());
        Assert.Contains("# `sa_get_candles`", content.GetProperty("text").GetString(), StringComparison.Ordinal);

        // Excluded by --toolset, wrong case, unknown, or path traversal must all fail with -32002 ResourceNotFound
        McpMessageDispatcher coreOnly = await StartRealAsync(toolsets: new[] { "core" });
        foreach (string blockedUri in new[]
        {
            "stockanalyzer://docs/tools/sa_run_backtest",
            "stockanalyzer://docs/tools/SA_GET_CANDLES",
            "stockanalyzer://docs/tools/sa_does_not_exist",
            "stockanalyzer://docs/tools/../README",
            "stockanalyzer://docs/tools/sa_get_candles/../sa_list_tickers",
            "stockanalyzer://docs/tools/",
        })
        {
            using var blocked = await SendAsync(coreOnly, "resources/read", $$"""{"uri":"{{blockedUri}}"}""");
            Assert.Equal(JsonRpcErrorCodes.ResourceNotFound, ErrorCode(blocked));
        }
    }

    [Fact]
    public async Task ResourcesRead_CancellationNotificationStopsInFlightReadAndReturnsNull()
    {
        using var started = new SemaphoreSlim(0);
        bool observedCancellation = false;
        McpMessageDispatcher dispatcher = await InitializedWithAsync(new McpResource(
            "stockanalyzer://slow/item",
            "Slow item",
            "Blocks until cancelled.",
            McpResourceRegistry.JsonMimeType,
            async ct =>
            {
                started.Release();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    observedCancellation = true;
                    throw;
                }

                return "{}";
            }));

        Task<string?> pendingRead = dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":77,"method":"resources/read","params":{"uri":"stockanalyzer://slow/item"}}""", CancellationToken.None);
        Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(10)));

        await dispatcher.DispatchAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":77}}""", CancellationToken.None);

        Assert.Null(await pendingRead);
        Assert.True(observedCancellation);
    }

    [Fact]
    public async Task LocalizedResourceCoversAllRegisteredFunctionsAndDistinguishesBadLocale()
    {
        var dispatcher = await StartRealAsync();
        using var ja = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://catalog/functions/ja"}""");
        using var body = JsonDocument.Parse(ReadText(ja));
        var table = body.RootElement.GetProperty("functions");
        Assert.Equal(StockAnalyzer.Core.Calculator.ExpressionCalculator.Functions.Count, table.GetArrayLength());
        Assert.Empty(body.RootElement.GetProperty("missingKeys").EnumerateArray());
        Assert.Equal("ja", body.RootElement.GetProperty("locale").GetString());
        Assert.Contains("\u7D76\u5BFE\u5024", table.EnumerateArray().Single(x => x.GetProperty("name").GetString()=="abs").GetProperty("summary").GetString());
        using var bad = await SendAsync(dispatcher, "resources/read", """{"uri":"stockanalyzer://catalog/functions/ja/other"}""");
        Assert.Equal(JsonRpcErrorCodes.InvalidParams, ErrorCode(bad));
    }

    [Fact]
    public async Task ActualEscapedEnvelopeAndBodyHaveIndependentInclusiveByteLimits()
    {
        const string uri = "stockanalyzer://catalog/functions/ja";
        string request = "{\"jsonrpc\":\"2.0\",\"id\":\"id-26-\u65E5\u672C\u8A9E\",\"method\":\"resources/read\",\"params\":{\"uri\":\"stockanalyzer://catalog/functions/ja\"}}";
        async Task<string> Wire(int limit)
        {
            var sink = new LogSink(new StringWriter());
            using var executor = new ToolExecutor(new StockAnalyzer.McpServer.Limits.McpLimits(), new ErrorMessageSanitizer(Array.Empty<string?>()), sink);
            var template = LocalizedDslCatalogResource.Template(limit);
            var dispatcher = new McpMessageDispatcher(sink, new McpToolRegistry(Array.Empty<IMcpTool>()), executor,
                new McpResourceRegistry(Array.Empty<McpResource>(), new[]{template}), catalogResponseBytes: limit);
            await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, default);
            return (await dispatcher.DispatchAsync(request, default))!;
        }
        var success = await Wire(int.MaxValue);
        using var raw = JsonDocument.Parse(success);
        int wire = System.Text.Encoding.UTF8.GetByteCount(success);
        int body = System.Text.Encoding.UTF8.GetByteCount(ReadText(raw));
        Assert.True(wire > body);
        foreach (int delta in new[]{-1,0,1})
        {
            int limit = body + delta;
            var resource = LocalizedDslCatalogResource.Template(limit).TryResolve(uri)!;
            if (delta < 0)
                Assert.Equal("Resource exceeds response byte limit.", (await Assert.ThrowsAsync<JsonRpcException>(() => resource.ReadAsync(default))).Message);
            else Assert.Equal(body, System.Text.Encoding.UTF8.GetByteCount(await resource.ReadAsync(default)));
            string actual = await Wire(wire+delta);
            if (delta >= 0) Assert.Equal(success, actual);
            else
            {
                using var failure=JsonDocument.Parse(actual);
                Assert.Equal("id-26-\u65E5\u672C\u8A9E", failure.RootElement.GetProperty("id").GetString());
                Assert.Equal("Resource exceeds response byte limit.",failure.RootElement.GetProperty("error").GetProperty("message").GetString());
            }
        }
    }

}
