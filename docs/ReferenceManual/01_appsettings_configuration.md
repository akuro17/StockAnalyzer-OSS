# 01. Global Application Configuration (`appsettings.json`)

## 1. File Specification

| Attribute | Detail |
|---|---|
| **File Location** | `<AppRoot>/appsettings.json` (shipped default: `StockAnalyzer.Avalonia/appsettings.example.json`) |
| **Loading Mechanism** | `Microsoft.Extensions.Configuration` / `IConfiguration` via `App.axaml.cs` |
| **Bound SSoT Classes** | `StockAnalyzer.Core.Models.Settings.*` (registered in `StockAnalyzerOptionsServiceCollectionExtensions.cs`) |
| **Serialization Format** | JSON (UTF-8) |
| **Hot Reload** | `reloadOnChange: false` (Application restart required for updates) |

---

## 2. Configuration Sections

### `ThemeSettings`
Global UI and default chart coloring palette.
- **`ChartBackground`** (`string`, Hex `#RRGGBB` or `#AARRGGBB`): Default background color of chart canvases (e.g. `"#FAEABB"`).
- **`GridLineColor`** (`string`, Hex): Chart coordinate grid line color (e.g. `"#D3D3D3"`).
- **`AxisTextColor`** (`string`, Hex): Price and date axis label text color (e.g. `"#000000"`).
- **`CrosshairColor`** (`string`, Hex): Interactive crosshair guide color (e.g. `"#808080"`).
- **`BullishColor`** (`string`, Hex): Default upward/bullish bar color (e.g. `"#FF0000"`).
- **`BearishColor`** (`string`, Hex): Default downward/bearish bar color (e.g. `"#008000"`).
- **`NeutralColor`** (`string`, Hex): Neutral/unchanged bar color (e.g. `"#808080"`).
- **`VolumeUpColor`** (`string`, Hex): Upward volume bar color with alpha (e.g. `"#80FF0000"`).
- **`VolumeDownColor`** (`string`, Hex): Downward volume bar color with alpha (e.g. `"#80008000"`).
- **`RulerFillColor`** (`string`, Hex): Chart measurement ruler area fill (e.g. `"#1E0000FF"`).
- **`RulerStrokeColor`** (`string`, Hex): Chart measurement ruler border stroke (e.g. `"#0000FF"`).

### `Chart`
- **`DefaultSymbol`** (`string`): Fallback symbol loaded if no active ticker exists in `workspace.json` (e.g. `""` or `"AAPL"`).

### `Layout`
Dock and tab panel limits (`LayoutSettings`).
- **`MaxPanelTabs`** (`integer`, default `16`): Maximum allowed open tabs per dock panel.
- **`MaxTabReorderDistance`** (`integer`, default `100`): Maximum pixel distance threshold for tab drag-and-drop reordering.

### `Prediction`
AI inference and model runtime parameters (`PredictionSettings`).
- **`ModelPath`** (`string`, default `"trend_predictor.onnx"`): Relative or absolute path to ONNX model.
- **`WindowSize`** (`integer`, default `60`): Number of historical lookback bars required for model input.
- **`FeatureMode`** (`string`, enum: `"OhlcvMinMax"`, `"ComposedFeatures"`): Input tensor normalization mode.
- **`ConfidenceThreshold`** (`double`, default `0.5`, range `[0.0, 1.0]`): Minimum confidence for signal triggers.
- **`InputNodeName`** (`string?`, default `null`): Explicit ONNX input tensor name (null auto-detects first tensor).
- **`OutputNodeName`** (`string?`, default `null`): Explicit ONNX output tensor name (null auto-detects).
- **`ClassLabels`** (`array of string`): Output classification labels (default `["Up", "Down", "Neutral"]`).
- **`RetryMaxAttempts`** (`integer`, default `3`): Max attempts for model inference retries.
- **`RetryBaseDelayMs`** (`integer`, default `50`): Exponential backoff base delay in milliseconds.
- **`RetryMaxDelayMs`** (`integer`, default `500`): Exponential backoff max delay in milliseconds.
- **`IntraOpNumThreads`** (`integer?`, default `1`, valid `[1, 64]` or `null`): ONNX Runtime intra-operator parallelism thread count (`null` delegates to ORT automatic sizing; `0` is rejected at startup and session creation).
- **`InterOpNumThreads`** (`integer?`, default `1`, valid `[1, 16]` or `null`): ONNX Runtime inter-operator execution thread count (`null` delegates to ORT automatic sizing; `0` is rejected).
- **`AllowIntraOpSpinning`** (`boolean`, default `false`): Controls `session.intra_op.allow_spinning` (`false` prevents idle CPU spinning between inference bursts).

### `PredictionMonitoring`
Health checking and audit database settings (`PredictionMonitoringSettings`).
- **`Backend`** (`string`, enum: `"Json"`, `"Sqlite"`): Active storage backend (`"Sqlite"` selects `monitoring.db`).
- **`BusyTimeoutSeconds`** (`integer`, default `5`): SQLite busy handler timeout.
- **`OutboxPollIntervalSeconds`** (`integer`, default `60`): Notification outbox flush interval.
- **`SchedulerPollIntervalSeconds`** (`integer`, default `60`): Background retraining scheduler poll interval.
- **`LeaseRetryIntervalMilliseconds`** (`integer`, default `250`): Lock lease retry interval.
- **`HealthEvaluationIntervalSeconds`** (`integer`, default `60`): Model drift and health re-evaluation cadence.
- **`AttestedManifestMaxBytes`** (`integer`, default `67108864` [64 MiB]): Maximum allowed size for attested evidence manifests.
- **`AttestedWorkingCopyRetentionMinutes`** (`integer`, default `60`): Retention lifespan for working verification copies.
- **`AttestedSources`** (`array of AttestedSourceEnrollment`): Enrolled forecast symbols for producer-attested verification streams (empty `[]` disables attested monitoring). Each element contains:
  - `Symbol` (`string`, required): Forecast ticker symbol (e.g. `"AAPL"`).
  - `Timeframe` (`string (Enum)`: `"Daily"`, `"Weekly"`, `"Monthly"`, `"H1"`, `"H4"`): Evaluation interval.
  - `ProviderId` (`string`, required): Identifier of external forecast provider.
  - `InstrumentId` (`string`, required): Producer instrument ID (matching `<InstrumentId>.attest.json` sidecar).

### `Python`
Python IPC and virtual environment configuration (`PythonSettings`).
- **`PythonPath`** (`string?`, default `null`): Full path to a Python interpreter. When `null`, Windows checks only the embedded Python that the application installs; on macOS and Linux, `PythonInterpreterLocator` searches in order: (1) embedded CPython (`python3`), (2) active `VIRTUAL_ENV` (`bin/python3` -> `bin/python`), (3) bundled `StockAnalyzer.Python/.venv` (`bin/python` -> `bin/python3`), and (4) `python3` on `PATH`. When `PythonPath` is non-empty, no fallback occurs (if invalid, sync/training fails fast). Which features use this value and what each does when the file is missing are listed in document 10, section 7.
- **`MaxRetries`** (`integer`, default `3`): Maximum initialization retry attempts.
- **`BackoffMs`** (`integer`, default `1000`): Retry backoff in milliseconds.
- **`HealthCheckIntervalMs`** (`integer`, default `5000`): Keep-alive ping interval.
- **`PipeConnectPollIntervalMs`** (`integer`, default `100`): Named pipe connection poll delay.
- **`DisposeWaitMs`** (`integer`, default `1000`): Graceful process shutdown wait time.
- **`SyncTimeoutMinutes`** (`integer`, default `2`): Timeout for synchronous Python batch tasks.
- **`EssentialPackages`** (`array of string`): Mandatory packages verified on startup (e.g. `["setuptools", "wheel", "polars", "pandas", "yfinance", "pyarrow"]`).

### `SmartScreener` & `Screener`
Filtering rules and limits (`ScreenerSettings`).
- **`ScreeningDataPath`** (`string`, default `"Data/Screening/latest_screening_data.json"`): Cached screening results file.
- **`DefaultSymbols`** (`array of string`): Default universe candidate symbols (e.g. `["AAPL", "MSFT", "GOOGL"]`).
- **`MaxFilterTreeDepth`** (`integer`, default `8`): Maximum nesting depth of boolean condition groups.
- **`MaxFilterTreeNodes`** (`integer`, default `64`): Maximum total nodes in a single screener query.
- **`MaxFilterGroupNameLength`** (`integer`, default `32`): Maximum characters for custom group titles.
- **`ConditionDragStartDistance`** (`double`, default `4`): Pointer drag threshold for condition reordering.
- **`MaxConditionOffset`** (`integer`, default `500`): Maximum allowed historical bar lookback offset ($[-n]$).

### `CrossTickerAlignment`
- **`MaxGapBars`** (integer, default `30`, inclusive range `1..10000`): Number of consecutive primary bars without a matching comparison bar that a two-symbol calculation can bridge. A gap equal to the limit continues the segment. A longer gap restarts it, including warm-up; no future bar or forward-filled comparison price is used.
- A missing key uses 30. Out-of-range Int32 values use 30 (not clamped); the first resolving consumer with a logger warns once per settings instance. Malformed or overflowing values retain the normal configuration binding error. The GUI About page and MCP `sa_get_capabilities` with `includeLimits: true` each show their own process's effective value. One host does not write or synchronize the other's settings.
- Sources: [settings and bounds](../../StockAnalyzer.Core/Models/Settings/CrossTickerAlignmentSettings.cs), [option binding](../../StockAnalyzer.Core/Services/StockAnalyzerOptionsServiceCollectionExtensions.cs), [calculation](../indicators_formulas.md), [architecture](../SA_ARCHITECTURE_RULES.md).

### `ScatterMetrics`
Scatter plot analysis limits (`ScatterMetricSettings`).
- **`MaxRegisteredMetrics`** (`integer`, default `32`): Maximum registered metric definitions.
- **`MaxOffset`** (`integer`, default `500`): Maximum bar offset allowed for scatter metrics.
- **`MaxParallelism`** (`integer`, default `10`): Maximum concurrent calculation tasks when auto-scaling is disabled.
- **`AutoScaleParallelism`** (`boolean`, default `false`): When `true`, dynamically scales scatter calculation workers via `HardwareConcurrencyPolicy` (reserving `2` CPU cores, capped at `16`).
- **`InputDebounceMilliseconds`** (`integer`, default `300`): UI input debounce duration.

### `Tickers`
Ticker list autoplay and scope settings (`TickersSettings`).
- **`AutoPlayDefaultIntervalSeconds`** (`integer`, default `5`, range `[1, 3600]`): Default timer cadence for stepping through symbols.
- **`AutoPlayMaxIntervalSeconds`** (`integer`, default `3600`): Upper bound for autoplay cadence.
- **`AutoPlayDefaultStopAtListEnd`** (`boolean`, default `true`): If true, stops playback when reaching the final ticker.
- **`AutoPlayDefaultStopOnListChange`** (`boolean`, default `true`): If true, halts playback if the ticker filter/list changes.

### `PythonIpc` & `PythonPackageCheck`
Low-level process communication parameters.
- **`RequestTimeoutMs`** (`integer`, default `60000`): IPC command timeout.
- **`MaxResponseBytes`** (`integer`, default `16777216` [16 MiB]): Max pipe buffer read limit.
- **`MaxTimeoutRetries`** (`integer`, default `1`): Number of pipe reconnect attempts after a timeout.
- **`ImportProbeTimeoutSeconds`** (`integer`, default `60`): Timeout for package import validation script.
- **`UpdateCheckTimeoutSeconds`** (`integer`, default `5`): Timeout for checking PyPI updates.
- **`UpdateCheckRequestTimeoutSeconds`** (`integer`, default `3`): HTTP request timeout for update metadata.

### `Backtest`
Backtest validation rules and tree constraints (`BacktestSettings`).
- **`MaxConditionOffset`** (`integer`, default `500`): Max historical offset for condition indicators.
- **`MaxConditionTreeDepth`** (`integer`, default `8`): Nesting depth limit for entry/exit condition trees.
- **`MaxConditionTreeNodes`** (`integer`, default `64`): Maximum nodes per strategy tree.
- **`MaxConditionGroupNameLength`** (`integer`, default `32`): Group title character length cap.
- **`ConditionDragStartDistance`** (`double`, default `4`): Minimum pointer displacement for drag operations.

### `DrawingInteraction`
Undo/Redo memory and performance management (`DrawingInteractionSettings`).
- **`MaxHistoryEntriesPerContext`** (`integer`, default `128`): Max undo steps per chart window.
- **`MaxHistoryPayloadBytesPerContext`** (`integer`, default `67108864` [64 MiB]): Max memory quota for single context history.
- **`MaxSessionHistoryPayloadBytes`** (`integer`, default `268435456` [256 MiB]): Total global undo history budget.
- **`MaxStrokeSamples`** (`integer`, default `65536`): Maximum coordinate vertices for freehand/brush curves.

### `PatternRecognition` & `MarketStructure`
- **`PatternRecognition.MinWindow`** (`integer`, default `20`): Minimum candle window for pattern scan.
- **`PatternRecognition.MaxWindow`** (`integer`, default `60`): Maximum candle window for pattern scan.
- **`PatternRecognition.WindowStep`** (`integer`, default `5`): Window increment step.
- **`PatternRecognition.DefaultThreshold`** (`double`, default `0.5`): Minimum correlation / confidence score.
- **`MarketStructure.ZigzagThresholdPercent`** (`double`, default `5.0`): Minimum price change percentage for ZigZag pivot swings.

### `Infrastructure`
IPC and processing bounds (`InfrastructureSettings`).
- **`PipeName`** (`string`, default `"StockAnalyzerPipe"`): Windows named pipe / Unix domain socket name.
- **`PipeConnectionTimeoutMs`** (`integer`, default `5000`): Client pipe connection timeout.
- **`ScreenerMaxParallelism`** (`integer`, default `10`): Maximum parallel CPU workers for screening scans when auto-scaling is disabled.
- **`AutoScaleScreenerParallelism`** (`boolean`, default `false`): When `true`, dynamically scales screener workers via `HardwareConcurrencyPolicy` (reserving `2` CPU cores, capped at `16`).

### `Localization`
- **`ResourcePath`** (`string`, default `"Resources/Locales"`): Relative folder containing `{locale}.json` translation files.

### `Resilience`
Polly-style circuit breaker rules for external services (`ResilienceSettings`).
- **`MinimumThroughput`** (`integer`, default `3`): Minimum calls required before evaluating failure ratio.
- **`FailureRatio`** (`double`, default `0.5`, range `[0.0, 1.0]`): Failure threshold to trip circuit.
- **`BreakDurationMs`** (`integer`, default `30000`): Duration circuit remains open before half-open probe.
- **`SamplingDurationMs`** (`integer`, default `60000`): Rolling evaluation window.

### `Logging`
Serilog file and console logging sinks.
- **`LogDirectory`** (`string`, default `"logs"`): Relative folder for rolling log files.
- **`MinimumLevel`** (`string`, default `"Information"`): Serilog level (`"Verbose"`, `"Debug"`, `"Information"`, `"Warning"`, `"Error"`, `"Fatal"`).

### `MarketDataSettings`
Canonical paths for time-series parquet data and symbol coverage.
- **`DailyDataPath`** (`string`, default `"Data/Daily"`): Folder holding daily candle parquet files.
- **`WeeklyDataPath`** (`string`, default `"Data/Weekly"`): Folder holding weekly candle parquet files.
- **`MonthlyDataPath`** (`string`, default `"Data/Monthly"`): Folder holding monthly candle parquet files.
- **`MetadataPath`** (`string`, default `"Data/Metadata"`): Folder holding strategy metadata (`{ticker}.meta.parquet`) and signal bundles.
- **`TickerListPath`** (`string`, default `"StockAnalyzer.Python/tickers.json"`): S&P 500 / universe ticker definitions. A JSON array of ticker strings. `StockAnalyzer.Python/tickers.example.json` (`["^GSPC"]`) ships as a reference template, and the GUI application creates `StockAnalyzer.Python/tickers.json` with `["^GSPC"]` at startup only when it is missing and data storage is writable (preserving existing ticker lists across overwrite upgrades); see `10_installation_and_data_pipeline.md`.
- File names below the folders above use the canonical ticker form (upper case, `-` instead of `.`, for example `7203-T.parquet`); see `10_installation_and_data_pipeline.md`.
- **`TimeFrameCacheMaxEntries`** (`integer`, default `256`, hard `[1, 4096]`, standard `[20, 512]`): Maximum LRU entries held in `TimeFrameManager` candle cache.

### `Rendering`
Skia/GPU rendering resource limits (`RenderingSettings`).
- **`MaxGpuResourceSizeBytes`** (`integer` [Int64], default `134217728` [128 MiB], hard `[33554432, 536870912]`, standard `[67108864, 268435456]`): Maximum GPU resource cache budget passed to `SkiaOptions.MaxGpuResourceSizeBytes` at startup.

### `RlPortfolio`
Reinforcement learning multi-asset portfolio training defaults (`RlPortfolioSettings`).
- **`MaxSymbols`** (`integer`, default `50`, max `100`): Maximum concurrent symbols in portfolio environment.
- **`HoldoutPercent`** (`integer`, default `25`, range `[10, 50]`): Out-of-sample evaluation split.
- **`MaxWeightPercent`** (`integer`, default `100`, range `[1, 100]`): Maximum allocation per asset.
- **`PartitionMode`** (`string`, enum: `"Ratio"` [0], `"BlockCount"` [1]): Dataset splitting strategy. `"Ratio"` uses 3:1:1 calendar split; `"BlockCount"` aligns contiguous blocks back from recent history.
- **`MinimumTrainBars`** (`integer`, default `192`): Minimum bars required for training segment.
- **`MinimumValidationBars`** (`integer`, default `192`): Minimum bars required for validation segment.
- **`MinimumTestBars`** (`integer`, default `192`): Minimum bars required for testing segment.

### `NotesExternalSync` & `PortfoliosExternalSync`
How often the application looks for changes that another program (such as the MCP server) made to notes or to the portfolio.
- **`NotesExternalSync:PollSeconds`** (`integer`, default `5`, range `[1, 3600]`): Seconds between two checks for changed notes. A value that is not an integer or is outside the range is reported as a warning and replaced by the default.
- **`PortfoliosExternalSync:PollSeconds`** (`integer`, default `5`, range `[1, 3600]`): The same for the portfolio.

### `AiIntegration` (MCP server)
These settings are read by the MCP server from the `appsettings.json` in its own folder, not by the application. Only a part of the section is listed here; see `MCP_SERVER_COMMAND_REFERENCE.md` for the options and limits of the server.
- **`AiIntegration:PortfolioWrite:AllowModifyAppTransactions`** (`boolean`, default `false`): With `false`, the portfolio tools (`--enable-portfolio-write`) can update or delete only the transactions that were created through the MCP server. `true` also allows the transactions created in the application.
- **`AiIntegration:NotesWrite:AllowModifyAppNotes`** (`boolean`, default `false`): The same for notes and the note tools (`--enable-notes-write`).
- **`AiIntegration:HostMemoryShareRatio`** (`double`, default `0.5`, range `[0.1, 1.0]`): The share of the performance profile's working memory budget and parallelism that the MCP server uses.

### `StorageBroker` (optional single-writer service, Windows)
Controls whether History edits and managed ingestion route through the external `StockAnalyzer.StorageBroker` Windows service (`StorageBrokerOptions`). When omitted or `Enabled` is `false` (and no `Data/Config/storage_authority.json` managed marker exists), the desktop app runs in standard local writable mode with `.sa_undo` backup/restore.
- **`StorageBroker:Enabled`** (`boolean`, default `false`): Enables managed broker authority mode.
- **`StorageBroker:EndpointName`** (`string`, default `"StockAnalyzer.StorageBroker.v1"`): Local named-pipe endpoint name.
- **`StorageBroker:ExpectedServiceIdentity`** (`string?`, default `null`): Expected Windows service/account SID verified by clients on the pipe.
- **`StorageBroker:ManagedDataRoot`** / **`StorageBroker:BrokerStorageRoot`** (`string?`, default `null`): Root paths for managed data and broker staging/journal/archive/audit storage (host configuration only).
- **`StorageBroker:LogicalRootId`** (`string`, default `"default"`): Logical root identifier pinned in manifests and requests.
- **`StorageBroker:ConnectTimeoutMs`** / **`PreviewTimeoutMs`** / **`CommitTimeoutMs`** / **`RecoveryTimeoutMs`** (`integer`, defaults `3000`, `30000`, `60000`, `120000`): IPC timeouts in milliseconds.
- **`StorageBroker:ConsentChallengeTtlSeconds`** (`integer`, default `120`): Single-use validity window for elevated UAC transaction confirmation.
- **`StorageBroker:StagingMaxBytes`** (`long`, default `536870912`), **`JournalMaxBytes`** (`long`, default `268435456`), **`JournalRetentionDays`** (`integer`, default `30`), **`ArchiveMaxBytes`** (`long`, default `5368709120`), **`ArchiveRetentionDays`** (`integer`, default `365`), **`ArchiveWarningPercent`** (`integer`, default `80`), **`AuditMaxBytes`** (`long`, default `1073741824`), **`AuditRetentionYears`** (`integer`, default `3`): Retention and storage-quota bounds enforced by `StockAnalyzer.StorageBroker`.

---

## 3. Cross-Field Constraints & Validation Invariants

When creating or modifying `appsettings.json`, the configuration validator checks the following relational constraints at startup:
- **`PythonPackageCheck`**: `UpdateCheckRequestTimeoutSeconds` MUST be strictly less than `UpdateCheckTimeoutSeconds` (`UpdateCheckRequestTimeoutSeconds < UpdateCheckTimeoutSeconds`).
- **`Backtest`**: `MaxConditionTreeNodes` MUST be greater than or equal to `MaxConditionTreeDepth` (`MaxConditionTreeNodes >= MaxConditionTreeDepth`).
- **`Screener`**: `MaxFilterTreeNodes` MUST be greater than or equal to `MaxFilterTreeDepth` (`MaxFilterTreeNodes >= MaxFilterTreeDepth`).
- **`PatternRecognition`**: `MaxWindow` MUST be strictly greater than `MinWindow` (`MaxWindow > MinWindow`), and `DefaultThreshold` MUST satisfy $0.0 < \text{DefaultThreshold} \le 1.0$.
- **`MarketDataSettings`**: `TimeFrameCacheMaxEntries` MUST fall inside hard band `[1, 4096]` (validated both at startup and DI composition; values outside standard `[20, 512]` emit a warning).
- **`Rendering`**: `MaxGpuResourceSizeBytes` MUST fall inside hard band `[33554432, 536870912]` when explicitly set as an integer in non-design mode (values outside standard `[67108864, 268435456]` emit a warning at startup).
- **`Prediction`**: When non-null, `IntraOpNumThreads` MUST be in `[1, 64]` and `InterOpNumThreads` MUST be in `[1, 16]` (`0` is rejected at startup and ONNX session creation).

---

## 4. Complete Reference Example

```json
{
  "ThemeSettings": {
    "ChartBackground": "#FAEABB",
    "GridLineColor": "#D3D3D3",
    "AxisTextColor": "#000000",
    "CrosshairColor": "#808080",
    "BullishColor": "#FF0000",
    "BearishColor": "#008000",
    "NeutralColor": "#808080",
    "VolumeUpColor": "#80FF0000",
    "VolumeDownColor": "#80008000",
    "RulerFillColor": "#1E0000FF",
    "RulerStrokeColor": "#0000FF"
  },
  "Chart": {
    "DefaultSymbol": "AAPL"
  },
  "Layout": {
    "MaxPanelTabs": 16,
    "MaxTabReorderDistance": 100
  },
  "Prediction": {
    "ModelPath": "trend_predictor.onnx",
    "WindowSize": 60,
    "FeatureMode": "OhlcvMinMax",
    "ConfidenceThreshold": 0.5,
    "InputNodeName": null,
    "OutputNodeName": null,
    "ClassLabels": [ "Up", "Down", "Neutral" ],
    "RetryMaxAttempts": 3,
    "RetryBaseDelayMs": 50,
    "RetryMaxDelayMs": 500,
    "IntraOpNumThreads": 1,
    "InterOpNumThreads": 1,
    "AllowIntraOpSpinning": false
  },
  "PredictionMonitoring": {
    "Backend": "Sqlite",
    "BusyTimeoutSeconds": 5,
    "OutboxPollIntervalSeconds": 60,
    "SchedulerPollIntervalSeconds": 60,
    "LeaseRetryIntervalMilliseconds": 250,
    "HealthEvaluationIntervalSeconds": 60,
    "AttestedManifestMaxBytes": 67108864,
    "AttestedWorkingCopyRetentionMinutes": 60,
    "AttestedSources": [
      {
        "Symbol": "AAPL",
        "Timeframe": "Daily",
        "ProviderId": "provider_prod_1",
        "InstrumentId": "NASDAQ_AAPL"
      }
    ]
  },
  "Python": {
    "PythonPath": null,
    "MaxRetries": 3,
    "BackoffMs": 1000,
    "HealthCheckIntervalMs": 5000,
    "PipeConnectPollIntervalMs": 100,
    "DisposeWaitMs": 1000,
    "SyncTimeoutMinutes": 2,
    "EssentialPackages": [
      "setuptools",
      "wheel",
      "polars",
      "pandas",
      "yfinance",
      "pyarrow"
    ]
  },
  "SmartScreener": {
    "ScreeningDataPath": "Data/Screening/latest_screening_data.json"
  },
  "Screener": {
    "DefaultSymbols": [ "AAPL", "MSFT", "GOOGL" ],
    "MaxFilterTreeDepth": 8,
    "MaxFilterTreeNodes": 64,
    "MaxFilterGroupNameLength": 32,
    "ConditionDragStartDistance": 4,
    "MaxConditionOffset": 500
  },
  "CrossTickerAlignment": {
    "MaxGapBars": 30
  },
  "ScatterMetrics": {
    "MaxRegisteredMetrics": 32,
    "MaxOffset": 500,
    "MaxParallelism": 10,
    "AutoScaleParallelism": false,
    "InputDebounceMilliseconds": 300
  },
  "Tickers": {
    "AutoPlayDefaultIntervalSeconds": 5,
    "AutoPlayMaxIntervalSeconds": 3600,
    "AutoPlayDefaultStopAtListEnd": true,
    "AutoPlayDefaultStopOnListChange": true
  },
  "PythonIpc": {
    "RequestTimeoutMs": 60000,
    "MaxResponseBytes": 16777216,
    "MaxTimeoutRetries": 1
  },
  "PythonPackageCheck": {
    "ImportProbeTimeoutSeconds": 60,
    "UpdateCheckTimeoutSeconds": 5,
    "UpdateCheckRequestTimeoutSeconds": 3
  },
  "Backtest": {
    "MaxConditionOffset": 500,
    "MaxConditionTreeDepth": 8,
    "MaxConditionTreeNodes": 64,
    "MaxConditionGroupNameLength": 32,
    "ConditionDragStartDistance": 4
  },
  "DrawingInteraction": {
    "MaxHistoryEntriesPerContext": 128,
    "MaxHistoryPayloadBytesPerContext": 67108864,
    "MaxSessionHistoryPayloadBytes": 268435456,
    "MaxStrokeSamples": 65536
  },
  "PatternRecognition": {
    "MinWindow": 20,
    "MaxWindow": 60,
    "WindowStep": 5,
    "DefaultThreshold": 0.5
  },
  "MarketStructure": {
    "ZigzagThresholdPercent": 5.0
  },
  "Infrastructure": {
    "PipeName": "StockAnalyzerPipe",
    "PipeConnectionTimeoutMs": 5000,
    "ScreenerMaxParallelism": 10,
    "AutoScaleScreenerParallelism": false
  },
  "Localization": {
    "ResourcePath": "Resources/Locales"
  },
  "Resilience": {
    "CircuitBreaker": {
      "MinimumThroughput": 3,
      "FailureRatio": 0.5,
      "BreakDurationMs": 30000,
      "SamplingDurationMs": 60000
    }
  },
  "Logging": {
    "LogDirectory": "logs",
    "MinimumLevel": "Information"
  },
  "MarketDataSettings": {
    "DailyDataPath": "Data/Daily",
    "WeeklyDataPath": "Data/Weekly",
    "MonthlyDataPath": "Data/Monthly",
    "MetadataPath": "Data/Metadata",
    "TickerListPath": "StockAnalyzer.Python/tickers.json",
    "RsRatingMaxStaleCalendarDays": 10,
    "RsRatingRefreshDebounceMilliseconds": 500,
    "TimeFrameCacheMaxEntries": 256
  },
  "Rendering": {
    "MaxGpuResourceSizeBytes": 134217728
  },
  "RlPortfolio": {
    "MaxSymbols": 50,
    "HoldoutPercent": 25,
    "MaxWeightPercent": 100,
    "PartitionMode": "Ratio",
    "MinimumTrainBars": 192,
    "MinimumValidationBars": 192,
    "MinimumTestBars": 192
  }
}
```
