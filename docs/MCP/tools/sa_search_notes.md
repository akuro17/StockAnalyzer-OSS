# `sa_search_notes`

- **Mode**: Read-Only

## Contract & Constraints

Searches the user's Ticker Notes (investment journal entries): each note's text, related ticker, hashtags, catalyst date, creation time and thread links, newest first. `matchMode` `All` (default) requires each effective term and `Any` requires at least one; see the raw `query` limit and normalized matching below. ticker (a symbol, '.' and '-' interchangeable), hashtag (with or without '#'), createdFrom/createdTo (yyyy-MM-dd, inclusive, local dates of the creation time) and updatedAfter (local wall-clock time, strict `UpdatedAt > updatedAfter`) narrow the search; all given conditions must hold. With no condition the newest notes are returned. The `limit` defaults to `MaxReturnedNotes` (100 by default); `offset` defaults to 0 and is echoed only when positive. `totalMatched` counts evaluated matches before paging; `truncated` indicates more matches within that result set. An offset at or beyond `totalMatched` gives an empty page.

`updatedAfter` accepts only `yyyy-MM-dd`, `yyyy-MM-ddTHH:mm:ss`, or `yyyy-MM-ddTHH:mm:ss.FFFFFFF` (1 to 7 fractional digits) with no timezone conversion (local wall-clock time; date-only means `00:00:00.0000000`; `Z`, offsets, space separators, trailing `.` with no digits, or 8+ fractional digits are `INVALID_ARGUMENT`). Sub-second boundary: stored `UpdatedAt` has 100 ns resolution while output `updatedAt` is truncated to whole seconds (`yyyy-MM-ddTHH:mm:ss`), so passing a printed `updatedAt` back returns that note again (`10:20:30.1234567 > 10:20:30`). Subsecond boundary repeats are possible: deduplicate by `(noteId, revision)` from `sa_get_note`, and never add 1 second to the cursor.

The MCP limit counts distinct raw words after splitting on whitespace, ignoring case by ordinal comparison but before Unicode normalization. The eleventh raw word returns LIMIT_EXCEEDED for query, even when normalization would reduce the effective search to ten words (for example, the ten ASCII words a through j followed by fullwidth a, U+FF41). Core searches the first ten distinct nonempty effective terms in first-seen order after caller preprocessing, removal of U+FEFF/U+200B, NFKC, invariant lowercase and whitespace splitting. The GUI reports omitted effective terms for an accepted timeline search; it does not reject the input or expand the SQL scan. The two limits are separate. Core preserves the first-seen effective terms independently of its FTS and short-term partitions, and does not change the GUI caller's literal `#` handling.

On v5, short terms (1–2 Unicode scalar values) use substring search; longer terms use FTS. The short-only query and the short side of mixed `Any` search examine the first K structurally eligible rows in sort order (K = 5,000 for this tool); the same bound applies to the INSTR-only v5 corruption fallback. A later `offset` does not advance that window. K+1 eligible rows set `isSearchTruncated: true`; exactly K do not. This field is omitted when false. Mixed `Any` can still match FTS terms beyond the short window; mixed `All` uses FTS-prefiltered candidates rather than the fixed short window. `totalMatched` is not a full-history substring count when the bounded scan is truncated. Separate statements may see different commits.

includeParentContext true adds a short preview of the note a reply answers (parentContext) and of the note a quote cites (quotedContext). snippetOnly true caps body at 200 characters around the earliest body occurrence of any original raw query word (the first-seen raw distinct words are passed in order, not the FTS/short partitions), and adds bodyTruncated. Notes in the trash are never returned. Attachments are counted (attachmentCount), not read. Read-only; a missing database returns no notes. See [Core query and legacy v4 fallback](../../API_SPECIFICATION.md#41-ticker-note-external-write-path).

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `query` | `string` | No | - | Words to find in the note text, separated by white space (at most 10); plain text, case-insensitive. |
| `matchMode` | `string` | No | enum: `["All","Any"]` | All: every word must be in the note. Any: at least one. Default All. |
| `ticker` | `string` | No | - | Only notes whose related ticker is this symbol. |
| `hashtag` | `string` | No | - | Only notes carrying this hashtag (with or without '#', case-insensitive). |
| `createdFrom` | `string` | No | - | First creation date to include (yyyy-MM-dd). |
| `createdTo` | `string` | No | - | Last creation date to include (yyyy-MM-dd). |
| `updatedAfter` | `string` | No | `yyyy-MM-dd` / `...THH:mm:ss` / `...THH:mm:ss.FFFFFFF` | Notes with UpdatedAt > local yyyy-MM-dd[THH:mm:ss[.f]]. |
| `offset` | `integer` | No | default: `0`, min: `0` | Matches to skip. Default 0. |
| `limit` | `integer` | No | default: `100`, min: `1`, max: `100` | Most notes returned. Default and maximum 100. |
| `includeParentContext` | `boolean` | No | - | true adds a preview of the replied-to and the quoted note. Default false. |
| `snippetOnly` | `boolean` | No | - | true caps note body at 200 characters and adds bodyTruncated. Default false. |

## Example Call

```json
{
  "query": "earnings guidance",
  "matchMode": "All",
  "ticker": "7203-T",
  "limit": 20
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: More than 10 distinct raw `query` words, a `limit` above `MaxReturnedNotes`, or exceeded response bounds.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/offset/description`: Matches to skip. Default 0.
- `/inputSchema/properties/limit/description`: Most notes returned. Default and maximum 100.
- `/inputSchema/properties/includeParentContext/description`: true adds a preview of the replied-to and the quoted note. Default false.
