using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

public sealed record KnowledgeStorePairSnapshot<T>(
    KnowledgeStoreStatus EffectiveStatus,
    KnowledgeStoreStatus BaseStatus,
    KnowledgeStoreStatus OverrideStatus,
    ImmutableArray<T> BaseRows,
    ImmutableArray<T> OverrideRows);

public sealed record KnowledgeSnapshot(
    KnowledgeStorePairSnapshot<RelationEdge> Relations,
    KnowledgeStorePairSnapshot<StructuredTagRecord> StructuredTags,
    KnowledgeStoreStatus EntitiesStatus,
    ImmutableArray<EntityDictionaryEntry> Entities,
    KnowledgeStoreStatus SummaryProvenanceStatus,
    ImmutableArray<SummaryProvenanceRecord> SummaryProvenance,
    ImmutableArray<string> DegradedKnowledgeStores);

public sealed record EntityDictionarySnapshot(KnowledgeStoreStatus Status, ImmutableArray<EntityDictionaryEntry> Entities);

/// <summary>Optional isolated read path for query-time alias diagnostics; no other knowledge store is read.</summary>
public interface IEntityDictionarySnapshotProvider
{
    Task<EntityDictionarySnapshot> GetEntityDictionaryAsync(CancellationToken cancellationToken = default);
}

public interface IKnowledgeSnapshotProvider : IDisposable
{
    Task<KnowledgeSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}