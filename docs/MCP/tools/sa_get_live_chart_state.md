# `sa_get_live_chart_state`

- **Mode**: Read-Only (`--enable-live-chart-control`)

## Contract & Constraints

Queries a running `StockAnalyzer.Avalonia` GUI over the current-user Named Pipe IPC Bridge (`StockAnalyzer.Avalonia.LiveChart.v1.<userHash8>.<dataHash8>`). Offered only when `--enable-live-chart-control` is supplied; without it, this tool is absent from `tools/list`, `tools/call` answers `-32602`, and no pipe connection is attempted.

- **Double Opt-In (`DEC-IPC-02 = A`)**: Requires both the MCP flag `--enable-live-chart-control` and the GUI setting **`McpServer.EnableLiveChartControl`** (`Settings > McpServer > Enable Live Chart Control`, default `false`).
- **Session-Volatile `targetInstanceId` / `InstanceId`**: `InstanceId` changes on application restart or tab recreation. Always re-query `listChartTargets` after restart or tab recreation. Omit `targetInstanceId` to target the Main Chart.
- **No Disk Reads**: `StockAnalyzer.McpServer` does not read `user_mcpserver_settings.json` to guess GUI state. An absent pipe always returns `APP_NOT_RUNNING` with guidance to start `StockAnalyzer.Avalonia` and enable `McpServer.EnableLiveChartControl`. `LIVE_CONTROL_DISABLED` is returned only by a listening GUI host during the transient shutdown window after toggling the setting off.
- **Auto-Save Lock Visibility**: When `LayoutStateStore.AutoSaveLock != None`, `snapshot.autoSaveEnabled` is `false` and `snapshot.warnings` contains `"AUTO_SAVE_LOCKED: Workspace auto-save is locked; live changes will not persist across restarts."`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `operation` | `string` | No | enum: `["getLiveState","listChartTargets"]`, default: `"getLiveState"` | Read operation to execute. |
| `targetInstanceId` | `string` | No | Non-empty GUID | Session-volatile target chart instance identifier. Omit to target the Main Chart. Re-query `listChartTargets` after app restart or tab recreation. |

## Example Call

```json
{
  "operation": "listChartTargets"
}
```

## Common Errors

- `APP_NOT_RUNNING`: No listening pipe host found. Hint directs you to start `StockAnalyzer.Avalonia` and enable `Settings > McpServer > Enable Live Chart Control (McpServer.EnableLiveChartControl)`.
- `LIVE_CONTROL_DISABLED`: Transient shutdown error emitted only while a listening GUI host is turning live control off.
- `TARGET_NOT_FOUND`: Unknown or disposed `targetInstanceId` (re-query `listChartTargets`).
- `INVALID_ARGUMENT`: Malformed or empty GUID (`Guid.Empty`) or unknown `operation`.
- `TIMEOUT`: Host did not respond within `RequestTimeoutMs` (5000 ms).
