using System.Text.Json;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.Execution;

/// <summary>
/// Selects whether MCP <c>tools/call</c> results emit both <c>content[0].text</c> and <c>structuredContent</c> (<see cref="Dual"/>, default)
/// or omit <c>structuredContent</c> to reduce response token usage (<see cref="TextOnly"/>).
/// </summary>
public enum McpResponseFormat
{
    Dual = 0,
    TextOnly = 1,
}

/// <summary>
/// Shared parser and schema builder for per-call envelope suppression options (<c>responseFormat</c>, <c>maxResponseTokens</c>)
/// on progressive-discovery meta-tools (<see cref="InvokeToolProxyTool"/> and <see cref="SearchToolsTool"/>).
/// </summary>
internal static class McpEnvelopeOptions
{
    public const string ResponseFormatArgument = "responseFormat";
    public const string MaxResponseTokensArgument = "maxResponseTokens";

    public static IReadOnlyList<string> AllowedResponseFormats { get; } = new[]
    {
        McpToolsetProfiles.DualResponseFormat,
        McpToolsetProfiles.TextOnlyResponseFormat,
    };

    /// <summary>Appends optional <c>responseFormat</c> and <c>maxResponseTokens</c> properties to a meta-tool schema.</summary>
    public static ToolSchema AddToSchema(ToolSchema schema)
        => schema
            .String(
                ResponseFormatArgument,
                $"{McpToolsetProfiles.DualResponseFormat} or {McpToolsetProfiles.TextOnlyResponseFormat} (omits structuredContent).",
                allowedValues: AllowedResponseFormats)
            .Integer(
                MaxResponseTokensArgument,
                "Token cap (<= server limit).",
                minimum: McpResponseTokenLimits.Minimum,
                maximum: McpResponseTokenLimits.Maximum);

    /// <summary>Resolves <c>responseFormat</c> from <paramref name="arguments"/>; omitted or null returns <paramref name="defaultFormat"/>.</summary>
    public static McpResponseFormat ResolveResponseFormat(JsonElement arguments, McpResponseFormat defaultFormat)
    {
        string? raw = ToolArgs.String(arguments, ResponseFormatArgument);
        if (raw is null)
        {
            return defaultFormat;
        }

        if (string.Equals(raw, McpToolsetProfiles.DualResponseFormat, StringComparison.Ordinal))
        {
            return McpResponseFormat.Dual;
        }

        if (string.Equals(raw, McpToolsetProfiles.TextOnlyResponseFormat, StringComparison.Ordinal))
        {
            return McpResponseFormat.TextOnly;
        }

        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Argument '{ResponseFormatArgument}' has an unsupported value.",
            ResponseFormatArgument,
            $"Allowed values: {McpToolsetProfiles.DualResponseFormat}, {McpToolsetProfiles.TextOnlyResponseFormat}.");
    }

    /// <summary>
    /// Resolves <c>maxResponseTokens</c> from <paramref name="arguments"/>; omitted or null returns <paramref name="serverMaxTokens"/>.
    /// Values below <see cref="McpResponseTokenLimits.Minimum"/> fail with <c>INVALID_ARGUMENT</c>; values above <paramref name="serverMaxTokens"/> fail with <c>LIMIT_EXCEEDED</c>.
    /// </summary>
    public static int ResolveMaxResponseTokens(JsonElement arguments, int serverMaxTokens)
    {
        long? requested = ToolArgs.Integer(arguments, MaxResponseTokensArgument);
        if (requested is null)
        {
            return serverMaxTokens;
        }

        if (requested.Value < McpResponseTokenLimits.Minimum)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{MaxResponseTokensArgument}' must be at least {McpResponseTokenLimits.Minimum}.",
                MaxResponseTokensArgument,
                $"Use {McpResponseTokenLimits.Minimum} to {serverMaxTokens}.");
        }

        if (requested.Value > serverMaxTokens)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"Argument '{MaxResponseTokensArgument}' ({requested.Value}) exceeds the server limit {serverMaxTokens}.",
                MaxResponseTokensArgument,
                $"Use {serverMaxTokens} or less.");
        }

        return (int)requested.Value;
    }
}
