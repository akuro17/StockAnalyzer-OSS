#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Calculator;

[CollectionDefinition("LargeBufferPoolSerial", DisableParallelization = true)]
public sealed class LargeBufferPoolSerialCollection
{
}

[Collection("LargeBufferPoolSerial")]
public sealed class DslScalableT3Tests(ITestOutputHelper output)
{
    private static CalculatorLimits CreateExpandedLimits(
        int maxArrayLength = 524_288,
        int maxArenaElements = 4_194_304,
        int maxOps = 10_000_000,
        int maxDepth = 64)
    {
        var resources = new ResolvedPerformanceResources(
            ActiveProfileId: "custom:t3-expanded",
            ActiveProfileName: "T3 Expanded",
            EffectiveParallelism: new ResourceValueWithSource<int>(4, EffectiveResourceSource.PerformanceProfile),
            MaxWorkingMemoryBudgetBytes: new ResourceValueWithSource<long>(2L * 1024L * 1024L * 1024L, EffectiveResourceSource.PerformanceProfile),
            MaxGpuResourceSizeBytes: new ResourceValueWithSource<long>(256L * 1024L * 1024L, EffectiveResourceSource.PerformanceProfile),
            ExpandedDslEnabled: new ResourceValueWithSource<bool>(true, EffectiveResourceSource.PerformanceProfile),
            DslMaxExecutionOps: new ResourceValueWithSource<int>(maxOps, EffectiveResourceSource.PerformanceProfile),
            DslMaxNestingDepth: new ResourceValueWithSource<int>(maxDepth, EffectiveResourceSource.PerformanceProfile),
            DslMaxArenaElements: new ResourceValueWithSource<int>(maxArenaElements, EffectiveResourceSource.PerformanceProfile),
            DslMaxArrayLength: new ResourceValueWithSource<int>(maxArrayLength, EffectiveResourceSource.PerformanceProfile),
            HeavyIndicatorSoftWarningPeriod: new ResourceValueWithSource<int>(2_000, EffectiveResourceSource.PerformanceProfile),
            MaxIndicatorPeriod: new ResourceValueWithSource<int>(10_000, EffectiveResourceSource.PerformanceProfile),
            AsyncOffloadThresholdElements: new ResourceValueWithSource<int>(1_024, EffectiveResourceSource.PerformanceProfile));
        return CalculatorLimits.CreateFromResources(resources);
    }

    private static decimal[] CreateSpdMatrix(int n, decimal diagShift = 2.0m)
    {
        var a = new decimal[n * n];
        for (int i = 0; i < n; i++)
        {
            decimal rowSum = 0m;
            for (int j = 0; j < n; j++)
            {
                if (i == j)
                {
                    continue;
                }

                decimal val = ((i + j) % 5 + 1) * 0.002m * (((i * 7 + j * 3) % 2 == 0) ? 1m : -1m);
                a[i * n + j] = val;
                rowSum += Math.Abs(val);
            }

            a[i * n + i] = diagShift + rowSum + (i * 0.01m);
        }

        return a;
    }

    private static decimal[] CreateReturnMatrix(int rows, int cols)
    {
        var x = new decimal[rows * cols];
        for (int i = 0; i < rows; i++)
        {
            for (int j = 0; j < cols; j++)
            {
                // Deterministic linearly independent columns with small non-zero cross-correlation.
                double angle = ((i + 1) * (j + 1) * 0.137) + (j * 0.41);
                double val = 0.01 * Math.Sin(angle) + 0.002 * Math.Cos((i + 1) * 0.05);
                x[i * cols + j] = Math.Round((decimal)val, 8);
            }
        }

        return x;
    }

    private static decimal CellTolerance(decimal expected) => Math.Max(1e-12m, 1e-9m * Math.Abs(expected));

    private static string? CompareMatrix(decimal[]? expected, IReadOnlyList<decimal>? actual, out decimal maxError)
    {
        maxError = 0m;
        if (expected is null || expected.Length == 0 || actual is null || actual.Count != expected.Length)
            return string.Create(CultureInfo.InvariantCulture, $"expected length={expected?.Length.ToString(CultureInfo.InvariantCulture) ?? "null"}, actual length={actual?.Count.ToString(CultureInfo.InvariantCulture) ?? "null"}");

        for (int i = 0; i < expected.Length; i++)
        {
            decimal bound = CellTolerance(expected[i]);
            try
            {
                decimal error = Math.Abs(checked(actual[i] - expected[i]));
                maxError = Math.Max(maxError, error);
                if (error <= bound) continue;
            }
            catch (OverflowException)
            {
                return string.Create(CultureInfo.InvariantCulture, $"index={i} expected={expected[i]} actual={actual[i]} bound={bound} (difference overflow)");
            }

            return string.Create(CultureInfo.InvariantCulture, $"index={i} expected={expected[i]} actual={actual[i]} bound={bound}");
        }

        return null;
    }

    [Fact]
    public void MatrixComparator_RejectsMissingWrongShapeAndOverflow()
    {
        decimal[] expected = [0m];
        Assert.NotNull(CompareMatrix(expected, null, out _));
        Assert.NotNull(CompareMatrix(null, expected, out _));
        Assert.NotNull(CompareMatrix(expected, [], out _));
        Assert.NotNull(CompareMatrix([], [], out _));
        Assert.NotNull(CompareMatrix(expected, [0m, 0m], out _));
        Assert.NotNull(CompareMatrix([decimal.MaxValue], [decimal.MinValue], out _));
        Assert.Null(CompareMatrix([0m, 100m], [1e-12m, 100.0000001m], out _));
    }

    [Fact]
    public void ExpandedMatrixFunctions_MatchIndependentDecimalProductsInEveryCell()
    {
        checked
        {
            const int rows = 37, cols = 19, bCols = 23;
            Assert.True(rows > 16 && cols > 16 && bCols > 16);
            var x = new decimal[rows * cols];
            var b = new decimal[cols * bCols];
            var mean = new decimal[cols];
            for (int j = 0; j < cols; j++)
            {
                for (int i = 0; i < rows; i++)
                {
                    x[i * cols + j] = ((i + 1) * (j + 3) + i * i + 3 * j) % 41 - 20;
                    mean[j] += x[i * cols + j];
                }
                mean[j] /= rows;
            }
            for (int i = 0; i < cols; i++)
                for (int j = 0; j < bCols; j++)
                    b[i * bCols + j] = ((i + 2) * (j + 1) + j * j) % 29 - 14;

            var s = new decimal[cols * cols];
            for (int j = 0; j < cols; j++)
            {
                for (int k = 0; k < cols; k++)
                    for (int i = 0; i < rows; i++)
                        s[j * cols + k] += (x[i * cols + j] - mean[j]) * (x[i * cols + k] - mean[k]);
                Assert.True(s[j * cols + j] > 0m, string.Create(CultureInfo.InvariantCulture, $"flat column {j}"));
            }

            var sample = new decimal[s.Length];
            var population = new decimal[s.Length];
            var correlation = new decimal[s.Length];
            for (int j = 0; j < cols; j++)
                for (int k = 0; k < cols; k++)
                {
                    int index = j * cols + k;
                    sample[index] = s[index] / (rows - 1);
                    population[index] = s[index] / rows;
                    decimal? root = IndicatorCalculationHelper.ToDecimalOrNull(
                        Math.Sqrt((double)(s[j * cols + j] * s[k * cols + k])));
                    Assert.NotNull(root);
                    correlation[index] = s[index] / root.Value;
                }

            var product = new decimal[rows * bCols];
            for (int i = 0; i < rows; i++)
                for (int j = 0; j < bCols; j++)
                    for (int k = 0; k < cols; k++)
                        product[i * bCols + j] += x[i * cols + k] * b[k * bCols + j];

            var results = ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(),
                new Dictionary<string, IReadOnlyList<decimal>> { ["X"] = x, ["B"] = b },
                [
                    new("cov_default", "mat_cov_cols(X,37,19)"),
                    new("cov_population", "mat_cov_cols(X,37,19,0)"),
                    new("cov_sample", "mat_cov_cols(X,37,19,1)"),
                    new("correlation", "mat_corr_cols(X,37,19)"),
                    new("product", "mat_mul(X,37,19,B,19,23)"),
                ], CreateExpandedLimits());

            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"mean[0]={mean[0]} mean[1]={mean[1]} S[0,0]={s[0]} S[0,1]={s[1]} S[1,1]={s[cols + 1]}"));
            decimal[][] expected = [sample, population, sample, correlation, product];
            Assert.Equal(expected.Length, results.Count);
            for (int n = 0; n < results.Count; n++)
            {
                var result = results[n];
                string shape = n == 4 ? "37x19 * 19x23 -> 37x23" : "37x19 -> 19x19";
                Assert.True(result.IsOk, $"{result.Name} {shape}: {result.Error?.Message}");
                var actual = result.ArrayValues;
                string? difference = CompareMatrix(expected[n], actual, out decimal maxError);
                Assert.True(difference is null, $"{result.Name} {shape}: {difference}");

                var mutated = new List<decimal>(actual!);
                mutated[1] += 2m * CellTolerance(expected[n][1]);
                string? rejection = CompareMatrix(expected[n], mutated, out _);
                Assert.StartsWith("index=1 ", rejection);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{result.Name} {shape} cells={actual!.Count} maxError={maxError} expected[1]={expected[n][1]} actual[1]={actual[1]}; mutation: {rejection}"));
            }
        }
    }

    [Fact]
    public void MatCovColsAndMatCorrCols_225x225And500x500_MatchContractsAndZeroLeases()
    {
        CalculatorLimits expanded = CreateExpandedLimits();

        // 225x225 (Nikkei 225 scale) + 500x500 (High Performance ceiling)
        const int n225 = 225;
        decimal[] ret225 = CreateReturnMatrix(260, n225);

        const int n500 = 500;
        decimal[] ret500 = CreateReturnMatrix(500, n500);

        var results225 = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["R225"] = ret225 },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("cov_s", "mat_cov_cols(R225, 260, 225)"),
                new ExpressionCalculator.CalculatorBatchItem("cov_p", "mat_cov_cols(R225, 260, 225, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("corr", "mat_corr_cols(R225, 260, 225)"),
            },
            expanded);

        Assert.All(results225, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        IReadOnlyList<decimal> covS = results225[0].ArrayValues!;
        IReadOnlyList<decimal> covP = results225[1].ArrayValues!;
        IReadOnlyList<decimal> corr225 = results225[2].ArrayValues!;
        Assert.Equal(n225 * n225, covS.Count);
        Assert.Equal(n225 * n225, covP.Count);
        Assert.Equal(n225 * n225, corr225.Count);

        // Verify ddof=1 vs ddof=0 scaling and symmetry, plus corr diag == 1m and [-1, 1] bounds.
        for (int i = 0; i < n225; i++)
        {
            Assert.Equal(1m, corr225[i * n225 + i]);
            Assert.True(covS[i * n225 + i] > covP[i * n225 + i]);
            for (int j = i + 1; j < n225; j++)
            {
                Assert.Equal(covS[i * n225 + j], covS[j * n225 + i]);
                Assert.Equal(corr225[i * n225 + j], corr225[j * n225 + i]);
                Assert.InRange(corr225[i * n225 + j], -1m, 1m);
            }
        }

        // Verify 500x500 covariance and correlation matrices.
        var results500 = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["R500"] = ret500 },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("cov500", "mat_cov_cols(R500, 500, 500)"),
                new ExpressionCalculator.CalculatorBatchItem("corr500", "mat_corr_cols(R500, 500, 500)"),
            },
            expanded);

        Assert.All(results500, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        Assert.Equal(n500 * n500, results500[0].ArrayValues!.Count);
        Assert.Equal(n500 * n500, results500[1].ArrayValues!.Count);
        Assert.Equal(1m, results500[1].ArrayValues![0]);
        Assert.Equal(1m, results500[1].ArrayValues![(n500 - 1) * n500 + (n500 - 1)]);
        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);
    }

    [Fact]
    public void MatCovColsAndMatCorrCols_EdgeCasesAndFlatColumnErrors()
    {
        CalculatorLimits expanded = CreateExpandedLimits(maxArrayLength: 10_000, maxArenaElements: 50_000, maxOps: 200_000);

        // Small 4x2 comparison against cov_s, cov_p, corr_pearson
        var x = new decimal[] { 1m, 2m, 2m, 5m, 4m, 3m, 7m, 8m };
        var c0 = new decimal[] { 1m, 2m, 4m, 7m };
        var c1 = new decimal[] { 2m, 5m, 3m, 8m };

        // Flat column matrix (column 1 is constant 5m)
        var xFlat = new decimal[] { 1m, 5m, 2m, 5m, 3m, 5m };
        // Single-row matrix
        var xOneRow = new decimal[] { 1m, 2m };

        var results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>
            {
                ["X"] = x,
                ["c0"] = c0,
                ["c1"] = c1,
                ["XFlat"] = xFlat,
                ["XOne"] = xOneRow,
            },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("mcov_s", "mat_cov_cols(X, 4, 2)"),
                new ExpressionCalculator.CalculatorBatchItem("mcov_p", "mat_cov_cols(X, 4, 2, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("mcorr", "mat_corr_cols(X, 4, 2)"),
                new ExpressionCalculator.CalculatorBatchItem("ref_cov_s", "cov_s(c0, c1)"),
                new ExpressionCalculator.CalculatorBatchItem("ref_cov_p", "cov_p(c0, c1)"),
                new ExpressionCalculator.CalculatorBatchItem("ref_corr", "corr_pearson(c0, c1)"),
                new ExpressionCalculator.CalculatorBatchItem("flat_corr", "mat_corr_cols(XFlat, 3, 2)"),
                new ExpressionCalculator.CalculatorBatchItem("bad_ddof", "mat_cov_cols(X, 4, 2, 2)"),
                new ExpressionCalculator.CalculatorBatchItem("nonint_ddof", "mat_cov_cols(X, 4, 2, 0.5)"),
                new ExpressionCalculator.CalculatorBatchItem("one_row_cov_s", "mat_cov_cols(XOne, 1, 2, 1)"),
                new ExpressionCalculator.CalculatorBatchItem("one_row_cov_p", "mat_cov_cols(XOne, 1, 2, 0)"),
                new ExpressionCalculator.CalculatorBatchItem("one_row_corr", "mat_corr_cols(XOne, 1, 2)"),
                new ExpressionCalculator.CalculatorBatchItem("negative_ddof", "mat_cov_cols(X, 4, 2, -1)"),
                new ExpressionCalculator.CalculatorBatchItem("bad_product", "mat_mul(X, 4, 2, XOne, 1, 2)"),
            },
            expanded);

        Assert.True(results[0].IsOk);
        Assert.True(results[1].IsOk);
        Assert.True(results[2].IsOk);
        Assert.InRange(Math.Abs(results[0].ArrayValues![1] - results[3].ScalarValue), 0m, 1e-12m);
        Assert.InRange(Math.Abs(results[1].ArrayValues![1] - results[4].ScalarValue), 0m, 1e-12m);
        Assert.InRange(Math.Abs(results[2].ArrayValues![1] - results[5].ScalarValue), 0m, 1e-12m);
        Assert.Equal(1m, results[2].ArrayValues![0]);
        Assert.Equal(1m, results[2].ArrayValues![3]);

        Assert.False(results[6].IsOk);
        Assert.Equal(CalculatorErrorCode.DivisionByZero, results[6].Error!.Code);

        Assert.False(results[7].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[7].Error!.Code);

        Assert.False(results[8].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[8].Error!.Code);

        Assert.False(results[9].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[9].Error!.Code);

        Assert.True(results[10].IsOk);
        Assert.Equal(4, results[10].ArrayValues!.Count);
        Assert.All(results[10].ArrayValues!, v => Assert.Equal(0m, v));

        Assert.False(results[11].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[11].Error!.Code);

        Assert.False(results[12].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[12].Error!.Code);

        Assert.False(results[13].IsOk);
        Assert.Equal(CalculatorErrorCode.DimensionMismatch, results[13].Error!.Code);
    }

    [Fact]
    public void LargeLinearAlgebra_NOver16AndUpTo225_SucceedsAndMatchesAlgebraicIdentities()
    {
        CalculatorLimits expanded = CreateExpandedLimits();

        const int n = 25;
        decimal[] spd = CreateSpdMatrix(n);
        var rhs = new decimal[n];
        for (int i = 0; i < n; i++)
        {
            rhs[i] = 1m + (i * 0.25m);
        }

        // Correlation matrix with negative eigenvalues (violates transitivity: r_{i,i+1}=0.9, r_{i,i+2}=-0.9) for mat_nearest_corr.
        var nonPsdCorr = new decimal[20 * 20];
        for (int i = 0; i < 20; i++)
        {
            nonPsdCorr[i * 20 + i] = 1m;
            for (int j = i + 1; j < 20; j++)
            {
                decimal val = (j - i) == 1 ? 0.9m : ((j - i) == 2 ? -0.9m : 0m);
                nonPsdCorr[i * 20 + j] = val;
                nonPsdCorr[j * 20 + i] = val;
            }
        }

        // Rectangular 40x20 matrix for SVD / QR / LSTSQ.
        const int rRows = 40;
        const int rCols = 20;
        decimal[] rect = CreateReturnMatrix(rRows, rCols);
        var rectRhs = new decimal[rRows];
        for (int i = 0; i < rRows; i++)
        {
            rectRhs[i] = 0.5m + (i * 0.03m);
        }

        var results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>
            {
                ["A"] = spd,
                ["b"] = rhs,
                ["Cbad"] = nonPsdCorr,
                ["R"] = rect,
                ["rb"] = rectRhs,
            },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("chol", "mat_chol(A, 25)"),
                new ExpressionCalculator.CalculatorBatchItem("inv", "mat_inv(A, 25)"),
                new ExpressionCalculator.CalculatorBatchItem("sol", "mat_solve(A, 25, b)"),
                new ExpressionCalculator.CalculatorBatchItem("eig_vals", "mat_eig_sym_vals(A, 25)"),
                new ExpressionCalculator.CalculatorBatchItem("eig_vecs", "mat_eig_sym_vecs(A, 25)"),
                new ExpressionCalculator.CalculatorBatchItem("svd_s", "mat_svd_s(R, 40, 20)"),
                new ExpressionCalculator.CalculatorBatchItem("svd_u", "mat_svd_u(R, 40, 20)"),
                new ExpressionCalculator.CalculatorBatchItem("svd_vt", "mat_svd_vt(R, 40, 20)"),
                new ExpressionCalculator.CalculatorBatchItem("qr_q", "mat_qr_q(R, 40, 20)"),
                new ExpressionCalculator.CalculatorBatchItem("qr_r", "mat_qr_r(R, 40, 20)"),
                new ExpressionCalculator.CalculatorBatchItem("lstsq", "mat_lstsq(R, 40, 20, rb)"),
                new ExpressionCalculator.CalculatorBatchItem("near_corr", "mat_nearest_corr(Cbad)"),
                new ExpressionCalculator.CalculatorBatchItem("near_valid", "mat_is_corr(near_corr)"),
                new ExpressionCalculator.CalculatorBatchItem("condA", "mat_cond(A, 25, 25)"),
                new ExpressionCalculator.CalculatorBatchItem("detA", "mat_det(A, 25)"),
                new ExpressionCalculator.CalculatorBatchItem("eig_re", "mat_eig_re(A, 25)"),
                new ExpressionCalculator.CalculatorBatchItem("lu_l", "mat_lu_l(A, 25)"),
                new ExpressionCalculator.CalculatorBatchItem("expm", "mat_expm(mat_scale(A, 25, 25, 0.05), 25)"),
            },
            expanded);

        Assert.All(results, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));

        // Verify A * x == b
        IReadOnlyList<decimal> sol = results[2].ArrayValues!;
        for (int i = 0; i < n; i++)
        {
            decimal ax = 0m;
            for (int j = 0; j < n; j++)
            {
                ax += spd[i * n + j] * sol[j];
            }

            Assert.InRange(Math.Abs(ax - rhs[i]), 0m, 1e-10m);
        }

        // Verify A * A^-1 == I
        IReadOnlyList<decimal> inv = results[1].ArrayValues!;
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                decimal prod = 0m;
                for (int k = 0; k < n; k++)
                {
                    prod += spd[i * n + k] * inv[k * n + j];
                }

                Assert.InRange(Math.Abs(prod - (i == j ? 1m : 0m)), 0m, 1e-10m);
            }
        }

        // Verify L * L^T == A
        IReadOnlyList<decimal> chol = results[0].ArrayValues!;
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                decimal llt = 0m;
                for (int k = 0; k <= Math.Min(i, j); k++)
                {
                    llt += chol[i * n + k] * chol[j * n + k];
                }

                Assert.InRange(Math.Abs(llt - spd[i * n + j]), 0m, 1e-10m);
            }
        }

        // Verify symmetric eigen reconstruction A * V == V * diag(vals) and descending order
        IReadOnlyList<decimal> evals = results[3].ArrayValues!;
        IReadOnlyList<decimal> evecs = results[4].ArrayValues!;
        for (int i = 0; i < n - 1; i++)
        {
            Assert.True(evals[i] >= evals[i + 1]);
        }

        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                decimal av = 0m;
                for (int k = 0; k < n; k++)
                {
                    av += spd[i * n + k] * evecs[k * n + j];
                }

                decimal vd = evecs[i * n + j] * evals[j];
                Assert.InRange(Math.Abs(av - vd), 0m, 1e-9m);
            }
        }

        // Verify SVD reconstruction R == U * diag(S) * VT
        IReadOnlyList<decimal> svdS = results[5].ArrayValues!;
        IReadOnlyList<decimal> svdU = results[6].ArrayValues!;
        IReadOnlyList<decimal> svdVt = results[7].ArrayValues!;
        for (int i = 0; i < rCols - 1; i++)
        {
            Assert.True(svdS[i] >= svdS[i + 1]);
        }

        for (int i = 0; i < rRows; i++)
        {
            for (int j = 0; j < rCols; j++)
            {
                decimal recon = 0m;
                for (int k = 0; k < rCols; k++)
                {
                    recon += svdU[i * rCols + k] * svdS[k] * svdVt[k * rCols + j];
                }

                Assert.InRange(Math.Abs(recon - rect[i * rCols + j]), 0m, 1e-10m);
            }
        }

        // Verify NearestCorr passes MatIsCorr
        Assert.Equal(1m, results[12].ScalarValue);

        // Verify 225x225 Cholesky, Eigensystem, and Portfolio Min-Var Weights
        const int n225 = 225;
        decimal[] spd225 = CreateSpdMatrix(n225, diagShift: 5.0m);
        var w225 = new decimal[n225];
        for (int i = 0; i < n225; i++)
        {
            w225[i] = 1m / n225;
        }

        var res225 = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["S225"] = spd225, ["W225"] = w225 },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("chol225", "mat_chol(S225, 225)"),
                new ExpressionCalculator.CalculatorBatchItem("eig225", "mat_eig_sym_vals(S225, 225)"),
                new ExpressionCalculator.CalculatorBatchItem("pvol225", "port_vol(W225, S225)"),
                new ExpressionCalculator.CalculatorBatchItem("pcrc225", "port_crc(W225, S225)"),
                new ExpressionCalculator.CalculatorBatchItem("pmv225", "port_min_var_weights(S225)"),
            },
            expanded);

        Assert.All(res225, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        Assert.Equal(n225 * n225, res225[0].ArrayValues!.Count);
        Assert.Equal(n225, res225[1].ArrayValues!.Count);

        decimal crcSum = 0m;
        foreach (decimal v in res225[3].ArrayValues!)
        {
            crcSum += v;
        }

        Assert.InRange(Math.Abs(crcSum - res225[2].ScalarValue), 0m, 1e-10m);

        decimal pmvSum = 0m;
        foreach (decimal w in res225[4].ArrayValues!)
        {
            pmvSum += w;
        }

        Assert.InRange(Math.Abs(pmvSum - 1m), 0m, 1e-10m);
        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);
    }

    [Fact]
    public void RegressionPcaAndMvNorm_NOver16_SucceedUnderProfileExpanded()
    {
        CalculatorLimits expanded = CreateExpandedLimits(maxArrayLength: 100_000, maxArenaElements: 400_000, maxOps: 10_000_000);
        const int rows = 80;
        const int cols = 20;
        decimal[] x = CreateReturnMatrix(rows, cols);
        var y = new decimal[rows];
        for (int i = 0; i < rows; i++)
        {
            decimal acc = 1m;
            for (int j = 0; j < cols; j++)
            {
                acc += (j + 1) * 0.1m * x[i * cols + j];
            }

            y[i] = acc + ((i % 3) * 0.0005m);
        }

        decimal[] spd20 = CreateSpdMatrix(cols);
        var xPt = new decimal[cols];
        var muPt = new decimal[cols];
        for (int j = 0; j < cols; j++)
        {
            xPt[j] = 0.05m * (j + 1);
        }

        var results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>>
            {
                ["X"] = x,
                ["y"] = y,
                ["S20"] = spd20,
                ["xPt"] = xPt,
                ["muPt"] = muPt,
            },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("beta", "ols_fit(X, y)"),
                new ExpressionCalculator.CalculatorBatchItem("pred", "ols_predict(xPt, beta)"),
                new ExpressionCalculator.CalculatorBatchItem("ostats", "ols_stats(X, y)"),
                new ExpressionCalculator.CalculatorBatchItem("pca", "pca_project(X, 80, 20, 5)"),
                new ExpressionCalculator.CalculatorBatchItem("mahal", "mahalanobis(xPt, muPt, S20)"),
                new ExpressionCalculator.CalculatorBatchItem("mvn", "mvnorm_logpdf(xPt, muPt, S20)"),
            },
            expanded);

        Assert.All(results, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Message}"));
        Assert.Equal(cols + 1, results[0].ArrayValues!.Count);
        Assert.Equal(5, results[2].ArrayValues!.Count);
        Assert.Equal(rows * 5, results[3].ArrayValues!.Count);
        Assert.True(results[4].ScalarValue > 0m);
        Assert.True(results[5].ScalarValue < 0m);
        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);
    }

    [Fact]
    public void IterativeKernels_ReturnConvergenceFailureAndHonorCancellationAndPreBudget()
    {
        // 1. Direct ConvergenceFailure checks on non-convergent iteration bounds
        const int n = 20;
        var dense = new double[n * n];
        for (int i = 0; i < n; i++)
        {
            for (int j = i; j < n; j++)
            {
                double val = Math.Cos((i + 1.0) * (j + 1.0)) + (i == j ? 0.5 : 0.0);
                dense[i * n + j] = val;
                dense[j * n + i] = val;
            }
        }

        var evals = new double[n];
        var evecs = new double[n * n];
        var eigBudget = DslExecutionBudget.Create(1_000_000, 64);
        Assert.Equal(
            MathErrorCode.ConvergenceFailure,
            DslLargeLinearAlgebraMath.MatEigenSym(dense, n, evals, evecs, ref eigBudget, n, maxIterationsPerValue: 1));

        var svdU = new double[n * n];
        var svdS = new double[n];
        var svdVt = new double[n * n];
        var svdBudget = DslExecutionBudget.Create(1_000_000, 64);
        Assert.Equal(
            MathErrorCode.ConvergenceFailure,
            DslLargeLinearAlgebraMath.MatSvd(dense, n, n, svdU, svdS, svdVt, ref svdBudget, n, maxIterationsPerValue: 1));

        var badCorr = new double[n * n];
        for (int i = 0; i < n; i++)
        {
            badCorr[i * n + i] = 1.0;
            for (int j = i + 1; j < n; j++)
            {
                double val = (j - i) == 1 ? 0.9 : ((j - i) == 2 ? -0.9 : 0.0);
                badCorr[i * n + j] = val;
                badCorr[j * n + i] = val;
            }
        }

        var nearestOut = new double[n * n];
        var highamBudget = DslExecutionBudget.Create(5_000_000, 64);
        Assert.Equal(
            MathErrorCode.ConvergenceFailure,
            DslLargeLinearAlgebraMath.MatNearestCorr(badCorr, n, nearestOut, ref highamBudget, 1e-9, n, maxIterations: 1));

        // 2. Pre-allocation budget exhaustion rejects O(N^3 / 32) and O(T K^2 / 2 / 32) without renting LOH buffers
        long leasesBefore = LargeBufferPool<double>.GetSnapshot().LargeRents;
        CalculatorLimits tightExpanded = CreateExpandedLimits(maxArrayLength: 524_288, maxArenaElements: 4_194_304, maxOps: 5_000);
        decimal[] big500 = new decimal[500 * 500];
        var tightResults = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["M500"] = big500 },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("cov_budget", "mat_cov_cols(M500, 500, 500)"),
                new ExpressionCalculator.CalculatorBatchItem("chol_budget", "mat_chol(M500, 500)"),
            },
            tightExpanded);

        Assert.All(tightResults, r =>
        {
            Assert.False(r.IsOk);
            Assert.Equal(CalculatorErrorCode.BudgetExceeded, r.Error!.Code);
        });
        Assert.Equal(leasesBefore, LargeBufferPool<double>.GetSnapshot().LargeRents);

        // 3. CancellationToken propagation
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ExpressionCalculator.EvaluateBatch(
                new Dictionary<string, decimal>(),
                new Dictionary<string, IReadOnlyList<decimal>> { ["M500"] = big500 },
                new[] { new ExpressionCalculator.CalculatorBatchItem("cancelled", "mat_cov_cols(M500, 500, 500)") },
                CreateExpandedLimits(),
                cts.Token));

        Assert.Equal(0, LargeBufferPool<double>.GetSnapshot().ActiveLargeLeases);
    }

    [Fact]
    public void StandardContract_PreservesMaxMatrixDim16EvenWithin512Elements()
    {
        // 17 x 17 = 289 <= 512, so array passes input limits but MUST be rejected under StandardContract.
        decimal[] spd17 = CreateSpdMatrix(17);
        var w17 = new decimal[17];
        Array.Fill(w17, 1m / 17m);

        var results = ExpressionCalculator.EvaluateBatch(
            new Dictionary<string, decimal>(),
            new Dictionary<string, IReadOnlyList<decimal>> { ["A17"] = spd17, ["W17"] = w17 },
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("cov17", "mat_cov_cols(A17, 17, 17)"),
                new ExpressionCalculator.CalculatorBatchItem("corr17", "mat_corr_cols(A17, 17, 17)"),
                new ExpressionCalculator.CalculatorBatchItem("chol17", "mat_chol(A17, 17)"),
                new ExpressionCalculator.CalculatorBatchItem("inv17", "mat_inv(A17, 17)"),
                new ExpressionCalculator.CalculatorBatchItem("eig17", "mat_eig_sym_vals(A17, 17)"),
                new ExpressionCalculator.CalculatorBatchItem("svd17", "mat_svd_s(A17, 17, 17)"),
                new ExpressionCalculator.CalculatorBatchItem("near17", "mat_nearest_corr(A17)"),
                new ExpressionCalculator.CalculatorBatchItem("port17", "port_min_var_weights(A17)"),
                new ExpressionCalculator.CalculatorBatchItem("mvn17", "mvnorm_logpdf(W17, W17, A17)"),
            },
            CalculatorLimits.Default);

        Assert.All(results, r =>
        {
            Assert.False(r.IsOk);
            Assert.True(
                r.Error!.Code is CalculatorErrorCode.DimensionMismatch or CalculatorErrorCode.DomainError,
                $"{r.Name} returned unexpected {r.Error.Code}");
        });
    }
}
