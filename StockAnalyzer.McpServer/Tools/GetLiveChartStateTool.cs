using System.Text.Json;
using StockAnalyzer.Core.LiveChartIpc;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_get_live_chart_state: read-only inspection of live chart state and hosted chart targets
/// in a running StockAnalyzer.Avalonia GUI via the current-user Named Pipe IPC Bridge.
/// Offered only with <c>--enable-live-chart-control</c>.
/// </summary>
internal sealed class GetLiveChartStateTool : ILiveChartControlTool
{
    public const string ToolName = "sa_get_live_chart_state";

    private const string OperationArgument = "operation";
    private const string TargetInstanceIdArgument = "targetInstanceId";
    private static readonly string[] AllowedOperations = { "getLiveState", "listChartTargets" };

    private readonly string _pipeName;

    public GetLiveChartStateTool(string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
    }

    public string Name => ToolName;

    public string Description =>
        "Inspect live chart state or list open chart targets in StockAnalyzer.Avalonia. " +
        "targetInstanceId is session-volatile; re-query listChartTargets after restart or tab recreation. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => true;

    public string? ExampleArgumentsJson => "{\"operation\":\"getLiveState\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(
            OperationArgument,
            "Read operation: getLiveState (default) or listChartTargets.",
            allowedValues: AllowedOperations)
        .String(
            TargetInstanceIdArgument,
            "Session-volatile chart instance GUID. Omit for Main Chart. Re-query listChartTargets after app restart or tab recreation.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string rawOp = ToolArgs.String(arguments, OperationArgument) ?? "getLiveState";
        LiveChartOperation operation = rawOp switch
        {
            "getLiveState" => LiveChartOperation.GetLiveState,
            "listChartTargets" => LiveChartOperation.ListChartTargets,
            _ => throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"{OperationArgument} must be one of: getLiveState, listChartTargets.",
                OperationArgument),
        };

        Guid? targetInstanceId = ParseOptionalTargetInstanceId(arguments, TargetInstanceIdArgument);
        string requestId = $"mcp-{Guid.NewGuid():N}";
        var request = new LiveChartCommandRequest(
            LiveChartIpcLimits.WireVersion,
            requestId,
            "StockAnalyzer.McpServer",
            operation,
            targetInstanceId);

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

    internal static Guid? ParseOptionalTargetInstanceId(JsonElement arguments, string argumentName)
    {
        string? raw = ToolArgs.String(arguments, argumentName);
        if (raw is null)
        {
            return null;
        }

        if (!Guid.TryParse(raw, out Guid parsed) || parsed == Guid.Empty)
        {
            throw new ToolException(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"{argumentName} must be a valid non-empty GUID. Omit to target the Main Chart. Re-query listChartTargets after restart or tab recreation.",
                argumentName);
        }

        return parsed;
    }
}
