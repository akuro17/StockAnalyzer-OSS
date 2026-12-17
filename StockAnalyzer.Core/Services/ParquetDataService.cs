#nullable enable

using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Immutable;
using System.Threading;
using System.Globalization;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.PairTrading;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Data service that loads market data from Parquet files using DuckDB.
/// </summary>
public class ParquetDataService : IDataService, IAttestedMonitoringDataSource, IDataReadStatusSource, IPairRawBarSource
{
    /// <summary>Optional source-authored BOOLEAN attestation; absent/null/false is unknown.</summary>
    public const string FinalityColumn = "is_final";
    private readonly DuckDBConnectionManager _dbManager;
    private readonly IReadOnlyParquetConnectionPool? _readPool;
    private readonly MarketDataSettings _settings;
    private readonly ILogger<ParquetDataService> _logger;
    private readonly TimeProvider _clock;
    private readonly PredictionMonitoringSettings _monitoring;
    private readonly string? _attestedCopyRoot;
    private int _copiesSwept;
    private const int TransientLockMaxRetries = 3;
    private const int TransientLockBaseDelayMs = 20;
    internal const string ParquetExtension = ".parquet";
    private const string ParquetSearchPattern = "*" + ParquetExtension;

    public async Task<MonitoringObservation?> LoadMonitoringObservationAsync(string symbol, TimeFrame timeFrame,
        CancellationToken cancellationToken = default)
    {
        if (!MonitoringTimeframes.TryFrom(timeFrame, out _)) return null;
        var basePath = ResolveBasePath(timeFrame);
        var path = ResolveFilePath(basePath, symbol);
        if (path is null) return null;

        using (await _dbManager.AcquireLockAsync("MonitoringObservation", cancellationToken).ConfigureAwait(false))
        {
            // Capture before reading so a delayed older refresh cannot supersede a newer observation.
            var observedUtc = _clock.GetUtcNow();
            if (_dbManager.GetConnection() is not DbConnection connection)
                throw new InvalidOperationException("Connection must support async operations.");
            using var command = connection.CreateCommand();
            // Read all rows, including pending forecasts outside the currently visible chart window.
            command.CommandText = $"SELECT * FROM read_parquet('{FormatDuckDbPath(path)}') ORDER BY date ASC";
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var (snapshot, flags) = await ReadMonitoringRowsAsync(reader, cancellationToken).ConfigureAwait(false);
            return new MonitoringObservation(PredictionLogService.SourceRevision(snapshot), observedUtc, snapshot, flags);
        }
    }

    /// <summary>
    /// Reads every row of a monitoring Parquet without repairing or dropping any of them (a missing value, an invalid bar or a
    /// non-chronological date is a fault), plus the optional source-authored <see cref="FinalityColumn"/> flags.
    /// </summary>
    private static async Task<(ImmutableArray<CandleData> Candles, ImmutableArray<bool> Flags)> ReadMonitoringRowsAsync(
        DbDataReader reader, CancellationToken cancellationToken)
    {
        int date = reader.GetOrdinal("date"), open = reader.GetOrdinal("open"), high = reader.GetOrdinal("high"),
            low = reader.GetOrdinal("low"), close = reader.GetOrdinal("close"), volume = reader.GetOrdinal("volume");
        int final = -1;
        for (int i = 0; i < reader.FieldCount; i++)
            if (reader.GetName(i).Equals(FinalityColumn, StringComparison.OrdinalIgnoreCase)) final = i;
        if (final >= 0 && reader.GetFieldType(final) != typeof(bool))
            throw new InvalidDataException("Provider finality must be a BOOLEAN column.");
        var candles = ImmutableArray.CreateBuilder<CandleData>();
        var flags = ImmutableArray.CreateBuilder<bool>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // Monitoring must not silently repair or discard a source bar, changing the horizon.
            if (reader.IsDBNull(date) || reader.IsDBNull(open) || reader.IsDBNull(high)
                || reader.IsDBNull(low) || reader.IsDBNull(close) || reader.IsDBNull(volume))
                throw new InvalidDataException("Monitoring source has a missing OHLCV value.");
            var candle = new CandleData(DateTime.SpecifyKind(reader.GetDateTime(date), DateTimeKind.Utc),
                DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(open), "open"),
                DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(high), "high"),
                DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(low), "low"),
                DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(close), "close"),
                DuckDbParquetReadHelper.ReadRequiredVolumeInt64(reader.GetValue(volume)));
            if (!candle.IsValid() || candle.Close <= 0
                || candles.Count > 0 && candle.Timestamp <= candles[candles.Count - 1].Timestamp)
                throw new InvalidDataException("Monitoring source has invalid or duplicate chronological bars.");
            candles.Add(candle);
            flags.Add(final >= 0 && !reader.IsDBNull(final) && reader.GetBoolean(final));
        }
        return (candles.ToImmutable(), flags.ToImmutable());
    }

    /// <summary>
    /// Read-only access that never blocks the producer: on Windows an open handle without <see cref="FileShare.Delete"/> would make
    /// the producer's atomic replace of the file fail while it is being read.
    /// </summary>
    private static FileStreamOptions ProducerSharedRead => new()
    {
        Mode = FileMode.Open,
        Access = FileAccess.Read,
        Share = FileShare.ReadWrite | FileShare.Delete,
        Options = FileOptions.Asynchronous
    };

    /// <summary>
    /// Loads the producer attestation sidecar (<c>&lt;instrument&gt;.attest.json</c>) next to the Parquet of the timeframe. No
    /// sidecar means no capability for this instrument (null). The Parquet bytes are copied once, hashed while copying and compared
    /// with the manifest before they are read; any inconsistency is a fault, never a repaired or partial snapshot.
    /// </summary>
    public async Task<AttestedMonitoringSnapshot?> LoadAttestedObservationAsync(string instrumentId, TimeFrame timeframe,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instrumentId)) throw new ArgumentException("An instrument id is required.", nameof(instrumentId));
        if (!MonitoringTimeframes.TryFrom(timeframe, out var expected)) return null;
        // The id becomes a file name: it can never contain a separator, a drive, or a traversal segment.
        if (!AttestedFileNames.IsPlain(instrumentId))
            throw new ArgumentException("The instrument id must be a plain file name stem.", nameof(instrumentId));
        var folder = ResolveBasePath(timeframe);
        var manifestPath = Path.Combine(folder, instrumentId + AttestationManifestReader.FileSuffix);
        if (!File.Exists(manifestPath)) return null;

        byte[] manifestBytes;
        await using (var manifestStream = new FileStream(manifestPath, ProducerSharedRead))
        {
            // Length and bytes come from the same handle, so a producer replacing the file cannot change what is checked and read.
            if (manifestStream.Length > _monitoring.AttestedManifestMaxBytes)
                throw new InvalidDataException("The attestation manifest exceeds the configured size limit.");
            manifestBytes = new byte[manifestStream.Length];
            await manifestStream.ReadExactlyAsync(manifestBytes, ct).ConfigureAwait(false);
        }
        var manifest = AttestationManifestReader.Parse(manifestBytes);
        if (manifest.InstrumentId != instrumentId || manifest.Timeframe != expected)
            throw new InvalidDataException("The attestation manifest does not describe the requested instrument and timeframe.");
        if (!AttestedFileNames.IsPlain(manifest.SourcePath))
            throw new InvalidDataException("The attested Parquet must be a file in the manifest folder.");
        var sourcePath = Path.Combine(folder, manifest.SourcePath);
        if (!File.Exists(sourcePath) || (File.GetAttributes(sourcePath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The attested Parquet is missing or is a link.");

        var copyDirectory = _attestedCopyRoot ?? PredictionMonitoringPaths.AttestedCopyRoot(PredictionMonitoringPaths.DefaultRoot());
        Directory.CreateDirectory(copyDirectory);
        SweepStaleCopies(copyDirectory);
        var copyPath = Path.Combine(copyDirectory, Guid.NewGuid().ToString("N") + ParquetExtension);
        try
        {
            // One private copy is made, and the hash is taken from that copy: the bytes that are verified are the bytes DuckDB reads.
            await using (var input = new FileStream(sourcePath, ProducerSharedRead))
            await using (var output = new FileStream(copyPath, new FileStreamOptions
            { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous }))
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
            string actual;
            await using (var copy = new FileStream(copyPath, new FileStreamOptions
            { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read, Options = FileOptions.Asynchronous }))
                actual = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(copy, ct).ConfigureAwait(false)).ToLowerInvariant();
            if (actual != manifest.SourceSha256)
                throw new InvalidDataException("The attested Parquet does not match the manifest hash (source integrity fault).");

            // ObservedUtc of the snapshot is the producer manifest as_of_utc, not an instant read here.
            ImmutableArray<CandleData> candles;
            using (await _dbManager.AcquireLockAsync("AttestedObservation", ct).ConfigureAwait(false))
            {
                if (_dbManager.GetConnection() is not DbConnection connection)
                    throw new InvalidOperationException("Connection must support async operations.");
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT * FROM read_parquet('{FormatDuckDbPath(copyPath)}') ORDER BY date ASC";
                using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                candles = (await ReadMonitoringRowsAsync(reader, ct).ConfigureAwait(false)).Candles;
            }
            if (candles.Length != manifest.RowCount || candles.Length != manifest.Bars.Count)
                throw new InvalidDataException("The attested Parquet row count differs from the manifest evidence.");
            var evidence = ImmutableArray.CreateBuilder<BarEvidence>(candles.Length);
            for (int i = 0; i < candles.Length; i++)
            {
                var bar = manifest.Bars[i];
                if (DateOnly.FromDateTime(candles[i].Timestamp) != bar.Date)
                    throw new InvalidDataException("A Parquet date does not match its bar evidence in row order.");
                evidence.Add(new BarEvidence(PredictionLogService.Utc(candles[i].Timestamp), bar.PeriodStartUtc, bar.PeriodEndUtc, bar.AvailableAtUtc, bar.Finality));
            }
            var snapshot = new AttestedMonitoringSnapshot(manifest.ProviderId, manifest.InstrumentId, manifest.Timeframe, manifest.RevisionEpoch,
                manifest.ProviderSequence, PredictionLogService.SourceRevision(candles), manifest.AsOfUtc, candles, evidence.ToImmutable(),
                [.. manifest.Tombstones]);
            AttestedSnapshotRules.Validate(snapshot, _clock.GetUtcNow());
            return snapshot;
        }
        finally
        {
            try { File.Delete(copyPath); } catch (IOException) { } catch (UnauthorizedAccessException) { } // a working copy; a leftover is harmless
        }
    }

    /// <summary>
    /// Once per service instance: removes working copies a crash left behind (older than the configured retention by last write).
    /// Best effort: a copy another instance is writing or reading is recent or locked and stays; no failure reaches the caller.
    /// </summary>
    private void SweepStaleCopies(string directory)
    {
        if (Interlocked.Exchange(ref _copiesSwept, 1) != 0) return;
        var oldest = _clock.GetUtcNow() - _monitoring.AttestedWorkingCopyRetention;
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, ParquetSearchPattern))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(path) >= oldest.UtcDateTime) continue;
                    File.Delete(path);
                    _logger.LogInformation("Removed a stale attestation working copy {Path}.", path);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public ParquetDataService(
        DuckDBConnectionManager dbManager,
        IOptions<MarketDataSettings> settings,
        ILogger<ParquetDataService>? logger = null,
        TimeProvider? timeProvider = null,
        IOptions<PredictionMonitoringSettings>? monitoringOptions = null,
        string? attestedCopyRoot = null,
        IReadOnlyParquetConnectionPool? readPool = null)
    {
        _attestedCopyRoot = attestedCopyRoot;
        _clock = timeProvider ?? TimeProvider.System;
        _monitoring = monitoringOptions?.Value ?? new PredictionMonitoringSettings();
        _dbManager = dbManager;
        _readPool = readPool;
        _settings = settings.Value;
        _logger = logger ?? NullLogger<ParquetDataService>.Instance;
    }

    public async Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        => await LoadCandlesAsync(symbol, timeFrame, count, includePartialBar: true, CancellationToken.None).ConfigureAwait(false);

    /// <summary>
    /// Unchanged contract: every failure, cancellation included, is logged and answered with an empty list, so a caller cannot tell a missing file
    /// from an unreadable one (see <see cref="LoadCandlesWithStatusAsync"/> for that). Only an unsupported time frame still throws.
    /// </summary>
    public async Task<IReadOnlyList<CandleData>> LoadCandlesAsync(
        string symbol,
        TimeFrame timeFrame,
        int count,
        bool includePartialBar,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return (await ReadCandlesAsync(symbol, timeFrame, count, includePartialBar, cancellationToken).ConfigureAwait(false)).Candles;
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogError(ex, "Failed to load candles from Parquet for {Symbol}", symbol);
            return Array.Empty<CandleData>();
        }
    }

    /// <inheritdoc />
    public Task<DataReadResult> LoadCandlesWithStatusAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken = default)
        => ReadCandlesAsync(symbol, timeFrame, count, includePartialBar: true, cancellationToken);

    /// <summary>The one read behind both public loads. Cancellation propagates; any other failure is logged once and reported as <see cref="DataReadStatus.Unreadable"/>.</summary>
    private async Task<DataReadResult> ReadCandlesAsync(
        string symbol,
        TimeFrame timeFrame,
        int count,
        bool includePartialBar,
        CancellationToken cancellationToken)
    {
        var basePath = ResolveBasePath(timeFrame);

        var filePath = ResolveFilePath(basePath, symbol);
        if (filePath == null)
        {
            _logger.LogDebug("Parquet file not found for symbol {Symbol} in {BasePath}", symbol, basePath);
            return new DataReadResult(DataReadStatus.FileMissing, Array.Empty<CandleData>());
        }

        try
        {
            if (_readPool is not null)
            {
                return await ReadCandlesPooledAsync(symbol, timeFrame, count, includePartialBar, filePath, cancellationToken).ConfigureAwait(false);
            }

            using (await _dbManager.AcquireLockAsync("LoadCandles", cancellationToken).ConfigureAwait(false))
            {
                var connection = _dbManager.GetConnection();
                if (connection is not DbConnection dbConnection)
                {
                    throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
                }

                return await ExecuteCandleReadAsync(dbConnection, symbol, timeFrame, count, includePartialBar, filePath, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load candles from Parquet for {Symbol}", symbol);
            return new DataReadResult(DataReadStatus.Unreadable, Array.Empty<CandleData>());
        }
    }

    private async Task<DataReadResult> ReadCandlesPooledAsync(
        string symbol,
        TimeFrame timeFrame,
        int count,
        bool includePartialBar,
        string filePath,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var lease = await _readPool!.AcquireLeaseAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await ExecuteCandleReadAsync(lease.Connection, symbol, timeFrame, count, includePartialBar, filePath, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lease.MarkFaulted();
                throw;
            }
            catch (InvalidDataException)
            {
                // File content anomaly (e.g. non-finite values); the pooled DuckDB connection remains healthy.
                throw;
            }
            catch (Exception ex) when (attempt < TransientLockMaxRetries && ReadOnlyDuckDbConnectionPool.IsTransientParquetLock(ex, filePath))
            {
                lease.MarkFaulted();
                int delayMs = TransientLockBaseDelayMs * (1 << attempt);
                _logger.LogDebug(ex, "Transient Parquet lock while reading {Symbol} ({FilePath}); retrying in {DelayMs}ms (attempt {Attempt}/{MaxRetries}).",
                    symbol, filePath, delayMs, attempt + 1, TransientLockMaxRetries);
                await Task.Delay(TimeSpan.FromMilliseconds(delayMs), cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                lease.MarkFaulted();
                throw;
            }
        }
    }

    private async Task<DataReadResult> ExecuteCandleReadAsync(
        DbConnection dbConnection,
        string symbol,
        TimeFrame timeFrame,
        int count,
        bool includePartialBar,
        string filePath,
        CancellationToken cancellationToken)
    {
        DateTime? referenceDate = null;
        if (!includePartialBar && TimeFrameAggregator.IsPeriodFrame(timeFrame))
        {
            var dailyBasePath = ResolveBasePath(TimeFrame.D1);
            var dailyFilePath = ResolveFilePath(dailyBasePath, symbol);
            if (dailyFilePath != null)
            {
                using var maxDateCmd = dbConnection.CreateCommand();
                maxDateCmd.CommandText = $"SELECT MAX(date) FROM read_parquet('{FormatDuckDbPath(dailyFilePath)}') WHERE close IS NOT NULL AND date IS NOT NULL";
                var maxDateVal = await maxDateCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (maxDateVal != null && maxDateVal != DBNull.Value)
                {
                    referenceDate = Convert.ToDateTime(maxDateVal).Date;
                }
            }
        }

        var candles = new List<CandleData>();
        using var command = dbConnection.CreateCommand();

        int fetchLimit = (!includePartialBar && TimeFrameAggregator.IsPeriodFrame(timeFrame) && count > 0)
            ? checked(count + 1)
            : count;

        string limitClause = fetchLimit > 0 ? $"LIMIT {fetchLimit}" : "";
        command.CommandText = $"SELECT date, open, high, low, close, volume FROM read_parquet('{FormatDuckDbPath(filePath)}') WHERE close IS NOT NULL AND date IS NOT NULL ORDER BY date DESC {limitClause}";

        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(4)) continue;

            // DuckDB's ADO provider returns DateTimeKind.Unspecified regardless of the
            // underlying Parquet data's own UTC timestamps; re-stamp Kind=Utc here so
            // downstream consumers that validate it (e.g. BacktestInput) accept these bars.
            var dt = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc);
            var close = DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(4), "close");
            var open = reader.IsDBNull(1) ? close : DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(1), "open");
            var high = reader.IsDBNull(2) ? Math.Max(open, close) : DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(2), "high");
            var low = reader.IsDBNull(3) ? Math.Min(open, close) : DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(3), "low");
            var volume = reader.IsDBNull(5) ? 0L : DuckDbParquetReadHelper.ReadRequiredVolumeInt64(reader.GetValue(5));

            candles.Add(new CandleData(dt, open, high, low, close, volume));
        }

        // Reverse to get ASC order for the chart
        candles.Reverse();

        if (!includePartialBar && referenceDate is { } refDate)
        {
            while (candles.Count > 0 && TimeFrameAggregator.IsPartialPeriod(candles[^1].Timestamp, timeFrame, refDate))
            {
                candles.RemoveAt(candles.Count - 1);
            }
        }

        if (count > 0 && candles.Count > count)
        {
            candles.RemoveRange(0, candles.Count - count);
        }

        // Diagnose the series actually returned to callers (when count > 0, only the requested trailing window; full file when count <= 0).
        var diagnostics = CandleInvariant.DiagnoseSeries(symbol, candles);
        if (diagnostics.HasIssues)
        {
            _logger.LogWarning(
                "OHLCV diagnostic warning for {Symbol} ({TimeFrame}): {InvalidCount} invalid bar(s), {NonMonotonicCount} non-monotonic/duplicate timestamp(s), first at {FirstDate:yyyy-MM-dd} ({Detail}). Rows retained unchanged.",
                symbol,
                timeFrame,
                diagnostics.InvalidBarCount,
                diagnostics.NonMonotonicBarCount,
                diagnostics.FirstInvalidTimestamp,
                diagnostics.FirstViolationDetail ?? string.Empty);
        }

        _logger.LogInformation("Loaded {Count} candles for {Symbol} from {FilePath}", candles.Count, symbol, filePath);
        return new DataReadResult(
            DataReadStatus.Read,
            candles,
            diagnostics.InvalidBarCount,
            diagnostics.NonMonotonicBarCount,
            diagnostics.FirstInvalidTimestamp);
    }

    private string ResolveBasePath(TimeFrame timeFrame)
    {
        var (configuredPath, relativeFallback) = timeFrame switch
        {
            TimeFrame.D1 => (_settings.DailyDataPath, MarketDataSettings.DefaultDailyDataPath),
            TimeFrame.W1 => (_settings.WeeklyDataPath, "Data/Weekly"),
            TimeFrame.MN1 => (_settings.MonthlyDataPath, "Data/Monthly"),
            _ => throw new NotSupportedException($"TimeFrame {timeFrame} is not currently supported for direct Parquet loading.")
        };
        return Common.PathDiscovery.ResolveDataPath(configuredPath, relativeFallback, ParquetSearchPattern);
    }

    private static string? ResolveFilePath(string basePath, string symbol) =>
        ParquetMarketDataProvider.ResolveFilePath(basePath, symbol);

    private static string FormatDuckDbPath(string path) =>
        ParquetMarketDataProvider.FormatDuckDbPath(path);

    public async Task<ImmutableArray<PairRawBar>> ReadPairRawBarsAsync(
        string symbol,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default)
    {
        if (startDate is { } start && endDate is { } end && start > end)
        {
            throw new ArgumentException("startDate must be less than or equal to endDate.", nameof(startDate));
        }

        if (string.IsNullOrWhiteSpace(symbol))
        {
            return ImmutableArray<PairRawBar>.Empty;
        }

        string basePath = Common.PathDiscovery.ResolveDataPathWithoutCreating(
            _settings.DailyDataPath,
            MarketDataSettings.DefaultDailyDataPath,
            ParquetSearchPattern);
        if (!Directory.Exists(basePath))
        {
            return ImmutableArray<PairRawBar>.Empty;
        }

        string? filePath = ResolveFilePath(basePath, symbol);
        if (filePath is null)
        {
            return ImmutableArray<PairRawBar>.Empty;
        }

        try
        {
            return await DuckDbParquetReadHelper.ExecuteReadAsync(
                _readPool,
                _dbManager,
                "ReadPairRawBars",
                symbol,
                filePath,
                _logger,
                (conn, ct) => ExecutePairRawBarReadAsync(conn, filePath, startDate, endDate, ct),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read pair raw bars for {Symbol} from {FilePath}.", symbol, filePath);
            return ImmutableArray<PairRawBar>.Empty;
        }
    }

    private static async Task<ImmutableArray<PairRawBar>> ExecutePairRawBarReadAsync(
        DbConnection dbConnection,
        string filePath,
        DateOnly? startDate,
        DateOnly? endDate,
        CancellationToken cancellationToken)
    {
        string escapedPath = FormatDuckDbPath(filePath);
        bool hasDividends = false;
        bool hasStockSplits = false;

        using (var describeCommand = dbConnection.CreateCommand())
        {
            describeCommand.CommandText = $"DESCRIBE SELECT * FROM read_parquet('{escapedPath}')";
            using var describeReader = await describeCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await describeReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (describeReader.IsDBNull(0))
                {
                    continue;
                }

                string? columnName = describeReader.GetValue(0)?.ToString();
                if (string.Equals(columnName, "dividends", StringComparison.OrdinalIgnoreCase))
                {
                    hasDividends = true;
                }
                else if (string.Equals(columnName, "stock_splits", StringComparison.OrdinalIgnoreCase))
                {
                    hasStockSplits = true;
                }
            }
        }

        string dividendsExpr = hasDividends ? "dividends" : "CAST(NULL AS DOUBLE)";
        string stockSplitsExpr = hasStockSplits ? "stock_splits" : "CAST(NULL AS DOUBLE)";

        var rows = ImmutableArray.CreateBuilder<PairRawBar>();
        using var command = dbConnection.CreateCommand();
        command.CommandText =
            $"SELECT date, open, high, low, close, volume, {dividendsExpr}, {stockSplitsExpr} " +
            $"FROM read_parquet('{escapedPath}') " +
            "WHERE close IS NOT NULL AND date IS NOT NULL " +
            "ORDER BY date ASC";

        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            DateOnly tradingDate = DuckDbParquetReadHelper.ConvertToDateOnly(reader.GetValue(0));
            if (startDate is { } minDate && tradingDate < minDate)
            {
                continue;
            }

            if (endDate is { } maxDate && tradingDate > maxDate)
            {
                break;
            }

            decimal? rawCloseOpt = DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(4));
            if (rawCloseOpt is not { } rawClose || rawClose <= 0m)
            {
                continue;
            }

            decimal? rawOpen = reader.IsDBNull(1)
                ? null
                : DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(1));
            decimal rawHigh = reader.IsDBNull(2)
                ? rawClose
                : DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(2)) ?? rawClose;
            decimal rawLow = reader.IsDBNull(3)
                ? rawClose
                : DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(3)) ?? rawClose;
            long volume = reader.IsDBNull(5)
                ? 0L
                : ConvertPairBarVolume(reader.GetValue(5));
            decimal? rawDividend = reader.IsDBNull(6)
                ? null
                : DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(6));
            decimal? splitFactor = reader.IsDBNull(7)
                ? null
                : DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(7));

            var bar = new PairRawBar(
                tradingDate,
                rawOpen,
                rawHigh,
                rawLow,
                rawClose,
                volume,
                splitFactor,
                rawDividend);

            if (rows.Count > 0 && rows[^1].TradingDate == tradingDate)
            {
                rows[^1] = bar;
            }
            else
            {
                rows.Add(bar);
            }
        }

        return rows.ToImmutable();
    }

    private const string PairDailyBasisSidecarSuffix = ".pair-basis.v1.json";
    private const int PairDailyBasisSidecarSchemaVersion = 1;
    // Only a closed v1 envelope is read here, never a history or list of events.
    private const int MaxPairDailyBasisSidecarBytes = 4 * 1024;

    /// <inheritdoc />
    public async ValueTask<PairAttestedRawBarRead> ReadAttestedPairRawBarsAsync(
        string symbol,
        DateOnly? endDate,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(symbol) || !AttestedFileNames.IsPlain(symbol))
        {
            return new(PairAttestedReadStatus.Unavailable);
        }

        try
        {
            string basePath = Common.PathDiscovery.ResolveDataPathWithoutCreating(
                _settings.DailyDataPath, MarketDataSettings.DefaultDailyDataPath, ParquetSearchPattern);
            if (!Directory.Exists(basePath))
            {
                return new(PairAttestedReadStatus.MissingSidecar);
            }

            string? parquet = ResolveFilePath(basePath, symbol);
            if (parquet is null)
            {
                return new(PairAttestedReadStatus.MissingSidecar);
            }

            if (!AttestedFileNames.IsPlain(Path.GetFileName(parquet)))
            {
                return new(PairAttestedReadStatus.InvalidSidecar);
            }

            string manifest = parquet + PairDailyBasisSidecarSuffix;
            if (!File.Exists(manifest))
            {
                return new(PairAttestedReadStatus.MissingSidecar);
            }

            if (((File.GetAttributes(manifest) | File.GetAttributes(parquet)) & FileAttributes.ReparsePoint) != 0)
            {
                return new(PairAttestedReadStatus.InvalidSidecar);
            }

            await using var stream = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            long length = stream.Length;
            if (length <= 0 || length > MaxPairDailyBasisSidecarBytes)
            {
                return new(PairAttestedReadStatus.InvalidSidecar);
            }

            byte[] bytes = new byte[(int)length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);

            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schema_version", out JsonElement schema)
                || schema.ValueKind != JsonValueKind.Number
                || !schema.TryGetInt32(out int version)
                || version != PairDailyBasisSidecarSchemaVersion
                || !root.TryGetProperty("canonical_symbol", out JsonElement declaredSymbol)
                || declaredSymbol.ValueKind != JsonValueKind.String
                || !declaredSymbol.ValueEquals(symbol)
                || !root.TryGetProperty("timeframe", out JsonElement timeframe)
                || timeframe.ValueKind != JsonValueKind.String
                || !timeframe.ValueEquals("D1")
                || !root.TryGetProperty("split_history", out JsonElement splitHistory)
                || splitHistory.ValueKind != JsonValueKind.Object
                || !splitHistory.TryGetProperty("status", out JsonElement status)
                || status.ValueKind != JsonValueKind.String)
            {
                return new(PairAttestedReadStatus.InvalidSidecar);
            }

            // Daily v1 is an unverified update journal, not an evidence issuer. Do not hash
            // market rows or open the legacy bar reader just to reject it; neither a valid
            // generation hash nor text claiming "Verified" can accredit an upstream source.
            return new(status.ValueEquals("Unverified")
                ? PairAttestedReadStatus.UnverifiedSource
                : PairAttestedReadStatus.UnsupportedEvidenceIssuer);
        }
        catch (FileNotFoundException)
        {
            return new(PairAttestedReadStatus.MissingSidecar);
        }
        catch (DirectoryNotFoundException)
        {
            return new(PairAttestedReadStatus.MissingSidecar);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException)
        {
            return new(PairAttestedReadStatus.InvalidSidecar);
        }
    }

    /// <summary>
    /// Computes the cumulative product of strictly positive post-date stock split factors
    /// occurring strictly after <paramref name="afterDateExclusive"/> without exposing future OHLC,
    /// dividend, or date series to callers.
    /// Returns <c>1m</c> when the symbol file or <c>stock_splits</c> column is unavailable.
    /// </summary>
    public async Task<decimal> GetPostDateSplitMultiplierAsync(
        string symbol,
        DateOnly afterDateExclusive,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return 1m;
        }

        string trimmedSymbol = symbol.Trim();
        if (!AttestedFileNames.IsPlain(trimmedSymbol))
        {
            return 1m;
        }

        string basePath = Common.PathDiscovery.ResolveDataPathWithoutCreating(
            _settings.DailyDataPath,
            MarketDataSettings.DefaultDailyDataPath,
            ParquetSearchPattern);
        if (!Directory.Exists(basePath))
        {
            return 1m;
        }

        string? resolvedPath = ResolveFilePath(basePath, trimmedSymbol);
        if (resolvedPath is null)
        {
            return 1m;
        }

        string fileName = Path.GetFileName(resolvedPath);
        if (!AttestedFileNames.IsPlain(fileName))
        {
            return 1m;
        }

        string filePath = Path.Combine(basePath, fileName);
        if (!File.Exists(filePath))
        {
            return 1m;
        }

        try
        {
            return await DuckDbParquetReadHelper.ExecuteReadAsync(
                _readPool,
                _dbManager,
                "GetPostDateSplitMultiplier",
                trimmedSymbol,
                filePath,
                _logger,
                (conn, ct) => ExecutePostDateSplitMultiplierReadAsync(conn, filePath, afterDateExclusive, ct),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OverflowException ex)
        {
            string sanitized = ExceptionSanitizer.Sanitize(ex.Message);
            throw new InvalidOperationException(
                $"Post-date split multiplier overflowed for symbol '{trimmedSymbol}': {sanitized}",
                ex);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            string sanitized = ExceptionSanitizer.Sanitize(ex.Message);
            _logger.LogError(
                "Failed to read post-date split multiplier for {Symbol}: {Error}",
                trimmedSymbol,
                sanitized);
            throw new InvalidOperationException(
                $"Failed to read post-date split multiplier for symbol '{trimmedSymbol}': {sanitized}",
                ex);
        }
    }

    private static async Task<decimal> ExecutePostDateSplitMultiplierReadAsync(
        DbConnection dbConnection,
        string filePath,
        DateOnly afterDateExclusive,
        CancellationToken cancellationToken)
    {
        string escapedPath = FormatDuckDbPath(filePath);
        bool hasStockSplits = false;

        using (var describeCommand = dbConnection.CreateCommand())
        {
            describeCommand.CommandText = $"DESCRIBE SELECT * FROM read_parquet('{escapedPath}')";
            using var describeReader = await describeCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await describeReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (describeReader.IsDBNull(0))
                {
                    continue;
                }

                string? columnName = describeReader.GetValue(0)?.ToString();
                if (string.Equals(columnName, "stock_splits", StringComparison.OrdinalIgnoreCase))
                {
                    hasStockSplits = true;
                    break;
                }
            }
        }

        if (!hasStockSplits)
        {
            return 1m;
        }

        using var command = dbConnection.CreateCommand();
        command.CommandText =
            $"SELECT date, stock_splits FROM read_parquet('{escapedPath}') " +
            "WHERE close IS NOT NULL AND date IS NOT NULL " +
            "ORDER BY date ASC";

        decimal multiplier = 1m;
        DateOnly? currentDate = null;
        decimal? currentSplit = null;

        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            DateOnly tradingDate = DuckDbParquetReadHelper.ConvertToDateOnly(reader.GetValue(0));
            if (tradingDate <= afterDateExclusive)
            {
                continue;
            }

            decimal? splitFactor = reader.IsDBNull(1)
                ? null
                : DuckDbParquetReadHelper.ReadNullableFloatingOrDecimal(reader.GetValue(1));

            if (currentDate.HasValue && currentDate.Value == tradingDate)
            {
                // Duplicate date normalization: last row wins.
                currentSplit = splitFactor;
                continue;
            }

            if (currentDate.HasValue)
            {
                if (currentSplit is < 0m)
                {
                    throw new InvalidOperationException(
                        $"Negative stock split factor encountered on {currentDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.");
                }

                if (currentSplit is > 0m and not 1m)
                {
                    checked
                    {
                        multiplier *= currentSplit.Value;
                    }
                }
            }

            currentDate = tradingDate;
            currentSplit = splitFactor;
        }

        if (currentDate.HasValue)
        {
            if (currentSplit is < 0m)
            {
                throw new InvalidOperationException(
                    $"Negative stock split factor encountered on {currentDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.");
            }

            if (currentSplit is > 0m and not 1m)
            {
                checked
                {
                    multiplier *= currentSplit.Value;
                }
            }
        }

        return multiplier;
    }

    private static long ConvertPairBarVolume(object? raw)
    {
        switch (raw)
        {
            case null or DBNull:
                return 0L;
            case long l:
                return l < 0L ? 0L : l;
            case int i:
                return i < 0 ? 0L : i;
            case short s:
                return s < 0 ? 0L : s;
            case sbyte sb:
                return sb < 0 ? 0L : sb;
            case byte b:
                return b;
            case ushort us:
                return us;
            case uint ui:
                return ui;
            case ulong ul:
                return ul > long.MaxValue ? long.MaxValue : (long)ul;
            case float f:
                if (!float.IsFinite(f) || f <= 0f) return 0L;
                return f >= long.MaxValue ? long.MaxValue : (long)f;
            case double d:
                if (!double.IsFinite(d) || d <= 0d) return 0L;
                return d >= long.MaxValue ? long.MaxValue : (long)d;
            case decimal dec:
                if (dec <= 0m) return 0L;
                return dec >= long.MaxValue ? long.MaxValue : (long)dec;
            default:
                try
                {
                    double parsed = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                    if (!double.IsFinite(parsed) || parsed <= 0d) return 0L;
                    return parsed >= long.MaxValue ? long.MaxValue : (long)parsed;
                }
                catch
                {
                    return 0L;
                }
        }
    }
}
