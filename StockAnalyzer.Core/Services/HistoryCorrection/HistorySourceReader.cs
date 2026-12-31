using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Reads raw daily Parquet columns with SHA-256 version pinning, preserves missing/invalid/fractional cell states,
/// mirrors <see cref="OhlcQuarantineStore"/> diagnostics without mutating manifests, and identifies repeated calendar days.
/// </summary>
public sealed class HistorySourceReader : IHistorySourceReader
{
    public const string NonMonotonicReasonCode = "NonMonotonicTimestamp";
    public const string NonFiniteOrMissingReasonCode = "NonFiniteOrMissing";
    public const string MalformedColumnsReasonCode = "MalformedColumns";
    public const string DuplicateCalendarDayReasonCode = "DuplicateCalendarDay";

    private static readonly string[] RequiredColumns = ["date", "open", "high", "low", "close", "volume"];

    private readonly string _dailyDirectory;
    private readonly IReadOnlyParquetConnectionPool? _readPool;
    private readonly DuckDBConnectionManager? _dbManager;
    private readonly ILogger<HistorySourceReader> _logger;
    private long _generationCounter;

    public HistorySourceReader(
        IOptions<MarketDataSettings> settings,
        IReadOnlyParquetConnectionPool? readPool = null,
        DuckDBConnectionManager? dbManager = null,
        ILogger<HistorySourceReader>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        MarketDataSettings resolved = settings.Value ?? new MarketDataSettings();
        _dailyDirectory = PathDiscovery.ResolveDataPathWithoutCreating(resolved.DailyDataPath, MarketDataSettings.DefaultDailyDataPath);
        _readPool = readPool;
        _dbManager = dbManager;
        _logger = logger ?? NullLogger<HistorySourceReader>.Instance;
    }

    public async Task<HistorySourceLoadResult> LoadDailySnapshotAsync(string symbol, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TickerSymbol.TryCanonicalizeNonSynthetic(symbol, out string canonical) || !AttestedFileNames.IsPlain(canonical))
        {
            return HistorySourceLoadResult.Error("Invalid or unsupported symbol.");
        }

        if (_readPool is null && _dbManager is null)
        {
            return HistorySourceLoadResult.Unavailable("Parquet read connection is unavailable.");
        }

        string rootIdentity = Path.GetFullPath(_dailyDirectory);
        if (!Directory.Exists(rootIdentity))
        {
            return HistorySourceLoadResult.NoData();
        }

        string? dailyPath = ParquetMarketDataProvider.ResolveFilePath(rootIdentity, canonical);
        if (dailyPath is null)
        {
            if (HasBlockedReparseCandidate(rootIdentity, canonical))
            {
                return HistorySourceLoadResult.Blocked("Daily data file is a reparse point or unreadable.");
            }

            return HistorySourceLoadResult.NoData();
        }

        const int maxAttempts = 2;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileFingerprint before;
            try
            {
                before = await CaptureFileFingerprintAsync(dailyPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return HistorySourceLoadResult.NoData();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return HistorySourceLoadResult.Error($"Unable to access daily file: {ex.Message}");
            }

            RawReadPayload payload;
            try
            {
                payload = await ReadRawParquetAsync(canonical, dailyPath, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                return HistorySourceLoadResult.Error(ex.Message);
            }
            catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.LogWarning(ex, "Failed to read raw daily Parquet for {Symbol}", canonical);
                return HistorySourceLoadResult.Error($"Failed to read daily Parquet: {ex.Message}");
            }

            FileFingerprint after;
            try
            {
                after = await CaptureFileFingerprintAsync(dailyPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (attempt + 1 < maxAttempts)
                {
                    continue;
                }

                return HistorySourceLoadResult.SourceChanged("Daily file changed during read.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return HistorySourceLoadResult.Error($"Unable to verify daily file after read: {ex.Message}");
            }

            if (before != after)
            {
                if (attempt + 1 < maxAttempts)
                {
                    continue;
                }

                return HistorySourceLoadResult.SourceChanged("Daily file changed during snapshot read.");
            }

            long generation = Interlocked.Increment(ref _generationCounter);
            HistorySourceSnapshot snapshot = BuildSnapshot(
                rootIdentity,
                canonical,
                dailyPath,
                after,
                generation,
                payload);

            return snapshot.Rows.Count == 0
                ? HistorySourceLoadResult.Empty(snapshot)
                : HistorySourceLoadResult.Loaded(snapshot);
        }

        return HistorySourceLoadResult.SourceChanged("Daily file changed during snapshot read.");
    }

    private async Task<RawReadPayload> ReadRawParquetAsync(
        string canonicalSymbol,
        string dailyPath,
        CancellationToken cancellationToken)
    {
        string formattedPath = ParquetMarketDataProvider.FormatDuckDbPath(dailyPath);

        return await DuckDbParquetReadHelper.ExecuteReadAsync(
            _readPool,
            _dbManager,
            "HistorySourceReader_LoadDaily",
            canonicalSymbol,
            dailyPath,
            _logger,
            async (connection, ct) =>
            {
                var schemaEntries = new List<(string Name, string Type)>();
                using (DbCommand schemaCmd = connection.CreateCommand())
                {
                    schemaCmd.CommandText = $"SELECT column_name, column_type FROM (DESCRIBE SELECT * FROM read_parquet('{formattedPath}'));";
                    using DbDataReader schemaReader = await schemaCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await schemaReader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        string colName = schemaReader.IsDBNull(0) ? string.Empty : schemaReader.GetString(0);
                        string colType = schemaReader.IsDBNull(1) ? string.Empty : schemaReader.GetString(1);
                        schemaEntries.Add((colName, colType));
                    }
                }

                var columnLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach ((string name, string _) in schemaEntries)
                {
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (!columnLookup.TryAdd(name, name))
                    {
                        throw new InvalidDataException($"{MalformedColumnsReasonCode}: Duplicate column '{name}' in daily Parquet.");
                    }
                }

                var actualRequired = new string[RequiredColumns.Length];
                for (int i = 0; i < RequiredColumns.Length; i++)
                {
                    if (!columnLookup.TryGetValue(RequiredColumns[i], out string? matched))
                    {
                        throw new InvalidDataException($"{MalformedColumnsReasonCode}: Missing mandatory column '{RequiredColumns[i]}' in daily Parquet.");
                    }

                    actualRequired[i] = matched;
                }

                var schemaSb = new StringBuilder();
                var schemaColumns = new string[schemaEntries.Count];
                for (int i = 0; i < schemaEntries.Count; i++)
                {
                    schemaColumns[i] = schemaEntries[i].Name;
                    schemaSb.Append(schemaEntries[i].Name).Append(':').Append(schemaEntries[i].Type).Append('\n');
                }

                string schemaDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(schemaSb.ToString()))).ToLowerInvariant();

                string selectList = string.Join(", ", actualRequired.Select(ParquetMarketDataProvider.FormatDuckDbIdentifier));
                string dateIdent = ParquetMarketDataProvider.FormatDuckDbIdentifier(actualRequired[0]);

                var rawRows = new List<RawScannedRow>();
                using (DbCommand dataCmd = connection.CreateCommand())
                {
                    dataCmd.CommandText = $"SELECT {selectList} FROM read_parquet('{formattedPath}') ORDER BY {dateIdent} ASC NULLS LAST;";
                    using DbDataReader reader = await dataCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    if (reader.FieldCount < 6)
                    {
                        throw new InvalidDataException($"{MalformedColumnsReasonCode}: Daily Parquet returned fewer than 6 columns.");
                    }

                    int ordinal = 0;
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        rawRows.Add(ReadRow(reader, ordinal++));
                    }
                }

                return new RawReadPayload(schemaColumns, schemaDigest, rawRows);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static RawScannedRow ReadRow(DbDataReader reader, int ordinal)
    {
        DateTime? timestamp = null;
        bool isDateMissingOrUnsupported = false;

        if (reader.IsDBNull(0))
        {
            isDateMissingOrUnsupported = true;
        }
        else
        {
            try
            {
                object rawDate = reader.GetValue(0);
                timestamp = rawDate switch
                {
                    DateTime dt => DateTime.SpecifyKind(dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt, DateTimeKind.Utc),
                    DateOnly d => d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    DateTimeOffset dto => dto.UtcDateTime,
                    _ => DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc),
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                timestamp = null;
                isDateMissingOrUnsupported = true;
            }
        }

        DateOnly? day = timestamp.HasValue ? DateOnly.FromDateTime(timestamp.Value) : null;
        HistoryPriceCell open = ReadPriceCell(reader, 1, "open");
        HistoryPriceCell high = ReadPriceCell(reader, 2, "high");
        HistoryPriceCell low = ReadPriceCell(reader, 3, "low");
        HistoryPriceCell close = ReadPriceCell(reader, 4, "close");
        HistoryVolumeCell volume = ReadVolumeCell(reader, 5);

        return new RawScannedRow(ordinal, day, timestamp, isDateMissingOrUnsupported, open, high, low, close, volume);
    }

    private static HistoryPriceCell ReadPriceCell(DbDataReader reader, int ordinal, string columnName)
    {
        if (reader.IsDBNull(ordinal))
        {
            return new HistoryPriceCell(HistoryCellState.Missing, null);
        }

        object raw = reader.GetValue(ordinal);
        if (raw is float f && !float.IsFinite(f))
        {
            return new HistoryPriceCell(HistoryCellState.NonFinite, null, BitConverter.SingleToUInt32Bits(f), f.ToString(CultureInfo.InvariantCulture));
        }

        if (raw is double d && !double.IsFinite(d))
        {
            return new HistoryPriceCell(HistoryCellState.NonFinite, null, null, d.ToString(CultureInfo.InvariantCulture));
        }

        try
        {
            decimal value = DuckDbParquetReadHelper.ReadRequiredPriceDecimal(raw, columnName);
            uint? bits = raw is float rf ? BitConverter.SingleToUInt32Bits(rf) : null;
            return new HistoryPriceCell(HistoryCellState.Valid, value, bits);
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or FormatException or InvalidCastException)
        {
            string? rawText = Convert.ToString(raw, CultureInfo.InvariantCulture);
            return new HistoryPriceCell(HistoryCellState.Unconvertible, null, null, rawText);
        }
    }

    private static HistoryVolumeCell ReadVolumeCell(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return new HistoryVolumeCell(HistoryCellState.Missing, null);
        }

        object raw = reader.GetValue(ordinal);
        if (raw is float f && !float.IsFinite(f))
        {
            return new HistoryVolumeCell(HistoryCellState.NonFinite, null, RawText: f.ToString(CultureInfo.InvariantCulture));
        }

        if (raw is double d && !double.IsFinite(d))
        {
            return new HistoryVolumeCell(HistoryCellState.NonFinite, null, RawText: d.ToString(CultureInfo.InvariantCulture));
        }

        bool negativeRaw = raw switch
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

        decimal? rawDecimal = null;
        bool hasFractional = false;
        switch (raw)
        {
            case float vf when Math.Abs((double)vf) < IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude:
                try
                {
                    rawDecimal = Convert.ToDecimal(vf);
                    hasFractional = decimal.Truncate(rawDecimal.Value) != rawDecimal.Value;
                }
                catch (OverflowException) { }
                break;
            case double vd when Math.Abs(vd) < IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude:
                try
                {
                    rawDecimal = Convert.ToDecimal(vd);
                    hasFractional = decimal.Truncate(rawDecimal.Value) != rawDecimal.Value;
                }
                catch (OverflowException) { }
                break;
            case decimal vm:
                rawDecimal = vm;
                hasFractional = decimal.Truncate(vm) != vm;
                break;
        }

        try
        {
            long converted = DuckDbParquetReadHelper.ReadRequiredVolumeInt64(raw);
            // If raw volume was a negative fraction such as -0.4, Convert.ToInt64 rounds to 0; preserve null Int64Value with IsNegativeRawVolume.
            long? preservedInt64 = negativeRaw && hasFractional && converted == 0L ? null : converted;
            return new HistoryVolumeCell(
                HistoryCellState.Valid,
                preservedInt64,
                rawDecimal,
                hasFractional,
                negativeRaw,
                hasFractional ? rawDecimal?.ToString(CultureInfo.InvariantCulture) : null);
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or FormatException or InvalidCastException)
        {
            string? rawText = Convert.ToString(raw, CultureInfo.InvariantCulture);
            return new HistoryVolumeCell(HistoryCellState.Unconvertible, null, rawDecimal, hasFractional, negativeRaw, rawText);
        }
    }

    private static HistorySourceSnapshot BuildSnapshot(
        string rootIdentity,
        string canonicalSymbol,
        string dailyPath,
        FileFingerprint fingerprint,
        long generation,
        RawReadPayload payload)
    {
        bool isContinuousFutures = TickerSymbol.IsContinuousFuturesFormat(canonicalSymbol.AsSpan(), TickerSymbolLimits.FileSafetyMaxLength);

        var dayCounts = new Dictionary<DateOnly, int>();
        foreach (RawScannedRow raw in payload.Rows)
        {
            if (raw.Day is { } day)
            {
                dayCounts[day] = dayCounts.GetValueOrDefault(day) + 1;
            }
        }

        int invalidCount = 0;
        int nonMonotonicCount = 0;
        int ambiguousRowCount = 0;
        int abnormalRowCount = 0;
        var storeReasons = new List<string>();
        void AddStoreReason(string code)
        {
            if (!storeReasons.Contains(code, StringComparer.Ordinal))
            {
                storeReasons.Add(code);
            }
        }

        DateTime? previousTimestamp = null;
        var rows = new List<HistorySourceRow>(payload.Rows.Count);

        foreach (RawScannedRow raw in payload.Rows)
        {
            var rowReasons = new List<string>();
            void AddRowReason(string code, bool isStoreReason)
            {
                if (!rowReasons.Contains(code, StringComparer.Ordinal))
                {
                    rowReasons.Add(code);
                }
                if (isStoreReason)
                {
                    AddStoreReason(code);
                }
            }

            bool isInvalid = false;
            bool isNonMonotonic = false;
            bool isAmbiguousDay = raw.Day is { } d && dayCounts.GetValueOrDefault(d) > 1;

            if (raw.OriginalTimestamp is null)
            {
                isInvalid = true;
                invalidCount++;
                AddRowReason(NonFiniteOrMissingReasonCode, isStoreReason: true);
            }
            else
            {
                if (previousTimestamp is { } prev && raw.OriginalTimestamp.Value <= prev)
                {
                    isNonMonotonic = true;
                    nonMonotonicCount++;
                    AddRowReason(NonMonotonicReasonCode, isStoreReason: true);
                }
                previousTimestamp = raw.OriginalTimestamp.Value;

                bool anyMissingOrNonFiniteOrUnconvertible =
                    !raw.Open.IsValid
                    || !raw.High.IsValid
                    || !raw.Low.IsValid
                    || !raw.Close.IsValid
                    || !raw.Volume.IsValid;

                if (anyMissingOrNonFiniteOrUnconvertible)
                {
                    isInvalid = true;
                    invalidCount++;
                    AddRowReason(NonFiniteOrMissingReasonCode, isStoreReason: true);
                }
                else
                {
                    long barVolume = raw.Volume.IsNegativeRawVolume
                        ? -1L
                        : raw.Volume.Int64Value ?? 0L;

                    var bar = CandleData.CreateUnchecked(
                        raw.OriginalTimestamp.Value,
                        raw.Open.DecimalValue!.Value,
                        raw.High.DecimalValue!.Value,
                        raw.Low.DecimalValue!.Value,
                        raw.Close.DecimalValue!.Value,
                        barVolume);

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
                        AddRowReason(code.ToString(), isStoreReason: true);
                    }

                    if (hasViolation)
                    {
                        isInvalid = true;
                        invalidCount++;
                    }
                }
            }

            if (isAmbiguousDay)
            {
                ambiguousRowCount++;
                AddRowReason(DuplicateCalendarDayReasonCode, isStoreReason: false);
            }

            var row = new HistorySourceRow(
                raw.Ordinal,
                raw.Day,
                raw.OriginalTimestamp,
                raw.IsDateMissingOrUnsupported,
                raw.Open,
                raw.High,
                raw.Low,
                raw.Close,
                raw.Volume,
                isInvalid,
                isNonMonotonic,
                isAmbiguousDay,
                rowReasons);

            if (row.IsAbnormal)
            {
                abnormalRowCount++;
            }

            rows.Add(row);
        }

        int ambiguousDayGroupCount = dayCounts.Values.Count(c => c > 1);

        return new HistorySourceSnapshot(
            rootIdentity,
            canonicalSymbol,
            dailyPath,
            fingerprint.SizeBytes,
            fingerprint.LastWriteTimeUtcTicks,
            fingerprint.Sha256Hex,
            payload.SchemaDigest,
            generation,
            payload.SchemaColumns,
            rows,
            invalidCount,
            nonMonotonicCount,
            ambiguousRowCount,
            ambiguousDayGroupCount,
            abnormalRowCount,
            storeReasons);
    }

    private static bool HasBlockedReparseCandidate(string normalizedBase, string canonicalSymbol)
    {
        string baseWithSep = normalizedBase.EndsWith(Path.DirectorySeparatorChar) || normalizedBase.EndsWith(Path.AltDirectorySeparatorChar)
            ? normalizedBase
            : normalizedBase + Path.DirectorySeparatorChar;

        var candidates = new List<string> { canonicalSymbol };
        candidates.Add(canonicalSymbol.StartsWith('^') ? canonicalSymbol.TrimStart('^') : "^" + canonicalSymbol);

        int count = candidates.Count;
        for (int i = 0; i < count; i++)
        {
            string s = candidates[i];
            if (s.Contains('.')) candidates.Add(s.Replace('.', '-'));
            if (s.Contains('-')) candidates.Add(s.Replace('-', '.'));
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            string full = Path.GetFullPath(Path.Combine(normalizedBase, $"{candidates[i]}.parquet"));
            if (!full.StartsWith(baseWithSep, PathDiscovery.PathComparison))
            {
                continue;
            }

            try
            {
                if (!File.Exists(full))
                {
                    continue;
                }

                var fileInfo = new FileInfo(full);
                if (fileInfo.LinkTarget is not null || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<FileFingerprint> CaptureFileFingerprintAsync(string path, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        long size = info.Length;
        long ticks = info.LastWriteTimeUtc.Ticks;

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 65536,
            useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return new FileFingerprint(size, ticks, Convert.ToHexString(hash).ToLowerInvariant());
    }

    private readonly record struct FileFingerprint(long SizeBytes, long LastWriteTimeUtcTicks, string Sha256Hex);

    private sealed record RawReadPayload(
        IReadOnlyList<string> SchemaColumns,
        string SchemaDigest,
        IReadOnlyList<RawScannedRow> Rows);

    private sealed record RawScannedRow(
        int Ordinal,
        DateOnly? Day,
        DateTime? OriginalTimestamp,
        bool IsDateMissingOrUnsupported,
        HistoryPriceCell Open,
        HistoryPriceCell High,
        HistoryPriceCell Low,
        HistoryPriceCell Close,
        HistoryVolumeCell Volume);
}
