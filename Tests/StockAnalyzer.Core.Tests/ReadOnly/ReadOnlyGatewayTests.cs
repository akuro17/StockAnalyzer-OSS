using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Tests.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.ReadOnly;

/// <summary>
/// Adapter fidelity (the gateway returns what the existing services return) and the read-only guarantee
/// (the multiset of {path, size, last write time, SHA-256} of the data tree is unchanged after a session).
/// Formula correctness stays with the indicator and backtest suites.
/// </summary>
public sealed class ReadOnlyGatewayTests : IDisposable
{
    private const string Msft = "MSFT";
    private const string Toyota = "7203.T";

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(20, Msft.ToLowerInvariant(), Toyota);
    private readonly DuckDBConnectionManager _db = new();

    public void Dispose()
    {
        _db.Dispose();
        _fixture.Dispose();
    }

    private IOptions<MarketDataSettings> MarketDataOptions => Options.Create(_fixture.Settings);

    private ReadOnlyStockAnalyzerGateway CreateGateway(Func<ParquetDataService, IDataService>? decorateDataService = null, IAnalysisPipelineService pipeline = null)
    {
        var source = new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(_db, UnavailablePythonService.Instance, MarketDataOptions));
        var parquet = new ParquetDataService(_db, MarketDataOptions);
        IDataService dataService = decorateDataService is null ? parquet : decorateDataService(parquet);
        var screener = new ScreenerService(dataService, new PythonIpcTestSettingsBase(), new IMarketDataProvider[] { new ReadOnlyMetadataMarketDataProvider(source) });
        return new ReadOnlyStockAnalyzerGateway(
            source,
            dataService,
            pipeline ?? new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default),
            screener,
            new FileReadOnlyTemplateSource(TemplateDirectory),
            new ScreenerTemplateEvaluator(screener),
            new BacktestRunPreparationService(dataService),
            CreateEvaluationService());
    }

    private static BacktestEvaluationService CreateEvaluationService()
        => new(new BacktestEngine(IndicatorFactory.Default), new BacktestReportGenerator(), new NoSamplingEvidenceTrustPolicy());

    private string TemplateDirectory => Path.Combine(_fixture.Root, "Templates", "Screener");

    private static CoreCandleData ToCore(CandleData c) => new(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);

    [Fact]
    public async Task GetAvailableTickers_ReturnsCanonicalSymbolsOfTheTickerList()
    {
        var tickers = await CreateGateway().GetAvailableTickersAsync();

        Assert.Equal(new[] { "MSFT", "7203-T" }, tickers);
    }

    [Fact]
    public async Task GetAvailableTickers_WhenTickerListCorrupt_ThrowsDataUnavailableException()
    {
        await File.WriteAllTextAsync(_fixture.TickerListPath, "{corrupt}");
        await Assert.ThrowsAsync<DataUnavailableException>(() => CreateGateway().GetAvailableTickersAsync());
    }

    [Fact]
    public async Task GetAvailableTickers_WhenTickerListMissing_FallsBackToStoredDailyFilesWithoutCreatingFile()
    {
        File.Delete(_fixture.TickerListPath);
        var before = _fixture.Snapshot();
        var readOnlyStorage = new DataStorageState(
            new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, string.Empty, "Read-only test"));
        var source = new ParquetReadOnlyMarketDataSource(
            new ParquetMarketDataProvider(_db, UnavailablePythonService.Instance, MarketDataOptions, dataStorageState: readOnlyStorage));

        IReadOnlyList<string> tickers = await source.GetAvailableTickersAsync();

        Assert.Equal(new[] { "7203-T", "MSFT" }, tickers);
        Assert.False(File.Exists(_fixture.TickerListPath));
        Assert.Equal(before, _fixture.Snapshot());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{corrupt")]
    [InlineData("""["MSFT", null]""")]
    [InlineData("""["MSFT", "A/B"]""")]
    public async Task VerifiedMasterRegistrationRejectsMissingOrInvalidEvidenceWithoutChangingAvailability(string invalidMaster)
    {
        var storage = new DataStorageState(
            new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, string.Empty, "Read-only test"));
        var source = new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(
            _db, UnavailablePythonService.Instance, MarketDataOptions, dataStorageState: storage));

        Assert.Equal(new[] { "MSFT", "7203-T" }, await source.GetVerifiedRegisteredTickersAsync());
        if (invalidMaster is null) File.Delete(_fixture.TickerListPath);
        else await File.WriteAllTextAsync(_fixture.TickerListPath, invalidMaster);
        var before = _fixture.Snapshot();
        await Assert.ThrowsAsync<DataUnavailableException>(() => source.GetVerifiedRegisteredTickersAsync());

        if (invalidMaster is null)
        {
            Assert.Equal(new[] { "7203-T", "MSFT" }, await source.GetAvailableTickersAsync());
        }
        else if (invalidMaster.StartsWith("[", StringComparison.Ordinal))
        {
            Assert.Equal(new[] { "MSFT" }, await source.GetAvailableTickersAsync());
        }

        Assert.Equal(before, _fixture.Snapshot());
    }

    [Theory]
    [InlineData(TimeFrame.D1, 5)]
    [InlineData(TimeFrame.D1, 20)]
    [InlineData(TimeFrame.W1, 2)]
    [InlineData(TimeFrame.MN1, 1)]
    public async Task GetCandles_EqualsTheTimeFrameManagerResultInChronologicalOrder(TimeFrame timeFrame, int count)
    {
        var expected = await new TimeFrameManager(new ParquetDataService(_db, MarketDataOptions)).GetCandlesAsync("7203-T", timeFrame, count);

        var actual = await CreateGateway().GetCandlesAsync("7203.t", timeFrame, count);

        Assert.NotEmpty(actual);
        Assert.Equal(expected, actual);
        Assert.Equal(actual.OrderBy(c => c.Timestamp).ToList(), actual);
    }

    [Fact]
    public async Task GetCandles_ReturnsOnlyTheLatestBars()
    {
        var all = await CreateGateway().GetCandlesAsync(Msft, TimeFrame.D1, 20);

        var latest = await CreateGateway().GetCandlesAsync(Msft, TimeFrame.D1, 5);

        Assert.Equal(all.Skip(15).ToList(), latest);
    }

    [Fact]
    public async Task GetCandles_EachCallStartsWithAnEmptyCache()
    {
        var gateway = CreateGateway();
        var first = await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 5);

        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, Msft, days: 25);
        var second = await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 5);

        Assert.NotEqual(first.Last().Timestamp, second.Last().Timestamp);
        Assert.Equal(new DateTime(2024, 1, 25), second.Last().Timestamp.Date);
    }

    [Theory]
    [InlineData(TimeFrame.M1)]
    [InlineData(TimeFrame.H1)]
    [InlineData(TimeFrame.H4)]
    public async Task GetCandles_RejectsFramesTheDataLayerCannotLoad(TimeFrame timeFrame)
    {
        await Assert.ThrowsAsync<NotSupportedException>(() => CreateGateway().GetCandlesAsync(Msft, timeFrame, 5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetCandles_RejectsANonPositiveCount(int count)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => CreateGateway().GetCandlesAsync(Msft, TimeFrame.D1, count));
    }

    [Fact]
    public async Task GetCandlesUpTo_CutsAtTheDateAndKeepsTheLatestBarsUpToIt()
    {
        var all = await CreateGateway().GetCandlesAsync(Msft, TimeFrame.D1, 20);

        var cut = await CreateGateway().GetCandlesUpToAsync(Msft, TimeFrame.D1, new DateOnly(2024, 1, 12), 5);

        Assert.Equal(all.Skip(7).Take(5).ToList(), cut);
        Assert.Equal(new DateTime(2024, 1, 12), cut[^1].Timestamp.Date);
    }

    [Fact]
    public async Task GetCandlesUpTo_ReachesADateOlderThanTheNewestCountBars()
    {
        var all = await CreateGateway().GetCandlesAsync(Msft, TimeFrame.D1, 20);

        var cut = await CreateGateway().GetCandlesUpToAsync(Msft, TimeFrame.D1, new DateOnly(2024, 1, 6), 3);

        var newest = await CreateGateway().GetCandlesAsync(Msft, TimeFrame.D1, 3);

        Assert.Equal(all.Skip(3).Take(3).ToList(), cut);
        Assert.All(newest, bar => Assert.True(DateOnly.FromDateTime(bar.Timestamp) > new DateOnly(2024, 1, 6)));
    }

    [Fact]
    public async Task GetCandlesUpTo_ReturnsFewerBarsWhenFewerAreStoredAndNoneBeforeTheFirstBar()
    {
        var all = await CreateGateway().GetCandlesAsync(Msft, TimeFrame.D1, 20);

        Assert.Equal(all.Take(2).ToList(), await CreateGateway().GetCandlesUpToAsync(Msft, TimeFrame.D1, new DateOnly(2024, 1, 2), 5));
        Assert.Equal(all, await CreateGateway().GetCandlesUpToAsync(Msft, TimeFrame.D1, DateOnly.MaxValue, 500));
        Assert.Empty(await CreateGateway().GetCandlesUpToAsync(Msft, TimeFrame.D1, new DateOnly(2023, 12, 31), 5));
        Assert.Empty(await CreateGateway().GetCandlesUpToAsync("NOSUCH", TimeFrame.D1, DateOnly.MaxValue, 5));
    }

    [Theory]
    [InlineData(TimeFrame.W1, 3)]
    [InlineData(TimeFrame.MN1, 1)]
    public async Task GetCandlesUpTo_AWeeklyOrMonthlyFrameIsAggregatedFromTheWholeHistory(TimeFrame timeFrame, int expectedBars)
    {
        var whole = await new TimeFrameManager(new ParquetDataService(_db, MarketDataOptions)).GetCandlesAsync("7203-T", timeFrame, 0);

        var actual = await CreateGateway().GetCandlesUpToAsync("7203.t", timeFrame, DateOnly.MaxValue, 100);

        Assert.Equal(expectedBars, actual.Count);
        Assert.Equal(whole, actual);
        Assert.Equal(whole.Skip(whole.Count - 1).ToList(), await CreateGateway().GetCandlesUpToAsync("7203.t", timeFrame, DateOnly.MaxValue, 1));
    }

    /// <summary>Flat closes of 100 for 20 consecutive days from Monday 2024-01-01, with a spike to 500 on Jan 11 and a crash to 10 on Jan 12 (open = close - 0.2, high = close + 0.5, low = close - 0.5, volume 1000).</summary>
    private void SeedSpikeAfterJan10(string symbol)
    {
        var closes = Enumerable.Repeat(100m, 20).ToArray();
        closes[10] = 500m;
        closes[11] = 10m;
        ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(_fixture.DailyDirectory, symbol, closes);
    }

    [Fact]
    public async Task GetCandlesUpTo_AWeeklyBarHoldsOnlyTheDaysUpToTheDateAndNoLaterDayReachesIt()
    {
        SeedSpikeAfterJan10("SPIKE");

        var cut = await CreateGateway().GetCandlesUpToAsync("SPIKE", TimeFrame.W1, new DateOnly(2024, 1, 10), 100);

        Assert.Equal(2, cut.Count);
        Assert.Equal(new CandleData(new DateTime(2024, 1, 1), 99.8m, 100.5m, 99.5m, 100m, 7000), cut[0]); // the leading week is whole: 7 days, none truncated by the load
        Assert.Equal(new CandleData(new DateTime(2024, 1, 8), 99.8m, 100.5m, 99.5m, 100m, 3000), cut[1]); // Jan 8-10 only: neither the spike (Jan 11) nor the crash (Jan 12)
        Assert.Equal(new DateTime(2024, 1, 8), cut[1].Timestamp); // still dated by its first day
    }

    [Fact]
    public async Task GetCandlesUpTo_AWeeklyBarTakesInTheSpikeAndTheCrashExactlyFromTheirOwnDay()
    {
        SeedSpikeAfterJan10("SPIKE");

        var onSpikeDay = await CreateGateway().GetCandlesUpToAsync("SPIKE", TimeFrame.W1, new DateOnly(2024, 1, 11), 1);
        var onCrashDay = await CreateGateway().GetCandlesUpToAsync("SPIKE", TimeFrame.W1, new DateOnly(2024, 1, 12), 1);
        var wholeWeek = await CreateGateway().GetCandlesUpToAsync("SPIKE", TimeFrame.W1, new DateOnly(2024, 1, 14), 1);

        Assert.Equal(new CandleData(new DateTime(2024, 1, 8), 99.8m, 500.5m, 99.5m, 500m, 4000), Assert.Single(onSpikeDay));
        Assert.Equal(new CandleData(new DateTime(2024, 1, 8), 99.8m, 500.5m, 9.5m, 10m, 5000), Assert.Single(onCrashDay));
        Assert.Equal(new CandleData(new DateTime(2024, 1, 8), 99.8m, 500.5m, 9.5m, 100m, 7000), Assert.Single(wholeWeek));
    }

    [Fact]
    public async Task GetCandlesUpTo_AMonthlyBarHoldsOnlyTheDaysUpToTheDate()
    {
        SeedSpikeAfterJan10("SPIKE");

        var beforeTheSpike = await CreateGateway().GetCandlesUpToAsync("SPIKE", TimeFrame.MN1, new DateOnly(2024, 1, 10), 100);
        var wholeData = await CreateGateway().GetCandlesUpToAsync("SPIKE", TimeFrame.MN1, new DateOnly(2024, 1, 31), 100);

        Assert.Equal(new CandleData(new DateTime(2024, 1, 1), 99.8m, 100.5m, 99.5m, 100m, 10000), Assert.Single(beforeTheSpike));
        Assert.Equal(new CandleData(new DateTime(2024, 1, 1), 99.8m, 500.5m, 9.5m, 100m, 20000), Assert.Single(wholeData));
    }

    [Theory]
    [InlineData(TimeFrame.W1)]
    [InlineData(TimeFrame.MN1)]
    public async Task GetCandlesUpTo_ABarCutAtTheDateEqualsAggregatingTheDailyBarsUpToThatDate(TimeFrame timeFrame)
    {
        SeedSpikeAfterJan10("SPIKE");
        var endDate = new DateOnly(2024, 1, 10);
        var daily = await CreateGateway().GetCandlesUpToAsync("SPIKE", TimeFrame.D1, endDate, 100);

        var cut = await CreateGateway().GetCandlesUpToAsync("SPIKE", timeFrame, endDate, 100);

        Assert.Equal(10, daily.Count);
        Assert.Equal(TimeFrameAggregator.AggregateToPeriodStart(daily, timeFrame), cut);
        Assert.All(cut, bar => Assert.True(DateOnly.FromDateTime(bar.Timestamp) <= endDate));
    }

    [Theory]
    [InlineData(TimeFrame.M1)]
    [InlineData(TimeFrame.H1)]
    [InlineData(TimeFrame.H4)]
    public async Task GetCandlesUpTo_RejectsFramesTheDataLayerCannotLoad(TimeFrame timeFrame)
    {
        await Assert.ThrowsAsync<NotSupportedException>(() => CreateGateway().GetCandlesUpToAsync(Msft, timeFrame, DateOnly.MaxValue, 5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetCandlesUpTo_RejectsANonPositiveCount(int count)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => CreateGateway().GetCandlesUpToAsync(Msft, TimeFrame.D1, DateOnly.MaxValue, count));
    }

    [Fact]
    public async Task GetCandlesUpTo_RejectsAMalformedSymbolBeforeAnyLookup()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => CreateGateway().GetCandlesUpToAsync("../MSFT", TimeFrame.D1, DateOnly.MaxValue, 5));
    }

    public static TheoryData<string> UnsafeSymbols => new()
    {
        "", " ", "../MSFT", "..\\MSFT", "C:\\MSFT", "C:MSFT", "sub/MSFT", "sub\\MSFT", "A\0B", new string('A', TickerSymbol.MaxLength + 1),
    };

    [Theory]
    [MemberData(nameof(UnsafeSymbols))]
    public async Task EverySymbolMember_RejectsMalformedSymbolsBeforeAnyLookup(string symbol)
    {
        var gateway = CreateGateway();

        await Assert.ThrowsAsync<ArgumentException>(() => gateway.GetCandlesAsync(symbol, TimeFrame.D1, 5));
        await Assert.ThrowsAsync<ArgumentException>(() => gateway.GetStoredTickerMetadataAsync(symbol));
        await Assert.ThrowsAsync<ArgumentException>(() => gateway.GetTimeSeriesLastUpdatedAsync(symbol));
        await Assert.ThrowsAsync<ArgumentException>(() => gateway.GetCoverageAsync(symbol));
    }

    [Fact]
    public async Task GetCoverage_NamesTheTimeFramesWhoseBarsCannotBeRead_AndKeepsTheOtherSymbolsIntact()
    {
        // Weekly and monthly bars are aggregated from the daily file, so an unreadable daily load makes all three time frames unreadable.
        var gateway = CreateGateway(parquet => new ThrowingDataService(parquet, symbol => symbol == Toyota.Replace('.', '-'), new IOException("disk gone")));

        SymbolCoverage broken = await gateway.GetCoverageAsync(Toyota);
        SymbolCoverage healthy = await gateway.GetCoverageAsync(Msft);

        Assert.False(broken.Found);
        Assert.Empty(broken.TimeFrames);
        Assert.Equal(new[] { TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1 }, broken.UnreadableTimeFrames);

        Assert.True(healthy.Found);
        Assert.Empty(healthy.UnreadableTimeFrames);
        Assert.Contains(healthy.TimeFrames, c => c.TimeFrame == TimeFrame.D1 && c.BarCount == 20);
    }

    [Theory]
    [InlineData(ParquetDataServiceLoadCharacterizationTests.Kind.Corrupt)]
    [InlineData(ParquetDataServiceLoadCharacterizationTests.Kind.ZeroBytes)]
    public async Task GetCoverage_AnUnreadableDailyFileNamesAllThreeTimeFrames_AndTheOtherSymbolIsUnaffected(ParquetDataServiceLoadCharacterizationTests.Kind kind)
    {
        ParquetDataServiceLoadCharacterizationTests.Prepare(kind, Path.Combine(_fixture.DailyDirectory, "7203-T.parquet"));
        var gateway = CreateGateway();

        SymbolCoverage broken = await gateway.GetCoverageAsync(Toyota);
        SymbolCoverage healthy = await gateway.GetCoverageAsync(Msft);

        Assert.False(broken.Found);
        Assert.Empty(broken.TimeFrames);
        Assert.Equal(new[] { TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1 }, broken.UnreadableTimeFrames);
        Assert.True(healthy.Found);
        Assert.Empty(healthy.UnreadableTimeFrames);
    }

    [Theory]
    [InlineData(ParquetDataServiceLoadCharacterizationTests.Kind.Missing)]
    [InlineData(ParquetDataServiceLoadCharacterizationTests.Kind.HeaderOnly)]
    public async Task GetCoverage_AMissingFileAndAFileWithoutRowsAreNoDataNotUnreadable(ParquetDataServiceLoadCharacterizationTests.Kind kind)
    {
        ParquetDataServiceLoadCharacterizationTests.Prepare(kind, Path.Combine(_fixture.DailyDirectory, "7203-T.parquet"));

        SymbolCoverage coverage = await CreateGateway().GetCoverageAsync(Toyota);

        Assert.False(coverage.Found);
        Assert.Empty(coverage.TimeFrames);
        Assert.Empty(coverage.UnreadableTimeFrames);
    }

    [Fact]
    public async Task GetCoverage_AReadableSymbolHasTheSameCoverageWithAndWithoutTheReadStatus()
    {
        SymbolCoverage withStatus = await CreateGateway().GetCoverageAsync(Msft);
        SymbolCoverage plain = await CreateGateway(parquet => new PlainDataService(parquet)).GetCoverageAsync(Msft);

        Assert.True(withStatus.Found);
        Assert.Equal(plain.TimeFrames, withStatus.TimeFrames);
        Assert.Equal(plain.UnreadableTimeFrames, withStatus.UnreadableTimeFrames);
        Assert.Equal(plain.Found, withStatus.Found);
    }

    [Theory]
    [InlineData(ParquetDataServiceLoadCharacterizationTests.Kind.Valid, 1)]
    [InlineData(ParquetDataServiceLoadCharacterizationTests.Kind.Corrupt, 1)]
    [InlineData(ParquetDataServiceLoadCharacterizationTests.Kind.Missing, 1)]
    public async Task GetCoverage_TheDailyFileIsReadOnceNoMatterHowManyTimeFramesAreBuiltFromIt(ParquetDataServiceLoadCharacterizationTests.Kind kind, int expectedDailyReads)
    {
        ParquetDataServiceLoadCharacterizationTests.Prepare(kind, Path.Combine(_fixture.DailyDirectory, "MSFT.parquet"));
        CountingStatusDataService counting = null;
        var gateway = CreateGateway(parquet => counting = new CountingStatusDataService(parquet));

        _ = await gateway.GetCoverageAsync(Msft);

        Assert.Equal(expectedDailyReads, counting!.DailyReads);
    }

    [Fact]
    public async Task GetCoverage_CancellationFromTheStatusReadIsNeverReportedAsUnreadable()
    {
        var gateway = CreateGateway(parquet => new CancellingStatusDataService(parquet));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gateway.GetCoverageAsync(Msft));
    }

    [Fact]
    public async Task GetCoverage_ASymbolWithNothingStoredHasNoUnreadableTimeFrames()
    {
        var coverage = await CreateGateway().GetCoverageAsync("NOSUCH");

        Assert.False(coverage.Found);
        Assert.Empty(coverage.TimeFrames);
        Assert.Empty(coverage.UnreadableTimeFrames);
    }

    [Fact]
    public async Task GetCoverage_CancellationIsNeverReportedAsUnreadable()
    {
        var gateway = CreateGateway(parquet => new ThrowingDataService(parquet, _ => true, new OperationCanceledException()));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gateway.GetCoverageAsync(Msft));
    }

    /// <summary>A data service that wraps the real one and does not offer the read status, as every wrapping data service does.</summary>
    private sealed class PlainDataService : IDataService
    {
        private readonly IDataService _inner;

        public PlainDataService(IDataService inner) => _inner = inner;

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => _inner.LoadCandlesAsync(symbol, timeFrame, count);
    }

    /// <summary>Counts every read of the daily file, whichever entry point asks for it.</summary>
    private sealed class CountingStatusDataService : IDataService, IDataReadStatusSource
    {
        private readonly ParquetDataService _inner;

        public CountingStatusDataService(ParquetDataService inner) => _inner = inner;

        public int DailyReads { get; private set; }

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            if (timeFrame == TimeFrame.D1) DailyReads++;
            return _inner.LoadCandlesAsync(symbol, timeFrame, count);
        }

        public Task<DataReadResult> LoadCandlesWithStatusAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken = default)
        {
            if (timeFrame == TimeFrame.D1) DailyReads++;
            return _inner.LoadCandlesWithStatusAsync(symbol, timeFrame, count, cancellationToken);
        }
    }

    private sealed class CancellingStatusDataService : IDataService, IDataReadStatusSource
    {
        private readonly IDataService _inner;

        public CancellingStatusDataService(IDataService inner) => _inner = inner;

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => _inner.LoadCandlesAsync(symbol, timeFrame, count);

        public Task<DataReadResult> LoadCandlesWithStatusAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken = default)
            => Task.FromException<DataReadResult>(new OperationCanceledException());
    }

    /// <summary>Delegates to the real data service except for the symbols selected, where the load fails with the exception given.</summary>
    private sealed class ThrowingDataService : IDataService
    {
        private readonly IDataService _inner;
        private readonly Func<string, bool> _fails;
        private readonly Exception _error;

        public ThrowingDataService(IDataService inner, Func<string, bool> fails, Exception error)
        {
            _inner = inner;
            _fails = fails;
            _error = error;
        }

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => _fails(symbol) ? Task.FromException<IReadOnlyList<CandleData>>(_error) : _inner.LoadCandlesAsync(symbol, timeFrame, count);

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count, bool includePartialBar, CancellationToken cancellationToken = default)
            => _fails(symbol) ? Task.FromException<IReadOnlyList<CandleData>>(_error) : _inner.LoadCandlesAsync(symbol, timeFrame, count, includePartialBar, cancellationToken);
    }

    [Fact]
    public async Task GetStoredTickerMetadata_IsNullWhenNothingIsStored()
    {
        Assert.Null(await CreateGateway().GetStoredTickerMetadataAsync(Msft));
    }

    [Fact]
    public async Task GetStoredTickerMetadata_ReturnsTheStoredRecordAndDoesNotWrite()
    {
        await _fixture.SeedMetadataAsync(Msft, TickerMetadata.Unknown with { ShortName = "Microsoft", Sector = "Technology" });
        var before = _fixture.Snapshot();

        var metadata = await CreateGateway().GetStoredTickerMetadataAsync("msft");

        Assert.NotNull(metadata);
        Assert.Equal("Microsoft", metadata.Value.ShortName);
        Assert.Equal("Technology", metadata.Value.Sector);
        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task GetStoredTickerMetadata_ReportsAnUnreadableStoredFileAsDataUnavailable()
    {
        File.WriteAllBytes(Path.Combine(_fixture.MetadataDirectory, "MSFT.meta.parquet"), new byte[] { 1, 2, 3, 4 });

        await Assert.ThrowsAsync<DataUnavailableException>(() => CreateGateway().GetStoredTickerMetadataAsync(Msft));
    }

    [Fact]
    public async Task GetTimeSeriesLastUpdated_IsSetForAStoredSymbolAndNullOtherwise()
    {
        var gateway = CreateGateway();

        Assert.NotNull(await gateway.GetTimeSeriesLastUpdatedAsync(Msft));
        Assert.Null(await gateway.GetTimeSeriesLastUpdatedAsync("NOSUCH"));
    }

    [Fact]
    public async Task CalculateIndicators_EqualsTheDirectPipelineResult()
    {
        var gateway = CreateGateway();
        var candles = (await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 20)).Select(ToCore).ToList();
        var settings = new[]
        {
            new CoreIndicatorSettings { Id = "sma", IsEnabled = true, TypeEnum = IndicatorType.SMA, ParameterObject = new CoreSmaParameter { Period = 5 } },
        };
        var direct = new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default);

        var expected = await direct.CalculateIndicatorsAsync(candles, settings);
        var actual = await gateway.CalculateIndicatorsAsync(candles, settings);

        Assert.True(actual["sma"].IsSuccessful);
        Assert.Equal(expected["sma"].MainValues, actual["sma"].MainValues);
    }

    private static List<CoreIndicatorSettings> OneSma() => new() { new CoreIndicatorSettings { Id = "sma", IsEnabled = true, TypeEnum = IndicatorType.SMA, ParameterObject = new CoreSmaParameter { Period = 5 } } };

#nullable enable
    /// <summary>A pipeline that offers only the plain interface (like the chart's fakes): the gateway has no token to give it.</summary>
    private class PlainOnlyPipeline : IAnalysisPipelineService
    {
        private readonly AnalysisPipelineService _real = new(pythonService: null, indicatorFactory: IndicatorFactory.Default);

        public int PlainCalls { get; private set; }

        public Dictionary<string, IIndicatorResult> CalculateIndicators(IReadOnlyList<CoreCandleData> candles, IEnumerable<CoreIndicatorSettings> settings, IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol = null)
            => _real.CalculateIndicators(candles, settings, secondaryCandlesBySymbol);

        public Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(IReadOnlyList<CoreCandleData> candles, IEnumerable<CoreIndicatorSettings> settings, IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol = null)
        {
            PlainCalls++;
            return ((IAnalysisPipelineService)_real).CalculateIndicatorsAsync(candles, settings, secondaryCandlesBySymbol);
        }

        public ReverseWatchCurveData? CalculateReverseWatch(IReadOnlyList<CoreCandleData> candles, int period, string symbol, bool isMaBased = true, bool isLogScaleVolume = false, int dataCount = 0)
            => _real.CalculateReverseWatch(candles, period, symbol, isMaBased, isLogScaleVolume, dataCount);

        public decimal CalculateAtr(IReadOnlyList<CoreCandleData> candles, int period) => _real.CalculateAtr(candles, period);
    }

    /// <summary>A pipeline that also offers the token-aware call and records which of the two it was asked.</summary>
    private sealed class TokenAwarePipeline : PlainOnlyPipeline, ICancellableIndicatorCalculation
    {
        private readonly AnalysisPipelineService _aware = new(pythonService: null, indicatorFactory: IndicatorFactory.Default);

        public List<CancellationToken> Tokens { get; } = new();

        public Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(IReadOnlyList<CoreCandleData> candles, IEnumerable<CoreIndicatorSettings> settings, IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol, CancellationToken cancellationToken)
        {
            Tokens.Add(cancellationToken);
            return _aware.CalculateIndicatorsAsync(candles, settings, secondaryCandlesBySymbol, cancellationToken);
        }
    }
#nullable restore

    [Fact]
    public void TheGatewayOffersTheTokenAwareCalculation()
    {
        Assert.IsAssignableFrom<ICancellableIndicatorCalculation>(CreateGateway());
    }

    [Fact]
    public async Task ATokenAwarePipelineGetsTheCallersToken_AndTheResultEqualsThePlainCall()
    {
        var pipeline = new TokenAwarePipeline();
        var gateway = CreateGateway(pipeline: pipeline);
        var candles = (await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 20)).Select(ToCore).ToList();
        using var source = new CancellationTokenSource();

        var aware = await ((ICancellableIndicatorCalculation)gateway).CalculateIndicatorsAsync(candles, OneSma(), null, source.Token);
        var plain = await gateway.CalculateIndicatorsAsync(candles, OneSma());

        Assert.Equal(source.Token, Assert.Single(pipeline.Tokens));
        Assert.Equal(1, pipeline.PlainCalls);
        Assert.Equal(plain["sma"].MainValues, aware["sma"].MainValues);
    }

    [Fact]
    public async Task ACancelledTokenStopsTheGatewayCalculationWithoutAResult()
    {
        var gateway = CreateGateway();
        var candles = (await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 20)).Select(ToCore).ToList();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ((ICancellableIndicatorCalculation)gateway).CalculateIndicatorsAsync(candles, OneSma(), null, cancelled.Token));
    }

    [Fact]
    public async Task APipelineWithoutTheTokenAwareCallIsCalledPlainAndTheTokenIsIgnored()
    {
        var pipeline = new PlainOnlyPipeline();
        var gateway = CreateGateway(pipeline: pipeline);
        var candles = (await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 20)).Select(ToCore).ToList();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var result = await ((ICancellableIndicatorCalculation)gateway).CalculateIndicatorsAsync(candles, OneSma(), null, cancelled.Token);

        Assert.Equal(1, pipeline.PlainCalls);
        Assert.True(result["sma"].IsSuccessful);
    }

    [Fact]
    public async Task ThePlainGatewayCallStillUsesThePlainPipelineCall()
    {
        var pipeline = new TokenAwarePipeline();
        var gateway = CreateGateway(pipeline: pipeline);
        var candles = (await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 20)).Select(ToCore).ToList();

        await gateway.CalculateIndicatorsAsync(candles, OneSma());

        Assert.Equal(1, pipeline.PlainCalls);
        Assert.Empty(pipeline.Tokens);
    }

    [Fact]
    public async Task ASessionOfEveryMemberIncludingFailuresLeavesTheDataTreeUnchanged()
    {
        var before = _fixture.Snapshot();
        var gateway = CreateGateway();

        await gateway.GetAvailableTickersAsync();
        var candles = await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 20);
        await gateway.GetCandlesAsync(Toyota, TimeFrame.W1, 3);
        await gateway.GetStoredTickerMetadataAsync(Msft);
        await gateway.GetTimeSeriesLastUpdatedAsync(Toyota);
        await gateway.CalculateIndicatorsAsync(candles.Select(ToCore).ToList(), new[]
        {
            new CoreIndicatorSettings { Id = "sma", IsEnabled = true, TypeEnum = IndicatorType.SMA, ParameterObject = new CoreSmaParameter { Period = 5 } },
        });
        await Assert.ThrowsAsync<ArgumentException>(() => gateway.GetCandlesAsync("../x", TimeFrame.D1, 5));
        await Assert.ThrowsAsync<NotSupportedException>(() => gateway.GetCandlesAsync(Msft, TimeFrame.H1, 5));
        Assert.Empty(await gateway.GetCandlesAsync("NOSUCH", TimeFrame.D1, 5));
        await gateway.RunScreenerAsync(new[] { Msft, Toyota }, CloseAbove(100m), TimeFrame.D1);
        await gateway.RunScreenerAsync(new[] { Msft }, SectorEquals("Technology"), TimeFrame.D1);
        await Assert.ThrowsAsync<ArgumentException>(() => gateway.RunScreenerAsync(new[] { "../x" }, CloseAbove(100m), TimeFrame.D1));

        Assert.Equal(before, _fixture.Snapshot());
    }

    private static IScreeningCondition CloseAbove(decimal level) => new ScreenerIndicatorEntry
    {
        LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.Price, OutputName = "Close", CustomDisplayName = "Close" },
        Operator = ComparisonOperator.GreaterThan,
        TargetMode = RightHandTargetMode.NumericValue,
        RightNumericValue = level,
    };

    private static IScreeningCondition SectorEquals(string sector) => new ScreenerIndicatorEntry
    {
        LeftHand = new ScreenerIndicatorSideConfig { OutputName = "Sector", CategoryType = ScreenerItemCategoryType.Column },
        Operator = ComparisonOperator.Equal,
        TargetMode = RightHandTargetMode.StringValue,
        RightStringValue = sector,
        CategoryType = ScreenerItemCategoryType.Column,
    };

    [Fact]
    public async Task RunScreener_EqualsTheScreenerServiceResultAndReturnsCanonicalSymbolsInInputOrder()
    {
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, Toyota.Replace('.', '-'), days: 8);
        var source = new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(_db, UnavailablePythonService.Instance, MarketDataOptions));
        var direct = new ScreenerService(new ParquetDataService(_db, MarketDataOptions), new PythonIpcTestSettingsBase(), new IMarketDataProvider[] { new ReadOnlyMetadataMarketDataProvider(source) });
        var condition = CloseAbove(104m);

        var expected = await direct.ScreenAsync(new List<string> { "MSFT", "7203-T" }, condition, TimeFrame.D1, new Progress<int>(), CancellationToken.None);
        var actual = await CreateGateway().RunScreenerAsync(new[] { "msft", "7203.t" }, condition, TimeFrame.D1);

        Assert.Equal(new[] { "MSFT" }, expected); // the 20-bar series closes at 105, the 8-bar one at 102
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task RunScreener_ReadsTheStoredMetadataForAColumnConditionAndAMissingOneDoesNotMatch()
    {
        await _fixture.SeedMetadataAsync(Msft, TickerMetadata.Unknown with { ShortName = "Microsoft", Sector = "Technology" });

        var matched = await CreateGateway().RunScreenerAsync(new[] { Msft, Toyota }, SectorEquals("technology"), TimeFrame.D1);

        Assert.Equal(new[] { Msft }, matched);
    }

    [Fact]
    public async Task RunScreener_RejectsAnUnsupportedFrameAndACancelledToken()
    {
        var gateway = CreateGateway();

        await Assert.ThrowsAsync<NotSupportedException>(() => gateway.RunScreenerAsync(new[] { Msft }, CloseAbove(1m), TimeFrame.H1));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gateway.RunScreenerAsync(new[] { Msft, Toyota }, CloseAbove(1m), TimeFrame.D1, cancelled.Token));
    }

    [Fact]
    public async Task RunScreener_AnOffsetAboveTheApplicationSettingIsRefused()
    {
        var condition = new ScreenerIndicatorEntry
        {
            LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.Price, OutputName = "Close", CustomDisplayName = "Close", Offset = 1_000_000 },
            Operator = ComparisonOperator.GreaterThan,
            RightNumericValue = 1m,
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => CreateGateway().RunScreenerAsync(new[] { Msft }, condition, TimeFrame.D1));
    }

    [Fact]
    public async Task TheMetadataProviderOfTheScreenerRefusesEveryMemberThatWouldWriteOrFetch()
    {
        var source = new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(_db, UnavailablePythonService.Instance, MarketDataOptions));
        IMarketDataProvider provider = new ReadOnlyMetadataMarketDataProvider(source);

        await Assert.ThrowsAsync<NotSupportedException>(() => provider.SaveMetadataAsync(Msft, TickerMetadata.Unknown));
        await Assert.ThrowsAsync<NotSupportedException>(() => provider.AddTickerAsync("NEW"));
        await Assert.ThrowsAsync<NotSupportedException>(() => provider.RemoveTickerAsync(Msft));
        await Assert.ThrowsAsync<NotSupportedException>(() => provider.FetchMetadataFromPythonAsync(Msft));
        await Assert.ThrowsAsync<NotSupportedException>(() => provider.DeleteTickerDataFromDateAsync(Msft, DateTime.MinValue));
        Assert.Equal(TickerMetadata.Unknown, await provider.GetMetadataAsync("NOSUCH"));
    }

    private ScreenerIndicatorTemplate ThresholdTemplate(params (decimal Level, LogicalOperator Join)[] entries)
    {
        var template = new ScreenerIndicatorTemplate { Id = Guid.NewGuid(), Name = "t" };
        template.SetEntries(entries.Select(e => new ScreenerIndicatorEntry
        {
            LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.Price, OutputName = "Close", CustomDisplayName = "Close" },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = e.Level,
            LogicalOperator = e.Join,
        }));
        return template;
    }

    [Fact]
    public async Task RunScreenerTemplate_EqualsTheTemplateEvaluatorAndCombinesByThePrecedingEntry()
    {
        ParquetFixtureBuilder.SeedDailyOhlcv(_fixture.DailyDirectory, Toyota.Replace('.', '-'), days: 8); // closes 102; MSFT (20 bars) closes 105
        var gateway = CreateGateway();
        var symbols = new[] { "MSFT", "7203-T" };

        // MSFT and 7203-T pass "close > 101"; only MSFT passes "close > 104". And intersects, Or unites.
        var and = ThresholdTemplate((101m, LogicalOperator.And), (104m, LogicalOperator.And));
        var or = ThresholdTemplate((104m, LogicalOperator.Or), (101m, LogicalOperator.And));
        var none = ThresholdTemplate((1000m, LogicalOperator.Or), (1001m, LogicalOperator.And));

        Assert.Equal(new[] { "MSFT" }, (await gateway.RunScreenerTemplateAsync(symbols, and, TimeFrame.D1)).OrderBy(s => s).ToArray());
        Assert.Equal(new[] { "7203-T", "MSFT" }, (await gateway.RunScreenerTemplateAsync(symbols, or, TimeFrame.D1)).OrderBy(s => s, StringComparer.Ordinal).ToArray());
        Assert.Empty(await gateway.RunScreenerTemplateAsync(symbols, none, TimeFrame.D1));
    }

    [Fact]
    public async Task RunScreenerTemplate_RejectsMalformedSymbolsAnUnsupportedFrameAndAnOffsetAboveTheSetting()
    {
        var gateway = CreateGateway();
        var template = ThresholdTemplate((1m, LogicalOperator.And));

        await Assert.ThrowsAsync<ArgumentException>(() => gateway.RunScreenerTemplateAsync(new[] { "../x" }, template, TimeFrame.D1));
        await Assert.ThrowsAsync<NotSupportedException>(() => gateway.RunScreenerTemplateAsync(new[] { Msft }, template, TimeFrame.H1));
        template.Entries[0].LeftHand.Offset = 1_000_000;
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => gateway.RunScreenerTemplateAsync(new[] { Msft }, template, TimeFrame.D1));
    }

    [Fact]
    public async Task ListAndGetScreenerTemplates_ReadFromTheTemplateFolderWithoutWritingIt()
    {
        var template = ThresholdTemplate((1m, LogicalOperator.And));
        template.Name = "stored";
        Directory.CreateDirectory(TemplateDirectory);
        File.WriteAllText(Path.Combine(TemplateDirectory, $"{template.Id}.json"), System.Text.Json.JsonSerializer.Serialize(template, FileReadOnlyTemplateSource.CreateJsonOptions()));
        var before = _fixture.Snapshot();
        var gateway = CreateGateway();

        var listing = await gateway.ListScreenerTemplatesAsync();
        var loaded = await gateway.GetScreenerTemplateAsync(template.Id);

        Assert.Equal("stored", Assert.Single(listing.Templates).Name);
        Assert.Equal(template.Id, loaded!.Id);
        Assert.Equal(before, _fixture.Snapshot());
    }

    private static BacktestConditionSide ClosePrice(int offset = 0) => new()
    {
        IndicatorType = IndicatorType.Price,
        PriceSource = PriceType.Close,
        OutputName = IndicatorResult.MainSeriesName,
        Offset = offset,
    };

    private static BacktestConditionGroup CloseVersusPreviousClose(ComparisonOperator comparison) => new(
        LogicalOperator.And,
        ImmutableArray.Create<IBacktestConditionNode>(new BacktestConditionLeaf(new BacktestConditionEntry
        {
            Left = ClosePrice(),
            Operator = comparison,
            TargetMode = RightHandTargetMode.Indicator,
            Right = ClosePrice(1),
        })));

    /// <summary>Buy when the close rose against the previous close, sell when it fell: the fixture's alternating closes trade on every other day.</summary>
    private static BacktestRunSnapshot BacktestSnapshot(string symbol = Msft, TimeFrame frame = TimeFrame.D1, ExecutionModel model = ExecutionModel.Legacy) => new(
        symbol,
        frame,
        new DateTime(2024, 1, 5, 0, 0, 0, DateTimeKind.Utc),
        new DateTime(2024, 1, 20, 0, 0, 0, DateTimeKind.Utc),
        new BacktestConfiguration { ExecutionModel = model, InitialCapital = 100_000m, SizingModel = PositionSizingModel.FixedQuantity, SizingParameter = 10m },
        ImmutableArray<BacktestConditionEntry>.Empty,
        null,
        ImmutableArray<StrategyIndicatorRequest>.Empty,
        BacktestReportDefaults.BuiltIn,
        BacktestDefaults.BootstrapSeed,
        BacktestDefaults.BootstrapIterations,
        new BacktestConditionTree(
            CloseVersusPreviousClose(ComparisonOperator.GreaterThan),
            BacktestConditionGroup.EmptyAnd,
            CloseVersusPreviousClose(ComparisonOperator.LessThan),
            BacktestConditionGroup.EmptyAnd,
            BacktestConditionGroup.EmptyAnd,
            BacktestConditionGroup.EmptyAnd));

    [Fact]
    public async Task RunBacktest_ReturnsWhatThePreparationAndEvaluationServicesReturnWhenCalledDirectly()
    {
        BacktestEvaluationArtifact viaGateway = await CreateGateway().RunBacktestAsync(BacktestSnapshot());

        PreparedBacktestRun prepared = await new BacktestRunPreparationService(new ParquetDataService(_db, MarketDataOptions))
            .PrepareAsync(BacktestSnapshot(), CancellationToken.None);
        BacktestEvaluationArtifact direct = CreateEvaluationService().Evaluate(
            prepared.Input, prepared.Configuration, prepared.StrategySpecification, prepared.ReportOptions);

        Assert.NotEmpty(viaGateway.Result.Trades);
        Assert.Equal(RunStatus.Completed, viaGateway.RunStatus);
        Assert.True(viaGateway.RunFingerprint.IsAvailable);
        Assert.Equal(direct.RunFingerprint.Sha256, viaGateway.RunFingerprint.Sha256);
        Assert.Equal(direct.Result.ReproducibilityHash, viaGateway.Result.ReproducibilityHash);
        Assert.Equal(direct.Result.Trades.Length, viaGateway.Result.Trades.Length);
        Assert.Equal(direct.Report!.TotalPnL, viaGateway.Report!.TotalPnL);
        Assert.Equal(direct.Report.TotalTrades, viaGateway.Report.TotalTrades);
    }

    [Fact]
    public async Task RunBacktest_CanonicalisesTheSymbolAndChangesNothingInTheDataTree()
    {
        var before = _fixture.Snapshot();

        BacktestEvaluationArtifact artifact = await CreateGateway().RunBacktestAsync(BacktestSnapshot(symbol: " msft "));

        Assert.Equal("MSFT", artifact.Metadata.Symbol);
        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task RunBacktest_StopsWhenCancelled()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateGateway().RunBacktestAsync(BacktestSnapshot(), cancelled.Token));
    }

    [Fact]
    public async Task RunBacktest_RefusesWhatTheReadOnlyHostDoesNotSupport()
    {
        ReadOnlyStockAnalyzerGateway gateway = CreateGateway();

        // W1 and MN1 are supported (ReadOnlyGatewayContract.SupportedBacktestTimeFrames); an intraday frame is not.
        await Assert.ThrowsAsync<NotSupportedException>(() => gateway.RunBacktestAsync(BacktestSnapshot(frame: TimeFrame.H1)));
        await Assert.ThrowsAsync<NotSupportedException>(() => gateway.RunBacktestAsync(BacktestSnapshot(model: ExecutionModel.StrictEvidence)));
        await Assert.ThrowsAsync<NotSupportedException>(() => gateway.RunBacktestAsync(BacktestSnapshot(model: ExecutionModel.YFinanceApproximate)));
        await Assert.ThrowsAsync<ArgumentException>(() => gateway.RunBacktestAsync(BacktestSnapshot(symbol: "../evil")));
    }

    [Fact]
    public async Task CalculateReverseWatch_EqualsTheAnalysisServiceAndReturnsNullWhenTheCurveCannotBeCalculated()
    {
        ReadOnlyStockAnalyzerGateway gateway = CreateGateway();
        IReadOnlyList<CandleData> bars = await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 20);
        List<CoreCandleData> candles = bars.Select(ToCore).ToList();

        ReverseWatchCurveData? viaGateway = gateway.CalculateReverseWatch(candles, 5, " msft ", isMaBased: false, isLogScaleVolume: true, dataCount: 8);
        ReverseWatchCurveData direct = new ReverseWatchAnalysisService().Calculate(bars, 5, "MSFT", isMaBased: false, isLogScaleVolume: true, dataCount: 8);

        Assert.NotNull(viaGateway);
        Assert.Equal("MSFT", viaGateway!.StockCode);
        Assert.Equal(direct.Points.Select(p => (p.Date, p.Phase, p.PriceAverage, p.VolumeAverage)), viaGateway.Points.Select(p => (p.Date, p.Phase, p.PriceAverage, p.VolumeAverage)));
        Assert.Null(gateway.CalculateReverseWatch(candles, 500, Msft));
        Assert.Throws<ArgumentException>(() => gateway.CalculateReverseWatch(candles, 5, "../evil"));
    }

    [Fact]
    public async Task CalculateChartSeries_MatchesDirectCalculation()
    {
        var gateway = CreateGateway();
        var candles = (await gateway.GetCandlesAsync(Msft, TimeFrame.D1, 20)).Select(ToCore).ToList();
        var req = new ChartSeriesRequest(ChartType.HeikinAshi);

        var result = gateway.CalculateChartSeries(candles, req);

        Assert.Equal(ChartType.HeikinAshi, result.ChartType);
        Assert.Equal(candles.Count, result.ElementCount);
    }

    [Fact]
    public void TheInterfaceExposesOnlyReadingMembers()
    {
        string[] names = typeof(IReadOnlyStockAnalyzerGateway).GetMethods().Select(m => m.Name).ToArray();

        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.Matches(new Regex("^(Get|List|Calculate|Run|Evaluate)"), name));
    }

    [Fact]
    public void TheGatewayConstructorTakesOnlyTheNarrowReadingServices()
    {
        Type[] parameters = typeof(ReadOnlyStockAnalyzerGateway).GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToArray();

        Assert.Equal(
            new[]
            {
                typeof(IReadOnlyMarketDataSource),
                typeof(IDataService),
                typeof(StockAnalyzer.Core.Services.Analysis.IAnalysisPipelineService),
                typeof(IScreenerService),
                typeof(IReadOnlyTemplateSource),
                typeof(StockAnalyzer.Core.Services.Screener.IScreenerTemplateEvaluator),
                typeof(IBacktestRunPreparationService),
                typeof(IBacktestEvaluationService),
                typeof(IChartSeriesCalculationService),
                typeof(StockAnalyzer.Core.Services.Analysis.IRsRatingClosesProvider),
                typeof(StockAnalyzer.Core.Services.Analysis.IMarketBreadthSeriesProvider),
                typeof(StockAnalyzer.Core.Services.IPerformanceProfileService),
                typeof(IReadOnlyFundamentalsSource),
                typeof(ISplitDividendSource),
                typeof(TimeProvider),
                // A configuration value the gateway only reads: the gap limit of the comparison bars it loads.
                typeof(Microsoft.Extensions.Options.IOptions<StockAnalyzer.Core.Models.Settings.CrossTickerAlignmentSettings>),
                typeof(StockAnalyzer.Core.Services.PairTrading.IPairTradingService),
                typeof(StockAnalyzer.Core.Services.Search.IMetadataSearchSnapshotProvider),
                typeof(IOhlcQuarantineStore),
            },
            parameters);
    }

    [Fact]
    public void TheReadingDataSourceHasNoMemberThatWritesOrFetches()
    {
        string[] names = typeof(IReadOnlyMarketDataSource).GetMethods().Select(m => m.Name).ToArray();

        Assert.Equal(new[] { "GetAvailableTickersAsync", "GetVerifiedRegisteredTickersAsync", "TryGetStoredMetadataAsync", "GetTimeSeriesLastUpdatedAsync" }, names);
    }

    [Fact]
    public async Task GetMetadataSearchSnapshotAsync_DefaultsToEmptyWhenProviderOmitted()
    {
        var gateway = CreateGateway();

        MetadataSearchSnapshot snapshot = await gateway.GetMetadataSearchSnapshotAsync();

        Assert.Same(MetadataSearchSnapshot.Empty, snapshot);
    }

    [Fact]
    public async Task GetMetadataSearchSnapshotAsync_DelegatesToInjectedProvider()
    {
        var expected = new MetadataSearchSnapshot(
            recordsBySymbol: new Dictionary<string, TickerSearchRecord>(StringComparer.OrdinalIgnoreCase)
            {
                ["MSFT"] = new TickerSearchRecord(
                    CanonicalSymbol: "MSFT",
                    ShortName: "Microsoft",
                    LongName: "Microsoft Corporation",
                    Region: "US",
                    Sector: "Technology",
                    Industry: "Software",
                    Currency: "USD",
                    Tag: "AI",
                    MetadataLastUpdatedUtc: new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
                    HasBusinessSummary: true,
                    LongBusinessSummary: "Cloud and AI software.")
            },
            registeredTags: ImmutableArray.Create("AI"),
            tagToSymbols: new Dictionary<string, ImmutableHashSet<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["AI"] = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "MSFT")
            },
            symbolToTags: new Dictionary<string, ImmutableArray<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["MSFT"] = ImmutableArray.Create("AI")
            },
            unreadableSymbols: ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase),
            diagnostics: new MetadataSnapshotDiagnostics(
                DirectoryFingerprintSha256: "abc123",
                IndexedFileCount: 1,
                UnreadableMetadataCount: 0,
                MaxMetadataLastUpdatedUtc: new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
                BuiltAtUtc: new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
                IndexStatus: MetadataSnapshotIndexStatus.MemoryHit,
                LongTextMode: MetadataLongTextMode.Full,
                BuildElapsedMilliseconds: 1));

        var source = new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(_db, UnavailablePythonService.Instance, MarketDataOptions));
        var parquet = new ParquetDataService(_db, MarketDataOptions);
        var screener = new ScreenerService(parquet, new PythonIpcTestSettingsBase(), new IMarketDataProvider[] { new ReadOnlyMetadataMarketDataProvider(source) });
        var gateway = new ReadOnlyStockAnalyzerGateway(
            source,
            parquet,
            new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default),
            screener,
            new FileReadOnlyTemplateSource(TemplateDirectory),
            new ScreenerTemplateEvaluator(screener),
            new BacktestRunPreparationService(parquet),
            CreateEvaluationService(),
            metadataSearchSnapshotProvider: new StubMetadataSearchSnapshotProvider(expected));

        MetadataSearchSnapshot actual = await gateway.GetMetadataSearchSnapshotAsync();

        Assert.Same(expected, actual);
    }

    [Fact]
    public void AddStockAnalyzerReadOnlyCore_RegistersMetadataSearchSnapshotProviderOnlyAndNeverInvalidator()
    {
        IConfiguration config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddStockAnalyzerReadOnlyCore(config);

        ServiceDescriptor snapshotDescriptor = Assert.Single(services, d => d.ServiceType == typeof(IMetadataSearchSnapshotProvider));
        Assert.Equal(ServiceLifetime.Singleton, snapshotDescriptor.Lifetime);
        var snapshotFactory = snapshotDescriptor.ImplementationFactory;
        Assert.NotNull(snapshotFactory);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IMetadataSearchSnapshotInvalidator));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(DuckDbMetadataSearchSnapshotProvider));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ParquetDiskIndexMetadataSnapshotProvider));

        ServiceDescriptor dataTreeDescriptor = Assert.Single(services, d => d.ServiceType == typeof(ReadOnlyDataTree));
        var dataTreeFactory = dataTreeDescriptor.ImplementationFactory;
        Assert.NotNull(dataTreeFactory);

        ServiceDescriptor budgetDescriptor = Assert.Single(services, d => d.ServiceType == typeof(SearchMemoryBudgetCoordinator));
        Assert.Equal(ServiceLifetime.Singleton, budgetDescriptor.Lifetime);
        var budgetFactory = budgetDescriptor.ImplementationFactory;
        Assert.NotNull(budgetFactory);

        // Complete data tree resolves read-only ParquetDiskIndexMetadataSnapshotProvider.
        using (var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2))
        {
            var completeSp = new StubServiceProvider();
            completeSp.Register<IOptions<MarketDataSettings>>(MarketDataOptions);
            var completeTree = Assert.IsType<ReadOnlyDataTree>(dataTreeFactory(completeSp));
            Assert.True(completeTree.AreDataDirectoriesComplete);
            completeSp.Register(completeTree);
            completeSp.Register<IReadOnlyParquetConnectionPool>(pool);

            completeSp.Register(Assert.IsType<SearchMemoryBudgetCoordinator>(budgetFactory(completeSp)));
            object resolvedComplete = snapshotFactory(completeSp);
            try
            {
                var layer2 = Assert.IsType<ParquetDiskIndexMetadataSnapshotProvider>(resolvedComplete);
                Assert.False(layer2.CanWrite);
            }
            finally
            {
                (resolvedComplete as IDisposable)?.Dispose();
            }
        }

        // Incomplete data tree resolves EmptyMetadataSearchSnapshotProvider.
        string missingRoot = Path.Combine(Path.GetTempPath(), "sa_missing_tree_" + Guid.NewGuid().ToString("N"));
        var incompleteSettings = new MarketDataSettings
        {
            DailyDataPath = Path.Combine(missingRoot, "Daily"),
            WeeklyDataPath = Path.Combine(missingRoot, "Weekly"),
            MonthlyDataPath = Path.Combine(missingRoot, "Monthly"),
            MetadataPath = Path.Combine(missingRoot, "Metadata"),
            TickerListPath = Path.Combine(missingRoot, "tickers.json"),
        };
        var incompleteSp = new StubServiceProvider();
        incompleteSp.Register<IOptions<MarketDataSettings>>(Options.Create(incompleteSettings));
        var incompleteTree = Assert.IsType<ReadOnlyDataTree>(dataTreeFactory(incompleteSp));
        Assert.False(incompleteTree.AreDataDirectoriesComplete);
        incompleteSp.Register(incompleteTree);

        object resolvedIncomplete = snapshotFactory(incompleteSp);
        Assert.IsType<EmptyMetadataSearchSnapshotProvider>(resolvedIncomplete);
    }

    private sealed class StubMetadataSearchSnapshotProvider : IMetadataSearchSnapshotProvider
    {
        private readonly MetadataSearchSnapshot _snapshot;

        public StubMetadataSearchSnapshotProvider(MetadataSearchSnapshot snapshot) => _snapshot = snapshot;

        public Task<MetadataSearchSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_snapshot);

        public Task StreamLongTextChunksAsync(
            IReadOnlyCollection<string> canonicalSymbols,
            Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class StubServiceProvider : IServiceProvider
    {
        private readonly Dictionary<Type, object> _services = new();

        public void Register<T>(T instance) where T : notnull
            => _services[typeof(T)] = instance;

        public object GetService(Type serviceType)
            => _services.TryGetValue(serviceType, out object instance) ? instance : null;
    }
}
