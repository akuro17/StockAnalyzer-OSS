# `sa_get_ai_drawings`

- **Mode**: Read-Only (`--enable-drawings-write`)

## Contract & Constraints

Reads the isolated AI-owned drawing document under `Data/Drawings/AI/{ticker}.{timeframe}.ai.json` and optionally its append-only audit log (`Data/Drawings/AI/audit/{ticker}.{timeframe}.audit.jsonl`). Offered only when `--enable-drawings-write` is supplied; never reads or modifies user drawings under `Data/Drawings`.

- **Synthetic Refusal**: Synthetic symbol expressions (`+`, `-`, `*`, `/`) have no drawing storage and fail with `FORBIDDEN_OPERATION`.
- **Adoption & As-Of Transparency**: Reports each object's `owner`, `adoptionStatus` (`Pending`, `Adopted`, `Rejected`), `adoptedUserObjectId`, and `evidence` (`asOfDate`, `isRetrospective`).

Read-only access never repairs an interrupted exchange or purges audit entries. While a per-document exchange marker exists, both values of `includeAudit` return `DATA_UNAVAILABLE`, even if the document has not been created yet. When requested, the audit and drawing document are read from the same published generation. `auditLimit` limits the returned events, not the stored history; a historical audit larger than the write budget can still be read.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbol` | `string` | Yes | Valid physical ticker | Ticker symbol (`7203-T`, `MSFT`, etc.). |
| `timeFrame` | `string` | Yes | enum: `["D1","W1","MN1"]` | Chart time frame of the stored AI drawing document. |
| `context` | `string` | No | default: `"Standard"` | Drawing context name. |
| `allowUnregistered` | `boolean` | No | default: `false` | Accept unregistered physical symbols that have stored daily bars. |
| `includeAudit` | `boolean` | No | default: `false` | Include recent audit log entries. |
| `auditLimit` | `integer` | No | default: `50`, min: `1`, max: `500` | Maximum number of recent audit events returned. |

## Example Call

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "includeAudit": true,
  "auditLimit": 20
}
```

## Original declarations

Pass `includeDeclarations:true` to add the matching original `path`, `freehand`, or `text` directly to each typed entry under `objects[]`. No sampled, transformed, or simplified controls are substituted. Omitting the flag or passing false preserves the prior response. Old points-only objects have no declaration field even when opted in. This flag does not affect audit selection.

## Common Errors

- `FORBIDDEN_OPERATION`: Symbol is a synthetic expression.
- `DATA_UNAVAILABLE`: Existing AI drawing file is corrupt or exceeds size bounds.
- `INVALID_ARGUMENT`: Missing required argument or unsupported `timeFrame`.

### TransformedGroup

Only `includeDeclarations:true` returns stored groups in a separate `groups` array when present. Entries use the same objectId, owner, typeName, adoption status and evidence conventions as objects, and contain the original `group` declaration. Groups never appear as leaf objects. Reading does not adopt them or expand references into other contexts.
