using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Common;

/// <summary>
/// Lets one writer at a time work on a file path. <see cref="AtomicJsonFile.SaveAsync{T}"/> writes through a per-call temporary
/// file (<c>&lt;file&gt;.&lt;guid&gt;.tmp</c>) opened with <see cref="FileShare.None"/>, and overlapping saves of the same file
/// without serialization can race on replacement so an older snapshot overwrites a newer one. A caller that can be invoked
/// repeatedly (settings saved on every change) takes the gate around the save instead.
/// </summary>
/// <remarks>
/// Guarantees: one holder per path at a time; different paths run in parallel. It does NOT guarantee the order in which waiting
/// callers proceed (<see cref="SemaphoreSlim"/> does not document it), so each caller must write the snapshot of its own call.
/// The table holds an entry only while somebody holds or waits for it, so it does not grow with the number of paths used.
/// </remarks>
public static class SerializedPathGate
{
    private sealed class Entry
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int References;
    }

    private sealed class ScopeNode
    {
        public readonly string NormalizedKey;
        public readonly ScopeNode? Parent;
        public volatile bool Active = true;

        public ScopeNode(string normalizedKey, ScopeNode? parent)
        {
            NormalizedKey = normalizedKey;
            Parent = parent;
        }
    }

    private static readonly object TableLock = new();
    private static readonly Dictionary<string, Entry> Table = new(StringComparer.FromComparison(PathDiscovery.PathComparison));
    private static readonly AsyncLocal<ScopeNode?> ActiveScopes = new();

    /// <summary>True while somebody holds or waits for <paramref name="path"/>. For tests.</summary>
    internal static bool IsTracked(string path)
    {
        lock (TableLock) return Table.ContainsKey(Path.GetFullPath(path));
    }

    /// <summary>Number of currently tracked path lock entries under <paramref name="rootPrefix"/>. For parallel-safe tests.</summary>
    internal static int CountTrackedUnder(string rootPrefix)
    {
        string prefix = Path.GetFullPath(rootPrefix);
        lock (TableLock)
        {
            int count = 0;
            foreach (string key in Table.Keys)
            {
                if (key.StartsWith(prefix, PathDiscovery.PathComparison))
                {
                    count++;
                }
            }
            return count;
        }
    }

    private static bool IsHeldInCurrentScope(string normalizedKey)
    {
        for (ScopeNode? node = ActiveScopes.Value; node is not null; node = node.Parent)
        {
            if (node.Active && string.Equals(node.NormalizedKey, normalizedKey, PathDiscovery.PathComparison))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Waits until no other caller holds <paramref name="path"/>, then returns a holder whose <see cref="IDisposable.Dispose"/>
    /// (idempotent) releases it. Rejects same-key re-entry inside an active <see cref="ExecuteAsync"/> scope before waiting.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException">The caller already holds <paramref name="path"/> inside an active serialized scope.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled while waiting; nothing stays tracked.</exception>
    public static async ValueTask<IDisposable> AcquireAsync(string path, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path must not be empty.", nameof(path));

        string key = Path.GetFullPath(path);
        if (IsHeldInCurrentScope(key))
        {
            throw new InvalidOperationException($"Re-entrant acquisition of path lock '{key}' is prohibited.");
        }

        Entry entry;
        lock (TableLock)
        {
            if (!Table.TryGetValue(key, out entry!))
            {
                entry = new Entry();
                Table.Add(key, entry);
            }
            entry.References++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            Leave(key, entry);
            throw;
        }

        return new Holder(key, entry);
    }

    /// <summary>
    /// Normalizes <paramref name="paths"/> via <see cref="Path.GetFullPath"/>, deduplicates using <see cref="PathDiscovery.PathComparison"/>,
    /// rejects any same-key re-entry before waiting, acquires in <see cref="StringComparer.Ordinal"/> order, and returns a composite holder
    /// that releases every acquired lock in reverse order (including on partial failure or cancellation).
    /// </summary>
    public static async ValueTask<IDisposable> AcquireOrderedAsync(IEnumerable<string> paths, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string[] orderedKeys = NormalizeDeduplicateAndOrderKeys(paths);
        var acquired = new List<IDisposable>(orderedKeys.Length);
        try
        {
            foreach (string key in orderedKeys)
            {
                acquired.Add(await AcquireAsync(key, ct).ConfigureAwait(false));
            }
            return new OrderedMultiHolder(acquired);
        }
        catch
        {
            ReleaseReverse(acquired);
            throw;
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> under serialized path lock(s) with lexical async-flow re-entry detection and reverse-order release.
    /// </summary>
    public static Task<T> ExecuteAsync<T>(string path, Func<Task<T>> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(action);
        return ExecuteAsync(new[] { path }, action, ct);
    }

    /// <summary>
    /// Runs <paramref name="action"/> under normalized, deduplicated, ordinal-ordered path locks with async-flow re-entry detection
    /// and reverse-order release even on fault or cancellation.
    /// </summary>
    public static async Task<T> ExecuteAsync<T>(IEnumerable<string> paths, Func<Task<T>> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(action);

        string[] orderedKeys = NormalizeDeduplicateAndOrderKeys(paths);
        var acquired = new List<IDisposable>(orderedKeys.Length);
        ScopeNode? saved = ActiveScopes.Value;
        var pushed = new List<ScopeNode>(orderedKeys.Length);

        try
        {
            foreach (string key in orderedKeys)
            {
                acquired.Add(await AcquireAsync(key, ct).ConfigureAwait(false));
            }

            ScopeNode? head = saved;
            foreach (string key in orderedKeys)
            {
                head = new ScopeNode(key, head);
                pushed.Add(head);
            }
            ActiveScopes.Value = head;

            return await action().ConfigureAwait(false);
        }
        finally
        {
            foreach (ScopeNode node in pushed)
            {
                node.Active = false;
            }
            ActiveScopes.Value = saved;
            ReleaseReverse(acquired);
        }
    }

    private static string[] NormalizeDeduplicateAndOrderKeys(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.FromComparison(PathDiscovery.PathComparison));
        foreach (string raw in paths)
        {
            ArgumentNullException.ThrowIfNull(raw);
            if (string.IsNullOrWhiteSpace(raw))
            {
                throw new ArgumentException("Path must not be empty.", nameof(paths));
            }

            string normalized = Path.GetFullPath(raw);
            if (IsHeldInCurrentScope(normalized))
            {
                throw new InvalidOperationException($"Re-entrant acquisition of path lock '{normalized}' is prohibited.");
            }
            seen.Add(normalized);
        }

        if (seen.Count == 0)
        {
            return Array.Empty<string>();
        }

        string[] ordered = new string[seen.Count];
        seen.CopyTo(ordered);
        Array.Sort(ordered, StringComparer.Ordinal);
        return ordered;
    }

    private static void ReleaseReverse(List<IDisposable> acquired)
    {
        for (int i = acquired.Count - 1; i >= 0; i--)
        {
            acquired[i].Dispose();
        }
    }

    private static void Leave(string key, Entry entry)
    {
        lock (TableLock)
        {
            if (--entry.References == 0)
            {
                Table.Remove(key);
                entry.Semaphore.Dispose();
            }
        }
    }

    private sealed class Holder : IDisposable
    {
        private readonly string _key;
        private readonly Entry _entry;
        private int _released;

        public Holder(string key, Entry entry)
        {
            _key = key;
            _entry = entry;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            _entry.Semaphore.Release();
            Leave(_key, _entry);
        }
    }

    private sealed class OrderedMultiHolder : IDisposable
    {
        private readonly List<IDisposable> _holders;
        private int _released;

        public OrderedMultiHolder(List<IDisposable> holders) => _holders = holders;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            ReleaseReverse(_holders);
        }
    }
}
