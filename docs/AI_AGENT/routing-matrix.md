# MCP vs. GUI Execution Routing Matrix

**Audience: AI Agents (Deterministic Routing Contract)**

Use this table to route every StockAnalyzer capability to the correct execution surface without guessing. Never attempt to invoke GUI operations through `sa_invoke_action` or default MCP tools.

In the default progressive mode, invoke an established active target through `sa_invoke_tool` when `isReadOnly: true`, or through `sa_invoke_action` when `isReadOnly: false` and the user has authorized the concrete action. Use `sa_search_tools` only when its name, availability, classification or arguments are unknown. See the [Local AI quick reference](../MCP/README.md#local-ai-quick-reference) for the direct-call and discovery contracts.

## Route Vocabulary

| Route | Meaning |
| :--- | :--- |
| `MCP_DEFAULT` | Available in default read-only `StockAnalyzer.McpServer` (`Data/` unchanged). |
| `MCP_OPT_IN` | Available only when the corresponding `--enable-*` flag is passed (strictly scoped mutation or temp sandbox). |
| `CLI_HEADLESS` | Executed via non-MCP command-line mode (exits without starting an MCP session). |
| `GUI_REQUIRED` | Intentionally excluded from MCP or not yet exposed; requires GUI Proxy Automation or human action. |
| `UNSUPPORTED_OR_BLOCKED` | Not implemented in either MCP or current contract, or intentionally omitted. |

## Routing Table

| Domain / Capability | Route | Required Flag or Surface | Mutates `Data/`? | Fallback / Notes |
| :--- | :--- | :--- | :---: | :--- |
| Initial install, Python & ONNX setup | `GUI_REQUIRED` | App UI (`Settings > Python`) / installer | Yes (env) | `no_external_effects` prohibits MCP from launching Python or downloading files. |
| Add tickers & fetch/sync historical OHLCV bars | `GUI_REQUIRED` | App UI (`Tickers` tab > Sync) | Yes (`Data/Daily`) | Verify post-sync with `sa_get_symbol_coverage` (`invalidBarCount == 0`). |
| Migrate legacy templates (`TEMPLATE_MIGRATION_PENDING`) | `GUI_REQUIRED` | App UI template migration | Yes (templates) | Required before CLI/MCP execution of legacy templates. |
| Workspace/layout save & load, tags, theme, chart settings | `GUI_REQUIRED` | App UI | Yes | Read saved workspace via `sa_get_active_workspace` and saved groups via `sa_list_ticker_groups`. |
| Chart drawing creation & editing on canvas | `GUI_REQUIRED` | App UI | Yes | Read saved drawings via `sa_get_chart_drawings`; compute virtual control-point values via `sa_calculate_drawing_values`. |
| Candles, ticker metadata, ticker list & groups | `MCP_DEFAULT` | `sa_get_candles`, `sa_get_ticker_metadata`, `sa_list_tickers`, `sa_list_ticker_groups` | No | Supports `allowUnregistered` on designated analysis tools for stored-bar symbols. |
| Symbol bar coverage & invalid-bar diagnostics | `MCP_DEFAULT` | `sa_get_symbol_coverage` | No | Returns `invalidBarCount` and `firstInvalidBarDate` without modifying bars. |
| Technical indicators (D1/W1/MN1, batch, multi-frame, derived, summary) | `MCP_DEFAULT` | `sa_calculate_indicators`, `sa_calculate_indicators_batch`, `sa_get_capabilities` | No | Supports `endDate` (point-in-time) and `completeBarsOnly`. |
| Screener (conditions, trees, templates, D1/W1/MN1, per-side frames, `asOfDate`, ranking) | `MCP_DEFAULT` | `sa_run_screener`, `sa_filter_tickers`, `sa_list_templates`, `sa_list_result_handles` | No | Cross-ticker conditions on daily bars. |
| Template inspect, validate & JSON builder | `MCP_DEFAULT` | `sa_get_template_detail`, `sa_validate_condition_tree`, `sa_build_template` | No | Returns authoritative template JSON; does not persist files. |
| Backtest (Legacy execution model, D1/W1/MN1, side frames, MAE/MFE, dynamic exits) | `MCP_DEFAULT` | `sa_run_backtest`, `sa_run_portfolio_backtest`, `sa_run_rebalance_backtest`, `sa_optimize_backtest`, `sa_run_walk_forward_analysis`, `sa_extract_signal_events` | No | Read-only gateway executes Legacy execution model only. |
| Backtest execution model other than Legacy | `GUI_REQUIRED` | App UI (Backtest window) | No / local | Intentionally excluded from MCP read-only gateway. |
| Chart image render (single image block + coordinate mapping) | `MCP_DEFAULT` | `sa_render_chart_image` | No | Supports `AiRecognitionV1` (default) and read-only `UserSettings` styling. |
| Batch chart image export & manifest | `MCP_OPT_IN` / `CLI_HEADLESS` | `--enable-chart-export` (`sa_export_chart_images`) or `--export-charts` | Yes (`Data/Exports/Charts` only) | Headless CLI `--export-charts` is mutually exclusive with MCP server flags. |
| Chart series (Heikin-Ashi, Renko, Kagi, P&F, Three Line Break) | `MCP_DEFAULT` | `sa_calculate_chart_series` | No | Returns converted series, DataWindow metrics, and patterns. |
| Relative Performance (Performance, Ratio, Spread, ZScore) | `MCP_DEFAULT` | `sa_calculate_relative_performance` | No | Display-only tooltip/label options and saved presets are `GUI_REQUIRED`. |
| Reverse Watch, Volume Profile, Market Structure, S/R, Divergences, Patterns, Cycles, Projection, Seasonality | `MCP_DEFAULT` | `sa_calculate_reverse_watch`, `sa_calculate_volume_profile`, `sa_analyze_market_structure`, `sa_find_support_resistance`, `sa_detect_divergences`, `sa_detect_candle_patterns`, `sa_detect_chart_patterns`, `sa_analyze_cycles`, `sa_project_price_path`, `sa_get_seasonality` | No | Pure causal read-only calculations. |
| Cross-asset stats & Market Breadth | `MCP_DEFAULT` | `sa_calculate_cross_asset_stats`, `sa_calculate_market_breadth` | No | Optional `includeDistributionStats` on cross-asset stats. |
| Pair trading (cointegration, spread, backtest, risk) | `MCP_DEFAULT` | `sa_screen_cointegrated_pairs`, `sa_analyze_pair_spread`, `sa_backtest_pair_strategy`, `sa_evaluate_pair_risks` | No | Profile: `pair-trading`. |
| Deterministic DSL formula evaluation | `MCP_DEFAULT` | `sa_evaluate_expressions` | No | Excluded from `--compact-defaults`. |
| Local fundamentals & shared reference data | `MCP_DEFAULT` | `sa_get_fundamentals`, `sa_list_edinet_filings`, `sa_query_company_master`, `sa_list_index_constituents`, `sa_calculate_local_market_cap` | No | Read-only local files only. |
| Settings view (allow-listed subset) | `MCP_DEFAULT` | `sa_get_settings` | No | Returns allow-listed keys only; no absolute paths. |
| Scatter analysis | `GUI_REQUIRED` | App UI (Scatter window) | No | Calculation exists in Core; no MCP tool exposed yet. |
| Portfolio viewing & historical risk | `MCP_DEFAULT` | `sa_get_portfolio_summary`, `sa_analyze_portfolio_risk` | No | Includes closed positions and transactions via opt-in flags. |
| Portfolio transaction CRUD | `MCP_OPT_IN` | `--enable-portfolio-write` (`sa_get_portfolio_transaction`, `sa_add_portfolio_transaction`, `sa_update_portfolio_transaction`, `sa_delete_portfolio_transaction`) | Yes (`Data/Portfolios/*`, `Data/portfolio.lock`, `Data/PortfolioBackups/*`) | Requires `Data/portfolio.protocol.json` (run app once or human-run `--init-portfolio`). |
| Ticker Notes read & catalysts | `MCP_DEFAULT` | `sa_search_notes`, `sa_list_upcoming_catalysts` | No | Supports `offset` and `updatedAfter`. |
| Ticker Notes create, edit, bulk upsert, trash, diagnostics | `MCP_OPT_IN` | `--enable-notes-write` (`sa_get_note`, `sa_create_note`, `sa_update_note`, `sa_delete_note`, `sa_get_notes_status`, `sa_list_note_changes`, `sa_list_trashed_notes`, `sa_upsert_notes_bulk`) | Yes for successful writes (`Data/Notes/notes.db` and its WAL/SHM) | Existing compatible database, ownership and revision guards apply. `AllowModifyAppNotes: true` is required for modifications to application-owned notes. |
| Ticker Notes: pin, attachments, reply, quote, restore from trash, permanent delete | `GUI_REQUIRED` | App UI (Notes view) | Yes | Intentionally excluded from v1 MCP note writing. |
| Registered models list, offline explanation, RL preflights | `MCP_DEFAULT` | `sa_list_models`, `sa_get_model_explanation`, `sa_check_rl_playback_preflight`, `sa_check_portfolio_rl_preflight` | No | Zero absolute paths exposed. |
| Ephemeral ML training, ONNX prediction, RL smoke run, RL playback, model attention | `MCP_OPT_IN` | `--enable-execution` (9 tools) | No (OS temp sandbox only) | Artifacts discarded on exit; RL supports smoke runs only. |
| Production ML/RL training & model generation registration | `GUI_REQUIRED` | App UI (Training Wizard / RL / Prediction Models windows) | Yes (models/registry) | MCP never registers trained models or writes trained artifacts under `Data/`. |
| Supervised training beyond MCP fixed values (other time frames, feature/init modes, ensembles, resume) | `GUI_REQUIRED` | App UI (`TrainingWizard`) | Yes (models/registry) | Not yet supported in MCP ephemeral sandbox (`fixedZScore`, `clipSigma`, `calibration`, `cpcv` are supported). |
| RL training beyond smoke run (continuous policy training, custom costs) | `GUI_REQUIRED` | App UI (`Menu_RlTraining`, `Menu_PortfolioRl`) | Yes (models/registry) | MCP v1 supports single-symbol and portfolio smoke runs and registered replay only. |
| Feature dataset creation/deletion | `UNSUPPORTED_OR_BLOCKED` | App/Python pipeline only | Yes | Intentionally excluded from MCP read-only contract. |
| Per-prediction feature attribution (SHAP / Integrated Gradients per bar) | `UNSUPPORTED_OR_BLOCKED` | N/A | No | Offline generation-bound Shapley/PDP only via `sa_get_model_explanation`. |
| ML/RL predictions inside backtest rule conditions | `UNSUPPORTED_OR_BLOCKED` | N/A | No | Not yet implemented. |
| Multi-agent in-memory discussion board | `MCP_OPT_IN` | `--enable-discussion` (9 `sa_discussion_*` tools) | No | Volatile memory only; peer messages are untrusted data. |
| Intraday time frames | `UNSUPPORTED_OR_BLOCKED` | N/A | No | Data layer stores D1/W1/MN1 only. |

## OHLCV Invalid-Bar Recovery Summary (No-Repair Invariant)

Core and MCP **never** repair, clamp, drop, or skip invalid OHLCV bars (`HighBelowLow`, `HighBelowOpen`, `HighBelowClose`, `LowAboveOpen`, `LowAboveClose`, `NegativeVolume`, `NonPositivePrice`).

1. Detect offending symbols and dates via `sa_get_symbol_coverage` (`invalidBarCount >= 1`, `firstInvalidBarDate`).
2. Route to `GUI_REQUIRED`: open the StockAnalyzer UI **Tickers** tab → **Sync All** → **Sync Progress** → expand **Advanced Sync Settings** → enable **Sync Time-Series** and **Re-fetch all historical data** with lookback years covering `invalidBarYear` → click **Start Sync**.
3. Re-verify with `sa_get_symbol_coverage` (expect `invalidBarCount: 0`).
4. If re-fetching returns the exact same invalid bar (upstream provider defect), do **not** manually edit Parquet files or clamp values; keep the stored file intact and record `{symbol, date, violation, check_date}`.
