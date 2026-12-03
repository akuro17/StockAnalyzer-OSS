using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Tests.Common;
using Xunit;

namespace StockAnalyzer.Core.Tests.MathUtils;

/// <summary>
/// Pins <see cref="RobustRegressionMath"/> to exact rational references (Python <c>fractions</c>, medians of type 7) and to the breakdown behaviour that separates
/// the two estimators: Theil-Sen survives about 29 % outliers, Siegel up to 50 %.
/// <para>
/// Reference recipe: python fractions.Fraction, the pair slopes (y_j - y_i) / (j - i), the type 7 median as the mean of the two middle values for an even count, the intercept as the median of y_i - m i, sigma = 1.482602218505602 x MAD. Not re-run on 2026-11-18.
/// Environment of 2026-11-18: Python with scipy 1.18.1, mpmath 1.3.0, numpy 2.5.2; statsmodels and arch are NOT installed.
/// </para>
/// </summary>
public class RobustRegressionMathTests
{
    private const decimal Tolerance = 1e-18m;

    private static RobustLine Fit(decimal[] window, bool siegel)
    {
        decimal[] scratch = new decimal[RobustRegressionMath.ScratchLength(window.Length, siegel)];
        Assert.True(RobustRegressionMath.TryFit(window, siegel, scratch, out RobustLine line));
        return line;
    }

    private static void AssertLine(RobustLine line, decimal slope, decimal intercept, decimal fittedLast, decimal sigma)
    {
        Assert.InRange(line.Slope, slope - Tolerance, slope + Tolerance);
        Assert.InRange(line.Intercept, intercept - Tolerance, intercept + Tolerance);
        Assert.InRange(line.FittedLast, fittedLast - Tolerance, fittedLast + Tolerance);
        Assert.InRange(line.ResidualSigma, sigma - Tolerance, sigma + Tolerance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoPoints_GiveTheLineThroughThem(bool siegel)
    {
        RobustLine line = Fit(new[] { 10.5m, 13m }, siegel);

        Assert.Equal(2.5m, line.Slope);
        Assert.Equal(10.5m, line.Intercept);
        Assert.Equal(13m, line.FittedLast);
        Assert.Equal(0m, line.ResidualSigma);
        Assert.Equal(1, RobustRegressionMath.PairCount(2));
    }

    [Fact]
    public void EvenNumberOfPairSlopes_UsesTheMeanOfTheTwoMiddleSlopes()
    {
        // Pair slopes of {0, 1, 3, 4}: 1, 1.5, 4/3, 2, 1.5, 1 -> sorted 1, 1, 4/3, 1.5, 1.5, 2: M = 6 (even) -> slope = (4/3 + 1.5) / 2 = 1.41666...
        Assert.Equal(6, RobustRegressionMath.PairCount(4));
        RobustLine line = Fit(new[] { 0m, 1m, 3m, 4m }, siegel: false);

        AssertLine(line, 1.41666666666666666667m, -0.125m, 4.125m, 0.30887546218866708333m);
    }

    [Fact]
    public void NoisyLine_MatchesTheExactReference_InBothModes()
    {
        decimal[] window = { 100.25m, 100.9m, 100.4m, 101.6m, 101.1m, 102.35m, 101.9m, 103.2m, 102.8m, 104.05m, 103.4m, 105.1m };

        AssertLine(Fit(window, false), 0.4m, 100.3m, 104.7m, 0.4447806655516806m);
        AssertLine(Fit(window, true), 0.4m, 100.3m, 104.7m, 0.4447806655516806m);
    }

    [Fact]
    public void TheTwoEstimatorsDiffer_WhereOutliersLeaveTheMedianOfTheSlopes()
    {
        decimal[] window = { 99.21m, 99.91m, 108.98m, 99.44m, 100.48m, 102.99m, 102.81m, 110.52m, 102.8m, 102.77m, 111.51m };

        AssertLine(Fit(window, false), 0.58m, 99.33m, 105.13m, 1.73464459565155434m);
        AssertLine(Fit(window, true), 0.65m, 99.21m, 105.71m, 2.38698957179401922m);
    }

    [Fact]
    public void TwentyFivePercentOutliers_DoNotMoveTheTheilSenLine()
    {
        // y = 5 + 0.5 i with 5 of 20 values (25 %) replaced by large errors of both signs.
        decimal[] window = new decimal[20];
        for (int i = 0; i < window.Length; i++)
        {
            window[i] = 5m + (0.5m * i);
        }

        window[3] = -22.5m;
        window[8] = 115m;
        window[11] = 37.5m;
        window[15] = 67.5m;
        window[18] = 190m;

        foreach (bool siegel in new[] { false, true })
        {
            RobustLine line = Fit(window, siegel);
            Assert.Equal(0.5m, line.Slope);
            Assert.Equal(5m, line.Intercept);
            Assert.Equal(14.5m, line.FittedLast);
            Assert.Equal(0m, line.ResidualSigma); // more than half of the residuals are exactly 0
        }
    }

    [Fact]
    public void FortyPercentOutliers_BreakTheTheilSenSlope_ButNotTheSiegelSlope()
    {
        // The last 8 of 20 values (40 %) are far above the line y = 5 + 0.5 i.
        decimal[] window = new decimal[20];
        for (int i = 0; i < window.Length; i++)
        {
            window[i] = 5m + (0.5m * i);
        }

        for (int i = 12; i < 20; i++)
        {
            window[i] += 100m + (13m * (i - 12));
        }

        RobustLine theilSen = Fit(window, siegel: false);
        RobustLine siegelLine = Fit(window, siegel: true);

        AssertLine(siegelLine, 0.5m, 5m, 14.5m, 0m);
        AssertLine(theilSen, 12.23901098901098901099m, -33.97664835164835164835m, 198.56456043956043956044m, 17.40428373536933336813m);
    }

    [Fact]
    public void ADecimalOverflow_IsReportedAsFailure_NotAsAnException()
    {
        decimal[] window = { decimal.MaxValue, decimal.MinValue, decimal.MaxValue };
        decimal[] scratch = new decimal[RobustRegressionMath.ScratchLength(3, false)];

        Assert.False(RobustRegressionMath.TryFit(window, siegel: false, scratch, out RobustLine line));
        Assert.Equal(default, line);
    }

    [Fact]
    public void BadArguments_AreRejected()
    {
        decimal[] scratch = new decimal[1000];

        Assert.False(RobustRegressionMath.TryFit(new[] { 1m }, false, scratch, out _));
        Assert.False(RobustRegressionMath.TryFit(ReadOnlySpan<decimal>.Empty, false, scratch, out _));
        Assert.False(RobustRegressionMath.TryFit(new[] { 1m, 2m, 3m, 4m }, false, new decimal[5], out _));
        Assert.False(RobustRegressionMath.TryFit(new[] { 1m, 2m, 3m, 4m }, true, new decimal[RobustRegressionMath.ScratchLength(4, true) - 1], out _));
        Assert.Equal(2, RobustRegressionMath.MinWindowLength);
        Assert.Equal(30, RobustRegressionMath.MaxWindowLength);
        decimal[] tooLong = new decimal[RobustRegressionMath.MaxWindowLength + 1];
        for (int i = 0; i < tooLong.Length; i++)
        {
            tooLong[i] = i;
        }

        Assert.False(RobustRegressionMath.TryFit(tooLong, false, new decimal[RobustRegressionMath.ScratchLength(tooLong.Length, false)], out _));
        Assert.True(RobustRegressionMath.TryFit(tooLong.AsSpan(0, RobustRegressionMath.MaxWindowLength), true, new decimal[RobustRegressionMath.ScratchLength(RobustRegressionMath.MaxWindowLength, true)], out RobustLine longest));
        Assert.Equal(1m, longest.Slope);
        Assert.Equal(6 + 8, RobustRegressionMath.ScratchLength(4, false));
        Assert.Equal(7 + 8, RobustRegressionMath.ScratchLength(4, true));
    }

    [Fact]
    public void Kernel_AllocatesNothing()
    {
        decimal[] window = { 100.25m, 100.9m, 100.4m, 101.6m, 101.1m, 102.35m, 101.9m, 103.2m };
        decimal[] scratch = new decimal[RobustRegressionMath.ScratchLength(window.Length, true)];
        RobustRegressionMath.TryFit(window, false, scratch, out _);
        RobustRegressionMath.TryFit(window, true, scratch, out _);

        long allocated = AllocationProbe.Minimum(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                RobustRegressionMath.TryFit(window, false, scratch, out _);
                RobustRegressionMath.TryFit(window, true, scratch, out _);
            }
        });

        Assert.True(allocated == 0, $"The kernels allocated {allocated} bytes in every one of {AllocationProbe.Samples} samples.");
    }

    // ----- the overload with its own largest window (drawing tool follow-up, Run 9b; owner decision DR-2 = A) -----

    private static decimal[] RandomWindow(Random rnd, int length)
    {
        var window = new decimal[length];
        decimal value = 100m;
        for (int i = 0; i < length; i++)
        {
            value += Math.Round((decimal)((rnd.NextDouble() - 0.5) * 3.0), 4);
            window[i] = value;
        }

        return window;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheOverload_WithTheOldLimit_IsBitIdenticalToTheOldApi_OnManyRandomWindows(bool siegel)
    {
        var rnd = new Random(20261127);
        for (int n = 0; n < 220; n++)
        {
            int length = rnd.Next(RobustRegressionMath.MinWindowLength, RobustRegressionMath.MaxWindowLength + 1);
            decimal[] window = RandomWindow(rnd, length);
            decimal[] scratchA = new decimal[RobustRegressionMath.ScratchLength(length, siegel)];
            decimal[] scratchB = new decimal[scratchA.Length];

            bool oldOk = RobustRegressionMath.TryFit(window, siegel, scratchA, out RobustLine oldLine);
            bool newOk = RobustRegressionMath.TryFit(window, siegel, scratchB, RobustRegressionMath.MaxWindowLength, out RobustLine newLine);

            Assert.True(oldOk && newOk);
            Assert.Equal(oldLine, newLine);   // the record struct compares every field exactly (decimal equality, no tolerance)
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheOverload_SameLimitAndAnyLargerLimit_GiveTheSameLine_AndAFreshOrDirtyScratchDoesNotMatter(bool siegel)
    {
        var rnd = new Random(7);
        decimal[] window = RandomWindow(rnd, 77);
        int length = RobustRegressionMath.ScratchLength(window.Length, siegel);

        decimal[] fresh = new decimal[length];
        decimal[] dirty = new decimal[length + 123];
        Array.Fill(dirty, -9876543210.123456789m);

        Assert.True(RobustRegressionMath.TryFit(window, siegel, fresh, RobustRegressionMath.HardMaxWindowLength, out RobustLine a));
        Assert.True(RobustRegressionMath.TryFit(window, siegel, dirty, 80, out RobustLine b));
        Assert.Equal(a, b);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheOverload_FitsALongWindowUpToTheHardCap_AndTheOldApiStillRefusesIt(bool siegel)
    {
        decimal[] window = new decimal[RobustRegressionMath.HardMaxWindowLength];
        for (int i = 0; i < window.Length; i++)
        {
            window[i] = 50m + (2m * i);   // an exact line: slope 2, intercept 50
        }

        decimal[] scratch = new decimal[RobustRegressionMath.ScratchLength(window.Length, siegel)];
        Assert.False(RobustRegressionMath.TryFit(window, siegel, scratch, out _));
        Assert.True(RobustRegressionMath.TryFit(window, siegel, scratch, RobustRegressionMath.HardMaxWindowLength, out RobustLine line));
        Assert.Equal(2m, line.Slope);
        Assert.Equal(50m, line.Intercept);
        Assert.Equal(50m + (2m * (window.Length - 1)), line.FittedLast);
        Assert.Equal(0m, line.ResidualSigma);

        // Data dependent refusals stay a plain false: longer than the caller's limit, too short a scratch.
        Assert.False(RobustRegressionMath.TryFit(window, siegel, scratch, window.Length - 1, out _));
        Assert.False(RobustRegressionMath.TryFit(window, siegel, new decimal[scratch.Length - 1], RobustRegressionMath.HardMaxWindowLength, out _));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(RobustRegressionMath.HardMaxWindowLength + 1)]
    [InlineData(int.MaxValue)]
    public void TheOverload_ALimitOutsideTheHardCap_IsACallError_BeforeAnyScratchIsTouched(int maxWindowLength)
    {
        decimal[] window = { 1m, 2m, 3m, 4m };
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => RobustRegressionMath.TryFit(window, false, new decimal[1], maxWindowLength, out _));
        Assert.Equal("maxWindowLength", ex.ParamName);
    }

    [Fact]
    public void TheHardCap_IsMeasuredAndBelowTheScratchOfALargeArrayPoolRequest()
    {
        Assert.Equal(500, RobustRegressionMath.HardMaxWindowLength);
        Assert.True(RobustRegressionMath.HardMaxWindowLength > RobustRegressionMath.MaxWindowLength);
        // The shared ArrayPool serves up to 2^20 elements: the largest Theil-Sen scratch at the cap must fit.
        Assert.True(RobustRegressionMath.ScratchLength(RobustRegressionMath.HardMaxWindowLength, siegel: false) <= 1 << 20);
        Assert.Equal(30, RobustRegressionMath.MaxWindowLength);   // the indicator / MCP / DSL / flag bound is untouched by this overload
    }

    [Fact]
    public void TheOverload_AllocatesNothing_WhenTheScratchIsGiven()
    {
        decimal[] window = RandomWindow(new Random(3), 120);
        decimal[] scratch = new decimal[RobustRegressionMath.ScratchLength(window.Length, true)];
        RobustRegressionMath.TryFit(window, false, scratch, RobustRegressionMath.HardMaxWindowLength, out _);
        RobustRegressionMath.TryFit(window, true, scratch, RobustRegressionMath.HardMaxWindowLength, out _);

        long allocated = AllocationProbe.Minimum(() =>
        {
            for (int i = 0; i < 5; i++)
            {
                RobustRegressionMath.TryFit(window, false, scratch, RobustRegressionMath.HardMaxWindowLength, out _);
                RobustRegressionMath.TryFit(window, true, scratch, RobustRegressionMath.HardMaxWindowLength, out _);
            }
        });

        Assert.True(allocated == 0, $"The overload allocated {allocated} bytes in every one of {AllocationProbe.Samples} samples.");
    }

    // ----- MP-4A: Scalable exact decimal Theil-Sen O(W log^2 W) oracle equivalence & scale tests -----

    [Fact]
    public void ScalableTheilSen_MatchesExactQuadraticOracle_AcrossAllWindows2To70()
    {
        var rnd = new Random(20261203);
        for (int w = 2; w <= 70; w++)
        {
            decimal[] window = RandomWindow(rnd, w);
            decimal[] scratch = new decimal[RobustRegressionMath.ScratchLength(w, siegel: false)];

            bool oracleOk = RobustRegressionMath.TryFit(window, siegel: false, scratch, 70, out RobustLine oracleLine);
            bool scalableOk = RobustRegressionMath.TryFitScalableTheilSen(window, out RobustLine scalableLine, maxWindowLength: 70);

            Assert.True(oracleOk, $"Oracle failed at W={w}");
            Assert.True(scalableOk, $"Scalable failed at W={w}");
            Assert.Equal(oracleLine, scalableLine);
        }
    }

    [Theory]
    [InlineData(35)]
    [InlineData(52)]
    [InlineData(70)]
    public void ScalableTheilSen_MatchesOracle_OnDenseTiesConstantAndExtremeScales(int w)
    {
        // 1. Constant series
        decimal[] constant = Enumerable.Repeat(123.456m, w).ToArray();
        AssertMatchesOracle(constant);

        // 2. High tie density (staircase quantized slopes: many exact ties)
        var rnd = new Random(99 + w);
        decimal[] tied = new decimal[w];
        for (int i = 0; i < w; i++)
        {
            tied[i] = 100m + ((i / 3) * 0.5m) + (rnd.Next(0, 3) * 0.25m);
        }
        AssertMatchesOracle(tied);

        // 3. Linear plus outliers
        decimal[] linearOutliers = new decimal[w];
        for (int i = 0; i < w; i++)
        {
            linearOutliers[i] = 50m + (1.25m * i) + (i % 7 == 0 ? 40m : 0m);
        }
        AssertMatchesOracle(linearOutliers);

        // 4. Very small scale decimals (1e-12)
        decimal[] micro = new decimal[w];
        for (int i = 0; i < w; i++)
        {
            micro[i] = 0.000001m + (i * 0.000000000003m) + (rnd.Next(-5, 6) * 1e-12m);
        }
        AssertMatchesOracle(micro);

        // 5. Large scale decimals (1e9)
        decimal[] macro = new decimal[w];
        for (int i = 0; i < w; i++)
        {
            macro[i] = 1_000_000_000m + (i * 12345.67m) + (rnd.Next(-100, 101) * 100m);
        }
        AssertMatchesOracle(macro);
    }

    [Fact]
    public void ScalableTheilSenSlope_MatchesOracleWithGappedOffsets()
    {
        int[] offsets = { 0, 2, 5, 6, 10, 13, 19, 25, 31, 40, 44, 51, 59, 62, 70, 75, 81, 88, 92, 100, 105, 111, 120, 128, 135, 142, 150, 155, 162, 170, 179, 185, 190, 200, 211 };
        var rnd = new Random(404);
        decimal[] values = offsets.Select(x => 50m + (0.375m * x) + Math.Round((decimal)((rnd.NextDouble() - 0.5) * 4.0), 3)).ToArray();

        // Oracle via exact pair slopes
        var allSlopes = new List<decimal>();
        for (int i = 0; i < offsets.Length - 1; i++)
        {
            for (int j = i + 1; j < offsets.Length; j++)
            {
                allSlopes.Add((values[j] - values[i]) / (offsets[j] - offsets[i]));
            }
        }
        allSlopes.Sort();
        int m = allSlopes.Count;
        decimal oracleSlope = (m & 1) == 1 ? allSlopes[m / 2] : (allSlopes[(m / 2) - 1] + allSlopes[m / 2]) / 2m;

        Assert.True(RobustRegressionMath.TryTheilSenSlopeScalable(offsets, values, out decimal scalableSlope));
        Assert.Equal(oracleSlope, scalableSlope);
    }

    [Fact]
    public void ScalableTheilSen_ExceedsLegacyHardCap500_AndHonorsCancellation()
    {
        int w = 750;
        decimal[] window = new decimal[w];
        for (int i = 0; i < w; i++)
        {
            window[i] = 200m + (1.5m * i) + (i % 11 == 0 ? 15m : 0m);
        }

        Assert.True(RobustRegressionMath.TryFitScalableTheilSen(window, out RobustLine line, maxWindowLength: 1000));
        Assert.InRange(line.Slope, 1.49m, 1.51m);

        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            RobustRegressionMath.TryFitScalableTheilSen(window, out _, maxWindowLength: 1000, cts.Token));
    }

    [Fact]
    public void ScalableTheilSenSlope_IsTranslationInvariantUnderLargeOffsetsAndExtremeIntRange()
    {
        int[] baseOffsets = new int[40];
        for (int i = 0; i < baseOffsets.Length; i++)
        {
            baseOffsets[i] = (i * 5) + (i % 3);
        }

        const int shift = 1_000_000_000;
        int[] shiftedOffsets = baseOffsets.Select(x => x + shift).ToArray();
        var rnd = new Random(512);
        decimal[] values = baseOffsets.Select(x => 25m + (0.125m * x) + Math.Round((decimal)(rnd.NextDouble() * 3.0), 4)).ToArray();

        Assert.True(RobustRegressionMath.TryTheilSenSlopeScalable(baseOffsets, values, out decimal baseSlope));
        Assert.True(RobustRegressionMath.TryTheilSenSlopeScalable(shiftedOffsets, values, out decimal shiftedSlope));
        Assert.Equal(baseSlope, shiftedSlope);

        // Extreme int.MinValue .. int.MaxValue gaps across n >= 33 elements remain dx > 0 and overflow-safe.
        int[] extremeOffsets = new int[36];
        decimal[] extremeValues = new decimal[36];
        for (int i = 0; i < extremeOffsets.Length; i++)
        {
            extremeOffsets[i] = checked((int)(int.MinValue + (i * 110_000_000L)));
            extremeValues[i] = 1_000m + (i * 0.5m);
        }

        Assert.True(RobustRegressionMath.TryTheilSenSlopeScalable(extremeOffsets, extremeValues, out decimal extremeSlope));
        Assert.True(extremeSlope > 0m);
    }

    [Fact]
    public void ScalableTheilSen_ExactRationalOneThirdTieAndExpandedBandAbove512()
    {
        // > 512 collinear pairs with repeating decimal slope 1m/3m alongside noisy tails (sLo < 1/3 < sHi).
        int w = 70;
        decimal[] window = new decimal[w];
        for (int i = 0; i < w; i++)
        {
            window[i] = i < 45
                ? 100m + (i / 3m)
                : 100m + (i / 3m) + ((i % 2 == 0 ? 1m : -1m) * 5m);
        }

        AssertMatchesOracle(window);

        // Dense near-tie window producing 512 < span <= 65,536 inside narrowed bracket.
        int wMedium = 70;
        decimal[] nearTies = new decimal[wMedium];
        for (int i = 0; i < wMedium; i++)
        {
            nearTies[i] = 100m * i + (i % 7) * 1e-22m + (i == 0 ? 1m : 0m);
        }
        AssertMatchesOracle(nearTies);
    }

    [Fact]
    public void ScalableTheilSen_Above65536Pairs_DistinguishesUniformTiesFromDenseDistinctCluster()
    {
        // Case 1: > 65,536 uniform identical slopes (399 * 398 / 2 = 79,401 identical pairs at 0.25m) + 1 outlier.
        int wUniform = 400;
        decimal[] uniformWithOutlier = new decimal[wUniform];
        uniformWithOutlier[0] = 1000m;
        for (int i = 1; i < wUniform; i++)
        {
            uniformWithOutlier[i] = 100m + (0.25m * i);
        }

        Assert.True(RobustRegressionMath.TryFitScalableTheilSen(uniformWithOutlier, out RobustLine uniformLine, maxWindowLength: 1000));
        Assert.Equal(0.25m, uniformLine.Slope);

        // Case 2: > 65,536 distinct slopes tightly clustered inside [wideLo, wideHi] (420 * 419 / 2 = 87,990 pairs).
        int wDense = 420;
        decimal[] denseCluster = new decimal[wDense];
        for (int i = 0; i < wDense; i++)
        {
            long noise = ((i * 73L) + ((long)i * i * 17L)) % 997L;
            denseCluster[i] = (100m * i) + (noise * 1e-25m);
        }

        Assert.False(RobustRegressionMath.TryFitScalableTheilSen(denseCluster, out _, maxWindowLength: 1000));
    }

    private static void AssertMatchesOracle(decimal[] window)
    {
        decimal[] scratch = new decimal[RobustRegressionMath.ScratchLength(window.Length, siegel: false)];
        Assert.True(RobustRegressionMath.TryFit(window, siegel: false, scratch, 70, out RobustLine oracleLine));
        Assert.True(RobustRegressionMath.TryFitScalableTheilSen(window, out RobustLine scalableLine, maxWindowLength: 70));
        Assert.Equal(oracleLine, scalableLine);
    }
}
