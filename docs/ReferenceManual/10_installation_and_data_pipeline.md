# 10. Installation and Market Data Pipeline

This chapter describes what a release package contains, how the ticker list and the market data files are prepared, how the Python data scripts are used, and how ticker names, metadata units and invalid bars are handled. Every statement was derived from the program code of the scripts in `StockAnalyzer.Python/` and of the application.

---

## 1. What the release package does not contain

| Item | In the package? | Consequence |
|---|---|---|
| Application, MCP server and the Python scripts under `StockAnalyzer.Python/` | Yes | The scripts of section 3 are available next to the application. |
| `StockAnalyzer.Python/tickers.json` (the ticker list) | **No** | Not bundled in packages so overwrite upgrades preserve your ticker list. `StockAnalyzer.Python/tickers.example.json` (`["^GSPC"]`) ships as a template, and the GUI application creates `tickers.json` on first writable launch only when missing. See section 2. |
| Empty `Data/` folder layout (`Data/Daily/`, `Data/Weekly/`, `Data/Monthly/`, `Data/Metadata/`, `Data/Config/`, `Data/Templates/`, ...) | **Yes** | Created by build, publish, and release packaging (plus `Data/Drawings/` default icons) so headless tools see a complete folder tree before the GUI runs. |
| Market data Parquet files (`Data/Daily/*.parquet`, `Data/Weekly/*.parquet`, `Data/Monthly/*.parquet`, `Data/Metadata/*.meta.parquet`) | **No** | Without these files no symbol has bars yet. Create them with the scripts of section 3 (or GUI Sync), or copy the `Data/` folder of a previous installation. |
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
- When the GUI application starts with writable data storage and `tickers.json` does not exist yet, **the application creates the file with `["^GSPC"]`**. If `tickers.json` already exists (even if customized, empty, or invalid), startup never overwrites it.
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

For GUI **Update Automatically** / data sync on macOS and Linux, set `Python:PythonPath` in `StockAnalyzer.Avalonia/appsettings.json` (or `Data/Config/user_*.json` where supported) to the absolute path of `.venv/bin/python3` (see section 7).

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
| Backtest tools | Refuse to run when a stored bar of the symbol is invalid: the error `INVALID_ARGUMENT` names the symbol, the first invalid bar and its violation codes. The message advises checking `sa_get_symbol_coverage` and re-fetching the symbol's history. No automatic repair is made. |

### Cleaning of fetched rows

Before the check, the download changes some of the rows it has fetched:

1. A row without a date or without a close is dropped.
2. A missing open takes the close.
3. A missing high takes the larger of open and close, and a missing low takes the smaller.
4. A missing volume becomes 0.

When an open, high, low or volume had to be filled, a warning gives the number of affected rows and sample dates. Dropped rows are not reported.

Check `invalidBarCount` with `sa_get_symbol_coverage` before you run a backtest on a symbol.

---

## 7. Python interpreters

`Python:PythonPath` (document 01) names a Python interpreter in `appsettings.json`; the MCP server reads the `appsettings.json` in its own folder. The features do not treat it the same way:

| Feature | Interpreter when `PythonPath` is set and usable | `PythonPath` set but the file is missing | `PythonPath` not set |
|---|---|---|---|
| Application: `Update Automatically` / data sync (`RunUpdatePipelineAsync`) and other Python scripts | the configured file | ignored without a message: falls back as when unset, except that embedded Python installation is not offered | Windows: the embedded Python; macOS and Linux: probes embedded folder and falls back to `python3`, failing with `FileNotFoundException` unless `PythonPath` points to an existing executable (such as `.venv/bin/python3`) |
| Application: supervised training | the configured file | the same fallback; the run fails when the resulting file does not exist | Windows: the embedded Python; macOS and Linux: the run fails |
| Application: Python server (named pipe) | the configured file | error | Windows: the embedded Python, installed if needed; macOS and Linux: error |
| MCP server: supervised training (`sa_start_training`) | the configured file; it must be a full path without surrounding spaces or quotes | refused with `PYTHON_ENV_MISSING` | the embedded Python; refused when there is none (always on macOS and Linux) |
| Reinforcement learning (application and MCP server) | not used | not used | always the virtual environment `StockAnalyzer.Python/.venv` |

The interpreter needs the packages of the feature that runs it. Which Python runtime the application's in-process Python loads when `PythonPath` is set, and training on a real macOS or Linux machine, have not been verified.

---

## 8. Folders the MCP server needs

The MCP server never creates anything in the data folder. It requires the four market-data folders (`Data/Daily/`, `Data/Weekly/`, `Data/Monthly/`, and `Data/Metadata/`). Fresh release packages and source builds pre-create the `Data/` directory layout, while `StockAnalyzer.Python/tickers.json` is not bundled in packages:
- If `StockAnalyzer.Python/tickers.json` is present, the MCP server uses it as the registered ticker list (and fails closed with `DATA_UNAVAILABLE` if its JSON is unreadable).
- If `StockAnalyzer.Python/tickers.json` is absent on a fresh install or headless host, the MCP server starts normally without creating `tickers.json`, logs `The ticker registration list is absent (...)`, and falls back in-memory to scanning `Data/Daily/*.parquet` (returning an empty list when no Parquet files exist yet).
- If any of the four market-data folders is missing, data tools return empty results and the server logs `The data folder is incomplete (...)` to standard error; create the missing folders and restart the server.
