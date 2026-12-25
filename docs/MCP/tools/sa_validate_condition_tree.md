# `sa_validate_condition_tree`

- **Mode**: Read-Only

## Contract & Constraints

Validates a screener conditionTree or backtest conditions without reading market data. Returns valid:true with structural metrics (node count, depth, rendered comparisons) on success, or valid:false with the first binding error (code, message, path, hint) on invalid input. Read-only.

**Two-ticker conditions** (kind backtest): all 18 indicators with `isCrossTicker` may use a D1, W1 or MN1 side on a D1 primary (omitted side `frame` is D1). A W1/MN1 primary is rejected even for the three optional-blank indicator types. `ComparisonSymbol` is required except for Correlation, CrossCorrelation and RankCorrelation; a supplied symbol must be in the ticker list. A violation gives `valid: false` with the binding issue. This tool does not evaluate bars or return period coverage; see [the Backtest comparison contract](../../API_SPECIFICATION.md#two-symbol-conditions-in-the-backtest).

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `kind` | `string` | Yes | enum: `["screener","backtest"]` | The kind of condition to validate ('screener' or 'backtest'). |
| `conditionTree` | `object` | No | - | The condition tree to validate when kind is 'screener'. |
| `conditions` | `object` | No | - | The conditions object to validate when kind is 'backtest'. |
| `timeFrame` | `string` | No | enum: `["M1","M5","M15","M30","H1","H4","D1","W1","MN1"]` | The evaluated timeframe for backtest conditions (D1, W1, MN1). Default is D1. |

## Example Call

```json
{
  "kind": "screener",
  "conditionTree": {
    "left": {
      "price": "Close"
    },
    "comparison": "GreaterThan",
    "right": 100
  }
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `UNSUPPORTED_TIMEFRAME`: Requested timeFrame is not supported for stored bars or this tool.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

### Purpose and usage

Validates a screener conditionTree or backtest conditions without reading market data. Returns valid:true with structural metrics (node count, depth, rendered comparisons) on success, or valid:false with the first binding error (code, message, path, hint) on invalid input. Read-only.

- `/inputSchema/properties/kind/description`: The kind of condition to validate ('screener' or 'backtest').
- `/inputSchema/properties/conditionTree/description`: The condition tree to validate when kind is 'screener'.
- `/inputSchema/properties/conditions/description`: The conditions object to validate when kind is 'backtest'.
- `/inputSchema/properties/timeFrame/description`: The evaluated timeframe for backtest conditions (D1, W1, MN1). Default is D1.
