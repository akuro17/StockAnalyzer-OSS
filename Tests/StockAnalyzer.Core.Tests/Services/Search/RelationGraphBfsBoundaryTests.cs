#nullable enable
using System;
using System.Collections.Immutable;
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
}