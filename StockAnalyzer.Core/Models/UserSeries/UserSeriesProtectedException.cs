namespace StockAnalyzer.Core.Models.UserSeries;

/// <summary>
/// A market-data operation (vendor sync, trim of the latest bars, deletion from a date) was asked to touch a user series. User series are imported by the owner and
/// the vendor must never fetch into, trim or replace them, so the operation is refused before anything starts or changes.
/// </summary>
public sealed class UserSeriesProtectedException : InvalidOperationException
{
    public UserSeriesProtectedException(string symbol)
        : base($"'{symbol}' is a user series; its data is never synchronized, trimmed or replaced by the market-data sync.")
    {
        Symbol = symbol;
    }

    /// <summary>The symbol that was refused, as the caller passed it.</summary>
    public string Symbol { get; }
}
