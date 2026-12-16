#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Search.Indexing;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class MetadataSearchIndexLayer2Tests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _metadataDir;
    private readonly ReadOnlyDuckDbConnectionPool _pool;

    public MetadataSearchIndexLayer2Tests()
    {
        _tempRoot = TestDataIsolationBootstrap.NewTempDirectory("TestMetadataSearchIndexLayer2");
        _metadataDir = Path.Combine(_tempRoot, "Data", "Metadata");
        Directory.CreateDirectory(_metadataDir);
        _pool = new ReadOnlyDuckDbConnectionPool(poolSize: 4);
    }

    public void Dispose()
    {
        _pool.Dispose();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup in temp directory.
        }
    }

    private ParquetDiskIndexMetadataSnapshotProvider CreateProvider(
        bool allowWrite,
        IDataStorageState? dataStorageState = null,
        long? testEvictionThresholdBytes = null,
        IReadOnlyParquetConnectionPool? layer1Pool = null)
    {
        var layer1 = new DuckDbMetadataSearchSnapshotProvider(
            layer1Pool ?? _pool,
            _metadataDir,
            performanceProfileService: null,
            logger: null,
            testEvictionThresholdBytes: testEvictionThresholdBytes);

        return new ParquetDiskIndexMetadataSnapshotProvider(
            layer1,
            _pool,
            _metadataDir,
            performanceProfileService: null,
            allowWrite: allowWrite,
            dataStorageState: dataStorageState,
            logger: null,
            testEvictionThresholdBytes: testEvictionThresholdBytes,
            ownsInnerProvider: true);
    }

    private static void WriteMetadataParquet(
        string filePath,
        string? shortName = "Test Corp",
        string? longName = "Test Corporation",
        string? region = "US",
        string? sector = "Technology",
        string? industry = "Semiconductors",
        string? currency = "USD",
        string? tag = "AI, Cloud",
        DateTime? lastUpdatedUtc = null,
        string? longBusinessSummary = "Designs AI accelerators and cloud platforms.",
        string? reminder = "Watch earnings",
        string? notes = "Latest cached note")
    {
        string? parent = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        string duckPath = filePath.Replace("\\", "/").Replace("'", "''");
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            COPY (
                SELECT
                    {SqlVarchar(shortName)} AS short_name,
                    {SqlVarchar(longName)} AS long_name,
                    {SqlVarchar(region)} AS region,
                    {SqlVarchar(sector)} AS sector,
                    {SqlVarchar(industry)} AS industry,
                    {SqlVarchar(currency)} AS currency,
                    {SqlVarchar(tag)} AS tag,
                    {SqlTimestamp(lastUpdatedUtc ?? new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc))} AS metadata_last_updated,
                    {SqlVarchar(longBusinessSummary)} AS long_business_summary,
                    {SqlVarchar(reminder)} AS reminder,
                    {SqlVarchar(notes)} AS notes
            ) TO '{duckPath}' (FORMAT PARQUET)";
        cmd.ExecuteNonQuery();
    }

    private static string SqlVarchar(string? value) =>
        value is null ? "CAST(NULL AS VARCHAR)" : $"'{value.Replace("'", "''")}'";

    private static string SqlTimestamp(DateTime utc) =>
        $"TIMESTAMP '{utc.ToUniversalTime():yyyy-MM-dd HH:mm:ss}'";

    [Fact]
    public async Task GuiWrite_CreatesDiskIndex_AndFreshReadOnlyMcpReadsDiskIndexHitWithoutWriting()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "7203-T.meta.parquet"), shortName: "Toyota", tag: "Auto, EV");
        WriteMetadataParquet(Path.Combine(_metadataDir, "NVDA.meta.parquet"), shortName: "NVIDIA", tag: "AI");

        // 1. Writable GUI builds and persists Layer-2 disk index.
        using (ParquetDiskIndexMetadataSnapshotProvider gui = CreateProvider(allowWrite: true))
        {
            MetadataSearchSnapshot first = await gui.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, first.Diagnostics.IndexStatus);
            Assert.Equal(2, first.RecordsBySymbol.Count);
            Assert.True(File.Exists(gui.IndexFilePath));

            MetadataSearchSnapshot second = await gui.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.MemoryHit, second.Diagnostics.IndexStatus);
        }

        string indexPath = Path.Combine(_metadataDir, ".cache", "_search_index.parquet");
        byte[] indexBytesBefore = File.ReadAllBytes(indexPath);
        DateTime writeTimeBefore = File.GetLastWriteTimeUtc(indexPath);

        // 2. Fresh read-only MCP provider hits disk index and never writes under Data/.
        using (ParquetDiskIndexMetadataSnapshotProvider mcp = CreateProvider(allowWrite: false))
        {
            MetadataSearchSnapshot hit = await mcp.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, hit.Diagnostics.IndexStatus);
            Assert.Equal(MetadataLongTextMode.Full, hit.Diagnostics.LongTextMode);
            Assert.Equal(2, hit.RecordsBySymbol.Count);
            Assert.Equal("Toyota", hit.RecordsBySymbol["7203-T"].ShortName);
            Assert.Equal("Designs AI accelerators and cloud platforms.", hit.RecordsBySymbol["NVDA"].LongBusinessSummary);
            Assert.Equal(new[] { "AI", "Auto", "EV" }, hit.RegisteredTags.ToArray());

            MetadataSearchSnapshot memHit = await mcp.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.MemoryHit, memHit.Diagnostics.IndexStatus);
        }

        Assert.Equal(indexBytesBefore, File.ReadAllBytes(indexPath));
        Assert.Equal(writeTimeBefore, File.GetLastWriteTimeUtc(indexPath));
        Assert.Single(Directory.GetFiles(Path.Combine(_metadataDir, ".cache")));
    }

    [Fact]
    public async Task ReadOnlyMcp_WhenIndexMissing_FallsBackToLayer1WithoutCreatingCacheDirectory()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "MSFT.meta.parquet"), shortName: "Microsoft");
        string cacheDir = Path.Combine(_metadataDir, ".cache");
        Assert.False(Directory.Exists(cacheDir));

        using ParquetDiskIndexMetadataSnapshotProvider mcp = CreateProvider(allowWrite: false);
        MetadataSearchSnapshot snapshot = await mcp.GetSnapshotAsync();

        Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, snapshot.Diagnostics.IndexStatus);
        Assert.Single(snapshot.RecordsBySymbol);
        Assert.False(Directory.Exists(cacheDir));
    }

    [Fact]
    public async Task MaintenanceWriter_RebuildsMetadataOnlyAndForceActuallyReplacesCurrentIndex()
    {
        string root = Path.GetDirectoryName(_metadataDir)!;
        string search = SearchStoreWriteLease.GetSearchRoot(root);
        Directory.CreateDirectory(search);
        string untouched = Path.Combine(search, ParquetKnowledgeSnapshotProvider.EntitiesFileName);
        await File.WriteAllTextAsync(untouched, "do not read or rewrite an unrelated store");
        WriteMetadataParquet(Path.Combine(_metadataDir, "AAPL.meta.parquet"), shortName: "Apple", longBusinessSummary: "Stable source");
        WriteMetadataParquet(Path.Combine(_metadataDir, "MSFT.meta.parquet"), shortName: "Microsoft", longBusinessSummary: "Second source");
        var service = new SearchIndexRebuildService();
        var first = await service.RebuildAsync(new(root));
        Assert.True(first.IsSuccess, first.ErrorMessage);
        Assert.True(first.Rebuilt);
        Assert.Equal(2, first.MetadataRecordCount);
        Assert.Equal(0, first.UpdatedMentionEntityCount);
        string index = Path.Combine(_metadataDir, ParquetDiskIndexMetadataSnapshotProvider.CacheDirectoryName, ParquetDiskIndexMetadataSnapshotProvider.IndexFileName);
        Assert.True(File.Exists(index));

        DateTime old = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(index, old);
        byte[] oldIndex = await File.ReadAllBytesAsync(index);
        var unchanged = await service.RebuildAsync(new(root));
        Assert.True(unchanged.IsSuccess, unchanged.ErrorMessage);
        Assert.False(unchanged.Rebuilt);
        Assert.Equal(old, File.GetLastWriteTimeUtc(index));
        Assert.Equal(oldIndex, await File.ReadAllBytesAsync(index));
        Assert.Equal(first.MetadataFingerprint, unchanged.MetadataFingerprint);

        var forced = await service.RebuildAsync(new(root, Force: true));
        Assert.True(forced.IsSuccess, forced.ErrorMessage);
        Assert.True(forced.Rebuilt);
        Assert.True(File.GetLastWriteTimeUtc(index) > old);
        Assert.Equal(first.MetadataFingerprint, forced.MetadataFingerprint);
        Assert.Equal("do not read or rewrite an unrelated store", await File.ReadAllTextAsync(untouched));
        using var readOnly = CreateProvider(allowWrite: false);
        var snapshot = await readOnly.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, snapshot.Diagnostics.IndexStatus);
        Assert.Equal("Stable source", snapshot.RecordsBySymbol["AAPL"].LongBusinessSummary);
        Assert.Equal("Second source", snapshot.RecordsBySymbol["MSFT"].LongBusinessSummary);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("wrong_value")]
    public async Task MaintenanceRejectsAnIndexWithAMatchingHeaderButDifferentRows(string mismatch)
    {
        string root = Path.GetDirectoryName(_metadataDir)!;
        WriteMetadataParquet(Path.Combine(_metadataDir, "AAPL.meta.parquet"), shortName: "Apple", longBusinessSummary: "Source text");
        WriteMetadataParquet(Path.Combine(_metadataDir, "MSFT.meta.parquet"), shortName: "Microsoft");
        var service = new SearchIndexRebuildService();
        var first = await service.RebuildAsync(new(root));
        Assert.True(first.IsSuccess, first.ErrorMessage);

        string index = Path.Combine(_metadataDir, ParquetDiskIndexMetadataSnapshotProvider.CacheDirectoryName, ParquetDiskIndexMetadataSnapshotProvider.IndexFileName);
        string replacement = Path.Combine(_tempRoot, "nonmatching-index.parquet");
        using (var connection = new DuckDBConnection("DataSource=:memory:"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"CREATE TABLE damaged AS SELECT * FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(index)}')";
            command.ExecuteNonQuery();
            command.CommandText = mismatch switch
            {
                "missing" => "DELETE FROM damaged WHERE canonical_symbol='MSFT'",
                "extra" => "INSERT INTO damaged SELECT * REPLACE ('EXTRA' AS canonical_symbol) FROM damaged WHERE canonical_symbol='MSFT'",
                "wrong_value" => "UPDATE damaged SET long_business_summary='Wrong text' WHERE canonical_symbol='AAPL'",
                _ => throw new InvalidOperationException(mismatch),
            };
            command.ExecuteNonQuery();
            command.CommandText = $"COPY damaged TO '{ParquetMarketDataProvider.FormatDuckDbPath(replacement)}' (FORMAT PARQUET)";
            command.ExecuteNonQuery();
        }

        File.Replace(replacement, index, null);
        var repaired = await service.RebuildAsync(new(root));
        Assert.True(repaired.IsSuccess, repaired.ErrorMessage);
        Assert.True(repaired.Rebuilt, "A matching header is not proof that the persisted rows match admitted metadata.");
        Assert.Equal(first.MetadataFingerprint, repaired.MetadataFingerprint);
        using var reader = CreateProvider(allowWrite: false);
        var snapshot = await reader.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, snapshot.Diagnostics.IndexStatus);
        Assert.Equal(new[] { "AAPL", "MSFT" }, snapshot.RecordsBySymbol.Keys.OrderBy(s => s, StringComparer.Ordinal));
        Assert.Equal("Source text", snapshot.RecordsBySymbol["AAPL"].LongBusinessSummary);
    }

    [Fact]
    public async Task MaintenanceStrictReadbackPreservesFullTextFromAnAdmittedCompactSnapshot()
    {
        string root = Path.GetDirectoryName(_metadataDir)!;
        WriteMetadataParquet(Path.Combine(_metadataDir, "AAPL.meta.parquet"),
            longBusinessSummary: "Full summary", reminder: " ", notes: "Full cached note");
        using var provider = CreateProvider(allowWrite: true, testEvictionThresholdBytes: 1L);
        var budget = new SearchMemoryBudgetCoordinator();

        var built = await provider.RebuildPersistentIndexAsync(SearchStoreWriteLease.GetSearchRoot(root), false, budget, CancellationToken.None);
        Assert.True(built.Rebuilt);
        Assert.Equal(MetadataLongTextMode.CompactEvicted, built.Diagnostics.LongTextMode);

        byte[] original = await File.ReadAllBytesAsync(provider.IndexFilePath);
        var unchanged = await provider.RebuildPersistentIndexAsync(SearchStoreWriteLease.GetSearchRoot(root), false, budget, CancellationToken.None);
        Assert.False(unchanged.Rebuilt);
        Assert.Equal(original, await File.ReadAllBytesAsync(provider.IndexFilePath));

        using var ordinaryReader = CreateProvider(allowWrite: false);
        var snapshot = await ordinaryReader.GetSnapshotAsync();
        TickerSearchRecord row = snapshot.RecordsBySymbol["AAPL"];
        Assert.Equal("Full summary", row.LongBusinessSummary);
        Assert.Equal("Full cached note", row.NotesCache);
        Assert.Null(row.Reminder); // The public reader still normalizes whitespace-only text.
    }

    [Fact]
    public async Task MaintenanceDoesNotOverwriteAnIndexItCannotAdmitForComparison()
    {
        string root = Path.GetDirectoryName(_metadataDir)!;
        WriteMetadataParquet(Path.Combine(_metadataDir, "AAPL.meta.parquet"), longBusinessSummary: new string('x', 192 * 1024));
        var service = new SearchIndexRebuildService(new SearchMemoryBudgetCoordinator(3L * 1024 * 1024));
        var built = await service.RebuildAsync(new(root, Force: true));
        Assert.True(built.IsSuccess, built.ErrorMessage); // The source plus staged verification fits.
        string index = Path.Combine(_metadataDir, ParquetDiskIndexMetadataSnapshotProvider.CacheDirectoryName, ParquetDiskIndexMetadataSnapshotProvider.IndexFileName);
        byte[] original = await File.ReadAllBytesAsync(index);

        var declined = await service.RebuildAsync(new(root));
        Assert.False(declined.IsSuccess);
        Assert.Contains("LIMIT_EXCEEDED", declined.ErrorMessage!);
        Assert.Equal(original, await File.ReadAllBytesAsync(index));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(index)!, "*.tmp.parquet"));
    }

    [Fact]
    public async Task MaintenanceDoesNotCallAnUnreadableExistingIndexVerifiedOrReplaceItWithoutForce()
    {
        string root = Path.GetDirectoryName(_metadataDir)!;
        WriteMetadataParquet(Path.Combine(_metadataDir, "AAPL.meta.parquet"), shortName: "Apple");
        var service = new SearchIndexRebuildService();
        Assert.True((await service.RebuildAsync(new(root))).IsSuccess);
        string index = Path.Combine(_metadataDir, ParquetDiskIndexMetadataSnapshotProvider.CacheDirectoryName, ParquetDiskIndexMetadataSnapshotProvider.IndexFileName);
        await File.WriteAllTextAsync(index, "not a readable parquet index");
        byte[] unverified = await File.ReadAllBytesAsync(index);

        var declined = await service.RebuildAsync(new(root));
        Assert.False(declined.IsSuccess);
        Assert.False(declined.Rebuilt);
        Assert.Equal(unverified, await File.ReadAllBytesAsync(index));
        var forced = await service.RebuildAsync(new(root, Force: true));
        Assert.True(forced.IsSuccess, forced.ErrorMessage);
        Assert.True(forced.Rebuilt);
        using var reader = CreateProvider(allowWrite: false);
        Assert.Equal("Apple", (await reader.GetSnapshotAsync()).RecordsBySymbol["AAPL"].ShortName);
    }

    [Fact]
    public async Task MaintenanceForceCannotBypassLeaseOrDecodedBudgetAndFailedRefreshPreservesIndex()
    {
        string root = Path.GetDirectoryName(_metadataDir)!;
        string search = SearchStoreWriteLease.GetSearchRoot(root);
        string firstSource = Path.Combine(_metadataDir, "AAPL.meta.parquet");
        WriteMetadataParquet(firstSource, shortName: "Apple");
        var service = new SearchIndexRebuildService();
        var first = await service.RebuildAsync(new(root));
        Assert.True(first.IsSuccess, first.ErrorMessage);
        string index = Path.Combine(_metadataDir, ParquetDiskIndexMetadataSnapshotProvider.CacheDirectoryName, ParquetDiskIndexMetadataSnapshotProvider.IndexFileName);
        byte[] before = await File.ReadAllBytesAsync(index);
        string large = Path.Combine(_metadataDir, "BIG.meta.parquet");
        WriteMetadataParquet(large, longBusinessSummary: new string('x', 512 * 1024));

        using (var lease = SearchStoreWriteLease.TryAcquire(search, CancellationToken.None))
        {
            Assert.NotNull(lease);
            var busy = await service.RebuildAsync(new(root, Force: true));
            Assert.False(busy.IsSuccess);
            Assert.Contains("SEARCH_STORE_BUSY", busy.ErrorMessage!);
            using var gui = CreateProvider(allowWrite: true);
            var guiFallback = await gui.GetSnapshotAsync();
            Assert.Equal(2, guiFallback.RecordsBySymbol.Count);
            Assert.Equal(before, await File.ReadAllBytesAsync(index)); // GUI must use the same lock.
        }

        long physical = new FileInfo(firstSource).Length + new FileInfo(large).Length;
        var budget = new SearchMemoryBudgetCoordinator(physical * 10);
        Assert.True(budget.Budget.EffectiveTotalBudgetBytes > physical);
        var limited = await new SearchIndexRebuildService(budget).RebuildAsync(new(root, Force: true));
        Assert.False(limited.IsSuccess);
        Assert.Contains("LIMIT_EXCEEDED", limited.ErrorMessage!);
        Assert.Equal(before, await File.ReadAllBytesAsync(index));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RebuildAsync(new(root, Force: true), cts.Token));
        await File.WriteAllTextAsync(large, "invalid parquet");
        var corrupt = await service.RebuildAsync(new(root, Force: true));
        Assert.False(corrupt.IsSuccess);
        Assert.Equal(before, await File.ReadAllBytesAsync(index));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(index)!, "*.tmp.parquet"));
    }

    [Fact]
    public async Task GuiWrite_StaleInFlightSnapshotCannotOverwriteNewerMaintenanceIndex()
    {
        string root = Path.GetDirectoryName(_metadataDir)!;
        WriteMetadataParquet(Path.Combine(_metadataDir, "AAPL.meta.parquet"), shortName: "Apple");
        using var pause = new PauseAfterFirstReadPool(_pool);
        using var gui = CreateProvider(allowWrite: true, layer1Pool: pause);
        Task<MetadataSearchSnapshot> guiRead = Task.Run(() => gui.GetSnapshotAsync());
        byte[] newerIndex;
        string newerFingerprint;
        try
        {
            // GUI has consumed the real F0 rows, but hasn't taken its writer lease.
            // The CLI's actual Core service can now publish F1 before GUI resumes.
            await pause.ReadCompleted.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(guiRead.IsCompleted);
            Assert.False(File.Exists(gui.IndexFilePath));
            WriteMetadataParquet(Path.Combine(_metadataDir, "MSFT.meta.parquet"), shortName: "Microsoft");
            var first = await new SearchIndexRebuildService().RebuildAsync(new(root, Force: true));
            Assert.True(first.IsSuccess, first.ErrorMessage);
            Assert.True(first.Rebuilt);
            Assert.NotNull(first.MetadataFingerprint);
            newerFingerprint = first.MetadataFingerprint!;
            newerIndex = await File.ReadAllBytesAsync(gui.IndexFilePath);
        }
        finally
        {
            pause.Resume();
        }

        var guiResult = await guiRead.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("Apple", Assert.Single(guiResult.RecordsBySymbol).Value.ShortName);
        Assert.NotEqual(newerFingerprint, guiResult.Diagnostics.DirectoryFingerprintSha256);
        Assert.Equal(newerIndex, await File.ReadAllBytesAsync(gui.IndexFilePath));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(gui.IndexFilePath)!, "*.tmp.parquet"));

        using var mcp = CreateProvider(allowWrite: false);
        var fresh = await mcp.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, fresh.Diagnostics.IndexStatus);
        Assert.Equal(newerFingerprint, fresh.Diagnostics.DirectoryFingerprintSha256);
        Assert.Equal("Microsoft", fresh.RecordsBySymbol["MSFT"].ShortName);
    }

    // Exercise GetSnapshotAsync and the real Parquet providers; only coordinate the instant
    // after the first read, with no sleeps and no additional production test hooks.
    private sealed class PauseAfterFirstReadPool(IReadOnlyParquetConnectionPool inner) : IReadOnlyParquetConnectionPool
    {
        private readonly TaskCompletionSource _readCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _firstLeaseTaken;

        internal Task ReadCompleted => _readCompleted.Task;
        internal void Resume() => _resume.TrySetResult();
        public int PoolSize => inner.PoolSize;

        public async ValueTask<IReadOnlyDbConnectionLease> AcquireLeaseAsync(CancellationToken cancellationToken = default)
        {
            var lease = await inner.AcquireLeaseAsync(cancellationToken);
            return Interlocked.Exchange(ref _firstLeaseTaken, 1) == 0 ? new FirstReadLease(lease, this) : lease;
        }

        public void Dispose() => Resume();

        private sealed class FirstReadLease(IReadOnlyDbConnectionLease lease, PauseAfterFirstReadPool owner) : IReadOnlyDbConnectionLease
        {
            public System.Data.Common.DbConnection Connection => lease.Connection;
            public void MarkFaulted() => lease.MarkFaulted();

            public void Dispose()
            {
                lease.Dispose();
                owner._readCompleted.TrySetResult();
                owner._resume.Task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            }
        }
    }

    [Fact]
    public async Task StaleIndex_McpFallsBackWithoutModifyingDisk_GuiRefreshesIndex()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "AAPL.meta.parquet"), shortName: "Apple");

        using (ParquetDiskIndexMetadataSnapshotProvider gui = CreateProvider(allowWrite: true))
        {
            await gui.GetSnapshotAsync();
        }

        string indexPath = Path.Combine(_metadataDir, ".cache", "_search_index.parquet");
        byte[] staleBytes = File.ReadAllBytes(indexPath);

        // Mutate metadata directory so disk index fingerprint becomes stale.
        WriteMetadataParquet(Path.Combine(_metadataDir, "MSFT.meta.parquet"), shortName: "Microsoft");

        // Read-only MCP returns DiskIndexStaleFallback with up-to-date Layer-1 records and leaves index untouched.
        using (ParquetDiskIndexMetadataSnapshotProvider mcp = CreateProvider(allowWrite: false))
        {
            MetadataSearchSnapshot staleSnap = await mcp.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexStaleFallback, staleSnap.Diagnostics.IndexStatus);
            Assert.Equal(2, staleSnap.RecordsBySymbol.Count);
            Assert.True(staleSnap.RecordsBySymbol.ContainsKey("MSFT"));
            Assert.Equal(staleBytes, File.ReadAllBytes(indexPath));
        }

        // Writable GUI also reports DiskIndexStaleFallback and refreshes _search_index.parquet.
        using (ParquetDiskIndexMetadataSnapshotProvider gui = CreateProvider(allowWrite: true))
        {
            MetadataSearchSnapshot refreshed = await gui.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexStaleFallback, refreshed.Diagnostics.IndexStatus);
            Assert.Equal(2, refreshed.RecordsBySymbol.Count);
        }

        // Next fresh MCP gets DiskIndexHit with the updated 2 symbols.
        using (ParquetDiskIndexMetadataSnapshotProvider mcpAfter = CreateProvider(allowWrite: false))
        {
            MetadataSearchSnapshot hit = await mcpAfter.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, hit.Diagnostics.IndexStatus);
            Assert.Equal(2, hit.RecordsBySymbol.Count);
        }
    }

    [Fact]
    public async Task CorruptIndex_McpFallsBackWithoutModifyingDisk_GuiRepairsIndex()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "NVDA.meta.parquet"), shortName: "NVIDIA");
        string cacheDir = Path.Combine(_metadataDir, ".cache");
        Directory.CreateDirectory(cacheDir);
        string indexPath = Path.Combine(cacheDir, "_search_index.parquet");
        byte[] corruptPayload = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02 };
        File.WriteAllBytes(indexPath, corruptPayload);

        // Read-only MCP falls back to Layer-1 and never overwrites or deletes the corrupt file.
        using (ParquetDiskIndexMetadataSnapshotProvider mcp = CreateProvider(allowWrite: false))
        {
            MetadataSearchSnapshot corruptFallback = await mcp.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexCorruptFallback, corruptFallback.Diagnostics.IndexStatus);
            Assert.Single(corruptFallback.RecordsBySymbol);
            Assert.Equal(corruptPayload, File.ReadAllBytes(indexPath));
        }

        // Writable GUI falls back and repairs the corrupt index.
        using (ParquetDiskIndexMetadataSnapshotProvider gui = CreateProvider(allowWrite: true))
        {
            MetadataSearchSnapshot repaired = await gui.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexCorruptFallback, repaired.Diagnostics.IndexStatus);
            Assert.Single(repaired.RecordsBySymbol);
        }

        // Next fresh MCP hits the repaired disk index.
        using (ParquetDiskIndexMetadataSnapshotProvider mcpAfter = CreateProvider(allowWrite: false))
        {
            MetadataSearchSnapshot hit = await mcpAfter.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, hit.Diagnostics.IndexStatus);
            Assert.Single(hit.RecordsBySymbol);
        }
    }

    [Fact]
    public async Task CompactEvicted_GuiPersistsFullDiskIndex_AndSubsequentNormalBudgetReadsFullHit()
    {
        WriteMetadataParquet(
            Path.Combine(_metadataDir, "NVDA.meta.parquet"),
            shortName: "NVIDIA",
            longBusinessSummary: "GPU computing leader",
            reminder: "Earnings watch",
            notes: "Cached note");

        // Build under artificially tight memory budget so Layer-1 returns CompactEvicted.
        using (ParquetDiskIndexMetadataSnapshotProvider tightGui = CreateProvider(allowWrite: true, testEvictionThresholdBytes: 1L))
        {
            MetadataSearchSnapshot evicted = await tightGui.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, evicted.Diagnostics.IndexStatus);
            Assert.Equal(MetadataLongTextMode.CompactEvicted, evicted.Diagnostics.LongTextMode);
            Assert.Null(evicted.RecordsBySymbol["NVDA"].LongBusinessSummary);
        }

        // Fresh provider with normal memory budget reads DiskIndexHit in Full mode with long text intact.
        using (ParquetDiskIndexMetadataSnapshotProvider normalMcp = CreateProvider(allowWrite: false))
        {
            MetadataSearchSnapshot fullHit = await normalMcp.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, fullHit.Diagnostics.IndexStatus);
            Assert.Equal(MetadataLongTextMode.Full, fullHit.Diagnostics.LongTextMode);
            Assert.Equal("GPU computing leader", fullHit.RecordsBySymbol["NVDA"].LongBusinessSummary);
            Assert.Equal("Earnings watch", fullHit.RecordsBySymbol["NVDA"].Reminder);
            Assert.Equal("Cached note", fullHit.RecordsBySymbol["NVDA"].NotesCache);
        }

        // Fresh provider with tight memory budget reads DiskIndexHit in CompactEvicted mode and streams long text.
        using (ParquetDiskIndexMetadataSnapshotProvider tightMcp = CreateProvider(allowWrite: false, testEvictionThresholdBytes: 1L))
        {
            MetadataSearchSnapshot evictedHit = await tightMcp.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, evictedHit.Diagnostics.IndexStatus);
            Assert.Equal(MetadataLongTextMode.CompactEvicted, evictedHit.Diagnostics.LongTextMode);
            Assert.Null(evictedHit.RecordsBySymbol["NVDA"].LongBusinessSummary);

            var streamed = new Dictionary<string, TickerLongTextProjection>(StringComparer.OrdinalIgnoreCase);
            await tightMcp.StreamLongTextChunksAsync(
                new[] { "NVDA" },
                (chunk, _) =>
                {
                    foreach (KeyValuePair<string, TickerLongTextProjection> entry in chunk)
                    {
                        streamed[entry.Key] = entry.Value;
                    }

                    return Task.CompletedTask;
                });

            Assert.Equal("GPU computing leader", streamed["NVDA"].LongBusinessSummary);
        }
    }

    [Fact]
    public async Task ReadOnlyDataStorageState_SuppressesDiskWritesEvenWhenAllowWriteIsTrue()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "AAPL.meta.parquet"), shortName: "Apple");
        var readOnlyState = new DataStorageState(new DataStorageStatus(
            IsWritable: false,
            Reason: DataStorageReadOnlyReason.DataRootNotWritable,
            DataRoot: _tempRoot,
            Detail: "Simulated read-only Data directory"));

        using ParquetDiskIndexMetadataSnapshotProvider provider = CreateProvider(
            allowWrite: true,
            dataStorageState: readOnlyState);

        Assert.False(provider.CanWrite);
        MetadataSearchSnapshot snapshot = await provider.GetSnapshotAsync();

        Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, snapshot.Diagnostics.IndexStatus);
        Assert.False(Directory.Exists(Path.Combine(_metadataDir, ".cache")));
    }

    [Fact]
    public async Task UnreadableMetadataFiles_ArePreservedInDiskIndex()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "MSFT.meta.parquet"), shortName: "Microsoft");
        File.WriteAllBytes(Path.Combine(_metadataDir, "BAD-T.meta.parquet"), new byte[] { 1, 2, 3, 4 });

        using (ParquetDiskIndexMetadataSnapshotProvider gui = CreateProvider(allowWrite: true))
        {
            MetadataSearchSnapshot built = await gui.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, built.Diagnostics.IndexStatus);
            Assert.Contains("BAD-T", built.UnreadableSymbols);
        }

        using (ParquetDiskIndexMetadataSnapshotProvider mcp = CreateProvider(allowWrite: false))
        {
            MetadataSearchSnapshot hit = await mcp.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, hit.Diagnostics.IndexStatus);
            Assert.Single(hit.RecordsBySymbol);
            Assert.Contains("BAD-T", hit.UnreadableSymbols);
            Assert.Equal(1, hit.Diagnostics.UnreadableMetadataCount);
        }
    }

    [Fact]
    public async Task CompactEvicted_MultiChunkPersistence_StreamsAllChunksWithoutDroppingSymbols()
    {
        const int symbolCount = DuckDbMetadataSearchSnapshotProvider.ChunkSize + 4;
        Directory.CreateDirectory(_metadataDir);

        using (var conn = new DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            for (int i = 0; i < symbolCount; i++)
            {
                string sym = $"SYM{i:D4}";
                string duckPath = Path.Combine(_metadataDir, $"{sym}.meta.parquet").Replace("\\", "/").Replace("'", "''");
                using DuckDBCommand cmd = conn.CreateCommand();
                cmd.CommandText = $@"
                    COPY (
                        SELECT
                            'Short {sym}' AS short_name,
                            'Long {sym}' AS long_name,
                            'US' AS region,
                            'Tech' AS sector,
                            'Software' AS industry,
                            'USD' AS currency,
                            'Cloud' AS tag,
                            TIMESTAMP '2026-12-15 00:00:00' AS metadata_last_updated,
                            'Summary payload for {sym}' AS long_business_summary,
                            'Reminder {sym}' AS reminder,
                            'Note {sym}' AS notes
                    ) TO '{duckPath}' (FORMAT PARQUET)";
                cmd.ExecuteNonQuery();
            }
        }

        using (ParquetDiskIndexMetadataSnapshotProvider tightGui = CreateProvider(allowWrite: true, testEvictionThresholdBytes: 1L))
        {
            MetadataSearchSnapshot built = await tightGui.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, built.Diagnostics.IndexStatus);
            Assert.Equal(MetadataLongTextMode.CompactEvicted, built.Diagnostics.LongTextMode);
            Assert.Equal(symbolCount, built.RecordsBySymbol.Count);
            Assert.All(built.RecordsBySymbol.Values, rec => Assert.Null(rec.LongBusinessSummary));
            Assert.True(File.Exists(tightGui.IndexFilePath));
        }

        using (ParquetDiskIndexMetadataSnapshotProvider normalMcp = CreateProvider(allowWrite: false))
        {
            MetadataSearchSnapshot hit = await normalMcp.GetSnapshotAsync();
            Assert.Equal(MetadataSnapshotIndexStatus.DiskIndexHit, hit.Diagnostics.IndexStatus);
            Assert.Equal(MetadataLongTextMode.Full, hit.Diagnostics.LongTextMode);
            Assert.Equal(symbolCount, hit.RecordsBySymbol.Count);

            for (int i = 0; i < symbolCount; i++)
            {
                string sym = $"SYM{i:D4}";
                Assert.True(hit.RecordsBySymbol.TryGetValue(sym, out TickerSearchRecord? rec));
                Assert.NotNull(rec);
                Assert.Equal($"Summary payload for {sym}", rec.LongBusinessSummary);
                Assert.Equal($"Reminder {sym}", rec.Reminder);
                Assert.Equal($"Note {sym}", rec.NotesCache);
            }
        }
    }
}
