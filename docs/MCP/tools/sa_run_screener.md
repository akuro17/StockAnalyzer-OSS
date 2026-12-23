# `sa_run_screener`

- **Mode**: Read-Only

## Contract & Constraints

Finds the symbols whose latest bar meets a condition, with the application's own Screener (the same evaluation as the Screener tab for the daily time frame). Call sa_get_capabilities with includeScreenerCatalog true first to learn the column, criteria and price names; indicator types, parameters and series come from sa_get_capabilities. Give exactly one of conditionTree (a condition you write) or templateId (a Screener template the user saved; ids come from sa_list_templates). conditionTree is a group {operator: And|Or, children: [...]} of groups and comparisons (or one comparison). A comparison is {left: side, comparison: GreaterThan|GreaterThanOrEqual|LessThan|LessThanOrEqual|Equal|NotEqual|Contains|DoesNotContain, right: number | text | side}. Besides those, CrossesAbove, CrossesBelow, Rising, Falling are accepted as comparison and are expanded exactly into the comparisons above, joined by And (the result shows the expansion): CrossesAbove = left > right now and left <= right one bar earlier; CrossesBelow = left < right now and left >= right one bar earlier (a number as right stays that number); Rising and Falling take bars N (1 up to the largest offset) instead of right: every one of the last N bar-to-bar steps of left goes up (Rising) or down (Falling), that is left[0] > left[1] and left[1] > left[2] ... and left[N-1] > left[N] for Rising. The expanded comparisons count against the tree-size limits; an offset that the expansion would push past the largest offset is INVALID_ARGUMENT. A side names exactly one of indicator (with optional parameters and outputSeriesName), price, column or criteria, plus an optional offset (bars back from the latest bar of the side's own time frame, default 0) and an optional timeFrame (see below). Example: {"operator":"And","children":[{"left":{"indicator":"RSI","parameters":{"Period":14}},"comparison":"LessThan","right":30},{"left":{"price":"Close"},"comparison":"GreaterThan","right":{"indicator":"SMA","parameters":{"Period":200}}}]}. A criteria side is 1 when the pattern is present at the bar and 0 otherwise (compare it with Equal 1). A text column (Sector, Industry, Region, Name, Short Name, Business Summary, Notes, Reminder, Tag) is compared with text using Equal, NotEqual, Contains or DoesNotContain. A comparison whose value cannot be calculated (too little history, no metadata) does not match. Indicators that look ahead are not allowed. An indicator that compares two symbols (isCrossTicker in sa_get_capabilities, for example Correlation) needs its ComparisonSymbol parameter: a stored symbol, at most 4 different ones per call; a symbol screened against itself is compared with itself, and the indicator is calculated on the dates both symbols have (a date the comparison symbol lacks gives no value; nothing is forward filled). Indicators that take a workspace group (such as `McClellanOscillator` and `MarketBreadth`) require `UniverseGroupId` from `sa_list_ticker_groups` and are never bound automatically. Give `symbols`, `groupId`, or `symbolsFromResultId` to screen a specific universe. Omit all three to screen every available symbol. An active symbol handle from a producer such as [`sa_search_tickers`](sa_search_tickers.md) can be sliced with `resultOffset` and `resultLimit`. The Screener uses its own `MaxScreenerSymbols` setting, which defaults to 500. As a universe-filter tool, sa_run_screener accepts an empty (0-symbol) handle at resultOffset 0 and returns 0 matches cleanly, whereas detail/analysis tools (such as sa_calculate_indicators_batch) require at least 1 symbol; resultOffset > 0 on an empty handle is INVALID_ARGUMENT. The tree size and offset limits are the application's Screener settings (see sa_get_settings). matchedSymbols are in ascending order, at most maxReturnedMatches (omitted uses effective MaxReturnedMatches, standard 200; explicit values must be within that configured maximum); matchedSymbolCount is the true count and truncated says whether the list was cut. storeResult true publishes all ordered matches before inline truncation, with same-run detail retained subject to the separate detail budget, and emits resultId only on successful response acceptance (for downstream tools accepting symbolsFromResultId); default false. sortBy ranks the matched symbols by one side (an indicator, price or numeric column with optional parameters, outputSeriesName and offset, evaluated exactly like a comparison side; a criteria side or a text column is INVALID_ARGUMENT) in sortDirection Descending (default) or Ascending; the list is then ranked, not alphabetical: matchedSymbols follow ranking, ranking is [{rank, symbol, sortValue}] (rank 1 first; sortValue is the side's value in its own unit, null where it cannot be calculated), a symbol without a value comes after all that have one in either direction, equal values are in ascending symbol order, and maxReturnedMatches keeps the first ranks while matchedSymbolCount stays the true count. Without sortBy there is no ranking key and matchedSymbols stay ascending. Ranking reads the sort side of every matched symbol. includeMatchedValues adds the value of each comparison's two sides for every returned symbol. timeFrame D1 (default), W1 or MN1: a weekly or monthly bar is built from the stored daily bars (the days of the period, dated by their first day), and periods in conditions are in bars of that frame. A last W1 or MN1 period is partial while its last calendar day (the Sunday of the week, the last day of the month) is after the reference date (asOfDate, or the last stored day), the rule of sa_get_candles; completeBarsOnly true (default) evaluates the previous complete period instead and skippedPartialBarCount says for how many symbols, false evaluates the partial period and sets partialLastBar true with its partialPeriodStarts. Each side may name its own timeFrame (D1, W1 or MN1; sortBy too), so one condition can mix frames, for example the daily close against a weekly SMA: {"left":{"price":"Close"},"comparison":"GreaterThan","right":{"indicator":"SMA","parameters":{"Period":10},"timeFrame":"W1"}}. As soon as one side (or sortBy, or a saved template that stores a weekly or monthly side) names a frame, every side reads its own frame: a side without timeFrame reads the tool-level timeFrame (default D1), and a template reads the frames it stores (then the tool-level timeFrame must be D1 or omitted). With no side naming a frame the whole scan is on the tool-level timeFrame as above. A side's period and offset count bars of its own frame. completeBarsOnly and asOfDate apply to every weekly or monthly side. A scan in which sides read their own frames reports each weekly or monthly frame it read in sideFrames [{timeFrame, partialLastBar, partialPeriodStarts, skippedPartialBarCount, symbolsWithoutBarsCount, symbolsWithoutBars}] and has no top-level partialLastBar, partialPeriodStarts or skippedPartialBarCount. INVALID_ARGUMENT (param <side>.timeFrame): a timeFrame on a column read from the stored metadata (only Open, High, Low, Close, Volume, Change and Change % have bars), a frame other than D1 on AnchoredVWAP or on an indicator that compares two symbols; an indicator that compares two symbols is not accepted at all in a scan in which a side names its timeFrame. asOfDate (yyyy-MM-dd, inclusive) evaluates every symbol on its last bar dated on or before that date, reading no later bar (comparison symbols and includeMatchedValues too); a symbol with no bar on or before it is not evaluated and is counted in noDataAtAsOfCount instead of evaluatedSymbolCount. With `asOfDate`, condition, saved-template and ranking columns must read bar series or point-in-time Filed fundamentals. Other columns use a stored snapshot or current-scan context (including RS Rating and cross-sectional values) and return `INVALID_ARGUMENT`. The opt-in [capabilities catalog](sa_get_capabilities.md#screener-column-temporal-capability) reports `temporalKind` and `supportsAsOfDate` using this same admission policy. Admission does not guarantee available facts, sufficient history, non-null values, historical membership or an exact observation date; other input restrictions still apply. See [Historical universe](#historical-universe) for the evidence required to select symbols for a past date. allowUnregistered true also accepts symbols (and comparison symbols) that are not in the ticker list but have stored daily bars; they are named in warnings, and a symbol without stored bars is SYMBOL_NOT_FOUND. It applies to symbols and symbolsFromResultId only (groupId and all-tickers modes evaluate registered symbols only); rejecting an unregistered symbol from a handle reports parameter symbolsFromResultId. A template is run as the user saved it (enabled entries combined from the first to the last by the And or Or of the preceding entry); entries that can never match here are listed in warnings. Every response includes `notes[]` with `SURVIVORSHIP_BIAS_UNIVERSE` disclosing that evaluation covers only symbols present in the local Parquet dataset and excludes delisted symbols removed from disk. The tool never changes anything and never fetches data.

`storeResult: true` publishes the complete matched symbol order on successful response acceptance; inline limits do not truncate it. Same-run rank detail may be retained separately. Check `rowsAvailable` via [`sa_list_result_handles`](sa_list_result_handles.md) and replay saved pages with [`sa_get_result_page`](sa_get_result_page.md).

## Filed relative filters

The 39 Filed relative columns are available in the explicit Screener catalog and the inline conditionTree on this tool only. They are not admitted in stored templates, template building, standalone condition validation or ticker filtering. Use the Percentile, Quartile, or Sector Z of a supported Filed ratio or rate, for example `{"column":"Filed Current Ratio Percentile","fiscalOffset":1}`. `fiscalOffset` is an integer 0..19 (default 0). Populations are separate per metric and fiscal year; matching and output limits do not change a rank. The score uses the original Filed value available on the current local evaluation day. An unavailable Filed value is not a zero.

These filters require bar `offset` 0 and reject an explicit `asOfDate`. Do not use them as `sortBy`; sort by the underlying numeric Filed column if needed. `includeMatchedValues` shows the same scores used to filter. Original Filed columns still accept their existing date and sort options.

## Historical universe

- For current discovery, call [`sa_search_tickers`](sa_search_tickers.md) with `storeResult: true` and pass its `resultId` as `symbolsFromResultId`.
- For an evaluation dated in the past, select symbols from independently established evidence of what was available as of that date. `asOfDate` limits which bars the Screener reads. A search handle based on today's metadata or notes can introduce look-ahead into symbol selection. Current ticker lists and saved group membership can also introduce survivorship bias.

### Actual date disclosure (F04-C)

- **Current contract:** `asOfDate` is the inclusive input-data cutoff, not the final trading date actually used in the evaluation. The response's `asOfDate` echoes the request. Weekly or monthly period labels, a Filed receipt date, and bars read by an indicator offset are not aliases for the cutoff or the actual final trading date. `temporalKind` and `supportsAsOfDate` describe column admission only. See [AI integration, Tools](../../SA_AI_INTEGRATION.md#7-tools).
- **Status:** F04-C remains deferred. The tool does not return the final trading date used per symbol and time frame.
- **Prerequisites for revisiting F04-C:**
  1. Measure enough catalog regression budget headroom for the proposed contract in every affected configuration, including mask 16. This is not a runtime limit.
  2. Agree explicitly on the dates to include and exclude, including whether Filed receipt dates, comparison-symbol dates, or indicator-offset reference dates are outside the scope.
  3. Show that the dates can come from the same window used for evaluation after a single data cutoff, without re-querying.
- **Approval:** Satisfying these prerequisites does not authorize implementation.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `conditionTree` | `object` | No | - | Condition tree. Exactly one of conditionTree/templateId. |
| `templateId` | `string` | No | - | Saved screener template ID (sa_list_templates). Exactly one of conditionTree/templateId. |
| `symbols` | `array` | No | - | Symbols to screen, up to `MaxScreenerSymbols` (default 500). Omit all three universe arguments to screen every available symbol. Mutually exclusive with `groupId` and `symbolsFromResultId`. |
| `groupId` | `string` | No | - | Guid of a saved ticker group (from sa_list_ticker_groups) to screen. Mutually exclusive with symbols and symbolsFromResultId. |
| `symbolsFromResultId` | `string` | No | - | Active symbol handle from a [compatible producer](sa_list_result_handles.md) such as [`sa_search_tickers`](sa_search_tickers.md) with `storeResult: true`. Mutually exclusive with `symbols` and `groupId`. |
| `resultOffset` | `integer` | No | default: `0`, min: `0` | 0-based start index within symbolsFromResultId. Default 0. |
| `resultLimit` | `integer` | No | `1..MaxScreenerSymbols` (configured maximum, default 500) | Maximum symbols to read from `symbolsFromResultId`. |
| `timeFrame` | `string` | No | enum: `["M1","M5","M15","M30","H1","H4","D1","W1","MN1"]` | Time frame of the bars of every side that names no timeFrame of its own. Supported: D1, W1, MN1. Default D1. |
| `completeBarsOnly` | `boolean` | No | - | W1 and MN1 only (ignored for D1): true (default) evaluates the last complete period when the latest one has not ended; false evaluates the partial period and says so (partialLastBar). |
| `sortBy` | `object` | No | - | Rank the matched symbols by one side: {indicator\|price\|column: name, parameters?, outputSeriesName?, offset?} (the same side object as in conditionTree; not criteria or a text column). |
| `sortDirection` | `string` | No | enum: `["Descending","Ascending"]` | Descending (default: larger value first) or Ascending. Needs sortBy. |
| `asOfDate` | `string` | No | - | Inclusive evaluation date (`yyyy-MM-dd`). Defaults to the latest stored bar. Only bar-series or point-in-time Filed condition/template/rank columns are admitted; current-context columns are refused. See [Historical universe](#historical-universe) for symbol selection. |
| `includeMatchedValues` | `boolean` | No | - | Add the values each comparison read, per returned symbol. Default false. |
| `allowUnregistered` | `boolean` | No | - | Accept symbols that are not in the ticker list but have stored daily bars. Applies to symbols and symbolsFromResultId (groupId and all-tickers modes evaluate registered symbols only). Default false. |
| `maxReturnedMatches` | `integer` | No | `1..MaxReturnedMatches`; omitted uses the effective value (standard `200`) | Maximum inline matched symbols and, when sorted, ranking rows. It does not set the number of stored matches. |
| `storeResult` | `boolean` | No | - | Store all matched symbols in memory and return resultId for downstream tools. Default false. |
| `includeMatchedSymbols` | `boolean` | No | - | Include matchedSymbols (and ranking) in the response. Default true; false requires storeResult true and cannot be combined with includeMatchedValues. |

## Omitted `outputSeriesName`

When an indicator side omits `outputSeriesName`, the first series of the type's `outputSeriesNames` that does not look ahead is used. For most indicators that is the main series. It is not for `GranvilleBuySignal`, `GranvilleSellSignal`, `MarketStructureBos`, `MarketStructureChoch`, `MurreyMath`, `PointAndFigure` and `Renko`: name the series for these.

## Example Call

```json
{
  "timeFrame": "D1",
  "conditionTree": {
    "left": {
      "price": "Close"
    },
    "comparison": "GreaterThan",
    "right": {
      "indicator": "SMA",
      "parameters": {
        "Period": 10
      },
      "timeFrame": "W1"
    }
  },
  "maxReturnedMatches": 50
}
```

Minimal `Rising` leaf example (`bars` replaces `right`):

```json
{
  "left": {
    "price": "Close"
  },
  "comparison": "Rising",
  "bars": 5
}
```

## Common Errors

- `CONDITION_LIMIT_EXCEEDED`: Condition tree depth or node count exceeds server limits.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds.
- `SYMBOL_NOT_FOUND`: Symbol has no stored market data (or is unregistered when allowUnregistered is false).
- `TEMPLATE_NOT_FOUND`: No saved template matches the given templateType and templateId.

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/resultOffset/description`: 0-based offset in symbolsFromResultId. Default 0.
- `/inputSchema/properties/resultLimit/description`: Max symbols from symbolsFromResultId (1..500).
- `/inputSchema/properties/asOfDate/description`: Evaluation date (yyyy-MM-dd, inclusive): each symbol is evaluated on its last bar on or before it. Default: the latest stored bar. Columns other than those read from the bars are refused with it.
- `/inputSchema/properties/maxReturnedMatches/description`: Matched symbols returned. Default/max 200.
