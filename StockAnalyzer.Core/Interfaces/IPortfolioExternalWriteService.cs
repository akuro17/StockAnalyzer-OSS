using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Interfaces;

/// <summary>Outcome of an external portfolio ledger read or write.</summary>
public enum PortfolioWriteStatus
{
    Added,
    AlreadyExists,
    Updated,
    Unchanged,
    Deleted,
    AlreadyDeleted,
    Found,
    NotFound,
    Conflict,
    Forbidden,
    LedgerInvalid,
    InvalidArgument,
    SymbolNotFound,
    NotReady,
    Busy,
    Unavailable,
}

/// <summary>Result of an external portfolio write operation.</summary>
public sealed record PortfolioWriteResult(
    PortfolioWriteStatus Status,
    Guid Id,
    string? Revision,
    string? ErrorField = null,
    string? ErrorMessage = null);

/// <summary>Committed transaction row along with its optimistic-concurrency revision and external ownership flag.</summary>
public sealed record PortfolioReadItem(
    Transaction Row,
    string Revision,
    bool CreatedExternally);

/// <summary>Result of reading a single portfolio transaction under the store lock.</summary>
public sealed record PortfolioGetResult(
    PortfolioWriteStatus Status,
    PortfolioReadItem? Item);

/// <summary>Input for adding a transaction through the external portfolio writer.</summary>
public sealed record PortfolioAddRequest(
    Guid? Id,
    TransactionType Type,
    DateTimeOffset ExecutedAt,
    string? Ticker,
    CurrencyCode Currency,
    decimal? Quantity,
    decimal? PricePerUnit,
    decimal? Fee,
    decimal? CashAmount,
    decimal? ExchangeRateToUsd,
    string? Notes,
    decimal? TargetPrice,
    decimal? StopLoss);

/// <summary>Partial update for an existing transaction (<c>type</c> and <c>ticker</c> are immutable).</summary>
public sealed record PortfolioUpdateRequest(
    Guid Id,
    string ExpectedRevision,
    DateTimeOffset? ExecutedAt,
    CurrencyCode? Currency,
    decimal? Quantity,
    decimal? PricePerUnit,
    decimal? Fee,
    decimal? CashAmount,
    decimal? ExchangeRateToUsd,
    string? Notes,
    decimal? TargetPrice,
    decimal? StopLoss,
    IReadOnlySet<string> ClearFields);

/// <summary>Field names accepted by <see cref="PortfolioUpdateRequest.ClearFields"/>.</summary>
public static class PortfolioClearFields
{
    public const string Notes = "notes";
    public const string TargetPrice = "targetPrice";
    public const string StopLoss = "stopLoss";

    public static IReadOnlyList<string> All { get; } = new[] { Notes, TargetPrice, StopLoss };
}

/// <summary>Behavior when <c>Portfolios/external_changes.json</c> exceeds configured retention limits.</summary>
public enum PortfolioJournalOverflowAction
{
    /// <summary>Log a warning and keep all entries in the active journal.</summary>
    Warn = 0,

    /// <summary>Move oldest entries into <c>Portfolios/external_changes.archive.jsonl</c> while preserving compact ownership summaries and <c>highWaterSeq</c>.</summary>
    Archive = 1,
}

/// <summary>Hard validation bounds for <see cref="PortfolioWriteSettings"/> journal retention settings.</summary>
public static class PortfolioJournalLimits
{
    public const int MinMaxJournalEntries = 1;
    public const int MaxMaxJournalEntries = 1_000_000;
    public const long MinMaxJournalBytes = 4096;
    public const long MaxMaxJournalBytes = 1_073_741_824;

    public static string AllowModifyAppTransactionsErrorMessage =>
        $"{PortfolioWriteSettings.SectionName}:{nameof(PortfolioWriteSettings.AllowModifyAppTransactions)} must be true or false.";

    public static string MaxJournalEntriesErrorMessage =>
        $"{PortfolioWriteSettings.SectionName}:{nameof(PortfolioWriteSettings.MaxJournalEntries)} must be between {MinMaxJournalEntries} and {MaxMaxJournalEntries}.";

    public static string MaxJournalBytesErrorMessage =>
        $"{PortfolioWriteSettings.SectionName}:{nameof(PortfolioWriteSettings.MaxJournalBytes)} must be between {MinMaxJournalBytes} and {MaxMaxJournalBytes}.";

    public static string JournalOverflowActionErrorMessage =>
        $"{PortfolioWriteSettings.SectionName}:{nameof(PortfolioWriteSettings.JournalOverflowAction)} must be Warn or Archive.";

    /// <summary>Validates <paramref name="settings"/> against hard bounds, throwing <see cref="ArgumentOutOfRangeException"/> on violations.</summary>
    public static void Validate(PortfolioWriteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.MaxJournalEntries is { } maxEntries
            && (maxEntries < MinMaxJournalEntries || maxEntries > MaxMaxJournalEntries))
        {
            throw new ArgumentOutOfRangeException(
                nameof(PortfolioWriteSettings.MaxJournalEntries),
                maxEntries,
                MaxJournalEntriesErrorMessage);
        }

        if (settings.MaxJournalBytes is { } maxBytes
            && (maxBytes < MinMaxJournalBytes || maxBytes > MaxMaxJournalBytes))
        {
            throw new ArgumentOutOfRangeException(
                nameof(PortfolioWriteSettings.MaxJournalBytes),
                maxBytes,
                MaxJournalBytesErrorMessage);
        }

        if (!Enum.IsDefined(settings.JournalOverflowAction))
        {
            throw new ArgumentOutOfRangeException(
                nameof(PortfolioWriteSettings.JournalOverflowAction),
                settings.JournalOverflowAction,
                JournalOverflowActionErrorMessage);
        }
    }
}

/// <param name="AllowModifyAppTransactions">False (default): only transactions created via the external writer can be updated or deleted.</param>
/// <param name="MaxJournalEntries">Optional max active entries in <c>external_changes.json</c> (<c>null</c> = unlimited; valid <c>1..1,000,000</c>).</param>
/// <param name="MaxJournalBytes">Optional soft UTF-8 byte target for pruning active entries in <c>external_changes.json</c> (<c>null</c> = unlimited; valid <c>4096..1,073,741,824</c>).</param>
/// <param name="JournalOverflowAction">Action taken when active journal exceeds configured limits (<see cref="PortfolioJournalOverflowAction.Warn"/> or <see cref="PortfolioJournalOverflowAction.Archive"/>).</param>
public sealed record PortfolioWriteSettings(
    bool AllowModifyAppTransactions = false,
    int? MaxJournalEntries = null,
    long? MaxJournalBytes = null,
    PortfolioJournalOverflowAction JournalOverflowAction = PortfolioJournalOverflowAction.Warn)
{
    public const string SectionName = "AiIntegration:PortfolioWrite";
}

/// <summary>Writes and reads individual portfolio transactions from outside the GUI process.</summary>
public interface IPortfolioExternalWriteService
{
    Task<PortfolioWriteResult> AddAsync(PortfolioAddRequest request, string? clientName, CancellationToken ct = default);

    Task<PortfolioWriteResult> UpdateAsync(PortfolioUpdateRequest request, string? clientName, CancellationToken ct = default);

    Task<PortfolioWriteResult> DeleteAsync(Guid id, string expectedRevision, string? clientName, CancellationToken ct = default);

    Task<PortfolioGetResult> GetAsync(Guid id, CancellationToken ct = default);
}
