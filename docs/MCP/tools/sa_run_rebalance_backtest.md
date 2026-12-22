# `sa_run_rebalance_backtest`

- **Mode**: Read-Only (`IsHeavy`)

## Contract & Constraints

Runs a periodic rebalance backtest across a configurable universe (`1..MaxRebalanceUniverseSymbols`, default `500`, band `1..5000`) with an optional point-in-time screener condition tree (`filter`), `1..4` competition-ranked sides (`rankBy`), target holdings `N` (`1..MaxRebalanceHoldings`, default `50`, band `1..500`), and schedule (`Monthly`, `Quarterly`, `Annual`; anchor `month` 1..12, default `7`) within `[startDate, endDate]`. Japanese 100-share trading units are not reproduced (quantities are whole shares). Evaluation date `E` is the last date in `T` (sorted union of universe D1 dates) of each rebalance month that has a later date in `T`; up to `MaxRebalanceDates` (default `120`, band `1..600`) dates per call.

- **Single Currency**: All universe symbols must share one metadata currency (or all lack metadata currency); mixing currencies or partial missing currency returns `INVALID_ARGUMENT` with `param` set dynamically to the active universe source (`symbols`, `groupId`, or `symbolsFromResultId`).
- **Execution & Deferral (`[U-20]`)**: Sells execute first (ordinal order), then buys (rank order), filling at `Open * (1 +/- slippage)` on the first bar in `(E, min(E + 10d, endDate)]`. Missing execution bar drops buys and defers sells unless the symbol's last stored bar `L(s) <= endDate` satisfies `L(s) < E - 10d`, in which case it closes at `Close(L(s))` with no slippage and emits `DELISTED_OR_STALE`.
- **Report**: Reuses application calculators (`TotalReturn`, `CAGR`, `MaxDrawdown`, annualized Sharpe `252`, yearly returns, optional weekly/monthly equity curve, per-rebalance rows capped by `MaxReturnedTrades`). Always emits `SURVIVORSHIP_BIAS` and `DIVIDENDS_EXCLUDED`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | No* | `minItems: 1`, max `MaxRebalanceUniverseSymbols` (500) | Universe symbols; mutually exclusive with `groupId`, `symbolsFromResultId`. |
| `groupId` | `string` | No* | - | Workspace ticker group guid; mutually exclusive with `symbols`, `symbolsFromResultId`. |
| `symbolsFromResultId` | `string` | No* | - | Result handle id; mutually exclusive with `symbols`, `groupId`. |
| `resultOffset` | `integer` | No | `>= 0`, default `0` | 0-based start index within `symbolsFromResultId`. |
| `resultLimit` | `integer` | No | `1..MaxRebalanceUniverseSymbols` | Maximum symbols to read from `symbolsFromResultId`. |
| `filter` | `object` | No | - | Screener `conditionTree` evaluated point-in-time at `E` (snapshot columns refused). |
| `rankBy` | `array` | Yes | `1..4` items | Rank keys `{column\|indicator\|price side, direction: Ascending\|Descending}`. |
| `holdings` | `integer` | Yes | `1..MaxRebalanceHoldings` (50) | Target holdings `N` (`1/N` equal weight, `InitialMarginRatio = 1`). |
| `frequency` | `string` | No | `Monthly\|Quarterly\|Annual`, default `Annual` | Rebalance schedule frequency. |
| `month` | `integer` | No | `1..12`, default `7` | Anchor month for `Annual` / `Quarterly`. |
| `startDate` | `string` | Yes | `yyyy-MM-dd` | Start date (inclusive). |
| `endDate` | `string` | Yes | `yyyy-MM-dd` | End date (inclusive). |
| `account` | `object` | No | - | `{initialCapital, commissionFlat, commissionPerUnit, slippageRatio}`. |
| `includeEquityCurve` | `string` | No | `None\|Weekly\|Monthly`, default `None` | Equity curve granularity. |
| `allowUnregistered` | `boolean` | No | default `false` | Accept symbols not in ticker list that have stored D1 bars. |

## Example Call

```json
{
  "symbols": [
    "AAPL",
    "MSFT"
  ],
  "rankBy": [
    {
      "column": "FiledRevenue",
      "direction": "Descending"
    }
  ],
  "holdings": 1,
  "frequency": "Annual",
  "month": 7,
  "startDate": "2024-01-01",
  "endDate": "2025-12-31"
}
```

## Common Errors

- `BACKTEST_ARITHMETIC_OVERFLOW`: Decimal overflow during rebalance simulation (no partial result returned).
- `GROUP_NOT_FOUND`: Unknown `groupId`.
- `INSUFFICIENT_MARKET_DATA`: No eligible evaluation date exists within `[startDate, endDate]`.
- `INVALID_ARGUMENT`: Currency mix, snapshot column in `filter`/`rankBy`, empty/invalid universe or rank keys, or invalid date range.
- `LIMIT_EXCEEDED`: Universe > `MaxRebalanceUniverseSymbols`, `holdings` > `MaxRebalanceHoldings`, evaluation dates > `MaxRebalanceDates`, or `rankBy` > 4.
- `SYMBOL_NOT_FOUND`: An unknown symbol in `symbols`.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/resultOffset/description`: 0-based offset in symbolsFromResultId. Default 0.
- `/inputSchema/properties/resultLimit/description`: Max symbols from symbolsFromResultId (1..500).
- `/inputSchema/properties/filter/description`: Optional screener conditionTree evaluated point-in-time at each rebalance date (snapshot columns refused).
- `/inputSchema/properties/holdings/description`: Target holdings N (1..50).
- `/inputSchema/properties/month/description`: Anchor month (1..12) for Annual/Quarterly. Default 7.
- `/inputSchema/properties/account/description`: Optional {initialCapital, commissionFlat, commissionPerUnit, slippageRatio}.
