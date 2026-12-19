using System.Text.Json;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.Tests.McpServer;

public sealed class UnregisteredResultPageTests
{
    [Fact]
    public async Task AbsoluteSavedPositionsKeepSortedTiesNullAndZeroAndDoNotRefreshTheHandle()
    {
        var store = new McpResultHandleStore();
        string id = Capture(store, ["A", "B", "C", "D"], new() { ["A"] = 7m, ["B"] = 7m, ["C"] = 0m, ["D"] = null });
        string other = store.Store("sa_filter_tickers", ["OTHER"]).ResultId;
        var tool = new GetResultPageTool(store, new McpLimits { MaxReturnedMatches = 2 });
        using JsonDocument first = await CallAsync(tool, $$"""{"resultId":"{{id}}"}""");
        JsonElement a = first.RootElement;
        Assert.Equal(4, a.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, a.GetProperty("limit").GetInt32());
        Assert.True(a.GetProperty("rowsAvailable").GetBoolean());
        Assert.True(a.GetProperty("hasSortValues").GetBoolean());
        Assert.Equal(2, a.GetProperty("nextOffset").GetInt32());
        Assert.True(a.GetProperty("hasMore").GetBoolean());
        Assert.Equal("A", a.GetProperty("rows")[0].GetProperty("symbol").GetString());
        Assert.Equal("B", a.GetProperty("rows")[1].GetProperty("symbol").GetString());
        Assert.All(a.GetProperty("rows").EnumerateArray(), row => Assert.Equal(7m, row.GetProperty("sortValue").GetDecimal()));

        using JsonDocument second = await CallAsync(tool, $$"""{"resultId":"{{id}}","offset":2,"limit":1000}""");
        JsonElement b = second.RootElement;
        Assert.Equal(3, b.GetProperty("rows")[0].GetProperty("rank").GetInt32());
        Assert.Equal(0m, b.GetProperty("rows")[0].GetProperty("sortValue").GetDecimal());
        Assert.Equal(4, b.GetProperty("rows")[1].GetProperty("rank").GetInt32());
        Assert.Equal(JsonValueKind.Null, b.GetProperty("rows")[1].GetProperty("sortValue").ValueKind);
        Assert.False(b.GetProperty("hasMore").GetBoolean());
        Assert.Equal(JsonValueKind.Null, b.GetProperty("nextOffset").ValueKind);
        using JsonDocument repeated = await CallAsync(tool, $$"""{"resultId":"{{id}}"}""");
        Assert.Equal(a.GetRawText(), repeated.RootElement.GetRawText());
        Assert.Equal(new[] { other, id }, store.SnapshotMostRecentFirst().Select(x => x.ResultId));
    }

    [Fact]
    public async Task SymbolOnlyEmptyAndUnsortedResultsRemainDistinguishable()
    {
        var store = new McpResultHandleStore();
        string c = Capture(store, []);
        string b = Capture(store, ["Z", "A"]);
        string a = store.Store("sa_filter_tickers", ["Q"]).ResultId;
        var tool = new GetResultPageTool(store, new McpLimits());
        using JsonDocument only = await CallAsync(tool, $$"""{"resultId":"{{a}}"}""");
        Assert.False(only.RootElement.GetProperty("rowsAvailable").GetBoolean());
        Assert.False(only.RootElement.TryGetProperty("hasSortValues", out _));
        Assert.False(only.RootElement.GetProperty("rows")[0].TryGetProperty("sortValue", out _));
        using JsonDocument unsorted = await CallAsync(tool, $$"""{"resultId":"{{b}}","offset":1}""");
        Assert.True(unsorted.RootElement.GetProperty("rowsAvailable").GetBoolean());
        Assert.False(unsorted.RootElement.GetProperty("hasSortValues").GetBoolean());
        Assert.Equal(2, unsorted.RootElement.GetProperty("rows")[0].GetProperty("rank").GetInt32());
        Assert.Equal("A", unsorted.RootElement.GetProperty("rows")[0].GetProperty("symbol").GetString());
        Assert.False(unsorted.RootElement.GetProperty("rows")[0].TryGetProperty("sortValue", out _));
        using JsonDocument empty = await CallAsync(tool, $$"""{"resultId":"{{c}}","offset":9223372036854775807}""");
        Assert.True(empty.RootElement.GetProperty("rowsAvailable").GetBoolean());
        Assert.Equal(0, empty.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(long.MaxValue, empty.RootElement.GetProperty("offset").GetInt64());
        Assert.Empty(empty.RootElement.GetProperty("rows").EnumerateArray());
        Assert.False(empty.RootElement.GetProperty("hasMore").GetBoolean());
        Assert.Equal(JsonValueKind.Null, empty.RootElement.GetProperty("nextOffset").ValueKind);

        using JsonDocument listing = await CallAsync(new ListResultHandlesTool(store), "{}");
        JsonElement[] listed = listing.RootElement.GetProperty("handles").EnumerateArray().ToArray();
        Assert.Equal(new[] { a, b, c }, listed.Select(x => x.GetProperty("resultId").GetString()));
        Assert.Equal(new[] { false, true, true }, listed.Select(x => x.GetProperty("rowsAvailable").GetBoolean()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(200)]
    [InlineData(1000)]
    public async Task DefaultPageSizeIsTheConfiguredValueAndExplicitPageMayReach1000(int configured)
    {
        var store = new McpResultHandleStore();
        string id = Capture(store, Enumerable.Range(0, 1001).Select(i => FormattableString.Invariant($"T{i:D4}")).ToArray());
        var tool = new GetResultPageTool(store, new McpLimits { MaxReturnedMatches = configured });
        using JsonDocument page = await CallAsync(tool, $$"""{"resultId":"{{id}}","offset":null,"limit":null}""");
        Assert.Equal(configured, page.RootElement.GetProperty("limit").GetInt32());
        Assert.Equal(configured, page.RootElement.GetProperty("rows").GetArrayLength());
        using JsonDocument max = await CallAsync(tool, $$"""{"resultId":"{{id}}","limit":1000}""");
        Assert.Equal(1000, max.RootElement.GetProperty("rows").GetArrayLength());
        Assert.Equal(1000, max.RootElement.GetProperty("nextOffset").GetInt32());
        using JsonDocument terminal = await CallAsync(tool, $$"""{"resultId":"{{id}}","offset":1001,"limit":1}""");
        Assert.False(terminal.RootElement.GetProperty("hasMore").GetBoolean());
        Assert.Empty(terminal.RootElement.GetProperty("rows").EnumerateArray());

        var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(tool, $$"""{"resultId":"{{id}}","limit":1001}"""));
        Assert.Equal(ToolErrorCodes.LimitExceeded, error.Code);
        Assert.Equal("limit", error.Parameter);
        error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(tool, """{"resultId":"res_absent"}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
        Assert.Equal("resultId", error.Parameter);
    }

    private static string Capture(McpResultHandleStore store, IReadOnlyList<string> symbols, Dictionary<string, decimal?>? scores = null)
    {
        var staged = store.Prepare("sa_run_screener", symbols, captureRows: true, scores, inputResultId: null);
        Assert.Equal(ResultHandlePublication.Published, staged.TryPublish(CancellationToken.None));
        return staged.Entry.ResultId;
    }

    private static async Task<JsonDocument> CallAsync(IMcpTool tool, string json)
    {
        using JsonDocument args = JsonDocument.Parse(json);
        return JsonDocument.Parse(await tool.InvokeAsync(args.RootElement, CancellationToken.None));
    }
}
