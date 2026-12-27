using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.GeometricPattern;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Analysis;

public class ParabolicHoughTransformEngineTests(ITestOutputHelper output)
{
    // These isolated shifts move both wicks inside a fixed-width true range. Flat neighbours
    // yield exactly seven confirmed highs and no lows (window-relative coordinates).
    private static readonly (int Bar, decimal Shift)[] Peaks =
        [(5, .9m), (18, .1m), (33, .2m), (47, .8m), (62, .6m), (77, .9m), (91, .2m)];

    private static CandleData[] Candles(int n, decimal close = 100m, decimal scale = 1m)
    {
        var candles = new CandleData[n];
        for (int i = 0; i < n; i++)
        {
            decimal radius = (n == 150 && i > 100 ? 2m : 1m) * scale;
            candles[i] = new(DateTime.UnixEpoch.AddDays(i), close, close + radius, close - radius, close, 100);
        }
        return candles;
    }

    private static List<(int Index, decimal Price)> AddPeaks(CandleData[] candles, decimal scale = 1m)
    {
        var points = new List<(int, decimal)>();
        foreach (var (bar, shift) in Peaks)
        {
            int i = candles.Length - 100 + bar;
            var c = candles[i];
            candles[i] = c with { High = c.High + shift * scale, Low = c.Low + shift * scale };
            points.Add((bar, candles[i].High));
        }
        return points;
    }

    private static double OracleAtr(CandleData[] candles)
    {
        int first = Math.Max(1, candles.Length - 100);
        decimal sum = 0m;
        for (int i = first; i < candles.Length; i++)
            sum += Math.Max(candles[i].High, candles[i - 1].Close) - Math.Min(candles[i].Low, candles[i - 1].Close);
        return (double)(sum / (candles.Length - first));
    }

    [Theory]
    [InlineData(100, 2.0, 60)]
    [InlineData(150, 2.98, 76)]
    [InlineData(250, 2.0, 210)]
    public void CandleWindow_UsesInclusiveAbsoluteEnd(int n, double expectedAtr, int expectedVertex)
    {
        var candles = Candles(n);
        int start = n - 100;
        Assert.InRange(Math.Abs(OracleAtr(candles) - expectedAtr), 0, 1e-9);
        Assert.InRange(Math.Abs(GeometricPatternDetector.ComputeATR(candles, start, n - 1) - expectedAtr), 0, 1e-9);

        var points = AddPeaks(candles);
        double atr = OracleAtr(candles);
        Assert.InRange(Math.Abs(atr - expectedAtr), 0, 1e-9);
        var expected = ParabolicHoughTransformEngine.DetectParabolasFromPoints(points, 100, start, atr);
        var actual = ParabolicHoughTransformEngine.DetectParabolasFromCandles(candles, pivotWindow: 1);
        var curve = Assert.Single(expected.Parabolas);
        var selected = Assert.Single(actual.Parabolas);
        output.WriteLine(FormattableString.Invariant($"N={n} window={start}..{n-1} ATR={atr:R}; points={expected.TotalCandidatePoints}/{actual.TotalCandidatePoints}; expected={curve}; actual={selected}"));
        Assert.Equal(7, expected.TotalCandidatePoints);
        Assert.Equal(expected.TotalCandidatePoints, actual.TotalCandidatePoints);
        Assert.Equal(6, curve.Votes);
        Assert.Equal(expectedVertex, curve.VertexBar);
        Assert.Equal(curve, selected);
    }

    [Fact]
    public void Atr_UsesPreviousCloseOutsideWindow()
    {
        var candles = Candles(150);
        candles[49] = new(candles[49].Timestamp, 90m, 90m, 90m, 90m, 100);
        Assert.Equal(3.07, OracleAtr(candles)); // First TR is 11 instead of 2.
        Assert.InRange(Math.Abs(GeometricPatternDetector.ComputeATR(candles, 50, 149) - 3.07), 0, 1e-9);
    }

    [Theory]
    [InlineData(-100, 1.0, 5)]
    [InlineData(200, 2.0, 6)]
    public void TinyAtr_PreservesCloseRetryAndFinalFallback(int close, double fallbackAtr, int votes)
    {
        const decimal scale = .0000001m;
        const double multiplier = 2.5e-8;
        var candles = Candles(100, close, scale);
        var points = AddPeaks(candles, scale);
        Assert.Equal(2e-7, OracleAtr(candles));
        var expected = ParabolicHoughTransformEngine.DetectParabolasFromPoints(points, 100, 0, fallbackAtr, inlierToleranceAtrMultiplier: multiplier);
        var actual = ParabolicHoughTransformEngine.DetectParabolasFromCandles(candles, pivotWindow: 1, inlierToleranceAtrMultiplier: multiplier);
        var curve = Assert.Single(actual.Parabolas);
        output.WriteLine(FormattableString.Invariant($"Close={close}; effective ATR={fallbackAtr:R}; selected={curve}"));
        Assert.Equal(votes, curve.Votes);
        Assert.Equal(Assert.Single(expected.Parabolas), curve);
    }

    [Theory]
    [InlineData(0, 100, 1)]
    [InlineData(1, 100, 1)]
    [InlineData(99, 100, 1)]
    [InlineData(4, 4, 1)]
    [InlineData(100, 100, 50)]
    [InlineData(100, 100, 1)]
    public void ShortUnconfirmedOrFlatWindow_PreservesEmpty(int n, int lookback, int pivotWindow)
    {
        Assert.Same(ParabolicHoughResult.Empty,
            ParabolicHoughTransformEngine.DetectParabolasFromCandles(Candles(n, scale: 0m), lookback, pivotWindow));
    }


    [Fact]
    public void FitQuadraticOLS_SyntheticPoints_MatchesExactCoefficients()
    {
        // y = 0.02 * x^2 - 0.4 * x + 100
        var points = new List<(int Index, double Price)>();
        for (int x = 0; x <= 20; x += 2)
        {
            double y = 0.02 * x * x - 0.4 * x + 100.0;
            points.Add((x, y));
        }

        var (a, b, c, r2) = ParabolicHoughTransformEngine.FitQuadraticOLS(points);

        Assert.True(Math.Abs(a - 0.02) < 1e-4, $"Expected A=0.02, got {a}");
        Assert.True(Math.Abs(b - (-0.4)) < 1e-4, $"Expected B=-0.4, got {b}");
        Assert.True(Math.Abs(c - 100.0) < 1e-4, $"Expected C=100, got {c}");
        Assert.True(r2 > 0.999, $"Expected R2 near 1.0, got {r2}");
    }

    [Fact]
    public void DetectParabolasFromPoints_ConvexPoints_DetectsConvexParabola()
    {
        var points = new List<(int Index, decimal Price)>
        {
            (0, 120m),
            (10, 105m),
            (20, 100m),
            (30, 105m),
            (40, 120m)
        };

        var result = ParabolicHoughTransformEngine.DetectParabolasFromPoints(
            points,
            totalBars: 45,
            startIndex: 0,
            atr: 2.0,
            voteThreshold: 3,
            maxCurves: 1,
            curvatureSign: ParabolicHoughCurvatureSign.Convex);

        Assert.False(result.IsEmpty);
        Assert.Single(result.Parabolas);
        var p = result.Parabolas[0];
        Assert.Equal(ParabolicHoughCurvatureSign.Convex, p.CurvatureSign);
        Assert.True(p.CurvaturePrice > 0);
        Assert.True(p.RSquared > 0.95);
        Assert.Equal(5, p.Votes);
        Assert.Equal(20, p.VertexBar);
        Assert.Equal(100m, p.VertexPrice);
        Assert.True(p.GetPriceAt(20) < p.GetPriceAt(0));
    }

    [Fact]
    public void DetectParabolasFromCandles_InsufficientData_ReturnsEmpty()
    {
        var result = ParabolicHoughTransformEngine.DetectParabolasFromCandles(null!, lookback: 20);
        Assert.True(result.IsEmpty);

        var shortList = new List<CandleData>
        {
            new(DateTime.UtcNow, 100, 101, 99, 100, 1000)
        };
        var result2 = ParabolicHoughTransformEngine.DetectParabolasFromCandles(shortList, lookback: 20);
        Assert.True(result2.IsEmpty);
    }

    [Fact]
    public void DetectParabolasFromCandles_ParabolicCandles_DetectsCurvature()
    {
        // 50 bars forming a parabolic base: y = 0.05 * (x - 25)^2 + 100
        var candles = new List<CandleData>();
        var baseDate = new DateTime(2025, 1, 1);

        for (int i = 0; i < 50; i++)
        {
            decimal trend = (decimal)(0.05 * Math.Pow(i - 25, 2) + 100.0);
            decimal wiggle = (i % 4 == 0) ? 2.0m : (i % 4 == 2 ? -2.0m : 0.0m);
            decimal centerPrice = trend + wiggle;
            candles.Add(new CandleData(
                baseDate.AddDays(i),
                centerPrice,
                centerPrice + 1.5m,
                centerPrice - 1.5m,
                centerPrice,
                1000
            ));
        }

        var result = ParabolicHoughTransformEngine.DetectParabolasFromCandles(
            candles,
            lookback: 50,
            pivotWindow: 1,
            voteThreshold: 3,
            maxCurves: 1,
            curvatureSign: ParabolicHoughCurvatureSign.Both);

        Assert.False(result.IsEmpty);
        Assert.True(result.Parabolas.Count >= 1);
        var parabola = result.Parabolas[0];
        Assert.True(parabola.RSquared > 0.80);
    }
}
