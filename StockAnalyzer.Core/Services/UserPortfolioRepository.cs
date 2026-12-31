using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Factories;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services;

internal sealed class PortfolioLockTimeoutException : IOException
{
    public PortfolioLockTimeoutException(string message) : base(message) { }
}

public sealed class UserPortfolioRepository : IUserPortfolioRepository, IPortfolioLedgerStore, IDisposable
{
    internal const string SaveOperation = "PortfolioSave";
    internal const string UpdateOperation = "PortfolioUpdate";

    private readonly string _portfolioDir;
    private readonly string _dataRootDir;
    private readonly string _positionsPath;
    private readonly string _transactionsPath;
    private readonly string _cashPath;
    private readonly string _cashBalancesPath;
    private readonly DuckDBConnectionManager _dbManager;
    private readonly bool _ownsDbManager;
    private readonly ILogger<UserPortfolioRepository> _logger;
    private readonly IDataStorageState? _dataStorageState;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private Exception? _lastLoadFailure;   // set by a load that found the files but could not read them; guarded by _ioLock
    private bool _disposed;

    internal string PortfolioDirectory => _portfolioDir;
    internal string LockFilePath => Path.Combine(_dataRootDir, PortfolioStorageLimits.LockFileName);
    internal string ProtocolMarkerPath => Path.Combine(_dataRootDir, PortfolioStorageLimits.ProtocolMarkerFileName);
    internal TimeSpan LockTimeout { get; init; } = PortfolioStorageLimits.ApplicationLockTimeout;

    public UserPortfolioRepository(
        string? customPath = null,
        ILogger<UserPortfolioRepository>? logger = null,
        IDataStorageState? dataStorageState = null)
        : this(new DuckDBConnectionManager(), customPath, logger, dataStorageState)
    {
        _ownsDbManager = true;
    }

    public UserPortfolioRepository(
        DuckDBConnectionManager dbManager,
        string? customPath = null,
        ILogger<UserPortfolioRepository>? logger = null,
        IDataStorageState? dataStorageState = null)
    {
        _logger = logger ?? NullLogger<UserPortfolioRepository>.Instance;
        _dbManager = dbManager;
        _ownsDbManager = false;
        _dataStorageState = dataStorageState;

        string portfolioDir;
        if (!string.IsNullOrEmpty(customPath))
        {
            string basePath;
            if (Directory.Exists(customPath))
            {
                basePath = customPath;
            }
            else
            {
                basePath = Path.GetDirectoryName(customPath) ?? AppDomain.CurrentDomain.BaseDirectory;
            }
            portfolioDir = Path.Combine(basePath, Common.PathDiscovery.PortfoliosFolderName);
            if (!Directory.Exists(portfolioDir))
            {
                Directory.CreateDirectory(portfolioDir);
            }
        }
        else
        {
            portfolioDir = Common.PathDiscovery.EnsureDirectory(PortfoliosLocation.DefaultDirectory());
        }

        _portfolioDir = portfolioDir;
        _dataRootDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(portfolioDir))
            ?? throw new InvalidOperationException("Portfolio directory must have a parent data root.");
        _positionsPath = Path.Combine(portfolioDir, PositionsFileName);
        _transactionsPath = Path.Combine(portfolioDir, TransactionsFileName);
        _cashPath = Path.Combine(portfolioDir, CashFileName);
        _cashBalancesPath = Path.Combine(portfolioDir, CashBalancesFileName);
    }

    public async ValueTask<Portfolio> LoadPortfolioAsync(CancellationToken ct = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UserPortfolioRepository));

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            IDisposable? fileLock = null;
            bool storageWritable = DataStorageGuard.IsWritable(_dataStorageState);
            try
            {
                var acquired = await TryAcquireFileLockAsync(LockTimeout, allowReadOnlyBypass: true, ct).ConfigureAwait(false);
                fileLock = acquired.Lease;
                storageWritable = storageWritable && acquired.StorageWritable;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Lock timeout or acquisition failure: do NOT run swap recovery (another process may own the store) and block Save (F8).
                _logger.LogWarning(ex, "Failed to acquire the portfolio ledger lock during load.");
                _lastLoadFailure = ex;
                return PortfolioFactory.Empty;
            }

            using (fileLock)
            {
                // A save that died in the middle of the file swap is undone first, so the four files are read as one consistent state.
                if (storageWritable)
                {
                    try
                    {
                        RecoverIncompleteSwap();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to restore the portfolio files after an unfinished save.");
                    }

                    await EnsureProtocolMarkerBestEffortAsync().ConfigureAwait(false);
                }

                _lastLoadFailure = null;
                var coreFiles = new[] { _positionsPath, _transactionsPath, _cashPath };
                if (coreFiles.Any(File.Exists) && !coreFiles.All(File.Exists))
                {
                    // Some of the three core files are there and some are not: the store is damaged, which is not the same as nothing stored.
                    var missing = string.Join(", ", coreFiles.Where(path => !File.Exists(path)).Select(path => Path.GetFileName(path)));
                    _lastLoadFailure = new FileNotFoundException($"The stored portfolio is incomplete; missing: {missing}.");
                    _logger.LogWarning(_lastLoadFailure, "The stored portfolio is incomplete.");
                }
                else if (coreFiles.All(File.Exists))
                {
                    try
                    {
                        var portfolio = await LoadPortfolioFromParquetAsync(ct).ConfigureAwait(false);
                        if (portfolio != null)
                        {
                            return portfolio;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to load portfolio from Parquet.");
                        // The files exist but could not be read: the empty result below is "unreadable", not "nothing stored", so a save must not build on it.
                        // This includes a cancelled read: its empty result is just as unusable as a base for a save, and the next load lifts the block.
                        _lastLoadFailure = ex;
                    }
                }

                return PortfolioFactory.Empty;
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async ValueTask SavePortfolioAsync(Portfolio portfolio, CancellationToken ct = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UserPortfolioRepository));
        if (portfolio == null) throw new ArgumentNullException(nameof(portfolio));

        ct.ThrowIfCancellationRequested();
        DataStorageGuard.ThrowIfReadOnly(_dataStorageState, SaveOperation);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_lastLoadFailure != null)
            {
                throw new IOException(
                    $"The stored portfolio in '{Path.GetDirectoryName(_positionsPath)}' could not be read; the save was skipped so that the stored files are kept. Load the portfolio again after fixing the cause.",
                    _lastLoadFailure);
            }

            using var fileLock = await AcquireFileLockOrThrowAsync(LockTimeout, ct).ConfigureAwait(false);
            await EnsureProtocolMarkerAsync().ConfigureAwait(false);
            await SavePortfolioInternalAsync(portfolio, ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<LedgerUpdateResult> UpdateHistoryAsync(
        Func<IReadOnlyList<Transaction>, IReadOnlyList<Transaction>?> change,
        decimal initialCash,
        CancellationToken ct = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UserPortfolioRepository));
        ArgumentNullException.ThrowIfNull(change);

        ct.ThrowIfCancellationRequested();
        DataStorageGuard.ThrowIfReadOnly(_dataStorageState, UpdateOperation);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var fileLock = await AcquireFileLockOrThrowAsync(LockTimeout, ct).ConfigureAwait(false);
            await EnsureProtocolMarkerAsync().ConfigureAwait(false);

            RecoverIncompleteSwap();
            Portfolio currentPortfolio = await ReadStoredPortfolioForMutationAsync(ct).ConfigureAwait(false);

            IReadOnlyList<Transaction>? nextHistory = change(currentPortfolio.History);
            if (nextHistory is null)
            {
                return new LedgerUpdateResult(false, currentPortfolio);
            }

            Portfolio rebuilt = new PortfolioManager().RebuildPortfolio(initialCash, nextHistory, PortfolioAccountingDefaults.CostBasis);
            await WriteAndSwapPortfolioAsync(rebuilt, ct).ConfigureAwait(false);
            _lastLoadFailure = null;
            return new LedgerUpdateResult(true, rebuilt);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task<Portfolio> ReadStoredPortfolioForMutationAsync(CancellationToken ct)
    {
        try
        {
            return await ReadPortfolioForMutationAsync(_dbManager, _portfolioDir, ct).ConfigureAwait(false) ?? PortfolioFactory.Empty;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _lastLoadFailure = (ex as DataUnavailableException)?.InnerException ?? ex;
            throw;
        }
    }

    internal static async Task<Portfolio?> ReadPortfolioForMutationAsync(
        DuckDBConnectionManager dbManager,
        string portfolioDirectory,
        CancellationToken ct)
    {
        string positionsPath = Path.Combine(portfolioDirectory, PositionsFileName);
        string transactionsPath = Path.Combine(portfolioDirectory, TransactionsFileName);
        string cashPath = Path.Combine(portfolioDirectory, CashFileName);
        string cashBalancesPath = Path.Combine(portfolioDirectory, CashBalancesFileName);

        var coreFiles = new[] { positionsPath, transactionsPath, cashPath };
        if (!coreFiles.Any(File.Exists))
        {
            return null;
        }

        if (!coreFiles.All(File.Exists))
        {
            var missing = string.Join(", ", coreFiles.Where(path => !File.Exists(path)).Select(path => Path.GetFileName(path)));
            var incomplete = new FileNotFoundException($"The stored portfolio is incomplete; missing: {missing}.");
            throw new DataUnavailableException("The stored portfolio is incomplete.", incomplete);
        }

        try
        {
            return await LoadFromParquetFilesAsync(dbManager, positionsPath, transactionsPath, cashPath, cashBalancesPath, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new DataUnavailableException("The stored portfolio cannot be read.", ex);
        }
    }

    internal static string GetDataRootDirectory(string portfolioDirectory)
        => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(portfolioDirectory))
            ?? throw new InvalidOperationException("Portfolio directory must have a parent data root.");

    private async Task<IDisposable> AcquireFileLockOrThrowAsync(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var acquired = await TryAcquireStoreLockAsync(_dataRootDir, timeout, allowReadOnlyBypass: false, createDataRootIfMissing: true, _dataStorageState, ct).ConfigureAwait(false);
            return acquired.Lease ?? throw new IOException("Could not acquire the portfolio ledger lock.");
        }
        catch (PortfolioLockTimeoutException ex)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    private Task<(IDisposable? Lease, bool StorageWritable)> TryAcquireFileLockAsync(
        TimeSpan timeout,
        bool allowReadOnlyBypass,
        CancellationToken ct)
        => TryAcquireStoreLockAsync(_dataRootDir, timeout, allowReadOnlyBypass, createDataRootIfMissing: true, _dataStorageState, ct);

    internal static async Task<(IDisposable? Lease, bool StorageWritable)> TryAcquireStoreLockAsync(
        string dataRootDir,
        TimeSpan timeout,
        bool allowReadOnlyBypass,
        bool createDataRootIfMissing,
        IDataStorageState? dataStorageState,
        CancellationToken ct)
    {
        if (allowReadOnlyBypass && !DataStorageGuard.IsWritable(dataStorageState))
        {
            return (null, false);
        }

        if (createDataRootIfMissing)
        {
            try
            {
                Directory.CreateDirectory(dataRootDir);
            }
            catch (Exception ex) when (allowReadOnlyBypass && ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
            {
                return (null, false);
            }
        }
        else if (!Directory.Exists(dataRootDir))
        {
            return (null, false);
        }

        string lockFilePath = Path.Combine(dataRootDir, PortfolioStorageLimits.LockFileName);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Intentionally creates/opens portfolio.lock via FileShare.None (side effect persists as zero-byte marker);
                // live OS handle exclusion is never broken or stolen by wall-clock age or PID checks.
                if (SchedulerFileLease.TryAcquire(lockFilePath) is { } lease)
                {
                    return (lease, true);
                }
            }
            catch (Exception ex) when (allowReadOnlyBypass && ex is UnauthorizedAccessException or DirectoryNotFoundException)
            {
                return (null, false);
            }

            if (elapsed.Elapsed >= timeout)
            {
                throw new PortfolioLockTimeoutException($"Timed out after {timeout.TotalMilliseconds:0} ms waiting for the portfolio ledger lock.");
            }

            await Task.Delay(PortfolioStorageLimits.LockRetryInterval, ct).ConfigureAwait(false);
        }
    }

    private async Task EnsureProtocolMarkerBestEffortAsync()
    {
        try
        {
            await EnsureProtocolMarkerAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _logger.LogDebug(ex, "Could not write the portfolio protocol marker.");
        }
    }

    private async Task EnsureProtocolMarkerAsync()
    {
        if (File.Exists(ProtocolMarkerPath))
        {
            return;
        }

        await AtomicJsonFile.SaveAsync(
            ProtocolMarkerPath,
            new PortfolioProtocolMarker(PortfolioStorageLimits.ProtocolVersion),
            preserveBackup: true).ConfigureAwait(false);
    }

    internal const string SwapMarkerFileName = "portfolio.swap";

    /// <summary>The names of the stored portfolio files: the one definition shared with the read-only MCP source.</summary>
    internal const string PositionsFileName = "positions.parquet";
    internal const string TransactionsFileName = "transactions.parquet";
    internal const string CashFileName = "cash.parquet";
    internal const string CashBalancesFileName = "cash_balances.parquet";
    public const string ExternalChangesFileName = "external_changes.json";
    public const string ExternalChangesArchiveFileName = "external_changes.archive.jsonl";
    private const string BackupSuffix = ".bak";

    /// <summary>Core Parquet and external change journal filenames backed up and recovered together (archive is excluded from 20-gen backups).</summary>
    internal static readonly string[] BackupAndRecoveryFileNames =
    {
        PositionsFileName,
        TransactionsFileName,
        CashFileName,
        CashBalancesFileName,
        ExternalChangesFileName,
    };

    /// <summary>Every file in the portfolio directory whose presence indicates an existing ledger.</summary>
    internal static readonly string[] AllLedgerFileNames =
    {
        PositionsFileName,
        TransactionsFileName,
        CashFileName,
        CashBalancesFileName,
        ExternalChangesFileName,
        ExternalChangesArchiveFileName,
        SwapMarkerFileName,
    };

    // Every stored amount, quantity, price and rate is DECIMAL(precision, scale); the SQL type text is built from these two numbers only.
    private const int DecimalPrecision = 28;
    private const int DecimalScale = 10;
    private static readonly string DecimalSqlType = string.Create(CultureInfo.InvariantCulture, $"DECIMAL({DecimalPrecision},{DecimalScale})");

    /// <summary>The first magnitude that no longer fits the integer part (precision minus scale digits) of the stored type.</summary>
    private static readonly decimal DecimalIntegerPartLimit = IntegerPartLimit();

    private static decimal IntegerPartLimit()
    {
        decimal limit = 1m;
        for (int i = 0; i < DecimalPrecision - DecimalScale; i++) limit *= 10m;
        return limit;
    }

    /// <summary>
    /// The one rule for a value on its way into the stored columns: rounded to <see cref="DecimalScale"/> decimals, halves away from zero (the way DuckDB casts a
    /// decimal parameter, measured), because the appender would truncate and accept an out-of-range value silently. A value whose integer part exceeds the type
    /// throws <see cref="OverflowException"/> so the save fails before any file changes. The calculation side is untouched; only the stored copy is rounded.
    /// </summary>
    internal static decimal ToStoredDecimal(decimal value)
    {
        decimal rounded = Math.Round(value, DecimalScale, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded) >= DecimalIntegerPartLimit)
        {
            throw new OverflowException(string.Create(CultureInfo.InvariantCulture,
                $"A portfolio value does not fit the stored type {DecimalSqlType}: the integer part is limited to {DecimalPrecision - DecimalScale} digits."));
        }

        return rounded;
    }

    /// <summary>
    /// The one rule for a value read from the stored columns. A <c>DECIMAL</c> column already has at most <see cref="DecimalScale"/> decimals; a legacy
    /// <c>DOUBLE</c> column is converted to 15 significant digits by <see cref="Convert.ToDecimal(object, IFormatProvider)"/> and then rounded to the same scale, so a
    /// legacy file reads exactly as it will after its first save in the new format.
    /// </summary>
    internal static decimal ReadStoredDecimal(object value) =>
        Math.Round(Convert.ToDecimal(value, CultureInfo.InvariantCulture), DecimalScale, MidpointRounding.AwayFromZero);

    private static void SwapInTemporaryFiles(
        string portfolioDirectory,
        IReadOnlyList<(string Temp, string Target)> pairs,
        ILogger logger)
    {
        string swapMarkerPath = Path.Combine(portfolioDirectory, SwapMarkerFileName);
        // A plain write is enough for the marker: it is written before the first replacement, so a marker cut off by a crash belongs to a swap that has
        // changed nothing yet, and recovery ignores cut or unknown lines (Load_MarkerCutOffAtAnyLength_KeepsThePreviousStateAndRemovesTheMarker).
        File.WriteAllLines(swapMarkerPath, pairs.Select(p => (File.Exists(p.Target) ? "1|" : "0|") + Path.GetFileName(p.Target)));
        try
        {
            foreach (var (temp, target) in pairs)
            {
                if (File.Exists(target))
                {
                    File.Replace(temp, target, target + BackupSuffix);
                }
                else
                {
                    File.Move(temp, target);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Swapping the portfolio files failed; restoring the previous state.");
            try
            {
                RecoverIncompleteSwapInDirectory(portfolioDirectory, logger);
            }
            catch (Exception recoveryException)
            {
                // The marker is still there, so the next load or save repeats the recovery.
                logger.LogError(recoveryException, "Restoring the previous portfolio state failed; it will be retried on the next load or save.");
            }

            throw;
        }

        File.Delete(swapMarkerPath);
        foreach (var (_, target) in pairs)
        {
            try { File.Delete(target + BackupSuffix); }
            catch (Exception ex) { logger.LogWarning(ex, "Could not delete the portfolio backup {BackupFile}.", Path.GetFileName(target) + BackupSuffix); }
        }
    }

    private void RecoverIncompleteSwap()
        => RecoverIncompleteSwapInDirectory(_portfolioDir, _logger);

    /// <summary>
    /// Undoes a swap that did not finish: with a marker present every listed target that existed before gets its <c>.bak</c> back, every target that did not
    /// exist before is deleted, then the marker goes. Backups left without a marker belong to a swap that did finish and are deleted. Only the known
    /// target file names are ever touched; a marker line naming anything else is ignored.
    /// </summary>
    internal static void RecoverIncompleteSwapInDirectory(string directory, ILogger logger)
    {
        if (!Directory.Exists(directory)) return;   // nothing was ever saved here

        string swapMarkerPath = Path.Combine(directory, SwapMarkerFileName);
        var targets = BackupAndRecoveryFileNames
            .Select(name => Path.Combine(directory, name))
            .ToDictionary(path => Path.GetFileName(path), path => path, StringComparer.OrdinalIgnoreCase);

        if (File.Exists(swapMarkerPath))
        {
            foreach (string line in File.ReadAllLines(swapMarkerPath))
            {
                int separator = line.IndexOf('|');
                if (separator != 1 || !targets.TryGetValue(line[(separator + 1)..], out string? target)) continue;

                if (line[0] == '1')
                {
                    string backup = target + BackupSuffix;
                    if (File.Exists(backup)) File.Move(backup, target, overwrite: true);
                }
                else if (line[0] == '0' && File.Exists(target))
                {
                    File.Delete(target);
                }
            }

            File.Delete(swapMarkerPath);
            logger.LogInformation("Restored the previous portfolio files after an unfinished save ({Directory}).", Path.GetFileName(directory));
        }

        foreach (string target in targets.Values)
        {
            try { File.Delete(target + BackupSuffix); }
            catch (Exception ex) { logger.LogWarning(ex, "Could not delete the portfolio backup {BackupFile}.", Path.GetFileName(target) + BackupSuffix); }
        }
    }

    /// <summary>
    /// Writes every transaction into <c>temp_transactions</c> with the DuckDB appender (column order and value mapping are those of the table definition).
    /// One statement per row cost about 0.7 ms each (5,000 transactions: 3.5 s); the appender writes the same rows in a few milliseconds.
    /// </summary>
    private static void AppendTransactions(DbConnection dbConnection, IReadOnlyList<Transaction> history)
    {
        if (dbConnection is not DuckDBConnection duckConnection)
        {
            throw new InvalidOperationException("Connection must be a DuckDBConnection to append transactions.");
        }

        // Every number is converted before the appender exists: ToStoredDecimal throws for an out-of-range value, and an exception raised while a row is half
        // written crashes the process when the appender is disposed (measured: AccessViolationException in the test host).
        var numbers = history.Select(tx => new StoredTransactionNumbers(
            ToStoredDecimal(tx.Quantity), ToStoredDecimal(tx.PricePerUnit), ToStoredDecimal(tx.CashAmount), ToStoredDecimal(tx.Fee),
            tx.TargetPrice.HasValue ? ToStoredDecimal(tx.TargetPrice.Value) : null,
            tx.StopLoss.HasValue ? ToStoredDecimal(tx.StopLoss.Value) : null,
            ToStoredDecimal(tx.Price.Amount), ToStoredDecimal(tx.Commission.Amount),
            tx.AppliedRate.HasValue ? ToStoredDecimal(tx.AppliedRate.Value.Rate) : null)).ToList();

        using var appender = duckConnection.CreateAppender("temp_transactions");
        for (int i = 0; i < history.Count; i++)
        {
            var tx = history[i];
            var stored = numbers[i];
            var row = appender.CreateRow();
            row.AppendValue(tx.ExecutedAt.UtcDateTime);
            row.AppendValue((int)tx.Type);
            AppendNullable(row, tx.Ticker);
            row.AppendValue(stored.Quantity);
            row.AppendValue(stored.PricePerUnit);
            row.AppendValue(stored.CashAmount);
            row.AppendValue(stored.Fee);
            AppendNullable(row, tx.Notes);
            AppendNullable(row, stored.TargetPrice);
            AppendNullable(row, stored.StopLoss);
            row.AppendValue(tx.Id.ToString());
            AppendNullable(row, tx.RelatedTransactionId?.ToString());
            row.AppendValue(stored.PriceAmount);
            row.AppendValue(tx.Price.Currency.Value);
            row.AppendValue(stored.CommissionAmount);
            row.AppendValue(tx.Commission.Currency.Value);
            AppendNullable(row, stored.AppliedRate);
            AppendNullable(row, tx.AppliedRate?.BaseCurrency.Value);
            AppendNullable(row, tx.AppliedRate?.QuoteCurrency.Value);
            row.EndRow();
        }
    }

    /// <summary>The numeric columns of one transaction after <see cref="ToStoredDecimal"/>, in the order of the table definition.</summary>
    private readonly record struct StoredTransactionNumbers(
        decimal Quantity, decimal PricePerUnit, decimal CashAmount, decimal Fee, decimal? TargetPrice, decimal? StopLoss,
        decimal PriceAmount, decimal CommissionAmount, decimal? AppliedRate);

    private static void AppendNullable(DuckDBAppenderRow row, string? value)
    {
        if (value is null) row.AppendNullValue();
        else row.AppendValue(value);
    }

    private static void AppendNullable(DuckDBAppenderRow row, decimal? value)
    {
        if (value.HasValue) row.AppendValue(value.Value);
        else row.AppendNullValue();
    }

    private async Task SavePortfolioInternalAsync(Portfolio portfolio, CancellationToken ct)
    {
        RecoverIncompleteSwap();
        await WriteAndSwapPortfolioAsync(portfolio, ct).ConfigureAwait(false);
    }

    private Task WriteAndSwapPortfolioAsync(Portfolio portfolio, CancellationToken ct)
        => WriteAndSwapPortfolioInDirectoryAsync(_dbManager, _portfolioDir, portfolio, _logger, extraSwapMember: null, beforeSwapAsync: null, onEnteringSwap: null, ct);

    internal static async Task WriteAndSwapPortfolioInDirectoryAsync(
        DuckDBConnectionManager dbManager,
        string portfolioDirectory,
        Portfolio portfolio,
        ILogger logger,
        (string TempPath, string TargetPath)? extraSwapMember,
        Func<CancellationToken, Task>? beforeSwapAsync,
        Action? onEnteringSwap,
        CancellationToken ct,
        Func<CancellationToken, Task<Action?>>? commitArchiveBeforeSwapAsync = null)
    {
        string positionsPath = Path.Combine(portfolioDirectory, PositionsFileName);
        string transactionsPath = Path.Combine(portfolioDirectory, TransactionsFileName);
        string cashPath = Path.Combine(portfolioDirectory, CashFileName);
        string cashBalancesPath = Path.Combine(portfolioDirectory, CashBalancesFileName);

        logger.LogInformation("Saving portfolio. Positions path: {PositionsPath}, Transactions path: {TransactionsPath}, Cash path: {CashPath}, CashBalances path: {CashBalancesPath}", positionsPath, transactionsPath, cashPath, cashBalancesPath);
        if (!string.IsNullOrEmpty(portfolioDirectory) && !Directory.Exists(portfolioDirectory))
        {
            logger.LogInformation("Creating directory: {Dir}", portfolioDirectory);
            Directory.CreateDirectory(portfolioDirectory);
        }

        var tempPositions = positionsPath + ".tmp";
        var tempTransactions = transactionsPath + ".tmp";
        var tempCash = cashPath + ".tmp";
        var tempCashBalances = cashBalancesPath + ".tmp";

        // Cleanup leftovers
        try { if (File.Exists(tempPositions)) File.Delete(tempPositions); } catch { }
        try { if (File.Exists(tempTransactions)) File.Delete(tempTransactions); } catch { }
        try { if (File.Exists(tempCash)) File.Delete(tempCash); } catch { }
        try { if (File.Exists(tempCashBalances)) File.Delete(tempCashBalances); } catch { }

        try
        {
            using (await dbManager.AcquireLockAsync("SavePortfolio", ct).ConfigureAwait(false))
            {
                var connection = dbManager.GetConnection();
                if (connection is not DbConnection dbConnection)
                {
                    throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
                }

                // A. Save JPY Cash Balance (Legacy)
                using (var command = dbConnection.CreateCommand())
                {
                    command.CommandText = $"CREATE TEMP TABLE temp_cash (CashBalance {DecimalSqlType});";
                    await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                try
                {
                    using (var command = dbConnection.CreateCommand())
                    {
                        command.CommandText = "INSERT INTO temp_cash VALUES ($1);";
                        var p = command.CreateParameter();
                        p.Value = ToStoredDecimal(portfolio.CashBalance);
                        command.Parameters.Add(p);
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    using (var command = dbConnection.CreateCommand())
                    {
                        command.CommandText = $"COPY temp_cash TO '{FormatDuckDbPath(tempCash)}' (FORMAT PARQUET);";
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    using (var command = dbConnection.CreateCommand())
                    {
                        command.CommandText = "DROP TABLE IF EXISTS temp_cash;";
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }

                // A2. Save Multi-Currency Cash Balances
                using (var command = dbConnection.CreateCommand())
                {
                    command.CommandText = $"CREATE TEMP TABLE temp_cash_balances (Currency VARCHAR, Balance {DecimalSqlType});";
                    await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                try
                {
                    foreach (var kvp in portfolio.CashBalances)
                    {
                        using (var command = dbConnection.CreateCommand())
                        {
                            command.CommandText = "INSERT INTO temp_cash_balances VALUES ($1, $2);";
                            var p1 = command.CreateParameter(); p1.Value = kvp.Key.Value; command.Parameters.Add(p1);
                            var p2 = command.CreateParameter(); p2.Value = ToStoredDecimal(kvp.Value); command.Parameters.Add(p2);
                            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        }
                    }

                    using (var command = dbConnection.CreateCommand())
                    {
                        command.CommandText = $"COPY temp_cash_balances TO '{FormatDuckDbPath(tempCashBalances)}' (FORMAT PARQUET);";
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    using (var command = dbConnection.CreateCommand())
                    {
                        command.CommandText = "DROP TABLE IF EXISTS temp_cash_balances;";
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }

                // B. Save Positions
                using (var command = dbConnection.CreateCommand())
                {
                    command.CommandText = $"CREATE TEMP TABLE temp_positions (Ticker VARCHAR, Quantity {DecimalSqlType}, AverageCostPerUnit {DecimalSqlType}, IsShort BOOLEAN, AverageCostAmount {DecimalSqlType}, AverageCostCurrency VARCHAR);";
                    await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                try
                {
                    foreach (var pos in portfolio.Positions.Values)
                    {
                        using (var command = dbConnection.CreateCommand())
                        {
                            command.CommandText = "INSERT INTO temp_positions VALUES ($1, $2, $3, $4, $5, $6);";

                            var p1 = command.CreateParameter(); p1.Value = pos.Ticker; command.Parameters.Add(p1);
                            var p2 = command.CreateParameter(); p2.Value = ToStoredDecimal(pos.Quantity); command.Parameters.Add(p2);
                            var p3 = command.CreateParameter(); p3.Value = ToStoredDecimal(pos.AverageCostPerUnit); command.Parameters.Add(p3);
                            var p4 = command.CreateParameter(); p4.Value = pos.IsShort; command.Parameters.Add(p4);
                            var p5 = command.CreateParameter(); p5.Value = ToStoredDecimal(pos.AverageCost.Amount); command.Parameters.Add(p5);
                            var p6 = command.CreateParameter(); p6.Value = pos.AverageCost.Currency.Value; command.Parameters.Add(p6);

                            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        }
                    }

                    using (var command = dbConnection.CreateCommand())
                    {
                        command.CommandText = $"COPY temp_positions TO '{FormatDuckDbPath(tempPositions)}' (FORMAT PARQUET);";
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    using (var command = dbConnection.CreateCommand())
                    {
                        command.CommandText = "DROP TABLE IF EXISTS temp_positions;";
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }

                // C. Save Transactions
                using (var command = dbConnection.CreateCommand())
                {
                    command.CommandText = $@"CREATE TEMP TABLE temp_transactions (
                        ExecutedAt TIMESTAMP,
                        Type INTEGER,
                        Ticker VARCHAR,
                        Quantity {DecimalSqlType},
                        PricePerUnit {DecimalSqlType},
                        CashAmount {DecimalSqlType},
                        Fee {DecimalSqlType},
                        Notes VARCHAR,
                        TargetPrice {DecimalSqlType},
                        StopLoss {DecimalSqlType},
                        Id VARCHAR,
                        RelatedTransactionId VARCHAR,
                        PriceAmount {DecimalSqlType},
                        PriceCurrency VARCHAR,
                        CommissionAmount {DecimalSqlType},
                        CommissionCurrency VARCHAR,
                        AppliedRateRate {DecimalSqlType},
                        AppliedRateBase VARCHAR,
                        AppliedRateQuote VARCHAR
                    );";
                    await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                try
                {
                    AppendTransactions(dbConnection, portfolio.History);

                    using (var command = dbConnection.CreateCommand())
                    {
                        command.CommandText = $"COPY temp_transactions TO '{FormatDuckDbPath(tempTransactions)}' (FORMAT PARQUET);";
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    using (var command = dbConnection.CreateCommand())
                    {
                        command.CommandText = "DROP TABLE IF EXISTS temp_transactions;";
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }
            }

            if (!File.Exists(tempPositions) ||
                !File.Exists(tempTransactions) ||
                !File.Exists(tempCash) ||
                !File.Exists(tempCashBalances))
            {
                throw new InvalidOperationException("Failed to save one or more Parquet files correctly.");
            }

            if (beforeSwapAsync is not null)
            {
                await beforeSwapAsync(ct).ConfigureAwait(false);
            }

            var pairs = new List<(string Temp, string Target)>(5)
            {
                (tempPositions, positionsPath),
                (tempTransactions, transactionsPath),
                (tempCash, cashPath),
                (tempCashBalances, cashBalancesPath),
            };
            if (extraSwapMember is { } extra)
            {
                pairs.Add(extra);
            }

            Action? rollbackArchive = null;
            if (commitArchiveBeforeSwapAsync is not null)
            {
                rollbackArchive = await commitArchiveBeforeSwapAsync(ct).ConfigureAwait(false);
            }

            try
            {
                onEnteringSwap?.Invoke();
                SwapInTemporaryFiles(portfolioDirectory, pairs, logger);
            }
            catch
            {
                rollbackArchive?.Invoke();
                throw;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Exception thrown in SavePortfolioInternalAsync");
            try { if (File.Exists(tempPositions)) File.Delete(tempPositions); } catch { }
            try { if (File.Exists(tempTransactions)) File.Delete(tempTransactions); } catch { }
            try { if (File.Exists(tempCash)) File.Delete(tempCash); } catch { }
            try { if (File.Exists(tempCashBalances)) File.Delete(tempCashBalances); } catch { }
            if (extraSwapMember is { } extra)
            {
                try { if (File.Exists(extra.TempPath)) File.Delete(extra.TempPath); } catch { }
            }
            throw;
        }
    }

    // Columns that older files do not have; a file that has all of them is read in the current layout, any other file in the legacy layout.
    private static readonly string[] PositionMultiCurrencyColumns = { "AverageCostAmount", "AverageCostCurrency" };
    private static readonly string[] TransactionMultiCurrencyColumns =
        { "PriceAmount", "PriceCurrency", "CommissionAmount", "CommissionCurrency", "AppliedRateRate", "AppliedRateBase", "AppliedRateQuote" };

    private static async Task<HashSet<string>> ReadColumnNamesAsync(DbConnection dbConnection, string parquetPath, CancellationToken ct)
    {
        using var command = dbConnection.CreateCommand();
        command.CommandText = $"DESCRIBE SELECT * FROM read_parquet('{FormatDuckDbPath(parquetPath)}')";
        using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private Task<Portfolio?> LoadPortfolioFromParquetAsync(CancellationToken ct)
        => LoadFromParquetFilesAsync(_dbManager, _positionsPath, _transactionsPath, _cashPath, _cashBalancesPath, ct);

    /// <summary>
    /// The one reader of the stored portfolio files (the application and the read-only MCP source both use it): reads the files as they are, creates and writes nothing.
    /// The returned portfolio holds positions, history and cash only; closed positions and realized profit are rebuilt from the history by <c>PortfolioManager.RebuildPortfolio</c>.
    /// </summary>
    internal static async Task<Portfolio?> LoadFromParquetFilesAsync(
        DuckDBConnectionManager dbManager, string positionsPath, string transactionsPath, string cashPath, string cashBalancesPath, CancellationToken ct)
    {
        decimal cashBalance = 0m;
        var cashBalances = new Dictionary<CurrencyCode, decimal>();
        var positions = new Dictionary<string, Position>();
        var history = new List<Transaction>();

        using (await dbManager.AcquireLockAsync("LoadPortfolio", ct).ConfigureAwait(false))
        {
            var connection = dbManager.GetConnection();
            if (connection is not DbConnection dbConnection)
            {
                throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
            }

            // 1. Read Cash
            if (File.Exists(cashBalancesPath))
            {
                using (var command = dbConnection.CreateCommand())
                {
                    command.CommandText = $"SELECT Currency, Balance FROM read_parquet('{FormatDuckDbPath(cashBalancesPath)}')";
                    using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var cur = new CurrencyCode(reader.GetString(0));
                        var bal = ReadStoredDecimal(reader.GetValue(1));
                        cashBalances[cur] = bal;
                    }
                }
                cashBalance = cashBalances.GetValueOrDefault(CurrencyCode.JPY, 0m);
            }
            else
            {
                using (var command = dbConnection.CreateCommand())
                {
                    command.CommandText = $"SELECT CashBalance FROM read_parquet('{FormatDuckDbPath(cashPath)}')";
                    using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    if (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        cashBalance = ReadStoredDecimal(reader.GetValue(0));
                    }
                }
                cashBalances[CurrencyCode.JPY] = cashBalance;
            }

            // 2. Read Positions. The layout is decided from the column names, so a row that fails to convert fails the read instead of silently
            // switching to the older layout and dropping its newer columns.
            var positionColumns = await ReadColumnNamesAsync(dbConnection, positionsPath, ct).ConfigureAwait(false);
            using (var command = dbConnection.CreateCommand())
            {
                if (positionColumns.IsSupersetOf(PositionMultiCurrencyColumns))
                {
                    command.CommandText = $"SELECT Ticker, Quantity, AverageCostPerUnit, IsShort, AverageCostAmount, AverageCostCurrency FROM read_parquet('{FormatDuckDbPath(positionsPath)}')";
                    using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var ticker = reader.GetString(0);
                        var quantity = ReadStoredDecimal(reader.GetValue(1));
                        var avgCost = ReadStoredDecimal(reader.GetValue(2));
                        var isShort = reader.GetBoolean(3);
                        var costAmt = ReadStoredDecimal(reader.GetValue(4));
                        var costCur = new CurrencyCode(reader.GetString(5));
                        var key = ticker + (isShort ? "_Short" : "");
                        positions[key] = new Position(ticker, quantity, avgCost, isShort, new Money(costAmt, costCur));
                    }
                }
                else
                {
                    // Layout written before the cost currency existed: only the first four columns.
                    command.CommandText = $"SELECT Ticker, Quantity, AverageCostPerUnit, IsShort FROM read_parquet('{FormatDuckDbPath(positionsPath)}')";
                    using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var ticker = reader.GetString(0);
                        var quantity = ReadStoredDecimal(reader.GetValue(1));
                        var avgCost = ReadStoredDecimal(reader.GetValue(2));
                        var isShort = reader.GetBoolean(3);
                        var key = ticker + (isShort ? "_Short" : "");
                        positions[key] = new Position(ticker, quantity, avgCost, isShort);
                    }
                }
            }

            // 3. Read Transactions
            var transactionColumns = await ReadColumnNamesAsync(dbConnection, transactionsPath, ct).ConfigureAwait(false);
            using (var command = dbConnection.CreateCommand())
            {
                if (transactionColumns.IsSupersetOf(TransactionMultiCurrencyColumns))
                {
                    command.CommandText = $@"SELECT 
                        ExecutedAt, Type, Ticker, Quantity, PricePerUnit, CashAmount, Fee, Notes, TargetPrice, StopLoss, Id, RelatedTransactionId,
                        PriceAmount, PriceCurrency, CommissionAmount, CommissionCurrency, AppliedRateRate, AppliedRateBase, AppliedRateQuote
                        FROM read_parquet('{FormatDuckDbPath(transactionsPath)}')";
                    using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var executedAt = new DateTimeOffset(reader.GetDateTime(0), TimeSpan.Zero);
                        var type = ReadTransactionType(reader.GetInt32(1));
                        var ticker = reader.IsDBNull(2) ? null : reader.GetString(2);
                        var quantity = ReadStoredDecimal(reader.GetValue(3));
                        var price = ReadStoredDecimal(reader.GetValue(4));
                        var cash = ReadStoredDecimal(reader.GetValue(5));
                        var fee = ReadStoredDecimal(reader.GetValue(6));
                        var notes = reader.IsDBNull(7) ? null : reader.GetString(7);

                        decimal? targetPrice = reader.IsDBNull(8) ? null : ReadStoredDecimal(reader.GetValue(8));
                        decimal? stopLoss = reader.IsDBNull(9) ? null : ReadStoredDecimal(reader.GetValue(9));

                        var id = Guid.Parse(reader.GetString(10));
                        Guid? relatedId = reader.IsDBNull(11) ? null : Guid.Parse(reader.GetString(11));

                        var prcAmt = ReadStoredDecimal(reader.GetValue(12));
                        var prcCur = new CurrencyCode(reader.GetString(13));
                        var comAmt = ReadStoredDecimal(reader.GetValue(14));
                        var comCur = new CurrencyCode(reader.GetString(15));

                        ExchangeRate? rate = null;
                        if (!reader.IsDBNull(16))
                        {
                            var rateVal = ReadStoredDecimal(reader.GetValue(16));
                            var rateBase = new CurrencyCode(reader.GetString(17));
                            var rateQuote = new CurrencyCode(reader.GetString(18));
                            rate = new ExchangeRate(rateBase, rateQuote, rateVal, executedAt.DateTime);
                        }

                        history.Add(new Transaction(
                            executedAt, type, ticker, quantity, price, cash, fee, notes, targetPrice, stopLoss, id, relatedId,
                            price: new Money(prcAmt, prcCur),
                            commission: new Money(comAmt, comCur),
                            appliedRate: rate
                        ));
                    }
                }
                else
                {
                    // Layout written before the multi-currency columns existed: only the first twelve columns.
                    command.CommandText = $@"SELECT
                        ExecutedAt, Type, Ticker, Quantity, PricePerUnit, CashAmount, Fee, Notes, TargetPrice, StopLoss, Id, RelatedTransactionId
                        FROM read_parquet('{FormatDuckDbPath(transactionsPath)}')";
                    using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var executedAt = new DateTimeOffset(reader.GetDateTime(0), TimeSpan.Zero);
                        var type = ReadTransactionType(reader.GetInt32(1));
                        var ticker = reader.IsDBNull(2) ? null : reader.GetString(2);
                        var quantity = ReadStoredDecimal(reader.GetValue(3));
                        var price = ReadStoredDecimal(reader.GetValue(4));
                        var cash = ReadStoredDecimal(reader.GetValue(5));
                        var fee = ReadStoredDecimal(reader.GetValue(6));
                        var notes = reader.IsDBNull(7) ? null : reader.GetString(7);

                        decimal? targetPrice = reader.IsDBNull(8) ? null : ReadStoredDecimal(reader.GetValue(8));
                        decimal? stopLoss = reader.IsDBNull(9) ? null : ReadStoredDecimal(reader.GetValue(9));

                        var id = Guid.Parse(reader.GetString(10));
                        Guid? relatedId = reader.IsDBNull(11) ? null : Guid.Parse(reader.GetString(11));

                        history.Add(new Transaction(
                            executedAt, type, ticker, quantity, price, cash, fee, notes, targetPrice, stopLoss, id, relatedId
                        ));
                    }
                }
            }
        }

        return new Portfolio(cashBalance, positions, history, cashBalances: cashBalances);
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_ownsDbManager)
        {
            _dbManager.Dispose();
        }
        _ioLock.Dispose();
        _disposed = true;
    }

    /// <summary>
    /// The one place a stored <c>Type</c> number becomes a <see cref="TransactionType"/>. A number that names no member is a damaged row: the read fails
    /// (the failed-read path: empty result, saving blocked) instead of producing a transaction the engine cannot process.
    /// </summary>
    private static TransactionType ReadTransactionType(int stored)
    {
        if (!Enum.IsDefined(typeof(TransactionType), stored))
        {
            throw new InvalidDataException($"Unknown TransactionType value {stored.ToString(CultureInfo.InvariantCulture)} in the stored transactions.");
        }

        return (TransactionType)stored;
    }

    private static string FormatDuckDbPath(string path) =>
        ParquetMarketDataProvider.FormatDuckDbPath(path);
}
