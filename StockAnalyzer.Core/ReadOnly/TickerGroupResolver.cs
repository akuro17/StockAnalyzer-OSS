using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services.Watchlist;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Resolved ticker symbols and metadata for a ticker group node.
/// </summary>
public sealed record GroupMembers(
    IReadOnlyList<string> Symbols,
    int UnregisteredCount,
    IReadOnlyList<string> UnknownRuleFields,
    TickerGroupKind Kind);

/// <summary>
/// Interface for resolving members of static or filter ticker groups.
/// </summary>
public interface ITickerGroupResolver
{
    Task<GroupMembers> ResolveAsync(Guid groupId, int maxFilterEvaluationSymbols, CancellationToken cancellationToken = default);
    Task<GroupMembers> ResolveSavedAsync(Guid groupId, int maxFilterEvaluationSymbols, CancellationToken cancellationToken = default)
        => ResolveAsync(groupId, maxFilterEvaluationSymbols, cancellationToken);
}

public sealed class InvalidSavedTickerGroupException(SavedFilterRefusal refusal) : Exception(refusal.Describe())
{
    public SavedFilterRefusal Refusal { get; } = refusal;
}

/// <summary>
/// Core resolver for ticker groups. Evaluates static group memberships and recursive filter node rules.
/// </summary>
public sealed class TickerGroupResolver : ITickerGroupResolver
{
    private readonly Lazy<IReadOnlyStockAnalyzerGateway> _gateway;
    private readonly IReadOnlyWorkspaceSource _workspaceSource;

    public TickerGroupResolver(IReadOnlyStockAnalyzerGateway gateway, IReadOnlyWorkspaceSource workspaceSource)
        : this(
            new Lazy<IReadOnlyStockAnalyzerGateway>(gateway ?? throw new ArgumentNullException(nameof(gateway))),
            workspaceSource)
    {
    }

    public TickerGroupResolver(Lazy<IReadOnlyStockAnalyzerGateway> gateway, IReadOnlyWorkspaceSource workspaceSource)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _workspaceSource = workspaceSource ?? throw new ArgumentNullException(nameof(workspaceSource));
    }

    public Task<GroupMembers> ResolveAsync(Guid groupId, int maxFilterEvaluationSymbols, CancellationToken cancellationToken = default)
        => ResolveCoreAsync(groupId, maxFilterEvaluationSymbols, strict: false, cancellationToken);

    public Task<GroupMembers> ResolveSavedAsync(Guid groupId, int maxFilterEvaluationSymbols, CancellationToken cancellationToken = default)
        => ResolveCoreAsync(groupId, maxFilterEvaluationSymbols, strict: true, cancellationToken);

    private async Task<GroupMembers> ResolveCoreAsync(Guid groupId, int maxFilterEvaluationSymbols, bool strict, CancellationToken cancellationToken)
    {
        if (maxFilterEvaluationSymbols <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFilterEvaluationSymbols), "Limit must be positive.");
        }

        IReadOnlyStockAnalyzerGateway gateway = _gateway.Value;
        var workspaceSettings = await _workspaceSource.LoadAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> registry = strict
            ? Array.Empty<string>() : await gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false);
        var tree = TickerGroupTree.Build(workspaceSettings, registry, TickerGroupTree.DefaultMaxDepth);
        var nodeMap = tree.Nodes.ToDictionary(n => n.Id);

        if (!nodeMap.ContainsKey(groupId))
        {
            throw new GroupNotFoundException(groupId);
        }

        Dictionary<Guid, FilterSettings>? admitted = null;
        if (strict)
        {
            admitted = new();
            Guid candidate = groupId;
            while (nodeMap.TryGetValue(candidate, out TickerGroupNodeInfo? node) && node.Kind == TickerGroupKind.Filter)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (admitted.ContainsKey(candidate)) throw new InvalidOperationException($"Cycle detected in ticker group tree at group '{candidate}'.");
                var admission = FilterRuleValidator.AdmitSaved(candidate, node.Name, node.Rules);
                if (admission.Refusal is { } refusal) throw new InvalidSavedTickerGroupException(refusal);
                admitted.Add(candidate, admission.Snapshot!);
                candidate = node.ParentId ?? TickerGroupIds.AllTickers;
            }
        }

        if (strict) registry = await gateway.GetAvailableTickersAsync(cancellationToken).ConfigureAwait(false);
        var registrySet = new HashSet<string>(registry, StringComparer.OrdinalIgnoreCase);
        var resolvedCache = new Dictionary<Guid, GroupMembers>();
        var visiting = new HashSet<Guid>();

        var evaluator = new TickerFilterEvaluator(gateway);
        long cumulativeEvaluatedSymbols = 0;

        async Task<GroupMembers> ResolveNodeAsync(Guid id)
        {
            if (resolvedCache.TryGetValue(id, out var cached))
            {
                return cached;
            }

            if (!nodeMap.TryGetValue(id, out var node))
            {
                throw new GroupNotFoundException(id);
            }

            if (!visiting.Add(id))
            {
                throw new InvalidOperationException($"Cycle detected in ticker group tree at group '{id}'.");
            }

            try
            {
                if (node.Kind != TickerGroupKind.Filter)
                {
                    // Only the All Tickers root depends on the registry at tree construction time.
                    var rawMembers = strict && node.Kind == TickerGroupKind.AllTickers
                        ? (TickerGroupTree.Build(null, registry).Nodes[0].Members ?? Array.Empty<string>())
                        : (node.Members ?? Array.Empty<string>());
                    var registered = rawMembers
                        .Where(registrySet.Contains)
                        .OrderBy(s => s, StringComparer.Ordinal)
                        .ToList();
                    int unregistered = rawMembers.Count - registered.Count;
                    var result = new GroupMembers(registered, unregistered, Array.Empty<string>(), node.Kind);
                    resolvedCache[id] = result;
                    return result;
                }
                else
                {
                    Guid parentId = node.ParentId ?? TickerGroupIds.AllTickers;
                    var parentGroup = await ResolveNodeAsync(parentId).ConfigureAwait(false);
                    var parentSymbols = parentGroup.Symbols;

                    IReadOnlyList<FilterRule>? rules = admitted is null ? node.Rules : admitted[id].Rules;
                    var unknownRuleFields = admitted is null ? CollectUnknownRuleFields(rules) : Array.Empty<string>();

                    // Cap check before reading per-symbol data (cumulative across all evaluated filter nodes)
                    long projectedEvaluations = cumulativeEvaluatedSymbols + parentSymbols.Count;
                    if (projectedEvaluations > maxFilterEvaluationSymbols)
                    {
                        int reportedCount = projectedEvaluations > int.MaxValue ? int.MaxValue : (int)projectedEvaluations;
                        throw new FilterEvaluationLimitException(reportedCount, maxFilterEvaluationSymbols);
                    }

                    if (parentSymbols.Count == 0)
                    {
                        var emptyResult = new GroupMembers(Array.Empty<string>(), 0, unknownRuleFields, TickerGroupKind.Filter);
                        resolvedCache[id] = emptyResult;
                        return emptyResult;
                    }

                    if (rules == null || rules.Count == 0)
                    {
                        var allParent = new GroupMembers(parentSymbols, 0, unknownRuleFields, TickerGroupKind.Filter);
                        resolvedCache[id] = allParent;
                        return allParent;
                    }

                    cumulativeEvaluatedSymbols = projectedEvaluations;

                    var matchedSorted = (await evaluator.FilterAsync(parentSymbols, rules, cancellationToken).ConfigureAwait(false)).ToList();
                    var filterResult = new GroupMembers(matchedSorted, 0, unknownRuleFields, TickerGroupKind.Filter);
                    resolvedCache[id] = filterResult;
                    return filterResult;
                }
            }
            finally
            {
                visiting.Remove(id);
            }
        }

        return await ResolveNodeAsync(groupId).ConfigureAwait(false);
    }

    private static IReadOnlyList<string> CollectUnknownRuleFields(IReadOnlyList<FilterRule>? rules)
    {
        if (rules == null || rules.Count == 0)
        {
            return Array.Empty<string>();
        }

        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            if (!string.IsNullOrWhiteSpace(rule.Field) && !TickerRow.IsKnownField(rule.Field))
            {
                unknown.Add(rule.Field);
            }

            if (rule.IsCompareToField && !string.IsNullOrWhiteSpace(rule.Value) && !TickerRow.IsKnownField(rule.Value))
            {
                unknown.Add(rule.Value);
            }
        }

        return unknown.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
