#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Tests.TestHelpers;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.ReadOnly;

public sealed class ReadOnlyGatewayCandleRangeTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(10, "MSFT");
    private readonly DuckDBConnectionManager _db = new();

    public void Dispose()
    {
        _db.Dispose();
        _fixture.Dispose();
    }

    private ReadOnlyStockAnalyzerGateway CreateGateway(IDataService dataService)
    {
        IOptions<MarketDataSettings> options = Options.Create(_fixture.Settings);
        var source = new ParquetReadOnlyMarketDataSource(new ParquetMarketDataProvider(_db, UnavailablePythonService.Instance, options));
        var screener = new ScreenerService(
            dataService,
            new PythonIpcTestSettingsBase(),
            new IMarketDataProvider[] { new ReadOnlyMetadataMarketDataProvider(source) });
        string templateDir = Path.Combine(_fixture.Root, "Templates", "Screener");
        var evaluation = new BacktestEvaluationService(
            new BacktestEngine(IndicatorFactory.Default),
            new BacktestReportGenerator(),
            new NoSamplingEvidenceTrustPolicy());

        return new ReadOnlyStockAnalyzerGateway(
            source,
            dataService,
            new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default),
            screener,
            new FileReadOnlyTemplateSource(templateDir),
            new ScreenerTemplateEvaluator(screener),
            new BacktestRunPreparationService(dataService),
            evaluation);
    }

    private static List<CandleData> CreateWeekdayDailyBars(DateOnly start, DateOnly end)
    {
        var bars = new List<CandleData>();
        int idx = 0;
        for (DateOnly d = start; d <= end; d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            decimal open = 100m + idx;
            decimal close = open + 1m;
            bars.Add(new CandleData(d.ToDateTime(TimeOnly.MinValue), open, close + 2m, open - 2m, close, 1_000 + idx));
            idx++;
        }

        return bars;
    }

    [Fact]
    public async Task Dim_GetCandlesInRangeAsync_ProbesLookbackPlusOne_AndDetectsOlderBars()
    {
        List<CandleData> daily = CreateWeekdayDailyBars(new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 23));
        var stub = new MinimalRangeStubGateway(daily);
        IReadOnlyStockAnalyzerGateway gateway = stub;

        CandleRangeLoadResult withOlder = await gateway.GetCandlesInRangeAsync(
            "MSFT",
            TimeFrame.D1,
            new DateOnly(2026, 1, 12),
            new DateOnly(2026, 1, 23),
            lookbackBars: 5);

        Assert.Equal(6, stub.LastRequestedCount);
        Assert.Equal(5, withOlder.Bars.Count);
        Assert.True(withOlder.HasOlderBarsBeforeLookback);
        Assert.Equal(new DateTime(2026, 1, 23), withOlder.Bars[^1].Timestamp);

        CandleRangeLoadResult exactFit = await gateway.GetCandlesInRangeAsync(
            "MSFT",
            TimeFrame.D1,
            new DateOnly(2026, 1, 5),
            new DateOnly(2026, 1, 23),
            lookbackBars: daily.Count);

        Assert.Equal(daily.Count, exactFit.Bars.Count);
        Assert.False(exactFit.HasOlderBarsBeforeLookback);

        // lookbackBars == int.MaxValue must not overflow probeCount.
        CandleRangeLoadResult maxProbe = await gateway.GetCandlesInRangeAsync(
            "MSFT",
            TimeFrame.D1,
            new DateOnly(2026, 1, 5),
            new DateOnly(2026, 1, 23),
            lookbackBars: int.MaxValue);

        Assert.Equal(int.MaxValue, stub.LastRequestedCount);
        Assert.False(maxProbe.HasOlderBarsBeforeLookback);
    }

    [Fact]
    public async Task Dim_AndImplementation_RejectInvalidDateRangeOrNonPositiveLookback()
    {
        List<CandleData> daily = CreateWeekdayDailyBars(new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 16));
        IReadOnlyStockAnalyzerGateway dimGateway = new MinimalRangeStubGateway(daily);
        ReadOnlyStockAnalyzerGateway realGateway = CreateGateway(new InMemoryDailyDataService(daily));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            dimGateway.GetCandlesInRangeAsync("MSFT", TimeFrame.D1, new DateOnly(2026, 1, 20), new DateOnly(2026, 1, 10), 5));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            dimGateway.GetCandlesInRangeAsync("MSFT", TimeFrame.D1, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 10), 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            dimGateway.GetCandlesInRangeAsync("MSFT", TimeFrame.D1, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 10), -3));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            realGateway.GetCandlesInRangeAsync("MSFT", TimeFrame.D1, new DateOnly(2026, 1, 20), new DateOnly(2026, 1, 10), 5));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            realGateway.GetCandlesInRangeAsync("MSFT", TimeFrame.D1, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 10), 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            realGateway.GetCandlesInRangeAsync("MSFT", TimeFrame.D1, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 10), -1));
    }

    [Theory]
    [InlineData(TimeFrame.D1, 5, true)]
    [InlineData(TimeFrame.D1, 200, false)]
    [InlineData(TimeFrame.W1, 3, true)]
    [InlineData(TimeFrame.W1, 50, false)]
    [InlineData(TimeFrame.MN1, 2, true)]
    [InlineData(TimeFrame.MN1, 12, false)]
    public async Task ReadOnlyGateway_GetCandlesInRangeAsync_AggregatesToPeriodStart_AndSetsHasOlderFlag(
        TimeFrame timeFrame,
        int lookbackBars,
        bool expectedHasOlder)
    {
        // Spans 4 calendar months (Jan..Apr 2026), ~85 trading days, ~17 ISO weeks, 4 months.
        List<CandleData> daily = CreateWeekdayDailyBars(new DateOnly(2026, 1, 2), new DateOnly(2026, 4, 30));
        var endDate = new DateOnly(2026, 4, 15);
        ReadOnlyStockAnalyzerGateway gateway = CreateGateway(new InMemoryDailyDataService(daily));

        CandleRangeLoadResult result = await gateway.GetCandlesInRangeAsync(
            "MSFT",
            timeFrame,
            new DateOnly(2026, 2, 1),
            endDate,
            lookbackBars);

        Assert.Equal(expectedHasOlder, result.HasOlderBarsBeforeLookback);
        if (expectedHasOlder)
        {
            Assert.Equal(lookbackBars, result.Bars.Count);
        }

        Assert.NotEmpty(result.Bars);
        for (int i = 0; i < result.Bars.Count; i++)
        {
            DateTime ts = result.Bars[i].Timestamp;
            if (timeFrame == TimeFrame.W1)
            {
                Assert.Equal(DayOfWeek.Monday, ts.DayOfWeek);
            }
            else if (timeFrame == TimeFrame.MN1)
            {
                Assert.Equal(1, ts.Day);
            }

            Assert.True(DateOnly.FromDateTime(ts) <= endDate);
        }

        // Verify the cut at endDate did not leak any post-endDate daily bar into the final aggregated bar.
        IReadOnlyList<CandleData> expectedAll = TimeFrameAggregator.AggregateToPeriodStart(
            daily.FindAll(b => DateOnly.FromDateTime(b.Timestamp) <= endDate),
            timeFrame);
        Assert.Equal(expectedAll[^1].Close, result.Bars[^1].Close);
    }

    [Fact]
    public async Task ReadOnlyGateway_GetCandlesInRangeAsync_PropagatesOperationCanceledExceptionEarly()
    {
        List<CandleData> daily = CreateWeekdayDailyBars(new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 30));
        ReadOnlyStockAnalyzerGateway gateway = CreateGateway(new InMemoryDailyDataService(daily));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            gateway.GetCandlesInRangeAsync(
                "MSFT",
                TimeFrame.D1,
                new DateOnly(2026, 1, 2),
                new DateOnly(2026, 1, 30),
                lookbackBars: 10,
                cancellationToken: cts.Token));
    }

    private sealed class InMemoryDailyDataService : IDataService
    {
        private readonly IReadOnlyList<CandleData> _daily;

        public InMemoryDailyDataService(IReadOnlyList<CandleData> daily) => _daily = daily;

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            if (timeFrame != TimeFrame.D1)
            {
                return Task.FromResult<IReadOnlyList<CandleData>>(Array.Empty<CandleData>());
            }

            if (count > 0 && _daily.Count > count)
            {
                var slice = new CandleData[count];
                int start = _daily.Count - count;
                for (int i = 0; i < count; i++)
                {
                    slice[i] = _daily[start + i];
                }

                return Task.FromResult<IReadOnlyList<CandleData>>(slice);
            }

            return Task.FromResult(_daily);
        }
    }

    private sealed class MinimalRangeStubGateway : IReadOnlyStockAnalyzerGateway
    {
        private readonly IReadOnlyList<CandleData> _bars;

        public MinimalRangeStubGateway(IReadOnlyList<CandleData> bars) => _bars = bars;

        public int LastRequestedCount { get; private set; }

        public Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<IReadOnlyList<CandleData>> GetCandlesAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken = default)
            => Task.FromResult(_bars);

        public Task<IReadOnlyList<CandleData>> GetCandlesUpToAsync(string symbol, TimeFrame timeFrame, DateOnly endDate, int count, CancellationToken cancellationToken = default)
        {
            LastRequestedCount = count;
            var filtered = new List<CandleData>();
            for (int i = 0; i < _bars.Count; i++)
            {
                if (DateOnly.FromDateTime(_bars[i].Timestamp) <= endDate)
                {
                    filtered.Add(_bars[i]);
                }
            }

            if (filtered.Count > count)
            {
                filtered.RemoveRange(0, filtered.Count - count);
            }

            return Task.FromResult<IReadOnlyList<CandleData>>(filtered);
        }

        public Task<TickerMetadata?> GetStoredTickerMetadataAsync(string symbol, CancellationToken cancellationToken = default)
            => Task.FromResult<TickerMetadata?>(null);

        public Task<MetadataSearchSnapshot> GetMetadataSearchSnapshotAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(MetadataSearchSnapshot.Empty);

        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string symbol, CancellationToken cancellationToken = default)
            => Task.FromResult<DateTimeOffset?>(null);

        public Task<SymbolCoverage> GetCoverageAsync(string symbol, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(
            IReadOnlyList<CoreCandleData> candles,
            IEnumerable<CoreIndicatorSettings> settings,
            IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol = null)
            => throw new NotImplementedException();

        public ReverseWatchCurveData? CalculateReverseWatch(
            IReadOnlyList<CoreCandleData> candles,
            int period,
            string symbol,
            bool isMaBased = true,
            bool isLogScaleVolume = false,
            int dataCount = 0)
            => null;

        public Task<IReadOnlyList<string>> RunScreenerAsync(
            IReadOnlyList<string> symbols,
            IScreeningCondition condition,
            TimeFrame timeFrame,
            CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ScreenerTemplateListing> ListScreenerTemplatesAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ScreenerIndicatorTemplate?> GetScreenerTemplateAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<BacktestConditionTemplateListing> ListBacktestConditionTemplatesAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<BacktestConditionTemplate?> GetBacktestConditionTemplateAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyList<string>> RunScreenerTemplateAsync(
            IReadOnlyList<string> symbols,
            ScreenerIndicatorTemplate template,
            TimeFrame timeFrame,
            CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<BacktestEvaluationArtifact> RunBacktestAsync(BacktestRunSnapshot snapshot, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }
}
