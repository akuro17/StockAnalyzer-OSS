using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// Text-to-decimal parsing of Python metadata must not depend on the thread culture, and the default master ticker list must be
/// created without a BOM and without leftover temporary files (IoHydrationWebAiReview, T5). The application sets en-US at
/// startup; a test host does not, so these tests set the cultures explicitly.
/// </summary>
[Collection("CultureSensitive")]
public sealed class ParquetMarketDataProviderInvariantParseTests : IDisposable
{
    private readonly CultureInfo _originalCulture = CultureInfo.CurrentCulture;

    public void Dispose() => CultureInfo.CurrentCulture = _originalCulture;

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("en-US")]
    public void ParseInvariantDecimal_IgnoresTheThreadCulture(string culture)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);

        Assert.Equal(1234.5m, ParquetMarketDataProvider.ParseInvariantDecimal("1234.5"));
        Assert.Equal(1234.5m, ParquetMarketDataProvider.ParseInvariantDecimal("1,234.5"));
        Assert.Equal(-0.25m, ParquetMarketDataProvider.ParseInvariantDecimal(" -0.25 "));
    }

    [Fact]
    public void ParseInvariantDecimal_DocumentsWhatTheCultureDependentCallGot()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

        Assert.Equal(12345m, Convert.ToDecimal("1234.5")); // the former behaviour under a comma-decimal culture
        Assert.Equal(1234.5m, ParquetMarketDataProvider.ParseInvariantDecimal("1234.5"));
    }

    [Theory]
    [InlineData("1e5")]
    [InlineData("$12.5")]
    [InlineData("(12.5)")]
    [InlineData("")]
    [InlineData("None")]
    public void ParseInvariantDecimal_RejectsWhatTheCurrentParserRejects(string text)
    {
        Assert.Throws<FormatException>(() => ParquetMarketDataProvider.ParseInvariantDecimal(text));
    }

    [Fact]
    public void ParseInvariantDecimal_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => ParquetMarketDataProvider.ParseInvariantDecimal(null!));
    }

    [Fact]
    public void DefaultTickerList_IsCreatedWithoutBomAndWithoutLeftovers()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(5, "MSFT");
        string directory = Path.Combine(Path.GetTempPath(), "sa_ticker_default_" + Guid.NewGuid().ToString("N"));
        string tickerList = Path.Combine(directory, "tickers.json");
        try
        {
            using var db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
            var settings = new MarketDataSettings { DailyDataPath = fixture.Settings.DailyDataPath, TickerListPath = tickerList };

            _ = new ParquetMarketDataProvider(db, UnavailablePythonService.Instance, Options.Create(settings), NullLogger<ParquetMarketDataProvider>.Instance);

            byte[] bytes = File.ReadAllBytes(tickerList);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            string[]? parsed = JsonSerializer.Deserialize<string[]>(System.Text.Encoding.UTF8.GetString(bytes));
            Assert.Equal(TickerListDefaults.DefaultSymbols, parsed);
            Assert.Equal(new[] { "tickers.json" }, Array.ConvertAll(Directory.GetFiles(directory), Path.GetFileName));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void DefaultTickerList_WhenExistingCustomFileExists_IsNeverOverwritten()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(5, "MSFT");
        string directory = Path.Combine(Path.GetTempPath(), "sa_ticker_preserve_" + Guid.NewGuid().ToString("N"));
        string tickerList = Path.Combine(directory, "tickers.json");
        try
        {
            Directory.CreateDirectory(directory);
            const string existingContent = "[\n  \"AAPL\",\n  \"7203-T\"\n]";
            File.WriteAllText(tickerList, existingContent, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using var db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
            var settings = new MarketDataSettings { DailyDataPath = fixture.Settings.DailyDataPath, TickerListPath = tickerList };

            _ = new ParquetMarketDataProvider(
                db,
                UnavailablePythonService.Instance,
                Options.Create(settings),
                NullLogger<ParquetMarketDataProvider>.Instance,
                TestDataStorageState.WritableState());

            Assert.Equal(existingContent, File.ReadAllText(tickerList));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{corrupt")]
    public void DefaultTickerList_WhenExistingEmptyArrayOrCorruptJsonExists_IsNeverOverwritten(string existingContent)
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(5, "MSFT");
        string directory = Path.Combine(Path.GetTempPath(), "sa_ticker_edge_" + Guid.NewGuid().ToString("N"));
        string tickerList = Path.Combine(directory, "tickers.json");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(tickerList, existingContent, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using var db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
            var settings = new MarketDataSettings { DailyDataPath = fixture.Settings.DailyDataPath, TickerListPath = tickerList };

            _ = new ParquetMarketDataProvider(
                db,
                UnavailablePythonService.Instance,
                Options.Create(settings),
                NullLogger<ParquetMarketDataProvider>.Instance,
                TestDataStorageState.WritableState());

            Assert.Equal(existingContent, File.ReadAllText(tickerList));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void DefaultTickerList_WhenReadOnlyAndMissing_IsNotCreated()
    {
        using var fixture = ReadOnlyDataTreeFixture.Create(5, "MSFT");
        string directory = Path.Combine(Path.GetTempPath(), "sa_ticker_ro_" + Guid.NewGuid().ToString("N"));
        string tickerList = Path.Combine(directory, "tickers.json");
        try
        {
            using var db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
            var settings = new MarketDataSettings { DailyDataPath = fixture.Settings.DailyDataPath, TickerListPath = tickerList };

            _ = new ParquetMarketDataProvider(
                db,
                UnavailablePythonService.Instance,
                Options.Create(settings),
                NullLogger<ParquetMarketDataProvider>.Instance,
                TestDataStorageState.ReadOnlyState());

            Assert.False(File.Exists(tickerList));
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void DuckDbParquetReadHelper_NormalizesLocalAndIsoOffsetTimestampsToUtc()
    {
        var utcInstant = new DateTime(2026, 6, 15, 1, 30, 0, DateTimeKind.Utc);
        var localFromUtc = utcInstant.ToLocalTime();

        var convertedUtc = DuckDbParquetReadHelper.ConvertToUtcDateTime(localFromUtc);
        Assert.Equal(DateTimeKind.Utc, convertedUtc.Kind);
        Assert.Equal(utcInstant, convertedUtc);

        Assert.Equal(new DateOnly(2026, 6, 15), DuckDbParquetReadHelper.ConvertToDateOnly(localFromUtc));
        Assert.Equal(new DateOnly(2026, 1, 3), DuckDbParquetReadHelper.ConvertToDateOnly("2026-01-02T22:00:00-04:00"));
        Assert.Equal(new DateTime(2026, 1, 3, 2, 0, 0, DateTimeKind.Utc), DuckDbParquetReadHelper.ConvertToUtcDateTime("2026-01-02T22:00:00-04:00"));
    }
}

[CollectionDefinition("CultureSensitive", DisableParallelization = true)]
public sealed class CultureSensitiveCollection { }
