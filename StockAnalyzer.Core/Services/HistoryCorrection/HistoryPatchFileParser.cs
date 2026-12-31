using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Parses CSV/TSV correction patches strictly under S2.2–S2.4 without ever repairing bad cells
/// or applying a partial subset of a rejected file.
/// </summary>
public sealed class HistoryPatchFileParser
{
    private static readonly Regex PlainAsciiPriceRegex = new(@"^[+-]?[0-9]+([.][0-9]+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public HistoryParsedImportResult ParseFile(string filePath, string activeCanonicalSymbol)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Reject(1, "InvalidFile", "File path is required.");
        }

        string ext = Path.GetExtension(filePath);
        char delimiter;
        if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
        {
            delimiter = ',';
        }
        else if (string.Equals(ext, ".tsv", StringComparison.OrdinalIgnoreCase))
        {
            delimiter = '\t';
        }
        else
        {
            return Reject(1, "UnsupportedExtension", "Only .csv and .tsv patch files are supported.");
        }

        byte[] rawBytes;
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            rawBytes = ReadBoundedBytes(fs, UserSeriesImportLimits.MaxTimeSeriesFileBytes, out bool overflow);
            if (overflow)
            {
                return Reject(1, "FileTooLarge", $"File exceeds maximum allowed {UserSeriesImportLimits.MaxTimeSeriesFileBytes:N0} bytes.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Reject(1, "FileUnreadable", $"Could not read file: {ex.Message}");
        }

        if (rawBytes.Length == 0)
        {
            return Reject(1, "EmptyFile", "File is empty.");
        }

        return ParseBytes(rawBytes, delimiter, activeCanonicalSymbol);
    }

    public HistoryParsedImportResult ParseBytes(byte[] rawBytes, char delimiter, string activeCanonicalSymbol)
    {
        ArgumentNullException.ThrowIfNull(rawBytes);

        if (rawBytes.Length > UserSeriesImportLimits.MaxTimeSeriesFileBytes)
        {
            return Reject(1, "FileTooLarge", $"File exceeds maximum allowed {UserSeriesImportLimits.MaxTimeSeriesFileBytes:N0} bytes.");
        }

        if (delimiter != ',' && delimiter != '\t')
        {
            return Reject(1, "UnsupportedDelimiter", "Delimiter must be comma (,) or tab (\\t).");
        }

        if (!TickerSymbol.TryCanonicalizeNonSynthetic(activeCanonicalSymbol, out string expectedCanonical)
            || !AttestedFileNames.IsPlain(expectedCanonical))
        {
            return Reject(1, "InvalidSymbol", "Active symbol is invalid.");
        }

        if (!UserSeriesTextDecoder.TryDecode(rawBytes, out string text))
        {
            return Reject(1, "InvalidEncoding", "Only UTF-8 and BOM-marked UTF-16 LE/BE text encodings are supported.");
        }

        UserSeriesCsvReadResult csv = UserSeriesCsvReader.Read(text, delimiter);
        if (csv.IsMalformed)
        {
            return Reject(csv.ErrorLine, "MalformedCsv", csv.ErrorDetail ?? "Malformed delimited syntax.");
        }

        if (csv.Records.Count == 0)
        {
            return Reject(1, "EmptyFile", "File contains no records.");
        }

        if (csv.Records.Count == 1)
        {
            return Reject(csv.Records[0].Line, "NoDataRows", "Header-only file contains no data rows.");
        }

        int dataRowCount = csv.Records.Count - 1;
        if (dataRowCount > UserSeriesImportLimits.MaxRowsPerImport)
        {
            return Reject(csv.Records[1].Line, "TooManyRows", $"Row count {dataRowCount:N0} exceeds maximum {UserSeriesImportLimits.MaxRowsPerImport:N0}.");
        }

        UserSeriesCsvRecord headerRecord = csv.Records[0];
        if (!TryParseHeaders(headerRecord, out HeaderMapping? mapping, out string? headerError))
        {
            return Reject(headerRecord.Line, "InvalidHeader", headerError!);
        }

        var errors = new List<HistoryImportError>();
        void AddError(int line, string code, string detail)
        {
            if (errors.Count < UserSeriesImportLimits.MaxReportedRowErrors)
            {
                errors.Add(new HistoryImportError(line, code, detail));
            }
        }

        var seenDates = new Dictionary<DateOnly, int>();
        var parsedPatches = new List<HistoryPatch>(dataRowCount);

        for (int r = 1; r < csv.Records.Count; r++)
        {
            UserSeriesCsvRecord rec = csv.Records[r];
            if (rec.Cells.Count != mapping!.ColumnCount)
            {
                AddError(rec.Line, "InconsistentColumnCount", $"Expected {mapping.ColumnCount} columns, found {rec.Cells.Count}.");
                if (errors.Count >= UserSeriesImportLimits.MaxReportedRowErrors) break;
                continue;
            }

            if (mapping.SymbolIndex is int symIdx)
            {
                string symCell = rec.Cells[symIdx].Trim();
                if (!string.IsNullOrEmpty(symCell))
                {
                    if (!TickerSymbol.TryCanonicalizeNonSynthetic(symCell, out string rowCanonical)
                        || !string.Equals(rowCanonical, expectedCanonical, StringComparison.Ordinal))
                    {
                        AddError(rec.Line, "SymbolMismatch", $"Symbol '{symCell}' does not match active symbol '{expectedCanonical}'.");
                        if (errors.Count >= UserSeriesImportLimits.MaxReportedRowErrors) break;
                        continue;
                    }
                }
            }

            string rawDateCell = rec.Cells[mapping.DateIndex].Trim();
            if (string.IsNullOrEmpty(rawDateCell)
                || UserSeriesCellParser.HasTimePart(rawDateCell)
                || !UserSeriesCellParser.TryParseDate(rawDateCell, out DateTime parsedDt)
                || !UserSeriesCellParser.IsInRange(parsedDt))
            {
                AddError(rec.Line, "InvalidDate", $"Invalid or unsupported date '{rawDateCell}'.");
                if (errors.Count >= UserSeriesImportLimits.MaxReportedRowErrors) break;
                continue;
            }

            var day = DateOnly.FromDateTime(parsedDt);
            if (seenDates.TryGetValue(day, out int firstLine))
            {
                AddError(rec.Line, "DuplicateDate", $"Duplicate date {day:yyyy-MM-dd} (first seen on line {firstLine}, repeated on line {rec.Line}).");
                if (errors.Count >= UserSeriesImportLimits.MaxReportedRowErrors) break;
                continue;
            }
            seenDates[day] = rec.Line;

            HistoryFieldMask mask = HistoryFieldMask.None;
            decimal? open = null, high = null, low = null, close = null;
            long? volume = null;
            string? rawO = null, rawH = null, rawL = null, rawC = null, rawV = null;
            bool rowHadError = false;

            bool TryParsePriceField(int? colIdx, HistoryFieldMask bit, string fieldLabel, out decimal? val, out string? rawText)
            {
                val = null;
                rawText = null;
                if (!colIdx.HasValue) return true;
                string raw = rec.Cells[colIdx.Value].Trim();
                if (string.IsNullOrEmpty(raw)) return true;

                if (!PlainAsciiPriceRegex.IsMatch(raw))
                {
                    AddError(rec.Line, "InvalidNumberFormat", $"{fieldLabel}: invalid ASCII number '{raw}'.");
                    rowHadError = true;
                    return false;
                }

                if (UserSeriesCellParser.TryParsePrice(raw, out decimal parsedPrice) is not null)
                {
                    AddError(rec.Line, "PriceParseOverflow", $"{fieldLabel}: value '{raw}' cannot be represented as exact decimal.");
                    rowHadError = true;
                    return false;
                }

                if (!HistoryBinary32Codec.HasNoLexicalDecimalLoss(raw, parsedPrice))
                {
                    AddError(rec.Line, "PrecisionLoss", $"{fieldLabel}: lexical-to-decimal precision loss on '{raw}'.");
                    rowHadError = true;
                    return false;
                }

                if (!HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(parsedPrice, out _, out _, out string? b32Err))
                {
                    AddError(rec.Line, "Binary32RangeError", $"{fieldLabel}: {b32Err}");
                    rowHadError = true;
                    return false;
                }

                mask |= bit;
                val = parsedPrice;
                rawText = raw;
                return true;
            }

            TryParsePriceField(mapping.OpenIndex, HistoryFieldMask.Open, "Open", out open, out rawO);
            TryParsePriceField(mapping.HighIndex, HistoryFieldMask.High, "High", out high, out rawH);
            TryParsePriceField(mapping.LowIndex, HistoryFieldMask.Low, "Low", out low, out rawL);
            TryParsePriceField(mapping.CloseIndex, HistoryFieldMask.Close, "Close", out close, out rawC);

            if (mapping.VolumeIndex is int vIdx)
            {
                string rawVol = rec.Cells[vIdx].Trim();
                if (!string.IsNullOrEmpty(rawVol))
                {
                    if (!UserSeriesCellParser.TryParseVolume(rawVol, out long parsedVol) || parsedVol < 0)
                    {
                        AddError(rec.Line, "InvalidVolume", $"Volume: invalid integer volume '{rawVol}'.");
                        rowHadError = true;
                    }
                    else
                    {
                        mask |= HistoryFieldMask.Volume;
                        volume = parsedVol;
                        rawV = rawVol;
                    }
                }
            }

            if (rowHadError)
            {
                if (errors.Count >= UserSeriesImportLimits.MaxReportedRowErrors) break;
                continue;
            }

            if (mask == HistoryFieldMask.None)
            {
                AddError(rec.Line, "NoFieldsSupplied", "At least one OHLCV value must be supplied per data row.");
                if (errors.Count >= UserSeriesImportLimits.MaxReportedRowErrors) break;
                continue;
            }

            parsedPatches.Add(new HistoryPatch(
                day,
                mask,
                open,
                high,
                low,
                close,
                volume,
                HistoryPatchOrigin.FileImport,
                rec.Line,
                rawO,
                rawH,
                rawL,
                rawC,
                rawV));
        }

        if (errors.Count > 0)
        {
            return new HistoryParsedImportResult(false, Array.Empty<HistoryPatch>(), mapping.IgnoredExtraColumns, errors);
        }

        return new HistoryParsedImportResult(
            true,
            parsedPatches.OrderBy(p => p.Day).ToArray(),
            mapping.IgnoredExtraColumns,
            Array.Empty<HistoryImportError>());
    }

    private static byte[] ReadBoundedBytes(Stream stream, long maxBytes, out bool exceededLimit)
    {
        exceededLimit = false;
        using var ms = new MemoryStream();
        byte[] buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            int toRead = (int)Math.Min(buffer.Length, (maxBytes - total) + 1L);
            int read = stream.Read(buffer, 0, toRead);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                exceededLimit = true;
                return Array.Empty<byte>();
            }
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static bool TryParseHeaders(UserSeriesCsvRecord header, out HeaderMapping? mapping, out string? error)
    {
        mapping = null;
        if (header.Cells.Count == 0)
        {
            error = "Header row is empty.";
            return false;
        }

        int? dateIdx = null, openIdx = null, highIdx = null, lowIdx = null, closeIdx = null, volIdx = null, symIdx = null;
        var seenNormalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ignoredExtras = new List<string>();

        for (int i = 0; i < header.Cells.Count; i++)
        {
            string h = header.Cells[i].Trim();
            if (string.IsNullOrEmpty(h))
            {
                error = $"Header column at position {i + 1} is empty.";
                return false;
            }

            string key = NormalizeAlias(h);
            if (!seenNormalized.Add(key))
            {
                error = $"Duplicate or colliding header column '{h}'.";
                return false;
            }

            switch (key)
            {
                case "date": dateIdx = i; break;
                case "open": openIdx = i; break;
                case "high": highIdx = i; break;
                case "low": lowIdx = i; break;
                case "close": closeIdx = i; break;
                case "volume": volIdx = i; break;
                case "symbol": symIdx = i; break;
                default:
                    ignoredExtras.Add(h);
                    break;
            }
        }

        if (!dateIdx.HasValue)
        {
            error = "Header must include a Date column.";
            return false;
        }

        if (!openIdx.HasValue && !highIdx.HasValue && !lowIdx.HasValue && !closeIdx.HasValue && !volIdx.HasValue)
        {
            error = "Header must include at least one OHLCV column (Open/O, High/H, Low/L, Close/C, Volume/V).";
            return false;
        }

        error = null;
        mapping = new HeaderMapping(header.Cells.Count, dateIdx.Value, openIdx, highIdx, lowIdx, closeIdx, volIdx, symIdx, ignoredExtras);
        return true;
    }

    private static string NormalizeAlias(string trimmedHeader) => trimmedHeader.ToUpperInvariant() switch
    {
        "DATE" => "date",
        "OPEN" or "O" => "open",
        "HIGH" or "H" => "high",
        "LOW" or "L" => "low",
        "CLOSE" or "C" => "close",
        "VOLUME" or "V" => "volume",
        "SYMBOL" or "TICKER" => "symbol",
        _ => "extra:" + trimmedHeader.ToUpperInvariant(),
    };

    private static HistoryParsedImportResult Reject(int line, string code, string detail) =>
        new(false, Array.Empty<HistoryPatch>(), Array.Empty<string>(), new[] { new HistoryImportError(line, code, detail) });

    private sealed record HeaderMapping(
        int ColumnCount,
        int DateIndex,
        int? OpenIndex,
        int? HighIndex,
        int? LowIndex,
        int? CloseIndex,
        int? VolumeIndex,
        int? SymbolIndex,
        IReadOnlyList<string> IgnoredExtraColumns);
}
