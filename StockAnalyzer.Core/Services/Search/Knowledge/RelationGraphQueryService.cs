using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.UserSeries;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

/// <summary>
/// Deterministic BFS relation graph query service with strict limit check order:
/// 1) hop & filter validation; 2) max 1,000 discovered nodes; 3) max 5,000 inspected edges;
/// 4) cycle pruning; 5) deterministic 8-key sort.
/// </summary>
public sealed class RelationGraphQueryService : IRelationGraphQueryService
{
    public const int CoreHardMaxHops = 5;
    public const int MaxDiscoveredNodes = 1000;
    public const int MaxInspectedEdges = 5000;

    private readonly IKnowledgeSnapshotProvider _snapshotProvider;

    public RelationGraphQueryService(IKnowledgeSnapshotProvider snapshotProvider)
    {
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
    }

    public async Task<RelationGraphQueryResult> QueryAsync(RelationGraphQueryRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var emptyStats = new RelationTraversalStats(0, 0, 0);

        if (request.StartEntityIds is null || (request.StartEntityIds.Count == 0 && request.AllowedSeedSymbols is null))
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.InvalidArgument, "StartEntityIds must contain at least one entity.", KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if (request.ResolveUnregisteredSymbols &&
            (!request.StartIsCanonicalSymbol || request.AllowedSeedSymbols is not null || request.StartEntityIds.Count != 1
                || !TickerSymbol.TryCanonicalizeNonSynthetic(request.StartEntityIds[0], out _)))
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.InvalidArgument,
                "Unregistered resolution requires one direct non-synthetic symbol selector.", KnowledgeStoreStatus.Ok,
                Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if (request.MaxHops < 1)
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.InvalidArgument, "MaxHops must be at least 1.", KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        int cap = Math.Min(CoreHardMaxHops, Math.Max(1, request.CoreMaxHopsCap));
        if (request.MaxHops > cap)
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.LimitExceeded, $"MaxHops ({request.MaxHops}) exceeds allowed limit ({cap}).", KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if (request.MaxHops >= 2 && (request.RelationTypes is null || request.RelationTypes.Count == 0))
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.InvalidArgument, "RelationTypes is required when MaxHops >= 2.", KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if ((request.MinValue.HasValue || request.MaxValue.HasValue) && !request.ValueUnit.HasValue)
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.InvalidArgument, "ValueUnit is required when MinValue or MaxValue is specified.", KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if (request.MinValue.HasValue && request.MaxValue.HasValue && request.MinValue.Value > request.MaxValue.Value)
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.InvalidArgument, "MinValue cannot exceed MaxValue.", KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if (request.MinConfidence is < 0m or > 1m)
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.InvalidArgument, "MinConfidence must be within [0, 1].", KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if (request.ValueUnit is { } unit &&
            (!Enum.IsDefined(unit) || (unit == RelationValueUnit.Ratio &&
                (request.MinValue is < 0m or > 1m || request.MaxValue is < 0m or > 1m))))
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.InvalidArgument, "Invalid ValueUnit or ratio bounds outside [0, 1].", KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if (!Enum.IsDefined(request.Direction))
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.InvalidArgument, "Invalid relation direction.", KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        var empty = new RelationGraphQueryResult(RelationGraphQueryError.None, null, KnowledgeStoreStatus.Ok, Array.Empty<RelationGraphHit>(), emptyStats);
        if (request.AllowedSeedSymbols is { Count: 0 })
        {
            return empty;
        }

        KnowledgeSnapshot snapshot = await _snapshotProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (request.DetailRegistration is not null && snapshot.EntitiesStatus != KnowledgeStoreStatus.Ok)
            return EntityEvidenceUnavailable(snapshot.EntitiesStatus, emptyStats);

        IReadOnlyCollection<string>? resolvedStarts = null;
        if (request.ResolveUnregisteredSymbols)
        {
            if (snapshot.EntitiesStatus != KnowledgeStoreStatus.Ok)
            {
                return EntityEvidenceUnavailable(snapshot.EntitiesStatus, emptyStats);
            }

            if (!TryResolveExplicitSymbol(snapshot, request.StartEntityIds[0], cancellationToken, out resolvedStarts))
            {
                return new RelationGraphQueryResult(RelationGraphQueryError.DataUnavailable,
                    "Selected relation entity mappings disagree.", KnowledgeStoreStatus.Corrupt,
                    Array.Empty<RelationGraphHit>(), emptyStats);
            }
        }

        KnowledgeStorePairSnapshot<RelationEdge> pair = snapshot.Relations;
        if (pair.EffectiveStatus is KnowledgeStoreStatus.Corrupt or KnowledgeStoreStatus.UnsupportedVersion)
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.DataUnavailable, $"Relation store status is {pair.EffectiveStatus}.", pair.EffectiveStatus, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if (pair.EffectiveStatus == KnowledgeStoreStatus.Missing)
        {
            return new RelationGraphQueryResult(RelationGraphQueryError.None, null, KnowledgeStoreStatus.Missing, Array.Empty<RelationGraphHit>(), emptyStats);
        }

        if ((request.AllowedSeedSymbols is not null || request.StartIsCanonicalSymbol)
            && snapshot.EntitiesStatus is KnowledgeStoreStatus.Corrupt or KnowledgeStoreStatus.UnsupportedVersion)
        {
            return EntityEvidenceUnavailable(snapshot.EntitiesStatus, emptyStats);
        }

        if (request.AllowedSeedSymbols is not null && snapshot.EntitiesStatus != KnowledgeStoreStatus.Ok)
        {
            return EntityEvidenceUnavailable(snapshot.EntitiesStatus, emptyStats);
        }

        Dictionary<string, string?>? canonicalByEntity = snapshot.EntitiesStatus == KnowledgeStoreStatus.Ok
            && (request.AllowedSeedSymbols is not null || request.StartIsCanonicalSymbol || request.RegisteredSymbols is not null)
                ? BuildCanonicalEntityMap(snapshot, cancellationToken)
                : null;
        IReadOnlyCollection<string> starts = resolvedStarts ?? ResolveStarts(request, canonicalByEntity);
        if (starts.Count == 0)
        {
            return empty;
        }

        IReadOnlyList<KnowledgeRowSelection<RelationEdge>> merged = KnowledgeLayerMerger.ResolveRelations(
            pair.BaseRows,
            pair.OverrideRows,
            request.LayerScope,
            request.AsOf,
            cancellationToken);

        HashSet<string>? relTypeFilter = request.RelationTypes is { Count: > 0 }
            ? new HashSet<string>(request.RelationTypes, StringComparer.Ordinal)
            : null;

        // Build adjacency from stable keys; ambiguous payloads are checked only when the query can traverse them.
        var adjacency = new Dictionary<string, List<(KnowledgeRowSelection<RelationEdge> Selection, string NextEntity)>>(StringComparer.Ordinal);
        foreach (var selection in merged)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RelationEdge edge = selection.Row;
            if (relTypeFilter is not null && !relTypeFilter.Contains(edge.RelationType))
            {
                continue;
            }

            if (request.Direction is RelationDirection.Outbound or RelationDirection.Both)
            {
                AddAdj(adjacency, edge.FromEntityId, selection, edge.ToEntityId);
            }

            if (request.Direction is RelationDirection.Inbound or RelationDirection.Both)
            {
                AddAdj(adjacency, edge.ToEntityId, selection, edge.FromEntityId);
            }
        }

        foreach (var bucket in adjacency.Values)
        {
            bucket.Sort(static (a, b) =>
            {
                int cmp = StringComparer.Ordinal.Compare(a.Selection.Row.RelationType, b.Selection.Row.RelationType);
                if (cmp != 0) return cmp;
                cmp = StringComparer.Ordinal.Compare(a.NextEntity, b.NextEntity);
                if (cmp != 0) return cmp;
                return b.Selection.Row.AsOf.CompareTo(a.Selection.Row.AsOf);
            });
        }

        var discoveredHop = new Dictionary<string, int>(StringComparer.Ordinal);
        var queue = new Queue<(string EntityId, int Hop)>();
        foreach (string start in starts)
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            if (discoveredHop.TryAdd(start, 0))
            {
                if (discoveredHop.Count > MaxDiscoveredNodes)
                {
                    return new RelationGraphQueryResult(
                        RelationGraphQueryError.LimitExceeded,
                        $"Discovered nodes exceeded maximum of {MaxDiscoveredNodes}.",
                        KnowledgeStoreStatus.Ok,
                        Array.Empty<RelationGraphHit>(),
                        new RelationTraversalStats(discoveredHop.Count, 0, 0));
                }

                queue.Enqueue((start, 0));
            }
        }

        int inspectedEdges = 0;
        int cyclePruned = 0;
        var seenEdges = new HashSet<(string From, string To, string Type)>();
        var hits = new List<RelationGraphHit>();
        var reachedSymbols = request.RegisteredSymbols is null ? null : new SortedSet<string>(StringComparer.Ordinal);

        // Allocate diagnostic state only on opt-in. One accepted edge may reach both endpoints
        // from distinct seeds; a branch pruned before RecordReached is not evidence.
        var endpoints = request.DetailRegistration is null ? null : new HashSet<(string From, string To, string Type, string Id)>();
        var reachedIds = endpoints is null ? null : new HashSet<string>(StringComparer.Ordinal);
        void RecordReached(RelationEdge edge, string entityId)
        {
            endpoints?.Add((edge.FromEntityId, edge.ToEntityId, edge.RelationType, entityId));
            reachedIds?.Add(entityId);
            if (reachedSymbols is not null && canonicalByEntity is not null
                && canonicalByEntity.TryGetValue(entityId, out string? symbol) && symbol is not null
                && request.RegisteredSymbols!.Contains(symbol))
            {
                reachedSymbols.Add(symbol);
            }
        }

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string currentEntity, int currentHop) = queue.Dequeue();
            if (currentHop >= request.MaxHops)
            {
                continue;
            }

            if (!adjacency.TryGetValue(currentEntity, out var neighbors))
            {
                continue;
            }

            foreach (var (selection, nextEntity) in neighbors)
            {
                inspectedEdges++;
                if (inspectedEdges > MaxInspectedEdges)
                {
                    return new RelationGraphQueryResult(
                        RelationGraphQueryError.LimitExceeded,
                        $"Inspected edges exceeded maximum of {MaxInspectedEdges}.",
                        KnowledgeStoreStatus.Ok,
                        Array.Empty<RelationGraphHit>(),
                        new RelationTraversalStats(discoveredHop.Count, inspectedEdges, cyclePruned));
                }

                if (!selection.AnyMatches(request, MatchesValueAndConfidence, cancellationToken))
                {
                    continue;
                }

                int nextHop = currentHop + 1;
                bool alreadyDiscovered = discoveredHop.TryGetValue(nextEntity, out int existingHop);
                if (alreadyDiscovered && existingHop < currentHop
                    && !selection.MayBeHidden
                    && (!selection.IsAmbiguous || !selection.AnyMatches(request,
                        static (candidate, filter) => !MatchesValueAndConfidence(candidate, filter), cancellationToken)))
                {
                    // A strictly earlier-hop back-edge contributes no payload. Its pruning
                    // statistic is known only if every possible winner would be inspected here.
                    cyclePruned++;
                    continue;
                }

                if (selection.IsAmbiguous)
                {
                    return new RelationGraphQueryResult(RelationGraphQueryError.DataUnavailable,
                        "Equally ranked relation rows disagree.", KnowledgeStoreStatus.Corrupt, Array.Empty<RelationGraphHit>(),
                        new RelationTraversalStats(discoveredHop.Count, inspectedEdges, cyclePruned));
                }

                RelationEdge edge = selection.Row;
                if (alreadyDiscovered)
                {
                    cyclePruned++;
                    RecordReached(edge, nextEntity);
                    if (seenEdges.Add((edge.FromEntityId, edge.ToEntityId, edge.RelationType)))
                    {
                        hits.Add(new RelationGraphHit(edge, nextHop));
                    }
                    continue;
                }

                if (discoveredHop.Count + 1 > MaxDiscoveredNodes)
                {
                    return new RelationGraphQueryResult(
                        RelationGraphQueryError.LimitExceeded,
                        $"Discovered nodes exceeded maximum of {MaxDiscoveredNodes}.",
                        KnowledgeStoreStatus.Ok,
                        Array.Empty<RelationGraphHit>(),
                        new RelationTraversalStats(discoveredHop.Count, inspectedEdges, cyclePruned));
                }

                discoveredHop[nextEntity] = nextHop;
                RecordReached(edge, nextEntity);
                if (seenEdges.Add((edge.FromEntityId, edge.ToEntityId, edge.RelationType)))
                {
                    hits.Add(new RelationGraphHit(edge, nextHop));
                }

                if (nextHop < request.MaxHops)
                {
                    queue.Enqueue((nextEntity, nextHop));
                }
            }
        }

        hits.Sort(static (a, b) =>
        {
            int cmp = a.HopDepth.CompareTo(b.HopDepth);
            if (cmp != 0) return cmp;
            cmp = StringComparer.Ordinal.Compare(a.Edge.RelationType, b.Edge.RelationType);
            if (cmp != 0) return cmp;
            cmp = b.Edge.Value.HasValue.CompareTo(a.Edge.Value.HasValue);
            if (cmp != 0) return cmp;
            if (a.Edge.Value.HasValue && b.Edge.Value.HasValue)
            {
                cmp = b.Edge.Value.Value.CompareTo(a.Edge.Value.Value);
                if (cmp != 0) return cmp;
            }
            cmp = b.Edge.Confidence.CompareTo(a.Edge.Confidence);
            if (cmp != 0) return cmp;
            cmp = b.Edge.AsOf.CompareTo(a.Edge.AsOf);
            if (cmp != 0) return cmp;
            cmp = StringComparer.Ordinal.Compare(a.Edge.FromEntityId, b.Edge.FromEntityId);
            if (cmp != 0) return cmp;
            return StringComparer.Ordinal.Compare(a.Edge.ToEntityId, b.Edge.ToEntityId);
        });

        var stats = new RelationTraversalStats(discoveredHop.Count, inspectedEdges, cyclePruned);
        if (hits.Count > 0 && request.RegisteredSymbols is { Count: > 0 } && snapshot.EntitiesStatus != KnowledgeStoreStatus.Ok)
        {
            return EntityEvidenceUnavailable(snapshot.EntitiesStatus, stats);
        }

        Dictionary<string, RelationReachedEntity>? details = null;
        if (endpoints is not null)
        {
            details = new(StringComparer.Ordinal);
            foreach (EntityDictionaryEntry row in snapshot.Entities)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!reachedIds!.Contains(row.EntityId)) continue;
                string? canonical = TickerSymbol.TryCanonicalizeNonSynthetic(row.CanonicalSymbol, out string key)
                    && !UserSeriesSymbolPolicy.IsReserved(key) ? key : null;
                var info = new RelationReachedEntity(row.EntityId, canonical, row.IsRegistered,
                    canonical is null ? null : request.DetailRegistration!.Contains(canonical),
                    canonical is null ? "no_valid_canonical_symbol" : null);
                if (!details.TryAdd(row.EntityId, info) && details[row.EntityId] != info)
                    return new(RelationGraphQueryError.DataUnavailable, "Reached entity dictionary rows disagree.",
                        KnowledgeStoreStatus.Corrupt, Array.Empty<RelationGraphHit>(), stats);
            }
            foreach (string id in reachedIds!)
                if (!details.ContainsKey(id)) details.Add(id, new(id, null, null, null, "dictionary_entry_missing"));
            for (int i = 0; i < hits.Count; i++)
            {
                var e = hits[i].Edge;
                hits[i] = hits[i] with {
                    ReachedFrom = endpoints.Contains((e.FromEntityId, e.ToEntityId, e.RelationType, e.FromEntityId)),
                    ReachedTo = endpoints.Contains((e.FromEntityId, e.ToEntityId, e.RelationType, e.ToEntityId)),
                };
            }
        }
        var symbols = reachedSymbols is { Count: > 0 } ? new List<string>(reachedSymbols).ToArray() : Array.Empty<string>();
        return new RelationGraphQueryResult(RelationGraphQueryError.None, null, KnowledgeStoreStatus.Ok, hits, stats)
        {
            ReachedCanonicalSymbols = symbols,
            ReachedEntities = details,
        };
    }

    private static RelationGraphQueryResult EntityEvidenceUnavailable(KnowledgeStoreStatus status, RelationTraversalStats stats) =>
        new(RelationGraphQueryError.DataUnavailable, $"Relation entity mapping is {status}.", status, Array.Empty<RelationGraphHit>(), stats);

    internal static Dictionary<string, string?> BuildCanonicalEntityMap(
        KnowledgeSnapshot snapshot, CancellationToken cancellationToken, ISet<string>? unprovenEntityIds = null)
    {
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (EntityDictionaryEntry entry in snapshot.Entities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? symbol = entry.IsRegistered && TickerSymbol.TryCanonicalizeNonSynthetic(entry.CanonicalSymbol, out string canonical)
                ? canonical : null;

            // An entity marked registered without a usable symbol, or with conflicting
            // mappings, is not the same as an explicitly unregistered entity.
            if (entry.IsRegistered && symbol is null)
            {
                unprovenEntityIds?.Add(entry.EntityId);
            }

            if (!map.TryAdd(entry.EntityId, symbol) && !string.Equals(map[entry.EntityId], symbol, StringComparison.Ordinal))
            {
                map[entry.EntityId] = null;
                unprovenEntityIds?.Add(entry.EntityId);
            }
        }

        return map;
    }

    // This map resolves only starts. Never use it for reached symbols or handle publication.
    private static bool TryResolveExplicitSymbol(KnowledgeSnapshot snapshot, string requested,
        CancellationToken cancellationToken, out IReadOnlyCollection<string> starts)
    {
        TickerSymbol.TryCanonicalizeNonSynthetic(requested, out string selected);
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        var resolved = new SortedSet<string>(StringComparer.Ordinal);
        foreach (EntityDictionaryEntry entry in snapshot.Entities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? symbol = TickerSymbol.TryCanonicalizeNonSynthetic(entry.CanonicalSymbol, out string canonical)
                ? canonical : null;
            if (!map.TryAdd(entry.EntityId, symbol) && !string.Equals(map[entry.EntityId], symbol, StringComparison.Ordinal))
            {
                ambiguous.Add(entry.EntityId);
            }

            if (string.Equals(symbol, selected, StringComparison.Ordinal))
            {
                resolved.Add(entry.EntityId);
            }
        }

        starts = resolved;
        return !resolved.Overlaps(ambiguous);
    }

    private static IReadOnlyCollection<string> ResolveStarts(RelationGraphQueryRequest request, Dictionary<string, string?>? canonicalByEntity)
    {
        IReadOnlyList<string> requested = request.StartEntityIds;
        IReadOnlySet<string>? restriction = request.AllowedSeedSymbols;
        if (!request.StartIsCanonicalSymbol && restriction is null)
        {
            return requested;
        }

        var selected = new HashSet<string>(requested, StringComparer.Ordinal);
        var resolved = new SortedSet<string>(StringComparer.Ordinal);
        if (canonicalByEntity is not null)
        {
            foreach (KeyValuePair<string, string?> row in canonicalByEntity)
            {
                if (row.Value is not { } canonical)
                {
                    continue;
                }

                bool selectedExplicitly = selected.Count == 0 ||
                    selected.Contains(request.StartIsCanonicalSymbol ? canonical : row.Key);
                if (selectedExplicitly && (restriction is null || restriction.Contains(canonical)))
                {
                    resolved.Add(row.Key);
                }
            }
        }

        // Retain the historic literal-symbol start for an unrestricted direct symbol lookup
        // if there was no mapping. It cannot make an opaque reached entity ID an output symbol.
        return restriction is null && resolved.Count == 0 ? requested : resolved;
    }

    private static void AddAdj(
        Dictionary<string, List<(KnowledgeRowSelection<RelationEdge> Selection, string NextEntity)>> adj,
        string key,
        KnowledgeRowSelection<RelationEdge> selection,
        string next)
    {
        if (!adj.TryGetValue(key, out var list))
        {
            list = new();
            adj[key] = list;
        }

        list.Add((selection, next));
    }

    private static bool MatchesValueAndConfidence(RelationEdge edge, RelationGraphQueryRequest req)
    {
        if (req.MinConfidence.HasValue && edge.Confidence < req.MinConfidence.Value)
        {
            return false;
        }

        if (req.ValueUnit.HasValue)
        {
            if (edge.ValueUnit != req.ValueUnit.Value)
            {
                return false;
            }

            if (req.MinValue.HasValue && (!edge.Value.HasValue || edge.Value.Value < req.MinValue.Value))
            {
                return false;
            }

            if (req.MaxValue.HasValue && (!edge.Value.HasValue || edge.Value.Value > req.MaxValue.Value))
            {
                return false;
            }
        }

        return true;
    }
}