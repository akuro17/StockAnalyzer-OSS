#nullable enable
using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class StructuredTagQueryServiceTests
{
    private sealed class StubKnowledgeProvider : IKnowledgeSnapshotProvider
    {
        private readonly KnowledgeSnapshot _snapshot;
        public StubKnowledgeProvider(KnowledgeSnapshot snapshot) => _snapshot = snapshot;
        public Task<KnowledgeSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) => Task.FromResult(_snapshot);
        public void Dispose() { }
    }

    [Fact]
    public async Task QueryAsync_FiltersByAxisTagAndSensitivitySign()
    {
        var d = new DateOnly(2026, 12, 1);
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var tags = ImmutableArray.Create(
            new StructuredTagRecord(1, "7203-T", StructuredTagAxis.Sensitivity, "fx_usdjpy", 1, d, "auto", "auto", 0.9m, null, t),
            new StructuredTagRecord(1, "9984-T", StructuredTagAxis.Sensitivity, "fx_usdjpy", -1, d, "auto", "auto", 0.8m, null, t),
            new StructuredTagRecord(1, "7203-T", StructuredTagAxis.Theme, "ev_battery", null, d, "auto", "auto", 0.95m, null, t));

        var snap = new KnowledgeSnapshot(
            new KnowledgeStorePairSnapshot<RelationEdge>(KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing, ImmutableArray<RelationEdge>.Empty, ImmutableArray<RelationEdge>.Empty),
            new KnowledgeStorePairSnapshot<StructuredTagRecord>(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing, tags, ImmutableArray<StructuredTagRecord>.Empty),
            KnowledgeStoreStatus.Missing, ImmutableArray<EntityDictionaryEntry>.Empty,
            KnowledgeStoreStatus.Missing, ImmutableArray<SummaryProvenanceRecord>.Empty,
            ImmutableArray<string>.Empty);

        var service = new StructuredTagQueryService(new StubKnowledgeProvider(snap));
        StructuredTagQueryResult res = await service.QueryAsync(new StructuredTagQueryRequest(
            Axis: StructuredTagAxis.Sensitivity,
            TagIds: new[] { "fx_usdjpy" },
            SensitivitySign: 1));

        Assert.Equal(KnowledgeStoreStatus.Ok, res.StoreStatus);
        StructuredTagRecord item = Assert.Single(res.Items);
        Assert.Equal("7203-T", item.CanonicalSymbol);
        Assert.Single((await service.QueryAsync(new StructuredTagQueryRequest(MinConfidence: 0.95m))).Items);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.QueryAsync(new StructuredTagQueryRequest(MinConfidence: 1.01m)));
    }
}