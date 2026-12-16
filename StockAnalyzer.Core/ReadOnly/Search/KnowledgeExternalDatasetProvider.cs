using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;

namespace StockAnalyzer.Core.ReadOnly.Search;

public sealed class KnowledgeExternalDatasetProvider : IExternalSearchDatasetProvider
{
    public const string SearchTagsDataset = "search_tags";
    public const string SearchRelationsDataset = "search_relations";

    private readonly IKnowledgeSnapshotProvider _snapshotProvider;

    public KnowledgeExternalDatasetProvider(IKnowledgeSnapshotProvider snapshotProvider)
    {
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
    }

    public ValueTask<ExternalSearchDatasetLookupResult> TryGetValueAsync(
        in ExternalSearchDatasetLookupRequest request,
        CancellationToken cancellationToken = default) =>
        ResolveValueAsync(request, null, cancellationToken);

    internal ValueTask<ExternalSearchDatasetLookupResult> TryGetValueWithRegistrationAsync(
        in ExternalSearchDatasetLookupRequest request, IReadOnlySet<string> registeredSymbols, CancellationToken cancellationToken) =>
        ResolveValueAsync(request, registeredSymbols, cancellationToken);

    private ValueTask<ExternalSearchDatasetLookupResult> ResolveValueAsync(
        in ExternalSearchDatasetLookupRequest request, IReadOnlySet<string>? registeredSymbols, CancellationToken cancellationToken)
    {
        if (!TryDescribeField(request.DatasetName, request.FieldName, out FieldSelector field))
        {
            return ValueTask.FromResult(
                new ExternalSearchDatasetLookupResult(ExternalDatasetLookupStatus.UnknownDatasetOrField, ExternalDatasetValueKind.None));
        }

        return request.DatasetName == SearchTagsDataset
            ? ResolveTagFieldAsync(request, field, cancellationToken)
            : ResolveRelationFieldAsync(request, field, registeredSymbols, cancellationToken);
    }

    private async ValueTask<ExternalSearchDatasetLookupResult> ResolveTagFieldAsync(
        ExternalSearchDatasetLookupRequest request,
        FieldSelector field,
        CancellationToken cancellationToken)
    {
        KnowledgeSnapshot snap = await _snapshotProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        KnowledgeStorePairSnapshot<StructuredTagRecord> pair = snap.StructuredTags;
        if (pair.EffectiveStatus == KnowledgeStoreStatus.Missing)
        {
            return new ExternalSearchDatasetLookupResult(ExternalDatasetLookupStatus.NoStore, ExternalDatasetValueKind.None);
        }

        if (pair.EffectiveStatus != KnowledgeStoreStatus.Ok)
        {
            return new ExternalSearchDatasetLookupResult(ExternalDatasetLookupStatus.DataSourceUnreadable, ExternalDatasetValueKind.None);
        }

        var merged = KnowledgeLayerMerger.ResolveStructuredTags(
            pair.BaseRows, pair.OverrideRows, KnowledgeQueryLayerScope.Effective, request.AsOf, cancellationToken);

        StructuredTagRecord? selected = null;
        foreach (var selection in merged)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!selection.AnyMatches((Symbol: request.CanonicalSymbol, Field: field), static (row, state) =>
                string.Equals(row.CanonicalSymbol, state.Symbol, StringComparison.OrdinalIgnoreCase)
                && row.Axis == state.Field.Axis
                && string.Equals(row.TagId, state.Field.Key, StringComparison.OrdinalIgnoreCase)
                && (state.Field.Operation != FieldOperation.Sensitivity || row.SensitivitySign.HasValue),
                cancellationToken))
            {
                continue;
            }

            if (selection.IsAmbiguous)
            {
                return new(ExternalDatasetLookupStatus.DataSourceUnreadable, ExternalDatasetValueKind.None);
            }

            selected ??= selection.Row;
        }

        return field.Operation switch
        {
            FieldOperation.HasTag => new(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Bool,
                BoolValue: selected is not null, EffectiveAsOf: selected?.AsOf ?? request.AsOf),
            FieldOperation.Sensitivity when selected?.SensitivitySign is { } sign =>
                new(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Decimal,
                    NumericValue: (decimal)sign, UnitOrCurrency: "sign", EffectiveAsOf: selected.AsOf),
            FieldOperation.TagConfidence when selected is not null =>
                new(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Decimal,
                    NumericValue: selected.Confidence, UnitOrCurrency: "ratio", EffectiveAsOf: selected.AsOf),
            FieldOperation.Sensitivity or FieldOperation.TagConfidence =>
                new(ExternalDatasetLookupStatus.NoDataAsOf, ExternalDatasetValueKind.None),
            _ => new(ExternalDatasetLookupStatus.UnknownDatasetOrField, ExternalDatasetValueKind.None),
        };
    }

    private async ValueTask<ExternalSearchDatasetLookupResult> ResolveRelationFieldAsync(
        ExternalSearchDatasetLookupRequest request,
        FieldSelector field,
        IReadOnlySet<string>? registeredSymbols,
        CancellationToken cancellationToken)
    {
        KnowledgeSnapshot snap = await _snapshotProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        KnowledgeStorePairSnapshot<RelationEdge> pair = snap.Relations;
        if (pair.EffectiveStatus == KnowledgeStoreStatus.Missing)
        {
            return new ExternalSearchDatasetLookupResult(ExternalDatasetLookupStatus.NoStore, ExternalDatasetValueKind.None);
        }

        if (pair.EffectiveStatus != KnowledgeStoreStatus.Ok)
        {
            return new ExternalSearchDatasetLookupResult(ExternalDatasetLookupStatus.DataSourceUnreadable, ExternalDatasetValueKind.None);
        }

        var merged = KnowledgeLayerMerger.ResolveRelations(
            pair.BaseRows, pair.OverrideRows, KnowledgeQueryLayerScope.Effective, request.AsOf, cancellationToken);

        bool count = field.Operation == FieldOperation.RelationCount;
        int matches = 0;
        decimal? maximum = null;
        DateOnly? effectiveAsOf = null;
        Dictionary<string, string?>? identities = null;
        var unproven = new HashSet<string>(StringComparer.Ordinal);

        foreach (var selection in merged)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!selection.AnyMatches((Field: field, Count: count), static (edge, state) =>
                string.Equals(edge.RelationType, state.Field.Key, StringComparison.Ordinal)
                && (state.Count || (edge.ValueUnit == state.Field.Unit && edge.Value.HasValue)),
                cancellationToken))
            {
                continue;
            }

            RelationEdge edge = selection.Row;

            // Do not require identity evidence for a row excluded by the effective-date,
            // tombstone, relation type, or exact-unit projection of this request.
            if (snap.EntitiesStatus is not (KnowledgeStoreStatus.Ok or KnowledgeStoreStatus.Missing))
            {
                return new(ExternalDatasetLookupStatus.DataSourceUnreadable, ExternalDatasetValueKind.None);
            }

            if (snap.EntitiesStatus == KnowledgeStoreStatus.Ok && identities is null)
            {
                identities = RelationGraphQueryService.BuildCanonicalEntityMap(snap, cancellationToken, unproven);
            }

            string anchor = field.IsOutbound ? edge.FromEntityId : edge.ToEntityId;
            bool? isMatch = IsCanonicalRelationAnchor(anchor, request.CanonicalSymbol, identities, unproven, registeredSymbols);
            if (!isMatch.HasValue)
            {
                return new(ExternalDatasetLookupStatus.DataSourceUnreadable, ExternalDatasetValueKind.None);
            }

            if (!isMatch.Value)
            {
                continue;
            }

            if (selection.IsAmbiguous)
            {
                return new(ExternalDatasetLookupStatus.DataSourceUnreadable, ExternalDatasetValueKind.None);
            }

            if (count)
            {
                matches++;
                if (!effectiveAsOf.HasValue || edge.AsOf > effectiveAsOf.Value) effectiveAsOf = edge.AsOf;
            }
            else if (edge.Value is { } value && (!maximum.HasValue || value > maximum.Value))
            {
                maximum = value;
                effectiveAsOf = edge.AsOf;
            }
        }

        return count
            ? new(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Decimal,
                NumericValue: matches, UnitOrCurrency: field.UnitName, EffectiveAsOf: effectiveAsOf)
            : maximum.HasValue
                ? new(ExternalDatasetLookupStatus.Ok, ExternalDatasetValueKind.Decimal,
                    NumericValue: maximum.Value, UnitOrCurrency: field.UnitName, EffectiveAsOf: effectiveAsOf)
                : new(ExternalDatasetLookupStatus.NoDataAsOf, ExternalDatasetValueKind.None);
    }

    private static bool? IsCanonicalRelationAnchor(
        string anchor, string requestedSymbol, IReadOnlyDictionary<string, string?>? identities,
        IReadOnlySet<string> unproven, IReadOnlySet<string>? registeredSymbols)
    {
        if (unproven.Contains(anchor))
        {
            return null;
        }

        if (identities is not null && identities.TryGetValue(anchor, out string? canonical))
        {
            return canonical is not null && string.Equals(canonical, requestedSymbol, StringComparison.OrdinalIgnoreCase);
        }

        // Retain the historic literal-symbol match; do not guess that another
        // unmapped opaque ID belongs to a different ticker. A master-list symbol
        // with no mapping is evidence of the existing literal-symbol convention.
        if (TickerSymbol.TryCanonicalizeNonSynthetic(anchor, out string literal))
        {
            if (string.Equals(literal, requestedSymbol, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (registeredSymbols?.Contains(literal) == true)
            {
                return false;
            }
        }

        return null;
    }

    internal enum FieldOperation { HasTag, Sensitivity, TagConfidence, RelationCount, RelationMaximum }

    internal readonly record struct FieldSelector(
        FieldOperation Operation,
        string Key,
        string? UnitName = null,
        StructuredTagAxis Axis = default,
        bool IsOutbound = false,
        RelationValueUnit Unit = RelationValueUnit.None);

    // Shared by validation (before store I/O) and projection. Only the existing field
    // grammar is accepted. Boolean selectors remain available to read-only callers.
    internal static bool TryDescribeField(string? datasetName, string? fieldName, out FieldSelector field)
    {
        field = default;
        if (fieldName is null || datasetName is not (SearchTagsDataset or SearchRelationsDataset))
        {
            return false;
        }

        string[] parts = fieldName.Split(':', 4, StringSplitOptions.None);
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1]))
        {
            return false;
        }

        if (datasetName == SearchTagsDataset)
        {
            if (parts.Length == 2 && parts[0] == "sensitivity")
            {
                field = new(FieldOperation.Sensitivity, parts[1], "sign", StructuredTagAxis.Sensitivity);
                return true;
            }

            if (parts.Length == 3 && parts[0] is "has" or "confidence"
                && TryParseAxis(parts[1], out StructuredTagAxis axis)
                && !string.IsNullOrWhiteSpace(parts[2]))
            {
                field = parts[0] == "has"
                    ? new(FieldOperation.HasTag, parts[2], Axis: axis)
                    : new(FieldOperation.TagConfidence, parts[2], "ratio", axis);
                return true;
            }
        }
        else
        {
            if (parts.Length == 2 && parts[0] is "outbound_count" or "inbound_count")
            {
                field = new(FieldOperation.RelationCount, parts[1], "count", IsOutbound: parts[0] == "outbound_count");
                return true;
            }

            if (parts.Length == 3 && parts[0] is "outbound_max" or "inbound_max" && TryParseUnit(parts[2], out RelationValueUnit unit))
            {
                field = new(FieldOperation.RelationMaximum, parts[1], parts[2], IsOutbound: parts[0] == "outbound_max", Unit: unit);
                return true;
            }
        }

        return false;
    }

    private static bool TryParseAxis(string raw, out StructuredTagAxis axis)
    {
        switch (raw)
        {
            case "theme": axis = StructuredTagAxis.Theme; return true;
            case "value_chain": axis = StructuredTagAxis.ValueChain; return true;
            case "sensitivity": axis = StructuredTagAxis.Sensitivity; return true;
            default: axis = default; return false;
        }
    }

    private static bool TryParseUnit(string raw, out RelationValueUnit unit)
    {
        switch (raw)
        {
            case "ratio": unit = RelationValueUnit.Ratio; return true;
            case "jpy": unit = RelationValueUnit.Jpy; return true;
            case "usd": unit = RelationValueUnit.Usd; return true;
            case "count": unit = RelationValueUnit.Count; return true;
            default: unit = default; return false;
        }
    }
}