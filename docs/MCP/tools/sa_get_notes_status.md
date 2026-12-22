# `sa_get_notes_status`

- **Mode**: Read-Only (offered only with `--enable-notes-write`)

## Contract & Constraints

Returns the health, schema and chronological-index readiness, note counts, pending external change count, latest journal sequence, and active `AiIntegration:NotesWrite:AllowModifyAppNotes` permission of `notes.db`. Opens the database read-only without pooling (`DefaultTimeout = 5 s`). It never creates a missing database or directory, migrates a schema, or creates or repairs indexes. Read-only SQLite in WAL mode is not a guarantee of unchanged sidecars. No filesystem path is returned.

When `schemaReady` is `false`:
- `databaseExists: false`: `schemaVersion` is `0`, counts and `latestJournalSeq` are `0`, `remediation` asks to start the current StockAnalyzer application once to create `notes.db`.
- `schemaVersion < 5`: `activeNoteCount` and `trashedNoteCount` come from `Notes` (version >= 1). Journal counts and sequence are zero below v4 and are read from the journal in v4. `remediation` asks to start the current StockAnalyzer application once to migrate `notes.db`.
- `schemaVersion > 5`: real counts and journal sequence are returned if readable; `remediation` asks to update `StockAnalyzer.McpServer` to match the newer `notes.db`.

`chronologicalIndexesReady` is true only at supported schema v5 when both optional indexes match the initializer's definitions. `IX_Notes_Active_Newest_Keyset` is a nonunique partial Notes index on `CreatedAtUtcTicks DESC, Id DESC` where `IsDeleted = 0`. `IX_Notes_CanonicalTicker_Newest` uses `CanonicalTicker ASC, CreatedAtUtcTicks DESC, Id DESC` where `IsDeleted = 0 AND CanonicalTicker IS NOT NULL`. Key collation is BINARY for both. The index check reads version and definitions in one deferred snapshot. Missing or incompatible definitions give false even if `schemaReady` is true; missing database and unsupported versions also give false. Detected read failures use the existing `SERVER_BUSY` or `DATA_UNAVAILABLE` behavior, not false. This field does not certify full schema health or query performance. See [Core diagnostic contract](../../API_SPECIFICATION.md#41-ticker-note-external-write-path).

Note: `pendingExternalChangeCount > 0` while the application is not running is normal; the GUI process applies pending rows to the Tickers cache when running.

Output: `{"databaseExists": bool, "schemaVersion": int, "requiredSchemaVersion": 5, "schemaReady": bool, "writeFlagEnabled": true, "allowModifyAppNotes": bool, "activeNoteCount": int, "trashedNoteCount": int, "pendingExternalChangeCount": int, "latestJournalSeq": int, "remediation": string | null, "chronologicalIndexesReady": bool}`.

## Arguments (`inputSchema`)

Optional boolean **includeIndexDiagnostics** (default **false**). Only **true** adds **indexDiagnostics**: an array of two objects with string fields **name** and **reason**, ordered **IX_Notes_Active_Newest_Keyset**, then **IX_Notes_CanonicalTicker_Newest**. Each reason is:

| Reason | Meaning |
|---|---|
| ready | The supported schema contains a matching index. |
| missing | The supported schema has no corresponding definition. |
| incompatible | A definition exists but does not match. |
| databaseMissing | The database was not found; no file is created. |
| unsupportedSchema | A readable database is not at the supported version; its indexes are not checked. |

Existing response properties, counts, remediation and registration are unchanged. Lock, corruption and other detected access failures still produce an error, not index reasons.

## Example Call

```json
{}
```

## Common Errors

- `SERVER_BUSY`: another writer holds an exclusive lock on `notes.db` beyond the 5-second timeout.
- `DATA_UNAVAILABLE`: `notes.db` exists but is damaged or cannot be read.
