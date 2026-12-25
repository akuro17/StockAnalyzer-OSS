# `sa_run_backtest`

- **Mode**: Read-Only

## Contract & Constraints

Runs one backtest on the stored bars of one symbol (daily D1, weekly W1 or monthly MN1) with the application's own backtest engine (the Backtest window's Legacy execution model) and returns the performance report, the trades and the run fingerprint. Call sa_get_capabilities first for indicator types, parameters and series; indicators that look ahead are not allowed. Give either conditions or templateId: templateId runs a saved backtest-condition template (ids from sa_list_templates with templateType backtestCondition) with its own conditions and risk settings; riskManagement must then be omitted, and the template's sides must use the evaluated time frame or a coarser one. conditions has up to six roots: entryLong, entryShort, exitLong, exitShort, reverseLong, reverseShort. entryLong/entryShort open a long/short position, exitLong/exitShort close it, reverseLong flips a short position to long and reverseShort flips a long position to short (a reverse root acts only while a position is held). Give at least one root, normally an entry. A root is a group {operator: And|Or, children: [...]} of groups and comparisons, or one comparison. A comparison is {left: side, comparison: GreaterThan|GreaterThanOrEqual|LessThan|LessThanOrEqual|Equal|NotEqual, right: number | side}. Besides those, CrossesAbove, CrossesBelow, Rising, Falling are accepted as comparison and are expanded exactly into the comparisons above, joined by And (the result shows the expansion): CrossesAbove = left > right now and left <= right one bar earlier; CrossesBelow = left < right now and left >= right one bar earlier (a number as right stays that number); Rising and Falling take bars N (1 up to the largest offset) instead of right: every one of the last N bar-to-bar steps of left goes up (Rising) or down (Falling), that is left[0] > left[1] and left[1] > left[2] ... and left[N-1] > left[N] for Rising. The expanded comparisons count against the tree-size limits; an offset that the expansion would push past the largest offset is INVALID_ARGUMENT. A side names exactly one of indicator (with optional parameters and outputSeriesName) or price (Close, Open, High, Low, ...), plus an optional offset (bars back from the evaluated bar, default 0) and an optional frame (D1|W1|MN1, the evaluated frame or a coarser one; a finer one is UNSUPPORTED_TIMEFRAME) that reads the side on that frame's bars: the value shown at a bar is that of the previous CLOSED period containing the bar (a W1 side on a daily bar is last week's value, never the running week's), and a bar with no closed period yet does not match. Example: {"entryLong":{"left":{"indicator":"RSI","parameters":{"Period":14}},"comparison":"LessThan","right":30},"exitLong":{"left":{"indicator":"RSI","parameters":{"Period":14}},"comparison":"GreaterThan","right":70}}. startDate and endDate (yyyy-MM-dd, inclusive) default to the stored history (at most the latest 10000 bars); bars before startDate warm the indicators up. account sets initialCapital, commissionFlat, commissionPerUnit, slippageRatio, sizingModel (FixedQuantity or PercentOfEquity), sizingParameter, initialMarginRatio, maintenanceMarginRatio and liquidationPenaltyRatio, and the execution-realism keys maxVolumeParticipationRatio (number in (0, 1], the most of a bar's volume an order may take; omitted means no limit), volumeConstraintMode (RejectIfExceeds, ClampAndCancelRemainder, ClampAndCarryOverRemainder; has no effect without maxVolumeParticipationRatio), shortBorrowAnnualRate (simple annual borrow rate of a short position, 0 to 1, 0.02 = 2%; default 0), borrowFeeBasisMode (EntryPriceFixed, MarkToMarketDaily) and priceLimitFillMode (AlwaysFill, RejectIfAtLimitPrice); the result echoes these five only when the call names them, and naming one with its default value gives the same reproducibilityHash as leaving it out, and the same runFingerprint when the number is written with the same number of decimals (the fingerprint encodes the decimal scale: 0 and 0.0, or 0.02 and 0.020, differ); riskManagement sets stopLossRatio and takeProfitRatio of the entry price (0.05 = 5%), and dynamicExits (maxHoldingBars, atrStop, atrTarget, trailingStop); report sets annualRiskFreeRate, annualMar, annualPeriodsD1 (daily bars per year, for the annualised metrics), bootstrapSeed and bootstrapIterations (the report's bootstrap confidence intervals). Omitted values are the Backtest window's factory defaults, not the values saved in the window; the result echoes every effective value. The supported time frames are D1, W1, MN1; the Legacy execution model is used. The result lists the first maxReturnedTrades trades in the order the engine closed them (default and maximum 200; totalTrades is the true count) and engine warnings by code (engineWarnings.total and byCode count every warning; items lists the other warnings first and the StaleBreachOrderCancelled items fill the remaining slots, at most MaxReturnedWarnings). Each trade carries mfePrice and maePrice (largest favourable and adverse excursion from the entry price, in price units, never negative, measured on bar highs and lows so the order inside a bar is unknown, from the actual fill prices so slippage is already inside them and commissions are not included; prices that are certain to come after the exit are not counted) and mfePercent and maePercent (the same as percent of the entry price; null when the entry price is not positive), and stopLevelAtExit (stop price threshold at exit when exited via a stop; null otherwise). With includeExitLevel true (default false) each trade also carries exitLevel, the trigger level of the stop or limit order that closed it (the stop price for a stop-loss, ATR stop or trailing stop, the limit price for a take-profit or ATR target; null for a market exit such as a condition exit or Time Stop). tradesOffset (default 0, 0 or more) skips that many closed trades so a run with more than 200 trades can be read page by page: the page is trades[tradesOffset ..], an offset at or past totalTrades gives an empty page with truncated false, and the result echoes tradesOffset when it is above 0. When the run ends with an identifiable position still open, openPosition {side, entryDate, entryPrice, quantity, entryFee, valuationDate, unrealizedNet, isIncludedInReport} describes it and is omitted when the run ends flat or the entry cannot be identified: unrealizedNet is what the report total holds beyond the closed trades (mark-to-market at the last evaluated close minus the entry fee, and minus short borrow fees when shortBorrowAnnualRate is above 0), so report.totalPnL = sum of trades.closedNet + openPosition.unrealizedNet. When account names maxVolumeParticipationRatio, volumeConstraint {maxParticipationRatio, mode, rejectedOrderCount} is added, with rejectedOrderCount 0 when no order was refused. Optional diagnostics, all off by default: includeEquityCurve (None|Bar|Weekly|Monthly) adds equityCurve (equity in account currency per evaluated bar, or the last bar of each ISO week or calendar month, with drawdownRatio = equity / running high - 1, at most 5000 points, more is LIMIT_EXCEEDED); includeDrawdownEpisodes (0 to 5) adds the deepest drawdown episodes (depthRatio, dates, bar counts; recovery fields are null while still underwater); includePeriodicReturns adds monthly and yearly returnRatio (period-end equity / previous period-end equity - 1; isPartial marks a period the evaluated dates cut). includePeriodicReturns and includeEquityCurve Monthly are refused for timeFrame W1 (UNSUPPORTED_TIMEFRAME) because a weekly bar cannot be cut at a month end. A part whose arithmetic fails is left out and named in diagnosticsUnavailable with a reason. allowUnregistered true also accepts a symbol that is not in the ticker list but has stored bars; it is named in warnings, and a symbol without stored bars is SYMBOL_NOT_FOUND. Metrics keep status/value/unit/reason: a value is present only when status is Valid. compactReport true writes each report metric as its bare number instead (null when it is not Valid), lists the metrics that are not Valid in the report's unavailableMetrics [{name, status, reason}] and the unit of each Valid one in metricUnits; the numbers are the same, nothing is rounded. compactRows true returns trades.items (and equityCurve.points when requested) as [] and writes columns plus rows (one array per trade/point) to save tokens; default false. Loaded bars are pre-checked by BacktestBarIntegrityValidator (invalid OHLCV fails with INVALID_ARGUMENT naming symbol, date, O/H/L/C/V, and CandleInvariant violation code without repair or skipping). warnings[] emits SIZING_NOTIONAL_SMALL when SizingModel is FixedQuantity, totalTrades >= 1, initialCapital > 0, and sizingParameter * windowHighestClose / initialCapital < BacktestSizingWarnRatio (default 0.01), SAMPLE_TOO_SMALL when evaluatedBarCount (= equity return samples m = equity points - 1) is below BacktestMinBarsForRatioMetrics (default 20 = BacktestReportGenerator.MinReturnSamplesForRatioMetrics), ZERO_FRICTION_ASSUMPTIONS when commissionFlat == 0, commissionPerUnit == 0, and slippageRatio == 0, PRICE_LIMIT_ALWAYS_FILL when priceLimitFillMode is AlwaysFill, OPEN_POSITION_UNRESOLVED when the run ends in the market but its entry cannot be identified (see below), LOW_TRADE_COUNT when totalTrades is 1 up to BacktestMinTradesForConfidence - 1 (default 30, the report SQN-warning rule; 0 trades does not warn), PROFIT_FACTOR_INFINITE when report.profitFactor has status PositiveInfinity (closed trades exist and none lost money; once per run, right after LOW_TRADE_COUNT), STOP_LOSS_NEVER_EXITED when stopLossRatio and atrStop or trailingStop are set, totalTrades is at least 1 and no exit was a stop-loss (an observed fact, not a verdict that the parameter is dead), and always includes PRICE_RETURN_EXCLUDES_DIVIDENDS and SURVIVORSHIP_BIAS_UNIVERSE (disclosing split-adjusted price-return evaluation without cash dividends and local Parquet dataset scope without delisted symbols; calculations and reproducibilityHash are unchanged). The tool never changes anything and never fetches data.

**Unresolved position**: only on this single-run tool, `openPositionUnresolvedReason` is present as a string when the final position cannot be identified; `openPosition` is omitted. `UNMATCHED_ENTRY_COUNT` takes precedence when the entry-fill count is inconsistent. If the count agrees but the side of the final entry fill does not match the sign of the final market value, the reason is `ENTRY_SIDE_MARKET_VALUE_MISMATCH`. Either case emits one `OPEN_POSITION_UNRESOLVED:` warning. The mark-to-market remains in `report.totalPnL`. Empty, flat and resolved runs have no reason.

**Two-ticker conditions**: all 18 indicators with isCrossTicker can be a side. A two-ticker condition requires a D1 run (`UNSUPPORTED_TIME_FRAME` for W1/MN1 primary, including optional blank comparisons and with or without an end date). Either active side can read D1, W1 or MN1; an omitted `frame` reads D1. Existing tool-specific frame restrictions still apply. ComparisonSymbol is required (INVALID_ARGUMENT) except for Correlation, CrossCorrelation and RankCorrelation, where blank means Price vs Volume. It must be stored (SYMBOL_NOT_FOUND), at most 4 different ones per call (LIMIT_EXCEEDED), and one without any daily bar is INSUFFICIENT_MARKET_DATA. The indicator uses shared dates in D1 or shared ISO weeks/calendar months for W1/MN1, projected by the existing closed-period alignment. An unavailable value makes the condition false; nothing is filled. engineWarnings reports the missing bars with code ComparisonBarsMissing. Risk exits work on those bars. The split handling of symbol is not applied to comparison symbols. Both symbols are paired by date: a comparison market that closes after the next open of the traded market gives look-ahead.

**Period comparison coverage**: Root `periodComparisonCoverage` contains `{symbol, frame, missingPeriods, evaluationPeriods}` for evaluated named W1/MN1 comparisons only. Counts are distinct selected periods within an evaluated unit, before the base-bar offset; missing periods lack a comparison bar. A row can be 0/0. Root `warnings` records missing period rows; daily diagnostics are unchanged. A run contributes one evaluated unit. See [the Backtest comparison contract](../../API_SPECIFICATION.md#two-symbol-conditions-in-the-backtest) for the shared R-A contract.

## Execution model

Fill rules of the Legacy engine for every run of sa_run_backtest, and for each run inside sa_optimize_backtest and sa_run_walk_forward_analysis. Source of truth: docs/API_SPECIFICATION.md section 22 (api_specification_0160 and the notes that follow it), executionSemanticsVersion 4; this section only summarises it. Notation: bar i, Open(i), s = slippageRatio, E = the bar where the entry filled, N = maxHoldingBars. All counts are in bars of the evaluated time frame.

1. Signal timing (R1). A condition is evaluated on the close of bar i. The earliest fill is bar i+1. Entry conditions are not evaluated while a position is held, so the number of signals is larger than the number of trades.
2. Market fills (R2). A conditional entry, a conditional exit and a Time Stop fill at Open(i+1) x (1 + s) for a buy and Open(i+1) x (1 - s) for a sell. The fee of each fill is commissionFlat + commissionPerUnit x quantity.
3. Risk exit detection (R3). While a position is held, bar i breaches a long stop level S when Low(i) <= S and a long target level L when High(i) >= L (a short is the mirror). The breach places a Stop or Limit order at the close of bar i. The stop levels in force are those of stopLossRatio, atrStop and trailingStop that are set and available on bar i; the one used is the tightest by price level, not by distance: the highest level for a long, the lowest for a short. A bar that reaches several of them therefore uses the tightest one and exitReason names it. Exact ties: stopLossRatio equal to atrStop or to trailingStop reports "Stop-Loss breach"; atrStop equal to trailingStop reports "Trailing Stop". The stop-loss and ATR levels are tested from the entry bar E itself (a breach on the close of E fills on E+1 at the earliest); the trailing stop is tested from bar E+1 (R6). When one bar reaches both a stop and a target, the stop wins (pricePathConflictMode is not settable through MCP).
4. Risk exit fill (R4). The order fills on bar i+1 at the earliest. A long Stop sell fills at Open(i+1) when Open(i+1) <= S, otherwise at S when the bar reaches S, then x (1 - s). A long Limit sell fills at Open(i+1) when Open(i+1) >= L, otherwise at L, then the price is max(price x (1 - s), L): a target reached inside the bar fills exactly at L with no slippage below it. When bar i+1 does not reach the price the order is cancelled at the close of bar i+1; the cancellation applies at the start of bar i+2, so a breach seen on the close of bar i+1 sends no new order and the next one is sent on the close of bar i+2 at the earliest. Each such cancellation is counted in engineWarnings.byCode as StaleBreachOrderCancelled, one item per cancellation with its date and barIndex (it changes no fill, trade or fingerprint). stopLevelAtExit is the stop level of a stop exit and null otherwise.
5. ATR levels (R5). atrStop and atrTarget use the ATR of the signal bar E-1, fixed for the whole trade: level = entry price -/+ multiple x ATR. When that ATR is not available the ATR exit is off for the trade and the engine warning DynamicExitAtrUnavailable is counted in engineWarnings.byCode.
6. Trailing stop (R6). It is never tested on the entry bar E; the first bar it can breach is E+1. The extreme used for the test on bar i is the highest of the entry fill price and every High from bar E through bar i-1 (the lowest of the entry fill price and every Low for a short); bar i itself counts from bar i+1 on, also when the order placed on bar i is later cancelled (R4). Ratio mode: offset = ratio x extreme. Atr mode: offset = multiple x ATR of the signal bar. The level only moves in the tighter direction; its formula is section 22 of the API specification.
7. Holding bars (R7). holdingBars = exit bar - entry bar. A Time Stop fires at the first bar i with i - E >= N and fills at Open(i+1), so holdingBars = N + 1 (maxHoldingBars 60 gives 61).
8. Open position at the end (R8). The engine never closes a position at the end of the run. report.totalPnL and equity.final include its mark-to-market at the last evaluated close and the entry fee already paid; trades.items lists closed trades only. So report.totalPnL minus the sum of trades.closedNet is openPosition.unrealizedNet. With shortBorrowAnnualRate above 0 the short borrow fees are debited to cash but are part of no trade's closedNet, so they also sit in that difference.
9. Trade frequency (R9). tradesPerYear = report.totalTrades / (period.evaluatedBarCount / effectiveSettings.report.annualPeriods). Use sa_extract_signal_events to count signals.
10. Indicators (R10). RSI is the Wilder form: the first average is a simple average, later values use the modified moving average (indicators_formulas_0063 to indicators_formulas_0065 in docs/indicators_formulas.md).

Other facts a client needs:
- A W1 or MN1 side is read from the previous closed period: the value of a period first becomes visible on the first bar of the following period, never the running period's value (StrictNextPeriodStart in section 22 of the API specification).
- runFingerprint identifies the input of the run: the evaluated bars up to endDate and, for every side that reads W1 or MN1, ALL stored bars of that frame, also those after endDate. Adding a W1 or MN1 bar after endDate changes ONLY runFingerprint; the trades, the report and reproducibilityHash stay identical, because a W1 or MN1 side reads the previous CLOSED period only. To compare two runs by runFingerprint, run them on the same stored data: read the last stored bar of each frame with sa_get_symbol_coverage before comparing.
- report.sqn is NotApplicable in every run (no per-trade risk data); read expectedPayoff, payoffRatio and winRate instead.
- profitFactor swings widely when lossTrades is very small; read it together with lossTrades, winRate and payoffRatio.
- Only the Legacy execution model is available through MCP; the Backtest window also offers StrictEvidence and YFinanceApproximate.
- For calendar-year walk-forward windows use the windows.list form of sa_run_walk_forward_analysis.
- When an indicator side omits `outputSeriesName`, the first series of the type's `outputSeriesNames` that does not look ahead is used. For most indicators that is the main series. It is not for `GranvilleBuySignal`, `GranvilleSellSignal`, `MarketStructureBos`, `MarketStructureChoch`, `MurreyMath`, `PointAndFigure` and `Renko`: name the series for these.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbol` | `string` | Yes | - | Symbol to test (from sa_list_tickers). |
| `conditions` | `object` | No | - | Entry/exit/reverse conditions tree. Mutually exclusive with templateId (one required). |
| `templateId` | `string` | No | - | Saved backtestCondition template GUID. Mutually exclusive with conditions (one required). |
| `startDate` | `string` | No | - | First evaluated date (yyyy-MM-dd). Default: history start. |
| `endDate` | `string` | No | - | Last evaluated date (yyyy-MM-dd). Default: latest bar. |
| `timeFrame` | `string` | No | enum: `["D1","W1","MN1"]` | Bar timeframe (D1, W1, MN1). Default D1. |
| `account` | `object` | No | - | Account capital, cost, sizing, margin, and execution-realism settings. Default: factory defaults. |
| `riskManagement` | `object` | No | - | Stop-loss, take-profit, and exits: {stopLossRatio, takeProfitRatio, dynamicExits{maxHoldingBars, atrStop, atrTarget, trailingStop}}. |
| `report` | `object` | No | - | Report config: {annualRiskFreeRate, annualMar, annualPeriodsD1, bootstrapSeed, bootstrapIterations}. Default: factory defaults. |
| `maxReturnedTrades` | `integer` | No | default: `200`, min: `0`, max: `200` | Max trades returned (0..200; 0 lists none). Default 200. |
| `allowUnregistered` | `boolean` | No | - | Allow unregistered symbol with stored bars. Default false. |
| `includeEquityCurve` | `string` | No | enum: `["None","Bar","Weekly","Monthly"]` | Equity curve resolution (Bar LIMIT_EXCEEDED >5000 pts). Default None. |
| `includeDrawdownEpisodes` | `integer` | No | default: `0`, min: `0`, max: `5` | Deepest drawdown episodes count (0..5). Default 0. |
| `includePeriodicReturns` | `boolean` | No | - | Include monthly and yearly equity returns. Default false. |
| `compactReport` | `boolean` | No | - | Write each metric as a bare number (null unless Valid), plus unavailableMetrics and metricUnits. Default false. |
| `compactRows` | `boolean` | No | - | true empties trades.items/equityCurve.points and emits columns/rows arrays. Default false. |
| `includeExitLevel` | `boolean` | No | default: `false` | Add exitLevel to each trade. |
| `tradesOffset` | `integer` | No | default: `0`, min: `0` | Trades to skip. |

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
          "Period": 14
        }
      },
      "comparison": "LessThan",
      "right": 30
    },
    "exitLong": {
      "left": {
        "indicator": "RSI",
        "parameters": {
          "Period": 14
        }
      },
      "comparison": "GreaterThan",
      "right": 70
    }
  },
  "maxReturnedTrades": 50
}
```

Minimal `Rising` / `Falling` leaf example (`bars` replaces `right`):

```json
{
  "left": {
    "price": "Close"
  },
  "comparison": "Rising",
  "bars": 3
}
```

## Common Errors

- `INSUFFICIENT_MARKET_DATA`: Not enough stored bars or overlapping dates to compute the result.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds, or the estimated working memory of the indicator series exceeds 80% of the server's memory budget (the performance profile's budget scaled by `AiIntegration:HostMemoryShareRatio`). Use fewer bars or indicators, or raise that budget.
- `SYMBOL_NOT_FOUND`: Symbol has no stored market data (or is unregistered when allowUnregistered is false).
- `TEMPLATE_NOT_FOUND`: No saved template matches the given templateType and templateId.
- `UNSUPPORTED_TIMEFRAME`: Requested timeFrame is not supported for stored bars or this tool.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/conditions/description`: Entry/exit/reverse conditions tree. Mutually exclusive with templateId (one required).
- `/inputSchema/properties/templateId/description`: Saved backtestCondition template GUID. Mutually exclusive with conditions (one required).
- `/inputSchema/properties/maxReturnedTrades/description`: Max trades returned (0..200; 0 lists none). Default 200.
- `/inputSchema/properties/includeDrawdownEpisodes/description`: Deepest drawdown episodes count (0..5). Default 0.
