using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Logical indicator entry included in an OS-independent chart style hash calculation.
/// </summary>
public sealed record ChartStyleHashIndicatorEntry(
    string Id,
    string Type,
    string Panel,
    IReadOnlyList<KeyValuePair<string, string>> Parameters,
    IReadOnlyList<IndicatorColor> ResolvedColors);

/// <summary>
/// Resolved logical chart rendering settings used to compute an OS-independent <c>styleHash</c>.
/// Physical OS font family names are intentionally excluded so the digest is stable across platforms.
/// </summary>
public sealed record ChartStyleHashSnapshot(
    string StyleName,
    string ThemeMode,
    bool IncludeHeader,
    bool IncludeVolume,
    bool IncludeHistogram,
    bool IncludeSavedDrawings,
    int Width,
    int Height,
    int BarCount,
    IndicatorColor Background,
    IndicatorColor Grid,
    IndicatorColor AxisText,
    IndicatorColor Bullish,
    IndicatorColor Bearish,
    IndicatorColor Doji,
    IndicatorColor VolumeUp,
    IndicatorColor VolumeDown,
    IReadOnlyList<ChartStyleHashIndicatorEntry> Indicators,
    string? StartDate = null,
    string? EndDate = null,
    bool CompleteBarsOnly = false,
    string? Preset = null,
    string? SeriesType = null,
    string? Normalize = null,
    int? MinBarsToRender = null,
    string? Baseline = null,
    string? Minimal = null,
    string? BackgroundMode = null,
    string? YAxisScaleMode = null,
    decimal? CompactVerticalPaddingPercent = null,
    string? IndicatorId = null,
    int? LookbackBars = null,
    string? TypedChartKey = null,
    string? ComparisonSeriesKey = null,
    string? HorizontalLinesKey = null)
{
    public bool OverlayVolumeMA { get; init; }
}

/// <summary>
/// Builds canonical <c>key=value\n</c> text from resolved logical chart settings and hashes it with <see cref="ContentHash.OfText"/>.
/// </summary>
public static class ChartStyleHashBuilder
{
    /// <summary>
    /// Normalizes a finite floating-point parameter value to an invariant-culture canonical string, mapping <c>-0.0</c> to <c>"0"</c>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="value"/> is NaN or Infinity.</exception>
    public static string FormatDouble(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException("Floating-point style parameter must be finite.", nameof(value));
        }

        return value == 0d ? "0" : value.ToString("G17", CultureInfo.InvariantCulture);
    }

    /// <summary>Computes the 64-character lower-case hexadecimal SHA-256 style hash.</summary>
    public static string ComputeHash(ChartStyleHashSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return ContentHash.OfText(BuildCanonicalText(snapshot));
    }

    /// <summary>Single canonical key formatter for same-axis normalized comparison style hashes.</summary>
    public static string BuildComparisonSeriesStyleKey(
        IReadOnlyList<(string CanonicalSymbol, ChartType ChartType)> items,
        ChartNormalizationMode normalization)
    {
        ArgumentNullException.ThrowIfNull(items);
        var sb = new StringBuilder(128);
        sb.Append(normalization);
        for (int i = 0; i < items.Count; i++)
        {
            sb.Append(i == 0 ? '|' : ',');
            sb.Append(items[i].CanonicalSymbol).Append(':').Append(items[i].ChartType);
        }

        return sb.ToString();
    }

    /// <summary>Formats horizontal baseline options for style hashing.</summary>
    public static string? FormatBaselineForHash(AiChartBaselineOptions? baseline)
    {
        if (baseline is null || baseline.Mode == AiChartBaselineMode.Off)
        {
            return null;
        }

        var sb = new StringBuilder(96);
        sb.Append(baseline.Mode);
        if (baseline.Value.HasValue)
        {
            sb.Append('|').Append(baseline.Value.Value.ToString("G29", CultureInfo.InvariantCulture));
        }

        sb.Append('|').Append(baseline.AboveColorHex ?? AiChartBaselineOptions.DefaultAboveColorHex);
        sb.Append('|').Append(baseline.BelowColorHex ?? AiChartBaselineOptions.DefaultBelowColorHex);
        sb.Append('|').Append(baseline.LineColorHex ?? AiChartBaselineOptions.DefaultLineColorHex);
        sb.Append('|').Append(baseline.LineStyle);
        sb.Append('|').Append(baseline.FillAlpha);
        sb.Append('|').Append(baseline.ShowLine ? '1' : '0');
        return sb.ToString();
    }

    /// <summary>Formats minimal chrome/padding options for style hashing.</summary>
    public static string? FormatMinimalForHash(AiChartMinimalOptions? minimal)
    {
        if (minimal is null)
        {
            return null;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"p={(minimal.IncludePriceAxis ? 1 : 0)},t={(minimal.IncludeTimeAxis ? 1 : 0)},l={(minimal.IncludeLegend ? 1 : 0)},g={(minimal.IncludeGrid ? 1 : 0)},pad={minimal.PaddingPx}");
    }

    /// <summary>Shared builder computing the canonical style hash from resolved Core rendering state.</summary>
    public static string ComputeFromResolved(
        ChartAppearanceSnapshot? snapshot,
        ChartRenderPalette palette,
        bool includeHeader,
        bool includeVolume,
        bool includeHistogram,
        bool includeSavedDrawings,
        int width,
        int height,
        int barCount,
        IReadOnlyList<(string Id, string Type, string Panel, IReadOnlyList<KeyValuePair<string, string>> Parameters, IReadOnlyList<string> SeriesNames)> drawnIndicators,
        IReadOnlyList<AiChartLegendEntry> legend,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        bool completeBarsOnly = false,
        AiChartLayoutOptions? layoutOptions = null,
        AiChartBackground? effectiveBackground = null,
        string? standaloneIndicatorId = null,
        string styleName = ChartRenderProfile.UserSettingsStyleName,
        string? themeModeOverride = null,
        int? lookbackBars = null,
        int defaultLookbackBars = 2000,
        ChartBackgroundSpec? effectiveBackgroundSpec = null,
        ChartImageSeriesMetadata? typedSeries = null,
        string? comparisonSeriesKey = null,
        string? horizontalLinesKey = null,
        bool overlayVolumeMA = false)
    {
        bool isAiRecognitionV1 = string.Equals(styleName, AiChartImageStyle.Name, StringComparison.Ordinal);
        if (snapshot is null && !isAiRecognitionV1)
        {
            throw new ArgumentNullException(nameof(snapshot), $"Appearance snapshot is required when styleName is '{styleName}'.");
        }

        string resolvedThemeMode = isAiRecognitionV1
            ? (themeModeOverride ?? "Fixed")
            : (themeModeOverride ?? snapshot!.EffectiveThemeMode.ToString());

        var entries = new List<ChartStyleHashIndicatorEntry>(drawnIndicators.Count);
        for (int i = 0; i < drawnIndicators.Count; i++)
        {
            (string id, string type, string panel, IReadOnlyList<KeyValuePair<string, string>> parameters, IReadOnlyList<string> seriesNames) = drawnIndicators[i];
            var expectedLabels = new HashSet<string>(StringComparer.Ordinal);
            for (int s = 0; s < seriesNames.Count; s++)
            {
                string seriesName = seriesNames[s];
                string expectedLabel = seriesNames.Count == 1 || seriesName == IndicatorResult.MainSeriesName
                    ? id
                    : $"{id}.{seriesName}";
                expectedLabels.Add(expectedLabel);
            }

            var resolvedColors = new List<IndicatorColor>();
            for (int l = 0; l < legend.Count; l++)
            {
                if (expectedLabels.Contains(legend[l].Label)
                    && ChartColorParser.TryParse(legend[l].ColorHex, out IndicatorColor parsed, out _))
                {
                    resolvedColors.Add(parsed);
                }
            }

            entries.Add(new ChartStyleHashIndicatorEntry(id, type, panel, parameters, resolvedColors));
        }

        const string dateFmt = "yyyy-MM-dd";
        string? startDateStr = startDate?.ToString(dateFmt, CultureInfo.InvariantCulture);
        string? endDateStr = endDate?.ToString(dateFmt, CultureInfo.InvariantCulture);
        string? presetStr = layoutOptions?.Preset?.ToString();
        string? seriesTypeStr = layoutOptions is not null && layoutOptions.SeriesType != AiChartPrimarySeriesType.Candlestick
            ? layoutOptions.SeriesType.ToString()
            : null;
        string? normalizeStr = layoutOptions is not null && layoutOptions.Normalization != ChartNormalizationMode.None
            ? layoutOptions.Normalization.ToString()
            : null;
        int? minBars = layoutOptions is not null && layoutOptions.MinBarsToRender != AiChartLayoutOptions.DefaultMinBarsToRender
            ? layoutOptions.MinBarsToRender
            : null;
        string? baselineStr = FormatBaselineForHash(layoutOptions?.Baseline);
        string? minimalStr = FormatMinimalForHash(layoutOptions?.Minimal);
        string? backgroundModeStr = effectiveBackgroundSpec is { } bgSpec
            ? bgSpec.StyleHashBackgroundMode
            : (effectiveBackground == AiChartBackground.Transparent ? "Transparent" : null);
        string? yAxisStr = layoutOptions?.YAxisScaleMode is { } ym && ym != AiChartYAxisScaleMode.IndicatorAuto
            ? ym.ToString()
            : null;
        decimal? compactPad = layoutOptions is not null
            && layoutOptions.CompactVerticalPaddingPercent != AiChartLayoutOptions.DefaultCompactVerticalPaddingPercent
            ? layoutOptions.CompactVerticalPaddingPercent
            : null;
        int? sparseLookbackBars = (drawnIndicators.Count > 0 || includeSavedDrawings)
            && lookbackBars is { } lb
            && lb != defaultLookbackBars
            ? lb
            : null;

        return ComputeHash(new ChartStyleHashSnapshot(
            StyleName: styleName,
            ThemeMode: resolvedThemeMode,
            IncludeHeader: includeHeader,
            IncludeVolume: includeVolume,
            IncludeHistogram: includeHistogram,
            IncludeSavedDrawings: includeSavedDrawings,
            Width: width,
            Height: height,
            BarCount: barCount,
            Background: palette.Background,
            Grid: palette.Grid,
            AxisText: palette.Text,
            Bullish: palette.Up,
            Bearish: palette.Down,
            Doji: palette.Doji,
            VolumeUp: palette.VolumeUp,
            VolumeDown: palette.VolumeDown,
            Indicators: entries,
            StartDate: startDateStr,
            EndDate: endDateStr,
            CompleteBarsOnly: completeBarsOnly,
            Preset: presetStr,
            SeriesType: seriesTypeStr,
            Normalize: normalizeStr,
            MinBarsToRender: minBars,
            Baseline: baselineStr,
            Minimal: minimalStr,
            BackgroundMode: backgroundModeStr,
            YAxisScaleMode: yAxisStr,
            CompactVerticalPaddingPercent: compactPad,
            IndicatorId: standaloneIndicatorId,
            LookbackBars: sparseLookbackBars,
            TypedChartKey: typedSeries?.EffectiveParameters.StyleKey,
            ComparisonSeriesKey: comparisonSeriesKey,
            HorizontalLinesKey: horizontalLinesKey)
        {
            OverlayVolumeMA = overlayVolumeMA,
        });
    }

    /// <summary>Builds the canonical LF-delimited, invariant-culture key-value text (excluding physical font family).</summary>
    public static string BuildCanonicalText(ChartStyleHashSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var sb = new StringBuilder(512);
        AppendLine(sb, "style", snapshot.StyleName);
        AppendLine(sb, "themeMode", snapshot.ThemeMode);
        AppendBoolLine(sb, "includeHeader", snapshot.IncludeHeader);
        AppendBoolLine(sb, "includeVolume", snapshot.IncludeVolume);
        AppendBoolLine(sb, "includeHistogram", snapshot.IncludeHistogram);
        AppendBoolLine(sb, "includeSavedDrawings", snapshot.IncludeSavedDrawings);
        AppendIntLine(sb, "width", snapshot.Width);
        AppendIntLine(sb, "height", snapshot.Height);
        AppendIntLine(sb, "barCount", snapshot.BarCount);
        AppendColorLine(sb, "color.background", snapshot.Background);
        AppendColorLine(sb, "color.grid", snapshot.Grid);
        AppendColorLine(sb, "color.axisText", snapshot.AxisText);
        AppendColorLine(sb, "color.bullish", snapshot.Bullish);
        AppendColorLine(sb, "color.bearish", snapshot.Bearish);
        AppendColorLine(sb, "color.doji", snapshot.Doji);
        AppendColorLine(sb, "color.volumeUp", snapshot.VolumeUp);
        AppendColorLine(sb, "color.volumeDown", snapshot.VolumeDown);

        IReadOnlyList<ChartStyleHashIndicatorEntry> indicators = snapshot.Indicators ?? Array.Empty<ChartStyleHashIndicatorEntry>();
        AppendIntLine(sb, "indicatorCount", indicators.Count);

        for (int i = 0; i < indicators.Count; i++)
        {
            ChartStyleHashIndicatorEntry? ind = indicators[i];
            if (ind is null)
            {
                throw new ArgumentException($"Indicator entry at index {i} must not be null.", nameof(snapshot));
            }

            AppendIndicatorField(sb, i, ".id=", ind.Id);
            AppendIndicatorField(sb, i, ".type=", ind.Type);
            AppendIndicatorField(sb, i, ".panel=", ind.Panel);

            if (ind.Parameters is { Count: > 0 })
            {
                if (ind.Parameters.Count == 1)
                {
                    KeyValuePair<string, string> single = ind.Parameters[0];
                    AppendIndicatorParam(sb, i, single.Key, single.Value);
                }
                else
                {
                    var sortedParams = new List<KeyValuePair<string, string>>(ind.Parameters);
                    sortedParams.Sort(static (a, b) =>
                    {
                        int keyCmp = string.CompareOrdinal(a.Key, b.Key);
                        return keyCmp != 0 ? keyCmp : string.CompareOrdinal(a.Value, b.Value);
                    });

                    for (int p = 0; p < sortedParams.Count; p++)
                    {
                        AppendIndicatorParam(sb, i, sortedParams[p].Key, sortedParams[p].Value);
                    }
                }
            }

            if (ind.ResolvedColors is { Count: > 0 })
            {
                sb.Append(CultureInfo.InvariantCulture, $"indicator[{i}].colors=");
                for (int c = 0; c < ind.ResolvedColors.Count; c++)
                {
                    if (c > 0)
                    {
                        sb.Append(',');
                    }

                    AppendColor(sb, ind.ResolvedColors[c]);
                }

                sb.Append('\n');
            }
        }

        if (snapshot.TypedChartKey is { } typedChartKey)
            AppendLine(sb, "typedChart", typedChartKey);

        // Sparse extension keys: omitted when default/null so legacy styleHash remains bit-for-bit identical.
        if (!string.IsNullOrEmpty(snapshot.StartDate))
        {
            AppendLine(sb, "startDate", snapshot.StartDate);
        }

        if (!string.IsNullOrEmpty(snapshot.EndDate))
        {
            AppendLine(sb, "endDate", snapshot.EndDate);
        }

        if (snapshot.CompleteBarsOnly)
        {
            AppendBoolLine(sb, "completeBarsOnly", true);
        }

        if (!string.IsNullOrEmpty(snapshot.Preset))
        {
            AppendLine(sb, "preset", snapshot.Preset);
        }

        if (!string.IsNullOrEmpty(snapshot.SeriesType)
            && !string.Equals(snapshot.SeriesType, "Candlestick", StringComparison.Ordinal))
        {
            AppendLine(sb, "seriesType", snapshot.SeriesType);
        }

        if (!string.IsNullOrEmpty(snapshot.Normalize)
            && !string.Equals(snapshot.Normalize, "None", StringComparison.Ordinal))
        {
            AppendLine(sb, "normalize", snapshot.Normalize);
        }

        if (snapshot.MinBarsToRender is { } minBars && minBars != 2)
        {
            AppendIntLine(sb, "minBarsToRender", minBars);
        }

        if (!string.IsNullOrEmpty(snapshot.Baseline)
            && !string.Equals(snapshot.Baseline, "Off", StringComparison.Ordinal))
        {
            AppendLine(sb, "baseline", snapshot.Baseline);
        }

        if (!string.IsNullOrEmpty(snapshot.Minimal))
        {
            AppendLine(sb, "minimal", snapshot.Minimal);
        }

        if (!string.IsNullOrEmpty(snapshot.BackgroundMode))
        {
            AppendLine(sb, "background", snapshot.BackgroundMode);
        }

        if (!string.IsNullOrEmpty(snapshot.YAxisScaleMode)
            && !string.Equals(snapshot.YAxisScaleMode, "IndicatorAuto", StringComparison.Ordinal))
        {
            AppendLine(sb, "yAxisScaleMode", snapshot.YAxisScaleMode);
        }

        if (snapshot.CompactVerticalPaddingPercent is { } compactPad
            && compactPad != AiChartLayoutOptions.DefaultCompactVerticalPaddingPercent)
        {
            AppendLine(sb, "compactVerticalPaddingPercent", FormatNormalizedDecimal(compactPad));
        }

        if (!string.IsNullOrEmpty(snapshot.IndicatorId))
        {
            AppendLine(sb, "indicatorId", snapshot.IndicatorId);
        }

        if (snapshot.LookbackBars is { } lookbackBars)
        {
            AppendIntLine(sb, "lookbackBars", lookbackBars);
        }

        if (!string.IsNullOrEmpty(snapshot.ComparisonSeriesKey))
        {
            AppendLine(sb, "comparisonSeries", snapshot.ComparisonSeriesKey);
        }

        if (!string.IsNullOrEmpty(snapshot.HorizontalLinesKey))
        {
            AppendLine(sb, "horizontalLines", snapshot.HorizontalLinesKey);
        }

        if (snapshot.OverlayVolumeMA)
        {
            AppendBoolLine(sb, "overlayVolumeMA", true);
        }

        return sb.ToString();
    }

    private static string FormatNormalizedDecimal(decimal value)
    {
        if (value == 0m)
        {
            return "0";
        }

        string text = value.ToString("G29", CultureInfo.InvariantCulture);
        if (text.Contains('.', StringComparison.Ordinal)
            && !text.Contains('E', StringComparison.Ordinal)
            && !text.Contains('e', StringComparison.Ordinal))
        {
            text = text.TrimEnd('0').TrimEnd('.');
        }

        return text;
    }

    /// <summary>Formats horizontal lines deterministically for style hashing; returns null when empty.</summary>
    public static string? FormatHorizontalLinesForHash(IReadOnlyList<AiChartHorizontalLine>? lines)
    {
        if (lines is null || lines.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(';');
            }

            AiChartHorizontalLine line = lines[i];
            sb.Append(FormatNormalizedDecimal(line.Price));
            sb.Append(',');
            sb.Append((int)line.LineStyle);
            sb.Append(',');
            sb.Append((int)line.OutOfRange);
            sb.Append(',');
            if (line.ColorHex is not null && ChartColorParser.TryParse(line.ColorHex, out IndicatorColor parsedColor, out _))
            {
                sb.Append('#');
                sb.Append(parsedColor.A.ToString("X2", CultureInfo.InvariantCulture));
                sb.Append(parsedColor.R.ToString("X2", CultureInfo.InvariantCulture));
                sb.Append(parsedColor.G.ToString("X2", CultureInfo.InvariantCulture));
                sb.Append(parsedColor.B.ToString("X2", CultureInfo.InvariantCulture));
            }
            else if (line.ColorHex is not null)
            {
                sb.Append(line.ColorHex.ToUpperInvariant());
            }
            sb.Append(',');
            if (line.Label is null)
            {
                sb.Append("-1");
            }
            else
            {
                sb.Append(line.Label.Length.ToString(CultureInfo.InvariantCulture));
                sb.Append(':');
                sb.Append(line.Label);
            }
        }

        return sb.ToString();
    }

    private static void AppendLine(StringBuilder sb, string key, string? value)
    {
        AppendEscaped(sb, key);
        sb.Append('=');
        AppendEscaped(sb, value);
        sb.Append('\n');
    }

    private static void AppendBoolLine(StringBuilder sb, string key, bool value)
    {
        sb.Append(key);
        sb.Append('=');
        sb.Append(value ? "true\n" : "false\n");
    }

    private static void AppendIntLine(StringBuilder sb, string key, int value)
    {
        sb.Append(CultureInfo.InvariantCulture, $"{key}={value}\n");
    }

    private static void AppendColorLine(StringBuilder sb, string key, IndicatorColor color)
    {
        sb.Append(key);
        sb.Append('=');
        AppendColor(sb, color);
        sb.Append('\n');
    }

    private static void AppendIndicatorField(StringBuilder sb, int index, string suffix, string? value)
    {
        sb.Append(CultureInfo.InvariantCulture, $"indicator[{index}]{suffix}");
        AppendEscaped(sb, value);
        sb.Append('\n');
    }

    private static void AppendIndicatorParam(StringBuilder sb, int index, string? key, string? value)
    {
        sb.Append(CultureInfo.InvariantCulture, $"indicator[{index}].param.");
        AppendEscaped(sb, key);
        sb.Append('=');
        AppendEscaped(sb, value);
        sb.Append('\n');
    }

    private static void AppendColor(StringBuilder sb, IndicatorColor color)
        => sb.Append(CultureInfo.InvariantCulture, $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}");

    private static void AppendEscaped(StringBuilder sb, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '\\':
                    sb.Append(@"\\");
                    break;
                case '\n':
                    sb.Append(@"\n");
                    break;
                case '\r':
                    sb.Append(@"\r");
                    break;
                case '=':
                    sb.Append(@"\=");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
    }
}
