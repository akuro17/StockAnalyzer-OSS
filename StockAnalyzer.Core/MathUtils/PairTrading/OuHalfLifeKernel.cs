#nullable enable

using System;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Pure Ornstein-Uhlenbeck mean-reversion half-life and continuous-time parameter estimation kernel
/// using discrete AR(1) OLS with intercept: S_t = c + phi * S_{t-1} + eps_t.
/// Exact half-life is -ln(2) / ln(phi) when strictly 0 &lt; phi &lt; 1;
/// continuous-time parameters (theta, mu_OU, sigma_eq, ou_s_score) are computed for n &gt;= 4.
/// </summary>
internal static class OuHalfLifeKernel
{
    internal const string InsufficientSampleReason = PairTradingReasonCodes.InsufficientSample;
    internal const string NonFiniteInputReason = PairTradingReasonCodes.NonFiniteInput;
    internal const string ZeroVarianceReason = PairTradingReasonCodes.ZeroVariance;
    internal const string OscillatoryNegativePhiReason = PairTradingReasonCodes.OscillatoryNegativePhi;
    internal const string NonMeanRevertingPhiReason = PairTradingReasonCodes.NonMeanRevertingPhi;
    internal const string NonFiniteStatisticReason = "NON_FINITE_STATISTIC";

    private const double VarianceZeroTolerance = 1e-15;
    private const double NearUnitRootTolerance = 1e-12;
    private const double ResidualSigmaTolerance = 1e-12;

    /// <summary>
    /// Estimates the discrete AR(1) persistence parameter phi, exact mean-reversion half-life
    /// in trading days, and continuous-time OU parameters (theta, mu_OU, sigma_eq, ou_s_score)
    /// from <paramref name="spreadSeries"/>.
    /// </summary>
    internal static OuHalfLifeResult Estimate(ReadOnlySpan<double> spreadSeries)
    {
        int n = spreadSeries.Length;
        if (n < 3)
        {
            return CreateUnassessed(Math.Max(0, n - 1), InsufficientSampleReason);
        }

        double minVal = double.PositiveInfinity;
        double maxVal = double.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            double value = spreadSeries[i];
            if (!double.IsFinite(value))
            {
                return CreateUnassessed(n - 1, NonFiniteInputReason);
            }

            if (value < minVal)
            {
                minVal = value;
            }

            if (value > maxVal)
            {
                maxVal = value;
            }
        }

        int sampleSize = n - 1;
        if (minVal == maxVal)
        {
            return CreateUnassessed(sampleSize, ZeroVarianceReason);
        }

        double sumX = 0.0;
        double sumY = 0.0;
        for (int t = 1; t < n; t++)
        {
            sumX += spreadSeries[t - 1];
            sumY += spreadSeries[t];
        }

        double meanX = sumX / sampleSize;
        double meanY = sumY / sampleSize;

        double sxx = 0.0;
        double sxy = 0.0;
        for (int t = 1; t < n; t++)
        {
            double dx = spreadSeries[t - 1] - meanX;
            double dy = spreadSeries[t] - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
        }

        double relativeZeroLimit = VarianceZeroTolerance * Math.Max(1.0, sampleSize * meanX * meanX);
        if (!double.IsFinite(sxx) || !double.IsFinite(sxy) || sxx <= relativeZeroLimit)
        {
            return CreateUnassessed(sampleSize, ZeroVarianceReason);
        }

        double phi = sxy / sxx;
        if (!double.IsFinite(phi))
        {
            return CreateUnassessed(sampleSize, NonFiniteStatisticReason);
        }

        // Strict T-BND-01 boundary: half-life is defined only for 0 < phi < 1.
        if (phi > 0.0 && phi < 1.0)
        {
            double halfLife = -Math.Log(2.0) / Math.Log(phi);
            if (!double.IsFinite(halfLife) || halfLife <= 0.0)
            {
                return new OuHalfLifeResult(
                    Phi: HonestValue<double?>.Calculated(phi),
                    HalfLifeTradingDays: HonestValue<double?>.Unassessed(NonFiniteStatisticReason),
                    IsMeanReverting: false,
                    SampleSize: sampleSize)
                {
                    Theta = HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidOuParameters),
                    MuOu = HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidOuParameters),
                    SigmaEq = HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidOuParameters),
                    OuSScore = HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidOuParameters),
                };
            }

            if (n < 4)
            {
                return CreateWithUnassessedExtended(
                    phi,
                    halfLife,
                    sampleSize,
                    PairTradingReasonCodes.InsufficientSampleForOuExtended);
            }

            if (1.0 - phi <= NearUnitRootTolerance)
            {
                return CreateWithUnassessedExtended(
                    phi,
                    halfLife,
                    sampleSize,
                    PairTradingReasonCodes.NearUnitRootPhi);
            }

            double intercept = meanY - phi * meanX;
            double sumSqResid = 0.0;
            for (int t = 1; t < n; t++)
            {
                double resid = spreadSeries[t] - (intercept + phi * spreadSeries[t - 1]);
                sumSqResid += resid * resid;
            }

            double sigmaEps = Math.Sqrt(sumSqResid / (n - 3));
            if (!double.IsFinite(sigmaEps) || sigmaEps <= ResidualSigmaTolerance)
            {
                return CreateWithUnassessedExtended(
                    phi,
                    halfLife,
                    sampleSize,
                    PairTradingReasonCodes.ZeroResidualVariance);
            }

            double theta = -Math.Log(phi);
            double muOu = intercept / (1.0 - phi);
            double oneMinusPhiSq = 1.0 - phi * phi;
            if (!double.IsFinite(oneMinusPhiSq) || oneMinusPhiSq <= 0.0)
            {
                return CreateWithUnassessedExtended(
                    phi,
                    halfLife,
                    sampleSize,
                    PairTradingReasonCodes.NearUnitRootPhi);
            }

            double sigmaEq = sigmaEps / Math.Sqrt(oneMinusPhiSq);
            if (!double.IsFinite(theta) || theta <= 0.0
                || !double.IsFinite(muOu)
                || !double.IsFinite(sigmaEq) || sigmaEq <= ResidualSigmaTolerance)
            {
                return CreateWithUnassessedExtended(
                    phi,
                    halfLife,
                    sampleSize,
                    PairTradingReasonCodes.InvalidOuParameters);
            }

            double ouSScore = (spreadSeries[n - 1] - muOu) / sigmaEq;
            HonestValue<double?> ouSScoreValue = double.IsFinite(ouSScore)
                ? HonestValue<double?>.Calculated(ouSScore)
                : HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidOuParameters);

            return new OuHalfLifeResult(
                Phi: HonestValue<double?>.Calculated(phi),
                HalfLifeTradingDays: HonestValue<double?>.Calculated(halfLife),
                IsMeanReverting: true,
                SampleSize: sampleSize)
            {
                Theta = HonestValue<double?>.Calculated(theta),
                MuOu = HonestValue<double?>.Calculated(muOu),
                SigmaEq = HonestValue<double?>.Calculated(sigmaEq),
                OuSScore = ouSScoreValue,
            };
        }

        string nonMeanRevertingReason = phi <= 0.0
            ? OscillatoryNegativePhiReason
            : NonMeanRevertingPhiReason;

        return new OuHalfLifeResult(
            Phi: HonestValue<double?>.Calculated(phi),
            HalfLifeTradingDays: HonestValue<double?>.Unassessed(nonMeanRevertingReason),
            IsMeanReverting: false,
            SampleSize: sampleSize)
        {
            Theta = HonestValue<double?>.Unassessed(nonMeanRevertingReason),
            MuOu = HonestValue<double?>.Unassessed(nonMeanRevertingReason),
            SigmaEq = HonestValue<double?>.Unassessed(nonMeanRevertingReason),
            OuSScore = HonestValue<double?>.Unassessed(nonMeanRevertingReason),
        };
    }

    private static OuHalfLifeResult CreateWithUnassessedExtended(
        double phi,
        double halfLife,
        int sampleSize,
        string extendedReason) =>
        new(
            Phi: HonestValue<double?>.Calculated(phi),
            HalfLifeTradingDays: HonestValue<double?>.Calculated(halfLife),
            IsMeanReverting: true,
            SampleSize: sampleSize)
        {
            Theta = HonestValue<double?>.Unassessed(extendedReason),
            MuOu = HonestValue<double?>.Unassessed(extendedReason),
            SigmaEq = HonestValue<double?>.Unassessed(extendedReason),
            OuSScore = HonestValue<double?>.Unassessed(extendedReason),
        };

    private static OuHalfLifeResult CreateUnassessed(int sampleSize, string reason) =>
        new(
            Phi: HonestValue<double?>.Unassessed(reason),
            HalfLifeTradingDays: HonestValue<double?>.Unassessed(reason),
            IsMeanReverting: false,
            SampleSize: sampleSize)
        {
            Theta = HonestValue<double?>.Unassessed(reason),
            MuOu = HonestValue<double?>.Unassessed(reason),
            SigmaEq = HonestValue<double?>.Unassessed(reason),
            OuSScore = HonestValue<double?>.Unassessed(reason),
        };
}
