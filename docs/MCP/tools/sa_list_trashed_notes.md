# `sa_list_trashed_notes`

- **Mode**: Read-Only (offered only with `--enable-notes-write`)

## Contract & Constraints

Lists metadata for Ticker Notes currently in the trash (`IsDeleted != 0`), ordered by `UpdatedAt DESC, Id ASC`, using a non-pooled read-only connection (`DefaultTimeout = 5 s`). Never returns note bodies, hashtags, link URLs, or filesystem paths, and never creates or migrates `notes.db`.

Matches `sa_list_note_changes` boundary behavior: missing `notes.db` returns `totalMatched: 0`, `returnedCount: 0`, `limit`, `hasMore: false`, and an empty `trashedNotes` array; a schema version older than 4 returns `DATA_UNAVAILABLE`. `offset >= totalMatched` returns an empty page with `hasMore: false`; `offset` is echoed in output only when `offset > 0`.

When `ticker` is supplied, matching normalizes both the input and stored `RelatedTicker` values case-insensitively with `.` mapped to `-` (for example `7203.t` matches stored `7203-T` and `7203.T`).

Output: `{"totalMatched": int, "returnedCount": int, "offset"?: int, "limit": int, "hasMore": bool, "trashedNotes": [{"noteId": string, "relatedTicker"?: string, "createdAt": "yyyy-MM-ddTHH:mm:ss", "updatedAt": "yyyy-MM-ddTHH:mm:ss", "catalystDate"?: "yyyy-MM-dd"}]}`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `offset` | `integer` | No | default: `0`, min: `0` | Matches to skip before returning up to `limit` items. |
| `limit` | `integer` | No | default: `100`, min: `1`, max: `100` | Most rows returned. Default and maximum 100. |
| `ticker` | `string` | No | - | Only trashed notes whose `RelatedTicker` matches this symbol (case and `.`/`-` insensitive). |

## Example Call

```json
{
  "offset": 0,
  "limit": 50,
  "ticker": "7203-T"
}
```

## Common Errors

- `INVALID_ARGUMENT`: negative `offset`, non-positive `limit`, or malformed `ticker`.
- `LIMIT_EXCEEDED`: `limit` exceeds `MaxReturnedNotes` (100).
- `SERVER_BUSY`: another writer holds an exclusive lock on `notes.db` beyond the 5-second timeout.
- `DATA_UNAVAILABLE`: `notes.db` schema is older than version 4, damaged, or cannot be read.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/offset/description`: Matches to skip. Default 0.
- `/inputSchema/properties/limit/description`: Most rows returned. Default and maximum 100.
