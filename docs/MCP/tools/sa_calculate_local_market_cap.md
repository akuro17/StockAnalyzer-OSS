# `sa_calculate_local_market_cap`

- **Mode**: Read-Only

## Contract & Constraints

Calculates on-demand market capitalization in exact `System.Decimal` (`closePrice * netSharesAdjusted`, where `netSharesRaw = sharesOut - treasuryShares`) for 1 to 200 symbols without network calls. Reads the latest positive daily close and split history from local Yahoo Finance Parquet (`Data/Daily/{canonical}.parquet` via `ISplitDividendSource`) and latest confirmed FY shares (`03_jquants/jquants-summary-all.jsonl` via `JQuantsSummarySource`). When unadjusted post-FY stock splits occurred, applies `FiledMetricsCalculator.ComputeSplitFactorAfter` through the latest Yahoo Finance daily bar, failing closed with `SPLIT_ADJUSTMENT_REQUIRED` if split history is incomplete or unreadable. Returns `marketCap: null` with explicit per-item reason codes rather than falling back to `0`.

## Arguments (`inputSchema`)

- `symbols` (array of string, required): 1 to 200 symbols to evaluate.

## Example Call

```json
{"symbols":["7203","6758"]}
```

## Common Errors

- `DATA_UNAVAILABLE`: Shared-data root or `03_jquants/jquants-summary-all.jsonl` unavailable (sub-code prefix `[SHARED_DATA_ROOT_UNSET]`, `[SHARED_DATA_FILE_NOT_FOUND]`, or `[INVALID_PATH_OUT_OF_ROOT]`).
- `INVALID_ARGUMENT`: `symbols` is missing, empty, or contains a malformed symbol.
- `LIMIT_EXCEEDED`: `symbols` contains more than 200 items.
- Per-item unavailable reasons (`marketCap: null`): `PRICE_UNAVAILABLE`, `SHARES_UNAVAILABLE`, `TREASURY_SHARES_UNAVAILABLE`, `INVALID_NET_SHARES`, `SPLIT_ADJUSTMENT_REQUIRED`, `DECIMAL_OVERFLOW`.
