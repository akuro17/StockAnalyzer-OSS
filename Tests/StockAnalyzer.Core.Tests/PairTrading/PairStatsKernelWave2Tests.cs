#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairStatsKernelWave2Tests
{
    private const double GoldenTolerance = 1e-4;

    private static ReferenceFixture LoadReferenceFixture()
    {
        string path = Path.Combine(
            AppContext.BaseDirectory,
            "Assets",
            "PairTrading",
            "reference_fixture_seed2026_t252.json");

        Assert.True(File.Exists(path), $"Reference fixture not found at '{path}'.");
        string json = File.ReadAllText(path);
        ReferenceFixture? fixture = JsonSerializer.Deserialize<ReferenceFixture>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(fixture);
        return fixture!;
    }

    private static double[] GenerateLcgStandardNormals(int seed, int count)
    {
        long state = seed;
        var output = new double[count];
        int idx = 0;

        while (idx < count)
        {
            state = (1103515245L * state + 12345L) & 0x7FFFFFFFL;
            double u1 = Math.Max(1e-12, state / 2147483648.0);
            state = (1103515245L * state + 12345L) & 0x7FFFFFFFL;
            double u2 = state / 2147483648.0;

            double r = Math.Sqrt(-2.0 * Math.Log(u1));
            double theta = 2.0 * Math.PI * u2;
            output[idx++] = r * Math.Cos(theta);
            if (idx < count)
            {
                output[idx++] = r * Math.Sin(theta);
            }
        }

        return output;
    }

    private static double[] ComputeOlsResiduals(ReadOnlySpan<double> y, ReadOnlySpan<double> x, out double alpha, out double beta)
    {
        int n = y.Length;
        double meanX = 0.0;
        double meanY = 0.0;
        for (int i = 0; i < n; i++)
        {
            meanX += x[i];
            meanY += y[i];
        }

        meanX /= n;
        meanY /= n;

        double sxx = 0.0;
        double sxy = 0.0;
        for (int i = 0; i < n; i++)
        {
            double dx = x[i] - meanX;
            double dy = y[i] - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
        }

        beta = sxy / sxx;
        alpha = meanY - (beta * meanX);

        var residuals = new double[n];
        for (int i = 0; i < n; i++)
        {
            residuals[i] = y[i] - (alpha + (beta * x[i]));
        }

        return residuals;
    }

    // -------------------------------------------------------------------------
    // Spec I.1 Fixture Cross-Verification (Wave 1 + Wave 2)
    // -------------------------------------------------------------------------

    [Fact]
    public void ReferenceFixture_Seed2026_MatchesAllWave1AndWave2GoldenValues()
    {
        ReferenceFixture fixture = LoadReferenceFixture();
        Assert.Equal(252, fixture.SampleSize);
        Assert.Equal(252, fixture.LogPriceA.Length);
        Assert.Equal(252, fixture.LogPriceB.Length);
        Assert.Equal(252, fixture.PriceA.Length);
        Assert.Equal(252, fixture.PriceB.Length);
        Assert.Equal(252, fixture.TradingDates.Length);

        for (int i = 0; i < fixture.SampleSize; i++)
        {
            Assert.Equal(Math.Exp(fixture.LogPriceA[i]), fixture.PriceA[i], 6);
            Assert.Equal(Math.Exp(fixture.LogPriceB[i]), fixture.PriceB[i], 6);
        }

        // Wave 1: Engle-Granger & KPSS
        EngleGrangerResult eg = EngleGrangerKernel.RunBidirectional(fixture.LogPriceA, fixture.LogPriceB);
        Assert.True(eg.YOnX.Intercept.HasValue);
        Assert.True(eg.YOnX.HedgeRatio.HasValue);
        Assert.True(eg.YOnX.AdfStatistic.HasValue);
        Assert.True(eg.YOnX.RawPValue.HasValue);
        Assert.InRange(Math.Abs(eg.YOnX.Intercept.Value!.Value - fixture.Golden.OlsAlpha), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(eg.YOnX.HedgeRatio.Value!.Value - fixture.Golden.OlsBeta), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(eg.YOnX.AdfStatistic.Value!.Value - fixture.Golden.EgTStat), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(eg.YOnX.RawPValue.Value!.Value - fixture.Golden.EgPValue), 0.0, GoldenTolerance);

        double[] olsResiduals = ComputeOlsResiduals(fixture.LogPriceA, fixture.LogPriceB, out _, out _);
        KpssResult kpss = KpssKernel.ComputeLevelStationarity(olsResiduals);
        Assert.True(kpss.Statistic.HasValue);
        Assert.True(kpss.PValue.HasValue);
        Assert.InRange(Math.Abs(kpss.Statistic.Value!.Value - fixture.Golden.KpssStat), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(kpss.PValue.Value!.Value - fixture.Golden.KpssPValue), 0.0, GoldenTolerance);
        Assert.Equal(fixture.Golden.KpssLags, kpss.Bandwidth);
        Assert.Equal(fixture.Golden.KpssTruncated, kpss.IsPValueTruncated);

        // Wave 2: Johansen (k = 1)
        JohansenResult joh = JohansenKernel.RunBivariate(fixture.LogPriceA, fixture.LogPriceB);
        Assert.Equal(1, joh.ArDiffLags);
        Assert.Equal(0, joh.DeterministicOrder);
        Assert.Equal(250, joh.SampleSize);
        Assert.Equal(fixture.Golden.JohansenRank95, joh.CointegrationRank95);
        Assert.True(joh.TraceStatRank0.HasValue);
        Assert.True(joh.MaxEigenStatRank0.HasValue);
        Assert.True(joh.Rank1TraceStatistic.HasValue);
        Assert.True(joh.Rank1MaxEigenStatistic.HasValue);
        Assert.True(joh.NormalizedHedgeRatio.HasValue);
        Assert.InRange(Math.Abs(joh.TraceStatRank0.Value!.Value - fixture.Golden.JohansenTraceRank0), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(joh.MaxEigenStatRank0.Value!.Value - fixture.Golden.JohansenMaxEigenRank0), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(joh.Rank1TraceStatistic.Value!.Value - fixture.Golden.JohansenRank1TraceStat), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(joh.Rank1MaxEigenStatistic.Value!.Value - fixture.Golden.JohansenRank1MaxEigenStat), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(joh.NormalizedHedgeRatio.Value!.Value - fixture.Golden.JohansenHedgeRatio), 0.0, GoldenTolerance);

        // Wave 2: OU Half-Life
        OuHalfLifeResult ou = OuHalfLifeKernel.Estimate(olsResiduals);
        Assert.True(ou.IsMeanReverting);
        Assert.True(ou.Phi.HasValue);
        Assert.True(ou.HalfLifeTradingDays.HasValue);
        Assert.Equal(251, ou.SampleSize);
        Assert.InRange(Math.Abs(ou.Phi.Value!.Value - fixture.Golden.OuPhi), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(ou.HalfLifeTradingDays.Value!.Value - fixture.Golden.OuHalfLifeTradingDays), 0.0, GoldenTolerance);

        // Wave 2: OLS CUSUM on Spec I.1 (strong AR(1) phi=0.9158 -> stat=2.696 > 1.63)
        OlsCusumResult cusum = OlsCusumKernel.Compute(olsResiduals);
        Assert.True(cusum.IsRegimeBroken);
        Assert.True(cusum.MaxStatistic.HasValue);
        Assert.True(cusum.PValue.HasValue);
        Assert.Equal(OlsCusumKernel.CriticalValue5Percent, cusum.CriticalValue5Percent.Value!.Value, 10);
        Assert.Equal(252, cusum.SampleSize);
        Assert.InRange(Math.Abs(cusum.MaxStatistic.Value!.Value - fixture.Golden.CusumStat), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(cusum.PValue.Value!.Value - fixture.Golden.CusumPValue), 0.0, GoldenTolerance);
    }

    // -------------------------------------------------------------------------
    // JohansenKernel Tests
    // -------------------------------------------------------------------------

    [Fact]
    public void JohansenKernel_DetectsRank0OnIndependentRandomWalks()
    {
        double[] zA = GenerateLcgStandardNormals(101, 252);
        double[] zB = GenerateLcgStandardNormals(202, 252);
        var rwA = new double[252];
        var rwB = new double[252];
        double accA = 4.6;
        double accB = 4.6;
        for (int i = 0; i < 252; i++)
        {
            accA += zA[i] * 0.015;
            accB += zB[i] * 0.015;
            rwA[i] = accA;
            rwB[i] = accB;
        }

        JohansenResult result = JohansenKernel.RunBivariate(rwA, rwB, arDiffLags: 1);

        Assert.Equal(0, result.CointegrationRank95);
        Assert.True(result.TraceStatRank0.HasValue);
        Assert.True(result.MaxEigenStatRank0.HasValue);
        Assert.InRange(Math.Abs(result.TraceStatRank0.Value!.Value - 6.9430), 0.0, 1e-3);
        Assert.InRange(Math.Abs(result.MaxEigenStatRank0.Value!.Value - 5.5631), 0.0, 1e-3);
    }

    [Fact]
    public void JohansenKernel_DetectsRank2OnTwoStationarySeries()
    {
        double[] zA = GenerateLcgStandardNormals(303, 252);
        double[] zB = GenerateLcgStandardNormals(404, 252);
        var stA = new double[252];
        var stB = new double[252];
        for (int i = 1; i < 252; i++)
        {
            stA[i] = (0.4 * stA[i - 1]) + (zA[i] * 0.05);
            stB[i] = (0.4 * stB[i - 1]) + (zB[i] * 0.05);
        }

        JohansenResult result = JohansenKernel.RunBivariate(stA, stB, arDiffLags: 1);

        Assert.Equal(2, result.CointegrationRank95);
        Assert.True(result.TraceStatRank0.HasValue);
        Assert.True(result.Rank1TraceStatistic.HasValue);
        Assert.InRange(Math.Abs(result.TraceStatRank0.Value!.Value - 150.8886), 0.0, 1e-2);
        Assert.InRange(Math.Abs(result.Rank1TraceStatistic.Value!.Value - 61.0099), 0.0, 1e-2);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    public void JohansenKernel_SupportsValidLagRange(int arDiffLags)
    {
        ReferenceFixture fixture = LoadReferenceFixture();

        JohansenResult result = JohansenKernel.RunBivariate(fixture.LogPriceA, fixture.LogPriceB, arDiffLags);

        Assert.Equal(arDiffLags, result.ArDiffLags);
        Assert.Equal(fixture.SampleSize - arDiffLags - 1, result.SampleSize);
        Assert.True(result.TraceStatRank0.HasValue);
        Assert.True(result.MaxEigenStatRank0.HasValue);
        Assert.True(result.NormalizedHedgeRatio.HasValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(11)]
    public void JohansenKernel_ThrowsOnOutOfRangeArDiffLags(int invalidLags)
    {
        double[] a = [1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0];
        double[] b = [1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0];

        Assert.Throws<ArgumentOutOfRangeException>(() => JohansenKernel.RunBivariate(a, b, invalidLags));
    }

    [Fact]
    public void JohansenKernel_ReturnsUnassessedWithMachineReasonCodesOnDegenerateInputs()
    {
        JohansenResult mismatch = JohansenKernel.RunBivariate([1.0, 2.0, 3.0], [1.0, 2.0]);
        Assert.Equal(0, mismatch.CointegrationRank95);
        Assert.False(mismatch.TraceStatRank0.HasValue);
        Assert.Equal(JohansenKernel.LengthMismatchReason, mismatch.TraceStatRank0.Reason);

        JohansenResult tooShort = JohansenKernel.RunBivariate(
            [1.0, 1.1, 1.2, 1.3, 1.4, 1.5, 1.6],
            [2.0, 2.1, 2.2, 2.3, 2.4, 2.5, 2.6]);
        Assert.Equal(0, tooShort.CointegrationRank95);
        Assert.False(tooShort.TraceStatRank0.HasValue);
        Assert.Equal(JohansenKernel.InsufficientSampleReason, tooShort.TraceStatRank0.Reason);

        var withNaN = Enumerable.Range(0, 30).Select(i => (double)i).ToArray();
        var other = Enumerable.Range(0, 30).Select(i => i * 1.5).ToArray();
        withNaN[10] = double.NaN;
        JohansenResult nanResult = JohansenKernel.RunBivariate(withNaN, other);
        Assert.Equal(0, nanResult.CointegrationRank95);
        Assert.False(nanResult.TraceStatRank0.HasValue);
        Assert.Equal(JohansenKernel.NonFiniteInputReason, nanResult.TraceStatRank0.Reason);

        var constant = Enumerable.Repeat(4.5, 40).ToArray();
        var ramp = Enumerable.Range(0, 40).Select(i => 4.5 + (0.01 * i)).ToArray();
        JohansenResult singular = JohansenKernel.RunBivariate(constant, ramp);
        Assert.Equal(0, singular.CointegrationRank95);
        Assert.False(singular.TraceStatRank0.HasValue);
        Assert.False(singular.NormalizedHedgeRatio.HasValue);
    }

    // -------------------------------------------------------------------------
    // OuHalfLifeKernel Tests (T-BND-01)
    // -------------------------------------------------------------------------

    [Fact]
    public void OuHalfLifeKernel_ExactHalfLifeForDeterministicDecay()
    {
        var spread = new double[20];
        spread[0] = 10.0;
        for (int i = 1; i < spread.Length; i++)
        {
            spread[i] = 0.5 * spread[i - 1];
        }

        OuHalfLifeResult result = OuHalfLifeKernel.Estimate(spread);

        Assert.True(result.IsMeanReverting);
        Assert.True(result.Phi.HasValue);
        Assert.True(result.HalfLifeTradingDays.HasValue);
        Assert.Equal(0.5, result.Phi.Value!.Value, 10);
        Assert.Equal(1.0, result.HalfLifeTradingDays.Value!.Value, 10);
        Assert.Equal(19, result.SampleSize);
    }

    [Fact]
    public void OuHalfLifeKernel_BoundaryT_BND_01_RejectsZeroNegativeUnitExplosiveAndLargeOffsetConstant()
    {
        // Case 1: phi == 0.0 ([1, 0, -1, 0, ...] length 21)
        var zeroPhiSeries = new double[21];
        double[] cycle = [1.0, 0.0, -1.0, 0.0];
        for (int i = 0; i < zeroPhiSeries.Length; i++)
        {
            zeroPhiSeries[i] = cycle[i % 4];
        }

        OuHalfLifeResult zeroPhi = OuHalfLifeKernel.Estimate(zeroPhiSeries);
        Assert.False(zeroPhi.IsMeanReverting);
        Assert.True(zeroPhi.Phi.HasValue);
        Assert.Equal(0.0, zeroPhi.Phi.Value!.Value, 10);
        Assert.False(zeroPhi.HalfLifeTradingDays.HasValue);
        Assert.Equal(OuHalfLifeKernel.OscillatoryNegativePhiReason, zeroPhi.HalfLifeTradingDays.Reason);

        // Case 2: phi < 0 (alternating oscillation)
        var oscillating = Enumerable.Range(0, 30).Select(i => (i % 2 == 0) ? 1.0 : -1.0).ToArray();
        OuHalfLifeResult negPhi = OuHalfLifeKernel.Estimate(oscillating);
        Assert.False(negPhi.IsMeanReverting);
        Assert.True(negPhi.Phi.HasValue);
        Assert.True(negPhi.Phi.Value!.Value < 0.0);
        Assert.False(negPhi.HalfLifeTradingDays.HasValue);
        Assert.Equal(OuHalfLifeKernel.OscillatoryNegativePhiReason, negPhi.HalfLifeTradingDays.Reason);

        // Case 3: phi == 1.0 (linear drift S_t = S_{t-1} + 1)
        var linearDrift = Enumerable.Range(0, 30).Select(i => (double)i).ToArray();
        OuHalfLifeResult unitPhi = OuHalfLifeKernel.Estimate(linearDrift);
        Assert.False(unitPhi.IsMeanReverting);
        Assert.True(unitPhi.Phi.HasValue);
        Assert.Equal(1.0, unitPhi.Phi.Value!.Value, 10);
        Assert.False(unitPhi.HalfLifeTradingDays.HasValue);
        Assert.Equal(OuHalfLifeKernel.NonMeanRevertingPhiReason, unitPhi.HalfLifeTradingDays.Reason);

        // Case 4: phi > 1.0 (explosive S_t = 1.05 * S_{t-1})
        var explosive = new double[20];
        explosive[0] = 1.0;
        for (int i = 1; i < explosive.Length; i++)
        {
            explosive[i] = 1.05 * explosive[i - 1];
        }

        OuHalfLifeResult expPhi = OuHalfLifeKernel.Estimate(explosive);
        Assert.False(expPhi.IsMeanReverting);
        Assert.True(expPhi.Phi.HasValue);
        Assert.Equal(1.05, expPhi.Phi.Value!.Value, 10);
        Assert.False(expPhi.HalfLifeTradingDays.HasValue);
        Assert.Equal(OuHalfLifeKernel.NonMeanRevertingPhiReason, expPhi.HalfLifeTradingDays.Reason);

        // Case 5: Large-offset constant series (1e10 + 0.3) triggers ZERO_VARIANCE
        var largeOffsetConstant = Enumerable.Repeat(1e10 + 0.3, 30).ToArray();
        OuHalfLifeResult constResult = OuHalfLifeKernel.Estimate(largeOffsetConstant);
        Assert.False(constResult.IsMeanReverting);
        Assert.False(constResult.Phi.HasValue);
        Assert.Equal(OuHalfLifeKernel.ZeroVarianceReason, constResult.Phi.Reason);
        Assert.False(constResult.HalfLifeTradingDays.HasValue);
        Assert.Equal(OuHalfLifeKernel.ZeroVarianceReason, constResult.HalfLifeTradingDays.Reason);

        // Case 6: Too short (< 3) and NaN
        OuHalfLifeResult shortResult = OuHalfLifeKernel.Estimate([1.0, 2.0]);
        Assert.False(shortResult.IsMeanReverting);
        Assert.Equal(OuHalfLifeKernel.InsufficientSampleReason, shortResult.Phi.Reason);

        OuHalfLifeResult nanResult = OuHalfLifeKernel.Estimate([1.0, double.NaN, 2.0, 3.0]);
        Assert.False(nanResult.IsMeanReverting);
        Assert.Equal(OuHalfLifeKernel.NonFiniteInputReason, nanResult.Phi.Reason);
    }

    // -------------------------------------------------------------------------
    // LaggedZScoreKernel Tests (T-BND-02)
    // -------------------------------------------------------------------------

    [Fact]
    public void LaggedZScoreKernel_BoundaryT_BND_02_StrictlyLaggedAvoidsInclusiveAttenuationBias()
    {
        const int window = 20;
        double scale = Math.Sqrt(19.0 / 20.0);
        var spread = new double[window + 1];
        var dates = new DateOnly[window + 1];
        var startDate = new DateOnly(2025, 1, 2);

        for (int i = 0; i < window; i++)
        {
            spread[i] = (i % 2 == 0) ? scale : -scale;
            dates[i] = startDate.AddDays(i);
        }

        spread[window] = 3.0;
        dates[window] = startDate.AddDays(window);

        LaggedZScoreSnapshot[] laggedSeries = LaggedZScoreKernel.ComputeSeries(dates, spread, window);
        LaggedZScoreSnapshot[] inclusiveSeries = LaggedZScoreKernel.ComputeSeries(dates, spread, window, ZScoreWindowMode.Inclusive);

        for (int i = 0; i < window; i++)
        {
            Assert.True(laggedSeries[i].SpreadValue.HasValue);
            Assert.False(laggedSeries[i].LaggedMean.HasValue);
            Assert.False(laggedSeries[i].LaggedStdDev.HasValue);
            Assert.False(laggedSeries[i].ZScore.HasValue);
            Assert.Equal(LaggedZScoreKernel.InsufficientWarmupReason, laggedSeries[i].ZScore.Reason);
        }

        LaggedZScoreSnapshot laggedShock = laggedSeries[window];
        Assert.True(laggedShock.LaggedMean.HasValue);
        Assert.True(laggedShock.LaggedStdDev.HasValue);
        Assert.True(laggedShock.ZScore.HasValue);
        Assert.Equal(0.0, laggedShock.LaggedMean.Value!.Value, 10);
        Assert.Equal(1.0, laggedShock.LaggedStdDev.Value!.Value, 10);
        Assert.Equal(3.0, laggedShock.ZScore.Value!.Value, 10);

        LaggedZScoreSnapshot inclusiveShock = inclusiveSeries[window];
        Assert.True(inclusiveShock.ZScore.HasValue);
        Assert.InRange(Math.Abs(inclusiveShock.ZScore.Value!.Value - 2.438677), 0.0, 1e-4);
        Assert.True(laggedShock.ZScore.Value!.Value > inclusiveShock.ZScore.Value!.Value);
    }

    [Fact]
    public void LaggedZScoreKernel_EnforcesZeroStdDevGuardLargeOffsetAndCausalPrefixInvariance()
    {
        const int window = 5;
        var dates = Enumerable.Range(0, 12).Select(i => new DateOnly(2025, 2, 1).AddDays(i)).ToArray();

        // Large-offset constant prefix (1e10 + 0.3) must trigger ZERO_STDDEV_GUARD cleanly
        var constantSpread = new double[12];
        const double largeConstant = 1e10 + 0.3;
        for (int i = 0; i < 6; i++)
        {
            constantSpread[i] = largeConstant;
        }

        for (int i = 6; i < 12; i++)
        {
            constantSpread[i] = largeConstant + ((i - 5) * 0.1);
        }

        LaggedZScoreSnapshot[] snaps = LaggedZScoreKernel.ComputeSeries(dates, constantSpread, window);
        Assert.True(snaps[5].LaggedMean.HasValue);
        Assert.True(snaps[5].LaggedStdDev.HasValue);
        Assert.Equal(0.0, snaps[5].LaggedStdDev.Value!.Value, 12);
        Assert.False(snaps[5].ZScore.HasValue);
        Assert.Equal(LaggedZScoreKernel.ZeroStdDevGuardReason, snaps[5].ZScore.Reason);

        // Causal prefix invariance: mutating bars 9..11 must not change bars 0..8
        var mutatedSpread = (double[])constantSpread.Clone();
        mutatedSpread[9] = 999.0;
        mutatedSpread[10] = -888.0;
        mutatedSpread[11] = 777.0;

        LaggedZScoreSnapshot[] mutatedSnaps = LaggedZScoreKernel.ComputeSeries(dates, mutatedSpread, window);
        for (int i = 0; i <= 8; i++)
        {
            Assert.Equal(snaps[i], mutatedSnaps[i]);
        }
    }

    [Fact]
    public void LaggedZScoreKernel_ValidatesWindowModeAndBoundsUpfront()
    {
        DateOnly[] dates = [new DateOnly(2025, 1, 2), new DateOnly(2025, 1, 3)];
        double[] spread = [0.1, 0.2];
        var invalidMode = (ZScoreWindowMode)99;

        Assert.Throws<ArgumentOutOfRangeException>(() => LaggedZScoreKernel.ComputeSeries(dates, spread, window: 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => LaggedZScoreKernel.ComputeSeries(dates, spread, window: 253));
        Assert.Throws<ArgumentOutOfRangeException>(() => LaggedZScoreKernel.ComputeSeries(ReadOnlySpan<DateOnly>.Empty, ReadOnlySpan<double>.Empty, window: 5, mode: invalidMode));
        Assert.Throws<ArgumentOutOfRangeException>(() => LaggedZScoreKernel.ComputeAt(dates[0], [double.NaN], index: 0, window: 5, mode: invalidMode));
        Assert.Throws<ArgumentException>(() => LaggedZScoreKernel.ComputeSeries(dates, [0.1], window: 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => LaggedZScoreKernel.ComputeAt(dates[0], spread, index: -1, window: 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => LaggedZScoreKernel.ComputeAt(dates[0], spread, index: 2, window: 5));
    }

    // -------------------------------------------------------------------------
    // OlsCusumKernel Tests (T-STAT-03 & M3)
    // -------------------------------------------------------------------------

    [Fact]
    public void OlsCusumKernel_T_STAT_03_StableVsLevelShiftAtBar150()
    {
        // Independent low-autocorrelation stationary pair (LCG 505/606, T=252)
        double[] zX = GenerateLcgStandardNormals(505, 252);
        double[] zE = GenerateLcgStandardNormals(606, 252);
        var logB = new double[252];
        var logA = new double[252];
        double accB = Math.Log(1000.0);
        for (int i = 0; i < 252; i++)
        {
            accB += zX[i] * 0.015;
            logB[i] = accB;
            logA[i] = 0.2 + (1.25 * logB[i]) + (zE[i] * 0.010);
        }

        double[] cleanResiduals = ComputeOlsResiduals(logA, logB, out _, out _);
        OlsCusumResult cleanResult = OlsCusumKernel.Compute(cleanResiduals);

        Assert.False(cleanResult.IsRegimeBroken);
        Assert.True(cleanResult.MaxStatistic.HasValue);
        Assert.True(cleanResult.PValue.HasValue);
        Assert.True(cleanResult.PValue.Value!.Value > 0.10);
        Assert.InRange(Math.Abs(cleanResult.MaxStatistic.Value!.Value - 0.660051), 0.0, GoldenTolerance);
        Assert.InRange(Math.Abs(cleanResult.PValue.Value!.Value - 0.776282), 0.0, GoldenTolerance);

        double[] shiftedLogA = (double[])logA.Clone();
        for (int i = 150; i < shiftedLogA.Length; i++)
        {
            shiftedLogA[i] += 0.35;
        }

        double[] shiftedResiduals = ComputeOlsResiduals(shiftedLogA, logB, out _, out _);
        OlsCusumResult shiftedResult = OlsCusumKernel.Compute(shiftedResiduals);

        Assert.True(shiftedResult.IsRegimeBroken);
        Assert.True(shiftedResult.MaxStatistic.HasValue);
        Assert.True(shiftedResult.PValue.HasValue);
        Assert.True(shiftedResult.MaxStatistic.Value!.Value > OlsCusumKernel.CriticalValue1Percent);
        Assert.True(shiftedResult.PValue.Value!.Value < 0.01);
        Assert.InRange(Math.Abs(shiftedResult.MaxStatistic.Value!.Value - 5.689794), 0.0, GoldenTolerance);
    }

    [Fact]
    public void OlsCusumKernel_HandlesGuardsAndSmallStatisticKolmogorovFloor()
    {
        Assert.Equal(1.0, OlsCusumKernel.ComputeKolmogorovPValue(-0.5), 12);
        Assert.Equal(1.0, OlsCusumKernel.ComputeKolmogorovPValue(0.0), 12);
        Assert.Equal(1.0, OlsCusumKernel.ComputeKolmogorovPValue(0.001), 12);
        Assert.Equal(1.0, OlsCusumKernel.ComputeKolmogorovPValue(0.02), 12);
        Assert.Equal(1.0, OlsCusumKernel.ComputeKolmogorovPValue(0.20), 12);
        Assert.True(double.IsNaN(OlsCusumKernel.ComputeKolmogorovPValue(double.NaN)));

        OlsCusumResult shortRes = OlsCusumKernel.Compute([0.1, -0.1]);
        Assert.False(shortRes.MaxStatistic.HasValue);
        Assert.Equal(OlsCusumKernel.InsufficientSampleReason, shortRes.MaxStatistic.Reason);
        Assert.False(shortRes.IsRegimeBroken);

        OlsCusumResult zeroRes = OlsCusumKernel.Compute([0.0, 0.0, 0.0, 0.0, 0.0]);
        Assert.False(zeroRes.MaxStatistic.HasValue);
        Assert.Equal(OlsCusumKernel.ZeroVarianceReason, zeroRes.MaxStatistic.Reason);
        Assert.False(zeroRes.IsRegimeBroken);

        OlsCusumResult nanRes = OlsCusumKernel.Compute([0.1, double.PositiveInfinity, -0.1, 0.2]);
        Assert.False(nanRes.MaxStatistic.HasValue);
        Assert.Equal(OlsCusumKernel.NonFiniteInputReason, nanRes.MaxStatistic.Reason);
        Assert.False(nanRes.IsRegimeBroken);

        Assert.Throws<ArgumentOutOfRangeException>(() => OlsCusumKernel.Compute([0.1, -0.1, 0.2], degreesOfFreedom: -1));
    }

    // -------------------------------------------------------------------------
    // BhFdrKernel Tests (T-STAT-02, M1 & S4)
    // -------------------------------------------------------------------------

    [Fact]
    public void BhFdrKernel_StepUpMonotonicityAndDeterministicTieBreaking()
    {
        BhFdrInput[] inputs =
        [
            new(PairCanonicalKey.Create("AAA", "EEE"), 0.230),
            new(PairCanonicalKey.Create("AAA", "DDD"), 0.041),
            new(PairCanonicalKey.Create("AAA", "CCC"), 0.039),
            new(PairCanonicalKey.Create("AAA", "BBB"), 0.008),
            new(PairCanonicalKey.Create("AAA", "AAB"), 0.001)
        ];

        BhFdrResultItem[] results = BhFdrKernel.Apply(inputs, alpha: 0.05);

        Assert.Equal(5, results.Length);
        Assert.Equal("AAA__AAB", results[0].Pair.PairId);
        Assert.Equal(1, results[0].Rank);
        Assert.Equal(0.005, results[0].AdjustedQValue, 10);
        Assert.True(results[0].IsSignificant);

        Assert.Equal("AAA__BBB", results[1].Pair.PairId);
        Assert.Equal(2, results[1].Rank);
        Assert.Equal(0.020, results[1].AdjustedQValue, 10);
        Assert.True(results[1].IsSignificant);

        // Rank 3 raw (0.039 * 5/3 = 0.065) is pulled down to Rank 4 (0.041 * 5/4 = 0.05125)
        Assert.Equal("AAA__CCC", results[2].Pair.PairId);
        Assert.Equal(3, results[2].Rank);
        Assert.Equal(0.05125, results[2].AdjustedQValue, 10);
        Assert.False(results[2].IsSignificant);

        Assert.Equal("AAA__DDD", results[3].Pair.PairId);
        Assert.Equal(4, results[3].Rank);
        Assert.Equal(0.05125, results[3].AdjustedQValue, 10);
        Assert.False(results[3].IsSignificant);

        Assert.Equal("AAA__EEE", results[4].Pair.PairId);
        Assert.Equal(5, results[4].Rank);
        Assert.Equal(0.230, results[4].AdjustedQValue, 10);
        Assert.False(results[4].IsSignificant);

        // Verify deterministic ordinal PairId tie-break when RawPValue is identical
        BhFdrInput[] tied =
        [
            new(PairCanonicalKey.Create("MSFT", "NVDA"), 0.010),
            new(PairCanonicalKey.Create("AAPL", "GOOG"), 0.010),
            new(PairCanonicalKey.Create("AMZN", "META"), 0.010)
        ];

        BhFdrResultItem[] tiedResults = BhFdrKernel.Apply(tied, alpha: 0.05);
        Assert.Equal("AAPL__GOOG", tiedResults[0].Pair.PairId);
        Assert.Equal("AMZN__META", tiedResults[1].Pair.PairId);
        Assert.Equal("MSFT__NVDA", tiedResults[2].Pair.PairId);
        Assert.All(tiedResults, item => Assert.Equal(0.010, item.AdjustedQValue, 10));
    }

    [Fact]
    public void BhFdrKernel_T_STAT_02_Null500PairUniverseControlsFalseDiscoveries()
    {
        const int pairCount = 500;
        var inputs = new BhFdrInput[pairCount];
        long state = 2026;
        for (int i = 0; i < pairCount; i++)
        {
            state = (1103515245L * state + 12345L) & 0x7FFFFFFFL;
            double uniformP = (state + 0.5) / 2147483648.0;
            inputs[i] = new BhFdrInput(PairCanonicalKey.Create($"S{i:D3}", $"T{i:D3}"), uniformP);
        }

        BhFdrResultItem[] results = BhFdrKernel.Apply(inputs, PairTradingDefaults.DefaultBhFdrAlpha);

        int rawUnder005 = results.Count(r => r.RawPValue < 0.05);
        Assert.InRange(rawUnder005, 15, 35);
        Assert.Equal(26, rawUnder005);
        Assert.Equal(pairCount, results.Length);
        Assert.Equal(0, results.Count(r => r.IsSignificant));
        Assert.InRange(Math.Abs(results[0].RawPValue - 0.001082), 0.0, 1e-4);
        Assert.InRange(Math.Abs(results[0].AdjustedQValue - 0.540914), 0.0, 1e-4);

        for (int i = 1; i < results.Length; i++)
        {
            Assert.True(results[i].AdjustedQValue >= results[i - 1].AdjustedQValue);
            Assert.Equal(i + 1, results[i].Rank);
        }
    }

    [Fact]
    public void BhFdrKernel_HandlesEmptySingleDuplicateAndInvalidInputs()
    {
        BhFdrResultItem[] empty = BhFdrKernel.Apply(ReadOnlySpan<BhFdrInput>.Empty);
        Assert.Empty(empty);

        BhFdrResultItem[] single = BhFdrKernel.Apply([new BhFdrInput(PairCanonicalKey.Create("AAPL", "MSFT"), 0.03)], alpha: 0.05);
        Assert.Single(single);
        Assert.Equal(1, single[0].Rank);
        Assert.Equal(0.03, single[0].AdjustedQValue, 12);
        Assert.True(single[0].IsSignificant);

        // Duplicate PairCanonicalKey (even with reversed input order) throws ArgumentException
        BhFdrInput[] duplicateInputs =
        [
            new(PairCanonicalKey.Create("AAPL", "MSFT"), 0.01),
            new(PairCanonicalKey.Create("MSFT", "AAPL"), 0.02)
        ];
        Assert.Throws<ArgumentException>(() => BhFdrKernel.Apply(duplicateInputs));

        // Invalid alpha
        Assert.Throws<ArgumentOutOfRangeException>(() => BhFdrKernel.Apply(ReadOnlySpan<BhFdrInput>.Empty, alpha: 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BhFdrKernel.Apply(ReadOnlySpan<BhFdrInput>.Empty, alpha: 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BhFdrKernel.Apply(ReadOnlySpan<BhFdrInput>.Empty, alpha: double.NaN));

        // Invalid raw p-values
        PairCanonicalKey key = PairCanonicalKey.Create("AAPL", "MSFT");
        Assert.Throws<ArgumentOutOfRangeException>(() => BhFdrKernel.Apply([new BhFdrInput(key, -0.01)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => BhFdrKernel.Apply([new BhFdrInput(key, 1.01)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => BhFdrKernel.Apply([new BhFdrInput(key, double.NaN)]));
    }

    // -------------------------------------------------------------------------
    // Fixture JSON DTOs (private to test class)
    // -------------------------------------------------------------------------

    private sealed class ReferenceFixture
    {
        [JsonPropertyName("seed")]
        public int Seed { get; set; }

        [JsonPropertyName("sampleSize")]
        public int SampleSize { get; set; }

        [JsonPropertyName("tradingDates")]
        public string[] TradingDates { get; set; } = Array.Empty<string>();

        [JsonPropertyName("logPriceA")]
        public double[] LogPriceA { get; set; } = Array.Empty<double>();

        [JsonPropertyName("logPriceB")]
        public double[] LogPriceB { get; set; } = Array.Empty<double>();

        [JsonPropertyName("priceA")]
        public double[] PriceA { get; set; } = Array.Empty<double>();

        [JsonPropertyName("priceB")]
        public double[] PriceB { get; set; } = Array.Empty<double>();

        [JsonPropertyName("golden")]
        public FixtureGolden Golden { get; set; } = new();
    }

    private sealed class FixtureGolden
    {
        [JsonPropertyName("olsAlpha")]
        public double OlsAlpha { get; set; }

        [JsonPropertyName("olsBeta")]
        public double OlsBeta { get; set; }

        [JsonPropertyName("egTStat")]
        public double EgTStat { get; set; }

        [JsonPropertyName("egPValue")]
        public double EgPValue { get; set; }

        [JsonPropertyName("kpssStat")]
        public double KpssStat { get; set; }

        [JsonPropertyName("kpssPValue")]
        public double KpssPValue { get; set; }

        [JsonPropertyName("kpssLags")]
        public int KpssLags { get; set; }

        [JsonPropertyName("kpssTruncated")]
        public bool KpssTruncated { get; set; }

        [JsonPropertyName("johansenRank95")]
        public int JohansenRank95 { get; set; }

        [JsonPropertyName("johansenTraceRank0")]
        public double JohansenTraceRank0 { get; set; }

        [JsonPropertyName("johansenMaxEigenRank0")]
        public double JohansenMaxEigenRank0 { get; set; }

        [JsonPropertyName("johansenRank1TraceStat")]
        public double JohansenRank1TraceStat { get; set; }

        [JsonPropertyName("johansenRank1MaxEigenStat")]
        public double JohansenRank1MaxEigenStat { get; set; }

        [JsonPropertyName("johansenHedgeRatio")]
        public double JohansenHedgeRatio { get; set; }

        [JsonPropertyName("ouPhi")]
        public double OuPhi { get; set; }

        [JsonPropertyName("ouHalfLifeTradingDays")]
        public double OuHalfLifeTradingDays { get; set; }

        [JsonPropertyName("cusumStat")]
        public double CusumStat { get; set; }

        [JsonPropertyName("cusumPValue")]
        public double CusumPValue { get; set; }
    }
}
