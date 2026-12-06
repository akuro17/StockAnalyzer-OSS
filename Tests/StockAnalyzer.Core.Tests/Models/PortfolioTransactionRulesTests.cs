using System;
using System.Collections.Generic;
using System.Globalization;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Models;

public sealed class PortfolioTransactionRulesTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SupportedCurrencies_ContainsUsdJpyEur_AndIsReadOnly()
    {
        Assert.Equal(new[] { CurrencyCode.USD, CurrencyCode.JPY, CurrencyCode.EUR }, PortfolioTransactionRules.SupportedCurrencies);
        Assert.False(PortfolioTransactionRules.SupportedCurrencies is CurrencyCode[]);
        Assert.Throws<NotSupportedException>(() => ((IList<CurrencyCode>)PortfolioTransactionRules.SupportedCurrencies)[0] = CurrencyCode.EUR);
    }

    [Fact]
    public void BuildTransaction_Trade_EnforcesInvariantI1_AndSetsNonUsdRate()
    {
        var executedAt = new DateTimeOffset(2026, 6, 1, 9, 30, 0, TimeSpan.FromHours(9));

        var tx = PortfolioTransactionRules.BuildTransaction(
            executedAt: executedAt,
            type: TransactionType.Long,
            ticker: "7203-T",
            quantity: 100m,
            pricePerUnit: 2500m,
            cashAmount: 999m,
            fee: 150m,
            currency: CurrencyCode.JPY,
            exchangeRateToUsd: 0.0067m,
            notes: "entry",
            targetPrice: 3000m,
            stopLoss: 2200m);

        Assert.Equal(0m, tx.CashAmount);
        Assert.Equal(2500m, tx.PricePerUnit);
        Assert.Equal(tx.PricePerUnit, tx.Price.Amount);
        Assert.Equal(150m, tx.Fee);
        Assert.Equal(tx.Fee, tx.Commission.Amount);
        Assert.Equal(CurrencyCode.JPY, tx.Price.Currency);
        Assert.Equal(CurrencyCode.JPY, tx.Commission.Currency);
        Assert.NotNull(tx.AppliedRate);
        Assert.Equal(CurrencyCode.JPY, tx.AppliedRate!.Value.BaseCurrency);
        Assert.Equal(CurrencyCode.USD, tx.AppliedRate!.Value.QuoteCurrency);
        Assert.Equal(0.0067m, tx.AppliedRate!.Value.Rate);
        Assert.Equal(executedAt.UtcDateTime, tx.AppliedRate!.Value.AsOf);
    }

    [Fact]
    public void BuildTransaction_CashFlow_ClearsTradeFieldsAndFee()
    {
        var executedAt = NowUtc.AddDays(-1);

        var tx = PortfolioTransactionRules.BuildTransaction(
            executedAt: executedAt,
            type: TransactionType.Deposit,
            ticker: "AAPL",
            quantity: 10m,
            pricePerUnit: 150m,
            cashAmount: 50_000m,
            fee: 25m,
            currency: CurrencyCode.USD,
            exchangeRateToUsd: 1.0m,
            notes: "deposit",
            targetPrice: 200m,
            stopLoss: 100m);

        Assert.Null(tx.Ticker);
        Assert.Equal(0m, tx.Quantity);
        Assert.Equal(0m, tx.PricePerUnit);
        Assert.Equal(0m, tx.Fee);
        Assert.Null(tx.TargetPrice);
        Assert.Null(tx.StopLoss);
        Assert.Equal(50_000m, tx.CashAmount);
        Assert.Equal(50_000m, tx.Price.Amount);
        Assert.Equal(0m, tx.Commission.Amount);
        Assert.Equal(CurrencyCode.USD, tx.Price.Currency);
        Assert.Equal(CurrencyCode.USD, tx.Commission.Currency);
        Assert.Null(tx.AppliedRate);
    }

    [Fact]
    public void NormalizeAndValidate_RoundsTo10DecimalsAwayFromZero_AndTruncatesExecutedAtToMicrosecondsUtc()
    {
        // 100ns tick (7th digit = 9) should truncate to microsecond (6 digits), and offset +09:00 becomes UTC.
        var executedAtWithTicks = new DateTimeOffset(2026, 6, 1, 18, 30, 5, 123, TimeSpan.FromHours(9))
            .AddTicks(4569); // .1234569 -> .123456

        var input = new PortfolioTransactionInput(
            Type: TransactionType.Long,
            ExecutedAt: executedAtWithTicks,
            Ticker: "MSFT",
            Currency: CurrencyCode.USD,
            Quantity: 1.00000000005m,       // rounds away from zero at 10th decimal -> 1.0000000001
            PricePerUnit: 100.12345678905m, // -> 100.1234567891
            Fee: 0.00000000005m,            // -> 0.0000000001
            CashAmount: null,
            ExchangeRateToUsd: null,
            Notes: null,
            TargetPrice: 120.00000000005m,  // -> 120.0000000001
            StopLoss: 80.00000000005m);     // -> 80.0000000001

        var result = PortfolioTransactionRules.NormalizeAndValidate(input, NowUtc);

        Assert.True(result.IsValid, result.ErrorMessage);
        var tx = result.Transaction!;
        Assert.Equal(TimeSpan.Zero, tx.ExecutedAt.Offset);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 9, 30, 5, 123, TimeSpan.Zero).AddTicks(4560), tx.ExecutedAt);
        Assert.Equal(1.0000000001m, tx.Quantity);
        Assert.Equal(100.1234567891m, tx.PricePerUnit);
        Assert.Equal(0.0000000001m, tx.Fee);
        Assert.Equal(120.0000000001m, tx.TargetPrice);
        Assert.Equal(80.0000000001m, tx.StopLoss);
    }

    [Fact]
    public void NormalizeAndValidate_RejectsValuesExceeding18IntegerDigits()
    {
        var input = new PortfolioTransactionInput(
            Type: TransactionType.Deposit,
            ExecutedAt: NowUtc.AddMinutes(-1),
            Ticker: null,
            Currency: CurrencyCode.USD,
            Quantity: null,
            PricePerUnit: null,
            Fee: null,
            CashAmount: 1_000_000_000_000_000_000m, // 1e18
            ExchangeRateToUsd: null,
            Notes: null,
            TargetPrice: null,
            StopLoss: null);

        var result = PortfolioTransactionRules.NormalizeAndValidate(input, NowUtc);

        Assert.False(result.IsValid);
        Assert.Equal("cashAmount", result.Field);
    }

    [Theory]
    [InlineData("quantity", "0.0000004")] // rounds to 0 < MinTradeQuantity
    [InlineData("pricePerUnit", "-0.01")]
    [InlineData("fee", "-0.01")]
    [InlineData("targetPrice", "-0.01")]
    [InlineData("stopLoss", "-0.01")]
    public void NormalizeAndValidate_TradeLowerBounds_Enforced(string field, string rawValue)
    {
        decimal dec = decimal.Parse(rawValue, CultureInfo.InvariantCulture);
        var input = new PortfolioTransactionInput(
            Type: TransactionType.Long,
            ExecutedAt: NowUtc.AddMinutes(-1),
            Ticker: "AAPL",
            Currency: CurrencyCode.USD,
            Quantity: field == "quantity" ? dec : 1m,
            PricePerUnit: field == "pricePerUnit" ? dec : 100m,
            Fee: field == "fee" ? dec : 0m,
            CashAmount: null,
            ExchangeRateToUsd: null,
            Notes: null,
            TargetPrice: field == "targetPrice" ? dec : null,
            StopLoss: field == "stopLoss" ? dec : null);

        var result = PortfolioTransactionRules.NormalizeAndValidate(input, NowUtc);

        Assert.False(result.IsValid);
        Assert.Equal(field, result.Field);
    }

    [Fact]
    public void NormalizeAndValidate_RejectsMixedTradeAndCashFlowFields()
    {
        var tradeWithCash = new PortfolioTransactionInput(
            TransactionType.Long, NowUtc.AddMinutes(-1), "AAPL", CurrencyCode.USD,
            1m, 100m, null, 50m, null, null, null, null);
        Assert.Equal("cashAmount", PortfolioTransactionRules.NormalizeAndValidate(tradeWithCash, NowUtc).Field);

        var cashWithTicker = new PortfolioTransactionInput(
            TransactionType.Deposit, NowUtc.AddMinutes(-1), "AAPL", CurrencyCode.USD,
            null, null, null, 100m, null, null, null, null);
        Assert.Equal("ticker", PortfolioTransactionRules.NormalizeAndValidate(cashWithTicker, NowUtc).Field);

        var cashWithQuantity = new PortfolioTransactionInput(
            TransactionType.Deposit, NowUtc.AddMinutes(-1), null, CurrencyCode.USD,
            1m, null, null, 100m, null, null, null, null);
        Assert.Equal("quantity", PortfolioTransactionRules.NormalizeAndValidate(cashWithQuantity, NowUtc).Field);
    }

    [Fact]
    public void NormalizeAndValidate_EnforcesCurrencyAndExchangeRateRules()
    {
        var usdWithRate = new PortfolioTransactionInput(
            TransactionType.Deposit, NowUtc.AddMinutes(-1), null, CurrencyCode.USD,
            null, null, null, 100m, 1.0m, null, null, null);
        Assert.Equal("exchangeRateToUsd", PortfolioTransactionRules.NormalizeAndValidate(usdWithRate, NowUtc).Field);

        var jpyWithoutRate = new PortfolioTransactionInput(
            TransactionType.Deposit, NowUtc.AddMinutes(-1), null, CurrencyCode.JPY,
            null, null, null, 1000m, null, null, null, null);
        Assert.Equal("exchangeRateToUsd", PortfolioTransactionRules.NormalizeAndValidate(jpyWithoutRate, NowUtc).Field);

        var gbpUnsupported = new PortfolioTransactionInput(
            TransactionType.Deposit, NowUtc.AddMinutes(-1), null, new CurrencyCode("GBP"),
            null, null, null, 100m, 1.25m, null, null, null);
        Assert.Equal("currency", PortfolioTransactionRules.NormalizeAndValidate(gbpUnsupported, NowUtc).Field);
    }

    [Fact]
    public void NormalizeAndValidate_RejectsFutureTimestampAndInvalidNotes()
    {
        var future = new PortfolioTransactionInput(
            TransactionType.Deposit, NowUtc.AddSeconds(1), null, CurrencyCode.USD,
            null, null, null, 100m, null, null, null, null);
        Assert.Equal("executedAt", PortfolioTransactionRules.NormalizeAndValidate(future, NowUtc).Field);

        var whitespaceNotes = new PortfolioTransactionInput(
            TransactionType.Deposit, NowUtc.AddSeconds(-1), null, CurrencyCode.USD,
            null, null, null, 100m, null, "   ", null, null);
        Assert.Equal("notes", PortfolioTransactionRules.NormalizeAndValidate(whitespaceNotes, NowUtc).Field);

        var nulNotes = new PortfolioTransactionInput(
            TransactionType.Deposit, NowUtc.AddSeconds(-1), null, CurrencyCode.USD,
            null, null, null, 100m, null, "a\0b", null, null);
        Assert.Equal("notes", PortfolioTransactionRules.NormalizeAndValidate(nulNotes, NowUtc).Field);

        var surrogateNotes = new PortfolioTransactionInput(
            TransactionType.Deposit, NowUtc.AddSeconds(-1), null, CurrencyCode.USD,
            null, null, null, 100m, null, "\uD800", null, null);
        Assert.Equal("notes", PortfolioTransactionRules.NormalizeAndValidate(surrogateNotes, NowUtc).Field);
    }

    [Theory]
    [InlineData("2026-06-01T09:30:00Z", true)]
    [InlineData("2026-06-01T09:30:00.1234567+09:00", true)]
    [InlineData("2026-06-01T09:30:00.1-05:00", true)]
    [InlineData("2026-06-01T09:30:00", false)]
    [InlineData("2026-06-01 09:30:00Z", false)]
    [InlineData("2026-06-01T09:30:00.12345678Z", false)]
    [InlineData("2026-06-01", false)]
    public void TryParseExecutedAtWithOffset_EnforcesContract(string text, bool expected)
    {
        bool actual = PortfolioTransactionRules.TryParseExecutedAtWithOffset(text, out _);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void StorableTextValidator_ValidatesUtf16AndNul()
    {
        Assert.True(StorableTextValidator.IsStorableText("hello 日本語 🚀"));
        Assert.False(StorableTextValidator.IsStorableText("a\0b"));
        Assert.False(StorableTextValidator.IsStorableText(new string(new[] { '\uD800' })));
        Assert.False(StorableTextValidator.IsStorableText(new string(new[] { '\uDC00' })));
    }
}
