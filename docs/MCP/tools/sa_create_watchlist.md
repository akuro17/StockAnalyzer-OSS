# `sa_create_watchlist`

## Contract & Constraints

Create an ordinary watchlist with optional initial members. Enable with `--enable-watchlist-write`. Start the updated writable GUI once per local data root. Close it for live writes. Preview uses the saved snapshot even with the GUI open. Do not run older writers or external editors concurrently. New unknown symbols require explicit permission. Repeated symbols are skipped.

## Arguments (`inputSchema`)

- `name` is required. Supply `color` as #AARRGGBB or omit for gray. `onNameConflict` defaults to `fail` and returns nameConflict with the existing ID. Use `reuse` to append to a single match. A supplied color must match its parsed channels. Names are trimmed, case-insensitive and 1..64 UTF-16 units.
- `tickers` is an optional string array, default empty. Symbols are uppercased and dots become hyphens.
- `allowUnregistered` defaults to false.
- `dryRun` defaults to false. `mode` defaults to `atomic`. Use `bestEffort` to commit eligible changes despite item errors.
- `itemsMode` defaults to `all`. `errorsOnly` preserves original indices for failed, blocked and unregisteredRejected rows. `summaryOnly` returns an empty items array.

## Example Call

```json
{"toolName":"sa_create_watchlist","arguments":{"name":"Tech","tickers":["AAPL","MSFT"],"dryRun":true,"itemsMode":"summaryOnly"},"responseFormat":"text-only"}
```

Pass this object to `sa_invoke_action`. Direct calls take the inner arguments only.

## Results

Check `outcome` and `committed`. All projections include candidate counts, member counts before, planned and after, and unregistered counts planned and after. Each input contributes once. More than 5000 entries adds LARGE_BATCH. Verify saved membership with `sa_list_ticker_groups` and `sa_list_tickers` (registered members only).

## Common Errors

- `INVALID_ARGUMENT`, `GROUP_NOT_FOUND` or `CONFLICT` indicate invalid, missing or ambiguous targets.
- `DATA_UNAVAILABLE` includes unreadable workspace, missing initialization or unverifiable master. Read back after an uncertain outcome.
- `SERVER_BUSY` indicates contention or changed data. Close the GUI before retrying.
- `LIMIT_EXCEEDED` rejects an oversized response before commit. Retry with `summaryOnly`.
