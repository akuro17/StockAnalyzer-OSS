# `sa_get_pair_screening_results`

- **Mode**: Read-Only (standard timeout)
- **Profile**: `pair-trading`

## Contract & Constraints

Read a page of ranked candidates retained by [`sa_screen_cointegrated_pairs`](sa_screen_cointegrated_pairs.md) with `storeResult: true`. The producer ranks and caps its result **before** storing it. If a screen considered 1,225 pairs and saved only 20, this tool cannot retrieve rank 21 or any other omitted row. It does not run a new screen, rerank, read market data, or replay the optional inline BY diagnostic. Values are serialized from the saved numeric results without inheriting the earlier call's output rounding.

Use the exact returned `resultHandleId` in the same running MCP registry. Handles are in-memory, with a fixed default lifetime of 15 minutes from creation, and a cache of eight results with least-recently-used eviction. Reading a handle updates activity order but does not extend expiry. A new registry may issue an identical-looking string for its own result; an identifier neither identifies a global result nor authorizes access to another registry. No recovery or fallback after eviction, expiry, or restart.

## Arguments (`inputSchema`)

| Field | Type | Required | Meaning |
|---|---|---|---|
| `handleId` | string | Yes | Exact result handle from the original screen in this registry. |
| `offset` | integer | No | Zero-based offset in retained rows, default 0. Equal to `retainedCount` returns an empty page. |
| `limit` | integer | No | Positive maximum page size, default the lesser of 20 and `MaxPairScreenReturnedCandidates`; values above the configured limit are refused. |

The result carries `handleId`, original `asOfDate`, `evaluatedSymbolCount`, `preFilterPairCount`, `evaluatedPairCount`, `significantPairCount`, `retainedCount`, `returnedCount`, `originalIsTruncated`, `offset`, `limit`, `hasMoreRetained`, and `candidates[]` in saved order, plus the original bounded warnings and standard disclaimer. Counts from the original screen are not counts of retrievable rows. Continue from `offset + returnedCount` only while `hasMoreRetained` is true.

## Example Call

```json
{"handleId":"pair_scr_000001","offset":0}
```

The example ID is illustrative. Supply the ID issued by your preceding screen.

## Common Errors

- `INVALID_ARGUMENT`: invalid handle syntax, invalid integer, or `offset` beyond the retained count.
- `LIMIT_EXCEEDED`: `limit` exceeds the configured page size, or the MCP response cannot fit the active envelope. Ask for a smaller page; the tool does not silently reduce the request.
- `DATA_UNAVAILABLE`: the handle is not active in this registry. No information about other registries is inferred or disclosed.
