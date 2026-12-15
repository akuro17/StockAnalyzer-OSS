# Getting Started with StockAnalyzer (5-Step Quick Start)

This guide walks you through your first five minutes in **StockAnalyzer** (`StockAnalyzer.Avalonia`), from launching the desktop app to running a basic chart, screening symbols, and checking a backtest.

---

## Step 1: Launch & Prepare Your Environment

1. Start `StockAnalyzer.Avalonia` from a **writable folder** (avoid protected directories such as `C:\Program Files`, which put the app into read-only mode where sync, notes, and saving are disabled).
2. **Python setup**:
   - **Windows**: Embedded Python is set up automatically on the first data sync.
   - **macOS / Linux (or custom Python)**: Create a Python 3.13 virtual environment, install `StockAnalyzer.Python/requirements.txt`, and set `Python:PythonPath` in `appsettings.json` (see [10. Installation & Data Pipeline](ReferenceManual/10_installation_and_data_pipeline.md)).
3. On first writable launch, the default workspace opens with **Tickers** on the left, **Data** on the right, and **Portfolio** at the bottom.

---

## Step 2: Add Tickers & Download Market Data

1. Open **Tools > Add Ticker** (or right-click inside the **Tickers** panel and choose **Add Ticker**).
2. Search for a symbol (for example `AAPL`, `MSFT`, `BRK-B`, or `7203`), or import a list with **Import From File (CSV/TXT)**.
3. Click **Add** to open **Sync Progress** and wait until the status reaches `Completed`.

For detailed ticker input rules, bulk import, and troubleshooting, see [Adding Tickers & Sync](add-ticker-and-sync.md).

---

## Step 3: View Your First Chart & Add an Indicator

1. Click any symbol in the **Tickers** panel (or use the top search bar) to load its chart.
2. Switch timeframes (**D**, **W**, **M**) and period presets (**3M**–**ALL**) from the top toolbar, or right-click the chart for **Chart Type** (`Candlestick`, `OHLCBar`, `Line`, `Area`, `HeikinAshi`, `Renko`, `PointAndFigure`, `Kagi`, `ThreeLineBreak`, `RelativePerformance`, `ReverseWatch`).
3. Use the mouse wheel to scroll, `Ctrl + Mouse Wheel` to zoom, **Auto Fit (Auto)** to refit the vertical scale, and **Reset Chart View (Alt+R)** to restore the view.
4. Open **Tools > Indicator Manager** to add, reorder, or tune technical indicators on the chart.

For full chart, tab, and annotation controls, see [GUI Workflows Guide](ui-workflows-guide.md) and [Chart Drawing Tools Guide](DRAWING_TOOLS_GUIDE.md).

---

## Step 4: Find Candidates with the Screener

1. Open **Tools > Screener** from the top menu bar.
2. Choose the target ticker list or universe and add rules using the condition tree editor (for example, price, technical indicator, or pattern criteria).
3. Run the screener to filter matching symbols, then click a result to inspect its chart.

See [GUI Workflows Guide — Screening](ui-workflows-guide.md#4-screening-with-the-condition-tree) and [04. Ticker & Screener Settings](ReferenceManual/04_ticker_and_screener_settings.md).

---

## Step 5: Validate Rules with Backtest

1. Open **Tools > Backtest** from the top menu bar.
2. Define entry/exit conditions (or load a saved template), select the symbol(s) and date range, and run the backtest.
3. Review **Trade Statistics**, **Trade Behavior**, and **Trade History** (`Side`, `Entry Time`, `Entry Price`, `Exit Time`, `Exit Price`, `Quantity`, `Net P&L`, `Commission`).

See [GUI Workflows Guide — Backtesting](ui-workflows-guide.md#5-backtesting-workflow) and [06. Backtest Configuration](ReferenceManual/06_backtest_configuration.md).

> [!NOTE]
> Backtest, screening, indicator, and model outputs are strictly for informational, educational, and research purposes — not financial or investment advice.

---

## Task-Based Settings Lookup

Use this table to jump straight to the configuration file reference for common adjustments (GUI settings are also available under **Tools > Settings**):

| Goal | Where to Look |
|---|---|
| Change font sizes, colors, or light/dark theme | [03. Chart & Visual Settings](ReferenceManual/03_chart_and_visual_settings.md) |
| Change drawing tool continuation mode (`ReturnToPointer` vs. `ContinueDrawing`) | [Chart Drawing Tools Guide](DRAWING_TOOLS_GUIDE.md) & [03. Chart & Visual Settings](ReferenceManual/03_chart_and_visual_settings.md) |
| Configure Python path (`Python:PythonPath`) | [01. Global Appsettings](ReferenceManual/01_appsettings_configuration.md) & [10. Installation & Data Pipeline](ReferenceManual/10_installation_and_data_pipeline.md) |
| Configure **Auto Play** interval & stop behavior on **Tickers** | [04. Ticker & Screener Settings](ReferenceManual/04_ticker_and_screener_settings.md) |
| Control ML/RL training packages and resource profiles | [05. AI Prediction & ML Settings](ReferenceManual/05_ai_prediction_and_ml_settings.md) |
| Adjust default backtest fees, slippage, and reports | [06. Backtest Configuration](ReferenceManual/06_backtest_configuration.md) |
| Edit saved indicator defaults and dynamic period drivers | [07. Indicator Defaults & Drivers](ReferenceManual/07_indicator_defaults_and_drivers.md) |
| Save/restore panel layouts and workspaces | [02. Workspace Configuration](ReferenceManual/02_workspace_configuration.md) |

---

## Next Steps & Related References

- **Day-to-day GUI operations**: [GUI Workflows Guide](ui-workflows-guide.md).
- **Drawing tools & shortcuts**: [Chart Drawing Tools Guide](DRAWING_TOOLS_GUIDE.md).
- **ML & Reinforcement Learning**: [Training & Reinforcement Learning Guide](TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE.md).
- **Connect an AI assistant via MCP**: [MCP Integration Overview](MCP/README.md) and [MCP Server Command Reference](MCP_SERVER_COMMAND_REFERENCE.md).
