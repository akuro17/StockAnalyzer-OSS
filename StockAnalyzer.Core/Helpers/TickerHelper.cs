using System;
using System.Text.RegularExpressions;

namespace StockAnalyzer.Core.Helpers;

/// <summary>
/// Centralized helper utilities for ticker symbol parsing, validation, and normalization.
/// Single Source of Truth (SSoT) for Japanese stock code auto-completion (-T suffix).
/// </summary>
public static partial class TickerHelper
{
    // [0-9][0-9A-Z]{3}, ASCII-only: covers both legacy 4-digit Japanese stock codes (7203) and TSE alphanumeric 4-char codes (285A)
    // while excluding 4-letter US tickers starting with an ASCII letter (AAPL) and non-ASCII digits.
    [GeneratedRegex(@"^[0-9][0-9A-Z]{3}$", RegexOptions.Compiled)]
    private static partial Regex FourDigitJapaneseCodeRegex();

    /// <summary>
    /// Checks whether the provided character span matches a 4-character Japanese stock code
    /// (an ASCII digit followed by three ASCII digits or uppercase ASCII letters, e.g. <c>7203</c> or <c>285A</c>).
    /// Method name is retained for backward compatibility.
    /// </summary>
    public static bool IsFourDigitJapaneseCode(ReadOnlySpan<char> code)
    {
        return FourDigitJapaneseCodeRegex().IsMatch(code);
    }

    /// <summary>
    /// Checks whether the provided string matches a 4-character Japanese stock code
    /// (an ASCII digit followed by three ASCII digits or uppercase ASCII letters, e.g. <c>7203</c> or <c>285A</c>).
    /// Method name is retained for backward compatibility.
    /// </summary>
    public static bool IsFourDigitJapaneseCode(string code)
    {
        return !string.IsNullOrEmpty(code) && FourDigitJapaneseCodeRegex().IsMatch(code);
    }

    /// <summary>
    /// Normalizes a ticker symbol: the canonical form (<see cref="StockAnalyzer.Core.Models.TickerSymbol.Canonicalize"/>: trimmed, upper-case, dots replaced by hyphens), plus the
    /// "-T" suffix when the result matches a 4-character Japanese stock code (<see cref="IsFourDigitJapaneseCode(string)"/>). Null or white space gives an empty string. The suffix rule is the only rule owned here.
    /// </summary>
    public static string NormalizeTicker(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        string canonical = StockAnalyzer.Core.Models.TickerSymbol.Canonicalize(input);
        return IsFourDigitJapaneseCode(canonical) ? canonical + "-T" : canonical;
    }
}
