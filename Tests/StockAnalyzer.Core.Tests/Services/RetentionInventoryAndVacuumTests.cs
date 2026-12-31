#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Maintenance;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

[Collection("ChildProcess")]
public sealed class RetentionInventoryAndVacuumTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "sa_m09_ret_" + Guid.NewGuid().ToString("N"));

    private static readonly DateTimeOffset FixedNowUtc = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    public RetentionInventoryAndVacuumTests()
    {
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
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    private static SqliteVacuumEligibilityInput EligibleBaseInput(
        long? pageCount = 10_000,
        long? freePages = 3_000,
        long? mainBytes = SqliteVacuumEligibilityEvaluator.MinMainDatabaseBytes,
        CompanionFileState walState = CompanionFileState.MissingVerified,
        long? walBytes = 0,
        CompanionFileState shmState = CompanionFileState.MissingVerified,
        long? shmBytes = 0,
        VolumeIdentityStatus volumeIdentity = VolumeIdentityStatus.Shared,
        long? primaryFree = 200L * SqliteVacuumEligibilityEvaluator.MiB,
        long? secondaryFree = null,
        bool? isOffUi = true,
        bool? writerExclusionVerified = true,
        int? activeWriters = 0,
        bool forceBypass = false) => new(
            IsOffUiExecution: isOffUi,
            WriterExclusionVerified: writerExclusionVerified,
            ActiveWriterCount: activeWriters,
            PageCount: pageCount,
            FreePageCount: freePages,
            MainDatabaseBytes: mainBytes,
            WalState: walState,
            WalBytes: walBytes,
            ShmState: shmState,
            ShmBytes: shmBytes,
            VolumeIdentity: volumeIdentity,
            PrimaryVolumeFreeBytes: primaryFree,
            SecondaryVolumeFreeBytes: secondaryFree,
            ForceBypassRequested: forceBypass);

    // =========================================================================
    // RET-02: Automatic VACUUM eligibility mathematical & fail-closed checks
    // =========================================================================

    [Fact]
    public void Ret02_PageAndFreePageRatio_EnforcesPositivePagesAndStrictFourFGreaterThanP()
    {
        var zeroPages = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(pageCount: 0, freePages: 0));
        Assert.False(zeroPages.IsEligible);
        Assert.Equal(SqliteVacuumEligibilityEvaluator.OutcomeSkipped, zeroPages.Outcome);
        Assert.Equal("invalid_page_count", zeroPages.FirstFailedCondition);

        var boundaryEqual = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(pageCount: 4, freePages: 1));
        Assert.False(boundaryEqual.IsEligible);
        Assert.Equal(SqliteVacuumEligibilityEvaluator.OutcomeSkipped, boundaryEqual.Outcome);
        Assert.Equal("insufficient_free_page_ratio", boundaryEqual.FirstFailedCondition);

        var strictAbove = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(pageCount: 4, freePages: 2));
        Assert.True(strictAbove.IsEligible);
        Assert.Equal(SqliteVacuumEligibilityEvaluator.OutcomeEligible, strictAbove.Outcome);
        Assert.Null(strictAbove.FirstFailedCondition);

        var freeExceedsTotal = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(pageCount: 4, freePages: 5));
        Assert.False(freeExceedsTotal.IsEligible);
        Assert.Equal("invalid_free_page_count", freeExceedsTotal.FirstFailedCondition);
    }

    [Theory]
    [InlineData(SqliteVacuumEligibilityEvaluator.MinMainDatabaseBytes - 1, false, "below_min_main_db_bytes")]
    [InlineData(SqliteVacuumEligibilityEvaluator.MinMainDatabaseBytes, true, null)]
    [InlineData(SqliteVacuumEligibilityEvaluator.MinMainDatabaseBytes + 1, true, null)]
    public void Ret02_MainDatabaseThreshold_ChecksMinusOneEqualityAndPlusOne(
        long mainBytes,
        bool expectedEligible,
        string? expectedFailedCondition)
    {
        var result = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: mainBytes,
            primaryFree: 500L * SqliteVacuumEligibilityEvaluator.MiB));

        Assert.Equal(expectedEligible, result.IsEligible);
        Assert.Equal(expectedFailedCondition, result.FirstFailedCondition);
        Assert.Equal(mainBytes, result.Measurements.MainDatabaseBytes);
    }

    [Fact]
    public void Ret02_SharedVolumeBoundary_RequiresThreeTimesCombinedBytesWithCompanions()
    {
        long d = SqliteVacuumEligibilityEvaluator.MinMainDatabaseBytes;
        long wal = 1_000_000L;
        long shm = 32_768L;
        long s = d + wal + shm;
        long threeS = 3L * s;

        var below = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d,
            walState: CompanionFileState.PresentKnown, walBytes: wal,
            shmState: CompanionFileState.PresentKnown, shmBytes: shm,
            volumeIdentity: VolumeIdentityStatus.Shared,
            primaryFree: threeS - 1));
        Assert.False(below.IsEligible);
        Assert.Equal("insufficient_free_space", below.FirstFailedCondition);
        Assert.Equal(s, below.Measurements.CombinedDatabaseBytes);
        Assert.Equal(threeS, below.Measurements.RequiredFreeBytes);

        var equal = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d,
            walState: CompanionFileState.PresentKnown, walBytes: wal,
            shmState: CompanionFileState.PresentKnown, shmBytes: shm,
            volumeIdentity: VolumeIdentityStatus.Shared,
            primaryFree: threeS));
        Assert.True(equal.IsEligible);

        var above = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d,
            walState: CompanionFileState.PresentKnown, walBytes: wal,
            shmState: CompanionFileState.PresentKnown, shmBytes: shm,
            volumeIdentity: VolumeIdentityStatus.Shared,
            primaryFree: threeS + 1));
        Assert.True(above.IsEligible);
    }

    [Fact]
    public void Ret02_DistinctVolumesBoundary_UsesExactQuotientRemainderCeilingAndRejectsAsymmetricFreeSpace()
    {
        // Case A: Non-zero remainder: S = 33_554_432 -> 11 * S = 369_098_752 -> 369_098_752 / 5 = 73_819_750 rem 2 -> ceil = 73_819_751.
        long d = SqliteVacuumEligibilityEvaluator.MinMainDatabaseBytes;
        long expectedCeil = 73_819_751L;

        Assert.False(SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d, volumeIdentity: VolumeIdentityStatus.Distinct,
            primaryFree: expectedCeil - 1, secondaryFree: expectedCeil)).IsEligible);

        Assert.False(SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d, volumeIdentity: VolumeIdentityStatus.Distinct,
            primaryFree: long.MaxValue, secondaryFree: expectedCeil - 1)).IsEligible);

        Assert.False(SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d, volumeIdentity: VolumeIdentityStatus.Distinct,
            primaryFree: expectedCeil - 1, secondaryFree: long.MaxValue)).IsEligible);

        var exact = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d, volumeIdentity: VolumeIdentityStatus.Distinct,
            primaryFree: expectedCeil, secondaryFree: expectedCeil));
        Assert.True(exact.IsEligible);
        Assert.Equal(expectedCeil, exact.Measurements.RequiredFreeBytes);

        // Case B: Zero remainder: S = 50_000_000 -> 11 * S / 5 = 110_000_000 exactly.
        long sExact = 50_000_000L;
        long reqExact = 110_000_000L;
        Assert.False(SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: sExact, volumeIdentity: VolumeIdentityStatus.Distinct,
            primaryFree: reqExact - 1, secondaryFree: reqExact)).IsEligible);
        Assert.True(SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: sExact, volumeIdentity: VolumeIdentityStatus.Distinct,
            primaryFree: reqExact, secondaryFree: reqExact)).IsEligible);
    }

    [Fact]
    public void Ret02_UncertainVolumeIdentity_RequiresBothObservedLocationsAtLeastThreeS()
    {
        long d = SqliteVacuumEligibilityEvaluator.MinMainDatabaseBytes;
        long threeS = 3L * d;

        Assert.False(SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d, volumeIdentity: VolumeIdentityStatus.Uncertain,
            primaryFree: threeS, secondaryFree: threeS - 1)).IsEligible);

        Assert.False(SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d, volumeIdentity: VolumeIdentityStatus.Uncertain,
            primaryFree: threeS - 1, secondaryFree: threeS)).IsEligible);

        Assert.True(SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: d, volumeIdentity: VolumeIdentityStatus.Uncertain,
            primaryFree: threeS, secondaryFree: threeS)).IsEligible);
    }

    [Fact]
    public void Ret02_OverflowBusyUiThreadNegativeMissingTelemetryAndForceBypass_AllFailClosed()
    {
        // Sum S > long.MaxValue fails closed with arithmetic_overflow.
        var sumOverflow = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: long.MaxValue,
            walState: CompanionFileState.PresentKnown, walBytes: 1,
            primaryFree: long.MaxValue));
        Assert.False(sumOverflow.IsEligible);
        Assert.Equal("arithmetic_overflow", sumOverflow.FirstFailedCondition);

        // 3 * S > long.MaxValue with free = long.MaxValue does NOT wrap around negative.
        var threeSOverflow = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: (long.MaxValue / 3L) + 1L,
            volumeIdentity: VolumeIdentityStatus.Shared,
            primaryFree: long.MaxValue));
        Assert.False(threeSOverflow.IsEligible);
        Assert.Equal("arithmetic_overflow", threeSOverflow.FirstFailedCondition);

        // Distinct 11 * S / 5 > long.MaxValue fails closed cleanly.
        var distinctOverflow = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: long.MaxValue - 10,
            volumeIdentity: VolumeIdentityStatus.Distinct,
            primaryFree: long.MaxValue,
            secondaryFree: long.MaxValue));
        Assert.False(distinctOverflow.IsEligible);
        Assert.Equal("arithmetic_overflow", distinctOverflow.FirstFailedCondition);

        // Large p, f near long.MaxValue evaluates 4f > p in widened Int128 without overflowing to negative.
        var largePageRatio = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            pageCount: long.MaxValue,
            freePages: long.MaxValue / 2L,
            primaryFree: 500L * SqliteVacuumEligibilityEvaluator.MiB));
        Assert.True(largePageRatio.IsEligible);

        // Busy writer / unverified exclusion.
        Assert.Equal("active_writers_present", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(activeWriters: 1)).FirstFailedCondition);
        Assert.Equal("writer_exclusion_unverified", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(writerExclusionVerified: false)).FirstFailedCondition);
        Assert.Equal("writer_count_unknown", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(activeWriters: null)).FirstFailedCondition);

        // Off-UI gate.
        Assert.Equal("off_ui_execution_required", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(isOffUi: false)).FirstFailedCondition);
        Assert.Equal("off_ui_execution_required", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(isOffUi: null)).FirstFailedCondition);

        // Force bypass prohibited.
        Assert.Equal("force_bypass_prohibited", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(forceBypass: true)).FirstFailedCondition);

        // Negative values.
        Assert.Equal("negative_measurement", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(freePages: -1)).FirstFailedCondition);
        Assert.Equal("negative_measurement", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(walState: CompanionFileState.PresentKnown, walBytes: -1)).FirstFailedCondition);
        Assert.Equal("negative_measurement", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(primaryFree: -1)).FirstFailedCondition);

        // Unknown / missing telemetry (including unverified companion files & unknown volume).
        Assert.Equal("telemetry_missing", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(pageCount: null)).FirstFailedCondition);
        Assert.Equal("companion_telemetry_missing", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(walState: CompanionFileState.Unknown, walBytes: null)).FirstFailedCondition);
        Assert.Equal("companion_telemetry_missing", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(shmState: CompanionFileState.Unknown, shmBytes: null)).FirstFailedCondition);
        Assert.Equal("volume_identity_unknown", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(volumeIdentity: VolumeIdentityStatus.Unknown)).FirstFailedCondition);
        Assert.Equal("free_space_unknown", SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(primaryFree: null)).FirstFailedCondition);
    }

    [Fact]
    public void Ret02_Wal64MiBThreshold_ReportsIndependentlyEvenWhenVacuumIsSkipped()
    {
        var belowWal = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: 1_024, // skips VACUUM (< 32 MiB)
            walState: CompanionFileState.PresentKnown,
            walBytes: SqliteVacuumEligibilityEvaluator.WalWarningThresholdBytes - 1));
        Assert.False(belowWal.IsEligible);
        Assert.False(belowWal.Measurements.WalExceeds64MiBThreshold);

        var atWal = SqliteVacuumEligibilityEvaluator.Evaluate(EligibleBaseInput(
            mainBytes: 1_024, // still skips VACUUM (< 32 MiB)
            walState: CompanionFileState.PresentKnown,
            walBytes: SqliteVacuumEligibilityEvaluator.WalWarningThresholdBytes));
        Assert.False(atWal.IsEligible);
        Assert.Equal("below_min_main_db_bytes", atWal.FirstFailedCondition);
        Assert.True(atWal.Measurements.WalExceeds64MiBThreshold);
    }

    [Fact]
    public async Task Ret02_ProbeDatabaseAsync_DoesNotCreateWalOrShmSidecarsAndFailsClosedWhenWalHasNoShm()
    {
        string dbPath = Path.Combine(_root, "probe_test.db");
        using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE T(Id INTEGER PRIMARY KEY); INSERT INTO T VALUES(1);";
            cmd.ExecuteNonQuery();
        }

        string walPath = dbPath + "-wal";
        string shmPath = dbPath + "-shm";
        Assert.False(File.Exists(walPath));
        Assert.False(File.Exists(shmPath));

        SqliteDatabaseProbeReport cleanProbe = await SqliteVacuumEligibilityEvaluator.ProbeDatabaseAsync(
            dbPath, workspacePath: _root, isOffUiExecution: true, writerExclusionVerified: true, activeWriterCount: 0,
            freeSpaceProvider: _ => 500L * SqliteVacuumEligibilityEvaluator.MiB,
            volumeRootProvider: _ => "C:\\");

        Assert.True(cleanProbe.DatabaseExists);
        Assert.False(cleanProbe.RejectedLink);
        Assert.False(File.Exists(walPath));
        Assert.False(File.Exists(shmPath));
        Assert.Equal("below_min_main_db_bytes", cleanProbe.Eligibility.FirstFailedCondition);

        // Simulate a 64 MiB WAL without a companion SHM file: probe must NOT open or create -shm,
        // yet must independently flag WAL >= 64 MiB and fail-closed on VACUUM telemetry.
        await using (var fs = new FileStream(walPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            fs.SetLength(SqliteVacuumEligibilityEvaluator.WalWarningThresholdBytes);
        }

        SqliteDatabaseProbeReport walNoShmProbe = await SqliteVacuumEligibilityEvaluator.ProbeDatabaseAsync(
            dbPath, workspacePath: _root, isOffUiExecution: true, writerExclusionVerified: true, activeWriterCount: 0,
            freeSpaceProvider: _ => 500L * SqliteVacuumEligibilityEvaluator.MiB,
            volumeRootProvider: _ => "C:\\");

        Assert.False(File.Exists(shmPath));
        Assert.True(walNoShmProbe.WalExceeds64MiBThreshold);
        Assert.False(walNoShmProbe.Eligibility.IsEligible);
        Assert.Equal("telemetry_missing", walNoShmProbe.Eligibility.FirstFailedCondition);
    }

    // =========================================================================
    // RET-01: Read-only inventory across all 10 owners without mutation
    // =========================================================================

    [Fact]
    public async Task Ret01_AllTenOwnershipRows_InspectedStrictlyReadOnlyWithoutDeletionOrSidecars()
    {
        string dataRoot = Path.Combine(_root, "Data");
        string logsDir = Path.Combine(_root, "logs");
        string rlRegistryRoot = Path.Combine(dataRoot, "Models");
        string rlModelsRoot = Path.Combine(rlRegistryRoot, RlFiles.RlFolder);
        string rlRunRoot = Path.Combine(dataRoot, RlFiles.TrainingFolder, RlFiles.RlFolder);
        string monitoringDir = Path.Combine(dataRoot, RlFiles.TrainingFolder, "monitoring");
        string retrainingDir = Path.Combine(dataRoot, RlFiles.TrainingFolder, "retraining");
        string searchDir = Path.Combine(dataRoot, "Search");
        string notesDir = Path.Combine(dataRoot, "Notes");
        string portfolioDir = Path.Combine(dataRoot, "Portfolios");
        string portfolioBackupsDir = Path.Combine(dataRoot, PortfolioBackupManager.BackupsFolderName);
        string drawingRoot = Path.Combine(dataRoot, "Drawings");
        string quarantineDir = Path.Combine(dataRoot, OhlcQuarantineStore.QuarantineFolderName);

        foreach (string dir in new[] { logsDir, rlModelsRoot, rlRunRoot, monitoringDir, retrainingDir, searchDir, notesDir, portfolioDir, portfolioBackupsDir, drawingRoot, quarantineDir })
        {
            Directory.CreateDirectory(dir);
        }

        // 1. Serilog: active sink (protected), closed 40d log (candidate), unknown *.log (not assumed owned!)
        string activeLog = Path.Combine(logsDir, "stockanalyzer-20261230.log");
        string oldClosedLog = Path.Combine(logsDir, "stockanalyzer-json-20261101.log");
        string unknownLog = Path.Combine(logsDir, "unrelated_debug.log");
        await File.WriteAllTextAsync(activeLog, "active");
        await File.WriteAllTextAsync(oldClosedLog, "old-json");
        File.SetLastWriteTimeUtc(oldClosedLog, FixedNowUtc.AddDays(-40).UtcDateTime);
        await File.WriteAllTextAsync(unknownLog, "foreign");

        // 2. RL: 6 pinned/active generations -> exceeds 5-generation cap cleanly -> retention_cap_exceeded_protected!
        var pinnedIds = new HashSet<string>(StringComparer.Ordinal);
        string? activeGenId = null;
        for (int i = 0; i < 6; i++)
        {
            string genId = new((char)('a' + i), 64);
            string genDir = Path.Combine(rlModelsRoot, genId);
            Directory.CreateDirectory(genDir);
            await File.WriteAllTextAsync(Path.Combine(genDir, RlFiles.Manifest), "{}");
            if (i == 0) activeGenId = genId;
            else pinnedIds.Add(genId);
        }
        await File.WriteAllTextAsync(Path.Combine(rlModelsRoot, RlFiles.Active),
            JsonSerializer.Serialize(new { activeId = activeGenId, history = Array.Empty<string>() }));

        // 3. monitoring: real SqliteMonitoringStore DB with pending outbox (protected) and aged matured outcome (>=90d)
        var monSettings = new PredictionMonitoringSettings();
        var monStore = new SqliteMonitoringStore(monitoringDir, monSettings);
        await using (var conn = await monStore.OpenAsync(requireInitialized: false, CancellationToken.None))
        using (var tx = monStore.BeginWriter(conn, CancellationToken.None))
        {
            await SqliteMonitoringStore.CreateSchemaAsync(conn, tx, CancellationToken.None);
            var pred = new MonitoredPrediction("p1", "m1", new string('1', 64), "AAPL", TimeframeType.Daily,
                FixedNowUtc.AddDays(-120), 5, 0.01m, "Up", new string('2', 64), new string('3', 64), "rev1", FixedNowUtc.AddDays(-120));
            await SqliteMonitoringStore.InsertPredictionAsync(conn, tx, pred, CancellationToken.None);
            var outcome = new PredictionOutcomeRevision(0, "src1", PredictionOutcomeState.Matured,
                FixedNowUtc.AddDays(-95), LabelEndUtc: FixedNowUtc.AddDays(-95), ActualLabel: "Up");
            await SqliteMonitoringStore.InsertOutcomeAsync(conn, tx, "p1", outcome, CancellationToken.None);
            var snap = new ModelMonitoringSnapshot("m1", new string('2', 64), 1, 1, 1.0m, ModelHealthState.Healthy, FixedNowUtc.AddDays(-95), "a1");
            await SqliteMonitoringStore.InsertAlertAsync(conn, tx, new ModelDecayAlert("a1", snap), 1, presented: false, CancellationToken.None);
            monStore.Commit(tx, CancellationToken.None);
        }
        await using (var cleanupConn = new SqliteConnection($"Data Source={monStore.DatabasePath};Pooling=False"))
        {
            await cleanupConn.OpenAsync();
            await using var cmd = cleanupConn.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA journal_mode = DELETE;";
            await cmd.ExecuteNonQueryAsync();
        }

        // 4. retraining: completed JSON >= 90d (candidate), claim >= 2h (candidate pending M05 owner absence), owner file (protected)
        string occDir = Path.Combine(retrainingDir, "occurrences", "job1");
        Directory.CreateDirectory(occDir);
        string oldOccJson = Path.Combine(occDir, "20260901.json");
        var occRecord = new RetrainingOccurrence("job1", new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), RetrainingStatus.Succeeded, FixedNowUtc.AddDays(-91));
        await File.WriteAllTextAsync(oldOccJson, JsonSerializer.Serialize(occRecord, TrainingConfigJson.Options));
        string oldClaim = Path.Combine(occDir, "20261229.claim");
        await File.WriteAllTextAsync(oldClaim, "{}");
        File.SetLastWriteTimeUtc(oldClaim, FixedNowUtc.AddHours(-3).UtcDateTime);
        string ownerLease = Path.Combine(occDir, "20261229.owner");
        await File.WriteAllTextAsync(ownerLease, "lease");

        // 5. Search: approved backup family keeps latest, extras past 5 are candidates; unrelated *.bak ignored as unknown ownership!
        for (int i = 1; i <= 6; i++)
        {
            string stamp = $"2026120{i}T0000000000000Z";
            await File.WriteAllTextAsync(Path.Combine(searchDir, $"relations.parquet.bak.{stamp}.{new string('a', 32)}"), "bak" + i);
        }
        string unownedSearchFile = Path.Combine(searchDir, "random.bak");
        await File.WriteAllTextAsync(unownedSearchFile, "unknown-glob");

        // 6. Notes snapshots: NDB01 snapshots always protected & warn-only (zero candidates!)
        string notesDb = Path.Combine(notesDir, "notes.db");
        await File.WriteAllBytesAsync(notesDb, new byte[4096]);
        string ndb01Snap = Path.Combine(notesDir, "notes.db.v1." + Guid.NewGuid().ToString("N") + ".bak");
        await File.WriteAllBytesAsync(ndb01Snap, new byte[2048]);
        File.SetLastWriteTimeUtc(ndb01Snap, FixedNowUtc.AddDays(-400).UtcDateTime);

        // 7. PortfolioBackups: 22 numeric generations (9..10 lexicographical test, newest 5 = 18..22 protected, oldest 2 exceed 20-gen cap)
        for (int n = 1; n <= 22; n++)
        {
            string dirName = $"{n:D8}_20261201T000000000Z";
            string genDir = Path.Combine(portfolioBackupsDir, dirName);
            Directory.CreateDirectory(genDir);
            await File.WriteAllTextAsync(Path.Combine(genDir, "positions.parquet"), "data");
        }
        Directory.CreateDirectory(Path.Combine(portfolioBackupsDir, "unowned_backup_folder"));

        // 8. External archive: current protected segment + closed segment aged >= 365d
        string currentArchive = Path.Combine(portfolioDir, UserPortfolioRepository.ExternalChangesArchiveFileName);
        string oldClosedArchive = Path.Combine(portfolioDir, "external_changes.archive.20250101T000000Z.jsonl");
        await File.WriteAllTextAsync(currentArchive, "{}\n");
        await File.WriteAllTextAsync(oldClosedArchive, "{}\n");
        File.SetLastWriteTimeUtc(oldClosedArchive, FixedNowUtc.AddDays(-370).UtcDateTime);

        // 9. Drawing locks: hold a live refcounted SerializedPathGate lock during inspection -> protected, zero file deletion!
        string drawingDocPath = Path.Combine(drawingRoot, "AAPL_Daily.json");
        await File.WriteAllTextAsync(drawingDocPath, "{}");

        // 10. Quarantine: active manifest protected, approved inactive payload >= 30d candidate, unknown file rejected cleanly
        string manifest = Path.Combine(quarantineDir, OhlcQuarantineStore.ManifestFileName);
        await File.WriteAllTextAsync(manifest, "{}");
        string agedPayload = Path.Combine(quarantineDir, "old_payload.bin");
        await File.WriteAllTextAsync(agedPayload, "payload");
        File.SetLastWriteTimeUtc(agedPayload, FixedNowUtc.AddDays(-35).UtcDateTime);
        await File.WriteAllTextAsync(Path.Combine(quarantineDir, "rogue.txt"), "rogue");

        var preSnapshot = SnapshotFileSystemTree(_root);

        RetentionInventoryReport report;
        using (await SerializedPathGate.AcquireAsync(drawingDocPath))
        {
            var service = new RetentionInventoryService(new FixedTimeProvider(FixedNowUtc));
            report = await service.InspectAsync(new RetentionInventoryRequest(
                DataRoot: dataRoot,
                LogsDirectory: logsDir,
                RlRegistryRoot: rlRegistryRoot,
                RlRunRoot: rlRunRoot,
                MonitoringDirectory: monitoringDir,
                RetrainingDirectory: retrainingDir,
                SearchDirectory: searchDir,
                NotesDirectory: notesDir,
                PortfolioDirectory: portfolioDir,
                PortfolioBackupsDirectory: portfolioBackupsDir,
                DrawingLocksRoot: drawingRoot,
                QuarantineDirectory: quarantineDir,
                PinnedRlGenerationIds: pinnedIds,
                ApprovedInactiveQuarantinePayloads: new HashSet<string>(StringComparer.Ordinal) { "old_payload.bin" },
                IsOffUiExecution: true,
                WriterExclusionVerified: true,
                ActiveWriterCount: 0,
                FreeSpaceProvider: _ => 500L * SqliteVacuumEligibilityEvaluator.MiB,
                VolumeRootProvider: _ => "C:\\"));
        }

        // Strict D11 A non-mutation check: every single file, byte length, and timestamp is unchanged!
        Assert.False(report.AnyMutationPerformed);
        var postSnapshot = SnapshotFileSystemTree(_root);
        Assert.Equal(preSnapshot, postSnapshot);

        // Verify all 10 ownership rows are present.
        Assert.Equal(10, report.Owners.Count);
        Assert.Equal(Enum.GetValues<RetentionOwnerKind>().Length, report.Owners.Select(o => o.Owner).Distinct().Count());

        var serilog = report.Owners.Single(o => o.Owner == RetentionOwnerKind.Serilog);
        Assert.Equal(1, serilog.ProtectedItems);
        Assert.Equal(1, serilog.CandidateExpiredItems);
        Assert.Equal(1, serilog.UnknownOwnershipCount);

        var rl = report.Owners.Single(o => o.Owner == RetentionOwnerKind.Rl);
        Assert.True(rl.RetentionCapExceededProtected);
        Assert.Contains("retention_cap_exceeded_protected", rl.DiagnosticCodes);

        var monitoring = report.Owners.Single(o => o.Owner == RetentionOwnerKind.Monitoring);
        Assert.NotNull(monitoring.MonitoringSchemaInventory);
        Assert.True(monitoring.MonitoringSchemaInventory!.SchemaReadableWithoutSidecarMutation);
        Assert.Equal(1L, monitoring.MonitoringSchemaInventory.PendingOutboxCount);
        Assert.Equal(1L, monitoring.MonitoringSchemaInventory.MaturedOutcomesAged90DaysCount);
        Assert.Contains("Predictions", monitoring.MonitoringSchemaInventory.TablesWithoutTimestampColumns);
        Assert.Contains("LabelEndTicks", monitoring.MonitoringSchemaInventory.TableTimestampColumns["Outcomes"]);

        var retraining = report.Owners.Single(o => o.Owner == RetentionOwnerKind.Retraining);
        Assert.Equal(2, retraining.CandidateExpiredItems); // 1 aged JSON (>=90d) + 1 aged claim (>=2h)
        Assert.Equal(1, retraining.ProtectedItems); // .owner lease

        var search = report.Owners.Single(o => o.Owner == RetentionOwnerKind.Search);
        Assert.Equal(1, search.ProtectedItems);
        Assert.Equal(1, search.CandidateExpiredItems); // 6th oldest backup exceeds <=5 family cap
        Assert.Equal(1, search.UnknownOwnershipCount); // random.bak not matched by glob assumption!

        var notes = report.Owners.Single(o => o.Owner == RetentionOwnerKind.NotesSnapshots);
        Assert.True(notes.HasWarningOnlyRetention);
        Assert.Equal(0, notes.CandidateExpiredItems);
        Assert.Contains("ndb01_warn_only_retain_all", notes.DiagnosticCodes);
        Assert.Contains(notes.Items, i => i.RelativeName == Path.GetFileName(ndb01Snap) && i.IsProtected);

        var portfolioBackups = report.Owners.Single(o => o.Owner == RetentionOwnerKind.PortfolioBackups);
        Assert.Equal(RetentionInventoryService.PortfolioBackupsProtectNewestCount, portfolioBackups.ProtectedItems);
        Assert.Equal(2, portfolioBackups.CandidateExpiredItems);
        Assert.Equal(1, portfolioBackups.UnknownOwnershipCount);
        Assert.True(portfolioBackups.Items.Where(i => i.IsProtected).All(i =>
            i.RelativeName.StartsWith("00000018_", StringComparison.Ordinal)
            || i.RelativeName.StartsWith("00000019_", StringComparison.Ordinal)
            || i.RelativeName.StartsWith("00000020_", StringComparison.Ordinal)
            || i.RelativeName.StartsWith("00000021_", StringComparison.Ordinal)
            || i.RelativeName.StartsWith("00000022_", StringComparison.Ordinal)));

        var extArchive = report.Owners.Single(o => o.Owner == RetentionOwnerKind.ExternalArchive);
        Assert.Equal(1, extArchive.ProtectedItems);
        Assert.Equal(1, extArchive.CandidateExpiredItems);

        var drawingLocks = report.Owners.Single(o => o.Owner == RetentionOwnerKind.DrawingLocks);
        Assert.True(drawingLocks.ZeroScheduledFileDeletion);
        Assert.Equal(1, drawingLocks.ProtectedItems);
        Assert.Equal(0, drawingLocks.CandidateExpiredItems);
        Assert.True(File.Exists(drawingDocPath));

        var quarantine = report.Owners.Single(o => o.Owner == RetentionOwnerKind.Quarantine);
        Assert.Equal(1, quarantine.ProtectedItems);
        Assert.Equal(1, quarantine.CandidateExpiredItems);
        Assert.Equal(1, quarantine.UnknownOwnershipCount);
        Assert.True(File.Exists(manifest));
    }

    [Fact]
    public async Task Ret01_MissingDirectoriesAndLinks_NeverCreateDirectoriesAndRejectReparsePoints()
    {
        string uncreatedDataRoot = Path.Combine(_root, "nonexistent_data_root");
        string logsLink = Path.Combine(_root, "logs_link");
        string realLogs = Path.Combine(_root, "real_logs");
        Directory.CreateDirectory(realLogs);
        await File.WriteAllTextAsync(Path.Combine(realLogs, "stockanalyzer-20261230.log"), "secret");

        bool linkCreated = false;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c mklink /J \"{logsLink}\" \"{realLogs}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                proc?.WaitForExit();
                linkCreated = proc?.ExitCode == 0;
            }
            else
            {
                Directory.CreateSymbolicLink(logsLink, realLogs);
                linkCreated = true;
            }

            var service = new RetentionInventoryService(new FixedTimeProvider(FixedNowUtc));
            RetentionInventoryReport report = await service.InspectAsync(new RetentionInventoryRequest(
                DataRoot: uncreatedDataRoot,
                LogsDirectory: linkCreated ? logsLink : Path.Combine(_root, "missing_logs")));

            // Zero directory creation under non-existent data root.
            Assert.False(Directory.Exists(uncreatedDataRoot));
            Assert.False(report.AnyMutationPerformed);

            if (linkCreated)
            {
                var serilog = report.Owners.Single(o => o.Owner == RetentionOwnerKind.Serilog);
                Assert.True(serilog.RejectedLinkCount > 0);
                Assert.Contains("links_rejected", serilog.DiagnosticCodes);
                Assert.Equal(0, serilog.TotalItems);
            }
        }
        finally
        {
            if (linkCreated && Directory.Exists(logsLink))
            {
                Directory.Delete(logsLink, recursive: false);
            }
        }
    }

    private static IReadOnlyList<string> SnapshotFileSystemTree(string root)
        => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p =>
            {
                if (Directory.Exists(p))
                {
                    return "D|" + Path.GetRelativePath(root, p);
                }
                var fi = new FileInfo(p);
                return $"F|{Path.GetRelativePath(root, p)}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            })
            .ToArray();
}
