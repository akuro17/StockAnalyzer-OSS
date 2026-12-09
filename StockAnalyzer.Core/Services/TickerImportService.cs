using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// High-performance implementation of ITickerImportService using Span-based parsing.
/// </summary>
public class TickerImportService : ITickerImportService
{
    private readonly ILogger<TickerImportService> _logger;

    private const string InvalidTickerSkippedMessage = "Invalid ticker format skipped: {Token}";

    private static readonly char[] Delimiters = [',', '\t', ' '];

    /// <summary>Read buffer (in characters) of the line reader used by both import paths.</summary>
    private const int ReaderBufferSize = 4096;

    public TickerImportService(ILogger<TickerImportService>? logger = null)
    {
        _logger = logger ?? NullLogger<TickerImportService>.Instance;
    }

    public async Task<IReadOnlyList<string>> ImportTickersAsync(Stream stream, CancellationToken ct = default)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        ct.ThrowIfCancellationRequested();

        byte[] bytes = await Task.Run(() => BoundedFileReader.ReadAllBytes(stream, TickerImportLimits.MaxImportBytes, ct), ct).ConfigureAwait(false);

        var uniqueTickers = new HashSet<string>(StringComparer.Ordinal);
        using var reader = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: ReaderBufferSize);

        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) continue;

            ParseLine(line.AsSpan(), uniqueTickers);
        }

        return uniqueTickers.ToList().AsReadOnly();
    }

    public async Task<IReadOnlyList<string>> ImportTickersAsync(Stream stream, TickerImportOptions options, CancellationToken ct = default)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
        ct.ThrowIfCancellationRequested();

        // The ceiling is applied first and for every option set (also the default one); the bounded read keeps working on non-seekable streams
        // and stops between chunks when the token is cancelled.
        byte[] bytes = await Task.Run(() => BoundedFileReader.ReadAllBytes(stream, TickerImportLimits.MaxImportBytes, ct), ct).ConfigureAwait(false);

        var uniqueTickers = new HashSet<string>(StringComparer.Ordinal);
        using var reader = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: ReaderBufferSize);
        var field = new System.Text.StringBuilder();
        bool headerPending = options.SkipHeaderRow;

        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (headerPending)
            {
                headerPending = false;
                continue;
            }

            if (options.SymbolColumnIndex is { } columnIndex && options.Delimiter is { } delimiter)
            {
                ParseColumnLine(line, delimiter, columnIndex, field, uniqueTickers);
            }
            else
            {
                ParseLine(line.AsSpan(), uniqueTickers);
            }
        }

        return uniqueTickers.ToList().AsReadOnly();
    }

    private void ParseColumnLine(string line, char delimiter, int columnIndex, System.Text.StringBuilder field, HashSet<string> result)
    {
        switch (TryExtractField(line, delimiter, columnIndex, field))
        {
            case FieldResult.Found:
                ProcessToken(field.ToString().AsSpan().Trim(), result);
                break;
            case FieldResult.TooFewFields:
                _logger.LogDebug("Row skipped: fewer than {Required} columns", columnIndex + 1);
                break;
            default:
                _logger.LogWarning("Row skipped: malformed quoted field");
                break;
        }
    }

    private enum FieldResult
    {
        Found,
        TooFewFields,
        Malformed,
    }

    /// <summary>
    /// Reads the 0-based column <paramref name="columnIndex"/> of one RFC4180 row (quote character <c>"</c>, a doubled quote is a literal quote, no quoted line breaks) into
    /// <paramref name="field"/>. A quote inside an unquoted field is kept literally (the ticker format rules then reject it); text between a closing quote and the next delimiter is malformed.
    /// </summary>
    private static FieldResult TryExtractField(string line, char delimiter, int columnIndex, System.Text.StringBuilder field)
    {
        const char Quote = '"';
        field.Clear();
        int position = 0;
        for (int column = 0; ; column++)
        {
            bool capture = column == columnIndex;
            if (position < line.Length && line[position] == Quote)
            {
                position++;
                bool closed = false;
                while (position < line.Length)
                {
                    char c = line[position];
                    if (c == Quote)
                    {
                        if (position + 1 < line.Length && line[position + 1] == Quote)
                        {
                            if (capture) field.Append(Quote);
                            position += 2;
                            continue;
                        }

                        closed = true;
                        position++;
                        break;
                    }

                    if (capture) field.Append(c);
                    position++;
                }

                if (!closed || (position < line.Length && line[position] != delimiter)) return FieldResult.Malformed;
            }
            else
            {
                int start = position;
                while (position < line.Length && line[position] != delimiter) position++;
                if (capture) field.Append(line, start, position - start);
            }

            if (capture) return FieldResult.Found;
            if (position >= line.Length) return FieldResult.TooFewFields;
            position++; // skip the delimiter
        }
    }

    private void ParseLine(ReadOnlySpan<char> span, HashSet<string> result)
    {
        ReadOnlySpan<char> remaining = span.Trim();

        while (!remaining.IsEmpty)
        {
            int delimiterIndex = remaining.IndexOfAny(Delimiters);
            ReadOnlySpan<char> token;

            if (delimiterIndex == -1)
            {
                token = remaining;
                remaining = ReadOnlySpan<char>.Empty;
            }
            else
            {
                token = remaining.Slice(0, delimiterIndex);
                remaining = remaining.Slice(delimiterIndex + 1).TrimStart(Delimiters);
            }

            if (token.IsEmpty) continue;

            ProcessToken(token, result);
        }
    }

    private void ProcessToken(ReadOnlySpan<char> token, HashSet<string> result)
    {
        if (token.Length > StockAnalyzer.Core.Models.TickerSymbolLimits.ImportMaxLength || token.IsEmpty) return;

        // Use stackalloc for normalization to avoid intermediate string allocations (Rule #11)
        Span<char> normalized = stackalloc char[token.Length];

        // Only ASCII is a symbol character: the canonical form (upper case, '.' to '-') is built by the one definition, which refuses a non-ASCII character before any case mapping
        // (upper-casing first would map U+017F to 'S', and the four-digit code pattern accepts any Unicode digit).
        if (!StockAnalyzer.Core.Models.TickerSymbol.TryCanonicalizeAscii(token, normalized, out _))
        {
            _logger.LogWarning(InvalidTickerSkippedMessage, token.ToString());
            return;
        }

        if (StockAnalyzer.Core.Helpers.TickerHelper.IsFourDigitJapaneseCode(normalized))
        {
            string ticker = string.Concat(normalized, "-T");
            if (result.Add(ticker))
            {
                _logger.LogDebug("Extracted Japanese ticker with -T suffix: {Ticker}", ticker);
            }
        }
        else if (StockAnalyzer.Core.Models.TickerSymbol.IsAcceptedSymbolFormat(normalized, StockAnalyzer.Core.Models.TickerSymbolLimits.ImportMaxLength))
        {
            string ticker = normalized.ToString(); // Single string allocation for HashSet storage
            if (result.Add(ticker))
            {
                _logger.LogDebug("Extracted ticker: {Ticker}", ticker);
            }
        }
        else
        {
            _logger.LogWarning(InvalidTickerSkippedMessage, normalized.ToString());
        }
    }
}
