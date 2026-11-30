using System.IO;
using System.Text.Json;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// Master Prompt 1 tests: per-call <c>responseFormat</c> and <c>maxResponseTokens</c> envelope suppression
/// on progressive-discovery meta-tools (<c>sa_invoke_tool</c>, <c>sa_invoke_action</c>, <c>sa_search_tools</c>).
/// </summary>
public sealed class McpPerCallEnvelopeControlTests : IDisposable
{
    private readonly string _emptyRoot = Path.Combine(Path.GetTempPath(), "SaMcpPerCallEnv-" + Guid.NewGuid().ToString("N"));
    private readonly List<McpServerRuntime> _runtimes = new();

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        if (Directory.Exists(_emptyRoot))
        {
            Directory.Delete(_emptyRoot, recursive: true);
        }
    }

    private McpServerRuntime CreateRuntime(
        McpResponseFormat responseFormat = McpResponseFormat.Dual,
        bool enableDiscussion = false,
        params (string Key, int Value)[] limitOverrides)
    {
        McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot, limitOverrides),
            new LogSink(new StringWriter(), quiet: true),
            enableDiscussion: enableDiscussion,
            responseFormat: responseFormat,
            progressiveDiscovery: true);
        _runtimes.Add(runtime);
        return runtime;
    }

    private static async Task<JsonDocument> DispatchAsync(McpServerRuntime runtime, string requestJson)
    {
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string? raw = await runtime.Dispatcher.DispatchAsync(requestJson, CancellationToken.None);
        Assert.NotNull(raw);
        return JsonDocument.Parse(raw!);
    }

    private static async Task<JsonDocument> CallMetaAsync(McpServerRuntime runtime, string toolName, string argumentsJson)
    {
        string request = $$$$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"{{{{toolName}}}}","arguments":{{{{argumentsJson}}}}}}""";
        return await DispatchAsync(runtime, request);
    }

    private static JsonElement ParseContentText(JsonElement result)
    {
        string text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        using JsonDocument doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task InvokeToolAndAction_PerCallResponseFormat_OverridesDualAndTextOnlyModes()
    {
        McpServerRuntime dualRuntime = CreateRuntime(McpResponseFormat.Dual, enableDiscussion: true);

        // Omitted and null inherit Dual (structuredContent present)
        using (JsonDocument omitted = await CallMetaAsync(dualRuntime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_settings"}"""))
        using (JsonDocument explicitNull = await CallMetaAsync(dualRuntime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_settings","responseFormat":null}"""))
        {
            Assert.True(omitted.RootElement.GetProperty("result").TryGetProperty("structuredContent", out _));
            Assert.True(explicitNull.RootElement.GetProperty("result").TryGetProperty("structuredContent", out _));
        }

        // Per-call text-only omits structuredContent on read-only proxy success
        using (JsonDocument textOnlyOk = await CallMetaAsync(dualRuntime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_settings","responseFormat":"text-only"}"""))
        {
            JsonElement res = textOnlyOk.RootElement.GetProperty("result");
            Assert.False(res.GetProperty("isError").GetBoolean());
            Assert.False(res.TryGetProperty("structuredContent", out _));
            Assert.True(ParseContentText(res).TryGetProperty("settings", out _));
        }

        // Per-call text-only omits structuredContent on proxy error too
        using (JsonDocument textOnlyErr = await CallMetaAsync(dualRuntime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_settings","arguments":{"bogus":1},"responseFormat":"text-only"}"""))
        {
            JsonElement res = textOnlyErr.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean());
            Assert.False(res.TryGetProperty("structuredContent", out _));
            JsonElement errPayload = ParseContentText(res);
            Assert.Equal(ToolErrorCodes.InvalidArgument, errPayload.GetProperty("code").GetString());
            Assert.Equal("arguments.bogus", errPayload.GetProperty("param").GetString());
        }

        // Per-call text-only works on sa_invoke_action
        using (JsonDocument actionTextOnly = await CallMetaAsync(dualRuntime, InvokeToolProxyTool.ActionToolName, """{"toolName":"sa_discussion_create","arguments":{"title":"Env check","topic":"Env check"},"responseFormat":"text-only"}"""))
        {
            JsonElement res = actionTextOnly.RootElement.GetProperty("result");
            Assert.False(res.GetProperty("isError").GetBoolean());
            Assert.False(res.TryGetProperty("structuredContent", out _));
            Assert.True(ParseContentText(res).TryGetProperty("sessionId", out _));
        }

        // Server started in TextOnly mode can opt into Dual per-call without mutating subsequent calls
        McpServerRuntime textOnlyRuntime = CreateRuntime(McpResponseFormat.TextOnly);
        using (JsonDocument optedDual = await CallMetaAsync(textOnlyRuntime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_settings","responseFormat":"dual"}"""))
        using (JsonDocument nextOmitted = await CallMetaAsync(textOnlyRuntime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_settings"}"""))
        {
            Assert.True(optedDual.RootElement.GetProperty("result").TryGetProperty("structuredContent", out _));
            Assert.False(nextOmitted.RootElement.GetProperty("result").TryGetProperty("structuredContent", out _));
        }
    }

    [Fact]
    public async Task SearchTools_PerCallResponseFormat_SuppressesOutputSchemaAndStructuredContent()
    {
        McpServerRuntime dualRuntime = CreateRuntime(McpResponseFormat.Dual);

        using (JsonDocument textOnlySearch = await CallMetaAsync(dualRuntime, SearchToolsTool.ToolName, """{"toolNames":["sa_get_capabilities"],"responseFormat":"text-only"}"""))
        {
            JsonElement res = textOnlySearch.RootElement.GetProperty("result");
            Assert.False(res.GetProperty("isError").GetBoolean());
            Assert.False(res.TryGetProperty("structuredContent", out _));
            JsonElement entry = ParseContentText(res).GetProperty("tools")[0];
            Assert.True(entry.TryGetProperty("inputSchema", out _));
            Assert.False(entry.TryGetProperty("outputSchema", out _));
        }

        McpServerRuntime textOnlyRuntime = CreateRuntime(McpResponseFormat.TextOnly);
        using (JsonDocument dualSearch = await CallMetaAsync(textOnlyRuntime, SearchToolsTool.ToolName, """{"toolNames":["sa_get_capabilities"],"responseFormat":"dual"}"""))
        {
            JsonElement res = dualSearch.RootElement.GetProperty("result");
            Assert.False(res.GetProperty("isError").GetBoolean());
            Assert.True(res.TryGetProperty("structuredContent", out _));
            JsonElement entry = ParseContentText(res).GetProperty("tools")[0];
            Assert.True(entry.TryGetProperty("inputSchema", out _));
            Assert.True(entry.TryGetProperty("outputSchema", out _));
        }
    }

    [Fact]
    public async Task MetaTools_PerCallMaxResponseTokens_ClampsDownwardOnlyAndRejectsInvalidOrOverServerCap()
    {
        const int ServerMax = 24576;
        McpServerRuntime runtime = CreateRuntime(McpResponseFormat.Dual, limitOverrides: ("MaxResponseTokens", ServerMax));

        // Stricter cap (1024) triggers LIMIT_EXCEEDED on verbose capabilities, while small call succeeds
        using (JsonDocument cappedErr = await CallMetaAsync(runtime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_capabilities","arguments":{"includeDetails":true},"maxResponseTokens":1024}"""))
        {
            JsonElement res = cappedErr.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean());
            JsonElement err = ParseContentText(res);
            Assert.Equal(ToolErrorCodes.LimitExceeded, err.GetProperty("code").GetString());
            Assert.Contains("1024 tokens", err.GetProperty("message").GetString(), StringComparison.Ordinal);
        }

        using (JsonDocument smallOk = await CallMetaAsync(runtime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_settings","maxResponseTokens":1024}"""))
        {
            Assert.False(smallOk.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        }

        // SearchTools also enforces stricter per-call maxResponseTokens
        using (JsonDocument searchCappedErr = await CallMetaAsync(runtime, SearchToolsTool.ToolName, """{"toolNames":["sa_get_candles","sa_get_capabilities","sa_list_tickers","sa_calculate_indicators","sa_run_backtest"],"maxResponseTokens":1024}"""))
        {
            JsonElement res = searchCappedErr.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean());
            Assert.Equal(ToolErrorCodes.LimitExceeded, ParseContentText(res).GetProperty("code").GetString());
        }

        // Below minimum (1023) -> INVALID_ARGUMENT; valid responseFormat: "text-only" still respected on error envelope
        using (JsonDocument belowMin = await CallMetaAsync(runtime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_settings","responseFormat":"text-only","maxResponseTokens":1023}"""))
        {
            JsonElement res = belowMin.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean());
            Assert.False(res.TryGetProperty("structuredContent", out _));
            JsonElement err = ParseContentText(res);
            Assert.Equal(ToolErrorCodes.InvalidArgument, err.GetProperty("code").GetString());
            Assert.Equal("maxResponseTokens", err.GetProperty("param").GetString());
        }

        // Above server ceiling (24577 > 24576) -> LIMIT_EXCEEDED (never raises server cap)
        using (JsonDocument aboveServer = await CallMetaAsync(runtime, InvokeToolProxyTool.ToolName, """{"toolName":"sa_get_settings","maxResponseTokens":24577}"""))
        {
            JsonElement res = aboveServer.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean());
            JsonElement err = ParseContentText(res);
            Assert.Equal(ToolErrorCodes.LimitExceeded, err.GetProperty("code").GetString());
            Assert.Equal("maxResponseTokens", err.GetProperty("param").GetString());
        }

        // Invalid responseFormat -> INVALID_ARGUMENT
        using (JsonDocument badFormat = await CallMetaAsync(runtime, SearchToolsTool.ToolName, """{"responseFormat":"xml"}"""))
        {
            JsonElement res = badFormat.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("isError").GetBoolean());
            JsonElement err = ParseContentText(res);
            Assert.Equal(ToolErrorCodes.InvalidArgument, err.GetProperty("code").GetString());
            Assert.Equal("responseFormat", err.GetProperty("param").GetString());
        }
    }

    [Fact]
    public async Task InvokeTool_ImageTool_UsesEffectiveResponseFormatInByteAndTokenBudgetChecks()
    {
        // 35 KB JSON + 15 KB PNG (~20 KB base64).
        // Under Dual: 2 * 35 KB + 20 KB = 90 KB > 64 KB MaxResponseBytes -> LIMIT_EXCEEDED.
        // Under TextOnly override: 1 * 35 KB + 20 KB = 55 KB < 64 KB -> succeeds and emits image block without structuredContent.
        string bigJson = "{\"pad\":\"" + new string('a', 35_000) + "\"}";
        byte[] png = new byte[15_000];
        var imageTool = new FakeImageTool("sa_img_env", (_, _) => Task.FromResult(new ToolImageResult(bigJson, png)));
        var proxy = new InvokeToolProxyTool(readOnlyOnly: true);
        var limits = new McpLimits { MaxResponseBytes = 64 * 1024 };
        var log = new LogSink(TextWriter.Null);
        var registry = new McpToolRegistry(new IMcpTool[] { proxy }, new IMcpTool[] { proxy, imageTool });
        var executor = new ToolExecutor(limits, new ErrorMessageSanitizer(Array.Empty<string?>()), log, responseFormat: McpResponseFormat.Dual, registry: registry, progressiveDiscovery: true);
        var dispatcher = new McpMessageDispatcher(log, registry, executor);
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument dualFailed = (await McpTestSupport.CallAsync(dispatcher, InvokeToolProxyTool.ToolName, """{"toolName":"sa_img_env"}""", id: 1))!;
        Assert.True(McpTestSupport.IsError(dualFailed));
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(dualFailed));

        using JsonDocument textOnlyOk = (await McpTestSupport.CallAsync(dispatcher, InvokeToolProxyTool.ToolName, """{"toolName":"sa_img_env","responseFormat":"text-only"}""", id: 2))!;
        JsonElement res = McpTestSupport.Result(textOnlyOk);
        Assert.False(res.GetProperty("isError").GetBoolean());
        Assert.False(res.TryGetProperty("structuredContent", out _));
        Assert.Equal(2, res.GetProperty("content").GetArrayLength());
        Assert.Equal("image", res.GetProperty("content")[1].GetProperty("type").GetString());

        // Per-call maxResponseTokens + responseFormat on image tool:
        // 35 KB JSON -> 8750 tokens (1x) vs 17500 tokens (2x), plus 500 vision tokens -> 9250 vs 18000 tokens.
        // At maxResponseTokens: 10000, Dual fails LIMIT_EXCEEDED while TextOnly succeeds.
        var tokenLimits = new McpLimits { MaxResponseBytes = 1024 * 1024, MaxResponseTokens = 24576 };
        var tokenExecutor = new ToolExecutor(tokenLimits, new ErrorMessageSanitizer(Array.Empty<string?>()), log, responseFormat: McpResponseFormat.Dual, registry: registry, progressiveDiscovery: true);
        var tokenDispatcher = new McpMessageDispatcher(log, registry, tokenExecutor);
        await tokenDispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument imgTokenDualFail = (await McpTestSupport.CallAsync(tokenDispatcher, InvokeToolProxyTool.ToolName, """{"toolName":"sa_img_env","maxResponseTokens":10000}""", id: 3))!;
        Assert.True(McpTestSupport.IsError(imgTokenDualFail));
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(imgTokenDualFail));

        using JsonDocument imgTokenTextOnlyOk = (await McpTestSupport.CallAsync(tokenDispatcher, InvokeToolProxyTool.ToolName, """{"toolName":"sa_img_env","responseFormat":"text-only","maxResponseTokens":10000}""", id: 4))!;
        JsonElement imgTokenRes = McpTestSupport.Result(imgTokenTextOnlyOk);
        Assert.False(imgTokenRes.GetProperty("isError").GetBoolean());
        Assert.False(imgTokenRes.TryGetProperty("structuredContent", out _));
    }

    private sealed class FakeImageTool : IMcpImageTool
    {
        private readonly Func<JsonElement, CancellationToken, Task<ToolImageResult>> _invoke;

        public FakeImageTool(string name, Func<JsonElement, CancellationToken, Task<ToolImageResult>> invoke)
        {
            Name = name;
            _invoke = invoke;
        }

        public string Name { get; }
        public string Description => "Test image tool.";
        public string InputSchemaJson => ToolSchema.Object().Build();
        public bool IsHeavy => false;

        public Task<ToolImageResult> InvokeImageAsync(JsonElement arguments, CancellationToken cancellationToken)
            => _invoke(arguments, cancellationToken);
    }
}
