#nullable enable
using System;
using System.Collections.Immutable;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class RelationGraphBfsBoundaryTests
{
    private sealed class StubProvider : IKnowledgeSnapshotProvider
    {
        private readonly KnowledgeSnapshot _snap;
        public StubProvider(KnowledgeSnapshot snap) => _snap = snap;
        public Task<KnowledgeSnapshot> GetSnapshotAsync(CancellationToken ct = default) => Task.FromResult(_snap);
        public void Dispose() { }
    }

    [Fact]
    public async Task QueryAsync_EnforcesMultiHopRelationTypesAndPrunesCycles()
    {
        var d = new DateOnly(2026, 12, 1);
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var edges = ImmutableArray.Create(
            new RelationEdge(1, "A", "B", "supplier", 0.5m, RelationValueUnit.Ratio, d, "s", 0.9m, null, t),
            new RelationEdge(1, "B", "C", "supplier", 0.4m, RelationValueUnit.Ratio, d, "s", 0.8m, null, t),
            new RelationEdge(1, "C", "A", "supplier", 0.3m, RelationValueUnit.Ratio, d, "s", 0.7m, null, t));

        var snap = new KnowledgeSnapshot(
            new KnowledgeStorePairSnapshot<RelationEdge>(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing, edges, ImmutableArray<RelationEdge>.Empty),
            new KnowledgeStorePairSnapshot<StructuredTagRecord>(KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing, ImmutableArray<StructuredTagRecord>.Empty, ImmutableArray<StructuredTagRecord>.Empty),
            KnowledgeStoreStatus.Missing, ImmutableArray<EntityDictionaryEntry>.Empty,
            KnowledgeStoreStatus.Missing, ImmutableArray<SummaryProvenanceRecord>.Empty,
            ImmutableArray<string>.Empty);

        var svc = new RelationGraphQueryService(new StubProvider(snap));

        // maxHops >= 2 without relationTypes -> InvalidArgument
        RelationGraphQueryResult invalid = await svc.QueryAsync(new RelationGraphQueryRequest(new[] { "A" }, MaxHops: 2));
        Assert.Equal(RelationGraphQueryError.InvalidArgument, invalid.Error);

        // maxHops > cap -> LimitExceeded
        RelationGraphQueryResult tooDeep = await svc.QueryAsync(new RelationGraphQueryRequest(new[] { "A" }, RelationTypes: new[] { "supplier" }, MaxHops: 4, CoreMaxHopsCap: 3));
        Assert.Equal(RelationGraphQueryError.LimitExceeded, tooDeep.Error);

        // Valid 2-hop outbound BFS with cycle pruning
        RelationGraphQueryResult ok = await svc.QueryAsync(new RelationGraphQueryRequest(
            new[] { "A" },
            RelationTypes: new[] { "supplier" },
            Direction: RelationDirection.Outbound,
            MaxHops: 2));

        Assert.Equal(RelationGraphQueryError.None, ok.Error);
        Assert.Equal(2, ok.Items.Count);
        Assert.Equal(1, ok.Items[0].HopDepth);
        Assert.Equal(2, ok.Items[1].HopDepth);
        Assert.Equal(3, ok.Stats.VisitedNodeCount);

        // A numerically equal USD edge could never be traversed by a ratio query.
        var mixed = snap with
        {
            Relations = snap.Relations with
            {
                BaseRows = edges.Add(new RelationEdge(1, "A", "USD-ID", "supplier", 0.5m,
                    RelationValueUnit.Usd, d, "s", 0.9m, null, t)),
            },
        };
        var filtered = await new RelationGraphQueryService(new StubProvider(mixed)).QueryAsync(
            new RelationGraphQueryRequest(new[] { "A" }, RelationTypes: new[] { "supplier" },
                Direction: RelationDirection.Outbound, MaxHops: 2, MinValue: 0.5m, MaxValue: 0.5m,
                ValueUnit: RelationValueUnit.Ratio, MinConfidence: 0.9m));
        Assert.Equal("B", Assert.Single(filtered.Items).Edge.ToEntityId);
        Assert.Equal(2, filtered.Stats.VisitedNodeCount);

        // This reached back-edge is never returned, but a mixed eligibility tie would
        // still make cyclePrunedCount depend on the first stored row.
        var loop = edges[0] with { FromEntityId = "B", ToEntityId = "A", Value = 0.3m };
        var cycleWithTie = snap with
        {
            Relations = snap.Relations with { BaseRows = edges.Add(loop).Add(loop with { Value = 0.8m }) },
        };
        var tiedGraph = new RelationGraphQueryService(new StubProvider(cycleWithTie));
        var wide = new RelationGraphQueryRequest(new[] { "A" }, new[] { "supplier" }, RelationDirection.Outbound, MaxHops: 2);
        var provenPruned = await tiedGraph.QueryAsync(wide);
        Assert.Equal(RelationGraphQueryError.None, provenPruned.Error);
        Assert.Equal(1, provenPruned.Stats.CyclePrunedCount);
        Assert.Equal(2, provenPruned.Items.Count);

        var unprovenPruned = await tiedGraph.QueryAsync(wide with { ValueUnit = RelationValueUnit.Ratio, MinValue = 0.5m });
        Assert.Equal(RelationGraphQueryError.DataUnavailable, unprovenPruned.Error);
        Assert.Empty(unprovenPruned.Items);
        Assert.Empty(unprovenPruned.ReachedCanonicalSymbols);

        foreach (RelationGraphQueryRequest invalidFilter in new[]
        {
            new RelationGraphQueryRequest(new[] { "A" }, MinConfidence: -1m),
            new RelationGraphQueryRequest(new[] { "A" }, ValueUnit: RelationValueUnit.Ratio, MaxValue: 1.1m),
        })
        {
            Assert.Equal(RelationGraphQueryError.InvalidArgument, (await svc.QueryAsync(invalidFilter)).Error);
        }
    }

    private static EntityDictionaryEntry Mapping(string id, string? symbol, bool registered = false) =>
        new(1, id, symbol, id, EntityKind.ListedCompany, ImmutableArray<string>.Empty,
            null, null, registered, 0, false, "fixture", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

    private static RelationEdge Edge(string from, string to, decimal value = 0.25m) =>
        new(1, from, to, "supplier", value, RelationValueUnit.Ratio, new DateOnly(2026, 12, 1),
            "fixture", 0.9m, null, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

    private static KnowledgeSnapshot Snapshot(ImmutableArray<EntityDictionaryEntry> entities, params RelationEdge[] edges) =>
        new(new(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing,
                edges.ToImmutableArray(), ImmutableArray<RelationEdge>.Empty),
            new(KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing,
                ImmutableArray<StructuredTagRecord>.Empty, ImmutableArray<StructuredTagRecord>.Empty),
            KnowledgeStoreStatus.Ok, entities, KnowledgeStoreStatus.Missing,
            ImmutableArray<SummaryProvenanceRecord>.Empty, ImmutableArray<string>.Empty);

    private static RelationGraphQueryRequest OptIn(string symbol = "AAA") =>
        new(new[] { symbol }, Direction: RelationDirection.Outbound)
        {
            StartIsCanonicalSymbol = true,
            ResolveUnregisteredSymbols = true,
        };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptIn_MultipleStartsAreOrdinalAndDuplicatesDoNotExpandTraversal(bool reverse)
    {
        var mappings = ImmutableArray.Create(Mapping("entity:z", "aaa"), Mapping("entity:a", "AAA"),
            Mapping("entity:z", "AAA"), Mapping("entity:b", "BBB", true), Mapping("entity:c", "CCC"),
            Mapping("unrelated", "XYZ"), Mapping("unrelated", "DEF"));
        if (reverse) mappings = mappings.Reverse().ToImmutableArray();
        var snapshot = Snapshot(mappings, Edge("entity:z", "entity:c", 0.125m), Edge("entity:a", "entity:b"));
        var svc = new RelationGraphQueryService(new StubProvider(snapshot));
        var query = OptIn("aaa") with { RegisteredSymbols = new HashSet<string>(new[] { "AAA", "BBB", "CCC" }) };
        var result = await svc.QueryAsync(query);
        Assert.Equal(RelationGraphQueryError.None, result.Error);
        Assert.Equal(new[] { "entity:b", "entity:c" }, result.Items.Select(h => h.Edge.ToEntityId));
        Assert.Equal(new[] { 0.25m, 0.125m }, result.Items.Select(h => h.Edge.Value!.Value));
        Assert.Equal(new RelationTraversalStats(4, 2, 0), result.Stats);
        Assert.Equal(new[] { "BBB" }, result.ReachedCanonicalSymbols);
        var equivalent = await svc.QueryAsync(new RelationGraphQueryRequest(new[] { "entity:a", "entity:z" },
            Direction: RelationDirection.Outbound) { RegisteredSymbols = query.RegisteredSymbols });
        Assert.Equal(JsonSerializer.Serialize(equivalent), JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("BBB", false)]
    [InlineData("BBB", true)]
    [InlineData("invalid symbol!", false)]
    [InlineData("invalid symbol!", true)]
    [InlineData("SYNTH:ABC", false)]
    [InlineData("SYNTH:ABC", true)]
    public async Task OptIn_SelectedAmbiguityFailsClosedRegardlessOfOrder(string? secondSymbol, bool reverse)
    {
        var rows = ImmutableArray.Create(Mapping("selected", "AAA"), Mapping("selected", secondSymbol), Mapping("other", "CCC"));
        if (reverse) rows = rows.Reverse().ToImmutableArray();
        var svc = new RelationGraphQueryService(new StubProvider(Snapshot(rows, Edge("selected", "endpoint"), Edge("other", "endpoint"))));
        var result = await svc.QueryAsync(OptIn());
        Assert.Equal(RelationGraphQueryError.DataUnavailable, result.Error);
        Assert.Empty(result.Items);
        Assert.Empty(result.ReachedCanonicalSymbols);
        var unrelated = await svc.QueryAsync(OptIn("CCC"));
        Assert.Equal(RelationGraphQueryError.None, unrelated.Error);
        Assert.Equal("other", Assert.Single(unrelated.Items).Edge.FromEntityId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid symbol!")]
    [InlineData("SYNTH:ABC")]
    public async Task OptIn_DoesNotTreatEntityIdsOrAliasesAsSymbolsOrUseLiteralFallback(string? canonical)
    {
        var row = Mapping("AAA", canonical) with { Aliases = ImmutableArray.Create("AAA") };
        var svc = new RelationGraphQueryService(new StubProvider(Snapshot(ImmutableArray.Create(row), Edge("AAA", "endpoint"))));
        var query = OptIn();
        var result = await svc.QueryAsync(query);
        Assert.Equal(RelationGraphQueryError.None, result.Error);
        Assert.Empty(result.Items);
        Assert.Equal(new RelationTraversalStats(0, 0, 0), result.Stats);
        var legacy = await svc.QueryAsync(query with { ResolveUnregisteredSymbols = false });
        Assert.Single(legacy.Items);
    }

    [Theory]
    [InlineData(KnowledgeStoreStatus.Missing)]
    [InlineData(KnowledgeStoreStatus.Corrupt)]
    [InlineData(KnowledgeStoreStatus.UnsupportedVersion)]
    public async Task OptIn_RequiresHealthyEvidenceEvenWhenRelationsAreMissing(KnowledgeStoreStatus status)
    {
        var snapshot = Snapshot(ImmutableArray<EntityDictionaryEntry>.Empty) with { EntitiesStatus = status };
        snapshot = snapshot with { Relations = snapshot.Relations with { EffectiveStatus = KnowledgeStoreStatus.Missing } };
        var result = await new RelationGraphQueryService(new StubProvider(snapshot)).QueryAsync(OptIn());
        Assert.Equal(RelationGraphQueryError.DataUnavailable, result.Error);
    }

    [Fact]
    public async Task OptIn_CoreRequiresDirectSingleValidSymbolAndNoHandleRestriction()
    {
        var svc = new RelationGraphQueryService(new StubProvider(Snapshot(ImmutableArray<EntityDictionaryEntry>.Empty)));
        foreach (var query in new[]
        {
            OptIn() with { StartIsCanonicalSymbol = false },
            OptIn() with { AllowedSeedSymbols = new HashSet<string>() },
            OptIn() with { StartEntityIds = new[] { "AAA", "BBB" } },
            OptIn("invalid symbol!"), OptIn("SYNTH:ABC"),
        })
            Assert.Equal(RelationGraphQueryError.InvalidArgument, (await svc.QueryAsync(query)).Error);
    }

    [Fact]
    public async Task OptIn_RegisteredDirectQueryAndDefaultFalseRemainByteEquivalent()
    {
        var snapshot = Snapshot(ImmutableArray.Create(Mapping("a", "AAA", true), Mapping("b", "BBB", true)), Edge("a", "b"));
        var svc = new RelationGraphQueryService(new StubProvider(snapshot));
        var omitted = new RelationGraphQueryRequest(new[] { "AAA" }, Direction: RelationDirection.Outbound)
            { StartIsCanonicalSymbol = true, RegisteredSymbols = new HashSet<string>(new[] { "AAA", "BBB" }) };
        string baseline = JsonSerializer.Serialize(await svc.QueryAsync(omitted));
        Assert.Equal(baseline, JsonSerializer.Serialize(await svc.QueryAsync(omitted with { ResolveUnregisteredSymbols = false })));
        Assert.Equal(baseline, JsonSerializer.Serialize(await svc.QueryAsync(omitted with { ResolveUnregisteredSymbols = true })));
    }
}
