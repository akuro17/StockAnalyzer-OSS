#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.HistoryCorrection;
using StockAnalyzer.Core.Services.UserSeries;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.StorageBroker;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

[Collection("ChildProcess")]
public sealed class HistoryCorrectionRegenerationTests : IDisposable
{
    private readonly string _root;

    public HistoryCorrectionRegenerationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sa_regen_h05_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch { }
    }

    private sealed class FixedSecurityAdapter : IBrokerPipeSecurityAdapter
    {
        private readonly BrokerCallerContext _context;
        public FixedSecurityAdapter(BrokerCallerContext context) => _context = context;
        public BrokerCallerContext InspectClient(NamedPipeServerStream pipeServer) => _context;
    }

    private static MarketDataSettings CreateSettings(string dataRoot) =>
        new()
        {
            DailyDataPath = Path.Combine(dataRoot, "Daily"),
            WeeklyDataPath = Path.Combine(dataRoot, "Weekly"),
            MonthlyDataPath = Path.Combine(dataRoot, "Monthly"),
            MetadataPath = Path.Combine(dataRoot, "Metadata"),
            TickerListPath = Path.Combine(dataRoot, "tickers.json"),
        };

    private static StorageBrokerOptions CreateBrokerOptions(string dataRoot, string brokerRoot, bool enabled = true) =>
        new()
        {
            Enabled = enabled,
            EndpointName = $"sa_regen_broker_{Guid.NewGuid():N}",
            ManagedDataRoot = dataRoot,
            BrokerStorageRoot = brokerRoot,
            LogicalRootId = "h05-root",
        };

    private static string Sha256(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [Fact]
    public async Task Unmigrated_S5_CoversOneRowCrossYearBothOwners_NoManifestHeal_AndUntouchedD1()
    {
        string dataRoot = Path.Combine(_root, "Unmigrated");
        string dailyDir = Path.Combine(dataRoot, "Daily");
        string metaDir = Path.Combine(dataRoot, "Metadata");
        string configDir = Path.Combine(dataRoot, PathDiscovery.ConfigFolderName);
        Directory.CreateDirectory(dailyDir);
        Directory.CreateDirectory(metaDir);
        Directory.CreateDirectory(configDir);

        // 1. One-row series + cross-week/month/year Vendor series + registered UserOwned series.
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "SINGLE",
            (new DateTime(2024, 1, 2), 10m, 12m, 9m, 11m, 100L));

        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "CROSSYR",
            (new DateTime(2024, 12, 30), 100m, 104m, 98m, 102m, 500L),
            (new DateTime(2024, 12, 31), 102m, 106m, 101m, 105m, 600L),
            (new DateTime(2025, 1, 2), 105m, 108m, 103m, 107m, 700L),
            (new DateTime(2025, 1, 3), 107m, 110m, 106m, 109m, 800L));

        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "USR-GAMMA",
            (new DateTime(2024, 2, 1), 20m, 22m, 19m, 21m, 300L),
            (new DateTime(2024, 2, 2), 21m, 24m, 20m, 23m, 400L));

        // Reserved prefix NOT in registry -> BlockedOwnership.
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "USR-ORPHAN",
            (new DateTime(2024, 2, 1), 30m, 32m, 29m, 31m, 100L));

        var registry = new UserSeriesRegistry(Path.Combine(configDir, UserSeriesRegistry.FileName));
        await registry.SaveEntriesAsync(new[]
        {
            new UserSeriesRegistryEntry("USR-GAMMA", DateTime.UtcNow, DateTime.UtcNow, 2, new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 2)),
        });

        string tickersFile = Path.Combine(dataRoot, "tickers.json");
        await File.WriteAllTextAsync(tickersFile, "[]", Encoding.UTF8);

        MarketDataSettings settings = CreateSettings(dataRoot);
        using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var reader = new HistorySourceReader(Options.Create(settings), dbManager: dbManager);
        var qStore = new OhlcQuarantineStore(dbManager, Options.Create(settings));
        var tfGen = new TimeFrameParquetGenerator(dbManager, Options.Create(settings), NullLogger<TimeFrameParquetGenerator>.Instance, qStore);
        var service = new HistoryTimeFrameRegenerationService(
            reader, tfGen, Options.Create(settings), registry, new UserSeriesGuard(registry), qStore);

        Assert.True(service.HasSupportedWriteAuthority());

        string crossD1Before = Sha256(Path.Combine(dailyDir, "CROSSYR.parquet"));
        string regBefore = Sha256(registry.FilePath);
        string tickersBefore = Sha256(tickersFile);

        HistoryRegenerationResult singleRes = await service.RegenerateAsync("SINGLE");
        Assert.True(singleRes.Succeeded, singleRes.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(dataRoot, "Weekly", "SINGLE.parquet")));
        Assert.True(File.Exists(Path.Combine(dataRoot, "Monthly", "SINGLE.parquet")));

        HistoryRegenerationResult crossRes = await service.RegenerateAsync("CROSSYR");
        Assert.True(crossRes.Succeeded, crossRes.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(dataRoot, "Weekly", "CROSSYR.parquet")));
        Assert.True(File.Exists(Path.Combine(dataRoot, "Monthly", "CROSSYR.parquet")));

        // UserOwned series is allowed.
        HistoryRegenerationResult userRes = await service.RegenerateAsync("USR-GAMMA");
        Assert.True(userRes.Succeeded, userRes.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(dataRoot, "Weekly", "USR-GAMMA.parquet")));
        Assert.True(File.Exists(Path.Combine(dataRoot, "Monthly", "USR-GAMMA.parquet")));

        // Unregistered reserved symbol is rejected.
        HistoryRegenerationResult orphanRes = await service.RegenerateAsync("USR-ORPHAN");
        Assert.False(orphanRes.Succeeded);
        Assert.Equal(HistoryRegenerationStatus.BlockedOwnership, orphanRes.Status);

        // Digest mismatch is rejected as SourceChanged.
        HistoryRegenerationResult staleDigest = await service.RegenerateAsync("CROSSYR", "0000_stale_digest");
        Assert.False(staleDigest.Succeeded);
        Assert.Equal(HistoryRegenerationStatus.SourceChanged, staleDigest.Status);

        // Unaffected files stay byte-identical.
        Assert.Equal(crossD1Before, Sha256(Path.Combine(dailyDir, "CROSSYR.parquet")));
        Assert.Equal(regBefore, Sha256(registry.FilePath));
        Assert.Equal(tickersBefore, Sha256(tickersFile));

        // Stale quarantine manifest entry (even with mismatched file fingerprint) MUST NOT self-heal and MUST block regeneration.
        await qStore.RecordQuarantineAsync(new OhlcQuarantineEntry(
            "CROSSYR", 123, 456, 1, 0, "2024-12-30", new[] { "NonPositivePrice" }, DateTimeOffset.UtcNow));
        string manifestBefore = Sha256(qStore.ManifestPath);

        HistoryRegenerationResult quarantined = await service.RegenerateAsync("CROSSYR");
        Assert.False(quarantined.Succeeded);
        Assert.Equal(HistoryRegenerationStatus.QuarantineBlocked, quarantined.Status);
        Assert.Equal(manifestBefore, Sha256(qStore.ManifestPath));

        // Missing or unquarantined invalid D1 returns EmptyOrInvalidSource.
        HistoryRegenerationResult missingRes = await service.RegenerateAsync("NOSUCH");
        Assert.False(missingRes.Succeeded);
        Assert.Equal(HistoryRegenerationStatus.EmptyOrInvalidSource, missingRes.Status);

        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "BADBAR",
            (new DateTime(2024, 1, 2), 100m, 105m, 95m, -5m, -100L));
        HistoryRegenerationResult invalidRes = await service.RegenerateAsync("BADBAR");
        Assert.False(invalidRes.Succeeded);
        Assert.Equal(HistoryRegenerationStatus.EmptyOrInvalidSource, invalidRes.Status);
        Assert.False(File.Exists(Path.Combine(dataRoot, "Weekly", "BADBAR.parquet")));
    }

    [Fact]
    public async Task Unmigrated_RollbackAfterFirstDestinationAndPriorAbsence_LeavesNeitherFile()
    {
        string dataRoot = Path.Combine(_root, "DirectRollback");
        string dailyDir = Path.Combine(dataRoot, "Daily");
        Directory.CreateDirectory(dailyDir);

        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "RBABS",
            (new DateTime(2024, 1, 2), 10m, 12m, 9m, 11m, 100L),
            (new DateTime(2024, 1, 3), 11m, 13m, 10m, 12m, 100L));

        MarketDataSettings settings = CreateSettings(dataRoot);
        using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var reader = new HistorySourceReader(Options.Create(settings), dbManager: dbManager);
        var tfGen = new TimeFrameParquetGenerator(dbManager, Options.Create(settings));
        tfGen.BeforeMonthlyReplaceForTest = () => Task.FromException(new IOException("Simulated failure after W1 replace"));

        var service = new HistoryTimeFrameRegenerationService(reader, tfGen, Options.Create(settings));
        HistoryRegenerationResult failResult = await service.RegenerateAsync("RBABS");
        Assert.False(failResult.Succeeded);
        Assert.Equal(HistoryRegenerationStatus.GenerationFailed, failResult.Status);

        // Prior absence MUST be restored cleanly: neither W1 nor MN1 exists.
        Assert.False(File.Exists(Path.Combine(dataRoot, "Weekly", "RBABS.parquet")));
        Assert.False(File.Exists(Path.Combine(dataRoot, "Monthly", "RBABS.parquet")));
    }

    [Fact]
    public async Task ManagedBroker_S5_EnforcesQuarantineNoHeal_UserOwned_Rollback_AndFailClosed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string dataRoot = Path.Combine(_root, "ManagedData");
        string brokerRoot = Path.Combine(_root, "ManagedBroker");
        string dailyDir = Path.Combine(dataRoot, "Daily");
        string configDir = Path.Combine(dataRoot, PathDiscovery.ConfigFolderName);
        Directory.CreateDirectory(dailyDir);
        Directory.CreateDirectory(configDir);

        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "AAPL",
            (new DateTime(2024, 1, 2), 100m, 105m, 95m, 102m, 1000L),
            (new DateTime(2024, 1, 8), 102m, 108m, 101m, 106m, 1200L));
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "USR-DELTA",
            (new DateTime(2024, 1, 2), 50m, 55m, 48m, 52m, 400L));

        var registry = new UserSeriesRegistry(Path.Combine(configDir, UserSeriesRegistry.FileName));
        await registry.SaveEntriesAsync(new[]
        {
            new UserSeriesRegistryEntry("USR-DELTA", DateTime.UtcNow, DateTime.UtcNow, 1, new DateOnly(2024, 1, 2), new DateOnly(2024, 1, 2)),
        });

        StorageBrokerOptions opts = CreateBrokerOptions(dataRoot, brokerRoot);
        using var engine = new StorageBrokerEngine(opts);
        await engine.InitializeAndRecoverAsync();

        var caller = new BrokerCallerContext(true, false, "S-1-5-21-1-1001", "user", 1111);
        using var server = new StorageBrokerIpcServer(engine, opts.EndpointName, new FixedSecurityAdapter(caller));
        server.Start();

        try
        {
            MarketDataSettings settings = CreateSettings(dataRoot);
            using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
            var reader = new HistorySourceReader(Options.Create(settings), dbManager: dbManager);
            var detector = new StorageAuthorityDetector();
            var roState = new DataStorageState(new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, dataRoot, "ro"));
            var qStore = new OhlcQuarantineStore(dbManager, Options.Create(settings), roState, brokerOptions: Options.Create(opts), authorityDetector: detector);
            var client = new LocalIpcStorageBrokerClient(Options.Create(opts));
            var tfGen = new TimeFrameParquetGenerator(dbManager, Options.Create(settings), NullLogger<TimeFrameParquetGenerator>.Instance, qStore, Options.Create(opts), detector, client);
            var service = new HistoryTimeFrameRegenerationService(
                reader, tfGen, Options.Create(settings), registry, new UserSeriesGuard(registry), qStore, roState, Options.Create(opts), detector, client);

            // 1. Mid-publish failure after W1 replacement (prior absence) rolls back cleanly so neither W1 nor MN1 exists.
            engine.BeforeTargetReplaceAsync = (idx, _) =>
                idx == 1 ? Task.FromException(new IOException("Simulated MN1 fail")) : Task.CompletedTask;

            HistoryRegenerationResult rolledBack = await service.RegenerateAsync("AAPL");
            Assert.False(rolledBack.Succeeded);
            Assert.False(File.Exists(Path.Combine(dataRoot, "Weekly", "AAPL.parquet")));
            Assert.False(File.Exists(Path.Combine(dataRoot, "Monthly", "AAPL.parquet")));

            // 2. Clean regeneration succeeds for both Vendor and UserOwned symbols.
            engine.BeforeTargetReplaceAsync = null;
            HistoryRegenerationResult vendorOk = await service.RegenerateAsync("AAPL");
            Assert.True(vendorOk.Succeeded, vendorOk.ErrorMessage);
            Assert.True(File.Exists(Path.Combine(dataRoot, "Weekly", "AAPL.parquet")));
            Assert.True(File.Exists(Path.Combine(dataRoot, "Monthly", "AAPL.parquet")));

            HistoryRegenerationResult userOk = await service.RegenerateAsync("USR-DELTA");
            Assert.True(userOk.Succeeded, userOk.ErrorMessage);
            Assert.True(File.Exists(Path.Combine(dataRoot, "Weekly", "USR-DELTA.parquet")));
            Assert.True(File.Exists(Path.Combine(dataRoot, "Monthly", "USR-DELTA.parquet")));

            // 3. ManagedUnavailable fails closed (unconfigured authority disables HasSupportedWriteAuthority, unreachable IPC returns AuthorityUnavailable).
            await server.StopAsync();
            var unconfiguredService = new HistoryTimeFrameRegenerationService(
                reader, tfGen, Options.Create(settings), registry, new UserSeriesGuard(registry), qStore, roState, Options.Create(new StorageBrokerOptions()), detector, storageBrokerClient: null);
            Assert.False(unconfiguredService.HasSupportedWriteAuthority());

            StorageBrokerOptions deadOpts = CreateBrokerOptions(dataRoot, brokerRoot, enabled: false);
            deadOpts.ConnectTimeoutMs = 300;
            var deadClient = new LocalIpcStorageBrokerClient(Options.Create(deadOpts));
            var deadService = new HistoryTimeFrameRegenerationService(
                reader, tfGen, Options.Create(settings), registry, new UserSeriesGuard(registry), qStore, roState, Options.Create(deadOpts), detector, deadClient);
            HistoryRegenerationResult unavail = await deadService.RegenerateAsync("AAPL");
            Assert.False(unavail.Succeeded);
            Assert.Equal(HistoryRegenerationStatus.AuthorityUnavailable, unavail.Status);
        }
        finally
        {
            await server.StopAsync();
        }
    }
}
