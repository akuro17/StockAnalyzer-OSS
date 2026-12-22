using System.Text.Json;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Limits;
using static StockAnalyzer.McpServer.Tools.PortfolioToolSupport;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_get_portfolio_summary: the saved portfolio valued at the latest stored prices in one base currency, by the application's own valuation (<c>PortfolioManager.Evaluate</c>).
/// Read-only: the files are read as they are, nothing is recovered, created or written.
/// </summary>
internal sealed class GetPortfolioSummaryTool : IMcpTool, IComponentBoundedArgumentSearch
{
    private const string IncludeClosedPositionsArgument = "includeClosedPositions";
    private const string IncludeTransactionsArgument = "includeTransactions";
    private const string LimitArgument = "limit";
    private const string IncludeTransactionIdsArgument = "includeTransactionIds";
    private const string ExchangeRateSourceArgument = "exchangeRateSource";
    private const string TransactionsExchangeRateSource = "transactions";
    private const string MarketExchangeRateSource = "market";
    private const string IncludeMarketRateCoverageArgument = "includeMarketRateCoverage";

    private readonly IReadOnlyPortfolioSource _source;
    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly McpLimits _limits;
    private readonly PortfolioMarketRateSettings _marketRateSettings;

    public GetPortfolioSummaryTool(
        IReadOnlyPortfolioSource source,
        IReadOnlyStockAnalyzerGateway gateway,
        McpLimits limits,
        PortfolioMarketRateSettings? marketRateSettings = null)
    {
        _source = source;
        _gateway = gateway;
        _limits = limits;
        _marketRateSettings = marketRateSettings ?? new PortfolioMarketRateSettings();
    }

    public string Name => "sa_get_portfolio_summary";

    public string Description =>
        $"Returns the saved portfolio's valuation, cash balances, open positions in {BaseCurrencyArgument} (default JPY), exchange rates, and optional closedPositions/transactions history (limit default {_limits.MaxReturnedClosedPositions}/{_limits.MaxReturnedTransactions}). Read-only. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    bool IComponentBoundedArgumentSearch.RequiresComponentBoundary(string argumentName)
        => argumentName == IncludeMarketRateCoverageArgument;

    public string? CompactUsageHint => "Pass a smaller limit, or set includeClosedPositions / includeTransactions to false.";

    public string? ExampleArgumentsJson => "{\"baseCurrency\":\"JPY\"}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(BaseCurrencyArgument, "ISO 4217 currency for totals. Default JPY.")
        .Boolean(IncludeClosedPositionsArgument, "Add closedPositions: the closed trades, newest exit first. Default false.")
        .Boolean(IncludeTransactionsArgument, "Add saved transactions, newest first; excludes notes,target price,stop loss. Default false.")
        .Integer(LimitArgument, $"Items per list (requires includeClosedPositions or includeTransactions). Default/max {_limits.MaxReturnedClosedPositions} closed positions and {_limits.MaxReturnedTransactions} transactions.", minimum: 1, maximum: Math.Max(_limits.MaxReturnedClosedPositions, _limits.MaxReturnedTransactions))
        .Boolean(IncludeTransactionIdsArgument, "With includeClosedPositions: add entry and exit transaction ids.")
        .String(ExchangeRateSourceArgument, "transactions (default) or market (stored FX closes).", allowedValues: new[] { "transactions", "market" })
        .Boolean(IncludeMarketRateCoverageArgument, "With exchangeRateSource=market: also list the needed currencies without a configured market pair. Default false.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        CurrencyCode baseCurrency = ReadBaseCurrency(arguments);
        (int? closedLimit, int? transactionLimit, bool includeTransactionIds) = ReadHistoryRequest(arguments);
        bool useMarketRates = ReadExchangeRateSource(arguments);
        bool includeCoverage = ToolArgs.Boolean(arguments, IncludeMarketRateCoverageArgument) ?? false;
        if (includeCoverage && !useMarketRates)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{IncludeMarketRateCoverageArgument}' requires {ExchangeRateSourceArgument}='{MarketExchangeRateSource}'.",
                IncludeMarketRateCoverageArgument);
        }

        PortfolioReadResult read = await LoadAsync(_source, cancellationToken).ConfigureAwait(false);
        Portfolio portfolio = read.Portfolio;
        Dictionary<string, LatestPrice> latest = await LatestPricesAsync(_gateway, portfolio.Positions.Values.Select(p => p.Ticker), cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<CurrencyCode, ExchangeRate> transactionRates = PortfolioExchangeRates.ExtractLatest(portfolio.History);
        IReadOnlyDictionary<CurrencyCode, ExchangeRate> rates = transactionRates;
        Dictionary<CurrencyCode, string>? marketSymbols = null;
        List<string>? missingMarketRates = null;
        List<string>? unconfiguredMarketCurrencies = null;
        if (useMarketRates)
        {
            (rates, marketSymbols, missingMarketRates, unconfiguredMarketCurrencies) =
                await ResolveMarketRatesAsync(portfolio, baseCurrency, transactionRates, includeCoverage, cancellationToken).ConfigureAwait(false);
        }

        PortfolioEvaluationResult evaluation = new PortfolioManager().Evaluate(
            portfolio, latest.ToDictionary(p => p.Key, p => p.Value.Close, StringComparer.OrdinalIgnoreCase), rates, baseCurrency);

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean("portfolioFound", read.Found);
            writer.WriteString(BaseCurrencyArgument, baseCurrency.Value);
            writer.WriteStartObject("metrics");
            ToolJson.WriteNullableNumber(writer, "totalValue", evaluation.Metrics.TotalValue);
            ToolJson.WriteNullableNumber(writer, "totalUnrealizedPL", evaluation.Metrics.TotalUnrealizedPL);
            ToolJson.WriteNullableNumber(writer, "totalRealizedPL", evaluation.Metrics.TotalRealizedPL);
            ToolJson.WriteNullableNumber(writer, "cashBalance", evaluation.Metrics.CashBalance);
            ToolJson.WriteNullableNumber(writer, "cashRatioPercent", evaluation.Metrics.CashRatio);
            writer.WriteEndObject();

            writer.WriteStartArray("cashBalances");
            foreach ((CurrencyCode currency, decimal amount) in portfolio.CashBalances.OrderBy(c => c.Key.Value, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("currency", currency.Value);
                writer.WriteNumber("amount", amount);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteStartArray("positions");
            foreach ((string key, Position position) in portfolio.Positions.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                bool priced = latest.TryGetValue(position.Ticker, out LatestPrice price);
                bool converted = evaluation.PositionValues.TryGetValue(key, out decimal valueInBase);
                writer.WriteStartObject();
                writer.WriteString("ticker", position.Ticker);
                writer.WriteBoolean("isShort", position.IsShort);
                writer.WriteNumber("quantity", position.Quantity);
                writer.WriteNumber("averageCostPerUnit", position.AverageCostPerUnit);
                writer.WriteString("costCurrency", position.AverageCost.Currency.Value);
                writer.WriteBoolean("priceAvailable", priced);
                ToolJson.WriteNullableNumber(writer, "latestPrice", priced ? price.Close : null);
                if (priced)
                {
                    writer.WriteString("latestPriceDate", ToolJson.FormatDate(price.Date));
                }

                writer.WriteBoolean("convertedToBase", converted);
                ToolJson.WriteNullableNumber(writer, "marketValueInBase", converted ? valueInBase : null);
                ToolJson.WriteNullableNumber(writer, "unrealizedPLInBase", converted && evaluation.PositionPLs.TryGetValue(key, out decimal pl) ? pl : null);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteNumber("closedPositionCount", portfolio.ClosedPositions.Count);
            writer.WriteStartArray("realizedPLByCurrency");
            foreach ((CurrencyCode currency, decimal amount) in (portfolio.RealizedPnLByCurrency ?? new Dictionary<CurrencyCode, decimal>()).OrderBy(c => c.Key.Value, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("currency", currency.Value);
                writer.WriteNumber("amount", amount);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteStartArray("unconvertedCurrencies");
            foreach (CurrencyCode currency in evaluation.UnconvertedCurrencies ?? Array.Empty<CurrencyCode>())
            {
                writer.WriteStringValue(currency.Value);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("exchangeRates");
            foreach (ExchangeRate rate in rates.Values.OrderBy(r => r.BaseCurrency.Value, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("baseCurrency", rate.BaseCurrency.Value);
                writer.WriteString("quoteCurrency", rate.QuoteCurrency.Value);
                writer.WriteNumber("rate", rate.Rate);
                writer.WriteString("asOf", ToolJson.FormatDate(rate.AsOf));
                if (useMarketRates)
                {
                    if (rate.QuoteCurrency == CurrencyCode.USD
                        && marketSymbols is not null
                        && marketSymbols.TryGetValue(rate.BaseCurrency, out string? fxSymbol))
                    {
                        writer.WriteString("source", "market");
                        writer.WriteString("symbol", fxSymbol);
                    }
                    else
                    {
                        writer.WriteString("source", "transaction");
                    }
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            if (useMarketRates)
            {
                writer.WriteStartArray("missingMarketRates");
                if (missingMarketRates is not null)
                {
                    foreach (string currency in missingMarketRates)
                    {
                        writer.WriteStringValue(currency);
                    }
                }

                writer.WriteEndArray();
            }

            if (unconfiguredMarketCurrencies is not null)
            {
                writer.WriteStartArray("unconfiguredMarketCurrencies");
                foreach (string currency in unconfiguredMarketCurrencies)
                {
                    writer.WriteStringValue(currency);
                }
                writer.WriteEndArray();
            }

            if (closedLimit is { } closed)
            {
                PortfolioHistoryJson.WriteClosedPositions(writer, portfolio.ClosedPositions, closed, includeTransactionIds);
            }

            if (transactionLimit is { } transactions)
            {
                PortfolioHistoryJson.WriteTransactions(writer, portfolio.History, transactions);
            }

            writer.WriteEndObject();
        });
    }

    /// <summary>
    /// Reads <c>includeClosedPositions</c>, <c>includeTransactions</c> and <c>limit</c> before anything is loaded. Each is the number of items its list returns, or null when the list was not asked for.
    /// <c>limit</c> must be 1 or more (INVALID_ARGUMENT) and no larger than the limit of every list asked for (LIMIT_EXCEEDED); without a list it has nothing to limit (INVALID_ARGUMENT).
    /// </summary>
    private (int? ClosedPositions, int? Transactions, bool IncludeTransactionIds) ReadHistoryRequest(JsonElement arguments)
    {
        bool closed = ToolArgs.Boolean(arguments, IncludeClosedPositionsArgument) ?? false;
        bool transactions = ToolArgs.Boolean(arguments, IncludeTransactionsArgument) ?? false;
        bool transactionIds = ToolArgs.Boolean(arguments, IncludeTransactionIdsArgument) ?? false;
        if (transactionIds && !closed)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{IncludeTransactionIdsArgument}' adds ids to the list of {IncludeClosedPositionsArgument} and has no effect without it.",
                IncludeTransactionIdsArgument,
                $"Set {IncludeClosedPositionsArgument} to true, or omit {IncludeTransactionIdsArgument}.");
        }

        if (ToolArgs.Integer(arguments, LimitArgument) is null)
        {
            return (closed ? _limits.MaxReturnedClosedPositions : null, transactions ? _limits.MaxReturnedTransactions : null, transactionIds);
        }

        if (!closed && !transactions)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"'{LimitArgument}' limits the lists of {IncludeClosedPositionsArgument} and {IncludeTransactionsArgument} and has no effect without one of them.",
                LimitArgument,
                $"Set {IncludeClosedPositionsArgument} or {IncludeTransactionsArgument} to true, or omit {LimitArgument}.");
        }

        int largest = Math.Min(closed ? _limits.MaxReturnedClosedPositions : int.MaxValue, transactions ? _limits.MaxReturnedTransactions : int.MaxValue);
        int limit = ToolArgs.PositiveWithin(arguments, LimitArgument, largest, largest);
        return (closed ? limit : null, transactions ? limit : null, transactionIds);
    }

    private static bool ReadExchangeRateSource(JsonElement arguments)
    {
        string? source = ToolArgs.String(arguments, ExchangeRateSourceArgument);
        if (source is null || string.Equals(source, TransactionsExchangeRateSource, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(source, MarketExchangeRateSource, StringComparison.Ordinal))
        {
            return true;
        }

        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"'{ExchangeRateSourceArgument}' must be '{TransactionsExchangeRateSource}' or '{MarketExchangeRateSource}'.",
            ExchangeRateSourceArgument,
            $"Pass '{TransactionsExchangeRateSource}' or '{MarketExchangeRateSource}'.");
    }

    private async Task<(IReadOnlyDictionary<CurrencyCode, ExchangeRate> Rates, Dictionary<CurrencyCode, string> MarketSymbols, List<string> MissingMarketRates, List<string>? UnconfiguredMarketCurrencies)> ResolveMarketRatesAsync(
        Portfolio portfolio,
        CurrencyCode baseCurrency,
        IReadOnlyDictionary<CurrencyCode, ExchangeRate> transactionRates,
        bool includeCoverage,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<CurrencyCode> needed = PortfolioManager.CurrenciesNeedingUsdRate(portfolio, baseCurrency);
        var configuredLookups = new List<(CurrencyCode Currency, PortfolioMarketRatePairSettings Pair)>();
        List<string>? unconfigured = includeCoverage ? new List<string>() : null;
        foreach (CurrencyCode currency in needed)
        {
            if (_marketRateSettings.TryGetPair(currency, out var pair))
            {
                configuredLookups.Add((currency, pair));
            }
            else
            {
                unconfigured?.Add(currency.Value);
            }
        }

        var marketRates = new List<ExchangeRate>();
        var marketSymbols = new Dictionary<CurrencyCode, string>();
        var missing = new List<string>();
        if (configuredLookups.Count == 0)
        {
            return (transactionRates, marketSymbols, missing, unconfigured);
        }

        Dictionary<string, LatestPrice> latestFx = await LatestPricesAsync(
            _gateway,
            configuredLookups.Select(item => item.Pair.Symbol),
            cancellationToken).ConfigureAwait(false);

        foreach ((CurrencyCode currency, PortfolioMarketRatePairSettings pair) in configuredLookups)
        {
            if (!latestFx.TryGetValue(pair.Symbol, out LatestPrice fxBar) || fxBar.Close <= 0m)
            {
                missing.Add(currency.Value);
                continue;
            }

            decimal rateToUsd = pair.Direction == PortfolioFxQuoteDirection.CurrencyPerUsd
                ? 1m / fxBar.Close
                : fxBar.Close;
            if (rateToUsd <= 0m)
            {
                missing.Add(currency.Value);
                continue;
            }

            marketRates.Add(new ExchangeRate(currency, CurrencyCode.USD, rateToUsd, fxBar.Date));
            marketSymbols[currency] = pair.Symbol;
        }

        IReadOnlyDictionary<CurrencyCode, ExchangeRate> merged = marketRates.Count == 0
            ? transactionRates
            : PortfolioExchangeRates.ApplyMarketRates(transactionRates, marketRates);
        return (merged, marketSymbols, missing, unconfigured);
    }
}
