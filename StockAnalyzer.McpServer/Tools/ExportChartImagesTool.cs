using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.McpServer.Catalog;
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
    internal const long MaxSingleImageBufferBytes = 67_108_864L; // 64 MiB (4096 * 4096 * 4)
    internal const long ParallelWorkerBudgetBytes = 268_435_456L; // 256 MiB
    internal const int MaxFailureSamples = 20;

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
        IReadOnlyChartAppearanceSource? appearanceSource = null)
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
            appearanceSource);
    }

    public string Name => ToolName;

    public string Description =>
        $"Exports batch PNG charts ({ChartRenderProfile.UserSettingsStyleName} or {AiChartImageStyle.Name}) with sparklines, date range, incremental skip, and manifest. Opt-in write tool. " +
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
            ToolSchema indicator = ToolSchema.Object()
                .String("id", "Unique id for legend and panel.", required: true)
                .String("type", "Indicator type from sa_get_capabilities.", required: true)
                .FreeObject("parameters", "Parameter map by name, e.g. {\"Period\":25}.")
                .String("priceSource", "Input price field (default: indicator default).", allowedValues: Enum.GetNames<PriceType>())
                .String("sourceIndicatorId", "Source indicator id for chaining.")
                .String("sourceOutputSeriesName", "Source indicator output series name.")
                .String("dynamicPeriodIndicatorId", "Adaptive period source indicator id.")
                .String("dynamicPeriodOutputSeriesName", "Adaptive period output series name.")
                .String(ColorArgument, "Optional hex color (#RRGGBB or #AARRGGBB).")
                .FreeObject(SeriesColorsArgument, "Optional series-to-hex color map.");

            return ToolSchema.Object()
                .StringArray(SymbolsArgument, $"Symbols to export (exclusive with groupId; max {effectiveMaxSymbols}).", minItems: 1)
                .String(GroupIdArgument, "Saved ticker group Guid (exclusive with symbols).")
                .Integer(OffsetArgument, "Zero-based offset into sorted groupId members.", defaultValue: 0, minimum: 0)
                .Integer(LimitArgument, "Maximum groupId members to export.", defaultValue: _limits.MaxChartExportSymbols, minimum: 1, maximum: effectiveMaxSymbols)
                .StringArray(TimeFramesArgument, $"Timeframes to export ({ToolArgs.SupportedTimeFrameNames}). Default [\"D1\"].", minItems: 1)
                .String(StartDateArgument, $"First bar date ({ToolJson.DateFormat}, exclusive with barCount).")
                .String(EndDateArgument, $"Last bar date ({ToolJson.DateFormat}, inclusive). Default latest.")
                .Boolean(CompleteBarsOnlyArgument, "Drop partial trailing W1/MN1 bar. Default false.")
                .Integer(
                    BarCountArgument,
                    $"Bars to draw up to endDate (max {McpLimitsContract.EffectiveMaxChartImageBars(_limits)}).",
                    defaultValue: McpLimitsContract.EffectiveDefaultChartImageBars(_limits),
                    minimum: 1,
                    maximum: McpLimitsContract.EffectiveMaxChartImageBars(_limits))
                .Integer(
                    LookbackArgument,
                    $"Stored bars loaded for indicator calculations (max {_limits.MaxCandlesPerRequest}).",
                    defaultValue: _limits.MaxCandlesPerRequest,
                    minimum: 1,
                    maximum: _limits.MaxCandlesPerRequest)
                .Integer(WidthArgument, "Image width in pixels.", defaultValue: _limits.DefaultChartImageWidth, minimum: _limits.MinCompactImageWidthPx, maximum: _limits.MaxChartImageWidth)
                .Integer(HeightArgument, "Image height in pixels.", defaultValue: _limits.DefaultChartImageHeight, minimum: _limits.MinCompactImageHeightPx, maximum: _limits.MaxChartImageHeight)
                .Number(AspectRatioPer100Argument, "Aspect ratio R as Width 100 : Height R (10..1000).", minimum: ChartImageExportLimits.MinAspectRatioPercent, maximum: ChartImageExportLimits.MaxAspectRatioPercent)
                .String(StyleArgument, "Chart style. Default UserSettings.", allowedValues: new[] { ChartRenderProfile.UserSettingsStyleName, AiChartImageStyle.Name })
                .String(BackgroundArgument, "Background: White, LightGray, or Transparent (UserSettings).", allowedValues: ChartImageToolSupport.AllowedBackgroundValues)
                .String(ThemeModeArgument, "Theme for UserSettings. Default Current.", allowedValues: new[] { ThemeModeCurrent, ThemeModeDark, ThemeModeLight })
                .Boolean(IncludeHeaderArgument, "Draw header band (UserSettings default true).")
                .Boolean(IncludeVolumeArgument, "Draw volume panel. Default true (false for Sparkline/None).")
                .Boolean(IncludeHistogramArgument, "Draw oscillator histogram bars. Default false.")
                .Boolean(IncludeSavedDrawingsArgument, "Draw saved user chart drawings. Default false.")
                .String(PresetArgument, "Layout preset (Sparkline; UserSettings only).", allowedValues: ChartImageToolSupport.AllowedPresetValues)
                .String(SeriesTypeArgument, "Primary series: Candlestick, CloseLine, CloseArea, None.", allowedValues: ChartImageToolSupport.AllowedSeriesTypeValues)
                .String(NormalizeArgument, "Normalization: None, Index100, PercentChange.", allowedValues: ChartImageToolSupport.AllowedNormalizeValues)
                .Integer(MinBarsToRenderArgument, "Minimum bars for normalized series (2..60).", defaultValue: _limits.MinBarsToRenderNormalized, minimum: 2, maximum: 60)
                .NestedObject(BaselineArgument, "Horizontal baseline split options.", ChartImageToolSupport.BuildBaselineSchema())
                .NestedObject(MinimalArgument, "Chrome visibility and outer padding options.", ChartImageToolSupport.BuildMinimalSchema())
                .String(YAxisScaleModeArgument, "Standalone indicator Y-axis: IndicatorAuto or PriceRange.", allowedValues: ChartImageToolSupport.AllowedYAxisScaleModeValues)
                .Number(CompactVerticalPaddingPercentArgument, "Compact vertical padding percent (0..20).", minimum: 0m, maximum: 20m)
                .ObjectArray(OverlaysArgument, $"Price-scale overlay indicators (max {_limits.MaxImageOverlays}).", indicator)
                .ObjectArray(OscillatorsArgument, $"Oscillator panel indicators (max {AiChartImageStyle.MaxOscillatorPanels}).", indicator)
                .String(ExportSubdirArgument, "Optional relative subdirectory below chart exports root.")
                .Boolean(OverwriteArgument, "Overwrite existing PNG files when true. Default false.")
                .Boolean(SkipUnchangedArgument, "Skip unchanged PNGs via manifest and latest daily date. Default false.")
                .Boolean(ExportIndicatorsSeparatelyArgument, "Export each indicator as a standalone PNG. Default false.")
                .String(FileNameSuffixArgument, "Optional filename suffix (max 32 sanitized chars).")
                .String(ManifestModeArgument, "Manifest mode: Unique (default) or Merge.", allowedValues: new[] { ManifestModeUnique, ManifestModeMerge })
                .Boolean(SymbolResolver.AllowUnregisteredArgument, "Accept unregistered symbols with stored daily bars. Default false.")
                .Build();
        }
    }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        ChartExportBatchRequest request = ParseMcpArguments(arguments);
        ChartExportBatchResult result = await _engine.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        return SerializeBatchResult(result);
    }

    internal static string SerializeBatchResult(ChartExportBatchResult result)
        => ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            if (result.ManifestRelativeKey is not null)
            {
                writer.WriteString("manifestRelativeKey", result.ManifestRelativeKey);
            }
            else
            {
                writer.WriteNull("manifestRelativeKey");
            }

            writer.WriteNumber("requested", result.Requested);
            writer.WriteNumber("succeeded", result.Succeeded);
            writer.WriteNumber("skipped", result.Skipped);
            writer.WriteNumber("failed", result.Failed);
            writer.WriteBoolean("aborted", result.Aborted);
            writer.WriteBoolean("manifestWritten", result.ManifestWritten);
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

    private ChartExportBatchRequest ParseMcpArguments(JsonElement arguments)
    {
        bool hasSymbols = ToolArgs.HasNonNullProperty(arguments, SymbolsArgument, out JsonElement symbolsEl);
        string? groupId = ToolArgs.String(arguments, GroupIdArgument);
        if (hasSymbols == (groupId is not null))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Provide exactly one of '{SymbolsArgument}' or '{GroupIdArgument}'.",
                hasSymbols ? GroupIdArgument : SymbolsArgument);
        }

        long? offsetArg = ToolArgs.Integer(arguments, OffsetArgument);
        long? limitArg = ToolArgs.Integer(arguments, LimitArgument);
        if (hasSymbols && (offsetArg is not null || limitArg is not null))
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
        bool includeHistogram = ToolArgs.Boolean(arguments, IncludeHistogramArgument) ?? false;
        bool includeSavedDrawings = ToolArgs.Boolean(arguments, IncludeSavedDrawingsArgument) ?? false;
        bool overwrite = ToolArgs.Boolean(arguments, OverwriteArgument) ?? false;
        bool skipUnchanged = ToolArgs.Boolean(arguments, SkipUnchangedArgument) ?? false;
        bool exportIndicatorsSeparately = ToolArgs.Boolean(arguments, ExportIndicatorsSeparatelyArgument) ?? false;
        string? fileNameSuffix = ToolArgs.String(arguments, FileNameSuffixArgument);

        string? styleRaw = ToolArgs.String(arguments, StyleArgument);
        bool isUserSettings = ChartImageToolSupport.ParseStyle(styleRaw, defaultUserSettings: true);
        string? backgroundRaw = ToolArgs.String(arguments, BackgroundArgument);
        AiChartBackground? explicitBackground = ChartImageToolSupport.ParseBackground(backgroundRaw, isUserSettings);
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
            isBatchExport: true);

        (ChartAppearanceThemeRequest themeRequest, bool effectiveIncludeHeader) = ChartImageToolSupport.ResolveStyleOptions(
            isUserSettings,
            backgroundRaw,
            themeModeRaw,
            includeHeaderArg,
            ext.Preset);

        bool includeVolume = explicitIncludeVolume
            ?? (ext.SeriesType == AiChartPrimarySeriesType.None || ext.Preset == AiChartPreset.Sparkline ? false : true);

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
            FileNameSuffix: fileNameSuffix);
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
    string? FileNameSuffix = null);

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
    IReadOnlyList<string> Warnings);

internal sealed class ChartExportBatchEngine
{
    private const string DefaultResolvedFontFamily = "system-default";
    private const string HeaderBrand = "StockAnalyzer";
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
        IReadOnlyChartAppearanceSource? appearanceSource = null)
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
    }

    public async Task<ChartExportBatchResult> ExecuteAsync(ChartExportBatchRequest request, CancellationToken cancellationToken)
    {
        // 1. Validate single-image buffer guard (64 MiB), skip/overwrite matrix, suffix, and base geometry.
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

        if (request.ExportSubdir is not null && !ChartExportPathValidator.TryValidateSubdir(request.ExportSubdir, out _, out string? subdirError))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, subdirError ?? "Invalid exportSubdir.", "exportSubdir");
        }

        if (request.FileNameSuffix is not null)
        {
            try
            {
                _ = ChartExportPathValidator.SanitizeFileNameSuffix(request.FileNameSuffix);
            }
            catch (ArgumentException ex)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, ex.Message, ChartImageToolSupport.FileNameSuffixArgument);
            }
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
            ExplicitBackground: request.ExplicitBackground ?? (request.LightGrayBackground ? AiChartBackground.LightGray : null));

        int? effectiveRequestedBarCount = request.StartDate.HasValue
            ? null
            : (request.RequestedBarCount ?? request.BarCount);

        // 2. Bind and validate indicators upfront before loading any market data or appearance files.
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
        for (int i = 0; i < bindItems.Count; i++)
        {
            colorOverrides.Add(ChartImageToolSupport.ReadIndicatorColorOverrides(bindItems[i].Item, bindItems[i].Path));
        }

        var boundByTimeFrame = new Dictionary<TimeFrame, List<RequestedIndicator>>();
        for (int t = 0; t < request.TimeFrames.Count; t++)
        {
            TimeFrame tf = request.TimeFrames[t];
            List<RequestedIndicator> tfRequests = _binder.Bind(bindItems, tf);
            _chain.Apply(tfRequests);
            for (int i = 0; i < tfRequests.Count; i++)
            {
                CheckDrawable(tfRequests[i], tfRequests, isOverlay: i < request.OverlayItems.Count);
            }

            boundByTimeFrame[tf] = tfRequests;
        }

        // Validate base layout geometry when bar count is known upfront.
        AiChartLayoutOptions? precheckLayoutOptions = ChartImageToolSupport.BuildLayoutOptions(
            ext,
            request.IsUserSettings,
            request.IsCompact,
            snapshot: null,
            _limits,
            effectiveRequestedBarCount,
            request.IncludeHeader);

        if (effectiveRequestedBarCount.HasValue && ext.SeriesType != AiChartPrimarySeriesType.None)
        {
            int oscPanels = request.ExportIndicatorsSeparately ? 0 : request.OscillatorItems.Count;
            CheckSize(request.Width, request.Height, effectiveRequestedBarCount.Value, request.IncludeVolume, oscPanels, headerHeightPx: 0, precheckLayoutOptions);
        }

        // 3. Resolve target symbol list (symbols XOR groupId).
        List<string> rawSymbols = await ResolveTargetSymbolsAsync(request, cancellationToken).ConfigureAwait(false);
        string styleName = request.IsUserSettings ? ChartRenderProfile.UserSettingsStyleName : AiChartImageStyle.Name;
        string? resolvedFontFamily = request.IsUserSettings
            ? (string.IsNullOrWhiteSpace(_limits.ChartImageFontFamily) ? DefaultResolvedFontFamily : _limits.ChartImageFontFamily.Trim())
            : null;
        int parallelism = ComputeParallelism(request.Width, request.Height, request.MaxParallelismOverride, _limits.MaxChartExportParallelism);

        if (rawSymbols.Count == 0)
        {
            return new ChartExportBatchResult(
                ManifestRelativeKey: null,
                Requested: 0,
                Succeeded: 0,
                Skipped: 0,
                Failed: 0,
                Aborted: false,
                ManifestWritten: false,
                Style: styleName,
                StyleHash: null,
                ResolvedFontFamily: resolvedFontFamily,
                Parallelism: parallelism,
                Failures: Array.Empty<ChartExportFailureSample>(),
                FailuresTruncated: false,
                Warnings: Array.Empty<string>());
        }

        // Validate, canonicalize, and deduplicate symbols preserving first-seen order before batch limit checks.
        var dedupedSymbols = new List<string>(rawSymbols.Count);
        var seenSymbols = new HashSet<string>(StringComparer.Ordinal);
        if (request.ExplicitSymbols is not null)
        {
            for (int i = 0; i < rawSymbols.Count; i++)
            {
                string canonical = SymbolResolver.Canonical(rawSymbols[i], $"symbols[{i}]");
                if (seenSymbols.Add(canonical))
                {
                    dedupedSymbols.Add(canonical);
                }
            }
        }
        else
        {
            for (int i = 0; i < rawSymbols.Count; i++)
            {
                string symbol = rawSymbols[i];
                if (seenSymbols.Add(symbol))
                {
                    dedupedSymbols.Add(symbol);
                }
            }
        }

        rawSymbols = dedupedSymbols;

        bool includeMainChart = !request.ExportIndicatorsSeparately || ext.SeriesType != AiChartPrimarySeriesType.None;
        int imagesPerSymbolTimeFrame = request.ExportIndicatorsSeparately
            ? (ext.SeriesType == AiChartPrimarySeriesType.None ? bindItems.Count : 1 + bindItems.Count)
            : 1;
        long imageCountLong = (long)rawSymbols.Count * request.TimeFrames.Count * imagesPerSymbolTimeFrame;

        if (request.EnforceMcpBatchLimits)
        {
            int maxSymbols = request.IsCompact
                ? Math.Max(_limits.MaxChartExportSymbols, _limits.MaxCompactChartExportImages)
                : _limits.MaxChartExportSymbols;
            if (rawSymbols.Count > maxSymbols)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Symbol count ({rawSymbols.Count}) exceeds limit ({maxSymbols}).",
                    request.GroupId is not null ? "limit" : "symbols");
            }

            int maxImages = request.IsCompact ? _limits.MaxCompactChartExportImages : _limits.MaxChartExportImages;
            if (imageCountLong > maxImages)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Requested image count ({imageCountLong.ToString(CultureInfo.InvariantCulture)}) exceeds limit ({maxImages}).",
                    "timeFrames");
            }

            long totalPixels;
            try
            {
                totalPixels = checked(imageCountLong * request.Width * request.Height);
            }
            catch (OverflowException)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Total batch pixels exceeds the {_limits.MaxBatchTotalPixels.ToString(CultureInfo.InvariantCulture)} pixel limit.",
                    "width");
            }

            if (totalPixels > _limits.MaxBatchTotalPixels)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Total batch pixels ({totalPixels.ToString(CultureInfo.InvariantCulture)}) exceeds the {_limits.MaxBatchTotalPixels.ToString(CultureInfo.InvariantCulture)} pixel limit.",
                    "width");
            }
        }

        int requestedCount;
        try
        {
            requestedCount = checked((int)imageCountLong);
        }
        catch (OverflowException)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                "Requested image count exceeds the maximum supported batch size.",
                "timeFrames");
        }

        // Pre-flight filename collision check (OrdinalIgnoreCase) before writing any file (spec section 5.3).
        List<RequestedIndicator> firstTfBound = boundByTimeFrame[request.TimeFrames[0]];
        ValidatePlannedFileNameCollisions(rawSymbols, request, ext, firstTfBound, requestedCount);

        // 4. Load UserSettings appearance snapshot ONCE per batch (0 times for AiRecognitionV1).
        ChartAppearanceSnapshot? appearanceSnapshot = null;
        var warnings = new List<string>();
        if (request.IsUserSettings)
        {
            if (_appearanceSource is null)
            {
                throw new ToolException(
                    ToolErrorCodes.DataUnavailable,
                    "User chart appearance settings source is not available in this server.",
                    hint: $"Use style '{AiChartImageStyle.Name}'.");
            }

            try
            {
                appearanceSnapshot = await _appearanceSource.LoadSnapshotAsync(request.ThemeRequest, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException)
            {
                throw new ToolException(
                    ToolErrorCodes.DataUnavailable,
                    "User chart appearance settings could not be read.",
                    hint: $"Check user chart appearance settings files, or use style '{AiChartImageStyle.Name}'.");
            }

            AddUniqueWarnings(warnings, appearanceSnapshot.Warnings);

            AiChartBackground probeBackground = ChartImageToolSupport.ResolveEffectiveBackground(
                isUserSettings: true,
                ext.ExplicitBackground,
                appearanceSnapshot);

            using (ChartRenderProfile probeProfile = ChartRenderProfile.CreateUserSettings(
                       appearanceSnapshot,
                       _limits.ChartImageFontFamily,
                       request.IncludeHeader,
                       probeBackground))
            {
                if (probeProfile.HeaderHeightPx > 0 && effectiveRequestedBarCount.HasValue && ext.SeriesType != AiChartPrimarySeriesType.None)
                {
                    AiChartLayoutOptions? probeLayout = ChartImageToolSupport.BuildLayoutOptions(
                        ext,
                        isUserSettings: true,
                        request.IsCompact,
                        appearanceSnapshot,
                        _limits,
                        effectiveRequestedBarCount,
                        request.IncludeHeader);
                    int oscPanels = request.ExportIndicatorsSeparately ? 0 : request.OscillatorItems.Count;
                    CheckSize(request.Width, request.Height, effectiveRequestedBarCount.Value, request.IncludeVolume, oscPanels, probeProfile.HeaderHeightPx, probeLayout);
                }
            }
        }

        AiChartBackground effectiveBackground = ChartImageToolSupport.ResolveEffectiveBackground(
            request.IsUserSettings,
            ext.ExplicitBackground,
            appearanceSnapshot);

        // Phase 0: Read existing manifest snapshot under standalone manifest lock when skipUnchanged is true.
        Dictionary<string, ChartExportManifestEntry>? existingManifestEntries = null;
        if (request.SkipUnchanged)
        {
            ChartExportManifestSnapshot snapshot = await _writeGateway
                .ReadManifestSnapshotAsync(request.ExportSubdir, manifestFileName: null, cancellationToken)
                .ConfigureAwait(false);

            if (snapshot.Status is ChartExportManifestReadStatus.Corrupt or ChartExportManifestReadStatus.SizeLimitExceeded)
            {
                throw new ToolException(
                    ToolErrorCodes.DataUnavailable,
                    _sanitizer.Sanitize(snapshot.ErrorMessage ?? "Existing manifest is corrupt or exceeds the size limit."),
                    hint: "Repair the existing manifest or run with overwrite: true.");
            }

            if (snapshot.Status == ChartExportManifestReadStatus.Found && snapshot.Document is not null)
            {
                existingManifestEntries = new Dictionary<string, ChartExportManifestEntry>(StringComparer.Ordinal);
                for (int i = 0; i < snapshot.Document.Entries.Count; i++)
                {
                    ChartExportManifestEntry entry = snapshot.Document.Entries[i];
                    existingManifestEntries[entry.RelativeKey] = entry;
                }
            }
        }

        // 5. Build deterministic work queue in (symbol, timeFrame) order.
        int unitCount;
        try
        {
            unitCount = checked(rawSymbols.Count * request.TimeFrames.Count);
        }
        catch (OverflowException)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                "Requested symbol and timeFrame combinations exceed the maximum supported batch size.",
                "timeFrames");
        }
        var workItems = new List<(int UnitIndex, string RawSymbol, TimeFrame TimeFrame)>(unitCount);
        int unitIdx = 0;
        for (int s = 0; s < rawSymbols.Count; s++)
        {
            for (int t = 0; t < request.TimeFrames.Count; t++)
            {
                workItems.Add((unitIdx++, rawSymbols[s], request.TimeFrames[t]));
            }
        }

        var entriesByUnit = new List<ChartExportManifestEntry>?[unitCount];
        var warningsLock = new object();
        var failuresLock = new object();
        var failures = new List<ChartExportFailureSample>();
        int totalFailures = 0;
        int succeeded = 0;
        int skipped = 0;
        int failed = 0;
        int abortedFlag = 0;
        string? abortReason = null;

        var queue = new ConcurrentQueue<(int UnitIndex, string RawSymbol, TimeFrame TimeFrame)>(workItems);
        int workerCount = Math.Min(parallelism, workItems.Count);
        using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        Task[] workers = new Task[workerCount];
        for (int w = 0; w < workerCount; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                ChartRenderProfile? workerProfile = null;
                try
                {
                    workerProfile = request.IsUserSettings
                        ? ChartRenderProfile.CreateUserSettings(
                            appearanceSnapshot!,
                            _limits.ChartImageFontFamily,
                            request.IncludeHeader,
                            effectiveBackground)
                        : ChartRenderProfile.CreateAiRecognitionV1(effectiveBackground);

                    while (!batchCts.IsCancellationRequested && queue.TryDequeue(out var item))
                    {
                        try
                        {
                            List<WorkItemOutcome> outcomes = await ProcessSymbolTimeFrameAsync(
                                item.RawSymbol,
                                item.TimeFrame,
                                request,
                                ext,
                                effectiveBackground,
                                effectiveRequestedBarCount,
                                includeMainChart,
                                bindItems,
                                colorOverrides,
                                boundByTimeFrame[item.TimeFrame],
                                appearanceSnapshot,
                                workerProfile,
                                existingManifestEntries,
                                styleName,
                                batchCts.Token).ConfigureAwait(false);

                            var unitEntries = new List<ChartExportManifestEntry>(outcomes.Count);
                            for (int o = 0; o < outcomes.Count; o++)
                            {
                                WorkItemOutcome outcome = outcomes[o];
                                unitEntries.Add(outcome.ManifestEntry);

                                if (outcome.Warnings.Count > 0)
                                {
                                    lock (warningsLock)
                                    {
                                        AddUniqueWarnings(warnings, outcome.Warnings);
                                    }
                                }

                                if (outcome.Status == ChartExportWriteStatus.Succeeded)
                                {
                                    Interlocked.Increment(ref succeeded);
                                }
                                else if (outcome.Status == ChartExportWriteStatus.Skipped)
                                {
                                    Interlocked.Increment(ref skipped);
                                }
                                else
                                {
                                    Interlocked.Increment(ref failed);
                                    RecordFailure(
                                        failures,
                                        failuresLock,
                                        ref totalFailures,
                                        outcome.Failure ?? new ChartExportFailureSample(
                                            item.RawSymbol,
                                            item.TimeFrame.ToString(),
                                            ToolErrorCodes.InternalError,
                                            "Export failed."));
                                }
                            }

                            entriesByUnit[item.UnitIndex] = unitEntries;
                        }
                        catch (OperationCanceledException)
                        {
                            if (Interlocked.CompareExchange(ref abortedFlag, 1, 0) == 0)
                            {
                                abortReason = cancellationToken.IsCancellationRequested
                                    ? "Batch export was cancelled."
                                    : "Batch export was aborted.";
                            }

                            batchCts.Cancel();
                            break;
                        }
                        catch (AiChartRenderException ex)
                        {
                            string safeMessage = _sanitizer.Sanitize(ex.Message);
                            List<ChartExportManifestEntry> unitEntries = BuildUnitFailureEntries(
                                item.RawSymbol,
                                item.TimeFrame,
                                request,
                                ext,
                                boundByTimeFrame[item.TimeFrame],
                                styleName,
                                ex.ErrorCode);
                            entriesByUnit[item.UnitIndex] = unitEntries;
                            for (int f = 0; f < unitEntries.Count; f++)
                            {
                                Interlocked.Increment(ref failed);
                                RecordFailure(
                                    failures,
                                    failuresLock,
                                    ref totalFailures,
                                    new ChartExportFailureSample(item.RawSymbol, item.TimeFrame.ToString(), ex.ErrorCode, safeMessage));
                            }
                        }
                        catch (ToolException ex)
                        {
                            string safeMessage = _sanitizer.Sanitize(ex.Message);
                            List<ChartExportManifestEntry> unitEntries = BuildUnitFailureEntries(
                                item.RawSymbol,
                                item.TimeFrame,
                                request,
                                ext,
                                boundByTimeFrame[item.TimeFrame],
                                styleName,
                                ex.Code);
                            entriesByUnit[item.UnitIndex] = unitEntries;
                            for (int f = 0; f < unitEntries.Count; f++)
                            {
                                Interlocked.Increment(ref failed);
                                RecordFailure(
                                    failures,
                                    failuresLock,
                                    ref totalFailures,
                                    new ChartExportFailureSample(item.RawSymbol, item.TimeFrame.ToString(), ex.Code, safeMessage));
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                        {
                            string safeMessage = _sanitizer.Sanitize(ex.Message);
                            if (Interlocked.CompareExchange(ref abortedFlag, 1, 0) == 0)
                            {
                                abortReason = safeMessage;
                            }

                            List<ChartExportManifestEntry> unitEntries = BuildUnitFailureEntries(
                                item.RawSymbol,
                                item.TimeFrame,
                                request,
                                ext,
                                boundByTimeFrame[item.TimeFrame],
                                styleName,
                                ToolErrorCodes.DataUnavailable);
                            entriesByUnit[item.UnitIndex] = unitEntries;
                            for (int f = 0; f < unitEntries.Count; f++)
                            {
                                Interlocked.Increment(ref failed);
                                RecordFailure(
                                    failures,
                                    failuresLock,
                                    ref totalFailures,
                                    new ChartExportFailureSample(item.RawSymbol, item.TimeFrame.ToString(), ToolErrorCodes.DataUnavailable, safeMessage));
                            }

                            batchCts.Cancel();
                            break;
                        }
                    }
                }
                finally
                {
                    workerProfile?.Dispose();
                }
            }, CancellationToken.None);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);

        var manifestEntries = new List<ChartExportManifestEntry>(requestedCount);
        string? batchStyleHash = null;
        for (int i = 0; i < entriesByUnit.Length; i++)
        {
            if (entriesByUnit[i] is { } unitEntries)
            {
                for (int j = 0; j < unitEntries.Count; j++)
                {
                    ChartExportManifestEntry entry = unitEntries[j];
                    manifestEntries.Add(entry);
                    if (batchStyleHash is null && !string.IsNullOrEmpty(entry.StyleHash))
                    {
                        batchStyleHash = entry.StyleHash;
                    }
                }
            }
        }

        ChartExportManifestMode effectiveManifestMode = request.ManifestMode == ChartExportManifestMode.CliSingle && request.SkipUnchanged
            ? ChartExportManifestMode.Merge
            : request.ManifestMode;
        bool rebuildOnCorrupt = !request.SkipUnchanged && request.Overwrite;

        bool isAborted = abortedFlag != 0 || cancellationToken.IsCancellationRequested;
        if (isAborted)
        {
            var abortedRequest = new ChartExportManifestWriteRequest
            {
                Subdir = request.ExportSubdir,
                Mode = effectiveManifestMode,
                Entries = manifestEntries,
                Aborted = true,
                AbortReason = abortReason ?? "Batch export was aborted.",
                GeneratedAtUtc = DateTimeOffset.UtcNow,
                RebuildOnCorrupt = rebuildOnCorrupt,
            };

            ChartExportManifestWriteResult abortedResult = await _writeGateway
                .TryWriteAbortedManifestAsync(abortedRequest, tempFilesToCleanup: null, ct: CancellationToken.None)
                .ConfigureAwait(false);

            return new ChartExportBatchResult(
                ManifestRelativeKey: abortedResult.ManifestWritten ? abortedResult.RelativeKey : null,
                Requested: requestedCount,
                Succeeded: succeeded,
                Skipped: skipped,
                Failed: failed,
                Aborted: true,
                ManifestWritten: abortedResult.ManifestWritten,
                Style: styleName,
                StyleHash: batchStyleHash,
                ResolvedFontFamily: resolvedFontFamily,
                Parallelism: parallelism,
                Failures: failures,
                FailuresTruncated: totalFailures > ExportChartImagesTool.MaxFailureSamples,
                Warnings: warnings);
        }

        var manifestRequest = new ChartExportManifestWriteRequest
        {
            Subdir = request.ExportSubdir,
            Mode = effectiveManifestMode,
            Entries = manifestEntries,
            Aborted = false,
            AbortReason = null,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            RebuildOnCorrupt = rebuildOnCorrupt,
        };

        ChartExportManifestWriteResult manifestResult;
        try
        {
            manifestResult = await _writeGateway.WriteManifestAsync(manifestRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var abortedRequest = new ChartExportManifestWriteRequest
            {
                Subdir = request.ExportSubdir,
                Mode = effectiveManifestMode,
                Entries = manifestEntries,
                Aborted = true,
                AbortReason = "Batch export was cancelled while writing the manifest.",
                GeneratedAtUtc = DateTimeOffset.UtcNow,
                RebuildOnCorrupt = rebuildOnCorrupt,
            };

            ChartExportManifestWriteResult abortedResult = await _writeGateway
                .TryWriteAbortedManifestAsync(abortedRequest, tempFilesToCleanup: null, ct: CancellationToken.None)
                .ConfigureAwait(false);

            return new ChartExportBatchResult(
                ManifestRelativeKey: abortedResult.ManifestWritten ? abortedResult.RelativeKey : null,
                Requested: requestedCount,
                Succeeded: succeeded,
                Skipped: skipped,
                Failed: failed,
                Aborted: true,
                ManifestWritten: abortedResult.ManifestWritten,
                Style: styleName,
                StyleHash: batchStyleHash,
                ResolvedFontFamily: resolvedFontFamily,
                Parallelism: parallelism,
                Failures: failures,
                FailuresTruncated: totalFailures > ExportChartImagesTool.MaxFailureSamples,
                Warnings: warnings);
        }
        catch (ChartExportManifestCorruptException ex)
        {
            throw new ToolException(
                ToolErrorCodes.DataUnavailable,
                _sanitizer.Sanitize(ex.Message),
                hint: "Use manifestMode 'Unique' or repair the existing manifest file.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new ToolException(
                ToolErrorCodes.DataUnavailable,
                _sanitizer.Sanitize(ex.Message));
        }

        if (manifestResult.CorruptManifestRebuilt && !string.IsNullOrWhiteSpace(manifestResult.WarningCode))
        {
            AddUniqueWarnings(warnings, new[] { manifestResult.WarningCode });
        }

        return new ChartExportBatchResult(
            ManifestRelativeKey: manifestResult.ManifestWritten ? manifestResult.RelativeKey : null,
            Requested: requestedCount,
            Succeeded: succeeded,
            Skipped: skipped,
            Failed: failed,
            Aborted: false,
            ManifestWritten: manifestResult.ManifestWritten,
            Style: styleName,
            StyleHash: batchStyleHash,
            ResolvedFontFamily: resolvedFontFamily,
            Parallelism: parallelism,
            Failures: failures,
            FailuresTruncated: totalFailures > ExportChartImagesTool.MaxFailureSamples,
            Warnings: warnings);
    }

    private async Task<List<string>> ResolveTargetSymbolsAsync(ChartExportBatchRequest request, CancellationToken cancellationToken)
    {
        if (request.ExplicitSymbols is not null)
        {
            return new List<string>(request.ExplicitSymbols);
        }

        ResolvedGroup group = await GroupMembersLookup.ResolveAsync(
            _groupResolver,
            request.GroupId!,
            "groupId",
            request.EnforceMcpBatchLimits ? _limits.MaxChartExportGroupMembers : int.MaxValue,
            cancellationToken).ConfigureAwait(false);

        var sorted = group.Members.Symbols
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        if (request.Offset >= sorted.Count)
        {
            return new List<string>();
        }

        int count = Math.Min(request.Limit, sorted.Count - request.Offset);
        return sorted.GetRange(request.Offset, count);
    }

    private async Task<List<WorkItemOutcome>> ProcessSymbolTimeFrameAsync(
        string rawSymbol,
        TimeFrame timeFrame,
        ChartExportBatchRequest request,
        ParsedChartExtensionOptions ext,
        AiChartBackground effectiveBackground,
        int? effectiveRequestedBarCount,
        bool includeMainChart,
        IReadOnlyList<(JsonElement Item, string Path)> bindItems,
        IReadOnlyList<(string? ColorHex, IReadOnlyDictionary<string, string>? SeriesColors)> colorOverrides,
        IReadOnlyList<RequestedIndicator> indicatorRequests,
        ChartAppearanceSnapshot? appearanceSnapshot,
        ChartRenderProfile? workerProfile,
        IReadOnlyDictionary<string, ChartExportManifestEntry>? existingManifestEntries,
        string styleName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var baseWarnings = new List<string>();
        ResolvedSymbol resolved = await _symbols.ResolveAsync(rawSymbol, "symbols", request.AllowUnregistered, cancellationToken).ConfigureAwait(false);
        string symbol = resolved.Symbol;
        if (!resolved.IsRegistered)
        {
            baseWarnings.Add(SymbolResolver.OffListWarning(new[] { symbol }));
        }

        // Build target output list for this (symbol, timeFrame).
        var targets = BuildPlannedTargets(symbol, timeFrame, request, ext, indicatorRequests, includeMainChart);

        // Phase 1 fast-path precheck (legacy overwrite:false OR skipUnchanged:true 4-condition short-circuit).
        DateOnly? latestDailyDate = null;
        string? latestDailyStr = null;
        if (request.SkipUnchanged)
        {
            latestDailyDate = await _loader.GetLatestDailyDateAsync(symbol, cancellationToken).ConfigureAwait(false);
            if (latestDailyDate.HasValue)
            {
                latestDailyStr = latestDailyDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture);
            }
        }

        var preSkippedOutcomes = new Dictionary<int, WorkItemOutcome>();
        bool anyNeedRender = false;
        for (int t = 0; t < targets.Count; t++)
        {
            PlannedOutputTarget target = targets[t];
            if (!request.Overwrite && !request.SkipUnchanged)
            {
                if (_writeGateway.TryPrecheckExistingImage(request.ExportSubdir, target.FileName, out string existingKey))
                {
                    preSkippedOutcomes[t] = new WorkItemOutcome(
                        ChartExportWriteStatus.Skipped,
                        new ChartExportManifestEntry
                        {
                            RelativeKey = existingKey,
                            Symbol = symbol,
                            Status = FileChartExportWriteGateway.StatusSkipped,
                            Reason = FileChartExportWriteGateway.FileAlreadyExistsReason,
                            Timeframe = timeFrame.ToString(),
                            Style = styleName,
                            IndicatorId = target.StandaloneIndicatorId,
                            BytesWritten = 0,
                            UpdatedAtUtc = DateTimeOffset.UtcNow,
                        },
                        StyleHash: null,
                        Failure: null,
                        Warnings: new List<string>(baseWarnings));
                    continue;
                }
            }
            else if (request.SkipUnchanged && existingManifestEntries is not null && latestDailyStr is not null)
            {
                ChartExportImageVerificationResult verification = await _writeGateway
                    .VerifyExistingImageAsync(request.ExportSubdir, target.FileName, cancellationToken)
                    .ConfigureAwait(false);

                if (verification.IsValidNonEmptyFile
                    && existingManifestEntries.TryGetValue(verification.RelativeKey, out ChartExportManifestEntry? prev)
                    && string.Equals(prev.Status, FileChartExportWriteGateway.StatusSucceeded, StringComparison.Ordinal)
                    && string.Equals(prev.Style, styleName, StringComparison.Ordinal)
                    && string.Equals(prev.SourceDailyAsOf, latestDailyStr, StringComparison.Ordinal)
                    && prev.RequestedBarCount == effectiveRequestedBarCount)
                {
                    bool canShortCircuitStyleHash = false;
                    if (!string.IsNullOrEmpty(prev.StyleHash)
                        && target.IndicatorIndices.Count == 0
                        && !target.IncludeSavedDrawings)
                    {
                        AiChartLayoutOptions? targetLayout = ChartImageToolSupport.BuildLayoutOptions(
                            ext,
                            isUserSettings: request.IsUserSettings,
                            request.IsCompact,
                            appearanceSnapshot,
                            _limits,
                            effectiveRequestedBarCount,
                            request.IncludeHeader,
                            target.SeriesTypeOverride,
                            target.YAxisScaleModeOverride);

                        int hashBarCount = prev.BarCountDrawn ?? effectiveRequestedBarCount ?? request.BarCount;
                        string expectedHash = ChartImageToolSupport.ComputeStyleHash(
                            appearanceSnapshot,
                            workerProfile!.Palette,
                            request.IncludeHeader,
                            target.IncludeVolume,
                            request.IncludeHistogram,
                            target.IncludeSavedDrawings,
                            request.Width,
                            request.Height,
                            hashBarCount,
                            Array.Empty<(string, string, string, JsonElement, IReadOnlyList<string>)>(),
                            Array.Empty<AiChartLegendEntry>(),
                            request.StartDate,
                            request.EndDate,
                            request.CompleteBarsOnly,
                            targetLayout,
                            effectiveBackground,
                            target.StandaloneIndicatorId,
                            styleName: styleName,
                            lookbackBars: request.LookbackBars,
                            defaultLookbackBars: _limits.MaxCandlesPerRequest);

                        canShortCircuitStyleHash = string.Equals(prev.StyleHash, expectedHash, StringComparison.Ordinal);
                    }

                    if (canShortCircuitStyleHash)
                    {
                        preSkippedOutcomes[t] = new WorkItemOutcome(
                            ChartExportWriteStatus.Skipped,
                            prev,
                            StyleHash: prev.StyleHash,
                            Failure: null,
                            Warnings: new List<string>(baseWarnings));
                        continue;
                    }
                }
            }

            anyNeedRender = true;
        }

        if (!anyNeedRender)
        {
            var allSkipped = new List<WorkItemOutcome>(targets.Count);
            for (int t = 0; t < targets.Count; t++)
            {
                allSkipped.Add(preSkippedOutcomes[t]);
            }

            return allSkipped;
        }

        // Load candles via 5-stage pipeline (or legacy path when startDate == null && !completeBarsOnly).
        int effectiveMaxBars = McpLimitsContract.EffectiveMaxChartImageBars(_limits);
        int loadCount = request.StartDate.HasValue || indicatorRequests.Count > 0 || request.IncludeSavedDrawings
            ? request.LookbackBars
            : (effectiveRequestedBarCount ?? request.BarCount);

        CandleRangeWindowResult window = await _loader.LoadInRangeAsync(
            symbol,
            timeFrame,
            request.StartDate,
            request.EndDate,
            effectiveRequestedBarCount,
            loadCount,
            effectiveMaxBars,
            request.ExplicitLookback,
            request.CompleteBarsOnly,
            cancellationToken,
            knownLatestDailyDate: latestDailyDate).ConfigureAwait(false);

        List<CandleData> loaded = window.LoadedBars;
        int windowStart = window.WindowStart;
        int drawn = window.DrawnCount;
        List<CandleData> drawnCandles = loaded.GetRange(windowStart, drawn);
        string sourceDailyAsOfStr = window.SourceDailyAsOf.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture);
        string firstBarDateStr = ToolJson.FormatDate(drawnCandles[0].Timestamp);
        string lastBarDateStr = ToolJson.FormatDate(drawnCandles[^1].Timestamp);

        // Calculate indicators once across loaded bars.
        var allOverlays = new Dictionary<int, AiChartOverlay>();
        var allOscillators = new Dictionary<int, AiChartOscillator>();
        var allIndicatorSpecs = new Dictionary<int, (string Id, string Type, string Panel, JsonElement Item, IReadOnlyList<string> SeriesNames)>();

        if (indicatorRequests.Count > 0)
        {
            var core = new CoreCandleData[loaded.Count];
            for (int cIdx = 0; cIdx < loaded.Count; cIdx++)
            {
                CandleData candle = loaded[cIdx];
                core[cIdx] = new CoreCandleData(candle.Timestamp, candle.Open, candle.High, candle.Low, candle.Close, candle.Volume);
            }
            Dictionary<string, IIndicatorResult> results = await CalculateAsync(
                core,
                indicatorRequests.Select(r => r.Settings).ToList(),
                timeFrame,
                request.EndDate,
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            for (int i = 0; i < indicatorRequests.Count; i++)
            {
                RequestedIndicator indReq = indicatorRequests[i];
                var type = Enum.Parse<IndicatorType>(indReq.Entry.Type);
                if (!results.TryGetValue(indReq.Settings.Id, out IIndicatorResult? result) || !result.IsSuccessful)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidIndicatorParameter,
                        $"{indReq.Entry.Type} could not be calculated: {result?.ErrorMessage ?? "no result"}.",
                        indReq.Path,
                        CalculatorHint);
                }

                bool ichimoku = type == IndicatorType.Ichimoku;
                IReadOnlyList<AiChartSelectedSeries> selected = ichimoku
                    ? AiChartSeriesSelector.SelectNamed(result, ChartImageToolSupport.IchimokuDrawnSeries, windowStart, drawn)
                    : AiChartSeriesSelector.Select(type, result, windowStart, drawn, indReq.Settings.ParameterObject);
                if (selected.Count == 0)
                {
                    continue;
                }

                AiChartLineSeries[] series = selected.Select(s => new AiChartLineSeries(s.Name, s.Values)).ToArray();
                string? colorHexOverride = request.IsUserSettings ? colorOverrides[i].ColorHex : null;
                IReadOnlyDictionary<string, string>? seriesColorOverrides = request.IsUserSettings ? colorOverrides[i].SeriesColors : null;

                if (i < request.OverlayItems.Count)
                {
                    AiChartCloud? cloud = ichimoku ? ChartImageToolSupport.CloudOf(selected) : null;
                    AiChartLineShape shape = type == IndicatorType.ParabolicSAR ? AiChartLineShape.Dots : AiChartLineShape.Line;
                    allOverlays[i] = new AiChartOverlay(
                        indReq.Id,
                        type,
                        AiChartMovingAverageSet.RepresentativePeriod(type, indReq.Settings.ParameterObject),
                        series,
                        shape,
                        cloud,
                        colorHexOverride,
                        seriesColorOverrides);
                    allIndicatorSpecs[i] = (indReq.Id, indReq.Entry.Type, "price", bindItems[i].Item, selected.Select(s => s.Name).ToArray());
                }
                else
                {
                    IReadOnlyList<decimal?>? histogram = request.IncludeHistogram
                        ? AiChartSeriesSelector.SelectHistogram(type, result, windowStart, drawn, indReq.Settings.ParameterObject)
                        : null;
                    allOscillators[i] = new AiChartOscillator(
                        indReq.Id,
                        series,
                        indReq.Settings.MinValue,
                        indReq.Settings.MaxValue,
                        indReq.Settings.IncludeZeroBaseline,
                        histogram,
                        request.IsUserSettings ? type : null,
                        colorHexOverride,
                        seriesColorOverrides);
                    allIndicatorSpecs[i] = (indReq.Id, indReq.Entry.Type, indReq.Id, bindItems[i].Item, selected.Select(s => s.Name).ToArray());
                }
            }
        }

        IReadOnlyList<ImageSavedDrawing> savedDrawings = Array.Empty<ImageSavedDrawing>();
        if (request.IncludeSavedDrawings && includeMainChart && _drawings is not null)
        {
            DrawingDocumentReadResult read;
            try
            {
                read = await _drawings.ReadAsync(symbol, timeFrame, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException)
            {
                throw new ToolException(ToolErrorCodes.DataUnavailable, "The drawing file is temporarily unreadable.");
            }

            var dummyNotes = new List<string>();
            savedDrawings = ImageSavedDrawings.Select(
                read,
                loaded.Select(c => c.Timestamp).ToList(),
                windowStart,
                _limits.MaxImageSavedDrawings,
                request.EndDate,
                dummyNotes,
                baseWarnings).Drawings;
        }

        TickerMetadata? tickerMetadata = null;
        if (request.IsUserSettings && request.IncludeHeader)
        {
            try
            {
                tickerMetadata = await _gateway.GetStoredTickerMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
            }
            catch (DataUnavailableException)
            {
                // Header metadata is optional.
            }
        }

        var outcomes = new List<WorkItemOutcome>(targets.Count);
        for (int t = 0; t < targets.Count; t++)
        {
            if (preSkippedOutcomes.TryGetValue(t, out WorkItemOutcome? skippedOutcome))
            {
                outcomes.Add(skippedOutcome);
                continue;
            }

            PlannedOutputTarget target = targets[t];
            var itemWarnings = new List<string>(baseWarnings);

            var targetOverlays = new List<AiChartOverlay>();
            var targetOscillators = new List<AiChartOscillator>();
            var targetSpecs = new List<(string Id, string Type, string Panel, JsonElement Item, IReadOnlyList<string> SeriesNames)>();

            for (int k = 0; k < target.IndicatorIndices.Count; k++)
            {
                int indIdx = target.IndicatorIndices[k];
                if (allOverlays.TryGetValue(indIdx, out AiChartOverlay? ov))
                {
                    targetOverlays.Add(ov);
                }

                if (allOscillators.TryGetValue(indIdx, out AiChartOscillator? osc))
                {
                    targetOscillators.Add(osc);
                }

                if (allIndicatorSpecs.TryGetValue(indIdx, out var spec))
                {
                    targetSpecs.Add(spec);
                }
            }

            if (target.SeriesTypeOverride == AiChartPrimarySeriesType.None
                && targetOverlays.Count == 0
                && targetOscillators.Count == 0)
            {
                string relKey = BuildRelativeKey(request.ExportSubdir, target.FileName);
                const string allNullMsg = "Indicator produced no non-null values in the drawn window.";
                outcomes.Add(new WorkItemOutcome(
                    ChartExportWriteStatus.Failed,
                    new ChartExportManifestEntry
                    {
                        RelativeKey = relKey,
                        Symbol = symbol,
                        Status = FileChartExportWriteGateway.StatusFailed,
                        Reason = AiChartRenderException.IndicatorAllNullCode,
                        Timeframe = timeFrame.ToString(),
                        Style = styleName,
                        IndicatorId = target.StandaloneIndicatorId,
                        BytesWritten = 0,
                        UpdatedAtUtc = DateTimeOffset.UtcNow,
                    },
                    StyleHash: null,
                    Failure: new ChartExportFailureSample(symbol, timeFrame.ToString(), AiChartRenderException.IndicatorAllNullCode, allNullMsg),
                    Warnings: itemWarnings));
                continue;
            }

            AiChartLayoutOptions? layoutOptions = ChartImageToolSupport.BuildLayoutOptions(
                ext,
                request.IsUserSettings,
                request.IsCompact,
                appearanceSnapshot,
                _limits,
                effectiveRequestedBarCount,
                request.IncludeHeader,
                target.SeriesTypeOverride,
                target.YAxisScaleModeOverride);

            CheckSize(
                request.Width,
                request.Height,
                drawnCandles.Count,
                target.IncludeVolume,
                targetOscillators.Count,
                workerProfile?.HeaderHeightPx ?? 0,
                layoutOptions);

            string? indicatorSummary = targetSpecs.Count > 0
                ? string.Join(", ", targetSpecs.Select(spec => spec.Id))
                : null;
            AiChartHeaderMetadata? headerMetadata = request.IsUserSettings && request.IncludeHeader
                ? new AiChartHeaderMetadata(
                    Symbol: symbol,
                    ShortName: tickerMetadata?.ShortName,
                    LongName: tickerMetadata?.LongName,
                    Timeframe: timeFrame.ToString(),
                    IndicatorSummary: indicatorSummary,
                    Brand: HeaderBrand,
                    DataAsOf: lastBarDateStr)
                : null;

            cancellationToken.ThrowIfCancellationRequested();
            var renderRequest = new AiChartImageRequest(
                drawnCandles,
                request.Width,
                request.Height,
                effectiveBackground,
                target.IncludeVolume,
                targetOverlays,
                targetOscillators,
                Array.Empty<AiChartMarker>(),
                target.IncludeSavedDrawings ? savedDrawings.Select(d => d.Drawing).ToList() : null,
                PriceScaleType.Linear,
                headerMetadata,
                layoutOptions);

            AiChartImageResult image;
            try
            {
                image = AiChartImageRenderer.Render(renderRequest, workerProfile!, cancellationToken);
            }
            catch (AiChartRenderException ex)
            {
                string safeMsg = _sanitizer.Sanitize(ex.Message);
                string relKey = BuildRelativeKey(request.ExportSubdir, target.FileName);
                outcomes.Add(new WorkItemOutcome(
                    ChartExportWriteStatus.Failed,
                    new ChartExportManifestEntry
                    {
                        RelativeKey = relKey,
                        Symbol = symbol,
                        Status = FileChartExportWriteGateway.StatusFailed,
                        Reason = ex.ErrorCode,
                        Timeframe = timeFrame.ToString(),
                        Style = styleName,
                        IndicatorId = target.StandaloneIndicatorId,
                        BytesWritten = 0,
                        UpdatedAtUtc = DateTimeOffset.UtcNow,
                    },
                    StyleHash: null,
                    Failure: new ChartExportFailureSample(symbol, timeFrame.ToString(), ex.ErrorCode, safeMsg),
                    Warnings: itemWarnings));
                continue;
            }

            AddUniqueWarnings(itemWarnings, image.Warnings);

            string styleHash = ChartImageToolSupport.ComputeStyleHash(
                appearanceSnapshot,
                workerProfile!.Palette,
                request.IncludeHeader,
                target.IncludeVolume,
                request.IncludeHistogram,
                target.IncludeSavedDrawings,
                request.Width,
                request.Height,
                drawnCandles.Count,
                targetSpecs,
                image.Legend,
                request.StartDate,
                request.EndDate,
                request.CompleteBarsOnly,
                layoutOptions,
                effectiveBackground,
                target.StandaloneIndicatorId,
                styleName: styleName,
                lookbackBars: request.LookbackBars,
                defaultLookbackBars: _limits.MaxCandlesPerRequest);

            // Post-render skip check for indicator-bearing targets when skipUnchanged is true.
            // Targets with includeSavedDrawings: true are excluded because saved drawing file edits on disk are untracked.
            if (request.SkipUnchanged && !target.IncludeSavedDrawings && existingManifestEntries is not null && latestDailyStr is not null)
            {
                ChartExportImageVerificationResult verification = await _writeGateway
                    .VerifyExistingImageAsync(request.ExportSubdir, target.FileName, cancellationToken)
                    .ConfigureAwait(false);
                if (verification.IsValidNonEmptyFile
                    && existingManifestEntries.TryGetValue(verification.RelativeKey, out ChartExportManifestEntry? prev)
                    && string.Equals(prev.Status, FileChartExportWriteGateway.StatusSucceeded, StringComparison.Ordinal)
                    && string.Equals(prev.Style, styleName, StringComparison.Ordinal)
                    && !string.IsNullOrEmpty(prev.StyleHash)
                    && !string.IsNullOrEmpty(styleHash)
                    && string.Equals(prev.StyleHash, styleHash, StringComparison.Ordinal)
                    && string.Equals(prev.SourceDailyAsOf, latestDailyStr, StringComparison.Ordinal)
                    && prev.RequestedBarCount == effectiveRequestedBarCount)
                {
                    outcomes.Add(new WorkItemOutcome(
                        ChartExportWriteStatus.Skipped,
                        prev,
                        StyleHash: prev.StyleHash,
                        Failure: null,
                        Warnings: itemWarnings));
                    continue;
                }
            }

            var metadata = new ChartImageMetadata
            {
                Symbol = symbol,
                CompanyName = tickerMetadata?.ShortName ?? tickerMetadata?.LongName ?? string.Empty,
                Timeframe = timeFrame.ToString(),
                StartDate = drawnCandles[0].Timestamp,
                EndDate = drawnCandles[^1].Timestamp,
                IndicatorsSummary = indicatorSummary ?? string.Empty,
                GeneratedAt = DateTime.UtcNow,
                Style = styleName,
                StyleHash = styleHash,
                DataAsOf = lastBarDateStr,
            };

            bool effectiveOverwrite = request.Overwrite || request.SkipUnchanged;
            ChartExportImageWriteResult writeResult = await _writeGateway.WriteImageAsync(
                new ChartExportImageWriteRequest
                {
                    FileName = target.FileName,
                    Subdir = request.ExportSubdir,
                    PngBytes = image.Png,
                    Metadata = metadata,
                    Overwrite = effectiveOverwrite,
                },
                cancellationToken).ConfigureAwait(false);

            string statusString = writeResult.Status switch
            {
                ChartExportWriteStatus.Succeeded => FileChartExportWriteGateway.StatusSucceeded,
                ChartExportWriteStatus.Skipped => FileChartExportWriteGateway.StatusSkipped,
                _ => FileChartExportWriteGateway.StatusFailed,
            };

            bool hasNorm = layoutOptions is not null && layoutOptions.Normalization != ChartNormalizationMode.None;
            var entry = new ChartExportManifestEntry
            {
                RelativeKey = writeResult.RelativeKey,
                Symbol = symbol,
                Status = statusString,
                Reason = writeResult.Reason,
                Timeframe = timeFrame.ToString(),
                Style = styleName,
                StyleHash = styleHash,
                DataAsOf = lastBarDateStr,
                BytesWritten = writeResult.BytesWritten,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
                SourceDailyAsOf = sourceDailyAsOfStr,
                FirstBarDate = firstBarDateStr,
                LastBarDate = lastBarDateStr,
                BarCountDrawn = drawnCandles.Count,
                RequestedBarCount = effectiveRequestedBarCount,
                NormalizationMode = hasNorm ? layoutOptions!.Normalization.ToString() : null,
                BaseDate = hasNorm ? firstBarDateStr : null,
                BaseClose = image.NormalizationBaseClose,
                LastClose = drawnCandles[^1].Close,
                IndicatorId = target.StandaloneIndicatorId,
                Warnings = itemWarnings.Count > 0 ? itemWarnings.ToArray() : null,
            };

            ChartExportFailureSample? failureSample = writeResult.Status == ChartExportWriteStatus.Failed
                ? new ChartExportFailureSample(
                    symbol,
                    timeFrame.ToString(),
                    ToolErrorCodes.DataUnavailable,
                    _sanitizer.Sanitize(writeResult.Reason ?? "Failed to write chart image."))
                : null;

            outcomes.Add(new WorkItemOutcome(writeResult.Status, entry, styleHash, failureSample, itemWarnings));
        }

        return outcomes;
    }

    private static void ValidatePlannedFileNameCollisions(
        IReadOnlyList<string> rawSymbols,
        ChartExportBatchRequest request,
        ParsedChartExtensionOptions ext,
        IReadOnlyList<RequestedIndicator> indicatorRequests,
        int expectedCapacity)
    {
        bool includeMainChart = !request.ExportIndicatorsSeparately || ext.SeriesType != AiChartPrimarySeriesType.None;
        var plannedNames = new List<string>(Math.Max(0, expectedCapacity));
        for (int s = 0; s < rawSymbols.Count; s++)
        {
            for (int t = 0; t < request.TimeFrames.Count; t++)
            {
                List<PlannedOutputTarget> targets = BuildPlannedTargets(
                    rawSymbols[s],
                    request.TimeFrames[t],
                    request,
                    ext,
                    indicatorRequests,
                    includeMainChart);
                for (int k = 0; k < targets.Count; k++)
                {
                    plannedNames.Add(targets[k].FileName);
                }
            }
        }

        try
        {
            ChartExportPathValidator.ValidateNoFileNameCollisions(plannedNames);
        }
        catch (ArgumentException ex)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, ex.Message, ChartImageToolSupport.FileNameSuffixArgument);
        }
    }

    private static List<PlannedOutputTarget> BuildPlannedTargets(
        string symbol,
        TimeFrame timeFrame,
        ChartExportBatchRequest request,
        ParsedChartExtensionOptions ext,
        IReadOnlyList<RequestedIndicator> indicatorRequests,
        bool includeMainChart)
    {
        string tfToken = timeFrame.ToString();
        var targets = new List<PlannedOutputTarget>();

        if (!request.ExportIndicatorsSeparately)
        {
            if (ext.SeriesType == AiChartPrimarySeriesType.None && indicatorRequests.Count == 1)
            {
                string indId = indicatorRequests[0].Id;
                string fileName = BuildStandaloneFileName(symbol, tfToken, indId, request.EndDate, request.FileNameSuffix);
                bool isOverlay = request.OverlayItems.Count > 0;
                targets.Add(new PlannedOutputTarget(
                    FileName: fileName,
                    StandaloneIndicatorId: indId,
                    SeriesTypeOverride: AiChartPrimarySeriesType.None,
                    YAxisScaleModeOverride: isOverlay ? ext.YAxisScaleMode : AiChartYAxisScaleMode.IndicatorAuto,
                    IncludeVolume: false,
                    IncludeSavedDrawings: false,
                    IndicatorIndices: new[] { 0 }));
                return targets;
            }

            string mainFile = BuildMainFileName(symbol, tfToken, request.EndDate, request.FileNameSuffix);
            int[] allIndices = new int[indicatorRequests.Count];
            for (int i = 0; i < indicatorRequests.Count; i++)
            {
                allIndices[i] = i;
            }

            targets.Add(new PlannedOutputTarget(
                FileName: mainFile,
                StandaloneIndicatorId: null,
                SeriesTypeOverride: null,
                YAxisScaleModeOverride: null,
                IncludeVolume: request.IncludeVolume,
                IncludeSavedDrawings: request.IncludeSavedDrawings,
                IndicatorIndices: allIndices));
            return targets;
        }

        if (includeMainChart)
        {
            string mainFile = BuildMainFileName(symbol, tfToken, request.EndDate, request.FileNameSuffix);
            targets.Add(new PlannedOutputTarget(
                FileName: mainFile,
                StandaloneIndicatorId: null,
                SeriesTypeOverride: null,
                YAxisScaleModeOverride: null,
                IncludeVolume: request.IncludeVolume,
                IncludeSavedDrawings: request.IncludeSavedDrawings,
                IndicatorIndices: Array.Empty<int>()));
        }

        for (int i = 0; i < indicatorRequests.Count; i++)
        {
            string indId = indicatorRequests[i].Id;
            bool isOverlay = i < request.OverlayItems.Count;
            string indFile = BuildStandaloneFileName(symbol, tfToken, indId, request.EndDate, request.FileNameSuffix);
            targets.Add(new PlannedOutputTarget(
                FileName: indFile,
                StandaloneIndicatorId: indId,
                SeriesTypeOverride: AiChartPrimarySeriesType.None,
                YAxisScaleModeOverride: isOverlay ? ext.YAxisScaleMode : AiChartYAxisScaleMode.IndicatorAuto,
                IncludeVolume: false,
                IncludeSavedDrawings: false,
                IndicatorIndices: new[] { i }));
        }

        return targets;
    }

    private static List<ChartExportManifestEntry> BuildUnitFailureEntries(
        string symbol,
        TimeFrame timeFrame,
        ChartExportBatchRequest request,
        ParsedChartExtensionOptions ext,
        IReadOnlyList<RequestedIndicator> indicatorRequests,
        string styleName,
        string reasonCode)
    {
        bool includeMainChart = !request.ExportIndicatorsSeparately || ext.SeriesType != AiChartPrimarySeriesType.None;
        List<PlannedOutputTarget> targets = BuildPlannedTargets(symbol, timeFrame, request, ext, indicatorRequests, includeMainChart);
        var entries = new List<ChartExportManifestEntry>(targets.Count);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        for (int i = 0; i < targets.Count; i++)
        {
            entries.Add(new ChartExportManifestEntry
            {
                RelativeKey = BuildRelativeKey(request.ExportSubdir, targets[i].FileName),
                Symbol = symbol,
                Status = FileChartExportWriteGateway.StatusFailed,
                Reason = reasonCode,
                Timeframe = timeFrame.ToString(),
                Style = styleName,
                IndicatorId = targets[i].StandaloneIndicatorId,
                BytesWritten = 0,
                UpdatedAtUtc = now,
            });
        }

        return entries;
    }

    private static string BuildMainFileName(string symbol, string timeFrameToken, DateOnly? endDate, string? fileNameSuffix)
    {
        try
        {
            return ChartExportPathValidator.BuildChartPngFileName(symbol, timeFrameToken, endDate, fileNameSuffix);
        }
        catch (ArgumentException ex)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, ex.Message, ChartImageToolSupport.FileNameSuffixArgument);
        }
    }

    private static string BuildStandaloneFileName(string symbol, string timeFrameToken, string indicatorId, DateOnly? endDate, string? fileNameSuffix)
    {
        try
        {
            return ChartExportPathValidator.BuildStandaloneIndicatorPngFileName(symbol, timeFrameToken, indicatorId, endDate, fileNameSuffix);
        }
        catch (ArgumentException ex)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, ex.Message, "id");
        }
    }

    private static string BuildRelativeKey(string? exportSubdir, string fileName)
        => string.IsNullOrWhiteSpace(exportSubdir)
            ? fileName
            : $"{exportSubdir.Trim('/').Replace('\\', '/')}/{fileName}";

    internal static int ComputeParallelism(int width, int height, int? maxParallelismOverride, int maxConfiguredParallelism = 4)
    {
        long perWorkerBytes = Math.Max(1L, (long)width * height * 10L);
        int cpuCap = Math.Min(Math.Max(1, maxConfiguredParallelism), Math.Max(1, Environment.ProcessorCount));
        int budgetCap = (int)Math.Clamp(ExportChartImagesTool.ParallelWorkerBudgetBytes / perWorkerBytes, 1L, cpuCap);
        if (maxParallelismOverride is int requested)
        {
            return Math.Clamp(requested, 1, budgetCap);
        }

        return budgetCap;
    }

    private static void RecordFailure(
        List<ChartExportFailureSample> failures,
        object failuresLock,
        ref int totalFailures,
        ChartExportFailureSample sample)
    {
        lock (failuresLock)
        {
            totalFailures++;
            if (failures.Count < ExportChartImagesTool.MaxFailureSamples)
            {
                failures.Add(sample);
            }
        }
    }

    private void AddUniqueWarnings(List<string> target, IReadOnlyList<string>? source)
        => ChartImageToolSupport.AddUniqueWarnings(target, source, _sanitizer.Sanitize);

    private void CheckSize(int width, int height, int barCount, bool includeVolume, int oscillatorCount, int headerHeightPx = 0, AiChartLayoutOptions? layoutOptions = null)
        => ChartImageToolSupport.ValidateLayoutSize(width, height, barCount, includeVolume, oscillatorCount, headerHeightPx, _limits, includeDetailedHints: false, layoutOptions: layoutOptions);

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

    private Task<Dictionary<string, IIndicatorResult>> CalculateAsync(
        IReadOnlyList<CoreCandleData> candles,
        IReadOnlyList<CoreIndicatorSettings> settings,
        TimeFrame timeFrame,
        DateOnly? endDate,
        CancellationToken cancellationToken)
        => _gateway is ITimeFrameAwareIndicatorCalculation tfAware
            ? tfAware.CalculateIndicatorsAsync(candles, settings, null, timeFrame, endDate, cancellationToken)
            : _gateway is ICancellableIndicatorCalculation cancellable
                ? cancellable.CalculateIndicatorsAsync(candles, settings, null, cancellationToken)
                : _gateway.CalculateIndicatorsAsync(candles, settings, null);

    private sealed record PlannedOutputTarget(
        string FileName,
        string? StandaloneIndicatorId,
        AiChartPrimarySeriesType? SeriesTypeOverride,
        AiChartYAxisScaleMode? YAxisScaleModeOverride,
        bool IncludeVolume,
        bool IncludeSavedDrawings,
        IReadOnlyList<int> IndicatorIndices);

    private sealed record WorkItemOutcome(
        ChartExportWriteStatus Status,
        ChartExportManifestEntry ManifestEntry,
        string? StyleHash,
        ChartExportFailureSample? Failure,
        IReadOnlyList<string> Warnings);
}
