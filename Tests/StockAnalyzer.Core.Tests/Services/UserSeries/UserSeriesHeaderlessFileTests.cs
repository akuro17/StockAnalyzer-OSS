using System;
using System.Linq;
using System.Text;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

/// <summary>
/// A file whose top row holds data (no names), possibly without a date column and with empty columns, and the symbol of a series whose name has a hyphen.
/// </summary>
public sealed class UserSeriesHeaderlessFileTests
{
    private static readonly DateTime Start = new(2026, 12, 10);

    private static UserSeriesParseResult Parse(string text, DateTime? start = null) =>
        new UserSeriesImportParser().Parse(Encoding.UTF8.GetBytes(text), new UserSeriesParseOptions { Format = UserSeriesFileFormat.Csv, ProvisionalStartDate = start });

    [Fact]
    public void ATopRowOfNumbers_IsData_AndWithAStartDateTheColumnsAreOpenHighLowClose_SkippingTheEmptyOne()
    {
        UserSeriesParseResult result = Parse("3126,3142,,3081,3081\n3110,3120,,3088,3096\n", Start);

        Assert.True(result.Succeeded);
        Assert.False(result.HasHeader);
        Assert.Equal(new UserSeriesColumnMapping(UserSeriesColumnMapping.GeneratedDateColumn, 0, 1, 3, 4, null), result.Mapping);
        Assert.Equal(new[] { 3110m, 3126m }, result.Bars.Select(b => b.Open)); // oldest first: the top row is the newest
        Assert.Equal(new[] { 3096m, 3081m }, result.Bars.Select(b => b.Close));
        Assert.Equal(new[] { Start.AddDays(-1), Start }, result.Bars.Select(b => b.Timestamp));
        Assert.Equal(0, result.UnknownColumnCount); // an empty column is not an ignored one
    }

    [Fact]
    public void WithAStartDate_TheTopRowGetsIt_AndEveryRowBelowIsADayEarlier()
    {
        // The file lists the newest price first: 130, then 120, then 100.
        UserSeriesParseResult result = Parse("Open,High,Low,Close\n130,131,129,130\n120,121,119,120\n100,101,99,100\n", new DateTime(2026, 1, 1));

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { new DateTime(2025, 12, 30), new DateTime(2025, 12, 31), new DateTime(2026, 1, 1) }, result.Bars.Select(b => b.Timestamp));
        Assert.Equal(new[] { 100m, 120m, 130m }, result.Bars.Select(b => b.Close));
        Assert.True(result.IsStrictlyAscending);
    }

    private static UserSeriesParseResult ParseOldestFirst(string text, DateTime start, UserSeriesInvalidRowPolicy policy = UserSeriesInvalidRowPolicy.AbortAll) =>
        new UserSeriesImportParser().Parse(Encoding.UTF8.GetBytes(text),
            new UserSeriesParseOptions { Format = UserSeriesFileFormat.Csv, ProvisionalStartDate = start, ProvisionalOldestFirst = true, InvalidRowPolicy = policy });

    [Fact]
    public void AnOldestFirstFile_GivesTheStartDateToTheBottomRow_AndEveryRowAboveIsADayEarlier()
    {
        UserSeriesParseResult result = ParseOldestFirst("Open,High,Low,Close\n100,101,99,100\n120,121,119,120\n130,131,129,130\n", new DateTime(2026, 1, 1));

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { new DateTime(2025, 12, 30), new DateTime(2025, 12, 31), new DateTime(2026, 1, 1) }, result.Bars.Select(b => b.Timestamp));
        Assert.Equal(new[] { 100m, 120m, 130m }, result.Bars.Select(b => b.Close));
        Assert.True(result.IsStrictlyAscending);
    }

    [Fact]
    public void AnOldestFirstFile_CountsOnlyTheRowsItKeeps()
    {
        // The middle row is not a valid bar (High below Low) and is left out; no day is spent on it.
        UserSeriesParseResult result = ParseOldestFirst(
            "Open,High,Low,Close\n100,101,99,100\n120,100,119,120\n130,131,129,130\n", new DateTime(2026, 1, 1), UserSeriesInvalidRowPolicy.SkipInvalidRows);

        Assert.Equal(new[] { new DateTime(2025, 12, 31), new DateTime(2026, 1, 1) }, result.Bars.Select(b => b.Timestamp));
        Assert.Equal(new[] { 100m, 130m }, result.Bars.Select(b => b.Close));
    }

    [Fact]
    public void AnOldestFirstFileThatReachesBelowTheAllowedDays_IsRefused_WithoutNamingARow()
    {
        UserSeriesParseResult result = ParseOldestFirst("Open,High,Low,Close\n100,101,99,100\n120,121,119,120\n", UserSeriesImportLimits.MinDate);

        Assert.False(result.Succeeded);
        UserSeriesRowError error = Assert.Single(result.Errors);
        Assert.Equal(UserSeriesErrorCode.DateOutOfRange, error.Code);
        Assert.Equal(0, error.Position);
    }

    [Fact]
    public void TheOrderOption_DoesNothingWhenTheDatesComeFromTheFile()
    {
        var parser = new UserSeriesImportParser();
        byte[] bytes = Encoding.UTF8.GetBytes("Date,Open,High,Low,Close\n2026-09-04,10,11,9,10\n2026-09-07,11,12,10,11\n");

        UserSeriesParseResult result = parser.Parse(bytes, new UserSeriesParseOptions { Format = UserSeriesFileFormat.Csv, ProvisionalOldestFirst = true });

        Assert.Equal(new[] { new DateTime(2026, 9, 4), new DateTime(2026, 9, 7) }, result.Bars.Select(b => b.Timestamp));
    }

    [Fact]
    public void ATopRowWithFourNumbers_IsData_EvenWhenItsDateIsInAFormThatIsNotRead()
    {
        UserSeriesParseResult result = Parse("2024/1/5,105,115,95,110\n2024/1/4,100,110,90,105\n", Start);

        Assert.True(result.Succeeded);
        Assert.False(result.HasHeader);
        Assert.Equal(new[] { 105m, 110m }, result.Bars.Select(b => b.Close)); // both rows are bars
    }

    [Fact]
    public void ATopRowWithFourNumbersAndAPlaceholder_IsData_SoItsProblemIsReported()
    {
        UserSeriesParseResult result = Parse("100,110,90,105,-\n105,115,95,110,200\n", Start);

        Assert.False(result.HasHeader);
        Assert.Equal(2, result.DataRowCount);
        Assert.Equal(1, Assert.Single(result.Errors).Position);
    }

    [Fact]
    public void ATopRowOfNamesWithThreeNumbers_IsStillTheHeader()
    {
        UserSeriesParseResult result = Parse("Date,Open,High,Low,Close,5,20,60\n2026-09-04,3126,3142,3081,3081,1,2,3\n");

        Assert.True(result.HasHeader);
        Assert.Single(result.Bars);
    }

    [Fact]
    public void WithoutAStartDate_AFileWithoutADateColumn_IsRefusedForTheMissingColumn()
    {
        UserSeriesParseResult result = Parse("3126,3142,3081,3081,500\n");

        Assert.False(result.Succeeded);
        Assert.Null(result.Mapping);
        Assert.Contains(UserSeriesErrorCode.MappingMissingColumn, result.ErrorCodes);
    }

    [Fact]
    public void ATopRowThatStartsWithADate_IsData_InTheOrderDateOpenHighLowCloseVolume()
    {
        UserSeriesParseResult result = Parse("2026-09-04,3126,3142,3081,3081,100\n2026-09-07,3110,3120,3088,3096,200\n");

        Assert.True(result.Succeeded);
        Assert.False(result.HasHeader);
        Assert.Equal(new UserSeriesColumnMapping(0, 1, 2, 3, 4, 5), result.Mapping);
        Assert.Equal(2, result.Bars.Count);
    }

    [Fact]
    public void ATopRowOfNames_IsStillTheHeader()
    {
        UserSeriesParseResult result = Parse("Date,Open,High,Low,Close\n2026-09-04,3126,3142,3081,3081\n");

        Assert.True(result.Succeeded);
        Assert.True(result.HasHeader);
        Assert.Single(result.Bars);
    }

    [Fact]
    public void TheTable_ReportsTheColumnsThatHoldNothingInTheWholeFile()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("1,,2,,\n3,,4,,\n5,,6,,7\n");

        UserSeriesRawTable table = UserSeriesTablePreview.ReadRaw(bytes, UserSeriesFileFormat.Csv, hasHeader: false, maxRows: 1)!;

        Assert.Equal(new[] { 1, 3 }, table.EmptyColumns); // the last column has a value in a row the table does not show
    }

    [Theory]
    [InlineData("7203-T")]
    [InlineData("MY-IDX")]
    [InlineData("A-B")]
    [InlineData("A")]
    public void TheSymbolOfAUserSeries_IsOneTicker_NotASpread(string name)
    {
        Assert.True(UserSeriesSymbolPolicy.TryNormalize(name, out string symbol));

        Assert.False(SyntheticSymbolParser.TryParse(symbol, out _));
    }

    [Theory]
    [InlineData("USR-A - AAPL")]
    [InlineData("USR-A / AAPL")]
    public void ASpreadOfAUserSeries_WrittenWithAnOperator_IsStillAnExpression(string text)
    {
        Assert.True(SyntheticSymbolParser.TryParse(text, out var expression));

        Assert.Equal("USR-A", expression.LeftSymbol);
        Assert.Equal("AAPL", expression.RightSymbol);
    }

    [Theory]
    [InlineData("USR-7203-T / AAPL", "USR-7203-T", "AAPL")]
    [InlineData("USR-7203-T - AAPL", "USR-7203-T", "AAPL")]
    [InlineData("AAPL + USR-MY-IDX", "AAPL", "USR-MY-IDX")]
    [InlineData("USR-A-B / USR-C-D", "USR-A-B", "USR-C-D")]
    public void AUserSeriesWhoseNameHasHyphens_CanBeALegOfAnExpression(string text, string left, string right)
    {
        Assert.True(SyntheticSymbolParser.TryParse(text, out var expression));

        Assert.Equal(left, expression.LeftSymbol);
        Assert.Equal(right, expression.RightSymbol);
    }

    [Theory]
    [InlineData("AAPL-B-C / MSFT")]
    [InlineData("MSFT / AAPL-B-C")]
    public void AnyOtherLegWithTwoHyphens_IsStillRejected(string text)
    {
        Assert.False(SyntheticSymbolParser.TryParse(text, out _));
    }
}
