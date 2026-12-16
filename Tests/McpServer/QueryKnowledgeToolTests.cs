using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.Core.Services.Search.Query;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class QueryKnowledgeToolTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "sa_qk_tool_" + Guid.NewGuid().ToString("N"));

    public QueryKnowledgeToolTests()
    {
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