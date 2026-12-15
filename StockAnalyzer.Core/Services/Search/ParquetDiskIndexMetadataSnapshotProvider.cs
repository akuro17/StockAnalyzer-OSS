using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services.Search;

/// <summary>
/// Layer-2 persistent Parquet search-index wrapper around <see cref="DuckDbMetadataSearchSnapshotProvider"/>.
/// <para>
/// Role separation invariant: ONLY a writable GUI host (<c>allowWrite: true</c> and writable
/// <see cref="IDataStorageState"/>) may create or refresh <c>Data/Metadata/.cache/_search_index.parquet</c>.
/// Read-only MCP hosts (<c>allowWrite: false</c>) NEVER create directories or write/delete files under
/// <c>Data/</c> and fall back to Layer-1 whenever the disk index is missing, stale, or corrupt.
/// </para>
/// </summary>
public sealed class ParquetDiskIndexMetadataSnapshotProvider
    : IMetadataSearchSnapshotProvider, IMetadataSearchSnapshotInvalidator, IDisposable
{
    public const string CacheDirectoryName = ".cache";
    public const string IndexFileName = "_search_index.parquet";
    public const int CurrentSchemaVersion = 1;

    private const string RowKindHeader = "H";
    private const string RowKindRecord = "R";
    private const string RowKindUnreadable = "U";
    private static readonly int[] TransientLockBackoffMs = [20, 40, 80];

    private readonly DuckDbMetadataSearchSnapshotProvider _innerProvider;
    private readonly IReadOnlyParquetConnectionPool _connectionPool;
    private readonly IPerformanceProfileService? _performanceProfileService;
    private readonly IDataStorageState? _dataStorageState;
    private readonly ILogger<ParquetDiskIndexMetadataSnapshotProvider> _logger;
    private readonly string _metadataDirectory;
    private readonly string _cacheDirectory;
    private readonly string _indexFilePath;
    private readonly bool _allowWrite;
    private readonly long? _testEvictionThresholdBytes;
    private readonly bool _ownsInnerProvider;

    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _stateLock = new();

    private long _invalidationEpoch;
    private long _cachedEpoch = -1;
    private long _inFlightBuildEpoch = -1;
    private bool _invalidatedForceRebuild;
    private MetadataSearchSnapshot? _cachedSnapshot;
    private Task<MetadataSearchSnapshot>? _inFlightLoad;
    private int _activeLoads;
    private int _disposed;
    private int _resourcesDisposed;

    public ParquetDiskIndexMetadataSnapshotProvider(
        DuckDbMetadataSearchSnapshotProvider innerProvider,
        IReadOnlyParquetConnectionPool connectionPool,
        IOptions<MarketDataSettings> settings,
        IPerformanceProfileService? performanceProfileService = null,
        bool allowWrite = false,
        IDataStorageState? dataStorageState = null,
        ILogger<ParquetDiskIndexMetadataSnapshotProvider>? logger = null)
        : this(
            innerProvider,
            connectionPool,
            ResolveMetadataDirectory(settings),
            performanceProfileService,
            allowWrite,
            dataStorageState,
            logger,
            testEvictionThresholdBytes: null,
            ownsInnerProvider: false)
    {
    }

    internal ParquetDiskIndexMetadataSnapshotProvider(
        DuckDbMetadataSearchSnapshotProvider innerProvider,
        IReadOnlyParquetConnectionPool connectionPool,
        string metadataDirectory,
        IPerformanceProfileService? performanceProfileService = null,
        bool allowWrite = false,
        IDataStorageState? dataStorageState = null,
        ILogger<ParquetDiskIndexMetadataSnapshotProvider>? logger = null,
        long? testEvictionThresholdBytes = null,
        bool ownsInnerProvider = false)
    {
        _innerProvider = innerProvider ?? throw new ArgumentNullException(nameof(innerProvider));
        _connectionPool = connectionPool ?? throw new ArgumentNullException(nameof(connectionPool));
        _metadataDirectory = metadataDirectory ?? throw new ArgumentNullException(nameof(metadataDirectory));
        _performanceProfileService = performanceProfileService;
        _allowWrite = allowWrite;
        _dataStorageState = dataStorageState;
        _logger = logger ?? NullLogger<ParquetDiskIndexMetadataSnapshotProvider>.Instance;
        _testEvictionThresholdBytes = testEvictionThresholdBytes;
        _ownsInnerProvider = ownsInnerProvider;
        _cacheDirectory = Path.Combine(_metadataDirectory, CacheDirectoryName);
        _indexFilePath = Path.Combine(_cacheDirectory, IndexFileName);
    }

    internal bool CanWrite => _allowWrite && DataStorageGuard.IsWritable(_dataStorageState);

    internal string IndexFilePath => _indexFilePath;

    public void Invalidate()
    {
        Interlocked.Increment(ref _invalidationEpoch);
        lock (_stateLock)
        {
            _cachedSnapshot = null;
            _cachedEpoch = -1;
            if (CanWrite)
            {
                _invalidatedForceRebuild = true;
            }
        }

        _innerProvider.Invalidate();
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
            (_, string currentFingerprint) = DuckDbMetadataSearchSnapshotProvider.DiscoverMetadataFiles(_metadataDirectory);

            Task<MetadataSearchSnapshot>? taskToAwait = null;
            Task<MetadataSearchSnapshot>? staleTaskToDrain = null;
            TaskCompletionSource<MetadataSearchSnapshot>? startedTcs = null;
            CancellationToken loadCt = default;
            bool forceRebuild = false;

            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed != 0, this);

                if (_cachedSnapshot is not null
                    && _cachedEpoch == observedEpoch
                    && !_invalidatedForceRebuild
                    && string.Equals(_cachedSnapshot.Diagnostics.DirectoryFingerprintSha256, currentFingerprint, StringComparison.Ordinal))
                {
                    return _cachedSnapshot;
                }

                if (_inFlightLoad is not null)
                {
                    if (_inFlightBuildEpoch == observedEpoch)
                    {
                        taskToAwait = _inFlightLoad;
                    }
                    else
                    {
                        staleTaskToDrain = _inFlightLoad;
                    }
                }
                else
                {
                    forceRebuild = _invalidatedForceRebuild;
                    Interlocked.Increment(ref _activeLoads);
                    loadCt = _disposeCts.Token;
                    startedTcs = new TaskCompletionSource<MetadataSearchSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _inFlightLoad = startedTcs.Task;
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
                    // Stale load failed or was canceled; loop to start a fresh load for observedEpoch.
                }

                continue;
            }

            if (startedTcs is not null)
            {
                TaskCompletionSource<MetadataSearchSnapshot> tcs = startedTcs;
                _ = Task.Run(
                    () => RunSingleFlightLoadAsync(observedEpoch, currentFingerprint, forceRebuild, loadCt, tcs),
                    CancellationToken.None);
            }

            return await taskToAwait!.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task StreamLongTextChunksAsync(
        IReadOnlyCollection<string> canonicalSymbols,
        Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
        CancellationToken cancellationToken = default)
        => _innerProvider.StreamLongTextChunksAsync(canonicalSymbols, onChunkAsync, cancellationToken);

    public Task StreamLongTextChunksAsync(
        IReadOnlyCollection<string> canonicalSymbols,
        Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
        Action<IReadOnlyCollection<string>>? onUnreadableSymbols,
        CancellationToken cancellationToken = default)
        => _innerProvider.StreamLongTextChunksAsync(canonicalSymbols, onChunkAsync, onUnreadableSymbols, cancellationToken);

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

        if (_ownsInnerProvider)
        {
            _innerProvider.Dispose();
        }

        if (Volatile.Read(ref _activeLoads) == 0)
        {
            DisposeNativeResources();
        }
    }

    private static string ResolveMetadataDirectory(IOptions<MarketDataSettings> settings)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        return PathDiscovery.ResolveDataPathWithoutCreating(
            settings.Value.MetadataPath,
            MarketDataSettings.DefaultMetadataDataPath);
    }

    private async Task RunSingleFlightLoadAsync(
        long observedEpoch,
        string currentFingerprint,
        bool forceRebuild,
        CancellationToken loadCt,
        TaskCompletionSource<MetadataSearchSnapshot> tcs)
    {
        MetadataSearchSnapshot? result = null;
        Exception? failure = null;
        bool canceled = false;

        try
        {
            loadCt.ThrowIfCancellationRequested();
            result = await LoadOrBuildAsync(currentFingerprint, forceRebuild, loadCt).ConfigureAwait(false);

            MetadataSearchSnapshot memoryHitCopy = WithIndexStatus(result, MetadataSnapshotIndexStatus.MemoryHit);

            lock (_stateLock)
            {
                if (_disposed == 0 && Volatile.Read(ref _invalidationEpoch) == observedEpoch)
                {
                    _cachedSnapshot = memoryHitCopy;
                    _cachedEpoch = observedEpoch;
                    _invalidatedForceRebuild = false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_inFlightLoad, tcs.Task))
                {
                    _inFlightLoad = null;
                    _inFlightBuildEpoch = -1;
                }
            }

            if (Interlocked.Decrement(ref _activeLoads) == 0 && Volatile.Read(ref _disposed) != 0)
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

    private async Task<MetadataSearchSnapshot> LoadOrBuildAsync(
        string currentFingerprint,
        bool forceRebuild,
        CancellationToken cancellationToken)
    {
        MetadataSnapshotIndexStatus fallbackStatus = MetadataSnapshotIndexStatus.MemoryRebuilt;

        if (!forceRebuild)
        {
            DiskIndexReadResult diskResult = await TryReadDiskIndexWithRetryAsync(currentFingerprint, cancellationToken)
                .ConfigureAwait(false);

            if (diskResult.Status == DiskIndexReadStatus.Hit && diskResult.Snapshot is not null)
            {
                return diskResult.Snapshot;
            }

            fallbackStatus = diskResult.Status switch
            {
                DiskIndexReadStatus.Stale => MetadataSnapshotIndexStatus.DiskIndexStaleFallback,
                DiskIndexReadStatus.Corrupt => MetadataSnapshotIndexStatus.DiskIndexCorruptFallback,
                _ => MetadataSnapshotIndexStatus.MemoryRebuilt,
            };
        }

        if (forceRebuild)
        {
            _innerProvider.Invalidate();
        }

        MetadataSearchSnapshot built = await _innerProvider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);

        if (CanWrite)
        {
            await TryWriteDiskIndexAsync(built, cancellationToken).ConfigureAwait(false);
        }

        return WithIndexStatus(built, fallbackStatus);
    }

    private static MetadataSearchSnapshot WithIndexStatus(
        MetadataSearchSnapshot source,
        MetadataSnapshotIndexStatus indexStatus) =>
        source.Diagnostics.IndexStatus == indexStatus
            ? source
            : new MetadataSearchSnapshot(
                source.RecordsBySymbol,
                source.RegisteredTags,
                source.TagToSymbols,
                source.SymbolToTags,
                source.UnreadableSymbols,
                source.Diagnostics with { IndexStatus = indexStatus });

    private async Task<DiskIndexReadResult> TryReadDiskIndexWithRetryAsync(
        string expectedFingerprint,
        CancellationToken cancellationToken)
    {
        if (!TryValidateIndexPathForRead(out bool isCorruptOrLink))
        {
            return isCorruptOrLink
                ? new DiskIndexReadResult(DiskIndexReadStatus.Corrupt, null)
                : new DiskIndexReadResult(DiskIndexReadStatus.Missing, null);
        }

        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await ReadDiskIndexAsync(expectedFingerprint, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < TransientLockBackoffMs.Length
                && ReadOnlyDuckDbConnectionPool.IsTransientParquetLock(ex, _indexFilePath))
            {
                await Task.Delay(TransientLockBackoffMs[attempt], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Layer-2 search index could not be read; falling back to Layer-1.");
                return new DiskIndexReadResult(DiskIndexReadStatus.Corrupt, null);
            }
        }
    }

    private bool TryValidateIndexPathForRead(out bool isCorruptOrLink)
    {
        isCorruptOrLink = false;
        try
        {
            if (!Directory.Exists(_cacheDirectory))
            {
                return false;
            }

            var cacheDirInfo = new DirectoryInfo(_cacheDirectory);
            if (DuckDbMetadataSearchSnapshotProvider.IsExcludedReparseOrLink(cacheDirInfo.Attributes, cacheDirInfo.LinkTarget))
            {
                isCorruptOrLink = true;
                return false;
            }

            if (!File.Exists(_indexFilePath))
            {
                return false;
            }

            var fileInfo = new FileInfo(_indexFilePath);
            if (DuckDbMetadataSearchSnapshotProvider.IsExcludedReparseOrLink(fileInfo.Attributes, fileInfo.LinkTarget))
            {
                isCorruptOrLink = true;
                return false;
            }

            if (fileInfo.Length == 0)
            {
                isCorruptOrLink = true;
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            isCorruptOrLink = true;
            return false;
        }
    }

    private async Task<DiskIndexReadResult> ReadDiskIndexAsync(
        string expectedFingerprint,
        CancellationToken cancellationToken)
    {
        long startTimestamp = Stopwatch.GetTimestamp();
        string duckPath = ParquetMarketDataProvider.FormatDuckDbPath(_indexFilePath);

        using IReadOnlyDbConnectionLease lease = await _connectionPool.AcquireLeaseAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using DbCommand command = lease.Connection.CreateCommand();
            command.CommandText = $"""
                SELECT
                    CAST("row_kind" AS VARCHAR) AS "row_kind",
                    CAST("schema_version" AS INTEGER) AS "schema_version",
                    CAST("directory_fingerprint_sha256" AS VARCHAR) AS "directory_fingerprint_sha256",
                    CAST("unreadable_count" AS INTEGER) AS "unreadable_count",
                    CAST("canonical_symbol" AS VARCHAR) AS "canonical_symbol",
                    CAST("short_name" AS VARCHAR) AS "short_name",
                    CAST("long_name" AS VARCHAR) AS "long_name",
                    CAST("region" AS VARCHAR) AS "region",
                    CAST("sector" AS VARCHAR) AS "sector",
                    CAST("industry" AS VARCHAR) AS "industry",
                    CAST("currency" AS VARCHAR) AS "currency",
                    CAST("tag" AS VARCHAR) AS "tag",
                    CAST("metadata_last_updated_utc" AS TIMESTAMP) AS "metadata_last_updated_utc",
                    CAST("has_business_summary" AS BOOLEAN) AS "has_business_summary",
                    CAST("long_business_summary" AS VARCHAR) AS "long_business_summary",
                    CAST("reminder" AS VARCHAR) AS "reminder",
                    CAST("notes_cache" AS VARCHAR) AS "notes_cache"
                FROM read_parquet('{duckPath}')
                """;

            bool hasHeader = false;
            int headerSchemaVersion = 0;
            string? headerFingerprint = null;
            int headerUnreadableCount = -1;

            var rawRecords = new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase);
            ImmutableHashSet<string>.Builder unreadableBuilder =
                ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
            int unreadableRowCount = 0;

            using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string? rowKind = DuckDbMetadataSearchSnapshotProvider.GetNullableString(reader, 0);
                switch (rowKind)
                {
                    case RowKindHeader:
                    {
                        if (hasHeader || reader.IsDBNull(1) || reader.IsDBNull(3))
                        {
                            return new DiskIndexReadResult(DiskIndexReadStatus.Corrupt, null);
                        }

                        hasHeader = true;
                        headerSchemaVersion = reader.GetInt32(1);
                        headerFingerprint = DuckDbMetadataSearchSnapshotProvider.GetNullableString(reader, 2);
                        headerUnreadableCount = reader.GetInt32(3);

                        if (headerSchemaVersion != CurrentSchemaVersion
                            || string.IsNullOrEmpty(headerFingerprint)
                            || headerUnreadableCount < 0)
                        {
                            return new DiskIndexReadResult(DiskIndexReadStatus.Corrupt, null);
                        }

                        if (!string.Equals(headerFingerprint, expectedFingerprint, StringComparison.Ordinal))
                        {
                            return new DiskIndexReadResult(DiskIndexReadStatus.Stale, null);
                        }

                        break;
                    }

                    case RowKindRecord:
                    {
                        string? canonicalSymbol = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 4);
                        if (canonicalSymbol is null || rawRecords.ContainsKey(canonicalSymbol))
                        {
                            return new DiskIndexReadResult(DiskIndexReadStatus.Corrupt, null);
                        }

                        string? shortName = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 5);
                        string? longName = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 6);
                        string? region = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 7);
                        string? sector = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 8);
                        string? industry = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 9);
                        string? currency = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 10);
                        string? tag = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 11);
                        DateTime? metadataLastUpdatedUtc = DuckDbMetadataSearchSnapshotProvider.GetNullableUtcDateTime(reader, 12);
                        bool hasBusinessSummary = !reader.IsDBNull(13) && reader.GetBoolean(13);
                        string? longBusinessSummary = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 14);
                        string? reminder = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 15);
                        string? notesCache = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 16);

                        rawRecords[canonicalSymbol] = new TickerSearchRecord(
                            CanonicalSymbol: canonicalSymbol,
                            ShortName: shortName,
                            LongName: longName,
                            Region: region,
                            Sector: sector,
                            Industry: industry,
                            Currency: currency,
                            Tag: tag,
                            MetadataLastUpdatedUtc: metadataLastUpdatedUtc,
                            HasBusinessSummary: hasBusinessSummary || longBusinessSummary is not null,
                            LongBusinessSummary: longBusinessSummary,
                            Reminder: reminder,
                            NotesCache: notesCache);
                        break;
                    }

                    case RowKindUnreadable:
                    {
                        string? unreadableSymbol = DuckDbMetadataSearchSnapshotProvider.GetNullableNonWhitespaceString(reader, 4);
                        if (unreadableSymbol is null)
                        {
                            return new DiskIndexReadResult(DiskIndexReadStatus.Corrupt, null);
                        }

                        unreadableBuilder.Add(unreadableSymbol);
                        unreadableRowCount++;
                        break;
                    }

                    default:
                        return new DiskIndexReadResult(DiskIndexReadStatus.Corrupt, null);
                }
            }

            if (!hasHeader || headerUnreadableCount != unreadableRowCount)
            {
                return new DiskIndexReadResult(DiskIndexReadStatus.Corrupt, null);
            }

            ImmutableHashSet<string> unreadableSet = unreadableBuilder.ToImmutable();
            long workingBudgetBytes = _performanceProfileService?.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value
                ?? DuckDbMetadataSearchSnapshotProvider.MinWorkingMemoryBudgetBytes;
            long elapsedMs = Math.Max(0L, (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);

            MetadataSearchSnapshot snapshot = DuckDbMetadataSearchSnapshotProvider.FinalizeSnapshot(
                rawRecords,
                unreadableSet,
                expectedFingerprint,
                workingBudgetBytes,
                _testEvictionThresholdBytes,
                MetadataSnapshotIndexStatus.DiskIndexHit,
                elapsedMs);

            return new DiskIndexReadResult(DiskIndexReadStatus.Hit, snapshot);
        }
        catch
        {
            lease.MarkFaulted();
            throw;
        }
    }

    private async Task TryWriteDiskIndexAsync(MetadataSearchSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!CanWrite)
        {
            return;
        }

        string tempPath = $"{_indexFilePath}.{Guid.NewGuid():N}.tmp.parquet";
        try
        {
            if (!Directory.Exists(_cacheDirectory))
            {
                Directory.CreateDirectory(_cacheDirectory);
            }

            var cacheDirInfo = new DirectoryInfo(_cacheDirectory);
            if (DuckDbMetadataSearchSnapshotProvider.IsExcludedReparseOrLink(cacheDirInfo.Attributes, cacheDirInfo.LinkTarget))
            {
                _logger.LogWarning("Skipping Layer-2 index write because cache directory is a reparse point.");
                return;
            }

            if (File.Exists(_indexFilePath))
            {
                var existingInfo = new FileInfo(_indexFilePath);
                if (DuckDbMetadataSearchSnapshotProvider.IsExcludedReparseOrLink(existingInfo.Attributes, existingInfo.LinkTarget))
                {
                    _logger.LogWarning("Skipping Layer-2 index write because target index file is a reparse point.");
                    return;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            using (var connection = new DuckDBConnection("DataSource=:memory:"))
            {
                connection.Open();
                using (DuckDBCommand createCmd = connection.CreateCommand())
                {
                    createCmd.CommandText = """
                        CREATE TABLE search_index_stage (
                            row_kind VARCHAR NOT NULL,
                            schema_version INTEGER,
                            directory_fingerprint_sha256 VARCHAR,
                            unreadable_count INTEGER,
                            canonical_symbol VARCHAR,
                            short_name VARCHAR,
                            long_name VARCHAR,
                            region VARCHAR,
                            sector VARCHAR,
                            industry VARCHAR,
                            currency VARCHAR,
                            tag VARCHAR,
                            metadata_last_updated_utc TIMESTAMP,
                            has_business_summary BOOLEAN,
                            long_business_summary VARCHAR,
                            reminder VARCHAR,
                            notes_cache VARCHAR
                        )
                        """;
                    createCmd.ExecuteNonQuery();
                }

                // Append bounded batches after materializing each batch so DuckDBAppender never spans an await or managed fault.
                AppendStageRows(connection, new[] { CreateHeaderRow(snapshot) });

                const int writeBatchSize = DuckDbMetadataSearchSnapshotProvider.ChunkSize;

                if (snapshot.Diagnostics.LongTextMode == MetadataLongTextMode.CompactEvicted
                    && snapshot.RecordsBySymbol.Count > 0)
                {
                    var writtenSymbols = new HashSet<string>(snapshot.RecordsBySymbol.Count, StringComparer.OrdinalIgnoreCase);
                    var symbols = new List<string>(snapshot.RecordsBySymbol.Keys);
                    await _innerProvider.StreamLongTextChunksAsync(
                        symbols,
                        (chunk, ct) =>
                        {
                            ct.ThrowIfCancellationRequested();
                            if (chunk.Count == 0)
                            {
                                return Task.CompletedTask;
                            }

                            var chunkRows = new List<IndexStageRow>(chunk.Count);
                            foreach (KeyValuePair<string, TickerLongTextProjection> entry in chunk)
                            {
                                if (!snapshot.RecordsBySymbol.TryGetValue(entry.Key, out TickerSearchRecord? rec))
                                {
                                    continue;
                                }

                                if (writtenSymbols.Add(rec.CanonicalSymbol))
                                {
                                    chunkRows.Add(CreateRecordRow(
                                        rec,
                                        entry.Value.LongBusinessSummary,
                                        entry.Value.Reminder,
                                        entry.Value.NotesCache));
                                }
                            }

                            AppendStageRows(connection, chunkRows);
                            return Task.CompletedTask;
                        },
                        cancellationToken).ConfigureAwait(false);

                    if (writtenSymbols.Count < snapshot.RecordsBySymbol.Count)
                    {
                        var fallbackBatch = new List<IndexStageRow>(writeBatchSize);
                        foreach (KeyValuePair<string, TickerSearchRecord> entry in snapshot.RecordsBySymbol)
                        {
                            TickerSearchRecord rec = entry.Value;
                            if (!writtenSymbols.Add(rec.CanonicalSymbol))
                            {
                                continue;
                            }

                            fallbackBatch.Add(CreateRecordRow(rec, rec.LongBusinessSummary, rec.Reminder, rec.NotesCache));
                            if (fallbackBatch.Count >= writeBatchSize)
                            {
                                AppendStageRows(connection, fallbackBatch);
                                fallbackBatch.Clear();
                            }
                        }

                        AppendStageRows(connection, fallbackBatch);
                    }
                }
                else if (snapshot.RecordsBySymbol.Count > 0)
                {
                    var recordBatch = new List<IndexStageRow>(Math.Min(writeBatchSize, snapshot.RecordsBySymbol.Count));
                    foreach (KeyValuePair<string, TickerSearchRecord> entry in snapshot.RecordsBySymbol)
                    {
                        TickerSearchRecord rec = entry.Value;
                        recordBatch.Add(CreateRecordRow(rec, rec.LongBusinessSummary, rec.Reminder, rec.NotesCache));
                        if (recordBatch.Count >= writeBatchSize)
                        {
                            AppendStageRows(connection, recordBatch);
                            recordBatch.Clear();
                        }
                    }

                    AppendStageRows(connection, recordBatch);
                }

                if (snapshot.UnreadableSymbols.Count > 0)
                {
                    var unreadableBatch = new List<IndexStageRow>(Math.Min(writeBatchSize, snapshot.UnreadableSymbols.Count));
                    foreach (string unreadable in snapshot.UnreadableSymbols)
                    {
                        unreadableBatch.Add(CreateUnreadableRow(unreadable));
                        if (unreadableBatch.Count >= writeBatchSize)
                        {
                            AppendStageRows(connection, unreadableBatch);
                            unreadableBatch.Clear();
                        }
                    }

                    AppendStageRows(connection, unreadableBatch);
                }

                using (DuckDBCommand copyCmd = connection.CreateCommand())
                {
                    string duckTempPath = ParquetMarketDataProvider.FormatDuckDbPath(tempPath);
                    copyCmd.CommandText = $"COPY search_index_stage TO '{duckTempPath}' (FORMAT PARQUET, COMPRESSION ZSTD)";
                    copyCmd.ExecuteNonQuery();
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            TransientFileLockRetry.Run(
                () => AtomicJsonFile.Commit(tempPath, _indexFilePath, backupPath: null, File.Replace),
                new FileReplaceRetrySettings());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist Layer-2 metadata search index.");
        }
        finally
        {
            BestEffortFile.TryDelete(tempPath);
        }
    }

    private static void AppendStageRows(DuckDBConnection connection, IReadOnlyList<IndexStageRow> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        using DuckDBAppender appender = connection.CreateAppender("search_index_stage");
        for (int i = 0; i < rows.Count; i++)
        {
            IndexStageRow item = rows[i];
            DuckDBAppenderRow row = appender.CreateRow();
            row.AppendValue(item.RowKind);
            AppendNullable(row, item.SchemaVersion);
            AppendNullable(row, item.FingerprintSha256);
            AppendNullable(row, item.UnreadableCount);
            AppendNullable(row, item.CanonicalSymbol);
            AppendNullable(row, item.ShortName);
            AppendNullable(row, item.LongName);
            AppendNullable(row, item.Region);
            AppendNullable(row, item.Sector);
            AppendNullable(row, item.Industry);
            AppendNullable(row, item.Currency);
            AppendNullable(row, item.Tag);
            AppendNullable(row, item.MetadataLastUpdatedUtc);
            AppendNullable(row, item.HasBusinessSummary);
            AppendNullable(row, item.LongBusinessSummary);
            AppendNullable(row, item.Reminder);
            AppendNullable(row, item.NotesCache);
            row.EndRow();
        }
    }

    private static IndexStageRow CreateHeaderRow(MetadataSearchSnapshot snapshot) =>
        new(
            RowKind: RowKindHeader,
            SchemaVersion: CurrentSchemaVersion,
            FingerprintSha256: snapshot.Diagnostics.DirectoryFingerprintSha256,
            UnreadableCount: snapshot.UnreadableSymbols.Count,
            CanonicalSymbol: null,
            ShortName: null,
            LongName: null,
            Region: null,
            Sector: null,
            Industry: null,
            Currency: null,
            Tag: null,
            MetadataLastUpdatedUtc: null,
            HasBusinessSummary: null,
            LongBusinessSummary: null,
            Reminder: null,
            NotesCache: null);

    private static IndexStageRow CreateRecordRow(
        TickerSearchRecord rec,
        string? longBusinessSummary,
        string? reminder,
        string? notesCache) =>
        new(
            RowKind: RowKindRecord,
            SchemaVersion: null,
            FingerprintSha256: null,
            UnreadableCount: null,
            CanonicalSymbol: rec.CanonicalSymbol,
            ShortName: rec.ShortName,
            LongName: rec.LongName,
            Region: rec.Region,
            Sector: rec.Sector,
            Industry: rec.Industry,
            Currency: rec.Currency,
            Tag: rec.Tag,
            MetadataLastUpdatedUtc: rec.MetadataLastUpdatedUtc,
            HasBusinessSummary: rec.HasBusinessSummary,
            LongBusinessSummary: longBusinessSummary,
            Reminder: reminder,
            NotesCache: notesCache);

    private static IndexStageRow CreateUnreadableRow(string unreadable) =>
        new(
            RowKind: RowKindUnreadable,
            SchemaVersion: null,
            FingerprintSha256: null,
            UnreadableCount: null,
            CanonicalSymbol: unreadable,
            ShortName: null,
            LongName: null,
            Region: null,
            Sector: null,
            Industry: null,
            Currency: null,
            Tag: null,
            MetadataLastUpdatedUtc: null,
            HasBusinessSummary: null,
            LongBusinessSummary: null,
            Reminder: null,
            NotesCache: null);

    private static void AppendNullable(DuckDBAppenderRow row, string? value)
    {
        if (value is null) row.AppendNullValue();
        else row.AppendValue(value);
    }

    private static void AppendNullable(DuckDBAppenderRow row, int? value)
    {
        if (value.HasValue) row.AppendValue(value.Value);
        else row.AppendNullValue();
    }

    private static void AppendNullable(DuckDBAppenderRow row, bool? value)
    {
        if (value.HasValue) row.AppendValue(value.Value);
        else row.AppendNullValue();
    }

    private static void AppendNullable(DuckDBAppenderRow row, DateTime? value)
    {
        if (value.HasValue) row.AppendValue(value.Value);
        else row.AppendNullValue();
    }

    private void DisposeNativeResources()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
        {
            return;
        }

        _disposeCts.Dispose();
    }

    private enum DiskIndexReadStatus
    {
        Missing,
        Hit,
        Stale,
        Corrupt
    }

    private readonly record struct DiskIndexReadResult(
        DiskIndexReadStatus Status,
        MetadataSearchSnapshot? Snapshot);

    private readonly record struct IndexStageRow(
        string RowKind,
        int? SchemaVersion,
        string? FingerprintSha256,
        int? UnreadableCount,
        string? CanonicalSymbol,
        string? ShortName,
        string? LongName,
        string? Region,
        string? Sector,
        string? Industry,
        string? Currency,
        string? Tag,
        DateTime? MetadataLastUpdatedUtc,
        bool? HasBusinessSummary,
        string? LongBusinessSummary,
        string? Reminder,
        string? NotesCache);
}
