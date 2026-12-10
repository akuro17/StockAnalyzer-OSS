using System;
using System.Linq;
using System.Text;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

/// <summary>The table of the import dialog: the first rows as text, and the readability of each cell, which must agree with the parser.</summary>
public sealed class UserSeriesTablePreviewTests
{
    private const string Header = "Date,Open,High,Low,Close,Volume";
    private static readonly UserSeriesColumnMapping Standard = new(0, 1, 2, 3, 4, 5);
    private static readonly UserSeriesPreviewColumns StandardColumns = new(0, 1, 2, 3, 4, 5);

    private static byte[] Bytes(params string[] lines) => Encoding.UTF8.GetBytes(string.Join("\n", lines));

    private static UserSeriesRawTable Raw(params string[] lines) =>
        UserSeriesTablePreview.ReadRaw(Bytes(lines), UserSeriesFileFormat.Csv, hasHeader: true, maxRows: 100)!;

    // ---- the raw table ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheRawTable_HoldsTheHeaderAndTheFirstRowsOnly()
    {
        UserSeriesRawTable raw = UserSeriesTablePreview.ReadRaw(
            Bytes(Header, "2026-03-02,1,2,1,2,5", "2026-03-03,1,2,1,2,5", "2026-03-04,1,2,1,2,5"), UserSeriesFileFormat.Csv, hasHeader: true, maxRows: 2)!;

        Assert.True(raw.HasHeader);
        Assert.Equal(new[] { "Date", "Open", "High", "Low", "Close", "Volume" }, raw.Headers);
        Assert.Equal(6, raw.ColumnCount);
        Assert.Equal(new[] { 2, 3 }, raw.Rows.Select(r => r.Line));
        Assert.Equal("2026-03-02", raw.Rows[0].Cells[0]);
    }

    [Fact]
    public void WithoutAHeader_TheFirstRowIsData_AndTheLinesStartAtOne()
    {
        UserSeriesRawTable raw = UserSeriesTablePreview.ReadRaw(Bytes("2026-03-02,1,2,1,2,5"), UserSeriesFileFormat.Csv, hasHeader: false, maxRows: 100)!;

        Assert.False(raw.HasHeader);
        Assert.Empty(raw.Headers);
        Assert.Equal(1, Assert.Single(raw.Rows).Line);
    }

    [Fact]
    public void ATabSeparatedFile_IsSplitAtTabs()
    {
        UserSeriesRawTable raw = UserSeriesTablePreview.ReadRaw(Bytes("Date\tOpen", "2026-03-02\t5"), UserSeriesFileFormat.Tsv, hasHeader: true, maxRows: 100)!;

        Assert.Equal(2, raw.ColumnCount);
        Assert.Equal("5", raw.Rows[0].Cells[1]);
    }

    [Fact]
    public void JsonMalformedQuotingAndAnEmptyFile_HaveNoRawTable()
    {
        Assert.Null(UserSeriesTablePreview.ReadRaw(Bytes("[]"), UserSeriesFileFormat.Json, hasHeader: false, maxRows: 100));
        Assert.Null(UserSeriesTablePreview.ReadRaw(Bytes("a,\"b"), UserSeriesFileFormat.Csv, hasHeader: true, maxRows: 100));
        Assert.Null(UserSeriesTablePreview.ReadRaw(Array.Empty<byte>(), UserSeriesFileFormat.Csv, hasHeader: true, maxRows: 100));
        Assert.Null(UserSeriesTablePreview.ReadRaw(new byte[] { 0xFF, 0xFE, 0x00 }, UserSeriesFileFormat.Csv, hasHeader: true, maxRows: 100));
    }

    // ---- reading the cells -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AReadableRow_ShowsInvariantTexts()
    {
        UserSeriesPreviewRow row = UserSeriesTablePreview.Build(Raw(Header, "2026/03/02,10.50,12,9,11.25,1000.0"), StandardColumns).Single();

        Assert.True(row.IsValid);
        Assert.Equal(new UserSeriesPreviewCell("2026-03-02", true), row.Date);
        Assert.Equal(new UserSeriesPreviewCell("10.50", true), row.Open);
        Assert.Equal(new UserSeriesPreviewCell("11.25", true), row.Close);
        Assert.Equal(new UserSeriesPreviewCell("1000", true), row.Volume);
    }

    [Fact]
    public void AnUnreadableCell_KeepsItsOriginalText_AndOnlyThatCellIsMarked()
    {
        UserSeriesPreviewRow row = UserSeriesTablePreview.Build(Raw(Header, "2026-03-02,ten,12,9,11,1000"), StandardColumns).Single();

        Assert.False(row.IsValid);
        Assert.Equal(new UserSeriesPreviewCell("ten", false), row.Open);
        Assert.True(row.Date.IsValid && row.High.IsValid && row.Low.IsValid && row.Close.IsValid && row.Volume.IsValid);
    }

    [Theory]
    [InlineData("not a date")]
    [InlineData("2026-02-30")]
    [InlineData("1899-12-31")]
    [InlineData("2101-01-01")]
    public void ABadOrOutOfRangeDate_IsMarked(string date)
    {
        UserSeriesPreviewRow row = UserSeriesTablePreview.Build(Raw(Header, date + ",10,12,9,11,1"), StandardColumns).Single();

        Assert.Equal(new UserSeriesPreviewCell(date, false), row.Date);
        Assert.False(row.IsValid);
    }

    [Fact]
    public void InconsistentPrices_MarkThePriceCells_NotTheDate()
    {
        UserSeriesPreviewRow row = UserSeriesTablePreview.Build(Raw(Header, "2026-03-02,10,5,9,11,1"), StandardColumns).Single();

        Assert.False(row.IsValid);
        Assert.False(row.Open.IsValid);
        Assert.False(row.High.IsValid);
        Assert.False(row.Low.IsValid);
        Assert.False(row.Close.IsValid);
        Assert.True(row.Date.IsValid);
    }

    [Fact]
    public void AnEmptyVolume_ReadsAsZero_AndNoVolumeColumnReadsAsZero()
    {
        var raw = Raw(Header, "2026-03-02,10,12,9,11,");

        Assert.Equal(new UserSeriesPreviewCell("0", true), UserSeriesTablePreview.Build(raw, StandardColumns).Single().Volume);
        Assert.Equal(new UserSeriesPreviewCell("0", true), UserSeriesTablePreview.Build(raw, StandardColumns with { Volume = null }).Single().Volume);
    }

    [Fact]
    public void ANegativeOrFractionalVolume_IsMarked()
    {
        UserSeriesPreviewRow negative = UserSeriesTablePreview.Build(Raw(Header, "2026-03-02,10,12,9,11,-5"), StandardColumns).Single();
        UserSeriesPreviewRow fraction = UserSeriesTablePreview.Build(Raw(Header, "2026-03-02,10,12,9,11,1.5"), StandardColumns).Single();

        Assert.False(negative.IsValid);
        Assert.False(negative.Volume.IsValid);
        Assert.Equal(new UserSeriesPreviewCell("1.5", false), fraction.Volume);
    }

    [Fact]
    public void ARowWithTheWrongNumberOfCells_IsEntirelyMarked()
    {
        UserSeriesPreviewRow row = UserSeriesTablePreview.Build(Raw(Header, "2026-03-02,10,12"), StandardColumns).Single();

        Assert.False(row.IsValid);
        Assert.All(new[] { row.Date, row.Open, row.High, row.Low, row.Close, row.Volume }, cell => Assert.False(cell.IsValid));
    }

    [Fact]
    public void AColumnThatIsNotChosenYet_ShowsNothing_AndDoesNotMarkTheRow()
    {
        UserSeriesPreviewRow row = UserSeriesTablePreview.Build(Raw(Header, "2026-03-02,10,12,9,11,1"), new UserSeriesPreviewColumns(null, 1, 2, 3, null, null)).Single();

        Assert.Equal(new UserSeriesPreviewCell(string.Empty, true), row.Date);
        Assert.Equal(new UserSeriesPreviewCell(string.Empty, true), row.Close);
        Assert.True(row.IsValid);
    }

    // ---- generated dates ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void GeneratedDates_CountOnlyReadableRows_LikeTheParser()
    {
        UserSeriesRawTable raw = Raw(Header, "x,10,12,9,11,1", "x,ten,12,9,11,1", "x,10,12,9,11,1");

        var rows = UserSeriesTablePreview.Build(raw, StandardColumns, new DateTime(2026, 3, 2));

        Assert.Equal(new[] { "2026-03-02", string.Empty, "2026-03-01" }, rows.Select(r => r.Date.Text));
        Assert.Equal(new[] { true, false, true }, rows.Select(r => r.IsValid));
    }

    [Fact]
    public void AGeneratedDateOutsideTheRange_IsMarked()
    {
        var rows = UserSeriesTablePreview.Build(Raw(Header, "x,10,12,9,11,1"), StandardColumns, UserSeriesImportLimits.MaxDate.AddDays(1));

        Assert.Equal(new UserSeriesPreviewCell("2101-01-01", false), rows[0].Date);
        Assert.False(rows[0].IsValid);
    }

    // ---- parity with the parser --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TheReadableRows_AreExactlyTheBarsTheParserKeeps(bool generated, bool oldestFirst)
    {
        string[] lines =
        {
            Header,
            "2026-03-02,10,12,9,11,1000",
            "2026-03-03,ten,12,9,11,1000",
            "2026-03-04,10,5,9,11,1000",
            "2026-03-05,10,12,9,11,",
            "2026-03-06,10,12,9,11,-1",
            "bad,10,12,9,11,1000",
            "2026-03-08,10,12,9,11,1000.0",
            "2026-03-09,10,12,9",
            "2026-03-10,11,13,10,12,7",
        };
        DateTime? start = generated ? new DateTime(2026, 6, 1) : null;
        var parsed = new UserSeriesImportParser().Parse(Bytes(lines), new UserSeriesParseOptions
        {
            Format = UserSeriesFileFormat.Csv,
            InvalidRowPolicy = UserSeriesInvalidRowPolicy.SkipInvalidRows,
            Mapping = Standard,
            HasHeader = true,
            ProvisionalStartDate = start,
            ProvisionalOldestFirst = oldestFirst,
        });

        var rows = UserSeriesTablePreview.Build(Raw(lines), StandardColumns, start, oldestFirst ? parsed.DataRowCount - parsed.SkippedRowCount : null);

        Assert.True(parsed.Succeeded);
        UserSeriesPreviewRow[] readable = rows.Where(r => r.IsValid).ToArray();
        Assert.Equal(parsed.Bars.Count, readable.Length);
        // The table follows the file; the parser hands bars with generated dates oldest first, which for a newest-first file is the file turned round.
        var bars = generated && !oldestFirst ? parsed.Bars.Reverse().ToList() : parsed.Bars.ToList();
        for (int i = 0; i < readable.Length; i++)
        {
            Assert.Equal(bars[i].Timestamp.ToString("yyyy-MM-dd"), readable[i].Date.Text);
            Assert.Equal(bars[i].Open.ToString(System.Globalization.CultureInfo.InvariantCulture), readable[i].Open.Text);
            Assert.Equal(bars[i].Close.ToString(System.Globalization.CultureInfo.InvariantCulture), readable[i].Close.Text);
            Assert.Equal(bars[i].Volume.ToString(System.Globalization.CultureInfo.InvariantCulture), readable[i].Volume.Text);
        }

        Assert.Equal(rows.Count - readable.Length, parsed.SkippedRowCount);
    }
}
