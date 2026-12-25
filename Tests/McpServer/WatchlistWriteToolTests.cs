using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class WatchlistWriteToolTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create();
    private readonly List<McpServerRuntime> _runtimes = new();
    private readonly string _path;
    private const string Original = """{"WatchlistProfiles":[],"future":{"exact":123456789.123456789123456789}}""";

    public WatchlistWriteToolTests()
    {
        _path = Path.Combine(_fixture.Root, LayoutConstants.DefaultWorkspaceFileName);
        File.WriteAllText(_path, Original);
        File.WriteAllText(_fixture.TickerListPath, """["AAPL","BRK-B"]""");
    }

    public void Dispose()
    {
        foreach (var runtime in _runtimes) runtime.Dispose();
        _fixture.Dispose();
    }

    private async Task<McpMessageDispatcher> Start(bool enabled = true, bool progressive = false, int? tokens = null, bool discussion = false)
    {
        var values = McpTestSupport.DataTreeConfiguration(_fixture);
        if (tokens.HasValue) values["AiIntegration:MaxResponseTokens"] = tokens.ToString();
        var runtime = McpServerComposition.Create(new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(TextWriter.Null), workspaceSource: new FileReadOnlyWorkspaceSource(_path),
            enableWatchlistWrite: enabled, progressiveDiscovery: progressive,
            enableDiscussion: discussion, toolsets: discussion ? ["technical"] : null,
            watchlistStore: new WatchlistWorkspaceStore(_path, NullLogger<WatchlistWorkspaceStore>.Instance));
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    private async Task Bootstrap()
    {
        using var gui = await WorkspaceWriteLease.StartGuiAsync(_path, true);
    }

    private static async Task<JsonElement> Call(McpMessageDispatcher dispatcher, string tool, object args, string error = null)
    {
        using var response = await McpTestSupport.CallAsync(dispatcher, tool, JsonSerializer.Serialize(args));
        if (error != null) Assert.Equal(error, McpTestSupport.ErrorCodeOf(response));
        else Assert.False(McpTestSupport.IsError(response), response.RootElement.ToString());
        return McpTestSupport.Structured(response).Clone();
    }

    [Fact]
    public async Task OptInAndPreviewNeverRequireInitializationOrExclusiveAccess()
    {
        Assert.False(McpCommandLine.Parse([]).EnableWatchlistWrite);
        Assert.True(McpCommandLine.Parse(["--enable-watchlist-write"]).EnableWatchlistWrite);
        await Start(false);
        Assert.DoesNotContain(_runtimes.Last().Tools.CallableTools, t => t.Tool is IWatchlistWriteTool);
        var d = await Start();
        Assert.Equal(3, _runtimes.Last().Tools.Tools.Count(t => t.Tool is IWatchlistWriteTool and IMcpStagedResultTool));
        var args = new { name = "Tech", dryRun = true, tickers = new[] { "AAPL" } };
        var before = _fixture.Snapshot();
        var preview = await Call(d, WatchlistWriteTool.Create, args);
        Assert.Equal("INITIALIZE_GUI_ONCE", preview.GetProperty("warnings")[0].GetString());
        await Call(d, WatchlistWriteTool.Create, new { name = "Tech" }, "DATA_UNAVAILABLE");
        Assert.Equal(before, _fixture.Snapshot());
        using var gui = await WorkspaceWriteLease.StartGuiAsync(_path, true);
        preview = await Call(d, WatchlistWriteTool.Create, args);
        Assert.True(preview.GetProperty("requiresGuiClosedForWrite").GetBoolean());
        Assert.Equal("preview", preview.GetProperty("outcome").GetString());
        Assert.Equal(Original, File.ReadAllText(_path));
    }

    [Fact]
    public async Task RoundTripThroughGroupReadersAndIdempotentReplay()
    {
        await Bootstrap();
        var tickers = Enumerable.Range(0,25).Select(i => $"T{i:D3}").ToArray();
        File.WriteAllText(_fixture.TickerListPath, JsonSerializer.Serialize(tickers));
        var d = await Start();
        var args = new { name = " Tech ", tickers };
        var result = await Call(d, WatchlistWriteTool.Create, args);
        Assert.True(result.GetProperty("created").GetBoolean());
        Assert.Equal(Original, File.ReadAllText(_path + LayoutConstants.BackupWorkspaceExtension));
        Assert.Contains("123456789.123456789123456789", File.ReadAllText(_path));
        var groupId = result.GetProperty("watchlistId").GetString();
        foreach (var reader in new[] { d, await Start() })
        {
            var groups = await Call(reader, "sa_list_ticker_groups", new { });
            var group = groups.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("id").GetString() == groupId);
            Assert.Equal(25, group.GetProperty("memberCount").GetInt32());
            Assert.Equal(0, group.GetProperty("unregisteredMemberCount").GetInt32());
            var list = await Call(reader, "sa_list_tickers", new { groupId });
            Assert.Equal(tickers, list.GetProperty("tickers").EnumerateArray().Select(s => s.GetProperty("symbol").GetString()));
        }
        var before = _fixture.Snapshot();
        Assert.Equal("nameConflict", (await Call(d, WatchlistWriteTool.Create, args)).GetProperty("outcome").GetString());
        Assert.Equal("unchanged", (await Call(d, WatchlistWriteTool.Create,
            new { name = "TECH", tickers, onNameConflict = "reuse" })).GetProperty("outcome").GetString());
        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task ProjectedRowsDoNotChangeAtomicOrBestEffortCounts()
    {
        await Bootstrap();
        var d = await Start();
        string[] tickers = ["aapl","AAPL","ZZZ","zzz"," ","USR-X"];
        var result = await Call(d, WatchlistWriteTool.Create, new { name = "Mixed", tickers, itemsMode = "errorsOnly" });
        Assert.Equal("rejected", result.GetProperty("outcome").GetString());
        Assert.Equal(new[] {2,4,5}, result.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("index").GetInt32()));
        Assert.Equal(6, result.GetProperty("counts").EnumerateObject().Where(p => p.Name != "requested").Sum(p => p.Value.GetInt32()));
        Assert.Equal(Original, File.ReadAllText(_path));
        result = await Call(d, WatchlistWriteTool.Create, new { name = "Mixed", tickers, mode = "bestEffort", allowUnregistered = true });
        Assert.Equal(2, result.GetProperty("memberCountAfter").GetInt32());
        Assert.Equal(1, result.GetProperty("unregisteredMemberCountAfter").GetInt32());
        var watchlistId = result.GetProperty("watchlistId").GetString();
        result = await Call(d, WatchlistWriteTool.Add, new { watchlistId, tickers = new[] { "brk.b","BRK-B" }, itemsMode = "summaryOnly" });
        Assert.Empty(result.GetProperty("items").EnumerateArray());
        Assert.Equal(3, result.GetProperty("memberCountAfter").GetInt32());
        var remove = new { name = "Mixed", tickers = new[] { "ZZZ","zzz","MSFT" } };
        result = await Call(d, WatchlistWriteTool.Remove, remove);
        Assert.Equal(2, result.GetProperty("memberCountAfter").GetInt32());
        Assert.Equal(0, result.GetProperty("unregisteredMemberCountAfter").GetInt32());
        Assert.Equal(1, result.GetProperty("counts").GetProperty("missingSkipped").GetInt32());
        File.Delete(_fixture.TickerListPath);
        await Call(d, WatchlistWriteTool.Remove, remove, "DATA_UNAVAILABLE");
    }

    [Fact]
    public async Task ReuseComparesChannelsAndRetainsOriginalColorAndUnknownFields()
    {
        await Bootstrap();
        var id = Guid.NewGuid();
        string original = $$"""{"WatchlistProfiles":[{"Id":"{{id}}","Name":"Tech","Color":"#808080","Items":[],"extra":42}]}""";
        File.WriteAllText(_path, original);
        var d = await Start();
        await Call(d, WatchlistWriteTool.Create, new { name = "Tech", color = "#80808080", onNameConflict = "reuse" }, "CONFLICT");
        await Call(d, WatchlistWriteTool.Create, new { name = "Tech", color = "#FF808080", onNameConflict = "reuse", tickers = new[] { "AAPL" } });
        Assert.Contains("\"Color\":\"#808080\"", File.ReadAllText(_path));
        Assert.Contains("\"extra\":42", File.ReadAllText(_path));
    }

    [Theory]
    [InlineData("all", 2264)]
    [InlineData("errorsOnly", 2264)]
    [InlineData("summaryOnly", 2264)]
    [InlineData("summaryOnly", 5000)]
    [InlineData("summaryOnly", 5001)]
    public async Task StrictTokenBudgetAppliesBeforeCommit(string itemsMode, int count)
    {
        await Bootstrap();
        var tickers = Enumerable.Range(0,count).Select(i => $"W{i:D5}").ToArray();
        File.WriteAllText(_fixture.TickerListPath, JsonSerializer.Serialize(tickers));
        var d = await Start(tokens: 24576);
        var args = new { name = "Bulk", tickers, itemsMode };
        if (itemsMode == "all")
        {
            await Call(d, WatchlistWriteTool.Create, args, "LIMIT_EXCEEDED");
            Assert.Equal(Original, File.ReadAllText(_path));
            Assert.False(File.Exists(_path + LayoutConstants.BackupWorkspaceExtension));
            d = await Start();
        }
        var result = await Call(d, WatchlistWriteTool.Create, args);
        Assert.Equal(count, result.GetProperty("memberCountAfter").GetInt32());
        Assert.Equal(count > 5000 ? 1 : 0, result.GetProperty("warnings").GetArrayLength());
        Assert.Equal(itemsMode == "all" ? count : 0, result.GetProperty("items").GetArrayLength());
        if (count == 2264 && itemsMode == "summaryOnly")
        {
            var groupId = result.GetProperty("watchlistId").GetString();
            var actual = new List<string>();
            while (actual.Count < count)
            {
                var page = await Call(d, "sa_list_tickers", new { groupId, offset = actual.Count, limit = 250 });
                var symbols = page.GetProperty("tickers").EnumerateArray().Select(t => t.GetProperty("symbol").GetString()).ToArray();
                Assert.NotEmpty(symbols);
                actual.AddRange(symbols);
            }
            Assert.Equal(tickers, actual);
            var remove = new { watchlistId = groupId, tickers, itemsMode };
            var emptied = await Call(d, WatchlistWriteTool.Remove, remove);
            Assert.Equal(0, emptied.GetProperty("memberCountAfter").GetInt32());
            var restored = await Call(d, WatchlistWriteTool.Add, remove);
            Assert.Equal(count, restored.GetProperty("memberCountAfter").GetInt32());
        }
    }

    [Theory]
    [InlineData("""{"name":"A","itemsMode":null}""")]
    [InlineData("""{"name":"A","itemsMode":"auto"}""")]
    [InlineData("""{"name":"A","color":"#112233"}""")]
    [InlineData("""{"name":"A","tickers":[null]}""")]
    [InlineData("""{"name":"A","tickers":[-1]}""")]
    [InlineData("""{"name":"A","responseFormat":"text-only"}""")]
    [InlineData("""{"name":"A","name":"B"}""")]
    [InlineData("""{"name":" "}""")]
    public async Task InvalidInputPrecedesStorage(string json)
    {
        using var response = await McpTestSupport.CallAsync(await Start(), WatchlistWriteTool.Create, json);
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(response));
    }

    [Fact]
    public async Task AmbiguousNamesRequireIdAndSpecialProfilesAreExcluded()
    {
        await Bootstrap();
        var first = Guid.NewGuid();
        var portfolio = Guid.NewGuid();
        var series = Guid.NewGuid();
        var profiles = new[]
        {
            new { Id = first, Name = "Same", IsPortfolio = false, IsUserSeriesList = false, Color = "#123456", Items = Array.Empty<string>() },
            new { Id = Guid.NewGuid(), Name = "SAME", IsPortfolio = false, IsUserSeriesList = false, Color = "#123456", Items = Array.Empty<string>() },
            new { Id = portfolio, Name = "P", IsPortfolio = true, IsUserSeriesList = false, Color = "#123456", Items = Array.Empty<string>() },
            new { Id = series, Name = "S", IsPortfolio = false, IsUserSeriesList = true, Color = "#123456", Items = Array.Empty<string>() }
        };
        File.WriteAllText(_path, JsonSerializer.Serialize(new { WatchlistProfiles = profiles, SelectedWatchlistId = first }));
        var d = await Start();
        string[] tickers = ["AAPL"];
        await Call(d, WatchlistWriteTool.Create, new { name = "same", onNameConflict = "reuse" }, "CONFLICT");
        await Call(d, WatchlistWriteTool.Add, new { name = "Same", tickers }, "CONFLICT");
        await Call(d, WatchlistWriteTool.Remove, new { watchlistId = portfolio, tickers }, "INVALID_ARGUMENT");
        await Call(d, WatchlistWriteTool.Add, new { watchlistId = series, tickers }, "INVALID_ARGUMENT");
        await Call(d, WatchlistWriteTool.Add, new { name = "P", tickers }, "INVALID_ARGUMENT");
        await Call(d, WatchlistWriteTool.Add, new { watchlistId = Guid.NewGuid(), tickers }, "GROUP_NOT_FOUND");
        await Call(d, WatchlistWriteTool.Add, new { watchlistId = first, name = "Same", tickers }, "INVALID_ARGUMENT");
        await Call(d, WatchlistWriteTool.Add, new { watchlistId = first, tickers });
        using var saved = JsonDocument.Parse(File.ReadAllText(_path));
        Assert.Equal(first, saved.RootElement.GetProperty("SelectedWatchlistId").GetGuid());
        var actual = saved.RootElement.GetProperty("WatchlistProfiles");
        for (int i = 1; i < profiles.Length; i++)
            Assert.Equal(JsonSerializer.Serialize(profiles[i]), actual[i].GetRawText());
    }

    [Fact]
    public async Task NameBoundsAndEmptyCreateAreExplicit()
    {
        await Bootstrap();
        var d = await Start();
        string valid = new('x', 64);
        await Call(d, WatchlistWriteTool.Create, new { name = valid + "x" }, "INVALID_ARGUMENT");
        var created = await Call(d, WatchlistWriteTool.Create, new { name = " " + valid, tickers = Array.Empty<string>() });
        Assert.True(created.GetProperty("created").GetBoolean());
        await Call(d, WatchlistWriteTool.Add, new { name = valid, tickers = Array.Empty<string>() }, "INVALID_ARGUMENT");
        await Call(d, WatchlistWriteTool.Remove, new { name = valid, tickers = Array.Empty<string>() }, "INVALID_ARGUMENT");
    }

    [Fact]
    public async Task ShortBatchesPartitionEveryInputAndPreviewMatchesLivePlan()
    {
        await Bootstrap();
        var d = await Start();
        string[] alphabet = ["brk.b", "BRK-B", "UNKNOWN", " "];
        IEnumerable<string[]> Vectors(int length) => length == 0 ? new[] { Array.Empty<string>() } :
            Vectors(length - 1).SelectMany(v => alphabet.Select(a => v.Append(a).ToArray()));

        foreach (string mode in new[] { "atomic", "bestEffort" })
        foreach (var tickers in Enumerable.Range(0, 4).SelectMany(Vectors))
        {
            File.WriteAllText(_path, Original);
            var preview = await Call(d, WatchlistWriteTool.Create, new { name = "X", tickers, mode, dryRun = true });
            Assert.Equal(Original, File.ReadAllText(_path));
            var live = await Call(d, WatchlistWriteTool.Create, new { name = "X", tickers, mode });
            Assert.Equal(preview.GetProperty("items").GetRawText(), live.GetProperty("items").GetRawText());
            var counts = live.GetProperty("counts");
            Assert.Equal(preview.GetProperty("counts").GetRawText(), counts.GetRawText());
            Assert.Equal(tickers.Length, counts.EnumerateObject().Where(p => p.Name != "requested").Sum(p => p.Value.GetInt32()));
            Assert.Equal(tickers.Length, live.GetProperty("items").GetArrayLength());
            if (!live.GetProperty("committed").GetBoolean()) Assert.Equal(Original, File.ReadAllText(_path));
        }
    }

    [Fact]
    public async Task EnabledToolsSurviveTechnicalFilterButCannotBeAttached()
    {
        var dispatcher = await Start(discussion: true);
        var sessionId = (await Call(dispatcher, "sa_discussion_create", new { title = "Review" })).GetProperty("sessionId").GetString();
        var participantToken = (await Call(dispatcher, "sa_discussion_join", new { sessionId, displayName = "Tester" }))
            .GetProperty("participantToken").GetString();
        var writes = _runtimes.Last().Tools.Tools.Where(t => t.Tool is IWatchlistWriteTool).ToArray();
        Assert.Equal(3, writes.Length);
        foreach (var write in writes)
        {
            Assert.False(write.Tool.IsReadOnly);
            Assert.Equal(write.Tool.Name == WatchlistWriteTool.Remove, write.Tool.IsDestructive);
            Assert.Contains("itemsMode", write.Tool.CompactUsageHint);
            Assert.Contains("outer sa_invoke_action", write.Tool.CompactUsageHint);
            var rejected = await Call(dispatcher, "sa_discussion_attach_analysis",
                new { sessionId, participantToken, tool = write.Tool.Name }, "INVALID_ARGUMENT");
            Assert.DoesNotContain(write.Tool.Name, rejected.GetProperty("hint").GetString());
        }
    }

    [Fact]
    public async Task ErrorsOnlyCannotSilentlyTruncateAnOversizedRejection()
    {
        await Bootstrap();
        var dispatcher = await Start(tokens: 24576);
        var tickers = Enumerable.Range(0, 2264).Select(i => $"ZZ{i:D4}").ToArray();
        await Call(dispatcher, WatchlistWriteTool.Create,
            new { name = "Unknown", tickers, itemsMode = "errorsOnly" }, "LIMIT_EXCEEDED");
        var rejected = await Call(dispatcher, WatchlistWriteTool.Create,
            new { name = "Unknown", tickers, itemsMode = "summaryOnly" });
        Assert.Equal(tickers.Length, rejected.GetProperty("counts").GetProperty("unregisteredRejected").GetInt32());
        Assert.Equal(Original, File.ReadAllText(_path));
    }

    [Fact]
    public async Task ProgressiveUsesOnlyActionProxyAndHonorsOuterTextOnly()
    {
        await Bootstrap();
        var d = await Start(progressive: true);
        var args = new { toolName = WatchlistWriteTool.Create, arguments = new { name = "Demo", itemsMode = "summaryOnly" }, responseFormat = "text-only" };
        using var denied = await McpTestSupport.CallAsync(d, "sa_invoke_tool", JsonSerializer.Serialize(args));
        Assert.True(McpTestSupport.IsError(denied));
        using var result = await McpTestSupport.CallAsync(d, "sa_invoke_action", JsonSerializer.Serialize(args));
        Assert.False(McpTestSupport.IsError(result));
        Assert.False(McpTestSupport.Result(result).TryGetProperty("structuredContent", out _));
        Assert.Contains("Demo", File.ReadAllText(_path));
    }
}
