using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Helpers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_render_chart_image: a PNG chart of the stored bars of one symbol (candles, close line/area, sparklines, standalone indicator,
/// volume, overlay lines, oscillator panels, buy/sell markers) in the fixed style "AiRecognitionV1" or the read-only "UserSettings" style,
/// returned as an image block together with the mapping that turns pixels back into values.
/// </summary>
internal sealed class RenderChartImageTool : IMcpImageTool
{
    private const string SymbolArgument = "symbol";
    private const string TimeFrameArgument = "timeFrame";
    private const string StartDateArgument = ChartImageToolSupport.StartDateArgument;
    private const string EndDateArgument = "endDate";
    private const string CompleteBarsOnlyArgument = ChartImageToolSupport.CompleteBarsOnlyArgument;
    private const string BarCountArgument = "barCount";
    private const string WidthArgument = "width";
    private const string HeightArgument = "height";
    private const string AspectRatioPer100Argument = "aspectRatioPer100";
    private const string BackgroundArgument = ChartImageToolSupport.BackgroundArgument;
    private const string StyleArgument = ChartImageToolSupport.StyleArgument;
    private const string ThemeModeArgument = ChartImageToolSupport.ThemeModeArgument;
    private const string IncludeHeaderArgument = ChartImageToolSupport.IncludeHeaderArgument;
    private const string IncludeVolumeArgument = "includeVolume";
    private const string LookbackArgument = "lookbackBars";
    private const string OverlaysArgument = "overlays";
    private const string OscillatorsArgument = "oscillators";
    private const string MarkersArgument = "markers";
    private const string IncludeHistogramArgument = "includeHistogram";
    private const string IncludeSavedDrawingsArgument = "includeSavedDrawings";
    private const string IncludeBarCoordinatesArgument = "includeBarCoordinates";
    private const string PresetArgument = ChartImageToolSupport.PresetArgument;
    private const string SeriesTypeArgument = ChartImageToolSupport.SeriesTypeArgument;
    private const string NormalizeArgument = ChartImageToolSupport.NormalizeArgument;
    private const string MinBarsToRenderArgument = ChartImageToolSupport.MinBarsToRenderArgument;
    private const string BaselineArgument = ChartImageToolSupport.BaselineArgument;
    private const string MinimalArgument = ChartImageToolSupport.MinimalArgument;
    private const string YAxisScaleModeArgument = ChartImageToolSupport.YAxisScaleModeArgument;
    private const string CompactVerticalPaddingPercentArgument = ChartImageToolSupport.CompactVerticalPaddingPercentArgument;
    private const string ColorArgument = ChartImageToolSupport.ColorArgument;
    private const string SeriesColorsArgument = ChartImageToolSupport.SeriesColorsArgument;
    private const string ThemeModeCurrent = ChartImageToolSupport.ThemeModeCurrent;
    private const string ThemeModeDark = ChartImageToolSupport.ThemeModeDark;
    private const string ThemeModeLight = ChartImageToolSupport.ThemeModeLight;
    private const string DefaultResolvedFontFamily = "system-default";
    private const string HeaderBrand = "StockAnalyzer";
    private const string BarsListUnit = "index counts bars from 0 (the oldest drawn bar); ";
    private const string CountsUnit = "barCountDrawn, barsOmittedCount and legendEntriesInImage are numbers of bars or entries.";
    private const string IchimokuOmissionNote = "Ichimoku ChikouSpan is omitted because it is non-causal; TenkanSen, KijunSen, SenkouSpanA, SenkouSpanB and the Kumo cloud are drawn.";
    private const string IchimokuFutureNote = "The Senkou spans are plotted ahead of the bar they are calculated from, so the part of the cloud beyond the last drawn bar is not drawn.";
    private const string BackgroundWhite = ChartImageToolSupport.BackgroundWhite;
    private const string BackgroundLightGray = ChartImageToolSupport.BackgroundLightGray;
    private const string BackgroundTransparent = ChartImageToolSupport.BackgroundTransparent;
    private const string SideBuy = "Buy";
    private const string SideSell = "Sell";
    private const string CalculatorHint = "Use sa_calculate_indicators for this indicator.";

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly IReadOnlyDrawingDocumentSource? _drawings;
    private readonly IReadOnlyChartAppearanceSource? _appearanceSource;
    private readonly SymbolResolver _symbols;
    private readonly CandleWindowLoader _loader;
    private readonly IndicatorRequestBinder _binder;
    private readonly IndicatorChainPlan _chain;
    private readonly McpLimits _limits;
    private readonly bool _compactDefaults;
    private readonly StockAnalyzer.Core.Services.IResourceBudgetCoordinator? _resourceBudget;
    private readonly bool _chartExportEnabled;

    public RenderChartImageTool(
        IReadOnlyStockAnalyzerGateway gateway,
        SymbolResolver symbols,
        IndicatorCatalog catalog,
        IndicatorSettingsBinder binder,
        IndicatorChainPlan chain,
        McpLimits limits,
        IReadOnlyDrawingDocumentSource? drawings = null,
        bool compactDefaults = false,
        IReadOnlyChartAppearanceSource? appearanceSource = null,
        StockAnalyzer.Core.Services.IResourceBudgetCoordinator? resourceBudget = null,
        bool chartExportEnabled = false)
    {
        _gateway = gateway;
        _drawings = drawings;
        _appearanceSource = appearanceSource;
        _symbols = symbols;
        _loader = new CandleWindowLoader(gateway);
        _binder = new IndicatorRequestBinder(catalog, binder);
        _chain = chain;
        _limits = limits;
        _compactDefaults = compactDefaults;
        _resourceBudget = resourceBudget;
        _chartExportEnabled = chartExportEnabled;
    }

    public string Name => "sa_render_chart_image";

    public string Description =>
        $"Renders stored bars as a PNG chart ({AiChartImageStyle.Name} or {ChartRenderProfile.UserSettingsStyleName}) with sparklines, date range, overlays, oscillators, markers, drawings, and pixel mapping. Returns Base64 PNG only (use sa_export_chart_images to save). Read-only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? CompactUsageHint => "Pass includeBarCoordinates: false, smaller width/height, or a smaller barCount.";

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints { get; } = DateArgumentHints.Merge(
        DateArgumentHints.ForStartAndEndDate,
        ("indicators", "This tool takes overlays (price-scale indicators) and oscillators (one panel each), not 'indicators'."),
        ("derived", "Derived series are not drawn. " + CalculatorHint),
        ("outputTailCount", $"This tool draws the last {BarCountArgument} bars."));

    public string? ExampleArgumentsJson =>
        "{\"symbol\":\"7203-T\",\"timeFrame\":\"D1\",\"barCount\":120,\"overlays\":[{\"id\":\"sma25\",\"type\":\"SMA\",\"parameters\":{\"Period\":25}}],\"oscillators\":[{\"id\":\"rsi14\",\"type\":\"RSI\",\"parameters\":{\"Period\":14}}]}";

    public string InputSchemaJson
    {
        get
        {
            ToolSchema indicator = ChartImageToolSupport.BuildIndicatorSchema();
            ToolSchema marker = ToolSchema.Object()
                .String("date", $"Bar date ({ToolJson.DateFormat}).", required: true)
                .String("side", "Buy or Sell marker.", required: true, allowedValues: new[] { SideBuy, SideSell });

            return ChartImageToolSupport.CompactTypedParameterAnnotations(ToolSchema.Object()
                .String(SymbolArgument, "Ticker; '.'/'-' interchangeable.", required: true)
                .String(TimeFrameArgument, $"{ToolArgs.SupportedTimeFrameNames} only.", required: true, allowedValues: Enum.GetNames<TimeFrame>())
                .String(StartDateArgument, $"First bar date ({ToolJson.DateFormat}, exclusive with barCount).")
                .String(EndDateArgument, $"Last bar date ({ToolJson.DateFormat}, inclusive). Default latest.")
                .Boolean(CompleteBarsOnlyArgument, "Drop partial trailing W1/MN1 bar. Default false.")
                .Integer(
                    BarCountArgument,
                    $"Bars to draw up to endDate (max {McpLimitsContract.EffectiveMaxChartImageBars(_limits)}).",
                    defaultValue: McpLimitsContract.EffectiveDefaultChartImageBars(_limits),
                    minimum: 1,
                    maximum: McpLimitsContract.EffectiveMaxChartImageBars(_limits))
                .Integer(WidthArgument, "Image width in pixels.", defaultValue: _limits.DefaultChartImageWidth, minimum: _limits.MinCompactImageWidthPx, maximum: _limits.MaxChartImageWidth)
                .Integer(HeightArgument, "Image height in pixels.", defaultValue: _limits.DefaultChartImageHeight, minimum: _limits.MinCompactImageHeightPx, maximum: _limits.MaxChartImageHeight)
                .Number(AspectRatioPer100Argument, "Aspect ratio R: Width 100 : Height R.", minimum: ChartImageExportLimits.MinAspectRatioPercent, maximum: ChartImageExportLimits.MaxAspectRatioPercent)
                .String(BackgroundArgument, "Background: White, LightGray, Transparent, or #RRGGBB (UserSettings).")
                .String(StyleArgument, "Chart style. Default AiRecognitionV1.", allowedValues: new[] { AiChartImageStyle.Name, ChartRenderProfile.UserSettingsStyleName })
                .String(ThemeModeArgument, "Theme for UserSettings. Default Current.", allowedValues: new[] { ThemeModeCurrent, ThemeModeDark, ThemeModeLight })
                .Boolean(IncludeHeaderArgument, "Draw header band (UserSettings default true).")
                .Boolean(IncludeVolumeArgument, "Draw volume panel. Default true (false for Sparkline/None).")
                .Boolean(ChartImageToolSupport.OverlayVolumeMAArgument, "Overlay VolumeMA lines in volume panel. Default false.")
                .Boolean(IncludeHistogramArgument, "Draw oscillator histogram bars. Default false.")
                .Boolean(IncludeSavedDrawingsArgument, "Draw saved user chart drawings. Default false.")
                .Boolean(IncludeBarCoordinatesArgument, $"Include bars coordinate array. Default {(_compactDefaults ? "false" : "true")}.")
                .String(PresetArgument, "Layout preset (Sparkline; UserSettings only).", allowedValues: ChartImageToolSupport.AllowedPresetValues)
                .String(ChartImageToolSupport.ChartTypeArgument, "UserSettings only.", allowedValues: Enum.GetNames<ChartType>())
                .NestedObject(ChartImageToolSupport.ParametersArgument, ChartImageToolSupport.TypedParametersDescription, ChartImageToolSupport.TypedParametersSchema())
                .String(SeriesTypeArgument, "Primary series type.", allowedValues: ChartImageToolSupport.AllowedSeriesTypeValues)
                .String(NormalizeArgument, "Series normalization.", allowedValues: ChartImageToolSupport.AllowedNormalizeValues)
                .Integer(MinBarsToRenderArgument, "Minimum bars for normalized series.", defaultValue: _limits.MinBarsToRenderNormalized, minimum: 2, maximum: 60)
                .NestedObject(BaselineArgument, "Horizontal baseline split options.", ChartImageToolSupport.BuildBaselineSchema())
                .NestedObject(MinimalArgument, "Chrome visibility and outer padding options.", ChartImageToolSupport.BuildMinimalSchema())
                .String(YAxisScaleModeArgument, "Standalone indicator Y-axis: IndicatorAuto or PriceRange.", allowedValues: ChartImageToolSupport.AllowedYAxisScaleModeValues)
                .Number(CompactVerticalPaddingPercentArgument, "Compact vertical padding percent.", minimum: 0m, maximum: 20m)
                .Integer(
                    LookbackArgument,
                    $"Stored bars loaded for indicator calculations (max {_limits.MaxCandlesPerRequest}).",
                    defaultValue: _limits.MaxCandlesPerRequest,
                    minimum: 1,
                    maximum: _limits.MaxCandlesPerRequest)
                .ObjectArray(OverlaysArgument, $"Price-scale overlay indicators (max {_limits.MaxImageOverlays}).", indicator)
                .ObjectArray(OscillatorsArgument, $"Oscillator panel indicators (max {AiChartImageStyle.MaxOscillatorPanels}).", indicator)
                .ObjectArray(MarkersArgument, $"Buy/sell markers on drawn bars (max {_limits.MaxImageMarkers}).", marker)
                .Boolean(SymbolResolver.AllowUnregisteredArgument, "Accept unregistered symbols with stored daily bars. Default false.")
                .ObjectArray(
                    ChartImageToolSupport.ComparisonSeriesArgument,
                    $"Comparison series (max {1 + _limits.MaxComparisonTargets}, UserSettings).",
                    ChartImageToolSupport.BuildComparisonSeriesItemSchema())
                .ObjectArray(
                    ChartImageToolSupport.HorizontalLinesArgument,
                    "Optional horizontal price guide lines on the price panel.",
                    ChartImageToolSupport.BuildHorizontalLinesItemSchema(),
                    minItems: 1)
                .ObjectArray(
                    ChartImageToolSupport.BarsArgument,
                    "Optional inline OHLCV bars to render without reading stored market data.",
                    ChartImageToolSupport.BuildBarsItemSchema(),
                    minItems: 1)
                .Build());
        }
    }

    public async Task<ToolImageResult> InvokeImageAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        bool allowUnregistered = ToolArgs.Boolean(arguments, SymbolResolver.AllowUnregisteredArgument) ?? false;
        TimeFrame timeFrame = ToolArgs.SupportedTimeFrame(arguments, TimeFrameArgument);
        DateOnly? startDate = ToolArgs.Date(arguments, StartDateArgument);
        DateOnly? endDate = ToolArgs.Date(arguments, EndDateArgument);
        bool completeBarsOnly = ToolArgs.Boolean(arguments, CompleteBarsOnlyArgument) ?? false;
        bool? explicitIncludeVolume = ToolArgs.Boolean(arguments, IncludeVolumeArgument);
        bool overlayVolumeMA = ChartImageToolSupport.ParseOverlayVolumeMA(arguments);
        bool includeHistogram = ToolArgs.Boolean(arguments, IncludeHistogramArgument) ?? false;
        bool includeSavedDrawings = ToolArgs.Boolean(arguments, IncludeSavedDrawingsArgument) ?? false;
        bool includeBarCoordinates = ToolArgs.Boolean(arguments, IncludeBarCoordinatesArgument) ?? !_compactDefaults;

        string? styleRaw = ToolArgs.String(arguments, StyleArgument);
        bool isUserSettings = ChartImageToolSupport.ParseStyle(styleRaw, defaultUserSettings: false);
        IReadOnlyList<ChartImageToolSupport.ComparisonSeriesRawItem>? comparisonRaw = ChartImageToolSupport.ParseComparisonSeriesInput(
            arguments,
            1 + _limits.MaxComparisonTargets,
            isUserSettings);
        IReadOnlyList<AiChartHorizontalLine>? horizontalLines = ChartImageToolSupport.ParseHorizontalLinesInput(
            arguments,
            _limits.MaxImageHorizontalLines);
        IReadOnlyList<CandleData>? inlineBars = ChartImageToolSupport.ParseInlineBarsInput(
            arguments,
            _limits.MaxCandlesPerRequest);
        if (inlineBars is not null)
        {
            if (includeSavedDrawings)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{IncludeSavedDrawingsArgument}' cannot be true when '{ChartImageToolSupport.BarsArgument}' is specified.",
                    IncludeSavedDrawingsArgument);
            }

            if (comparisonRaw is not null)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{ChartImageToolSupport.ComparisonSeriesArgument}' cannot be combined with '{ChartImageToolSupport.BarsArgument}'.",
                    ChartImageToolSupport.ComparisonSeriesArgument);
            }

            if (allowUnregistered)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{SymbolResolver.AllowUnregisteredArgument}' cannot be true when '{ChartImageToolSupport.BarsArgument}' is specified.",
                    SymbolResolver.AllowUnregisteredArgument);
            }
        }
        string? savedTarget = ChartImageToolSupport.SavedTarget(arguments, comparisonRaw is not null, includeSavedDrawings);
        string? backgroundRaw = ToolArgs.String(arguments, BackgroundArgument);
        ChartBackgroundSpec? explicitBackgroundSpec = ChartImageToolSupport.ParseChartBackground(backgroundRaw, isUserSettings);
        AiChartBackground? explicitBackground = explicitBackgroundSpec?.ToAiChartBackground();
        string? themeModeRaw = ToolArgs.String(arguments, ThemeModeArgument);
        bool? includeHeaderArg = ToolArgs.Boolean(arguments, IncludeHeaderArgument);

        List<JsonElement> overlayItems = ChartImageToolSupport.ReadItems(arguments, OverlaysArgument, _limits.MaxImageOverlays);
        List<JsonElement> oscillatorItems = ChartImageToolSupport.ReadItems(arguments, OscillatorsArgument, AiChartImageStyle.MaxOscillatorPanels);
        List<JsonElement> markerItems = ChartImageToolSupport.ReadItems(arguments, MarkersArgument, _limits.MaxImageMarkers);

        ParsedChartExtensionOptions ext = ChartImageToolSupport.ParseExtensionOptions(
            arguments,
            isUserSettings,
            explicitBackground,
            _limits,
            explicitIncludeVolume,
            includeSavedDrawings,
            markerItems.Count,
            overlayItems.Count,
            oscillatorItems.Count,
            exportIndicatorsSeparately: false,
            isBatchExport: false,
            explicitBackgroundSpec: explicitBackgroundSpec,
            hasComparisonSeries: comparisonRaw is not null);
        ChartImageToolSupport.ValidateHorizontalLinesCompatibility(horizontalLines, comparisonRaw is not null, ext);

        if (comparisonRaw is not null)
        {
            if (ext.ChartType.HasValue)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Top-level '{ChartImageToolSupport.ChartTypeArgument}' cannot be combined with '{ChartImageToolSupport.ComparisonSeriesArgument}'; set '{ChartImageToolSupport.ChartTypeArgument}' per series item instead.",
                    ChartImageToolSupport.ChartTypeArgument);
            }

            if (ext.ExplicitSeriesType)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Top-level '{SeriesTypeArgument}' cannot be combined with '{ChartImageToolSupport.ComparisonSeriesArgument}'; set '{ChartImageToolSupport.ChartTypeArgument}' per series item instead.",
                    SeriesTypeArgument);
            }

            if (includeSavedDrawings && savedTarget is null)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{IncludeSavedDrawingsArgument}' is not supported with '{ChartImageToolSupport.ComparisonSeriesArgument}'.",
                    IncludeSavedDrawingsArgument);
            }

            _ = ChartImageToolSupport.ResolveComparisonNormalization(ext);
        }

        (ChartAppearanceThemeRequest themeRequest, bool effectiveIncludeHeader) = ChartImageToolSupport.ResolveStyleOptions(
            isUserSettings,
            backgroundRaw,
            themeModeRaw,
            includeHeaderArg,
            ext.Preset);

        bool includeVolume = explicitIncludeVolume
            ?? (ext.SeriesType == AiChartPrimarySeriesType.None || ext.Preset == AiChartPreset.Sparkline ? false : true);
        includeVolume = ChartImageToolSupport.ResolveTypedVolume(ext, includeVolume);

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

        decimal? aspectRatioPer100 = ToolArgs.Decimal(arguments, AspectRatioPer100Argument);
        (int width, int height, bool isCompact) = ChartImageSizeResolver.ResolveWithCompactMode(
            ToolArgs.Integer(arguments, WidthArgument),
            ToolArgs.Integer(arguments, HeightArgument),
            aspectRatioPer100,
            _limits,
            ext.Preset,
            isUserSettings);

        bool explicitLookback = ToolArgs.Integer(arguments, LookbackArgument) is not null;
        int lookback = ToolArgs.PositiveWithin(arguments, LookbackArgument, _limits.MaxCandlesPerRequest, _limits.MaxCandlesPerRequest);
        if (explicitLookback && requestedBarCount.HasValue && lookback < requestedBarCount.Value)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{LookbackArgument}' ({lookback}) is smaller than '{BarCountArgument}' ({requestedBarCount.Value}).",
                LookbackArgument,
                $"Give at least {requestedBarCount.Value}, or omit {LookbackArgument}.");
        }

        int? preflightBarCount = requestedBarCount.HasValue && inlineBars is not null
            ? Math.Min(requestedBarCount.Value, inlineBars.Count)
            : requestedBarCount;

        AiChartLayoutOptions? preflightLayout = ChartImageToolSupport.BuildLayoutOptions(
            ext,
            isUserSettings,
            isCompact,
            snapshot: null,
            _limits,
            preflightBarCount,
            effectiveIncludeHeader);

        List<(JsonElement item, string)> bindItems;
        List<(string? ColorHex, IReadOnlyDictionary<string, string>? SeriesColors)> colorOverrides;
        List<RequestedIndicator> requests;
        int physicalOscillatorCount;

        if (overlayVolumeMA)
        {
            (bindItems, colorOverrides, requests) = BindIndicators(overlayItems, oscillatorItems, timeFrame, comparisonRaw is not null);
            ChartImageToolSupport.ValidateOverlayVolumeMA(
                includeVolume,
                comparisonRaw is not null,
                ext,
                exportIndicatorsSeparately: false,
                overlayItems.Count,
                oscillatorItems,
                requests);
            physicalOscillatorCount = ChartImageToolSupport.CountPhysicalOscillators(requests, overlayItems.Count, overlayVolumeMA: true);
            if (preflightBarCount.HasValue)
            {
                CheckSize(width, height, preflightBarCount.Value, includeVolume, physicalOscillatorCount, headerHeightPx: 0, preflightLayout);
            }
        }
        else
        {
            physicalOscillatorCount = oscillatorItems.Count;
            if (preflightBarCount.HasValue)
            {
                CheckSize(width, height, preflightBarCount.Value, includeVolume, physicalOscillatorCount, headerHeightPx: 0, preflightLayout);
            }

            (bindItems, colorOverrides, requests) = BindIndicators(overlayItems, oscillatorItems, timeFrame, comparisonRaw is not null);
        }

        ChartAppearanceSnapshot? appearanceSnapshot = null;
        ChartRenderProfile? userProfile = null;
        try
        {
            ChartBackgroundSpec effectiveBackgroundSpec = ChartImageToolSupport.ResolveEffectiveBackgroundSpec(
                isUserSettings,
                explicitBackgroundSpec,
                snapshot: null);
            AiChartBackground effectiveBackground = effectiveBackgroundSpec.ToAiChartBackground();

            if (isUserSettings)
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
                    appearanceSnapshot = await ChartImageToolSupport.LoadAppearanceAsync(_appearanceSource, ext, themeRequest, cancellationToken).ConfigureAwait(false);
                }
                catch (DataUnavailableException)
                {
                    throw new ToolException(
                        ToolErrorCodes.DataUnavailable,
                        "User chart appearance settings could not be read.",
                        hint: $"Check user chart appearance settings files, or use style '{AiChartImageStyle.Name}'.");
                }

                effectiveBackgroundSpec = ChartImageToolSupport.ResolveEffectiveBackgroundSpec(
                    isUserSettings,
                    explicitBackgroundSpec,
                    appearanceSnapshot);
                effectiveBackground = effectiveBackgroundSpec.ToAiChartBackground();
                userProfile = ChartRenderProfile.CreateUserSettings(
                    appearanceSnapshot,
                    _limits.ChartImageFontFamily,
                    effectiveIncludeHeader,
                    effectiveBackgroundSpec);
            }

            AiChartLayoutOptions? layoutOptions = ChartImageToolSupport.BuildLayoutOptions(
                ext,
                isUserSettings,
                isCompact,
                appearanceSnapshot,
                _limits,
                preflightBarCount,
                effectiveIncludeHeader);

            int headerHeightPx = userProfile?.HeaderHeightPx ?? 0;
            if (preflightBarCount.HasValue && headerHeightPx > 0)
            {
                CheckSize(width, height, preflightBarCount.Value, includeVolume, physicalOscillatorCount, headerHeightPx, layoutOptions);
            }

            var warnings = new List<string>();
            string rawSymbol = ToolArgs.String(arguments, SymbolArgument)!;
            bool isInlineBars = inlineBars is not null;
            string symbol;
            SymbolLookupSnapshot? lookupSnapshot = null;
            IDisposable? snapshotScope = null;
            if (isInlineBars)
            {
                symbol = SymbolResolver.ValidateShapePreservingAmbiguous(rawSymbol, SymbolArgument);
            }
            else
            {
                _ = SymbolResolver.ValidateShapePreservingAmbiguous(rawSymbol, SymbolArgument);
                lookupSnapshot = await _symbols.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
                snapshotScope = SymbolLookupSnapshotScope.Enter(lookupSnapshot);
                ResolvedSymbol resolved = await _symbols.ResolveAsync(rawSymbol, SymbolArgument, allowUnregistered, cancellationToken).ConfigureAwait(false);
                symbol = resolved.Symbol;
                if (!resolved.IsRegistered)
                {
                    warnings.Add(SymbolResolver.OffListWarning(new[] { symbol }));
                }
            }

            using IDisposable? ownedSnapshotScope = snapshotScope;

            var notes = new List<string>
            {
                "Do not read prices from the picture: take numbers from bars and from sa_calculate_indicators.",
            };
            if (!_chartExportEnabled)
            {
                notes.Add($"Batch export to disk ('sa_export_chart_images') is inactive in this session (requires '{CommandLine.McpCommandLine.EnableChartExportToken}').");
            }

            if (comparisonRaw is not null)
            {
                return await InvokeComparisonImageAsync(
                    comparisonRaw,
                    savedTarget,
                    symbol,
                    timeFrame,
                    startDate,
                    endDate,
                    completeBarsOnly,
                    requestedBarCount,
                    lookback,
                    effectiveMaxBars,
                    width,
                    height,
                    isCompact,
                    includeVolume,
                    includeHistogram,
                    includeBarCoordinates,
                    effectiveIncludeHeader,
                    allowUnregistered,
                    ext,
                    appearanceSnapshot!,
                    userProfile!,
                    effectiveBackground,
                    effectiveBackgroundSpec,
                    bindItems,
                    colorOverrides,
                    overlayItems.Count,
                    oscillatorItems.Count,
                    requests,
                    markerItems,
                    notes,
                    warnings,
                    cancellationToken).ConfigureAwait(false);
            }

            List<CandleData> loaded;
            int windowStart;
            int drawn;
            ChartDerivedFromEvidence? derivedFrom = null;
            if (isInlineBars)
            {
                loaded = new List<CandleData>(inlineBars!.Count);
                for (int i = 0; i < inlineBars.Count; i++)
                {
                    CandleData bar = inlineBars[i];
                    if (endDate.HasValue && DateOnly.FromDateTime(bar.Timestamp) > endDate.Value)
                    {
                        break;
                    }

                    loaded.Add(bar);
                }

                if (loaded.Count == 0)
                {
                    throw new ToolException(
                        ToolErrorCodes.InsufficientMarketData,
                        endDate is { } asOf
                            ? $"No supplied {timeFrame} bars exist on or before {asOf.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)}."
                            : $"No supplied {timeFrame} bars exist.",
                        endDate.HasValue ? EndDateArgument : ChartImageToolSupport.BarsArgument);
                }

                // Only evaluate partial trailing period when caller explicitly provides endDate;
                // omitted endDate treats all supplied bars in the requested timeFrame as finalized.
                if (endDate.HasValue
                    && completeBarsOnly
                    && TimeFrameAggregator.IsPartialPeriod(loaded[^1].Timestamp, timeFrame, endDate.Value.ToDateTime(TimeOnly.MinValue)))
                {
                    loaded.RemoveAt(loaded.Count - 1);
                    if (loaded.Count == 0)
                    {
                        throw new ToolException(
                            ToolErrorCodes.InsufficientMarketData,
                            $"No complete {timeFrame} bars remain on or before {endDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)}.",
                            EndDateArgument);
                    }
                }

                if (startDate.HasValue)
                {
                    int startIdx = loaded.FindIndex(c => DateOnly.FromDateTime(c.Timestamp) >= startDate.Value);
                    if (startIdx < 0)
                    {
                        throw new ToolException(
                            ToolErrorCodes.InsufficientMarketData,
                            $"No supplied {timeFrame} bars exist on or after {startDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)}.",
                            StartDateArgument);
                    }

                    windowStart = startIdx;
                    drawn = loaded.Count - startIdx;
                    if (drawn > effectiveMaxBars)
                    {
                        throw new ToolException(
                            ToolErrorCodes.LimitExceeded,
                            $"Requested window spans {drawn} bars, exceeding maximum {effectiveMaxBars}.",
                            StartDateArgument,
                            $"Narrow startDate/endDate to at most {effectiveMaxBars} bars.");
                    }
                }
                else
                {
                    drawn = Math.Min(requestedBarCount!.Value, loaded.Count);
                    windowStart = loaded.Count - drawn;
                    if (drawn < requestedBarCount.Value)
                    {
                        notes.Add($"Only {loaded.Count} bars are supplied in this window, so {drawn} bars are drawn instead of the {requestedBarCount.Value} asked for.");
                    }
                }
            }
            else if (startDate.HasValue || completeBarsOnly)
            {
                int loadCount = startDate.HasValue
                    ? lookback
                    : (ext.ChartType.HasValue || requests.Count > 0 || includeSavedDrawings ? lookback : requestedBarCount!.Value);
                CandleRangeWindowResult rangeWindow = await _loader.LoadInRangeAsync(
                    symbol,
                    timeFrame,
                    startDate,
                    endDate,
                    requestedBarCount,
                    loadCount,
                    effectiveMaxBars,
                    explicitLookback,
                    completeBarsOnly,
                    cancellationToken).ConfigureAwait(false);
                loaded = rangeWindow.LoadedBars;
                windowStart = rangeWindow.WindowStart;
                drawn = rangeWindow.DrawnCount;
                derivedFrom = rangeWindow.DerivedFrom;
                if (requestedBarCount.HasValue && drawn < requestedBarCount.Value)
                {
                    notes.Add($"Only {loaded.Count} bars are stored in this window, so {drawn} bars are drawn instead of the {requestedBarCount.Value} asked for.");
                }
            }
            else
            {
                int count = ext.ChartType.HasValue || requests.Count > 0 || includeSavedDrawings ? lookback : requestedBarCount!.Value;
                bool isSynthetic = CandleWindowLoader.IsSyntheticCandidate(symbol);
                SyntheticCandleComputationResult? singlePassDiag = null;
                if (isSynthetic && SyntheticSymbolParser.TryParse(symbol, out SyntheticSymbolExpression synthExpr))
                {
                    int diagCount = !endDate.HasValue && TimeFrameAggregator.IsPeriodFrame(timeFrame)
                        ? count + 1
                        : count;
                    singlePassDiag = await _gateway
                        .GetSyntheticDiagnosticsAsync(symbol, timeFrame, diagCount, endDate, cancellationToken)
                        .ConfigureAwait(false);
                    if (singlePassDiag is { } diagResult)
                    {
                        List<CandleData> synthBars = diagResult.Candles.ToList();
                        if (!endDate.HasValue && TimeFrameAggregator.IsPeriodFrame(timeFrame) && synthBars.Count > count)
                        {
                            synthBars = synthBars.Skip(synthBars.Count - count).ToList();
                        }

                        if (synthBars.Count == 0)
                        {
                            if (endDate is { } asOf)
                            {
                                throw new ToolException(
                                    ToolErrorCodes.InsufficientMarketData,
                                    $"No stored {timeFrame} bars exist on or before {asOf.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} for {symbol}.",
                                    EndDateArgument,
                                    derivedFrom: ChartDerivedFromEvidence.Create(synthExpr, diagResult),
                                    missingReason: diagResult.ToMissingReasonCode() ?? ChartMissingReasonCodes.AsOfNoBars);
                            }

                            throw new ToolException(
                                ToolErrorCodes.InsufficientMarketData,
                                $"No stored {timeFrame} bars exist for {symbol}.",
                                SymbolArgument,
                                derivedFrom: ChartDerivedFromEvidence.Create(synthExpr, diagResult),
                                missingReason: diagResult.ToMissingReasonCode() ?? ChartMissingReasonCodes.StrictAlignmentEmpty);
                        }

                        loaded = synthBars;
                        derivedFrom = ChartDerivedFromEvidence.Create(synthExpr, diagResult);
                    }
                    else
                    {
                        loaded = null!;
                    }
                }
                else
                {
                    loaded = null!;
                }

                if (loaded is null)
                {
                    if (endDate is { } asOf)
                    {
                        loaded = await _loader.LoadUpToAsync(symbol, timeFrame, asOf, count, cancellationToken).ConfigureAwait(false);
                        if (loaded.Count == 0)
                        {
                            throw new ToolException(
                                ToolErrorCodes.InsufficientMarketData,
                                $"No stored {timeFrame} bars exist on or before {asOf.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} for {symbol}.",
                                EndDateArgument);
                        }
                    }
                    else
                    {
                        (loaded, _) = await _loader.LoadAsync(symbol, timeFrame, count, cancellationToken).ConfigureAwait(false);
                        if (loaded.Count == 0)
                        {
                            throw new ToolException(ToolErrorCodes.InsufficientMarketData, $"No stored {timeFrame} bars exist for {symbol}.", SymbolArgument);
                        }
                    }

                    derivedFrom = await _loader.ResolveDerivedFromAsync(symbol, timeFrame, endDate, cancellationToken).ConfigureAwait(false);
                }

                drawn = Math.Min(requestedBarCount!.Value, loaded.Count);
                windowStart = loaded.Count - drawn;
                if (drawn < requestedBarCount.Value)
                {
                    notes.Add($"Only {loaded.Count} bars are stored in this window, so {drawn} bars are drawn instead of the {requestedBarCount.Value} asked for.");
                }
            }

            if (startDate.HasValue)
            {
                CheckSize(width, height, drawn, includeVolume, physicalOscillatorCount, headerHeightPx, layoutOptions);
            }

            List<CandleData> drawnCandles = loaded.GetRange(windowStart, drawn);

            var overlays = new List<AiChartOverlay>();
            var oscillators = new List<AiChartOscillator>();
            var volumeLines = new List<AiChartOscillator>();
            var drawnIndicatorSpecs = new List<(string Id, string Type, string Panel, JsonElement Item, IReadOnlyList<string> SeriesNames)>();
            if (requests.Count > 0)
            {
                var core = new CoreCandleData[loaded.Count];
                for (int cIdx = 0; cIdx < loaded.Count; cIdx++)
                {
                    CandleData candle = loaded[cIdx];
                    core[cIdx] = new CoreCandleData(candle.Timestamp, candle.Open, candle.High, candle.Low, candle.Close, candle.Volume);
                }

                if (overlayVolumeMA)
                {
                    for (int i = overlayItems.Count; i < requests.Count; i++)
                    {
                        RequestedIndicator volRequest = requests[i];
                        var volType = Enum.Parse<IndicatorType>(volRequest.Entry.Type);
                        if (!AiChartVolumeLinePolicy.IsVolumeMovingAverage(volType))
                        {
                            continue;
                        }

                        int period = AiChartVolumeLinePolicy.ResolveVolumeMAPeriod(volRequest.Settings.ParameterObject);
                        if (!AiChartVolumeLinePolicy.ValidateVolumeWindowForMA(core, period, cancellationToken, out string? safetyError))
                        {
                            throw new ToolException(
                                ToolErrorCodes.InvalidIndicatorParameter,
                                $"{volRequest.Entry.Type} could not be calculated: {safetyError}",
                                volRequest.Path,
                                CalculatorHint);
                        }
                    }
                }

                Dictionary<string, IIndicatorResult> results = await CalculateAsync(core, requests.Select(r => r.Settings).ToList(), timeFrame, endDate, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                for (int i = 0; i < requests.Count; i++)
                {
                    RequestedIndicator request = requests[i];
                    var type = Enum.Parse<IndicatorType>(request.Entry.Type);
                    if (!results.TryGetValue(request.Settings.Id, out IIndicatorResult? result) || !result.IsSuccessful)
                    {
                        throw new ToolException(
                            ToolErrorCodes.InvalidIndicatorParameter,
                            $"{request.Entry.Type} could not be calculated: {result?.ErrorMessage ?? "no result"}.",
                            request.Path,
                            CalculatorHint);
                    }

                    bool isOverlay = i < overlayItems.Count;
                    bool isVolumeLine = !isOverlay && overlayVolumeMA && AiChartVolumeLinePolicy.IsVolumeMovingAverage(type);
                    bool ichimoku = type == IndicatorType.Ichimoku;
                    IReadOnlyList<AiChartSelectedSeries> selected = ichimoku
                        ? AiChartSeriesSelector.SelectNamed(result, ChartImageToolSupport.IchimokuDrawnSeries, windowStart, drawn)
                        : AiChartSeriesSelector.Select(type, result, windowStart, drawn, request.Settings.ParameterObject);
                    IReadOnlyList<decimal?>? histogram = !isOverlay && !isVolumeLine && includeHistogram
                        ? AiChartSeriesSelector.SelectHistogram(type, result, windowStart, drawn, request.Settings.ParameterObject)
                        : null;
                    if (selected.Count == 0 && histogram is null)
                    {
                        if (ext.SeriesType == AiChartPrimarySeriesType.None)
                        {
                            throw new ToolException(
                                ToolErrorCodes.InsufficientMarketData,
                                $"'{request.Id}' ({request.Entry.Type}) has no non-null values in the drawn window.");
                        }

                        notes.Add($"'{request.Id}' ({request.Entry.Type}) has no value to draw in the drawn window (the stored history may be shorter than its warm-up), so it is not drawn.");
                        continue;
                    }

                    AiChartLineSeries[] series = selected.Select(s => new AiChartLineSeries(s.Name, s.Values)).ToArray();
                    string? colorHexOverride = isUserSettings ? colorOverrides[i].ColorHex : null;
                    IReadOnlyDictionary<string, string>? seriesColorOverrides = isUserSettings ? colorOverrides[i].SeriesColors : null;
                    if (isOverlay)
                    {
                        AiChartCloud? cloud = ichimoku ? ChartImageToolSupport.CloudOf(selected) : null;
                        AiChartLineShape shape = type == IndicatorType.ParabolicSAR ? AiChartLineShape.Dots : AiChartLineShape.Line;
                        overlays.Add(new AiChartOverlay(
                            request.Id,
                            type,
                            AiChartMovingAverageSet.RepresentativePeriod(type, request.Settings.ParameterObject),
                            series,
                            shape,
                            cloud,
                            colorHexOverride,
                            seriesColorOverrides));
                        drawnIndicatorSpecs.Add((request.Id, request.Entry.Type, "price", bindItems[i].item, selected.Select(s => s.Name).ToArray()));
                        if (ichimoku)
                        {
                            AddOnce(notes, IchimokuOmissionNote);
                            AddOnce(notes, IchimokuFutureNote);
                        }
                    }
                    else if (isVolumeLine)
                    {
                        volumeLines.Add(new AiChartOscillator(
                            request.Id,
                            series,
                            FixedMin: null,
                            FixedMax: null,
                            IncludeZeroBaseline: false,
                            HistogramValues: null,
                            Type: type,
                            ColorHexOverride: colorHexOverride,
                            SeriesColorHexOverrides: seriesColorOverrides));
                        drawnIndicatorSpecs.Add((request.Id, request.Entry.Type, AiChartVolumeLinePolicy.VolumePanelId, bindItems[i].item, selected.Select(s => s.Name).ToArray()));
                    }
                    else
                    {
                        if (includeHistogram && histogram is null)
                        {
                            notes.Add($"'{request.Id}' ({request.Entry.Type}) has no histogram series with a value in the drawn window, so no histogram is drawn for it.");
                        }

                        oscillators.Add(new AiChartOscillator(
                            request.Id,
                            series,
                            request.Settings.MinValue,
                            request.Settings.MaxValue,
                            request.Settings.IncludeZeroBaseline,
                            histogram,
                            isUserSettings ? type : null,
                            colorHexOverride,
                            seriesColorOverrides));
                        drawnIndicatorSpecs.Add((request.Id, request.Entry.Type, request.Id, bindItems[i].item, selected.Select(s => s.Name).ToArray()));
                    }
                }
            }

            var markers = new List<AiChartMarker>();
            var markerEcho = new List<(string Date, string Side, int Index)>();
            for (int i = 0; i < markerItems.Count; i++)
            {
                string text = markerItems[i].GetProperty("date").GetString()!;
                string side = markerItems[i].GetProperty("side").GetString()!;
                string path = $"{MarkersArgument}[{i}].date";
                if (!DateOnly.TryParseExact(text, ToolJson.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{path}' must be a date in the form {ToolJson.DateFormat}.", path);
                }

                int index = drawnCandles.FindIndex(c => DateOnly.FromDateTime(c.Timestamp) == date);
                if (index < 0)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"No drawn bar is dated {text}.",
                        path,
                        $"Use the date of a drawn bar, from {ToolJson.FormatDate(drawnCandles[0].Timestamp)} to {ToolJson.FormatDate(drawnCandles[^1].Timestamp)} (the dates in bars; a non-trading day has no bar).");
                }

                markers.Add(new AiChartMarker(index, side == SideBuy));
                markerEcho.Add((text, side, index));
            }

            ImageSavedDrawingSelection savedSelection = ImageSavedDrawingSelection.Empty;
            if (includeSavedDrawings)
            {
                savedSelection = await ReadSavedDrawingsAsync(symbol, timeFrame, loaded.Select(c => c.Timestamp).ToList(), windowStart, endDate, notes, warnings, cancellationToken).ConfigureAwait(false);
            }

            IReadOnlyList<ImageSavedDrawing> savedDrawings = savedSelection.Drawings;
            string dataAsOf = ToolJson.FormatDate(drawnCandles[^1].Timestamp);
            AiChartHeaderMetadata? headerMetadata = null;
            if (isUserSettings && effectiveIncludeHeader)
            {
                TickerMetadata? tickerMetadata = null;
                if (!isInlineBars)
                {
                    try
                    {
                        tickerMetadata = await _gateway.GetStoredTickerMetadataAsync(symbol, cancellationToken).ConfigureAwait(false);
                    }
                    catch (DataUnavailableException)
                    {
                        // Header metadata is optional; omit ticker display names if stored metadata cannot be read.
                    }
                }

                string? indicatorSummary = drawnIndicatorSpecs.Count > 0
                    ? string.Join(", ", drawnIndicatorSpecs.Select(spec => spec.Id))
                    : null;
                headerMetadata = new AiChartHeaderMetadata(
                    Symbol: symbol,
                    ShortName: tickerMetadata?.ShortName,
                    LongName: tickerMetadata?.LongName,
                    Timeframe: timeFrame.ToString(),
                    IndicatorSummary: indicatorSummary,
                    Brand: HeaderBrand,
                    DataAsOf: dataAsOf);
            }

            cancellationToken.ThrowIfCancellationRequested();
            using ChartTypeSeries? typedSeries = await BuildTypedSeriesAsync().ConfigureAwait(false);
            var renderRequest = new AiChartImageRequest(
                drawnCandles,
                width,
                height,
                effectiveBackground,
                includeVolume,
                overlays,
                oscillators,
                markers,
                includeSavedDrawings ? savedDrawings.Select(d => d.Drawing).ToList() : null,
                PriceScaleType.Linear,
                headerMetadata,
                layoutOptions,
                typedSeries,
                HorizontalLines: horizontalLines)
            {
                VolumeLines = volumeLines.Count > 0 ? volumeLines : null,
            };

            async Task<ChartTypeSeries?> BuildTypedSeriesAsync()
            {
                try
                {
                    return await ChartImageToolSupport.BuildTypedSeriesAsync(ext, appearanceSnapshot, loaded, windowStart, drawn,
                        symbol, timeFrame, endDate, completeBarsOnly, _loader, _resourceBudget, cancellationToken).ConfigureAwait(false);
                }
                catch (AiChartRenderException ex) { throw ChartImageToolSupport.MapRenderException(ex); }
                catch (ArgumentException ex) when (ex is not ArgumentNullException) { throw ChartImageToolSupport.MapRenderArgumentException(ex); }
                catch (NotSupportedException ex) { throw ChartImageToolSupport.MapRenderArgumentException(ex); }
            }

            AiChartImageResult image;
            try
            {
                image = isUserSettings
                    ? AiChartImageRenderer.Render(renderRequest, userProfile!, cancellationToken)
                    : AiChartImageRenderer.Render(renderRequest, cancellationToken);
            }
            catch (AiChartRenderException ex)
            {
                throw ChartImageToolSupport.MapRenderException(ex);
            }
            catch (ArgumentException ex) when (ex is not ArgumentNullException)
            {
                throw ChartImageToolSupport.MapRenderArgumentException(ex);
            }
            catch (NotSupportedException ex)
            {
                throw ChartImageToolSupport.MapRenderArgumentException(ex);
            }

            if (isUserSettings)
            {
                ChartImageToolSupport.AddUniqueWarnings(warnings, appearanceSnapshot!.Warnings);
                ChartImageToolSupport.AddUniqueWarnings(warnings, image.Warnings);
            }
            else
            {
                ChartImageToolSupport.AddUniqueWarnings(warnings, image.Warnings);
            }

            if (includeSavedDrawings && savedDrawings.Count > 0)
            {
                int outside = image.Drawings!.Count(placement => !placement.IsVisible);
                if (outside > 0)
                {
                    notes.Add($"{outside.ToString(CultureInfo.InvariantCulture)} saved drawing(s) lie outside the visible part of the price panel and leave no pixels.");
                }
            }

            if (overlayVolumeMA && volumeLines.Count > 0)
            {
                AiChartPanelInfo? volumePanelInfo = null;
                for (int p = 0; p < image.Panels.Count; p++)
                {
                    if (image.Panels[p].Kind == AiChartPanelKind.Volume)
                    {
                        volumePanelInfo = image.Panels[p];
                        break;
                    }
                }

                if (volumePanelInfo is not null && AiChartVolumeLinePolicy.HasClippedVolumeLine(volumeLines, volumePanelInfo.ValueMax))
                {
                    AddOnce(notes, AiChartVolumeLinePolicy.ClippingNote);
                }
            }

            string? standaloneIndicatorId = ext.SeriesType == AiChartPrimarySeriesType.None && drawnIndicatorSpecs.Count == 1
                ? drawnIndicatorSpecs[0].Id
                : null;

            UserSettingsVerification? verification = null;
            if (isUserSettings)
            {
                ChartRenderPalette palette = userProfile!.Palette;
                string styleHash = ChartImageToolSupport.ComputeStyleHash(
                    appearanceSnapshot!,
                    palette,
                    effectiveIncludeHeader,
                    includeVolume,
                    includeHistogram,
                    includeSavedDrawings,
                    width,
                    height,
                    drawnCandles.Count,
                    drawnIndicatorSpecs,
                    image.Legend,
                    startDate,
                    endDate,
                    completeBarsOnly,
                    layoutOptions,
                    effectiveBackground,
                    standaloneIndicatorId,
                    lookbackBars: lookback,
                    defaultLookbackBars: _limits.MaxCandlesPerRequest,
                    effectiveBackgroundSpec: effectiveBackgroundSpec,
                    typedSeries: image.TypedSeries,
                    horizontalLinesKey: ChartStyleHashBuilder.FormatHorizontalLinesForHash(horizontalLines),
                    overlayVolumeMA: overlayVolumeMA);
                string resolvedFontFamily = string.IsNullOrWhiteSpace(_limits.ChartImageFontFamily)
                    ? DefaultResolvedFontFamily
                    : _limits.ChartImageFontFamily.Trim();
                int drawnObjectCount = includeSavedDrawings
                    ? (image.Drawings?.Count(placement => placement.IsVisible) ?? 0)
                    : 0;
                verification = new UserSettingsVerification(
                    palette,
                    styleHash,
                    resolvedFontFamily,
                    dataAsOf,
                    drawnIndicatorSpecs.Select(spec => spec.Id).ToList(),
                    drawnObjectCount);
            }

            string bgCondition = isUserSettings
                ? ChartRenderConditionsEvidence.FormatBackgroundToken(effectiveBackgroundSpec, userProfile!.Palette)
                : AiChartImageStyle.BackgroundHex(effectiveBackground);
            var renderConditions = new ChartRenderConditionsEvidence(
                Background: bgCondition,
                SeriesType: ext.SeriesType.ToString(),
                Preset: ext.Preset?.ToString(),
                Normalize: ext.Normalization.ToString(),
                ThemeMode: isUserSettings ? appearanceSnapshot!.EffectiveThemeMode.ToString() : "Fixed");

            var extras = new ImageExtras(
                includeHistogram,
                includeSavedDrawings,
                oscillators.Where(o => o.HistogramValues is not null).Select(o => o.Id).ToList(),
                overlays.Any(o => o.Cloud is not null),
                savedDrawings,
                overlays.Any(o => o.Shape == AiChartLineShape.Dots),
                includeSavedDrawings && endDate is not null ? savedSelection.AfterEndDate : null,
                includeBarCoordinates,
                verification,
                startDate,
                completeBarsOnly,
                effectiveBackground,
                effectiveBackgroundSpec,
                derivedFrom,
                renderConditions,
                IsInlineBars: isInlineBars);
            string json = ToolJson.Build(writer => WriteResult(writer, symbol, timeFrame, endDate, includeVolume, image, markerEcho, notes, warnings, extras));
            return new ToolImageResult(json, image.Png);
        }
        finally
        {
            userProfile?.Dispose();
        }
    }

    private (
        List<(JsonElement item, string)> BindItems,
        List<(string? ColorHex, IReadOnlyDictionary<string, string>? SeriesColors)> ColorOverrides,
        List<RequestedIndicator> Requests) BindIndicators(
        List<JsonElement> overlayItems,
        List<JsonElement> oscillatorItems,
        TimeFrame timeFrame,
        bool isComparison)
    {
        var bindItems = overlayItems.Select((item, i) => (item, $"{OverlaysArgument}[{i}]"))
            .Concat(oscillatorItems.Select((item, i) => (item, $"{OscillatorsArgument}[{i}]")))
            .ToList();
        var colorOverrides = new List<(string? ColorHex, IReadOnlyDictionary<string, string>? SeriesColors)>(bindItems.Count);
        for (int i = 0; i < bindItems.Count; i++)
        {
            _ = ChartImageToolSupport.ComparisonTarget(bindItems[i].item, "targetSymbol", bindItems[i].Item2 + ".targetSymbol", isComparison);
            colorOverrides.Add(ChartImageToolSupport.ReadIndicatorColorOverrides(bindItems[i].item, bindItems[i].Item2));
        }

        List<RequestedIndicator> requests = _binder.Bind(bindItems, timeFrame);
        _chain.Apply(requests);
        for (int i = 0; i < requests.Count; i++)
        {
            CheckDrawable(requests[i], requests, isOverlay: i < overlayItems.Count);
        }

        return (bindItems, colorOverrides, requests);
    }

    private static void AddOnce(List<string> notes, string note)
    {
        if (!notes.Contains(note))
        {
            notes.Add(note);
        }
    }

    private async Task<ImageSavedDrawingSelection> ReadSavedDrawingsAsync(
        string symbol,
        TimeFrame timeFrame,
        IReadOnlyList<DateTime> barTimes,
        int firstDrawnIndex,
        DateOnly? endDate,
        List<string> notes,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (_drawings is null)
        {
            notes.Add("Saved drawings are not available in this server, so none is drawn.");
            return ImageSavedDrawingSelection.Empty;
        }

        DrawingDocumentReadResult read;
        try
        {
            read = await _drawings.ReadAsync(symbol, timeFrame, cancellationToken).ConfigureAwait(false);
        }
        catch (DataUnavailableException)
        {
            throw new ToolException(ToolErrorCodes.DataUnavailable, "The drawing file is temporarily unreadable.", hint: "Retry in a moment, or omit includeSavedDrawings.");
        }

        return ImageSavedDrawings.Select(read, barTimes, firstDrawnIndex, _limits.MaxImageSavedDrawings, endDate, notes, warnings);
    }

    private sealed record UserSettingsVerification(
        ChartRenderPalette Palette,
        string StyleHash,
        string ResolvedFontFamily,
        string DataAsOf,
        IReadOnlyList<string> AppliedIndicators,
        int DrawnObjectCount);

    private sealed record ImageExtras(
        bool IncludeHistogram,
        bool IncludeSavedDrawings,
        IReadOnlyList<string> HistogramOscillatorIds,
        bool HasCloud,
        IReadOnlyList<ImageSavedDrawing> SavedDrawings,
        bool HasDots,
        int? SavedDrawingsAfterEndDate,
        bool IncludeBarCoordinates,
        UserSettingsVerification? UserSettings,
        DateOnly? StartDate,
        bool CompleteBarsOnly,
        AiChartBackground EffectiveBackground,
        ChartBackgroundSpec EffectiveBackgroundSpec,
        ChartDerivedFromEvidence? DerivedFrom,
        ChartRenderConditionsEvidence RenderConditions,
        IReadOnlyList<NormalizedComparisonSeries>? ComparisonSeries = null,
        bool IsInlineBars = false);

    private async Task<ToolImageResult> InvokeComparisonImageAsync(
        IReadOnlyList<ChartImageToolSupport.ComparisonSeriesRawItem> comparisonRaw,
        string? savedTarget,
        string primarySymbol,
        TimeFrame timeFrame,
        DateOnly? startDate,
        DateOnly? endDate,
        bool completeBarsOnly,
        int? requestedBarCount,
        int lookback,
        int effectiveMaxBars,
        int width,
        int height,
        bool isCompact,
        bool includeVolume,
        bool includeHistogram,
        bool includeBarCoordinates,
        bool effectiveIncludeHeader,
        bool allowUnregistered,
        ParsedChartExtensionOptions ext,
        ChartAppearanceSnapshot appearanceSnapshot,
        ChartRenderProfile userProfile,
        AiChartBackground effectiveBackground,
        ChartBackgroundSpec effectiveBackgroundSpec,
        IReadOnlyList<(JsonElement Item, string Path)> bindItems,
        IReadOnlyList<(string? ColorHex, IReadOnlyDictionary<string, string>? SeriesColors)> colorOverrides,
        int overlayCount,
        int oscillatorCount,
        IReadOnlyList<RequestedIndicator> requests,
        IReadOnlyList<JsonElement> markerItems,
        List<string> notes,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        bool isSettingsMissing = appearanceSnapshot.Warnings.Contains(FileReadOnlyChartAppearanceSource.WarningChartSettingsMissing);
        IReadOnlyList<ChartImageToolSupport.ComparisonSeriesResolvedItem> resolvedItems = await ChartImageToolSupport.ResolveComparisonSeriesAsync(
            comparisonRaw,
            _symbols,
            allowUnregistered,
            appearanceSnapshot.ChartSettings,
            isSettingsMissing,
            cancellationToken).ConfigureAwait(false);

        if (!string.Equals(resolvedItems[0].CanonicalSymbol, primarySymbol, StringComparison.Ordinal))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{ChartImageToolSupport.ComparisonSeriesArgument}[0].symbol' ({resolvedItems[0].CanonicalSymbol}) must match '{SymbolArgument}' ({primarySymbol}).",
                $"{ChartImageToolSupport.ComparisonSeriesArgument}[0].symbol");
        }

        ChartNormalizationMode effectiveNorm = ChartImageToolSupport.ResolveComparisonNormalization(ext);
        ParsedChartExtensionOptions effectiveExt = ext with { Normalization = effectiveNorm };
        AiChartLayoutOptions? comparisonLayout = ChartImageToolSupport.BuildLayoutOptions(
            effectiveExt,
            isUserSettings: true,
            isCompact,
            appearanceSnapshot,
            _limits,
            requestedBarCount,
            effectiveIncludeHeader);

        using ResourceBudgetCoordinator? fallbackBudget = _resourceBudget is null ? new ResourceBudgetCoordinator() : null;
        IResourceBudgetCoordinator budget = _resourceBudget ?? fallbackBudget!;

        ChartImageToolSupport.PreparedComparisonBundle bundle;
        try
        {
            bundle = await ChartImageToolSupport.PrepareComparisonBundleAsync(
                resolvedItems,
                timeFrame,
                startDate,
                endDate,
                requestedBarCount,
                lookback,
                effectiveMaxBars,
                completeBarsOnly,
                effectiveNorm,
                _gateway,
                _loader,
                budget,
                cancellationToken).ConfigureAwait(false);
        }
        catch (AiChartRenderException ex)
        {
            throw ChartImageToolSupport.MapRenderException(ex);
        }

        using (bundle)
        {
            if (bundle.Comparison.ErrorCode is { } errCode)
            {
                throw ChartImageToolSupport.MapRenderException(
                    new AiChartRenderException(errCode, "Comparison preparation did not produce drawable observations."));
            }

            ImageSavedDrawingSelection selectedDrawings = ImageSavedDrawingSelection.Empty;
            ComparisonDrawingAxis? drawingAxis = null;
            if (savedTarget is not null)
            {
                int index;
                try { index = ComparisonMemberProjection.MemberIndex(bundle.Comparison, savedTarget); }
                catch (ArgumentException e) { throw new ToolException(ToolErrorCodes.InvalidArgument, e.Message, "savedDrawingsTargetSymbol"); }
                drawingAxis = new ComparisonDrawingAxis(bundle.Comparison, index);
            }
            ChartImageToolSupport.AddUniqueWarnings(warnings, bundle.Warnings);
            CheckSize(width, height, bundle.Comparison.Dates.Count, includeVolume, oscillatorCount, userProfile.HeaderHeightPx, comparisonLayout);

            (List<AiChartOverlay> overlays, List<AiChartOscillator> oscillators, List<(string Id, string Type, string Panel, JsonElement Item, IReadOnlyList<string> SeriesNames)> drawnIndicatorSpecs) =
                await ChartImageToolSupport.CalculateComparisonIndicatorsAsync(
                    bundle.Comparison,
                    requests,
                    bindItems,
                    colorOverrides,
                    overlayCount,
                    isUserSettings: true,
                    includeHistogram,
                    timeFrame,
                    endDate,
                    _gateway,
                    notes,
                    cancellationToken).ConfigureAwait(false);

            var markers = new List<AiChartMarker>(markerItems.Count);
            var markerEcho = new List<(string Date, string Side, int Index)>(markerItems.Count);
            for (int i = 0; i < markerItems.Count; i++)
            {
                string text = markerItems[i].GetProperty("date").GetString()!;
                string side = markerItems[i].GetProperty("side").GetString()!;
                string path = $"{MarkersArgument}[{i}].date";
                if (!DateOnly.TryParseExact(text, ToolJson.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly markerDate))
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{path}' must be a date in the form {ToolJson.DateFormat}.", path);
                }

                int index = -1;
                for (int d = 0; d < bundle.Comparison.Dates.Count; d++)
                {
                    if (bundle.Comparison.Dates[d] == markerDate)
                    {
                        index = d;
                        break;
                    }
                }

                if (index < 0)
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"No drawn comparison bar is dated {text}.",
                        path);
                }

                markers.Add(new AiChartMarker(index, side == SideBuy));
                markerEcho.Add((text, side, index));
            }

            CandleData[]? unionVolumeBars = null;
            if (includeVolume)
            {
                NormalizedComparisonSeries primarySeries = bundle.Comparison.Series[0];
                unionVolumeBars = new CandleData[bundle.Comparison.Dates.Count];
                for (int d = 0; d < bundle.Comparison.Dates.Count; d++)
                {
                    DateOnly dt = bundle.Comparison.Dates[d];
                    unionVolumeBars[d] = primarySeries.At(dt) ?? new CandleData(dt.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), 0m, 0m, 0m, 0m, 0L);
                }
            }

            string dataAsOf = ToolJson.FormatDate(bundle.Comparison.Dates[^1]);
            AiChartHeaderMetadata? headerMetadata = null;
            if (effectiveIncludeHeader)
            {
                TickerMetadata? tickerMetadata = null;
                try
                {
                    tickerMetadata = await _gateway.GetStoredTickerMetadataAsync(primarySymbol, cancellationToken).ConfigureAwait(false);
                }
                catch (DataUnavailableException)
                {
                    // Optional header metadata; omit when unreadable.
                }

                string? indicatorSummary = drawnIndicatorSpecs.Count > 0
                    ? string.Join(", ", drawnIndicatorSpecs.Select(spec => spec.Id))
                    : null;
                headerMetadata = new AiChartHeaderMetadata(
                    Symbol: string.Join(" vs ", resolvedItems.Select(item => item.CanonicalSymbol)),
                    ShortName: tickerMetadata?.ShortName,
                    LongName: tickerMetadata?.LongName,
                    Timeframe: timeFrame.ToString(),
                    IndicatorSummary: indicatorSummary,
                    Brand: HeaderBrand,
                    DataAsOf: dataAsOf);
            }

            if (drawingAxis is not null)
                selectedDrawings = await ReadSavedDrawingsAsync(drawingAxis.Symbol, timeFrame, drawingAxis, 0, endDate, notes, warnings, cancellationToken).ConfigureAwait(false);
            AiChartImageResult image;
            try
            {
                image = AiChartImageRenderer.RenderComparison(
                    bundle.Comparison,
                    userProfile,
                    width,
                    height,
                    budget,
                    effectiveBackground,
                    includeVolume,
                    overlays,
                    oscillators,
                    markers,
                    drawings: drawingAxis is null ? null : selectedDrawings.Drawings.Select(d => d.Drawing).ToList(),
                    headerMetadata,
                    comparisonLayout,
                    unionVolumeBars,
                    cancellationToken);
            }
            catch (AiChartRenderException ex)
            {
                throw ChartImageToolSupport.MapRenderException(ex);
            }
            catch (ArgumentException ex) when (ex is not ArgumentNullException)
            {
                throw ChartImageToolSupport.MapRenderArgumentException(ex);
            }
            catch (NotSupportedException ex)
            {
                throw ChartImageToolSupport.MapRenderArgumentException(ex);
            }

            ChartImageToolSupport.AddUniqueWarnings(warnings, appearanceSnapshot.Warnings);
            ChartImageToolSupport.AddUniqueWarnings(warnings, image.Warnings);

            ChartRenderPalette palette = userProfile.Palette;
            string styleHash = ChartImageToolSupport.ComputeStyleHash(
                appearanceSnapshot,
                palette,
                effectiveIncludeHeader,
                includeVolume,
                includeHistogram,
                includeSavedDrawings: drawingAxis is not null,
                width,
                height,
                bundle.Comparison.Dates.Count,
                drawnIndicatorSpecs,
                image.Legend,
                startDate,
                endDate,
                completeBarsOnly,
                comparisonLayout,
                effectiveBackground,
                standaloneIndicatorId: null,
                lookbackBars: lookback,
                defaultLookbackBars: _limits.MaxCandlesPerRequest,
                effectiveBackgroundSpec: effectiveBackgroundSpec,
                typedSeries: null,
                comparisonSeriesKey: ComparisonMemberProjection.WithDrawingTarget(bundle.StyleKey, savedTarget));

            string resolvedFontFamily = string.IsNullOrWhiteSpace(_limits.ChartImageFontFamily)
                ? DefaultResolvedFontFamily
                : _limits.ChartImageFontFamily.Trim();
            var verification = new UserSettingsVerification(
                palette,
                styleHash,
                resolvedFontFamily,
                dataAsOf,
                drawnIndicatorSpecs.Select(spec => spec.Id).ToList(),
                DrawnObjectCount: image.Drawings?.Count(x => x.IsVisible) ?? 0);

            string bgCondition = ChartRenderConditionsEvidence.FormatBackgroundToken(effectiveBackgroundSpec, palette);
            var renderConditions = new ChartRenderConditionsEvidence(
                Background: bgCondition,
                SeriesType: resolvedItems[0].ChartType.ToString(),
                Preset: effectiveExt.Preset?.ToString(),
                Normalize: effectiveNorm.ToString(),
                ThemeMode: appearanceSnapshot.EffectiveThemeMode.ToString());

            var extras = new ImageExtras(
                includeHistogram,
                IncludeSavedDrawings: drawingAxis is not null,
                oscillators.Where(o => o.HistogramValues is not null).Select(o => o.Id).ToList(),
                overlays.Any(o => o.Cloud is not null),
                selectedDrawings.Drawings,
                overlays.Any(o => o.Shape == AiChartLineShape.Dots),
                SavedDrawingsAfterEndDate: drawingAxis is not null && endDate.HasValue ? selectedDrawings.AfterEndDate : null,
                includeBarCoordinates,
                verification,
                startDate,
                completeBarsOnly,
                effectiveBackground,
                effectiveBackgroundSpec,
                DerivedFrom: null,
                renderConditions,
                bundle.Comparison.Series);
            string json = ToolJson.Build(writer => WriteResult(writer, primarySymbol, timeFrame, endDate, includeVolume, image, markerEcho, notes, warnings, extras));
            return new ToolImageResult(json, image.Png);
        }
    }

    private void CheckSize(
        int width,
        int height,
        int barCount,
        bool includeVolume,
        int oscillatorCount,
        int headerHeightPx = 0,
        AiChartLayoutOptions? layoutOptions = null)
        => ChartImageToolSupport.ValidateLayoutSize(width, height, barCount, includeVolume, oscillatorCount, headerHeightPx, _limits, includeDetailedHints: true, layoutOptions);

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
                $"{request.Entry.Type} is drawn in a special way by the chart (dots, a cloud, bars or a profile) and cannot be drawn as a line in an image.",
                typePath,
                $"{CalculatorHint} Volume has its own panel: set {IncludeVolumeArgument}.");
        }

        if (_chain.NonCausalCauseOf(request, requests) is { } cause && !IsOmittedIchimokuChikou(type, request, cause))
        {
            throw NonCausalRefusal(request, cause);
        }

        if (isOverlay && !request.Settings.IsOverlay)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"{request.Entry.Type} is not on the price scale; drawn on the price panel it would flatten the candles.",
                typePath,
                $"Put it in {OscillatorsArgument}.");
        }

        if (!isOverlay && request.Settings.IsOverlay)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"{request.Entry.Type} is on the price scale and belongs on the price panel.",
                typePath,
                $"Put it in {OverlaysArgument}.");
        }
    }

    private static bool IsOmittedIchimokuChikou(IndicatorType type, RequestedIndicator request, IndicatorChainPlan.NonCausalCause cause)
        => type == IndicatorType.Ichimoku
           && ReferenceEquals(cause.Origin, request)
           && cause.Argument == RequestedIndicator.TypeKey
           && request.SourceId is null
           && request.DynamicId is null;

    private static ToolException NonCausalRefusal(RequestedIndicator request, IndicatorChainPlan.NonCausalCause cause)
    {
        string origin = $"'{cause.Origin.Id}' ({cause.Origin.Entry.Type})";
        string message = ReferenceEquals(cause.Origin, request)
            ? $"Indicator {origin} looks ahead (its value at a bar depends on later bars), so it cannot be drawn in an image."
            : $"Indicator '{request.Id}' ({request.Entry.Type}) takes the indicator {origin} as input, and that indicator looks ahead (its value at a bar depends on later bars), so it cannot be drawn in an image.";
        return new ToolException(
            ToolErrorCodes.InvalidArgument,
            message,
            $"{request.Path}.{cause.Argument}",
            $"{CalculatorHint} It returns the values and lists the series that look ahead in nonCausalSeries. For swing pivots with the date each was confirmed use sa_analyze_market_structure.");
    }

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

    private static void WriteSavedDrawings(Utf8JsonWriter writer, AiChartImageResult image, IReadOnlyList<ImageSavedDrawing> drawings)
    {
        writer.WriteStartArray("drawingsDrawn");
        IReadOnlyList<AiChartDrawingPlacement> placements = image.Drawings ?? Array.Empty<AiChartDrawingPlacement>();
        foreach (AiChartDrawingPlacement placement in placements.Where(p => p.IsVisible))
        {
            ImageSavedDrawing drawing = drawings[placement.Index];
            writer.WriteStartObject();
            writer.WriteString("objectId", drawing.ObjectId);
            writer.WriteString("tool", drawing.Tool);
            writer.WriteStartArray("points");
            for (int i = 0; i < drawing.Anchors.Count; i++)
            {
                writer.WriteStartObject();
                writer.WriteString("date", ToolJson.FormatDate(drawing.Anchors[i].Time));
                writer.WriteNumber("price", drawing.Anchors[i].Price);
                writer.WriteNumber("xPx", placement.Points[i].XPx);
                writer.WriteNumber("yPx", placement.Points[i].YPx);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private void WriteResult(
        Utf8JsonWriter writer,
        string symbol,
        TimeFrame timeFrame,
        DateOnly? endDate,
        bool includeVolume,
        AiChartImageResult image,
        IReadOnlyList<(string Date, string Side, int Index)> markers,
        IReadOnlyList<string> notes,
        IReadOnlyList<string> warnings,
        ImageExtras extras)
    {
        UserSettingsVerification? userSettings = extras.UserSettings;
        writer.WriteStartObject();
        writer.WriteString("style", userSettings is not null ? ChartRenderProfile.UserSettingsStyleName : AiChartImageStyle.Name);
        writer.WriteString("symbol", symbol);
        writer.WriteString("timeFrame", timeFrame.ToString());
        if (extras.IsInlineBars)
        {
            writer.WriteString("dataSource", "inline");
        }
        if (extras.StartDate is { } start)
        {
            writer.WriteString("startDate", start.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture));
        }

        if (endDate is { } end)
        {
            writer.WriteString("endDate", end.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture));
        }

        if (extras.CompleteBarsOnly)
        {
            writer.WriteBoolean("completeBarsOnly", true);
        }

        writer.WriteString("mimeType", IMcpImageTool.PngMimeType);
        writer.WriteNumber("widthPx", image.WidthPx);
        writer.WriteNumber("heightPx", image.HeightPx);
        writer.WriteString(
            "background",
            extras.EffectiveBackgroundSpec.IsCustomOpaqueHex
                ? extras.EffectiveBackgroundSpec.UppercaseHex!
                : extras.EffectiveBackground == AiChartBackground.Transparent
                    ? BackgroundTransparent
                    : userSettings is not null
                        ? (userSettings.Palette.IsDark ? "dark" : "light")
                        : (extras.EffectiveBackground == AiChartBackground.LightGray ? BackgroundLightGray : BackgroundWhite));
        writer.WriteBoolean("includeVolume", includeVolume);
        if (extras.IncludeHistogram)
        {
            writer.WriteBoolean("includeHistogram", true);
        }

        if (extras.IncludeSavedDrawings)
        {
            writer.WriteBoolean("includeSavedDrawings", true);
        }

        if (extras.ComparisonSeries is { } comparisonEntries)
        {
            writer.WriteStartArray("comparisonSeries");
            for (int c = 0; c < comparisonEntries.Count; c++)
            {
                NormalizedComparisonSeries entry = comparisonEntries[c];
                writer.WriteStartObject();
                writer.WriteString("symbol", entry.CanonicalSymbol);
                writer.WriteString("chartType", entry.Chart.ChartType.ToString());
                if (!string.IsNullOrEmpty(entry.NativeCurrency))
                {
                    writer.WriteString("currency", entry.NativeCurrency);
                }

                if (entry.Basis is { } basis)
                {
                    writer.WriteString("basisDate", ToolJson.FormatDate(basis.SessionDate));
                    writer.WriteNumber("basisClose", basis.Close);
                }

                if (entry.Omission is { } omission)
                {
                    writer.WriteString("omission", omission.ToString());
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        if (image.TypedSeries is { } typed)
            ChartImageToolSupport.WriteTypedSeries(writer, typed, extras.IncludeBarCoordinates);
        writer.WriteNumber("barCountDrawn", image.TypedSeries?.SourceWindowCount ?? image.Bars.Count);
        writer.WriteString("firstBarDate", ToolJson.FormatDate(image.Bars[0].Date));
        writer.WriteString("lastBarDate", ToolJson.FormatDate(image.Bars[^1].Date));
        if (image.NormalizationBaseClose is { } baseClose)
        {
            writer.WriteNumber("normalizationBaseClose", baseClose);
        }

        if (image.ResolvedBaseline is { } resolvedBaseline)
        {
            writer.WriteNumber("resolvedBaseline", resolvedBaseline);
        }

        writer.WriteStartObject("colors");
        if (userSettings is not null)
        {
            ChartRenderPalette palette = userSettings.Palette;
            KagiPrimaryAppearance? kagi = image.TypedSeries?.EffectiveParameters.KagiAppearance;
            writer.WriteString("upHex", ChartImageToolSupport.ToRgbHex(kagi?.BullishColor ?? palette.Up));
            writer.WriteString("downHex", ChartImageToolSupport.ToRgbHex(kagi?.BearishColor ?? palette.Down));
            writer.WriteString("dojiHex", ChartImageToolSupport.ToRgbHex(palette.Doji));
            if (extras.HistogramOscillatorIds.Count > 0)
            {
                writer.WriteString("histogramNonNegativeHex", ChartImageToolSupport.ToRgbHex(palette.HistogramNonNegative));
                writer.WriteString("histogramNegativeHex", ChartImageToolSupport.ToRgbHex(palette.HistogramNegative));
                writer.WriteNumber("histogramAlpha", palette.HistogramNonNegative.A);
            }

            if (extras.HasCloud)
            {
                writer.WriteString("cloudBullishHex", ChartImageToolSupport.ToRgbHex(palette.CloudBullish));
                writer.WriteString("cloudBearishHex", ChartImageToolSupport.ToRgbHex(palette.CloudBearish));
                writer.WriteNumber("cloudAlpha", palette.CloudBullish.A);
            }

            if (extras.IncludeSavedDrawings)
            {
                writer.WriteString("savedDrawingHex", ChartImageToolSupport.ToRgbHex(palette.SavedDrawing));
                writer.WriteNumber("savedDrawingWidthPx", AiChartImageStyle.SavedDrawingWidthPx);
            }
        }
        else
        {
            writer.WriteString("upHex", AiChartImageStyle.UpHex);
            writer.WriteString("downHex", AiChartImageStyle.DownHex);
            writer.WriteString("dojiHex", AiChartImageStyle.DojiHex);
            if (extras.HistogramOscillatorIds.Count > 0)
            {
                writer.WriteString("histogramNonNegativeHex", AiChartImageStyle.HistogramNonNegativeHex);
                writer.WriteString("histogramNegativeHex", AiChartImageStyle.HistogramNegativeHex);
                writer.WriteNumber("histogramAlpha", AiChartImageStyle.HistogramAlpha);
            }

            if (extras.HasCloud)
            {
                writer.WriteString("cloudBullishHex", AiChartImageStyle.CloudBullishHex);
                writer.WriteString("cloudBearishHex", AiChartImageStyle.CloudBearishHex);
                writer.WriteNumber("cloudAlpha", AiChartImageStyle.CloudAlpha);
            }

            if (extras.IncludeSavedDrawings)
            {
                writer.WriteString("savedDrawingHex", AiChartImageStyle.SavedDrawingHex);
                writer.WriteNumber("savedDrawingWidthPx", AiChartImageStyle.SavedDrawingWidthPx);
            }
        }

        writer.WriteEndObject();

        writer.WriteStartObject("axes");
        writer.WriteNumber("priceMin", image.Axes.PriceMin);
        writer.WriteNumber("priceMax", image.Axes.PriceMax);
        writer.WriteNumber("pricePlotLeftPx", image.Axes.PricePlotLeftPx);
        writer.WriteNumber("pricePlotRightPx", image.Axes.PricePlotRightPx);
        writer.WriteNumber("pricePlotTopPx", image.Axes.PricePlotTopPx);
        writer.WriteNumber("pricePlotBottomPx", image.Axes.PricePlotBottomPx);
        if (image.TypedSeries?.HasUniformX != false)
        {
            writer.WriteNumber("barSpacingPx", image.Axes.BarSpacingPx);
            writer.WriteNumber("firstBarCenterXPx", image.Axes.FirstBarCenterXPx);
        }
        if (image.TypedSeries is { XMin: { } xMin, XMax: { } xMax })
        {
            writer.WriteNumber("xMin", xMin);
            writer.WriteNumber("xMax", xMax);
        }
        writer.WriteEndObject();

        writer.WriteStartArray("panels");
        foreach (AiChartPanelInfo panel in image.Panels)
        {
            writer.WriteStartObject();
            writer.WriteString("id", panel.Id);
            writer.WriteString("kind", panel.Kind.ToString());
            writer.WriteNumber("topPx", panel.TopPx);
            writer.WriteNumber("bottomPx", panel.BottomPx);
            writer.WriteNumber("valueMin", panel.ValueMin);
            writer.WriteNumber("valueMax", panel.ValueMax);
            writer.WriteString("unit", panel.Kind switch
            {
                AiChartPanelKind.Price => "price (the unit of the stored prices)",
                AiChartPanelKind.Volume => "volume (the unit of the stored volume)",
                _ => "the indicator's own unit (the application stores no output unit per indicator)",
            });
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("legend");
        foreach (AiChartLegendEntry entry in image.Legend)
        {
            writer.WriteStartObject();
            writer.WriteString("id", entry.Label);
            writer.WriteString("colorHex", entry.ColorHex);
            writer.WriteString("lineStyle", entry.LineStyle.ToString());
            writer.WriteNumber("lineWidthPx", entry.LineWidthPx);
            if (entry.Shape != AiChartLineShape.Line)
            {
                writer.WriteString("shape", entry.Shape.ToString());
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteNumber("legendEntriesInImage", image.LegendEntriesDrawn);

        writer.WriteStartArray("markers");
        foreach ((string date, string side, int index) in markers)
        {
            writer.WriteStartObject();
            writer.WriteString("date", date);
            writer.WriteString("side", side);
            writer.WriteNumber("barIndex", index);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        if (extras.HistogramOscillatorIds.Count > 0)
        {
            writer.WriteStartArray("histograms");
            foreach (string id in extras.HistogramOscillatorIds)
            {
                writer.WriteStartObject();
                writer.WriteString("id", id);
                writer.WriteString("panelId", id);
                writer.WriteNumber("baselineValue", 0);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        if (extras.IncludeSavedDrawings)
        {
            WriteSavedDrawings(writer, image, extras.SavedDrawings);

            if (extras.SavedDrawingsAfterEndDate is { } afterEndDate)
            {
                writer.WriteNumber("savedDrawingsAfterEndDate", afterEndDate);
            }
        }

        if (image.HorizontalLines is { Count: > 0 } hLines)
        {
            writer.WriteStartArray("horizontalLines");
            for (int i = 0; i < hLines.Count; i++)
            {
                AiChartHorizontalLinePlacement h = hLines[i];
                writer.WriteStartObject();
                writer.WriteNumber("index", h.Index);
                writer.WriteNumber("price", h.Price);
                writer.WriteNumber("yPx", h.YPx);
                writer.WriteBoolean("visible", h.IsVisible);
                if (h.ClipReason is not null)
                {
                    writer.WriteString("clipReason", h.ClipReason);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        int listed = Math.Min(image.Bars.Count, _limits.MaxImageBarsListed);
        int first = image.Bars.Count - listed;
        if (extras.IncludeBarCoordinates)
        {
            writer.WriteStartArray("bars");
            for (int i = first; i < image.Bars.Count; i++)
            {
                AiChartBarPosition bar = image.Bars[i];
                writer.WriteStartObject();
                writer.WriteNumber("index", bar.Index);
                writer.WriteString("date", ToolJson.FormatDate(bar.Date));
                writer.WriteNumber("xPx", bar.XPx);
                writer.WriteNumber("openYPx", bar.OpenYPx);
                writer.WriteNumber("highYPx", bar.HighYPx);
                writer.WriteNumber("lowYPx", bar.LowYPx);
                writer.WriteNumber("closeYPx", bar.CloseYPx);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteNumber("barsOmittedCount", first);

        if (userSettings is not null)
        {
            writer.WriteString("styleHash", userSettings.StyleHash);
            writer.WriteString("resolvedFontFamily", userSettings.ResolvedFontFamily);
            writer.WriteString("dataAsOf", userSettings.DataAsOf);
            writer.WriteStartArray("appliedIndicators");
            foreach (string indicatorId in userSettings.AppliedIndicators)
            {
                writer.WriteStringValue(indicatorId);
            }

            writer.WriteEndArray();
            writer.WriteNumber("drawnObjectCount", userSettings.DrawnObjectCount);
        }

        writer.WriteStartObject("priceAdjustment");
        writer.WriteString("split", ChartPriceAdjustmentEvidence.Unknown.Split);
        writer.WriteString("dividend", ChartPriceAdjustmentEvidence.Unknown.Dividend);
        writer.WriteEndObject();

        if (extras.DerivedFrom is { } derivedFrom)
        {
            writer.WriteStartObject("derivedFrom");
            writer.WriteString("expression", derivedFrom.Expression);
            writer.WriteString("operator", derivedFrom.Operator);
            writer.WriteString("leftSymbol", derivedFrom.LeftSymbol);
            writer.WriteString("rightSymbol", derivedFrom.RightSymbol);
            writer.WriteString("alignmentMode", derivedFrom.AlignmentMode);
            if (!string.IsNullOrEmpty(derivedFrom.AdoptedTimelineSymbol))
            {
                writer.WriteString("adoptedTimelineSymbol", derivedFrom.AdoptedTimelineSymbol);
            }

            if (!string.IsNullOrEmpty(derivedFrom.LeftLatestDate))
            {
                writer.WriteString("leftLatestDate", derivedFrom.LeftLatestDate);
            }

            if (!string.IsNullOrEmpty(derivedFrom.RightLatestDate))
            {
                writer.WriteString("rightLatestDate", derivedFrom.RightLatestDate);
            }

            writer.WriteEndObject();
        }

        writer.WriteStartObject("renderConditions");
        writer.WriteString("background", extras.RenderConditions.Background);
        writer.WriteString("seriesType", extras.RenderConditions.SeriesType);
        if (!string.IsNullOrEmpty(extras.RenderConditions.Preset))
        {
            writer.WriteString("preset", extras.RenderConditions.Preset);
        }

        writer.WriteString("normalize", extras.RenderConditions.Normalize);
        writer.WriteString("themeMode", extras.RenderConditions.ThemeMode);
        writer.WriteEndObject();

        writer.WriteStartObject("units");
        writer.WriteString("pixels", "Image pixels; origin at the top left; pixel-edge coordinates, so the pixel that holds (x, y) is (floor x, floor y); rounded to 2 decimals (names ending in Px).");
        writer.WriteString("prices", "The unit of the stored prices (priceMin, priceMax and the price panel values).");
        writer.WriteString("bars", image.TypedSeries is null
            ? extras.IncludeBarCoordinates ? BarsListUnit + CountsUnit : CountsUnit
            : "barCountDrawn counts source bars; elementCount and visibleCount count chart elements. sourceMap is in visible element order.");
        writer.WriteString("dates", $"Calendar dates ({ToolJson.DateFormat}); a weekly or monthly bar is dated by its first day.");
        writer.WriteEndObject();

        writer.WriteStartArray("notes");
        foreach (string note in notes)
        {
            writer.WriteStringValue(note);
        }

        writer.WriteEndArray();
        if (warnings.Count > 0)
        {
            writer.WriteStartArray("warnings");
            foreach (string warning in warnings)
            {
                writer.WriteStringValue(warning);
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }
}
