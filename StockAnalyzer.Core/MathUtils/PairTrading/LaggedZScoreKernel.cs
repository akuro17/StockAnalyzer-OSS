#nullable enable

using System;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Window inclusion convention for rolling Z-score standardization.
/// Production pair trading uses <see cref="StrictlyLagged"/> to prevent current-bar attenuation bias.
/// </summary>
internal enum ZScoreWindowMode
{
    /// <summary>
    /// Computes rolling mean and unbiased sample standard deviation strictly over [t - W .. t - 1],
    /// excluding the current bar t.
    /// </summary>
    StrictlyLagged = 0,

    /// <summary>
    /// Computes rolling mean and unbiased sample standard deviation over [t - W + 1 .. t],
    /// including the current bar t (provided for diagnostic comparison against strictly lagged mode).
    /// </summary>
    Inclusive = 1
}

/// <summary>
/// Pure causal rolling Z-score kernel for pair spreads.
/// Defaults to strictly lagged standardization over [t - W .. t - 1] with ddof = 1.
/// </summary>
internal static class LaggedZScoreKernel
{
    /// <summary>
    /// Unassessed reason code when insufficient prior bars exist for the configured window.
    /// </summary>
    internal const string InsufficientWarmupReason = "INSUFFICIENT_WARMUP";

    /// <summary>
    /// Unassessed reason code when rolling standard deviation falls below <see cref="ZeroStdDevThreshold"/>.
    /// </summary>
    internal const string ZeroStdDevGuardReason = "ZERO_STDDEV_GUARD";

    internal const string NonFiniteSpreadReason = "NON_FINITE_SPREAD";
    internal const string NonFiniteWindowReason = "NON_FINITE_WINDOW";
    internal const string NonFiniteWindowStatsReason = "NON_FINITE_WINDOW_STATS";
    internal const string NonFiniteZScoreReason = "NON_FINITE_ZSCORE";

    /// <summary>
    /// Minimum rolling standard deviation required to divide safely.
    /// </summary>
    internal const double ZeroStdDevThreshold = 1e-8;

    /// <summary>
    /// Computes a causal Z-score snapshot for every bar in <paramref name="spreadSeries"/>.
    /// </summary>
    internal static LaggedZScoreSnapshot[] ComputeSeries(
        ReadOnlySpan<DateOnly> tradingDates,
        ReadOnlySpan<double> spreadSeries,
        int window = PairTradingDefaults.DefaultZScoreWindow,
        ZScoreWindowMode mode = ZScoreWindowMode.StrictlyLagged)
    {
        PairTradingDefaults.ValidateZScoreWindow(window);
        ValidateMode(mode);

        if (tradingDates.Length != spreadSeries.Length)
        {
            throw new ArgumentException("Trading dates and spread series lengths must match.", nameof(spreadSeries));
        }

        if (spreadSeries.IsEmpty)
        {
            return Array.Empty<LaggedZScoreSnapshot>();
        }

        var snapshots = new LaggedZScoreSnapshot[spreadSeries.Length];
        for (int i = 0; i < spreadSeries.Length; i++)
        {
            snapshots[i] = ComputeAt(tradingDates[i], spreadSeries, i, window, mode);
        }

        return snapshots;
    }

    /// <summary>
    /// Computes the Z-score snapshot at a single bar <paramref name="index"/> using only
    /// causal history up to <paramref name="index"/>.
    /// </summary>
    internal static LaggedZScoreSnapshot ComputeAt(
        DateOnly tradingDate,
        ReadOnlySpan<double> spreadSeries,
        int index,
        int window = PairTradingDefaults.DefaultZScoreWindow,
        ZScoreWindowMode mode = ZScoreWindowMode.StrictlyLagged)
    {
        PairTradingDefaults.ValidateZScoreWindow(window);
        ValidateMode(mode);

        if (index < 0 || index >= spreadSeries.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Index is outside the bounds of spreadSeries.");
        }

        double currentSpread = spreadSeries[index];
        if (!double.IsFinite(currentSpread))
        {
            return new LaggedZScoreSnapshot(
                TradingDate: tradingDate,
                Window: window,
                SpreadValue: HonestValue<double?>.Unassessed(NonFiniteSpreadReason),
                LaggedMean: HonestValue<double?>.Unassessed(NonFiniteSpreadReason),
                LaggedStdDev: HonestValue<double?>.Unassessed(NonFiniteSpreadReason),
                ZScore: HonestValue<double?>.Unassessed(NonFiniteSpreadReason));
        }

        int windowStart;
        int windowEndExclusive;
        if (mode == ZScoreWindowMode.StrictlyLagged)
        {
            if (index < window)
            {
                return CreateWarmupSnapshot(tradingDate, window, currentSpread);
            }

            windowStart = index - window;
            windowEndExclusive = index;
        }
        else
        {
            if (index < window - 1)
            {
                return CreateWarmupSnapshot(tradingDate, window, currentSpread);
            }

            windowStart = index - window + 1;
            windowEndExclusive = index + 1;
        }

        // Two-pass mean and unbiased sample standard deviation (ddof = 1) with exact min == max constant guard
        double sum = 0.0;
        double minVal = double.PositiveInfinity;
        double maxVal = double.NegativeInfinity;
        for (int i = windowStart; i < windowEndExclusive; i++)
        {
            double value = spreadSeries[i];
            if (!double.IsFinite(value))
            {
                return new LaggedZScoreSnapshot(
                    TradingDate: tradingDate,
                    Window: window,
                    SpreadValue: HonestValue<double?>.Calculated(currentSpread),
                    LaggedMean: HonestValue<double?>.Unassessed(NonFiniteWindowReason),
                    LaggedStdDev: HonestValue<double?>.Unassessed(NonFiniteWindowReason),
                    ZScore: HonestValue<double?>.Unassessed(NonFiniteWindowReason));
            }

            if (value < minVal)
            {
                minVal = value;
            }

            if (value > maxVal)
            {
                maxVal = value;
            }

            sum += value;
        }

        double mean = sum / window;
        double stdDev;
        if (minVal == maxVal)
        {
            stdDev = 0.0;
        }
        else
        {
            double sumSquaredDiff = 0.0;
            for (int i = windowStart; i < windowEndExclusive; i++)
            {
                double diff = spreadSeries[i] - mean;
                sumSquaredDiff += diff * diff;
            }

            double variance = Math.Max(0.0, sumSquaredDiff / (window - 1));
            stdDev = Math.Sqrt(variance);
        }

        if (!double.IsFinite(mean) || !double.IsFinite(stdDev))
        {
            return new LaggedZScoreSnapshot(
                TradingDate: tradingDate,
                Window: window,
                SpreadValue: HonestValue<double?>.Calculated(currentSpread),
                LaggedMean: HonestValue<double?>.Unassessed(NonFiniteWindowStatsReason),
                LaggedStdDev: HonestValue<double?>.Unassessed(NonFiniteWindowStatsReason),
                ZScore: HonestValue<double?>.Unassessed(NonFiniteWindowStatsReason));
        }

        if (stdDev < ZeroStdDevThreshold)
        {
            return new LaggedZScoreSnapshot(
                TradingDate: tradingDate,
                Window: window,
                SpreadValue: HonestValue<double?>.Calculated(currentSpread),
                LaggedMean: HonestValue<double?>.Calculated(mean),
                LaggedStdDev: HonestValue<double?>.Calculated(stdDev),
                ZScore: HonestValue<double?>.Unassessed(ZeroStdDevGuardReason));
        }

        double zScore = (currentSpread - mean) / stdDev;
        HonestValue<double?> zResult = double.IsFinite(zScore)
            ? HonestValue<double?>.Calculated(zScore)
            : HonestValue<double?>.Unassessed(NonFiniteZScoreReason);

        return new LaggedZScoreSnapshot(
            TradingDate: tradingDate,
            Window: window,
            SpreadValue: HonestValue<double?>.Calculated(currentSpread),
            LaggedMean: HonestValue<double?>.Calculated(mean),
            LaggedStdDev: HonestValue<double?>.Calculated(stdDev),
            ZScore: zResult);
    }

    private static void ValidateMode(ZScoreWindowMode mode)
    {
        if (mode is not (ZScoreWindowMode.StrictlyLagged or ZScoreWindowMode.Inclusive))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported Z-score window mode.");
        }
    }

    private static LaggedZScoreSnapshot CreateWarmupSnapshot(
        DateOnly tradingDate,
        int window,
        double currentSpread) =>
        new(
            TradingDate: tradingDate,
            Window: window,
            SpreadValue: HonestValue<double?>.Calculated(currentSpread),
            LaggedMean: HonestValue<double?>.Unassessed(InsufficientWarmupReason),
            LaggedStdDev: HonestValue<double?>.Unassessed(InsufficientWarmupReason),
            ZScore: HonestValue<double?>.Unassessed(InsufficientWarmupReason));
}
