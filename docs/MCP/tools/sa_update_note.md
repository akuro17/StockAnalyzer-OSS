# `sa_update_note`

- **Mode**: Write, destructive (offered only with `--enable-notes-write`)

## Contract & Constraints

Changes the given fields of one Ticker Note. Omitted fields keep their value; fields listed in `clearFields` become empty. Pin state, attachments, reply/quote links and the creation time are never changed. Hashtags and links are derived again from the text.

By default only notes created through sa_create_note can be changed. The owner can allow all notes with `AiIntegration:NotesWrite:AllowModifyAppNotes`.

`expectedRevision` must be the unchanged `revision` from sa_get_note or from the last write. If the note was changed meanwhile (also in the application) the call is CONFLICT and writes nothing. A call whose values already equal the stored ones answers `unchanged`, even with an old revision. If the text holds image tokens (`[[note-image:...]]`), the new text must hold the same ones. The previous content is kept in the change journal until the note is deleted for good; there is no undo screen.

A revision is an opaque 64-character lowercase hexadecimal string; pass it back as you received it. A date-time revision obtained from version 1.0.261206-1 or earlier is not accepted (`CONFLICT` for a call that would change the note); read the note again to get the current one.

Output: `{"status": "updated" | "unchanged", "noteId": string, "revision": string, "updatedAt": "yyyy-MM-ddTHH:mm:ss", "hashtagCount": int, "linkUrlCount": int}`.

### Read-only preview

Only `dryRun: true` previews. Omitted, null or false runs the ordinary command and **can write**. The write flag and normal validation/permissions still apply. Preview reads one database snapshot, does not write or reserve anything, and grants no lease: the next write validates again.

The preview returns `{dryRun:true, committed:false, operation:"update", status, noteId, serverAssignedOnCommit, changedFields}` without body, timestamps or revision. The ID, when supplied, is a lowercase D-format UUID. Changed field names use ordinal order. `Updated` reports editable fields whose merged values differ. An identical update reports `Unchanged` even for a stale revision.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `dryRun` | `boolean` | No | default false; null also applies | True previews without writes. |
| `noteId` | `string` | Yes | UUID | Id of the note. |
| `expectedRevision` | `string` | Yes | not empty; compared exactly | The revision you read. |
| `body` | `string` | No | as in sa_create_note (at most 65,536 UTF-8 bytes), image tokens kept | New text. |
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
  "expectedRevision": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08",
  "body": "Revised view #earnings"
}
```

## Common Errors

- `INVALID_ARGUMENT`: bad argument, `body` exceeding 65,536 UTF-8 bytes, nothing to change, or image tokens added or removed (parameter `body`).
- `SYMBOL_NOT_FOUND`: `relatedTicker` is not in the ticker list.
- `NOTE_NOT_FOUND`: no note has this id.
- `CONFLICT`: the revision is not the stored one, or the note is in the trash.
- `FORBIDDEN_OPERATION`: the note was not created through MCP and changing application notes is not allowed.
- `DATA_UNAVAILABLE`, `SERVER_BUSY`: as in sa_create_note. After a timeout, read the note with sa_get_note before retrying.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/expectedRevision/description`: The revision from sa_get_note or from the last write, unchanged.
