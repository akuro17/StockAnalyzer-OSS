# `sa_list_index_constituents`

- **Mode**: Read-Only

## Contract & Constraints

Lists constituent codes and canonicalized symbols for a standard index from `04_jpx-and-other/constituents-snapshot.csv`. Reports `weightAvailable: false` when weights are `null` and never falls back to implicit equal-weighting.

## Arguments (`inputSchema`)

- `indexCode` (string, required): Index identifier (e.g. `topix500`, `nikkei225`, `sp500`).
- `includeCanonicalSymbol` (boolean, optional): Include canonicalized symbols (default `true`).

## Example Call

```json
{"indexCode":"topix500","includeCanonicalSymbol":true}
```

## Common Errors

- `DATA_UNAVAILABLE`: Shared-data root or `04_jpx-and-other/constituents-snapshot.csv` unavailable (sub-code prefix `[SHARED_DATA_ROOT_UNSET]`, `[SHARED_DATA_FILE_NOT_FOUND]`, or `[INVALID_PATH_OUT_OF_ROOT]`).
- `INVALID_ARGUMENT`: Missing, empty, or malformed `indexCode`.
- Note: Missing weights return `weightAvailable: false` cleanly in normal tool output; Core guard `EnsureWeightAvailableForWeightedCalculation` raises `WEIGHT_DATA_UNAVAILABLE` if weighted calculation is invoked without weights.
