# `sa_get_ai_drawings`

- **Mode**: Read-Only (`--enable-drawings-write`)

## Contract & Constraints

Reads the isolated AI-owned drawing document under `Data/Drawings/AI/{ticker}.{timeframe}.ai.json` and optionally its append-only audit log (`Data/Drawings/AI/audit/{ticker}.{timeframe}.audit.jsonl`). Offered only when `--enable-drawings-write` is supplied; never reads or modifies user drawings under `Data/Drawings`.

- **Synthetic Refusal**: Synthetic symbol expressions (`+`, `-`, `*`, `/`) have no drawing storage and fail with `FORBIDDEN_OPERATION`.
- **Adoption & As-Of Transparency**: Reports each object's `owner`, `adoptionStatus` (`Pending`, `Adopted`, `Rejected`), `adoptedUserObjectId`, and `evidence` (`asOfDate`, `isRetrospective`).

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

## Common Errors

- `FORBIDDEN_OPERATION`: Symbol is a synthetic expression.
- `DATA_UNAVAILABLE`: Existing AI drawing file is corrupt or exceeds size bounds.
- `INVALID_ARGUMENT`: Missing required argument or unsupported `timeFrame`.
