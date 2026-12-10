using System;
using System.Linq;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Models;

public sealed class UserSeriesImportLimitsTests
{
    // The range 1900-01-01 to 2100-12-31 holds 73,414 calendar days (a difference of 73,413); a daily series cannot hold more rows.
    private const int CalendarDaysInRange = 73_414;
    private const int BytesPerRowBound = 120;

    [Fact]
    public void TheDateRangeHolds73414CalendarDays()
    {
        Assert.Equal(CalendarDaysInRange, (UserSeriesImportLimits.MaxDate - UserSeriesImportLimits.MinDate).Days + 1);
        Assert.Equal(new DateTime(1900, 1, 1), UserSeriesImportLimits.MinDate);
        Assert.Equal(new DateTime(2100, 12, 31), UserSeriesImportLimits.MaxDate);
    }

    [Fact]
    public void TheRowLimitsReachEveryDayOfTheRangeAndNoMuchMore()
    {
        Assert.True(UserSeriesImportLimits.MaxRowsPerImport >= CalendarDaysInRange);
        Assert.True(UserSeriesImportLimits.MaxTotalSeriesRows >= CalendarDaysInRange);
        Assert.True(UserSeriesImportLimits.MaxRowsPerImport < 2 * CalendarDaysInRange, "a limit far above the range would no longer be derived from it");
        Assert.Equal(75_000, UserSeriesImportLimits.MaxRowsPerImport);
        Assert.Equal(75_000, UserSeriesImportLimits.MaxTotalSeriesRows);
    }

    [Fact]
    public void TheFileLimitIsAPowerOfTwoThatHoldsEveryRowAtItsBound()
    {
        long bytes = UserSeriesImportLimits.MaxTimeSeriesFileBytes;

        Assert.Equal(16_777_216L, bytes);
        Assert.Equal(0L, bytes & (bytes - 1));
        Assert.True(bytes >= (long)UserSeriesImportLimits.MaxRowsPerImport * BytesPerRowBound);
        Assert.True(bytes / 2 < (long)UserSeriesImportLimits.MaxRowsPerImport * BytesPerRowBound, "the next smaller power of two would be enough: the limit would be too loose");
    }

    [Fact]
    public void TheOtherBoundsKeepTheirSpecifiedValues()
    {
        Assert.Equal(4_194_304L, UserSeriesImportLimits.MaxMetadataFileBytes);
        Assert.Equal(10_000, UserSeriesImportLimits.MaxNotesTextLength);
        Assert.Equal(256, UserSeriesImportLimits.MaxMetadataTextLength);
        Assert.Equal(100, UserSeriesImportLimits.MaxReportedRowErrors);
        Assert.Equal(1_000, UserSeriesImportLimits.MaxUserSeriesCount);
        Assert.Equal(8, UserSeriesImportLimits.MaxJsonDepth);
    }

    [Fact]
    public void TheReservedPrefixAndTheNameLengthAreDefinedOnce()
    {
        Assert.Equal("USR-", UserSeriesSymbolPolicy.ReservedPrefix);
        Assert.Equal(12, UserSeriesSymbolPolicy.MaxNameLength);
        Assert.Equal(1, UserSeriesSymbolPolicy.MinNameLength);
    }

    [Fact]
    public void TheErrorCodesAreTheClosedSetWithStableTexts()
    {
        string[] expected =
        {
            "ERR_FORMAT_UNKNOWN", "ERR_ENCODING_INVALID", "ERR_IMPORT_SIZE_EXCEEDED", "ERR_ROW_LIMIT_EXCEEDED", "ERR_SERIES_ROW_LIMIT_EXCEEDED",
            "ERR_CSV_MALFORMED", "ERR_JSON_MALFORMED", "ERR_MAPPING_MISSING_COLUMN", "ERR_MAPPING_AMBIGUOUS", "ERR_ROW_COLUMN_COUNT",
            "ERR_DATE_FORMAT", "ERR_DATE_OUT_OF_RANGE", "ERR_NUMBER_FORMAT", "ERR_CELL_EMPTY", "ERR_OHLCV_INVARIANT", "ERR_NO_VALID_ROWS",
            "ERR_DUPLICATE_INCOMING_TIMESTAMP", "ERR_INCOMING_NOT_SORTED", "ERR_SYMBOL_INVALID", "ERR_SYMBOL_CONFLICT_MARKET_DATA",
            "ERR_SYMBOL_EXISTS", "ERR_NOT_USER_OWNED_SERIES", "ERR_EXISTING_SERIES_READ_FAILED", "ERR_EXISTING_SERIES_CHANGED",
            "ERR_INVALID_OPTION_COMBINATION", "ERR_TARGET_INDEX_OUT_OF_RANGE", "ERR_INSERT_TIMESTAMP_ORDER", "ERR_DUPLICATE_TIMESTAMP",
            "ERR_TIMESTAMP_UNDERFLOW", "ERR_TIMESTAMP_OVERFLOW", "ERR_INSERT_GAP_INSUFFICIENT", "ERR_INSERT_GAP_NOT_APPLICABLE",
            "ERR_STORAGE_READ_ONLY", "ERR_REGISTRY_UNREADABLE", "ERR_USER_SERIES_LIMIT", "ERR_WRITE_VERIFY_FAILED",
            "ERR_TIMEFRAME_GENERATION_FAILED", "ERR_METADATA_WRITE_FAILED", "ERR_METADATA_FIELD_INVALID",
        };

        string[] actual = Enum.GetValues<UserSeriesErrorCode>().Select(UserSeriesErrorCodes.ToCode).ToArray();

        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected.OrderBy(static x => x, StringComparer.Ordinal), actual.OrderBy(static x => x, StringComparer.Ordinal));
        Assert.Equal(actual.Length, actual.Distinct().Count());
    }
}
