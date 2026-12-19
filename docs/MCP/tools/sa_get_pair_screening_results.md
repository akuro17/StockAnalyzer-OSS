# `sa_get_pair_screening_results`

- **Mode**: Read-Only (standard timeout)
- **Profile**: `pair-trading`

## Contract & Constraints

Read a page of ranked candidates retained by [`sa_screen_cointegrated_pairs`](sa_screen_cointegrated_pairs.md) with `storeResult: true`. The producer ranks and caps its result **before** storing it. If a screen considered 1,225 pairs and saved only 20, this tool cannot retrieve rank 21 or any other omitted row. It does not run a new screen, rerank, read market data, or replay the optional inline BY diagnostic. Values are serialized from the saved numeric results without inheriting the earlier call's output rounding.

Use the exact returned `resultHandleId` in the same running MCP registry. Handles are in-memory, with a fixed default lifetime of 15 minutes from creation, and a cache of eight results with least-recently-used eviction. A successful live-handle lookup promotes it to most-recently-used without extending expiry. This process-local cache operation is part of the read-only contract. Syntax and configured page-limit checks precede the lookup; a missing or expired handle promotes no live entry. The promotion occurs before the retained-count offset check and response-envelope acceptance, so an offset beyond retainedCount or an over-budget response (or cancellation after lookup) can still change the eviction order. Expired entries are purged during lookup. A new registry may issue an identical-looking string for its own result; an identifier neither identifies a global result nor authorizes access to another registry. No recovery or fallback after eviction, expiry, or restart.

## Arguments (`inputSchema`)

| Field | Type | Required | Meaning |
|---|---|---|---|
| `handleId` | string | Yes | Exact result handle from the original screen in this registry. |
| `offset` | integer | No | Zero-based offset in retained rows, default 0. Equal to `retainedCount` returns an empty page. |
| `limit` | integer | No | Positive maximum page size, default the lesser of 20 and `MaxPairScreenReturnedCandidates`; values above the configured limit are refused. |

The result carries `handleId`, original `asOfDate`, `evaluatedSymbolCount`, `preFilterPairCount`, `evaluatedPairCount`, `significantPairCount`, `retainedCount`, `returnedCount`, `originalIsTruncated`, `offset`, `limit`, `hasMoreRetained`, and `candidates[]` in saved order, plus the original bounded warnings and standard disclaimer. Counts from the original screen are not counts of retrievable rows. Continue from `offset + returnedCount` only while `hasMoreRetained` is true.

## Output Schema (`outputSchema`)

```json
{"type":"object","properties":{"handleId":{"type":"string","description":"Exact local result handle used for this page."},"asOfDate":{"type":"string","description":"Original screen date."},"evaluatedSymbolCount":{"type":"integer","description":"Original symbol count; not a paging limit.","minimum":0},"preFilterPairCount":{"type":"integer","description":"Original pre-filter family count, not retained rows.","minimum":0},"evaluatedPairCount":{"type":"integer","description":"Original evaluated count, not retained rows.","minimum":0},"significantPairCount":{"type":"integer","description":"Original significant count, not retained rows.","minimum":0},"retainedCount":{"type":"integer","description":"Rows saved after the original return cap. Greater ranks were discarded.","minimum":0},"returnedCount":{"type":"integer","description":"Rows actually returned on this page.","minimum":0},"originalIsTruncated":{"type":"boolean","description":"The original screen discarded candidate rows before this handle was stored."},"offset":{"type":"integer","description":"Zero-based offset used for this page.","minimum":0},"limit":{"type":"integer","description":"Effective maximum page size, not the returned count.","minimum":1},"hasMoreRetained":{"type":"boolean","description":"More retained rows exist beyond this page."},"candidates":{"type":"array","description":"Retained rows in original order, never a rescreen or reranking.","items":{"type":"object","properties":{"pairId":{"type":"string","description":"Saved canonical pair identifier."},"symbolA":{"type":"string","description":"First canonical symbol."},"symbolB":{"type":"string","description":"Second canonical symbol."},"gateClassification":{"type":"string","description":"Saved stationarity gate classification."},"rawPValue":{"type":"object","description":"Saved numeric value or null, provenance status, and optional reason.","additionalProperties":true},"adjustedQValue":{"type":"object","description":"Saved exploratory BH-adjusted value or null with provenance.","additionalProperties":true},"hedgeRatioOls":{"type":"object","description":"Saved OLS ratio or null with provenance.","additionalProperties":true},"hedgeRatioTls":{"type":"object","description":"Saved TLS ratio or null with provenance.","additionalProperties":true},"ouHalfLifeDays":{"type":"object","description":"Saved OU half life or null with provenance.","additionalProperties":true},"latestZScore":{"type":"object","description":"Saved latest Z-score or null with provenance.","additionalProperties":true},"priceBasisStatus":{"type":"object","description":"Saved basis status or null with provenance.","additionalProperties":true}},"required":["pairId","symbolA","symbolB","gateClassification","rawPValue","adjustedQValue","hedgeRatioOls","hedgeRatioTls","ouHalfLifeDays","latestZScore","priceBasisStatus"],"additionalProperties":false}},"warnings":{"type":"array","description":"Original screen warnings under the server warning limit.","items":{"type":"string"}},"warningsTruncated":{"type":"boolean","description":"The warning list exceeded the server warning cap."},"totalWarningCount":{"type":"integer","description":"Original warning count when the warning list is capped.","minimum":0},"disclaimer":{"type":"string","description":"Research disclaimer."}},"required":["handleId","asOfDate","evaluatedSymbolCount","preFilterPairCount","evaluatedPairCount","significantPairCount","retainedCount","returnedCount","originalIsTruncated","offset","limit","hasMoreRetained","candidates","warnings","disclaimer"],"additionalProperties":false}
```

## Example Call

```json
{"handleId":"pair_scr_000001","offset":0}
```

The example ID is illustrative. Supply the ID issued by your preceding screen.

## Common Errors

- `INVALID_ARGUMENT`: invalid handle syntax, invalid integer, or `offset` beyond the retained count.
- `LIMIT_EXCEEDED`: `limit` exceeds the configured page size, or the MCP response cannot fit the active envelope. Ask for a smaller page; the tool does not silently reduce the request.
- `DATA_UNAVAILABLE`: the handle is not active in this registry. No information about other registries is inferred or disclosed.
