# `sa_get_settings`

- **Mode**: Read-Only

## Contract & Constraints

Returns dataset identity (`dataSetId` matching `^[0-9a-f]{8}$`, registered `tickerCount`, and `latestBarDate`, which is `null` when `tickerCount == 0`; two distinct path spellings to the same directory may produce different `dataSetId` hashes) alongside selected StockAnalyzer settings that shape what the tools accept: the default symbol, screener and backtest condition limits, the zigzag threshold (percent) and the prediction window. File locations, credentials and interface settings are never returned. Without section, all sections are returned.

The same allowlist applies to `stockanalyzer://settings/current`. Neither surface exposes `CrossTickerAlignment:MaxGapBars`. For this MCP process's effective calculation parameter, call [sa_get_capabilities](sa_get_capabilities.md) with `includeLimits: true`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `section` | `string` | No | enum: `["chart","screener","backtest","marketStructure","prediction"]` | Only this section. |

## Example Call

```json
{
  "section": "Screener"
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

### Purpose and usage

Returns selected StockAnalyzer settings that shape what the tools accept: the default symbol, screener and backtest condition limits, the zigzag threshold (percent) and the prediction window, plus dataSetId, tickerCount, and latestBarDate for the active market-data folder. File locations, credentials and interface settings are never returned. Without section, all sections are returned.
