using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class DrawingsWriteToolsTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(60, "7203.T", "MSFT");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_drawings_write_mcp_" + Guid.NewGuid().ToString("N"));

    public DrawingsWriteToolsTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        _fixture.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private IConfiguration CreateConfig()
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new[]
            {
                new KeyValuePair<string, string?>("MarketDataSettings:DailyDataPath", _fixture.Settings.DailyDataPath),
                new KeyValuePair<string, string?>("MarketDataSettings:WeeklyDataPath", _fixture.Settings.WeeklyDataPath),
                new KeyValuePair<string, string?>("MarketDataSettings:MonthlyDataPath", _fixture.Settings.MonthlyDataPath),
                new KeyValuePair<string, string?>("MarketDataSettings:MetadataPath", _fixture.Settings.MetadataPath),
                new KeyValuePair<string, string?>("MarketDataSettings:TickerListPath", _fixture.Settings.TickerListPath),
            })
            .Build();

    [Fact]
    public async Task ToolsAreAbsentByDefault_AndWithinBudgetWhenEnabled()
    {
        using McpServerRuntime disabled = McpServerComposition.Create(
            CreateConfig(),
            new LogSink(TextWriter.Null),
            enableDrawingsWrite: false,
            aiDrawingsDirectory: Path.Combine(_root, "AI"));
        await disabled.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string disabledJson = (await disabled.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        using (JsonDocument doc = JsonDocument.Parse(disabledJson))
        {
            string[] names = doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                .Select(t => t.GetProperty("name").GetString()!).ToArray();
            Assert.DoesNotContain(MutateAiDrawingsTool.ToolName, names);
            Assert.DoesNotContain(GetAiDrawingsTool.ToolName, names);
        }

        using McpServerRuntime enabled = McpServerComposition.Create(
            CreateConfig(),
            new LogSink(TextWriter.Null),
            enableDrawingsWrite: true,
            aiDrawingsDirectory: Path.Combine(_root, "AI"));
        await enabled.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string enabledJson = (await enabled.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        using (JsonDocument doc = JsonDocument.Parse(enabledJson))
        {
            JsonElement tools = doc.RootElement.GetProperty("result").GetProperty("tools");
            string[] names = tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
            Assert.Contains(MutateAiDrawingsTool.ToolName, names);
            Assert.Contains(GetAiDrawingsTool.ToolName, names);
            McpTestSupport.AssertDirectCatalogWithinBudget(enabledJson, tools, "enable-drawings-write");
        }

        // ProgressiveDiscovery must treat sa_mutate_ai_drawings as an action (isReadOnly: false), not read-only.
        using McpServerRuntime progressive = McpServerComposition.Create(
            CreateConfig(),
            new LogSink(TextWriter.Null),
            enableDrawingsWrite: true,
            progressiveDiscovery: true,
            aiDrawingsDirectory: Path.Combine(_root, "AI"));
        await progressive.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using JsonDocument searchRes = (await McpTestSupport.CallAsync(
            progressive.Dispatcher,
            "sa_search_tools",
            """{"toolNames":["sa_mutate_ai_drawings","sa_get_ai_drawings"]}"""))!;
        JsonElement searchedTools = McpTestSupport.Structured(searchRes).GetProperty("tools");
        JsonElement mutateMeta = searchedTools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == MutateAiDrawingsTool.ToolName);
        JsonElement getMeta = searchedTools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == GetAiDrawingsTool.ToolName);
        Assert.False(mutateMeta.GetProperty("isReadOnly").GetBoolean());
        Assert.True(getMeta.GetProperty("isReadOnly").GetBoolean());

        using JsonDocument readOnlyInvoke = (await McpTestSupport.CallAsync(
            progressive.Dispatcher,
            "sa_invoke_tool",
            """{"toolName":"sa_mutate_ai_drawings","arguments":{}}"""))!;
        Assert.True(McpTestSupport.IsError(readOnlyInvoke));
    }

    [Theory]
    [InlineData("VectorPath","path","{\"domain\":\"NormalizedViewport\",\"commands\":[{\"kind\":\"MoveTo\",\"point\":{\"domain\":\"NormalizedViewport\",\"x\":0.2,\"y\":0.8}},{\"kind\":\"LineTo\",\"point\":{\"domain\":\"NormalizedViewport\",\"x\":0.4,\"y\":0.5}}]}")]
    [InlineData("Freehand","freehand","{\"points\":[{\"kind\":\"LogicalIndex\",\"xValue\":1,\"price\":2},{\"kind\":\"LogicalIndex\",\"xValue\":2,\"price\":3}]}")]
    [InlineData("Text","text","{\"position\":{\"kind\":\"UtcTime\",\"utcTime\":\"2026-01-03T00:00:00Z\",\"price\":2},\"text\":\"測定\",\"style\":{\"alignment\":\"Center\"}}")]
    public async Task DeclarationWire_OriginalControlsByOptIn_RejectsAmbiguousInput(string type,string key,string source)
    {
        using var runtime = McpServerComposition.Create(CreateConfig(),new LogSink(TextWriter.Null),enableDrawingsWrite:true,aiDrawingsDirectory:Path.Combine(_root,"AI"));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage,CancellationToken.None);
        var id = Guid.NewGuid();
        var args = new Dictionary<string,object?> { ["kind"]="create",["objectId"]=id,["typeName"]=type,
            ["evidence"]=new {createdBy="test",reason="original",asOfDate="2026-01-01"},[key]=JsonSerializer.Deserialize<JsonElement>(source) };
        async Task<JsonDocument> Mutate(long rev) => (await McpTestSupport.CallAsync(runtime.Dispatcher,MutateAiDrawingsTool.ToolName,
            JsonSerializer.Serialize(new {symbol="MSFT",timeFrame="D1",expectedRevision=rev,operations=new[]{args}})))!;
        using var created = await Mutate(0);
        Assert.False(McpTestSupport.IsError(created),created.RootElement.ToString());
        async Task<JsonDocument> Get(string opt) => (await McpTestSupport.CallAsync(runtime.Dispatcher,GetAiDrawingsTool.ToolName,
            "{\"symbol\":\"MSFT\",\"timeFrame\":\"D1\""+opt+"}"))!;
        using var absent = await Get(""); using var off = await Get(",\"includeDeclarations\":false");
        var baseline=McpTestSupport.Structured(absent); Assert.Equal(baseline.GetRawText(),McpTestSupport.Structured(off).GetRawText());
        Assert.False(baseline.GetProperty("objects")[0].TryGetProperty(key,out _));
        using var on=await Get(",\"includeDeclarations\":true");var record=McpTestSupport.Structured(on).GetProperty("objects")[0];
        Assert.Equal(JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(source)),JsonSerializer.Serialize(record.GetProperty(key)));
        Assert.Equal(key=="text",record.GetProperty("evidence").GetProperty("isRetrospective").GetBoolean());
        var files=Directory.GetFiles(Path.Combine(_root,"AI"),"*",SearchOption.AllDirectories).Where(f=>f.EndsWith(".json") || f.EndsWith(".jsonl")).ToDictionary(f=>f,File.ReadAllBytes);
        args["kind"]="update"; args["points"]=Array.Empty<object>(); using var mixed=await Mutate(1);Assert.True(McpTestSupport.IsError(mixed));
        args.Remove("points");args["typeName"]=type=="Text"?"Freehand":"Text";using var wrong=await Mutate(1);Assert.True(McpTestSupport.IsError(wrong));
        foreach(var f in files) Assert.Equal(f.Value,File.ReadAllBytes(f.Key));
    }

    [Fact]
    public async Task MutateAndGetAiDrawings_IsolatesStorage_EnforcesOwnerAndCalculatesCausalValues()
    {
        string userDrawingsDir = Path.Combine(_root, "UserDrawings");
        Directory.CreateDirectory(userDrawingsDir);
        string userFile = Path.Combine(userDrawingsDir, "MSFT.Daily.json");
        await File.WriteAllTextAsync(userFile, "{\"version\":2,\"untouched\":true}");
        string beforeUser = await File.ReadAllTextAsync(userFile);

        using McpServerRuntime runtime = McpServerComposition.Create(
            CreateConfig(),
            new LogSink(TextWriter.Null),
            enableDrawingsWrite: true,
            aiDrawingsDirectory: Path.Combine(_root, "AI"));
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);

        using JsonDocument candlesDoc = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            "sa_get_candles",
            """{"symbol":"MSFT","timeFrame":"D1","count":10}"""))!;
        JsonElement bars = McpTestSupport.Structured(candlesDoc).GetProperty("candles");
        string anchorDate = bars[2].GetProperty("timestamp").GetString()![..10];
        string asOfDate = bars[bars.GetArrayLength() - 1].GetProperty("timestamp").GetString()![..10];

        string objectId = Guid.NewGuid().ToString("D");
        string createArgs = JsonSerializer.Serialize(new
        {
            symbol = "MSFT",
            timeFrame = "D1",
            expectedRevision = 0,
            includeCalculatedValues = true,
            operations = new[]
            {
                new
                {
                    kind = "create",
                    objectId,
                    typeName = "HorizontalLine",
                    points = new[]
                    {
                        new { kind = "UtcTime", utcTime = $"{anchorDate}T00:00:00Z", price = 150.25m },
                    },
                    evidence = new
                    {
                        createdBy = "ai-agent",
                        reason = "Horizontal support",
                        asOfDate,
                    },
                },
            },
        });

        using JsonDocument mutated = (await McpTestSupport.CallAsync(runtime.Dispatcher, MutateAiDrawingsTool.ToolName, createArgs))!;
        Assert.False(McpTestSupport.IsError(mutated), McpTestSupport.Structured(mutated).GetRawText());
        JsonElement res = McpTestSupport.Structured(mutated);
        Assert.Equal(1, res.GetProperty("revision").GetInt64());
        Assert.False(res.GetProperty("isRetrospective").GetBoolean());
        Assert.True(res.GetProperty("calculated")[0].GetProperty("valuesSupported").GetBoolean());

        using JsonDocument read = (await McpTestSupport.CallAsync(
            runtime.Dispatcher,
            GetAiDrawingsTool.ToolName,
            """{"symbol":"MSFT","timeFrame":"D1","includeAudit":true}"""))!;
        Assert.False(McpTestSupport.IsError(read));
        JsonElement readBody = McpTestSupport.Structured(read);
        Assert.Equal(1, readBody.GetProperty("revision").GetInt64());
        Assert.Single(readBody.GetProperty("objects").EnumerateArray());
        Assert.Single(readBody.GetProperty("audit").EnumerateArray());

        // Rejects owner=User
        string spoofArgs = JsonSerializer.Serialize(new
        {
            symbol = "MSFT",
            timeFrame = "D1",
            expectedRevision = 1,
            operations = new[]
            {
                new
                {
                    kind = "create",
                    objectId = Guid.NewGuid().ToString("D"),
                    typeName = "HorizontalLine",
                    owner = "User",
                    points = new[] { new { kind = "UtcTime", utcTime = "2024-01-10T00:00:00Z", price = 100m } },
                    evidence = new { createdBy = "ai", reason = "spoof" },
                },
            },
        });
        using JsonDocument spoofRes = (await McpTestSupport.CallAsync(runtime.Dispatcher, MutateAiDrawingsTool.ToolName, spoofArgs))!;
        Assert.True(McpTestSupport.IsError(spoofRes));

        // Rejects synthetic symbol
        string synthArgs = JsonSerializer.Serialize(new
        {
            symbol = "7203-T - MSFT",
            timeFrame = "D1",
            expectedRevision = 0,
            operations = new[]
            {
                new
                {
                    kind = "create",
                    objectId = Guid.NewGuid().ToString("D"),
                    typeName = "HorizontalLine",
                    points = new[] { new { kind = "UtcTime", utcTime = "2024-01-10T00:00:00Z", price = 100m } },
                    evidence = new { createdBy = "ai", reason = "synth" },
                },
            },
        });
        using JsonDocument synthRes = (await McpTestSupport.CallAsync(runtime.Dispatcher, MutateAiDrawingsTool.ToolName, synthArgs))!;
        Assert.True(McpTestSupport.IsError(synthRes));

        Assert.Equal(beforeUser, await File.ReadAllTextAsync(userFile));
    }

    [Fact]
    public void CommandLineParsesEnableDrawingsWriteFlag()
    {
        McpCommandLineResult parsed = McpCommandLine.Parse(new[] { McpCommandLine.EnableDrawingsWriteToken });
        Assert.IsType<McpCommand.Run>(parsed.Command);
        Assert.True(parsed.EnableDrawingsWrite);

        McpCommandLineResult defaultParsed = McpCommandLine.Parse(Array.Empty<string>());
        Assert.False(defaultParsed.EnableDrawingsWrite);
    }
}
