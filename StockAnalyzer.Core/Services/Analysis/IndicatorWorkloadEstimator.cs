using System;
using System.Collections.Generic;
using System.Numerics;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Services.Analysis;

/// <summary>
/// Deterministic saturating pre-estimator and SSoT thresholds for heavy indicator progress
/// debouncing and slow-execution soft warnings.
/// </summary>
public static class IndicatorWorkloadEstimator
{
    public const long HeavyCalculationOpsThreshold = 5_000_000L;
    public const int SlowIndicatorWarningElapsedMs = 500;
    public const int ProgressBannerShowDelayMs = 175;

    private const long ScalableBinaryIterationBudget = 128L;
    private const long SmallTheilSenCutoff = 30L;

    public static long EstimateTotalWorkloadOps(int candleCount, IEnumerable<CoreIndicatorSettings>? settings)
    {
        if (candleCount <= 0 || settings is null)
        {
            return 0L;
        }

        long total = 0L;
        foreach (var setting in settings)
        {
            if (setting is null || !setting.IsEnabled || !setting.TypeEnum.HasValue)
            {
                continue;
            }

            total = SaturatingAdd(total, EstimateIndicatorWorkloadOps(candleCount, setting));
        }

        return total;
    }

    public static long EstimateIndicatorWorkloadOps(int candleCount, CoreIndicatorSettings setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (candleCount <= 0 || !setting.IsEnabled || !setting.TypeEnum.HasValue)
        {
            return 0L;
        }

        long n = candleCount;
        var paramObj = setting.ParameterObject;

        switch (setting.TypeEnum.Value)
        {
            case IndicatorType.TheilSenRegression:
            {
                int period = paramObj is CoreTheilSenRegressionParameter tsp
                    ? Math.Max(1, tsp.Period)
                    : Math.Max(1, ExtractWindowSize(paramObj));
                bool useSiegel = paramObj is CoreTheilSenRegressionParameter tspMode && tspMode.UseSiegelMedian;
                long w = period;
                if (w > SmallTheilSenCutoff && !useSiegel)
                {
                    long logW = Math.Max(1L, CeilLog2(period));
                    return SaturatingMul(SaturatingMul(n, ScalableBinaryIterationBudget), SaturatingMul(w, logW));
                }

                return SaturatingMul(n, SaturatingMul(w, w));
            }

            case IndicatorType.Bocpd:
            {
                long runLength = paramObj is CoreBocpdParameter bp
                    ? Math.Max(1, bp.MaxRunLength)
                    : Math.Max(1, ExtractWindowSize(paramObj));
                return SaturatingMul(n, runLength);
            }

            case IndicatorType.FFTCycle:
            {
                int window = paramObj is CoreFFTCycleParameter fp
                    ? Math.Max(2, fp.WindowSize)
                    : Math.Max(2, ExtractWindowSize(paramObj));
                int p2 = Math.Max(2, FftCycleMath.NearestPowerOfTwo(window));
                long logP2 = Math.Max(1L, CeilLog2(p2));
                return SaturatingMul(n, SaturatingMul(p2, logP2));
            }

            case IndicatorType.Garch11:
            {
                if (paramObj is CoreGarch11Parameter gp)
                {
                    long refits = Math.Max(1L, n / Math.Max(1L, gp.RefitInterval));
                    return SaturatingMul(refits, SaturatingMul(Math.Max(1L, gp.Period), Math.Max(1L, gp.MaxIterations)));
                }
                return SaturatingMul(n, Math.Max(1L, ExtractWindowSize(paramObj)));
            }

            case IndicatorType.Egarch:
            {
                if (paramObj is CoreEgarchParameter ep)
                {
                    long refits = Math.Max(1L, n / Math.Max(1L, ep.RefitInterval));
                    return SaturatingMul(refits, SaturatingMul(Math.Max(1L, ep.Period), Math.Max(1L, ep.MaxIterations)));
                }
                return SaturatingMul(n, Math.Max(1L, ExtractWindowSize(paramObj)));
            }

            default:
                return SaturatingMul(n, Math.Max(1L, ExtractWindowSize(paramObj)));
        }
    }

    public static long SaturatingAdd(long a, long b)
    {
        if (b > 0 && a > long.MaxValue - b)
        {
            return long.MaxValue;
        }
        if (b < 0 && a < long.MinValue - b)
        {
            return long.MinValue;
        }
        return a + b;
    }

    public static long SaturatingMul(long a, long b)
    {
        if (a <= 0 || b <= 0)
        {
            return 0L;
        }
        return a > long.MaxValue / b ? long.MaxValue : a * b;
    }

    private static int CeilLog2(int value)
    {
        if (value <= 1)
        {
            return 1;
        }
        uint v = (uint)(value - 1);
        return BitOperations.Log2(v) + 1;
    }

    private static int ExtractWindowSize(CoreIndicatorParameterBase? parameterObject)
    {
        if (parameterObject is null)
        {
            return IndicatorDefaultConstants.SmaPeriod;
        }

        // Fast property checks across standard indicator parameter records without allocating or throwing.
        var type = parameterObject.GetType();
        if (type.GetProperty("Period")?.GetValue(parameterObject) is int period && period > 0) return period;
        if (type.GetProperty("WindowSize")?.GetValue(parameterObject) is int win && win > 0) return win;
        if (type.GetProperty("Length")?.GetValue(parameterObject) is int len && len > 0) return len;
        if (type.GetProperty("SlowPeriod")?.GetValue(parameterObject) is int slow && slow > 0) return slow;
        if (type.GetProperty("MaxRunLength")?.GetValue(parameterObject) is int run && run > 0) return run;
        return IndicatorDefaultConstants.SmaPeriod;
    }
}
