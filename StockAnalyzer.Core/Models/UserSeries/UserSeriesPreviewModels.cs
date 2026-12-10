namespace StockAnalyzer.Core.Models.UserSeries;

/// <summary>One data row of a CSV or TSV file as text: its 1-based physical line and its cells.</summary>
public sealed record UserSeriesRawRow(int Line, IReadOnlyList<string> Cells);

/// <summary>
/// The first rows of a CSV or TSV file as text, for the table of the import dialog. Nothing is interpreted here: the dialog chooses which column
/// is which value and <see cref="Services.UserSeries.UserSeriesTablePreview.Build"/> reads the cells.
/// </summary>
/// <param name="HasHeader">Whether the first row was a header (it is then not in <see cref="Rows"/>).</param>
/// <param name="Headers">The trimmed header cells; empty without a header.</param>
/// <param name="ColumnCount">The number of cells of the first row of the file.</param>
/// <param name="Rows">The first data rows in file order.</param>
public sealed record UserSeriesRawTable(bool HasHeader, IReadOnlyList<string> Headers, int ColumnCount, IReadOnlyList<UserSeriesRawRow> Rows)
{
    /// <summary>The columns that hold nothing in the whole file (the header row and every data row, not only <see cref="Rows"/>).</summary>
    public IReadOnlyList<int> EmptyColumns { get; init; } = Array.Empty<int>();
}

/// <summary>
/// Which column of the file holds each value; null means "not chosen" (a Date column is also ignored when the dates are generated; a null Volume reads as 0).
/// </summary>
public sealed record UserSeriesPreviewColumns(int? Date, int? Open, int? High, int? Low, int? Close, int? Volume);

/// <summary>One cell of the preview: the text to show and whether the value can be read (an unreadable value keeps its original text).</summary>
public sealed record UserSeriesPreviewCell(string Text, bool IsValid);

/// <summary>One row of the preview. <see cref="IsValid"/> is false when any cell is unreadable, the row has the wrong number of cells, or the open-high-low-close values are inconsistent.</summary>
public sealed record UserSeriesPreviewRow(
    int Line,
    UserSeriesPreviewCell Date,
    UserSeriesPreviewCell Open,
    UserSeriesPreviewCell High,
    UserSeriesPreviewCell Low,
    UserSeriesPreviewCell Close,
    UserSeriesPreviewCell Volume,
    bool IsValid);
