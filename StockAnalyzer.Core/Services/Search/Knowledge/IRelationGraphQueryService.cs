using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

public enum RelationGraphQueryError
{
    None,
    InvalidArgument,
    LimitExceeded,
    DataUnavailable
}

public sealed record RelationGraphQueryRequest(
    IReadOnlyList<string> StartEntityIds,
    IReadOnlyCollection<string>? RelationTypes = null,
    RelationDirection Direction = RelationDirection.Both,
    int MaxHops = 1,
    decimal? MinValue = null,
    decimal? MaxValue = null,
    RelationValueUnit? ValueUnit = null,
    decimal? MinConfidence = null,
    DateOnly? AsOf = null,
    KnowledgeQueryLayerScope LayerScope = KnowledgeQueryLayerScope.Effective,
    int CoreMaxHopsCap = 5)
{
    /// <summary>True when StartEntityIds contains a canonical ticker selector, not a literal graph entity ID.</summary>
    public bool StartIsCanonicalSymbol { get; init; }

    /// <summary>Opt in to direct symbol resolution independent of dictionary registration; never expands reached-symbol eligibility.</summary>
    public bool ResolveUnregisteredSymbols { get; init; }

    /// <summary>Optional authoritative canonical registration set for outgoing reached symbols.</summary>
    public IReadOnlySet<string>? RegisteredSymbols { get; init; }

    /// <summary>Verified live tickers for display only. Null disables reached-entity evidence.</summary>
    public IReadOnlySet<string>? DetailRegistration { get; init; }

    /// <summary>Optional intersection that restricts start nodes only. Empty deliberately means no search.</summary>
    public IReadOnlySet<string>? AllowedSeedSymbols { get; init; }
}

public sealed record RelationGraphHit(
    RelationEdge Edge,
    int HopDepth)
{
    // These identify actual traversal endpoints, not both ends of every accepted edge.
    public bool ReachedFrom { get; init; }
    public bool ReachedTo { get; init; }
}

public sealed record RelationReachedEntity(string EntityId, string? ResolvedSymbol, bool? DictionaryIsRegistered,
    bool? IsLiveRegistered, string? UnresolvedReason);

public sealed record RelationTraversalStats(
    int VisitedNodeCount,
    int TraversedEdgeCount,
    int CyclePrunedCount);

public sealed record RelationGraphQueryResult(
    RelationGraphQueryError Error,
    string? ErrorMessage,
    KnowledgeStoreStatus StoreStatus,
    IReadOnlyList<RelationGraphHit> Items,
    RelationTraversalStats Stats)
{
    public IReadOnlyDictionary<string, RelationReachedEntity>? ReachedEntities { get; init; }

    public IReadOnlyList<string> ReachedCanonicalSymbols { get; init; } = Array.Empty<string>();
}

public interface IRelationGraphQueryService
{
    Task<RelationGraphQueryResult> QueryAsync(RelationGraphQueryRequest request, CancellationToken cancellationToken = default);
}