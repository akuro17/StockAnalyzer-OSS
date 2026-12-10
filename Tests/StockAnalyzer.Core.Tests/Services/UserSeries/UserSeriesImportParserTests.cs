using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

public sealed class UserSeriesImportParserTests
{
    private const string Header = "Date,Open,High,Low,Close,Volume";
    private static readonly UserSeriesImportParser Parser = new();

    private static UserSeriesParseResult Parse(string text, UserSeriesFileFormat format = UserSeriesFileFormat.Csv, UserSeriesParseOptions? options = null) =>
        Parser.Parse(Encoding.UTF8.GetBytes(text), (options ?? new UserSeriesParseOptions()) with { Format = format });

    private static string Csv(params string[] lines) => string.Join("\n", lines);

    private static string Row(string date, string o = "10", string h = "12", string l = "9", string c = "11", string v = "1000") => $"{date},{o},{h},{l},{c},{v}";

    // ---- a plain file -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AFileWithAHeader_IsReadBarByBar()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02"), Row("2026-03-03", "11", "13", "10", "12", "2000")));

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.TotalErrorCount);
        Assert.True(result.HasHeader);
        Assert.Equal(2, result.DataRowCount);
        Assert.Equal(new CandleData(new DateTime(2026, 3, 2), 10m, 12m, 9m, 11m, 1000), result.Bars[0]);
        Assert.Equal(new CandleData(new DateTime(2026, 3, 3), 11m, 13m, 10m, 12m, 2000), result.Bars[1]);
        Assert.True(result.IsStrictlyAscending);
        Assert.Empty(result.DuplicateDates);
        Assert.Equal(new UserSeriesColumnMapping(0, 1, 2, 3, 4, 5), result.Mapping);
    }

    [Fact]
    public void YahooColumns_AreReadAndTheAdjustedCloseIsIgnored()
    {
        string text = Csv("Date,Open,High,Low,Close,Adj Close,Volume", "2026-03-02,10,12,9,11,10.5,1000");

        UserSeriesParseResult result = Parse(text);

        Assert.True(result.Succeeded);
        Assert.Equal(11m, result.Bars[0].Close);
        Assert.Equal(1000, result.Bars[0].Volume);
        Assert.Equal(0, result.UnknownColumnCount);
    }

    [Fact]
    public void AColumnThatMatchesNoFieldIsIgnoredAndCounted()
    {
        UserSeriesParseResult result = Parse(Csv("Date,Open,High,Low,Close,Volume,Notes,Foo", "2026-03-02,10,12,9,11,1000,x,y"));

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.UnknownColumnCount);
    }

    [Theory]
    [InlineData("Timestamp,O,H,L,Last,Vol")]
    [InlineData("DATETIME,open,HIGH,Low,CLOSE,v")]
    [InlineData(" day , o , h , l , c , volume ")]
    [InlineData("date,Open_,Hi-gh,L ow,close,VOLUME")]
    public void HeaderNamesAreMatchedByAliasIgnoringCaseSpacesUnderscoresAndHyphens(string header)
    {
        UserSeriesParseResult result = Parse(Csv(header, Row("2026-03-02")));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Detail)));
        Assert.Equal(new UserSeriesColumnMapping(0, 1, 2, 3, 4, 5), result.Mapping);
    }

    [Fact]
    public void AColumnOrderThatDiffersFromTheUsualIsFollowedByTheHeader()
    {
        UserSeriesParseResult result = Parse(Csv("Close,Volume,Low,High,Open,Date", "11,1000,9,12,10,2026-03-02"));

        Assert.True(result.Succeeded);
        Assert.Equal(new CandleData(new DateTime(2026, 3, 2), 10m, 12m, 9m, 11m, 1000), result.Bars[0]);
    }

    [Fact]
    public void WithoutAVolumeColumn_EveryVolumeIsZeroAndNothingIsCountedAsDefaulted()
    {
        UserSeriesParseResult result = Parse(Csv("Date,Open,High,Low,Close", "2026-03-02,10,12,9,11"));

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Bars[0].Volume);
        Assert.Equal(0, result.VolumeDefaultedCount);
        Assert.Null(result.Mapping!.Volume);
    }

    // ---- header detection ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void WhenTheFirstCellIsADate_TheFileHasNoHeaderAndTheOrderIsFixed()
    {
        UserSeriesParseResult result = Parse(Csv(Row("2026-03-02"), Row("2026-03-03")));

        Assert.True(result.Succeeded);
        Assert.False(result.HasHeader);
        Assert.Equal(2, result.DataRowCount);
        Assert.Equal(new UserSeriesColumnMapping(0, 1, 2, 3, 4, 5), result.Mapping);
    }

    [Fact]
    public void WithoutAHeaderAndFiveColumns_ThereIsNoVolume()
    {
        UserSeriesParseResult result = Parse(Csv("2026-03-02,10,12,9,11"));

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Bars[0].Volume);
        Assert.Null(result.Mapping!.Volume);
    }

    [Fact]
    public void WithoutAHeaderAndFewerThanFiveColumns_TheMappingIsMissing()
    {
        UserSeriesParseResult result = Parse(Csv("2026-03-02,10,12,9"));

        Assert.False(result.Succeeded);
        Assert.Contains(UserSeriesErrorCode.MappingMissingColumn, result.ErrorCodes);
    }

    [Fact]
    public void TheCallerCanOverrideTheHeaderDecision()
    {
        // The first cell is not a date, but the caller says there is no header: the row is data and its date is refused.
        UserSeriesParseResult noHeader = Parse(Csv("Day1,10,12,9,11,1000"), options: new UserSeriesParseOptions { HasHeader = false });
        Assert.False(noHeader.HasHeader);
        Assert.Contains(UserSeriesErrorCode.DateFormat, noHeader.ErrorCodes);

        // The first cell is a date, but the caller says there is a header: the row is the header and no column matches.
        UserSeriesParseResult header = Parse(Csv(Row("2026-03-02"), Row("2026-03-03")), options: new UserSeriesParseOptions { HasHeader = true });
        Assert.True(header.HasHeader);
        Assert.Contains(UserSeriesErrorCode.MappingMissingColumn, header.ErrorCodes);
    }

    // ---- the column mapping -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void TwoColumnsForOneField_AreAmbiguous_AndTheCallerCanChooseOne()
    {
        string text = Csv("Date,Open,High,Low,Close,Last,Volume", "2026-03-02,10,12,9,11,11,1000");

        UserSeriesParseResult ambiguous = Parse(text);
        Assert.False(ambiguous.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.MappingAmbiguous }, ambiguous.ErrorCodes);
        Assert.Contains("Close", ambiguous.Errors[0].Detail);
        Assert.Equal(7, ambiguous.Headers.Count);

        UserSeriesParseResult chosen = Parse(text, options: new UserSeriesParseOptions { Mapping = new UserSeriesColumnMapping(0, 1, 2, 3, 5, 6) });
        Assert.True(chosen.Succeeded);
        Assert.Equal(11m, chosen.Bars[0].Close);
        Assert.Equal(1, chosen.UnknownColumnCount);
    }

    [Fact]
    public void AMissingRequiredColumn_IsReportedByName()
    {
        UserSeriesParseResult result = Parse(Csv("Date,Open,High,Volume", "2026-03-02,10,12,1000"));

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.MappingMissingColumn }, result.ErrorCodes);
        Assert.Contains("Low", result.Errors[0].Detail);
        Assert.Contains("Close", result.Errors[0].Detail);
    }

    [Theory]
    [InlineData(0, 1, 2, 3, 9, null)]      // outside the columns
    [InlineData(0, 1, 2, 3, -1, null)]
    public void AChosenColumnOutsideTheFile_IsAMissingColumn(int date, int open, int high, int low, int close, int? volume)
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02")), options: new UserSeriesParseOptions { Mapping = new UserSeriesColumnMapping(date, open, high, low, close, volume) });

        Assert.Equal(new[] { UserSeriesErrorCode.MappingMissingColumn }, result.ErrorCodes);
    }

    [Fact]
    public void TwoFieldsChosenOnOneColumn_AreAmbiguous()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02")), options: new UserSeriesParseOptions { Mapping = new UserSeriesColumnMapping(0, 1, 1, 3, 4, 5) });

        Assert.Equal(new[] { UserSeriesErrorCode.MappingAmbiguous }, result.ErrorCodes);
    }

    // ---- dates --------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("2026-03-02")]
    [InlineData("2026/03/02")]
    [InlineData("20260302")]
    [InlineData("2026-03-02T00:00:00")]
    [InlineData("2026-03-02T15:04:05.123")]
    [InlineData("2026-03-02 15:04:05")]
    [InlineData("2026-03-02T15:04")]
    [InlineData("2026-03-02T23:59:59Z")]
    [InlineData("2026-03-02T00:30:00+09:00")]        // Japan time: the calendar day as written, not the UTC day (March 1)
    [InlineData("2026-03-02T23:30:00-05:00")]        // the UTC day would be March 3
    [InlineData("  2026-03-02  ")]
    public void ADateIsTheCalendarDayAsWritten(string date)
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row(date)));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Detail)));
        Assert.Equal(new DateTime(2026, 3, 2), result.Bars[0].Timestamp);
    }

    [Theory]
    [InlineData("2026-02-30")]
    [InlineData("2026-13-01")]
    [InlineData("2026-00-10")]
    [InlineData("03/02/2026")]
    [InlineData("02-03-2026")]
    [InlineData("2026.03.02")]
    [InlineData("2026-3-2")]
    [InlineData("26-03-02")]
    [InlineData("45000")]                              // a spreadsheet serial number
    [InlineData("2026-03-02T25:00:00")]
    [InlineData("2026-03-02T10:61:00")]
    [InlineData("2026-03-02T10:00:60")]
    [InlineData("2026-03-02T10:00:00+15:00")]
    [InlineData("2026-03-02T10:00:00+0900")]
    [InlineData("2026-03-02T10:00:00ZZ")]
    [InlineData("2026-03-02x")]
    [InlineData("2026/03/02T10:00:00")]                // a time part exists only for the hyphen form
    [InlineData("0000-01-01")]
    [InlineData("abc")]
    public void ATextThatIsNotADateFormat_IsRefused(string date)
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row(date)), options: new UserSeriesParseOptions { HasHeader = true });

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.DateFormat }, result.ErrorCodes);
        Assert.Equal(2, result.Errors[0].Position);
    }

    [Theory]
    [InlineData("1899-12-31")]
    [InlineData("2101-01-01")]
    [InlineData("0001-01-02")]
    public void ADateOutsideTheRange_IsRefused(string date)
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row(date)), options: new UserSeriesParseOptions { HasHeader = true });

        Assert.Equal(new[] { UserSeriesErrorCode.DateOutOfRange }, result.ErrorCodes);
    }

    [Theory]
    [InlineData("1900-01-01")]
    [InlineData("2100-12-31")]
    public void TheFirstAndTheLastDayOfTheRange_AreAccepted(string date)
    {
        Assert.True(Parse(Csv(Header, Row(date)), options: new UserSeriesParseOptions { HasHeader = true }).Succeeded);
    }

    // ---- prices and volume -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("1,000.5", UserSeriesErrorCode.NumberFormat)]   // quoted below: a thousands separator
    [InlineData("1e3", UserSeriesErrorCode.NumberFormat)]
    [InlineData("$10", UserSeriesErrorCode.NumberFormat)]
    [InlineData("(5)", UserSeriesErrorCode.NumberFormat)]
    [InlineData("abc", UserSeriesErrorCode.NumberFormat)]
    [InlineData("1 0", UserSeriesErrorCode.NumberFormat)]
    [InlineData("NaN", UserSeriesErrorCode.NumberFormat)]
    [InlineData("", UserSeriesErrorCode.CellEmpty)]
    [InlineData("  ", UserSeriesErrorCode.CellEmpty)]
    public void APriceThatIsNotAPlainDecimal_IsRefused(string close, UserSeriesErrorCode expected)
    {
        string line = $"2026-03-02,10,12,9,\"{close}\",1000";

        UserSeriesParseResult result = Parse(Csv(Header, line));

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { expected }, result.ErrorCodes);
        Assert.Contains("Close", result.Errors[0].Detail);
    }

    [Theory]
    [InlineData("10", "10")]
    [InlineData("10.25", "10.25")]
    [InlineData("+10", "10")]
    [InlineData(" 10 ", "10")]
    [InlineData("0.0001", "0.0001")]
    [InlineData(".5", "0.5")]
    [InlineData("1000000000000.123456", "1000000000000.123456")]
    public void APlainDecimalPriceIsAccepted(string price, string expected)
    {
        // Open = High = Low = Close keeps the bar valid for any positive price.
        string quoted = $"\"{price}\"";

        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02", quoted, quoted, quoted, quoted)));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Detail)));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), result.Bars[0].Close);
    }

    [Theory]
    [InlineData("1000", 1000)]
    [InlineData("1000.0", 1000)]
    [InlineData("1000.000", 1000)]
    [InlineData("0", 0)]
    [InlineData(" 42 ", 42)]
    public void AnIntegerVolume_IsAccepted(string volume, long expected)
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02", v: volume)));

        Assert.True(result.Succeeded);
        Assert.Equal(expected, result.Bars[0].Volume);
    }

    [Theory]
    [InlineData("1000.5")]
    [InlineData("1000.")]
    [InlineData("1e3")]
    [InlineData("12x")]
    [InlineData("9223372036854775808")]
    public void AVolumeThatIsNotAnInteger_IsRefused(string volume)
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02", v: volume)));

        Assert.Equal(new[] { UserSeriesErrorCode.NumberFormat }, result.ErrorCodes);
        Assert.Contains("Volume", result.Errors[0].Detail);
    }

    [Fact]
    public void AnEmptyVolumeCell_IsZeroAndCounted()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02", v: ""), Row("2026-03-03"), Row("2026-03-04", v: "")));

        Assert.True(result.Succeeded);
        Assert.Equal(new long[] { 0, 1000, 0 }, result.Bars.Select(b => b.Volume).ToArray());
        Assert.Equal(2, result.VolumeDefaultedCount);
    }

    [Theory]
    [InlineData("10", "9", "9", "11", UserSeriesErrorCode.OhlcvInvariant)]     // high below low
    [InlineData("0", "12", "9", "11", UserSeriesErrorCode.OhlcvInvariant)]     // a zero price
    [InlineData("-1", "12", "9", "11", UserSeriesErrorCode.OhlcvInvariant)]
    [InlineData("13", "12", "9", "11", UserSeriesErrorCode.OhlcvInvariant)]    // open above high
    public void ABarThatBreaksTheOhlcInvariant_IsRefusedWithTheViolation(string o, string h, string l, string c, UserSeriesErrorCode expected)
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02", o, h, l, c)));

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { expected }, result.ErrorCodes);
        Assert.Equal(2, result.Errors[0].Position);
    }

    [Fact]
    public void ANegativeVolume_BreaksTheInvariant()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02", v: "-5")));

        Assert.Equal(new[] { UserSeriesErrorCode.OhlcvInvariant }, result.ErrorCodes);
    }

    // ---- rows ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ARowWithAnotherNumberOfCells_IsRefusedWithItsLine()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02"), "2026-03-03,10,12,9,11", Row("2026-03-04")));

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.RowColumnCount }, result.ErrorCodes);
        Assert.Equal(3, result.Errors[0].Position);
    }

    [Fact]
    public void BlankLinesAreIgnored_AndPhysicalLineNumbersStillCountThem()
    {
        UserSeriesParseResult result = Parse("Date,Open,High,Low,Close,Volume\n\n2026-03-02,10,12,9,11,1000\n   \n2026-03-03,10,12,9,x,1000\n");

        Assert.Equal(new[] { UserSeriesErrorCode.NumberFormat }, result.ErrorCodes);
        Assert.Equal(5, result.Errors[0].Position);
        Assert.Equal(2, result.DataRowCount);
    }

    [Fact]
    public void AQuotedCellWithALineBreak_CountsTheBreakInTheLineNumbers()
    {
        string text = "Date,Open,High,Low,Close,Volume\n2026-03-02,10,12,9,11,\"10\n00\"\n2026-03-03,10,12,9,x,1000";

        UserSeriesParseResult result = Parse(text);

        Assert.Equal(new[] { UserSeriesErrorCode.NumberFormat, UserSeriesErrorCode.NumberFormat }, result.Errors.Select(e => e.Code).ToArray());
        Assert.Equal(new[] { 2, 4 }, result.Errors.Select(e => e.Position).ToArray());
    }

    [Fact]
    public void ADuplicateDateAndADescendingOrder_AreReportedNotFixed()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-04"), Row("2026-03-02"), Row("2026-03-04"), Row("2026-03-04")));

        Assert.True(result.Succeeded);
        Assert.False(result.IsStrictlyAscending);
        Assert.Equal(new[] { new DateTime(2026, 3, 4) }, result.DuplicateDates);
        Assert.Equal(4, result.Bars.Count);
        Assert.Equal(new DateTime(2026, 3, 4), result.Bars[0].Timestamp);
    }

    [Fact]
    public void AnAscendingFileWithoutDuplicates_SaysSo()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02"), Row("2026-03-03")));

        Assert.True(result.IsStrictlyAscending);
        Assert.Empty(result.DuplicateDates);
    }

    // ---- what to do with bad rows ----------------------------------------------------------------------------------------------------

    [Fact]
    public void AbortAll_RejectsTheWholeFileOnOneBadRow_AndReturnsNoBars()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02"), Row("2026-03-03", c: "x"), Row("2026-03-04")));

        Assert.False(result.Succeeded);
        Assert.Empty(result.Bars);
        Assert.Equal(1, result.TotalErrorCount);
        Assert.Equal(1, result.SkippedRowCount);
        Assert.Equal(3, result.Errors[0].Position);
    }

    [Fact]
    public void SkipInvalidRows_KeepsTheValidRowsAndCountsTheOthers()
    {
        var options = new UserSeriesParseOptions { InvalidRowPolicy = UserSeriesInvalidRowPolicy.SkipInvalidRows };

        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02"), Row("2026-03-03", c: "x"), Row("2026-03-04")), options: options);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Bars.Count);
        Assert.Equal(1, result.SkippedRowCount);
        Assert.Equal(1, result.TotalErrorCount);
        Assert.Equal(3, result.DataRowCount);
    }

    [Fact]
    public void SkipInvalidRows_WithNoValidRowLeft_IsRefused()
    {
        var options = new UserSeriesParseOptions { InvalidRowPolicy = UserSeriesInvalidRowPolicy.SkipInvalidRows };

        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02", c: "x"), Row("2026-03-03", c: "y")), options: options);

        Assert.False(result.Succeeded);
        Assert.Contains(UserSeriesErrorCode.NoValidRows, result.ErrorCodes);
    }

    [Fact]
    public void AFileWithOnlyAHeader_HasNoValidRow()
    {
        UserSeriesParseResult result = Parse(Header);

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.NoValidRows }, result.ErrorCodes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\n  \n")]
    public void AnEmptyFile_HasNoValidRow(string text)
    {
        UserSeriesParseResult result = Parse(text);

        Assert.Equal(new[] { UserSeriesErrorCode.NoValidRows }, result.ErrorCodes);
    }

    [Fact]
    public void OnlyTheFirstErrorsAreListed_AllOfThemAreCounted()
    {
        string[] lines = new[] { Header }.Concat(Enumerable.Range(0, 150).Select(_ => Row("2026-03-02", c: "x"))).ToArray();

        UserSeriesParseResult result = Parse(Csv(lines));

        Assert.Equal(UserSeriesImportLimits.MaxReportedRowErrors, result.Errors.Count);
        Assert.Equal(150, result.TotalErrorCount);
        Assert.Equal(150, result.SkippedRowCount);
    }

    [Fact]
    public void ARowCanHaveSeveralErrors_EachOneCountsAndTheRowIsSkippedOnce()
    {
        var options = new UserSeriesParseOptions { InvalidRowPolicy = UserSeriesInvalidRowPolicy.SkipInvalidRows };

        UserSeriesParseResult result = Parse(Csv(Header, Row("bad", o: "x", c: "y"), Row("2026-03-02")), options: options);

        Assert.Equal(3, result.TotalErrorCount);
        Assert.Equal(1, result.SkippedRowCount);
        Assert.Equal(1, result.Bars.Count);
    }

    // ---- limits -------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MoreRowsThanTheLimit_AreRefusedAtTheFirstRowOverIt()
    {
        string row = Row("2026-03-02");
        var text = new StringBuilder(Header).Append('\n');
        for (int i = 0; i < UserSeriesImportLimits.MaxRowsPerImport + 1; i++)
        {
            text.Append(row).Append('\n');
        }

        UserSeriesParseResult result = Parse(text.ToString());

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.RowLimitExceeded }, result.ErrorCodes);
        Assert.Equal(UserSeriesImportLimits.MaxRowsPerImport + 2, result.Errors[0].Position);
    }

    [Fact]
    public void ExactlyTheRowLimit_IsAccepted()
    {
        string row = Row("2026-03-02");
        var text = new StringBuilder(Header).Append('\n');
        for (int i = 0; i < UserSeriesImportLimits.MaxRowsPerImport; i++)
        {
            text.Append(row).Append('\n');
        }

        UserSeriesParseResult result = Parse(text.ToString());

        Assert.True(result.Succeeded);
        Assert.Equal(UserSeriesImportLimits.MaxRowsPerImport, result.Bars.Count);
        Assert.Single(result.DuplicateDates);   // every row has the same date: it is reported, not repaired
    }

    [Fact]
    public void AFileOverTheSizeLimit_IsRefusedBeforeItIsDecoded()
    {
        byte[] content = new byte[UserSeriesImportLimits.MaxTimeSeriesFileBytes + 1];
        Array.Fill(content, (byte)0xFF);   // not valid UTF-8: the size check must come first

        UserSeriesParseResult result = Parser.Parse(content, new UserSeriesParseOptions { Format = UserSeriesFileFormat.Csv });

        Assert.Equal(new[] { UserSeriesErrorCode.ImportSizeExceeded }, result.ErrorCodes);
    }

    // ---- encodings ----------------------------------------------------------------------------------------------------------------------

    private static byte[] WithBom(Encoding encoding, string text) => encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();

    [Fact]
    public void ABomChoosesUtf8Utf16LittleEndianOrUtf16BigEndian()
    {
        string text = Csv(Header, Row("2026-03-02"));
        var options = new UserSeriesParseOptions { Format = UserSeriesFileFormat.Csv };

        foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true) })
        {
            UserSeriesParseResult result = Parser.Parse(WithBom(encoding, text), options);

            Assert.True(result.Succeeded, encoding.EncodingName);
            Assert.Equal(new DateTime(2026, 3, 2), result.Bars[0].Timestamp);
        }
    }

    [Fact]
    public void WithoutABom_TheBytesMustBeValidUtf8()
    {
        var options = new UserSeriesParseOptions { Format = UserSeriesFileFormat.Csv };
        byte[] shiftJis = Encoding.Latin1.GetBytes("Date,Open,High,Low,Close\n2026-03-02,10,12,9,11\n").Concat(new byte[] { 0x93, 0xFA }).ToArray();

        UserSeriesParseResult result = Parser.Parse(shiftJis, options);

        Assert.Equal(new[] { UserSeriesErrorCode.EncodingInvalid }, result.ErrorCodes);
        Assert.Contains("UTF-8", result.Errors[0].Detail);
    }

    [Fact]
    public void AnOddNumberOfUtf16Bytes_IsAnInvalidEncoding()
    {
        byte[] content = new byte[] { 0xFF, 0xFE, 0x44 };

        UserSeriesParseResult result = Parser.Parse(content, new UserSeriesParseOptions { Format = UserSeriesFileFormat.Csv });

        Assert.Equal(new[] { UserSeriesErrorCode.EncodingInvalid }, result.ErrorCodes);
    }

    // ---- layouts ------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("data.csv", UserSeriesFileFormat.Csv)]
    [InlineData("DATA.CSV", UserSeriesFileFormat.Csv)]
    [InlineData("data.tsv", UserSeriesFileFormat.Tsv)]
    [InlineData("data.txt", UserSeriesFileFormat.Tsv)]
    [InlineData("data.json", UserSeriesFileFormat.Json)]
    [InlineData(@"C:\folder.v2\data.csv", UserSeriesFileFormat.Csv)]
    public void TheFormatComesFromTheExtension(string fileName, UserSeriesFileFormat expected)
    {
        Assert.Equal(expected, Parser.DetectFormat(fileName));
    }

    [Theory]
    [InlineData("data.xlsx")]
    [InlineData("data")]
    [InlineData("")]
    public void AnUnknownExtensionHasNoFormat(string fileName)
    {
        Assert.Null(Parser.DetectFormat(fileName));
    }

    [Fact]
    public void ATabSeparatedFile_IsReadWithTheSameRules()
    {
        string text = "Date\tOpen\tHigh\tLow\tClose\tVolume\n2026-03-02\t10\t12\t9\t11\t1000";

        UserSeriesParseResult result = Parse(text, UserSeriesFileFormat.Tsv);

        Assert.True(result.Succeeded);
        Assert.Equal(11m, result.Bars[0].Close);
    }

    [Fact]
    public void ParsingWithoutAFormat_IsRefused()
    {
        UserSeriesParseResult result = Parser.Parse(Encoding.UTF8.GetBytes(Header), new UserSeriesParseOptions());

        Assert.Equal(new[] { UserSeriesErrorCode.FormatUnknown }, result.ErrorCodes);
    }

    [Fact]
    public void AMalformedCsv_IsRefusedWithTheLineOfTheProblem()
    {
        UserSeriesParseResult result = Parse("Date,Open,High,Low,Close\n2026-03-02,\"10,12,9,11\n");

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.CsvMalformed }, result.ErrorCodes);
        Assert.Equal(2, result.Errors[0].Position);
    }

    // ---- files --------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AFileIsReadByItsExtension()
    {
        string path = Path.Combine(Path.GetTempPath(), $"user-series-{Guid.NewGuid():N}.csv");
        await File.WriteAllTextAsync(path, Csv(Header, Row("2026-03-02")), new UTF8Encoding(true));
        try
        {
            UserSeriesParseResult result = await Parser.ParseFileAsync(path, new UserSeriesParseOptions());

            Assert.True(result.Succeeded);
            Assert.Equal(UserSeriesFileFormat.Csv, result.Format);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AFileWithAnUnknownExtension_NeedsAChosenFormat()
    {
        string path = Path.Combine(Path.GetTempPath(), $"user-series-{Guid.NewGuid():N}.dat");
        await File.WriteAllTextAsync(path, Csv(Header, Row("2026-03-02")));
        try
        {
            UserSeriesParseResult refused = await Parser.ParseFileAsync(path, new UserSeriesParseOptions());
            UserSeriesParseResult chosen = await Parser.ParseFileAsync(path, new UserSeriesParseOptions { Format = UserSeriesFileFormat.Csv });

            Assert.Equal(new[] { UserSeriesErrorCode.FormatUnknown }, refused.ErrorCodes);
            Assert.True(chosen.Succeeded);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AFileOverTheSizeLimit_IsRefusedWithoutBeingRead()
    {
        string path = Path.Combine(Path.GetTempPath(), $"user-series-{Guid.NewGuid():N}.csv");
        await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        {
            stream.SetLength(UserSeriesImportLimits.MaxTimeSeriesFileBytes + 1);
        }

        try
        {
            UserSeriesParseResult result = await Parser.ParseFileAsync(path, new UserSeriesParseOptions());

            Assert.Equal(new[] { UserSeriesErrorCode.ImportSizeExceeded }, result.ErrorCodes);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AMissingFile_ThrowsTheFileSystemException()
    {
        string path = Path.Combine(Path.GetTempPath(), $"user-series-{Guid.NewGuid():N}.csv");

        await Assert.ThrowsAsync<FileNotFoundException>(() => Parser.ParseFileAsync(path, new UserSeriesParseOptions()));
    }

    // ---- JSON ---------------------------------------------------------------------------------------------------------------------------

    private static UserSeriesParseResult Json(string text, UserSeriesParseOptions? options = null) => Parse(text, UserSeriesFileFormat.Json, options);

    [Fact]
    public void AJsonArrayOfObjects_IsRead_AndNumbersNeverGoThroughADouble()
    {
        // 123456789.123456789 has 18 significant digits: a double would turn it into 123456789.12345679.
        string text = """
            [
              {"Date":"2026-03-02","Open":123456789.123456789,"High":123456790.5,"Low":0.1,"Close":123456789.5,"Volume":1000},
              {"date":"2026-03-03","o":"10","h":"12","l":"9","c":"11","v":2000}
            ]
            """;

        UserSeriesParseResult result = Json(text);

        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Detail)));
        Assert.Equal(123456789.123456789m, result.Bars[0].Open);
        Assert.Equal(0.1m, result.Bars[0].Low);
        Assert.Equal(new CandleData(new DateTime(2026, 3, 3), 10m, 12m, 9m, 11m, 2000), result.Bars[1]);
        Assert.False(result.HasHeader);
        Assert.Null(result.Mapping);
    }

    [Fact]
    public void AJsonVolumeThatIsMissingIsZero_AndOneThatIsNullOrEmptyIsCounted()
    {
        string text = """
            [
              {"Date":"2026-03-02","Open":10,"High":12,"Low":9,"Close":11},
              {"Date":"2026-03-03","Open":10,"High":12,"Low":9,"Close":11,"Volume":null},
              {"Date":"2026-03-04","Open":10,"High":12,"Low":9,"Close":11,"Volume":""}
            ]
            """;

        UserSeriesParseResult result = Json(text);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.VolumeDefaultedCount);
        Assert.All(result.Bars, bar => Assert.Equal(0, bar.Volume));
    }

    [Fact]
    public void AJsonElementThatMissesARequiredKey_IsARowError_WithItsElementNumber()
    {
        string text = """[{"Date":"2026-03-02","Open":10,"High":12,"Low":9,"Close":11},{"Date":"2026-03-03","Open":10,"High":12,"Low":9}]""";

        UserSeriesParseResult result = Json(text);

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.MappingMissingColumn }, result.ErrorCodes);
        Assert.Equal(2, result.Errors[0].Position);
        Assert.Contains("Close", result.Errors[0].Detail);
    }

    [Fact]
    public void TwoJsonKeysForOneField_AreAmbiguous()
    {
        string text = """[{"Date":"2026-03-02","Open":10,"High":12,"Low":9,"Close":11,"Last":11}]""";

        UserSeriesParseResult result = Json(text);

        Assert.Equal(new[] { UserSeriesErrorCode.MappingAmbiguous }, result.ErrorCodes);
    }

    [Fact]
    public void JsonUnknownKeysAreCountedOncePerNameAndIgnoredKeysNotAtAll()
    {
        string text = """
            [
              {"Date":"2026-03-02","Open":10,"High":12,"Low":9,"Close":11,"Foo":1,"Adj Close":10.5},
              {"Date":"2026-03-03","Open":10,"High":12,"Low":9,"Close":11,"Foo":2,"Bar":3}
            ]
            """;

        UserSeriesParseResult result = Json(text);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.UnknownColumnCount);
    }

    [Theory]
    [InlineData("""{"Date":"2026-03-02"}""")]                       // an object at the top
    [InlineData("""[1, 2]""")]                                      // elements that are not objects
    [InlineData("[{\"Date\":\"2026-03-02\"")]                         // cut off
    [InlineData("""not json""")]
    [InlineData("")]
    public void JsonThatIsNotAnArrayOfObjects_IsRefused(string text)
    {
        UserSeriesParseResult result = Json(text, new UserSeriesParseOptions { InvalidRowPolicy = UserSeriesInvalidRowPolicy.AbortAll });

        Assert.False(result.Succeeded);
        Assert.Contains(UserSeriesErrorCode.JsonMalformed, result.ErrorCodes);
    }

    [Fact]
    public void JsonNestedDeeperThanTheLimit_IsRefused()
    {
        string text = "[" + new string('[', UserSeriesImportLimits.MaxJsonDepth) + new string(']', UserSeriesImportLimits.MaxJsonDepth) + "]";

        UserSeriesParseResult result = Json(text);

        Assert.Equal(new[] { UserSeriesErrorCode.JsonMalformed }, result.ErrorCodes);
        Assert.Equal(0, result.Errors[0].Position);
    }

    [Theory]
    [InlineData("1e2")]
    [InlineData("1E2")]
    public void AJsonNumberWithAnExponent_IsNotAPlainDecimal(string number)
    {
        string text = $$"""[{"Date":"2026-03-02","Open":10,"High":12,"Low":9,"Close":{{number}}}]""";

        UserSeriesParseResult result = Json(text);

        Assert.Equal(new[] { UserSeriesErrorCode.NumberFormat }, result.ErrorCodes);
    }

    [Theory]
    [InlineData("""true""")]
    [InlineData("""[1]""")]
    [InlineData("""{"a":1}""")]
    public void AJsonValueOfAnotherKind_IsNotAPrice(string value)
    {
        string text = $$"""[{"Date":"2026-03-02","Open":10,"High":12,"Low":9,"Close":{{value}}}]""";

        UserSeriesParseResult result = Json(text);

        Assert.Equal(new[] { UserSeriesErrorCode.NumberFormat }, result.ErrorCodes);
    }

    [Fact]
    public void AJsonDateGivenAsANumber_IsReadLikeTheText()
    {
        UserSeriesParseResult result = Json("""[{"Date":20260302,"Open":10,"High":12,"Low":9,"Close":11}]""");

        Assert.True(result.Succeeded);
        Assert.Equal(new DateTime(2026, 3, 2), result.Bars[0].Timestamp);
    }

    [Fact]
    public void ANonObjectElementIsARowError_AndSkipInvalidRowsKeepsTheRest()
    {
        var options = new UserSeriesParseOptions { InvalidRowPolicy = UserSeriesInvalidRowPolicy.SkipInvalidRows };

        UserSeriesParseResult result = Json("""[7, {"Date":"2026-03-02","Open":10,"High":12,"Low":9,"Close":11}]""", options);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.Bars.Count);
        Assert.Equal(1, result.SkippedRowCount);
        Assert.Equal(1, result.Errors[0].Position);
    }

    // ---- time of day and provisional dates (rework T2) -----------------------------------------------------------------------------------

    private static UserSeriesParseOptions Provisional(DateTime start, UserSeriesColumnMapping? mapping = null, bool? hasHeader = null, UserSeriesInvalidRowPolicy policy = UserSeriesInvalidRowPolicy.AbortAll) =>
        new() { ProvisionalStartDate = start, Mapping = mapping, HasHeader = hasHeader, InvalidRowPolicy = policy };

    [Fact]
    public void APlainFile_KeepsEveryOldResult_AndOnlyTheNewFlagsAreAdded()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02"), Row("2026-03-03")));

        Assert.True(result.Succeeded);
        Assert.False(result.HasTimeOfDay);
        Assert.False(result.IsIntraday);
        Assert.False(result.DatesGenerated);
        Assert.Equal(new DateTime(2026, 3, 2), result.FirstDateCell);
        Assert.Equal(new[] { new DateTime(2026, 3, 2), new DateTime(2026, 3, 3) }, result.Bars.Select(b => b.Timestamp));
    }

    [Fact]
    public void ADuplicateDateWithoutATimeOfDay_KeepsTheDuplicateAndIsNotIntraday()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("2026-03-02"), Row("2026-03-02")));

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { new DateTime(2026, 3, 2) }, result.DuplicateDates);
        Assert.False(result.HasTimeOfDay);
        Assert.False(result.IsIntraday);
    }

    [Theory]
    [InlineData("2026-03-02T09:00:00", "2026-03-03T09:00:00", true, false)]
    [InlineData("2026-03-02T09:00:00", "2026-03-02T10:00:00", true, true)]
    [InlineData("2026-03-02 09:00", "2026-03-02 10:00:00Z", true, true)]
    [InlineData("2026-03-02", "2026-03-02T10:00:00+09:00", true, false)]
    [InlineData("2026-03-02", "2026-03-03", false, false)]
    public void TheTimeOfDayFlags_FollowTheTruthTable(string first, string second, bool hasTime, bool intraday)
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row(first), Row(second)));

        Assert.True(result.Succeeded);
        Assert.Equal(hasTime, result.HasTimeOfDay);
        Assert.Equal(intraday, result.IsIntraday);
    }

    [Fact]
    public void ARowLeftOutUnderSkip_DoesNotCountForTheTimeOfDayFlags()
    {
        // The second timed row of 03-02 is invalid (High below Low) and skipped, so no day repeats among the valid timed rows.
        string text = Csv(Header, Row("2026-03-02T09:00:00"), Row("2026-03-02T10:00:00", h: "5"), Row("2026-03-03T09:00:00"));

        UserSeriesParseResult result = Parse(text, options: new UserSeriesParseOptions { InvalidRowPolicy = UserSeriesInvalidRowPolicy.SkipInvalidRows });

        Assert.True(result.HasTimeOfDay);
        Assert.False(result.IsIntraday);
    }

    [Fact]
    public void TheStartDate_IsTheTopRow_AndEveryRowBelowIsADayEarlier_WeekendsIncluded()
    {
        // 2026-03-09 is a Monday: the generated days run back through the weekend.
        UserSeriesParseResult result = Parse(Csv(Header, Row("x1"), Row("x2"), Row("x3"), Row("x4")), options: Provisional(new DateTime(2026, 3, 9)));

        Assert.True(result.Succeeded);
        Assert.True(result.DatesGenerated);
        Assert.Equal(new[] { new DateTime(2026, 3, 6), new DateTime(2026, 3, 7), new DateTime(2026, 3, 8), new DateTime(2026, 3, 9) }, result.Bars.Select(b => b.Timestamp));
        Assert.True(result.IsStrictlyAscending);
        Assert.Empty(result.DuplicateDates);
        Assert.Equal(new UserSeriesColumnMapping(0, 1, 2, 3, 4, 5), result.Mapping);
    }

    [Fact]
    public void AnIntradayFile_GetsOneDayPerRow_AndKeepsTheDetectionFlags()
    {
        string text = Csv(Header, Row("2026-03-02T09:00:00"), Row("2026-03-02T10:00:00"), Row("2026-03-02T11:00:00"));

        UserSeriesParseResult result = Parse(text, options: Provisional(new DateTime(2026, 3, 2)));

        Assert.True(result.Succeeded);
        Assert.True(result.DatesGenerated);
        Assert.True(result.HasTimeOfDay);
        Assert.True(result.IsIntraday);
        Assert.Equal(new DateTime(2026, 3, 2), result.FirstDateCell);
        Assert.Equal(new[] { new DateTime(2026, 2, 28), new DateTime(2026, 3, 1), new DateTime(2026, 3, 2) }, result.Bars.Select(b => b.Timestamp));
        Assert.Empty(result.DuplicateDates);
    }

    [Fact]
    public void TheGeneratedDay_CountsOnlyValidRows()
    {
        // Row 2 is invalid (High below Low) and skipped; the third row is the second valid one and gets start - 1.
        string text = Csv(Header, Row("a"), Row("b", h: "5"), Row("c"));

        UserSeriesParseResult result = Parse(text, options: Provisional(new DateTime(2026, 3, 2), policy: UserSeriesInvalidRowPolicy.SkipInvalidRows));

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.SkippedRowCount);
        Assert.Equal(new[] { new DateTime(2026, 3, 1), new DateTime(2026, 3, 2) }, result.Bars.Select(b => b.Timestamp));
    }

    [Fact]
    public void TheStartTimeOfDay_IsDropped_AndTheKindIsUnspecified()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("x")), options: Provisional(new DateTime(2026, 3, 2, 15, 30, 0, DateTimeKind.Utc)));

        Assert.Equal(new DateTime(2026, 3, 2), result.Bars[0].Timestamp);
        Assert.Equal(DateTimeKind.Unspecified, result.Bars[0].Timestamp.Kind);
    }

    [Fact]
    public void AGeneratedDayBelowTheRange_RefusesTheFile_AtTheFirstOffendingRow()
    {
        // The limit day is 1900-01-01: rows 1 and 2 fit, row 3 is the first outside.
        string text = Csv(Header, Row("a"), Row("b"), Row("c"), Row("d"));

        UserSeriesParseResult result = Parse(text, options: Provisional(UserSeriesImportLimits.MinDate.AddDays(1)));

        Assert.False(result.Succeeded);
        Assert.Empty(result.Bars);
        UserSeriesRowError error = Assert.Single(result.Errors);
        Assert.Equal(UserSeriesErrorCode.DateOutOfRange, error.Code);
        Assert.Equal(4, error.Position);
        Assert.Equal(1, result.TotalErrorCount);
    }

    [Theory]
    [InlineData(1899, 12, 31)]
    [InlineData(2101, 1, 1)]
    [InlineData(9999, 12, 31)]
    [InlineData(1, 1, 1)]
    public void AStartDayOutsideTheRange_RefusesTheFile_AtTheFirstRow(int year, int month, int day)
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("a"), Row("b")), options: Provisional(new DateTime(year, month, day)));

        Assert.False(result.Succeeded);
        UserSeriesRowError error = Assert.Single(result.Errors);
        Assert.Equal(UserSeriesErrorCode.DateOutOfRange, error.Code);
        Assert.Equal(2, error.Position);
    }

    [Fact]
    public void AGeneratedDayAtTheRangeLimits_IsAccepted()
    {
        Assert.True(Parse(Csv(Header, Row("a")), options: Provisional(UserSeriesImportLimits.MinDate)).Succeeded);
        Assert.True(Parse(Csv(Header, Row("a")), options: Provisional(UserSeriesImportLimits.MaxDate)).Succeeded);
    }

    [Fact]
    public void AFileWithoutADateColumn_IsReadFromTheHeader_WhenTheStartDateIsGiven()
    {
        string text = Csv("Open,High,Low,Close,Volume", "10,12,9,11,1000", "11,13,10,12,2000");

        UserSeriesParseResult result = Parse(text, options: Provisional(new DateTime(2026, 5, 1)));

        Assert.True(result.Succeeded);
        Assert.True(result.DatesGenerated);
        Assert.False(result.HasTimeOfDay);
        Assert.Null(result.FirstDateCell);
        Assert.Equal(new UserSeriesColumnMapping(UserSeriesColumnMapping.GeneratedDateColumn, 0, 1, 2, 3, 4), result.Mapping);
        Assert.Equal(new CandleData(new DateTime(2026, 4, 30), 11m, 13m, 10m, 12m, 2000), result.Bars[0]);
        Assert.Equal(new CandleData(new DateTime(2026, 5, 1), 10m, 12m, 9m, 11m, 1000), result.Bars[1]);
        Assert.Equal(0, result.UnknownColumnCount);
    }

    [Fact]
    public void AFileWithoutADateColumn_IsStillRefusedWithoutTheStartDate()
    {
        UserSeriesParseResult result = Parse(Csv("Open,High,Low,Close", "10,12,9,11"));

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.MappingMissingColumn }, result.ErrorCodes);
    }

    [Fact]
    public void TheGeneratedDateColumn_IsOnlyValidWithTheStartDate()
    {
        var mapping = new UserSeriesColumnMapping(UserSeriesColumnMapping.GeneratedDateColumn, 0, 1, 2, 3, null);
        string text = Csv("10,12,9,11", "11,13,10,12");

        UserSeriesParseResult refused = Parse(text, options: new UserSeriesParseOptions { HasHeader = false, Mapping = mapping });
        UserSeriesParseResult accepted = Parse(text, options: Provisional(new DateTime(2026, 5, 1), mapping, hasHeader: false));

        Assert.False(refused.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.MappingMissingColumn }, refused.ErrorCodes);
        Assert.True(accepted.Succeeded);
        Assert.Equal(new[] { new DateTime(2026, 4, 30), new DateTime(2026, 5, 1) }, accepted.Bars.Select(b => b.Timestamp));
        Assert.Equal(0, accepted.UnknownColumnCount);
    }

    [Fact]
    public void AnotherNegativeDateColumn_IsNeverAccepted()
    {
        var mapping = new UserSeriesColumnMapping(-2, 0, 1, 2, 3, null);

        UserSeriesParseResult result = Parse(Csv("10,12,9,11"), options: Provisional(new DateTime(2026, 5, 1), mapping, hasHeader: false));

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.MappingMissingColumn }, result.ErrorCodes);
    }

    [Fact]
    public void WithTheStartDate_ABadDateCellIsNotAnError()
    {
        UserSeriesParseResult result = Parse(Csv(Header, Row("not a date"), Row("")), options: Provisional(new DateTime(2026, 3, 2)));

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Bars.Count);
        Assert.Null(result.FirstDateCell);
        Assert.False(result.HasTimeOfDay);
    }

    [Fact]
    public void WithTheStartDate_ADateColumnTheMappingStillNames_IsOnlyReadForTheFlags()
    {
        var mapping = new UserSeriesColumnMapping(0, 1, 2, 3, 4, 5);
        string text = Csv(Header, Row("2026-03-02T09:00"), Row("2026-03-02T10:00"));

        UserSeriesParseResult result = Parse(text, options: Provisional(new DateTime(2026, 4, 1), mapping));

        Assert.True(result.IsIntraday);
        Assert.Equal(mapping, result.Mapping);
        Assert.Equal(new[] { new DateTime(2026, 3, 31), new DateTime(2026, 4, 1) }, result.Bars.Select(b => b.Timestamp));
    }

    [Fact]
    public void WithTheStartDate_AMissingVolumeColumnReadsAsZero()
    {
        UserSeriesParseResult result = Parse(Csv("Open,High,Low,Close", "10,12,9,11"), options: Provisional(new DateTime(2026, 5, 1)));

        Assert.True(result.Succeeded);
        Assert.Null(result.Mapping!.Volume);
        Assert.Equal(0, result.Bars[0].Volume);
    }

    [Fact]
    public void WithTheStartDate_AnEmptyVolumeCellReadsAsZeroAndIsCounted()
    {
        UserSeriesParseResult result = Parse(Csv("Open,High,Low,Close,Volume", "10,12,9,11,"), options: Provisional(new DateTime(2026, 5, 1)));

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Bars[0].Volume);
        Assert.Equal(1, result.VolumeDefaultedCount);
    }

    [Fact]
    public void WithTheStartDate_ADateHeaderThatMatchesTwoColumns_IsNotAnAmbiguityError()
    {
        UserSeriesParseResult result = Parse(Csv("Date,Time,Open,High,Low,Close", "2026-03-02,09:00,10,12,9,11"), options: Provisional(new DateTime(2026, 5, 1)));

        Assert.True(result.Succeeded);
        Assert.Equal(UserSeriesColumnMapping.GeneratedDateColumn, result.Mapping!.Date);
        Assert.Equal(new DateTime(2026, 5, 1), result.Bars[0].Timestamp);
    }

    [Fact]
    public void WithTheStartDate_ADateHeaderThatMatchesTwoColumns_IsStillAnErrorWithoutIt()
    {
        UserSeriesParseResult result = Parse(Csv("Date,Time,Open,High,Low,Close", "2026-03-02,09:00,10,12,9,11"));

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { UserSeriesErrorCode.MappingAmbiguous }, result.ErrorCodes);
    }

    [Fact]
    public void WithTheStartDate_AJsonFileNeedsNoDateKey()
    {
        UserSeriesParseResult result = Json("""[{"Open":10,"High":12,"Low":9,"Close":11},{"Open":11,"High":13,"Low":10,"Close":12,"Volume":5}]""", Provisional(new DateTime(2026, 3, 31)));

        Assert.True(result.Succeeded);
        Assert.True(result.DatesGenerated);
        Assert.Equal(new[] { new DateTime(2026, 3, 30), new DateTime(2026, 3, 31) }, result.Bars.Select(b => b.Timestamp));
        Assert.Null(result.FirstDateCell);
    }

    [Fact]
    public void WithTheStartDate_AJsonDateKeyIsIgnored_AndOnlyReadForTheFlags()
    {
        string text = """[{"Date":"2026-03-02T09:00","Open":10,"High":12,"Low":9,"Close":11},{"Date":"2026-03-02T10:00","Open":11,"High":13,"Low":10,"Close":12}]""";

        UserSeriesParseResult result = Json(text, Provisional(new DateTime(2026, 6, 1)));

        Assert.True(result.IsIntraday);
        Assert.Equal(new DateTime(2026, 3, 2), result.FirstDateCell);
        Assert.Equal(new[] { new DateTime(2026, 5, 31), new DateTime(2026, 6, 1) }, result.Bars.Select(b => b.Timestamp));
    }

    [Fact]
    public void WithTheStartDate_AJsonFileOutOfRange_IsRefused()
    {
        string text = """[{"Open":10,"High":12,"Low":9,"Close":11},{"Open":11,"High":13,"Low":10,"Close":12}]""";

        UserSeriesParseResult result = Json(text, Provisional(UserSeriesImportLimits.MinDate));

        Assert.False(result.Succeeded);
        UserSeriesRowError error = Assert.Single(result.Errors);
        Assert.Equal(UserSeriesErrorCode.DateOutOfRange, error.Code);
        Assert.Equal(2, error.Position);
    }

    [Fact]
    public void AJsonFileWithoutADateKey_IsStillRefusedWithoutTheStartDate()
    {
        UserSeriesParseResult result = Json("""[{"Open":10,"High":12,"Low":9,"Close":11}]""");

        Assert.False(result.Succeeded);
        Assert.Contains(UserSeriesErrorCode.MappingMissingColumn, result.ErrorCodes);
    }
}
