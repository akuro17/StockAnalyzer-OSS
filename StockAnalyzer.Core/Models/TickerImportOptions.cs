using System;

namespace StockAnalyzer.Core.Models;

/// <summary>
/// Input contracts of the options-based ticker import (<see cref="Interfaces.ITickerImportService.ImportTickersAsync(System.IO.Stream, TickerImportOptions, System.Threading.CancellationToken)"/>).
/// They protect the process from external input, so they are fixed in code and not tunable.
/// </summary>
public static class TickerImportLimits
{
    /// <summary>Largest import stream (in bytes) the options-based import reads; a larger stream is rejected with <see cref="System.IO.InvalidDataException"/>. 16 MiB.</summary>
    public const long MaxImportBytes = 16L * 1024 * 1024;
}

/// <summary>
/// How a broker/exchange file is read by the options-based ticker import.
/// <para>
/// Without <see cref="SymbolColumnIndex"/> every token of every line is a ticker candidate (the legacy token scan). With it, only that column of each row is read, so
/// numeric quantity/price columns (for example <c>1000</c>) are never taken for four-digit Japanese codes. The text is decoded as UTF-8 (a byte order mark is honoured);
/// ASCII symbols survive any ASCII-compatible code page such as CP932, and every non-ASCII token is rejected by the ticker format rules.
/// </para>
/// </summary>
/// <param name="SkipHeaderRow">Skips the first line that is not empty or white space.</param>
/// <param name="SymbolColumnIndex">0-based column holding the symbol; null reads every token. Requires <paramref name="Delimiter"/>.</param>
/// <param name="Delimiter">Column delimiter of the file (for example <c>','</c> or tab); null when <paramref name="SymbolColumnIndex"/> is null. Never CR, LF or a double quote.</param>
public sealed record TickerImportOptions(bool SkipHeaderRow = false, int? SymbolColumnIndex = null, char? Delimiter = null)
{
    private static readonly char[] ForbiddenDelimiters = ['\r', '\n', '"'];

    /// <summary>The legacy behaviour: every token of every line, no header skipping.</summary>
    public static TickerImportOptions Default { get; } = new();

    /// <summary>Rejects an inconsistent combination before the stream is read.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="SymbolColumnIndex"/> is negative.</exception>
    /// <exception cref="ArgumentException">A delimiter without a column index, a column index without a delimiter, or a delimiter that is CR, LF or a double quote.</exception>
    internal void Validate()
    {
        if (SymbolColumnIndex is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SymbolColumnIndex), SymbolColumnIndex, "The symbol column index cannot be negative.");
        }

        if (SymbolColumnIndex is not null && Delimiter is null)
        {
            throw new ArgumentException("A symbol column index requires an explicit delimiter.", nameof(Delimiter));
        }

        if (SymbolColumnIndex is null && Delimiter is not null)
        {
            throw new ArgumentException("A delimiter is only meaningful together with a symbol column index.", nameof(Delimiter));
        }

        if (Delimiter is { } delimiter && Array.IndexOf(ForbiddenDelimiters, delimiter) >= 0)
        {
            throw new ArgumentException("The delimiter cannot be a carriage return, a line feed or a double quote.", nameof(Delimiter));
        }
    }
}
