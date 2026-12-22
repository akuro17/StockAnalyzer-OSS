# `sa_get_symbol_coverage`

- **Mode**: Read-Only

## Contract & Constraints

Retrieves dataset identity (`dataSetId`, `tickerCount`, `latestBarDate`; `latestBarDate` is `null` when no queried symbol has stored bars), time-series data coverage (stored bar counts, earliest and latest timestamps, and `invalidBarCount` across D1, W1, MN1 via `CandleInvariant.IsValidBar`), and metadata status for the given symbols. Each `timeFrames[]` entry always includes `invalidBarCount` and includes `firstInvalidBarDate` (`yyyy-MM-dd`, oldest violating bar) iff `invalidBarCount >= 1`. Duplicate symbols are returned once. A time frame whose stored bars could not be read is named in `unreadableTimeFrames`, not reported as having no data. At most 100 symbols per call. Read-only. A bar is invalid when it breaks an OHLCV rule (for example high below low, or a price of 0 or less; the seven violation codes are listed in docs/ReferenceManual/10_installation_and_data_pipeline.md, section 6). The fetch step (update_daily.py) keeps invalid bars as fetched and only logs a warning; backtest tools refuse a symbol that has an invalid bar with INVALID_ARGUMENT, so check invalidBarCount before running a backtest.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | Yes | - | The symbols to inspect. Duplicate symbols are folded. At most 100 symbols per call. |

## Example Call

```json
{
  "symbols": [
    "7203-T",
    "6758-T"
  ]
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

### Purpose and usage

Retrieves time-series data coverage (stored bar counts, earliest and latest timestamps, invalidBarCount, and firstInvalidBarDate across D1, W1, MN1), metadata status, and instance identity (dataSetId, tickerCount, latestBarDate) for the given symbols. Duplicate symbols are returned once. A time frame whose stored bars could not be read is named in unreadableTimeFrames, not reported as having no data. At most 100 symbols per call. Read-only.

- `/inputSchema/properties/symbols/description`: The symbols to inspect. Duplicate symbols are folded. At most 100 symbols per call.
