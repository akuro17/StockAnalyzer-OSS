#nullable enable
using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.ReadOnly.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class ExternalSearchDatasetProviderTests
{
    private sealed class StubProvider : IKnowledgeSnapshotProvider
    {
        private readonly KnowledgeSnapshot _snap;
        public StubProvider(KnowledgeSnapshot snap) => _snap = snap;
        public Task<KnowledgeSnapshot> GetSnapshotAsync(CancellationToken ct = default) => Task.FromResult(_snap);
        public void Dispose() { }
    }

    [Fact]
    public async Task EffectiveDate_UsesAsOfNotIngestionTime_AndKnownZeroHasNoSelectedDate()
    {
        var march = new DateOnly(2026, 3, 31);
        var may = new DateOnly(2026, 5, 15);
        var april = new DateOnly(2026, 4, 1);
        var ingested = new DateTime(2026, 5, 15, 0, 0, 0, DateTimeKind.Utc);
        var edges = ImmutableArray.Create(
            new RelationEdge(1, "7203-T", "6902-T", "supplier", 0.25m, RelationValueUnit.Ratio, march, "fixture", 1m, null, ingested),
            new RelationEdge(1, "7203-T", "6902-T", "supplier", 0.75m, RelationValueUnit.Ratio, may, "fixture", 1m, null, ingested));
        var emptyTags = ImmutableArray<StructuredTagRecord>.Empty;
        var provider = new KnowledgeExternalDatasetProvider(new StubProvider(new(
            new(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing, edges, ImmutableArray<RelationEdge>.Empty),
            new(KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing, emptyTags, emptyTags),
            KnowledgeStoreStatus.Missing, ImmutableArray<EntityDictionaryEntry>.Empty,
            KnowledgeStoreStatus.Missing, ImmutableArray<SummaryProvenanceRecord>.Empty, ImmutableArray<string>.Empty)));

        var request = new ExternalSearchDatasetLookupRequest("search_relations", "outbound_max:supplier:ratio", "7203-T", april);
        var value = await provider.TryGetValueAsync(request);
        Assert.Equal(0.25m, value.NumericValue);
        Assert.Equal(march, value.EffectiveAsOf);
        var absent = await provider.TryGetValueAsync(request with { AsOf = march.AddDays(-1) });
        Assert.Equal(ExternalDatasetLookupStatus.NoDataAsOf, absent.Status);
        var count = await provider.TryGetValueAsync(request with { FieldName = "outbound_count:supplier", AsOf = march.AddDays(-1) });
        Assert.Equal(ExternalDatasetLookupStatus.Ok, count.Status);
        Assert.Equal(0m, count.NumericValue);
        Assert.Null(count.EffectiveAsOf);
    }

    [Fact]
    public async Task EffectiveDate_RelationLookupResolvesOpaqueIdentifiersInBothDirections()
    {
        var march = new DateOnly(2026, 3, 31);
        var april = new DateOnly(2026, 4, 1);
        var may = new DateOnly(2026, 5, 15);
        var ingested = new DateTime(2026, 5, 15, 0, 0, 0, DateTimeKind.Utc);
        var edges = ImmutableArray.Create(
            new RelationEdge(1, "entity:a", "entity:b", "supplier", 0.25m, RelationValueUnit.Ratio, march, "fixture", 1m, null, ingested),
            new RelationEdge(1, "entity:c", "entity:a", "supplier", 0.75m, RelationValueUnit.Ratio, march, "fixture", 1m, null, ingested),
            new RelationEdge(1, "entity:a", "entity:c", "supplier", 0.9m, RelationValueUnit.Ratio, may, "fixture", 1m, null, ingested));
        var entities = ImmutableArray.Create(Entity("entity:a", "AAA", ingested), Entity("entity:b", "BBB", ingested), Entity("entity:c", "CCC", ingested));
        var provider = RelationProvider(edges, KnowledgeStoreStatus.Ok, entities);

        var request = new ExternalSearchDatasetLookupRequest("search_relations", "outbound_max:supplier:ratio", "AAA", april);
        var outbound = await provider.TryGetValueAsync(request);
        Assert.Equal(ExternalDatasetLookupStatus.Ok, outbound.Status);
        Assert.Equal(0.25m, outbound.NumericValue);
        Assert.Equal(march, outbound.EffectiveAsOf);
        var inbound = await provider.TryGetValueAsync(request with { FieldName = "inbound_max:supplier:ratio" });
        Assert.Equal(ExternalDatasetLookupStatus.Ok, inbound.Status);
        Assert.Equal(0.75m, inbound.NumericValue);
        Assert.Equal(march, inbound.EffectiveAsOf);
        var knownZero = await provider.TryGetValueAsync(request with { FieldName = "outbound_count:customer" });
        Assert.Equal(ExternalDatasetLookupStatus.Ok, knownZero.Status);
        Assert.Equal(0m, knownZero.NumericValue);
        Assert.Null(knownZero.EffectiveAsOf);
    }

    [Theory]
    [InlineData(KnowledgeStoreStatus.Missing)]
    [InlineData(KnowledgeStoreStatus.Corrupt)]
    [InlineData(KnowledgeStoreStatus.Ok)]
    public async Task EffectiveDate_OpaqueEndpointWithUnprovenIdentityDoesNotBecomeZero(KnowledgeStoreStatus dictionaryState)
    {
        var date = new DateOnly(2026, 4, 1);
        var time = new DateTime(2026, 4, 2, 0, 0, 0, DateTimeKind.Utc);
        var edges = ImmutableArray.Create(new RelationEdge(1, "entity:a", "entity:b", "supplier", 1m,
            RelationValueUnit.Ratio, date, "fixture", 1m, null, time));
        var entities = dictionaryState == KnowledgeStoreStatus.Ok
            ? ImmutableArray.Create(Entity("entity:a", "AAA", time), Entity("entity:a", "CCC", time))
            : ImmutableArray<EntityDictionaryEntry>.Empty;
        var provider = RelationProvider(edges, dictionaryState, entities);
        var value = await provider.TryGetValueAsync(new ExternalSearchDatasetLookupRequest(
            "search_relations", "outbound_count:supplier", "AAA", date));
        Assert.Equal(ExternalDatasetLookupStatus.DataSourceUnreadable, value.Status);
        Assert.Null(value.NumericValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EffectiveDate_EqualRankRelationConflictsAreUnavailableOnlyWithinProjection(bool reverse)
    {
        var date = new DateOnly(2026, 4, 1);
        var time = new DateTime(2026, 4, 2, 0, 0, 0, DateTimeKind.Utc);
        var first = new RelationEdge(1, "entity:a", "entity:b", "supplier", 0.20m,
            RelationValueUnit.Ratio, date, "fixture", 0.9m, null, time);
        var second = first with { Value = 0.80m };
        var entities = ImmutableArray.Create(Entity("entity:a", "AAA", time), Entity("entity:b", "BBB", time));
        var provider = RelationProvider(reverse ? ImmutableArray.Create(second, first) : ImmutableArray.Create(first, second),
            KnowledgeStoreStatus.Ok, entities);
        var request = new ExternalSearchDatasetLookupRequest("search_relations", "outbound_max:supplier:ratio", "AAA", date);

        var max = await provider.TryGetValueAsync(request);
        Assert.Equal(ExternalDatasetLookupStatus.DataSourceUnreadable, max.Status);
        Assert.Null(max.NumericValue);
        var count = await provider.TryGetValueAsync(request with { FieldName = "inbound_count:supplier", CanonicalSymbol = "BBB" });
        Assert.Equal(ExternalDatasetLookupStatus.DataSourceUnreadable, count.Status);
        Assert.Null(count.NumericValue);
        var otherUnit = await provider.TryGetValueAsync(request with { FieldName = "outbound_max:supplier:usd" });
        Assert.Equal(ExternalDatasetLookupStatus.NoDataAsOf, otherUnit.Status);
        var otherAnchor = await provider.TryGetValueAsync(request with { FieldName = "outbound_count:supplier", CanonicalSymbol = "BBB" });
        Assert.Equal(ExternalDatasetLookupStatus.Ok, otherAnchor.Status);
        Assert.Equal(0m, otherAnchor.NumericValue);
        var before = await provider.TryGetValueAsync(request with { FieldName = "outbound_count:supplier", AsOf = date.AddDays(-1) });
        Assert.Equal(ExternalDatasetLookupStatus.Ok, before.Status);
        Assert.Equal(0m, before.NumericValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EffectiveDate_EqualRankTagSignsCannotPickFirstRow(bool reverse)
    {
        var date = new DateOnly(2026, 4, 1);
        var time = new DateTime(2026, 4, 2, 0, 0, 0, DateTimeKind.Utc);
        var first = new StructuredTagRecord(1, "AAA", StructuredTagAxis.Sensitivity, "fx_usdjpy", 1,
            date, "fixture", "fixture", 0.9m, null, time);
        var second = first with { SensitivitySign = -1 };
        var tags = reverse ? ImmutableArray.Create(second, first) : ImmutableArray.Create(first, second);
        var provider = new KnowledgeExternalDatasetProvider(new StubProvider(new(
            new(KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing,
                ImmutableArray<RelationEdge>.Empty, ImmutableArray<RelationEdge>.Empty),
            new(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing,
                tags, ImmutableArray<StructuredTagRecord>.Empty),
            KnowledgeStoreStatus.Missing, ImmutableArray<EntityDictionaryEntry>.Empty,
            KnowledgeStoreStatus.Missing, ImmutableArray<SummaryProvenanceRecord>.Empty, ImmutableArray<string>.Empty)));
        var request = new ExternalSearchDatasetLookupRequest("search_tags", "sensitivity:fx_usdjpy", "AAA", date);

        var value = await provider.TryGetValueAsync(request);
        Assert.Equal(ExternalDatasetLookupStatus.DataSourceUnreadable, value.Status);
        Assert.Null(value.NumericValue);
        var unrelated = await provider.TryGetValueAsync(request with { CanonicalSymbol = "BBB" });
        Assert.Equal(ExternalDatasetLookupStatus.NoDataAsOf, unrelated.Status);
    }

    private static EntityDictionaryEntry Entity(string id, string symbol, DateTime updated) =>
        new(1, id, symbol, symbol, EntityKind.ListedCompany, ImmutableArray<string>.Empty,
            null, null, true, 0, false, "fixture", updated);

    private static KnowledgeExternalDatasetProvider RelationProvider(
        ImmutableArray<RelationEdge> edges, KnowledgeStoreStatus dictionaryStatus, ImmutableArray<EntityDictionaryEntry> entities) =>
        new(new StubProvider(new(
            new(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing, edges, ImmutableArray<RelationEdge>.Empty),
            new(KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing, KnowledgeStoreStatus.Missing,
                ImmutableArray<StructuredTagRecord>.Empty, ImmutableArray<StructuredTagRecord>.Empty),
            dictionaryStatus, entities, KnowledgeStoreStatus.Missing, ImmutableArray<SummaryProvenanceRecord>.Empty, ImmutableArray<string>.Empty)));

    [Fact]
    public async Task TryGetValueAsync_ProjectsTagsAndRelationsWithUnitsAndMissingReasons()
    {
        var d = new DateOnly(2026, 12, 1);
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var tags = ImmutableArray.Create(
            new StructuredTagRecord(1, "7203-T", StructuredTagAxis.Sensitivity, "fx_usdjpy", 1, d, "auto", "auto", 0.9m, null, t));
        var edges = ImmutableArray.Create(
            new RelationEdge(1, "7203-T", "6902-T", "supplier", 0.35m, RelationValueUnit.Ratio, d, "auto", 0.9m, null, t));

        var snap = new KnowledgeSnapshot(
            new KnowledgeStorePairSnapshot<RelationEdge>(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing, edges, ImmutableArray<RelationEdge>.Empty),
            new KnowledgeStorePairSnapshot<StructuredTagRecord>(KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Ok, KnowledgeStoreStatus.Missing, tags, ImmutableArray<StructuredTagRecord>.Empty),
            KnowledgeStoreStatus.Missing, ImmutableArray<EntityDictionaryEntry>.Empty,
            KnowledgeStoreStatus.Missing, ImmutableArray<SummaryProvenanceRecord>.Empty,
            ImmutableArray<string>.Empty);

        var provider = new KnowledgeExternalDatasetProvider(new StubProvider(snap));

        var signRes = await provider.TryGetValueAsync(new ExternalSearchDatasetLookupRequest("search_tags", "sensitivity:fx_usdjpy", "7203-T", d));
        Assert.Equal(ExternalDatasetLookupStatus.Ok, signRes.Status);
        Assert.Equal(1m, signRes.NumericValue);
        Assert.Equal("sign", signRes.UnitOrCurrency);

        var maxRel = await provider.TryGetValueAsync(new ExternalSearchDatasetLookupRequest("search_relations", "outbound_max:supplier:ratio", "7203-T", d));
        Assert.Equal(ExternalDatasetLookupStatus.Ok, maxRel.Status);
        Assert.Equal(0.35m, maxRel.NumericValue);
        Assert.Equal("ratio", maxRel.UnitOrCurrency);

        var unknown = await provider.TryGetValueAsync(new ExternalSearchDatasetLookupRequest("unknown_ds", "x", "7203-T", d));
        Assert.Equal(ExternalDatasetLookupStatus.UnknownDatasetOrField, unknown.Status);
    }
}