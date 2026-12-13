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
    private const string BarCountArgument = "barCount";
    private const string LookbackArgument = "lookbackBars";
    private const string WidthArgument = "width";
    private const string HeightArgument = "height";
    private const string AspectRatioPer100Argument = "aspectRatioPer100";
    private const string StyleArgument = "style";
    private const string BackgroundArgument = "background";
    private const string ThemeModeArgument = "themeMode";
    private const string IncludeHeaderArgument = "includeHeader";
    private const string IncludeVolumeArgument = "includeVolume";
    private const string IncludeHistogramArgument = "includeHistogram";
    private const string IncludeSavedDrawingsArgument = "includeSavedDrawings";
    private const string EndDateArgument = "endDate";
    private const string OverlaysArgument = "overlays";
    private const string OscillatorsArgument = "oscillators";
    private const string ExportSubdirArgument = "exportSubdir";
    private const string OverwriteArgument = "overwrite";
    private const string ManifestModeArgument = "manifestMode";
    private const string ColorArgument = "color";
    private const string SeriesColorsArgument = "seriesColors";

    private const string ThemeModeCurrent = "Current";
    private const string ThemeModeDark = "Dark";
    private const string ThemeModeLight = "Light";
    private const string BackgroundWhite = "White";
    private const string BackgroundLightGray = "LightGray";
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
        $"Exports batch PNG charts ({ChartRenderProfile.UserSettingsStyleName} or {AiChartImageStyle.Name} style) with manifest to the chart exports directory. Opt-in write tool. " +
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

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["asOfDate"] = $"This tool names the last-bar date '{EndDateArgument}'.",
        ["toDate"] = $"This tool names the last-bar date '{EndDateArgument}'.",
        ["symbol"] = $"This tool takes '{SymbolsArgument}' (array) or '{GroupIdArgument}', not 'symbol'.",
        ["timeFrame"] = $"This tool takes '{TimeFramesArgument}' (array), not 'timeFrame'.",
        ["indicators"] = $"This tool takes '{OverlaysArgument}' (price-scale indicators) and '{OscillatorsArgument}' (one panel each), not 'indicators'.",
    };

    public string InputSchemaJson
    {
        get
        {
            ToolSchema indicator = ToolSchema.Object()
                .String("id", "Unique id chosen by the client; the legend and panels are named by it.", required: true)
                .String("type", "Indicator type name from sa_get_capabilities (case-insensitive), for example SMA.", required: true)
                .FreeObject("parameters", "Parameter values by name (case-insensitive), for example {\"Period\": 25}.")
                .String("priceSource", "Price the indicator reads (for example Close).", allowedValues: Enum.GetNames<PriceType>())
                .String("sourceIndicatorId", "Id of another indicator in this call whose output series is this indicator's input.")
                .String("sourceOutputSeriesName", "Output series of the source indicator (default: its main series).")
                .String("dynamicPeriodIndicatorId", "Id of another indicator in this call whose output series drives adaptive period.")
                .String("dynamicPeriodOutputSeriesName", "Output series of the dynamic-period indicator (default: its main series).")
                .String(ColorArgument, "Optional hex color (#RRGGBB or #AARRGGBB) for UserSettings.")
                .FreeObject(SeriesColorsArgument, "Optional series-to-hex color map for UserSettings.");

            return ToolSchema.Object()
                .StringArray(SymbolsArgument, $"Ticker symbols to export (mutually exclusive with {GroupIdArgument}). At most {_limits.MaxChartExportSymbols}.", minItems: 1)
                .String(GroupIdArgument, $"Saved ticker group Guid to export (mutually exclusive with {SymbolsArgument}).")
                .Integer(OffsetArgument, $"Zero-based offset into sorted {GroupIdArgument} members (invalid with {SymbolsArgument}).", defaultValue: 0, minimum: 0)
                .Integer(LimitArgument, $"Maximum {GroupIdArgument} members to export (invalid with {SymbolsArgument}).", defaultValue: _limits.MaxChartExportSymbols, minimum: 1, maximum: _limits.MaxChartExportSymbols)
                .StringArray(TimeFramesArgument, $"Time frames to export for each symbol. Default [\"D1\"]. Supported: {ToolArgs.SupportedTimeFrameNames}.", minItems: 1)
                .Integer(
                    BarCountArgument,
                    $"Bars to draw up to {EndDateArgument}. At most {McpLimitsContract.EffectiveMaxChartImageBars(_limits)}.",
                    defaultValue: McpLimitsContract.EffectiveDefaultChartImageBars(_limits),
                    minimum: 1,
                    maximum: McpLimitsContract.EffectiveMaxChartImageBars(_limits))
                .Integer(
                    LookbackArgument,
                    $"Stored bars loaded up to {EndDateArgument} for indicator/drawing calculations. Default and max {_limits.MaxCandlesPerRequest}.",
                    defaultValue: _limits.MaxCandlesPerRequest,
                    minimum: 1,
                    maximum: _limits.MaxCandlesPerRequest)
                .Integer(WidthArgument, "Image width in pixels.", defaultValue: _limits.DefaultChartImageWidth, minimum: AiChartImageStyle.MinImageWidthPx, maximum: _limits.MaxChartImageWidth)
                .Integer(HeightArgument, "Image height in pixels.", defaultValue: _limits.DefaultChartImageHeight, minimum: AiChartImageStyle.MinImageHeightPx, maximum: _limits.MaxChartImageHeight)
                .Number(AspectRatioPer100Argument, "Aspect ratio R as Width 100 : Height R (10..1000). Requires either width or height, not both.", minimum: ChartImageExportLimits.MinAspectRatioPercent, maximum: ChartImageExportLimits.MaxAspectRatioPercent)
                .String(StyleArgument, $"Chart style. Default {ChartRenderProfile.UserSettingsStyleName}.", allowedValues: new[] { ChartRenderProfile.UserSettingsStyleName, AiChartImageStyle.Name })
                .String(BackgroundArgument, $"Background colour: {BackgroundWhite} or {BackgroundLightGray}. Mutually exclusive with {ThemeModeArgument} under {ChartRenderProfile.UserSettingsStyleName}.", allowedValues: new[] { BackgroundWhite, BackgroundLightGray })
                .String(ThemeModeArgument, $"Theme for {ChartRenderProfile.UserSettingsStyleName} (exclusive with {BackgroundArgument}). Default {ThemeModeCurrent}.", allowedValues: new[] { ThemeModeCurrent, ThemeModeDark, ThemeModeLight })
                .Boolean(IncludeHeaderArgument, $"Draw header band ({ChartRenderProfile.UserSettingsStyleName} default true; true is invalid on {AiChartImageStyle.Name}).")
                .Boolean(IncludeVolumeArgument, "Draw the volume panel under the price panel. Default true.")
                .Boolean(IncludeHistogramArgument, "Also draw oscillator histogram series as bars from zero behind lines. Default false.")
                .Boolean(IncludeSavedDrawingsArgument, "Also draw saved drawings on the price panel. Default false.")
                .String(EndDateArgument, $"Date ({ToolJson.DateFormat}) of the last bar to draw (inclusive). Default: latest stored bar.")
                .ObjectArray(OverlaysArgument, $"Indicators drawn on the price panel. At most {_limits.MaxImageOverlays}.", indicator)
                .ObjectArray(OscillatorsArgument, $"Indicators that get a panel each. At most {AiChartImageStyle.MaxOscillatorPanels}.", indicator)
                .String(ExportSubdirArgument, "Optional relative subdirectory below the chart exports root (no '..' or absolute paths).")
                .Boolean(OverwriteArgument, "Overwrite existing PNG files when true; skip existing files when false. Default false.")
                .String(ManifestModeArgument, $"Manifest write mode: {ManifestModeUnique} (default) or {ManifestModeMerge}.", allowedValues: new[] { ManifestModeUnique, ManifestModeMerge })
                .Boolean(SymbolResolver.AllowUnregisteredArgument, "Also accept unregistered symbols that have stored daily bars. Default false.")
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

        int limit = _limits.MaxChartExportSymbols;
        if (limitArg is not null)
        {
            if (limitArg.Value < 1)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{LimitArgument}' must be at least 1.", LimitArgument);
            }

            if (limitArg.Value > _limits.MaxChartExportSymbols)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"'{LimitArgument}' ({limitArg.Value}) exceeds the limit {_limits.MaxChartExportSymbols}.",
                    LimitArgument);
            }

            limit = (int)limitArg.Value;
        }

        List<string>? explicitSymbols = null;
        if (hasSymbols)
        {
            explicitSymbols = new List<string>(symbolsEl.GetArrayLength());
            foreach (JsonElement item in symbolsEl.EnumerateArray())
            {
                explicitSymbols.Add(item.GetString()!);
            }

            if (explicitSymbols.Count == 0)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{SymbolsArgument}' must contain at least one symbol.", SymbolsArgument);
            }

            if (explicitSymbols.Count > _limits.MaxChartExportSymbols)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"At most {_limits.MaxChartExportSymbols} symbols in '{SymbolsArgument}'.",
                    SymbolsArgument);
            }
        }

        List<TimeFrame> timeFrames = ParseTimeFrames(arguments);
        DateOnly? endDate = ToolArgs.Date(arguments, EndDateArgument);
        bool allowUnregistered = ToolArgs.Boolean(arguments, SymbolResolver.AllowUnregisteredArgument) ?? false;
        bool includeVolume = ToolArgs.Boolean(arguments, IncludeVolumeArgument) ?? true;
        bool includeHistogram = ToolArgs.Boolean(arguments, IncludeHistogramArgument) ?? false;
        bool includeSavedDrawings = ToolArgs.Boolean(arguments, IncludeSavedDrawingsArgument) ?? false;
        bool overwrite = ToolArgs.Boolean(arguments, OverwriteArgument) ?? false;

        string? styleRaw = ToolArgs.String(arguments, StyleArgument);
        bool isUserSettings = ChartImageToolSupport.ParseStyle(styleRaw, defaultUserSettings: true);
        string? backgroundRaw = ToolArgs.String(arguments, BackgroundArgument);
        string? themeModeRaw = ToolArgs.String(arguments, ThemeModeArgument);
        bool? includeHeaderArg = ToolArgs.Boolean(arguments, IncludeHeaderArgument);
        (ChartAppearanceThemeRequest themeRequest, bool effectiveIncludeHeader) = ChartImageToolSupport.ResolveStyleOptions(
            isUserSettings,
            backgroundRaw,
            themeModeRaw,
            includeHeaderArg);

        int barCount = ToolArgs.PositiveWithin(
            arguments,
            BarCountArgument,
            McpLimitsContract.EffectiveDefaultChartImageBars(_limits),
            McpLimitsContract.EffectiveMaxChartImageBars(_limits));
        decimal? aspectRatioPer100 = ToolArgs.Decimal(arguments, AspectRatioPer100Argument);
        (int width, int height) = ChartImageSizeResolver.Resolve(
            ToolArgs.Integer(arguments, WidthArgument),
            ToolArgs.Integer(arguments, HeightArgument),
            aspectRatioPer100,
            _limits.DefaultChartImageWidth,
            AiChartImageStyle.MinImageWidthPx,
            _limits.MaxChartImageWidth,
            _limits.DefaultChartImageHeight,
            AiChartImageStyle.MinImageHeightPx,
            _limits.MaxChartImageHeight);
        int lookback = ToolArgs.PositiveWithin(arguments, LookbackArgument, _limits.MaxCandlesPerRequest, _limits.MaxCandlesPerRequest);
        if (ToolArgs.Integer(arguments, LookbackArgument) is not null && lookback < barCount)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{LookbackArgument}' ({lookback}) is smaller than '{BarCountArgument}' ({barCount}).",
                LookbackArgument,
                $"Give at least {barCount}, or omit {LookbackArgument}.");
        }

        string? exportSubdir = ToolArgs.String(arguments, ExportSubdirArgument);
        if (exportSubdir is not null && !ChartExportPathValidator.TryValidateSubdir(exportSubdir, out _, out string? subdirError))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                subdirError ?? $"Invalid '{ExportSubdirArgument}'.",
                ExportSubdirArgument);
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

        List<JsonElement> overlayItems = ChartImageToolSupport.ReadItems(arguments, OverlaysArgument, _limits.MaxImageOverlays);
        List<JsonElement> oscillatorItems = ChartImageToolSupport.ReadItems(arguments, OscillatorsArgument, AiChartImageStyle.MaxOscillatorPanels);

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
            LightGrayBackground: string.Equals(backgroundRaw, BackgroundLightGray, StringComparison.Ordinal),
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
            MaxParallelismOverride: null);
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
    int? MaxParallelismOverride);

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
        // 1. Validate single-image buffer guard (64 MiB) and base geometry.
        long singleImageBytes = (long)request.Width * request.Height * 4L;
        if (singleImageBytes > ExportChartImagesTool.MaxSingleImageBufferBytes)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"Single image buffer ({singleImageBytes.ToString(CultureInfo.InvariantCulture)} bytes) exceeds the 64 MiB limit.",
                "width");
        }

        if (request.ExportSubdir is not null && !ChartExportPathValidator.TryValidateSubdir(request.ExportSubdir, out _, out string? subdirError))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, subdirError ?? "Invalid exportSubdir.", "exportSubdir");
        }

        CheckSize(request.Width, request.Height, request.BarCount, request.IncludeVolume, request.OscillatorItems.Count, headerHeightPx: 0);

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

        // Bind indicator templates once per requested timeframe so timeframe-aware binding is exact.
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

        // 3. Resolve target symbol list (symbols XOR groupId).
        List<string> rawSymbols = await ResolveTargetSymbolsAsync(request, cancellationToken).ConfigureAwait(false);
        string styleName = request.IsUserSettings ? ChartRenderProfile.UserSettingsStyleName : AiChartImageStyle.Name;
        string? resolvedFontFamily = request.IsUserSettings
            ? (string.IsNullOrWhiteSpace(_limits.ChartImageFontFamily) ? DefaultResolvedFontFamily : _limits.ChartImageFontFamily.Trim())
            : null;
        int parallelism = ComputeParallelism(request.Width, request.Height, request.MaxParallelismOverride);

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
        long imageCountLong = (long)rawSymbols.Count * request.TimeFrames.Count;
        if (request.EnforceMcpBatchLimits)
        {
            if (rawSymbols.Count > _limits.MaxChartExportSymbols)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Symbol count ({rawSymbols.Count}) exceeds MaxChartExportSymbols ({_limits.MaxChartExportSymbols}).",
                    request.GroupId is not null ? "limit" : "symbols");
            }

            if (imageCountLong > _limits.MaxChartExportImages)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Requested image count ({imageCountLong.ToString(CultureInfo.InvariantCulture)}) exceeds MaxChartExportImages ({_limits.MaxChartExportImages}).",
                    "timeFrames");
            }

            long totalPixels = imageCountLong * request.Width * request.Height;
            if (totalPixels > ExportChartImagesTool.MaxBatchTotalPixels)
            {
                throw new ToolException(
                    ToolErrorCodes.LimitExceeded,
                    $"Total batch pixels ({totalPixels.ToString(CultureInfo.InvariantCulture)}) exceeds the {ExportChartImagesTool.MaxBatchTotalPixels.ToString(CultureInfo.InvariantCulture)} pixel limit.",
                    "width");
            }
        }

        int requestedCount = checked((int)imageCountLong);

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

            // Validate header height once with a temporary profile check.
            using (ChartRenderProfile probeProfile = ChartRenderProfile.CreateUserSettings(
                       appearanceSnapshot,
                       _limits.ChartImageFontFamily,
                       request.IncludeHeader))
            {
                if (probeProfile.HeaderHeightPx > 0)
                {
                    CheckSize(request.Width, request.Height, request.BarCount, request.IncludeVolume, request.OscillatorItems.Count, probeProfile.HeaderHeightPx);
                }
            }
        }

        // 5. Build deterministic work queue in (symbol, timeFrame) order.
        var workItems = new List<(int Index, string RawSymbol, TimeFrame TimeFrame)>(requestedCount);
        int idx = 0;
        for (int s = 0; s < rawSymbols.Count; s++)
        {
            for (int t = 0; t < request.TimeFrames.Count; t++)
            {
                workItems.Add((idx++, rawSymbols[s], request.TimeFrames[t]));
            }
        }

        var entriesByIndex = new ChartExportManifestEntry?[requestedCount];
        var warningsLock = new object();
        var failuresLock = new object();
        var failures = new List<ChartExportFailureSample>();
        int totalFailures = 0;
        int succeeded = 0;
        int skipped = 0;
        int failed = 0;
        int abortedFlag = 0;
        string? abortReason = null;

        var queue = new ConcurrentQueue<(int Index, string RawSymbol, TimeFrame TimeFrame)>(workItems);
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
                    if (request.IsUserSettings)
                    {
                        workerProfile = ChartRenderProfile.CreateUserSettings(
                            appearanceSnapshot!,
                            _limits.ChartImageFontFamily,
                            request.IncludeHeader);
                    }

                    while (!batchCts.IsCancellationRequested && queue.TryDequeue(out var item))
                    {
                        try
                        {
                            WorkItemOutcome outcome = await ProcessSingleItemAsync(
                                item.RawSymbol,
                                item.TimeFrame,
                                request,
                                bindItems,
                                colorOverrides,
                                boundByTimeFrame[item.TimeFrame],
                                appearanceSnapshot,
                                workerProfile,
                                styleName,
                                batchCts.Token).ConfigureAwait(false);

                            entriesByIndex[item.Index] = outcome.ManifestEntry;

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
                        catch (ToolException ex)
                        {
                            string safeMessage = _sanitizer.Sanitize(ex.Message);
                            string fileName = BuildSafePngFileName(item.RawSymbol, item.TimeFrame);
                            string relKey = string.IsNullOrWhiteSpace(request.ExportSubdir)
                                ? fileName
                                : $"{request.ExportSubdir.Trim('/').Replace('\\', '/')}/{fileName}";
                            entriesByIndex[item.Index] = new ChartExportManifestEntry
                            {
                                RelativeKey = relKey,
                                Symbol = item.RawSymbol,
                                Status = FileChartExportWriteGateway.StatusFailed,
                                Reason = ex.Code,
                                Timeframe = item.TimeFrame.ToString(),
                                Style = styleName,
                                BytesWritten = 0,
                                UpdatedAtUtc = DateTimeOffset.UtcNow,
                            };
                            Interlocked.Increment(ref failed);
                            RecordFailure(
                                failures,
                                failuresLock,
                                ref totalFailures,
                                new ChartExportFailureSample(item.RawSymbol, item.TimeFrame.ToString(), ex.Code, safeMessage));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                        {
                            string safeMessage = _sanitizer.Sanitize(ex.Message);
                            if (Interlocked.CompareExchange(ref abortedFlag, 1, 0) == 0)
                            {
                                abortReason = safeMessage;
                            }

                            string fileName = BuildSafePngFileName(item.RawSymbol, item.TimeFrame);
                            string relKey = string.IsNullOrWhiteSpace(request.ExportSubdir)
                                ? fileName
                                : $"{request.ExportSubdir.Trim('/').Replace('\\', '/')}/{fileName}";
                            entriesByIndex[item.Index] = new ChartExportManifestEntry
                            {
                                RelativeKey = relKey,
                                Symbol = item.RawSymbol,
                                Status = FileChartExportWriteGateway.StatusFailed,
                                Reason = ToolErrorCodes.DataUnavailable,
                                Timeframe = item.TimeFrame.ToString(),
                                Style = styleName,
                                BytesWritten = 0,
                                UpdatedAtUtc = DateTimeOffset.UtcNow,
                            };
                            Interlocked.Increment(ref failed);
                            RecordFailure(
                                failures,
                                failuresLock,
                                ref totalFailures,
                                new ChartExportFailureSample(item.RawSymbol, item.TimeFrame.ToString(), ToolErrorCodes.DataUnavailable, safeMessage));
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
        for (int i = 0; i < entriesByIndex.Length; i++)
        {
            if (entriesByIndex[i] is { } entry)
            {
                manifestEntries.Add(entry);
                if (batchStyleHash is null && !string.IsNullOrEmpty(entry.StyleHash))
                {
                    batchStyleHash = entry.StyleHash;
                }
            }
        }

        bool isAborted = abortedFlag != 0 || cancellationToken.IsCancellationRequested;
        if (isAborted)
        {
            var abortedRequest = new ChartExportManifestWriteRequest
            {
                Subdir = request.ExportSubdir,
                Mode = request.ManifestMode,
                Entries = manifestEntries,
                Aborted = true,
                AbortReason = abortReason ?? "Batch export was aborted.",
                GeneratedAtUtc = DateTimeOffset.UtcNow,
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
            Mode = request.ManifestMode,
            Entries = manifestEntries,
            Aborted = false,
            AbortReason = null,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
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
                Mode = request.ManifestMode,
                Entries = manifestEntries,
                Aborted = true,
                AbortReason = "Batch export was cancelled while writing the manifest.",
                GeneratedAtUtc = DateTimeOffset.UtcNow,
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
            request.EnforceMcpBatchLimits ? _limits.MaxFilterEvaluationSymbols : int.MaxValue,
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

    private async Task<WorkItemOutcome> ProcessSingleItemAsync(
        string rawSymbol,
        TimeFrame timeFrame,
        ChartExportBatchRequest request,
        IReadOnlyList<(JsonElement Item, string Path)> bindItems,
        IReadOnlyList<(string? ColorHex, IReadOnlyDictionary<string, string>? SeriesColors)> colorOverrides,
        IReadOnlyList<RequestedIndicator> indicatorRequests,
        ChartAppearanceSnapshot? appearanceSnapshot,
        ChartRenderProfile? workerProfile,
        string styleName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var itemWarnings = new List<string>();
        ResolvedSymbol resolved = await _symbols.ResolveAsync(rawSymbol, "symbols", request.AllowUnregistered, cancellationToken).ConfigureAwait(false);
        string symbol = resolved.Symbol;
        if (!resolved.IsRegistered)
        {
            itemWarnings.Add(SymbolResolver.OffListWarning(new[] { symbol }));
        }

        string fileName = BuildSafePngFileName(symbol, timeFrame);
        if (!request.Overwrite && _writeGateway.TryPrecheckExistingImage(request.ExportSubdir, fileName, out string existingKey))
        {
            return new WorkItemOutcome(
                ChartExportWriteStatus.Skipped,
                new ChartExportManifestEntry
                {
                    RelativeKey = existingKey,
                    Symbol = symbol,
                    Status = FileChartExportWriteGateway.StatusSkipped,
                    Reason = FileChartExportWriteGateway.FileAlreadyExistsReason,
                    Timeframe = timeFrame.ToString(),
                    Style = styleName,
                    BytesWritten = 0,
                    UpdatedAtUtc = DateTimeOffset.UtcNow,
                },
                StyleHash: null,
                Failure: null,
                Warnings: itemWarnings);
        }

        int loadCount = indicatorRequests.Count > 0 || request.IncludeSavedDrawings ? request.LookbackBars : request.BarCount;
        List<CandleData> loaded;
        if (request.EndDate is { } asOf)
        {
            loaded = await _loader.LoadUpToAsync(symbol, timeFrame, asOf, loadCount, cancellationToken).ConfigureAwait(false);
            if (loaded.Count == 0)
            {
                throw new ToolException(
                    ToolErrorCodes.InsufficientMarketData,
                    $"No stored {timeFrame} bars exist on or before {asOf.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} for {symbol}.",
                    "endDate");
            }
        }
        else
        {
            (loaded, _) = await _loader.LoadAsync(symbol, timeFrame, loadCount, cancellationToken).ConfigureAwait(false);
            if (loaded.Count == 0)
            {
                throw new ToolException(ToolErrorCodes.InsufficientMarketData, $"No stored {timeFrame} bars exist for {symbol}.", "symbols");
            }
        }

        int drawn = Math.Min(request.BarCount, loaded.Count);
        int windowStart = loaded.Count - drawn;
        List<CandleData> drawnCandles = loaded.GetRange(windowStart, drawn);

        var overlays = new List<AiChartOverlay>();
        var oscillators = new List<AiChartOscillator>();
        var drawnIndicatorSpecs = new List<(string Id, string Type, string Panel, JsonElement Item, IReadOnlyList<string> SeriesNames)>();

        if (indicatorRequests.Count > 0)
        {
            List<CoreCandleData> core = loaded.Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToList();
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
                    overlays.Add(new AiChartOverlay(
                        indReq.Id,
                        type,
                        AiChartMovingAverageSet.RepresentativePeriod(type, indReq.Settings.ParameterObject),
                        series,
                        shape,
                        cloud,
                        colorHexOverride,
                        seriesColorOverrides));
                    drawnIndicatorSpecs.Add((indReq.Id, indReq.Entry.Type, "price", bindItems[i].Item, selected.Select(s => s.Name).ToArray()));
                }
                else
                {
                    IReadOnlyList<decimal?>? histogram = request.IncludeHistogram
                        ? AiChartSeriesSelector.SelectHistogram(type, result, windowStart, drawn, indReq.Settings.ParameterObject)
                        : null;
                    oscillators.Add(new AiChartOscillator(
                        indReq.Id,
                        series,
                        indReq.Settings.MinValue,
                        indReq.Settings.MaxValue,
                        indReq.Settings.IncludeZeroBaseline,
                        histogram,
                        request.IsUserSettings ? type : null,
                        colorHexOverride,
                        seriesColorOverrides));
                    drawnIndicatorSpecs.Add((indReq.Id, indReq.Entry.Type, indReq.Id, bindItems[i].Item, selected.Select(s => s.Name).ToArray()));
                }
            }
        }

        IReadOnlyList<ImageSavedDrawing> savedDrawings = Array.Empty<ImageSavedDrawing>();
        if (request.IncludeSavedDrawings && _drawings is not null)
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
                itemWarnings).Drawings;
        }

        string dataAsOf = ToolJson.FormatDate(drawnCandles[^1].Timestamp);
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

        string? indicatorSummary = drawnIndicatorSpecs.Count > 0
            ? string.Join(", ", drawnIndicatorSpecs.Select(spec => spec.Id))
            : null;
        AiChartHeaderMetadata? headerMetadata = request.IsUserSettings && request.IncludeHeader
            ? new AiChartHeaderMetadata(
                Symbol: symbol,
                ShortName: tickerMetadata?.ShortName,
                LongName: tickerMetadata?.LongName,
                Timeframe: timeFrame.ToString(),
                IndicatorSummary: indicatorSummary,
                Brand: HeaderBrand,
                DataAsOf: dataAsOf)
            : null;

        cancellationToken.ThrowIfCancellationRequested();
        var renderRequest = new AiChartImageRequest(
            drawnCandles,
            request.Width,
            request.Height,
            request.LightGrayBackground ? AiChartBackground.LightGray : AiChartBackground.White,
            request.IncludeVolume,
            overlays,
            oscillators,
            Array.Empty<AiChartMarker>(),
            request.IncludeSavedDrawings ? savedDrawings.Select(d => d.Drawing).ToList() : null,
            PriceScaleType.Linear,
            headerMetadata);

        AiChartImageResult image = request.IsUserSettings
            ? AiChartImageRenderer.Render(renderRequest, workerProfile!, cancellationToken)
            : AiChartImageRenderer.Render(renderRequest, cancellationToken);

        if (request.IsUserSettings)
        {
            AddUniqueWarnings(itemWarnings, image.Warnings);
        }

        string? styleHash = request.IsUserSettings
            ? ChartImageToolSupport.ComputeStyleHash(
                appearanceSnapshot!,
                workerProfile!.Palette,
                request.IncludeHeader,
                request.IncludeVolume,
                request.IncludeHistogram,
                request.IncludeSavedDrawings,
                request.Width,
                request.Height,
                drawnCandles.Count,
                drawnIndicatorSpecs,
                image.Legend)
            : null;

        var metadata = new ChartImageMetadata
        {
            Symbol = symbol,
            CompanyName = tickerMetadata?.ShortName ?? tickerMetadata?.LongName ?? string.Empty,
            Timeframe = timeFrame.ToString(),
            StartDate = DateTime.SpecifyKind(drawnCandles[0].Timestamp, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(drawnCandles[^1].Timestamp, DateTimeKind.Utc),
            IndicatorsSummary = indicatorSummary ?? string.Empty,
            GeneratedAt = DateTime.UtcNow,
            Style = styleName,
            StyleHash = styleHash,
            DataAsOf = dataAsOf,
        };

        ChartExportImageWriteResult writeResult = await _writeGateway.WriteImageAsync(
            new ChartExportImageWriteRequest
            {
                FileName = fileName,
                Subdir = request.ExportSubdir,
                PngBytes = image.Png,
                Metadata = metadata,
                Overwrite = request.Overwrite,
            },
            cancellationToken).ConfigureAwait(false);

        string statusString = writeResult.Status switch
        {
            ChartExportWriteStatus.Succeeded => FileChartExportWriteGateway.StatusSucceeded,
            ChartExportWriteStatus.Skipped => FileChartExportWriteGateway.StatusSkipped,
            _ => FileChartExportWriteGateway.StatusFailed,
        };

        var entry = new ChartExportManifestEntry
        {
            RelativeKey = writeResult.RelativeKey,
            Symbol = symbol,
            Status = statusString,
            Reason = writeResult.Reason,
            Timeframe = timeFrame.ToString(),
            Style = styleName,
            StyleHash = styleHash,
            DataAsOf = dataAsOf,
            BytesWritten = writeResult.BytesWritten,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };

        ChartExportFailureSample? failureSample = writeResult.Status == ChartExportWriteStatus.Failed
            ? new ChartExportFailureSample(
                symbol,
                timeFrame.ToString(),
                ToolErrorCodes.DataUnavailable,
                _sanitizer.Sanitize(writeResult.Reason ?? "Failed to write chart image."))
            : null;

        return new WorkItemOutcome(writeResult.Status, entry, styleHash, failureSample, itemWarnings);
    }

    internal static int ComputeParallelism(int width, int height, int? maxParallelismOverride)
    {
        long perWorkerBytes = Math.Max(1L, (long)width * height * 10L);
        int cpuCap = Math.Min(4, Math.Max(1, Environment.ProcessorCount));
        int budgetCap = (int)Math.Clamp(ExportChartImagesTool.ParallelWorkerBudgetBytes / perWorkerBytes, 1L, cpuCap);
        if (maxParallelismOverride is int requested)
        {
            return Math.Clamp(requested, 1, budgetCap);
        }

        return budgetCap;
    }

    private static string BuildSafePngFileName(string symbol, TimeFrame timeFrame)
    {
        string candidate = $"{symbol}_{timeFrame}.png";
        if (ChartExportPathValidator.TryValidatePngFileName(candidate, out _))
        {
            return candidate;
        }

        char[] chars = new char[symbol.Length];
        for (int i = 0; i < symbol.Length; i++)
        {
            char c = symbol[i];
            bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
            chars[i] = ok ? c : '_';
        }

        return $"{new string(chars)}_{timeFrame}.png";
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

    private void CheckSize(int width, int height, int barCount, bool includeVolume, int oscillatorCount, int headerHeightPx = 0)
        => ChartImageToolSupport.ValidateLayoutSize(width, height, barCount, includeVolume, oscillatorCount, headerHeightPx, _limits, includeDetailedHints: false);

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

    private sealed record WorkItemOutcome(
        ChartExportWriteStatus Status,
        ChartExportManifestEntry ManifestEntry,
        string? StyleHash,
        ChartExportFailureSample? Failure,
        IReadOnlyList<string> Warnings);
}
