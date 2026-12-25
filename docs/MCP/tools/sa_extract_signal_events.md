# `sa_extract_signal_events`

- **Mode**: Read-Only

## Contract & Constraints

Extracts bars where a user-defined condition evaluates to true (same syntax as sa_run_backtest conditions root; supports `CrossesAbove`, `CrossesBelow`, `Rising`, and `Falling`, where `Rising`/`Falling` take `bars` instead of `right`). Returns the matching bars with timestamps, close prices, leaf-level comparison breakdowns, elapsed bars since previous event, forward return diagnostics (close-to-close and next-open-to-close), and optional full boolean series across the evaluation window. includeEventStudy true (needs forwardBars) adds eventStudy: for every horizon and both bases, over ALL events of the call (also those maxEvents cuts off), count, missingCount (events without that horizon), mean, median, stdDev (population, divisor n), min, max and positiveRatio (share of returns above 0); the figures are ratios (0.05 = 5%) and null when there is no value. compactRows true returns events as [] and writes eventColumns plus eventRows (one row per event, with comparisons as [path, left, right, result] tuples) to save tokens; default false. Events of EveryTrueBar overlap, so the figures are descriptive, not a significance test.

**Two-ticker conditions**: all 18 indicators with isCrossTicker can be a side. A two-ticker condition requires a D1 run (`UNSUPPORTED_TIME_FRAME` for W1/MN1 primary, including optional blank comparisons and with or without an end date). Either active side can read D1, W1 or MN1; an omitted `frame` reads D1. Existing tool-specific frame restrictions still apply. ComparisonSymbol is required (INVALID_ARGUMENT) except for Correlation, CrossCorrelation and RankCorrelation, where blank means Price vs Volume. It must be stored (SYMBOL_NOT_FOUND), at most 4 different ones per call (LIMIT_EXCEEDED), and one without any daily bar is INSUFFICIENT_MARKET_DATA. The indicator uses shared dates in D1 or shared ISO weeks/calendar months for W1/MN1, projected by the existing closed-period alignment. An unavailable value makes the condition false; nothing is filled. warnings says on how many bars the comparison symbol is missing: "Comparison data missing: {symbol} has no daily bar on {M} of {N} evaluation bars."

**Period comparison coverage**: Root `periodComparisonCoverage` contains `{symbol, frame, missingPeriods, evaluationPeriods}` for evaluated named W1/MN1 comparisons only. Counts are distinct selected periods within an evaluated unit, before the base-bar offset; missing periods lack a comparison bar. A row can be 0/0. Root `warnings` records missing period rows; daily diagnostics are unchanged. Counts use the evaluation window before event filters, offsets or paging. Period inputs are cut at the effective end even when `endDate` is omitted; D1 comparisons retain their original input window and limit. See [the Backtest comparison contract](../../API_SPECIFICATION.md#two-symbol-conditions-in-the-backtest) for the shared R-A contract.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbol` | `string` | Yes | - | The symbol to test (a ticker from sa_list_tickers). |
| `timeFrame` | `string` | Yes | enum: `["M1","M5","M15","M30","H1","H4","D1","W1","MN1"]` | Time frame of the bars (D1, W1, MN1). |
| `condition` | `object` | Yes | - | A condition group {operator: And\|Or, children: [...]} or a single comparison {left, comparison, right}. |
| `startDate` | `string` | No | - | First evaluated day, yyyy-MM-dd. Default: start of stored history. |
| `endDate` | `string` | No | - | Last evaluated day, yyyy-MM-dd. Default: latest stored bar. |
| `eventMode` | `string` | No | enum: `["EveryTrueBar","FirstTrueBarOfRun"]` | Event filter mode: EveryTrueBar (default, every bar matching condition) or FirstTrueBarOfRun (only the initial true bar of consecutive matches). |
| `forwardBars` | `array` | No | - | Forward bar horizons (each 1..60, at most 8 horizons). |
| `includeEventStudy` | `boolean` | No | - | true adds eventStudy: count, missingCount, mean, median, stdDev, min, max and positiveRatio of the forward returns per horizon and basis over all events (before maxEvents). Needs forwardBars. Default false. |
| `maxEvents` | `integer` | No | default: `200`, min: `1`, max: `200` | Most events to return. Default and maximum 200. |
| `order` | `string` | No | enum: `["OldestFirst","NewestFirst"]` | Output ordering: OldestFirst (default) or NewestFirst. |
| `includeBooleanSeries` | `boolean` | No | - | Include boolean series for every bar in the evaluation window. Default false. |
| `compactRows` | `boolean` | No | - | true returns 'events' as [] and writes 'eventColumns' plus 'eventRows' (one row per event, comparisons as [path, left, right, result]). Default false. |
| `allowUnregistered` | `boolean` | No | - | Accept a symbol that is not in the ticker list but has stored bars. Default false. |

## Example Call

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "condition": {
    "left": {
      "indicator": "RSI",
      "parameters": {
        "Period": 14
      }
    },
    "comparison": "LessThan",
    "right": 30
  },
  "eventMode": "FirstTrueBarOfRun",
  "forwardBars": [
    5,
    10
  ],
  "maxEvents": 50
}
```

## Common Errors

- `INSUFFICIENT_MARKET_DATA`: Not enough stored bars or overlapping dates to compute the result.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds.
- `UNSUPPORTED_TIMEFRAME`: Requested timeFrame is not supported for stored bars or this tool.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/includeEventStudy/description`: true adds eventStudy: count, missingCount, mean, median, stdDev, min, max and positiveRatio of the forward returns per horizon and basis over all events (before maxEvents). Needs forwardBars. Default false.
- `/inputSchema/properties/maxEvents/description`: Most events to return. Default and maximum 200.
- `/inputSchema/properties/compactRows/description`: true returns 'events' as [] and writes 'eventColumns' plus 'eventRows' (one row per event, comparisons as [path, left, right, result]). Default false.
