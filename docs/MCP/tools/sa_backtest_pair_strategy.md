# `sa_backtest_pair_strategy`

- **Mode**: Read-Only (`IsHeavy`)

## Contract & Constraints

Runs the ordinary causal two-leg strategy on `symbolY` (dependent leg) and `symbolX` (independent/hedge leg) with one initial formation segment and one following evaluation segment, next-open execution (`T+1` open fills with optional `includeDelayedCloseRobustnessTest`), lot-rounded position sizing, separate gross and net PnL/Sharpe/Sortino accounting in `decimal`, short-borrow fee and dividend cash-flow accounting, and a 3x3 cost sensitivity grid (`oneWayCostBps` in `{5, 15, 35}` x `annualBorrowRatePercent` in `{1, 3, 10}`). Inline closed trade records are capped at `maxReturnedTrades` (`0..MaxPairBacktestTrades`, omitted value uses the active cap; standard 200) and report `returnedTradeCount` and `tradesTruncated`. All `decimal` accounting figures are serialized directly as JSON numbers without passing through `double`. Always includes `warnings` (capped at `MaxReturnedWarnings`) and the standard `disclaimer` field. `decimalPlaces` (0 to 10, optional; defaults to 4 under `--compact-defaults`) rounds output numbers only; counts and dates are never rounded. Heavy read-only tool (`HeavyToolTimeoutSeconds`).

The [isolated strict terminal, rolling multi-window and OOS PSR paths](../../API_SPECIFICATION.md#pair-trading-phase-1-isolated-core-contracts) are not options of this tool. `strictPriceBasis` controls only price reconstruction; it does not switch terminal handling or the public tool's input limits.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbolY` | `string` | Yes | - | Dependent leg ticker symbol (e.g. `7203-T` or `MSFT`). |
| `symbolX` | `string` | Yes | distinct from `symbolY` | Independent/hedge leg ticker symbol; must differ from `symbolY`. |
| `startDate` | `string` | No | `yyyy-MM-dd`, `<= endDate` | Optional inclusive start date (`yyyy-MM-dd`). Must be on or before `endDate` when both are set. |
| `endDate` | `string` | No | `yyyy-MM-dd` | Optional inclusive end date (`yyyy-MM-dd`). Default: latest available common date. |
| `formationLookbackDays` | `integer` | No | default: `252`, min: `30`, max: `1500` | Formation lookback window in trading days (`30..1500`). Default 252. |
| `tradingPeriodDays` | `integer` | No | default: `63`, min: `1`, max: `2520` | Out-of-sample trading period length in trading days (`1..2520`). Default 63. |
| `zScoreWindow` | `integer` | No | default: `20`, min: `5`, max: `252` | Strictly lagged rolling Z-score window in trading days (`5..252`). Default 20. |
| `entryZ` | `number` | No | default: `2.0` | Entry Z-score threshold (`exitZ >= 0`, `biasZ > 0`, `entryZ > max(exitZ, biasZ)`, `stopZ > entryZ`). Default 2.0. |
| `exitZ` | `number` | No | default: `0.5`, `>= 0` | Mean-reversion exit Z-score threshold. Default 0.5. |
| `stopZ` | `number` | No | default: `3.5` | Stop-loss Z-score threshold. Default 3.5. |
| `biasZ` | `number` | No | default: `1.0`, `> 0` | Biased-watch Z-score threshold. Default 1.0. |
| `cooldownTradingDays` | `integer` | No | default: `5`, min: `0`, max: `60` | Cooldown period after stop-loss or regime break in trading days (`0..60`). Default 5. |
| `maxHoldingTradingDays` | `integer` | No | default: `40`, min: `1`, max: `2520` | Maximum holding duration per trade in trading days (`1..2520`). Default 40. |
| `allocatedGrossCapital` | `number` | No | default: `2000000`, `> 0` | Gross capital allocated across both legs (`> 0`, accounting currency). Default 2000000. |
| `capitalBaseMode` | `string` | No | enum: `["GrossNotional","SingleLeg","Margin30Percent"]` | Capital denominator basis for return and turnover ratios. Default `GrossNotional`. |
| `riskFreeRateAnnualPercent` | `number` | No | default: `0` | Annualized risk-free rate in percent for Sharpe/Sortino calculations. Default 0. |
| `oneWayCostBps` | `number` | No | `0..1000000` | Optional one-way transaction cost in basis points (`>= 0`, `<= 1000000`). Default: market profile setting. |
| `annualBorrowRatePercent` | `number` | No | `0..1000000` | Optional annualized short-borrow rate in percent (`>= 0`, `<= 1000000`). Default: market profile setting. |
| `lotSizeYOverride` | `integer` | No | min: `1`, max: `100000` | Optional lot-size override for `symbolY` (`1..100000`). |
| `lotSizeXOverride` | `integer` | No | min: `1`, max: `100000` | Optional lot-size override for `symbolX` (`1..100000`). |
| `includeDelayedCloseRobustnessTest` | `boolean` | No | default: `false` | When `true`, compute delayed-close execution robustness net return. Default `false`. |
| `marketProfileId` | `string` | No | - | Optional market profile override (e.g. `JPX_TSE`, `US_EQUITIES`). |
| `strictPriceBasis` | `boolean` | No | default: `false` | Require verified signal and accounting price bases without fallback. If unavailable, metrics such as `netTotalPnl` are `Unassessed` with reason `STRICT_PRICE_BASIS_UNAVAILABLE`; no trades are simulated. |
| `optimalThreshold` | `object` | No | `{ method, applyCausallyToBacktest?, oneWayCostBpsOverride?, riskFreeRateAnnualPercentOverride? }` | Optional Bertram (2010) optimal threshold diagnostic (`None`, `BertramExpectedReturn`, `BertramSharpe`; requires strictly positive `oneWayCostBpsOverride` when set). Omitted from JSON when unrequested. |
| `includeBreakEvenCost` | `boolean` | No | default: `false` | When `true`, emit `breakEvenOneWayCostBps` computed as `((grossTotalPnl - totalBorrowCost) / totalOneWayNotional) * 10000` using checked decimal arithmetic across both legs and both entries and exits. Omitted from JSON when `false`. |
| `maxReturnedTrades` | `integer` | No | min: `0`, max and default: `MaxPairBacktestTrades` (standard `200`) | Maximum closed trade records returned inline. |
| `decimalPlaces` | `integer` | No | min: `0`, max: `10` | Round output numbers (`0..10`, output only). Default: unrounded (4 under `--compact-defaults`). |

## Example Call

```json
{
  "symbolY": "7203-T",
  "symbolX": "7267-T",
  "formationLookbackDays": 252,
  "tradingPeriodDays": 63,
  "zScoreWindow": 20
}
```

## Common Errors

- `DATA_UNAVAILABLE`: A domain failure not otherwise mapped prevented a response. Missing strict price-basis evidence alone is reported in the normal structured result as described above.
- `INVALID_ARGUMENT`: Missing `symbolY`/`symbolX`, identical pair symbols, `startDate > endDate`, invalid `capitalBaseMode`, negative or excessive (`> 1000000`) cost/borrow parameters, invalid Z-score ordering, numeric overflow, or wrong JSON type.
- `LIMIT_EXCEEDED`: `maxReturnedTrades > MaxPairBacktestTrades`, `formationLookbackDays > 1500`, `tradingPeriodDays > 2520`, `zScoreWindow > 252`, `cooldownTradingDays > 60`, `maxHoldingTradingDays > 2520`, or lot-size overrides `> 100000`.
- `SYMBOL_NOT_FOUND`: One or both requested symbols have no stored market data.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/startDate/description`: Optional inclusive start date (yyyy-MM-dd). Must be on or before endDate when both are set.
- `/inputSchema/properties/endDate/description`: Optional inclusive end date (yyyy-MM-dd). Default: latest available common date.
- `/inputSchema/properties/oneWayCostBps/description`: Optional one-way transaction cost in basis points (>= 0). Default: market profile setting.
- `/inputSchema/properties/annualBorrowRatePercent/description`: Optional annualized short-borrow rate in percent (>= 0). Default: market profile setting.
- `/inputSchema/properties/optimalThreshold/description`: Optional Bertram (2010) optimal threshold config.
- `/inputSchema/properties/decimalPlaces/description`: Round output numbers (0..10, output only). Default: unrounded.
