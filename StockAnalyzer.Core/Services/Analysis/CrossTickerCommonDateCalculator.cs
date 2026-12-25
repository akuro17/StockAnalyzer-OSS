using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.Services.Analysis;

/// <summary>
/// The one definition of how an indicator that compares two symbols reads their bars: it is calculated only on the dates BOTH symbols have a bar.
/// <list type="bullet">
/// <item>A bar of the evaluated symbol without a comparison bar has no value. Nothing is carried forward.</item>
/// <item>Windows, lags and recursive smoothing count the shared bars.</item>
/// <item>A run of more than <c>maxGapBars</c> unshared bars splits the shared bars into segments, and the calculation starts again in each one.</item>
/// <item>With equal calendars the result is the indicator's own calculation, unchanged.</item>
/// </list>
/// A value depends only on bars up to its own date of both symbols. The indicator classes are not changed: they are given two series of equal calendars.
/// The match key is the ISO week or calendar month for W1 and MN1, the exact timestamp when both series are intraday, else the calendar date.
/// When the comparison symbol has several bars of one key, the first is used.
/// </summary>
public static class CrossTickerCommonDateCalculator
{
    /// <summary>
    /// Calculates <paramref name="indicator"/> (configured, implementing <see cref="ICrossTickerIndicator"/>) over <paramref name="primary"/> and
    /// <paramref name="comparison"/>. Every series of the result has one value per primary bar. Without a comparison symbol (Price vs Volume), or without
    /// primary bars, this is the indicator's own calculation. The indicator is given other comparison bars by this call, so set none beforehand.
    /// </summary>
    public static IIndicatorResult Calculate(
        ICoreIndicator indicator,
        IReadOnlyList<CoreCandleData> primary,
        IReadOnlyList<CoreCandleData?>? comparison,
        TimeFrame timeFrame,
        int maxGapBars)
    {
        ArgumentNullException.ThrowIfNull(indicator);
        if (indicator is not ICrossTickerIndicator crossTicker)
        {
            throw new ArgumentException($"{indicator.GetType().Name} does not compare two symbols.", nameof(indicator));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(maxGapBars, 1);

        if (primary is null || primary.Count == 0 || string.IsNullOrWhiteSpace(crossTicker.ComparisonSymbol))
        {
            return indicator.Calculate(primary!);
        }

        CoreCandleData?[] matched = Match(primary, comparison, timeFrame, out int matchedCount);
        if (matchedCount == 0)
        {
            // A named comparison symbol without a shared bar: the indicator reports no value on every bar.
            crossTicker.SetSecondaryCandles(null);
            return indicator.Calculate(primary);
        }

        if (matchedCount == primary.Count)
        {
            crossTicker.SetSecondaryCandles(matched);
            return indicator.Calculate(primary);
        }

        var indices = new int[matchedCount];
        for (int i = 0, k = 0; i < matched.Length; i++)
        {
            if (matched[i] is not null)
            {
                indices[k++] = i;
            }
        }

        var names = new List<string>();
        var output = new Dictionary<string, decimal?[]>(StringComparer.OrdinalIgnoreCase);
        int segmentStart = 0;
        for (int j = 1; j <= indices.Length; j++)
        {
            if (j < indices.Length && indices[j] - indices[j - 1] - 1 <= maxGapBars)
            {
                continue;
            }

            int length = j - segmentStart;
            var segmentPrimary = new CoreCandleData[length];
            var segmentComparison = new CoreCandleData?[length];
            for (int k = 0; k < length; k++)
            {
                int index = indices[segmentStart + k];
                segmentPrimary[k] = primary[index];
                segmentComparison[k] = matched[index];
            }

            crossTicker.SetSecondaryCandles(segmentComparison);
            IIndicatorResult result = indicator.Calculate(segmentPrimary);
            if (!result.IsSuccessful)
            {
                return result;
            }

            // Copied before the next segment is calculated: an indicator reuses its internal lists.
            IReadOnlyList<string> resultNames = result.SeriesNamesList;
            for (int n = 0; n < resultNames.Count; n++)
            {
                string name = resultNames[n];
                if (!output.TryGetValue(name, out decimal?[]? values))
                {
                    values = new decimal?[primary.Count];
                    output[name] = values;
                    names.Add(name);
                }

                IReadOnlyList<decimal?> series = result.GetSeries(name);
                int count = Math.Min(length, series.Count);
                for (int k = 0; k < count; k++)
                {
                    values[indices[segmentStart + k]] = series[k];
                }
            }

            segmentStart = j;
        }

        var ordered = new Dictionary<string, IReadOnlyList<decimal?>>(names.Count);
        foreach (string name in names)
        {
            ordered[name] = output[name];
        }

        return IndicatorResult.Success(ordered);
    }

    /// <summary>The number of bars of <paramref name="primary"/> from <paramref name="startIndex"/> that have no comparison bar.</summary>
    public static int CountUnmatched(
        IReadOnlyList<CoreCandleData> primary,
        IReadOnlyList<CoreCandleData?>? comparison,
        TimeFrame timeFrame,
        int startIndex)
        => CountUnmatched(primary, comparison, timeFrame, startIndex, out _);

    /// <summary>
    /// <see cref="CountUnmatched(IReadOnlyList{CoreCandleData}, IReadOnlyList{CoreCandleData?}?, TimeFrame, int)"/> also reporting the index of the first
    /// such bar (-1 when every bar has a comparison bar).
    /// </summary>
    public static int CountUnmatched(
        IReadOnlyList<CoreCandleData> primary,
        IReadOnlyList<CoreCandleData?>? comparison,
        TimeFrame timeFrame,
        int startIndex,
        out int firstUnmatchedIndex)
        => CountUnmatched(primary, comparison, timeFrame, startIndex, out firstUnmatchedIndex, null);

    internal static int CountUnmatched(IReadOnlyList<CoreCandleData> primary, IReadOnlyList<CoreCandleData?>? comparison,
        TimeFrame timeFrame, int startIndex, out int firstUnmatchedIndex, bool[]? unmatchedMask)
    {
        ArgumentNullException.ThrowIfNull(primary);
        if (unmatchedMask is not null && unmatchedMask.Length != primary.Count)
            throw new ArgumentException("The mask must match the primary series length.", nameof(unmatchedMask));
        ArgumentOutOfRangeException.ThrowIfNegative(startIndex);

        CoreCandleData?[] matched = Match(primary, comparison, timeFrame, out _);
        if (unmatchedMask is not null)
            for (int i = startIndex; i < matched.Length; i++) unmatchedMask[i] = matched[i] is null;
        int unmatched = 0;
        firstUnmatchedIndex = -1;
        for (int i = startIndex; i < matched.Length; i++)
        {
            if (matched[i] is null)
            {
                if (unmatched == 0)
                {
                    firstUnmatchedIndex = i;
                }

                unmatched++;
            }
        }

        return unmatched;
    }

    /// <summary>For every primary bar its comparison bar, re-dated to the primary timestamp so the indicator's own date pairing matches one to one; else null.</summary>
    private static CoreCandleData?[] Match(
        IReadOnlyList<CoreCandleData> primary,
        IReadOnlyList<CoreCandleData?>? comparison,
        TimeFrame timeFrame,
        out int matchedCount)
    {
        matchedCount = 0;
        var matched = new CoreCandleData?[primary.Count];
        if (comparison is null || comparison.Count == 0)
        {
            return matched;
        }

        bool byPeriod = TimeFrameAggregator.IsPeriodFrame(timeFrame);
        bool byTimestamp = !byPeriod && HasIntradayTimestamp(primary) && HasIntradayTimestamp(comparison);

        long KeyOf(DateTime timestamp)
            => byPeriod
                ? TimeFrameAggregator.GetPeriodKey(timestamp, timeFrame)
                : byTimestamp ? timestamp.Ticks : timestamp.Date.Ticks;

        // Only a comparison bar whose key lies within the primary's keys can match one. The comparison is often the whole stored history while the
        // primary is a window of it, and this runs once per screened symbol, so the lookup holds the overlap only.
        long firstKey = long.MaxValue;
        long lastKey = long.MinValue;
        for (int i = 0; i < primary.Count; i++)
        {
            if (primary[i].Timestamp == default) continue;
            long key = KeyOf(primary[i].Timestamp);
            firstKey = Math.Min(firstKey, key);
            lastKey = Math.Max(lastKey, key);
        }

        var byKey = new Dictionary<long, CoreCandleData>(Math.Min(comparison.Count, primary.Count));
        for (int i = 0; i < comparison.Count; i++)
        {
            if (comparison[i] is { } bar && bar.Timestamp != default)
            {
                long key = KeyOf(bar.Timestamp);
                if (key >= firstKey && key <= lastKey)
                {
                    byKey.TryAdd(key, bar);
                }
            }
        }

        for (int i = 0; i < primary.Count; i++)
        {
            DateTime timestamp = primary[i].Timestamp;
            if (timestamp != default && byKey.TryGetValue(KeyOf(timestamp), out CoreCandleData? bar))
            {
                matched[i] = bar.Timestamp == timestamp ? bar : bar with { Timestamp = timestamp };
                matchedCount++;
            }
        }

        return matched;
    }

    private static bool HasIntradayTimestamp(IReadOnlyList<CoreCandleData?> bars)
    {
        for (int i = 0; i < bars.Count; i++)
        {
            if (bars[i] is { } bar && bar.Timestamp != default && bar.Timestamp.TimeOfDay != TimeSpan.Zero)
            {
                return true;
            }
        }

        return false;
    }
}
