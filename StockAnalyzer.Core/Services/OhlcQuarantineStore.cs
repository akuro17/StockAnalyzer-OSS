using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.HistoryCorrection;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Raised when <c>Data/Quarantine/ohlc_quarantine.json</c> exists (or collides with a directory) and cannot be
/// parsed or validated under schema version 1. Callers must fail closed and never silently treat it as empty.
/// </summary>
public sealed class QuarantineManifestCorruptException : IOException
{
    public QuarantineManifestCorruptException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Raised when an analytical, derivation, or evaluation consumer encounters a quarantined symbol with invalid stored OHLCV bars.
/// </summary>
public sealed class OhlcQuarantinedSymbolException : InvalidOperationException
{
    public const string ReasonCode = "QuarantinedInvalidOhlc";

    public string Symbol { get; }
    public int InvalidBarCount { get; }
    public int NonMonotonicBarCount { get; }
    public string? FirstInvalidDate { get; }
    public IReadOnlyList<string> ReasonCodes { get; }

    public OhlcQuarantinedSymbolException(OhlcQuarantineEntry entry)
        : base(BuildMessage(entry))
    {
        Symbol = entry.Symbol;
        InvalidBarCount = entry.InvalidBarCount;
        NonMonotonicBarCount = entry.NonMonotonicBarCount;
        FirstInvalidDate = entry.FirstInvalidDate;
        ReasonCodes = entry.ReasonCodes;
    }

    private static string BuildMessage(OhlcQuarantineEntry entry)
    {
        string firstDate = string.IsNullOrEmpty(entry.FirstInvalidDate) ? "unknown date" : entry.FirstInvalidDate;
        string reasons = entry.ReasonCodes.Count > 0 ? string.Join(", ", entry.ReasonCodes) : ReasonCode;
        return FormattableString.Invariant(
            $"{ReasonCode}: Symbol '{entry.Symbol}' is quarantined due to invalid stored OHLCV bars (invalid={entry.InvalidBarCount}, nonMonotonic={entry.NonMonotonicBarCount}, first={firstDate}, reasons=[{reasons}]). Re-fetch or replace the daily data before evaluating.");
    }
}

/// <summary>One canonical quarantined symbol entry stored in <c>ohlc_quarantine.json</c>.</summary>
public sealed record OhlcQuarantineEntry(
    string Symbol,
    long DailyFileSizeBytes,
    long DailyLastWriteTimeUtcTicks,
    int InvalidBarCount,
    int NonMonotonicBarCount,
    string? FirstInvalidDate,
    IReadOnlyList<string> ReasonCodes,
    DateTimeOffset DetectedAtUtc);

/// <summary>Outcome of evaluating a symbol against the quarantine manifest and live daily Parquet fingerprint.</summary>
public readonly record struct OhlcQuarantineStatus(
    bool IsQuarantined,
    OhlcQuarantineEntry? Entry,
    bool WasSelfHealed);

/// <summary>Diagnostic dry-run circuit-breaker classification (never performs repairs or writes).</summary>
public enum OhlcDiagnosticBreakerState
{
    Clear,
    Trip,
    Skipped,
    Incomplete,
}

/// <summary>Result of evaluating diagnostic dry-run anomaly counts and optional projected owned bytes.</summary>
public sealed record OhlcDiagnosticDryRunReport(
    bool IsIncomplete,
    IReadOnlyList<string> IncompleteReasons,
    int CanonicalSymbolCount,
    int AnomalousSymbolCount,
    long? ProjectedOwnedBytes,
    long OwnedBytesThreshold,
    OhlcDiagnosticBreakerState BreakerState,
    bool IsTripped,
    IReadOnlyList<OhlcQuarantineEntry> Entries);

/// <summary>
/// Single source of truth for non-destructive, reversible OHLCV quarantine management (<c>Data/Quarantine/ohlc_quarantine.json</c>).
/// </summary>
public interface IOhlcQuarantineStore
{
    string ManifestPath { get; }
    Task<IReadOnlyDictionary<string, OhlcQuarantineEntry>> GetEntriesAsync(CancellationToken cancellationToken = default);
    Task<OhlcQuarantineStatus> EvaluateSymbolAsync(string symbol, CancellationToken cancellationToken = default);
    Task ThrowIfQuarantinedAsync(string symbol, CancellationToken cancellationToken = default);
    Task RecordQuarantineAsync(OhlcQuarantineEntry entry, CancellationToken cancellationToken = default);
    Task ClearQuarantineAsync(string symbol, CancellationToken cancellationToken = default);
    Task ReconcileSymbolAsync(string symbol, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OhlcQuarantineEntry>> AuditAllDailyAsync(bool syncManifest = false, CancellationToken cancellationToken = default);
}

/// <summary>
/// Thread-safe, atomic-write implementation of <see cref="IOhlcQuarantineStore"/> using live file-fingerprint
/// self-healing and <see cref="IDataStorageState"/> read-only protection.
/// </summary>
public sealed class OhlcQuarantineStore : IOhlcQuarantineStore
{
    public const int SchemaVersion = 1;
    public const int DiagnosticBreakerMinSymbols = 20;
    public const int DiagnosticBreakerRatioFactor = 20;
    public const int DiagnosticBreakerMaxAnomalous = 50;
    public const long DiagnosticBreakerMaxOwnedBytes = 100L * 1024L * 1024L;
    public const string QuarantineFolderName = "Quarantine";
    public const string ManifestFileName = "ohlc_quarantine.json";
    private const string NonMonotonicReasonCode = "NonMonotonicTimestamp";
    private const string NonFiniteOrMissingReasonCode = "NonFiniteOrMissing";
    private const string MalformedColumnsReasonCode = "MalformedColumns";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly DuckDBConnectionManager _dbManager;
    private readonly string _dailyDirectory;
    private readonly string _manifestPath;
    private readonly IDataStorageState? _dataStorageState;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OhlcQuarantineStore> _logger;
    private readonly StorageBrokerOptions? _brokerOptions;
    private readonly StorageAuthorityDetector? _authorityDetector;

    public OhlcQuarantineStore(
        DuckDBConnectionManager dbManager,
        IOptions<MarketDataSettings> settings,
        IDataStorageState? dataStorageState = null,
        ILogger<OhlcQuarantineStore>? logger = null,
        TimeProvider? timeProvider = null,
        IOptions<StorageBrokerOptions>? brokerOptions = null,
        StorageAuthorityDetector? authorityDetector = null)
    {
        _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        MarketDataSettings resolvedSettings = settings?.Value ?? new MarketDataSettings();
        _dailyDirectory = PathDiscovery.ResolveDataPathWithoutCreating(resolvedSettings.DailyDataPath, MarketDataSettings.DefaultDailyDataPath);
        _manifestPath = ResolveManifestPathFromDailyDirectory(_dailyDirectory);
        _dataStorageState = dataStorageState;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<OhlcQuarantineStore>.Instance;
        _brokerOptions = brokerOptions?.Value;
        _authorityDetector = authorityDetector;
    }

    private bool IsManagedReadOnlyMode()
    {
        if (_brokerOptions is null && _authorityDetector is null)
        {
            return false;
        }

        string fullDaily = Path.GetFullPath(_dailyDirectory);
        string dataRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fullDaily)) ?? fullDaily;
        StorageAuthorityDetector detector = _authorityDetector ?? new StorageAuthorityDetector();
        return detector.Detect(dataRoot, _brokerOptions ?? new StorageBrokerOptions(), _dataStorageState).Mode != StorageAuthorityMode.Unmigrated;
    }

    public string ManifestPath => _manifestPath;

    public static string ResolveManifestPath(MarketDataSettings? settings = null)
    {
        MarketDataSettings effective = settings ?? new MarketDataSettings();
        string dailyDir = PathDiscovery.ResolveDataPathWithoutCreating(effective.DailyDataPath, MarketDataSettings.DefaultDailyDataPath);
        return ResolveManifestPathFromDailyDirectory(dailyDir);
    }

    private static string ResolveManifestPathFromDailyDirectory(string dailyDirectory)
    {
        string fullDaily = Path.GetFullPath(dailyDirectory);
        string trimmed = Path.TrimEndingDirectorySeparator(fullDaily);
        string dataRoot = Path.GetDirectoryName(trimmed) ?? trimmed;
        return Path.Combine(dataRoot, QuarantineFolderName, ManifestFileName);
    }

    private static bool TryCanonicalizeSymbol(string? symbol, out string canonical)
    {
        if (!TickerSymbol.IsWellFormed(symbol))
        {
            canonical = string.Empty;
            return false;
        }

        canonical = TickerSymbol.Canonicalize(symbol!);
        return AttestedFileNames.IsPlain(canonical);
    }

    public async Task<IReadOnlyDictionary<string, OhlcQuarantineEntry>> GetEntriesAsync(CancellationToken cancellationToken = default)
    {
        using IDisposable gate = await SerializedPathGate.AcquireAsync(_manifestPath, cancellationToken).ConfigureAwait(false);
        return await LoadManifestUnsafeAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<OhlcQuarantineStatus> EvaluateSymbolAsync(string symbol, CancellationToken cancellationToken = default)
    {
        if (!TryCanonicalizeSymbol(symbol, out string canonical))
        {
            return new OhlcQuarantineStatus(false, null, false);
        }

        Dictionary<string, OhlcQuarantineEntry> entries;
        using (await SerializedPathGate.AcquireAsync(_manifestPath, cancellationToken).ConfigureAwait(false))
        {
            entries = await LoadManifestUnsafeAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!entries.TryGetValue(canonical, out OhlcQuarantineEntry? existing))
        {
            return new OhlcQuarantineStatus(false, null, false);
        }

        bool allowReadSideHeal = DataStorageGuard.IsWritable(_dataStorageState) && !IsManagedReadOnlyMode();

        string? dailyPath = ResolveDailyPath(canonical);
        if (dailyPath is null || !File.Exists(dailyPath))
        {
            if (allowReadSideHeal)
            {
                await ClearQuarantineAsync(canonical, cancellationToken).ConfigureAwait(false);
            }

            return new OhlcQuarantineStatus(false, null, WasSelfHealed: allowReadSideHeal);
        }

        var fileInfo = new FileInfo(dailyPath);
        if (fileInfo.Length == existing.DailyFileSizeBytes && fileInfo.LastWriteTimeUtc.Ticks == existing.DailyLastWriteTimeUtcTicks)
        {
            return new OhlcQuarantineStatus(true, existing, WasSelfHealed: false);
        }

        // Fingerprint mismatch (e.g., standalone Python update_daily.py or manual replacement): re-evaluate live daily file.
        OhlcQuarantineEntry? refreshed = await InspectDailyFileAsync(canonical, dailyPath, cancellationToken).ConfigureAwait(false);
        if (refreshed is null)
        {
            if (allowReadSideHeal)
            {
                await ClearQuarantineAsync(canonical, cancellationToken).ConfigureAwait(false);
            }

            return new OhlcQuarantineStatus(false, null, WasSelfHealed: allowReadSideHeal);
        }

        if (allowReadSideHeal)
        {
            await RecordQuarantineAsync(refreshed, cancellationToken).ConfigureAwait(false);
        }

        return new OhlcQuarantineStatus(true, refreshed, WasSelfHealed: false);
    }

    public async Task ThrowIfQuarantinedAsync(string symbol, CancellationToken cancellationToken = default)
    {
        OhlcQuarantineStatus status = await EvaluateSymbolAsync(symbol, cancellationToken).ConfigureAwait(false);
        if (status.IsQuarantined && status.Entry is not null)
        {
            throw new OhlcQuarantinedSymbolException(status.Entry);
        }
    }

    public async Task RecordQuarantineAsync(OhlcQuarantineEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!TryCanonicalizeSymbol(entry.Symbol, out string canonical))
        {
            throw new ArgumentException($"Invalid quarantine symbol '{entry.Symbol}'.", nameof(entry));
        }

        if (!DataStorageGuard.IsWritable(_dataStorageState) || IsManagedReadOnlyMode())
        {
            return;
        }

        OhlcQuarantineEntry normalized = entry with
        {
            Symbol = canonical,
            ReasonCodes = entry.ReasonCodes.Distinct(StringComparer.Ordinal).ToArray(),
        };

        using IDisposable gate = await SerializedPathGate.AcquireAsync(_manifestPath, cancellationToken).ConfigureAwait(false);
        Dictionary<string, OhlcQuarantineEntry> entries = await LoadManifestUnsafeAsync(cancellationToken).ConfigureAwait(false);
        entries[canonical] = normalized;
        await SaveManifestUnsafeAsync(entries, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearQuarantineAsync(string symbol, CancellationToken cancellationToken = default)
    {
        if (!TryCanonicalizeSymbol(symbol, out string canonical))
        {
            return;
        }

        if (!DataStorageGuard.IsWritable(_dataStorageState) || IsManagedReadOnlyMode())
        {
            return;
        }

        using IDisposable gate = await SerializedPathGate.AcquireAsync(_manifestPath, cancellationToken).ConfigureAwait(false);
        if (!File.Exists(_manifestPath) && !Directory.Exists(_manifestPath))
        {
            return;
        }

        Dictionary<string, OhlcQuarantineEntry> entries = await LoadManifestUnsafeAsync(cancellationToken).ConfigureAwait(false);
        if (!entries.Remove(canonical))
        {
            return;
        }

        await SaveManifestUnsafeAsync(entries, cancellationToken).ConfigureAwait(false);
    }

    public async Task ReconcileSymbolAsync(string symbol, CancellationToken cancellationToken = default)
    {
        if (!TryCanonicalizeSymbol(symbol, out string canonical))
        {
            return;
        }

        string? dailyPath = ResolveDailyPath(canonical);
        if (dailyPath is null || !File.Exists(dailyPath))
        {
            await ClearQuarantineAsync(canonical, cancellationToken).ConfigureAwait(false);
            return;
        }

        OhlcQuarantineEntry? entry = await InspectDailyFileAsync(canonical, dailyPath, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            await ClearQuarantineAsync(canonical, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await RecordQuarantineAsync(entry, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<OhlcQuarantineEntry>> AuditAllDailyAsync(bool syncManifest = false, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_dailyDirectory))
        {
            if (syncManifest && DataStorageGuard.IsWritable(_dataStorageState))
            {
                using IDisposable gate = await SerializedPathGate.AcquireAsync(_manifestPath, cancellationToken).ConfigureAwait(false);
                if (File.Exists(_manifestPath) || Directory.Exists(_manifestPath))
                {
                    _ = await LoadManifestUnsafeAsync(cancellationToken).ConfigureAwait(false);
                    await SaveManifestUnsafeAsync(new Dictionary<string, OhlcQuarantineEntry>(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);
                }
            }

            return Array.Empty<OhlcQuarantineEntry>();
        }

        string[] files = Directory.GetFiles(_dailyDirectory, "*.parquet");
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);

        var quarantined = new Dictionary<string, OhlcQuarantineEntry>(StringComparer.Ordinal);
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string stem = Path.GetFileNameWithoutExtension(file);
            if (!TryCanonicalizeSymbol(stem, out string canonical))
            {
                continue;
            }

            OhlcQuarantineEntry? entry = await InspectDailyFileAsync(canonical, file, cancellationToken).ConfigureAwait(false);
            if (entry is not null)
            {
                quarantined[canonical] = entry;
            }
        }

        if (syncManifest && DataStorageGuard.IsWritable(_dataStorageState))
        {
            using IDisposable gate = await SerializedPathGate.AcquireAsync(_manifestPath, cancellationToken).ConfigureAwait(false);
            if (File.Exists(_manifestPath) || Directory.Exists(_manifestPath) || quarantined.Count > 0)
            {
                if (File.Exists(_manifestPath) || Directory.Exists(_manifestPath))
                {
                    _ = await LoadManifestUnsafeAsync(cancellationToken).ConfigureAwait(false);
                }

                await SaveManifestUnsafeAsync(quarantined, cancellationToken).ConfigureAwait(false);
            }
        }

        return quarantined.Values.OrderBy(e => e.Symbol, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Evaluates the M06 diagnostic dry-run breaker predicate using checked 64-bit arithmetic without performing any filesystem I/O.
    /// Null <paramref name="projectedOwnedBytes"/> means the capacity projection is unknown (never coerced to 0).
    /// </summary>
    public static OhlcDiagnosticDryRunReport EvaluateDiagnosticBreaker(
        int totalSymbols,
        int anomalousSymbols,
        long? projectedOwnedBytes = null,
        bool incomplete = false,
        IReadOnlyList<string>? incompleteReasons = null,
        IReadOnlyList<OhlcQuarantineEntry>? entries = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(totalSymbols);
        ArgumentOutOfRangeException.ThrowIfNegative(anomalousSymbols);
        if (anomalousSymbols > totalSymbols)
        {
            throw new ArgumentOutOfRangeException(nameof(anomalousSymbols), "Anomalous symbols cannot exceed total canonical symbols.");
        }
        if (projectedOwnedBytes.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(projectedOwnedBytes.Value);
        }

        IReadOnlyList<string> reasons = incompleteReasons ?? Array.Empty<string>();
        IReadOnlyList<OhlcQuarantineEntry> entryList = entries ?? Array.Empty<OhlcQuarantineEntry>();

        if (incomplete)
        {
            return new OhlcDiagnosticDryRunReport(
                IsIncomplete: true,
                IncompleteReasons: reasons,
                CanonicalSymbolCount: totalSymbols,
                AnomalousSymbolCount: anomalousSymbols,
                ProjectedOwnedBytes: projectedOwnedBytes,
                OwnedBytesThreshold: DiagnosticBreakerMaxOwnedBytes,
                BreakerState: OhlcDiagnosticBreakerState.Incomplete,
                IsTripped: false,
                Entries: entryList);
        }

        if (totalSymbols == 0)
        {
            return new OhlcDiagnosticDryRunReport(
                IsIncomplete: false,
                IncompleteReasons: Array.Empty<string>(),
                CanonicalSymbolCount: 0,
                AnomalousSymbolCount: 0,
                ProjectedOwnedBytes: projectedOwnedBytes,
                OwnedBytesThreshold: DiagnosticBreakerMaxOwnedBytes,
                BreakerState: OhlcDiagnosticBreakerState.Skipped,
                IsTripped: false,
                Entries: entryList);
        }

        bool countTripped = anomalousSymbols > DiagnosticBreakerMaxAnomalous;
        bool ratioTripped = totalSymbols >= DiagnosticBreakerMinSymbols
            && checked((long)DiagnosticBreakerRatioFactor * anomalousSymbols) > totalSymbols;
        bool capacityTripped = projectedOwnedBytes.HasValue && projectedOwnedBytes.Value >= DiagnosticBreakerMaxOwnedBytes;
        bool tripped = countTripped || ratioTripped || capacityTripped;

        return new OhlcDiagnosticDryRunReport(
            IsIncomplete: false,
            IncompleteReasons: Array.Empty<string>(),
            CanonicalSymbolCount: totalSymbols,
            AnomalousSymbolCount: anomalousSymbols,
            ProjectedOwnedBytes: projectedOwnedBytes,
            OwnedBytesThreshold: DiagnosticBreakerMaxOwnedBytes,
            BreakerState: tripped ? OhlcDiagnosticBreakerState.Trip : OhlcDiagnosticBreakerState.Clear,
            IsTripped: tripped,
            Entries: entryList);
    }

    /// <summary>
    /// Strictly read-only diagnostic dry-run across <c>Data/Daily</c>: detects conflicting canonical duplicates, invalid stems,
    /// and symlinks as <see cref="OhlcDiagnosticBreakerState.Incomplete"/> without writing, repairing, or expiring manifests.
    /// </summary>
    public async Task<OhlcDiagnosticDryRunReport> AuditDiagnosticDryRunAsync(
        long? projectedOwnedBytes = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_dailyDirectory))
        {
            return EvaluateDiagnosticBreaker(
                0,
                0,
                projectedOwnedBytes,
                incomplete: true,
                incompleteReasons: new[] { "missing_daily_directory" });
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(_dailyDirectory, "*.parquet");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return EvaluateDiagnosticBreaker(
                0,
                0,
                projectedOwnedBytes,
                incomplete: true,
                incompleteReasons: new[] { "enumeration_failed" });
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var quarantined = new Dictionary<string, OhlcQuarantineEntry>(StringComparer.Ordinal);
        var incompleteReasons = new List<string>();
        bool incomplete = false;

        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(file);
            if (info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                incomplete = true;
                incompleteReasons.Add($"non_ordinary_entry:{info.Name}");
                continue;
            }

            string stem = Path.GetFileNameWithoutExtension(file);
            if (!TryCanonicalizeSymbol(stem, out string canonical))
            {
                incomplete = true;
                incompleteReasons.Add($"invalid_stem:{stem}");
                continue;
            }

            if (!seen.Add(canonical))
            {
                incomplete = true;
                incompleteReasons.Add($"conflicting_duplicate:{canonical}");
                continue;
            }

            OhlcQuarantineEntry? entry = await InspectDailyFileAsync(canonical, file, cancellationToken).ConfigureAwait(false);
            if (entry is not null)
            {
                quarantined[canonical] = entry;
            }
        }

        OhlcQuarantineEntry[] ordered = quarantined.Values.OrderBy(e => e.Symbol, StringComparer.Ordinal).ToArray();
        return EvaluateDiagnosticBreaker(
            seen.Count,
            ordered.Length,
            projectedOwnedBytes,
            incomplete,
            incompleteReasons,
            ordered);
    }

    private string? ResolveDailyPath(string canonical)
    {
        if (!Directory.Exists(_dailyDirectory))
        {
            return null;
        }

        return ParquetMarketDataProvider.ResolveFilePath(_dailyDirectory, canonical);
    }

    private async Task<OhlcQuarantineEntry?> InspectDailyFileAsync(
        string canonicalSymbol,
        string dailyPath,
        CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(dailyPath);
        long fileSize = fileInfo.Length;
        long ticks = fileInfo.LastWriteTimeUtc.Ticks;

        bool isContinuousFutures = TickerSymbol.IsContinuousFuturesFormat(canonicalSymbol.AsSpan(), TickerSymbolLimits.FileSafetyMaxLength);
        int invalidCount = 0;
        int nonMonotonicCount = 0;
        DateTime? firstInvalidDate = null;
        var reasons = new List<string>();
        void AddReason(string code)
        {
            if (!reasons.Contains(code, StringComparer.Ordinal))
            {
                reasons.Add(code);
            }
        }

        try
        {
            using (await _dbManager.AcquireLockAsync("OhlcQuarantineStore_InspectDaily", cancellationToken).ConfigureAwait(false))
            {
                if (_dbManager.GetConnection() is not DbConnection dbConn)
                {
                    throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
                }

                using DbCommand cmd = dbConn.CreateCommand();
                cmd.CommandText = $"SELECT date, open, high, low, close, volume FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(dailyPath)}') ORDER BY date ASC";
                using DbDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (reader.FieldCount < 6)
                {
                    return new OhlcQuarantineEntry(
                        canonicalSymbol,
                        fileSize,
                        ticks,
                        1,
                        0,
                        null,
                        new[] { MalformedColumnsReasonCode },
                        _timeProvider.GetUtcNow());
                }

                DateTime? previousDate = null;
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    DateTime? rowDate = null;
                    if (!reader.IsDBNull(0))
                    {
                        try
                        {
                            rowDate = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            rowDate = null;
                        }
                    }

                    if (rowDate is null)
                    {
                        invalidCount++;
                        AddReason(NonFiniteOrMissingReasonCode);
                        continue;
                    }

                    if (previousDate is { } prev && rowDate.Value <= prev)
                    {
                        nonMonotonicCount++;
                        firstInvalidDate ??= rowDate.Value;
                        AddReason(NonMonotonicReasonCode);
                    }
                    previousDate = rowDate.Value;

                    bool anyNullOrNonFinite = false;
                    for (int col = 1; col <= 5; col++)
                    {
                        if (reader.IsDBNull(col))
                        {
                            anyNullOrNonFinite = true;
                            break;
                        }

                        object raw = reader.GetValue(col);
                        if (raw is float f && !float.IsFinite(f) || raw is double d && !double.IsFinite(d))
                        {
                            anyNullOrNonFinite = true;
                            break;
                        }
                    }

                    if (anyNullOrNonFinite)
                    {
                        invalidCount++;
                        firstInvalidDate ??= rowDate.Value;
                        AddReason(NonFiniteOrMissingReasonCode);
                        continue;
                    }

                    try
                    {
                        object rawVolume = reader.GetValue(5);
                        bool negativeRawVolume = rawVolume switch
                        {
                            float vf => vf < 0f,
                            double vd => vd < 0d,
                            decimal vm => vm < 0m,
                            long vl => vl < 0L,
                            int vi => vi < 0,
                            short vs => vs < 0,
                            sbyte vsb => vsb < 0,
                            _ => false,
                        };

                        decimal open = DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(1), "open");
                        decimal high = DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(2), "high");
                        decimal low = DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(3), "low");
                        decimal close = DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(4), "close");
                        long volume = negativeRawVolume ? -1L : DuckDbParquetReadHelper.ReadRequiredVolumeInt64(rawVolume);

                        var bar = new CandleData(rowDate.Value, open, high, low, close, volume);
                        IReadOnlyList<CandleViolationCode> codes = CandleInvariant.Describe(bar);
                        bool hasViolation = false;
                        for (int c = 0; c < codes.Count; c++)
                        {
                            CandleViolationCode code = codes[c];
                            if (isContinuousFutures && code == CandleViolationCode.NonPositivePrice)
                            {
                                continue;
                            }

                            hasViolation = true;
                            AddReason(code.ToString());
                        }

                        if (hasViolation)
                        {
                            invalidCount++;
                            firstInvalidDate ??= rowDate.Value;
                        }
                    }
                    catch (Exception ex) when (ex is InvalidDataException or OverflowException or FormatException or InvalidCastException)
                    {
                        invalidCount++;
                        firstInvalidDate ??= rowDate.Value;
                        AddReason(NonFiniteOrMissingReasonCode);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Quarantine audit could not read daily Parquet for {Symbol}", canonicalSymbol);
            return new OhlcQuarantineEntry(
                canonicalSymbol,
                fileSize,
                ticks,
                1,
                0,
                null,
                new[] { MalformedColumnsReasonCode },
                _timeProvider.GetUtcNow());
        }

        if (invalidCount == 0 && nonMonotonicCount == 0)
        {
            return null;
        }

        return new OhlcQuarantineEntry(
            canonicalSymbol,
            fileSize,
            ticks,
            invalidCount,
            nonMonotonicCount,
            firstInvalidDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            reasons,
            _timeProvider.GetUtcNow());
    }

    private async Task<Dictionary<string, OhlcQuarantineEntry>> LoadManifestUnsafeAsync(CancellationToken cancellationToken)
    {
        if (Directory.Exists(_manifestPath))
        {
            throw new QuarantineManifestCorruptException($"OHLC quarantine manifest path '{ManifestFileName}' is a directory.");
        }

        if (!File.Exists(_manifestPath))
        {
            return new Dictionary<string, OhlcQuarantineEntry>(StringComparer.Ordinal);
        }

        try
        {
            string json = await File.ReadAllTextAsync(_manifestPath, cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new QuarantineManifestCorruptException("OHLC quarantine manifest root must be a JSON object.");
            }

            if (!doc.RootElement.TryGetProperty("schemaVersion", out JsonElement versionEl)
                || versionEl.ValueKind != JsonValueKind.Number
                || !versionEl.TryGetInt32(out int version)
                || version != SchemaVersion)
            {
                throw new QuarantineManifestCorruptException($"Unsupported OHLC quarantine manifest schemaVersion (expected {SchemaVersion}).");
            }

            if (!doc.RootElement.TryGetProperty("entries", out JsonElement entriesEl)
                || entriesEl.ValueKind != JsonValueKind.Object)
            {
                throw new QuarantineManifestCorruptException("OHLC quarantine manifest is missing 'entries' object.");
            }

            var result = new Dictionary<string, OhlcQuarantineEntry>(StringComparer.Ordinal);
            foreach (JsonProperty prop in entriesEl.EnumerateObject())
            {
                if (!TryCanonicalizeSymbol(prop.Name, out string canonicalKey)
                    || !string.Equals(prop.Name, canonicalKey, StringComparison.Ordinal))
                {
                    throw new QuarantineManifestCorruptException($"OHLC quarantine manifest contains non-canonical or invalid key '{prop.Name}'.");
                }

                if (prop.Value.ValueKind != JsonValueKind.Object)
                {
                    throw new QuarantineManifestCorruptException($"OHLC quarantine entry for '{canonicalKey}' must be an object.");
                }

                OhlcQuarantineEntry? entry = prop.Value.Deserialize<OhlcQuarantineEntry>(JsonOptions);
                if (entry is null
                    || !string.Equals(entry.Symbol, canonicalKey, StringComparison.Ordinal)
                    || entry.DailyFileSizeBytes < 0
                    || entry.DailyLastWriteTimeUtcTicks < 0
                    || entry.InvalidBarCount < 0
                    || entry.NonMonotonicBarCount < 0
                    || (entry.InvalidBarCount == 0 && entry.NonMonotonicBarCount == 0)
                    || entry.ReasonCodes is null
                    || entry.ReasonCodes.Count == 0
                    || entry.ReasonCodes.Any(string.IsNullOrWhiteSpace)
                    || entry.DetectedAtUtc == default)
                {
                    throw new QuarantineManifestCorruptException($"OHLC quarantine entry for '{canonicalKey}' failed validation.");
                }

                result[canonicalKey] = entry;
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (QuarantineManifestCorruptException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new QuarantineManifestCorruptException("OHLC quarantine manifest is unreadable or corrupt.", ex);
        }
    }

    private async Task SaveManifestUnsafeAsync(
        IReadOnlyDictionary<string, OhlcQuarantineEntry> entries,
        CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(_manifestPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var ordered = new SortedDictionary<string, OhlcQuarantineEntry>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, OhlcQuarantineEntry> kvp in entries)
        {
            ordered[kvp.Key] = kvp.Value;
        }

        var payload = new
        {
            schemaVersion = SchemaVersion,
            entries = ordered,
        };
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        string tempPath = _manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, json, new System.Text.UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            TimeFrameParquetGenerator.AtomicReplaceWithRetry(tempPath, _manifestPath);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }
}
