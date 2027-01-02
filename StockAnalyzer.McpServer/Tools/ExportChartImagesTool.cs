using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_export_chart_images: opt-in write tool (--enable-chart-export) that renders and writes a batch of PNG chart images
/// and a manifest under the canonical chart exports directory via <see cref="IChartExportWriteGateway"/>.
/// </summary>
internal sealed class ExportChartImagesTool : IChartExportWriteTool
{
    internal const string ToolName = "sa_export_chart_images";
    internal const long MaxBatchTotalPixels = 115_200_000L;
    internal const long MaxSingleImageBufferBytes = ChartBatchExportLimits.MaxSingleImageBufferBytes;
    internal const long ParallelWorkerBudgetBytes = ChartBatchExportLimits.DefaultParallelWorkerBudgetBytes;
    internal const int MaxFailureSamples = ChartBatchExportLimits.MaxFailureSamples;

    private const string SymbolsArgument = "symbols";
    private const string GroupIdArgument = "groupId";
    private const string OffsetArgument = "offset";
    private const string LimitArgument = "limit";
    private const string TimeFramesArgument = "timeFrames";
    private const string StartDateArgument = ChartImageToolSupport.StartDateArgument;
    private const string EndDateArgument = "endDate";
    private const string CompleteBarsOnlyArgument = ChartImageToolSupport.CompleteBarsOnlyArgument;
    private const string BarCountArgument = "barCount";
    private const string LookbackArgument = "lookbackBars";
    private const string WidthArgument = "width";
    private const string HeightArgument = "height";
    private const string AspectRatioPer100Argument = "aspectRatioPer100";
    private const string StyleArgument = ChartImageToolSupport.StyleArgument;
    private const string BackgroundArgument = ChartImageToolSupport.BackgroundArgument;
    private const string ThemeModeArgument = ChartImageToolSupport.ThemeModeArgument;
    private const string IncludeHeaderArgument = ChartImageToolSupport.IncludeHeaderArgument;
    private const string IncludeVolumeArgument = "includeVolume";
    private const string IncludeHistogramArgument = "includeHistogram";
    private const string IncludeSavedDrawingsArgument = "includeSavedDrawings";
    private const string PresetArgument = ChartImageToolSupport.PresetArgument;
    private const string SeriesTypeArgument = ChartImageToolSupport.SeriesTypeArgument;
    private const string NormalizeArgument = ChartImageToolSupport.NormalizeArgument;
    private const string MinBarsToRenderArgument = ChartImageToolSupport.MinBarsToRenderArgument;
    private const string BaselineArgument = ChartImageToolSupport.BaselineArgument;
    private const string MinimalArgument = ChartImageToolSupport.MinimalArgument;
    private const string YAxisScaleModeArgument = ChartImageToolSupport.YAxisScaleModeArgument;
    private const string CompactVerticalPaddingPercentArgument = ChartImageToolSupport.CompactVerticalPaddingPercentArgument;
    private const string OverlaysArgument = "overlays";
    private const string OscillatorsArgument = "oscillators";
    private const string ExportSubdirArgument = "exportSubdir";
    private const string OverwriteArgument = "overwrite";
    private const string SkipUnchangedArgument = ChartImageToolSupport.SkipUnchangedArgument;
    private const string ExportIndicatorsSeparatelyArgument = ChartImageToolSupport.ExportIndicatorsSeparatelyArgument;
    private const string FileNameSuffixArgument = ChartImageToolSupport.FileNameSuffixArgument;
    private const string ManifestModeArgument = "manifestMode";
    private const string ColorArgument = ChartImageToolSupport.ColorArgument;
    private const string SeriesColorsArgument = ChartImageToolSupport.SeriesColorsArgument;

    private const string ThemeModeCurrent = ChartImageToolSupport.ThemeModeCurrent;
    private const string ThemeModeDark = ChartImageToolSupport.ThemeModeDark;
    private const string ThemeModeLight = ChartImageToolSupport.ThemeModeLight;
    private const string ManifestModeUnique = "Unique";
    private const string ManifestModeMerge = "Merge";

    private readonly ChartExportBatchEngine _engine;
    private readonly McpLimits _limits;

    public ExportChartImagesTool(
        IReadOnlyStockAnalyzerGateway gateway,
        SymbolResolver symbols,
        ITickerGroupResolver groupResolver,
        IndicatorCatalog catalog,
        IndicatorSettingsBinder binder,
        IndicatorChainPlan chain,
        McpLimits limits,
        IChartExportWriteGateway writeGateway,
        ErrorMessageSanitizer sanitizer,
        IReadOnlyDrawingDocumentSource? drawings = null,
        IReadOnlyChartAppearanceSource? appearanceSource = null,
        StockAnalyzer.Core.Services.IResourceBudgetCoordinator? resourceBudget = null)
    {
        _limits = limits;
        _engine = new ChartExportBatchEngine(
            gateway,
            symbols,
            groupResolver,
            catalog,
            binder,
            chain,
            limits,
            writeGateway,
            sanitizer,
            drawings,
            appearanceSource,
            resourceBudget);
    }

    public string Name => ToolName;

    public string Description =>
        $"Exports batch PNG charts ({ChartRenderProfile.UserSettingsStyleName}/{AiChartImageStyle.Name}) with sparklines, skip, and manifest. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => true;

    public bool IsReadOnly => false;

    public bool IsDestructive => true;

    public string? TimeoutHint =>
        "Check the exported manifest file in the chart exports directory to see which images were written before timeout.";

    public string? CompactUsageHint =>
        "Pass a smaller limit, fewer timeFrames, or smaller width/height.";

    public string? ExampleArgumentsJson =>
        "{\"symbols\":[\"7203-T\"],\"timeFrames\":[\"D1\"],\"barCount\":120,\"style\":\"UserSettings\"}";

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints { get; } = DateArgumentHints.Merge(
        DateArgumentHints.ForStartAndEndDate,
        ("symbol", $"This tool takes '{SymbolsArgument}' (array) or '{GroupIdArgument}', not 'symbol'."),
        ("timeFrame", $"This tool takes '{TimeFramesArgument}' (array), not 'timeFrame'."),
        ("indicators", $"This tool takes '{OverlaysArgument}' (price-scale indicators) and '{OscillatorsArgument}' (one panel each), not 'indicators'."));

    public string InputSchemaJson
    {
        get
        {
            int effectiveMaxSymbols = Math.Max(_limits.MaxChartExportSymbols, _limits.MaxCompactChartExportImages);
            ToolSchema indicator = ChartImageToolSupport.BuildIndicatorSchema();

            return ChartImageToolSupport.CompactTypedParameterAnnotations(ToolSchema.Object()
                .StringArray(SymbolsArgument, $"Symbols (exclusive with groupId; max {effectiveMaxSymbols}).", minItems: 1)
                .String(GroupIdArgument, "Ticker group Guid (exclusive with symbols).")
                .Integer(OffsetArgument, "0-based groupId offset.", defaultValue: 0, minimum: 0)
                .Integer(LimitArgument, "Max groupId members (MaxCompactChartExportImages in compact).", minimum: 1, maximum: effectiveMaxSymbols)
                .StringArray(TimeFramesArgument, $"Timeframes ({ToolArgs.SupportedTimeFrameNames}). Default [\"D1\"].", minItems: 1)
                .String(StartDateArgument, $"Start date ({ToolJson.DateFormat}, exclusive with barCount).")
                .String(EndDateArgument, $"End date ({ToolJson.DateFormat}). Default latest.")
                .Boolean(CompleteBarsOnlyArgument, "Drop partial trailing W1/MN1 bar. Default false.")
                .Integer(
                    BarCountArgument,
                    $"Bars to draw (max {McpLimitsContract.EffectiveMaxChartImageBars(_limits)}).",
                    defaultValue: McpLimitsContract.EffectiveDefaultChartImageBars(_limits),
                    minimum: 1,
                    maximum: McpLimitsContract.EffectiveMaxChartImageBars(_limits))
                .Integer(
                    LookbackArgument,
                    $"Bars loaded for indicators (max {_limits.MaxCandlesPerRequest}).",
                    defaultValue: _limits.MaxCandlesPerRequest,
                    minimum: 1,
                    maximum: _limits.MaxCandlesPerRequest)
                .Integer(WidthArgument, "Width px.", defaultValue: _limits.DefaultChartImageWidth, minimum: _limits.MinCompactImageWidthPx, maximum: _limits.MaxChartImageWidth)
                .Integer(HeightArgument, "Height px.", defaultValue: _limits.DefaultChartImageHeight, minimum: _limits.MinCompactImageHeightPx, maximum: _limits.MaxChartImageHeight)
                .Number(AspectRatioPer100Argument, "Aspect ratio R (W 100 : H R).", minimum: ChartImageExportLimits.MinAspectRatioPercent, maximum: ChartImageExportLimits.MaxAspectRatioPercent)
                .String(StyleArgument, "Chart style. Default UserSettings.", allowedValues: new[] { ChartRenderProfile.UserSettingsStyleName, AiChartImageStyle.Name })
                .String(BackgroundArgument, "Background color (UserSettings).")
                .String(ThemeModeArgument, "UserSettings theme.", allowedValues: new[] { ThemeModeCurrent, ThemeModeDark, ThemeModeLight })
                .Boolean(IncludeHeaderArgument, "Draw header (UserSettings default true).")
                .Boolean(IncludeVolumeArgument, "Draw volume.")
                .Boolean(ChartImageToolSupport.OverlayVolumeMAArgument, "Overlay VolumeMA lines in volume panel. Default false.")
                .Boolean(IncludeHistogramArgument, "Draw histogram.")
                .Boolean(IncludeSavedDrawingsArgument, "Draw saved drawings.")
                .String(PresetArgument, "Layout preset (Sparkline; UserSettings).", allowedValues: ChartImageToolSupport.AllowedPresetValues)
                .String(ChartImageToolSupport.ChartTypeArgument, "UserSettings only.", allowedValues: Enum.GetNames<ChartType>())
                .NestedObject(ChartImageToolSupport.ParametersArgument, ChartImageToolSupport.TypedParametersDescription, ChartImageToolSupport.TypedParametersSchema())
                .String(SeriesTypeArgument, "Primary series type.", allowedValues: ChartImageToolSupport.AllowedSeriesTypeValues)
                .String(NormalizeArgument, "Series normalization.", allowedValues: ChartImageToolSupport.AllowedNormalizeValues)
                .Integer(MinBarsToRenderArgument, "Min bars when normalized.", defaultValue: _limits.MinBarsToRenderNormalized, minimum: 2, maximum: 60)
                .NestedObject(BaselineArgument, "Baseline options.", ChartImageToolSupport.BuildBaselineSchema())
                .NestedObject(MinimalArgument, "Chrome/padding options.", ChartImageToolSupport.BuildMinimalSchema())
                .String(YAxisScaleModeArgument, "Indicator Y-axis: IndicatorAuto or PriceRange.", allowedValues: ChartImageToolSupport.AllowedYAxisScaleModeValues)
                .Number(CompactVerticalPaddingPercentArgument, "Compact padding %.", minimum: 0m, maximum: 20m)
                .ObjectArray(OverlaysArgument, $"Overlay indicators (max {_limits.MaxImageOverlays}).", indicator)
                .ObjectArray(OscillatorsArgument, $"Oscillator indicators (max {AiChartImageStyle.MaxOscillatorPanels}).", indicator)
                .String(ExportSubdirArgument, "Export subdir.")
                .Boolean(OverwriteArgument, "Overwrite existing PNGs.")
                .Boolean(SkipUnchangedArgument, "Skip unchanged PNGs.")
                .Boolean(ExportIndicatorsSeparatelyArgument, "Export standalone indicator PNGs.")
                .String(FileNameSuffixArgument, "Filename suffix (max 32 chars).")
                .String(ManifestModeArgument, "Manifest: Unique (default) or Merge.", allowedValues: new[] { ManifestModeUnique, ManifestModeMerge })
                .Boolean(SymbolResolver.AllowUnregisteredArgument, "Allow unregistered symbols.")
                .ObjectArray(
                    ChartImageToolSupport.ComparisonSeriesArgument,
                    $"Comparison series (max {1 + _limits.MaxComparisonTargets}, UserSettings).",
                    ChartImageToolSupport.BuildComparisonSeriesItemSchema())
                .ObjectArray(
                    ChartImageToolSupport.HorizontalLinesArgument,
                    "Optional horizontal price guide lines on the price panel.",
                    ChartImageToolSupport.BuildHorizontalLinesItemSchema(),
                    minItems: 1)
                .Build());
        }
    }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        ChartExportBatchRequest request = ParseMcpArguments(arguments);
        ChartExportBatchResult result = await _engine.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        return SerializeBatchResult(result);
    }

    internal static string SerializeBatchResult(ChartExportBatchResult result)
    {
        bool missingManifest = result.Aborted && !result.ManifestWritten;
        bool omitOutstanding = result.UnprocessedCount > 0 && !CanFitRows(result, result.ResponseBudgetBytes, errors: false);
        bool omitExceptions = missingManifest && !CanFitRows(result, result.ResponseBudgetBytes, errors: true);
        string json = BuildBatchResult(result, omitOutstanding, omitExceptions);
        if (System.Text.Encoding.UTF8.GetByteCount(json) <= result.ResponseBudgetBytes) return json;
        if (!omitOutstanding && result.UnprocessedCount > 0)
        {
            omitOutstanding = true;
            json = BuildBatchResult(result, omitOutstanding, omitExceptions);
            if (System.Text.Encoding.UTF8.GetByteCount(json) <= result.ResponseBudgetBytes) return json;
        }
        return missingManifest && !omitExceptions
            ? BuildBatchResult(result, omitOutstanding, omitExceptions: true) : json;
    }

    private static string BuildBatchResult(ChartExportBatchResult result, bool omitOutstanding, bool omitExceptions)
        => ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            if (result.ManifestRelativeKey is not null)
            {
                writer.WriteString("manifestRelativeKey", result.ManifestRelativeKey);
            }
            else if (!result.Aborted && result.Failed == 0 && result.UnprocessedCount == 0)
            {
                writer.WriteNull("manifestRelativeKey");
            }

            writer.WriteNumber("requested", result.Requested);
            writer.WriteNumber("succeeded", result.Succeeded);
            writer.WriteNumber("skipped", result.Skipped);
            writer.WriteNumber("failed", result.Failed);
            if (result.Failed != 0 || result.Aborted || result.UnprocessedCount != 0)
            {
                writer.WriteNumber("unprocessedCount", result.UnprocessedCount);
                if (omitOutstanding)
                    writer.WriteBoolean("unprocessedTargetsTruncated", true);
                else
                {
                    writer.WriteStartArray("unprocessedTargets");
                    foreach (var row in result.ExceptionTargets ?? Array.Empty<ChartExportExceptionTarget>())
                    {
                        if (row.Status != ChartExportExceptionTarget.Unprocessed) continue;
                        WriteExceptionRow(writer, row, errors: false);
                    }
                    writer.WriteEndArray();
                }
                if (!result.ManifestWritten)
                    writer.WriteBoolean("manifestEvidenceMissing", true);
            }
            writer.WriteBoolean("aborted", result.Aborted);
            writer.WriteBoolean("manifestWritten", result.ManifestWritten);
            if (result.Aborted && !result.ManifestWritten)
                WriteErrorEvidence(writer, result, omitExceptions);
            writer.WriteString("style", result.Style);
            if (result.StyleHash is not null)
            {
                writer.WriteString("styleHash", result.StyleHash);
            }
            else
            {
                writer.WriteNull("styleHash");
            }

            if (result.ResolvedFontFamily is not null)
            {
                writer.WriteString("resolvedFontFamily", result.ResolvedFontFamily);
            }
            else
            {
                writer.WriteNull("resolvedFontFamily");
            }

            writer.WriteNumber("parallelism", result.Parallelism);
            if (result.TypedImages is { } typedImages)
            {
                writer.WriteStartArray("renderedCharts");
                foreach (string rendered in typedImages)
                    writer.WriteRawValue(rendered);
                writer.WriteEndArray();
            }

            writer.WriteStartArray("failures");
            for (int i = 0; i < result.Failures.Count; i++)
            {
                ChartExportFailureSample failure = result.Failures[i];
                writer.WriteStartObject();
                writer.WriteString("symbol", failure.Symbol);
                writer.WriteString("timeFrame", failure.TimeFrame);
                writer.WriteString("code", failure.Code);
                writer.WriteString("message", failure.Message);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("failuresTruncated", result.FailuresTruncated);

            writer.WriteStartArray("warnings");
            for (int i = 0; i < result.Warnings.Count; i++)
            {
                writer.WriteStringValue(result.Warnings[i]);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });

    internal static bool TryOmitOutstanding(string json, out string compact)
    {
        compact = string.Empty;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        bool omitOutstanding = root.TryGetProperty("unprocessedTargets", out var items) && items.GetArrayLength() > 0;
        bool omitExceptions = !omitOutstanding && root.TryGetProperty("batchEvidence", out var evidence)
            && evidence.TryGetProperty("lastRunExceptions", out var rows) && rows.GetArrayLength() > 0;
        if (!omitOutstanding && !omitExceptions) return false;
        compact = ToolJson.Build(w =>
        {
            w.WriteStartObject();
            foreach (JsonProperty p in root.EnumerateObject())
            {
                if (omitOutstanding && p.NameEquals("unprocessedTargets"))
                    w.WriteBoolean("unprocessedTargetsTruncated", true);
                else if (omitExceptions && p.NameEquals("batchEvidence"))
                {
                    w.WriteStartObject("batchEvidence");
                    foreach (JsonProperty field in p.Value.EnumerateObject())
                    {
                        if (field.NameEquals("lastRunExceptions")) w.WriteBoolean("lastRunExceptionsTruncated", true);
                        else field.WriteTo(w);
                    }
                    w.WriteEndObject();
                }
                else p.WriteTo(w);
            }
            w.WriteEndObject();
        });
        return true;
    }

    private static void WriteExceptionRow(Utf8JsonWriter writer, ChartExportExceptionTarget row, bool errors)
    {
        writer.WriteStartObject();
        writer.WriteString("relativeKey", row.RelativeKey);
        writer.WriteString("symbol", row.Symbol);
        writer.WriteString("timeFrame", row.TimeFrame);
        writer.WriteString("indicatorId", row.IndicatorId);
        writer.WriteNumber("targetOrdinal", row.TargetOrdinal);
        writer.WriteNumber("unitIndex", row.UnitIndex);
        if (errors)
        {
            writer.WriteString("status", row.Status);
            writer.WriteString("reasonCode", row.ReasonCode);
        }
        writer.WriteEndObject();
    }

    internal static bool CanFitRows(ChartExportBatchResult result, long byteLimit, bool errors)
    {
        using var counter = new Utf8JsonWriter(Stream.Null);
        counter.WriteStartArray();
        foreach (var row in result.ExceptionTargets ?? Array.Empty<ChartExportExceptionTarget>())
        {
            if (!errors && row.Status != ChartExportExceptionTarget.Unprocessed) continue;
            WriteExceptionRow(counter, row, errors);
            counter.Flush();
            if (counter.BytesCommitted >= byteLimit) return false;
        }
        return true;
    }

    internal static void WriteErrorEvidence(Utf8JsonWriter w, ChartExportBatchResult result, bool truncate)
    {
        w.WriteStartObject("batchEvidence");
        w.WriteNumber("requested", result.Requested);
        w.WriteNumber("succeeded", result.Succeeded);
        w.WriteNumber("skipped", result.Skipped);
        w.WriteNumber("failed", result.Failed);
        w.WriteNumber("unprocessedCount", result.UnprocessedCount);
        w.WriteBoolean("manifestWritten", false);
        w.WriteBoolean("manifestEvidenceMissing", true);
        if (truncate) w.WriteBoolean("lastRunExceptionsTruncated", true);
        else
        {
            w.WriteStartArray("lastRunExceptions");
            foreach (var row in result.ExceptionTargets ?? Array.Empty<ChartExportExceptionTarget>())
                WriteExceptionRow(w, row, errors: true);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    internal static string SerializeCliError(ToolException error, ChartExportBatchResult evidence)
    {
        string Build(bool truncate) => ToolJson.Build(w =>
        {
            w.WriteStartObject();
            w.WriteString("code", error.Code);
            w.WriteString("message", error.Message);
            WriteErrorEvidence(w, evidence, truncate);
            w.WriteEndObject();
        });
        if (!CanFitRows(evidence, evidence.ResponseBudgetBytes, true)) return Build(true);
        string candidate = Build(false);
        return System.Text.Encoding.UTF8.GetByteCount(candidate) <= evidence.ResponseBudgetBytes ? candidate : Build(true);
    }

    private ChartExportBatchRequest ParseMcpArguments(JsonElement arguments)
    {
        bool hasSymbols = ToolArgs.HasNonNullProperty(arguments, SymbolsArgument, out JsonElement symbolsEl);
        string? groupId = ToolArgs.String(arguments, GroupIdArgument);
        bool hasComparison = ToolArgs.HasNonNullProperty(arguments, ChartImageToolSupport.ComparisonSeriesArgument, out _);
        int modeCount = (hasSymbols ? 1 : 0) + (groupId is not null ? 1 : 0) + (hasComparison ? 1 : 0);
        if (modeCount != 1)
        {
            string offender = hasComparison ? ChartImageToolSupport.ComparisonSeriesArgument : (hasSymbols ? GroupIdArgument : SymbolsArgument);
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Provide exactly one of '{SymbolsArgument}', '{GroupIdArgument}', or '{ChartImageToolSupport.ComparisonSeriesArgument}'.",
                offender);
        }

        long? offsetArg = ToolArgs.Integer(arguments, OffsetArgument);
        long? limitArg = ToolArgs.Integer(arguments, LimitArgument);
        if ((hasSymbols || hasComparison) && (offsetArg is not null || limitArg is not null))
        {
            string param = offsetArg is not null ? OffsetArgument : LimitArgument;
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{param}' is only supported when '{GroupIdArgument}' is used.",
                param);
        }

        int offset = 0;
        if (offsetArg is not null)
        {
            if (offsetArg.Value < 0 || offsetArg.Value > int.MaxValue)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{OffsetArgument}' must be a non-negative integer.", OffsetArgument);
            }

            offset = (int)offsetArg.Value;
        }

        List<TimeFrame> timeFrames = ParseTimeFrames(arguments);
        DateOnly? startDate = ToolArgs.Date(arguments, StartDateArgument);
        DateOnly? endDate = ToolArgs.Date(arguments, EndDateArgument);
        bool completeBarsOnly = ToolArgs.Boolean(arguments, CompleteBarsOnlyArgument) ?? false;
        bool allowUnregistered = ToolArgs.Boolean(arguments, SymbolResolver.AllowUnregisteredArgument) ?? false;
        bool? explicitIncludeVolume = ToolArgs.Boolean(arguments, IncludeVolumeArgument);
        bool overlayVolumeMA = ChartImageToolSupport.ParseOverlayVolumeMA(arguments);
        bool includeHistogram = ToolArgs.Boolean(arguments, IncludeHistogramArgument) ?? false;
        bool includeSavedDrawings = ToolArgs.Boolean(arguments, IncludeSavedDrawingsArgument) ?? false;
        bool overwrite = ToolArgs.Boolean(arguments, OverwriteArgument) ?? false;
        bool skipUnchanged = ToolArgs.Boolean(arguments, SkipUnchangedArgument) ?? false;
        bool exportIndicatorsSeparately = ToolArgs.Boolean(arguments, ExportIndicatorsSeparatelyArgument) ?? false;
        string? fileNameSuffix = ToolArgs.String(arguments, FileNameSuffixArgument);

        string? styleRaw = ToolArgs.String(arguments, StyleArgument);
        bool isUserSettings = ChartImageToolSupport.ParseStyle(styleRaw, defaultUserSettings: true);
        IReadOnlyList<ChartImageToolSupport.ComparisonSeriesRawItem>? comparisonSeries = ChartImageToolSupport.ParseComparisonSeriesInput(
            arguments,
            1 + _limits.MaxComparisonTargets,
            isUserSettings);
        IReadOnlyList<AiChartHorizontalLine>? horizontalLines = ChartImageToolSupport.ParseHorizontalLinesInput(
            arguments,
            _limits.MaxImageHorizontalLines);
        var savedTarget = ChartImageToolSupport.SavedTarget(arguments, comparisonSeries is not null, includeSavedDrawings);
        if (comparisonSeries is not null)
        {
            if (exportIndicatorsSeparately)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ExportIndicatorsSeparatelyArgument}' cannot be true when '{ChartImageToolSupport.ComparisonSeriesArgument}' is specified.",
                    ExportIndicatorsSeparatelyArgument);
            }

            if (skipUnchanged)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{SkipUnchangedArgument}' cannot be true when '{ChartImageToolSupport.ComparisonSeriesArgument}' is specified.",
                    SkipUnchangedArgument);
            }
        }

        string? backgroundRaw = ToolArgs.String(arguments, BackgroundArgument);
        ChartBackgroundSpec? explicitBackgroundSpec = ChartImageToolSupport.ParseChartBackground(backgroundRaw, isUserSettings);
        AiChartBackground? explicitBackground = explicitBackgroundSpec?.ToAiChartBackground();
        string? themeModeRaw = ToolArgs.String(arguments, ThemeModeArgument);
        bool? includeHeaderArg = ToolArgs.Boolean(arguments, IncludeHeaderArgument);

        List<JsonElement> overlayItems = ChartImageToolSupport.ReadItems(arguments, OverlaysArgument, _limits.MaxImageOverlays);
        List<JsonElement> oscillatorItems = ChartImageToolSupport.ReadItems(arguments, OscillatorsArgument, AiChartImageStyle.MaxOscillatorPanels);

        ParsedChartExtensionOptions ext = ChartImageToolSupport.ParseExtensionOptions(
            arguments,
            isUserSettings,
            explicitBackground,
            _limits,
            explicitIncludeVolume,
            includeSavedDrawings,
            markerCount: 0,
            overlayItems.Count,
            oscillatorItems.Count,
            exportIndicatorsSeparately: exportIndicatorsSeparately,
            isBatchExport: true,
            explicitBackgroundSpec: explicitBackgroundSpec,
            hasComparisonSeries: comparisonSeries is not null);
        ChartImageToolSupport.ValidateHorizontalLinesCompatibility(horizontalLines, comparisonSeries is not null, ext);

        (ChartAppearanceThemeRequest themeRequest, bool effectiveIncludeHeader) = ChartImageToolSupport.ResolveStyleOptions(
            isUserSettings,
            backgroundRaw,
            themeModeRaw,
            includeHeaderArg,
            ext.Preset);

        bool includeVolume = explicitIncludeVolume
            ?? (ext.SeriesType == AiChartPrimarySeriesType.None || ext.Preset == AiChartPreset.Sparkline ? false : true);
        includeVolume = ChartImageToolSupport.ResolveTypedVolume(ext, includeVolume);

        decimal? aspectRatioPer100 = ToolArgs.Decimal(arguments, AspectRatioPer100Argument);
        (int width, int height, bool isCompact) = ChartImageSizeResolver.ResolveWithCompactMode(
            ToolArgs.Integer(arguments, WidthArgument),
            ToolArgs.Integer(arguments, HeightArgument),
            aspectRatioPer100,
            _limits,
            ext.Preset,
            isUserSettings);

        int effectiveMaxSymbols = isCompact
            ? Math.Max(_limits.MaxChartExportSymbols, _limits.MaxCompactChartExportImages)
            : _limits.MaxChartExportSymbols;

        int limit = effectiveMaxSymbols;
        if (limitArg is not null)
        {
            if (limitArg.Value < 1)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{LimitArgument}' must be at least 1.", LimitArgument);
            }

            if (limitArg.Value > effectiveMaxSymbols)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"'{LimitArgument}' ({limitArg.Value}) exceeds the limit {effectiveMaxSymbols}.",
                    LimitArgument);
            }

            limit = (int)limitArg.Value;
        }

        List<string>? explicitSymbols = null;
        if (hasSymbols)
        {
            if (symbolsEl.ValueKind != JsonValueKind.Array)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{SymbolsArgument}' must be an array of symbol strings.", SymbolsArgument);
            }

            explicitSymbols = new List<string>(symbolsEl.GetArrayLength());
            int symIndex = 0;
            foreach (JsonElement item in symbolsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } symText)
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{SymbolsArgument}[{symIndex}]' must be a string.", $"{SymbolsArgument}[{symIndex}]");
                }

                explicitSymbols.Add(symText);
                symIndex++;
            }

            if (explicitSymbols.Count == 0)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{SymbolsArgument}' must contain at least one symbol.", SymbolsArgument);
            }

            if (explicitSymbols.Count > effectiveMaxSymbols)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"At most {effectiveMaxSymbols} symbols in '{SymbolsArgument}'.",
                    SymbolsArgument);
            }
        }

        long? explicitBarCountArg = ToolArgs.Integer(arguments, BarCountArgument);
        if (startDate.HasValue && explicitBarCountArg.HasValue)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{StartDateArgument}' and '{BarCountArgument}' are mutually exclusive.",
                StartDateArgument,
                $"Provide either '{StartDateArgument}' or '{BarCountArgument}', not both.");
        }

        if (startDate.HasValue && endDate.HasValue && startDate.Value > endDate.Value)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{StartDateArgument}' must be on or before '{EndDateArgument}'.",
                StartDateArgument);
        }

        int effectiveMaxBars = McpLimitsContract.EffectiveMaxChartImageBars(_limits);
        int defaultBars = ext.Preset == AiChartPreset.Sparkline
            ? McpLimitsContract.EffectiveDefaultNormalizationBars(_limits)
            : McpLimitsContract.EffectiveDefaultChartImageBars(_limits);
        int? requestedBarCount = startDate.HasValue
            ? null
            : ToolArgs.PositiveWithin(arguments, BarCountArgument, defaultBars, effectiveMaxBars);
        int barCount = requestedBarCount ?? defaultBars;

        long? explicitLookbackArg = ToolArgs.Integer(arguments, LookbackArgument);
        int lookback = ToolArgs.PositiveWithin(arguments, LookbackArgument, _limits.MaxCandlesPerRequest, _limits.MaxCandlesPerRequest);
        if (explicitLookbackArg is not null && requestedBarCount.HasValue && lookback < requestedBarCount.Value)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{LookbackArgument}' ({lookback}) is smaller than '{BarCountArgument}' ({requestedBarCount.Value}).",
                LookbackArgument,
                $"Give at least {requestedBarCount.Value}, or omit {LookbackArgument}.");
        }

        string? exportSubdir = ToolArgs.String(arguments, ExportSubdirArgument);
        if (exportSubdir is not null && !ChartExportPathValidator.TryValidateSubdir(exportSubdir, out _, out string? subdirError))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                subdirError ?? $"Invalid '{ExportSubdirArgument}'.",
                ExportSubdirArgument);
        }

        if (fileNameSuffix is not null)
        {
            try
            {
                _ = ChartExportPathValidator.SanitizeFileNameSuffix(fileNameSuffix);
            }
            catch (ArgumentException ex)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, ex.Message, FileNameSuffixArgument);
            }
        }

        string? manifestModeRaw = ToolArgs.String(arguments, ManifestModeArgument);
        ChartExportManifestMode manifestMode = manifestModeRaw switch
        {
            null or ManifestModeUnique => ChartExportManifestMode.Unique,
            ManifestModeMerge => ChartExportManifestMode.Merge,
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Unsupported '{ManifestModeArgument}' value.",
                ManifestModeArgument,
                $"Use '{ManifestModeUnique}' or '{ManifestModeMerge}'."),
        };

        if (skipUnchanged && overwrite)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{SkipUnchangedArgument}' and '{OverwriteArgument}' cannot both be true.",
                SkipUnchangedArgument,
                $"Set either '{SkipUnchangedArgument}' or '{OverwriteArgument}', not both.");
        }

        if (skipUnchanged && manifestMode == ChartExportManifestMode.Unique)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{SkipUnchangedArgument}' true requires '{ManifestModeArgument}' '{ManifestModeMerge}'.",
                ManifestModeArgument,
                $"Set '{ManifestModeArgument}' to '{ManifestModeMerge}'.");
        }

        return new ChartExportBatchRequest(
            ExplicitSymbols: explicitSymbols,
            GroupId: groupId,
            Offset: offset,
            Limit: limit,
            TimeFrames: timeFrames,
            EndDate: endDate,
            BarCount: barCount,
            LookbackBars: lookback,
            Width: width,
            Height: height,
            IsUserSettings: isUserSettings,
            LightGrayBackground: explicitBackground == AiChartBackground.LightGray,
            ThemeRequest: themeRequest,
            IncludeHeader: effectiveIncludeHeader,
            IncludeVolume: includeVolume,
            IncludeHistogram: includeHistogram,
            IncludeSavedDrawings: includeSavedDrawings,
            OverlayItems: overlayItems,
            OscillatorItems: oscillatorItems,
            ExportSubdir: exportSubdir,
            Overwrite: overwrite,
            ManifestMode: manifestMode,
            AllowUnregistered: allowUnregistered,
            EnforceMcpBatchLimits: true,
            MaxParallelismOverride: null,
            StartDate: startDate,
            CompleteBarsOnly: completeBarsOnly,
            RequestedBarCount: requestedBarCount,
            ExplicitLookback: explicitLookbackArg is not null,
            IsCompact: isCompact,
            ExplicitBackground: explicitBackground,
            ExtensionOptions: ext,
            SkipUnchanged: skipUnchanged,
            ExportIndicatorsSeparately: exportIndicatorsSeparately,
            FileNameSuffix: fileNameSuffix,
            ExplicitBackgroundSpec: explicitBackgroundSpec,
            ComparisonSeries: comparisonSeries, SavedDrawingsTargetSymbol: savedTarget, HorizontalLines: horizontalLines)
        {
            OverlayVolumeMA = overlayVolumeMA,
        };
    }

    private static List<TimeFrame> ParseTimeFrames(JsonElement arguments)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, TimeFramesArgument, out JsonElement list))
        {
            return new List<TimeFrame> { TimeFrame.D1 };
        }

        var result = new List<TimeFrame>();
        var seen = new HashSet<TimeFrame>();
        int index = 0;
        foreach (JsonElement item in list.EnumerateArray())
        {
            string? raw = item.GetString();
            string path = $"{TimeFramesArgument}[{index}]";
            if (!TryParseSupportedTimeFrame(raw, out TimeFrame tf))
            {
                throw new ToolException(
                    ToolErrorCodes.UnsupportedTimeFrame,
                    $"Unsupported time frame '{raw ?? string.Empty}' in '{path}'. Supported: {ToolArgs.SupportedTimeFrameNames}.",
                    path);
            }

            if (seen.Add(tf))
            {
                result.Add(tf);
            }

            index++;
        }

        if (result.Count == 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{TimeFramesArgument}' must contain at least one time frame.", TimeFramesArgument);
        }

        return result;
    }

    internal static bool TryParseSupportedTimeFrame(string? raw, out TimeFrame timeFrame)
    {
        switch (raw)
        {
            case "D1":
                timeFrame = TimeFrame.D1;
                return true;
            case "W1":
                timeFrame = TimeFrame.W1;
                return true;
            case "MN1":
                timeFrame = TimeFrame.MN1;
                return true;
            default:
                timeFrame = default;
                return false;
        }
    }
}

internal sealed record ChartExportBatchRequest(
    IReadOnlyList<string>? ExplicitSymbols,
    string? GroupId,
    int Offset,
    int Limit,
    IReadOnlyList<TimeFrame> TimeFrames,
    DateOnly? EndDate,
    int BarCount,
    int LookbackBars,
    int Width,
    int Height,
    bool IsUserSettings,
    bool LightGrayBackground,
    ChartAppearanceThemeRequest ThemeRequest,
    bool IncludeHeader,
    bool IncludeVolume,
    bool IncludeHistogram,
    bool IncludeSavedDrawings,
    IReadOnlyList<JsonElement> OverlayItems,
    IReadOnlyList<JsonElement> OscillatorItems,
    string? ExportSubdir,
    bool Overwrite,
    ChartExportManifestMode ManifestMode,
    bool AllowUnregistered,
    bool EnforceMcpBatchLimits,
    int? MaxParallelismOverride,
    DateOnly? StartDate = null,
    bool CompleteBarsOnly = false,
    int? RequestedBarCount = null,
    bool ExplicitLookback = false,
    bool IsCompact = false,
    AiChartBackground? ExplicitBackground = null,
    ParsedChartExtensionOptions? ExtensionOptions = null,
    bool SkipUnchanged = false,
    bool ExportIndicatorsSeparately = false,
    string? FileNameSuffix = null,
    ChartBackgroundSpec? ExplicitBackgroundSpec = null,
    IReadOnlyList<ChartImageToolSupport.ComparisonSeriesRawItem>? ComparisonSeries = null,
    IReadOnlyList<AiChartHorizontalLine>? HorizontalLines = null,
    string? SavedDrawingsTargetSymbol = null)
{
    public bool OverlayVolumeMA { get; init; }
}

internal sealed record ChartExportFailureSample(
    string Symbol,
    string TimeFrame,
    string Code,
    string Message);

internal sealed record ChartExportBatchResult(
    string? ManifestRelativeKey,
    int Requested,
    int Succeeded,
    int Skipped,
    int Failed,
    bool Aborted,
    bool ManifestWritten,
    string Style,
    string? StyleHash,
    string? ResolvedFontFamily,
    int Parallelism,
    IReadOnlyList<ChartExportFailureSample> Failures,
    bool FailuresTruncated,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string>? TypedImages = null)
{
    public int UnprocessedCount { get; init; }
    public IReadOnlyList<ChartExportExceptionTarget>? ExceptionTargets { get; init; }
    public long ResponseBudgetBytes { get; init; } = long.MaxValue;
}

/// <summary>Thin MCP/CLI adapter delegating batch PNG rendering and manifest writes to Core <see cref="ChartBatchExportService"/>.</summary>
internal sealed class ChartExportBatchEngine
{
    private const string CalculatorHint = "Use sa_calculate_indicators for this indicator.";

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly SymbolResolver _symbols;
    private readonly ITickerGroupResolver _groupResolver;
    private readonly CandleWindowLoader _loader;
    private readonly IndicatorRequestBinder _binder;
    private readonly IndicatorChainPlan _chain;
    private readonly McpLimits _limits;
    private readonly IChartExportWriteGateway _writeGateway;
    private readonly ErrorMessageSanitizer _sanitizer;
    private readonly IReadOnlyDrawingDocumentSource? _drawings;
    private readonly IReadOnlyChartAppearanceSource? _appearanceSource;
    private readonly IResourceBudgetCoordinator? _resourceBudget;

    public ChartExportBatchEngine(
        IReadOnlyStockAnalyzerGateway gateway,
        SymbolResolver symbols,
        ITickerGroupResolver groupResolver,
        IndicatorCatalog catalog,
        IndicatorSettingsBinder binder,
        IndicatorChainPlan chain,
        McpLimits limits,
        IChartExportWriteGateway writeGateway,
        ErrorMessageSanitizer sanitizer,
        IReadOnlyDrawingDocumentSource? drawings = null,
        IReadOnlyChartAppearanceSource? appearanceSource = null,
        IResourceBudgetCoordinator? resourceBudget = null)
    {
        _gateway = gateway;
        _symbols = symbols;
        _groupResolver = groupResolver;
        _loader = new CandleWindowLoader(gateway);
        _binder = new IndicatorRequestBinder(catalog, binder);
        _chain = chain;
        _limits = limits;
        _writeGateway = writeGateway;
        _sanitizer = sanitizer;
        _drawings = drawings;
        _appearanceSource = appearanceSource;
        _resourceBudget = resourceBudget;
    }

    internal static int ComputeParallelism(int width, int height, int? maxParallelismOverride, int maxConfiguredParallelism = 4)
    {
        using var fallbackBudget = new ResourceBudgetCoordinator();
        var limits = new ChartBatchExportLimits { MaxChartExportParallelism = maxConfiguredParallelism };
        return limits.ComputeParallelism(width, height, fallbackBudget, maxParallelismOverride);
    }

    public async Task<ChartExportBatchResult> ExecuteAsync(ChartExportBatchRequest request, CancellationToken cancellationToken)
    {
        long singleImageBytes = (long)request.Width * request.Height * 4L;
        if (singleImageBytes > ExportChartImagesTool.MaxSingleImageBufferBytes)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"Single image buffer ({singleImageBytes.ToString(CultureInfo.InvariantCulture)} bytes) exceeds the 64 MiB limit.",
                "width");
        }

        if (request.SkipUnchanged && request.Overwrite)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "'skipUnchanged' and 'overwrite' cannot both be true.",
                ChartImageToolSupport.SkipUnchangedArgument);
        }

        if (request.SkipUnchanged && request.ManifestMode == ChartExportManifestMode.Unique)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "'skipUnchanged' true requires 'manifestMode' 'Merge'.",
                "manifestMode");
        }

        Guid? parsedGroupId = null;
        if (request.GroupId is not null)
        {
            if (!Guid.TryParse(request.GroupId, out Guid groupId))
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'groupId' must be a valid Guid.", "groupId");
            }

            parsedGroupId = groupId;
        }

        var bindItems = new List<(JsonElement Item, string Path)>(request.OverlayItems.Count + request.OscillatorItems.Count);
        for (int i = 0; i < request.OverlayItems.Count; i++)
        {
            bindItems.Add((request.OverlayItems[i], $"overlays[{i}]"));
        }

        for (int i = 0; i < request.OscillatorItems.Count; i++)
        {
            bindItems.Add((request.OscillatorItems[i], $"oscillators[{i}]"));
        }

        var colorOverrides = new List<(string? ColorHex, IReadOnlyDictionary<string, string>? SeriesColors)>(bindItems.Count);
        var styleHashParams = new List<IReadOnlyList<KeyValuePair<string, string>>>(bindItems.Count);
        for (int i = 0; i < bindItems.Count; i++)
        {
            colorOverrides.Add(ChartImageToolSupport.ReadIndicatorColorOverrides(bindItems[i].Item, bindItems[i].Path));
            styleHashParams.Add(BuildStyleHashParameters(bindItems[i].Item));
        }

        var indicatorsByTimeFrame = new Dictionary<TimeFrame, IReadOnlyList<ChartBatchIndicatorInput>>(request.TimeFrames.Count);
        List<RequestedIndicator>? firstTfRequests = null;
        for (int t = 0; t < request.TimeFrames.Count; t++)
        {
            TimeFrame tf = request.TimeFrames[t];
            List<RequestedIndicator> tfRequests = _binder.Bind(bindItems, tf);
            _chain.Apply(tfRequests);
            firstTfRequests ??= tfRequests;
            var inputs = new List<ChartBatchIndicatorInput>(tfRequests.Count);
            for (int i = 0; i < tfRequests.Count; i++)
            {
                bool isOverlay = i < request.OverlayItems.Count;
                CheckDrawable(tfRequests[i], tfRequests, isOverlay);
                inputs.Add(new ChartBatchIndicatorInput(
                    Id: tfRequests[i].Id,
                    IndicatorTypeName: tfRequests[i].Entry.Type,
                    Settings: tfRequests[i].Settings,
                    IsOverlay: isOverlay,
                    ColorHexOverride: colorOverrides[i].ColorHex,
                    SeriesColorOverrides: colorOverrides[i].SeriesColors,
                    SourceId: tfRequests[i].SourceId,
                    SourceSeries: tfRequests[i].SourceSeries,
                    DynamicId: tfRequests[i].DynamicId,
                    Path: tfRequests[i].Path,
                    StyleHashParameters: styleHashParams[i],
                    TargetSymbol: ChartImageToolSupport.ComparisonTarget(bindItems[i].Item, "targetSymbol", bindItems[i].Path + ".targetSymbol", request.ComparisonSeries is not null))
                {
                    HasDisallowedVolumeInputOverrides = ChartImageToolSupport.HasDisallowedVolumeMAOverride(bindItems[i].Item),
                });
            }

            indicatorsByTimeFrame[tf] = inputs;
        }

        ParsedChartExtensionOptions ext = request.ExtensionOptions ?? new ParsedChartExtensionOptions(
            Preset: null,
            SeriesType: AiChartPrimarySeriesType.Candlestick,
            ExplicitSeriesType: false,
            Normalization: ChartNormalizationMode.None,
            ExplicitNormalization: false,
            MinBarsToRender: _limits.MinBarsToRenderNormalized,
            ExplicitMinBarsToRender: false,
            Baseline: null,
            ExplicitBaseline: false,
            Minimal: null,
            ExplicitMinimal: false,
            YAxisScaleMode: null,
            CompactVerticalPaddingPercent: null,
            ExplicitBackground: request.ExplicitBackground ?? (request.LightGrayBackground ? AiChartBackground.LightGray : null),
            ExplicitBackgroundSpec: request.ExplicitBackgroundSpec ?? (request.LightGrayBackground ? ChartBackgroundSpec.LightGray : (request.ExplicitBackground == AiChartBackground.Transparent ? ChartBackgroundSpec.Transparent : null)));

        if (request.OverlayVolumeMA)
        {
            ChartImageToolSupport.ValidateOverlayVolumeMA(
                request.IncludeVolume,
                request.ComparisonSeries is { Count: > 0 },
                ext,
                request.ExportIndicatorsSeparately,
                request.OverlayItems.Count,
                request.OscillatorItems,
                firstTfRequests!);
        }

        var coreExt = new ChartBatchExtensionOptions(
            Preset: ext.Preset,
            SeriesType: ext.SeriesType,
            ExplicitSeriesType: ext.ExplicitSeriesType,
            Normalization: ext.Normalization,
            ExplicitNormalization: ext.ExplicitNormalization,
            MinBarsToRender: ext.MinBarsToRender,
            ExplicitMinBarsToRender: ext.ExplicitMinBarsToRender,
            Baseline: ext.Baseline,
            ExplicitBaseline: ext.ExplicitBaseline,
            Minimal: ext.Minimal,
            ExplicitMinimal: ext.ExplicitMinimal,
            YAxisScaleMode: ext.YAxisScaleMode,
            CompactVerticalPaddingPercent: ext.CompactVerticalPaddingPercent,
            ExplicitBackground: ext.ExplicitBackground,
            ExplicitBackgroundSpec: ext.ExplicitBackgroundSpec,
            ChartType: ext.ChartType,
            TypedParameters: ext.TypedParameters);

        ChartBatchConflictPolicy conflictPolicy = request.Overwrite
            ? ChartBatchConflictPolicy.Overwrite
            : (request.SkipUnchanged ? ChartBatchConflictPolicy.SkipUnchangedMerge : ChartBatchConflictPolicy.SkipExisting);

        ChartBatchExportLimits coreLimits = BuildBatchLimits(_limits);
        IReadOnlyList<ChartBatchComparisonSeriesItem>? comparisonSeries = request.ComparisonSeries?
            .Select(item => new ChartBatchComparisonSeriesItem(item.RawSymbol, item.ChartType, item.Color, item.Visible))
            .ToArray();

        var coreRequest = new ChartBatchExportRequest
        {
            Symbols = request.ExplicitSymbols,
            GroupId = parsedGroupId,
            Offset = request.Offset,
            Limit = request.Limit,
            TimeFrames = request.TimeFrames,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            CompleteBarsOnly = request.CompleteBarsOnly,
            BarCount = request.BarCount,
            RequestedBarCount = request.RequestedBarCount,
            LookbackBars = request.LookbackBars,
            ExplicitLookback = request.ExplicitLookback,
            Width = request.Width,
            Height = request.Height,
            IsUserSettings = request.IsUserSettings,
            ThemeRequest = request.ThemeRequest,
            IncludeHeader = request.IncludeHeader,
            IncludeVolume = request.IncludeVolume,
            IncludeHistogram = request.IncludeHistogram,
            IncludeSavedDrawings = request.IncludeSavedDrawings,
            SavedDrawingsTargetSymbol = request.SavedDrawingsTargetSymbol,
            AllowUnregistered = request.AllowUnregistered,
            ConflictPolicy = conflictPolicy,
            ManifestMode = request.ManifestMode,
            ExportSubdir = request.ExportSubdir,
            FileNameSuffix = request.FileNameSuffix,
            ExportIndicatorsSeparately = request.ExportIndicatorsSeparately,
            IsCompact = request.IsCompact,
            EnforceBatchLimits = request.EnforceMcpBatchLimits,
            MaxParallelismOverride = request.MaxParallelismOverride,
            ExplicitBackground = request.ExplicitBackground,
            ExplicitBackgroundSpec = request.ExplicitBackgroundSpec,
            ExtensionOptions = coreExt,
            OverlayCount = request.OverlayItems.Count,
            IndicatorsByTimeFrame = indicatorsByTimeFrame,
            ComparisonSeries = comparisonSeries,
            HorizontalLines = request.HorizontalLines,
            OverlayVolumeMA = request.OverlayVolumeMA,
            Limits = coreLimits,
            TypedRowSerializer = SerializeTypedRow,
        };

        using ResourceBudgetCoordinator? fallbackBudget = _resourceBudget is null ? new ResourceBudgetCoordinator() : null;
        IResourceBudgetCoordinator effectiveBudget = _resourceBudget ?? fallbackBudget!;

        var coreService = new ChartBatchExportService(
            _gateway,
            _writeGateway,
            effectiveBudget,
            _appearanceSource,
            new McpGroupResolverAdapter(_groupResolver),
            new McpSymbolResolverAdapter(_symbols),
            new McpCandleLoaderAdapter(_loader),
            _drawings is null ? null : new McpDrawingProviderAdapter(_drawings),
            _sanitizer.Sanitize);

        // The caller-owned holder carries the immutable batch snapshot through resolver, loader and gateway reads.
        using var batchLookupScope = SymbolLookupSnapshotScope.Enter(SymbolLookupSnapshotScope.Current);
        ChartBatchExportResult coreResult;
        try
        {
            coreResult = await coreService.ExecuteAsync(coreRequest, progress: null, cancellationToken).ConfigureAwait(false);
        }
        catch (ChartBatchExportException ex)
        {
            throw MapCoreException(ex);
        }

        return MapBatchResult(coreResult);
    }

    private ChartExportBatchResult MapBatchResult(ChartBatchExportResult coreResult)
    {
        ChartExportFailureSample[] failures = coreResult.Failures
            .Select(f => new ChartExportFailureSample(f.Symbol, f.TimeFrame, MapFailureCode(f), f.Message))
            .ToArray();

        return new ChartExportBatchResult(
            ManifestRelativeKey: coreResult.ManifestRelativeKey,
            Requested: coreResult.Requested,
            Succeeded: coreResult.Succeeded,
            Skipped: coreResult.Skipped,
            Failed: coreResult.Failed,
            Aborted: coreResult.Aborted,
            ManifestWritten: coreResult.ManifestWritten,
            Style: coreResult.Style,
            StyleHash: coreResult.StyleHash,
            ResolvedFontFamily: coreResult.ResolvedFontFamily,
            Parallelism: coreResult.Parallelism,
            Failures: failures,
            FailuresTruncated: coreResult.FailuresTruncated,
            Warnings: coreResult.Warnings,
            TypedImages: coreResult.TypedImages)
        {
            UnprocessedCount = coreResult.Cancelled,
            ExceptionTargets = coreResult.ExceptionTargets,
            ResponseBudgetBytes = ToolExecutor.GetResponseByteBudget(_limits.MaxResponseBytes, _limits.MaxResponseTokens),
        };
    }

    private void CheckDrawable(RequestedIndicator request, IReadOnlyList<RequestedIndicator> requests, bool isOverlay)
    {
        var type = Enum.Parse<IndicatorType>(request.Entry.Type);
        string typePath = $"{request.Path}.type";
        if (request.Settings.ParameterObject is ICrossTickerParameter)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"{request.Entry.Type} compares two symbols and is not drawn in an image.",
                typePath,
                CalculatorHint);
        }

        if (AiChartUndrawableTypes.Contains(type))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"{request.Entry.Type} is drawn in a special way by the chart and cannot be drawn as a line in an image.",
                typePath,
                CalculatorHint);
        }

        if (_chain.NonCausalCauseOf(request, requests) is { } cause && !IsOmittedIchimokuChikou(type, request, cause))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Indicator '{cause.Origin.Id}' ({cause.Origin.Entry.Type}) looks ahead and cannot be drawn in an image.",
                $"{request.Path}.{cause.Argument}",
                CalculatorHint);
        }

        if (isOverlay && !request.Settings.IsOverlay)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"{request.Entry.Type} is not on the price scale; put it in oscillators.",
                typePath);
        }

        if (!isOverlay && request.Settings.IsOverlay)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"{request.Entry.Type} is on the price scale; put it in overlays.",
                typePath);
        }
    }

    private static bool IsOmittedIchimokuChikou(IndicatorType type, RequestedIndicator request, IndicatorChainPlan.NonCausalCause cause)
        => type == IndicatorType.Ichimoku
           && ReferenceEquals(cause.Origin, request)
           && cause.Argument == RequestedIndicator.TypeKey
           && request.SourceId is null
           && request.DynamicId is null;

    private static IReadOnlyList<KeyValuePair<string, string>> BuildStyleHashParameters(JsonElement item)
        => ChartImageToolSupport.ExtractStyleHashParameters(item);

    private static string SerializeTypedRow(string symbol, string timeFrameToken, string relativeKey, ChartImageSeriesMetadata typed)
        => ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("symbol", symbol);
            writer.WriteString("timeFrame", timeFrameToken);
            writer.WriteString("relativeKey", relativeKey);
            ChartImageToolSupport.WriteTypedSeries(writer, typed);
            writer.WriteEndObject();
        });

    private ChartBatchExportLimits BuildBatchLimits(McpLimits limits) => new()
    {
        MaxWidth = Math.Min(limits.MaxChartImageWidth, ChartBatchExportLimits.HardMaxWidth),
        MaxHeight = Math.Min(limits.MaxChartImageHeight, ChartBatchExportLimits.HardMaxHeight),
        ParallelWorkerBudgetBytes = ExportChartImagesTool.ParallelWorkerBudgetBytes,
        MaxChartExportParallelism = limits.MaxChartExportParallelism,
        MaxChartExportSymbols = limits.MaxChartExportSymbols,
        MaxChartExportImages = limits.MaxChartExportImages,
        MaxCompactChartExportImages = limits.MaxCompactChartExportImages,
        MaxChartExportGroupMembers = limits.MaxChartExportGroupMembers,
        MaxBatchTotalPixels = limits.MaxBatchTotalPixels,
        MaxCandlesPerRequest = limits.MaxCandlesPerRequest,
        MaxChartImageBars = limits.MaxChartImageBars,
        MinBarsToRenderNormalized = limits.MinBarsToRenderNormalized,
        MaxImageOverlays = limits.MaxImageOverlays,
        MaxImageSavedDrawings = limits.MaxImageSavedDrawings,
        MaxImageHorizontalLines = limits.MaxImageHorizontalLines,
        DefaultBaselineAboveColor = limits.DefaultBaselineAboveColor,
        DefaultBaselineBelowColor = limits.DefaultBaselineBelowColor,
        DefaultBaselineLineColor = limits.DefaultBaselineLineColor,
        CompactVerticalPaddingPercent = limits.CompactVerticalPaddingPercent,
        MinLineBarSpacingPx = limits.MinLineBarSpacingPx,
        MinCompactImageWidthPx = limits.MinCompactImageWidthPx,
        MinCompactImageHeightPx = limits.MinCompactImageHeightPx,
        CompactChartMaxPixels = limits.CompactChartMaxPixels,
        ChartImageFontFamily = limits.ChartImageFontFamily,
        TypedReplyBudgetCeilingBytes = ToolExecutor.GetResponseByteBudget(limits.MaxResponseBytes, limits.MaxResponseTokens),
    };

    private ToolException MapCoreException(ChartBatchExportException ex)
        => new(
            ex.ExternalCode ?? MapErrorCode(ex.ErrorCode),
            _sanitizer.Sanitize(ex.Message),
            ex.Parameter,
            ex.Hint,
            ex.DerivedFrom,
            ex.MissingReason) { ChartBatchEvidence = ex.BatchEvidence is { } evidence ? MapBatchResult(evidence) : null };

    private string MapFailureCode(ChartBatchFailureSample sample)
    {
        if (string.Equals(sample.Code, nameof(ChartBatchErrorCode.DataUnavailable), StringComparison.Ordinal))
        {
            return ToolErrorCodes.DataUnavailable;
        }

        if (string.Equals(sample.Code, nameof(ChartBatchErrorCode.InternalError), StringComparison.Ordinal))
        {
            return ToolErrorCodes.InternalError;
        }

        return string.IsNullOrEmpty(sample.Code) ? MapErrorCode(sample.ErrorCode) : sample.Code;
    }

    private static string MapErrorCode(ChartBatchErrorCode code) => code switch
    {
        ChartBatchErrorCode.InvalidArgument => ToolErrorCodes.InvalidArgument,
        ChartBatchErrorCode.UnsupportedTimeFrame => ToolErrorCodes.UnsupportedTimeFrame,
        ChartBatchErrorCode.TickerNotFound => ToolErrorCodes.SymbolNotFound,
        ChartBatchErrorCode.AmbiguousSymbol => ToolErrorCodes.InvalidArgument,
        ChartBatchErrorCode.DataUnavailable => ToolErrorCodes.DataUnavailable,
        ChartBatchErrorCode.GroupNotFound => ToolErrorCodes.GroupNotFound,
        ChartBatchErrorCode.LimitExceeded => ToolErrorCodes.LimitExceeded,
        ChartBatchErrorCode.IncompatibleAxisKind => ToolErrorCodes.IncompatibleAxisKind,
        ChartBatchErrorCode.NoComparableSeries => ToolErrorCodes.NoComparableSeries,
        ChartBatchErrorCode.InvalidIndicatorParameter => ToolErrorCodes.InvalidIndicatorParameter,
        ChartBatchErrorCode.InsufficientMarketData => ToolErrorCodes.InsufficientMarketData,
        ChartBatchErrorCode.ValidationFailed => ToolErrorCodes.InvalidArgument,
        _ => ToolErrorCodes.InternalError,
    };

    private static ChartBatchErrorCode MapToolErrorCodeToCore(string code) => code switch
    {
        ToolErrorCodes.InvalidArgument => ChartBatchErrorCode.InvalidArgument,
        ToolErrorCodes.UnsupportedTimeFrame => ChartBatchErrorCode.UnsupportedTimeFrame,
        ToolErrorCodes.SymbolNotFound => ChartBatchErrorCode.TickerNotFound,
        ToolErrorCodes.DataUnavailable => ChartBatchErrorCode.DataUnavailable,
        ToolErrorCodes.GroupNotFound => ChartBatchErrorCode.GroupNotFound,
        ToolErrorCodes.LimitExceeded => ChartBatchErrorCode.LimitExceeded,
        ToolErrorCodes.IncompatibleAxisKind => ChartBatchErrorCode.IncompatibleAxisKind,
        ToolErrorCodes.NoComparableSeries => ChartBatchErrorCode.NoComparableSeries,
        ToolErrorCodes.InvalidIndicatorParameter => ChartBatchErrorCode.InvalidIndicatorParameter,
        ToolErrorCodes.InsufficientMarketData => ChartBatchErrorCode.InsufficientMarketData,
        _ => ChartBatchErrorCode.InternalError,
    };

    private static ChartBatchExportException ToCoreException(ToolException ex)
        => new(
            MapToolErrorCodeToCore(ex.Code),
            ex.Message,
            ex.Parameter,
            ex.Hint,
            ex.DerivedFrom,
            ex.MissingReason,
            ex.Code,
            ex);

    private sealed class McpGroupResolverAdapter(ITickerGroupResolver inner) : ITickerGroupResolver
    {
        public Task<GroupMembers> ResolveAsync(Guid groupId, int maxFilterEvaluationSymbols, CancellationToken cancellationToken = default)
            => ResolveSavedAsync(groupId, maxFilterEvaluationSymbols, cancellationToken);

        public async Task<GroupMembers> ResolveSavedAsync(Guid groupId, int maxFilterEvaluationSymbols, CancellationToken cancellationToken = default)
        {
            ResolvedGroup resolved = await GroupMembersLookup.ResolveAsync(
                inner,
                groupId.ToString("D"),
                "groupId",
                maxFilterEvaluationSymbols,
                cancellationToken).ConfigureAwait(false);
            return resolved.Members;
        }
    }

    private sealed class McpSymbolResolverAdapter(SymbolResolver symbols) : IChartBatchSymbolResolver
    {
        // The adapter belongs to one ChartExportBatchEngine execution. An AsyncLocal scope entered
        // in GetSnapshotAsync would be restored when the async call returns to the workers' caller.
        private SymbolLookupSnapshot? _snapshot;

        public async Task<IChartBatchSymbolSnapshot> GetSnapshotAsync(CancellationToken cancellationToken)
        {
            try
            {
                _snapshot = await symbols.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
                SymbolLookupSnapshotScope.TryPublish(_snapshot);
                return new McpSnapshotAdapter(_snapshot);
            }
            catch (ToolException ex)
            {
                throw ToCoreException(ex);
            }
        }

        public void ValidateShape(string rawSymbol, string parameterName)
        {
            try
            {
                _ = SymbolResolver.ValidateShapePreservingAmbiguous(rawSymbol, parameterName);
            }
            catch (ToolException ex)
            {
                throw ToCoreException(ex);
            }
        }

        public async Task<ChartBatchResolvedSymbol> ResolveAsync(string rawSymbol, string parameterName, bool allowUnregistered, CancellationToken cancellationToken)
        {
            try
            {
                using var scope = SymbolLookupSnapshotScope.Enter(_snapshot);
                ResolvedSymbol resolved = await symbols.ResolveAsync(rawSymbol, parameterName, allowUnregistered, cancellationToken).ConfigureAwait(false);
                return new ChartBatchResolvedSymbol(resolved.Symbol, resolved.IsRegistered);
            }
            catch (ToolException ex)
            {
                throw ToCoreException(ex);
            }
        }

        public string FormatOffListWarning(IReadOnlyList<string> unregisteredSymbols)
            => SymbolResolver.OffListWarning(unregisteredSymbols);

        private sealed class McpSnapshotAdapter(SymbolLookupSnapshot snapshot) : IChartBatchSymbolSnapshot
        {
            public ChartBatchSymbolClassification Classify(string rawSymbol)
            {
                SymbolClassification c = snapshot.Classify(rawSymbol);
                return new ChartBatchSymbolClassification(c.CanonicalSymbol, IsAmbiguous: false, c.IsSynthetic);
            }

            public void Dispose() { }
        }
    }

    private sealed class McpCandleLoaderAdapter(CandleWindowLoader loader) : IChartBatchCandleLoader
    {
        public async Task<DateOnly?> GetLatestDailyDateAsync(string symbol, CancellationToken cancellationToken)
        {
            try
            {
                return await loader.GetLatestDailyDateAsync(symbol, cancellationToken).ConfigureAwait(false);
            }
            catch (ToolException ex)
            {
                throw ToCoreException(ex);
            }
        }

        public async Task<ChartBatchCandleWindow> LoadInRangeAsync(
            string symbol,
            TimeFrame timeFrame,
            DateOnly? startDate,
            DateOnly? endDate,
            int? barCount,
            int loadCount,
            int effectiveMaxBars,
            bool explicitLookback,
            bool completeBarsOnly,
            CancellationToken cancellationToken,
            DateOnly? knownLatestDailyDate = null)
        {
            try
            {
                CandleRangeWindowResult window = await loader.LoadInRangeAsync(
                    symbol,
                    timeFrame,
                    startDate,
                    endDate,
                    barCount,
                    loadCount,
                    effectiveMaxBars,
                    explicitLookback,
                    completeBarsOnly,
                    cancellationToken,
                    knownLatestDailyDate).ConfigureAwait(false);
                return new ChartBatchCandleWindow(
                    window.LoadedBars,
                    window.WindowStart,
                    window.DrawnCount,
                    window.SourceDailyAsOf,
                    window.EffectiveEndDate,
                    window.DroppedPartialLastBar,
                    window.DerivedFrom);
            }
            catch (ToolException ex)
            {
                throw ToCoreException(ex);
            }
        }
    }

    private sealed class McpDrawingProviderAdapter(IReadOnlyDrawingDocumentSource drawings) : IChartBatchDrawingProvider
    {
        public async Task<IReadOnlyList<AiChartDrawing>> LoadDrawingsAsync(
            string symbol,
            TimeFrame timeFrame,
            IReadOnlyList<DateTime> loadedTimestamps,
            int windowStart,
            int maxDrawings,
            DateOnly? endDate,
            IList<string> warnings,
            CancellationToken cancellationToken)
        {
            DrawingDocumentReadResult read;
            try
            {
                read = await drawings.ReadAsync(symbol, timeFrame, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException)
            {
                throw new ChartBatchExportException(
                    ChartBatchErrorCode.DataUnavailable,
                    "The drawing file is temporarily unreadable.",
                    externalCode: ToolErrorCodes.DataUnavailable);
            }

            var notes = new List<string>();
            var warnList = warnings as List<string> ?? new List<string>(warnings);
            IReadOnlyList<ImageSavedDrawing> selected = ImageSavedDrawings.Select(
                read,
                loadedTimestamps,
                windowStart,
                maxDrawings,
                endDate,
                notes,
                warnList).Drawings;
            if (!ReferenceEquals(warnList, warnings))
            {
                for (int i = 0; i < warnList.Count; i++)
                {
                    if (!warnings.Contains(warnList[i]))
                    {
                        warnings.Add(warnList[i]);
                    }
                }
            }

            return selected.Select(d => d.Drawing).ToList();
        }
    }
}
