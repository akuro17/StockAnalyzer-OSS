using System.Text;

namespace StockAnalyzer.Core.Models.UserSeries;

/// <summary>
/// The closed set of reasons the user time-series import refuses a file, a symbol or an option. Each member has a stable text code (<see cref="UserSeriesErrorCodes.ToCode"/>)
/// such as <c>ERR_DATE_FORMAT</c>. A reason is never repaired silently.
/// </summary>
public enum UserSeriesErrorCode
{
    FormatUnknown,
    EncodingInvalid,
    ImportSizeExceeded,
    RowLimitExceeded,
    SeriesRowLimitExceeded,
    CsvMalformed,
    JsonMalformed,
    MappingMissingColumn,
    MappingAmbiguous,
    RowColumnCount,
    DateFormat,
    DateOutOfRange,
    NumberFormat,
    CellEmpty,
    OhlcvInvariant,
    NoValidRows,
    DuplicateIncomingTimestamp,
    IncomingNotSorted,
    SymbolInvalid,
    SymbolConflictMarketData,
    SymbolExists,
    NotUserOwnedSeries,
    ExistingSeriesReadFailed,
    ExistingSeriesChanged,
    InvalidOptionCombination,
    TargetIndexOutOfRange,
    InsertTimestampOrder,
    DuplicateTimestamp,
    TimestampUnderflow,
    TimestampOverflow,
    InsertGapInsufficient,
    InsertGapNotApplicable,
    StorageReadOnly,
    RegistryUnreadable,
    UserSeriesLimit,
    WriteVerifyFailed,
    TimeframeGenerationFailed,
    MetadataWriteFailed,
    MetadataFieldInvalid,
}

/// <summary>The text form of <see cref="UserSeriesErrorCode"/>: the member name in upper snake case with the <c>ERR_</c> prefix.</summary>
public static class UserSeriesErrorCodes
{
    private const string Prefix = "ERR_";

    private static readonly Dictionary<UserSeriesErrorCode, string> Codes = BuildCodes();

    /// <summary>The stable text code, for example <c>ERR_ROW_COLUMN_COUNT</c> for <see cref="UserSeriesErrorCode.RowColumnCount"/>.</summary>
    public static string ToCode(UserSeriesErrorCode code) => Codes[code];

    private static Dictionary<UserSeriesErrorCode, string> BuildCodes()
    {
        var codes = new Dictionary<UserSeriesErrorCode, string>();
        foreach (UserSeriesErrorCode code in Enum.GetValues<UserSeriesErrorCode>())
        {
            codes.Add(code, Prefix + ToUpperSnake(code.ToString()));
        }

        return codes;
    }

    private static string ToUpperSnake(string name)
    {
        var text = new StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
            {
                text.Append('_');
            }

            text.Append(char.ToUpperInvariant(name[i]));
        }

        return text.ToString();
    }
}
