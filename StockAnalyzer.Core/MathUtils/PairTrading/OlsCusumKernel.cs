#nullable enable

using System;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Pure Ploberger &amp; Kramer (1992) OLS residual CUSUM structural-break test kernel.
/// Evaluates max_{1 &lt;= k &lt;= T} |(1 / (sigma * sqrt(T))) * sum_{t=1}^k e_t|
/// with Kolmogorov Brownian-bridge asymptotic p-values and 1% regime-break flag.
/// </summary>
internal static class OlsCusumKernel
{
    /// <summary>
    /// Asymptotic 5% critical value for the Ploberger-Kramer OLS CUSUM test.
    /// </summary>
    internal const double CriticalValue5Percent = 1.36;

    /// <summary>
    /// Asymptotic 1% critical value for the Ploberger-Kramer OLS CUSUM test (regime-break threshold).
    /// </summary>
    internal const double CriticalValue1Percent = 1.63;

    /// <summary>
    /// Default degrees of freedom consumed by bivariate OLS (intercept + hedge ratio).
    /// </summary>
    internal const int DefaultDegreesOfFreedom = 2;

    internal const string InsufficientSampleReason = "INSUFFICIENT_SAMPLE";
    internal const string NonFiniteInputReason = "NON_FINITE_INPUT";
    internal const string ZeroVarianceReason = "ZERO_VARIANCE";
    internal const string NonFiniteStatisticReason = "NON_FINITE_STATISTIC";

    private const double SigmaZeroTolerance = 1e-12;
    private const double KolmogorovSmallStatisticFloor = 0.20;
    private const int KolmogorovMaxTerms = 200;
    private const double KolmogorovConvergenceTolerance = 1e-15;

    /// <summary>
    /// Computes the OLS residual CUSUM statistic, asymptotic Kolmogorov p-value, and
    /// 1% structural-break flag (<c>MaxStatistic &gt; 1.63</c>).
    /// </summary>
    internal static OlsCusumResult Compute(
        ReadOnlySpan<double> olsResiduals,
        int degreesOfFreedom = DefaultDegreesOfFreedom)
    {
        if (degreesOfFreedom < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(degreesOfFreedom),
                degreesOfFreedom,
                "Degrees of freedom must be non-negative.");
        }

        int n = olsResiduals.Length;
        if (n <= degreesOfFreedom || n < 2)
        {
            return CreateUnassessed(n, InsufficientSampleReason);
        }

        double sumSq = 0.0;
        for (int i = 0; i < n; i++)
        {
            double value = olsResiduals[i];
            if (!double.IsFinite(value))
            {
                return CreateUnassessed(n, NonFiniteInputReason);
            }

            sumSq += value * value;
        }

        double sigma = Math.Sqrt(Math.Max(0.0, sumSq / (n - degreesOfFreedom)));
        if (!double.IsFinite(sigma) || sigma <= SigmaZeroTolerance)
        {
            return CreateUnassessed(n, ZeroVarianceReason);
        }

        double cumSum = 0.0;
        double maxAbsCumSum = 0.0;
        for (int i = 0; i < n; i++)
        {
            cumSum += olsResiduals[i];
            double absCum = Math.Abs(cumSum);
            if (absCum > maxAbsCumSum)
            {
                maxAbsCumSum = absCum;
            }
        }

        double maxStatistic = maxAbsCumSum / (sigma * Math.Sqrt(n));
        if (!double.IsFinite(maxStatistic))
        {
            return CreateUnassessed(n, NonFiniteStatisticReason);
        }

        double pValue = ComputeKolmogorovPValue(maxStatistic);
        bool isRegimeBroken = maxStatistic > CriticalValue1Percent;

        return new OlsCusumResult(
            MaxStatistic: HonestValue<double?>.Calculated(maxStatistic),
            CriticalValue5Percent: HonestValue<double?>.Calculated(CriticalValue5Percent),
            PValue: HonestValue<double?>.Calculated(pValue),
            IsRegimeBroken: isRegimeBroken,
            SampleSize: n);
    }

    /// <summary>
    /// Computes the asymptotic Kolmogorov distribution survival probability
    /// P(sup |B(t)| &gt;= s) = 2 * sum_{j=1..inf} (-1)^(j-1) * exp(-2 * j^2 * s^2).
    /// Returns 1.0 directly for s &lt;= 0.20 to prevent alternating-series truncation instability.
    /// </summary>
    internal static double ComputeKolmogorovPValue(double statistic)
    {
        if (!double.IsFinite(statistic))
        {
            return double.NaN;
        }

        if (statistic <= KolmogorovSmallStatisticFloor)
        {
            return 1.0;
        }

        double sSquared = statistic * statistic;
        double sum = 0.0;
        double sign = 1.0;
        for (int j = 1; j <= KolmogorovMaxTerms; j++)
        {
            double exponent = -2.0 * j * j * sSquared;
            double term = sign * Math.Exp(exponent);
            sum += term;
            if (Math.Abs(term) < KolmogorovConvergenceTolerance)
            {
                break;
            }

            sign = -sign;
        }

        return Math.Clamp(2.0 * sum, 0.0, 1.0);
    }

    private static OlsCusumResult CreateUnassessed(int sampleSize, string reason) =>
        new(
            MaxStatistic: HonestValue<double?>.Unassessed(reason),
            CriticalValue5Percent: HonestValue<double?>.Calculated(CriticalValue5Percent),
            PValue: HonestValue<double?>.Unassessed(reason),
            IsRegimeBroken: false,
            SampleSize: sampleSize);
}
