using System.Text.Json;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.Catalog;

/// <summary>One stored screener/filter symbol list identified by an opaque handle within the current server runtime.</summary>
internal sealed record SymbolListHandleEntry(string ResultId, string SourceTool, IReadOnlyList<string> Symbols);

/// <summary>The score slots captured from the original run, with no duplicate symbol text or independently sorted rows.</summary>
internal sealed class StoredResultRows(bool hasSortValues, decimal?[]? scores, long logicalBytes)
{
    public bool HasSortValues { get; } = hasSortValues;
    public long LogicalBytes { get; } = logicalBytes;
    public decimal? GetSortValue(int index) => scores?[index];
}

internal sealed record ResultHandlePageSnapshot(SymbolListHandleEntry Entry, StoredResultRows? Rows);
internal readonly record struct ResultHandleListing(SymbolListHandleEntry Entry, bool RowsAvailable);

internal enum ResultHandlePublication
{
    Published,
    Cancelled,
    TimedOut,
    Refused,
}

/// <summary>
/// Thread-safe volatile in-memory LRU cache of symbol lists emitted by <c>sa_run_screener</c> and <c>sa_filter_tickers</c>
/// when <c>storeResult: true</c>, allowing downstream tools to consume symbols without round-tripping large arrays through chat context.
/// </summary>
internal sealed class McpResultHandleStore
{
    public const int MaxHandles = 32;
    internal const long MaxDetailBytes = 32L * 1024 * 1024;
    private const long DetailEntryBytes = 128L;
    private const long DetailRowBytes = 40L;
    public const string HandlePrefix = "res_";
    public const string StoreResultArgument = "storeResult";
    public const string SymbolsFromResultIdArgument = "symbolsFromResultId";
    public const string ResultOffsetArgument = "resultOffset";
    public const string ResultLimitArgument = "resultLimit";
    public const string ResultIdKey = "resultId";

    internal sealed class CachedHandle(SymbolListHandleEntry entry, StoredResultRows? detail)
    {
        public SymbolListHandleEntry Entry { get; } = entry;
        public StoredResultRows? Detail { get; set; } = detail;
    }

    /// <summary>A fully prepared entry. Its opaque id can be serialized, but it has no cache membership or recency until accepted.</summary>
    internal sealed class PreparedPublication(McpResultHandleStore owner, LinkedListNode<CachedHandle> node, string? inputResultId)
    {
        internal SymbolListHandleEntry Entry => node.Value.Entry;
        internal bool Published { get; set; }

        internal ResultHandlePublication TryPublish(
            CancellationToken cancellationToken, Func<bool>? deadlineReached = null, Func<bool>? acceptResponse = null)
            => owner.Publish(this, node, inputResultId, cancellationToken, deadlineReached, acceptResponse);
    }

    private readonly object _sync = new();
    private readonly LinkedList<CachedHandle> _lru = new();
    private readonly Dictionary<string, LinkedListNode<CachedHandle>> _byId = new(MaxHandles, StringComparer.Ordinal);
    private long _nextSequence;
    private long _detailBytes;

    public int Count
    {
        get { lock (_sync) { return _byId.Count; } }
    }

    internal long DetailBytes
    {
        get { lock (_sync) { return _detailBytes; } }
    }

    /// <summary>Stores a defensive symbol-only snapshot for an already accepted in-process caller.</summary>
    public SymbolListHandleEntry Store(string sourceTool, IReadOnlyList<string> symbols)
    {
        PreparedPublication pending = Prepare(sourceTool, symbols, captureRows: false, sortValues: null, inputResultId: null);
        pending.TryPublish(CancellationToken.None);
        return pending.Entry;
    }

    internal PreparedPublication Prepare(
        string sourceTool, IReadOnlyList<string> symbols, bool captureRows, IReadOnlyDictionary<string, decimal?>? sortValues, string? inputResultId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTool);
        ArgumentNullException.ThrowIfNull(symbols);

        // The id is opaque; aborted preparations may leave sequence gaps but cannot change membership or recency.
        long sequence = Interlocked.Increment(ref _nextSequence);
        string resultId = FormattableString.Invariant($"{HandlePrefix}{sequence:D4}");
        string[] snapshot = symbols.ToArray();
        var entry = new SymbolListHandleEntry(resultId, sourceTool, Array.AsReadOnly(snapshot));

        StoredResultRows? detail = null;
        if (captureRows && TryMeasureDetail(snapshot.Length, out long bytes))
        {
            decimal?[]? scores = null;
            if (sortValues is not null && snapshot.Length > 0)
            {
                scores = new decimal?[snapshot.Length];
                for (int i = 0; i < snapshot.Length; i++)
                {
                    if (sortValues.TryGetValue(snapshot[i], out decimal? score))
                    {
                        scores[i] = score;
                    }
                }
            }

            // All strings are existing symbol-store fields or code constants; the detail owns no text payload.
            detail = new StoredResultRows(sortValues is not null, scores, bytes);
        }

        return new PreparedPublication(this, new LinkedListNode<CachedHandle>(new CachedHandle(entry, detail)), inputResultId?.Trim());
    }

    private static bool TryMeasureDetail(int rowCount, out long bytes)
    {
        try
        {
            bytes = checked(DetailEntryBytes + DetailRowBytes * rowCount);
            return bytes <= MaxDetailBytes;
        }
        catch (OverflowException)
        {
            bytes = 0;
            return false;
        }
    }

    private ResultHandlePublication Publish(
        PreparedPublication preparation, LinkedListNode<CachedHandle> node, string? inputResultId,
        CancellationToken cancellationToken, Func<bool>? deadlineReached, Func<bool>? acceptResponse)
    {
        lock (_sync)
        {
            if (preparation.Published || _byId.ContainsKey(node.Value.Entry.ResultId))
            {
                throw new InvalidOperationException("Result handle was already published.");
            }

            LinkedListNode<CachedHandle>? input = inputResultId is not null && _byId.TryGetValue(inputResultId, out var found) ? found : null;
            LinkedListNode<CachedHandle>? whole = _byId.Count == MaxHandles ? _lru.Last : null;
            if (whole is not null && whole == input && whole.Previous is not null)
            {
                whole = whole.Previous;
            }

            // Plan the complete eviction set in the same order as the accepted call's input refresh.
            long incoming = node.Value.Detail?.LogicalBytes ?? 0L;
            long remaining = _detailBytes - (whole?.Value.Detail?.LogicalBytes ?? 0L);
            List<CachedHandle>? drop = null;
            for (LinkedListNode<CachedHandle>? old = _lru.Last; remaining + incoming > MaxDetailBytes && old is not null; old = old.Previous)
            {
                if (old != input && old != whole && old.Value.Detail is { } rows)
                {
                    (drop ??= new List<CachedHandle>()).Add(old.Value);
                    remaining -= rows.LogicalBytes;
                }
            }

            if (remaining + incoming > MaxDetailBytes && input != whole && input?.Value.Detail is { } refreshedRows)
            {
                (drop ??= new List<CachedHandle>()).Add(input.Value);
                remaining -= refreshedRows.LogicalBytes;
            }

            // One response owner arbitrates after envelope validation, inside the store lock and before the first mutation.
            if (cancellationToken.IsCancellationRequested)
            {
                return ResultHandlePublication.Cancelled;
            }

            bool timedOut = deadlineReached?.Invoke() ?? false;
            if (cancellationToken.IsCancellationRequested)
            {
                return ResultHandlePublication.Cancelled;
            }

            if (timedOut)
            {
                return ResultHandlePublication.TimedOut;
            }

            // The host's existing staged-result owner checks the execution budget and response envelope
            // here, at final acceptance, after any wait for this lock and before the first mutation.
            if (acceptResponse is not null && !acceptResponse())
            {
                return ResultHandlePublication.Refused;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return ResultHandlePublication.Cancelled;
            }

            if (input is not null && input != _lru.First)
            {
                _lru.Remove(input);
                _lru.AddFirst(input);
            }

            if (whole is not null)
            {
                _lru.Remove(whole);
                _byId.Remove(whole.Value.Entry.ResultId);
            }

            if (drop is not null)
            {
                foreach (CachedHandle evicted in drop)
                {
                    evicted.Detail = null;
                }
            }

            _lru.AddFirst(node);
            _byId.Add(node.Value.Entry.ResultId, node);
            _detailBytes = remaining + incoming;
            preparation.Published = true;
            return ResultHandlePublication.Published;
        }
    }

    /// <summary>Looks up a handle by id and refreshes its recency position when present.</summary>
    public bool TryGet(string resultId, out SymbolListHandleEntry? entry)
        => TryGet(resultId, refresh: true, out entry);

    private bool TryGet(string resultId, bool refresh, out SymbolListHandleEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(resultId))
        {
            entry = null;
            return false;
        }

        lock (_sync)
        {
            if (!_byId.TryGetValue(resultId, out LinkedListNode<CachedHandle>? node))
            {
                entry = null;
                return false;
            }

            if (refresh && node != _lru.First)
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
            }

            entry = node.Value.Entry;
            return true;
        }
    }

    /// <summary>A non-mutating, immutable view. A concurrent eviction cannot change any values in this view.</summary>
    internal ResultHandlePageSnapshot? ReadPageSnapshot(string resultId)
    {
        lock (_sync)
        {
            return _byId.TryGetValue(resultId, out var node)
                ? new ResultHandlePageSnapshot(node.Value.Entry, node.Value.Detail)
                : null;
        }
    }

    /// <summary>Returns the active handles ordered most-recently-used first without altering LRU recency.</summary>
    public IReadOnlyList<SymbolListHandleEntry> SnapshotMostRecentFirst()
        => SnapshotMostRecentFirst(static cached => cached.Entry);

    internal IReadOnlyList<ResultHandleListing> ListWithAvailability()
        => SnapshotMostRecentFirst(static cached => new ResultHandleListing(cached.Entry, cached.Detail is not null));

    private IReadOnlyList<T> SnapshotMostRecentFirst<T>(Func<CachedHandle, T> project)
    {
        lock (_sync)
        {
            if (_lru.Count == 0)
            {
                return Array.Empty<T>();
            }

            var snapshot = new T[_lru.Count];
            int index = 0;
            for (LinkedListNode<CachedHandle>? node = _lru.First; node is not null; node = node.Next)
            {
                snapshot[index++] = project(node.Value);
            }

            return snapshot;
        }
    }

    /// <summary>
    /// Resolves <paramref name="resultId"/> and verifies that its symbol count fits <paramref name="minCount"/>..<paramref name="maxCount"/>,
    /// throwing structured <see cref="ToolException"/> failures otherwise.
    /// </summary>
    public IReadOnlyList<string> ResolveSymbols(string? resultId, int minCount, int maxCount)
        => ResolveSymbolsSlice(resultId, minCount, maxCount, offset: 0, limit: null);

    private static string SliceLimitHint(string? limitKey, string advice)
        => limitKey is null ? advice : McpLimitsSnapshot.ConfigurationHint(limitKey, advice);

    /// <summary>
    /// Reads and validates optional <c>resultOffset</c> / <c>resultLimit</c> slice arguments for a consumer tool.
    /// Rejects slice arguments when <paramref name="resultId"/> is absent.
    /// </summary>
    public static (int Offset, int? Limit) ReadSliceArguments(JsonElement arguments, string? resultId, int minLimit, int maxLimit)
        => ReadSliceArguments(arguments, resultId, minLimit, maxLimit, limitKey: null);

    public static (int Offset, int? Limit) ReadSliceArguments(JsonElement arguments, string? resultId, int minLimit, int maxLimit, string? limitKey)
    {
        long? rawOffset = ToolArgs.Integer(arguments, ResultOffsetArgument);
        long? rawLimit = ToolArgs.Integer(arguments, ResultLimitArgument);

        if (resultId is null)
        {
            if (rawOffset is not null)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ResultOffsetArgument}' requires '{SymbolsFromResultIdArgument}'.",
                    ResultOffsetArgument);
            }

            if (rawLimit is not null)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ResultLimitArgument}' requires '{SymbolsFromResultIdArgument}'.",
                    ResultLimitArgument);
            }

            return (0, null);
        }

        int offset = 0;
        if (rawOffset is { } sentOffset)
        {
            if (sentOffset < 0 || sentOffset > int.MaxValue)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ResultOffsetArgument}' must be between 0 and {int.MaxValue}.",
                    ResultOffsetArgument);
            }

            offset = (int)sentOffset;
        }

        int? limit = null;
        if (rawLimit is { } sentLimit)
        {
            if (sentLimit < minLimit)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ResultLimitArgument}' must be at least {minLimit}.",
                    ResultLimitArgument);
            }

            if (sentLimit > maxLimit)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"'{ResultLimitArgument}' ({sentLimit}) exceeds the limit of {maxLimit}.",
                    ResultLimitArgument,
                    SliceLimitHint(limitKey, $"Use {maxLimit} or less."));
            }

            limit = (int)sentLimit;
        }

        return (offset, limit);
    }

    /// <summary>
    /// Resolves a slice of <paramref name="resultId"/> starting at <paramref name="offset"/> (up to <paramref name="limit"/> items when provided)
    /// and verifies that the resulting symbol count fits <paramref name="minCount"/>..<paramref name="maxCount"/> without silent truncation.
    /// </summary>
    public IReadOnlyList<string> ResolveSymbolsSlice(string? resultId, int minCount, int maxCount, int offset = 0, int? limit = null)
        => ResolveSymbolsSlice(resultId, minCount, maxCount, offset, limit, limitKey: null);

    public IReadOnlyList<string> ResolveSymbolsSlice(string? resultId, int minCount, int maxCount, int offset, int? limit, string? limitKey)
        => ResolveSymbolsSlice(resultId, minCount, maxCount, offset, limit, limitKey, refresh: true);

    internal IReadOnlyList<string> ResolveSymbolsSliceForSave(string? resultId, int minCount, int maxCount, int offset, int? limit, string? limitKey)
        => ResolveSymbolsSlice(resultId, minCount, maxCount, offset, limit, limitKey, refresh: false);

    private IReadOnlyList<string> ResolveSymbolsSlice(string? resultId, int minCount, int maxCount, int offset, int? limit, string? limitKey, bool refresh)
    {
        if (offset < 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{ResultOffsetArgument}' must be 0 or greater.",
                ResultOffsetArgument);
        }

        if (limit is { } requestedLimit)
        {
            if (requestedLimit < minCount)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ResultLimitArgument}' must be at least {minCount}.",
                    ResultLimitArgument);
            }

            if (requestedLimit > maxCount)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"'{ResultLimitArgument}' ({requestedLimit}) exceeds the limit of {maxCount}.",
                    ResultLimitArgument,
                    SliceLimitHint(limitKey, $"Use {maxCount} or less."));
            }
        }

        string normalized = resultId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(normalized) || !TryGet(normalized, refresh, out SymbolListHandleEntry? entry) || entry is null)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Result handle '{normalized}' was not found or has expired.",
                SymbolsFromResultIdArgument,
                "Run sa_run_screener or sa_filter_tickers with storeResult: true first.");
        }

        if (entry.Symbols.Count == 0)
        {
            if (offset > 0)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ResultOffsetArgument}' ({offset}) is at or beyond the 0 symbols in result handle '{normalized}'.",
                    ResultOffsetArgument,
                    "Use resultOffset 0 when the result handle is empty.");
            }

            if (minCount > 0)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Result handle '{normalized}' contains 0 symbols, fewer than the minimum required ({minCount}).",
                    SymbolsFromResultIdArgument);
            }

            return Array.Empty<string>();
        }

        if (offset >= entry.Symbols.Count)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{ResultOffsetArgument}' ({offset}) is at or beyond the {entry.Symbols.Count} symbols in result handle '{normalized}'.",
                ResultOffsetArgument,
                $"Use an offset from 0 to {entry.Symbols.Count - 1}.");
        }

        int remaining = entry.Symbols.Count - offset;
        if (limit is null)
        {
            if (remaining < minCount)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Result handle '{normalized}' contains {remaining} symbol(s) from offset {offset}, fewer than the minimum required ({minCount}).",
                    SymbolsFromResultIdArgument);
            }

            if (remaining > maxCount)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Result handle '{normalized}' contains {remaining} symbols from offset {offset}, exceeding the limit of {maxCount}.",
                    SymbolsFromResultIdArgument,
                    SliceLimitHint(limitKey, $"Pass {ResultOffsetArgument} (0-based) and {ResultLimitArgument} (at most {maxCount}) to process a slice."));
            }

            return offset == 0 ? entry.Symbols : entry.Symbols.Skip(offset).ToArray();
        }

        int take = Math.Min(limit.Value, remaining);
        if (take < minCount)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Result handle '{normalized}' yields {take} symbol(s) at offset {offset}, fewer than the minimum required ({minCount}).",
                SymbolsFromResultIdArgument);
        }

        return entry.Symbols.Skip(offset).Take(take).ToArray();
    }
}
