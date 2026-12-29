using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Calculator;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("LongRunningMeasurement")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class DslV15TimeSeriesVarTests
{
    private readonly ITestOutputHelper _out;
    public DslV15TimeSeriesVarTests(ITestOutputHelper output)=>_out=output;

    private static JsonDocument Golden()=>JsonDocument.Parse(File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(),
        "Tests","StockAnalyzer.Core.Tests","Calculator","Assets","DslV15Golden","d2_timeseries.json")));
    private static decimal Dec(JsonElement e)=>decimal.Parse(e.GetString()!,NumberStyles.Float,CultureInfo.InvariantCulture);
    private static decimal[] ArrayOf(JsonElement e)=>e.EnumerateArray().Select(Dec).ToArray();
    private static double[] Dbl(JsonElement e)=>e.EnumerateArray().Select(x=>double.Parse(x.GetString()!,CultureInfo.InvariantCulture)).ToArray();
    private static void Close(double expected,decimal actual)
        =>Assert.True(Math.Abs(expected-(double)actual)<=Math.Max(1e-8,1e-6*Math.Abs(expected)),
            $"Expected {expected:G17}; actual {actual:G29}");

    [Fact]
    public void VarCoefficientsAndICMatchIndependentRationalOracle()
    {
        using var golden=Golden();var arena=new DslArrayArena(4096);
        try
        {
            foreach(var entry in golden.RootElement.GetProperty("var").EnumerateObject())
            {
                var e=entry.Value;decimal[] panel=e.GetProperty("panel").EnumerateArray().SelectMany(ArrayOf).ToArray();
                var original=(decimal[])panel.Clone();int t=e.GetProperty("T").GetInt32();
                int k=e.GetProperty("K").GetInt32();var b=DslExecutionBudget.CreateDefault();
                var r=DslV15AdvancedStatsMath.TsVarCoef(panel,t,k,1,ref b,ref arena);
                Assert.True(r.IsOk,$"{entry.Name} coefficient: {r.Error}");
                double[] expected=e.GetProperty("coef").EnumerateArray().SelectMany(Dbl).ToArray();
                var a=arena.GetSlice(r.Value);Assert.Equal(expected.Length,a.Length);
                for(int i=0;i<a.Length;i++)Close(expected[i],a[i]);
                _out.WriteLine($"{entry.Name} coef units={10000-b.RemainingOps}: {string.Join(",",a.ToArray())}");
                arena.RestoreCursor(0);
                b=DslExecutionBudget.Create(1_000_000);
                r=DslV15AdvancedStatsMath.TsVarIc(panel,t,k,1,ref b,ref arena);
                if(e.GetProperty("IC").ValueKind==JsonValueKind.Null)
                {
                    Assert.Equal(MathErrorCode.DomainError,r.Error);
                }
                else
                {
                    Assert.True(r.IsOk,$"{entry.Name} IC: {r.Error}");
                    a=arena.GetSlice(r.Value);expected=Dbl(e.GetProperty("IC"));Assert.Equal(4,a.Length);
                    for(int i=0;i<a.Length;i++)Close(expected[i],a[i]);
                    _out.WriteLine($"{entry.Name} IC units={1_000_000-b.RemainingOps}: {string.Join(",",a.ToArray())}");
                }
                Assert.Equal(original,panel);arena.RestoreCursor(0);
            }
        }
        finally{arena.Dispose();}
    }

    [Fact]
    public void EgUsesCommonSampleAndExactNonzeroResiduals()
    {
        using var golden=Golden();var arena=new DslArrayArena(4096);
        try
        {
            foreach(var entry in golden.RootElement.GetProperty("eg").EnumerateObject())
            {
                var e=entry.Value;decimal[] x=ArrayOf(e.GetProperty("x")),y=ArrayOf(e.GetProperty("y"));
                var bx=(decimal[])x.Clone();var by=(decimal[])y.Clone();int l=e.GetProperty("L").GetInt32();
                int limit=entry.Name.StartsWith("micro",StringComparison.Ordinal)?1_000_000:10_000;
                var b=DslExecutionBudget.Create(limit);
                var r=DslV15AdvancedStatsMath.TsEgCoint(y,x,l,ref b,ref arena);
                if(e.TryGetProperty("expectedError",out var err))
                    Assert.Equal(Enum.Parse<MathErrorCode>(err.GetString()!),r.Error);
                else if(e.GetProperty("flat_u").GetBoolean())Assert.Equal(MathErrorCode.DivisionByZero,r.Error);
                else if(!e.TryGetProperty("selected_p",out var pick))
                    Assert.Equal(Enum.Parse<MathErrorCode>(e.GetProperty("candidates").EnumerateArray().First(v=>v.TryGetProperty("error",out _)).GetProperty("error").GetString()!),r.Error);
                else
                {
                    Assert.True(r.IsOk,$"{entry.Name}: {r.Error}, remaining={b.RemainingOps}");
                    var a=arena.GetSlice(r.Value);Assert.Equal(4,a.Length);
                    string[] names={"commonStat","beta","alpha","cv5"};
                    for(int i=0;i<4;i++)Close(double.Parse(e.GetProperty(names[i]).GetString()!,CultureInfo.InvariantCulture),a[i]);
                    _out.WriteLine($"{entry.Name} p oracle={pick} used={limit-b.RemainingOps} result={string.Join(",",a.ToArray())}");
                    if(entry.Name=="regularL8")Assert.Equal(-3.3979133m,a[3]);if(entry.Name=="micro_affine"){Assert.Equal(2m,a[1]);Assert.Equal(1m,a[2]);Assert.Equal(-3.3979133m,a[3]);}
                }
                Assert.Equal(bx,x);Assert.Equal(by,y);arena.RestoreCursor(0);
            }
        }
        finally{arena.Dispose();}
    }

    [Fact]
    public void ExactBicTiesAndDemandedDigitsHaveRealBudgetAndCancellation()
    {
        foreach(var c in new[]{(80782u,114243u,-1),(114243u,161564u,1)})
        {
            var b=DslExecutionBudget.Create(1_000_000);
            var r=DslV15AdvancedStatsMath.TsEgCompareForTest(c.Item1,c.Item2,4,1,32,ref b,out bool usedDigits);
            Assert.True(r.IsOk);Assert.Equal((decimal)c.Item3,r.Value);
            int cost=1_000_000-b.RemainingOps;
            _out.WriteLine($"BIC {c.Item1}/{c.Item2}, digit={usedDigits}, cost={cost}");Assert.True(usedDigits);Assert.True(cost>1000);
            b=DslExecutionBudget.Create(cost);r=DslV15AdvancedStatsMath.TsEgCompareForTest(c.Item1,c.Item2,4,1,32,ref b,out _);
            Assert.True(r.IsOk);Assert.Equal(0,b.RemainingOps);
            b=DslExecutionBudget.Create(cost-1);r=DslV15AdvancedStatsMath.TsEgCompareForTest(c.Item1,c.Item2,4,1,32,ref b,out _);
            Assert.Equal(MathErrorCode.BudgetExceeded,r.Error);
            _out.WriteLine($"BIC numerator={c.Item1}, denominator={c.Item2}, sign={c.Item3}, exact cost={cost}");
        }
        foreach(int i in new[]{-1,0,1})
        {
            var b=DslExecutionBudget.CreateDefault();
            var r=DslV15AdvancedStatsMath.TsEgCompareForTest((uint)(5000+i),10000,16,4,32,ref b,out bool digits);
            Assert.True(r.IsOk);Assert.Equal((decimal)i,r.Value);Assert.False(digits);
        }
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.Throws<OperationCanceledException>(()=>
        {
            var b=DslExecutionBudget.Create(1_000_000,16,cts.Token);
            DslV15AdvancedStatsMath.TsEgCompareForTest(80782,114243,4,1,32,ref b,out _);
        });
    }

    [Fact]
    public void BoundariesErrorsAndArenaAreNotPartial()
    {
        var arena=new DslArrayArena(4096,3);
        try
        {
            decimal[] a={0,0,1,0,0,1,1,1,2,0,1,3};
            var b=DslExecutionBudget.CreateDefault();
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsVarCoef(a,6.1m,2,1,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsVarCoef(a,6,4,4,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DimensionMismatch,DslV15AdvancedStatsMath.TsVarCoef(a.AsSpan(0,11),6,2,1,ref b,ref arena).Error);
            b=DslExecutionBudget.CreateDefault();Assert.Equal(MathErrorCode.BudgetExceeded,
                DslV15AdvancedStatsMath.TsVarCoef(a,6,2,1,ref b,ref arena).Error);
            var x=new decimal[]{0,1,2,3,4,5,6,7};
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsEgCoint(x,x,-1,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsEgCoint(x,x,0.5m,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsEgCoint(x,x,9,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DimensionMismatch,DslV15AdvancedStatsMath.TsEgCoint(x,x.AsSpan(1),0,ref b,ref arena).Error);
            b=DslExecutionBudget.CreateDefault();Assert.Equal(MathErrorCode.DivisionByZero,
                DslV15AdvancedStatsMath.TsEgCoint(x,new decimal[8],0,ref b,ref arena).Error);
            b=DslExecutionBudget.CreateDefault();Assert.Equal(MathErrorCode.DivisionByZero,
                DslV15AdvancedStatsMath.TsEgCoint(x,x,0,ref b,ref arena).Error);
        }
        finally{arena.Dispose();}
    }

    [Fact]
    public void OrdinaryAndRecoveredCallsBalancePoolsAndDoNotAllocateAfterWarmup()
    {
        using var golden=Golden();
        foreach(string name in new[]{"regularL8","micro_affine"})
        {
            var e=golden.RootElement.GetProperty("eg").GetProperty(name);decimal[] x=ArrayOf(e.GetProperty("x")),y=ArrayOf(e.GetProperty("y"));
            var arena=new DslArrayArena(4096);int limit=name=="regularL8"?10_000:1_000_000;
            try
            {
                int used=0;
                for(int i=0;i<2;i++){var b=DslExecutionBudget.Create(limit);var r=DslV15AdvancedStatsMath.TsEgCoint(y,x,8,ref b,ref arena);Assert.True(r.IsOk);used=limit-b.RemainingOps;arena.RestoreCursor(0);}
                var db=LargeBufferPool<double>.GetSnapshot();var ub=LargeBufferPool<uint>.GetSnapshot();
                DslV15AdvancedStatsMath.TsBeginPoolMeasurement();var budget=DslExecutionBudget.Create(used);long before=GC.GetAllocatedBytesForCurrentThread();
                var actual=DslV15AdvancedStatsMath.TsEgCoint(y,x,8,ref budget,ref arena);
                long bytes=GC.GetAllocatedBytesForCurrentThread()-before;var pool=DslV15AdvancedStatsMath.TsEndPoolMeasurement();Assert.Equal(0,pool.Logical);Assert.Equal(0,pool.Rounded);Assert.Equal(pool.Rents,pool.Returns);Assert.True(pool.PeakLogical+4096<=53248);Assert.True(pool.Largest<=65536);_out.WriteLine($"{name} peak logical pool={pool.PeakLogical}, rounded={pool.PeakRounded}, largest={pool.Largest}");
                Assert.True(actual.IsOk,$"{name}: {actual.Error}");Assert.Equal(0,budget.RemainingOps);Assert.Equal(0L,bytes);
                arena.RestoreCursor(0);
                var shortBudget=DslExecutionBudget.Create(used-1);
                Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.TsEgCoint(y,x,8,ref shortBudget,ref arena).Error);
                var da=LargeBufferPool<double>.GetSnapshot();var ua=LargeBufferPool<uint>.GetSnapshot();
                Assert.Equal(da.SharedRents-db.SharedRents,da.SharedReturns-db.SharedReturns);
                Assert.Equal(ua.SharedRents-ub.SharedRents,ua.SharedReturns-ub.SharedReturns);
                _out.WriteLine($"{name} exact budget={used}; warmed bytes={bytes}; pool double={da.SharedRents-db.SharedRents}/{da.SharedReturns-db.SharedReturns}, uint={ua.SharedRents-ub.SharedRents}/{ua.SharedReturns-ub.SharedReturns}");
            }
            finally{arena.Dispose();}
        }
    }

    private static uint[] Words(BigInteger v)
    {
        var bytes=BigInteger.Abs(v).ToByteArray(true,false);
        var a=new uint[1+(bytes.Length+3)/4];
        a[0]=(uint)(a.Length-1);Buffer.BlockCopy(bytes,0,a,4,bytes.Length);return a;
    }

    [Fact]
    public void ExactProjectionUsesTheActualNarrowerBoundaryAndNearestEven()
    {
        double cap=IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude;
        double previous=Math.BitDecrement(cap);BigInteger p=(BigInteger)previous,c=(BigInteger)cap,mid=(p+c)/2;
        uint[] one=Words(BigInteger.One);
        foreach(bool root in new[]{false,true})
        foreach(bool negative in new[]{false,true})
        foreach(var ex in new[]{(p,true),(mid-1,true),(mid,true),(mid+1,false),(c,false),((BigInteger)Math.BitIncrement(cap),false)})
        {
            var n=Words(root?ex.Item1*ex.Item1:ex.Item1);var budget=DslExecutionBudget.Create(1_000_000);
            var result=DslV15AdvancedStatsMath.TsProjectForTest(n,one,root,negative,ref budget);
            Assert.Equal(ex.Item2,result.IsOk);
            if(ex.Item2)
            {
                var e=DslElementaryMath.NarrowDouble(negative?-previous:previous);
                Assert.Equal(e.Value,result.Value);
            }
            else Assert.Equal(MathErrorCode.ArithmeticOverflow,result.Error);
        }
        foreach(bool root in new[]{false,true})
        {
            var b=DslExecutionBudget.Create(1_000_000);var huge=Words(BigInteger.One<<24000);
            var r=DslV15AdvancedStatsMath.TsProjectForTest(huge,huge,root,false,ref b);
            Assert.True(r.IsOk);Assert.Equal(1m,r.Value);
            int used=1_000_000-b.RemainingOps;
            b=DslExecutionBudget.Create(used-1);
            Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.TsProjectForTest(huge,huge,root,false,ref b).Error);
            _out.WriteLine($"finite projection huge intermediate root={root} units={used}");
        }
        foreach(int e in new[]{1074,1075,1076})
        {
            var b=DslExecutionBudget.Create(1_000_000);
            var r=DslV15AdvancedStatsMath.TsProjectForTest(one,Words(BigInteger.One<<e),false,false,ref b);
            Assert.True(r.IsOk);Assert.Equal(0m,r.Value);
        }
        foreach(int power in new[]{14,24})foreach(int offset in new[]{-1,0,1})
        {
            var b=DslExecutionBudget.CreateDefault();
            var r=DslV15AdvancedStatsMath.TsThresholdForTest(Words(BigInteger.Pow(10,power)+offset),power,ref b);
            Assert.True(r.IsOk);Assert.Equal(offset<0?1m:0m,r.Value);
        }
    }

    [Fact]
    public void ActiveDigitCancellationReturnsItsPoolAndNeverProducesAPartialDecision()
    {
        using var golden=Golden();var data=golden.RootElement.GetProperty("bicLarge");
        var a=Words(BigInteger.Parse(data.GetProperty("numerator").GetString()!,CultureInfo.InvariantCulture));
        var c=Words(BigInteger.Parse(data.GetProperty("denominator").GetString()!,CultureInfo.InvariantCulture));
        var budget=DslExecutionBudget.CreateDefault();
        var r=DslV15AdvancedStatsMath.TsBicWordsForTest(a,c,503,1,ref budget);
        Assert.Equal(MathErrorCode.BudgetExceeded,r.Error);
        using var cts=new CancellationTokenSource();
        var thread=new Thread(()=>{Thread.Sleep(10);cts.Cancel();}){IsBackground=true};
        var before=LargeBufferPool<uint>.GetSnapshot();
        thread.Start();
        try
        {
            Assert.Throws<OperationCanceledException>(()=>
            {
                var b=DslExecutionBudget.Create(1_000_000,16,cts.Token);
                DslV15AdvancedStatsMath.TsBicWordsForTest(a,c,503,1,ref b);
            });
        }
        finally{cts.Cancel();thread.Join();}
        var after=LargeBufferPool<uint>.GetSnapshot();
        Assert.Equal(after.SharedRents-before.SharedRents,after.SharedReturns-before.SharedReturns);
    }

    [Fact]
    public void LegalShapeExtremaAndMaximumScratchAreBounded()
    {
        var arena=new DslArrayArena(4096);
        try
        {
            var random=new Random(628);
            decimal[] panel=Enumerable.Range(0,512).Select(_=>(decimal)random.Next(-100,101)).ToArray();
            var b=DslExecutionBudget.Create(1_000_000);
            DslV15AdvancedStatsMath.TsBeginPoolMeasurement();
            var r=DslV15AdvancedStatsMath.TsVarCoef(panel,256,2,4,ref b,ref arena);
            var pool=DslV15AdvancedStatsMath.TsEndPoolMeasurement();
            Assert.True(r.IsOk);Assert.Equal(18,r.Value.Length);
            Assert.Equal(0,pool.Logical);Assert.Equal(0,pool.Rounded);Assert.Equal(pool.Rents,pool.Returns);
            Assert.True(pool.PeakLogical+2048<=24576);Assert.True(pool.Largest<=65536);
            _out.WriteLine($"VAR T256/K2/p4 logical pool={pool.PeakLogical}, rounded={pool.PeakRounded}");
            arena.RestoreCursor(0);
            b=DslExecutionBudget.CreateDefault();
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsVarCoef(new decimal[514],257,2,4,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsVarCoef(panel,256,1,4,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsVarCoef(panel,256,2,0,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsVarCoef(panel,256,2,5,ref b,ref arena).Error);
            decimal[] x=Enumerable.Range(0,512).Select(_=>(decimal)random.Next(-100,101)).ToArray(),y=Enumerable.Range(0,512).Select(_=>(decimal)random.Next(-100,101)).ToArray();
            b=DslExecutionBudget.CreateDefault();
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsEgCoint(new decimal[513],new decimal[513],8,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsEgCoint(x[..19],y[..19],8,ref b,ref arena).Error);
            b=DslExecutionBudget.CreateDefault();DslV15AdvancedStatsMath.TsBeginPoolMeasurement();
            r=DslV15AdvancedStatsMath.TsEgCoint(y,x,8,ref b,ref arena);
            pool=DslV15AdvancedStatsMath.TsEndPoolMeasurement();
            Assert.Equal(MathErrorCode.BudgetExceeded,r.Error);
            Assert.Equal(0,pool.Logical);Assert.Equal(0,pool.Rounded);Assert.Equal(pool.Rents,pool.Returns);
            Assert.True(pool.PeakLogical+4096<=53248);Assert.True(pool.Largest<=65536);
            _out.WriteLine($"EG T512/L8 default status={r.Error}, logical pool={pool.PeakLogical}, rounded={pool.PeakRounded}, remaining={b.RemainingOps}");
            b=DslExecutionBudget.Create(1_000_000);
            DslV15AdvancedStatsMath.TsBeginPoolMeasurement();DslV15AdvancedStatsMath.TsBeginPhaseTrace();
            r=DslV15AdvancedStatsMath.TsEgCoint(y,x,8,ref b,ref arena);
            var phase=DslV15AdvancedStatsMath.TsEndPhaseTrace();pool=DslV15AdvancedStatsMath.TsEndPoolMeasurement();
            Assert.True(r.IsOk,$"max EG status {r.Error}, reached={phase.Reached}");
            Assert.Equal(9,phase.Reached);Assert.Equal(0,pool.Logical);Assert.Equal(0,pool.Rounded);
            Assert.Equal(pool.Rents,pool.Returns);Assert.True(pool.PeakLogical+4096<=53248);Assert.True(pool.Largest<=65536);
            _out.WriteLine($"EG T512/L8 explicit status={r.Error}, used={1_000_000-b.RemainingOps}, reached={phase.Reached}, logical pool={pool.PeakLogical}, rounded={pool.PeakRounded}, largest={pool.Largest}");

        }
        finally{arena.Dispose();}
    }


    [Fact]
    public void ActualPhaseReceiptsAndLastCandidateStopInChronologicalOrder()
    {
        using var golden=Golden();
        foreach(string name in new[]{"regularL8","micro_affine"})
        {
            var e=golden.RootElement.GetProperty("eg").GetProperty(name);var x=ArrayOf(e.GetProperty("x"));var y=ArrayOf(e.GetProperty("y"));
            int limit=name=="regularL8"?10_000:1_000_000;var b=DslExecutionBudget.Create(limit);var arena=new DslArrayArena(4096);
            try
            {
                DslV15AdvancedStatsMath.TsBeginPhaseTrace();
                var result=DslV15AdvancedStatsMath.TsEgCoint(y,x,8,ref b,ref arena);
                var trace=DslV15AdvancedStatsMath.TsEndPhaseTrace();
                Assert.True(result.IsOk);Assert.Equal(9,trace.Reached);Assert.Equal(1,trace.Candidates[8].Best);
                _out.WriteLine($"{name} initial={limit-trace.Candidates[0].Before}, projection={trace.Projection}, narrow={trace.Narrow}, total={limit-b.RemainingOps}");
                for(int i=0;i<9;i++)
                {
                    var r=trace.Candidates[i];Assert.True(r.Before>=r.After);
                    _out.WriteLine($"p={i}, before={r.Before}, QR={r.Qr}, Gram/CRT={r.Gram}, interval={r.Certificate}, BIC={r.Bic}, retained={r.Retention}, best={r.Best}, after={r.After}");
                }
                arena.RestoreCursor(0);
                int beforeLast=limit-trace.Candidates[8].Before;
                b=DslExecutionBudget.Create(beforeLast+1);
                DslV15AdvancedStatsMath.TsBeginPhaseTrace();
                result=DslV15AdvancedStatsMath.TsEgCoint(y,x,8,ref b,ref arena);
                var stopped=DslV15AdvancedStatsMath.TsEndPhaseTrace();
                Assert.Equal(MathErrorCode.BudgetExceeded,result.Error);Assert.Equal(9,stopped.Reached);
                Assert.Equal(1,stopped.Candidates[8].Before);
                _out.WriteLine($"{name} last candidate budget refusal: before p8={stopped.Candidates[8].Before}");
                using var cancel=new CancellationTokenSource();
                b=DslExecutionBudget.Create(limit,16,cancel.Token);
                DslV15AdvancedStatsMath.TsBeginPhaseTrace(cancel,8);
                bool cancelled=false;
                try
                {
                    DslV15AdvancedStatsMath.TsEgCoint(y,x,8,ref b,ref arena);
                }
                catch(OperationCanceledException){cancelled=true;}
                finally
                {
                    stopped=DslV15AdvancedStatsMath.TsEndPhaseTrace();
                }
                Assert.True(cancelled);Assert.Equal(9,stopped.Reached);
            }
            finally{arena.Dispose();}
        }
    }


    [Fact]
    public void OriginalDesignQrFailureIsNotRecoveredAndVarWarmCallsStayAllocationFree()
    {
        decimal eps=1e-24m;decimal[] x={1,1+eps,1+2*eps,1+3*eps,1+4*eps,1+5*eps};
        decimal[] y={0,1,-1,3,2,0};
        decimal[] panel=Enumerable.Range(0,x.Length).SelectMany(i=>new[]{x[i],y[i]}).ToArray();
        // All x values round to the same binary64 despite their exact differences.
        Assert.All(x,v=>Assert.Equal((double)x[0],(double)v));
        var arena=new DslArrayArena(4096);
        try
        {
            var b=DslExecutionBudget.Create(1_000_000);
            Assert.Equal(MathErrorCode.SingularMatrix,DslV15AdvancedStatsMath.TsEgCoint(y,x,0,ref b,ref arena).Error);
            Assert.Equal(0,arena.Cursor);
            b=DslExecutionBudget.Create(1_000_000);
            Assert.Equal(MathErrorCode.SingularMatrix,DslV15AdvancedStatsMath.TsVarCoef(panel,6,2,1,ref b,ref arena).Error);
            b=DslExecutionBudget.Create(1_000_000);
            Assert.Equal(MathErrorCode.SingularMatrix,DslV15AdvancedStatsMath.TsVarIc(panel,6,2,1,ref b,ref arena).Error);
            Assert.Equal(0,arena.Cursor);
            using var golden=Golden();
            foreach(string name in new[]{"given","cycle_micro"})
            {
                decimal[] v=golden.RootElement.GetProperty("var").GetProperty(name).GetProperty("panel").EnumerateArray().SelectMany(ArrayOf).ToArray();
                foreach(bool ic in new[]{false,true})
                {
                    int used=0;
                    for(int i=0;i<2;i++)
                    {
                        b=DslExecutionBudget.Create(1_000_000);
                        var r=ic?DslV15AdvancedStatsMath.TsVarIc(v,6,2,1,ref b,ref arena):DslV15AdvancedStatsMath.TsVarCoef(v,6,2,1,ref b,ref arena);
                        Assert.True(r.IsOk);used=1_000_000-b.RemainingOps;arena.RestoreCursor(0);
                    }
                    DslV15AdvancedStatsMath.TsBeginPoolMeasurement();
                    b=DslExecutionBudget.Create(used);long before=GC.GetAllocatedBytesForCurrentThread();
                    var result=ic?DslV15AdvancedStatsMath.TsVarIc(v,6,2,1,ref b,ref arena):DslV15AdvancedStatsMath.TsVarCoef(v,6,2,1,ref b,ref arena);
                    long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                    var pool=DslV15AdvancedStatsMath.TsEndPoolMeasurement();
                    Assert.True(result.IsOk);Assert.Equal(0L,bytes);Assert.Equal(0,b.RemainingOps);
                    Assert.Equal(0,pool.Logical);Assert.Equal(0,pool.Rounded);Assert.Equal(pool.Rents,pool.Returns);
                    arena.RestoreCursor(0);b=DslExecutionBudget.Create(used-1);
                    result=ic?DslV15AdvancedStatsMath.TsVarIc(v,6,2,1,ref b,ref arena):DslV15AdvancedStatsMath.TsVarCoef(v,6,2,1,ref b,ref arena);
                    Assert.Equal(MathErrorCode.BudgetExceeded,result.Error);Assert.Equal(0,arena.Cursor);
                    _out.WriteLine($"{name} IC={ic} budget={used} warmed={bytes}B, logical={pool.PeakLogical}, rounded={pool.PeakRounded}, rents={pool.Rents}/{pool.Returns}");
                }
            }
        }
        finally{arena.Dispose();}
    }


    [Fact]
    public void ExistingExpandedProfileBudgetRemainsCallerOwned()
    {
        // Same expanded resource fixture used by DslDualPathExpansionTests.
        var source=EffectiveResourceSource.PerformanceProfile;
        var resources=new ResolvedPerformanceResources(
            ActiveProfileId:"custom:expanded-dsl",ActiveProfileName:"Expanded DSL",
            EffectiveParallelism:new ResourceValueWithSource<int>(4,source),
            MaxWorkingMemoryBudgetBytes:new ResourceValueWithSource<long>(1024L*1024*1024,source),
            MaxGpuResourceSizeBytes:new ResourceValueWithSource<long>(256L*1024*1024,source),
            ExpandedDslEnabled:new ResourceValueWithSource<bool>(true,source),
            DslMaxExecutionOps:new ResourceValueWithSource<int>(200_000,source),
            DslMaxNestingDepth:new ResourceValueWithSource<int>(64,source),
            DslMaxArenaElements:new ResourceValueWithSource<int>(64_000,source),
            DslMaxArrayLength:new ResourceValueWithSource<int>(2_000,source),
            HeavyIndicatorSoftWarningPeriod:new ResourceValueWithSource<int>(2_000,source),
            MaxIndicatorPeriod:new ResourceValueWithSource<int>(10_000,source),
            AsyncOffloadThresholdElements:new ResourceValueWithSource<int>(1_024,source));
        var limits=CalculatorLimits.CreateFromResources(resources);
        Assert.Equal(DslExpansionMode.ProfileExpanded,limits.ExpansionMode);Assert.Equal(200_000,limits.MaxExecutionOps);
        var arena=new DslArrayArena(limits.MaxArenaElements,limits.MaxArrayLength,limits.ExpansionMode);
        using var golden=Golden();
        try
        {
            foreach(string name in new[]{"regularL8","micro_affine"})
            {
                var f=golden.RootElement.GetProperty("eg").GetProperty(name);var x=ArrayOf(f.GetProperty("x"));var y=ArrayOf(f.GetProperty("y"));
                var b=DslExecutionBudget.Create(limits.MaxExecutionOps,limits.MaxNestingDepth);
                var r=DslV15AdvancedStatsMath.TsEgCoint(y,x,8,ref b,ref arena);
                if(name=="regularL8")Assert.True(r.IsOk);
                else Assert.Equal(MathErrorCode.BudgetExceeded,r.Error);
                _out.WriteLine($"Expanded fixture {name}: start={limits.MaxExecutionOps}, end={b.RemainingOps}, error={r.Error}");
                arena.RestoreCursor(0);
                Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsEgCoint(new decimal[513],new decimal[513],8,ref b,ref arena).Error);
            }
        }
        finally{arena.Dispose();}
    }


    [Fact]
    public void AuditCompoundLengthAndExactRankPrecedeInsufficientResidualDf()
    {
        using var golden=Golden();
        var audit=golden.RootElement.GetProperty("auditRetry1");
        var a=ArrayOf(audit.GetProperty("lengthOverlap").GetProperty("panel"));
        var affine=ArrayOf(audit.GetProperty("rankDfOverlap").GetProperty("panel"));
        var arena=new DslArrayArena(4096);
        try
        {
            var b=DslExecutionBudget.CreateDefault();
            Assert.Equal(MathErrorCode.DimensionMismatch,DslV15AdvancedStatsMath.TsVarCoef(a,4,2,1,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DimensionMismatch,DslV15AdvancedStatsMath.TsVarIc(a,4,2,1,ref b,ref arena).Error);
            Assert.Equal(10_000,b.RemainingOps);Assert.Equal(0,arena.Cursor);
            var full=new decimal[]{4,3,8,7,9,2,5,6};
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsVarCoef(full,4,2,1,ref b,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsVarIc(full,4,2,1,ref b,ref arena).Error);
            b=DslExecutionBudget.Create(1_000_000);
            var coef=DslV15AdvancedStatsMath.TsVarCoef(affine,5,2,1,ref b,ref arena);
            Assert.True(coef.IsOk);Assert.Equal(25,1_000_000-b.RemainingOps);
            Assert.Equal(new decimal[]{50000001234500000000000000m,0.8m,-0.1m,200000004938000000000000000m,-0.8m,0.6m},arena.GetSlice(coef.Value).ToArray());
            arena.RestoreCursor(0);
            b=DslExecutionBudget.Create(1_000_000);
            var r=DslV15AdvancedStatsMath.TsVarIc(affine,5,2,1,ref b,ref arena);
            Assert.Equal(MathErrorCode.SingularMatrix,r.Error);Assert.Equal(0,arena.Cursor);
            int cost=1_000_000-b.RemainingOps;
            Assert.True(cost>25);
            b=DslExecutionBudget.Create(cost);
            Assert.Equal(MathErrorCode.SingularMatrix,DslV15AdvancedStatsMath.TsVarIc(affine,5,2,1,ref b,ref arena).Error);
            Assert.Equal(0,b.RemainingOps);
            b=DslExecutionBudget.Create(cost-1);
            Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.TsVarIc(affine,5,2,1,ref b,ref arena).Error);
            Assert.Equal(0,arena.Cursor);
            _out.WriteLine($"Audit B affine-design-2: original coef succeeds 25; exact design rank=2 < d=3 and m-d=1; IC SingularMatrix units={cost}");
            decimal[] thin={0,0,1,0,0,1,1,1,2,0};
            b=DslExecutionBudget.Create(1_000_000);
            Assert.Equal(MathErrorCode.DomainError,DslV15AdvancedStatsMath.TsVarIc(thin,5,2,1,ref b,ref arena).Error);
            Assert.Equal(0,arena.Cursor);
        }
        finally{arena.Dispose();}
    }

    [Fact]
    public void ExactScaleMaximumUsesEightCancellationCheckpoints()
    {
        using var golden=Golden();
        var fixture=golden.RootElement.GetProperty("auditRetry1").GetProperty("maxExactScale");
        decimal[] panel=fixture.GetProperty("panel").EnumerateArray().SelectMany(ArrayOf).ToArray();
        Assert.Equal(512,panel.Length);var arena=new DslArrayArena(4096);
        try
        {
            var b=DslExecutionBudget.Create(1_000_000);
            DslV15AdvancedStatsMath.TsBeginExactScaleTrace();
            var r=DslV15AdvancedStatsMath.TsVarIc(panel,256,2,1,ref b,ref arena);
            var trace=DslV15AdvancedStatsMath.TsEndExactScaleTrace();
            Assert.Equal(512,trace.Count);Assert.Equal(8,trace.Polls);
            Assert.True(r.IsOk,$"max strict VAR: {r.Error}, remaining={b.RemainingOps}");
            double[] expected=Dbl(fixture.GetProperty("IC"));
            var values=arena.GetSlice(r.Value);for(int i=0;i<4;i++)Close(expected[i],values[i]);
            int used=1_000_000-b.RemainingOps;
            _out.WriteLine($"max exact VAR: {trace.Count} values, {trace.Polls} checkpoints, used={used}, IC={string.Join(",",values.ToArray())}");
            arena.RestoreCursor(0);
            using var cts=new CancellationTokenSource();
            b=DslExecutionBudget.Create(1_000_000,16,cts.Token);
            DslV15AdvancedStatsMath.TsBeginExactScaleTrace(cts,64);
            bool cancelled=false;
            try{DslV15AdvancedStatsMath.TsVarIc(panel,256,2,1,ref b,ref arena);}
            catch(OperationCanceledException){cancelled=true;}
            finally{trace=DslV15AdvancedStatsMath.TsEndExactScaleTrace();}
            Assert.True(cancelled);Assert.Equal(64,trace.Count);Assert.Equal(2,trace.Polls);Assert.Equal(0,arena.Cursor);
            _out.WriteLine($"max exact VAR active cancel: count={trace.Count}, polls={trace.Polls}");
        }
        finally{arena.Dispose();}
    }

}
