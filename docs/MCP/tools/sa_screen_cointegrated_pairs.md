# `sa_screen_cointegrated_pairs`

- **Mode**: Read-Only (`IsHeavy`)

## Contract & Constraints

Screens unordered stock pairs across a universe of 2 to `MaxPairScreenSymbols` (default 50) distinct non-synthetic ticker symbols (unordered pair count `n * (n - 1) / 2` must not exceed `MaxPairScreenPairs`, default 1225). The legacy route runs dual-basis price reconstruction, bidirectional Engle-Granger cointegration (Y|X and X|Y), KPSS residual stationarity, Ornstein-Uhlenbeck half-life estimation, and an exploratory Benjamini-Hochberg adjustment at `bhFdrAlpha`. The legacy result does not require an I(1) precheck and does not establish nominal FDR control. Pairs failing sector, currency, or history requirements are counted in `excludedReasonCounts` rather than aborting the scan. Returns up to `maxReturnedPairs` (default `MaxPairScreenReturnedCandidates` = 20) ranked candidates inline and sets `isTruncated` when ranked candidates are capped. When `storeResult` is `true`, stores the retained legacy screening response in the in-memory LRU cache (`PairScreeningResultStore`) and returns `resultHandleId`. Always includes the standard `disclaimer` field. `decimalPlaces` (0 to 10, optional; defaults to 4 under `--compact-defaults`) rounds output numbers only; counts and dates are never rounded. Heavy read-only tool (`HeavyToolTimeoutSeconds`).

The handle can be paged with [`sa_get_pair_screening_results`](sa_get_pair_screening_results.md) in the same running registry. It retains only the ranked rows surviving the original return cap, not all evaluated pairs or the inline BY diagnostic. With the default cap of 20, a saved result of 20 rows cannot reveal rank 21.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | Yes | minItems: `2`, max distinct: `50` (`MaxPairScreenSymbols`), pairs `<= 1225` (`MaxPairScreenPairs`) | Distinct non-synthetic ticker symbols to screen. Duplicates are folded after canonicalization; raw array length is capped at `max(MaxPairScreenSymbols * 4, 200)`. |
| `asOfDate` | `string` | No | `yyyy-MM-dd` | Optional inclusive market-bar cutoff (`yyyy-MM-dd`); not proof of historical eligibility or publication-time availability. When omitted, the reported date uses the latest observed input bar, or the current UTC date if no input bars are available. |
| `formationLookbackDays` | `integer` | No | default: `252`, min: `30`, max: `1500` | Formation lookback window in trading days (`30..1500`). Default 252. |
| `bhFdrAlpha` | `number` | No | default: `0.05`, `(0, 1)` | Nominal alpha for exploratory BH and optional frozen-family BY numerical labels, strictly in `(0, 1)`. Neither establishes nominal FDR control. |
| `requireSameSector` | `boolean` | No | default: `true` | When `true`, restrict candidate pairs to matching sector metadata. Default `true`. |
| `strictPriceBasis` | `boolean` | No | default: `false` | Require verified signal and accounting price bases without fallback. Unproved eligible pairs are counted under `excludedReasonCounts.STRICT_PRICE_BASIS_UNAVAILABLE` and are unassessed in the optional fixed BY family. |
| `includeFrozenByDiagnostics` | `boolean` | No | default: `false` | Adds a separate fixed-family Benjamini-Yekutieli numerical diagnostic; does not change legacy BH or ranking. |
| `marketProfileId` | `string` | No | - | Optional market profile override (e.g. `JPX_TSE`, `US_EQUITIES`). |
| `maxReturnedPairs` | `integer` | No | min: `1`, max and default: `MaxPairScreenReturnedCandidates` (standard `20`) | Maximum ranked candidate pairs returned inline. |
| `storeResult` | `boolean` | No | default: `false` | When `true`, store the already-capped ranked rows and return `resultHandleId`. Default `false`. |
| `decimalPlaces` | `integer` | No | min: `0`, max: `10` | Round output numbers (`0..10`, output only). Default: unrounded (4 under `--compact-defaults`). |

## Optional fixed-family BY diagnostic

On explicit request, `frozenBy` freezes canonical pairs after the predeclared current currency/sector eligibility rules and before statistical evaluation. MCP folds aliases such as `7203.T` and `7203-T` before screening. Direct Core callers requesting this diagnostic must supply the application's canonical, non-synthetic ticker form; noncanonical input is rejected before reads rather than changing the legacy BH universe or counting a second hypothesis. BY adds I(1) level and first-difference prechecks using existing intercept-only, AIC-selected lag settings, with sample size and chosen lags reported per assessed pair. It reports the family size and SHA-256 membership digest, pre-family exclusions, attempted/valid/unassessed counts and reasons, valid ranks and numerical decision labels, and the unchanged exploratory BH pass count. Missing coverage, unverified strict prices, unmet or unassessed I(1) heuristics, and invalid bidirectional tests occupy their original family slots but have no p-value, q-value, rank, or rejection. Diagnostic rows are in canonical pair order, limited by `maxReturnedPairs`; the cap does not change the family or the calculations. Diagnostic p/q values, alpha and the harmonic factor are written without display rounding, including when other output is compacted. A per-rank threshold is derived as `alpha * rank / (M * H_M)`; it is not a separate output field. The optional diagnostic is inline only and is not stored in result handles.

A numerical result uses the [Benjamini-Yekutieli adjustment, Theorem 1.3](https://www.math.tau.ac.il/~ybenja/MyPapers/benjamini_yekutieli_ANNSTAT2001.pdf). The current metadata and marginal test calibration do not establish point-in-time eligibility or nominal FDR control. A pass is a numerical label, not a trading recommendation or a claim of historical FDR control. A separate EG orientation and residual orientation are reported when available; the legacy candidate hedge ratio is unchanged.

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

- `DATA_UNAVAILABLE`: A domain failure not otherwise mapped prevented a response. Missing strict price-basis evidence for a candidate is an exclusion in the structured result, not this tool error.
- `INVALID_ARGUMENT`: Missing `symbols`, fewer than 2 distinct symbols after deduplication, wrong JSON type, control characters, invalid `asOfDate`, or `bhFdrAlpha` outside `(0, 1)`.
- `LIMIT_EXCEEDED`: Distinct symbol count exceeded `MaxPairScreenSymbols`, raw array length exceeded the raw cap, unordered pair count exceeded `MaxPairScreenPairs`, `formationLookbackDays > 1500`, or `maxReturnedPairs > MaxPairScreenReturnedCandidates`.
- `SYMBOL_NOT_FOUND`: One or more requested symbols could not be resolved in the market data store.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/asOfDate/description`: Optional point-in-time cutoff date (yyyy-MM-dd). Default: latest available common date.
- `/inputSchema/properties/decimalPlaces/description`: Round output numbers (0..10, output only). Default: unrounded.
