using System.Text.Json;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_add_portfolio_transaction (offered with <c>--enable-portfolio-write</c>): adds one validated transaction to the portfolio ledger.</summary>
internal sealed class AddPortfolioTransactionTool : IPortfolioWriteTool
{
    private readonly IPortfolioExternalWriteService _writer;
    private readonly ClientIdentity _identity;

    public AddPortfolioTransactionTool(IPortfolioExternalWriteService writer, ClientIdentity identity)
    {
        _writer = writer;
        _identity = identity;
    }

    public string Name => "sa_add_portfolio_transaction";

    public string Description =>
        "Adds one transaction to the portfolio ledger (pass transactionId so retries answer alreadyExists). " +
        "A JPY purchase needs enough JPY cash, so record the Deposit first (the final JPY balance must not be negative). " +
        "A transaction of a new ticker appears in the aggregate view of the application and is not added to the profiles of the Tickers tab. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public bool IsDestructive => false;

    public string? TimeoutHint =>
        "The transaction may or may not have been saved. Repeat with the same transactionId; without one check includeTransactions first.";

    public string? ExampleArgumentsJson =>
        "{\"transactionId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"type\":\"Long\",\"executedAt\":\"2026-12-01T10:15:30+09:00\",\"ticker\":\"7203-T\",\"currency\":\"JPY\",\"quantity\":100,\"pricePerUnit\":2500,\"fee\":500,\"exchangeRateToUsd\":0.0065}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(PortfolioWriteToolSupport.TypeArgument, "Transaction type.", required: true, allowedValues: PortfolioWriteToolSupport.SupportedTypeNames)
        .String(PortfolioWriteToolSupport.ExecutedAtArgument, "Execution timestamp in ISO-8601 format with explicit timezone offset (Z or +/-hh:mm).", required: true)
        .String(PortfolioWriteToolSupport.CurrencyArgument, "Transaction currency.", required: true, allowedValues: PortfolioWriteToolSupport.SupportedCurrencyNames)
        .String(PortfolioWriteToolSupport.TransactionIdArgument, "Optional caller-chosen UUID so retries return alreadyExists.")
        .String(PortfolioWriteToolSupport.TickerArgument, "Ticker symbol (required for trades; must not be set on Deposit/Withdrawal).")
        .Number(PortfolioWriteToolSupport.QuantityArgument, "Trade share quantity (required for trades).")
        .Number(PortfolioWriteToolSupport.PricePerUnitArgument, "Trade price per unit in transaction currency (required for trades).")
        .Number(PortfolioWriteToolSupport.FeeArgument, "Optional non-negative commission/fee for trades.")
        .Number(PortfolioWriteToolSupport.CashAmountArgument, "Cash flow amount (required for Deposit/Withdrawal; must not be set on trades).")
        .Number(PortfolioWriteToolSupport.ExchangeRateToUsdArgument, "Rate from transaction currency to USD (required when currency is not USD; must be omitted for USD).")
        .String(PortfolioWriteToolSupport.NotesArgument, "Optional non-empty note text.")
        .Number(PortfolioWriteToolSupport.TargetPriceArgument, "Optional non-negative target price for trades.")
        .Number(PortfolioWriteToolSupport.StopLossArgument, "Optional non-negative stop loss price for trades.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        Guid? id = PortfolioWriteToolSupport.OptionalTransactionId(arguments);
        TransactionType type = PortfolioWriteToolSupport.RequiredType(arguments);
        DateTimeOffset executedAt = PortfolioWriteToolSupport.RequiredExecutedAt(arguments);
        CurrencyCode currency = PortfolioWriteToolSupport.RequiredCurrency(arguments);
        string? ticker = PortfolioWriteToolSupport.Ticker(arguments);
        decimal? quantity = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.QuantityArgument);
        decimal? pricePerUnit = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.PricePerUnitArgument);
        decimal? fee = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.FeeArgument);
        decimal? cashAmount = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.CashAmountArgument);
        decimal? exchangeRate = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.ExchangeRateToUsdArgument);
        string? notes = PortfolioWriteToolSupport.Notes(arguments);
        decimal? targetPrice = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.TargetPriceArgument);
        decimal? stopLoss = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.StopLossArgument);

        var request = new PortfolioAddRequest(
            id,
            type,
            executedAt,
            ticker,
            currency,
            quantity,
            pricePerUnit,
            fee,
            cashAmount,
            exchangeRate,
            notes,
            targetPrice,
            stopLoss);

        PortfolioWriteResult result = await _writer.AddAsync(request, _identity.Label, cancellationToken).ConfigureAwait(false);
        return PortfolioWriteToolSupport.Answer(result);
    }
}
