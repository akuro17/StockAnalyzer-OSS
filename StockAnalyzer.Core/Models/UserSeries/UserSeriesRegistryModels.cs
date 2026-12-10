namespace StockAnalyzer.Core.Models.UserSeries;

/// <summary>One user series as the registry file records it. The symbol is the canonical symbol with the reserved prefix.</summary>
/// <param name="CreatedUtc">When the series was first imported (UTC).</param>
/// <param name="UpdatedUtc">When bars or metadata were last imported into it (UTC).</param>
/// <param name="RowCount">How many daily bars the series holds.</param>
/// <param name="FirstDate">The date of the first bar.</param>
/// <param name="LastDate">The date of the last bar.</param>
/// <param name="ProvisionalDates">
/// True when the dates of the series were generated at import (the top row of the file on a start date, one day earlier per row below it) instead of read from the file, so they should be corrected later.
/// A registry file without the field reads as false.
/// </param>
public sealed record UserSeriesRegistryEntry(string Symbol, DateTime CreatedUtc, DateTime UpdatedUtc, int RowCount, DateOnly FirstDate, DateOnly LastDate, bool ProvisionalDates = false);

/// <summary>
/// The registry file exists but cannot be used (not JSON, an unknown schema version, a symbol that is not a user-series symbol, a duplicate).
/// A writer stops with <see cref="UserSeriesErrorCode.RegistryUnreadable"/>; the protection falls back to the reserved prefix. An unreadable registry is never treated as an empty one.
/// </summary>
public sealed class UserSeriesRegistryUnreadableException : IOException
{
    public UserSeriesRegistryUnreadableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
