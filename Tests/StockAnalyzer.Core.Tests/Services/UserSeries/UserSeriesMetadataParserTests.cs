using System;
using System.Linq;
using System.Text;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

/// <summary>The metadata a user may import for a series: nine text fields, from a JSON object, rows of <c>field,value</c>, or a form.</summary>
public sealed class UserSeriesMetadataParserTests
{
    private static readonly UserSeriesImportParser Parser = new();

    private static UserSeriesMetadataParseResult Parse(string text, UserSeriesFileFormat format) =>
        Parser.ParseMetadata(Encoding.UTF8.GetBytes(text), format);

    [Fact]
    public void AJsonObject_FillsTheNineFields()
    {
        const string json = """
            {"ShortName":"My index","LongName":"My own index","Region":"JP","Sector":"Index","Industry":"None","Currency":"JPY","Tag":"mine","Notes":"a note","Reminder":"check"}
            """;

        UserSeriesMetadataParseResult result = Parse(json, UserSeriesFileFormat.Json);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Errors);
        Assert.Empty(result.UnknownKeys);
        Assert.Equal(
            new UserSeriesMetadataInput
            {
                ShortName = "My index", LongName = "My own index", Region = "JP", Sector = "Index", Industry = "None",
                Currency = "JPY", Tag = "mine", Notes = "a note", Reminder = "check",
            },
            result.Fields);
    }

    [Fact]
    public void KeysAreMatchedIgnoringCase_AndOtherKeysAreIgnoredAndListed()
    {
        UserSeriesMetadataParseResult result = Parse("""{"shortname":"x","CURRENCY":"USD","TrailingPE":"12","  Odd Key ":"y"}""", UserSeriesFileFormat.Json);

        Assert.True(result.Succeeded);
        Assert.Equal("x", result.Fields.ShortName);
        Assert.Equal("USD", result.Fields.Currency);
        Assert.Equal(new[] { "TrailingPE", "Odd Key" }, result.UnknownKeys);
    }

    [Fact]
    public void AFieldThatIsNotSetStaysNull_AndAnEmptyOrNullValueIsNotWritten()
    {
        UserSeriesMetadataParseResult result = Parse("""{"ShortName":"x","LongName":"","Region":null,"Sector":"   "}""", UserSeriesFileFormat.Json);

        Assert.True(result.Succeeded);
        Assert.Equal("x", result.Fields.ShortName);
        Assert.Null(result.Fields.LongName);
        Assert.Null(result.Fields.Region);
        Assert.Null(result.Fields.Sector);
        Assert.Null(result.Fields.Tag);
    }

    [Fact]
    public void ANoFieldFile_IsEmpty()
    {
        UserSeriesMetadataParseResult result = Parse("{}", UserSeriesFileFormat.Json);

        Assert.True(result.Succeeded);
        Assert.True(result.Fields.IsEmpty);
    }

    [Theory]
    [InlineData("""{"ShortName":1}""")]
    [InlineData("""{"ShortName":true}""")]
    [InlineData("""{"ShortName":["a"]}""")]
    [InlineData("""{"ShortName":{"a":1}}""")]
    public void AJsonValueThatIsNotAString_IsRefusedWithItsField(string json)
    {
        UserSeriesMetadataParseResult result = Parse(json, UserSeriesFileFormat.Json);

        Assert.False(result.Succeeded);
        UserSeriesFieldError error = Assert.Single(result.Errors);
        Assert.Equal("ShortName", error.Field);
        Assert.Equal(UserSeriesErrorCode.MetadataFieldInvalid, error.Code);
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("\"text\"")]
    [InlineData("42")]
    public void JsonThatIsNotAnObject_IsRefused(string json)
    {
        UserSeriesMetadataParseResult result = Parse(json, UserSeriesFileFormat.Json);

        Assert.False(result.Succeeded);
        Assert.Equal(UserSeriesErrorCode.JsonMalformed, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void BrokenJson_IsRefused()
    {
        UserSeriesMetadataParseResult result = Parse("{\"ShortName\":", UserSeriesFileFormat.Json);

        Assert.False(result.Succeeded);
        Assert.Equal(UserSeriesErrorCode.JsonMalformed, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void JsonNestedDeeperThanTheLimit_IsRefused()
    {
        string nested = string.Concat(Enumerable.Repeat("[", UserSeriesImportLimits.MaxJsonDepth + 1));

        UserSeriesMetadataParseResult result = Parse(nested, UserSeriesFileFormat.Json);

        Assert.False(result.Succeeded);
        Assert.Equal(UserSeriesErrorCode.JsonMalformed, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void ARepeatedField_IsRefused_NotMerged()
    {
        UserSeriesMetadataParseResult result = Parse("field,value\nShortName,a\nshortname,b", UserSeriesFileFormat.Csv);

        Assert.False(result.Succeeded);
        UserSeriesFieldError error = Assert.Single(result.Errors);
        Assert.Equal("ShortName", error.Field);
        Assert.Equal(UserSeriesErrorCode.MetadataFieldInvalid, error.Code);
    }

    [Fact]
    public void CsvRowsOfFieldAndValue_AreRead_WithOrWithoutTheHeaderRow()
    {
        UserSeriesMetadataParseResult withHeader = Parse("Field,Value\nShortName,My index\nTag,\"a, b\"", UserSeriesFileFormat.Csv);
        UserSeriesMetadataParseResult without = Parse("ShortName,My index\nTag,\"a, b\"", UserSeriesFileFormat.Csv);

        Assert.True(withHeader.Succeeded);
        Assert.Equal("My index", withHeader.Fields.ShortName);
        Assert.Equal("a, b", withHeader.Fields.Tag);
        Assert.Equal(withHeader.Fields, without.Fields);
    }

    [Fact]
    public void ATabSeparatedFile_IsReadWithTheSameRules()
    {
        UserSeriesMetadataParseResult result = Parse("field\tvalue\nCurrency\tJPY\nUnknown\tx", UserSeriesFileFormat.Tsv);

        Assert.True(result.Succeeded);
        Assert.Equal("JPY", result.Fields.Currency);
        Assert.Equal(new[] { "Unknown" }, result.UnknownKeys);
    }

    [Fact]
    public void AQuotedValueWithALineBreak_KeepsTheBreak()
    {
        UserSeriesMetadataParseResult result = Parse("Notes,\"line one\nline two\"", UserSeriesFileFormat.Csv);

        Assert.True(result.Succeeded);
        Assert.Equal("line one\nline two", result.Fields.Notes);
    }

    [Theory]
    [InlineData("ShortName")]
    [InlineData("ShortName,a,b")]
    public void ARowThatIsNotFieldAndValue_IsRefusedWithItsLine(string row)
    {
        UserSeriesMetadataParseResult result = Parse("Tag,x\n" + row, UserSeriesFileFormat.Csv);

        Assert.False(result.Succeeded);
        UserSeriesFieldError error = Assert.Single(result.Errors);
        Assert.Equal(UserSeriesErrorCode.MetadataFieldInvalid, error.Code);
        Assert.Contains("Line 2", error.Detail);
    }

    [Fact]
    public void AnUnterminatedQuote_IsMalformedCsv()
    {
        UserSeriesMetadataParseResult result = Parse("Notes,\"never closed", UserSeriesFileFormat.Csv);

        Assert.False(result.Succeeded);
        Assert.Equal(UserSeriesErrorCode.CsvMalformed, Assert.Single(result.Errors).Code);
    }

    // ---- lengths ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ATextOfExactlyTheLimit_IsAccepted_AndOneCharacterMoreIsRefused()
    {
        string atLimit = new('a', UserSeriesImportLimits.MaxMetadataTextLength);
        string over = new('a', UserSeriesImportLimits.MaxMetadataTextLength + 1);

        Assert.True(Parse($"{{\"ShortName\":\"{atLimit}\"}}", UserSeriesFileFormat.Json).Succeeded);

        UserSeriesMetadataParseResult refused = Parse($"{{\"ShortName\":\"{over}\"}}", UserSeriesFileFormat.Json);
        Assert.False(refused.Succeeded);
        UserSeriesFieldError error = Assert.Single(refused.Errors);
        Assert.Equal("ShortName", error.Field);
        Assert.Equal(UserSeriesErrorCode.MetadataFieldInvalid, error.Code);
    }

    [Fact]
    public void NotesHasItsOwnLongerLimit()
    {
        string atLimit = new('n', UserSeriesImportLimits.MaxNotesTextLength);
        string over = new('n', UserSeriesImportLimits.MaxNotesTextLength + 1);

        Assert.True(Parse($"{{\"Notes\":\"{atLimit}\"}}", UserSeriesFileFormat.Json).Succeeded);
        Assert.False(Parse($"{{\"Notes\":\"{over}\"}}", UserSeriesFileFormat.Json).Succeeded);
        Assert.True(UserSeriesImportLimits.MaxNotesTextLength > UserSeriesImportLimits.MaxMetadataTextLength);
    }

    [Fact]
    public void TheFormValidationUsesTheSameLimits()
    {
        var form = new UserSeriesMetadataInput
        {
            ShortName = new string('a', UserSeriesImportLimits.MaxMetadataTextLength + 1),
            Notes = new string('n', UserSeriesImportLimits.MaxNotesTextLength),
            Tag = "ok",
        };

        var errors = Parser.ValidateMetadata(form);

        UserSeriesFieldError error = Assert.Single(errors);
        Assert.Equal("ShortName", error.Field);
        Assert.Empty(Parser.ValidateMetadata(new UserSeriesMetadataInput()));
    }

    [Fact]
    public void EveryFieldTooLongIsReportedOnce()
    {
        string tooLong = new('x', UserSeriesImportLimits.MaxMetadataTextLength + 1);
        var form = new UserSeriesMetadataInput
        {
            ShortName = tooLong, LongName = tooLong, Region = tooLong, Sector = tooLong, Industry = tooLong,
            Currency = tooLong, Tag = tooLong, Reminder = tooLong, Notes = new string('x', UserSeriesImportLimits.MaxNotesTextLength + 1),
        };

        var errors = Parser.ValidateMetadata(form);

        Assert.Equal(9, errors.Count);
        Assert.Equal(9, errors.Select(e => e.Field).Distinct().Count());
    }

    [Fact]
    public void ValidatingANullForm_Throws() => Assert.Throws<ArgumentNullException>(() => Parser.ValidateMetadata(null!));

    // ---- bytes --------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AFileOverTheSizeLimit_IsRefusedBeforeItIsDecoded()
    {
        byte[] content = new byte[UserSeriesImportLimits.MaxMetadataFileBytes + 1];

        UserSeriesMetadataParseResult result = Parser.ParseMetadata(content, UserSeriesFileFormat.Json);

        Assert.False(result.Succeeded);
        Assert.Equal(UserSeriesErrorCode.ImportSizeExceeded, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void WithoutABom_TheBytesMustBeValidUtf8()
    {
        UserSeriesMetadataParseResult result = Parser.ParseMetadata(new byte[] { 0x7B, 0xFF, 0xFE, 0x7D }, UserSeriesFileFormat.Json);

        Assert.False(result.Succeeded);
        Assert.Equal(UserSeriesErrorCode.EncodingInvalid, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void ABomUtf16File_IsRead()
    {
        byte[] content = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("{\"ShortName\":\"日本語\"}")).ToArray();

        UserSeriesMetadataParseResult result = Parser.ParseMetadata(content, UserSeriesFileFormat.Json);

        Assert.True(result.Succeeded);
        Assert.Equal("日本語", result.Fields.ShortName);
    }

    [Fact]
    public void AFileIsReadByItsExtension_AndAnUnknownExtensionNeedsAChosenFormat()
    {
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sa-usermeta-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            string json = System.IO.Path.Combine(folder, "meta.json");
            string odd = System.IO.Path.Combine(folder, "meta.dat");
            System.IO.File.WriteAllText(json, "{\"Currency\":\"EUR\"}");
            System.IO.File.WriteAllText(odd, "{\"Currency\":\"EUR\"}");

            UserSeriesMetadataParseResult byExtension = Parser.ParseMetadataFileAsync(json, null).GetAwaiter().GetResult();
            UserSeriesMetadataParseResult unknown = Parser.ParseMetadataFileAsync(odd, null).GetAwaiter().GetResult();
            UserSeriesMetadataParseResult chosen = Parser.ParseMetadataFileAsync(odd, UserSeriesFileFormat.Json).GetAwaiter().GetResult();

            Assert.Equal("EUR", byExtension.Fields.Currency);
            Assert.False(unknown.Succeeded);
            Assert.Equal(UserSeriesErrorCode.FormatUnknown, Assert.Single(unknown.Errors).Code);
            Assert.Equal("EUR", chosen.Fields.Currency);
        }
        finally
        {
            System.IO.Directory.Delete(folder, recursive: true);
        }
    }
}
