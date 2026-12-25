using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Core.Drawing.Values;

/// <summary>
/// Pure headless mathematical engine and Data-tab value calculator for <c>RelativePerformanceLine</c>.
/// Uses <see cref="decimal"/> arithmetic throughout, reusing <see cref="ComparisonSeriesCalculator.PerformanceValue"/>
/// and <see cref="DrawingValueFormat.Culture"/>.
/// </summary>
public static class RelativePerformanceLineValues
{
    private const string PercentFormat = "+0.00;-0.00;0.00";
    private const string NoValueText = "-";

    /// <summary>
    /// Normalizes, deduplicates (alias-aware via <see cref="SymbolHelper.IsSameSymbol"/>), excludes the primary symbol,
    /// and caps comparison symbols to <see cref="RelativePerformanceLineDefaults.MaxComparisonTargets"/>.
    /// </summary>
    public static IReadOnlyList<string> NormalizeComparisonSymbols(string? primarySymbol, IEnumerable<string>? rawSymbols)
    {
        if (rawSymbols == null)
        {
            return Array.Empty<string>();
        }

        var normalized = new List<string>(RelativePerformanceLineDefaults.MaxComparisonTargets);
        foreach (string? raw in rawSymbols)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string candidate = raw.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(primarySymbol) && SymbolHelper.IsSameSymbol(candidate, primarySymbol))
            {
                continue;
            }

            bool duplicate = false;
            for (int i = 0; i < normalized.Count; i++)
            {
                if (SymbolHelper.IsSameSymbol(normalized[i], candidate))
                {
                    duplicate = true;
                    break;
                }
            }

            if (duplicate)
            {
                continue;
            }

            normalized.Add(candidate);
            if (normalized.Count >= RelativePerformanceLineDefaults.MaxComparisonTargets)
            {
                break;
            }
        }

        return normalized;
    }

    /// <summary>
    /// Finds the nearest bar index to <paramref name="anchorTime"/> in ascending <paramref name="candles"/>.
    /// Ties favor the earlier bar. Returns -1 when empty.
    /// </summary>
    public static int FindNearestAnchorIndex(IReadOnlyList<CoreCandleData>? candles, DateTime anchorTime)
    {
        if (candles == null || candles.Count == 0)
        {
            return -1;
        }

        int low = 0;
        int high = candles.Count - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) >> 1);
            DateTime ts = candles[mid].Timestamp;
            if (ts == anchorTime)
            {
                return mid;
            }

            if (ts < anchorTime)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (high < 0) return 0;
        if (low >= candles.Count) return candles.Count - 1;

        long distLow = Math.Abs((candles[low].Timestamp - anchorTime).Ticks);
        long distHigh = Math.Abs((candles[high].Timestamp - anchorTime).Ticks);
        return distHigh <= distLow ? high : low;
    }

    /// <summary>
    /// Finds the nearest bar index to <paramref name="anchorTime"/> in ascending <paramref name="timestamps"/>.
    /// </summary>
    public static int FindNearestAnchorIndex(IReadOnlyList<DateTime>? timestamps, DateTime anchorTime)
    {
        if (timestamps == null || timestamps.Count == 0)
        {
            return -1;
        }

        int low = 0;
        int high = timestamps.Count - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) >> 1);
            DateTime ts = timestamps[mid];
            if (ts == anchorTime)
            {
                return mid;
            }

            if (ts < anchorTime)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (high < 0) return 0;
        if (low >= timestamps.Count) return timestamps.Count - 1;

        long distLow = Math.Abs((timestamps[low] - anchorTime).Ticks);
        long distHigh = Math.Abs((timestamps[high] - anchorTime).Ticks);
        return distHigh <= distLow ? high : low;
    }

    /// <summary>
    /// Computes both Line Mode normalized trajectories and Rate-of-Change Bar Mode items.
    /// When <paramref name="alignedData"/> is supplied, multi-symbol timelines use it directly;
    /// when comparison symbols are empty, falls back to the primary symbol's N-period-ago self-comparison.
    /// </summary>
    public static RelativePerformanceLineResult Calculate(
        string? primarySymbol,
        IReadOnlyList<CoreCandleData>? primaryCandles,
        DateTime anchorTime,
        RelativePerformanceLineOptions? options = null,
        ComparisonAlignedData? alignedData = null)
    {
        options ??= new RelativePerformanceLineOptions();

        string effectivePrimary = string.IsNullOrWhiteSpace(primarySymbol)
            ? (!string.IsNullOrWhiteSpace(alignedData?.PrimarySymbol) ? alignedData.PrimarySymbol.Trim().ToUpperInvariant() : "PRIMARY")
            : primarySymbol.Trim().ToUpperInvariant();

        int preBars = options.ShowPreLine
            ? Math.Clamp(options.PreLinePeriodBars, RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars)
            : 0;
        int postBars = options.ShowPostLine
            ? Math.Clamp(options.PostLinePeriodBars, RelativePerformanceLineDefaults.MinPeriodBars, RelativePerformanceLineDefaults.MaxPeriodBars)
            : 0;
        int selfLookback = Math.Clamp(
            options.SelfLookbackPeriodBars,
            RelativePerformanceLineDefaults.MinSelfLookbackPeriodBars,
            RelativePerformanceLineDefaults.MaxSelfLookbackPeriodBars);
        int rocPeriod = Math.Clamp(
            options.RateOfChangePeriodBars,
            RelativePerformanceLineDefaults.MinRateOfChangePeriodBars,
            RelativePerformanceLineDefaults.MaxRateOfChangePeriodBars);

        IReadOnlyList<string> comparisonSymbols = NormalizeComparisonSymbols(effectivePrimary, options.ComparisonSymbols);
        bool isSelfComparison = comparisonSymbols.Count == 0;

        // Build unified timeline & per-series close arrays
        DateTime[] timelineTimestamps;
        var closeSeriesList = new List<(string Symbol, string Label, int ColorSlot, bool IsSelfLag, decimal?[] Closes)>();

        if (!isSelfComparison && alignedData != null && alignedData.Timestamps.Length > 0)
        {
            timelineTimestamps = alignedData.Timestamps;
            decimal?[] primaryCloses = ExtractAlignedCloses(alignedData, effectivePrimary, timelineTimestamps.Length)
                ?? (primaryCandles != null ? MapCandlesToTimeline(primaryCandles, timelineTimestamps) : new decimal?[timelineTimestamps.Length]);

            closeSeriesList.Add((effectivePrimary, effectivePrimary, 0, false, primaryCloses));

            int slot = 1;
            for (int i = 0; i < comparisonSymbols.Count; i++)
            {
                string sym = comparisonSymbols[i];
                decimal?[]? compCloses = ExtractAlignedCloses(alignedData, sym, timelineTimestamps.Length);
                if (compCloses == null)
                {
                    // Symbol excluded or unavailable in alignedData: preserve slot determinism and mark empty
                    compCloses = new decimal?[timelineTimestamps.Length];
                }

                closeSeriesList.Add((sym, sym, slot++, false, compCloses));
            }
        }
        else
        {
            if (primaryCandles == null || primaryCandles.Count == 0)
            {
                return RelativePerformanceLineResult.Empty;
            }

            int count = primaryCandles.Count;
            timelineTimestamps = new DateTime[count];
            var primaryCloses = new decimal?[count];
            for (int i = 0; i < count; i++)
            {
                timelineTimestamps[i] = primaryCandles[i].Timestamp;
                primaryCloses[i] = primaryCandles[i].Close;
            }

            closeSeriesList.Add((effectivePrimary, effectivePrimary, 0, false, primaryCloses));

            if (!isSelfComparison)
            {
                // Multi-symbol configured, but alignedData has not arrived yet: show primary + empty placeholders until async fetch completes.
                int slot = 1;
                for (int i = 0; i < comparisonSymbols.Count; i++)
                {
                    string sym = comparisonSymbols[i];
                    closeSeriesList.Add((sym, sym, slot++, false, new decimal?[count]));
                }
            }
        }

        int timelineCount = timelineTimestamps.Length;
        if (timelineCount == 0)
        {
            return RelativePerformanceLineResult.Empty;
        }

        int anchorIndex = FindNearestAnchorIndex(timelineTimestamps, anchorTime);
        if (anchorIndex < 0)
        {
            return RelativePerformanceLineResult.Empty;
        }

        int totalWindowPoints = preBars + 1 + postBars;
        var plotTimestamps = new DateTime?[totalWindowPoints];
        for (int m = 0; m < totalWindowPoints; m++)
        {
            int k = m - preBars;
            int idx = anchorIndex + k;
            if (idx >= 0 && idx < timelineCount)
            {
                plotTimestamps[m] = timelineTimestamps[idx];
            }
        }

        // 1. Line Mode trajectories
        var lineSeries = new List<RelativePerformanceLineSeries>(closeSeriesList.Count + (isSelfComparison ? 1 : 0));
        for (int s = 0; s < closeSeriesList.Count; s++)
        {
            var entry = closeSeriesList[s];
            lineSeries.Add(BuildLineSeries(
                entry.Symbol,
                entry.Label,
                entry.ColorSlot,
                entry.IsSelfLag,
                entry.Closes,
                anchorIndex,
                anchorIndex,
                preBars,
                postBars));
        }

        if (isSelfComparison)
        {
            decimal?[] primaryCloses = closeSeriesList[0].Closes;
            int laggedAnchorIndex = anchorIndex - selfLookback;
            string lagLabel = $"{effectivePrimary} (-{selfLookback})";
            lineSeries.Add(BuildLineSeries(
                lagLabel,
                lagLabel,
                colorSlot: 1,
                isSelfLag: true,
                closes: primaryCloses,
                sourceBaseIndex: laggedAnchorIndex,
                chartAnchorIndex: anchorIndex,
                preBars: preBars,
                postBars: postBars));
        }

        // 2. Rate-of-Change Bar Mode evaluations (NO silent clamping)
        var barItems = new List<RelativePerformanceBarItem>(closeSeriesList.Count + (isSelfComparison ? 1 : 0));
        var missingBarItems = new List<RelativePerformanceBarItem>();

        for (int s = 0; s < closeSeriesList.Count; s++)
        {
            var entry = closeSeriesList[s];
            EvaluateBarItem(
                entry.Symbol,
                entry.Label,
                entry.ColorSlot,
                entry.IsSelfLag,
                entry.Closes,
                anchorIndex,
                rocPeriod,
                options.BarDirection,
                barItems,
                missingBarItems);
        }

        if (isSelfComparison)
        {
            decimal?[] primaryCloses = closeSeriesList[0].Closes;
            int laggedAnchorIndex = anchorIndex - selfLookback;
            string lagLabel = $"{effectivePrimary} (-{selfLookback})";
            EvaluateBarItem(
                lagLabel,
                lagLabel,
                colorSlot: 1,
                isSelfLag: true,
                closes: primaryCloses,
                baseIndex: laggedAnchorIndex,
                rocPeriod: rocPeriod,
                direction: options.BarDirection,
                validOut: barItems,
                missingOut: missingBarItems);
        }

        barItems.Sort(static (a, b) =>
        {
            int cmp = b.ChangePercent!.Value.CompareTo(a.ChangePercent!.Value);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Symbol, b.Symbol);
        });

        string directionPrefix = options.BarDirection == RelativePerformanceBarDirection.Forward
            ? string.Create(DrawingValueFormat.Culture, $"Forward (+{rocPeriod} bars)")
            : string.Create(DrawingValueFormat.Culture, $"Backward (-{rocPeriod} bars)");

        string barContextLabel = barItems.Count == 0
            ? $"{directionPrefix} [Out of range]"
            : directionPrefix;

        return new RelativePerformanceLineResult(
            IsValid: true,
            IsSelfComparisonMode: isSelfComparison,
            DisplayMode: options.DisplayMode,
            BarDirection: options.BarDirection,
            RateOfChangePeriodBars: rocPeriod,
            PrimarySymbol: effectivePrimary,
            AnchorTimelineIndex: anchorIndex,
            AnchorOffsetIndex: preBars,
            PreBars: preBars,
            PostBars: postBars,
            PlotTimestamps: plotTimestamps,
            LineSeries: lineSeries,
            BarItems: barItems,
            MissingBarItems: missingBarItems,
            BarContextLabel: barContextLabel);
    }

    /// <summary>
    /// Computes the symmetric Y half-span <c>M</c> exclusively across calculated non-null points within
    /// <c>[minVisibleOffsetIndex .. maxVisibleOffsetIndex]</c>, floored by <see cref="RelativePerformanceLineDefaults.MinPercentSpan"/>
    /// and multiplied by <see cref="RelativePerformanceLineDefaults.HeadroomMultiplier"/>.
    /// </summary>
    public static decimal ComputeVisibleSymmetricHalfSpan(
        RelativePerformanceLineResult result,
        int minVisibleOffsetIndex,
        int maxVisibleOffsetIndex)
    {
        if (result == null || !result.IsValid || result.PlotTimestamps.Length == 0)
        {
            return RelativePerformanceLineDefaults.MinPercentSpan * RelativePerformanceLineDefaults.HeadroomMultiplier;
        }

        int start = Math.Max(0, minVisibleOffsetIndex);
        int end = Math.Min(result.PlotTimestamps.Length - 1, maxVisibleOffsetIndex);
        decimal maxAbs = 0m;

        if (start <= end)
        {
            for (int s = 0; s < result.LineSeries.Count; s++)
            {
                var series = result.LineSeries[s];
                if (!series.HasValidBase)
                {
                    continue;
                }

                decimal?[] values = series.Values;
                int seriesEnd = Math.Min(end, values.Length - 1);
                for (int m = start; m <= seriesEnd; m++)
                {
                    if (values[m] is not { } val)
                    {
                        continue;
                    }

                    decimal absVal = val == decimal.MinValue ? decimal.MaxValue : Math.Abs(val);
                    if (absVal > maxAbs)
                    {
                        maxAbs = absVal;
                    }
                }
            }
        }

        decimal effective = Math.Max(RelativePerformanceLineDefaults.MinPercentSpan, maxAbs);
        try
        {
            return effective * RelativePerformanceLineDefaults.HeadroomMultiplier;
        }
        catch (OverflowException)
        {
            return decimal.MaxValue;
        }
    }

    /// <summary>
    /// Builds deterministic en-US Data Window / Chart Information rows for the current cursor time.
    /// </summary>
    public static IReadOnlyList<DrawingCalculatedValue> BuildCalculatedValues(
        RelativePerformanceLineResult result,
        DrawingAnchor anchor,
        DateTime cursorTime,
        IndicatorColor objectColor,
        Func<int, IndicatorColor>? paletteColorResolver = null)
    {
        DateTime lineTime = anchor.Time;
        double offsetDays = (cursorTime - lineTime).TotalDays;
        decimal offsetDaysDec = (decimal)Math.Round(offsetDays, 1);
        string sign = offsetDays >= 0 ? "+" : string.Empty;

        var rows = new List<DrawingCalculatedValue>
        {
            new("LineDate", "Line Date", null, lineTime.ToString("yyyy-MM-dd HH:mm", DrawingValueFormat.Culture), objectColor),
            new("Offset", "Time Offset", offsetDaysDec, string.Create(DrawingValueFormat.Culture, $"{sign}{offsetDays:F1} days"), IndicatorColor.Gray)
        };

        if (result == null || !result.IsValid)
        {
            return rows;
        }

        Func<int, IndicatorColor> resolveColor = paletteColorResolver ?? (slot => ChartColorPalette.Get(slot, isDark: true));

        if (result.DisplayMode == RelativePerformanceDisplayMode.Bar)
        {
            rows.Add(new DrawingCalculatedValue("Mode", "Mode", null, result.BarContextLabel, IndicatorColor.Gray));

            for (int i = 0; i < result.BarItems.Count; i++)
            {
                var item = result.BarItems[i];
                decimal val = item.ChangePercent!.Value;
                rows.Add(new DrawingCalculatedValue(
                    $"Bar_{item.Symbol}",
                    item.DisplayLabel,
                    val,
                    FormatPercent(val),
                    resolveColor(item.ColorSlotIndex)));
            }

            for (int i = 0; i < result.MissingBarItems.Count; i++)
            {
                var item = result.MissingBarItems[i];
                rows.Add(new DrawingCalculatedValue(
                    $"Bar_{item.Symbol}",
                    item.DisplayLabel,
                    null,
                    NoValueText,
                    resolveColor(item.ColorSlotIndex)));
            }

            return rows;
        }

        rows.Add(new DrawingCalculatedValue(
            "Mode",
            "Mode",
            null,
            string.Create(DrawingValueFormat.Culture, $"Line (-{result.PreBars} / +{result.PostBars} bars)"),
            IndicatorColor.Gray));

        int cursorOffset = FindWindowOffsetForTimestamp(result.PlotTimestamps, cursorTime);
        for (int s = 0; s < result.LineSeries.Count; s++)
        {
            var series = result.LineSeries[s];
            decimal? val = (cursorOffset >= 0 && cursorOffset < series.Values.Length)
                ? series.Values[cursorOffset]
                : null;

            rows.Add(new DrawingCalculatedValue(
                $"Series_{series.Symbol}",
                series.DisplayLabel,
                val,
                val.HasValue ? FormatPercent(val.Value) : NoValueText,
                resolveColor(series.ColorSlotIndex)));
        }

        return rows;
    }

    internal static decimal? SafePerformance(decimal close, decimal baseClose)
    {
        if (baseClose <= 0m || close <= 0m)
        {
            return null;
        }

        try
        {
            return ComparisonSeriesCalculator.PerformanceValue(close, baseClose);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static RelativePerformanceLineSeries BuildLineSeries(
        string symbol,
        string displayLabel,
        int colorSlot,
        bool isSelfLag,
        decimal?[] closes,
        int sourceBaseIndex,
        int chartAnchorIndex,
        int preBars,
        int postBars)
    {
        int totalWindowPoints = preBars + 1 + postBars;
        var values = new decimal?[totalWindowPoints];

        if (sourceBaseIndex < 0 || sourceBaseIndex >= closes.Length || closes[sourceBaseIndex] is not { } baseClose || baseClose <= 0m)
        {
            return new RelativePerformanceLineSeries(symbol, displayLabel, colorSlot, isSelfLag, HasValidBase: false, Values: values);
        }

        for (int m = 0; m < totalWindowPoints; m++)
        {
            int k = m - preBars;
            int chartIdx = chartAnchorIndex + k;
            int srcIdx = sourceBaseIndex + k;

            if (chartIdx < 0 || chartIdx >= closes.Length || srcIdx < 0 || srcIdx >= closes.Length)
            {
                continue;
            }

            if (closes[srcIdx] is not { } close)
            {
                continue;
            }

            values[m] = SafePerformance(close, baseClose);
        }

        return new RelativePerformanceLineSeries(symbol, displayLabel, colorSlot, isSelfLag, HasValidBase: true, Values: values);
    }

    private static void EvaluateBarItem(
        string symbol,
        string displayLabel,
        int colorSlot,
        bool isSelfLag,
        decimal?[] closes,
        int baseIndex,
        int rocPeriod,
        RelativePerformanceBarDirection direction,
        List<RelativePerformanceBarItem> validOut,
        List<RelativePerformanceBarItem> missingOut)
    {
        int startIndex;
        int endIndex;
        if (direction == RelativePerformanceBarDirection.Forward)
        {
            startIndex = baseIndex;
            endIndex = baseIndex + rocPeriod;
        }
        else
        {
            startIndex = baseIndex - rocPeriod;
            endIndex = baseIndex;
        }

        // Strict out-of-range check: NEVER silently clamp to an available boundary bar.
        if (startIndex < 0 || endIndex < 0 || startIndex >= closes.Length || endIndex >= closes.Length)
        {
            missingOut.Add(new RelativePerformanceBarItem(symbol, displayLabel, colorSlot, isSelfLag, null, IsOutOfRangeOrMissing: true));
            return;
        }

        if (closes[startIndex] is not { } startClose || closes[endIndex] is not { } endClose)
        {
            missingOut.Add(new RelativePerformanceBarItem(symbol, displayLabel, colorSlot, isSelfLag, null, IsOutOfRangeOrMissing: true));
            return;
        }

        decimal? change = SafePerformance(endClose, startClose);
        if (!change.HasValue)
        {
            missingOut.Add(new RelativePerformanceBarItem(symbol, displayLabel, colorSlot, isSelfLag, null, IsOutOfRangeOrMissing: true));
            return;
        }

        validOut.Add(new RelativePerformanceBarItem(symbol, displayLabel, colorSlot, isSelfLag, change.Value, IsOutOfRangeOrMissing: false));
    }

    private static decimal?[]? ExtractAlignedCloses(ComparisonAlignedData alignedData, string symbol, int expectedLength)
    {
        CandleData?[]? matched = null;
        if (!alignedData.Series.TryGetValue(symbol, out matched))
        {
            foreach (KeyValuePair<string, CandleData?[]> kvp in alignedData.Series)
            {
                if (SymbolHelper.IsSameSymbol(kvp.Key, symbol))
                {
                    matched = kvp.Value;
                    break;
                }
            }
        }

        if (matched == null)
        {
            return null;
        }

        var closes = new decimal?[expectedLength];
        int copyLen = Math.Min(expectedLength, matched.Length);
        for (int i = 0; i < copyLen; i++)
        {
            if (matched[i] is { } c)
            {
                closes[i] = c.Close;
            }
        }

        return closes;
    }

    private static decimal?[] MapCandlesToTimeline(IReadOnlyList<CoreCandleData> candles, DateTime[] timestamps)
    {
        var lookup = new Dictionary<DateTime, decimal>(candles.Count);
        for (int i = 0; i < candles.Count; i++)
        {
            lookup.TryAdd(candles[i].Timestamp, candles[i].Close);
        }

        var closes = new decimal?[timestamps.Length];
        for (int i = 0; i < timestamps.Length; i++)
        {
            if (lookup.TryGetValue(timestamps[i], out decimal close))
            {
                closes[i] = close;
            }
        }

        return closes;
    }

    private static int FindWindowOffsetForTimestamp(DateTime?[] plotTimestamps, DateTime targetTime)
    {
        DateTime? firstValid = null;
        DateTime? lastValid = null;
        int bestIdx = -1;
        long bestDist = long.MaxValue;

        for (int i = 0; i < plotTimestamps.Length; i++)
        {
            if (plotTimestamps[i] is not { } ts)
            {
                continue;
            }

            firstValid ??= ts;
            lastValid = ts;

            if (ts == targetTime)
            {
                return i;
            }

            long dist = Math.Abs((ts - targetTime).Ticks);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
            }
        }

        if (!firstValid.HasValue || !lastValid.HasValue || targetTime < firstValid.Value || targetTime > lastValid.Value)
        {
            return -1;
        }

        return bestIdx;
    }

    private static string FormatPercent(decimal value)
        => string.Create(DrawingValueFormat.Culture, $"{value.ToString(PercentFormat, DrawingValueFormat.Culture)}%");
}
