#nullable enable

using System;
using System.Buffers;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Pure statistical kernel for 2x2 Total Least Squares (orthogonal regression) with sign-branched
/// hypot formulation preserving beta(Y, X) * beta(X, Y) = 1 symmetry, plus Pearson and
/// tie-averaged Spearman rank correlations.
/// </summary>
internal static class TlsRegressionKernel
{
    /// <summary>
    /// Fits a 2x2 Total Least Squares (orthogonal) line Y = alpha + beta * X.
    /// ResidualVariance reports the sample orthogonal (perpendicular) residual variance
    /// sum((y_i - alpha - beta * x_i)^2) / ((1 + beta^2) * (n - 1)), which is invariant
    /// under swapping Y and X.
    /// </summary>
    internal static TlsRegressionResult Fit(ReadOnlySpan<double> seriesY, ReadOnlySpan<double> seriesX)
    {
        if (seriesY.Length != seriesX.Length)
        {
            return CreateUnassessedTls(seriesY.Length, "Input series lengths do not match.");
        }

        int n = seriesY.Length;
        if (n < 2)
        {
            return CreateUnassessedTls(n, "At least two observations are required for Total Least Squares.");
        }

        if (!TryComputeCenteredMoments(seriesX, seriesY, out double meanX, out double meanY, out double sxx, out double syy, out double sxy))
        {
            return CreateUnassessedTls(n, "Input series contain non-finite values.");
        }

        if (IsNearZeroVariance(sxx, meanX, n) || IsNearZeroVariance(syy, meanY, n))
        {
            return CreateUnassessedTls(n, "Constant series cannot be fitted with Total Least Squares.");
        }

        double scale = Math.Sqrt(sxx) * Math.Sqrt(syy);
        if (!double.IsFinite(scale) || Math.Abs(sxy) <= SmallMatrixMath.RankTolerance * scale)
        {
            return CreateUnassessedTls(n, "Zero covariance makes the Total Least Squares slope degenerate.");
        }

        // Sign-branched double.Hypot avoids catastrophic cancellation and guarantees
        // exact reciprocal symmetry beta(Y, X) * beta(X, Y) = 1.
        double diff = syy - sxx;
        double hypot = double.Hypot(diff, 2.0 * sxy);
        double hedgeRatio = diff >= 0.0
            ? (diff + hypot) / (2.0 * sxy)
            : (2.0 * sxy) / (hypot - diff);

        double intercept = meanY - (hedgeRatio * meanX);
        if (!double.IsFinite(hedgeRatio) || !double.IsFinite(intercept))
        {
            return CreateUnassessedTls(n, "Total Least Squares parameters are not finite.");
        }

        double denom = 1.0 + (hedgeRatio * hedgeRatio);
        double sse = 0.0;
        for (int i = 0; i < n; i++)
        {
            double residual = seriesY[i] - intercept - (hedgeRatio * seriesX[i]);
            sse += residual * residual;
        }

        double residualVariance = sse / (denom * (n - 1));
        if (!double.IsFinite(residualVariance))
        {
            return CreateUnassessedTls(n, "Total Least Squares residual variance is not finite.");
        }

        return new TlsRegressionResult(
            HedgeRatio: HonestValue<double?>.Calculated(hedgeRatio),
            Intercept: HonestValue<double?>.Calculated(intercept),
            ResidualVariance: HonestValue<double?>.Calculated(Math.Max(0.0, residualVariance)),
            SampleSize: n);
    }

    /// <summary>
    /// Computes the two-pass Pearson product-moment correlation coefficient clamped to [-1, 1].
    /// </summary>
    internal static HonestValue<double?> ComputePearsonCorrelation(
        ReadOnlySpan<double> seriesX,
        ReadOnlySpan<double> seriesY)
    {
        if (seriesX.Length != seriesY.Length)
        {
            return HonestValue<double?>.Unassessed("Input series lengths do not match.");
        }

        int n = seriesX.Length;
        if (n < 2)
        {
            return HonestValue<double?>.Unassessed("At least two observations are required for Pearson correlation.");
        }

        if (!TryComputeCenteredMoments(seriesX, seriesY, out double meanX, out double meanY, out double sxx, out double syy, out double sxy))
        {
            return HonestValue<double?>.Unassessed("Input series contain non-finite values.");
        }

        if (IsNearZeroVariance(sxx, meanX, n) || IsNearZeroVariance(syy, meanY, n))
        {
            return HonestValue<double?>.Unassessed("Constant series has undefined Pearson correlation.");
        }

        double denom = Math.Sqrt(sxx) * Math.Sqrt(syy);
        if (!double.IsFinite(denom) || denom <= 0.0)
        {
            return HonestValue<double?>.Unassessed("Pearson correlation denominator is invalid.");
        }

        double r = Math.Clamp(sxy / denom, -1.0, 1.0);
        return double.IsFinite(r)
            ? HonestValue<double?>.Calculated(r)
            : HonestValue<double?>.Unassessed("Computed Pearson correlation is not finite.");
    }

    /// <summary>
    /// Computes the Spearman rank correlation coefficient using tie-averaged fractional ranks.
    /// </summary>
    internal static HonestValue<double?> ComputeSpearmanCorrelation(
        ReadOnlySpan<double> seriesX,
        ReadOnlySpan<double> seriesY)
    {
        if (seriesX.Length != seriesY.Length)
        {
            return HonestValue<double?>.Unassessed("Input series lengths do not match.");
        }

        int n = seriesX.Length;
        if (n < 2)
        {
            return HonestValue<double?>.Unassessed("At least two observations are required for Spearman correlation.");
        }

        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(seriesX[i]) || !double.IsFinite(seriesY[i]))
            {
                return HonestValue<double?>.Unassessed("Input series contain non-finite values.");
            }
        }

        double[] keysPool = ArrayPool<double>.Shared.Rent(n);
        int[] indicesPool = ArrayPool<int>.Shared.Rent(n);
        double[] ranksXPool = ArrayPool<double>.Shared.Rent(n);
        double[] ranksYPool = ArrayPool<double>.Shared.Rent(n);

        try
        {
            Span<double> ranksX = ranksXPool.AsSpan(0, n);
            Span<double> ranksY = ranksYPool.AsSpan(0, n);

            ComputeAverageRanks(seriesX, keysPool, indicesPool, ranksX);
            ComputeAverageRanks(seriesY, keysPool, indicesPool, ranksY);

            HonestValue<double?> rankCorrelation = ComputePearsonCorrelation(ranksX, ranksY);
            if (!rankCorrelation.HasValue)
            {
                return HonestValue<double?>.Unassessed("Constant series has undefined Spearman correlation.");
            }

            return rankCorrelation;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(keysPool);
            ArrayPool<int>.Shared.Return(indicesPool);
            ArrayPool<double>.Shared.Return(ranksXPool);
            ArrayPool<double>.Shared.Return(ranksYPool);
        }
    }

    private static bool IsNearZeroVariance(double sumSq, double mean, int n)
    {
        if (!double.IsFinite(sumSq) || sumSq <= 0.0)
        {
            return true;
        }

        double stdScale = Math.Sqrt(sumSq);
        double relFloor = SmallMatrixMath.RankTolerance * Math.Max(1.0, Math.Abs(mean) * Math.Sqrt(n));
        return !double.IsFinite(stdScale) || stdScale <= relFloor;
    }

    private static bool TryComputeCenteredMoments(
        ReadOnlySpan<double> seriesX,
        ReadOnlySpan<double> seriesY,
        out double meanX,
        out double meanY,
        out double sxx,
        out double syy,
        out double sxy)
    {
        int n = seriesX.Length;
        double sumX = 0.0;
        double sumY = 0.0;

        for (int i = 0; i < n; i++)
        {
            double x = seriesX[i];
            double y = seriesY[i];
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                meanX = 0.0;
                meanY = 0.0;
                sxx = 0.0;
                syy = 0.0;
                sxy = 0.0;
                return false;
            }

            sumX += x;
            sumY += y;
        }

        meanX = sumX / n;
        meanY = sumY / n;

        double accXX = 0.0;
        double accYY = 0.0;
        double accXY = 0.0;

        for (int i = 0; i < n; i++)
        {
            double dx = seriesX[i] - meanX;
            double dy = seriesY[i] - meanY;
            accXX += dx * dx;
            accYY += dy * dy;
            accXY += dx * dy;
        }

        sxx = accXX;
        syy = accYY;
        sxy = accXY;
        return double.IsFinite(sxx) && double.IsFinite(syy) && double.IsFinite(sxy);
    }

    private static void ComputeAverageRanks(
        ReadOnlySpan<double> values,
        double[] keysBuffer,
        int[] indicesBuffer,
        Span<double> outputRanks)
    {
        int n = values.Length;
        values.CopyTo(keysBuffer.AsSpan(0, n));
        for (int i = 0; i < n; i++)
        {
            indicesBuffer[i] = i;
        }

        Array.Sort(keysBuffer, indicesBuffer, 0, n);

        int start = 0;
        while (start < n)
        {
            int end = start + 1;
            double key = keysBuffer[start];
            while (end < n && keysBuffer[end] == key)
            {
                end++;
            }

            // 1-based average rank for tied elements spanning [start, end - 1].
            double averageRank = (0.5 * (start + (end - 1))) + 1.0;
            for (int k = start; k < end; k++)
            {
                outputRanks[indicesBuffer[k]] = averageRank;
            }

            start = end;
        }
    }

    private static TlsRegressionResult CreateUnassessedTls(int sampleSize, string reason) =>
        new(
            HedgeRatio: HonestValue<double?>.Unassessed(reason),
            Intercept: HonestValue<double?>.Unassessed(reason),
            ResidualVariance: HonestValue<double?>.Unassessed(reason),
            SampleSize: sampleSize);
}
