using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

public sealed class StructuredTagQueryService : IStructuredTagQueryService
{
    private readonly IKnowledgeSnapshotProvider _snapshotProvider;

    public StructuredTagQueryService(IKnowledgeSnapshotProvider snapshotProvider)
    {
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
    }

    public async Task<StructuredTagQueryResult> QueryAsync(StructuredTagQueryRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MinConfidence is < 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "MinConfidence must be within [0, 1].");
        }

        KnowledgeSnapshot snapshot = await _snapshotProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        KnowledgeStorePairSnapshot<StructuredTagRecord> pair = snapshot.StructuredTags;
        if (pair.EffectiveStatus != KnowledgeStoreStatus.Ok)
        {
            return new StructuredTagQueryResult(pair.EffectiveStatus, Array.Empty<StructuredTagRecord>());
        }

        IReadOnlyList<KnowledgeRowSelection<StructuredTagRecord>> merged = KnowledgeLayerMerger.ResolveStructuredTags(
            pair.BaseRows,
            pair.OverrideRows,
            request.LayerScope,
            request.AsOf,
            cancellationToken);

        HashSet<string>? tagFilter = request.TagIds is { Count: > 0 }
            ? new HashSet<string>(request.TagIds, StringComparer.OrdinalIgnoreCase)
            : null;

        var filtered = new List<StructuredTagRecord>();
        foreach (var selection in merged)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!selection.AnyMatches((Request: request, TagIds: tagFilter), static (row, state) =>
                (string.IsNullOrWhiteSpace(state.Request.CanonicalSymbol)
                    || string.Equals(row.CanonicalSymbol, state.Request.CanonicalSymbol, StringComparison.OrdinalIgnoreCase))
                && (!state.Request.Axis.HasValue || row.Axis == state.Request.Axis.Value)
                && (state.TagIds is null || state.TagIds.Contains(row.TagId))
                && (!state.Request.SensitivitySign.HasValue || row.SensitivitySign == state.Request.SensitivitySign.Value)
                && (!state.Request.MinConfidence.HasValue || row.Confidence >= state.Request.MinConfidence.Value),
                cancellationToken))
            {
                continue;
            }

            if (selection.IsAmbiguous)
            {
                return new StructuredTagQueryResult(KnowledgeStoreStatus.Corrupt, Array.Empty<StructuredTagRecord>());
            }

            filtered.Add(selection.Row);
        }

        filtered.Sort(static (a, b) =>
        {
            int cmp = StringComparer.Ordinal.Compare(a.CanonicalSymbol, b.CanonicalSymbol);
            if (cmp != 0) return cmp;
            cmp = a.Axis.CompareTo(b.Axis);
            if (cmp != 0) return cmp;
            return StringComparer.Ordinal.Compare(a.TagId, b.TagId);
        });

        return new StructuredTagQueryResult(KnowledgeStoreStatus.Ok, filtered);
    }
}