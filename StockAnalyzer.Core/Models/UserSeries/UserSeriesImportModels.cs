namespace StockAnalyzer.Core.Models.UserSeries;

/// <summary>How the bytes of a time-series file are laid out.</summary>
public enum UserSeriesFileFormat
{
    /// <summary>Comma separated values (RFC 4180).</summary>
    Csv,

    /// <summary>Tab separated values (RFC 4180 quoting).</summary>
    Tsv,

    /// <summary>A JSON array of objects.</summary>
    Json,
}

/// <summary>What the parser does with a row that breaks a cell rule.</summary>
public enum UserSeriesInvalidRowPolicy
{
    /// <summary>One bad row rejects the whole import (the default).</summary>
    AbortAll,

    /// <summary>Bad rows are left out and counted; at least one valid row is still required.</summary>
    SkipInvalidRows,
}

/// <summary>
/// The column of each logical field, as zero-based indexes of the columns of a CSV or TSV file. It replaces the automatic recognition by header name
/// (the way to resolve <see cref="UserSeriesErrorCode.MappingAmbiguous"/>).
/// </summary>
/// <param name="Volume">The volume column; null when the file has none (every volume is then 0).</param>
public sealed record UserSeriesColumnMapping(int Date, int Open, int High, int Low, int Close, int? Volume)
{
    /// <summary>
    /// The value of <see cref="Date"/> that means "no date column is read; the dates are generated". It is valid only together with
    /// <see cref="UserSeriesParseOptions.ProvisionalStartDate"/>; without it the mapping is refused as a missing column.
    /// </summary>
    public const int GeneratedDateColumn = -1;
}

/// <summary>What the caller decides about reading one file.</summary>
public sealed record UserSeriesParseOptions
{
    /// <summary>The layout of the file; null takes it from the file extension (an unknown extension is <see cref="UserSeriesErrorCode.FormatUnknown"/>).</summary>
    public UserSeriesFileFormat? Format { get; init; }

    /// <summary>
    /// Whether the first non-empty row is a header. Null decides by the first cell: a date means no header, anything else a header.
    /// Not used by JSON.
    /// </summary>
    public bool? HasHeader { get; init; }

    /// <summary>The columns chosen by the user; null recognizes them by header name (or, without a header, by the fixed order Date, Open, High, Low, Close[, Volume]).</summary>
    public UserSeriesColumnMapping? Mapping { get; init; }

    public UserSeriesInvalidRowPolicy InvalidRowPolicy { get; init; } = UserSeriesInvalidRowPolicy.AbortAll;

    /// <summary>
    /// When set, the dates are generated instead of read. The top row is the newest: the k-th valid row from the top (k = 0, 1, ...; rows left out under
    /// <see cref="UserSeriesInvalidRowPolicy.SkipInvalidRows"/> do not count) gets the day <c>ProvisionalStartDate.Date - k</c> calendar days, and
    /// <see cref="UserSeriesParseResult.Bars"/> holds them oldest first.
    /// The date cells are not validated and the date column need not exist; a date column the mapping still names (or a unique header
    /// <c>Date</c>) is read only to fill <see cref="UserSeriesParseResult.HasTimeOfDay"/>, <see cref="UserSeriesParseResult.IsIntraday"/>
    /// and <see cref="UserSeriesParseResult.FirstDateCell"/>. A generated day outside the allowed range refuses the file
    /// (<see cref="UserSeriesErrorCode.DateOutOfRange"/>). Null (the default) reads the dates as written.
    /// </summary>
    public DateTime? ProvisionalStartDate { get; init; }

    /// <summary>
    /// Used only with <see cref="ProvisionalStartDate"/>: true when the file lists the oldest row first. The start day is then the day of the bottom valid row, and
    /// every row above it is one day earlier. False (the default) reads the file newest first.
    /// </summary>
    public bool ProvisionalOldestFirst { get; init; }
}

/// <summary>One reason a file or a row was refused.</summary>
/// <param name="Position">
/// The place: the 1-based physical line for CSV and TSV (the header is line 1), the 1-based element of the array for JSON,
/// and 0 when the reason concerns the whole file.
/// </param>
/// <param name="Detail">A short English description with the offending value or column; the dialog shows it next to the code.</param>
public sealed record UserSeriesRowError(int Position, UserSeriesErrorCode Code, string Detail);

/// <summary>The result of reading one time-series file. Nothing is sorted or repaired; the merge engine decides about order and duplicates.</summary>
public sealed record UserSeriesParseResult
{
    /// <summary>True when the file is usable: no file-level error, no row error under <see cref="UserSeriesInvalidRowPolicy.AbortAll"/> and at least one bar.</summary>
    public bool Succeeded { get; init; }

    /// <summary>The valid bars in file order (empty when not <see cref="Succeeded"/>).</summary>
    public IReadOnlyList<CandleData> Bars { get; init; } = Array.Empty<CandleData>();

    /// <summary>True when the dates of <see cref="Bars"/> strictly ascend.</summary>
    public bool IsStrictlyAscending { get; init; }

    /// <summary>The dates that occur more than once in <see cref="Bars"/>, each once, in order of first repetition.</summary>
    public IReadOnlyList<DateTime> DuplicateDates { get; init; } = Array.Empty<DateTime>();

    /// <summary>The first <see cref="UserSeriesImportLimits.MaxReportedRowErrors"/> errors in file order.</summary>
    public IReadOnlyList<UserSeriesRowError> Errors { get; init; } = Array.Empty<UserSeriesRowError>();

    /// <summary>How many errors were found in all (at least <c>Errors.Count</c>).</summary>
    public int TotalErrorCount { get; init; }

    /// <summary>The distinct reasons among all errors, in the order they were first found.</summary>
    public IReadOnlyList<UserSeriesErrorCode> ErrorCodes { get; init; } = Array.Empty<UserSeriesErrorCode>();

    /// <summary>How many data rows (or array elements) the file holds.</summary>
    public int DataRowCount { get; init; }

    /// <summary>How many rows were left out under <see cref="UserSeriesInvalidRowPolicy.SkipInvalidRows"/>.</summary>
    public int SkippedRowCount { get; init; }

    /// <summary>How many empty volume cells were read as 0.</summary>
    public int VolumeDefaultedCount { get; init; }

    /// <summary>How many columns (or JSON keys) match no field and were ignored.</summary>
    public int UnknownColumnCount { get; init; }

    /// <summary>The layout that was read.</summary>
    public UserSeriesFileFormat? Format { get; init; }

    /// <summary>Whether the first row was read as a header (always false for JSON).</summary>
    public bool HasHeader { get; init; }

    /// <summary>The header cells (empty without a header and for JSON); the dialog lists them when the user has to choose columns.</summary>
    public IReadOnlyList<string> Headers { get; init; } = Array.Empty<string>();

    /// <summary>The columns that were read (null for JSON and when the mapping failed).</summary>
    public UserSeriesColumnMapping? Mapping { get; init; }

    /// <summary>True when some valid row has a date cell with a time of day (the time is dropped; only the written day counts).</summary>
    public bool HasTimeOfDay { get; init; }

    /// <summary>
    /// True when <see cref="HasTimeOfDay"/> and at least one calendar day occurs in two or more valid rows whose date cells carry a time of day
    /// (an intraday file; a file with repeated days and no time of day is not intraday and keeps the duplicate-date handling).
    /// </summary>
    public bool IsIntraday { get; init; }

    /// <summary>True when the dates were generated from <see cref="UserSeriesParseOptions.ProvisionalStartDate"/>.</summary>
    public bool DatesGenerated { get; init; }

    /// <summary>The calendar day written in the date cell of the first valid row; null when that cell is missing or not a date.</summary>
    public DateTime? FirstDateCell { get; init; }
}

/// <summary>
/// The text fields a user may import for a series. The set is closed: ShortName, LongName, Region, Sector, Industry, Currency, Tag, Notes and Reminder.
/// A field that is null is not written.
/// </summary>
public sealed record UserSeriesMetadataInput
{
    public string? ShortName { get; init; }

    public string? LongName { get; init; }

    public string? Region { get; init; }

    public string? Sector { get; init; }

    public string? Industry { get; init; }

    public string? Currency { get; init; }

    public string? Tag { get; init; }

    public string? Notes { get; init; }

    public string? Reminder { get; init; }

    /// <summary>True when no field is set.</summary>
    public bool IsEmpty =>
        ShortName is null && LongName is null && Region is null && Sector is null && Industry is null
        && Currency is null && Tag is null && Notes is null && Reminder is null;
}

/// <summary>One reason a metadata field was refused.</summary>
/// <param name="Field">The field name (<c>Notes</c>), or the empty string when the reason concerns the whole file.</param>
public sealed record UserSeriesFieldError(string Field, UserSeriesErrorCode Code, string Detail);

/// <summary>The result of reading a metadata file.</summary>
public sealed record UserSeriesMetadataParseResult
{
    /// <summary>True when there is no error; <see cref="Fields"/> is then usable.</summary>
    public bool Succeeded { get; init; }

    public UserSeriesMetadataInput Fields { get; init; } = new();

    /// <summary>Keys of the file that are not one of the nine fields. They are ignored; the dialog warns about them.</summary>
    public IReadOnlyList<string> UnknownKeys { get; init; } = Array.Empty<string>();

    public IReadOnlyList<UserSeriesFieldError> Errors { get; init; } = Array.Empty<UserSeriesFieldError>();
}
