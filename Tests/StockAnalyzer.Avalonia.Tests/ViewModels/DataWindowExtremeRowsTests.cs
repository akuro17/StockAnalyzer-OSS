using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class DataWindowExtremeRowsTests(ITestOutputHelper output)
{
    // Read the shipped locale without changing the application's process-wide language.
    private sealed class Locale(string language) : ILocalizationService, IDisposable
    {
        private readonly JsonDocument _strings = Load(language);
        private static JsonDocument Load(string lang)
        {
            using var s=typeof(LocalizationManager).Assembly.GetManifestResourceStream(
                string.Format(LocalizationManager.LocaleResourceNameFormat,lang))!;
            return JsonDocument.Parse(s);
        }
        public string GetString(string key) => _strings.RootElement.TryGetProperty(key,out var v) ? v.GetString()! : $"[{key}]";
        public void Dispose()=>_strings.Dispose();
    }

    private sealed class FixedMarket(IReadOnlyList<CandleData> bars) : StockAnalyzer.Core.Services.IDataService
    {
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, StockAnalyzer.Core.Models.TimeFrame timeframe, int count=100)
            => Task.FromResult(bars);
    }
    private static CoreIndicatorSettings Setting(IndicatorType type,int period,string id)
    {
        var s=DefaultCoreIndicatorSettings.GetDefault().First(x=>x.TypeEnum==type);
        s.Id=id;s.IsEnabled=true; ((CoreSmaParameter)s.ParameterObject!).Period=period;s.UpdateDisplayName();return s;
    }
    [Theory]
    [InlineData("ja")] [InlineData("en")]
    public async Task RealDataWindow_BothEntryTypes_InstanceIdentity_HoverScrollLatestRemoval(string lang)
    {
        var init=new DateTime(2026,12,10);
        var dates=new[]{init,init.AddDays(1),init.AddDays(4),init.AddDays(5).AddHours(10).AddMinutes(35),
            init.AddDays(5).AddHours(14).AddMinutes(20),init.AddDays(5).AddHours(14).AddMinutes(20)};
        int[] highs=[18,20,20,16,15,14],lows=[9,8,10,9,12,11],closes=[12,16,16,12,12,13];
        var bars=dates.Select((d,i)=>new CoreCandleData(d,closes[i],highs[i],lows[i],closes[i],0)).ToList();
        using var loc=new Locale(lang);var messenger=new StrongReferenceMessenger();var dispatch=new SynchronousDispatcherService();
        var data=new FixedMarket(bars.Select(b=>new CandleData(b.Timestamp,b.Open,b.High,b.Low,b.Close,(long)b.Volume)).ToArray());
        using var chart=new ChartViewModel(data,new DialogService(),null!,new MockStockAnalyzerSettings(),
            new StockAnalyzer.Core.Services.TimeFrameManager(data),null!,new StockAnalyzer.Core.Theme.ThemeManager(),
            new MockChartSettingsManager(),dispatch,null,new AnalysisPipelineService(),null,null,null,messenger:messenger);
        using var dw=new DataWindowViewModel(chart,messenger,dispatch,loc);

        var h=Setting(IndicatorType.Highest,3,"H"); var h1=Setting(IndicatorType.Highest,1,"H1");
        var l=Setting(IndicatorType.Lowest,3,"L"); var d=Setting(IndicatorType.Donchian,3,"D");
        var settings=new[]{h,h1,l,d};
        // Await publication from the real ChartViewModel's debounced GUI pipeline, not a manually injected result.
        TaskCompletionSource<bool> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<bool> published = () => chart.IndicatorResults?.ContainsKey("D") == true
            && chart.IndicatorResults.TryGetValue("H1",out var r) && ((IExtremeDisplayEvidence)r).ReadExtreme(4,true).HasValue;
        messenger.Register<IndicatorResultsUpdatedMessage>(this,(_,_)=>{if(published()) ready.TrySetResult(true);});
        await chart.LoadDataAsync(); chart.Indicators.Clear();foreach(var s in settings) chart.Indicators.Add(s);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)); chart.VisibleStartIndex=3;
        void Hover(int i) => dw.Receive(new CrosshairPositionChangedMessage(new CrosshairPositionData{
            ChartSymbol="TEST", CandleIndex=i, HoveredCandle=i>=0?bars[3+i]:null}));
        DataWindowItemViewModel[] Rows(string id) => dw.IndicatorItems.SelectMany(p=>p.Children).Where(c=>c.AssociateId==id).ToArray();
        Hover(0);
        var hr=Rows("H");Assert.Equal(4,hr.Length);Assert.Equal(DisplayFormat.Timestamp(dates[2]),hr[1].Value);
        Assert.Equal(DisplayFormat.ChangeRatio(-40m),hr[3].Value); Assert.Contains(loc.GetString("DataWindow_Extreme_CloseDeviation"),hr[3].Name);
        Assert.DoesNotContain("[",hr[3].Name); Assert.All(hr.Skip(1),r=>Assert.False(r.ShowCheckbox));
        Assert.Equal(DisplayFormat.Timestamp(dates[3]),Rows("H1")[1].Value);
        Assert.Equal(DisplayFormat.ChangeRatio(50m),Rows("L")[3].Value);
        var channel=Rows("D"); Assert.Equal(8,channel.Length);Assert.Equal("Position",channel[3].Name);
        Assert.Equal(DisplayFormat.Timestamp(dates[2]),channel[4].Value);Assert.Equal(DisplayFormat.Timestamp(dates[1]),channel[6].Value);
        Assert.DoesNotContain(channel,r=>r.Name.Contains(loc.GetString("DataWindow_Extreme_CloseDeviation")));
        Hover(1);Assert.Same(hr[1],Rows("H")[1]);Assert.Equal(DisplayFormat.Timestamp(dates[4]),Rows("H1")[1].Value);
        Hover(-1); Assert.Equal(DisplayFormat.Timestamp(dates[3]),Rows("H")[1].Value);Assert.StartsWith("2 ",Rows("H")[2].Value);
        output.WriteLine(string.Join(" | ",Rows("H").Concat(Rows("L")).Concat(Rows("D")).Select(x=>$"{x.Name}={x.Value}")));
        var oldGeneration=chart.IndicatorResults!;
        chart.Indicators.Remove(h1);Hover(0);Assert.Empty(Rows("H1"));Assert.Equal(4,Rows("H").Length);
        ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        published=()=>chart.IndicatorResults?.TryGetValue("H",out var changed)==true && changed[4]==15m;
        chart.Indicators.Remove(h);chart.Indicators.Add(Setting(IndicatorType.Highest,1,"H"));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Hover(1);Assert.Equal(DisplayFormat.Timestamp(dates[4]),Rows("H")[1].Value);
        // A block snapshot is already sliced; a hover must not be applied to the original indices.
        chart.ChartType=ChartType.Renko; chart.VisibleStartIndex=3;
        void Publish(string symbol,string tf,ChartType type,IReadOnlyDictionary<string,IIndicatorResult> generation,int start=3)
            =>chart.CurrentSnapshot=new ChartDataSnapshot((IReadOnlyList<CoreCandleData>)bars,symbol,tf,generation,
                chart.Indicators,startIndex:start,count:2,chartType:type);
        string symbol=chart.Symbol,tf=chart.SelectedTimeFrame.ToString();var current=chart.IndicatorResults!;
        foreach(var invalid in new[]{(symbol+"-old",tf,ChartType.Renko,current,3),(symbol,tf+"-old",ChartType.Renko,current,3),
            (symbol,tf,ChartType.Kagi,current,3),(symbol,tf,ChartType.Renko,oldGeneration,3),(symbol,tf,ChartType.Renko,current,2)})
        {
            Publish(invalid.Item1,invalid.Item2,invalid.Item3,invalid.Item4,invalid.Item5); Hover(0);
            Assert.Equal("N/A",Rows("H")[1].Value);
        }
        Publish(symbol,tf,ChartType.Renko,chart.IndicatorResults!);
        Hover(0); Assert.Equal(DisplayFormat.Timestamp(dates[3]),Rows("H")[1].Value);
        Hover(-1);Assert.Equal(DisplayFormat.Timestamp(dates[5]),Rows("H")[1].Value);
        output.WriteLine("mismatched symbol/frame/chart/generation/viewport: all N/A; current Renko snapshot matched");
        chart.ChartType=ChartType.ReverseWatch;dw.Receive(new IndicatorResultsUpdatedMessage());Assert.Empty(dw.IndicatorItems);
    }

    [Fact]
    public async Task RenkoBlocks_KeepEvidenceAfterTheSourcePoolIsReturnedAndOverwritten()
    {
        var start=new DateTime(2026,2,2);decimal[] path=[100,100,111,121,114,101,117,99,120];
        var raw=path.Select((c,i)=>new StockAnalyzer.ZeroAllocation.ZeroAllocCandleData(start.AddDays(i),c,c+1,c-1,c,100)).ToArray();
        var renko=StockAnalyzer.ZeroAllocation.RenkoCalculator.Calculate(raw,new StockAnalyzer.ZeroAllocation.RenkoParameters(3m,2,ChartRoundingMode.None));
        Assert.True(renko.Count>=4);
        var pool=System.Buffers.ArrayPool<CoreCandleData>.Create();int n=renko.Count;
        var backing=pool.Rent(n);var source=new ArraySegment<CoreCandleData>(backing,0,n);
        for(int i=0;i<n;i++) backing[i]=new CoreCandleData(renko.Timestamps.Span[i],renko.Opens.Span[i],renko.Highs.Span[i],
            renko.Lows.Span[i],renko.Closes.Span[i],renko.Volumes.Span[i]);
        var s=Setting(IndicatorType.Highest,2,"h");
        var r=(await new AnalysisPipelineService().CalculateChartIndicatorsWithDiagnosticsAsync(source,[s],null,null,
            StockAnalyzer.Core.Models.TimeFrame.D1,null,default)).Results["h"];
        var evidence=(IExtremeDisplayEvidence)r;
        var expected=Enumerable.Range(1,n-1).Select(i=>{
            int j=backing[i].High>=backing[i-1].High?i:i-1;
            decimal e=backing[j].High;
            return new ExtremeObservation(backing[j].Timestamp,i-j,(backing[i].Close-e)/e*100m);}).ToArray();
        pool.Return(backing,clearArray:true);
        var reused=pool.Rent(n);
        try
        {
            Assert.Same(backing,reused);
            Array.Fill(reused,new CoreCandleData(new DateTime(1901,1,1),-5,-5,-5,-5,0));
            for(int i=1;i<n;i++) Assert.Equal(expected[i-1],evidence.ReadExtreme(i,true));
            output.WriteLine($"realRenkoBlocks={n} rerentSameBuffer=True overwrittenTimestamp=1901-01-01 overwrittenClose=-5 matched={n-1}; final={evidence.ReadExtreme(n-1,true)}");
        }
        finally {pool.Return(reused,clearArray:true);}
    }

    [Fact]
    public async Task ThreeLineBreakCoordinator_ProvenanceUsesNumericMapEvenForMultipleBlocksAtOneTime()
    {
        var t=new DateTime(2026,2,2,10,35,0);int[] highs=[18,20,19,16,21];
        var bars=highs.Select((h,i)=>new CoreCandleData(t.AddDays(i),12,h,9,12,0)).ToArray();
        var settings=new[]{Setting(IndicatorType.Highest,2,"h")};
        var orig=(await new AnalysisPipelineService().CalculateChartIndicatorsWithDiagnosticsAsync(
            bars,settings,null,null,StockAnalyzer.Core.Models.TimeFrame.D1,null,default)).Results;
        // Invoke the production TLB projector itself, without exposing chart-private members for a test.
        var coordinator=new ChartDataCoordinator();var ty=typeof(ChartDataCoordinator);
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var blocks=new[]{bars[0],bars[2],bars[2],bars[4]};
        var mapping=(int[])ty.GetMethod("CalculateIndexMapping",flags)!.Invoke(coordinator,[blocks,bars])!;
        Assert.Equal(new[]{0,2,2,4},mapping);
        var aligned=(IReadOnlyDictionary<string,IIndicatorResult>)ty.GetMethod("AlignIndicatorsToIndexBased",flags)!
            .Invoke(coordinator,[orig,blocks,bars,mapping])!;
        var snapshot=new ChartDataSnapshot((IReadOnlyList<CoreCandleData>)blocks,"TEST","D1",aligned,settings,
            startIndex:1,count:3,chartType:ChartType.ThreeLineBreak);
        var sliced=snapshot.IndicatorResults!["h"];var evidence=(IExtremeDisplayEvidence)sliced;
        for(int i=0;i<3;i++)
        {
            int source=mapping[i+1];Assert.Equal(orig["h"][source],sliced[i]);
            Assert.Equal(((IExtremeDisplayEvidence)orig["h"]).ReadExtreme(source,true),evidence.ReadExtreme(i,true));
        }
        Assert.Equal(new ExtremeObservation(t.AddDays(1),1,-40m),evidence.ReadExtreme(0,true));
        Assert.Equal(evidence.ReadExtreme(0,true),evidence.ReadExtreme(1,true));
        output.WriteLine($"mapping=[{string.Join(",",mapping)}] slicedValues=[{string.Join(",",sliced.MainValues)}] first={evidence.ReadExtreme(0,true)}");
    }

    [Fact]
    public async Task RealSlice_AfterAlignment_PreservesOutsideWinner_NoHistorySizedReadAllocations()
    {
        var start=new DateTime(2026,1,5);var bars=Enumerable.Range(0,45).Select(i=>
            new CoreCandleData(start.AddDays(i),90,i<14?100:99,80,90,0)).ToList();
        var s=Setting(IndicatorType.Highest,2,"w");s.Timeframe=IndicatorTimeframe.Weekly;
        var result=(await new AnalysisPipelineService().CalculateChartIndicatorsWithDiagnosticsAsync(
            bars,[s],null,null,StockAnalyzer.Core.Models.TimeFrame.D1,null,default)).Results["w"];
        var slice=(IExtremeDisplayEvidence)new SlicedIndicatorResult(result,27,2);
        var x=slice.ReadExtreme(0,true);
        Assert.NotNull(x);Assert.Equal(start.AddDays(7),x.Value.Timestamp);
        Assert.Equal(((IExtremeDisplayEvidence)result).ReadExtreme(27,true),x);Assert.Null(slice.ReadExtreme(-1,true));Assert.Null(slice.ReadExtreme(2,true));
        _=slice.ReadExtreme(0,true);
        long before=GC.GetAllocatedBytesForCurrentThread();int count=0;
        for(int i=0;i<10000;i++) if(slice.ReadExtreme(i&1,true).HasValue) count++;
        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.Equal(10000,count);Assert.Equal(0,bytes);
        output.WriteLine($"reads={count} bytes={bytes} originalWinner={x} visibleStart=27");
    }
}
