using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>
/// The one rule for the symbol of a user series. Every user series starts with the reserved prefix, so it can never collide with a market symbol and stays recognizable
/// when the registry file cannot be read. Python reads the prefix from <c>StockAnalyzer.Python/user_series_contract.json</c>; a test pins the two together.
/// </summary>
public static class UserSeriesSymbolPolicy
{
    /// <summary>The prefix that marks a user series. Defined here only.</summary>
    public const string ReservedPrefix = "USR-";

    /// <summary>The shortest name after the prefix.</summary>
    public const int MinNameLength = 1;

    /// <summary>The longest name after the prefix: the longest imported symbol (<see cref="TickerSymbolLimits.ImportMaxLength"/>) minus the prefix.</summary>
    public static readonly int MaxNameLength = TickerSymbolLimits.ImportMaxLength - ReservedPrefix.Length;

    /// <summary>True when <paramref name="symbol"/> starts with the reserved prefix (case does not matter). It says nothing about whether the symbol is well formed.</summary>
    public static bool IsReserved(string? symbol) =>
        symbol is not null && symbol.TrimStart().StartsWith(ReservedPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Turns what the user typed into the symbol of the series: trim, canonical form (upper case, '.' becomes '-'), the prefix is added unless it is already there,
    /// then the plain symbol format, a name of 1 to <see cref="MaxNameLength"/> characters after the prefix, and a name that is a safe file name.
    /// Returns false (the reason is <see cref="Models.UserSeries.UserSeriesErrorCode.SymbolInvalid"/>) when any rule fails; nothing is repaired.
    /// </summary>
    public static bool TryNormalize(string? input, out string symbol)
    {
        symbol = string.Empty;
        if (!TickerSymbol.TryCanonicalizeNonSynthetic(input, out string canonical))
        {
            return false;
        }

        string candidate = canonical.StartsWith(ReservedPrefix, StringComparison.Ordinal) ? canonical : ReservedPrefix + canonical;
        int nameLength = candidate.Length - ReservedPrefix.Length;
        if (nameLength < MinNameLength || nameLength > MaxNameLength)
        {
            return false;
        }

        if (!TickerSymbol.IsPlainSymbolFormat(candidate, TickerSymbolLimits.ImportMaxLength) || !AttestedFileNames.IsPlain(candidate))
        {
            return false;
        }

        symbol = candidate;
        return true;
    }
}
