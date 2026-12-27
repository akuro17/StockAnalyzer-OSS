using System;
using System.Collections.Generic;

namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// Represents the root settings object for an entire workspace profile.
/// This includes global settings like the active theme and the list of active indicators.
/// </summary>
public class WorkspaceSettings
{
    public const int CurrentSchemaVersion = 2;

    /// <summary>
    /// Schema version of the workspace format for forward/backward compatibility validation.
    /// </summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>
    /// Legacy version property maintained for backward compatibility with Version 1 schema.
    /// </summary>
    public int Version
    {
        get => SchemaVersion;
        set => SchemaVersion = value;
    }

    public string Name { get; set; } = "Default Profile";
    public DateTime LastModified { get; set; } = DateTime.Now;

    /// <summary>
    /// Global theme settings key-value pair, stored decoupled from Avalonia to allow Core serialization.
    /// Values are typically hex strings, e.g. "ChartBackground":"#FAEABB".
    /// </summary>
    public Dictionary<string, string> ThemeSettings { get; set; } = new();

    /// <summary>
    /// The list of active indicators configured in this workspace.
    /// </summary>
    public List<CoreIndicatorSettings> Indicators { get; set; } = new();

    /// <summary>
    /// Workspace layout properties
    /// </summary>
    public double LeftPanelWidth { get; set; } = 200;
    public double RightPanelWidth { get; set; } = 200;
    public double TopPanelHeight { get; set; } = 200;
    public double BottomPanelHeight { get; set; } = 200;
    public bool IsLeftPanelVisible { get; set; } = true;
    public bool IsRightPanelVisible { get; set; } = true;
    public bool IsTopPanelVisible { get; set; } = false;
    public bool IsBottomPanelVisible { get; set; } = false;
    public bool IsLeftPanelPinned { get; set; } = true;
    public bool IsRightPanelPinned { get; set; } = true;
    public bool IsTopPanelPinned { get; set; } = true;
    public bool IsBottomPanelPinned { get; set; } = true;

    /// <summary>
    /// Stores the selected tab index for each panel (Left, Right, Top, Bottom).
    /// </summary>
    public Dictionary<string, int> PanelSelectedTabIndices { get; set; } = new();

    /// <summary>
    /// Stores the ordered list of tab IDs for each panel (Left, Right, Top, Bottom).
    /// </summary>
    public Dictionary<string, List<string>> PanelTabIds { get; set; } = new();

    /// <summary>
    /// Stores the active ticker symbol.
    /// </summary>
    public string? SelectedTicker { get; set; }

    /// <summary>
    /// Stores the active timeframe (e.g., "Daily", "Weekly").
    /// </summary>
    public string? SelectedTimeframe { get; set; }

    /// <summary>
    /// Stores the maximum number of candles to load (Period).
    /// </summary>
    public int MaxCandleCount { get; set; } = 200;

    public string? ChartType { get; set; }
    public bool IsMainWindowVisible { get; set; } = true;
    public bool IsSubWindowVisible { get; set; } = true;

    /// <summary>
    /// Whether metadata sync is enabled by default in the sync window.
    /// </summary>
    public bool IsMetadataSyncEnabled { get; set; } = true;

    /// <summary>
    /// Whether imputation of missing metadata indicators is enabled by default in the sync window.
    /// </summary>
    public bool IsImputeMissingMetadataEnabled { get; set; } = false;

    /// <summary>
    /// Whether time series sync is enabled by default in the sync window.
    /// </summary>
    public bool IsTimeSeriesSyncEnabled { get; set; } = true;

    /// <summary>
    /// Whether auto sync is enabled by default in the sync window.
    /// </summary>
    public bool IsAutoSyncEnabled { get; set; } = true;

    /// <summary>
    /// Whether full history sync is enabled by default in the sync window.
    /// </summary>
    public bool IsFullHistoryEnabled { get; set; } = false;

    /// <summary>
    /// Whether to force download time-series data anew within the Lookback Period range instead of incremental sync.
    /// </summary>
    public bool IsForcePeriodDownloadEnabled { get; set; } = false;

    /// <summary>
    /// Number of latest time series records to delete before fetching new data in the sync window.
    /// Volatile safety default: always initialized to 0 (do not delete) per session to prevent accidental re-deletion.
    /// </summary>
    public int DeleteLatestBarsCount { get; set; } = 0;

    /// <summary>
    /// Synchronization delay between tickers in seconds.
    /// </summary>
    public decimal SyncDelaySeconds { get; set; } = 3.0m;

    /// <summary>
    /// Synchronization minimum delay between tickers in seconds.
    /// </summary>
    public decimal SyncDelayMinSeconds { get; set; } = 3.0m;

    /// <summary>
    /// Synchronization maximum delay between tickers in seconds.
    /// </summary>
    public decimal SyncDelayMaxSeconds { get; set; } = 5.0m;

    /// <summary>
    /// Default lookback period (years) for synchronization when full history is disabled.
    /// SSoT for every layer that needs a fallback (view models, settings restore).
    /// </summary>
    public const int DefaultStartSyncPeriodYears = 10;

    /// <summary>
    /// Number of years to synchronize when full history is disabled.
    /// </summary>
    public int StartSyncPeriodYears { get; set; } = DefaultStartSyncPeriodYears;

    /// <summary>
    /// Sidebar width in the TickerList (Watchlist) panel.
    /// </summary>
    public double TickerListSidebarWidth { get; set; } = 200;

    /// <summary>
    /// The list of visible columns in the TickerList (member names).
    /// </summary>
    public List<string> TickerListVisibleColumns { get; set; } = new();

    /// <summary>
    /// The list of visible columns in the Backtest Trade History table.
    /// If empty or null, all columns are visible by default.
    /// </summary>
    public List<string> BacktestTradeVisibleColumns { get; set; } = new();

    /// <summary>
    /// The list of visible metric names in the Backtest Metrics table.
    /// If empty or null, all metrics are visible by default.
    /// </summary>
    public List<string> BacktestMetricVisibleNames { get; set; } = new();

    /// <summary>
    /// Custom column widths mapped by column member name.
    /// </summary>
    public Dictionary<string, string> TickerListColumnWidths { get; set; } = new();

    /// <summary>
    /// Column Customization template selected per ticker list (sidebar node Id -> ColumnTemplate Id).
    /// A list without an entry uses "Active Columns" (the working set stored in <see cref="TickerListVisibleColumns"/>).
    /// </summary>
    public Dictionary<Guid, Guid> TickerListColumnTemplateByList { get; set; } = new();

    /// <summary>
    /// Column Customization template selected while the selection scope is <see cref="TickerColumnSelectionScope.Shared"/>
    /// (one selection for all ticker lists). <see cref="Guid.Empty"/> = "Active Columns". Stored independently of
    /// <see cref="TickerListColumnTemplateByList"/>, which is kept untouched while the scope is Shared.
    /// </summary>
    public Guid TickerListSharedColumnTemplateId { get; set; } = Guid.Empty;

    /// <summary>
    /// The list of visible columns in the Screener Results grid (member names).
    /// </summary>
    public List<string> ScreenerResultsVisibleColumns { get; set; } = new();

    /// <summary>
    /// The ID of the currently selected watchlist.
    /// </summary>
    public Guid? SelectedWatchlistId { get; set; }

    /// <summary>
    /// The member name of the column currently used for sorting in the TickerList.
    /// </summary>
    public string? TickerListSortColumn { get; set; }

    /// <summary>
    /// The direction of sorting (None=0, Ascending=1, Descending=2).
    /// </summary>
    public int TickerListSortDirection { get; set; }

    /// <summary>
    /// The list of user-defined watchlist profiles.
    /// </summary>
    public List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> WatchlistProfiles { get; set; } = new()
    {
        new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(Guid.NewGuid(), "Default", IndicatorColor.Gray)
    };

    /// <summary>
    /// The list of currently detached tabs and their location metadata.
    /// </summary>
    public List<DetachedTabInfo> DetachedTabs { get; set; } = new();

    /// <summary>
    /// Configuration data for panel charts, such as sync toggles and local configurations.
    /// </summary>
    public List<PanelChartSettings> PanelCharts { get; set; } = new();

    /// <summary>
    /// Root-level user-defined tag filters.
    /// </summary>
    public List<FilterSettings> TagFilters { get; set; } = new();

    /// <summary>
    /// User-added custom parent categories for the Tickers tab's left-column category list.
    /// Does not include the built-in All Ticker/Watchlist/Portfolio categories, which are fixed.
    /// </summary>
    public List<TickerParentCategorySettings> CustomTickerCategories { get; set; } = new();

    /// <summary>
    /// Persistent workspace-level state of the main chart's Information HUD card.
    /// </summary>
    public Drawing.InformationHudSettings? InformationHud { get; set; }
}

/// <summary>
/// Simple DTO for persisting detached tab state.
/// </summary>
public class DetachedTabInfo
{
    public string TabId { get; set; } = string.Empty;
    public string? OriginalPanelName { get; set; }

    /// <summary>
    /// The ID of the detached window container this tab belongs to.
    /// Tabs with the same ContainerId will be grouped together upon restoration.
    /// </summary>
    public string? ContainerId { get; set; }

    /// <summary>
    /// Whether the tab was an independent window (factory-spawned).
    /// </summary>
    public bool IsIndependent { get; set; }

    /// <summary>
    /// Whether this tab synchronizes its state with the main active chart.
    /// </summary>
    public bool IsSyncEnabled { get; set; } = true;

    /// <summary>
    /// State properties for independent or non-synced chart windows
    /// </summary>
    public string? Symbol { get; set; }
    public string? Timeframe { get; set; }
    public int MaxCandleCount { get; set; }

    public double X { get; set; } = StockAnalyzer.Core.Constants.LayoutConstants.DefaultDetachedWindowX;
    public double Y { get; set; } = StockAnalyzer.Core.Constants.LayoutConstants.DefaultDetachedWindowY;
    public double Width { get; set; } = StockAnalyzer.Core.Constants.LayoutConstants.DefaultDetachedWindowWidth;
    public double Height { get; set; } = StockAnalyzer.Core.Constants.LayoutConstants.DefaultDetachedWindowHeight;

    public string? ChartType { get; set; }
    public bool IsMainWindowVisible { get; set; } = true;
    public bool IsSubWindowVisible { get; set; } = true;

    /// <summary>
    /// Saved indicator settings for the window.
    /// </summary>
    public List<StockAnalyzer.Core.Models.CoreIndicatorSettings> Indicators { get; set; } = new();

    /// <summary>
    /// Persistent tab-level state of the Information HUD card.
    /// </summary>
    public Drawing.InformationHudSettings? InformationHud { get; set; }
}

/// <summary>
/// Persists individual settings for internal panel chart tabs.
/// </summary>
public class PanelChartSettings
{
    public string TabId { get; set; } = string.Empty;
    public bool IsSyncEnabled { get; set; } = true;
    public string? Symbol { get; set; }
    public string? Timeframe { get; set; }
    public int MaxCandleCount { get; set; }
    public string? ChartType { get; set; }
    public bool IsMainWindowVisible { get; set; } = true;
    public bool IsSubWindowVisible { get; set; } = true;
    public List<StockAnalyzer.Core.Models.CoreIndicatorSettings> Indicators { get; set; } = new();
    public Drawing.InformationHudSettings? InformationHud { get; set; }
}
