using System;
using System.Buffers;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services.Search.Knowledge;

namespace StockAnalyzer.Core.Services.Search;

/// <summary>
/// Pure read-only Layer-1 metadata projection provider backed by <see cref="IReadOnlyParquetConnectionPool"/>.
/// Never creates, modifies, or deletes files on disk and never accesses static write-side caches.
/// </summary>
public sealed class DuckDbMetadataSearchSnapshotProvider
    : IMetadataSearchSnapshotProvider, IMetadataSearchSnapshotInvalidator, IDisposable
{
    public const int ChunkSize = 256;
    public const int IsolationLeafThreshold = 16;
    public const long MinWorkingMemoryBudgetBytes = 64L * 1024L * 1024L;

    private const string MetadataFileSuffix = ".meta.parquet";
    private const string UserSeriesPrefix = "USR-";
    private const int EstimatedRecordOverheadBytes = 128;
    private const int EstimatedTagEntryOverheadBytes = 48;

    private static readonly int[] TransientLockBackoffMs = [20, 40, 80];
    private static readonly char[] LowerHexChars = "0123456789abcdef".ToCharArray();

    private static readonly string[] FullProjectionColumns =
    [
        "short_name",
        "long_name",
        "region",
        "sector",
        "industry",
        "currency",
        "tag",
        "metadata_last_updated",
        "long_business_summary",
        "reminder",
        "notes"
    ];

    private static readonly string[] LongTextOnlyColumns =
    [
        "long_business_summary",
        "reminder",
        "notes"
    ];

    private readonly IReadOnlyParquetConnectionPool _connectionPool;
    private readonly IPerformanceProfileService? _performanceProfileService;
    private readonly ILogger<DuckDbMetadataSearchSnapshotProvider> _logger;
    private readonly string _metadataDirectory;
    private readonly long? _testEvictionThresholdBytes;
    private readonly Func<CancellationToken, Task>? _onBuildStartedAsync;
    private readonly SearchMemoryBudgetCoordinator? _budgetCoordinator;

    private readonly SemaphoreSlim _buildGate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _stateLock = new();

    private long _invalidationEpoch;
    private long _cachedEpoch = -1;
    private long _inFlightBuildEpoch = -1;
    private MetadataSearchSnapshot? _cachedSnapshot;
    private Task<MetadataSearchSnapshot>? _inFlightBuild;
    private int _activeBuilds;
    private int _disposed;
    private int _resourcesDisposed;

    public DuckDbMetadataSearchSnapshotProvider(
        IReadOnlyParquetConnectionPool connectionPool,
        IOptions<MarketDataSettings> settings,
        IPerformanceProfileService? performanceProfileService = null,
        ILogger<DuckDbMetadataSearchSnapshotProvider>? logger = null,
        SearchMemoryBudgetCoordinator? budgetCoordinator = null)
    {
        _connectionPool = connectionPool ?? throw new ArgumentNullException(nameof(connectionPool));
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        _performanceProfileService = performanceProfileService;
        _logger = logger ?? NullLogger<DuckDbMetadataSearchSnapshotProvider>.Instance;
        _budgetCoordinator = budgetCoordinator;
        _metadataDirectory = PathDiscovery.ResolveDataPathWithoutCreating(
            settings.Value.MetadataPath,
            MarketDataSettings.DefaultMetadataDataPath);
    }

    internal DuckDbMetadataSearchSnapshotProvider(
        IReadOnlyParquetConnectionPool connectionPool,
        string metadataDirectory,
        IPerformanceProfileService? performanceProfileService = null,
        ILogger<DuckDbMetadataSearchSnapshotProvider>? logger = null,
        long? testEvictionThresholdBytes = null,
        Func<CancellationToken, Task>? onBuildStartedAsync = null,
        SearchMemoryBudgetCoordinator? budgetCoordinator = null)
    {
        _connectionPool = connectionPool ?? throw new ArgumentNullException(nameof(connectionPool));
        _metadataDirectory = metadataDirectory ?? throw new ArgumentNullException(nameof(metadataDirectory));
        _performanceProfileService = performanceProfileService;
        _logger = logger ?? NullLogger<DuckDbMetadataSearchSnapshotProvider>.Instance;
        _testEvictionThresholdBytes = testEvictionThresholdBytes;
        _onBuildStartedAsync = onBuildStartedAsync;
        _budgetCoordinator = budgetCoordinator;
    }

    internal string MetadataDirectory => _metadataDirectory;

    public void Invalidate()
    {
        Interlocked.Increment(ref _invalidationEpoch);
        lock (_stateLock)
        {
            _cachedSnapshot = null;
            _cachedEpoch = -1;
        }
    }

    public async Task<MetadataSearchSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            cancellationToken.ThrowIfCancellationRequested();

            if (!Directory.Exists(_metadataDirectory))
            {
                lock (_stateLock)
                {
                    _cachedSnapshot = null;
                    _cachedEpoch = -1;
                }

                return MetadataSearchSnapshot.Empty;
            }

            long observedEpoch = Volatile.Read(ref _invalidationEpoch);
            (List<DiscoveredMetadataFile> files, string currentFingerprint) = DiscoverMetadataFiles(_metadataDirectory);

            Task<MetadataSearchSnapshot>? taskToAwait = null;
            Task<MetadataSearchSnapshot>? staleTaskToDrain = null;
            TaskCompletionSource<MetadataSearchSnapshot>? startedTcs = null;
            CancellationToken buildCt = default;

            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed != 0, this);

                if (_cachedSnapshot is not null
                    && _cachedEpoch == observedEpoch
                    && string.Equals(_cachedSnapshot.Diagnostics.DirectoryFingerprintSha256, currentFingerprint, StringComparison.Ordinal))
                {
                    return _cachedSnapshot;
                }

                if (_inFlightBuild is not null)
                {
                    if (_inFlightBuildEpoch == observedEpoch)
                    {
                        taskToAwait = _inFlightBuild;
                    }
                    else
                    {
                        staleTaskToDrain = _inFlightBuild;
                    }
                }
                else
                {
                    Interlocked.Increment(ref _activeBuilds);
                    buildCt = _disposeCts.Token;
                    startedTcs = new TaskCompletionSource<MetadataSearchSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _inFlightBuild = startedTcs.Task;
                    _inFlightBuildEpoch = observedEpoch;
                    taskToAwait = startedTcs.Task;
                }
            }

            if (staleTaskToDrain is not null)
            {
                try
                {
                    await staleTaskToDrain.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Stale build failed or was canceled; loop to start a fresh build for observedEpoch.
                }

                continue;
            }

            if (startedTcs is not null)
            {
                TaskCompletionSource<MetadataSearchSnapshot> tcs = startedTcs;
                _ = Task.Run(
                    () => RunSingleFlightBuildAsync(observedEpoch, files, currentFingerprint, buildCt, tcs),
                    CancellationToken.None);
            }

            // Caller awaits with its own CancellationToken so canceling one caller never aborts the shared build.
            return await taskToAwait!.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task StreamLongTextChunksAsync(
        IReadOnlyCollection<string> canonicalSymbols,
        Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
        CancellationToken cancellationToken = default)
        => StreamLongTextChunksAsync(canonicalSymbols, onChunkAsync, onUnreadableSymbols: null, cancellationToken);

    public async Task StreamLongTextChunksAsync(
        IReadOnlyCollection<string> canonicalSymbols,
        Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
        Action<IReadOnlyCollection<string>>? onUnreadableSymbols,
        CancellationToken cancellationToken = default)
    {
        if (canonicalSymbols is null)
        {
            throw new ArgumentNullException(nameof(canonicalSymbols));
        }

        if (onChunkAsync is null)
        {
            throw new ArgumentNullException(nameof(onChunkAsync));
        }

        CancellationToken disposeToken;
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            Interlocked.Increment(ref _activeBuilds);
            disposeToken = _disposeCts.Token;
        }

        try
        {
            using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposeToken);
            CancellationToken effectiveCt = linkedCts.Token;
            effectiveCt.ThrowIfCancellationRequested();

            if (canonicalSymbols.Count == 0 || !Directory.Exists(_metadataDirectory))
            {
                return;
            }

            var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string symbol in canonicalSymbols)
            {
                if (!string.IsNullOrWhiteSpace(symbol))
                {
                    requested.Add(TickerSymbol.Canonicalize(symbol));
                }
            }

            if (requested.Count == 0)
            {
                return;
            }

            (List<DiscoveredMetadataFile> allFiles, string _) = DiscoverMetadataFiles(_metadataDirectory);
            if (allFiles.Count == 0)
            {
                return;
            }

            var targetFiles = new List<DiscoveredMetadataFile>(Math.Min(allFiles.Count, requested.Count));
            for (int i = 0; i < allFiles.Count; i++)
            {
                if (requested.Contains(allFiles[i].CanonicalSymbol))
                {
                    targetFiles.Add(allFiles[i]);
                }
            }

            if (targetFiles.Count == 0)
            {
                return;
            }

            // Stream directly in bounded 256-file chunks without acquiring _buildGate and without mutating cache.
            int maxDepth = ComputeMaxIsolationDepth(ChunkSize);
            HashSet<string>? allUnreadable = onUnreadableSymbols is null
                ? null
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int offset = 0; offset < targetFiles.Count; offset += ChunkSize)
            {
                effectiveCt.ThrowIfCancellationRequested();
                int count = Math.Min(ChunkSize, targetFiles.Count - offset);
                List<DiscoveredMetadataFile> chunk = targetFiles.GetRange(offset, count);

                var chunkResults = new ConcurrentDictionary<string, TickerLongTextProjection>(StringComparer.OrdinalIgnoreCase);
                var unreadable = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

                await ReadSliceWithIsolationAsync(
                    chunk,
                    depth: 0,
                    maxDepth,
                    chunkResults,
                    unreadable,
                    ExecuteLongTextProjectionQueryAsync,
                    "Isolated unreadable metadata Parquet during long-text stream for symbol {Symbol}.",
                    effectiveCt).ConfigureAwait(false);

                if (allUnreadable is not null && !unreadable.IsEmpty)
                {
                    foreach (string symbol in unreadable.Keys)
                    {
                        allUnreadable.Add(symbol);
                    }
                }

                if (chunkResults.Count > 0)
                {
                    await onChunkAsync(chunkResults, effectiveCt).ConfigureAwait(false);
                }
            }

            if (allUnreadable is { Count: > 0 })
            {
                string[] unreadableArray = new string[allUnreadable.Count];
                allUnreadable.CopyTo(unreadableArray);
                onUnreadableSymbols!(unreadableArray);
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref _activeBuilds) == 0 && Volatile.Read(ref _disposed) != 0)
            {
                DisposeNativeResources();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }

        lock (_stateLock)
        {
            _cachedSnapshot = null;
            _cachedEpoch = -1;
        }

        if (Volatile.Read(ref _activeBuilds) == 0)
        {
            DisposeNativeResources();
        }
    }

    /// <summary>Preflight the same projection as Layer 1 without materializing managed metadata records.</summary>
    internal async Task<long> EstimateMaintenanceBytesAsync(
        List<DiscoveredMetadataFile> files, long budget, CancellationToken cancellationToken)
    {
        long estimate = 0;
        foreach (DiscoveredMetadataFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AccumulateWithinBudget(ref estimate, file.Length, budget);
        }

        long projected = 0;
        var textColumns = new List<string>(FullProjectionColumns.Length - 1);
        foreach (string col in FullProjectionColumns)
        {
            if (col != "metadata_last_updated")
            {
                textColumns.Add(ParquetKnowledgeSnapshotProvider.TextBytesSql($"\"{col}\""));
            }
        }

        for (int offset = 0; offset < files.Count; offset += ChunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string list = BuildFileListSql(files.GetRange(offset, Math.Min(files.Count - offset, ChunkSize)));
            using IReadOnlyDbConnectionLease lease = await _connectionPool.AcquireLeaseAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                HashSet<string> existing = await DiscoverExistingColumnsAsync(lease.Connection, list, cancellationToken).ConfigureAwait(false);
                string select = BuildProjectionSql(list, FullProjectionColumns, existing);
                long batch = await EstimateParquetProjectionBytesAsync(lease.Connection, $"[{list}]", select,
                    textColumns, budget - projected, cancellationToken).ConfigureAwait(false);
                AccumulateWithinBudget(ref projected, batch, budget);
            }
            catch
            {
                lease.MarkFaulted();
                throw;
            }
        }

        return Math.Max(estimate, projected);
    }

    internal static async Task<long> EstimateParquetProjectionBytesAsync(
        DbConnection connection,
        string parquetArgument,
        string select,
        IReadOnlyList<string> textByteExpressions,
        long budget,
        CancellationToken cancellationToken)
    {
        using DbCommand size = connection.CreateCommand();
        size.CommandText = $"SELECT TRY_CAST(COALESCE(SUM(total_uncompressed_size), 0) AS BIGINT) FROM parquet_metadata({parquetArgument})";
        if (await size.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long storage || storage < 0 || storage > budget)
        {
            throw new KnowledgeSnapshotLimitException();
        }

        using DbCommand projection = connection.CreateCommand();
        projection.CommandText = $"SELECT COUNT(*), TRY_CAST(COALESCE(SUM({string.Join(" + ", textByteExpressions)}), 0) AS BIGINT) FROM ({select})";
        using DbDataReader reader = await projection.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || reader.IsDBNull(1))
        {
            throw new KnowledgeSnapshotLimitException();
        }

        long count = reader.GetInt64(0);
        long text = reader.GetInt64(1);
        // One working projection plus staging/readback. Text is costed as UTF-16
        // conservatively against its decoded UTF-8 bytes, independent of compression.
        const long copies = 2;
        const long stringBytes = sizeof(char);
        long working = budget / copies;
        if (count < 0 || count > working / EstimatedRecordOverheadBytes || text < 0
            || text > (working - count * EstimatedRecordOverheadBytes) / stringBytes)
        {
            throw new KnowledgeSnapshotLimitException();
        }

        return Math.Max(storage, copies * (count * EstimatedRecordOverheadBytes + text * stringBytes));
    }

    private static void AccumulateWithinBudget(ref long total, long next, long budget)
    {
        if (next < 0 || next > budget - total)
        {
            throw new KnowledgeSnapshotLimitException();
        }

        total += next;
    }

    internal static bool IsExcludedReparseOrLink(FileAttributes attributes, string? linkTarget) =>
        (attributes & FileAttributes.ReparsePoint) != 0 || linkTarget is not null;

    internal static string ComputeDirectoryFingerprintSha256(IReadOnlyList<DiscoveredMetadataFile> sortedFiles)
    {
        using IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(512);
        try
        {
            for (int i = 0; i < sortedFiles.Count; i++)
            {
                DiscoveredMetadataFile entry = sortedFiles[i];
                int requiredBytes = Encoding.UTF8.GetMaxByteCount(entry.FileName.Length) + 64;
                if (requiredBytes > buffer.Length)
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = ArrayPool<byte>.Shared.Rent(requiredBytes);
                }

                int pos = Encoding.UTF8.GetBytes(entry.FileName.AsSpan(), buffer.AsSpan());
                buffer[pos++] = 0;

                Utf8Formatter.TryFormat(entry.LastWriteTimeUtcTicks, buffer.AsSpan(pos), out int ticksWritten);
                pos += ticksWritten;
                buffer[pos++] = 0;

                Utf8Formatter.TryFormat(entry.Length, buffer.AsSpan(pos), out int lenWritten);
                pos += lenWritten;
                buffer[pos++] = (byte)'\n';

                sha.AppendData(buffer.AsSpan(0, pos));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        byte[] digest = sha.GetHashAndReset();
        return ToLowerHex(digest);
    }

    internal static bool ShouldEvictLongText(
        long lightBytes,
        long tagBytes,
        long longTextBytes,
        long workingMemoryBudgetBytes,
        long? testEvictionThresholdBytes = null)
    {
        long totalEstimated = ((lightBytes + tagBytes + longTextBytes) * 3L) / 2L;
        if (testEvictionThresholdBytes.HasValue)
        {
            return totalEstimated > testEvictionThresholdBytes.Value
                || longTextBytes > testEvictionThresholdBytes.Value;
        }

        long effectiveBudget = Math.Max(MinWorkingMemoryBudgetBytes, workingMemoryBudgetBytes);
        long maxTotalBytes = (effectiveBudget * 25L) / 100L;
        long maxLongTextBytes = (effectiveBudget * 20L) / 100L;
        return totalEstimated > maxTotalBytes || longTextBytes > maxLongTextBytes;
    }

    internal static int ResolveChunkConcurrency(int poolSize)
    {
        int effectivePool = Math.Max(1, poolSize);
        return effectivePool <= 2 ? 1 : Math.Min(2, effectivePool - 1);
    }

    private async Task RunSingleFlightBuildAsync(
        long startEpoch,
        List<DiscoveredMetadataFile> initialFiles,
        string initialFingerprint,
        CancellationToken buildCt,
        TaskCompletionSource<MetadataSearchSnapshot> tcs)
    {
        bool gateAcquired = false;
        MetadataSearchSnapshot? result = null;
        Exception? failure = null;
        bool canceled = false;

        try
        {
            await _buildGate.WaitAsync(buildCt).ConfigureAwait(false);
            gateAcquired = true;

            List<DiscoveredMetadataFile> files = initialFiles;
            string fingerprint = initialFingerprint;

            if (Volatile.Read(ref _invalidationEpoch) != startEpoch)
            {
                (files, fingerprint) = DiscoverMetadataFiles(_metadataDirectory);
            }

            lock (_stateLock)
            {
                if (_disposed != 0)
                {
                    throw new ObjectDisposedException(nameof(DuckDbMetadataSearchSnapshotProvider));
                }

                if (_cachedSnapshot is not null
                    && _cachedEpoch == startEpoch
                    && string.Equals(_cachedSnapshot.Diagnostics.DirectoryFingerprintSha256, fingerprint, StringComparison.Ordinal))
                {
                    result = _cachedSnapshot;
                }
            }

            if (result is null)
            {
                if (_onBuildStartedAsync is not null)
                {
                    await _onBuildStartedAsync(buildCt).ConfigureAwait(false);
                }

                MetadataSearchSnapshot rebuilt = await BuildSnapshotAsync(files, fingerprint, buildCt).ConfigureAwait(false);

                lock (_stateLock)
                {
                    // Prevent lost invalidation: only publish to cache if epoch did not advance during build.
                    if (_disposed == 0 && startEpoch == Volatile.Read(ref _invalidationEpoch))
                    {
                        MetadataSnapshotDiagnostics hitDiagnostics = rebuilt.Diagnostics with
                        {
                            IndexStatus = MetadataSnapshotIndexStatus.MemoryHit
                        };
                        _cachedSnapshot = new MetadataSearchSnapshot(
                            rebuilt.RecordsBySymbol,
                            rebuilt.RegisteredTags,
                            rebuilt.TagToSymbols,
                            rebuilt.SymbolToTags,
                            rebuilt.UnreadableSymbols,
                            hitDiagnostics);
                        _cachedEpoch = startEpoch;
                    }
                }

                result = rebuilt;
            }
        }
        catch (OperationCanceledException) when (buildCt.IsCancellationRequested)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            if (gateAcquired)
            {
                try
                {
                    _buildGate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Guarded by _activeBuilds refcount.
                }
            }

            lock (_stateLock)
            {
                if (ReferenceEquals(_inFlightBuild, tcs.Task))
                {
                    _inFlightBuild = null;
                    _inFlightBuildEpoch = -1;
                }
            }

            if (Interlocked.Decrement(ref _activeBuilds) == 0 && Volatile.Read(ref _disposed) != 0)
            {
                DisposeNativeResources();
            }

            if (canceled)
            {
                tcs.TrySetCanceled();
            }
            else if (failure is not null)
            {
                tcs.TrySetException(failure);
            }
            else
            {
                tcs.TrySetResult(result!);
            }
        }
    }

    private async Task<MetadataSearchSnapshot> BuildSnapshotAsync(
        List<DiscoveredMetadataFile> files,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        long startTimestamp = Stopwatch.GetTimestamp();

        if (files.Count == 0)
        {
            long emptyElapsedMs = Math.Max(0L, (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
            var emptyDiagnostics = new MetadataSnapshotDiagnostics(
                DirectoryFingerprintSha256: fingerprint,
                IndexedFileCount: 0,
                UnreadableMetadataCount: 0,
                MaxMetadataLastUpdatedUtc: null,
                BuiltAtUtc: DateTime.UtcNow,
                IndexStatus: MetadataSnapshotIndexStatus.MemoryRebuilt,
                LongTextMode: MetadataLongTextMode.Full,
                BuildElapsedMilliseconds: emptyElapsedMs);

            return new MetadataSearchSnapshot(
                ImmutableDictionary<string, TickerSearchRecord>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
                ImmutableArray<string>.Empty,
                ImmutableDictionary<string, ImmutableHashSet<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
                ImmutableDictionary<string, ImmutableArray<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
                ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase),
                emptyDiagnostics);
        }

        var records = new ConcurrentDictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase);
        var unreadable = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        var chunks = new List<List<DiscoveredMetadataFile>>((files.Count + ChunkSize - 1) / ChunkSize);
        for (int offset = 0; offset < files.Count; offset += ChunkSize)
        {
            int count = Math.Min(ChunkSize, files.Count - offset);
            chunks.Add(files.GetRange(offset, count));
        }

        int concurrency = ResolveChunkConcurrency(_connectionPool.PoolSize);
        int maxDepth = ComputeMaxIsolationDepth(ChunkSize);

        if (concurrency <= 1 || chunks.Count <= 1)
        {
            for (int i = 0; i < chunks.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ReadSliceWithIsolationAsync(
                    chunks[i],
                    depth: 0,
                    maxDepth,
                    records,
                    unreadable,
                    ExecuteFullProjectionQueryAsync,
                    "Isolated unreadable metadata Parquet for symbol {Symbol}.",
                    cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            using var chunkThrottle = new SemaphoreSlim(concurrency, concurrency);
            var tasks = new Task[chunks.Count];
            for (int i = 0; i < chunks.Count; i++)
            {
                List<DiscoveredMetadataFile> chunk = chunks[i];
                tasks[i] = RunThrottledFullChunkAsync(chunkThrottle, chunk, maxDepth, records, unreadable, cancellationToken);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        ImmutableHashSet<string>.Builder unreadableBuilder =
            ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string symbol in unreadable.Keys)
        {
            unreadableBuilder.Add(symbol);
        }

        ImmutableHashSet<string> unreadableSet = unreadableBuilder.ToImmutable();
        long workingBudgetBytes = _performanceProfileService?.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value
            ?? MinWorkingMemoryBudgetBytes;
        long elapsedMs = Math.Max(0L, (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);

        return FinalizeSnapshot(
            records,
            unreadableSet,
            fingerprint,
            workingBudgetBytes,
            _testEvictionThresholdBytes,
            MetadataSnapshotIndexStatus.MemoryRebuilt,
            elapsedMs,
            _budgetCoordinator);
    }

    internal static MetadataSearchSnapshot FinalizeSnapshot(
        IEnumerable<KeyValuePair<string, TickerSearchRecord>> records,
        ImmutableHashSet<string> unreadableSet,
        string fingerprint,
        long workingBudgetBytes,
        long? testEvictionThresholdBytes,
        MetadataSnapshotIndexStatus indexStatus,
        long elapsedMs,
        SearchMemoryBudgetCoordinator? budgetCoordinator = null)
    {
        // Build tag reverse index (excluding USR-* synthetic symbols) and compute memory footprint.
        BuildTagIndicesAndMemoryEstimates(
            records,
            out ImmutableArray<string> registeredTags,
            out ImmutableDictionary<string, ImmutableHashSet<string>> tagToSymbols,
            out ImmutableDictionary<string, ImmutableArray<string>> symbolToTags,
            out DateTime? maxLastUpdatedUtc,
            out long lightBytes,
            out long tagBytes,
            out long longTextBytes);

        bool evictLongText = ShouldEvictLongText(
            lightBytes,
            tagBytes,
            longTextBytes,
            workingBudgetBytes,
            testEvictionThresholdBytes);

        if (budgetCoordinator is not null)
        {
            long estimatedMetadataBytes = ((lightBytes + tagBytes + longTextBytes) * 3L) / 2L;
            SearchBudgetDecision decision = budgetCoordinator.ReportUsage(SearchStoreKind.Metadata, estimatedMetadataBytes);
            if (decision.EvictMetadataLongText)
            {
                evictLongText = true;
                long compactBytes = ((lightBytes + tagBytes) * 3L) / 2L;
                budgetCoordinator.ReportUsage(SearchStoreKind.Metadata, compactBytes);
            }
        }

        ImmutableDictionary<string, TickerSearchRecord>.Builder finalRecordsBuilder =
            ImmutableDictionary.CreateBuilder<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase);

        if (evictLongText)
        {
            foreach (KeyValuePair<string, TickerSearchRecord> entry in records)
            {
                finalRecordsBuilder[entry.Key] = entry.Value with
                {
                    LongBusinessSummary = null,
                    Reminder = null,
                    NotesCache = null
                };
            }
        }
        else
        {
            foreach (KeyValuePair<string, TickerSearchRecord> entry in records)
            {
                finalRecordsBuilder[entry.Key] = entry.Value;
            }
        }

        var diagnostics = new MetadataSnapshotDiagnostics(
            DirectoryFingerprintSha256: fingerprint,
            IndexedFileCount: finalRecordsBuilder.Count,
            UnreadableMetadataCount: unreadableSet.Count,
            MaxMetadataLastUpdatedUtc: maxLastUpdatedUtc,
            BuiltAtUtc: DateTime.UtcNow,
            IndexStatus: indexStatus,
            LongTextMode: evictLongText ? MetadataLongTextMode.CompactEvicted : MetadataLongTextMode.Full,
            BuildElapsedMilliseconds: elapsedMs);

        return new MetadataSearchSnapshot(
            finalRecordsBuilder.ToImmutable(),
            registeredTags,
            tagToSymbols,
            symbolToTags,
            unreadableSet,
            diagnostics);
    }

    private async Task RunThrottledFullChunkAsync(
        SemaphoreSlim throttle,
        List<DiscoveredMetadataFile> chunk,
        int maxDepth,
        ConcurrentDictionary<string, TickerSearchRecord> records,
        ConcurrentDictionary<string, byte> unreadable,
        CancellationToken cancellationToken)
    {
        await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReadSliceWithIsolationAsync(
                chunk,
                depth: 0,
                maxDepth,
                records,
                unreadable,
                ExecuteFullProjectionQueryAsync,
                "Isolated unreadable metadata Parquet for symbol {Symbol}.",
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            throttle.Release();
        }
    }

    private async Task ReadSliceWithIsolationAsync<TValue>(
        IReadOnlyList<DiscoveredMetadataFile> slice,
        int depth,
        int maxDepth,
        ConcurrentDictionary<string, TValue> destination,
        ConcurrentDictionary<string, byte> unreadable,
        Func<IReadOnlyList<DiscoveredMetadataFile>, ConcurrentDictionary<string, TValue>, CancellationToken, Task> queryExecutor,
        string isolationLogMessage,
        CancellationToken cancellationToken)
    {
        if (slice.Count == 0)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await ReadBatchWithRetryAsync(slice, destination, queryExecutor, cancellationToken).ConfigureAwait(false);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (slice.Count == 1)
            {
                DiscoveredMetadataFile bad = slice[0];
                unreadable[bad.CanonicalSymbol] = 0;
                _logger.LogWarning(ex, isolationLogMessage, bad.CanonicalSymbol);
                return;
            }
        }

        if (slice.Count <= IsolationLeafThreshold || depth >= maxDepth)
        {
            for (int i = 0; i < slice.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DiscoveredMetadataFile single = slice[i];
                try
                {
                    await ReadBatchWithRetryAsync([single], destination, queryExecutor, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    unreadable[single.CanonicalSymbol] = 0;
                    _logger.LogWarning(ex, isolationLogMessage, single.CanonicalSymbol);
                }
            }

            return;
        }

        int mid = slice.Count / 2;
        var left = new List<DiscoveredMetadataFile>(mid);
        for (int i = 0; i < mid; i++)
        {
            left.Add(slice[i]);
        }

        var right = new List<DiscoveredMetadataFile>(slice.Count - mid);
        for (int i = mid; i < slice.Count; i++)
        {
            right.Add(slice[i]);
        }

        await ReadSliceWithIsolationAsync(left, depth + 1, maxDepth, destination, unreadable, queryExecutor, isolationLogMessage, cancellationToken)
            .ConfigureAwait(false);
        await ReadSliceWithIsolationAsync(right, depth + 1, maxDepth, destination, unreadable, queryExecutor, isolationLogMessage, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task ReadBatchWithRetryAsync<TValue>(
        IReadOnlyList<DiscoveredMetadataFile> files,
        ConcurrentDictionary<string, TValue> destination,
        Func<IReadOnlyList<DiscoveredMetadataFile>, ConcurrentDictionary<string, TValue>, CancellationToken, Task> queryExecutor,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await queryExecutor(files, destination, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < TransientLockBackoffMs.Length && IsTransientLockForAny(ex, files))
            {
                await Task.Delay(TransientLockBackoffMs[attempt], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ExecuteFullProjectionQueryAsync(
        IReadOnlyList<DiscoveredMetadataFile> files,
        ConcurrentDictionary<string, TickerSearchRecord> destination,
        CancellationToken cancellationToken)
    {
        string fileListSql = BuildFileListSql(files);
        BuildPathLookup(files, out Dictionary<string, DiscoveredMetadataFile> byFullPath, out Dictionary<string, DiscoveredMetadataFile> byFileName);

        using IReadOnlyDbConnectionLease lease = await _connectionPool.AcquireLeaseAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            HashSet<string> existingColumns = await DiscoverExistingColumnsAsync(lease.Connection, fileListSql, cancellationToken)
                .ConfigureAwait(false);

            string selectSql = BuildProjectionSql(fileListSql, FullProjectionColumns, existingColumns);
            using DbCommand command = lease.Connection.CreateCommand();
            command.CommandText = selectSql;

            using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string? rawFilename = GetNullableString(reader, 0);
                if (!TryResolveFile(rawFilename, byFullPath, byFileName, out DiscoveredMetadataFile file))
                {
                    continue;
                }

                string? shortName = GetNullableNonWhitespaceString(reader, 1);
                string? longName = GetNullableNonWhitespaceString(reader, 2);
                string? region = GetNullableString(reader, 3);
                string? sector = GetNullableString(reader, 4);
                string? industry = GetNullableString(reader, 5);
                string? currency = GetNullableString(reader, 6);
                string? tag = GetNullableString(reader, 7);
                DateTime? lastUpdatedUtc = GetNullableUtcDateTime(reader, 8);
                string? longBusinessSummary = GetNullableString(reader, 9);
                string? reminder = GetNullableString(reader, 10);
                string? notesCache = GetNullableString(reader, 11);

                var record = new TickerSearchRecord(
                    CanonicalSymbol: file.CanonicalSymbol,
                    ShortName: shortName,
                    LongName: longName,
                    Region: region,
                    Sector: sector,
                    Industry: industry,
                    Currency: currency,
                    Tag: tag,
                    MetadataLastUpdatedUtc: lastUpdatedUtc,
                    HasBusinessSummary: !string.IsNullOrWhiteSpace(longBusinessSummary),
                    LongBusinessSummary: longBusinessSummary,
                    Reminder: reminder,
                    NotesCache: notesCache);

                destination[file.CanonicalSymbol] = record;
            }
        }
        catch
        {
            lease.MarkFaulted();
            throw;
        }
    }

    private async Task ExecuteLongTextProjectionQueryAsync(
        IReadOnlyList<DiscoveredMetadataFile> files,
        ConcurrentDictionary<string, TickerLongTextProjection> destination,
        CancellationToken cancellationToken)
    {
        string fileListSql = BuildFileListSql(files);
        BuildPathLookup(files, out Dictionary<string, DiscoveredMetadataFile> byFullPath, out Dictionary<string, DiscoveredMetadataFile> byFileName);

        using IReadOnlyDbConnectionLease lease = await _connectionPool.AcquireLeaseAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            HashSet<string> existingColumns = await DiscoverExistingColumnsAsync(lease.Connection, fileListSql, cancellationToken)
                .ConfigureAwait(false);

            string selectSql = BuildProjectionSql(fileListSql, LongTextOnlyColumns, existingColumns);
            using DbCommand command = lease.Connection.CreateCommand();
            command.CommandText = selectSql;

            using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string? rawFilename = GetNullableString(reader, 0);
                if (!TryResolveFile(rawFilename, byFullPath, byFileName, out DiscoveredMetadataFile file))
                {
                    continue;
                }

                string? longBusinessSummary = GetNullableString(reader, 1);
                string? reminder = GetNullableString(reader, 2);
                string? notesCache = GetNullableString(reader, 3);

                destination[file.CanonicalSymbol] = new TickerLongTextProjection(
                    LongBusinessSummary: longBusinessSummary,
                    Reminder: reminder,
                    NotesCache: notesCache);
            }
        }
        catch
        {
            lease.MarkFaulted();
            throw;
        }
    }

    private static async Task<HashSet<string>> DiscoverExistingColumnsAsync(
        DbConnection connection,
        string fileListSql,
        CancellationToken cancellationToken)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using DbCommand schemaCommand = connection.CreateCommand();
        schemaCommand.CommandText = $"SELECT * FROM read_parquet([{fileListSql}], filename=true, union_by_name=true) LIMIT 0";

        using DbDataReader reader = await schemaCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        for (int i = 0; i < reader.FieldCount; i++)
        {
            string name = reader.GetName(i);
            if (!string.IsNullOrEmpty(name))
            {
                columns.Add(name);
            }
        }

        return columns;
    }

    private static string BuildProjectionSql(
        string fileListSql,
        string[] targetColumns,
        HashSet<string> existingColumns)
    {
        var sb = new StringBuilder(512);
        sb.Append("SELECT CAST(\"filename\" AS VARCHAR) AS \"filename\"");
        for (int i = 0; i < targetColumns.Length; i++)
        {
            string col = targetColumns[i];
            bool isTimestamp = string.Equals(col, "metadata_last_updated", StringComparison.OrdinalIgnoreCase);
            sb.Append(", ");
            if (existingColumns.Contains(col))
            {
                sb.Append("TRY_CAST(\"");
                sb.Append(col);
                sb.Append(isTimestamp ? "\" AS TIMESTAMP) AS \"" : "\" AS VARCHAR) AS \"");
                sb.Append(col);
                sb.Append('"');
            }
            else
            {
                sb.Append(isTimestamp ? "CAST(NULL AS TIMESTAMP) AS \"" : "CAST(NULL AS VARCHAR) AS \"");
                sb.Append(col);
                sb.Append('"');
            }
        }

        sb.Append(" FROM read_parquet([");
        sb.Append(fileListSql);
        sb.Append("], filename=true, union_by_name=true)");
        return sb.ToString();
    }

    private static string BuildFileListSql(IReadOnlyList<DiscoveredMetadataFile> files)
    {
        var sb = new StringBuilder(files.Count * 64);
        for (int i = 0; i < files.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append('\'');
            sb.Append(ParquetMarketDataProvider.FormatDuckDbPath(files[i].FullPath));
            sb.Append('\'');
        }

        return sb.ToString();
    }

    private static void BuildPathLookup(
        IReadOnlyList<DiscoveredMetadataFile> files,
        out Dictionary<string, DiscoveredMetadataFile> byNormalizedPath,
        out Dictionary<string, DiscoveredMetadataFile> byFileName)
    {
        byNormalizedPath = new Dictionary<string, DiscoveredMetadataFile>(files.Count, StringComparer.OrdinalIgnoreCase);
        byFileName = new Dictionary<string, DiscoveredMetadataFile>(files.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Count; i++)
        {
            DiscoveredMetadataFile file = files[i];
            byNormalizedPath[NormalizePathKey(file.FullPath)] = file;
            byFileName[file.FileName] = file;
        }
    }

    private static bool TryResolveFile(
        string? rawFilename,
        Dictionary<string, DiscoveredMetadataFile> byNormalizedPath,
        Dictionary<string, DiscoveredMetadataFile> byFileName,
        out DiscoveredMetadataFile file)
    {
        if (string.IsNullOrWhiteSpace(rawFilename))
        {
            file = default;
            return false;
        }

        if (byNormalizedPath.TryGetValue(NormalizePathKey(rawFilename), out file))
        {
            return true;
        }

        string fileName = Path.GetFileName(rawFilename);
        if (!string.IsNullOrEmpty(fileName) && byFileName.TryGetValue(fileName, out file))
        {
            return true;
        }

        file = default;
        return false;
    }

    private static string NormalizePathKey(string path) => path.Replace('\\', '/');

    private static bool IsTransientLockForAny(Exception ex, IReadOnlyList<DiscoveredMetadataFile> files)
    {
        for (int i = 0; i < files.Count; i++)
        {
            if (ReadOnlyDuckDbConnectionPool.IsTransientParquetLock(ex, files[i].FullPath))
            {
                return true;
            }
        }

        return false;
    }

    internal static string? GetNullableString(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    internal static string? GetNullableNonWhitespaceString(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        string value = reader.GetString(ordinal);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    internal static DateTime? GetNullableUtcDateTime(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        object raw = reader.GetValue(ordinal);
        if (raw is DateTime dt)
        {
            return dt.Kind switch
            {
                DateTimeKind.Utc => dt,
                DateTimeKind.Local => dt.ToUniversalTime(),
                _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            };
        }

        if (raw is DateTimeOffset dto)
        {
            return dto.UtcDateTime;
        }

        if (raw is string text
            && DateTime.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime parsed))
        {
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        }

        return null;
    }

    internal static void BuildTagIndicesAndMemoryEstimates(
        IEnumerable<KeyValuePair<string, TickerSearchRecord>> records,
        out ImmutableArray<string> registeredTags,
        out ImmutableDictionary<string, ImmutableHashSet<string>> tagToSymbols,
        out ImmutableDictionary<string, ImmutableArray<string>> symbolToTags,
        out DateTime? maxLastUpdatedUtc,
        out long lightBytes,
        out long tagBytes,
        out long longTextBytes)
    {
        var registeredTagSet = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tagToSymbolBuilders = new Dictionary<string, ImmutableHashSet<string>.Builder>(StringComparer.OrdinalIgnoreCase);
        ImmutableDictionary<string, ImmutableArray<string>>.Builder symbolToTagsBuilder =
            ImmutableDictionary.CreateBuilder<string, ImmutableArray<string>>(StringComparer.OrdinalIgnoreCase);

        var perSymbolSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var perSymbolTags = new List<string>();

        DateTime? maxUpdated = null;
        long totalLight = 0;
        long totalTag = 0;
        long totalLong = 0;

        foreach (KeyValuePair<string, TickerSearchRecord> entry in records)
        {
            TickerSearchRecord rec = entry.Value;
            if (rec.MetadataLastUpdatedUtc is { } updated && (maxUpdated is null || updated > maxUpdated.Value))
            {
                maxUpdated = updated;
            }

            totalLight += EstimatedRecordOverheadBytes
                + EstimateStringBytes(rec.CanonicalSymbol)
                + EstimateStringBytes(rec.ShortName)
                + EstimateStringBytes(rec.LongName)
                + EstimateStringBytes(rec.Region)
                + EstimateStringBytes(rec.Sector)
                + EstimateStringBytes(rec.Industry)
                + EstimateStringBytes(rec.Currency)
                + EstimateStringBytes(rec.Tag);

            totalLong += EstimateStringBytes(rec.LongBusinessSummary)
                + EstimateStringBytes(rec.Reminder)
                + EstimateStringBytes(rec.NotesCache);

            if (rec.CanonicalSymbol.StartsWith(UserSeriesPrefix, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(rec.Tag))
            {
                continue;
            }

            perSymbolSeen.Clear();
            perSymbolTags.Clear();

            foreach (ReadOnlySpan<char> tagSpan in new TagTokenEnumerator(rec.Tag.AsSpan()))
            {
                string tagText = tagSpan.ToString();
                if (!perSymbolSeen.Add(tagText))
                {
                    continue;
                }

                if (!registeredTagSet.TryGetValue(tagText, out string? canonicalTag))
                {
                    canonicalTag = tagText;
                    registeredTagSet[canonicalTag] = canonicalTag;
                }

                perSymbolTags.Add(canonicalTag);

                if (!tagToSymbolBuilders.TryGetValue(canonicalTag, out ImmutableHashSet<string>.Builder? symSet))
                {
                    symSet = ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
                    tagToSymbolBuilders[canonicalTag] = symSet;
                }

                symSet.Add(rec.CanonicalSymbol);
            }

            if (perSymbolTags.Count > 0)
            {
                ImmutableArray<string>.Builder arrBuilder = ImmutableArray.CreateBuilder<string>(perSymbolTags.Count);
                for (int i = 0; i < perSymbolTags.Count; i++)
                {
                    arrBuilder.Add(perSymbolTags[i]);
                }

                symbolToTagsBuilder[rec.CanonicalSymbol] = arrBuilder.MoveToImmutable();
                totalTag += EstimatedTagEntryOverheadBytes + (perSymbolTags.Count * 16L);
            }
        }

        var sortedTagsList = new List<string>(registeredTagSet.Values);
        sortedTagsList.Sort(StringComparer.OrdinalIgnoreCase);
        ImmutableArray<string>.Builder registeredBuilder = ImmutableArray.CreateBuilder<string>(sortedTagsList.Count);
        for (int i = 0; i < sortedTagsList.Count; i++)
        {
            string tag = sortedTagsList[i];
            registeredBuilder.Add(tag);
            totalTag += EstimatedTagEntryOverheadBytes + EstimateStringBytes(tag);
        }

        ImmutableDictionary<string, ImmutableHashSet<string>>.Builder tagToSymbolsBuilder =
            ImmutableDictionary.CreateBuilder<string, ImmutableHashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, ImmutableHashSet<string>.Builder> pair in tagToSymbolBuilders)
        {
            ImmutableHashSet<string> set = pair.Value.ToImmutable();
            tagToSymbolsBuilder[pair.Key] = set;
            totalTag += EstimatedTagEntryOverheadBytes + (set.Count * 24L);
        }

        registeredTags = registeredBuilder.MoveToImmutable();
        tagToSymbols = tagToSymbolsBuilder.ToImmutable();
        symbolToTags = symbolToTagsBuilder.ToImmutable();
        maxLastUpdatedUtc = maxUpdated;
        lightBytes = totalLight;
        tagBytes = totalTag;
        longTextBytes = totalLong;
    }

    private static long EstimateStringBytes(string? value) =>
        string.IsNullOrEmpty(value) ? 0L : 26L + (value.Length * 2L);

    internal static (List<DiscoveredMetadataFile> Files, string FingerprintSha256) DiscoverMetadataFiles(string metadataDirectory)
    {
        var files = new List<DiscoveredMetadataFile>();
        if (string.IsNullOrWhiteSpace(metadataDirectory) || !Directory.Exists(metadataDirectory))
        {
            return (files, ComputeDirectoryFingerprintSha256(files));
        }

        var deduped = new Dictionary<string, (DiscoveredMetadataFile Entry, bool IsExactCanonical)>(StringComparer.OrdinalIgnoreCase);
        var dirInfo = new DirectoryInfo(metadataDirectory);

        IEnumerable<FileInfo> enumerated;
        try
        {
            enumerated = dirInfo.EnumerateFiles("*" + MetadataFileSuffix, SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException or IOException)
        {
            return (files, ComputeDirectoryFingerprintSha256(files));
        }

        foreach (FileInfo info in enumerated)
        {
            try
            {
                if (!info.Exists)
                {
                    continue;
                }

                if (IsExcludedReparseOrLink(info.Attributes, info.LinkTarget))
                {
                    continue;
                }

                string fileName = info.Name;
                if (!fileName.EndsWith(MetadataFileSuffix, StringComparison.OrdinalIgnoreCase)
                    || fileName.Length <= MetadataFileSuffix.Length)
                {
                    continue;
                }

                string stem = fileName.Substring(0, fileName.Length - MetadataFileSuffix.Length);
                if (!AttestedFileNames.IsPlain(stem))
                {
                    continue;
                }

                string canonical = TickerSymbol.Canonicalize(stem);
                if (string.IsNullOrWhiteSpace(canonical))
                {
                    continue;
                }

                bool isExactCanonical = string.Equals(stem, canonical, StringComparison.OrdinalIgnoreCase);
                var entry = new DiscoveredMetadataFile(
                    FullPath: info.FullName,
                    FileName: fileName,
                    CanonicalSymbol: canonical,
                    LastWriteTimeUtcTicks: info.LastWriteTimeUtc.Ticks,
                    Length: info.Length);

                if (deduped.TryGetValue(canonical, out (DiscoveredMetadataFile Entry, bool IsExactCanonical) existing))
                {
                    bool replace = (isExactCanonical && !existing.IsExactCanonical)
                        || (isExactCanonical == existing.IsExactCanonical
                            && string.CompareOrdinal(entry.FileName, existing.Entry.FileName) < 0);
                    if (replace)
                    {
                        deduped[canonical] = (entry, isExactCanonical);
                    }
                }
                else
                {
                    deduped[canonical] = (entry, isExactCanonical);
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException)
            {
                // Skip files removed or inaccessible during discovery.
            }
        }

        files.Capacity = deduped.Count;
        foreach ((DiscoveredMetadataFile Entry, bool IsExactCanonical) item in deduped.Values)
        {
            files.Add(item.Entry);
        }

        files.Sort(static (a, b) => string.CompareOrdinal(a.FileName, b.FileName));
        string fingerprint = ComputeDirectoryFingerprintSha256(files);
        return (files, fingerprint);
    }

    private static int ComputeMaxIsolationDepth(int count) =>
        (int)Math.Ceiling(Math.Log2(Math.Max(2, count))) + 1;

    private static string ToLowerHex(byte[] bytes)
    {
        var chars = new char[bytes.Length * 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            chars[i * 2] = LowerHexChars[b >> 4];
            chars[(i * 2) + 1] = LowerHexChars[b & 0x0F];
        }

        return new string(chars);
    }

    private void DisposeNativeResources()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
        {
            return;
        }

        _buildGate.Dispose();
        _disposeCts.Dispose();
    }

    internal readonly record struct DiscoveredMetadataFile(
        string FullPath,
        string FileName,
        string CanonicalSymbol,
        long LastWriteTimeUtcTicks,
        long Length);
}
