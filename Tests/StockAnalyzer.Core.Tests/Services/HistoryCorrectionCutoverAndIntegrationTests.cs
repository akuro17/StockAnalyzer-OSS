#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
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
public sealed class HistoryCorrectionCutoverAndIntegrationTests : IDisposable
{
    private readonly string _root;

    public HistoryCorrectionCutoverAndIntegrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sa_cutover_h02c_" + Guid.NewGuid().ToString("N"));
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

    private static StorageBrokerOptions CreateOptions(string dataRoot, string brokerRoot, string? endpoint = null, bool enabled = true) =>
        new()
        {
            Enabled = enabled,
            EndpointName = endpoint ?? $"sa_test_h02c_{Guid.NewGuid():N}",
            ManagedDataRoot = dataRoot,
            BrokerStorageRoot = brokerRoot,
            LogicalRootId = "h02c-root",
            ArchiveMaxBytes = StorageBrokerOptions.DefaultArchiveMaxBytes,
            ConsentChallengeTtlSeconds = 120,
        };

    private static MarketDataSettings CreateMarketSettings(string dataRoot) =>
        new()
        {
            DailyDataPath = Path.Combine(dataRoot, "Daily"),
            WeeklyDataPath = Path.Combine(dataRoot, "Weekly"),
            MonthlyDataPath = Path.Combine(dataRoot, "Monthly"),
            MetadataPath = Path.Combine(dataRoot, "Metadata"),
            TickerListPath = Path.Combine(dataRoot, "tickers.json"),
        };

    private static string ComputeSha256(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [Fact]
    public async Task OhlcQuarantineStore_SkipsManifestMutation_InManagedMode()
    {
        string managedData = Path.Combine(_root, "QuarantineManagedData");
        string brokerRoot = Path.Combine(_root, "QuarantineBroker");
        string dailyDir = Path.Combine(managedData, "Daily");
        Directory.CreateDirectory(dailyDir);

        // Seed an invalid bar (negative close and volume) so evaluation detects a quarantine condition.
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "1719-T",
            (new DateTime(2024, 1, 2), 100m, 105m, 95m, -5m, -100L));

        using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        MarketDataSettings settings = CreateMarketSettings(managedData);
        StorageBrokerOptions managedOpts = CreateOptions(managedData, brokerRoot, enabled: true);

        var managedStore = new OhlcQuarantineStore(
            dbManager,
            Options.Create(settings),
            brokerOptions: Options.Create(managedOpts),
            authorityDetector: new StorageAuthorityDetector());

        // Managed mode must not create or mutate ohlc_quarantine.json directly via ReconcileSymbolAsync or EvaluateSymbolAsync.
        await managedStore.ReconcileSymbolAsync("1719-T");
        Assert.False(File.Exists(managedStore.ManifestPath));

        // Unmigrated store still records the manifest normally, and subsequent managed EvaluateSymbolAsync preserves existing manifest without mutation.
        StorageBrokerOptions unmigratedOpts = CreateOptions(managedData, string.Empty, enabled: false);
        var unmigratedStore = new OhlcQuarantineStore(
            dbManager,
            Options.Create(settings),
            brokerOptions: Options.Create(unmigratedOpts),
            authorityDetector: new StorageAuthorityDetector());

        await unmigratedStore.ReconcileSymbolAsync("1719-T");
        Assert.True(File.Exists(unmigratedStore.ManifestPath));
        byte[] manifestBefore = File.ReadAllBytes(managedStore.ManifestPath);

        OhlcQuarantineStatus managedStatus = await managedStore.EvaluateSymbolAsync("1719-T");
        Assert.True(managedStatus.IsQuarantined);
        Assert.Equal(manifestBefore, File.ReadAllBytes(managedStore.ManifestPath));
    }

    [Fact]
    public async Task Writers_RouteViaBrokerOverIpc_AndFailClosedWhenBrokerUnavailable()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string managedData = Path.Combine(_root, "LiveManaged");
        string brokerRoot = Path.Combine(_root, "LiveBroker");
        string dailyDir = Path.Combine(managedData, "Daily");
        Directory.CreateDirectory(dailyDir);

        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "AAPL",
            (new DateTime(2024, 1, 2), 100m, 105m, 98m, 103m, 1000L),
            (new DateTime(2024, 1, 3), 103m, 108m, 101m, 106m, 1100L),
            (new DateTime(2024, 1, 4), 106m, 110m, 104m, 109m, 1200L));
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "MSFT",
            (new DateTime(2024, 1, 2), 200m, 205m, 198m, 204m, 2000L),
            (new DateTime(2024, 1, 3), 204m, 209m, 202m, 207m, 2100L));

        StorageBrokerOptions opts = CreateOptions(managedData, brokerRoot, enabled: true);
        using var engine = new StorageBrokerEngine(opts);
        await engine.InitializeAndRecoverAsync();

        var mediumCaller = new BrokerCallerContext(true, false, "S-1-5-21-1-1001", "user", 1234);
        using var server = new StorageBrokerIpcServer(engine, opts.EndpointName, new FixedSecurityAdapter(mediumCaller));
        server.Start();

        try
        {
            MarketDataSettings settings = CreateMarketSettings(managedData);
            var readOnlyStorage = new DataStorageState(new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, managedData, "managed-ro"));
            using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
            var detector = new StorageAuthorityDetector();
            var liveClient = new LocalIpcStorageBrokerClient(Options.Create(opts));
            var quarantineStore = new OhlcQuarantineStore(dbManager, Options.Create(settings), readOnlyStorage, brokerOptions: Options.Create(opts), authorityDetector: detector);
            var tfGenerator = new TimeFrameParquetGenerator(
                dbManager,
                Options.Create(settings),
                NullLogger<TimeFrameParquetGenerator>.Instance,
                quarantineStore,
                Options.Create(opts),
                detector,
                liveClient);
            var provider = new ParquetMarketDataProvider(
                dbManager,
                null!,
                Options.Create(settings),
                NullLogger<ParquetMarketDataProvider>.Instance,
                readOnlyStorage,
                quarantineStore: quarantineStore,
                brokerOptions: Options.Create(opts),
                authorityDetector: detector,
                storageBrokerClient: liveClient);
            var registry = new UserSeriesRegistry(Path.Combine(managedData, PathDiscovery.ConfigFolderName, UserSeriesRegistry.FileName));
            var userService = new UserSeriesImportService(
                provider,
                tfGenerator,
                new UserSeriesMergeEngine(),
                new UserSeriesImportParser(),
                registry,
                dbManager,
                Options.Create(settings),
                dataStorageState: readOnlyStorage,
                quarantineStore: quarantineStore,
                brokerOptions: Options.Create(opts),
                authorityDetector: detector,
                storageBrokerClient: liveClient);

            // 1. TimeFrameParquetGenerator single-symbol GenerateAsync routes via Class B IPC even with read-only GUI storage state.
            int genRc = await tfGenerator.GenerateAsync("MSFT");
            Assert.Equal(0, genRc);
            Assert.True(File.Exists(Path.Combine(managedData, "Weekly", "MSFT.parquet")));
            Assert.True(File.Exists(Path.Combine(managedData, "Monthly", "MSFT.parquet")));
            long genAfterTf = engine.GetSnapshotInfo().Generation;
            Assert.Equal(2L, genAfterTf);

            // 2. ParquetMarketDataProvider.DeleteTickerDataFromDateAsync routes via Class B VendorDelete IPC.
            await provider.DeleteTickerDataFromDateAsync("AAPL", new DateTime(2024, 1, 4));
            var reader = new HistorySourceReader(Options.Create(settings), dbManager: dbManager);
            HistorySourceLoadResult afterDelete = await reader.LoadDailySnapshotAsync("AAPL");
            Assert.Equal(HistorySourceLoadStatus.Loaded, afterDelete.Status);
            Assert.Equal(2, afterDelete.Snapshot!.Rows.Count);
            Assert.True(File.Exists(Path.Combine(managedData, "Weekly", "AAPL.parquet")));
            Assert.Equal(3L, engine.GetSnapshotInfo().Generation);

            // 3. UserSeriesImportService Import + Metadata + Delete routes via broker Class B IPC and preserves USR- protection.
            var importReq = new UserSeriesImportRequest
            {
                SymbolInput = "BETA",
                Mode = UserSeriesImportMode.NewSeries,
                Bars = new[]
                {
                    new CandleData(new DateTime(2024, 2, 1), 10m, 12m, 9m, 11m, 100L),
                    new CandleData(new DateTime(2024, 2, 2), 11m, 13m, 10m, 12m, 150L),
                },
                Metadata = new UserSeriesMetadataInput { ShortName = "Beta Series", Sector = "Custom" },
            };
            UserSeriesImportResult importRes = await userService.ImportAsync(importReq);
            Assert.Equal(UserSeriesImportStatus.Succeeded, importRes.Status);
            Assert.Equal("USR-BETA", importRes.Symbol);
            Assert.True(File.Exists(Path.Combine(dailyDir, "USR-BETA.parquet")));
            Assert.True(File.Exists(Path.Combine(managedData, "Weekly", "USR-BETA.parquet")));
            Assert.Single(await registry.GetEntriesAsync());

            UserSeriesMetadataSaveResult metaRes = await userService.SaveMetadataAsync(
                "USR-BETA",
                new UserSeriesMetadataInput { Sector = "Macro" });
            Assert.True(metaRes.Succeeded);
            MetadataDiskLoad loadedMeta = await provider.TryLoadStoredMetadataAsync("USR-BETA");
            Assert.Equal("Macro", loadedMeta.Meta.Sector);

            // VendorDelete on imported user series is rejected by broker guard.
            StorageBrokerTransactionResult vendorProtected = await engine.ExecuteClassBOperationAsync(
                new StorageBrokerClassBRequest(
                    StorageBrokerOperationKind.VendorDelete,
                    opts.LogicalRootId,
                    "USR-BETA",
                    "tx_vendor_blocked",
                    DeleteCutoffDate: new DateTime(2024, 2, 2)),
                mediumCaller);
            Assert.False(vendorProtected.Success);
            Assert.Equal(StorageBrokerErrorCode.ProtectedUserSeries, vendorProtected.ErrorCode);

            // DeleteSeriesAsync removes USR-BETA cleanly via broker.
            UserSeriesDeleteResult delRes = await userService.DeleteSeriesAsync("USR-BETA");
            Assert.Equal(UserSeriesDeleteStatus.Deleted, delRes.Status);
            Assert.False(File.Exists(Path.Combine(dailyDir, "USR-BETA.parquet")));
            Assert.Empty(await registry.GetEntriesAsync());

            // 4. Fail closed when broker IPC is unreachable (marker present -> ManagedUnavailable, never downgrades).
            StorageBrokerOptions deadOpts = CreateOptions(managedData, brokerRoot, endpoint: $"dead_{Guid.NewGuid():N}", enabled: false);
            deadOpts.ConnectTimeoutMs = 300;
            var deadClient = new LocalIpcStorageBrokerClient(Options.Create(deadOpts));
            var deadProvider = new ParquetMarketDataProvider(
                dbManager,
                null!,
                Options.Create(settings),
                NullLogger<ParquetMarketDataProvider>.Instance,
                readOnlyStorage,
                quarantineStore: quarantineStore,
                brokerOptions: Options.Create(deadOpts),
                authorityDetector: detector,
                storageBrokerClient: deadClient);
            var deadTf = new TimeFrameParquetGenerator(
                dbManager,
                Options.Create(settings),
                NullLogger<TimeFrameParquetGenerator>.Instance,
                quarantineStore,
                Options.Create(deadOpts),
                detector,
                deadClient);
            var deadUserService = new UserSeriesImportService(
                deadProvider,
                deadTf,
                new UserSeriesMergeEngine(),
                new UserSeriesImportParser(),
                registry,
                dbManager,
                Options.Create(settings),
                dataStorageState: readOnlyStorage,
                quarantineStore: quarantineStore,
                brokerOptions: Options.Create(deadOpts),
                authorityDetector: detector,
                storageBrokerClient: deadClient);

            IOException unavailableDeleteEx = await Assert.ThrowsAsync<IOException>(() => deadProvider.DeleteTickerDataFromDateAsync("AAPL", new DateTime(2024, 1, 2)));
            Assert.Contains("AuthorityUnavailable", unavailableDeleteEx.Message, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(0, await deadTf.GenerateAsync("MSFT"));
            UserSeriesImportResult unavailableImport = await deadUserService.ImportAsync(importReq);
            Assert.Equal(UserSeriesImportStatus.Rejected, unavailableImport.Status);
            Assert.Contains(unavailableImport.Errors, e => e.Detail.Contains("AuthorityUnavailable", StringComparison.OrdinalIgnoreCase));

            await server.StopAsync();
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task ConcurrentWriters_ShareSingleBrokerAdmission_AndBumpGeneration()
    {
        string managedData = Path.Combine(_root, "ConcurrentData");
        string brokerRoot = Path.Combine(_root, "ConcurrentBroker");
        string dailyDir = Path.Combine(managedData, "Daily");
        Directory.CreateDirectory(dailyDir);

        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "NVDA",
            (new DateTime(2024, 1, 2), 100m, 105m, 95m, 102m, 1000L));

        StorageBrokerOptions opts = CreateOptions(managedData, brokerRoot);
        using var engine = new StorageBrokerEngine(opts);
        await engine.InitializeAndRecoverAsync();

        var mediumCaller = new BrokerCallerContext(true, false, "S-1-5-21-1-1001", "user", 5000);
        var highCaller = new BrokerCallerContext(true, true, "S-1-5-21-1-1001", "admin", 5001);

        var tcsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcsRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.BeforeTargetReplaceAsync = async (_, _) =>
        {
            tcsEntered.TrySetResult();
            await tcsRelease.Task;
        };

        using var readerDb = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var reader = new HistorySourceReader(Options.Create(CreateMarketSettings(managedData)), dbManager: readerDb);
        HistorySourceLoadResult snapLoad = await reader.LoadDailySnapshotAsync("NVDA");
        Assert.Equal(HistorySourceLoadStatus.Loaded, snapLoad.Status);
        StorageBrokerPreviewResult preview = await engine.PreviewHistoryCorrectionAsync(new StorageBrokerPreviewRequest(
            opts.LogicalRootId,
            "NVDA",
            snapLoad.Snapshot!.Sha256Digest,
            snapLoad.Snapshot.SchemaDigest,
            1L,
            new[] { new StorageBrokerPatchEntry(new DateOnly(2024, 1, 2), 8, null, null, null, 104m, null, "Manual") },
            "req-concurrent"));
        Assert.True(preview.Success);

        // Start Class B RegenerateTimeFrames and pause inside publication lock.
        Task<StorageBrokerTransactionResult> regenTask = engine.ExecuteClassBOperationAsync(
            new StorageBrokerClassBRequest(StorageBrokerOperationKind.RegenerateTimeFrames, opts.LogicalRootId, "NVDA", "tx_regen_hold"),
            mediumCaller);
        await tcsEntered.Task;

        // Concurrent HistoryCorrection commit returns Busy immediately without waiting or corrupting.
        StorageBrokerTransactionResult busyResult = await engine.CommitHistoryCorrectionAsync(
            new StorageBrokerCommitRequest(preview.PreviewId!, preview.PlanDigest!, "tx_commit_busy"),
            highCaller);
        Assert.False(busyResult.Success);
        Assert.Equal(StorageBrokerErrorCode.Busy, busyResult.ErrorCode);

        tcsRelease.SetResult();
        StorageBrokerTransactionResult regenDone = await regenTask;
        Assert.True(regenDone.Success);

        // After Class B commit bumped generation, stale HistoryCorrection commit detects SourceChanged!
        StorageBrokerTransactionResult staleCommit = await engine.CommitHistoryCorrectionAsync(
            new StorageBrokerCommitRequest(preview.PreviewId!, preview.PlanDigest!, "tx_commit_stale"),
            highCaller);
        Assert.False(staleCommit.Success);
        Assert.Equal(StorageBrokerErrorCode.SourceChanged, staleCommit.ErrorCode);
    }

    [Fact]
    public async Task ManagedRootMigrationService_CutoverLifecycle_ConflictDetection_AndRollbackSafety()
    {
        string sourceA = Path.Combine(_root, "SourceA");
        string sourceB = Path.Combine(_root, "SourceB");
        string shadowRoot = Path.Combine(_root, "ShadowRoot");
        string brokerRoot = Path.Combine(_root, "MigrationBroker");

        string dailyA = Path.Combine(sourceA, "Daily");
        string dailyB = Path.Combine(sourceB, "Daily");
        Directory.CreateDirectory(dailyA);
        Directory.CreateDirectory(dailyB);

        // Valid symbol + abnormal 1719-T style bar (negative close/volume) that must be preserved untouched.
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyA,
            "AAPL",
            (new DateTime(2024, 1, 2), 100m, 105m, 95m, 102m, 1000L));
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyA,
            "1719-T",
            (new DateTime(2024, 1, 2), 100m, 105m, 95m, -5m, -100L));
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyB,
            "AAPL",
            (new DateTime(2024, 1, 2), 100m, 105m, 95m, 102m, 1000L));
        File.Copy(Path.Combine(dailyA, "AAPL.parquet"), Path.Combine(dailyB, "AAPL.parquet"), overwrite: true);
        File.Copy(Path.Combine(dailyA, "1719-T.parquet"), Path.Combine(dailyB, "1719-T.parquet"), overwrite: true);

        using var dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var qStoreA = new OhlcQuarantineStore(dbManager, Options.Create(CreateMarketSettings(sourceA)));
        await qStoreA.ReconcileSymbolAsync("1719-T");
        var regA = new UserSeriesRegistry(Path.Combine(sourceA, PathDiscovery.ConfigFolderName, UserSeriesRegistry.FileName));
        await regA.SaveEntriesAsync(new[] { new UserSeriesRegistryEntry("USR-ONE", DateTime.UtcNow, DateTime.UtcNow, 1, new DateOnly(2024, 1, 2), new DateOnly(2024, 1, 2)) });

        var migration = new ManagedRootMigrationService();
        StorageBrokerOptions baseOpts = CreateOptions(shadowRoot, brokerRoot, enabled: false);

        // 1. Conflicting shared roots (SourceB lacks SourceA's quarantine & user registry) MUST be refused.
        MigrationOperationResult conflict = await migration.InventoryAndShadowCopyAsync(
            new[] { sourceA, sourceB }, shadowRoot, brokerRoot, baseOpts);
        Assert.False(conflict.Succeeded);
        Assert.Equal(MigrationState.Failed, conflict.State);

        // Sync manifests to SourceB so shared roots are consistent.
        var qStoreB = new OhlcQuarantineStore(dbManager, Options.Create(CreateMarketSettings(sourceB)));
        await qStoreB.ReconcileSymbolAsync("1719-T");
        var regB = new UserSeriesRegistry(Path.Combine(sourceB, PathDiscovery.ConfigFolderName, UserSeriesRegistry.FileName));
        await regB.SaveEntriesAsync(await regA.GetEntriesAsync());

        string badSourceHashBefore = ComputeSha256(Path.Combine(dailyA, "1719-T.parquet"));

        // 2. Clean Inventory -> ShadowCopy -> VerifiedShadow preserves invalid 1719-T without repair.
        string cleanShadow = Path.Combine(_root, "CleanShadow");
        string cleanBroker = Path.Combine(_root, "CleanBroker");
        MigrationOperationResult verifiedShadow = await migration.InventoryAndShadowCopyAsync(
            new[] { sourceA, sourceB }, cleanShadow, cleanBroker, CreateOptions(cleanShadow, cleanBroker, enabled: false));
        Assert.True(verifiedShadow.Succeeded, verifiedShadow.ErrorMessage);
        Assert.Equal(MigrationState.VerifiedShadow, verifiedShadow.State);
        Assert.NotNull(verifiedShadow.Report);
        Assert.Equal(2, verifiedShadow.Report!.DailyParquetCount);
        Assert.Equal(1, verifiedShadow.Report.QuarantineEntryCount);
        Assert.Equal(1, verifiedShadow.Report.UserSeriesCount);
        Assert.Equal(1, verifiedShadow.Report.PreservedAbnormalSymbolCount);
        Assert.Equal(badSourceHashBefore, ComputeSha256(Path.Combine(cleanShadow, "Daily", "1719-T.parquet")));

        // 3. Delta during CutoverFence is captured safely into shadow only.
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyA,
            "GOOG",
            (new DateTime(2024, 1, 2), 150m, 155m, 148m, 152m, 800L));
        File.Copy(Path.Combine(dailyA, "GOOG.parquet"), Path.Combine(dailyB, "GOOG.parquet"), overwrite: true);

        MigrationOperationResult verifiedDelta = await migration.FenceAndVerifyDeltaAsync(verifiedShadow.Session!);
        Assert.True(verifiedDelta.Succeeded, verifiedDelta.ErrorMessage);
        Assert.Equal(MigrationState.VerifiedDelta, verifiedDelta.State);
        Assert.Equal(3, verifiedDelta.Report!.DailyParquetCount);
        Assert.True(File.Exists(Path.Combine(cleanShadow, "Daily", "GOOG.parquet")));

        // 4. Switch -> RollbackSwitchAsync succeeds BEFORE any post-switch writes.
        MigrationOperationResult switched1 = await migration.SwitchAsync(verifiedDelta.Session!);
        Assert.True(switched1.Succeeded, switched1.ErrorMessage);
        Assert.Equal(MigrationState.Switched, switched1.State);
        Assert.True(File.Exists(StorageAuthorityDetector.ResolveMarkerPath(cleanShadow)));

        MigrationOperationResult rolledBack = await migration.RollbackSwitchAsync(switched1.Session!);
        Assert.True(rolledBack.Succeeded, rolledBack.ErrorMessage);
        Assert.Equal(MigrationState.RolledBack, rolledBack.State);
        Assert.False(File.Exists(StorageAuthorityDetector.ResolveMarkerPath(cleanShadow)));

        // 5. Re-Switch, perform a post-switch broker write, then verify RollbackSwitchAsync is REFUSED, and AcceptAsync succeeds.
        MigrationOperationResult switched2 = await migration.SwitchAsync(verifiedDelta.Session!);
        Assert.True(switched2.Succeeded, switched2.ErrorMessage);

        using (var postSwitchEngine = new StorageBrokerEngine(switched2.Session!.BrokerOptions))
        {
            await postSwitchEngine.InitializeAndRecoverAsync();
            StorageBrokerTransactionResult tx = await postSwitchEngine.ExecuteClassBOperationAsync(
                new StorageBrokerClassBRequest(StorageBrokerOperationKind.RegenerateTimeFrames, switched2.Session.BrokerOptions.LogicalRootId, "AAPL", "tx_post_switch_write"),
                new BrokerCallerContext(true, false, "S-1-5-21-1-1001", "user", 777));
            // Note: inspect named parameter match cleanly.
            Assert.True(tx.Success, tx.Message);
        }

        MigrationOperationResult rollbackBlocked = await migration.RollbackSwitchAsync(switched2.Session!);
        Assert.False(rollbackBlocked.Succeeded);
        Assert.Contains("post-switch writes", rollbackBlocked.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        MigrationOperationResult accepted = await migration.AcceptAsync(switched2.Session!);
        Assert.True(accepted.Succeeded, accepted.ErrorMessage);
        Assert.Equal(MigrationState.Accepted, accepted.State);
    }
}
