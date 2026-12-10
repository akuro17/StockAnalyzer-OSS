using System.Globalization;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>
/// The table of the import dialog: the first rows of a CSV or TSV file, read with the same cell rules as <see cref="UserSeriesImportParser"/>
/// (<see cref="UserSeriesCellParser"/>, <see cref="CandleInvariant"/>, <see cref="UserSeriesImportParser.GeneratedDate"/>) so that a cell shown as readable is one the parser accepts.
/// Pure: it reads nothing from disk and writes nothing; it never changes what the parser decides.
/// </summary>
public static class UserSeriesTablePreview
{
    private const string EmptyText = "";
    private const string ZeroVolumeText = "0";

    /// <summary>
    /// Reads the first <paramref name="maxRows"/> data rows of the bytes of a CSV or TSV file as text.
    /// </summary>
    /// <returns>Null for a JSON file (it has no columns), for bytes that cannot be decoded, and for a file whose quoting is malformed or that holds no row.</returns>
    public static UserSeriesRawTable? ReadRaw(ReadOnlyMemory<byte> content, UserSeriesFileFormat format, bool hasHeader, int maxRows)
    {
        if (format == UserSeriesFileFormat.Json || maxRows < 0 || !UserSeriesTextDecoder.TryDecode(content.Span, out string text))
        {
            return null;
        }

        UserSeriesCsvReadResult read = UserSeriesCsvReader.Read(text, format == UserSeriesFileFormat.Tsv ? UserSeriesImportParser.TabDelimiter : UserSeriesImportParser.CommaDelimiter);
        if (read.IsMalformed || read.Records.Count == 0)
        {
            return null;
        }

        UserSeriesCsvRecord first = read.Records[0];
        string[] headers = hasHeader ? first.Cells.Select(static cell => cell.Trim()).ToArray() : Array.Empty<string>();
        UserSeriesRawRow[] rows = read.Records
            .Skip(hasHeader ? 1 : 0)
            .Take(maxRows)
            .Select(static record => new UserSeriesRawRow(record.Line, record.Cells))
            .ToArray();
        return new UserSeriesRawTable(hasHeader, headers, first.Cells.Count, rows)
        {
            EmptyColumns = UserSeriesImportParser.FindEmptyColumns(read.Records, first.Cells.Count),
        };
    }

    /// <summary>
    /// Reads the cells of <paramref name="raw"/> as the chosen columns say. With <paramref name="provisionalStart"/> the date column is ignored and the k-th readable row
    /// from the top gets the generated day start - k (rows that are not readable do not consume k, exactly as the parser counts).
    /// </summary>
    /// <param name="oldestFirstRowCount">
    /// Not null when the file lists the oldest row first: the number of readable rows of the whole file (the table may show only the first of them), so that the last of
    /// them gets the start day. A readable row beyond that number (the count is not known yet) shows no date.
    /// </param>
    public static IReadOnlyList<UserSeriesPreviewRow> Build(UserSeriesRawTable raw, UserSeriesPreviewColumns columns, DateTime? provisionalStart = null, int? oldestFirstRowCount = null)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(columns);

        var rows = new List<UserSeriesPreviewRow>(raw.Rows.Count);
        int generatedIndex = 0;
        foreach (UserSeriesRawRow row in raw.Rows)
        {
            int daysBeforeStart = oldestFirstRowCount is int count ? count - 1 - generatedIndex : generatedIndex;
            UserSeriesPreviewRow built = BuildRow(row, raw.ColumnCount, columns, provisionalStart, daysBeforeStart);
            if (provisionalStart is not null && built.IsValid)
            {
                generatedIndex++;
            }

            rows.Add(built);
        }

        return rows;
    }

    private static UserSeriesPreviewRow BuildRow(UserSeriesRawRow row, int columnCount, UserSeriesPreviewColumns columns, DateTime? provisionalStart, int daysBeforeStart)
    {
        var blank = new UserSeriesPreviewCell(EmptyText, false);
        if (row.Cells.Count != columnCount)
        {
            // The parser refuses a row whose cell count differs from the first row; every cell is shown as unreadable.
            return new UserSeriesPreviewRow(row.Line, blank, blank, blank, blank, blank, blank, false);
        }

        UserSeriesPreviewCell open = ReadPrice(row, columns.Open, out decimal openValue);
        UserSeriesPreviewCell high = ReadPrice(row, columns.High, out decimal highValue);
        UserSeriesPreviewCell low = ReadPrice(row, columns.Low, out decimal lowValue);
        UserSeriesPreviewCell close = ReadPrice(row, columns.Close, out decimal closeValue);
        UserSeriesPreviewCell volume = ReadVolume(row, columns.Volume, out long volumeValue);

        bool pricesChosen = columns.Open is not null && columns.High is not null && columns.Low is not null && columns.Close is not null;
        bool cellsReadable = open.IsValid && high.IsValid && low.IsValid && close.IsValid && volume.IsValid;
        bool consistent = true;
        if (pricesChosen && cellsReadable)
        {
            // The timestamp is not part of the invariant; the parser checks the same record once the date is known.
            var candidate = new CandleData(DateTime.MinValue, openValue, highValue, lowValue, closeValue, volumeValue);
            consistent = CandleInvariant.Describe(candidate).Count == 0;
            if (!consistent)
            {
                open = open with { IsValid = false };
                high = high with { IsValid = false };
                low = low with { IsValid = false };
                close = close with { IsValid = false };
                if (volumeValue < 0)
                {
                    volume = volume with { IsValid = false };
                }
            }
        }

        bool otherwiseValid = open.IsValid && high.IsValid && low.IsValid && close.IsValid && volume.IsValid && consistent;
        UserSeriesPreviewCell date = provisionalStart is { } start
            ? GeneratedDateCell(start, daysBeforeStart, otherwiseValid)
            : ReadDate(row, columns.Date);

        bool valid = otherwiseValid && date.IsValid;
        return new UserSeriesPreviewRow(row.Line, date, open, high, low, close, volume, valid);
    }

    private static UserSeriesPreviewCell GeneratedDateCell(DateTime start, int daysBeforeStart, bool rowReadable)
    {
        if (!rowReadable || daysBeforeStart < 0)
        {
            return new UserSeriesPreviewCell(EmptyText, true);
        }

        DateTime day = UserSeriesImportParser.GeneratedDate(start, daysBeforeStart)!.Value;
        return new UserSeriesPreviewCell(UserSeriesCellParser.FormatDay(day), UserSeriesCellParser.IsInRange(day));
    }

    private static UserSeriesPreviewCell ReadDate(UserSeriesRawRow row, int? column)
    {
        if (column is not int index)
        {
            return new UserSeriesPreviewCell(EmptyText, true);
        }

        string cell = row.Cells[index];
        return UserSeriesCellParser.TryParseDate(cell, out DateTime date) && UserSeriesCellParser.IsInRange(date)
            ? new UserSeriesPreviewCell(UserSeriesCellParser.FormatDay(date), true)
            : new UserSeriesPreviewCell(cell, false);
    }

    private static UserSeriesPreviewCell ReadPrice(UserSeriesRawRow row, int? column, out decimal value)
    {
        value = 0m;
        if (column is not int index)
        {
            return new UserSeriesPreviewCell(EmptyText, true);
        }

        string cell = row.Cells[index];
        return UserSeriesCellParser.TryParsePrice(cell, out value) is null
            ? new UserSeriesPreviewCell(value.ToString(CultureInfo.InvariantCulture), true)
            : new UserSeriesPreviewCell(cell, false);
    }

    private static UserSeriesPreviewCell ReadVolume(UserSeriesRawRow row, int? column, out long volume)
    {
        volume = 0;
        if (column is not int index)
        {
            return new UserSeriesPreviewCell(ZeroVolumeText, true);
        }

        string cell = row.Cells[index];
        if (string.IsNullOrWhiteSpace(cell))
        {
            return new UserSeriesPreviewCell(ZeroVolumeText, true);
        }

        return UserSeriesCellParser.TryParseVolume(cell, out volume)
            ? new UserSeriesPreviewCell(volume.ToString(CultureInfo.InvariantCulture), true)
            : new UserSeriesPreviewCell(cell, false);
    }
}
