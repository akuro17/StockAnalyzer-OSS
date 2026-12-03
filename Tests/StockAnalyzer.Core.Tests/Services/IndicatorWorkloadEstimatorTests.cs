using System.Collections.Generic;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class IndicatorWorkloadEstimatorTests
{
    [Fact]
    public void NamedConstants_ArePinnedToSpecValues()
    {
        Assert.Equal(5_000_000L, IndicatorWorkloadEstimator.HeavyCalculationOpsThreshold);
        Assert.Equal(500, IndicatorWorkloadEstimator.SlowIndicatorWarningElapsedMs);
        Assert.InRange(IndicatorWorkloadEstimator.ProgressBannerShowDelayMs, 150, 200);
        Assert.Equal(175, IndicatorWorkloadEstimator.ProgressBannerShowDelayMs);
    }

    [Fact]
    public void FormulaBranches_ComputeExpectedOpsAcrossIndicatorTypes()
    {
        int n = 1_000;

        // 1. Scalable Theil-Sen (W > 30, !UseSiegelMedian): N * 128 * W * ceil(log2(W))
        // W = 64 => ceil(log2(64)) = 6 => 1000 * 128 * 64 * 6 = 49,152,000
        var theilSenLarge = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.TheilSenRegression,
            IsEnabled = true,
            ParameterObject = new CoreTheilSenRegressionParameter { Period = 64, UseSiegelMedian = false }
        };
        Assert.Equal(49_152_000L, IndicatorWorkloadEstimator.EstimateIndicatorWorkloadOps(n, theilSenLarge));

        // 2. Small or Siegel Theil-Sen: N * W * W = 1000 * 25 * 25 = 625,000
        var theilSenSiegel = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.TheilSenRegression,
            IsEnabled = true,
            ParameterObject = new CoreTheilSenRegressionParameter { Period = 25, UseSiegelMedian = true }
        };
        Assert.Equal(625_000L, IndicatorWorkloadEstimator.EstimateIndicatorWorkloadOps(n, theilSenSiegel));

        // 3. BOCPD: N * MaxRunLength = 1000 * 500 = 500,000
        var bocpd = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.Bocpd,
            IsEnabled = true,
            ParameterObject = new CoreBocpdParameter { MaxRunLength = 500 }
        };
        Assert.Equal(500_000L, IndicatorWorkloadEstimator.EstimateIndicatorWorkloadOps(n, bocpd));

        // 4. FFTCycle: N * p2 * ceil(log2(p2)); W = 60 => nearest p2 = 64 => 1000 * 64 * 6 = 384,000
        var fft = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.FFTCycle,
            IsEnabled = true,
            ParameterObject = new CoreFFTCycleParameter { WindowSize = 60 }
        };
        Assert.Equal(384_000L, IndicatorWorkloadEstimator.EstimateIndicatorWorkloadOps(n, fft));

        // 5. Garch11 / Egarch: max(1, N / RefitInterval) * W * MaxIterations
        var garch = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.Garch11,
            IsEnabled = true,
            ParameterObject = new CoreGarch11Parameter { Period = 200, RefitInterval = 20, MaxIterations = 50 }
        };
        Assert.Equal((1000L / 20L) * 200L * 50L, IndicatorWorkloadEstimator.EstimateIndicatorWorkloadOps(n, garch));

        // 6. Standard Linear (SMA): N * W
        var sma = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.SMA,
            IsEnabled = true,
            ParameterObject = new CoreSmaParameter { Period = 50 }
        };
        Assert.Equal(50_000L, IndicatorWorkloadEstimator.EstimateIndicatorWorkloadOps(n, sma));

        // 7. Disabled setting adds 0
        var disabled = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.TheilSenRegression,
            IsEnabled = false,
            ParameterObject = new CoreTheilSenRegressionParameter { Period = 500 }
        };
        Assert.Equal(0L, IndicatorWorkloadEstimator.EstimateIndicatorWorkloadOps(n, disabled));

        long sum = IndicatorWorkloadEstimator.EstimateTotalWorkloadOps(n, new[] { theilSenLarge, sma, disabled });
        Assert.Equal(49_202_000L, sum);
    }

    [Fact]
    public void ExtremeInputs_SaturateAtLongMaxValueWithoutOverflow()
    {
        var extremeTheilSen = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.TheilSenRegression,
            IsEnabled = true,
            ParameterObject = new CoreTheilSenRegressionParameter { Period = 10_000_000, UseSiegelMedian = false }
        };

        long ops = IndicatorWorkloadEstimator.EstimateIndicatorWorkloadOps(int.MaxValue, extremeTheilSen);
        Assert.Equal(long.MaxValue, ops);

        long summed = IndicatorWorkloadEstimator.EstimateTotalWorkloadOps(
            int.MaxValue,
            new List<CoreIndicatorSettings> { extremeTheilSen, extremeTheilSen });
        Assert.Equal(long.MaxValue, summed);
    }
}
