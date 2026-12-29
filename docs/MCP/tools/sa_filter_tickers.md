# `sa_filter_tickers`

A `groupId` saved filter and its filter ancestors must be admissible before evaluation. The first invalid saved rule returns `INVALID_ARGUMENT` at `groupId`, with the offending filter and zero-based rule index, the failing part and its reason. This is distinct from `GROUP_NOT_FOUND`, `LIMIT_EXCEEDED` and a valid empty result; no success handle is saved. Existing inline rule errors remain scoped to `rules[index].field`, `.operator` or `.value` as appropriate.

- **Mode**: Read-Only

## Contract & Constraints

Filters tickers with rules sent in the call, the same rules and evaluator as a Tickers-tab filter (no saved filter, group or template needed), and optionally a Screener condition. Universe: symbols (a list of symbols), groupId (a saved ticker group), symbolsFromResultId (a handle from a previous sa_run_screener or sa_filter_tickers call with storeResult true, optionally sliced with resultOffset/resultLimit), or none of the three (every registered symbol); symbols, groupId, and symbolsFromResultId exclude each other. As a universe-filter tool, sa_filter_tickers accepts an empty (0-symbol) handle at resultOffset 0 and returns 0 matches cleanly, whereas detail/analysis tools (such as sa_calculate_indicators_batch) require at least 1 symbol; resultOffset > 0 on an empty handle is INVALID_ARGUMENT. The universe may hold at most 5000 symbols by default (configurable range 1..10000; LIMIT_EXCEEDED, never cut). rules: at most 32, all must hold (AND). Each rule is {field, operator, value?, secondaryValue?, isCompareToField?}. field is a ticker column name or alias as used by the Tickers tab (for example Close, ChangePercent, Sector, Tag, TrailingPE, MarketCap); an unknown field is INVALID_ARGUMENT, never an empty result. With isCompareToField true, value is another field of the same kind (number with number, text with text). Numeric fields accept: == = Equals Equal != NotEquals NotEqual > GreaterThan >= GreaterThanOrEqual < LessThan <= LessThanOrEqual, and value must be a number. Text fields accept: *= Contains !*= NotContains !Contains DoesNotContain == = Equals Equal != NotEquals NotEqual (text comparison ignores case). The Tag field accepts: *= Contains ContainsTag !*= NotContains !Contains DoesNotContain == = Equals Equal != NotEquals NotEqual (tags are separated by comma or semicolon). Text fields and Tag also accept StartsWith ^= EndsWith $= (ignoring case): value (or the other field with isCompareToField true) must not be blank; on a text field the pattern is used as typed (surrounding spaces count), on Tag it is trimmed and matched against each trimmed tag. Every field kind also accepts IsEmpty Empty IsNull and IsNotEmpty NotEmpty IsNotNull: omit value (or send only blanks; any other text is INVALID_ARGUMENT) and do not set isCompareToField; empty means no value, a non-finite number or blank text, while 0 and false are values (a price column that was never filled is the exception, see below). Every other operator requires value. Numeric fields also accept Between and NotBetween: value is the lower and secondaryValue the upper bound, both numbers and both inclusive; a lower bound above the upper one is INVALID_ARGUMENT, isCompareToField must not be true, and a symbol whose field has no number matches neither. Text fields and Tag also accept In and NotIn: value is a list separated by comma or semicolon (entries are trimmed, empty ones ignored, an empty list is INVALID_ARGUMENT, isCompareToField must not be true), compared ignoring case; a text field must equal an entry as a whole, Tag matches when any of its tags is in the list; a symbol without a tag or with a blank/whitespace field value matches neither comparison, list, affix, nor range operator (including `!=`, `!*=`/`NotContains`, `NotIn`, and `== ""`) — use `IsEmpty` / `IsNotEmpty` to detect missing or blank fields, and rules affected by this unified missing semantics emit a non-blocking migration warning in `warnings`. secondaryValue with any other operator is INVALID_ARGUMENT. ComparisonOperator enum spellings are normalised case-insensitively via ComparisonOperatorExtensions.ToSymbolString (integer strings remain refused). A field that depends on daily bars (Open, High, Low, Close, Volume, Change, ChangePercent, valuation ratios built on the price) uses the latest stored daily bar and the one before it; a symbol without stored bars has no price: its Open, High, Low, Close, Volume, Change and ChangePercent are empty (IsEmpty matches them, no comparison does), except Close, Change and ChangePercent taken from a stored current price. A zero Open, High, Low or Close is always empty; a zero Volume, Change or ChangePercent of a symbol with a bar is a value; includeFields returns null for an empty column. Values keep the unit of the Tickers-tab column: ChangePercent is a percent value (1.5 means 1.5 %), prices are in the currency of the stored data. The Notes column reads from NotesCache (the latest 1 note per ticker); use sa_search_tickers or sa_search_notes to search full note history. screener is {conditionTree} in the grammar of sa_run_screener (see its description and sa_get_capabilities with includeScreenerCatalog true); it is applied after the rules, to the symbols the rules kept, on the latest daily bar exactly as sa_run_screener does, and at most 500 symbols may reach it (LIMIT_EXCEEDED: narrow the universe or the rules). Matches are sorted by symbol (ordinal, ascending) and paged with offset and limit. includeFields adds those columns to each returned match (null when the value is not available). storeResult true publishes all matched symbols before offset/limit paging only after successful response acceptance and emits resultId (for downstream tools accepting symbolsFromResultId); default false. This producer retains symbols only (rowsAvailable false); sa_get_result_page replays their saved order without claiming screener sort detail. Without rules and screener the whole universe is returned. Without allowUnregistered, symbols that are not in the ticker list are counted in universe.unregisteredCount and left out (except for symbolsFromResultId where unregistered symbols fail SYMBOL_NOT_FOUND with parameter symbolsFromResultId). allowUnregistered true evaluates the listed symbols (from symbols or symbolsFromResultId) that are not in the ticker list but have stored daily bars (named in warnings); a symbol without stored bars is SYMBOL_NOT_FOUND. It applies to symbols and symbolsFromResultId only, not to groupId or the whole-list universe. The result is a snapshot of today's stored data (the latest stored bars and the stored metadata), not of a past date: do not use it to build the universe of an analysis dated in the past; for that use sa_run_screener with asOfDate, which refuses snapshot columns.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | No | - | Symbols to filter, 1 to 5000 by default (configurable 1..10000). Excludes groupId and symbolsFromResultId. Omit all three to filter every registered symbol. |
| `groupId` | `string` | No | - | Guid of a ticker group from sa_list_ticker_groups; its members are the universe. Excludes symbols and symbolsFromResultId. |
| `symbolsFromResultId` | `string` | No | - | Handle id from sa_run_screener or sa_filter_tickers (storeResult true). Excludes symbols and groupId. |
| `resultOffset` | `integer` | No | default: `0`, min: `0` | 0-based start index within symbolsFromResultId. Default 0. |
| `resultLimit` | `integer` | No | min: `1`, max: `5000` | Maximum symbols to read from symbolsFromResultId (1..5000 by default; configurable 1..10000). |
| `rules` | `array` | No | - | Filter rules, at most 32; all must hold. Omit or send [] for no rule. |
| `screener` | `object` | No | - | A Screener condition applied after the rules, to the symbols they kept. |
| `includeFields` | `array` | No | - | Ticker columns to add to each returned match; each must be a known column name or alias. |
| `offset` | `integer` | No | default: `0`, min: `0` | Number of matches to skip. Default 0. |
| `limit` | `integer` | No | default: `100`, min: `1`, max: `1000` | Page size. Default 100, at most 1000. |
| `allowUnregistered` | `boolean` | No | - | Evaluate listed symbols that are not in the ticker list but have stored daily bars. Applies to symbols and symbolsFromResultId (groupId and all-tickers modes evaluate registered symbols only). Default false. |
| `storeResult` | `boolean` | No | - | Store all matching symbols in memory and return resultId for downstream tools. Default false. |
| `includeMatches` | `boolean` | No | - | Include matches in the response. Default true; false requires storeResult true and cannot be combined with includeFields. |

## Example Call

```json
{
  "symbols": [
    "MSFT",
    "AAPL"
  ],
  "rules": [
    {
      "field": "Close",
      "operator": "\u003E",
      "value": "100"
    }
  ],
  "screener": {
    "conditionTree": {
      "left": {
        "indicator": "RSI",
        "parameters": {
          "Period": 14
        }
      },
      "comparison": "LessThan",
      "right": 70
    }
  },
  "includeFields": [
    "Close",
    "ChangePercent"
  ],
  "limit": 50
}
```

## Common Errors

- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid date range, or mutually exclusive arguments.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds.
- `SYMBOL_NOT_FOUND`: Symbol has no stored market data (or is unregistered when allowUnregistered is false).

## Extended discovery notes

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/resultOffset/description`: 0-based offset in symbolsFromResultId. Default 0.
- `/inputSchema/properties/resultLimit/description`: Max symbols from symbolsFromResultId (1..5000).
- `/inputSchema/properties/rules/items/properties/isCompareToField/description`: True when value names another field of the same kind. Default false.
- `/inputSchema/properties/screener/properties/conditionTree/description`: The condition tree, in the grammar of sa_run_screener.
- `/inputSchema/properties/offset/description`: Number of matches to skip. Default 0.
- `/inputSchema/properties/limit/description`: Page size. Default 100, at most 1000.
