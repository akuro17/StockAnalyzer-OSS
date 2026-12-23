using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>What the portfolio write tools offered with <c>--enable-portfolio-write</c> share: parsing arguments, answering writes, and mapping statuses.</summary>
internal static class PortfolioWriteToolSupport
{
    private const string FailureDetailsArgument = "includeFailureDetails";

    public static ToolSchema WithFailureDetails(this ToolSchema schema)
        => schema.Boolean(FailureDetailsArgument, "Include typed ledger failure details.");

    public static bool WantsFailureDetails(JsonElement arguments) => ToolArgs.Boolean(arguments, FailureDetailsArgument) ?? false;

    public const string TransactionIdArgument = "transactionId";
    public const string ExpectedRevisionArgument = "expectedRevision";
    public const string TypeArgument = "type";
    public const string ExecutedAtArgument = "executedAt";
    public const string TickerArgument = "ticker";
    public const string CurrencyArgument = "currency";
    public const string QuantityArgument = "quantity";
    public const string PricePerUnitArgument = "pricePerUnit";
    public const string FeeArgument = "fee";
    public const string CashAmountArgument = "cashAmount";
    public const string ExchangeRateToUsdArgument = "exchangeRateToUsd";
    public const string NotesArgument = "notes";
    public const string TargetPriceArgument = PortfolioClearFields.TargetPrice;
    public const string StopLossArgument = PortfolioClearFields.StopLoss;
    public const string ClearFieldsArgument = "clearFields";

    private const string LedgerInvalidFixedMessage =
        "The resulting ledger is not valid (not enough shares or cash, or a missing exchange rate).";

    public static IReadOnlyList<string> SupportedTypeNames { get; } =
        PortfolioTransactionRules.SupportedTransactionTypes
            .Select(PortfolioHistoryJson.TransactionTypeName)
            .ToArray();

    public static IReadOnlyList<string> SupportedCurrencyNames { get; } =
        PortfolioTransactionRules.SupportedCurrencies
            .Select(c => c.Value)
            .ToArray();

    public static Guid RequiredTransactionId(JsonElement arguments)
    {
        string text = RequiredNonEmptyString(arguments, TransactionIdArgument);
        return ParseTransactionId(text);
    }

    public static Guid? OptionalTransactionId(JsonElement arguments)
        => OptionalNonEmptyString(arguments, TransactionIdArgument) is { } text
            ? ParseTransactionId(text)
            : null;

    private static Guid ParseTransactionId(string text)
        => Guid.TryParse(text, out Guid id) && id != Guid.Empty
            ? id
            : throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{TransactionIdArgument}' must be a non-empty UUID.", TransactionIdArgument);

    public static string RequiredRevision(JsonElement arguments)
        => RequiredNonEmptyString(arguments, ExpectedRevisionArgument);

    public static TransactionType RequiredType(JsonElement arguments)
    {
        string name = RequiredNonEmptyString(arguments, TypeArgument);
        return name switch
        {
            "Long" => TransactionType.Long,
            "Short" => TransactionType.Short,
            "ExitLong" => TransactionType.ExitLong,
            "ExitShort" => TransactionType.ExitShort,
            "Deposit" => TransactionType.Deposit,
            "Withdrawal" => TransactionType.Withdrawal,
            _ => throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{TypeArgument}' has an unsupported value.", TypeArgument,
                $"Allowed values: {string.Join(", ", SupportedTypeNames)}."),
        };
    }

    public static CurrencyCode RequiredCurrency(JsonElement arguments)
        => ParseCurrency(RequiredNonEmptyString(arguments, CurrencyArgument));

    public static CurrencyCode? OptionalCurrency(JsonElement arguments)
        => OptionalNonEmptyString(arguments, CurrencyArgument) is { } code
            ? ParseCurrency(code)
            : null;

    private static CurrencyCode ParseCurrency(string code) => code switch
    {
        "USD" => CurrencyCode.USD,
        "JPY" => CurrencyCode.JPY,
        "EUR" => CurrencyCode.EUR,
        _ => throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{CurrencyArgument}' has an unsupported value.", CurrencyArgument,
            $"Allowed values: {string.Join(", ", SupportedCurrencyNames)}."),
    };

    public static DateTimeOffset RequiredExecutedAt(JsonElement arguments)
    {
        string text = RequiredNonEmptyString(arguments, ExecutedAtArgument);
        return ParseExecutedAt(text);
    }

    public static DateTimeOffset? OptionalExecutedAt(JsonElement arguments)
        => OptionalNonEmptyString(arguments, ExecutedAtArgument) is { } text
            ? ParseExecutedAt(text)
            : null;

    private static DateTimeOffset ParseExecutedAt(string text)
    {
        if (!PortfolioTransactionRules.TryParseExecutedAtWithOffset(text, out DateTimeOffset executedAt))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{ExecutedAtArgument}' must be an ISO-8601 timestamp with explicit timezone offset (Z or +/-hh:mm).",
                ExecutedAtArgument);
        }

        return executedAt;
    }

    public static string? Ticker(JsonElement arguments)
        => OptionalNonEmptyString(arguments, TickerArgument);

    public static string? Notes(JsonElement arguments)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, NotesArgument, out JsonElement value))
        {
            return null;
        }

        string text = SafeGetString(value, NotesArgument);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{NotesArgument}' must not be empty or white space only.", NotesArgument);
        }

        if (!StorableTextValidator.IsStorableText(text))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{NotesArgument}' contains U+0000 or an unpaired surrogate.", NotesArgument);
        }

        return text;
    }

    public static decimal? Decimal(JsonElement arguments, string name)
        => ToolArgs.Decimal(arguments, name);

    private static string RequiredNonEmptyString(JsonElement arguments, string name)
        => OptionalNonEmptyString(arguments, name)
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{name}' must not be empty.", name);

    private static string? OptionalNonEmptyString(JsonElement arguments, string name)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, name, out JsonElement value))
        {
            return null;
        }

        string text = SafeGetString(value, name);
        if (text.Length == 0)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{name}' must not be empty.", name);
        }

        return text;
    }

    private static string SafeGetString(JsonElement value, string name)
    {
        try
        {
            return value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{name}' contains an invalid surrogate.", name);
        }
    }

    public static void WriteTransaction(Utf8JsonWriter writer, Transaction row, bool includeAnnotations)
    {
        writer.WriteStartObject();
        PortfolioHistoryJson.WriteTransactionCoreProperties(writer, row);
        if (includeAnnotations)
        {
            if (row.Notes is not null)
            {
                writer.WriteString(NotesArgument, row.Notes);
            }

            if (row.TargetPrice is { } targetPrice)
            {
                writer.WriteNumber(TargetPriceArgument, targetPrice);
            }

            if (row.StopLoss is { } stopLoss)
            {
                writer.WriteNumber(StopLossArgument, stopLoss);
            }
        }

        writer.WriteEndObject();
    }

    public static string Answer(PortfolioWriteResult result, bool details = false)
    {
        string status = result.Status switch
        {
            PortfolioWriteStatus.Added => "added",
            PortfolioWriteStatus.AlreadyExists => "alreadyExists",
            PortfolioWriteStatus.Updated => "updated",
            PortfolioWriteStatus.Unchanged => "unchanged",
            PortfolioWriteStatus.Deleted => "deleted",
            PortfolioWriteStatus.AlreadyDeleted => "alreadyDeleted",
            _ => throw Failure(result, details),
        };

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("status", status);
            writer.WriteString(TransactionIdArgument, result.Id.ToString("D", CultureInfo.InvariantCulture));
            if (result.Revision is { } revision)
            {
                writer.WriteString("revision", revision);
            }
            else
            {
                writer.WriteNull("revision");
            }

            writer.WriteEndObject();
        });
    }

    public static ToolException GetFailure(PortfolioWriteStatus status, bool details = false) => status switch
    {
        PortfolioWriteStatus.NotFound => TransactionNotFound(),
        PortfolioWriteStatus.InvalidArgument => new ToolException(ToolErrorCodes.InvalidArgument, $"Argument '{TransactionIdArgument}' must be a non-empty UUID.", TransactionIdArgument),
        PortfolioWriteStatus.NotReady => NotReady(details),
        PortfolioWriteStatus.Busy => Busy(details),
        PortfolioWriteStatus.Unavailable => Unavailable(details),
        _ => new ToolException(ToolErrorCodes.InternalError, ToolErrorCodes.UnexpectedErrorMessage),
    };

    private static ToolException Failure(PortfolioWriteResult result, bool details) => result.Status switch
    {
        PortfolioWriteStatus.NotFound => TransactionNotFound(),
        PortfolioWriteStatus.Conflict => new ToolException(
            ToolErrorCodes.Conflict,
            "The stored transaction or ticker spelling differs from what this call expects.",
            null,
            "Read the transaction with sa_get_portfolio_transaction (or check sa_get_portfolio_summary) before retrying."),
        PortfolioWriteStatus.Forbidden => new ToolException(
            ToolErrorCodes.ForbiddenOperation,
            "This transaction was not created through MCP.",
            TransactionIdArgument,
            $"Only transactions created through MCP can be changed. The owner can set {PortfolioWriteSettings.SectionName}:{nameof(PortfolioWriteSettings.AllowModifyAppTransactions)}."),
        PortfolioWriteStatus.LedgerInvalid => new ToolException(ToolErrorCodes.InvalidArgument, LedgerInvalidFixedMessage, portfolioFailure: details ? PortfolioFailureDetail.LedgerInvalid : null),
        PortfolioWriteStatus.InvalidArgument => new ToolException(
            ToolErrorCodes.InvalidArgument,
            result.ErrorMessage ?? "Invalid portfolio transaction argument.",
            result.ErrorField),
        PortfolioWriteStatus.SymbolNotFound => new ToolException(
            ToolErrorCodes.SymbolNotFound,
            result.ErrorMessage ?? "The ticker is not in the registered ticker list (and is not an open position being exited).",
            result.ErrorField ?? TickerArgument),
        PortfolioWriteStatus.NotReady => NotReady(details),
        PortfolioWriteStatus.Busy => Busy(details),
        PortfolioWriteStatus.Unavailable => Unavailable(details),
        _ => new ToolException(ToolErrorCodes.InternalError, ToolErrorCodes.UnexpectedErrorMessage),
    };

    private static ToolException TransactionNotFound()
        => new(ToolErrorCodes.TransactionNotFound, "No portfolio transaction has this id.", TransactionIdArgument,
            "Call sa_get_portfolio_summary with includeTransactions: true to inspect saved transaction ids.");

    private static ToolException NotReady(bool details)
        => new(ToolErrorCodes.DataUnavailable, "The portfolio ledger is not ready for external writes.", null,
            "Start the current StockAnalyzer application once, or run 'StockAnalyzer.McpServer --init-portfolio' on a data folder with no saved portfolio, so it initializes the portfolio protocol marker, then retry.", portfolioFailure: details ? PortfolioFailureDetail.NotReady : null);

    private static ToolException Busy(bool details)
        => new(ToolErrorCodes.ServerBusy, "The portfolio ledger is locked by another process.", null, "Retry in a moment.", portfolioFailure: details ? PortfolioFailureDetail.Busy : null);

    private static ToolException Unavailable(bool details)
        => new(ToolErrorCodes.DataUnavailable, "The portfolio ledger cannot be read or written now.", portfolioFailure: details ? PortfolioFailureDetail.Unavailable : null);

    /// <summary>Adds required <c>transactionId</c> and <c>expectedRevision</c> fields for optimistic-concurrency ledger mutations.</summary>
    public static ToolSchema AddTransactionRevisionIdentity(ToolSchema schema)
        => schema
            .String(TransactionIdArgument, "Transaction UUID.", required: true)
            .String(ExpectedRevisionArgument, "Revision from sa_get_portfolio_transaction or prior write.", required: true);

    /// <summary>Adds shared numeric value and annotation schema fields for add/update portfolio transaction tools.</summary>
    public static ToolSchema AddTransactionValueAndAnnotationFields(ToolSchema schema, bool isUpdate)
        => schema
            .Number(QuantityArgument, isUpdate ? "Updated trade quantity." : "Trade quantity (required for trades).")
            .Number(PricePerUnitArgument, isUpdate ? "Updated trade price per unit." : "Trade price per unit (required for trades).")
            .Number(FeeArgument, isUpdate ? "Updated non-negative fee." : "Non-negative trade fee.")
            .Number(CashAmountArgument, isUpdate ? "Updated cash amount (Deposit/Withdrawal)." : "Cash amount (required for Deposit/Withdrawal).")
            .Number(ExchangeRateToUsdArgument, isUpdate ? "Updated currency-to-USD rate (omit for USD)." : "Currency-to-USD rate (required when non-USD; omit for USD).")
            .String(NotesArgument, isUpdate ? "Updated non-empty note text." : "Non-empty note text.")
            .Number(TargetPriceArgument, isUpdate ? "Updated non-negative target price." : "Non-negative target price.")
            .Number(StopLossArgument, isUpdate ? "Updated non-negative stop loss." : "Non-negative stop loss.");
}
