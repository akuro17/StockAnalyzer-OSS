using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit.Abstractions;

namespace StockAnalyzer.Tests.McpServer;

public sealed class RegisteredResultPageTests(ITestOutputHelper output)
{
    private const string Page = "sa_get_result_page";
    private const string List = "sa_list_result_handles";

    [Theory]
    [InlineData("default", 64)]
    [InlineData("execution", 73)]
    [InlineData("core", 19)]
    [InlineData("progressive", 2)]
    public async Task PageHasExactlyOneNewReadOnlyRegistrationAndDefaultWireRemainsBelowBothBudgets(string mode, int expectedCount)
    {
        string emptyRoot = Path.Combine(Path.GetTempPath(), "oss-result-page-" + Guid.NewGuid().ToString("N"));
        bool progressive = mode == "progressive";
        bool core = mode == "core";
        using var runtime = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(emptyRoot), new LogSink(TextWriter.Null),
            enableExecution: mode == "execution", toolsets: core ? new[] { "core" } : null, progressiveDiscovery: progressive);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string wire = (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        using JsonDocument doc = JsonDocument.Parse(wire);
        JsonElement[] rows = doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(expectedCount, rows.Length);
        if (progressive)
        {
            Assert.DoesNotContain(rows, row => row.GetProperty("name").GetString() == Page);
            Assert.True(runtime.Tools.TryGetCallable(Page, out _));
            Assert.Equal(64, runtime.Tools.CallableTools.Count - rows.Length);
            using JsonDocument viaAlias = (await McpTestSupport.CallAsync(runtime.Dispatcher, "sa_search_tools",
                """{"query":"rank_paging"}"""))!;
            Assert.Contains(Page, ToolBody(viaAlias).GetRawText(), StringComparison.Ordinal);
            return;
        }

        JsonElement entry = Assert.Single(rows, row => row.GetProperty("name").GetString() == Page);
        Assert.True(entry.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.False(entry.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        Assert.False(entry.TryGetProperty("outputSchema", out _));
        Assert.True(runtime.Tools.TryGet(Page, out var registered));
        Assert.False(registered.Tool.IsHeavy);
        Assert.Equal(1000, entry.GetProperty("inputSchema").GetProperty("properties").GetProperty("limit").GetProperty("maximum").GetInt32());
        int bytes = Encoding.UTF8.GetByteCount(wire);
        int descriptionBytes = rows.Sum(row => Encoding.UTF8.GetByteCount(row.GetProperty("description").GetString()!));
        output.WriteLine($"{mode}: {rows.Length} domain entries, {bytes} wire bytes, {descriptionBytes} decoded UTF-8 description bytes");
        if (mode == "default")
        {
            JsonElement toolsElement = doc.RootElement.GetProperty("result").GetProperty("tools");
            McpTestSupport.AssertDirectCatalogWithinBudget(wire, toolsElement, mode);
            Assert.All(rows, row => Assert.All(row.GetProperty("description").GetString()!, ch => Assert.True(ch < 128)));
            Assert.Equal(new[] { "sa_get_candles", "sa_get_capabilities", "sa_get_pair_screening_results", "sa_list_tickers", "sa_project_price_path" },
                rows.Where(row => row.TryGetProperty("outputSchema", out _))
                    .Select(row => row.GetProperty("name").GetString()));
        }

        if (mode is "default" or "execution")
        {
            JsonElement listing = Assert.Single(rows, row => row.GetProperty("name").GetString() == List);
            output.WriteLine($"{mode} page {Sha256(entry.GetRawText())} list {Sha256(listing.GetRawText())} response {Sha256(wire)}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualScreenerRetainsSortBeyondInlineLimitAndPageWorksInBothResponseFormats(bool textOnly)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(20, "AAA", "BBB", "CCC");
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "AAA", Enumerable.Repeat(12m, 20).ToArray());
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "BBB", Enumerable.Repeat(12m, 20).ToArray());
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(fixture.DailyDirectory, "CCC", Enumerable.Repeat(6m, 20).ToArray());
        var config = new ConfigurationBuilder().AddInMemoryCollection(McpTestSupport.DataTreeConfiguration(fixture)).Build();
        using var runtime = McpServerComposition.Create(config, new LogSink(TextWriter.Null),
            responseFormat: textOnly ? McpResponseFormat.TextOnly : McpResponseFormat.Dual);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        const string args = """{"symbols":["CCC","BBB","AAA"],"conditionTree":{"left":{"price":"Close"},"comparison":"GreaterThan","right":0},"sortBy":{"price":"Close"},"sortDirection":"Descending","maxReturnedMatches":1,"storeResult":true}""";
        using JsonDocument screen = await CallAsync(runtime, "sa_run_screener", args);
        JsonElement result = ToolBody(screen);
        Assert.Equal("AAA", Assert.Single(result.GetProperty("matchedSymbols").EnumerateArray()).GetString());
        string id = result.GetProperty("resultId").GetString()!;

        using JsonDocument reply = await CallAsync(runtime, Page, $$"""{"resultId":"{{id}}","offset":1,"limit":2}""");
        Assert.Equal(!textOnly, McpTestSupport.Result(reply).TryGetProperty("structuredContent", out _));
        JsonElement saved = ToolBody(reply);
        Assert.Equal(3, saved.GetProperty("totalCount").GetInt32());
        Assert.True(saved.GetProperty("rowsAvailable").GetBoolean());
        Assert.True(saved.GetProperty("hasSortValues").GetBoolean());
        Assert.Equal("BBB", saved.GetProperty("rows")[0].GetProperty("symbol").GetString());
        Assert.Equal(2, saved.GetProperty("rows")[0].GetProperty("rank").GetInt32());
        Assert.Equal(12m, saved.GetProperty("rows")[0].GetProperty("sortValue").GetDecimal());
        Assert.Equal("CCC", saved.GetProperty("rows")[1].GetProperty("symbol").GetString());
        Assert.Equal(6m, saved.GetProperty("rows")[1].GetProperty("sortValue").GetDecimal());
        Assert.False(saved.GetProperty("hasMore").GetBoolean());
    }

    [Theory]
    [InlineData("""{"resultId":"absent","limit":1001}""", "LIMIT_EXCEEDED", "limit")]
    [InlineData("""{"resultId":"absent","limit":0}""", "INVALID_ARGUMENT", "limit")]
    [InlineData("""{"resultId":"absent","offset":-1}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"resultId":"absent","offset":9223372036854775808}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"resultId":"absent","offset":0.1}""", "INVALID_ARGUMENT", "offset")]
    [InlineData("""{"resultId":null}""", "INVALID_ARGUMENT", "resultId")]
    [InlineData("""{"resultId":"absent"}""", "INVALID_ARGUMENT", "resultId")]
    public async Task DispatcherPreservesTypedErrorsAndValidatesArgumentsBeforeLookup(string args, string code, string param)
    {
        string emptyRoot = Path.Combine(Path.GetTempPath(), "oss-result-page-" + Guid.NewGuid().ToString("N"));
        using var runtime = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(emptyRoot), new LogSink(TextWriter.Null));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using JsonDocument response = await CallAsync(runtime, Page, args);
        Assert.Equal(code, McpTestSupport.ErrorCodeOf(response));
        Assert.Equal(param, McpTestSupport.Structured(response).GetProperty("param").GetString());
    }

    private static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static async Task<JsonDocument> CallAsync(McpServerRuntime runtime, string tool, string args)
        => (await McpTestSupport.CallAsync(runtime.Dispatcher, tool, args))!;

    private static JsonElement ToolBody(JsonDocument response)
    {
        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Result(response).GetRawText());
        JsonElement result = McpTestSupport.Result(response);
        if (result.TryGetProperty("structuredContent", out JsonElement structured))
        {
            return structured;
        }

        using JsonDocument body = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        return body.RootElement.Clone();
    }
}
