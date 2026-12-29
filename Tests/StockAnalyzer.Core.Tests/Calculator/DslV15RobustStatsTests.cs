using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("LongRunningMeasurement")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class DslV15RobustStatsTests
{
    private readonly ITestOutputHelper log;
    public DslV15RobustStatsTests(ITestOutputHelper output)=>log=output;
    private static JsonDocument Golden()=>JsonDocument.Parse(File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(),
        "Tests","StockAnalyzer.Core.Tests","Calculator","Assets","DslV15Golden","d4_robust.json")));
    private static string Txt(JsonElement e)=>e.ValueKind==JsonValueKind.String?e.GetString()!:e.GetRawText();
    private static decimal D(JsonElement e)=>decimal.Parse(Txt(e),NumberStyles.Float,CultureInfo.InvariantCulture);
    private static BigInteger I(JsonElement e)=>BigInteger.Parse(Txt(e),CultureInfo.InvariantCulture);
    private static (BigInteger a,BigInteger d) Fr(JsonElement e)
    {var s=Txt(e).Split('/');return (BigInteger.Parse(s[0],CultureInfo.InvariantCulture),s.Length==1?1:BigInteger.Parse(s[1],CultureInfo.InvariantCulture));}
    private static decimal[] Arr(JsonElement a)=>a.EnumerateArray().Select(D).ToArray();
    private static double F(JsonElement e){var (a,d)=Fr(e);return (double)a/(double)d;}
    private static BigInteger Num(ReadOnlySpan<uint> v)
    {int n=(int)v[0];BigInteger a=0;for(int j=Math.Abs(n);j>0;j--)a=(a<<32)|v[j];return n<0?-a:a;}
    private static decimal[] Fit(JsonElement z,int start,DslV15AdvancedStatsMath.RobustAudit? obs,out MathErrorCode e,out int remaining,int seed=0)
    {
        var inputs=z.GetProperty("source_decimals");var xs=Arr(inputs.GetProperty("x"));var ys=Arr(inputs.GetProperty("y"));
        var x0=(decimal[])xs.Clone();var y0=(decimal[])ys.Clone();var b=DslExecutionBudget.Create(start);var ar=new DslArrayArena(4096);
        try
        {
            var r=DslV15AdvancedStatsMath.RobQuantileRegCore(ys,xs,ys.Length,inputs.GetProperty("cols").GetInt32(),D(inputs.GetProperty("tau")),ref b,ref ar,obs,seed);
            e=r.Error;remaining=b.RemainingOps;Assert.Equal(x0,xs);Assert.Equal(y0,ys);
            if(!r.IsOk){Assert.Equal(0,ar.Cursor);Assert.Equal(default,r.Value);return [];}
            Assert.Equal(r.Value.Length,ar.Cursor);return ar.GetSlice(r.Value).ToArray();
        }
        finally{ar.Dispose();}
    }
    private sealed class Trace(JsonElement z) : DslV15AdvancedStatsMath.RobustAudit
    {
        internal readonly List<long> Book=[];
        internal readonly System.Text.StringBuilder Raw=new();
        private readonly Dictionary<(int slot,int row),BigInteger> actual=[];
        private readonly Dictionary<int,int> directions=[];
        private readonly Dictionary<int,int> basis=[];
        private BigInteger delta,objective;
        internal readonly List<int> Reads=[];
        internal int Stages,Cells,Rcs,Pivots,CrtResidues,Lane,Physical,Logical;
        private int p=>z.GetProperty("source_decimals").GetProperty("cols").GetInt32()+1;
        internal override void Layout(int lane,int logical,int physical,int words,int bits)
        {
            Assert.Equal(z.GetProperty("B").GetInt32(),bits);
            Assert.Equal(z.GetProperty("lane").GetString(),lane switch{0=>"compact64",1=>"compact128",_=>"stream"});
            Lane=lane;Physical=physical;Logical=logical;Assert.True(logical<=24576&&physical<=32768);
        }
        internal override void Booking(string phase,long raw,int before,int after,bool ok)
        {Assert.True(ok);Assert.Equal(Math.Max(1,raw/32),before-after);Book.Add(raw);}
        internal override void Stage(int step,int k,ReadOnlySpan<uint> delta)
        {var b=z.GetProperty("stage_books")[step];Assert.Equal(b.GetProperty("k").GetInt32(),k);Assert.Equal(I(b.GetProperty("delta")),Num(delta));this.delta=Num(delta);objective=0;actual.Clear();basis.Clear();directions.Clear();Raw.Append($"\nS{step}: k={k} delta={this.delta}; ");Stages++;}
        internal override void Cell(int step,int slot,int dir,int row,int basic,ReadOnlySpan<uint> v)
        {
            var s=z.GetProperty("stages")[step];var b=z.GetProperty("stage_books")[step];Assert.Equal(b.GetProperty("basis")[row].GetInt32(),basic);
            var a=Num(v);actual[(slot,row)]=a;basis[row]=basic;if(slot>=0)directions[slot]=dir;
            Raw.Append($"{slot}:{row}:{basic}:{a} ");
            if(slot<0)
            {
                int n=z.GetProperty("source_decimals").GetProperty("rows").GetInt32();var (tn,td)=Fr(z.GetProperty("input").GetProperty("tau"));
                if(basic>=2*p)objective+=(basic<2*p+n?tn:td-tn)*a;
                if(row==n-1)
                {
                    var (yn,yd)=Fr(z.GetProperty("qy"));var (on,od)=Fr(s.GetProperty("orig_obj"));
                    Assert.Equal(on*td*delta*yd,objective*yn*od);Raw.Append($"loss={objective*yn}/{td*delta*yd} ");
                }
            }
            if(slot<0){Assert.True(a>=0);Assert.Equal(I(b.GetProperty("rhs")[row]),a);}
            else{Assert.Equal(s.GetProperty("nb")[slot].GetInt32(),dir);Assert.Equal(I(b.GetProperty("columns")[slot][row]),a);}Cells++;
        }
        internal override void Price(int step,int id,ReadOnlySpan<uint> rc)
        {
            var ex=z.GetProperty("stages")[step].GetProperty("integer_rc").EnumerateArray().Single(a=>a[0].GetInt32()==id);
            Assert.Equal(I(ex[1]),Num(rc));Raw.Append($"rc{id}:{Num(rc)} ");Rcs++;
        }
        internal override void Exchange(int step,int enter,int leave,int row)
        {
            var e=z.GetProperty("pivots")[step];Assert.Equal(e.GetProperty("enter").GetInt32(),enter);Assert.Equal(e.GetProperty("leave").GetInt32(),leave);Assert.Equal(e.GetProperty("row").GetInt32(),row);
            int n=z.GetProperty("source_decimals").GetProperty("rows").GetInt32();
            int mate=enter<p?enter+p:enter<2*p?enter-p:enter<2*p+n?enter+n:enter-n;
            var sel=directions.Single(z=>z.Value==enter||z.Value==mate);int sign=sel.Value==enter?1:-1;
            var (yn,yd)=Fr(z.GetProperty("qy"));var qj=enter<2*p?Fr(z.GetProperty("qj")[enter%p]):(BigInteger.One,BigInteger.One);
            int positive=0;
            for(int i=0;i<n;i++)
            {
                var v=actual[(sel.Key,i)]*sign;if(v<=0)continue;positive++;
                var rr=e.GetProperty("ratio_candidates").EnumerateArray().Single(j=>j[0].GetInt32()==basis[i]);
                var (num,den)=Fr(rr[1]);var nr=actual[(-1,i)]*yn*qj.Item2;var de=v*yd*qj.Item1;
                Assert.Equal(num*de,nr*den);if(i==row){var (sn,sd)=Fr(e.GetProperty("original_step"));Assert.Equal(sn*de,nr*sd);Raw.Append($"pivot {enter}>{leave} step={nr}/{de} ");}
            }
            Assert.Equal(e.GetProperty("ratio_candidates").GetArrayLength(),positive);Pivots++;
        }
        internal override void Crt(int step,int role,int basic,int h,int index,uint prime,uint residue)
        {
            Assert.Equal("stream",z.GetProperty("lane").GetString());int n=z.GetProperty("source_decimals").GetProperty("rows").GetInt32();
            string kind=(role<0?"rhs":"column:"+role)+(basic<2*p?":coef:"+basic%p:":residual:"+(basic-2*p)%n);
            var c=z.GetProperty("stream_determinants").EnumerateArray().Single(v=>v.GetProperty("stage").GetInt32()==step&&v.GetProperty("kind").GetString()==kind);
            Assert.Equal(c.GetProperty("h").GetInt32(),h);Assert.Equal(c.GetProperty("moduli")[index].GetUInt32(),prime);Assert.Equal(c.GetProperty("residues")[index].GetUInt32(),residue);CrtResidues++;
        }
        internal override void FinishRead(int basic,int order)=>Reads.Add(basic);
    }
    [Fact]
    public void SignedReducedDictionaryAllCellsBothOrientationsAndEveryPivotMatchFrozenOracle()
    {
        using var file=Golden();int nstage=0,ex=0,cr=0;
        foreach(var prop in file.RootElement.GetProperty("raw_cases").EnumerateObject())
        {
            var z=prop.Value;var tr=new Trace(z);int need=z.GetProperty("need").GetInt32();
            var output=Fit(z,need,tr,out var e,out int rem);
            Assert.True(e==MathErrorCode.None,$"{prop.Name} {e}, remaining={rem}");Assert.Equal(0,rem);
            var raw=z.GetProperty("raw").EnumerateArray().Select(a=>a.GetInt64()).ToArray();
            Assert.Equal(raw.Take(1).Concat(raw.Skip(4)),tr.Book);
            var beta=z.GetProperty("beta");
            for(int i=0;i<output.Length;i++)
            {
                var expected=F(beta[i]);double act=(double)output[i];
                Assert.True(Math.Abs(expected-act)<=Math.Max(1e-28,1e-12*Math.Abs(expected)),$"{prop.Name} beta{i} {expected:R} vs {act:R}");
            }
            Assert.Equal(z.GetProperty("exchange_count").GetInt32(),tr.Pivots);
            Assert.Equal(tr.Pivots+1,tr.Stages);
            Assert.Equal(z.GetProperty("final_rereads").EnumerateArray().Select(o=>o.GetProperty("basic_id").GetInt32()),tr.Reads);
            if(prop.Name=="wide4")Assert.Equal(28,tr.CrtResidues);
            ex+=tr.Pivots;nstage+=tr.Stages;cr+=tr.CrtResidues;log.WriteLine($"{prop.Name} actual cells(slot:row:basic:numerator), integer rc and original units:{tr.Raw}");
            log.WriteLine($"{prop.Name}: lane={tr.Lane} scratch={tr.Logical}/{tr.Physical} units={need} raw=[{string.Join(",",raw)}] stages={tr.Stages} cells={tr.Cells} rc={tr.Rcs} CRT residues={tr.CrtResidues}, rereads=[{string.Join(",",tr.Reads)}], beta=[{string.Join(",",output)}]");
        }
        Assert.Equal(60,nstage);Assert.Equal(43,ex);Assert.Equal(28,cr);
    }
    private sealed class Receipts: DslV15AdvancedStatsMath.RobustAudit
    {
        internal readonly List<(long raw,int before,int after,bool ok)> Books=[];
        internal int Reads;internal override void Booking(string phase,long raw,int before,int after,bool ok)=>Books.Add((raw,before,after,ok));
        internal override void FinishRead(int id,int k)=>Reads++;
    }
    [Fact]
    public void EachOf213ChargedPhasesExactAndOneShort()
    {
        using var file=Golden();int pairs=0;
        foreach(var prop in file.RootElement.GetProperty("raw_cases").EnumerateObject())
        {
            var z=prop.Value;var bounds=z.GetProperty("phase_boundaries");int last=bounds.GetArrayLength()-1;
            for(int i=0;i<=last;i++)
            {
                int n=bounds[i].GetProperty("start_exact_to_phase").GetInt32();var tr=new Receipts();
                var a=Fit(z,n,tr,out var e,out int rem);
                if(i==last){Assert.Equal(MathErrorCode.None,e);Assert.Equal(0,rem);}
                else{Assert.Equal(MathErrorCode.BudgetExceeded,e);Assert.Empty(a);Assert.Equal(-1,rem);}
                if(i==0||i>=4)Assert.Contains(tr.Books,item=>item.raw==bounds[i].GetProperty("selected_raw").GetInt64()&&item.ok&&item.after==0);
                tr=new Receipts();a=Fit(z,n-1,tr,out e,out rem);Assert.Empty(a);Assert.Equal(MathErrorCode.BudgetExceeded,e);Assert.Equal(-1,rem);Assert.Equal(0,tr.Reads);
                if(i==0||i>=4){var o=tr.Books[^1];Assert.False(o.ok);Assert.Equal(bounds[i].GetProperty("selected_raw").GetInt64(),o.raw);}
                pairs++;
            }
            foreach(int start in new[]{10000,500000})
            { var a=Fit(z,start,null,out var e,out int rem);int need=z.GetProperty("need").GetInt32();Assert.Equal(start<need?MathErrorCode.BudgetExceeded:MathErrorCode.None,e);Assert.Equal(start<need?-1:start-need,rem); }
        }
        Assert.Equal(213,pairs);log.WriteLine($"phase boundary pairs={pairs}");
    }
    private static MathResult<decimal> Scale(decimal[] x,bool qn,ref DslExecutionBudget b)
        =>qn?DslV15AdvancedStatsMath.RobScaleQn(x,ref b):DslV15AdvancedStatsMath.RobScaleSn(x,ref b);
    [Fact]
    public void QnAndSnIndependentFullRanksCorrectionTablesOutliersAndBudget()
    {
        using var g=Golden();
        foreach(var s in g.RootElement.GetProperty("scales").EnumerateArray())foreach(bool qn in new[]{true,false})
        {
            var x=Arr(s.GetProperty("x"));var old=(decimal[])x.Clone();int limit=int.MaxValue;
            var b=DslExecutionBudget.Create(limit);var r=Scale(x,qn,ref b);Assert.True(r.IsOk,$"{s.GetProperty("name")} {qn} {r.Error}");
            double target=F(s.GetProperty(qn?"qn":"sn"));
            Assert.True(Math.Abs((double)r.Value-target)<=Math.Max(1e-28,1e-12*Math.Abs(target)));
            int need=limit-b.RemainingOps;b=DslExecutionBudget.Create(need);Assert.True(Scale(x,qn,ref b).IsOk);Assert.Equal(0,b.RemainingOps);
            b=DslExecutionBudget.Create(need-1);Assert.Equal(MathErrorCode.BudgetExceeded,Scale(x,qn,ref b).Error);Assert.Equal(-1,b.RemainingOps);
            Assert.Equal(old,x);log.WriteLine($"{s.GetProperty("name")} {(qn?"Qn":"Sn")} raw={s.GetProperty(qn?"qn_raw":"sn_raw")} value={r.Value} cost={need}");
        }
    }
    [Fact]
    public void OriginalNumericQrHelperThresholdAndInitialOrLastPivotAreBinding()
    {
        var ar=new DslArrayArena(4096);
        try
        {
            using var file=Golden();
            foreach(var item in file.RootElement.GetProperty("narrowing_reference").EnumerateObject())
            {
                var d=item.Value;var b=DslExecutionBudget.Create(1000000);var y=Arr(d.GetProperty("input").GetProperty("y"));
                var r=DslV15AdvancedStatsMath.RobQuantileReg(y,[0,2,1],3,1,.5m,ref b,ref ar);
                Assert.Equal(d.GetProperty("helper_accepts").GetBoolean()?MathErrorCode.None:MathErrorCode.ArithmeticOverflow,r.Error);
                if(r.IsOk)
                {var bits=Convert.ToUInt64(d.GetProperty("bits").GetString(),16);var expected=DslElementaryMath.NarrowDouble(BitConverter.UInt64BitsToDouble(bits));Assert.Equal(expected.Value,ar.GetSlice(r.Value)[0]);ar.RestoreCursor(0);}
                Assert.Equal(0,ar.Cursor);
            }
            var bd=DslExecutionBudget.CreateDefault();var r0=DslV15AdvancedStatsMath.RobQuantileReg([1,-1,-1,1],[1000000,1000000,1000000,1000000],4,1,.5m,ref bd,ref ar);
            Assert.True(r0.IsOk);Assert.Equal(new decimal[]{0,0},ar.GetSlice(r0.Value).ToArray());ar.RestoreCursor(0);
            bd=DslExecutionBudget.CreateDefault();Assert.Equal(MathErrorCode.SingularMatrix,DslV15AdvancedStatsMath.RobQuantileReg([1,2,3],[-1e-14m,0,1e-14m],3,1,.5m,ref bd,ref ar).Error);
            var unique=file.RootElement.GetProperty("raw_cases").GetProperty("unique");
            var tr=new Receipts();Fit(unique,10000,tr,out var err,out _,254);Assert.Equal(MathErrorCode.None,err);
            tr=new Receipts();Fit(unique,10000,tr,out err,out _,255);Assert.Equal(MathErrorCode.ConvergenceFailure,err);Assert.Single(tr.Books.Where(t=>t.raw==unique.GetProperty("raw")[9].GetInt64()));
            bd=DslExecutionBudget.Create(1);Assert.Equal(MathErrorCode.ConvergenceFailure,DslV15AdvancedStatsMath.BrAdmit(32,0,ref bd));Assert.Equal(0,bd.RemainingOps);Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.BrAdmit(32,0,ref bd));Assert.Equal(-1,bd.RemainingOps);
        }
        finally{ar.Dispose();}
    }
    [Fact]
    public void ShapeCapBadTauArenaAndInputDomainsAreDistinct()
    {
        var ar=new DslArrayArena(4096,1);
        try
        {
            var b=DslExecutionBudget.CreateDefault();
            foreach(var shape in new[]{(-1m,1m),(2.5m,1m),(2m,0m),(3m,16m),(513m,1m),(34m,15.1m),(35m,15m)})
                Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.RobQuantileReg([],[],shape.Item1,shape.Item2,.5m,ref b,ref ar).Error);
            Assert.Equal(MathErrorCode.DimensionMismatch,DslV15AdvancedStatsMath.RobQuantileReg([1],[0,1,2],3,1,0,ref b,ref ar).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.RobQuantileReg([1,2],[0,1],2,1,.5m,ref b,ref ar).Error);
            foreach(decimal t in new[]{-1m,0m,1m,2m})Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.RobQuantileReg([1,2,3],[0,1,2],3,1,t,ref b,ref ar).Error);
            Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.RobQuantileReg([1,3,5],[0,1,2],3,1,.5m,ref b,ref ar).Error);Assert.Equal(0,ar.Cursor);
            foreach(int n in new[]{0,1,513})foreach(bool qn in new[]{true,false})Assert.Equal(MathErrorCode.DomainError,Scale(new decimal[n],qn,ref b).Error);
            foreach(bool qn in new[]{true,false})Assert.Equal(MathErrorCode.ArithmeticOverflow,Scale([decimal.MinValue,decimal.MaxValue],qn,ref b).Error);
        }
        finally{ar.Dispose();}
    }
    private sealed class Cancel(CancellationTokenSource c):DslV15AdvancedStatsMath.RobustAudit
    {
        internal override void Crt(int step,int role,int basic,int h,int i,uint prime,uint res){if(i==2)c.Cancel();}
    }
    [Fact]
    public void RepeatedAllLanesAllocateNothingAndPoolReturnsOnCancel()
    {
        using var g=Golden();var cases=g.RootElement.GetProperty("raw_cases");
        foreach(var name in new[]{"unique","near_ratio_below_double_ulp","wide_input","wide4"})
        {
            var a=cases.GetProperty(name).GetProperty("source_decimals");var x=Arr(a.GetProperty("x"));var y=Arr(a.GetProperty("y"));decimal t=D(a.GetProperty("tau"));int p=a.GetProperty("cols").GetInt32();
            var ar=new DslArrayArena(4096);try
            {
                var b=DslExecutionBudget.Create(500000);for(int z=0;z<4;z++){var q=DslV15AdvancedStatsMath.RobQuantileReg(y,x,y.Length,p,t,ref b,ref ar);Assert.True(q.IsOk);ar.RestoreCursor(0);}
                var s=LargeBufferPool<byte>.GetSnapshot();long g0=GC.GetAllocatedBytesForCurrentThread();
                for(int z=0;z<10;z++){b=DslExecutionBudget.Create(500000);var r=DslV15AdvancedStatsMath.RobQuantileReg(y,x,y.Length,p,t,ref b,ref ar);if(!r.IsOk)throw new Exception(r.Error.ToString());ar.RestoreCursor(0);}
                long bytes=GC.GetAllocatedBytesForCurrentThread()-g0;var f=LargeBufferPool<byte>.GetSnapshot();
                Assert.Equal(0,bytes);Assert.Equal(10,f.SharedRents-s.SharedRents);Assert.Equal(10,f.SharedReturns-s.SharedReturns);
                if(name=="wide4")
                {
                    using var c=new CancellationTokenSource();var observer=new Cancel(c);var before=LargeBufferPool<byte>.GetSnapshot();bool quit=false;b=DslExecutionBudget.Create(500000,16,c.Token);
                    try{DslV15AdvancedStatsMath.RobQuantileRegCore(y,x,y.Length,p,t,ref b,ref ar,observer,0);}catch(OperationCanceledException){quit=true;}
                    var after=LargeBufferPool<byte>.GetSnapshot();Assert.True(quit);Assert.Equal(0,ar.Cursor);Assert.Equal(1,after.SharedReturns-before.SharedReturns);
                    foreach(bool qn in new[]{true,false})
                    {quit=false;b=DslExecutionBudget.Create(500000,16,c.Token);try{Scale(y,qn,ref b);}catch(OperationCanceledException){quit=true;}Assert.True(quit);}
                }
                log.WriteLine($"{name}: allocation={bytes} B/10 calls, rent/return={f.SharedRents-s.SharedRents}/{f.SharedReturns-s.SharedReturns}");
            }finally{ar.Dispose();}
        }
        foreach(bool qn in new[]{true,false})
        {
            decimal[] x=[-2,2,8,0,1,52,-1,1,5,12,13,3,2];var b=DslExecutionBudget.Create(1000000);Assert.True(Scale(x,qn,ref b).IsOk);
            var s=LargeBufferPool<int>.GetSnapshot();long start=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<10;i++){b=DslExecutionBudget.Create(1000000);if(!Scale(x,qn,ref b).IsOk)throw new Exception();}
            long bytes=GC.GetAllocatedBytesForCurrentThread()-start;var end=LargeBufferPool<int>.GetSnapshot();Assert.Equal(0,bytes);Assert.Equal(10,end.SharedRents-s.SharedRents);Assert.Equal(10,end.SharedReturns-s.SharedReturns);
        }
    }

    private sealed class ScaleTrace(decimal[] input,JsonElement fixture,bool qn,CancellationTokenSource? cancel=null)
        :DslV15AdvancedStatsMath.RobustAudit
    {
        internal readonly List<long> Raw=[];
        internal int Inner,Pass,Chosen;
        internal override void Booking(string phase,long raw,int before,int after,bool ok){Raw.Add(raw);}
        internal override void Poll(string where){if(where=="scale-gap")cancel?.Cancel();}
        private static BigInteger Fixed(decimal a)
        {
            int[] bits=decimal.GetBits(a);BigInteger mag=(((BigInteger)(uint)bits[2]<<64)|((BigInteger)(uint)bits[1]<<32)|(uint)bits[0]);
            return (bits[3]<0?-mag:mag)*BigInteger.Pow(10,28-((bits[3]>>16)&255));
        }
        internal override void ScaleRank(string stage,int key,int low,int high,int a,int b)
        {
            var gap=Fixed(input[b])-Fixed(input[a]);Assert.True(gap>=0);
            if(stage=="Qn-pass"){Assert.Equal(fixture.GetProperty("qn_rank").GetInt32(),key);Assert.InRange(low,0,high);Pass++;return;}
            JsonElement v;
            if(stage=="Sn-inner"){v=fixture.GetProperty("sn_inner")[key];Assert.Equal(fixture.GetProperty("sn_inner_rank").GetInt32(),low);Inner++;}
            else {v=fixture.GetProperty(qn?"qn_raw":"sn_raw");Chosen++;}
            var (num,den)=Fr(v);Assert.Equal(num*BigInteger.Pow(10,28),gap*den);
        }
    }
    [Fact]
    public void EveryScalePhaseBoundaryAndInnerRankUsesActualLoop()
    {
        long[] bound=new long[513],weighted=new long[513];
        for(int n=1;n<=512;n++){int groups=(n+4)/5,discard=Math.Max(1,3*((groups-1)/2-1));bound[n]=n<=32?n*(n-1)/2+2*n+1:10*groups+2*n+bound[groups]+bound[n-discard];weighted[n]=bound[n]+2*n+weighted[n/2];Assert.Equal(weighted[n],DslV15AdvancedStatsMath.RobustQnWorkForTest(n));}
        using var g=Golden();int edges=0,inner=0,passes=0;
        foreach(var s in g.RootElement.GetProperty("scales").EnumerateArray())foreach(bool q in new[]{true,false})
        {
            var x=Arr(s.GetProperty("x"));var tr=new ScaleTrace(x,s,q);
            var b=DslExecutionBudget.Create(int.MaxValue);var r=DslV15AdvancedStatsMath.RobustScale(x,q,ref b,tr);Assert.True(r.IsOk);
            bool c=x.All(v=>v==x[0]);Assert.Equal(c?0:1,tr.Chosen);Assert.Equal(c||q?0:x.Length,tr.Inner);
            if(!c&&q)Assert.True(tr.Pass>=1);inner+=tr.Inner;passes+=tr.Pass;
            var costs=tr.Raw.ToArray();int total=0;
            for(int i=0;i<costs.Length;i++)
            {
                total+=Math.Max(1,(int)(costs[i]/32));var t=new Receipts();b=DslExecutionBudget.Create(total);
                var a=DslV15AdvancedStatsMath.RobustScale(x,q,ref b,t);
                Assert.Equal(0,t.Books[i].after);Assert.True(t.Books[i].ok);Assert.Equal(i==costs.Length-1,a.IsOk);
                t=new Receipts();b=DslExecutionBudget.Create(total-1);a=DslV15AdvancedStatsMath.RobustScale(x,q,ref b,t);
                Assert.Equal(MathErrorCode.BudgetExceeded,a.Error);Assert.Equal(i+1,t.Books.Count);Assert.False(t.Books[^1].ok);Assert.Equal(-1,b.RemainingOps);edges++;
            }
            if(!c)
            {
                using var cts=new CancellationTokenSource();tr=new ScaleTrace(x,s,q,cts);
                var snap=LargeBufferPool<int>.GetSnapshot();b=DslExecutionBudget.Create(int.MaxValue,16,cts.Token);bool quit=false;
                try{DslV15AdvancedStatsMath.RobustScale(x,q,ref b,tr);}catch(OperationCanceledException){quit=true;}
                Assert.True(quit);var end=LargeBufferPool<int>.GetSnapshot();Assert.Equal(1,end.SharedRents-snap.SharedRents);Assert.Equal(1,end.SharedReturns-snap.SharedReturns);
            }
        }
        log.WriteLine($"Qn/Sn actual phase pairs={edges}, Qn rank passes={passes}, Sn inner ranks={inner}, active cancellation returned pool.");
    }
    private sealed class Capacity(CancellationTokenSource c) : DslV15AdvancedStatsMath.RobustAudit
    {
        internal int Lane,Logical,Physical;
        internal override void Layout(int lane,int logical,int physical,int words,int bits){Lane=lane;Logical=logical;Physical=physical;c.Cancel();}
    }
    [Fact]
    public void ActualLargestTableBucketsAndEveryLegalShapeMatchReservation()
    {
        int shapes=0,m64=0,m128=0,ok=0;
        for(int c=1;c<=15;c++)for(int n=c+2;n*c<=512;n++)
        {
            shapes++;m64=Math.Max(m64,DslV15AdvancedStatsMath.RobustLogicalBytes(n,c+1,false));int w=DslV15AdvancedStatsMath.RobustLogicalBytes(n,c+1,true);
            if(w<=24576){ok++;m128=Math.Max(m128,w);}
        }
        Assert.Equal((1559,20388,1357,24560),(shapes,m64,ok,m128));
        foreach(var (n,c,expected) in new[]{(247,2,1),(512,1,2),(17,15,0)})
        {
            var x=new decimal[n*c];var y=new decimal[n];
            for(int i=0;i<n;i++)
            {
                y[i]=expected==0?1:i==0?1e-28m:i==1?(expected==1?1m:decimal.MaxValue):0;
                for(int j=0;j<c;j++)x[i*c+j]=expected==0?(i==j?1:0):j==0?i%7:i%11;
            }
            using var cts=new CancellationTokenSource();var probe=new Capacity(cts);var ar=new DslArrayArena(4096);
            var bs=LargeBufferPool<byte>.GetSnapshot();var ds=LargeBufferPool<double>.GetSnapshot();
            try
            {
                var b=DslExecutionBudget.Create(int.MaxValue,16,cts.Token);bool quit=false;
                try{DslV15AdvancedStatsMath.RobQuantileRegCore(y,x,n,c,.5m,ref b,ref ar,probe,0);}catch(OperationCanceledException){quit=true;}
                Assert.True(quit);Assert.Equal(expected,probe.Lane);Assert.Equal(0,ar.Cursor);
                if(expected!=0)Assert.Equal(expected==1?24560:20388,probe.Logical);
                Assert.InRange(probe.Physical,probe.Logical-768,32768);
            }finally{ar.Dispose();}
            var end=LargeBufferPool<byte>.GetSnapshot();var de=LargeBufferPool<double>.GetSnapshot();
            Assert.Equal(1,end.SharedRents-bs.SharedRents);Assert.Equal(1,end.SharedReturns-bs.SharedReturns);Assert.Equal(1,de.SharedRents-ds.SharedRents);Assert.Equal(1,de.SharedReturns-ds.SharedReturns);
            log.WriteLine($"n={n},c={c}: actual lane={probe.Lane}, logical cap including bookkeeping={probe.Logical}, pooled physical bytes={probe.Physical}, QR and solver rent/return each 1/1.");
        }
    }

    private sealed class Bits : DslV15AdvancedStatsMath.RobustAudit
    {
        internal readonly List<ulong> Values=[];
        internal override void NarrowBits(int coefficient,ulong bits)=>Values.Add(bits);
    }
    private static uint[] Words(BigInteger v)
    {
        uint[] a=new uint[140];bool neg=v<0;v=BigInteger.Abs(v);int count=0;
        while(v!=0){a[++count]=(uint)(v&uint.MaxValue);v>>=32;}a[0]=unchecked((uint)(neg?-count:count));return a;
    }
    [Fact]
    public void SingleIeeeRoundingStickyHalfUlpUnderflowOverflowAndNoPartialArena()
    {
        using var g=Golden();var ar=new DslArrayArena(4096);
        try
        {
            foreach(var item in g.RootElement.GetProperty("narrowing_reference").EnumerateObject())
            {
                var spec=item.Value;var a=Arr(spec.GetProperty("input").GetProperty("y"));var b=DslExecutionBudget.Create(int.MaxValue);var obs=new Bits();
                var result=DslV15AdvancedStatsMath.RobQuantileRegCore(a,[0,2,1],3,1,.5m,ref b,ref ar,obs,0);
                Assert.Equal(Convert.ToUInt64(spec.GetProperty("bits").GetString(),16),obs.Values[0]);
                Assert.Equal(spec.GetProperty("helper_accepts").GetBoolean()?MathErrorCode.None:MathErrorCode.ArithmeticOverflow,result.Error);
                ar.RestoreCursor(0);
            }
            foreach(var (v,den,expected,err) in new (BigInteger,BigInteger,ulong,MathErrorCode)[]{
                (1,BigInteger.One<<1074,1,MathErrorCode.None),(1,BigInteger.One<<1075,0,MathErrorCode.None),
                (3,BigInteger.One<<1075,2,MathErrorCode.None),(-1,BigInteger.One<<1076,1UL<<63,MathErrorCode.None),(BigInteger.One<<1024,1,0x7ff0000000000000UL,MathErrorCode.NonFiniteResult),
                (BigInteger.Pow(10,28),1,BitConverter.DoubleToUInt64Bits(1e28),MathErrorCode.ArithmeticOverflow),
                ((BigInteger.One<<53)+1,BigInteger.One<<53,0x3ff0000000000000UL,MathErrorCode.None),
                ((BigInteger.One<<53)+3,BigInteger.One<<53,0x3ff0000000000002UL,MathErrorCode.None)})
            {
                var bs=DslExecutionBudget.CreateDefault();var obs=new Bits();var r=DslV15AdvancedStatsMath.BrNarrow(Words(v),Words(den),new uint[140],0,0,ref bs,obs);
                Assert.Equal(err,r.Error);Assert.Equal(expected,Assert.Single(obs.Values));
            }
            var bb=DslExecutionBudget.Create(int.MaxValue);var sink=new Bits();var res=DslV15AdvancedStatsMath.RobQuantileRegCore([0,1e28m,2e28m],[0,1,2],3,1,.5m,ref bb,ref ar,sink,0);
            Assert.Equal(MathErrorCode.ArithmeticOverflow,res.Error);Assert.Equal(2,sink.Values.Count);Assert.Equal(0,ar.Cursor);
        }finally{ar.Dispose();}
    }
    private sealed class PrimeTrace : DslV15AdvancedStatsMath.RobustAudit
    {
        internal int MaxOrder,ZeroThenNonzero;
        private bool firstZero;
        internal override void Crt(int step,int role,int basic,int h,int index,uint prime,uint residue)
        {
            MaxOrder=Math.Max(MaxOrder,h);if(index==0)firstZero=residue==0;
            else if(firstZero&&residue!=0){ZeroThenNonzero++;firstZero=false;}
        }
    }
    [Fact]
    public void HigherDegreeActualStreamDoesNotConfuseModularAndTrueZero()
    {
        const decimal f=1073741789m,t=1e-28m;
        decimal[] x=[0,0,0,0, 1,0,0,0, 0,f,0,0, 0,0,1,0, 0,0,0,1, t,0,0,0, 1,f,1,1];
        decimal[] y=new decimal[7];for(int i=0;i<7;i++)y[i]=1+2*x[4*i]+3*x[4*i+1]+4*x[4*i+2]+5*x[4*i+3];
        var ar=new DslArrayArena(4096);try
        {
            var b=DslExecutionBudget.Create(int.MaxValue);var tr=new PrimeTrace();
            var r=DslV15AdvancedStatsMath.RobQuantileRegCore(y,x,7,4,.5m,ref b,ref ar,tr,0);
            Assert.True(r.IsOk,$"fit {r.Error}");Assert.Equal(new decimal[]{1,2,3,4,5},ar.GetSlice(r.Value).ToArray());
            Assert.True(tr.MaxOrder>=5);Assert.True(tr.ZeroThenNonzero>0);log.WriteLine($"actual highest-order={tr.MaxOrder}; first-prime zero/later nonzero={tr.ZeroThenNonzero}; total cost={int.MaxValue-b.RemainingOps}.");
        }finally{ar.Dispose();}
    }

    private sealed class QrRead : DslV15AdvancedStatsMath.RobustAudit
    {
        internal double[] Diag=[];
        internal readonly List<(int,int)> Swaps=[];
        internal override void Qr(int p,ReadOnlySpan<double> a,int before,int after,MathErrorCode code)
        {Diag=new double[p];for(int j=0;j<p;j++)Diag[j]=Math.Abs(a[j*p+j]);}
        internal override void Exchange(int step,int enter,int leave,int row)=>Swaps.Add((enter,leave));
    }
    [Fact]
    public void ActualQrDiagonalsNonDecadeUnitChangeAndEncodedMantissaClass()
    {
        var ar=new DslArrayArena(4096);
        try
        {
            using var gg=Golden();
            var b=DslExecutionBudget.CreateDefault();var read=new QrRead();
            var r=DslV15AdvancedStatsMath.RobQuantileRegCore([1,-1,-1,1],[1000000,1000000,1000000,1000000],4,1,.5m,ref b,ref ar,read,0);
            Assert.True(r.IsOk);Assert.Equal(new[]{2d,4.0327450436746636e-10},read.Diag);Assert.Empty(read.Swaps);ar.RestoreCursor(0);
            log.WriteLine($"original QR: Rjj=[{read.Diag[0]:R},{read.Diag[1]:R}], cutoff={read.Diag.Max()*DslTolerance.MinTol:R}, initial optimum.");
            b=DslExecutionBudget.CreateDefault();read=new QrRead();
            r=DslV15AdvancedStatsMath.RobQuantileRegCore([6.25m,31.25m,18.75m],[0,25,12.5m],3,1,.5m,ref b,ref ar,read,0);
            Assert.True(r.IsOk);Assert.Equal(new decimal[]{6.25m,1m},ar.GetSlice(r.Value).ToArray());Assert.Equal(new[]{(0,4),(1,5)},read.Swaps);ar.RestoreCursor(0);
            b=DslExecutionBudget.CreateDefault();
            decimal[] y=[1.0000000000000000000000000000m,5.0000000000000000000000000000m,3.0000000000000000000000000000m];
            r=DslV15AdvancedStatsMath.RobQuantileReg(y,[0,2,1],3,1,.5m,ref b,ref ar);
            Assert.True(r.IsOk);Assert.Equal(new decimal[]{1,2},ar.GetSlice(r.Value).ToArray());Assert.Equal(842+18,10000-b.RemainingOps);
            log.WriteLine("external H=25/4,K=25/2: same 0>4,1>5 and coefficients 6.25,1. Three encoded 28-place integer responses add 18 units; numerical output unchanged.");
        }finally{ar.Dispose();}
    }

    private sealed class PriceWitness : DslV15AdvancedStatsMath.RobustAudit
    {
        internal long InitialRaw;
        internal int Lane,Cells,Stages,Pivots,Slots;
        internal override void Layout(int lane,int logical,int physical,int words,int bits)=>Lane=lane;
        internal override void Booking(string phase,long raw,int before,int after,bool ok)
        {if(phase=="price"){Assert.True(ok);InitialRaw=raw;}}
        internal override void Stage(int step,int k,ReadOnlySpan<uint> d)=>Stages++;
        internal override void Cell(int step,int slot,int dir,int row,int basic,ReadOnlySpan<uint> v)=>Cells++;
        internal override void Price(int step,int id,ReadOnlySpan<uint> rc)=>Slots++;
        internal override void Exchange(int step,int enter,int leave,int row)=>Pivots++;
    }
    [Fact]
    public void AuditCounterexampleRetainsPriceRawAndUsesRowWiseBound()
    {
        // Ordinary (no observer) source count: per-cell multiply/add, two
        // sign tests, loop comparison/increment <=6; per-row <=8; per-dir
        // signed-pair pricing <=19; all phase setup and terminal guards <=16.
        int shapes=0;for(int c=1;c<=15;c++)for(int n=c+2;n*c<=512;n++)
        {
            int p=c+1;long actualUpper=6L*n*p+8*n+19*p+16;
            long frozen=8L*n*p+18*p+6*n+16;Assert.True(actualUpper<=frozen);shapes++;
        }
        Assert.Equal(1559,shapes);
        var x=new decimal[400];var y=new decimal[100];for(int i=0;i<4;i++)x[4*i+i]=1;
        var ar=new DslArrayArena(4096);try
        {
            var b=DslExecutionBudget.Create(500000);var w=new PriceWitness();
            var fit=DslV15AdvancedStatsMath.RobQuantileRegCore(y,x,100,4,.5m,ref b,ref ar,w,0);
            Assert.True(fit.IsOk);Assert.Equal(new decimal[5],ar.GetSlice(fit.Value).ToArray());
            Assert.Equal(0,w.Lane);Assert.Equal(4706,w.InitialRaw);Assert.Equal(55,w.Pivots);
            Assert.Equal(56,w.Stages);Assert.Equal(56*100*6,w.Cells);Assert.Equal(56*10,w.Slots);
            Assert.Equal(48950,500000-b.RemainingOps);
            log.WriteLine($"actual n100,c4 lane0, 55 exchanges, initial price raw {w.InitialRaw}, row-wise ordinary raw upper 3911, total {500000-b.RemainingOps}; source bound fits all {shapes} shapes.");
        }finally{ar.Dispose();}
    }
    [Fact]
    public void BothCompactExchangeRepresentationsRefuseBrokenDivisibilityAndDenominator()
    {
        var b=DslExecutionBudget.CreateDefault();
        foreach(bool wide in new[]{false,true})
        {
            Assert.Equal(MathErrorCode.None,DslV15AdvancedStatsMath.BrFoldProbe(wide,8,3,3,4,3,ref b,out var value));Assert.Equal((Int128)4,value);
            foreach(var z in new[]{(9,3,2,4,3),(9,3,2,4,0),(9,3,2,4,-3),(9,0,2,4,3),(9,-3,2,4,3)})
            {
                Assert.Equal(MathErrorCode.ConvergenceFailure,DslV15AdvancedStatsMath.BrFoldProbe(wide,z.Item1,z.Item2,z.Item3,z.Item4,z.Item5,ref b,out value));
                Assert.Equal((Int128)0,value);
            }
        }
        Int128 q=(Int128)1<<90;
        Assert.Equal(MathErrorCode.None,DslV15AdvancedStatsMath.BrFoldProbe(true,q,q,0,0,q,ref b,out var v));Assert.Equal(q,v);
        Assert.Equal(MathErrorCode.ConvergenceFailure,DslV15AdvancedStatsMath.BrFoldProbe(true,q,q,1,1,q,ref b,out v));Assert.Equal((Int128)0,v);
        log.WriteLine("Both signed compact paths exact remainder guard: admitted exact quotient, non-exact/zero-negative denominator/zero-negative pivot -> ConvergenceFailure; 128-bit high product verified.");
    }
    [Fact]
    public void DirtyReusedWorkBlocksDoNotChangeAnyLaneOrScale()
    {
        using var g=Golden();
        foreach(string name in new[]{"unique","near_ratio_below_double_ulp","wide_input","wide4"})
        {
            var z=g.RootElement.GetProperty("raw_cases").GetProperty(name);
            var expect=Fit(z,500000,null,out var err,out _);Assert.Equal(MathErrorCode.None,err);
            var a=z.GetProperty("source_decimals");int n=a.GetProperty("rows").GetInt32(),p=a.GetProperty("cols").GetInt32()+1;
            var poisoned=LargeBufferPool<byte>.Rent(DslV15AdvancedStatsMath.RobustLogicalBytes(n,p,name=="near_ratio_below_double_ulp")-768);
            poisoned.AsSpan().Fill(0xa5);LargeBufferPool<byte>.Return(poisoned,clearArray:false);
            var qr=LargeBufferPool<double>.Rent(n*p);qr.AsSpan().Fill(double.NaN);LargeBufferPool<double>.Return(qr,clearArray:false);
            var actual=Fit(z,500000,null,out err,out _);Assert.Equal(MathErrorCode.None,err);Assert.Equal(expect,actual);
            var back=LargeBufferPool<byte>.Rent(poisoned.Length);try{Assert.Same(poisoned,back);}finally{LargeBufferPool<byte>.Return(back,clearArray:false);}
        }
        foreach(bool qn in new[]{true,false})
        {
            decimal[] x=[-1,2,1,3,17,2,2,4,5,6];var b=DslExecutionBudget.Create(int.MaxValue);
            var expected=Scale(x,qn,ref b).Value;var poison=LargeBufferPool<int>.Rent(x.Length*(qn?4:2));
            poison.AsSpan().Fill(unchecked((int)0xdeadbeef));LargeBufferPool<int>.Return(poison,clearArray:false);
            b=DslExecutionBudget.Create(int.MaxValue);Assert.Equal(expected,Scale(x,qn,ref b).Value);
            var back=LargeBufferPool<int>.Rent(poison.Length);try{Assert.Same(poison,back);}finally{LargeBufferPool<int>.Return(back,clearArray:false);}
        }
    }
}

