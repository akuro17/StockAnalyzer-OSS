using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.McpServer.Catalog;

/// <summary>
/// Thread-safe volatile in-memory LRU cache with sliding-free fixed TTL for pair-screening responses,
/// enabling downstream tools to reference screening outputs by opaque handle without round-tripping large payloads.
/// </summary>
internal sealed class PairScreeningResultStore
{
    public const int MaxHandles = 8;
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MaxTtl = TimeSpan.FromDays(1);
    public const string HandlePrefix = "pair_scr_";

    private sealed record Entry(string HandleId, PairScreenResponse Response, DateTimeOffset ExpiresAtUtc);

    private readonly object _sync = new();
    private readonly LinkedList<Entry> _lru = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _byId = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _ttl;
    private long _nextSequence;

    /// <summary>
    /// Initializes a new instance of <see cref="PairScreeningResultStore"/> with optional time provider and TTL overrides.
    /// </summary>
    public PairScreeningResultStore(TimeProvider? timeProvider = null, TimeSpan? ttl = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        TimeSpan effectiveTtl = ttl ?? DefaultTtl;
        if (effectiveTtl <= TimeSpan.Zero || effectiveTtl > MaxTtl)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ttl),
                effectiveTtl,
                FormattableString.Invariant($"TTL must be greater than zero and at most {MaxTtl}."));
        }

        _ttl = effectiveTtl;
    }

    /// <summary>Gets the number of non-expired cached handles currently held in the store.</summary>
    public int Count
    {
        get
        {
            lock (_sync)
            {
                PurgeExpiredLocked(_timeProvider.GetUtcNow());
                return _byId.Count;
            }
        }
    }

    /// <summary>
    /// Stores <paramref name="response"/> under a new deterministic unique handle id, purging expired handles first
    /// and evicting the least-recently-used handle if capacity (<see cref="MaxHandles"/>) is reached.
    /// </summary>
    public string Store(PairScreenResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        lock (_sync)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            PurgeExpiredLocked(now);

            while (_byId.Count >= MaxHandles && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _byId.Remove(oldest.Value.HandleId);
            }

            _nextSequence++;
            string handleId = string.Create(CultureInfo.InvariantCulture, $"{HandlePrefix}{_nextSequence:D6}");
            var entry = new Entry(handleId, response, now + _ttl);
            LinkedListNode<Entry> node = _lru.AddFirst(entry);
            _byId.Add(handleId, node);
            return handleId;
        }
    }

    /// <summary>
    /// Looks up a cached pair-screening response by handle id, purging expired entries first and promoting a hit
    /// to the most-recently-used position.
    /// </summary>
    public bool TryGet(string? handleId, [NotNullWhen(true)] out PairScreenResponse? response)
    {
        if (string.IsNullOrWhiteSpace(handleId))
        {
            response = null;
            return false;
        }

        lock (_sync)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            PurgeExpiredLocked(now);

            if (!_byId.TryGetValue(handleId, out LinkedListNode<Entry>? node))
            {
                response = null;
                return false;
            }

            if (node != _lru.First)
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
            }

            response = node.Value.Response;
            return true;
        }
    }

    /// <summary>Removes all cached handles from the store.</summary>
    public void Clear()
    {
        lock (_sync)
        {
            _lru.Clear();
            _byId.Clear();
        }
    }

    private void PurgeExpiredLocked(DateTimeOffset now)
    {
        LinkedListNode<Entry>? current = _lru.First;
        while (current is not null)
        {
            LinkedListNode<Entry>? next = current.Next;
            if (now >= current.Value.ExpiresAtUtc)
            {
                _lru.Remove(current);
                _byId.Remove(current.Value.HandleId);
            }

            current = next;
        }
    }
}
