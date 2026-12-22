# `sa_get_portfolio_summary`

- **Mode**: Read-Only

## Contract & Constraints

Returns the user's saved portfolio valued by the application's own valuation: total value, unrealized and realized profit, cash and its ratio, every open position with its latest stored price, market value and unrealized profit in the base currency (baseCurrency, an ISO 4217 code, default JPY), the cash by currency and the exchange rates used. By default (`exchangeRateSource=transactions`) the exchange rates are the ones the user's own transactions applied (the newest per currency and their inverses); nothing is fetched. With `exchangeRateSource=market`, stored daily FX bar closes configured under `AiIntegration:PortfolioMarketRates` (`JPY=X` and `EURUSD=X` by default) override the USD conversion rates of currencies needing conversion (a single-currency or empty portfolio triggers no FX lookup); any configured, needed currency with no usable latest stored close (absent, nonpositive, or a reciprocal which rounds to zero) keeps its transaction rate (if any) and is listed in `missingMarketRates` (always appended after `exchangeRates`, `[]` when none). There is no age limit on FX bars, so a stale FX bar can be older than the newest transaction rate: check `exchangeRates[].asOf` (and `exchangeRates[].source`/`symbol`). Only the latest saved bar is considered, with no earlier-bar or network fallback. Note that with `exchangeRateSource=market`, totals and ratios can differ from `sa_analyze_portfolio_risk` (which always uses transaction rates) and from the GUI. A currency without a rate to the base currency is listed in unconvertedCurrencies and its positions are left out of the base-currency totals (a portfolio that holds a single currency is valued in it unchanged). A position without a stored price is valued at its average cost with no unrealized profit (priceAvailable false). Short positions have a negative market value. Read-only; the file is read as it is. No portfolio saved: portfolioFound false and empty lists. includeClosedPositions true adds closedPositions and includeTransactions true adds transactions, each {totalCount, returnedCount, truncated, items}: closed positions newest exit first (id, ticker, side Long or Short, quantity, entryPrice, exitPrice, entryTime, exitTime, realizedPnL, totalFees; in the currency of the trade, which a closed position does not record), transactions newest first (id, executedAt, type Long, ExitLong, Deposit, Withdrawal, Short or ExitShort, ticker, quantity, pricePerUnit, priceCurrency, cashAmount, fee, commissionCurrency, appliedRate when one was applied; the notes, target price and stop loss of a transaction are never returned). Each list returns at most limit items (default 200 for closed positions, 200 for transactions). The totals above, closedPositionCount and realizedPLByCurrency are always for the whole portfolio. There is no allocation breakdown.

The default rates to USD are JPY=X (CurrencyPerUsd, 1 / close) and EURUSD=X (UsdPerCurrency, close). To add another currency, set AiIntegration:PortfolioMarketRates:AdditionalPairs:<CCY>:{Symbol,Direction}. The code must be three unpadded ASCII letters other than USD, JPY or EUR; the symbol must be well-formed and non-synthetic. Direction must be explicit and is not inferred from the symbol. Duplicates within a config file and invalid effective values fail startup (exit 2) with the setting path. User settings may override appsettings field by field, ignoring case, without changing the existing Jpy/Eur rules.

With `exchangeRateSource=market`, set `includeMarketRateCoverage=true` to return `unconfiguredMarketCurrencies`: the ordinal-sorted, distinct needed currencies without a configured pair. Configured currencies with unusable data appear only in `missingMarketRates`. Omitted/false returns the prior shape; true without market is `INVALID_ARGUMENT`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `baseCurrency` | `string` | No | - | ISO 4217 code of the currency every total is shown in. Default JPY. |
| `includeClosedPositions` | `boolean` | No | - | true adds closedPositions: the closed trades, newest exit first. Default false. |
| `includeTransactions` | `boolean` | No | - | true adds transactions: the saved transaction history, newest first (notes, target price and stop loss are never returned). Default false. |
| `limit` | `integer` | No | min: `1`, max: `200` | Most items per requested list (needs includeClosedPositions or includeTransactions). Default and maximum 200 closed positions and 200 transactions. |
| `includeTransactionIds` | `boolean` | No | - | With includeClosedPositions: add entry and exit transaction ids. |
| `exchangeRateSource` | `string` | No | allowed: `transactions`, `market` | transactions (default) or market (stored FX closes). |
| `includeMarketRateCoverage` | `boolean` | No | Default false; true requires market. | Include unconfiguredMarketCurrencies. |

## Example Call

```json
{
  "baseCurrency": "JPY"
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/baseCurrency/description`: ISO 4217 code of the currency every total is shown in. Default JPY.
- `/inputSchema/properties/includeClosedPositions/description`: true adds closedPositions: the closed trades, newest exit first. Default false.
