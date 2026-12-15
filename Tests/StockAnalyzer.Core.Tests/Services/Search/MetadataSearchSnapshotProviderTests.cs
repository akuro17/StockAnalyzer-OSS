#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

public sealed class MetadataSearchSnapshotProviderTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _metadataDir;
    private readonly ReadOnlyDuckDbConnectionPool _pool;

    public MetadataSearchSnapshotProviderTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_meta_snap_tests_" + Guid.NewGuid().ToString("N"));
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
                    {SqlTimestamp(lastUpdatedUtc)} AS metadata_last_updated,
                    {SqlVarchar(longBusinessSummary)} AS long_business_summary,
                    {SqlVarchar(reminder)} AS reminder,
                    {SqlVarchar(notes)} AS notes
            ) TO '{duckPath}' (FORMAT PARQUET)";
        cmd.ExecuteNonQuery();
    }

    private static string SqlVarchar(string? value) =>
        value is null ? "CAST(NULL AS VARCHAR)" : $"CAST('{value.Replace("'", "''")}' AS VARCHAR)";

    private static string SqlTimestamp(DateTime? utcValue) =>
        utcValue is null
            ? "CAST(NULL AS TIMESTAMP)"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"CAST('{utcValue.Value.ToUniversalTime():yyyy-MM-dd HH:mm:ss}' AS TIMESTAMP)");

    private static Dictionary<string, string> HashAllFilesInDirectory(string rootDir)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(rootDir))
        {
            return hashes;
        }

        string[] files = Directory.GetFiles(rootDir, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        for (int i = 0; i < files.Length; i++)
        {
            byte[] content = File.ReadAllBytes(files[i]);
            hashes[files[i]] = Convert.ToHexString(SHA256.HashData(content));
        }

        return hashes;
    }

    [Fact]
    public async Task Inv1_ZeroMutation_FilesAndHashesUnchangedAndPublicCtorDoesNotCreateMissingDir()
    {
        WriteMetadataParquet(
            Path.Combine(_metadataDir, "NVDA.meta.parquet"),
            shortName: "NVIDIA",
            tag: "AI; GPU",
            lastUpdatedUtc: new DateTime(2026, 12, 15, 1, 2, 3, DateTimeKind.Utc));

        Dictionary<string, string> before = HashAllFilesInDirectory(_tempRoot);

        using var provider = new DuckDbMetadataSearchSnapshotProvider(_pool, _metadataDir);
        MetadataSearchSnapshot snapshot = await provider.GetSnapshotAsync();
        Assert.Single(snapshot.RecordsBySymbol);

        int streamedCount = 0;
        await provider.StreamLongTextChunksAsync(
            new[] { "NVDA" },
            (chunk, _) =>
            {
                streamedCount += chunk.Count;
                return Task.CompletedTask;
            });
        Assert.Equal(1, streamedCount);

        Dictionary<string, string> after = HashAllFilesInDirectory(_tempRoot);
        Assert.Equal(before, after);

        // Public IOptions<MarketDataSettings> constructor must NOT create a missing directory.
        string missingDir = Path.Combine(_tempRoot, "DoesNotExist", "Metadata");
        IOptions<MarketDataSettings> options = Options.Create(new MarketDataSettings { MetadataPath = missingDir });
        using var missingProvider = new DuckDbMetadataSearchSnapshotProvider(_pool, options);
        Assert.False(Directory.Exists(missingDir));
        MetadataSearchSnapshot emptySnap = await missingProvider.GetSnapshotAsync();
        Assert.Same(MetadataSearchSnapshot.Empty, emptySnap);
        Assert.False(Directory.Exists(missingDir));
    }

    [Fact]
    public async Task Inv2AndInv3_StaticStateUntouched_PreservesRawNullsWhitespaceNamesAndUtcDateTimeKind()
    {
        string uniqueSymbol = "NULLTEST" + Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();
        DateTime expectedUtc = new(2026, 12, 14, 15, 30, 0, DateTimeKind.Utc);
        WriteMetadataParquet(
            Path.Combine(_metadataDir, $"{uniqueSymbol}.meta.parquet"),
            shortName: "   \t  ",
            longName: "",
            region: null,
            sector: "Healthcare",
            industry: null,
            currency: null,
            tag: null,
            lastUpdatedUtc: expectedUtc,
            longBusinessSummary: null,
            reminder: null,
            notes: null);

        Assert.Null(UserStrategyMetadataRepository.Instance.GetCachedStrategy(uniqueSymbol));

        using var provider = new DuckDbMetadataSearchSnapshotProvider(_pool, _metadataDir);
        MetadataSearchSnapshot snapshot = await provider.GetSnapshotAsync();

        // INV-2: static strategy repository must not be polluted by snapshot reads.
        Assert.Null(UserStrategyMetadataRepository.Instance.GetCachedStrategy(uniqueSymbol));

        // INV-3: whitespace-only short_name/long_name normalize to null, raw NULLs stay null, DateTimeKind is Utc.
        Assert.True(snapshot.RecordsBySymbol.TryGetValue(uniqueSymbol, out TickerSearchRecord? rec));
        Assert.NotNull(rec);
        Assert.Null(rec!.ShortName);
        Assert.Null(rec.LongName);
        Assert.Null(rec.Tag);
        Assert.Null(rec.LongBusinessSummary);
        Assert.Null(rec.Reminder);
        Assert.Null(rec.NotesCache);
        Assert.False(rec.HasBusinessSummary);
        Assert.Equal("Healthcare", rec.Sector);
        Assert.NotNull(rec.MetadataLastUpdatedUtc);
        Assert.Equal(DateTimeKind.Utc, rec.MetadataLastUpdatedUtc!.Value.Kind);
        Assert.Equal(expectedUtc, rec.MetadataLastUpdatedUtc.Value);
    }

    [Fact]
    public async Task EmptyExistingDirectory_ThenFileAdded_RebuildsCleanlyWithoutWedge()
    {
        using var provider = new DuckDbMetadataSearchSnapshotProvider(_pool, _metadataDir);

        MetadataSearchSnapshot emptySnap = await provider.GetSnapshotAsync();
        Assert.Empty(emptySnap.RecordsBySymbol);
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, emptySnap.Diagnostics.IndexStatus);

        MetadataSearchSnapshot emptyHit = await provider.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryHit, emptyHit.Diagnostics.IndexStatus);

        WriteMetadataParquet(Path.Combine(_metadataDir, "NEW1.meta.parquet"), shortName: "New Listing");

        MetadataSearchSnapshot rebuilt = await provider.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, rebuilt.Diagnostics.IndexStatus);
        Assert.Single(rebuilt.RecordsBySymbol);
        Assert.Equal("New Listing", rebuilt.RecordsBySymbol["NEW1"].ShortName);
    }

    [Fact]
    public async Task Fingerprint_MtimeOrSizeChangeTriggersRebuild_AndNulDelimiterResistsTabCollision()
    {
        string path = Path.Combine(_metadataDir, "AAPL.meta.parquet");
        WriteMetadataParquet(path, shortName: "Apple v1");

        using var provider = new DuckDbMetadataSearchSnapshotProvider(_pool, _metadataDir);
        MetadataSearchSnapshot first = await provider.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, first.Diagnostics.IndexStatus);
        Assert.Equal("Apple v1", first.RecordsBySymbol["AAPL"].ShortName);

        MetadataSearchSnapshot second = await provider.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryHit, second.Diagnostics.IndexStatus);

        WriteMetadataParquet(path, shortName: "Apple Incorporated v2");
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));

        MetadataSearchSnapshot third = await provider.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, third.Diagnostics.IndexStatus);
        Assert.NotEqual(first.Diagnostics.DirectoryFingerprintSha256, third.Diagnostics.DirectoryFingerprintSha256);
        Assert.Equal("Apple Incorporated v2", third.RecordsBySymbol["AAPL"].ShortName);

        var a = new List<DuckDbMetadataSearchSnapshotProvider.DiscoveredMetadataFile>
        {
            new("/a", "A\t1.meta.parquet", "A", 10L, 200L)
        };
        var b = new List<DuckDbMetadataSearchSnapshotProvider.DiscoveredMetadataFile>
        {
            new("/b", "A.meta.parquet", "A", 110L, 200L)
        };
        string fpA = DuckDbMetadataSearchSnapshotProvider.ComputeDirectoryFingerprintSha256(a);
        string fpB = DuckDbMetadataSearchSnapshotProvider.ComputeDirectoryFingerprintSha256(b);
        Assert.Equal(64, fpA.Length);
        Assert.NotEqual(fpA, fpB);
    }

    [Fact]
    public async Task Discovery_PrefersCanonicalHyphenOverDot_ExcludesUsrTagsSubdirsAndSymlinks()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "BRK.B.meta.parquet"), shortName: "Legacy Dot Name", tag: "OldTag");
        WriteMetadataParquet(Path.Combine(_metadataDir, "BRK-B.meta.parquet"), shortName: "Canonical Hyphen Name", tag: "Value, Insurance");
        WriteMetadataParquet(Path.Combine(_metadataDir, "USR-001.meta.parquet"), shortName: "User Series", tag: "PrivateUsrTag");
        WriteMetadataParquet(Path.Combine(_metadataDir, ".cache", "SUB.meta.parquet"), shortName: "Subdir Ignored", tag: "SubTag");

        // Verify symlink exclusion helper directly (always runs) and real OS symlink when permitted.
        Assert.True(DuckDbMetadataSearchSnapshotProvider.IsExcludedReparseOrLink(FileAttributes.ReparsePoint, null));
        Assert.True(DuckDbMetadataSearchSnapshotProvider.IsExcludedReparseOrLink(FileAttributes.Normal, "target.meta.parquet"));
        Assert.False(DuckDbMetadataSearchSnapshotProvider.IsExcludedReparseOrLink(FileAttributes.Normal, null));

        string outsideTarget = Path.Combine(_tempRoot, "OUTSIDE.meta.parquet");
        WriteMetadataParquet(outsideTarget, shortName: "Outside Symlink Target");
        string symlinkPath = Path.Combine(_metadataDir, "SYMLINK.meta.parquet");
        try
        {
            File.CreateSymbolicLink(symlinkPath, outsideTarget);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Non-elevated Windows environments may restrict symlink creation; helper is verified above.
        }

        using var provider = new DuckDbMetadataSearchSnapshotProvider(_pool, _metadataDir);
        MetadataSearchSnapshot snapshot = await provider.GetSnapshotAsync();

        Assert.Equal(2, snapshot.RecordsBySymbol.Count);
        Assert.Equal("Canonical Hyphen Name", snapshot.RecordsBySymbol["BRK-B"].ShortName);
        Assert.False(snapshot.RecordsBySymbol.ContainsKey("SUB"));
        Assert.False(snapshot.RecordsBySymbol.ContainsKey("SYMLINK"));
        Assert.True(snapshot.RecordsBySymbol.ContainsKey("USR-001"));

        Assert.Contains("Value", snapshot.RegisteredTags);
        Assert.Contains("Insurance", snapshot.RegisteredTags);
        Assert.DoesNotContain("PrivateUsrTag", snapshot.RegisteredTags);
        Assert.False(snapshot.TagToSymbols.ContainsKey("PrivateUsrTag"));
        Assert.True(snapshot.TagToSymbols["Value"].Contains("BRK-B"));
    }

    [Fact]
    public async Task CorruptFiles_SingleCorruptOnly_ReturnsEmptyRecordsAnd1Unreadable()
    {
        File.WriteAllBytes(Path.Combine(_metadataDir, "ONLYBAD.meta.parquet"), Encoding.ASCII.GetBytes("CORRUPT_DATA"));

        using var provider = new DuckDbMetadataSearchSnapshotProvider(_pool, _metadataDir);
        MetadataSearchSnapshot snapshot = await provider.GetSnapshotAsync();

        Assert.Empty(snapshot.RecordsBySymbol);
        Assert.Equal(1, snapshot.Diagnostics.UnreadableMetadataCount);
        Assert.Contains("ONLYBAD", snapshot.UnreadableSymbols);
    }

    [Fact]
    public async Task CorruptFiles_BinaryIsolationIsolates2CorruptAcrossLargeMixedBatch()
    {
        for (int i = 0; i < 20; i++)
        {
            string sym = $"VALID{i:D2}";
            WriteMetadataParquet(Path.Combine(_metadataDir, $"{sym}.meta.parquet"), shortName: $"Company {i}");
        }

        File.WriteAllBytes(Path.Combine(_metadataDir, "BAD01.meta.parquet"), Encoding.ASCII.GetBytes("NOT_A_PARQUET_FILE_1"));
        File.WriteAllBytes(Path.Combine(_metadataDir, "BAD02.meta.parquet"), Encoding.ASCII.GetBytes("NOT_A_PARQUET_FILE_2"));

        using var provider = new DuckDbMetadataSearchSnapshotProvider(_pool, _metadataDir);
        MetadataSearchSnapshot snapshot = await provider.GetSnapshotAsync();

        Assert.Equal(20, snapshot.RecordsBySymbol.Count);
        Assert.Equal(2, snapshot.Diagnostics.UnreadableMetadataCount);
        Assert.Contains("BAD01", snapshot.UnreadableSymbols);
        Assert.Contains("BAD02", snapshot.UnreadableSymbols);
        Assert.True(snapshot.RecordsBySymbol.ContainsKey("VALID00"));
        Assert.True(snapshot.RecordsBySymbol.ContainsKey("VALID19"));
    }

    [Fact]
    public async Task SingleFlight_CancelingFirstCallerDoesNotAbortSecondCaller()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "MSFT.meta.parquet"), shortName: "Microsoft");

        var buildEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBuild = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var provider = new DuckDbMetadataSearchSnapshotProvider(
            _pool,
            _metadataDir,
            onBuildStartedAsync: async ct =>
            {
                buildEntered.TrySetResult(true);
                await releaseBuild.Task.WaitAsync(ct).ConfigureAwait(false);
            });

        using var cts1 = new CancellationTokenSource();
        Task<MetadataSearchSnapshot> caller1 = provider.GetSnapshotAsync(cts1.Token);
        await buildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<MetadataSearchSnapshot> caller2 = provider.GetSnapshotAsync(CancellationToken.None);

        cts1.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller1);

        releaseBuild.TrySetResult(true);
        MetadataSearchSnapshot snap2 = await caller2.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Microsoft", snap2.RecordsBySymbol["MSFT"].ShortName);
    }

    [Fact]
    public async Task LostInvalidation_InvalidateMidBuildPreventsStaleCachePublishAndPostInvalidationWaiterRebuilds()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "T1.meta.parquet"), shortName: "Ticker One");

        int buildCount = 0;
        var firstBuildEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstBuild = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var provider = new DuckDbMetadataSearchSnapshotProvider(
            _pool,
            _metadataDir,
            onBuildStartedAsync: async ct =>
            {
                if (Interlocked.Increment(ref buildCount) == 1)
                {
                    firstBuildEntered.TrySetResult(true);
                    await releaseFirstBuild.Task.WaitAsync(ct).ConfigureAwait(false);
                }
            });

        Task<MetadataSearchSnapshot> firstCall = provider.GetSnapshotAsync();
        await firstBuildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // While build 1 is in flight, add T2, call Invalidate(), and start Caller 2 concurrently.
        WriteMetadataParquet(Path.Combine(_metadataDir, "T2.meta.parquet"), shortName: "Ticker Two");
        provider.Invalidate();
        Task<MetadataSearchSnapshot> secondCall = provider.GetSnapshotAsync();

        releaseFirstBuild.TrySetResult(true);

        MetadataSearchSnapshot firstSnap = await firstCall.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(firstSnap.RecordsBySymbol);

        // Caller 2 started after Invalidate() must NOT coalesce onto stale build 1; it must rebuild and include T2.
        MetadataSearchSnapshot secondSnap = await secondCall.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, secondSnap.Diagnostics.IndexStatus);
        Assert.Equal(2, secondSnap.RecordsBySymbol.Count);
        Assert.True(secondSnap.RecordsBySymbol.ContainsKey("T2"));
    }

    [Fact]
    public async Task DisposeRace_MidBuildDisposeCompletesCleanlyAndSubsequentCallThrowsObjectDisposed()
    {
        WriteMetadataParquet(Path.Combine(_metadataDir, "DISPOSE1.meta.parquet"), shortName: "Dispose Test");

        var buildEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new DuckDbMetadataSearchSnapshotProvider(
            _pool,
            _metadataDir,
            onBuildStartedAsync: async ct =>
            {
                buildEntered.TrySetResult(true);
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            });

        Task<MetadataSearchSnapshot> inFlight = provider.GetSnapshotAsync();
        await buildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        provider.Dispose();

        await Assert.ThrowsAnyAsync<Exception>(() => inFlight);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.GetSnapshotAsync());
    }

    [Fact]
    public async Task MemoryBudgetEviction_TransitionsToCompactEvictedAndStreamsLongTextWithoutCacheWriteBack()
    {
        Assert.False(DuckDbMetadataSearchSnapshotProvider.ShouldEvictLongText(
            lightBytes: 1_000_000,
            tagBytes: 100_000,
            longTextBytes: 5_000_000,
            workingMemoryBudgetBytes: 1_024));
        Assert.True(DuckDbMetadataSearchSnapshotProvider.ShouldEvictLongText(
            lightBytes: 1_000_000,
            tagBytes: 100_000,
            longTextBytes: 14_000_000,
            workingMemoryBudgetBytes: 64L * 1024L * 1024L));

        WriteMetadataParquet(
            Path.Combine(_metadataDir, "NVDA.meta.parquet"),
            shortName: "NVIDIA",
            tag: "AI, GPU",
            longBusinessSummary: "Long business summary for NVIDIA GPUs.",
            reminder: "Check Blackwell ramp",
            notes: "Cached note text");

        using var provider = new DuckDbMetadataSearchSnapshotProvider(
            _pool,
            _metadataDir,
            testEvictionThresholdBytes: 1L);

        MetadataSearchSnapshot snapshot = await provider.GetSnapshotAsync();
        Assert.Equal(MetadataLongTextMode.CompactEvicted, snapshot.Diagnostics.LongTextMode);
        TickerSearchRecord rec = snapshot.RecordsBySymbol["NVDA"];
        Assert.Equal("NVIDIA", rec.ShortName);
        Assert.True(rec.HasBusinessSummary);
        Assert.Null(rec.LongBusinessSummary);
        Assert.Null(rec.Reminder);
        Assert.Null(rec.NotesCache);
        Assert.Contains("AI", snapshot.RegisteredTags);

        var streamed = new Dictionary<string, TickerLongTextProjection>(StringComparer.OrdinalIgnoreCase);
        await provider.StreamLongTextChunksAsync(
            new[] { "NVDA" },
            (chunk, _) =>
            {
                foreach (KeyValuePair<string, TickerLongTextProjection> entry in chunk)
                {
                    streamed[entry.Key] = entry.Value;
                }
                return Task.CompletedTask;
            });

        Assert.True(streamed.TryGetValue("NVDA", out TickerLongTextProjection? proj));
        Assert.Equal("Long business summary for NVIDIA GPUs.", proj!.LongBusinessSummary);
        Assert.Equal("Check Blackwell ramp", proj.Reminder);
        Assert.Equal("Cached note text", proj.NotesCache);

        MetadataSearchSnapshot afterStream = await provider.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryHit, afterStream.Diagnostics.IndexStatus);
        Assert.Equal(MetadataLongTextMode.CompactEvicted, afterStream.Diagnostics.LongTextMode);
        Assert.Null(afterStream.RecordsBySymbol["NVDA"].LongBusinessSummary);
    }

    [Fact]
    public async Task StreamLongTextChunksAsync_WithUnreadableCallback_IsolatesCorruptFileAndReportsSymbolOnce()
    {
        WriteMetadataParquet(
            Path.Combine(_metadataDir, "NVDA.meta.parquet"),
            shortName: "NVIDIA",
            longBusinessSummary: "Long business summary for NVIDIA GPUs.");
        File.WriteAllBytes(Path.Combine(_metadataDir, "BAD-T.meta.parquet"), new byte[] { 1, 2, 3, 4, 5 });

        using var provider = new DuckDbMetadataSearchSnapshotProvider(
            _pool,
            _metadataDir,
            testEvictionThresholdBytes: 1L);

        var streamed = new Dictionary<string, TickerLongTextProjection>(StringComparer.OrdinalIgnoreCase);
        var reportedUnreadable = new List<string>();
        int callbackInvocations = 0;

        await provider.StreamLongTextChunksAsync(
            new[] { "NVDA", "BAD-T" },
            (chunk, _) =>
            {
                foreach (KeyValuePair<string, TickerLongTextProjection> entry in chunk)
                {
                    streamed[entry.Key] = entry.Value;
                }

                return Task.CompletedTask;
            },
            unreadable =>
            {
                callbackInvocations++;
                reportedUnreadable.AddRange(unreadable);
            });

        Assert.True(streamed.ContainsKey("NVDA"));
        Assert.False(streamed.ContainsKey("BAD-T"));
        Assert.Equal(1, callbackInvocations);
        Assert.Equal(new[] { "BAD-T" }, reportedUnreadable);
    }

    [Fact]
    public void SqliteReadOnlyNoteSource_DatabaseFileExists_ReflectsDiskState()
    {
        string dbPath = Path.Combine(_tempRoot, "notes.db");
        var source = new SqliteReadOnlyNoteSource(dbPath);
        Assert.False(source.DatabaseFileExists);

        File.WriteAllBytes(dbPath, Array.Empty<byte>());
        Assert.True(source.DatabaseFileExists);
    }
}
