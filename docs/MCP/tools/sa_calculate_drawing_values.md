# `sa_calculate_drawing_values`

- **Mode**: Read-Only

## Contract & Constraints

Calculates the values the chart's Data tab shows for a drawing tool (for example Fibonacci levels, trend line price, channel lines) from virtual control points, without drawing anything or saving anything. Read-only. The values are produced by the same code as the chart's drawing objects. Control points are chosen by anchorMode: RangeExtremes (two-point tools: the lowest low and the highest high inside the last anchorBars bars, the earlier bar is the first point), RangeEndpoints (the first and the last bar of that window, price taken from priceField; one- and two-point tools), AutoPivots (confirmed swing highs and lows of the last anchorBars bars: a two- or three-point tool takes the latest alternating pivots in time order, a one-point tool the latest pivot or, with pivotPreference High or Low, the latest pivot of that kind; pivotLeftStrength and pivotRightStrength are the bars each side a swing must dominate; not for LongPosition and ShortPosition), or Explicit (points: one {date, price or priceField} per control point; the only mode for LongPosition, ShortPosition and the other three-point tools). LongPosition points are Entry, Stop, Target with Stop < Entry < Target; ShortPosition points are Entry, Stop, Target with Target < Entry < Stop. RegressionTrend, AnchoredVWAP and ClassicPivotPoints are calculated from the loaded bars with the default options of the chart tool (RegressionTrend: 2 standard deviations, not extended; AnchoredVWAP: no bands, typical price; ClassicPivotPoints: daily, no extension); RegressionTrend ignores the prices of its two points (only their dates matter) and AnchoredVWAP and ClassicPivotPoints use only the date of their point. DatePriceRange (2 points) is calculated from the loaded bars between its two dates (price change, bar count, volume, highest high, lowest low, maximum drawdown, volatility; volatility is in percent per bar and is not annualised); DistributionRange (2 points) computes closed-range empirical distribution statistics (`SampleCount`, `Mean`, `StdDev`, `Median`, `IQR`, `Skewness`, `ExcessKurtosis`, `ReferenceDistribution`, `BinCount`) over `[t_start, t_end]` without inspecting bars prior to `t_start`; RangeRegimeDiagnosticCard (2 points) reports the existing ten rows by default, including annualisation and the bar count; CrossLine (1 point) gives the values of a horizontal line and a vertical line at its control point. anchorBars counts bars of the chosen timeFrame, not calendar days; left out, it is every loaded bar. Values are evaluated at evaluationDates (default: the last loaded bar); a date without a matching bar is allowed (hasBar false, no current price). Ordinary geometry can still be evaluated. Extended statistical evaluations use only eligible bars at or before the evaluation date; see [Historical weekly and monthly evaluations](#historical-weekly-and-monthly-evaluations) for the daily cutoff before aggregation. Time math is calendar time (price change per 24 hours), not bar count. Causal as of endDate (bars after it are never read). FibonacciRetracement: level 0 is the second point and level 1 the first point. GannFan: AxB means A time units to B price units (slope factor B/A); 1x1 runs through both points. SineLine: the first point is the centre line and the start of the wave; the second price sets the amplitude and the second date the period; the curve reaches the second price a quarter period after the first date, not at the second date. TimeCycles: a date on a cycle boundary starts a new cycle (phase 0%); NextCycle is the first boundary strictly after the date. Weekly and monthly bars are dated by the first day of their period; an evaluation date is matched to a bar only by exact date. For W1 and MN1 droppedLeadingBar says whether the oldest, partial period was left out; completeBarsOnly adds the partial-bar keys of sa_get_candles. The answer lists the control points that were used; extended automatic evaluations place them in each evaluation as described below.

## Extended statistical ranges

- **Activation:** For `DistributionRange`, set `showExtendedStatistics` to true, select at least one overlay other than `None`, or select the `Beta` or `Levy` reference. Changing only trim or confidence does not activate the extension. For `RangeRegimeDiagnosticCard`, select at least one section other than `None`. Other tools and ordinary (non-extended) calls keep their existing behavior. For ordinary calls, no new response fields are added.
- **Rows:** A nonempty extended evaluation starts with the same nine DistributionRange rows or ten card rows calculated on the effective slice. Only `showExtendedStatistics` appends the 13 distribution detail rows; the card appends only rows of enabled sections (nine additional rows when all are enabled). A Beta/Levy fit replaces only the distribution Reference row. Each returned row has `key`, `label`, `value` and `text`; an unavailable number is null. The tests on the card keep their statistic in `value`; raw and adjusted p-values appear in `text`. Adjustment uses the fixed family of four tests (Jarque-Bera, one-sample t, Ljung-Box and variance ratio), including hidden tests when a test section is enabled. If the family is incomplete, no adjusted p-value is given.
- **Window:** Both endpoints are inclusive. The extended evaluation uses the latest 2000 bars at most within its anchor range and at or before its evaluation time. The two anchors do not move due to truncation. Both parts of the result use these same bars. An empty window gives no rows, zero counts and null times. The ordinary path is not subject to this 2000-bar cap; the existing MCP load limit still applies to both paths.
- **Historical anchors:** In the three automatic modes (`RangeExtremes`, `RangeEndpoints`, `AutoPivots`), an extended call chooses anchors independently for each evaluation from its available prefix. For `AutoPivots`, confirmation must be in that prefix. The anchors actually used are returned at `evaluations[].controlPoints`; root `controlPoints` is absent in this case. A historical prefix insufficient to select the requested anchors returns `INSUFFICIENT_MARKET_DATA`. Explicit anchors stay fixed at the root. A later point cannot use a price inferred from a bar after the evaluation (`INVALID_ARGUMENT`); supply a literal price. Extended weekly and monthly calls with explicit evaluation dates also require the period confirmation described below. There are no anchor coordinates in the values themselves.
- **Metadata:** Extended evaluations put `truncation` at `evaluations[]`, beside `values`, even when not truncated. It contains `isTruncated` (boolean), `requestedBars` and `effectiveBars` (integers), and `effectiveStartTime` and `effectiveEndTime` (round-trip ISO 8601 timestamps or null). Times preserve the candle's kind: UTC `Z`, a local offset, or no suffix for an unspecified zone. Counts include only loaded, eligible bars; they are bar counts, not valid sample counts. Only actual truncation appends one final `RangeTruncated` row, whose value is the effective bar count.
- **Saved drawings:** [`sa_get_chart_drawings`](sa_get_chart_drawings.md) instead uses saved anchors and settings and the last stored bar on or before its `endDate`. For a successful extended result, the same metadata is at `objects[].truncation`, beside `calculatedValues`. It is not written for ordinary objects or when `includeCalculatedValues` is false. A calculation that cannot represent a required legacy-prefix value fails the extended evaluation: virtual calls return `INVALID_ARGUMENT`, whereas saved drawings still return the object with `valuesSupported: false`, no calculated rows and a warning. Ordinary undefined metrics are still reported as null without failing the whole evaluation.

### Historical weekly and monthly evaluations

- **Scope:** Only extended `DistributionRange` and `RangeRegimeDiagnosticCard` calls on `W1` or `MN1` with explicit `evaluationDates`. Omitting the dates keeps the existing latest loaded bar evaluation; daily, ordinary, other-tool, and saved-drawing calls do not use this route.
- **Daily cutoff before aggregation:** For each evaluation, cut daily OHLCV at the earlier of the evaluation date and `endDate` (if given), then build the period bars. Later trading days in the same labelled period do not enter the evaluation. With `completeBarsOnly: true`, also exclude that evaluation's uncompleted period. Completion uses the ISO week's Sunday or the calendar month's last day and the reference date, capped by that evaluation's cutoff. The request reference date is the earlier of `endDate` (if given) and the latest known stored daily date. With `false` or omitted, keep a partial period through the cutoff if daily data exists. Top-level bar counts and partial-bar fields still describe the request window.
- **Fixed request window:** The left and right bounds are the first and last bars of the request's original loaded `lookbackBars` window, after any request-wide complete-period filtering. Do not backfill older bars for an earlier evaluation. The evaluation's bars supply the automatic points, the statistical input, and `currentPrice`. A weekly/monthly bar retains its period-start label: only an exact label match sets `hasBar: true` and returns that bar's cutoff close. Otherwise `hasBar` is false and `currentPrice` is null.
- **Fixed explicit points:** A literal `points[i].price` stays fixed at the root. A point without a literal price (including one with `priceField`) may use its snapped period bar only if that bar's calendar end is on or before both the request reference date and the earliest requested evaluation date, regardless of request order. If the required reference or period confirmation is absent, the call returns `INVALID_ARGUMENT` at `points` and asks for an explicit price. A period-start label alone does not prove the full period's price was known. Explicit points are not repeated at each evaluation.

The extended-analysis arguments are optional, but if supplied they must have the stated JSON type and belong to the selected tool. Nulls, repeated flag/section names, unknown or numeric enum names, and out-of-range numbers are rejected with `INVALID_ARGUMENT`. Ordinary default calls need none of these arguments.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbol` | `string` | Yes | - | Ticker symbol ('.' == '-', e.g. 7203-T). |
| `timeFrame` | `string` | Yes | enum: `["M1","M5","M15","M30","H1","H4","D1","W1","MN1"]` | Bar timeframe (D1, W1, MN1). |
| `endDate` | `string` | No | - | Inclusive end date (yyyy-MM-dd). |
| `lookbackBars` | `integer` | No | default: `10000`, min: `1`, max: `10000` | Stored bars loaded up to endDate (1..10000, newest last). |
| `tool` | `string` | Yes | enum: `["TrendLine","Ray","HorizontalLine","VerticalLine","Arrow","PriceLabel","FibonacciRetracement","FibonacciFan","FibonacciExpansion","FibonacciChannel","ParallelChannel","GannFan","GannBox","SineLine","TimeCycles","Pitchfork","AngleTool","GannSquareOfNine","TargetPriceProjection","LongPosition","ShortPosition","RegressionTrend","AnchoredVWAP","ClassicPivotPoints","CrossLine","DatePriceRange","DistributionRange","GarchVolatilityCone","RangeRegimeDiagnosticCard"]` | Drawing tool name. |
| `anchorMode` | `string` | Yes | enum: `["Explicit","RangeExtremes","RangeEndpoints","AutoPivots"]` | Anchor mode. |
| `anchorBars` | `integer` | No | default: `10000`, min: `1`, max: `10000` | Lookback bars for non-Explicit modes (1..10000). Default: all loaded. |
| `pivotLeftStrength` | `integer` | No | default: `5`, min: `1`, max: `50` | AutoPivots: left swing bars (1..50). Default 5. |
| `pivotRightStrength` | `integer` | No | default: `5`, min: `1`, max: `50` | AutoPivots: right swing bars (1..50). Default 5. |
| `pivotPreference` | `string` | No | enum: `["Latest","High","Low"]` | AutoPivots 1-point tools: pivot choice. Default Latest. |
| `priceField` | `string` | No | enum: `["Open","High","Low","Close"]` | Bar price for RangeEndpoints and Explicit points without price. Default Close. |
| `points` | `array` | No | - | Explicit: [{date, price?, priceField?}] per control point. |
| `regimeCardSections` | `array` | No | items: `string` | Unique case-sensitive section names: `None`, `NormalityAndMean`, `Autocorrelation`, `RiskAndJumps`. Empty array disables the extension. RangeRegimeDiagnosticCard only. |
| `pAdjustMethod` | `string` | No | enum: `["Holm","BenjaminiYekutieli"]` | RangeRegimeDiagnosticCard only. Four-test family correction; effective default Holm. |
| `regimeCardPeriodsPerYear` | `integer` | No | min: `1`, max: `366` | RangeRegimeDiagnosticCard only. Effective default 252, independent of chart timeframe. |
| `distributionOverlayFlags` | `array` | No | items: `string` | Unique case-sensitive names: `None`, `RobustLocations`, `TailLines`, `ZScoreMarker`, `CdfCurve`. Empty array disables overlays, not other activation conditions. DistributionRange only. |
| `showExtendedStatistics` | `boolean` | No | - | DistributionRange only. Append 13 detail rows; effective default false. |
| `trimFraction` | `number` | No | min: `0`, max: `0.49` | DistributionRange only. Trim/Winsor fraction; effective default 0.10. |
| `tailConfidence` | `number` | No | min: `0.5`, max: `0.999` | DistributionRange only. Return-tail confidence; effective default 0.95. |
| `distributionReferenceDistribution` | `string` | No | enum: `["None","Normal","StudentT","Laplace","Logistic","Cauchy","Gev","Uniform","LogNormal","Gamma","Weibull","Exponential","Pareto","Beta","Levy"]` | DistributionRange only. Effective default Normal; Beta and Levy also activate the extension. |
| `distributionDataMode` | `string` | No | enum: `["LogReturn","SimpleReturn","Price"]` | DistributionRange only. Effective default LogReturn; Price does not compute return-tail measures. |
| `distributionPriceSource` | `string` | No | enum: `["Close","Open","High","Low","Median","Midpoint","Typical","Weighted","Average","HeikinAshiOpen","HeikinAshiHigh","HeikinAshiLow","HeikinAshiClose","TrueHigh","TrueLow"]` | DistributionRange only. Effective default Close. |
| `evaluationDates` | `array` | No | - | Evaluation dates (yyyy-MM-dd, 1..20). Default: last bar. |
| `showExtensions` | `boolean` | No | - | FibonacciRetracement: use extension levels. |
| `pitchforkKind` | `string` | No | enum: `["Andrews","Schiff","ModifiedSchiff"]` | Pitchfork: kind. Default Andrews. |
| `completeBarsOnly` | `boolean` | No | - | W1/MN1 only: true drops incomplete last period; false keeps it; both add partial-bar keys. |
| `allowUnregistered` | `boolean` | No | - | Allow unregistered ticker with stored bars. Default false. |

## Example Call

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "tool": "FibonacciRetracement",
  "anchorMode": "RangeExtremes",
  "anchorBars": 120
}
```

### Ordinary distribution

No new fields; the nine ordinary rows use the existing range.

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "tool": "DistributionRange",
  "anchorMode": "RangeEndpoints",
  "anchorBars": 120
}
```

### Extended distribution with historical evaluations

The automatic points are selected per date. If the evaluation has 2001 bars in its closed range, it reports 2000 effective bars, 22 base/detail rows and one final truncation row. With exactly 2000 selected bars there is no truncation row.

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "tool": "DistributionRange",
  "anchorMode": "RangeEndpoints",
  "anchorBars": 2001,
  "showExtendedStatistics": true,
  "distributionOverlayFlags": [
    "TailLines",
    "CdfCurve"
  ],
  "tailConfidence": 0.975,
  "evaluationDates": [
    "2025-03-03",
    "2025-03-04"
  ]
}
```

### Extended regime card

All three sections append nine rows to the ten-row prefix. The fixed family is adjusted with Benjamini-Yekutieli when all four tests are valid.

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "tool": "RangeRegimeDiagnosticCard",
  "anchorMode": "RangeEndpoints",
  "anchorBars": 120,
  "regimeCardSections": [
    "NormalityAndMean",
    "Autocorrelation",
    "RiskAndJumps"
  ],
  "pAdjustMethod": "BenjaminiYekutieli",
  "regimeCardPeriodsPerYear": 252
}
```

### Compare an existing saved drawing

Pass this request to `sa_get_chart_drawings`; do not send virtual tool settings. Compare rows and window metadata only when saved settings, input bars and anchors match. Saved tools do not choose new anchors.

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "endDate": "2025-03-04",
  "includeCalculatedValues": true
}
```

## Common Errors

- `INSUFFICIENT_MARKET_DATA`: Not enough stored bars or overlapping dates to compute the result.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds.
- `SYMBOL_NOT_FOUND`: Symbol has no stored market data (or is unregistered when allowUnregistered is false).

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/anchorBars/description`: Lookback bars for non-Explicit modes (1..10000). Default: all loaded.
- `/inputSchema/properties/pivotLeftStrength/description`: AutoPivots: left swing bars (1..50). Default 5.
- `/inputSchema/properties/pivotRightStrength/description`: AutoPivots: right swing bars (1..50). Default 5.
