# `sa_screen_cointegrated_pairs`

- **Mode**: Read-Only (`IsHeavy`)

## Contract & Constraints

Screens unordered stock pairs across a universe of 2 to `MaxPairScreenSymbols` (default 50) distinct non-synthetic ticker symbols (unordered pair count `n * (n - 1) / 2` must not exceed `MaxPairScreenPairs`, default 1225). Runs dual-basis price reconstruction, I(1) unit-root prechecks, bidirectional Engle-Granger cointegration (Y|X and X|Y), KPSS residual stationarity, Ornstein-Uhlenbeck half-life estimation, and Benjamini-Hochberg FDR multiple-testing control at `bhFdrAlpha`. Pairs failing sector, currency, or history requirements are counted in `excludedReasonCounts` rather than aborting the scan. Returns up to `maxReturnedPairs` (default `MaxPairScreenReturnedCandidates` = 20) ranked candidates inline and sets `isTruncated` when additional significant pairs exist. When `storeResult` is `true`, stores the full response in the in-memory LRU cache (`PairScreeningResultStore`) and returns `resultHandleId`. Always includes the standard `disclaimer` field. `decimalPlaces` (0 to 10, optional; defaults to 4 under `--compact-defaults`) rounds output numbers only; counts and dates are never rounded. Heavy read-only tool (`HeavyToolTimeoutSeconds`).

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | Yes | minItems: `2`, max distinct: `50` (`MaxPairScreenSymbols`), pairs `<= 1225` (`MaxPairScreenPairs`) | Distinct non-synthetic ticker symbols to screen. Duplicates are folded after canonicalization; raw array length is capped at `max(MaxPairScreenSymbols * 4, 200)`. |
| `asOfDate` | `string` | No | `yyyy-MM-dd` | Optional point-in-time cutoff date (`yyyy-MM-dd`). Default: latest available common date. |
| `formationLookbackDays` | `integer` | No | default: `252`, min: `30`, max: `1500` | Formation lookback window in trading days (`30..1500`). Default 252. |
| `bhFdrAlpha` | `number` | No | default: `0.05`, `(0, 1)` | Benjamini-Hochberg FDR significance level strictly in `(0, 1)`. Default 0.05. |
| `requireSameSector` | `boolean` | No | default: `true` | When `true`, restrict candidate pairs to matching sector metadata. Default `true`. |
| `strictPriceBasis` | `boolean` | No | default: `false` | When `true`, fail if signal and accounting price bases cannot be verified without fallback. Default `false`. |
| `marketProfileId` | `string` | No | - | Optional market profile override (e.g. `JPX_TSE`, `US_EQUITIES`). |
| `maxReturnedPairs` | `integer` | No | default: `20`, min: `1`, max: `20` (`MaxPairScreenReturnedCandidates`) | Maximum ranked candidate pairs returned inline (`1..MaxPairScreenReturnedCandidates`). Default 20. |
| `storeResult` | `boolean` | No | default: `false` | When `true`, store the screening response in the in-memory LRU cache and return `resultHandleId`. Default `false`. |
| `decimalPlaces` | `integer` | No | min: `0`, max: `10` | Round output numbers (`0..10`, output only). Default: unrounded (4 under `--compact-defaults`). |

## Example Call

```json
{
  "symbols": [
    "7203-T",
    "7267-T",
    "7201-T"
  ],
  "formationLookbackDays": 252,
  "bhFdrAlpha": 0.05
}
```

## Common Errors

- `DATA_UNAVAILABLE`: Market data store could not be read or strict price-basis verification failed.
- `INVALID_ARGUMENT`: Missing `symbols`, fewer than 2 distinct symbols after deduplication, wrong JSON type, control characters, invalid `asOfDate`, or `bhFdrAlpha` outside `(0, 1)`.
- `LIMIT_EXCEEDED`: Distinct symbol count exceeded `MaxPairScreenSymbols`, raw array length exceeded the raw cap, unordered pair count exceeded `MaxPairScreenPairs`, `formationLookbackDays > 1500`, or `maxReturnedPairs > MaxPairScreenReturnedCandidates`.
- `SYMBOL_NOT_FOUND`: One or more requested symbols could not be resolved in the market data store.
