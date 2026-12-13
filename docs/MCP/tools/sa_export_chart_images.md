# `sa_export_chart_images`

- **Mode**: Write (`--enable-chart-export`)

## Contract & Constraints

Renders and writes a batch of PNG chart images and a JSON manifest under the canonical chart exports directory (`Data/Exports/Charts`, or an optional relative `exportSubdir` inside it) via `IChartExportWriteGateway`. Requires the opt-in `--enable-chart-export` startup flag; never offered by default and never touches market data, portfolios, or notes.

- **Target Selection**: Provide exactly one of `symbols` (array of up to `MaxChartExportSymbols`, default 50) or `groupId` (saved ticker group Guid). When `groupId` is used, members are sorted in ascending ordinal order and sliced with `offset` (default `0`, min `0`) and `limit` (default `MaxChartExportSymbols`, min `1`, max `MaxChartExportSymbols`); passing `offset` or `limit` with `symbols` is `INVALID_ARGUMENT`. If `offset` is at or beyond the group size, the call succeeds with `requested: 0` and `manifestWritten: false`.
- **Batch Limits**: At most `MaxChartExportSymbols` (default 50) symbols, at most `MaxChartExportImages` (default 50) images (`symbols * timeFrames`), and at most `115,200,000` total pixels (`imageCount * width * height`) per call; exceeding any bound raises `LIMIT_EXCEEDED`. Each individual image is also bounded by a 64 MiB native buffer guard (`width * height * 4 <= 67,108,864`).
- **Styles**: Supports `UserSettings` (default) and `AiRecognitionV1`. Under `UserSettings`, the read-only appearance snapshot is loaded once per batch (`0` times for `AiRecognitionV1`). `themeMode` (`Current`, `Dark`, or `Light`) is mutually exclusive with `background` under `UserSettings`, and `themeMode` or `includeHeader: true` is `INVALID_ARGUMENT` under `AiRecognitionV1`.
- **Write & Manifest Safety**: When `overwrite` is `false` (default), existing PNG targets are prechecked and skipped (`FILE_ALREADY_EXISTS`) without rendering. `manifestMode` defaults to `Unique` (collision-safe unique manifest file) or `Merge` (merges entries into `manifest.json`; corrupt existing manifest raises `DATA_UNAVAILABLE`). On cancellation or fatal I/O failure, an aborted manifest is best-effort written and reported via `aborted: true`. Host filesystem paths are never exposed in responses or failure messages. Up to 20 failure samples are returned in `failures` (`failuresTruncated: true` when more occurred).

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `symbols` | `array` | No | minItems: `1`, max: `50` | Ticker symbols to export (mutually exclusive with `groupId`). |
| `groupId` | `string` | No | - | Saved ticker group Guid to export (mutually exclusive with `symbols`). |
| `offset` | `integer` | No | default: `0`, min: `0` | Zero-based offset into sorted `groupId` members (invalid with `symbols`). |
| `limit` | `integer` | No | default: `50`, min: `1`, max: `50` | Maximum `groupId` members to export (invalid with `symbols`). |
| `timeFrames` | `array` | No | minItems: `1`, default: `["D1"]` | Time frames to export for each symbol (`D1`, `W1`, `MN1`). |
| `barCount` | `integer` | No | default: `200`, min: `1`, max: `500` | Bars to draw up to `endDate`. |
| `lookbackBars` | `integer` | No | default: `10000`, min: `1`, max: `10000` | Stored bars loaded up to `endDate` for indicator/drawing calculations. |
| `width` | `integer` | No | default: `1200`, min: `320`, max: `1920` | Image width in pixels. Mutually exclusive with `height` when `aspectRatioPer100` is specified. |
| `height` | `integer` | No | default: `800`, min: `240`, max: `1200` | Image height in pixels. Mutually exclusive with `width` when `aspectRatioPer100` is specified. |
| `aspectRatioPer100` | `number` | No | min: `10`, max: `1000` | Aspect ratio `R` such that `width : height = 100 : R` (e.g., `50` for 2:1, `56.25` for 16:9). Requires exactly one of `width` or `height` as anchor; rejects derived dimensions outside server bounds without clamping. |
| `style` | `string` | No | enum: `["UserSettings","AiRecognitionV1"]`, default: `UserSettings` | Chart rendering style. |
| `background` | `string` | No | enum: `["White","LightGray"]` | Background colour (`White` or `LightGray`); mutually exclusive with `themeMode` under `UserSettings`. |
| `themeMode` | `string` | No | enum: `["Current","Dark","Light"]`, default: `Current` | Theme for `UserSettings` (exclusive with `background`; invalid on `AiRecognitionV1`). |
| `includeHeader` | `boolean` | No | - | Draw header band (`UserSettings` default `true`; `true` is invalid on `AiRecognitionV1`). |
| `includeVolume` | `boolean` | No | default: `true` | Draw the volume panel under the price panel. |
| `includeHistogram` | `boolean` | No | default: `false` | Also draw oscillator histogram series as bars from zero behind lines. |
| `includeSavedDrawings` | `boolean` | No | default: `false` | Also draw saved drawings on the price panel. |
| `endDate` | `string` | No | - | Date (`yyyy-MM-dd`) of the last bar to draw (inclusive). Default: latest stored bar. |
| `overlays` | `array` | No | max: `5` | Price-scale overlay indicators (same shape as `sa_render_chart_image`, including optional `color` and `seriesColors`). |
| `oscillators` | `array` | No | max: `2` | Oscillator panel indicators (same shape as `sa_render_chart_image`). |
| `exportSubdir` | `string` | No | - | Optional relative subdirectory below the chart exports root (no `..` or absolute paths). |
| `overwrite` | `boolean` | No | default: `false` | Overwrite existing PNG files when `true`; skip existing files when `false`. |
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
  "style": "UserSettings"
}
```

## Common Errors

- `DATA_UNAVAILABLE`: User chart appearance settings file is unreadable, drawing file is unreadable, or an existing `manifest.json` is corrupt in `Merge` mode.
- `GROUP_NOT_FOUND`: Specified `groupId` does not exist in the saved workspace.
- `INVALID_ARGUMENT`: Both or neither of `symbols`/`groupId` provided, `offset`/`limit` used with `symbols`, invalid `exportSubdir`, invalid color hex, invalid style/theme/header combination, or layout too small.
- `INVALID_INDICATOR_PARAMETER`: Indicator parameter name is unknown or value is outside allowed bounds.
- `LIMIT_EXCEEDED`: Requested symbols, image count, total batch pixels (`115,200,000`), image dimensions, or indicator counts exceeded server bounds.
- `UNSUPPORTED_TIMEFRAME`: An entry in `timeFrames` is not `D1`, `W1`, or `MN1`.
