using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("LongRunningMeasurement")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class DslV15FoundationMathTests
{
    private readonly ITestOutputHelper _out;
    public DslV15FoundationMathTests(ITestOutputHelper output) => _out = output;

    private static JsonDocument Golden()
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(),
            "Tests", "StockAnalyzer.Core.Tests", "Calculator", "Assets", "DslV15Golden", "d0_foundation.json")));

    private static decimal[] DecimalArray(JsonElement e)
        => e.EnumerateArray().Select(x => decimal.Parse(x.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

    private static double[] DoubleArray(JsonElement e)
        => e.EnumerateArray().Select(x => double.Parse(x.GetString()!, CultureInfo.InvariantCulture)).ToArray();

    private static double DoubleValue(JsonElement e)
        => double.Parse(e.GetString()!, CultureInfo.InvariantCulture);

    private static void Close(double expected, double actual)
        => Assert.True(Math.Abs(expected - actual) <= Math.Max(1e-8, 1e-6 * Math.Abs(expected)),
            $"Expected {expected:G17}, actual {actual:G17}");

    private static int U(long raw) => (int)Math.Max(1, raw / DslExecutionBudget.CheapOperationsPerUnit);
    private static long P(int n) => (long)n * (n - 1) / 2;
    private static int Load(int n) => U(2L * n * n + 56 + 96 * P(n));
    private static int Chol(int n) => U(1 + 4L * n * (n - 1) * (n + 1) / 6 + 35L * n + 2 * P(n) + (long)n * (n + 1) / 2);
    private static int LogCost(int n) => Load(n) + Chol(n) + U(35L * n + 2) + U(7);
    private static int GeigBase(int n) => 2 * Load(n) + Chol(n)
        + 3 * U(4L * n * P(n) + 2L * n * n) + U(4 * P(n))
        + U(3L * n + 4 * P(n) + 3) + U(P(n) + n - 1 + 12L * n * n + n);
    private static int SweepCost(int n) => U(P(n) * (1 + 6 + 99 + 12L * (2 * n - 2) + 42) + 3L * n + 4 * P(n) + 3);
    private static int QrCost(int r, int d, int h)
    {
        long raw = 0;
        for (int j = 0; j < d; j++)
        {
            long t = r - j, c = d - 1 - j + h;
            raw += 4 * t + 32 + 11 + 2 * (t - 1) + c * (8 * (t - 1) + 4);
        }
        return U((long)r * (d + h)) + U(raw) + U(4L * d + 1) + (h > 0 ? U(h * (4 * P(d) + 2L * d)) : 0);
    }

    [Fact]
    public void ExactDecimalSymmetryOracleBothDirectionsAndAllThreeEntrances()
    {
        using JsonDocument golden=Golden();
        var arena=new DslArrayArena(4096);
        int mismatches=0, count=0;
        try
        {
            foreach(JsonElement entry in golden.RootElement.GetProperty("symmetry").EnumerateArray())
            {
                decimal d=decimal.Parse(entry.GetProperty("d").GetString()!,CultureInfo.InvariantCulture);
                decimal a=decimal.Parse(entry.GetProperty("a").GetString()!,CultureInfo.InvariantCulture);
                decimal b=decimal.Parse(entry.GetProperty("b").GetString()!,CultureInfo.InvariantCulture);
                bool accepted=entry.GetProperty("accepted").GetBoolean();
                var expected=accepted?MathErrorCode.None:MathErrorCode.DomainError;
                decimal[] identity={1,0,0,1};
                for(int direction=0;direction<2;direction++)
                {
                    decimal[] m=direction==0?new[]{d,a,b,d}:new[]{d,b,a,d};
                    var budget=DslExecutionBudget.CreateDefault();
                    var log=DslV15AdvancedStatsMath.MatLogDet(m,2,ref budget);
                    budget=DslExecutionBudget.CreateDefault();
                    var ga=DslV15AdvancedStatsMath.MatGeigSymVecs(m,identity,2,ref budget,ref arena);
                    arena.RestoreCursor(0);
                    budget=DslExecutionBudget.CreateDefault();
                    var gb=DslV15AdvancedStatsMath.MatGeigSymVecs(identity,m,2,ref budget,ref arena);
                    arena.RestoreCursor(0);
                    foreach(var pair in new[]{("LogDet",log.Error),("GeigA",ga.Error),("GeigB",gb.Error)})
                    {
                        count++;
                        if(pair.Item2!=expected)
                        {
                            mismatches++;
                            if(mismatches<=30)
                                _out.WriteLine($"symmetry {entry.GetProperty("label").GetString()} d={d:G29} a={a:G29} b={b:G29} direction={direction} {pair.Item1} expected={expected} actual={pair.Item2} exactDifference={entry.GetProperty("difference")} tolerance={entry.GetProperty("tolerance")}");
                        }
                    }
                }
            }
        }
        finally { arena.Dispose(); }
        _out.WriteLine($"Decimal oracle comparisons={count}, errors={mismatches}");
        Assert.Equal(0,mismatches);
    }

    [Fact]
    public void EigenFinalReservationIncludesNarrowingGuardCosts()
    {
        const int n=16, nn=n*n;
        decimal[] a=new decimal[nn],b=new decimal[nn];
        for(int i=0;i<n;i++) { a[i*n+i]=i+1;b[i*n+i]=1; }
        var arena=new DslArrayArena(4096);
        try
        {
            var budget=DslExecutionBudget.Create(1_000_000);
            Assert.True(DslV15AdvancedStatsMath.MatGeigSymVecs(a,b,n,ref budget,ref arena).IsOk);
            int correctedFinish=U(P(n)+n-1+12L*nn+n);
            int correctedLoad=U(2L*nn+56+96*P(n));
            int expected=2*correctedLoad+Chol(n)+3*U(4L*n*P(n)+2L*nn)+U(4*P(n))+U(3L*n+4*P(n)+3)+correctedFinish;
            _out.WriteLine($"GEIG n16 corrected exact={expected}, actual={1_000_000-budget.RemainingOps}");
            Assert.Equal(expected,1_000_000-budget.RemainingOps);
        }
        finally { arena.Dispose(); }
    }

    [Fact]
    public void LogDetIndependentOracleBudgetAndInputIdentity()
    {
        using JsonDocument golden = Golden();
        foreach (JsonElement item in golden.RootElement.GetProperty("logdet").EnumerateArray())
        {
            decimal[] a = DecimalArray(item.GetProperty("a"));
            decimal[] original = (decimal[])a.Clone();
            int n = item.GetProperty("n").GetInt32(), cost = LogCost(n);
            var budget = DslExecutionBudget.Create(cost);
            var result = DslV15AdvancedStatsMath.MatLogDet(a, n, ref budget);
            Assert.True(result.IsOk, result.Error.ToString());
            Close(DoubleValue(item.GetProperty("expected")), (double)result.Value);
            Assert.Equal(0, budget.RemainingOps);
            Assert.Equal(original, a);
            _out.WriteLine($"logdet n={n} cost={cost}: {result.Value:G29}");
            budget = DslExecutionBudget.Create(cost - 1);
            Assert.Equal(MathErrorCode.BudgetExceeded, DslV15AdvancedStatsMath.MatLogDet(a, n, ref budget).Error);
            Assert.Equal(-1, budget.RemainingOps);
        }
        foreach (JsonElement item in golden.RootElement.GetProperty("errors").EnumerateArray())
        {
            if (item.GetProperty("function").GetString() != "logdet")
                continue;
            var budget = DslExecutionBudget.CreateDefault();
            Assert.Equal(Enum.Parse<MathErrorCode>(item.GetProperty("error").GetString()!),
                DslV15AdvancedStatsMath.MatLogDet(DecimalArray(item.GetProperty("a")),
                    decimal.Parse(item.GetProperty("n").GetString()!, CultureInfo.InvariantCulture), ref budget).Error);
        }
    }

    [Fact]
    public void GeneralizedEigenOracleResidualsOrthogonalityRepeatedSubspacesAndBudget()
    {
        using JsonDocument golden = Golden();
        var arena = new DslArrayArena(DslArrayArena.DefaultMaxArenaElements);
        try
        {
            foreach (JsonElement item in golden.RootElement.GetProperty("geig").EnumerateArray())
            {
                decimal[] a = DecimalArray(item.GetProperty("a")), b = DecimalArray(item.GetProperty("b"));
                decimal[] savedA = (decimal[])a.Clone(), savedB = (decimal[])b.Clone();
                int n = item.GetProperty("n").GetInt32();
                double[] eigenvalues = DoubleArray(item.GetProperty("lambda_")), expected = DoubleArray(item.GetProperty("v"));
                bool repeat = item.GetProperty("repeat").GetBoolean();
                var budget = DslExecutionBudget.Create(1_000_000);
                var result = DslV15AdvancedStatsMath.MatGeigSymVecs(a, b, n, ref budget, ref arena);
                Assert.True(result.IsOk, result.Error.ToString());
                decimal[] values = arena.GetSlice(result.Value).ToArray();
                Assert.Equal(n * n, values.Length);
                var v = values.Select(x => (double)x).ToArray();
                Assert.Equal(savedA, a);
                Assert.Equal(savedB, b);
                double maxResidual = 0, maxOrth = 0;
                for (int j = 0; j < n; j++)
                {
                    int firstMax = 0;
                    for (int i = 1; i < n; i++)
                        if (Math.Abs(v[i * n + j]) > Math.Abs(v[firstMax * n + j]))
                            firstMax = i;
                    Assert.True(v[firstMax * n + j] >= 0);
                    for (int i = 0; i < n; i++)
                    {
                        double av = 0, bv = 0;
                        for (int k = 0; k < n; k++)
                        {
                            av += (double)a[Math.Max(i, k) * n + Math.Min(i, k)] * v[k * n + j];
                            bv += (double)b[Math.Max(i, k) * n + Math.Min(i, k)] * v[k * n + j];
                        }
                        double reference = bv * eigenvalues[j];
                        Close(reference, av);
                        maxResidual = Math.Max(maxResidual, Math.Abs(av - reference));
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double inner = 0;
                        for (int i = 0; i < n; i++)
                            for (int l = 0; l < n; l++)
                                inner += v[i * n + j] * (double)b[Math.Max(i, l) * n + Math.Min(i, l)] * v[l * n + k];
                        Close(j == k ? 1 : 0, inner);
                        maxOrth = Math.Max(maxOrth, Math.Abs(inner - (j == k ? 1 : 0)));
                    }
                }
                if (repeat)
                {
                    for (int from = 0; from < n;)
                    {
                        int to = from + 1;
                        while (to < n && Math.Abs(eigenvalues[from] - eigenvalues[to]) < 1e-8)
                            to++;
                        for (int i = 0; i < n; i++)
                            for (int j = 0; j < n; j++)
                            {
                                double actualProject = 0, expectedProject = 0;
                                for (int k = from; k < to; k++)
                                {
                                    actualProject += v[i * n + k] * v[j * n + k];
                                    expectedProject += expected[i * n + k] * expected[j * n + k];
                                }
                                Close(expectedProject, actualProject);
                            }
                        from = to;
                    }
                    if (n == 2)
                        Assert.Equal(new decimal[] { 1, 0, 0, 1 }, values);
                }
                else
                    for (int i = 0; i < v.Length; i++)
                        Close(expected[i], v[i]);

                int cost = 1_000_000 - budget.RemainingOps;
                Assert.True(cost >= GeigBase(n));
                Assert.Equal(0, (cost - GeigBase(n)) % SweepCost(n));
                _out.WriteLine($"geig n={n} cost={cost} sweeps={(cost - GeigBase(n)) / SweepCost(n)} residual={maxResidual:G17} orth={maxOrth:G17} V=[{string.Join(",", values)}]");
                arena.RestoreCursor(0);
                budget = DslExecutionBudget.Create(cost);
                result = DslV15AdvancedStatsMath.MatGeigSymVecs(a, b, n, ref budget, ref arena);
                Assert.True(result.IsOk, result.Error.ToString());
                Assert.Equal(0, budget.RemainingOps);
                Assert.Equal(values, arena.GetSlice(result.Value).ToArray());
                arena.RestoreCursor(0);
                budget = DslExecutionBudget.Create(cost - 1);
                Assert.Equal(MathErrorCode.BudgetExceeded, DslV15AdvancedStatsMath.MatGeigSymVecs(a, b, n, ref budget, ref arena).Error);
                Assert.Equal(0, arena.Cursor);
                Assert.Equal(-1, budget.RemainingOps);
            }
        }
        finally { arena.Dispose(); }
    }

    [Fact]
    public void LogSumExpOracleLegacyExactDecimalSingletonAndBudget()
    {
        using JsonDocument golden = Golden();
        foreach (JsonElement item in golden.RootElement.GetProperty("logsumexp").EnumerateArray())
        {
            decimal[] values = DecimalArray(item.GetProperty("x"));
            int cost = U(35L * values.Length + 32);
            var budget = DslExecutionBudget.Create(cost);
            var result = DslV15AdvancedStatsMath.StatLogSumExp(values, ref budget);
            Assert.True(result.IsOk);
            Close(DoubleValue(item.GetProperty("expected")), (double)result.Value);
            Assert.Equal(DslStatisticsMath.LogSumExp(values), result);
            Assert.Equal(0, budget.RemainingOps);
            budget = DslExecutionBudget.Create(cost - 1);
            Assert.Equal(MathErrorCode.BudgetExceeded, DslV15AdvancedStatsMath.StatLogSumExp(values, ref budget).Error);
            _out.WriteLine($"LSE n={values.Length}, cost={cost}, output={result.Value:G29}");
        }
        foreach (decimal value in new[] { decimal.MaxValue, decimal.MinValue, decimal.MaxValue - 1, new decimal(0, 0, 0, true, 20) })
        {
            var budget = DslExecutionBudget.Create(1);
            var result = DslV15AdvancedStatsMath.StatLogSumExp(new[] { value }, ref budget);
            Assert.True(result.IsOk);
            Assert.Equal(value, result.Value);
            if (value == 0m)
                Assert.Equal(decimal.GetBits(0m), decimal.GetBits(result.Value));
        }
        var limits = CalculatorLimits.Default;
        decimal[] bound = Enumerable.Range(1, 512).Select(x => (decimal)x).ToArray();
        var actual = ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["a"] = bound },
            new[] { new ExpressionCalculator.CalculatorBatchItem("r", "softplus_lse(a)") }, limits)[0];
        Assert.True(actual.IsOk);
        var v15Budget = DslExecutionBudget.CreateDefault();
        Assert.Equal(actual.ScalarValue, DslV15AdvancedStatsMath.StatLogSumExp(bound, ref v15Budget).Value);
        var edgeBudget = DslExecutionBudget.CreateDefault();
        Assert.Equal(DslStatisticsMath.LogSumExp(new[] { decimal.MaxValue, decimal.MinValue }),
            DslV15AdvancedStatsMath.StatLogSumExp(new[] { decimal.MaxValue, decimal.MinValue }, ref edgeBudget));
    }

    [Fact]
    public void CompactQrIndependentSvdTwoSlabsSignAndRank()
    {
        using JsonDocument golden = Golden();
        foreach (JsonElement item in golden.RootElement.GetProperty("qr").EnumerateArray())
        {
            int r = item.GetProperty("rows").GetInt32(), d = item.GetProperty("cols").GetInt32(), h = item.GetProperty("responseCount").GetInt32();
            double[] x = DoubleArray(item.GetProperty("x")), y = DoubleArray(item.GetProperty("y"));
            double[] expected = DoubleArray(item.GetProperty("coeff")), expectedSse = DoubleArray(item.GetProperty("sse"));
            int rank = item.GetProperty("rank").GetInt32(), cost = QrCost(r, d, h);
            double[] contiguous = (double[])x.Clone(), yc = (double[])y.Clone();
            var budget = DslExecutionBudget.Create(cost);
            MathErrorCode error = DslV15AdvancedStatsMath.CompactQr(contiguous, Span<double>.Empty, r, d, yc, h, ref budget);
            Assert.Equal(rank < d ? MathErrorCode.SingularMatrix : MathErrorCode.None, error);
            double[] first = x[..(d * (r / 2))], second = x[(d * (r / 2))..], ys = (double[])y.Clone();
            budget = DslExecutionBudget.Create(cost);
            Assert.Equal(error, DslV15AdvancedStatsMath.CompactQr(first, second, r, d, ys, h, ref budget));
            Assert.Equal(contiguous, first.Concat(second).ToArray());
            Assert.Equal(yc, ys);
            if (rank < d)
                continue;
            Assert.Equal(0, budget.RemainingOps);
            for (int i = 0; i < d * h; i++)
                Close(expected[i], ys[i]);
            for (int k = 0; k < h; k++)
            {
                double sse = 0;
                for (int i = d; i < r; i++)
                    sse += ys[i * h + k] * ys[i * h + k];
                Close(expectedSse[k], sse);
            }
            Assert.True(first[0] < 0); // zero sign is also positive in the reflector target.
            _out.WriteLine($"QR {r}x{d} responses={h} cost={cost}: [{string.Join(",", ys)}]");
            budget = DslExecutionBudget.Create(cost - 1);
            Assert.Equal(MathErrorCode.BudgetExceeded, DslV15AdvancedStatsMath.CompactQr((double[])x.Clone(),
                Span<double>.Empty, r, d, (double[])y.Clone(), h, ref budget));
        }
    }

    [Fact]
    public void MaximumArchQrSlabLayoutAndDefaultRefusal()
    {
        const int rows = 496, cols = 17, half = 248;
        int cells = half * cols, cost = QrCost(rows, cols, 1);
        var before = LargeBufferPool<double>.GetSnapshot();
        double[] a = LargeBufferPool<double>.Rent(cells);
        try
        {
            double[] b = LargeBufferPool<double>.Rent(cells);
            try
            {
                double[] y = LargeBufferPool<double>.Rent(rows);
                try
                {
                    Assert.Equal(8192, a.Length);
                    Assert.Equal(8192, b.Length);
                    Assert.Equal(512, y.Length);
                    Span<double> x1 = a.AsSpan(0, cells), x2 = b.AsSpan(0, cells), rhs = y.AsSpan(0, rows);
                    for (int i = 0; i < rows; i++)
                    {
                        Span<double> row = i < half ? x1.Slice(i * cols, cols) : x2.Slice((i - half) * cols, cols);
                        row.Clear();
                        row[i % cols] = 1;
                        rhs[i] = i % cols + 1;
                    }
                    var budget = DslExecutionBudget.CreateDefault();
                    Assert.Equal(MathErrorCode.BudgetExceeded, DslV15AdvancedStatsMath.CompactQr(x1,x2,rows,cols,rhs,1,ref budget));
                    budget = DslExecutionBudget.Create(cost);
                    Assert.Equal(MathErrorCode.None, DslV15AdvancedStatsMath.CompactQr(x1,x2,rows,cols,rhs,1,ref budget));
                    Assert.Equal(0, budget.RemainingOps);
                    for (int i = 0; i < cols; i++)
                        Close(i + 1, rhs[i]);
                    _out.WriteLine($"ARCH QR logical cells=2*{cells}+{rows}, bucket cells={a.Length}+{b.Length}+{y.Length}, exact cost={cost}");
                }
                finally { LargeBufferPool<double>.Return(y, false); }
            }
            finally { LargeBufferPool<double>.Return(b, false); }
        }
        finally { LargeBufferPool<double>.Return(a, false); }
        var after = LargeBufferPool<double>.GetSnapshot();
        Assert.Equal(3, after.SharedRents - before.SharedRents);
        Assert.Equal(3, after.SharedReturns - before.SharedReturns);
        Assert.Equal(before.LargeRents, after.LargeRents);
        Assert.Equal(before.LargeReturns, after.LargeReturns);
    }

    [Fact]
    public void MalformedLimitsSymmetryPdAndArenaErrors()
    {
        var budget = DslExecutionBudget.CreateDefault();
        foreach (decimal n in new[] { -1m, 0m, 17m, 0.5m, decimal.MaxValue })
            Assert.Equal(MathErrorCode.DomainError, DslV15AdvancedStatsMath.MatLogDet(new[] { 1m }, n, ref budget).Error);
        Assert.Equal(MathErrorCode.DimensionMismatch, DslV15AdvancedStatsMath.MatLogDet(Array.Empty<decimal>(), 1, ref budget).Error);
        Assert.Equal(MathErrorCode.DomainError, DslV15AdvancedStatsMath.MatLogDet(new decimal[513], 16, ref budget).Error);
        Assert.Equal(MathErrorCode.DomainError, DslV15AdvancedStatsMath.StatLogSumExp(Array.Empty<decimal>(), ref budget).Error);
        Assert.Equal(MathErrorCode.DomainError, DslV15AdvancedStatsMath.StatLogSumExp(new decimal[513], ref budget).Error);
        Assert.Equal(MathErrorCode.DomainError, DslV15AdvancedStatsMath.MatLogDet(new[] { 1m, decimal.MaxValue, decimal.MinValue, 1m }, 2, ref budget).Error);
        Assert.Equal(MathErrorCode.DomainError, DslV15AdvancedStatsMath.MatLogDet(new[] { 1m, 0m, 0m, -1m }, 2, ref budget).Error);
        Assert.Equal(MathErrorCode.DimensionMismatch, DslV15AdvancedStatsMath.CompactQr(new double[3],Span<double>.Empty,2,2,new double[2],1,ref budget));
        Assert.Equal(MathErrorCode.DomainError, DslV15AdvancedStatsMath.CompactQr(new double[3],Span<double>.Empty,1,2,new double[2],1,ref budget));
        Assert.Equal(MathErrorCode.NonFiniteResult, DslV15AdvancedStatsMath.CompactQr(new[] { double.NaN, 1 },Span<double>.Empty,2,1,new double[2],1,ref budget));
        Assert.Equal(MathErrorCode.NonFiniteResult, DslV15AdvancedStatsMath.CompactQr(new[] { double.MaxValue, 1 },Span<double>.Empty,2,1,new double[2],1,ref budget));
        Assert.Equal(MathErrorCode.SingularMatrix, DslV15AdvancedStatsMath.CompactQr(new double[4],Span<double>.Empty,2,2,new double[2],1,ref budget));

        var arena = new DslArrayArena(4096, 1);
        try
        {
            decimal[] identity = { 1,0,0,1 };
            Assert.Equal(MathErrorCode.DimensionMismatch, DslV15AdvancedStatsMath.MatGeigSymVecs(identity,new[] { 1m },2,ref budget,ref arena).Error);
            Assert.Equal(MathErrorCode.DomainError, DslV15AdvancedStatsMath.MatGeigSymVecs(identity,new[] { 1m,0m,0m,0m },2,ref budget,ref arena).Error);
            Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.MatGeigSymVecs(identity,identity,2,ref budget,ref arena).Error);
            Assert.Equal(MathErrorCode.None,budget.LastError);
            Assert.Equal(0,arena.Cursor);
        }
        finally { arena.Dispose(); }
        var full = new DslArrayArena(4096);
        try
        {
            for(int i=0;i<8;i++)
                Assert.True(full.TryAllocate(512,out _,out _));
            Assert.Equal(MathErrorCode.BudgetExceeded,DslV15AdvancedStatsMath.MatGeigSymVecs(new[]{1m},new[]{1m},1,ref budget,ref full).Error);
            Assert.Equal(MathErrorCode.None,budget.LastError);
            Assert.Equal(4096,full.Cursor);
        }
        finally { full.Dispose(); }
    }

    [Fact]
    public void PoolContaminationRefusalAndWarmedAllocation()
    {
        const int n=16, cells=n*n;
        double[] dirty=LargeBufferPool<double>.Rent(3*cells);
        Assert.Equal(1024,dirty.Length);
        Array.Fill(dirty,double.NaN);
        LargeBufferPool<double>.Return(dirty,false);
        decimal[] a=new decimal[cells],b=new decimal[cells],lse=new decimal[512];
        for(int i=0;i<n;i++) { a[i*n+i]=i+1; b[i*n+i]=1; }
        a[1]=0.0000000001m; // tolerated upper-only perturbation; numerical lower remains diagonal.
        var arena=new DslArrayArena(4096);
        try
        {
            for(int j=0;j<20;j++)
            {
                var budget=DslExecutionBudget.CreateDefault();
                Assert.True(DslV15AdvancedStatsMath.MatGeigSymVecs(a,b,n,ref budget,ref arena).IsOk);
                Assert.True(DslV15AdvancedStatsMath.MatLogDet(a,n,ref budget).IsOk);
                Assert.True(DslV15AdvancedStatsMath.StatLogSumExp(lse,ref budget).IsOk);
                arena.RestoreCursor(0);
            }
            var pool=LargeBufferPool<double>.GetSnapshot();
            const int callsPerWindow=64, requested=5, attempts=20;
            bool ok=true;
            long minimum=-1;
            int accepted=0, windows=0;
            var readings=new long[attempts];
            var disturbed=new bool[attempts];
            for(int w=0;w<attempts && accepted<requested;w++)
            {
                int gc=GC.CollectionCount(0);
                long bytes=GC.GetAllocatedBytesForCurrentThread();
                for(int j=0;j<callsPerWindow;j++)
                {
                    var budget=DslExecutionBudget.CreateDefault();
                    var r=DslV15AdvancedStatsMath.MatGeigSymVecs(a,b,n,ref budget,ref arena);
                    ok &= r.IsOk && arena.GetSlice(r.Value)[0]==1m;
                    ok &= DslV15AdvancedStatsMath.MatLogDet(a,n,ref budget).IsOk;
                    ok &= DslV15AdvancedStatsMath.StatLogSumExp(lse,ref budget).IsOk;
                    arena.RestoreCursor(0);
                    var shortBudget=DslExecutionBudget.Create(1);
                    ok &= DslV15AdvancedStatsMath.MatGeigSymVecs(a,b,n,ref shortBudget,ref arena).Error==MathErrorCode.BudgetExceeded;
                }
                readings[w]=GC.GetAllocatedBytesForCurrentThread()-bytes;
                disturbed[w]=GC.CollectionCount(0)!=gc;
                windows++;
                if(!disturbed[w])
                {
                    minimum=minimum<0?readings[w]:Math.Min(minimum,readings[w]);
                    accepted++;
                }
            }
            var end=LargeBufferPool<double>.GetSnapshot();
            string all=string.Join(",",Enumerable.Range(0,windows).Select(i=>$"{readings[i]}:{(disturbed[i]?"GC":"clean")}"));
            _out.WriteLine($"GEIG/LOGDET/LSE and refusal windows={all}, min={minimum}, accepted={accepted}, rents/returns={end.SharedRents-pool.SharedRents}/{end.SharedReturns-pool.SharedReturns}");
            Assert.True(ok);
            Assert.True(accepted>=2 && minimum==0,$"Inconclusive/nonzero windows: {all}");
            Assert.Equal(2L*callsPerWindow*windows,end.SharedRents-pool.SharedRents);
            Assert.Equal(2L*callsPerWindow*windows,end.SharedReturns-pool.SharedReturns);
            Assert.Equal(pool.LargeRents,end.LargeRents);
            Assert.Equal(pool.LargeReturns,end.LargeReturns);
        }
        finally { arena.Dispose(); }
    }

    [Fact]
    public void CompactQrWarmedAllocationsAndActiveCancellation()
    {
        const int rows=496,cols=17,half=248;
        double[] pristine=new double[rows*cols], pristineY=new double[rows];
        for(int i=0;i<rows;i++)
        {
            pristine[i*cols+i%cols]=1;
            pristineY[i]=i%cols+1;
        }
        double[] first=new double[half*cols],second=new double[half*cols],y=new double[rows];
        void Fill()
        {
            pristine.AsSpan(0,first.Length).CopyTo(first);
            pristine.AsSpan(first.Length,second.Length).CopyTo(second);
            pristineY.AsSpan().CopyTo(y);
        }
        int cost=QrCost(rows,cols,1);
        for(int i=0;i<4;i++)
        {
            Fill();
            var budget=DslExecutionBudget.Create(cost);
            Assert.Equal(MathErrorCode.None,DslV15AdvancedStatsMath.CompactQr(first,second,rows,cols,y,1,ref budget));
        }
        const int callsPerWindow=32, requested=5, attempts=20;
        bool ok=true;
        long minimum=-1;
        int accepted=0, windows=0;
        var readings=new long[attempts];
        var disturbed=new bool[attempts];
        for(int w=0;w<attempts && accepted<requested;w++)
        {
            int gc=GC.CollectionCount(0);
            long bytes=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<callsPerWindow;i++)
            {
                Fill();
                var budget=DslExecutionBudget.Create(cost);
                ok &= DslV15AdvancedStatsMath.CompactQr(first,second,rows,cols,y,1,ref budget)==MathErrorCode.None;
            }
            readings[w]=GC.GetAllocatedBytesForCurrentThread()-bytes;
            disturbed[w]=GC.CollectionCount(0)!=gc;
            windows++;
            if(!disturbed[w])
            {
                minimum=minimum<0?readings[w]:Math.Min(minimum,readings[w]);
                accepted++;
            }
        }
        string all=string.Join(",",Enumerable.Range(0,windows).Select(i=>$"{readings[i]}:{(disturbed[i]?"GC":"clean")}"));
        _out.WriteLine($"QR max two-slab windows={all}, min={minimum}, accepted={accepted}");
        Assert.True(ok);
        Assert.True(accepted>=2 && minimum==0,$"Inconclusive/nonzero windows: {all}");
        bool active=false;
        for(int attempt=0;attempt<20 && !active;attempt++)
        {
            using var cts=new CancellationTokenSource();
            cts.CancelAfter(1);
            for(int j=0;j<1000;j++)
            {
                Fill();
                var budget=DslExecutionBudget.Create(cost,16,cts.Token);
                try { Assert.Equal(MathErrorCode.None,DslV15AdvancedStatsMath.CompactQr(first,second,rows,cols,y,1,ref budget)); }
                catch(OperationCanceledException)
                {
                    if(budget.RemainingOps<cost)
                    {
                        active=true;
                        _out.WriteLine($"QR active cancellation charged={cost-budget.RemainingOps}");
                    }
                    break;
                }
            }
        }
        Assert.True(active,"Did not observe an actively charged QR cancellation.");
    }

    [Fact]
    public void LowerTriangleAuthorityIsExactAndPooledMidCancellationReturnsRental()
    {
        decimal[] lower = { 4, 1, 1, 2 };
        decimal[] upperPerturbed = { 4, 1.0000000001m, 1, 2 };
        decimal[] lowerPerturbed = { 4, 1, 1.0000000001m, 2 };
        decimal[] lowerCanonical = { 4, 1.0000000001m, 1.0000000001m, 2 };
        decimal[] b = { 3,0,0,1 };
        decimal[] bUpper = { 3,0.0000000001m,0,1 };
        var budget = DslExecutionBudget.CreateDefault();
        Assert.Equal(DslV15AdvancedStatsMath.MatLogDet(lower,2,ref budget),
            DslV15AdvancedStatsMath.MatLogDet(upperPerturbed,2,ref budget));
        var lo = DslV15AdvancedStatsMath.MatLogDet(lowerPerturbed,2,ref budget);
        Assert.Equal(lo,DslV15AdvancedStatsMath.MatLogDet(lowerCanonical,2,ref budget));
        Assert.NotEqual(lo,DslV15AdvancedStatsMath.MatLogDet(lower,2,ref budget));
        var arena = new DslArrayArena(4096);
        try
        {
            var x = DslV15AdvancedStatsMath.MatGeigSymVecs(lower,b,2,ref budget,ref arena);
            var y = DslV15AdvancedStatsMath.MatGeigSymVecs(upperPerturbed,bUpper,2,ref budget,ref arena);
            Assert.True(x.IsOk && y.IsOk);
            Assert.Equal(arena.GetSlice(x.Value).ToArray(),arena.GetSlice(y.Value).ToArray());
            var z = DslV15AdvancedStatsMath.MatGeigSymVecs(lowerPerturbed,b,2,ref budget,ref arena);
            var zz = DslV15AdvancedStatsMath.MatGeigSymVecs(lowerCanonical,b,2,ref budget,ref arena);
            Assert.True(z.IsOk && zz.IsOk);
            Assert.Equal(arena.GetSlice(z.Value).ToArray(),arena.GetSlice(zz.Value).ToArray());
            Assert.NotEqual(arena.GetSlice(x.Value).ToArray(),arena.GetSlice(z.Value).ToArray());
            arena.RestoreCursor(0);

            using JsonDocument golden=Golden();
            JsonElement dense=golden.RootElement.GetProperty("geig").EnumerateArray().Last();
            decimal[] da=DecimalArray(dense.GetProperty("a")),db=DecimalArray(dense.GetProperty("b"));
            int n=dense.GetProperty("n").GetInt32();
            budget=DslExecutionBudget.CreateDefault();
            var refused = DslV15AdvancedStatsMath.MatGeigSymVecs(da,db,n,ref budget,ref arena);
            Assert.Equal(MathErrorCode.BudgetExceeded,refused.Error);
            Assert.Equal(0,arena.Cursor);
            var start=LargeBufferPool<double>.GetSnapshot();
            bool active=false;
            for(int attempt=0;attempt<20 && !active;attempt++)
            {
                using var timer=new CancellationTokenSource();
                timer.CancelAfter(1);
                for(int j=0;j<1000;j++)
                {
                    budget=DslExecutionBudget.Create(1_000_000,16,timer.Token);
                    try
                    {
                        var result = DslV15AdvancedStatsMath.MatGeigSymVecs(da,db,n,ref budget,ref arena);
                        Assert.True(result.IsOk,result.Error.ToString());
                        arena.RestoreCursor(0);
                    }
                    catch(OperationCanceledException)
                    {
                        if(budget.RemainingOps < 1_000_000)
                        {
                            active=true;
                            _out.WriteLine($"dense pooled GEIG active cancellation: attempt={attempt} call={j} charged={1_000_000-budget.RemainingOps}");
                            Assert.Equal(0,arena.Cursor);
                        }
                        break;
                    }
                }
            }
            var end=LargeBufferPool<double>.GetSnapshot();
            Assert.True(active,"No charged GEIG cancellation observed");
            Assert.True(end.SharedRents>start.SharedRents);
            Assert.Equal(end.SharedRents-start.SharedRents,end.SharedReturns-start.SharedReturns);
            Assert.Equal(end.LargeRents,start.LargeRents);

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            budget=DslExecutionBudget.Create(10000,16,cancelled.Token);
            try { DslV15AdvancedStatsMath.MatGeigSymVecs(da,db,n,ref budget,ref arena); Assert.Fail("Expected entry cancellation."); }
            catch(OperationCanceledException) { Assert.Equal(10000,budget.RemainingOps); }
            try { DslV15AdvancedStatsMath.MatLogDet(da,n,ref budget); Assert.Fail("Expected entry cancellation."); }
            catch(OperationCanceledException) { Assert.Equal(10000,budget.RemainingOps); }
            try
            {
                DslV15AdvancedStatsMath.CompactQr(new[]{1d,1d},Span<double>.Empty,2,1,new[]{1d,1d},1,ref budget);
                Assert.Fail("Expected entry cancellation.");
            }
            catch(OperationCanceledException) { Assert.Equal(10000,budget.RemainingOps); }
        }
        finally { arena.Dispose(); }
    }

    [Fact]
    public void EntryCancellationAndMidLseCancellation()
    {
        decimal[] values=new decimal[512];
        using(var cancelled=new CancellationTokenSource())
        {
            cancelled.Cancel();
            var budget=DslExecutionBudget.Create(10000,16,cancelled.Token);
            try
            {
                DslV15AdvancedStatsMath.StatLogSumExp(values,ref budget);
                Assert.Fail("Expected entry cancellation");
            }
            catch(OperationCanceledException) { Assert.Equal(10000,budget.RemainingOps); }
        }

        // Timer cancellation on repeated bounded operations; a charged interrupted
        // call with a stack frame at an inner core polling point proves active cancellation.
        bool active=false;
        string trace="";
        string[] source=File.ReadAllLines(Path.Combine(TestRepositoryRoot.Find(),"StockAnalyzer.Core","MathUtils","DslStatisticsMath.cs"));
        for(int attempt=0;attempt<80 && !active;attempt++)
        {
            using var cts=new CancellationTokenSource();
            cts.CancelAfter(1);
            for(int j=0;j<10000;j++)
            {
                var budget=DslExecutionBudget.Create(10000,16,cts.Token);
                try { DslV15AdvancedStatsMath.StatLogSumExp(values,ref budget); }
                catch(OperationCanceledException ex)
                {
                    foreach(StackFrame frame in new StackTrace(ex,true).GetFrames())
                    {
                        int line=frame.GetFileLineNumber();
                        if(budget.RemainingOps<10000 && frame.GetMethod()?.Name=="LogSumExpCore" &&
                            line>=2 && line<=source.Length && source[line-2].Contains("Inner computation poll",StringComparison.Ordinal))
                        {
                            active=true;
                            trace=$"attempt={attempt}, call={j}, charged={10000-budget.RemainingOps}, inner source line={line}";
                        }
                    }
                    break;
                }
            }
        }
        _out.WriteLine(trace);
        Assert.True(active,"Timed cancellation never observed an actual charged LSE inner-loop poll.");
    }
}
