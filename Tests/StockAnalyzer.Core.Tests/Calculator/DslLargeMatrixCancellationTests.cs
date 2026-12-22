#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Calculator;

[CollectionDefinition(nameof(DslMatrixCancellationCollection), DisableParallelization = true)]
public sealed class DslMatrixCancellationCollection;

[Collection(nameof(DslMatrixCancellationCollection))]
public sealed class DslLargeMatrixCancellationTests
{
    private readonly ITestOutputHelper _output;
    public DslLargeMatrixCancellationTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    public void Sr05TransposePreCancellationLeavesOutputUntouched(int n)
    {
        double[] input = Enumerable.Range(0, n * n).Select(x => (double)x).ToArray();
        double[] output = Enumerable.Repeat(-1.0, input.Length).ToArray();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var error = Assert.Throws<OperationCanceledException>(() =>
        {
            var budget = DslExecutionBudget.Create(100_000, DslExecutionBudget.DefaultMaxDepth, cancel.Token);
            DslLargeLinearAlgebraMath.MatTranspose(input, n, n, output, ref budget, maxDim: n);
        });
        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.All(output, value => Assert.Equal(-1.0, value));
    }

    [Theory]
    [InlineData("mul")]
    [InlineData("expm")]
    [InlineData("lstsq")]
    [InlineData("batch")]
    public async Task Sr05CancellationWithActivePoolLeaseDoesNotPublish(string kernel)
    {
        bool batch = kernel == "batch";
        int n = kernel == "expm" ? 320 : 768;
        int cols = kernel == "lstsq" ? n / 2 : n;
        var input = Enumerable.Repeat(0.25, n * cols).ToArray();
        for (int i = 0; i < cols; ++i) input[i * cols + i] = 4.0;
        var output = Enumerable.Repeat(-123.0, kernel == "lstsq" ? cols : n * n).ToArray();
        var rhs = Enumerable.Repeat(1.0, n).ToArray();
        var values = batch ? new Dictionary<string, IReadOnlyList<decimal>> { ["a"] = Array.ConvertAll(input, x => (decimal)x) } : null;
        var limits = new CalculatorLimits
        {
            ExpansionMode = DslExpansionMode.ProfileExpanded,
            MaxArrayLength = n * n,
            MaxArenaElements = 4 * n * n,
            MaxExecutionOps = int.MaxValue,
        };
        var before = LargeBufferPool<double>.GetSnapshot();
        using var cancel = new CancellationTokenSource();
        using var ready = new ManualResetEventSlim();
        Task work = Task.Factory.StartNew(() =>
        {
            ready.Set();
            if (batch)
            {
                ExpressionCalculator.EvaluateBatch(new Dictionary<string, decimal>(), values,
                    new[]
                    {
                        new ExpressionCalculator.CalculatorBatchItem("first", "1"),
                        new ExpressionCalculator.CalculatorBatchItem("product", $"mat_mul(a,{n},{n},a,{n},{n})"),
                    }, limits, cancel.Token);
                return;
            }
            var budget = DslExecutionBudget.Create(int.MaxValue, DslExecutionBudget.DefaultMaxDepth, cancel.Token);
            _ = kernel switch
            {
                "expm" => DslLargeLinearAlgebraMath.MatExpm(input, n, output, ref budget, n),
                "lstsq" => DslLargeLinearAlgebraMath.MatLstSq(input, n, cols, rhs, output, out _, ref budget, n),
                _ => DslLargeLinearAlgebraMath.MatMul(input, n, n, input, n, n, output, ref budget, n),
            };
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Assert.True(ready.Wait(TimeSpan.FromSeconds(10)), "worker started");
        long activeExpected = before.ActiveLargeLeases + (batch ? 2 : 1);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => work.IsCompleted
                || LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases >= activeExpected, TimeSpan.FromSeconds(10)), "compute buffer leased");
            Assert.False(work.IsCompleted, "cancel while the kernel owns its scratch buffer");
        }
        finally { cancel.Cancel(); }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await work.WaitAsync(TimeSpan.FromSeconds(20)));
        clock.Stop();
        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.All(output, value => Assert.Equal(-123.0, value));
        var after = LargeBufferPool<double>.GetSnapshot();
        Assert.Equal(before.ActiveLargeLeases, after.ActiveLargeLeases);
        Assert.Equal(after.LargeRents - before.LargeRents, after.LargeReturns - before.LargeReturns);
        AssertNextOperation();
        _output.WriteLine($"CANCEL|{kernel}|afterActiveLease={activeExpected}|ms={clock.Elapsed.TotalMilliseconds:F3}|rents={after.LargeRents - before.LargeRents}|returns={after.LargeReturns - before.LargeReturns}|published=0");
    }

    private static void AssertNextOperation()
    {
        var next = DslExecutionBudget.Create(1024);
        var product = new double[1];
        Assert.Equal(MathErrorCode.None, DslLargeLinearAlgebraMath.MatMul(new[] { 2d }, 1, 1, new[] { 3d }, 1, 1, product, ref next));
        Assert.Equal(6d, product[0]);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    public void Sr05NonCancellationMatrixOutputsAndBudgetsAreStable(int n)
    {
        var a = new double[n * n];
        for (int i = 0; i < n; ++i)
        {
            a[i * n + i] = 2.0 + i / 16.0;
            if (i + 1 < n) a[(i + 1) * n + i] = a[i * n + i + 1] = 0.03125;
        }
        var x = new double[n * n]; var y = new double[n * n]; var z = new double[n * n];
        var vec = Enumerable.Range(1, n).Select(v => (double)v).ToArray(); var perm = new int[n];
        var budget = DslExecutionBudget.Create(2_000_000);
        var shortBudget = DslExecutionBudget.Create(0);
        Assert.Equal(MathErrorCode.BudgetExceeded, DslLargeLinearAlgebraMath.MatMul(a, n, n, a, n, n, x, ref shortBudget, n));
        Assert.Equal(n <= DslLinearAlgebraMath.MaxMatrixDim ? -n * n * n : -1, shortBudget.RemainingOps);
        Assert.Equal(MathErrorCode.DimensionMismatch, DslLargeLinearAlgebraMath.MatMul(a, n, n, a, n - 1, n, x, ref budget, n));
        Assert.Equal(2_000_000, budget.RemainingOps);
        void Record(string name, MathErrorCode status, int remaining, params double[][] outputs)
        {
            Assert.Equal(MathErrorCode.None, status);
            var values = outputs.SelectMany(o => o).SelectMany(BitConverter.GetBytes).ToArray();
            _output.WriteLine($"UNCHANGED|n={n}|{name}|{remaining}|{Convert.ToHexString(SHA256.HashData(values))}");
            if (name is "multiply" or "det" or "solve" or "inverse" or "lstsq" or "qr" or "chol" or "eigen-sym" or "svd" or "expm" or "cov-cols" or "corr-cols")
                _output.WriteLine($"REFERENCE|{n}|{name}|{System.Text.Json.JsonSerializer.Serialize(outputs)}");
            Array.Clear(x); Array.Clear(y); Array.Clear(z);
        }
        Record("transpose", DslLargeLinearAlgebraMath.MatTranspose(a, n, n, x, ref budget, n), budget.RemainingOps, x);
        Record("multiply", DslLargeLinearAlgebraMath.MatMul(a, n, n, a, n, n, x, ref budget, n), budget.RemainingOps, x);
        var det = DslLargeLinearAlgebraMath.MatDet(a, n, ref budget, n);
        Record("det", det.Error, budget.RemainingOps, new[] { det.Value });
        Record("lu", DslLargeLinearAlgebraMath.MatLu(a, n, x, y, perm, out int parity, ref budget, n), budget.RemainingOps,
            x, y, new[] { (double)parity }, perm.Select(i => (double)i).ToArray());
        Record("solve", DslLargeLinearAlgebraMath.MatSolve(a, n, vec, x, ref budget, n), budget.RemainingOps, x);
        Record("inverse", DslLargeLinearAlgebraMath.MatInv(a, n, x, ref budget, n), budget.RemainingOps, x);
        Record("lstsq", DslLargeLinearAlgebraMath.MatLstSq(a, n, n, vec, x, out double residual, ref budget, n),
            budget.RemainingOps, new[] { residual }, x);
        var condition = DslLargeLinearAlgebraMath.MatCond(a, n, n, ref budget, normKind: 1, maxDim: n);
        Record("cond1", condition.Error, budget.RemainingOps, new[] { condition.Value });
        Record("qr", DslLargeLinearAlgebraMath.MatQr(a, n, n, x, y, ref budget, maxDim: n), budget.RemainingOps, x, y);
        Record("chol", DslLargeLinearAlgebraMath.MatChol(a, n, x, ref budget, n), budget.RemainingOps, x);
        Record("eigen-sym", DslLargeLinearAlgebraMath.MatEigenSym(a, n, x, y, ref budget, n), budget.RemainingOps, x, y);
        Record("eigen-general", DslLargeLinearAlgebraMath.MatEigenGeneral(a, n, x, y, ref budget, n), budget.RemainingOps, x, y);
        Record("svd", DslLargeLinearAlgebraMath.MatSvd(a, n, n, x, y, z, ref budget, n), budget.RemainingOps, x, y, z);
        Record("expm", DslLargeLinearAlgebraMath.MatExpm(a, n, x, ref budget, n), budget.RemainingOps, x);
        Record("cov-to-corr", DslLargeLinearAlgebraMath.MatCovToCorr(a, n, x, ref budget, n), budget.RemainingOps, x);
        Record("cov-cols", DslLargeLinearAlgebraMath.MatCovCols(a, n, n, 1, x, ref budget), budget.RemainingOps, x);
        Record("corr-cols", DslLargeLinearAlgebraMath.MatCorrCols(a, n, n, x, ref budget), budget.RemainingOps, x);

        double[] corr = new double[n * n];
        Assert.Equal(MathErrorCode.None, DslLargeLinearAlgebraMath.MatCovToCorr(a, n, corr, ref budget, n));
        Record("validate-corr", DslLargeLinearAlgebraMath.MatValidateCorr(corr, n, n, DslLinearAlgebraMath.DefaultMatrixTolerance,
            out MatrixValidationFlags corrFlags, ref budget, n), budget.RemainingOps, new[] { (double)corrFlags });
        Record("validate-cov", DslLargeLinearAlgebraMath.MatValidateCov(a, n, n, true, DslLinearAlgebraMath.DefaultMatrixTolerance,
            out MatrixValidationFlags covFlags, ref budget, n), budget.RemainingOps, new[] { (double)covFlags });
        Record("nearest-corr", DslLargeLinearAlgebraMath.MatNearestCorr(corr, n, x, ref budget, maxDim: n), budget.RemainingOps, x);

        // The original public overloads still use exactly the same in-place QR/back substitution,
        // even for callers outside the budgeted DSL.
        double[] before = (double[])a.Clone(), rhs = (double[])vec.Clone(), solution = new double[n];
        Assert.True(SmallMatrixMath.TryHouseholderQr(before, n, n, rhs, out double rss));
        SmallMatrixMath.SolveUpperTriangular(before, n, rhs, solution);
        Record("old-client", MathErrorCode.None, budget.RemainingOps, new[] { rss }, before, rhs, solution);
    }
}
