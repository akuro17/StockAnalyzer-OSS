using System;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services.Backtest.Engine;

/// <summary>
/// Causal forward-fill alignment of a higher-timeframe indicator series onto the run's own bar
/// indices (plan section 3.2.3 of
/// docs/sa_implementation_plan_BacktestComparisonSignals). On-disk Weekly/Monthly Parquet data
/// is period-START stamped (empirically confirmed against real data), so naively taking "the latest
/// higher-timeframe row whose Timestamp &lt;= T" would leak a still-forming period's own value
/// backward in time. The safe rule used here needs no calendar arithmetic for either Weekly or
/// Monthly: find the period CONTAINING T, then step back ONE index to its immediate predecessor — the
/// most recently CLOSED period — and use that value instead.
/// </summary>
public static class TimeframeAlignment
{
    /// <summary>
    /// For each bar in <paramref name="baseBars"/>, returns the value of the most recently CLOSED
    /// <paramref name="higherTimeframeBars"/> period as of that base bar's own timestamp, or null if
    /// no higher-timeframe period has closed yet. <paramref name="higherTimeframeBars"/> and
    /// <paramref name="higherTimeframeValues"/> must be the same length and index-aligned (value[i]
    /// belongs to bar[i]); both must already be in chronological order, as every Backtest bar array is.
    /// </summary>
    public static ImmutableArray<decimal?> Align(
        ImmutableArray<CandleData> baseBars,
        ImmutableArray<CandleData> higherTimeframeBars,
        ImmutableArray<decimal?> higherTimeframeValues)
    {
        if (higherTimeframeBars.Length != higherTimeframeValues.Length)
        {
            throw new ArgumentException(
                "higherTimeframeBars and higherTimeframeValues must have the same length (index-aligned).",
                nameof(higherTimeframeValues));
        }

        var aligned = new decimal?[baseBars.Length];
        for (int i = 0; i < baseBars.Length; i++)
        {
            int lastClosedPeriodIndex = LastClosedPeriodIndex(higherTimeframeBars, baseBars[i].Timestamp);
            aligned[i] = lastClosedPeriodIndex >= 0 ? higherTimeframeValues[lastClosedPeriodIndex] : null;
        }
        return aligned.ToImmutableArray();
    }

    /// <summary>
    /// Aligns <paramref name="higherTimeframeValues"/> onto <paramref name="baseBars"/> by counting
    /// <paramref name="periodOffset"/> periods backward in higher-timeframe index space using the specified
    /// <paramref name="closureRule"/>.
    /// </summary>
    public static ImmutableArray<decimal?> AlignWithPeriodOffset(
        ImmutableArray<CandleData> baseBars,
        ImmutableArray<CandleData> higherTimeframeBars,
        ImmutableArray<decimal?> higherTimeframeValues,
        TimeFrame baseFrame,
        TimeFrame higherFrame,
        int periodOffset,
        HigherTimeframeClosureRule closureRule)
    {
        if (baseBars.IsDefault)
        {
            throw new ArgumentException("baseBars must not be default.", nameof(baseBars));
        }

        if (higherTimeframeBars.IsDefault)
        {
            throw new ArgumentException("higherTimeframeBars must not be default.", nameof(higherTimeframeBars));
        }

        if (higherTimeframeValues.IsDefault)
        {
            throw new ArgumentException("higherTimeframeValues must not be default.", nameof(higherTimeframeValues));
        }

        if (higherTimeframeBars.Length != higherTimeframeValues.Length)
        {
            throw new ArgumentException(
                "higherTimeframeBars and higherTimeframeValues must have the same length (index-aligned).",
                nameof(higherTimeframeValues));
        }

        if (periodOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(periodOffset), periodOffset, "periodOffset must be non-negative.");
        }

        if (!Enum.IsDefined(closureRule))
        {
            throw new ArgumentOutOfRangeException(
                nameof(closureRule),
                closureRule,
                "closureRule must be a defined HigherTimeframeClosureRule value.");
        }

        if (closureRule == HigherTimeframeClosureRule.CalendarPeriodEnd)
        {
            if (!TimeFrameAggregator.IsPeriodFrame(higherFrame))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(higherFrame),
                    higherFrame,
                    "CalendarPeriodEnd requires higherFrame to be a period frame (W1 or MN1).");
            }

            if (baseFrame is not (TimeFrame.D1 or TimeFrame.W1 or TimeFrame.MN1))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(baseFrame),
                    baseFrame,
                    "CalendarPeriodEnd requires baseFrame to be D1, W1, or MN1.");
            }

            if (higherFrame <= baseFrame)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(higherFrame),
                    higherFrame,
                    "higherFrame must be strictly coarser than baseFrame.");
            }
        }

        if (baseBars.Length == 0)
        {
            return ImmutableArray<decimal?>.Empty;
        }

        var aligned = new decimal?[baseBars.Length];
        if (higherTimeframeBars.Length == 0)
        {
            return ImmutableCollectionsMarshal.AsImmutableArray(aligned);
        }

        bool useCalendarClosure = closureRule == HigherTimeframeClosureRule.CalendarPeriodEnd;
        for (int i = 0; i < baseBars.Length; i++)
        {
            int p = FindLastIndexAtOrBefore(higherTimeframeBars, baseBars[i].Timestamp);
            int c;
            if (p < 0)
            {
                c = -1;
            }
            else if (!useCalendarClosure)
            {
                c = p - 1;
            }
            else
            {
                DateTime referenceDate = TimeFrameAggregator.PeriodEnd(baseBars[i].Timestamp, baseFrame);
                c = !TimeFrameAggregator.IsPartialPeriod(higherTimeframeBars[p].Timestamp, higherFrame, referenceDate)
                    ? p
                    : p - 1;
            }

            aligned[i] = c >= periodOffset ? higherTimeframeValues[c - periodOffset] : null;
        }

        return ImmutableCollectionsMarshal.AsImmutableArray(aligned);
    }

    internal static int LastClosedPeriodIndex(ImmutableArray<CandleData> periods, DateTime at)
        => FindLastIndexAtOrBefore(periods, at) - 1;

    /// <summary>Binary search for the last index whose Timestamp is &lt;= <paramref name="timestamp"/>.
    /// Returns -1 if every row's Timestamp is after it (no containing period found yet).</summary>
    private static int FindLastIndexAtOrBefore(ImmutableArray<CandleData> bars, DateTime timestamp)
    {
        int lo = 0, hi = bars.Length - 1, result = -1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (bars[mid].Timestamp <= timestamp)
            {
                result = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return result;
    }
}
