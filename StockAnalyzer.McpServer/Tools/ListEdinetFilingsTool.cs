using System.Text.Json;
using StockAnalyzer.Core.ReadOnly.SharedData;

namespace StockAnalyzer.McpServer.Tools;

internal sealed class ListEdinetFilingsTool : IMcpTool
{
    private const string SymbolArgument = "symbol";
    private const string BundleArgument = "bundle";
    private const string DocTypeCodeArgument = "docTypeCode";
    private const string LimitArgument = "limit";
    private const string OffsetArgument = "offset";

    private static readonly string[] AllowedBundles = { "constituent", "interim", "all" };
    private static readonly string[] AllowedDocTypes = { "120", "130", "160" };

    private readonly EdinetManifestSource _source;

    public ListEdinetFilingsTool(EdinetManifestSource source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public string Name => "sa_list_edinet_filings";

    public string Description => "Lists local EDINET annual (120/130) and interim (160) filing metadata. " + ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? CompactUsageHint => "Pass a smaller limit.";

    public string? ExampleArgumentsJson => """{"symbol":"7203","bundle":"constituent","limit":50}""";

    public string InputSchemaJson { get; } = ToolSchema.Object()
        .String(SymbolArgument, "Ticker or 4/5-digit TSE code (e.g. 7203, 72030, 7203.T, 7203-T).")
        .String(BundleArgument, "Manifest bundle: constituent, interim, or all (default all).", allowedValues: AllowedBundles)
        .String(DocTypeCodeArgument, "EDINET docTypeCode filter: 120, 130, or 160.", allowedValues: AllowedDocTypes)
        .Integer(LimitArgument, $"Maximum filings to return (1..{EdinetManifestSource.MaxLimit}). Default {EdinetManifestSource.DefaultLimit}.", defaultValue: EdinetManifestSource.DefaultLimit, minimum: 1, maximum: EdinetManifestSource.MaxLimit)
        .Integer(OffsetArgument, "0-based paging offset. Default 0.", defaultValue: 0, minimum: 0)
        .Build();

    public Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string? symbol = SharedDataMcpMapper.ParseOptionalSymbol(arguments, SymbolArgument);
        string bundle = ToolArgs.String(arguments, BundleArgument) ?? "all";
        string? docTypeCode = ToolArgs.String(arguments, DocTypeCodeArgument);
        int limit = ToolArgs.PositiveWithin(arguments, LimitArgument, EdinetManifestSource.DefaultLimit, EdinetManifestSource.MaxLimit);
        int offset = ToolArgs.NonNegativeWithin(arguments, OffsetArgument, 0, int.MaxValue);

        var result = _source.ListFilings(new EdinetFilingsQuery(symbol, bundle, docTypeCode, limit, offset));
        if (!result.IsSuccess)
        {
            throw SharedDataMcpMapper.CreateMappedException(result.ErrorCode, result.ErrorMessage);
        }

        return Task.FromResult(JsonSerializer.Serialize(result, SharedDataMcpMapper.JsonOptions));
    }
}
