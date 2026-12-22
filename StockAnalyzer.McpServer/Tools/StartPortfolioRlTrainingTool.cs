using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.ReinforcementLearning;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_start_portfolio_rl_training: starts one reinforcement-learning portfolio smoke run in the temporary sandbox and returns at once (offered only with --enable-execution).</summary>
internal sealed class StartPortfolioRlTrainingTool : IMcpTool
{
    public const string SymbolsArgument = "symbols";
    public const string StartDateArgument = "startDate";
    public const string EndDateExclusiveArgument = "endDateExclusive";
    public const string SymbolHoldoutArgument = "symbolHoldout";
    public const string MaxAssetWeightPercentArgument = "maxAssetWeightPercent";
    public const string ModeArgument = "mode";

    private readonly ISandboxedExecutionGateway _gateway;
    private readonly SymbolResolver _symbols;

    public StartPortfolioRlTrainingTool(ISandboxedExecutionGateway gateway, SymbolResolver symbols)
    {
        _gateway = gateway;
        _symbols = symbols;
    }

    public string Name => "sa_start_portfolio_rl_training";

    public string Description =>
        "Starts temporary sandboxed reinforcement-learning portfolio training across 2..100 tickers; returns jobId immediately. Poll sa_get_training_status; stop with sa_cancel_training. Discrete allocation smoke: 1 seed, 1024 transitions, factory costs. No Data writes; ephemeral artifacts cleared on completion. Success: Cash/Equal-Weight Buy & Hold/Daily Rebalanced baseline returns. " + ToolJson.DocLink(Name);

    public bool IsHeavy => true;

    public bool IsExecution => true;

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForStartAndEndDateExclusive;

    public string? ExampleArgumentsJson => "{\"symbols\":[\"7203-T\",\"6758-T\"]}";

    public string InputSchemaJson => ToolSchema.Object()
        .StringArray(SymbolsArgument, "Portfolio tickers (2..100).", required: true, minItems: 2)
        .String(StartDateArgument, $"Start date ({ToolJson.DateFormat}). Default: proposed from data.")
        .String(EndDateExclusiveArgument, $"Exclusive end date ({ToolJson.DateFormat}). Default: proposed from data.")
        .Boolean(SymbolHoldoutArgument, "Request symbol holdout. Default true.")
        .Integer(MaxAssetWeightPercentArgument, "Max asset weight percent.", defaultValue: 100, minimum: 1, maximum: 100)
        .String(ModeArgument, "Evaluation mode. Default Standard.", allowedValues: ["Standard", "ShortHistory"])
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? rawSymbols = ToolArgs.StringArray(arguments, SymbolsArgument);
        if (rawSymbols is null || rawSymbols.Count < RlPortfolioContract.MinimumSymbols)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"At least {RlPortfolioContract.MinimumSymbols} symbols are required.", SymbolsArgument);
        }

        if (rawSymbols.Count > ExecutionLimits.MaxPortfolioSymbols)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"At most {ExecutionLimits.MaxPortfolioSymbols} symbols are supported.", SymbolsArgument);
        }

        var resolvedSymbols = new List<string>(rawSymbols.Count);
        foreach (string raw in rawSymbols)
        {
            string resolved = await _symbols.ResolveAsync(raw, SymbolsArgument, cancellationToken, allowSynthetic: false).ConfigureAwait(false);
            resolvedSymbols.Add(resolved);
        }

        if (resolvedSymbols.Distinct(StringComparer.OrdinalIgnoreCase).Count() != resolvedSymbols.Count)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "A symbol is listed twice.", SymbolsArgument);
        }

        DateOnly? start = ToolArgs.Date(arguments, StartDateArgument);
        DateOnly? end = ToolArgs.Date(arguments, EndDateExclusiveArgument);
        if (start is not null && end is not null && start >= end)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{StartDateArgument}' must be before '{EndDateExclusiveArgument}'.", StartDateArgument);
        }

        bool holdout = ToolArgs.Boolean(arguments, SymbolHoldoutArgument) ?? true;
        int minRequiredSymbols = holdout ? RlPortfolioContract.MinimumSymbolsWithHoldout : RlPortfolioContract.MinimumSymbols;
        if (resolvedSymbols.Count < minRequiredSymbols)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Parameter '{SymbolsArgument}' must contain at least {minRequiredSymbols} distinct symbols when {SymbolHoldoutArgument} is {holdout.ToString().ToLowerInvariant()}.",
                SymbolsArgument);
        }

        int maxWeightPercent = ToolArgs.PositiveWithin(arguments, MaxAssetWeightPercentArgument, 100, 100);

        string? modeText = ToolArgs.String(arguments, ModeArgument);
        RlPanelEvaluationMode mode = RlPanelEvaluationMode.Standard;
        if (modeText is not null && !Enum.TryParse(modeText, ignoreCase: true, out mode))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Unknown mode '{modeText}'.", ModeArgument);
        }

        var request = new EphemeralPortfolioRlRequest
        {
            Symbols = resolvedSymbols,
            StartDate = start,
            EndDateExclusive = end,
            SymbolHoldout = holdout,
            MaxAssetWeightPercent = maxWeightPercent,
            Mode = mode,
        };

        TrainingJobTicket ticket;
        try
        {
            ticket = await _gateway.StartPortfolioRlTrainingAsync(request, cancellationToken).ConfigureAwait(false);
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
