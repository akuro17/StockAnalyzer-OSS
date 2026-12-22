# `sa_analyze_multivariate_stat_arb`

- **Mode**: Read-Only (heavy timeout)
- **Profile**: `pair-trading`

## Contract & Constraints

Runs Phase 2B multivariate statistical arbitrage diagnostics (`Johansen`: `n >= 2`, `PcaEigenportfolio`: `n >= 3`, `FactorResidualRegression`) or post-hoc multi-pair portfolio netting diagnostics without mutating `Data/` or executing orders. All ticker symbols are canonicalized as non-synthetic (`TickerSymbol.TryCanonicalizeNonSynthetic`) and must share a single currency.

Cross-mode arguments are rejected fail-fast with `INVALID_ARGUMENT` (never silently ignored):

| Selected `mode` | Forbidden Arguments (`INVALID_ARGUMENT`) |
|---|---|
| `Johansen` | `factorSymbols`, `nettingPairs`, `pcaMode`, `pcaTopComponents` |
| `PcaEigenportfolio` | `factorSymbols`, `nettingPairs`, `johansenArDiffLags`, `johansenDetOrder` |
| `FactorResidualRegression` | `nettingPairs`, `johansenArDiffLags`, `johansenDetOrder`, `pcaMode`, `pcaTopComponents` |
| `PortfolioNetting` | `symbols`, `factorSymbols`, `johansenArDiffLags`, `johansenDetOrder`, `pcaMode`, `pcaTopComponents` |

## Arguments (`inputSchema`)

| Field | Type | Required | Constraints / Default | Meaning |
|---|---|---|---|---|
| `mode` | `string` | Yes | `Johansen`, `PcaEigenportfolio`, `FactorResidualRegression`, `PortfolioNetting` | Analysis mode. |
| `symbols` | `string[]` | Mode-dependent | `Johansen`: `2..MaxPairMultivariateAssets` (default `5`); `PcaEigenportfolio`: `3..min(20, MaxPairScreenSymbols)`; `FactorResidualRegression`: `1..MaxPairScreenSymbols` | Target non-synthetic ticker symbols. |
| `factorSymbols` | `string[]` | Mode-dependent | `1..5` | Factor/ETF symbols (allowed only in `FactorResidualRegression`). |
| `nettingPairs` | `object[]` | Mode-dependent | `1..MaxPairNettingPairs` (default `20`) | Pair leg specifications (allowed only in `PortfolioNetting`). |
| `startDate` | `string` | No | `yyyy-MM-dd` | Optional inclusive start date. |
| `endDate` | `string` | No | `yyyy-MM-dd` | Optional inclusive end date. |
| `lookbackDays` | `integer` | No | default: `252`, min: `1`, max: `1500` | Lookback bars (`>= 30` in `PortfolioNetting`). |
| `johansenDetOrder` | `integer` | No | default: `0`, min: `-1`, max: `1` | Johansen deterministic order (`-1`, `0`, `1`). |
| `johansenArDiffLags` | `integer` | No | default: `1`, min: `1`, max: `10` | Johansen lagged first-difference order. |
| `pcaMode` | `string` | No | `Correlation`, `Covariance` | Matrix basis for PCA (default `Correlation`). `rawEigenvectorL2` is sign-canonicalized (max-magnitude element positive); `portfolioWeightsL1` preserves `rawEigenvectorL2` sign orientation. |
| `pcaTopComponents` | `integer` | No | default: `min(3, MaxPairScreenSymbols)`, min: `1`, max: `MaxPairScreenSymbols` | Number of leading PCA components to return. |
| `marginRateRatio` | `number` | No | `(0, 1]`, default: `0.30` | Margin rate ratio for `PortfolioNetting`. |
| `annualBorrowRatePercent` | `number` | No | `>= 0` | Optional annualized short-borrow rate in percent. |
| `oneWayCostBps` | `number` | No | `>= 0` | Optional one-way transaction cost in basis points. |
| `marketProfileId` | `string` | No | - | Market profile override (e.g. `JPX_TSE`, `US_EQUITIES`). |
| `strictPriceBasis` | `boolean` | No | default: `false` | Require verified signal/accounting price bases without fallback. |
| `zScoreWindow` | `integer` | No | default: `20`, min: `5`, max: `252` | Rolling Z-score window in trading days. |
| `entryZ` | `number` | No | default: `2.0` | Entry Z-score threshold. |
| `exitZ` | `number` | No | default: `0.5` | Exit Z-score threshold. |
| `stopZ` | `number` | No | default: `3.5` | Stop-loss Z-score threshold. |
| `biasZ` | `number` | No | default: `1.0` | Biased-watch Z-score threshold. |
| `cooldownTradingDays` | `integer` | No | default: `5`, min: `0`, max: `60` | Cooldown period in trading days. |
| `maxHoldingTradingDays` | `integer` | No | default: `40`, min: `1`, max: `2520` | Maximum holding period in trading days. |
| `maxSpreadSeriesBars` | `integer` | No | default: `DefaultPairSpreadSeriesBars` (`60`), min: `1`, max: `MaxPairSpreadSeriesBars` (`252`) | Maximum trailing series bars returned. |
| `decimalPlaces` | `integer` | No | min: `0`, max: `10` | Round output numbers (`0..10`, output only). |
| `hedgeModel` | `object` | No | Optional | Dynamic hedge configuration (`PortfolioNetting`). |
| `spreadModel` | `object` | No | Optional | Spread/Z-score/neutralization configuration (`PortfolioNetting`). |
| `marketConventions` | `object` | No | Optional | Annualization, borrow day-count, dividend withholding (`PortfolioNetting`). |

## Example Call

```json
{
  "mode": "Johansen",
  "symbols": ["7203-T", "7267-T", "7201-T"],
  "lookbackDays": 252
}
```

## Common Errors

- `INVALID_ARGUMENT`: Unknown `mode`, forbidden cross-mode arguments, synthetic or duplicate symbols, cross-currency basket, `startDate > endDate`, invalid parameter bounds, or wrong JSON type.
- `LIMIT_EXCEEDED`: Symbol count exceeds `MaxPairMultivariateAssets` / `MaxPairScreenSymbols`, factor count exceeds `5`, netting pair count exceeds `MaxPairNettingPairs`, or `maxSpreadSeriesBars > MaxPairSpreadSeriesBars`.
- `DATA_UNAVAILABLE`: Underlying market data or required service capability is unavailable.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/decimalPlaces/description`: Round numbers (0..10, output only). Default: unrounded.
