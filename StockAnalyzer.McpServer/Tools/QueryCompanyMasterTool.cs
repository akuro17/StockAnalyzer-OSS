using System.Text.Json;
using StockAnalyzer.Core.ReadOnly.SharedData;

namespace StockAnalyzer.McpServer.Tools;

internal sealed class QueryCompanyMasterTool : IMcpTool
{
    private const string SymbolArgument = "symbol";
    private const string MarketArgument = "market";
    private const string Sector33Argument = "sector33";
    private const string Sector17Argument = "sector17";
    private const string FiscalMonthArgument = "fiscalMonth";
    private const string AccountingStandardArgument = "accountingStandard";
    private const string IsStockArgument = "isStock";
    private const string LimitArgument = "limit";
    private const string OffsetArgument = "offset";

    private readonly CompanyMasterSource _source;

    public QueryCompanyMasterTool(CompanyMasterSource source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public string Name => "sa_query_company_master";

    public string Description => "Queries local company master CSV with AND filters. " + ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? CompactUsageHint => "Pass a smaller limit.";

    public string? ExampleArgumentsJson => """{"market":"Prime","fiscalMonth":3,"isStock":true,"limit":50}""";

    public string InputSchemaJson { get; } = ToolSchema.Object()
        .String(SymbolArgument, "Ticker or 4/5-digit TSE code.")
        .String(MarketArgument, "Market segment filter (e.g. Prime).")
        .String(Sector33Argument, "33-sector filter.")
        .String(Sector17Argument, "17-sector filter.")
        .Integer(FiscalMonthArgument, "Fiscal year-end month (1..12).", minimum: 1, maximum: 12)
        .String(AccountingStandardArgument, "Accounting standard filter (e.g. JGAAP, IFRS, USGAAP).")
        .Boolean(IsStockArgument, "Domestic stock flag.")
        .Integer(LimitArgument, $"Maximum rows to return (1..{CompanyMasterSource.MaxLimit}). Default {CompanyMasterSource.DefaultLimit}.", defaultValue: CompanyMasterSource.DefaultLimit, minimum: 1, maximum: CompanyMasterSource.MaxLimit)
        .Integer(OffsetArgument, "0-based paging offset. Default 0.", defaultValue: 0, minimum: 0)
        .Build();

    public Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string? symbol = SharedDataMcpMapper.ParseOptionalSymbol(arguments, SymbolArgument);
        string? market = ToolArgs.String(arguments, MarketArgument);
        string? sector33 = ToolArgs.String(arguments, Sector33Argument);
        string? sector17 = ToolArgs.String(arguments, Sector17Argument);

        int? fiscalMonth = null;
        long? rawFiscalMonth = ToolArgs.Integer(arguments, FiscalMonthArgument);
        if (rawFiscalMonth is { } fm)
        {
            if (fm < 1 || fm > 12)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'fiscalMonth' must be between 1 and 12.", FiscalMonthArgument);
            }

            fiscalMonth = (int)fm;
        }

        string? std = ToolArgs.String(arguments, AccountingStandardArgument);
        bool? isStock = ToolArgs.Boolean(arguments, IsStockArgument);
        int limit = ToolArgs.PositiveWithin(arguments, LimitArgument, CompanyMasterSource.DefaultLimit, CompanyMasterSource.MaxLimit);
        int offset = ToolArgs.NonNegativeWithin(arguments, OffsetArgument, 0, int.MaxValue);

        var result = _source.Query(new CompanyMasterQuery(symbol, market, sector33, sector17, fiscalMonth, std, isStock, limit, offset));
        if (!result.IsSuccess)
        {
            throw SharedDataMcpMapper.CreateMappedException(result.ErrorCode, result.ErrorMessage);
        }

        return Task.FromResult(JsonSerializer.Serialize(result, SharedDataMcpMapper.JsonOptions));
    }
}
