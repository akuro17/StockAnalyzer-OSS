using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Training;

namespace StockAnalyzer.Core.Services.Maintenance;

/// <summary>The ten canonical storage ownership domains inventoried under M09.</summary>
public enum RetentionOwnerKind
{
    Serilog = 0,
    Rl = 1,
    Monitoring = 2,
    Retraining = 3,
    Search = 4,
    NotesSnapshots = 5,
    PortfolioBackups = 6,
    ExternalArchive = 7,
    DrawingLocks = 8,
    Quarantine = 9,
}

/// <summary>Inputs pointing to explicit storage roots and optional read-only runtime probes.</summary>
public sealed record RetentionInventoryRequest(
    string DataRoot,
    string? LogsDirectory = null,
    string? RlRegistryRoot = null,
    string? RlRunRoot = null,
    string? MonitoringDirectory = null,
    string? RetrainingDirectory = null,
    string? SearchDirectory = null,
    string? NotesDirectory = null,
    string? PortfolioDirectory = null,
    string? PortfolioBackupsDirectory = null,
    string? DrawingLocksRoot = null,
    string? QuarantineDirectory = null,
    string? VacuumWorkspaceDirectory = null,
    IReadOnlySet<string>? ActiveSerilogFileNames = null,
    IReadOnlySet<string>? PinnedRlGenerationIds = null,
    IReadOnlySet<string>? ActiveRlGenerationIds = null,
    IReadOnlySet<string>? ApprovedInactiveQuarantinePayloads = null,
    bool? IsOffUiExecution = null,
    bool? WriterExclusionVerified = null,
    int? ActiveWriterCount = null,
    Func<string, long?>? FreeSpaceProvider = null,
    Func<string, string?>? VolumeRootProvider = null);

/// <summary>Single inspected file/generation entry inside an ownership domain.</summary>
public sealed record RetentionItemReport(
    string RelativeName,
    long Bytes,
    DateTimeOffset? ObservedTimestampUtc,
    bool IsProtected,
    string ClassificationReason,
    bool ExceedsCandidatePolicy);

/// <summary>Read-only column timestamp and outbox safety inventory of <c>monitoring.db</c>.</summary>
public sealed record SqliteTimestampColumnInventory(
    bool DatabaseExists,
    bool SchemaReadableWithoutSidecarMutation,
    IReadOnlyDictionary<string, IReadOnlyList<string>> TableTimestampColumns,
    IReadOnlyList<string> TablesWithoutTimestampColumns,
    long? PendingOutboxCount,
    long? MaturedOutcomesAged90DaysCount);

/// <summary>Per-owner non-mutating retention and eligibility report.</summary>
public sealed record RetentionOwnerInventoryReport(
    RetentionOwnerKind Owner,
    string PolicySummary,
    int? CandidateMaxCount,
    long? CandidateMaxBytes,
    int? CandidateMaxAgeDays,
    int TotalItems,
    int ProtectedItems,
    int CandidateExpiredItems,
    int UnknownOwnershipCount,
    int RejectedLinkCount,
    long TotalBytes,
    long ProtectedBytes,
    bool RetentionCapExceededProtected,
    bool HasWarningOnlyRetention,
    bool ZeroScheduledFileDeletion,
    IReadOnlyList<string> DiagnosticCodes,
    IReadOnlyList<RetentionItemReport> Items,
    SqliteTimestampColumnInventory? MonitoringSchemaInventory = null,
    SqliteDatabaseProbeReport? SqliteDatabaseProbe = null);

/// <summary>Complete read-only retention inventory across all ten ownership rows.</summary>
public sealed record RetentionInventoryReport(
    DateTimeOffset SnapshotUtc,
    IReadOnlyList<RetentionOwnerInventoryReport> Owners,
    bool AnyWalExceeds64MiB,
    bool AnyMutationPerformed);

/// <summary>
/// Strictly read-only M09 retention inventory and SQLite VACUUM eligibility reporter.
/// Never deletes, rotates, checkpoints, VACUUMs, creates directories, or creates SQLite sidecars.
/// </summary>
public sealed partial class RetentionInventoryService
{
    public const long MiB = SqliteVacuumEligibilityEvaluator.MiB;
    public const long GiB = SqliteVacuumEligibilityEvaluator.GiB;

    public const int SerilogMaxAgeDays = 30;
    public const long SerilogMaxBytes = 500L * MiB;
    public const int RlMaxGenerations = 5;
    public const long RlMaxBytes = 5L * GiB;
    public const int MonitoringCompletedMaxAgeDays = 90;
    public const int RetrainingCompletedJsonMaxAgeDays = 90;
    public static readonly TimeSpan RetrainingClaimCandidateAge = TimeSpan.FromHours(2);
    public const int SearchMaxBackupsPerFamily = 5;
    public const long SearchMaxBytesPerFamily = 200L * MiB;
    public const int PortfolioBackupsMaxGenerations = 20;
    public const int PortfolioBackupsProtectNewestCount = 5;
    public const long PortfolioBackupsMaxBytes = 500L * MiB;
    public const long ExternalArchiveSegmentRotateBytes = 50L * MiB;
    public const long ExternalArchiveAggregateMaxBytes = 500L * MiB;
    public const int ExternalArchiveClosedMaxAgeDays = 365;
    public const long QuarantineAdmissionThresholdBytes = OhlcQuarantineStore.DiagnosticBreakerMaxOwnedBytes;
    public const int QuarantineInactivePayloadMaxAgeDays = 30;

    private readonly TimeProvider _timeProvider;

    public RetentionInventoryService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    [GeneratedRegex(@"^stockanalyzer-(?:json-)?(.+)\.log$", RegexOptions.CultureInvariant)]
    private static partial Regex SerilogFilePattern();

    [GeneratedRegex(@"^(\d{8,})_(\d{8}T\d{9}Z)$", RegexOptions.CultureInvariant)]
    private static partial Regex PortfolioBackupFolderPattern();

    [GeneratedRegex(@"^(relations\.parquet|relations_override\.parquet)\.bak\.(\d{8}T\d{13}Z)\.([0-9a-fA-F]{32})$", RegexOptions.CultureInvariant)]
    private static partial Regex SearchApprovedBackupPattern();

    [GeneratedRegex(@"^notes\.db\.v\d+\..+\.bak$", RegexOptions.CultureInvariant)]
    private static partial Regex NotesSnapshotNdb01Pattern();

    [GeneratedRegex(@"^external_changes\.archive\.(\d{8}T\d{6,9}Z)\.jsonl$", RegexOptions.CultureInvariant)]
    private static partial Regex ExternalArchiveClosedSegmentPattern();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256HexPattern();

    /// <summary>Captures a single UTC snapshot and inventories all ten storage owners strictly read-only.</summary>
    public async Task<RetentionInventoryReport> InspectAsync(
        RetentionInventoryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.DataRoot))
        {
            throw new ArgumentException("DataRoot is required.", nameof(request));
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Snapshot UTC once for the entire report.
        DateTimeOffset snapshotUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        string dataRoot = Path.GetFullPath(request.DataRoot);

        string logsDir = string.IsNullOrWhiteSpace(request.LogsDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "logs")
            : Path.GetFullPath(request.LogsDirectory);
        string rlRegistryRoot = string.IsNullOrWhiteSpace(request.RlRegistryRoot)
            ? Path.Combine(dataRoot, PathDiscovery.ModelsFolderName)
            : Path.GetFullPath(request.RlRegistryRoot);
        string rlRunRoot = string.IsNullOrWhiteSpace(request.RlRunRoot)
            ? Path.Combine(dataRoot, RlFiles.TrainingFolder, RlFiles.RlFolder)
            : Path.GetFullPath(request.RlRunRoot);
        string retrainingDir = string.IsNullOrWhiteSpace(request.RetrainingDirectory)
            ? Path.Combine(dataRoot, RlFiles.TrainingFolder, "retraining")
            : Path.GetFullPath(request.RetrainingDirectory);
        string monitoringDir = string.IsNullOrWhiteSpace(request.MonitoringDirectory)
            ? Path.Combine(dataRoot, RlFiles.TrainingFolder, "monitoring")
            : Path.GetFullPath(request.MonitoringDirectory);
        string searchDir = string.IsNullOrWhiteSpace(request.SearchDirectory)
            ? Path.Combine(dataRoot, PathDiscovery.SearchFolderName)
            : Path.GetFullPath(request.SearchDirectory);
        string notesDir = string.IsNullOrWhiteSpace(request.NotesDirectory)
            ? Path.Combine(dataRoot, PathDiscovery.NotesFolderName)
            : Path.GetFullPath(request.NotesDirectory);
        string portfolioDir = string.IsNullOrWhiteSpace(request.PortfolioDirectory)
            ? Path.Combine(dataRoot, PathDiscovery.PortfoliosFolderName)
            : Path.GetFullPath(request.PortfolioDirectory);
        string portfolioBackupsDir = string.IsNullOrWhiteSpace(request.PortfolioBackupsDirectory)
            ? Path.Combine(dataRoot, PortfolioBackupManager.BackupsFolderName)
            : Path.GetFullPath(request.PortfolioBackupsDirectory);
        string drawingLocksRoot = string.IsNullOrWhiteSpace(request.DrawingLocksRoot)
            ? Path.Combine(dataRoot, "Drawings")
            : Path.GetFullPath(request.DrawingLocksRoot);
        string quarantineDir = string.IsNullOrWhiteSpace(request.QuarantineDirectory)
            ? Path.Combine(dataRoot, OhlcQuarantineStore.QuarantineFolderName)
            : Path.GetFullPath(request.QuarantineDirectory);

        var owners = new List<RetentionOwnerInventoryReport>(10)
        {
            InspectSerilog(logsDir, snapshotUtc, request.ActiveSerilogFileNames),
            InspectRl(rlRegistryRoot, rlRunRoot, snapshotUtc, request.PinnedRlGenerationIds, request.ActiveRlGenerationIds),
            await InspectMonitoringAsync(monitoringDir, snapshotUtc, request, cancellationToken).ConfigureAwait(false),
            InspectRetraining(retrainingDir, snapshotUtc),
            InspectSearch(searchDir, snapshotUtc),
            await InspectNotesSnapshotsAsync(notesDir, snapshotUtc, request, cancellationToken).ConfigureAwait(false),
            InspectPortfolioBackups(portfolioBackupsDir, snapshotUtc),
            InspectExternalArchive(portfolioDir, snapshotUtc),
            InspectDrawingLocks(drawingLocksRoot),
            InspectQuarantine(quarantineDir, snapshotUtc, request.ApprovedInactiveQuarantinePayloads),
        };

        bool anyWalOver64MiB = owners.Any(o => o.SqliteDatabaseProbe?.WalExceeds64MiBThreshold == true);

        return new RetentionInventoryReport(
            SnapshotUtc: snapshotUtc,
            Owners: owners.ToImmutableArray(),
            AnyWalExceeds64MiB: anyWalOver64MiB,
            AnyMutationPerformed: false);
    }

    private static RetentionOwnerInventoryReport InspectSerilog(
        string logsDir,
        DateTimeOffset snapshotUtc,
        IReadOnlySet<string>? explicitActiveNames)
    {
        var items = new List<RetentionItemReport>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        int unknownCount = 0;
        int linkCount = 0;

        if (HasReparsePoint(logsDir))
        {
            codes.Add("links_rejected");
            return EmptyWithError(RetentionOwnerKind.Serilog,
                "Expire closed files aged >=30d then enforce 500 MiB; protect active sinks.",
                null, SerilogMaxBytes, SerilogMaxAgeDays, unknownCount: 0, linkCount: 1, codes);
        }

        if (Directory.Exists(logsDir))
        {
            string utcStamp = snapshotUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            string localStamp = snapshotUtc.ToLocalTime().ToString("yyyyMMdd", CultureInfo.InvariantCulture);

            foreach (string entry in EnumerateSafeEntries(logsDir))
            {
                string name = Path.GetFileName(entry);
                if (IsReparsePointEntry(entry) || Directory.Exists(entry))
                {
                    if (IsReparsePointEntry(entry))
                    {
                        linkCount++;
                        codes.Add("links_rejected");
                    }
                    else
                    {
                        unknownCount++;
                        codes.Add("unknown_ownership_rejected");
                    }
                    continue;
                }

                Match match = SerilogFilePattern().Match(name);
                if (!match.Success)
                {
                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                    continue;
                }

                var fi = new FileInfo(entry);
                long bytes = fi.Length;
                DateTimeOffset mtime = new(fi.LastWriteTimeUtc, TimeSpan.Zero);
                string suffix = match.Groups[1].Value;
                bool isActive = (explicitActiveNames is not null && explicitActiveNames.Contains(name))
                    || string.Equals(suffix, utcStamp, StringComparison.Ordinal)
                    || string.Equals(suffix, localStamp, StringComparison.Ordinal)
                    || IsFileWriteLocked(entry);

                bool agedOut = !isActive && snapshotUtc - mtime >= TimeSpan.FromDays(SerilogMaxAgeDays);
                string reason = isActive ? "active_sink_protected"
                    : agedOut ? "closed_aged_30d_candidate"
                    : "closed_within_30d";

                items.Add(new RetentionItemReport(name, bytes, mtime, IsProtected: isActive, reason, ExceedsCandidatePolicy: agedOut));
            }
        }

        long protectedBytes = checked(items.Where(i => i.IsProtected).Sum(i => i.Bytes));
        long totalBytes = checked(items.Sum(i => i.Bytes));
        int candidateExpired = items.Count(i => i.ExceedsCandidatePolicy);

        // If closed files within 30d + remaining push total above 500 MiB, count oldest closed files toward cap without mutating.
        long remainingNonProtected = checked(items.Where(i => !i.IsProtected && !i.ExceedsCandidatePolicy).Sum(i => i.Bytes));
        bool totalOverCap = checked(protectedBytes + remainingNonProtected) > SerilogMaxBytes;
        bool protectedOverCap = protectedBytes > SerilogMaxBytes;

        if (protectedOverCap)
        {
            codes.Add("retention_cap_exceeded_protected");
        }
        else if (totalOverCap)
        {
            codes.Add("candidate_cap_exceeded");
        }

        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.Serilog,
            PolicySummary: "Expire closed files aged >=30d then enforce 500 MiB; protect active sinks.",
            CandidateMaxCount: null,
            CandidateMaxBytes: SerilogMaxBytes,
            CandidateMaxAgeDays: SerilogMaxAgeDays,
            TotalItems: items.Count,
            ProtectedItems: items.Count(i => i.IsProtected),
            CandidateExpiredItems: candidateExpired,
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: totalBytes,
            ProtectedBytes: protectedBytes,
            RetentionCapExceededProtected: protectedOverCap,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: items.OrderBy(i => i.RelativeName, StringComparer.Ordinal).ToImmutableArray());
    }

    private static RetentionOwnerInventoryReport InspectRl(
        string rlRegistryRoot,
        string rlRunRoot,
        DateTimeOffset snapshotUtc,
        IReadOnlySet<string>? pinnedIds,
        IReadOnlySet<string>? activeIds)
    {
        var items = new List<RetentionItemReport>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        int unknownCount = 0;
        int linkCount = 0;

        string rlModelsRoot = Path.Combine(rlRegistryRoot, RlFiles.RlFolder);
        if (HasReparsePoint(rlRegistryRoot) || HasReparsePoint(rlModelsRoot) || HasReparsePoint(rlRunRoot))
        {
            codes.Add("links_rejected");
            return EmptyWithError(RetentionOwnerKind.Rl,
                "Retain <=5 generations and <=5 GiB; protect pinned, active, and referenced generations.",
                RlMaxGenerations, RlMaxBytes, null, 0, 1, codes);
        }

        var referencedIds = new HashSet<string>(StringComparer.Ordinal);
        if (activeIds is not null)
        {
            referencedIds.UnionWith(activeIds);
        }

        // Read active & rollback pointer files strictly read-only when present.
        foreach (string pointerName in new[]
        {
            RlFiles.Active,
            RlFiles.Active + ".bak",
            RlContinuousContract.ActiveFile,
            RlContinuousContract.ActiveFile + ".bak",
        })
        {
            string pointerPath = Path.Combine(rlModelsRoot, pointerName);
            if (!File.Exists(pointerPath))
            {
                continue;
            }
            if (IsReparsePointEntry(pointerPath))
            {
                linkCount++;
                codes.Add("links_rejected");
                continue;
            }

            TryCollectRlPointerReferences(pointerPath, referencedIds);
        }

        var generations = new List<(string Id, long Bytes, DateTimeOffset TimestampUtc, bool IsProtected, string Reason)>();
        if (Directory.Exists(rlModelsRoot))
        {
            foreach (string entry in EnumerateSafeEntries(rlModelsRoot))
            {
                string name = Path.GetFileName(entry);
                if (IsReparsePointEntry(entry))
                {
                    linkCount++;
                    codes.Add("links_rejected");
                    continue;
                }

                if (File.Exists(entry))
                {
                    if (name is RlFiles.Active or (RlFiles.Active + ".bak")
                        or RlContinuousContract.ActiveFile or (RlContinuousContract.ActiveFile + ".bak"))
                    {
                        var pfi = new FileInfo(entry);
                        items.Add(new RetentionItemReport(name, pfi.Length, new DateTimeOffset(pfi.LastWriteTimeUtc, TimeSpan.Zero), true, "rl_pointer_protected", false));
                        continue;
                    }

                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                    continue;
                }

                if (!Sha256HexPattern().IsMatch(name))
                {
                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                    continue;
                }

                (long genBytes, DateTimeOffset newestUtc, bool hadLink) = MeasureDirectoryTreeReadOnly(entry);
                if (hadLink)
                {
                    linkCount++;
                    codes.Add("links_rejected");
                    continue;
                }

                bool isPinned = pinnedIds is not null && pinnedIds.Contains(name);
                bool isReferenced = referencedIds.Contains(name);
                bool isProtected = isPinned || isReferenced;
                string reason = isPinned ? "pinned_generation_protected"
                    : isReferenced ? "active_or_referenced_generation_protected"
                    : "unreferenced_generation";
                generations.Add((name, genBytes, newestUtc == DateTimeOffset.MinValue ? snapshotUtc : newestUtc, isProtected, reason));
            }
        }

        // Evaluate count (<=5) and byte (<=5 GiB) candidate policies across generations newest-first.
        int keptUnprotected = 0;
        long runningProtectedBytes = generations.Where(g => g.IsProtected).Sum(g => g.Bytes);
        int protectedGenerationCount = generations.Count(g => g.IsProtected);
        long runningTotalBytes = runningProtectedBytes;
        int unprotectedSlotsRemaining = Math.Max(0, RlMaxGenerations - protectedGenerationCount);

        foreach (var gen in generations.OrderByDescending(g => g.TimestampUtc).ThenBy(g => g.Id, StringComparer.Ordinal))
        {
            if (gen.IsProtected)
            {
                items.Add(new RetentionItemReport(gen.Id, gen.Bytes, gen.TimestampUtc, true, gen.Reason, false));
                continue;
            }

            bool exceedsCount = keptUnprotected >= unprotectedSlotsRemaining;
            bool exceedsBytes = checked(runningTotalBytes + gen.Bytes) > RlMaxBytes;
            bool exceeds = exceedsCount || exceedsBytes;
            if (!exceeds)
            {
                keptUnprotected++;
                runningTotalBytes = checked(runningTotalBytes + gen.Bytes);
            }

            items.Add(new RetentionItemReport(
                gen.Id,
                gen.Bytes,
                gen.TimestampUtc,
                IsProtected: false,
                exceeds ? "candidate_excess_over_rl_cap" : "within_rl_cap",
                ExceedsCandidatePolicy: exceeds));
        }

        long totalBytes = checked(items.Sum(i => i.Bytes));
        long protectedBytes = checked(items.Where(i => i.IsProtected).Sum(i => i.Bytes));
        bool protectedOverCap = protectedGenerationCount > RlMaxGenerations || runningProtectedBytes > RlMaxBytes;
        if (protectedOverCap)
        {
            codes.Add("retention_cap_exceeded_protected");
        }

        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.Rl,
            PolicySummary: "Retain <=5 generations and <=5 GiB; protect pinned, active, and referenced generations.",
            CandidateMaxCount: RlMaxGenerations,
            CandidateMaxBytes: RlMaxBytes,
            CandidateMaxAgeDays: null,
            TotalItems: items.Count,
            ProtectedItems: items.Count(i => i.IsProtected),
            CandidateExpiredItems: items.Count(i => i.ExceedsCandidatePolicy),
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: totalBytes,
            ProtectedBytes: protectedBytes,
            RetentionCapExceededProtected: protectedOverCap,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: items.OrderBy(i => i.RelativeName, StringComparer.Ordinal).ToImmutableArray());
    }

    private static async Task<RetentionOwnerInventoryReport> InspectMonitoringAsync(
        string monitoringDir,
        DateTimeOffset snapshotUtc,
        RetentionInventoryRequest request,
        CancellationToken ct)
    {
        var items = new List<RetentionItemReport>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        int unknownCount = 0;
        int linkCount = 0;

        string dbPath = Path.Combine(monitoringDir, "monitoring.db");
        if (HasReparsePoint(monitoringDir) || HasReparsePoint(dbPath))
        {
            codes.Add("links_rejected");
            var rejectedProbe = await SqliteVacuumEligibilityEvaluator.ProbeDatabaseAsync(
                dbPath, request.VacuumWorkspaceDirectory, request.IsOffUiExecution, request.WriterExclusionVerified,
                request.ActiveWriterCount, request.FreeSpaceProvider, request.VolumeRootProvider, ct).ConfigureAwait(false);
            return new RetentionOwnerInventoryReport(
                RetentionOwnerKind.Monitoring,
                "Expire approved completed rows aged >=90d, never pending outbox; require timestamp-column inventory first.",
                null, null, MonitoringCompletedMaxAgeDays,
                0, 0, 0, 0, 1, 0, 0, false, false, false,
                codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
                Array.Empty<RetentionItemReport>(),
                new SqliteTimestampColumnInventory(false, false, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal), Array.Empty<string>(), null, null),
                rejectedProbe);
        }

        if (Directory.Exists(monitoringDir))
        {
            foreach (string entry in EnumerateSafeEntries(monitoringDir))
            {
                string name = Path.GetFileName(entry);
                if (IsReparsePointEntry(entry))
                {
                    linkCount++;
                    codes.Add("links_rejected");
                    continue;
                }

                if (File.Exists(entry) && name is "monitoring.db" or "monitoring.db-wal" or "monitoring.db-shm")
                {
                    var fi = new FileInfo(entry);
                    items.Add(new RetentionItemReport(name, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero), true, "monitoring_store_protected", false));
                }
                else
                {
                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                }
            }
        }

        SqliteDatabaseProbeReport probe = await SqliteVacuumEligibilityEvaluator.ProbeDatabaseAsync(
            dbPath, request.VacuumWorkspaceDirectory, request.IsOffUiExecution, request.WriterExclusionVerified,
            request.ActiveWriterCount, request.FreeSpaceProvider, request.VolumeRootProvider, ct).ConfigureAwait(false);

        if (probe.WalExceeds64MiBThreshold)
        {
            codes.Add("wal_exceeds_64mib");
        }

        if (!probe.Eligibility.IsEligible)
        {
            codes.Add(probe.Eligibility.Outcome);
        }

        SqliteTimestampColumnInventory schemaInventory = await InspectMonitoringSchemaAsync(dbPath, snapshotUtc, ct).ConfigureAwait(false);
        if (schemaInventory.DatabaseExists && !schemaInventory.SchemaReadableWithoutSidecarMutation)
        {
            codes.Add("timestamp_inventory_incomplete");
        }
        else if (schemaInventory.TablesWithoutTimestampColumns.Count > 0)
        {
            codes.Add("tables_missing_timestamp_column");
        }

        long totalBytes = checked(items.Sum(i => i.Bytes));
        long protectedBytes = checked(items.Where(i => i.IsProtected).Sum(i => i.Bytes));
        int candidateCompletedRows = checked((int)Math.Min(int.MaxValue, schemaInventory.MaturedOutcomesAged90DaysCount ?? 0L));

        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.Monitoring,
            PolicySummary: "Expire approved completed rows aged >=90d, never pending outbox; require timestamp-column inventory first.",
            CandidateMaxCount: null,
            CandidateMaxBytes: null,
            CandidateMaxAgeDays: MonitoringCompletedMaxAgeDays,
            TotalItems: items.Count,
            ProtectedItems: items.Count(i => i.IsProtected),
            CandidateExpiredItems: candidateCompletedRows,
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: totalBytes,
            ProtectedBytes: protectedBytes,
            RetentionCapExceededProtected: false,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: items.OrderBy(i => i.RelativeName, StringComparer.Ordinal).ToImmutableArray(),
            MonitoringSchemaInventory: schemaInventory,
            SqliteDatabaseProbe: probe);
    }

    private static RetentionOwnerInventoryReport InspectRetraining(string retrainingDir, DateTimeOffset snapshotUtc)
    {
        var items = new List<RetentionItemReport>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        int unknownCount = 0;
        int linkCount = 0;

        if (HasReparsePoint(retrainingDir))
        {
            codes.Add("links_rejected");
            return EmptyWithError(RetentionOwnerKind.Retraining,
                "Completed JSON >=90d; claim >=2h is candidate only pending M05 owner absence.",
                null, null, RetrainingCompletedJsonMaxAgeDays, 0, 1, codes);
        }

        if (Directory.Exists(retrainingDir))
        {
            foreach (string entry in EnumerateSafeEntries(retrainingDir))
            {
                string name = Path.GetFileName(entry);
                if (IsReparsePointEntry(entry))
                {
                    linkCount++;
                    codes.Add("links_rejected");
                    continue;
                }

                if (File.Exists(entry) && name is "schedule.json" or "schedule.lock")
                {
                    var fi = new FileInfo(entry);
                    items.Add(new RetentionItemReport(name, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero), true, "retraining_control_protected", false));
                    continue;
                }

                if (Directory.Exists(entry) && string.Equals(name, "occurrences", StringComparison.Ordinal))
                {
                    foreach (string jobDir in EnumerateSafeEntries(entry))
                    {
                        if (IsReparsePointEntry(jobDir))
                        {
                            linkCount++;
                            codes.Add("links_rejected");
                            continue;
                        }
                        if (!Directory.Exists(jobDir))
                        {
                            unknownCount++;
                            codes.Add("unknown_ownership_rejected");
                            continue;
                        }

                        string jobId = Path.GetFileName(jobDir);
                        foreach (string occFile in EnumerateSafeEntries(jobDir))
                        {
                            if (IsReparsePointEntry(occFile) || Directory.Exists(occFile))
                            {
                                if (IsReparsePointEntry(occFile)) { linkCount++; codes.Add("links_rejected"); }
                                else { unknownCount++; codes.Add("unknown_ownership_rejected"); }
                                continue;
                            }

                            string fileName = Path.GetFileName(occFile);
                            string ext = Path.GetExtension(fileName);
                            string rel = $"occurrences/{jobId}/{fileName}";
                            var fi = new FileInfo(occFile);
                            var mtime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);

                            if (ext == ".owner")
                            {
                                items.Add(new RetentionItemReport(rel, fi.Length, mtime, true, "retraining_owner_lease_protected", false));
                            }
                            else if (ext == ".claim")
                            {
                                bool candidateClaim = snapshotUtc - mtime >= RetrainingClaimCandidateAge;
                                items.Add(new RetentionItemReport(rel, fi.Length, mtime, !candidateClaim,
                                    candidateClaim ? "claim_aged_2h_candidate_requires_m05_owner_absence" : "active_claim_within_2h",
                                    candidateClaim));
                            }
                            else if (ext == ".json")
                            {
                                bool terminalAged = TryReadTerminalRetrainingOccurrenceAged(occFile, snapshotUtc);
                                items.Add(new RetentionItemReport(rel, fi.Length, mtime, !terminalAged,
                                    terminalAged ? "completed_journal_aged_90d_candidate" : "retraining_journal_protected",
                                    terminalAged));
                            }
                            else
                            {
                                unknownCount++;
                                codes.Add("unknown_ownership_rejected");
                            }
                        }
                    }
                    continue;
                }

                unknownCount++;
                codes.Add("unknown_ownership_rejected");
            }
        }

        long totalBytes = checked(items.Sum(i => i.Bytes));
        long protectedBytes = checked(items.Where(i => i.IsProtected).Sum(i => i.Bytes));

        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.Retraining,
            PolicySummary: "Completed JSON >=90d; claim >=2h is candidate only pending M05 owner absence.",
            CandidateMaxCount: null,
            CandidateMaxBytes: null,
            CandidateMaxAgeDays: RetrainingCompletedJsonMaxAgeDays,
            TotalItems: items.Count,
            ProtectedItems: items.Count(i => i.IsProtected),
            CandidateExpiredItems: items.Count(i => i.ExceedsCandidatePolicy),
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: totalBytes,
            ProtectedBytes: protectedBytes,
            RetentionCapExceededProtected: false,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: items.OrderBy(i => i.RelativeName, StringComparer.Ordinal).ToImmutableArray());
    }

    private static RetentionOwnerInventoryReport InspectSearch(string searchDir, DateTimeOffset snapshotUtc)
    {
        var items = new List<RetentionItemReport>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        int unknownCount = 0;
        int linkCount = 0;

        if (HasReparsePoint(searchDir))
        {
            codes.Add("links_rejected");
            return EmptyWithError(RetentionOwnerKind.Search,
                "<=5 generations and <=200 MiB per approved backup family; keep latest one.",
                SearchMaxBackupsPerFamily, SearchMaxBytesPerFamily, null, 0, 1, codes);
        }

        var backupsByFamily = new Dictionary<string, List<(string Name, string Stamp, long Bytes, DateTimeOffset TimestampUtc)>>(StringComparer.Ordinal);

        if (Directory.Exists(searchDir))
        {
            foreach (string entry in EnumerateSafeEntries(searchDir))
            {
                string name = Path.GetFileName(entry);
                if (IsReparsePointEntry(entry))
                {
                    linkCount++;
                    codes.Add("links_rejected");
                    continue;
                }

                if (Directory.Exists(entry))
                {
                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                    continue;
                }

                var fi = new FileInfo(entry);
                var mtime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);

                if (name is "relations.parquet" or "relations_override.parquet" or "search_store.lock" or "ticker_search_index.bin")
                {
                    items.Add(new RetentionItemReport(name, fi.Length, mtime, true, "search_live_store_protected", false));
                    continue;
                }

                Match backupMatch = SearchApprovedBackupPattern().Match(name);
                if (!backupMatch.Success)
                {
                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                    continue;
                }

                string family = backupMatch.Groups[1].Value;
                string stamp = backupMatch.Groups[2].Value;
                if (!backupsByFamily.TryGetValue(family, out var list))
                {
                    backupsByFamily[family] = list = new();
                }
                list.Add((name, stamp, fi.Length, mtime));
            }
        }

        bool protectedOverCap = false;
        foreach (var (_, familyBackups) in backupsByFamily.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var ordered = familyBackups
                .OrderByDescending(b => b.Stamp, StringComparer.Ordinal)
                .ThenBy(b => b.Name, StringComparer.Ordinal)
                .ToList();

            long cumulativeBytes = 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                var b = ordered[i];
                bool isLatest = i == 0;
                bool exceedsCount = i >= SearchMaxBackupsPerFamily;
                bool exceedsBytes = checked(cumulativeBytes + b.Bytes) > SearchMaxBytesPerFamily;

                if (isLatest)
                {
                    cumulativeBytes = checked(cumulativeBytes + b.Bytes);
                    if (b.Bytes > SearchMaxBytesPerFamily)
                    {
                        protectedOverCap = true;
                    }
                    items.Add(new RetentionItemReport(b.Name, b.Bytes, b.TimestampUtc, true, "latest_backup_protected", false));
                }
                else
                {
                    bool exceeds = exceedsCount || exceedsBytes;
                    if (!exceeds)
                    {
                        cumulativeBytes = checked(cumulativeBytes + b.Bytes);
                    }
                    items.Add(new RetentionItemReport(
                        b.Name,
                        b.Bytes,
                        b.TimestampUtc,
                        IsProtected: false,
                        exceeds ? "backup_family_cap_exceeded_candidate" : "within_backup_family_cap",
                        ExceedsCandidatePolicy: exceeds));
                }
            }
        }

        if (protectedOverCap)
        {
            codes.Add("retention_cap_exceeded_protected");
        }

        long totalBytes = checked(items.Sum(i => i.Bytes));
        long protectedBytes = checked(items.Where(i => i.IsProtected).Sum(i => i.Bytes));

        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.Search,
            PolicySummary: "<=5 generations and <=200 MiB per approved backup family; keep latest one.",
            CandidateMaxCount: SearchMaxBackupsPerFamily,
            CandidateMaxBytes: SearchMaxBytesPerFamily,
            CandidateMaxAgeDays: null,
            TotalItems: items.Count,
            ProtectedItems: items.Count(i => i.IsProtected),
            CandidateExpiredItems: items.Count(i => i.ExceedsCandidatePolicy),
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: totalBytes,
            ProtectedBytes: protectedBytes,
            RetentionCapExceededProtected: protectedOverCap,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: items.OrderBy(i => i.RelativeName, StringComparer.Ordinal).ToImmutableArray());
    }

    private static async Task<RetentionOwnerInventoryReport> InspectNotesSnapshotsAsync(
        string notesDir,
        DateTimeOffset snapshotUtc,
        RetentionInventoryRequest request,
        CancellationToken ct)
    {
        var items = new List<RetentionItemReport>();
        var codes = new HashSet<string>(StringComparer.Ordinal) { "ndb01_warn_only_retain_all" };
        int unknownCount = 0;
        int linkCount = 0;

        string dbPath = Path.Combine(notesDir, "notes.db");
        if (HasReparsePoint(notesDir) || HasReparsePoint(dbPath))
        {
            codes.Add("links_rejected");
            var rejectedProbe = await SqliteVacuumEligibilityEvaluator.ProbeDatabaseAsync(
                dbPath, request.VacuumWorkspaceDirectory, request.IsOffUiExecution, request.WriterExclusionVerified,
                request.ActiveWriterCount, request.FreeSpaceProvider, request.VolumeRootProvider, ct).ConfigureAwait(false);
            return new RetentionOwnerInventoryReport(
                RetentionOwnerKind.NotesSnapshots,
                "Warn only; retain all Notes snapshots under NDB01 (ESC-09).",
                null, null, null,
                0, 0, 0, 0, 1, 0, 0, false, true, false,
                codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
                Array.Empty<RetentionItemReport>(),
                SqliteDatabaseProbe: rejectedProbe);
        }

        if (Directory.Exists(notesDir))
        {
            foreach (string entry in EnumerateSafeEntries(notesDir))
            {
                string name = Path.GetFileName(entry);
                if (IsReparsePointEntry(entry) || Directory.Exists(entry))
                {
                    if (IsReparsePointEntry(entry)) { linkCount++; codes.Add("links_rejected"); }
                    else { unknownCount++; codes.Add("unknown_ownership_rejected"); }
                    continue;
                }

                var fi = new FileInfo(entry);
                var mtime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
                if (name is "notes.db" or "notes.db-wal" or "notes.db-shm")
                {
                    items.Add(new RetentionItemReport(name, fi.Length, mtime, true, "notes_db_protected", false));
                }
                else if (NotesSnapshotNdb01Pattern().IsMatch(name) || (name.StartsWith("notes.db.", StringComparison.Ordinal) && name.EndsWith(".bak", StringComparison.Ordinal)))
                {
                    // ESC-09 NDB01: retain all snapshots (warn only; zero deletion candidates).
                    items.Add(new RetentionItemReport(name, fi.Length, mtime, true, "ndb01_snapshot_retained", false));
                }
                else
                {
                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                }
            }
        }

        SqliteDatabaseProbeReport probe = await SqliteVacuumEligibilityEvaluator.ProbeDatabaseAsync(
            dbPath, request.VacuumWorkspaceDirectory, request.IsOffUiExecution, request.WriterExclusionVerified,
            request.ActiveWriterCount, request.FreeSpaceProvider, request.VolumeRootProvider, ct).ConfigureAwait(false);

        if (probe.WalExceeds64MiBThreshold)
        {
            codes.Add("wal_exceeds_64mib");
        }

        if (!probe.Eligibility.IsEligible)
        {
            codes.Add(probe.Eligibility.Outcome);
        }

        long totalBytes = checked(items.Sum(i => i.Bytes));
        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.NotesSnapshots,
            PolicySummary: "Warn only; retain all Notes snapshots under NDB01 (ESC-09).",
            CandidateMaxCount: null,
            CandidateMaxBytes: null,
            CandidateMaxAgeDays: null,
            TotalItems: items.Count,
            ProtectedItems: items.Count,
            CandidateExpiredItems: 0,
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: totalBytes,
            ProtectedBytes: totalBytes,
            RetentionCapExceededProtected: false,
            HasWarningOnlyRetention: true,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: items.OrderBy(i => i.RelativeName, StringComparer.Ordinal).ToImmutableArray(),
            SqliteDatabaseProbe: probe);
    }

    private static RetentionOwnerInventoryReport InspectPortfolioBackups(string backupsDir, DateTimeOffset snapshotUtc)
    {
        var items = new List<RetentionItemReport>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        int unknownCount = 0;
        int linkCount = 0;

        if (HasReparsePoint(backupsDir))
        {
            codes.Add("links_rejected");
            return EmptyWithError(RetentionOwnerKind.PortfolioBackups,
                "<=20 generations and <=500 MiB; protect newest 5 in numeric generation order.",
                PortfolioBackupsMaxGenerations, PortfolioBackupsMaxBytes, null, 0, 1, codes);
        }

        var backups = new List<(string Name, long GenerationNumber, long Bytes, DateTimeOffset TimestampUtc)>();
        if (Directory.Exists(backupsDir))
        {
            foreach (string entry in EnumerateSafeEntries(backupsDir))
            {
                string name = Path.GetFileName(entry);
                if (IsReparsePointEntry(entry))
                {
                    linkCount++;
                    codes.Add("links_rejected");
                    continue;
                }

                if (!Directory.Exists(entry))
                {
                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                    continue;
                }

                Match match = PortfolioBackupFolderPattern().Match(name);
                if (!match.Success || !long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long genNumber))
                {
                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                    continue;
                }

                (long folderBytes, DateTimeOffset newestUtc, bool hadLink) = MeasureDirectoryTreeReadOnly(entry);
                if (hadLink)
                {
                    linkCount++;
                    codes.Add("links_rejected");
                    continue;
                }

                backups.Add((name, genNumber, folderBytes, newestUtc == DateTimeOffset.MinValue ? snapshotUtc : newestUtc));
            }
        }

        // Preserve strict numeric descending ordering.
        var ordered = backups.OrderByDescending(b => b.GenerationNumber).ThenBy(b => b.Name, StringComparer.Ordinal).ToList();
        long cumulativeBytes = 0;
        long protectedBytes = 0;

        for (int i = 0; i < ordered.Count; i++)
        {
            var b = ordered[i];
            bool isProtected = i < PortfolioBackupsProtectNewestCount;
            if (isProtected)
            {
                protectedBytes = checked(protectedBytes + b.Bytes);
                cumulativeBytes = checked(cumulativeBytes + b.Bytes);
                items.Add(new RetentionItemReport(b.Name, b.Bytes, b.TimestampUtc, true, "newest_5_protected", false));
            }
            else
            {
                bool exceedsCount = i >= PortfolioBackupsMaxGenerations;
                bool exceedsBytes = checked(cumulativeBytes + b.Bytes) > PortfolioBackupsMaxBytes;
                bool exceeds = exceedsCount || exceedsBytes;
                if (!exceeds)
                {
                    cumulativeBytes = checked(cumulativeBytes + b.Bytes);
                }
                items.Add(new RetentionItemReport(
                    b.Name,
                    b.Bytes,
                    b.TimestampUtc,
                    IsProtected: false,
                    exceeds ? "portfolio_backup_cap_exceeded_candidate" : "within_portfolio_backup_cap",
                    ExceedsCandidatePolicy: exceeds));
            }
        }

        bool protectedOverCap = protectedBytes > PortfolioBackupsMaxBytes;
        if (protectedOverCap)
        {
            codes.Add("retention_cap_exceeded_protected");
        }

        long totalBytes = checked(items.Sum(i => i.Bytes));

        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.PortfolioBackups,
            PolicySummary: "<=20 generations and <=500 MiB; protect newest 5 in numeric generation order.",
            CandidateMaxCount: PortfolioBackupsMaxGenerations,
            CandidateMaxBytes: PortfolioBackupsMaxBytes,
            CandidateMaxAgeDays: null,
            TotalItems: items.Count,
            ProtectedItems: items.Count(i => i.IsProtected),
            CandidateExpiredItems: items.Count(i => i.ExceedsCandidatePolicy),
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: totalBytes,
            ProtectedBytes: protectedBytes,
            RetentionCapExceededProtected: protectedOverCap,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: items.ToImmutableArray());
    }

    private static RetentionOwnerInventoryReport InspectExternalArchive(string portfolioDir, DateTimeOffset snapshotUtc)
    {
        var items = new List<RetentionItemReport>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        int unknownCount = 0;
        int linkCount = 0;

        if (HasReparsePoint(portfolioDir))
        {
            codes.Add("links_rejected");
            return EmptyWithError(RetentionOwnerKind.ExternalArchive,
                "Rotate before append >50 MiB, closed segments >=365d or aggregate >500 MiB; protect current segment.",
                null, ExternalArchiveAggregateMaxBytes, ExternalArchiveClosedMaxAgeDays, 0, 1, codes);
        }

        if (Directory.Exists(portfolioDir))
        {
            var closedSegments = new List<(string Name, long Bytes, DateTimeOffset TimestampUtc)>();
            long currentBytes = 0;

            foreach (string entry in EnumerateSafeEntries(portfolioDir))
            {
                string name = Path.GetFileName(entry);
                if (IsReparsePointEntry(entry))
                {
                    if (name.StartsWith("external_changes.archive", StringComparison.Ordinal))
                    {
                        linkCount++;
                        codes.Add("links_rejected");
                    }
                    continue;
                }

                if (string.Equals(name, UserPortfolioRepository.ExternalChangesArchiveFileName, StringComparison.Ordinal))
                {
                    if (Directory.Exists(entry))
                    {
                        unknownCount++;
                        codes.Add("unknown_ownership_rejected");
                        continue;
                    }

                    var fi = new FileInfo(entry);
                    currentBytes = fi.Length;
                    var mtime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
                    if (currentBytes >= ExternalArchiveSegmentRotateBytes)
                    {
                        codes.Add("rotation_threshold_exceeded");
                    }
                    items.Add(new RetentionItemReport(name, currentBytes, mtime, true, "current_segment_protected", false));
                }
                else if (name.StartsWith("external_changes.archive", StringComparison.Ordinal))
                {
                    if (Directory.Exists(entry) || !ExternalArchiveClosedSegmentPattern().IsMatch(name))
                    {
                        unknownCount++;
                        codes.Add("unknown_ownership_rejected");
                        continue;
                    }

                    var fi = new FileInfo(entry);
                    closedSegments.Add((name, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero)));
                }
            }

            long aggregateBytes = currentBytes;
            foreach (var seg in closedSegments.OrderByDescending(s => s.TimestampUtc).ThenBy(s => s.Name, StringComparer.Ordinal))
            {
                bool agedOut = snapshotUtc - seg.TimestampUtc >= TimeSpan.FromDays(ExternalArchiveClosedMaxAgeDays);
                bool overAggregate = checked(aggregateBytes + seg.Bytes) > ExternalArchiveAggregateMaxBytes;
                bool exceeds = agedOut || overAggregate;
                if (!exceeds)
                {
                    aggregateBytes = checked(aggregateBytes + seg.Bytes);
                }
                items.Add(new RetentionItemReport(
                    seg.Name,
                    seg.Bytes,
                    seg.TimestampUtc,
                    IsProtected: false,
                    exceeds ? "closed_segment_cap_or_age_candidate" : "closed_segment_within_policy",
                    ExceedsCandidatePolicy: exceeds));
            }
        }

        long protectedBytes = checked(items.Where(i => i.IsProtected).Sum(i => i.Bytes));
        bool protectedOverCap = protectedBytes > ExternalArchiveAggregateMaxBytes;
        if (protectedOverCap)
        {
            codes.Add("retention_cap_exceeded_protected");
        }

        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.ExternalArchive,
            PolicySummary: "Rotate before append >50 MiB, closed segments >=365d or aggregate >500 MiB; protect current segment.",
            CandidateMaxCount: null,
            CandidateMaxBytes: ExternalArchiveAggregateMaxBytes,
            CandidateMaxAgeDays: ExternalArchiveClosedMaxAgeDays,
            TotalItems: items.Count,
            ProtectedItems: items.Count(i => i.IsProtected),
            CandidateExpiredItems: items.Count(i => i.ExceedsCandidatePolicy),
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: checked(items.Sum(i => i.Bytes)),
            ProtectedBytes: protectedBytes,
            RetentionCapExceededProtected: protectedOverCap,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: items.OrderBy(i => i.RelativeName, StringComparer.Ordinal).ToImmutableArray());
    }

    private static RetentionOwnerInventoryReport InspectDrawingLocks(string drawingLocksRoot)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal) { "refcount_only_never_scheduled_delete" };
        int linkCount = 0;

        if (HasReparsePoint(drawingLocksRoot))
        {
            linkCount = 1;
            codes.Add("links_rejected");
        }

        int activeTrackedLocks = SerializedPathGate.CountTrackedUnder(drawingLocksRoot);

        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.DrawingLocks,
            PolicySummary: "Release by refcount only under M05; never scheduled file deletion.",
            CandidateMaxCount: null,
            CandidateMaxBytes: null,
            CandidateMaxAgeDays: null,
            TotalItems: activeTrackedLocks,
            ProtectedItems: activeTrackedLocks,
            CandidateExpiredItems: 0,
            UnknownOwnershipCount: 0,
            RejectedLinkCount: linkCount,
            TotalBytes: 0,
            ProtectedBytes: 0,
            RetentionCapExceededProtected: false,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: true,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: Array.Empty<RetentionItemReport>());
    }

    private static RetentionOwnerInventoryReport InspectQuarantine(
        string quarantineDir,
        DateTimeOffset snapshotUtc,
        IReadOnlySet<string>? approvedInactivePayloads)
    {
        var items = new List<RetentionItemReport>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        int unknownCount = 0;
        int linkCount = 0;

        if (HasReparsePoint(quarantineDir))
        {
            codes.Add("links_rejected");
            return EmptyWithError(RetentionOwnerKind.Quarantine,
                "M06 admission >=100 MiB; only separately approved inactive payloads age out >=30d; never delete active manifest.",
                null, QuarantineAdmissionThresholdBytes, QuarantineInactivePayloadMaxAgeDays, 0, 1, codes);
        }

        if (Directory.Exists(quarantineDir))
        {
            foreach (string entry in EnumerateSafeEntries(quarantineDir))
            {
                string name = Path.GetFileName(entry);
                if (IsReparsePointEntry(entry))
                {
                    linkCount++;
                    codes.Add("links_rejected");
                    continue;
                }

                if (string.Equals(name, OhlcQuarantineStore.ManifestFileName, StringComparison.Ordinal))
                {
                    if (Directory.Exists(entry))
                    {
                        unknownCount++;
                        codes.Add("unknown_ownership_rejected");
                        continue;
                    }
                    var fi = new FileInfo(entry);
                    items.Add(new RetentionItemReport(name, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero), true, "active_manifest_protected", false));
                }
                else if (approvedInactivePayloads is not null && approvedInactivePayloads.Contains(name))
                {
                    long bytes;
                    DateTimeOffset mtime;
                    if (Directory.Exists(entry))
                    {
                        bool hadLink;
                        (bytes, mtime, hadLink) = MeasureDirectoryTreeReadOnly(entry);
                        if (hadLink) { linkCount++; codes.Add("links_rejected"); continue; }
                    }
                    else
                    {
                        var fi = new FileInfo(entry);
                        bytes = fi.Length;
                        mtime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
                    }

                    bool agedOut = snapshotUtc - mtime >= TimeSpan.FromDays(QuarantineInactivePayloadMaxAgeDays);
                    items.Add(new RetentionItemReport(
                        name,
                        bytes,
                        mtime,
                        IsProtected: !agedOut,
                        agedOut ? "approved_inactive_payload_aged_30d_candidate" : "approved_inactive_payload_protected",
                        ExceedsCandidatePolicy: agedOut));
                }
                else
                {
                    unknownCount++;
                    codes.Add("unknown_ownership_rejected");
                }
            }
        }

        long protectedBytes = checked(items.Where(i => i.IsProtected).Sum(i => i.Bytes));
        long totalBytes = checked(items.Sum(i => i.Bytes));
        bool protectedOverCap = protectedBytes > QuarantineAdmissionThresholdBytes;
        if (protectedOverCap)
        {
            codes.Add("retention_cap_exceeded_protected");
        }
        else if (totalBytes >= QuarantineAdmissionThresholdBytes)
        {
            codes.Add("quarantine_admission_threshold_reached");
        }

        return new RetentionOwnerInventoryReport(
            Owner: RetentionOwnerKind.Quarantine,
            PolicySummary: "M06 admission >=100 MiB; only separately approved inactive payloads age out >=30d; never delete active manifest.",
            CandidateMaxCount: null,
            CandidateMaxBytes: QuarantineAdmissionThresholdBytes,
            CandidateMaxAgeDays: QuarantineInactivePayloadMaxAgeDays,
            TotalItems: items.Count,
            ProtectedItems: items.Count(i => i.IsProtected),
            CandidateExpiredItems: items.Count(i => i.ExceedsCandidatePolicy),
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: totalBytes,
            ProtectedBytes: protectedBytes,
            RetentionCapExceededProtected: protectedOverCap,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: items.OrderBy(i => i.RelativeName, StringComparer.Ordinal).ToImmutableArray());
    }

    private static async Task<SqliteTimestampColumnInventory> InspectMonitoringSchemaAsync(
        string dbPath,
        DateTimeOffset snapshotUtc,
        CancellationToken ct)
    {
        if (!File.Exists(dbPath) || HasReparsePoint(dbPath))
        {
            return new SqliteTimestampColumnInventory(
                false, false, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal), Array.Empty<string>(), null, null);
        }

        // Do not open WAL without SHM so SQLite Mode=ReadOnly never risks creating sidecars.
        bool walExists = File.Exists(dbPath + "-wal");
        bool shmExists = File.Exists(dbPath + "-shm");
        if (walExists && !shmExists)
        {
            return new SqliteTimestampColumnInventory(
                true, false, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal), Array.Empty<string>(), null, null);
        }

        try
        {
            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString();

            await using var conn = new SqliteConnection(cs);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            var tableNames = new List<string>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
                await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    tableNames.Add(reader.GetString(0));
                }
            }

            var timestampColumns = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var missingTimestampTables = new List<string>();

            foreach (string table in tableNames)
            {
                string escaped = table.Replace("\"", "\"\"");
                var found = new List<string>();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"PRAGMA table_info(\"{escaped}\");";
                await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    string col = reader.GetString(1);
                    if (col.EndsWith("Ticks", StringComparison.OrdinalIgnoreCase)
                        || col.EndsWith("Utc", StringComparison.OrdinalIgnoreCase)
                        || col.EndsWith("Timestamp", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(col);
                    }
                }

                timestampColumns[table] = found.ToImmutableArray();
                if (found.Count == 0)
                {
                    missingTimestampTables.Add(table);
                }
            }

            long? pendingOutbox = null;
            if (tableNames.Contains("Outbox", StringComparer.Ordinal))
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM Outbox WHERE State = 0;";
                pendingOutbox = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            long? agedMaturedOutcomes = null;
            if (tableNames.Contains("Outcomes", StringComparer.Ordinal)
                && timestampColumns.TryGetValue("Outcomes", out var cols)
                && cols.Contains("LabelEndTicks", StringComparer.Ordinal))
            {
                long cutoffTicks = snapshotUtc.AddDays(-MonitoringCompletedMaxAgeDays).UtcTicks;
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM Outcomes WHERE State = $matured AND LabelEndTicks IS NOT NULL AND LabelEndTicks <= $cutoff;";
                cmd.Parameters.AddWithValue("$matured", (long)PredictionOutcomeState.Matured);
                cmd.Parameters.AddWithValue("$cutoff", cutoffTicks);
                agedMaturedOutcomes = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            return new SqliteTimestampColumnInventory(
                DatabaseExists: true,
                SchemaReadableWithoutSidecarMutation: true,
                TableTimestampColumns: timestampColumns,
                TablesWithoutTimestampColumns: missingTimestampTables.ToImmutableArray(),
                PendingOutboxCount: pendingOutbox,
                MaturedOutcomesAged90DaysCount: agedMaturedOutcomes);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return new SqliteTimestampColumnInventory(
                true, false, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal), Array.Empty<string>(), null, null);
        }
    }

    private static RetentionOwnerInventoryReport EmptyWithError(
        RetentionOwnerKind owner,
        string summary,
        int? maxCount,
        long? maxBytes,
        int? maxAgeDays,
        int unknownCount,
        int linkCount,
        HashSet<string> codes)
        => new(
            Owner: owner,
            PolicySummary: summary,
            CandidateMaxCount: maxCount,
            CandidateMaxBytes: maxBytes,
            CandidateMaxAgeDays: maxAgeDays,
            TotalItems: 0,
            ProtectedItems: 0,
            CandidateExpiredItems: 0,
            UnknownOwnershipCount: unknownCount,
            RejectedLinkCount: linkCount,
            TotalBytes: 0,
            ProtectedBytes: 0,
            RetentionCapExceededProtected: false,
            HasWarningOnlyRetention: false,
            ZeroScheduledFileDeletion: false,
            DiagnosticCodes: codes.OrderBy(c => c, StringComparer.Ordinal).ToImmutableArray(),
            Items: Array.Empty<RetentionItemReport>());

    private static IEnumerable<string> EnumerateSafeEntries(string directory)
        => Directory.EnumerateFileSystemEntries(directory).OrderBy(p => p, StringComparer.Ordinal);

    private static bool HasReparsePoint(string path) => SqliteVacuumEligibilityEvaluator.HasReparsePointInChain(path);

    private static bool IsReparsePointEntry(string path) => PathDiscovery.IsReparsePointOrSymlink(path);

    private static bool IsFileWriteLocked(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static (long Bytes, DateTimeOffset NewestWriteUtc, bool HadLink) MeasureDirectoryTreeReadOnly(string rootDirectory)
    {
        long bytes = 0;
        DateTimeOffset newest = DateTimeOffset.MinValue;
        var stack = new Stack<string>();
        stack.Push(rootDirectory);

        while (stack.Count > 0)
        {
            string current = stack.Pop();
            if (IsReparsePointEntry(current))
            {
                return (0, DateTimeOffset.MinValue, true);
            }

            foreach (string entry in EnumerateSafeEntries(current))
            {
                if (IsReparsePointEntry(entry))
                {
                    return (0, DateTimeOffset.MinValue, true);
                }

                if (Directory.Exists(entry))
                {
                    stack.Push(entry);
                }
                else
                {
                    var fi = new FileInfo(entry);
                    bytes = checked(bytes + fi.Length);
                    var mtime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
                    if (mtime > newest)
                    {
                        newest = mtime;
                    }
                }
            }
        }

        return (bytes, newest, false);
    }

    private static void TryCollectRlPointerReferences(string pointerPath, HashSet<string> targetIds)
    {
        try
        {
            using var stream = new FileStream(pointerPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var prop in root.EnumerateObject())
            {
                if ((prop.NameEquals("activeId") || prop.NameEquals("ActiveId") || prop.NameEquals("active_id"))
                    && prop.Value.ValueKind == JsonValueKind.String
                    && prop.Value.GetString() is { } active
                    && Sha256HexPattern().IsMatch(active))
                {
                    targetIds.Add(active);
                }
                else if ((prop.NameEquals("history") || prop.NameEquals("History"))
                    && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in prop.Value.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String
                            && item.GetString() is { } prior
                            && Sha256HexPattern().IsMatch(prior))
                        {
                            targetIds.Add(prior);
                        }
                    }
                }
            }
        }
        catch
        {
            // Corrupted pointer stays read-only and does not trigger deletes (unknown generations remain unreferenced).
        }
    }

    private static bool TryReadTerminalRetrainingOccurrenceAged(string jsonPath, DateTimeOffset snapshotUtc)
    {
        try
        {
            using var stream = new FileStream(jsonPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            RetrainingOccurrence? occ = JsonSerializer.Deserialize<RetrainingOccurrence>(stream, TrainingConfigJson.Options);
            if (occ is null)
            {
                return false;
            }

            bool isTerminal = occ.Status is RetrainingStatus.Succeeded
                or RetrainingStatus.Failed
                or RetrainingStatus.Cancelled
                or RetrainingStatus.Skipped;
            if (!isTerminal)
            {
                return false;
            }

            DateTimeOffset timestamp = occ.UpdatedUtc != default
                ? occ.UpdatedUtc.ToUniversalTime()
                : occ.DueUtc != default
                    ? occ.DueUtc.ToUniversalTime()
                    : new DateTimeOffset(File.GetLastWriteTimeUtc(jsonPath), TimeSpan.Zero);

            return snapshotUtc - timestamp >= TimeSpan.FromDays(RetrainingCompletedJsonMaxAgeDays);
        }
        catch
        {
            return false;
        }
    }
}
