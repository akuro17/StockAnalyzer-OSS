# `sa_update_note`

- **Mode**: Write, destructive (offered only with `--enable-notes-write`)

## Contract & Constraints

Changes the given fields of one Ticker Note. Omitted fields keep their value; fields listed in `clearFields` become empty. Pin state, attachments, reply/quote links and the creation time are never changed. Hashtags and links are derived again from the text.

By default only notes created through sa_create_note can be changed. The owner can allow all notes with `AiIntegration:NotesWrite:AllowModifyAppNotes`.

`expectedRevision` must be the unchanged `revision` from sa_get_note or from the last write. If the note was changed meanwhile (also in the application) the call is CONFLICT and writes nothing. A call whose values already equal the stored ones answers `unchanged`, even with an old revision. If the text holds image tokens (`[[note-image:...]]`), the new text must hold the same ones. The previous content is kept in the change journal until the note is deleted for good; there is no undo screen.

Output: `{"status": "updated" | "unchanged", "noteId": string, "revision": string, "updatedAt": "yyyy-MM-ddTHH:mm:ss", "hashtagCount": int, "linkUrlCount": int}`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `noteId` | `string` | Yes | UUID | Id of the note. |
| `expectedRevision` | `string` | Yes | not empty; compared exactly | The revision you read. |
| `body` | `string` | No | as in sa_create_note, image tokens kept | New text. |
| `relatedTicker` | `string` | No | a symbol of the ticker list | Related symbol. |
| `catalystDate` | `string` | No | `yyyy-MM-dd` | Expected event date. |
| `chartAnchorDate` | `string` | No | `yyyy-MM-dd` | Chart date the note is about. |
| `chartTimeFrame` | `string` | No | a supported time frame name | Chart time frame. |
| `clearFields` | `array of string` | No | `relatedTicker`, `catalystDate`, `chartAnchorDate`, `chartTimeFrame` | Fields to empty. |

At least one field or `clearFields` entry is required; a field cannot be set and cleared in one call.

## Example Call

```json
{
  "noteId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b",
  "expectedRevision": "2026-12-05T10:20:30.1234567+09:00",
  "body": "Revised view #earnings"
}
```

## Common Errors

- `INVALID_ARGUMENT`: bad argument, nothing to change, or image tokens added or removed (parameter `body`).
- `SYMBOL_NOT_FOUND`: `relatedTicker` is not in the ticker list.
- `NOTE_NOT_FOUND`: no note has this id.
- `CONFLICT`: the revision is not the stored one, or the note is in the trash.
- `FORBIDDEN_OPERATION`: the note was not created through MCP and changing application notes is not allowed.
- `DATA_UNAVAILABLE`, `SERVER_BUSY`: as in sa_create_note. After a timeout, read the note with sa_get_note before retrying.
