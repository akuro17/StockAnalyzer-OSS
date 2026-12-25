# `sa_run_portfolio_backtest`

- **Mode**: Read-Only

## Contract & Constraints

Runs an independent-sleeves portfolio backtest across multiple symbols with equal capital allocation, reporting individual sleeve results and composite portfolio performance. Give either symbols (1 to 50 tickers), groupId, or symbolsFromResultId (mutually exclusive). Give either conditions or templateId (mutually exclusive). Capital is equally divided across sleeves: sleeveCapital = initialCapital / N (decimal precision). Each sleeve runs independently through the core backtest engine. Loaded bars are pre-checked by BacktestBarIntegrityValidator; invalid OHLCV fails with INVALID_ARGUMENT enumerating invalid symbols (up to MaxReturnedWarnings) with date, O/H/L/C/V, and violation codes. Symbols with insufficient data remain as cash. Outputs individual sleeve metrics and composite portfolio equity, return, drawdown and pooled trade statistics. notes[] appends SIZING_NOTIONAL_SMALL when FixedQuantity and pooledTrades >= 1 with portfolio sum sum_i(sizingParameter * sleeveHighestClose_i) / initialCapital < BacktestSizingWarnRatio (default 0.01), SAMPLE_TOO_SMALL when the smallest succeeded sleeve evaluatedBarCount (return samples m = equity points - 1) is below BacktestMinBarsForRatioMetrics (default 20), ZERO_FRICTION_ASSUMPTIONS when commission and slippage are all 0, PRICE_LIMIT_ALWAYS_FILL when priceLimitFillMode is AlwaysFill, and always includes PRICE_RETURN_EXCLUDES_DIVIDENDS and SURVIVORSHIP_BIAS_UNIVERSE. allocation defaults to 'Equal'; maxConcurrentPositions is not accepted in the independent sleeves model. compactReport true writes each symbol's five metrics as bare numbers (null when not Valid) and adds unavailableMetrics [{name, status, reason}] and metricUnits to every symbol result; the numbers are the same.

**Two-ticker conditions**: all 18 indicators with isCrossTicker can be a side. A two-ticker condition requires a D1 run (`UNSUPPORTED_TIME_FRAME` for W1/MN1 primary, including optional blank comparisons and with or without an end date). Either active side can read D1, W1 or MN1; an omitted `frame` reads D1. Existing tool-specific frame restrictions still apply. ComparisonSymbol is required (INVALID_ARGUMENT) except for Correlation, CrossCorrelation and RankCorrelation, where blank means Price vs Volume. It must be stored (SYMBOL_NOT_FOUND), at most 4 different ones per call (LIMIT_EXCEEDED), and one without any daily bar is INSUFFICIENT_MARKET_DATA. The indicator uses shared dates in D1 or shared ISO weeks/calendar months for W1/MN1, projected by the existing closed-period alignment. An unavailable value makes the condition false; nothing is filled. notes has one sentence per comparison symbol with a missing bar: "Comparison data missing: {symbol} has no daily bar on some evaluation bars of {X} of {Y} symbols (max {M} of {N} bars)." Both symbols are paired by date: a comparison market that closes after the next open of the traded market gives look-ahead.

**Period comparison coverage**: Root `periodComparisonCoverage` contains `{symbol, frame, missingPeriods, evaluationPeriods}` for evaluated named W1/MN1 comparisons only. Counts are distinct selected periods within an evaluated unit, before the base-bar offset; missing periods lack a comparison bar. A row can be 0/0. Root `warnings` records missing period rows; daily diagnostics are unchanged. Each successfully evaluated sleeve counts once. Period warnings are in root `warnings`; daily comparison messages remain in `notes`. See [the Backtest comparison contract](../../API_SPECIFICATION.md#two-symbol-conditions-in-the-backtest) for the shared R-A contract.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | No | - | Symbols to test (1 to 50). Mutually exclusive with groupId and symbolsFromResultId. |
| `groupId` | `string` | No | - | Guid of a saved ticker group (from sa_list_ticker_groups) to test. Mutually exclusive with symbols and symbolsFromResultId. |
| `symbolsFromResultId` | `string` | No | - | Handle id from sa_run_screener or sa_filter_tickers (storeResult true). Mutually exclusive with symbols and groupId. |
| `resultOffset` | `integer` | No | default: `0`, min: `0` | 0-based start index within symbolsFromResultId. Default 0. |
| `resultLimit` | `integer` | No | min: `1`, max: `50` | Maximum symbols to read from symbolsFromResultId (1..50). |
| `conditions` | `object` | No | - | The entry, exit and reverse conditions. Exactly one of conditions and templateId. |
| `templateId` | `string` | No | - | Id of a saved backtest-condition template (sa_list_templates with templateType backtestCondition). Exactly one of conditions and templateId. |
| `allocation` | `string` | No | enum: `["Equal"]` | Capital allocation model across symbols. Only 'Equal' is supported. |
| `startDate` | `string` | No | - | First evaluated day, yyyy-MM-dd. Default: start of stored history. |
| `endDate` | `string` | No | - | Last evaluated day, yyyy-MM-dd. Default: latest stored bar. |
| `timeFrame` | `string` | No | enum: `["D1","W1","MN1"]` | Time frame of the bars (D1, W1, MN1). Default D1. |
| `account` | `object` | No | - | Account capital, cost, sizing, margin and execution-realism settings (applied equally per sleeve). |
| `riskManagement` | `object` | No | - | Optional stop-loss, take-profit and dynamic exits: {stopLossRatio, takeProfitRatio, dynamicExits}. |
| `report` | `object` | No | - | Report settings: {annualRiskFreeRate, annualMar, annualPeriodsD1, bootstrapSeed, bootstrapIterations}. |
| `maxReturnedTradesPerSymbol` | `integer` | No | default: `0`, min: `0`, max: `200` | Most trades to list per symbol (default 0; maximum 200). |
| `includeEquityCurve` | `string` | No | enum: `["None","Weekly","Monthly"]` | Add composite equity curve: None (default), Weekly or Monthly. |
| `allowUnregistered` | `boolean` | No | - | Accept symbols that are not in the ticker list but have stored bars. Default false. |
| `compactReport` | `boolean` | No | - | Write each metric as a bare number (null unless Valid), plus unavailableMetrics and metricUnits. Default false. |

## Example Call

```json
{
  "symbols": [
    "AAPL",
    "MSFT"
  ],
  "timeFrame": "D1",
  "conditions": {
    "entryLong": {
      "left": {
        "price": "Close"
      },
      "comparison": "GreaterThan",
      "right": {
        "price": "Close",
        "offset": 1
      }
    },
    "exitLong": {
      "left": {
        "price": "Close"
      },
      "comparison": "LessThan",
      "right": {
        "price": "Close",
        "offset": 1
      }
    }
  }
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds.
- `TEMPLATE_NOT_FOUND`: No saved template matches the given templateType and templateId.
- `UNSUPPORTED_TIMEFRAME`: Requested timeFrame is not supported for stored bars or this tool.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/symbols/description`: Symbols to test (1 to 50). Mutually exclusive with groupId and symbolsFromResultId.
- `/inputSchema/properties/groupId/description`: Guid of a saved ticker group (from sa_list_ticker_groups) to test. Mutually exclusive with symbols and symbolsFromResultId.
- `/inputSchema/properties/symbolsFromResultId/description`: Handle id from sa_run_screener or sa_filter_tickers (storeResult true). Mutually exclusive with symbols and groupId.
- `/inputSchema/properties/resultOffset/description`: 0-based start index within symbolsFromResultId. Default 0.
- `/inputSchema/properties/resultLimit/description`: Maximum symbols to read from symbolsFromResultId (1..50).
- `/inputSchema/properties/conditions/description`: The entry, exit and reverse conditions. Exactly one of conditions and templateId.
- `/inputSchema/properties/riskManagement/description`: Optional stop-loss, take-profit and dynamic exits: {stopLossRatio, takeProfitRatio, dynamicExits}.
