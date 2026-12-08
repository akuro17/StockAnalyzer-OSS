using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Services;

/// <summary>The one definition of which exchange rates a portfolio valuation uses: the rates the user's own transactions applied, newest first.</summary>
public static class PortfolioExchangeRates
{
    /// <summary>
    /// For every currency the newest rate that names it as its base: each applied rate and its inverse, scanning <paramref name="history"/> from newest to oldest
    /// (the first rate found for a currency wins). Nothing is fetched; a currency without a rate has no entry.
    /// </summary>
    public static IReadOnlyDictionary<CurrencyCode, ExchangeRate> ExtractLatest(IReadOnlyList<Transaction> history)
    {
        var rates = new Dictionary<CurrencyCode, ExchangeRate>();
        for (int i = history.Count - 1; i >= 0; i--)
        {
            if (history[i].AppliedRate is not { } rate)
            {
                continue;
            }

            rates.TryAdd(rate.BaseCurrency, rate);
            ExchangeRate inverse = rate.Inverse();
            rates.TryAdd(inverse.BaseCurrency, inverse);
        }

        return rates;
    }

    /// <summary>
    /// Overlays stored market FX rates (<paramref name="marketRatesToUsd"/>, each naming a unique non-USD base currency to USD) on top of
    /// <paramref name="transactionRates"/> without mutating either input. If <paramref name="transactionRates"/> holds a cached <c>USD</c> inverse
    /// whose quote currency was overridden by a market rate, that stale <c>USD</c> entry is removed so USD crosses through the fresh market rate instead.
    /// </summary>
    public static IReadOnlyDictionary<CurrencyCode, ExchangeRate> ApplyMarketRates(
        IReadOnlyDictionary<CurrencyCode, ExchangeRate> transactionRates,
        IReadOnlyList<ExchangeRate> marketRatesToUsd)
    {
        ArgumentNullException.ThrowIfNull(transactionRates);
        ArgumentNullException.ThrowIfNull(marketRatesToUsd);

        var overridden = new HashSet<CurrencyCode>();
        for (int i = 0; i < marketRatesToUsd.Count; i++)
        {
            ExchangeRate rate = marketRatesToUsd[i];
            if (rate.QuoteCurrency != CurrencyCode.USD || rate.BaseCurrency == CurrencyCode.USD)
            {
                throw new ArgumentException("Each market rate must convert a non-USD base currency to USD.", nameof(marketRatesToUsd));
            }

            if (!overridden.Add(rate.BaseCurrency))
            {
                throw new ArgumentException($"Duplicate market rate for base currency {rate.BaseCurrency}.", nameof(marketRatesToUsd));
            }
        }

        var merged = new Dictionary<CurrencyCode, ExchangeRate>(transactionRates);
        for (int i = 0; i < marketRatesToUsd.Count; i++)
        {
            ExchangeRate rate = marketRatesToUsd[i];
            merged[rate.BaseCurrency] = rate;
        }

        if (merged.TryGetValue(CurrencyCode.USD, out ExchangeRate usdRate) && overridden.Contains(usdRate.QuoteCurrency))
        {
            merged.Remove(CurrencyCode.USD);
        }

        return merged;
    }
}
