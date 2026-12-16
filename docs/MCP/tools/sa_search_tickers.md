# `sa_search_tickers`

- **Mode**: Read-Only

## Contract & Constraints

Full-text search across stored ticker metadata (`symbol`, `shortName`, `longName`, `sector`, `industry`, `longBusinessSummary`, `tag`, `reminder`) and optional Ticker Notes (`notes`, `hashtags`) with bounded context snippets.

- All queries use NFKC normalization and strip U+FEFF and U+200B. For `plain`, split on whitespace into 1..10 unique case-insensitive tokens; raw length <= 512, normalized length <= 256, each token <= 64 (UTF-16 units). `matchMode` is `All` (default, per-symbol AND across selected fields) or `Any` (OR), case-sensitive.
- `advanced` executes a parsed AST. Whitespace combines clauses as AND; at least one positive clause is required, and `matchMode: "Any"` is invalid. A quoted phrase is a contiguous match within one value. `field:term` and `field:"phrase"` restrict to an active field. `NOT` negates one term, phrase or proximity clause; `-term` negates a single atom. `NEAR/N` is unordered; `ONEAR/N` is left-before-right. Both require non-overlapping occurrences in the same value and compare the measured UTF-16 gap after normalization (not token distance). Bounds: raw <= 512, normalized <= 256, term/phrase <= 64, 32 AST nodes, 16 leaf terms, `N = 0..200`, 4,096 positions per proximity token/value. Chained proximity and double negation are invalid.
- Advanced truth is internally true/false/unknown. NOT does not turn unavailable evidence into a match. If requested missing evidence prevents a determinate result, fail with `DATA_UNAVAILABLE`; if an evaluation cap prevents deciding a match or the minimum gap, fail with `LIMIT_EXCEEDED`. No partial advanced result or handle is created for an unresolved search. Plain-mode error and partial-result behavior is unchanged.
- `query` XOR `savedQueryId` is required. A v1 saved query supplies query text and, absent explicit `querySyntax`, its saved syntax (then `plain` if absent). Unsupported schema versions and nonempty stored `RelationFilter` or `TagFilter` return `INVALID_ARGUMENT`; they are not quietly ignored.
- Default `searchFields` covers the 8 metadata fields; `notes.db` is not accessed unless `notes` or `hashtags` is explicitly requested.
- `sortBy` is case-sensitive. `matchCount` (default) sorts by descending count, descending structured count (`longBusinessSummary`/`shortName`/`longName`), then symbol ordinal ascending. `symbol` uses symbol ordinal ascending. `relevance` uses, in order: tier descending (advanced tier fixed at 1); proven minimum proximity gap ascending (no measured gap sorts last, never a fabricated distance); matched field count descending; `min(matchCount, 100)` descending; structured match count descending; symbol ordinal ascending.
- `includeSnippets: true` caps `limit` at `20` (otherwise `100`), returns up to 3 grapheme-safe snippets per ticker (`<= 80` UTF-16 code units each), and truncates `shortName` (`<= 64` UTF-16 units) and `longName` (`<= 128` UTF-16 units) to keep `dual` mode responses under `24,576` tokens (`98,304` bytes).
- `storeResult: true` stores all pre-pagination matching symbols in `McpResultHandleStore` and returns `resultId` for downstream tools such as `sa_run_screener` or `sa_filter_tickers`.
- `includeMatches: false` requires `storeResult: true` and `includeSnippets: false`.
- `groupId` and `symbolsFromResultId` are mutually exclusive; unregistered and synthetic `USR-*` symbols are excluded with English, path-free warnings.
- `indexStatus` reports `memory_hit`, `memory_rebuilt`, `disk_index_hit`, `disk_index_stale_fallback`, `disk_index_corrupt_fallback`, or `unavailable_empty`. Layer-2 disk reads (`Data/Metadata/.cache/_search_index.parquet`) are non-mutating in MCP; missing, stale or corrupt indexes fall back to Layer-1 without writing under `Data/`.
- `checkOutOfScope` defaults off. An explicit request can count outside matches only for a nonempty group/handle restriction with proven zero in-range hits, healthy requested evidence and a bounded, fully evaluated outside set. `outOfScopeChecked` is true only on completed evidence; then `outOfScopeMatchCount` is present (including a proven zero). An empty restriction is `out_of_scope` without scanning; it does not imply outside hits. Outside matches never enter the main result or handle.
- `zeroMatchReason` is null on hits; for zero matches, precedence is known empty restriction (`out_of_scope`), insufficient selected-field evidence (`data_insufficient`), proven nonzero outside hits (`out_of_scope`), proven unregistered alias candidates (`unregistered`), then `not_mentioned`. `metadataCoverage` reports metadata evidence; note/hashtag source health is separate in `sourceStatuses.notes` when requested.
- `includeUnregisteredCandidates` defaults off and does not read the entity dictionary then (`aliasDictionaryLoaded: false`; diagnostic total is 0 and the list/status are omitted). When enabled, `unregisteredCandidateLimit` is 1..20 (default 10); plain uses normalized query text and advanced uses only positive terms. `aliasDictionaryStatus` reports `ok`, `missing`, `corrupt`, `unsupported_version`, `unavailable` or `limit_exceeded`. Unknown evidence yields a null `totalUnregisteredCandidateCount`; successful evaluation yields an exact total and a bounded `unregisteredCandidates` list of `{entityId, canonicalName, matchedAlias}`. Diagnostics never add candidates to the registered universe, matches, or any result handle. The diagnostic admits and reads only `entities.parquet` through the shared search budget coordinator, not the six-file snapshot used by ordinary [`sa_query_knowledge`](sa_query_knowledge.md) modes.
- For simple alphabetical paging or quick symbol/shortName listing, use `sa_list_tickers`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `query` | `string` | XOR | Exclusive with `savedQueryId`; bounds depend on syntax | Text to search. |
| `savedQueryId` | `string` | XOR | GUID or `preset:<slug>`; exclusive with `query` | Execute v1 saved query or preset. |
| `querySyntax` | `string` | No | `plain` or `advanced`; explicit > saved > `plain` | Selects AST evaluation or legacy token matching. |
| `searchFields` | `array` | No | minItems: `1`, closed set of 10 names | Fields to search (`symbol`, `shortName`, `longName`, `sector`, `industry`, `longBusinessSummary`, `tag`, `reminder`, `notes`, `hashtags`). Default: 8 metadata fields. |
| `matchMode` | `string` | No | enum: `All`, `Any`; default: `All` | Token matching mode across selected fields. |
| `sortBy` | `string` | No | enum: `matchCount`, `symbol`, `relevance`; default: `matchCount` | Result ordering. |
| `offset` | `integer` | No | 0..2,147,483,647, default 0 | Number of matching tickers to skip. |
| `limit` | `integer` | No | default: `20`, min: `1`, max: `20` (`includeSnippets: true`) / `100` (`false`) | Page size. |
| `includeSnippets` | `boolean` | No | default: `false` | Include up to 3 bounded context snippets per match. |
| `storeResult` | `boolean` | No | default: `false` | Store all matching symbols in memory and return `resultId`. |
| `includeMatches` | `boolean` | No | default: `true` | Include `matches` array in response; `false` requires `storeResult: true` and `includeSnippets: false`. |
| `groupId` | `string` | No | GUID; excludes `symbolsFromResultId` | Restrict universe to members of a workspace ticker group. |
| `symbolsFromResultId` | `string` | No | Handle ID; excludes `groupId` | Restrict universe to symbols from a prior result handle. |
| `resultOffset` | `integer` | No | default: `0`, min: `0` | 0-based offset within `symbolsFromResultId` (requires `symbolsFromResultId`). |
| `resultLimit` | `integer` | No | min: `1`, max: `5000` (`MaxFilterEvaluationSymbols`) | Max symbols to read from `symbolsFromResultId` (requires `symbolsFromResultId`). |
| `checkOutOfScope` | `boolean` | No | default false | Requests bounded, diagnostic-only outside-scope evaluation. |
| `includeUnregisteredCandidates` | `boolean` | No | default false | Requests separate alias-dictionary diagnostics. |
| `unregisteredCandidateLimit` | `integer` | No | 1..20, default 10; requires `includeUnregisteredCandidates: true` if supplied | Caps the diagnostic list, not the total. |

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

- `INVALID_ARGUMENT`: Invalid query syntax or field, incompatible options, unsupported saved-query schema/filters, invalid offset or diagnostic list limit. Missing requested saved query returns `TEMPLATE_NOT_FOUND`.
- `LIMIT_EXCEEDED`: Raw query/token/AST capacity exceeded, a required proximity conclusion cannot be proven within the occurrence cap, requested page exceeds its cap, or the handle slice exceeds `MaxFilterEvaluationSymbols`.
- `GROUP_NOT_FOUND`: `groupId` does not match any workspace ticker group.
- `SERVER_BUSY`: `notes.db` is temporarily locked when searching only `notes`/`hashtags` (or when metadata is also unavailable).
- `DATA_UNAVAILABLE`: Required sources are unreadable or incomplete and the requested advanced result cannot be determined.
