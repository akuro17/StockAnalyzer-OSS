# `sa_mutate_ai_drawings`

- **Mode**: Write (`--enable-drawings-write`)

## Contract & Constraints

Creates, updates, or deletes isolated AI-owned drawings under `Data/Drawings/AI/{ticker}.{timeframe}.ai.json` using cross-process file locking, expected-revision CAS (`expectedRevision`), `AllOrNothing` batch validation, atomic `.tmp` swap, and append-only audit logging. Offered only with `--enable-drawings-write`; never mutates user drawings under `Data/Drawings` or user-adopted copies.

- **Channel-Derived Ownership**: Server forces `owner = Ai`; passing `owner: "User"` fails closed with `FORBIDDEN_OPERATION`. Objects with `adoptionStatus != Pending` cannot be mutated or deleted by AI.
- **Causal As-Of & Data-Tab Calculations**: When `asOfDate` is specified and any control point is dated after `asOfDate`, `isRetrospective` is marked `true` with a warning; `includeCalculatedValues: true` loads bars strictly up to the earliest `asOfDate`.
- **Bounds**: `operations` 1..32 per call; max 200 AI objects per context; max 256 control points per object; max 2000 text characters; corrupt existing `.ai.json` files fail with `DATA_UNAVAILABLE` and are never overwritten.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbol` | `string` | Yes | Physical ticker (no synthetics) | Target ticker symbol. |
| `timeFrame` | `string` | Yes | enum: `["D1","W1","MN1"]` | Target chart time frame. |
| `context` | `string` | No | default: `"Standard"` | Drawing context name. |
| `expectedRevision` | `integer` | Yes | min: `0` | Expected document revision (`0` for new document). |
| `operations` | `array` | Yes | minItems: `1`, maxItems: `32` | Batch of `create`, `update`, or `delete` operations. |
| `allowUnregistered` | `boolean` | No | default: `false` | Accept unregistered physical symbols that have stored daily bars. |
| `includeCalculatedValues` | `boolean` | No | default: `false` | Compute Data-tab `DrawingValueCatalog` values after mutation. |

## Example Call

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "expectedRevision": 0,
  "operations": [
    {
      "kind": "create",
      "objectId": "11111111-1111-1111-1111-111111111111",
      "typeName": "HorizontalLine",
      "points": [
        { "kind": "UtcTime", "utcTime": "2026-01-15T00:00:00Z", "price": 2500 }
      ],
      "evidence": {
        "createdBy": "ai-analyst",
        "reason": "Key horizontal support"
      }
    }
  ]
}
```

## Common Errors

- `CONFLICT`: `expectedRevision` does not match the current document revision, or duplicate `objectId` on `create`.
- `FORBIDDEN_OPERATION`: Synthetic symbol, `owner: "User"` claim, or target object is already adopted/rejected.
- `SERVER_BUSY`: Cross-process lock acquisition timed out.
- `DATA_UNAVAILABLE`: Existing `.ai.json` file is corrupt or oversized.
