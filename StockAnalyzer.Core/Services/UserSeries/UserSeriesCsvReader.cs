using System.Text;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>One record of a delimited file: its cells and the 1-based physical line it starts on (the header is line 1).</summary>
internal sealed record UserSeriesCsvRecord(int Line, IReadOnlyList<string> Cells);

/// <summary>
/// The result of splitting a delimited text: the records, or the line of the first syntax error.
/// </summary>
internal sealed record UserSeriesCsvReadResult(IReadOnlyList<UserSeriesCsvRecord> Records, int ErrorLine, string? ErrorDetail)
{
    public bool IsMalformed => ErrorDetail is not null;
}

/// <summary>
/// Splits CSV (comma) or TSV (tab) text by RFC 4180: a cell may be quoted with <c>"</c>, a quote inside it is doubled, and a quoted cell may hold line breaks.
/// A line break is CRLF, LF or a lone CR. Lines that hold nothing but white space are skipped. Anything the RFC does not allow
/// (an unterminated quote, text after a closing quote, a quote inside an unquoted cell) is a syntax error, never repaired.
/// </summary>
internal static class UserSeriesCsvReader
{
    private const char Quote = '"';

    public static UserSeriesCsvReadResult Read(string text, char delimiter)
    {
        var records = new List<UserSeriesCsvRecord>();
        var cells = new List<string>();
        var cell = new StringBuilder();
        int line = 1;
        int recordLine = 1;
        int quoteLine = 0;
        bool inQuotes = false;
        bool cellWasQuoted = false;
        bool afterClosingQuote = false;
        bool recordStarted = false;
        bool recordWasQuoted = false; // a record that is one quoted empty cell is data, not a blank line

        void EndCell()
        {
            cells.Add(cell.ToString());
            cell.Clear();
            cellWasQuoted = false;
            afterClosingQuote = false;
        }

        void EndRecord()
        {
            EndCell();
            bool blank = cells.Count == 1 && string.IsNullOrWhiteSpace(cells[0]) && !recordWasQuoted;
            if (!blank)
            {
                records.Add(new UserSeriesCsvRecord(recordLine, cells.ToArray()));
            }

            cells.Clear();
            recordStarted = false;
            recordWasQuoted = false;
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!recordStarted)
            {
                recordStarted = true;
                recordLine = line;
            }

            if (inQuotes)
            {
                if (c == Quote)
                {
                    if (i + 1 < text.Length && text[i + 1] == Quote)
                    {
                        cell.Append(Quote);
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                        afterClosingQuote = true;
                    }
                }
                else
                {
                    cell.Append(c);
                    if (c == '\n' || (c == '\r' && !(i + 1 < text.Length && text[i + 1] == '\n')))
                    {
                        line++;
                    }
                }

                continue;
            }

            if (c == delimiter)
            {
                EndCell();
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                EndRecord();
                line++;
            }
            else if (afterClosingQuote)
            {
                return new UserSeriesCsvReadResult(records, line, "text after a closing quote");
            }
            else if (c == Quote)
            {
                if (cell.Length > 0 || cellWasQuoted)
                {
                    return new UserSeriesCsvReadResult(records, line, "a quote inside an unquoted cell");
                }

                inQuotes = true;
                cellWasQuoted = true;
                recordWasQuoted = true;
                quoteLine = line;
            }
            else
            {
                cell.Append(c);
            }
        }

        if (inQuotes)
        {
            return new UserSeriesCsvReadResult(records, quoteLine, "an unterminated quote");
        }

        if (recordStarted)
        {
            EndRecord();
        }

        return new UserSeriesCsvReadResult(records, 0, null);
    }
}
