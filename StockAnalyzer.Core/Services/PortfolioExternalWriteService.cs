using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// External write path for portfolio ledger transactions (used by MCP when <c>--enable-portfolio-write</c> is set).
/// Never creates <c>portfolio.protocol.json</c>, acquires the cross-process ledger lock, records every mutation in
/// <c>external_changes.json</c> inside the same atomic swap, and never leaks exception messages or file paths.
/// </summary>
public sealed class PortfolioExternalWriteService : IPortfolioExternalWriteService, IDisposable
{
    private static readonly HashSet<string> AllowedClearFields = new(PortfolioClearFields.All, StringComparer.Ordinal);

    private readonly PortfoliosLocation _location;
    private readonly PortfolioWriteSettings _settings;
    private readonly IReadOnlyMarketDataSource _marketDataSource;
    private readonly DuckDBConnectionManager _dbManager;
    private readonly ILogger<PortfolioExternalWriteService> _logger;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private int _disposed;

    internal Func<DateTimeOffset> UtcNowProvider { get; init; } = static () => DateTimeOffset.UtcNow;
    internal TimeSpan LockTimeout { get; init; } = PortfolioStorageLimits.ExternalLockTimeout;
    internal Func<string, CancellationToken, Task>? BeforeSwapAsync { get; init; }
    internal Action<string, string>? BackupCopyFileOverride { get; init; }
    internal Action? OnEnteringSwap { get; init; }

    public PortfolioExternalWriteService(
        PortfoliosLocation location,
        PortfolioWriteSettings settings,
        IReadOnlyMarketDataSource marketDataSource,
        DuckDBConnectionManager dbManager,
        ILogger<PortfolioExternalWriteService>? logger = null)
    {
        _location = location ?? throw new ArgumentNullException(nameof(location));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        PortfolioJournalLimits.Validate(_settings);
        _marketDataSource = marketDataSource ?? throw new ArgumentNullException(nameof(marketDataSource));
        _dbManager = dbManager ?? throw new ArgumentNullException(nameof(dbManager));
        _logger = logger ?? NullLogger<PortfolioExternalWriteService>.Instance;
    }

    public async Task<PortfolioWriteResult> AddAsync(PortfolioAddRequest request, string? clientName, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(request);

        if (request.Id == Guid.Empty)
        {
            return Invalid("transactionId", "Argument 'transactionId' must be a non-empty UUID.");
        }

        DateTimeOffset nowUtc = UtcNowProvider();
        var validation = PortfolioTransactionRules.NormalizeAndValidate(
            new PortfolioTransactionInput(
                Type: request.Type,
                ExecutedAt: request.ExecutedAt,
                Ticker: request.Ticker,
                Currency: request.Currency,
                Quantity: request.Quantity,
                PricePerUnit: request.PricePerUnit,
                Fee: request.Fee,
                CashAmount: request.CashAmount,
                ExchangeRateToUsd: request.ExchangeRateToUsd,
                Notes: request.Notes,
                TargetPrice: request.TargetPrice,
                StopLoss: request.StopLoss,
                Id: request.Id),
            nowUtc);

        if (!validation.IsValid)
        {
            return Invalid(validation.Field!, validation.ErrorMessage!);
        }

        bool isTrade = !request.Type.IsCashFlow();
        string? canonicalSymbol = null;
        bool isRegistered = false;
        if (isTrade)
        {
            if (!TickerSymbol.TryCanonicalizeNonSynthetic(request.Ticker, out string canonical))
            {
                return Invalid("ticker", "The symbol is not well formed.");
            }

            canonicalSymbol = canonical;
            try
            {
                IReadOnlyList<string> available = await _marketDataSource.GetAvailableTickersAsync(ct).ConfigureAwait(false);
                isRegistered = available.Contains(canonical, StringComparer.OrdinalIgnoreCase);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is DataUnavailableException or IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Ticker lookup failed during external portfolio add: {Error}.", ex.GetType().Name);
                return Failed(PortfolioWriteStatus.Unavailable);
            }
        }

        return await ExecuteLockedWriteAsync((currentHistory, journal) =>
        {
            Transaction candidate = validation.Transaction!;
            if (isTrade)
            {
                var (symbolStatus, resolvedSpelling) = ResolveSymbolForAdd(
                    request.Type, canonicalSymbol!, isRegistered, currentHistory);
                if (symbolStatus is { } failure)
                {
                    return (failure, null, null, null);
                }

                candidate = candidate with { Ticker = resolvedSpelling };
                if (HasCurrencyMismatch(currentHistory, resolvedSpelling, IsShortSide(request.Type), candidate.Price.Currency, excludeId: null))
                {
                    return (Invalid("currency", "All trades for the same ticker and side must use the same currency."), null, null, null);
                }
            }

            Guid id = request.Id ?? candidate.Id;
            candidate = candidate with { Id = id };

            Transaction? existing = currentHistory.FirstOrDefault(t => t.Id == id);
            if (existing is not null)
            {
                bool isRepeat = HasExternalAdd(journal, id) && PortfolioRevision.HasSameValues(existing, candidate);
                return isRepeat
                    ? (new PortfolioWriteResult(PortfolioWriteStatus.AlreadyExists, id, PortfolioRevision.Of(existing)), null, null, null)
                    : (Failed(PortfolioWriteStatus.Conflict, id), null, null, null);
            }

            if (request.Id.HasValue && HasAnyJournalEntry(journal, id))
            {
                return (Failed(PortfolioWriteStatus.Conflict, id), null, null, null);
            }

            var nextHistory = new List<Transaction>(currentHistory.Count + 1);
            nextHistory.AddRange(currentHistory);
            nextHistory.Add(candidate);

            var nextJournal = PortfolioExternalChangeJournal.WithEntry(
                journal, id, PortfolioExternalChangeJournal.AddOperation, clientName, UtcNowProvider(), before: null);
            return (new PortfolioWriteResult(PortfolioWriteStatus.Added, id, PortfolioRevision.Of(candidate)), nextHistory, nextJournal, candidate);
        }, ct).ConfigureAwait(false);
    }

    public async Task<PortfolioWriteResult> UpdateAsync(PortfolioUpdateRequest request, string? clientName, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(request);

        if (request.Id == Guid.Empty)
        {
            return Invalid("transactionId", "Argument 'transactionId' must be a non-empty UUID.");
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedRevision))
        {
            return Invalid("expectedRevision", "Argument 'expectedRevision' must not be empty.");
        }

        if (request.ClearFields is null)
        {
            return Invalid("clearFields", "Argument 'clearFields' must not be null.");
        }

        foreach (string clearField in request.ClearFields)
        {
            if (!AllowedClearFields.Contains(clearField))
            {
                return Invalid("clearFields", $"Field '{clearField}' cannot be cleared.");
            }
        }

        if (request.ClearFields.Contains(PortfolioClearFields.Notes) && request.Notes is not null)
        {
            return Invalid("clearFields", "Cannot both supply and clear 'notes'.");
        }

        if (request.ClearFields.Contains(PortfolioClearFields.TargetPrice) && request.TargetPrice.HasValue)
        {
            return Invalid("clearFields", "Cannot both supply and clear 'targetPrice'.");
        }

        if (request.ClearFields.Contains(PortfolioClearFields.StopLoss) && request.StopLoss.HasValue)
        {
            return Invalid("clearFields", "Cannot both supply and clear 'stopLoss'.");
        }

        bool hasAnyChange =
            request.ExecutedAt.HasValue ||
            request.Currency.HasValue ||
            request.Quantity.HasValue ||
            request.PricePerUnit.HasValue ||
            request.Fee.HasValue ||
            request.CashAmount.HasValue ||
            request.ExchangeRateToUsd.HasValue ||
            request.Notes is not null ||
            request.TargetPrice.HasValue ||
            request.StopLoss.HasValue ||
            request.ClearFields.Count > 0;

        if (!hasAnyChange)
        {
            return Invalid("update", "At least one updatable field or clearFields entry must be provided.");
        }

        DateTimeOffset nowUtc = UtcNowProvider();
        if (request.ExecutedAt.HasValue && PortfolioTransactionRules.TruncateToMicrosecondsUtc(request.ExecutedAt.Value) > nowUtc.ToUniversalTime())
        {
            return Invalid("executedAt", "Argument 'executedAt' cannot be in the future.");
        }

        if (PortfolioTransactionRules.ValidateNotes(request.Notes) is { } notesFailure)
        {
            return Invalid(notesFailure.Field!, notesFailure.ErrorMessage!);
        }

        return await ExecuteLockedWriteAsync((currentHistory, journal) =>
        {
            int idx = -1;
            for (int i = 0; i < currentHistory.Count; i++)
            {
                if (currentHistory[i].Id == request.Id)
                {
                    idx = i;
                    break;
                }
            }

            if (idx < 0)
            {
                return (Failed(PortfolioWriteStatus.NotFound, request.Id), null, null, null);
            }

            Transaction old = currentHistory[idx];
            if (!MayModify(journal, old.Id))
            {
                return (Failed(PortfolioWriteStatus.Forbidden, old.Id), null, null, null);
            }

            bool isCashFlow = old.Type.IsCashFlow();
            if (isCashFlow)
            {
                if (request.Quantity.HasValue) return (Invalid("quantity", "Argument 'quantity' is not allowed for cash-flow transactions."), null, null, null);
                if (request.PricePerUnit.HasValue) return (Invalid("pricePerUnit", "Argument 'pricePerUnit' is not allowed for cash-flow transactions."), null, null, null);
                if (request.Fee.HasValue) return (Invalid("fee", "Argument 'fee' is not allowed for cash-flow transactions."), null, null, null);
                if (request.TargetPrice.HasValue || request.ClearFields.Contains(PortfolioClearFields.TargetPrice))
                    return (Invalid("targetPrice", "Argument 'targetPrice' is not allowed for cash-flow transactions."), null, null, null);
                if (request.StopLoss.HasValue || request.ClearFields.Contains(PortfolioClearFields.StopLoss))
                    return (Invalid("stopLoss", "Argument 'stopLoss' is not allowed for cash-flow transactions."), null, null, null);
            }
            else if (request.CashAmount.HasValue)
            {
                return (Invalid("cashAmount", "Argument 'cashAmount' is not allowed for trade transactions."), null, null, null);
            }

            CurrencyCode targetCurrency = request.Currency ?? old.Price.Currency;
            bool switchingToUsdWithoutExplicitRate =
                request.Currency == CurrencyCode.USD &&
                old.Price.Currency != CurrencyCode.USD &&
                !request.ExchangeRateToUsd.HasValue;

            decimal? targetRate = targetCurrency == CurrencyCode.USD
                ? (switchingToUsdWithoutExplicitRate ? null : request.ExchangeRateToUsd)
                : request.Currency.HasValue && request.Currency.Value != old.Price.Currency
                    ? request.ExchangeRateToUsd
                    : request.ExchangeRateToUsd ?? old.AppliedRate?.Rate;

            var mergedInput = new PortfolioTransactionInput(
                Type: old.Type,
                ExecutedAt: request.ExecutedAt ?? old.ExecutedAt,
                Ticker: old.Ticker,
                Currency: targetCurrency,
                Quantity: isCashFlow ? null : request.Quantity ?? old.Quantity,
                PricePerUnit: isCashFlow ? null : request.PricePerUnit ?? old.PricePerUnit,
                Fee: isCashFlow ? null : request.Fee ?? old.Fee,
                CashAmount: isCashFlow ? request.CashAmount ?? old.CashAmount : null,
                ExchangeRateToUsd: targetRate,
                Notes: request.ClearFields.Contains(PortfolioClearFields.Notes) ? null : request.Notes ?? old.Notes,
                TargetPrice: isCashFlow ? null : (request.ClearFields.Contains(PortfolioClearFields.TargetPrice) ? null : request.TargetPrice ?? old.TargetPrice),
                StopLoss: isCashFlow ? null : (request.ClearFields.Contains(PortfolioClearFields.StopLoss) ? null : request.StopLoss ?? old.StopLoss),
                Id: old.Id,
                RelatedTransactionId: old.RelatedTransactionId);

            var mergedValidation = PortfolioTransactionRules.NormalizeAndValidate(mergedInput, UtcNowProvider());
            if (!mergedValidation.IsValid)
            {
                return (Invalid(mergedValidation.Field!, mergedValidation.ErrorMessage!), null, null, null);
            }

            Transaction updated = mergedValidation.Transaction!;
            if (!isCashFlow && HasCurrencyMismatch(currentHistory, old.Ticker!, IsShortSide(old.Type), updated.Price.Currency, excludeId: old.Id))
            {
                return (Invalid("currency", "All trades for the same ticker and side must use the same currency."), null, null, null);
            }

            if (PortfolioRevision.HasSameValues(old, updated))
            {
                return (new PortfolioWriteResult(PortfolioWriteStatus.Unchanged, old.Id, PortfolioRevision.Of(old)), null, null, null);
            }

            if (!string.Equals(request.ExpectedRevision, PortfolioRevision.Of(old), StringComparison.Ordinal))
            {
                return (Failed(PortfolioWriteStatus.Conflict, old.Id), null, null, null);
            }

            var nextHistory = new List<Transaction>(currentHistory);
            nextHistory[idx] = updated;

            var nextJournal = PortfolioExternalChangeJournal.WithEntry(
                journal, old.Id, PortfolioExternalChangeJournal.UpdateOperation, clientName, UtcNowProvider(), before: old);
            return (new PortfolioWriteResult(PortfolioWriteStatus.Updated, old.Id, PortfolioRevision.Of(updated)), nextHistory, nextJournal, updated);
        }, ct).ConfigureAwait(false);
    }

    public Task<PortfolioWriteResult> DeleteAsync(Guid id, string expectedRevision, string? clientName, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (id == Guid.Empty)
        {
            return Task.FromResult(Invalid("transactionId", "Argument 'transactionId' must be a non-empty UUID."));
        }

        if (string.IsNullOrWhiteSpace(expectedRevision))
        {
            return Task.FromResult(Invalid("expectedRevision", "Argument 'expectedRevision' must not be empty."));
        }

        return ExecuteLockedWriteAsync((currentHistory, journal) =>
        {
            int idx = -1;
            for (int i = 0; i < currentHistory.Count; i++)
            {
                if (currentHistory[i].Id == id)
                {
                    idx = i;
                    break;
                }
            }

            if (idx < 0)
            {
                return HasExternalDelete(journal, id)
                    ? (new PortfolioWriteResult(PortfolioWriteStatus.AlreadyDeleted, id, null), null, null, null)
                    : (Failed(PortfolioWriteStatus.NotFound, id), null, null, null);
            }

            Transaction old = currentHistory[idx];
            if (!MayModify(journal, id))
            {
                return (Failed(PortfolioWriteStatus.Forbidden, id), null, null, null);
            }

            if (!string.Equals(expectedRevision, PortfolioRevision.Of(old), StringComparison.Ordinal))
            {
                return (Failed(PortfolioWriteStatus.Conflict, id), null, null, null);
            }

            var nextHistory = new List<Transaction>(currentHistory.Count - 1);
            for (int i = 0; i < currentHistory.Count; i++)
            {
                if (i != idx)
                {
                    nextHistory.Add(currentHistory[i]);
                }
            }

            var nextJournal = PortfolioExternalChangeJournal.WithEntry(
                journal, id, PortfolioExternalChangeJournal.DeleteOperation, clientName, UtcNowProvider(), before: old);
            return (new PortfolioWriteResult(PortfolioWriteStatus.Deleted, id, null), nextHistory, nextJournal, null);
        }, ct);
    }

    public async Task<PortfolioGetResult> GetAsync(Guid id, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (id == Guid.Empty)
        {
            return new PortfolioGetResult(PortfolioWriteStatus.InvalidArgument, null);
        }

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string portfolioDir = _location.PortfolioDirectory;
            string dataRootDir = UserPortfolioRepository.GetDataRootDirectory(portfolioDir);

            IDisposable? fileLock;
            try
            {
                var acquired = await UserPortfolioRepository.TryAcquireStoreLockAsync(
                    dataRootDir, LockTimeout, allowReadOnlyBypass: false, createDataRootIfMissing: false, dataStorageState: null, ct).ConfigureAwait(false);
                fileLock = acquired.Lease;
            }
            catch (PortfolioLockTimeoutException)
            {
                return new PortfolioGetResult(PortfolioWriteStatus.Busy, null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Failed to acquire portfolio lock during external get: {Error}.", ex.GetType().Name);
                return new PortfolioGetResult(PortfolioWriteStatus.Unavailable, null);
            }

            if (fileLock is null)
            {
                return new PortfolioGetResult(PortfolioWriteStatus.NotReady, null);
            }

            using (fileLock)
            {
                var markerStatus = await CheckProtocolMarkerAsync(dataRootDir, ct).ConfigureAwait(false);
                if (markerStatus is not null)
                {
                    return new PortfolioGetResult(markerStatus.Value, null);
                }

                try
                {
                    UserPortfolioRepository.RecoverIncompleteSwapInDirectory(portfolioDir, _logger);
                    Portfolio? portfolio = await UserPortfolioRepository.ReadPortfolioForMutationAsync(_dbManager, portfolioDir, ct).ConfigureAwait(false);
                    string journalPath = Path.Combine(portfolioDir, UserPortfolioRepository.ExternalChangesFileName);
                    PortfolioExternalChangeJournalDocument journal = await PortfolioExternalChangeJournal.LoadAsync(journalPath, ct).ConfigureAwait(false);

                    Transaction? row = portfolio?.History.FirstOrDefault(t => t.Id == id);
                    if (row is null)
                    {
                        return new PortfolioGetResult(PortfolioWriteStatus.NotFound, null);
                    }

                    bool createdExternally = HasExternalAdd(journal, id);
                    return new PortfolioGetResult(
                        PortfolioWriteStatus.Found,
                        new PortfolioReadItem(row, PortfolioRevision.Of(row), createdExternally));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is DataUnavailableException or IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("External portfolio get failed: {Error}.", ex.GetType().Name);
                    return new PortfolioGetResult(PortfolioWriteStatus.Unavailable, null);
                }
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task<PortfolioWriteResult> ExecuteLockedWriteAsync(
        Func<IReadOnlyList<Transaction>, PortfolioExternalChangeJournalDocument, (PortfolioWriteResult Result, List<Transaction>? NextHistory, PortfolioExternalChangeJournalDocument? NextJournal, Transaction? AffectedRow)> planMutation,
        CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string portfolioDir = _location.PortfolioDirectory;
            string dataRootDir = UserPortfolioRepository.GetDataRootDirectory(portfolioDir);

            IDisposable? fileLock;
            try
            {
                var acquired = await UserPortfolioRepository.TryAcquireStoreLockAsync(
                    dataRootDir, LockTimeout, allowReadOnlyBypass: false, createDataRootIfMissing: false, dataStorageState: null, ct).ConfigureAwait(false);
                fileLock = acquired.Lease;
            }
            catch (PortfolioLockTimeoutException)
            {
                return Failed(PortfolioWriteStatus.Busy);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Failed to acquire portfolio lock during external write: {Error}.", ex.GetType().Name);
                return Failed(PortfolioWriteStatus.Unavailable);
            }

            if (fileLock is null)
            {
                return Failed(PortfolioWriteStatus.NotReady);
            }

            using (fileLock)
            {
                var markerStatus = await CheckProtocolMarkerAsync(dataRootDir, ct).ConfigureAwait(false);
                if (markerStatus is not null)
                {
                    return Failed(markerStatus.Value);
                }

                try
                {
                    UserPortfolioRepository.RecoverIncompleteSwapInDirectory(portfolioDir, _logger);
                    Portfolio? currentPortfolio = await UserPortfolioRepository.ReadPortfolioForMutationAsync(_dbManager, portfolioDir, ct).ConfigureAwait(false);
                    IReadOnlyList<Transaction> currentHistory = currentPortfolio?.History ?? Array.Empty<Transaction>();
                    string journalPath = Path.Combine(portfolioDir, UserPortfolioRepository.ExternalChangesFileName);
                    PortfolioExternalChangeJournalDocument journal = await PortfolioExternalChangeJournal.LoadAsync(journalPath, ct).ConfigureAwait(false);

                    var (result, nextHistory, nextJournal, _) = planMutation(currentHistory, journal);
                    if (nextHistory is null || nextJournal is null)
                    {
                        return result;
                    }

                    Portfolio rebuilt;
                    try
                    {
                        rebuilt = new PortfolioManager().RebuildPortfolio(0m, nextHistory, PortfolioAccountingDefaults.CostBasis);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or OverflowException)
                    {
                        return Failed(PortfolioWriteStatus.LedgerInvalid, result.Id);
                    }

                    ct.ThrowIfCancellationRequested();

                    bool priorAtMinimumOverSoftLimit = PortfolioExternalChangeJournal.IsAtMinimumOverSoftLimit(journal, _settings);
                    PortfolioJournalRetentionOutcome retention = PortfolioExternalChangeJournal.ApplyRetention(
                        nextJournal,
                        _settings,
                        priorAtMinimumOverSoftLimit);
                    if (retention.ThresholdExceeded)
                    {
                        if (retention.CannotShrinkFurther)
                        {
                            _logger.LogDebug(
                                "External portfolio change journal remains above soft byte limit ({Bytes} bytes) at minimum active entry count ({Entries}); warning/archive suppressed.",
                                retention.SerializedBytes,
                                retention.EntryCount);
                        }
                        else if (_settings.JournalOverflowAction == PortfolioJournalOverflowAction.Warn)
                        {
                            _logger.LogWarning(
                                "External portfolio change journal exceeded retention threshold (entries={Entries}, bytes={Bytes}, maxEntries={MaxEntries}, maxBytes={MaxBytes}).",
                                retention.EntryCount,
                                retention.SerializedBytes,
                                _settings.MaxJournalEntries,
                                _settings.MaxJournalBytes);
                        }
                        else if (retention.ExceededAfterPrune)
                        {
                            _logger.LogWarning(
                                "External portfolio change journal archived {ArchivedCount} entries to minimum active entry count ({Entries}) but still exceeds MaxJournalBytes soft limit ({Bytes} > {MaxBytes}).",
                                retention.ArchivedEntries.Count,
                                retention.EntryCount,
                                retention.SerializedBytes,
                                _settings.MaxJournalBytes);
                        }
                    }

                    string? createdBackupDir = PortfolioBackupManager.CreateBackupIfAnyCoreExists(
                        portfolioDir, UtcNowProvider(), _logger, BackupCopyFileOverride);

                    bool swapEntered = false;
                    string tempJournalPath = journalPath + ".tmp";
                    string archivePath = Path.Combine(portfolioDir, UserPortfolioRepository.ExternalChangesArchiveFileName);
                    try
                    {
                        await PortfolioExternalChangeJournal.WriteTempAsync(tempJournalPath, retention.Document, ct).ConfigureAwait(false);

                        await UserPortfolioRepository.WriteAndSwapPortfolioInDirectoryAsync(
                            _dbManager,
                            portfolioDir,
                            rebuilt,
                            _logger,
                            extraSwapMember: (tempJournalPath, journalPath),
                            beforeSwapAsync: BeforeSwapAsync is { } hook ? token => hook(portfolioDir, token) : null,
                            onEnteringSwap: () =>
                            {
                                swapEntered = true;
                                OnEnteringSwap?.Invoke();
                            },
                            ct,
                            commitArchiveBeforeSwapAsync: retention.ArchivedEntries.Count > 0
                                ? token => PortfolioExternalChangeJournal.AppendArchiveWithRollbackAsync(archivePath, retention.ArchivedEntries, token)
                                : null).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Pre-swap faults left target files untouched; once SwapInTemporaryFiles begins, retain the backup for recovery.
                        if (!swapEntered)
                        {
                            PortfolioBackupManager.DeleteBackupBestEffort(createdBackupDir, _logger);
                        }
                        throw;
                    }

                    if (createdBackupDir is not null)
                    {
                        PortfolioBackupManager.PruneOldBackupsBestEffort(portfolioDir, PortfolioBackupManager.DefaultRetentionCount, _logger);
                    }

                    return result;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is DataUnavailableException or IOException or UnauthorizedAccessException or JsonException)
                {
                    _logger.LogWarning("External portfolio write failed: {Error}.", ex.GetType().Name);
                    return Failed(PortfolioWriteStatus.Unavailable);
                }
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    internal static async Task<PortfolioWriteStatus?> CheckProtocolMarkerAsync(string dataRootDir, CancellationToken ct)
    {
        string markerPath = Path.Combine(dataRootDir, PortfolioStorageLimits.ProtocolMarkerFileName);
        if (!File.Exists(markerPath))
        {
            return PortfolioWriteStatus.NotReady;
        }

        try
        {
            await using var stream = new FileStream(markerPath, FileMode.Open, FileAccess.Read, FileShare.Read, AtomicJsonFile.StreamBufferSize, useAsync: true);
            var marker = await JsonSerializer.DeserializeAsync<PortfolioProtocolMarker>(stream, cancellationToken: ct).ConfigureAwait(false);
            return marker?.Protocol == PortfolioStorageLimits.ProtocolVersion
                ? null
                : PortfolioWriteStatus.NotReady;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (JsonException)
        {
            // An existing malformed marker is not an invitation to initialize the ledger.
            return PortfolioWriteStatus.Unavailable;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return PortfolioWriteStatus.Unavailable;
        }
    }

    private static (PortfolioWriteResult? Failure, string ResolvedSpelling) ResolveSymbolForAdd(
        TransactionType type,
        string canonicalSymbol,
        bool isRegistered,
        IReadOnlyList<Transaction> currentHistory)
    {
        bool isShort = IsShortSide(type);
        bool isExit = type is TransactionType.ExitLong or TransactionType.ExitShort;

        Portfolio rebuilt;
        try
        {
            rebuilt = new PortfolioManager().RebuildPortfolio(0m, currentHistory, PortfolioAccountingDefaults.CostBasis);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or OverflowException)
        {
            return (Failed(PortfolioWriteStatus.LedgerInvalid), string.Empty);
        }
        var openSpellings = rebuilt.Positions.Values
            .Where(p => p.IsShort == isShort && string.Equals(TickerSymbol.Canonicalize(p.Ticker), canonicalSymbol, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Ticker)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (openSpellings.Count >= 2)
        {
            return (new PortfolioWriteResult(PortfolioWriteStatus.Conflict, Guid.Empty, null, "ticker", "Ambiguous ticker spelling among open positions."), string.Empty);
        }

        if (!(isExit && openSpellings.Count == 1) && !isRegistered)
        {
            return (new PortfolioWriteResult(PortfolioWriteStatus.SymbolNotFound, Guid.Empty, null, "ticker", $"Symbol '{canonicalSymbol}' is not available."), string.Empty);
        }

        if (openSpellings.Count == 1)
        {
            return (null, openSpellings[0]);
        }

        Transaction? latestMatch = null;
        for (int i = 0; i < currentHistory.Count; i++)
        {
            Transaction row = currentHistory[i];
            if (row.Ticker is not null && string.Equals(TickerSymbol.Canonicalize(row.Ticker), canonicalSymbol, StringComparison.OrdinalIgnoreCase))
            {
                if (latestMatch is null || row.ExecutedAt >= latestMatch.ExecutedAt)
                {
                    latestMatch = row;
                }
            }
        }

        return (null, latestMatch?.Ticker ?? canonicalSymbol);
    }

    private static bool HasCurrencyMismatch(
        IReadOnlyList<Transaction> history,
        string storedSpelling,
        bool isShort,
        CurrencyCode currency,
        Guid? excludeId)
    {
        for (int i = 0; i < history.Count; i++)
        {
            Transaction row = history[i];
            if (excludeId.HasValue && row.Id == excludeId.Value) continue;
            if (row.Type.IsCashFlow()) continue;
            if (IsShortSide(row.Type) != isShort) continue;
            if (string.Equals(row.Ticker, storedSpelling, StringComparison.Ordinal) && row.Price.Currency != currency)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsShortSide(TransactionType type) => type is TransactionType.Short or TransactionType.ExitShort;

    private bool MayModify(PortfolioExternalChangeJournalDocument journal, Guid id)
        => _settings.AllowModifyAppTransactions || HasExternalAdd(journal, id);

    private static bool HasExternalAdd(PortfolioExternalChangeJournalDocument journal, Guid id)
        => HasAnyEntry(journal, id, PortfolioExternalChangeJournal.AddOperation)
           || HasSummaryMatch(journal, id, static s => s.CreatedExternally);

    private static bool HasExternalDelete(PortfolioExternalChangeJournalDocument journal, Guid id)
        => HasAnyEntry(journal, id, PortfolioExternalChangeJournal.DeleteOperation)
           || HasSummaryMatch(journal, id, static s => s.DeletedExternally);

    private static bool HasAnyJournalEntry(PortfolioExternalChangeJournalDocument journal, Guid id)
        => journal.Entries.Any(e => e.TransactionId == id)
           || HasSummaryMatch(journal, id, static _ => true);

    private static bool HasAnyEntry(PortfolioExternalChangeJournalDocument journal, Guid id, string operation)
        => journal.Entries.Any(e => e.TransactionId == id && string.Equals(e.Operation, operation, StringComparison.Ordinal));

    private static bool HasSummaryMatch(
        PortfolioExternalChangeJournalDocument journal,
        Guid id,
        Func<PortfolioJournalOwnershipSummary, bool> predicate)
    {
        if (journal.OwnershipSummary is null)
        {
            return false;
        }

        for (int i = 0; i < journal.OwnershipSummary.Count; i++)
        {
            PortfolioJournalOwnershipSummary summary = journal.OwnershipSummary[i];
            if (summary.TransactionId == id && predicate(summary))
            {
                return true;
            }
        }

        return false;
    }

    private static PortfolioWriteResult Invalid(string field, string message)
        => new(PortfolioWriteStatus.InvalidArgument, Guid.Empty, null, field, message);

    private static PortfolioWriteResult Failed(PortfolioWriteStatus status, Guid? id = null)
        => new(status, id ?? Guid.Empty, null);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_ioLock.Wait(TimeSpan.FromSeconds(5)))
        {
            _ioLock.Release();
        }
        _ioLock.Dispose();
    }
}

/// <summary>Opt-in registration of the external portfolio write path. Never registered by the read-only composition.</summary>
public static class PortfolioWritingServiceCollectionExtensions
{
    public static IServiceCollection AddStockAnalyzerPortfolioWriting(this IServiceCollection services)
    {
        services.TryAddSingleton(_ => PortfoliosLocation.Default());
        services.TryAddSingleton(new PortfolioWriteSettings());
        services.TryAddSingleton<IPortfolioExternalWriteService, PortfolioExternalWriteService>();
        return services;
    }
}
