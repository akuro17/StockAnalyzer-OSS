using System.Text.Json;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_delete_portfolio_transaction (offered with <c>--enable-portfolio-write</c>): removes one transaction from the ledger when expectedRevision matches.</summary>
internal sealed class DeletePortfolioTransactionTool : IPortfolioWriteTool
{
    private readonly IPortfolioExternalWriteService _writer;
    private readonly ClientIdentity _identity;

    public DeletePortfolioTransactionTool(IPortfolioExternalWriteService writer, ClientIdentity identity)
    {
        _writer = writer;
        _identity = identity;
    }

    public string Name => "sa_delete_portfolio_transaction";

    public string Description =>
        "Deletes one portfolio transaction when expectedRevision matches (previous row state stays in the change journal; ledger validity is re-checked). " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public bool IsDestructive => true;

    public string? TimeoutHint =>
        "The transaction may or may not have been deleted. Read with sa_get_portfolio_transaction before retrying.";

    public string? ExampleArgumentsJson =>
        "{\"transactionId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"expectedRevision\":\"0123456789abcdef\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(PortfolioWriteToolSupport.TransactionIdArgument, "Id of the transaction (UUID).", required: true)
        .String(PortfolioWriteToolSupport.ExpectedRevisionArgument, "The revision from sa_get_portfolio_transaction or from the last write, unchanged.", required: true)
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        Guid id = PortfolioWriteToolSupport.RequiredTransactionId(arguments);
        string expectedRevision = PortfolioWriteToolSupport.RequiredRevision(arguments);
        PortfolioWriteResult result = await _writer.DeleteAsync(id, expectedRevision, _identity.Label, cancellationToken).ConfigureAwait(false);
        return PortfolioWriteToolSupport.Answer(result);
    }
}
