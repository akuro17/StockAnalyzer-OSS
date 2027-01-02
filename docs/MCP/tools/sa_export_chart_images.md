# `sa_export_chart_images`

- **Mode**: Write (`--enable-chart-export`)

## Contract & Constraints

Renders and writes a batch of PNG chart images and a JSON manifest under the canonical chart exports directory (`Data/Exports/Charts`, or an optional relative `exportSubdir` inside it) via `IChartExportWriteGateway`. Requires the opt-in `--enable-chart-export` startup flag; never offered by default and never touches market data, portfolios, or notes.

- **Target Selection**: Provide exactly one of `symbols` (array of up to `MaxChartExportSymbols`, default `50`, or up to `MaxCompactChartExportImages`, default `1500`, in compact mode), `groupId` (saved ticker group Guid, up to `MaxChartExportGroupMembers`, default `2000`, members), or `comparisonSeries` (`1..11` ordered same-axis comparison items `{symbol, chartType?}` requiring `style: "UserSettings"`, defaulting `normalize` to `Index100`, rejecting `offset`/`limit`/`exportIndicatorsSeparately: true`/`skipUnchanged: true`/`includeSavedDrawings: true`/top-level `chartType`/`seriesType`, and emitting fixed-length filenames `{PrimarySymbol}_cmp_{Hash8}_{TimeFrame}.png`). When `groupId` is used, members are sorted in ascending ordinal order and sliced with `offset` (default `0`, min `0`) and `limit` (defaults to `MaxChartExportSymbols`, or `max(MaxChartExportSymbols, MaxCompactChartExportImages)` in compact mode; min `1`, max `max(MaxChartExportSymbols, MaxCompactChartExportImages)`); passing `offset` or `limit` with `symbols` or `comparisonSeries` is `INVALID_ARGUMENT`. If `offset` is at or beyond the group size, the call succeeds with `requested: 0` and `manifestWritten: false`.
- **Batch Limits & Parallelism**: Standard mode allows at most `MaxChartExportSymbols` (default `50`) symbols and `MaxChartExportImages` (default `50`) images; compact mode (`preset: "Sparkline"` or `width * height <= CompactChartMaxPixels`, default `32768`) allows up to `MaxCompactChartExportImages` (default `1500`) images. Every call is bounded by `MaxBatchTotalPixels` (default `115,200,000` total pixels across all planned PNGs), a 64 MiB per-image native buffer guard (`width * height * 4 <= 67,108,864`), and `MaxManifestBytes` (default `4,194,304` bytes for reading/writing manifest files); exceeding any bound raises `LIMIT_EXCEEDED`. Worker concurrency is bounded by `MaxChartExportParallelism` (default `4`) and host memory budget.
- **Styles & Rendering Extensions**: Supports `UserSettings` (default) and `AiRecognitionV1`. Under `UserSettings`, the read-only appearance snapshot is loaded once per batch (`0` times for `AiRecognitionV1`). Supports `startDate` (mutually exclusive with `barCount`), `completeBarsOnly`, `background: "Transparent"` or opaque `#RRGGBB` (`UserSettings` only), `preset: "Sparkline"` (`UserSettings` only), `seriesType` (`Candlestick`, `CloseLine`, `CloseArea`, `None`), `normalize` (`None`, `Index100`, `PercentChange`), `minBarsToRender`, `baseline`, `minimal`, `yAxisScaleMode`, and `compactVerticalPaddingPercent` with the same validation rules as `sa_render_chart_image`.
- **Standalone Indicator Export (`exportIndicatorsSeparately`)**: When `true`, each configured overlay and oscillator is exported as its own standalone PNG in addition to (or without, when `seriesType: "None"`) the primary chart, with collision-safe filenames. All-null indicators in the visible window are recorded as per-item failures (`INSUFFICIENT_MARKET_DATA`, mapped from Core `INDICATOR_ALL_NULL`) without aborting the batch.
- **Incremental Skip (`skipUnchanged`) & Write/Manifest Safety**: When `skipUnchanged` is `true`, `manifestMode: "Merge"` is required and `overwrite: true` is mutually exclusive (`INVALID_ARGUMENT` otherwise). The tool reads the existing `manifest.json` (up to `MaxManifestBytes` = `4,194,304` bytes) and compares each target's `styleHash`, output path, `requestedBarCount`, and latest stored daily bar date; unchanged PNG targets on disk are skipped without re-rendering and keep their prior `manifest.json` record verbatim without backfilling missing fields (targets with indicators skip the disk write after indicator calculation/rendering; targets with `includeSavedDrawings: true` are never skipped because external drawing file edits are not tracked in the manifest; legacy manifest entries without `styleHash` always re-render to upgrade). When `overwrite` is `false` (default) and `skipUnchanged` is `false`, existing PNG targets are prechecked and skipped (`FILE_ALREADY_EXISTS`) without rendering or attaching `renderConditions`. Manifest `schemaVersion` remains `1`: succeeded writes record `priceAdjustment` (`unknown`/`unknown`), optional `derivedFrom` (binary synthetics only), and `renderConditions` (`background`, `seriesType`, `preset?`, `normalize`, `themeMode`); failed/skipped entries never carry `renderConditions`, and `missingReason` (`constituent_unreadable` > `constituent_missing` > `quality_threshold_rejected` > `strict_alignment_empty` > `as_of_no_bars` > `insufficient_requested_bars`) is recorded only for independently measured data/bar insufficiency (never for cancellation, I/O errors, `INDICATOR_ALL_NULL`, or `INVALID_BASE_VALUE`). `fileNameSuffix` appends an optional sanitized suffix (max 32 chars) to generated filenames. `manifestMode` defaults to `Unique` (collision-safe unique manifest file) or `Merge` (merges entries into `manifest.json`; corrupt or oversized existing manifest raises `DATA_UNAVAILABLE`). On cancellation or fatal I/O failure, an aborted manifest is best-effort written and reported via `aborted: true`. Host filesystem paths are never exposed in responses or failure messages. Up to 20 failure samples are returned in `failures` (`failuresTruncated: true` when more occurred).
- **Partial and aborted batches**: A quarantined symbol fails only the outstanding images in its symbol/timeframe or indivisible comparison unit (`QuarantinedInvalidOhlc`); it does not cancel other units. An existing-file skip does not attest data freshness. For affected runs, `requested = succeeded + skipped + failed + unprocessedCount`; an abort can have zero outstanding images. `unprocessedTargets` is ordered by zero-based `unitIndex`, then `targetOrdinal`, and identifies the canonical `relativeKey`, `symbol`, `timeFrame` and nullable standalone `indicatorId`. When the reply would exceed the effective budget the whole array is omitted and `unprocessedTargetsTruncated: true` is set. A final envelope too small even for counts can still produce the normal limit error.
- **Replay evidence**: Only a successfully committed, affected v1 manifest has `lastRunExceptions`: one row per failed or unprocessed image, in the same order, with the identity above, `status` and `reasonCode` (null for unprocessed). A merge replaces the entire array; a clean or all-skipped commit omits it. Capture each run before starting another merge. Historical entries and an old writer are not proof of the current run. No retry or replacement image is generated. An inaccessible or over-cap manifest is not a replay source; never use a previous file as current evidence.
- **Finalization errors**: A failed ordinary manifest write remains an MCP error (CLI: nonzero). If the workers reached terminal accounting, the error can include `batchEvidence` with counts, `manifestWritten: false`, `manifestEvidenceMissing: true`, and in-memory `lastRunExceptions` or `lastRunExceptionsTruncated: true`. CLI retains its error on stderr and writes chart-specific evidence JSON on stdout. A failed best-effort aborted write remains an aborted batch result with no manifest key and the same bounded `batchEvidence` contract: all failed and outstanding rows in plan order, or explicit `lastRunExceptionsTruncated: true`. If the final response cannot carry both copies of outstanding rows, `unprocessedTargets` is omitted first, with its truncation flag; complete `batchEvidence` is retained when it fits. A transport loss or a budget too small even for the evidence summary can prevent recovery.
- **Static Note (Split Adjustment & Reference Date Disclosure)**: Corporate-action split adjustment and split reference-date disclosure are intentionally out of scope because the underlying stored bar data layer does not hold split adjustment factors or reference-date metadata. Exported charts always reflect stored bar values as-is, and no split-adjustment JSON or CLI parameters are exposed.

**Reserved user setting**: `exportExtension.defaultNormalizationBars` is deprecated/reserved and ignored. Its serialized name and existing value validation remain unchanged; it is not migrated, removed or activated. Use `AiIntegration:DefaultNormalizationBars` for the active Sparkline default or explicit per-call `barCount`. Each settings-source instance logs one fixed warning when it first parses a persisted non-null value (including values reset by validation). Missing/null and programmatic updates do not trigger it. The diagnostic contains no saved value/path and uses the existing log/stderr sink only, never stdout, response `warnings` or CLI summary JSON; loading remains read-only.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | No | minItems: `1`, max: `1500` (`50` non-compact) | Ticker symbols to export (mutually exclusive with `groupId`). |
| `groupId` | `string` | No | - | Saved ticker group Guid to export (mutually exclusive with `symbols`). |
| `offset` | `integer` | No | default: `0`, min: `0` | Zero-based offset into sorted `groupId` members (invalid with `symbols`). |
| `limit` | `integer` | No | Minimum `1`, schema maximum `max(MaxChartExportSymbols, MaxCompactChartExportImages)`; no schema `default` | Maximum `groupId` members to export (invalid with `symbols`). Omission uses `MaxChartExportSymbols` in standard mode or `max(MaxChartExportSymbols, MaxCompactChartExportImages)` in compact mode, which also bound explicit values in the respective modes. |
| `timeFrames` | `array` | No | minItems: `1`, default: `["D1"]` | Time frames to export for each symbol (`D1`, `W1`, `MN1`). |
| `startDate` | `string` | No | - | First bar date (`yyyy-MM-dd`, inclusive). Mutually exclusive with `barCount`. |
| `endDate` | `string` | No | - | Date (`yyyy-MM-dd`) of the last bar to draw (inclusive). Default: latest stored bar. |
| `completeBarsOnly` | `boolean` | No | default: `false` | Drop a partial trailing `W1`/`MN1` bar before rendering. |
| `barCount` | `integer` | No | default: `200`, min: `1`, max: `500` | Bars to draw up to `endDate` (mutually exclusive with `startDate`). Defaults to `60` (`DefaultNormalizationBars`) when `preset: "Sparkline"` and both `barCount` and `startDate` are omitted. |
| `lookbackBars` | `integer` | No | default: `10000`, min: `1`, max: `10000` | Stored bars loaded up to `endDate` for indicator/drawing calculations. |
| `width` | `integer` | No | default: `1200`, min: `64`, max: `1920` | Image width in pixels (compact min `64`, non-compact min `320`). Mutually exclusive with `height` when `aspectRatioPer100` is specified. |
| `height` | `integer` | No | default: `800`, min: `20`, max: `1200` | Image height in pixels (compact min `20`, non-compact min `240`). Mutually exclusive with `width` when `aspectRatioPer100` is specified. |
| `aspectRatioPer100` | `number` | No | min: `10`, max: `1000` | Aspect ratio `R` such that `width : height = 100 : R` (e.g., `50` for 2:1, `56.25` for 16:9). Requires exactly one of `width` or `height` as anchor; rejects derived dimensions outside server bounds without clamping. |
| `style` | `string` | No | enum: `["UserSettings","AiRecognitionV1"]`, default: `UserSettings` | Chart rendering style. |
| `background` | `string` | No | No schema `enum`; runtime grammar is enforced by `ChartBackgroundSpec.TryParse` | Background colour (`White`, `LightGray`, `Transparent`, or strict opaque `#RRGGBB` under `UserSettings`); `White`/`LightGray` are mutually exclusive with `themeMode` under `UserSettings`, whereas `Transparent` and `#RRGGBB` allow `themeMode`. |
| `themeMode` | `string` | No | enum: `["Current","Dark","Light"]`, default: `Current` | Theme for `UserSettings` (exclusive with `White`/`LightGray` `background`; allowed with `Transparent` and `#RRGGBB`; invalid on `AiRecognitionV1`). |
| `includeHeader` | `boolean` | No | - | Draw header band (`UserSettings` default `true`, `Sparkline` default `false`; `true` is invalid on `AiRecognitionV1`). |
| `includeVolume` | `boolean` | No | default: `true` (`false` for `Sparkline`/`None`) | Draw the volume panel under the price panel. |
| `overlayVolumeMA` | `boolean` | No | default: `false` | When `true`, routes `VolumeMA` oscillator items into the volume panel instead of creating separate panels (requires `includeVolume: true`, Candlestick without comparison/`Sparkline`/`chartType`/`exportIndicatorsSeparately`, and plain raw-volume `VolumeMA` inputs). |
| `includeHistogram` | `boolean` | No | default: `false` | Also draw oscillator histogram series as bars from zero behind lines. |
| `includeSavedDrawings` | `boolean` | No | default: `false` | Also draw saved drawings on the price panel. |
| `preset` | `string` | No | enum: `["Sparkline"]` | Compact layout preset (`UserSettings` only). |
| `seriesType` | `string` | No | enum: `["Candlestick","CloseLine","CloseArea","None"]` | Primary series type. Default `Candlestick` (`CloseLine` under `Sparkline`). |
| `normalize` | `string` | No | enum: `["None","Index100","PercentChange"]` | Series normalization mode. Default `None`. |
| `minBarsToRender` | `integer` | No | default: `2`, min: `2`, max: `60` | Minimum bars required for normalized series before recording `INSUFFICIENT_MARKET_DATA`. |
| `baseline` | `object` | No | - | Horizontal baseline split options (`mode`, `value`, `aboveColor`, `belowColor`, `lineColor`, `lineStyle`, `fillAlpha`, `showLine`). |
| `minimal` | `object` | No | - | Chrome visibility and outer padding options (`includePriceAxis`, `includeTimeAxis`, `includeLegend`, `includeGrid`, `paddingPx`). |
| `yAxisScaleMode` | `string` | No | enum: `["IndicatorAuto","PriceRange"]` | Standalone overlay indicator Y-axis scaling mode. |
| `compactVerticalPaddingPercent` | `number` | No | min: `0`, max: `20` | Vertical padding percentage above and below non-flat compact chart series ranges (default `5.0`). |
| `overlays` | `array` | No | max: `5` | Price-scale overlay indicators (same shape as `sa_render_chart_image`, including optional `color` and `seriesColors` as `#RRGGBB` / `#AARRGGBB` hex only, with `A != 00`). |
| `oscillators` | `array` | No | max: `2` | Oscillator panel indicators (same shape as `sa_render_chart_image`). |
| `exportSubdir` | `string` | No | - | Optional relative subdirectory below the chart exports root (no `..` or absolute paths). |
| `overwrite` | `boolean` | No | default: `false` | Overwrite existing PNG files when `true`; skip existing files when `false`. |
| `skipUnchanged` | `boolean` | No | default: `false` | Skip re-rendering unchanged PNG targets when manifest `styleHash` and latest stored daily date match. Requires `manifestMode: "Merge"` and is mutually exclusive with `overwrite: true`. |
| `exportIndicatorsSeparately` | `boolean` | No | default: `false` | Export each configured indicator as an individual standalone PNG file. |
| `fileNameSuffix` | `string` | No | max: `32` sanitized chars | Optional suffix appended to exported PNG filenames. |
| `manifestMode` | `string` | No | enum: `["Unique","Merge"]`, default: `Unique` | Manifest write mode (`Unique` or `Merge`). |
| `allowUnregistered` | `boolean` | No | default: `false` | Also accept unregistered symbols that have stored daily bars. |
| `comparisonSeries` | `array` | No | minItems: `1`, maxItems: `11` (`UserSettings` only) | Ordered same-axis normalized comparison series `{symbol, chartType?}` (mutually exclusive with `symbols` and `groupId`). |

## Example Call

```json
{
  "symbols": [
    "7203-T"
  ],
  "timeFrames": [
    "D1"
  ],
  "barCount": 120,
  "style": "UserSettings",
  "manifestMode": "Merge",
  "skipUnchanged": true
}
```

## Common Errors

- `DATA_UNAVAILABLE`: User chart appearance settings file is unreadable, drawing file is unreadable, or an existing `manifest.json` is corrupt or exceeds `MaxManifestBytes` in `Merge`/`skipUnchanged` mode.
- `GROUP_NOT_FOUND`: Specified `groupId` does not exist in the saved workspace.
- `INCOMPATIBLE_AXIS_KIND`: A `chartType` in `comparisonSeries` uses a non-time axis (`Index` or `XY`) incompatible with same-axis comparison.
- `INSUFFICIENT_MARKET_DATA`: Per-item failure when bars are below `minBarsToRender` (`INSUFFICIENT_BARS`), initial normalization close is zero (`INVALID_BASE_VALUE`), or a standalone indicator is all-null in the visible window (`INDICATOR_ALL_NULL`).
- `INVALID_ARGUMENT`: Zero or multiple of `symbols`/`groupId`/`comparisonSeries` provided, `offset`/`limit` used outside `groupId`, `skipUnchanged`/`exportIndicatorsSeparately`/`includeSavedDrawings`/top-level `chartType` or `seriesType` used with `comparisonSeries`, `startDate` with `barCount`, invalid `exportSubdir` or `fileNameSuffix`, invalid color hex (runtime color arguments accept `#RRGGBB` / `#AARRGGBB` only; `#RGB`, CSS named colors, and fully transparent `A=00` are rejected), undrawable special-chart indicators (`VolumeProfile`, `GranvilleLaw`, market structure, Renko-like series) or non-causal indicators, invalid style/theme/header/preset combination, or layout too small.
- `INVALID_INDICATOR_PARAMETER`: Indicator parameter name is unknown or value is outside allowed bounds.
- `LIMIT_EXCEEDED`: Requested symbols, group member count (`MaxChartExportGroupMembers`), image count (`MaxChartExportImages` / `MaxCompactChartExportImages`), total batch pixels (`MaxBatchTotalPixels`), manifest size (`MaxManifestBytes`), image dimensions, or indicator counts exceeded server bounds.
- `NO_COMPARABLE_SERIES`: Multi-symbol comparison produced no series with a valid positive prior-observation basis on or before the comparison anchor date.
- `UNSUPPORTED_TIMEFRAME`: An entry in `timeFrames` is not `D1`, `W1`, or `MN1`.

## Extended discovery notes

- `/inputSchema/properties/seriesType/description`: Primary series type.
- `/inputSchema/properties/normalize/description`: Series normalization.
- `/inputSchema/properties/yAxisScaleMode/description`: Indicator Y-axis: IndicatorAuto or PriceRange.
- `/inputSchema/properties/minimal/description`: Chrome/padding options.

Direct `tools/list` summarizes the baseline and overlay parents and externalizes these 33 nested input annotations (`baseline`, `minimal`, `overlays`, `oscillators`) alongside the additional top-level descriptions listed below. Types, validation keywords and examples remain on the wire. For the complete current registered schema, use `sa_search_tools` with the exact tool name and `includeSchema: true` in progressive mode. This reference is also available via `resources/read` at `stockanalyzer://docs/tools/sa_export_chart_images`.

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
- `/inputSchema/properties/aspectRatioPer100/description`: Aspect ratio R (W 100 : H R).
- `/inputSchema/properties/style/description`: Chart style. Default UserSettings.
- `/inputSchema/properties/background/description`: Background color (UserSettings).
- `/inputSchema/properties/themeMode/description`: UserSettings theme.
- `/inputSchema/properties/includeHeader/description`: Draw header (UserSettings default true).
- `/inputSchema/properties/includeVolume/description`: Draw volume.
- `/inputSchema/properties/includeHistogram/description`: Draw histogram.
- `/inputSchema/properties/includeSavedDrawings/description`: Draw saved drawings.
- `/inputSchema/properties/preset/description`: Layout preset (Sparkline; UserSettings).
- `/inputSchema/properties/minBarsToRender/description`: Min bars when normalized.
- `/inputSchema/properties/compactVerticalPaddingPercent/description`: Compact padding %.
- `/inputSchema/properties/exportSubdir/description`: Export subdir.
- `/inputSchema/properties/overwrite/description`: Overwrite existing PNGs.
- `/inputSchema/properties/skipUnchanged/description`: Skip unchanged PNGs.
- `/inputSchema/properties/exportIndicatorsSeparately/description`: Export standalone indicator PNGs.
- `/inputSchema/properties/fileNameSuffix/description`: Filename suffix (max 32 chars).
- `/inputSchema/properties/manifestMode/description`: Manifest: Unique (default) or Merge.
- `/inputSchema/properties/allowUnregistered/description`: Allow unregistered symbols.
- `/inputSchema/properties/horizontalLines/description`: Optional horizontal price guide lines on the price panel.

Other extended explanations and examples:

The compact catalog keeps operational constraints on the wire. Longer descriptions and default-profile examples are retained below. The exact runtime schema, including custom limits, remains authoritative.

- Legacy guidance for seriesType: Primary series: Candlestick, CloseLine, CloseArea, None.
- Legacy guidance for normalize: Normalization: None, Index100, PercentChange.
- `/inputSchema/properties/overlays/items/properties/color/description`: Optional hex color (#RRGGBB or #AARRGGBB).
- `/inputSchema/properties/overlays/items/properties/seriesColors/description`: Optional series-to-hex color map.
- `/inputSchema/properties/oscillators/items/properties/color/description`: Optional hex color (#RRGGBB or #AARRGGBB).
- `/inputSchema/properties/oscillators/items/properties/seriesColors/description`: Optional series-to-hex color map.

## Typed chart batch result (UserSettings)

An explicit `chartType` and its applicable `parameters` use the same typed chart and axes as `sa_render_chart_image`; `seriesType` remains exclusive. The batch reply adds `renderedCharts` only on this path. Each record is tied to a newly written file by `relativeKey`, symbol and timeframe, and reports its `axisKind`, causal source and actual element counts, visible slice, effective parameters and source-to-pixel mapping. This reply data does not change persisted manifest v1. Skipped existing images and failed images do not receive metadata from the new request. The reply mappings are checked against the existing response budget before the affected image is published.

## Comparing member styles, indicators and user drawings

Comparison exports use the same single-column legend as `sa_render_chart_image`: visible members with data come first and only consecutive whole entries that fit the price panel are drawn. Member entries may exceed the ordinary eight-entry limit; if none fit or the legend is disabled, the image has no legend. The batch response format does not change.

In `comparisonSeries` (style `UserSettings`), each item accepts optional `color` (`#RRGGBB`; otherwise the ordered theme palette) and `visible` (boolean, default true). Hiding a member does not change other members' dates or bases. This flag differs from chart type `Invisible`.

Each overlay or oscillator can specify a string `targetSymbol`. Omission selects the primary. An explicit target must be a canonical comparison member that is visible and not omitted. Indicators use that member's actual OHLCV, not carried-forward values. Price levels and differences use that member's basis; invariant quantities are unchanged. An overflowing output is omitted with a warning; other outputs remain eligible.

For saved drawings, both `includeSavedDrawings: true` and a single top-level `savedDrawingsTargetSymbol` are required in comparison mode. Select one eligible canonical member. Only its visible user-saved horizontal/vertical lines, trend lines, rays and parallel channels in the requested timeframe are eligible. Missing observation dates are not snapped. Omit both fields to load nothing. A target with false/omitted inclusion, a target in single-symbol mode, or comparison inclusion without a target is rejected.
