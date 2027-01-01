# `sa_query_knowledge`

- **Mode**: Read-Only

## Contract & Constraints

Unified read-only query tool for local search knowledge stores (`Data/Search/*.parquet`) and saved search queries (`Data/Templates/SearchQuery/*.json` plus built-in presets).

- Modes: `relations` (bounded BFS), `tags` (theme/value_chain/sensitivity), `entities` (entity alias dictionary), or `saved_queries` (user templates and built-in presets).
- Relation traversal: `direction: out` follows outgoing edges and reaches their destinations, `in` follows incoming edges and reaches their sources, `both` follows each traversal direction. `symbol` and `entityId` are mutually exclusive. `maxHops` is 1..3 and requires a nonempty `relationTypes` list at hops 2 or 3. Offset and hop validation occurs before narrowing to Int32.
- `resolveUnregisteredSymbols: true` is a read-only opt-in for `relations` with a direct `symbol` only (no `entityId` or `symbolsFromResultId`). It resolves valid non-synthetic canonical symbol mappings regardless of dictionary `isRegistered`, never aliases or raw entity IDs. Omitted/false preserves the legacy registered map and literal-symbol fallback. Opt-in requires a healthy entity dictionary: missing/corrupt/unsupported evidence or conflicting canonical mappings (including valid/null duplicates) for a selected entity fail with `DATA_UNAVAILABLE`; unrelated conflicts do not block the query. A valid symbol with no mapping returns empty, without literal fallback. Multiple unambiguous entity IDs sharing the symbol are ordinally ordered starts; exact duplicate mappings deduplicate.
- Optional `includeReachedEntityDetails: true` (relations only) reports distinct actual endpoints of accepted edges, never all seeds or both sides by assumption. `reachedEntities` covers **page edges only**, ordered by ordinal entity ID; `reachedEntityCount`, `unregisteredEntityCount` and `unresolvedEntityCount` count distinct IDs across **all matched edges before paging**. Two IDs for one symbol count twice. On an empty page the array is empty, but full counts remain.
- Optional `includeEntityRegistrationDetails: true` (`entities` mode only; `INVALID_ARGUMENT` on other modes) reads the verified live ticker universe first (failing with `DATA_UNAVAILABLE` if the live master cannot be read, even when the entity dictionary is missing), then checks the entity dictionary (`Corrupt`/`UnsupportedVersion` -> `DATA_UNAVAILABLE`). When live master is healthy and the dictionary is missing, it returns `storeStatus: "missing"`, `unregisteredEntityCount: 0`, `unresolvedEntityCount: 0`, and empty `items`. When healthy, pre-page `unregisteredEntityCount` (resolved canonical symbol not in live master) and `unresolvedEntityCount` (`resolvedSymbol` null) are emitted alongside per-item `resolvedSymbol`, `dictionaryIsRegistered`, `isLiveRegistered`, and `unresolvedReason` (`"no_valid_canonical_symbol"` when null). Omitted/false leaves default `entities` output unchanged.
- Each `reachedEntities` row contains `entityId`, `resolvedSymbol`, `dictionaryIsRegistered`, `isLiveRegistered` and `unresolvedReason`. The dictionary bit is historical evidence, not the verified current registration. An absent ID has three null evidence fields and `dictionary_entry_missing`; an invalid/absent non-synthetic canonical symbol retains the dictionary bit, with null symbol/live status and `no_valid_canonical_symbol`. Only resolved, currently unregistered IDs count as unregistered. Identical normalized rows coalesce; conflicting rows for a reached ID (symbol **or bit**) or unavailable required dictionary/verified master fail with `DATA_UNAVAILABLE`. A verified **empty** master is valid. Empty handle seed slices still short-circuit. Missing relations with healthy evidence return zero counts. Off/null/omitted adds no fields or reads.
- Resolution does not register a ticker or expand result-handle eligibility. Reached symbols still require both the existing dictionary registered mapping and verified live registration, before result paging. Registration failure remains fail-closed. No registration, dictionary, ingestion or result-handle storage format is changed.
- Relation `minValue` and `maxValue` are inclusive decimal bounds, require `valueUnit`, and must satisfy `minValue <= maxValue` if both are set. `valueUnit` matches the stored unit exactly: `ratio`, `jpy`, `usd` or `count`; ratio bounds and `minConfidence` lie in [0,1]. Percent input is normalized only at ingestion; queries never reinterpret percent as ratio and never convert units.
- `symbolsFromResultId` is `relations`-only and restricts registered traversal seeds, not output endpoints. A handle can supply the seed set alone; an explicit symbol/entity selector can only narrow it. An empty slice returns a successful zero without reading knowledge stores or searching other seeds (`storeStatus: "not_checked"`). `resultOffset` and `resultLimit` require an input handle.
- `storeResult: true` stores all pre-page matching canonical registered symbols; for relations these are the actual counterpart symbols reached in the selected direction, never unregistered aliases or raw entity identifiers. Relation item IDs are opaque edge identifiers, not ticker symbols. Empty results can produce an empty handle. `saved_queries` cannot store a handle.
- Effective-scope Base/Override synthesis fails closed when the required pair is corrupt or unsupported (`DATA_UNAVAILABLE`). No mode modifies files under `Data/`.
- **Knowledge snapshot admission:** Ordinary `relations`, `tags` and `entities` calls share one admission across all six files: `relations.parquet`, `relations_override.parquet`, `structured_tags.parquet`, `structured_tags_override.parquet`, `entities.parquet` and `summary_provenance.parquet`. The provider checks existing file/decoded-size estimates and the combined reservation before materializing managed rows. Over-budget admission is `LIMIT_EXCEEDED`, not a truncated or empty result. A large file may affect a different mode because the snapshot is shared.
- **Admission scope and exceptions:** `saved_queries` reads templates/presets, not the knowledge snapshot. A relation input handle with an empty slice or no remaining eligible seeds after the registered-symbol intersection returns before opening the knowledge snapshot. The optional alias diagnostic in [`sa_search_tickers`](sa_search_tickers.md) instead admits only the entity dictionary. Reservations cover concurrent snapshot materialization with the coordinator's recorded metadata usage. They do not measure total process memory or cover the lifetime of snapshots retained by callers.
- `asOf` filters the effective date of relations/tags, not publication availability. For numeric calculator workflows, query first, then explicitly pass verified numeric scalars to [`sa_evaluate_expressions`](sa_evaluate_expressions.md). There is no direct MCP Effective-Date PIT calculator integration.

### Send only fields for the selected mode

The native schema lists the union of all fields; it does not mean every field works in every mode. All four modes accept `mode`, `offset`, and `limit`. The remaining fields are:

| Mode | Additional fields |
|---|---|
| `relations` | `asOf`, `layerScope`, `storeResult`, `symbolsFromResultId`, `resultOffset`, `resultLimit`, `resolveUnregisteredSymbols`, `includeReachedEntityDetails`, `symbol`, `entityId`, `relationTypes`, `direction`, `maxHops`, `minValue`, `maxValue`, `valueUnit`, `minConfidence` |
| `tags` | `asOf`, `layerScope`, `storeResult`, `symbol`, `axis`, `tagIds`, `sensitivitySign`, `minConfidence` |
| `entities` | `storeResult`, `includeEntityRegistrationDetails`, `query`, `symbol`, `entityId`, `isRegistered` |
| `saved_queries` | `id`, `query`, `includePresets` |

**Migration:** Omit unused fields rather than sending `null`, `false`, zero, an empty string or an empty collection. For example, replace `{"mode":"saved_queries","storeResult":false,"asOf":null}` with `{"mode":"saved_queries"}`. Valid explicit values such as `{"mode":"saved_queries","includePresets":false}` still work. Send each target argument once, even when its values would agree. Fix the producer instead of relying on the last value. Upstream schema checks still apply first. Before reading any source, the tool rejects a repeated `mode`; otherwise it validates the mode and rejects the ordinally first disallowed key before the ordinally first repeated allowed key. Duplicate names return `INVALID_ARGUMENT` with `Duplicate argument '{key}'.` Names are compared after JSON decoding, in case-sensitive ordinal order, only among immediate members of this tool's arguments (the inner object for a proxy call). Repeated array items are not repeated names. Field and mode names are case-sensitive. On `sa_invoke_tool`, put `responseFormat` and `maxResponseTokens` on the proxy, not inside its target `arguments`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `mode` | `string` | Yes | enum: `relations`, `tags`, `entities`, `saved_queries` | Query mode. |
| `offset` | `integer` | No | 0..2,147,483,647, default 0 | Result-page skip; not the input handle offset. |
| `limit` | `integer` | No | default: `20`, min: `1`, max: `100` | Page size (1..100). |
| `asOf` | `string` | No | `YYYY-MM-DD` | Effective-date cutoff for `relations`/`tags`, not publication date. |
| `layerScope` | `string` | No | enum: `effective`, `base`, `override`; default: `effective` | Layer synthesis scope. |
| `storeResult` | `boolean` | No | default: `false` | Store matching symbols as `resultId`. |
| `symbolsFromResultId` | `string` | No | `relations` only | Prior handle restricting registered traversal seeds. |
| `resultOffset` | `integer` | No | default 0, min 0; requires `symbolsFromResultId` | Offset within the seed handle. |
| `resultLimit` | `integer` | No | 1..`MaxFilterEvaluationSymbols`; requires `symbolsFromResultId` | Number of seed-handle symbols to read. |
| `includeReachedEntityDetails` | `boolean` | No | default: `false`; `relations` only | Display reached-ID evidence. Independent of seed resolution and storage; does not save unregistered symbols. |
| `includeEntityRegistrationDetails` | `boolean` | No | default: `false`; `entities` only | Expose live vs dictionary registration and unresolved counts in `entities` mode; checks live master first. |
| `resolveUnregisteredSymbols` | `boolean` | No | default: `false`; `relations` with direct `symbol` only | Resolve start mappings independently of registration; no handle eligibility expansion. |
| `symbol` | `string` | No | Canonical symbol | Target ticker symbol. |
| `entityId` | `string` | No | Entity ID | Target entity ID. |
| `relationTypes` | `array` | No | minItems: `1` | Relation types filter (required when `maxHops >= 2`). |
| `direction` | `string` | No | enum: `out`, `in`, `both`; default: `both` | Traversal direction. |
| `maxHops` | `integer` | No | default: `1`, min: `1`, max: `3` | BFS hop limit (1..3). |
| `minValue` | `number` | No | Decimal; requires `valueUnit` | Inclusive minimum relation value. |
| `maxValue` | `number` | No | Decimal; requires `valueUnit` | Inclusive maximum relation value. |
| `valueUnit` | `string` | No | `ratio`, `jpy`, `usd`, `count` | Exact relation value unit; `percent` is not accepted. |
| `minConfidence` | `number` | No | `0..1` | Minimum confidence threshold. |
| `axis` | `string` | No | enum: `theme`, `value_chain`, `sensitivity` | Structured tag axis. |
| `tagIds` | `array` | No | minItems: `1` | Structured tag IDs. |
| `sensitivitySign` | `number` | No | `-1`, `0`, or `1` | Sensitivity sign (requires `axis: "sensitivity"`). |
| `query` | `string` | No | - | Text filter for `entities`/`saved_queries`. |
| `isRegistered` | `boolean` | No | - | Filter registered entities. |
| `id` | `string` | No | - | Single saved query or preset ID. |
| `includePresets` | `boolean` | No | default: `true` | Include built-in relation presets. |

## Example Call

```json
{
  "mode": "saved_queries",
  "includePresets": true
}
```

## Common Errors

- `INVALID_ARGUMENT`: Invalid mode/selector arguments, true `resolveUnregisteredSymbols` without a direct relation symbol or with an input handle, fields outside their owning mode (even when null or false), invalid Int32 offset, incompatible handle arguments, unsupported units (including percent), absent unit with value bounds, reversed bounds, out-of-range ratio or confidence, or `maxHops >= 2` without `relationTypes`. Schema validation can reject out-of-range inputs before dispatch.
- `LIMIT_EXCEEDED`: Knowledge snapshot admission, handle slice, or BFS budget exceeded; a hop value above 3 that reaches the tool is also rejected as a limit.
- `DATA_UNAVAILABLE`: Target Parquet store is corrupt or unsupported version; opt-in symbol resolution also rejects missing entity evidence or ambiguity for a selected entity. A required verified ticker universe that cannot be read also fails closed.
- `TEMPLATE_NOT_FOUND`: Requested saved query `id` does not exist.
