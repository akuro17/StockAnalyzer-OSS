# StockAnalyzer — Open-Source Stock Analysis, Charting & Backtesting Desktop App

StockAnalyzer is an open-source, cross-platform desktop application for stock analysis, technical charting, screening, and portfolio management. It is built with .NET 8 and Avalonia UI, leveraging Python to provide advanced analytical services.

![StockAnalyzer desktop candlestick chart for S&P 500 (^GSPC) with moving average overlays, volume histogram, drawing toolbar, and market data panel](docs/images/chart_overview.webp)

---

## Supported Platforms

| OS | Architecture | Python Setup |
|---|---|---|
| Windows 10 / 11 | x64 | Automatic (embedded Python installer included) |
| macOS (Intel & Apple Silicon) | x64 / ARM64 | Manual (requires system Python 3.13 (3.13.17+) and configuration) |
| Linux (Ubuntu / Debian-based) | x64 | Manual (requires system Python 3.13 (3.13.17+) and configuration) |

---

## Download

Pre-built cross-platform binaries and release archives are published on GitHub Releases:

- [StockAnalyzer OSS Releases](https://github.com/akuro17/StockAnalyzer-OSS/releases) (all official builds and release notes)
- [Latest Official Release](https://github.com/akuro17/StockAnalyzer-OSS/releases/latest) (recommended latest stable release)

Release archives are published as `StockAnalyzer-<rid>-<mode>.zip` for `win-x64`, `linux-x64`, and `osx-x64` in two packaging modes:

- `self-contained`: Bundles the .NET 8 runtime (`StockAnalyzer.Avalonia` and `StockAnalyzer.McpServer`).
- `framework-dependent`: Smaller archive that requires an installed .NET 8 runtime/SDK.

> [!NOTE]
> On Windows, running an unsigned GitHub Actions binary may trigger a Windows SmartScreen warning. See [FAQ & Troubleshooting](#faq--troubleshooting) for details.

---

## Requirements

- .NET SDK: 8.0 or later
- Python: 3.13 (3.13.17 or later) with pip 26.2.2 or later; Windows includes automatic embedded Python
  - Core libraries: `yfinance`, `pandas`, `polars`, `pyarrow`.

---

## Project Structure

```text
StockAnalyzer/
├── StockAnalyzer.Avalonia/  # Desktop UI (Views, ViewModels, Assets)
├── StockAnalyzer.Core/      # Business logic, math, and Named Pipe IPC
├── StockAnalyzer.McpServer/ # Read-only MCP server for AI clients (stdio)
├── StockAnalyzer.Python/    # Python scripts for data ingestion and indicators
└── Tests/                  # Unit, Integration, and UI Automation tests
```

---

## Getting Started

### 1. Clone the Repository
```bash
git clone https://github.com/akuro17/StockAnalyzer-OSS.git
cd StockAnalyzer-OSS
```

### 2. Configuration
Windows users can run the app with default settings out of the box. For custom paths or non-Windows environments, you need an active configuration file:

**macOS / Linux (Bash):**
```bash
cp StockAnalyzer.Avalonia/appsettings.example.json StockAnalyzer.Avalonia/appsettings.json
```

**Windows (PowerShell):**
```powershell
Copy-Item StockAnalyzer.Avalonia\appsettings.example.json StockAnalyzer.Avalonia\appsettings.json
```

> [!IMPORTANT]
> `appsettings.json` is ignored by Git to keep your local paths secure.

### 3. Python Environment

#### Option A: Windows (Automatic)
No manual setup is needed. The app automatically initializes Python and installs dependencies on the first run. (The first launch may take a few minutes to run `pip install` in the background).

#### Option B: macOS / Linux / Custom Paths (Manual)
On Ubuntu 24.04+ and other PEP 668 environments, system Python blocks global `pip install` (`externally-managed-environment`), so create a virtual environment, install dependencies, and point `PythonPath` at that `.venv` interpreter:

**macOS / Linux (Bash):**
```bash
python3.13 -m venv .venv
source .venv/bin/activate
python -m pip install --upgrade "pip>=26.2.2" certifi
pip install -r StockAnalyzer.Python/requirements.txt
```

**Windows (PowerShell):**
```powershell
py -3.13 -m venv .venv
.venv\Scripts\Activate.ps1
python -m pip install --upgrade "pip>=26.2.2" certifi
pip install -r StockAnalyzer.Python\requirements.txt
```

Next, update `StockAnalyzer.Avalonia/appsettings.json` with the absolute path to the python executable in your virtual environment (this is the interpreter used by **Update Automatically** / data sync, supervised training, and Python IPC; when unset, Windows uses the embedded Python):

```json
"Python": {
  "PythonPath": "/absolute/path/to/your/StockAnalyzer-OSS/.venv/bin/python3"
}
```

### 4. Run the Application

**macOS / Linux (Bash):**
```bash
dotnet build StockAnalyzer.sln
dotnet run --project StockAnalyzer.Avalonia/StockAnalyzer.Avalonia.csproj
```

**Windows (PowerShell):**
```powershell
dotnet build StockAnalyzer.sln
dotnet run --project StockAnalyzer.Avalonia\StockAnalyzer.Avalonia.csproj
```

### 5. Initial Smoke Verification
Verify initial application startup:
1. Main window launches and displays the default chart layout.
2. The left-side Ticker List displays default symbols or allows creating a new Watchlist.
3. Selecting a symbol displays historical candle charts (first download may take a moment).

---

## Workspace Layout

Fresh builds and release packages prepare the `Data/` directory tree (and first GUI launch creates `StockAnalyzer.Python/tickers.json` with `["^GSPC"]` if it does not exist yet, preserving existing lists on overwrite upgrades) to store your workspace files:

```text
Data/
├── Backtest/             # Backtest settings and exported reports
│   └── Reports/          # Exported backtest HTML/JSON reports
├── Config/               # User settings, themes, and UI workspace layouts
├── Daily/                # Daily historical OHLCV data (Parquet)
├── Drawings/             # Chart drawing objects and annotations
│   └── Icon/             # Custom icon stamps
├── DynamicPeriodDrivers/ # Dynamic period driver settings for adaptive indicators
├── Experiments/          # ML model training run experiment configs and metrics
├── IndicatorDefaults/    # Custom default parameters for indicators
├── Metadata/             # Symbol metadata and user strategy signal definitions
├── Models/               # ML prediction models (ONNX)
│   └── Generations/      # Versioned model generation store
├── Monthly/              # Monthly aggregated OHLCV data (Parquet)
├── Notes/                # User trading notes SQLite database (notes.db)
│   └── Attachments/      # Chart image attachments for notes
├── Portfolios/           # Portfolio positions, cash balances, and trade records
├── PredictionMonitoring/ # ML model prediction telemetry and health monitoring
├── Screening/            # Latest screening snapshot data
├── SourceIndicators/     # Custom source indicator pipeline definitions
├── Templates/            # Centralized templates (Indicators, Screeners, Columns, etc.)
├── TrainingArtifacts/    # Training outputs: TW/ (Training Wizard models and checkpoints), RL/, RLPortfolio/
└── Weekly/               # Weekly aggregated OHLCV data (Parquet)
```

## Documentation

Explore the technical guides, reference manuals, and mathematical specifications (also hosted on the [StockAnalyzer OSS Documentation Site](https://akuro17.github.io/)):

### User Guides & Configuration
- [Getting Started (5-Step Quick Start)](docs/getting-started.md) — First launch, data sync, charting, screening, and backtesting in five steps, plus a task-based settings lookup.
- [GUI Workflows Guide](docs/ui-workflows-guide.md) — Day-to-day desktop operations across charts, tabs, detached windows, Indicator Manager, DSL Workbench, Screener, Backtest, Portfolio, and Notes.
- [Pattern Screening Guide](docs/pattern-screening-guide.md) — Candlestick, geometric, harmonic, Elliott Wave, and causal market-structure (`BOS`/`CHoCH`) pattern screening reference.
- [Add Ticker and Sync Guide](docs/add-ticker-and-sync.md) — Step-by-step instructions for adding tickers via **Tools > Add Ticker** (or bulk CSV/TXT import) and monitoring downloads in **Sync Progress**.
- [Chart Drawing Tools Guide](docs/DRAWING_TOOLS_GUIDE.md) — Interactive drawing shortcuts, editing controls, analytical parameters, and custom icon stamps under `Data/Drawings/Icon/`.
- [Training and Reinforcement Learning Guide](docs/TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE.md) — Configuration and output artifact reference for **Training Wizard**, **Reinforcement Learning**, and **Portfolio Reinforcement Learning**.
- [Configuration & Template Reference Manual](docs/ReferenceManual/README.md) — Definitive schemas and property tables for `appsettings.json`, workspace files, settings, and domain templates.

### MCP Server & AI Client Integration
- [AI Agent Playbook](docs/AI_AGENT/index.md) — Choose the right MCP or desktop workflow, with links to the routing matrix and GUI automation reference.
- [StockAnalyzer MCP server tools](docs/MCP/README.md) — Browse the full catalog of MCP tool specifications and token-saving presets for AI client integration.
- [MCP Server Command & CLI Reference](docs/MCP_SERVER_COMMAND_REFERENCE.md) — Command-line flags, configuration limits, error codes, and multi-agent discussion protocol.

### Mathematical & Architecture Specifications
- [Chart Patterns & Market Structure Specifications](docs/ChartPatterns/README.md) — Complete catalog of geometric, harmonic, wave, market-structure, and candlestick pattern specifications.
- [Algorithmic Chart Pattern Detection](docs/ChartPatterns/00_COMMON_MATHEMATICAL_DEFINITIONS.md) — Shared OHLCV integrity rules, strict causality contracts, ATR/SMA context definitions, and pattern lifecycle states.
- [Technical Indicator Formula Reference](docs/indicators_formulas.md) — Detailed mathematical definitions and test cases for registered technical indicators.
- [StockAnalyzer API Specification](docs/API_SPECIFICATION.md) — Core calculation engines, backtest simulation contracts, and infrastructure specifications.

### Project Governance & History
- [Changelog](CHANGELOG.md) — Release history and notable changes.
- [Contributing Guide](CONTRIBUTING.md) — Architecture standards, testing workflow, and pull request process.
- [Security Policy](SECURITY.md) — Private vulnerability reporting and AI-centric security model.

---

## Testing

StockAnalyzer uses xUnit for C# and pytest for Python.

### Cross-Platform C# Tests (Ubuntu, macOS, Windows)
```bash
# Run cross-platform core business logic and analysis tests
dotnet test Tests/StockAnalyzer.Core.Tests/StockAnalyzer.Core.Tests.csproj
```

### Windows-Only Tests (WPF / UI Automation)
```bash
# Run Windows-specific and FlaUI UI automation tests (requires active desktop session)
dotnet test Tests/StockAnalyzer.UITests/StockAnalyzer.UITests.csproj
```
> [!NOTE]
> UI Tests are excluded from automated CI workflows as they require an active display.

### Python Tests
Install development dependencies and run tests from the repository root:
```bash
pip install -r StockAnalyzer.Python/requirements-dev.txt
pytest Tests/test_*.py
```

---

## FAQ & Troubleshooting

*   Windows SmartScreen "Windows protected your PC" warning when running the executable.
This warning appears because the pre-built binaries generated on GitHub Actions are not digitally signed with a code signing certificate, which can be costly to obtain. To run the app, click "More info" on the warning dialog, then click "Run anyway". The warning will not appear again on subsequent launches of the same file.
*   Why does the first launch take longer on Windows?
    The app is downloading a portable Python environment and installing packages. Subsequent startups are immediate. Check the `logs/` directory if you want to monitor the `pip` output.
*   Can I use my own Python installation?
    Yes. Update the `PythonPath` in `appsettings.json` to point to your preferred Python 3.13 (3.13.17 or later) binary.
*   What is `trend_predictor.onnx`?
    This is the machine learning model used for predictions. A `dummy.onnx` is provided to allow the app to compile and start, but actual predictions will fail until you replace it with a properly trained model.
*   A banner says "The Data folder is not writable, so StockAnalyzer is running in read-only mode".
    StockAnalyzer cannot create or write files in its `Data` folder (typically because it is installed in a protected folder such as `C:\Program Files`). The app still starts and you can view charts and analyze the data that already exists, but nothing is saved. Sync, changes to the ticker list, notes, portfolio transactions and model training (wizard, RL, portfolio RL) are disabled: hover a disabled control to see why (the Quote and Reply buttons of a note keep their usual tooltip). Saving a template and exporting a backtest report to the default folder have no control of their own and report a failed save. Exporting to a folder you pick still works. The workspace layout is not stored, and notes are unavailable even if a notes database already exists. Hover the banner for the reason and the folder. To leave read-only mode, grant your user write permission to the `Data` folder (or move the app to a folder you can write to) and restart StockAnalyzer. The mode cannot be left without a restart.
*   My settings and layout disappeared after updating.
    Older versions silently stored their settings in `%TEMP%\StockAnalyzer\` when the `Data` folder could not be created. Current versions never do that and read only `Data`. To bring the old settings over, close StockAnalyzer and copy the files in `%TEMP%\StockAnalyzer\Config` (settings, `default_workspace.json`, ...) into the `Data\Config` folder next to the application, then start it again. Every other sub-folder of `%TEMP%\StockAnalyzer` that holds your data (for example `Portfolios`, `Templates`) copies the same way into the sub-folder of the same name below `Data`. The `Data` folder must be writable for this (see the read-only banner above). Windows may have already cleaned the `%TEMP%` folder, in which case there is nothing to copy.
*   A banner says the workspace file was not restored completely.
    The previous workspace file was damaged or written by a newer version. A copy named `*.corrupt.<time>` is kept beside it (at most 5), and the layout is not saved over the file until you press "Save current state" in the banner or load a workspace that restores without loss.
*   Python processes hang after a crash.
    If the app closes unexpectedly, kill lingering Python processes manually (`Stop-Process -Name python -Force` on PowerShell, or `pkill -f update_pipeline.py` on Bash).

---

## Acknowledgments & Licenses

This project relies on several key libraries:
- Avalonia UI (MIT)
- DuckDB.NET (MIT)
- ONNX Runtime (MIT)
- yfinance (Apache 2.0)

See [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) for a complete list and license texts.

---

## Disclaimer (Not Financial Advice)

> [!WARNING]
> StockAnalyzer, including all technical indicators, chart pattern detections, screeners, backtests, and machine learning / reinforcement learning outputs, is provided strictly for **informational, educational, and research purposes**.
> These numbers are model outputs for research, not advice. Nothing in this software or its documentation constitutes financial, investment, trading, tax, or legal advice, and past simulated or historical results do not guarantee future performance. Users are solely responsible for their own investment decisions and risk management.

---

## Disclaimer (Yahoo Finance API)

> [!WARNING]
> This software is provided "as-is". It connects to third-party endpoints using `yfinance`, an unofficial Yahoo Finance client.
> *   Use at your own risk. The maintainers are not responsible for service interruptions, IP blocks, or Terms of Service violations.
> *   This tool is intended for personal, educational, or research purposes. Complying with Yahoo Finance's API limits and Terms of Service is the sole responsibility of the user.

---

## AI Contribution Notice

> [!IMPORTANT]
> StockAnalyzer is primarily developed and maintained using AI coding assistants.
> As such, it does not have a traditional team of human maintainers. Users are encouraged to utilize AI coding assistants themselves to troubleshoot issues, fix bugs, or implement new features locally.
