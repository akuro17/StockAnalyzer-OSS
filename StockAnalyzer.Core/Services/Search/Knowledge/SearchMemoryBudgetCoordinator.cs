using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;

namespace StockAnalyzer.Core.Services.Search.Knowledge;

public enum SearchStoreKind
{
    Metadata,
    Relations,
    Entities,
    StructuredTags
}

public sealed class KnowledgeSnapshotLimitException : InvalidOperationException
{
    internal KnowledgeSnapshotLimitException() : base("Search knowledge snapshot exceeds the configured memory budget.")
    {
    }
}

public readonly record struct SearchMemoryBudget(
    long EffectiveTotalBudgetBytes,
    long EffectiveLongTextThresholdBytes);

public readonly record struct SearchBudgetDecision(
    bool EvictMetadataLongText,
    ImmutableArray<SearchStoreKind> DemotedKnowledgeStores,
    long TotalEstimatedBytes);

/// <summary>
/// Lock-safe memory budget coordinator for the 4 search stores.
/// Never invokes provider callbacks while holding its internal lock (eliminates AB-BA deadlocks).
/// </summary>
public sealed class SearchMemoryBudgetCoordinator
{
    public const long TotalHardCapBytes = 256L * 1024L * 1024L;
    public const long LongTextHardCapBytes = 128L * 1024L * 1024L;

    private readonly object _lock = new();
    private readonly Dictionary<SearchStoreKind, long> _storeBytes = new();
    private readonly SearchMemoryBudget _budget;
    private long _reservedSnapshotBytes;

    public SearchMemoryBudgetCoordinator(long? hostEffectiveWorkingBudgetBytes = null)
    {
        long total = hostEffectiveWorkingBudgetBytes.HasValue && hostEffectiveWorkingBudgetBytes.Value > 0
            ? Math.Min(TotalHardCapBytes, (long)Math.Floor(hostEffectiveWorkingBudgetBytes.Value * 0.35))
            : TotalHardCapBytes;
        long longText = Math.Min(LongTextHardCapBytes, total / 2L);
        _budget = new SearchMemoryBudget(Math.Max(1L, total), Math.Max(1L, longText));
    }

    public SearchMemoryBudget Budget => _budget;

    // Admission covers concurrent snapshot loads, not the ownership lifetime of returned snapshots.
    internal IDisposable ReserveSnapshot(long estimatedBytes)
    {
        lock (_lock)
        {
            _storeBytes.TryGetValue(SearchStoreKind.Metadata, out long metadataBytes);
            long available = _budget.EffectiveTotalBudgetBytes - Math.Min(metadataBytes, _budget.EffectiveTotalBudgetBytes);
            if (estimatedBytes < 0 || _reservedSnapshotBytes > available || estimatedBytes > available - _reservedSnapshotBytes)
            {
                throw new KnowledgeSnapshotLimitException();
            }

            _reservedSnapshotBytes += estimatedBytes;
        }

        return new SnapshotLease(this, estimatedBytes);
    }

    private sealed class SnapshotLease(SearchMemoryBudgetCoordinator owner, long bytes) : IDisposable
    {
        private SearchMemoryBudgetCoordinator? _owner = owner;

        public void Dispose()
        {
            SearchMemoryBudgetCoordinator? released = Interlocked.Exchange(ref _owner, null);
            if (released is null)
            {
                return;
            }

            lock (released._lock)
            {
                released._reservedSnapshotBytes -= bytes;
            }
        }
    }

    public SearchBudgetDecision ReportUsage(SearchStoreKind store, long estimatedBytes)
    {
        long clamped = Math.Max(0L, estimatedBytes);
        lock (_lock)
        {
            _storeBytes[store] = clamped;
            return EvaluateLocked();
        }
    }

    public SearchBudgetDecision GetDecision()
    {
        lock (_lock)
        {
            return EvaluateLocked();
        }
    }

    private SearchBudgetDecision EvaluateLocked()
    {
        long total = 0L;
        foreach (long v in _storeBytes.Values)
        {
            total += v;
        }

        _storeBytes.TryGetValue(SearchStoreKind.Metadata, out long metaBytes);
        bool evictLongText = metaBytes > _budget.EffectiveLongTextThresholdBytes || total > _budget.EffectiveTotalBudgetBytes;

        var demoted = ImmutableArray.CreateBuilder<SearchStoreKind>();
        if (total > _budget.EffectiveTotalBudgetBytes)
        {
            var candidates = new List<(SearchStoreKind Kind, long Bytes)>();
            foreach (KeyValuePair<SearchStoreKind, long> kvp in _storeBytes)
            {
                if (kvp.Key != SearchStoreKind.Metadata && kvp.Value > 0)
                {
                    candidates.Add((kvp.Key, kvp.Value));
                }
            }

            candidates.Sort(static (a, b) =>
            {
                int cmp = b.Bytes.CompareTo(a.Bytes);
                return cmp != 0 ? cmp : a.Kind.CompareTo(b.Kind);
            });

            long remaining = total;
            foreach ((SearchStoreKind kind, long bytes) in candidates)
            {
                if (remaining <= _budget.EffectiveTotalBudgetBytes)
                {
                    break;
                }

                demoted.Add(kind);
                remaining -= bytes;
            }
        }

        return new SearchBudgetDecision(evictLongText, demoted.ToImmutable(), total);
    }
}