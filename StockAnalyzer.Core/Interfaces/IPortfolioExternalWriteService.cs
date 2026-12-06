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

/// <param name="AllowModifyAppTransactions">False (default): only transactions created via the external writer can be updated or deleted.</param>
public sealed record PortfolioWriteSettings(bool AllowModifyAppTransactions = false)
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
