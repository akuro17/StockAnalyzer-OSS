# `sa_control_live_chart`

- **Mode**: Write / Action (`--enable-live-chart-control`)

## Contract & Constraints

Applies live chart mutations (`setChartContext`, `applyIndicators`, `applyChartSpec`, `syncAiDrawingsOverlay`) to a running `StockAnalyzer.Avalonia` GUI over the current-user Named Pipe IPC Bridge. Offered only when `--enable-live-chart-control` is supplied; under `--progressive-discovery`, `IsReadOnly = false` activates `sa_invoke_action` automatically.

- **Double Opt-In (`DEC-IPC-02 = A`)**: Requires both `--enable-live-chart-control` and **`McpServer.EnableLiveChartControl`** (`default: false`).
- **Pre-Flight Validation**: Inputs (`targetInstanceId`, `symbol`, `timeFrame`, `chartType`, `priceScale`, `mode`, `indicators`, `spec`) are validated strictly via `ChartSpecValidator.Validate` before opening the pipe.
- **Session-Volatile `targetInstanceId`**: Re-query `sa_get_live_chart_state` (`operation: "listChartTargets"`) after app restart or tab recreation.
- **Indicator ID Re-Issuance**: `ChartViewModel.ApplyIndicators` clones indicators and assigns fresh `Id` values on each apply. Always read updated IDs from the returned `snapshot.spec.indicators`.
- **Fail-Closed Safety Guards (`DEC-IPC-01 = A`)**:
  - `ADOPTION_IN_PROGRESS`: AI drawing adoption is active.
  - `CONFLICT_UNSAVED_CHANGES`: Drawing document is stale relative to external changes.
  - `EDIT_IN_PROGRESS`: Interactive drawing edit transaction is open.
  - `SYNC_LOCKED_TAB`: Attempting to change `symbol` or `timeFrame` on a `"Chart"` tab with `IsSyncEnabled == true`.
  - `UNSUPPORTED_FOR_CHART_TYPE`: Applying indicators when `!ChartTypeCapabilitiesRegistry.Get(chartType).SupportsIndicators` (including `ReverseWatch`, `Renko`, `PointAndFigure`, `Kagi`, `ThreeLineBreak`, `RelativePerformance`).
- **User Drawings Isolation**: Never mutates `DrawingOwnerKind.User` or `Data/Drawings/`.
- **Absent Pipe Semantics (`DEC-IPC-05 = A`)**: Absent pipe always returns `APP_NOT_RUNNING` with guidance mentioning both launching `StockAnalyzer.Avalonia` and enabling `McpServer.EnableLiveChartControl`. `LIVE_CONTROL_DISABLED` is returned only during transient shutdown after a live toggle OFF.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `operation` | `string` | Yes | enum: `["setChartContext","applyIndicators","applyChartSpec","syncAiDrawingsOverlay"]` | Mutation operation to perform. |
| `targetInstanceId` | `string` | No | Non-empty GUID | Session-volatile target chart instance identifier. Omit for Main Chart. Re-query `listChartTargets` after app restart or tab recreation. |
| `symbol` | `string` | No | Valid symbol (`setChartContext`) | Ticker symbol to display. |
| `timeFrame` | `string` | No | enum: `["D1","W1","MN1"]` (`setChartContext`) | Chart time frame. |
| `chartType` | `string` | No | `ChartType` enum name (`setChartContext`) | Chart series type. |
| `priceScale` | `string` | No | `PriceScaleType` enum name (`setChartContext`) | Y-axis price scale mode. |
| `mode` | `string` | No | enum: `["replace","upsert","remove","toggle"]` (`applyIndicators`) | Indicator mutation mode. |
| `indicators` | `array` | No | Max 64 (`applyIndicators`) | Indicator entries (`replace` with `[]` clears all; non-`replace` rejects `[]`). |
| `spec` | `object` | No | Valid `ChartSpecV1` (`applyChartSpec`) | Declarative chart specification validated strictly before opening the pipe. |
| `allTabs` | `boolean` | No | default: `false` (`syncAiDrawingsOverlay`) | Refresh AI drawing overlays across all open chart surfaces. |

## Example Call

```json
{
  "operation": "setChartContext",
  "symbol": "MSFT",
  "timeFrame": "D1"
}
```

## Common Errors

- `APP_NOT_RUNNING`: No listening pipe host found.
- `LIVE_CONTROL_DISABLED`: Transient shutdown error when live control was just toggled off.
- `ADOPTION_IN_PROGRESS` / `CONFLICT_UNSAVED_CHANGES` / `EDIT_IN_PROGRESS`: Fail-closed safety guard rejected the mutation.
- `SYNC_LOCKED_TAB`: `symbol`/`timeFrame` change rejected on a synced `"Chart"` tab.
- `UNSUPPORTED_FOR_CHART_TYPE`: Indicators are unsupported for the target chart type (including `ReverseWatch`).
- `INVALID_ARGUMENT` / `LIMIT_EXCEEDED` / `TARGET_NOT_FOUND` / `TIMEOUT`.
