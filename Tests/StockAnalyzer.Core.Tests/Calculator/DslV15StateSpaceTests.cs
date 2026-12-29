using System;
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
public sealed class DslV15StateSpaceTests
{
    private readonly ITestOutputHelper _out;
    public DslV15StateSpaceTests(ITestOutputHelper output) => _out = output;
    private static JsonDocument Golden() => JsonDocument.Parse(File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(),
        "Tests", "StockAnalyzer.Core.Tests", "Calculator", "Assets", "DslV15Golden", "d3_statespace.json")));
    private static decimal Dec(JsonElement e) => decimal.Parse(e.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
    private static decimal[] Arr(JsonElement e, string field) => e.GetProperty(field).EnumerateArray().Select(Dec).ToArray();
    private static double[] Dbl(JsonElement e, string field) => e.GetProperty(field).EnumerateArray()
        .Select(x => double.Parse(x.GetString()!, CultureInfo.InvariantCulture)).ToArray();
    private static void Close(double e, double a) => Assert.True(Math.Abs(e - a) <= Math.Max(1e-8, 1e-6 * Math.Abs(e)),
        $"Expected {e:G17}, actual {a:G17}");
    private static readonly decimal[] One = { 1 }, Zero = { 0 };
    private static int U(long raw) => (int)Math.Max(1, raw / 32);
    private static int SmCost(int t) => U(25L*t) + (t>1 ? U(13)+U(23L*(t-1)) : 0) + U(8L*t);
    private static MathResult<decimal> L(decimal[] y, decimal m, decimal[] f, decimal[] h, decimal[] q, decimal r,
        int ops = 100_000)
    {
        var b = DslExecutionBudget.Create(ops);
        return DslV15AdvancedStatsMath.SsmKfLoglik(y,m,f,h,q,r,ref b);
    }

    [Fact]
    public void OfflineSmootherMatchesJointGaussianOracleAndTimeOrigin()
    {
        using var g=Golden(); var arena=new DslArrayArena(4096);
        decimal[] basePath=Array.Empty<decimal>();
        try
        {
            foreach(var ex in g.RootElement.GetProperty("smooth").EnumerateArray().Concat(g.RootElement.GetProperty("guardRetry1").EnumerateArray()))
            {
                string name=ex.GetProperty("name").GetString()!;
                decimal[] y=Arr(ex,"y"), copy=(decimal[])y.Clone();
                var expected=Dbl(ex,"s"); var b=DslExecutionBudget.CreateDefault();
                var value=DslV15AdvancedStatsMath.SsmKalman1DSmooth(y,Dec(ex.GetProperty("q")),Dec(ex.GetProperty("r")),
                    Dec(ex.GetProperty("initX")),Dec(ex.GetProperty("initP")),ref b,ref arena);
                Assert.True(value.IsOk,$"{name}: {value.Error}");
                var actual=arena.GetSlice(value.Value).ToArray();
                Assert.Equal(expected.Length,actual.Length); Assert.Equal(copy,y);
                for(int t=0;t<actual.Length;t++)
                {
                    Assert.True(expected[t]!=0 || Dec(ex.GetProperty("q"))!=0 || actual[t]==0m,
                        $"{name}: strict guard at t={t} expected zero, actual={actual[t]}");
                    Close(expected[t],(double)actual[t]);
                }
                _out.WriteLine($"{name} t={actual.Length} used={10000-b.RemainingOps} maxAbs={actual.Select((x,i)=>Math.Abs((double)x-expected[i])).Max():G17} s={string.Join(",",actual)}");
                Assert.Equal(SmCost(y.Length),10000-b.RemainingOps);
                if(name=="prior_at_zero") Assert.Equal(1m,actual[0]);
                if(name=="base_future") basePath=actual;
                if(name=="perturbed_future") { Assert.NotEmpty(basePath); Assert.NotEqual(basePath[0],actual[0]); }
                arena.RestoreCursor(0);
            }
        }
        finally { arena.Dispose(); }
    }

    [Fact]
    public void EveryCausalPrefixMatchesJointGaussianCholesky()
    {
        using var g=Golden(); decimal[] earlier=Array.Empty<decimal>();
        foreach(var ex in g.RootElement.GetProperty("likelihood").EnumerateArray())
        {
            string name=ex.GetProperty("name").GetString()!;
            decimal[] y=Arr(ex,"y"),f=Arr(ex,"f"),h=Arr(ex,"h"),q=Arr(ex,"q");
            decimal[][] copies=new[]{y,f,h,q}.Select(z=>(decimal[])z.Clone()).ToArray();
            int m=ex.GetProperty("m").GetInt32(); decimal r=Dec(ex.GetProperty("r"));
            var expected=Dbl(ex,"prefix"); var actual=new decimal[y.Length]; double max=0;
            for(int t=0;t<y.Length;t++)
            {
                var b=DslExecutionBudget.Create(100_000);
                var z=DslV15AdvancedStatsMath.SsmKfLoglik(y.AsSpan(0,t+1),m,f,h,q,r,ref b);
                Assert.True(z.IsOk,$"{name} t={t} {z.Error}");
                actual[t]=z.Value; Close(expected[t],(double)z.Value); max=Math.Max(max,Math.Abs((double)z.Value-expected[t]));
            }
            // Recover the last innovation and variance without exposing internal state:
            // the final density is a quadratic in the final observation; earlier densities are fixed.
            var oracleS=Dbl(ex,"S"); var oracleV=Dbl(ex,"v");
            foreach(int t in new[]{0,y.Length/2,y.Length-1}.Distinct())
            {
                decimal[] probe=y[..(t+1)];
                probe[t]+=1;
                var plus=L(probe,m,f,h,q,r); probe[t]-=2; var minus=L(probe,m,f,h,q,r);
                Assert.True(plus.IsOk && minus.IsOk);
                decimal curvature=plus.Value+minus.Value-2*actual[t];
                decimal observedS=-1m/curvature, observedV=-(plus.Value-minus.Value)*observedS/2;
                Close(oracleS[t],(double)observedS); Close(oracleV[t],(double)observedV);
                _out.WriteLine($"{name} t={t} innovation={observedV} expected={oracleV[t]:G17} variance={observedS} expected={oracleS[t]:G17}");
            }
            _out.WriteLine($"{name} T={y.Length} maxAbs={max:G17} ll={string.Join(",",actual)}");
            if(name=="base") earlier=actual;
            if(name=="perturb") { Assert.NotEmpty(earlier); Assert.Equal(earlier[..^1],actual[..^1]); Assert.NotEqual(earlier[^1],actual[^1]); }
            if(name=="posterior_minus_one") Close(-Math.Log(10*Math.PI)/2,(double)actual[0]);
            if(name=="maximum") Assert.Equal(MathErrorCode.BudgetExceeded,L(y,m,f,h,q,r,10_000).Error);
            for(int i=0;i<4;i++) Assert.Equal(copies[i],new[]{y,f,h,q}[i]);
        }
    }

    [Fact]
    public void ExactShiftedPsdAgainstIndependentFractionMinorsAndNoProjection()
    {
        using var g=Golden(); int cases=0;
        foreach(var ex in g.RootElement.GetProperty("psd").EnumerateArray())
        {
            int m=ex.GetProperty("m").GetInt32(); decimal[] q=Arr(ex,"q");
            var now=L(Zero,m,new decimal[m*m],new decimal[m],q,1);
            var expected=ex.GetProperty("accept").GetBoolean()?MathErrorCode.None:MathErrorCode.DomainError;
            Assert.True(expected==now.Error,$"{ex.GetProperty("name")} expected {expected}, actual {now.Error}");
            cases++;
        }
        decimal[] qTol={1,0,0,-0.0000000001m}, observer={0,1};
        var actual=L(Zero,2,new decimal[4],observer,qTol,0.0000000002m);
        Assert.True(actual.IsOk); Close(-Math.Log(2*Math.PI*1e-10)/2,(double)actual.Value);
        Assert.Equal(MathErrorCode.DomainError,L(Zero,2,new decimal[4],observer,qTol,0.0000000001m).Error);
        Assert.Equal(MathErrorCode.DomainError,L(Zero,2,new decimal[4],observer,qTol,0.00000000001m).Error);
        _out.WriteLine($"exact PSD oracle cases={cases}, no-projection result={actual.Value}");
    }

    [Fact]
    public void ValidationOrderExtremaAndAtomicArenaFailures()
    {
        var arena=new DslArrayArena(4096);
        try
        {
            foreach(decimal m in new[]{-1m,0m,1.5m,5m,decimal.MaxValue})
                Assert.Equal(MathErrorCode.DomainError,L(Zero,m,Array.Empty<decimal>(),One,Zero,-1).Error);
            foreach(int len in new[]{2,17})
                Assert.Equal(MathErrorCode.DimensionMismatch,L(Zero,1,new decimal[len],One,Zero,0).Error);
            Assert.Equal(MathErrorCode.DimensionMismatch,L(Array.Empty<decimal>(),2,new decimal[4],One,Zero,-1).Error);
            Assert.Equal(MathErrorCode.DomainError,L(Array.Empty<decimal>(),1,One,One,Zero,1).Error);
            Assert.Equal(MathErrorCode.DomainError,L(new decimal[251],1,One,One,Zero,1).Error);
            Assert.Equal(MathErrorCode.DomainError,L(Zero,1,new decimal[513],One,Zero,1).Error);
            Assert.Equal(MathErrorCode.DomainError,L(Zero,1,One,One,Zero,0).Error);
            Assert.Equal(MathErrorCode.DomainError,L(Zero,2,new decimal[4],new decimal[2],new[]{1m,2,3,1},1).Error);
            Assert.Equal(MathErrorCode.ArithmeticOverflow,L(new[]{decimal.MaxValue},1,Zero,Zero,Zero,1).Error);
            Assert.Equal(MathErrorCode.NonFiniteResult,L(new decimal[12],1,new[]{decimal.MaxValue},Zero,One,1).Error);
            Assert.True(L(new decimal[250],1,One,One,Zero,1).IsOk);
            foreach(var c in new[]{(0,0m,1m,1m),(513,0m,1m,1m),(1,-1m,1m,1m),(1,0m,0m,1m),(1,0m,1m,0m)})
            {
                var b=DslExecutionBudget.CreateDefault();
                Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.SsmKalman1DSmooth(new decimal[c.Item1],
                    c.Item2,c.Item3,0,c.Item4,ref b,ref arena).Error);
            }
            var cap=DslExecutionBudget.CreateDefault();
            var bad=DslV15AdvancedStatsMath.SsmKalman1DSmooth(new[]{decimal.MaxValue},1,1,decimal.MaxValue,1,ref cap,ref arena);
            Assert.Equal(MathErrorCode.ArithmeticOverflow,bad.Error); Assert.Equal(0,arena.Cursor);
            for(int i=0;i<8;i++) Assert.True(arena.TryAllocate(512,out _,out _));
            cap=DslExecutionBudget.CreateDefault();
            var refused=DslV15AdvancedStatsMath.SsmKalman1DSmooth(One,0,1,0,1,ref cap,ref arena);
            Assert.Equal(MathErrorCode.BudgetExceeded,refused.Error); Assert.Equal(4096,arena.Cursor); Assert.Equal(0,refused.Value.Length);
            var narrow=new DslArrayArena(4096,1);
            try { Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.SsmKalman1DSmooth(new decimal[2],0,1,0,1,ref cap,ref narrow).Error); }
            finally { narrow.Dispose(); }
        }
        finally { arena.Dispose(); }
    }

    [Fact]
    public void ExactBudgetAndOneShortIncludeCertificateAndEveryChargedPhase()
    {
        int m=2, t=4, h=3, masks=4;
        decimal[] y=new decimal[t], f={1,0,0,1}, obs={1,0}, q={1,0,0,1};
        int minor(int k,int fac)=>U(32+12*k+fac*(12+60*k+80*k*(k-1)+8*(k-1))+8*k+2);
        int common=U(2*m*m+56+96)+U(32+4*m*m+3*m+2)+U(t*(16*m*m*m+30*m*m+20*m+32+22))+U(7);
        int expected=common+U(3*m*m+m+1)+U(3*m+4+3)+U(4*m+2)+U(2*m*m+(h+1)*(29*32+10)+36*h)
            +U(8*masks*(m+3)+16)+minor(1,1)+minor(2,2);
        foreach(var c in new[]{(q,expected),(new decimal[4],common)})
        {
            var b=DslExecutionBudget.Create(c.Item2);
            var z=DslV15AdvancedStatsMath.SsmKfLoglik(y,m,f,obs,c.Item1,1,ref b);
            Assert.True(z.IsOk,$"{z.Error}, remaining={b.RemainingOps}, expected={c.Item2}");
            Assert.Equal(0,b.RemainingOps);
            Assert.Equal(MathErrorCode.BudgetExceeded,L(y,m,f,obs,c.Item1,1,c.Item2-1).Error);
            _out.WriteLine($"m=2 T=4 psd={c.Item1[0]} exact={c.Item2} LL={z.Value} short=BudgetExceeded");
        }
        var arena=new DslArrayArena(4096);
        try
        {
            foreach(int size in new[]{1,64,65,512})
            {
                var data=new decimal[size]; int want=SmCost(size);
                foreach(int available in new[]{want,want-1})
                {
                    var b=DslExecutionBudget.Create(available);
                    var z=DslV15AdvancedStatsMath.SsmKalman1DSmooth(data,0,1,0,1,ref b,ref arena);
                    Assert.Equal(available==want?MathErrorCode.None:MathErrorCode.BudgetExceeded,z.Error);
                    Assert.Equal(available==want?size:0,arena.Cursor); arena.RestoreCursor(0);
                }
            }
        }
        finally { arena.Dispose(); }
    }

    [Fact]
    public void PoolLifetimeAndZeroAllocationOnMultipleWarmWindows()
    {
        decimal[] y=new decimal[512], f={1,0,0,1},h={0,1},q={1,0,0,-0.0000000001m};
        var arena=new DslArrayArena(4096);
        try
        {
            var contamination=LargeBufferPool<double>.Rent(2048); Assert.Equal(2048,contamination.Length);
            Array.Fill(contamination,double.NaN); LargeBufferPool<double>.Return(contamination,false);
            bool ok=true;
            for(int i=0;i<24;i++)
            {
                var b=DslExecutionBudget.CreateDefault();
                var v=DslV15AdvancedStatsMath.SsmKalman1DSmooth(y,0,1,0,1,ref b,ref arena);
                ok &= v.IsOk && arena.GetSlice(v.Value)[^1]==0; arena.RestoreCursor(0);
                ok &= L(Zero,2,f,h,q,2).IsOk;
            }
            int windows=0, good=0; long min=long.MaxValue;
            var before=LargeBufferPool<double>.GetSnapshot();
            for(;windows<20 && good<5;windows++)
            {
                int gc=GC.CollectionCount(0); long start=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<48;i++)
                {
                    var b=DslExecutionBudget.CreateDefault();
                    var z=DslV15AdvancedStatsMath.SsmKalman1DSmooth(y,0,1,0,1,ref b,ref arena);
                    ok &= z.IsOk && arena.GetSlice(z.Value)[^1]==0; arena.RestoreCursor(0);
                    b=DslExecutionBudget.Create(SmCost(512)-1);
                    ok &= DslV15AdvancedStatsMath.SsmKalman1DSmooth(y,0,1,0,1,ref b,ref arena).Error==MathErrorCode.BudgetExceeded;
                    ok &= L(Zero,2,f,h,q,2).IsOk;
                }
                long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
                if(GC.CollectionCount(0)==gc) { good++; min=Math.Min(min,allocated); }
                _out.WriteLine($"window {windows}: delta={allocated} B");
            }
            var after=LargeBufferPool<double>.GetSnapshot();
            Assert.True(ok); Assert.True(good>=2 && min==0,$"min={min} accepted={good}");
            Assert.Equal(2L*48*windows,after.SharedRents-before.SharedRents);
            Assert.Equal(after.SharedRents-before.SharedRents,after.SharedReturns-before.SharedReturns);
            _out.WriteLine($"pool={after.SharedRents-before.SharedRents}/{after.SharedReturns-before.SharedReturns}, windows={windows}, min={min}");
        }
        finally { arena.Dispose(); }
    }

    [Fact]
    public void CancellationAtEntryAndAfterChargingBothKernels()
    {
        var arena=new DslArrayArena(4096); decimal[] y=new decimal[512], f=new decimal[16], h=new decimal[4], q=new decimal[16];
        for(int i=0;i<4;i++) { f[5*i]=0.8m; q[5*i]=1; h[i]=1; }
        try
        {
            var b=DslExecutionBudget.Create(100000,16,new CancellationToken(true));
            try { DslV15AdvancedStatsMath.SsmKalman1DSmooth(y,0,1,0,1,ref b,ref arena); Assert.Fail("entry"); }
            catch(OperationCanceledException) { Assert.Equal(100000,b.RemainingOps); }
            try { DslV15AdvancedStatsMath.SsmKfLoglik(y,4,f,h,q,1,ref b); Assert.Fail("entry"); }
            catch(OperationCanceledException) { Assert.Equal(100000,b.RemainingOps); }
            foreach(bool smooth in new[]{true,false})
            {
                bool active=false;
                var snap=LargeBufferPool<double>.GetSnapshot();
                for(int run=0;run<80 && !active;run++)
                {
                    using var cts=new CancellationTokenSource(); cts.CancelAfter(1);
                    for(int call=0;call<1000;call++)
                    {
                        b=DslExecutionBudget.Create(100000,16,cts.Token);
                        try
                        {
                            if(smooth)
                            {
                                var z=DslV15AdvancedStatsMath.SsmKalman1DSmooth(y,0,1,0,1,ref b,ref arena);
                                Assert.True(z.IsOk); arena.RestoreCursor(0);
                            }
                            else Assert.True(DslV15AdvancedStatsMath.SsmKfLoglik(y.AsSpan(0,250),4,f,h,q,1,ref b).IsOk);
                        }
                        catch(OperationCanceledException)
                        {
                            active=b.RemainingOps<100000;
                            if(active) _out.WriteLine($"active {(smooth?"smooth":"likelihood")} units reserved={100000-b.RemainingOps}");
                            break;
                        }
                    }
                }
                var end=LargeBufferPool<double>.GetSnapshot();
                Assert.True(active); Assert.Equal(0,arena.Cursor);
                Assert.Equal(end.SharedRents-snap.SharedRents,end.SharedReturns-snap.SharedReturns);
            }
        }
        finally { arena.Dispose(); }
    }
}
