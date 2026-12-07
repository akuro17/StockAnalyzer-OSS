using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services.Backtest.Rebalance;

/// <summary>
/// Pure trading-calendar and bar-lookup utilities for periodic rebalance backtests.
/// </summary>
internal static class RebalanceCalendar
{
    public static DateOnly[] BuildTradingCalendar(
        IEnumerable<IReadOnlyList<CandleData>> symbolBars,
        DateOnly startDate,
        DateOnly endDate)
    {
        var dates = new SortedSet<DateOnly>();
        foreach (IReadOnlyList<CandleData> bars in symbolBars)
        {
            if (bars.Count == 0)
            {
                continue;
            }

            int idx = FindFirstBarIndexOnOrAfter(bars, startDate);
            for (int i = idx; i < bars.Count; i++)
            {
                DateOnly d = DateOnly.FromDateTime(bars[i].Timestamp);
                if (d > endDate)
                {
                    break;
                }

                dates.Add(d);
            }
        }

        if (dates.Count == 0)
        {
            return Array.Empty<DateOnly>();
        }

        var array = new DateOnly[dates.Count];
        dates.CopyTo(array);
        return array;
    }

    public static List<DateOnly> ComputeEvaluationDates(
        DateOnly[] tradingCalendar,
        RebalanceFrequency frequency,
        int anchorMonth)
    {
        var evaluationDates = new List<DateOnly>();
        if (tradingCalendar.Length < 2)
        {
            return evaluationDates;
        }

        HashSet<int>? allowedMonths = frequency switch
        {
            RebalanceFrequency.Monthly => null,
            RebalanceFrequency.Annual => new HashSet<int> { anchorMonth },
            RebalanceFrequency.Quarterly => new HashSet<int>
            {
                anchorMonth,
                ((anchorMonth - 1 + 3) % 12) + 1,
                ((anchorMonth - 1 + 6) % 12) + 1,
                ((anchorMonth - 1 + 9) % 12) + 1
            },
            _ => throw new ArgumentOutOfRangeException(nameof(frequency), frequency, "Unsupported rebalance frequency.")
        };

        // Never consider the very last date in tradingCalendar: an evaluation date E MUST have a later date in T.
        for (int i = 0; i < tradingCalendar.Length - 1; i++)
        {
            DateOnly current = tradingCalendar[i];
            DateOnly next = tradingCalendar[i + 1];
            bool isMonthEndInT = current.Year != next.Year || current.Month != next.Month;
            if (!isMonthEndInT)
            {
                continue;
            }

            if (allowedMonths is null || allowedMonths.Contains(current.Month))
            {
                evaluationDates.Add(current);
            }
        }

        return evaluationDates;
    }

    public static int FindFirstBarIndexOnOrAfter(IReadOnlyList<CandleData> bars, DateOnly date)
    {
        int lo = 0;
        int hi = bars.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (DateOnly.FromDateTime(bars[mid].Timestamp) < date)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    public static int FindLastBarIndexOnOrBefore(IReadOnlyList<CandleData> bars, DateOnly date)
    {
        int lo = 0;
        int hi = bars.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (DateOnly.FromDateTime(bars[mid].Timestamp) <= date)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo - 1;
    }

    public static int FindFirstBarIndexInWindow(
        IReadOnlyList<CandleData> bars,
        DateOnly afterExclusive,
        DateOnly maxInclusive)
    {
        if (afterExclusive >= maxInclusive || bars.Count == 0)
        {
            return -1;
        }

        int lo = 0;
        int hi = bars.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (DateOnly.FromDateTime(bars[mid].Timestamp) <= afterExclusive)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        if (lo >= bars.Count)
        {
            return -1;
        }

        return DateOnly.FromDateTime(bars[lo].Timestamp) <= maxInclusive ? lo : -1;
    }
}
