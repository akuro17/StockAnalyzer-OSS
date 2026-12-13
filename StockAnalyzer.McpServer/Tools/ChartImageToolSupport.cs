using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// Single Source of Truth for shared style, color-override, style-hash, and layout-check helpers across
/// <see cref="RenderChartImageTool"/>, <see cref="ExportChartImagesTool"/>, and <see cref="CommandLine.ChartExportCliRunner"/>.
/// </summary>
internal static class ChartImageToolSupport
{
    public const string StyleArgument = "style";
    public const string ThemeModeArgument = "themeMode";
    public const string IncludeHeaderArgument = "includeHeader";
    public const string BackgroundArgument = "background";
    public const string ColorArgument = "color";
    public const string SeriesColorsArgument = "seriesColors";
    public const string ThemeModeCurrent = "Current";
    public const string ThemeModeDark = "Dark";
    public const string ThemeModeLight = "Light";
    public const string BackgroundWhite = "White";
    public const string BackgroundLightGray = "LightGray";
    public const int MaxSeriesColorOverrides = 32;
    public const int MaxSeriesColorKeyLength = 64;

    public static readonly string[] IchimokuDrawnSeries =
    {
        CoreIchimokuIndicator.TenkanSenSeriesName,
        CoreIchimokuIndicator.KijunSenSeriesName,
        CoreIchimokuIndicator.SenkouSpanASeriesName,
        CoreIchimokuIndicator.SenkouSpanBSeriesName,
    };

    public static bool ParseStyle(string? styleRaw, bool defaultUserSettings)
    {
        if (styleRaw is null)
        {
            return defaultUserSettings;
        }

        if (string.Equals(styleRaw, ChartRenderProfile.UserSettingsStyleName, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(styleRaw, AiChartImageStyle.Name, StringComparison.Ordinal))
        {
            return false;
        }

        string firstHint = defaultUserSettings ? ChartRenderProfile.UserSettingsStyleName : AiChartImageStyle.Name;
        string secondHint = defaultUserSettings ? AiChartImageStyle.Name : ChartRenderProfile.UserSettingsStyleName;
        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Unsupported '{StyleArgument}' value.",
            StyleArgument,
            $"Use '{firstHint}' or '{secondHint}'.");
    }

    public static (ChartAppearanceThemeRequest ThemeRequest, bool EffectiveIncludeHeader) ResolveStyleOptions(
        bool isUserSettings,
        string? backgroundRaw,
        string? themeModeRaw,
        bool? includeHeaderArg)
    {
        if (!isUserSettings)
        {
            if (themeModeRaw is not null)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ThemeModeArgument}' is only supported when '{StyleArgument}' is '{ChartRenderProfile.UserSettingsStyleName}'.",
                    ThemeModeArgument,
                    $"Set '{StyleArgument}' to '{ChartRenderProfile.UserSettingsStyleName}', or omit '{ThemeModeArgument}'.");
            }

            if (includeHeaderArg == true)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{IncludeHeaderArgument}' true is only supported when '{StyleArgument}' is '{ChartRenderProfile.UserSettingsStyleName}'.",
                    IncludeHeaderArgument,
                    $"Set '{StyleArgument}' to '{ChartRenderProfile.UserSettingsStyleName}', or omit '{IncludeHeaderArgument}'.");
            }

            return (ChartAppearanceThemeRequest.Current, false);
        }

        if (backgroundRaw is not null && themeModeRaw is not null)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{BackgroundArgument}' and '{ThemeModeArgument}' are mutually exclusive when '{StyleArgument}' is '{ChartRenderProfile.UserSettingsStyleName}'.",
                ThemeModeArgument,
                $"Provide either '{ThemeModeArgument}' or '{BackgroundArgument}', not both.");
        }

        ChartAppearanceThemeRequest themeRequest = themeModeRaw switch
        {
            null when backgroundRaw is not null => ChartAppearanceThemeRequest.Light,
            null => ChartAppearanceThemeRequest.Current,
            ThemeModeCurrent => ChartAppearanceThemeRequest.Current,
            ThemeModeDark => ChartAppearanceThemeRequest.Dark,
            ThemeModeLight => ChartAppearanceThemeRequest.Light,
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unsupported '{ThemeModeArgument}' value.",
                ThemeModeArgument,
                $"Use '{ThemeModeCurrent}', '{ThemeModeDark}', or '{ThemeModeLight}'."),
        };

        return (themeRequest, includeHeaderArg ?? true);
    }

    public static (string? ColorHex, IReadOnlyDictionary<string, string>? SeriesColors) ReadIndicatorColorOverrides(JsonElement item, string path)
    {
        string? colorHex = null;
        if (ToolArgs.HasNonNullProperty(item, ColorArgument, out JsonElement colorElement))
        {
            string colorPath = $"{path}.{ColorArgument}";
            if (colorElement.ValueKind != JsonValueKind.String)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{colorPath}' must be a hex color string (#RRGGBB or #AARRGGBB).", colorPath);
            }

            colorHex = ValidateHexColor(colorElement.GetString(), colorPath);
        }

        Dictionary<string, string>? seriesColors = null;
        if (ToolArgs.HasNonNullProperty(item, SeriesColorsArgument, out JsonElement mapElement))
        {
            string mapPath = $"{path}.{SeriesColorsArgument}";
            if (mapElement.ValueKind != JsonValueKind.Object)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{mapPath}' must be an object mapping series names to hex colors (#RRGGBB or #AARRGGBB).", mapPath);
            }

            int count = 0;
            seriesColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty prop in mapElement.EnumerateObject())
            {
                count++;
                if (count > MaxSeriesColorOverrides)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{mapPath}' cannot contain more than {MaxSeriesColorOverrides} entries.",
                        mapPath);
                }

                if (string.IsNullOrWhiteSpace(prop.Name))
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{mapPath}' keys must be non-empty series names.", mapPath);
                }

                if (prop.Name.Length > MaxSeriesColorKeyLength || ContainsDisallowedControlCharacter(prop.Name))
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{mapPath}' keys must be at most {MaxSeriesColorKeyLength} characters and must not contain control characters.",
                        mapPath);
                }

                string entryPath = $"{mapPath}.{prop.Name}";
                if (prop.Value.ValueKind != JsonValueKind.String)
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{entryPath}' must be a hex color string (#RRGGBB or #AARRGGBB).", entryPath);
                }

                string validatedColor = ValidateHexColor(prop.Value.GetString(), entryPath);
                if (!seriesColors.TryAdd(prop.Name, validatedColor))
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{mapPath}' contains duplicate series name '{prop.Name}' (case-insensitive).",
                        mapPath);
                }
            }
        }

        return (colorHex, seriesColors);
    }

    public static string ValidateHexColor(string? raw, string path)
    {
        if (string.IsNullOrEmpty(raw) || raw[0] != '#' || (raw.Length != 7 && raw.Length != 9))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{path}' must be a hex color in the form #RRGGBB or #AARRGGBB.",
                path);
        }

        for (int i = 1; i < raw.Length; i++)
        {
            if (!IsAsciiHexDigit(raw[i]))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{path}' contains a non-hex character; expected #RRGGBB or #AARRGGBB.",
                    path);
            }
        }

        if (!ChartColorParser.TryParse(raw, out _, out string errorReason))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{path}' is not a valid chart color: {errorReason}",
                path);
        }

        return raw;
    }

    public static string ComputeStyleHash(
        ChartAppearanceSnapshot snapshot,
        ChartRenderPalette palette,
        bool includeHeader,
        bool includeVolume,
        bool includeHistogram,
        bool includeSavedDrawings,
        int width,
        int height,
        int barCount,
        IReadOnlyList<(string Id, string Type, string Panel, JsonElement Item, IReadOnlyList<string> SeriesNames)> drawnIndicators,
        IReadOnlyList<AiChartLegendEntry> legend)
    {
        var entries = new List<ChartStyleHashIndicatorEntry>(drawnIndicators.Count);
        for (int i = 0; i < drawnIndicators.Count; i++)
        {
            (string id, string type, string panel, JsonElement item, IReadOnlyList<string> seriesNames) = drawnIndicators[i];
            var parameters = new List<KeyValuePair<string, string>>();
            if (ToolArgs.HasNonNullProperty(item, "parameters", out JsonElement paramObj) && paramObj.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in paramObj.EnumerateObject())
                {
                    string val = prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out double d) && double.IsFinite(d)
                        ? ChartStyleHashBuilder.FormatDouble(d)
                        : prop.Value.GetRawText();
                    parameters.Add(new KeyValuePair<string, string>(prop.Name.ToLowerInvariant(), val));
                }
            }

            AppendLogicalInput(parameters, item, "priceSource");
            AppendLogicalInput(parameters, item, "sourceIndicatorId");
            AppendLogicalInput(parameters, item, "sourceOutputSeriesName");
            AppendLogicalInput(parameters, item, "dynamicPeriodIndicatorId");
            AppendLogicalInput(parameters, item, "dynamicPeriodOutputSeriesName");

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

        return ChartStyleHashBuilder.ComputeHash(new ChartStyleHashSnapshot(
            StyleName: ChartRenderProfile.UserSettingsStyleName,
            ThemeMode: snapshot.EffectiveThemeMode.ToString(),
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
            Indicators: entries));
    }

    public static void ValidateLayoutSize(
        int width,
        int height,
        int barCount,
        bool includeVolume,
        int oscillatorCount,
        int headerHeightPx,
        McpLimits limits,
        bool includeDetailedHints)
    {
        AiChartSizeCheck check = AiChartLayout.CheckSize(width, height, barCount, includeVolume, oscillatorCount, headerHeightPx);
        if (check.IsValid)
        {
            return;
        }

        if (!includeDetailedHints)
        {
            if (check.WidthTooNarrow)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Width {width} cannot draw {barCount} bars (minimum width {check.MinWidthPx}px; at most {check.MaxBarsForWidth} bars fit).",
                    "barCount");
            }

            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Height {height} is too low for this panel layout (minimum height {check.MinHeightPx}px).",
                "height");
        }

        string spacing = AiChartImageStyle.MinBarSpacingPx.ToString("0.#", CultureInfo.InvariantCulture);
        if (check.WidthTooNarrow)
        {
            int plot = width - AiChartImageStyle.MarginLeftPx - AiChartImageStyle.MarginRightPx;
            string hint = check.MinWidthPx <= limits.MaxChartImageWidth
                ? $"At width {width} at most {check.MaxBarsForWidth} bars fit; {barCount} bars need width {check.MinWidthPx} or more. Reduce barCount or increase width."
                : $"At width {width} at most {check.MaxBarsForWidth} bars fit; {barCount} bars would need width {check.MinWidthPx}, above the limit {limits.MaxChartImageWidth}. Reduce barCount.";
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Width {width} cannot draw {barCount} bars: the plot area is {plot} pixels and each bar needs at least {spacing} pixels, so that candle bodies stay apart from their wicks.",
                "barCount",
                hint);
        }

        string headerHintSuffix = headerHeightPx > 0 ? $", or set {IncludeHeaderArgument} false" : string.Empty;
        string heightHint = check.MinHeightPx <= limits.MaxChartImageHeight
            ? $"This panel layout needs height {check.MinHeightPx} or more. Increase height, or use fewer oscillators, or set includeVolume false{headerHintSuffix}."
            : $"This panel layout needs height {check.MinHeightPx}, above the limit {limits.MaxChartImageHeight}. Use fewer oscillators, or set includeVolume false{headerHintSuffix}.";
        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Height {height} is too low for this panel layout (price panel{(headerHeightPx > 0 ? ", header band" : string.Empty)}{(includeVolume ? ", volume panel" : string.Empty)}{(oscillatorCount > 0 ? $", {oscillatorCount} oscillator panel(s)" : string.Empty)}): each panel has a minimum height.",
            "height",
            heightHint);
    }

    public static AiChartCloud? CloudOf(IReadOnlyList<AiChartSelectedSeries> selected)
    {
        AiChartSelectedSeries? spanA = selected.FirstOrDefault(s => s.Name == CoreIchimokuIndicator.SenkouSpanASeriesName);
        AiChartSelectedSeries? spanB = selected.FirstOrDefault(s => s.Name == CoreIchimokuIndicator.SenkouSpanBSeriesName);
        return spanA is not null && spanB is not null ? new AiChartCloud(spanA.Values, spanB.Values) : null;
    }

    public static string ToRgbHex(IndicatorColor color)
        => string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");

    public static void AddUniqueWarnings(List<string> target, IReadOnlyList<string>? source, Func<string, string>? sanitizer = null)
    {
        if (source is null || source.Count == 0)
        {
            return;
        }

        for (int i = 0; i < source.Count; i++)
        {
            string warning = source[i];
            if (string.IsNullOrWhiteSpace(warning))
            {
                continue;
            }

            string value = sanitizer is not null ? sanitizer(warning) : warning;
            if (!string.IsNullOrWhiteSpace(value) && !target.Contains(value, StringComparer.Ordinal))
            {
                target.Add(value);
            }
        }
    }

    public static List<JsonElement> ReadItems(JsonElement arguments, string name, int maximum)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(name, out JsonElement list))
        {
            return new List<JsonElement>();
        }

        if (list.GetArrayLength() > maximum)
        {
            throw new ToolException(ToolErrorCodes.LimitExceeded, $"At most {maximum} entries in '{name}'.", name, $"Send {maximum} or fewer.");
        }

        return list.EnumerateArray().ToList();
    }

    private static bool IsAsciiHexDigit(char c)
        => (c >= '0' && c <= '9')
           || (c >= 'a' && c <= 'f')
           || (c >= 'A' && c <= 'F');

    private static bool ContainsDisallowedControlCharacter(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (char.IsControl(ch) || ch == '\u2028' || ch == '\u2029')
            {
                return true;
            }
        }

        return false;
    }

    private static void AppendLogicalInput(List<KeyValuePair<string, string>> parameters, JsonElement item, string propertyName)
    {
        string? value = ToolArgs.String(item, propertyName);
        if (!string.IsNullOrEmpty(value))
        {
            parameters.Add(new KeyValuePair<string, string>($"input.{propertyName.ToLowerInvariant()}", value));
        }
    }
}
