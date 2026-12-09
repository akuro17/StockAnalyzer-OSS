# Changelog

All notable changes to this project will be documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/) and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- MCP server setting HostMemoryShareRatio in appsettings.json (0.1 to 1.0, default 0.5): the share of the performance profile's memory budget and parallelism that the read-only MCP host uses.
- The supervised training sample limit now follows the PC: for the shapes whose memory was measured (up to 5 channels and 60 bars, LightGBM or LSTM, default or smaller model, no pretraining, fixed z-score, ensemble or CPCV) the automatic value rises up to 40,000 with the memory budget of the performance profile; other training keeps 10,000. A value set by hand is accepted up to a safe limit of the PC. Settings > Training Wizard shows these figures, and the Training Wizard shows the limit of the current settings with warnings. The MCP sandbox uses the same rules (`--enable-execution` reads the two settings files at start-up). Reinforcement learning is unchanged, except that the MCP single-ticker run now applies lowered user values.
- Added 19 Skia series primitive renderers (SeriesPrimitiveRendererRegistry), 12 single-series render modes (SeriesRenderStyleCatalog), and per-series style and visibility controls with live chart sync (SeriesStyleEditorAdapter).
- Added Oklab heatmap color space and ramp generation with chroma-preserving sRGB gamut mapping and WCAG AA 4.5:1 tile text contrast (HeatmapColorSpace).
- Added MCP opt-in progressive discovery (--progressive-discovery, sa_search_tools, sa_invoke_tool), result handle listing (sa_list_result_handles), compact defaults (--compact-defaults), MaxResponseTokens response budgets, and pagination on result handles.
- Upgraded sa_evaluate_expressions to CalculatorVersion 11 with multi-step arima_forecast, data-structure operations, native OHLCV, waveform, alignment and volume profile primitives, expanded math/finance functions, and 264 indicator engines exposed as ind_* functions (1,051 total DSL functions).
- Added six causal Smart Money Concepts indicators, 57 chart pattern flag indicators (ChartPatterns56 engines), 20 DSL-based indicators, split Skewness and Kurtosis indicators, and ten range-analysis, regression and curve drawing tools.
- Added chart Y/X-axis drag scaling, 2D pan, an Auto Fit toggle, four-edge axes with a crosshair date label on the bottom X-axis, and a LeftMargin layout setting.
- Added cross-sectional metric and cross-tabulation calculators, relative Screener columns (percentile, quartile, sector Z), a strict screener-to-backtest condition bridge, and options-based bulk ticker import with header skip and symbol column.
- Added backtest SideFrameBar offset unit and calendar period-end alignment, recorded trigger levels for stop and limit exits, and MCP disclosure of open positions, exit levels, paging and low-sample warnings.
- Added a read-only data-quality JSON report with dtype checks in verify_data, and a Slow test trait for slow and external-process tests.
- Added Portfolios tab improvements (cash, amounts, toolbar, localization) and sa_discussion_read waitForTurn with per-call payload suppression and responseFormat / maxResponseTokens options on MCP tools.
- Added customizable POC color for Fixed Range Volume Profile / Time-at-Price indicators and ranking outputs (includeRanking, rankingLimit) on sa_calculate_volume_profile.
- Added OHLCV bar validation diagnostics (invalidBarCount, datasetIdentity), backtest sizing/sample-size advisories, and flags for unfinished seasonality periods and currency mismatches.
- Added startup read-only mode when the Data folder is not writable, partial workspace restore protection, Tab Window drag reordering, and configurable Layout:MaxPanelTabs / Layout:MaxTabReorderDistance settings.

### Changed
- A backtest whose indicator series do not fit the working memory budget of the performance profile is refused with a resource error.
- Required Python packages are checked in one process at startup, and rebalance backtests and higher-timeframe comparisons load their data in parallel.
- A supervised training run with a raised limit (more than 10,000 samples, or a tensor limit above 256 MiB) whose estimated memory exceeds the profile budget runs alone; another training waits, and waiting does not count toward the 120-minute limit.
- A queued supervised training shows that it is waiting and then `Starting` once it is admitted (also as the `stage` of `sa_get_training_status`). The Training Wizard names the setting that holds the sample limit down, and warns when even the lowest limit of 10,000 does not fit it.
- Compatibility: an older version cannot load training limits above 256 MiB or 10,000 samples and then refuses to start training until they are lowered or the file is removed; it also rejects the analysis of a model with more than 10,000 samples in one period.
- Unified ticker symbol canonicalization and normalization (TickerSymbol.Canonicalize, TickerHelper.NormalizeTicker) with strict 4-digit ASCII Japanese stock -T suffixing and support for continuous futures (=F) and currency pairs (=X).
- Split the MCP technical toolset into technical (6 core tools) and technical-extended (10 specialized tools), with matching prompt filtering in McpPromptRegistry.
- Decoupled heatmap tile rendering via HeatmapDrawOperation, unified DrawingThemeContext.ScreenGeometryEpsilon, enforced StrictEnumValidator.TryParseStrict, and aligned Change / Change % calculations to the previous close.
- Removed the silent %TEMP%\StockAnalyzer\ fallback when Data cannot be created, restricted tab drops to the tab-strip row, and prevented drags from starting on close buttons.

### Fixed
- StandardDeviation now defaults to the population form, Yang-Zhang Period defaults to 20 (an explicitly stored Period is unchanged; only a YangZhangVolatility without a stored Period is affected), and registry defaults are guarded against instance defaults.
- Ticker handling supports TSE 4-character alphanumeric stock codes, and metadata canonicalization is unified between C# and Python with legacy dot migration.
- Portfolio average cost is recalculated from open lots after a partial exit, and loading fails on an unknown stored transaction type.
- Three Line Break blocks are rebuilt on a replaced series, and index-chart views stay anchored after a symbol switch.
- Fixed OHLCV screening column matching via OutputName, Change % calculation when the previous close is negative, RSI formula consistency between RsiOversoldCondition and SQL translation, and Portfolio P&L % headers.
- Prevented exceptions when redocking into a full panel, removed [ThreadStatic] Skia resource leaks in ReverseWatchCurveWindow, and hardened MCP JSON and cancellation boundaries.
- The main output series of 37 indicators (ADX, Donchian, Keltner, Jarque-Bera and others) is now listed under the indicator name and is the default; before, only their secondary series were listed, so choosing ADX evaluated +DI. Saved conditions keep the series they name. MCP screener and backtest conditions that omit outputSeriesName now use the main series, which also changes their runFingerprint; sa_calculate_indicators returns the main series first.
- Saved conditions and registered period drivers and source indicators are not migrated: each keeps reading the output series it stored, so results do not change. A driver or source indicator saved earlier on +DI can still be named "ADX(14)", the same text as a new one on ADX; re-register or rename it to tell them apart.
- SMI no longer leaves a series of 20 or 21 bars (with the default periods) completely empty, which made the values at bars 20 and 21 depend on how many bars followed them. The minimum is now what the first value needs (Period + Smooth1 + Smooth2 - 2); the formula and the values of series of 22 bars or more are unchanged, and the signal line starts where it did.
- The ghost projection font size box of the chart settings offers 8 to 48, the range that is saved; before, a size above 32 could not be entered and a stored one was shown as 32.
- MCP sandboxed training now uses Python:PythonPath of appsettings.json when it is set. A set path that is missing or is not a full file path is refused instead of falling back to the embedded Python, and a configured interpreter without the training packages makes the job fail.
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
- Filed consecutive dividend years with no usable history are now reported as incomplete instead of 0, and a dividend or profit year streak that is cut off by the start of the stored history is treated as a lower bound in comparisons.
- MESA and FAMA values change: the Burg recursion that estimates the cycle used the wrong lag.
- A missing high or low from the data provider is filled from the open and close of the bar, not from the close alone; rows already stored are not rewritten. Infinite prices are reported as invalid bars, and an unreadable tickers.json no longer stops the daily update.
- Saving ticker metadata with empty values keeps the column types, and concurrent saves no longer share one temporary file.
- Note search treats quotes and search operators as plain text.
- Extreme values on a log scale are clamped, a damaged PNG no longer overflows the metadata writer, and several chart renderers no longer create native paint resources on every frame.
- A portfolio write that fails while the files are being swapped keeps its backup.
- Python startup on Linux and macOS finds the active virtual environment, and file locks are recognised on macOS.

### Removed & Deprecated
- Removed public LayoutConstants.MaxPanelTabs, MAX_TAB_REORDER_DISTANCE, and MAX_TABS_PER_PANEL in favor of LayoutSettings, and marked IndicatorType.ThreeLineBreakSignal obsolete (deregistered from IndicatorFactory).
- Removed the unused ChartOptions section of appsettings.json and the unused StockAnalyzer.Generators project.

### Security
- user_mcpserver_settings.json can change only an allowed set of settings.
- Note attachment file names with path segments and locale paths outside their folder are refused, and ticker import reads a bounded file size.
- Python package and module names are validated and passed as separate arguments, and the Python pipe is limited to the current user on Linux and macOS.
- Replaced Python.Included with SHA-256 verified embedded CPython 3.13.17 (python-3.13.17-embed-amd64.zip) and get-pip.py bootstrap (pip >= 26.2.2) via PythonEmbeddedDistribution.
