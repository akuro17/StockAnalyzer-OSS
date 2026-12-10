namespace StockAnalyzer.Core.Interfaces;

/// <summary>
/// The one question the protections ask: is this symbol a user series (its data must never be fetched, trimmed or replaced by the market-data sync)?
/// The answer is yes for every symbol with the reserved prefix, and for every symbol the registry lists. The prefix needs no file, so the answer holds when the registry is unreadable.
/// </summary>
public interface IUserSeriesGuard
{
    /// <summary>True when the symbol starts with the reserved prefix (after trimming and the canonical form). Reads nothing.</summary>
    bool IsReserved(string? symbol);

    /// <summary>True when <see cref="IsReserved"/> or the registry lists the symbol. An unreadable registry counts as "not listed" (the prefix alone decides).</summary>
    Task<bool> IsUserSeriesAsync(string? symbol, CancellationToken cancellationToken = default);
}
