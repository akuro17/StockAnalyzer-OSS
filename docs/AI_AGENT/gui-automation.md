# AI-Only GUI Automation Reference

**Audience: AI Agents (UI Automation / Computer-Use Fallback Contract)**

Use this reference **only** for workflows routed to `GUI_REQUIRED` in the [MCP vs. GUI Routing Matrix](routing-matrix.md). Every `AutomationId` listed below is verified verbatim in the application's Avalonia XAML views (`AutomationProperties.AutomationId`).

For analysis, screening, Legacy backtesting, indicator calculations, and opt-in Notes/Portfolio/Chart-Export/Sandbox-ML operations, prefer `StockAnalyzer.McpServer` instead of GUI automation.

## Common Status & Notification Signals

| Control Purpose | Verified `AutomationId` |
| :--- | :--- |
| Main window status banner container | `StatusBanner` |
| Status banner item | `StatusBanner_Item` |
| Toast overlay container | `ToastOverlay_Banner` |
| Toast overlay message text | `ToastOverlay_Message` |

---

## Workflow 1: First-Run Environment & Python/ONNX Setup

```yaml
workflow_id: gui_bootstrap_python_setup
purpose: Prepare Python virtual environment and ML/ONNX dependencies before training or prediction
preconditions:
  - StockAnalyzer Avalonia application launched and main window responsive
entry_menu_path: "Tools > Settings > Python"
steps:
  - step: 1
    action: click
    automation_id: Menu_Tools
    expected_state: "Tools menu expanded"
  - step: 2
    action: click
    automation_id: Menu_ThemeSettings
    expected_state: "Settings_Window visible"
  - step: 3
    action: select_tree_item
    automation_id: Settings_CategoryTreeView
    input: "Python"
    expected_state: "Settings_HeaderTitle displays Python"
  - step: 4
    action: click
    automation_id: PythonSettings_Btn_AutoUpdate
    input: null
    expected_state: "Auto-update command starts (button becomes disabled while busy)"
  - step: 5
    action: read_text
    automation_id: PythonSettings_StatusMessage
    expected_state: "Completion or diagnostic status message displayed"
async_completion_signal:
  - "PythonSettings_Btn_AutoUpdate returns to enabled state and PythonSettings_StatusMessage reports completion"
post_verification_mcp:
  - tool: sa_get_capabilities
    expect: "Server reports healthy capabilities and configured limits"
error_recovery:
  - condition: "Auto-update fails behind proxy, firewall, or missing system runtime"
    rule: "Use PythonSettings_Btn_ConfigureManually or pause and report the status text to the user."
blocker_escalation:
  - "OS security warnings, corporate proxy authentication, or multi-GB package downloads require user consent or wait extension."
```

---

## Workflow 2: Add Ticker & Historical Data Sync (Including Invalid-Bar Recovery)

```yaml
workflow_id: gui_add_ticker_and_sync
purpose: Register symbols and populate/re-fetch Data/Daily OHLCV bars before MCP analysis
preconditions:
  - StockAnalyzer Avalonia application launched
  - Network access permitted by host OS
entry_menu_path: "Tools > Add Ticker / Tickers tab > Sync All"
steps:
  - step: 1
    action: click
    automation_id: Menu_Tools
    expected_state: "Tools menu expanded"
  - step: 2
    action: click
    automation_id: Menu_AddTicker
    expected_state: "AddTicker_Window visible"
  - step: 3
    action: input_text
    automation_id: AddTicker_SearchTextBox
    input: "<symbol, e.g. AAPL or 7203.T>"
    expected_state: "Matching suggestion appears"
  - step: 4
    action: click
    automation_id: AddTicker_Btn_Add
    expected_state: "Symbol added; close or dismiss AddTicker_Window (cancel: AddTicker_Btn_Cancel)"
  - step: 5
    action: click
    automation_id: GridMenu_SyncSelected
    note: "Context menu on selected ticker rows in Tickers tab (or group context menu Sync action) opens SyncWindow_Root"
    expected_state: "SyncWindow_Root visible"
  - step: 6
    action: expand
    automation_id: SyncWindow_AdvancedSettings
    expected_state: "Sync options visible"
  - step: 7
    action: check
    automation_id: SyncWindow_TimeSeriesCheckbox
    expected_state: "Time-series sync enabled"
  - step: 8
    action: check
    automation_id: SyncWindow_ForcePeriodDownloadCheckbox
    note: "Required for invalid-bar re-fetch; leave SyncWindow_FullHistoryCheckbox unchecked for bounded lookback"
    expected_state: "Lookback re-fetch enabled"
  - step: 9
    action: set_value
    automation_id: SyncWindow_LookbackYears
    input: ">= (currentYear - invalidBarYear)"
    expected_state: "Lookback period covers target date"
  - step: 10
    action: click
    automation_id: SyncWindow_Btn_Start
    expected_state: "Sync starts; SyncWindow_Btn_Stop available for abort"
async_completion_signal:
  - "SyncWindow_SyncingCount reaches 0 and SyncWindow_StatusMessage reports completion"
  - "Close dialog via SyncWindow_Btn_Close after checking SyncWindow_ErrorCount"
post_verification_mcp:
  - tool: sa_get_symbol_coverage
    expect: "Stored bar counts populated and invalidBarCount == 0"
error_recovery:
  - condition: "Upstream provider defect returns identical invalid OHLCV bar"
    rule: "DO NOT edit Parquet files manually or clamp values. Keep stored file intact and record {symbol, date, violation, check_date}."
  - condition: "Transient HTTP/rate-limit error (SyncWindow_ErrorCount > 0)"
    rule: "Wait and retry failed rows inside SyncWindow_Root or close and escalate."
```

---

## Workflow 3: Legacy Template Migration (`TEMPLATE_MIGRATION_PENDING`)

```yaml
workflow_id: gui_migrate_legacy_template
purpose: Resolve TEMPLATE_MIGRATION_PENDING before calling MCP screener/backtest tools on legacy templates
preconditions:
  - An MCP tool call returned error code TEMPLATE_MIGRATION_PENDING
entry_menu_path: "Tools > Backtest (or Tools > Screener for screener templates)"
steps:
  - step: 1
    action: click
    automation_id: Menu_Tools
    expected_state: "Tools menu expanded"
  - step: 2
    action: click
    automation_id: Menu_Backtest
    expected_state: "Backtest_Window visible (tab: Backtest_Tab_Indicator)"
  - step: 3
    action: select_item
    automation_id: Backtest_Condition_TemplateList
    input: "<legacy backtest template name>"
    expected_state: "Application loads and converts template to current schema"
  - step: 4
    action: click
    automation_id: Backtest_Condition_SaveTemplate
    expected_state: "Migrated backtest template saved"
screener_template_fallback:
  entry_automation_id: Menu_Screener
  note: "Screener template list controls do not yet expose dedicated AutomationIds; select the legacy template and re-save by visible label/tooltip."
async_completion_signal:
  - "Template loads without migration warning and appears in sa_list_templates without error"
post_verification_mcp:
  - tool: sa_get_template_detail
    expect: "Returns authoritative MCP JSON conditions with zero TEMPLATE_MIGRATION_PENDING error"
error_recovery:
  - condition: "Template references removed or incompatible indicator parameter"
    rule: "Report exact Backtest_Condition_BlockedReason text and stop; do not invent replacement parameters."
```

---

## Workflow 4: MCP Server Settings & Launch Configuration

```yaml
workflow_id: gui_configure_mcp_server
purpose: Configure token-saving presets, toolset profiles, and launch StockAnalyzer.McpServer from GUI
preconditions:
  - StockAnalyzer Avalonia application launched
entry_menu_path: "Tools > Settings > McpServer (launch directly via Tools > McpServer)"
steps:
  - step: 1
    action: click
    automation_id: Menu_Tools
    expected_state: "Tools menu expanded"
  - step: 2
    action: click
    automation_id: Menu_ThemeSettings
    expected_state: "Settings_Window visible"
  - step: 3
    action: select_tree_item
    automation_id: Settings_CategoryTreeView
    input: "McpServer"
    expected_state: "Settings_HeaderTitle displays McpServer"
  - step: 4
    action: click
    automation_id: McpServerSettings_Btn_ApplyRecommendedPreset
    note: "Alternative: McpServerSettings_Btn_ApplyProgressivePreset for progressive discovery only"
    expected_state: "Preset checkboxes updated (McpServerSettings_ProgressiveDiscovery, McpServerSettings_UseTextOnlyResponse, McpServerSettings_CompactDefaults)"
  - step: 5
    action: click_optional
    automation_id: McpServerSettings_Btn_ApplyRecommendedTokens
    expected_state: "McpServerSettings_MaxResponseTokens set to recommended strict cap"
  - step: 6
    action: check_optional
    automation_id: McpServerSettings_EnableDiscussion
    expected_state: "Discussion flag enabled when multi-agent board is required"
  - step: 7
    action: select_optional
    automation_id: McpServerSettings_Toolset_All
    note: "Or granular profiles: McpServerSettings_Toolset_Core, McpServerSettings_Toolset_Technical, McpServerSettings_Toolset_TechnicalExtended"
    expected_state: "Desired toolset profile checked"
  - step: 8
    action: verify_no_error
    automation_id: McpServerSettings_SaveFailureMessage
    note: "Also inspect McpServerSettings_Error_MaxResponseTokens"
    expected_state: "No validation or save error visible"
  - step: 9
    action: click_optional
    automation_id: Menu_McpServer
    note: "Under Menu_Tools; starts StockAnalyzer.McpServer adjacent to host app"
    expected_state: "Server launched with saved configuration"
async_completion_signal:
  - "No McpServerSettings_SaveFailureMessage shown after saving"
post_verification_mcp:
  - tool: sa_get_capabilities
    expect: "compactDefaults and active toolset match saved settings"
error_recovery:
  - condition: "Validation error in McpServerSettings_Error_MaxResponseTokens"
    rule: "Reset via McpServerSettings_Btn_ApplyRecommendedTokens and save again."
```

---

## Workflow 5: Analysis Fallbacks Outside MCP (Scatter & Backtest UI)

```yaml
workflow_id: gui_analysis_fallbacks
purpose: Execute analysis surfaces not exposed in MCP (Scatter analysis, non-Legacy backtest execution models)
preconditions:
  - Market data synced (Workflow 2)
entry_menu_path: "Scatter tab / Tools > Backtest"
steps:
  - step: 1
    action: select_combo
    automation_id: Scatter_XMetricCombo
    input: "<registered X metric>"
    expected_state: "X-axis metric selected"
  - step: 2
    action: select_combo
    automation_id: Scatter_YMetricCombo
    input: "<registered Y metric>"
    expected_state: "Y-axis metric selected; if empty, check Scatter_EmptyState or open Scatter_RegisterMetricsButton"
  - step: 3
    action: click_optional
    automation_id: Menu_Backtest
    note: "For non-Legacy backtest execution models inside Backtest_Window"
    expected_state: "Backtest_Window visible (Backtest_Tab_Configuration, Backtest_Tab_Indicator, Backtest_Tab_TradingSignal, Backtest_Tab_Results)"
  - step: 4
    action: input_text
    automation_id: Backtest_Symbol
    input: "<symbol>"
    expected_state: "Target symbol selected"
  - step: 5
    action: click
    automation_id: Backtest_RunButton
    expected_state: "Backtest runs (abort via Backtest_CancelButton); observe Backtest_StateText"
async_completion_signal:
  - "Backtest_StateText transitions to completed state and Backtest_Results_SummaryContainer populates"
error_recovery:
  - condition: "Backtest_Condition_BlockedReason is non-empty"
    rule: "Fix the reported condition error before clicking Backtest_RunButton."
```

---

## Workflow 6: Production ML/RL Training & Model Registration

MCP `--enable-execution` runs inside a temporary OS sandbox only and **never** registers trained models. Use the GUI windows below for production training and model generation activation.

```yaml
workflow_id: gui_production_ml_rl_training
purpose: Run production supervised/RL training and manage registered model generations
preconditions:
  - Python/ONNX setup complete (Workflow 1)
  - Data coverage verified with sa_get_symbol_coverage (Workflow 2)
entry_menu_path: "Tools > Training Wizard / Tools > Prediction Models"
steps:
  - step: 1
    action: click
    automation_id: Menu_Tools
    expected_state: "Tools menu expanded"
  - step: 2
    action: click
    automation_id: Menu_TrainingWizard
    expected_state: "Training Wizard window visible"
  - step: 3
    action: check_optional
    automation_id: TrainingWizard_CalibrationCheck
    note: "Optional CPCV: TrainingWizard_CpcvCheck, TrainingWizard_CpcvGroups, TrainingWizard_CpcvTestGroups; Clip: TrainingWizard_ClipSigmaInput"
    expected_state: "Training options configured"
  - step: 4
    action: verify_no_blocker
    automation_id: TrainingWizard_StartBlocker
    note: "Also inspect TrainingWizard_PeriodStatus, TrainingWizard_RequirementWarning, TrainingWizard_SampleLimitWarning"
    expected_state: "No start blocker message present"
  - step: 5
    action: record_text
    automation_id: TrainingWizard_RunId
    expected_state: "Run identifier captured before/after launch"
  - step: 6
    action: click
    automation_id: TrainingWizard_Btn_Start
    note: "Cancel via TrainingWizard_Btn_Cancel; close via TrainingWizard_Btn_Close after completion"
    expected_state: "Production training job started"
  - step: 7
    action: click
    automation_id: Menu_PredictionModels
    note: "Under Menu_Tools; opens Prediction Models window to inspect/activate generations. Single-symbol RL menu: Menu_RlTraining; Portfolio RL menu: Menu_PortfolioRl"
    expected_state: "Prediction Models window visible"
async_completion_signal:
  - "Training job finishes cleanly and new generation appears in sa_list_models"
post_verification_mcp:
  - tool: sa_list_models
    expect: "Newly registered model generation is listed"
error_recovery:
  - condition: "TrainingWizard_StartBlocker or TrainingWizard_ClipSigmaError is non-empty"
    rule: "Stop and satisfy the listed prerequisite; never bypass validation."
```

---

## Workflow 7: Notes GUI-Only Actions

Create, update, bulk upsert, move to trash, and diagnostics are supported by MCP with `--enable-notes-write`. The following actions are `GUI_REQUIRED` in the app's Notes view:

- Pin / unpin note
- File attachments management
- Reply / quote threading
- Restore from trash
- Permanent delete from trash

> Current Notes views use standard Avalonia controls without dedicated `AutomationId`s yet; when automating these actions, match by visible button label/tooltip and verify post-state via `sa_search_notes` or `sa_list_trashed_notes` (when `--enable-notes-write` is enabled).

---

## Workflow 8: Autonomous Execution Blockers & Escalation Rules

| Blocker Category | Examples | Required AI Behavior |
| :--- | :--- | :--- |
| OS / Security Gates | SmartScreen, firewall prompts, file permission dialogs | Stop and escalate to user; never bypass OS security checks. |
| First-Time Large Downloads | Python packages, ONNX runtimes, full multi-year sync | Extend timeout appropriately; poll status text (`PythonSettings_StatusMessage` / `SyncWindow_StatusMessage`); abort cleanly on stall. |
| Upstream Provider Defects | Repeated invalid OHLCV bars after force re-fetch | Keep file intact (no manual edits/clamping); record `{symbol, date, violation, check_date}` and escalate. |
| Destructive Confirmations | Permanent note delete, portfolio reset | Never auto-confirm without explicit user instruction. |
| Long-Running ML/RL Jobs | Multi-hour GPU/CPU training runs | Record `TrainingWizard_RunId`, check periodically, and escalate if wall-clock budget is exceeded. |
