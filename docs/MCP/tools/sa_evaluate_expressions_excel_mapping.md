# Excel-to-StockAnalyzer DSL Mapping Guide (`sa_evaluate_expressions` v14)

## 1. Overview & Precision Tiers

StockAnalyzer DSL (`calculatorVersion: 14`, 1,120 functions = 856 native + 264 `ind_*`) executes Excel-equivalent stock-analysis workflows using DSL native lowercase `snake_case` syntax (`[A-Za-z_][A-Za-z0-9_]{0,63}`, `StringComparer.Ordinal`). Excel formula paste syntax (`.`, `=`, `<>`, `;`, string literals, cell ranges `A1:A10`, `IFERROR`, `STOCKHISTORY`, `TODAY`, `NOW`, `RAND`) is not part of the DSL grammar.

- **D1 (Exact `System.Decimal`, 28-29 digits)**: algebraic operators, conditional mask aggregations, ranking/order statistics, directional rounding, Excel NPV, and calendar serial helpers (`xl_npv`, `xl_yearfrac`, `arr_rank_eq`, `arr_percent_rank`, `arr_large`, `arr_small`, `stat_percentile_exc`, `xl_trimmean`, `arr_sum_where`, `arr_count_where`, `arr_avg_where`, `arr_match_exact`, `round_up`, `round_down`, `mround`, `date_*`).
- **D2 (IEEE-754 `binary64` narrowed via `ToDecimalOrNull`)**: `ols_slope`, `ols_intercept`, `ols_rsq`, `ols_forecast`, and `mirr` (overflow at `|x| >= 7.9e27`).

---

## 2. Excel-to-DSL Function Mapping Table

| Excel Function | DSL v14 / Existing Equivalent | Compatibility | Notes / Syntax |
|---|---|---|---|
| `SLOPE(y, x)` | `ols_slope(y, x)` | Exact | Known `y` first, `x` second; flat `x` -> `DOMAIN_ERROR` |
| `INTERCEPT(y, x)` | `ols_intercept(y, x)` | Exact | Known `y` first, `x` second |
| `RSQ(y, x)` | `ols_rsq(y, x)` | Exact | Requires non-flat `x` and non-flat `y` |
| `FORECAST(xNew, y, x)` | `ols_forecast(xNew, y, x)` | SyntaxDiff | Scalar `xNew` first |
| `MIRR(cf, fin, reinv)` | `mirr(cf, financeRate, reinvestRate)` | Exact | Log-sum-exp overflow-safe; requires mixed signs |
| `NPV(rate, cf)` | `xl_npv(rate, cf)` | Exact (for Excel) | `t = 1` start (existing `npv` starts at `t = 0`) |
| `YEARFRAC(d1, d2, basis)` | `xl_yearfrac(d1, d2[, basis])` | Exact (for Excel) | Swaps `d2 < d1`; `basis=1` Excel average-year rule |
| `RANK.EQ(x, a, order)` | `arr_rank_eq(a[, order])` | SemanticDiff | Returns whole rank array; `0=asc` (opposite to Excel `0=desc`) |
| `PERCENTRANK.INC(a, x, sig)` | `arr_percent_rank(a, x[, significance])` | Exact | Truncated to `1..10` digits (`ToZero`, default `3`) |
| `LARGE(a, k)` / `SMALL(a, k)` | `arr_large(a, k)` / `arr_small(a, k)` | Exact | 1-based `k` |
| `PERCENTILE.EXC(a, p)` | `stat_percentile_exc(p, a)` | SyntaxDiff | `p` first; valid domain `1/(n+1) <= p <= n/(n+1)` |
| `PERCENTILE.INC(a, p)` | `quantile(p, a)` | SemanticDiff | `p` first; Type-7 inclusive quantile |
| `TRIMMEAN(a, percent)` | `xl_trimmean(a, percent)` | SemanticDiff | Two-sided `percent` capped at `[0, 0.98]` (vs Excel `< 1`) |
| `SUMIF` / `COUNTIF` / `AVERAGEIF` | `arr_sum_where(v, m)` / `arr_count_where(m)` / `arr_avg_where(v, m)` | SyntaxDiff | Build mask via `arr_map(x > 100, x, px)`; `avg` 0 matches -> `DOMAIN_ERROR` |
| `MATCH(x, a, 0)` | `arr_match_exact(target, a[, notFoundValue])` | SyntaxDiff | 0-based index; returns `notFoundValue` (default `-1`) when missing |
| `ROUNDUP` / `ROUNDDOWN` / `MROUND` | `round_up(x, d)` / `round_down(x, d)` / `mround(x, m)` | Exact | `digits` in `-28..10`; `mround` requires same sign or zero |
| `STDEV.S` / `STDEV.P` / `VAR.S` / `VAR.P` | `stdev_s` / `stdev_p` / `var_s` / `var_p` | Exact | Existing variadic/array statistics (`[0..1091]`) |
| `DATE(y, m, d)` | `date_serial(yyyy, mm, dd)` | SemanticDiff | Unix epoch `1970-01-01 = 0` (offset `25569` from Excel) |
| `YEAR` / `MONTH` / `DAY` / `WEEKDAY` | `date_year` / `date_month` / `date_day` / `date_weekday` | Exact | `date_weekday(s[, returnType])` supports `1` (Sun1..Sat7), `2`, `3` |
| `EDATE` / `EOMONTH` | `date_edate(s, m)` / `date_eomonth(s, m)` | Exact | Month-end clamping / month-end serial |
| `IFERROR` / `IFNA` | Ternary `?:` / `notFoundValue` | Unsupported | Short-circuit error trapping is not supported in v14 |
| `STOCKHISTORY` / `TODAY` / `NOW` / `RAND` / `MODE` / `SLN` / `DDB` / `SYD` / `WORKDAY` / `NETWORKDAYS` | Unsupported (see alternatives) | Unsupported | Use `DslSymbolSeriesBinding` (`DateSerial`), `date_serial`, `rand_unif`/`rand_norm`, `median`/`arr_unique` |

---

## 3. Silent-Miscalculation Pitfalls (7 Critical Differences)

1. **`npv(rate, cf)` vs `xl_npv(rate, cf)`**: `npv` discounts `cf[0]` at `t = 0`, whereas Excel `NPV` discounts `cf[0]` at `t = 1`. Use `xl_npv` for Excel parity.
2. **`log(base, x)` vs Excel `LOG(number, [base])`**: DSL `log` takes the base as the first argument.
3. **`trimmed_mean(x, alpha)` vs `xl_trimmean(a, percent)`**: `trimmed_mean` trims `alpha` from each tail (`<= 0.49`), whereas `xl_trimmean` trims total `percent` (`percent / 2` per tail, capped at `[0, 0.98]`).
4. **`yearfrac(..., 1)` vs `xl_yearfrac(..., 1)`**: `yearfrac` implements ACT/ACT ISDA; `xl_yearfrac` implements Excel's average-year convention across leap-year spans.
5. **`date_serial` vs Excel 1900 serials**: DSL serials use Unix epoch `1970-01-01 = 0`. Convert with `date_from_excel(excelSerial)` (`excelSerial >= 61`, rejecting Lotus fake leap day `60`) and `date_to_excel(serial)` (`serial >= -25508`, exact offset `25569`).
6. **`quantile(p, a)` vs `stat_percentile_exc(p, a)`**: Both put `p` first; `quantile` is Type-7 (`PERCENTILE.INC`), whereas `stat_percentile_exc` is Type-6 (`PERCENTILE.EXC`).
7. **`arr_rank_eq(a[, order])` vs Excel `RANK.EQ`**: DSL uses `0 = ascending` (default) and `1 = descending` (matching `arr_sort` and `arr_rank`), opposite to Excel `RANK.EQ` (`0 = descending`). Pass `arr_rank_eq(a, 1)` for descending competition ranks.

---

## 4. Date Serial Integration (`DslSymbolSeriesField.DateSerial = 5`)

In the GUI DSL Workbench and `IDslExecutionService`, `DslSymbolSeriesBinding` supports `DslSymbolSeriesField.DateSerial = 5`, supplying chronological integer Unix day serials (`1970-01-01 = 0`, timezone-independent calendar date of `candle.Timestamp`) aligned 1:1 with `Open`/`High`/`Low`/`Close`/`Volume` arrays.

---

## 5. MCP `512 / 2,048` Array Limit & Batching Guidance

`sa_evaluate_expressions` enforces `StandardContract` ceilings (`MaxArrayLength = 512`, `MaxInputArrayElements = 2,048`, `MaxArenaElements = 4,096`). Multi-year daily series (e.g., 3-5 years = `735..1,225` trading days) exceed `MaxArrayLength = 512` over MCP and are rejected deterministically. Split long horizons into `<= 512`-bar windows on MCP, or use the desktop DSL Workbench with an expanded performance profile (`DslExpansionMode.ProfileExpanded`).
