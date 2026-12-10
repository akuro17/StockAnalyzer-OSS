using System.Text.Json;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>
/// Reads the time-series file and the metadata file of a user series (see <see cref="IUserSeriesImportParser"/>).
/// Prices are <see cref="decimal"/> from the first character (a JSON number goes from its raw text to a decimal, never through a double).
/// </summary>
public sealed class UserSeriesImportParser : IUserSeriesImportParser
{
    internal const char TabDelimiter = '\t';
    internal const char CommaDelimiter = ',';
    private const int FixedColumnsWithoutVolume = 5;
    private const int FixedColumnsWithVolume = 6;
    // A top row with this many plain numbers holds the four prices of a bar, so it is data and not column names.
    private const int PriceCellsOfADataRow = 4;
    private const int MetadataColumnCount = 2;
    private const string MetadataHeaderField = "field";
    private const string MetadataHeaderValue = "value";

    private enum Field { Date, Open, High, Low, Close, Volume }

    private static readonly Field[] RequiredFields = { Field.Date, Field.Open, Field.High, Field.Low, Field.Close };

    // Compared after lower-casing and removing spaces, underscores and hyphens.
    private static readonly Dictionary<string, Field> Aliases = new()
    {
        ["date"] = Field.Date, ["timestamp"] = Field.Date, ["datetime"] = Field.Date, ["time"] = Field.Date, ["day"] = Field.Date,
        ["open"] = Field.Open, ["o"] = Field.Open,
        ["high"] = Field.High, ["h"] = Field.High,
        ["low"] = Field.Low, ["l"] = Field.Low,
        ["close"] = Field.Close, ["c"] = Field.Close, ["last"] = Field.Close,
        ["volume"] = Field.Volume, ["vol"] = Field.Volume, ["v"] = Field.Volume,
    };

    // Known columns of vendor files that carry no field of the series; they are ignored without being counted as unknown.
    private static readonly HashSet<string> IgnoredAliases = new() { "adjclose", "adjustedclose", "dividends", "stocksplits", "splits" };

    private static readonly string[] MetadataFields =
    {
        nameof(UserSeriesMetadataInput.ShortName), nameof(UserSeriesMetadataInput.LongName), nameof(UserSeriesMetadataInput.Region),
        nameof(UserSeriesMetadataInput.Sector), nameof(UserSeriesMetadataInput.Industry), nameof(UserSeriesMetadataInput.Currency),
        nameof(UserSeriesMetadataInput.Tag), nameof(UserSeriesMetadataInput.Notes), nameof(UserSeriesMetadataInput.Reminder),
    };

    public UserSeriesFileFormat? DetectFormat(string fileName)
    {
        return Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant() switch
        {
            ".csv" => UserSeriesFileFormat.Csv,
            ".tsv" or ".txt" => UserSeriesFileFormat.Tsv,
            ".json" => UserSeriesFileFormat.Json,
            _ => null,
        };
    }

    public async Task<UserSeriesParseResult> ParseFileAsync(string path, UserSeriesParseOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        UserSeriesFileFormat? format = options.Format ?? DetectFormat(path);
        if (format is null)
        {
            return Rejected(null, UserSeriesErrorCode.FormatUnknown, "The extension is not .csv, .tsv, .txt or .json; choose the format.");
        }

        if (new FileInfo(path).Length > UserSeriesImportLimits.MaxTimeSeriesFileBytes)
        {
            return Rejected(format, UserSeriesErrorCode.ImportSizeExceeded, $"The file is larger than {UserSeriesImportLimits.MaxTimeSeriesFileBytes} bytes.");
        }

        byte[] content = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Parse(content, options with { Format = format });
    }

    public UserSeriesParseResult Parse(ReadOnlyMemory<byte> content, UserSeriesParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Format is not { } format)
        {
            return Rejected(null, UserSeriesErrorCode.FormatUnknown, "The format of the file is not given.");
        }

        if (content.Length > UserSeriesImportLimits.MaxTimeSeriesFileBytes)
        {
            return Rejected(format, UserSeriesErrorCode.ImportSizeExceeded, $"The file is larger than {UserSeriesImportLimits.MaxTimeSeriesFileBytes} bytes.");
        }

        if (!UserSeriesTextDecoder.TryDecode(content.Span, out string text))
        {
            return Rejected(format, UserSeriesErrorCode.EncodingInvalid, "The file is not UTF-8 or UTF-16 with a byte order mark; save it as UTF-8.");
        }

        return format == UserSeriesFileFormat.Json
            ? ParseJson(text, options)
            : ParseDelimited(text, format, options);
    }

    // ---- delimited files --------------------------------------------------------------------------------------------------------------

    private static UserSeriesParseResult ParseDelimited(string text, UserSeriesFileFormat format, UserSeriesParseOptions options)
    {
        var sink = new ErrorSink();
        UserSeriesCsvReadResult read = UserSeriesCsvReader.Read(text, format == UserSeriesFileFormat.Tsv ? TabDelimiter : CommaDelimiter);
        if (read.IsMalformed)
        {
            sink.AddFile(read.ErrorLine, UserSeriesErrorCode.CsvMalformed, $"Line {read.ErrorLine}: {read.ErrorDetail}.");
            return sink.ToResult(format, false, Array.Empty<string>(), null, 0, 0, 0, 0, Array.Empty<CandleData>(), options.InvalidRowPolicy);
        }

        IReadOnlyList<UserSeriesCsvRecord> records = read.Records;
        if (records.Count == 0)
        {
            sink.AddFile(0, UserSeriesErrorCode.NoValidRows, "The file holds no rows.");
            return sink.ToResult(format, false, Array.Empty<string>(), null, 0, 0, 0, 0, Array.Empty<CandleData>(), options.InvalidRowPolicy);
        }

        UserSeriesCsvRecord first = records[0];
        bool hasHeader = options.HasHeader ?? IsHeaderRow(first.Cells);
        int columnCount = first.Cells.Count;
        string[] headers = hasHeader ? first.Cells.Select(static cell => cell.Trim()).ToArray() : Array.Empty<string>();
        IReadOnlyList<int> emptyColumns = FindEmptyColumns(records, columnCount);

        DateTime? provisionalStart = options.ProvisionalStartDate;
        bool generated = provisionalStart.HasValue;
        UserSeriesColumnMapping? mapping = options.Mapping is { } chosen
            ? ValidateChosenMapping(chosen, columnCount, sink, generated)
            : hasHeader ? MapByHeader(headers, sink, generated) : MapByFixedOrder(first.Cells, emptyColumns, sink, generated);
        int unknownColumns = CountUnknownColumns(options.Mapping, hasHeader, headers, mapping, columnCount, emptyColumns);
        if (mapping is null)
        {
            return sink.ToResult(format, hasHeader, headers, null, 0, 0, 0, unknownColumns, Array.Empty<CandleData>(), options.InvalidRowPolicy);
        }

        var dates = new DateStats();
        var bars = new List<CandleData>();
        int dataRows = 0;
        int skipped = 0;
        int volumeDefaulted = 0;
        for (int r = hasHeader ? 1 : 0; r < records.Count; r++)
        {
            UserSeriesCsvRecord record = records[r];
            if (++dataRows > UserSeriesImportLimits.MaxRowsPerImport)
            {
                sink.AddFile(record.Line, UserSeriesErrorCode.RowLimitExceeded, $"The file holds more than {UserSeriesImportLimits.MaxRowsPerImport} rows.");
                return sink.ToResult(format, hasHeader, headers, mapping, dataRows, skipped, volumeDefaulted, unknownColumns, Array.Empty<CandleData>(), options.InvalidRowPolicy);
            }

            if (record.Cells.Count != columnCount)
            {
                sink.AddRow(record.Line, UserSeriesErrorCode.RowColumnCount, $"The row has {record.Cells.Count} cells; the header has {columnCount}.");
                skipped++;
                continue;
            }

            string?[] values = SelectCells(record.Cells, mapping);
            if (TryReadRow(values, record.Line, sink, out CandleData bar, out bool volumeWasEmpty, GeneratedDate(provisionalStart, bars.Count)))
            {
                if (generated && !UserSeriesCellParser.IsInRange(bar.Timestamp))
                {
                    sink.AddFile(options.ProvisionalOldestFirst ? 0 : record.Line, UserSeriesErrorCode.DateOutOfRange, GeneratedOutOfRangeDetail(bar.Timestamp));
                    return sink.ToResult(format, hasHeader, headers, mapping, dataRows, skipped, volumeDefaulted, unknownColumns, Array.Empty<CandleData>(), options.InvalidRowPolicy, null, true);
                }

                dates.Observe(values[(int)Field.Date]);
                bars.Add(bar);
                if (volumeWasEmpty)
                {
                    volumeDefaulted++;
                }
            }
            else
            {
                skipped++;
            }
        }

        return sink.ToResult(format, hasHeader, headers, mapping, dataRows, skipped, volumeDefaulted, unknownColumns, bars, options.InvalidRowPolicy, dates, generated, options.ProvisionalOldestFirst);
    }

    /// <summary>
    /// The generated day of the k-th valid row from the top, or null when the dates are read. The top row is the newest: it gets the start day, and every row below it is one
    /// day earlier. A start day below the allowed range is kept as it is (no underflow); the caller refuses it.
    /// </summary>
    internal static DateTime? GeneratedDate(DateTime? start, int k)
    {
        if (start is not { } first)
        {
            return null;
        }

        DateTime day = first.Date;
        if (day >= UserSeriesImportLimits.MinDate)
        {
            day = day.AddDays(-k);
        }

        return DateTime.SpecifyKind(day, DateTimeKind.Unspecified);
    }

    private static string GeneratedOutOfRangeDetail(DateTime date) =>
        $"Generated date {UserSeriesCellParser.FormatDay(date)} is outside {AllowedDays()}; choose another start date or fewer rows.";

    private static string AllowedDays() =>
        $"{UserSeriesCellParser.FormatDay(UserSeriesImportLimits.MinDate)} to {UserSeriesCellParser.FormatDay(UserSeriesImportLimits.MaxDate)}";

    private static string?[] SelectCells(IReadOnlyList<string> cells, UserSeriesColumnMapping mapping)
    {
        var values = new string?[Enum.GetValues<Field>().Length];

        // A generated date column (-1) has no cell; without ProvisionalStartDate the mapping never reaches this point with a negative Date.
        values[(int)Field.Date] = mapping.Date >= 0 ? cells[mapping.Date] : null;
        values[(int)Field.Open] = cells[mapping.Open];
        values[(int)Field.High] = cells[mapping.High];
        values[(int)Field.Low] = cells[mapping.Low];
        values[(int)Field.Close] = cells[mapping.Close];
        values[(int)Field.Volume] = mapping.Volume is int volume ? cells[volume] : null;
        return values;
    }

    private static UserSeriesColumnMapping? ValidateChosenMapping(UserSeriesColumnMapping chosen, int columnCount, ErrorSink sink, bool allowGeneratedDate = false)
    {
        // Only with a ProvisionalStartDate may the date be "no column"; otherwise -1 is outside the file as before.
        int? date = allowGeneratedDate && chosen.Date == UserSeriesColumnMapping.GeneratedDateColumn ? null : chosen.Date;
        int?[] columns = { date, chosen.Open, chosen.High, chosen.Low, chosen.Close, chosen.Volume };
        if (columns.Any(column => column is < 0 || column >= columnCount))
        {
            sink.AddFile(0, UserSeriesErrorCode.MappingMissingColumn, $"A chosen column is outside the {columnCount} columns of the file.");
            return null;
        }

        if (columns.Where(static column => column.HasValue).GroupBy(static column => column).Any(static group => group.Count() > 1))
        {
            sink.AddFile(0, UserSeriesErrorCode.MappingAmbiguous, "Two fields are mapped to the same column.");
            return null;
        }

        return chosen;
    }

    /// <param name="dateIsGenerated">
    /// True with a ProvisionalStartDate: a missing or ambiguous Date column is not an error; the mapping then names the Date column only when exactly one header matches
    /// (it is read for detection only) and <see cref="UserSeriesColumnMapping.GeneratedDateColumn"/> otherwise.
    /// </param>
    private static UserSeriesColumnMapping? MapByHeader(string[] headers, ErrorSink sink, bool dateIsGenerated = false)
    {
        var matches = new Dictionary<Field, List<int>>();
        for (int i = 0; i < headers.Length; i++)
        {
            if (Aliases.TryGetValue(NormalizeName(headers[i]), out Field field))
            {
                if (!matches.TryGetValue(field, out List<int>? list))
                {
                    matches[field] = list = new List<int>();
                }

                list.Add(i);
            }
        }

        bool failed = false;
        foreach (Field field in Enum.GetValues<Field>())
        {
            if (dateIsGenerated && field == Field.Date)
            {
                continue;
            }

            if (matches.TryGetValue(field, out List<int>? list) && list.Count > 1)
            {
                sink.AddFile(0, UserSeriesErrorCode.MappingAmbiguous,
                    $"{field} matches more than one column ({string.Join(", ", list.Select(i => headers[i]))}); choose one.");
                failed = true;
            }
        }

        string[] missing = RequiredFields.Where(field => !matches.ContainsKey(field) && !(dateIsGenerated && field == Field.Date)).Select(static field => field.ToString()).ToArray();
        if (missing.Length > 0)
        {
            sink.AddFile(0, UserSeriesErrorCode.MappingMissingColumn, $"No column for {string.Join(", ", missing)}.");
            failed = true;
        }

        if (failed)
        {
            return null;
        }

        int dateColumn = dateIsGenerated
            ? matches.TryGetValue(Field.Date, out List<int>? dateMatches) && dateMatches.Count == 1 ? dateMatches[0] : UserSeriesColumnMapping.GeneratedDateColumn
            : matches[Field.Date][0];
        return new UserSeriesColumnMapping(
            dateColumn, matches[Field.Open][0], matches[Field.High][0], matches[Field.Low][0], matches[Field.Close][0],
            matches.TryGetValue(Field.Volume, out List<int>? volume) ? volume[0] : null);
    }

    /// <summary>
    /// A header row names its columns. A first row is data when it starts with a date, holds four or more plain numbers (the prices of a bar; a date in a form that is
    /// not read, or a placeholder such as "-", must not turn that bar into column names), or holds nothing but numbers, dates and blanks.
    /// </summary>
    internal static bool IsHeaderRow(IReadOnlyList<string> cells) =>
        !UserSeriesCellParser.TryParseDate(cells[0], out _)
        && cells.Count(IsNumber) < PriceCellsOfADataRow
        && cells.Any(static cell => !string.IsNullOrWhiteSpace(cell) && !IsNumber(cell) && !UserSeriesCellParser.TryParseDate(cell, out _));

    private static bool IsNumber(string cell) => UserSeriesCellParser.TryParsePrice(cell, out _) is null;

    /// <summary>The columns that hold nothing at all, in the header row and in every other row (for example the middle one of <c>A,,B</c>).</summary>
    internal static IReadOnlyList<int> FindEmptyColumns(IReadOnlyList<UserSeriesCsvRecord> records, int columnCount) =>
        Enumerable.Range(0, columnCount)
            .Where(column => records.All(record => column >= record.Cells.Count || string.IsNullOrWhiteSpace(record.Cells[column])))
            .ToArray();

    /// <summary>
    /// The mapping of a file without a header: the columns that hold something are Date, Open, High, Low, Close[, Volume] in this order. A file whose first such cell is a
    /// plain number has no Date column: with a start date its columns are Open, High, Low, Close[, Volume] and the dates are generated.
    /// </summary>
    private static UserSeriesColumnMapping? MapByFixedOrder(IReadOnlyList<string> firstRow, IReadOnlyList<int> emptyColumns, ErrorSink sink, bool dateIsGenerated)
    {
        int[] columns = Enumerable.Range(0, firstRow.Count).Where(column => !emptyColumns.Contains(column)).ToArray();
        bool noDateColumn = columns.Length > 0
            && !UserSeriesCellParser.TryParseDate(firstRow[columns[0]], out _)
            && IsNumber(firstRow[columns[0]]);

        if (noDateColumn)
        {
            if (!dateIsGenerated || columns.Length < FixedColumnsWithoutVolume - 1)
            {
                sink.AddFile(0, UserSeriesErrorCode.MappingMissingColumn,
                    $"Without a header and a date column the columns are Open, High, Low, Close[, Volume] and a start date is needed; the file has {columns.Length}.");
                return null;
            }

            return new UserSeriesColumnMapping(UserSeriesColumnMapping.GeneratedDateColumn, columns[0], columns[1], columns[2], columns[3],
                columns.Length >= FixedColumnsWithVolume - 1 ? columns[4] : null);
        }

        if (columns.Length < FixedColumnsWithoutVolume)
        {
            sink.AddFile(0, UserSeriesErrorCode.MappingMissingColumn,
                $"Without a header the columns are Date, Open, High, Low, Close[, Volume]; the file has {columns.Length}.");
            return null;
        }

        return new UserSeriesColumnMapping(columns[0], columns[1], columns[2], columns[3], columns[4], columns.Length >= FixedColumnsWithVolume ? columns[5] : null);
    }

    private static int CountUnknownColumns(
        UserSeriesColumnMapping? chosen, bool hasHeader, string[] headers, UserSeriesColumnMapping? mapping, int columnCount, IReadOnlyList<int> emptyColumns)
    {
        if (mapping is null)
        {
            return 0;
        }

        if (chosen is not null || !hasHeader)
        {
            // A column that holds nothing is not an ignored column.
            int?[] used = { mapping.Date, mapping.Open, mapping.High, mapping.Low, mapping.Close, mapping.Volume };
            return Enumerable.Range(0, columnCount).Count(column => !used.Contains(column) && !emptyColumns.Contains(column));
        }

        return headers.Where((_, column) => !emptyColumns.Contains(column)).Count(header =>
        {
            string name = NormalizeName(header);
            return !Aliases.ContainsKey(name) && !IgnoredAliases.Contains(name);
        });
    }

    private static string NormalizeName(string name) =>
        name.Trim().ToLowerInvariant().Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty);

    // ---- one row (shared by every layout) ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Checks the cells of one row. <paramref name="values"/> is indexed by <see cref="Field"/>; a null Date or price is a value of a wrong JSON type,
    /// a null Volume is a file without a volume column, and an empty Volume is read as 0 (<paramref name="volumeWasEmpty"/>).
    /// With <paramref name="generatedDate"/> that day replaces the Date cell, which is then not validated.
    /// </summary>
    private static bool TryReadRow(string?[] values, int position, ErrorSink sink, out CandleData bar, out bool volumeWasEmpty, DateTime? generatedDate = null)
    {
        bar = default;
        volumeWasEmpty = false;
        bool ok = true;

        DateTime date = default;
        string? dateCell = values[(int)Field.Date];
        if (generatedDate is { } generated)
        {
            // A provisional date: the date cell is not read (the caller checks the range of the generated day).
            date = generated;
        }
        else if (dateCell is null || !UserSeriesCellParser.TryParseDate(dateCell, out date))
        {
            sink.AddRow(position, UserSeriesErrorCode.DateFormat, $"Date '{dateCell}' is not yyyy-MM-dd, yyyy/MM/dd, yyyyMMdd or an ISO 8601 date-time.");
            ok = false;
        }
        else if (!UserSeriesCellParser.IsInRange(date))
        {
            sink.AddRow(position, UserSeriesErrorCode.DateOutOfRange, $"Date {UserSeriesCellParser.FormatDay(date)} is outside {AllowedDays()}.");
            ok = false;
        }

        ok &= TryReadPrice(values[(int)Field.Open], Field.Open, position, sink, out decimal open);
        ok &= TryReadPrice(values[(int)Field.High], Field.High, position, sink, out decimal high);
        ok &= TryReadPrice(values[(int)Field.Low], Field.Low, position, sink, out decimal low);
        ok &= TryReadPrice(values[(int)Field.Close], Field.Close, position, sink, out decimal close);

        long volume = 0;
        string? volumeCell = values[(int)Field.Volume];
        if (volumeCell is not null)
        {
            if (string.IsNullOrWhiteSpace(volumeCell))
            {
                volumeWasEmpty = true;
            }
            else if (!UserSeriesCellParser.TryParseVolume(volumeCell, out volume))
            {
                sink.AddRow(position, UserSeriesErrorCode.NumberFormat, $"Volume '{volumeCell}' is not an integer.");
                ok = false;
            }
        }

        if (!ok)
        {
            volumeWasEmpty = false;
            return false;
        }

        var candidate = new CandleData(date, open, high, low, close, volume);
        IReadOnlyList<CandleViolationCode> violations = CandleInvariant.Describe(candidate);
        if (violations.Count > 0)
        {
            sink.AddRow(position, UserSeriesErrorCode.OhlcvInvariant, CandleInvariant.FormatViolationDetail(candidate, violations));
            volumeWasEmpty = false;
            return false;
        }

        bar = candidate;
        return true;
    }

    private static bool TryReadPrice(string? cell, Field field, int position, ErrorSink sink, out decimal price)
    {
        price = 0m;
        UserSeriesErrorCode? error = cell is null ? UserSeriesErrorCode.NumberFormat : UserSeriesCellParser.TryParsePrice(cell, out price);
        if (error is null)
        {
            return true;
        }

        sink.AddRow(position, error.Value, error == UserSeriesErrorCode.CellEmpty ? $"{field} is empty." : $"{field} '{cell}' is not a plain decimal number.");
        return false;
    }

    // ---- JSON ---------------------------------------------------------------------------------------------------------------------------

    private static UserSeriesParseResult ParseJson(string text, UserSeriesParseOptions options)
    {
        var sink = new ErrorSink();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = UserSeriesImportLimits.MaxJsonDepth });
        }
        catch (JsonException ex)
        {
            sink.AddFile(0, UserSeriesErrorCode.JsonMalformed, $"The JSON cannot be read: {ex.Message}");
            return sink.ToResult(UserSeriesFileFormat.Json, false, Array.Empty<string>(), null, 0, 0, 0, 0, Array.Empty<CandleData>(), options.InvalidRowPolicy);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                sink.AddFile(0, UserSeriesErrorCode.JsonMalformed, "The top level of the JSON must be an array of objects.");
                return sink.ToResult(UserSeriesFileFormat.Json, false, Array.Empty<string>(), null, 0, 0, 0, 0, Array.Empty<CandleData>(), options.InvalidRowPolicy);
            }

            DateTime? provisionalStart = options.ProvisionalStartDate;
            bool generated = provisionalStart.HasValue;
            var dates = new DateStats();
            var bars = new List<CandleData>();
            var unknownKeys = new HashSet<string>();
            int elements = 0;
            int skipped = 0;
            int volumeDefaulted = 0;
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                int position = ++elements;
                if (elements > UserSeriesImportLimits.MaxRowsPerImport)
                {
                    sink.AddFile(position, UserSeriesErrorCode.RowLimitExceeded, $"The file holds more than {UserSeriesImportLimits.MaxRowsPerImport} elements.");
                    return sink.ToResult(UserSeriesFileFormat.Json, false, Array.Empty<string>(), null, elements, skipped, volumeDefaulted, unknownKeys.Count, Array.Empty<CandleData>(), options.InvalidRowPolicy);
                }

                if (!TryReadObject(element, position, sink, unknownKeys, out string?[]? values, !generated)
                    || !TryReadRow(values!, position, sink, out CandleData bar, out bool volumeWasEmpty, GeneratedDate(provisionalStart, bars.Count)))
                {
                    skipped++;
                    continue;
                }

                if (generated && !UserSeriesCellParser.IsInRange(bar.Timestamp))
                {
                    sink.AddFile(options.ProvisionalOldestFirst ? 0 : position, UserSeriesErrorCode.DateOutOfRange, GeneratedOutOfRangeDetail(bar.Timestamp));
                    return sink.ToResult(UserSeriesFileFormat.Json, false, Array.Empty<string>(), null, elements, skipped, volumeDefaulted, unknownKeys.Count, Array.Empty<CandleData>(), options.InvalidRowPolicy, null, true);
                }

                dates.Observe(values![(int)Field.Date]);
                bars.Add(bar);
                if (volumeWasEmpty)
                {
                    volumeDefaulted++;
                }
            }

            return sink.ToResult(UserSeriesFileFormat.Json, false, Array.Empty<string>(), null, elements, skipped, volumeDefaulted, unknownKeys.Count, bars, options.InvalidRowPolicy, dates, generated, options.ProvisionalOldestFirst);
        }
    }

    /// <param name="dateRequired">False with a ProvisionalStartDate: the date key may be missing or repeated (it is then read for detection only, if present).</param>
    private static bool TryReadObject(JsonElement element, int position, ErrorSink sink, HashSet<string> unknownKeys, out string?[]? values, bool dateRequired = true)
    {
        values = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            sink.AddRow(position, UserSeriesErrorCode.JsonMalformed, "The element is not an object.");
            return false;
        }

        var cells = new string?[Enum.GetValues<Field>().Length];
        var seen = new HashSet<Field>();
        bool ambiguous = false;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            string name = NormalizeName(property.Name);
            if (!Aliases.TryGetValue(name, out Field field))
            {
                if (!IgnoredAliases.Contains(name))
                {
                    unknownKeys.Add(name);
                }

                continue;
            }

            if (!seen.Add(field))
            {
                if (field == Field.Date && !dateRequired)
                {
                    continue;
                }

                sink.AddRow(position, UserSeriesErrorCode.MappingAmbiguous, $"{field} appears under more than one key.");
                ambiguous = true;
                continue;
            }

            cells[(int)field] = JsonCell(property.Value);
        }

        string[] missing = RequiredFields.Where(field => !seen.Contains(field) && (dateRequired || field != Field.Date)).Select(static field => field.ToString()).ToArray();
        if (missing.Length > 0)
        {
            sink.AddRow(position, UserSeriesErrorCode.MappingMissingColumn, $"The object has no {string.Join(", ", missing)}.");
        }

        if (ambiguous || missing.Length > 0)
        {
            return false;
        }

        values = cells;
        return true;
    }

    // A number is read from its raw text (never through a double); null is an empty cell; any other kind has no valid reading.
    private static string? JsonCell(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Null => string.Empty,
        _ => null,
    };

    // ---- metadata -------------------------------------------------------------------------------------------------------------------------

    public async Task<UserSeriesMetadataParseResult> ParseMetadataFileAsync(string path, UserSeriesFileFormat? format, CancellationToken cancellationToken = default)
    {
        UserSeriesFileFormat? resolved = format ?? DetectFormat(path);
        if (resolved is null)
        {
            return MetadataRejected(UserSeriesErrorCode.FormatUnknown, "The extension is not .csv, .tsv, .txt or .json; choose the format.");
        }

        if (new FileInfo(path).Length > UserSeriesImportLimits.MaxMetadataFileBytes)
        {
            return MetadataRejected(UserSeriesErrorCode.ImportSizeExceeded, $"The file is larger than {UserSeriesImportLimits.MaxMetadataFileBytes} bytes.");
        }

        byte[] content = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return ParseMetadata(content, resolved.Value);
    }

    public UserSeriesMetadataParseResult ParseMetadata(ReadOnlyMemory<byte> content, UserSeriesFileFormat format)
    {
        if (content.Length > UserSeriesImportLimits.MaxMetadataFileBytes)
        {
            return MetadataRejected(UserSeriesErrorCode.ImportSizeExceeded, $"The file is larger than {UserSeriesImportLimits.MaxMetadataFileBytes} bytes.");
        }

        if (!UserSeriesTextDecoder.TryDecode(content.Span, out string text))
        {
            return MetadataRejected(UserSeriesErrorCode.EncodingInvalid, "The file is not UTF-8 or UTF-16 with a byte order mark; save it as UTF-8.");
        }

        var errors = new List<UserSeriesFieldError>();
        var unknown = new List<string>();
        var pairs = new List<KeyValuePair<string, string>>();
        bool readable = format == UserSeriesFileFormat.Json
            ? ReadMetadataJson(text, pairs, errors)
            : ReadMetadataRows(text, format == UserSeriesFileFormat.Tsv ? TabDelimiter : CommaDelimiter, pairs, errors);
        if (!readable)
        {
            return new UserSeriesMetadataParseResult { Succeeded = false, Errors = errors };
        }

        var fields = new UserSeriesMetadataInput();
        var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in pairs)
        {
            string? canonical = MetadataFields.FirstOrDefault(name => string.Equals(name, key.Trim(), StringComparison.OrdinalIgnoreCase));
            if (canonical is null)
            {
                unknown.Add(key.Trim());
                continue;
            }

            if (!assigned.Add(canonical))
            {
                errors.Add(new UserSeriesFieldError(canonical, UserSeriesErrorCode.MetadataFieldInvalid, "The field appears more than once."));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(value))
            {
                fields = WithField(fields, canonical, value);
            }
        }

        errors.AddRange(ValidateMetadata(fields));
        return new UserSeriesMetadataParseResult { Succeeded = errors.Count == 0, Fields = fields, UnknownKeys = unknown, Errors = errors };
    }

    public IReadOnlyList<UserSeriesFieldError> ValidateMetadata(UserSeriesMetadataInput metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var errors = new List<UserSeriesFieldError>();
        foreach (string name in MetadataFields)
        {
            string? value = ReadField(metadata, name);
            int limit = name == nameof(UserSeriesMetadataInput.Notes) ? UserSeriesImportLimits.MaxNotesTextLength : UserSeriesImportLimits.MaxMetadataTextLength;
            if (value is not null && value.Length > limit)
            {
                errors.Add(new UserSeriesFieldError(name, UserSeriesErrorCode.MetadataFieldInvalid, $"The text is {value.Length} characters; the limit is {limit}."));
            }
        }

        return errors;
    }

    private static bool ReadMetadataJson(string text, List<KeyValuePair<string, string>> pairs, List<UserSeriesFieldError> errors)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = UserSeriesImportLimits.MaxJsonDepth });
        }
        catch (JsonException ex)
        {
            errors.Add(new UserSeriesFieldError(string.Empty, UserSeriesErrorCode.JsonMalformed, $"The JSON cannot be read: {ex.Message}"));
            return false;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new UserSeriesFieldError(string.Empty, UserSeriesErrorCode.JsonMalformed, "The top level of the JSON must be an object."));
                return false;
            }

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.String:
                        pairs.Add(new KeyValuePair<string, string>(property.Name, property.Value.GetString() ?? string.Empty));
                        break;
                    case JsonValueKind.Null:
                        pairs.Add(new KeyValuePair<string, string>(property.Name, string.Empty));
                        break;
                    default:
                        errors.Add(new UserSeriesFieldError(property.Name, UserSeriesErrorCode.MetadataFieldInvalid, "The value must be a string."));
                        break;
                }
            }
        }

        return true;
    }

    private static bool ReadMetadataRows(string text, char delimiter, List<KeyValuePair<string, string>> pairs, List<UserSeriesFieldError> errors)
    {
        UserSeriesCsvReadResult read = UserSeriesCsvReader.Read(text, delimiter);
        if (read.IsMalformed)
        {
            errors.Add(new UserSeriesFieldError(string.Empty, UserSeriesErrorCode.CsvMalformed, $"Line {read.ErrorLine}: {read.ErrorDetail}."));
            return false;
        }

        for (int i = 0; i < read.Records.Count; i++)
        {
            UserSeriesCsvRecord record = read.Records[i];
            if (record.Cells.Count != MetadataColumnCount)
            {
                errors.Add(new UserSeriesFieldError(string.Empty, UserSeriesErrorCode.MetadataFieldInvalid, $"Line {record.Line}: expected field and value, found {record.Cells.Count} cells."));
                continue;
            }

            bool isHeader = i == 0
                && string.Equals(record.Cells[0].Trim(), MetadataHeaderField, StringComparison.OrdinalIgnoreCase)
                && string.Equals(record.Cells[1].Trim(), MetadataHeaderValue, StringComparison.OrdinalIgnoreCase);
            if (!isHeader)
            {
                pairs.Add(new KeyValuePair<string, string>(record.Cells[0], record.Cells[1]));
            }
        }

        return true;
    }

    private static UserSeriesMetadataInput WithField(UserSeriesMetadataInput input, string name, string value) => name switch
    {
        nameof(UserSeriesMetadataInput.ShortName) => input with { ShortName = value },
        nameof(UserSeriesMetadataInput.LongName) => input with { LongName = value },
        nameof(UserSeriesMetadataInput.Region) => input with { Region = value },
        nameof(UserSeriesMetadataInput.Sector) => input with { Sector = value },
        nameof(UserSeriesMetadataInput.Industry) => input with { Industry = value },
        nameof(UserSeriesMetadataInput.Currency) => input with { Currency = value },
        nameof(UserSeriesMetadataInput.Tag) => input with { Tag = value },
        nameof(UserSeriesMetadataInput.Notes) => input with { Notes = value },
        nameof(UserSeriesMetadataInput.Reminder) => input with { Reminder = value },
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a metadata field."),
    };

    private static string? ReadField(UserSeriesMetadataInput input, string name) => name switch
    {
        nameof(UserSeriesMetadataInput.ShortName) => input.ShortName,
        nameof(UserSeriesMetadataInput.LongName) => input.LongName,
        nameof(UserSeriesMetadataInput.Region) => input.Region,
        nameof(UserSeriesMetadataInput.Sector) => input.Sector,
        nameof(UserSeriesMetadataInput.Industry) => input.Industry,
        nameof(UserSeriesMetadataInput.Currency) => input.Currency,
        nameof(UserSeriesMetadataInput.Tag) => input.Tag,
        nameof(UserSeriesMetadataInput.Notes) => input.Notes,
        nameof(UserSeriesMetadataInput.Reminder) => input.Reminder,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a metadata field."),
    };

    private static UserSeriesMetadataParseResult MetadataRejected(UserSeriesErrorCode code, string detail) =>
        new() { Succeeded = false, Errors = new[] { new UserSeriesFieldError(string.Empty, code, detail) } };

    // ---- results ----------------------------------------------------------------------------------------------------------------------

    private static UserSeriesParseResult Rejected(UserSeriesFileFormat? format, UserSeriesErrorCode code, string detail)
    {
        var sink = new ErrorSink();
        sink.AddFile(0, code, detail);
        return sink.ToResult(format, false, Array.Empty<string>(), null, 0, 0, 0, 0, Array.Empty<CandleData>(), UserSeriesInvalidRowPolicy.AbortAll);
    }

    /// <summary>
    /// What the date cells of the valid rows say about the file (time of day, repeated days, the first day). It only observes: it never changes a bar.
    /// </summary>
    private sealed class DateStats
    {
        private readonly HashSet<DateTime> _daysWithTime = new();
        private bool _sawFirst;

        public bool HasTimeOfDay { get; private set; }

        public bool IsIntraday { get; private set; }

        public DateTime? FirstDate { get; private set; }

        /// <summary>Observes the date cell of one valid row (null when the row has no date cell).</summary>
        public void Observe(string? dateCell)
        {
            bool parsed = false;
            DateTime day = default;
            if (dateCell is not null)
            {
                parsed = UserSeriesCellParser.TryParseDate(dateCell, out day);
            }

            if (!_sawFirst)
            {
                _sawFirst = true;
                FirstDate = parsed ? day : null;
            }

            if (parsed && UserSeriesCellParser.HasTimePart(dateCell!))
            {
                HasTimeOfDay = true;
                if (!_daysWithTime.Add(day))
                {
                    IsIntraday = true;
                }
            }
        }
    }

    /// <summary>Collects the errors of one read: the first <see cref="UserSeriesImportLimits.MaxReportedRowErrors"/> in full, the rest only counted.</summary>
    private sealed class ErrorSink
    {
        private readonly List<UserSeriesRowError> _listed = new();
        private readonly List<UserSeriesErrorCode> _codes = new();

        public int Total { get; private set; }

        public bool HasFileError { get; private set; }

        public void AddFile(int position, UserSeriesErrorCode code, string detail)
        {
            HasFileError = true;
            Add(position, code, detail);
        }

        public void AddRow(int position, UserSeriesErrorCode code, string detail) => Add(position, code, detail);

        private void Add(int position, UserSeriesErrorCode code, string detail)
        {
            Total++;
            if (_listed.Count < UserSeriesImportLimits.MaxReportedRowErrors)
            {
                _listed.Add(new UserSeriesRowError(position, code, detail));
            }

            if (!_codes.Contains(code))
            {
                _codes.Add(code);
            }
        }

        public UserSeriesParseResult ToResult(
            UserSeriesFileFormat? format,
            bool hasHeader,
            IReadOnlyList<string> headers,
            UserSeriesColumnMapping? mapping,
            int dataRows,
            int skippedRows,
            int volumeDefaulted,
            int unknownColumns,
            IReadOnlyList<CandleData> bars,
            UserSeriesInvalidRowPolicy policy,
            DateStats? dates = null,
            bool datesGenerated = false,
            bool oldestRowFirst = false)
        {
            if (!HasFileError && bars.Count == 0 && (Total == 0 || policy == UserSeriesInvalidRowPolicy.SkipInvalidRows))
            {
                // Nothing valid is left and no error explains it (an empty file or only a header), or the policy skipped every row. Under AbortAll the row errors
                // already are the reason the file is refused, so a second "no valid row" code would only repeat them.
                AddFile(0, UserSeriesErrorCode.NoValidRows, "The file holds no valid row.");
            }

            bool succeeded = !HasFileError && (policy == UserSeriesInvalidRowPolicy.SkipInvalidRows || Total == 0);
            IReadOnlyList<CandleData> kept = !succeeded ? Array.Empty<CandleData>() : datesGenerated ? InTimeOrder(bars, oldestRowFirst) : bars;
            return new UserSeriesParseResult
            {
                Succeeded = succeeded,
                Bars = kept,
                IsStrictlyAscending = IsStrictlyAscending(kept),
                DuplicateDates = FindDuplicates(kept),
                Errors = _listed,
                TotalErrorCount = Total,
                ErrorCodes = _codes,
                DataRowCount = dataRows,
                SkippedRowCount = skippedRows,
                VolumeDefaultedCount = succeeded ? volumeDefaulted : 0,
                UnknownColumnCount = unknownColumns,
                Format = format,
                HasHeader = hasHeader,
                Headers = headers,
                Mapping = mapping,
                HasTimeOfDay = dates?.HasTimeOfDay ?? false,
                IsIntraday = dates?.IsIntraday ?? false,
                DatesGenerated = datesGenerated,
                FirstDateCell = dates?.FirstDate,
            };
        }

        // The bars arrive in file order, dated from the top row into the past (the first one has the start day). The result is in the chronological order every user of
        // the bars expects: for a newest-first file that is the file turned round; for an oldest-first file it is the file order with the same days given upwards from the bottom.
        private static IReadOnlyList<CandleData> InTimeOrder(IReadOnlyList<CandleData> bars, bool oldestRowFirst) => oldestRowFirst
            ? bars.Select((bar, i) => bar with { Timestamp = bars[bars.Count - 1 - i].Timestamp }).ToArray()
            : bars.Reverse().ToArray();

        private static bool IsStrictlyAscending(IReadOnlyList<CandleData> bars)
        {
            for (int i = 1; i < bars.Count; i++)
            {
                if (bars[i].Timestamp <= bars[i - 1].Timestamp)
                {
                    return false;
                }
            }

            return true;
        }

        private static IReadOnlyList<DateTime> FindDuplicates(IReadOnlyList<CandleData> bars)
        {
            var seen = new HashSet<DateTime>();
            var reported = new HashSet<DateTime>();
            var duplicates = new List<DateTime>();
            foreach (CandleData bar in bars)
            {
                if (!seen.Add(bar.Timestamp) && reported.Add(bar.Timestamp))
                {
                    duplicates.Add(bar.Timestamp);
                }
            }

            return duplicates;
        }
    }
}
