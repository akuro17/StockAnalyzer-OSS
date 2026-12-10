using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// The bars the chart gives a two-symbol indicator: the comparison symbol's own bars over its whole history. PRIM trades on weekdays and EVERY on every
/// calendar day, so a comparison load with the chart's bar count would not reach back to the chart's first bar.
/// </summary>
public sealed class ChartViewModelCrossTickerDataTests
{
    private const int ChartBars = 100;
    private const int StoredWeekdays = 300;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(TimeframeType.Daily)]
    [InlineData(TimeframeType.Weekly)]
    [InlineData(TimeframeType.Monthly)]
    public async Task ATwoSymbolIndicatorHasAValueOnEveryChartBarWhenTheComparisonSymbolTradesOnMoreDays(TimeframeType timeframe)
    {
        var data = new TwoCalendars();
        using var chart = new ChartViewModel(data, new DialogService(), null!, new MockStockAnalyzerSettings(), new TimeFrameManager(data),
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(),
            new SynchronousDispatcherService(), null, new AnalysisPipelineService(), messenger: new StrongReferenceMessenger());
        CoreIndicatorSettings spread = new ScreenerCatalogProvider().GetDefaultSettings(IndicatorType.PairSpread, IndicatorFactory.Default)!;
        spread.IsEnabled = true;
        ((ICrossTickerParameter)spread.ParameterObject!).ComparisonSymbol = "EVERY";

        chart.MaxCandleCount = ChartBars;
        chart.SelectedTimeFrame = timeframe;
        chart.Symbol = "PRIM";
        chart.Indicators.Add(spread);
        await chart.LoadDataAsync();

        IReadOnlyList<decimal?>? values = await ValuesAsync(chart, spread.Id);

        Assert.NotNull(values);
        Assert.NotEmpty(values!);
        Assert.All(values!, v => Assert.NotNull(v));
        Assert.Contains(0, data.ComparisonCounts); // the whole history
    }

    /// <summary>The indicator is calculated in the background: waits until its result covers the loaded bars.</summary>
    private static async Task<IReadOnlyList<decimal?>?> ValuesAsync(ChartViewModel chart, string id)
    {
        DateTime end = DateTime.UtcNow + Deadline;
        while (DateTime.UtcNow < end)
        {
            if (chart.IndicatorResults is { } results && results.TryGetValue(id, out IIndicatorResult? result)
                && result.IsSuccessful && result.MainValues.Count > 0 && result.MainValues[^1] is not null)
            {
                return result.MainValues;
            }

            await Task.Delay(50);
        }

        return null;
    }

    private sealed class TwoCalendars : IDataService
    {
        private static readonly DateTime Start = new(2023, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        private readonly List<CandleData> _weekdays = new();
        private readonly List<CandleData> _everyDay = new();
        private readonly object _gate = new();
        private readonly List<int> _comparisonCounts = new();

        public TwoCalendars()
        {
            for (int day = 0; _weekdays.Count < StoredWeekdays; day++)
            {
                DateTime date = Start.AddDays(day);
                decimal close = 100m + day % 11 + day * 0.1m;
                _everyDay.Add(new CandleData(date, close, close + 1m, close - 1m, close, 1000));
                if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                {
                    _weekdays.Add(new CandleData(date, close + 5m, close + 6m, close + 4m, close + 5m, 1000));
                }
            }
        }

        /// <summary>The bar counts the comparison symbol was asked for.</summary>
        public IReadOnlyList<int> ComparisonCounts
        {
            get
            {
                lock (_gate)
                {
                    return _comparisonCounts.ToList();
                }
            }
        }

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            bool comparison = symbol == "EVERY";
            if (comparison)
            {
                lock (_gate)
                {
                    _comparisonCounts.Add(count);
                }
            }

            List<CandleData> daily = comparison ? _everyDay : _weekdays;
            IReadOnlyList<CandleData> bars = TimeFrameAggregator.IsPeriodFrame(timeFrame)
                ? TimeFrameAggregator.AggregateToPeriodStart(daily, timeFrame).ToList()
                : daily;
            return Task.FromResult<IReadOnlyList<CandleData>>(count > 0 && bars.Count > count ? bars.TakeLast(count).ToList() : bars);
        }
    }
}
