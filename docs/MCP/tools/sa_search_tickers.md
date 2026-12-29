# `sa_search_tickers`

- **Mode**: Read-Only

## Contract & Constraints

Full-text search across stored ticker metadata (`symbol`, `shortName`, `longName`, `sector`, `industry`, `longBusinessSummary`, `tag`, `reminder`) and optional Ticker Notes (`notes`, `hashtags`) with bounded context snippets.

- Both syntaxes remove U+FEFF and U+200B, then apply Unicode NFKC. Lengths count UTF-16 code units. A raw length above 512 returns `LIMIT_EXCEEDED`. A normalized length above 256 before trimming or a blank result after trimming returns `INVALID_ARGUMENT`.
- `plain` splits on `char.IsWhiteSpace` and keeps the first occurrence of each token under ordinal case-insensitive comparison. It accepts 1 through 10 unique tokens. A token longer than 64 returns `INVALID_ARGUMENT`, and more than 10 unique tokens returns `LIMIT_EXCEEDED`. `matchMode` is case-sensitive. `All` (the default) requires every token to match across the selected fields for the symbol. `Any` requires at least one.
- `advanced` combines whitespace-separated clauses as AND and requires at least one positive clause. `matchMode: "Any"` is invalid. A quoted phrase matches contiguously within one value. `field:term` and `field:"phrase"` restrict the atom to a selected field. `NOT` negates one term, phrase or proximity clause. `-term` negates one atom. `NEAR/N` is unordered and `ONEAR/N` requires the left occurrence first. Both require non-overlapping occurrences in the same normalized value and measure the gap in UTF-16 code units.
- Advanced capacity is 32 AST nodes including the root, 16 leaf terms and 4,096 positions per proximity token per value. Terms and phrases have a maximum length of 64. `N` must be ASCII digits in the range 0 through 200. A missing distance, non-digit, leading zero on a multi-digit distance, chained proximity, double negation, or an oversized atom returns `INVALID_ARGUMENT`. An otherwise valid distance above 200, including numeric overflow, or an AST or leaf count above its cap returns `LIMIT_EXCEEDED`.
- Advanced truth is internally true/false/unknown. NOT does not turn unavailable evidence into a match. If requested missing evidence prevents a determinate result, fail with `DATA_UNAVAILABLE`; if an evaluation cap prevents deciding a match or the minimum gap, fail with `LIMIT_EXCEEDED`. No partial advanced result or handle is created for an unresolved search. See [Source status](#source-status) for plain-mode results when a source fails.
- Supply exactly one of `query` or `savedQueryId`. Optional scalars (`querySyntax`, `matchMode`, `sortBy`) set to JSON null are treated as omitted. A v1 saved query supplies `queryText` and defaults for `querySyntax`, `searchFields` (when non-empty), `matchMode` (when non-whitespace), and `sortBy` (when non-whitespace) under strict `explicit > saved > default` precedence. Unsupported schema versions, nonempty stored `RelationFilter` or `TagFilter`, or invalid selected saved `searchFields`/`matchMode`/`sortBy` return `INVALID_ARGUMENT` naming `savedQueryId`. If effective `querySyntax` (`advanced`) conflicts with effective `matchMode` (`Any`), `INVALID_ARGUMENT` names `savedQueryId` when both came from the saved query, `querySyntax` when explicit `advanced` overrides saved `Any`, or `matchMode` otherwise; if an explicit `searchFields` override excludes a `field:` prefix required by a saved `advanced` query, `INVALID_ARGUMENT` names `searchFields`. An unknown saved query or preset returns `TEMPLATE_NOT_FOUND`. Responses always include the effective `querySyntax`, `searchFields`, `matchMode`, and `sortBy` values actually executed.
- Omitting `searchFields` selects non-empty saved `SearchFields` when using `savedQueryId`, or otherwise the eight metadata fields. An explicit JSON null, empty array, non-string entry or unknown name returns `INVALID_ARGUMENT` naming `searchFields` (never falling back to saved fields). Duplicate fields keep their first occurrence. For a hashtags-only search, at least one normalized query token must retain a character after leading hashes are removed.
- `sortBy` is case-sensitive. `matchCount` (default) sorts by descending count, descending structured count (`longBusinessSummary`/`shortName`/`longName`), then symbol ordinal ascending. `symbol` uses symbol ordinal ascending. `relevance` uses, in order: tier descending (advanced tier fixed at 1); proven minimum proximity gap ascending (no measured gap sorts last, never a fabricated distance); matched field count descending; `min(matchCount, 100)` descending; structured match count descending; symbol ordinal ascending.
- `includeSnippets: true` returns up to three grapheme-safe snippets per ticker. The limits for `shortName`, `longName` and snippet `text` are 64, 128 and 80 UTF-16 code units, with additional dual-JSON byte caps of 480, 960 and 600, respectively. These truncation limits are tested with a dual-response budget of 98,304 bytes and 24,576 estimated tokens. The server enforces its configured response budgets.
- `storeResult: true` returns a `resultId` that holds the ordered set of all matches before pagination, including an empty set. For current discovery, pass it as `symbolsFromResultId` to a consumer such as [`sa_run_screener`](sa_run_screener.md) or [`sa_filter_tickers`](sa_filter_tickers.md). Search uses current stored evidence. A historical study requires independently established symbol eligibility as of the study date. [Screener historical universe](sa_run_screener.md#historical-universe)
- `indexStatus` reports `memory_hit`, `memory_rebuilt`, `disk_index_hit`, `disk_index_stale_fallback`, `disk_index_corrupt_fallback`, or `unavailable_empty`. Layer-2 disk reads (`Data/Metadata/.cache/_search_index.parquet`) are non-mutating in MCP; missing, stale or corrupt indexes fall back to Layer-1 without writing under `Data/`.
- `checkOutOfScope` defaults off. An explicit request can count outside matches only for a nonempty group/handle restriction with zero in-range hits, healthy requested evidence and at least one nonempty requested field value in scope. The entire outside set must fit within the configured `MaxFilterEvaluationSymbols` and be evaluated with complete evidence. `outOfScopeChecked` is true only on completed evidence; then `outOfScopeMatchCount` is present (including a proven zero). An empty restriction is `out_of_scope` without scanning; it does not imply outside hits. Outside matches never enter the main result or handle.
- `zeroMatchReason` is null on hits; for zero matches, precedence is known empty restriction (`out_of_scope`), insufficient selected-field evidence (`data_insufficient`), proven nonzero outside hits (`out_of_scope`), proven unregistered alias candidates (`unregistered`), then `not_mentioned`. `metadataCoverage` reports metadata evidence; note/hashtag source health is separate in `sourceStatuses.notes` when requested.
- `includeUnregisteredCandidates` defaults off and does not read the entity dictionary then (`aliasDictionaryLoaded: false`; diagnostic total is 0 and the list/status are omitted). When enabled, `unregisteredCandidateLimit` is 1..20 (default 10); plain uses normalized query text and advanced uses only positive terms. `aliasDictionaryStatus` reports `ok`, `missing`, `corrupt`, `unsupported_version`, `unavailable` or `limit_exceeded`. Unknown evidence yields a null `totalUnregisteredCandidateCount`; successful evaluation yields an exact total and a bounded `unregisteredCandidates` list of `{entityId, canonicalName, matchedAlias}`. Diagnostics never add candidates to the registered universe, matches, or any result handle. The diagnostic admits and reads only `entities.parquet` through the shared search budget coordinator, not the six-file snapshot used by ordinary [`sa_query_knowledge`](sa_query_knowledge.md) modes.
- For simple alphabetical paging or quick symbol/shortName listing, use `sa_list_tickers`.

## Universe and paging

- `groupId` and `symbolsFromResultId` are mutually exclusive. The unrestricted branch searches eligible registered symbols. Group rule evaluation and handle slicing use the runtime `MaxFilterEvaluationSymbols` setting, whose default is 5,000 and configured range is 1 through 10,000. Unrestricted search does not apply that cap. Unregistered or synthetic `USR-*` entries in a group or handle are excluded as applicable, with path-free warnings. [Configuration limits](../../MCP_SERVER_COMMAND_REFERENCE.md)
- `resultOffset` and `resultLimit` require a handle. An empty handle accepts offset 0 and yields an empty universe. A nonempty handle requires `resultOffset` below its stored symbol count. With no limit, take all remaining entries and fail with `LIMIT_EXCEEDED` if their count exceeds the configured cap. An explicit limit within the cap takes up to that many remaining entries. An out-of-range offset or a limit below 1 returns `INVALID_ARGUMENT`. An explicit limit above the cap returns `LIMIT_EXCEEDED`.
- `offset` and `limit` page the resulting matches. Offset at or beyond the total yields an empty page. The default limit is 20, with maxima of 20 with snippets and 100 without snippets. With matches enabled, `hasMore` is true exactly when `offset + returnedCount < totalMatchCount`. `includeMatches: false` requires `storeResult: true` and `includeSnippets: false`. It omits `matches`, sets `returnedCount` to 0 and sets `hasMore` to false.

## Source status

- SQLite opens for active note and hashtag evidence only when `notes` or `hashtags` is selected. A metadata snapshot lookup can still occur for a notes-only search. The Tickers-tab Notes cache supplies a different projection. Use [`sa_search_notes`](sa_search_notes.md) to retrieve note records.
- On successful responses, `sourceStatuses.metadata` is `ok` or `unavailable`. If notes evidence was requested, `sourceStatuses.notes` is `ok`, `missing`, `busy` or `unavailable`. For plain search, a missing notes file supplies an empty note collection. If notes is busy or unreadable and no requested metadata source is available, the call returns `SERVER_BUSY` or `DATA_UNAVAILABLE`, respectively. With requested metadata available, it returns metadata-only matches with `partialResult: true` and a warning. Plain metadata-only search with an unavailable metadata source returns `DATA_UNAVAILABLE`. A plain mixed search can return the note-side results with `partialResult: true` when metadata is unavailable. Individually unreadable metadata files are counted and warned about, and alone leave the plain partial flag false when metadata reports `ok`.
- `buildElapsedMs` is the snapshot build duration in milliseconds. `builtAtUtc` is a UTC timestamp in `yyyy-MM-ddTHH:mm:ssZ` form, or null if the snapshot has no build timestamp. `longTextMode` is `full` or `compact_evicted`. `elapsedMs` measures tool work after argument validation. `indexStatus` identifies the snapshot source or fallback independently of source health.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `query` | `string` | XOR | Exclusive with `savedQueryId`; bounds depend on syntax | Text to search. |
| `savedQueryId` | `string` | XOR | GUID or `preset:<slug>`; exclusive with `query` | Execute v1 saved query or preset. |
| `querySyntax` | `string` | No | `plain` or `advanced`; explicit > saved > `plain` | Selects AST evaluation or legacy token matching. |
| `searchFields` | `array` | No | minItems: `1`, closed set of 10 names | Fields to search (`symbol`, `shortName`, `longName`, `sector`, `industry`, `longBusinessSummary`, `tag`, `reminder`, `notes`, `hashtags`); explicit > non-empty saved > 8 metadata fields. |
| `matchMode` | `string` | No | enum: `All`, `Any`; explicit > saved > `All` | Token matching mode across selected fields. |
| `sortBy` | `string` | No | enum: `matchCount`, `symbol`, `relevance`; explicit > saved > `matchCount` | Result ordering. |
| `offset` | `integer` | No | 0..2,147,483,647, default 0 | Number of matching tickers to skip. |
| `limit` | `integer` | No | default: `20`, min: `1`, max: `20` (`includeSnippets: true`) / `100` (`false`) | Page size. |
| `includeSnippets` | `boolean` | No | default: `false` | Include up to 3 bounded context snippets per match. |
| `storeResult` | `boolean` | No | default: `false` | Store all matching symbols in memory and return `resultId`. |
| `includeMatches` | `boolean` | No | default: `true` | Include `matches` array in response; `false` requires `storeResult: true` and `includeSnippets: false`. |
| `groupId` | `string` | No | GUID; excludes `symbolsFromResultId` | Restrict universe to members of a workspace ticker group. |
| `symbolsFromResultId` | `string` | No | Handle ID; excludes `groupId` | Restrict universe to symbols from a prior result handle. |
| `resultOffset` | `integer` | No | 0..2,147,483,647, default 0 | Start of the input handle slice. See [Universe and paging](#universe-and-paging) for handle-size limits. |
| `resultLimit` | `integer` | No | `1..MaxFilterEvaluationSymbols` (configured maximum, default 5,000) | Maximum symbols to read from `symbolsFromResultId`. |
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

| Code | Condition |
|---|---|
| `INVALID_ARGUMENT` | Invalid query, field, type, incompatible options, unsupported saved query schema or filters, malformed group ID, unknown or expired handle, invalid offset, page or handle limit below 1, or invalid diagnostic list limit. |
| `TEMPLATE_NOT_FOUND` | The saved query or preset cannot be resolved. |
| `LIMIT_EXCEEDED` | Raw query, token, AST, leaf or proximity capacity exceeded, or an active page, handle slice or group rule evaluation limit exceeded. |
| `GROUP_NOT_FOUND` | The parsed group ID does not match a workspace ticker group. |
| `SERVER_BUSY` | Requested notes evidence is temporarily locked in plain mode and there is no available requested metadata source. |
| `DATA_UNAVAILABLE` | A plain search cannot proceed with the requested sources. Advanced search cannot determine the result because required evidence is missing or unreadable. |

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/resultLimit/description`: Handle limit (1..5000).
