using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Interfaces;

/// <summary>
/// Provides high-performance ticker extraction from text streams.
/// </summary>
public interface ITickerImportService
{
    /// <summary>
    /// Extracts unique, normalized ticker symbols from a text stream.
    /// Supports newline, comma, tab, and space delimiters.
    /// </summary>
    /// <param name="stream">The source stream (UTF-8 text).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A unique list of normalized tickers.</returns>
    Task<IReadOnlyList<string>> ImportTickersAsync(Stream stream, CancellationToken ct = default);

    /// <summary>
    /// Extracts unique, normalized ticker symbols from a delimited broker/exchange text stream: optionally skips the header row and reads only one column.
    /// The stream is read first, up to <see cref="StockAnalyzer.Core.Models.TickerImportLimits.MaxImportBytes"/> (also for <see cref="StockAnalyzer.Core.Models.TickerImportOptions.Default"/>).
    /// </summary>
    /// <param name="stream">The source stream (UTF-8 text; any seekable or non-seekable stream).</param>
    /// <param name="options">Header and column handling; see <see cref="StockAnalyzer.Core.Models.TickerImportOptions"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A unique list of normalized tickers in first-seen order.</returns>
    /// <exception cref="System.ArgumentException">Inconsistent <paramref name="options"/>.</exception>
    /// <exception cref="System.IO.InvalidDataException">The stream holds more than the byte ceiling.</exception>
    /// <exception cref="System.NotSupportedException">An implementer that predates the options (it implements only the two-argument method) refuses instead of ignoring them.</exception>
    Task<IReadOnlyList<string>> ImportTickersAsync(Stream stream, StockAnalyzer.Core.Models.TickerImportOptions options, CancellationToken ct = default)
        => throw new System.NotSupportedException($"{GetType().Name} does not read the import options.");
}
