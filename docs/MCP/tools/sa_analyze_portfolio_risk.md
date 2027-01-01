# `sa_analyze_portfolio_risk`

- **Mode**: Read-Only

## Contract & Constraints

Historical risk of the user's saved portfolio over the last lookbackBars daily bars: value at risk and conditional value at risk of the portfolio's one-bar return at confidenceLevel (as positive loss ratios), portfolio volatility, and per holding its weight, marginal and component volatility and tail component of the conditional value at risk. Weights are signed market values in the base currency (baseCurrency, ISO 4217, default JPY) divided by the gross exposure (the sum of the absolute values); shorts are negative; a symbol held long and short is netted. Market valuations use the same transaction-derived rate selection as sa_get_portfolio_summary with default `exchangeRateSource=transactions` (the rates applied by the user's own transactions). `sa_analyze_portfolio_risk` always uses transaction rates (it has no `exchangeRateSource` parameter), so when calling `sa_get_portfolio_summary` with `exchangeRateSource=market`, totals, market values, and ratios can differ between the two tools. Note that in `sa_get_portfolio_summary` `market` mode: there is no age limit on FX bars (a stale bar can be older than the newest transaction rate—check `exchangeRates[].asOf`), the configured FX symbols (`JPY=X`, `EURUSD=X`) must be registered and updated daily (otherwise the transaction rate is used), and `missingMarketRates` lists only looked-up currencies with no usable close (the union of held currencies and the requested base has size <=1 for a single-currency portfolio, which triggers no FX lookup). A holding rejected before exposure admission (no stored price or no accepted valuation) is listed in excludedSymbols and excluded from gross/net exposure as well as risk figures. A holding excluded later for inadequate return data retains its admitted gross/net exposure. All figures are per daily bar, not annualized, from simple returns on the bars every held symbol shares; volatility uses the sample covariance (N-1). The definitions are echoed in 'definitions'. Optional benchmark (a symbol) adds the portfolio beta (the weighted sum of the holdings' betas). Historical figures are not forecasts. decimalPlaces (0 to 10, optional) rounds the written exposures, risk figures, weights and volatilities (away from zero at the midpoint); the figures are calculated unrounded, and confidenceLevel is the value you sent, as sent. Read-only.

Every successful response ends with 'exchangeRateSource' ("transactions") and 'exchangeRates' (an array, possibly empty). This is provenance of the actual market-value conversions of admitted holdings, not a list of available or requested rates. Each element has 'currency' (the selected leg's base), 'quoteCurrency', 'rate' (the exact selected transaction-derived decimal, unaffected by decimalPlaces), and 'asOf' (yyyy-MM-dd or null for a missing/default timestamp). A selected rate may be the inverse of an applied transaction rate; a cross through USD can report both directed legs, including the divisor, but no implicit USD identity. The array is deduplicated by directed pair and ordered ordinal ascending by currency, then quoteCurrency. Zero local values, failed conversions/native fallback alone, and cash, realized P&L or unrealized P&L conversions alone do not add legs. A nonzero local market value converted to zero still reports the used leg. Holdings rejected before exposure admission do not contribute legs; later return-data exclusions do not remove those legs. An empty array does not establish that all values were convertible. Error responses are unchanged.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `baseCurrency` | `string` | No | - | ISO 4217 code of the currency the exposures are measured in. Default JPY. |
| `lookbackBars` | `integer` | No | default: `200`, min: `1`, max: `10000` | Daily bars the returns are taken from, newest last. Default 200, maximum 10000. |
| `confidenceLevel` | `number` | No | - | Confidence level of the value at risk, from 0.5 to 0.999. Default 0.95. |
| `benchmark` | `string` | No | - | Optional benchmark symbol; adds the portfolio beta. |
| `decimalPlaces` | `integer` | No | min: `0`, max: `10` | Round every exposure, risk figure, weight and volatility (confidenceLevel is echoed as sent) (0..10, output only). Default: unrounded. |

## Example Call

```json
{
  "baseCurrency": "JPY",
  "lookbackBars": 250,
  "confidenceLevel": 0.95
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/baseCurrency/description`: ISO 4217 code of the currency the exposures are measured in. Default JPY.
- `/inputSchema/properties/lookbackBars/description`: Daily bars the returns are taken from, newest last. Default 200, maximum 10000.
- `/inputSchema/properties/benchmark/description`: Optional benchmark symbol; adds the portfolio beta.
- `/inputSchema/properties/decimalPlaces/description`: Round every exposure, risk figure, weight and volatility (confidenceLevel is echoed as sent) (0..10, output only). Default: unrounded.
