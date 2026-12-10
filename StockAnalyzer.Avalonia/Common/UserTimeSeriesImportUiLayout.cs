namespace StockAnalyzer.Avalonia.Common;

/// <summary>
/// Size of the Import Time Series dialog in device independent pixels; the frame (header 56, footer 64, padding) is <see cref="ToolWindowUiLayout"/>.
/// </summary>
public static class UserTimeSeriesImportUiLayout
{
    public const double WindowWidth = 920.0, WindowHeight = 720.0, MinimumWidth = 820.0, MinimumHeight = 620.0;

    /// <summary>Height of the text boxes, combo boxes and buttons of the form (SA_UI_SUBWINDOW_STANDARD 2.1: 32 or 36).</summary>
    public const double ControlHeight = 36.0;

    /// <summary>Width of the file name box.</summary>
    public const double FileNameWidth = 120.0;

    /// <summary>Space between the lines of the area above the table.</summary>
    public const double TopRowSpacing = 6.0;

    /// <summary>Space between a heading and its input box in the top row: narrow, so the two read as one field.</summary>
    public const double FieldLabelSpacing = 6.0;

    /// <summary>
    /// Space between two fields of the top row: about three times <see cref="FieldLabelSpacing"/>, so the fields read apart. The owner's guide values are 6-8 and 20-24;
    /// the low ends keep all four fields on one row of the default window.
    /// </summary>
    public const double FieldSpacing = 20.0;

    /// <summary>Width of the start date picker: a whole "yyyy-MM-dd" date and the calendar button, with room to spare.</summary>
    public const double StartDateWidth = 170.0;

    /// <summary>
    /// The width a column heading of a DataGrid keeps free at its right end for the sort arrow (the Fluent template gives that column a minimum width of 32). The table is not
    /// sortable, so the list above a column takes this width back and ends where the column ends.
    /// </summary>
    public const double HeaderSortIconReserve = 32.0;

    /// <summary>Spacing between the rows of the panel.</summary>
    public const double SectionSpacing = 12.0;

    /// <summary>The width every column of the table starts with: the six of <see cref="StandardColumnCount"/> fit the default window. The user can change it.</summary>
    public const double ColumnWidth = 140.0;

    /// <summary>Width of the strip at each end of a heading that drags the column border (the DataGrid reacts within 5 of the end).</summary>
    public const double ColumnResizeGripWidth = 6.0;

    /// <summary>The narrowest a column can be dragged, so its list can still be opened.</summary>
    public const double ColumnMinWidth = 70.0;

    /// <summary>The values of a series (Date, Open, High, Low, Close, Volume): a table with fewer columns is filled with blank ones up to this number.</summary>
    public const int StandardColumnCount = 6;

    /// <summary>
    /// How many rows of the file the table shows. A screenful is what a person can check by eye; the whole file (up to 75,000 rows) would only slow the dialog down.
    /// The file is still read and checked in full.
    /// </summary>
    public const int PreviewRowCount = 100;

    /// <summary>
    /// A file up to this size is read again on the UI thread after a change; a larger one is read in the background. 73,000 rows (3.5 MB) took about 0.2 s to
    /// read, so a file of this size takes about one frame.
    /// </summary>
    public const int ImmediateReadMaxBytes = 256 * 1024;

    /// <summary>Space left and right of a text in the table and in a heading without a list.</summary>
    public static readonly global::Avalonia.Thickness TableTextMargin = new(8.0, 0.0);

    /// <summary>Highest height of the list of notes under the table before it scrolls.</summary>
    public const double WarningListMaxHeight = 80.0;

    /// <summary>The most symbols named one by one in the confirmation of deleting user series; more are counted only (a message of this many names stays readable).</summary>
    public const int MaxSymbolsListedInDeleteConfirmation = 10;
}
