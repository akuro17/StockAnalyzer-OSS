using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly.SharedData;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// Shared argument validation, canonical symbol checks, and Core-to-MCP error mapping for SharedData tools.
/// </summary>
internal static class SharedDataMcpMapper
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string? ParseOptionalSymbol(JsonElement arguments, string argName)
    {
        string? raw = ToolArgs.String(arguments, argName);
        if (raw is null)
        {
            return null;
        }

        if (!SharedDataSymbolNormalizer.TryNormalizeToCanonical(raw, out _))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"The symbol '{raw}' is not well formed.",
                argName,
                $"Use at most {TickerSymbol.MaxLength} characters without path separators, ':' or control characters.");
        }

        return raw;
    }

    public static string ParseRequiredWellFormedToken(JsonElement arguments, string argName)
    {
        string? raw = ToolArgs.String(arguments, argName);
        if (string.IsNullOrWhiteSpace(raw) || !TickerSymbol.IsWellFormed(raw))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be a well-formed non-empty identifier.",
                argName,
                $"Use at most {TickerSymbol.MaxLength} characters without path separators, ':' or control characters.");
        }

        return raw.Trim();
    }

    public static void ValidateSymbolArray(IReadOnlyList<string>? rawSymbols, string argName, int maxSymbols)
    {
        if (rawSymbols is null || rawSymbols.Count == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must name at least one symbol.",
                argName);
        }

        if (rawSymbols.Count > maxSymbols)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"At most {maxSymbols} symbols per call.",
                argName,
                $"Send {maxSymbols} or fewer symbols.");
        }

        for (int i = 0; i < rawSymbols.Count; i++)
        {
            if (!SharedDataSymbolNormalizer.TryNormalizeToCanonical(rawSymbols[i], out _))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"The symbol '{rawSymbols[i]}' is not well formed.",
                    $"{argName}[{i}]",
                    $"Use at most {TickerSymbol.MaxLength} characters without path separators, ':' or control characters.");
            }
        }
    }

    public static Exception CreateMappedException(string? errorCode, string? errorMessage, string? paramName = null)
    {
        return errorCode switch
        {
            SharedDataErrorCodes.InvalidArgument => new ToolException(
                ToolErrorCodes.InvalidArgument,
                errorMessage ?? "Invalid argument.",
                paramName),
            SharedDataErrorCodes.SharedDataRootUnset => new ToolException(
                ToolErrorCodes.DataUnavailable,
                $"[{SharedDataErrorCodes.SharedDataRootUnset}] {errorMessage ?? "SharedDataRoot is not configured."}",
                hint: $"Configure {SharedDataOptions.ConfigSectionKey} or {SharedDataOptions.EnvironmentVariableName}."),
            SharedDataErrorCodes.SharedDataFileNotFound => new ToolException(
                ToolErrorCodes.DataUnavailable,
                $"[{SharedDataErrorCodes.SharedDataFileNotFound}] {errorMessage ?? "Required shared data file was not found."}",
                hint: "Verify that the shared data directory contains the required exported manifest or CSV file."),
            SharedDataErrorCodes.InvalidPathOutOfRoot => new ToolException(
                ToolErrorCodes.DataUnavailable,
                $"[{SharedDataErrorCodes.InvalidPathOutOfRoot}] {errorMessage ?? "Resolved path escapes SharedDataRoot."}"),
            _ => new ToolException(
                ToolErrorCodes.DataUnavailable,
                errorMessage ?? "Shared data is unavailable.")
        };
    }
}
