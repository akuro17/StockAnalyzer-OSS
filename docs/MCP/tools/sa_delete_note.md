# `sa_delete_note`

- **Mode**: Write, destructive (offered only with `--enable-notes-write`)

## Contract & Constraints

Moves one Ticker Note to the trash, exactly as the application does: the user can restore it, and its replies stay. Nothing is removed for good, and attachments are not touched. By default only notes created through sa_create_note can be deleted (`AiIntegration:NotesWrite:AllowModifyAppNotes` allows all). `expectedRevision` must be the unchanged revision you read. Deleting a note that is already in the trash answers `alreadyDeleted`.

Output: `{"status": "deleted" | "alreadyDeleted", "noteId": string, "revision": string, "updatedAt": "yyyy-MM-ddTHH:mm:ss", "hashtagCount": int, "linkUrlCount": int}`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `noteId` | `string` | Yes | UUID | Id of the note. |
| `expectedRevision` | `string` | Yes | not empty; compared exactly | The revision you read. |

## Example Call

```json
{
  "noteId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b",
  "expectedRevision": "2026-12-05T10:20:30.1234567+09:00"
}
```

## Common Errors

- `INVALID_ARGUMENT`: bad or empty argument.
- `NOTE_NOT_FOUND`: no note has this id.
- `CONFLICT`: the revision is not the stored one.
- `FORBIDDEN_OPERATION`: the note was not created through MCP and changing application notes is not allowed.
- `DATA_UNAVAILABLE`, `SERVER_BUSY`: as in sa_create_note. After a timeout, repeating the same call is safe; `sa_get_note` answers `NOTE_NOT_FOUND` when the note was moved to the trash.
