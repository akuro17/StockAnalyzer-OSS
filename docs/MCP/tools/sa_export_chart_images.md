# `sa_export_chart_images`

- **Mode**: Write (`--enable-chart-export`)

## Contract & Constraints

Renders and writes a batch of PNG chart images and a JSON manifest under the canonical chart exports directory (`Data/Exports/Charts`, or an optional relative `exportSubdir` inside it) via `IChartExportWriteGateway`. Requires the opt-in `--enable-chart-export` startup flag; never offered by default and never touches market data, portfolios, or notes.

- **Target Selection**: Provide exactly one of `symbols` (array of up to `MaxChartExportSymbols`, default `50`, or up to `MaxCompactChartExportImages`, default `1500`, in compact mode) or `groupId` (saved ticker group Guid, up to `MaxChartExportGroupMembers`, default `2000`, members). When `groupId` is used, members are sorted in ascending ordinal order and sliced with `offset` (default `0`, min `0`) and `limit` (default `MaxChartExportSymbols`, min `1`, max `max(MaxChartExportSymbols, MaxCompactChartExportImages)`); passing `offset` or `limit` with `symbols` is `INVALID_ARGUMENT`. If `offset` is at or beyond the group size, the call succeeds with `requested: 0` and `manifestWritten: false`.
- **Batch Limits & Parallelism**: Standard mode allows at most `MaxChartExportSymbols` (default `50`) symbols and `MaxChartExportImages` (default `50`) images; compact mode (`preset: "Sparkline"` or `width * height <= CompactChartMaxPixels`, default `32768`) allows up to `MaxCompactChartExportImages` (default `1500`) images. Every call is bounded by `MaxBatchTotalPixels` (default `115,200,000` total pixels across all planned PNGs), a 64 MiB per-image native buffer guard (`width * height * 4 <= 67,108,864`), and `MaxManifestBytes` (default `4,194,304` bytes for reading/writing manifest files); exceeding any bound raises `LIMIT_EXCEEDED`. Worker concurrency is bounded by `MaxChartExportParallelism` (default `4`) and host memory budget.
- **Styles & Rendering Extensions**: Supports `UserSettings` (default) and `AiRecognitionV1`. Under `UserSettings`, the read-only appearance snapshot is loaded once per batch (`0` times for `AiRecognitionV1`). Supports `startDate` (mutually exclusive with `barCount`), `completeBarsOnly`, `background: "Transparent"` (`UserSettings` only), `preset: "Sparkline"` (`UserSettings` only), `seriesType` (`Candlestick`, `CloseLine`, `CloseArea`, `None`), `normalize` (`None`, `Index100`, `PercentChange`), `minBarsToRender`, `baseline`, `minimal`, `yAxisScaleMode`, and `compactVerticalPaddingPercent` with the same validation rules as `sa_render_chart_image`.
- **Standalone Indicator Export (`exportIndicatorsSeparately`)**: When `true`, each configured overlay and oscillator is exported as its own standalone PNG in addition to (or without, when `seriesType: "None"`) the primary chart, with collision-safe filenames. All-null indicators in the visible window are recorded as per-item failures (`INSUFFICIENT_MARKET_DATA`, mapped from Core `INDICATOR_ALL_NULL`) without aborting the batch.
- **Incremental Skip (`skipUnchanged`) & Write/Manifest Safety**: When `skipUnchanged` is `true`, `manifestMode: "Merge"` is required and `overwrite: true` is mutually exclusive (`INVALID_ARGUMENT` otherwise). The tool reads the existing `manifest.json` (up to `MaxManifestBytes`) and compares each target's `styleHash`, output path, `requestedBarCount`, and latest stored daily bar date; unchanged PNG targets on disk are skipped without re-rendering (targets with indicators skip the disk write after indicator calculation/rendering; targets with `includeSavedDrawings: true` are never skipped because external drawing file edits are not tracked in the manifest; legacy manifest entries without `styleHash` always re-render to upgrade). When `overwrite` is `false` (default) and `skipUnchanged` is `false`, existing PNG targets are prechecked and skipped (`FILE_ALREADY_EXISTS`) without rendering. `fileNameSuffix` appends an optional sanitized suffix (max 32 chars) to generated filenames. `manifestMode` defaults to `Unique` (collision-safe unique manifest file) or `Merge` (merges entries into `manifest.json`; corrupt or oversized existing manifest raises `DATA_UNAVAILABLE`). On cancellation or fatal I/O failure, an aborted manifest is best-effort written and reported via `aborted: true`. Host filesystem paths are never exposed in responses or failure messages. Up to 20 failure samples are returned in `failures` (`failuresTruncated: true` when more occurred).
- **Static Note (Split Adjustment & Reference Date Disclosure)**: Corporate-action split adjustment and split reference-date disclosure are intentionally out of scope because the underlying stored bar data layer does not hold split adjustment factors or reference-date metadata. Exported charts always reflect stored bar values as-is, and no split-adjustment JSON or CLI parameters are exposed.

**Reserved user setting**: `exportExtension.defaultNormalizationBars` is deprecated/reserved and ignored. Its serialized name and existing value validation remain unchanged; it is not migrated, removed or activated. Use `AiIntegration:DefaultNormalizationBars` for the active Sparkline default or explicit per-call `barCount`. Each settings-source instance logs one fixed warning when it first parses a persisted non-null value (including values reset by validation). Missing/null and programmatic updates do not trigger it. The diagnostic contains no saved value/path and uses the existing log/stderr sink only, never stdout, response `warnings` or CLI summary JSON; loading remains read-only.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | No | minItems: `1`, max: `1500` (`50` non-compact) | Ticker symbols to export (mutually exclusive with `groupId`). |
| `groupId` | `string` | No | - | Saved ticker group Guid to export (mutually exclusive with `symbols`). |
| `offset` | `integer` | No | default: `0`, min: `0` | Zero-based offset into sorted `groupId` members (invalid with `symbols`). |
| `limit` | `integer` | No | default: `50`, min: `1`, max: `1500` | Maximum `groupId` members to export (invalid with `symbols`). |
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
| `background` | `string` | No | enum: `["White","LightGray","Transparent"]` | Background colour (`White`, `LightGray`, or `Transparent` under `UserSettings`); `White`/`LightGray` are mutually exclusive with `themeMode` under `UserSettings`. |
| `themeMode` | `string` | No | enum: `["Current","Dark","Light"]`, default: `Current` | Theme for `UserSettings` (exclusive with `White`/`LightGray` `background`; invalid on `AiRecognitionV1`). |
| `includeHeader` | `boolean` | No | - | Draw header band (`UserSettings` default `true`, `Sparkline` default `false`; `true` is invalid on `AiRecognitionV1`). |
| `includeVolume` | `boolean` | No | default: `true` (`false` for `Sparkline`/`None`) | Draw the volume panel under the price panel. |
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
- `INSUFFICIENT_MARKET_DATA`: Per-item failure when bars are below `minBarsToRender` (`INSUFFICIENT_BARS`), initial normalization close is zero (`INVALID_BASE_VALUE`), or a standalone indicator is all-null in the visible window (`INDICATOR_ALL_NULL`).
- `INVALID_ARGUMENT`: Both or neither of `symbols`/`groupId` provided, `offset`/`limit` used with `symbols`, `startDate` with `barCount`, invalid `exportSubdir` or `fileNameSuffix`, invalid color hex (runtime color arguments accept `#RRGGBB` / `#AARRGGBB` only; `#RGB`, CSS named colors, and fully transparent `A=00` are rejected), undrawable special-chart indicators (`VolumeProfile`, `GranvilleLaw`, market structure, Renko-like series) or non-causal indicators, invalid style/theme/header/preset combination, or layout too small.
- `INVALID_INDICATOR_PARAMETER`: Indicator parameter name is unknown or value is outside allowed bounds.
- `LIMIT_EXCEEDED`: Requested symbols, group member count (`MaxChartExportGroupMembers`), image count (`MaxChartExportImages` / `MaxCompactChartExportImages`), total batch pixels (`MaxBatchTotalPixels`), manifest size (`MaxManifestBytes`), image dimensions, or indicator counts exceeded server bounds.
- `UNSUPPORTED_TIMEFRAME`: An entry in `timeFrames` is not `D1`, `W1`, or `MN1`.
