using System.Text.Json;
using StockAnalyzer.Core.Execution;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_cancel_training: asks a running training job to stop (offered only with --enable-execution).</summary>
internal sealed class CancelTrainingTool : IMcpTool
{
    private readonly ISandboxedExecutionGateway _gateway;

    public CancelTrainingTool(ISandboxedExecutionGateway gateway)
    {
        _gateway = gateway;
    }

    public string Name => "sa_cancel_training";

    public string Description =>
        "Asks a supervised or reinforcement learning training job to stop and returns Cancelling until stopped, then Cancelled. Already ended jobs keep final state. Cancellation leaves no model. " + ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsExecution => true;

    public string? ExampleArgumentsJson => "{\"jobId\":\"20260101-120000000-abcdef12\"}";

    public string InputSchemaJson => ExecutionToolSupport.BuildJobIdOnlySchema("JobId from sa_start_training.");

    public Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string jobId = ExecutionToolSupport.JobId(arguments);
        TrainingJobState state = ExecutionToolSupport.Guard(() => _gateway.Cancel(jobId));
        return Task.FromResult(ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString(ExecutionToolSupport.JobIdArgument, jobId);
            writer.WriteString("state", state.ToString());
            writer.WriteEndObject();
        }));
    }
}
