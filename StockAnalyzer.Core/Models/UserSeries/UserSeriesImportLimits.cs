namespace StockAnalyzer.Core.Models.UserSeries;

/// <summary>
/// The safety bounds of the user time-series import. They are a contract, not tunables: no settings file can widen them.
/// Every number states where it comes from; none of them has been measured.
/// </summary>
public static class UserSeriesImportLimits
{
    /// <summary>First calendar day a user series may hold. It guards against two-digit-year and spreadsheet-serial misreads; it is not derived from any market.</summary>
    public static readonly DateTime MinDate = new(1900, 1, 1);

    /// <summary>Last calendar day a user series may hold (also accepts forecast series). Same origin as <see cref="MinDate"/>.</summary>
    public static readonly DateTime MaxDate = new(2100, 12, 31);

    /// <summary>
    /// Most bytes of one time-series file. At most about 120 bytes per row (date 10, four numbers of at most 20, volume at most 20, five separators, CRLF 2)
    /// times <see cref="MaxRowsPerImport"/> is 9,000,000 bytes (about 8.6 MiB), rounded up to the next power of two (2^24). Derived by arithmetic, not measured.
    /// </summary>
    public const long MaxTimeSeriesFileBytes = 16_777_216;

    /// <summary>
    /// Most data rows of one file. The range <see cref="MinDate"/> to <see cref="MaxDate"/> holds 73,414 calendar days (a difference of 73,413 days) and duplicate dates are
    /// rejected, so a daily series cannot hold more rows; 75,000 adds a margin. About 80 bytes per bar in memory (DateTime 8, four decimals 64, long 8) times 75,000 is about 5.7 MiB.
    /// Derived from the date range, not measured.
    /// </summary>
    public const int MaxRowsPerImport = 75_000;

    /// <summary>Most bars of a series after a merge. Same physical bound as <see cref="MaxRowsPerImport"/> (dates strictly ascending inside the range); the date-range check normally fires first.</summary>
    public const int MaxTotalSeriesRows = 75_000;

    /// <summary>Most bytes of a metadata file: 104 fields of 10,000 characters at 4 bytes of UTF-8 is about 4.0 MiB. Derived by arithmetic, not measured.</summary>
    public const long MaxMetadataFileBytes = 4_194_304;

    /// <summary>Longest text of the Notes field (the owner's specification value; no existing constant for it was found).</summary>
    public const int MaxNotesTextLength = 10_000;

    /// <summary>Longest text of every metadata field except Notes (the owner's specification value).</summary>
    public const int MaxMetadataTextLength = 256;

    /// <summary>How many row errors a result lists (the size of the list on screen). The total number of errors is counted separately.</summary>
    public const int MaxReportedRowErrors = 100;

    /// <summary>
    /// Most user series. The registry file holds about 150 bytes per series (150 KB at the limit) and is read on every list refresh; every series is four files
    /// (D1, W1, MN1, metadata). Not measured.
    /// </summary>
    public const int MaxUserSeriesCount = 1_000;

    /// <summary>Deepest nesting a JSON file may have (an array of flat objects needs 2; the margin is the specification value).</summary>
    public const int MaxJsonDepth = 8;
}
