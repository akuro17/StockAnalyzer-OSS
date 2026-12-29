using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Core.Drawing.Values;

public enum MetricVisualGroup
{
    Performance = 0,
    Risk = 1,
    Stationarity = 2,
    RegimeTests = 3,
    Summary = 4,
    Shape = 5,
    Location = 6,
    TailRisk = 7
}

public enum MetricDisplaySeverity
{
    Neutral = 0,
    Caution = 1,
    Alert = 2
}

/// <summary>
/// Canvas placement of the metrics summary box relative to the two vertical range lines.
/// </summary>
public enum RangeStatsBoxPlacement
{
    InsideTop = 0,
    OutsideLeftTop = 1,
    OutsideLeftBottom = 2,
    OutsideRightTop = 3,
    OutsideRightBottom = 4
}

public sealed record CanvasMetricDescriptor(
    string Key,
    string CanvasLabel,
    MetricVisualGroup Group,
    bool DefaultVisible,
    bool IsExtended,
    RegimeCardSection RequiredSection = RegimeCardSection.None);

public readonly record struct CanvasMetricRow(
    string Key,
    string Label,
    string ValueText,
    MetricVisualGroup Group,
    MetricDisplaySeverity Severity);

/// <summary>
/// SSoT helpers for normalizing per-metric canvas visibility/order, evaluating CUD severity thresholds,
/// and measuring contiguous group transitions without mutating Data-tab/MCP calculated value contracts.
/// </summary>
public static class CanvasMetricLayoutHelper
{
    public const decimal SignificanceThreshold = (decimal)IndicatorDefaultConstants.TestSignificanceDefault;

    public static string GetGroupTitle(MetricVisualGroup group) => group switch
    {
        MetricVisualGroup.Performance => "Performance",
        MetricVisualGroup.Risk => "Risk & Vol",
        MetricVisualGroup.Stationarity => "Stationarity",
        MetricVisualGroup.RegimeTests => "Regime Tests",
        MetricVisualGroup.Summary => "Summary",
        MetricVisualGroup.Shape => "Dispersion & Shape",
        MetricVisualGroup.Location => "Robust Location",
        MetricVisualGroup.TailRisk => "Tail Risk",
        _ => string.Empty
    };

    public static List<MetricLayoutItemRecord> CreateDefaultLayout(IReadOnlyList<CanvasMetricDescriptor> catalog)
    {
        var list = new List<MetricLayoutItemRecord>(catalog.Count);
        for (int i = 0; i < catalog.Count; i++)
        {
            list.Add(new MetricLayoutItemRecord
            {
                Key = catalog[i].Key,
                IsVisible = catalog[i].DefaultVisible
            });
        }
        return list;
    }

    public static List<MetricLayoutItemRecord> NormalizeLayout(
        IReadOnlyList<MetricLayoutItemRecord>? saved,
        IReadOnlyList<CanvasMetricDescriptor> catalog)
    {
        if (saved is null || saved.Count == 0)
        {
            return CreateDefaultLayout(catalog);
        }

        var result = new List<MetricLayoutItemRecord>(catalog.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < saved.Count; i++)
        {
            var item = saved[i];
            if (item is null || string.IsNullOrWhiteSpace(item.Key))
            {
                continue;
            }

            if (TryFindDescriptor(catalog, item.Key, out var descriptor) && seen.Add(descriptor.Key))
            {
                result.Add(new MetricLayoutItemRecord
                {
                    Key = descriptor.Key,
                    IsVisible = item.IsVisible
                });
            }
        }

        for (int i = 0; i < catalog.Count; i++)
        {
            var descriptor = catalog[i];
            if (seen.Add(descriptor.Key))
            {
                result.Add(new MetricLayoutItemRecord
                {
                    Key = descriptor.Key,
                    IsVisible = descriptor.DefaultVisible
                });
            }
        }

        return result;
    }

    public static bool IsDefaultLayout(
        IReadOnlyList<MetricLayoutItemRecord>? layout,
        IReadOnlyList<CanvasMetricDescriptor> catalog)
    {
        if (layout is null || layout.Count == 0)
        {
            return true;
        }

        var normalized = NormalizeLayout(layout, catalog);
        if (normalized.Count != catalog.Count)
        {
            return false;
        }

        for (int i = 0; i < catalog.Count; i++)
        {
            if (!string.Equals(normalized[i].Key, catalog[i].Key, StringComparison.Ordinal)
                || normalized[i].IsVisible != catalog[i].DefaultVisible)
            {
                return false;
            }
        }

        return true;
    }

    public static int CountGroupTransitions(IReadOnlyList<CanvasMetricRow> rows)
    {
        if (rows.Count <= 1)
        {
            return 0;
        }

        int transitions = 0;
        var prev = rows[0].Group;
        for (int i = 1; i < rows.Count; i++)
        {
            var cur = rows[i].Group;
            if (cur != prev)
            {
                transitions++;
                prev = cur;
            }
        }
        return transitions;
    }

    public static MetricDisplaySeverity EvaluateSignedNegativeSeverity(decimal? value)
        => value is < 0m ? MetricDisplaySeverity.Alert : MetricDisplaySeverity.Neutral;

    public static MetricDisplaySeverity EvaluateKpssSeverity(decimal? kpss)
    {
        if (kpss is not { } v)
        {
            return MetricDisplaySeverity.Neutral;
        }

        if (v > IndicatorDefaultConstants.KpssCriticalValue1Percent)
        {
            return MetricDisplaySeverity.Alert;
        }

        if (v > IndicatorDefaultConstants.KpssCriticalValue5Percent)
        {
            return MetricDisplaySeverity.Caution;
        }

        return MetricDisplaySeverity.Neutral;
    }

    /// <summary>
    /// Evaluates CUD caution severity strictly from adjusted p-value to prevent false-positive switching
    /// across incomplete multiple-testing families (e.g., N=8 to N=7).
    /// </summary>
    public static MetricDisplaySeverity EvaluateMultipleTestingSeverity(decimal? adjustedP)
        => adjustedP is { } adjP && adjP < SignificanceThreshold
            ? MetricDisplaySeverity.Caution
            : MetricDisplaySeverity.Neutral;

    public static bool TryFindDescriptor(
        IReadOnlyList<CanvasMetricDescriptor> catalog,
        string key,
        out CanvasMetricDescriptor descriptor)
    {
        for (int i = 0; i < catalog.Count; i++)
        {
            if (string.Equals(catalog[i].Key, key, StringComparison.Ordinal))
            {
                descriptor = catalog[i];
                return true;
            }
        }

        descriptor = default!;
        return false;
    }
}
