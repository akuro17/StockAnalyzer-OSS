# `sa_run_rebalance_backtest`

- **Mode**: Read-Only (`IsHeavy`)

## Contract & Constraints

Runs a periodic rebalance backtest across a configurable universe (`1..MaxRebalanceUniverseSymbols`, default `500`, band `1..5000`) with an optional point-in-time screener condition tree (`filter`), `1..4` ranked sides (`rankBy`), target holdings `N` (`1..MaxRebalanceHoldings`, default `50`, band `1..500`), and schedule (`Monthly`, `Quarterly`, `Annual`; anchor `month` 1..12, default `7`) within `[startDate, endDate]`. Japanese 100-share trading units are not reproduced (quantities are whole shares). Evaluation date `E` is the last date in `T` (sorted union of universe D1 dates) of each rebalance month that has a later date in `T`; up to `MaxRebalanceDates` (default `120`, band `1..600`) dates per call.

- **Single Currency**: All universe symbols must share one metadata currency (or all lack metadata currency); mixing currencies or partial missing currency returns `INVALID_ARGUMENT` with `param` set dynamically to the active universe source (`symbols`, `groupId`, or `symbolsFromResultId`).
- **Execution & Deferral (`[U-20]`)**: Sells execute first (ordinal order), then buys (rank order), filling at `Open * (1 +/- slippage)` on the first bar in `(E, min(E + 10d, endDate)]`. Missing execution bar drops buys and defers sells unless the symbol's last stored bar `L(s) <= endDate` satisfies `L(s) < E - 10d`, in which case it closes at `Close(L(s))` with no slippage and emits `DELISTED_OR_STALE`. Equality defers. A missing `L` or missing exact-date close on a required liquidation fails the whole run with `DATA_UNAVAILABLE` and reason `MISSING_DELISTING_CLOSE`; a nonpositive exact-date close gives `INVALID_DELISTING_CLOSE`. The error includes the canonical `symbol`, ISO `evaluationDate` and nullable ISO `lastStoredDate`. The server does not substitute an earlier price or return partial NAV, fills or a success handle.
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
| `rankMode` | `string` | No | `CompetitionRank` (default) or `MidrankPercentile` | Exact case. One common method for all keys. |
| `includeRankDetails` | `boolean` | No | default `false` | Include evidence only for returned evaluation rows. |
| `policy` | `object\|null` | No | Omitted, null and {} are equivalent | Closed object: optional `shortfallMode` (KeepCash by default, or RedistributeSelected) and integer `bufferRanks` (0..MaxRebalanceUniverseSymbols, default 0). |
| `includePolicyDetails` | `boolean` | No | default false | Detailed targets, actual fills and date-based reconciliation on returned rows only; independent of rank details. |
| `holdings` | `integer` | Yes | `1..MaxRebalanceHoldings` (50) | Target holdings `N` (default `1/N` equal weight, `InitialMarginRatio = 1`). |
| `frequency` | `string` | No | `Monthly\|Quarterly\|Annual`, default `Annual` | Rebalance schedule frequency. |
| `month` | `integer` | No | `1..12`, default `7` | Anchor month for `Annual` / `Quarterly`. |
| `startDate` | `string` | Yes | `yyyy-MM-dd` | Start date (inclusive). |
| `endDate` | `string` | Yes | `yyyy-MM-dd` | End date (inclusive). |
| `account` | `object` | No | - | `{initialCapital, commissionFlat, commissionPerUnit, slippageRatio}`. |
| `includeEquityCurve` | `string` | No | `None\|Weekly\|Monthly`, default `None` | Equity curve granularity. |
| `allowUnregistered` | `boolean` | No | default `false` | Accept symbols not in ticker list that have stored D1 bars. |

## Equal allocation, rank buffer and actual execution evidence

The buffer uses the actual positive holdings immediately before each evaluation E, never the previous target list. Within the first N+b **eligible ordinals**, keep up to N current holdings in rank order, fill remaining slots from the best unselected eligible names, then restore ordinal order. No missing, stale or filter-failing candidate earns a buffer exception. A retained position is resized as usual. With m selected, KeepCash targets 1/N per name and (N−m)/N cash. RedistributeSelected targets 1/m per name and zero cash when m>0. Both target 100% cash when m=0. Individual decimal fractions are not adjusted to force their sum to one. No redistribution after fills or rounding.

With pre-decision equity V, latest observed close p, weight w, flat commission f and unit commission u, the engine targets floor((V×w−f)/(p+u)), or zero when p≤0 or V×w≤f. Selected target quantities and actual fills are different. Sells fund buys in processing order even if the sale's actual market date is later. Buy cash delta is −(f+q×(fill+u)); sell delta is q×fill−(f+q×u). Slippage impact q×abs(fill−reference) is descriptive, **not** another cash debit. No replacement after an unaffordable or unfilled order. The first non-positive execution price is not retried. Equality at L=E−10 days does not trigger stale liquidation.

When requested, each returned row carries one `policyDetails` object. Unavailable values are explicit null; empty arrays are []. Fields:
- `evaluationId,weightMode,shortfallMode,bufferRanks,requestedCount,selectedCount,targetCashWeight`: E (yyyy-MM-dd), Equal, effective settings, N, m and policy cash weight. All weights use 1=100%.
- `before:{cash,marketValue,equity,positions:[{symbol,quantity,closeDate,close,marketValue}]}`: account immediately before E, positive positions in ordinal symbol order. Prices include only observations through E.
- `targets:[{symbol,selectionReason,ordinalRank,targetWeight,referenceDate,referenceClose,targetQuantity,heldQuantity,quantityReason}]`: selected in final rank order, then excluded holdings by symbol. Reasons: RetainedWithinBuffer / RankSelected; excluded: NoRecentBar / FilteredOut / MissingRankValue / OutsideSelection in stage order. Ordinal is null for ineligible holdings; excluded targets have weight and quantity zero. Quantity reason: NotSelected / NonPositiveReference / BudgetAtOrBelowFee / WholeSharesZero / WholeShares.
- `executions:[{evaluationId,symbol,side,status,requestedQuantity,filledQuantity,fillDate,referenceDate,referencePrice,fillPrice,fixedFee,perUnitRate,unitFee,commission,slippageImpact,cashDelta}]`: Sell (symbol order), Buy (final rank order), then None (symbol order). Status: Filled / PartialCash / StaleLiquidation / DeferredNoBar / DeferredNonPositivePrice / DroppedNoBar / DroppedNonPositivePrice / SkippedCash / RoundedToZero / NoChange. Quantities are nonnegative. Fill date and price are null for unfilled orders; actual fees, impact and cash delta then zero. The configured perUnitRate is still shown. Reference is the first observed open, even if execution fails; null when not inspected. Stale liquidation posts at E using the prior close and its date with zero slippage.
- `costs:{fixedFees,unitFees,commissions,slippageImpact}`: sums of actual per-fill amounts belonging to E. Turnover is not a fee.
- `reconciled:{date,cash,marketValue,equity,cashWeight,ratioReason,positions:[{symbol,quantity,closeDate,close,marketValue,weight}]}`: D is the last observed universe date in [E,min(E+10d,endDate)], including E even without fills. All account deltas through D, including same-day deltas from other decisions, are applied by actual date using the daily equity engine. Positive positions are symbol-sorted; closes are on or before D. Ratios use the actual equity; if equity≤0 all weights are null and ratioReason is NonPositiveEquity (otherwise null). Cash is not clamped to zero.

Policy is simulation-only, with no lending, FX, dividends, additional cost model or historic universe reconstruction. Policy keys cannot duplicate holdings or account. Unknown/duplicate new names, explicit child null, bad types, negative buffer and invalid enum casing fail before universe lookup; a positive buffer over the effective maximum returns LIMIT_EXCEEDED. Legacy account/filter objects are **not** nullable on the public wire. A truncated response only materializes whole returned rows; exceeding either envelope budget is a LIMIT_EXCEEDED error, never a partial success.

## Ranking and evidence

At E, values are read once per filtered recent-bar candidate and key. Only non-null values participate in each key's population N (zero is valid). Intersection eligibility is checked **after** individual ranks. Legacy competition rank is 1 plus the count strictly better in the requested direction (default Descending); its sum remains in `selected[].score` for **both** modes. Lower scores win. Exact ties break by ordinal symbol.

MidrankPercentile uses the existing decimal cross-sectional percentile: P=(less+0.5×(equal−1))×100/(N−1), where equal includes self, 50 for one/all equal and absent for N=0. Points are P for Ascending and 100−P for Descending. The selection score S is the checked decimal sum of these points **in input order**, starting at zero; rounding a good-score sum and taking its complement is not equivalent. Only this mode returns `rankScoring:{mode,unit:"DisadvantagePointSum",order:"Ascending",directions:[...]}` and `selected[].selectionScore:S`.

With `includeRankDetails:true` each returned evaluation has `rankDetails:{mode,unit,order,candidateCount,allKeysValidCount,missingAnyKeyCount,keys,selected}`. Unit is CompetitionRankSum or DisadvantagePointSum, order Ascending. Each key is `{keyIndex,direction,validCount,missingCount,denominatorCount,missingReasons}`. Index is zero-based; denominatorCount=validCount=N, not N−1; missingCount=C−N. Missing reasons are [] or [{reason:"ValueUnavailable",count:missingCount}]; overlap across keys is counted only once in missingAnyKeyCount=C−M. Each selected entry is `{symbol,ordinalRank,selectionScore,keys}` with unique one-based position and `{keyIndex,value,points,competitionRank}` or `{keyIndex,value,points,rawPercentile}` according to mode. Unselected candidates and non-returned dates have no detailed rows. Missing or false suppresses rankDetails entirely. Invalid, duplicated, or explicitly null new scalars are rejected before universe resolution.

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
