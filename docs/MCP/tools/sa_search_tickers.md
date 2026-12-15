# `sa_search_tickers`

- **Mode**: Read-Only

## Contract & Constraints

Full-text search across stored ticker metadata (`symbol`, `shortName`, `longName`, `sector`, `industry`, `longBusinessSummary`, `tag`, `reminder`) and optional Ticker Notes (`notes`, `hashtags`) with bounded context snippets.

- Queries are NFKC-normalized (`FormKC`), stripped of `U+FEFF`, split on whitespace into 1..10 unique case-insensitive tokens (raw `<= 512` chars, normalized `<= 256` chars, each token `1..64` chars).
- Default `searchFields` covers the 8 metadata fields (omitting `notes` and `hashtags` so `notes.db` is not accessed unless requested).
- `matchMode`: `"All"` (default, per-ticker AND across selected fields) or `"Any"` (per-ticker OR). Case-sensitive.
- `sortBy`: `"matchCount"` (default, descending by `matchCount`, tie-broken by structured match count on `longBusinessSummary`/`shortName`/`longName` descending, then `symbol` Ordinal ascending) or `"symbol"` (Ordinal ascending). Case-sensitive.
- `includeSnippets: true` caps `limit` at `20` (otherwise `100`), returns up to 3 grapheme-safe snippets per ticker (`<= 80` UTF-16 code units each), and truncates `shortName` (`<= 64` UTF-16 units) and `longName` (`<= 128` UTF-16 units) to keep `dual` mode responses under `24,576` tokens (`98,304` bytes).
- `storeResult: true` stores all pre-pagination matching symbols in `McpResultHandleStore` and returns `resultId` for downstream tools such as `sa_run_screener` or `sa_filter_tickers`.
- `includeMatches: false` requires `storeResult: true` and `includeSnippets: false`.
- `groupId` and `symbolsFromResultId` are mutually exclusive; unregistered and synthetic `USR-*` symbols are excluded with English, path-free warnings.
- `indexStatus` reports snapshot source provenance: `memory_hit`, `memory_rebuilt`, `disk_index_hit`, `disk_index_stale_fallback`, or `disk_index_corrupt_fallback`. The MCP server reads the Layer-2 disk index (`Data/Metadata/.cache/_search_index.parquet`) strictly read-only and falls back to Layer-1 (`DuckDbMetadataSearchSnapshotProvider`) on missing, stale, or corrupt indexes without creating or modifying files under `Data/`.
- For simple alphabetical paging or quick symbol/shortName listing, use `sa_list_tickers`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `query` | `string` | Yes | 1..10 unique tokens, raw `<= 512` chars | Text to search (NFKC-normalized, split on whitespace). |
| `searchFields` | `array` | No | minItems: `1`, closed set of 10 names | Fields to search (`symbol`, `shortName`, `longName`, `sector`, `industry`, `longBusinessSummary`, `tag`, `reminder`, `notes`, `hashtags`). Default: 8 metadata fields. |
| `matchMode` | `string` | No | enum: `All`, `Any`; default: `All` | Token matching mode across selected fields. |
| `sortBy` | `string` | No | enum: `matchCount`, `symbol`; default: `matchCount` | Result ordering. |
| `offset` | `integer` | No | default: `0`, min: `0` | Number of matching tickers to skip. |
| `limit` | `integer` | No | default: `20`, min: `1`, max: `20` (`includeSnippets: true`) / `100` (`false`) | Page size. |
| `includeSnippets` | `boolean` | No | default: `false` | Include up to 3 bounded context snippets per match. |
| `storeResult` | `boolean` | No | default: `false` | Store all matching symbols in memory and return `resultId`. |
| `includeMatches` | `boolean` | No | default: `true` | Include `matches` array in response; `false` requires `storeResult: true` and `includeSnippets: false`. |
| `groupId` | `string` | No | GUID; excludes `symbolsFromResultId` | Restrict universe to members of a workspace ticker group. |
| `symbolsFromResultId` | `string` | No | Handle ID; excludes `groupId` | Restrict universe to symbols from a prior result handle. |
| `resultOffset` | `integer` | No | default: `0`, min: `0` | 0-based offset within `symbolsFromResultId` (requires `symbolsFromResultId`). |
| `resultLimit` | `integer` | No | min: `1`, max: `5000` (`MaxFilterEvaluationSymbols`) | Max symbols to read from `symbolsFromResultId` (requires `symbolsFromResultId`). |

## Example Call

```json
{
  "query": "semiconductor AI",
  "searchFields": ["longBusinessSummary", "shortName"],
  "limit": 20,
  "includeSnippets": true
}
```

## Common Errors

- `INVALID_ARGUMENT`: Empty/invalid `query`, unknown `searchFields` value (such as `businessSummary`), invalid `matchMode`/`sortBy`, mutually exclusive `groupId`/`symbolsFromResultId`, or incompatible `includeMatches`/`storeResult`/`includeSnippets` flags.
- `LIMIT_EXCEEDED`: `query` exceeds 512 raw characters or 10 unique tokens, `limit` exceeds 20 (`includeSnippets: true`) or 100 (`false`), or `resultLimit` exceeds `MaxFilterEvaluationSymbols`.
- `GROUP_NOT_FOUND`: `groupId` does not match any workspace ticker group.
- `SERVER_BUSY`: `notes.db` is temporarily locked when searching only `notes`/`hashtags` (or when metadata is also unavailable).
- `DATA_UNAVAILABLE`: Required metadata or `notes.db` source is temporarily unreadable.
