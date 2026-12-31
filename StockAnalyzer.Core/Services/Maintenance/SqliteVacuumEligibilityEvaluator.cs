using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services.Maintenance;

/// <summary>Presence state of an optional SQLite companion file (<c>-wal</c> or <c>-shm</c>).</summary>
public enum CompanionFileState
{
    MissingVerified = 0,
    PresentKnown = 1,
    Unknown = 2,
}

/// <summary>Relationship between the SQLite main database volume and its VACUUM temporary workspace volume.</summary>
public enum VolumeIdentityStatus
{
    Shared = 0,
    Distinct = 1,
    Uncertain = 2,
    Unknown = 3,
}

/// <summary>Telemetry inputs for evaluating SQLite automatic VACUUM eligibility under D11 A.</summary>
public sealed record SqliteVacuumEligibilityInput(
    bool? IsOffUiExecution,
    bool? WriterExclusionVerified,
    int? ActiveWriterCount,
    long? PageCount,
    long? FreePageCount,
    long? MainDatabaseBytes,
    CompanionFileState WalState,
    long? WalBytes,
    CompanionFileState ShmState,
    long? ShmBytes,
    VolumeIdentityStatus VolumeIdentity,
    long? PrimaryVolumeFreeBytes,
    long? SecondaryVolumeFreeBytes = null,
    bool ForceBypassRequested = false);

/// <summary>Safe redacted size and ratio measurements reported with every VACUUM eligibility outcome.</summary>
public sealed record SqliteVacuumSafeMeasurements(
    long? PageCount,
    long? FreePageCount,
    long? MainDatabaseBytes,
    long? WalBytes,
    long? ShmBytes,
    long? CombinedDatabaseBytes,
    long? RequiredFreeBytes,
    long? PrimaryVolumeFreeBytes,
    long? SecondaryVolumeFreeBytes,
    VolumeIdentityStatus VolumeIdentity,
    bool WalExceeds64MiBThreshold);

/// <summary>Read-only VACUUM eligibility decision (<c>vacuum_eligible</c> or fail-closed <c>vacuum_skipped</c>).</summary>
public sealed record SqliteVacuumEligibilityResult(
    bool IsEligible,
    string Outcome,
    string? FirstFailedCondition,
    SqliteVacuumSafeMeasurements Measurements);

/// <summary>Result of strictly non-mutating SQLite database file and WAL/SHM inspection.</summary>
public sealed record SqliteDatabaseProbeReport(
    bool DatabaseExists,
    bool RejectedLink,
    SqliteVacuumEligibilityResult Eligibility,
    long? ActualWalBytes,
    bool WalExceeds64MiBThreshold);

/// <summary>
/// Read-only D11 A evaluator for SQLite automatic VACUUM eligibility and independent WAL &gt;= 64 MiB reporting.
/// Uses widened checked integer arithmetic (<see cref="Int128"/>) and integer quotient/remainder ceilings; never forces
/// or performs checkpointing, VACUUM, or sidecar mutation.
/// </summary>
public static class SqliteVacuumEligibilityEvaluator
{
    public const long MiB = 1_048_576L;
    public const long GiB = 1_073_741_824L;
    public const long MinMainDatabaseBytes = 33_554_432L;
    public const long WalWarningThresholdBytes = 64L * MiB;
    public const int FreePageRatioMultiplier = 4;
    public const int SharedVolumeMultiplier = 3;
    public const int DistinctVolumeNumerator = 11;
    public const int DistinctVolumeDenominator = 5;

    public const string OutcomeEligible = "vacuum_eligible";
    public const string OutcomeSkipped = "vacuum_skipped";

    /// <summary>
    /// Evaluates automatic VACUUM eligibility deterministically from inspected telemetry.
    /// Rejects force bypasses, missing/negative measurements, active writers, and integer overflows fail-closed.
    /// </summary>
    public static SqliteVacuumEligibilityResult Evaluate(SqliteVacuumEligibilityInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        bool walExceeds64MiB = input.WalState == CompanionFileState.PresentKnown
            && input.WalBytes is >= WalWarningThresholdBytes;

        long? safeWal = input.WalState switch
        {
            CompanionFileState.MissingVerified when input.WalBytes is null or 0 => 0L,
            CompanionFileState.PresentKnown when input.WalBytes is >= 0 => input.WalBytes,
            _ => null,
        };

        long? safeShm = input.ShmState switch
        {
            CompanionFileState.MissingVerified when input.ShmBytes is null or 0 => 0L,
            CompanionFileState.PresentKnown when input.ShmBytes is >= 0 => input.ShmBytes,
            _ => null,
        };

        SqliteVacuumSafeMeasurements BaseMeasurements(long? combined = null, long? requiredFree = null) => new(
            PageCount: input.PageCount is >= 0 ? input.PageCount : null,
            FreePageCount: input.FreePageCount is >= 0 ? input.FreePageCount : null,
            MainDatabaseBytes: input.MainDatabaseBytes is >= 0 ? input.MainDatabaseBytes : null,
            WalBytes: safeWal,
            ShmBytes: safeShm,
            CombinedDatabaseBytes: combined,
            RequiredFreeBytes: requiredFree,
            PrimaryVolumeFreeBytes: input.PrimaryVolumeFreeBytes is >= 0 ? input.PrimaryVolumeFreeBytes : null,
            SecondaryVolumeFreeBytes: input.SecondaryVolumeFreeBytes is >= 0 ? input.SecondaryVolumeFreeBytes : null,
            VolumeIdentity: input.VolumeIdentity,
            WalExceeds64MiBThreshold: walExceeds64MiB);

        SqliteVacuumEligibilityResult Skip(string condition, long? combined = null, long? requiredFree = null) =>
            new(false, OutcomeSkipped, condition, BaseMeasurements(combined, requiredFree));

        if (input.ForceBypassRequested)
        {
            return Skip("force_bypass_prohibited");
        }

        if (input.IsOffUiExecution != true)
        {
            return Skip("off_ui_execution_required");
        }

        if (input.ActiveWriterCount < 0
            || input.PageCount < 0
            || input.FreePageCount < 0
            || input.MainDatabaseBytes < 0
            || input.WalBytes < 0
            || input.ShmBytes < 0
            || input.PrimaryVolumeFreeBytes < 0
            || input.SecondaryVolumeFreeBytes < 0)
        {
            return Skip("negative_measurement");
        }

        if (input.WriterExclusionVerified != true)
        {
            return Skip("writer_exclusion_unverified");
        }

        if (input.ActiveWriterCount is null)
        {
            return Skip("writer_count_unknown");
        }

        if (input.ActiveWriterCount.Value > 0)
        {
            return Skip("active_writers_present");
        }

        if (input.PageCount is null || input.FreePageCount is null || input.MainDatabaseBytes is null)
        {
            return Skip("telemetry_missing");
        }

        if (input.WalState == CompanionFileState.Unknown
            || (input.WalState == CompanionFileState.PresentKnown && input.WalBytes is null)
            || input.ShmState == CompanionFileState.Unknown
            || (input.ShmState == CompanionFileState.PresentKnown && input.ShmBytes is null))
        {
            return Skip("companion_telemetry_missing");
        }

        if ((input.WalState == CompanionFileState.MissingVerified && input.WalBytes is not (null or 0))
            || (input.ShmState == CompanionFileState.MissingVerified && input.ShmBytes is not (null or 0)))
        {
            return Skip("inconsistent_companion_telemetry");
        }

        long pages = input.PageCount.Value;
        long freePages = input.FreePageCount.Value;
        long mainBytes = input.MainDatabaseBytes.Value;
        long walBytes = safeWal!.Value;
        long shmBytes = safeShm!.Value;

        if (pages <= 0)
        {
            return Skip("invalid_page_count");
        }

        if (freePages > pages)
        {
            return Skip("invalid_free_page_count");
        }

        if (mainBytes < MinMainDatabaseBytes)
        {
            return Skip("below_min_main_db_bytes");
        }

        try
        {
            Int128 freeNumerator = checked((Int128)FreePageRatioMultiplier * freePages);
            if (freeNumerator <= pages)
            {
                return Skip("insufficient_free_page_ratio");
            }

            Int128 combined128 = checked((Int128)mainBytes + walBytes + shmBytes);
            if (combined128 > long.MaxValue)
            {
                return Skip("arithmetic_overflow");
            }

            long combinedBytes = (long)combined128;

            if (!Enum.IsDefined(input.VolumeIdentity) || input.VolumeIdentity == VolumeIdentityStatus.Unknown)
            {
                return Skip("volume_identity_unknown", combinedBytes);
            }

            Int128 required128;
            if (input.VolumeIdentity == VolumeIdentityStatus.Distinct)
            {
                Int128 numerator = checked((Int128)DistinctVolumeNumerator * combined128);
                (Int128 quotient, Int128 remainder) = Int128.DivRem(numerator, DistinctVolumeDenominator);
                required128 = remainder == 0 ? quotient : checked(quotient + 1);
            }
            else
            {
                required128 = checked((Int128)SharedVolumeMultiplier * combined128);
            }

            if (required128 > long.MaxValue)
            {
                return Skip("arithmetic_overflow", combinedBytes);
            }

            long requiredBytes = (long)required128;

            if (input.VolumeIdentity == VolumeIdentityStatus.Shared)
            {
                if (input.PrimaryVolumeFreeBytes is null)
                {
                    return Skip("free_space_unknown", combinedBytes, requiredBytes);
                }

                if ((Int128)input.PrimaryVolumeFreeBytes.Value < required128)
                {
                    return Skip("insufficient_free_space", combinedBytes, requiredBytes);
                }
            }
            else
            {
                if (input.PrimaryVolumeFreeBytes is null || input.SecondaryVolumeFreeBytes is null)
                {
                    return Skip("free_space_unknown", combinedBytes, requiredBytes);
                }

                if ((Int128)input.PrimaryVolumeFreeBytes.Value < required128
                    || (Int128)input.SecondaryVolumeFreeBytes.Value < required128)
                {
                    return Skip("insufficient_free_space", combinedBytes, requiredBytes);
                }
            }

            return new SqliteVacuumEligibilityResult(
                IsEligible: true,
                Outcome: OutcomeEligible,
                FirstFailedCondition: null,
                Measurements: BaseMeasurements(combinedBytes, requiredBytes));
        }
        catch (OverflowException)
        {
            return Skip("arithmetic_overflow");
        }
    }

    /// <summary>
    /// Inspects an existing SQLite database file strictly read-only without creating directories, database files,
    /// or <c>-wal</c>/<c>-shm</c> sidecars, and returns both independent WAL threshold status and VACUUM eligibility.
    /// </summary>
    public static async Task<SqliteDatabaseProbeReport> ProbeDatabaseAsync(
        string databasePath,
        string? workspacePath = null,
        bool? isOffUiExecution = null,
        bool? writerExclusionVerified = null,
        int? activeWriterCount = null,
        Func<string, long?>? freeSpaceProvider = null,
        Func<string, string?>? volumeRootProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        cancellationToken.ThrowIfCancellationRequested();

        string fullDbPath = Path.GetFullPath(databasePath);
        string walPath = fullDbPath + "-wal";
        string shmPath = fullDbPath + "-shm";
        string tempLocation = string.IsNullOrWhiteSpace(workspacePath)
            ? Path.GetTempPath()
            : Path.GetFullPath(workspacePath);

        if (HasReparsePointInChain(fullDbPath) || HasReparsePointInChain(walPath) || HasReparsePointInChain(shmPath)
            || (!string.IsNullOrWhiteSpace(workspacePath) && HasReparsePointInChain(tempLocation)))
        {
            var rejected = Evaluate(new SqliteVacuumEligibilityInput(
                IsOffUiExecution: isOffUiExecution ?? IsLikelyOffUiThread(),
                WriterExclusionVerified: false,
                ActiveWriterCount: null,
                PageCount: null,
                FreePageCount: null,
                MainDatabaseBytes: null,
                WalState: CompanionFileState.Unknown,
                WalBytes: null,
                ShmState: CompanionFileState.Unknown,
                ShmBytes: null,
                VolumeIdentity: VolumeIdentityStatus.Unknown,
                PrimaryVolumeFreeBytes: null));

            return new SqliteDatabaseProbeReport(
                DatabaseExists: File.Exists(fullDbPath),
                RejectedLink: true,
                Eligibility: rejected,
                ActualWalBytes: null,
                WalExceeds64MiBThreshold: false);
        }

        if (!File.Exists(fullDbPath))
        {
            var missing = Evaluate(new SqliteVacuumEligibilityInput(
                IsOffUiExecution: isOffUiExecution ?? IsLikelyOffUiThread(),
                WriterExclusionVerified: writerExclusionVerified ?? false,
                ActiveWriterCount: activeWriterCount,
                PageCount: null,
                FreePageCount: null,
                MainDatabaseBytes: null,
                WalState: CompanionFileState.MissingVerified,
                WalBytes: 0,
                ShmState: CompanionFileState.MissingVerified,
                ShmBytes: 0,
                VolumeIdentity: VolumeIdentityStatus.Unknown,
                PrimaryVolumeFreeBytes: null));

            return new SqliteDatabaseProbeReport(
                DatabaseExists: false,
                RejectedLink: false,
                Eligibility: missing,
                ActualWalBytes: null,
                WalExceeds64MiBThreshold: false);
        }

        long mainBytes = new FileInfo(fullDbPath).Length;
        bool walExists = File.Exists(walPath);
        bool shmExists = File.Exists(shmPath);
        CompanionFileState walState = walExists ? CompanionFileState.PresentKnown : CompanionFileState.MissingVerified;
        CompanionFileState shmState = shmExists ? CompanionFileState.PresentKnown : CompanionFileState.MissingVerified;
        long walBytes = walExists ? new FileInfo(walPath).Length : 0L;
        long shmBytes = shmExists ? new FileInfo(shmPath).Length : 0L;
        bool walExceeds64MiB = walExists && walBytes >= WalWarningThresholdBytes;

        long? pageCount = null;
        long? freePageCount = null;
        bool effectiveWriterVerified = writerExclusionVerified ?? false;
        int? effectiveWriters = activeWriterCount;

        // Never open WAL without an existing SHM file so SQLite read-only mode cannot touch or require sidecars.
        bool safeToOpenReadOnly = !(walExists && !shmExists);
        if (safeToOpenReadOnly)
        {
            try
            {
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = fullDbPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                };
                await using var connection = new SqliteConnection(builder.ToString());
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                pageCount = await ReadScalarInt64Async(connection, "PRAGMA page_count;", cancellationToken).ConfigureAwait(false);
                freePageCount = await ReadScalarInt64Async(connection, "PRAGMA freelist_count;", cancellationToken).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
            {
                effectiveWriterVerified = false;
                effectiveWriters = Math.Max(1, effectiveWriters ?? 1);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                pageCount = null;
                freePageCount = null;
            }
        }

        Func<string, long?> resolveFree = freeSpaceProvider ?? DefaultFreeSpaceBytes;
        Func<string, string?> resolveVolume = volumeRootProvider ?? DefaultVolumeRoot;

        string dbLocation = Path.GetDirectoryName(fullDbPath) ?? fullDbPath;
        long? primaryFree = resolveFree(dbLocation);
        long? secondaryFree = resolveFree(tempLocation);

        string? primaryVol = resolveVolume(dbLocation);
        string? secondaryVol = resolveVolume(tempLocation);
        VolumeIdentityStatus volumeIdentity = ResolveVolumeIdentity(primaryVol, secondaryVol);

        var eligibility = Evaluate(new SqliteVacuumEligibilityInput(
            IsOffUiExecution: isOffUiExecution ?? IsLikelyOffUiThread(),
            WriterExclusionVerified: effectiveWriterVerified,
            ActiveWriterCount: effectiveWriters,
            PageCount: pageCount,
            FreePageCount: freePageCount,
            MainDatabaseBytes: mainBytes,
            WalState: walState,
            WalBytes: walBytes,
            ShmState: shmState,
            ShmBytes: shmBytes,
            VolumeIdentity: volumeIdentity,
            PrimaryVolumeFreeBytes: primaryFree,
            SecondaryVolumeFreeBytes: secondaryFree));

        return new SqliteDatabaseProbeReport(
            DatabaseExists: true,
            RejectedLink: false,
            Eligibility: eligibility,
            ActualWalBytes: walExists ? walBytes : null,
            WalExceeds64MiBThreshold: walExceeds64MiB);
    }

    internal static bool HasReparsePointInChain(string path)
        => PathDiscovery.HasReparsePointOrSymlinkInChain(path);

    private static VolumeIdentityStatus ResolveVolumeIdentity(string? primaryVolume, string? secondaryVolume)
    {
        if (string.IsNullOrWhiteSpace(primaryVolume) || string.IsNullOrWhiteSpace(secondaryVolume))
        {
            return VolumeIdentityStatus.Uncertain;
        }

        string normA = Path.TrimEndingDirectorySeparator(primaryVolume.Trim());
        string normB = Path.TrimEndingDirectorySeparator(secondaryVolume.Trim());
        return string.Equals(normA, normB, PathDiscovery.PathComparison)
            ? VolumeIdentityStatus.Shared
            : VolumeIdentityStatus.Distinct;
    }

    private static long? DefaultFreeSpaceBytes(string location)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(location));
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }

            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch
        {
            return null;
        }
    }

    private static string? DefaultVolumeRoot(string location)
    {
        try
        {
            string full = Path.GetFullPath(location);
            return Path.GetPathRoot(full);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsLikelyOffUiThread() => SynchronizationContext.Current is null;

    private static async Task<long?> ReadScalarInt64Async(SqliteConnection connection, string sql, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null || value is DBNull ? null : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
