#nullable enable

using System;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class PairStatsKernelWave1Tests
{
    [Fact]
    public void MacKinnonTables_CriticalValues_MatchMacKinnon2010ForN1AndN2()
    {
        // N = 1, 5%, T = 100: -2.86154 - 2.8903/100 - 4.234/10000 - 40.040/1000000
        double expectedN1T100 = -2.86154 - (2.8903 / 100.0) - (4.234 / 10000.0) - (40.040 / 1000000.0);
        double actualN1T100 = MacKinnonTables.GetCriticalValue(1, MacKinnonSignificanceLevel.FivePercent, 100);
        Assert.Equal(expectedN1T100, actualN1T100, precision: 12);

        // N = 2, 5%, T = 250: -3.33613 - 6.1101/250 - 6.823/62500
        double expectedN2T250 = -3.33613 - (6.1101 / 250.0) - (6.823 / 62500.0);
        double actualN2T250 = MacKinnonTables.GetCriticalValue(2, MacKinnonSignificanceLevel.FivePercent, 250);
        Assert.Equal(expectedN2T250, actualN2T250, precision: 12);

        // Ordering: 1% < 5% < 10% and N = 2 is more negative than N = 1.
        double n1One = MacKinnonTables.GetAsymptoticCriticalValue(1, MacKinnonSignificanceLevel.OnePercent);
        double n1Five = MacKinnonTables.GetAsymptoticCriticalValue(1, MacKinnonSignificanceLevel.FivePercent);
        double n1Ten = MacKinnonTables.GetAsymptoticCriticalValue(1, MacKinnonSignificanceLevel.TenPercent);
        double n2Five = MacKinnonTables.GetAsymptoticCriticalValue(2, MacKinnonSignificanceLevel.FivePercent);

        Assert.True(n1One < n1Five && n1Five < n1Ten);
        Assert.True(n2Five < n1Five);
    }

    [Theory]
    [InlineData(1, 1, 0.01)]
    [InlineData(1, 5, 0.05)]
    [InlineData(1, 10, 0.10)]
    [InlineData(2, 1, 0.01)]
    [InlineData(2, 5, 0.05)]
    [InlineData(2, 10, 0.10)]
    public void MacKinnonTables_PValues_AlignWithAsymptoticCriticalValues(
        int numVariables,
        int significancePercent,
        double expectedAlpha)
    {
        MacKinnonSignificanceLevel level = (MacKinnonSignificanceLevel)significancePercent;
        double cv = MacKinnonTables.GetAsymptoticCriticalValue(numVariables, level);
        double p = MacKinnonTables.GetPValue(cv, numVariables);
        Assert.InRange(Math.Abs(p - expectedAlpha), 0.0, 5e-4);
    }

    [Fact]
    public void MacKinnonTables_PValues_ClampExtremesAndValidateArguments()
    {
        Assert.Equal(0.0, MacKinnonTables.GetPValue(-25.0, 1));
        Assert.Equal(1.0, MacKinnonTables.GetPValue(5.0, 1));
        Assert.Equal(0.0, MacKinnonTables.GetPValue(-25.0, 2));
        Assert.Equal(1.0, MacKinnonTables.GetPValue(2.0, 2));
        Assert.True(double.IsNaN(MacKinnonTables.GetPValue(double.NaN, 1)));

        Assert.Throws<ArgumentOutOfRangeException>(() => MacKinnonTables.GetPValue(-3.0, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => MacKinnonTables.GetCriticalValue(1, MacKinnonSignificanceLevel.FivePercent, 0));
    }

    [Fact]
    public void EngleGrangerKernel_UnitRootPrecheck_IdentifiesRandomWalkAsI1AndWhiteNoiseAsI0()
    {
        double[] randomWalk = GenerateRandomWalk(300, seed: 42);
        UnitRootPrecheckResult rwResult = EngleGrangerKernel.RunUnitRootPrecheck("  AAPL  ", randomWalk);

        Assert.Equal("AAPL", rwResult.Symbol);
        Assert.Equal(300, rwResult.SampleSize);
        Assert.True(rwResult.LevelAdfStatistic.HasValue);
        Assert.True(rwResult.LevelAdfPValue.HasValue);
        Assert.True(rwResult.DiffAdfStatistic.HasValue);
        Assert.True(rwResult.DiffAdfPValue.HasValue);
        Assert.True(rwResult.IsIntegratedOrderOne);
        Assert.True(rwResult.LevelAdfPValue.Value!.Value > 0.05);
        Assert.True(rwResult.DiffAdfPValue.Value!.Value <= 0.05);

        double[] stationary = GenerateAr1(300, phi: 0.3, seed: 101);
        UnitRootPrecheckResult i0Result = EngleGrangerKernel.RunUnitRootPrecheck("MSFT", stationary);

        Assert.True(i0Result.LevelAdfPValue.HasValue);
        Assert.False(i0Result.IsIntegratedOrderOne);
        Assert.True(i0Result.LevelAdfPValue.Value!.Value <= 0.05);
    }

    [Fact]
    public void EngleGrangerKernel_CommonSampleAic_SelectsHigherLagForPersistentDiffDynamics()
    {
        // Construct stationary series with strong AR(2) dynamics in first differences.
        double[] series = new double[350];
        double[] eps = GenerateGaussian(350, seed: 77);
        for (int t = 3; t < series.Length; t++)
        {
            double dy1 = series[t - 1] - series[t - 2];
            double dy2 = series[t - 2] - series[t - 3];
            series[t] = series[t - 1] - (0.35 * series[t - 1]) + (0.45 * dy1) - (0.35 * dy2) + eps[t];
        }

        AdfEstimationResult adf = EngleGrangerKernel.RunAdfWithCommonSampleAic(
            series,
            includeConstant: true,
            macKinnonVariables: 1,
            maxLagOverride: 6);

        Assert.True(adf.Succeeded);
        Assert.InRange(adf.SelectedLag, 2, 6);
        Assert.True(adf.PValue <= 0.05);
    }

    [Fact]
    public void EngleGrangerKernel_Bidirectional_DetectsCointegratedPairAndAppliesBonferroni()
    {
        const int n = 320;
        double[] x = GenerateRandomWalk(n, seed: 13);
        double[] spread = GenerateAr1(n, phi: 0.45, seed: 29);
        double[] y = new double[n];
        for (int i = 0; i < n; i++)
        {
            y[i] = 2.5 + (1.75 * x[i]) + (0.25 * spread[i]);
        }

        EngleGrangerResult result = EngleGrangerKernel.RunBidirectional(y, x);

        Assert.True(result.YOnX.HedgeRatio.HasValue);
        Assert.True(result.XOnY.HedgeRatio.HasValue);
        Assert.True(result.YOnX.RawPValue.HasValue);
        Assert.True(result.XOnY.RawPValue.HasValue);
        Assert.True(result.YOnX.CriticalValue5Percent.HasValue);
        Assert.True(result.BonferroniPValue.HasValue);

        Assert.InRange(result.YOnX.HedgeRatio.Value!.Value, 1.65, 1.85);
        Assert.InRange(result.XOnY.HedgeRatio.Value!.Value, 0.50, 0.65);

        double expectedBonferroni = Math.Min(
            1.0,
            2.0 * Math.Min(result.YOnX.RawPValue.Value!.Value, result.XOnY.RawPValue.Value!.Value));
        Assert.Equal(expectedBonferroni, result.BonferroniPValue.Value!.Value, precision: 12);
        Assert.True(result.PassesAtAlpha5Percent);
    }

    [Fact]
    public void EngleGrangerKernel_Bidirectional_RejectsSpuriousIndependentRandomWalks()
    {
        double[] x = GenerateRandomWalk(260, seed: 1001);
        double[] y = GenerateRandomWalk(260, seed: 2002);

        EngleGrangerResult result = EngleGrangerKernel.RunBidirectional(y, x);

        Assert.True(result.BonferroniPValue.HasValue);
        Assert.False(result.PassesAtAlpha5Percent);
        Assert.True(result.BonferroniPValue.Value!.Value > 0.05);
    }

    [Fact]
    public void EngleGrangerKernel_HandlesDegenerateAndInvalidInputsWithoutThrowing()
    {
        // Short sample (< 30)
        double[] shortY = new double[20];
        double[] shortX = new double[20];
        EngleGrangerResult shortResult = EngleGrangerKernel.RunBidirectional(shortY, shortX);
        Assert.False(shortResult.BonferroniPValue.HasValue);
        Assert.Equal(HonestValueStatus.Unassessed, shortResult.BonferroniPValue.Status);
        Assert.False(shortResult.PassesAtAlpha5Percent);

        // Constant series
        double[] constSeries = new double[60];
        Array.Fill(constSeries, 100.0);
        double[] rw = GenerateRandomWalk(60, seed: 5);
        EngleGrangerResult constResult = EngleGrangerKernel.RunBidirectional(constSeries, rw);
        Assert.False(constResult.BonferroniPValue.HasValue);
        Assert.False(constResult.PassesAtAlpha5Percent);

        // Exact collinearity (zero residuals)
        double[] exactY = new double[60];
        for (int i = 0; i < 60; i++)
        {
            exactY[i] = 3.0 + (2.0 * rw[i]);
        }

        EngleGrangerResult collinearResult = EngleGrangerKernel.RunBidirectional(exactY, rw);
        Assert.False(collinearResult.BonferroniPValue.HasValue);
        Assert.False(collinearResult.PassesAtAlpha5Percent);

        // NaN input
        double[] nanSeries = (double[])rw.Clone();
        nanSeries[10] = double.NaN;
        EngleGrangerResult nanResult = EngleGrangerKernel.RunBidirectional(nanSeries, rw);
        Assert.False(nanResult.BonferroniPValue.HasValue);
        Assert.Equal(HonestValueStatus.Unassessed, nanResult.BonferroniPValue.Status);
    }

    [Fact]
    public void EngleGrangerKernel_HandlesBoundaryLengthsAndNegativeMaxLagOverride()
    {
        // L = 30 boundary (first-difference length = 29).
        double[] minSeries = GenerateRandomWalk(PairTradingDefaults.MinEngleGrangerSampleSize, seed: 99);
        UnitRootPrecheckResult minPrecheck = EngleGrangerKernel.RunUnitRootPrecheck("SPY", minSeries);
        Assert.Equal(30, minPrecheck.SampleSize);
        Assert.True(minPrecheck.LevelAdfStatistic.HasValue);
        Assert.True(minPrecheck.DiffAdfStatistic.HasValue);

        // L = 1501 (> MaxEngleGrangerSampleSize = 1500) must clamp lag without throwing.
        const int longLength = PairTradingDefaults.MaxEngleGrangerSampleSize + 1;
        double[] longX = GenerateRandomWalk(longLength, seed: 123);
        double[] longSpread = GenerateAr1(longLength, phi: 0.4, seed: 456);
        double[] longY = new double[longLength];
        for (int i = 0; i < longLength; i++)
        {
            longY[i] = 1.0 + (1.2 * longX[i]) + (0.2 * longSpread[i]);
        }

        UnitRootPrecheckResult longPrecheck = EngleGrangerKernel.RunUnitRootPrecheck("QQQ", longX);
        Assert.Equal(longLength, longPrecheck.SampleSize);
        Assert.True(longPrecheck.LevelAdfStatistic.HasValue);
        Assert.True(longPrecheck.DiffAdfStatistic.HasValue);

        EngleGrangerResult longEg = EngleGrangerKernel.RunBidirectional(longY, longX);
        Assert.True(longEg.BonferroniPValue.HasValue);
        Assert.True(longEg.PassesAtAlpha5Percent);

        // Negative maxLagOverride throws ArgumentOutOfRangeException.
        Assert.Throws<ArgumentOutOfRangeException>(() => EngleGrangerKernel.RunUnitRootPrecheck("SPY", minSeries, maxLagOverride: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => EngleGrangerKernel.RunBidirectional(minSeries, minSeries, maxLagOverride: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => EngleGrangerKernel.RunAdfWithCommonSampleAic(minSeries, true, 1, maxLagOverride: -1));
    }

    [Fact]
    public void KpssKernel_DistinguishesStationarySeriesFromRandomWalkAndClampsPValues()
    {
        double[] stationary = GenerateGaussian(300, seed: 55);
        KpssResult statResult = KpssKernel.ComputeLevelStationarity(stationary);

        Assert.True(statResult.Statistic.HasValue);
        Assert.True(statResult.PValue.HasValue);
        Assert.False(statResult.RejectsStationarityAt5Percent);
        Assert.InRange(statResult.PValue.Value!.Value, 0.05, 0.10);
        Assert.True(statResult.Bandwidth >= 0);

        double[] randomWalk = GenerateRandomWalk(300, seed: 88);
        KpssResult rwResult = KpssKernel.ComputeLevelStationarity(randomWalk);

        Assert.True(rwResult.Statistic.HasValue);
        Assert.True(rwResult.PValue.HasValue);
        Assert.True(rwResult.RejectsStationarityAt5Percent);
        Assert.True(rwResult.Statistic.Value!.Value > KpssKernel.CriticalValue1Percent);
        Assert.Equal(0.01, rwResult.PValue.Value!.Value, precision: 12);
        Assert.True(rwResult.IsPValueTruncated);

        // Degenerate constant series
        double[] constant = new double[50];
        Array.Fill(constant, 42.0);
        KpssResult constResult = KpssKernel.ComputeLevelStationarity(constant);
        Assert.False(constResult.Statistic.HasValue);
        Assert.Equal(HonestValueStatus.Unassessed, constResult.Statistic.Status);
    }

    [Fact]
    public void KpssKernel_HandlesNegativeAutocovarianceAndBandwidthBoundaries()
    {
        // Under statsmodels._kpss_autolag range(1, cov_lags) (exclusive upper bound):
        // For n = 40 alternating (+/-1), covLags = floor(40^(2/9)) = 2, so only lag i = 1 runs,
        // giving s0 = 1 + (-39)/20 = -0.95 <= 0 -> Bandwidth == 0.
        double[] alternating40 = new double[40];
        for (int i = 0; i < alternating40.Length; i++)
        {
            alternating40[i] = (i % 2 == 0) ? 1.0 : -1.0;
        }

        KpssResult alt40Result = KpssKernel.ComputeLevelStationarity(alternating40);
        Assert.True(alt40Result.Statistic.HasValue);
        Assert.True(alt40Result.PValue.HasValue);
        Assert.Equal(0, alt40Result.Bandwidth);
        Assert.False(alt40Result.RejectsStationarityAt5Percent);

        // Positive automatic bandwidth check (prevents hollowing out test intent when alt40 drops to 0):
        // For n = 60 sinusoidal-trend series (matching statsmodels kpss(y, regression="ct", nlags="auto")),
        // exclusive range(1, 2) produces Bandwidth == 3 and statistic == 0.026704742046931223.
        double[] trendPlusSine60 = new double[60];
        for (int i = 0; i < trendPlusSine60.Length; i++)
        {
            trendPlusSine60[i] = 1.0 + (0.05 * i) + (0.25 * Math.Sin(i * 0.9));
        }

        KpssResult positiveLagResult = KpssKernel.ComputeTrendStationarity(trendPlusSine60);
        Assert.True(positiveLagResult.Statistic.HasValue);
        Assert.True(positiveLagResult.Bandwidth > 0);

        // For n = 20 alternating (+/-1), covLags = floor(20^(2/9)) = 1, so range(1, 1) is empty
        // and s1 = 0 -> rawLags = 0 -> Bandwidth == 0.
        double[] alternating20 = new double[20];
        for (int i = 0; i < alternating20.Length; i++)
        {
            alternating20[i] = (i % 2 == 0) ? 1.0 : -1.0;
        }

        KpssResult alt20Result = KpssKernel.ComputeLevelStationarity(alternating20);
        Assert.True(alt20Result.Statistic.HasValue);
        Assert.True(alt20Result.PValue.HasValue);
        Assert.Equal(0, alt20Result.Bandwidth);
        Assert.False(alt20Result.RejectsStationarityAt5Percent);

        // Negative bandwidth override throws; bandwidth >= T clamps to T - 1.
        Assert.Throws<ArgumentOutOfRangeException>(() => KpssKernel.ComputeLevelStationarity(alternating40, bandwidthOverride: -1));

        double[] stationary = GenerateGaussian(40, seed: 71);
        KpssResult clampedResult = KpssKernel.ComputeLevelStationarity(stationary, bandwidthOverride: 100);
        Assert.Equal(39, clampedResult.Bandwidth);
        Assert.True(clampedResult.Statistic.HasValue);
    }

    [Fact]
    public void KpssKernel_ClassifyGate_CoversAllFiveOutcomes()
    {
        EngleGrangerResult egPass = MakeSyntheticEg(bonferroniP: 0.01, passes: true);
        EngleGrangerResult egFail = MakeSyntheticEg(bonferroniP: 0.25, passes: false);
        EngleGrangerResult egMissing = MakeSyntheticEg(bonferroniP: null, passes: false);

        KpssResult kpssStationary = new(
            HonestValue<double?>.Calculated(0.18),
            HonestValue<double?>.Calculated(0.10),
            IsPValueTruncated: true,
            Bandwidth: 6,
            RejectsStationarityAt5Percent: false);

        KpssResult kpssNonStationary = new(
            HonestValue<double?>.Calculated(0.95),
            HonestValue<double?>.Calculated(0.01),
            IsPValueTruncated: true,
            Bandwidth: 10,
            RejectsStationarityAt5Percent: true);

        KpssResult kpssMissing = new(
            HonestValue<double?>.Unassessed("Missing."),
            HonestValue<double?>.Unassessed("Missing."),
            IsPValueTruncated: false,
            Bandwidth: 0,
            RejectsStationarityAt5Percent: false);

        Assert.Equal(
            CointegrationGateClassification.CointegratedStationary,
            KpssKernel.ClassifyGate(egPass, kpssStationary));

        Assert.Equal(
            CointegrationGateClassification.TrendStationary,
            KpssKernel.ClassifyGate(egPass, kpssNonStationary));

        Assert.Equal(
            CointegrationGateClassification.NearUnitRootInconclusive,
            KpssKernel.ClassifyGate(egFail, kpssStationary));

        Assert.Equal(
            CointegrationGateClassification.NonStationarySpurious,
            KpssKernel.ClassifyGate(egFail, kpssNonStationary));

        Assert.Equal(
            CointegrationGateClassification.InsufficientData,
            KpssKernel.ClassifyGate(egMissing, kpssStationary));

        Assert.Equal(
            CointegrationGateClassification.InsufficientData,
            KpssKernel.ClassifyGate(egPass, kpssMissing));
    }

    [Theory]
    [InlineData(2.5, 10.0)]
    [InlineData(0.35, -4.0)]
    [InlineData(-1.8, 15.0)]
    [InlineData(-0.4, 2.0)]
    public void TlsRegressionKernel_PreservesExactReciprocalSymmetryAcrossSignBranches(
        double trueSlope,
        double trueIntercept)
    {
        const int n = 200;
        double[] x = GenerateGaussian(n, seed: 314);
        double[] noise = GenerateGaussian(n, seed: 271);
        double[] y = new double[n];
        for (int i = 0; i < n; i++)
        {
            y[i] = trueIntercept + (trueSlope * x[i]) + (0.15 * noise[i]);
        }

        TlsRegressionResult yOnX = TlsRegressionKernel.Fit(y, x);
        TlsRegressionResult xOnY = TlsRegressionKernel.Fit(x, y);

        Assert.True(yOnX.HedgeRatio.HasValue);
        Assert.True(xOnY.HedgeRatio.HasValue);
        Assert.True(yOnX.ResidualVariance.HasValue);
        Assert.True(xOnY.ResidualVariance.HasValue);

        double product = yOnX.HedgeRatio.Value!.Value * xOnY.HedgeRatio.Value!.Value;
        Assert.Equal(1.0, product, precision: 12);
        Assert.Equal(yOnX.ResidualVariance.Value!.Value, xOnY.ResidualVariance.Value!.Value, precision: 12);
    }

    [Fact]
    public void TlsRegressionKernel_HandlesLargeScaleAndZeroCovarianceSafely()
    {
        // 1e80 scale must not overflow Math.Sqrt(sxx) * Math.Sqrt(syy).
        const double scale = 1e80;
        double[] largeX = [-2.0 * scale, -1.0 * scale, 1.0 * scale, 2.0 * scale];
        double[] largeY = [-4.0 * scale, -2.0 * scale, 2.0 * scale, 4.0 * scale];

        TlsRegressionResult largeTls = TlsRegressionKernel.Fit(largeY, largeX);
        Assert.True(largeTls.HedgeRatio.HasValue);
        Assert.Equal(2.0, largeTls.HedgeRatio.Value!.Value, precision: 12);

        HonestValue<double?> largePearson = TlsRegressionKernel.ComputePearsonCorrelation(largeX, largeY);
        Assert.True(largePearson.HasValue);
        Assert.Equal(1.0, largePearson.Value!.Value, precision: 12);

        // Zero covariance (sxy == 0) returns Unassessed for TLS.
        double[] uncorrX = [-1.0, 1.0, -1.0, 1.0];
        double[] uncorrY = [-1.0, -1.0, 1.0, 1.0];
        TlsRegressionResult uncorrTls = TlsRegressionKernel.Fit(uncorrY, uncorrX);
        Assert.False(uncorrTls.HedgeRatio.HasValue);
        Assert.Equal(HonestValueStatus.Unassessed, uncorrTls.HedgeRatio.Status);
    }

    [Fact]
    public void TlsRegressionKernel_PearsonAndTieAveragedSpearman_AreAccurate()
    {
        double[] x = [1.0, 2.0, 2.0, 4.0, 5.0];
        double[] y = [10.0, 20.0, 30.0, 40.0, 50.0];

        // Average ranks of x: [1, 2.5, 2.5, 4, 5], y: [1, 2, 3, 4, 5].
        // Mean = 3; dx = [-2, -0.5, -0.5, 1, 2] -> sxx = 9.5; dy = [-2, -1, 0, 1, 2] -> syy = 10; sxy = 9.5.
        double expectedSpearman = 9.5 / Math.Sqrt(9.5 * 10.0);
        HonestValue<double?> spearman = TlsRegressionKernel.ComputeSpearmanCorrelation(x, y);
        Assert.True(spearman.HasValue);
        Assert.Equal(expectedSpearman, spearman.Value!.Value, precision: 12);

        // Monotonic non-linear relationship: Spearman = 1.0, Pearson < 1.0.
        double[] monoX = [1.0, 2.0, 3.0, 4.0, 5.0, 6.0];
        double[] monoY = [Math.Exp(1.0), Math.Exp(2.0), Math.Exp(3.0), Math.Exp(4.0), Math.Exp(5.0), Math.Exp(6.0)];
        HonestValue<double?> monoSpearman = TlsRegressionKernel.ComputeSpearmanCorrelation(monoX, monoY);
        HonestValue<double?> monoPearson = TlsRegressionKernel.ComputePearsonCorrelation(monoX, monoY);

        Assert.True(monoSpearman.HasValue);
        Assert.True(monoPearson.HasValue);
        Assert.Equal(1.0, monoSpearman.Value!.Value, precision: 12);
        Assert.True(monoPearson.Value!.Value < 0.95);

        // Constant series returns Unassessed.
        double[] constant = [5.0, 5.0, 5.0, 5.0, 5.0];
        Assert.Equal(HonestValueStatus.Unassessed, TlsRegressionKernel.ComputePearsonCorrelation(constant, y).Status);
        Assert.Equal(HonestValueStatus.Unassessed, TlsRegressionKernel.ComputeSpearmanCorrelation(constant, y).Status);
        Assert.Equal(HonestValueStatus.Unassessed, TlsRegressionKernel.Fit(constant, y).HedgeRatio.Status);
    }

    private static EngleGrangerResult MakeSyntheticEg(double? bonferroniP, bool passes)
    {
        HonestValue<double?> pVal = bonferroniP.HasValue
            ? HonestValue<double?>.Calculated(bonferroniP.Value)
            : HonestValue<double?>.Unassessed("Missing.");

        EngleGrangerDirectionResult dir = new(
            EngleGrangerDirection.YOnX,
            HonestValue<double?>.Calculated(0.0),
            HonestValue<double?>.Calculated(1.0),
            bonferroniP.HasValue ? HonestValue<double?>.Calculated(-4.0) : HonestValue<double?>.Unassessed("Missing."),
            pVal,
            HonestValue<double?>.Calculated(-3.36),
            SelectedLag: 1,
            SampleSize: 100);

        return new EngleGrangerResult(
            SelectedDirection: EngleGrangerDirection.YOnX,
            YOnX: dir,
            XOnY: dir with { Direction = EngleGrangerDirection.XOnY },
            BonferroniPValue: pVal,
            PassesAtAlpha5Percent: passes);
    }

    private static double[] GenerateGaussian(int count, int seed)
    {
        Random rng = new(seed);
        double[] values = new double[count];
        for (int i = 0; i < count; i += 2)
        {
            double u1 = Math.Max(1e-12, rng.NextDouble());
            double u2 = rng.NextDouble();
            double mag = Math.Sqrt(-2.0 * Math.Log(u1));
            double angle = 2.0 * Math.PI * u2;
            values[i] = mag * Math.Cos(angle);
            if (i + 1 < count)
            {
                values[i + 1] = mag * Math.Sin(angle);
            }
        }

        return values;
    }

    private static double[] GenerateRandomWalk(int count, int seed)
    {
        double[] eps = GenerateGaussian(count, seed);
        double[] walk = new double[count];
        walk[0] = 100.0;
        for (int i = 1; i < count; i++)
        {
            walk[i] = walk[i - 1] + eps[i];
        }

        return walk;
    }

    private static double[] GenerateAr1(int count, double phi, int seed)
    {
        double[] eps = GenerateGaussian(count, seed);
        double[] ar = new double[count];
        ar[0] = eps[0];
        for (int i = 1; i < count; i++)
        {
            ar[i] = (phi * ar[i - 1]) + eps[i];
        }

        return ar;
    }
}
