using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Rendering;

namespace StockAnalyzer.Avalonia.Views.Chart.Renderers;

/// <summary>
/// Calculates the value range (Min/Max) for indicator panels.
/// Handles fixed ranges (if specified in settings) or auto-scaling based on data.
/// </summary>
public static class PanelValueRangeCalculator
{
    private const decimal DefaultMin = 0m;
    private const decimal DefaultMax = 100m;
    private const decimal BufferRatio = 0.05m;

    /// <summary>
    /// Calculates the min and max values for the specified indicator setting.
    /// </summary>
    /// <param name="snapshot">The current data snapshot containing indicator results.</param>
    /// <param name="setting">The indicator setting definition.</param>
    /// <returns>A tuple containing (Min, Max).</returns>
    public static (decimal Min, decimal Max) Calculate(ChartDataSnapshot snapshot, CoreIndicatorSettings setting)
    {
        if (setting.MinValue.HasValue && setting.MaxValue.HasValue)
        {
            return (setting.MinValue.Value, setting.MaxValue.Value);
        }

        if (snapshot.IndicatorResults != null &&
            snapshot.IndicatorResults.TryGetValue(setting.Id, out var result) &&
            result.IsSuccessful)
        {
            decimal minVal = decimal.MaxValue;
            decimal maxVal = decimal.MinValue;
            bool hasValue = false;
            bool includeZeroForSynthesized = false;

            if (result is IPrimitiveAwareIndicatorResult { PrimitiveDescriptors.Count: > 0 } aware)
            {
                SeriesPrimitiveValueRangeHelper.AccumulateRange(
                    result,
                    aware.PrimitiveDescriptors,
                    setting,
                    int.MaxValue,
                    snapshot.PriceScale,
                    ref minVal,
                    ref maxVal,
                    ref hasValue);
            }
            else
            {
                foreach (var seriesName in result.SeriesNames)
                {
                    // Series that are computed and served (screener / export) but intentionally not
                    // charted, hidden by user visibility toggle, or rendered as ColorStrip
                    // must not pollute the charted series' auto-range.
                    if (SeriesRenderStyleCatalog.ShouldExcludeFromYRange(setting, seriesName)) continue;

                    if (SeriesRenderStyleCatalog.RequiresZeroBaselineInYRange(setting, seriesName, snapshot.PriceScale))
                    {
                        includeZeroForSynthesized = true;
                    }

                    var seriesValues = result.GetSeries(seriesName);
                    if (seriesValues == null) continue;

                    foreach (var v in seriesValues)
                    {
                        if (v.HasValue)
                        {
                            if (v.Value < minVal) minVal = v.Value;
                            if (v.Value > maxVal) maxVal = v.Value;
                            hasValue = true;
                        }
                    }
                }
            }

            if (!hasValue)
            {
                return (0m, 1m);
            }

            // Zero-baseline oscillator handling: include 0 in the scale if configured or required by synthesized anchor
            if (setting.IncludeZeroBaseline)
            {
                if (minVal > 0m) minVal = 0m;
                if (maxVal < 0m) maxVal = 0m;
            }
            else if (includeZeroForSynthesized && minVal <= 0m && maxVal < 0m)
            {
                maxVal = 0m;
            }

            decimal buffer = (maxVal - minVal) * BufferRatio;
            if (buffer == 0m)
            {
                // If all points are identical (flat), use proportional or sensible fallback
                buffer = Math.Abs(minVal) > 0m ? Math.Abs(minVal) * 0.1m : 0.05m;
                if (buffer == 0m) buffer = 0.05m;
            }

            return (minVal - buffer, maxVal + buffer);
        }

        return (DefaultMin, DefaultMax);
    }

    /// <summary>
    /// Checks whether the given series represents discrete trading signals rather than continuous indicator lines.
    /// Signal series are excluded from panel value range calculations to prevent price coordinates from polluting oscillator scales.
    /// </summary>
    public static bool IsSignalSeries(string seriesName)
    {
        return IndicatorSeriesNames.IsSignalSeries(seriesName);
    }

    /// <summary>
    /// Calculates the merged value range for a group of indicators sharing the same panel.
    /// The returned range covers all series from all indicators in the group.
    /// </summary>
    public static (decimal Min, decimal Max) CalculateGroup(
        ChartDataSnapshot snapshot, IEnumerable<CoreIndicatorSettings> settings)
    {
        decimal groupMin = decimal.MaxValue;
        decimal groupMax = decimal.MinValue;
        bool hasValue = false;

        foreach (var setting in settings)
        {
            var (sMin, sMax) = Calculate(snapshot, setting);
            if (sMin < groupMin) groupMin = sMin;
            if (sMax > groupMax) groupMax = sMax;
            hasValue = true;
        }

        return hasValue ? (groupMin, groupMax) : (DefaultMin, DefaultMax);
    }

    /// <summary>
    /// Single Source of Truth (SSoT) resolving the effective (Min, Max) Y-range for a sub-window panel:
    /// returns the manual range snapshot if valid and present for <paramref name="panelKey"/>,
    /// otherwise falls back to automatic group or single-indicator range calculation.
    /// </summary>
    public static (decimal Min, decimal Max) ResolveEffectiveRange(
        ChartDataSnapshot snapshot,
        PanelKey panelKey,
        CoreIndicatorSettings primarySetting,
        IReadOnlyList<CoreIndicatorSettings>? panelGroup,
        out bool isManual)
    {
        if (panelKey.Kind != PanelKind.Main
            && snapshot.ManualPanelRanges != null
            && snapshot.ManualPanelRanges.TryGetValue(panelKey, out var manualRange)
            && manualRange.Max > manualRange.Min)
        {
            isManual = true;
            return manualRange;
        }

        isManual = false;
        return panelGroup != null
            ? CalculateGroup(snapshot, panelGroup)
            : Calculate(snapshot, primarySetting);
    }

    /// <summary>
    /// Resolves the current effective (Min, Max) range for <paramref name="panelKey"/> from
    /// <paramref name="snapshot"/>, returning <c>false</c> if the panel is not currently allocated.
    /// </summary>
    public static bool TryResolveCurrentPanelRange(
        ChartDataSnapshot snapshot,
        PanelKey panelKey,
        bool isSubWindowVisible,
        out decimal min,
        out decimal max)
    {
        min = 0m;
        max = 0m;

        if (panelKey.Kind == PanelKind.Main)
        {
            min = snapshot.MinPrice;
            max = snapshot.MaxPrice;
            return max > min;
        }

        if (snapshot.IndicatorSettings == null || !isSubWindowVisible)
        {
            return false;
        }

        var state = new PanelRangeLookupState { Snapshot = snapshot, TargetKey = panelKey };
        var seenGroups = new HashSet<string>();
        var groupScratch = new List<CoreIndicatorSettings>();

        PanelLayoutEnumerator.ForEachPanel(
            snapshot.IndicatorSettings,
            isSubWindowVisible,
            seenGroups,
            groupScratch,
            state,
            static (int panelIndex, CoreIndicatorSettings primary, IReadOnlyList<CoreIndicatorSettings>? group, PanelRangeLookupState st) =>
            {
                if (st.Found) return;
                var currentKey = DrawingPanelResolver.CreateKeyFromSetting(primary);
                if (!currentKey.Equals(st.TargetKey)) return;

                var (rMin, rMax) = ResolveEffectiveRange(
                    st.Snapshot!,
                    currentKey,
                    primary,
                    group,
                    out _);
                st.Min = rMin;
                st.Max = rMax;
                st.Found = rMax > rMin;
            });

        min = state.Min;
        max = state.Max;
        return state.Found;
    }

    private sealed class PanelRangeLookupState
    {
        public ChartDataSnapshot? Snapshot;
        public PanelKey TargetKey;
        public decimal Min;
        public decimal Max;
        public bool Found;
    }
}
