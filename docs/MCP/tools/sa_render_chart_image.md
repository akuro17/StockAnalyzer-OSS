# `sa_render_chart_image`

- **Mode**: Read-Only

## Contract & Constraints

Renders the stored bars of one symbol as a PNG chart: candles, an optional volume panel, overlay indicator lines on the price panel, up to 2 oscillator panels, buy/sell markers, and optional saved drawings. Supports two styles via `style`:

- `AiRecognitionV1` (default): fixed high-contrast style for AI image reading (user chart colours and appearance settings are never read; text is ASCII-only; response JSON keys and PNG pixels are unchanged). Explicit `themeMode` or `includeHeader: true` is `INVALID_ARGUMENT` (`color` and `seriesColors` are validated for syntax and ignored under `AiRecognitionV1`). Up pixel colour `#D32F2F`, down `#1565C0`, open equal to close `#808080` (also in `colors`).
- `UserSettings`: read-only rendering using the user's saved chart appearance (`user_chart_settings.json`, `user_theme.json`, and `user_indicator_defaults.json`, never creating or mutating files). Supports `themeMode` (`Current`, `Dark`, or `Light`; mutually exclusive with `background`), optional top header band (`includeHeader`, default `true`), and per-indicator `color` (`#RRGGBB` or `#AARRGGBB`) and `seriesColors` overrides (at most 32 entries per indicator; fully transparent colors are rejected). Emits verification fields (`style`, `styleHash`, `resolvedFontFamily`, `dataAsOf`, `appliedIndicators`, `drawnObjectCount`), syncs `background` (`dark` or `light`) and `colors` to the resolved palette, and merges appearance/rendering warnings into `warnings`. `resolvedFontFamily` reports the configured `ChartImageFontFamily` or `system-default` when unset. `styleHash` is a 64-character lowercase SHA-256 digest of logical style settings (excluding physical OS font names).

The result has an image block and, as text and `structuredContent`, the mapping that turns pixels back into numbers: `axes` (price range and pixel rows of the price panel), `panels` (the pixel rows and value range of every panel), `legend` (colour, pattern and width of every line), and `bars` (the pixel position of each drawn bar; the last bars only when there are more than the limit, the rest counted in `barsOmittedCount`; `includeBarCoordinates` false leaves the list out to save tokens). Do not read prices from the picture: take numbers from `bars` and from `sa_calculate_indicators`. Pixel coordinates: origin at the top left of the image, pixel-edge coordinates, the pixel that holds the point `(x, y)` is `(floor x, floor y)`. `overlays` are indicators drawn on the price panel (price-scale types: moving averages, bands) and `oscillators` each get a panel of their own; both use the item shape of `sa_calculate_indicators` (`id`, `type`, `parameters`, `priceSource`, `sourceIndicatorId`, ..., plus optional `color` and `seriesColors`), the type names come from `sa_get_capabilities`, and an indicator whose type belongs to the other list is `INVALID_ARGUMENT`. Not drawn (`INVALID_ARGUMENT`): indicators that look ahead (`ZigZag`, and any indicator that takes one as input; they are listed in `nonCausalSeries` of `sa_calculate_indicators`), indicators with their own `timeFrame` or a second symbol, and types the chart draws in a special way (volume profile, `GranvilleLaw`, market structure, Renko-like series). `ParabolicSAR` is drawn as dots and `Ichimoku` as its four causal lines (`TenkanSen`, `KijunSen`, `SenkouSpanA`, `SenkouSpanB`) with the Kumo cloud under them; `ChikouSpan` looks ahead and is left out (named in `notes`). At most 3 lines per indicator. Indicators are calculated over up to `lookbackBars` stored bars (default and maximum 10000) and only the last `barCount` bars are drawn, so a line matches `sa_calculate_indicators` for the same `lookbackBars`. `endDate` (`yyyy-MM-dd`, inclusive) ends the window at the last bar dated on or before it. `markers` use `{date, side}` (`Buy` or `Sell`); `date` must be the date of a drawn bar exactly (see `bars`). Each bar needs at least 4 pixels of plot width (width minus 84 pixels of margins) and the panels (plus optional header) need a minimum height: a request that does not fit is `INVALID_ARGUMENT`. `includeHistogram` true also draws the histogram series of an oscillator behind its lines. `includeSavedDrawings` true also draws saved horizontal lines, vertical lines, trend lines, rays and parallel channels on the price panel (hidden objects and layers are skipped; at most `MaxImageSavedDrawings` are drawn; with `endDate`, drawings with control points after `endDate` are excluded and counted in `savedDrawingsAfterEndDate`). A response over the size limit is `LIMIT_EXCEEDED`; nothing is cut. `allowUnregistered` true also accepts a symbol that is not in the ticker list but has stored daily bars.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbol` | `string` | Yes | - | Ticker symbol; '.' and '-' are interchangeable (7203.T and 7203-T are the same). |
| `timeFrame` | `string` | Yes | enum: `["M1","M5","M15","M30","H1","H4","D1","W1","MN1"]` | Time frame of the bars. Supported: D1, W1, MN1. |
| `endDate` | `string` | No | - | Date (yyyy-MM-dd) of the last bar to draw (inclusive). Default: the latest stored bar. |
| `barCount` | `integer` | No | default: `200`, min: `1`, max: `500` | Bars to draw (the latest ones up to endDate). At most 500; fewer when the width is small. |
| `width` | `integer` | No | default: `1200`, min: `320`, max: `1920` | Image width in pixels. Mutually exclusive with `height` when `aspectRatioPer100` is specified. |
| `height` | `integer` | No | default: `800`, min: `240`, max: `1200` | Image height in pixels. Mutually exclusive with `width` when `aspectRatioPer100` is specified. |
| `aspectRatioPer100` | `number` | No | min: `10`, max: `1000` | Aspect ratio `R` such that `width : height = 100 : R` (e.g., `50` for 2:1, `56.25` for 16:9). Requires exactly one of `width` or `height` as anchor; rejects derived dimensions outside server bounds without clamping. |
| `background` | `string` | No | enum: `["White","LightGray"]` | Background colour: White (#FFFFFF, default) or LightGray (#F5F5F5). Mutually exclusive with `themeMode` under `UserSettings`. |
| `style` | `string` | No | enum: `["AiRecognitionV1","UserSettings"]` | Chart style. Default `AiRecognitionV1`. |
| `themeMode` | `string` | No | enum: `["Current","Dark","Light"]` | Theme for `UserSettings` (mutually exclusive with `background`; invalid on `AiRecognitionV1`). Default `Current`. |
| `includeHeader` | `boolean` | No | - | Draw header band (`UserSettings` default `true`; `true` is invalid on `AiRecognitionV1`). |
| `includeVolume` | `boolean` | No | - | Draw the volume panel under the price panel. Default true. |
| `includeHistogram` | `boolean` | No | - | Also draw the histogram series of each oscillator (for example the MACD histogram) as bars from zero behind its lines. Default false. |
| `includeSavedDrawings` | `boolean` | No | - | Also draw the user's saved horizontal lines, vertical lines, trend lines, rays and parallel channels on the price panel (the drawings of the same daily, weekly or monthly chart). Default false. |
| `includeBarCoordinates` | `boolean` | No | - | Include per-bar pixel coordinate entries in bars array; false saves tokens. Default true. |
| `lookbackBars` | `integer` | No | default: `10000`, min: `1`, max: `10000` | Stored bars loaded up to endDate for indicator/drawing calculations. Default and max 10000. |
| `overlays` | `array` | No | - | Indicators drawn on the price panel (price-scale types, for example SMA, EMA, BB). Supports optional `color` and `seriesColors` for `UserSettings`. At most 5. |
| `oscillators` | `array` | No | - | Indicators that get a panel each (for example RSI, MACD). Supports optional `color` and `seriesColors` for `UserSettings`. At most 2. |
| `markers` | `array` | No | - | Buy/sell markers on drawn bars. At most 50. |
| `allowUnregistered` | `boolean` | No | - | Also accept a symbol that is not in the ticker list but has stored daily bars (named in warnings). Default false. |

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
- `INSUFFICIENT_MARKET_DATA`: Not enough stored bars or overlapping dates to compute the result.
- `INVALID_ARGUMENT`: Missing required argument, wrong type/shape, invalid color hex, invalid date range, or mutually exclusive arguments.
- `INVALID_INDICATOR_PARAMETER`: Indicator parameter name is unknown or value is outside allowed bounds.
- `LIMIT_EXCEEDED`: Requested count, window, symbol list, or estimated response tokens exceeded server bounds.
