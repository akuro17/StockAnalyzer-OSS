using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

/// <summary>One logical key after layer selection. Row identifies the key, but is not a proven winner when alternatives remain.</summary>
internal readonly record struct KnowledgeRowSelection<T>(T Row, List<T>? Alternatives = null, bool MayBeHidden = false)
    where T : class
{
    internal bool IsAmbiguous => Alternatives is not null || MayBeHidden;

    // Scope the conflict without treating the first tied row as the winner. No collection is
    // allocated for ordinary rows or exact duplicates.
    internal bool AnyMatches<TState>(TState state, Func<T, TState, bool> matches, CancellationToken cancellationToken)
    {
        if (matches(Row, state))
        {
            return true;
        }

        if (Alternatives is not null)
        {
            foreach (T other in Alternatives)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (matches(other, state))
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>Single two-layer winner selection for relation edges and structured tags.</summary>
public static class KnowledgeLayerMerger
{
    public static IReadOnlyList<RelationEdge> MergeRelations(
        IReadOnlyList<RelationEdge> baseRows,
        IReadOnlyList<RelationEdge> overrideRows,
        KnowledgeQueryLayerScope layerScope = KnowledgeQueryLayerScope.Effective,
        DateOnly? asOf = null) =>
        RequireProvenRows(ResolveRelations(baseRows, overrideRows, layerScope, asOf, CancellationToken.None));

    public static IReadOnlyList<StructuredTagRecord> MergeStructuredTags(
        IReadOnlyList<StructuredTagRecord> baseRows,
        IReadOnlyList<StructuredTagRecord> overrideRows,
        KnowledgeQueryLayerScope layerScope = KnowledgeQueryLayerScope.Effective,
        DateOnly? asOf = null) =>
        RequireProvenRows(ResolveStructuredTags(baseRows, overrideRows, layerScope, asOf, CancellationToken.None));

    internal static IReadOnlyList<KnowledgeRowSelection<RelationEdge>> ResolveRelations(
        IReadOnlyList<RelationEdge> baseRows, IReadOnlyList<RelationEdge> overrideRows,
        KnowledgeQueryLayerScope layerScope, DateOnly? asOf, CancellationToken cancellationToken) =>
        Resolve(baseRows, overrideRows, layerScope, asOf,
            static row => new RelationKey(row.FromEntityId, row.ToEntityId, row.RelationType),
            static row => row.AsOf, static row => row.IsDeleted, static row => row.TombstoneAsOfMax,
            static (a, b) => CompareBase(a.AsOf, a.Confidence, a.Source, a.UpdatedAtUtc, b.AsOf, b.Confidence, b.Source, b.UpdatedAtUtc),
            static (a, b) => CompareOverride(a.AsOf, a.UpdatedAtUtc, a.IsDeleted, b.AsOf, b.UpdatedAtUtc, b.IsDeleted),
            cancellationToken);

    internal static IReadOnlyList<KnowledgeRowSelection<StructuredTagRecord>> ResolveStructuredTags(
        IReadOnlyList<StructuredTagRecord> baseRows, IReadOnlyList<StructuredTagRecord> overrideRows,
        KnowledgeQueryLayerScope layerScope, DateOnly? asOf, CancellationToken cancellationToken) =>
        Resolve(baseRows, overrideRows, layerScope, asOf,
            static row => new TagKey(row.CanonicalSymbol, row.Axis, row.TagId),
            static row => row.AsOf, static row => row.IsDeleted, static row => row.TombstoneAsOfMax,
            static (a, b) => CompareBase(a.AsOf, a.Confidence, a.Source, a.UpdatedAtUtc, b.AsOf, b.Confidence, b.Source, b.UpdatedAtUtc),
            static (a, b) => CompareOverride(a.AsOf, a.UpdatedAtUtc, a.IsDeleted, b.AsOf, b.UpdatedAtUtc, b.IsDeleted),
            cancellationToken);

    private static IReadOnlyList<T> RequireProvenRows<T>(IReadOnlyList<KnowledgeRowSelection<T>> selections) where T : class
    {
        var result = new List<T>(selections.Count);
        foreach (KnowledgeRowSelection<T> selection in selections)
        {
            if (selection.IsAmbiguous)
            {
                throw new InvalidDataException("Equally ranked knowledge rows disagree.");
            }

            result.Add(selection.Row);
        }

        return result;
    }

    private static IReadOnlyList<KnowledgeRowSelection<T>> Resolve<T, TKey>(
        IReadOnlyList<T> baseRows, IReadOnlyList<T> overrideRows, KnowledgeQueryLayerScope scope, DateOnly? asOf,
        Func<T, TKey> key, Func<T, DateOnly> date, Func<T, bool> isDeleted, Func<T, DateOnly?> tombstoneCap,
        Comparison<T> basePriority, Comparison<T> overridePriority, CancellationToken cancellationToken)
        where T : class where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(baseRows);
        ArgumentNullException.ThrowIfNull(overrideRows);

        if (scope == KnowledgeQueryLayerScope.Base)
        {
            return new List<KnowledgeRowSelection<T>>(Select(baseRows, asOf, key, date, basePriority, cancellationToken).Values);
        }

        if (scope == KnowledgeQueryLayerScope.Override)
        {
            return new List<KnowledgeRowSelection<T>>(Select(overrideRows, asOf, key, date, overridePriority, cancellationToken).Values);
        }

        var bases = Select(baseRows, asOf, key, date, basePriority, cancellationToken);
        var overrides = Select(overrideRows, asOf, key, date, overridePriority, cancellationToken);
        var keys = new HashSet<TKey>(bases.Keys);
        keys.UnionWith(overrides.Keys);
        var result = new List<KnowledgeRowSelection<T>>(keys.Count);

        foreach (TKey rowKey in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool hasBase = bases.TryGetValue(rowKey, out var b);
            if (!overrides.TryGetValue(rowKey, out var o))
            {
                result.Add(b);
                continue;
            }

            if (!isDeleted(o.Row))
            {
                // All candidates at the same override priority have the same IsDeleted.
                result.Add(o);
                continue;
            }

            if (!hasBase)
            {
                continue;
            }

            DateOnly baseDate = date(b.Row); // Identical for all top-ranked base candidates.
            bool hides = Covers(tombstoneCap(o.Row), baseDate);
            bool exposes = !hides;
            if (o.Alternatives is not null)
            {
                foreach (T alternative in o.Alternatives)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool alternativeHides = Covers(tombstoneCap(alternative), baseDate);
                    hides |= alternativeHides;
                    exposes |= !alternativeHides;
                    if (hides && exposes) break;
                }
            }

            if (exposes)
            {
                // Disagreement between tied tombstones matters only when coverage of the
                // effective base actually differs. Never expose the selected base in that case.
                result.Add(b with { MayBeHidden = hides });
            }
        }

        return result;
    }

    private static bool Covers(DateOnly? cap, DateOnly baseDate) => !cap.HasValue || baseDate <= cap.Value;

    private static Dictionary<TKey, KnowledgeRowSelection<T>> Select<T, TKey>(
        IReadOnlyList<T> rows, DateOnly? asOf, Func<T, TKey> key, Func<T, DateOnly> date,
        Comparison<T> priority, CancellationToken cancellationToken) where T : class where TKey : notnull
    {
        var winners = new Dictionary<TKey, KnowledgeRowSelection<T>>();
        foreach (T row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (asOf.HasValue && date(row) > asOf.Value)
            {
                continue;
            }

            TKey rowKey = key(row);
            if (!winners.TryGetValue(rowKey, out var existing))
            {
                winners.Add(rowKey, new(row));
                continue;
            }

            int order = priority(row, existing.Row);
            if (order > 0)
            {
                winners[rowKey] = new(row);
            }
            else if (order == 0 && !EqualityComparer<T>.Default.Equals(row, existing.Row))
            {
                if (existing.Alternatives is null)
                {
                    winners[rowKey] = existing with { Alternatives = new List<T> { row } };
                }
                else
                {
                    existing.Alternatives.Add(row);
                }
            }
        }

        return winners;
    }

    private static int CompareBase(DateOnly aDate, decimal aConfidence, string aSource, DateTime aUpdated,
        DateOnly bDate, decimal bConfidence, string bSource, DateTime bUpdated)
    {
        int order = aDate.CompareTo(bDate);
        if (order != 0) return order;
        order = aConfidence.CompareTo(bConfidence);
        if (order != 0) return order;
        order = StringComparer.Ordinal.Compare(bSource, aSource);
        return order != 0 ? order : aUpdated.CompareTo(bUpdated);
    }

    private static int CompareOverride(DateOnly aDate, DateTime aUpdated, bool aDeleted,
        DateOnly bDate, DateTime bUpdated, bool bDeleted)
    {
        int order = aDate.CompareTo(bDate);
        if (order != 0) return order;
        order = aUpdated.CompareTo(bUpdated);
        return order != 0 ? order : aDeleted.CompareTo(bDeleted);
    }

    private readonly record struct RelationKey(string FromEntityId, string ToEntityId, string RelationType);
    private readonly record struct TagKey(string CanonicalSymbol, StructuredTagAxis Axis, string TagId);
}