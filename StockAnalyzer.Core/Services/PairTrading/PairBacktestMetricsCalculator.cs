#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Internal aggregated summary metrics computed from a single backtest simulation pass.
/// </summary>
internal sealed record BacktestMetrics(
    HonestValue<double?> WinRate,
    HonestValue<decimal?> GrossTotalPnl,
    HonestValue<decimal?> NetTotalPnl,
    HonestValue<double?> GrossReturnRatio,
    HonestValue<double?> NetReturnRatio,
    HonestValue<double?> GrossSharpeRatio,
    HonestValue<double?> NetSharpeRatio,
    HonestValue<double?> GrossSortinoRatio,
    HonestValue<double?> NetSortinoRatio,
    HonestValue<double?> MaxDrawdownRatio,
    HonestValue<double?> ProfitFactor,
    HonestValue<double?> AnnualizedTurnover);

/// <summary>
/// Allocation-free summary metric calculations for pair-trading backtest simulations.
/// </summary>
internal static class PairBacktestMetricsCalculator
{
    private const double TradingDaysPerYear = 252.0;
    private const double ZeroTolerance = 1e-12;
    private const int VolatilityRegimeWindow = 20;
    private const int MinVolatilityRegimeObservations = 3;
    private const decimal BasisPointsScale = 10_000m;
    private const string VolatilityRegimesCalculatedStatus = "OK";

    // Every caller seeds this peak with its validated positive initial capital.
    internal static decimal AdvanceSignedDrawdown(decimal totalEquity, ref decimal peakEquity)
    {
        peakEquity = Math.Max(peakEquity, totalEquity);
        return totalEquity / peakEquity - 1m;
    }

    /// <summary>
    /// Computes aggregate PnL, drawdown, Sharpe, Sortino, win rate, profit factor, and turnover
    /// using caller-provided workspace return spans without heap allocations.
    /// </summary>
    internal static BacktestMetrics ComputeMetrics(
        ReadOnlySpan<decimal> grossEquities,
        ReadOnlySpan<decimal> netEquities,
        Span<double> grossReturns,
        Span<double> netReturns,
        List<PairTradeRecord> trades,
        decimal capitalBase,
        decimal totalTradedNotional,
        double riskFreeRateAnnualPercent)
    {
        ArgumentNullException.ThrowIfNull(trades);

        if (capitalBase <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(capitalBase),
                capitalBase,
                "Capital base must be strictly positive.");
        }

        if (grossEquities.Length != netEquities.Length)
        {
            throw new ArgumentException(
                "Gross and net equity spans must have equal length.",
                nameof(netEquities));
        }

        int n = netEquities.Length;
        if (grossReturns.Length < n)
        {
            throw new ArgumentException(
                "Gross returns buffer is shorter than equity series length.",
                nameof(grossReturns));
        }

        if (netReturns.Length < n)
        {
            throw new ArgumentException(
                "Net returns buffer is shorter than equity series length.",
                nameof(netReturns));
        }

        decimal grossTotalPnl = n > 0 ? grossEquities[n - 1] : 0m;
        decimal netTotalPnl = n > 0 ? netEquities[n - 1] : 0m;

        decimal prevGross = 0m;
        decimal prevNet = 0m;
        decimal peakEquity = capitalBase;
        double maxDrawdown = 0.0;

        for (int i = 0; i < n; i++)
        {
            grossReturns[i] = (double)((grossEquities[i] - prevGross) / capitalBase);
            netReturns[i] = (double)((netEquities[i] - prevNet) / capitalBase);
            prevGross = grossEquities[i];
            prevNet = netEquities[i];

            decimal totalEquity = capitalBase + netEquities[i];
            double dd = (double)AdvanceSignedDrawdown(totalEquity, ref peakEquity);
            if (dd < maxDrawdown)
            {
                maxDrawdown = dd;
            }
        }

        double rfDaily = riskFreeRateAnnualPercent / 100.0 / TradingDaysPerYear;
        ReadOnlySpan<double> grossReturnSpan = grossReturns.Slice(0, n);
        ReadOnlySpan<double> netReturnSpan = netReturns.Slice(0, n);
        HonestValue<double?> grossSharpe = ComputeSharpeRatio(grossReturnSpan, rfDaily);
        HonestValue<double?> netSharpe = ComputeSharpeRatio(netReturnSpan, rfDaily);
        HonestValue<double?> grossSortino = ComputeSortinoRatio(grossReturnSpan, rfDaily);
        HonestValue<double?> netSortino = ComputeSortinoRatio(netReturnSpan, rfDaily);

        HonestValue<double?> winRate;
        HonestValue<double?> profitFactor;
        if (trades.Count == 0)
        {
            winRate = HonestValue<double?>.Unassessed(PairBacktestEngine.NoCompletedTradesReason);
            profitFactor = HonestValue<double?>.Unassessed(PairBacktestEngine.NoCompletedTradesReason);
        }
        else
        {
            int wins = 0;
            decimal grossWins = 0m;
            decimal grossLossesAbs = 0m;
            for (int i = 0; i < trades.Count; i++)
            {
                decimal pnl = trades[i].NetPnl;
                if (pnl > 0m)
                {
                    wins++;
                    grossWins += pnl;
                }
                else if (pnl < 0m)
                {
                    grossLossesAbs += Math.Abs(pnl);
                }
            }

            winRate = HonestValue<double?>.Calculated((double)wins / trades.Count);
            if (grossLossesAbs <= 0m)
            {
                profitFactor = HonestValue<double?>.Unassessed(PairBacktestEngine.NoLosingTradesReason);
            }
            else
            {
                double pf = (double)grossWins / (double)grossLossesAbs;
                profitFactor = double.IsFinite(pf)
                    ? HonestValue<double?>.Calculated(pf)
                    : HonestValue<double?>.Unassessed(PairBacktestEngine.NoLosingTradesReason);
            }
        }

        HonestValue<double?> annualizedTurnover = n > 0
            ? HonestValue<double?>.Calculated((double)(totalTradedNotional / capitalBase) * (TradingDaysPerYear / (2.0 * n)))
            : HonestValue<double?>.Unassessed(PairBacktestEngine.InsufficientObservationsReason);

        return new BacktestMetrics(
            WinRate: winRate,
            GrossTotalPnl: HonestValue<decimal?>.Calculated(grossTotalPnl),
            NetTotalPnl: HonestValue<decimal?>.Calculated(netTotalPnl),
            GrossReturnRatio: HonestValue<double?>.Calculated((double)(grossTotalPnl / capitalBase)),
            NetReturnRatio: HonestValue<double?>.Calculated((double)(netTotalPnl / capitalBase)),
            GrossSharpeRatio: grossSharpe,
            NetSharpeRatio: netSharpe,
            GrossSortinoRatio: grossSortino,
            NetSortinoRatio: netSortino,
            MaxDrawdownRatio: HonestValue<double?>.Calculated(maxDrawdown),
            ProfitFactor: profitFactor,
            AnnualizedTurnover: annualizedTurnover);
    }

    /// <summary>
    /// Computes annualized Sharpe ratio with sample standard deviation (ddof = 1).
    /// </summary>
    internal static HonestValue<double?> ComputeSharpeRatio(ReadOnlySpan<double> dailyReturns, double dailyRiskFreeRate)
    {
        int n = dailyReturns.Length;
        if (n < 2 || !double.IsFinite(dailyRiskFreeRate))
        {
            return HonestValue<double?>.Unassessed(PairBacktestEngine.InsufficientObservationsReason);
        }

        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(dailyReturns[i]))
            {
                return HonestValue<double?>.Unassessed(PairBacktestEngine.InsufficientObservationsReason);
            }

            sum += dailyReturns[i];
        }

        double mean = sum / n;
        double sumSqDiff = 0.0;
        for (int i = 0; i < n; i++)
        {
            double diff = dailyReturns[i] - mean;
            sumSqDiff += diff * diff;
        }

        double stdDev = Math.Sqrt(sumSqDiff / (n - 1));
        if (!double.IsFinite(stdDev) || stdDev < ZeroTolerance)
        {
            return HonestValue<double?>.Unassessed(PairBacktestEngine.ZeroVolatilityReason);
        }

        double sharpe = ((mean - dailyRiskFreeRate) / stdDev) * Math.Sqrt(TradingDaysPerYear);
        return double.IsFinite(sharpe)
            ? HonestValue<double?>.Calculated(sharpe)
            : HonestValue<double?>.Unassessed(PairBacktestEngine.ZeroVolatilityReason);
    }

    /// <summary>
    /// Computes annualized Rollinger-Hoffman Sortino ratio using the full observation count N
    /// as the target downside deviation denominator (never the negative-return count).
    /// </summary>
    internal static HonestValue<double?> ComputeSortinoRatio(ReadOnlySpan<double> dailyReturns, double dailyMar)
    {
        int n = dailyReturns.Length;
        if (n < 2 || !double.IsFinite(dailyMar))
        {
            return HonestValue<double?>.Unassessed(PairBacktestEngine.InsufficientObservationsReason);
        }

        double sum = 0.0;
        double sumSqDownside = 0.0;
        for (int i = 0; i < n; i++)
        {
            double r = dailyReturns[i];
            if (!double.IsFinite(r))
            {
                return HonestValue<double?>.Unassessed(PairBacktestEngine.InsufficientObservationsReason);
            }

            sum += r;
            double shortfall = r - dailyMar;
            if (shortfall < 0.0)
            {
                sumSqDownside += shortfall * shortfall;
            }
        }

        double targetDownsideDeviation = Math.Sqrt(sumSqDownside / n);
        if (!double.IsFinite(targetDownsideDeviation) || targetDownsideDeviation < ZeroTolerance)
        {
            return HonestValue<double?>.Unassessed(PairBacktestEngine.ZeroDownsideDeviationReason);
        }

        double mean = sum / n;
        double sortino = ((mean - dailyMar) / targetDownsideDeviation) * Math.Sqrt(TradingDaysPerYear);
        return double.IsFinite(sortino)
            ? HonestValue<double?>.Calculated(sortino)
            : HonestValue<double?>.Unassessed(PairBacktestEngine.ZeroDownsideDeviationReason);
    }

    /// <summary>
    /// Computes the closed-form O(1) break-even one-way transaction cost in basis points using checked decimal arithmetic:
    /// <c>((grossTotalPnlIncludingDividends - totalBorrowCost) / totalOneWayNotional) * 10_000m</c>.
    /// <paramref name="totalOneWayNotional"/> must be the sum of all executed one-way notionals across both legs
    /// and both entries and exits (plus any rebalances).
    /// </summary>
    internal static HonestValue<decimal?> ComputeBreakEvenOneWayCostBps(
        decimal grossTotalPnlIncludingDividends,
        decimal totalBorrowCost,
        decimal totalOneWayNotional,
        bool costDependentThresholdActive = false)
    {
        if (costDependentThresholdActive)
        {
            return HonestValue<decimal?>.NotApplicable(PairTradingReasonCodes.CostDependentThresholdNonMonotonic);
        }

        if (totalOneWayNotional <= 0m)
        {
            return HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.NoCompletedTrades);
        }

        try
        {
            checked
            {
                decimal preCostPnl = grossTotalPnlIncludingDividends - totalBorrowCost;
                if (preCostPnl <= 0m)
                {
                    return HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.NonPositivePreTransactionPnl);
                }

                decimal breakEvenBps = (preCostPnl / totalOneWayNotional) * BasisPointsScale;
                return HonestValue<decimal?>.Calculated(breakEvenBps);
            }
        }
        catch (OverflowException)
        {
            return HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.NumericOverflow);
        }
    }

    /// <summary>
    /// Computes ex-post 3-regime volatility attribution thresholds using inclusive 20-bar sample standard deviations
    /// and Hyndman-Fan type-7 (R-7) tertile quantiles via <see cref="OrderStatisticsMath.QuantileType7{T}"/>.
    /// </summary>
    internal static VolatilityRegimeDiagnostics ComputeVolatilityRegimesR7(
        ReadOnlySpan<double> dailyNetReturns,
        RegimeSplitMode mode = RegimeSplitMode.RealizedVolatilityTertiles)
    {
        if (mode != RegimeSplitMode.RealizedVolatilityTertiles)
        {
            return new VolatilityRegimeDiagnostics(
                Mode: mode,
                LowerTertileThreshold: HonestValue<double?>.NotApplicable(PairTradingReasonCodes.MultivariateNotRequested),
                UpperTertileThreshold: HonestValue<double?>.NotApplicable(PairTradingReasonCodes.MultivariateNotRequested),
                Buckets: ImmutableArray<VolatilityRegimeBucket>.Empty,
                StatusReason: HonestValue<string?>.NotApplicable(PairTradingReasonCodes.MultivariateNotRequested));
        }

        int n = dailyNetReturns.Length;
        int obsCount = n - (VolatilityRegimeWindow - 1);
        if (obsCount < MinVolatilityRegimeObservations)
        {
            return CreateUnassessedVolatilityRegimes(mode, PairTradingReasonCodes.InsufficientObservationsForRegimeSplit);
        }

        double[] volsBuffer = ArrayPool<double>.Shared.Rent(obsCount);
        double[] sortBuffer = ArrayPool<double>.Shared.Rent(obsCount);
        try
        {
            Span<double> vols = volsBuffer.AsSpan(0, obsCount);
            Span<double> sorted = sortBuffer.AsSpan(0, obsCount);

            for (int t = VolatilityRegimeWindow - 1; t < n; t++)
            {
                int start = t - (VolatilityRegimeWindow - 1);
                double sum = 0.0;
                for (int i = start; i <= t; i++)
                {
                    double r = dailyNetReturns[i];
                    if (!double.IsFinite(r))
                    {
                        return CreateUnassessedVolatilityRegimes(mode, PairTradingReasonCodes.NonFiniteInput);
                    }

                    sum += r;
                }

                double mean = sum / VolatilityRegimeWindow;
                double sumSq = 0.0;
                for (int i = start; i <= t; i++)
                {
                    double d = dailyNetReturns[i] - mean;
                    sumSq += d * d;
                }

                double std = Math.Sqrt(sumSq / (VolatilityRegimeWindow - 1));
                if (!double.IsFinite(std))
                {
                    return CreateUnassessedVolatilityRegimes(mode, PairTradingReasonCodes.NonFiniteInput);
                }

                int idx = t - (VolatilityRegimeWindow - 1);
                vols[idx] = std;
                sorted[idx] = std;
            }

            double? qLow = OrderStatisticsMath.QuantileType7(sorted, 1.0 / 3.0);
            double? qHigh = OrderStatisticsMath.QuantileType7(sorted, 2.0 / 3.0);
            if (!qLow.HasValue || !qHigh.HasValue
                || !double.IsFinite(qLow.Value) || !double.IsFinite(qHigh.Value)
                || qLow.Value >= qHigh.Value)
            {
                return CreateUnassessedVolatilityRegimes(mode, PairTradingReasonCodes.DegenerateVolatilityRegimes);
            }

            int lowCount = 0;
            int midCount = 0;
            int highCount = 0;
            for (int i = 0; i < obsCount; i++)
            {
                double v = vols[i];
                if (v <= qLow.Value)
                {
                    lowCount++;
                }
                else if (v <= qHigh.Value)
                {
                    midCount++;
                }
                else
                {
                    highCount++;
                }
            }

            ImmutableArray<VolatilityRegimeBucket> buckets = ImmutableArray.Create(
                new VolatilityRegimeBucket(
                    "LOW",
                    lowCount,
                    0,
                    HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.NoCompletedTrades),
                    HonestValue<double?>.Unassessed(PairTradingReasonCodes.NoCompletedTrades),
                    HonestValue<double?>.Unassessed(PairTradingReasonCodes.InsufficientObservationsForRegimeSplit)),
                new VolatilityRegimeBucket(
                    "MID",
                    midCount,
                    0,
                    HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.NoCompletedTrades),
                    HonestValue<double?>.Unassessed(PairTradingReasonCodes.NoCompletedTrades),
                    HonestValue<double?>.Unassessed(PairTradingReasonCodes.InsufficientObservationsForRegimeSplit)),
                new VolatilityRegimeBucket(
                    "HIGH",
                    highCount,
                    0,
                    HonestValue<decimal?>.Unassessed(PairTradingReasonCodes.NoCompletedTrades),
                    HonestValue<double?>.Unassessed(PairTradingReasonCodes.NoCompletedTrades),
                    HonestValue<double?>.Unassessed(PairTradingReasonCodes.InsufficientObservationsForRegimeSplit)));

            return new VolatilityRegimeDiagnostics(
                Mode: mode,
                LowerTertileThreshold: HonestValue<double?>.Calculated(qLow.Value),
                UpperTertileThreshold: HonestValue<double?>.Calculated(qHigh.Value),
                Buckets: buckets,
                StatusReason: HonestValue<string?>.Calculated(VolatilityRegimesCalculatedStatus));
        }
        finally
        {
            ArrayPool<double>.Shared.Return(volsBuffer);
            ArrayPool<double>.Shared.Return(sortBuffer);
        }
    }

    private static VolatilityRegimeDiagnostics CreateUnassessedVolatilityRegimes(RegimeSplitMode mode, string reason) =>
        new(
            Mode: mode,
            LowerTertileThreshold: HonestValue<double?>.Unassessed(reason),
            UpperTertileThreshold: HonestValue<double?>.Unassessed(reason),
            Buckets: ImmutableArray<VolatilityRegimeBucket>.Empty,
            StatusReason: HonestValue<string?>.Unassessed(reason));
}
