using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// Quote direction of a configured FX daily bar close <c>c</c> used to obtain the currency's rate to USD.
/// A wrong but well-formed direction (for example <see cref="UsdPerCurrency"/> on <c>JPY=X</c>) cannot be detected automatically;
/// for <c>USDJPY=X</c> (yen per 1 USD) the direction stays <see cref="CurrencyPerUsd"/>.
/// </summary>
public enum PortfolioFxQuoteDirection
{
    /// <summary>Bar close is units of the currency per 1 USD (for example <c>JPY=X</c> or <c>USDJPY=X</c>): rate to USD is <c>1 / c</c>.</summary>
    CurrencyPerUsd,

    /// <summary>Bar close is USD per 1 unit of the currency (for example <c>EURUSD=X</c>): rate to USD is <c>c</c>.</summary>
    UsdPerCurrency,
}

/// <summary>Daily FX bar symbol and quote direction for one non-USD currency under <see cref="PortfolioMarketRateSettings"/>.</summary>
public sealed class PortfolioMarketRatePairSettings
{
    public string Symbol { get; set; } = string.Empty;

    public PortfolioFxQuoteDirection Direction { get; set; }
}

/// <summary>
/// Configured FX daily bar symbols for <c>sa_get_portfolio_summary</c> <c>exchangeRateSource=market</c>,
/// bound from <c>AiIntegration:PortfolioMarketRates</c>.
/// A wrong but well-formed <see cref="PortfolioFxQuoteDirection"/> cannot be detected at start-up (for <c>USDJPY=X</c> the direction stays <see cref="PortfolioFxQuoteDirection.CurrencyPerUsd"/>).
/// </summary>
public sealed class PortfolioMarketRateSettings
{
    public const string SectionName = "AiIntegration:PortfolioMarketRates";

    public PortfolioMarketRatePairSettings Jpy { get; set; } = new()
    {
        Symbol = "JPY=X",
        Direction = PortfolioFxQuoteDirection.CurrencyPerUsd,
    };

    public PortfolioMarketRatePairSettings Eur { get; set; } = new()
    {
        Symbol = "EURUSD=X",
        Direction = PortfolioFxQuoteDirection.UsdPerCurrency,
    };

    /// <summary>Additional non-USD pairs, keyed by the canonical currency code after startup validation.</summary>
    public IReadOnlyDictionary<CurrencyCode, PortfolioMarketRatePairSettings> AdditionalPairs { get; init; }
        = FrozenDictionary<CurrencyCode, PortfolioMarketRatePairSettings>.Empty;

    public bool TryGetPair(CurrencyCode currency, [NotNullWhen(true)] out PortfolioMarketRatePairSettings? pair)
    {
        if (currency == CurrencyCode.JPY)
        {
            pair = Jpy;
            return true;
        }

        if (currency == CurrencyCode.EUR)
        {
            pair = Eur;
            return true;
        }

        return AdditionalPairs.TryGetValue(currency, out pair);
    }
}
