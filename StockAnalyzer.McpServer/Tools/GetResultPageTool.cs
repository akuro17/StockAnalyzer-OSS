using System.Text.Json;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>Replay a saved result page without re-evaluating the screener, estimating data, or touching handle recency.</summary>
internal sealed class GetResultPageTool(McpResultHandleStore handles, McpLimits limits) : IMcpTool
{
    public const string ToolName = "sa_get_result_page";
    internal const int MaxPageSize = 1_000;
    internal const string RowsAvailableKey = "rowsAvailable";
    private const string OffsetArgument = "offset";
    private const string LimitArgument = "limit";

    public string Name => ToolName;
    public bool IsHeavy => false;
    public string Description => "Page saved screener/filter symbols and retained rank detail without rerunning or refreshing the handle. " + ToolJson.DocLink(Name);
    public string? CompactUsageHint => "Request a smaller limit, then use nextOffset.";
    public string? ExampleArgumentsJson => "{\"resultId\":\"res_0001\",\"offset\":0,\"limit\":50}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(McpResultHandleStore.ResultIdKey, "An active resultId from this server.", required: true)
        .Integer(OffsetArgument, "Zero-based saved row offset. At or beyond totalCount, return no rows.", defaultValue: 0, minimum: 0)
        .Integer(LimitArgument, "Requested page size. Omit for effective MaxReturnedMatches.", defaultValue: limits.MaxReturnedMatches, minimum: 1, maximum: MaxPageSize)
        .Build();

    public Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        long offset = ToolArgs.NonNegativeLong(arguments, OffsetArgument);
        int limit = ToolArgs.PositiveWithin(arguments, LimitArgument, limits.MaxReturnedMatches, MaxPageSize);
        string id = ToolArgs.String(arguments, McpResultHandleStore.ResultIdKey)?.Trim() ?? string.Empty;
        if (id.Length == 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "An active resultId is required.", McpResultHandleStore.ResultIdKey);
        }

        ResultHandlePageSnapshot page = handles.ReadPageSnapshot(id)
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument,
                "The result handle was not found or is no longer active.", McpResultHandleStore.ResultIdKey,
                "Use sa_list_result_handles, or run a save producer with storeResult: true.");

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<string> symbols = page.Entry.Symbols;
        int total = symbols.Count;
        int start = offset < total ? (int)offset : total;
        int end = start + Math.Min(limit, total - start);
        bool hasMore = end < total;
        bool hasSortValues = page.Rows?.HasSortValues == true;

        string json = ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString(McpResultHandleStore.ResultIdKey, page.Entry.ResultId);
            writer.WriteString("sourceTool", page.Entry.SourceTool);
            writer.WriteNumber("totalCount", total);
            writer.WriteNumber(OffsetArgument, offset);
            writer.WriteNumber(LimitArgument, limit);
            writer.WriteBoolean(RowsAvailableKey, page.Rows is not null);
            if (page.Rows is not null)
            {
                writer.WriteBoolean("hasSortValues", hasSortValues);
            }

            writer.WriteStartArray("rows");
            for (int i = start; i < end; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.WriteStartObject();
                writer.WriteNumber("rank", i + 1);
                writer.WriteString("symbol", symbols[i]);
                if (hasSortValues)
                {
                    if (page.Rows!.GetSortValue(i) is { } score)
                    {
                        writer.WriteNumber("sortValue", score);
                    }
                    else
                    {
                        writer.WriteNull("sortValue");
                    }
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("hasMore", hasMore);
            if (hasMore)
            {
                writer.WriteNumber("nextOffset", end);
            }
            else
            {
                writer.WriteNull("nextOffset");
            }

            writer.WriteEndObject();
        });

        return Task.FromResult(json);
    }
}
