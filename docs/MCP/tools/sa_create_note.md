# `sa_create_note`

- **Mode**: Write (offered only with `--enable-notes-write`)

## Contract & Constraints

Creates one Ticker Note in the application's notes database. The text is stored as given; hashtags (#tag) and http/https links are derived from it, as in the application. There is no title and no hashtag argument. The new note is not pinned and has no attachments, reply or quote.

**Pass your own `noteId`** (a new UUID per note) so that a retry after a timeout cannot create a duplicate: a repeated call with the same id and the same values answers `alreadyExists` and writes nothing. The same id with other values, or the id of a note that is in the trash or was not created through MCP, is CONFLICT. So is the id of a note that was created through MCP and then deleted for good. Do not retry with such an id, and do not bring a deleted note back under a new one: use a new UUID only for a new note.

Only ids of notes created through MCP are retired; a note written in the application or by a script and then deleted for good leaves no record, so its id can be used again.

The server never creates or upgrades the database: start the current StockAnalyzer application once first. The request size is bounded by `AiIntegration:MaxRequestBytes`.

Output (counts only, never the text): `{"status": "created" | "alreadyExists", "noteId": string, "revision": string, "updatedAt": "yyyy-MM-ddTHH:mm:ss", "hashtagCount": int, "linkUrlCount": int}`.

### Read-only preview

Only `dryRun: true` previews. Omitted, null or false runs the ordinary command and **can write**. The write flag and normal validation/permissions still apply. Preview reads one database snapshot, does not write or reserve anything, and grants no lease: the next write validates again.

The preview returns `{dryRun:true, committed:false, operation:"create", status, noteId, serverAssignedOnCommit, changedFields}` without body, timestamps or revision. The ID, when supplied, is a lowercase D-format UUID. Changed field names use ordinal order. Without a supplied ID, `noteId` is null, `serverAssignedOnCommit` is true, and no ID is generated or reserved. `Created` reports supplied non-null editable fields; `AlreadyExists` reports none.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `dryRun` | `boolean` | No | default false; null also applies | True previews without writes. |
| `body` | `string` | Yes | not empty or white space; at most 65,536 UTF-8 bytes (64 KiB); no U+0000, no unpaired surrogate, no `[[note-image:...]]` token | Note text, stored as given. |
| `noteId` | `string` | No | UUID, not all zeros; default a new id | Id for the new note. |
| `relatedTicker` | `string` | No | a symbol of the ticker list, no formula symbol; stored in canonical form | Related symbol. |
| `catalystDate` | `string` | No | `yyyy-MM-dd` | Expected event date. |
| `chartAnchorDate` | `string` | No | `yyyy-MM-dd` | Chart date the note is about. |
| `chartTimeFrame` | `string` | No | a supported time frame name | Chart time frame the note is about. |

An omitted argument or a JSON null means "not set"; an empty string is INVALID_ARGUMENT.

## Example Call

```json
{
  "noteId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b",
  "body": "Earnings preview #earnings",
  "relatedTicker": "7203-T",
  "catalystDate": "2026-12-18"
}
```

## Common Errors

- `INVALID_ARGUMENT`: bad or empty argument, `body` exceeding 65,536 UTF-8 bytes, or an image token in `body`.
- `SYMBOL_NOT_FOUND`: `relatedTicker` is not in the ticker list.
- `CONFLICT`: `noteId` was already used: another note has it, or its note was moved to the trash or deleted for good.
- `EXECUTION_TIMEOUT`: the note may or may not have been saved. Repeat the call with the same `noteId`; without one, check with `sa_search_notes` first.
- `DATA_UNAVAILABLE`: the database is missing, has another schema version, or cannot be written.
- `SERVER_BUSY`: another writer holds the database (reported after about 5 seconds) or another call holds the turn.
