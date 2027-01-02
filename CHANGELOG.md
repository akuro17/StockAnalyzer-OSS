# Changelog

All notable changes to this project will be documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/) and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

<!-- Release gate: A numerical change entry must name the affected outputs, triggering conditions, calculation change, and impact on saved settings and results. Do not release with an incomplete numerical disclosure. -->

### Changed

- Clarified the MACD Signal and Histogram behavior for the sequential MACD calculation noted in [1.0.261203-1](#10261203-1---2026-12-03):
  - When `FastPeriod`, `SlowPeriod`, and `SignalPeriod` are positive and `FastPeriod <= SlowPeriod`, the first Signal is the average of the first `SignalPeriod` valid MACD values, at zero-based bar index `SlowPeriod + SignalPeriod - 2`.
  - With positive periods and `FastPeriod > SlowPeriod`, the scheduled seed averages only the valid MACD values available by that bar, if any. If the first valid MACD value occurs after the scheduled seed index, Signal starts at that first MACD value.
  - Signal and Histogram are `null` before Signal is initialized. Histogram is MACD minus Signal when both values exist; otherwise Histogram is `null`.
  - Recalculating with unchanged settings can change early Signal and Histogram values and later values that depend on the initial Signal. No settings migration or automatic rewrite of saved results is introduced.

## [1.0.270102-1] - 2027-01-02

### Added

- Added read-only single-note preview support to `sa_create_note`, `sa_update_note`, and `sa_delete_note`.
- Added live chart IPC contracts, strict wire codec, current-user Named Pipe transport, desktop IPC host with the `EnableLiveChartControl` setting toggle, and a read-only AI drawing live overlay on charts.
- Added the opt-in `--enable-live-chart-control` MCP server option exposing `sa_get_live_chart_state` and `sa_control_live_chart`, along with CLI and tool reference documentation.
- Added offline vendor bar comparison (`StockAnalyzer.Python/top7_vendor_audit.py`), schema compatibility, and portfolio ledger replay-order audit tests.

### Changed

- Rebalance backtest delisting liquidation now validates the terminal close instead of substituting `0`. Affected outputs are rebalance backtest results (NAV, fills, trade list, equity curve, summary metrics) and `sa_run_rebalance_backtest` error responses. Triggering conditions are a held symbol requiring liquidation without an execution bar that has no last stored bar date on or before `endDate`, lacks an exact-date bar at that date, or has a nonpositive close price there. The run now fails with `RebalanceDelistingDataException` (`MISSING_DELISTING_CLOSE` or `INVALID_DELISTING_CLOSE`) and `DATA_UNAVAILABLE` carrying `symbol`, `evaluationDate`, and `lastStoredDate` instead of returning partial zero-price liquidation outputs. No settings migration or automatic rewrite of saved results is introduced.
- Split daily column mapping from cleaning in `StockAnalyzer.Python/data_provider.py` and added reusable invariant and split-resync admission helpers in `StockAnalyzer.Python/update_daily.py`.

### Fixed

- Preserved existing ticker metadata columns during tag edits by writing tags through `IMetadataTagWriter` and `ParquetMarketDataProvider`.
- Compacted the operator dropdown width in `FilterSettingsWindow` so operator symbols fit without excess padding.

## [1.0.270101-1] - 2027-01-01

### Added

- Added localized explanations for filter operators while keeping canonical operator symbols in the selected value.

## [1.0.261231-2] - 2026-12-31

### Changed

- Removed CupHandle from indicator factory registration while retaining its implementation for compatibility.

## [1.0.261231-1] - 2026-12-31

### Added

- Added a separate startup path for the history-consent helper that returns its exit status without starting the main app.

## [1.0.261229-1] - 2026-12-29

### Changed

- The public documentation workflow builds an artifact instead of deploying the site automatically.

## [1.0.261227-1] - 2026-12-27

### Added

- Anchored VWAP drawings can be pinned to the chart or follow the main chart's visible start, with both options off by default.

## [1.0.261225-1] - 2026-12-25

### Changed

- Changed the dark theme's secondary and tertiary background colors to `#FF181A20` and the secondary text color to `#FFBAC2CE`.

## [1.0.261223-1] - 2026-12-23

### Added

- Added a chart-axis hold hint that does not receive input or participate in chart sizing.

## [1.0.261222-1] - 2026-12-22

### Added

- Added VectorPath to the supported drawing object types.

## [1.0.261220-1] - 2026-12-20

### Changed

- The desktop Sankey layout uses the shared Core layout status values through a compatibility wrapper.

## [1.0.261219-2] - 2026-12-19

### Added

- Added a note-search warning explaining that only the first ten distinct search terms were used.

## [1.0.261219-1] - 2026-12-19

### Added

- Added a checked save operation for Python settings without changing the legacy settings-save interface.

## [1.0.261217-2] - 2026-12-17

### Fixed

- Note readers now ask the shared database manager to open the connection instead of merely creating it.

## [1.0.261217-1] - 2026-12-17

### Added

- Added a Pair Research settings page with a resource-budget preview and an explicit notice that real-market calculations are not connected.

## [1.0.261216-2] - 2026-12-16

### Added

- Added import guidance for base search relations, distinguishing CSV/JSONL validation from changes to the override store.

## [1.0.261216-1] - 2026-12-16

### Added

- Added Basic and Extended scopes for the ticker quick filter.

## [1.0.261215-1] - 2026-12-15

### Changed

- The documentation-site builder now writes generated text through a temporary file and replaces the destination, including robots.txt.

## [1.0.261214-1] - 2026-12-14

### Added

- Connected standalone indicator-image export to the chart export dialog.

## [1.0.261213-3] - 2026-12-13

### Changed

- Restored the documentation site URL and sitemap location to the root site rather than the project subdirectory.

## [1.0.261213-2] - 2026-12-13

### Changed

- Changed the public documentation site URL to the StockAnalyzer-OSS project subdirectory.

## [1.0.261213-1] - 2026-12-13

### Added

- Added a Material for MkDocs documentation-site builder with post-build checks.

## [1.0.261210-1] - 2026-12-10

### Changed

- Updated the layout of the Import Time Series dialog, including its default and minimum window dimensions.

## [1.0.261209-2] - 2026-12-09

### Added
- Added ticker filter operators: Between, NotBetween, In, NotIn, StartsWith, EndsWith, IsEmpty and IsNotEmpty.

### Changed
- Ticker filters treat a price column that has not been filled as having no value.

### Fixed
- Ticker filters read the daily bars and stored metadata before they evaluate rows.

## [1.0.261209-1] - 2026-12-09

### Added
- MCP server setting HostMemoryShareRatio in appsettings.json (0.1 to 1.0, default 0.5): the share of the performance profile's memory budget and parallelism that the read-only MCP host uses.

### Changed
- The backtest working memory limit is now 80% of the memory budget of the performance profile, and the refusal is reported as a resource error (`LIMIT_EXCEEDED` in the MCP server).
- Required Python packages are checked in one process at startup, and rebalance backtests and higher-timeframe comparisons load their data in parallel.

### Fixed
- Ticker Dashboard signal conditions are now evaluated like Screener conditions: comparison symbols, weekly and monthly conditions, RS Rating, relative columns and market breadth work (before, such a condition never matched). A condition set that cannot be evaluated has a double warning-colored line through its name, and a "?" in place of True/False that shows the reason when clicked. Because the same amount of history is read as in the Screener, a result near its threshold can differ from earlier versions, and two signals met at the same time are now both kept.
- Ticker Dashboard signal sets can be built with AND/OR groups, using the same condition tree as the Screener (right-click to add a group or delete, drag to move, checkbox to disable). Editing a set brings the whole tree back. Sets saved earlier keep their meaning; an older version of the application reads a set with groups as the AND of all its conditions.
- Saving the Ticker Dashboard while it shows another ticker than the row it was opened from no longer writes that ticker's prices and reminder into the row's ticker, and saving no longer drops the signal flags.
- Deleting a condition group, or all conditions, in the Screener or the Ticker Dashboard also removes the conditions from result columns, counts and saved templates.
- A Ticker Dashboard signal set whose evaluation fails with an error shows that it could not be evaluated instead of False.
- Ticker Dashboard messages about refused conditions and templates appear at the bottom of the window, so they are visible wherever the tab is scrolled.
- Saving the Ticker Dashboard before the stored data of its ticker was read can no longer erase the reminder, prices or flags: OK and Apply are enabled only once the data is shown. Opening a ticker with two met signals no longer clears the second one.
- A Tickers row spelled with a dot (for example 7203.T) now updates its prices, flags and Notes preview when they are saved elsewhere, instead of only after a restart.
- `Correlation`, `CrossCorrelation`, and `RankCorrelation` are now refused by the Backtest, ML training and prediction, and `sa_detect_divergences`, including with a blank comparison symbol. They stay available on the chart, in the Screener, Scatter and ticker note conditions. A trained model that uses one of them as an input can no longer predict.
- The condition registration views of the Screener and ticker notes now show their messages, for example why a template was refused.
- The ticker filter dialog offers the operators the filter supports and validates its rules, and its cancel button and drop-down lists work correctly.
- Filed consecutive dividend years with no usable history are now reported as incomplete instead of 0, and a dividend or profit year streak that is cut off by the start of the stored history is treated as a lower bound in comparisons.
- MESA and FAMA values change: the Burg recursion that estimates the cycle used the wrong lag.
- A missing high or low from the data provider is filled from the open and close of the bar, not from the close alone; rows already stored are not rewritten. Infinite prices are reported as invalid bars, and an unreadable tickers.json no longer stops the daily update.
- Saving ticker metadata with empty values keeps the column types, and concurrent saves no longer share one temporary file.
- Note search treats quotes and search operators as plain text.
- Extreme values on a log scale are clamped, a damaged PNG no longer overflows the metadata writer, and several chart renderers no longer create native paint resources on every frame.
- A portfolio write that fails while the files are being swapped keeps its backup.
- Python startup on Linux and macOS finds the active virtual environment, and file locks are recognised on macOS.

### Removed & Deprecated
- Removed the unused ChartOptions section of appsettings.json and the unused StockAnalyzer.Generators project.

### Security
- user_mcpserver_settings.json can change only an allowed set of settings.
- Note attachment file names with path segments and locale paths outside their folder are refused, and ticker import reads a bounded file size.
- Python package and module names are validated and passed as separate arguments, and the Python pipe is limited to the current user on Linux and macOS.

## [1.0.261208-1] - 2026-12-08

### Added
- Added the `--init-portfolio` command of the MCP server, market exchange rates in portfolio valuation, saved chart export preferences, and an incremental fundamentals pipeline.

### Changed
- The MCP server no longer needs tickers.json to read stored market data.

### Fixed
- Reading ticker metadata no longer rewrites the file, and the Python metadata update records the time of the fetch.
- Fixed chart export sizing, preview scaling and crosshair placement, and the Ctrl+Shift+S shortcut.
- Fixed the currency check and the handling of non-positive sell prices in rebalance backtests.

## [1.0.261207-2] - 2026-12-07

### Added
- Added point-in-time fundamentals (import, offline extraction, coverage report and `sa_get_fundamentals`), filed fundamental screening columns in the MCP server, and a periodic rebalance backtest (`sa_run_rebalance_backtest`).

### Changed
- Release packages no longer include tickers.json, so an upgrade keeps your ticker list. The application creates the file at startup when it is missing.

### Fixed
- Saving ticker metadata keeps the columns that the application does not know.

## [1.0.261207-1] - 2026-12-07

### Added
- Added note status, change journal, trashed note and bulk upsert tools under `--enable-notes-write`, and paging for note queries.

### Changed
- A note revision is now a 64-character hash. A date-time revision obtained from an earlier version is not accepted; read the note again to get the current one.

### Fixed
- Saving the MCP server settings keeps unknown keys of the settings file.

## [1.0.261206-1] - 2026-12-06

### Added
- Cross-ticker indicators can be calculated on higher time frames, in the application and in the MCP server.
- Added opt-in portfolio transaction tools to the MCP server (`--enable-portfolio-write`) with backups; the application picks up the external changes.
- New installations start with the Data folder layout and `^GSPC` as the default ticker.

## [1.0.261205-1] - 2026-12-05

### Added
- Exposed 264 indicator engines as ind_* functions in sa_evaluate_expressions (1,051 DSL functions in total).
- Added opt-in Ticker Note write tools to the MCP server (`--enable-notes-write`).

### Fixed
- Release packages include the training scripts, and a missing training script is reported as such instead of as a missing Python interpreter.
- Hardened indicators against very short input and out-of-range parameters.

## [1.0.261204-1] - 2026-12-04

### Added
- The supervised training sample limit now follows the PC: for the shapes whose memory was measured (up to 5 channels and 60 bars, LightGBM or LSTM, default or smaller model, no pretraining, fixed z-score, ensemble or CPCV) the automatic value rises up to 40,000 with the memory budget of the performance profile; other training keeps 10,000. A value set by hand is accepted up to a safe limit of the PC. Settings > Training Wizard shows these figures, and the Training Wizard shows the limit of the current settings with warnings. The MCP sandbox uses the same rules (`--enable-execution` reads the two settings files at start-up). Reinforcement learning is unchanged, except that the MCP single-ticker run now applies lowered user values.
- Added the DSL Workbench window with a function catalog and CSV / JSON files, and raised the calculation limits of DSL functions for larger input.

### Changed
- A supervised training run with a raised limit (more than 10,000 samples, or a tensor limit above 256 MiB) whose estimated memory exceeds the profile budget runs alone; another training waits, and waiting does not count toward the 120-minute limit.
- A queued supervised training shows that it is waiting and then `Starting` once it is admitted (also as the `stage` of `sa_get_training_status`). The Training Wizard names the setting that holds the sample limit down, and warns when even the lowest limit of 10,000 does not fit it.
- Compatibility: an older version cannot load training limits above 256 MiB or 10,000 samples and then refuses to start training until they are lowered or the file is removed; it also rejects the analysis of a model with more than 10,000 samples in one period.

### Fixed
- The main output series of 37 indicators (ADX, Donchian, Keltner, Jarque-Bera and others) is now listed under the indicator name and is the default; before, only their secondary series were listed, so choosing ADX evaluated +DI. Saved conditions keep the series they name. MCP screener and backtest conditions that omit outputSeriesName now use the main series, which also changes their runFingerprint; sa_calculate_indicators returns the main series first.
- Saved conditions and registered period drivers and source indicators are not migrated: each keeps reading the output series it stored, so results do not change. A driver or source indicator saved earlier on +DI can still be named "ADX(14)", the same text as a new one on ADX; re-register or rename it to tell them apart.
- SMI no longer leaves a series of 20 or 21 bars (with the default periods) completely empty, which made the values at bars 20 and 21 depend on how many bars followed them. The minimum is now what the first value needs (Period + Smooth1 + Smooth2 - 2); the formula and the values of series of 22 bars or more are unchanged, and the signal line starts where it did.
- The ghost projection font size box of the chart settings offers 8 to 48, the range that is saved; before, a size above 32 could not be entered and a stored one was shown as 32.
- MCP sandboxed training now uses Python:PythonPath of appsettings.json when it is set. A set path that is missing or is not a full file path is refused instead of falling back to the embedded Python, and a configured interpreter without the training packages makes the job fail.

## [1.0.261203-1] - 2026-12-03

### Added
- Added hardware performance profiles whose memory and parallelism limits follow the PC, with progress and warning banners for heavy work.
- Added a "?" help button to windows, and Add Ticker now pre-selects the list that is open.

### Changed
- RSI, EMA and MACD are now calculated in one sequential pass from the first bar. Earlier versions split long series into segments that ran in parallel, so values on long series can differ from those versions.
- A backtest whose indicator series do not fit the working memory budget of the performance profile is refused.
- Backtest results count the cancellations caused by a stale breach and state when the profit factor is infinite.
- The published specification documents are in English.

## [1.0.261202-2] - 2026-12-02

### Added
- Added hold-key axis scaling on the chart: hold Alt+1, Alt+2 or Alt+3 and drag to scale the horizontal axis, the vertical axis or both. Releasing the key restores the previous view.

## [1.0.261202-1] - 2026-12-02

### Added
- Added recorded trigger levels for stop and limit exits, and MCP disclosure of open positions, exit levels, paging and low-sample warnings.

### Fixed
- StandardDeviation now defaults to the population form, Yang-Zhang Period defaults to 20 (an explicitly stored Period is unchanged; only a YangZhangVolatility without a stored Period is affected), and registry defaults are guarded against instance defaults.
- A saved StandardDeviation setting without the IsPopulation value (saved before that option existed) is now read as the population form, so its values change. A setting that stores IsPopulation is unchanged.

## [1.0.261201-1] - 2026-12-01

### Fixed
- Ticker handling supports TSE 4-character alphanumeric stock codes, and metadata canonicalization is unified between C# and Python with legacy dot migration.

## [1.0.261130-1] - 2026-11-30

### Added
- Added chart Y/X-axis drag scaling, 2D pan, and an Auto Fit toggle.
- Added a strict screener-to-backtest condition bridge.
- Added backtest SideFrameBar offset unit and calendar period-end alignment.
- Added dtype checks to the data-quality report of verify_data, and a Slow test trait for slow and external-process tests.
- Added per-call payload suppression and responseFormat / maxResponseTokens options on MCP tools.
- Exposed nine indicator engines as ind_* functions in sa_evaluate_expressions (CalculatorVersion 11).

## [1.0.261129-2] - 2026-11-29

### Added
- Added six causal Smart Money Concepts indicators.
- Added cross-sectional metric and cross-tabulation calculators, relative Screener columns (percentile, quartile, sector Z), and options-based bulk ticker import with header skip and symbol column.
- Added four-edge chart axes with a crosshair date label on the bottom X-axis, and a LeftMargin layout setting.
- Added a read-only data-quality JSON report in verify_data.

## [1.0.261129-1] - 2026-11-29

### Fixed
- Three Line Break blocks are rebuilt on a replaced series, and index-chart views stay anchored after a symbol switch.

## [1.0.261128-1] - 2026-11-28

### Added
- Added low-confidence split warnings and simulation and universe disclosures to backtest results, partial-period flags to seasonality, an excludeOwn read option to the discussion tools, and a hash check of the fallback ONNX model.

### Fixed
- Indicators handle missing values and boundary input consistently.

### Security
- Restricted the training hyperparameters accepted over MCP, and bounded the Python IPC messages, pip arguments and downloads.

## [1.0.261127-2] - 2026-11-27

### Added
- Added native OHLCV, waveform, alignment and volume profile primitives to sa_evaluate_expressions (CalculatorVersion 10).
- Added sa_discussion_read waitForTurn.

## [1.0.261127-1] - 2026-11-27

### Added
- Added 20 DSL-based indicators and ten range-analysis, regression and curve drawing tools.

### Changed
- Tuned concurrency, ONNX sessions, chart rendering and data caches for better performance.

## [1.0.261126-2] - 2026-11-26

### Added
- Added Portfolios tab improvements (cash, amounts, toolbar, localization).
- Split the Skewness and Kurtosis indicators.

### Fixed
- Portfolio average cost is recalculated from open lots after a partial exit, and loading fails on an unknown stored transaction type.

## [1.0.261126-1] - 2026-11-26

### Added
- Added 57 chart pattern flag indicators (ChartPatterns56 engines).

## [1.0.261124-1] - 2026-11-24

First tagged release. It also contains the changes made before it.

### Added
- Added 19 Skia series primitive renderers (SeriesPrimitiveRendererRegistry), 12 single-series render modes (SeriesRenderStyleCatalog), and per-series style and visibility controls with live chart sync (SeriesStyleEditorAdapter).
- Added Oklab heatmap color space and ramp generation with chroma-preserving sRGB gamut mapping and WCAG AA 4.5:1 tile text contrast (HeatmapColorSpace).
- Added MCP opt-in progressive discovery (--progressive-discovery, sa_search_tools, sa_invoke_tool), result handle listing (sa_list_result_handles), compact defaults (--compact-defaults), MaxResponseTokens response budgets, and pagination on result handles.
- Upgraded sa_evaluate_expressions to CalculatorVersion 8 with multi-step arima_forecast, data-structure operations, and expanded math/finance functions.
- Added customizable POC color for Fixed Range Volume Profile / Time-at-Price indicators and ranking outputs (includeRanking, rankingLimit) on sa_calculate_volume_profile.
- Added OHLCV bar validation diagnostics (invalidBarCount, datasetIdentity), backtest sizing/sample-size advisories, and flags for unfinished seasonality periods and currency mismatches.
- Added startup read-only mode when the Data folder is not writable, partial workspace restore protection, Tab Window drag reordering, and configurable Layout:MaxPanelTabs / Layout:MaxTabReorderDistance settings.

### Changed
- Unified ticker symbol canonicalization and normalization (TickerSymbol.Canonicalize, TickerHelper.NormalizeTicker) with strict 4-digit ASCII Japanese stock -T suffixing and support for continuous futures (=F) and currency pairs (=X).
- Split the MCP technical toolset into technical (6 core tools) and technical-extended (10 specialized tools), with matching prompt filtering in McpPromptRegistry.
- Decoupled heatmap tile rendering via HeatmapDrawOperation, unified DrawingThemeContext.ScreenGeometryEpsilon, enforced StrictEnumValidator.TryParseStrict, and aligned Change / Change % calculations to the previous close.
- Removed the silent %TEMP%\StockAnalyzer\ fallback when Data cannot be created, restricted tab drops to the tab-strip row, and prevented drags from starting on close buttons.

### Fixed
- Fixed OHLCV screening column matching via OutputName, Change % calculation when the previous close is negative, RSI formula consistency between RsiOversoldCondition and SQL translation, and Portfolio P&L % headers.
- Prevented exceptions when redocking into a full panel, removed [ThreadStatic] Skia resource leaks in ReverseWatchCurveWindow, and hardened MCP JSON and cancellation boundaries.

### Removed & Deprecated
- Removed public LayoutConstants.MaxPanelTabs, MAX_TAB_REORDER_DISTANCE, and MAX_TABS_PER_PANEL in favor of LayoutSettings, and marked IndicatorType.ThreeLineBreakSignal obsolete (deregistered from IndicatorFactory).

### Security
- Replaced Python.Included with SHA-256 verified embedded CPython 3.13.17 (python-3.13.17-embed-amd64.zip) and get-pip.py bootstrap (pip >= 26.2.2) via PythonEmbeddedDistribution.
