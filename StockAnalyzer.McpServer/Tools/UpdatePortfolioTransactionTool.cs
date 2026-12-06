using System.Text.Json;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.McpServer.Protocol;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_update_portfolio_transaction (offered with <c>--enable-portfolio-write</c>): updates one transaction while its revision matches.</summary>
internal sealed class UpdatePortfolioTransactionTool : IPortfolioWriteTool
{
    private static readonly IReadOnlyList<string> ClearableFields = PortfolioClearFields.All;

    private readonly IPortfolioExternalWriteService _writer;
    private readonly ClientIdentity _identity;

    public UpdatePortfolioTransactionTool(IPortfolioExternalWriteService writer, ClientIdentity identity)
    {
        _writer = writer;
        _identity = identity;
    }

    public string Name => "sa_update_portfolio_transaction";

    public string Description =>
        "Updates one portfolio transaction (type and ticker are immutable; omitted fields keep their value, clearFields empties notes/targetPrice/stopLoss). " +
        "Requires expectedRevision from sa_get_portfolio_transaction. A JPY trade still requires a non-negative final JPY cash balance. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public bool IsReadOnly => false;

    public bool IsDestructive => true;

    public string? TimeoutHint =>
        "The change may or may not have been saved. Read with sa_get_portfolio_transaction before retrying.";

    public string? ExampleArgumentsJson =>
        "{\"transactionId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"expectedRevision\":\"0123456789abcdef\",\"notes\":\"Updated thesis\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(PortfolioWriteToolSupport.TransactionIdArgument, "Id of the transaction (UUID).", required: true)
        .String(PortfolioWriteToolSupport.ExpectedRevisionArgument, "The revision from sa_get_portfolio_transaction or from the last write, unchanged.", required: true)
        .String(PortfolioWriteToolSupport.ExecutedAtArgument, "Updated execution timestamp in ISO-8601 format with timezone offset (Z or +/-hh:mm).")
        .String(PortfolioWriteToolSupport.CurrencyArgument, "Updated currency (switching to USD drops appliedRate; switching to non-USD requires exchangeRateToUsd).", allowedValues: PortfolioWriteToolSupport.SupportedCurrencyNames)
        .Number(PortfolioWriteToolSupport.QuantityArgument, "Updated trade share quantity.")
        .Number(PortfolioWriteToolSupport.PricePerUnitArgument, "Updated trade price per unit.")
        .Number(PortfolioWriteToolSupport.FeeArgument, "Updated non-negative fee.")
        .Number(PortfolioWriteToolSupport.CashAmountArgument, "Updated cash flow amount (Deposit/Withdrawal only).")
        .Number(PortfolioWriteToolSupport.ExchangeRateToUsdArgument, "Updated currency-to-USD exchange rate (must not be set with USD).")
        .String(PortfolioWriteToolSupport.NotesArgument, "Updated non-empty note text.")
        .Number(PortfolioWriteToolSupport.TargetPriceArgument, "Updated non-negative target price.")
        .Number(PortfolioWriteToolSupport.StopLossArgument, "Updated non-negative stop loss price.")
        .StringArray(PortfolioWriteToolSupport.ClearFieldsArgument, $"Fields to empty: {string.Join(", ", ClearableFields)}. Cannot both set and clear a field.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        Guid id = PortfolioWriteToolSupport.RequiredTransactionId(arguments);
        string expectedRevision = PortfolioWriteToolSupport.RequiredRevision(arguments);
        HashSet<string> clearFields = ReadClearFields(arguments);
        DateTimeOffset? executedAt = PortfolioWriteToolSupport.OptionalExecutedAt(arguments);
        CurrencyCode? currency = PortfolioWriteToolSupport.OptionalCurrency(arguments);
        decimal? quantity = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.QuantityArgument);
        decimal? pricePerUnit = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.PricePerUnitArgument);
        decimal? fee = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.FeeArgument);
        decimal? cashAmount = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.CashAmountArgument);
        decimal? exchangeRate = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.ExchangeRateToUsdArgument);
        string? notes = PortfolioWriteToolSupport.Notes(arguments);
        decimal? targetPrice = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.TargetPriceArgument);
        decimal? stopLoss = PortfolioWriteToolSupport.Decimal(arguments, PortfolioWriteToolSupport.StopLossArgument);

        if (currency == CurrencyCode.USD && exchangeRate.HasValue)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{PortfolioWriteToolSupport.ExchangeRateToUsdArgument}' cannot be set when currency is USD.",
                PortfolioWriteToolSupport.ExchangeRateToUsdArgument);
        }

        foreach (string field in clearFields)
        {
            if (ToolArgs.HasNonNullProperty(arguments, field, out _))
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{field}' is both set and listed in {PortfolioWriteToolSupport.ClearFieldsArgument}.", field);
            }
        }

        if (!executedAt.HasValue && !currency.HasValue && !quantity.HasValue && !pricePerUnit.HasValue
            && !fee.HasValue && !cashAmount.HasValue && !exchangeRate.HasValue
            && notes is null && !targetPrice.HasValue && !stopLoss.HasValue && clearFields.Count == 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, "Nothing to change.", null,
                $"Give at least one updatable field or {PortfolioWriteToolSupport.ClearFieldsArgument}.");
        }

        var request = new PortfolioUpdateRequest(
            id,
            expectedRevision,
            executedAt,
            currency,
            quantity,
            pricePerUnit,
            fee,
            cashAmount,
            exchangeRate,
            notes,
            targetPrice,
            stopLoss,
            clearFields);

        PortfolioWriteResult result = await _writer.UpdateAsync(request, _identity.Label, cancellationToken).ConfigureAwait(false);
        return PortfolioWriteToolSupport.Answer(result);
    }

    private static HashSet<string> ReadClearFields(JsonElement arguments)
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (string field in ToolArgs.StringArray(arguments, PortfolioWriteToolSupport.ClearFieldsArgument) ?? Array.Empty<string>())
        {
            if (!ClearableFields.Contains(field, StringComparer.Ordinal))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{PortfolioWriteToolSupport.ClearFieldsArgument}' names a field that cannot be emptied.",
                    PortfolioWriteToolSupport.ClearFieldsArgument,
                    $"Allowed values: {string.Join(", ", ClearableFields)}.");
            }

            fields.Add(field);
        }

        return fields;
    }
}
