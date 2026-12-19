# `sa_get_result_page`

- **Mode**: Read-Only, non-heavy; `core` profile (also in default `all`).

## Contract & Constraints

- Replay one active symbol result from [`sa_list_result_handles`](sa_list_result_handles.md) on the same server process. A page reads an immutable saved view, not prices or a new screen. It does not refresh recency, write data or fetch remote data.
- Outputs: `resultId`, `sourceTool`, `totalCount`, `offset`, `limit`, `rowsAvailable`, `rows`, `hasMore`, and nullable `nextOffset`. Every row has the saved `symbol` and absolute 1-based `rank`. For a retained sorted screener run, `hasSortValues: true` and each row includes original decimal `sortValue` (numeric zero stays zero, a missing score is null); ties keep their original order. For retained unsorted runs, `hasSortValues: false`, rank is position only, and no score is written.
- `rowsAvailable: true` means complete screener detail is still retained, including a saved empty screener result. When false, symbols and positions are still returned but `sortValue` and `hasSortValues` are omitted because the original sort is not known. The separate 32 MiB logical detail budget is not a process-memory bound; old detail can be evicted without removing the original symbol handle. A fully evicted or unknown handle is an error, not an empty result.
- For a live handle, `offset >= totalCount` returns empty rows, `hasMore: false` and `nextOffset: null`. Otherwise, return up to the requested limit; continue from `nextOffset` while `hasMore` is true. If the response exceeds configured envelope limits, the server rejects it rather than silently shrinking the page.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `resultId` | `string` | Yes | Active id on this process | Use a handle from a successful `storeResult: true` call. |
| `offset` | `integer` | No | Nonnegative Int64; default `0` | Zero-based offset in the original saved sequence. |
| `limit` | `integer` | No | Explicit `1..1000`; omitted uses effective `MaxReturnedMatches` (standard `200`) | Explicit requests up to 1,000 are allowed even if the configured default is smaller. |

## Example Call

```json
{"resultId":"res_0001","offset":0,"limit":50}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing, malformed or unknown `resultId`, negative or non-Int64 `offset`, or nonpositive/non-integer `limit`.
- `LIMIT_EXCEEDED`: Explicit `limit` exceeds 1,000, or the response exceeds configured size/token limits. Request a smaller page without advancing offset.
