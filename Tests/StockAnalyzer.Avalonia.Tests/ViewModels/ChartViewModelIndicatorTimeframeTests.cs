using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using System.Linq;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>Indicator Timeframe, Sprint 3 / T4: the chart-type rule of <see cref="ChartViewModel.ApplyChartTypeTimeframePolicy"/> (pure function over settings).</summary>
public sealed class ChartViewModelIndicatorTimeframeTests
{
    [Theory]
    [InlineData(TimeframeType.Daily)]
    [InlineData(TimeframeType.Weekly)]
    [InlineData(TimeframeType.Monthly)]
    public async Task ResidualChannelUsesRealChartHistoryAndRejectsReplacementWithoutProof(TimeframeType timeframe)
    {
        var data = new ResidualHistory(timeframe);
        var manager = new TimeFrameManager(data);
        using var chart = new ChartViewModel(data, new DialogService(), null!, new MockStockAnalyzerSettings(), manager,
            null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(),
            new SynchronousDispatcherService(), null, new AnalysisPipelineService(), messenger: new StrongReferenceMessenger());
        var settings=new ScreenerCatalogProvider().GetDefaultSettings(IndicatorType.ResidualChannel, IndicatorFactory.Default)!;
        settings.IsEnabled=true;
        chart.MaxCandleCount=20;
        chart.SelectedTimeFrame=timeframe;
        chart.Symbol="P14TEST";
        chart.Indicators.Add(settings);
        await chart.LoadDataAsync();
        var result=await WaitForP14(chart, settings.Id, true);
        Assert.All(new[]{"Fit","Upper","Lower"}, name => Assert.Null(result.GetSeries(name)![^1]));

        // Valid chart load/recalculation positive control: a new full-origin flat series.
        data.ReplaceWithFlat();
        manager.InvalidateCache("P14TEST");
        chart.MaxCandleCount=21;
        await chart.LoadDataAsync();
        result=await WaitForP14(chart, settings.Id, true, 1m);
        Assert.All(new[]{"Fit","Upper","Lower"}, name => Assert.Equal(1m,result.GetSeries(name)![^1]));

        // Replace the snapshot by the same number of different prices, with no load provenance.
        chart.Candles = chart.Candles.Select(b => new CoreCandleData(b.Timestamp, 2m, 2m, 2m, 2m, b.Volume)).ToArray();
        result=await WaitForP14(chart, settings.Id, false);
        Assert.Contains("full history", result.ErrorMessage);
    }

    [Theory]
    [InlineData(TimeframeType.Daily)]
    [InlineData(TimeframeType.Weekly)]
    [InlineData(TimeframeType.Monthly)]
    public async Task G05FollowupChartRefusesUnprovenReplacement(TimeframeType timeframe)
    {
        var data=new ResidualHistory(timeframe);
        var manager=new TimeFrameManager(data);
        using var chart=new ChartViewModel(data,new DialogService(),null!,new MockStockAnalyzerSettings(),manager,
            null!,new StockAnalyzer.Core.Theme.ThemeManager(),new MockChartSettingsManager(),new SynchronousDispatcherService(),
            null,new AnalysisPipelineService(),messenger:new StrongReferenceMessenger());
        var settings=new ScreenerCatalogProvider().GetDefaultSettings(IndicatorType.ThrustContinuity,IndicatorFactory.Default)!;
        settings.IsEnabled=true;
        chart.MaxCandleCount=20;
        chart.SelectedTimeFrame=timeframe;
        chart.Symbol="P14TEST";
        chart.Indicators.Add(settings);
        await chart.LoadDataAsync();
        var result=await WaitForP14(chart,settings.Id,true,0m);
        Assert.Equal(0m,result.GetSeries("UpRun")[^1]);
        chart.Candles=chart.Candles.Select(b=>new CoreCandleData(b.Timestamp,2m,2m,2m,2m,b.Volume)).ToArray();
        result=await WaitForP14(chart,settings.Id,false);
        Assert.Contains("full history",result.ErrorMessage);
        Assert.DoesNotContain("Residual Channel",result.ErrorMessage);
    }

    [Theory]
    [InlineData(ChartType.Renko)]
    [InlineData(ChartType.Kagi)]
    [InlineData(ChartType.PointAndFigure)]
    [InlineData(ChartType.ThreeLineBreak)]
    public async Task G05FollowupChartRefusesGeneratedBars(ChartType generated)
    {
        var data=new ResidualHistory(TimeframeType.Daily);
        var strategies=new StockAnalyzer.Core.Strategies.ChartStrategyFactory(new StockAnalyzer.Core.Strategies.IChartStrategy[]
        {
            new StockAnalyzer.Core.Strategies.RenkoChartStrategy(),new StockAnalyzer.Core.Strategies.KagiChartStrategy(),
            new StockAnalyzer.Core.Strategies.PointAndFigureChartStrategy()
        });
        using var chart=new ChartViewModel(data,new DialogService(),strategies,new MockStockAnalyzerSettings(),new TimeFrameManager(data),
            null!,new StockAnalyzer.Core.Theme.ThemeManager(),new MockChartSettingsManager(),new SynchronousDispatcherService(),
            null,new AnalysisPipelineService(),messenger:new StrongReferenceMessenger());
        var settings=IndicatorFactory.CreateStatic(IndicatorType.ThrustContinuity)!.GetDefaultSettings();
        settings.IsEnabled=true;chart.Symbol="P14TEST";chart.Indicators.Add(settings);
        data.UseAlternatingPrices();
        await chart.LoadDataAsync();
        await WaitForP14(chart,settings.Id,true,0m);
        chart.ChartType=generated;
        await chart.LoadDataAsync();
        var rejected=await WaitForP14(chart,settings.Id,false);
        Assert.Empty(rejected.MainValues);
    }

    private static async Task<IIndicatorResult> WaitForP14(ChartViewModel chart, string id, bool success, decimal? last = null)
    {
        DateTime until=DateTime.UtcNow.AddSeconds(20);
        while(DateTime.UtcNow < until)
        {
            if(chart.IndicatorResults is { } results && results.TryGetValue(id,out var result)
                && result.IsSuccessful==success && (!success || result.Count == chart.Candles.Count && result.MainValues[^1] == last))
                return result;
            await Task.Delay(40);
        }
        throw new InvalidOperationException("Residual Channel result did not reach the expected state.");
    }

    private sealed class ResidualHistory : IDataService
    {
        private readonly List<CandleData> _daily = new();
        public ResidualHistory(TimeframeType frame)
        {
            DateTime start=new(2024,1,1);
            DateTime stop=frame switch {TimeframeType.Weekly=>start.AddDays(20*7+2),TimeframeType.Monthly=>start.AddMonths(20).AddDays(4),_=>start.AddDays(20)};
            DateTime firstEnd=frame switch {TimeframeType.Weekly=>start.AddDays(7),TimeframeType.Monthly=>start.AddMonths(1),_=>start.AddDays(1)};
            for(DateTime d=start;d<=stop;d=d.AddDays(1))
            {
                decimal p=d<firstEnd?1000000000000000m:1m;
                _daily.Add(new CandleData(d,p,p,p,p,1000));
            }
        }
        public void UseAlternatingPrices()
        {
            for(int i=0;i<_daily.Count;i++)
            {
                decimal c=i%2==0 ? 100m : 120m;
                _daily[i]=new CandleData(_daily[i].Timestamp,c,c,c,c,1000);
            }
        }
        public void ReplaceWithFlat()
        {
            for(int i=0;i<_daily.Count;i++) _daily[i]=new CandleData(_daily[i].Timestamp,1m,1m,1m,1m,1000);
        }
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame frame, int count = 100)
        {
            IReadOnlyList<CandleData> bars=TimeFrameAggregator.IsPeriodFrame(frame)
                ? TimeFrameAggregator.AggregateToPeriodStart(_daily,frame).ToList() : _daily.ToList();
            return Task.FromResult<IReadOnlyList<CandleData>>(count > 0 ? bars.TakeLast(count).ToList() : bars);
        }
    }

    private static CoreIndicatorSettings Sma(string id, IndicatorTimeframe timeframe, bool enabled = true)
    {
        var setting = new CoreIndicatorSettings { Id = id, TypeEnum = IndicatorType.SMA, ParameterObject = new CoreSmaParameter { Period = 20 }, IsEnabled = enabled };
        setting.Timeframe = timeframe;
        return setting;
    }

    [Theory]
    [InlineData(ChartType.Candlestick)]
    [InlineData(ChartType.HeikinAshi)]
    [InlineData(ChartType.OHLCBar)]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Area)]
    [InlineData(ChartType.Dot)]
    [InlineData(ChartType.Invisible)]
    public void ApplicableChartType_ReturnsTheInputUnchanged(ChartType chartType)
    {
        var settings = new List<CoreIndicatorSettings> { Sma("a", IndicatorTimeframe.Weekly) };

        var result = ChartViewModel.ApplyChartTypeTimeframePolicy(settings, chartType, out var ignored);

        Assert.Same(settings, result);
        Assert.Null(ignored);
    }

    [Theory]
    [InlineData(ChartType.ThreeLineBreak)]
    [InlineData(ChartType.Renko)]
    [InlineData(ChartType.Kagi)]
    [InlineData(ChartType.PointAndFigure)]
    [InlineData(ChartType.ReverseWatch)]
    [InlineData(ChartType.RelativePerformance)]
    public void NonApplicableChartType_PassesSameAsChartClones_AndFlagsTheOriginals(ChartType chartType)
    {
        var weekly = Sma("w", IndicatorTimeframe.Weekly);
        var monthly = Sma("m", IndicatorTimeframe.Monthly);
        var same = Sma("s", IndicatorTimeframe.SameAsChart);
        var settings = new List<CoreIndicatorSettings> { same, weekly, monthly };

        var result = ChartViewModel.ApplyChartTypeTimeframePolicy(settings, chartType, out var ignored);

        Assert.Equal(3, result.Count);
        Assert.Same(same, result[0]);
        Assert.NotSame(weekly, result[1]);
        Assert.NotSame(monthly, result[2]);
        Assert.Equal(new[] { "s", "w", "m" }, result.Select(r => r.Id).ToArray());
        Assert.All(result, r => Assert.Equal(IndicatorTimeframe.SameAsChart, r.Timeframe));
        Assert.Equal(IndicatorTimeframe.Weekly, weekly.Timeframe); // originals are never changed
        Assert.Equal(IndicatorTimeframe.Monthly, monthly.Timeframe);
        Assert.NotNull(ignored);
        Assert.Equal(new[] { weekly, monthly }, ignored!.ToArray());
    }

    [Fact]
    public void NonApplicableChartType_LeavesDisabledUnsupportedAndSameSettingsAlone()
    {
        var disabled = Sma("d", IndicatorTimeframe.Weekly, enabled: false);
        var pivot = new CoreIndicatorSettings { Id = "p", TypeEnum = IndicatorType.ClassicPivotPoints, ParameterObject = new CoreClassicPivotPointsParameter(), IsEnabled = true };
        pivot.Timeframe = IndicatorTimeframe.Monthly; // an invalid combination the normalisation would reset; the rule must not touch it
        var settings = new List<CoreIndicatorSettings> { disabled, pivot, Sma("s", IndicatorTimeframe.SameAsChart) };

        var result = ChartViewModel.ApplyChartTypeTimeframePolicy(settings, ChartType.Renko, out var ignored);

        Assert.Same(settings, result);
        Assert.Null(ignored);
    }

    [Fact]
    public void CrossTickerCorrelation_PreservesTimeframeOnApplicableChart_AndIsIgnoredOnNonApplicableChart()
    {
        var correlation = new CoreIndicatorSettings
        {
            Id = "corr",
            TypeEnum = IndicatorType.Correlation,
            ParameterObject = new CoreCorrelationParameter { Period = 10, ComparisonSymbol = "SPY" },
            IsEnabled = true
        };
        correlation.Timeframe = IndicatorTimeframe.Weekly;
        var settings = new List<CoreIndicatorSettings> { correlation };

        var applicableResult = ChartViewModel.ApplyChartTypeTimeframePolicy(settings, ChartType.Candlestick, out var applicableIgnored);
        Assert.Same(settings, applicableResult);
        Assert.Null(applicableIgnored);
        Assert.Equal(IndicatorTimeframe.Weekly, correlation.Timeframe);

        var nonApplicableResult = ChartViewModel.ApplyChartTypeTimeframePolicy(settings, ChartType.Renko, out var nonApplicableIgnored);
        Assert.Single(nonApplicableResult);
        Assert.NotSame(correlation, nonApplicableResult[0]);
        Assert.Equal(IndicatorTimeframe.SameAsChart, nonApplicableResult[0].Timeframe);
        Assert.Equal(IndicatorTimeframe.Weekly, correlation.Timeframe);
        Assert.NotNull(nonApplicableIgnored);
        Assert.Equal(new[] { correlation }, nonApplicableIgnored!.ToArray());
    }

    [Fact]
    public void SliceRawCandlesUpToDate_HandlesEmptyAscendingCutoffAndUnsortedFallback()
    {
        Assert.Empty(ChartViewModel.SliceRawCandlesUpToDate(null, new System.DateTime(2024, 1, 10)));
        Assert.Empty(ChartViewModel.SliceRawCandlesUpToDate(new List<CandleData>(), new System.DateTime(2024, 1, 10)));

        var start = new System.DateTime(2024, 1, 1);
        var ascending = Enumerable.Range(0, 5)
            .Select(i => new CandleData(start.AddDays(i), 100m + i, 101m + i, 99m + i, 100.5m + i, 1000))
            .ToList();

        Assert.Empty(ChartViewModel.SliceRawCandlesUpToDate(ascending, new System.DateTime(2023, 12, 31)));
        var mid = ChartViewModel.SliceRawCandlesUpToDate(ascending, new System.DateTime(2024, 1, 3));
        Assert.Equal(3, mid.Length);
        Assert.Equal(new System.DateTime(2024, 1, 3), mid[^1].Timestamp);

        var all = ChartViewModel.SliceRawCandlesUpToDate(ascending, new System.DateTime(2024, 2, 1));
        Assert.Equal(5, all.Length);

        var unsorted = new List<CandleData> { ascending[4], ascending[1], ascending[0], ascending[3] };
        var slicedUnsorted = ChartViewModel.SliceRawCandlesUpToDate(unsorted, new System.DateTime(2024, 1, 3));
        Assert.Equal(2, slicedUnsorted.Length);
        Assert.Equal(new[] { ascending[1].Timestamp, ascending[0].Timestamp }, slicedUnsorted.Select(c => c.Timestamp).ToArray());
    }
}
