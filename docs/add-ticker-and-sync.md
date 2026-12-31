# Adding Tickers and Syncing Market Data

This guide explains how to add stock tickers to StockAnalyzer using Tools > Add Ticker and download their historical price data and company information in Sync Progress.

## 1. Overview

Adding a new ticker in StockAnalyzer has two main steps:

1. Add the ticker (Add Ticker): Enter a stock symbol, or import a list of symbols from a file. You can also choose which Watchlists, Portfolios, and Tags to assign.
2. Download market data (Sync Progress): Once you confirm, the Sync Progress window opens automatically. It downloads daily historical price data, builds weekly and monthly views, and fetches company details. When finished, your charts and ticker list update automatically.

## 2. Prerequisites

Before adding and syncing tickers, check the following:

- Writable Data folder (not in Read-Only Mode):
  Adding tickers and saving market data requires write access to StockAnalyzer's Data folder. If StockAnalyzer is placed in a protected folder (such as `C:\Program Files`), a banner warns that the app is in read-only mode and Add Ticker is grayed out. Move StockAnalyzer to a writable folder or grant write permissions to Data, then restart the app.
- Active Internet Connection:
  Syncing downloads price history and company metadata online via Yahoo Finance (`yfinance`).
- Python Environment:
  - Windows (default setup): StockAnalyzer sets up an embedded Python environment automatically. On your first sync, it may ask to install Python and required packages, which can take a few minutes.
  - macOS / Linux (or custom Python): Python 3.13 (3.13.17 or later) with the packages in `StockAnalyzer.Python/requirements.txt` must be installed and set under `Python.PythonPath` in `appsettings.json`.
- Watchlists or Portfolios (optional):
  If you want to place new tickers into specific lists while adding them, create those Watchlists or Portfolios in the left-side Tickers panel beforehand. You can still add tickers without choosing a list; they are always saved to All Tickers.

## 3. Adding a Ticker (Tools > Add Ticker)

### Step-by-Step Instructions

1. Open the Add Ticker window:
   - From the top menu bar, click Tools > Add Ticker.
   - Tip: You can also right-click an item in the left-side Tickers panel (such as All Tickers, a Watchlist, or a Portfolio) and choose Add Ticker.

2. Enter a symbol under SYMBOL SEARCH (for a single ticker):
   - Click the box labeled "Search by symbol..." and type a ticker symbol (for example, `AAPL`, `MSFT`, `BRK-B`, or `7203`).
   - Wait briefly while StockAnalyzer checks your input:
     - If the symbol already exists in your master list: Matching entries appear below showing the symbol, "Stock Symbol", a MARKET badge, and a green Valid checkmark. Click an entry (or press the Down arrow key and then Enter) to select it.
     - If the symbol is new: A status row appears below showing the symbol with "New Ticker" and "+ Add New".

   Ticker input rules:
   - Automatic uppercase and formatting: Leading and trailing spaces are removed, letters are converted to uppercase, and dots (`.`) are converted to hyphens (`-`) when saved (for example, `brk.b` becomes `BRK-B`, and `7203.t` becomes `7203-T`).
   - Japanese 4-digit stock codes: Entering 4 digits (for example, `7203`) automatically adds `-T` when saved (`7203-T`).
   - Length limit: The "Search by symbol..." box accepts up to 10 characters (after trimming spaces). If the input is empty or longer than 10 characters, the Add button stays disabled.
   - Supported characters: Use standard letters (A-Z), numbers (0-9), hyphens (`-`), or dots (`.`). Continuous futures (`<ROOT>=F`, such as `CL=F`) and currency pairs (`<ROOT>=X`, such as `EURUSD=X`) are also supported. Avoid spaces, slashes (`/` or `\`), colons (`:`), `..`, leading hyphens, or full-width characters.

3. Import multiple tickers from a file (alternative to step 2):
   - To add several tickers at once (or symbols up to 16 characters), set any optional List and Tags in step 4 first, then click "Import From File (CSV/TXT)".
   - Click the round "?" button next to the button to read the format ("Format: One ticker per line, or separated by comma, space, or tab."), then prepare a plain UTF-8 `.txt` or `.csv` file with symbols separated by line breaks, commas, spaces, or tabs.
   - Clicking "Import From File (CSV/TXT)" closes the Add Ticker window and opens a file picker ("Bulk Import Tickers from File"). Choose your file to import all valid tickers and start syncing them. Duplicate or invalid entries in the file are skipped automatically.

4. Assign Lists and Tags (optional):
   - List: Click the dropdown button to open the list picker. It shows the Watchlist or Portfolio that is selected in the Tickers panel; if none is selected, it shows "All Tickers". Check or uncheck boxes under Watchlist or Portfolio as needed (portfolios show a PF badge).
     - Note: If no list is checked (the button shows "All Tickers"), the ticker is added to All Tickers only. A list is never added behind the scenes; the lists shown on the button are the lists the ticker is added to.
   - Tags: Click the box labeled "Enter tags separated by commas (e.g. Growth, Tech)" and type one or more tags separated by commas. These tags are added without removing existing tags on the ticker.

5. Confirm and start syncing:
   - Click Add (or press Enter while the search box is focused) to save the ticker and open Sync Progress.
   - Click Cancel to close the Add Ticker window without making changes.

## 4. Using the Sync Progress Window

After you click Add (or import a file), StockAnalyzer opens the Sync Progress window to download market data for the added tickers.

### Summary Cards (Top)

Three counters at the top show the overall progress of the current batch:

- Completed: Number of tickers that have finished syncing.
- Syncing: Number of tickers currently being downloaded and processed.
- Error: Number of tickers that failed to sync.

### Advanced Sync Settings (Collapsible Panel)

Click the "Advanced Sync Settings" header to show or hide sync options:

| Setting | Default | Description |
|---|---|---|
| Sync Time-Series | Checked | Downloads daily historical price bars and generates weekly and monthly timeframes. |
| Sync Metadata | Checked | Downloads company and ticker details (such as exchange, website, and financial metrics). |
| Impute Missing Indicators | Unchecked | Estimates missing financial metadata indicators from available metrics. Enabled only when Sync Metadata is checked. |
| Auto-Start Sync | Checked | Starts syncing automatically when Sync Progress opens. If unchecked, tickers wait until you click Start Sync. |
| Re-fetch Lookback Period | Unchecked | Bypasses incremental resume. When Full History is unchecked, fetches from Jan 1 (`current year - Lookback Period`) and replaces stored bars from that cutoff onward. When combined with Full History, fetches maximum history and merges with stored dates (retaining stored-only dates). |
| Full History (Initial / Re-fetch) | Unchecked | Fetches maximum available history when no stored daily file exists yet or when combined with Re-fetch Lookback Period (merging while retaining stored-only dates). Existing non-empty daily files without Re-fetch Lookback Period still resume incrementally from the day after the latest bar. |
| Delay Range (s) | 3.0 ~ 5.0 sec | Wait range (3.0 to 60.0 seconds) between consecutive tickers during multi-ticker sync to avoid rate limits. |
| Delete latest bars | 0 bars | Deletes the specified number of most recent bars (0 to 1000) before downloading fresh data (0 = keep all). Resets to 0 when you close the window. |
| Lookback Period (years) | 10 years | Number of years of price history to fetch (1 to 50) when Full History is unchecked. |

### Progress Table (Middle)

Each ticker in the sync queue appears as a row with these columns:

- Symbol: The normalized ticker symbol (for example, `AAPL` or `7203-T`).
- Period: The base data period being synced (`D1` for daily bars; weekly and monthly data are generated automatically from `D1`).
- Progress: A progress bar (0% to 100%) and label underneath (such as `Waiting`, `Syncing 15%`, or `Complete`).
- Status: The current state of that ticker:
  - `Waiting`: Waiting in queue to start.
  - `Syncing`: Actively downloading and processing data.
  - `Completed`: Data download and processing succeeded.
  - `Error`: Sync failed for this ticker.
  - `Canceled`: Sync was stopped before completion.
- Last Updated: The time (`HH:mm:ss`) of the last progress update (or `-` before starting).
- Action: Shows a Retry button (circular arrow icon) on rows whose Status is `Error`, `Canceled`, or `Waiting`. Click it to retry just that ticker.

### Logs

Sync Progress shows per-ticker progress bars, row statuses, and the summary message at the bottom, rather than a log panel inside the window. To view detailed sync logs or error messages, open Tools > Diagnostic Logs from the main menu bar.

### Bottom Status Bar and Buttons

- Status Message (center): Shows the overall batch status:
  - `Waiting in queue...`: Tickers are queued and not currently syncing.
  - `Syncing data...`: At least one ticker is currently syncing.
  - `Sync completed successfully.`: All tickers in the list finished without error.
  - `Sync failed with errors.`: Syncing has stopped and at least one ticker has an `Error` status.
- Start Sync: Starts or restarts syncing for any tickers that are not yet `Completed`. Disabled while a sync is actively running.
- Stop All: Cancels the active sync queue. The currently running ticker stops and changes to `Canceled`.
- Close: Stops any active sync, resets "Delete latest bars" to 0, and closes the Sync Progress window.

### How to Tell When Sync Is Complete

You can confirm the sync is finished when all of the following are true:

1. At the top, Syncing is `0`, Error is `0`, and Completed matches the total number of tickers.
2. Every row in the table shows a full progress bar (`Complete`) and `Completed` in the Status column.
3. The message at the bottom reads `Sync completed successfully.`.

Click Close to close the window. Your chart and Tickers panel automatically display the newly downloaded data.

## 5. Troubleshooting

### Add Ticker is grayed out or disabled
- Cause: StockAnalyzer is running in read-only mode because it cannot write to its Data folder (for example, if installed under `C:\Program Files`). Hovering over the disabled Add Ticker menu item shows the reason.
- Solution: Move StockAnalyzer to a writable folder (or grant write permission to the Data folder) and restart StockAnalyzer.

### The Add button stays disabled after typing a symbol
- Cause: The search box is empty, still validating, or contains more than 10 characters.
- Solution: Make sure the symbol is 1 to 10 characters long without extra spaces and wait briefly for validation to finish. For valid symbols longer than 10 characters (up to 16 characters), use "Import From File (CSV/TXT)".

### File import shows "No valid tickers found in the file."
- Cause: The selected file is empty, contains non-ASCII characters (such as full-width letters or numbers), uses unsupported separators, or has tokens longer than 16 characters.
- Solution: Save the file as UTF-8 `.txt` or `.csv` using standard ASCII characters, with one symbol per line or symbols separated by commas, spaces, or tabs.

### Sync opens but stays on Waiting
- Cause: "Auto-Start Sync" is unchecked under Advanced Sync Settings.
- Solution: Click Start Sync at the bottom right of Sync Progress. Check "Auto-Start Sync" if you want future syncs to start automatically.

### A ticker fails with Error or times out
- Incorrect or delisted symbol: Check the ticker spelling and market suffix (for example, `BRK-B` or `7203-T`). Because adding a ticker registers it in your list before syncing starts, if you entered the wrong symbol, right-click it in the Tickers panel and choose "Delete from Master List", then add the correct symbol.
- Rate limiting (especially during bulk imports): Yahoo Finance may reject requests if many tickers are queried too quickly. Expand Advanced Sync Settings, increase "Delay Range (s)", and click Start Sync (or the row's Retry button).
- Network or timeout error: Each ticker sync has a safety timeout (2 minutes by default). Check your internet connection and click the row's Retry button (or Start Sync).
- Python configuration error (macOS / Linux): Verify that `Python.PythonPath` in `appsettings.json` points to your Python 3.13 environment and that the packages in `StockAnalyzer.Python/requirements.txt` are installed.
- File in use: If another program has a data file open inside `Data/Daily`, `Data/Weekly`, `Data/Monthly`, or `Data/Metadata`, close that program and retry.

### Sync was stopped or closed before finishing
- What happens: Clicking Stop All or Close stops any remaining tickers (marking interrupted items as `Canceled`). Tickers that already reached `Completed` remain saved.
- How to resume:
  - If Sync Progress is still open, click Start Sync (or Retry on an individual row).
  - If you already closed Sync Progress, select the tickers in the Tickers panel, right-click, and choose "Sync Symbols" (or right-click a list or folder and choose "Sync All").

### Viewing detailed error logs
- Open Tools > Diagnostic Logs from the top menu bar.
- Make sure "Enable Diagnostic Logging" is checked, check "Errors Only" or type the ticker symbol into "Search:" to locate failure details, and use "Copy Details" or "Export" if needed.

## 6. Importing Your Own Time Series (Tools > Import Time Series)

Use this when you have daily price bars from somewhere other than Yahoo Finance (an index you calculated yourself, a spreadsheet export, a forecast) and want to chart and analyze them like any other ticker.

### What you get

- Each imported series is saved as a daily file, and weekly and monthly files are generated from it, exactly like a synced ticker. The series works in the chart, the Data tab, indicators, and the weekly and monthly timeframes.
- Its symbol always starts with the fixed prefix `USR-` (you type `NIKKEI`, it is saved as `USR-NIKKEI`), so it can never be mistaken for a market ticker. The name after the prefix is 1 to 12 letters, digits, `-` or `.`.
- Imported series are listed under their own node, User Time Series, in the left-side Tickers panel (below Portfolios). They are not part of All Tickers or the master list. A Watchlist may hold them, but syncing that Watchlist skips them.
- Imported series are protected from market data sync: Sync Progress, "Sync Symbols", "Sync All", and "Delete latest bars" skip them and tell you so, because a sync would replace your data with Yahoo Finance data of a different instrument.
- Only daily data is imported. Weekly and monthly files are always built from the daily bars. Imported series are not offered as a comparison symbol in the chart's compare feature.

### Step-by-step instructions

1. Open the window: Tools > Import Time Series (directly below Add Ticker), or right-click an item in the Tickers panel and choose Import Time Series (directly below Add Ticker). The item is grayed out in read-only mode.
2. Type a name in "File Name". The saved symbol (for example `USR-NIKKEI`) is shown under the top row.
3. Press "Import" at the bottom of the window (left of "Check File", "Save", and "Cancel") and choose the time series file. The window shows the first 100 rows in a table with every column of the file, including columns that are not imported (for example `adj_close`, `dividends`, `stock_splits`). A column that is empty in the whole file is not shown; when fewer than six columns remain, blank columns fill the table. Every column starts with the same width; drag a column border to change it, and scroll sideways when the columns do not fit.
4. Check the list above each column. It says what the column is used for: (none), Date, Open, High, Low, Close, or Volume. When the top row of the file names the columns (for example `date,open,high,low,close,volume`), that row is shown first in the table and StockAnalyzer picks the roles from it; columns it does not recognize are set to (none). When the top row already holds values (it starts with a date, or has four or more numbers), it is read as data and the columns are taken to be Date, Open, High, Low, Close, Volume in this order (without Date when the first column is a number). To use another column, for example an adjusted close as Close, open the list above that column and choose Close; the column that had that role is set to (none). A cell that cannot be read is shown in red with its original text.
5. If the file has no usable dates, set the Date role to (none) (or leave it so): a "Start Date" box appears to the right of "File Name" and an "Oldest First" check box to the right of "Skip Bad Rows", and a column of generated dates is added (see "Files without dates" below). Check "Oldest First" when the file lists the oldest row first.
6. Optionally check "Skip Bad Rows" to leave out rows that cannot be read instead of refusing the file.
7. Optionally press "Check File" to test the file without saving it. The result appears under the top row: how many bars can be saved and from which date to which, how many rows will be left out, or why the check failed: how many rows cannot be read and the line where the first one is (the item number for a JSON file). In the table, which shows the first 100 rows, a cell that cannot be read is red. The bottom bar shows the first problem found (with "(+n)" when there are more).
8. Press "Save". The file is checked and, when nothing is wrong, stored; the window closes and the series is selected in the Tickers panel.

The window has no other sections: there is no option to add bars to an existing series, no metadata file, and no position choice. A name that already exists is refused; delete the series first (see below) or choose another name.

### File formats

| Item | Rule |
|---|---|
| File types | CSV, TSV, TXT (comma or tab separated), or JSON (an array of objects with the keys date, open, high, low, close, and optionally volume). |
| Encoding | UTF-8 (with or without BOM) or UTF-16 with BOM. |
| Columns | Date, Open, High, Low, Close, and optionally Volume. An empty or missing volume is stored as 0. |
| Dates | `YYYY-MM-DD` or `YYYY/MM/DD`. A time of day or an offset is ignored: the calendar day written in the file is the day that is stored. Dates must be between 1900-01-01 and 2100-12-31. |
| Prices | Open, High, Low, and Close must be greater than 0 and consistent (High is not below Open, Close, or Low; Low is not above Open, Close, or High). |
| Order | Nothing is sorted or repaired. A date that appears twice in the file, or dates out of order, are reported with their line numbers. |
| Size | Up to 16 MiB and 75,000 rows per file; up to 1,000 imported series. |
| Bad rows | By default one bad row rejects the whole file and the window shows the first problem. Check "Skip Bad Rows" to import the valid rows; the notes show how many were left out. |

### Notes shown before saving

| Note | Meaning |
|---|---|
| Time of day was discarded. | The file has times of day (for example `2026-01-05 09:30`) but one row per day. The time is dropped and the date is kept. |
| Intraday data is not supported yet | The same day appears on several rows (minute or hourly bars). Times are dropped and the rows get provisional dates, one day per row going back from the start date: from the top row, or from the bottom row with "Oldest First". |
| The file has no dates | There is no date column. The rows get provisional dates, one day per row going back from the start date: from the top row, or from the bottom row with "Oldest First". |
| Rows left out, empty volumes, ignored columns | Counts of rows skipped, empty volume cells read as 0, and columns that match no value. |

### Files without dates (provisional dates)

When the dates are missing or cannot be used, set no column to Date. The start date is the date of the newest row, and every older row gets the calendar day before it (weekends included).

| Your file | Setting | Which row gets the start date |
|---|---|---|
| Newest row first (like the price list of a ticker) | "Oldest First" off (default) | The top row. With the start date 2026-01-01 the second row is 2025-12-31. |
| Oldest row first | "Oldest First" on | The bottom row. With the start date 2026-01-01 the row above it is 2025-12-31. |

If the setting does not match the file, the chart runs backwards. The result is only a stand-in so the bars can be charted in order; the series is marked as having provisional dates. The start date defaults to the date written in the top row of the file, or today when there is none; with "Oldest First", change it to the date of your newest row.

### Lists of imported series

- Right-click the User Time Series node for: Import Time Series, Add Filter, Filter Templates, Create List, and Export. There is no Add Ticker and no Sync All because imported series are never synced.
- "Create List" makes an empty user time series list under the node. A list holds imported series only; right-click one or more rows (on the node or in a list) and choose "Add to User Time Series List" and the list. Symbols that are not imported series are refused with a message.
- Right-click a list for: Add Filter, Filter Templates, Rename, Export, and Delete. Selecting a list shows its series; "Remove Selected" takes the checked rows out of the list only and keeps the series.
- Filters can be added to the node and to a list, like on any other list, and are saved and restored with the workspace.
- Lists are never offered by the other screens (training, screener, replay, universe suggestions) and are not part of the group list that external AI tools (MCP) can read.

### Deleting an imported series

Select the User Time Series node, select one or more series (checkboxes or the highlighted row), right-click, and choose "Delete Time Series". After you confirm, the series' price files, weekly and monthly files, and metadata are deleted, and the series is removed from every Watchlist, Portfolio, user time series list, and folder. This cannot be undone. If a file is in use by another program, the window names it; close that program and import the same name again to replace the leftover file.

### Troubleshooting

- Import is grayed out: StockAnalyzer is in read-only mode (see section 5).
- "Check File" or "Save" is grayed out: the name must be valid, a file must be chosen, and Open, High, Low, and Close each need a column (Date needs a column or the start date; Volume may stay (none)). Save is also grayed out while the file has a row that cannot be read and "Skip Bad Rows" is off. After a change, both buttons stay grayed out for a moment while a large file is read again.
- The columns look wrong: change the list above that column; the table and notes update at once.
- A series does not appear in the Tickers panel: select the User Time Series node; imported series are never listed under All Tickers.
- Sync skips the series: this is intentional. To change the data, edit or insert bars in the **History** tab (section 7), or delete the series and import the corrected file.
- The name is refused: use 1 to 12 ASCII letters, digits, `-` or `.`. A name that already exists as a series is refused.
- External AI tools (MCP): the daily bars of an imported series can be read with the `allowUnregistered` argument (see the [MCP Server Command Reference](MCP_SERVER_COMMAND_REFERENCE.md)). They are not listed by the ticker tools.

---

## 7. Inspecting, Editing, Inserting, and Restoring Daily History (History Tab)

To review or manually fix stored Daily (`D1`) OHLCV bars without writing external scripts or modal import files, open **Ticker Dashboard** for any symbol (right-click a row in the **Tickers** panel and open notes/dashboard) and switch to the **History** tab.

### Viewing & Filtering Stored Bars

- **Newest-first grid**: Displays the raw stored Daily (`D1`) rows (`Date`, `Open`, `High`, `Low`, `Close`, `Volume`), preserving missing or non-finite values as stored on disk.
- **Abnormal bars**: Check **Abnormal bars** in the bottom bar to filter to rows flagged for OHLCV invariant issues (for example `High < Low` or non-positive values), missing/non-finite cells, non-monotonic dates, or duplicate calendar dates.

### Editing Cells & Inserting Rows

1. **Edit existing cells inline**: Click an `Open`, `High`, `Low`, `Close`, or `Volume` cell in the grid and type the replacement value (`Date` is read-only). Untouched cells remain unmodified and keep their exact stored IEEE-754 float32 bit values when saved.
2. **Insert a new date row**: Use the input row directly below the grid (`yyyy-MM-dd` in `1900-01-01`..`2100-12-31`, `Open`, `High`, `Low`, `Close`, and `Volume`, where an empty `Volume` defaults to `0`), then click **Insert** to add it to the grid (or click **Save** directly while those boxes are filled). If the entered date already exists in the grid, its OHLCV cells are updated in place.

### Saving, Restoring, Regenerating, and Deleting

| Button | Behavior |
|---|---|
| **Save** | Saves all modified grid cells and newly inserted rows (plus any pending insert-bar input) atomically to `Data/Daily/{symbol}.parquet`, updates Weekly (`W1`) and Monthly (`MN1`) Parquet files on a best-effort basis, and reconciles quarantine entries. In standard local mode, **Save** writes a pre-save `.sa_undo` backup first. When an external Windows `StockAnalyzer.StorageBroker` service manages the data folder, **Save** launches an elevated UAC confirmation prompt before committing. |
| **Restore** | If you have unsaved edits in the grid, **Restore** discards those unsaved edits and reloads the stored data. When there are no unsaved edits and a local `.sa_undo` backup exists, **Restore** atomically restores the pre-save Daily, Weekly, and Monthly Parquet files. |
| **Regenerate** | Rebuilds Weekly (`W1`) and Monthly (`MN1`) Parquet files directly from the stored Daily (`D1`) file after confirmation. Enabled when the stored `D1` snapshot has `0` abnormal rows. |
| **Sync** | Refreshes a market ticker via the online sync pipeline (disabled for imported `USR-` user series). |
| **Delete** | When an **unsaved inserted row** is selected, **Delete** removes that pending row from the grid immediately on both market tickers and `USR-` user series without changing disk files. When a **saved row** on a market ticker is selected, **Delete** asks for confirmation and permanently deletes that date and all newer records; saved-row tail deletion remains disabled on imported `USR-` user series to protect owner-imported data. |

---

## 8. Next Steps & Related References

- **Display your first chart**: [10. Installation & Data Pipeline — Quick Start](ReferenceManual/10_installation_and_data_pipeline.md#9-quick-start-displaying-your-first-chart-in-the-gui).
- **Annotate charts**: [Chart Drawing Tools & Custom Icons Guide](DRAWING_TOOLS_GUIDE.md).
- **Train prediction & RL models**: [Training & Reinforcement Learning Guide](TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE.md).
- **Configure ticker & screener settings**: [04. Ticker & Screener Settings](ReferenceManual/04_ticker_and_screener_settings.md).
