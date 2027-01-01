using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Services;

/// <summary>Failure classification returned by <see cref="IDslWorkbenchFileService.ImportArraysAsync"/>.</summary>
public enum DslWorkbenchImportFailureKind : byte
{
    None = 0,
    FileNotFound,
    ExceededPreCheckLimit,
    UnsupportedExtension,
    Cancelled,
    InvalidDataOrIo,
}

/// <summary>Result of importing array variables for the local DSL Workbench.</summary>
public sealed record DslWorkbenchImportResult(
    bool Succeeded,
    DslWorkbenchImportFailureKind FailureKind,
    Dictionary<string, decimal[]>? Arrays,
    long ActualFileBytes,
    string ErrorDetail)
{
    public static DslWorkbenchImportResult Ok(Dictionary<string, decimal[]> arrays)
        => new(true, DslWorkbenchImportFailureKind.None, arrays, 0L, string.Empty);

    public static DslWorkbenchImportResult Fail(
        DslWorkbenchImportFailureKind kind,
        string errorDetail = "",
        long actualFileBytes = 0L)
        => new(false, kind, null, actualFileBytes, errorDetail);
}

/// <summary>Immutable snapshot of an evaluated DSL expression row for atomic file export.</summary>
public sealed record DslWorkbenchExportRow(
    string Name,
    string ExpressionText,
    bool HasEvaluated,
    bool IsOk,
    bool IsArrayResult,
    decimal ScalarValue,
    IReadOnlyList<decimal>? ArrayValues,
    string StatusText,
    string ResultText);

/// <summary>
/// Handles working-memory-guarded array variable import and atomic result export for the local DSL Workbench.
/// </summary>
public interface IDslWorkbenchFileService
{
    /// <summary>
    /// Validates working-memory byte limits and parses array variables from a supported local file.
    /// The import formats are declared in <see cref="DslWorkbenchFileService.SupportedImportExtensions"/>.
    /// </summary>
    Task<DslWorkbenchImportResult> ImportArraysAsync(
        string filePath,
        long maxImportBytes,
        CalculatorLimits limits,
        IReadOnlyDictionary<string, int> existingElementCounts,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically exports evaluated expression rows via <see cref="AtomicFileWriter"/> to LF UTF-8 CSV or indented JSON.
    /// </summary>
    Task ExportResultsAsync(
        string filePath,
        IReadOnlyList<DslWorkbenchExportRow> rows,
        DslExpansionMode expansionMode,
        CancellationToken cancellationToken = default);

    /// <summary>JSON-only export preserving the Effective-Date PIT evidence and availability warning.</summary>
    Task ExportEffectiveDateResultsAsync(
        string filePath,
        IReadOnlyList<DslWorkbenchExportRow> rows,
        DslExpansionMode expansionMode,
        IReadOnlyList<DslEffectiveDateBindingMetadata> effectiveDateMetadata,
        CancellationToken cancellationToken = default);
}

/// <summary>Default implementation of <see cref="IDslWorkbenchFileService"/>.</summary>
public sealed class DslWorkbenchFileService : IDslWorkbenchFileService
{
    private const int StreamBufferSize = 65_536;
    private const long Utf8NewlineEstimateBytes = 2L;

    private enum ImportParserFamily : byte { Csv, Json }

    private static readonly ImmutableArray<(string Extension, ImportParserFamily Parser)> ImportFormats =
    [
        (".csv", ImportParserFamily.Csv),
        (".txt", ImportParserFamily.Csv),
        (".json", ImportParserFamily.Json),
    ];

    /// <summary>Supported array-import extensions in display order; this is not an export allowlist.</summary>
    public static ImmutableArray<string> SupportedImportExtensions { get; } =
        ImportFormats.Select(static format => format.Extension).ToImmutableArray();

    private static bool TryResolveImportParser(string extension, out ImportParserFamily parser)
    {
        foreach (var format in ImportFormats)
        {
            if (string.Equals(extension, format.Extension, StringComparison.OrdinalIgnoreCase))
            {
                parser = format.Parser;
                return true;
            }
        }

        parser = default;
        return false;
    }

    /// <summary>Shared strict finite decimal parser used by DSL scalar/array inputs.</summary>
    public static bool TryParseStrictDecimal(string? text, out decimal value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0m;
            return false;
        }

        return decimal.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <inheritdoc />
    public async Task<DslWorkbenchImportResult> ImportArraysAsync(
        string filePath,
        long maxImportBytes,
        CalculatorLimits limits,
        IReadOnlyDictionary<string, int> existingElementCounts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(existingElementCounts);

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return DslWorkbenchImportResult.Fail(DslWorkbenchImportFailureKind.FileNotFound);
        }

        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length > maxImportBytes)
        {
            return DslWorkbenchImportResult.Fail(
                DslWorkbenchImportFailureKind.ExceededPreCheckLimit,
                actualFileBytes: fileInfo.Length);
        }

        string ext = Path.GetExtension(filePath);
        if (!TryResolveImportParser(ext, out var parser))
        {
            return DslWorkbenchImportResult.Fail(DslWorkbenchImportFailureKind.UnsupportedExtension, ext.ToLowerInvariant());
        }

        var remainingCounts = new Dictionary<string, int>(existingElementCounts, StringComparer.Ordinal);
        try
        {
            Dictionary<string, decimal[]> parsed = parser switch
            {
                ImportParserFamily.Json => await ImportJsonArraysInternalAsync(filePath, maxImportBytes, limits, remainingCounts, cancellationToken).ConfigureAwait(false),
                ImportParserFamily.Csv => await ImportCsvArraysInternalAsync(filePath, maxImportBytes, limits, remainingCounts, cancellationToken).ConfigureAwait(false),
                _ => throw new InvalidOperationException("Unrecognized DSL Workbench import parser."),
            };

            return DslWorkbenchImportResult.Ok(parsed);
        }
        catch (OperationCanceledException)
        {
            return DslWorkbenchImportResult.Fail(DslWorkbenchImportFailureKind.Cancelled);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            return DslWorkbenchImportResult.Fail(DslWorkbenchImportFailureKind.InvalidDataOrIo, ex.Message);
        }
    }

    /// <inheritdoc />
    public Task ExportResultsAsync(
        string filePath,
        IReadOnlyList<DslWorkbenchExportRow> rows,
        DslExpansionMode expansionMode,
        CancellationToken cancellationToken = default) =>
        ExportCoreAsync(filePath, rows, expansionMode, null, cancellationToken);

    /// <inheritdoc />
    public Task ExportEffectiveDateResultsAsync(
        string filePath,
        IReadOnlyList<DslWorkbenchExportRow> rows,
        DslExpansionMode expansionMode,
        IReadOnlyList<DslEffectiveDateBindingMetadata> effectiveDateMetadata,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(effectiveDateMetadata);
        if (!string.Equals(Path.GetExtension(filePath), ".json", StringComparison.OrdinalIgnoreCase) || effectiveDateMetadata.Count == 0)
        {
            throw new ArgumentException("Effective-Date PIT export requires a JSON file and binding metadata.");
        }

        return ExportCoreAsync(filePath, rows, expansionMode, effectiveDateMetadata, cancellationToken);
    }

    private static async Task ExportCoreAsync(
        string filePath,
        IReadOnlyList<DslWorkbenchExportRow> rows,
        DslExpansionMode expansionMode,
        IReadOnlyList<DslEffectiveDateBindingMetadata>? effectiveDateMetadata,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Output file path must not be empty.", nameof(filePath));
        }

        ArgumentNullException.ThrowIfNull(rows);

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".csv")
        {
            await AtomicFileWriter.WriteStreamAsync(
                filePath,
                async (stream, ct) =>
                {
                    await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), StreamBufferSize, leaveOpen: true)
                    {
                        NewLine = "\n",
                    };
                    await writer.WriteLineAsync("Name,Status,Type,IndexOrLength,Value").ConfigureAwait(false);
                    foreach (DslWorkbenchExportRow row in rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!row.HasEvaluated)
                        {
                            await writer.WriteLineAsync($"{EscapeCsv(row.Name)},NotEvaluated,None,0,").ConfigureAwait(false);
                            continue;
                        }

                        if (!row.IsOk)
                        {
                            await writer.WriteLineAsync($"{EscapeCsv(row.Name)},{EscapeCsv(row.StatusText)},Error,0,{EscapeCsv(row.ResultText)}").ConfigureAwait(false);
                            continue;
                        }

                        if (!row.IsArrayResult)
                        {
                            await writer.WriteLineAsync($"{EscapeCsv(row.Name)},OK,Scalar,1,{row.ScalarValue.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
                            continue;
                        }

                        IReadOnlyList<decimal> vals = row.ArrayValues ?? Array.Empty<decimal>();
                        for (int i = 0; i < vals.Count; i++)
                        {
                            await writer.WriteLineAsync($"{EscapeCsv(row.Name)},OK,Array,{i},{vals[i].ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
                        }
                    }

                    await writer.FlushAsync(ct).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await AtomicFileWriter.WriteStreamAsync(
            filePath,
            async (stream, ct) =>
            {
                await using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
                writer.WriteStartObject();
                writer.WriteString("expansionMode", expansionMode.ToString());
                if (effectiveDateMetadata is not null)
                {
                    WriteEffectiveDateMetadata(writer, effectiveDateMetadata, ct);
                }

                writer.WriteStartArray("results");
                foreach (DslWorkbenchExportRow row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.WriteStartObject();
                    writer.WriteString("name", row.Name);
                    writer.WriteString("expression", row.ExpressionText);
                    writer.WriteBoolean("isOk", row.IsOk);
                    if (!row.HasEvaluated)
                    {
                        writer.WriteString("status", "NotEvaluated");
                    }
                    else if (!row.IsOk)
                    {
                        writer.WriteString("errorCode", row.StatusText);
                        writer.WriteString("errorMessage", row.ResultText);
                    }
                    else if (!row.IsArrayResult)
                    {
                        writer.WriteNumber("scalarValue", row.ScalarValue);
                    }
                    else
                    {
                        writer.WriteStartArray("arrayValues");
                        if (row.ArrayValues is not null)
                        {
                            foreach (decimal v in row.ArrayValues)
                            {
                                writer.WriteNumberValue(v);
                            }
                        }

                        writer.WriteEndArray();
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                await writer.FlushAsync(ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static void WriteEffectiveDateMetadata(
        Utf8JsonWriter writer,
        IReadOnlyList<DslEffectiveDateBindingMetadata> bindings,
        CancellationToken cancellationToken)
    {
        writer.WriteStartObject("effectiveDatePit");
        writer.WriteString("classification", DslEffectiveDateBindingMetadata.Classification);
        writer.WriteString("availabilityCaveat", DslEffectiveDateBindingMetadata.AvailabilityCaveat);
        writer.WriteStartArray("bindings");
        foreach (DslEffectiveDateBindingMetadata item in bindings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            writer.WriteString("variableName", item.VariableName);
            writer.WriteString("dataset", item.DatasetName);
            writer.WriteString("field", item.FieldName);
            writer.WriteString("symbol", item.CanonicalSymbol);
            writer.WriteNumber("value", item.NumericValue);
            writer.WriteString("unitOrCurrency", item.UnitOrCurrency);
            writer.WriteString("requestedEffectiveDate", item.RequestedEffectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (item.SelectedEffectiveDate is { } date)
            {
                writer.WriteString("selectedEffectiveDate", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
            else
            {
                writer.WriteNull("selectedEffectiveDate");
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static async Task<Dictionary<string, decimal[]>> ImportCsvArraysInternalAsync(
        string filePath,
        long maxImportBytes,
        CalculatorLimits limits,
        Dictionary<string, int> existingElementCounts,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, StreamBufferSize, useAsync: true);
        if (stream.Length > maxImportBytes)
        {
            throw new InvalidDataException($"File size ({stream.Length:N0} bytes) exceeds working memory limit ({maxImportBytes:N0} bytes).");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        string[]? columnNames = null;
        List<decimal>[]? columns = null;
        long cumulativeElements = existingElementCounts.Values.Sum(static c => (long)c);
        await foreach (var (lineNumber, rawCells) in ReadCsvRecordsAsync(reader, maxImportBytes, cancellationToken).ConfigureAwait(false))
        {
            if (columnNames is null)
            {
                if (LooksLikeHeaderRow(rawCells))
                {
                    columnNames = new string[rawCells.Length];
                    var seenHeaders = new HashSet<string>(StringComparer.Ordinal);
                    columns = new List<decimal>[rawCells.Length];
                    for (int c = 0; c < rawCells.Length; c++)
                    {
                        string hdr = rawCells[c].Trim();
                        if (!ExpressionCalculator.TryValidateDeclaredIdentifier(hdr, allowFunctionNameVariables: false, out _))
                        {
                            throw new InvalidDataException($"Line {lineNumber}, column {c + 1}: invalid column identifier '{hdr}'.");
                        }

                        if (!seenHeaders.Add(hdr))
                        {
                            throw new InvalidDataException($"Line {lineNumber}, column {c + 1}: duplicate column name '{hdr}'.");
                        }

                        columnNames[c] = hdr;
                        columns[c] = new List<decimal>();
                        if (existingElementCounts.Remove(hdr, out int replacedCount))
                        {
                            cumulativeElements -= replacedCount;
                        }
                    }

                    continue;
                }

                columnNames = BuildDefaultCsvColumnNames(filePath, rawCells.Length);
                columns = new List<decimal>[rawCells.Length];
                for (int c = 0; c < rawCells.Length; c++)
                {
                    columns[c] = new List<decimal>();
                    if (existingElementCounts.Remove(columnNames[c], out int replacedCount))
                    {
                        cumulativeElements -= replacedCount;
                    }
                }
            }

            if (rawCells.Length != columnNames.Length)
            {
                throw new InvalidDataException($"Line {lineNumber}, column {Math.Min(rawCells.Length, columnNames.Length) + 1}: expected {columnNames.Length} column(s), found {rawCells.Length}.");
            }

            for (int c = 0; c < rawCells.Length; c++)
            {
                string raw = rawCells[c].Trim();
                if (!TryParseStrictDecimal(raw, out decimal parsedVal))
                {
                    throw new InvalidDataException($"Line {lineNumber}, column {c + 1} ('{columnNames[c]}', token '{raw}'): invalid finite decimal value.");
                }

                List<decimal> colList = columns![c];
                if (colList.Count + 1 > limits.MaxArrayLength)
                {
                    throw new InvalidDataException($"Line {lineNumber}, column {c + 1} ('{columnNames[c]}'): array length exceeds MaxArrayLength ({limits.MaxArrayLength:N0}).");
                }

                cumulativeElements++;
                if (cumulativeElements > limits.MaxArenaElements)
                {
                    throw new InvalidDataException($"Line {lineNumber}, column {c + 1} ('{columnNames[c]}'): total imported elements exceed MaxArenaElements ({limits.MaxArenaElements:N0}).");
                }

                colList.Add(parsedVal);
            }
        }

        if (columnNames is null || columns is null)
        {
            throw new InvalidDataException("CSV file contains no data.");
        }

        var result = new Dictionary<string, decimal[]>(columnNames.Length, StringComparer.Ordinal);
        for (int c = 0; c < columnNames.Length; c++)
        {
            result[columnNames[c]] = columns[c].ToArray();
        }

        return result;
    }

    private enum CsvState : byte { Start, Bare, Quoted, Closed }

    // ReadLineAsync consumes CR, CRLF or LF. Only a boundary inside a quoted field becomes data.
    internal static async IAsyncEnumerable<(int StartLine, string[] Cells)> ReadCsvRecordsAsync(
        StreamReader reader, long maxImportBytes, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        int physicalLine = 0, openingLine = 0, startLine = 1;
        long readBytesEstimate = 0;
        bool sawRecord = false, wasQuoted = false;
        var cells = new List<string>();
        var cell = new StringBuilder();
        CsvState state = CsvState.Start;

        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            physicalLine++;
            readBytesEstimate += Encoding.UTF8.GetByteCount(line) + Utf8NewlineEstimateBytes;
            if (readBytesEstimate > maxImportBytes)
                throw new InvalidDataException($"Line {physicalLine}: file byte stream exceeded working memory limit ({maxImportBytes:N0} bytes).");

            if (state == CsvState.Quoted) cell.Append('\n');
            foreach (char ch in line)
            {
                if (ch == '"')
                {
                    switch (state)
                    {
                        case CsvState.Start:
                            state = CsvState.Quoted;
                            wasQuoted = true;
                            openingLine = physicalLine;
                            break;
                        case CsvState.Quoted:
                            state = CsvState.Closed;
                            break;
                        case CsvState.Closed:
                            cell.Append('"');
                            state = CsvState.Quoted;
                            break;
                        default:
                            throw new InvalidDataException($"Line {physicalLine}, column {cells.Count + 1}: quote inside an unquoted field.");
                    }
                }
                else if (ch == ',' && state != CsvState.Quoted)
                {
                    cells.Add(cell.ToString());
                    cell.Clear();
                    state = CsvState.Start;
                }
                else
                {
                    if (state == CsvState.Closed)
                        throw new InvalidDataException($"Line {physicalLine}, column {cells.Count + 1}: text after a closing quote.");
                    cell.Append(ch);
                    if (state == CsvState.Start) state = CsvState.Bare;
                }
            }

            if (state == CsvState.Quoted) continue;
            cells.Add(cell.ToString());
            if (!wasQuoted && cells.Count == 1 && string.IsNullOrWhiteSpace(cells[0]))
            {
                if (sawRecord)
                    throw new InvalidDataException($"Line {startLine}, column 1: empty row is not a valid finite decimal.");
            }
            else
            {
                sawRecord = true;
                yield return (startLine, cells.ToArray());
            }

            cells = new List<string>();
            cell = new StringBuilder();
            state = CsvState.Start;
            wasQuoted = false;
            startLine = physicalLine + 1;
        }

        if (state == CsvState.Quoted)
            throw new InvalidDataException($"Line {openingLine}, column {cells.Count + 1}: unterminated quoted field.");
    }

    private static async Task<Dictionary<string, decimal[]>> ImportJsonArraysInternalAsync(
        string filePath,
        long maxImportBytes,
        CalculatorLimits limits,
        Dictionary<string, int> existingElementCounts,
        CancellationToken cancellationToken)
    {
        byte[] bytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
        if (bytes.LongLength > maxImportBytes)
        {
            throw new InvalidDataException($"File size ({bytes.LongLength:N0} bytes) exceeds working memory limit ({maxImportBytes:N0} bytes).");
        }

        return ParseJsonArraysStrict(bytes, filePath, limits, existingElementCounts);
    }

    private static Dictionary<string, decimal[]> ParseJsonArraysStrict(
        byte[] utf8Bytes,
        string filePath,
        CalculatorLimits limits,
        Dictionary<string, int> existingElementCounts)
    {
        var reader = new Utf8JsonReader(utf8Bytes, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        });

        if (!reader.Read())
        {
            throw new InvalidDataException("Line 1: JSON file is empty.");
        }

        var result = new Dictionary<string, decimal[]>(StringComparer.Ordinal);
        long cumulativeElements = existingElementCounts.Values.Sum(static c => (long)c);

        if (reader.TokenType == JsonTokenType.StartArray)
        {
            string fallbackName = BuildDefaultCsvColumnNames(filePath, 1)[0];
            if (existingElementCounts.Remove(fallbackName, out int replacedCount))
            {
                cumulativeElements -= replacedCount;
            }

            decimal[] arr = ReadJsonDecimalArray(ref reader, utf8Bytes, fallbackName, limits, ref cumulativeElements);
            result[fallbackName] = arr;
            return result;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            int line = ComputeLineNumber(utf8Bytes, reader.TokenStartIndex);
            throw new InvalidDataException($"Line {line}: expected JSON object or array at root.");
        }

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            string propName = reader.GetString() ?? string.Empty;
            int propLine = ComputeLineNumber(utf8Bytes, reader.TokenStartIndex);
            if (!reader.Read())
            {
                throw new InvalidDataException($"Line {propLine}: unexpected end of JSON after property '{propName}'.");
            }

            if (string.Equals(propName, "arrayVariables", StringComparison.Ordinal) &&
                reader.TokenType == JsonTokenType.StartObject)
            {
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName) continue;
                    string innerName = reader.GetString() ?? string.Empty;
                    int innerLine = ComputeLineNumber(utf8Bytes, reader.TokenStartIndex);
                    if (!reader.Read())
                    {
                        throw new InvalidDataException($"Line {innerLine}: unexpected end of JSON after '{innerName}'.");
                    }

                    ValidateImportedVariableName(innerName, innerLine);
                    if (existingElementCounts.Remove(innerName, out int replacedInner))
                    {
                        cumulativeElements -= replacedInner;
                    }

                    decimal[] arr = ReadJsonDecimalArray(ref reader, utf8Bytes, innerName, limits, ref cumulativeElements);
                    result[innerName] = arr;
                }

                continue;
            }

            if (reader.TokenType == JsonTokenType.StartArray)
            {
                ValidateImportedVariableName(propName, propLine);
                if (existingElementCounts.Remove(propName, out int replacedProp))
                {
                    cumulativeElements -= replacedProp;
                }

                decimal[] arr = ReadJsonDecimalArray(ref reader, utf8Bytes, propName, limits, ref cumulativeElements);
                result[propName] = arr;
            }
            else
            {
                int valLine = ComputeLineNumber(utf8Bytes, reader.TokenStartIndex);
                string tokenText = Encoding.UTF8.GetString(reader.ValueSpan);
                throw new InvalidDataException($"Line {valLine}, variable '{propName}' (token '{tokenText}'): expected JSON numeric array.");
            }
        }

        if (result.Count == 0)
        {
            throw new InvalidDataException("Line 1: JSON contained no array variables.");
        }

        return result;
    }

    private static void ValidateImportedVariableName(string name, int lineNumber)
    {
        if (!ExpressionCalculator.TryValidateDeclaredIdentifier(name, allowFunctionNameVariables: false, out _))
        {
            throw new InvalidDataException($"Line {lineNumber}: invalid variable identifier '{name}'.");
        }
    }

    private static decimal[] ReadJsonDecimalArray(
        ref Utf8JsonReader reader,
        byte[] utf8Bytes,
        string variableName,
        CalculatorLimits limits,
        ref long cumulativeElements)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            int line = ComputeLineNumber(utf8Bytes, reader.TokenStartIndex);
            throw new InvalidDataException($"Line {line}, variable '{variableName}': expected '[' to begin numeric array.");
        }

        var values = new List<decimal>();
        int elementIndex = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                return values.ToArray();
            }

            elementIndex++;
            int elemLine = ComputeLineNumber(utf8Bytes, reader.TokenStartIndex);
            string rawToken = reader.ValueSpan.Length > 0
                ? Encoding.UTF8.GetString(reader.ValueSpan)
                : reader.TokenType.ToString();

            if (reader.TokenType != JsonTokenType.Number || !TryParseStrictDecimal(rawToken, out decimal val))
            {
                throw new InvalidDataException($"Line {elemLine}, column/index {elementIndex} ('{variableName}', token '{rawToken}'): invalid finite decimal value.");
            }

            if (values.Count + 1 > limits.MaxArrayLength)
            {
                throw new InvalidDataException($"Line {elemLine}, index {elementIndex} ('{variableName}'): array length exceeds MaxArrayLength ({limits.MaxArrayLength:N0}).");
            }

            cumulativeElements++;
            if (cumulativeElements > limits.MaxArenaElements)
            {
                throw new InvalidDataException($"Line {elemLine}, index {elementIndex} ('{variableName}'): total imported elements exceed MaxArenaElements ({limits.MaxArenaElements:N0}).");
            }

            values.Add(val);
        }

        throw new InvalidDataException($"Variable '{variableName}': unterminated JSON array.");
    }

    private static int ComputeLineNumber(byte[] utf8Bytes, long tokenStartByteIndex)
    {
        int len = (int)Math.Clamp(tokenStartByteIndex, 0L, utf8Bytes.LongLength);
        int line = 1;
        for (int i = 0; i < len; i++)
        {
            if (utf8Bytes[i] == (byte)'\n')
            {
                line++;
            }
        }

        return line;
    }

    private static bool LooksLikeHeaderRow(string[] rawCells)
    {
        if (rawCells.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < rawCells.Length; i++)
        {
            string token = rawCells[i].Trim();
            if (string.IsNullOrEmpty(token))
            {
                return false;
            }

            if (IsNonFiniteTokenName(token) || decimal.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                return false;
            }

            if (!ExpressionCalculator.TryValidateDeclaredIdentifier(token, allowFunctionNameVariables: false, out _))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNonFiniteTokenName(string token)
    {
        return string.Equals(token, "nan", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "inf", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "infinity", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "null", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "false", StringComparison.OrdinalIgnoreCase);
    }

    private static string[] BuildDefaultCsvColumnNames(string filePath, int columnCount)
    {
        var names = new string[columnCount];
        if (columnCount == 1)
        {
            string stem = Path.GetFileNameWithoutExtension(filePath);
            if (!string.IsNullOrEmpty(stem))
            {
                var sb = new StringBuilder(stem.Length);
                for (int i = 0; i < stem.Length && sb.Length < ExpressionCalculator.MaxIdentifierLength; i++)
                {
                    char ch = stem[i];
                    if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || ch == '_' || (sb.Length > 0 && ch >= '0' && ch <= '9'))
                    {
                        sb.Append(ch);
                    }
                    else if (sb.Length > 0)
                    {
                        sb.Append('_');
                    }
                }

                string candidate = sb.ToString();
                if (ExpressionCalculator.TryValidateDeclaredIdentifier(candidate, allowFunctionNameVariables: false, out _))
                {
                    names[0] = candidate;
                    return names;
                }
            }
        }

        for (int i = 0; i < columnCount; i++)
        {
            names[i] = $"col_{i + 1}";
        }

        return names;
    }

    private static string EscapeCsv(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (text.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            return text;
        }

        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
