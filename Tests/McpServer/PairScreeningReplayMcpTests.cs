#nullable enable

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class PairScreeningReplayMcpTests
{
    [Fact]
    public async Task ActualProducerFeedsOnlyRetainedOriginalRanksToTheReaderInTheSameRegistry()
    {
        var proxy = DispatchProxy.Create<IReadOnlyStockAnalyzerGateway, PairTradingMcpBatch7Tests.FakePairGatewayProxy>();
        int screens = 0;
        var gateway = (PairTradingMcpBatch7Tests.FakePairGatewayProxy)(object)proxy;
        gateway.ScreenHandler = (request, _) =>
        {
            screens++;
            Assert.Equal(20, request.MaxReturnedPairs);
            return Task.FromResult(Stored(20, 1_225));
        };
        using McpServerRuntime runtime = CreateRuntime(gateway: proxy);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        JsonElement original = await Call(runtime, "sa_screen_cointegrated_pairs",
            """{"symbols":["SYM1","SYM2"],"maxReturnedPairs":20,"storeResult":true}""");
        string handle = original.GetProperty("resultHandleId").GetString()!;
        Assert.Equal(20, original.GetProperty("candidates").GetArrayLength());
        Assert.True(original.GetProperty("isTruncated").GetBoolean());

        JsonElement first = await Call(runtime, GetPairScreeningResultsTool.ToolName, JsonSerializer.Serialize(new { handleId = handle }));
        Assert.Equal(20, first.GetProperty("retainedCount").GetInt32());
        Assert.Equal(20, first.GetProperty("returnedCount").GetInt32());
        Assert.Equal(20, first.GetProperty("limit").GetInt32());
        Assert.Equal(1_225, first.GetProperty("preFilterPairCount").GetInt32());
        Assert.Equal(1_225, first.GetProperty("evaluatedPairCount").GetInt32());
        Assert.Equal(41, first.GetProperty("significantPairCount").GetInt32());
        Assert.True(first.GetProperty("originalIsTruncated").GetBoolean());
        Assert.False(first.GetProperty("hasMoreRetained").GetBoolean());
        Assert.Equal(original.GetProperty("candidates").GetRawText(), first.GetProperty("candidates").GetRawText());
        Assert.False(first.TryGetProperty("frozenBy", out _));

        JsonElement page = await Call(runtime, GetPairScreeningResultsTool.ToolName,
            JsonSerializer.Serialize(new { handleId = handle, offset = 0, limit = 3 }));
        Assert.Equal(3, page.GetProperty("returnedCount").GetInt32());
        Assert.True(page.GetProperty("hasMoreRetained").GetBoolean());

        JsonElement last = await Call(runtime, GetPairScreeningResultsTool.ToolName,
            JsonSerializer.Serialize(new { handleId = handle, offset = 19, limit = 3 }));
        Assert.Equal(19, last.GetProperty("offset").GetInt32());
        Assert.Equal(1, last.GetProperty("returnedCount").GetInt32());
        Assert.False(last.GetProperty("hasMoreRetained").GetBoolean());
        Assert.Equal(original.GetProperty("candidates")[19].GetRawText(), last.GetProperty("candidates")[0].GetRawText());

        JsonElement empty = await Call(runtime, GetPairScreeningResultsTool.ToolName,
            JsonSerializer.Serialize(new { handleId = handle, offset = 20 }));
        Assert.Equal(0, empty.GetProperty("returnedCount").GetInt32());
        Assert.Empty(empty.GetProperty("candidates").EnumerateArray());
        Assert.False(empty.GetProperty("hasMoreRetained").GetBoolean());

        JsonElement tooFar = await Call(runtime, GetPairScreeningResultsTool.ToolName,
            JsonSerializer.Serialize(new { handleId = handle, offset = 21 }));
        Assert.Equal(ToolErrorCodes.InvalidArgument, tooFar.GetProperty("code").GetString());
        Assert.Equal(1, screens);
    }

    [Theory]
    [InlineData("""{"handleId":"pair_scr_000001","offset":9223372036854775807}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"handleId":"pair_scr_000001","offset":9223372036854775808}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"handleId":"pair_scr_000001","offset":-1}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"handleId":"pair_scr_000001","offset":1.0}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"handleId":"pair_scr_000001","offset":null}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"handleId":"pair_scr_000001","limit":null}""", "INVALID_ARGUMENT", "limit")]
    [InlineData("""{"handleId":"pair_scr_000001","limit":0}""", "INVALID_ARGUMENT", "limit")]
    [InlineData("""{"handleId":"pair_scr_000001","limit":21}""", "LIMIT_EXCEEDED", "limit")]
    [InlineData("""{"handleId":"pair_scr_000001","limit":9223372036854775808}""", "INVALID_ARGUMENT", "limit")]
    [InlineData("""{"handleId":" pair_scr_000001"}""", "INVALID_ARGUMENT", "handleId")]
    [InlineData("""{"handleId":"pair_scr_9223372036854775808"}""", "INVALID_ARGUMENT", "handleId")]
    [InlineData("""{"handleId":"res_000001"}""", "INVALID_ARGUMENT", "handleId")]
    [InlineData("""{"handleId":"pair_scr_000002"}""", "DATA_UNAVAILABLE", "handleId")]
    [InlineData("""{"handleId":null}""", "INVALID_ARGUMENT", "handleId")]
    public async Task InvalidOrUnknownIdentifiersAndIntegerBoundsFailClosed(string json, string code, string parameter)
    {
        var store = new PairScreeningResultStore();
        store.Store(Stored(20, 1_225));
        var tool = new GetPairScreeningResultsTool(store, new McpLimits());
        ToolException error = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(Parse(json), CancellationToken.None));
        Assert.Equal(code, error.Code);
        Assert.Equal(parameter, error.Parameter);
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(25, 20)]
    public async Task EffectiveDefaultNeverExceedsServerCapAndZeroStoredRowsAreNotUnavailable(int cap, int defaultLimit)
    {
        var store = new PairScreeningResultStore();
        string handle = store.Store(Stored(0, 0));
        var tool = new GetPairScreeningResultsTool(store, new McpLimits { MaxPairScreenReturnedCandidates = cap });
        JsonElement reply = Parse(await tool.InvokeAsync(Parse(JsonSerializer.Serialize(new { handleId = handle })), CancellationToken.None));
        Assert.Equal(defaultLimit, reply.GetProperty("limit").GetInt32());
        Assert.Equal(0, reply.GetProperty("retainedCount").GetInt32());
        Assert.Equal(0, reply.GetProperty("returnedCount").GetInt32());
        Assert.False(reply.GetProperty("originalIsTruncated").GetBoolean());
        Assert.Empty(reply.GetProperty("candidates").EnumerateArray());
    }

    [Fact]
    public async Task AdvertisedExampleWorksAtTheLowestConfiguredPageLimit()
    {
        var store = new PairScreeningResultStore();
        string first = store.Store(Stored(3, 7));
        var tool = new GetPairScreeningResultsTool(store, new McpLimits { MaxPairScreenReturnedCandidates = 1 });
        JsonElement arguments = Parse(tool.ExampleArgumentsJson!);
        Assert.Equal(first, arguments.GetProperty("handleId").GetString());
        JsonElement page = Parse(await tool.InvokeAsync(arguments, CancellationToken.None));
        Assert.Equal(1, page.GetProperty("limit").GetInt32());
        Assert.Equal(1, page.GetProperty("returnedCount").GetInt32());
        Assert.True(page.GetProperty("hasMoreRetained").GetBoolean());
    }

    [Fact]
    public async Task ReplayingMovesLruButDoesNotRefreshExpirationAndCannotLookIntoAnotherStore()
    {
        var clock = new ManualClock();
        var store = new PairScreeningResultStore(clock);
        string first = store.Store(Stored(1, 3));
        string second = store.Store(Stored(1, 2));
        for (int i = 2; i < PairScreeningResultStore.MaxHandles; i++)
        {
            store.Store(Stored(1, 1));
        }

        clock.Advance(PairScreeningResultStore.DefaultTtl - TimeSpan.FromTicks(1));
        var local = new GetPairScreeningResultsTool(store, new McpLimits());
        JsonElement request = Parse(JsonSerializer.Serialize(new { handleId = first }));
        Assert.Equal(3, Parse(await local.InvokeAsync(request, CancellationToken.None)).GetProperty("evaluatedPairCount").GetInt32());
        store.Store(Stored(1, 5));
        Assert.False(store.TryGet(second, out _));
        Assert.True(store.TryGet(first, out _));

        var otherStore = new PairScreeningResultStore(clock);
        var other = new GetPairScreeningResultsTool(otherStore, new McpLimits());
        var missing = await Assert.ThrowsAsync<ToolException>(() => other.InvokeAsync(request, CancellationToken.None));
        Assert.Equal(ToolErrorCodes.DataUnavailable, missing.Code);
        Assert.Equal(first, otherStore.Store(Stored(1, 6)));
        Assert.Equal(6, Parse(await other.InvokeAsync(request, CancellationToken.None)).GetProperty("evaluatedPairCount").GetInt32());

        clock.Advance(TimeSpan.FromTicks(1));
        var expired = await Assert.ThrowsAsync<ToolException>(() => local.InvokeAsync(request, CancellationToken.None));
        Assert.Equal(missing.Code, expired.Code);
        Assert.Equal(missing.Message, expired.Message);
        Assert.Equal(6, Parse(await other.InvokeAsync(request, CancellationToken.None)).GetProperty("evaluatedPairCount").GetInt32());
    }

    [Fact]
    public async Task WireCatalogOffersReadOnlySchemaAndProgressiveProxyWithoutAnotherMetaTool()
    {
        using McpServerRuntime direct = CreateRuntime();
        await direct.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        JsonElement directTools = await ListTools(direct);
        Assert.Equal(61, directTools.GetArrayLength());
        var replay = Assert.Single(directTools.EnumerateArray(), x => x.GetProperty("name").GetString() == GetPairScreeningResultsTool.ToolName);
        Assert.True(replay.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.False(replay.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        JsonElement input = replay.GetProperty("inputSchema");
        Assert.False(input.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(3, input.GetProperty("properties").EnumerateObject().Count());
        JsonElement output = replay.GetProperty("outputSchema").GetProperty("properties");
        Assert.True(output.TryGetProperty("retainedCount", out _));
        Assert.True(output.TryGetProperty("originalIsTruncated", out _));
        Assert.True(output.TryGetProperty("hasMoreRetained", out _));

        var extra = await Call(direct, GetPairScreeningResultsTool.ToolName, """{"handleId":"pair_scr_000001","maxReturnedPairs":22}""");
        Assert.Equal(ToolErrorCodes.InvalidArgument, extra.GetProperty("code").GetString());

        using McpServerRuntime progressive = CreateRuntime(progressive: true);
        await progressive.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        JsonElement meta = await ListTools(progressive);
        Assert.Equal(new[] { "sa_invoke_tool", "sa_search_tools" },
            meta.EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToArray());
        JsonElement aliases = await Call(progressive, "sa_search_tools", """{"query":"pair_replay","profile":"pair-trading"}""");
        Assert.Contains(aliases.GetProperty("tools").EnumerateArray(), x => x.GetProperty("name").GetString() == GetPairScreeningResultsTool.ToolName);
        JsonElement missing = await Call(progressive, "sa_invoke_tool",
            """{"toolName":"sa_get_pair_screening_results","arguments":{"handleId":"pair_scr_000001"}}""");
        Assert.Equal(ToolErrorCodes.DataUnavailable, missing.GetProperty("code").GetString());
    }

    private static McpServerRuntime CreateRuntime(IReadOnlyStockAnalyzerGateway? gateway = null, bool progressive = false) =>
        McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))),
            new LogSink(new StringWriter(), quiet: true), gatewayWrapper: gateway is null ? null : _ => gateway,
            progressiveDiscovery: progressive);

    private static async Task<JsonElement> Call(McpServerRuntime runtime, string name, string arguments)
    {
        string rpc = McpTestSupport.CallMessage(61, name, arguments);
        return Parse((await runtime.Dispatcher.DispatchAsync(rpc, CancellationToken.None))!)
            .GetProperty("result").GetProperty("structuredContent");
    }

    private static async Task<JsonElement> ListTools(McpServerRuntime runtime) =>
        Parse((await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":62,"method":"tools/list"}""", CancellationToken.None))!)
            .GetProperty("result").GetProperty("tools");

    private static JsonElement Parse(string json)
    {
        using JsonDocument parsed = JsonDocument.Parse(json);
        return parsed.RootElement.Clone();
    }

    private static PairScreenResponse Stored(int retained, int evaluated)
    {
        var missing = HonestValue<double?>.Unassessed("SYNTHETIC_FIXTURE_NO_ESTIMATE");
        return new(new DateOnly(2025, 3, 3), 50, evaluated, evaluated, Math.Min(41, evaluated),
            Enumerable.Range(1, retained).Select(i => new PairScreenCandidate(
                PairCanonicalKey.Create("SYM0", $"SYM{i:00}"), CointegrationGateClassification.CointegratedStationary,
                HonestValue<double?>.Calculated(0.0123456789 + (i * 0.00001)), missing, missing, missing, missing, missing,
                HonestValue<string?>.Calculated("SYNTHETIC"))).ToImmutableArray(),
            evaluated > retained, null, ImmutableDictionary<string, int>.Empty, ["SYNTHETIC_STORED_WARNING"]);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _current = new(2025, 3, 3, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _current;
        internal void Advance(TimeSpan length) => _current += length;
    }
}
