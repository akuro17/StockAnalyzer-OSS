using System.IO;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Discussion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// MPD02 progressive client harness verifying cold known-tool single-call execution,
/// unknown-tool targeted schema lookup without full listing, action approval boundaries,
/// and zero automatic retry after failed or ambiguous action calls.
/// </summary>
public sealed class McpProgressiveClientHarnessTests : IDisposable
{
    private readonly string _emptyRoot = Path.Combine(Path.GetTempPath(), "SaMcpProgHarness-" + Guid.NewGuid().ToString("N"));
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
        bool progressiveDiscovery,
        bool enableExecution = false,
        bool enableDiscussion = false,
        ICommandLog? commandLog = null)
    {
        McpServerRuntime runtime = McpServerComposition.Create(
            McpTestSupport.EmptyDataConfiguration(_emptyRoot),
            new LogSink(new StringWriter(), quiet: true),
            enableExecution: enableExecution,
            enableDiscussion: enableDiscussion,
            commandLog: commandLog,
            progressiveDiscovery: progressiveDiscovery);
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

    [Fact]
    public async Task ColdSession_KnownReadOnlyTool_ExecutesInOneProxyCallWithoutSearchAndMatchesDirectOutput()
    {
        var commandLog = new InMemoryCommandLog();
        using McpServerRuntime lean = CreateRuntime(progressiveDiscovery: true, commandLog: commandLog);
        using McpServerRuntime full = CreateRuntime(progressiveDiscovery: false);

        using JsonDocument listDoc = await DispatchAsync(lean, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        JsonElement[] advertised = listDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(new[] { InvokeToolProxyTool.ToolName, SearchToolsTool.ToolName }, advertised.Select(t => t.GetProperty("name").GetString()!).ToArray());
        Assert.Empty(commandLog.Read());

        string leanReq = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "tools/call",
            @params = new
            {
                name = "sa_invoke_tool",
                arguments = new
                {
                    toolName = "sa_evaluate_expressions",
                    arguments = new { expressions = new[] { new { name = "x", expression = "0.3 + 3.25" } } }
                }
            }
        });
        string fullReq = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "tools/call",
            @params = new
            {
                name = "sa_evaluate_expressions",
                arguments = new { expressions = new[] { new { name = "x", expression = "0.3 + 3.25" } } }
            }
        });
        using JsonDocument leanResp = await DispatchAsync(lean, leanReq);
        using JsonDocument fullResp = await DispatchAsync(full, fullReq);

        IReadOnlyList<CommandLogEntry> entries = commandLog.Read();
        CommandLogEntry entry = Assert.Single(entries);
        Assert.Equal("sa_evaluate_expressions", entry.Tool);
        Assert.Equal("ok", entry.Outcome);
        Assert.DoesNotContain(entries, e => e.Tool == SearchToolsTool.ToolName);
        Assert.Equal(
            fullResp.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString(),
            leanResp.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task ColdSession_KnownActionTool_RespectsApprovalGateAndExecutesInOneCallWhenApproved()
    {
        var commandLog = new InMemoryCommandLog();
        using McpServerRuntime lean = CreateRuntime(progressiveDiscovery: true, enableDiscussion: true, commandLog: commandLog);
        using JsonDocument listDoc = await DispatchAsync(lean, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        Assert.Equal(
            new[] { InvokeToolProxyTool.ActionToolName, InvokeToolProxyTool.ToolName, SearchToolsTool.ToolName },
            listDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray());
        Assert.Empty(commandLog.Read());

        // Read-only proxy boundary: sa_invoke_tool refuses non-read-only action targets without executing them.
        using JsonDocument blockedDoc = await DispatchAsync(
            lean,
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"sa_invoke_tool","arguments":{"toolName":"sa_discussion_create","arguments":{"title":"Blocked","topic":"MPD02"}}}}""");
        Assert.True(blockedDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.DoesNotContain(commandLog.Read(), e => e.Tool == "sa_discussion_create");

        // Approved per-target action call via sa_invoke_action: 1 server execution, 0 sa_search_tools calls.
        using JsonDocument createDoc = await DispatchAsync(
            lean,
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"sa_invoke_action","arguments":{"toolName":"sa_discussion_create","arguments":{"title":"Harness check","topic":"MPD02"}}}}""");
        JsonElement createRes = createDoc.RootElement.GetProperty("result");
        Assert.False(createRes.TryGetProperty("isError", out JsonElement isErr) && isErr.GetBoolean());
        CommandLogEntry createEntry = Assert.Single(commandLog.Read(), e => e.Tool == "sa_discussion_create");
        Assert.Equal("ok", createEntry.Outcome);

        using JsonDocument parsed = JsonDocument.Parse(createRes.GetProperty("content")[0].GetProperty("text").GetString()!);
        string sessionId = parsed.RootElement.GetProperty("sessionId").GetString()!;

        // Failed or ambiguous action call: 0 automatic retries; inspect state via read-only sa_discussion_status.
        using JsonDocument badAction = await DispatchAsync(
            lean,
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"sa_invoke_action","arguments":{"toolName":"sa_discussion_post","arguments":{"sessionId":"S000000","participantToken":"invalid","message":"hello"}}}}""");
        Assert.True(badAction.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());

        string statusReq = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 5,
            method = "tools/call",
            @params = new
            {
                name = "sa_invoke_tool",
                arguments = new { toolName = "sa_discussion_status", arguments = new { sessionId } }
            }
        });
        using JsonDocument statusDoc = await DispatchAsync(lean, statusReq);
        Assert.False(statusDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());

        IReadOnlyList<CommandLogEntry> finalEntries = commandLog.Read();
        CommandLogEntry failedPost = Assert.Single(finalEntries, e => e.Tool == "sa_discussion_post");
        Assert.NotEqual("ok", failedPost.Outcome);
        CommandLogEntry statusEntry = Assert.Single(finalEntries, e => e.Tool == "sa_discussion_status");
        Assert.Equal("ok", statusEntry.Outcome);
        Assert.DoesNotContain(finalEntries, e => e.Tool == SearchToolsTool.ToolName);
    }

    [Fact]
    public async Task UnknownToolFlow_FetchesOnlyTargetSchemaWithoutFullDump_AndRejectsInvalidOrDisabledTargets()
    {
        var commandLog = new InMemoryCommandLog();
        using McpServerRuntime lean = CreateRuntime(progressiveDiscovery: true, enableExecution: false, commandLog: commandLog);
        using JsonDocument listBefore = await DispatchAsync(lean, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        string beforeRaw = listBefore.RootElement.GetRawText();

        // Step 1: Summary search (includeSchema=false)
        using JsonDocument summaryDoc = await DispatchAsync(
            lean,
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"sa_search_tools","arguments":{"query":"expression","includeSchema":false,"limit":5}}}""");
        JsonElement summaryPayload = JsonDocument.Parse(summaryDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;
        Assert.False(summaryPayload.GetProperty("tools")[0].TryGetProperty("inputSchema", out _));
        string targetName = summaryPayload.GetProperty("tools")[0].GetProperty("name").GetString()!;
        Assert.Equal("sa_evaluate_expressions", targetName);

        // Step 2: Exact schema search for the single chosen tool only
        string schemaReq = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 3,
            method = "tools/call",
            @params = new
            {
                name = "sa_search_tools",
                arguments = new { toolNames = new[] { targetName }, includeSchema = true }
            }
        });
        using JsonDocument schemaDoc = await DispatchAsync(lean, schemaReq);
        JsonElement schemaPayload = JsonDocument.Parse(schemaDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;
        Assert.Equal(1, schemaPayload.GetProperty("returnedCount").GetInt32());
        Assert.True(schemaPayload.GetProperty("tools")[0].TryGetProperty("inputSchema", out _));

        // Step 3: Invoke target once; invalid inner arg fails with arguments.<param> and 0 auto-retries
        using JsonDocument invalidDoc = await DispatchAsync(
            lean,
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"sa_invoke_tool","arguments":{"toolName":"sa_evaluate_expressions","arguments":{"bogus":1}}}}""");
        JsonElement invalidErr = JsonDocument.Parse(invalidDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;
        Assert.Equal(ToolErrorCodes.InvalidArgument, invalidErr.GetProperty("code").GetString());
        Assert.Equal("arguments.bogus", invalidErr.GetProperty("param").GetString());

        // Disabled execution tool rejected
        using JsonDocument disabledDoc = await DispatchAsync(
            lean,
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"sa_invoke_tool","arguments":{"toolName":"sa_start_training","arguments":{}}}}""");
        Assert.True(disabledDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());

        // tools/list remains byte-identical across search/schema/call/error
        using JsonDocument listAfter = await DispatchAsync(lean, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        Assert.Equal(beforeRaw, listAfter.RootElement.GetRawText());

        IReadOnlyList<CommandLogEntry> entries = commandLog.Read();
        Assert.Equal(2, entries.Count(e => e.Tool == SearchToolsTool.ToolName));
        CommandLogEntry invalidEval = Assert.Single(entries, e => e.Tool == "sa_evaluate_expressions");
        Assert.NotEqual("ok", invalidEval.Outcome);
        Assert.DoesNotContain(entries, e => e.Tool == "sa_start_training");
    }
}
