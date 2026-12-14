using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class ParquetMarketDataProviderRegisteredTickersTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(5, "MSFT", "AAPL");
    private readonly DuckDBConnectionManager _db;

    public ParquetMarketDataProviderRegisteredTickersTests()
    {
        _db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        _fixture.Dispose();
    }

    private ParquetMarketDataProvider CreateProvider(MarketDataSettings? settings = null)
    {
        return new ParquetMarketDataProvider(
            _db,
            UnavailablePythonService.Instance,
            Options.Create(settings ?? _fixture.Settings),
            NullLogger<ParquetMarketDataProvider>.Instance);
    }

    [Fact]
    public async Task GetRegisteredTickersAsync_WhenTickerListPathNullOrEmpty_ThrowsDataUnavailableException()
    {
        var settings = new MarketDataSettings
        {
            DailyDataPath = _fixture.Settings.DailyDataPath,
            TickerListPath = ""
        };
        var provider = CreateProvider(settings);

        var ex = await Assert.ThrowsAsync<DataUnavailableException>(() => provider.GetRegisteredTickersAsync());
        Assert.Equal("No ticker list is configured.", ex.Message);
    }

    [Fact]
    public async Task GetRegisteredTickersAsync_WhenFileDoesNotExist_ThrowsDataUnavailableException()
    {
        var provider = CreateProvider();
        File.Delete(_fixture.TickerListPath);

        var ex = await Assert.ThrowsAsync<DataUnavailableException>(() => provider.GetRegisteredTickersAsync());
        Assert.Equal("The ticker list file is missing.", ex.Message);
    }

    [Fact]
    public async Task GetRegisteredTickersAsync_WhenFileIsCorruptJson_ThrowsDataUnavailableException()
    {
        await File.WriteAllTextAsync(_fixture.TickerListPath, "{ this is not valid json }");
        var provider = CreateProvider();

        var ex = await Assert.ThrowsAsync<DataUnavailableException>(() => provider.GetRegisteredTickersAsync());
        Assert.Equal("The ticker list could not be read.", ex.Message);
    }

    [Fact]
    public async Task GetRegisteredTickersAsync_WhenJsonIsNullLiteral_ThrowsDataUnavailableException()
    {
        await File.WriteAllTextAsync(_fixture.TickerListPath, "null");
        var provider = CreateProvider();

        var ex = await Assert.ThrowsAsync<DataUnavailableException>(() => provider.GetRegisteredTickersAsync());
        Assert.Equal("The ticker list could not be read.", ex.Message);
    }

    [Fact]
    public async Task GetRegisteredTickersAsync_WhenJsonIsNotArray_ThrowsDataUnavailableException()
    {
        await File.WriteAllTextAsync(_fixture.TickerListPath, "{\"tickers\": [\"MSFT\"]}");
        var provider = CreateProvider();

        var ex = await Assert.ThrowsAsync<DataUnavailableException>(() => provider.GetRegisteredTickersAsync());
        Assert.Equal("The ticker list could not be read.", ex.Message);
    }

    [Fact]
    public async Task GetRegisteredTickersAsync_WhenArrayIsEmpty_ReturnsEmptyList()
    {
        await File.WriteAllTextAsync(_fixture.TickerListPath, "[]");
        var provider = CreateProvider();

        var result = await provider.GetRegisteredTickersAsync();
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetRegisteredTickersAsync_WhenValid_ReturnsCanonicalDeduplicatedListPreservingOrder()
    {
        await File.WriteAllTextAsync(_fixture.TickerListPath, "[\"  msft  \", \"7203.T\", \"MSFT\", \"\", \"  \", \"AAPL\"]");
        var provider = CreateProvider();

        var result = await provider.GetRegisteredTickersAsync();
        Assert.Equal(new[] { "MSFT", "7203-T", "AAPL" }, result);
    }

    [Fact]
    public async Task GetRegisteredTickersAsync_WhenCorrupt_DoesNotFallBackToFolderCrawl()
    {
        await File.WriteAllTextAsync(_fixture.TickerListPath, "{corrupt}");
        var provider = CreateProvider();

        await Assert.ThrowsAsync<DataUnavailableException>(() => provider.GetRegisteredTickersAsync());
    }

    [Fact]
    public async Task GetAvailableTickersAsync_WhenCorrupt_MaintainsLegacyCrawlFallback()
    {
        await File.WriteAllTextAsync(_fixture.TickerListPath, "{corrupt}");
        var provider = CreateProvider();

        var result = await provider.GetAvailableTickersAsync();
        Assert.Contains("MSFT", result);
        Assert.Contains("AAPL", result);
    }

    [Fact]
    public async Task Constructor_WhenTickerListMissingEvenWithDailyParquets_SeedsDefaultSp500WithoutBackupOrTemp()
    {
        File.Delete(_fixture.TickerListPath);
        File.WriteAllBytes(Path.Combine(_fixture.DailyDirectory, "7203-T.parquet"), Array.Empty<byte>());

        var provider = CreateProvider();

        IReadOnlyList<string> registered = await provider.GetRegisteredTickersAsync();
        Assert.Equal(StockAnalyzer.Core.Common.TickerListDefaults.DefaultSymbols, registered);
        Assert.False(File.Exists(_fixture.TickerListPath + ".bak"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_fixture.TickerListPath)!, "*.tmp"));
    }

    [Fact]
    public void Constructor_WhenDailyDirectoryMissingOrEmpty_SeedsDefaultSp500WithoutBackupOrTemp()
    {
        File.Delete(_fixture.TickerListPath);
        Directory.Delete(_fixture.Settings.DailyDataPath!, recursive: true);

        _ = new ParquetMarketDataProvider(
            _db,
            UnavailablePythonService.Instance,
            Options.Create(_fixture.Settings),
            NullLogger<ParquetMarketDataProvider>.Instance,
            TestDataStorageState.WritableState());

        Assert.True(File.Exists(_fixture.TickerListPath));
        Assert.Equal("[\n  \"^GSPC\"\n]", File.ReadAllText(_fixture.TickerListPath).Replace("\r\n", "\n", StringComparison.Ordinal).Trim());
        Assert.False(File.Exists(_fixture.TickerListPath + ".bak"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_fixture.TickerListPath)!, "*.tmp"));
    }

    [Fact]
    public void Constructor_WhenReadOnlyAndTickerListMissing_CreatesNothing()
    {
        File.Delete(_fixture.TickerListPath);

        _ = new ParquetMarketDataProvider(
            _db,
            UnavailablePythonService.Instance,
            Options.Create(_fixture.Settings),
            NullLogger<ParquetMarketDataProvider>.Instance,
            TestDataStorageState.ReadOnlyState());

        Assert.False(File.Exists(_fixture.TickerListPath));
    }

    [Fact]
    public async Task AddAndRemoveTickersAsync_UseAtomicReplaceWithoutBackupOrTemp_WhileOpenForRead()
    {
        var provider = CreateProvider();

        using (var sharedReader = StockAnalyzer.Core.Common.AtomicJsonFile.OpenForRead(_fixture.TickerListPath))
        {
            await provider.AddTickersAsync(new[] { "nvda", "7203.T" });
            Assert.True(sharedReader.CanRead);
        }

        IReadOnlyList<string> afterAdd = await provider.GetRegisteredTickersAsync();
        Assert.Equal(new[] { "7203-T", "AAPL", "MSFT", "NVDA" }, afterAdd);
        Assert.False(File.Exists(_fixture.TickerListPath + ".bak"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_fixture.TickerListPath)!, "*.tmp"));

        await provider.RemoveTickerAsync("NVDA");
        IReadOnlyList<string> afterRemove = await provider.GetRegisteredTickersAsync();
        Assert.Equal(new[] { "7203-T", "AAPL", "MSFT" }, afterRemove);
        Assert.False(File.Exists(_fixture.TickerListPath + ".bak"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_fixture.TickerListPath)!, "*.tmp"));
    }
}
