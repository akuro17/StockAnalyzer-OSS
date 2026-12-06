using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Interfaces;

/// <summary>Result of an atomic, cross-process locked update of the portfolio transaction ledger.</summary>
public sealed record LedgerUpdateResult(bool Written, Portfolio Portfolio);

/// <summary>
/// Atomic read-modify-rebuild-write contract for the portfolio transaction ledger.
/// </summary>
public interface IPortfolioLedgerStore
{
    /// <summary>
    /// Reads the committed ledger under the cross-process lock, applies <paramref name="change"/> to its history,
    /// rebuilds the portfolio with <paramref name="initialCash"/> and <see cref="PortfolioAccountingDefaults.CostBasis"/>,
    /// and commits the updated files. Returning <c>null</c> from <paramref name="change"/> writes nothing.
    /// </summary>
    Task<LedgerUpdateResult> UpdateHistoryAsync(
        Func<IReadOnlyList<Transaction>, IReadOnlyList<Transaction>?> change,
        decimal initialCash,
        CancellationToken ct = default);
}
