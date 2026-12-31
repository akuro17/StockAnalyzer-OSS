using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

public interface IHistoryCorrectionConsentGateway
{
    Task<StorageBrokerTransactionResult> RequestConsentAndCommitAsync(
        StorageBrokerOptions options,
        string previewId,
        string planDigest,
        string transactionId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Dual-path History persistence service:
/// - In <see cref="StorageAuthorityMode.ManagedAvailable"/> mode, executes S4 Class A High-IL broker commit (preserving full broker architecture).
/// - In writable <see cref="StorageAuthorityMode.Unmigrated"/> local desktop mode, executes atomic Parquet swap with per-symbol <c>.sa_undo</c> backup for single-click Restore.
/// </summary>
public sealed class HistoryCorrectionTransactionService : IHistoryCorrectionTransactionService
{
    private const string UndoFileSuffix = ".sa_undo";
    private const string UndoMetaSuffix = ".sa_undo.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly IOptions<MarketDataSettings> _marketSettings;
    private readonly StorageBrokerOptions _brokerOptions;
    private readonly StorageAuthorityDetector _authorityDetector;
    private readonly IStorageBrokerClient _brokerClient;
    private readonly IHistoryCorrectionConsentGateway _consentGateway;
    private readonly IDataStorageState? _dataStorageState;
    private readonly DuckDBConnectionManager? _dbManager;
    private readonly IHistorySourceReader? _sourceReader;
    private readonly IOhlcQuarantineStore? _quarantineStore;
    private readonly ITimeFrameParquetGenerator? _timeFrameGenerator;
    private readonly IUserSeriesRegistry? _userRegistry;

    public HistoryCorrectionTransactionService(
        IOptions<MarketDataSettings> marketSettings,
        IOptions<StorageBrokerOptions> brokerOptions,
        StorageAuthorityDetector authorityDetector,
        IStorageBrokerClient brokerClient,
        IHistoryCorrectionConsentGateway consentGateway,
        IDataStorageState? dataStorageState = null,
        DuckDBConnectionManager? dbManager = null,
        IHistorySourceReader? sourceReader = null,
        IOhlcQuarantineStore? quarantineStore = null,
        ITimeFrameParquetGenerator? timeFrameGenerator = null,
        IUserSeriesRegistry? userRegistry = null)
    {
        _marketSettings = marketSettings ?? throw new ArgumentNullException(nameof(marketSettings));
        _brokerOptions = brokerOptions?.Value ?? new StorageBrokerOptions();
        _authorityDetector = authorityDetector ?? new StorageAuthorityDetector();
        _brokerClient = brokerClient ?? throw new ArgumentNullException(nameof(brokerClient));
        _consentGateway = consentGateway ?? throw new ArgumentNullException(nameof(consentGateway));
        _dataStorageState = dataStorageState;
        _dbManager = dbManager;
        _sourceReader = sourceReader;
        _quarantineStore = quarantineStore;
        _timeFrameGenerator = timeFrameGenerator;
        _userRegistry = userRegistry;
    }

    public bool HasManagedSaveAuthority() =>
        DetectAuthority().Mode == StorageAuthorityMode.ManagedAvailable;

    public bool CanSaveLocallyOrManaged()
    {
        StorageAuthorityDetection authority = DetectAuthority();
        return authority.Mode switch
        {
            StorageAuthorityMode.ManagedAvailable => true,
            StorageAuthorityMode.ManagedUnavailable => false,
            _ => DataStorageGuard.IsWritable(_dataStorageState),
        };
    }

    public bool HasUndoBackup(string symbol)
    {
        if (!TickerSymbol.TryCanonicalizeNonSynthetic(symbol, out string canonical) || !AttestedFileNames.IsPlain(canonical))
        {
            return false;
        }

        if (DetectAuthority().Mode != StorageAuthorityMode.Unmigrated || !DataStorageGuard.IsWritable(_dataStorageState))
        {
            return false;
        }

        string dailyDir = ResolveDailyDir();
        return Directory.Exists(dailyDir) && File.Exists(ResolveUndoMetaPath(dailyDir, canonical));
    }

    public async Task<HistoryCorrectionSaveResult> SaveAsync(
        HistoryCorrectionPlan plan,
        string? clientSessionId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!plan.CanCommit || plan.EffectivePatches.Count == 0)
        {
            return Fail(StorageBrokerErrorCode.ValidationFailed, plan.UnresolvedIssues.FirstOrDefault() ?? "No valid effective changes to commit.");
        }

        StorageAuthorityDetection authority = DetectAuthority();
        if (authority.Mode != StorageAuthorityMode.ManagedAvailable)
        {
            return Fail(
                StorageBrokerErrorCode.AuthorityUnavailable,
                $"AuthorityUnavailable: online History Save requires an active managed storage broker ({authority.Reason ?? authority.Mode.ToString()}).");
        }

        string logicalRootId = authority.LogicalRootId ?? _brokerOptions.LogicalRootId ?? "default";
        var patchEntries = plan.EffectivePatches
            .Select(p => new StorageBrokerPatchEntry(
                p.Day,
                (int)p.FieldMask,
                p.Open,
                p.High,
                p.Low,
                p.Close,
                p.Volume,
                p.Origin.ToString()))
            .ToArray();

        return await CommitViaBrokerClassAAsync(
            logicalRootId,
            plan.CanonicalSymbol,
            plan.SourceSha256,
            plan.SchemaDigest,
            plan.SnapshotGeneration,
            patchEntries,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<HistoryCorrectionSaveResult> SaveInlineEditsAsync(
        string symbol,
        IReadOnlyList<HistoryInlineRowEdit> edits,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edits);
        if (!TickerSymbol.TryCanonicalizeNonSynthetic(symbol, out string canonical) || !AttestedFileNames.IsPlain(canonical))
        {
            return Fail(StorageBrokerErrorCode.ValidationFailed, "Invalid symbol.");
        }

        if (edits.Count == 0)
        {
            return Fail(StorageBrokerErrorCode.ValidationFailed, "No edits to save.");
        }

        StorageAuthorityDetection authority = DetectAuthority();
        if (authority.Mode == StorageAuthorityMode.ManagedUnavailable)
        {
            return Fail(StorageBrokerErrorCode.AuthorityUnavailable, "Managed storage broker is unavailable.");
        }

        if (authority.Mode == StorageAuthorityMode.ManagedAvailable)
        {
            return await SaveInlineViaBrokerAsync(authority, canonical, edits, cancellationToken).ConfigureAwait(false);
        }

        if (!DataStorageGuard.IsWritable(_dataStorageState))
        {
            return Fail(StorageBrokerErrorCode.AuthorityUnavailable, "Data directory is read-only.");
        }

        return await SaveInlineLocalAsync(canonical, edits, cancellationToken).ConfigureAwait(false);
    }

    public async Task<HistoryCorrectionSaveResult> RestoreBackupAsync(string symbol, CancellationToken cancellationToken = default)
    {
        if (!TickerSymbol.TryCanonicalizeNonSynthetic(symbol, out string canonical) || !AttestedFileNames.IsPlain(canonical))
        {
            return Fail(StorageBrokerErrorCode.ValidationFailed, "Invalid symbol.");
        }

        StorageAuthorityDetection authority = DetectAuthority();
        if (authority.Mode != StorageAuthorityMode.Unmigrated)
        {
            return Fail(StorageBrokerErrorCode.AuthorityUnavailable, "Backup restore is available only in local desktop mode (managed mode uses broker recovery).");
        }

        if (!DataStorageGuard.IsWritable(_dataStorageState))
        {
            return Fail(StorageBrokerErrorCode.AuthorityUnavailable, "Data directory is read-only.");
        }

        string dailyDir = ResolveDailyDir();
        string metaPath = ResolveUndoMetaPath(dailyDir, canonical);
        if (!File.Exists(metaPath))
        {
            return Fail(StorageBrokerErrorCode.InvalidRequest, $"No backup found for '{canonical}'.");
        }

        var stagedTempPaths = new List<string>();
        try
        {
            UndoBackupManifest? manifest = JsonSerializer.Deserialize<UndoBackupManifest>(
                await File.ReadAllTextAsync(metaPath, cancellationToken).ConfigureAwait(false),
                JsonOptions);
            if (manifest is null)
            {
                return Fail(StorageBrokerErrorCode.ValidationFailed, "Backup manifest is unreadable.");
            }

            var restoreTargets = new (string LivePath, string BackupPath, bool Existed)[]
            {
                (manifest.LiveDailyPath, manifest.DailyBackupPath, manifest.DailyExisted),
                (manifest.LiveWeeklyPath, manifest.WeeklyBackupPath, manifest.WeeklyExisted),
                (manifest.LiveMonthlyPath, manifest.MonthlyBackupPath, manifest.MonthlyExisted),
            };

            foreach (var target in restoreTargets)
            {
                if (target.Existed && !File.Exists(target.BackupPath))
                {
                    return Fail(StorageBrokerErrorCode.ValidationFailed, $"Backup file missing for restore: {Path.GetFileName(target.BackupPath)}.");
                }
            }

            var stagedTargets = new List<(string LivePath, string BackupPath, bool Existed, string? TempPath)>(restoreTargets.Length);
            foreach (var target in restoreTargets)
            {
                string? tempPath = null;
                if (target.Existed)
                {
                    tempPath = target.LivePath + $".restore.{Guid.NewGuid():N}.tmp";
                    File.Copy(target.BackupPath, tempPath, overwrite: true);
                    stagedTempPaths.Add(tempPath);
                }
                stagedTargets.Add((target.LivePath, target.BackupPath, target.Existed, tempPath));
            }

            foreach (var item in stagedTargets)
            {
                using (await SerializedPathGate.AcquireAsync(item.LivePath, cancellationToken).ConfigureAwait(false))
                {
                    if (item.Existed)
                    {
                        TimeFrameParquetGenerator.AtomicReplaceWithRetry(item.TempPath!, item.LivePath);
                    }
                    else
                    {
                        TryDeleteFile(item.LivePath);
                    }
                }
            }

            // Delete backups and undo manifest only after all target swaps succeed.
            foreach (var item in stagedTargets)
            {
                TryDeleteFile(item.BackupPath);
            }
            TryDeleteFile(metaPath);

            if (_quarantineStore is not null)
            {
                await _quarantineStore.ReconcileSymbolAsync(canonical, cancellationToken).ConfigureAwait(false);
            }

            await UpdateUserRegistryIfRegisteredAsync(canonical, cancellationToken).ConfigureAwait(false);

            string? restoredHash = File.Exists(manifest.LiveDailyPath)
                ? await ComputeSha256Async(manifest.LiveDailyPath, cancellationToken).ConfigureAwait(false)
                : null;

            return new HistoryCorrectionSaveResult(true, StorageBrokerErrorCode.None, "Restored previous history files.", null, null, restoredHash);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Fail(StorageBrokerErrorCode.ValidationFailed, $"Restore failed: {ex.Message}");
        }
        finally
        {
            foreach (string tmp in stagedTempPaths)
            {
                TryDeleteFile(tmp);
            }
        }
    }

    private async Task<HistoryCorrectionSaveResult> SaveInlineViaBrokerAsync(
        StorageAuthorityDetection authority,
        string canonical,
        IReadOnlyList<HistoryInlineRowEdit> edits,
        CancellationToken cancellationToken)
    {
        DuckDBConnectionManager? ownedDb = null;
        DuckDBConnectionManager db = _dbManager ?? (ownedDb = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance));
        try
        {
            IHistorySourceReader reader = _sourceReader ?? new HistorySourceReader(_marketSettings, dbManager: db);
            HistorySourceLoadResult load = await reader.LoadDailySnapshotAsync(canonical, cancellationToken).ConfigureAwait(false);
            if (load.Status != HistorySourceLoadStatus.Loaded || load.Snapshot is null)
            {
                return Fail(StorageBrokerErrorCode.ValidationFailed, $"Managed broker inline save requires an existing Daily snapshot ({load.Status}).");
            }

            StorageBrokerSnapshotInfo snapInfo = await _brokerClient.GetSnapshotInfoAsync(cancellationToken).ConfigureAwait(false);
            long gen = snapInfo.Success ? snapInfo.Generation : load.Snapshot.SnapshotGeneration;

            StorageBrokerPatchEntry[] patchEntries = edits
                .OrderBy(e => e.Day)
                .Select(e => new StorageBrokerPatchEntry(
                    e.Day,
                    (int)e.FieldMask,
                    e.Open,
                    e.High,
                    e.Low,
                    e.Close,
                    e.Volume,
                    e.IsInsert ? "ManualInsert" : "ManualEdit"))
                .ToArray();

            string logicalRootId = authority.LogicalRootId ?? _brokerOptions.LogicalRootId ?? "default";
            return await CommitViaBrokerClassAAsync(
                logicalRootId,
                canonical,
                load.Snapshot.Sha256Digest,
                load.Snapshot.SchemaDigest,
                gen,
                patchEntries,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ownedDb?.Dispose();
        }
    }

    private async Task<HistoryCorrectionSaveResult> CommitViaBrokerClassAAsync(
        string logicalRootId,
        string canonicalSymbol,
        string sourceSha256,
        string schemaDigest,
        long snapshotGeneration,
        StorageBrokerPatchEntry[] patchEntries,
        CancellationToken cancellationToken)
    {
        StorageBrokerPreviewResult preview = await _brokerClient.PreviewHistoryCorrectionAsync(
            new StorageBrokerPreviewRequest(
                logicalRootId,
                canonicalSymbol,
                sourceSha256,
                schemaDigest,
                snapshotGeneration,
                patchEntries,
                Guid.NewGuid().ToString("N")),
            cancellationToken).ConfigureAwait(false);

        if (!preview.Success || string.IsNullOrEmpty(preview.PreviewId) || string.IsNullOrEmpty(preview.PlanDigest))
        {
            return Fail(preview.ErrorCode, preview.Message ?? preview.ErrorCode.ToString());
        }

        string txId = $"hc_{Guid.NewGuid():N}";
        StorageBrokerTransactionResult tx = await _consentGateway.RequestConsentAndCommitAsync(
            _brokerOptions,
            preview.PreviewId,
            preview.PlanDigest,
            txId,
            cancellationToken).ConfigureAwait(false);

        if (!tx.Success && tx.ErrorCode == StorageBrokerErrorCode.OutcomeUnknown)
        {
            tx = await _brokerClient.GetTransactionStatusAsync(txId, cancellationToken).ConfigureAwait(false);
        }

        return new HistoryCorrectionSaveResult(
            tx.Success,
            tx.ErrorCode,
            tx.Message,
            tx.TransactionId,
            tx.Success ? tx.ResultingGeneration : null,
            tx.Success ? tx.ResultingD1Sha256 : null);
    }

    private async Task<HistoryCorrectionSaveResult> SaveInlineLocalAsync(
        string canonical,
        IReadOnlyList<HistoryInlineRowEdit> edits,
        CancellationToken cancellationToken)
    {
        DuckDBConnectionManager? ownedDb = null;
        DuckDBConnectionManager db = _dbManager ?? (ownedDb = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance));
        try
        {
            string dailyDir = ResolveDailyDir();
            string weeklyDir = ResolveWeeklyDir();
            string monthlyDir = ResolveMonthlyDir();
            Directory.CreateDirectory(dailyDir);
            Directory.CreateDirectory(weeklyDir);
            Directory.CreateDirectory(monthlyDir);

            IHistorySourceReader reader = _sourceReader ?? new HistorySourceReader(_marketSettings, dbManager: db);
            HistorySourceLoadResult currentLoad = await reader.LoadDailySnapshotAsync(canonical, cancellationToken).ConfigureAwait(false);
            if (currentLoad.Status is HistorySourceLoadStatus.Blocked or HistorySourceLoadStatus.Error or HistorySourceLoadStatus.Unavailable)
            {
                return Fail(StorageBrokerErrorCode.ValidationFailed, currentLoad.ErrorDetail ?? $"Cannot read '{canonical}' ({currentLoad.Status}).");
            }

            HistorySourceSnapshot? existingSnapshot = currentLoad.Snapshot;
            bool dailyExisted = existingSnapshot is not null && File.Exists(existingSnapshot.FilePath);
            string liveDailyPath = dailyExisted ? existingSnapshot!.FilePath : Path.Combine(dailyDir, $"{canonical}.parquet");
            string liveWeeklyPath = ParquetMarketDataProvider.ResolveFilePath(weeklyDir, canonical) ?? Path.Combine(weeklyDir, $"{canonical}.parquet");
            string liveMonthlyPath = ParquetMarketDataProvider.ResolveFilePath(monthlyDir, canonical) ?? Path.Combine(monthlyDir, $"{canonical}.parquet");

            bool hasNineCols = existingSnapshot is { SchemaColumns.Count: >= 9 };
            var rowsByDay = new SortedDictionary<DateOnly, StagedDailyParquetRow>();
            if (existingSnapshot is not null)
            {
                foreach (HistorySourceRow row in existingSnapshot.Rows)
                {
                    if (!row.Day.HasValue)
                    {
                        continue;
                    }

                    rowsByDay[row.Day.Value] = new StagedDailyParquetRow(
                        row.Day.Value,
                        ExtractFloatOrNull(row.Open),
                        ExtractFloatOrNull(row.High),
                        ExtractFloatOrNull(row.Low),
                        ExtractFloatOrNull(row.Close),
                        ExtractVolumeOrNull(row.Volume),
                        IsExisting: true);
                }
            }

            foreach (HistoryInlineRowEdit edit in edits.OrderBy(e => e.Day))
            {
                if (edit.Day < DateOnly.FromDateTime(UserSeriesImportLimits.MinDate)
                    || edit.Day > DateOnly.FromDateTime(UserSeriesImportLimits.MaxDate))
                {
                    return Fail(StorageBrokerErrorCode.ValidationFailed, $"Date {edit.Day:yyyy-MM-dd} is outside 1900-01-01..2100-12-31.");
                }

                StagedDailyParquetRow baseRow = rowsByDay.TryGetValue(edit.Day, out StagedDailyParquetRow prev)
                    ? prev
                    : new StagedDailyParquetRow(edit.Day, null, null, null, null, 0L, IsExisting: false);

                float? o = baseRow.Open;
                float? h = baseRow.High;
                float? l = baseRow.Low;
                float? c = baseRow.Close;
                long? v = baseRow.Volume;

                if ((edit.FieldMask & HistoryFieldMask.Open) != 0)
                {
                    if (!TryEncodeNullablePrice(edit.Open, out o, out string? err)) return Fail(StorageBrokerErrorCode.ValidationFailed, $"Open on {edit.Day:yyyy-MM-dd}: {err}");
                }
                if ((edit.FieldMask & HistoryFieldMask.High) != 0)
                {
                    if (!TryEncodeNullablePrice(edit.High, out h, out string? err)) return Fail(StorageBrokerErrorCode.ValidationFailed, $"High on {edit.Day:yyyy-MM-dd}: {err}");
                }
                if ((edit.FieldMask & HistoryFieldMask.Low) != 0)
                {
                    if (!TryEncodeNullablePrice(edit.Low, out l, out string? err)) return Fail(StorageBrokerErrorCode.ValidationFailed, $"Low on {edit.Day:yyyy-MM-dd}: {err}");
                }
                if ((edit.FieldMask & HistoryFieldMask.Close) != 0)
                {
                    if (!TryEncodeNullablePrice(edit.Close, out c, out string? err)) return Fail(StorageBrokerErrorCode.ValidationFailed, $"Close on {edit.Day:yyyy-MM-dd}: {err}");
                }
                if ((edit.FieldMask & HistoryFieldMask.Volume) != 0)
                {
                    v = edit.Volume ?? 0L;
                }

                rowsByDay[edit.Day] = baseRow with { Open = o, High = h, Low = l, Close = c, Volume = v };
            }

            if (rowsByDay.Count == 0)
            {
                return Fail(StorageBrokerErrorCode.ValidationFailed, "Resulting daily series cannot be empty.");
            }

            // Stage updated Parquet right next to target for same-volume atomic swap.
            string tempStagePath = liveDailyPath + $".{Guid.NewGuid():N}.tmp";
            string metaPath = ResolveUndoMetaPath(dailyDir, canonical);
            string tempMetaPath = metaPath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await HistoryDailyParquetStageWriter.WriteAsync(
                    db,
                    "HistoryInline_SaveDaily",
                    "hist_inline",
                    liveDailyPath,
                    dailyExisted,
                    hasNineCols,
                    rowsByDay.Values,
                    tempStagePath,
                    cancellationToken).ConfigureAwait(false);
                if (!File.Exists(tempStagePath) || new FileInfo(tempStagePath).Length == 0)
                {
                    return Fail(StorageBrokerErrorCode.ValidationFailed, "Failed to write staged Parquet file.");
                }

                // Capture reversible undo backups before replacing live files.
                string dailyBackup = liveDailyPath + UndoFileSuffix;
                string weeklyBackup = liveWeeklyPath + UndoFileSuffix;
                string monthlyBackup = liveMonthlyPath + UndoFileSuffix;
                bool weeklyExisted = File.Exists(liveWeeklyPath);
                bool monthlyExisted = File.Exists(liveMonthlyPath);

                if (dailyExisted) File.Copy(liveDailyPath, dailyBackup, overwrite: true); else TryDeleteFile(dailyBackup);
                if (weeklyExisted) File.Copy(liveWeeklyPath, weeklyBackup, overwrite: true); else TryDeleteFile(weeklyBackup);
                if (monthlyExisted) File.Copy(liveMonthlyPath, monthlyBackup, overwrite: true); else TryDeleteFile(monthlyBackup);

                var manifest = new UndoBackupManifest(
                    canonical,
                    liveDailyPath, dailyBackup, dailyExisted,
                    liveWeeklyPath, weeklyBackup, weeklyExisted,
                    liveMonthlyPath, monthlyBackup, monthlyExisted,
                    DateTimeOffset.UtcNow);
                byte[] manifestBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
                    .GetBytes(JsonSerializer.Serialize(manifest, JsonOptions));
                await File.WriteAllBytesAsync(tempMetaPath, manifestBytes, cancellationToken).ConfigureAwait(false);
                TimeFrameParquetGenerator.AtomicReplaceWithRetry(tempMetaPath, metaPath);

                using (await SerializedPathGate.AcquireAsync(liveDailyPath, cancellationToken).ConfigureAwait(false))
                {
                    TimeFrameParquetGenerator.AtomicReplaceWithRetry(tempStagePath, liveDailyPath);
                }

                if (_quarantineStore is not null)
                {
                    await _quarantineStore.ReconcileSymbolAsync(canonical, cancellationToken).ConfigureAwait(false);
                }

                // Best-effort derived W1/MN1 regeneration: if the user intentionally kept other abnormal rows, keep D1 saved without failing.
                if (_timeFrameGenerator is not null)
                {
                    try { await _timeFrameGenerator.GenerateAsync(canonical, cancellationToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch { /* Best-effort W1/MN1 */ }
                }

                await UpdateUserRegistryIfRegisteredAsync(canonical, cancellationToken).ConfigureAwait(false);

                string finalSha = await ComputeSha256Async(liveDailyPath, cancellationToken).ConfigureAwait(false);
                return new HistoryCorrectionSaveResult(true, StorageBrokerErrorCode.None, null, null, null, finalSha);
            }
            finally
            {
                TryDeleteFile(tempStagePath);
                TryDeleteFile(tempMetaPath);
            }
        }
        finally
        {
            ownedDb?.Dispose();
        }
    }

    private async Task UpdateUserRegistryIfRegisteredAsync(string canonical, CancellationToken cancellationToken)
    {
        if (_userRegistry is null)
        {
            return;
        }

        IReadOnlyList<UserSeriesRegistryEntry> entries = await _userRegistry.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
        UserSeriesRegistryEntry? existing = entries.FirstOrDefault(e => string.Equals(e.Symbol, canonical, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            return;
        }

        DuckDBConnectionManager? ownedDb = null;
        DuckDBConnectionManager db = _dbManager ?? (ownedDb = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance));
        try
        {
            IHistorySourceReader reader = _sourceReader ?? new HistorySourceReader(_marketSettings, dbManager: db);
            HistorySourceLoadResult load = await reader.LoadDailySnapshotAsync(canonical, cancellationToken).ConfigureAwait(false);
            if (load.Snapshot is { Rows.Count: > 0 } snap)
            {
                DateOnly[] days = snap.Rows.Where(r => r.Day.HasValue).Select(r => r.Day!.Value).OrderBy(d => d).ToArray();
                if (days.Length > 0)
                {
                    var updated = existing with
                    {
                        UpdatedUtc = DateTime.UtcNow,
                        RowCount = days.Length,
                        FirstDate = days[0],
                        LastDate = days[^1],
                    };
                    UserSeriesRegistryEntry[] all = entries
                        .Where(e => !string.Equals(e.Symbol, existing.Symbol, StringComparison.OrdinalIgnoreCase))
                        .Append(updated)
                        .OrderBy(e => e.Symbol, StringComparer.Ordinal)
                        .ToArray();
                    await _userRegistry.SaveEntriesAsync(all, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            ownedDb?.Dispose();
        }
    }

    private static float? ExtractFloatOrNull(HistoryPriceCell cell)
    {
        if (cell.State == HistoryCellState.Missing) return null;
        if (cell.RawFloat32Bits.HasValue) return BitConverter.UInt32BitsToSingle(cell.RawFloat32Bits.Value);
        if (cell.DecimalValue.HasValue && HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(cell.DecimalValue.Value, out float f, out _, out _))
        {
            return f;
        }
        return null;
    }

    private static long? ExtractVolumeOrNull(HistoryVolumeCell cell)
    {
        if (cell.State == HistoryCellState.Missing) return null;
        return cell.Int64Value;
    }

    private static bool TryEncodeNullablePrice(decimal? price, out float? encoded, out string? error)
    {
        if (!price.HasValue)
        {
            encoded = null;
            error = "Numeric price is required.";
            return false;
        }

        if (!HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(price.Value, out float f, out _, out error))
        {
            encoded = null;
            return false;
        }

        encoded = f;
        return true;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private string ResolveDailyDir()
    {
        MarketDataSettings resolved = _marketSettings.Value ?? new MarketDataSettings();
        return PathDiscovery.ResolveDataPathWithoutCreating(resolved.DailyDataPath, MarketDataSettings.DefaultDailyDataPath);
    }

    private string ResolveWeeklyDir()
    {
        MarketDataSettings resolved = _marketSettings.Value ?? new MarketDataSettings();
        return PathDiscovery.ResolveDataPathWithoutCreating(resolved.WeeklyDataPath, MarketDataSettings.DefaultWeeklyDataPath);
    }

    private string ResolveMonthlyDir()
    {
        MarketDataSettings resolved = _marketSettings.Value ?? new MarketDataSettings();
        return PathDiscovery.ResolveDataPathWithoutCreating(resolved.MonthlyDataPath, MarketDataSettings.DefaultMonthlyDataPath);
    }

    private static string ResolveUndoMetaPath(string dailyDir, string canonical) =>
        Path.Combine(dailyDir, $"{canonical}{UndoMetaSuffix}");

    private StorageAuthorityDetection DetectAuthority()
    {
        string dailyDir = ResolveDailyDir();
        string dataRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dailyDir))) ?? dailyDir;
        return _authorityDetector.Detect(dataRoot, _brokerOptions, _dataStorageState);
    }

    private static HistoryCorrectionSaveResult Fail(StorageBrokerErrorCode errorCode, string? message) =>
        new(false, errorCode, message, null, null, null);

    private sealed record UndoBackupManifest(
        string CanonicalSymbol,
        string LiveDailyPath,
        string DailyBackupPath,
        bool DailyExisted,
        string LiveWeeklyPath,
        string WeeklyBackupPath,
        bool WeeklyExisted,
        string LiveMonthlyPath,
        string MonthlyBackupPath,
        bool MonthlyExisted,
        DateTimeOffset SavedUtc);
}
