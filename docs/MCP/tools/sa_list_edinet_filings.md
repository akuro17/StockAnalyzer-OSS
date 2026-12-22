# `sa_list_edinet_filings`

- **Mode**: Read-Only

## Contract & Constraints

Lists EDINET annual (`120`/`130`) and latest interim (`160`) filing metadata from local shared-data JSONL manifests (`02_edinet/edinet-constituent-manifest.jsonl` and `02_edinet/edinet-interim-manifest.jsonl`). Abolished quarterly report code `140` is rejected with `INVALID_ARGUMENT`. Records without a downloaded XBRL archive preserve `path: null` (`fileAvailable: false`). Works for unregistered symbols without requiring local `Data/Daily` price files.

## Arguments (`inputSchema`)

- `symbol` (string, optional): Ticker or 4/5-digit TSE code (e.g. `7203`, `72030`, `7203.T`, `7203-T`).
- `bundle` (string, optional): `constituent`, `interim`, or `all` (default `all`).
- `docTypeCode` (string, optional): `120`, `130`, or `160`.
- `limit` (integer, optional): 1 to 500 (default 100).
- `offset` (integer, optional): >= 0 (default 0).

## Example Call

```json
{"symbol":"7203","bundle":"constituent","limit":50,"offset":0}
```

## Common Errors

- `DATA_UNAVAILABLE`: Shared-data root or manifest file unavailable (sub-code prefix `[SHARED_DATA_ROOT_UNSET]`, `[SHARED_DATA_FILE_NOT_FOUND]`, or `[INVALID_PATH_OUT_OF_ROOT]`).
- `INVALID_ARGUMENT`: Malformed `symbol`, unsupported `bundle`, abolished/unsupported `docTypeCode` (including `140`), or negative `offset` / non-positive `limit`.
- `LIMIT_EXCEEDED`: `limit` exceeds 500 or `offset` exceeds `int.MaxValue`.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/limit/description`: Maximum filings to return (1..500). Default 100.
- `/inputSchema/properties/offset/description`: 0-based paging offset. Default 0.
