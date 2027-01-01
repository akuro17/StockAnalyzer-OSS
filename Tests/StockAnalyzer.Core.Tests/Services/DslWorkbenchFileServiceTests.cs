using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class DslWorkbenchFileServiceTests
{
    [Fact]
    public async Task CsvAndTxtShareExactDecimalsDiagnosticsAndStrictCommaGrammar()
    {
        using var source = new Fixture();
        const string valid = "series_a,series_b\r\n123456789.000000000000000123,-1.25\r\n0,2.5e-2\r\n";
        await source.WriteAsync("values.csv", valid);
        await source.WriteAsync("values.TXT", valid);

        var csv = await source.ImportAsync("values.csv");
        var txt = await source.ImportAsync("values.TXT");
        Assert.True(csv.Succeeded, csv.ErrorDetail);
        Assert.True(txt.Succeeded, txt.ErrorDetail);
        Assert.Equal(csv.Arrays!.Keys, txt.Arrays!.Keys);
        Assert.Equal(new[] { 123456789.000000000000000123m, 0m }, txt.Arrays["series_a"]);
        Assert.Equal(new[] { -1.25m, 0.025m }, txt.Arrays["series_b"]);
        Assert.Equal(csv.Arrays["series_a"], txt.Arrays["series_a"]);
        Assert.Equal(csv.Arrays["series_b"], txt.Arrays["series_b"]);

        const string bad = "series_a,series_b\r\n1.5,Infinity\r\n";
        await source.WriteAsync("bad.CSV", bad);
        await source.WriteAsync("bad.txt", bad);
        var csvError = await source.ImportAsync("bad.CSV");
        var txtError = await source.ImportAsync("bad.txt");
        Assert.Equal(DslWorkbenchImportFailureKind.InvalidDataOrIo, csvError.FailureKind);
        Assert.Equal(csvError, txtError);
        Assert.Contains("Line 2, column 2", txtError.ErrorDetail, StringComparison.Ordinal);

        await source.WriteAsync("tabs.txt", "series_a\tseries_b\r\n1\t2\r\n");
        var tabError = await source.ImportAsync("tabs.txt");
        Assert.Equal(DslWorkbenchImportFailureKind.InvalidDataOrIo, tabError.FailureKind);
        Assert.Null(tabError.Arrays);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("JSON")]
    public async Task JsonStillUsesTheJsonParserAndRejectsNonNumericTokens(string ext)
    {
        using var source = new Fixture();
        string path = "values." + ext;
        await source.WriteAsync(path, """{"series":[-0.125, 0, 1.23e2]}""");
        var result = await source.ImportAsync(path);
        Assert.True(result.Succeeded, result.ErrorDetail);
        Assert.Equal(new[] { -0.125m, 0m, 123m }, result.Arrays!["series"]);

        await source.WriteAsync(path, """{"series":[0, "1"]}""");
        var invalid = await source.ImportAsync(path);
        Assert.Equal(DslWorkbenchImportFailureKind.InvalidDataOrIo, invalid.FailureKind);
        Assert.Null(invalid.Arrays);
    }

    [Theory]
    [InlineData("unknown.TSV", ".tsv")]
    [InlineData("missing-extension", "")]
    public async Task ExistingUnknownOrExtensionlessFileIsRejectedWithoutParsing(string name, string detail)
    {
        using var source = new Fixture();
        await source.WriteAsync(name, "valid,shape\r\n1,2\r\n");
        var result = await source.ImportAsync(name);
        Assert.False(result.Succeeded);
        Assert.Equal(DslWorkbenchImportFailureKind.UnsupportedExtension, result.FailureKind);
        Assert.Equal(detail, result.ErrorDetail);
        Assert.Null(result.Arrays);
        Assert.Equal(DslWorkbenchImportFailureKind.ExceededPreCheckLimit,
            (await source.ImportAsync(name, maxBytes: 1)).FailureKind);
    }

    [Fact]
    public async Task TxtRetainsExistingByteRowArenaAndReplacementBoundaries()
    {
        using var source = new Fixture();
        const string content = "series\r\n10\r\n11\r\n";
        await source.WriteAsync("rows.txt", content);
        int exact = Encoding.UTF8.GetByteCount(content);
        var tooLarge = await source.ImportAsync("rows.txt", maxBytes: exact - 1);
        Assert.Equal(DslWorkbenchImportFailureKind.ExceededPreCheckLimit, tooLarge.FailureKind);
        Assert.Equal(exact, tooLarge.ActualFileBytes);
        Assert.True((await source.ImportAsync("rows.txt", maxBytes: exact)).Succeeded);

        await source.WriteAsync("stream.txt", "series\n10\n11\n");
        var streamLimit = await source.ImportAsync("stream.txt", maxBytes: Encoding.UTF8.GetByteCount("series\n10\n11\n"));
        Assert.Equal(DslWorkbenchImportFailureKind.InvalidDataOrIo, streamLimit.FailureKind);
        Assert.Contains("file byte stream exceeded", streamLimit.ErrorDetail, StringComparison.Ordinal);

        var rowLimit = await source.ImportAsync("rows.txt", limits: CalculatorLimits.Default with { MaxArrayLength = 1 });
        Assert.Equal(DslWorkbenchImportFailureKind.InvalidDataOrIo, rowLimit.FailureKind);
        Assert.Contains("Line 3", rowLimit.ErrorDetail, StringComparison.Ordinal);
        Assert.Contains("MaxArrayLength", rowLimit.ErrorDetail, StringComparison.Ordinal);

        var smallArena = CalculatorLimits.Default with { MaxArenaElements = 3 };
        var previousCounts = new Dictionary<string, int>(StringComparer.Ordinal) { ["series"] = 2, ["kept"] = 1 };
        var validReplacement = await source.ImportAsync("rows.txt", limits: smallArena, existing: previousCounts);
        Assert.True(validReplacement.Succeeded, validReplacement.ErrorDetail);
        Assert.Equal(new[] { 10m, 11m }, validReplacement.Arrays!["series"]);
        Assert.Equal(2, previousCounts["series"]);

        var tooMany = await source.ImportAsync("rows.txt", limits: smallArena, existing: new Dictionary<string, int> { ["kept"] = 2 });
        Assert.Equal(DslWorkbenchImportFailureKind.InvalidDataOrIo, tooMany.FailureKind);
        Assert.Contains("MaxArenaElements", tooMany.ErrorDetail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("cancel.CSV", "series\r\n1\r\n")]
    [InlineData("cancel.TXT", "series\r\n1\r\n")]
    [InlineData("cancel.JSON", """{"series":[1]}""")]
    public async Task SupportedParsersKeepCancellationClassification(string file, string content)
    {
        using var source = new Fixture();
        await source.WriteAsync(file, content);
        var result = await source.ImportAsync(file, cancellationToken: new CancellationToken(canceled: true));
        Assert.Equal(DslWorkbenchImportFailureKind.Cancelled, result.FailureKind);
        Assert.Null(result.Arrays);
        Assert.Equal(DslWorkbenchImportFailureKind.FileNotFound, (await source.ImportAsync("missing.tsv")).FailureKind);
    }

    [Theory]
    [InlineData("\n \t\r\n\"x\",\"y\"\r\"-1.25e2\",\"0\"\n\"0.025\",\"2\"")]
    [InlineData("\n \t\r\nx,y\r-1.25e2,0\n0.025,2\n")]
    public async Task QuotingPreservesDecodedHeadersAndFiniteDecimals(string text)
    {
        using var source = new Fixture();
        await source.WriteAsync("matrix.csv", text);
        var result = await source.ImportAsync("matrix.csv");
        Assert.True(result.Succeeded, result.ErrorDetail);
        Assert.Equal(new[] { -125m, 0.025m }, result.Arrays!["x"]);
        Assert.Equal(new[] { 0m, 2m }, result.Arrays["y"]);
        Assert.False(result.Arrays.ContainsKey("X"));
    }

    [Theory]
    [InlineData("\"1\"", "values", "1")]
    [InlineData("\"x\"\n\"1\"", "x", "1")]
    [InlineData("\"-3.5\"", "values", "-3.5")]
    public async Task OnlyTheInitialUtf8PreambleIsConsumed(string text, string variable, string expected)
    {
        using var source = new Fixture();
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        foreach (var fixture in new[] { bytes, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(bytes).ToArray() })
        {
            await source.WriteBytesAsync("values.csv", fixture);
            var result = await source.ImportAsync("values.csv");
            Assert.True(result.Succeeded, result.ErrorDetail);
            Assert.Equal(new[] { decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture) }, result.Arrays![variable]);
        }
    }

    [Theory]
    [InlineData("", "no data")]
    [InlineData("\uFEFF \r\n\n", "no data")]
    [InlineData(",\n1", "Line 1, column 1")]
    [InlineData("\"\"\n1", "Line 1, column 1")]
    [InlineData("\" \"\n1", "Line 1, column 1")]
    [InlineData("\r\n \r\n\"\"", "Line 3, column 1")]
    [InlineData("\"x\"\r\n \r\n1", "Line 2, column 1")]
    [InlineData("\"1\"\r\n\r\n2", "Line 2, column 1")]
    [InlineData("\"x\"\n\uFEFF1", "Line 2, column 1")]
    [InlineData("1,\uFEFF2", "Line 1, column 2")]
    [InlineData("\"x\",\"x\"", "Line 1, column 2: duplicate column")]
    [InlineData("\"1,234\"", "token '1,234'")]
    [InlineData("\"NaN\"", "Line 1, column 1")]
    [InlineData("\"79228162514264337593543950336\"", "Line 1, column 1")]
    [InlineData("a,b\n1,", "Line 2, column 2")]
    [InlineData("\"x\"\n\"1\",", "Line 2, column 2: expected 1 column")]
    [InlineData("\"x\",\"y\"\n\"1\"", "Line 2, column 2: expected 2 column")]
    [InlineData("\"x\"\n\"12\n34\"\n5", "Line 2, column 1")]
    [InlineData("\"x\"\n\"1\"\"", "Line 2, column 1: unterminated")]
    [InlineData("1,ab\"c", "Line 1, column 2: quote inside")]
    [InlineData("\"a\r\nb\",3\"0", "Line 2, column 2: quote inside")]
    [InlineData("\"a\rb\" ,0", "Line 2, column 1: text after")]
    [InlineData("1,\"a\r\nb", "Line 1, column 2: unterminated")]
    [InlineData("\"a\nb\",\"c\nd", "Line 2, column 2: unterminated")]
    public async Task QuotedCsvFailureNeverReturnsPartialArrays(string text, string detail)
    {
        using var source = new Fixture();
        await source.WriteAsync("bad.csv", text);
        var result = await source.ImportAsync("bad.csv");
        Assert.Equal(DslWorkbenchImportFailureKind.InvalidDataOrIo, result.FailureKind);
        Assert.Contains(detail, result.ErrorDetail, StringComparison.Ordinal);
        Assert.Null(result.Arrays);
    }

    [Theory]
    [InlineData("\r\n \n\"a\r\nb\",\"q\"\"u,ote\",,\r\"\",bare,\" \"")]
    [InlineData("\"a\"\"\",\"\"\"b\"\n\"x\ry\",\"v\nw\"\r\n")]
    [InlineData("\"1,234\"\n\"bad name\"")]
    public async Task LogicalRecordsMatchTheIndependentCsvReaderBeforeSemanticValidation(string text)
    {
        var expected = UserSeriesCsvReader.Read(text.Replace("\r\n", "\n").Replace('\r', '\n'), ',');
        Assert.False(expected.IsMalformed, expected.ErrorDetail);
        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        int i = 0;
        await foreach (var (start, cells) in DslWorkbenchFileService.ReadCsvRecordsAsync(reader, 4096, CancellationToken.None))
        {
            Assert.Equal(expected.Records[i].Line, start);
            Assert.Equal(expected.Records[i++].Cells.ToArray(), cells);
        }
        Assert.Equal(expected.Records.Count, i);
    }

    [Fact]
    public async Task QuotedRowsRetainByteLengthArenaAndReplacementBoundaries()
    {
        using var source = new Fixture();
        await source.WriteAsync("values.csv", "\"x\"");
        var header = await source.ImportAsync("values.csv");
        Assert.True(header.Succeeded, header.ErrorDetail);
        Assert.Empty(header.Arrays!["x"]);

        const string csv = "\"x\"\r\n\"-1\"\r\n\"0\"\r\n";
        await source.WriteAsync("values.csv", csv);
        var limits = CalculatorLimits.Default with { MaxArrayLength = 2, MaxArenaElements = 3 };
        var existing = new Dictionary<string, int> { ["x"] = 2, ["keep"] = 1 };
        var ok = await source.ImportAsync("values.csv", csv.Length, limits, existing);
        Assert.True(ok.Succeeded, ok.ErrorDetail);
        Assert.Equal(new[] { -1m, 0m }, ok.Arrays!["x"]);
        Assert.Equal(2, existing["x"]);
        Assert.Equal(DslWorkbenchImportFailureKind.ExceededPreCheckLimit, (await source.ImportAsync("values.csv", csv.Length - 1)).FailureKind);

        foreach (var (bound, name) in new[] { (limits with { MaxArrayLength = 1 }, "MaxArrayLength"), (limits with { MaxArenaElements = 2 }, "MaxArenaElements") })
        {
            var fail = await source.ImportAsync("values.csv", csv.Length, bound, existing);
            Assert.Null(fail.Arrays);
            Assert.Contains(name, fail.ErrorDetail);
            Assert.Contains("Line 3, column 1", fail.ErrorDetail);
        }

        const string multiline = "\"1\n\""; // 2+2 then 1+2 UTF-8 bytes under the existing estimate.
        await source.WriteAsync("values.csv", multiline);
        Assert.True((await source.ImportAsync("values.csv", 7)).Succeeded);
        var rejected = await source.ImportAsync("values.csv", 6);
        Assert.Null(rejected.Arrays);
        Assert.Contains("Line 2: file byte stream exceeded", rejected.ErrorDetail);
    }

    [Fact]
    public async Task CancellationBetweenPhysicalLinesInsideOneRecordIsObserved()
    {
        using var cancellation = new CancellationTokenSource();
        using var reader = new CancelOnSecondLineReader(cancellation);
        await using var records = DslWorkbenchFileService.ReadCsvRecordsAsync(reader, 4096, cancellation.Token).GetAsyncEnumerator();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await records.MoveNextAsync().AsTask());
        Assert.Equal(2, reader.ReadCount);
    }

    private sealed class CancelOnSecondLineReader(CancellationTokenSource cancellation)
        : StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("\"a\nb\"\n")))
    {
        public int ReadCount { get; private set; }

#nullable enable annotations
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            Assert.Equal(cancellation.Token, cancellationToken);
            if (++ReadCount == 2) cancellation.Cancel();
            return base.ReadLineAsync(cancellationToken);
        }
#nullable restore annotations
    }

    [Fact]
    public async Task CsvExportBytesDoNotChangeWithTheImportGrammar()
    {
        using var source = new Fixture();
        byte[] bytes = await source.ExportAsync(new("a,\"b\"", "", true, true, false, -2.5m, null, "", ""));
        Assert.Equal(Encoding.UTF8.GetBytes("Name,Status,Type,IndexOrLength,Value\n\"a,\"\"b\"\"\",OK,Scalar,1,-2.5\n"), bytes);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("sa-workbench-import-");
        private readonly DslWorkbenchFileService _service = new();

        public Task WriteAsync(string file, string text) => File.WriteAllTextAsync(Path.Combine(_directory.FullName, file), text);

        public Task WriteBytesAsync(string file, byte[] bytes) => File.WriteAllBytesAsync(Path.Combine(_directory.FullName, file), bytes);

        public async Task<byte[]> ExportAsync(DslWorkbenchExportRow row)
        {
            string path = Path.Combine(_directory.FullName, "result.csv");
            await _service.ExportResultsAsync(path, [row], default);
            return await File.ReadAllBytesAsync(path);
        }

        public Task<DslWorkbenchImportResult> ImportAsync(string file, long maxBytes = 4096, CalculatorLimits? limits = null,
            IReadOnlyDictionary<string, int>? existing = null, CancellationToken cancellationToken = default) =>
            _service.ImportArraysAsync(Path.Combine(_directory.FullName, file), maxBytes, limits ?? CalculatorLimits.Default,
                existing ?? new Dictionary<string, int>(), cancellationToken);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
