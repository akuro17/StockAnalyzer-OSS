# `sa_list_result_handles`

- **Mode**: Read-Only

## Contract & Constraints

- Lists active in-memory symbol result handles (max 32), from `storeResult: true` in `sa_run_screener`, `sa_filter_tickers`, [`sa_search_tickers`](sa_search_tickers.md) or [`sa_query_knowledge`](sa_query_knowledge.md). Outputs: `maxHandles`, `activeCount` and `handles[{resultId, sourceTool, symbolCount, previewSymbols}]`.
- Lists most-recently-used first without touching LRU order or extending expiration. Never mutates `Data` or fetches remote data.
- A zero-symbol handle at `resultOffset: 0` is valid for universe filters and for `sa_query_knowledge` in `relations` mode. In relations it means zero seeds, not all seeds or an output filter; no store lookup occurs and zero is returned. Detail/analysis tools such as `sa_calculate_indicators_batch` require at least one symbol.
- Relation output handles contain only canonical registered reached counterpart symbols. Outside-range diagnostics and alias candidates from full-text search are never stored in handles.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `previewCount` | `integer` | No | default: `5`, min: `0`, max: `20` | Leading symbols to preview per handle (0..20). Default 5; pass `0` to omit `previewSymbols`. |

## Example Call

```json
{
  "previewCount": 5
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, or `previewCount` outside `0..20`.
- `LIMIT_EXCEEDED`: Requested count or estimated response tokens exceeded server bounds.
