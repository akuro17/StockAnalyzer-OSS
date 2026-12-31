# GUI Workflows Guide

This guide covers the main desktop workflows in **StockAnalyzer** (`StockAnalyzer.Avalonia`), organized by window and tab. All menu paths and labels match the English desktop UI.

---

## 1. Chart Basics & Navigation

Right-click the main chart canvas or price scale to access core controls:

- **Chart Type**: Switch between `Candlestick`, `OHLCBar`, `Line`, `Area`, `Dot`, `HeikinAshi`, `Renko`, `PointAndFigure`, `Kagi`, `ThreeLineBreak`, `RelativePerformance`, `ReverseWatch`, and `Invisible`.
- **Price Scale**: Toggle `Linear`, `Log`, or `Percent` scaling from the price scale context menu.
- **Fit & Reset**: Use **Auto Fit (Auto)** to keep price bars vertically framed, and **Reset Chart View (Alt+R)** to restore the default zoom and position.
- **Scroll & Zoom**: Use the mouse wheel to scroll horizontally and `Ctrl + Mouse Wheel` to zoom around the cursor.
- **Sync Current Symbol**: Trigger **Sync Symbol** from the chart context menu to refresh data for the active ticker.
- **Export Image**: Use **File > Export Chart Image...** (`Ctrl+Shift+S`) or **Export Chart Image** from the chart context menu.

For drawing shortcuts, magnet snapping, and custom icon stamps, see [Chart Drawing Tools Guide](DRAWING_TOOLS_GUIDE.md).

---

## 2. Workspace, Tabs & Detached Windows

- **Add tabs**: Open the tab context menu (**Add Tab**) to add `Chart`, `Tickers`, `Data`, `Portfolio`, `Allocation`, `Seasonality Chart`, `Notes`, or `Scatter Analysis`.
- **Detach windows**: Right-click a tab and select **Detach Window** to move it into its own floating window (useful for multi-monitor layouts).
- **Show / hide panels**: Use **View** to toggle **Left Panel**, **Right Panel**, **Top Panel**, and **Bottom Panel**.
- **Save / load layouts**: Use **File > Save Workspace...** and **File > Load Workspace...** (see [02. Workspace Configuration](ReferenceManual/02_workspace_configuration.md)).
- **Tickers panel Auto Play**: Enable **Auto Play** on the **Tickers** tab to automatically cycle through the displayed list order at the interval configured in **Settings > Tickers**. Any charts synced to the ticker list follow automatically.

---

## 3. Indicator Manager & DSL Workbench

- **Tools > Indicator Manager**: Add, remove, and configure indicators shown on the chart, adjust price-type inputs, and manage series styles. Defaults are documented in [07. Indicator Defaults & Drivers](ReferenceManual/07_indicator_defaults_and_drivers.md) and supported parameters in [09. Indicator Catalog](ReferenceManual/09_indicator_catalog.md).
- **Tools > DSL Workbench**: Inspect and evaluate custom indicator expressions and formulas locally before saving them into your workspace configuration.

---

## 4. Screening with the Condition Tree

1. Open **Tools > Screener**.
2. Build logical conditions using the condition tree editor (combine rules with group operators and compare indicators, prices, or pattern criteria).
3. Save reusable condition sets as templates (schema reference: [08. Domain Templates](ReferenceManual/08_templates_reference.md)).
4. Run the screener against your selected ticker list and click any matching row to inspect its chart.

For ticker list and screener configuration keys, see [04. Ticker & Screener Settings](ReferenceManual/04_ticker_and_screener_settings.md).

---

## 5. Backtesting Workflow

1. Open **Tools > Backtest**.
2. Configure entry and exit conditions (or load a saved condition template), date range, and trading cost assumptions (defaults: [06. Backtest Configuration](ReferenceManual/06_backtest_configuration.md)).
3. Run the simulation and review the results sections:
   - **Trade Statistics** and **Trade Behavior**: Summary counts including **Closed Trades (trades)** (winning, losing, and breakeven counts).
   - **Trade History**: Per-trade ledger showing `#`, `Side`, `Entry Time`, `Entry Price`, `Exit Time`, `Exit Price`, `Quantity`, `Entry Value`, `Exit Value`, `Commission`, and `Net P&L`.

---

## 6. Portfolio, Allocation, Notes & Ticker History Editing

- **Portfolio & Allocation tabs**: Track holdings, transactions, and allocation breakdowns stored under `Data/Portfolios/`. When the `Data` folder is read-only, transaction edits are disabled.
- **Notes tab**: Maintain per-ticker research notes stored locally in SQLite (`Data/Notes/notes.db`). The **Tickers** tab displays a read-only preview of the latest note for each ticker, with hover tooltips showing extended text. Notes require a writable `Data` folder.
- **Ticker Dashboard (`Plan`, `Signals`, `History`)**: Open the **History** tab to inspect raw Daily (`D1`) bars, filter **Abnormal bars**, edit `Open`/`High`/`Low`/`Close`/`Volume` cells directly in the grid, insert a date row via the insert strip, **Save** atomically with automatic local `.sa_undo` backup, revert changes with **Restore**, or rebuild `W1`/`MN1` bars with **Regenerate**. See [Adding Tickers & Sync — Inspecting, Editing, Inserting, and Restoring Daily History](add-ticker-and-sync.md#7-inspecting-editing-inserting-and-restoring-daily-history-history-tab).

---

## 7. Model Training & Predictions on Charts

- **Train models**: Open **Tools > Model Training** to launch **Training Wizard**, **Reinforcement Learning**, or **Portfolio Reinforcement Learning**.
- **Run predictions / replay**: Open **Tools > Model Execution > Prediction Models** to toggle registered ONNX prediction models on charts, or use Reinforcement Learning Playback for historical RL agent replays.

For complete parameter descriptions, defaults, and troubleshooting, see [Training & Reinforcement Learning Guide](TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE.md).

---

## 8. Next Steps & Related References

- **5-step onboarding**: [Getting Started with StockAnalyzer](getting-started.md).
- **Add tickers & download data**: [Adding Tickers & Sync](add-ticker-and-sync.md).
- **Chart drawing & custom icons**: [Chart Drawing Tools Guide](DRAWING_TOOLS_GUIDE.md).
- **Full configuration schemas**: [Configuration & Template Reference Manual](ReferenceManual/README.md).
- **Automated pattern definitions**: [Chart Patterns & Market Structure](ChartPatterns/README.md).
