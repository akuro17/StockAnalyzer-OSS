using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Services;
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

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("sa-workbench-import-");
        private readonly DslWorkbenchFileService _service = new();

        public Task WriteAsync(string file, string text) => File.WriteAllTextAsync(Path.Combine(_directory.FullName, file), text);

        public Task<DslWorkbenchImportResult> ImportAsync(string file, long maxBytes = 4096, CalculatorLimits? limits = null,
            IReadOnlyDictionary<string, int>? existing = null, CancellationToken cancellationToken = default) =>
            _service.ImportArraysAsync(Path.Combine(_directory.FullName, file), maxBytes, limits ?? CalculatorLimits.Default,
                existing ?? new Dictionary<string, int>(), cancellationToken);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
