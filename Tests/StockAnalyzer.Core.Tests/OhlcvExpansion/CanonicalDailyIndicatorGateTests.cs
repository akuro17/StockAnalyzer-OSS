using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class CanonicalDailyIndicatorGateTests
{
    [Fact]
    public void SourceAndEffectiveFrameAreIndependentAndLegacyIsUnchanged()
    {
        Assert.False(typeof(CanonicalDailyIndicatorInput<CoreCandleData>).IsPublic);
        Assert.Null(typeof(CanonicalDailyIndicatorInput<CoreCandleData>).GetMethod("FromLoadedHistory",System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static));
        foreach(TimeFrame frame in Enum.GetValues<TimeFrame>())
        {
            Assert.Equal(frame==TimeFrame.D1, IndicatorTimeframePolicy.CanCalculateCanonicalDaily(IndicatorType.GapRecovery,true,frame));
            Assert.False(IndicatorTimeframePolicy.CanCalculateCanonicalDaily(IndicatorType.GapRecovery,false,frame));
            Assert.True(IndicatorTimeframePolicy.CanCalculateCanonicalDaily(IndicatorType.SMA,false,frame));
        }
        Assert.False(IndicatorTimeframePolicy.CanCalculateCanonicalDaily(IndicatorType.GapRecovery,true,TimeFrame.D1,IndicatorTimeframe.Weekly));
        Assert.False(IndicatorTimeframePolicy.CanCalculateCanonicalDaily(IndicatorType.GapRecovery,true,TimeFrame.D1,IndicatorTimeframe.Monthly));
        var bars=new[]{new CoreCandleData(new DateTime(2024,1,1),100,100,100,100,1),
            new CoreCandleData(new DateTime(2024,1,2),105,105,100,105,1)};
        var indicator=IndicatorFactory.CreateStatic(IndicatorType.GapRecovery)!;
        Assert.True(indicator.Calculate(GapRecoveryTests.Proven(bars)).IsSuccessful);
        var changed=new[]{bars[1] with { Volume=2 }};
        Assert.False(indicator.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(changed,bars,TimeFrame.D1)).IsSuccessful);
        Assert.False(indicator.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars,bars,TimeFrame.W1)).IsSuccessful);
        var side=new ScreenerIndicatorSideConfig { IndicatorType=IndicatorType.GapRecovery };
        var extractor=new ScreenerValueExtractor();
        Assert.Equal(1m,extractor.ExtractValueNullable(side,GapRecoveryTests.Proven(bars)));
        Assert.Null(extractor.ExtractValueNullable(side,bars));
        side.TimeFrame=TimeFrame.W1;
        Assert.Null(extractor.ExtractValueNullable(side,GapRecoveryTests.Proven(bars)));
    }

    private static CoreIndicatorSettings Setting(IndicatorType type,string id,IndicatorTimeframe frame=IndicatorTimeframe.SameAsChart)
    {
        var s=IndicatorFactory.CreateStatic(type)!.GetDefaultSettings();s.Id=id;s.IsEnabled=true;s.Timeframe=frame;
        return s;
    }

    [Theory]
    [InlineData(IndicatorTimeframe.Weekly)]
    [InlineData(IndicatorTimeframe.Monthly)]
    [InlineData((IndicatorTimeframe)999)]
    public async Task RestoredInvalidFrameAndItsSourceAndDriverConsumersFailWithoutLegacyFallback(IndicatorTimeframe frame)
    {
        var gap=Setting(IndicatorType.GapRecovery,"g",frame);
        var consumer=Setting(IndicatorType.SMA,"s");consumer.SourceIndicatorId=gap.Id;
        var driver=Setting(IndicatorType.SMA,"d");driver.DynamicPeriodIndicatorId=gap.Id;
        var indirect=Setting(IndicatorType.SMA,"i");indirect.SourceIndicatorId=consumer.Id;
        var legacy=Setting(IndicatorType.SMA,"l");
        var w=new StockAnalyzer.Core.Models.Settings.WorkspaceSettings();
        w.Indicators.AddRange(new[]{gap,consumer,driver,indirect,legacy});
        WorkspaceSettingsNormalizer.Normalize(w);
        Assert.Equal(frame,gap.Timeframe);
        var bars=Enumerable.Range(0,40).Select(i=>new CoreCandleData(new DateTime(2024,1,1).AddDays(i),100,101,99,100,1)).ToArray();
        var pipeline=new StockAnalyzer.Core.Services.Analysis.AnalysisPipelineService(indicatorFactory:new IndicatorFactory());
        var result=await pipeline.CalculateIndicatorsAsync(GapRecoveryTests.Proven(bars),w.Indicators,null,TimeFrame.D1);
        foreach(string id in new[]{"g","s","d","i"}) Assert.False(result[id].IsSuccessful);
        Assert.True(result["l"].IsSuccessful);
        var direct=await pipeline.CalculateIndicatorsAsync(bars,new[]{legacy});
        Assert.Equal(direct["l"].MainValues,result["l"].MainValues);
        gap.Timeframe=IndicatorTimeframe.SameAsChart;gap.SourceIndicatorId=legacy.Id;
        result=await pipeline.CalculateIndicatorsAsync(GapRecoveryTests.Proven(bars),w.Indicators,null,TimeFrame.D1);
        Assert.False(result["g"].IsSuccessful);Assert.False(result["s"].IsSuccessful);Assert.False(result["d"].IsSuccessful);
        Assert.True(result["l"].IsSuccessful);
    }

    private sealed class GrowingDailySource : IDataService
    {
        public int Reads {get;private set;}
        public System.Threading.Tasks.Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol,TimeFrame frame,int count=100)
        {
            int n=++Reads==1?40:41;
            var data=Enumerable.Range(0,n).Select(i=>new CandleData(new DateTime(2024,1,1).AddDays(i),100,100,100,100,1)).ToArray();
            IReadOnlyList<CandleData> result=count==0?data:data.TakeLast(count).ToArray();
            return System.Threading.Tasks.Task.FromResult(result);
        }
    }

    [Fact]
    public async Task ProviderGrowthAtActualCanonicalLoadThrowsBeforeScreening()
    {
        var provider=new GrowingDailySource();
        var bounded=new StockAnalyzer.Core.Services.Screener.ScreenerBarsDataService(provider,new(null,true),40,true);
        var service=new ScreenerService(bounded,new StockAnalyzer.Core.Tests.TestHelpers.PythonIpcTestSettingsBase(),Array.Empty<IMarketDataProvider>());
        var condition=new ScreenerIndicatorEntry
        {
            LeftHand=new(){IndicatorType=IndicatorType.GapRecovery,CategoryType=ScreenerItemCategoryType.Indicator},
            Operator=ComparisonOperator.GreaterThanOrEqual, TargetMode=RightHandTargetMode.NumericValue,RightNumericValue=0m,IsEnabled=true
        };
        await Assert.ThrowsAsync<CanonicalDailyHistoryLimitException>(()=>service.ScreenAsync(new List<string>{"TEST"},condition,TimeFrame.D1,new Progress<int>(),CancellationToken.None));
        Assert.Equal(2,provider.Reads);
    }

    [Fact]
    public async Task PipelineGateAndPreparedBacktestHaveSeparatePositiveAndRefusedPaths()
    {
        var bars=Enumerable.Range(0,45).Select(i=>new CoreCandleData(new DateTime(2024,1,1).AddDays(i),100,101,99,100,1)).ToArray();
        var factory=new IndicatorFactory();
        var setting=Setting(IndicatorType.GapRecovery,"g");
        var pipeline=new StockAnalyzer.Core.Services.Analysis.AnalysisPipelineService(indicatorFactory:factory);
        var proof=GapRecoveryTests.Proven(bars);
        Assert.True((await pipeline.CalculateIndicatorsAsync(proof,new[]{setting},null,TimeFrame.D1))["g"].IsSuccessful);
        foreach(var f in new[]{TimeFrame.W1,TimeFrame.MN1,TimeFrame.M5})
            Assert.False((await pipeline.CalculateIndicatorsAsync(proof,new[]{setting},null,f))["g"].IsSuccessful);
        Assert.False((await pipeline.CalculateIndicatorsAsync(proof,new[]{setting},null))["g"].IsSuccessful);
        var raw=bars.Select(x=>new CandleData(x.Timestamp,x.Open,x.High,x.Low,x.Close,x.Volume)).ToArray();
        var requests=new[]{new StockAnalyzer.Core.Services.Backtest.Engine.StrategyIndicatorRequest("g",IndicatorType.GapRecovery,null)};
        Assert.Throws<InvalidOperationException>(()=>StockAnalyzer.Core.Services.Backtest.Engine.ConditionSeriesEvaluator.PrepareIndicators(factory,raw,TimeFrame.D1,requests));
        var valid=CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(raw,raw,TimeFrame.D1);
        var result=StockAnalyzer.Core.Services.Backtest.Engine.ConditionSeriesEvaluator.PrepareIndicators(factory,valid,TimeFrame.D1,requests);
        Assert.Equal(0m,result.ValueAt("g",raw.Length-1));
        Assert.Throws<InvalidOperationException>(()=>StockAnalyzer.Core.Services.Backtest.Engine.ConditionSeriesEvaluator.PrepareIndicators(factory,valid,TimeFrame.W1,requests));
    }
}
