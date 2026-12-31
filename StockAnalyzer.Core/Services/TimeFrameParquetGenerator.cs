using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Text;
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
/// Authoritative single producer of Weekly (W1) and Monthly (MN1) Parquet files from Daily (D1) Parquet.
/// Applies canonical date stamping (PeriodStart) and guarantees atomic replacement and read-back verification.
/// </summary>
public sealed class TimeFrameParquetGenerator : ITimeFrameParquetGenerator
{
    private readonly DuckDBConnectionManager _dbManager;
    private readonly MarketDataSettings _settings;
    private readonly ILogger<TimeFrameParquetGenerator> _logger;
    private readonly IOhlcQuarantineStore? _quarantineStore;
    private readonly StorageBrokerOptions? _brokerOptions;
    private readonly StorageAuthorityDetector? _authorityDetector;
    private readonly IStorageBrokerClient? _storageBrokerClient;

    internal Func<Task>? BeforeMonthlyReplaceForTest { get; set; }

    public TimeFrameParquetGenerator(
        DuckDBConnectionManager dbManager,
        IOptions<MarketDataSettings> settings,
        ILogger<TimeFrameParquetGenerator>? logger = null,
        IOhlcQuarantineStore? quarantineStore = null,
        IOptions<StorageBrokerOptions>? brokerOptions = null,
        StorageAuthorityDetector? authorityDetector = null,
        IStorageBrokerClient? storageBrokerClient = null)
    {
        _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        _settings = settings?.Value ?? new MarketDataSettings();
        _logger = logger ?? NullLogger<TimeFrameParquetGenerator>.Instance;
        _quarantineStore = quarantineStore;
        _brokerOptions = brokerOptions?.Value;
        _authorityDetector = authorityDetector;
        _storageBrokerClient = storageBrokerClient;
    }

    /// <inheritdoc/>
    public Task<int> GenerateAsync(string? symbol = null, CancellationToken cancellationToken = default)
        => GenerateAsync(symbol, shouldSkip: null, cancellationToken);

    // The vendor caller guards only the omnibus sweep. Public and independent import paths stay unfiltered.
    internal Task<int> GenerateAsync(string? symbol, Func<string, CancellationToken, Task<bool>>? shouldSkip,
        CancellationToken cancellationToken)
        => GenerateCoreAsync(symbol, shouldSkip, cancellationToken);

    // Capture only the decision that blocked this invocation. Re-reading the manifest could observe a later update.
    internal async Task<(int Failed, OhlcQuarantineEntry? Blocked)> GenerateSingleWithDiagnosticsAsync(
        string symbol, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        OhlcQuarantineEntry? blocked = null;
        int failed = await GenerateCoreAsync(symbol, null, cancellationToken, entry => blocked = entry).ConfigureAwait(false);
        return (failed, blocked);
    }

    private async Task<int> GenerateCoreAsync(string? symbol, Func<string, CancellationToken, Task<bool>>? shouldSkip,
        CancellationToken cancellationToken, Action<OhlcQuarantineEntry>? onBlocked = null)
    {
        var dailyFolder = ResolveBasePath(TimeFrame.D1);
        if (!Directory.Exists(dailyFolder))
        {
            _logger.LogWarning("Daily data directory not found at {DailyFolder}", dailyFolder);
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(symbol))
        {
            if (_brokerOptions is not null || _authorityDetector is not null || _storageBrokerClient is not null)
            {
                string dataRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dailyFolder))) ?? dailyFolder;
                StorageAuthorityDetection authority = (_authorityDetector ?? new StorageAuthorityDetector())
                    .Detect(dataRoot, _brokerOptions ?? new StorageBrokerOptions());
                if (authority.Mode == StorageAuthorityMode.ManagedUnavailable)
                {
                    _logger.LogError("AuthorityUnavailable: managed storage broker is unavailable for {Symbol}.", symbol);
                    return 1;
                }

                if (authority.Mode == StorageAuthorityMode.ManagedAvailable)
                {
                    if (_storageBrokerClient is null)
                    {
                        _logger.LogError("AuthorityUnavailable: storage broker client is not configured.");
                        return 1;
                    }

                    StorageBrokerTransactionResult brokerRes = await _storageBrokerClient.ExecuteClassBOperationAsync(
                        new StorageBrokerClassBRequest(
                            StorageBrokerOperationKind.RegenerateTimeFrames,
                            authority.LogicalRootId ?? _brokerOptions?.LogicalRootId ?? "default",
                            symbol,
                            Guid.NewGuid().ToString("N")),
                        cancellationToken).ConfigureAwait(false);
                    return brokerRes.Success ? 0 : 1;
                }
            }

            bool ok = await GenerateSymbolFromDailyFileAsync(symbol, cancellationToken, onBlocked).ConfigureAwait(false);
            return ok ? 0 : 1;
        }

        var files = Directory.GetFiles(dailyFolder, "*.parquet");
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);

        int failedCount = 0;
        int skippedCount = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sym = Path.GetFileNameWithoutExtension(file);
            if (shouldSkip is not null)
            {
                bool skip = await shouldSkip(sym, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (skip)
                {
                    skippedCount++;
                    continue;
                }
            }
            bool ok = await GenerateSymbolFromDailyFileAsync(sym, cancellationToken).ConfigureAwait(false);
            if (shouldSkip is not null) cancellationToken.ThrowIfCancellationRequested();
            if (!ok)
            {
                failedCount++;
            }
        }

        if (failedCount > 0)
        {
            _logger.LogError("Weekly/monthly generation FAILED for {FailedCount} of {TotalCount} tickers.", failedCount, files.Length - skippedCount);
        }
        else
        {
            _logger.LogInformation("Weekly/monthly generation completed successfully for all {TotalCount} tickers.", files.Length - skippedCount);
        }

        return failedCount;
    }

    private async Task<bool> GenerateSymbolFromDailyFileAsync(string symbol, CancellationToken cancellationToken,
        Action<OhlcQuarantineEntry>? onBlocked = null)
    {
        if (!AttestedFileNames.IsPlain(symbol))
        {
            _logger.LogError("Invalid symbol '{Symbol}' for timeframe generation", symbol);
            return false;
        }

        var dailyFolder = ResolveBasePath(TimeFrame.D1);
        var dailyPath = Path.Combine(dailyFolder, $"{symbol}.parquet");
        if (!File.Exists(dailyPath))
        {
            _logger.LogError("Daily data not found for {Symbol}", symbol);
            return false;
        }

        if (_quarantineStore is not null)
        {
            try
            {
                OhlcQuarantineStatus status = await _quarantineStore.EvaluateSymbolAsync(symbol, cancellationToken).ConfigureAwait(false);
                if (status.IsQuarantined)
                {
                    if (status.Entry is { } entry) onBlocked?.Invoke(entry);
                    _logger.LogError("{Symbol}: QuarantinedInvalidOhlc — weekly and monthly generation aborted without modifying existing files.", symbol);
                    return false;
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (QuarantineManifestCorruptException ex)
            {
                _logger.LogError(ex, "{Symbol}: Quarantine manifest is corrupt; failing closed without modifying weekly/monthly files.", symbol);
                return false;
            }
        }

        // Formal override of F1-A (priority-c U1=A): ALL symbols (ordinary/index, =X, and =F) read all 6 columns without
        // SQL filtering or silent O/H/L/V clamping and fail closed before modifying W1/MN1 destinations. Only canonical =F
        // continuous futures exempt finite NonPositivePrice.
        bool strictFutures = TickerSymbol.IsContinuousFuturesFormat(symbol.AsSpan(), TickerSymbolLimits.FileSafetyMaxLength);
        var dailyBars = new List<CandleData>();
        try
        {
            using (await _dbManager.AcquireLockAsync("TimeFrameParquetGenerator_ReadDaily", cancellationToken).ConfigureAwait(false))
            {
                if (_dbManager.GetConnection() is not DbConnection dbConn)
                {
                    throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
                }

                using var cmd = dbConn.CreateCommand();
                cmd.CommandText = $"SELECT date, open, high, low, close, volume FROM read_parquet('{FormatDuckDbPath(dailyPath)}') ORDER BY date ASC";
                using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    for (int column = 0; column < reader.FieldCount; column++)
                        if (reader.IsDBNull(column))
                            throw new InvalidDataException($"Required column '{reader.GetName(column)}' is null.");

                    object rawVolume = reader.GetValue(5);
                    // Check the original numeric type: Convert.ToInt64 would round small negatives to zero.
                    bool negativeVolume = rawVolume switch
                    {
                        float value => value < 0f,
                        double value => value < 0d,
                        decimal value => value < 0m,
                        long value => value < 0L,
                        int value => value < 0,
                        short value => value < 0,
                        sbyte value => value < 0,
                        _ => false
                    };
                    if (negativeVolume) throw new InvalidDataException("Required column 'volume' is negative.");

                    var bar = new CandleData(
                        DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc),
                        DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(1), "open"),
                        DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(2), "high"),
                        DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(3), "low"),
                        DuckDbParquetReadHelper.ReadRequiredPriceDecimal(reader.GetValue(4), "close"),
                        DuckDbParquetReadHelper.ReadRequiredVolumeInt64(rawVolume));
                    if (!bar.IsValid()) throw new InvalidDataException("Daily row violates the OHLCV structure.");
                    if (!strictFutures && !CandleInvariant.IsValidBar(bar))
                        throw new InvalidDataException($"Daily row for '{symbol}' violates positive price invariant.");
                    dailyBars.Add(bar);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read daily Parquet for {Symbol}", symbol);
            if (_quarantineStore is not null)
            {
                try { await _quarantineStore.ReconcileSymbolAsync(symbol, cancellationToken).ConfigureAwait(false); }
                catch (Exception qEx) when (qEx is not OperationCanceledException) { _logger.LogWarning(qEx, "Failed to record quarantine state for {Symbol}", symbol); }
            }
            return false;
        }

        if (dailyBars.Count == 0)
        {
            _logger.LogError("{Symbol}: the daily file holds no usable bars; the weekly and monthly files were not changed", symbol);
            return false;
        }

        return await GenerateForSymbolAsync(symbol, dailyBars, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<bool> GenerateForSymbolAsync(string symbol, IReadOnlyList<CandleData> dailyBars, CancellationToken cancellationToken = default)
    {
        if (!AttestedFileNames.IsPlain(symbol))
        {
            _logger.LogError("Invalid symbol '{Symbol}' for timeframe generation", symbol);
            return false;
        }

        if (dailyBars.Count == 0)
        {
            _logger.LogError("{Symbol}: daily bars collection is empty; the weekly and monthly files were not changed", symbol);
            return false;
        }

        var diagnostics = CandleInvariant.DiagnoseSeries(symbol, dailyBars);
        if (diagnostics.HasIssues)
        {
            _logger.LogError(
                "{Symbol}: daily bars contain {InvalidCount} invalid bar(s) and {NonMonotonicCount} non-monotonic timestamp(s) (first at {FirstDate:yyyy-MM-dd}: {Detail}); weekly and monthly files were not changed.",
                symbol,
                diagnostics.InvalidBarCount,
                diagnostics.NonMonotonicBarCount,
                diagnostics.FirstInvalidTimestamp,
                diagnostics.FirstViolationDetail ?? string.Empty);
            return false;
        }

        var weeklyFolder = ResolveBasePath(TimeFrame.W1);
        var monthlyFolder = ResolveBasePath(TimeFrame.MN1);
        Directory.CreateDirectory(weeklyFolder);
        Directory.CreateDirectory(monthlyFolder);

        var weeklyPath = Path.Combine(weeklyFolder, $"{symbol}.parquet");
        var monthlyPath = Path.Combine(monthlyFolder, $"{symbol}.parquet");
        var uniqueSuffix = Guid.NewGuid().ToString("N");
        var weeklyTmp = Path.Combine(weeklyFolder, $"{symbol}.{uniqueSuffix}.tmp");
        var monthlyTmp = Path.Combine(monthlyFolder, $"{symbol}.{uniqueSuffix}.tmp");

        var weeklyBars = TimeFrameAggregator.AggregateToPeriodStart(dailyBars, TimeFrame.W1);
        var monthlyBars = TimeFrameAggregator.AggregateToPeriodStart(dailyBars, TimeFrame.MN1);

        try
        {
            using (await _dbManager.AcquireLockAsync("TimeFrameParquetGenerator_Write", cancellationToken).ConfigureAwait(false))
            {
                if (_dbManager.GetConnection() is not DbConnection dbConn)
                {
                    throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
                }

                if (BeforeMonthlyReplaceForTest is not null)
                {
                    await BeforeMonthlyReplaceForTest().ConfigureAwait(false);
                }

                await WriteTimeFrameParquetAsync(dbConn, weeklyBars, TimeFrame.W1, weeklyTmp, cancellationToken).ConfigureAwait(false);
                await WriteTimeFrameParquetAsync(dbConn, monthlyBars, TimeFrame.MN1, monthlyTmp, cancellationToken).ConfigureAwait(false);

                var verifiedWeekly = await VerifyWrittenBarsAsync(dbConn, weeklyTmp, weeklyBars, TimeFrame.W1, cancellationToken).ConfigureAwait(false);
                if (!verifiedWeekly)
                {
                    _logger.LogError("{Symbol}: Weekly Parquet read-back verification failed; files not changed.", symbol);
                    return false;
                }

                var verifiedMonthly = await VerifyWrittenBarsAsync(dbConn, monthlyTmp, monthlyBars, TimeFrame.MN1, cancellationToken).ConfigureAwait(false);
                if (!verifiedMonthly)
                {
                    _logger.LogError("{Symbol}: Monthly Parquet read-back verification failed; files not changed.", symbol);
                    return false;
                }
            }

            ReplaceBothAtomically(weeklyTmp, weeklyPath, monthlyTmp, monthlyPath, BeforeMonthlyReplaceForTest);

            _logger.LogInformation("{Symbol}: Generated Weekly ({WeeklyCount}) and Monthly ({MonthlyCount}) Parquet files (verified against daily bars).",
                symbol, weeklyBars.Count, monthlyBars.Count);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate timeframes for {Symbol}", symbol);
            return false;
        }
        finally
        {
            try { if (File.Exists(weeklyTmp)) File.Delete(weeklyTmp); } catch { }
            try { if (File.Exists(monthlyTmp)) File.Delete(monthlyTmp); } catch { }
        }
    }

    // internal (was private): the user time-series import writes its daily file with this same writer; no behaviour changed.
    internal static async Task WriteTimeFrameParquetAsync(
        DbConnection connection,
        IReadOnlyList<CandleData> bars,
        TimeFrame timeFrame,
        string tempFilePath,
        CancellationToken ct)
    {
        var tableName = $"temp_gen_{Guid.NewGuid():N}";
        using var createCmd = connection.CreateCommand();
        createCmd.CommandText = $"CREATE TEMPORARY TABLE {tableName} (date DATE, open FLOAT, high FLOAT, low FLOAT, close FLOAT, volume BIGINT);";
        await createCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        try
        {
            const int batchSize = 500;
            for (int i = 0; i < bars.Count; i += batchSize)
            {
                int count = Math.Min(batchSize, bars.Count - i);
                var sb = new StringBuilder();
                sb.Append($"INSERT INTO {tableName} (date, open, high, low, close, volume) VALUES ");
                for (int j = 0; j < count; j++)
                {
                    if (j > 0) sb.Append(',');
                    var bar = bars[i + j];
                    var barDate = TimeFrameAggregator.PeriodStart(bar.Timestamp, timeFrame);
                    sb.Append(string.Create(CultureInfo.InvariantCulture,
                        $"('{barDate:yyyy-MM-dd}',{(float)bar.Open:R},{(float)bar.High:R},{(float)bar.Low:R},{(float)bar.Close:R},{bar.Volume})"));
                }
                sb.Append(';');
                using var insertCmd = connection.CreateCommand();
                insertCmd.CommandText = sb.ToString();
                await insertCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            using var copyCmd = connection.CreateCommand();
            copyCmd.CommandText = $"COPY (SELECT date, open, high, low, close, volume FROM {tableName} ORDER BY date ASC) TO '{FormatDuckDbPath(tempFilePath)}' (FORMAT PARQUET, COMPRESSION ZSTD);";
            await copyCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            using var dropCmd = connection.CreateCommand();
            dropCmd.CommandText = $"DROP TABLE IF EXISTS {tableName};";
            await dropCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    // internal (was private): shared with the user time-series import; no behaviour changed.
    internal static async Task<bool> VerifyWrittenBarsAsync(
        DbConnection connection,
        string parquetPath,
        IReadOnlyList<CandleData> expectedBars,
        TimeFrame timeFrame,
        CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT date, open, high, low, close, volume FROM read_parquet('{FormatDuckDbPath(parquetPath)}') ORDER BY date ASC;";
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

        int index = 0;
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (index >= expectedBars.Count) return false;
            var expected = expectedBars[index];
            var expectedDate = TimeFrameAggregator.PeriodStart(expected.Timestamp, timeFrame).Date;

            var dt = reader.GetDateTime(0).Date;
            if (dt != expectedDate) return false;

            float open = Convert.ToSingle(reader.GetValue(1));
            float high = Convert.ToSingle(reader.GetValue(2));
            float low = Convert.ToSingle(reader.GetValue(3));
            float close = Convert.ToSingle(reader.GetValue(4));
            long volume = Convert.ToInt64(reader.GetValue(5));

            if (!IsApproximatelyEqual(open, (float)expected.Open) ||
                !IsApproximatelyEqual(high, (float)expected.High) ||
                !IsApproximatelyEqual(low, (float)expected.Low) ||
                !IsApproximatelyEqual(close, (float)expected.Close) ||
                volume != expected.Volume)
            {
                return false;
            }

            index++;
        }

        return index == expectedBars.Count;
    }

    private static bool IsApproximatelyEqual(float actual, float expected)
    {
        float diff = Math.Abs(actual - expected);
        float tol = Math.Max(1e-5f, Math.Abs(expected) * 1e-6f);
        return diff <= tol;
    }

    private static void ReplaceBothAtomically(string weeklyTmp, string weeklyPath, string monthlyTmp, string monthlyPath, Func<Task>? beforeMonthlyReplace = null)
    {
        bool weeklyExisted = File.Exists(weeklyPath);
        string? weeklyBak = null;
        try
        {
            if (weeklyExisted)
            {
                weeklyBak = weeklyPath + ".bak." + Guid.NewGuid().ToString("N");
                File.Copy(weeklyPath, weeklyBak, overwrite: true);
            }

            AtomicReplaceWithRetry(weeklyTmp, weeklyPath);

            try
            {
                beforeMonthlyReplace?.Invoke().GetAwaiter().GetResult();
                AtomicReplaceWithRetry(monthlyTmp, monthlyPath);
            }
            catch
            {
                if (weeklyExisted && weeklyBak != null && File.Exists(weeklyBak))
                {
                    try
                    {
                        AtomicReplaceWithRetry(weeklyBak, weeklyPath);
                        weeklyBak = null;
                    }
                    catch
                    {
                        // Best effort rollback
                    }
                }
                else if (!weeklyExisted && File.Exists(weeklyPath))
                {
                    try
                    {
                        File.Delete(weeklyPath);
                    }
                    catch
                    {
                        // Best effort rollback
                    }
                }
                throw;
            }
        }
        finally
        {
            if (weeklyBak != null && File.Exists(weeklyBak))
            {
                try { File.Delete(weeklyBak); } catch { }
            }
        }
    }

    // internal (was private): shared with the user time-series import; no behaviour changed.
    internal static void AtomicReplaceWithRetry(string tempPath, string targetPath, int maxRetries = 3)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(targetPath))
                {
                    File.Replace(tempPath, targetPath, null);
                }
                else
                {
                    File.Move(tempPath, targetPath);
                }
                return;
            }
            catch (IOException) when (attempt < maxRetries)
            {
                Thread.Sleep(50 * (attempt + 1));
            }
        }
    }

    private string ResolveBasePath(TimeFrame timeFrame)
    {
        var (configuredPath, relativeFallback) = timeFrame switch
        {
            TimeFrame.D1 => (_settings.DailyDataPath, MarketDataSettings.DefaultDailyDataPath),
            TimeFrame.W1 => (_settings.WeeklyDataPath, MarketDataSettings.DefaultWeeklyDataPath),
            TimeFrame.MN1 => (_settings.MonthlyDataPath, MarketDataSettings.DefaultMonthlyDataPath),
            _ => throw new NotSupportedException($"TimeFrame {timeFrame} is not currently supported for direct Parquet loading.")
        };
        return Common.PathDiscovery.ResolveDataPath(configuredPath, relativeFallback, "*.parquet");
    }

    private static string FormatDuckDbPath(string path) => ParquetMarketDataProvider.FormatDuckDbPath(path);
}
