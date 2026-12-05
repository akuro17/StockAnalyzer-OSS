# `sa_get_note`

- **Mode**: Read-Only (offered only with `--enable-notes-write`)

## Contract & Constraints

Returns one Ticker Note by its id, in the same shape as the notes of sa_search_notes (full body), plus `revision` and `createdByMcp`. `revision` is an opaque text that sa_update_note and sa_delete_note require unchanged; do not parse or reformat it. `createdByMcp` is true when the note was created through sa_create_note; it is false for notes typed in the application or written by other means, and false while the database is older than the schema that records it. A note that does not exist, or is in the trash, is NOTE_NOT_FOUND. Read-only.

Output: `{"revision": string, "createdByMcp": bool, "note": {...}}`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `noteId` | `string` | Yes | UUID, not all zeros | Id of the note, for example from sa_search_notes. |

## Example Call

```json
{
  "noteId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b"
}
```

## Common Errors

- `INVALID_ARGUMENT`: `noteId` is missing or not a non-empty UUID.
- `NOTE_NOT_FOUND`: no note has this id, or it is in the trash.
- `DATA_UNAVAILABLE`: the notes database cannot be read now.
