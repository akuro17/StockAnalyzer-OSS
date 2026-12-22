# `sa_list_note_changes`

- **Mode**: Read-Only (offered only with `--enable-notes-write`)

## Contract & Constraints

Reads metadata rows from `NoteExternalChanges` strictly forward (`Seq > afterSeq`) in `Seq ASC` order using a non-pooled read-only connection (`DefaultTimeout = 5 s`). Missing `notes.db` returns `latestSeq: 0`, `returnedCount: 0`, `hasMore: false`, and an empty `changes` array without creating the database; a schema version older than 4 returns `DATA_UNAVAILABLE`.

Never returns `RowBeforeJson` or any note body. Because permanent deletions scrub non-create rows, `Seq` values may have gaps; always advance using `Seq > afterSeq`, never `Seq == afterSeq + 1`. Manual edits made in the GUI application do not write rows to `NoteExternalChanges`; use `sa_search_notes(updatedAfter)` to detect GUI edits.

Output: `{"afterSeq": int, "latestSeq": int, "returnedCount": int, "hasMore": bool, "changes": [{"seq": int, "noteId": string, "operation": "create"|"update"|"delete", "clientName"?: string, "changedAt": "yyyy-MM-ddTHH:mm:ss", "tickerBefore"?: string, "tickerAfter"?: string, "isApplied": bool}]}`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `afterSeq` | `integer` | No | default: `0`, min: `0` | Only rows with `Seq` strictly greater than this cursor. |
| `limit` | `integer` | No | default: `100`, min: `1`, max: `100` | Most rows returned. Default and maximum 100. |
| `onlyPending` | `boolean` | No | default: `false` | `true` returns only rows not yet applied by the application (`IsApplied = 0`). |
| `ticker` | `string` | No | - | Only rows whose `TickerBefore` or `TickerAfter` matches this symbol (case and `.`/`-` insensitive). |

## Example Call

```json
{
  "afterSeq": 0,
  "limit": 50
}
```

## Common Errors

- `INVALID_ARGUMENT`: negative `afterSeq`, invalid `limit`, or malformed `ticker`.
- `LIMIT_EXCEEDED`: `limit` exceeds `MaxReturnedNotes` (100).
- `SERVER_BUSY`: another writer holds an exclusive lock on `notes.db` beyond the 5-second timeout.
- `DATA_UNAVAILABLE`: `notes.db` schema is older than version 4, damaged, or cannot be read.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/afterSeq/description`: Only rows with Seq strictly greater than this cursor. Default 0.
- `/inputSchema/properties/limit/description`: Most rows returned. Default and maximum 100.
- `/inputSchema/properties/onlyPending/description`: true returns only rows not yet applied by the application (IsApplied = 0). Default false.
