#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.ReinforcementLearning;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

[Collection("UserStrategyMetadataRepository MarketDataProvider")]
public sealed class MetadataSymbolCanonicalizationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_meta_canon_" + Guid.NewGuid().ToString("N"));
    private readonly string _dailyDir;
    private readonly string _metadataDir;
    private readonly DuckDBConnectionManager _db = new(NullLogger<DuckDBConnectionManager>.Instance);
    private readonly ParquetMarketDataProvider? _previousRepoProvider = UserStrategyMetadataRepository.MarketDataProvider;
    private readonly string? _previousSignalsDir = UserStrategyMetadataRepository.SignalBundlesDirectory;

    public MetadataSymbolCanonicalizationTests()
    {
        _dailyDir = Path.Combine(_root, "Daily");
        _metadataDir = Path.Combine(_root, "Metadata");
        Directory.CreateDirectory(_dailyDir);
        Directory.CreateDirectory(_metadataDir);
    }

    public void Dispose()
    {
        UserStrategyMetadataRepository.MarketDataProvider = _previousRepoProvider;
        UserStrategyMetadataRepository.SignalBundlesDirectory = _previousSignalsDir;
        _db.Dispose();
        try { Directory.Delete(_root, true); } catch { /* best-effort cleanup */ }
    }

    private ParquetMarketDataProvider CreateProvider()
    {
        var settings = Options.Create(new MarketDataSettings
        {
            DailyDataPath = _dailyDir,
            MetadataPath = _metadataDir,
            TickerListPath = Path.Combine(_root, "tickers.json"),
        });
        return new ParquetMarketDataProvider(_db, new Mock<IPythonService>().Object, settings, NullLogger<ParquetMarketDataProvider>.Instance);
    }

    private static void WriteRawMetadataParquet(string path, string shortName, string sector, string? tag = null, string? notes = null, string? reminder = null, DateTime? lastUpdated = null)
    {
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            COPY (
                SELECT
                    ?::VARCHAR AS short_name,
                    ?::VARCHAR AS long_name,
                    'JP'::VARCHAR AS region,
                    ?::VARCHAR AS sector,
                    'Auto Manufacturers'::VARCHAR AS industry,
                    'JPY'::VARCHAR AS currency,
                    'EQUITY'::VARCHAR AS quote_type,
                    'Asia/Tokyo'::VARCHAR AS exchange_timezone_name,
                    ?::VARCHAR AS tag,
                    ?::VARCHAR AS notes,
                    ?::VARCHAR AS reminder,
                    ?::TIMESTAMP AS metadata_last_updated
            ) TO '{ParquetMarketDataProvider.FormatDuckDbPath(path)}' (FORMAT PARQUET)";

        void Add(object? value)
        {
            var p = cmd.CreateParameter();
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }

        Add(shortName);
        Add(shortName + " Corp");
        Add(sector);
        Add(tag);
        Add(notes);
        Add(reminder);
        Add(lastUpdated);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task ReadOnlyLoad_ResolvesLegacyDotMetadataFile_WithoutMutatingOrDeletingIt()
    {
        string legacyDotPath = Path.Combine(_metadataDir, "7203.T.meta.parquet");
        WriteRawMetadataParquet(legacyDotPath, "Toyota Motor", "Consumer Cyclical", tag: "nikkei225", notes: "note-a", reminder: "rem-a");
        byte[] beforeBytes = await File.ReadAllBytesAsync(legacyDotPath);

        var provider = CreateProvider();
        var readOnlySource = new ParquetReadOnlyMarketDataSource(provider);

        TickerMetadata? stored = await readOnlySource.TryGetStoredMetadataAsync("7203-T");

        Assert.NotNull(stored);
        Assert.Equal("Toyota Motor", stored!.Value.ShortName);
        Assert.Equal("Consumer Cyclical", stored.Value.Sector);
        Assert.Equal("nikkei225", stored.Value.Tag);
        Assert.Equal("note-a", stored.Value.Notes);
        Assert.Equal("rem-a", stored.Value.Reminder);
        Assert.True(File.Exists(legacyDotPath));
        Assert.False(File.Exists(Path.Combine(_metadataDir, "7203-T.meta.parquet")));
        Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(legacyDotPath));
    }

    [Fact]
    public async Task GetMetadataAsync_AcceptsDottedSymbolAndSharesCanonicalCacheWithHyphenSymbol()
    {
        string canonicalPath = Path.Combine(_metadataDir, "7203-T.meta.parquet");
        WriteRawMetadataParquet(canonicalPath, "Toyota Motor", "Consumer Cyclical", lastUpdated: new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));

        var provider = CreateProvider();
        var fromDot = await provider.GetMetadataAsync(" 7203.t ");
        var fromHyphen = await provider.GetMetadataAsync("7203-T");

        Assert.Equal("Toyota Motor", fromDot.ShortName);
        Assert.Equal("Consumer Cyclical", fromDot.Sector);
        Assert.Equal(fromDot.ShortName, fromHyphen.ShortName);
        Assert.Equal(fromDot.Sector, fromHyphen.Sector);
    }

    [Fact]
    public async Task CanonicalFileTakesPrecedenceOverLegacyDotFileOnRead()
    {
        WriteRawMetadataParquet(Path.Combine(_metadataDir, "7203.T.meta.parquet"), "Old Dotted Toyota", "OldSector");
        WriteRawMetadataParquet(Path.Combine(_metadataDir, "7203-T.meta.parquet"), "New Canonical Toyota", "Consumer Cyclical");

        var provider = CreateProvider();
        var load = await provider.TryLoadStoredMetadataAsync("7203-T");

        Assert.False(load.ReadFailed);
        Assert.Equal("New Canonical Toyota", load.Meta.ShortName);
        Assert.Equal("Consumer Cyclical", load.Meta.Sector);
    }

    [Fact]
    public async Task SaveStrategyMetadataAsync_MigratesLegacyDotMetadataAndDeletesDotFileOnlyAfterCommit()
    {
        string legacyDotPath = Path.Combine(_metadataDir, "7203.T.meta.parquet");
        string canonicalPath = Path.Combine(_metadataDir, "7203-T.meta.parquet");
        WriteRawMetadataParquet(legacyDotPath, "Toyota Motor", "Consumer Cyclical", tag: "core");

        var provider = CreateProvider();
        await provider.SaveStrategyMetadataAsync("7203-T", 2500m, 3000m, 2300m, null, null, null, "memo", reminder: "watch earnings");

        Assert.True(File.Exists(canonicalPath));
        Assert.False(File.Exists(legacyDotPath));

        provider.InvalidateMetadataCache("7203-T");
        var reloaded = await provider.TryLoadStoredMetadataAsync("7203-T");
        Assert.Equal("Toyota Motor", reloaded.Meta.ShortName);
        Assert.Equal("Consumer Cyclical", reloaded.Meta.Sector);
        Assert.Equal("core", reloaded.Meta.Tag);
        Assert.Equal("memo", reloaded.Meta.Notes);
        Assert.Equal("watch earnings", reloaded.Meta.Reminder);
        Assert.Equal(2500m, reloaded.Meta.Long);
    }

    [Fact]
    public async Task SaveMetadataAsync_UnsafeDotSymbol_LeavesExistingLegacyDotFileUntouched()
    {
        string legacyDotPath = Path.Combine(_metadataDir, "victim.meta.parquet");
        WriteRawMetadataParquet(legacyDotPath, "Victim", "Tech");
        byte[] before = await File.ReadAllBytesAsync(legacyDotPath);

        var provider = CreateProvider();
        await provider.SaveMetadataAsync("victim.", TickerMetadata.Unknown with { ShortName = "Overwrite" });

        Assert.True(File.Exists(legacyDotPath));
        Assert.Equal(before, await File.ReadAllBytesAsync(legacyDotPath));
    }

    [Fact]
    public void UserStrategyMetadataRepository_UnifiesDotAndHyphenKeysAndSignalsJson()
    {
        UserStrategyMetadataRepository.SignalBundlesDirectory = _metadataDir;
        var repo = UserStrategyMetadataRepository.Instance;
        string baseId = "TEST_CANON_" + Guid.NewGuid().ToString("N")[..8];
        string dotted = baseId + ".T";
        string canonical = baseId + "-T";

        repo.SaveStrategy(dotted, 100m, 120m, 90m, null, null, null, "canon note", reminder: "canon rem");
        var fetched = repo.GetStrategy(canonical);
        Assert.NotNull(fetched);
        Assert.Equal(100m, fetched!.Long);
        Assert.Equal("canon note", fetched.Notes);
        Assert.Equal("canon rem", fetched.Reminder);

        // Legacy dotted signals file is readable via canonical key
        string legacySignalsPath = Path.Combine(_metadataDir, dotted + ".signals.json");
        File.WriteAllText(legacySignalsPath, "[]");
        var bundles = repo.GetSignalBundles(canonical);
        Assert.Empty(bundles);

        repo.SaveSignalBundles(dotted, new[] { new BundledSignalCondition { Name = "B1" } });
        Assert.Single(repo.GetSignalBundles(canonical));
    }

    [Fact]
    public async Task RlLocalSourceFiles_CapturesLegacyDotMetadataAndSatisfiesRlSourceSnapshotIdentity()
    {
        const int Bars = 1_278;
        string tree = Path.Combine(_root, "RlTree");
        RlSourceFixture.WriteLocalSymbol(tree, "7203-T", RlSourceFixture.FirstDay, Bars);
        string rlDaily = Path.Combine(tree, "Daily");
        string rlMeta = Path.Combine(tree, "Metadata");
        string canonicalMeta = Path.Combine(rlMeta, "7203-T.meta.parquet");
        string legacyDotMeta = Path.Combine(rlMeta, "7203.T.meta.parquet");
        File.Move(canonicalMeta, legacyDotMeta);

        string snapshotDir = Path.Combine(_root, "RlSnapshot");
        var job = new RlTrainingJob("7203-T", RlSourceFixture.FirstDay, RlSourceFixture.FirstDay.AddDays(Bars), new BacktestConfiguration(), null, true);

        var prepared = await RlLocalSnapshotFactory.PrepareAsync(job, snapshotDir, RlSourceFixture.Limits, CancellationToken.None, new RlLocalSourceFolders(rlDaily, rlMeta));

        Assert.Equal(Bars, prepared.Bars.Length);
        Assert.Equal("Metadata/7203-T.meta.parquet", prepared.Manifest.MetadataPathIdentity);
        Assert.Equal(ContentHash.OfFile(legacyDotMeta), ContentHash.OfFile(Path.Combine(snapshotDir, RlFiles.MetadataParquet)));
    }

    [Theory]
    [InlineData("victim.")]
    [InlineData("CON.T")]
    public async Task MasterTickerList_VerifyBeforeCanonicalize_RejectsTrailingDotAndReservedDotStems(string unsafeSymbol)
    {
        string tickerListPath = Path.Combine(_root, "tickers.json");
        await File.WriteAllTextAsync(tickerListPath, $"[\"MSFT\", \"{unsafeSymbol}\", \"7203.T\"]");
        var provider = new ParquetMarketDataProvider(
            _db,
            new Mock<IPythonService>().Object,
            Options.Create(new MarketDataSettings
            {
                DailyDataPath = _dailyDir,
                MetadataPath = _metadataDir,
                TickerListPath = tickerListPath
            }),
            NullLogger<ParquetMarketDataProvider>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(() => provider.AddTickerAsync(unsafeSymbol));
        await provider.AddTickersAsync(new[] { unsafeSymbol, "6758.T" });

        var registered = await provider.GetRegisteredTickersAsync();
        Assert.Contains("MSFT", registered);
        Assert.Contains("7203-T", registered);
        Assert.Contains("6758-T", registered);
        Assert.DoesNotContain("VICTIM-", registered);
        Assert.DoesNotContain("CON-T", registered);
    }

    [Theory]
    [InlineData("victim.")]
    [InlineData("CON.T")]
    public void UserStrategyMetadataRepository_RejectsUnsafeSignalBundleKeysWithoutWritingFile(string unsafeSymbol)
    {
        UserStrategyMetadataRepository.SignalBundlesDirectory = _metadataDir;
        var repo = UserStrategyMetadataRepository.Instance;

        repo.SaveSignalBundles(unsafeSymbol, new[] { new BundledSignalCondition { Name = "Unsafe" } });
        Assert.Empty(repo.GetSignalBundles(unsafeSymbol));
        Assert.Empty(Directory.GetFiles(_metadataDir, "*.signals.json"));
    }

    [Theory]
    [InlineData("victim.")]
    [InlineData("CON.T")]
    public async Task UserStrategyMetadataRepository_RejectsUnsafeStrategyKeysWithoutCachingOrNotifying(string unsafeSymbol)
    {
        var repo = UserStrategyMetadataRepository.Instance;
        int notified = 0;
        void Handler(string _) => notified++;
        repo.StrategyChanged += Handler;
        try
        {
            repo.SaveStrategy(unsafeSymbol, 100m, 110m, 90m, "bad");
            await repo.SetNotesAsync(unsafeSymbol, "bad notes");
            repo.RegisterLoadedStrategy(unsafeSymbol, 100m, null, null, "bad");

            Assert.Equal(0, notified);
            Assert.Null(repo.GetCachedStrategy(unsafeSymbol));
            Assert.Null(repo.GetStrategy(unsafeSymbol));
            Assert.Null(await repo.GetStrategyAsync(unsafeSymbol));
        }
        finally
        {
            repo.StrategyChanged -= Handler;
        }
    }
}
