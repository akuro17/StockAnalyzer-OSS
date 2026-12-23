# `sa_mutate_ai_drawings`

- **Mode**: Write (`--enable-drawings-write`)

## Contract & Constraints

Creates, updates, or deletes isolated AI-owned drawings under `Data/Drawings/AI/{ticker}.{timeframe}.ai.json` using cross-process file locking, expected-revision CAS (`expectedRevision`), `AllOrNothing` batch validation, atomic `.tmp` swap, and append-only audit logging. Offered only with `--enable-drawings-write`; never mutates user drawings under `Data/Drawings` or user-adopted copies.

- **Channel-Derived Ownership**: Server forces `owner = Ai`; passing `owner: "User"` fails closed with `FORBIDDEN_OPERATION`. Objects with `adoptionStatus != Pending` cannot be mutated or deleted by AI.
- **Causal As-Of & Data-Tab Calculations**: When `asOfDate` is specified and any control point is dated after `asOfDate`, `isRetrospective` is marked `true` with a warning; `includeCalculatedValues: true` loads bars strictly up to the earliest `asOfDate`.
- **Bounds**: `operations` 1..32 per call; max 200 AI objects per context; max 256 control points per object; max 2000 text characters; corrupt existing `.ai.json` files fail with `DATA_UNAVAILABLE` and are never overwritten.

The complete drawing document and the complete audit JSONL each have an independent 1,048,576-byte limit. The service measures the actual UTF-8 output, including any required separator before new audit events. Equality is allowed. If either candidate exceeds its limit, `LIMIT_EXCEEDED` leaves the drawing, revision and audit unchanged. The document and audit are committed together under the same key lock; a writable entry point recovers a provable interrupted exchange before evaluating a new revision. Damaged audit lines and unmarked backups with unknown provenance are preserved, not silently discarded.

No MCP tool rotates or purges the audit. Explicit Core maintenance can retain the configured count and age (defaults: 500 entries and 90 days), without advancing the drawing revision. A subsequent mutation must still fit, including its own new events.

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

## Typed original controls (opt-in)

Instead of `points` / `styleAndParameters`, supply exactly one key directly on a create/update operation and its corresponding `typeName`:

| typeName | Key | Contents |
|---|---|---|
| VectorPath | path | `domain`, `commands`, optional `style` and six-component `transform` |
| Freehand | freehand | Original `points` and optional `smoothing`; omitted smoothing is None with zero epsilon |
| Text | text | `position`, `text`, optional `style`; maximum 2,000 UTF-16 units |

Vector commands: MoveTo / LineTo (`point`), QuadTo (`control1,point`), CubicTo (`control1,control2,point`), ArcTo (`rx,ry,xAxisRotationDeg,largeArc,sweepClockwise,point`), Close. Tag each point with its path domain: `DataTimePrice,time,price` or `NormalizedViewport,x,y`. An explicit transform contains `m11,m12,m21,m22,offsetX,offsetY`. Maximum 256 original controls and 512 commands, at most one Close per subpath. Freehand/text use `kind,utcTime,price` or `kind,xValue,price`, not storage-only `yValue`. Use enum names, not integer codes. Unknown drawing payload keys, duplicate payloads and mixed legacy/declarative controls are rejected. The former points-only route and its outputs are unchanged.

Example operation: `{"kind":"create","objectId":"11111111-1111-1111-1111-111111111111","typeName":"Text","text":{"position":{"kind":"UtcTime","utcTime":"2026-01-15T00:00:00Z","price":2500},"text":"Support","style":{"alignment":"Center"}},"evidence":{"createdBy":"analyst","reason":"Review"}}`.

## Common Errors

- `CONFLICT`: `expectedRevision` does not match the current document revision, or duplicate `objectId` on `create`.
- `FORBIDDEN_OPERATION`: Synthetic symbol, `owner: "User"` claim, or target object is already adopted/rejected.
- `SERVER_BUSY`: Cross-process lock acquisition timed out.
- `DATA_UNAVAILABLE`: Existing `.ai.json` file is corrupt or oversized.

### TransformedGroup

Use `typeName:"TransformedGroup"` and a sibling `group` object with `name`, `domain`, `transform`, and `children`. The transform has seven numbers: pivotX, pivotY, translateX, translateY, rotationDeg, scaleX and scaleY. Each child contains childId, isSubgroup and domain; the domain is DataTimePriceLinear or NormalizedScreenOverlay. All references must resolve in the same isolated context and carry the same domain. No client-supplied child owner. The whole resulting graph is validated before a single document revision and its audit rows are published. At most 16 children per AI group, independently of the 16 evidence references. Do not mix group with points, styleAndParameters or single-shape declarations.
