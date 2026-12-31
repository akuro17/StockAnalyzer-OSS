# 10. Installation and Market Data Pipeline

This chapter describes what a release package contains, how the ticker list and the market data files are prepared, how the Python data scripts are used, how ticker names, metadata units and invalid bars are handled, and how to display your first chart in the GUI after a fresh installation. Every statement was derived from the program code of the scripts in `StockAnalyzer.Python/` and of the application.

---

## 1. What the release package does not contain

| Item | In the package? | Consequence |
|---|---|---|
| Application, MCP server and the Python scripts under `StockAnalyzer.Python/` | Yes | The scripts of section 3 are available next to the application. |
| `StockAnalyzer.Python/tickers.json` (the ticker list) | **No** | Not bundled in packages so overwrite upgrades preserve your ticker list. `StockAnalyzer.Python/tickers.example.json` (`["^GSPC"]`) ships as a template, and the GUI application creates `tickers.json` on first writable launch only when missing. See section 2. |
| Empty `Data/` folder layout (`Data/Daily/`, `Data/Weekly/`, `Data/Monthly/`, `Data/Metadata/`, `Data/Config/`, `Data/Templates/`, ...) | **Yes** | Created by build, publish, and release packaging (plus `Data/Drawings/` default icons) so headless tools see a complete folder tree before the GUI runs. |
| Market data Parquet files (`Data/Daily/*.parquet`, `Data/Weekly/*.parquet`, `Data/Monthly/*.parquet`, `Data/Metadata/*.meta.parquet`) | **No** | Without these files no symbol has bars yet. Create them with the scripts of section 3 (or GUI Sync, see section 9), or copy the `Data/` folder of a previous installation. |
| User settings, templates, notes, drawings, portfolios | **No** | Files inside `Data/` are created when the application needs them. Copy the `Data/` folder of a previous installation to keep them. |

When you extract a new release package over an existing installation, `Data/` (only empty folders and default `Data/Drawings/` icons ship) and your existing `StockAnalyzer.Python/tickers.json` are preserved; however, `appsettings.json` **is** bundled in the package and will be overwritten, so back up and re-apply any custom `appsettings.json` changes (or place supported overrides under `Data/Config/user_*.json`, such as `Data/Config/user_mcpserver_settings.json`). Backing up these two items before replacing an installation is still recommended:

1. the `Data/` folder (market data, settings, notes, drawings, portfolios);
2. `StockAnalyzer.Python/tickers.json`.

---

## 2. The ticker list: `StockAnalyzer.Python/tickers.json`

The location is the `TickerListPath` setting (`MarketDataSettings`, default `StockAnalyzer.Python/tickers.json`, see document 01).

### Format

A JSON array of strings, one entry per symbol. Example (illustrative symbols):

```json
["^GSPC", "JPY=X", "AAPL", "7203-T"]
```

When the application reads the list it applies these rules in this order:

1. empty or white-space entries are skipped;
2. an entry that is not a safe plain file name is ignored with a warning in the log;
3. each remaining entry is written in the canonical form of section 4;
4. duplicates are removed (compared without regard to case) and the first occurrence keeps its position.

### Missing file

- Release packages, builds, and the open-source repository include `StockAnalyzer.Python/tickers.example.json` (`["^GSPC"]`) as a reference template and do **not** bundle `StockAnalyzer.Python/tickers.json`, so overwrite upgrades never replace your existing ticker list.
- When the GUI application starts with writable data storage and `tickers.json` does not exist yet, **the application seeds the file atomically (via `AtomicJsonFile` with `preserveBackup: true`, leaving no `.bak`/`.tmp` files) using `TickerListDefaults.CreateDefaultList()` (`["^GSPC"]`)**, even when `Data/Daily/*.parquet` files already exist on disk. If `tickers.json` already exists (even if customized, empty, or invalid), startup never overwrites it. To add or manage symbols permanently in the ticker list, edit `StockAnalyzer.Python/tickers.json` (or sync/register via the GUI) rather than placing `.parquet` files into `Data/Daily/` alone.
- The directory scan of `Data/Daily/` (every `*.parquet` file name becomes a symbol) is used only when the list file does not exist or cannot be read at the time `GetAvailableTickersAsync` is called.
- `update_daily.py` reads the same file (`tickers.json` in the same folder as the script). If the file does not exist, `update_daily.py` falls back to `["^GSPC"]`. Use `--ticker` to update a specific symbol (section 3).

---

## 3. The Python data pipeline

### Requirements

Python 3.10 or newer (the scripts use `X | None` type annotations) with the packages listed (with pinned versions) in `StockAnalyzer.Python/requirements.txt`: `yfinance`, `pandas`, `polars`, `pyarrow` (and `setuptools`, `wheel`).

On Ubuntu 24.04+ / Debian 12+ and other PEP 668 distributions, system Python refuses `pip install` with `externally-managed-environment`. Create and use a virtual environment instead:

```bash
cd StockAnalyzer.Python
python3 -m venv .venv
source .venv/bin/activate
python -m pip install -r requirements.txt
```

(On Windows PowerShell: `py -3 -m venv .venv`, `.venv\Scripts\Activate.ps1`, `python -m pip install -r requirements.txt`.)

For GUI **Update Automatically** / data sync on macOS and Linux, set `Python:PythonPath` in `StockAnalyzer.Avalonia/appsettings.json` (see section 7) or activate/create `StockAnalyzer.Python/.venv` before launch. `Python:PythonPath` is read **only** from `appsettings.json`: user overrides under `Data/Config/user_*.json` are filtered per feature by `McpServerComposition` (`McpServer:` / `McpLimits:` in `user_mcpserver_settings.json`) and are ignored for `Python:PythonPath`.

Run every command below from the `StockAnalyzer.Python` folder. The scripts write below the folder `Data/` that sits next to `StockAnalyzer.Python/`: daily bars to `Data/Daily/{ticker}.parquet`, metadata to `Data/Metadata/{ticker}.meta.parquet`. The environment variable `SA_DATA_ROOT` replaces the daily folder used by `update_daily.py` (the metadata folder it updates is then the sibling folder `Metadata`); `verify_data.py` always reads `Data/Daily/`. Weekly and monthly files are generated by the application itself (`TimeFrameParquetGenerator`); no script creates them.

### The scripts

| Script | Purpose |
|---|---|
| `update_pipeline.py` | The entry point the application starts to update market data. It runs `update_metadata.py` (only with `--force-metadata`) and then `update_daily.py` (unless `--skip-daily`) and reports progress. |
| `update_daily.py` | Downloads daily bars from Yahoo Finance (through `yfinance`) and merges them into `Data/Daily/{ticker}.parquet`. |
| `update_metadata.py` | Downloads the fundamentals of one symbol and writes `Data/Metadata/{ticker}.meta.parquet`. Also migrates legacy file names (section 4). |
| `verify_data.py` | Reports the schema, the row count, the date range and the number of invalid bars of one daily file (section 6). |

#### `update_pipeline.py`

| Argument | Meaning |
|---|---|
| `--ticker`, `-t` | One symbol, or several separated by commas. Default: every symbol of the ticker list. |
| `--force-metadata` | Also refresh the metadata first (default: metadata is not refreshed). |
| `--impute-missing` | Passed to `update_metadata.py` (see below). |
| `--skip-daily` | Skip `update_daily.py`. |
| `--delay` | Seconds to wait between downloads (passed to `update_daily.py`). |
| `--start-period` | Years of history for a symbol that has no stored bars (default 5). |
| `--full-history` | Download the maximum history for a symbol that has no stored bars. |
| `--force-period` | Download the `--start-period` range again even when bars are stored. |
| `--timeout` | Seconds allowed for each step (a positive number). |

#### `update_daily.py`

| Argument | Meaning |
|---|---|
| `--ticker`, `-t` | One symbol, or several separated by commas. Default: the ticker list. A bare 4-character Japanese code such as `7203` or `285A` gets the suffix `-T`. |
| `--delay` | Seconds to wait between downloads. |
| `--start-period` | Years of history to download when no bars are stored (default 5). The range starts on January 1 of (current year minus this number). |
| `--full-history` | Download the maximum history (`period="max"`) when no bars are stored. |
| `--force-period` | Download the range again even when bars are stored (see below). |

#### `update_metadata.py`

| Argument | Meaning |
|---|---|
| `--ticker`, `-t` | The symbol to refresh. Required, except together with `--migrate-legacy-dots`. |
| `--impute-missing` | Fill missing provider values with values estimated from other fields. Default: off. |
| `--migrate-legacy-dots` | Rename legacy metadata files that use `.` in the name (section 4). Dry run unless `--apply` is given. |
| `--apply` | Perform the renames of `--migrate-legacy-dots`. |
| `--merge-conflicts` | When both the dotted and the canonical file exist, merge them (default: leave the canonical file untouched). |
| `--exclude` | Comma-separated symbols that `--migrate-legacy-dots` skips. |
| `--keep-legacy-dots` | Keep the dotted file after it was migrated or merged. |

#### `verify_data.py`

`python verify_data.py AAPL` prints the schema, a check of every expected column type (`date` as Date, `open`, `high`, `low`, `close` as Float32, `volume` as Int64), the row count, the date range and the number of invalid bars of `Data/Daily/AAPL.parquet`. With `--json-diagnostics` it prints one JSON object instead and the exit code is 1 when the object reports an error.

### What `update_daily.py` does with stored bars

Behaviour checked by running the update function against a fake provider and a temporary data folder:

| Situation | Behaviour |
|---|---|
| No bars stored | Downloads from January 1 of (current year minus `--start-period`), or the whole history with `--full-history`. |
| Bars stored, no `--force-period` | Downloads only from the day **after the last stored date**. Stored bars are never downloaded again. **`--full-history` has no effect** in this case. |
| Bars stored, `--force-period` (without `--full-history`) | Downloads from January 1 of (current year minus `--start-period`). Every downloaded bar replaces the stored bar of the same date. Stored bars that are **older** than that start date are kept unchanged. The file stays sorted, without duplicate dates. |
| Bars stored, `--force-period` **with** `--full-history` | Downloads the whole history the provider returns. Every downloaded bar replaces the stored bar of the same date. Stored bars older than the first bar the provider returns are kept. No duplicate dates. |

Corporate-action handling: when the downloaded bars show a stock split that the stored file has not recorded, the script replaces the whole stored span instead (the split re-sync); the file is left unchanged when the re-synced file fails its validation.

### A bar of a day that is still open

The script has no step that removes the bar of the current day. It stores every bar the provider returns, including the bar of a day that is still open when the provider returns one for it. A normal update does not repair such a bar, because the next normal update starts on the following day. To replace it with the final bar, run the update again after the market has closed with `--force-period`:

```
python update_daily.py --ticker AAPL --force-period
```

`--force-period` downloads the range again (see the table above), so a short `--start-period` makes the run smaller. Do not edit the Parquet file by hand.

### Examples

```
python update_pipeline.py --ticker AAPL
python update_pipeline.py --ticker AAPL,7203 --force-metadata
python update_daily.py --ticker JPY=X --full-history
python update_metadata.py --ticker AAPL
python verify_data.py AAPL
```

### Rate-Limit, Timeout & `SA_WARN:` Handling (`data_provider.py` / `update_pipeline.py`)

- Every Yahoo Finance request (`yf.download` and `Ticker.history`) enforces `DEFAULT_REQUEST_TIMEOUT_SECONDS = 20.0`. Caller-supplied `--delay` values are validated to finite `[0.0, 60.0]` seconds (`0.0` or invalid skips sleeping; values above `60.0` clamp with a warning).
- HTTP `429` (`YFRateLimitError`, status `429`, thread-scoped `yfinance` log records, or fresh `yf.shared._ERRORS`) aborts retries immediately and blocks original-spelling (`BRK.B` -> `BRK-B`), `^` index, `fast_info`, and `history(period="5d")` fallbacks. Bounded non-429 retries use $w_k = \min(10.0, 2.0 \cdot 2^k \cdot U_k),\ U_k \sim \mathcal{U}(0.8, 1.2)$.
- `data_provider.py` emits structured warnings (`SA_WARN:YAHOO_RATE_LIMIT`, `SA_WARN:YAHOO_TIMEOUT`, `SA_WARN:YAHOO_EMPTY_AFTER_RETRY`) on `stderr`; `update_pipeline.py` forwards `SA_WARN:` lines verbatim on `stderr` without adding `[script_name]`, and `PythonService.TryParseSaWarn` promotes them to `LogLevel.Warning`. On HTTP 429, pause sync and retry later with a higher `--delay` or single `--ticker`.

---

## 4. Canonical ticker form

The canonical form of a symbol is: trimmed, upper case, with every `.` replaced by `-`. Examples: `7203.T` becomes `7203-T`; `brk.b` becomes `BRK-B`.

- The scripts also append `-T` to a bare 4-character Japanese code (a digit followed by three digits or upper-case letters, such as `7203` or `285A`).
- A symbol is validated **before** it is converted to the canonical form, and the converted result is validated again. A symbol that fails either check is rejected.
- In a request to the data provider, a trailing `-` suffix of one to three letters is sent with a `.` (`7203-T` is requested as `7203.T`). Some names contain the hyphen themselves (the share class `BRK-B`), so when the dotted spelling returns nothing (no daily bars, or for metadata no `shortName`), the script tries the hyphenated spelling once. If that also returns nothing, it tries the dotted spelling with a leading `^` (index symbols) once.
- Parquet file names use the canonical form: `Data/Daily/7203-T.parquet`, `Data/Metadata/7203-T.meta.parquet`.
- A leading `^` (index symbols such as `^GSPC`) and a `=` (currency pairs such as `JPY=X`) are kept.
- When a file with the old dotted name exists (for example `7203.T.parquet`), the scripts still find it: a lookup tries the canonical name, the name with and without the leading `^`, and the `.` / `-` spellings of both.
- **Daily files** are renamed by the update itself: after a successful update of a symbol the file is written under the canonical name and the dotted file is removed (the removal is best effort).
- **Metadata files** can be renamed in bulk:

```
python update_metadata.py --migrate-legacy-dots           # dry run: lists what would happen
python update_metadata.py --migrate-legacy-dots --apply   # performs the renames
```

  Only the folder `Data/Metadata/` is scanned. If both the dotted and the canonical file exist, the canonical file is protected and the dotted file is skipped, unless `--merge-conflicts` is given.

- **Atomic writes**: `update_daily.py` (daily files, and the metadata file it rewrites for the 52-week values) and `update_metadata.py` write the new content to a temporary file next to the target (the file name plus `.tmp`) and then replace the target with `os.replace`. A failed update therefore leaves the previous file in place. The old dotted file is removed only after the new file is in place.

---

## 5. Metadata units and `metadata_version`

A metadata file holds one row per symbol. Twelve columns hold **percentages** and are stored with a version marker in the integer column `metadata_version`:

| Column | Column | Column |
|---|---|---|
| `return_on_equity` | `return_on_assets` | `gross_margins` |
| `operating_margins` | `profit_margins` | `short_percent_of_float` |
| `held_percent_insiders` | `held_percent_institutions` | `revenue_growth` |
| `earnings_growth` | `payout_ratio` | `dividend_yield` |

| `metadata_version` | Meaning of the twelve columns | What the application does when it reads the file |
|---|---|---|
| 2 or higher | percentage points (`8.0` means 8 percent) | uses the values as stored |
| 1, or the column is missing or empty | ratios (`0.08` means 8 percent) | multiplies the values by 100 |

- The application writes version 2 whenever it saves a metadata file.
- `update_metadata.py` writes the values as the provider returns them (ratios, without conversion) and **does not write `metadata_version`**: the column is never carried over from an existing file. A file written by the script is therefore read as version 1 and shown correctly.
- Therefore never copy the `metadata_version` column, or the twelve columns alone, from one file to another: a value in the wrong scale is displayed 100 times too small or 100 times too large.
- All other numeric columns (for example `debt_to_equity`) are not scaled by the version.
- **`metadata_last_updated`** is a timestamp without a time zone, stored with microsecond precision (Parquet `Timestamp(us)`, not UTC-adjusted). `update_metadata.py` writes the UTC time of the fetch. When the application reads a metadata file whose value is null, it does not fill it in and does not write the file back.
- A file written by an older version can hold this column as an all-null integer or null-typed column. It is rewritten with the timestamp type the next time `update_metadata.py`, the legacy-dot migration or the 52-week refresh of `update_daily.py` writes the file; there is no bulk conversion. A value that is not null is never converted.
- When `update_metadata.py` refreshes a file it keeps every column that is not provider-managed (the user columns such as `tag`, notes, reminders, strategy prices and flags) from the existing file, using the first row. `tag` is stored as text.

### Storage precision & non-finite Fail-Closed guard (`Float32` contract)

- Daily/Weekly/Monthly Parquet price columns use IEEE-754 binary32 (`float`) storage: absolute representation bound $|\operatorname{fl}_{32}(x) - x| \le 2^{e-24}$ (relative bound $2^{-24} \approx 5.960 \times 10^{-8}$; illustrative magnitudes: $\approx 1.526 \times 10^{-5}$ near `258.5`, $\approx 2.441 \times 10^{-4}$ across `4096..8192`, $\approx 1.953 \times 10^{-3}$ near `39000`; integers up to $2^{24}$ are exact).
- `DuckDbParquetReadHelper.ReadRequiredPriceDecimal` and `ReadRequiredVolumeInt64` validate every read: `null`/`DBNull` on required columns, `NaN`/`±Infinity`, price $|x| \ge 7.9 \times 10^{27}$, and volume outside `[long.MinValue, 2^63)` throw `InvalidDataException` immediately (`ParquetDataService` propagates it as `DATA_UNAVAILABLE` without faulting pooled read-only leases). Null `open`/`high`/`low`/`volume` keep explicit row imputation rules while non-finite floats never fall back.

---

## 6. Invalid OHLCV bars

A stored bar is **invalid** when it breaks at least one of these rules. The code names are the violation codes shared by the scripts and the application (`candle_invariant_contract.json`):

| Code | The bar is invalid when |
|---|---|
| `HighBelowLow` | high < low |
| `HighBelowOpen` | high < open |
| `HighBelowClose` | high < close |
| `LowAboveOpen` | low > open |
| `LowAboveClose` | low > close |
| `NegativeVolume` | volume < 0 |
| `NonPositivePrice` | open, high, low or close is 0 or negative; a missing or non-finite open, high, low, close or volume is reported with this code too |

How each step treats an invalid bar:

| Step | Treatment |
|---|---|
| Download (`update_daily.py`) | Checks the bars it has just fetched, after the cleaning described below this table. Logs a warning for the first 5 invalid bars of the batch (date, open, high, low, close, volume, reasons) and a count for the rest. The check **keeps every row** ("stored as fetched"); it repairs and removes nothing. |
| `verify_data.py` | Prints `Invalid OHLCV bars: N` for the whole stored file. |
| MCP tool `sa_get_symbol_coverage` | Reports `invalidBarCount` per time frame and `firstInvalidBarDate` (the oldest invalid bar). |
| Backtest tools | Enforce full-history Fail-Closed across the entire stored series of the symbol (even when an invalid bar lies outside `startDate..endDate`): the error `INVALID_ARGUMENT` names the symbol, the first invalid bar, its OHLCV values and violation codes, and advises calling `sa_get_symbol_coverage` (`CoverageHint`) then re-fetching or excluding symbols with persistent upstream OHLCV defects. Note: `CandleInvariant.DiagnoseSeries` exempts `=F` continuous futures from `NonPositivePrice` only; `BacktestInput` keeps strict structural and positivity invariants without automatic repair. |

### Cleaning & Remediation of fetched rows

Before the check, the download changes some of the rows it has fetched:

1. A row without a date or without a close is dropped.
2. A missing open takes the close.
3. A missing high takes the larger of open and close, and a missing low takes the smaller.
4. A missing volume becomes 0.

When an open, high, low or volume had to be filled, a warning gives the number of affected rows and sample dates. Dropped rows are not reported.

Check `invalidBarCount` and `firstInvalidBarDate` with `sa_get_symbol_coverage` before you run a backtest on a symbol. If an intraday partial bar or a later provider volume revision leaves an invalid bar on disk, re-run `update_daily.py --ticker <SYMBOL> --force-period` after market close (or exclude the symbol if upstream Yahoo data remains defective).

---

## 7. Python interpreters

`Python:PythonPath` (document 01) names a Python interpreter in `appsettings.json`; the MCP server reads the `appsettings.json` in its own folder. The features do not treat it the same way:

| Feature | Interpreter when `PythonPath` is set and usable | `PythonPath` set but the file is missing | `PythonPath` not set |
|---|---|---|---|
| Application: market data sync (`RunUpdatePipelineAsync` / GUI Sync) | the configured file (probed for `yfinance`, `pandas`, `polars`, `pyarrow` and executed directly without `pip`) | refused immediately (`ConfiguredPythonPathInvalid`; GUI shows setup guidance without opening `Sync Progress` and never falls back to `python3`) | Windows: only the embedded Python (automatic setup offered); macOS and Linux: probes (1) embedded CPython (`python3`), (2) `VIRTUAL_ENV` (`bin/python3` -> `bin/python`), (3) bundled `StockAnalyzer.Python/.venv` (`bin/python` -> `bin/python3`), and (4) `PATH` `python3` — proceeds if all four sync packages are installed, otherwise shows setup guidance without running `pip` on PEP 668 system Python (note: **Configure Manually** guidance from `ManualPipCommands.cs` prints shell `pip` commands that require an active venv on PEP 668 Linux) |
| Application: Windows supervised training and other legacy Python scripts | the configured file | ignored without a message: falls back as when unset, except that embedded Python installation is not offered | Windows: the embedded Python; macOS and Linux: probes embedded folder, `VIRTUAL_ENV`, bundled `StockAnalyzer.Python/.venv`, and `PATH` `python3`, failing unless an executable with required packages exists |
| Application: non-Windows GUI supervised training | strict configured absolute path; no pythonnet initialization or installation | refused with Settings/restart guidance; no fallback | existing locator order: embedded, VIRTUAL_ENV, bundled .venv, PATH python3; requires preinstalled training-framework packages |
| Application: Python server (named pipe) | the configured file | error | Windows: the embedded Python, installed if needed; macOS and Linux: error |
| MCP server: supervised training (`sa_start_training`) | the configured file; it must be a full path without surrounding spaces or quotes | refused with `PYTHON_ENV_MISSING` | the embedded Python; refused when there is none (always on macOS and Linux) |
| Reinforcement learning (application and MCP server) | not used | not used | always the virtual environment `StockAnalyzer.Python/.venv` |

**Settings > Python** edits only `Python:PythonPath` in the GUI application-folder `appsettings.json`. The card distinguishes the startup setting from the saved/draft value for the next restart. Apply/OK does not change running Python or restart the app. Leave blank to clear (JSON null, bound as empty/unset by .NET 8); enter a full existing path without quotes or surrounding spaces otherwise. File existence does not prove execute permission, version, ABI or package readiness. Windows training keeps its legacy initialization/fallback behavior.

**Application-package updates can overwrite appsettings.json. Keep a copy of the Python path and reapply it after updating StockAnalyzer.** This is not a claim about the separate Python library-update command. If saving the path succeeds but the update-confirmation preference fails, the page reports partial success: the path remains saved, and only the still-unsaved preference is retried or discarded. Configuration conflicts require closing/reopening Settings; malformed or inaccessible originals are never replaced with a default file.

The interpreter needs the packages of the feature that runs it. Which Python runtime the application's in-process Python loads when `PythonPath` is set, and training on a real macOS or Linux machine, have not been verified.

---

## 8. Folders the MCP server needs

The MCP server never creates anything in the data folder. It requires the four market-data folders (`Data/Daily/`, `Data/Weekly/`, `Data/Monthly/`, and `Data/Metadata/`). Fresh release packages and source builds pre-create the `Data/` directory layout, while `StockAnalyzer.Python/tickers.json` is not bundled in packages:
- If `StockAnalyzer.Python/tickers.json` is present, the MCP server uses it as the registered ticker list (and fails closed with `DATA_UNAVAILABLE` if its JSON is unreadable).
- If `StockAnalyzer.Python/tickers.json` is absent on a fresh install or headless host, the MCP server starts normally without creating `tickers.json`, logs `The ticker registration list is absent (...)`, and falls back in-memory to scanning `Data/Daily/*.parquet` (returning an empty list when no Parquet files exist yet).
- If any of the four market-data folders is missing, data tools return empty results and the server logs `The data folder is incomplete (...)` to standard error; create the missing folders and restart the server.

---

## 9. Quick Start: Displaying Your First Chart in the GUI

This section summarizes the end-to-end GUI flow from a fresh installation (with no pre-existing `Data/` Parquet files) to displaying and switching charts.

1. **First launch**:
   - Start `StockAnalyzer.Avalonia`. When the installation folder is writable and `StockAnalyzer.Python/tickers.json` does not exist yet, startup creates it with `["^GSPC"]`.
   - When no `Data/Config/default_workspace.json` exists yet, the default layout opens with the **Tickers** tab on the left panel, **Data** on the right panel, and **Portfolio** on the bottom panel. Until market data Parquet files exist for the selected symbol, the central chart displays `No Data Loaded`.
2. **Prepare Python before GUI sync (macOS and Linux)**:
   - On Windows, the first sync offers automatic setup of the embedded Python environment.
   - On macOS and Linux, create the virtual environment in `StockAnalyzer.Python/.venv` and install `requirements.txt` as shown in section 3 (auto-discovered after embedded CPython and `VIRTUAL_ENV`), or set `Python:PythonPath` in `appsettings.json` (section 7) before running GUI sync. If the interpreter or any of `yfinance`, `pandas`, `polars`, or `pyarrow` is missing, GUI sync stops before opening **Sync Progress** and shows setup instructions instead.
3. **Add and download a ticker in the GUI**:
   - Open **Tools > Add Ticker** from the top menu bar (or right-click inside the **Tickers** panel and choose **Add Ticker**).
   - Type a ticker symbol (for example `AAPL`) in **Search by symbol...** and click **Add** (or press `Enter`). The symbol is registered in `StockAnalyzer.Python/tickers.json` immediately.
   - **Sync Progress** opens and starts downloading daily bars and company metadata automatically when **Auto-Start Sync** is checked (otherwise click **Start Sync**), then builds weekly and monthly Parquet files.
   - Wait until the row status reaches `Completed` and the bottom status reads `Sync completed successfully.`, then click **Close**. If an item fails (`Error`), hover the **Status** cell or check the **Error Details** box at the bottom of **Sync Progress** (and **Tools > Diagnostic Logs** for full logs).
4. **Display and switch charts**:
   - **Header search box**: Type or select a symbol in **Search by symbol...** in the top bar (press `Enter` or select a dropdown item) to load that symbol's chart automatically. Click **Load** to reload the currently selected symbol.
   - **Tickers tab**: Click any symbol row in the left-side **Tickers** panel to switch the chart to that symbol immediately.
   - **Chart controls**: Use the chart-type dropdown (**Candlestick**, etc.), timeframe buttons (**D**, **W**, **M**), and period presets (**3M**–**ALL**) in the top bar to change the displayed view.
5. **If you downloaded data via CLI scripts (section 3) while the app was closed**:
   - Launch `StockAnalyzer.Avalonia` (or select the symbol in **Search by symbol...** / **Tickers**, or click **Load**) to render the stored bars. Note that standalone `update_daily.py` writes only `Data/Daily/`; run a GUI sync or use **Regenerate** in the Ticker Dashboard **History** tab when weekly/monthly Parquet regeneration is needed.

---

## 10. Manual History Editing and Optional `StockAnalyzer.StorageBroker`

In addition to automated sync, you can inspect, edit, insert, save, restore, and regenerate stored Daily (`D1`) bars directly from the GUI (**Ticker Dashboard > History** tab; see the GUI workflow documentation in `add-ticker-and-sync.md`).

### Standard Local Desktop Mode (Default)

When `StorageBroker:Enabled` is `false` and no `Data/Config/storage_authority.json` managed-authority marker exists:
- **Save** stages edited/inserted Daily bars via DuckDB temp tables and swaps `Data/Daily/{symbol}.parquet` atomically (`AtomicReplaceWithRetry`), updates `Data/Weekly/` and `Data/Monthly/` on a best-effort basis, reconciles `Data/Quarantine/ohlc_quarantine.json`, and updates `Data/Config/user_series_registry.json` metadata when the symbol is a registered user series.
- Before replacing live files, StockAnalyzer writes reversible per-symbol backup files (`.sa_undo` and `.sa_undo.json`). Clicking **Restore** discards unsaved edits if any are pending, or restores the saved pre-edit `D1`/`W1`/`MN1` snapshot when the grid is clean.

### Optional Managed Broker Mode (`StockAnalyzer.StorageBroker`, Windows)

For environments that keep `Data/` read-only to ordinary user sessions and centralize writes behind a dedicated Windows service:
- **Host executable**: `StockAnalyzer.StorageBroker` runs interactively (`--run`) or as a Windows Service (`--service`), reading `broker_settings.json` (or `--config <path>`) and supporting overrides `--endpoint <name>`, `--managed-root <path>`, `--broker-root <path>`, and `--logical-root-id <id>`.
- **Isolation & consent**: Exposes a local-only named pipe (`PIPE_REJECT_REMOTE_CLIENTS`). Manual history edits require an elevated (`High-IL`) UAC confirmation prompt (`--confirm-history-transaction`), whereas authorized batch ingestion (`update_pipeline.py` / `update_daily.py --candidate-output-dir <dir>`) writes candidate Parquet files to an isolated staging directory for Class B broker publication while preserving `UserSeriesGuard` protection.
- **Operator recovery**: If a commit is interrupted during target publication and the broker enters recovery-fenced state, run recovery from an elevated Administrator session:

```bash
StockAnalyzer.StorageBroker --recover --transaction-id <id> --action <rollback|complete>
```

> [!NOTE]
> The MCP server (`StockAnalyzer.McpServer`) never embeds or accesses `StockAnalyzer.StorageBroker`, never invokes UAC consent, and never modifies historical OHLCV Parquet files.
