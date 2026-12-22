using System.Text.Json;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.ReinforcementLearning;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_start_rl_training: starts one reinforcement-learning smoke run in the temporary sandbox and returns at once (offered only with --enable-execution).</summary>
internal sealed class StartRlTrainingTool : IMcpTool
{
    public const string SymbolArgument = "symbol";
    public const string StartDateArgument = "startDate";
    public const string EndDateExclusiveArgument = "endDateExclusive";

    private readonly ISandboxedExecutionGateway _gateway;
    private readonly SymbolResolver _symbols;

    public StartRlTrainingTool(ISandboxedExecutionGateway gateway, SymbolResolver symbols)
    {
        _gateway = gateway;
        _symbols = symbols;
    }

    public string Name => "sa_start_rl_training";

    public string Description =>
        $"Starts RL smoke training ({RlContract.SmokeTrainingTransitions} transitions) on daily bars in a temporary folder; poll sa_get_training_status. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsExecution => true;

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForStartAndEndDateExclusive;

    public string? ExampleArgumentsJson => "{\"symbol\":\"7203-T\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(SymbolArgument, "Symbol to train on.", required: true)
        .String(StartDateArgument, $"Start date ({ToolJson.DateFormat}). Default: earliest valid start.")
        .String(EndDateExclusiveArgument, $"Exclusive end date ({ToolJson.DateFormat}). Default: day after latest bar.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string symbol = await _symbols.ResolveAsync(ToolArgs.String(arguments, SymbolArgument)!, SymbolArgument, cancellationToken, allowSynthetic: false).ConfigureAwait(false);
        DateOnly? start = ToolArgs.Date(arguments, StartDateArgument);
        DateOnly? end = ToolArgs.Date(arguments, EndDateExclusiveArgument);
        if (start >= end)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{StartDateArgument}' is not before '{EndDateExclusiveArgument}'.", StartDateArgument);
        }

        TrainingJobTicket ticket;
        try
        {
            ticket = await _gateway.StartRlTrainingAsync(new EphemeralRlRequest { Symbol = symbol, StartDate = start, EndDateExclusive = end }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (ExecutionToolSupport.TryMap(error, out ToolException mapped))
        {
            throw mapped;
        }

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString(ExecutionToolSupport.JobIdArgument, ticket.JobId);
            writer.WriteString("state", ticket.State.ToString());
            writer.WriteString("artifactsLocation", StartTrainingTool.ArtifactsLocation);
            writer.WriteEndObject();
        });
    }
}
