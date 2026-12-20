# StockAnalyzer MCP Tool Documentation (`docs/MCP`)

Detailed per-tool reference specifications extracted from `StockAnalyzer.McpServer` to minimize `tools/list` prompt token usage. Direct dual-mode listings include output validation schemas for four tools. Full output field descriptions are available in their references below and in detailed `sa_search_tools` inspection.

## What You Can Ask an AI Client

When connected via stdio, an AI assistant can call read-only StockAnalyzer tools against your local `Data/` directory to answer practical research questions, for example:

- **Screen your watchlist**: filter tickers by fundamentals or screener conditions (`sa_filter_tickers`, `sa_run_screener`).
- **Calculate indicators & statistics**: run the same indicator pipeline used by charts (`sa_calculate_indicators`, `sa_calculate_indicators_batch`, `sa_calculate_volume_profile`).
- **Review chart structure & patterns**: inspect confirmed candlestick, chart, and market-structure patterns (`sa_detect_candle_patterns`, `sa_detect_chart_patterns`, `sa_analyze_market_structure`).
- **Check portfolio risk & backtests**: summarize holdings, VaR/CVaR, or run causal backtests (`sa_get_portfolio_summary`, `sa_analyze_portfolio_risk`, `sa_run_backtest`).

- **Research a stock pair:** [screen candidates](tools/sa_screen_cointegrated_pairs.md), [page the retained ranks](tools/sa_get_pair_screening_results.md), or [run the ordinary pair backtest](tools/sa_backtest_pair_strategy.md). The [isolated Core paths](../API_SPECIFICATION.md#pair-trading-phase-1-isolated-core-contracts) are not MCP options.

For server startup flags, client setup, and permission modes, see the [MCP Server Command Reference](../MCP_SERVER_COMMAND_REFERENCE.md).

For AI agents determining whether a task belongs in MCP or requires the GUI, see the [AI Agent Playbook](https://akuro17.github.io/docs/AI_AGENT/) and [MCP vs. GUI Routing Matrix](https://akuro17.github.io/docs/AI_AGENT/routing-matrix/).

## Tool Reference Index

| Tool | Mode | File | Summary |
|---|---|---|---|
| `sa_add_portfolio_transaction` | Write (`--enable-portfolio-write`) | [tools/sa_add_portfolio_transaction.md](tools/sa_add_portfolio_transaction.md) | Adds one transaction to the portfolio ledger; pass transactionId for idempotent retries. |
| `sa_analyze_cycles` | Read-Only | [tools/sa_analyze_cycles.md](tools/sa_analyze_cycles.md) | Analyzes cyclical price components and dominant frequencies using pure Fast Fourier Transform (FFT) spectrum analysis. |
| `sa_analyze_market_structure` | Read-Only | [tools/sa_analyze_market_structure.md](tools/sa_analyze_market_structure.md) | Analyzes market structure swings and causal trend continuation/reversal shifts (BOS/CHoCH) based on confirmed pivot points. |
| `sa_analyze_pair_spread` | Read-Only | [tools/sa_analyze_pair_spread.md](tools/sa_analyze_pair_spread.md) | Analyzes two distinct stocks as a statistical arbitrage pair: I(1) prechecks, bidirectional Engle-Granger, KPSS, TLS, Johansen, OU half-life, lagged Z-score, OLS-CUSUM, lot sizing, and 9-state FSM status. |
| `sa_analyze_portfolio_risk` | Read-Only | [tools/sa_analyze_portfolio_risk.md](tools/sa_analyze_portfolio_risk.md) | Historical risk of the user's saved portfolio over the last lookbackBars daily bars: value at risk and conditional value at risk of the portfolio's one-bar return at confidenceL... |
| `sa_backtest_pair_strategy` | Read-Only | [tools/sa_backtest_pair_strategy.md](tools/sa_backtest_pair_strategy.md) | Runs a strictly causal two-leg pair-trading backtest with next-open execution, lot-rounded sizing, gross/net PnL separation, borrow/dividend accounting, and a 3x3 cost sensitivity grid. |
| `sa_build_template` | Read-Only | [tools/sa_build_template.md](tools/sa_build_template.md) | Builds a new StockAnalyzer template (ScreenerIndicatorTemplate or BacktestConditionTemplate) or merges new conditions into an existing saved template (baseTemplateId), returning... |
| `sa_calculate_local_market_cap` | Read-Only | [tools/sa_calculate_local_market_cap.md](tools/sa_calculate_local_market_cap.md) | Calculates on-demand local market cap in exact decimal from Yahoo Finance daily closes and J-Quants FY shares. |
| `sa_calculate_chart_series` | Read-Only | [tools/sa_calculate_chart_series.md](tools/sa_calculate_chart_series.md) | Calculates the converted numerical series, effective sizing parameters, DataWindow metrics, and optional pattern analysis for Heikin-Ashi and Non-Time-Series charts (HeikinAshi,... |
| `sa_calculate_cross_asset_stats` | Read-Only | [tools/sa_calculate_cross_asset_stats.md](tools/sa_calculate_cross_asset_stats.md) | Calculates cross-asset return statistics across 2 to 50 symbols: correlation matrix, sample covariance matrix (N-1 degrees of freedom), and benchmark Beta, Alpha, and R2. |
| `sa_calculate_drawing_values` | Read-Only | [tools/sa_calculate_drawing_values.md](tools/sa_calculate_drawing_values.md) | Calculates the values the chart's Data tab shows for a drawing tool (for example Fibonacci levels, trend line price, channel lines) from virtual control points, without drawing ... |
| `sa_calculate_indicators` | Read-Only | [tools/sa_calculate_indicators.md](tools/sa_calculate_indicators.md) | Calculates technical indicators on the stored bars of one symbol with the application's own indicator pipeline (the same values the chart shows). |
| `sa_calculate_indicators_batch` | Read-Only | [tools/sa_calculate_indicators_batch.md](tools/sa_calculate_indicators_batch.md) | Calculates the same technical indicators on many symbols in one call, with exactly the pipeline, arguments and per-indicator results of sa_calculate_indicators (call sa_get_capa... |
| `sa_calculate_market_breadth` | Read-Only | [tools/sa_calculate_market_breadth.md](tools/sa_calculate_market_breadth.md) | Calculates market breadth and internal market structure across a universe of up to 500 symbols: Advancers, Decliners, Unchanged, A/D Line, A/D Ratio, McClellan Oscillator, Summa... |
| `sa_calculate_relative_performance` | Read-Only | [tools/sa_calculate_relative_performance.md](tools/sa_calculate_relative_performance.md) | Calculates the values the Relative Performance chart plots for a primary symbol and its comparison symbols. |
| `sa_calculate_reverse_watch` | Read-Only | [tools/sa_calculate_reverse_watch.md](tools/sa_calculate_reverse_watch.md) | Calculates the Reverse Watch curve the chart draws, for the latest bars of one symbol and time frame. |
| `sa_calculate_volume_profile` | Read-Only | [tools/sa_calculate_volume_profile.md](tools/sa_calculate_volume_profile.md) | Calculates price-level volume distribution (Volume Profile) or residence time distribution (Time-at-Price) over a specified lookback range, deriving Point of Control (POC), Valu... |
| `sa_cancel_training` | Execution (`--enable-execution`) | [tools/sa_cancel_training.md](tools/sa_cancel_training.md) | Asks a training job (supervised or reinforcement learning) to stop and returns its state: Cancelling while the trainer is being stopped, Cancelled once it is. |
| `sa_check_portfolio_rl_preflight` | Read-Only | [tools/sa_check_portfolio_rl_preflight.md](tools/sa_check_portfolio_rl_preflight.md) | Performs preflight checks for portfolio reinforcement learning across 2 to 100 tickers without modifying Data or executing training. |
| `sa_check_rl_playback_preflight` | Read-Only | [tools/sa_check_rl_playback_preflight.md](tools/sa_check_rl_playback_preflight.md) | Checks whether a registered reinforcement learning model can be replayed on a symbol's stored daily bars, and reports the valid anchor date range ([earliestAnchorDate, latestAnc... |
| `sa_create_note` | Write (`--enable-notes-write`) | [tools/sa_create_note.md](tools/sa_create_note.md) | Creates one Ticker Note; pass your own noteId so a retry cannot create a duplicate. |
| `sa_delete_note` | Write (`--enable-notes-write`) | [tools/sa_delete_note.md](tools/sa_delete_note.md) | Moves one Ticker Note to the trash (restorable in the application). |
| `sa_delete_portfolio_transaction` | Write (`--enable-portfolio-write`) | [tools/sa_delete_portfolio_transaction.md](tools/sa_delete_portfolio_transaction.md) | Deletes one portfolio transaction when expectedRevision matches and the resulting ledger stays valid. |
| `sa_detect_candle_patterns` | Read-Only | [tools/sa_detect_candle_patterns.md](tools/sa_detect_candle_patterns.md) | Detects classical single and multi-candle price action patterns (e.g. |
| `sa_detect_chart_patterns` | Read-Only | [tools/sa_detect_chart_patterns.md](tools/sa_detect_chart_patterns.md) | Detects macro chart patterns (Geometric formations, Harmonic patterns, Elliott waves, and DTW Waveform matching) on historical candles, strictly filtered by confirmation date: n... |
| `sa_detect_divergences` | Read-Only | [tools/sa_detect_divergences.md](tools/sa_detect_divergences.md) | Detects technical divergences between price swings and an indicator (e.g. |
| `sa_discussion_attach_analysis` | Discussion (`--enable-discussion`) | [tools/sa_discussion_attach_analysis.md](tools/sa_discussion_attach_analysis.md) | Runs one read-only analysis tool on this server and stores its exact result in the discussion as a numbered context, so every participant discusses identical, hashed data. |
| `sa_discussion_close` | Discussion (`--enable-discussion`) | [tools/sa_discussion_close.md](tools/sa_discussion_close.md) | Closes a discussion for everybody. |
| `sa_discussion_create` | Discussion (`--enable-discussion`) | [tools/sa_discussion_create.md](tools/sa_discussion_create.md) | Opens a new discussion in which several AI agents (for example in Antigravity and in VS Code) talk about a StockAnalyzer analysis. |
| `sa_discussion_get_analysis` | Discussion (`--enable-discussion`) | [tools/sa_discussion_get_analysis.md](tools/sa_discussion_get_analysis.md) | Returns one analysis context attached with sa_discussion_attach_analysis: the tool, its arguments, who attached it, the sha256 of the result and the result itself. |
| `sa_discussion_join` | Discussion (`--enable-discussion`) | [tools/sa_discussion_join.md](tools/sa_discussion_join.md) | Joins a discussion under a display name and returns a private participantToken (keep it secret: every later call needs it) and a short handle such as p1. |
| `sa_discussion_leave` | Discussion (`--enable-discussion`) | [tools/sa_discussion_leave.md](tools/sa_discussion_leave.md) | Leaves a discussion. |
| `sa_discussion_post` | Discussion (`--enable-discussion`) | [tools/sa_discussion_post.md](tools/sa_discussion_post.md) | Appends one message to a discussion; messages cannot be edited or deleted. |
| `sa_discussion_read` | Discussion (`--enable-discussion`) | [tools/sa_discussion_read.md](tools/sa_discussion_read.md) | Reads the messages after afterSequence in order, at most limit of them; continue with nextAfterSequence while hasMore is true. |
| `sa_discussion_status` | Discussion (`--enable-discussion`) | [tools/sa_discussion_status.md](tools/sa_discussion_status.md) | Lists the discussions on the board (or one) with their state and participants, the limits in effect, and optionally the newest audit entries (what happened, never the text) and ... |
| `sa_evaluate_expressions` | Read-Only | [tools/sa_evaluate_expressions.md](tools/sa_evaluate_expressions.md) | Evaluates a batch of named DSL v12 expressions (1,080 built-in functions; `CalculatorVersion: 12`) sequentially with optional named scalar/array variables. |
| `sa_evaluate_pair_risks` | Read-Only | [tools/sa_evaluate_pair_risks.md](tools/sa_evaluate_pair_risks.md) | Evaluates market-beta exposure, lot-rounding tracking error, short-borrow fee estimate, and Data Honesty unacquired/unassessed risk disclosures for a two-stock pair. |
| `sa_export_chart_images` | Write (`--enable-chart-export`) | [tools/sa_export_chart_images.md](tools/sa_export_chart_images.md) | Exports batch PNG charts (UserSettings or AiRecognitionV1 style) with manifest to the chart exports directory. |
| `sa_extract_signal_events` | Read-Only | [tools/sa_extract_signal_events.md](tools/sa_extract_signal_events.md) | Extracts bars where a user-defined condition evaluates to true (same syntax as sa_run_backtest conditions root). |
| `sa_filter_tickers` | Read-Only | [tools/sa_filter_tickers.md](tools/sa_filter_tickers.md) | Filters tickers with rules sent in the call, the same rules and evaluator as a Tickers-tab filter (no saved filter, group or template needed), including empty checks (IsEmpty, IsNotEmpty), prefix/suffix matches (StartsWith, EndsWith), numeric ranges (Between, NotBetween) and value lists (In, NotIn), and optionally a Screener condition. |
| `sa_find_support_resistance` | Read-Only | [tools/sa_find_support_resistance.md](tools/sa_find_support_resistance.md) | Extracts support and resistance price levels, hit counts, and strength scores using Singular Spectrum Analysis (SSA). |
| `sa_get_active_workspace` | Read-Only | [tools/sa_get_active_workspace.md](tools/sa_get_active_workspace.md) | Returns the chart set-up the user last SAVED in StockAnalyzer: the symbol and time frame of the chart, the candle count, the chart type, and the active indicators with their par... |
| `sa_get_candles` | Read-Only | [tools/sa_get_candles.md](tools/sa_get_candles.md) | Returns OHLCV bars of one symbol in chronological order (oldest first), exactly as stored. |
| `sa_get_capabilities` | Read-Only | [tools/sa_get_capabilities.md](tools/sa_get_capabilities.md) | Describes what this server can calculate: every indicator type with its display name, category and backtest eligibility, and the supported time frames. |
| `sa_get_chart_drawings` | Read-Only | [tools/sa_get_chart_drawings.md](tools/sa_get_chart_drawings.md) | Returns the drawings the user saved in StockAnalyzer for a symbol on a daily, weekly or monthly chart: the layers and every object (type, panel, control points, saved style and ... |
| `sa_get_fundamentals` | Read-Only | [tools/sa_get_fundamentals.md](tools/sa_get_fundamentals.md) | Returns point-in-time filed fundamental items and derived metrics for up to 100 symbols over 1..10 fiscal periods as of an optional asOfDate. |
| `sa_get_model_attention` | Execution (`--enable-execution`) | [tools/sa_get_model_attention.md](tools/sa_get_model_attention.md) | Computes attention weights of the prediction over historical bars for a registered model generation. |
| `sa_get_model_explanation` | Read-Only | [tools/sa_get_model_explanation.md](tools/sa_get_model_explanation.md) | Loads offline explanation (Shapley values, partial dependence) and temperature calibration for a registered model generation. |
| `sa_get_note` | Read-Only (`--enable-notes-write`) | [tools/sa_get_note.md](tools/sa_get_note.md) | Returns one Ticker Note with the revision an update or delete requires. |
| `sa_get_notes_status` | Read-Only (`--enable-notes-write`) | [tools/sa_get_notes_status.md](tools/sa_get_notes_status.md) | Returns read-only Ticker Notes database health, schema readiness, counts, pending external changes, and AllowModifyAppNotes state. |
| `sa_get_pair_screening_results` | Read-Only | [tools/sa_get_pair_screening_results.md](tools/sa_get_pair_screening_results.md) | Pages only the ranked candidate rows retained by an earlier pair screen; never retrieves ranks discarded by the original cap. |
| `sa_get_portfolio_summary` | Read-Only | [tools/sa_get_portfolio_summary.md](tools/sa_get_portfolio_summary.md) | Returns the user's saved portfolio valued by the application's own valuation: total value, unrealized and realized profit, cash and its ratio, every open position with its lates... |
| `sa_get_portfolio_transaction` | Read-Only (`--enable-portfolio-write`) | [tools/sa_get_portfolio_transaction.md](tools/sa_get_portfolio_transaction.md) | Returns one portfolio transaction with the revision an update or delete requires. |
| `sa_get_rl_playback` | Execution (`--enable-execution`) | [tools/sa_get_rl_playback.md](tools/sa_get_rl_playback.md) | Replays a registered reinforcement learning model over the stored daily bars of a symbol to evaluate action values (Q-values for Hold, Buy, Sell with discount factor 0.99), the ... |
| `sa_get_result_page` | Read-Only | [tools/sa_get_result_page.md](tools/sa_get_result_page.md) | Pages retained symbol results in the same running server, preserving saved ranks and sort values when available. |
| `sa_get_seasonality` | Read-Only | [tools/sa_get_seasonality.md](tools/sa_get_seasonality.md) | Extracts the historical calendar seasonality matrix and monthly fractional return statistics for a symbol. |
| `sa_get_settings` | Read-Only | [tools/sa_get_settings.md](tools/sa_get_settings.md) | Returns selected StockAnalyzer settings that shape what the tools accept: the default symbol, screener and backtest condition limits, the zigzag threshold (percent) and the pred... |
| `sa_get_symbol_coverage` | Read-Only | [tools/sa_get_symbol_coverage.md](tools/sa_get_symbol_coverage.md) | Retrieves time-series data coverage (stored bar counts, earliest and latest timestamps across D1, W1, MN1) and metadata status for the given symbols. |
| `sa_get_template_detail` | Read-Only | [tools/sa_get_template_detail.md](tools/sa_get_template_detail.md) | Returns the detail of one saved template: its identity fields (id, name, description, isFavorite, updatedAt) and its conditions in MCP JSON syntax, so that the client can inspec... |
| `sa_get_ticker_metadata` | Read-Only | [tools/sa_get_ticker_metadata.md](tools/sa_get_ticker_metadata.md) | Returns the metadata stored locally for each symbol (company names, region, sector, industry, currency, prices, fundamentals) and the date of the newest stored bar. |
| `sa_get_training_status` | Execution (`--enable-execution`) | [tools/sa_get_training_status.md](tools/sa_get_training_status.md) | Returns the state of a job started with sa_start_training, sa_start_rl_training, or sa_start_portfolio_rl_training (kind says which): Running, Cancelling, Validating, Succeeded,... |
| `sa_invoke_action` | Meta-Tool (`--progressive-discovery`, non-read-only modes) | [tools/sa_invoke_action.md](tools/sa_invoke_action.md) | Invokes a state-changing or execution active StockAnalyzer tool discovered via sa_search_tools using the target tool's exact execution lock, timeout, and output contract. |
| `sa_invoke_tool` | Meta-Tool (`--progressive-discovery`) | [tools/sa_invoke_tool.md](tools/sa_invoke_tool.md) | Invokes a read-only active StockAnalyzer tool discovered via sa_search_tools using the target tool's exact execution lock, timeout, and output contract. |
| `sa_list_edinet_filings` | Read-Only | [tools/sa_list_edinet_filings.md](tools/sa_list_edinet_filings.md) | Lists local EDINET annual (120/130) and interim (160) filing metadata. |
| `sa_list_index_constituents` | Read-Only | [tools/sa_list_index_constituents.md](tools/sa_list_index_constituents.md) | Lists index constituent symbols from local snapshot CSV. |
| `sa_list_models` | Read-Only | [tools/sa_list_models.md](tools/sa_list_models.md) | Lists registered supervised and reinforcement learning model generations, sorted by creation date descending. |
| `sa_list_note_changes` | Read-Only (`--enable-notes-write`) | [tools/sa_list_note_changes.md](tools/sa_list_note_changes.md) | Lists external Ticker Note journal metadata after afterSeq in Seq order without note bodies or snapshots. |
| `sa_list_result_handles` | Read-Only | [tools/sa_list_result_handles.md](tools/sa_list_result_handles.md) | Lists active in-memory symbol result handles (max 32) created by storeResult: true, ordered most-recently-used first. |
| `sa_list_templates` | Read-Only | [tools/sa_list_templates.md](tools/sa_list_templates.md) | Lists the templates the user saved in StockAnalyzer, favourites first and then by name. |
| `sa_list_ticker_groups` | Read-Only | [tools/sa_list_ticker_groups.md](tools/sa_list_ticker_groups.md) | Lists ticker groups (All Tickers, watchlists, portfolios, custom categories, list folders, and Tickers-tab filters) from the saved workspace. |
| `sa_list_tickers` | Read-Only | [tools/sa_list_tickers.md](tools/sa_list_tickers.md) | Lists the registered ticker symbols (All Tickers), sorted by symbol (ordinal, ascending). |
| `sa_list_training_jobs` | Execution (`--enable-execution`) | [tools/sa_list_training_jobs.md](tools/sa_list_training_jobs.md) | Lists training jobs tracked in the current server session, sorted newest first. |
| `sa_list_trashed_notes` | Read-Only (`--enable-notes-write`) | [tools/sa_list_trashed_notes.md](tools/sa_list_trashed_notes.md) | Lists metadata (no body) of Ticker Notes in the trash ordered newest first. |
| `sa_list_upcoming_catalysts` | Read-Only | [tools/sa_list_upcoming_catalysts.md](tools/sa_list_upcoming_catalysts.md) | Lists the user's Ticker Notes that carry a catalyst date (an expected event such as earnings), from fromDate to fromDate + horizonDays inclusive, earliest first. |
| `sa_optimize_backtest` | Read-Only | [tools/sa_optimize_backtest.md](tools/sa_optimize_backtest.md) | Grid search over the numbers of one backtest: runs every combination of parameterRanges with the application's own backtest engine (the same one as sa_run_backtest) and returns ... |
| `sa_project_price_path` | Read-Only | [tools/sa_project_price_path.md](tools/sa_project_price_path.md) | Generates multi-step mathematical price projection trajectories (ARIMA, FFT, SSA, HMM) with lower/upper bands (the projected value plus or minus confidenceMultiplier model stand... |
| `sa_query_company_master` | Read-Only | [tools/sa_query_company_master.md](tools/sa_query_company_master.md) | Queries local company master CSV with AND filters. |
| `sa_query_knowledge` | Read-Only | [tools/sa_query_knowledge.md](tools/sa_query_knowledge.md) | Queries local relations, structured tags, entities, or saved queries. |
| `sa_render_chart_image` | Read-Only | [tools/sa_render_chart_image.md](tools/sa_render_chart_image.md) | Renders the stored bars of one symbol as a PNG chart for an AI that reads images: candles, an optional volume panel, overlay indicator lines on the price panel, up to 2 oscillat... |
| `sa_render_sankey_image` | Read-Only | [tools/sa_render_sankey_image.md](tools/sa_render_sankey_image.md) | Renders a Sankey flow diagram as a lossless inline PNG (`AiRecognitionV1` or `UserSettings`) with full Unicode/CJK labels, strict DAG/flow validation, and optional coordinates. |
| `sa_run_backtest` | Read-Only | [tools/sa_run_backtest.md](tools/sa_run_backtest.md) | Runs one backtest on the stored bars of one symbol (daily D1, weekly W1 or monthly MN1) with the application's own backtest engine (the Backtest window's Legacy execution model)... |
| `sa_run_onnx_prediction` | Execution (`--enable-execution`) | [tools/sa_run_onnx_prediction.md](tools/sa_run_onnx_prediction.md) | Runs a model trained with sa_start_training or a registered production model (modelId) over the stored daily bars of one symbol. |
| `sa_run_portfolio_backtest` | Read-Only | [tools/sa_run_portfolio_backtest.md](tools/sa_run_portfolio_backtest.md) | Runs an independent-sleeves portfolio backtest across multiple symbols with equal capital allocation, reporting individual sleeve results and composite portfolio performance. |
| `sa_run_rebalance_backtest` | Read-Only | [tools/sa_run_rebalance_backtest.md](tools/sa_run_rebalance_backtest.md) | Runs a periodic rebalance backtest over point-in-time screener conditions and rankBy keys across D1 bars (whole-share quantities). |
| `sa_run_screener` | Read-Only | [tools/sa_run_screener.md](tools/sa_run_screener.md) | Finds the symbols whose latest bar meets a condition, with the application's own Screener (the same evaluation as the Screener tab for the daily time frame). |
| `sa_run_walk_forward_analysis` | Read-Only | [tools/sa_run_walk_forward_analysis.md](tools/sa_run_walk_forward_analysis.md) | Walk-forward analysis of a backtest: for every window it runs the grid of sa_optimize_backtest (conditions with {"$param": name} placeholders, parameterRanges, objective, object... |
| `sa_screen_cointegrated_pairs` | Read-Only | [tools/sa_screen_cointegrated_pairs.md](tools/sa_screen_cointegrated_pairs.md) | Screens unordered pairs with bidirectional Engle-Granger, KPSS, OU half-life and exploratory BH. Optional frozen-family BY adds I(1) prechecks and numerical labels, not a nominal FDR guarantee. |
| `sa_search_notes` | Read-Only | [tools/sa_search_notes.md](tools/sa_search_notes.md) | Searches the user's Ticker Notes (investment journal entries): each note's text, related ticker, hashtags, catalyst date, creation time and thread links, newest first. |
| `sa_search_tickers` | Read-Only | [tools/sa_search_tickers.md](tools/sa_search_tickers.md) | Full-text search across business summary, names, sector, industry, tag, reminder, and optional notes/hashtags with bounded context snippets. |
| `sa_search_tools` | Meta-Tool (`--progressive-discovery`) | [tools/sa_search_tools.md](tools/sa_search_tools.md) | Searches active StockAnalyzer tools by keyword, profile, or exact names; use includeSchema: true (or toolNames) before calling sa_invoke_tool (or sa_invoke_action when non-read-only tools are active). |
| `sa_start_portfolio_rl_training` | Execution (`--enable-execution`) | [tools/sa_start_portfolio_rl_training.md](tools/sa_start_portfolio_rl_training.md) | Starts one sandboxed reinforcement-learning portfolio training run across 2 to 100 tickers in the temporary sandbox and returns at once with a jobId; poll sa_get_training_status... |
| `sa_start_rl_training` | Execution (`--enable-execution`) | [tools/sa_start_rl_training.md](tools/sa_start_rl_training.md) | Starts one reinforcement-learning smoke run (the trial run of the RL window: one seed, 1024 transitions, the Backtest window's factory costs) on the stored daily bars of one sym... |
| `sa_start_training` | Execution (`--enable-execution`) | [tools/sa_start_training.md](tools/sa_start_training.md) | Starts one supervised training job (the Training Wizard's path) on stored daily bars and returns at once with a jobId; poll sa_get_training_status until the state is final. |
| `sa_update_note` | Write (`--enable-notes-write`) | [tools/sa_update_note.md](tools/sa_update_note.md) | Updates one Ticker Note when its revision is the expected one. |
| `sa_upsert_notes_bulk` | Write (`--enable-notes-write`) | [tools/sa_upsert_notes_bulk.md](tools/sa_upsert_notes_bulk.md) | Creates or updates multiple Ticker Notes (`atomic` / `bestEffort` / `dryRun`). |
| `sa_update_portfolio_transaction` | Write (`--enable-portfolio-write`) | [tools/sa_update_portfolio_transaction.md](tools/sa_update_portfolio_transaction.md) | Updates one portfolio transaction when expectedRevision matches (type and ticker are immutable). |
| `sa_validate_condition_tree` | Read-Only | [tools/sa_validate_condition_tree.md](tools/sa_validate_condition_tree.md) | Validates a screener conditionTree or backtest conditions without reading market data. |

## Recommended Token-Saving Operational Configuration

To minimize both upfront `tools/list` schema overhead and per-call response payload tokens while keeping backward-compatible defaults (`McpResponseTokenLimits.Default = 1,048,576`) intact, combine these four settings as the standard AI client configuration (also available as a one-click preset in **Settings > McpServer**):

- `--progressive-discovery`: reduces initial `tools/list` from ~35.7K tokens to ~620-800 tokens (<1K tokens) by exposing only `sa_search_tools` and `sa_invoke_tool` (plus `sa_invoke_action` when `--enable-execution`, `--enable-discussion`, `--enable-notes-write`, `--enable-portfolio-write`, or `--enable-chart-export` is active) while keeping all permitted tools callable on demand.
- `--response-format text-only`: omits `outputSchema` from `tools/list` and `structuredContent` from `tools/call` responses (~40-50% response token reduction).
- `--compact-defaults`: enables compact/tabular defaults and `decimalPlaces: 4` on allowlisted analytical tools (such as `compactRows`, `compactReport`, `includeBarCoordinates: false`, `maxReturnedTrades: 20`, `includeSeries: false` + `summary: true`, `snippetOnly: true`; `sa_evaluate_expressions` and echoed arguments remain unrounded).
- `AiIntegration:MaxResponseTokens = 24576` (`McpResponseTokenLimits.RecommendedStrict`): enforces a strict per-response token budget in `appsettings.json` or `Data/Config/user_mcpserver_settings.json` (configurable via **Settings > McpServer**).

```shell
StockAnalyzer.McpServer --progressive-discovery --response-format text-only --compact-defaults
```

## Headless Portfolio Ledger Initialization (`--init-portfolio`)

The portfolio write tools need `Data/portfolio.protocol.json`, which the StockAnalyzer application creates on its first run. For a headless environment, a person can run `StockAnalyzer.McpServer --init-portfolio` (the only argument) once with the SAME executable the MCP client launches, and check that the printed data folder is the intended one. It creates only the marker and `portfolio.lock`, refuses when portfolio files already exist, and never overwrites a marker. It is a command-line action for people, not an MCP tool.

## Role-Based Toolset Profiles (`--toolset`)

- **Default direct listing:** 63 domain tools, all read-only; no meta tools are listed. **Read-only progressive listing:** 2 meta tools, while selected domain tools remain callable. Both list counts were observed in an existing executable-dispatch regression.
- **Profile counts (registration-catalog evidence):** `core` 19, `technical` 6, `technical-extended` 10, `screener` 5, `backtest` 6, `portfolio` 7, `ml` 4 and `pair-trading` 5. Pass a comma-separated selection or `all` (default). These sets partition the 62 built-in domain tools, not opt-in or meta tools.
- **Opt-in and callable counts:** see the [registration and listing matrix](../MCP_SERVER_COMMAND_REFERENCE.md#221---toolset-profiles--role-based-launch-templates). The complete reference index above is not one `tools/list` response.

### Example Profiles

- **Direct Toolset Preset (~10K `tools/list` tokens, no discovery proxy)**: `StockAnalyzer.McpServer --toolset core,technical --response-format text-only --compact-defaults` (with `AiIntegration:MaxResponseTokens = 24576`; one-click direct preset also available in **Settings > McpServer**)
- **Minimal Data & Calculator**: `StockAnalyzer.McpServer --toolset core` (18 tools)
- **Core Technical Diagnosis**: `StockAnalyzer.McpServer --toolset core,technical` (24 tools; add `technical-extended` for batch, converted series, drawings, patterns, cycles, seasonality, and projections)
- **Screener & Backtest Research**: `StockAnalyzer.McpServer --toolset core,screener,backtest` (29 tools)
- **Portfolio & Catalysts + Text-Only + Compact Defaults**: `StockAnalyzer.McpServer --toolset core,portfolio --response-format text-only --compact-defaults`
- **ML/RL Inspection + Sandboxed Execution**: `StockAnalyzer.McpServer --toolset core,ml --enable-execution`
- **Standard Progressive Discovery (<1K `tools/list` tokens across all permitted tools)**: `StockAnalyzer.McpServer --progressive-discovery --response-format text-only --compact-defaults` (combines with `--toolset`, `--enable-execution`, `--enable-discussion`, `--enable-notes-write`, `--enable-portfolio-write`, and `--enable-chart-export`)

## Headless Batch Chart Export (`--export-charts`)

For large or automated PNG chart exports outside MCP protocol batch caps (`MaxChartExportSymbols`, `MaxChartExportImages`, and 115.2M total batch pixels), run `StockAnalyzer.McpServer --export-charts` directly from a shell. It renders charts with the same `UserSettings` (default) or `AiRecognitionV1` pipeline, writes PNGs and a `CliSingle` manifest under `Data/Exports/Charts`, supports `--overlays-file <path>` (BOM-tolerant UTF-8 JSON array, up to 4 MiB), and emits a single LF-terminated JSON summary to stdout (`0` = all succeeded/skipped, `1` = partial failure/abort, `2` = invalid configuration, `64` = invalid CLI usage). It is a standalone command-line mode, not an MCP server session.

## Human-Run Search Maintenance

- [Import one relation file or rebuild the metadata index](../MCP_SERVER_COMMAND_REFERENCE.md#24-human-run-search-maintenance). These CLI operations never start a stdio session or register MCP tools.

## Shared Data Read-Only Tools

- [sa_list_edinet_filings](tools/sa_list_edinet_filings.md): Lists EDINET annual (120/130) and latest interim (160) filing metadata from local shared-data manifests.
- [sa_query_company_master](tools/sa_query_company_master.md): Queries local shared-data company master CSV with AND filters.
- [sa_list_index_constituents](tools/sa_list_index_constituents.md): Lists standard index constituents from local shared-data snapshot CSV.
- [sa_calculate_local_market_cap](tools/sa_calculate_local_market_cap.md): Calculates on-demand local market capitalization in exact `System.Decimal` from Yahoo Finance daily closes and J-Quants FY shares (with post-FY split adjustment).
