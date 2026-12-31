#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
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
public sealed class HistoryCorrectionBrokerTests : IDisposable
{
    private readonly string _root;
    private readonly string _managedDataRoot;
    private readonly string _brokerRoot;

    public HistoryCorrectionBrokerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sa_broker_h02b_" + Guid.NewGuid().ToString("N"));
        _managedDataRoot = Path.Combine(_root, "DataRoot");
        _brokerRoot = Path.Combine(_root, "BrokerRoot");
        Directory.CreateDirectory(_managedDataRoot);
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

    private StorageBrokerOptions CreateOptions(string? endpoint = null, long archiveMaxBytes = StorageBrokerOptions.DefaultArchiveMaxBytes) =>
        new()
        {
            Enabled = true,
            EndpointName = endpoint ?? $"sa_test_broker_{Guid.NewGuid():N}",
            ManagedDataRoot = _managedDataRoot,
            BrokerStorageRoot = _brokerRoot,
            LogicalRootId = "isolated-root-1",
            ArchiveMaxBytes = archiveMaxBytes,
            ConsentChallengeTtlSeconds = 120,
        };

    private static string ComputeSha256(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private sealed class FixedSecurityAdapter : IBrokerPipeSecurityAdapter
    {
        private readonly BrokerCallerContext _context;
        public FixedSecurityAdapter(BrokerCallerContext context) => _context = context;
        public BrokerCallerContext InspectClient(NamedPipeServerStream pipeServer) => _context;
    }

    [Fact]
    public void VolumeGuard_RejectsNestedBrokerRootAndCrossVolume()
    {
        var nested = new StorageBrokerOptions
        {
            ManagedDataRoot = _managedDataRoot,
            BrokerStorageRoot = Path.Combine(_managedDataRoot, "BrokerInsideData"),
        };
        Assert.Throws<InvalidOperationException>(() => StorageBrokerVolumeGuard.ValidateAndInitialize(nested, ensureDirectories: false));

        if (OperatingSystem.IsWindows())
        {
            string? currentRoot = Path.GetPathRoot(_managedDataRoot);
            string otherDrive = string.Equals(currentRoot, "C:\\", StringComparison.OrdinalIgnoreCase) ? "D:\\" : "C:\\";
            var crossVolume = new StorageBrokerOptions
            {
                ManagedDataRoot = _managedDataRoot,
                BrokerStorageRoot = Path.Combine(otherDrive, "sa_cross_vol_broker"),
            };
            Assert.Throws<InvalidOperationException>(() => StorageBrokerVolumeGuard.ValidateAndInitialize(crossVolume, ensureDirectories: false));
        }

        StorageBrokerVolumeGuard valid = StorageBrokerVolumeGuard.ValidateAndInitialize(CreateOptions(), ensureDirectories: true);
        Assert.True(Directory.Exists(valid.StagingRoot));
        Assert.True(Directory.Exists(valid.JournalRoot));
        Assert.True(Directory.Exists(valid.ArchiveRoot));
        Assert.True(Directory.Exists(valid.AuditRoot));
        Assert.False(Directory.Exists(Path.Combine(_managedDataRoot, "staging")));
        Assert.False(Directory.Exists(Path.Combine(_managedDataRoot, "archive")));
    }

    [Fact]
    public async Task AuthorityDetector_DetectsMarkerAndReadOnly_NeverDowngradesToUnmigrated()
    {
        var detector = new StorageAuthorityDetector();
        var disabledOptions = new StorageBrokerOptions { Enabled = false, EndpointName = StorageBrokerOptions.DefaultEndpointName };

        // Fresh unmigrated root -> Unmigrated, online History save disabled.
        StorageAuthorityDetection unmigrated = detector.Detect(_managedDataRoot, disabledOptions);
        Assert.Equal(StorageAuthorityMode.Unmigrated, unmigrated.Mode);
        Assert.False(StorageAuthorityDetector.CanUseOnlineHistoryCorrectionSave(unmigrated));

        // Once broker writes authority marker, flipping Enabled=false MUST NOT downgrade to Unmigrated.
        StorageBrokerVolumeGuard.WriteManagedAuthorityMarker(_managedDataRoot, CreateOptions(), DateTimeOffset.UtcNow);
        StorageAuthorityDetection marked = detector.Detect(_managedDataRoot, disabledOptions);
        Assert.True(marked.MarkerPresent);
        Assert.NotEqual(StorageAuthorityMode.Unmigrated, marked.Mode);

        // Corrupt marker -> ManagedUnavailable (fail closed).
        File.WriteAllText(StorageAuthorityDetector.ResolveMarkerPath(_managedDataRoot), "{bad-json");
        StorageAuthorityDetection corrupt = detector.Detect(_managedDataRoot, disabledOptions);
        Assert.Equal(StorageAuthorityMode.ManagedUnavailable, corrupt.Mode);
        Assert.False(StorageAuthorityDetector.CanUseOnlineHistoryCorrectionSave(corrupt));

        // Read-only probe with broker root configured -> never downgrades to Unmigrated; missing endpoint -> ManagedUnavailable.
        string roRoot = Path.Combine(_root, "ReadOnlyRoot");
        Directory.CreateDirectory(roRoot);
        var roState = new DataStorageState(new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, roRoot, "ro"));
        StorageAuthorityDetection roDetected = detector.Detect(
            roRoot,
            new StorageBrokerOptions { Enabled = false, BrokerStorageRoot = _brokerRoot },
            roState);
        Assert.NotEqual(StorageAuthorityMode.Unmigrated, roDetected.Mode);

        StorageAuthorityDetection roNoEndpoint = detector.Detect(
            roRoot,
            new StorageBrokerOptions { Enabled = false, BrokerStorageRoot = _brokerRoot, EndpointName = string.Empty },
            roState);
        Assert.Equal(StorageAuthorityMode.ManagedUnavailable, roNoEndpoint.Mode);

        // When broker endpoint is offline, client fails closed with AuthorityUnavailable.
        var offlineClient = new LocalIpcStorageBrokerClient(Options.Create(CreateOptions()));
        var offlineSnap = await offlineClient.GetSnapshotInfoAsync();
        Assert.False(offlineSnap.Success);
        Assert.Equal(StorageBrokerErrorCode.AuthorityUnavailable, offlineSnap.ErrorCode);
    }

    [Fact]
    public void WireCodec_RejectsDuplicateJsonKeys()
    {
        byte[] hostile = Encoding.UTF8.GetBytes("{\"previewId\":\"a\",\"previewId\":\"b\"}");
        Assert.Throws<InvalidDataException>(() => StorageBrokerWireCodec.EnsureNoDuplicateJsonKeys(hostile));
    }

    [Fact]
    public async Task ClassA_NamedPipe_EnforcesHighIlConsent_Expiry_Idempotency_And_PublishesAtomically()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 30, 4, 0, 0, TimeSpan.Zero));
        StorageBrokerOptions opts = CreateOptions(archiveMaxBytes: 500); // small quota to trigger 80% warning

        using var engine = new StorageBrokerEngine(opts, clock);
        await engine.InitializeAndRecoverAsync();

        string dailyDir = Path.Combine(_managedDataRoot, "Daily");
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "7203-T",
            (new DateTime(2024, 1, 2), 10m, 9m, 8m, 11m, 100L), // HighBelowOpen & HighBelowClose
            (new DateTime(2024, 1, 3), 11m, 12m, 10m, 11.5m, 200L));

        string dailyPath = Path.Combine(dailyDir, "7203-T.parquet");
        string beforeSha = ComputeSha256(dailyPath);

        var rawReader = new HistorySourceReader(Options.Create(new MarketDataSettings { DailyDataPath = dailyDir }), dbManager: new DuckDBConnectionManager());
        HistorySourceSnapshot snap = (await rawReader.LoadDailySnapshotAsync("7203-T")).Snapshot!;

        // 1. Live Named Pipe with Medium-IL caller context -> Preview works, Commit MUST BE REJECTED!
        var mediumCaller = new BrokerCallerContext(IsAuthenticated: true, IsHighIntegrity: false, UserSid: "S-1-5-21-1-1001", AccountName: "user", ProcessId: 1234);
        using (var server = new StorageBrokerIpcServer(engine, opts.EndpointName, new FixedSecurityAdapter(mediumCaller)))
        {
            if (OperatingSystem.IsWindows())
            {
                server.Start();
                var client = new LocalIpcStorageBrokerClient(Options.Create(opts));
                var info = await client.GetSnapshotInfoAsync();
                Assert.True(info.Success);
                Assert.Equal(1L, info.Generation);

                var preview = await client.PreviewHistoryCorrectionAsync(new StorageBrokerPreviewRequest(
                    opts.LogicalRootId,
                    "7203-T",
                    snap.Sha256Digest,
                    snap.SchemaDigest,
                    info.Generation,
                    new[] { new StorageBrokerPatchEntry(new DateOnly(2024, 1, 2), 2, null, 11m, null, null, null, "Manual") },
                    "req-1"));
                Assert.True(preview.Success);
                Assert.NotNull(preview.PreviewId);
                Assert.NotNull(preview.PlanDigest);
                Assert.Contains("overlapping download", preview.OrderedWarnings[0], StringComparison.OrdinalIgnoreCase);

                // Medium-IL commit attempt must be rejected with ConsentIdentityMismatch!
                var mediumCommit = await client.CommitHistoryCorrectionAsync(
                    new StorageBrokerCommitRequest(preview.PreviewId!, preview.PlanDigest!, "tx_medium_blocked"));
                Assert.False(mediumCommit.Success);
                Assert.Equal(StorageBrokerErrorCode.ConsentIdentityMismatch, mediumCommit.ErrorCode);
                Assert.Equal(beforeSha, ComputeSha256(dailyPath));

                // Untrusted ExpectedServiceIdentity must reject server before sending payload!
                var untrustedClient = new LocalIpcStorageBrokerClient(Options.Create(new StorageBrokerOptions
                {
                    Enabled = true,
                    EndpointName = opts.EndpointName,
                    ExpectedServiceIdentity = "NT AUTHORITY\\LOCAL SERVICE",
                }));
                var untrustedRes = await untrustedClient.CommitHistoryCorrectionAsync(
                    new StorageBrokerCommitRequest(preview.PreviewId!, preview.PlanDigest!, "tx_untrusted"));
                Assert.False(untrustedRes.Success);
                Assert.Equal(StorageBrokerErrorCode.UntrustedServer, untrustedRes.ErrorCode);

                // Expired consent (>120s) must fail even with High-IL!
                clock.Advance(TimeSpan.FromSeconds(121));
                var highCaller = new BrokerCallerContext(true, true, "S-1-5-21-1-1001", "admin", 5678);
                var expiredRes = await engine.CommitHistoryCorrectionAsync(
                    new StorageBrokerCommitRequest(preview.PreviewId!, preview.PlanDigest!, "tx_expired"),
                    highCaller);
                Assert.False(expiredRes.Success);
                Assert.Equal(StorageBrokerErrorCode.ConsentExpired, expiredRes.ErrorCode);
                Assert.Equal(beforeSha, ComputeSha256(dailyPath));

                await server.StopAsync();
            }
        }

        // 2. Fresh preview + High-IL commit over live Named Pipe -> succeeds atomically!
        var highPipeCaller = new BrokerCallerContext(true, true, "S-1-5-21-1-1001", "admin", 9999);
        using (var server = new StorageBrokerIpcServer(engine, opts.EndpointName, new FixedSecurityAdapter(highPipeCaller)))
        {
            if (OperatingSystem.IsWindows())
            {
                server.Start();
                var client = new LocalIpcStorageBrokerClient(Options.Create(opts));
                var preview = await client.PreviewHistoryCorrectionAsync(new StorageBrokerPreviewRequest(
                    opts.LogicalRootId,
                    "7203-T",
                    snap.Sha256Digest,
                    snap.SchemaDigest,
                    1L,
                    new[]
                    {
                        new StorageBrokerPatchEntry(new DateOnly(2024, 1, 2), 2, null, 11m, null, null, null, "Manual"),
                        new StorageBrokerPatchEntry(new DateOnly(2024, 1, 4), 31, 11.5m, 13m, 11m, 12.5m, 300L, "Manual"),
                    },
                    "req-2"));
                Assert.True(preview.Success);

                var summary = await client.FetchConsentSummaryAsync(preview.PreviewId!);
                Assert.True(summary.Success);
                Assert.Equal("7203-T", summary.CanonicalSymbol);
                Assert.Equal(1, summary.InsertedCount);
                Assert.Equal(1, summary.UpdatedCount);

                var commit = await client.CommitHistoryCorrectionAsync(
                    new StorageBrokerCommitRequest(preview.PreviewId!, preview.PlanDigest!, "tx_commit_ok"));
                Assert.True(commit.Success);
                Assert.Equal(StorageBrokerTransactionState.Committed, commit.State);
                Assert.Equal(2L, commit.ResultingGeneration);
                Assert.True(File.Exists(Path.Combine(_managedDataRoot, "Weekly", "7203-T.parquet")));
                Assert.True(File.Exists(Path.Combine(_managedDataRoot, "Monthly", "7203-T.parquet")));

                // Idempotent replay with same TransactionId + PlanDigest -> AlreadyApplied.
                var replay = await client.CommitHistoryCorrectionAsync(
                    new StorageBrokerCommitRequest(preview.PreviewId!, preview.PlanDigest!, "tx_commit_ok"));
                Assert.True(replay.Success);
                Assert.True(replay.AlreadyApplied);

                // Reused TransactionId with different PlanDigest -> InvalidRequest.
                var mismatchReplay = await client.CommitHistoryCorrectionAsync(
                    new StorageBrokerCommitRequest(preview.PreviewId!, "different_digest", "tx_commit_ok"));
                Assert.False(mismatchReplay.Success);
                Assert.Equal(StorageBrokerErrorCode.InvalidRequest, mismatchReplay.ErrorCode);

                // Status lookup & archive quota warning.
                var status = await client.GetTransactionStatusAsync("tx_commit_ok");
                Assert.True(status.Success);
                Assert.Equal(StorageBrokerTransactionState.Committed, status.State);

                var snapAfter = await client.GetSnapshotInfoAsync();
                Assert.True(snapAfter.ArchiveBytes > 0);
                Assert.True(snapAfter.ArchiveWarningReached);
                Assert.NotEmpty(Directory.GetFiles(Path.Combine(_brokerRoot, "audit"), "audit_*.jsonl"));

                await server.StopAsync();
            }
        }
    }

    [Fact]
    public async Task ClassB_EnforcesUserSeriesProtection_RegeneratesFrames_AndRecoversFromMidPublishFailure()
    {
        StorageBrokerOptions opts = CreateOptions();
        using var engine = new StorageBrokerEngine(opts);
        await engine.InitializeAndRecoverAsync();

        string dailyDir = Path.Combine(_managedDataRoot, "Daily");
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "MSFT",
            (new DateTime(2024, 1, 2), 100m, 105m, 95m, 102m, 1000L),
            (new DateTime(2024, 1, 3), 102m, 106m, 101m, 104m, 1200L));
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            dailyDir,
            "USR-ALPHA",
            (new DateTime(2024, 1, 2), 50m, 55m, 48m, 52m, 500L));

        var mediumCaller = new BrokerCallerContext(true, false, "S-1-5-21-1-1001", "user", 4321);

        // 1. VendorSync / VendorDelete on UserOwned symbol MUST BE REJECTED.
        var syncProtected = await engine.ExecuteClassBOperationAsync(
            new StorageBrokerClassBRequest(
                StorageBrokerOperationKind.VendorDelete,
                opts.LogicalRootId,
                "USR-ALPHA",
                "tx_prot_del",
                DeleteCutoffDate: new DateTime(2024, 1, 2)),
            mediumCaller);
        Assert.False(syncProtected.Success);
        Assert.Equal(StorageBrokerErrorCode.ProtectedUserSeries, syncProtected.ErrorCode);

        // 2. Class B RegenerateTimeFrames succeeds for Medium-IL without UAC.
        var regenOk = await engine.ExecuteClassBOperationAsync(
            new StorageBrokerClassBRequest(
                StorageBrokerOperationKind.RegenerateTimeFrames,
                opts.LogicalRootId,
                "MSFT",
                "tx_regen_1"),
            mediumCaller);
        Assert.True(regenOk.Success);
        Assert.Equal(2L, regenOk.ResultingGeneration);
        string weeklyPath = Path.Combine(_managedDataRoot, "Weekly", "MSFT.parquet");
        string monthlyPath = Path.Combine(_managedDataRoot, "Monthly", "MSFT.parquet");
        string weeklyBefore = ComputeSha256(weeklyPath);
        string monthlyBefore = ComputeSha256(monthlyPath);

        // 3. Simulated failure AFTER replacing Weekly (target 0) before Monthly (target 1) -> clean rollback!
        engine.BeforeTargetReplaceAsync = (idx, _) =>
            idx == 1 ? throw new IOException("Simulated disk fault on Monthly") : Task.CompletedTask;

        var regenFail = await engine.ExecuteClassBOperationAsync(
            new StorageBrokerClassBRequest(
                StorageBrokerOperationKind.RegenerateTimeFrames,
                opts.LogicalRootId,
                "MSFT",
                "tx_regen_rollback"),
            mediumCaller);
        engine.BeforeTargetReplaceAsync = null;

        Assert.False(regenFail.Success);
        Assert.Equal(weeklyBefore, ComputeSha256(weeklyPath));
        Assert.Equal(monthlyBefore, ComputeSha256(monthlyPath));

        // 4. Crash simulation: leave a Publishing journal on disk and restart broker -> RecoveryRequired fence!
        string crashTxId = "tx_crashed_publish";
        string crashJournalPath = Path.Combine(_brokerRoot, "journal", $"{crashTxId}.json");
        string crashArchiveDir = Path.Combine(_brokerRoot, "archive", crashTxId);
        Directory.CreateDirectory(crashArchiveDir);
        string archivedWeekly = Path.Combine(crashArchiveDir, "0_MSFT.parquet");
        File.Copy(weeklyPath, archivedWeekly);
        // Corrupt live weekly to simulate interrupted swap before crash.
        await File.WriteAllBytesAsync(weeklyPath, new byte[] { 9, 9, 9 });

        byte[] crashJournalBytes = Encoding.UTF8.GetBytes($@"{{
            ""transactionId"": ""{crashTxId}"",
            ""kind"": 2,
            ""operationClass"": 2,
            ""canonicalSymbol"": ""MSFT"",
            ""planDigest"": ""abc"",
            ""state"": 3,
            ""createdUtc"": ""2026-12-30T00:00:00Z"",
            ""updatedUtc"": ""2026-12-30T00:00:00Z"",
            ""resultingGeneration"": 2,
            ""resultingD1Sha256"": null,
            ""targets"": [
                {{
                    ""livePath"": ""{weeklyPath.Replace("\\", "\\\\")}"",
                    ""stagedPath"": ""staged"",
                    ""archivePath"": ""{archivedWeekly.Replace("\\", "\\\\")}"",
                    ""existedBefore"": true,
                    ""beforeSha256"": ""{weeklyBefore}"",
                    ""afterSha256"": ""after_hash""
                }}
            ]
        }}");
        await File.WriteAllBytesAsync(crashJournalPath, crashJournalBytes);

        using var restarted = new StorageBrokerEngine(opts);
        await restarted.InitializeAndRecoverAsync();
        StorageBrokerSnapshotInfo fencedInfo = restarted.GetSnapshotInfo();
        Assert.True(fencedInfo.IsRecoveryRequired);
        Assert.Contains(crashTxId, fencedInfo.RecoveryRequiredTransactionIds);

        // Ordinary operations must fail closed while fenced.
        var blockedOp = await restarted.ExecuteClassBOperationAsync(
            new StorageBrokerClassBRequest(StorageBrokerOperationKind.RegenerateTimeFrames, opts.LogicalRootId, "MSFT", "tx_while_fenced"),
            mediumCaller);
        Assert.False(blockedOp.Success);
        Assert.Equal(StorageBrokerErrorCode.RecoveryRequired, blockedOp.ErrorCode);

        // Medium-IL recovery must be rejected.
        var mediumRecover = await restarted.RecoverTransactionAsync(crashTxId, "rollback", mediumCaller);
        Assert.False(mediumRecover.Success);
        Assert.Equal(StorageBrokerErrorCode.ConsentIdentityMismatch, mediumRecover.ErrorCode);

        // Elevated High-IL recovery restores exact before-image and clears fence.
        var highAdmin = new BrokerCallerContext(true, true, "S-1-5-21-1-500", "admin", 1111);
        var recovered = await restarted.RecoverTransactionAsync(crashTxId, "rollback", highAdmin);
        Assert.True(recovered.Success);
        Assert.Equal(StorageBrokerTransactionState.RolledBack, recovered.State);
        Assert.Equal(weeklyBefore, ComputeSha256(weeklyPath));
        Assert.False(restarted.GetSnapshotInfo().IsRecoveryRequired);
    }
}
