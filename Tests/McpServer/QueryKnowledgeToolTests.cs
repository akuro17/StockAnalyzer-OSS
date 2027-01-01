using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Xunit.Abstractions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.Core.Services.Search.Query;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class QueryKnowledgeToolTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "sa_qk_tool_" + Guid.NewGuid().ToString("N"));

    private readonly ITestOutputHelper _output;

    public QueryKnowledgeToolTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("""{"mode":"invalid","offset":-1}""", ToolErrorCodes.InvalidArgument, "mode")]
    [InlineData("""{"mode":"entities","offset":4294967296}""", ToolErrorCodes.InvalidArgument, "offset")]
    [InlineData("""{"mode":"entities","offset":9223372036854775807}""", ToolErrorCodes.InvalidArgument, "offset")]
    [InlineData("""{"mode":"entities","offset":-9223372036854775808}""", ToolErrorCodes.InvalidArgument, "offset")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","maxHops":4294967297}""", ToolErrorCodes.LimitExceeded, "maxHops")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","maxHops":9223372036854775807}""", ToolErrorCodes.LimitExceeded, "maxHops")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","maxHops":-9223372036854775808}""", ToolErrorCodes.InvalidArgument, "maxHops")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","maxHops":0}""", ToolErrorCodes.InvalidArgument, "maxHops")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","minValue":0.1}""", ToolErrorCodes.InvalidArgument, "valueUnit")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","valueUnit":"percent","minValue":10}""", ToolErrorCodes.InvalidArgument, "valueUnit")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","valueUnit":"ratio","minValue":20}""", ToolErrorCodes.InvalidArgument, "minValue")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","valueUnit":"usd","minValue":10,"maxValue":9}""", ToolErrorCodes.InvalidArgument, "minValue")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","minConfidence":1.01}""", ToolErrorCodes.InvalidArgument, "minConfidence")]
    [InlineData("""{"mode":"tags","minConfidence":-0.01}""", ToolErrorCodes.InvalidArgument, "minConfidence")]
    [InlineData("""{"mode":"tags","symbolsFromResultId":"res_0001"}""", ToolErrorCodes.InvalidArgument, "symbolsFromResultId")]
    [InlineData("""{"mode":"entities","resultOffset":0}""", ToolErrorCodes.InvalidArgument, "resultOffset")]
    public async Task ValidationRejectsUnsafeRangesAndModesBeforeReadingEvidence(string args, string code, string parameter)
    {
        using var provider = Fixture();
        var gateway = new RegisteredGateway("AAA");
        var handles = new McpResultHandleStore();
        var tool = CreateTool(provider, gateway, handles);
        ToolException error = await Assert.ThrowsAsync<ToolException>(() => Invoke(tool, args));
        Assert.Equal(code, error.Code);
        Assert.Equal(parameter, error.Parameter);
        Assert.Equal(0, provider.ReadCount);
        Assert.Equal(0, gateway.ReadCount);
        Assert.Empty(handles.SnapshotMostRecentFirst());
    }

    [Fact]
    public async Task EmptySeedHandle_YieldsReusableZeroWithoutReadingAnySource()
    {
        using var provider = Fixture();
        var gateway = new RegisteredGateway("AAA", "BBB");
        var handles = new McpResultHandleStore();
        string empty = handles.Store("fixture", Array.Empty<string>()).ResultId;
        var tool = CreateTool(provider, gateway, handles);
        Task<string> UseHandle(string id) => Invoke(tool, JsonSerializer.Serialize(new
        {
            mode = "relations", symbolsFromResultId = id, direction = "out", storeResult = true,
        }));

        using JsonDocument first = JsonDocument.Parse(await UseHandle(empty));
        Assert.Equal("not_checked", first.RootElement.GetProperty("storeStatus").GetString());
        Assert.Equal(0, first.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Empty(handles.ResolveSymbols(ResultId(first), 0, 10));
        using JsonDocument second = JsonDocument.Parse(await UseHandle(ResultId(first)));
        Assert.Equal(0, second.RootElement.GetProperty("totalCount").GetInt32());
        ToolException unknown = await Assert.ThrowsAsync<ToolException>(() => UseHandle("res_9999"));
        Assert.Equal(ToolErrorCodes.InvalidArgument, unknown.Code);
        Assert.Equal(McpResultHandleStore.SymbolsFromResultIdArgument, unknown.Parameter);
        Assert.Equal(0, provider.ReadCount);
        Assert.Equal(0, gateway.ReadCount);
    }

    [Theory]
    [InlineData("out", "BBB")]
    [InlineData("in", "CCC")]
    [InlineData("both", "BBB,CCC")]
    public async Task RelationSeedOnly_ReturnsOnlyVerifiedTraversedCounterpartSymbolsEvenOffPage(string direction, string expected)
    {
        using var provider = Fixture();
        var gateway = new RegisteredGateway("aaa", "bbb", "ccc", "UNREG", "OPAQUE");
        var handles = new McpResultHandleStore();
        string seed = handles.Store("fixture", new[] { "BAD", "aaa" }).ResultId;
        var tool = CreateTool(provider, gateway, handles);

        using JsonDocument result = JsonDocument.Parse(await Invoke(tool, JsonSerializer.Serialize(new
        {
            mode = "relations", direction, symbolsFromResultId = seed, resultOffset = 1, resultLimit = 1, offset = int.MaxValue,
            storeResult = true,
        })));
        Assert.Empty(result.RootElement.GetProperty("items").EnumerateArray());
        Assert.False(result.RootElement.GetProperty("hasMore").GetBoolean());
        Assert.NotEqual(0, result.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(expected.Split(','), handles.ResolveSymbols(ResultId(result), 0, 10));

        int before = provider.ReadCount;
        using JsonDocument excludedStart = JsonDocument.Parse(await Invoke(tool, JsonSerializer.Serialize(new
        {
            mode = "relations", symbol = "BBB", symbolsFromResultId = seed, storeResult = true,
        })));
        Assert.Equal(0, excludedStart.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(before, provider.ReadCount);
    }

    [Fact]
    public async Task RelationBoundsAreInclusiveAndDoNotConvertUnits()
    {
        using var provider = Fixture();
        var handles = new McpResultHandleStore();
        var tool = CreateTool(provider, new RegisteredGateway("AAA", "BBB", "CCC"), handles);
        using JsonDocument result = JsonDocument.Parse(await Invoke(tool,
            """{"mode":"relations","symbol":"aaa","direction":"out","valueUnit":"ratio","minValue":0.25,"maxValue":0.25,"minConfidence":0.9,"storeResult":true}"""));
        JsonElement edge = Assert.Single(result.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("entity:b", edge.GetProperty("toEntityId").GetString());
        Assert.Equal(0.25m, edge.GetProperty("value").GetDecimal());
        Assert.Equal(new[] { "BBB" }, handles.ResolveSymbols(ResultId(result), 0, 10));
        using JsonDocument currency = JsonDocument.Parse(await Invoke(tool,
            """{"mode":"relations","symbol":"aaa","direction":"out","valueUnit":"usd","minValue":0.25,"maxValue":0.25}"""));
        Assert.Equal("entity:currency", Assert.Single(currency.RootElement.GetProperty("items").EnumerateArray()).GetProperty("toEntityId").GetString());
    }

    [Fact]
    public async Task RelationMissingMapping_AllowsRawEdgeViewButDoesNotMintUnverifiedHandle()
    {
        using var provider = Fixture(KnowledgeStoreStatus.Missing);
        var handles = new McpResultHandleStore();
        var tool = CreateTool(provider, new RegisteredGateway("AAA", "BBB"), handles);
        using JsonDocument raw = JsonDocument.Parse(await Invoke(tool, """{"mode":"relations","entityId":"entity:a","direction":"out"}"""));
        Assert.NotEmpty(raw.RootElement.GetProperty("items").EnumerateArray());
        var error = await Assert.ThrowsAsync<ToolException>(() => Invoke(tool,
            """{"mode":"relations","entityId":"entity:a","direction":"out","storeResult":true}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, error.Code);
        Assert.Empty(handles.SnapshotMostRecentFirst());
    }

    [Fact]
    public async Task UnavailableMasterIsNotReplacedByDailyAvailabilityForSeedsOrStoredTags()
    {
        using var provider = Fixture();
        var source = new RegisteredGateway("AAA", "BBB") { MasterUnavailable = true };
        var handles = new McpResultHandleStore();
        string seeded = handles.Store("fixture", new[] { "AAA" }).ResultId;
        string empty = handles.Store("fixture", Array.Empty<string>()).ResultId;
        var tool = CreateTool(provider, source, handles);

        using JsonDocument noRead = JsonDocument.Parse(await Invoke(tool, JsonSerializer.Serialize(new
        {
            mode = "relations", symbolsFromResultId = empty,
        })));
        Assert.Equal("not_checked", noRead.RootElement.GetProperty("storeStatus").GetString());
        Assert.Equal(0, source.ReadCount);
        Assert.Equal(0, provider.ReadCount);

        foreach (string args in new[]
        {
            JsonSerializer.Serialize(new { mode = "relations", symbolsFromResultId = seeded }),
            """{"mode":"relations","entityId":"entity:a","storeResult":true}""",
            """{"mode":"tags","storeResult":true}""",
        })
        {
            ToolException error = await Assert.ThrowsAsync<ToolException>(() => Invoke(tool, args));
            Assert.Equal(ToolErrorCodes.DataUnavailable, error.Code);
        }

        Assert.Equal(2, handles.SnapshotMostRecentFirst().Count);
        Assert.Equal(0, source.AvailableReadCount);
        Assert.Equal(3, source.ReadCount);
    }

    [Fact]
    public async Task TagsResultHandleContainsOnlyStrictlyRegisteredCanonicalSymbols()
    {
        using var provider = Fixture();
        var source = new RegisteredGateway("aaa");
        var handles = new McpResultHandleStore();
        var tool = CreateTool(provider, source, handles);
        using JsonDocument result = JsonDocument.Parse(await Invoke(tool, """{"mode":"tags","storeResult":true}"""));
        Assert.Equal(2, result.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(new[] { "AAA" }, handles.ResolveSymbols(ResultId(result), 0, 10));
        Assert.Equal(1, source.ReadCount);
        Assert.Equal(0, source.AvailableReadCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Relations_EqualRankConflictDoesNotMintHandle_AndUnreachedOrFilteredEdgesAreIgnored(bool reverse)
    {
        using var fixture = Fixture();
        KnowledgeSnapshot baseline = await fixture.GetSnapshotAsync();
        RelationEdge first = baseline.Relations.BaseRows[0];
        RelationEdge second = first with { Value = 0.80m };
        var edges = reverse ? baseline.Relations.BaseRows.Insert(0, second) : baseline.Relations.BaseRows.Add(second);
        using var provider = new StubProvider(baseline with { Relations = baseline.Relations with { BaseRows = edges } });
        var handles = new McpResultHandleStore();
        var tool = CreateTool(provider, new RegisteredGateway("AAA", "BBB", "CCC"), handles);

        var error = await Assert.ThrowsAsync<ToolException>(() => Invoke(tool,
            """{"mode":"relations","entityId":"entity:a","direction":"out","valueUnit":"ratio","minValue":0.5,"storeResult":true}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, error.Code);
        Assert.Empty(handles.SnapshotMostRecentFirst());

        using JsonDocument filtered = JsonDocument.Parse(await Invoke(tool,
            """{"mode":"relations","entityId":"entity:a","direction":"out","valueUnit":"ratio","minValue":0.9}"""));
        Assert.Equal(0, filtered.RootElement.GetProperty("totalCount").GetInt32());
        using JsonDocument unreached = JsonDocument.Parse(await Invoke(tool,
            """{"mode":"relations","entityId":"entity:c","direction":"out","maxHops":1}"""));
        Assert.Equal("entity:a", Assert.Single(unreached.RootElement.GetProperty("items").EnumerateArray())
            .GetProperty("toEntityId").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tags_EqualRankConflictDoesNotMintHandle_AndOtherSymbolsRemainAvailable(bool reverse)
    {
        using var fixture = Fixture();
        KnowledgeSnapshot baseline = await fixture.GetSnapshotAsync();
        StructuredTagRecord first = baseline.StructuredTags.BaseRows[0];
        StructuredTagRecord second = first with { EvidenceSnippet = "different persisted evidence" };
        var tags = reverse ? baseline.StructuredTags.BaseRows.Insert(0, second) : baseline.StructuredTags.BaseRows.Add(second);
        using var provider = new StubProvider(baseline with { StructuredTags = baseline.StructuredTags with { BaseRows = tags } });
        var handles = new McpResultHandleStore();
        var tool = CreateTool(provider, new RegisteredGateway("AAA", "ZZZ"), handles);

        var error = await Assert.ThrowsAsync<ToolException>(() => Invoke(tool,
            """{"mode":"tags","symbol":"AAA","storeResult":true}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, error.Code);
        Assert.Empty(handles.SnapshotMostRecentFirst());
        using JsonDocument other = JsonDocument.Parse(await Invoke(tool, """{"mode":"tags","symbol":"ZZZ"}"""));
        Assert.Equal(1, other.RootElement.GetProperty("totalCount").GetInt32());
    }

    [Theory]
    [InlineData("""{"mode":"entities","resolveUnregisteredSymbols":true}""")]
    [InlineData("""{"mode":"tags","symbol":"AAA","resolveUnregisteredSymbols":true}""")]
    [InlineData("""{"mode":"saved_queries","resolveUnregisteredSymbols":true}""")]
    [InlineData("""{"mode":"relations","entityId":"entity:a","resolveUnregisteredSymbols":true}""")]
    [InlineData("""{"mode":"relations","resolveUnregisteredSymbols":true}""")]
    [InlineData("""{"mode":"relations","symbol":"AAA","symbolsFromResultId":"res_missing","resolveUnregisteredSymbols":true}""")]
    public async Task UnregisteredResolution_RejectsNonDirectSymbolBeforeReading(string args)
    {
        using var provider = Fixture();
        var gateway = new RegisteredGateway("AAA");
        var handles = new McpResultHandleStore();
        var error = await Assert.ThrowsAsync<ToolException>(() => Invoke(CreateTool(provider, gateway, handles), args));
        Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
        Assert.Equal("resolveUnregisteredSymbols", error.Parameter);
        Assert.Equal(0, provider.ReadCount);
        Assert.Equal(0, gateway.ReadCount);
        Assert.Empty(handles.SnapshotMostRecentFirst());
    }

    [Fact]
    public async Task UnregisteredResolution_ExplicitOptInDoesNotExpandRegisteredHandleOrPaging()
    {
        using var fixture = Fixture();
        KnowledgeSnapshot baseline = await fixture.GetSnapshotAsync();
        var seed = baseline.Entities[3];
        var reachedUnregistered = seed with { EntityId = "entity:other", CanonicalSymbol = "OTHER" };
        var edges = ImmutableArray.Create(
            baseline.Relations.BaseRows[0] with { FromEntityId = seed.EntityId },
            baseline.Relations.BaseRows[0] with { FromEntityId = seed.EntityId, ToEntityId = reachedUnregistered.EntityId, Value = 0.125m });
        using var provider = new StubProvider(baseline with
        {
            Entities = baseline.Entities.Add(reachedUnregistered),
            Relations = baseline.Relations with { BaseRows = edges },
        });
        var gateway = new RegisteredGateway("AAA", "BBB", "UNREG", "OTHER");
        var handles = new McpResultHandleStore();
        var tool = CreateTool(provider, gateway, handles);
        const string legacy = """{"mode":"relations","symbol":"unreg","direction":"out"}""";
        string omitted = await Invoke(tool, legacy);
        Assert.Equal(omitted, await Invoke(tool, legacy.Replace("}", ",\"resolveUnregisteredSymbols\":false}")));
        using var old = JsonDocument.Parse(omitted);
        Assert.Equal(0, old.RootElement.GetProperty("totalCount").GetInt32());
        using JsonDocument args = JsonDocument.Parse("""{"mode":"relations","symbol":"unreg","direction":"out","resolveUnregisteredSymbols":true,"storeResult":true,"limit":1}""");
        PreparedResultHandleOutput prepared = await tool.PrepareResultAsync(args.RootElement, CancellationToken.None);
        Assert.Empty(handles.SnapshotMostRecentFirst());
        using JsonDocument result = JsonDocument.Parse(prepared.CompleteDirectCall(CancellationToken.None));
        Assert.Equal(2, result.RootElement.GetProperty("totalCount").GetInt32());
        Assert.True(result.RootElement.GetProperty("hasMore").GetBoolean());
        JsonElement edge = Assert.Single(result.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("entity:b", edge.GetProperty("toEntityId").GetString());
        Assert.Equal(0.25m, edge.GetProperty("value").GetDecimal());
        Assert.Equal(new[] { "BBB" }, handles.ResolveSymbols(ResultId(result), 0, 10));
        using JsonDocument offPage = JsonDocument.Parse(await Invoke(tool,
            """{"mode":"relations","symbol":"UNREG","direction":"out","resolveUnregisteredSymbols":true,"storeResult":true,"offset":100}"""));
        Assert.Empty(offPage.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(new[] { "BBB" }, handles.ResolveSymbols(ResultId(offPage), 0, 10));
        var unavailableHandles = new McpResultHandleStore();
        var unavailable = CreateTool(provider, new RegisteredGateway("BBB") { MasterUnavailable = true }, unavailableHandles);
        ToolException error = await Assert.ThrowsAsync<ToolException>(() => Invoke(unavailable, args.RootElement.GetRawText()));
        Assert.Equal(ToolErrorCodes.DataUnavailable, error.Code);
        Assert.Empty(unavailableHandles.SnapshotMostRecentFirst());
    }

    [Theory]
    [InlineData(KnowledgeStoreStatus.Missing)]
    [InlineData(KnowledgeStoreStatus.Corrupt)]
    [InlineData(KnowledgeStoreStatus.UnsupportedVersion)]
    public async Task UnregisteredResolution_RequiresHealthyDictionary(KnowledgeStoreStatus status)
    {
        using var provider = Fixture(status);
        var handles = new McpResultHandleStore();
        var tool = CreateTool(provider, new RegisteredGateway("AAA"), handles);
        ToolException error = await Assert.ThrowsAsync<ToolException>(() => Invoke(tool,
            """{"mode":"relations","symbol":"AAA","resolveUnregisteredSymbols":true}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, error.Code);
        Assert.Empty(handles.SnapshotMostRecentFirst());
    }

    [Fact]
    public async Task UnregisteredResolution_RealIsolatedStdioPreservesDataAndRegisteredHandles()
    {
        string dataRoot = Path.Combine(_tempDir, "data");
        string search = Path.Combine(dataRoot, "Search");
        string config = Path.Combine(dataRoot, "Config");
        Directory.CreateDirectory(search);
        Directory.CreateDirectory(config);
        // Composition requires the complete read-only market tree before exposing verified registration.
        foreach (string folder in new[] { "Daily", "Weekly", "Monthly", "Metadata" })
            Directory.CreateDirectory(Path.Combine(dataRoot, folder));
        string tickers = Path.Combine(dataRoot, "tickers.json");
        await File.WriteAllTextAsync(tickers, "[\"AAA\",\"BBB\",\"UNREG\",\"OTHER\"]");
        await File.WriteAllTextAsync(Path.Combine(config, "user_mcpserver_settings.json"),
            JsonSerializer.Serialize(new { MarketDataSettings = new { TickerListPath = tickers } }));
        McpTestSupport.WriteParquet(Path.Combine(search, "relations.parquet"), """
            SELECT 1::INTEGER AS schema_version, source_id AS from_entity_id, target_id AS to_entity_id,
                'supplies' AS relation_type, value::DECIMAL(28,8) AS value, 'ratio' AS value_unit,
                DATE '2026-12-01' AS as_of, 'fixture' AS source, 0.9::DECIMAL(28,8) AS confidence,
                NULL::VARCHAR AS evidence_snippet, TIMESTAMP '2026-12-01 00:00:00' AS updated_at_utc
            FROM (VALUES ('entity:u','entity:b',0.25),('entity:u','entity:other',0.125),
                ('entity:a','entity:b',0.5)) AS t(source_id,target_id,value)
            """);
        McpTestSupport.WriteParquet(Path.Combine(search, "entities.parquet"), """
            SELECT 1::INTEGER AS schema_version, entity_id, symbol AS canonical_symbol, entity_id AS canonical_name,
                'listed_company' AS entity_kind, '[]' AS aliases_json, NULL::VARCHAR AS edinet_code,
                NULL::VARCHAR AS security_code, registered AS is_registered, 0::INTEGER AS mention_count,
                false AS requires_context_guard, 'fixture' AS source, TIMESTAMP '2026-12-01 00:00:00' AS updated_at_utc
            FROM (VALUES ('entity:u','UNREG',false),('entity:a','AAA',true),('entity:b','BBB',true),
                ('entity:other','OTHER',false)) AS t(entity_id,symbol,registered)
            """);
        var before = Directory.GetFiles(dataRoot, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(dataRoot, path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        var requests = new[]
        {
            McpTestSupport.InitializeMessage,
            """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""",
            McpTestSupport.CallMessage(2, "sa_query_knowledge", """{"mode":"relations","symbol":"AAA","direction":"out"}"""),
            McpTestSupport.CallMessage(3, "sa_query_knowledge", """{"mode":"relations","symbol":"UNREG","direction":"out"}"""),
            McpTestSupport.CallMessage(4, "sa_query_knowledge", """{"mode":"relations","symbol":"UNREG","direction":"out","resolveUnregisteredSymbols":true,"storeResult":true,"limit":1}"""),
            McpTestSupport.CallMessage(5, "sa_list_result_handles", """{"previewCount":20}"""),
            McpTestSupport.CallMessage(6, "sa_query_knowledge", """{"mode":"relations","symbol":"UNREG","direction":"out","resolveUnregisteredSymbols":true,"storeResult":true,"offset":99}"""),
            McpTestSupport.CallMessage(7, "sa_query_knowledge", """{"mode":"entities","resolveUnregisteredSymbols":true}"""),
            McpTestSupport.CallMessage(8, "sa_query_knowledge", """{"mode":"relations","symbol":"UNKNOWN","resolveUnregisteredSymbols":true}"""),
            McpTestSupport.CallMessage(9, "sa_query_knowledge", """{"mode":"relations","symbol":"AAA","direction":"out","resolveUnregisteredSymbols":false}"""),
        };
        var responses = new List<string>();
        using Process process = McpServerHostTests.StartIsolatedServer(
            dataRoot,
            McpCommandLine.NoProgressiveDiscoveryToken,
            McpCommandLine.ToolsetToken,
            McpToolsetProfiles.All);
        string errors;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            foreach (string request in requests)
            {
                await process.StandardInput.WriteLineAsync(request);
                string response = (await process.StandardOutput.ReadLineAsync(timeout.Token))!;
                Assert.NotNull(response);
                responses.Add(response);
                using JsonDocument sent = JsonDocument.Parse(request);
                using JsonDocument received = JsonDocument.Parse(response);
                Assert.Equal(sent.RootElement.GetProperty("id").GetInt32(), received.RootElement.GetProperty("id").GetInt32());
            }
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
            errors = await McpServerHostTests.ErrorOutputAsync(process);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        string assembly = McpServerHostTests.LocateServerAssembly();
        _output.WriteLine($"Server={assembly}; SHA256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly)))}; test runtime={Environment.Version}");
        foreach (string response in responses.Skip(2)) _output.WriteLine(response);
        string? evidence = Environment.GetEnvironmentVariable("SA_IP04_EVIDENCE_DIR");
        if (!string.IsNullOrEmpty(evidence))
        {
            Directory.CreateDirectory(evidence);
            await File.WriteAllLinesAsync(Path.Combine(evidence, "requests.jsonl"), requests);
            await File.WriteAllLinesAsync(Path.Combine(evidence, "responses.jsonl"), responses);
            await File.WriteAllTextAsync(Path.Combine(evidence, "stderr.txt"), errors);
            await File.WriteAllTextAsync(Path.Combine(evidence, "server.json"), JsonSerializer.Serialize(new
            {
                path = assembly, sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly))),
                runtime = Environment.Version.ToString(), exitCode = process.ExitCode,
            }));
        }
        var after = Directory.GetFiles(dataRoot, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(dataRoot, path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        Assert.Equal(before.OrderBy(p => p.Key), after.OrderBy(p => p.Key));
        using JsonDocument list = JsonDocument.Parse(responses[1]);
        JsonElement tools = list.RootElement.GetProperty("result").GetProperty("tools");
        McpTestSupport.AssertDirectCatalogWithinBudget(responses[1], tools, "QueryKnowledgeToolTests direct all-profile catalog");
        int expectedReadOnlyCount = McpToolsetCatalog.Profiles.Values.Sum(profile => profile.Count);
        Assert.Equal(expectedReadOnlyCount, tools.GetArrayLength());
        string[] toolNames = tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
        Assert.Contains("sa_query_knowledge", toolNames);
        Assert.Contains("sa_list_result_handles", toolNames);
        using JsonDocument defaults = JsonDocument.Parse(responses[2]);
        using JsonDocument explicitFalse = JsonDocument.Parse(responses[9]);
        Assert.Equal(McpTestSupport.Result(defaults).GetRawText(), McpTestSupport.Result(explicitFalse).GetRawText());
        using JsonDocument optIn = JsonDocument.Parse(responses[4]);
        Assert.False(McpTestSupport.IsError(optIn), McpTestSupport.Structured(optIn).GetRawText());
        JsonElement result = McpTestSupport.Structured(optIn);
        Assert.Equal(2, result.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, result.GetProperty("returnedCount").GetInt32());
        Assert.Equal(3, result.GetProperty("traversalStats").GetProperty("visitedNodeCount").GetInt32());
        Assert.Equal(2, result.GetProperty("traversalStats").GetProperty("traversedEdgeCount").GetInt32());
        Assert.Equal(0, result.GetProperty("traversalStats").GetProperty("cyclePrunedCount").GetInt32());
        JsonElement edge = Assert.Single(result.GetProperty("items").EnumerateArray());
        Assert.Equal("entity:b", edge.GetProperty("toEntityId").GetString());
        Assert.Equal(0.25m, edge.GetProperty("value").GetDecimal());
        using JsonDocument handles = JsonDocument.Parse(responses[5]);
        JsonElement handle = Assert.Single(McpTestSupport.Structured(handles).GetProperty("handles").EnumerateArray());
        Assert.Equal(1, handle.GetProperty("symbolCount").GetInt32());
        Assert.Equal("BBB", Assert.Single(handle.GetProperty("previewSymbols").EnumerateArray()).GetString());
        using JsonDocument offPage = JsonDocument.Parse(responses[6]);
        Assert.False(McpTestSupport.IsError(offPage));
        Assert.Equal(2, McpTestSupport.Structured(offPage).GetProperty("totalCount").GetInt32());
        Assert.Empty(McpTestSupport.Structured(offPage).GetProperty("items").EnumerateArray());
        using JsonDocument invalid = JsonDocument.Parse(responses[7]);
        Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(invalid));
        using JsonDocument noMatch = JsonDocument.Parse(responses[8]);
        Assert.False(McpTestSupport.IsError(noMatch));
        Assert.Equal(0, McpTestSupport.Structured(noMatch).GetProperty("totalCount").GetInt32());
        _output.WriteLine("Exact edge order/membership/count/decimal and four fixture files unchanged; tolerance=0.");
    }

    [Fact]
    public async Task ReachedDetails_SameTraversalKeepsBothAcceptedEndpointsButPrunesReturnBranches()
    {
        using var provider = Fixture();
        var source = new RegisteredGateway("AAA", "BBB");
        var handles = new McpResultHandleStore();
        string id = handles.Store("test", new[] { "AAA", "BBB" }).ResultId;
        var tool = CreateTool(provider, source, handles);
        using var both = JsonDocument.Parse(await Invoke(tool, JsonSerializer.Serialize(new {
            mode = "relations", symbolsFromResultId = id, direction = "both", storeResult = true,
            includeReachedEntityDetails = true, limit = 1, minConfidence = 0.8m, valueUnit = "ratio"
        })));
        var root = both.RootElement;
        Assert.Equal("entity:a", root.GetProperty("items")[0].GetProperty("fromEntityId").GetString());
        Assert.Equal(new[] { "entity:a", "entity:b" }, root.GetProperty("reachedEntities").EnumerateArray()
            .Select(e => e.GetProperty("entityId").GetString()));
        Assert.Equal(3, root.GetProperty("reachedEntityCount").GetInt32());
        Assert.Equal(1, root.GetProperty("unregisteredEntityCount").GetInt32());
        Assert.Equal(new[] { "AAA", "BBB" }, handles.ResolveSymbols(ResultId(both), 0, 10));
        Assert.Equal(1, provider.ReadCount);
        Assert.Equal(1, source.ReadCount);
        using var single = JsonDocument.Parse(await Invoke(tool,
            """{"mode":"relations","entityId":"entity:a","direction":"both","maxHops":2,"relationTypes":["supplies"],"includeReachedEntityDetails":true}"""));
        Assert.DoesNotContain(single.RootElement.GetProperty("reachedEntities").EnumerateArray(),
            r => r.GetProperty("entityId").GetString() == "entity:a");
        Assert.True(single.RootElement.GetProperty("traversalStats").GetProperty("cyclePrunedCount").GetInt32() > 0);
    }

    [Theory]
    [InlineData("entity:b", "BBB", true, false)]
    [InlineData("entity:b", "BBB", false, true)]
    [InlineData("entity:b", "CCC", true, true)]
    [InlineData("entity:b", "A/B", true, true)]
    [InlineData("entity:a", "CCC", false, false)]
    public async Task ReachedDetails_LocalizesNormalizedDuplicateEvidenceEvenOffPage(string id, string key, bool bit, bool fails)
    {
        using var fixture = Fixture(); var snap = await fixture.GetSnapshotAsync();
        var extra = snap.Entities[1] with { EntityId = id, CanonicalSymbol = key, IsRegistered = bit };
        using var p = new StubProvider(snap with { Entities = snap.Entities.Add(extra) });
        var h = new McpResultHandleStore(); var t = CreateTool(p, new RegisteredGateway("BBB"), h);
        const string args = """{"mode":"relations","entityId":"entity:a","direction":"out","offset":99,"storeResult":true,"includeReachedEntityDetails":true}""";
        if (fails)
        {
            Assert.Equal(ToolErrorCodes.DataUnavailable, (await Assert.ThrowsAsync<ToolException>(() => Invoke(t, args))).Code);
            Assert.Empty(h.SnapshotMostRecentFirst());
        }
        else
        {
            using var r = JsonDocument.Parse(await Invoke(t, args));
            Assert.Empty(r.RootElement.GetProperty("reachedEntities").EnumerateArray());
            Assert.Equal(4, r.RootElement.GetProperty("reachedEntityCount").GetInt32());
            Assert.Equal(new[] { "BBB" }, h.ResolveSymbols(ResultId(r), 0, 10));
        }
    }

    [Fact]
    public async Task ReachedDetails_EmptyMasterIsKnownFalse_MissingAndInvalidRowsRemainUnknown()
    {
        using var fixture = Fixture(); var s = await fixture.GetSnapshotAsync();
        var rows = s.Entities.SetItem(1, s.Entities[1] with { CanonicalSymbol = "X/Y" });
        using var p = new StubProvider(s with { Entities = rows.Add(rows[1] with { CanonicalSymbol = null }) });
        var h = new McpResultHandleStore(); var t = CreateTool(p, new RegisteredGateway(), h);
        using var r = JsonDocument.Parse(await Invoke(t,"""{"mode":"relations","entityId":"entity:a","direction":"out","storeResult":true,"includeReachedEntityDetails":true}"""));
        var root = r.RootElement;
        Assert.Equal(4, root.GetProperty("reachedEntityCount").GetInt32());
        Assert.Equal(2, root.GetProperty("unregisteredEntityCount").GetInt32());
        Assert.Equal(2, root.GetProperty("unresolvedEntityCount").GetInt32());
        var detail = root.GetProperty("reachedEntities").EnumerateArray().ToDictionary(e => e.GetProperty("entityId").GetString()!);
        Assert.True(detail["entity:b"].GetProperty("dictionaryIsRegistered").GetBoolean());
        Assert.Equal("no_valid_canonical_symbol", detail["entity:b"].GetProperty("unresolvedReason").GetString());
        Assert.Equal(JsonValueKind.Null, detail["entity:b"].GetProperty("resolvedSymbol").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail["entity:b"].GetProperty("isLiveRegistered").ValueKind);
        Assert.Equal("dictionary_entry_missing", detail["OPAQUE"].GetProperty("unresolvedReason").GetString());
        Assert.Equal(JsonValueKind.Null, detail["OPAQUE"].GetProperty("dictionaryIsRegistered").ValueKind);
        Assert.Empty(h.ResolveSymbols(ResultId(r), 0, 10));
    }

    [Theory]
    [InlineData(KnowledgeStoreStatus.Missing)]
    [InlineData(KnowledgeStoreStatus.Corrupt)]
    [InlineData(KnowledgeStoreStatus.UnsupportedVersion)]
    public async Task ReachedDetails_RequireEvidenceBeforeReturningMissingRelations(KnowledgeStoreStatus status)
    {
        using var fixture = Fixture(status); var s = await fixture.GetSnapshotAsync();
        using var p = new StubProvider(s with { Relations = s.Relations with { EffectiveStatus = KnowledgeStoreStatus.Missing } });
        var h = new McpResultHandleStore(); var t = CreateTool(p, new RegisteredGateway(), h);
        const string args = """{"mode":"relations","entityId":"Q","includeReachedEntityDetails":true}""";
        Assert.Equal(ToolErrorCodes.DataUnavailable, (await Assert.ThrowsAsync<ToolException>(() => Invoke(t,args))).Code);
        using var healthy = new StubProvider(s with { EntitiesStatus = KnowledgeStoreStatus.Ok,
            Relations = s.Relations with { EffectiveStatus = KnowledgeStoreStatus.Missing } });
        using var ok = JsonDocument.Parse(await Invoke(CreateTool(healthy, new RegisteredGateway(), h),args));
        Assert.Equal("missing", ok.RootElement.GetProperty("storeStatus").GetString());
        Assert.Equal(0, ok.RootElement.GetProperty("reachedEntityCount").GetInt32());
        var broken = new RegisteredGateway(){ MasterUnavailable = true };
        Assert.Equal(ToolErrorCodes.DataUnavailable, (await Assert.ThrowsAsync<ToolException>(
            () => Invoke(CreateTool(healthy, broken, h),args))).Code);
        Assert.Empty(h.SnapshotMostRecentFirst());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReachedDetails_EmptySeedDoesNotReadKnowledge(bool emptySlice)
    {
        using var p = Fixture(KnowledgeStoreStatus.Corrupt);
        var source = new RegisteredGateway();
        var h = new McpResultHandleStore();
        string seed = h.Store("fixture", emptySlice ? Array.Empty<string>() : new[] { "OFF" }).ResultId;
        using var r = JsonDocument.Parse(await Invoke(CreateTool(p, source, h), JsonSerializer.Serialize(new {
            mode = "relations", symbolsFromResultId = seed, includeReachedEntityDetails = true
        })));
        var root = r.RootElement;
        Assert.Equal("not_checked", root.GetProperty("storeStatus").GetString());
        Assert.Empty(root.GetProperty("reachedEntities").EnumerateArray());
        foreach (string k in new[] { "reachedEntityCount", "unregisteredEntityCount", "unresolvedEntityCount" })
            Assert.Equal(0, root.GetProperty(k).GetInt32());
        Assert.Equal(0, p.ReadCount); Assert.Equal(emptySlice ? 0 : 1, source.ReadCount);
    }

    [Fact]
    public async Task ReachedDetails_RejectOrCancelPreventsPublication()
    {
        using var p = Fixture(); var h = new McpResultHandleStore();
        var t = CreateTool(p, new RegisteredGateway("BBB"), h);
        using var a = JsonDocument.Parse("""{"mode":"relations","entityId":"entity:a","storeResult":true,"includeReachedEntityDetails":true}""");
        var first = await t.PrepareResultAsync(a.RootElement, default);
        Assert.Equal("rejected", first.ForResponseOwner().Complete!(raw =>
        {
            Assert.Contains("reachedEntities", raw); return ("rejected", false);
        }, default));
        Assert.Empty(h.SnapshotMostRecentFirst());
        var next = await t.PrepareResultAsync(a.RootElement, default);
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var error = Assert.ThrowsAny<OperationCanceledException>(() => next.CompleteDirectCall(cts.Token));
        Assert.Equal(cts.Token, error.CancellationToken); Assert.Empty(h.SnapshotMostRecentFirst());
    }

    [Fact]
    public async Task EntityRegistrationDetails_RequiresEntitiesModeAndChecksLiveMasterBeforeMissing()
    {
        using var provider = Fixture(KnowledgeStoreStatus.Missing);
        var handles = new McpResultHandleStore();

        var wrongMode = await Assert.ThrowsAsync<ToolException>(() => Invoke(
            CreateTool(provider, new RegisteredGateway("AAA"), handles),
            """{"mode":"relations","entityId":"entity:a","includeEntityRegistrationDetails":true}"""));
        Assert.Equal(ToolErrorCodes.InvalidArgument, wrongMode.Code);
        Assert.Equal("includeEntityRegistrationDetails", wrongMode.Parameter);
        Assert.Equal(0, provider.ReadCount);

        var brokenMaster = await Assert.ThrowsAsync<ToolException>(() => Invoke(
            CreateTool(provider, new RegisteredGateway() { MasterUnavailable = true }, handles),
            """{"mode":"entities","includeEntityRegistrationDetails":true}"""));
        Assert.Equal(ToolErrorCodes.DataUnavailable, brokenMaster.Code);
        Assert.Equal(0, provider.ReadCount);

        using var missingOk = JsonDocument.Parse(await Invoke(
            CreateTool(provider, new RegisteredGateway("AAA"), handles),
            """{"mode":"entities","includeEntityRegistrationDetails":true}"""));
        Assert.Equal("missing", missingOk.RootElement.GetProperty("storeStatus").GetString());
        Assert.Equal(0, missingOk.RootElement.GetProperty("unregisteredEntityCount").GetInt32());
        Assert.Equal(0, missingOk.RootElement.GetProperty("unresolvedEntityCount").GetInt32());
        Assert.Empty(missingOk.RootElement.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task EntityRegistrationDetails_SeparatesDictionaryAndLiveRegistrationAndCountsWithoutChangingDefault()
    {
        using var fixture = Fixture();
        KnowledgeSnapshot baseline = await fixture.GetSnapshotAsync();
        var invalidRow = baseline.Entities[1] with { EntityId = "entity:invalid", CanonicalSymbol = "X/Y", IsRegistered = true };
        var staleRegisteredRow = baseline.Entities[2] with { EntityId = "entity:stale", CanonicalSymbol = "STALE", IsRegistered = true };
        using var provider = new StubProvider(baseline with
        {
            Entities = baseline.Entities.Add(invalidRow).Add(staleRegisteredRow),
        });
        var gateway = new RegisteredGateway("AAA", "BBB", "CCC");
        var handles = new McpResultHandleStore();
        var tool = CreateTool(provider, gateway, handles);

        string defaultJson = await Invoke(tool, """{"mode":"entities"}""");
        using var defaultDoc = JsonDocument.Parse(defaultJson);
        Assert.False(defaultDoc.RootElement.TryGetProperty("unregisteredEntityCount", out _));
        Assert.Equal(0, gateway.ReadCount);

        using var detailed = JsonDocument.Parse(await Invoke(
            tool,
            """{"mode":"entities","includeEntityRegistrationDetails":true,"storeResult":true}"""));
        var root = detailed.RootElement;
        // UNREG (dict=false), CURRENCY (dict=true, not live), STALE (dict=true, not live) -> 3 unregistered; X/Y -> 1 unresolved.
        Assert.Equal(3, root.GetProperty("unregisteredEntityCount").GetInt32());
        Assert.Equal(1, root.GetProperty("unresolvedEntityCount").GetInt32());

        var byId = root.GetProperty("items").EnumerateArray().ToDictionary(e => e.GetProperty("entityId").GetString()!);
        Assert.Equal("BBB", byId["entity:b"].GetProperty("resolvedSymbol").GetString());
        Assert.True(byId["entity:b"].GetProperty("dictionaryIsRegistered").GetBoolean());
        Assert.True(byId["entity:b"].GetProperty("isLiveRegistered").GetBoolean());
        Assert.Equal(JsonValueKind.Null, byId["entity:b"].GetProperty("unresolvedReason").ValueKind);

        Assert.Equal("STALE", byId["entity:stale"].GetProperty("resolvedSymbol").GetString());
        Assert.True(byId["entity:stale"].GetProperty("dictionaryIsRegistered").GetBoolean());
        Assert.False(byId["entity:stale"].GetProperty("isLiveRegistered").GetBoolean());

        Assert.Equal("UNREG", byId["entity:unregistered"].GetProperty("resolvedSymbol").GetString());
        Assert.False(byId["entity:unregistered"].GetProperty("dictionaryIsRegistered").GetBoolean());
        Assert.False(byId["entity:unregistered"].GetProperty("isLiveRegistered").GetBoolean());

        Assert.Equal(JsonValueKind.Null, byId["entity:invalid"].GetProperty("resolvedSymbol").ValueKind);
        Assert.True(byId["entity:invalid"].GetProperty("dictionaryIsRegistered").GetBoolean());
        Assert.Equal(JsonValueKind.Null, byId["entity:invalid"].GetProperty("isLiveRegistered").ValueKind);
        Assert.Equal("no_valid_canonical_symbol", byId["entity:invalid"].GetProperty("unresolvedReason").GetString());

        // EC1705-U1 = A1: result handle strictly retains registered canonical symbols only,
        // and preloaded live master is reused without a duplicate gateway read.
        Assert.Equal(new[] { "AAA", "BBB", "CCC" }, handles.ResolveSymbols(ResultId(detailed), 0, 10));
        Assert.Equal(1, gateway.ReadCount);
    }

    private static readonly Dictionary<string, string> ModeFields = new(StringComparer.Ordinal)
    {
        ["relations"] = "asOf layerScope storeResult symbolsFromResultId resultOffset resultLimit resolveUnregisteredSymbols includeReachedEntityDetails symbol entityId relationTypes direction maxHops minValue maxValue valueUnit minConfidence",
        ["tags"] = "asOf layerScope storeResult symbol axis tagIds sensitivitySign minConfidence",
        ["entities"] = "storeResult includeEntityRegistrationDetails query symbol entityId isRegistered",
        ["saved_queries"] = "id query includePresets"
    };

    private static (string[] Extra, string[] Missing) Differences(IEnumerable<string> schema, IEnumerable<string> allowed) =>
        (schema.Except(allowed, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
         allowed.Except(schema, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());

    [Fact]
    public void ModeContract_MatchesNativeSchemaAndEveryMembership()
    {
        using var provider = Fixture();
        var tool = CreateTool(provider, new RegisteredGateway(), new McpResultHandleStore());
        using var document = JsonDocument.Parse(tool.InputSchemaJson);
        JsonElement props = document.RootElement.GetProperty("properties");
        var schema = props.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(ModeFields.Keys.Order(StringComparer.Ordinal), props.GetProperty("mode").GetProperty("enum")
            .EnumerateArray().Select(item => item.GetString()).Order(StringComparer.Ordinal));
        string[] host = [McpEnvelopeOptions.ResponseFormatArgument, McpEnvelopeOptions.MaxResponseTokensArgument];
        foreach (string key in host) Assert.DoesNotContain(key, schema);
        Assert.True(schema.Remove("mode"));
        schema.ExceptWith(host);
        var union = QueryKnowledgeTool.AllowedModes.Keys.Where(key => key != "mode").ToHashSet(StringComparer.Ordinal);
        var (extra, missing) = Differences(schema, union);
        Assert.True(extra.Length == 0 && missing.Length == 0,
            $"Schema only: {string.Join(", ", extra)}; allowlist only: {string.Join(", ", missing)}");
        // Independent mutations on each side must yield the offending name and direction.
        Assert.Equal(new[] { "futureField" }, Differences(schema.Append("futureField"), union).Extra);
        Assert.Equal(new[] { "futureField" }, Differences(schema, union.Append("futureField")).Missing);
        foreach (var (mode, fields) in ModeFields)
        {
            var expected = fields.Split(' ').Append("offset").Append("limit").Append("mode").ToHashSet(StringComparer.Ordinal);
            foreach (string key in union.Append("mode").Concat(expected).Concat(host).Distinct(StringComparer.Ordinal))
            {
                var args = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { [key] = null });
                void Check() => QueryKnowledgeTool.ValidateModeArguments(args, mode, QueryKnowledgeTool.AllowedModes);
                if (expected.Contains(key)) Check();
                else
                {
                    var error = Assert.Throws<ToolException>(Check);
                    Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
                    Assert.Equal(key, error.Parameter);
                    Assert.Equal($"Argument '{key}' is not allowed for mode '{mode}'.", error.Message);
                }
            }
        }
    }

    // All dependencies fail the test immediately if validation reaches them.
    public class UnexpectedRead : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"Unexpected downstream call: {targetMethod?.Name}");
    }

    private static T NoReads<T>() where T : class => DispatchProxy.Create<T, UnexpectedRead>();

    private static QueryKnowledgeTool NoReadTool(McpResultHandleStore handles) => new(
        NoReads<IReadOnlyMarketDataSource>(), NoReads<IKnowledgeSnapshotProvider>(),
        NoReads<IRelationGraphQueryService>(), NoReads<IStructuredTagQueryService>(),
        NoReads<IReadOnlyTemplateSource>(), NoReads<IRelationPresetCatalog>(), handles, new McpLimits());

    [Theory]
    [InlineData("relations")]
    [InlineData("tags")]
    [InlineData("entities")]
    [InlineData("saved_queries")]
    public async Task DirectAndPreparedRejectEachMisplacedEnvelopeKeyWithoutReads(string mode)
    {
        var handles = new McpResultHandleStore();
        var tool = NoReadTool(handles);
        foreach (var (key, value) in new (string, object?)[]
        {
            (McpEnvelopeOptions.ResponseFormatArgument, "text-only"), (McpEnvelopeOptions.ResponseFormatArgument, null),
            (McpEnvelopeOptions.MaxResponseTokensArgument, McpResponseTokenLimits.Minimum), (McpEnvelopeOptions.MaxResponseTokensArgument, null)
        })
        {
            var args = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["mode"] = mode, [key] = value });
            foreach (Func<Task> call in new Func<Task>[] { () => tool.InvokeAsync(args, default), () => tool.PrepareResultAsync(args, default) })
            {
                var error = await Assert.ThrowsAsync<ToolException>(call);
                Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
                Assert.Equal(key, error.Parameter);
                Assert.Equal($"Argument '{key}' is not allowed for mode '{mode}'.", error.Message);
            }
        }
        Assert.Empty(handles.SnapshotMostRecentFirst());
    }

    [Theory]
    [InlineData("""{"mode":"saved_queries","storeResult":false,"asOf":null}""", "asOf")]
    [InlineData("""{"mode":"saved_queries","asOf":"private","storeResult":false}""", "asOf")]
    [InlineData("""{"mode":"tags","includeReachedEntityDetails":false}""", "includeReachedEntityDetails")]
    [InlineData("""{"mode":"relations","query":""}""", "query")]
    [InlineData("""{"mode":"entities","tagIds":[]}""", "tagIds")]
    [InlineData("""{"mode":"entities","maxHops":0}""", "maxHops")]
    [InlineData("""{"mode":"entities","layerScope":null}""", "layerScope")]
    [InlineData("""{"mode":"entities","Symbol":"private"}""", "Symbol")]
    [InlineData("""{"mode":"tags","unknown":"private"}""", "unknown")]
    [InlineData("""{"mode":"relations","symbolsFromResultId":"res_missing","axis":"theme"}""", "axis")]
    [InlineData("""{"mode":"BAD","asOf":false}""", "mode")]
    public async Task ModeAndKeyPrecedeParsingHandlesAndAllSources(string raw, string key)
    {
        var handles = new McpResultHandleStore();
        using var args = JsonDocument.Parse(raw);
        var error = await Assert.ThrowsAsync<ToolException>(() => NoReadTool(handles).InvokeAsync(args.RootElement, default));
        Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
        Assert.Equal(key, error.Parameter);
        if (key != "mode") Assert.Equal($"Argument '{key}' is not allowed for mode '{args.RootElement.GetProperty("mode").GetString()}'.", error.Message);
        Assert.Empty(handles.SnapshotMostRecentFirst());
    }

    [Theory]
    [InlineData("""{"mode":"relations","offset":0,"offset":0}""", "offset", null)]
    [InlineData("""{"mode":"tags","offset":0,"offset":0}""", "offset", null)]
    [InlineData("""{"mode":"entities","offset":0,"offset":0}""", "offset", null)]
    [InlineData("""{"mode":"saved_queries","offset":0,"offset":0}""", "offset", null)]
    [InlineData("""{"mode":"saved_queries","includePresets":false,"includePresets":true}""", "includePresets", null)]
    [InlineData("""{"mode":"saved_queries","includePresets":true,"includePresets":false}""", "includePresets", null)]
    [InlineData("""{"mode":"saved_queries","includePresets":false,"includePresets":false}""", "includePresets", null)]
    [InlineData("""{"mode":"saved_queries","includePresets":null,"includePresets":null}""", "includePresets", null)]
    [InlineData("""{"mode":"saved_queries","incl\u0075dePresets":false,"includePresets":false,"includePresets":true}""", "includePresets", null)]
    [InlineData("""{"mode":"entities","query":"","query":""}""", "query", null)]
    [InlineData("""{"mode":"tags","tagIds":["x"],"tagIds":["x"]}""", "tagIds", null)]
    [InlineData("""{"mode":"tags","mode":"tags"}""", "mode", null)]
    [InlineData("""{"m\u006fde":"tags","mode":"entities"}""", "mode", null)]
    [InlineData("""{"mode":"entities","mode":"tags","offset":0,"offset":0}""", "mode", null)]
    [InlineData("""{"offset":0,"offset":0,"mode":"tags","mode":"entities"}""", "mode", null)]
    [InlineData("""{"mode":"tags","offset":0,"offset":1,"limit":1,"limit":2}""", "limit", null)]
    [InlineData("""{"mode":"tags","limit":1,"limit":2,"offset":0,"offset":1}""", "limit", null)]
    [InlineData("""{"mode":"bad","offset":0,"offset":1}""", "mode", "Unsupported mode 'bad'.")]
    [InlineData("""{"offset":0,"offset":1}""", "mode", "Argument 'mode' is required.")]
    [InlineData("""{"mode":"saved_queries","includePresets":false,"includePresets":true,"symbol":"BBB","axis":"theme"}""", "axis", "Argument 'axis' is not allowed for mode 'saved_queries'.")]
    [InlineData("""{"mode":"saved_queries","axis":"theme","symbol":"BBB","includePresets":false,"includePresets":true}""", "axis", "Argument 'axis' is not allowed for mode 'saved_queries'.")]
    [InlineData("""{"mode":"saved_queries","IncludePresets":false,"includePresets":false}""", "IncludePresets", "Argument 'IncludePresets' is not allowed for mode 'saved_queries'.")]
    public async Task DuplicateMembersUseDeterministicLocalPrecedenceWithoutReads(string raw, string key, string? otherError)
    {
        using var args = JsonDocument.Parse(raw);
        var handles = new McpResultHandleStore();
        var tool = NoReadTool(handles);
        foreach (Func<Task> call in new Func<Task>[] { () => tool.InvokeAsync(args.RootElement, default), () => tool.PrepareResultAsync(args.RootElement, default) })
        {
            var error = await Assert.ThrowsAsync<ToolException>(call);
            Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
            Assert.Equal(key, error.Parameter);
            Assert.Equal(otherError ?? $"Duplicate argument '{key}'.", error.Message);
        }
        Assert.Empty(handles.SnapshotMostRecentFirst());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuplicateRuleIsTargetLocalAndPreservesHostSchemaPrecedence(bool proxy)
    {
        using var runtime = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(_tempDir),
            new LogSink(new StringWriter(), quiet: true), progressiveDiscovery: proxy);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, default);
        async Task<JsonDocument> Call(string target, string raw) => (await McpTestSupport.CallAsync(runtime.Dispatcher,
            proxy ? InvokeToolProxyTool.ToolName : target, proxy ? "{\"toolName\":" + JsonSerializer.Serialize(target) + ",\"arguments\":" + raw + "}" : raw))!;
        foreach (var (raw, key, message) in new[]
        {
            ("""{"mode":"saved_queries","includePresets":false,"includePresets":true}""", "includePresets", "Duplicate argument 'includePresets'."),
            ("""{"mode":"tags","mode":"entities"}""", "mode", "Duplicate argument 'mode'."),
            ("""{"mode":"entities","mode":"bad"}""", "mode", "Argument 'mode' has an unsupported value."),
            ("""{"mode":"saved_queries","includePresets":false,"includePresets":"false"}""", "includePresets", "Argument 'includePresets' must be of type boolean."),
            ("""{"mode":"tags","mode":"tags","bogus":0}""", "bogus", "Unknown argument 'bogus'.")
        })
        {
            using var response = await Call(QueryKnowledgeTool.ToolName, raw);
            Assert.True(McpTestSupport.IsError(response));
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(response));
            var error = McpTestSupport.Structured(response);
            Assert.Equal((proxy ? "arguments." : "") + key, error.GetProperty("param").GetString());
            Assert.Equal(message, error.GetProperty("message").GetString());
        }
        using var valid = await Call(QueryKnowledgeTool.ToolName, """{"mode":"saved_queries","includePresets":false}""");
        Assert.False(McpTestSupport.IsError(valid));
        Assert.Equal("saved_queries", McpTestSupport.Structured(valid).GetProperty("mode").GetString());
        if (!proxy)
        {
            using var single = await Call("sa_get_capabilities", """{"includeIndicators":false,"includeExecutionContracts":false}""");
            using var repeated = await Call("sa_get_capabilities", """{"includeIndicators":false,"includeExecutionContracts":false,"includeExecutionContracts":false}""");
            Assert.False(McpTestSupport.IsError(single));
            Assert.False(McpTestSupport.IsError(repeated));
            Assert.Equal(McpTestSupport.Structured(single).GetRawText(), McpTestSupport.Structured(repeated).GetRawText());
        }
    }

    [Fact]
    public async Task DuplicateItemsInsideTagArrayRemainValid()
    {
        using var provider = Fixture();
        var tool = CreateTool(provider, new RegisteredGateway("BBB"), new McpResultHandleStore());
        using var single = JsonDocument.Parse(await Invoke(tool, """{"mode":"tags","tagIds":["abc"]}"""));
        using var repeated = JsonDocument.Parse(await Invoke(tool, """{"mode":"tags","tagIds":["abc","abc"]}"""));
        Assert.Equal(single.RootElement.GetRawText(), repeated.RootElement.GetRawText());
    }

    [Fact]
    public async Task ProxyEnvelopeOwnsItsOverridesAndRejectsNestedOnes()
    {
        using var runtime = McpServerComposition.Create(McpTestSupport.EmptyDataConfiguration(_tempDir),
            new LogSink(new StringWriter(), quiet: true), progressiveDiscovery: true);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, default);
        async Task<JsonDocument> Proxy(object args) =>
            (await McpTestSupport.CallAsync(runtime.Dispatcher, InvokeToolProxyTool.ToolName, JsonSerializer.Serialize(args)))!;
        using var valid = await Proxy(new { toolName = QueryKnowledgeTool.ToolName, arguments = new { mode = "saved_queries", includePresets = false },
            responseFormat = "text-only", maxResponseTokens = McpResponseTokenLimits.Minimum });
        Assert.False(McpTestSupport.IsError(valid));
        var result = McpTestSupport.Result(valid);
        Assert.False(result.TryGetProperty("structuredContent", out _));
        using var body = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        Assert.Equal("saved_queries", body.RootElement.GetProperty("mode").GetString());
        foreach (var (key, value) in new (string, object)[] { ("responseFormat", "text-only"), ("maxResponseTokens", McpResponseTokenLimits.Minimum) })
        {
            using var invalid = await Proxy(new { toolName = QueryKnowledgeTool.ToolName,
                arguments = new Dictionary<string, object> { ["mode"] = "saved_queries", [key] = value } });
            Assert.Equal(ToolErrorCodes.InvalidArgument, McpTestSupport.ErrorCodeOf(invalid));
            Assert.Equal("arguments." + key, McpTestSupport.Structured(invalid).GetProperty("param").GetString());
        }
    }

    [Fact]
    public async Task SavedQueries_PageBoundsUseFilteredCountAndRetainOwningDefaults()
    {
        using var provider = Fixture();
        var handles = new McpResultHandleStore();
        var source = new FileReadOnlyTemplateSource(_tempDir, searchQueryDirectory: _tempDir);
        var tool = new QueryKnowledgeTool(new RegisteredGateway(), provider, new RelationGraphQueryService(provider),
            new StructuredTagQueryService(provider), source, new EmbeddedRelationPresetCatalog(), handles, new McpLimits());
        foreach (int n in new[] { 3, 1, 2 })
        {
            var template = new SearchQueryTemplate { Id = new Guid(n, 0, 0, new byte[8]), Name = $"q{n}" };
            await File.WriteAllTextAsync(Path.Combine(_tempDir, template.Id + ".json"), JsonSerializer.Serialize(template));
        }
        foreach (int offset in new[] { 1, 3 })
        {
            string input = JsonSerializer.Serialize(new { mode = "saved_queries", includePresets = false, offset, limit = 1 });
            using var response = JsonDocument.Parse(await Invoke(tool, input));
            _output.WriteLine($"{input} -> {response.RootElement.GetRawText()}");
            JsonElement root = response.RootElement;
            Assert.Equal(3, root.GetProperty("totalCount").GetInt32());
            Assert.Equal(offset, root.GetProperty("offset").GetInt32());
            Assert.Equal(1, root.GetProperty("limit").GetInt32());
            Assert.Equal(offset == 1 ? 1 : 0, root.GetProperty("returnedCount").GetInt32());
            Assert.Equal(offset == 1, root.GetProperty("hasMore").GetBoolean());
            var page = root.GetProperty("items").EnumerateArray().ToArray();
            if (offset == 1) Assert.Equal("00000002-0000-0000-0000-000000000000", Assert.Single(page).GetProperty("id").GetString());
            else Assert.Empty(page);
        }
        Assert.Equal(await Invoke(tool, """{"mode":"saved_queries"}"""), await Invoke(tool, """{"mode":"saved_queries","includePresets":true,"offset":0,"limit":20}"""));
        foreach (var (raw, key) in new[] { ("""{"mode":"saved_queries","offset":-1}""", "offset"), ("""{"mode":"saved_queries","limit":0}""", "limit") })
        {
            var error = await Assert.ThrowsAsync<ToolException>(() => Invoke(NoReadTool(handles), raw));
            Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
            Assert.Equal(key, error.Parameter);
        }
        Assert.Empty(handles.SnapshotMostRecentFirst());
        Assert.Equal(0, provider.ReadCount);
    }

    [Fact]
    public async Task SavedQueries_TokenLimitAdviceDoesNotRecommendAForbiddenField()
    {
        using var provider = Fixture();
        var handles = new McpResultHandleStore();
        var source = new FileReadOnlyTemplateSource(_tempDir, searchQueryDirectory: _tempDir);
        var tool = new QueryKnowledgeTool(new RegisteredGateway(), provider, new RelationGraphQueryService(provider),
            new StructuredTagQueryService(provider), source, new EmbeddedRelationPresetCatalog(), handles, new McpLimits());
        string largeQuery = new('Q', 8 * McpResponseTokenLimits.Minimum);
        var large = new SearchQueryTemplate { Id = new Guid(1, 0, 0, new byte[8]), Name = "large", QueryText = largeQuery };
        var small = new SearchQueryTemplate { Id = new Guid(2, 0, 0, new byte[8]), Name = "small", QueryText = "short query" };
        foreach (var template in new[] { large, small })
            await File.WriteAllTextAsync(Path.Combine(_tempDir, template.Id + ".json"), JsonSerializer.Serialize(template));

        const string args = """{"mode":"saved_queries","includePresets":false}""";
        var normal = await McpTestSupport.InitializedAsync(new[] { tool });
        using var complete = (await McpTestSupport.CallAsync(normal, QueryKnowledgeTool.ToolName, args))!;
        Assert.False(McpTestSupport.IsError(complete));
        Assert.Equal(largeQuery, McpTestSupport.Structured(complete).GetProperty("items")[0].GetProperty("queryText").GetString());

        var constrained = await McpTestSupport.InitializedAsync(new[] { tool },
            new McpLimits { MaxResponseTokens = McpResponseTokenLimits.Minimum });
        using var refused = (await McpTestSupport.CallAsync(constrained, QueryKnowledgeTool.ToolName, args))!;
        Assert.Equal(ToolErrorCodes.LimitExceeded, McpTestSupport.ErrorCodeOf(refused));
        JsonElement error = McpTestSupport.Structured(refused);
        Assert.Contains($"limit of {McpResponseTokenLimits.Minimum} tokens", error.GetProperty("message").GetString());
        string hint = error.GetProperty("hint").GetString()!;
        Assert.Equal("Narrow mode filters, reduce limit.", hint);
        Assert.DoesNotContain("storeResult", hint, StringComparison.Ordinal);
        _output.WriteLine(error.GetRawText());

        using var filtered = (await McpTestSupport.CallAsync(constrained, QueryKnowledgeTool.ToolName,
            """{"mode":"saved_queries","includePresets":false,"query":"small"}"""))!;
        Assert.False(McpTestSupport.IsError(filtered));
        JsonElement item = Assert.Single(McpTestSupport.Structured(filtered).GetProperty("items").EnumerateArray());
        Assert.Equal(small.Id.ToString("D"), item.GetProperty("id").GetString());
        Assert.Equal(small.QueryText, item.GetProperty("queryText").GetString());
        Assert.Empty(handles.SnapshotMostRecentFirst());
        Assert.Equal(0, provider.ReadCount);
    }

    private QueryKnowledgeTool CreateTool(IKnowledgeSnapshotProvider provider, RegisteredGateway gateway, McpResultHandleStore handles) =>
        new(gateway, provider, new RelationGraphQueryService(provider), new StructuredTagQueryService(provider),
            new FileReadOnlyTemplateSource(_tempDir), new EmbeddedRelationPresetCatalog(), handles, new McpLimits());

    private static Task<string> Invoke(QueryKnowledgeTool tool, string args)
    {
        // Clone so the element remains valid when the asynchronous call reads it.
        using JsonDocument document = JsonDocument.Parse(args);
        return tool.InvokeAsync(document.RootElement.Clone(), CancellationToken.None);
    }

    private static string ResultId(JsonDocument document) => document.RootElement.GetProperty("resultId").GetString()!;

    private static StubProvider Fixture(KnowledgeStoreStatus entityStatus = KnowledgeStoreStatus.Ok)
    {
        var date = new DateOnly(2026, 12, 1);
        var time = new DateTime(2026, 12, 1, 13, 0, 0, DateTimeKind.Utc);
        RelationEdge Edge(string from, string to, RelationValueUnit unit = RelationValueUnit.Ratio, decimal confidence = 0.9m) =>
            new(RelationEdge.CurrentSchemaVersion, from, to, "supplies", 0.25m, unit, date, "fixture", confidence, null, time);
        EntityDictionaryEntry Entity(string id, string canonical, bool registered = true) =>
            new(EntityDictionaryEntry.CurrentSchemaVersion, id, canonical, id, EntityKind.ListedCompany, ImmutableArray.Create(canonical),
                null, null, registered, 0, false, "fixture", time);
        var edges = ImmutableArray.Create(
            Edge("entity:a", "entity:b"), Edge("entity:c", "entity:a"),
            Edge("entity:a", "entity:unregistered", confidence: 0.7m),
            Edge("entity:a", "entity:currency", RelationValueUnit.Usd),
            Edge("entity:a", "OPAQUE", confidence: 0.6m));
        var rows = entityStatus == KnowledgeStoreStatus.Ok
            ? ImmutableArray.Create(Entity("entity:a", "AAA"), Entity("entity:b", "bbb"), Entity("entity:c", "CCC"),
                Entity("entity:unregistered", "UNREG", false), Entity("entity:currency", "CURRENCY"))
            : ImmutableArray<EntityDictionaryEntry>.Empty;
        return new(new KnowledgeSnapshot(
            new(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing, edges, ImmutableArray<RelationEdge>.Empty),
            new(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing,
                ImmutableArray.Create(
                    new StructuredTagRecord(1, "AAA", StructuredTagAxis.Theme, "fixture", null, date, "fixture", "fixture", 1m, null, time),
                    new StructuredTagRecord(1, "ZZZ", StructuredTagAxis.Theme, "fixture", null, date, "fixture", "fixture", 1m, null, time)),
                ImmutableArray<StructuredTagRecord>.Empty),
            entityStatus, rows, KnowledgeStoreStatus.Missing, ImmutableArray<SummaryProvenanceRecord>.Empty, ImmutableArray<string>.Empty));
    }

    private sealed class RegisteredGateway(params string[] symbols) : IReadOnlyMarketDataSource
    {
        public int ReadCount { get; private set; }
        public int AvailableReadCount { get; private set; }
        public bool MasterUnavailable { get; init; }

        public Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
        {
            AvailableReadCount++;
            return Task.FromResult<IReadOnlyList<string>>(symbols);
        }

        public Task<IReadOnlyList<string>> GetVerifiedRegisteredTickersAsync(CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return MasterUnavailable
                ? Task.FromException<IReadOnlyList<string>>(new DataUnavailableException("The fixture master is unavailable."))
                : Task.FromResult<IReadOnlyList<string>>(symbols);
        }

        public Task<TickerMetadata?> TryGetStoredMetadataAsync(string canonicalSymbol, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string canonicalSymbol, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubProvider(KnowledgeSnapshot snapshot) : IKnowledgeSnapshotProvider
    {
        public int ReadCount { get; private set; }

        public Task<KnowledgeSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return Task.FromResult(snapshot);
        }

        public void Dispose() { }
    }

    [Fact]
    public async Task InvokeAsync_SavedQueriesMode_ReturnsPresetsAndRejectsStoreResult()
    {
        using var provider = new ParquetKnowledgeSnapshotProvider(_tempDir);
        var tool = new QueryKnowledgeTool(
            new RegisteredGateway(),
            provider,
            new RelationGraphQueryService(provider),
            new StructuredTagQueryService(provider),
            new FileReadOnlyTemplateSource(_tempDir),
            new EmbeddedRelationPresetCatalog(),
            new McpResultHandleStore(),
            new McpLimits());

        using JsonDocument req = JsonDocument.Parse("{\"mode\":\"saved_queries\",\"includePresets\":true}");
        string raw = await tool.InvokeAsync(req.RootElement, default);
        using JsonDocument resp = JsonDocument.Parse(raw);

        Assert.Equal("saved_queries", resp.RootElement.GetProperty("mode").GetString());
        Assert.Equal("ok", resp.RootElement.GetProperty("storeStatus").GetString());
        Assert.True(resp.RootElement.GetProperty("totalCount").GetInt32() > 0);

        using JsonDocument badReq = JsonDocument.Parse("{\"mode\":\"saved_queries\",\"storeResult\":true}");
        ToolException ex = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(badReq.RootElement, default));
        Assert.Equal(ToolErrorCodes.InvalidArgument, ex.Code);
    }

    [Theory]
    [InlineData("{\"mode\":\"entities\",\"storeResult\":true}")]
    [InlineData("{\"mode\":\"tags\",\"storeResult\":true}")]
    [InlineData("{\"mode\":\"relations\",\"symbol\":\"7203-T\",\"storeResult\":true}")]
    public async Task InvokeAsync_OverBudgetIsLimitErrorRatherThanAnEmptyResult(string args)
    {
        const string oversizedFile = "This input already exceeds the one-byte host budget.";
        await File.WriteAllTextAsync(Path.Combine(_tempDir, ParquetKnowledgeSnapshotProvider.RelationsFileName), oversizedFile);
        using var provider = new ParquetKnowledgeSnapshotProvider(_tempDir, new SearchMemoryBudgetCoordinator(hostEffectiveWorkingBudgetBytes: 1));
        var tool = new QueryKnowledgeTool(new RegisteredGateway(), provider, new RelationGraphQueryService(provider), new StructuredTagQueryService(provider),
            new FileReadOnlyTemplateSource(_tempDir), new EmbeddedRelationPresetCatalog(), new McpResultHandleStore(), new McpLimits());

        using JsonDocument request = JsonDocument.Parse(args);
        ToolException exception = await Assert.ThrowsAsync<ToolException>(() => tool.InvokeAsync(request.RootElement, default));

        Assert.Equal(ToolErrorCodes.LimitExceeded, exception.Code);
        Assert.Single(Directory.GetFiles(_tempDir));
    }
}