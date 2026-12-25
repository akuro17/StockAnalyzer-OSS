# `sa_optimize_backtest`

- **Mode**: Read-Only

## Contract & Constraints

Grid search over the numbers of one backtest: runs every combination of parameterRanges with the application's own backtest engine (the same one as sa_run_backtest) and returns the best combinations by one metric of the backtest report. Give conditions exactly as for sa_run_backtest, but put {"$param": "<name>"} where a number goes: an indicator parameter value, the right-hand constant of a comparison, an offset, or a number of riskManagement, account or report. parameterRanges lists {name, start, end, step}, one per name used in $param (an unused name or an undefined $param is INVALID_ARGUMENT); a parameter takes start, start + step, ... up to the largest value not above end. An integer parameter (Period, offset) that meets a fractional value is INVALID_ARGUMENT. templateId is not accepted because a template cannot carry placeholders. The combinations are numbered from 0 in the order of parameterRanges, the first range changing slowest. At most 4 ranges and 500 combinations (the product of the value counts); more is LIMIT_EXCEEDED, the grid is never thinned. objective is the name of a report metric as sa_run_backtest writes it (call sa_get_capabilities for the list: totalPnL, maxDrawdownAmount, expectedPayoff, totalReturn, cagr, winRate, profitFactor, maxDrawdown, ulcerIndex, barSharpe, annualizedSharpe, annualizedSharpeAutocorrelationAdjusted, barSortino, annualizedSortino, annualizedSortinoAutocorrelationAdjusted, calmarFullPeriod, recoveryFactor, grossProfit, grossLoss, averageWin, averageLoss, payoffRatio, largestWin, largestLoss, averageHoldingPeriod, maxConsecutiveWins, maxConsecutiveLosses, maxDepthDrawdownDuration, longestDrawdownDuration, timeInMarket, exposure, exposureAdjustedCAGR); no new formula is defined. Only combinations whose objective has status Valid are ranked: the best value first (objectiveDirection Maximize, the default, or Minimize, for example for maxDrawdown), equal values in combination order; the others are counted in invalidCombinationCount. If none is Valid the ranking is empty (not an error). minTrades (default 1) is the fewest trades a combination must make in the ranked period to be eligible: a combination without trades has an objective (for example totalReturn 0) that says nothing, so it is not ranked; the ones left out are counted in belowMinTradesCombinationCount and in invalidCombinationCount, and minTrades is echoed. 0 ranks them. topK (1 to 10) is the number of ranked combinations returned. sensitivity of a ranked combination looks at the neighbours that differ in one parameter by one step (up to two per parameter): neighborCount is how many of them have a Valid objective, neighborMean, neighborMin and neighborMax are over those; it is null when none has. positiveInfinityCombinationCount is how many combinations had an infinite objective (for example a profit factor without a losing trade): they are not ranked and are part of invalidCombinationCount. outOfSampleStartDate (yyyy-MM-dd) splits the period: the combinations are ranked on startDate to the day before it, and each returned combination is also run on that date to endDate (outOfSample: objectiveValue and the metric status). symbol, timeFrame (D1, W1 or MN1), startDate, endDate, account, riskManagement, report and allowUnregistered mean what they mean for sa_run_backtest. compactReport true writes each metric in ranking[].metrics as its bare number (null when not Valid) and adds unavailableMetrics [{name, status}] when any are non-Valid; default false. Loaded bars are pre-checked via BacktestBarIntegrityValidator (`INVALID_ARGUMENT` on invalid OHLCV). warnings[] emits SIZING_NOTIONAL_SMALL using the maximum combination ratio max(sizingParameter * windowHighestClose / initialCapital) < BacktestSizingWarnRatio (default 0.01, when at least 1 combination traded), SAMPLE_TOO_SMALL when SweepRun.SampleCount (= evaluatedBarCount = return samples m = equity points - 1) is below BacktestMinBarsForRatioMetrics (default 20), LOW_TRADE_COUNT (one message, about the best ranked combination only: its in-sample trades and, with outOfSampleStartDate, its out-of-sample trades; fires when either is 1 up to BacktestMinTradesForConfidence - 1, default 30), OPEN_POSITION_AT_END (one message, when a run of the best combination ends with an open position), plus ZERO_FRICTION_ASSUMPTIONS / PRICE_LIMIT_ALWAYS_FILL when any sweep combination uses zero-friction or AlwaysFill defaults, and always emits PRICE_RETURN_EXCLUDES_DIVIDENDS and SURVIVORSHIP_BIAS_UNIVERSE. A call that runs out of time or is cancelled returns an error, never a partial ranking. The tool never changes anything and never fetches data.

Fill rules: see the Execution model section of sa_run_backtest; minTrades defaults to 1, so raise it for edge validation. profitFactor swings widely when lossTrades is very small; read it together with lossTrades, winRate and payoffRatio.

**Two-ticker conditions**: all 18 indicators with isCrossTicker can be a side. A two-ticker condition requires a D1 run (`UNSUPPORTED_TIME_FRAME` for W1/MN1 primary, including optional blank comparisons and with or without an end date). Either active side can read D1, W1 or MN1; an omitted `frame` reads D1. Existing tool-specific frame restrictions still apply. ComparisonSymbol is required (INVALID_ARGUMENT) except for Correlation, CrossCorrelation and RankCorrelation, where blank means Price vs Volume. It must be stored (SYMBOL_NOT_FOUND), at most 4 different ones per call (LIMIT_EXCEEDED), and one without any daily bar is INSUFFICIENT_MARKET_DATA. The indicator uses shared dates in D1 or shared ISO weeks/calendar months for W1/MN1, projected by the existing closed-period alignment. An unavailable value makes the condition false; nothing is filled. warnings has one sentence per comparison symbol with a missing bar: "Comparison data missing: {symbol} has no daily bar on {M} of {N} evaluation bars." With outOfSampleStartDate, M and N add the in-sample and out-of-sample bars (in-sample alone when nothing was ranked), so N differs from the out-of-sample bar count. Both symbols are paired by date: a comparison market that closes after the next open of the traded market gives look-ahead.

**Period comparison coverage**: Root `periodComparisonCoverage` contains `{symbol, frame, missingPeriods, evaluationPeriods}` for evaluated named W1/MN1 comparisons only. Counts are distinct selected periods within an evaluated unit, before the base-bar offset; missing periods lack a comparison bar. A row can be 0/0. Root `warnings` records missing period rows; daily diagnostics are unchanged. Grid variants form a period-key union within each sample; evaluated in-sample and out-of-sample intervals are added separately. See [the Backtest comparison contract](../../API_SPECIFICATION.md#two-symbol-conditions-in-the-backtest) for the shared R-A contract.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbol` | `string` | Yes | - | The symbol to test (a ticker from sa_list_tickers). |
| `conditions` | `object` | Yes | - | The conditions of sa_run_backtest with {"$param": name} placeholders where numbers go. |
| `parameterRanges` | `array` | Yes | - | The values of every placeholder: {name, start, end, step}. start, start + step, ... up to end. |
| `objective` | `string` | Yes | - | The report metric to rank by (a name from sa_get_capabilities backtestOptimization.objectives, for example annualizedSharpe). |
| `objectiveDirection` | `string` | No | enum: `["Maximize","Minimize"]` | Maximize (default: the highest value is best) or Minimize. |
| `topK` | `integer` | No | default: `10`, min: `1`, max: `10` | How many ranked combinations to return. Default and maximum 10. |
| `minTrades` | `integer` | No | default: `1`, min: `0` | The fewest trades a combination must make (in the ranked period) to be ranked. Default 1; 0 also ranks a combination that never traded. |
| `startDate` | `string` | No | - | First evaluated day, yyyy-MM-dd. Default: the start of the stored history. |
| `endDate` | `string` | No | - | Last evaluated day, yyyy-MM-dd. Default: the latest stored bar. |
| `outOfSampleStartDate` | `string` | No | - | Optional yyyy-MM-dd: rank on the days before it and also run the returned combinations from it to the end. |
| `timeFrame` | `string` | No | enum: `["D1","W1","MN1"]` | Time frame of the bars (D1, W1, MN1). Default D1. |
| `account` | `object` | No | - | Capital, cost, sizing and margin settings, as for sa_run_backtest; numbers may be placeholders. |
| `riskManagement` | `object` | No | - | {stopLossRatio, takeProfitRatio, dynamicExits}, as for sa_run_backtest; numbers may be placeholders. |
| `report` | `object` | No | - | Report settings, as for sa_run_backtest; numbers may be placeholders. |
| `allowUnregistered` | `boolean` | No | - | Accept a symbol that is not in the ticker list but has stored bars. Default false. |
| `compactReport` | `boolean` | No | - | Write every metric in ranking[].metrics as its bare number (null when its status is not Valid) and list non-Valid ones in unavailableMetrics [{name, status}] (only when any exist). Default false. |

## Example Call

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "conditions": {
    "entryLong": {
      "left": {
        "indicator": "RSI",
        "parameters": {
          "Period": {
            "$param": "period"
          }
        }
      },
      "comparison": "LessThan",
      "right": 30
    },
    "exitLong": {
      "left": {
        "indicator": "RSI",
        "parameters": {
          "Period": {
            "$param": "period"
          }
        }
      },
      "comparison": "GreaterThan",
      "right": 70
    }
  },
  "parameterRanges": [
    {
      "name": "period",
      "start": 5,
      "end": 21,
      "step": 2
    }
  ],
  "objective": "annualizedSharpe",
  "topK": 5
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/conditions/description`: The conditions of sa_run_backtest with {"$param": name} placeholders where numbers go.
- `/inputSchema/properties/topK/description`: How many ranked combinations to return. Default and maximum 10.
- `/inputSchema/properties/outOfSampleStartDate/description`: Optional yyyy-MM-dd: rank on the days before it and also run the returned combinations from it to the end.
- `/inputSchema/properties/compactReport/description`: Write every metric in ranking[].metrics as its bare number (null when its status is not Valid) and list non-Valid ones in unavailableMetrics [{name, status}] (only when any exist). Default false.
