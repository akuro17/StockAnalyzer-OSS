using System.Text.Json;
using StockAnalyzer.Core.ReadOnly.SharedData;

namespace StockAnalyzer.McpServer.Tools;

internal sealed class ListIndexConstituentsTool : IMcpTool
{
    private const string IndexCodeArgument = "indexCode";
    private const string IncludeCanonicalSymbolArgument = "includeCanonicalSymbol";

    private readonly IndexConstituentsSource _source;

    public ListIndexConstituentsTool(IndexConstituentsSource source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public string Name => "sa_list_index_constituents";

    public string Description => "Lists index constituent symbols from local snapshot CSV. " + ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? ExampleArgumentsJson => """{"indexCode":"topix500","includeCanonicalSymbol":true}""";

    public string InputSchemaJson { get; } = ToolSchema.Object()
        .String(IndexCodeArgument, "Index identifier (e.g. topix500, nikkei225, sp500).", required: true)
        .Boolean(IncludeCanonicalSymbolArgument, "Include canonicalized symbols. Default true.")
        .Build();

    public Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string indexCode = SharedDataMcpMapper.ParseRequiredWellFormedToken(arguments, IndexCodeArgument);
        bool includeCanonical = ToolArgs.Boolean(arguments, IncludeCanonicalSymbolArgument) ?? true;

        var result = _source.ListConstituents(new IndexConstituentsQuery(indexCode, includeCanonical));
        if (!result.IsSuccess)
        {
            throw SharedDataMcpMapper.CreateMappedException(result.ErrorCode, result.ErrorMessage, IndexCodeArgument);
        }

        return Task.FromResult(JsonSerializer.Serialize(result, SharedDataMcpMapper.JsonOptions));
    }
}
