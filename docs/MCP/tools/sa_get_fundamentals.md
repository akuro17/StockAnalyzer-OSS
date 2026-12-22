# `sa_get_fundamentals`

- **Mode**: Read-Only

## Contract & Constraints

Returns point-in-time filed fundamental raw items and derived metrics stored in `Data/Fundamentals/{canonicalSymbol}.facts.parquet` for 1 to 100 symbols over 1 to 10 contiguous annual fiscal periods as of an optional `asOfDate` (inclusive on `filed_date`; defaults to today's local date). Nothing is fetched from EDINET, SEC EDGAR, or any network source. Duplicate symbols (after canonicalization) and duplicate fields are folded once.

- `fields` (required, 1..64 member keys): accepts any of the 66 member keys in `ScreenerFiledColumns` (`FiledRevenue`..`FiledStockIssuanceProceeds` and `FiledMarketCap`..`FiledBeneishM`; inspect exact names via `sa_get_capabilities` with `includeScreenerCatalog: true`). Unknown fields return `INVALID_ARGUMENT`.
- Per-symbol `status`: `"Ok"`, `"NoStore"`, `"Unreadable"`, `"NoFilingAsOf"`, or `"Stale"` (newest `TotalAssets` fiscal period end > 550 calendar days before `asOfDate`).
- Every entry in `fiscalYears[i].values[key]` writes `"value"` (`decimal` JSON number or `null`). Whenever `"value"` is `null`, `"reason"` is always present. All 15 non-`None` `FiledReason` values (`FiledReason.cs`) are:
  - Symbol-level status / period resolution reasons (3): `NoStore` (missing `.facts.parquet`), `NoFilingAsOf` (no filing on or before `asOfDate`), `Stale` (latest fiscal period end > 550 calendar days before `asOfDate`).
  - Per-value reasons (12): `NotReported` (absent in filing / null fact), `NonAnnualPeriod` (period duration outside annual bounds), `MissingPriorYear` (prior-year comparison period absent), `ZeroDivisor` (denominator equals zero), `NonPositiveDenominator` (denominator `<= 0`), `NotApplicableSector` (excluded in `Financial Services` sector), `CurrencyMismatch` (filing currency differs from metadata currency), `MissingMetadataCurrency` (symbol currency missing when currency match is required), `NoPriceAsOf` (no daily bar on or before `asOfDate`), `SplitHistoryIncomplete` (missing split factor history across multi-year per-share ratio), `DividendHistoryIncomplete` (missing dividend history for payout/dividend yield), `Overflow` (`decimal` arithmetic overflow).
- `ComputeMarketCap` vs `ComputePe3yAvg` evaluation precedence (`FiledMetricsCalculator.cs`): `ComputePe3yAvg` resolves in strict order: (1) `TryGetFiscalPeriodEnd(k)` (`NoStore`/`NoFilingAsOf`/`Stale`), (2) `ComputeCloseAsOf` (`NoPriceAsOf`), (3) three consecutive annual split-adjusted EPS values (`ResolveEpsAdjusted` for `k`, `k+1`, `k+2` checking `NotReported`, `MissingMetadataCurrency`, `CurrencyMismatch`, `SplitHistoryIncomplete`), and (4) positive division `DividePositive(close, meanEps)` (`NonPositiveDenominator`/`ZeroDivisor`/`Overflow`). Market-cap metrics resolve `SharesOutstanding` and `CloseAsOf` first (`ComputeMarketCap`), then check `Equity` (`FiledPriceToBook`).
- U-24 `assumedZero`: when an optional cash-flow/working-capital/debt component (e.g., `LongTermDebt`, `ShortTermDebt`, `PreferredStock`, `MinorityInterest`, `DepreciationAndAmortization`, `ResearchAndDevelopment`, `StockBasedCompensation`) is unreported while the primary required items exist, U-24 substitutes `0` and marks `"assumedZero": true` on the derived metric. When an observed consecutive-year count (`FiledConsecutiveProfitYears` or `FiledConsecutiveDividendYears`) is bounded below by truncated history, `"isLowerBound": true` is included.
- `FiledAltmanZ` uses the 1968 manufacturing formula and tends to read low for asset-light or low-turnover non-manufacturers. `FiledOwnerEarnings` deducts ALL capital expenditure as a proxy for maintenance capital expenditure.
- In the `Financial Services` sector (U-4), only `FiledMarketCap`, `FiledPriceToBook`, `FiledPe3yAvg`, `FiledEpsGrowth10y`, `FiledConsecutiveProfitYears`, and `FiledConsecutiveDividendYears` are computed; the other 20 derived metrics return `NotApplicableSector`.
- `includeProvenance: true` adds `element`, `docId`, `filedDate`, `standard`, and `consolidation` to raw filed items when a winning `FiledFact` was resolved.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | Yes | `minItems: 1`, max `MaxSymbolsPerMetadataCall` (100) | Ticker symbols; `.` and `-` are interchangeable. |
| `fields` | `array` | Yes | `minItems: 1`, max `64` | Filed member keys from `ScreenerFiledColumns` (e.g. `FiledRevenue`, `FiledMarketCap`). |
| `periods` | `integer` | No | `1..10`, default `3` | Contiguous annual fiscal periods back from offset `0`. |
| `asOfDate` | `string` | No | `yyyy-MM-dd` | Point-in-time evaluation date (inclusive). Default: today's local date. |
| `includeProvenance` | `boolean` | No | default `false` | Include `element`, `docId`, `filedDate`, `standard`, `consolidation` on raw items. |
| `allowUnregistered` | `boolean` | No | default `false` | Accept symbols not in the ticker list that have stored daily bars. |

## Example Call

```json
{
  "symbols": [
    "7203-T"
  ],
  "fields": [
    "FiledRevenue",
    "FiledOperatingIncome",
    "FiledMarketCap"
  ],
  "periods": 3,
  "asOfDate": "2026-07-01",
  "includeProvenance": true
}
```

## Common Errors

- `DATA_UNAVAILABLE`: Stored ticker metadata for the requested symbol is temporarily unreadable.
- `INVALID_ARGUMENT`: Missing/empty `symbols` or `fields`, unknown member key in `fields`, invalid `asOfDate` format, or `periods` below `1`.
- `LIMIT_EXCEEDED`: More than `MaxSymbolsPerMetadataCall` symbols, more than `64` fields, `periods` above `10`, or estimated response tokens exceeded server bounds.
- `SYMBOL_NOT_FOUND`: A symbol is not in the ticker list (or has no stored daily bars when `allowUnregistered` is `true`).

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/periods/description`: Fiscal years back from offset 0 (1..10). Default 3.
