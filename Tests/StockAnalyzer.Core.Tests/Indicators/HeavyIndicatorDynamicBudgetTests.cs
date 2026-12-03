using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Advanced;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Indicators.Volatility;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Core.Tests.Indicators;

public class HeavyIndicatorDynamicBudgetTests
{
    private static ResolvedPerformanceResources CreateBudget(
        int maxIndicatorPeriod = 3_000,
        int heavySoftWarningPeriod = 100,
        int effectiveParallelism = 2)
    {
        return new ResolvedPerformanceResources(
            ActiveProfileId: "test:dynamic",
            ActiveProfileName: "Test Dynamic",
            EffectiveParallelism: new ResourceValueWithSource<int>(effectiveParallelism, EffectiveResourceSource.ExecutionOverride),
            MaxWorkingMemoryBudgetBytes: new ResourceValueWithSource<long>(512L * 1024L * 1024L, EffectiveResourceSource.ExecutionOverride),
            MaxGpuResourceSizeBytes: new ResourceValueWithSource<long>(256L * 1024L * 1024L, EffectiveResourceSource.ExecutionOverride),
            ExpandedDslEnabled: new ResourceValueWithSource<bool>(false, EffectiveResourceSource.ExecutionOverride),
            DslMaxExecutionOps: new ResourceValueWithSource<int>(100_000, EffectiveResourceSource.ExecutionOverride),
            DslMaxNestingDepth: new ResourceValueWithSource<int>(32, EffectiveResourceSource.ExecutionOverride),
            DslMaxArenaElements: new ResourceValueWithSource<int>(8_192, EffectiveResourceSource.ExecutionOverride),
            DslMaxArrayLength: new ResourceValueWithSource<int>(512, EffectiveResourceSource.ExecutionOverride),
            HeavyIndicatorSoftWarningPeriod: new ResourceValueWithSource<int>(heavySoftWarningPeriod, EffectiveResourceSource.ExecutionOverride),
            MaxIndicatorPeriod: new ResourceValueWithSource<int>(maxIndicatorPeriod, EffectiveResourceSource.ExecutionOverride),
            AsyncOffloadThresholdElements: new ResourceValueWithSource<int>(1_024, EffectiveResourceSource.ExecutionOverride));
    }

    private static List<CoreCandleData> BuildDeterministicCandles(int count)
    {
        var candles = new List<CoreCandleData>(count);
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < count; i++)
        {
            double closeDouble = 100.0 + 0.08 * i + 4.5 * Math.Sin(i * 0.13) + 1.8 * Math.Cos(i * 0.29);
            decimal close = Math.Round((decimal)closeDouble, 4);
            decimal open = close - 0.15m;
            decimal high = close + 0.65m;
            decimal low = close - 0.65m;
            candles.Add(new CoreCandleData(start.AddDays(i), open, high, low, close, 10_000L + i * 25L));
        }
        return candles;
    }

    [Fact]
    public void TheilSenRegression_CalculateWithProfile_ExceedsLegacyCapPreservesCausalityAndEmitsSoftWarning()
    {
        var candles = BuildDeterministicCandles(260);
        var budget = CreateBudget(maxIndicatorPeriod: 3_000, heavySoftWarningPeriod: 90);
        var warnings = new List<string>();

        var indicator = new CoreTheilSenRegressionIndicator { Period = 120 };

        // Legacy static path must still reject Period > 70.
        var legacyResult = indicator.Calculate(candles);
        Assert.False(legacyResult.IsSuccessful);

        // Dynamic profile path runs O(W log^2 W) solver above 70 with non-blocking soft warning.
        var dynamicResult = indicator.CalculateWithProfile(candles, budget, warnings);
        Assert.True(dynamicResult.IsSuccessful);
        Assert.Equal(candles.Count, dynamicResult.MainValues.Count);
        Assert.Null(dynamicResult.MainValues[118]);
        Assert.NotNull(dynamicResult.MainValues[119]);
        Assert.NotNull(dynamicResult.MainValues[^1]);
        Assert.NotEmpty(warnings);

        // Causality check: truncating trailing bars leaves earlier bars unchanged.
        var prefixIndicator = new CoreTheilSenRegressionIndicator { Period = 120 };
        var prefixResult = prefixIndicator.CalculateWithProfile(candles.GetRange(0, 180), budget);
        Assert.True(prefixResult.IsSuccessful);
        for (int i = 0; i < 180; i++)
        {
            Assert.Equal(prefixResult.MainValues[i], dynamicResult.MainValues[i]);
        }
    }

    [Fact]
    public void FFTCycle_CalculateWithProfile_SupportsLargeWindowAndEmitsSoftWarning()
    {
        var candles = BuildDeterministicCandles(1_200);
        var budget = CreateBudget(maxIndicatorPeriod: 2_048, heavySoftWarningPeriod: 256);
        var warnings = new List<string>();

        // Legacy parameter validation still enforces FftCycleMaxWindowSize (512).
        var legacyParam = new CoreFFTCycleParameter { WindowSize = 768 };
        Assert.Throws<ArgumentOutOfRangeException>(() => legacyParam.Validate());

        var indicator = new CoreFFTCycleIndicator { WindowSize = 768 };
        var result = indicator.CalculateWithProfile(candles, budget, warnings);

        Assert.True(result.IsSuccessful);
        Assert.Equal(candles.Count, result.MainValues.Count);
        Assert.NotNull(result.MainValues[^1]);
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void StatisticalHeavyIndicators_CalculateWithProfile_RunWithinDynamicCeilingAndWarnAboveSoftThreshold()
    {
        var candles = BuildDeterministicCandles(2_150);
        var budget = CreateBudget(maxIndicatorPeriod: 2_500, heavySoftWarningPeriod: 500, effectiveParallelism: 2);

        // GARCH(1,1) > static limit 2000
        var garchWarnings = new List<string>();
        var garch = new CoreGarch11Indicator { Period = 2_050, RefitInterval = 50, MaxIterations = 50 };
        Assert.False(garch.Calculate(candles).IsSuccessful);
        var garchResult = garch.CalculateWithProfile(candles, budget, garchWarnings);
        Assert.True(garchResult.IsSuccessful, garchResult.ErrorMessage);
        Assert.Equal(candles.Count, garchResult.MainValues.Count);
        Assert.NotEmpty(garchWarnings);

        // EGARCH > static limit 2000 (using parallel workers from ResolvedPerformanceResources)
        var egarchWarnings = new List<string>();
        var egarch = new CoreEgarchIndicator { Period = 2_050, RefitInterval = 50, MaxIterations = 50 };
        Assert.False(egarch.Calculate(candles).IsSuccessful);
        var egarchResult = egarch.CalculateWithProfile(candles, budget, egarchWarnings);
        Assert.True(egarchResult.IsSuccessful, egarchResult.ErrorMessage);
        Assert.Equal(candles.Count, egarchResult.MainValues.Count);
        Assert.NotEmpty(egarchWarnings);

        // Hurst > static limit 2000
        var hurstWarnings = new List<string>();
        var hurst = new CoreHurstExponentIndicator { Period = 2_050 };
        Assert.False(hurst.Calculate(candles).IsSuccessful);
        var hurstResult = hurst.CalculateWithProfile(candles, budget, hurstWarnings);
        Assert.True(hurstResult.IsSuccessful);
        Assert.Equal(candles.Count, hurstResult.MainValues.Count);
        Assert.NotNull(hurstResult.MainValues[^1]);
        Assert.NotEmpty(hurstWarnings);

        // Entropy > static limit 1000
        var entropyWarnings = new List<string>();
        var entropy = new CoreEntropyIndicator { Period = 1_100 };
        Assert.False(entropy.Calculate(candles).IsSuccessful);
        var entropyResult = entropy.CalculateWithProfile(candles, budget, entropyWarnings);
        Assert.True(entropyResult.IsSuccessful);
        Assert.Equal(candles.Count, entropyResult.MainValues.Count);
        Assert.NotNull(entropyResult.MainValues[^1]);
        Assert.NotEmpty(entropyWarnings);

        // BOCPD > static MaxRunLength 1000
        var bocpdWarnings = new List<string>();
        var bocpd = new CoreBocpdIndicator { MaxRunLength = 1_100, WarmupPeriod = 20 };
        Assert.False(bocpd.Calculate(candles).IsSuccessful);
        var bocpdResult = bocpd.CalculateWithProfile(candles, budget, bocpdWarnings);
        Assert.True(bocpdResult.IsSuccessful);
        Assert.Equal(candles.Count, bocpdResult.MainValues.Count);
        Assert.NotNull(bocpdResult.MainValues[^1]);
        Assert.NotEmpty(bocpdWarnings);
    }

    [Fact]
    public void ProfileAwareIndicators_RespectDynamicHardCeilingAndCancellationToken()
    {
        var candles = BuildDeterministicCandles(250);
        var smallBudget = CreateBudget(maxIndicatorPeriod: 100, heavySoftWarningPeriod: 50);

        var theilSen = new CoreTheilSenRegressionIndicator { Period = 120 };
        var rejected = theilSen.CalculateWithProfile(candles, smallBudget);
        Assert.False(rejected.IsSuccessful);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var generousBudget = CreateBudget(maxIndicatorPeriod: 3_000, heavySoftWarningPeriod: 100);
        IProfileAwareIndicator[] indicators =
        [
            new CoreTheilSenRegressionIndicator { Period = 120 },
            new CoreFFTCycleIndicator { WindowSize = 64 },
            new CoreGarch11Indicator { Period = 80 },
            new CoreEgarchIndicator { Period = 80 },
            new CoreHurstExponentIndicator { Period = 80 },
            new CoreEntropyIndicator { Period = 80 },
            new CoreBocpdIndicator { MaxRunLength = 80 }
        ];

        foreach (var indicator in indicators)
        {
            Assert.ThrowsAny<OperationCanceledException>(() =>
                indicator.CalculateWithProfile(candles, generousBudget, cancellationToken: cts.Token));
        }
    }

    [Fact]
    public void MatrixProfileMath_LargeQueryAboveStackAllocThreshold_SucceedsWithDynamicOverride()
    {
        int n = 1_500;
        int m = 600; // Exceeds MathBufferLimits.StackAllocThreshold (512) and MatrixProfileMath max (120)
        int queryStart = n - m;
        int horizon = 10;
        var series = new double[n];
        for (int i = 0; i < n; i++)
        {
            series[i] = 100.0 + Math.Sin(i * 0.05) + 0.25 * Math.Cos(i * 0.17);
        }

        var distances = new double[n];

        // Default static limit preserves rejection for m = 600.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MatrixProfileMath.ComputeCausalLeftDistanceProfile(series, queryStart, m, distances));

        // Dynamic override exercises ArrayPool<double> buffer path (> 512) without StackOverflowException.
        bool computed = MatrixProfileMath.ComputeCausalLeftDistanceProfile(
            series,
            queryStart,
            m,
            distances,
            maxQueryLengthOverride: 1_000);
        Assert.True(computed);

        var matches = new List<HistoricalMatch>();
        MatrixProfileMath.FindTopKMatches(
            series,
            queryStart,
            m,
            horizon,
            topK: 3,
            matches,
            maxQueryLengthOverride: 1_000);
        Assert.NotEmpty(matches);
    }
}
