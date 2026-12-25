using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class SpreadVolumeTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.SpreadVolume;
    private static readonly string[] Keys = ["Main","Direction","BullishSpreadVolume","BearishSpreadVolume"];
    private static CoreCandleData Bar(int t, decimal low = 90m, decimal high = 110m, decimal close = 100m, long volume = 100)
        => new(new DateTime(2024,1,1).AddDays(t), close, high, low, close, volume);
    private static CoreCandleData[] Normal(int n) => Enumerable.Range(0,n).Select(t => Bar(t)).ToArray();
    private static CandleData Raw(CoreCandleData b) => new(b.Timestamp,b.Open,b.High,b.Low,b.Close,b.Volume);
    private static IReadOnlyList<CoreCandleData> Proven(CoreCandleData[] bars) =>
        CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars,bars,TimeFrame.D1);
    private static CoreSpreadVolumeIndicator Create(PatternDirectionMode mode = PatternDirectionMode.Both) =>
        Assert.IsType<CoreSpreadVolumeIndicator>(IndicatorFactory.CreateStatic(Type,new CoreSpreadVolumeParameter { DirectionMode = mode }));

    [Theory]
    [InlineData(99,101,100,20,0)] // equal closes
    [InlineData(98,100,99,20,1)] // q = 0.5 with falling close: no supply
    [InlineData(100,102,101,20,-1)] // q = 0.5 with rising close: no demand
    [InlineData(100,102,102,20,0)]
    [InlineData(98,100,98,20,0)]
    [InlineData(91,111,101,20,0)] // spread == previous mean spread
    [InlineData(98,100,99,100,0)] // volume == previous volume
    [InlineData(98,100,99,0,null)]
    [InlineData(99,99,99,20,null)]
    public void StrictPredicateAndBoundaryMasks(int low,int high,int close,long volume,int? expected)
    {
        var bars=Normal(21); bars[20]=Bar(20,low,high,close,volume);
        foreach(var mode in Enum.GetValues<PatternDirectionMode>())
        {
            var r=Create(mode).Calculate(Proven(bars));
            Assert.True(r.IsSuccessful,r.ErrorMessage); Assert.Equal(Keys,r.SeriesNamesList);
            var side=expected;
            if ((mode==PatternDirectionMode.BullishOnly && side<0) || (mode==PatternDirectionMode.BearishOnly && side>0)) side=0;
            decimal?[] want=[side.HasValue ? Math.Abs(side.Value) : null,side,side.HasValue ? Math.Max(0,side.Value) : null,side.HasValue ? Math.Min(0,side.Value) : null];
            for(int k=0;k<Keys.Length;k++)
            {
                Assert.All(r.GetSeries(Keys[k]).Take(20),v=>Assert.Null(v));
                Assert.Equal(want[k],r.GetSeries(Keys[k])[20]);
            }
        }
    }

    [Fact]
    public void MissingMeansAreNullButAPositiveTieAgainstSecondPreviousOrMeanIsFalse()
    {
        var bars=Normal(21); bars[20]=Bar(20,98,100,99,20);
        foreach(var flat in new[]{false,true})
        {
            var input=(CoreCandleData[])bars.Clone();
            for(int i=0;i<20;i++) input[i]=flat ? Bar(i,100,100,100) : bars[i] with {Volume=0};
            var r=Create().Calculate(Proven(input)); Assert.True(r.IsSuccessful,r.ErrorMessage);
            foreach(var k in Keys) Assert.Null(r.GetSeries(k)[20]);
        }
        bars[18]=bars[18] with { Volume=20 }; Assert.Equal(0m,Create().Calculate(Proven(bars)).MainValues[20]);
        for(int i=0;i<18;i++) bars[i]=bars[i] with {Volume=18};
        bars[18]=bars[18] with {Volume=38}; bars[19]=bars[19] with {Volume=38};
        Assert.Equal(0m,Create().Calculate(Proven(bars)).MainValues[20]); // 18*18+2*38 = 400
        bars[20]=bars[20] with {Volume=19};
        Assert.Equal(1m,Create().Calculate(Proven(bars)).MainValues[20]);
    }

    [Fact]
    public void AllPrefixesAndProvenSuffixKeepOriginalResultAndNullMask()
    {
        var bars=Normal(67);
        for(int i=20;i<67;i+=11) bars[i]=i%2==0 ? Bar(i,98,100,99,20) : Bar(i,100,102,101,20);
        bars[27]=Bar(27,100,100,100,0); bars[33]=Bar(33) with {Volume=-1};
        var ind=Create(); var all=ind.Calculate(Proven(bars));
        Assert.True(all.IsSuccessful,all.ErrorMessage);
        for(int n=1;n<=bars.Length;n++)
        {
            var p=ind.Calculate(Proven(bars[..n])); Assert.True(p.IsSuccessful,p.ErrorMessage);
            foreach(var k in Keys) Assert.Equal(all.GetSeries(k).Take(n),p.GetSeries(k));
        }
        var window=ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars[45..],bars,TimeFrame.D1));
        Assert.True(window.IsSuccessful,window.ErrorMessage);
        foreach(var k in Keys) Assert.Equal(all.GetSeries(k).Skip(45),window.GetSeries(k));
        Assert.Equal(window.GetSeries(Keys[2]),ind.BullishSpreadVolume);
        Assert.False(ind.Calculate(bars).IsSuccessful); Assert.Empty(ind.Direction); Assert.Empty(ind.Main);
        Assert.False(ind.CalculateSeries([100m]).IsSuccessful); Assert.False(ind.Calculate(null!).IsSuccessful);
        Assert.Empty(ind.Calculate([]).MainValues);
        foreach(var bad in new CoreCandleData?[]{null,Bar(0),Bar(-1)})
        {
            var r=ind.Calculate(Proven([bars[0],bad!])); Assert.False(r.IsSuccessful); Assert.Contains("index 1",r.ErrorMessage);
        }
    }

    [Fact]
    public void InvalidDomainAndDecimalOverflowResetAllFourSeries()
    {
        var bars=Normal(45);
        foreach(var invalid in new[]{Bar(21) with {Volume=-1},Bar(21) with {Low=101},Bar(21,-2,-1,-1),Bar(21,0,1,1)})
        {
            var x=(CoreCandleData[])bars.Clone(); x[21]=invalid; var r=Create().Calculate(Proven(x));
            foreach(var k in Keys)
            {
                Assert.Equal(0m,r.GetSeries(k)[20]); Assert.All(r.GetSeries(k).Skip(21).Take(21),v=>Assert.Null(v));
                Assert.Equal(0m,r.GetSeries(k)[42]);
            }
        }
        bars[0]=Bar(0,1,decimal.MaxValue,2);
        var all=Create().Calculate(Proven(bars)); Assert.True(all.IsSuccessful,all.ErrorMessage);
        var truncated=Create().Calculate(Proven(bars[20..41]));
        foreach(var k in Keys)
        {
            Assert.Null(all.GetSeries(k)[20]); Assert.Null(all.GetSeries(k)[40]); Assert.Equal(0m,all.GetSeries(k)[41]);
            Assert.Equal(0m,truncated.GetSeries(k)[20]);
        }
        log.WriteLine("sum prior spreads=MaxValue-1+19*20 overflows; all@20=null/all@40=null/all@41=0; last21@40=0.");
    }

    [Fact]
    public void UnitsDefaultsAndWindowAllocation()
    {
        var s=Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s=>s.TypeEnum==Type));
        var p=Assert.IsType<CoreSpreadVolumeParameter>(s.ParameterObject);
        Assert.Equal(21,PatternFlagIndicatorCatalog.Get(Type).MinBars);
        Assert.Equal(PatternFlagParameterLimits.WarmupBars,p.GetRequiredWarmupBars());
        Assert.Throws<ArgumentOutOfRangeException>(()=>Create((PatternDirectionMode)999));
        p.DirectionMode=PatternDirectionMode.BearishOnly;
        var options=new JsonSerializerOptions { TypeInfoResolver=WorkspacePolymorphicResolver.CreateResolver() };
        var restored=JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(s,options),options)!;
        Assert.Equal(p.DirectionMode,Assert.IsType<CoreSpreadVolumeParameter>(restored.ParameterObject).DirectionMode);
        var units=IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal("boolean",units[Keys[0]]); foreach(var k in Keys.Skip(1)) Assert.Equal("signal",units[k]);
        var bars=Normal(22); bars[20]=Bar(20,98,100,99,20);
        var ctx=new PatternSeriesContext(bars.Select(Raw).ToArray(),21); int total=0;
        long bytes=AllocationProbe.Minimum(()=>{for(int i=0;i<1000;i++) total+=SpreadVolumeMath.At(ctx,20)!.Value.Direction;},()=>total=0);
        Assert.Equal(0L,bytes); Assert.Equal(1000,total);
        log.WriteLine($"1000 warmed 20-bar predicates: allocated={bytes} B; bullish={total}.");
    }
    private sealed class RecordingDailySource(CandleData[] bars) : IDataService
    {
        public List<(TimeFrame Frame, int Count, DateTime First)> Reads { get; } = new();
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame frame, int count = 100)
        {
            var values = count == 0 ? bars : bars.TakeLast(count).ToArray();
            Reads.Add((frame, count, values[0].Timestamp));
            return Task.FromResult<IReadOnlyList<CandleData>>(values);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameOriginAcrossChartFilterAndPreparedBacktest(bool overflow)
    {
        var bars = Normal(41);
        bars[40] = Bar(40,98,100,99,20);
        if (overflow) bars[0] = Bar(0,1,decimal.MaxValue,2);
        var raw = bars.Select(Raw).ToArray();
        var factory = new IndicatorFactory();
        var condition = new ScreenerIndicatorEntry
        {
            LeftHand = new() { IndicatorType = Type, CategoryType = ScreenerItemCategoryType.Indicator },
            Operator = ComparisonOperator.GreaterThanOrEqual, TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 1m, IsEnabled = true
        };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        Assert.Equal(21, PatternFlagIndicatorCatalog.Get(Type).MinBars);
        var provider = new RecordingDailySource(raw);
        var service = new ScreenerService(provider, new StockAnalyzer.Core.Tests.TestHelpers.PythonIpcTestSettingsBase(),
            Array.Empty<IMarketDataProvider>());
        var matched = await service.ScreenAsync(new List<string> { "TEST" }, condition, TimeFrame.D1, new Progress<int>(), default);
        Assert.Equal(!overflow, matched.Contains("TEST"));
        Assert.Contains((TimeFrame.D1, 0, bars[0].Timestamp), provider.Reads);
        var setting = Create().GetDefaultSettings(); setting.Id = "p23"; setting.IsEnabled = true;
        var pipe = new AnalysisPipelineService(indicatorFactory: factory);
        var saved = new StockAnalyzer.Core.Models.Settings.WorkspaceSettings(); saved.Indicators.Add(setting);
        WorkspaceSettingsNormalizer.Normalize(saved);
        Assert.Equal(IndicatorTimeframe.SameAsChart, setting.Timeframe);
        var result = await pipe.CalculateIndicatorsAsync(Proven(bars), saved.Indicators, null, TimeFrame.D1);
        Assert.True(result["p23"].IsSuccessful, result["p23"].ErrorMessage);
        var req = new[] { new StrategyIndicatorRequest("p23", Type, null) };
        var pre = ConditionSeriesEvaluator.PrepareIndicators(factory, CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(raw, raw, TimeFrame.D1), TimeFrame.D1, req);
        for (int i = 0; i < raw.Length; i++) Assert.Equal(result["p23"].MainValues[i], pre.ValueAt("p23", i));
        var ex = new ScreenerValueExtractor();
        Assert.Equal(result["p23"].MainValues[^1], ex.ExtractValueNullable(condition.LeftHand, Proven(bars)));
        Assert.Null(ex.ExtractValueNullable(condition.LeftHand, bars));
        Assert.Throws<InvalidOperationException>(() => ConditionSeriesEvaluator.PrepareIndicators(factory, raw, TimeFrame.D1, req));
        foreach (var frame in new[] { TimeFrame.W1, TimeFrame.MN1, TimeFrame.M5 })
            Assert.False((await pipe.CalculateIndicatorsAsync(Proven(bars), saved.Indicators, null, frame))["p23"].IsSuccessful);
        foreach (var frame in new[] { IndicatorTimeframe.Weekly, IndicatorTimeframe.Monthly })
        {
            setting.Timeframe = frame;
            Assert.False((await pipe.CalculateIndicatorsAsync(Proven(bars), saved.Indicators, null, TimeFrame.D1))["p23"].IsSuccessful);
        }
        log.WriteLine($"same-origin input={bars[0].Timestamp:O}, cutoff={bars[^1].Timestamp:O}, reads={string.Join(';',provider.Reads)}; chart/screen/backtest={result["p23"].MainValues[^1]?.ToString() ?? "null"}; matched={matched.Contains("TEST")}");
    }

    [Fact]
    public void CancellationAfterRentReturnsTheSameBuffer()
    {
        var bars = Enumerable.Range(0, 42).Select(i => Bar(i)).ToArray();
        var ind = Create();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(Proven(bars), new CoreExecutionContext(null, cancelled.Token)).GetAwaiter().GetResult(); });
        Assert.Equal(cancelled.Token, ex.CancellationToken);
        using var mid = new CancellationTokenSource();
        var interrupting = new InterruptingList(bars, mid, bars.Length + 3);
        using var observer = new CandlePoolObserver();
        observer.Start();
        ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(interrupting,interrupting,TimeFrame.D1), new CoreExecutionContext(null, mid.Token)).GetAwaiter().GetResult(); });
        observer.Stop();
        Assert.Equal(mid.Token, ex.CancellationToken);
        Assert.Equal(1, observer.Rents);
        Assert.Equal(1, observer.Returns);
        Assert.Equal(observer.RentId, observer.ReturnId);
        log.WriteLine($"P23 pool rents={observer.Rents} returns={observer.Returns} identical={observer.RentId == observer.ReturnId}");
        Assert.NotNull(ind.Calculate(Proven(bars)).MainValues[^1]);
    }

    private sealed class CandlePoolObserver : System.Diagnostics.Tracing.EventListener
    {
        private int _thread, _pool;
        public int Rents, Returns, RentId, ReturnId;
        public void Start() { _pool = System.Buffers.ArrayPool<CandleData>.Shared.GetHashCode(); _thread = Environment.CurrentManagedThreadId; }
        public void Stop() => _thread = 0;
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "System.Buffers.ArrayPoolEventSource")
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose);
        }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (_thread == 0 || _thread != Environment.CurrentManagedThreadId || e.Payload is not { Count: >= 3 } p ||
                p[2] is not int pool || pool != _pool || p[0] is not int id) return;
            if (e.EventName == "BufferRented") { Rents++; RentId = id; }
            if (e.EventName == "BufferReturned") { Returns++; ReturnId = id; }
        }
    }

    private sealed class InterruptingList(CoreCandleData[] bars, CancellationTokenSource cancel, int stop) : IReadOnlyList<CoreCandleData>
    {
        private int _reads;
        public int Count => bars.Length;
        public CoreCandleData this[int i] { get { if (++_reads == stop) cancel.Cancel(); return bars[i]; } }
        public IEnumerator<CoreCandleData> GetEnumerator() => ((IEnumerable<CoreCandleData>)bars).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

}
