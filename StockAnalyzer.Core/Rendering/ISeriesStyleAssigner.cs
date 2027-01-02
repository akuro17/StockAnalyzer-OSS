using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Core.Rendering;

/// <summary>Strategy for assigning colors, line styles, and stroke widths to overlay and oscillator series.</summary>
public interface ISeriesStyleAssigner
{
    /// <summary>Assigns styles to all overlay series drawn on the price panel.</summary>
    IReadOnlyList<AiChartStyledLine> AssignOverlays(IReadOnlyList<AiChartOverlay> overlays);

    /// <summary>Assigns styles to all series drawn inside one oscillator panel.</summary>
    IReadOnlyList<AiChartStyledLine> AssignOscillator(AiChartOscillator oscillator);
}

/// <summary>Fixed "AiRecognitionV1" assigner delegating verbatim to <see cref="AiChartLineAssigner"/>.</summary>
public sealed class AiRecognitionSeriesStyleAssigner : ISeriesStyleAssigner
{
    public static readonly AiRecognitionSeriesStyleAssigner Instance = new();

    private AiRecognitionSeriesStyleAssigner()
    {
    }

    public IReadOnlyList<AiChartStyledLine> AssignOverlays(IReadOnlyList<AiChartOverlay> overlays)
        => AiChartLineAssigner.AssignOverlays(overlays);

    public IReadOnlyList<AiChartStyledLine> AssignOscillator(AiChartOscillator oscillator)
        => AiChartLineAssigner.AssignOscillator(oscillator);

    public IReadOnlyList<AiChartStyledLine> AssignVolumeLines(IReadOnlyList<AiChartOscillator> volumeLines)
        => AiChartLineAssigner.AssignVolumeLines(volumeLines);
}

/// <summary>
/// User-appearance series style assigner with 3-tier color resolution:
/// (1) explicit request override (<see cref="AiChartOverlay.SeriesColorHexOverrides"/> / <see cref="AiChartOverlay.ColorHexOverride"/>),
/// (2) user indicator defaults (<c>user_indicator_defaults.json</c>) for the first instance of an <see cref="IndicatorType"/> in a panel,
/// (3) <see cref="ChartColorPalette"/> when the panel has 2 or more series (ensuring distinct colors across repeated indicators and multi-series overlays),
///     or <see cref="DefaultCoreIndicatorSettings"/> when the panel has a single series.
/// </summary>
public sealed class UserSettingsSeriesStyleAssigner : ISeriesStyleAssigner
{
    private const float MinStrokeWidthPx = 1.0f;
    private const float MaxStrokeWidthPx = 4.0f;

    private static readonly Lazy<IReadOnlyDictionary<IndicatorType, CoreIndicatorSettings>> BuiltInDefaults =
        new(BuildBuiltInDefaultsMap);

    private static readonly IReadOnlyDictionary<IndicatorType, CoreIndicatorSettings> EmptyDefaults =
        new Dictionary<IndicatorType, CoreIndicatorSettings>();

    private readonly IReadOnlyDictionary<IndicatorType, CoreIndicatorSettings> _userDefaults;
    private readonly bool _isDark;

    public UserSettingsSeriesStyleAssigner(
        IReadOnlyDictionary<IndicatorType, CoreIndicatorSettings>? userDefaults,
        bool isDark)
    {
        _userDefaults = userDefaults ?? EmptyDefaults;
        _isDark = isDark;
    }

    public IReadOnlyList<AiChartStyledLine> AssignOverlays(IReadOnlyList<AiChartOverlay> overlays)
    {
        ArgumentNullException.ThrowIfNull(overlays);
        if (overlays.Count == 0)
        {
            return Array.Empty<AiChartStyledLine>();
        }

        int panelSeriesCount = 0;
        for (int i = 0; i < overlays.Count; i++)
        {
            panelSeriesCount += overlays[i].Series.Count;
        }

        if (panelSeriesCount == 0)
        {
            return Array.Empty<AiChartStyledLine>();
        }

        var lines = new List<AiChartStyledLine>(panelSeriesCount);
        var seenTypes = new HashSet<IndicatorType>();
        int slotIndex = 0;

        for (int i = 0; i < overlays.Count; i++)
        {
            AiChartOverlay overlay = overlays[i];
            bool isFirstOfTypeInPanel = seenTypes.Add(overlay.Type);
            AppendSeries(
                lines,
                overlay.Id,
                overlay.Type,
                overlay.Series,
                overlay.Shape,
                overlay.ColorHexOverride,
                overlay.SeriesColorHexOverrides,
                isFirstOfTypeInPanel,
                panelSeriesCount,
                ref slotIndex);
        }

        return lines;
    }

    public IReadOnlyList<AiChartStyledLine> AssignOscillator(AiChartOscillator oscillator)
    {
        ArgumentNullException.ThrowIfNull(oscillator);

        int panelSeriesCount = oscillator.Series.Count;
        if (panelSeriesCount == 0)
        {
            return Array.Empty<AiChartStyledLine>();
        }

        var lines = new List<AiChartStyledLine>(panelSeriesCount);
        int slotIndex = 0;

        AppendSeries(
            lines,
            oscillator.Id,
            oscillator.Type,
            oscillator.Series,
            AiChartLineShape.Line,
            oscillator.ColorHexOverride,
            oscillator.SeriesColorHexOverrides,
            isFirstOfTypeInPanel: true,
            panelSeriesCount,
            ref slotIndex);

        return lines;
    }

    /// <summary>
    /// Assigns styles for volume-panel indicator lines as a single ordered group, resolving color and width
    /// from the 3-tier oscillator rules while applying the group dash pattern by zero-based index.
    /// </summary>
    public IReadOnlyList<AiChartStyledLine> AssignVolumeLines(IReadOnlyList<AiChartOscillator> volumeLines)
    {
        ArgumentNullException.ThrowIfNull(volumeLines);
        if (volumeLines.Count == 0)
        {
            return Array.Empty<AiChartStyledLine>();
        }

        int panelSeriesCount = 0;
        for (int i = 0; i < volumeLines.Count; i++)
        {
            panelSeriesCount += volumeLines[i].Series.Count;
        }

        if (panelSeriesCount == 0)
        {
            return Array.Empty<AiChartStyledLine>();
        }

        var lines = new List<AiChartStyledLine>(panelSeriesCount);
        var seenTypes = new HashSet<IndicatorType>();
        int slotIndex = 0;
        for (int i = 0; i < volumeLines.Count; i++)
        {
            AiChartOscillator line = volumeLines[i];
            bool isFirstOfTypeInPanel = line.Type.HasValue && seenTypes.Add(line.Type.Value);
            AppendSeries(
                lines,
                line.Id,
                line.Type,
                line.Series,
                AiChartLineShape.Line,
                line.ColorHexOverride,
                line.SeriesColorHexOverrides,
                isFirstOfTypeInPanel,
                panelSeriesCount,
                ref slotIndex);
        }

        for (int j = 0; j < lines.Count; j++)
        {
            AiChartLineStyle pattern = AiChartImageStyle.LinePatterns[j % AiChartImageStyle.LinePatterns.Count];
            if (lines[j].LineStyle != pattern)
            {
                lines[j] = lines[j] with { LineStyle = pattern };
            }
        }

        return lines;
    }

    private void AppendSeries(
        List<AiChartStyledLine> lines,
        string indicatorId,
        IndicatorType? indicatorType,
        IReadOnlyList<AiChartLineSeries> seriesList,
        AiChartLineShape shape,
        string? colorHexOverride,
        IReadOnlyDictionary<string, string>? seriesColorHexOverrides,
        bool isFirstOfTypeInPanel,
        int panelSeriesCount,
        ref int slotIndex)
    {
        CoreIndicatorSettings? userSetting = null;
        if (indicatorType.HasValue && isFirstOfTypeInPanel)
        {
            _userDefaults.TryGetValue(indicatorType.Value, out userSetting);
        }

        CoreIndicatorSettings? builtInSetting = null;
        if (indicatorType.HasValue)
        {
            BuiltInDefaults.Value.TryGetValue(indicatorType.Value, out builtInSetting);
        }

        CoreIndicatorSettings? styleSource = userSetting ?? builtInSetting;
        float widthPx = styleSource is not null && styleSource.Thickness > 0
            ? (float)Math.Clamp(styleSource.Thickness, MinStrokeWidthPx, MaxStrokeWidthPx)
            : AiChartImageStyle.AuxiliaryWidthPx;
        AiChartLineStyle lineStyle = MapLineStyle(styleSource?.Style ?? CoreLineStyle.Solid);

        for (int i = 0; i < seriesList.Count; i++)
        {
            AiChartLineSeries series = seriesList[i];
            IndicatorColor resolvedColor = ResolveColor(
                series.Name,
                i,
                seriesList.Count,
                colorHexOverride,
                seriesColorHexOverrides,
                userSetting,
                builtInSetting,
                panelSeriesCount,
                slotIndex);

            slotIndex++;

            string label = seriesList.Count == 1 || series.Name == IndicatorResult.MainSeriesName
                ? indicatorId
                : $"{indicatorId}.{series.Name}";

            lines.Add(new AiChartStyledLine(
                indicatorId,
                series.Name,
                label,
                series.Values,
                resolvedColor.ToHexString(),
                lineStyle,
                widthPx,
                shape));
        }
    }

    private IndicatorColor ResolveColor(
        string seriesName,
        int seriesIndex,
        int indicatorSeriesCount,
        string? colorHexOverride,
        IReadOnlyDictionary<string, string>? seriesColorHexOverrides,
        CoreIndicatorSettings? userSetting,
        CoreIndicatorSettings? builtInSetting,
        int panelSeriesCount,
        int slotIndex)
    {
        // Priority 1: Explicit per-series or per-indicator override from caller arguments.
        if (TryResolveOverride(seriesName, colorHexOverride, seriesColorHexOverrides, out IndicatorColor overrideColor))
        {
            return overrideColor;
        }

        // Priority 2: User indicator default (only for the first instance of this IndicatorType in the panel).
        if (userSetting is not null && TryExtractSettingColor(userSetting, seriesName, seriesIndex, indicatorSeriesCount, out IndicatorColor userColor))
        {
            return userColor;
        }

        // Priority 3: Multi-series panel -> distinct palette slot; single-series panel -> built-in default (or palette fallback).
        if (panelSeriesCount >= 2)
        {
            return ChartColorPalette.Get(slotIndex, _isDark);
        }

        if (builtInSetting is not null && TryExtractSettingColor(builtInSetting, seriesName, seriesIndex, indicatorSeriesCount, out IndicatorColor defaultColor))
        {
            return defaultColor;
        }

        return ChartColorPalette.Get(slotIndex, _isDark);
    }

    private static bool TryResolveOverride(
        string seriesName,
        string? colorHexOverride,
        IReadOnlyDictionary<string, string>? seriesColorHexOverrides,
        out IndicatorColor color)
    {
        if (seriesColorHexOverrides is not null && seriesColorHexOverrides.Count > 0)
        {
            if (seriesColorHexOverrides.TryGetValue(seriesName, out string? exactRaw)
                && ChartColorParser.TryParse(exactRaw, out color, out _))
            {
                return true;
            }

            foreach (KeyValuePair<string, string> pair in seriesColorHexOverrides)
            {
                if (string.Equals(pair.Key, seriesName, StringComparison.OrdinalIgnoreCase)
                    && ChartColorParser.TryParse(pair.Value, out color, out _))
                {
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(colorHexOverride)
            && ChartColorParser.TryParse(colorHexOverride, out color, out _))
        {
            return true;
        }

        color = default;
        return false;
    }

    private static bool TryExtractSettingColor(
        CoreIndicatorSettings setting,
        string seriesName,
        int seriesIndex,
        int indicatorSeriesCount,
        out IndicatorColor color)
    {
        if (setting.SeriesColors is not null && setting.SeriesColors.Count > 0)
        {
            for (int i = 0; i < setting.SeriesColors.Count; i++)
            {
                SeriesColorConfig entry = setting.SeriesColors[i];
                if (MatchesSeries(entry, seriesName) && entry.Color.A > 0)
                {
                    color = entry.Color;
                    return true;
                }
            }
        }

        if ((indicatorSeriesCount == 1 || seriesIndex == 0) && setting.Color.A > 0)
        {
            color = setting.Color;
            return true;
        }

        color = default;
        return false;
    }

    private static bool MatchesSeries(SeriesColorConfig entry, string seriesName)
    {
        if (entry.TargetSeries is not null)
        {
            for (int i = 0; i < entry.TargetSeries.Count; i++)
            {
                if (string.Equals(entry.TargetSeries[i], seriesName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return string.Equals(entry.Name, seriesName, StringComparison.OrdinalIgnoreCase);
    }

    private static AiChartLineStyle MapLineStyle(CoreLineStyle style) => style switch
    {
        CoreLineStyle.Dash => AiChartLineStyle.Dash,
        CoreLineStyle.Dot => AiChartLineStyle.Dot,
        CoreLineStyle.DashDot => AiChartLineStyle.Dash,
        _ => AiChartLineStyle.Solid,
    };

    private static IReadOnlyDictionary<IndicatorType, CoreIndicatorSettings> BuildBuiltInDefaultsMap()
    {
        var map = new Dictionary<IndicatorType, CoreIndicatorSettings>();
        List<CoreIndicatorSettings> defaults = DefaultCoreIndicatorSettings.GetDefault();
        for (int i = 0; i < defaults.Count; i++)
        {
            CoreIndicatorSettings item = defaults[i];
            if (item.TypeEnum.HasValue && !map.ContainsKey(item.TypeEnum.Value))
            {
                map[item.TypeEnum.Value] = item;
            }
        }

        return map;
    }
}
