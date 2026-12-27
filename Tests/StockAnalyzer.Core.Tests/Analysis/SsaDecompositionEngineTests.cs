using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Analysis;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Analysis;

public class SsaDecompositionEngineTests(ITestOutputHelper output)
{
    private static double[,] DenseSpd()
    {
        var matrix = new double[5, 5];
        for (int i = 0; i < 5; i++)
        for (int j = 0; j < 5; j++)
            matrix[i, j] = i == j ? 6.0 : 1.0;
        return matrix;
    }

    [Fact]
    public void JacobiSingleRotation_UpdatesAllTransposesAndRetainsSavedOperands()
    {
        const int n = 5, p = 1, q = 3;
        var matrix = DenseSpd();
        var before = (double[,])matrix.Clone();
        var d = Enumerable.Repeat(6.0, n).ToArray();
        var v = new double[n, n];
        for (int i = 0; i < n; i++) v[i, i] = 1.0;

        // Equal pivot diagonals and positive A[p,q] select t=1. Preserve the old operands
        // for every j outside the pivot; test the same tau arithmetic, not a final matrix.
        double cosine = 1.0 / Math.Sqrt(2.0);
        double sine = cosine;
        double tau = sine / (1.0 + cosine);
        var expected = (double[,])before.Clone();
        foreach (int j in new[] { 0, 2, 4 })
        {
            double g = before[Math.Min(j, p), Math.Max(j, p)];
            double h = before[Math.Min(j, q), Math.Max(j, q)];
            expected[Math.Min(j, p), Math.Max(j, p)] = g - sine * (h + g * tau);
            expected[Math.Min(j, q), Math.Max(j, q)] = h + sine * (g - h * tau);
        }
        expected[p, q] = 0.0;

        // This method is the operation invoked by the production eigensolver for each accepted pivot.
        SsaDecompositionEngine.ApplyJacobiRotation(matrix, n, d, v, p, q, before[p, q], Math.Abs(before[p, q]));

        var mismatches = new List<string>();
        for (int i = 0; i < n; i++)
        for (int j = i + 1; j < n; j++)
        {
            output.WriteLine(FormattableString.Invariant($"({i},{j}) expectedUpper={expected[i,j]:R} upper={matrix[i,j]:R} lower={matrix[j,i]:R}"));
            Assert.Equal(expected[i, j], matrix[i, j]);
            if (matrix[i, j] != matrix[j, i])
                mismatches.Add(FormattableString.Invariant($"({i},{j}) {matrix[i,j]:R} != {matrix[j,i]:R}"));
        }

        Assert.Equal(new[] { 6.0, 5.0, 6.0, 7.0, 6.0 }, d);
        Assert.Equal(0.0, matrix[p, q]);
        Assert.Equal(0.0, matrix[q, p]);
        Assert.Empty(mismatches);
    }

    [Fact]
    public void JacobiEigensystem_PsdFixturesHaveAccurateResidualsAndUnchangedInputs()
    {
        // The repeated spectrum is not just diagonal: its leading block needs a nontrivial rotation.
        var cases = new (string Name, double[,] Matrix, double[] SortedSpectrum)[]
        {
            ("identity", new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } }, new[] { 1.0, 1.0, 1.0 }),
            ("n=1", new double[,] { { 4 } }, new[] { 4.0 }),
            ("repeated", new double[,] { { 2, 1, 0 }, { 1, 2, 0 }, { 0, 0, 1 } }, new[] { 1.0, 1.0, 3.0 }),
            ("distinct", new double[,] { { 4, 1 }, { 1, 3 } }, new[] { (7-Math.Sqrt(5))/2, (7+Math.Sqrt(5))/2 }),
            ("dense", DenseSpd(), new[] { 5.0, 5.0, 5.0, 5.0, 10.0 })
        };
        foreach (var (name, a, spectrum) in cases)
        {
            int n = a.GetLength(0);
            var before = (double[,])a.Clone();
            var d = new double[n];
            var v = new double[n, n];
            SsaDecompositionEngine.ComputeJacobiEigensystem(a, n, d, v);

            var sorted = d.OrderBy(x => x).ToArray();
            double orthogonalError = 0, residual = 0;
            for (int i = 0; i < n; i++)
            {
                Assert.InRange(Math.Abs(spectrum[i] - sorted[i]), 0, 1e-9);
                Assert.True(v[0, i] >= 0);
                for (int j = 0; j < n; j++)
                {
                    Assert.Equal(before[i, j], a[i, j]);
                    double dot = 0, av = 0;
                    for (int k = 0; k < n; k++)
                    {
                        dot += v[k, i] * v[k, j];
                        av += a[i, k] * v[k, j];
                    }
                    orthogonalError = Math.Max(orthogonalError, Math.Abs(dot - (i == j ? 1 : 0)));
                    residual = Math.Max(residual, Math.Abs(av - v[i, j] * d[j]));
                }
            }
            output.WriteLine(FormattableString.Invariant($"{name}: d=[{string.Join(",", d.Select(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture)))}] VtV-I={orthogonalError:R} AV-VD={residual:R}"));
            Assert.True(orthogonalError < 1e-10);
            Assert.True(residual < 1e-9);
        }
    }


    [Fact]
    public void Detrend_LeastSquares_LinearTrend_ExtractsExactSlopeAndIntercept()
    {
        int n = 20;
        double[] input = new double[n];
        double trueSlope = 2.5;
        double trueIntercept = 10.0;
        for (int i = 0; i < n; i++)
        {
            input[i] = trueIntercept + trueSlope * i;
        }

        double[] dest = new double[n];
        SsaDecompositionEngine.Detrend(input, dest, SsaDetrendMode.LeastSquaresLinear, out double slope, out double intercept);

        Assert.Equal(trueSlope, slope, 6);
        Assert.Equal(trueIntercept, intercept, 6);
        // All detrended residuals should be zero (within tolerance)
        for (int i = 0; i < n; i++)
        {
            Assert.Equal(0.0, dest[i], 6);
        }
    }

    [Fact]
    public void Detrend_DegenerateSeries_ZerosOutResiduals()
    {
        int n = 25;
        double[] input = Enumerable.Repeat(50.0, n).ToArray();
        // Perturb by sub-epsilon noise
        input[5] += 1e-12;

        double[] dest = new double[n];
        SsaDecompositionEngine.Detrend(input, dest, SsaDetrendMode.LeastSquaresLinear, out double slope, out double intercept);

        Assert.Equal(0.0, slope, 6);
        Assert.Equal(50.0, intercept, 6);
        for (int i = 0; i < n; i++)
        {
            Assert.Equal(0.0, dest[i]);
        }
    }

    [Fact]
    public void ComputeJacobiEigensystem_DiagonalMatrix_ReturnsExactEigenvalues()
    {
        double[,] diag = new double[,]
        {
            { 5.0, 0.0, 0.0 },
            { 0.0, 3.0, 0.0 },
            { 0.0, 0.0, 1.0 }
        };

        double[] d = new double[3];
        double[,] v = new double[3, 3];
        SsaDecompositionEngine.ComputeJacobiEigensystem(diag, 3, d, v);

        Assert.Equal(5.0, d[0], 6);
        Assert.Equal(3.0, d[1], 6);
        Assert.Equal(1.0, d[2], 6);
    }

    [Fact]
    public void ReconstructGroup_PureSineWave_ReconstructsSignalAccurately()
    {
        int n = 48;
        double period = 12.0;
        double amplitude = 10.0;
        double[] sine = new double[n];
        for (int i = 0; i < n; i++)
        {
            sine[i] = amplitude * Math.Sin(2.0 * Math.PI * i / period);
        }

        int l = 12;
        int k = n - l + 1;
        double[,] sMatrix = new double[l, l];
        SsaDecompositionEngine.BuildLagCovarianceMatrix(sine, l, k, sMatrix);

        double[] eigenvalues = new double[l];
        double[,] eigenvectors = new double[l, l];
        SsaDecompositionEngine.ComputeJacobiEigensystem(sMatrix, l, eigenvalues, eigenvectors);

        int[] sortedIndices = Enumerable.Range(0, l)
            .OrderByDescending(idx => eigenvalues[idx])
            .ToArray();

        double[] recon = new double[n];
        // Select leading pair of components (r = 2) for pure sine
        SsaDecompositionEngine.ReconstructGroup(sine, l, k, sortedIndices.AsSpan(0, 2), eigenvectors, recon);

        for (int i = 0; i < n; i++)
        {
            Assert.Equal(sine[i], recon[i], 1); // Close to true signal
        }
    }

    [Fact]
    public void ComputeCausalEndpoint_PureSineWave_MatchesSignalEndpoint()
    {
        int n = 48;
        double period = 12.0;
        double amplitude = 10.0;
        double mean = 100.0;
        double[] signal = new double[n];
        for (int i = 0; i < n; i++)
        {
            signal[i] = mean + amplitude * Math.Sin(2.0 * Math.PI * i / period);
        }

        double endpoint = SsaDecompositionEngine.ComputeCausalEndpoint(
            signal,
            embeddingDimension: 12,
            numComponents: 2,
            detrendMode: SsaDetrendMode.None);

        Assert.False(double.IsNaN(endpoint));
        Assert.Equal(signal[^1], endpoint, 1);
    }

    [Fact]
    public void ComputeCausalEndpoint_FlatSeries_ReturnsConstantValue()
    {
        int n = 30;
        double[] flat = Enumerable.Repeat(150.0, n).ToArray();

        double endpoint = SsaDecompositionEngine.ComputeCausalEndpoint(
            flat,
            embeddingDimension: 10,
            numComponents: 2,
            detrendMode: SsaDetrendMode.LeastSquaresLinear);

        Assert.Equal(150.0, endpoint, 4);
    }

    [Fact]
    public void Decompose_PureSineWave_ReturnsValidComponentEnergiesAndEffectiveRank()
    {
        int n = 48;
        double period = 12.0;
        double amplitude = 10.0;
        double[] sine = new double[n];
        for (int i = 0; i < n; i++)
        {
            sine[i] = amplitude * Math.Sin(2.0 * Math.PI * i / period);
        }

        var result = SsaDecompositionEngine.Decompose(sine, embeddingDimension: 12, SsaDetrendMode.LeastSquaresLinear);

        Assert.False(result.IsDegenerate);
        Assert.True(result.EffectiveRank >= 2);
        Assert.Equal(12, result.Eigenvalues.Length);
        Assert.Equal(12, result.SingularValues.Length);
        Assert.Equal(12, result.ComponentEnergies.Length);

        // Sum of component energies should equal 1.0 (within float tolerance)
        double totalEnergy = result.ComponentEnergies.Sum();
        Assert.Equal(1.0, totalEnergy, 4);

        // Leading 2 components for pure sine should carry majority of variance (> 80%)
        double leadingVariance = result.ComponentEnergies[0] + result.ComponentEnergies[1];
        Assert.True(leadingVariance > 0.80);
    }

    [Fact]
    public void ComputeJacobiEigensystem_DeterministicSignNormalization_EnforcesNonNegativeFirstRow()
    {
        double[,] matrix = new double[,]
        {
            { 4.0, 1.0, 2.0 },
            { 1.0, 5.0, 3.0 },
            { 2.0, 3.0, 6.0 }
        };

        double[] d = new double[3];
        double[,] v = new double[3, 3];
        SsaDecompositionEngine.ComputeJacobiEigensystem(matrix, 3, d, v);

        for (int j = 0; j < 3; j++)
        {
            Assert.True(v[0, j] >= 0.0, $"Eigenvector column {j} should have non-negative first element, got {v[0, j]}");
            Assert.True(d[j] >= 0.0, $"Eigenvalue {j} should be non-negative, got {d[j]}");
        }
    }

    [Fact]
    public void T10_JacobiStopAndTokenOverload()
    {
        double[] samples = Enumerable.Range(0, 40).Select(i => 100 + Math.Sin(i * .3)).ToArray();
        var old = SsaDecompositionEngine.Decompose(samples, 10);
        var detailed = SsaDecompositionEngine.Decompose(samples, 10, SsaDetrendMode.LeastSquaresLinear, System.Threading.CancellationToken.None);
        Assert.Equal(old.Eigenvalues, detailed.Eigenvalues);
        Assert.True(detailed.IsConverged);
        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SsaDecompositionEngine.Decompose(samples, 10, SsaDetrendMode.LeastSquaresLinear, cts.Token));
        double[,] bad = new double[,] {{ 1.0, double.NaN }, { double.NaN, 1.0 }};
        Assert.False(SsaDecompositionEngine.ComputeJacobiEigensystem(bad, 2, new double[2], new double[2,2],
            System.Threading.CancellationToken.None));
    }
}
