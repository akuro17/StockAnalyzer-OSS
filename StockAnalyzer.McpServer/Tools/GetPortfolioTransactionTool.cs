using System.Text.Json;
using StockAnalyzer.Core.Interfaces;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_get_portfolio_transaction (offered with <c>--enable-portfolio-write</c>): returns one portfolio transaction with its revision and MCP ownership flag.</summary>
internal sealed class GetPortfolioTransactionTool : IPortfolioWriteTool
{
    private const string IncludeAnnotationStatusArgument = "includeAnnotationStatus";

    private readonly IPortfolioExternalWriteService _writer;
    private readonly PortfolioWriteSettings _settings;

    public GetPortfolioTransactionTool(IPortfolioExternalWriteService writer, PortfolioWriteSettings settings)
    {
        _writer = writer;
        _settings = settings;
    }

    public string Name => "sa_get_portfolio_transaction";

    public string Description =>
        "Returns one portfolio transaction by id with the revision required by update and delete, and whether MCP created it. " +
        "Turning on AllowModifyAppTransactions lets the client read the notes, target and stop loss of manually entered rows. " +
        "Rows entered in the application with a calendar date may carry local midnight of that date and then sort before timed rows of the same day. " +
        "Read-only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => true;

    public string? ExampleArgumentsJson => "{\"transactionId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(PortfolioWriteToolSupport.TransactionIdArgument, "Id of the transaction (UUID), for example from sa_get_portfolio_summary.", required: true)
        .Boolean(IncludeAnnotationStatusArgument, "Include annotation visibility status. Default false.")
        .WithFailureDetails().Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        bool details = PortfolioWriteToolSupport.WantsFailureDetails(arguments);
        Guid id = PortfolioWriteToolSupport.RequiredTransactionId(arguments);
        bool includeAnnotationStatus = ToolArgs.Boolean(arguments, IncludeAnnotationStatusArgument) ?? false;
        PortfolioGetResult result = await _writer.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (result.Status != PortfolioWriteStatus.Found || result.Item is null)
        {
            throw PortfolioWriteToolSupport.GetFailure(result.Status, details);
        }

        PortfolioReadItem item = result.Item;
        bool includeAnnotations = item.CreatedExternally || _settings.AllowModifyAppTransactions;
        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("revision", item.Revision);
            writer.WriteBoolean("createdByMcp", item.CreatedExternally);
            writer.WritePropertyName("transaction");
            PortfolioWriteToolSupport.WriteTransaction(writer, item.Row, includeAnnotations);
            if (includeAnnotationStatus)
            {
                writer.WriteStartObject("annotationStatus");
                writer.WriteBoolean("included", includeAnnotations);
                writer.WriteString("reason", item.CreatedExternally
                    ? "mcpOwned"
                    : includeAnnotations ? "appPermission" : "withheldByPolicy");
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        });
    }
}
