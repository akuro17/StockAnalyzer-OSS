using System.Text.Json;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// A tool handler. It receives the raw arguments (already checked against <see cref="InputSchemaJson"/>) and returns the
/// structured result as one JSON text; it depends on no protocol type. Failures are <see cref="ToolException"/>s.
/// </summary>
internal interface IMcpTool
{
    string Name { get; }

    /// <summary>English text for the AI client.</summary>
    string Description { get; }

    /// <summary>JSON Schema of the arguments: an object with <c>properties</c>, optional <c>required</c> and <c>additionalProperties: false</c>.</summary>
    string InputSchemaJson { get; }

    /// <summary>
    /// Optional JSON Schema of the structured output this tool returns on success.
    /// Default is null (tool does not declare an output schema).
    /// </summary>
    string? OutputSchemaJson => null;

    /// <summary>True for tools that use the longer time limit.</summary>
    bool IsHeavy { get; }

    /// <summary>True for a tool that starts work or writes (offered only with <c>--enable-execution</c>); the read-only tools keep the default.</summary>
    bool IsExecution => false;

    /// <summary>
    /// True (the default) when a call takes the single tool turn, so it runs alone. A tool that returns False runs beside other calls and is bounded only by its time
    /// limit; that is for a tool that mostly waits for other participants and must not stop every other tool (the discussion board's bounded read).
    /// </summary>
    bool UsesExecutionTurn => true;

    /// <summary>
    /// Read-only classification for proxy routing and the <c>readOnlyHint</c> and <c>idempotentHint</c> annotations.
    /// Documented process-local result-handle publication, expiration and recency changes are permitted for read-only research tools.
    /// Execution, user-data writes and substantive discussion actions are non-read-only (SA_AI_INTEGRATION.md, sa_ai_integration_0006).
    /// </summary>
    bool IsReadOnly => !IsExecution;

    /// <summary>True for a tool that can replace or remove something that was there; written to the <c>destructiveHint</c> annotation. Default false.</summary>
    bool IsDestructive => false;

    /// <summary>
    /// An optional compact JSON object string illustrating valid, copy-pasteable arguments for this tool. Default is null.
    /// When non-null, must be a single-line minified JSON object containing all required properties and valid ranges.
    /// </summary>
    string? ExampleArgumentsJson => null;

    /// <summary>
    /// Top-level argument names that a sibling tool accepts for the same idea but this tool does not (for example the as-of date is <c>endDate</c> in one tool and
    /// <c>asOfDate</c> in another), each with the sentence that names the right argument. An unknown argument found here is rejected with that sentence as its hint.
    /// Not part of the input schema, and no alias is accepted. Default is none.
    /// </summary>
    IReadOnlyDictionary<string, string>? MisnamedArgumentHints => null;

    /// <summary>
    /// Optional tool-specific guidance included in <c>LIMIT_EXCEEDED</c> hints when <c>MaxResponseTokens</c> is exceeded.
    /// Target arguments must exist in <see cref="InputSchemaJson"/>. Watchlist hints may also name explicitly qualified outer proxy options. Default is null (falls back to a generic hint).
    /// </summary>
    string? CompactUsageHint => null;

    /// <summary>
    /// The hint of this tool's <c>EXECUTION_TIMEOUT</c> error. A tool that writes says here how to learn whether the write happened.
    /// Default is null (the hint for a read: ask for less data).
    /// </summary>
    string? TimeoutHint => null;

    Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken);
}

/// <summary>
/// A tool whose return value may include volatile state that can only be published after its call wins.
/// Preparing must not publish; completion is synchronous, and a refused envelope must not commit.
/// </summary>
internal interface IMcpStagedResultTool : IMcpTool
{
    Task<StagedToolResult> PrepareResultAsync(JsonElement arguments, CancellationToken cancellationToken);
}

internal delegate string CompleteStagedToolResult(
    Func<string, (string Response, bool Accepted)> formatResponse, CancellationToken cancellationToken);

internal sealed record StagedToolResult(string StructuredJson, CompleteStagedToolResult? Complete = null);

/// <summary>
/// User-data write tools enabled by dedicated write flags (<c>--enable-notes-write</c>, <c>--enable-portfolio-write</c>, <c>--enable-chart-export</c>).
/// They are governed by their opt-in flag alone: <c>--toolset</c> keeps them and an analysis cannot attach them to a discussion.
/// </summary>
internal interface IUserDataWriteTool : IMcpTool
{
}

internal interface IWatchlistWriteTool : IUserDataWriteTool
{
}

/// <summary>
/// The note tools offered only with <c>--enable-notes-write</c>.
/// </summary>
internal interface INotesWriteTool : IUserDataWriteTool
{
}

/// <summary>
/// The portfolio transaction tools offered only with <c>--enable-portfolio-write</c>.
/// </summary>
internal interface IPortfolioWriteTool : IUserDataWriteTool
{
}

/// <summary>
/// The chart export tool offered only with <c>--enable-chart-export</c>.
/// </summary>
internal interface IChartExportWriteTool : IUserDataWriteTool
{
}

/// <summary>
/// The AI-owned drawing tools offered only with <c>--enable-drawings-write</c>.
/// </summary>
internal interface IDrawingsWriteTool : IUserDataWriteTool
{
}

/// <summary>
/// The live chart IPC control tools offered only with <c>--enable-live-chart-control</c>.
/// </summary>
internal interface ILiveChartControlTool : IUserDataWriteTool
{
}

/// <summary>
/// Implemented by proxy/composite tools whose heavy vs. light concurrency profile depends on call arguments (for example,
/// the delegated tool name in <c>sa_discussion_attach_analysis</c>).
/// </summary>
internal interface IDynamicExecutionProfileTool
{
    bool ResolveEffectiveIsHeavy(JsonElement arguments);
}
