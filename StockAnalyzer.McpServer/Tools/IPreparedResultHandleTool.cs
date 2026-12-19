using System.Text.Json;
using StockAnalyzer.McpServer.Catalog;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>Builds tool JSON without publishing a saved result. The caller that owns the final response accepts publication.</summary>
internal interface IPreparedResultHandleTool : IMcpStagedResultTool
{
    new Task<PreparedResultHandleOutput> PrepareResultAsync(JsonElement arguments, CancellationToken cancellationToken);

    async Task<StagedToolResult> IMcpStagedResultTool.PrepareResultAsync(JsonElement arguments, CancellationToken cancellationToken)
        => (await PrepareResultAsync(arguments, cancellationToken).ConfigureAwait(false)).ForResponseOwner();
}

internal readonly record struct PreparedResultHandleOutput(string StructuredJson, McpResultHandleStore.PreparedPublication? Publication = null)
{
    internal StagedToolResult ForResponseOwner()
    {
        if (Publication is not { } publication)
        {
            return new(StructuredJson);
        }

        string structuredJson = StructuredJson;
        return new(structuredJson, (format, cancellationToken) =>
        {
            string response = structuredJson;
            ResultHandlePublication outcome = publication.TryPublish(cancellationToken, acceptResponse: () =>
            {
                (response, bool accepted) = format(structuredJson);
                return accepted;
            });
            if (outcome == ResultHandlePublication.Cancelled)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            return response;
        });
    }

    public string CompleteDirectCall(CancellationToken cancellationToken)
    {
        if (Publication?.TryPublish(cancellationToken) == ResultHandlePublication.Cancelled)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        return StructuredJson;
    }
}
