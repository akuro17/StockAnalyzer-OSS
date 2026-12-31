using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Exception raised by <see cref="NumericInterchangeBoundary"/> when exact numeric storage validation fails
/// (including checked arithmetic overflow mapped to <see cref="NumericInterchangeBoundary.DecimalOverflowErrorCode"/>).
/// </summary>
public sealed class NumericInterchangeException : InvalidOperationException
{
    public string ErrorCode { get; }

    public NumericInterchangeException(string errorCode, string message, Exception? inner = null)
        : base(message, inner)
    {
        ErrorCode = errorCode;
    }
}

/// <summary>
/// Separate boundary validator and storage adapter enforcing exact decimal interchange guarantees
/// (checked range/product overflow, midpoint away-from-zero rounding, negative-zero canonicalization,
/// non-finite floating input rejection, FX imputation refusal, and pre/post-rounding OHLC invariants)
/// while delegating stored conversion to <see cref="UserPortfolioRepository.ToStoredDecimal"/> without
/// altering its exception or return semantics.
/// </summary>
public static class NumericInterchangeBoundary
{
    public const string DecimalOverflowErrorCode = "DECIMAL_OVERFLOW";
    public const int StoredPrecision = 28;
    public const int StoredScale = 10;

    /// <summary>Largest positive magnitude representable in <c>DECIMAL(28,10)</c>: <c>10^18 - 10^-10</c>.</summary>
    public static decimal MaxRepresentableStoredMagnitude => 999999999999999999.9999999999m;

    /// <summary>Normalizes negative zero (<c>-0m</c>) to canonical positive zero solely within this adapter representation.</summary>
    public static decimal NormalizeNegativeZero(decimal value) => value == 0m ? 0m : value;

    public static string FormatCanonicalDecimal(decimal value)
    {
        decimal normalized = NormalizeNegativeZero(value);
        return normalized == 0m
            ? "0"
            : normalized.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    public static decimal RoundAwayFromZero(decimal value, int scale)
    {
        if (scale < 0 || scale > 28)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), "Scale must be between 0 and 28.");
        }

        return NormalizeNegativeZero(Math.Round(value, scale, MidpointRounding.AwayFromZero));
    }

    public static decimal ToCanonicalStoredDecimal(decimal value)
    {
        try
        {
            return NormalizeNegativeZero(UserPortfolioRepository.ToStoredDecimal(value));
        }
        catch (OverflowException ex)
        {
            throw new NumericInterchangeException(
                DecimalOverflowErrorCode,
                $"Value exceeds stored DECIMAL({StoredPrecision},{StoredScale}) range.",
                ex);
        }
    }

    public static decimal ParseExactAndNormalizeStored(string exactDecimalText)
    {
        if (string.IsNullOrEmpty(exactDecimalText)
            || !string.Equals(exactDecimalText, exactDecimalText.Trim(), StringComparison.Ordinal))
        {
            throw new FormatException("Exact decimal text must be non-empty without surrounding whitespace.");
        }

        decimal parsed;
        try
        {
            parsed = decimal.Parse(
                exactDecimalText,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture);
        }
        catch (OverflowException ex)
        {
            throw new NumericInterchangeException(
                DecimalOverflowErrorCode,
                $"Exact decimal input exceeds C# decimal boundary for DECIMAL({StoredPrecision},{StoredScale}).",
                ex);
        }

        return ToCanonicalStoredDecimal(parsed);
    }

    public static decimal DecimalFromFloatingInput(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException("Non-finite double values (NaN or Infinity) are rejected before decimal conversion.", nameof(value));
        }

        try
        {
            return ToCanonicalStoredDecimal(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
        }
        catch (OverflowException ex)
        {
            throw new NumericInterchangeException(
                DecimalOverflowErrorCode,
                "Floating input magnitude overflows C# decimal representation.",
                ex);
        }
    }

    public static decimal DecimalFromFloatingInput(float value)
    {
        if (!float.IsFinite(value))
        {
            throw new ArgumentException("Non-finite float values (NaN or Infinity) are rejected before decimal conversion.", nameof(value));
        }

        try
        {
            return ToCanonicalStoredDecimal(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
        }
        catch (OverflowException ex)
        {
            throw new NumericInterchangeException(
                DecimalOverflowErrorCode,
                "Floating input magnitude overflows C# decimal representation.",
                ex);
        }
    }

    public static decimal CheckedMultiplyForStorage(decimal left, decimal right)
    {
        decimal product;
        try
        {
            checked
            {
                product = left * right;
            }
        }
        catch (OverflowException ex)
        {
            throw new NumericInterchangeException(
                DecimalOverflowErrorCode,
                "Checked decimal product overflowed before storage publication.",
                ex);
        }

        return ToCanonicalStoredDecimal(product);
    }

    public static decimal RequireConversionRate(ExchangeRate? rate, CurrencyCode fromCurrency, CurrencyCode toCurrency)
    {
        if (fromCurrency == toCurrency)
        {
            return 1m;
        }

        if (rate is not { } fx
            || fx.BaseCurrency != fromCurrency
            || fx.QuoteCurrency != toCurrency
            || fx.Rate <= 0m)
        {
            throw new InvalidOperationException(
                $"Missing or invalid FX rate from '{fromCurrency.Value}' to '{toCurrency.Value}'; missing FX rates are never imputed.");
        }

        return ToCanonicalStoredDecimal(fx.Rate);
    }

    public static (decimal Open, decimal High, decimal Low, decimal Close) ValidateOhlcBoundary(
        decimal open, decimal high, decimal low, decimal close)
    {
        EnsureOhlcOrder(open, high, low, close, "before rounding");

        decimal sOpen = ToCanonicalStoredDecimal(open);
        decimal sHigh = ToCanonicalStoredDecimal(high);
        decimal sLow = ToCanonicalStoredDecimal(low);
        decimal sClose = ToCanonicalStoredDecimal(close);

        EnsureOhlcOrder(sOpen, sHigh, sLow, sClose, "after rounding");
        return (sOpen, sHigh, sLow, sClose);
    }

    public static (decimal Open, decimal High, decimal Low, decimal Close) ValidateOhlcBoundaryFromFloats(
        double open, double high, double low, double close)
    {
        decimal dOpen = DecimalFromFloatingInput(open);
        decimal dHigh = DecimalFromFloatingInput(high);
        decimal dLow = DecimalFromFloatingInput(low);
        decimal dClose = DecimalFromFloatingInput(close);

        EnsureOhlcOrder(dOpen, dHigh, dLow, dClose, "after float narrowing");
        return (dOpen, dHigh, dLow, dClose);
    }

    public static void ValidatePortfolioBatch(Portfolio portfolio, bool validatePositionNotionalProduct = false)
    {
        ArgumentNullException.ThrowIfNull(portfolio);

        _ = ToCanonicalStoredDecimal(portfolio.CashBalance);
        foreach (KeyValuePair<CurrencyCode, decimal> balance in portfolio.CashBalances)
        {
            _ = ToCanonicalStoredDecimal(balance.Value);
        }

        foreach (Position pos in portfolio.Positions.Values)
        {
            _ = ToCanonicalStoredDecimal(pos.Quantity);
            _ = ToCanonicalStoredDecimal(pos.AverageCostPerUnit);
            _ = ToCanonicalStoredDecimal(pos.AverageCost.Amount);
            if (validatePositionNotionalProduct)
            {
                _ = CheckedMultiplyForStorage(pos.Quantity, pos.AverageCostPerUnit);
            }
        }

        foreach (Transaction tx in portfolio.History)
        {
            _ = ToCanonicalStoredDecimal(tx.Quantity);
            _ = ToCanonicalStoredDecimal(tx.PricePerUnit);
            _ = ToCanonicalStoredDecimal(tx.CashAmount);
            _ = ToCanonicalStoredDecimal(tx.Fee);
            if (tx.TargetPrice.HasValue) _ = ToCanonicalStoredDecimal(tx.TargetPrice.Value);
            if (tx.StopLoss.HasValue) _ = ToCanonicalStoredDecimal(tx.StopLoss.Value);
            _ = ToCanonicalStoredDecimal(tx.Price.Amount);
            _ = ToCanonicalStoredDecimal(tx.Commission.Amount);
            if (tx.AppliedRate is { } fx)
            {
                if (fx.Rate <= 0m)
                {
                    throw new InvalidOperationException("Transaction exchange rate must be positive.");
                }
                _ = ToCanonicalStoredDecimal(fx.Rate);
            }
        }
    }

    public static async ValueTask SavePortfolioValidatedAsync(
        UserPortfolioRepository repository,
        Portfolio portfolio,
        bool validatePositionNotionalProduct = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ValidatePortfolioBatch(portfolio, validatePositionNotionalProduct);
        await repository.SavePortfolioAsync(portfolio, ct).ConfigureAwait(false);
    }

    private static void EnsureOhlcOrder(decimal open, decimal high, decimal low, decimal close, string stage)
    {
        decimal minOc = Math.Min(open, close);
        decimal maxOc = Math.Max(open, close);
        if (low > minOc || maxOc > high)
        {
            throw new InvalidDataException(
                $"OHLC boundary invariant Low <= min(Open,Close) <= max(Open,Close) <= High violated {stage} (O={open}, H={high}, L={low}, C={close}).");
        }
    }
}
