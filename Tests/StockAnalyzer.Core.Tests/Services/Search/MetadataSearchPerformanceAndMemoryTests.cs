#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Search;

[CollectionDefinition("MetadataSearchMemorySequential", DisableParallelization = true)]
public sealed class MetadataSearchMemorySequentialCollection
{
}

[Collection("MetadataSearchMemorySequential")]
[Trait("Category", "Slow")]
public sealed class MetadataSearchPerformanceAndMemoryTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _metadataDir;

    public MetadataSearchPerformanceAndMemoryTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_meta_perf_tests_" + Guid.NewGuid().ToString("N"));
        _metadataDir = Path.Combine(_tempRoot, "Data", "Metadata");
        Directory.CreateDirectory(_metadataDir);
    }

    public void Dispose()
    {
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

    [Fact]
    public void WarmSearch_2521Tickers_CompletesUnder100msMedianAndDeterministic()
    {
        const int TickerCount = 2521;
        var symbols = new string[TickerCount];
        var records = new Dictionary<string, TickerSearchRecord>(TickerCount, StringComparer.OrdinalIgnoreCase);

        string fillerBase =
            "Enterprise industrial automation, logistics networks, and global supply chain management services. " +
            "国内外の産業インフラ・物流ネットワーク・サプライチェーン最適化ソリューションを提供する総合企業。";

        for (int i = 0; i < TickerCount; i++)
        {
            string symbol = string.Create(CultureInfo.InvariantCulture, $"T{i:D4}");
            symbols[i] = symbol;
            bool isMatch = (i % 13) == 0;

            // Allocate a distinct ~1 KB summary string per ticker so search scans unique heap memory.
            string prefix = isMatch
                ? $"[{symbol}] Designs AI accelerators, cloud GPU clusters, and data center software. 半導体・データセンター向けAIクラウド基盤を開発。 "
                : $"[{symbol}] Operates regional retail branches and consumer staple distribution centers. 地域小売および生活必需品流通を展開。 ";
            string summary = BuildFixedLengthSummary(prefix, fillerBase, targetLength: 1024);

            records[symbol] = new TickerSearchRecord(
                CanonicalSymbol: symbol,
                ShortName: isMatch ? $"AI Cloud Corp {i}" : $"General Holdings {i}",
                LongName: isMatch ? $"AI Cloud Semiconductor Corporation {i}" : $"General Industrial Holdings Inc {i}",
                Region: (i % 2) == 0 ? "US" : "JP",
                Sector: isMatch ? "Technology" : "Industrials",
                Industry: isMatch ? "Semiconductors" : "Machinery",
                Currency: (i % 2) == 0 ? "USD" : "JPY",
                Tag: isMatch ? "AI, Cloud" : "Value",
                MetadataLastUpdatedUtc: new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
                HasBusinessSummary: true,
                LongBusinessSummary: summary,
                Reminder: isMatch ? "Check quarterly data center demand" : null);
        }

        TickerSearchQueryParseResult parsed = TickerSearchTextNormalizer.ParseQuery("AI cloud 半導体");
        Assert.True(parsed.IsSuccess);

        var request = new TickerSearchRequest(
            NormalizedTokens: parsed.NormalizedTokens,
            SearchFields: TickerSearchFieldNames.DefaultFields,
            MatchMode: TickerSearchMatchMode.All,
            SortBy: TickerSearchSortBy.MatchCount);

        var engine = new TickerSearchEngine();

        // 3 JIT warmup passes before timing.
        ImmutableArray<TickerSearchMatch> baseline = default;
        for (int w = 0; w < 3; w++)
        {
            baseline = engine.Search(symbols, records, request);
        }
        Assert.NotEmpty(baseline);

        const int MeasuredRuns = 7;
        double[] elapsedMs = new double[MeasuredRuns];
        for (int run = 0; run < MeasuredRuns; run++)
        {
            long start = Stopwatch.GetTimestamp();
            ImmutableArray<TickerSearchMatch> result = engine.Search(symbols, records, request);
            elapsedMs[run] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            Assert.Equal(baseline.Length, result.Length);
            for (int idx = 0; idx < baseline.Length; idx++)
            {
                Assert.Equal(baseline[idx].Symbol, result[idx].Symbol);
                Assert.Equal(baseline[idx].MatchCount, result[idx].MatchCount);
            }
        }

        Array.Sort(elapsedMs);
        double medianMs = elapsedMs[MeasuredRuns / 2];
        Assert.True(
            medianMs < 100.0,
            $"Expected warm search median over {TickerCount} tickers to be < 100 ms, actual: {medianMs:F2} ms.");
    }

    [Fact]
    public void LightResidentMemory_10000Tickers_StaysAtOrUnder10MiB()
    {
        const int TickerCount = 10_000;
        const long MaxAllowedBytes = 10L * 1024L * 1024L;

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long beforeBytes = GC.GetTotalMemory(forceFullCollection: true);

        ImmutableDictionary<string, TickerSearchRecord>.Builder recordsBuilder =
            ImmutableDictionary.CreateBuilder<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase);
        ImmutableDictionary<string, ImmutableArray<string>>.Builder symbolToTagsBuilder =
            ImmutableDictionary.CreateBuilder<string, ImmutableArray<string>>(StringComparer.OrdinalIgnoreCase);

        string[] sectors = ["Technology", "Healthcare", "Financials", "Industrials", "Energy"];
        string[] industries = ["Semiconductors", "Software", "Biotech", "Banking", "Machinery"];
        string[] regions = ["US", "JP", "EU"];
        string[] currencies = ["USD", "JPY", "EUR"];
        string[] tags = ["AI", "Growth", "Value", "Dividend"];
        var tagBuilders = new ImmutableHashSet<string>.Builder[tags.Length];
        for (int t = 0; t < tags.Length; t++)
        {
            tagBuilders[t] = ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
        }

        DateTime updatedUtc = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);

        for (int i = 0; i < TickerCount; i++)
        {
            string symbol = string.Create(CultureInfo.InvariantCulture, $"S{i:D5}");
            int primaryTagIdx = i % tags.Length;
            bool hasSecondTag = (i & 1) == 0;
            int secondaryTagIdx = (primaryTagIdx + 1) % tags.Length;

            string tagRaw = hasSecondTag
                ? $"{tags[primaryTagIdx]}, {tags[secondaryTagIdx]}"
                : tags[primaryTagIdx];

            recordsBuilder[symbol] = new TickerSearchRecord(
                CanonicalSymbol: symbol,
                ShortName: string.Create(CultureInfo.InvariantCulture, $"Corp {i}"),
                LongName: null,
                Region: regions[i % regions.Length],
                Sector: sectors[i % sectors.Length],
                Industry: industries[i % industries.Length],
                Currency: currencies[i % currencies.Length],
                Tag: tagRaw,
                MetadataLastUpdatedUtc: updatedUtc,
                HasBusinessSummary: true,
                LongBusinessSummary: null,
                Reminder: null,
                NotesCache: null);

            tagBuilders[primaryTagIdx].Add(symbol);
            if (hasSecondTag)
            {
                tagBuilders[secondaryTagIdx].Add(symbol);
                symbolToTagsBuilder[symbol] = ImmutableArray.Create(tags[primaryTagIdx], tags[secondaryTagIdx]);
            }
            else
            {
                symbolToTagsBuilder[symbol] = ImmutableArray.Create(tags[primaryTagIdx]);
            }
        }

        ImmutableDictionary<string, ImmutableHashSet<string>>.Builder tagToSymbolsBuilder =
            ImmutableDictionary.CreateBuilder<string, ImmutableHashSet<string>>(StringComparer.OrdinalIgnoreCase);
        for (int t = 0; t < tags.Length; t++)
        {
            tagToSymbolsBuilder[tags[t]] = tagBuilders[t].ToImmutable();
        }

        var snapshot = new MetadataSearchSnapshot(
            recordsBySymbol: recordsBuilder.ToImmutable(),
            registeredTags: ImmutableArray.Create("AI", "Dividend", "Growth", "Value"),
            tagToSymbols: tagToSymbolsBuilder.ToImmutable(),
            symbolToTags: symbolToTagsBuilder.ToImmutable(),
            unreadableSymbols: ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase),
            diagnostics: new MetadataSnapshotDiagnostics(
                DirectoryFingerprintSha256: "light-10k-fp",
                IndexedFileCount: TickerCount,
                UnreadableMetadataCount: 0,
                MaxMetadataLastUpdatedUtc: updatedUtc,
                BuiltAtUtc: updatedUtc,
                IndexStatus: MetadataSnapshotIndexStatus.MemoryRebuilt,
                LongTextMode: MetadataLongTextMode.CompactEvicted,
                BuildElapsedMilliseconds: 10));

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long afterBytes = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(snapshot);

        long deltaBytes = afterBytes - beforeBytes;
        Assert.Equal(TickerCount, snapshot.RecordsBySymbol.Count);
        Assert.Equal(TickerCount, snapshot.SymbolToTags.Count);
        Assert.Equal(tags.Length, snapshot.TagToSymbols.Count);
        Assert.True(
            deltaBytes <= MaxAllowedBytes,
            $"Expected 10,000-ticker CompactEvicted light resident footprint (with tag indices) <= {MaxAllowedBytes} bytes (10 MiB), actual delta: {deltaBytes} bytes.");
    }

    [Fact]
    public async Task MemoryBudgetFloor64MiB_EvictsToCompactAndStreamsConcurrentlyWithoutThrashing()
    {
        const long FloorBudget = 64L * 1024L * 1024L;
        Assert.Equal(FloorBudget, DuckDbMetadataSearchSnapshotProvider.MinWorkingMemoryBudgetBytes);

        // Smaller configured budget is clamped up to the 64 MiB floor (25% total = 16,777,216 B, 20% long-text = 13,421,772 B).
        Assert.False(DuckDbMetadataSearchSnapshotProvider.ShouldEvictLongText(
            lightBytes: 2L * 1024L * 1024L,
            tagBytes: 512L * 1024L,
            longTextBytes: 8L * 1024L * 1024L,
            workingMemoryBudgetBytes: 16L * 1024L * 1024L));

        // Exact 25% total boundary (1.5 * 11,184,811 = 16,777,216 == 25% of 64 MiB) with longTextBytes <= 20% -> non-evict.
        Assert.False(DuckDbMetadataSearchSnapshotProvider.ShouldEvictLongText(
            lightBytes: 1_184_811L,
            tagBytes: 0L,
            longTextBytes: 10_000_000L,
            workingMemoryBudgetBytes: FloorBudget));

        // longTextBytes <= 20% (10,000,000 <= 13,421,772) BUT 1.5 * total > 25% (16,777,218 > 16,777,216) -> evict.
        Assert.True(DuckDbMetadataSearchSnapshotProvider.ShouldEvictLongText(
            lightBytes: 1_184_812L,
            tagBytes: 0L,
            longTextBytes: 10_000_000L,
            workingMemoryBudgetBytes: FloorBudget));

        // longTextBytes > 20% (14,000,000 > 13,421,772) -> evict.
        Assert.True(DuckDbMetadataSearchSnapshotProvider.ShouldEvictLongText(
            lightBytes: 2L * 1024L * 1024L,
            tagBytes: 512L * 1024L,
            longTextBytes: 14L * 1024L * 1024L,
            workingMemoryBudgetBytes: FloorBudget));

        // Exact threshold boundary (non-evict at <= threshold, evict at > threshold).
        Assert.False(DuckDbMetadataSearchSnapshotProvider.ShouldEvictLongText(
            lightBytes: 0L,
            tagBytes: 0L,
            longTextBytes: 667L,
            workingMemoryBudgetBytes: FloorBudget,
            testEvictionThresholdBytes: 1_000L));
        Assert.True(DuckDbMetadataSearchSnapshotProvider.ShouldEvictLongText(
            lightBytes: 0L,
            tagBytes: 0L,
            longTextBytes: 668L,
            workingMemoryBudgetBytes: FloorBudget,
            testEvictionThresholdBytes: 1_000L));

        const int FileCount = 12;
        var symbols = new string[FileCount];
        for (int i = 0; i < FileCount; i++)
        {
            string symbol = string.Create(CultureInfo.InvariantCulture, $"EV{i:D3}");
            symbols[i] = symbol;
            WriteMetadataParquet(
                Path.Combine(_metadataDir, symbol + ".meta.parquet"),
                shortName: $"Evict Corp {i}",
                tag: "AI, Cloud",
                longBusinessSummary: $"Full streamed business summary for {symbol} covering GPU clusters and cloud AI.",
                reminder: $"Reminder {i}",
                notes: $"Cached note {i}");
        }

        // Constrain read-only connection pool to 2 concurrent connections (MaxConcurrentReadOnlyCalls = 2).
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        using var provider = new DuckDbMetadataSearchSnapshotProvider(
            pool,
            _metadataDir,
            testEvictionThresholdBytes: 1L);

        MetadataSearchSnapshot builtSnapshot = await provider.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryRebuilt, builtSnapshot.Diagnostics.IndexStatus);
        Assert.Equal(MetadataLongTextMode.CompactEvicted, builtSnapshot.Diagnostics.LongTextMode);
        Assert.Equal(FileCount, builtSnapshot.RecordsBySymbol.Count);
        Assert.True(builtSnapshot.RecordsBySymbol["EV000"].HasBusinessSummary);
        Assert.Null(builtSnapshot.RecordsBySymbol["EV000"].LongBusinessSummary);

        MetadataSearchSnapshot cachedSnapshot = await provider.GetSnapshotAsync();
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryHit, cachedSnapshot.Diagnostics.IndexStatus);
        Assert.Equal(MetadataLongTextMode.CompactEvicted, cachedSnapshot.Diagnostics.LongTextMode);

        // Run concurrent long-text streaming calls under poolSize = 2 and verify no cache write-back or rebuild thrashing.
        const int ConcurrentStreams = 4;
        var streamTasks = new Task<int>[ConcurrentStreams];
        for (int t = 0; t < ConcurrentStreams; t++)
        {
            streamTasks[t] = Task.Run(async () =>
            {
                var received = new ConcurrentDictionary<string, TickerLongTextProjection>(StringComparer.OrdinalIgnoreCase);
                await provider.StreamLongTextChunksAsync(
                    symbols,
                    (chunk, _) =>
                    {
                        foreach (KeyValuePair<string, TickerLongTextProjection> entry in chunk)
                        {
                            received[entry.Key] = entry.Value;
                        }

                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
                return received.Count;
            });
        }

        int[] counts = await Task.WhenAll(streamTasks);
        for (int t = 0; t < ConcurrentStreams; t++)
        {
            Assert.Equal(FileCount, counts[t]);
        }

        MetadataSearchSnapshot afterStreamSnapshot = await provider.GetSnapshotAsync();
        Assert.Same(cachedSnapshot, afterStreamSnapshot);
        Assert.Equal(MetadataSnapshotIndexStatus.MemoryHit, afterStreamSnapshot.Diagnostics.IndexStatus);
        Assert.Equal(MetadataLongTextMode.CompactEvicted, afterStreamSnapshot.Diagnostics.LongTextMode);
        Assert.Null(afterStreamSnapshot.RecordsBySymbol["EV000"].LongBusinessSummary);
    }

    private static string BuildFixedLengthSummary(string prefix, string filler, int targetLength)
    {
        var sb = new StringBuilder(targetLength + filler.Length);
        sb.Append(prefix);
        while (sb.Length < targetLength)
        {
            sb.Append(filler);
        }

        return sb.ToString(0, targetLength);
    }

    private static void WriteMetadataParquet(
        string filePath,
        string? shortName,
        string? tag,
        string? longBusinessSummary,
        string? reminder,
        string? notes)
    {
        string duckPath = filePath.Replace("\\", "/").Replace("'", "''");
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            COPY (
                SELECT
                    {SqlVarchar(shortName)} AS short_name,
                    {SqlVarchar(shortName)} AS long_name,
                    CAST('US' AS VARCHAR) AS region,
                    CAST('Technology' AS VARCHAR) AS sector,
                    CAST('Semiconductors' AS VARCHAR) AS industry,
                    CAST('USD' AS VARCHAR) AS currency,
                    {SqlVarchar(tag)} AS tag,
                    CAST('2026-12-15 00:00:00' AS TIMESTAMP) AS metadata_last_updated,
                    {SqlVarchar(longBusinessSummary)} AS long_business_summary,
                    {SqlVarchar(reminder)} AS reminder,
                    {SqlVarchar(notes)} AS notes
            ) TO '{duckPath}' (FORMAT PARQUET)";
        cmd.ExecuteNonQuery();
    }

    private static string SqlVarchar(string? value) =>
        value is null ? "CAST(NULL AS VARCHAR)" : $"CAST('{value.Replace("'", "''")}' AS VARCHAR)";
}
