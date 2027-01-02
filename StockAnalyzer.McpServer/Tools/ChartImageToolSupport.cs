using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.McpServer.Catalog;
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
    AiChartBackground? ExplicitBackground,
    ChartBackgroundSpec? ExplicitBackgroundSpec = null,
    ChartType? ChartType = null,
    ChartTypeParameterOverrides? TypedParameters = null)
{
    /// <summary>True when any non-legacy rendering extension was requested.</summary>
    public bool HasNonLegacyExtension
        => ChartType.HasValue || Preset.HasValue
           || SeriesType != AiChartPrimarySeriesType.Candlestick
           || Normalization != ChartNormalizationMode.None
           || ExplicitMinBarsToRender
           || (Baseline is not null && Baseline.Mode != AiChartBaselineMode.Off)
           || Minimal is not null
           || YAxisScaleMode.HasValue
           || CompactVerticalPaddingPercent.HasValue
           || ExplicitBackground == AiChartBackground.Transparent
           || ExplicitBackgroundSpec?.IsCustomOpaqueHex == true;
}

/// <summary>
/// Single Source of Truth for shared style, color-override, extension-option parsing, style-hash, error-mapping,
/// and layout-check helpers across <see cref="RenderChartImageTool"/>, <see cref="ExportChartImagesTool"/>,
/// and <see cref="CommandLine.ChartExportCliRunner"/>.
/// </summary>
internal static class ChartImageToolSupport
{
    /// <summary>Identical chart indicator schema for render and export; not the calculation schema.</summary>
    public static ToolSchema BuildIndicatorSchema()
        => ToolSchema.Object()
            .String("id", "Unique id for legend and panel.", required: true)
            .String("type", "Indicator type from sa_get_capabilities.", required: true)
            .FreeObject("parameters", "Parameter map by name, e.g. {\"Period\":25}.")
            .String("priceSource", "Input price field (default: indicator default).", allowedValues: Enum.GetNames<PriceType>())
            .String("sourceIndicatorId", "Source indicator id for chaining.")
            .String("sourceOutputSeriesName", "Source indicator output series name.")
            .String("dynamicPeriodIndicatorId", "Adaptive period source indicator id.")
            .String("dynamicPeriodOutputSeriesName", "Adaptive period output series name.")
            .String(ColorArgument, "Hex color (#RRGGBB or #AARRGGBB).")
            .FreeObject(SeriesColorsArgument, "Series-to-hex color map.");

    internal static string? ComparisonTarget(JsonElement item, string key, string path, bool comparisonMode)
    {
        if (!item.TryGetProperty(key, out var node)) return null;
        if (!comparisonMode || node.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(node.GetString()))
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{key}' requires comparison mode and one nonempty canonical symbol.", path);
        return node.GetString();
    }

    internal static string? SavedTarget(JsonElement args, bool comparison, bool include)
    {
        const string name = "savedDrawingsTargetSymbol";
        var value = ComparisonTarget(args, name, name, comparison);
        if (value is not null && !include) throw new ToolException(ToolErrorCodes.InvalidArgument, $"{name} requires includeSavedDrawings:true.", name);
        return value;
    }

    internal enum SavedObjectImageMode { Off, LegacyFixedFive, SavedStyles }
    internal readonly record struct SavedObjectImageSelection(SavedObjectImageMode Mode, bool StrictObjectParity);

    /// <summary>Isolated contract selection only; render/export callers do not opt in through this helper yet.</summary>
    internal static SavedObjectImageSelection ResolveSavedObjectImageSelection(JsonElement arguments)
    {
        const string objectRendering = "objectRendering";
        const string includeSavedDrawings = "includeSavedDrawings";
        const string strictObjectParity = "strictObjectParity";

        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Saved object arguments must be a JSON object.", "arguments");

        bool legacy = TryReadOptionalSavedObjectBoolean(arguments, includeSavedDrawings, out bool legacyValue);
        bool strict = TryReadOptionalSavedObjectBoolean(arguments, strictObjectParity, out bool strictValue);
        if (!ToolArgs.HasNonNullProperty(arguments, objectRendering, out JsonElement mode))
        {
            if (strict)
                throw new ToolException(ToolErrorCodes.InvalidArgument, "strictObjectParity requires objectRendering SavedStyles.", strictObjectParity);
            return new(legacy && legacyValue ? SavedObjectImageMode.LegacyFixedFive : SavedObjectImageMode.Off, false);
        }

        if (mode.ValueKind != JsonValueKind.String || !mode.ValueEquals("SavedStyles"))
            throw new ToolException(ToolErrorCodes.InvalidArgument, "objectRendering must be SavedStyles.", objectRendering);
        if (legacy && !legacyValue)
            throw new ToolException(ToolErrorCodes.InvalidArgument, "includeSavedDrawings false conflicts with objectRendering SavedStyles.", includeSavedDrawings);
        return new(SavedObjectImageMode.SavedStyles, strict && strictValue);
    }

    private static bool TryReadOptionalSavedObjectBoolean(JsonElement arguments, string name, out bool boolean)
    {
        boolean = false;
        if (!ToolArgs.HasNonNullProperty(arguments, name, out JsonElement value))
            return false;

        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{name}' must be a JSON boolean.", name);
        boolean = value.GetBoolean();
        return true;
    }

    public const string ChartTypeArgument = "chartType";
    public const string ParametersArgument = "parameters";

    public const string TypedParametersDescription =
        "By chartType. Block sizing: sizingMode, fixed size, percentage, roundingMode for size; "
        + "ATR: atrPeriod in bars, atrMultiplier, fallbackMode; PointAndFigure: reversal in boxes; "
        + "Kagi: initialColumn; ThreeLineBreak: lineCount, minimumMove, tolerance.";

    public static ToolSchema TypedParametersSchema() => ToolSchema.Object()
        .String("sizingMode", string.Empty).Number("size", string.Empty)
        .Number("percentage", string.Empty).Integer("atrPeriod", string.Empty)
        .Number("atrMultiplier", string.Empty).String("roundingMode", string.Empty)
        .String("fallbackMode", string.Empty).Integer("reversal", string.Empty)
        .Integer("initialColumn", string.Empty).Integer("lineCount", string.Empty)
        .Number("minimumMove", string.Empty).Number("tolerance", string.Empty);

    // The shared schema builder serializes empty descriptions. Strip those placeholders only
    // from the opt-in typed members: their guidance is on the parent and their schema is unchanged.
    public static string CompactTypedParameterAnnotations(string schema)
    {
        JsonObject root = JsonNode.Parse(schema)!.AsObject();
        JsonObject rootProps = root["properties"]!.AsObject();
        JsonObject members = rootProps[ParametersArgument]!["properties"]!.AsObject();
        foreach (var (_, member) in members)
        {
            if (member is JsonObject definition && definition["description"]?.GetValue<string>() == string.Empty)
                definition.Remove("description");
        }

        if (rootProps.TryGetPropertyValue(HorizontalLinesArgument, out JsonNode? hLinesNode)
            && hLinesNode is JsonObject hLinesObj
            && hLinesObj.TryGetPropertyValue("items", out JsonNode? hItemsNode)
            && hItemsNode is JsonObject hItemsObj
            && hItemsObj.TryGetPropertyValue("properties", out JsonNode? hPropsNode)
            && hPropsNode is JsonObject hPropsObj)
        {
            foreach (KeyValuePair<string, JsonNode?> prop in hPropsObj)
            {
                if (prop.Value is JsonObject propObj)
                {
                    propObj.Remove("description");
                }
            }
        }

        if (rootProps.TryGetPropertyValue(BarsArgument, out JsonNode? barsNode)
            && barsNode is JsonObject barsObj
            && barsObj.TryGetPropertyValue("items", out JsonNode? barsItemsNode)
            && barsItemsNode is JsonObject barsItemsObj
            && barsItemsObj.TryGetPropertyValue("properties", out JsonNode? barsPropsNode)
            && barsPropsNode is JsonObject barsPropsObj)
        {
            foreach (KeyValuePair<string, JsonNode?> prop in barsPropsObj)
            {
                if (prop.Value is JsonObject propObj)
                {
                    propObj.Remove("description");
                }
            }
        }

        if (rootProps.TryGetPropertyValue(ComparisonSeriesArgument, out JsonNode? cmpNode)
            && cmpNode?["items"]?["properties"] is JsonObject cmpProps)
        {
            foreach (var (_, member) in cmpProps)
            {
                if (member is JsonObject definition && definition["description"]?.GetValue<string>() == string.Empty)
                    definition.Remove("description");
            }
        }

        var cmp = rootProps[ComparisonSeriesArgument]!["items"]!["properties"]!.AsObject();
        cmp.Add("color", new JsonObject { ["type"] = "string", ["pattern"] = "^#[0-9A-Fa-f]{6}$" });
        cmp.Add("visible", new JsonObject { ["type"] = "boolean", ["default"] = true });
        foreach (var panel in new[] { "overlays", "oscillators" })
            rootProps[panel]!["items"]!["properties"]!.AsObject().Add("targetSymbol", new JsonObject { ["type"] = "string" });
        rootProps.Add("savedDrawingsTargetSymbol", new JsonObject { ["type"] = "string" });
        return root.ToJsonString();
    }

    public static ParsedChartExtensionOptions ApplyTypedRequest(
        ParsedChartExtensionOptions ext, string? chartType, JsonElement? parameters, bool seriesTypeSupplied,
        bool isUserSettings, bool? volume, bool drawings, int markers, int indicators, bool separate)
    {
        if (chartType is null)
        {
            if (parameters.HasValue)
                throw new ToolException(ToolErrorCodes.InvalidArgument, "parameters requires chartType.", ParametersArgument);
            return ext;
        }

        if (!isUserSettings || seriesTypeSupplied)
            throw new ToolException(ToolErrorCodes.InvalidArgument, "chartType requires UserSettings and cannot be combined with seriesType.", ChartTypeArgument);

        ChartType type;
        ChartTypeParameterOverrides? typedParameters;
        try
        {
            type = ChartTypeRenderContract.ParseType(chartType);
            typedParameters = parameters is { } value ? ChartTypeRenderContract.ParseParameters(type, value) : null;
        }
        catch (ArgumentException ex)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, ex.Message, ex.ParamName == ChartTypeArgument ? ChartTypeArgument : ParametersArgument);
        }

        if ((!ChartTypeCapabilitiesRegistry.Get(type).SupportsIndicators && indicators > 0)
            || (!ChartTypeRenderContract.AllowsVolume(type) && volume == true)
            || (ChartTypeRenderContract.AxisKind(type) != ChartRenderAxisKind.Time && (drawings || markers > 0))
            || (type == ChartType.RelativePerformance && (drawings || markers > 0))
            || (ext.Preset == AiChartPreset.Sparkline && !ChartTypeRenderContract.UsesCloseStyle(type))
            || (!ChartTypeRenderContract.UsesCloseStyle(type) &&
                (ext.Normalization != ChartNormalizationMode.None || ext.Baseline is { Mode: not AiChartBaselineMode.Off }))
            || separate)
            throw new ToolException(ToolErrorCodes.InvalidArgument, "The selected chartType does not support the requested combination.", ChartTypeArgument);

        return ext with
        {
            ChartType = type,
            TypedParameters = typedParameters,
            SeriesType = type switch
            {
                ChartType.Line => AiChartPrimarySeriesType.CloseLine,
                ChartType.Area => AiChartPrimarySeriesType.CloseArea,
                _ => AiChartPrimarySeriesType.Candlestick,
            },
        };
    }

    public static bool ResolveTypedVolume(ParsedChartExtensionOptions ext, bool legacyVolume) =>
        ext.ChartType is not { } type || ChartTypeRenderContract.AllowsVolume(type) ? legacyVolume : false;

    public static Task<ChartAppearanceSnapshot> LoadAppearanceAsync(IReadOnlyChartAppearanceSource source,
        ParsedChartExtensionOptions ext, ChartAppearanceThemeRequest theme, CancellationToken token) =>
        ext.ChartType is { } type ? source.LoadTypedSnapshotAsync(type, theme, token) : source.LoadSnapshotAsync(theme, token);

    public static async Task<ChartTypeSeries?> BuildTypedSeriesAsync(
        ParsedChartExtensionOptions ext, ChartAppearanceSnapshot? appearance,
        IReadOnlyList<CandleData> loaded, int start, int count, string symbol, TimeFrame timeframe,
        DateOnly? endDate, bool completeBarsOnly, CandleWindowLoader loader,
        StockAnalyzer.Core.Services.IResourceBudgetCoordinator? coordinator, CancellationToken token)
    {
        if (ext.ChartType is not { } type) return null;
        if (appearance is null || coordinator is null)
            throw new ToolException(ToolErrorCodes.DataUnavailable, "Typed chart settings or shared resource admission is unavailable.");

        var spec = ChartTypeRenderContract.Resolve(type, ext.TypedParameters, appearance.ChartSettings,
            appearance.Warnings.Contains(FileReadOnlyChartAppearanceSource.WarningChartSettingsMissing));
        ComparisonAlignedData? comparison = null;
        using IDisposable? alignmentLease = type == ChartType.RelativePerformance
            ? AdmitTypedComparison(coordinator, checked(start + count), appearance.ChartSettings.ComparisonTargets.Count, token)
            : null;
        if (type == ChartType.RelativePerformance)
        {
            token.ThrowIfCancellationRequested();
            var source = new CausalComparisonSource(loader, symbol, loaded, start + count, endDate, completeBarsOnly, token);
            comparison = await new StockAnalyzer.Core.Services.ComparisonDataAligner(source)
                .AlignAsync(symbol, appearance.ChartSettings.ComparisonTargets, timeframe, start + count, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }

        return ChartTypeSeriesBuilder.Build(spec, loaded, start, count, coordinator, token, comparison);
    }

    internal static IDisposable AdmitTypedComparison(StockAnalyzer.Core.Services.IResourceBudgetCoordinator budget,
        int causalCount, int targetCount, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int seriesCount = 1 + Math.Min(targetCount, StockAnalyzer.Core.Models.Watchlist.WatchlistConstants.MaxRelativePerformanceTargets);
        long candleBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<CandleData>();
        long alignedBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<CandleData?>();
        // Bound the primary/secondary bounded fetch window, assembly and re-dated copies,
        // index/hash-table storage and one aligned nullable matrix. Counts remain the existing
        // comparison/loader limits; byte reservation is process-wide, before any conversion.
        long slotBytes = checked(6 * candleBytes + 2 * alignedBytes + 2L * sizeof(long) + 4L * IntPtr.Size);
        long reservationBytes = checked((long)causalCount * seriesCount * slotBytes);
        if (!budget.TryAcquire(reservationBytes, out IDisposable? lease) || lease is null)
            throw new AiChartRenderException(ChartTypeSeriesBuilder.LimitExceededCode,
                "Shared working-memory budget refused comparison alignment.");
        return lease;
    }

    private sealed class CausalComparisonSource(
        CandleWindowLoader loader, string primary, IReadOnlyList<CandleData> data,
        int causalCount, DateOnly? endDate, bool completeBarsOnly, CancellationToken token)
        : StockAnalyzer.Core.Services.IDataService
    {
        public async Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            token.ThrowIfCancellationRequested();
            if (string.Equals(symbol, primary, StringComparison.OrdinalIgnoreCase))
                return new ComparisonSourcePrefix(data, causalCount);
            CandleRangeWindowResult result = await loader.LoadInRangeAsync(symbol, timeFrame, null,
                endDate ?? DateOnly.FromDateTime(data[causalCount - 1].Timestamp), count, count, count,
                explicitLookback: false, completeBarsOnly: completeBarsOnly, cancellationToken: token).ConfigureAwait(false);
            return result.LoadedBars;
        }
    }

    private sealed class ComparisonSourcePrefix(IReadOnlyList<CandleData> source, int count) : IReadOnlyList<CandleData>
    {
        public int Count => count;
        public CandleData this[int index] => (uint)index < (uint)count ? source[index] : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<CandleData> GetEnumerator()
        {
            for (int i = 0; i < count; i++) yield return source[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static void WriteTypedSeries(Utf8JsonWriter writer, ChartImageSeriesMetadata typed, bool includeCoordinates = true)
    {
        writer.WriteString("axisKind", typed.AxisKind.ToString());
        writer.WriteNumber("sourceBarCount", typed.SourceBarCount);
        writer.WriteNumber("elementCount", typed.ElementCount);
        writer.WriteNumber("visibleStart", typed.VisibleStart);
        writer.WriteNumber("visibleCount", typed.VisibleCount);
        if (typed.EffectiveSize is { } size) writer.WriteNumber("effectiveSize", size);
        if (typed.XMin is { } min && typed.XMax is { } max)
        {
            writer.WriteNumber("xDomainMin", min);
            writer.WriteNumber("xDomainMax", max);
        }
        writer.WritePropertyName("effectiveParameters");
        JsonSerializer.Serialize(writer, typed.EffectiveParameters, TypedResultJson);
        writer.WriteStartArray("sourceMap");
        foreach (var entry in typed.Sources)
        {
            writer.WriteStartObject();
            writer.WriteNumber("sourceIndex", entry.SourceIndex);
            if (entry.ColumnIndex is { } column) writer.WriteNumber("columnIndex", column);
            if (entry.XValue is { } x) writer.WriteNumber("xValue", x);
            if (entry.YValue is { } y) writer.WriteNumber("yValue", y);
            if (includeCoordinates && entry.XPx is { } xPx && entry.YPx is { } yPx)
            {
                writer.WriteNumber("xPx", xPx);
                writer.WriteNumber("yPx", yPx);
            }
            writer.WriteString("sourceDate", ToolJson.FormatDate(entry.SourceDate));
            if (entry.OriginalRangeStart is { } rangeStart && entry.OriginalRangeLength is { } rangeLength)
            {
                writer.WriteNumber("originalRangeStart", rangeStart);
                writer.WriteNumber("originalRangeLength", rangeLength);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static readonly JsonSerializerOptions TypedResultJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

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

    public static readonly string[] IchimokuDrawnSeries = AiChartSeriesSelector.IchimokuDrawnSeries;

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

    public static ChartBackgroundSpec? ParseChartBackground(string? backgroundRaw, bool isUserSettings)
    {
        if (backgroundRaw is null)
        {
            return null;
        }

        if (!ChartBackgroundSpec.TryParse(backgroundRaw, out ChartBackgroundSpec spec))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unsupported '{BackgroundArgument}' value.",
                BackgroundArgument,
                isUserSettings
                    ? $"Use '{BackgroundWhite}', '{BackgroundLightGray}', '{BackgroundTransparent}', or an opaque 6-digit hex color '#RRGGBB'."
                    : $"Use '{BackgroundWhite}' or '{BackgroundLightGray}'.");
        }

        if (!isUserSettings && spec.IsTransparent)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{BackgroundArgument}' '{BackgroundTransparent}' is not supported when '{StyleArgument}' is '{AiChartImageStyle.Name}'.",
                BackgroundArgument,
                $"Set '{StyleArgument}' to '{ChartRenderProfile.UserSettingsStyleName}', or use '{BackgroundWhite}' or '{BackgroundLightGray}'.");
        }

        if (!isUserSettings && spec.IsCustomOpaqueHex)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{BackgroundArgument}' custom hex color '{spec.UppercaseHex}' is only supported when '{StyleArgument}' is '{ChartRenderProfile.UserSettingsStyleName}'.",
                BackgroundArgument,
                $"Set '{StyleArgument}' to '{ChartRenderProfile.UserSettingsStyleName}', or use '{BackgroundWhite}' or '{BackgroundLightGray}'.");
        }

        return spec;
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

        // White/LightGray remain mutually exclusive with themeMode for backward compatibility;
        // Transparent and #RRGGBB allow explicit themeMode (Current/Dark/Light; omitted -> Current).
        bool isNamedOpaque = backgroundRaw is not null
            && (string.Equals(backgroundRaw, BackgroundWhite, StringComparison.Ordinal)
                || string.Equals(backgroundRaw, BackgroundLightGray, StringComparison.Ordinal));

        if (isNamedOpaque && themeModeRaw is not null)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{BackgroundArgument}' and '{ThemeModeArgument}' are mutually exclusive when '{StyleArgument}' is '{ChartRenderProfile.UserSettingsStyleName}' (use '{BackgroundTransparent}' or '#RRGGBB' with '{ThemeModeArgument}').",
                ThemeModeArgument,
                $"Provide either '{ThemeModeArgument}' or '{BackgroundWhite}'/'{BackgroundLightGray}', or combine '{ThemeModeArgument}' with '#RRGGBB' or '{BackgroundTransparent}'.");
        }

        ChartAppearanceThemeRequest themeRequest = themeModeRaw switch
        {
            null when isNamedOpaque => ChartAppearanceThemeRequest.Light,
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
        bool isBatchExport = false,
        ChartBackgroundSpec? explicitBackgroundSpec = null,
        bool hasComparisonSeries = false)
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

        ParsedChartExtensionOptions ext = ValidateAndNormalizeExtensionOptions(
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
            isBatchExport,
            explicitBackgroundSpec,
            hasComparisonSeries);
        string? chartType = null;
        if (ToolArgs.HasNonNullProperty(arguments, ChartTypeArgument, out JsonElement typeValue))
        {
            if (typeValue.ValueKind != JsonValueKind.String)
                throw new ToolException(ToolErrorCodes.InvalidArgument, "chartType must be a string.", ChartTypeArgument);
            chartType = typeValue.GetString();
        }
        JsonElement? parameters = arguments.TryGetProperty(ParametersArgument, out var typed) ? typed : null;
        return ApplyTypedRequest(ext, chartType, parameters, arguments.TryGetProperty(SeriesTypeArgument, out _),
            isUserSettings, explicitIncludeVolume, includeSavedDrawings, markerCount,
            overlayCount + oscillatorCount, exportIndicatorsSeparately);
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
        bool isBatchExport,
        ChartBackgroundSpec? explicitBackgroundSpec = null,
        bool hasComparisonSeries = false)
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

            if (explicitBackground == AiChartBackground.Transparent || explicitBackgroundSpec?.IsCustomOpaqueHex == true)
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

        if (seriesType == AiChartPrimarySeriesType.Candlestick)
        {
            if (normalization != ChartNormalizationMode.None && !hasComparisonSeries)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{NormalizeArgument}' is only supported for CloseLine and CloseArea series types (not Candlestick).",
                    NormalizeArgument,
                    $"Set '{SeriesTypeArgument}' to 'CloseLine' or 'CloseArea', or omit '{NormalizeArgument}'.");
            }

            if (effectiveBaseline is not null && effectiveBaseline.Mode != AiChartBaselineMode.Off)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{BaselineArgument}' is only supported for CloseLine and CloseArea series types (not Candlestick).",
                    BaselineArgument,
                    $"Set '{SeriesTypeArgument}' to 'CloseLine' or 'CloseArea', or omit '{BaselineArgument}'.");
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
            ExplicitBackground: explicitBackground,
            ExplicitBackgroundSpec: explicitBackgroundSpec);
    }

    /// <summary>
    /// Resolves effective <see cref="ChartBackgroundSpec"/> applying precedence:
    /// runtime argument &gt; GlobalChartSettings.ExportExtension (UserSettings only) &gt; default.
    /// </summary>
    public static ChartBackgroundSpec ResolveEffectiveBackgroundSpec(
        bool isUserSettings,
        ChartBackgroundSpec? explicitBackgroundSpec,
        ChartAppearanceSnapshot? snapshot)
        => ChartBackgroundSpec.ResolveEffective(isUserSettings, explicitBackgroundSpec, snapshot?.ChartSettings);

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
        => AiChartLayoutOptions.BuildResolved(
            ext.Preset,
            ext.SeriesType,
            ext.Normalization,
            ext.MinBarsToRender,
            ext.Baseline,
            ext.ExplicitBaseline,
            ext.Minimal,
            ext.YAxisScaleMode,
            ext.CompactVerticalPaddingPercent,
            ext.HasNonLegacyExtension,
            isUserSettings,
            isCompact,
            isUserSettings ? snapshot?.ChartSettings.ExportExtension : null,
            limits.DefaultBaselineAboveColor,
            limits.DefaultBaselineBelowColor,
            limits.DefaultBaselineLineColor,
            limits.CompactVerticalPaddingPercent,
            limits.MinLineBarSpacingPx,
            limits.MinCompactImageWidthPx,
            limits.MinCompactImageHeightPx,
            limits.CompactChartMaxPixels,
            requestedBarCount,
            effectiveIncludeHeader,
            seriesTypeOverride,
            yAxisScaleModeOverride);

    /// <summary>Maps Core <see cref="AiChartRenderException"/> codes to the closed MCP <see cref="ToolErrorCodes"/> set (spec section 5.6).</summary>
    public static ToolException MapRenderException(AiChartRenderException ex)
    {
        string code = ex.ErrorCode switch
        {
            ChartTypeSeriesBuilder.LimitExceededCode => ToolErrorCodes.LimitExceeded,
            ComparisonRenderContract.NoComparableSeriesCode => ToolErrorCodes.NoComparableSeries,
            ComparisonRenderContract.IncompatibleAxisCode => ToolErrorCodes.IncompatibleAxisKind,
            AiChartRenderException.InsufficientBarsCode => ToolErrorCodes.InsufficientMarketData,
            AiChartRenderException.InvalidBaseValueCode => ToolErrorCodes.InsufficientMarketData,
            AiChartRenderException.IndicatorAllNullCode => ToolErrorCodes.InsufficientMarketData,
            AiChartRenderException.UnsupportedIndicatorCode => ToolErrorCodes.InvalidArgument,
            _ => ToolErrorCodes.InvalidArgument,
        };

        return new ToolException(code, ex.Message);
    }

    /// <summary>Maps domain validation exceptions thrown by Core renderers to <see cref="ToolErrorCodes.InvalidArgument"/>.</summary>
    public static ToolException MapRenderArgumentException(Exception ex)
        => new(ToolErrorCodes.InvalidArgument, ex.Message);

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

    public static IReadOnlyList<KeyValuePair<string, string>> ExtractStyleHashParameters(JsonElement item)
    {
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
        AppendLogicalInput(parameters, item, "targetSymbol");
        return parameters;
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
        int defaultLookbackBars = McpLimits.DefaultMaxCandlesPerRequest,
        ChartBackgroundSpec? effectiveBackgroundSpec = null,
        ChartImageSeriesMetadata? typedSeries = null,
        string? comparisonSeriesKey = null,
        string? horizontalLinesKey = null,
        bool overlayVolumeMA = false)
    {
        var resolved = new (string Id, string Type, string Panel, IReadOnlyList<KeyValuePair<string, string>> Parameters, IReadOnlyList<string> SeriesNames)[drawnIndicators.Count];
        for (int i = 0; i < drawnIndicators.Count; i++)
        {
            (string id, string type, string panel, JsonElement item, IReadOnlyList<string> seriesNames) = drawnIndicators[i];
            resolved[i] = (id, type, panel, ExtractStyleHashParameters(item), seriesNames);
        }

        return ChartStyleHashBuilder.ComputeFromResolved(
            snapshot,
            palette,
            includeHeader,
            includeVolume,
            includeHistogram,
            includeSavedDrawings,
            width,
            height,
            barCount,
            resolved,
            legend,
            startDate,
            endDate,
            completeBarsOnly,
            layoutOptions,
            effectiveBackground,
            standaloneIndicatorId,
            styleName,
            themeModeOverride,
            lookbackBars,
            defaultLookbackBars,
            effectiveBackgroundSpec,
            typedSeries,
            comparisonSeriesKey,
            horizontalLinesKey,
            overlayVolumeMA);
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

    public const string OverlayVolumeMAArgument = "overlayVolumeMA";

    public static bool ParseOverlayVolumeMA(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(OverlayVolumeMAArgument, out JsonElement value))
        {
            return false;
        }

        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{OverlayVolumeMAArgument}' must be a JSON boolean.",
                OverlayVolumeMAArgument);
        }

        return value.GetBoolean();
    }

    public static void ValidateOverlayVolumeMA(
        bool includeVolume,
        bool hasComparisonSeries,
        ParsedChartExtensionOptions ext,
        bool exportIndicatorsSeparately,
        int overlayCount,
        IReadOnlyList<JsonElement> oscillatorItems,
        IReadOnlyList<RequestedIndicator> requests)
    {
        if (!AiChartVolumeLinePolicy.TryValidateOverlayCompatibility(
                includeVolume,
                hasComparisonSeries,
                ext.Preset,
                exportIndicatorsSeparately,
                ext.ChartType,
                ext.SeriesType,
                out string? compatibilityError))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, compatibilityError!, OverlayVolumeMAArgument);
        }

        if (!AiChartVolumeLinePolicy.TryValidateOverlayOscillators(
                0,
                oscillatorItems.Count,
                i => AiChartVolumeLinePolicy.IsVolumeMovingAverage(requests[overlayCount + i].Entry.Type),
                i => HasDisallowedVolumeMAOverride(oscillatorItems[i]),
                out string? oscillatorError))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, oscillatorError!, OverlayVolumeMAArgument);
        }
    }

    public static bool HasDisallowedVolumeMAOverride(JsonElement item)
        => ToolArgs.HasNonNullProperty(item, "priceSource", out _)
           || ToolArgs.HasNonNullProperty(item, "sourceIndicatorId", out _)
           || ToolArgs.HasNonNullProperty(item, "sourceOutputSeriesName", out _)
           || ToolArgs.HasNonNullProperty(item, "dynamicPeriodIndicatorId", out _)
           || ToolArgs.HasNonNullProperty(item, "dynamicPeriodOutputSeriesName", out _)
           || ToolArgs.HasNonNullProperty(item, "targetSymbol", out _);

    public static int CountPhysicalOscillators(
        IReadOnlyList<RequestedIndicator> requests,
        int overlayCount,
        bool overlayVolumeMA)
        => AiChartVolumeLinePolicy.CountPhysicalOscillators(
            requests,
            overlayCount,
            overlayVolumeMA,
            static _ => false,
            static r => r.Entry.Type);

    public const string HorizontalLinesArgument = "horizontalLines";

    private static readonly string[] HorizontalLineStyleNames = ["Solid", "Dashed", "Dotted"];
    private static readonly string[] HorizontalLineOutOfRangeNames = ["Hide", "PinToEdge", "ExpandRange"];

    public static ToolSchema BuildHorizontalLinesItemSchema()
        => ToolSchema.Object()
            .Number("price", "Price level of the horizontal line.", required: true)
            .String("label", "Optional line label (max 64 chars).")
            .String("lineStyle", "Line pattern.", allowedValues: HorizontalLineStyleNames)
            .String("color", "Optional hex color (#RRGGBB or #AARRGGBB).")
            .String("outOfRange", "Behavior outside the price axis bounds.", allowedValues: HorizontalLineOutOfRangeNames);

    public static IReadOnlyList<AiChartHorizontalLine>? ParseHorizontalLinesInput(JsonElement arguments, int maxItems)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, HorizontalLinesArgument, out JsonElement list))
        {
            return null;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{HorizontalLinesArgument}' must be an array of objects.",
                HorizontalLinesArgument);
        }

        int count = list.GetArrayLength();
        if (count == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{HorizontalLinesArgument}' must contain at least 1 entry.",
                HorizontalLinesArgument);
        }

        if (count > maxItems)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {maxItems} entries in '{HorizontalLinesArgument}'.",
                HorizontalLinesArgument,
                hint: $"Reduce '{HorizontalLinesArgument}' to at most {maxItems} entries.");
        }

        var items = new List<AiChartHorizontalLine>(count);
        for (int i = 0; i < count; i++)
        {
            JsonElement item = list[i];
            string itemPath = $"{HorizontalLinesArgument}[{i}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{itemPath}' must be an object.",
                    itemPath);
            }

            foreach (JsonProperty prop in item.EnumerateObject())
            {
                if (prop.Name is not ("price" or "label" or "lineStyle" or "color" or "outOfRange"))
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Unknown property '{prop.Name}' in '{itemPath}'.",
                        $"{itemPath}.{prop.Name}");
                }
            }

            if (!item.TryGetProperty("price", out JsonElement priceEl) || priceEl.ValueKind != JsonValueKind.Number)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{itemPath}.price' is required and must be a finite number.",
                    $"{itemPath}.price");
            }

            if (!priceEl.TryGetDecimal(out decimal price))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{itemPath}.price' must be a valid decimal number.",
                    $"{itemPath}.price");
            }

            string? label = null;
            if (item.TryGetProperty("label", out JsonElement labelEl) && labelEl.ValueKind != JsonValueKind.Null)
            {
                if (labelEl.ValueKind != JsonValueKind.String)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{itemPath}.label' must be a string.",
                        $"{itemPath}.label");
                }

                label = labelEl.GetString();
            }

            var lineStyle = AiChartHorizontalLineStyle.Dashed;
            if (item.TryGetProperty("lineStyle", out JsonElement styleEl) && styleEl.ValueKind != JsonValueKind.Null)
            {
                if (styleEl.ValueKind != JsonValueKind.String)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{itemPath}.lineStyle' must be a string.",
                        $"{itemPath}.lineStyle");
                }

                lineStyle = styleEl.GetString() switch
                {
                    "Solid" => AiChartHorizontalLineStyle.Solid,
                    "Dashed" => AiChartHorizontalLineStyle.Dashed,
                    "Dotted" => AiChartHorizontalLineStyle.Dotted,
                    _ => throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Invalid '{itemPath}.lineStyle'. Allowed: Solid, Dashed, Dotted.",
                        $"{itemPath}.lineStyle")
                };
            }

            string? colorHex = null;
            if (item.TryGetProperty("color", out JsonElement colorEl) && colorEl.ValueKind != JsonValueKind.Null)
            {
                if (colorEl.ValueKind != JsonValueKind.String)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{itemPath}.color' must be a hex color string.",
                        $"{itemPath}.color");
                }

                colorHex = ValidateHexColor(colorEl.GetString(), $"{itemPath}.color");
            }

            var outOfRange = AiChartHorizontalLineOutOfRangeMode.Hide;
            if (item.TryGetProperty("outOfRange", out JsonElement oorEl) && oorEl.ValueKind != JsonValueKind.Null)
            {
                if (oorEl.ValueKind != JsonValueKind.String)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{itemPath}.outOfRange' must be a string.",
                        $"{itemPath}.outOfRange");
                }

                outOfRange = oorEl.GetString() switch
                {
                    "Hide" => AiChartHorizontalLineOutOfRangeMode.Hide,
                    "PinToEdge" => AiChartHorizontalLineOutOfRangeMode.PinToEdge,
                    "ExpandRange" => AiChartHorizontalLineOutOfRangeMode.ExpandRange,
                    _ => throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Invalid '{itemPath}.outOfRange'. Allowed: Hide, PinToEdge, ExpandRange.",
                        $"{itemPath}.outOfRange")
                };
            }

            var candidate = new AiChartHorizontalLine(price, label, lineStyle, colorHex, outOfRange);
            if (!AiChartHorizontalLineValidator.ValidateLine(
                    candidate,
                    i,
                    PriceScaleType.Linear,
                    hasManualBounds: false,
                    out string? domainError,
                    out string? errorSubParam))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    domainError!,
                    errorSubParam is null ? itemPath : $"{itemPath}.{errorSubParam}");
            }

            items.Add(candidate);
        }

        return items;
    }

    public static void ValidateHorizontalLinesCompatibility(
        IReadOnlyList<AiChartHorizontalLine>? horizontalLines,
        bool hasComparisonSeries,
        ParsedChartExtensionOptions ext)
    {
        if (horizontalLines is null || horizontalLines.Count == 0)
        {
            return;
        }

        if (!AiChartHorizontalLineValidator.ValidateCompatibility(
                hasComparisonSeries,
                ext.SeriesType,
                ext.Normalization,
                ext.ChartType,
                PriceScaleType.Linear,
                hasRawPercent: false,
                out string? errorMessage))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                errorMessage!,
                HorizontalLinesArgument);
        }
    }

    public const string BarsArgument = "bars";

    public static ToolSchema BuildBarsItemSchema()
        => ToolSchema.Object()
            .String("date", "Bar date (yyyy-MM-dd).", required: true)
            .Number("open", "Open price.", required: true)
            .Number("high", "High price.", required: true)
            .Number("low", "Low price.", required: true)
            .Number("close", "Close price.", required: true)
            .Number("volume", "Volume (>= 0, default 0).");

    public static IReadOnlyList<CandleData>? ParseInlineBarsInput(JsonElement arguments, int maxBars)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, BarsArgument, out JsonElement list))
        {
            return null;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{BarsArgument}' must be an array of bar objects.",
                BarsArgument);
        }

        int count = list.GetArrayLength();
        if (count == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{BarsArgument}' must contain at least 1 bar.",
                BarsArgument);
        }

        if (count > maxBars)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {maxBars} entries in '{BarsArgument}'.",
                BarsArgument,
                hint: $"Reduce '{BarsArgument}' to at most {maxBars} bars.");
        }

        var bars = new List<CandleData>(count);
        DateOnly? previousDate = null;
        for (int i = 0; i < count; i++)
        {
            JsonElement item = list[i];
            string itemPath = $"{BarsArgument}[{i}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{itemPath}' must be an object.",
                    itemPath);
            }

            foreach (JsonProperty prop in item.EnumerateObject())
            {
                if (prop.Name is not ("date" or "open" or "high" or "low" or "close" or "volume"))
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Unknown property '{prop.Name}' in '{itemPath}'.",
                        $"{itemPath}.{prop.Name}");
                }
            }

            if (!item.TryGetProperty("date", out JsonElement dateEl) || dateEl.ValueKind != JsonValueKind.String)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{itemPath}.date' is required and must be a '{ToolJson.DateFormat}' date string.",
                    $"{itemPath}.date");
            }

            string? dateText = dateEl.GetString();
            if (!DateOnly.TryParseExact(dateText, ToolJson.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly barDate))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{itemPath}.date' must be a valid '{ToolJson.DateFormat}' date.",
                    $"{itemPath}.date");
            }

            if (previousDate.HasValue && barDate <= previousDate.Value)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{itemPath}.date' ({dateText}) must be strictly ascending after '{previousDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)}'.",
                    $"{itemPath}.date");
            }

            previousDate = barDate;

            decimal open = ParseBarPrice(item, "open", itemPath);
            decimal high = ParseBarPrice(item, "high", itemPath);
            decimal low = ParseBarPrice(item, "low", itemPath);
            decimal close = ParseBarPrice(item, "close", itemPath);
            if (high < open || high < close || low > open || low > close || high < low)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{itemPath}' violates OHLC invariants (high >= max(open, close) and low <= min(open, close)).",
                    itemPath);
            }

            long volume = 0L;
            if (item.TryGetProperty("volume", out JsonElement volEl) && volEl.ValueKind != JsonValueKind.Null)
            {
                if (volEl.ValueKind != JsonValueKind.Number)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{itemPath}.volume' must be a non-negative number.",
                        $"{itemPath}.volume");
                }

                if (volEl.TryGetInt64(out long intVol))
                {
                    if (intVol < 0)
                    {
                        throw new ToolException(
                            ToolErrorCodes.InvalidArgument,
                            $"'{itemPath}.volume' must be >= 0.",
                            $"{itemPath}.volume");
                    }

                    volume = intVol;
                }
                else if (volEl.TryGetDecimal(out decimal decVol)
                    && decVol >= 0m
                    && decVol <= long.MaxValue
                    && decimal.Truncate(decVol) == decVol)
                {
                    volume = (long)decVol;
                }
                else
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{itemPath}.volume' must be a finite non-negative integer value.",
                        $"{itemPath}.volume");
                }
            }

            bars.Add(new CandleData(barDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), open, high, low, close, volume));
        }

        return bars;
    }

    private static decimal ParseBarPrice(JsonElement item, string fieldName, string itemPath)
    {
        string path = $"{itemPath}.{fieldName}";
        if (!item.TryGetProperty(fieldName, out JsonElement el) || el.ValueKind != JsonValueKind.Number)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{path}' is required and must be a finite number.",
                path);
        }

        if (!el.TryGetDecimal(out decimal value) || !BaselineCrossingMath.IsWithinBaselineRange(value))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{path}' must be within +/-{BaselineCrossingMath.MaxAbsBaselineValue}.",
                path);
        }

        return value;
    }

    public const string ComparisonSeriesArgument = "comparisonSeries";

    internal sealed record ComparisonSeriesRawItem(string RawSymbol, ChartType ChartType, string? Color = null, bool Visible = true);

    internal sealed record ComparisonSeriesResolvedItem(
        string RawSymbol,
        string CanonicalSymbol,
        ChartType ChartType,
        ResolvedChartRenderSpec ChartSpec,
        bool IsRegistered,
        string? Color = null,
        bool Visible = true);

    internal sealed record PreparedComparisonBundle(
        PreparedNormalizedComparison Comparison,
        IReadOnlyList<ComparisonSeriesResolvedItem> Items,
        string StyleKey,
        IReadOnlyList<string> Warnings) : IDisposable
    {
        public void Dispose() => Comparison.Dispose();
    }

    public static ToolSchema BuildComparisonSeriesItemSchema()
        => ToolSchema.Object()
            .String("symbol", string.Empty, required: true)
            .String(ChartTypeArgument, string.Empty);

    public static IReadOnlyList<ComparisonSeriesRawItem>? ParseComparisonSeriesInput(
        JsonElement arguments,
        int maxItems,
        bool isUserSettings)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, ComparisonSeriesArgument, out JsonElement list))
        {
            return null;
        }

        if (!isUserSettings)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{ComparisonSeriesArgument}' requires '{StyleArgument}' '{ChartRenderProfile.UserSettingsStyleName}'.",
                StyleArgument,
                $"Set '{StyleArgument}' to '{ChartRenderProfile.UserSettingsStyleName}'.");
        }

        return ParseComparisonSeriesArray(list, maxItems);
    }

    public static IReadOnlyList<ComparisonSeriesRawItem> ParseComparisonSeriesArray(JsonElement list, int maxItems)
    {
        if (list.ValueKind != JsonValueKind.Array)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{ComparisonSeriesArgument}' must be an array of objects.",
                ComparisonSeriesArgument);
        }

        int count = list.GetArrayLength();
        if (count == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{ComparisonSeriesArgument}' must contain at least 1 entry.",
                ComparisonSeriesArgument);
        }

        if (count > maxItems)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {maxItems} entries in '{ComparisonSeriesArgument}'.",
                ComparisonSeriesArgument,
                $"Send {maxItems} or fewer.");
        }

        var items = new List<ComparisonSeriesRawItem>(count);
        for (int i = 0; i < count; i++)
        {
            JsonElement item = list[i];
            string itemPath = $"{ComparisonSeriesArgument}[{i}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{itemPath}' must be an object with 'symbol' and optional '{ChartTypeArgument}'.",
                    itemPath);
            }

            foreach (JsonProperty prop in item.EnumerateObject())
            {
                if (!string.Equals(prop.Name, "symbol", StringComparison.Ordinal)
                    && !string.Equals(prop.Name, ChartTypeArgument, StringComparison.Ordinal)
                    && prop.Name is not ("color" or "visible"))
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Unknown property '{prop.Name}' on '{itemPath}'.",
                        $"{itemPath}.{prop.Name}");
                }
            }

            string symbolPath = $"{itemPath}.symbol";
            if (!item.TryGetProperty("symbol", out JsonElement symEl) || symEl.ValueKind != JsonValueKind.String)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{symbolPath}' is required and must be a string.",
                    symbolPath);
            }

            string? rawSymbol = symEl.GetString();
            if (string.IsNullOrWhiteSpace(rawSymbol))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{symbolPath}' cannot be empty or whitespace.",
                    symbolPath);
            }

            ChartType chartType = ChartType.Candlestick;
            if (ToolArgs.HasNonNullProperty(item, ChartTypeArgument, out JsonElement typeEl))
            {
                string typePath = $"{itemPath}.{ChartTypeArgument}";
                if (typeEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(typeEl.GetString()))
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"'{typePath}' must be a valid ChartType string.",
                        typePath);
                }

                try
                {
                    chartType = ChartTypeRenderContract.ParseType(typeEl.GetString()!);
                }
                catch (ArgumentException ex)
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, ex.Message, typePath);
                }
            }

            string? color = null;
            if (item.TryGetProperty("color", out JsonElement colorNode))
            {
                if (colorNode.ValueKind != JsonValueKind.String || !ChartBackgroundSpec.TryParse(colorNode.GetString(), out var spec) || !spec.IsCustomOpaqueHex)
                    throw new ToolException(ToolErrorCodes.InvalidArgument, "Comparison member color must be #RRGGBB.", $"{itemPath}.color");
                color = spec.UppercaseHex;
            }
            bool visible = true;
            if (item.TryGetProperty("visible", out JsonElement visibility))
            {
                if (visibility.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new ToolException(ToolErrorCodes.InvalidArgument, "Comparison member visibility must be a boolean.", $"{itemPath}.visible");
                visible = visibility.GetBoolean();
            }
            items.Add(new ComparisonSeriesRawItem(rawSymbol, chartType, color, visible));
        }

        return items;
    }

    public static ChartNormalizationMode ResolveComparisonNormalization(ParsedChartExtensionOptions ext)
    {
        if (!ext.ExplicitNormalization)
        {
            return ChartNormalizationMode.Index100;
        }

        if (ext.Normalization is ChartNormalizationMode.Index100 or ChartNormalizationMode.PercentChange)
        {
            return ext.Normalization;
        }

        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"'{ComparisonSeriesArgument}' only supports '{NormalizeArgument}' values 'Index100' or 'PercentChange'.",
            NormalizeArgument);
    }

    public static string BuildComparisonSeriesStyleKey(
        IReadOnlyList<ComparisonSeriesResolvedItem> items,
        ChartNormalizationMode normalization)
    {
        var pairs = new (string CanonicalSymbol, ChartType ChartType)[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            pairs[i] = (items[i].CanonicalSymbol, items[i].ChartType);
        }

        return ComparisonMemberProjection.StyleKey(ChartStyleHashBuilder.BuildComparisonSeriesStyleKey(pairs, normalization),
            items.Select(m => (m.Color, m.Visible)));
    }

    public static async Task<IReadOnlyList<ComparisonSeriesResolvedItem>> ResolveComparisonSeriesAsync(
        IReadOnlyList<ComparisonSeriesRawItem> rawItems,
        SymbolResolver symbols,
        bool allowUnregistered,
        GlobalChartSettings chartSettings,
        bool isSettingsMissing,
        CancellationToken cancellationToken)
    {
        var resolvedList = new List<ComparisonSeriesResolvedItem>(rawItems.Count);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < rawItems.Count; i++)
        {
            ComparisonSeriesRawItem raw = rawItems[i];
            string symbolPath = $"{ComparisonSeriesArgument}[{i}].symbol";
            _ = SymbolResolver.ValidateShapePreservingAmbiguous(raw.RawSymbol, symbolPath);
            ResolvedSymbol resolved = await symbols.ResolveAsync(raw.RawSymbol, symbolPath, allowUnregistered, cancellationToken).ConfigureAwait(false);
            if (seen.TryGetValue(resolved.Symbol, out int firstIndex))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Duplicate canonical symbol '{resolved.Symbol}' at '{symbolPath}' (already present at index {firstIndex}).",
                    symbolPath);
            }

            seen[resolved.Symbol] = i;
            ResolvedChartRenderSpec chartSpec = ChartTypeRenderContract.Resolve(raw.ChartType, null, chartSettings, isSettingsMissing);
            resolvedList.Add(new ComparisonSeriesResolvedItem(raw.RawSymbol, resolved.Symbol, raw.ChartType, chartSpec, resolved.IsRegistered, raw.Color, raw.Visible));
        }

        return resolvedList;
    }

    public static async Task<PreparedComparisonBundle> PrepareComparisonBundleAsync(
        IReadOnlyList<ComparisonSeriesResolvedItem> items,
        TimeFrame timeFrame,
        DateOnly? startDate,
        DateOnly? endDate,
        int? requestedBarCount,
        int loadCount,
        int effectiveMaxBars,
        bool completeBarsOnly,
        ChartNormalizationMode normalization,
        IReadOnlyStockAnalyzerGateway gateway,
        CandleWindowLoader loader,
        IResourceBudgetCoordinator coordinator,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var offListSymbols = items.Where(item => !item.IsRegistered).Select(item => item.CanonicalSymbol).ToArray();
        if (offListSymbols.Length > 0)
        {
            warnings.Add(SymbolResolver.OffListWarning(offListSymbols));
        }

        var rawMemberBars = new ImmutableArray<ComparisonObservation>[items.Count];
        var currencies = new string[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            ComparisonSeriesResolvedItem item = items[i];
            IReadOnlyList<CandleData> bars = await LoadComparisonMemberCandlesAsync(
                item.CanonicalSymbol,
                timeFrame,
                endDate,
                loadCount,
                completeBarsOnly,
                gateway,
                loader,
                cancellationToken).ConfigureAwait(false);

            var obsBuilder = ImmutableArray.CreateBuilder<ComparisonObservation>(bars.Count);
            for (int b = 0; b < bars.Count; b++)
            {
                CandleData candle = bars[b];
                obsBuilder.Add(new ComparisonObservation(DateOnly.FromDateTime(candle.Timestamp), candle));
            }

            rawMemberBars[i] = obsBuilder.MoveToImmutable();

            TickerMetadata? metadata = null;
            try
            {
                metadata = await gateway.GetStoredTickerMetadataAsync(item.CanonicalSymbol, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException)
            {
                // Native currency display degrades safely when ticker metadata is temporarily unreadable.
            }

            currencies[i] = metadata?.Currency?.Trim() ?? string.Empty;
        }

        DateOnly? effectiveWindowStart = startDate;
        DateOnly? effectiveWindowEnd = endDate;
        if (!effectiveWindowStart.HasValue && requestedBarCount is { } count)
        {
            ImmutableArray<ComparisonObservation> primaryObs = rawMemberBars[0];
            if (primaryObs.Length > 0)
            {
                int skip = Math.Max(0, primaryObs.Length - count);
                effectiveWindowStart = primaryObs[skip].SessionDate;
            }
            else
            {
                var unionDates = new SortedSet<DateOnly>();
                for (int i = 0; i < rawMemberBars.Length; i++)
                {
                    for (int j = 0; j < rawMemberBars[i].Length; j++)
                    {
                        unionDates.Add(rawMemberBars[i][j].SessionDate);
                    }
                }

                if (unionDates.Count > 0)
                {
                    int skip = Math.Max(0, unionDates.Count - count);
                    effectiveWindowStart = unionDates.Skip(skip).First();
                }
            }
        }

        // Clamp windowStart forward only if the multi-market union exceeds effectiveMaxBars when startDate was inferred from barCount.
        if (!startDate.HasValue && effectiveWindowStart.HasValue)
        {
            var unionWindow = new SortedSet<DateOnly>();
            for (int i = 0; i < rawMemberBars.Length; i++)
            {
                for (int j = 0; j < rawMemberBars[i].Length; j++)
                {
                    DateOnly d = rawMemberBars[i][j].SessionDate;
                    if (d >= effectiveWindowStart.Value && (!effectiveWindowEnd.HasValue || d <= effectiveWindowEnd.Value))
                    {
                        unionWindow.Add(d);
                    }
                }
            }

            if (unionWindow.Count > effectiveMaxBars)
            {
                effectiveWindowStart = unionWindow.Skip(unionWindow.Count - effectiveMaxBars).First();
            }
        }

        var sources = ImmutableArray.CreateBuilder<ComparisonRenderSource>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            sources.Add(new ComparisonRenderSource(
                items[i].CanonicalSymbol,
                items[i].ChartSpec,
                currencies[i],
                rawMemberBars[i], items[i].Color, items[i].Visible));
        }

        PreparedNormalizedComparison prepared = ComparisonRenderContract.Prepare(
            sources.MoveToImmutable(),
            effectiveWindowStart,
            effectiveWindowEnd,
            coordinator,
            normalization,
            cancellationToken);

        return new PreparedComparisonBundle(
            prepared,
            items,
            BuildComparisonSeriesStyleKey(items, normalization),
            warnings);
    }

    private static async Task<IReadOnlyList<CandleData>> LoadComparisonMemberCandlesAsync(
        string symbol,
        TimeFrame timeFrame,
        DateOnly? endDate,
        int loadCount,
        bool completeBarsOnly,
        IReadOnlyStockAnalyzerGateway gateway,
        CandleWindowLoader loader,
        CancellationToken cancellationToken)
    {
        try
        {
            CandleRangeWindowResult loaded = await loader.LoadInRangeAsync(
                symbol,
                timeFrame,
                startDate: null,
                endDate: endDate,
                barCount: null,
                loadCount: loadCount,
                effectiveMaxBars: loadCount,
                explicitLookback: false,
                completeBarsOnly: completeBarsOnly,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return loaded.LoadedBars;
        }
        catch (ToolException ex) when (ex.Code == ToolErrorCodes.InsufficientMarketData)
        {
            // Keep secondary/primary absence intact so ComparisonRenderContract reports NO_COMPARABLE_SERIES or omits only unavailable series.
            if (gateway is not null)
            {
                _ = gateway;
            }

            return Array.Empty<CandleData>();
        }
    }

    public static async Task<(
        List<AiChartOverlay> Overlays,
        List<AiChartOscillator> Oscillators,
        List<(string Id, string Type, string Panel, JsonElement Item, IReadOnlyList<string> SeriesNames)> DrawnIndicatorSpecs)>
        CalculateComparisonIndicatorsAsync(
            PreparedNormalizedComparison comparison,
            IReadOnlyList<RequestedIndicator> requests,
            IReadOnlyList<(JsonElement Item, string Path)> bindItems,
            IReadOnlyList<(string? ColorHex, IReadOnlyDictionary<string, string>? SeriesColors)> colorOverrides,
            int overlayCount,
            bool isUserSettings,
            bool includeHistogram,
            TimeFrame timeFrame,
            DateOnly? endDate,
            IReadOnlyStockAnalyzerGateway gateway,
            List<string> notes,
            CancellationToken cancellationToken)
    {
        var overlays = new List<AiChartOverlay>();
        var oscillators = new List<AiChartOscillator>();
        var drawnSpecs = new List<(string Id, string Type, string Panel, JsonElement Item, IReadOnlyList<string> SeriesNames)>();
        if (requests.Count == 0)
        {
            return (overlays, oscillators, drawnSpecs);
        }

        // Fail closed upfront if any requested indicator has Unknown comparison unit classification.
        var requestsById = new Dictionary<string, RequestedIndicator>(StringComparer.Ordinal);
        for (int i = 0; i < requests.Count; i++)
        {
            requestsById[requests[i].Id] = requests[i];
        }

        var classifiedSeriesKinds = new Dictionary<(string Id, string SeriesName), ComparisonIndicatorTransformKind>();

        ComparisonIndicatorTransformKind ResolveUpstreamKind(RequestedIndicator req, HashSet<string> visiting)
        {
            if (string.IsNullOrWhiteSpace(req.SourceId) || !visiting.Add(req.Id))
            {
                return ComparisonIndicatorTransformKind.PriceLevel;
            }

            if (!requestsById.TryGetValue(req.SourceId, out RequestedIndicator? upstream))
            {
                return ComparisonIndicatorTransformKind.Unknown;
            }

            bool upstreamIsOverlay = upstream.Index < overlayCount;
            var upstreamType = Enum.Parse<IndicatorType>(upstream.Entry.Type);
            string upstreamSeries = string.IsNullOrWhiteSpace(req.SourceSeries) ? IndicatorResult.MainSeriesName : req.SourceSeries!;
            ComparisonIndicatorTransformKind parentUpstream = ResolveUpstreamKind(upstream, visiting);
            return IndicatorOutputUnitCatalog.ClassifyForComparison(upstreamType, upstreamSeries, upstreamIsOverlay, parentUpstream);
        }

        var targets = new int[requests.Count];
        var blocks = new Dictionary<int, List<CoreIndicatorSettings>>();
        for (int i = 0; i < requests.Count; i++)
        {
            var req = requests[i];
            string? explicitTarget = ComparisonTarget(bindItems[i].Item, "targetSymbol", req.Path + ".targetSymbol", true);
            int target;
            try { target = ComparisonMemberProjection.MemberIndex(comparison, explicitTarget); }
            catch (ArgumentException invalid) { throw new ToolException(ToolErrorCodes.InvalidArgument, invalid.Message, req.Path + ".targetSymbol"); }
            targets[i] = target;
            if (!blocks.TryGetValue(target, out var settings)) blocks.Add(target, settings = new());
            settings.Add(req.Settings);
        }
        var byId = requests.Select((req, i) => (req.Id, Target: targets[i])).ToDictionary(x => x.Id, x => x.Target, StringComparer.Ordinal);
        for (int i = 0; i < requests.Count; i++)
        {
            var req = requests[i];
            if ((req.SourceId is { } src && byId.TryGetValue(src, out int st) && st != targets[i])
                || (req.DynamicId is { } dyn && byId.TryGetValue(dyn, out int dt) && dt != targets[i]))
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Comparison indicator chains require one member.", req.Path);
        }
        var calculated = new Dictionary<int, (Dictionary<string, IIndicatorResult> Results, int[] Indices)>();
        foreach (var (index, settingsList) in blocks)
        {
            var member = comparison.Series[index];
            if (member.Omission is not null || !member.Basis.HasValue || member.Authority.IsDefaultOrEmpty)
                throw new ToolException(ToolErrorCodes.InsufficientMarketData, $"Primary symbol '{member.CanonicalSymbol}' has no valid comparison basis for indicators.");
            var core = ComparisonMemberProjection.SourceCandles(member);
            var values = await (gateway is ITimeFrameAwareIndicatorCalculation tfAware
                ? tfAware.CalculateIndicatorsAsync(core, settingsList, null, timeFrame, endDate, cancellationToken)
                : gateway is ICancellableIndicatorCalculation cancellable
                    ? cancellable.CalculateIndicatorsAsync(core, settingsList, null, cancellationToken)
                    : gateway.CalculateIndicatorsAsync(core, settingsList, null)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            calculated.Add(index, (values, ComparisonMemberProjection.BuildIndices(comparison.Dates, member)));
        }

        for (int i = 0; i < requests.Count; i++)
        {
            RequestedIndicator request = requests[i];
            var primary = comparison.Series[targets[i]];
            int observationCount = primary.WindowEnd;
            decimal basisClose = primary.Basis!.Value.Close;
            var (results, unionToPrimaryIndex) = calculated[targets[i]];
            bool isOverlay = i < overlayCount;
            var type = Enum.Parse<IndicatorType>(request.Entry.Type);
            if (!results.TryGetValue(request.Settings.Id, out IIndicatorResult? result) || !result.IsSuccessful)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidIndicatorParameter,
                    $"{request.Entry.Type} could not be calculated: {result?.ErrorMessage ?? "no result"}.",
                    request.Path);
            }

            ComparisonIndicatorTransformKind upstreamKind = ResolveUpstreamKind(request, new HashSet<string>(StringComparer.Ordinal));
            bool ichimoku = type == IndicatorType.Ichimoku;
            IReadOnlyList<AiChartSelectedSeries> selected = ichimoku
                ? AiChartSeriesSelector.SelectNamed(result, IchimokuDrawnSeries, 0, observationCount)
                : AiChartSeriesSelector.Select(type, result, 0, observationCount, request.Settings.ParameterObject);

            // Fail closed on Unknown output unit before accepting any series.
            for (int s = 0; s < selected.Count; s++)
            {
                ComparisonIndicatorTransformKind kind = IndicatorOutputUnitCatalog.ClassifyForComparison(type, selected[s].Name, isOverlay, upstreamKind);
                if (kind == ComparisonIndicatorTransformKind.Unknown)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Indicator '{request.Id}' ({request.Entry.Type}) output '{selected[s].Name}' has an unsupported output unit for same-axis comparison.",
                        request.Path);
                }

                classifiedSeriesKinds[(request.Id, selected[s].Name)] = kind;
            }

            IReadOnlyList<decimal?>? rawHist = !isOverlay && includeHistogram
                ? AiChartSeriesSelector.SelectHistogram(type, result, 0, observationCount, request.Settings.ParameterObject)
                : null;
            if (selected.Count == 0 && rawHist is null)
            {
                notes.Add($"'{request.Id}' ({request.Entry.Type}) has no value to draw in the drawn window, so it is not drawn.");
                continue;
            }

            var mappedSeries = new List<AiChartLineSeries>(selected.Count);
            bool anyDrawnPoint = false;
            for (int s = 0; s < selected.Count; s++)
            {
                var output = selected[s];
                if (!ComparisonMemberProjection.TryScale(output.Values, unionToPrimaryIndex, basisClose, comparison.Unit,
                    classifiedSeriesKinds[(request.Id, output.Name)], out var values, out bool hasPoint))
                {
                    notes.Add(ComparisonMemberProjection.OverflowWarning(request.Id, output.Name));
                    continue;
                }
                mappedSeries.Add(new AiChartLineSeries(output.Name, values));
                anyDrawnPoint |= hasPoint;
            }

            if (isOverlay && !anyDrawnPoint)
            {
                notes.Add($"'{request.Id}' ({request.Entry.Type}) has no value to draw in the drawn window, so it is not drawn.");
                continue;
            }

            string? colorHexOverride = isUserSettings ? colorOverrides[i].ColorHex : null;
            IReadOnlyDictionary<string, string>? seriesColorOverrides = isUserSettings ? colorOverrides[i].SeriesColors : null;
            if (isOverlay)
            {
                AiChartCloud? cloud = ichimoku
                    ? CloudOf(mappedSeries.Select(ms => new AiChartSelectedSeries(ms.Name, ms.Values)).ToArray())
                    : null;
                AiChartLineShape shape = type == IndicatorType.ParabolicSAR ? AiChartLineShape.Dots : AiChartLineShape.Line;
                overlays.Add(new AiChartOverlay(
                    request.Id,
                    type,
                    AiChartMovingAverageSet.RepresentativePeriod(type, request.Settings.ParameterObject),
                    mappedSeries,
                    shape,
                    cloud,
                    colorHexOverride,
                    seriesColorOverrides));
                drawnSpecs.Add((request.Id, request.Entry.Type, "price", bindItems[i].Item, mappedSeries.Select(s => s.Name).ToArray()));
            }
            else
            {
                IReadOnlyList<decimal?>? mappedHistogram = null;
                if (includeHistogram)
                {
                    if (rawHist is not null)
                    {
                        ComparisonIndicatorTransformKind histKind = IndicatorOutputUnitCatalog.ClassifyForComparison(
                            type, IndicatorResult.MainSeriesName, isOverlay: false, upstreamKind);
                        if (histKind == ComparisonIndicatorTransformKind.Unknown)
                        {
                            throw new ToolException(
                                ToolErrorCodes.InvalidArgument,
                                $"Indicator '{request.Id}' ({request.Entry.Type}) histogram has an unsupported output unit for same-axis comparison.",
                                request.Path);
                        }

                        if (ComparisonMemberProjection.TryScale(rawHist, unionToPrimaryIndex, basisClose,
                            comparison.Unit, histKind, out var histogram, out bool histogramPoint))
                        {
                            mappedHistogram = histogram;
                            anyDrawnPoint |= histogramPoint;
                        }
                        else
                            notes.Add(ComparisonMemberProjection.OverflowWarning(request.Id, "histogram"));
                    }
                    else
                    {
                        notes.Add($"'{request.Id}' ({request.Entry.Type}) has no histogram series with a value in the drawn window, so no histogram is drawn for it.");
                    }
                }

                if (!anyDrawnPoint)
                {
                    notes.Add($"'{request.Id}' ({request.Entry.Type}) has no value to draw in the drawn window, so it is not drawn.");
                    continue;
                }

                // Scale fixed bounds (only if PriceLevel/PriceDifference — oscillators are almost always Invariant or unbounded).
                oscillators.Add(new AiChartOscillator(
                    request.Id,
                    mappedSeries,
                    request.Settings.MinValue,
                    request.Settings.MaxValue,
                    request.Settings.IncludeZeroBaseline,
                    mappedHistogram,
                    isUserSettings ? type : null,
                    colorHexOverride,
                    seriesColorOverrides));
                drawnSpecs.Add((request.Id, request.Entry.Type, request.Id, bindItems[i].Item, mappedSeries.Select(s => s.Name).ToArray()));
            }
        }

        return (overlays, oscillators, drawnSpecs);
    }
}
