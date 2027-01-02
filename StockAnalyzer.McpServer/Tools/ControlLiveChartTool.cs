using System.Text.Json;
using StockAnalyzer.Core.LiveChartIpc;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.Core.Services.ChartSpec;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_control_live_chart: mutates live chart context, indicators, ChartSpecV1, or AI overlay sync
/// on a running StockAnalyzer.Avalonia GUI via the current-user Named Pipe IPC Bridge.
/// Offered only with <c>--enable-live-chart-control</c>.
/// </summary>
internal sealed class ControlLiveChartTool : ILiveChartControlTool
{
    public const string ToolName = "sa_control_live_chart";

    private const string OperationArgument = "operation";
    private const string TargetInstanceIdArgument = "targetInstanceId";
    private const string SymbolArgument = "symbol";
    private const string TimeFrameArgument = "timeFrame";
    private const string ChartTypeArgument = "chartType";
    private const string PriceScaleArgument = "priceScale";
    private const string ModeArgument = "mode";
    private const string IndicatorsArgument = "indicators";
    private const string SpecArgument = "spec";
    private const string AllTabsArgument = "allTabs";

    private static readonly string[] AllowedOperations =
    {
        "setChartContext",
        "applyIndicators",
        "applyChartSpec",
        "syncAiDrawingsOverlay",
    };

    private static readonly string[] AllowedModes = { "replace", "upsert", "remove", "toggle" };
    private static readonly string[] AllowedTimeFrames = { "D1", "W1", "MN1" };

    private readonly string _pipeName;

    public ControlLiveChartTool(string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
    }

    public string Name => ToolName;

    public string Description =>
        "Mutate an open StockAnalyzer.Avalonia chart (context, indicators, ChartSpecV1, or AI overlay sync). " +
        "targetInstanceId is session-volatile; re-query listChartTargets after restart. " +
        "Indicator IDs are re-issued on apply; read updated IDs from snapshot.spec.indicators. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public string? ExampleArgumentsJson => "{\"operation\":\"setChartContext\",\"symbol\":\"MSFT\",\"timeFrame\":\"D1\"}";

    public string InputSchemaJson
    {
        get
        {
            ToolSchema indicatorSchema = ToolSchema.Object()
                .String("id", "Indicator entry ID.")
                .String("type", "IndicatorType enum name.", required: true)
                .String("timeframe", "IndicatorTimeframe enum name.")
                .String("priceSource", "PriceType enum name.")
                .Boolean("isEnabled", "Whether the indicator is enabled.")
                .String("sourceIndicatorId", "Upstream indicator ID.")
                .String("sourceOutputSeriesName", "Upstream series name.")
                .String("dynamicPeriodIndicatorId", "Driver indicator ID.")
                .String("dynamicPeriodOutputSeriesName", "Driver series name.")
                .String("outputSeriesName", "Primary output series name.")
                .FreeObject("parameters", "Indicator parameter key-value strings.")
                .IntegerArray("colorsArgb", "ARGB color values.")
                .Boolean("isOverlay", "Render on main price panel.")
                .Number("minValue", "Optional fixed lower bound.")
                .Number("maxValue", "Optional fixed upper bound.")
                .String("overlayPanelId", "Optional overlay panel ID.")
                .Boolean("includeZeroBaseline", "Include zero baseline.");

            return ToolSchema.Object()
                .String(OperationArgument, "Mutation operation.", required: true, allowedValues: AllowedOperations)
                .String(TargetInstanceIdArgument, "Session-volatile chart instance GUID. Omit for Main Chart. Re-query listChartTargets after restart or tab recreation.")
                .String(SymbolArgument, "Ticker symbol for setChartContext.")
                .String(TimeFrameArgument, "TimeFrame (D1, W1, MN1) for setChartContext.", allowedValues: AllowedTimeFrames)
                .String(ChartTypeArgument, "ChartType enum name for setChartContext.")
                .String(PriceScaleArgument, "PriceScaleType enum name for setChartContext.")
                .String(ModeArgument, "Update mode for applyIndicators.", allowedValues: AllowedModes)
                .ObjectArray(IndicatorsArgument, "Indicator entries for applyIndicators.", indicatorSchema)
                .FreeObject(SpecArgument, "Declarative ChartSpecV1 object for applyChartSpec.")
                .Boolean(AllTabsArgument, "Refresh all open tabs for syncAiDrawingsOverlay. Default false.")
                .Build();
        }
    }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string rawOp = ToolArgs.String(arguments, OperationArgument)
            ?? throw new ToolException(LiveChartIpcErrorCodes.InvalidArgument, $"{OperationArgument} is required.", OperationArgument);

        Guid? targetInstanceId = GetLiveChartStateTool.ParseOptionalTargetInstanceId(arguments, TargetInstanceIdArgument);
        (LiveChartOperation operation, string payloadJson) = BuildValidatedPayload(rawOp, arguments);

        string requestId = $"mcp-{Guid.NewGuid():N}";
        var request = new LiveChartCommandRequest(
            LiveChartIpcLimits.WireVersion,
            requestId,
            "StockAnalyzer.McpServer",
            operation,
            targetInstanceId,
            payloadJson);

        LiveChartCommandResponse response = await LiveChartIpcPipeClient.SendAsync(_pipeName, request, cancellationToken)
            .ConfigureAwait(false);

        if (!response.Ok)
        {
            LiveChartError error = response.Error
                ?? new LiveChartError(LiveChartIpcErrorCodes.InternalError, "Live chart host returned a failure without error details.");
            throw new ToolException(error.Code, error.Message, error.Parameter, error.Hint);
        }

        return JsonSerializer.Serialize(response, LiveChartIpcWire.SerializerOptions);
    }

    private static (LiveChartOperation Operation, string PayloadJson) BuildValidatedPayload(string rawOp, JsonElement arguments)
    {
        return rawOp switch
        {
            "setChartContext" => (LiveChartOperation.SetChartContext, BuildSetChartContextPayload(arguments)),
            "applyIndicators" => (LiveChartOperation.ApplyIndicators, BuildApplyIndicatorsPayload(arguments)),
            "applyChartSpec" => (LiveChartOperation.ApplyChartSpec, BuildApplyChartSpecPayload(arguments)),
            "syncAiDrawingsOverlay" => (
                LiveChartOperation.SyncAiDrawingsOverlay,
                LiveChartIpcWire.SerializePayload(new SyncAiDrawingsOverlayPayload(
                    ToolArgs.Boolean(arguments, AllTabsArgument) ?? false))),
            _ => throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"{OperationArgument} must be one of: setChartContext, applyIndicators, applyChartSpec, syncAiDrawingsOverlay.",
                OperationArgument),
        };
    }

    private static string BuildSetChartContextPayload(JsonElement arguments)
    {
        string? symbol = ToolArgs.String(arguments, SymbolArgument);
        string? rawTimeFrame = ToolArgs.String(arguments, TimeFrameArgument);
        string? rawChartType = ToolArgs.String(arguments, ChartTypeArgument);
        string? rawPriceScale = ToolArgs.String(arguments, PriceScaleArgument);

        if (symbol is null && rawTimeFrame is null && rawChartType is null && rawPriceScale is null)
        {
            throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                "setChartContext requires at least one of: symbol, timeFrame, chartType, priceScale.");
        }

        if (symbol is not null)
        {
            var probe = new ChartSpecV1(
                ChartSpecLimits.CurrentSchemaVersion,
                symbol.Trim(),
                TimeFrame.D1,
                ChartType.Candlestick,
                PriceScaleType.Linear,
                ChartRangeSpec.Causal(ChartSpecLimits.DefaultBarCount),
                new ChartAppearanceSpec(),
                Array.Empty<ChartSpecIndicatorEntry>(),
                Array.Empty<ChartSpecDrawingRef>());

            var symbolCheck = ChartSpecValidator.Validate(probe);
            if (!symbolCheck.IsSuccess)
            {
                throw new ToolException(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    symbolCheck.OmittedItems[0].Message,
                    SymbolArgument);
            }
        }

        TimeFrame? timeFrame = null;
        if (rawTimeFrame is not null)
        {
            if (!Enum.TryParse(rawTimeFrame, ignoreCase: true, out TimeFrame parsedTf) || !DataServiceTimeFrames.Supported.Contains(parsedTf))
            {
                throw new ToolException(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"{TimeFrameArgument} must be one of: D1, W1, MN1.",
                    TimeFrameArgument);
            }

            timeFrame = parsedTf;
        }

        ChartType? chartType = null;
        if (rawChartType is not null)
        {
            if (!Enum.TryParse(rawChartType, ignoreCase: true, out ChartType parsedCt) || !Enum.IsDefined(parsedCt))
            {
                throw new ToolException(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"Unknown chartType '{rawChartType}'.",
                    ChartTypeArgument);
            }

            chartType = parsedCt;
        }

        PriceScaleType? priceScale = null;
        if (rawPriceScale is not null)
        {
            if (!Enum.TryParse(rawPriceScale, ignoreCase: true, out PriceScaleType parsedPs) || !Enum.IsDefined(parsedPs))
            {
                throw new ToolException(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"Unknown priceScale '{rawPriceScale}'.",
                    PriceScaleArgument);
            }

            priceScale = parsedPs;
        }

        return LiveChartIpcWire.SerializePayload(new SetChartContextPayload(
            symbol?.Trim(),
            timeFrame,
            chartType,
            priceScale));
    }

    private static string BuildApplyIndicatorsPayload(JsonElement arguments)
    {
        string? rawMode = ToolArgs.String(arguments, ModeArgument);
        if (rawMode is null || !Enum.TryParse(rawMode, ignoreCase: true, out LiveChartApplyIndicatorsMode mode) || !Enum.IsDefined(mode))
        {
            throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"{ModeArgument} must be one of: replace, upsert, remove, toggle.",
                ModeArgument);
        }

        if (!arguments.TryGetProperty(IndicatorsArgument, out JsonElement indicatorsElem)
            || indicatorsElem.ValueKind != JsonValueKind.Array)
        {
            throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"{IndicatorsArgument} must be a JSON array.",
                IndicatorsArgument);
        }

        List<ChartSpecIndicatorEntry> entries;
        try
        {
            entries = JsonSerializer.Deserialize<List<ChartSpecIndicatorEntry>>(
                indicatorsElem.GetRawText(),
                LiveChartIpcWire.SerializerOptions) ?? new List<ChartSpecIndicatorEntry>();
        }
        catch (JsonException ex)
        {
            throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"Invalid indicators array: {ex.Message}",
                IndicatorsArgument);
        }

        if (mode != LiveChartApplyIndicatorsMode.Replace && entries.Count == 0)
        {
            throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"{IndicatorsArgument} must not be empty when mode is '{rawMode}'.",
                IndicatorsArgument);
        }

        if (entries.Count > ChartSpecLimits.MaxIndicators)
        {
            throw new ToolException(
                LiveChartIpcErrorCodes.LimitExceeded,
                $"Indicator count {entries.Count} exceeds limit {ChartSpecLimits.MaxIndicators}.",
                IndicatorsArgument);
        }

        return LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(mode, entries));
    }

    private static string BuildApplyChartSpecPayload(JsonElement arguments)
    {
        if (!arguments.TryGetProperty(SpecArgument, out JsonElement specElem)
            || specElem.ValueKind != JsonValueKind.Object)
        {
            throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"{SpecArgument} must be a JSON object.",
                SpecArgument);
        }

        ChartSpecV1? spec;
        try
        {
            spec = LiveChartIpcWire.DeserializePayload<ChartSpecV1>(specElem.GetRawText());
        }
        catch (LiveChartWireException ex)
        {
            throw new ToolException(LiveChartIpcErrorCodes.InvalidArgument, ex.Message, SpecArgument);
        }

        ChartSpecProjectionResult<ChartSpecV1> validation = ChartSpecValidator.Validate(spec);
        if (!validation.IsSuccess)
        {
            throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                validation.OmittedItems[0].Message,
                SpecArgument);
        }

        return LiveChartIpcWire.SerializePayload(new ApplyChartSpecPayload(spec));
    }
}
