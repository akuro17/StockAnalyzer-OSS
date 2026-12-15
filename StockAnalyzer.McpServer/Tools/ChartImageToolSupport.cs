using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>Parsed and validated extended chart options shared across render, export, and CLI paths.</summary>
internal sealed record ParsedChartExtensionOptions(
    AiChartPreset? Preset,
    AiChartPrimarySeriesType SeriesType,
    bool ExplicitSeriesType,
    ChartNormalizationMode Normalization,
    bool ExplicitNormalization,
    int MinBarsToRender,
    bool ExplicitMinBarsToRender,
    AiChartBaselineOptions? Baseline,
    bool ExplicitBaseline,
    AiChartMinimalOptions? Minimal,
    bool ExplicitMinimal,
    AiChartYAxisScaleMode? YAxisScaleMode,
    decimal? CompactVerticalPaddingPercent,
    AiChartBackground? ExplicitBackground)
{
    /// <summary>True when any non-legacy rendering extension was requested.</summary>
    public bool HasNonLegacyExtension
        => Preset.HasValue
           || SeriesType != AiChartPrimarySeriesType.Candlestick
           || Normalization != ChartNormalizationMode.None
           || ExplicitMinBarsToRender
           || (Baseline is not null && Baseline.Mode != AiChartBaselineMode.Off)
           || Minimal is not null
           || YAxisScaleMode.HasValue
           || CompactVerticalPaddingPercent.HasValue
           || ExplicitBackground == AiChartBackground.Transparent;
}

/// <summary>
/// Single Source of Truth for shared style, color-override, extension-option parsing, style-hash, error-mapping,
/// and layout-check helpers across <see cref="RenderChartImageTool"/>, <see cref="ExportChartImagesTool"/>,
/// and <see cref="CommandLine.ChartExportCliRunner"/>.
/// </summary>
internal static class ChartImageToolSupport
{
    public const string StyleArgument = "style";
    public const string ThemeModeArgument = "themeMode";
    public const string IncludeHeaderArgument = "includeHeader";
    public const string BackgroundArgument = "background";
    public const string ColorArgument = "color";
    public const string SeriesColorsArgument = "seriesColors";
    public const string StartDateArgument = "startDate";
    public const string CompleteBarsOnlyArgument = "completeBarsOnly";
    public const string PresetArgument = "preset";
    public const string SeriesTypeArgument = "seriesType";
    public const string NormalizeArgument = "normalize";
    public const string MinBarsToRenderArgument = "minBarsToRender";
    public const string BaselineArgument = "baseline";
    public const string MinimalArgument = "minimal";
    public const string YAxisScaleModeArgument = "yAxisScaleMode";
    public const string CompactVerticalPaddingPercentArgument = "compactVerticalPaddingPercent";
    public const string SkipUnchangedArgument = "skipUnchanged";
    public const string ExportIndicatorsSeparatelyArgument = "exportIndicatorsSeparately";
    public const string FileNameSuffixArgument = "fileNameSuffix";

    public const string ThemeModeCurrent = "Current";
    public const string ThemeModeDark = "Dark";
    public const string ThemeModeLight = "Light";
    public const string BackgroundWhite = "White";
    public const string BackgroundLightGray = "LightGray";
    public const string BackgroundTransparent = "Transparent";
    public const int MaxSeriesColorOverrides = 32;
    public const int MaxSeriesColorKeyLength = 64;

    public static readonly string[] IchimokuDrawnSeries =
    {
        CoreIchimokuIndicator.TenkanSenSeriesName,
        CoreIchimokuIndicator.KijunSenSeriesName,
        CoreIchimokuIndicator.SenkouSpanASeriesName,
        CoreIchimokuIndicator.SenkouSpanBSeriesName,
    };

    public static readonly string[] AllowedBackgroundValues = { BackgroundWhite, BackgroundLightGray, BackgroundTransparent };
    public static readonly string[] AllowedPresetValues = { nameof(AiChartPreset.Sparkline) };
    public static readonly string[] AllowedSeriesTypeValues =
    {
        nameof(AiChartPrimarySeriesType.Candlestick),
        nameof(AiChartPrimarySeriesType.CloseLine),
        nameof(AiChartPrimarySeriesType.CloseArea),
        nameof(AiChartPrimarySeriesType.None),
    };
    public static readonly string[] AllowedNormalizeValues =
    {
        nameof(ChartNormalizationMode.None),
        nameof(ChartNormalizationMode.Index100),
        nameof(ChartNormalizationMode.PercentChange),
    };
    public static readonly string[] AllowedBaselineModeValues =
    {
        nameof(AiChartBaselineMode.Off),
        nameof(AiChartBaselineMode.Auto),
        nameof(AiChartBaselineMode.FirstClose),
        nameof(AiChartBaselineMode.Value),
    };
    public static readonly string[] AllowedBaselineLineStyleValues =
    {
        nameof(AiChartBaselineLineStyle.Solid),
        nameof(AiChartBaselineLineStyle.Dashed),
        nameof(AiChartBaselineLineStyle.Dotted),
    };
    public static readonly string[] AllowedYAxisScaleModeValues =
    {
        nameof(AiChartYAxisScaleMode.IndicatorAuto),
        nameof(AiChartYAxisScaleMode.PriceRange),
    };

    public static ToolSchema BuildBaselineSchema()
        => ToolSchema.Object()
            .String("mode", "Baseline mode: Off, Auto, FirstClose, or Value.", allowedValues: AllowedBaselineModeValues)
            .Number("value", "Explicit baseline value when mode is Value (|value| <= 1e15).")
            .String("aboveColor", "Hex color for values >= baseline.")
            .String("belowColor", "Hex color for values < baseline.")
            .String("lineColor", "Hex color for the horizontal baseline guide.")
            .String("lineStyle", "Baseline guide style: Solid, Dashed, Dotted.", allowedValues: AllowedBaselineLineStyleValues)
            .Integer("fillAlpha", "CloseArea fill alpha (0..255).", minimum: 0, maximum: 255)
            .Boolean("showLine", "Draw the horizontal baseline guide line. Default true.");

    public static ToolSchema BuildMinimalSchema()
        => ToolSchema.Object()
            .Boolean("includePriceAxis", "Draw right price axis labels.")
            .Boolean("includeTimeAxis", "Draw bottom time axis labels.")
            .Boolean("includeLegend", "Draw legend entries.")
            .Boolean("includeGrid", "Draw background grid lines.")
            .Integer("paddingPx", "Outer margin padding in pixels (0..128).", minimum: 0, maximum: AiChartMinimalOptions.MaxPaddingPx);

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

    public static AiChartBackground? ParseBackground(string? backgroundRaw, bool isUserSettings)
    {
        if (backgroundRaw is null)
        {
            return null;
        }

        if (string.Equals(backgroundRaw, BackgroundWhite, StringComparison.Ordinal))
        {
            return AiChartBackground.White;
        }

        if (string.Equals(backgroundRaw, BackgroundLightGray, StringComparison.Ordinal))
        {
            return AiChartBackground.LightGray;
        }

        if (string.Equals(backgroundRaw, BackgroundTransparent, StringComparison.Ordinal))
        {
            if (!isUserSettings)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{BackgroundArgument}' '{BackgroundTransparent}' is not supported when '{StyleArgument}' is '{AiChartImageStyle.Name}'.",
                    BackgroundArgument,
                    $"Set '{StyleArgument}' to '{ChartRenderProfile.UserSettingsStyleName}', or use '{BackgroundWhite}' or '{BackgroundLightGray}'.");
            }

            return AiChartBackground.Transparent;
        }

        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Unsupported '{BackgroundArgument}' value.",
            BackgroundArgument,
            $"Use '{BackgroundWhite}', '{BackgroundLightGray}', or '{BackgroundTransparent}'.");
    }

    public static (ChartAppearanceThemeRequest ThemeRequest, bool EffectiveIncludeHeader) ResolveStyleOptions(
        bool isUserSettings,
        string? backgroundRaw,
        string? themeModeRaw,
        bool? includeHeaderArg,
        AiChartPreset? preset = null)
    {
        bool defaultHeader = preset == AiChartPreset.Sparkline ? false : true;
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

        bool isOpaqueBackground = backgroundRaw is not null
            && !string.Equals(backgroundRaw, BackgroundTransparent, StringComparison.Ordinal);

        if (isOpaqueBackground && themeModeRaw is not null)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{BackgroundArgument}' and '{ThemeModeArgument}' are mutually exclusive when '{StyleArgument}' is '{ChartRenderProfile.UserSettingsStyleName}' (except '{BackgroundTransparent}').",
                ThemeModeArgument,
                $"Provide either '{ThemeModeArgument}' or an opaque '{BackgroundArgument}', or use '{BackgroundTransparent}'.");
        }

        ChartAppearanceThemeRequest themeRequest = themeModeRaw switch
        {
            null when isOpaqueBackground => ChartAppearanceThemeRequest.Light,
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

        return (themeRequest, includeHeaderArg ?? defaultHeader);
    }

    /// <summary>
    /// Parses extended chart arguments from an MCP JSON payload, enforcing AiRecognitionV1 freeze rules,
    /// Sparkline preset defaults, and standalone indicator (seriesType == None) exclusivity constraints.
    /// </summary>
    public static ParsedChartExtensionOptions ParseExtensionOptions(
        JsonElement arguments,
        bool isUserSettings,
        AiChartBackground? explicitBackground,
        McpLimits limits,
        bool? explicitIncludeVolume,
        bool includeSavedDrawings,
        int markerCount,
        int overlayCount,
        int oscillatorCount,
        bool exportIndicatorsSeparately = false,
        bool isBatchExport = false)
    {
        AiChartPreset? preset = ParsePreset(ToolArgs.String(arguments, PresetArgument));
        string? seriesTypeRaw = ToolArgs.String(arguments, SeriesTypeArgument);
        string? normalizeRaw = ToolArgs.String(arguments, NormalizeArgument);
        long? minBarsArg = ToolArgs.Integer(arguments, MinBarsToRenderArgument);
        bool hasBaseline = ToolArgs.HasNonNullProperty(arguments, BaselineArgument, out JsonElement baselineEl);
        bool hasMinimal = ToolArgs.HasNonNullProperty(arguments, MinimalArgument, out JsonElement minimalEl);
        AiChartYAxisScaleMode? yAxisScaleMode = ParseYAxisScaleMode(ToolArgs.String(arguments, YAxisScaleModeArgument));
        decimal? compactPadding = ToolArgs.Decimal(arguments, CompactVerticalPaddingPercentArgument);

        AiChartBaselineOptions? baseline = hasBaseline ? ParseBaselineObject(baselineEl) : null;
        AiChartMinimalOptions? minimal = hasMinimal ? ParseMinimalObject(minimalEl, preset) : null;

        return ValidateAndNormalizeExtensionOptions(
            preset,
            seriesTypeRaw,
            normalizeRaw,
            minBarsArg,
            baseline,
            hasBaseline,
            minimal,
            hasMinimal,
            yAxisScaleMode,
            compactPadding,
            isUserSettings,
            explicitBackground,
            limits,
            explicitIncludeVolume,
            includeSavedDrawings,
            markerCount,
            overlayCount,
            oscillatorCount,
            exportIndicatorsSeparately,
            isBatchExport);
    }

    public static ParsedChartExtensionOptions ValidateAndNormalizeExtensionOptions(
        AiChartPreset? preset,
        string? seriesTypeRaw,
        string? normalizeRaw,
        long? minBarsArg,
        AiChartBaselineOptions? baseline,
        bool explicitBaseline,
        AiChartMinimalOptions? minimal,
        bool explicitMinimal,
        AiChartYAxisScaleMode? yAxisScaleMode,
        decimal? compactPadding,
        bool isUserSettings,
        AiChartBackground? explicitBackground,
        McpLimits limits,
        bool? explicitIncludeVolume,
        bool includeSavedDrawings,
        int markerCount,
        int overlayCount,
        int oscillatorCount,
        bool exportIndicatorsSeparately,
        bool isBatchExport)
    {
        bool explicitSeriesType = seriesTypeRaw is not null;
        AiChartPrimarySeriesType seriesType = seriesTypeRaw is null
            ? (preset == AiChartPreset.Sparkline ? AiChartPrimarySeriesType.CloseLine : AiChartPrimarySeriesType.Candlestick)
            : ParseSeriesType(seriesTypeRaw);

        bool explicitNormalization = normalizeRaw is not null;
        ChartNormalizationMode normalization = normalizeRaw is null
            ? (preset == AiChartPreset.Sparkline ? ChartNormalizationMode.Index100 : ChartNormalizationMode.None)
            : ParseNormalization(normalizeRaw);

        int minBars = limits.MinBarsToRenderNormalized;
        bool explicitMinBars = minBarsArg.HasValue;
        if (minBarsArg.HasValue)
        {
            if (minBarsArg.Value < 2 || minBarsArg.Value > 60)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{MinBarsToRenderArgument}' ({minBarsArg.Value}) must be between 2 and 60.",
                    MinBarsToRenderArgument);
            }

            minBars = (int)minBarsArg.Value;
        }

        if (compactPadding.HasValue && (compactPadding.Value < 0.0m || compactPadding.Value > 20.0m))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{CompactVerticalPaddingPercentArgument}' ({compactPadding.Value.ToString(CultureInfo.InvariantCulture)}) must be between 0 and 20.",
                CompactVerticalPaddingPercentArgument);
        }

        // Apply Sparkline preset defaults when omitted.
        AiChartBaselineOptions? effectiveBaseline = baseline;
        if (!explicitBaseline && preset == AiChartPreset.Sparkline)
        {
            effectiveBaseline = new AiChartBaselineOptions(Mode: AiChartBaselineMode.Auto);
        }

        AiChartMinimalOptions? effectiveMinimal = minimal;
        if (!explicitMinimal && preset == AiChartPreset.Sparkline)
        {
            effectiveMinimal = AiChartMinimalOptions.SparklineDefault;
        }

        // Enforce AiRecognitionV1 freeze rules (spec section 4.1).
        if (!isUserSettings)
        {
            if (preset.HasValue)
            {
                throw AiRecognitionFrozenError(PresetArgument);
            }

            if (explicitBackground == AiChartBackground.Transparent)
            {
                throw AiRecognitionFrozenError(BackgroundArgument);
            }

            if (normalization != ChartNormalizationMode.None)
            {
                throw AiRecognitionFrozenError(NormalizeArgument);
            }

            if (seriesType != AiChartPrimarySeriesType.Candlestick)
            {
                throw AiRecognitionFrozenError(SeriesTypeArgument);
            }

            if (effectiveBaseline is not null && effectiveBaseline.Mode != AiChartBaselineMode.Off)
            {
                throw AiRecognitionFrozenError(BaselineArgument);
            }

            if (effectiveMinimal is not null)
            {
                throw AiRecognitionFrozenError(MinimalArgument);
            }

            if (yAxisScaleMode.HasValue)
            {
                throw AiRecognitionFrozenError(YAxisScaleModeArgument);
            }

            if (compactPadding.HasValue)
            {
                throw AiRecognitionFrozenError(CompactVerticalPaddingPercentArgument);
            }

            if (explicitMinBars)
            {
                throw AiRecognitionFrozenError(MinBarsToRenderArgument);
            }

            if (exportIndicatorsSeparately)
            {
                throw AiRecognitionFrozenError(ExportIndicatorsSeparatelyArgument);
            }
        }

        // Enforce seriesType == None exclusivity table (spec section 3.4).
        int totalIndicators = overlayCount + oscillatorCount;
        if (seriesType == AiChartPrimarySeriesType.None)
        {
            if (preset == AiChartPreset.Sparkline)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{SeriesTypeArgument}' '{nameof(AiChartPrimarySeriesType.None)}' cannot be combined with '{PresetArgument}' '{nameof(AiChartPreset.Sparkline)}'.",
                    SeriesTypeArgument);
            }

            if (explicitIncludeVolume == true)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'includeVolume' true is not allowed when '{SeriesTypeArgument}' is '{nameof(AiChartPrimarySeriesType.None)}'.",
                    "includeVolume");
            }

            if (markerCount > 0)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'markers' cannot be used when '{SeriesTypeArgument}' is '{nameof(AiChartPrimarySeriesType.None)}'.",
                    "markers");
            }

            if (includeSavedDrawings)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'includeSavedDrawings' true is not allowed when '{SeriesTypeArgument}' is '{nameof(AiChartPrimarySeriesType.None)}'.",
                    "includeSavedDrawings");
            }

            if (normalization != ChartNormalizationMode.None)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{NormalizeArgument}' cannot be used when '{SeriesTypeArgument}' is '{nameof(AiChartPrimarySeriesType.None)}'.",
                    NormalizeArgument);
            }

            if (effectiveBaseline is not null && effectiveBaseline.Mode != AiChartBaselineMode.Off)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{BaselineArgument}' cannot be enabled when '{SeriesTypeArgument}' is '{nameof(AiChartPrimarySeriesType.None)}'.",
                    BaselineArgument);
            }

            if (!isBatchExport)
            {
                if (totalIndicators != 1)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{SeriesTypeArgument}' '{nameof(AiChartPrimarySeriesType.None)}' requires exactly 1 indicator (found {totalIndicators}).",
                        SeriesTypeArgument);
                }
            }
            else if (!exportIndicatorsSeparately && totalIndicators != 1)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{SeriesTypeArgument}' '{nameof(AiChartPrimarySeriesType.None)}' requires exactly 1 indicator when '{ExportIndicatorsSeparatelyArgument}' is false (found {totalIndicators}).",
                    SeriesTypeArgument);
            }
            else if (exportIndicatorsSeparately && totalIndicators == 0)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ExportIndicatorsSeparatelyArgument}' true requires at least 1 overlay or oscillator indicator.",
                    ExportIndicatorsSeparatelyArgument);
            }

            if (yAxisScaleMode == AiChartYAxisScaleMode.PriceRange && !exportIndicatorsSeparately && oscillatorCount > 0)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{YAxisScaleModeArgument}' '{nameof(AiChartYAxisScaleMode.PriceRange)}' is only valid for overlay indicators, not oscillators.",
                    YAxisScaleModeArgument);
            }
        }
        else if (exportIndicatorsSeparately && totalIndicators == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{ExportIndicatorsSeparatelyArgument}' true requires at least 1 overlay or oscillator indicator.",
                ExportIndicatorsSeparatelyArgument);
        }

        if (yAxisScaleMode == AiChartYAxisScaleMode.PriceRange
            && exportIndicatorsSeparately
            && overlayCount == 0
            && oscillatorCount > 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{YAxisScaleModeArgument}' '{nameof(AiChartYAxisScaleMode.PriceRange)}' is only valid for overlay indicators, not oscillators.",
                YAxisScaleModeArgument);
        }

        if (yAxisScaleMode == AiChartYAxisScaleMode.PriceRange
            && seriesType != AiChartPrimarySeriesType.None
            && !exportIndicatorsSeparately)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{YAxisScaleModeArgument}' is only supported for standalone indicator rendering ('{SeriesTypeArgument}' '{nameof(AiChartPrimarySeriesType.None)}' or '{ExportIndicatorsSeparatelyArgument}' true).",
                YAxisScaleModeArgument);
        }

        return new ParsedChartExtensionOptions(
            Preset: preset,
            SeriesType: seriesType,
            ExplicitSeriesType: explicitSeriesType,
            Normalization: normalization,
            ExplicitNormalization: explicitNormalization,
            MinBarsToRender: minBars,
            ExplicitMinBarsToRender: explicitMinBars,
            Baseline: effectiveBaseline,
            ExplicitBaseline: explicitBaseline,
            Minimal: effectiveMinimal,
            ExplicitMinimal: explicitMinimal,
            YAxisScaleMode: yAxisScaleMode,
            CompactVerticalPaddingPercent: compactPadding,
            ExplicitBackground: explicitBackground);
    }

    /// <summary>
    /// Resolves effective <see cref="AiChartBackground"/> applying precedence:
    /// runtime argument &gt; GlobalChartSettings.ExportExtension (UserSettings only) &gt; default (White).
    /// </summary>
    public static AiChartBackground ResolveEffectiveBackground(
        bool isUserSettings,
        AiChartBackground? explicitBackground,
        ChartAppearanceSnapshot? snapshot)
    {
        if (explicitBackground.HasValue)
        {
            return explicitBackground.Value;
        }

        if (isUserSettings && snapshot?.ChartSettings.ExportExtension?.UseTransparentBackground == true)
        {
            return AiChartBackground.Transparent;
        }

        return AiChartBackground.White;
    }

    /// <summary>
    /// Builds <see cref="AiChartLayoutOptions"/> with strict precedence:
    /// limits/behavior: runtime args &gt; McpLimits &gt; code defaults;
    /// appearance colors (UserSettings only): runtime args &gt; GlobalChartSettings.ExportExtension &gt; McpLimits &gt; code defaults.
    /// Returns <see langword="null"/> when legacy standard candlestick rendering applies (R-01 bit-identical path).
    /// </summary>
    public static AiChartLayoutOptions? BuildLayoutOptions(
        ParsedChartExtensionOptions ext,
        bool isUserSettings,
        bool isCompact,
        ChartAppearanceSnapshot? snapshot,
        McpLimits limits,
        int? requestedBarCount,
        bool effectiveIncludeHeader,
        AiChartPrimarySeriesType? seriesTypeOverride = null,
        AiChartYAxisScaleMode? yAxisScaleModeOverride = null)
    {
        AiChartPrimarySeriesType effectiveSeriesType = seriesTypeOverride ?? ext.SeriesType;
        bool useExtended = isCompact
            || ext.HasNonLegacyExtension
            || effectiveSeriesType != AiChartPrimarySeriesType.Candlestick
            || yAxisScaleModeOverride.HasValue;

        if (!useExtended)
        {
            return null;
        }

        ChartExportExtensionSettings? userExt = isUserSettings ? snapshot?.ChartSettings.ExportExtension : null;

        AiChartBaselineOptions? resolvedBaseline = null;
        if (effectiveSeriesType != AiChartPrimarySeriesType.None && ext.Baseline is { } b && b.Mode != AiChartBaselineMode.Off)
        {
            string aboveColor = b.AboveColorHex
                ?? userExt?.BaselineAboveColor
                ?? limits.DefaultBaselineAboveColor;
            string belowColor = b.BelowColorHex
                ?? userExt?.BaselineBelowColor
                ?? limits.DefaultBaselineBelowColor;
            string lineColor = b.LineColorHex
                ?? userExt?.BaselineLineColor
                ?? limits.DefaultBaselineLineColor;

            AiChartBaselineLineStyle lineStyle = b.LineStyle;
            if (!ext.ExplicitBaseline && userExt?.BaselineLineStyle is { } savedStyle && Enum.TryParse(savedStyle, ignoreCase: true, out AiChartBaselineLineStyle parsedStyle))
            {
                lineStyle = parsedStyle;
            }

            resolvedBaseline = b with
            {
                AboveColorHex = aboveColor,
                BelowColorHex = belowColor,
                LineColorHex = lineColor,
                LineStyle = lineStyle,
            };
        }

        AiChartYAxisScaleMode? effectiveYAxis = yAxisScaleModeOverride ?? ext.YAxisScaleMode;
        if (effectiveSeriesType == AiChartPrimarySeriesType.None && effectiveYAxis is null)
        {
            if (userExt?.IndicatorYAxisScaleMode is { } savedMode
                && Enum.TryParse(savedMode, ignoreCase: true, out AiChartYAxisScaleMode parsedMode))
            {
                effectiveYAxis = parsedMode;
            }
            else
            {
                effectiveYAxis = AiChartYAxisScaleMode.IndicatorAuto;
            }
        }

        return new AiChartLayoutOptions(
            Preset: effectiveSeriesType == AiChartPrimarySeriesType.None ? null : ext.Preset,
            SeriesType: effectiveSeriesType,
            Normalization: effectiveSeriesType == AiChartPrimarySeriesType.None ? ChartNormalizationMode.None : ext.Normalization,
            MinBarsToRender: ext.MinBarsToRender,
            RequestedBarCount: requestedBarCount,
            Baseline: resolvedBaseline,
            Minimal: ext.Minimal,
            YAxisScaleMode: effectiveYAxis,
            CompactVerticalPaddingPercent: ext.CompactVerticalPaddingPercent ?? limits.CompactVerticalPaddingPercent,
            MinLineBarSpacingPx: limits.MinLineBarSpacingPx,
            MinCompactImageWidthPx: limits.MinCompactImageWidthPx,
            MinCompactImageHeightPx: limits.MinCompactImageHeightPx,
            CompactChartMaxPixels: limits.CompactChartMaxPixels,
            IncludeHeader: effectiveIncludeHeader);
    }

    /// <summary>Maps Core <see cref="AiChartRenderException"/> codes to the closed MCP <see cref="ToolErrorCodes"/> set (spec section 5.6).</summary>
    public static ToolException MapRenderException(AiChartRenderException ex)
    {
        string code = ex.ErrorCode switch
        {
            AiChartRenderException.InsufficientBarsCode => ToolErrorCodes.InsufficientMarketData,
            AiChartRenderException.InvalidBaseValueCode => ToolErrorCodes.InsufficientMarketData,
            AiChartRenderException.IndicatorAllNullCode => ToolErrorCodes.InsufficientMarketData,
            AiChartRenderException.UnsupportedIndicatorCode => ToolErrorCodes.InvalidArgument,
            _ => ToolErrorCodes.InvalidArgument,
        };

        return new ToolException(code, ex.Message);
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
        ChartAppearanceSnapshot? snapshot,
        ChartRenderPalette palette,
        bool includeHeader,
        bool includeVolume,
        bool includeHistogram,
        bool includeSavedDrawings,
        int width,
        int height,
        int barCount,
        IReadOnlyList<(string Id, string Type, string Panel, JsonElement Item, IReadOnlyList<string> SeriesNames)> drawnIndicators,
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
        int defaultLookbackBars = McpLimits.DefaultMaxCandlesPerRequest)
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

        string? startDateStr = startDate?.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture);
        string? endDateStr = endDate?.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture);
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
        string? backgroundModeStr = effectiveBackground == AiChartBackground.Transparent
            ? BackgroundTransparent
            : null;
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

        return ChartStyleHashBuilder.ComputeHash(new ChartStyleHashSnapshot(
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
            LookbackBars: sparseLookbackBars));
    }

    public static void ValidateLayoutSize(
        int width,
        int height,
        int barCount,
        bool includeVolume,
        int oscillatorCount,
        int headerHeightPx,
        McpLimits limits,
        bool includeDetailedHints,
        AiChartLayoutOptions? layoutOptions = null)
    {
        AiChartSizeCheck check = layoutOptions is null
            ? AiChartLayout.CheckSize(width, height, barCount, includeVolume, oscillatorCount, headerHeightPx)
            : AiChartLayout.CheckSize(width, height, barCount, includeVolume, oscillatorCount, headerHeightPx, layoutOptions);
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

        decimal effectiveSpacing = layoutOptions?.EffectiveMinBarSpacingPx ?? (decimal)AiChartImageStyle.MinBarSpacingPx;
        string spacing = effectiveSpacing.ToString("0.##", CultureInfo.InvariantCulture);
        if (check.WidthTooNarrow)
        {
            string hint = check.MinWidthPx <= limits.MaxChartImageWidth
                ? $"At width {width} at most {check.MaxBarsForWidth} bars fit; {barCount} bars need width {check.MinWidthPx} or more. Reduce barCount or increase width."
                : $"At width {width} at most {check.MaxBarsForWidth} bars fit; {barCount} bars would need width {check.MinWidthPx}, above the limit {limits.MaxChartImageWidth}. Reduce barCount.";
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Width {width} cannot draw {barCount} bars: each bar needs at least {spacing} pixels.",
                "barCount",
                hint);
        }

        string headerHintSuffix = headerHeightPx > 0 ? $", or set {IncludeHeaderArgument} false" : string.Empty;
        string heightHint = check.MinHeightPx <= limits.MaxChartImageHeight
            ? $"This panel layout needs height {check.MinHeightPx} or more. Increase height, or use fewer oscillators, or set includeVolume false{headerHintSuffix}."
            : $"This panel layout needs height {check.MinHeightPx}, above the limit {limits.MaxChartImageHeight}. Use fewer oscillators, or set includeVolume false{headerHintSuffix}.";
        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Height {height} is too low for this panel layout (minimum height {check.MinHeightPx}px).",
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

    public static AiChartPreset? ParsePreset(string? raw)
    {
        if (raw is null)
        {
            return null;
        }

        if (string.Equals(raw, nameof(AiChartPreset.Sparkline), StringComparison.Ordinal))
        {
            return AiChartPreset.Sparkline;
        }

        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Unsupported '{PresetArgument}' value.",
            PresetArgument,
            $"Use '{nameof(AiChartPreset.Sparkline)}'.");
    }

    public static AiChartPrimarySeriesType ParseSeriesType(string raw)
        => raw switch
        {
            nameof(AiChartPrimarySeriesType.Candlestick) => AiChartPrimarySeriesType.Candlestick,
            nameof(AiChartPrimarySeriesType.CloseLine) => AiChartPrimarySeriesType.CloseLine,
            nameof(AiChartPrimarySeriesType.CloseArea) => AiChartPrimarySeriesType.CloseArea,
            nameof(AiChartPrimarySeriesType.None) => AiChartPrimarySeriesType.None,
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unsupported '{SeriesTypeArgument}' value.",
                SeriesTypeArgument,
                "Use Candlestick, CloseLine, CloseArea, or None."),
        };

    public static ChartNormalizationMode ParseNormalization(string raw)
        => raw switch
        {
            nameof(ChartNormalizationMode.None) => ChartNormalizationMode.None,
            nameof(ChartNormalizationMode.Index100) => ChartNormalizationMode.Index100,
            nameof(ChartNormalizationMode.PercentChange) => ChartNormalizationMode.PercentChange,
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unsupported '{NormalizeArgument}' value.",
                NormalizeArgument,
                "Use None, Index100, or PercentChange."),
        };

    public static AiChartYAxisScaleMode? ParseYAxisScaleMode(string? raw)
    {
        if (raw is null)
        {
            return null;
        }

        return raw switch
        {
            nameof(AiChartYAxisScaleMode.IndicatorAuto) => AiChartYAxisScaleMode.IndicatorAuto,
            nameof(AiChartYAxisScaleMode.PriceRange) => AiChartYAxisScaleMode.PriceRange,
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unsupported '{YAxisScaleModeArgument}' value.",
                YAxisScaleModeArgument,
                "Use IndicatorAuto or PriceRange."),
        };
    }

    public static AiChartBaselineMode ParseBaselineMode(string raw, string path)
        => raw switch
        {
            nameof(AiChartBaselineMode.Off) => AiChartBaselineMode.Off,
            nameof(AiChartBaselineMode.Auto) => AiChartBaselineMode.Auto,
            nameof(AiChartBaselineMode.FirstClose) => AiChartBaselineMode.FirstClose,
            nameof(AiChartBaselineMode.Value) => AiChartBaselineMode.Value,
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unsupported '{path}' value.",
                path,
                "Use Off, Auto, FirstClose, or Value."),
        };

    public static AiChartBaselineLineStyle ParseBaselineLineStyle(string raw, string path)
        => raw switch
        {
            nameof(AiChartBaselineLineStyle.Solid) => AiChartBaselineLineStyle.Solid,
            nameof(AiChartBaselineLineStyle.Dashed) => AiChartBaselineLineStyle.Dashed,
            nameof(AiChartBaselineLineStyle.Dotted) => AiChartBaselineLineStyle.Dotted,
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unsupported '{path}' value.",
                path,
                "Use Solid, Dashed, or Dotted."),
        };

    public static AiChartBaselineOptions ValidateBaseline(
        AiChartBaselineMode mode,
        decimal? value,
        string? aboveColor,
        string? belowColor,
        string? lineColor,
        AiChartBaselineLineStyle lineStyle,
        int? fillAlpha,
        bool showLine,
        string pathPrefix)
    {
        if (mode == AiChartBaselineMode.Value)
        {
            if (!value.HasValue)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{pathPrefix}.value' is required when '{pathPrefix}.mode' is '{nameof(AiChartBaselineMode.Value)}'.",
                    $"{pathPrefix}.value");
            }

            if (Math.Abs(value.Value) > BaselineCrossingMath.MaxAbsBaselineValue)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{pathPrefix}.value' magnitude exceeds {BaselineCrossingMath.MaxAbsBaselineValue.ToString(CultureInfo.InvariantCulture)}.",
                    $"{pathPrefix}.value");
            }
        }
        else if (value.HasValue && Math.Abs(value.Value) > BaselineCrossingMath.MaxAbsBaselineValue)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{pathPrefix}.value' magnitude exceeds {BaselineCrossingMath.MaxAbsBaselineValue.ToString(CultureInfo.InvariantCulture)}.",
                $"{pathPrefix}.value");
        }

        string? validAbove = aboveColor is not null ? ValidateHexColor(aboveColor, $"{pathPrefix}.aboveColor") : null;
        string? validBelow = belowColor is not null ? ValidateHexColor(belowColor, $"{pathPrefix}.belowColor") : null;
        string? validLine = lineColor is not null ? ValidateHexColor(lineColor, $"{pathPrefix}.lineColor") : null;

        byte alpha = AiChartBaselineOptions.DefaultFillAlpha;
        if (fillAlpha.HasValue)
        {
            if (fillAlpha.Value < 0 || fillAlpha.Value > 255)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{pathPrefix}.fillAlpha' must be between 0 and 255.",
                    $"{pathPrefix}.fillAlpha");
            }

            alpha = (byte)fillAlpha.Value;
        }

        return new AiChartBaselineOptions(
            Mode: mode,
            Value: value,
            AboveColorHex: validAbove,
            BelowColorHex: validBelow,
            LineColorHex: validLine,
            LineStyle: lineStyle,
            FillAlpha: alpha,
            ShowLine: showLine);
    }

    private static AiChartBaselineOptions ParseBaselineObject(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{BaselineArgument}' must be an object.", BaselineArgument);
        }

        string? modeRaw = ToolArgs.String(el, "mode");
        AiChartBaselineMode mode = modeRaw is null
            ? AiChartBaselineMode.Off
            : ParseBaselineMode(modeRaw, $"{BaselineArgument}.mode");
        decimal? value = ToolArgs.Decimal(el, "value");
        string? aboveColor = ToolArgs.String(el, "aboveColor");
        string? belowColor = ToolArgs.String(el, "belowColor");
        string? lineColor = ToolArgs.String(el, "lineColor");
        string? styleRaw = ToolArgs.String(el, "lineStyle");
        AiChartBaselineLineStyle lineStyle = styleRaw is null
            ? AiChartBaselineLineStyle.Dashed
            : ParseBaselineLineStyle(styleRaw, $"{BaselineArgument}.lineStyle");
        long? fillAlphaLong = ToolArgs.Integer(el, "fillAlpha");
        int? fillAlpha = fillAlphaLong.HasValue
            ? (fillAlphaLong.Value is >= 0 and <= 255
                ? (int)fillAlphaLong.Value
                : throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{BaselineArgument}.fillAlpha' must be between 0 and 255.", $"{BaselineArgument}.fillAlpha"))
            : null;
        bool showLine = ToolArgs.Boolean(el, "showLine") ?? true;

        return ValidateBaseline(mode, value, aboveColor, belowColor, lineColor, lineStyle, fillAlpha, showLine, BaselineArgument);
    }

    private static AiChartMinimalOptions ParseMinimalObject(JsonElement el, AiChartPreset? preset)
    {
        if (el.ValueKind != JsonValueKind.Object)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{MinimalArgument}' must be an object.", MinimalArgument);
        }

        AiChartMinimalOptions defaults = preset == AiChartPreset.Sparkline
            ? AiChartMinimalOptions.SparklineDefault
            : AiChartMinimalOptions.StandardDefault;

        bool includePriceAxis = ToolArgs.Boolean(el, "includePriceAxis") ?? defaults.IncludePriceAxis;
        bool includeTimeAxis = ToolArgs.Boolean(el, "includeTimeAxis") ?? defaults.IncludeTimeAxis;
        bool includeLegend = ToolArgs.Boolean(el, "includeLegend") ?? defaults.IncludeLegend;
        bool includeGrid = ToolArgs.Boolean(el, "includeGrid") ?? defaults.IncludeGrid;
        long? paddingLong = ToolArgs.Integer(el, "paddingPx");
        int paddingPx = defaults.PaddingPx;
        if (paddingLong.HasValue)
        {
            if (paddingLong.Value < 0 || paddingLong.Value > AiChartMinimalOptions.MaxPaddingPx)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{MinimalArgument}.paddingPx' must be between 0 and {AiChartMinimalOptions.MaxPaddingPx}.",
                    $"{MinimalArgument}.paddingPx");
            }

            paddingPx = (int)paddingLong.Value;
        }

        return new AiChartMinimalOptions(includePriceAxis, includeTimeAxis, includeLegend, includeGrid, paddingPx);
    }

    private static ToolException AiRecognitionFrozenError(string paramName)
        => new(
            ToolErrorCodes.InvalidArgument,
            $"'{paramName}' is not supported when '{StyleArgument}' is '{AiChartImageStyle.Name}'.",
            paramName,
            $"Set '{StyleArgument}' to '{ChartRenderProfile.UserSettingsStyleName}', or omit '{paramName}'.");

    private static string? FormatBaselineForHash(AiChartBaselineOptions? baseline)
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
        sb.Append('|').Append(baseline.FillAlpha.ToString(CultureInfo.InvariantCulture));
        sb.Append('|').Append(baseline.ShowLine ? "1" : "0");
        return sb.ToString();
    }

    private static string? FormatMinimalForHash(AiChartMinimalOptions? minimal)
    {
        if (minimal is null)
        {
            return null;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"p={(minimal.IncludePriceAxis ? 1 : 0)},t={(minimal.IncludeTimeAxis ? 1 : 0)},l={(minimal.IncludeLegend ? 1 : 0)},g={(minimal.IncludeGrid ? 1 : 0)},pad={minimal.PaddingPx}");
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
