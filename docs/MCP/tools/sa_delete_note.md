# `sa_delete_note`

- **Mode**: Write, destructive (offered only with `--enable-notes-write`)

## Contract & Constraints

Moves one Ticker Note to the trash, exactly as the application does: the user can restore it, and its replies stay. Nothing is removed for good, and attachments are not touched. By default only notes created through sa_create_note can be deleted (`AiIntegration:NotesWrite:AllowModifyAppNotes` allows all). `expectedRevision` must be the unchanged revision you read. Deleting a note that is already in the trash answers `alreadyDeleted`.

A revision is an opaque 64-character lowercase hexadecimal string; pass it back as you received it. A date-time revision obtained from version 1.0.261206-1 or earlier is rejected with `CONFLICT`; read the note again to get the current one.

Output: `{"status": "deleted" | "alreadyDeleted", "noteId": string, "revision": string, "updatedAt": "yyyy-MM-ddTHH:mm:ss", "hashtagCount": int, "linkUrlCount": int}`.

### Read-only preview

Only `dryRun: true` previews. Omitted, null or false runs the ordinary command and **can write**. The write flag and normal validation/permissions still apply. Preview reads one database snapshot, does not write or reserve anything, and grants no lease: the next write validates again.

The preview returns `{dryRun:true, committed:false, operation:"delete", status, noteId, serverAssignedOnCommit, changedFields}` without body, timestamps or revision. The ID, when supplied, is a lowercase D-format UUID. Changed field names use ordinal order. `Deleted` reports `["isDeleted"]`; `AlreadyDeleted` reports `[]`, even for a stale revision.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `dryRun` | `boolean` | No | default false; null also applies | True previews without writes. |
| `noteId` | `string` | Yes | UUID | Id of the note. |
| `expectedRevision` | `string` | Yes | not empty; compared exactly | The revision you read. |

## Example Call

```json
{
  "noteId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b",
  "expectedRevision": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"
}
```

## Common Errors

- `INVALID_ARGUMENT`: bad or empty argument.
- `NOTE_NOT_FOUND`: no note has this id.
- `CONFLICT`: the revision is not the stored one.
- `FORBIDDEN_OPERATION`: the note was not created through MCP and changing application notes is not allowed.
- `DATA_UNAVAILABLE`, `SERVER_BUSY`: as in sa_create_note. After a timeout, repeating the same call is safe; `sa_get_note` answers `NOTE_NOT_FOUND` when the note was moved to the trash.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/expectedRevision/description`: The revision from sa_get_note or from the last write, unchanged.
