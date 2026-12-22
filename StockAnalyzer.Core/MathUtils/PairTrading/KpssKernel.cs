#nullable enable

using System;
using System.Buffers;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Pure statistical kernel for level-stationarity (eta_mu, "c") and trend-stationarity (eta_tau, "ct")
/// KPSS tests using the Bartlett kernel, Hobijn-Franses-Ooms (1998) automatic bandwidth selection,
/// and five-way cointegration gate classification.
/// </summary>
internal static class KpssKernel
{
    internal const double CriticalValue10Percent = 0.347;
    internal const double CriticalValue5Percent = 0.463;
    internal const double CriticalValue2Point5Percent = 0.574;
    internal const double CriticalValue1Percent = 0.739;

    internal const double TrendCriticalValue10Percent = 0.119;
    internal const double TrendCriticalValue5Percent = 0.146;
    internal const double TrendCriticalValue2Point5Percent = 0.176;
    internal const double TrendCriticalValue1Percent = 0.216;

    private const int MinimumSampleSize = 4;
    private const int MinimumTrendSampleSize = 5;
    private const double PValueUpperBound = 0.10;
    private const double PValueFivePercent = 0.05;
    private const double PValueTwoPointFivePercent = 0.025;
    private const double PValueLowerBound = 0.01;

    /// <summary>
    /// Computes the level-stationarity KPSS statistic (eta_mu) with Bartlett long-run variance
    /// and Hobijn-Franses-Ooms (1998) automatic bandwidth selection (matching statsmodels nlags="auto",
    /// i.e. exclusive loop range(1, cov_lags) rather than the paper's inclusive 1..floor(T^(2/9))).
    /// </summary>
    internal static KpssResult ComputeLevelStationarity(
        ReadOnlySpan<double> series,
        int? bandwidthOverride = null)
    {
        return ComputeCore(series, DeterministicTrendMode.Constant, bandwidthOverride);
    }

    /// <summary>
    /// Computes the trend-stationarity KPSS statistic (eta_tau, "ct") using linear-detrended residuals,
    /// Hobijn-Franses-Ooms (1998) automatic bandwidth selection, and Bartlett long-run variance.
    /// </summary>
    internal static KpssResult ComputeTrendStationarity(
        ReadOnlySpan<double> series,
        int? bandwidthOverride = null)
    {
        return ComputeCore(series, DeterministicTrendMode.ConstantAndTrend, bandwidthOverride);
    }

    /// <summary>
    /// Computes either level-stationarity ("c") or trend-stationarity ("ct") KPSS test.
    /// </summary>
    internal static KpssResult Compute(
        ReadOnlySpan<double> series,
        DeterministicTrendMode trendMode,
        int? bandwidthOverride = null)
    {
        if (!Enum.IsDefined(trendMode))
        {
            throw new ArgumentOutOfRangeException(nameof(trendMode), trendMode, "Unsupported deterministic trend mode.");
        }

        return ComputeCore(series, trendMode, bandwidthOverride);
    }

    private static KpssResult ComputeCore(
        ReadOnlySpan<double> series,
        DeterministicTrendMode trendMode,
        int? bandwidthOverride)
    {
        if (bandwidthOverride.HasValue && bandwidthOverride.Value < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bandwidthOverride),
                bandwidthOverride.Value,
                "KPSS bandwidth cannot be negative.");
        }

        bool isTrend = trendMode == DeterministicTrendMode.ConstantAndTrend;
        int minN = isTrend ? MinimumTrendSampleSize : MinimumSampleSize;
        int n = series.Length;
        if (n < minN)
        {
            return CreateUnassessed(FormattableString.Invariant($"Insufficient sample size ({n} < {minN})."));
        }

        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            double value = series[i];
            if (!double.IsFinite(value))
            {
                return CreateUnassessed("Series contains non-finite values.");
            }

            sum += value;
        }

        double mean = sum / n;
        double slope = 0.0;
        double intercept = mean;

        if (isTrend)
        {
            double meanT = (n - 1) * 0.5;
            double stt = ((double)n * (((double)n * n) - 1.0)) / 12.0;
            double sty = 0.0;
            for (int i = 0; i < n; i++)
            {
                sty += (i - meanT) * (series[i] - mean);
            }

            slope = sty / stt;
            intercept = mean - (slope * meanT);
            if (!double.IsFinite(slope) || !double.IsFinite(intercept))
            {
                return CreateUnassessed("Linear detrending produced non-finite parameters.");
            }
        }

        double[]? residualsPool = null;
        try
        {
            residualsPool = ArrayPool<double>.Shared.Rent(n);
            Span<double> residuals = residualsPool.AsSpan(0, n);
            double sumSq = 0.0;
            double partialSum = 0.0;
            double partialSumSqTotal = 0.0;

            if (!isTrend)
            {
                for (int i = 0; i < n; i++)
                {
                    double e = series[i] - mean;
                    residuals[i] = e;
                    sumSq += e * e;
                    partialSum += e;
                    partialSumSqTotal += partialSum * partialSum;
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    double e = series[i] - (intercept + (slope * i));
                    residuals[i] = e;
                    sumSq += e * e;
                    partialSum += e;
                    partialSumSqTotal += partialSum * partialSum;
                }
            }

            if (!double.IsFinite(sumSq) || sumSq <= SmallMatrixMath.RankTolerance * SmallMatrixMath.RankTolerance)
            {
                return CreateUnassessed("Series has zero variance.");
            }

            int lags = bandwidthOverride.HasValue
                ? Math.Min(bandwidthOverride.Value, n - 1)
                : ComputeHobijnFransesOomsBandwidth(residuals, sumSq);

            double sHat = sumSq;
            double lagScale = lags + 1.0;
            for (int i = 1; i <= lags; i++)
            {
                double dot = ComputeShiftedDotProduct(residuals, i);
                sHat += 2.0 * dot * (1.0 - (i / lagScale));
            }

            double longRunVariance = sHat / n;
            if (!double.IsFinite(longRunVariance) || longRunVariance <= 0.0)
            {
                return CreateUnassessed("Estimated Bartlett long-run variance is non-positive.");
            }

            double numerator = partialSumSqTotal / ((double)n * n);
            double statistic = numerator / longRunVariance;
            if (!double.IsFinite(statistic) || statistic < 0.0)
            {
                return CreateUnassessed("Computed KPSS statistic is invalid.");
            }

            double cv10 = isTrend ? TrendCriticalValue10Percent : CriticalValue10Percent;
            double cv5 = isTrend ? TrendCriticalValue5Percent : CriticalValue5Percent;
            double cv25 = isTrend ? TrendCriticalValue2Point5Percent : CriticalValue2Point5Percent;
            double cv1 = isTrend ? TrendCriticalValue1Percent : CriticalValue1Percent;

            double pValue = InterpolatePValue(statistic, cv10, cv5, cv25, cv1, out bool isTruncated);
            bool rejectsAt5Percent = statistic >= cv5;

            return new KpssResult(
                Statistic: HonestValue<double?>.Calculated(statistic),
                PValue: HonestValue<double?>.Calculated(pValue),
                IsPValueTruncated: isTruncated,
                Bandwidth: lags,
                RejectsStationarityAt5Percent: rejectsAt5Percent);
        }
        finally
        {
            if (residualsPool is not null)
            {
                ArrayPool<double>.Shared.Return(residualsPool);
            }
        }
    }

    /// <summary>
    /// Classifies the joint Engle-Granger and KPSS cointegration gate into one of five states.
    /// </summary>
    internal static CointegrationGateClassification ClassifyGate(
        EngleGrangerResult engleGranger,
        KpssResult kpss)
    {
        ArgumentNullException.ThrowIfNull(engleGranger);
        ArgumentNullException.ThrowIfNull(kpss);

        bool egAvailable = engleGranger.BonferroniPValue.HasValue && engleGranger.BonferroniPValue.Value.HasValue;
        bool kpssAvailable = kpss.Statistic.HasValue && kpss.Statistic.Value.HasValue &&
                             kpss.PValue.HasValue && kpss.PValue.Value.HasValue;

        if (!egAvailable || !kpssAvailable)
        {
            return CointegrationGateClassification.InsufficientData;
        }

        bool egPasses = engleGranger.PassesAtAlpha5Percent;
        bool kpssRejects = kpss.RejectsStationarityAt5Percent;

        return (egPasses, kpssRejects) switch
        {
            (true, false) => CointegrationGateClassification.CointegratedStationary,
            (true, true) => CointegrationGateClassification.TrendStationary,
            (false, false) => CointegrationGateClassification.NearUnitRootInconclusive,
            (false, true) => CointegrationGateClassification.NonStationarySpurious
        };
    }

    /// <summary>
    /// Computes the Hobijn-Franses-Ooms (1998) automatic Bartlett-kernel bandwidth,
    /// intentionally matching statsmodels.tsa.stattools._kpss_autolag (exclusive range(1, cov_lags)).
    /// Note: The original paper writes the inclusive upper bound floor(T^(2/9)); we deliberately align
    /// with statsmodels._kpss_autolag (i &lt; covLags) for cross-language oracle parity.
    /// </summary>
    internal static int ComputeHobijnFransesOomsBandwidth(ReadOnlySpan<double> residuals, double sumOfSquares)
    {
        int n = residuals.Length;
        int covLags = Math.Min((int)Math.Pow(n, 2.0 / 9.0), n - 1);
        double s0 = sumOfSquares / n;
        double s1 = 0.0;
        double halfN = n / 2.0;

        // Intentional exclusive upper bound matching statsmodels.tsa.stattools._kpss_autolag range(1, cov_lags).
        for (int i = 1; i < covLags; i++)
        {
            double prod = ComputeShiftedDotProduct(residuals, i) / halfN;
            s0 += prod;
            s1 += i * prod;
        }

        if (!double.IsFinite(s0) || s0 <= SmallMatrixMath.RankTolerance * (sumOfSquares / n))
        {
            return 0;
        }

        double sHat = s1 / s0;
        const double power = 1.0 / 3.0;
        double gammaHat = 1.1447 * Math.Pow(sHat * sHat, power);
        double rawLags = gammaHat * Math.Pow(n, power);
        if (!double.IsFinite(rawLags) || rawLags <= 0.0)
        {
            return 0;
        }

        if (rawLags >= n - 1)
        {
            return n - 1;
        }

        return (int)rawLags;
    }

    private static double ComputeShiftedDotProduct(ReadOnlySpan<double> residuals, int lag)
    {
        double sum = 0.0;
        for (int t = lag; t < residuals.Length; t++)
        {
            sum += residuals[t] * residuals[t - lag];
        }

        return sum;
    }

    private static double InterpolatePValue(
        double statistic,
        double cv10,
        double cv5,
        double cv25,
        double cv1,
        out bool isTruncated)
    {
        if (statistic <= cv10)
        {
            isTruncated = true;
            return PValueUpperBound;
        }

        if (statistic >= cv1)
        {
            isTruncated = true;
            return PValueLowerBound;
        }

        isTruncated = false;

        if (statistic <= cv5)
        {
            return LinearInterpolate(statistic, cv10, PValueUpperBound, cv5, PValueFivePercent);
        }

        if (statistic <= cv25)
        {
            return LinearInterpolate(statistic, cv5, PValueFivePercent, cv25, PValueTwoPointFivePercent);
        }

        return LinearInterpolate(statistic, cv25, PValueTwoPointFivePercent, cv1, PValueLowerBound);
    }

    private static double LinearInterpolate(double x, double x0, double y0, double x1, double y1)
    {
        double t = (x - x0) / (x1 - x0);
        return y0 + (t * (y1 - y0));
    }

    private static KpssResult CreateUnassessed(string reason) =>
        new(
            Statistic: HonestValue<double?>.Unassessed(reason),
            PValue: HonestValue<double?>.Unassessed(reason),
            IsPValueTruncated: false,
            Bandwidth: 0,
            RejectsStationarityAt5Percent: false);
}
