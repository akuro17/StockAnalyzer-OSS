using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>Replays only the retained ranked candidate rows of an earlier pair screen in this registry.</summary>
internal sealed class GetPairScreeningResultsTool : IMcpTool
{
    public const string ToolName = "sa_get_pair_screening_results";
    private const string HandleArgument = "handleId";
    private const string OffsetArgument = "offset";
    private const string LimitArgument = "limit";

    private readonly PairScreeningResultStore _store;
    private readonly int _maximumLimit;
    private readonly int _defaultLimit;
    private readonly int _maximumWarnings;
    private static readonly string OutputSchema = BuildOutputSchema();

    public GetPairScreeningResultsTool(PairScreeningResultStore store, McpLimits limits)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(limits);
        _store = store;
        _maximumLimit = limits.MaxPairScreenReturnedCandidates;
        _defaultLimit = Math.Min(McpLimits.DefaultMaxPairScreenReturnedCandidates, _maximumLimit);
        _maximumWarnings = limits.MaxReturnedWarnings;
        InputSchemaJson = ToolSchema.Object()
            .String(HandleArgument, "Exact resultHandleId issued by a pair screen with storeResult:true in this running registry.", required: true)
            .Integer(OffsetArgument, "Zero-based offset within retained rows; equal to retainedCount returns an empty page.",
                defaultValue: 0, minimum: 0)
            .Integer(LimitArgument, "Maximum retained rows in this page; never retrieves rows discarded by the original screen.",
                defaultValue: _defaultLimit, minimum: 1, maximum: _maximumLimit)
            .Build();
    }

    public string Name => ToolName;
    public bool IsHeavy => false;
    public bool IsReadOnly => true;
    public string Description =>
        "Read a page of saved ranked pair-screen candidates in this running registry. Results were saved after the original return cap; "
        + "ranks beyond retainedCount were discarded and cannot be retrieved. Does not rescreen, rerank, or read market data. "
        + ToolJson.DocLink(Name);
    public string? CompactUsageHint => "Set offset and limit to page within retainedCount, not evaluatedPairCount.";
    public string? ExampleArgumentsJson => """{"handleId":"pair_scr_000001","offset":0}""";
    public string InputSchemaJson { get; }
    public string? OutputSchemaJson => OutputSchema;

    public Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string handle = ReadHandle(arguments);
        long offset = ReadOffset(arguments);
        if (arguments.TryGetProperty(LimitArgument, out JsonElement limitNode) && limitNode.ValueKind == JsonValueKind.Null)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'limit' must be a positive integer.", LimitArgument);
        }

        int limit = PairTradingMcpMapper.ParseIntWithinRange(arguments, LimitArgument, _defaultLimit, 1, _maximumLimit);
        if (!_store.TryGet(handle, out PairScreenResponse? response))
        {
            throw new ToolException(ToolErrorCodes.DataUnavailable,
                "The saved pair-screen result is not available in this running registry.", HandleArgument,
                "Use a resultHandleId returned by sa_screen_cointegrated_pairs with storeResult:true in this registry.");
        }

        int retained = response.Candidates.IsDefault ? 0 : response.Candidates.Length;
        if (offset > retained)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument,
                "Argument 'offset' cannot exceed retainedCount.", OffsetArgument);
        }

        int start = (int)offset;
        int returned = Math.Min(limit, retained - start);
        return Task.FromResult(ToolJson.Build(writer =>
            PairTradingMcpMapper.WritePairScreenPage(writer, response, handle, start, limit, retained, returned, _maximumWarnings)));
    }

    private static string ReadHandle(JsonElement arguments)
    {
        if (ToolArgs.HasNonNullProperty(arguments, HandleArgument, out JsonElement node) && node.ValueKind == JsonValueKind.String
            && node.GetString() is { } handle && handle.StartsWith(PairScreeningResultStore.HandlePrefix, StringComparison.Ordinal)
            && long.TryParse(handle.AsSpan(PairScreeningResultStore.HandlePrefix.Length), NumberStyles.None,
                CultureInfo.InvariantCulture, out long sequence) && sequence > 0)
        {
            // The sequence is only a syntax check. The original spelling is used for ordinal local lookup.
            return handle;
        }

        throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'handleId' must be a pair-screen result handle.", HandleArgument);
    }

    private static long ReadOffset(JsonElement arguments)
    {
        if (!arguments.TryGetProperty(OffsetArgument, out JsonElement node))
        {
            return 0L;
        }

        if (node.ValueKind != JsonValueKind.Number || !node.TryGetInt64(out long offset) || offset < 0L)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'offset' must be a nonnegative integer.", OffsetArgument);
        }

        return offset;
    }

    private static string BuildOutputSchema()
    {
        var candidate = ToolSchema.Object()
            .String("pairId", "Saved canonical pair identifier.", required: true)
            .String("symbolA", "First canonical symbol.", required: true)
            .String("symbolB", "Second canonical symbol.", required: true)
            .String("gateClassification", "Saved stationarity gate classification.", required: true)
            .FreeObject("rawPValue", "Saved numeric value or null, provenance status, and optional reason.", required: true)
            .FreeObject("adjustedQValue", "Saved exploratory BH-adjusted value or null with provenance.", required: true)
            .FreeObject("hedgeRatioOls", "Saved OLS ratio or null with provenance.", required: true)
            .FreeObject("hedgeRatioTls", "Saved TLS ratio or null with provenance.", required: true)
            .FreeObject("ouHalfLifeDays", "Saved OU half life or null with provenance.", required: true)
            .FreeObject("latestZScore", "Saved latest Z-score or null with provenance.", required: true)
            .FreeObject("priceBasisStatus", "Saved basis status or null with provenance.", required: true);

        return ToolSchema.Object()
            .String("handleId", "Exact local result handle used for this page.", required: true)
            .String("asOfDate", "Original screen date.", required: true)
            .Integer("evaluatedSymbolCount", "Original symbol count; not a paging limit.", required: true, minimum: 0)
            .Integer("preFilterPairCount", "Original pre-filter family count, not retained rows.", required: true, minimum: 0)
            .Integer("evaluatedPairCount", "Original evaluated count, not retained rows.", required: true, minimum: 0)
            .Integer("significantPairCount", "Original significant count, not retained rows.", required: true, minimum: 0)
            .Integer("retainedCount", "Rows saved after the original return cap. Greater ranks were discarded.", required: true, minimum: 0)
            .Integer("returnedCount", "Rows actually returned on this page.", required: true, minimum: 0)
            .Boolean("originalIsTruncated", "The original screen discarded candidate rows before this handle was stored.", required: true)
            .Integer("offset", "Zero-based offset used for this page.", required: true, minimum: 0)
            .Integer("limit", "Effective maximum page size, not the returned count.", required: true, minimum: 1)
            .Boolean("hasMoreRetained", "More retained rows exist beyond this page.", required: true)
            .ObjectArray("candidates", "Retained rows in original order, never a rescreen or reranking.", candidate, required: true)
            .StringArray("warnings", "Original screen warnings under the server warning limit.", required: true)
            .Boolean("warningsTruncated", "The warning list exceeded the server warning cap.")
            .Integer("totalWarningCount", "Original warning count when the warning list is capped.", minimum: 0)
            .String("disclaimer", "Research disclaimer.", required: true)
            .Build();
    }
}
