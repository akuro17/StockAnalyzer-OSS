using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Resources;

internal static class LocalizedDslCatalogResource
{
    internal const string Prefix = McpResourceRegistry.UriScheme + "catalog/functions/";
    internal const string TooLarge = "Resource exceeds response byte limit.";
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    internal static McpResourceTemplate Template(int maxResponseBytes) => new(
        Prefix + "{locale}", "Localized DSL function catalog", "Localized display summaries and examples for registered calculator functions.",
        McpResourceRegistry.JsonMimeType, uri =>
        {
            if (!uri.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            var locale = uri[Prefix.Length..];
            if (!LocalizedDslFunctionCatalog.IsValidLocale(locale))
                throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, "Invalid DSL catalog locale.");
            return new McpResource(uri, "Localized DSL function catalog", "Read-only function catalog.", McpResourceRegistry.JsonMimeType, ct => Task.Run(() =>
            {
                // Keep the stdio reader available for cancellation while loading and serializing this catalog.
                try
                {
                    var data = LocalizedDslFunctionCatalog.Load(locale, ct);
                    var body = JsonSerializer.Serialize(new { data.Locale, data.Functions, data.MissingKeys }, Options);
                    int bytes = Encoding.UTF8.GetByteCount(body);
                    ct.ThrowIfCancellationRequested();
                    if (bytes > maxResponseBytes) throw new JsonRpcException(JsonRpcErrorCodes.InternalError, TooLarge);
                    return body;
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    ct.ThrowIfCancellationRequested();
                    throw new JsonRpcException(JsonRpcErrorCodes.InternalError, "Invalid or inaccessible DSL catalog.");
                }
            }, ct));
        });
}
