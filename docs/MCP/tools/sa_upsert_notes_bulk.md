# `sa_upsert_notes_bulk`

- **Mode**: Write (`--enable-notes-write` required; `isReadOnly: false`, `isDestructive: true`)

## Contract & Constraints

Creates or updates up to `MaxBulkNoteItems` (default `100`, band `1..500`) Ticker Notes in a single call against `Data/Notes/notes.db`. Offered only when `--enable-notes-write` is supplied; never alters default `tools/list` without the flag. Never creates `notes.db`, migrates schema, adds `[[note-image:...]]` tokens on new notes, or changes image tokens on existing notes.

- **Idempotency & Unchanged**: Every item requires a caller-supplied non-empty UUID `noteId`. Repeating identical editable fields (`body`, `relatedTicker`, `catalystDate`, `chartAnchorDate`, `chartTimeFrame`) returns `status: "unchanged"` regardless of `expectedRevision` and writes no journal row.
- **Modes**:
  - `atomic` (default): executes in a single SQLite `BEGIN IMMEDIATE` transaction. If any item ends in `conflict`, `forbidden`, or `failed`, nothing commits, would-write items (`created`/`updated`) become `rolledBack`, `unchanged` stays `unchanged`, and `committed: false`.
  - `bestEffort`: commits valid `created`/`updated` items even when other items fail or conflict (`committed: true` if `created + updated > 0`).
- **Dry Run**: `dryRun: true` uses the identical 11-step planner over a read-only connection without taking a write lock or emitting `rolledBack`. `committed` is always `false`, and post-write metadata (`revision`, `updatedAt`, `contentSha256`) is omitted on all items.
- **Per-Item Output**: `body` is never echoed. `revision`, `updatedAt`, and `contentSha256` (lowercase hex SHA-256 of UTF-8 `body`) appear only when `!dryRun` and `status` is `created`, `updated`, or `unchanged`. Rejected items emit `reason` (`RetiredNoteId`, `InTrash`, `RevisionMismatch`, `RevisionRequired`, `ImageTokenViolation`) and/or `errorCode` (`INVALID_ARGUMENT`, `SYMBOL_NOT_FOUND`).

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `items` | `array<object>` | Yes | min `1`, max `MaxBulkNoteItems` (`100`); each `body` at most `65,536` UTF-8 bytes (64 KiB) | Array of `{noteId (req), body (req), relatedTicker?, catalystDate?, chartAnchorDate?, chartTimeFrame?, clearFields?, expectedRevision?}`. Duplicate `noteId` values are rejected before locking. |
| `mode` | `string` | No | `"atomic"` \| `"bestEffort"`, default `"atomic"` | Transaction commit policy. |
| `dryRun` | `boolean` | No | default `false` | Evaluate per-item decisions without modifying `notes.db`. |
| `allowOverwriteWithoutRevision` | `boolean` | No | default `false` | Permit updating changed notes when `expectedRevision` is omitted (`null`/absent). Explicit mismatched `expectedRevision` still conflicts. |

## Example Call

```json
{
  "items": [
    {
      "noteId": "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b",
      "body": "Earnings note #earnings",
      "relatedTicker": "7203-T",
      "catalystDate": "2026-12-18"
    }
  ],
  "mode": "atomic",
  "dryRun": true
}
```

## Common Errors

- `INVALID_ARGUMENT`: malformed `noteId`, duplicate `noteId` at `items[j].noteId`, whitespace-only/unpaired-surrogate/`> 65,536`-UTF-8-byte `body` (`items[i].body`), empty `expectedRevision: ""`, invalid date/clearField/`chartTimeFrame`, set-and-clear conflict (`items[i].<field>`), or unknown `mode`.
- `LIMIT_EXCEEDED`: `items` length exceeds `MaxBulkNoteItems` (default `100`).
- `SERVER_BUSY`: another writer holds an exclusive lock on `notes.db` beyond the timeout.
- `DATA_UNAVAILABLE`: `notes.db` is missing, not at schema version 5, or cannot be read/written.
- **Per-item failures** (returned in `results[]` rather than top-level tool error): `SYMBOL_NOT_FOUND` (`relatedTicker` unknown), `INVALID_ARGUMENT` (`ImageTokenViolation`), `conflict` (`RetiredNoteId`, `InTrash`, `RevisionMismatch`, `RevisionRequired`), `forbidden` (app note with `AllowModifyAppNotes: false`).
