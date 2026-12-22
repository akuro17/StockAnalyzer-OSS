# StockAnalyzer AI Agent Playbook

**Audience: AI Agents (Machine-Executable Entry Point)**

This section is the standalone entry point for AI agents operating StockAnalyzer on a user's behalf via **StockAnalyzer.McpServer** and **GUI Proxy Automation**. Human-oriented tutorials live under **Getting Started** and **User Guides**.

For a local stdio session, load the [Local AI quick reference](../MCP/README.md#local-ai-quick-reference) from the installed `docs/MCP/README.md` into the client's initial instructions. Known active tool names and valid arguments can then be invoked with a single proxy call and zero tool searches.

## 1. Core Architectural Boundary

`StockAnalyzer.McpServer` is **read-only and zero-mutation by default** (`zero_mutation`, `no_external_effects`).

- Default mode never modifies `Data/`, never launches Python or child processes, never opens network connections, and never accepts client-supplied file paths.
- Opt-in write and execution flags are strictly scoped:
  - `--enable-notes-write`: modifies only `Data/Notes/notes.db` (and `-wal`/`-shm`).
  - `--enable-portfolio-write`: modifies only `Data/Portfolios/*`, `Data/portfolio.lock`, and `Data/PortfolioBackups/*` (requires `Data/portfolio.protocol.json`).
  - `--enable-chart-export` / CLI `--export-charts`: writes PNGs and `manifest.json` only under `Data/Exports/Charts`.
  - `--enable-execution`: runs supervised/RL training jobs in an OS temporary directory (`EphemeralSandbox.Root`) under the current user's privileges, without OS/network sandboxing. Trained artifacts are discarded on exit; production model registration is never performed via MCP.
  - `--enable-discussion`: creates an in-memory multi-agent board only (optional command metadata log under `<OS temp>/StockAnalyzer/discussion`, off by default).
- **`--progressive-discovery` / `sa_invoke_action` boundary**: `sa_invoke_action` dispatches active opt-in MCP tools (`isReadOnly: false`) only. It **never** controls GUI windows, tabs, chart drawings, settings, ticker sync, or production model registration.

> Complete zero-touch execution from first launch to production therefore requires **explicit routing** between McpServer and GUI Proxy Automation. See the [MCP vs. GUI Execution Routing Matrix](routing-matrix.md).

## 2. Six-Phase Autonomous Execution Model

| Phase | Workflow Scope | McpServer Support | Primary Execution Route |
| :--- | :--- | :--- | :--- |
| 1. Initial Setup | Install app, Python/ONNX environment setup | None (`no_external_effects`) | `GUI_REQUIRED` (or external installer) |
| 2. Tickers & Data Sync | Register tickers, fetch/sync `Data/Daily` OHLCV | Read-only coverage check (`sa_get_symbol_coverage`) | `GUI_REQUIRED` (sync) + `MCP_DEFAULT` (verify) |
| 3. Workspace & Settings | Tabs, window layout, chart drawings, theme/settings, legacy template migration | Read-only workspace/drawings/settings only | `GUI_REQUIRED` |
| 4. Analysis & Research | Indicators, screening, backtest (Legacy), chart image render/export, pair trading, shared local data | 64 read-only domain tools across all profiles (2 listed meta-tools by default) + `--enable-chart-export` / `--export-charts` | `MCP_DEFAULT` / `CLI_HEADLESS` (Scatter & non-Legacy backtest: `GUI_REQUIRED`) |
| 5. Notes & Portfolio Writes | Ticker Notes CRUD/bulk, Portfolio ledger transactions CRUD | `--enable-notes-write` (8 tools), `--enable-portfolio-write` (4 tools) | `MCP_OPT_IN` (Notes pin/attach/reply/quote/restore/permanent delete: `GUI_REQUIRED`) |
| 6. ML / RL Training & Models | Preflight, explainability, attention, playback, sandboxed training vs. production registration | `--enable-execution` (9 tools, temp sandbox / RL smoke runs only) | `MCP_OPT_IN` (ephemeral/read) + `GUI_REQUIRED` (production training & registration) |

## 3. Agent Preflight Checklist

Before running analysis or write workflows:

1. **Check server capabilities & limits**: call `sa_get_capabilities` (and `sa_get_settings` if you need active limits/defaults).
2. **Verify data coverage**: call `sa_get_symbol_coverage` for target symbols. Confirm `invalidBarCount == 0`. Core and MCP never silently repair, clamp, or skip invalid OHLCV bars.
3. **Check legacy template status**: if a tool returns `TEMPLATE_MIGRATION_PENDING`, stop CLI/MCP execution for that template and migrate it in the StockAnalyzer GUI first.
4. **Portfolio write prerequisite**: before using `--enable-portfolio-write`, confirm `Data/portfolio.protocol.json` exists (created by running the StockAnalyzer application once or by the human-run `--init-portfolio` CLI command). The MCP server session never creates this marker.
5. **Notes write prerequisite**: `--enable-notes-write` enables the scoped tools for an existing compatible Notes database. `AiIntegration:NotesWrite:AllowModifyAppNotes` defaults to `false`, permitting creation of MCP-owned notes and their subsequent modification under existing revision and ownership rules. Set it to `true` in `Data/Config/user_mcpserver_settings.json` (or `appsettings.json`) only when modification of application-owned notes is authorized.
6. **Respect response & token budgets**: prefer `--progressive-discovery --response-format text-only --compact-defaults` for low initial prompt footprint. Use `sa_invoke_tool` for known active read-only targets and `sa_invoke_action` for known active non-read-only targets after confirming authorization for the concrete inputs and effects. Search with `sa_search_tools` only when the target name, activation, classification or arguments are unknown. Never automatically retry an action after failure or an ambiguous response; reconcile via an available read-only status or revision check. The domain preflight steps above still apply.

## 4. Opt-In CLI Flag Matrix

| Flag | Category | Effect | Data Mutation Scope |
| :--- | :--- | :--- | :--- |
| *(none)* | Default | Progressive stdio JSON-RPC, 2 listed meta-tools, 64 callable read-only domain tools across all profiles; dual responses, compact defaults off | None (`Data/` byte-identical) |
| `--toolset <list>` | Filter | Restricts read-only tools/prompts to profiles: `all`, `core`, `technical`, `technical-extended`, `screener`, `backtest`, `portfolio`, `ml`, `pair-trading` | None |
| `--response-format dual\|text-only` | Envelope | Controls `structuredContent` emission (`text-only` saves tokens) | None |
| `--compact-defaults` | Envelope | Applies compact/tabular defaults on allowlisted tools (`sa_evaluate_expressions` excluded) | None |
| `--progressive-discovery` | Discovery (default) | Exposes `sa_search_tools`, `sa_invoke_tool`, and `sa_invoke_action` when an active domain tool is non-read-only | Same as active flags |
| `--no-progressive-discovery` | Discovery opt-out | Lists active domain tools directly; selects `core,technical` when `--toolset` is omitted, or all profiles with `--toolset all` | Same as active flags |
| `--enable-notes-write` | Opt-In Write | Adds 8 note tools (`sa_get_note`, `sa_create_note`, `sa_update_note`, `sa_delete_note`, `sa_get_notes_status`, `sa_list_note_changes`, `sa_list_trashed_notes`, `sa_upsert_notes_bulk`) | `Data/Notes/notes.db` (`-wal`/`-shm`) |
| `--enable-portfolio-write` | Opt-In Write | Adds 4 portfolio transaction tools (`sa_get_portfolio_transaction`, `sa_add_portfolio_transaction`, `sa_update_portfolio_transaction`, `sa_delete_portfolio_transaction`) | `Data/Portfolios/*`, `Data/portfolio.lock`, `Data/PortfolioBackups/*` |
| `--enable-chart-export` | Opt-In Write | Adds `sa_export_chart_images` | `Data/Exports/Charts/*` |
| `--enable-execution` | Opt-In Sandbox | Adds 9 ML/RL execution tools (`sa_start_training`, `sa_get_training_status`, `sa_cancel_training`, `sa_list_training_jobs`, `sa_start_rl_training`, `sa_start_portfolio_rl_training`, `sa_run_onnx_prediction`, `sa_get_rl_playback`, `sa_get_model_attention`) | OS temp sandbox only |
| `--enable-discussion` | Opt-In Volatile | Adds 9 `sa_discussion_*` in-memory multi-agent board tools | None under `Data/` |
| `--export-charts ...` | Headless CLI | Non-MCP batch PNG chart export; mutually exclusive with MCP flags | `Data/Exports/Charts/*` |
| `--init-portfolio` | Human-Run CLI | Creates `Data/portfolio.protocol.json` once; must be sole argument | `Data/portfolio.protocol.json`, `Data/portfolio.lock` |

### Process Exit Codes

| Exit Code | Constant | Meaning |
| :---: | :--- | :--- |
| `0` | `ExitOk` | Normal exit, `--help`, `--version`, or `--init-portfolio` succeeded/already initialized |
| `1` | `ExitInitializationFailed` | `--init-portfolio` failed, or `--export-charts` partial failure/aborted |
| `2` | `ExitInvalidConfiguration` | Setting outside hard invariant bounds |
| `64` | `ExitInvalidUsage` | Invalid CLI syntax, conflicting flags, or unknown `--help <tool>` |
| `75` | `ExitDegradedRestart` | Detached timed-out/cancelled tool tasks triggered `DegradedDraining`; supervisor may restart |

## 5. Reference Links

- [MCP vs. GUI Execution Routing Matrix](routing-matrix.md)
- [AI-Only GUI Automation Reference](gui-automation.md)
- [MCP Server Command Reference](../MCP_SERVER_COMMAND_REFERENCE.md)
- [MCP Tool Reference Index](../MCP/README.md)
- [Adding Tickers & Sync (Human Guide)](../add-ticker-and-sync.md)
- [Training & Reinforcement Learning Guide](../TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE.md)
