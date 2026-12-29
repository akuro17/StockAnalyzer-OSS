using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("LongRunningMeasurement")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class DslV15InferenceStatsTests
{
    private const int Ample = 2_000_000;
    private readonly ITestOutputHelper _out;
    public DslV15InferenceStatsTests(ITestOutputHelper output) => _out=output;
    private static JsonDocument Golden()=>JsonDocument.Parse(File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(),
        "Tests","StockAnalyzer.Core.Tests","Calculator","Assets","DslV15Golden","d1_inference.json")));
    private static decimal Dec(JsonElement e)=>decimal.Parse(e.GetString()!,NumberStyles.Float,CultureInfo.InvariantCulture);
    private static double Dbl(JsonElement e)=>double.Parse(e.GetString()!,CultureInfo.InvariantCulture);
    private static decimal[] Arr(JsonElement e)=>e.EnumerateArray().Select(Dec).ToArray();
    private static decimal[] Read(JsonElement e,string k)=>e.TryGetProperty(k,out var p)?Arr(p):Array.Empty<decimal>();
    private static void Close(double expected, double actual, string where)
        =>Assert.True(Math.Abs(expected-actual)<=Math.Max(1e-8,1e-6*Math.Abs(expected)),
            $"{where}: expected {expected:R}, actual {actual:R}, diff={Math.Abs(expected-actual):R}");
    private static MathResult<DslArrayHandle> Call(string type, decimal[] x, decimal[] y, decimal[] a,
        ref DslExecutionBudget b,ref DslArrayArena arena)=>type switch {
        "arch"=>DslV15AdvancedStatsMath.StatArchLm(x,a[0],ref b,ref arena),
        "shapiro"=>DslV15AdvancedStatsMath.StatShapiroWilk(x,ref b,ref arena),
        "wilcoxon"=>DslV15AdvancedStatsMath.StatWilcoxonSigned(x,y,ref b,ref arena),
        "dsr"=>DslV15AdvancedStatsMath.StatDsr(x,a[0],a[1],ref b,ref arena),
        _=>throw new ArgumentOutOfRangeException(nameof(type))
    };

    [Fact]
    public void IndependentFixturesBudgetExactShortAndArenaAtomic()
    {
        using var json=Golden(); var arena=new DslArrayArena(4096);
        try {
            int count=0,values=0;
            foreach(var row in json.RootElement.GetProperty("cases").EnumerateArray()) {
                string k=row.GetProperty("kind").GetString()!;
                var x=Read(row,"input"); var y=Read(row,"y"); var a=Read(row,"arg");
                var u=(decimal[])x.Clone(); var v=(decimal[])y.Clone();
                var budget=DslExecutionBudget.Create(Ample);
                int n=x.Length; string tag=$"{k} n={n} #{count++}";
                var expectedError=row.TryGetProperty("error",out var er)?Enum.Parse<MathErrorCode>(er.GetString()!):MathErrorCode.None;
                if(k=="nw"){
                    var r=DslV15AdvancedStatsMath.StatNeweyWestSe(x,a[0],ref budget);
                    Assert.Equal(expectedError,r.Error);
                    if(r.IsOk){
                        double ex=Dbl(row.GetProperty("expected")[0]); Close(ex,(double)r.Value,tag); values++;
                        int used=Ample-budget.RemainingOps; var exact=DslExecutionBudget.Create(used);
                        Assert.Equal(r.Value,DslV15AdvancedStatsMath.StatNeweyWestSe(x,a[0],ref exact).Value); Assert.Equal(0,exact.RemainingOps);
                        var shortB=DslExecutionBudget.Create(used-1);
                        Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.StatNeweyWestSe(x,a[0],ref shortB).Error);
                        _out.WriteLine($"{tag} args={string.Join(',',a)} expected={ex:R} actual={r.Value} used={used}");
                    }
                } else {
                    var r=Call(k,x,y,a,ref budget,ref arena);
                    Assert.True(r.Error==expectedError,$"{tag}: expected {expectedError}, got {r.Error}");
                    if(r.IsOk){
                        var got=arena.GetSlice(r.Value).ToArray(); Assert.Equal(4,got.Length);
                        var ex=row.GetProperty("expected");
                        for(int i=0;i<4;i++){Close(Dbl(ex[i]),(double)got[i],$"{tag}[{i}]");values++;}
                        int used=Ample-budget.RemainingOps;
                        _out.WriteLine($"{tag} args={string.Join(',',a)} expected={ex.GetRawText()} actual=[{string.Join(',',got)}] used={used}");
                        arena.RestoreCursor(0);var exact=DslExecutionBudget.Create(used);
                        var exactResult=Call(k,x,y,a,ref exact,ref arena);Assert.True(exactResult.IsOk);
                        Assert.Equal(got,arena.GetSlice(exactResult.Value).ToArray());Assert.Equal(0,exact.RemainingOps);
                        arena.RestoreCursor(0); var shortB=DslExecutionBudget.Create(used-1);
                        Assert.Equal(MathErrorCode.BudgetExceeded,Call(k,x,y,a,ref shortB,ref arena).Error);
                        Assert.Equal(0,arena.Cursor);
                        for(int i=0;i<7;i++)Assert.True(arena.TryAllocate(512,out _,out _)); Assert.True(arena.TryAllocate(509,out _,out _));
                        budget=DslExecutionBudget.Create(Ample);
                        Assert.Equal(MathErrorCode.BudgetExceeded,Call(k,x,y,a,ref budget,ref arena).Error);
                        Assert.Equal(4093,arena.Cursor);
                    } else Assert.Equal(0,arena.Cursor);
                    arena.RestoreCursor(0);
                }
                Assert.Equal(u,x);Assert.Equal(v,y);
            }
            _out.WriteLine($"golden rows={count}, cells={values}");
        } finally{arena.Dispose();}
    }

    [Fact]
    public void ShapiroThreePointMidpointUsesExactDecimalGap()
    {
        decimal[] near=[7527383954920509260000000000m,8581183604737641910000000000m,9634983254554774560000000001m];
        Assert.Equal(1m,(near[2]-near[1])-(near[1]-near[0]));
        Assert.Equal((double)(near[2]-near[1]),(double)(near[1]-near[0]));
        var budget=DslExecutionBudget.Create(Ample);var arena=new DslArrayArena(4096);
        try{
            var r=DslV15AdvancedStatsMath.StatShapiroWilk(near,ref budget,ref arena);
            Assert.True(r.IsOk,$"Non-midpoint ref={r.Error}");
            var v=arena.GetSlice(r.Value);
            Close(.9999999999999999,(double)v[0],"near midpoint W");
            Close(-5.428221914525453,(double)v[1],"near midpoint z");
            Close(.9999999715408786,(double)v[2],"near midpoint p");
            Close(-2.8459121797781723e-8,(double)v[3],"near midpoint log_p");
            _out.WriteLine($"exact-gap delta=1, W={v[0]} z={v[1]} p={v[2]} log_p={v[3]}");
            arena.RestoreCursor(0);near[2]--;
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatShapiroWilk(near,ref budget,ref arena).Error);
            Assert.Equal(0,arena.Cursor);
        }finally{arena.Dispose();}
    }

    [Fact]
    public void DirectProbabilityTailsAndR8ExactBoundary()
    {
        using var j=Golden(); int c=0;
        foreach(var item in j.RootElement.GetProperty("normalTail").EnumerateArray()){
            double z=Dbl(item.GetProperty("z")), ex=Dbl(item.GetProperty("expected"));
            var b=DslExecutionBudget.Create(Ample);
            Assert.Equal(MathErrorCode.None,DslV15AdvancedStatsMath.NormalLogSf(z,out double got,ref b));
            Close(ex,got,$"logSF({z:R})");_out.WriteLine($"logSF({z:R})={got:R}; expected={ex:R}; used={Ample-b.RemainingOps}");
            if(z==40){Assert.Equal(0,Math.Exp(got)); Assert.True(got < -800);}
            if(z==12){Assert.True(Math.Exp(got)>0);Assert.Equal(0m,DslElementaryMath.NarrowDouble(Math.Exp(got)).Value);}
            c++;
        }
        foreach(var item in j.RootElement.GetProperty("gammaTail").EnumerateArray()){
            double a=Dbl(item.GetProperty("a")),x=Dbl(item.GetProperty("x")),ex=Dbl(item.GetProperty("expected"));
            var b=DslExecutionBudget.Create(Ample);
            Assert.Equal(MathErrorCode.None,DslV15AdvancedStatsMath.GammaLogQ(a,x,out double got,ref b));Close(ex,got,$"Q({a},{x})");c++;
        }
        double bound=-DslTolerance.MinTol;
        foreach(var x in new[]{bound,Math.BitIncrement(bound),Math.BitDecrement(bound),0d,double.Epsilon}){
            double w=x;var e=DslV15AdvancedStatsMath.NeweyWestClamp(1,ref w);
            if(x<bound){Assert.Equal(MathErrorCode.DomainError,e); Assert.Equal(x,w);}
            else {Assert.Equal(MathErrorCode.None,e);Assert.Equal(Math.Max(0,x),w);}
        }
        _out.WriteLine($"direct tail cases={c}");
    }

    [Fact]
    public void InvalidLengthsDimensionsAndStatisticalPrecedence()
    {
        decimal[] empty=[],n1=[1],n2=[1,2],n3=[1,2,3],n4=[1,2,3,4],maxPlus=new decimal[513];
        var b=DslExecutionBudget.Create(Ample);var arena=new DslArrayArena(4096);
        try{
            foreach(var x in new[]{empty,n1,maxPlus})Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatNeweyWestSe(x,0,ref b).Error);
            foreach(decimal n in new[]{-2m,2m,0.5m})Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatNeweyWestSe(n2,n,ref b).Error);
            foreach(var x in new[]{empty,n1,n2,n3,maxPlus})Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatArchLm(x,1,ref b,ref arena).Error);
            foreach(decimal n in new[]{-1m,0m,17m,1.5m})Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatArchLm(n4,n,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DivisionByZero,DslV15AdvancedStatsMath.StatArchLm([1,-1,1,-1,1,-1],1,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.SingularMatrix,DslV15AdvancedStatsMath.StatArchLm([1,1,1,1,1,2],1,ref b,ref arena).Error);
            foreach(var x in new[]{empty,n1,n2,maxPlus})Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatShapiroWilk(x,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatWilcoxonSigned(empty,empty,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DimensionMismatch,DslV15AdvancedStatsMath.StatWilcoxonSigned(n1,n2,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatWilcoxonSigned(maxPlus,n1,ref b,ref arena).Error);
            foreach(var x in new[]{empty,n1,n2,n3,maxPlus})Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatDsr(x,1,0,ref b,ref arena).Error);
            foreach(decimal n in new[]{0m,-1m,1.5m})Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatDsr(n4,n,0,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.StatDsr(n4,1,-1,ref b,ref arena).Error);
            Assert.Equal(0,arena.Cursor);
        } finally{arena.Dispose();}
    }

    [Fact]
    public void PsrIdentityAndFourthFieldOverflow()
    {
        var arena=new DslArrayArena(4096);int cases=0;
        try{
            foreach(int n in new[]{0,1,3,4,5,16,64,512})foreach(int kind in Enumerable.Range(0,12)){
                var x=Enumerable.Range(0,n).Select(i=>kind switch{0=>0m,1=>1m,2=>0.00000000000001m*i,3=>0.000000001m*i,4=>((i*19)%37-17)/128m,5=>10000000m+((i*19)%37-17)/128m,6=>decimal.MaxValue,7=>i%2==0?decimal.MaxValue:decimal.MinValue,8=>i*0.00001m,9=>-i*0.01m,10=>i*100m,11=>10000m+(i%2)*0.000001m,_=>0m}).ToArray();
                var legacy=DslExecutionBudget.Create(Ample);var expected=DslStatsV12Math.StatPsr(x.Select(t=>(double)t).ToArray(),0,ref legacy);
                var b=DslExecutionBudget.Create(Ample);var actual=DslV15AdvancedStatsMath.StatDsr(x,1,decimal.MaxValue,ref b,ref arena);
                Assert.Equal(expected.Error,actual.Error);
                if(expected.IsOk)Assert.Equal(expected.Value,arena.GetSlice(actual.Value)[0]);
                arena.RestoreCursor(0);cases++;
            }
            var extreme=Enumerable.Range(0,32).Select(i=>i<16?(i%2==0?6428122127542983m:6428122019430713m):(i%2==0?6428122150728445m:6428121996245251m)).ToArray();
            var be=DslExecutionBudget.Create(Ample);
            Assert.Equal(MathErrorCode.ArithmeticOverflow,DslV15AdvancedStatsMath.StatDsr(extreme,1,0,ref be,ref arena).Error);
            Assert.Equal(0,arena.Cursor);_out.WriteLine($"N=1 parity {cases}, overflow no handle");
        }finally{arena.Dispose();}
    }

    [Fact]
    public void MaxArchSlabsWarmAllocAndContamination()
    {
        decimal[] x=Enumerable.Range(0,512).Select(i=>(decimal)((i*i+17*i+5)%997-498)/256).ToArray();
        decimal[] y=new decimal[512];
        var pool=LargeBufferPool<double>.GetSnapshot();
        var a=LargeBufferPool<double>.Rent(4216);
        var b=LargeBufferPool<double>.Rent(4216);
        var c=LargeBufferPool<double>.Rent(496);
        try {Assert.Equal(8192,a.Length);Assert.Equal(8192,b.Length);Assert.Equal(512,c.Length);a.AsSpan().Fill(double.NaN);b.AsSpan().Fill(double.NaN);c.AsSpan().Fill(double.NaN);}
        finally{LargeBufferPool<double>.Return(c,false);LargeBufferPool<double>.Return(b,false);LargeBufferPool<double>.Return(a,false);}
        var arena=new DslArrayArena(4096);
        try{
            var before=LargeBufferPool<double>.GetSnapshot();
            var budget=DslExecutionBudget.Create(Ample);
            var rr=DslV15AdvancedStatsMath.StatArchLm(x,16,ref budget,ref arena);
            Assert.True(rr.IsOk,$"max ARCH: {rr.Error}");
            var after=LargeBufferPool<double>.GetSnapshot();
            Assert.Equal(3,after.SharedReturns-before.SharedReturns);Assert.Equal(3,after.SharedRents-before.SharedRents);
            Assert.Equal(0,after.LargeRents-before.LargeRents);
            int used=Ample-budget.RemainingOps;_out.WriteLine($"ARCH maximum actual used={used} buckets=[8192,8192,512], peak={8*(8192+8192+512)}; default={DslExecutionBudget.DefaultMaxOps}");
            for(int i=0;i<24;i++)Assert.True(Loop(x,y,ref arena));
            for(int pass=0;pass<4;pass++){
                long start=GC.GetAllocatedBytesForCurrentThread();
                bool ok=true;
                for(int i=0;i<12;i++)ok&=Loop(x,y,ref arena);
                long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
                Assert.True(ok);Assert.Equal(0,allocated);
                _out.WriteLine($"warm pass={pass} bytes={allocated}");
            }
            var fail=DslExecutionBudget.CreateDefault();arena.RestoreCursor(0);
            Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.StatArchLm(x,16,ref fail,ref arena).Error);
            Assert.Equal(0,arena.Cursor);
        }finally{arena.Dispose();}
    }

    private static bool Loop(decimal[] x,decimal[] y,ref DslArrayArena arena)
    {
        bool ok=true;var b=DslExecutionBudget.Create(Ample);arena.RestoreCursor(0);
        ok&=DslV15AdvancedStatsMath.StatNeweyWestSe(x,5,ref b).IsOk;
        ok&=DslV15AdvancedStatsMath.StatArchLm(x,16,ref b,ref arena).IsOk;arena.RestoreCursor(0);
        ok&=DslV15AdvancedStatsMath.StatShapiroWilk(x,ref b,ref arena).IsOk;arena.RestoreCursor(0);
        ok&=DslV15AdvancedStatsMath.StatWilcoxonSigned(x,y,ref b,ref arena).IsOk;arena.RestoreCursor(0);
        ok&=DslV15AdvancedStatsMath.StatDsr(x,4,1,ref b,ref arena).IsOk;arena.RestoreCursor(0);
        return ok;
    }

    [Fact]
    public void CancellationOnEntryAndWhileArchSlabsLive()
    {
        decimal[] x=Enumerable.Range(0,512).Select(i=>(decimal)((i*i+17*i+5)%997-498)/256).ToArray();
        using var pre=new CancellationTokenSource();pre.Cancel();var arena=new DslArrayArena(4096);
        try{
            for(int i=0;i<5;i++){
                var b=DslExecutionBudget.Create(Ample,16,pre.Token);bool stopped=false;
                try{
                    switch(i){
                        case 0:DslV15AdvancedStatsMath.StatNeweyWestSe(x,511,ref b);break;
                        case 1:DslV15AdvancedStatsMath.StatArchLm(x,16,ref b,ref arena);break;
                        case 2:DslV15AdvancedStatsMath.StatShapiroWilk(x,ref b,ref arena);break;
                        case 3:DslV15AdvancedStatsMath.StatWilcoxonSigned(x,new decimal[512],ref b,ref arena);break;
                        case 4:DslV15AdvancedStatsMath.StatDsr(x,1,0,ref b,ref arena);break;
                    }
                }catch(OperationCanceledException){stopped=true;}
                Assert.True(stopped);Assert.Equal(0,arena.Cursor);
            }
            bool witnessed=false;
            for(int attempt=0;attempt<12&&!witnessed;attempt++){
                using var cts=new CancellationTokenSource();using var ready=new ManualResetEventSlim(false);
                var start=LargeBufferPool<double>.GetSnapshot();
                bool stop=false;
                var worker=new Thread(()=>{ready.Set();while(!Volatile.Read(ref stop)){
                    if(LargeBufferPool<double>.GetSnapshot().SharedRents>start.SharedRents){cts.Cancel();break;}Thread.SpinWait(8);
                }});
                worker.IsBackground=true; worker.Start();Assert.True(ready.Wait(TimeSpan.FromSeconds(2)));
                var b=DslExecutionBudget.Create(Ample,16,cts.Token);
                try{DslV15AdvancedStatsMath.StatArchLm(x,16,ref b,ref arena);}
                catch(OperationCanceledException){witnessed=true;Assert.Equal(0,arena.Cursor);}
                finally{Volatile.Write(ref stop,true);Assert.True(worker.Join(3000));}
                var after=LargeBufferPool<double>.GetSnapshot();
                Assert.Equal(after.SharedRents-start.SharedRents,after.SharedReturns-start.SharedReturns);
                arena.RestoreCursor(0);
            }
            Assert.True(witnessed,"cancellation while ARCH rental live");_out.WriteLine("pre-cancel 5/5, live cancellation with balanced pool");
        }finally{arena.Dispose();}
    }
}

