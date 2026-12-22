# `sa_invoke_tool`

- **Mode**: Proxy Meta-Tool (`--progressive-discovery`)

## Contract & Constraints

Invokes a read-only active StockAnalyzer tool (`isReadOnly: true`) in one call when the exact tool name and arguments are known (or use `sa_search_tools` if unknown). The server validates the outer `{toolName, arguments, responseFormat, maxResponseTokens}` envelope first, rejects empty names or recursive proxy calls targeting `sa_invoke_tool`, `sa_invoke_action`, or `sa_search_tools`, resolves `toolName` strictly against the callable registry (`--enable-execution`, `--enable-discussion`, `--enable-notes-write`, `--enable-portfolio-write`, `--enable-chart-export`, and `--toolset` gates remain enforced), and rejects non-read-only targets (`isReadOnly: false`, directing callers to `sa_invoke_action`). Valid calls execute in a single turn using the target tool's exact concurrency lock, heavy timeout (`HeavyToolTimeoutSeconds`), PNG image response handling (`IMcpImageTool`), `CompactUsageHint`, `OutputSchema`, and `CommandLogObserver` identity. Optional per-call `responseFormat` (`"dual"` | `"text-only"`) overrides the startup `--response-format` for the call's envelope (omitting `structuredContent` when `"text-only"`, including on image token estimation and on errors after outer schema validation), and optional `maxResponseTokens` (`1024..serverMaxResponseTokens`) enforces a stricter per-call token ceiling without ever raising the server limit. Omitting `arguments` defaults to `{}`; passing `arguments: null` fails with `INVALID_ARGUMENT`. Once `toolName` resolves to a valid active read-only target, subsequent validation and execution outcomes are recorded under the target tool's name; failures before target resolution are recorded under `sa_invoke_tool`.

## Arguments (`inputSchema`)

| Argument | Type | Req | Constraints / Default | Description |
|---|---|---|---|---|
| `toolName` | `string` | Yes | non-empty active read-only tool name (`isReadOnly: true`, excluding meta-tools) | Read-only active tool name (use `sa_search_tools` if unknown). |
| `arguments` | `object` | No | JSON object (default `{}`) | Arguments conforming to the target tool's `inputSchema`. |
| `responseFormat` | `string` | No | enum: `dual, text-only` | Per-call envelope format override (`text-only` omits `structuredContent`; default: server setting). |
| `maxResponseTokens` | `integer` | No | `1024..2097152` (must be `<=` server `MaxResponseTokens`) | Stricter per-call response token cap (default: server `MaxResponseTokens`). |

## Example Call

```json
{
  "toolName": "sa_get_capabilities",
  "arguments": {
    "category": "Oscillator"
  }
}
```

## Common Errors

- `INVALID_ARGUMENT`: Empty, disabled, unknown, non-read-only (`isReadOnly: false`), or meta-tool `toolName`, non-object `arguments`, invalid `responseFormat`, `maxResponseTokens < 1024`, or inner schema validation failure (`arguments.<param>` with hint pointing to `sa_search_tools`).
- `LIMIT_EXCEEDED`: `maxResponseTokens` exceeds the server's configured `MaxResponseTokens`, or the response exceeds `MaxResponseBytes` / effective `maxResponseTokens`.
- Target tool domain errors (`SYMBOL_NOT_FOUND`, `LIMIT_EXCEEDED`, `EXECUTION_TIMEOUT`, `SERVER_BUSY`, etc.): returned verbatim from the target tool (with `param` prefixed by `arguments.` when non-null).
