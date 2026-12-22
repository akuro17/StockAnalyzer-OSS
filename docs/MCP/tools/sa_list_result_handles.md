# `sa_list_result_handles`

- **Mode**: Read-Only

## Contract & Constraints

- Lists active in-memory symbol result handles (max 32), from `storeResult: true` in `sa_run_screener`, `sa_filter_tickers`, [`sa_search_tickers`](sa_search_tickers.md) or [`sa_query_knowledge`](sa_query_knowledge.md). Outputs: `maxHandles`, `activeCount` and `handles[{resultId, sourceTool, symbolCount, rowsAvailable, previewSymbols}]`.
- `rowsAvailable` is always present: true only for complete retained screener detail, including a successfully saved empty screener result. It is false for symbols-only saves or discarded detail. Read by saved position with [`sa_get_result_page`](sa_get_result_page.md); this preview does not recalculate or refresh the handle.
- Lists most-recently-used first without changing recency. Handles are process-local and can be evicted. Never mutates `Data` or fetches remote data.
- A zero-symbol handle at `resultOffset: 0` is valid for universe filters and for `sa_query_knowledge` in `relations` mode. In relations it means zero seeds, not all seeds or an output filter; no knowledge-store read is needed and zero is returned. Detail/analysis tools such as `sa_calculate_indicators_batch` require at least one symbol.
- Relation output handles contain only canonical registered reached counterpart symbols. Outside-range diagnostics and alias candidates from full-text search are never stored in handles.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `previewCount` | `integer` | No | default: `5`, min: `0`, max: `20` | Leading symbols to preview per handle (0..20). Default 5; pass `0` for an empty `previewSymbols` array. |

## Example Call

```json
{
  "previewCount": 5
}
```

## Common Errors

- `INVALID_ARGUMENT`: Wrong argument type/shape or a negative `previewCount`.
- `LIMIT_EXCEEDED`: An integer `previewCount` greater than 20 or output exceeding the configured tool-result envelope limits.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/previewCount/description`: Leading symbols per handle (0..20). Default 5.
