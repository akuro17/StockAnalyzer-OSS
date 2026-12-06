# `sa_get_notes_status`

- **Mode**: Read-Only (offered only with `--enable-notes-write`)

## Contract & Constraints

Returns the health, schema readiness, note counts, pending external change count, latest journal sequence, and active `AiIntegration:NotesWrite:AllowModifyAppNotes` permission of `notes.db`. Opens the database strictly read-only without pooling (`DefaultTimeout = 5 s`) and never creates directories, files, or schema migrations. No filesystem path is returned.

When `schemaReady` is `false`:
- `databaseExists: false`: `schemaVersion` is `0`, counts and `latestJournalSeq` are `0`, `remediation` asks to start the current StockAnalyzer application once to create `notes.db`.
- `schemaVersion < 4`: `activeNoteCount` and `trashedNoteCount` come from `Notes` (version >= 1); `pendingExternalChangeCount` and `latestJournalSeq` are `0`; `remediation` asks to start the current StockAnalyzer application once to migrate `notes.db`.
- `schemaVersion > 4`: real counts and journal sequence are returned; `remediation` asks to update `StockAnalyzer.McpServer` to match the newer `notes.db`.

Note: `pendingExternalChangeCount > 0` while the application is not running is normal; the GUI process applies pending rows to the Tickers cache when running.

Output: `{"databaseExists": bool, "schemaVersion": int, "requiredSchemaVersion": 4, "schemaReady": bool, "writeFlagEnabled": true, "allowModifyAppNotes": bool, "activeNoteCount": int, "trashedNoteCount": int, "pendingExternalChangeCount": int, "latestJournalSeq": int, "remediation": string | null}`.

## Arguments (`inputSchema`)

This tool takes no arguments (`{}`).

## Example Call

```json
{}
```

## Common Errors

- `SERVER_BUSY`: another writer holds an exclusive lock on `notes.db` beyond the 5-second timeout.
- `DATA_UNAVAILABLE`: `notes.db` exists but is damaged or cannot be read.
