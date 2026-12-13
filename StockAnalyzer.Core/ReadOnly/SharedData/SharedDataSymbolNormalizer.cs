using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.ReadOnly.SharedData;

public static class SharedDataSymbolNormalizer
{
    public static bool TryNormalizeToCanonical(string? rawCode, out string canonical)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            canonical = string.Empty;
            return false;
        }

        var trimmed = rawCode.Trim();
        if (!TickerSymbol.IsWellFormed(trimmed))
        {
            canonical = string.Empty;
            return false;
        }

        var upper = trimmed.ToUpperInvariant();

        // EDINET 5-digit secCode ending with '0' -> 4-digit TSE code
        if (upper.Length == 5 && upper[4] == '0' && IsTseCodePrefix(upper.AsSpan(0, 4)))
        {
            upper = upper[..4];
        }

        // Bare 4-digit TSE code (e.g., "7203" or "130A") -> "7203-T"
        if (upper.Length == 4 && IsTseCodePrefix(upper.AsSpan()))
        {
            canonical = upper + "-T";
            return true;
        }

        canonical = TickerSymbol.Canonicalize(upper);
        return true;
    }

    public static string NormalizeToCanonical(string? rawCode)
        => TryNormalizeToCanonical(rawCode, out var canonical) ? canonical : string.Empty;

    private static bool IsTseCodePrefix(ReadOnlySpan<char> span)
    {
        if (span.Length != 4)
        {
            return false;
        }

        for (var i = 0; i < 4; i++)
        {
            var c = span[i];
            if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z')))
            {
                return false;
            }
        }

        return span[0] >= '0' && span[0] <= '9';
    }
}
