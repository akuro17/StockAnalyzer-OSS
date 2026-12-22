# `sa_analyze_pair_spread`

- **Mode**: Read-Only

## Contract & Constraints

Analyzes two distinct non-synthetic stocks (`symbolY` as dependent leg, `symbolX` as independent/hedge leg) as a statistical arbitrage pair as of `asOfDate` (or latest common date). Runs I(1) unit-root prechecks, bidirectional Engle-Granger cointegration, KPSS residual stationarity, Total Least Squares (TLS) hedge ratio, Johansen rank test, Ornstein-Uhlenbeck half-life, strictly lagged rolling Z-score, OLS-CUSUM regime stability, lot-rounded position sizing (`decimal` accounting fields serialized directly as JSON numbers), and 9-state finite-state-machine (FSM) evaluation. Unavailable or unassessed metrics follow Data Honesty (`{ value, status, reason }`) rather than fabricating zeros. Always includes `warnings` (capped at `MaxReturnedWarnings`) and the standard `disclaimer` field. `decimalPlaces` (0 to 10, optional; defaults to 4 under `--compact-defaults`) rounds output numbers only; counts and dates are never rounded. Lightweight read-only tool (`ToolTimeoutSeconds`).

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbolY` | `string` | Yes | - | Dependent leg ticker symbol (e.g. `7203-T` or `MSFT`). |
| `symbolX` | `string` | Yes | distinct from `symbolY` | Independent/hedge leg ticker symbol; must differ from `symbolY`. |
| `asOfDate` | `string` | No | `yyyy-MM-dd` | Optional inclusive market-bar cutoff (`yyyy-MM-dd`); not proof of publication-time availability. Default: latest available common date. |
| `formationLookbackDays` | `integer` | No | default: `252`, min: `30`, max: `1500` | Formation lookback window in trading days (`30..1500`). Default 252. |
| `zScoreWindow` | `integer` | No | default: `20`, min: `5`, max: `252` | Strictly lagged rolling Z-score window in trading days (`5..252`). Default 20. |
| `entryZ` | `number` | No | default: `2.0` | Entry Z-score threshold; must satisfy `exitZ >= 0`, `biasZ > 0`, `entryZ > max(exitZ, biasZ)`, and `stopZ > entryZ`. Default 2.0. |
| `exitZ` | `number` | No | default: `0.5`, `>= 0` | Mean-reversion exit Z-score threshold. Default 0.5. |
| `stopZ` | `number` | No | default: `3.5` | Stop-loss Z-score threshold. Default 3.5. |
| `biasZ` | `number` | No | default: `1.0`, `> 0` | Biased-watch Z-score threshold. Default 1.0. |
| `allocatedGrossCapital` | `number` | No | default: `2000000`, `> 0` | Gross capital allocated across both legs (`> 0`, accounting currency). Default 2000000. |
| `marketProfileId` | `string` | No | - | Optional market profile override (e.g. `JPX_TSE`, `US_EQUITIES`). |
| `lotSizeYOverride` | `integer` | No | min: `1`, max: `100000` | Optional lot-size override for `symbolY` (`1..100000`). |
| `lotSizeXOverride` | `integer` | No | min: `1`, max: `100000` | Optional lot-size override for `symbolX` (`1..100000`). |
| `strictPriceBasis` | `boolean` | No | default: `false` | Require verified signal and accounting price bases without fallback. If unavailable, the basis fields and dependent analysis are `Unassessed` with reason `STRICT_PRICE_BASIS_UNAVAILABLE`. |
| `optimalThreshold` | `object` | No | `{ method, oneWayCostBpsOverride?, riskFreeRateAnnualPercentOverride? }` | Optional Bertram (2010) optimal threshold diagnostic (`None`, `BertramExpectedReturn`, `BertramSharpe`; requires strictly positive `oneWayCostBpsOverride` when set). Omitted from JSON when unrequested. |
| `decimalPlaces` | `integer` | No | min: `0`, max: `10` | Round output numbers (`0..10`, output only). Default: unrounded (4 under `--compact-defaults`). |

## Example Call

```json
{
  "symbolY": "7203-T",
  "symbolX": "7267-T",
  "formationLookbackDays": 252,
  "zScoreWindow": 20
}
```

## Common Errors

- `DATA_UNAVAILABLE`: A domain failure not otherwise mapped prevented a response. Missing strict price-basis evidence alone is reported in the normal structured result as described above.
- `INVALID_ARGUMENT`: Missing `symbolY`/`symbolX`, identical pair symbols, wrong JSON type, control characters, invalid `asOfDate`, non-positive `allocatedGrossCapital`, or invalid Z-score threshold ordering.
- `LIMIT_EXCEEDED`: `formationLookbackDays > 1500`, `zScoreWindow > 252`, or `lotSizeYOverride`/`lotSizeXOverride > 100000`.
- `SYMBOL_NOT_FOUND`: One or both requested symbols have no stored market data.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/asOfDate/description`: Optional point-in-time cutoff date (yyyy-MM-dd). Default: latest available common date.
- `/inputSchema/properties/optimalThreshold/description`: Optional Bertram (2010) optimal threshold config.
- `/inputSchema/properties/decimalPlaces/description`: Round output numbers (0..10, output only). Default: unrounded.
