using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Services;

/// <summary>Unnormalized caller input validated and normalized by <see cref="PortfolioTransactionRules"/>.</summary>
public sealed record PortfolioTransactionInput(
    TransactionType Type,
    DateTimeOffset ExecutedAt,
    string? Ticker,
    CurrencyCode Currency,
    decimal? Quantity,
    decimal? PricePerUnit,
    decimal? Fee,
    decimal? CashAmount,
    decimal? ExchangeRateToUsd,
    string? Notes,
    decimal? TargetPrice,
    decimal? StopLoss,
    Guid? Id = null,
    Guid? RelatedTransactionId = null);

/// <summary>Result of validating and normalizing a portfolio transaction input.</summary>
public sealed record PortfolioTransactionValidationResult(
    Transaction? Transaction,
    string? Field,
    string? ErrorMessage)
{
    public bool IsValid => Transaction is not null;

    internal static PortfolioTransactionValidationResult Success(Transaction transaction)
        => new(transaction, null, null);

    internal static PortfolioTransactionValidationResult Fail(string field, string message)
        => new(null, field, message);
}

/// <summary>
/// Single source of truth for portfolio transaction supported currencies, normalization, validation, and row construction.
/// </summary>
public static partial class PortfolioTransactionRules
{
    private static readonly CurrencyCode[] SupportedCurrencyValues =
    {
        CurrencyCode.USD,
        CurrencyCode.JPY,
        CurrencyCode.EUR,
    };

    private static readonly TransactionType[] SupportedTypeValues =
    {
        TransactionType.Long,
        TransactionType.Short,
        TransactionType.ExitLong,
        TransactionType.ExitShort,
        TransactionType.Deposit,
        TransactionType.Withdrawal,
    };

    private static readonly string[] IsoTimestampWithOffsetFormats =
    {
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.fK",
        "yyyy-MM-dd'T'HH:mm:ss.ffK",
        "yyyy-MM-dd'T'HH:mm:ss.fffK",
        "yyyy-MM-dd'T'HH:mm:ss.ffffK",
        "yyyy-MM-dd'T'HH:mm:ss.fffffK",
        "yyyy-MM-dd'T'HH:mm:ss.ffffffK",
        "yyyy-MM-dd'T'HH:mm:ss.fffffffK",
    };

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampWithOffsetPattern();

    public static IReadOnlyList<CurrencyCode> SupportedCurrencies { get; } = Array.AsReadOnly(SupportedCurrencyValues);

    public static IReadOnlyList<TransactionType> SupportedTransactionTypes { get; } = Array.AsReadOnly(SupportedTypeValues);

    public static bool IsSupportedCurrency(CurrencyCode currency)
    {
        for (int i = 0; i < SupportedCurrencyValues.Length; i++)
        {
            if (SupportedCurrencyValues[i] == currency)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSupportedTransactionType(TransactionType type)
    {
        for (int i = 0; i < SupportedTypeValues.Length; i++)
        {
            if (SupportedTypeValues[i] == type)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Parses <c>yyyy-MM-ddTHH:mm:ss[.f{1,7}](Z|+hh:mm|-hh:mm)</c>; rejects timestamps without an explicit offset.</summary>
    public static bool TryParseExecutedAtWithOffset(string? text, out DateTimeOffset executedAt)
    {
        executedAt = default;
        if (string.IsNullOrWhiteSpace(text) || !TimestampWithOffsetPattern().IsMatch(text))
        {
            return false;
        }

        return DateTimeOffset.TryParseExact(
            text,
            IsoTimestampWithOffsetFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out executedAt);
    }

    /// <summary>Converts to UTC and truncates sub-microsecond ticks (matching DuckDB Parquet TIMESTAMP storage).</summary>
    public static DateTimeOffset TruncateToMicrosecondsUtc(DateTimeOffset value)
    {
        DateTimeOffset utc = value.ToUniversalTime();
        long ticks = (utc.Ticks / TimeSpan.TicksPerMicrosecond) * TimeSpan.TicksPerMicrosecond;
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    /// <summary>Rounds a numeric value using the repository's 10-decimal rule and 18-digit integer bound.</summary>
    public static decimal RoundStored(decimal value) => UserPortfolioRepository.ToStoredDecimal(value);

    /// <summary>
    /// Builds a <see cref="Transaction"/> enforcing Invariant I1 and trade vs cash-flow field rules without altering caller timestamp precision.
    /// </summary>
    public static Transaction BuildTransaction(
        DateTimeOffset executedAt,
        TransactionType type,
        string? ticker,
        decimal quantity,
        decimal pricePerUnit,
        decimal cashAmount,
        decimal fee,
        CurrencyCode currency,
        decimal? exchangeRateToUsd,
        string? notes = null,
        decimal? targetPrice = null,
        decimal? stopLoss = null,
        Guid? id = null,
        Guid? relatedTransactionId = null)
    {
        bool isCashFlow = type.IsCashFlow();
        ExchangeRate? appliedRate = currency != CurrencyCode.USD && exchangeRateToUsd.HasValue
            ? new ExchangeRate(currency, CurrencyCode.USD, exchangeRateToUsd.Value, executedAt.UtcDateTime)
            : null;

        if (isCashFlow)
        {
            return new Transaction(
                executedAt: executedAt,
                type: type,
                ticker: null,
                quantity: 0m,
                pricePerUnit: 0m,
                cashAmount: cashAmount,
                fee: 0m,
                notes: notes,
                targetPrice: null,
                stopLoss: null,
                id: id,
                relatedTransactionId: relatedTransactionId,
                price: new Money(cashAmount, currency),
                commission: new Money(0m, currency),
                appliedRate: appliedRate);
        }

        return new Transaction(
            executedAt: executedAt,
            type: type,
            ticker: ticker,
            quantity: quantity,
            pricePerUnit: pricePerUnit,
            cashAmount: 0m,
            fee: fee,
            notes: notes,
            targetPrice: targetPrice,
            stopLoss: stopLoss,
            id: id,
            relatedTransactionId: relatedTransactionId,
            price: new Money(pricePerUnit, currency),
            commission: new Money(fee, currency),
            appliedRate: appliedRate);
    }

    public static PortfolioTransactionValidationResult? ValidateNotes(string? notes)
    {
        if (notes is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(notes))
        {
            return PortfolioTransactionValidationResult.Fail("notes", "Argument 'notes' must not be empty or white space only.");
        }

        if (!StorableTextValidator.IsStorableText(notes))
        {
            return PortfolioTransactionValidationResult.Fail("notes", "Argument 'notes' contains U+0000 or an unpaired surrogate.");
        }

        return null;
    }

    /// <summary>
    /// Validates and normalizes external transaction input according to specification sections 4.1 and 4.2.
    /// </summary>
    public static PortfolioTransactionValidationResult NormalizeAndValidate(PortfolioTransactionInput input, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (!IsSupportedTransactionType(input.Type))
        {
            return PortfolioTransactionValidationResult.Fail("type", "Argument 'type' must be one of Long, Short, ExitLong, ExitShort, Deposit, or Withdrawal.");
        }

        if (!IsSupportedCurrency(input.Currency))
        {
            return PortfolioTransactionValidationResult.Fail("currency", "Argument 'currency' must be one of USD, JPY, or EUR.");
        }

        DateTimeOffset executedAtUtc = TruncateToMicrosecondsUtc(input.ExecutedAt);
        if (executedAtUtc > utcNow.ToUniversalTime())
        {
            return PortfolioTransactionValidationResult.Fail("executedAt", "Argument 'executedAt' cannot be in the future.");
        }

        if (ValidateNotes(input.Notes) is { } notesFailure)
        {
            return notesFailure;
        }

        decimal? normalizedRate = null;
        if (input.Currency == CurrencyCode.USD)
        {
            if (input.ExchangeRateToUsd.HasValue)
            {
                return PortfolioTransactionValidationResult.Fail("exchangeRateToUsd", "Argument 'exchangeRateToUsd' must not be provided when currency is USD.");
            }
        }
        else
        {
            if (!input.ExchangeRateToUsd.HasValue)
            {
                return PortfolioTransactionValidationResult.Fail("exchangeRateToUsd", "Argument 'exchangeRateToUsd' is required when currency is not USD.");
            }

            if (!TryRoundAndCheckMin(input.ExchangeRateToUsd.Value, PortfolioInputLimits.MinExchangeRate, "exchangeRateToUsd", out decimal rate, out var rateFail))
            {
                return rateFail!;
            }

            normalizedRate = rate;
        }

        if (input.Type.IsCashFlow())
        {
            if (input.Ticker is not null)
                return PortfolioTransactionValidationResult.Fail("ticker", "Argument 'ticker' is not allowed for cash-flow transactions.");
            if (input.Quantity.HasValue)
                return PortfolioTransactionValidationResult.Fail("quantity", "Argument 'quantity' is not allowed for cash-flow transactions.");
            if (input.PricePerUnit.HasValue)
                return PortfolioTransactionValidationResult.Fail("pricePerUnit", "Argument 'pricePerUnit' is not allowed for cash-flow transactions.");
            if (input.Fee.HasValue)
                return PortfolioTransactionValidationResult.Fail("fee", "Argument 'fee' is not allowed for cash-flow transactions.");
            if (input.TargetPrice.HasValue)
                return PortfolioTransactionValidationResult.Fail("targetPrice", "Argument 'targetPrice' is not allowed for cash-flow transactions.");
            if (input.StopLoss.HasValue)
                return PortfolioTransactionValidationResult.Fail("stopLoss", "Argument 'stopLoss' is not allowed for cash-flow transactions.");

            if (!input.CashAmount.HasValue)
            {
                return PortfolioTransactionValidationResult.Fail("cashAmount", "Argument 'cashAmount' is required for cash-flow transactions.");
            }

            if (!TryRoundAndCheckMin(input.CashAmount.Value, PortfolioInputLimits.MinCashAmount, "cashAmount", out decimal cashAmount, out var cashFail))
            {
                return cashFail!;
            }

            return PortfolioTransactionValidationResult.Success(BuildTransaction(
                executedAt: executedAtUtc,
                type: input.Type,
                ticker: null,
                quantity: 0m,
                pricePerUnit: 0m,
                cashAmount: cashAmount,
                fee: 0m,
                currency: input.Currency,
                exchangeRateToUsd: normalizedRate,
                notes: input.Notes,
                targetPrice: null,
                stopLoss: null,
                id: input.Id,
                relatedTransactionId: input.RelatedTransactionId));
        }

        if (input.CashAmount.HasValue)
        {
            return PortfolioTransactionValidationResult.Fail("cashAmount", "Argument 'cashAmount' is not allowed for trade transactions.");
        }

        if (string.IsNullOrWhiteSpace(input.Ticker))
        {
            return PortfolioTransactionValidationResult.Fail("ticker", "Argument 'ticker' is required for trade transactions.");
        }

        if (!StorableTextValidator.IsStorableText(input.Ticker))
        {
            return PortfolioTransactionValidationResult.Fail("ticker", "Argument 'ticker' contains U+0000 or an unpaired surrogate.");
        }

        if (!input.Quantity.HasValue)
        {
            return PortfolioTransactionValidationResult.Fail("quantity", "Argument 'quantity' is required for trade transactions.");
        }

        if (!TryRoundAndCheckMin(input.Quantity.Value, PortfolioInputLimits.MinTradeQuantity, "quantity", out decimal quantity, out var qtyFail))
        {
            return qtyFail!;
        }

        if (!input.PricePerUnit.HasValue)
        {
            return PortfolioTransactionValidationResult.Fail("pricePerUnit", "Argument 'pricePerUnit' is required for trade transactions.");
        }

        if (!TryRoundAndCheckMin(input.PricePerUnit.Value, PortfolioInputLimits.MinNonNegativeAmount, "pricePerUnit", out decimal pricePerUnit, out var priceFail))
        {
            return priceFail!;
        }

        decimal fee = 0m;
        if (input.Fee.HasValue)
        {
            if (!TryRoundAndCheckMin(input.Fee.Value, PortfolioInputLimits.MinNonNegativeAmount, "fee", out fee, out var feeFail))
            {
                return feeFail!;
            }
        }

        decimal? targetPrice = null;
        if (input.TargetPrice.HasValue)
        {
            if (!TryRoundAndCheckMin(input.TargetPrice.Value, PortfolioInputLimits.MinNonNegativeAmount, "targetPrice", out decimal tp, out var tpFail))
            {
                return tpFail!;
            }

            targetPrice = tp;
        }

        decimal? stopLoss = null;
        if (input.StopLoss.HasValue)
        {
            if (!TryRoundAndCheckMin(input.StopLoss.Value, PortfolioInputLimits.MinNonNegativeAmount, "stopLoss", out decimal sl, out var slFail))
            {
                return slFail!;
            }

            stopLoss = sl;
        }

        return PortfolioTransactionValidationResult.Success(BuildTransaction(
            executedAt: executedAtUtc,
            type: input.Type,
            ticker: input.Ticker,
            quantity: quantity,
            pricePerUnit: pricePerUnit,
            cashAmount: 0m,
            fee: fee,
            currency: input.Currency,
            exchangeRateToUsd: normalizedRate,
            notes: input.Notes,
            targetPrice: targetPrice,
            stopLoss: stopLoss,
            id: input.Id,
            relatedTransactionId: input.RelatedTransactionId));
    }

    private static bool TryRoundAndCheckMin(
        decimal raw,
        decimal minInclusive,
        string field,
        out decimal rounded,
        out PortfolioTransactionValidationResult? failure)
    {
        try
        {
            rounded = RoundStored(raw);
        }
        catch (OverflowException)
        {
            rounded = 0m;
            failure = PortfolioTransactionValidationResult.Fail(
                field,
                string.Create(CultureInfo.InvariantCulture, $"Argument '{field}' exceeds the stored numeric range."));
            return false;
        }

        if (rounded < minInclusive)
        {
            failure = PortfolioTransactionValidationResult.Fail(
                field,
                string.Create(CultureInfo.InvariantCulture, $"Argument '{field}' must be at least {minInclusive:0.######}."));
            return false;
        }

        failure = null;
        return true;
    }
}
