# `sa_render_chart_image`

- **Mode**: Read-Only

## Contract & Constraints

Renders the stored bars of one symbol as an inline Base64 PNG image (returned in the response without saving files to disk; use `sa_export_chart_images` to write PNG files): primary series (`Candlestick`, `CloseLine`, `CloseArea`, or `None` for indicator-only rendering), an optional volume panel, overlay indicator lines on the price panel, up to 2 oscillator panels, buy/sell markers, and optional saved drawings. Supports two styles via `style`:

- `AiRecognitionV1` (default): fixed high-contrast style for AI image reading (user chart colours and appearance settings are never read; text is ASCII-only; response JSON keys and PNG pixels remain backwards-compatible). Explicit `themeMode`, `includeHeader: true`, `background: "Transparent"`, opaque `#RRGGBB` `background`, or `preset: "Sparkline"` is `INVALID_ARGUMENT` (`color` and `seriesColors` are validated for syntax and ignored under `AiRecognitionV1`). Up pixel colour `#D32F2F`, down `#1565C0`, open equal to close `#808080` (also in `colors`).
- `UserSettings`: read-only rendering using the user's saved chart appearance (`user_chart_settings.json`, `user_theme.json`, and `user_indicator_defaults.json`, never creating or mutating files). Supports `themeMode` (`Current`, `Dark`, or `Light`; mutually exclusive with `White`/`LightGray` `background`, allowed with `Transparent` and opaque `#RRGGBB`), `background` (`White`, `LightGray`, `Transparent` alpha-channel PNG background, or strict 6-digit opaque `#RRGGBB` overriding canvas/header/legend fill without luminance polarity inference), optional top header band (`includeHeader`, default `true`, forced `false` for `preset: "Sparkline"` unless explicitly set), `preset: "Sparkline"`, and per-indicator `color` and `seriesColors` overrides (at most 32 entries per indicator; runtime color arguments accept `#RRGGBB` or `#AARRGGBB` only—`#RGB`, CSS named colors, and fully transparent `A=00` are rejected). Emits verification fields (`style`, `styleHash`, `resolvedFontFamily`, `dataAsOf`, `appliedIndicators`, `drawnObjectCount`), syncs `background` (`dark`, `light`, `Transparent`, or normalized `#RRGGBB`) and `colors` to the resolved palette, and merges appearance/rendering warnings into `warnings`. `resolvedFontFamily` reports the configured `ChartImageFontFamily` or `system-default` when unset. `styleHash` is a 64-character lowercase SHA-256 digest of logical style settings (sparse-encoded so default legacy options retain backwards-compatible hashes; `#RRGGBB` populates `BackgroundMode` even for `#FFFFFF` so omitted vs explicit hex differ; physical OS font names are excluded).

**Compact Mode, Normalization, Baseline Split & Standalone Indicators**:

- **Compact Mode**: Automatically activates when `preset: "Sparkline"` or `width * height <= CompactChartMaxPixels` (default `32768`), allowing widths down to `MinCompactImageWidthPx` (`64`) and heights down to `MinCompactImageHeightPx` (`20`). Non-compact charts require at least `320 x 240` px. `CloseLine`, `CloseArea`, and `None` (standalone indicator) require at least `MinLineBarSpacingPx` (default `0.5`) px per bar; `Candlestick` requires at least `4` px per bar.
- **Window & Complete Bars**: Specify either `startDate` (`yyyy-MM-dd`, inclusive) or `barCount` (mutually exclusive). `endDate` (`yyyy-MM-dd`, inclusive) ends the window at the last bar dated on or before it. `completeBarsOnly: true` drops a partial trailing `W1` or `MN1` bar before rendering.
- **Normalization (`normalize`)**: Supports `None` (default; preserves raw prices including synthetic zero or negative values under `None` / `Candlestick`), `Index100` (first visible close = `100`), and `PercentChange` (first visible close = `0%`). `Index100` and `PercentChange` require at least `minBarsToRender` bars (default `MinBarsToRenderNormalized = 2`, range `2..60`) and a strictly positive initial close; otherwise returns `INSUFFICIENT_MARKET_DATA` (mapped from Core `INSUFFICIENT_BARS` / `INVALID_BASE_VALUE`). When `preset: "Sparkline"` is set and both `barCount` and `startDate` are omitted, `DefaultNormalizationBars` (`60`) bars are used.
- **Baseline Split (`baseline`)**: Splits `CloseLine` / `CloseArea` above and below a horizontal reference (`Off`, `Auto`, `FirstClose`, or `Value` with `|value| <= 1e15`), with configurable `aboveColor`, `belowColor`, `lineColor` (`#RRGGBB` or `#AARRGGBB` only, `A != 00`), `lineStyle` (`Solid`, `Dashed`, `Dotted`), `fillAlpha` (`0..255`), and `showLine`.
- **Standalone Indicator Mode (`seriesType: "None"`)**: Renders only the requested indicator without candlesticks. Overlay indicators scale via `yAxisScaleMode` (`IndicatorAuto` with `CompactVerticalPaddingPercent` padding, or `PriceRange`). If all values in the visible window are `null`, returns `INSUFFICIENT_MARKET_DATA` (mapped from Core `INDICATOR_ALL_NULL`).
- **Same-Axis Multi-Symbol Comparison (`comparisonSeries`)**: Opt-in array of `1..(1 + MaxComparisonTargets)` (`11`) entries `{symbol, chartType?}` requiring `style: "UserSettings"`, matching canonical `symbol` at index `0` without duplicate canonical tickers. Uses the union of member trading days on one normalized axis (`Index100` default or `PercentChange`; never synthesizes OHLC/volume or forward-fills gaps), supports time-domain chart types (`Candlestick`, `OHLCBar`, `HeikinAshi`, `Line`, `Area`, `Dot`, `Invisible`), and rejects non-time types (`INCOMPATIBLE_AXIS_KIND`) or zero comparable series (`NO_COMPARABLE_SERIES`).
- **Static Note (Split Adjustment & Reference Date Disclosure)**: Corporate-action split adjustment and split reference-date disclosure are intentionally out of scope because the underlying stored bar data layer does not hold split adjustment factors or reference-date metadata. Charts always render the stored bar values as-is, and no split-adjustment JSON or CLI parameters are exposed.

The result has an image block and, as text and `structuredContent`, the mapping that turns pixels back into numbers: `axes` (price range and pixel rows of the price panel), `panels` (the pixel rows and value range of every panel), `legend` (colour, pattern and width of every line), and `bars` (the pixel position of each drawn bar; the last bars only when there are more than the limit, the rest counted in `barsOmittedCount`; `includeBarCoordinates` false leaves the list out to save tokens). Do not read prices from the picture: take numbers from `bars` and from `sa_calculate_indicators`. Pixel coordinates: origin at the top left of the image, pixel-edge coordinates, the pixel that holds the point `(x, y)` is `(floor x, floor y)`. `overlays` are indicators drawn on the price panel (price-scale types: moving averages, bands) and `oscillators` each get a panel of their own; both use the item shape of `sa_calculate_indicators` (`id`, `type`, `parameters`, `priceSource`, `sourceIndicatorId`, ..., plus optional `color` and `seriesColors`), the type names come from `sa_get_capabilities`, and an indicator whose type belongs to the other list is `INVALID_ARGUMENT`. Not drawn (`INVALID_ARGUMENT`): indicators that look ahead (`ZigZag`, and any indicator that takes one as input; they are listed in `nonCausalSeries` of `sa_calculate_indicators`), indicators with their own `timeFrame` or a second symbol, and types the chart draws in a special way (volume profile, `GranvilleLaw`, market structure, Renko-like series). `ParabolicSAR` is drawn as dots and `Ichimoku` as its four causal lines (`TenkanSen`, `KijunSen`, `SenkouSpanA`, `SenkouSpanB`) with the Kumo cloud under them; `ChikouSpan` looks ahead and is left out (named in `notes`). At most 3 lines per indicator. Indicators are calculated over up to `lookbackBars` stored bars (default and maximum 10000) and only the last `barCount` bars are drawn, so a line matches `sa_calculate_indicators` for the same `lookbackBars`. `markers` use `{date, side}` (`Buy` or `Sell`); `date` must be the date of a drawn bar exactly (see `bars`). `includeHistogram` true also draws the histogram series of an oscillator behind its lines. `includeSavedDrawings` true also draws saved horizontal lines, vertical lines, trend lines, rays and parallel channels on the price panel (hidden objects and layers are skipped; at most `MaxImageSavedDrawings` are drawn; with `endDate`, drawings with control points after `endDate` are excluded and counted in `savedDrawingsAfterEndDate`). A response over the size limit is `LIMIT_EXCEEDED`; nothing is cut. `allowUnregistered` true also accepts a symbol that is not in the ticker list but has stored daily bars.

**Reserved user setting**: `exportExtension.defaultNormalizationBars` is deprecated/reserved and ignored. Its serialized name and existing value validation remain unchanged; it is not migrated, removed or activated. Use `AiIntegration:DefaultNormalizationBars` for the active Sparkline default or explicit per-call `barCount`. Each settings-source instance logs one fixed warning when it first parses a persisted non-null value (including values reset by validation). Missing/null and programmatic updates do not trigger it. The diagnostic contains no saved value/path and uses the existing log/stderr sink only, never stdout, response `warnings` or CLI summary JSON; loading remains read-only.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbol` | `string` | Yes | - | Ticker symbol; '.' and '-' are interchangeable (7203.T and 7203-T are the same). |
| `timeFrame` | `string` | Yes | enum: `["M1","M5","M15","M30","H1","H4","D1","W1","MN1"]` | Time frame of the bars. Supported: D1, W1, MN1. |
| `startDate` | `string` | No | - | First bar date (`yyyy-MM-dd`, inclusive). Mutually exclusive with `barCount`. |
| `endDate` | `string` | No | - | Date (`yyyy-MM-dd`) of the last bar to draw (inclusive). Default: the latest stored bar. |
| `completeBarsOnly` | `boolean` | No | default: `false` | Drop a partial trailing `W1`/`MN1` bar before rendering. |
| `barCount` | `integer` | No | default: `200`, min: `1`, max: `500` | Bars to draw up to `endDate` (mutually exclusive with `startDate`). Defaults to `60` (`DefaultNormalizationBars`) when `preset: "Sparkline"` and both `barCount` and `startDate` are omitted. |
| `width` | `integer` | No | default: `1200`, min: `64`, max: `1920` | Image width in pixels (compact min `64`, non-compact min `320`). Mutually exclusive with `height` when `aspectRatioPer100` is specified. |
| `height` | `integer` | No | default: `800`, min: `20`, max: `1200` | Image height in pixels (compact min `20`, non-compact min `240`). Mutually exclusive with `width` when `aspectRatioPer100` is specified. |
| `aspectRatioPer100` | `number` | No | min: `10`, max: `1000` | Aspect ratio `R` such that `width : height = 100 : R` (e.g., `50` for 2:1, `56.25` for 16:9). Requires exactly one of `width` or `height` as anchor; rejects derived dimensions outside server bounds without clamping. |
| `background` | `string` | No | No schema `enum`; runtime grammar is enforced by `ChartBackgroundSpec.TryParse` | Background colour: `White` (`#FFFFFF`, default), `LightGray` (`#F5F5F5`), `Transparent` (`UserSettings` only), or strict opaque hex `#RRGGBB` (`UserSettings` only). `White`/`LightGray` are mutually exclusive with `themeMode`; `Transparent` and `#RRGGBB` allow `themeMode`. |
| `style` | `string` | No | enum: `["AiRecognitionV1","UserSettings"]` | Chart style. Default `AiRecognitionV1`. |
| `themeMode` | `string` | No | enum: `["Current","Dark","Light"]` | Theme for `UserSettings` (exclusive with `White`/`LightGray` `background`; allowed with `Transparent` and `#RRGGBB`; invalid on `AiRecognitionV1`). Default `Current`. |
| `includeHeader` | `boolean` | No | - | Draw header band (`UserSettings` default `true`, `Sparkline` default `false`; `true` is invalid on `AiRecognitionV1`). |
| `includeVolume` | `boolean` | No | - | Draw the volume panel under the price panel. Default `true` (`false` for `Sparkline` or `seriesType: "None"`). |
| `overlayVolumeMA` | `boolean` | No | default: `false` | When `true`, routes `VolumeMA` oscillator items into the volume panel (keeping `[0, max visible volume]` scale and clipping out-of-range lines with a note) instead of creating separate panels. Requires `includeVolume: true`, Candlestick without comparison/`Sparkline`/`chartType`, and plain raw-volume `VolumeMA` inputs. |
| `includeHistogram` | `boolean` | No | default: `false` | Also draw the histogram series of each oscillator (for example the MACD histogram) as bars from zero behind its lines. |
| `includeSavedDrawings` | `boolean` | No | default: `false` | Also draw the user's saved horizontal lines, vertical lines, trend lines, rays and parallel channels on the price panel. |
| `includeBarCoordinates` | `boolean` | No | default: `true` (`false` under `--compact-defaults`) | Include per-bar pixel coordinate entries in `bars` array; `false` saves tokens. |
| `preset` | `string` | No | enum: `["Sparkline"]` | Compact layout preset (`UserSettings` only; sets compact chrome defaults). |
| `seriesType` | `string` | No | enum: `["Candlestick","CloseLine","CloseArea","None"]` | Primary series type. Default `Candlestick` (`CloseLine` under `Sparkline`). `None` renders standalone indicator(s) only. |
| `normalize` | `string` | No | enum: `["None","Index100","PercentChange"]` | Series normalization mode. Default `None`. |
| `minBarsToRender` | `integer` | No | default: `2`, min: `2`, max: `60` | Minimum bars required to render a normalized series before raising `INSUFFICIENT_MARKET_DATA`. |
| `baseline` | `object` | No | - | Horizontal baseline split options (`mode`: `Off`/`Auto`/`FirstClose`/`Value`, `value`, `aboveColor`, `belowColor`, `lineColor`, `lineStyle`: `Solid`/`Dashed`/`Dotted`, `fillAlpha`: `0..255`, `showLine`). |
| `minimal` | `object` | No | - | Chrome visibility and outer padding options (`includePriceAxis`, `includeTimeAxis`, `includeLegend`, `includeGrid`, `paddingPx`: `0..128`). |
| `yAxisScaleMode` | `string` | No | enum: `["IndicatorAuto","PriceRange"]` | Y-axis scaling mode for standalone overlay indicators (`seriesType: "None"`). Default `IndicatorAuto`. |
| `compactVerticalPaddingPercent` | `number` | No | min: `0`, max: `20` | Vertical padding percentage above and below non-flat compact chart series ranges (default `CompactVerticalPaddingPercent = 5.0`). |
| `lookbackBars` | `integer` | No | default: `10000`, min: `1`, max: `10000` | Stored bars loaded up to `endDate` for indicator/drawing calculations. Default and max `10000`. |
| `overlays` | `array` | No | max: `5` | Indicators drawn on the price panel (price-scale types, for example SMA, EMA, BB). Supports optional `color` and `seriesColors` for `UserSettings`. |
| `oscillators` | `array` | No | max: `2` | Indicators that get a panel each (for example RSI, MACD). Supports optional `color` and `seriesColors` for `UserSettings`. |
| `markers` | `array` | No | max: `50` | Buy/sell markers on drawn bars. |
| `allowUnregistered` | `boolean` | No | default: `false` | Also accept a symbol that is not in the ticker list but has stored daily bars (named in warnings). |
| `comparisonSeries` | `array` | No | minItems: `1`, maxItems: `11` (`UserSettings` only) | Ordered same-axis normalized comparison series `{symbol, chartType?}` (`comparisonSeries[0].symbol` must match canonical `symbol`). |

## Example Call

```json
{
  "symbol": "7203-T",
  "timeFrame": "D1",
  "barCount": 120,
  "overlays": [
    {
      "id": "sma25",
      "type": "SMA",
      "parameters": {
        "Period": 25
      }
    }
  ],
  "oscillators": [
    {
      "id": "rsi14",
      "type": "RSI",
      "parameters": {
        "Period": 14
      }
    }
  ]
}
```

## Common Errors

- `DATA_UNAVAILABLE`: Required workspace, portfolio, notes, model, drawing, or user chart appearance settings file is unavailable.
- `INSUFFICIENT_MARKET_DATA`: Not enough stored bars, fewer than `minBarsToRender` normalized bars (`INSUFFICIENT_BARS`), zero normalization base close (`INVALID_BASE_VALUE`), or all indicator values are `null` in the visible window (`INDICATOR_ALL_NULL`).
- `INCOMPATIBLE_AXIS_KIND`: Selected `chartType` (or `comparisonSeries[i].chartType`) uses a non-time axis (`Index` or `XY`) incompatible with same-axis comparison.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid color hex, invalid date range (`startDate` with `barCount` or `startDate > endDate`), unsupported `AiRecognitionV1` extension, or mutually exclusive arguments.
- `INVALID_INDICATOR_PARAMETER`: Indicator parameter name is unknown or value is outside allowed bounds.
- `LIMIT_EXCEEDED`: Requested count, window, dimensions, symbol list, or estimated response tokens exceeded server bounds.
- `NO_COMPARABLE_SERIES`: Multi-symbol comparison produced no series with a positive prior-observation close basis on or before the comparison anchor date.

## Response Evidence Fields

Each successful response also includes additive metadata describing what was actually rendered:

- `priceAdjustment`: `{"split":"unknown","dividend":"unknown"}` (never inferred heuristically from prices; allowed states: `adjusted` | `unadjusted` | `unknown`).
- `derivedFrom` (binary synthetic symbols only; omitted for literal tickers): `{expression, operator, leftSymbol, rightSymbol, alignmentMode: "StrictInnerJoin", adoptedTimelineSymbol?, leftLatestDate?, rightLatestDate?}` with leg latest dates bounded by inclusive `endDate`.
- `renderConditions`: `{background, seriesType, preset?, normalize, themeMode}` describing the rendered background (`#RRGGBB` or `Transparent`), series type, optional `Sparkline` preset, normalization mode, and resolved theme polarity (`Fixed`, `Light`, `Dark`).

## Extended discovery notes

- `/inputSchema/properties/seriesType/description`: Primary series type.
- `/inputSchema/properties/normalize/description`: Series normalization.
- `/inputSchema/properties/yAxisScaleMode/description`: Standalone indicator Y-axis: IndicatorAuto or PriceRange.
- `/inputSchema/properties/minimal/description`: Chrome visibility and outer padding options.

Direct `tools/list` summarizes the baseline and overlay parents and externalizes these 33 nested input annotations (`baseline`, `minimal`, `overlays`, `oscillators`) alongside the additional top-level descriptions listed below. Types, validation keywords and examples remain on the wire. For the complete current registered schema, use `sa_search_tools` with the exact tool name and `includeSchema: true` in progressive mode. This reference is also available via `resources/read` at `stockanalyzer://docs/tools/sa_render_chart_image`.

- `/inputSchema/properties/baseline/properties/mode/description`: Baseline mode: Off, Auto, FirstClose, or Value.
- `/inputSchema/properties/baseline/properties/value/description`: Explicit baseline value when mode is Value (|value| <= 1e15).
- `/inputSchema/properties/baseline/properties/aboveColor/description`: Hex color for values >= baseline.
- `/inputSchema/properties/baseline/properties/belowColor/description`: Hex color for values < baseline.
- `/inputSchema/properties/baseline/properties/lineColor/description`: Hex color for the horizontal baseline guide.
- `/inputSchema/properties/baseline/properties/lineStyle/description`: Baseline guide style: Solid, Dashed, Dotted.
- `/inputSchema/properties/baseline/properties/fillAlpha/description`: CloseArea fill alpha (0..255).
- `/inputSchema/properties/baseline/properties/showLine/description`: Draw the horizontal baseline guide line. Default true.
- `/inputSchema/properties/minimal/properties/includePriceAxis/description`: Draw right price axis labels.
- `/inputSchema/properties/minimal/properties/includeTimeAxis/description`: Draw bottom time axis labels.
- `/inputSchema/properties/minimal/properties/includeLegend/description`: Draw legend entries.
- `/inputSchema/properties/minimal/properties/includeGrid/description`: Draw background grid lines.
- `/inputSchema/properties/minimal/properties/paddingPx/description`: Outer margin padding in pixels (0..128).
- `/inputSchema/properties/overlays/items/properties/id/description`: Unique id for legend and panel.
- `/inputSchema/properties/overlays/items/properties/type/description`: Indicator type from sa_get_capabilities.
- `/inputSchema/properties/overlays/items/properties/parameters/description`: Parameter map by name, e.g. {"Period":25}.
- `/inputSchema/properties/overlays/items/properties/priceSource/description`: Input price field (default: indicator default).
- `/inputSchema/properties/overlays/items/properties/sourceIndicatorId/description`: Source indicator id for chaining.
- `/inputSchema/properties/overlays/items/properties/sourceOutputSeriesName/description`: Source indicator output series name.
- `/inputSchema/properties/overlays/items/properties/dynamicPeriodIndicatorId/description`: Adaptive period source indicator id.
- `/inputSchema/properties/overlays/items/properties/dynamicPeriodOutputSeriesName/description`: Adaptive period output series name.
- `/inputSchema/properties/overlays/items/properties/color/description`: Hex color (#RRGGBB or #AARRGGBB).
- `/inputSchema/properties/overlays/items/properties/seriesColors/description`: Series-to-hex color map.
- `/inputSchema/properties/oscillators/items/properties/id/description`: Unique id for legend and panel.
- `/inputSchema/properties/oscillators/items/properties/type/description`: Indicator type from sa_get_capabilities.
- `/inputSchema/properties/oscillators/items/properties/parameters/description`: Parameter map by name, e.g. {"Period":25}.
- `/inputSchema/properties/oscillators/items/properties/priceSource/description`: Input price field (default: indicator default).
- `/inputSchema/properties/oscillators/items/properties/sourceIndicatorId/description`: Source indicator id for chaining.
- `/inputSchema/properties/oscillators/items/properties/sourceOutputSeriesName/description`: Source indicator output series name.
- `/inputSchema/properties/oscillators/items/properties/dynamicPeriodIndicatorId/description`: Adaptive period source indicator id.
- `/inputSchema/properties/oscillators/items/properties/dynamicPeriodOutputSeriesName/description`: Adaptive period output series name.
- `/inputSchema/properties/oscillators/items/properties/color/description`: Hex color (#RRGGBB or #AARRGGBB).
- `/inputSchema/properties/oscillators/items/properties/seriesColors/description`: Series-to-hex color map.
- `/inputSchema/properties/aspectRatioPer100/description`: Aspect ratio R: Width 100 : Height R.
- `/inputSchema/properties/background/description`: Background: White, LightGray, Transparent, or #RRGGBB (UserSettings).
- `/inputSchema/properties/style/description`: Chart style. Default AiRecognitionV1.
- `/inputSchema/properties/themeMode/description`: Theme for UserSettings. Default Current.
- `/inputSchema/properties/includeHeader/description`: Draw header band (UserSettings default true).
- `/inputSchema/properties/includeVolume/description`: Draw volume panel. Default true (false for Sparkline/None).
- `/inputSchema/properties/preset/description`: Layout preset (Sparkline; UserSettings only).
- `/inputSchema/properties/minBarsToRender/description`: Minimum bars for normalized series.
- `/inputSchema/properties/compactVerticalPaddingPercent/description`: Compact vertical padding percent.
- `/inputSchema/properties/horizontalLines/description`: Optional horizontal price guide lines on the price panel.
- `/inputSchema/properties/bars/description`: Optional inline OHLCV bars to render without reading stored market data.

Other extended explanations and examples:

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- `/inputSchema/properties/symbol/description`: Ticker symbol ('.' and '-' interchangeable).
- `/inputSchema/properties/timeFrame/description`: Bar timeframe: D1, W1, MN1.
- Legacy guidance for seriesType: Primary series: Candlestick, CloseLine, CloseArea, None.
- Legacy guidance for normalize: Normalization: None, Index100, PercentChange.
- `/inputSchema/properties/overlays/items/properties/color/description`: Optional hex color (#RRGGBB or #AARRGGBB).
- `/inputSchema/properties/overlays/items/properties/seriesColors/description`: Optional series-to-hex color map.
- `/inputSchema/properties/oscillators/items/properties/color/description`: Optional hex color (#RRGGBB or #AARRGGBB).
- `/inputSchema/properties/oscillators/items/properties/seriesColors/description`: Optional series-to-hex color map.
- `/inputSchema/properties/comparisonSeries/description`: Same-axis normalized comparison series (`UserSettings` only; ordered, primary at index `0`).

## Typed chart result (UserSettings)

An explicit `chartType` selects the typed image contract. It cannot be combined with `seriesType`. Omitting `chartType` or passing null retains the legacy contract. Supply `parameters` only with a typed request.

`axisKind` reports Time, Index, or XY. `sourceBarCount` counts causal bars supplied to conversion; `barCountDrawn` counts source bars in the requested draw window, not generated elements. `elementCount` counts the full admitted converted output and `visibleStart` / `visibleCount` describe the displayed slice. `sourceMap` is in visible element order and reports the input index/date, original range when supplied by the converter, Kagi column or Reverse Watch domain values where relevant, and pixel coordinates when requested. For Renko and Kagi the original range values are the existing kernel's range representation.

Kagi can place multiple segments in one column. Reverse Watch uses volume (or the effective logarithmic-volume value) horizontally and price vertically. Neither reports an equal bar spacing or a first-bar center formula. Consult `sourceMap` and the XY domain bounds instead. The reported pixel positions are snapped to two decimal places.

## Comparing member styles, indicators and user drawings

The comparison legend lists visible members with data first. The image draws only the consecutive whole entries that fit the price panel, without wrapping or shrinking labels. The ordinary eight-entry limit may be exceeded for member entries. The response keeps the full `legend`; `legendEntriesInImage` is the number drawn, including zero if disabled or the first entry does not fit.

In `comparisonSeries` (style `UserSettings`), each item accepts optional `color` (`#RRGGBB`; otherwise the ordered theme palette) and `visible` (boolean, default true). Hiding a member does not change other members' dates or bases. This flag differs from chart type `Invisible`.

Each overlay or oscillator can specify a string `targetSymbol`. Omission selects the primary. An explicit target must be a canonical comparison member that is visible and not omitted. Indicators use that member's actual OHLCV, not carried-forward values. Price levels and differences use that member's basis; invariant quantities are unchanged. An overflowing output is omitted with a warning; other outputs remain eligible.

For saved drawings, both `includeSavedDrawings: true` and a single top-level `savedDrawingsTargetSymbol` are required in comparison mode. Select one eligible canonical member. Only its visible user-saved horizontal/vertical lines, trend lines, rays and parallel channels in the requested timeframe are eligible. Missing observation dates are not snapped. Omit both fields to load nothing. A target with false/omitted inclusion, a target in single-symbol mode, or comparison inclusion without a target is rejected.
