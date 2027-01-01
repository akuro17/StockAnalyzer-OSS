using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Avalonia;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.UI;
using StockAnalyzer.Core.ReadOnly;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Export;
using StockAnalyzer.Avalonia.Common;
using ProofStatus = StockAnalyzer.Avalonia.Services.Export.SingleChartSceneBuilder.ProofStatus;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("LocalizationSharedState")]
public sealed class CanonicalDailyIndicatorViewModelTests
{
    private sealed class RawData : IDataService
    {
        public bool FailFullHistory {get;init;}
        private readonly CandleData[] _bars=Enumerable.Range(0,300).Select(i=>
        {
            decimal close=i==0?100m:(i%2==0?120m:105m);
            decimal open=i==0?100m:i==1?105m:((i-1)%2==0?120m:105m);
            return new CandleData(new DateTime(2023,1,1).AddDays(i),open,Math.Max(open,close),i==1?100m:Math.Min(open,close),close,1);
        }).ToArray();

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol,TimeFrame timeFrame,int count=100)
        {
            if(FailFullHistory && count==0) throw new InvalidOperationException("Full canonical history unavailable in fixture.");
            IReadOnlyList<CandleData> data=timeFrame==TimeFrame.D1
                ? _bars : _bars.Where((_,i)=>i%7==0).ToArray();
            return Task.FromResult<IReadOnlyList<CandleData>>(count==0?data:data.TakeLast(count).ToArray());
        }
    }

    [Fact]
    public async Task InitialDailyChartAndNonDailySwitchDoNotReusePreviousDailyResult()
    {
        var data=new RawData();
        var tfm=new TimeFrameManager(data);
        using var chart=new ChartViewModel(data,new DialogService(),null!,
            new MockStockAnalyzerSettings(),tfm,null!,
            new StockAnalyzer.Core.Theme.ThemeManager(),new MockChartSettingsManager(),
            new SynchronousDispatcherService(),null,new AnalysisPipelineService(pythonService:null,indicatorFactory:new IndicatorFactory()),
            messenger:new StrongReferenceMessenger());
        var setting=IndicatorFactory.CreateStatic(IndicatorType.GapRecovery)!.GetDefaultSettings();
        setting.IsEnabled=true;
        chart.Indicators.Add(setting);
        await chart.LoadDataAsync();
        for(int i=0;i<150 && (chart.IndicatorResults?.ContainsKey(setting.Id)!=true);i++) await Task.Delay(40);
        Assert.NotNull(chart.IndicatorResults);
        Assert.True(chart.IndicatorResults!.TryGetValue(setting.Id,out var daily));
        Assert.True(daily!.IsSuccessful,daily.ErrorMessage);
        Assert.Equal(chart.Candles.Count,daily.Count);
        Assert.Equal(1m,daily.GetSeries("Probability")[^1]);
        chart.SelectedTimeFrame=TimeframeType.Weekly;
        await chart.LoadDataAsync();
        for(int i=0;i<150 && (chart.IndicatorResults?.TryGetValue(setting.Id,out var other)!=true || other.IsSuccessful);i++) await Task.Delay(40);
        Assert.True(chart.IndicatorResults!.TryGetValue(setting.Id,out var weekly));
        Assert.False(weekly!.IsSuccessful);
        Assert.Empty(weekly.MainValues);
    }

    private static StockAnalyzer.Core.Strategies.IChartStrategyFactory Strategies() =>
        new StockAnalyzer.Core.Strategies.ChartStrategyFactory(new StockAnalyzer.Core.Strategies.IChartStrategy[]
        {
            new StockAnalyzer.Core.Strategies.RenkoChartStrategy(),
            new StockAnalyzer.Core.Strategies.KagiChartStrategy(),
            new StockAnalyzer.Core.Strategies.PointAndFigureChartStrategy(),
        });

    [Theory]
    [InlineData(ChartType.Renko)]
    [InlineData(ChartType.Kagi)]
    [InlineData(ChartType.PointAndFigure)]
    [InlineData(ChartType.ThreeLineBreak)]
    public async Task GeneratedChartRefusesDailyIndicatorAfterSuccessfulRawDaily(ChartType generated)
    {
        var data=new RawData();
        using var chart=new ChartViewModel(data,new DialogService(),Strategies(),
            new MockStockAnalyzerSettings(),new TimeFrameManager(data),null!,
            new StockAnalyzer.Core.Theme.ThemeManager(),new MockChartSettingsManager(),
            new SynchronousDispatcherService(),null,new AnalysisPipelineService(indicatorFactory:new IndicatorFactory()),
            messenger:new StrongReferenceMessenger());
        var setting=IndicatorFactory.CreateStatic(IndicatorType.GapRecovery)!.GetDefaultSettings();
        setting.IsEnabled=true;chart.Indicators.Add(setting);
        await chart.LoadDataAsync();
        for(int i=0;i<150 && chart.IndicatorResults?.ContainsKey(setting.Id)!=true;i++) await Task.Delay(40);
        Assert.True(chart.IndicatorResults![setting.Id].IsSuccessful);
        chart.ChartType=generated;
        await chart.LoadDataAsync();
        for(int i=0;i<150 && (chart.IndicatorResults?.TryGetValue(setting.Id,out var other)!=true || other.IsSuccessful);i++) await Task.Delay(40);
        Assert.True(chart.IndicatorResults!.TryGetValue(setting.Id,out var result));
        Assert.False(result!.IsSuccessful);
        Assert.Empty(result.MainValues);
    }

    [Fact]
    public async Task ReplacedDailyListCannotReuseProofOrPreviousNewResult_IndependentCachedSmaRemains()
    {
        var data=new RawData();
        using var chart=new ChartViewModel(data,new DialogService(),Strategies(),
            new MockStockAnalyzerSettings(),new TimeFrameManager(data),null!,
            new StockAnalyzer.Core.Theme.ThemeManager(),new MockChartSettingsManager(),
            new SynchronousDispatcherService(),null,new AnalysisPipelineService(indicatorFactory:new IndicatorFactory()),
            messenger:new StrongReferenceMessenger());
        var gap=IndicatorFactory.CreateStatic(IndicatorType.GapRecovery)!.GetDefaultSettings();gap.IsEnabled=true;
        var sma=IndicatorFactory.CreateStatic(IndicatorType.SMA)!.GetDefaultSettings();sma.IsEnabled=true;
        chart.Indicators.Add(gap);chart.Indicators.Add(sma);
        await chart.LoadDataAsync();
        for(int i=0;i<150 && chart.IndicatorResults?.ContainsKey(gap.Id)!=true;i++) await Task.Delay(40);
        Assert.True(chart.IndicatorResults![gap.Id].IsSuccessful);
        var old=chart.IndicatorResults[sma.Id];
        chart.Candles=chart.Candles.ToArray();
        for(int i=0;i<150 && (chart.IndicatorResults?.TryGetValue(gap.Id,out var other)!=true || other.IsSuccessful);i++) await Task.Delay(40);
        Assert.False(chart.IndicatorResults![gap.Id].IsSuccessful);
        Assert.Same(old,chart.IndicatorResults[sma.Id]);
    }

    [Fact]
    public async Task FullHistoryLoadFailureRefusesNewItemButIndependentLegacyStillCalculates()
    {
        var data=new RawData { FailFullHistory=true };
        using var chart=new ChartViewModel(data,new DialogService(),Strategies(),
            new MockStockAnalyzerSettings(),new TimeFrameManager(data),null!,
            new StockAnalyzer.Core.Theme.ThemeManager(),new MockChartSettingsManager(),
            new SynchronousDispatcherService(),null,new AnalysisPipelineService(indicatorFactory:new IndicatorFactory()),
            messenger:new StrongReferenceMessenger());
        var gap=IndicatorFactory.CreateStatic(IndicatorType.GapRecovery)!.GetDefaultSettings();gap.IsEnabled=true;
        var sma=IndicatorFactory.CreateStatic(IndicatorType.SMA)!.GetDefaultSettings();sma.IsEnabled=true;
        chart.Indicators.Add(gap);chart.Indicators.Add(sma);
        await chart.LoadDataAsync();
        for(int i=0;i<150 && chart.IndicatorResults?.ContainsKey(gap.Id)!=true;i++) await Task.Delay(40);
        Assert.False(chart.IndicatorResults![gap.Id].IsSuccessful);
        Assert.True(chart.IndicatorResults[sma.Id].IsSuccessful);
    }
    [Fact]
    public async Task SavedWorkspaceRestoredThroughCoordinatorRunsCanonicalDailyWithoutAnExplicitClick()
    {
        var data=new RawData();
        using var chart=new ChartViewModel(data,new DialogService(),Strategies(),
            new MockStockAnalyzerSettings(),new TimeFrameManager(data),null!,
            new StockAnalyzer.Core.Theme.ThemeManager(),new MockChartSettingsManager(),
            new SynchronousDispatcherService(),null,new AnalysisPipelineService(indicatorFactory:new IndicatorFactory()),
            messenger:new StrongReferenceMessenger());
        var gap=IndicatorFactory.CreateStatic(IndicatorType.GapRecovery)!.GetDefaultSettings();
        gap.IsEnabled=true;gap.Timeframe=IndicatorTimeframe.SameAsChart;
        var saved=new StockAnalyzer.Core.Models.Settings.WorkspaceSettings
        {
            SelectedTicker="MSFT",SelectedTimeframe="Daily",ChartType="Candlestick",MaxCandleCount=200,
            Indicators=new List<CoreIndicatorSettings>{gap}
        };
        string path=Path.Combine(Path.GetTempPath(),"sa_p10_restored_workspace_"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            using var serializer=new WorkspaceSerializationService();
            await serializer.SaveAsync(saved,path);
            var store=new LayoutStateStore();
            var coordinator=new WorkspaceCoordinator(store,serializer,new Mock<IWatchlistManager>().Object,
                Options.Create(new WorkspaceCoordinatorOptions{WorkspacePath=path}),new SynchronousDispatcherService(),NullLogger<WorkspaceCoordinator>.Instance);
            // Real coordinator and real chart VM; the surrounding layout target forwards only the chart-related restore actions.
            var target=new Mock<IWorkspaceLayoutTarget>();
            target.SetupAllProperties();
            target.Setup(t=>t.LeftPanelTabs).Returns(new ObservableCollection<WorkspaceViewItem>());
            target.Setup(t=>t.RightPanelTabs).Returns(new ObservableCollection<WorkspaceViewItem>());
            target.Setup(t=>t.TopPanelTabs).Returns(new ObservableCollection<WorkspaceViewItem>());
            target.Setup(t=>t.BottomPanelTabs).Returns(new ObservableCollection<WorkspaceViewItem>());
            target.SetupSet(t=>t.SelectedTicker=It.IsAny<string?>()).Callback<string?>(value=>chart.Symbol=value!);
            target.Setup(t=>t.SetTimeframe(It.IsAny<TimeframeType>())).Callback<TimeframeType>(f=>chart.SelectedTimeFrame=f);
            target.Setup(t=>t.RestoreChartSettings(It.IsAny<StockAnalyzer.Core.Models.Settings.WorkspaceSettings>()))
                .Callback<StockAnalyzer.Core.Models.Settings.WorkspaceSettings>(w=>chart.ChartType=Enum.Parse<ChartType>(w.ChartType!));
            target.Setup(t=>t.ApplyIndicators(It.IsAny<IEnumerable<CoreIndicatorSettings>>()))
                .Callback<IEnumerable<CoreIndicatorSettings>>(settings=>{chart.Indicators.Clear();foreach(var s in settings)chart.Indicators.Add(s);});
            coordinator.Bind(target.Object);
            await coordinator.InitializeWorkspaceAsync();
            Assert.Equal(TimeframeType.Daily,chart.SelectedTimeFrame);
            var restored=Assert.Single(chart.Indicators);
            Assert.Equal(IndicatorTimeframe.SameAsChart,restored.Timeframe);
            await chart.LoadDataAsync();
            for(int i=0;i<150 && chart.IndicatorResults?.ContainsKey(restored.Id)!=true;i++) await Task.Delay(40);
            Assert.True(chart.IndicatorResults![restored.Id].IsSuccessful);
            Assert.Equal(1m,chart.IndicatorResults[restored.Id].GetSeries("Probability")[^1]);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("success", true, true, false, false)]
    [InlineData("read", true, true, true, false)]
    [InlineData("read", true, true, true, true)]
    [InlineData("mismatch", true, true, false, false)]
    [InlineData("mismatch", false, true, true, true)]
    [InlineData("weekly", true, true, false, true)]
    [InlineData("disabled", false, false, false, false)]
    [InlineData("all-disabled", false, false, false, true)]
    [InlineData("none", false, false, false, false)]
    [InlineData("cancel", true, false, false, false)]
    public async Task ExportAttributesOnlyRequestedProofAndPreservesIndependentSma(
        string mode, bool daily, bool full, bool warmup, bool reversed)
    {
        var data = new RawData();
        var tfm = new TimeFrameManager(data);
        var pipeline = new AnalysisPipelineService(indicatorFactory: new IndicatorFactory());
        using var chart = new ChartViewModel(data, new DialogService(), Strategies(), new MockStockAnalyzerSettings(),
            tfm, null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(),
            new SynchronousDispatcherService(), null, pipeline, messenger: new StrongReferenceMessenger());
        chart.MaxCandleCount = 120;
        chart.EnableExtendedLookbackForIndicators = warmup;
        if (mode == "weekly") chart.SelectedTimeFrame = TimeframeType.Weekly;

        var gap = IndicatorFactory.CreateStatic(IndicatorType.GapRecovery)!.GetDefaultSettings();
        var phase = IndicatorFactory.CreateStatic(IndicatorType.MarketPhaseTransitions)!.GetDefaultSettings();
        var sma = IndicatorFactory.CreateStatic(IndicatorType.SMA)!.GetDefaultSettings();
        gap.IsEnabled = daily; phase.IsEnabled = full; sma.IsEnabled = mode != "all-disabled";
        CoreIndicatorSettings[] settings = mode == "none" ? [sma] : reversed ? [phase, sma, gap] : [gap, sma, phase];
        chart.Indicators.Clear();
        foreach (var setting in settings) chart.Indicators.Add(setting);
        await chart.LoadDataAsync();
        if (sma.IsEnabled)
        {
            for (int i = 0; i < 150 && chart.IndicatorResults?.ContainsKey(sma.Id) != true; i++) await Task.Delay(40);
            Assert.True(chart.IndicatorResults![sma.Id].IsSuccessful);
        }
        using var cancel = new CancellationTokenSource();
        int requests = 0;
        var fetch = new Mock<IDataService>(MockBehavior.Strict);
        fetch.Setup(f => f.LoadCandlesAsync(chart.Symbol, chart.SelectedTimeFrame.ToCoreTimeFrame(), 0))
            .Returns(async () =>
            {
                Interlocked.Increment(ref requests);
                if (mode == "read") throw new IOException("private fixture detail");
                if (mode == "cancel") cancel.Cancel();
                var bars = await tfm.GetCandlesAsync(chart.Symbol, chart.SelectedTimeFrame.ToCoreTimeFrame(), 0, default);
                return mode == "mismatch" ? bars.Take(bars.Count - 1).ToArray() : bars;
            });
        using var budget = new ResourceBudgetCoordinator();
        var builder = new SingleChartSceneBuilder(Strategies(), pipeline, budget, new Mock<IReadOnlyStockAnalyzerGateway>().Object, fetch.Object);
        var snapshot = new ChartDataSnapshot(candles: chart.Candles.ToArray(), startIndex: 0, count: chart.Candles.Count,
            visibleCandleCount: chart.Candles.Count, chartType: chart.ChartType);
        var source = new SingleChartExportSource(chart, snapshot, ChartLayoutService.CreateLayout(new Rect(0, 0, 640, 480), chart.ChartType), builder);
        if (mode == "cancel")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => builder.PrepareAsync(source, ChartType.Candlestick, cancel.Token));
            Assert.Equal(1, requests);
            return;
        }
        using var scene = await builder.PrepareAsync(source, ChartType.Candlestick, cancel.Token);
        var results = scene.Chart.Snapshot.IndicatorResults!;
        var expected = new List<string>();
        foreach (var setting in settings.Where(s => s.IsEnabled))
        {
            string? reason = setting == sma ? null : mode switch
            {
                "read" => "ProofLoadFailed",
                "mismatch" => "ProofMismatch",
                "weekly" when setting == gap => "ProofUnavailable",
                _ => null
            };
            Assert.Equal(reason is null, results[setting.Id].IsSuccessful);
            if (reason != null) expected.Add(SingleChartSceneBuilder.Exclusion(setting.DisplayName ?? setting.Id, reason));
        }
        Assert.Equal(expected, scene.Notice.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(daily || full ? 1 : 0, requests);
        if (!sma.IsEnabled)
        {
            Assert.Empty(results);
            return;
        }
        Assert.Equal(chart.IndicatorResults![sma.Id].MainValues.TakeLast(5), results[sma.Id].MainValues.TakeLast(5));
        Assert.NotNull(results[sma.Id].MainValues.Last());
    }

    [Theory]
    [InlineData("en", "ProofLoadFailed", "The required price history could not be read.")]
    [InlineData("en", "ProofMismatch", "The calculation window does not match the loaded price history.")]
    [InlineData("en", "ProofVerificationFailed", "An error occurred while verifying the price history.")]
    [InlineData("en", "ProofUnavailable", "This source cannot verify the required price history.")]
    [InlineData("ja", "ProofLoadFailed", "\u5FC5\u8981\u306A\u4FA1\u683C\u5C65\u6B74\u3092\u8AAD\u307F\u8FBC\u3081\u307E\u305B\u3093\u3067\u3057\u305F\u3002")]
    [InlineData("ja", "ProofMismatch", "\u8A08\u7B97\u5BFE\u8C61\u306E\u671F\u9593\u3068\u8AAD\u307F\u8FBC\u3093\u3060\u4FA1\u683C\u5C65\u6B74\u304C\u4E00\u81F4\u3057\u307E\u305B\u3093\u3002")]
    [InlineData("ja", "ProofVerificationFailed", "\u4FA1\u683C\u5C65\u6B74\u306E\u691C\u8A3C\u4E2D\u306B\u30A8\u30E9\u30FC\u304C\u767A\u751F\u3057\u307E\u3057\u305F\u3002")]
    [InlineData("ja", "ProofUnavailable", "\u3053\u306E\u30C7\u30FC\u30BF\u30BD\u30FC\u30B9\u3067\u306F\u5FC5\u8981\u306A\u4FA1\u683C\u5C65\u6B74\u3092\u691C\u8A3C\u3067\u304D\u307E\u305B\u3093\u3002")]
    public void ProofExclusionUsesShippedLocale(string language, string reason, string expected)
    {
        var manager = LocalizationManager.Instance;
        var previous = manager.CurrentLanguage;
        try
        {
            manager.Initialize(language);
            string key = "Dialog_ExportChartImage_Conversion_" + reason;
            Assert.True(manager.TryGet(key, out var actual), $"{language}: Missing {key}.");
            Assert.Equal(expected, actual);
            Assert.Equal("Indicator — " + expected, SingleChartSceneBuilder.Exclusion("Indicator", reason));
        }
        finally
        {
            manager.Initialize(previous);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedSettingsOnlyConsultTheirOwnProof(bool reversed)
    {
        var cases = new[] { IndicatorType.GapRecovery, IndicatorType.MarketPhaseTransitions, IndicatorType.SMA };
        foreach (var type in reversed ? cases.Reverse() : cases)
        {
            string Select(SingleChartSceneBuilder.ProofStatus d, SingleChartSceneBuilder.ProofStatus f) =>
                SingleChartSceneBuilder.FailureReason(type, d, f);
            Assert.Equal(type == IndicatorType.MarketPhaseTransitions ? "ProofMismatch" : "Unavailable", Select(ProofStatus.Proven, ProofStatus.Mismatch));
            Assert.Equal(type == IndicatorType.GapRecovery ? "ProofUnavailable" : "Unavailable", Select(ProofStatus.Ineligible, ProofStatus.Proven));
            Assert.Equal(type == IndicatorType.GapRecovery ? "ProofVerificationFailed" : type == IndicatorType.MarketPhaseTransitions ? "ProofLoadFailed" : "Unavailable",
                Select(ProofStatus.VerificationFailed, ProofStatus.LoadFailed));
        }
    }

    [Fact]
    public async Task ExtendedLookbackOnDailyChartAndExportProveGapRecoveryAndMarketPhaseTransitions()
    {
        var data=new RawData();
        var tfm=new TimeFrameManager(data);
        using var chart=new ChartViewModel(data,new DialogService(),null!,
            new MockStockAnalyzerSettings(),tfm,null!,
            new StockAnalyzer.Core.Theme.ThemeManager(),new MockChartSettingsManager(),
            new SynchronousDispatcherService(),null,new AnalysisPipelineService(pythonService:null,indicatorFactory:new IndicatorFactory()),
            messenger:new StrongReferenceMessenger());
        chart.MaxCandleCount=120;
        chart.EnableExtendedLookbackForIndicators=true;
        var gap=IndicatorFactory.CreateStatic(IndicatorType.GapRecovery)!.GetDefaultSettings();
        gap.IsEnabled=true;
        var phase=IndicatorFactory.CreateStatic(IndicatorType.MarketPhaseTransitions)!.GetDefaultSettings();
        phase.IsEnabled=true;
        chart.Indicators.Add(gap);
        chart.Indicators.Add(phase);

        await chart.LoadDataAsync();
        for(int i=0;i<150 && (chart.IndicatorResults?.ContainsKey(gap.Id)!=true || chart.IndicatorResults?.ContainsKey(phase.Id)!=true);i++)
            await Task.Delay(40);

        Assert.NotNull(chart.IndicatorResults);
        Assert.True(chart.IndicatorResults![gap.Id].IsSuccessful,chart.IndicatorResults[gap.Id].ErrorMessage);
        Assert.Equal(120,chart.IndicatorResults[gap.Id].Count);
        Assert.Equal(1m,chart.IndicatorResults[gap.Id].GetSeries("Probability")[^1]);
        Assert.True(chart.IndicatorResults[phase.Id].IsSuccessful,chart.IndicatorResults[phase.Id].ErrorMessage);
        Assert.Equal(120,chart.IndicatorResults[phase.Id].Count);

        var gateway=new Mock<IReadOnlyStockAnalyzerGateway>{CallBase=true};
        gateway.Setup(g=>g.GetCandlesAsync(It.IsAny<string>(),It.IsAny<TimeFrame>(),It.IsAny<int>(),It.IsAny<CancellationToken>()))
            .ReturnsAsync((string sym,TimeFrame tf,int cnt,CancellationToken _)=>data.LoadCandlesAsync(sym,tf,cnt).GetAwaiter().GetResult());
        using var budget=new ResourceBudgetCoordinator();
        var builder=new SingleChartSceneBuilder(Strategies(),new AnalysisPipelineService(pythonService:null,indicatorFactory:new IndicatorFactory()),
            budget,gateway.Object,data,tfm);
        var snapshot=new ChartDataSnapshot(candles:chart.Candles.ToArray(),startIndex:0,count:chart.Candles.Count,
            visibleCandleCount:chart.Candles.Count,chartType:chart.ChartType);
        var source=new SingleChartExportSource(chart,snapshot,ChartLayoutService.CreateLayout(new Rect(0,0,640,480),chart.ChartType),builder);
        using var scene=await builder.PrepareAsync(source,ChartType.Candlestick,default);
        Assert.True(scene.Chart.Snapshot.IndicatorResults![gap.Id].IsSuccessful,scene.Chart.Snapshot.IndicatorResults[gap.Id].ErrorMessage);
        Assert.Equal(1m,scene.Chart.Snapshot.IndicatorResults[gap.Id].GetSeries("Probability")[^1]);
        Assert.True(scene.Chart.Snapshot.IndicatorResults[phase.Id].IsSuccessful,scene.Chart.Snapshot.IndicatorResults[phase.Id].ErrorMessage);
        Assert.Equal(120,scene.Chart.Snapshot.IndicatorResults[phase.Id].Count);

        chart.SelectedTimeFrame=TimeframeType.Weekly;
        await chart.LoadDataAsync();
        for(int i=0;i<150 && (chart.IndicatorResults?.TryGetValue(gap.Id,out var g)!=true || g.IsSuccessful || chart.IndicatorResults?.ContainsKey(phase.Id)!=true);i++)
            await Task.Delay(40);
        Assert.False(chart.IndicatorResults![gap.Id].IsSuccessful);
        Assert.True(chart.IndicatorResults[phase.Id].IsSuccessful,chart.IndicatorResults[phase.Id].ErrorMessage);
    }

}
