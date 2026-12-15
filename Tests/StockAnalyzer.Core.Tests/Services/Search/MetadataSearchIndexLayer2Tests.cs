#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class MetadataSearchIndexLayer2Tests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _metadataDir;
    private readonly ReadOnlyDuckDbConnectionPool _pool;

    public MetadataSearchIndexLayer2Tests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_layer2_search_tests_" + Guid.NewGuid().ToString("N"));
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
        long? testEvictionThresholdBytes = null)
    {
        var layer1 = new DuckDbMetadataSearchSnapshotProvider(
            _pool,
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
