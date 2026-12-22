# `sa_evaluate_pair_risks`

- **Mode**: Read-Only

## Contract & Constraints

Evaluates pair-trading risk dimensions for two distinct non-synthetic stocks (`symbolY`, `symbolX`) as of `asOfDate` (or latest common date): market-beta exposure against an optional `benchmarkSymbol` (`betaY`, `betaX`, `netMarketBetaExposure`), lot-rounding tracking error (`lotSizing`), annualized short-borrow fee estimate (`shortBorrowFeeEstimate` in `decimal`), and Data Honesty disclosures (`earningsCalendarRisk`, `shortSaleRestrictionRisk`, `orderBookLiquidityRisk`) explicitly marked `Unacquired` or `Unassessed` when local data does not contain those feeds. Always includes `warnings` (capped at `MaxReturnedWarnings`) and the standard `disclaimer` field. `decimalPlaces` (0 to 10, optional; defaults to 4 under `--compact-defaults`) rounds output numbers only; counts and dates are never rounded. Lightweight read-only tool (`ToolTimeoutSeconds`).

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbolY` | `string` | Yes | - | Dependent leg ticker symbol (e.g. `7203-T` or `MSFT`). |
| `symbolX` | `string` | Yes | distinct from `symbolY` | Independent/hedge leg ticker symbol; must differ from `symbolY`. |
| `benchmarkSymbol` | `string` | No | - | Optional benchmark ticker symbol for market-beta neutrality estimation (e.g. `1306-T` or `SPY`). |
| `asOfDate` | `string` | No | `yyyy-MM-dd` | Optional inclusive market-bar cutoff (`yyyy-MM-dd`); not proof of publication-time availability. Default: latest available common date. |
| `lookbackDays` | `integer` | No | default: `252`, min: `30`, max: `1500` | Lookback window in trading days (`30..1500`). Default 252. |
| `allocatedGrossCapital` | `number` | No | default: `2000000`, `> 0` | Gross capital allocated across both legs (`> 0`, accounting currency). Default 2000000. |
| `marketProfileId` | `string` | No | - | Optional market profile override (e.g. `JPX_TSE`, `US_EQUITIES`). |
| `lotSizeYOverride` | `integer` | No | min: `1`, max: `100000` | Optional lot-size override for `symbolY` (`1..100000`). |
| `lotSizeXOverride` | `integer` | No | min: `1`, max: `100000` | Optional lot-size override for `symbolX` (`1..100000`). |
| `strictPriceBasis` | `boolean` | No | default: `false` | Require verified signal and accounting price bases without fallback. If unavailable, price-dependent risk cannot be assessed from that data and `STRICT_PRICE_BASIS_UNAVAILABLE` is added before the normal warning cap. |
| `decimalPlaces` | `integer` | No | min: `0`, max: `10` | Round output numbers (`0..10`, output only). Default: unrounded (4 under `--compact-defaults`). |

## Example Call

```json
{
  "symbolY": "7203-T",
  "symbolX": "7267-T",
  "benchmarkSymbol": "1306-T",
  "lookbackDays": 252
}
```

## Common Errors

- `DATA_UNAVAILABLE`: A domain failure not otherwise mapped prevented a response. Missing strict price-basis evidence alone is reported in the normal structured result as described above.
- `INVALID_ARGUMENT`: Missing `symbolY`/`symbolX`, identical pair symbols, wrong JSON type, control characters, invalid `asOfDate`, or non-positive `allocatedGrossCapital`.
- `LIMIT_EXCEEDED`: `lookbackDays > 1500` or `lotSizeYOverride`/`lotSizeXOverride > 100000`.
- `SYMBOL_NOT_FOUND`: One or more requested symbols have no stored market data.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/benchmarkSymbol/description`: Optional benchmark ticker symbol for market-beta neutrality estimation (e.g. 1306.T or SPY).
- `/inputSchema/properties/asOfDate/description`: Optional point-in-time cutoff date (yyyy-MM-dd). Default: latest available common date.
- `/inputSchema/properties/decimalPlaces/description`: Round output numbers (0..10, output only). Default: unrounded.
