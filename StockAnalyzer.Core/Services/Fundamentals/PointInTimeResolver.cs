using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models.Fundamentals;

namespace StockAnalyzer.Core.Services.Fundamentals;

/// <summary>
/// Pure, deterministic point-in-time resolver over <see cref="FiledFact"/> rows.
/// Enforces filing visibility (<c>filed_date &lt;= D</c>), highest <c>mapping_version</c> per <c>doc_id</c>,
/// <c>TotalAssets</c> fiscal-year anchoring, 550-day staleness, 350..380-day fiscal-year adjacency,
/// consolidated-first basis selection, restatement tie-breaking, and duration length validation.
/// </summary>
public static class PointInTimeResolver
{
    public const int DefaultStaleDays = 550;
    public const int MinAnnualDays = 350;
    public const int MaxAnnualDays = 380;
    public const string TotalAssetsItemKey = "TotalAssets";
    public const string ConsolidatedBasis = "Consolidated";
    public const string NonConsolidatedBasis = "NonConsolidated";
    public const string EntityBasis = "Entity";

    public static DateOnly ResolveAsOfDate(DateOnly? asOfDate, TimeProvider? timeProvider = null)
        => asOfDate ?? DateOnly.FromDateTime((timeProvider ?? TimeProvider.System).GetLocalNow().DateTime);

    public static FiledFactResolution Resolve(
        IReadOnlyList<FiledFact> facts,
        DateOnly asOfDate,
        string item,
        int fiscalOffset = 0,
        int staleDays = DefaultStaleDays,
        bool hasStore = true)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentException.ThrowIfNullOrWhiteSpace(item);
        ArgumentOutOfRangeException.ThrowIfNegative(fiscalOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(staleDays);

        var prepared = Prepare(facts, asOfDate, staleDays, hasStore);
        return prepared.Resolve(item, fiscalOffset);
    }

    public static PointInTimeContext Prepare(
        IReadOnlyList<FiledFact> facts,
        DateOnly asOfDate,
        int staleDays = DefaultStaleDays,
        bool hasStore = true)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentOutOfRangeException.ThrowIfNegative(staleDays);

        if (!hasStore)
        {
            return PointInTimeContext.WithPreCheckFailure(asOfDate, FiledReason.NoStore);
        }

        if (facts.Count == 0)
        {
            return PointInTimeContext.WithPreCheckFailure(asOfDate, FiledReason.NoFilingAsOf);
        }

        var maxVersionByDoc = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < facts.Count; i++)
        {
            FiledFact fact = facts[i];
            if (fact.FiledDate > asOfDate)
            {
                continue;
            }

            if (!maxVersionByDoc.TryGetValue(fact.DocId, out int currentMax) || fact.MappingVersion > currentMax)
            {
                maxVersionByDoc[fact.DocId] = fact.MappingVersion;
            }
        }

        if (maxVersionByDoc.Count == 0)
        {
            return PointInTimeContext.WithPreCheckFailure(asOfDate, FiledReason.NoFilingAsOf);
        }

        var rowsByPeriodEnd = new Dictionary<DateOnly, List<FiledFact>>();
        var fiscalEndsSet = new HashSet<DateOnly>();

        for (int i = 0; i < facts.Count; i++)
        {
            FiledFact fact = facts[i];
            if (fact.FiledDate > asOfDate)
            {
                continue;
            }

            if (!maxVersionByDoc.TryGetValue(fact.DocId, out int maxVer) || fact.MappingVersion != maxVer)
            {
                continue;
            }

            if (!rowsByPeriodEnd.TryGetValue(fact.PeriodEnd, out var periodRows))
            {
                periodRows = new List<FiledFact>();
                rowsByPeriodEnd[fact.PeriodEnd] = periodRows;
            }

            periodRows.Add(fact);

            if (string.Equals(fact.Item, TotalAssetsItemKey, StringComparison.Ordinal))
            {
                fiscalEndsSet.Add(fact.PeriodEnd);
            }
        }

        if (fiscalEndsSet.Count == 0)
        {
            return PointInTimeContext.WithPreCheckFailure(asOfDate, FiledReason.NoFilingAsOf);
        }

        var fiscalEnds = fiscalEndsSet.ToArray();
        Array.Sort(fiscalEnds, static (a, b) => b.CompareTo(a));

        if (asOfDate.DayNumber - fiscalEnds[0].DayNumber > staleDays)
        {
            return PointInTimeContext.WithPreCheckFailure(asOfDate, FiledReason.Stale);
        }

        return new PointInTimeContext(asOfDate, fiscalEnds, rowsByPeriodEnd);
    }
}

/// <summary>
/// Pre-indexed point-in-time snapshot for one symbol as of <see cref="AsOfDate"/>.
/// </summary>
public sealed class PointInTimeContext
{
    private readonly DateOnly[] _fiscalEnds;
    private readonly Dictionary<DateOnly, List<FiledFact>> _rowsByPeriodEnd;
    private readonly Dictionary<DateOnly, bool> _hasConsolidatedByPeriodEnd = new();
    private readonly FiledReason _preCheckFailure;
    private readonly int _maxContiguousOffset;

    private PointInTimeContext(DateOnly asOfDate, FiledReason preCheckFailure)
    {
        AsOfDate = asOfDate;
        _preCheckFailure = preCheckFailure;
        _fiscalEnds = Array.Empty<DateOnly>();
        _rowsByPeriodEnd = new Dictionary<DateOnly, List<FiledFact>>();
        _maxContiguousOffset = -1;
    }

    internal PointInTimeContext(
        DateOnly asOfDate,
        DateOnly[] fiscalEndsDescending,
        Dictionary<DateOnly, List<FiledFact>> rowsByPeriodEnd)
    {
        AsOfDate = asOfDate;
        _preCheckFailure = FiledReason.None;
        _fiscalEnds = fiscalEndsDescending;
        _rowsByPeriodEnd = rowsByPeriodEnd;

        int maxContiguous = 0;
        for (int j = 0; j < fiscalEndsDescending.Length - 1; j++)
        {
            int gap = fiscalEndsDescending[j].DayNumber - fiscalEndsDescending[j + 1].DayNumber;
            if (gap < PointInTimeResolver.MinAnnualDays || gap > PointInTimeResolver.MaxAnnualDays)
            {
                break;
            }

            maxContiguous = j + 1;
        }

        _maxContiguousOffset = fiscalEndsDescending.Length == 0 ? -1 : maxContiguous;
    }

    internal static PointInTimeContext WithPreCheckFailure(DateOnly asOfDate, FiledReason reason)
        => new(asOfDate, reason);

    public DateOnly AsOfDate { get; }

    public FiledReason PreCheckFailure => _preCheckFailure;

    public IReadOnlyList<DateOnly> FiscalPeriodEnds => _fiscalEnds;

    public bool TryGetFiscalPeriodEnd(int fiscalOffset, out DateOnly periodEnd, out FiledReason failureReason)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fiscalOffset);

        if (_preCheckFailure != FiledReason.None)
        {
            periodEnd = default;
            failureReason = _preCheckFailure;
            return false;
        }

        if (fiscalOffset >= _fiscalEnds.Length || fiscalOffset > _maxContiguousOffset)
        {
            periodEnd = default;
            failureReason = FiledReason.MissingPriorYear;
            return false;
        }

        periodEnd = _fiscalEnds[fiscalOffset];
        failureReason = FiledReason.None;
        return true;
    }

    public FiledFactResolution Resolve(string item, int fiscalOffset = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(item);
        ArgumentOutOfRangeException.ThrowIfNegative(fiscalOffset);

        if (!TryGetFiscalPeriodEnd(fiscalOffset, out DateOnly targetPeriodEnd, out FiledReason failureReason))
        {
            return new FiledFactResolution(FiledValue.Missing(failureReason));
        }

        if (!_rowsByPeriodEnd.TryGetValue(targetPeriodEnd, out List<FiledFact>? periodRows) || periodRows.Count == 0)
        {
            return new FiledFactResolution(FiledValue.Missing(FiledReason.NotReported), FiscalPeriodEnd: targetPeriodEnd);
        }

        string requiredBasis = HasConsolidatedRows(targetPeriodEnd, periodRows)
            ? PointInTimeResolver.ConsolidatedBasis
            : PointInTimeResolver.NonConsolidatedBasis;

        bool found = false;
        FiledFact winner = default;

        for (int i = 0; i < periodRows.Count; i++)
        {
            FiledFact candidate = periodRows[i];
            if (!string.Equals(candidate.Item, item, StringComparison.Ordinal))
            {
                continue;
            }

            bool eligible = string.Equals(candidate.Consolidation, PointInTimeResolver.EntityBasis, StringComparison.Ordinal)
                || string.Equals(candidate.Consolidation, requiredBasis, StringComparison.Ordinal);
            if (!eligible)
            {
                continue;
            }

            if (!found || IsPreferred(candidate, winner))
            {
                winner = candidate;
                found = true;
            }
        }

        if (!found)
        {
            return new FiledFactResolution(FiledValue.Missing(FiledReason.NotReported), FiscalPeriodEnd: targetPeriodEnd);
        }

        if (FundamentalItemsCatalog.IsDuration(item) && winner.PeriodStart is { } periodStart)
        {
            int durationDays = (winner.PeriodEnd.DayNumber - periodStart.DayNumber) + 1;
            if (durationDays < PointInTimeResolver.MinAnnualDays || durationDays > PointInTimeResolver.MaxAnnualDays)
            {
                return new FiledFactResolution(
                    FiledValue.Missing(FiledReason.NonAnnualPeriod),
                    winner,
                    targetPeriodEnd);
            }
        }

        return new FiledFactResolution(
            FiledValue.Of(winner.Value),
            winner,
            targetPeriodEnd);
    }

    private bool HasConsolidatedRows(DateOnly periodEnd, List<FiledFact> periodRows)
    {
        if (_hasConsolidatedByPeriodEnd.TryGetValue(periodEnd, out bool cached))
        {
            return cached;
        }

        bool hasConsolidated = false;
        for (int i = 0; i < periodRows.Count; i++)
        {
            if (string.Equals(periodRows[i].Consolidation, PointInTimeResolver.ConsolidatedBasis, StringComparison.Ordinal))
            {
                hasConsolidated = true;
                break;
            }
        }

        _hasConsolidatedByPeriodEnd[periodEnd] = hasConsolidated;
        return hasConsolidated;
    }

    private static bool IsPreferred(FiledFact candidate, FiledFact current)
    {
        int filedCmp = candidate.FiledDate.CompareTo(current.FiledDate);
        if (filedCmp != 0) return filedCmp > 0;

        int docCmp = string.CompareOrdinal(candidate.DocId, current.DocId);
        if (docCmp != 0) return docCmp > 0;

        return candidate.IngestedAt.CompareTo(current.IngestedAt) > 0;
    }
}
