using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Search.Indexing;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Models.Backtest.Configuration;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Core.Services.Backtest.Configuration;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Services.Watchlist;
using StockAnalyzer.Core.Utilities;
using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;

namespace StockAnalyzer.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the Ticker List panel.
/// </summary>
public partial class TickerListViewModel : ViewModelBase, IRecipient<TickerSelectedMessage>, IRecipient<TickerDataRefreshedMessage>, IRecipient<OpenReminderDialogRequestedMessage>, IRecipient<NotesReadMoreThresholdChangedMessage>, IDisposable, ITickerStateStore
{
    private readonly IWatchlistManager _watchlistManager;
    private readonly IPortfolioManager _portfolioManager;
    private readonly IMarketDataProvider _marketDataProvider;
    private readonly IPythonService _pythonService;
    private readonly IMessenger _messenger;
    private readonly IDispatcherService _dispatcherService;
    private readonly IDialogService _dialogService;
    private readonly StorageFeatureGate _storageGate;
    private readonly IUserSeriesGuard? _userSeriesGuard;
    private readonly IUserSeriesRegistryReader? _userSeriesRegistry;
    private readonly IUserSeriesImportService? _userSeriesImport;
    private readonly KnowledgeImportService? _knowledgeImportService;

    /// <summary>The imported user series (registry order: ordinal, case-insensitive), the rows of <see cref="UserSeriesNode"/>. Empty until the registry was read; they are never part of the master list.</summary>
    private IReadOnlyList<string> _userSeriesSymbols = Array.Empty<string>();

    /// <summary>Read-only mode (the Data folder is not writable): sync and "add ticker" write below Data and the master ticker list, so they stay disabled.</summary>
    public bool IsStorageWritable => _storageGate.IsAvailable;

    /// <summary>The reason shown on the disabled sync / add-ticker commands; null while they are available.</summary>
    public string? StorageDisabledToolTip => _storageGate.DisabledToolTip;
    private readonly ITickerImportService _tickerImportService;
    private readonly ILogger<TickerListViewModel> _logger;
    private readonly StockAnalyzer.Core.Services.IChartSettingsManager? _chartSettingsManager;
    private readonly ITemplateService? _templateService;
    private readonly IScreenerTemplateEvaluator? _screenerTemplateEvaluator;
    private readonly IRsRatingClosesProvider? _rsRatingClosesProvider;
    private readonly StockAnalyzer.Core.Services.ITimeFrameManager? _timeFrameManager;
    private readonly StockAnalyzer.Core.Services.Analysis.IMarketBreadthSeriesProvider? _marketBreadthSeriesProvider;
    private IReadOnlyList<string>? _lastRsUniverseSymbols;
    // The same universe as a case-insensitive set, so that the membership test of every data-refreshed message is O(1) (a bulk sync sends one message per symbol).
    // Built once per universe and never modified afterwards, so a message thread may read it while the UI thread replaces it.
    private volatile HashSet<string>? _lastRsUniverseSet;
    // volatile: the data-refreshed message may arrive on a background thread while the UI thread reads the flag (export path).
    private volatile bool _rsRatingsSettledForCurrentUniverse;
    private readonly int _rsRatingRefreshDebounceMilliseconds;
    private readonly TimeProvider _timeProvider;
    // The source of the newest refresh run. Whoever takes it out of this field (the next message, Dispose, or the run itself when it ends) is its only owner and
    // alone cancels and disposes it, so Cancel and Dispose of one source never overlap.
    private CancellationTokenSource? _rsRatingRefreshCts;
    // Counts the refresh requests; a run applies its result only while no newer request exists (a result queued for the UI thread can outlive its run's source).
    private int _rsRatingRefreshGeneration;
    private CancellationTokenSource? _screenerTemplateFilterCts;
    private bool _isInternalChange; // Guard against selection nullification during collection updates
    private readonly List<string> _allTickers = new();
    private bool _isSyncingSelection;
    private bool _isInitializing;
    private bool _isDisposed;

    private CancellationTokenSource? _hydrationCts;
    private CancellationTokenSource? _filterRowLoadCts;
    private CancellationTokenSource? _syncCts;
    private CancellationTokenSource? _statusCts;
    private CancellationTokenSource? _importCts;
    private readonly SemaphoreSlim _syncSemaphore = new(1, 1);
    private bool _isLoaded;
    private List<string>? _pendingTickers;
    private readonly Action _refreshNodesDelegate;
    private readonly Dictionary<string, WatchlistItemViewModel> _viewModelCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TickerGroupNode> _syncBuffer = new();
    private readonly List<TickerGroupNode> _folderSyncBuffer = new();
    private readonly List<string> _tickerSortBuffer = new();
    private readonly WatchlistFilterEngine _filterEngine = new();

    // Right-column secondary filters (Screener Templates filter + Ticker/Tag filter). Null = inactive.
    // ApplySecondaryFilters() intersects _tickerSortBuffer with both (AND) when non-null, so
    // ApplyFilter()'s existing node-based output is unchanged while both remain null.
    private HashSet<string>? _screenerTemplateFilterSymbols;
    private HashSet<string>? _tickerTagFilterSymbols;

    // Ticker -> its registered tags (comma-separated Tag metadata field, split/trimmed), rebuilt
    // alongside ExistingTags in RefreshExistingTagsAsync so ApplyTickerTagFilter can match tags
    // synchronously per keystroke without re-reading metadata each time.
    private readonly Dictionary<string, List<string>> _tickerTags = new(StringComparer.OrdinalIgnoreCase);
    private readonly IMetadataSearchSnapshotProvider? _snapshotProvider;
    private readonly TickerSearchEngine _searchEngine;
    private static readonly TimeSpan QuickFilterDebounceDelay = TimeSpan.FromMilliseconds(200);
    private static readonly ImmutableArray<TickerSearchField> QuickFilterBasicFields =
        ImmutableArray.Create(
            TickerSearchField.Symbol,
            TickerSearchField.ShortName,
            TickerSearchField.LongName,
            TickerSearchField.Tag);
    private static readonly ImmutableArray<TickerSearchField> QuickFilterExtendedFields =
        ImmutableArray.Create(
            TickerSearchField.Symbol,
            TickerSearchField.ShortName,
            TickerSearchField.LongName,
            TickerSearchField.Sector,
            TickerSearchField.Industry,
            TickerSearchField.LongBusinessSummary,
            TickerSearchField.Tag,
            TickerSearchField.Reminder,
            TickerSearchField.NotesCache);
    private CancellationTokenSource? _quickFilterCts;
    private long _quickFilterGeneration;
    private long _acceptedQuickFilterGeneration;
    private TickerGroupNode? _acceptedQuickFilterNode;
    private int _quickFilterDisposed;
    private Task _activeQuickFilterTask = Task.CompletedTask;

    internal Task ActiveQuickFilterTask => Volatile.Read(ref _activeQuickFilterTask);

    /// <summary>Ticker/Tag filter (TickerTagFilter Phase 2):
    /// free-form substring match against ticker symbols and registered tags, combined (AND) with the
    /// Screener Templates filter.</summary>
    public TickerList.TickerTagFilterViewModel TickerTagFilter { get; }

    public IReadOnlyList<string> AllTickerSymbols => _allTickers;

    /// <summary>Screener Templates filter (Feature B-2). The list always starts with
    /// <see cref="ScreenerTemplateOff"/> (the default selection, and the only way to explicitly turn
    /// the filter back off from the UI); selecting a real template evaluates it (async, via
    /// <see cref="_screenerTemplateEvaluator"/>) against the current category scope and narrows
    /// <see cref="DisplayItems"/> to the matches.</summary>
    public BulkObservableCollection<ScreenerIndicatorTemplate> AvailableScreenerTemplates { get; } = new();

    /// <summary>Sentinel "off" entry, always first in <see cref="AvailableScreenerTemplates"/>
    /// (<c>Id == Guid.Empty</c>). Selecting it clears the Screener Templates filter, same as null.</summary>
    public ScreenerIndicatorTemplate ScreenerTemplateOff { get; }

    [ObservableProperty]
    private ScreenerIndicatorTemplate? _selectedScreenerTemplate;

    [ObservableProperty]
    private bool _isEvaluatingScreenerTemplateFilter;

    /// <summary>Two-way bound to the Screener Templates ComboBox's IsDropDownOpen: opening it
    /// re-fetches from <see cref="_templateService"/> so a template saved earlier in the same run
    /// (e.g. from the Screener tab) appears without restarting the app.</summary>
    [ObservableProperty]
    private bool _isScreenerTemplatesDropDownOpen;

    partial void OnIsScreenerTemplatesDropDownOpenChanged(bool value)
    {
        if (value)
        {
            _ = LoadAvailableScreenerTemplatesAsync();
        }
    }

    // Guards the instance-swap in LoadAvailableScreenerTemplatesAsync (keeping the ComboBox's
    // selection pointed at a live item after a reload) from re-triggering evaluation for a
    // selection that, semantically, did not change (same template Id).
    private bool _isSyncingScreenerTemplateSelection;
    private ScreenerIndicatorTemplate? _appliedScreenerTemplate;

    partial void OnSelectedScreenerTemplateChanged(ScreenerIndicatorTemplate? value)
    {
        if (_isSyncingScreenerTemplateSelection) return;

        _screenerTemplateFilterCts?.Cancel();
        _screenerTemplateFilterCts?.Dispose();
        _screenerTemplateFilterCts = null;

        if (value == null || value.Id == Guid.Empty)
        {
            _appliedScreenerTemplate = null;
            _screenerTemplateFilterSymbols = null;
            IsEvaluatingScreenerTemplateFilter = false;
            ApplyFilter();
            return;
        }

        if (_screenerTemplateEvaluator == null)
        {
            _logger.LogWarning("Screener Templates filter selected but no IScreenerTemplateEvaluator is available.");
            return;
        }

        var cts = new CancellationTokenSource();
        _screenerTemplateFilterCts = cts;
        _ = EvaluateScreenerTemplateFilterAsync(value, cts);
    }

    private async Task EvaluateScreenerTemplateFilterAsync(ScreenerIndicatorTemplate template, CancellationTokenSource cts)
    {
        IsEvaluatingScreenerTemplateFilter = true;
        try
        {
            bool sideFrames = ScreenerSideFrames.UsesNonDailyBars(template.Entries);
            if (sideFrames && ScreenerScanRules.SideFrameTemplateViolation(template) is { } violation)
                throw new ScreenerTemplateUnavailableException(violation);

            var symbols = _tickerSortBuffer.Count > 0 ? _tickerSortBuffer.ToList() : _allTickers.ToList();
            // A template whose enabled entries read daily bars only keeps the plain evaluation; one with a weekly or monthly side reads each side's own frame.
            var matches = sideFrames
                ? await _screenerTemplateEvaluator!.EvaluateWithSideFramesAsync(symbols, template, new ScreenerBarSelection(null, ScreenerBarSelection.DefaultCompleteBarsOnly), null, cts.Token)
                : await _screenerTemplateEvaluator!.EvaluateAsync(symbols, template, TimeFrame.D1, null, cts.Token);

            if (cts.IsCancellationRequested || !ReferenceEquals(_screenerTemplateFilterCts, cts)) return;

            _appliedScreenerTemplate = template;
            _screenerTemplateFilterSymbols = matches;
            ApplyFilter();
        }
        catch (ScreenerTemplateUnavailableException ex)
        {
            // Revert after the two-way selection binding has finished writing.
            _dispatcherService.Post(() =>
            {
                if (_isDisposed || !ReferenceEquals(_screenerTemplateFilterCts, cts) || cts.IsCancellationRequested) return;
                _isSyncingScreenerTemplateSelection = true;
                try
                {
                    SelectedScreenerTemplate = AvailableScreenerTemplates.FirstOrDefault(t => t.Id == _appliedScreenerTemplate?.Id)
                        ?? _appliedScreenerTemplate ?? ScreenerTemplateOff;
                }
                finally
                {
                    _isSyncingScreenerTemplateSelection = false;
                }

                string message = ex.Violation.Reason is ScreenerUnavailableReason.TwoTickerOffDaily or ScreenerUnavailableReason.ComparisonWithOtherFrames
                    ? LocalizationManager.Instance["TickerList_ComparisonFramesUnavailable"]
                    : ScreenerUnavailableText.Format(ex.Violation.Reason, ex.Violation.Argument);
                if (ToastService != null) ToastService.ShowNotification(message);
                else StatusMessage = message;
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer selection; nothing to do.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to evaluate Screener Template filter '{Name}'.", template.Name);
        }
        finally
        {
            if (ReferenceEquals(_screenerTemplateFilterCts, cts))
            {
                IsEvaluatingScreenerTemplateFilter = false;
            }
        }
    }

    private async Task LoadAvailableScreenerTemplatesAsync()
    {
        if (_templateService == null) return;
        try
        {
            var templates = await _templateService.GetAllAsync<ScreenerIndicatorTemplate>(TemplateType.Screener);
            _dispatcherService.Post(static state =>
            {
                var (vm, list) = state;
                var previousSelectedId = vm.SelectedScreenerTemplate?.Id ?? Guid.Empty;

                var merge = TemplateEntryList.Merge(vm.ScreenerTemplateOff, list, previousSelectedId, t => t.Id);
                vm.AvailableScreenerTemplates.ReplaceRange(merge.Combined);

                // Re-point the selection at the freshly-fetched instance with the same Id (GetAllAsync
                // returns new instances each call), or fall back to Off if that template was deleted.
                // Guarded so this doesn't re-run the (potentially expensive) evaluation for a selection
                // that hasn't semantically changed.
                if (previousSelectedId != Guid.Empty)
                {
                    var replacement = merge.Replacement;
                    if (!ReferenceEquals(replacement, vm.SelectedScreenerTemplate))
                    {
                        vm._isSyncingScreenerTemplateSelection = true;
                        vm.SelectedScreenerTemplate = replacement;
                        vm._isSyncingScreenerTemplateSelection = false;

                        if (merge.SelectedWasDeleted)
                        {
                            // The active template was deleted out from under the filter: actually clear it.
                            vm._appliedScreenerTemplate = null;
                            vm._screenerTemplateFilterSymbols = null;
                            vm.IsEvaluatingScreenerTemplateFilter = false;
                            vm.ApplyFilter();
                        }
                    }
                }
                else
                {
                    vm.SelectedScreenerTemplate ??= vm.ScreenerTemplateOff;
                }
            }, (this, templates));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load Screener Templates for the Tickers tab filter.");
        }
    }


    // Left-column custom parent categories (user-added, beyond the fixed All Ticker/Watchlist/
    // Portfolio categories). Backing store for ParentCategories; source of truth is
    // WorkspaceSettings.CustomTickerCategories via Import/ExportCustomTickerCategories.
    private readonly List<StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings> _customCategorySettings = new();

    /// <summary>One entry per non-empty custom parent category, each opening into its own list
    /// folders as a nested flyout, for the ticker grid's "Add To Custom Category" submenu
    /// (<c>TickerListView.axaml</c>). A parent category is never itself listed as an assignment
    /// target - a parent category is a pure grouping container and can never directly hold tickers
    /// (see <see cref="StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings"/>); only a
    /// list folder, nested one level in, can. Recomputed on each access;
    /// <see cref="RefreshCustomCategories"/> raises the change notification for it.</summary>
    public IEnumerable<TickerList.TickerAssignableCategoryGroup> AssignableCategoryGroups =>
        _customCategorySettings
            .Where(category => category.Folders.Count > 0)
            .Select(category => new TickerList.TickerAssignableCategoryGroup(
                category.Name,
                category.Folders.Select(folder => new TickerList.TickerListFolderAssignmentEntry(folder.Id, folder.Name)).ToList()));

    /// <summary>Syncs the <see cref="CustomCategoryNode"/> entries (and their
    /// <see cref="TickerListFolderNode"/> children) directly into <see cref="Groups"/> to match
    /// <see cref="_customCategorySettings"/>, and notifies <see cref="AssignableCategoryGroups"/>'
    /// dependents. A custom category is created/renamed/deleted and selected the same way as the
    /// fixed All Ticker/Watchlist/Portfolio nodes (sa_improve: the separate left-column category
    /// ListBox and its <c>SelectedParentCategory</c> selection indirection were removed).</summary>
    private void RefreshCustomCategories()
    {
        OnPropertyChanged(nameof(AssignableCategoryGroups));

        SyncCustomCategoryNodes();
    }

    /// <summary>Adds/renames/removes the top-level <see cref="CustomCategoryNode"/> entries in
    /// <see cref="Groups"/> to match <see cref="_customCategorySettings"/>, and each one's
    /// <see cref="TickerListFolderNode"/> children to match its <see cref="StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings.Folders"/>.
    /// Mirrors the differential update style of <see cref="SyncChildren"/>/<see cref="SyncCategory"/>
    /// used for the fixed categories, scoped to the root collection instead of one parent's
    /// children.</summary>
    private void SyncCustomCategoryNodes()
    {
        for (int i = Groups.Count - 1; i >= 0; i--)
        {
            if (Groups[i] is CustomCategoryNode existingNode &&
                !_customCategorySettings.Any(c => c.Id == existingNode.Id))
            {
                Groups.RemoveAt(i);
            }
        }

        foreach (var settings in _customCategorySettings)
        {
            CustomCategoryNode categoryNode;
            if (Groups.FirstOrDefault(n => n.Id == settings.Id) is CustomCategoryNode existingNode)
            {
                existingNode.UpdateSettings(settings);
                categoryNode = existingNode;
            }
            else
            {
                categoryNode = new CustomCategoryNode(settings);
                Groups.Add(categoryNode);
            }

            _folderSyncBuffer.Clear();
            foreach (var folderSettings in settings.Folders)
            {
                _folderSyncBuffer.Add(new TickerListFolderNode(folderSettings));
            }
            SyncChildren(categoryNode, _folderSyncBuffer);
        }
    }

    /// <summary>Restores custom parent categories from <see cref="StockAnalyzer.Core.Models.Settings.WorkspaceSettings.CustomTickerCategories"/>.
    /// Mirrors the existing <see cref="ImportFilterSettings"/> convention. Never touches the 3 fixed
    /// system categories.</summary>
    public void ImportCustomTickerCategories(IEnumerable<StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings> categories)
    {
        _customCategorySettings.Clear();
        _customCategorySettings.AddRange(categories);
        RefreshCustomCategories();
    }

    /// <summary>Mirrors the existing <see cref="ExportFilterSettings"/> convention for workspace save.</summary>
    public List<StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings> ExportCustomTickerCategories()
    {
        return new List<StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings>(_customCategorySettings);
    }

    // Fixed IDs for categories (Deterministic FSM)
    public static readonly Guid AllTickersId = TickerGroupIds.AllTickers;
    public static readonly Guid WatchlistsCategoryId = TickerGroupIds.Watchlists;
    public static readonly Guid PortfoliosCategoryId = TickerGroupIds.Portfolios;
    public static readonly Guid UserSeriesNodeId = TickerGroupIds.UserSeries;

    /// <summary>The position of <see cref="UserSeriesNode"/> in <see cref="Groups"/>: right after All Tickers (0), Watchlists (1) and Portfolios (2).</summary>
    private const int UserSeriesNodeIndex = 3;

    public BulkObservableCollection<string> AvailableTickers { get; } = new();

    public ObservableCollection<TickerGroupNode> Groups { get; } = new();

    IEnumerable<TickerGroupNode> ITickerStateStore.Groups => Groups;
    IEnumerable<IFilterableSymbol> ITickerStateStore.DisplayItems => DisplayItems;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedWatchlist))]
    [NotifyPropertyChangedFor(nameof(IsAllTickersSelected))]
    [NotifyPropertyChangedFor(nameof(IsUserSeriesNodeSelected))]
    [NotifyPropertyChangedFor(nameof(IsUserSeriesGridMenuVisible))]
    [NotifyPropertyChangedFor(nameof(IsPlainRemoveVisible))]
    private TickerGroupNode? _selectedNode;

    // Compatibility property for layout saving
    public WatchlistProfile? SelectedWatchlist => (SelectedNode as WatchlistNode)?.Profile ?? (SelectedNode as PortfolioNode)?.Profile;

    public bool IsAllTickersSelected => SelectedNode?.Id == AllTickersId || SelectedNode is AllTickersNode;

    /// <summary>True on the user-series node, where "remove selected" means "delete the series" and the grid menu shows the delete item instead.</summary>
    public bool IsUserSeriesNodeSelected => SelectedNode is UserSeriesNode;

    /// <summary>True where the rows are user series (the user-series node or one of its lists): the grid menu then offers "Add to User Time Series List".</summary>
    public bool IsUserSeriesGridMenuVisible => SelectedNode is UserSeriesNode or UserSeriesListNode;

    /// <summary>The plain "remove from list" item: not on All Tickers (it deletes from the master list there) and not on the user-series node (it deletes the series there).
    /// On a user list it is shown: it takes the rows out of the list only.</summary>
    public bool IsPlainRemoveVisible => !IsAllTickersSelected && !IsUserSeriesNodeSelected;

    [ObservableProperty]
    private double _sidebarGridWidth = 200.0;

    [ObservableProperty]
    private string? _selectedTicker;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectAll))]
    private string? _statusMessage = "";

    [ObservableProperty] private bool _isHydrating;
    [ObservableProperty] private bool _isSyncing;

    [ObservableProperty]
    private WatchlistItemViewModel? _selectedItem;

    partial void OnSelectedItemChanged(WatchlistItemViewModel? value)
    {
        if (value != null)
        {
            SelectedTicker = value.Symbol;
        }
    }

    /// <summary>
    /// Broadcasts a user row click in the Tickers grid (including re-clicking the already-selected row)
    /// for consumers such as empty <c>UniverseGroupId</c> fields. Ignored during programmatic selection sync.
    /// </summary>
    public void NotifyUserClickedTickerRow(WatchlistItemViewModel? item)
    {
        if (_isSyncingSelection || item == null || string.IsNullOrWhiteSpace(item.Symbol))
        {
            return;
        }

        Guid? selectedNodeId = SelectedNode is WatchlistNode or PortfolioNode or TickerListFolderNode or FilterNode
            ? SelectedNode.Id
            : null;

        var containingIds = CollectContainingStaticListIds(item.Symbol);
        _messenger.Send(new TickerRowClickedMessage(item.Symbol, selectedNodeId, containingIds));
    }

    private IReadOnlyList<Guid> CollectContainingStaticListIds(string symbol)
    {
        var watchlists = new List<Guid>();
        var portfolios = new List<Guid>();
        var customLists = new List<Guid>();
        var seen = new HashSet<Guid>();

        void Traverse(IEnumerable<TickerGroupNode>? nodes)
        {
            if (nodes == null) return;

            foreach (var node in nodes)
            {
                if (node == null) continue;

                switch (node)
                {
                    case WatchlistNode wl when wl.Profile.Items.Any(x => string.Equals(x.Ticker, symbol, StringComparison.OrdinalIgnoreCase)):
                        if (seen.Add(wl.Id)) watchlists.Add(wl.Id);
                        break;

                    case PortfolioNode pf when pf.Profile.Items.Any(x => string.Equals(x.Ticker, symbol, StringComparison.OrdinalIgnoreCase)):
                        if (seen.Add(pf.Id)) portfolios.Add(pf.Id);
                        break;

                    case TickerListFolderNode lf when lf.Settings.ChildTickers.Any(t => string.Equals(t, symbol, StringComparison.OrdinalIgnoreCase)):
                        if (seen.Add(lf.Id)) customLists.Add(lf.Id);
                        break;
                }

                if (node.Children is { Count: > 0 })
                {
                    Traverse(node.Children);
                }
            }
        }

        Traverse(Groups);

        if (watchlists.Count == 0 && portfolios.Count == 0 && customLists.Count == 0)
        {
            return Array.Empty<Guid>();
        }

        var ordered = new List<Guid>(watchlists.Count + portfolios.Count + customLists.Count);
        ordered.AddRange(watchlists);
        ordered.AddRange(portfolios);
        ordered.AddRange(customLists);
        return ordered;
    }

    [ObservableProperty]
    private string? _sortMember;

    [ObservableProperty]
    private int _sortDirection;

    [ObservableProperty]
    private bool _isMetadataSyncEnabled = true;

    partial void OnIsMetadataSyncEnabledChanged(bool value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [ObservableProperty]
    private bool _isImputeMissingMetadataEnabled = false;

    partial void OnIsImputeMissingMetadataEnabledChanged(bool value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [ObservableProperty]
    private bool _isTimeSeriesSyncEnabled = true;

    partial void OnIsTimeSeriesSyncEnabledChanged(bool value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [ObservableProperty]
    private bool _isAutoSyncEnabled = true;

    partial void OnIsAutoSyncEnabledChanged(bool value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [ObservableProperty]
    private bool _isFullHistoryEnabled = false;

    partial void OnIsFullHistoryEnabledChanged(bool value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [ObservableProperty]
    private bool _isForcePeriodDownloadEnabled = false;

    partial void OnIsForcePeriodDownloadEnabledChanged(bool value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [ObservableProperty]
    private int _deleteLatestBarsCount = 0;

    partial void OnDeleteLatestBarsCountChanged(int value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [ObservableProperty]
    private decimal _syncDelayMinSeconds = 3.0m;

    partial void OnSyncDelayMinSecondsChanged(decimal value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [ObservableProperty]
    private decimal _syncDelayMaxSeconds = 5.0m;

    partial void OnSyncDelayMaxSecondsChanged(decimal value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [ObservableProperty]
    private int _startSyncPeriodYears = WorkspaceSettings.DefaultStartSyncPeriodYears;

    partial void OnStartSyncPeriodYearsChanged(int value)
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    public bool? SelectAll
    {
        get
        {
            if (DisplayItems.Count == 0) return false;
            bool allChecked = DisplayItems.All(x => x.IsChecked);
            bool anyChecked = DisplayItems.Any(x => x.IsChecked);
            return allChecked ? true : anyChecked ? null : false;
        }
        set
        {
            if (!value.HasValue) return;

            bool targetValue = value.Value;
            foreach (var item in DisplayItems) item.IsChecked = targetValue;
            OnPropertyChanged(nameof(SelectAll));
        }
    }

    public IEnumerable<WatchlistProfile> OtherWatchlists =>
        (_watchlistManager.GetAllProfiles() ?? Enumerable.Empty<WatchlistProfile>())
            .Where(p => p.IsWatchlist && p.Id != (SelectedWatchlist?.Id ?? Guid.Empty));

    public IEnumerable<WatchlistProfile> AllPortfolios =>
        (_watchlistManager.GetAllProfiles() ?? Enumerable.Empty<WatchlistProfile>())
            .Where(p => p.IsPortfolio);

    /// <summary>The user time series lists, the targets of "Add to User Time Series List" (name order, case-insensitive). Re-read on every <c>WatchlistsChanged</c>.</summary>
    public IEnumerable<WatchlistProfile> UserSeriesLists =>
        (_watchlistManager.GetAllProfiles() ?? Enumerable.Empty<WatchlistProfile>())
            .Where(p => p.IsUserSeriesList)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase);

    public IEnumerable<TickerGroupNode> PortfolioNodes =>
        Groups.FirstOrDefault(n => n.Id == PortfoliosCategoryId)?.Children ?? Enumerable.Empty<TickerGroupNode>();

    public BulkObservableCollection<WatchlistItemViewModel> DisplayItems { get; } = new();

    public ObservableCollection<WatchlistColumnMetadata> ActiveColumns { get; } = new();

    public ObservableCollection<string> ExistingTags { get; } = new();

    private readonly IReadOnlyList<WatchlistColumnMetadata> _allColumns =
        WatchlistColumnRegistry.AllColumns.Concat(BacktestMetricColumnRegistry.AllColumns).ToList();

    private void InitializeColumns()
    {
        // Source initialization is now handled by the View's Attached Property (TreeDataGridExtensions.Items)
        UpdateColumns();
    }

    public (string? ColumnName, int SortDirection) GetSortState()
    {
        return (SortMember, SortDirection);
    }

    public void ApplySortState(string colName, int direction)
    {
        SortMember = colName;
        SortDirection = direction;
    }

    public void SetActiveColumns(IEnumerable<string> columnNames)
    {
        var names = columnNames.ToList();
        if (names.Count == 0) return;

        ActiveColumns.Clear();

        // Ensure Symbol is present
        if (!names.Contains("Symbol", StringComparer.OrdinalIgnoreCase))
        {
            names.Insert(0, "Symbol");
        }

        foreach (var name in names)
        {
            var col = _allColumns.FirstOrDefault(c => c.MemberName == name);
            if (col != null) ActiveColumns.Add(col);
        }
    }

    public Dictionary<string, string> GetColumnWidths()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var col in ActiveColumns)
        {
            if (!string.IsNullOrEmpty(col.Width) && col.Width != "Auto")
            {
                dict[col.MemberName] = col.Width;
            }
        }
        return dict;
    }

    public void ApplyColumnWidths(Dictionary<string, string>? widths)
    {
        if (widths == null || widths.Count == 0) return;
        for (int i = 0; i < ActiveColumns.Count; i++)
        {
            var col = ActiveColumns[i];
            if (widths.TryGetValue(col.MemberName, out var w) && !string.IsNullOrEmpty(w))
            {
                ActiveColumns[i] = col with { Width = w };
            }
        }
    }

    [RelayCommand]
    private async Task ShowColumnChooser()
    {
        var active = ActiveColumns.Select(c => c.MemberName).ToList();
        var result = await _dialogService.ShowColumnChooserDialogAsync(_allColumns, active);
        if (result != null)
        {
            SetActiveColumns(result);
            NotifyColumnsEditedByUser();
        }

        // Templates can be deleted inside the dialog, also when it is closed without applying anything.
        _ = ColumnTemplateSelector.ReloadEntriesAsync();
    }

    /// <summary>Column Customization dropdown (TickerColumnTemplateDropdown design):
    /// the entry currently selected in the dropdown receives the user's column edit.</summary>
    public TickerColumnTemplateSelectorViewModel ColumnTemplateSelector { get; }

    /// <summary>Backtest Template dropdown: selecting 'Backtest Template' clears results; selecting a template runs backtests.</summary>
    public TickerBacktestTemplateSelectorViewModel BacktestTemplateSelector { get; }

    [ObservableProperty]
    private bool _isEvaluatingBacktestTemplate;

    private readonly StockAnalyzer.Core.Services.IDataService? _dataService;
    private readonly IBacktestEngine? _backtestEngine;
    private readonly IBacktestReportGenerator? _backtestReportGenerator;
    private readonly IBacktestRunPreparationService? _backtestRunPreparationService;
    private readonly IBacktestEvaluationService? _backtestEvaluationService;
    private readonly IBacktestDefaultSettingsManager? _backtestDefaultSettingsManager;
    private readonly IBacktestSettingsCoordinator? _backtestSettingsCoordinator;
    private readonly StockAnalyzer.Core.Services.IPerformanceProfileService? _performanceProfileService;
    private long _backtestGeneration;
    private CancellationTokenSource? _backtestCts;
    private readonly object _backtestGate = new();

    private readonly StockAnalyzer.Core.Services.Tickers.ITickersSettingsManager? _tickersSettingsManager;

    // ---- Auto Play (TickerAutoPlay design). The state machine lives in
    // TickerAutoPlayController; this class only supplies its delegates and mirrors IsRunning to the checkbox.
    private TickerAutoPlayController? _autoPlay;
    private bool _isSyncingAutoPlay;
    private Guid _autoPlayListId = Guid.Empty;

    /// <summary>Toast overlay service of the Tickers tab (bound in TickerListView), supplied by DI. Used for messages that
    /// must be visible there; <see cref="StatusMessage"/> is not displayed by this view. Null only where no toast host
    /// exists (design time, tests), in which case the overlay stays hidden.</summary>
    public IToastNotificationService? ToastService { get; }

    /// <summary>True when Auto Play can be used (the Tickers settings are available).</summary>
    public bool IsAutoPlayAvailable => _autoPlay != null;

    /// <summary>Auto Play checkbox state. Runtime-only: never persisted, false at startup.</summary>
    [ObservableProperty]
    private bool _isAutoPlayEnabled;

    /// <summary>Supplied by the View: the tickers in the order the grid currently shows them (after the user's
    /// column sort). Null while no grid is attached.</summary>
    public Func<IReadOnlyList<WatchlistItemViewModel>?>? VisibleOrderProvider { get; set; }

    /// <summary>Raised after Auto Play selected a ticker, so the View can scroll that row into view.</summary>
    public event EventHandler<string>? AutoPlaySelectionApplied;

    private void CreateAutoPlay(StockAnalyzer.Core.Services.Tickers.ITickersSettingsManager manager)
    {
        _autoPlay = new TickerAutoPlayController(
            GetAutoPlayOrderedSymbols,
            () => SelectedTicker,
            SelectSymbolForAutoPlay,
            () => new TickerAutoPlaySettingsSnapshot(manager.AutoPlayIntervalSeconds, manager.AutoPlayStopAtListEnd, manager.AutoPlayStopOnListChange),
            TickerAutoPlayController.ScheduleWithThreadingTimer,
            _dispatcherService,
            _logger);
        _autoPlay.IsRunningChanged += (_, _) => SetAutoPlayEnabledFromController(_autoPlay.IsRunning);
    }

    /// <summary>The View's visible order is used only when it lists exactly the tickers of <see cref="DisplayItems"/>
    /// (same count, distinct, same set); during a grid rebuild or without a grid, <see cref="DisplayItems"/> order is used.</summary>
    private IReadOnlyList<string> GetAutoPlayOrderedSymbols()
    {
        var provided = VisibleOrderProvider?.Invoke();
        if (provided != null && provided.Count == DisplayItems.Count)
        {
            var displayed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in DisplayItems) displayed.Add(item.Symbol);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var ordered = new List<string>(provided.Count);
            var consistent = true;
            foreach (var item in provided)
            {
                if (item == null || !displayed.Contains(item.Symbol) || !seen.Add(item.Symbol))
                {
                    consistent = false;
                    break;
                }
                ordered.Add(item.Symbol);
            }
            if (consistent && seen.Count == displayed.Count) return ordered;
        }

        var fallback = new List<string>(DisplayItems.Count);
        foreach (var item in DisplayItems) fallback.Add(item.Symbol);
        return fallback;
    }

    private bool SelectSymbolForAutoPlay(string symbol)
    {
        var item = DisplayItems.FirstOrDefault(i => i.Symbol == symbol);
        if (item == null) return false;

        // The normal selection path: sets SelectedTicker and sends TickerSelectedMessage.
        SelectedItem = item;
        AutoPlaySelectionApplied?.Invoke(this, symbol);
        return true;
    }

    partial void OnIsAutoPlayEnabledChanged(bool value)
    {
        if (_isSyncingAutoPlay) return;

        if (!value)
        {
            _autoPlay?.Stop();
            return;
        }

        if (_autoPlay == null || !_autoPlay.Start())
        {
            // A refused start is never silent: uncheck and tell the user why.
            var refusal = _autoPlay == null
                ? LocalizationManager.Instance["TickerList_AutoPlay_Unavailable"]
                : LocalizationManager.Instance["TickerList_AutoPlay_EmptyList"];
            if (ToastService != null)
            {
                ToastService.ShowNotification(refusal);
            }
            else
            {
                StatusMessage = refusal;
            }

            // The CheckBox's TwoWay binding is still writing this value into the property; a revert raised from
            // inside that write is dropped by the binding and the control would stay checked. Revert on the next
            // dispatcher tick, after the binding finished.
            _dispatcherService.Post(() =>
            {
                if (_isDisposed || (_autoPlay?.IsRunning ?? false)) return;
                SetAutoPlayEnabledFromController(false);
            });
        }
    }

    private void SetAutoPlayEnabledFromController(bool value)
    {
        if (IsAutoPlayEnabled == value) return;

        _isSyncingAutoPlay = true;
        try
        {
            IsAutoPlayEnabled = value;
        }
        finally
        {
            _isSyncingAutoPlay = false;
        }
    }

    private void TrackAutoPlayListTransition(TickerGroupNode? node)
    {
        if (node == null || node is ActionNode || node.Id == _autoPlayListId) return;

        var hadList = _autoPlayListId != Guid.Empty;
        _autoPlayListId = node.Id;
        if (hadList && !_isInternalChange) _autoPlay?.NotifyListTransition();
    }

    private void OnTickersSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(StockAnalyzer.Core.Services.Tickers.ITickersSettingsManager.ColumnSelectionScope)) return;

        _dispatcherService.Post(() =>
        {
            if (_isDisposed || _tickersSettingsManager == null) return;
            ColumnTemplateSelector.SetScope(_tickersSettingsManager.ColumnSelectionScope);
        });
    }

    private IReadOnlyList<string> GetDisplayedColumnNames() => ActiveColumns.Select(c => c.MemberName).ToList();

    // SetActiveColumns resets widths to the registry defaults, so keep the user's widths across a
    // selection-driven column switch (column widths are shared by all dropdown entries).
    private void ApplyColumnNamesKeepingWidths(IReadOnlyList<string> columnNames)
    {
        var widths = GetColumnWidths();
        SetActiveColumns(columnNames);
        ApplyColumnWidths(widths);
    }

    private void NotifyColumnsEditedByUser() => ColumnTemplateSelector.OnColumnsEditedByUser(GetDisplayedColumnNames());

    private void OnBacktestTemplateSelectionChanged(object? sender, EventArgs e)
    {
        var selected = BacktestTemplateSelector.SelectedEntry;
        if (BacktestTemplateSelector.IsDefaultEntry(selected))
        {
            CancelAndClearBacktestResults();
        }
        else if (selected != null)
        {
            RunBacktestForTemplate(selected);
        }
    }

    private void CancelAndClearBacktestResults()
    {
        lock (_backtestGate)
        {
            _backtestCts?.Cancel();
            _backtestCts = null;
        }
        Interlocked.Increment(ref _backtestGeneration);
        IsEvaluatingBacktestTemplate = false;

        foreach (var item in DisplayItems)
        {
            item.ClearMetricValues();
        }
    }

    private void RunBacktestForTemplate(BacktestConditionTemplate template)
    {
        long gen;
        CancellationTokenSource cts;
        lock (_backtestGate)
        {
            _backtestCts?.Cancel();
            _backtestCts = new CancellationTokenSource();
            cts = _backtestCts;
            gen = Interlocked.Increment(ref _backtestGeneration);
        }

        var items = DisplayItems.ToList();
        if (items.Count == 0)
        {
            IsEvaluatingBacktestTemplate = false;
            return;
        }

        // Reset metrics to "-" immediately for current items
        foreach (var item in items)
        {
            item.ClearMetricValues();
        }

        IsEvaluatingBacktestTemplate = true;

        _ = Task.Run(async () =>
        {
            try
            {
                var dataService = _dataService ?? App.Current?.Services?.GetService<StockAnalyzer.Core.Services.IDataService>();
                var engine = _backtestEngine ?? App.Current?.Services?.GetService<IBacktestEngine>();
                var reportGen = _backtestReportGenerator ?? App.Current?.Services?.GetService<IBacktestReportGenerator>();
                var prepService = _backtestRunPreparationService ?? App.Current?.Services?.GetService<IBacktestRunPreparationService>();
                var evalService = _backtestEvaluationService ?? App.Current?.Services?.GetService<IBacktestEvaluationService>();
                var defaultSettingsManager = _backtestDefaultSettingsManager ?? App.Current?.Services?.GetService<IBacktestDefaultSettingsManager>();
                var settingsCoordinator = _backtestSettingsCoordinator ?? App.Current?.Services?.GetService<IBacktestSettingsCoordinator>();

                if (dataService == null || (prepService == null && (engine == null || reportGen == null)) || cts.Token.IsCancellationRequested)
                {
                    await _dispatcherService.PostAsync(() =>
                    {
                        if (gen == _backtestGeneration) IsEvaluatingBacktestTemplate = false;
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
                    return;
                }

                TimeFrame frame = TimeFrame.D1;

                BacktestConditionTree domainTree = BacktestConditionTreeDtoMapper.ToTree(template.ConditionTree);
                if (!domainTree.HasAnyLeaf)
                {
                    await _dispatcherService.PostAsync(() =>
                    {
                        if (gen == _backtestGeneration) IsEvaluatingBacktestTemplate = false;
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
                    return;
                }

                BacktestRiskManagementSettings? risk = template.RiskManagement is null
                    ? null
                    : new BacktestRiskManagementSettings
                    {
                        StopLossPercent = template.RiskManagement.StopLossPercent,
                        TakeProfitPercent = template.RiskManagement.TakeProfitPercent
                    };

                BacktestDefaultSettings defaultSettings = BacktestDefaultSettings.BuiltIn;
                if (defaultSettingsManager != null)
                {
                    try
                    {
                        var load = await defaultSettingsManager.LoadAsync().ConfigureAwait(false);
                        defaultSettings = load.Settings;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to load backtest default settings, using built-in defaults.");
                    }
                }

                BacktestReportDefaults reportDefaults = BacktestReportDefaults.BuiltIn;
                if (settingsCoordinator != null)
                {
                    try
                    {
                        reportDefaults = await settingsCoordinator.LoadReportDefaultsAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to load backtest report defaults, using built-in defaults.");
                    }
                }

                var config = new BacktestConfiguration
                {
                    ExecutionModel = ExecutionModel.Legacy,
                    InitialCapital = defaultSettings.InitialCapital,
                    CommissionFlat = defaultSettings.CommissionFlat,
                    CommissionPerUnit = defaultSettings.CommissionPerUnit,
                    SlippageRatio = defaultSettings.SlippageRatio,
                    SizingModel = defaultSettings.SizingModel,
                    SizingParameter = defaultSettings.SizingParameter,
                    InitialMarginRatio = defaultSettings.InitialMarginRatio,
                    MaintenanceMarginRatio = defaultSettings.MaintenanceMarginRatio,
                    LiquidationPenaltyRatio = defaultSettings.LiquidationPenaltyRatio,
                };

                var (evaluationStartUtc, evaluationEndUtc, resolvedFrame) = defaultSettings.ResolveTargetDataAndPeriod();
                frame = resolvedFrame;

                var profileService = _performanceProfileService ?? App.Current?.Services?.GetService<StockAnalyzer.Core.Services.IPerformanceProfileService>();
                int effectiveParallelism = Math.Max(
                    1,
                    profileService?.ResolveEffectiveResources().EffectiveParallelism.Value
                    ?? Math.Max(1, Math.Min(4, Environment.ProcessorCount)));

                var resultsByIndex = new Dictionary<string, object?>?[items.Count];
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = effectiveParallelism,
                    CancellationToken = cts.Token
                };

                await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), parallelOptions, async (index, token) =>
                {
                    if (token.IsCancellationRequested || gen != Volatile.Read(ref _backtestGeneration))
                    {
                        return;
                    }

                    var item = items[index];
                    try
                    {
                        BacktestReport? report = null;
                        if (prepService != null && evalService != null)
                        {
                            var snapshot = new BacktestRunSnapshot(
                                item.Symbol,
                                frame,
                                evaluationStartUtc,
                                evaluationEndUtc,
                                config,
                                ImmutableArray<BacktestConditionEntry>.Empty,
                                risk,
                                ImmutableArray<StrategyIndicatorRequest>.Empty,
                                reportDefaults,
                                defaultSettings.BootstrapSeed,
                                defaultSettings.BootstrapIterations,
                                domainTree);

                            PreparedBacktestRun prepared = await prepService.PrepareAsync(snapshot, token).ConfigureAwait(false);
                            var artifact = evalService.Evaluate(
                                prepared.Input,
                                prepared.Configuration,
                                prepared.StrategySpecification,
                                prepared.ReportOptions,
                                samplingEvidence: null,
                                token);

                            if (artifact.Result.Status == RunStatus.Completed)
                            {
                                report = artifact.Report;
                            }
                        }
                        else if (engine != null && reportGen != null)
                        {
                            var candles = await dataService.LoadCandlesAsync(item.Symbol, frame, count: 0).ConfigureAwait(false);
                            if (candles == null || candles.Count < 2)
                            {
                                return;
                            }

                            var rawBars = ImmutableArray.CreateRange(candles);
                            (ImmutableArray<CandleData> bars, int evaluationStartIndex) = BacktestRunPreparationService.BuildEvaluationWindow(
                                rawBars,
                                evaluationStartUtc,
                                evaluationEndUtc);
                            if (bars.Length == 0)
                            {
                                return;
                            }

                            IBacktestStrategy strategy = ConditionBasedBacktestStrategy.FromTree(domainTree, risk);
                            var input = new BacktestInput(bars, item.Symbol, frame, BacktestInput.CurrentDataVersion, evaluationStartUtc, evaluationEndUtc, evaluationStartIndex, evaluationStartIndex);
                            var result = engine.Run(input, config, strategy, token);
                            if (result.Status == RunStatus.Completed)
                            {
                                int annualPeriods = reportDefaults.AnnualPeriodsByFrame.TryGetValue(frame, out int ap) ? ap : 252;
                                var reportOptions = new BacktestReportOptions(frame, evaluationStartIndex, evaluationStartUtc, evaluationEndUtc)
                                {
                                    AnnualPeriods = annualPeriods,
                                    AnnualRiskFreeRate = reportDefaults.AnnualRiskFreeRate,
                                    AnnualMAR = reportDefaults.AnnualMAR,
                                    BootstrapSeed = defaultSettings.BootstrapSeed,
                                    BootstrapIterations = defaultSettings.BootstrapIterations
                                };
                                report = reportGen.Generate(result, reportOptions);
                            }
                        }

                        if (report != null)
                        {
                            var metricDict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                            foreach (var def in BacktestMetricCatalog.Definitions)
                            {
                                var mv = def.Select(report);
                                if (mv != null)
                                {
                                    metricDict[BacktestMetricColumnRegistry.MetricMemberPrefix + def.Name] = mv.Value;
                                }
                            }
                            resultsByIndex[index] = metricDict;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested || gen != Volatile.Read(ref _backtestGeneration))
                    {
                        // Superseded by newer backtest evaluation or cancellation.
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to run backtest for ticker {Symbol}", item.Symbol);
                    }
                }).ConfigureAwait(false);

                await _dispatcherService.PostAsync(() =>
                {
                    if (gen != _backtestGeneration) return Task.CompletedTask;
                    IsEvaluatingBacktestTemplate = false;
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (resultsByIndex[i] is { } metrics)
                        {
                            items[i].SetMetricValues(metrics);
                        }
                        else
                        {
                            items[i].ClearMetricValues();
                        }
                    }
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await _dispatcherService.PostAsync(() =>
                {
                    if (gen == _backtestGeneration) IsEvaluatingBacktestTemplate = false;
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error executing backtest condition template across tickers.");
                await _dispatcherService.PostAsync(() =>
                {
                    if (gen == _backtestGeneration) IsEvaluatingBacktestTemplate = false;
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
            }
        }, cts.Token);
    }

    private void UpdateColumns()
    {
        ActiveColumns.Clear();
        foreach (var col in _allColumns)
        {
            // By default show Symbol, Name, Close, ChangePercent
            bool isActive = col.MemberName == "IsChecked" || col.MemberName == "Symbol" || col.MemberName == "Name" || col.MemberName == "Close" || col.MemberName == "ChangePercent";
            if (isActive) ActiveColumns.Add(col);
        }
    }

    public TickerListViewModel(
        IMarketDataProvider marketDataProvider,
        IPythonService pythonService,
        IMessenger messenger,
        IDispatcherService dispatcherService,
        IWatchlistManager watchlistManager,
        IPortfolioManager portfolioManager,
        IDialogService dialogService,
        ITickerImportService tickerImportService,
        StockAnalyzer.Core.Services.IChartSettingsManager? chartSettingsManager = null,
        ILogger<TickerListViewModel>? logger = null,
        ITemplateService? templateService = null,
        IScreenerTemplateEvaluator? screenerTemplateEvaluator = null,
        StockAnalyzer.Core.Services.Tickers.ITickersSettingsManager? tickersSettingsManager = null,
        IToastNotificationService? toastService = null,
        StockAnalyzer.Core.Services.IDataService? dataService = null,
        StockAnalyzer.Core.Services.Backtest.Engine.IBacktestEngine? backtestEngine = null,
        StockAnalyzer.Core.Services.Backtest.Reporting.IBacktestReportGenerator? backtestReportGenerator = null,
        StockAnalyzer.Core.Services.IBacktestRunPreparationService? backtestRunPreparationService = null,
        StockAnalyzer.Core.Services.Backtest.Evaluation.IBacktestEvaluationService? backtestEvaluationService = null,
        StockAnalyzer.Core.Services.Backtest.Configuration.IBacktestDefaultSettingsManager? backtestDefaultSettingsManager = null,
        StockAnalyzer.Avalonia.Services.IBacktestSettingsCoordinator? backtestSettingsCoordinator = null,
        StockAnalyzer.Core.Common.IDataStorageState? dataStorageState = null,
        StockAnalyzer.Core.Services.Analysis.IRsRatingClosesProvider? rsRatingClosesProvider = null,
        StockAnalyzer.Core.Services.ITimeFrameManager? timeFrameManager = null,
        StockAnalyzer.Core.Services.Analysis.IMarketBreadthSeriesProvider? marketBreadthSeriesProvider = null,
        IStockAnalyzerSettings? settings = null,
        TimeProvider? timeProvider = null,
        StockAnalyzer.Core.Services.IPerformanceProfileService? performanceProfileService = null,
        IUserSeriesGuard? userSeriesGuard = null,
        IUserSeriesRegistryReader? userSeriesRegistry = null,
        IUserSeriesImportService? userSeriesImport = null,
        IMetadataSearchSnapshotProvider? snapshotProvider = null,
        TickerSearchEngine? searchEngine = null,
        KnowledgeImportService? knowledgeImportService = null)
    {
        _knowledgeImportService = knowledgeImportService;
        _snapshotProvider = snapshotProvider;
        _searchEngine = searchEngine ?? new TickerSearchEngine();
        _userSeriesGuard = userSeriesGuard;
        _userSeriesRegistry = userSeriesRegistry;
        _userSeriesImport = userSeriesImport;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _performanceProfileService = performanceProfileService;
        _rsRatingRefreshDebounceMilliseconds = settings?.RsRatingRefreshDebounceMilliseconds
            ?? new MarketDataSettings().RsRatingRefreshDebounceMilliseconds;
        _timeFrameManager = timeFrameManager;
        _marketBreadthSeriesProvider = marketBreadthSeriesProvider;
        _storageGate = new StorageFeatureGate(dataStorageState);
        ToastService = toastService;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<TickerListViewModel>.Instance;

        try
        {
            _dataService = dataService;
            _backtestEngine = backtestEngine;
            _backtestReportGenerator = backtestReportGenerator;
            _backtestRunPreparationService = backtestRunPreparationService;
            _backtestEvaluationService = backtestEvaluationService;
            _backtestDefaultSettingsManager = backtestDefaultSettingsManager;
            _backtestSettingsCoordinator = backtestSettingsCoordinator;
            _rsRatingClosesProvider = rsRatingClosesProvider;
            _marketDataProvider = marketDataProvider;
            _pythonService = pythonService;
            _messenger = messenger;
            _dispatcherService = dispatcherService;
            _watchlistManager = watchlistManager;
            _portfolioManager = portfolioManager;
            _dialogService = dialogService;
            _tickerImportService = tickerImportService;
            _chartSettingsManager = chartSettingsManager;
            _templateService = templateService;
            _screenerTemplateEvaluator = screenerTemplateEvaluator;
            ScreenerTemplateOff = new ScreenerIndicatorTemplate
            {
                Id = Guid.Empty,
                Name = LocalizationManager.Instance["TickerList_ScreenerTemplateFilter_Off"],
            };
            ColumnTemplateSelector = new TickerColumnTemplateSelectorViewModel(
                _templateService,
                LocalizationManager.Instance["TickerList_ColumnTemplate_Active"],
                GetDisplayedColumnNames,
                ApplyColumnNamesKeepingWidths,
                _dispatcherService,
                _logger);
            BacktestTemplateSelector = new TickerBacktestTemplateSelectorViewModel(
                _templateService,
                LocalizationManager.Instance["TickerList_BacktestTemplate_Default"],
                _dispatcherService,
                _logger);
            BacktestTemplateSelector.SelectionChanged += OnBacktestTemplateSelectionChanged;
            _tickersSettingsManager = tickersSettingsManager;
            if (_tickersSettingsManager != null)
            {
                // Settings > Tickers: per-list or shared Column Customization selection. The scope can also change
                // later (settings load finishing after construction, live preview in the Settings dialog).
                ColumnTemplateSelector.SetScope(_tickersSettingsManager.ColumnSelectionScope);
                _tickersSettingsManager.PropertyChanged += OnTickersSettingsChanged;
                CreateAutoPlay(_tickersSettingsManager);
            }
            TickerTagFilter = new TickerList.TickerTagFilterViewModel(
                applyFilter: ApplyTickerTagFilter,
                getTickerSymbols: () => AllTickerSymbols,
                getExistingTags: () => ExistingTags,
                onScopeChanged: OnQuickFilterScopeChanged,
                onEscapePressed: CancelQuickFilterImmediate);

            _refreshNodesDelegate = RefreshNodes;

            _logger.LogInformation("TickerListViewModel startup initiated.");

            InitializeColumns();


            _logger.LogInformation("Columns initialized.");

            _messenger.Register<TickerSelectedMessage>(this);
            _messenger.Register<TickerDataRefreshedMessage>(this);
            _messenger.Register<OpenReminderDialogRequestedMessage>(this);
            _messenger.Register<NotesReadMoreThresholdChangedMessage>(this);
            _messenger.Register<TickerListViewModel, ColumnChooserAppliedMessage>(this, (r, m) =>
            {
                r.SetActiveColumns(m.ActiveColumns);
                r.NotifyColumnsEditedByUser();
            });
            _watchlistManager.WatchlistsChanged += OnWatchlistsChanged;
            StockAnalyzer.Core.Services.UserStrategyMetadataRepository.Instance.StrategyChanged += OnStrategyChanged;

            RefreshNodes();

            _ = InitializeTickersAsync();
            _ = RefreshUserSeriesAsync();

            SelectedNode = Groups.FirstOrDefault(n => n.Id == AllTickersId);

            RefreshCustomCategories();

            AvailableScreenerTemplates.Add(ScreenerTemplateOff);
            SelectedScreenerTemplate = ScreenerTemplateOff;
            _ = LoadAvailableScreenerTemplatesAsync();
            _ = ColumnTemplateSelector.ReloadEntriesAsync();
            _ = BacktestTemplateSelector.ReloadEntriesAsync();

            _logger.LogInformation("TickerListViewModel initialized successfully.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CRASH in TickerListViewModel constructor");
            throw;
        }
    }

    /// <summary>
    /// Strips characters invalid in a Windows/POSIX filename from a list/category display name,
    /// for use inside an export's default filename.
    /// </summary>
    private static string SanitizeFileNameSegment(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment)) return "AllTickers";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = segment.Where(c => Array.IndexOf(invalid, c) < 0 && c != ' ').ToArray();
        var result = new string(chars);
        return string.IsNullOrEmpty(result) ? "List" : result;
    }

    /// <summary>
    /// Shown only when row-selection silently fell back from "checked rows" to "every row currently
    /// in scope" (nothing was checked) - the single most consistently flagged risk across the
    /// code review: falling back without any signal can export far more than intended.
    /// The underlying fallback rule itself is unchanged (user-confirmed design); this only adds a
    /// heads-up naming the row count before the save dialog opens. Not shown when the user explicitly
    /// checked rows - that is already an unambiguous choice.
    /// </summary>
    private Task<bool> ConfirmFallbackExportAsync(int rowCount)
    {
        var title = LocalizationManager.Instance["TickerList_ExportData"];
        var message = string.Format(LocalizationManager.Instance["TickerList_ExportFallbackConfirm_Message"], rowCount);
        return _dialogService.ShowConfirmationAsync(title, message);
    }

    [RelayCommand]
    private async Task ExportTickerCodes()
    {
        var checkedItems = DisplayItems.Where(x => x.IsChecked).ToList();
        bool isFallbackToAll = checkedItems.Count == 0;
        var items = isFallbackToAll ? DisplayItems.ToList() : checkedItems;

        if (items.Count == 0)
        {
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["TickerList_ExportTickerCodes_Title"],
                LocalizationManager.Instance["TickerList_NoDataToExport"]);
            return;
        }

        // Freeze the exact symbols before the save dialog opens: the dialog can stay open for an
        // arbitrary time, during which background sync could otherwise change what "the checked/
        // displayed rows" would resolve to if re-evaluated later.
        var symbols = items.Select(x => x.Symbol).ToList();

        if (isFallbackToAll && !await ConfirmFallbackExportAsync(symbols.Count))
        {
            return;
        }

        var defaultFileName = $"tickers_{SanitizeFileNameSegment(SelectedNode?.DisplayName)}_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        var filePath = await _dialogService.ShowSaveFileDialogAsync(
            LocalizationManager.Instance["TickerList_ExportTickerCodes_Title"], "csv", defaultFileName, new[] { "csv" });

        if (string.IsNullOrEmpty(filePath)) return;

        StatusMessage = LocalizationManager.Instance["TickerList_Exporting"];
        try
        {
            await CsvExportWriter.WriteLinesAsync(filePath, symbols);
            StatusMessage = string.Format(LocalizationManager.Instance["TickerList_ExportSuccess"], symbols.Count);
            _logger.LogInformation("Exported {Count} ticker codes to {Path}", symbols.Count, filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to export ticker codes to {Path}", filePath);
            StatusMessage = LocalizationManager.Instance["TickerList_ExportFailed"];
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["Dialog_Error"] ?? "Error",
                LocalizationManager.Instance["TickerList_ExportFailed"]);
        }
    }

    [RelayCommand]
    private async Task ExportColumnData()
    {
        var checkedItems = DisplayItems.Where(x => x.IsChecked).ToList();
        bool isFallbackToAll = checkedItems.Count == 0;
        var items = isFallbackToAll ? DisplayItems.ToList() : checkedItems;

        if (items.Count == 0)
        {
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["TickerList_ExportColumnData_Title"],
                LocalizationManager.Instance["TickerList_NoDataToExport"]);
            return;
        }

        var columns = GetExportableColumns();
        if (columns.Count == 0) return;

        if (!_rsRatingsSettledForCurrentUniverse
            && _rsRatingClosesProvider != null
            && _lastRsUniverseSymbols is { Count: > 0 }
            && columns.Any(c => string.Equals(c.MemberName, nameof(TickerRow.RsRating), StringComparison.Ordinal)))
        {
            await PopulateRsRatingsForItemsAsync(items, _lastRsUniverseSymbols, applyOnDispatcher: false, CancellationToken.None);
        }

        // Freeze the CSV content before the save dialog opens (same rationale as ExportTickerCodes
        // above) - every GetRawValue() read happens from the same instant, so rows can't mix data
        // generations depending on how long the user takes to pick a save location.
        var rows = BuildColumnDataRows(items, columns);

        if (isFallbackToAll && !await ConfirmFallbackExportAsync(items.Count))
        {
            return;
        }

        var defaultFileName = $"columns_{SanitizeFileNameSegment(SelectedNode?.DisplayName)}_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        var filePath = await _dialogService.ShowSaveFileDialogAsync(
            LocalizationManager.Instance["TickerList_ExportColumnData_Title"], "csv", defaultFileName, new[] { "csv" });

        if (string.IsNullOrEmpty(filePath)) return;

        StatusMessage = LocalizationManager.Instance["TickerList_Exporting"];
        try
        {
            await CsvExportWriter.WriteRowsAsync(filePath, rows);
            StatusMessage = string.Format(LocalizationManager.Instance["TickerList_ExportSuccess"], items.Count);
            _logger.LogInformation("Exported {Count} rows x {Columns} columns to {Path}", items.Count, columns.Count, filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to export column data to {Path}", filePath);
            StatusMessage = LocalizationManager.Instance["TickerList_ExportFailed"];
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["Dialog_Error"] ?? "Error",
                LocalizationManager.Instance["TickerList_ExportFailed"]);
        }
    }

    [RelayCommand]
    private async Task ExportGroupTickerCodes(TickerGroupNode? node)
    {
        if (node == null) return;

        // GetTickersForNode already returns a fresh, detached List<string> snapshot - no separate
        // "freeze before dialog" step needed beyond what this call already does.
        await LoadFilterRowsAsync(node);
        var symbols = GetTickersForNode(node);
        if (symbols.Count == 0)
        {
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["TickerList_ExportTickerCodes_Title"],
                LocalizationManager.Instance["TickerList_NoDataToExport"]);
            return;
        }

        var defaultFileName = $"tickers_{SanitizeFileNameSegment(node.DisplayName)}_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        var filePath = await _dialogService.ShowSaveFileDialogAsync(
            LocalizationManager.Instance["TickerList_ExportTickerCodes_Title"], "csv", defaultFileName, new[] { "csv" });

        if (string.IsNullOrEmpty(filePath)) return;

        StatusMessage = LocalizationManager.Instance["TickerList_Exporting"];
        try
        {
            await CsvExportWriter.WriteLinesAsync(filePath, symbols);
            StatusMessage = string.Format(LocalizationManager.Instance["TickerList_ExportSuccess"], symbols.Count);
            _logger.LogInformation("Exported {Count} ticker codes for group {Group} to {Path}", symbols.Count, node.DisplayName, filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to export ticker codes for group {Group} to {Path}", node.DisplayName, filePath);
            StatusMessage = LocalizationManager.Instance["TickerList_ExportFailed"];
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["Dialog_Error"] ?? "Error",
                LocalizationManager.Instance["TickerList_ExportFailed"]);
        }
    }

    [RelayCommand]
    private async Task ExportGroupColumnData(TickerGroupNode? node)
    {
        if (node == null) return;

        await LoadFilterRowsAsync(node);
        var symbols = GetTickersForNode(node);
        if (symbols.Count == 0)
        {
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["TickerList_ExportColumnData_Title"],
                LocalizationManager.Instance["TickerList_NoDataToExport"]);
            return;
        }

        var columns = GetExportableColumns();
        if (columns.Count == 0) return;

        // Freeze the CSV content (including any needed on-demand hydration) before the save dialog
        // opens, same rationale as ExportColumnData above. For a not-currently-displayed list this
        // does mean the hydration fetch now runs before the file picker appears rather than after -
        // an intentional trade-off so the dialog is never open while values are still settling.
        StatusMessage = LocalizationManager.Instance["TickerList_Exporting"];
        List<string[]> rows;
        int rowCount;
        try
        {
            // Reuse each symbol's already-hydrated cache entry (e.g. if this list was viewed earlier
            // this session); only fetch data for symbols that were never loaded. This does not touch
            // SelectedNode/DisplayItems, so the grid's current view is left undisturbed.
            var items = new List<WatchlistItemViewModel>(symbols.Count);
            var toHydrate = new List<WatchlistItemViewModel>();
            foreach (var symbol in symbols)
            {
                var item = GetOrCreateViewModelCacheItem(symbol);
                items.Add(item);
                if (item.Status != LoadStatus.Success) toHydrate.Add(item);
            }

            if (toHydrate.Count > 0)
            {
                foreach (var item in toHydrate)
                {
                    await HydrateItemAsync(item, CancellationToken.None);
                }
            }

            IReadOnlyDictionary<string, int>? rsRatingOverrides = null;
            if (_rsRatingClosesProvider != null &&
                columns.Any(c => string.Equals(c.MemberName, nameof(TickerRow.RsRating), StringComparison.Ordinal)))
            {
                rsRatingOverrides = await ComputeRsRatingsAsync(symbols, CancellationToken.None);
            }

            rows = BuildColumnDataRows(items, columns, rsRatingOverrides);
            rowCount = items.Count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to prepare column data export for group {Group}", node.DisplayName);
            StatusMessage = LocalizationManager.Instance["TickerList_ExportFailed"];
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["Dialog_Error"] ?? "Error",
                LocalizationManager.Instance["TickerList_ExportFailed"]);
            return;
        }

        var defaultFileName = $"columns_{SanitizeFileNameSegment(node.DisplayName)}_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        var filePath = await _dialogService.ShowSaveFileDialogAsync(
            LocalizationManager.Instance["TickerList_ExportColumnData_Title"], "csv", defaultFileName, new[] { "csv" });

        if (string.IsNullOrEmpty(filePath)) return;

        try
        {
            await CsvExportWriter.WriteRowsAsync(filePath, rows);
            StatusMessage = string.Format(LocalizationManager.Instance["TickerList_ExportSuccess"], rowCount);
            _logger.LogInformation("Exported {Count} rows x {Columns} columns for group {Group} to {Path}", rowCount, columns.Count, node.DisplayName, filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to export column data for group {Group} to {Path}", node.DisplayName, filePath);
            StatusMessage = LocalizationManager.Instance["TickerList_ExportFailed"];
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["Dialog_Error"] ?? "Error",
                LocalizationManager.Instance["TickerList_ExportFailed"]);
        }
    }

    /// <summary>
    /// The active columns to write in a Column Data export, excluding the UI-only "Select" checkbox
    /// column (it carries no exportable data).
    /// </summary>
    private List<WatchlistColumnMetadata> GetExportableColumns()
        => ActiveColumns.Where(c => c.MemberName != "IsChecked").ToList();

    private static List<string[]> BuildColumnDataRows(
        IReadOnlyList<WatchlistItemViewModel> items,
        IReadOnlyList<WatchlistColumnMetadata> columns,
        IReadOnlyDictionary<string, int>? rsRatingOverrides = null)
    {
        var rows = new List<string[]>(items.Count + 1);

        var header = new string[columns.Count];
        for (int c = 0; c < columns.Count; c++)
        {
            var meta = columns[c];
            var headerText = meta.MemberName.StartsWith("Indicator_", StringComparison.Ordinal)
                ? meta.HeaderKey
                : LocalizationManager.Instance[meta.HeaderKey];
            header[c] = CsvExportWriter.EscapeField(headerText);
        }
        rows.Add(header);

        foreach (var item in items)
        {
            var row = new string[columns.Count];
            for (int c = 0; c < columns.Count; c++)
            {
                object? rawValue = rsRatingOverrides != null &&
                    string.Equals(columns[c].MemberName, nameof(TickerRow.RsRating), StringComparison.Ordinal)
                    ? (rsRatingOverrides.TryGetValue(item.Symbol, out int overrideRating) ? overrideRating : null)
                    : item.GetRawValue(columns[c].MemberName);
                row[c] = CsvExportWriter.FormatAndEscapeValue(rawValue);
            }
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>
    /// Returns the existing cache entry for a symbol, or creates and registers a new placeholder -
    /// identical to the inline logic in <see cref="ApplyFilter"/> so grid population and on-demand
    /// export hydration always resolve to the same underlying instance per symbol.
    /// </summary>
    private WatchlistItemViewModel GetOrCreateViewModelCacheItem(string symbol)
    {
        if (!_viewModelCache.TryGetValue(symbol, out var item))
        {
            item = new WatchlistItemViewModel(symbol, symbol, "", "", 0, 0, 0, 0, 0, 0);
            item.PropertyChanged += OnItemPropertyChanged;
            _viewModelCache[symbol] = item;
        }
        return item;
    }

    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task DeleteFromMasterList()
    {
        // Read-only mode (the Data folder is not writable): BulkRemove on the All Tickers node calls this method directly, so the command's CanExecute
        // alone is not enough. Say why before any confirmation instead of failing after it.
        if (!IsStorageWritable)
        {
            await _dialogService.ShowAlertAsync(LocalizationManager.Instance["Dialog_Error"] ?? "Error", StorageDisabledToolTip ?? string.Empty);
            return;
        }

        var items = DisplayItems.Where(x => x.IsChecked).ToList();

        // Use selected item as fallback if no checkboxes are active
        if (items.Count == 0 && SelectedItem != null)
        {
            items = new List<WatchlistItemViewModel> { SelectedItem };
        }

        // A user series is not in the master list (tickers.json): removing it here would only strip it from every watchlist. Its deletion is its own action.
        var deletable = await ExcludeUserSeriesAsync(items.Select(x => x.Symbol));
        if (deletable.Excluded > 0)
        {
            var kept = new HashSet<string>(deletable.Kept, StringComparer.OrdinalIgnoreCase);
            items = items.Where(x => kept.Contains(x.Symbol)).ToList();
        }

        if (items.Count == 0) return;

        var title = LocalizationManager.Instance["TickerList_DeleteFromMasterConfirm_Title"];
        var symbolText = items.Count == 1 ? items[0].Symbol : $"{items.Count} tickers";
        var message = string.Format(LocalizationManager.Instance["TickerList_DeleteFromMasterConfirm_Message"], symbolText);

        if (await _dialogService.ShowConfirmationAsync(title, message))
        {
            var symbols = items.Select(x => x.Symbol).ToList();
            try
            {
                await _marketDataProvider.RemoveTickersAsync(symbols);
            }
            catch (Exception ex)
            {
                // The master ticker list could not be written (permissions, a locked file): report it like AddTickerToMaster does and stop
                // before the cascade, so no watchlist loses a ticker that is still in the master list.
                _logger.LogError(ex, "Failed to remove {Count} ticker(s) from the master list", symbols.Count);
                await _dialogService.ShowAlertAsync(LocalizationManager.Instance["Dialog_Error"] ?? "Error", ex.Message);
                return;
            }

            // Cascade deletion to all watchlists/portfolios
            await Task.Run(() => _watchlistManager.RemoveTickersFromAllProfiles(symbols));

            RemoveSymbolsFromCustomFolders(symbols);

            await InitializeTickersAsync();
            SelectAll = false;
            OnPropertyChanged(nameof(SelectAll));
        }
    }

    /// <summary>
    /// Cascade deletion to every custom category's list folders, so a permanently deleted ticker
    /// doesn't keep showing as a ghost entry in ChildTickers.
    /// </summary>
    private void RemoveSymbolsFromCustomFolders(IEnumerable<string> symbols)
    {
        var deletedSymbols = new HashSet<string>(symbols, StringComparer.OrdinalIgnoreCase);
        bool anyFolderChanged = false;
        foreach (var category in _customCategorySettings)
        {
            foreach (var folder in category.Folders)
            {
                anyFolderChanged |= folder.ChildTickers.RemoveAll(deletedSymbols.Contains) > 0;
            }
        }
        if (anyFolderChanged)
        {
            NotifyCustomTickerCategoriesChanged();
        }
    }

    /// <summary>Deletes the checked user series (or the selected row) on the user-series node; disabled while the data folder is read-only.</summary>
    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task DeleteUserSeries()
    {
        if (SelectedNode is not UserSeriesNode) return;

        var items = DisplayItems.Where(x => x.IsChecked).ToList();
        if (items.Count == 0 && SelectedItem != null)
        {
            items = new List<WatchlistItemViewModel> { SelectedItem };
        }

        await DeleteUserSeriesAsync(items.Select(x => x.Symbol).ToList());
    }

    /// <summary>
    /// "Remove selected" on the user-series node deletes the series (plan §5.8): confirm with the count and the symbols, delete each series through the import service
    /// (registry entry first, then the four files), then take the symbols out of every watchlist, portfolio and custom folder. A series that could not be deleted stays
    /// everywhere it was; a series whose files could not all be removed is reported (the reserved prefix keeps protecting the leftovers).
    /// </summary>
    private async Task DeleteUserSeriesAsync(IReadOnlyList<string> symbols)
    {
        var loc = LocalizationManager.Instance;
        if (!IsStorageWritable)
        {
            await _dialogService.ShowAlertAsync(loc["Dialog_Error"] ?? "Error", StorageDisabledToolTip ?? string.Empty);
            return;
        }

        if (_userSeriesImport == null || symbols.Count == 0) return;

        string listed = symbols.Count <= UserTimeSeriesImportUiLayout.MaxSymbolsListedInDeleteConfirmation
            ? string.Join(", ", symbols)
            : string.Join(", ", symbols.Take(UserTimeSeriesImportUiLayout.MaxSymbolsListedInDeleteConfirmation)) + ", ...";
        if (!await _dialogService.ShowConfirmationAsync(
                loc["UserSeriesDelete_ConfirmTitle"],
                string.Format(loc["UserSeriesDelete_ConfirmMessage"], symbols.Count, listed)))
        {
            return;
        }

        var deleted = new List<string>();
        var problems = new List<string>();
        foreach (string symbol in symbols)
        {
            try
            {
                UserSeriesDeleteResult result = await _userSeriesImport.DeleteSeriesAsync(symbol);
                if (result.IsDeleted)
                {
                    deleted.Add(result.Symbol);
                    if (result.Status == UserSeriesDeleteStatus.DeletedWithLeftovers)
                    {
                        problems.Add(string.Format(loc["UserSeriesDelete_Leftovers"], result.Symbol, string.Join(", ", result.LeftoverFiles)));
                    }
                }
                else
                {
                    problems.Add(string.Format(loc["UserSeriesDelete_Failed"], symbol, result.ErrorCode is { } code ? $"{UserSeriesErrorCodes.ToCode(code)} {result.Detail}" : result.Detail));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete user series {Symbol}", symbol);
                problems.Add(string.Format(loc["UserSeriesDelete_Failed"], symbol, ex.Message));
            }
        }

        if (deleted.Count > 0)
        {
            // Same cascade as removing a ticker from the master list: nothing that was deleted may stay listed anywhere.
            await Task.Run(() => _watchlistManager.RemoveTickersFromAllProfiles(deleted));
            RemoveSymbolsFromCustomFolders(deleted);
            StatusMessage = string.Format(loc["UserSeriesDelete_Done"], deleted.Count);
            await RefreshUserSeriesAsync();
        }

        SelectAll = false;
        OnPropertyChanged(nameof(SelectAll));

        if (problems.Count > 0)
        {
            await _dialogService.ShowAlertAsync(loc["UserSeriesDelete_ConfirmTitle"], string.Join(Environment.NewLine, problems));
        }
    }

    [RelayCommand]
    private async Task BulkRemove()
    {
        var items = DisplayItems.Where(x => x.IsChecked).ToList();

        // Use selected item as fallback if no checkboxes are active
        if (items.Count == 0 && SelectedItem != null)
        {
            items = new List<WatchlistItemViewModel> { SelectedItem };
        }

        if (items.Count == 0) return;

        // Master List removal logic
        if (SelectedNode?.Id == AllTickersId)
        {
            await DeleteFromMasterList();
            return;
        }

        // The user-series node has no list to remove from: here the action is the deletion of the series themselves.
        if (SelectedNode is UserSeriesNode)
        {
            await DeleteUserSeriesAsync(items.Select(x => x.Symbol).ToList());
            return;
        }

        if (SelectedNode is TickerListFolderNode folderNode)
        {
            var symbolsToRemove = new HashSet<string>(items.Select(x => x.Symbol), StringComparer.OrdinalIgnoreCase);
            folderNode.Settings.ChildTickers.RemoveAll(symbolsToRemove.Contains);
            NotifyCustomTickerCategoriesChanged();

            DisplayItems.BeginBulkUpdate();
            try
            {
                foreach (var item in items)
                {
                    DisplayItems.Remove(item);
                }
            }
            finally
            {
                DisplayItems.EndBulkUpdate();
                SelectAll = false;
                OnPropertyChanged(nameof(SelectAll));
            }
            return;
        }

        // A user list: "remove selected" takes the rows out of the list only; the series themselves stay (deleting them is the user-series node's action).
        Guid profileId;
        if (SelectedNode is UserSeriesListNode userListNode)
        {
            profileId = userListNode.Profile.Id;
        }
        else
        {
            if (SelectedWatchlist == null) return;
            profileId = SelectedWatchlist.Id;
        }

        await Task.Run(() =>
        {
            _watchlistManager.RemoveTickersFromProfile(profileId, items.Select(x => x.Symbol));
        });

        DisplayItems.BeginBulkUpdate();
        try
        {
            foreach (var item in items)
            {
                DisplayItems.Remove(item);
            }
        }
        finally
        {
            DisplayItems.EndBulkUpdate();
            SelectAll = false;
            OnPropertyChanged(nameof(SelectAll));
        }
    }

    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task BulkImport()
    {
        await BulkImportAsync(null, null);
    }

    private async Task BulkImportAsync(IReadOnlyList<Guid>? targetProfileIds = null, string? importTags = null)
    {
        if (IsSyncing) return;

        var title = LocalizationManager.Instance["TickerList_BulkImport_Title"];
        var filter = new[] { "txt", "csv" };
        var filePath = await _dialogService.ShowOpenFileDialogAsync(title, filter);

        if (string.IsNullOrEmpty(filePath)) return;

        StatusMessage = LocalizationManager.Instance["TickerList_Importing"];
        IsSyncing = true;

        try
        {
            _logger.LogInformation("Starting bulk import from {Path}", filePath);

            _importCts?.Cancel();
            _importCts?.Dispose();
            _importCts = new CancellationTokenSource();

            IReadOnlyList<string> tickers;
            using (var stream = File.OpenRead(filePath))
            {
                tickers = await _tickerImportService.ImportTickersAsync(stream, _importCts.Token);
            }

            if (tickers.Count == 0)
            {
                _logger.LogWarning("No tickers found in {Path}", filePath);
                await _dialogService.ShowAlertAsync(title, LocalizationManager.Instance["TickerList_NoTickersFound"]);
                return;
            }

            _logger.LogDebug("Extracted {Count} tickers. Adding to registry...", tickers.Count);

            // 1. Add to master registry
            await _marketDataProvider.AddTickersAsync(tickers);

            // 2. Add to the lists chosen in the dialog (an empty list means the master list only), or, for the Bulk Import command that has no dialog (null), to the active list
            Guid? syncTargetId = null;
            if (targetProfileIds != null)
            {
                var validTarget = targetProfileIds.FirstOrDefault(id => id != AllTickersId);
                syncTargetId = validTarget != Guid.Empty ? validTarget : null;
                await Task.Run(() =>
                {
                    foreach (var profileId in targetProfileIds)
                    {
                        if (profileId != AllTickersId)
                        {
                            _logger.LogDebug("Adding {Count} tickers to profile {ProfileId}", tickers.Count, profileId);
                            _watchlistManager.AddTickersToProfile(profileId, tickers);
                        }
                    }
                });
            }
            else
            {
                var currentProfile = SelectedWatchlist;
                if (currentProfile != null && currentProfile.Id != AllTickersId)
                {
                    syncTargetId = currentProfile.Id;
                    _logger.LogDebug("Adding {Count} tickers to active profile {ProfileId}", tickers.Count, currentProfile.Id);
                    await Task.Run(() =>
                    {
                        _watchlistManager.AddTickersToProfile(currentProfile.Id, tickers);
                    });
                }
            }

            // 3. Bulk apply tag attribute if specified
            if (!string.IsNullOrWhiteSpace(importTags))
            {
                var newTags = ParseUniqueTags(importTags);

                if (newTags.Count > 0)
                {
                    _logger.LogDebug("Bulk applying tags ({Tags}) to {Count} tickers", string.Join(", ", newTags), tickers.Count);
                    foreach (var ticker in tickers)
                    {
                        try
                        {
                            var meta = await _marketDataProvider.GetMetadataAsync(ticker);
                            var existingList = !string.IsNullOrEmpty(meta.Tag)
                                ? ParseUniqueTags(meta.Tag)
                                : new List<string>();

                            bool modified = false;
                            foreach (var tag in newTags)
                            {
                                if (!existingList.Contains(tag, StringComparer.OrdinalIgnoreCase))
                                {
                                    existingList.Add(tag);
                                    modified = true;
                                }
                            }

                            if (modified)
                            {
                                var updatedMeta = meta with { Tag = string.Join(", ", existingList) };
                                await _marketDataProvider.SaveMetadataAsync(ticker, updatedMeta);
                                if (_viewModelCache.TryGetValue(ticker, out var vmItem))
                                {
                                    vmItem.Tag = updatedMeta.Tag;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Failed to apply bulk tag to ticker {Symbol}", ticker);
                        }
                    }
                    _ = RefreshExistingTagsAsync();
                }
            }

            // Sync metadata to _viewModelCache for all imported tickers
            foreach (var ticker in tickers)
            {
                var meta = await _marketDataProvider.GetMetadataAsync(ticker);
                if (_viewModelCache.TryGetValue(ticker, out var vmItem))
                {
                    ApplyMetadataToItem(vmItem, meta);
                }
            }

            var successMsg = LocalizationManager.Instance["TickerList_ImportSuccess"];
            StatusMessage = string.Format(successMsg, tickers.Count);

            // 4. Reload tickers, refresh sidebar nodes, select target profile and refresh grid
            RefreshNodes();
            if (syncTargetId.HasValue)
            {
                SelectNodeById(syncTargetId.Value);
            }
            await InitializeTickersAsync();
            ApplyFilter();

            // 5. Auto-trigger sync for the new tickers to fetch data/metadata (non-blocking)
            _logger.LogDebug("Triggering background sync for {Count} imported tickers", tickers.Count);
            _syncCts?.Cancel();
            _syncCts?.Dispose();
            _syncCts = new CancellationTokenSource();
            await RunSyncSessionAsync(tickers, _syncCts.Token, rollbackOnFailure: false, targetProfileId: syncTargetId, tickerAlreadyRegistered: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CRITICAL: Bulk import failed from {Path}", filePath);
            await _dialogService.ShowAlertAsync(LocalizationManager.Instance["Dialog_Error"] ?? "Error", ex.Message);
        }
        finally
        {
            IsSyncing = false;
            // Clear status message after a short delay (cancelable)
            _statusCts?.Cancel();
            _statusCts?.Dispose();
            _statusCts = new CancellationTokenSource();
            var ct = _statusCts.Token;
            _ = Task.Delay(SettingsConstants.UI_StatusMessageDurationMs, ct).ContinueWith(t =>
            {
                if (!t.IsCanceled)
                {
                    _dispatcherService.Post(static vm => vm.StatusMessage = "", this);
                }
            }, ct);
        }
    }

    [RelayCommand]
    private async Task AddToWatchlist(WatchlistProfile? targetProfile)
    {
        if (targetProfile == null) return;
        var items = DisplayItems.Where(x => x.IsChecked).ToList();

        // Use selected item as fallback if no checkboxes are active
        if (items.Count == 0 && SelectedItem != null)
        {
            items = new List<WatchlistItemViewModel> { SelectedItem };
        }

        if (items.Count == 0) return;

        var profileId = targetProfile.Id;
        await Task.Run(() =>
        {
            _watchlistManager.AddTickersToProfile(profileId, items.Select(x => x.Symbol));
        });

        // Refresh grid if the added watchlist is the currently selected one
        if (SelectedWatchlist?.Id == targetProfile.Id)
        {
            ApplyFilter();
        }
    }

    [RelayCommand]
    private async Task AddToPortfolio(WatchlistProfile? targetProfile)
    {
        if (targetProfile == null) return;
        var items = DisplayItems.Where(x => x.IsChecked).ToList();

        if (items.Count == 0 && SelectedItem != null)
        {
            items = new List<WatchlistItemViewModel> { SelectedItem };
        }

        if (items.Count == 0) return;

        var profileId = targetProfile.Id;
        await Task.Run(() =>
        {
            _watchlistManager.AddTickersToProfile(profileId, items.Select(x => x.Symbol));
        });

        if (SelectedNode is PortfolioNode pNode && pNode.Profile.Id == targetProfile.Id)
        {
            ApplyFilter();
        }
    }

    /// <summary>
    /// Adds the checked rows (or the selected row) to a user time series list. A list holds user series only: a symbol that does not start with the reserved user-series
    /// prefix is refused with a toast and the others are still added. Disabled while the data folder is read-only (the list is a stored profile).
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task AddToUserSeriesList(WatchlistProfile? targetProfile)
    {
        if (targetProfile is not { IsUserSeriesList: true }) return;
        var items = DisplayItems.Where(x => x.IsChecked).ToList();

        if (items.Count == 0 && SelectedItem != null)
        {
            items = new List<WatchlistItemViewModel> { SelectedItem };
        }

        if (items.Count == 0) return;

        var accepted = new List<string>();
        var rejected = new List<string>();
        foreach (var item in items)
        {
            if (_userSeriesGuard?.IsReserved(item.Symbol) == true) accepted.Add(item.Symbol);
            else rejected.Add(item.Symbol);
        }

        if (rejected.Count > 0)
        {
            string refusal = string.Format(LocalizationManager.Instance["TickerList_UserSeriesListRejected"], string.Join(", ", rejected));
            if (ToastService != null) ToastService.ShowNotification(refusal);
            else StatusMessage = refusal;
        }

        if (accepted.Count == 0) return;

        var profileId = targetProfile.Id;
        await Task.Run(() =>
        {
            _watchlistManager.AddTickersToProfile(profileId, accepted);
        });

        if (SelectedNode is UserSeriesListNode listNode && listNode.Profile.Id == profileId)
        {
            ApplyFilter();
        }
    }

    /// <summary>Creates an empty user time series list (the "Create List" item of the user-series node). Disabled while the data folder is read-only.</summary>
    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task AddUserSeriesListAsync()
    {
        var name = await _dialogService.ShowInputAsync(
            LocalizationManager.Instance["TickerList_CreateUserSeriesList_Title"],
            LocalizationManager.Instance["TickerList_EnterName"],
            LocalizationManager.Instance["TickerList_CreateUserSeriesList_DefaultName"]);
        if (string.IsNullOrWhiteSpace(name)) return;

        await Task.Run(() => _watchlistManager.CreateUserSeriesList(name, IndicatorColor.Gray));
    }

    [RelayCommand]
    private async Task AddCustomCategoryAsync()
    {
        var title = LocalizationManager.Instance["TickerList_CreateCustomCategory_Title"];
        var prompt = LocalizationManager.Instance["TickerList_EnterName"];
        var defaultName = LocalizationManager.Instance["TickerList_DefaultCustomCategoryName"];

        var name = await _dialogService.ShowInputAsync(title, prompt, defaultName);
        if (string.IsNullOrWhiteSpace(name)) return;

        var settings = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings { Name = name };
        _customCategorySettings.Add(settings);
        RefreshCustomCategories();
        SelectedNode = Groups.FirstOrDefault(n => n.Id == settings.Id);
        NotifyCustomTickerCategoriesChanged();
    }

    [RelayCommand]
    private async Task RenameCustomCategoryAsync(CustomCategoryNode? parameter)
    {
        if (parameter == null) return;
        var settings = _customCategorySettings.FirstOrDefault(c => c.Id == parameter.Id);
        if (settings == null) return;

        var title = LocalizationManager.Instance["TickerList_RenameCustomCategory_Title"];
        var prompt = LocalizationManager.Instance["TickerList_EnterName"];
        var name = await _dialogService.ShowInputAsync(title, prompt, settings.Name);
        if (string.IsNullOrWhiteSpace(name) || name == settings.Name) return;

        settings.Name = name;
        RefreshCustomCategories();
        NotifyCustomTickerCategoriesChanged();
    }

    [RelayCommand]
    private async Task DeleteCustomCategoryAsync(CustomCategoryNode? parameter)
    {
        if (parameter == null) return;
        var settings = _customCategorySettings.FirstOrDefault(c => c.Id == parameter.Id);
        if (settings == null) return;

        var title = LocalizationManager.Instance["TickerList_DeleteCustomCategory_Title"];
        var message = string.Format(LocalizationManager.Instance["TickerList_DeleteCustomCategory_Message"], settings.Name);
        if (!await _dialogService.ShowConfirmationAsync(title, message)) return;

        _customCategorySettings.Remove(settings);

        // Deleting a category removes every one of its list folders too (unlike deleting a single
        // Watchlist/Portfolio node) - SelectedNode must be reset if it was the category itself OR
        // any list folder nested under it, or it's left pointing at a node no longer in Groups while
        // DisplayItems keeps showing that now-deleted folder's stale contents (sa_constraint_check).
        bool wasSelected = SelectedNode?.Id == parameter.Id ||
            settings.Folders.Any(f => f.Id == SelectedNode?.Id);
        RefreshCustomCategories();
        if (wasSelected)
        {
            SelectedNode = Groups.FirstOrDefault(n => n.Id == AllTickersId);
        }
        NotifyCustomTickerCategoriesChanged();
    }

    /// <summary>Assigns the currently checked (or single selected, as fallback) grid rows' ticker
    /// symbols into a list folder - mirrors the existing <see cref="AddToWatchlist"/>/
    /// <see cref="AddToPortfolio"/> selection-resolution convention exactly. Only a list folder
    /// (never a parent category) is a valid target - see <see cref="AssignableCategoryGroups"/>.</summary>
    [RelayCommand]
    private void AssignSelectedTickersToCustomCategory(TickerList.TickerListFolderAssignmentEntry? targetFolder)
    {
        if (targetFolder == null) return;
        var folderSettings = _customCategorySettings
            .SelectMany(c => c.Folders)
            .FirstOrDefault(f => f.Id == targetFolder.FolderId);
        if (folderSettings == null) return;

        var items = DisplayItems.Where(x => x.IsChecked).ToList();
        if (items.Count == 0 && SelectedItem != null)
        {
            items = new List<WatchlistItemViewModel> { SelectedItem };
        }
        if (items.Count == 0) return;

        bool changed = false;
        foreach (var item in items)
        {
            if (!folderSettings.ChildTickers.Contains(item.Symbol, StringComparer.OrdinalIgnoreCase))
            {
                folderSettings.ChildTickers.Add(item.Symbol);
                changed = true;
            }
        }
        if (!changed) return;

        if (SelectedNode is TickerListFolderNode currentFolderNode && currentFolderNode.Id == folderSettings.Id)
        {
            ApplyFilter();
        }
        else if (SelectedNode is CustomCategoryNode currentCustomNode &&
                 currentCustomNode.Children != null &&
                 currentCustomNode.Children.Any(c => c.Id == folderSettings.Id))
        {
            ApplyFilter();
        }
        NotifyCustomTickerCategoriesChanged();
    }

    /// <summary>Creates a new list folder under the given parent category ("Create New List") -
    /// mirrors <see cref="AddCustomCategoryAsync"/> exactly, one level down.</summary>
    [RelayCommand]
    private async Task CreateListFolderAsync(CustomCategoryNode? parent)
    {
        if (parent == null) return;
        var settings = _customCategorySettings.FirstOrDefault(c => c.Id == parent.Id);
        if (settings == null) return;

        var title = LocalizationManager.Instance["TickerList_CreateListFolder_Title"];
        var prompt = LocalizationManager.Instance["TickerList_EnterName"];
        var defaultName = LocalizationManager.Instance["TickerList_DefaultListFolderName"];

        var name = await _dialogService.ShowInputAsync(title, prompt, defaultName);
        if (string.IsNullOrWhiteSpace(name)) return;

        var folderSettings = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings { Name = name };
        settings.Folders.Add(folderSettings);
        RefreshCustomCategories();
        SelectedNode = FindNodeById(Groups, folderSettings.Id);
        NotifyCustomTickerCategoriesChanged();
    }

    [RelayCommand]
    private async Task RenameListFolderAsync(TickerListFolderNode? parameter)
    {
        if (parameter == null) return;
        var folderSettings = _customCategorySettings
            .SelectMany(c => c.Folders)
            .FirstOrDefault(f => f.Id == parameter.Id);
        if (folderSettings == null) return;

        var title = LocalizationManager.Instance["TickerList_RenameListFolder_Title"];
        var prompt = LocalizationManager.Instance["TickerList_EnterName"];
        var name = await _dialogService.ShowInputAsync(title, prompt, folderSettings.Name);
        if (string.IsNullOrWhiteSpace(name) || name == folderSettings.Name) return;

        folderSettings.Name = name;
        RefreshCustomCategories();
        NotifyCustomTickerCategoriesChanged();
    }

    [RelayCommand]
    private async Task DeleteListFolderAsync(TickerListFolderNode? parameter)
    {
        if (parameter == null) return;
        var parentSettings = _customCategorySettings.FirstOrDefault(c => c.Folders.Any(f => f.Id == parameter.Id));
        var folderSettings = parentSettings?.Folders.FirstOrDefault(f => f.Id == parameter.Id);
        if (parentSettings == null || folderSettings == null) return;

        var title = LocalizationManager.Instance["TickerList_DeleteListFolder_Title"];
        var message = string.Format(LocalizationManager.Instance["TickerList_DeleteListFolder_Message"], folderSettings.Name);
        if (!await _dialogService.ShowConfirmationAsync(title, message)) return;

        parentSettings.Folders.Remove(folderSettings);
        bool wasSelected = SelectedNode?.Id == parameter.Id;
        RefreshCustomCategories();
        if (wasSelected)
        {
            SelectedNode = Groups.FirstOrDefault(n => n.Id == AllTickersId);
        }
        NotifyCustomTickerCategoriesChanged();
    }

    private void NotifyCustomTickerCategoriesChanged()
    {
        if (_isLoaded)
        {
            _messenger.Send(new LayoutChangedMessage());
        }
    }

    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task SyncSelectedTickers()
    {
        var selectedSymbols = DisplayItems
            .Where(x => x.IsChecked)
            .Select(x => x.Symbol)
            .ToList();

        // Fallback to currently selected item if no checkboxes are checked
        if (selectedSymbols.Count == 0 && SelectedItem != null)
        {
            selectedSymbols = new List<string> { SelectedItem.Symbol };
        }

        if (selectedSymbols.Count == 0) return;

        _syncCts?.Cancel();
        _syncCts?.Dispose();
        _syncCts = new CancellationTokenSource();
        await RunSyncSessionAsync(selectedSymbols, _syncCts.Token);
    }

    [RelayCommand]
    private async Task SetAsRelativePerformanceTargetsAsync()
    {
        var checkedTickers = DisplayItems
            .Where(x => x.IsChecked)
            .Select(x => x.Symbol)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct()
            .Take(WatchlistConstants.MaxRelativePerformanceTargets)
            .ToList();

        if (checkedTickers.Count == 0 && SelectedItem != null && !string.IsNullOrWhiteSpace(SelectedItem.Symbol))
        {
            checkedTickers.Add(SelectedItem.Symbol);
        }

        if (checkedTickers.Count == 0)
        {
            return;
        }

        if (_chartSettingsManager != null)
        {
            var currentSettings = _chartSettingsManager.Current;
            var updatedSettings = currentSettings with
            {
                ComparisonTargets = checkedTickers
            };

            await _chartSettingsManager.UpdateAsync(updatedSettings);
            _logger.LogInformation("Overwrote Relative Performance targets with {Count} tickers: {Tickers}",
                checkedTickers.Count, string.Join(", ", checkedTickers));
        }
    }

    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task SyncGroup(TickerGroupNode? node)
    {
        if (node == null) return;

        var symbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectSymbolsRecursively(node, symbols, 0);

        if (symbols.Count == 0)
        {
            _logger.LogInformation("No symbols found in group {NodeName} for sync.", node.DisplayName);
            return;
        }

        _syncCts?.Cancel();
        _syncCts?.Dispose();
        _syncCts = new CancellationTokenSource();
        await RunSyncSessionAsync(symbols, _syncCts.Token);
    }

    private bool CanImportSearchRelations() => IsStorageWritable && _knowledgeImportService is not null;

    [RelayCommand(CanExecute = nameof(CanImportSearchRelations))]
    private async Task ImportSearchRelations(CancellationToken cancellationToken)
    {
        if (_knowledgeImportService is not { } importer || !IsStorageWritable || _isDisposed)
        {
            return;
        }

        var loc = LocalizationManager.Instance;
        string title = loc["SearchRelationsImport_Title"];
        string? input = await _dialogService.ShowOpenFileDialogAsync(title, ["csv", "jsonl"]);
        if (string.IsNullOrWhiteSpace(input) || cancellationToken.IsCancellationRequested || _isDisposed)
        {
            return;
        }

        try
        {
            string? format = Path.GetExtension(input).ToLowerInvariant() switch
            {
                ".csv" => KnowledgeSafeImportRequest.CsvFormat,
                ".jsonl" => KnowledgeSafeImportRequest.JsonlFormat,
                _ => null,
            };
            if (format is null)
            {
                StatusMessage = loc["SearchRelationsImport_UnsupportedFormat"];
                await _dialogService.ShowAlertAsync(title, StatusMessage);
                return;
            }

            string root = SearchStoreWriteLease.GetSearchRoot(StockAnalyzer.Core.Common.PathDiscovery.ResolveDataRootWithoutCreating());
            string target = Path.Combine(root, StockAnalyzer.Core.Services.Search.Knowledge.ParquetKnowledgeSnapshotProvider.RelationsFileName);
            if (!await _dialogService.ShowConfirmationAsync(title, string.Format(loc["SearchRelationsImport_Confirm"], target))
                || !IsStorageWritable || _isDisposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            KnowledgeSafeImportResult result = await Task.Run(() => importer.ImportSafelyAsync(
                new KnowledgeSafeImportRequest(root, "relations", input, Layer: StockAnalyzer.Core.Models.Search.KnowledgeLayerScope.Base,
                    SeedCompanyMaster: false, MinRows: 1, DryRun: false, AllowEmptyReplacement: false, InputFormat: format),
                cancellationToken), cancellationToken);
            if (_isDisposed) return;
            if (result.IsSuccess)
            {
                string summary = string.Format(loc["SearchRelationsImport_Success"], result.ImportedRowCounts["relations"]);
                StatusMessage = result.BackupFileName is { } name
                    ? string.Format(loc["SearchRelationsImport_WithBackup"], summary, name)
                    : summary;
            }
            else
            {
                StatusMessage = result.IsBusy
                    ? loc["SearchRelationsImport_Busy"]
                    : string.Format(loc["SearchRelationsImport_Failed"], result.ErrorMessage);
                await _dialogService.ShowAlertAsync(title, StatusMessage);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!_isDisposed) StatusMessage = loc["SearchRelationsImport_Canceled"];
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (_isDisposed) return;
            StatusMessage = string.Format(loc["SearchRelationsImport_Failed"], ex.Message);
            await _dialogService.ShowAlertAsync(title, StatusMessage);
        }
    }

    /// <summary>
    /// Opens the user time-series import dialog (Tools menu and the context menus of the Tickers tree), which creates a new series. After a stored import the
    /// registry is read again, the series is selected and the chart and grid rows of that symbol are refreshed; a partial success (metadata or registry not
    /// written) is shown in a dialog.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task ImportUserSeries()
    {
        var result = await _dialogService.ShowUserTimeSeriesImportDialogAsync();
        if (result is null) return;

        string message = StockAnalyzer.Avalonia.ViewModels.Dialogs.UserTimeSeriesImportViewModel.DescribeSuccess(result.Import);
        _logger.LogInformation("User series {Symbol} imported with status {Status}.", result.Symbol, result.Import.Status);
        StatusMessage = message;

        // Caches were dropped by the import; this refreshes the row, the chart and every other listener of the symbol.
        _messenger.Send(new TickerDataRefreshedMessage(result.Symbol));
        await RefreshUserSeriesAsync(result.Symbol);

        if (result.HasWarning)
        {
            await _dialogService.ShowAlertAsync(LocalizationManager.Instance["UserSeriesImport_Title"], message);
        }
    }

    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task AddTickerToMaster()
    {
        var targetProfileId = SelectedWatchlist?.Id ?? AllTickersId;

        var result = await _dialogService.ShowAddTickerDialogAsync(targetProfileId);

        if (result.RequestBulkImport)
        {
            await BulkImportAsync(result.TargetProfileIds, result.ImportTags);
            return;
        }

        var symbol = result.Symbol;
        if (string.IsNullOrWhiteSpace(symbol)) return;
        symbol = symbol.Trim().ToUpperInvariant();

        try
        {
            _logger.LogInformation("Adding ticker {Symbol} to master list and profile {ProfileId}", symbol, targetProfileId);

            // 1. Add to master registry
            await _marketDataProvider.AddTickerAsync(symbol);

            // 2. Add to the lists chosen in the dialog. No chosen list means the master list only (the dialog pre-selects the active list).
            Guid? syncTargetId = null;
            if (result.TargetProfileIds != null && result.TargetProfileIds.Count > 0)
            {
                var validTarget = result.TargetProfileIds.FirstOrDefault(id => id != AllTickersId);
                syncTargetId = validTarget != Guid.Empty ? validTarget : null;
                await Task.Run(() =>
                {
                    foreach (var profileId in result.TargetProfileIds)
                    {
                        if (profileId != AllTickersId)
                        {
                            _logger.LogDebug("Adding ticker {Symbol} to profile {ProfileId}", symbol, profileId);
                            _watchlistManager.AddTickersToProfile(profileId, new[] { symbol });
                        }
                    }
                });
            }

            // 3. Apply tag attribute if specified
            if (!string.IsNullOrWhiteSpace(result.ImportTags))
            {
                var newTags = ParseUniqueTags(result.ImportTags);

                if (newTags.Count > 0)
                {
                    var meta = await _marketDataProvider.GetMetadataAsync(symbol);
                    var existingList = !string.IsNullOrEmpty(meta.Tag)
                        ? ParseUniqueTags(meta.Tag)
                        : new List<string>();

                    bool modified = false;
                    foreach (var tag in newTags)
                    {
                        if (!existingList.Contains(tag, StringComparer.OrdinalIgnoreCase))
                        {
                            existingList.Add(tag);
                            modified = true;
                        }
                    }

                    if (modified)
                    {
                        var updatedMeta = meta with { Tag = string.Join(", ", existingList) };
                        await _marketDataProvider.SaveMetadataAsync(symbol, updatedMeta);
                        if (_viewModelCache.TryGetValue(symbol, out var vmItem))
                        {
                            vmItem.Tag = updatedMeta.Tag;
                        }
                    }
                }
            }

            // Sync metadata to _viewModelCache
            var freshMeta = await _marketDataProvider.GetMetadataAsync(symbol);
            if (!_viewModelCache.TryGetValue(symbol, out var cachedVm))
            {
                cachedVm = new WatchlistItemViewModel(symbol, symbol, "", "", 0, 0, 0, 0, 0, 0);
                cachedVm.PropertyChanged += OnItemPropertyChanged;
                _viewModelCache[symbol] = cachedVm;
            }
            ApplyMetadataToItem(cachedVm, freshMeta);

            // 4. Reload tickers, refresh sidebar nodes, select target profile and refresh grid
            RefreshNodes();
            if (syncTargetId.HasValue && syncTargetId.Value != AllTickersId)
            {
                SelectNodeById(syncTargetId.Value);
            }
            await InitializeTickersAsync();
            ApplyFilter();

            // Auto-select the newly added ticker so ChartViewModel switches to it.
            // Without this, Symbol stays on the old ticker and pressing Load reloads the old ticker.
            // The chart will initially show empty (sync not yet complete), then TickerDataRefreshedMessage
            // will trigger LoadDataAsync() once the sync completes (see RunSyncSessionAsync callback).
            _dispatcherService.Post(static state =>
            {
                state.vm.SelectedItem = state.vm.DisplayItems.FirstOrDefault(i => i.Symbol == state.symbol);
                state.vm.SelectedTicker = state.symbol;
            }, (vm: this, symbol));

            // 5. Auto-trigger sync for the new ticker to fetch data/metadata (non-blocking)
            _syncCts?.Cancel();
            _syncCts?.Dispose();
            _syncCts = new CancellationTokenSource();
            await RunSyncSessionAsync(new[] { symbol }, _syncCts.Token, rollbackOnFailure: false, targetProfileId: syncTargetId, tickerAlreadyRegistered: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add ticker {Symbol} to master list", symbol);
            await _dialogService.ShowAlertAsync(LocalizationManager.Instance["Dialog_Error"] ?? "Error", ex.Message);
        }
    }

    private void CollectSymbolsRecursively(TickerGroupNode node, HashSet<string> symbols, int depth)
    {
        if (depth > 5) return; // Strict depth limit

        if (node is AllTickersNode)
        {
            foreach (var symbol in _allTickers) symbols.Add(symbol);
        }
        else if (node is WatchlistNode watchlistNode)
        {
            foreach (var item in watchlistNode.Profile.Items) symbols.Add(item.Ticker);
        }
        else if (node is PortfolioNode portfolioNode)
        {
            foreach (var item in portfolioNode.Profile.Items) symbols.Add(item.Ticker);
        }
        else if (node is TickerListFolderNode)
        {
            // Delegates to the already-correct resolution (ChildTickers) instead of duplicating it
            // here - required for "Sync All" on a list folder to sync anything at all.
            foreach (var symbol in GetTickersForNode(node)) symbols.Add(symbol);
        }

        if (node.Children != null)
        {
            foreach (var child in node.Children)
            {
                CollectSymbolsRecursively(child, symbols, depth + 1);
            }
        }
    }

    private sealed class SyncProgressReporter : IProgress<int>
    {
        private readonly SyncItemModel _model;
        private readonly SyncItemViewModel _viewModel;
        private readonly IDispatcherService _dispatcherService;

        public SyncProgressReporter(SyncItemModel model, SyncItemViewModel viewModel, IDispatcherService dispatcherService)
        {
            _model = model ?? throw new ArgumentNullException(nameof(model));
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _dispatcherService = dispatcherService ?? throw new ArgumentNullException(nameof(dispatcherService));
        }

        public void Report(int value)
        {
            _model.UpdateProgress(value, $"Syncing {value}%");
            _dispatcherService.Post(static i => i.UpdateFromModel(), _viewModel);
        }
    }

    /// <summary>
    /// Splits the symbols into those the market-data sync may touch and the user series (imported by the owner; the vendor must never fetch into, trim or replace
    /// them). The exclusion is reported in the status line. Without a guard (no user-series support registered) nothing is excluded.
    /// </summary>
    private async Task<(List<string> Kept, int Excluded)> ExcludeUserSeriesAsync(IEnumerable<string> symbols)
    {
        var kept = new List<string>();
        int excluded = 0;
        foreach (var symbol in symbols)
        {
            if (_userSeriesGuard != null && await _userSeriesGuard.IsUserSeriesAsync(symbol))
            {
                excluded++;
            }
            else
            {
                kept.Add(symbol);
            }
        }

        if (excluded > 0)
        {
            _logger.LogInformation("Excluded {Count} user series from the operation (imported data is never synchronized or removed with the master list).", excluded);
            StatusMessage = string.Format(LocalizationManager.Instance["TickerList_UserSeriesExcluded"], excluded);
        }

        return (kept, excluded);
    }

    private async Task RunSyncSessionAsync(
        IEnumerable<string> symbols,
        CancellationToken ct,
        bool rollbackOnFailure = false,
        Guid? targetProfileId = null,
        bool tickerAlreadyRegistered = false)
    {
        var allowed = await ExcludeUserSeriesAsync(symbols);
        if (allowed.Excluded > 0 && allowed.Kept.Count == 0) return;
        symbols = allowed.Kept;

        string? preflightPreviousStatus = allowed.Excluded > 0 ? StatusMessage : null;
        try
        {
            bool envReady = await SyncPreflightHelper.EnsureSyncEnvironmentOrGuideAsync(
                _pythonService,
                _dialogService,
                tickerAlreadyRegistered,
                checking =>
                {
                    IsSyncing = checking;
                    StatusMessage = checking
                        ? (LocalizationManager.Instance["SyncPreflight_Checking"] ?? "Checking Python environment...")
                        : (preflightPreviousStatus ?? string.Empty);
                },
                ct);

            if (!envReady)
            {
                return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }

        var syncSession = _dialogService.CreateMultiSyncProgressSession();
        var vm = syncSession.ViewModel;

        var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        bool isLoopRunning = false;
        var loopLock = new object();

        Action stopHandler = () => { try { sessionCts.Cancel(); } catch { } };
        Action closeHandler = () => { try { sessionCts.Cancel(); } catch { } };
        Action startHandler = () =>
        {
            lock (loopLock)
            {
                if (isLoopRunning) return;
                isLoopRunning = true;
            }

            if (sessionCts.IsCancellationRequested)
            {
                sessionCts.Dispose();
                sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            }

            // Reset non-complete items back to Waiting
            foreach (var itemVm in vm.Items)
            {
                if (itemVm.Status != SyncStatus.Completed)
                {
                    itemVm.MarkWaiting();
                }
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    foreach (var itemVm in vm.Items)
                    {
                        if (sessionCts.Token.IsCancellationRequested) break;
                        if (itemVm.Status == SyncStatus.Completed) continue;

                        await _dispatcherService.PostAsync(
                            static state => state.cmd.ExecuteAsync(state.token),
                            (cmd: itemVm.RetryCommand, token: sessionCts.Token)
                        );

                        // Intra-ticker delay
                        var delayMin = vm.DelayMinSeconds;
                        var delayMax = vm.DelayMaxSeconds;
                        if (delayMax >= 1.0m && itemVm != vm.Items.Last() && !sessionCts.Token.IsCancellationRequested)
                        {
                            var minMs = (double)delayMin * 1000.0;
                            var maxMs = (double)delayMax * 1000.0;
                            double delayMs = Random.Shared.NextDouble() * (maxMs - minMs) + minMs;
                            await Task.Delay((int)delayMs, sessionCts.Token);
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Sync session loop error");
                }
                finally
                {
                    lock (loopLock)
                    {
                        isLoopRunning = false;
                    }
                }
            }, sessionCts.Token);
        };

        vm.RequestStopAll += stopHandler;
        vm.RequestClose += closeHandler;
        vm.RequestStartAll += startHandler;

        foreach (var symbol in symbols)
        {
            if (sessionCts.Token.IsCancellationRequested) break;
            var model = new SyncItemModel(symbol, "D1");
            var itemVm = new SyncItemViewModel(model, _dispatcherService);

            // Reusable progress reporter allocated once per ticker item
            var progress = new SyncProgressReporter(model, itemVm, _dispatcherService);
            itemVm.ProgressReporter = progress;

            itemVm.RequestRetry += async (ivm, retryCt) =>
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token, retryCt);

                try
                {
                    model.MarkSyncing();
                    _dispatcherService.Post(static i => i.UpdateFromModel(), ivm);

                    int deleteLatestBarsCount = vm.DeleteLatestBarsCount;
                    var currentConfig = new SyncSessionConfig(
                        IsTimeSeriesSyncEnabled: vm.IsTimeSeriesSyncEnabled,
                        IsMetadataSyncEnabled: vm.IsMetadataSyncEnabled,
                        IsAutoSyncEnabled: vm.IsAutoSyncEnabled,
                        IsFullHistoryEnabled: vm.IsFullHistoryEnabled,
                        DelayMinSeconds: vm.DelayMinSeconds,
                        DelayMaxSeconds: vm.DelayMaxSeconds,
                        StartSyncPeriodYears: vm.StartSyncPeriodYears,
                        IsForcePeriodDownloadEnabled: vm.IsForcePeriodDownloadEnabled,
                        IsImputeMissingMetadataEnabled: vm.IsImputeMissingMetadataEnabled
                    )
                    {
                        TrimLatestBarsCount = vm.IsTimeSeriesSyncEnabled ? deleteLatestBarsCount : 0
                    };

                    // Re-checked per item: the list was filtered when the session was built, the trim below must never reach a user series.
                    if (_userSeriesGuard != null && await _userSeriesGuard.IsUserSeriesAsync(symbol, linkedCts.Token))
                    {
                        throw new StockAnalyzer.Core.Models.UserSeries.UserSeriesProtectedException(symbol);
                    }

                    if (!currentConfig.IsTimeSeriesSyncEnabled && deleteLatestBarsCount > 0)
                    {
                        linkedCts.Token.ThrowIfCancellationRequested();
                        int deleted = await _marketDataProvider.DeleteLatestTickerDataAsync(symbol, deleteLatestBarsCount);
                        _marketDataProvider.InvalidateMetadataCache(symbol);
                        _timeFrameManager?.InvalidateCache(symbol);
                        _marketBreadthSeriesProvider?.ClearCache();
                        linkedCts.Token.ThrowIfCancellationRequested();
                        if (!currentConfig.IsMetadataSyncEnabled && deleted > 0)
                            currentConfig = currentConfig with { PublishedTrimBarsCount = deleted };
                    }

                    await _pythonService.RunUpdatePipelineAsync(symbol, currentConfig, ivm.ProgressReporter, linkedCts.Token);

                    // Invalidate cache and reload fresh metadata and candles from disk
                    _marketDataProvider.InvalidateMetadataCache(symbol);
                    _timeFrameManager?.InvalidateCache(symbol);
                    _marketBreadthSeriesProvider?.ClearCache();
                    var freshMeta = await _marketDataProvider.GetMetadataAsync(symbol);
                    IReadOnlyList<Core.Models.CandleData>? freshCandles = null;
                    try
                    {
                        freshCandles = await _marketDataProvider.GetTickersDataAsync(symbol, Core.Models.TimeFrame.D1);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to load fresh candle data for {Symbol} post-sync", symbol);
                    }

                    DateTimeOffset? lastUpdated = null;
                    try
                    {
                        lastUpdated = await _marketDataProvider.GetTimeSeriesLastUpdatedAsync(symbol);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to load time series last updated timestamp for {Symbol} post-sync", symbol);
                    }

                    _dispatcherService.Post(static state =>
                    {
                        state.vm.ApplyMetadataToItem(state.symbol, state.freshMeta);
                        if (state.freshCandles != null && state.freshCandles.Count > 0)
                        {
                            state.vm.ApplyTimeSeriesDataToItem(state.symbol, state.freshCandles);
                            var item = state.vm.DisplayItems.FirstOrDefault(i => i.Symbol == state.symbol);
                            if (item != null)
                            {
                                item.LastUpdatedUtc = state.lastUpdated;
                            }
                        }
                        // Always notify ChartViewModel and listeners to refresh when sync completes for this symbol
                        state.messenger.Send(new TickerDataRefreshedMessage(state.symbol));
                    }, (vm: this, symbol, freshMeta, freshCandles, lastUpdated, messenger: _messenger));

                    model.MarkComplete();
                    _dispatcherService.Post(static i => i.UpdateFromModel(), ivm);
                }
                catch (Exception ex)
                {
                    if (linkedCts.Token.IsCancellationRequested)
                    {
                        model.MarkCanceled();
                    }
                    else
                    {
                        _logger.LogError(ex, "Sync failed for {Symbol}: {Message}", symbol, ex.Message);
                        model.MarkError(ex.Message, (ex as PythonSyncOutcomeException)?.QuarantinedEntry);

                        if (rollbackOnFailure && ex is not PythonSyncRejectedException && ex is not PythonSyncOutcomeException)
                        {
                            try
                            {
                                _logger.LogInformation("Rolling back added ticker {Symbol} due to sync failure", symbol);
                                await _marketDataProvider.RemoveTickerAsync(symbol);
                                if (targetProfileId.HasValue && targetProfileId.Value != AllTickersId)
                                {
                                    await Task.Run(() => _watchlistManager.RemoveTickersFromProfile(targetProfileId.Value, new[] { symbol }));
                                }
                                await InitializeTickersAsync();
                            }
                            catch (Exception rollbackEx)
                            {
                                _logger.LogError(rollbackEx, "Failed to rollback ticker {Symbol} on sync failure", symbol);
                            }
                        }
                    }
                    _dispatcherService.Post(static i => i.UpdateFromModel(), ivm);
                }
            };

            vm.AddItem(itemVm);
        }

        syncSession.Show(_dialogService.GetMainWindowOwner());

        // Auto-start sync if enabled
        if (vm.IsAutoSyncEnabled)
        {
            startHandler();
        }

        vm.RequestClose += () =>
        {
            vm.RequestStopAll -= stopHandler;
            vm.RequestClose -= closeHandler;
            vm.RequestStartAll -= startHandler;
            try { sessionCts.Cancel(); } catch { }
            sessionCts.Dispose();
        };
    }

    [RelayCommand]
    private async Task AddNewListAsync(object? parameter)
    {
        bool isPortfolio = false;
        if (parameter is bool b)
        {
            isPortfolio = b;
        }
        else if (parameter is string s && bool.TryParse(s, out var b2))
        {
            isPortfolio = b2;
        }
        else
        {
            // Fallback: Check if the current selection is under the Portfolios category
            isPortfolio = IsUnderCategory(SelectedNode, PortfoliosCategoryId);
        }

        var title = isPortfolio
            ? LocalizationManager.Instance["TickerList_CreatePortfolio_Title"]
            : LocalizationManager.Instance["TickerList_CreateWatchlist_Title"];

        var defaultName = isPortfolio
            ? LocalizationManager.Instance["TickerList_DefaultPortfolioName"]
            : LocalizationManager.Instance["TickerList_DefaultWatchlistName"];

        var name = await _dialogService.ShowInputAsync(
            title,
            LocalizationManager.Instance["TickerList_EnterName"],
            defaultName);
        if (string.IsNullOrWhiteSpace(name)) return;

        await Task.Run(() =>
        {
            if (isPortfolio)
            {
                _watchlistManager.CreateProfile(name, IndicatorColor.Gray, isPortfolio: true);
            }
            else
            {
                _watchlistManager.CreateProfile(name, IndicatorColor.Gray);
            }
        });
    }

    private bool IsUnderCategory(TickerGroupNode? node, Guid categoryId)
    {
        if (node == null) return false;
        if (node.Id == categoryId) return true;

        // Check if parent is category
        return Groups.Any(g => g.Id == categoryId && g.Children != null && g.Children.Any(c => c.Id == node.Id));
    }

    [RelayCommand]
    private async Task RenameNode(object? parameter)
    {
        var profile = parameter as WatchlistProfile ?? (parameter as WatchlistNode)?.Profile ?? (parameter as PortfolioNode)?.Profile ?? (parameter as UserSeriesListNode)?.Profile
            ?? SelectedWatchlist ?? (SelectedNode as UserSeriesListNode)?.Profile;
        if (profile == null || profile.Id == AllTickersId) return;

        var title = LocalizationManager.Instance["TickerList_RenameList_Title"];
        var prompt = LocalizationManager.Instance["TickerList_EnterName"];
        var name = await _dialogService.ShowInputAsync(title, prompt, profile.Name);
        if (!string.IsNullOrWhiteSpace(name) && name != profile.Name)
        {
            var profileId = profile.Id;
            await Task.Run(() => _watchlistManager.UpdateProfileName(profileId, name));
        }
    }

    [RelayCommand]
    private async Task DeleteNode(object? parameter)
    {
        // Try to identify what to delete
        WatchlistProfile? profile = parameter as WatchlistProfile;
        WatchlistNode? wlNode = parameter as WatchlistNode;
        PortfolioNode? pNode = parameter as PortfolioNode;

        if (profile == null && wlNode != null) profile = wlNode.Profile;
        if (profile == null && pNode != null) profile = pNode.Profile;
        if (profile == null && parameter is UserSeriesListNode uNode) profile = uNode.Profile;
        if (profile == null && parameter == null) profile = SelectedWatchlist ?? (SelectedNode as UserSeriesListNode)?.Profile;

        if (profile != null)
        {
            if (profile.Id == AllTickersId) return;
            var typeName = profile.IsPortfolio
                ? LocalizationManager.Instance["TickerList_TypeName_Portfolio"]
                : profile.IsUserSeriesList
                    ? LocalizationManager.Instance["TickerList_TypeName_UserSeriesList"]
                    : LocalizationManager.Instance["TickerList_TypeName_Watchlist"];

            var title = string.Format(LocalizationManager.Instance["TickerList_DeleteConfirm_Title"], typeName);
            var message = string.Format(LocalizationManager.Instance["TickerList_DeleteConfirm_Message"], profile.Name);

            if (await _dialogService.ShowConfirmationAsync(title, message))
            {
                var profileId = profile.Id;
                await Task.Run(() => _watchlistManager.DeleteProfile(profileId));

                if (SelectedNode is WatchlistNode wln && wln.Profile.Id == profileId)
                {
                    SelectedNode = Groups.FirstOrDefault(n => n.Id == AllTickersId);
                }
                else if (SelectedNode is PortfolioNode pn && pn.Profile.Id == profileId)
                {
                    SelectedNode = Groups.FirstOrDefault(n => n.Id == AllTickersId);
                }
                else if (SelectedNode is UserSeriesListNode uln && uln.Profile.Id == profileId)
                {
                    SelectedNode = Groups.FirstOrDefault(n => n.Id == AllTickersId);
                }
            }
        }
    }

    [RelayCommand]
    private async Task AddFilter(object? parameter)
    {
        var parentNode = parameter as TickerGroupNode;
        if (parentNode == null) return;

        var initial = new StockAnalyzer.Core.Models.Settings.FilterSettings
        {
            ParentId = parentNode.Id
        };

        FilterNode? filterNode = null;

        var result = await _dialogService.ShowFilterSettingsDialogAsync(initial, onApply: applied =>
        {
            if (filterNode == null)
            {
                filterNode = new FilterNode(applied);
                parentNode.Children?.Add(filterNode);
                SelectedNode = filterNode;
            }
            else
            {
                filterNode.UpdateSettings(applied);
            }
            ApplyFilter();
        });

        if (result != null)
        {
            if (filterNode == null)
            {
                filterNode = new FilterNode(result);
                parentNode.Children?.Add(filterNode);
                SelectedNode = filterNode;
            }
            else
            {
                filterNode.UpdateSettings(result);
            }
            ApplyFilter();
        }
        else
        {
            // Rollback if cancelled and we temporarily added a filter node
            if (filterNode != null)
            {
                parentNode.Children?.Remove(filterNode);
                SelectedNode = parentNode;
                ApplyFilter();
            }
        }
    }

    [RelayCommand]
    private async Task EditFilter(object? parameter)
    {
        var filterNode = parameter as FilterNode;
        if (filterNode == null) return;

        var originalSettings = CloneFilterSettings(filterNode.Settings);

        var result = await _dialogService.ShowFilterSettingsDialogAsync(filterNode.Settings, onApply: applied =>
        {
            filterNode.UpdateSettings(applied);
            ApplyFilter();
        });

        if (result != null)
        {
            filterNode.UpdateSettings(result);
            ApplyFilter();
        }
        else
        {
            // Revert changes if cancelled
            filterNode.UpdateSettings(originalSettings);
            ApplyFilter();
        }
    }

    [RelayCommand]
    private async Task OpenFilterTemplatePicker(object? parameter)
    {
        var filterNode = parameter as FilterNode;
        if (filterNode == null) return;

        await _dialogService.ShowFilterTemplatePickerDialogAsync(this, filterNode);
    }

    [RelayCommand]
    private async Task OpenFilterTemplatePickerForNewFilter(object? parameter)
    {
        var parentNode = parameter as TickerGroupNode;
        if (parentNode == null) return;

        await _dialogService.ShowFilterTemplatePickerForNewFilterDialogAsync(this, parentNode);
    }

    private StockAnalyzer.Core.Models.Settings.FilterSettings CloneFilterSettings(StockAnalyzer.Core.Models.Settings.FilterSettings source)
    {
        if (source == null) return null;
        var clone = new StockAnalyzer.Core.Models.Settings.FilterSettings
        {
            Id = source.Id,
            Name = source.Name,
            ParentId = source.ParentId,
            Rules = CloneFilterRules(source.Rules)
        };
        return clone;
    }

    [RelayCommand]
    private async Task DeleteFilter(object? parameter)
    {
        var filterNode = parameter as FilterNode;
        if (filterNode == null) return;

        var parentNode = FindParentNode(Groups, filterNode);
        var collection = parentNode?.Children ?? Groups;
        if (collection.Contains(filterNode))
        {
            collection.Remove(filterNode);
            if (SelectedNode == filterNode)
            {
                SelectedNode = Groups.FirstOrDefault(n => n.Id == AllTickersId);
            }
            else
            {
                ApplyFilter();
            }
        }
    }

    public List<StockAnalyzer.Core.Models.Settings.FilterSettings> ExportFilterSettings()
    {
        var result = new List<StockAnalyzer.Core.Models.Settings.FilterSettings>();
        CollectTopLevelFilterNodes(null, Groups, result);
        return result;
    }

    /// <summary>Recursively collects every <see cref="FilterNode"/> at its first point of occurrence
    /// under any node in the tree (a category's own direct filter, a Watchlist/Portfolio/custom
    /// category's filter, etc.), without recursing further into a collected filter's own children -
    /// <see cref="ExportFilterSettingsRecursive"/> already walks those. Replaces a previous hardcoded
    /// 3-root enumeration (AllTickers/Watchlists/Portfolios only) that silently dropped any filter
    /// added directly under a category node itself.</summary>
    private void CollectTopLevelFilterNodes(TickerGroupNode? parent, IEnumerable<TickerGroupNode> nodes, List<StockAnalyzer.Core.Models.Settings.FilterSettings> result)
    {
        foreach (var node in nodes)
        {
            if (node is FilterNode filterNode)
            {
                result.Add(ExportFilterSettingsRecursive(filterNode, parent?.Id ?? AllTickersId));
            }
            else if (node.Children != null)
            {
                CollectTopLevelFilterNodes(node, node.Children, result);
            }
        }
    }

    private StockAnalyzer.Core.Models.Settings.FilterSettings ExportFilterSettingsRecursive(FilterNode node, Guid parentId)
    {
        var settings = new StockAnalyzer.Core.Models.Settings.FilterSettings
        {
            Id = node.Settings.Id,
            Name = node.DisplayName,
            ParentId = parentId,
            Rules = node.Settings.Rules,
            Children = new List<StockAnalyzer.Core.Models.Settings.FilterSettings>()
        };

        if (node.Children != null)
        {
            foreach (var child in node.Children.OfType<FilterNode>())
            {
                settings.Children.Add(ExportFilterSettingsRecursive(child, node.Settings.Id));
            }
        }

        return settings;
    }

    public void ImportFilterSettings(List<StockAnalyzer.Core.Models.Settings.FilterSettings> filterSettingsList)
    {
        if (filterSettingsList == null) return;

        _logger.LogInformation("ImportFilterSettings: restoring {Count} filter(s) from workspace settings.", filterSettingsList.Count);

        RemoveAllFilterNodes(Groups);

        foreach (var settings in filterSettingsList)
        {
            AddFilterNodeToParent(settings);
        }
    }

    /// <summary>Removes every <see cref="FilterNode"/> anywhere in the tree before a full re-import,
    /// leaving all other node types (Watchlist/Portfolio/custom category/list folder) untouched.
    /// Mirrors <see cref="CollectTopLevelFilterNodes"/>'s generic tree walk instead of the previous
    /// hardcoded per-root clearing, so it stays correct for any node type that can host a direct
    /// filter, present or future.</summary>
    private void RemoveAllFilterNodes(IEnumerable<TickerGroupNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Children == null) continue;

            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                if (node.Children[i] is FilterNode)
                {
                    node.Children.RemoveAt(i);
                }
            }

            RemoveAllFilterNodes(node.Children);
        }
    }

    private void AddFilterNodeToParent(StockAnalyzer.Core.Models.Settings.FilterSettings settings)
    {
        var filterNode = new FilterNode(settings);
        if (settings.Children != null)
        {
            foreach (var childSettings in settings.Children)
            {
                var childNode = CreateFilterNodeRecursive(childSettings);
                filterNode.Children?.Add(childNode);
            }
        }

        var parentNode = FindNodeById(Groups, settings.ParentId);
        if (parentNode != null)
        {
            parentNode.Children?.Add(filterNode);
            _logger.LogInformation("ImportFilterSettings: added filter '{Name}' ({Id}) under parent {ParentId}.", settings.Name, settings.Id, settings.ParentId);
        }
        else
        {
            _logger.LogWarning("ImportFilterSettings: parent node {ParentId} not found for filter '{Name}' ({Id}); filter was dropped.", settings.ParentId, settings.Name, settings.Id);
        }
    }

    private FilterNode CreateFilterNodeRecursive(StockAnalyzer.Core.Models.Settings.FilterSettings settings)
    {
        var node = new FilterNode(settings);
        if (settings.Children != null)
        {
            foreach (var childSettings in settings.Children)
            {
                node.Children?.Add(CreateFilterNodeRecursive(childSettings));
            }
        }
        return node;
    }

    /// <summary>Builds a FilterTemplate snapshot of the given node's subtree (rules + nested children).</summary>
    public StockAnalyzer.Core.Models.Templates.FilterTemplate BuildFilterTemplateFromNode(FilterNode node, string templateName)
    {
        return new StockAnalyzer.Core.Models.Templates.FilterTemplate
        {
            Name = templateName,
            RootSettings = ExportFilterSettingsRecursive(node, Guid.Empty)
        };
    }

    /// <summary>Replaces the target node's rules and children with the template's subtree (Replace semantics).</summary>
    public void ApplyFilterTemplateAsReplace(FilterNode targetNode, StockAnalyzer.Core.Models.Templates.FilterTemplate template)
    {
        if (targetNode == null || template?.RootSettings == null) return;

        targetNode.Settings.Rules = CloneFilterRules(template.RootSettings.Rules);
        targetNode.Children?.Clear();
        foreach (var childSettings in template.RootSettings.Children)
        {
            var clonedChild = CloneFilterSubtree(childSettings, Guid.NewGuid(), targetNode.Settings.Id);
            targetNode.Children?.Add(CreateFilterNodeRecursive(clonedChild));
        }
        ApplyFilter();
    }

    /// <summary>Adds the template's subtree as a new child of the target node, preserving existing children (Add semantics).</summary>
    public void ApplyFilterTemplateAsAppend(FilterNode targetNode, StockAnalyzer.Core.Models.Templates.FilterTemplate template)
    {
        if (targetNode == null || template?.RootSettings == null) return;

        var clonedRoot = CloneFilterSubtree(template.RootSettings, Guid.NewGuid(), targetNode.Settings.Id);
        targetNode.Children?.Add(CreateFilterNodeRecursive(clonedRoot));
        ApplyFilter();
    }

    /// <summary>Creates a brand-new FilterNode from the template's subtree as a child of parentNode (for non-Filter tree nodes such as AllTickers/Watchlist/Portfolio, which have no existing filter subtree to replace or append onto).</summary>
    public void CreateFilterNodeFromTemplate(TickerGroupNode parentNode, StockAnalyzer.Core.Models.Templates.FilterTemplate template)
    {
        if (parentNode == null || template?.RootSettings == null) return;

        var clonedRoot = CloneFilterSubtree(template.RootSettings, Guid.NewGuid(), parentNode.Id);
        var newNode = CreateFilterNodeRecursive(clonedRoot);
        parentNode.Children?.Add(newNode);
        SelectedNode = newNode;
        ApplyFilter();
    }

    /// <summary>Deep-clones a filter subtree, assigning a fresh Id to the root and to every descendant to avoid Id collisions with the live tree.</summary>
    private StockAnalyzer.Core.Models.Settings.FilterSettings CloneFilterSubtree(StockAnalyzer.Core.Models.Settings.FilterSettings source, Guid id, Guid parentId)
    {
        var clone = new StockAnalyzer.Core.Models.Settings.FilterSettings
        {
            Id = id,
            Name = source.Name,
            ParentId = parentId,
            Rules = CloneFilterRules(source.Rules),
            Children = new List<StockAnalyzer.Core.Models.Settings.FilterSettings>()
        };

        foreach (var child in source.Children)
        {
            clone.Children.Add(CloneFilterSubtree(child, Guid.NewGuid(), clone.Id));
        }

        return clone;
    }

    private static List<StockAnalyzer.Core.Models.Settings.FilterRule> CloneFilterRules(List<StockAnalyzer.Core.Models.Settings.FilterRule> rules)
    {
        return rules.Select(r => r.Clone()).ToList();
    }

    public void RefreshNodes()
    {
        _isInternalChange = true;
        try
        {
            var currentSelectionId = SelectedNode?.Id;

            // 1. Ensure Categories exist (Zero-Allocation Diff)
            SyncCategory(AllTickersId, LocalizationManager.Instance["TickerList_Category_AllTickers"], null);
            var wlCategory = SyncCategory(WatchlistsCategoryId, LocalizationManager.Instance["TickerList_Category_Watchlists"], null);
            var pCategory = SyncCategory(PortfoliosCategoryId, LocalizationManager.Instance["TickerList_Category_Portfolios"], null);

            // Force Order: All Tickers (0), Watchlists (1), Portfolios (2)
            EnsureCategoryOrder(AllTickersId, 0);
            EnsureCategoryOrder(WatchlistsCategoryId, 1);
            EnsureCategoryOrder(PortfoliosCategoryId, 2);
            SyncUserSeriesNode();

            // 2. Sync Watchlists
            var allProfiles = _watchlistManager.GetAllProfiles();
            // 1. Sync Watchlists
            _syncBuffer.Clear();
            foreach (var p in allProfiles)
            {
                if (p.IsWatchlist)
                {
                    _syncBuffer.Add(new WatchlistNode(p));
                }
            }
            // Simple sort by Name
            _syncBuffer.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            SyncChildren(wlCategory, _syncBuffer);

            // 2. Sync Portfolios
            _syncBuffer.Clear();
            foreach (var p in allProfiles)
            {
                if (p.IsPortfolio)
                {
                    _syncBuffer.Add(new PortfolioNode(p));
                }
            }
            _syncBuffer.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            SyncChildren(pCategory, _syncBuffer);

            // 2b. Sync the user time series lists under the user-series node (absent when the host registered no user-series registry). The filters added to the node
            // are its children too and stay.
            var userSeriesNode = Groups.FirstOrDefault(n => n.Id == UserSeriesNodeId);
            if (userSeriesNode != null)
            {
                _syncBuffer.Clear();
                foreach (var p in allProfiles)
                {
                    if (p.IsUserSeriesList)
                    {
                        _syncBuffer.Add(new UserSeriesListNode(p));
                    }
                }
                _syncBuffer.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
                SyncChildren(userSeriesNode, _syncBuffer, keepFilterNodes: true);
            }
            OnPropertyChanged(nameof(UserSeriesLists));

            // 3. Sync custom categories (always after the 3 fixed categories)
            SyncCustomCategoryNodes();

            // 4. Restore selection
            if (currentSelectionId.HasValue)
            {
                SelectedNode = FindNodeById(Groups, currentSelectionId.Value);
            }

            if (SelectedNode == null)
            {
                SelectedNode = Groups.FirstOrDefault(n => n.Id == AllTickersId);
            }
        }
        finally
        {
            _isInternalChange = false;
        }

        // Internal selection changes skip the normal node-change callback, so refresh its quick-filter ownership here.
        RefreshQuickFilterForSelectedNode();
        // Trigger grid refresh if the selected node was affected by the sync
        ApplyFilter();
    }

    /// <summary>
    /// Keeps the user-series root as the fourth top-level node (below Portfolios, not inside it). It exists only when the application registered the user-series
    /// registry, so a host without user-series support keeps the three fixed roots exactly as before.
    /// </summary>
    private void SyncUserSeriesNode()
    {
        if (_userSeriesRegistry == null) return;

        string name = LocalizationManager.Instance["TickerList_Category_UserSeries"];
        var existing = Groups.FirstOrDefault(n => n.Id == UserSeriesNodeId);
        if (existing == null)
        {
            Groups.Add(new UserSeriesNode(name));
        }
        else
        {
            existing.DisplayName = name;
        }

        EnsureCategoryOrder(UserSeriesNodeId, UserSeriesNodeIndex);
    }

    /// <summary>The imported user series, as listed in the registry when it was last read.</summary>
    public IReadOnlyList<string> UserSeriesSymbols => _userSeriesSymbols;

    /// <summary>
    /// Reads the registry (off the UI thread, it is a file) and shows the series under <see cref="UserSeriesNode"/>. An unreadable registry shows an empty list and
    /// logs; it never throws. <paramref name="selectSymbol"/> selects that series in the grid once it is listed (after an import).
    /// </summary>
    public async Task RefreshUserSeriesAsync(string? selectSymbol = null)
    {
        if (_userSeriesRegistry == null) return;

        IReadOnlyList<string> symbols;
        try
        {
            symbols = await Task.Run(() => _userSeriesRegistry.GetSymbolsAsync());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The user-series registry could not be read for the Tickers tab.");
            symbols = Array.Empty<string>();
        }

        _dispatcherService.Post(static state => state.vm.ApplyUserSeries(state.symbols, state.selectSymbol), (vm: this, symbols, selectSymbol));
    }

    private void ApplyUserSeries(IReadOnlyList<string> symbols, string? selectSymbol)
    {
        if (_isDisposed) return;

        var sorted = symbols.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        bool changed = !sorted.SequenceEqual(_userSeriesSymbols, StringComparer.OrdinalIgnoreCase);
        _userSeriesSymbols = sorted;
        SyncUserSeriesNode();

        if (changed)
        {
            TickerTagFilter.RebuildAvailableSuggestions();
            _ = RefreshExistingTagsAsync();
        }

        if (selectSymbol != null)
        {
            SelectNodeById(UserSeriesNodeId);
            ApplyFilter(); // the selection change only schedules the rebuild; the row must exist before it is selected
            SelectedItem = DisplayItems.FirstOrDefault(i => string.Equals(i.Symbol, selectSymbol, StringComparison.OrdinalIgnoreCase));
            SelectedTicker = SelectedItem?.Symbol ?? selectSymbol;
        }
        else if (changed && SelectedNode is UserSeriesNode)
        {
            ApplyFilter();
        }
    }

    private void EnsureCategoryOrder(Guid id, int targetIndex)
    {
        var node = Groups.FirstOrDefault(n => n.Id == id);
        if (node != null)
        {
            var currentIndex = Groups.IndexOf(node);
            if (currentIndex != targetIndex && currentIndex != -1)
            {
                Groups.RemoveAt(currentIndex);
                Groups.Insert(targetIndex, node);
            }
        }
    }

    private TickerGroupNode SyncCategory(Guid id, string name, TickerGroupNode? parent)
    {
        var collection = parent?.Children ?? Groups;
        var existing = collection.FirstOrDefault(n => n.Id == id);
        if (existing == null)
        {
            existing = (id == AllTickersId) ? new AllTickersNode(name) : new CategoryNode(id, name);
            collection.Add(existing);
        }
        else
        {
            existing.DisplayName = name;
        }
        return existing;
    }

    /// <param name="keepFilterNodes">True for a parent whose <see cref="FilterNode"/> children are not part of <paramref name="newChildren"/> (the user-series node): they are kept, after the synced nodes.</param>
    private void SyncChildren(TickerGroupNode parent, List<TickerGroupNode> newChildren, bool keepFilterNodes = false)
    {
        var currentChildren = parent.Children!;

        // 1. Remove gone (Manual reverse loop to avoid allocations and collection modification issues)
        for (int i = currentChildren.Count - 1; i >= 0; i--)
        {
            if (keepFilterNodes && currentChildren[i] is FilterNode) continue;
            var currentId = currentChildren[i].Id;
            bool existsInNew = false;
            for (int j = 0; j < newChildren.Count; j++)
            {
                if (newChildren[j].Id == currentId)
                {
                    existsInNew = true;
                    break;
                }
            }

            if (!existsInNew)
            {
                currentChildren.RemoveAt(i);
            }
        }

        // 2. Add or Update
        for (int i = 0; i < newChildren.Count; i++)
        {
            var newNode = newChildren[i];
            TickerGroupNode? existing = null;

            // Find existing node
            for (int j = 0; j < currentChildren.Count; j++)
            {
                if (currentChildren[j].Id == newNode.Id)
                {
                    existing = currentChildren[j];
                    break;
                }
            }

            if (existing == null)
            {
                currentChildren.Insert(i, newNode);
            }
            else
            {
                // Update display name if changed
                if (existing.DisplayName != newNode.DisplayName)
                {
                    existing.DisplayName = newNode.DisplayName;
                }

                // Sync data profiles
                if (existing is WatchlistNode existingW && newNode is WatchlistNode newW)
                {
                    existingW.UpdateProfile(newW.Profile);
                }
                else if (existing is PortfolioNode existingP && newNode is PortfolioNode newP)
                {
                    existingP.UpdateProfile(newP.Profile);
                }
                else if (existing is UserSeriesListNode existingU && newNode is UserSeriesListNode newU)
                {
                    existingU.UpdateProfile(newU.Profile);
                }
                else if (existing is TickerListFolderNode existingF && newNode is TickerListFolderNode newF)
                {
                    existingF.UpdateSettings(newF.Settings);
                }

                // Ensure correct order (Move if necessary)
                int currentIndex = currentChildren.IndexOf(existing);
                if (currentIndex != i)
                {
                    currentChildren.Move(currentIndex, i);
                }
            }
        }
    }

    public void SelectNodeById(Guid id)
    {
        var node = FindNodeById(Groups, id);
        if (node != null)
        {
            SelectedNode = node;
        }
    }

    private TickerGroupNode? FindNodeById(IEnumerable<TickerGroupNode> nodes, Guid id)
    {
        foreach (var node in nodes)
        {
            if (node.Id == id) return node;
            if (node.Children != null)
            {
                var found = FindNodeById(node.Children, id);
                if (found != null) return found;
            }
        }
        return null;
    }

    private async Task InitializeTickersAsync()
    {
        if (_isInitializing) return;
        _isInitializing = true;

        try
        {
            var tickers = await _marketDataProvider.GetAvailableTickersAsync();
            var sortedTickers = tickers.OrderBy(t => t).ToList();

            // Optimization: Only update if the list has changed or is empty
            if (AvailableTickers.Count > 0 && AvailableTickers.SequenceEqual(sortedTickers))
            {
                return;
            }

            _pendingTickers = sortedTickers;
            _dispatcherService.Post(static vm => vm.ApplyPendingTickers(), this);
        }
        catch (Exception ex)

        {
            _logger.LogError(ex, "Failed to load tickers");
        }
        finally
        {
            _isInitializing = false;
        }
    }

    private void ApplyPendingTickers()
    {
        if (_pendingTickers == null) return;

        var current = SelectedTicker;
        _allTickers.Clear();
        _allTickers.AddRange(_pendingTickers);
        _pendingTickers = null;

        ApplyFilter();

        // Restore selection if it existed (e.g. from workspace restoration)
        if (!string.IsNullOrEmpty(current))
        {
            SelectedTicker = current;
        }

        TickerTagFilter.RebuildAvailableSuggestions();
        _ = RefreshExistingTagsAsync();
    }

    private void OnWatchlistsChanged(object? sender, EventArgs e) => _dispatcherService.Post(_refreshNodesDelegate);

    partial void OnSelectedTickerChanged(string? value)

    {
        // Auto Play restarts its countdown for any selection it did not cause (also selections that arrive
        // through Receive(TickerSelectedMessage), which return early below).
        _autoPlay?.NotifyExternalSelection();
        if (_isSyncingSelection) return;
        if (!string.IsNullOrEmpty(value))
        {
            _messenger.Send(new TickerSelectedMessage(value));
        }
    }

    public void Receive(TickerSelectedMessage message)
    {
        _dispatcherService.Post(static state => state.vm.ApplySyncedSelection(state.message.Value), (vm: this, message));
    }

    /// <summary>
    /// Synchronizes <see cref="SelectedItem"/> and <see cref="SelectedTicker"/> to match the active
    /// chart symbol without re-broadcasting <see cref="TickerSelectedMessage"/>.
    /// </summary>
    public void SyncSelectionFromActiveChart(string? ticker)
    {
        if (string.IsNullOrEmpty(ticker)) return;
        if (string.Equals(_selectedTicker, ticker, StringComparison.Ordinal)
            && string.Equals(SelectedItem?.Symbol, ticker, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (_dispatcherService.CheckAccess())
        {
            ApplySyncedSelection(ticker);
        }
        else
        {
            _dispatcherService.Post(static state => state.vm.ApplySyncedSelection(state.ticker), (vm: this, ticker));
        }
    }

    private void ApplySyncedSelection(string ticker)
    {
        _isSyncingSelection = true;
        try
        {
            SelectedItem = DisplayItems.FirstOrDefault(i => i.Symbol == ticker);
            SelectedTicker = ticker;
        }
        finally
        {
            _isSyncingSelection = false;
        }
    }

    /// <summary>
    /// Handles data-availability notifications (e.g. the Ticker Dashboard's History tab deleting
    /// time series rows, or a MultiSync completion for a single symbol). Re-fetches the symbol's
    /// candles and refreshes the corresponding watchlist row so it never keeps showing
    /// Open/High/Low/Close/Volume/Change values that no longer match what's on disk.
    /// </summary>
    public void Receive(TickerDataRefreshedMessage message)
    {
        var symbol = message.Value;
        if (string.IsNullOrEmpty(symbol)) return;

        // The RS Rating ranks the whole watchlist universe (also the rows a filter hides), and one symbol's new closes move every other rank.
        ScheduleRsRatingRefreshFor(symbol);

        if (_snapshotProvider != null
            && Volatile.Read(ref _quickFilterDisposed) == 0
            && !string.IsNullOrWhiteSpace(TickerTagFilter.FilterText))
        {
            _dispatcherService.Post(static vm =>
            {
                if (Volatile.Read(ref vm._quickFilterDisposed) != 0)
                {
                    return;
                }

                if (!string.IsNullOrWhiteSpace(vm.TickerTagFilter.FilterText))
                {
                    vm.ScheduleAsyncQuickFilter(vm.TickerTagFilter.FilterText, vm.TickerTagFilter.Scope, TimeSpan.Zero);
                }
            }, this);
        }

        if (!DisplayItems.Any(i => i.Symbol == symbol)) return;

        _dispatcherService.PostAsync(static async state =>
        {
            try
            {
                var candles = await state.vm._marketDataProvider.GetTickersDataAsync(state.symbol, Core.Models.TimeFrame.D1);
                state.vm.ApplyTimeSeriesDataToItem(state.symbol, candles);
            }
            catch (Exception ex)
            {
                state.vm._logger.LogWarning(ex, "Failed to refresh watchlist row for {Symbol} after TickerDataRefreshedMessage.", state.symbol);
            }
        }, (vm: this, symbol));
    }

    /// <summary>Refreshes a row's strategy columns when UserStrategyMetadataRepository reports its ticker
    /// changed (a new Notes-tab article, or a Ticker Dashboard save for it), so the Tickers grid
    /// does not require an app restart to pick up the update. May fire on a background
    /// thread (see StrategyChanged's doc comment), hence the dispatcher hop.</summary>
    private void OnStrategyChanged(string ticker)
    {
        if (string.IsNullOrEmpty(ticker)) return;

        _dispatcherService.Post(() =>
        {
            if (_isDisposed) return;
            // A row keeps the spelling of its list, and two lists can spell one ticker differently.
            foreach (var item in _viewModelCache.Values)
            {
                if (StockAnalyzer.Core.Services.UserStrategyMetadataRepository.IsChangedTicker(item.Symbol, ticker))
                {
                    item.ReloadStrategyMetadata();
                }
            }
        });
    }

    partial void OnSelectedNodeChanged(TickerGroupNode? value)
    {
        TrackAutoPlayListTransition(value);
        if (_isInternalChange) return;
        _filterRowLoadCts?.Cancel();
        SavedFilterNotice = string.Empty;
        SavedFilterMigrationWarning = string.Empty;


        OnPropertyChanged(nameof(SelectedWatchlist));
        OnPropertyChanged(nameof(OtherWatchlists));
        OnPropertyChanged(nameof(AllPortfolios));

        RefreshQuickFilterForSelectedNode();

        // Deferred: ApplyFilter() clears/rebuilds DisplayItems synchronously (can be hundreds of rows).
        // Selection changes originating from a tree-row click land in the same input dispatch as the
        // row's expand/collapse toggle (TickerListView.axaml.cs OnTreeViewPointerPressed); running the
        // rebuild inline there blocks that frame's layout pass and makes the expand/collapse feel janky.
        // Guarded with _isDisposed since this now runs on a later dispatcher tick, after Dispose() could
        // have already cleared _viewModelCache/DisplayItems.
        _dispatcherService.Post(static vm =>
        {
            if (vm._isDisposed) return;
            vm.ApplyFilter();
        }, this);

        // The Column Customization dropdown selection is kept per ticker list.
        if (value != null && value is not ActionNode)
        {
            ColumnTemplateSelector.OnActiveListChanged(value.Id);
        }
    }

    /// <summary>
    /// Intersects <see cref="_tickerSortBuffer"/> (already populated from <see cref="SelectedNode"/>)
    /// with the active right-column secondary filters (Screener Templates filter AND Ticker/Tag
    /// filter). A null filter is treated as inactive and contributes no restriction, so
    /// <see cref="ApplyFilter"/>'s pre-existing node-based result is unchanged while both are null.
    /// </summary>
    private void ApplySecondaryFilters(HashSet<string>? quickFilterSymbols)
    {
        if (_screenerTemplateFilterSymbols is null && quickFilterSymbols is null)
        {
            return;
        }

        for (int i = _tickerSortBuffer.Count - 1; i >= 0; i--)
        {
            var ticker = _tickerSortBuffer[i];
            if ((_screenerTemplateFilterSymbols != null && !_screenerTemplateFilterSymbols.Contains(ticker)) ||
                (quickFilterSymbols != null && !quickFilterSymbols.Contains(ticker)))
            {
                _tickerSortBuffer.RemoveAt(i);
            }
        }
    }

    /// <summary>Applies <paramref name="filterText"/> (the Ticker/Tag filter box's current text) as the
    /// Ticker/Tag secondary filter. When no snapshot provider is injected, performs synchronous symbol/tag
    /// substring matching; when a snapshot provider is available, runs the debounced 4-state async search.</summary>
    public void ApplyTickerTagFilter(string? filterText)
    {
        if (Volatile.Read(ref _quickFilterDisposed) != 0)
            return;

        if (_snapshotProvider is not null)
        {
            ScheduleAsyncQuickFilter(filterText, TickerTagFilter.Scope, QuickFilterDebounceDelay);
            return;
        }

        TickerTagFilter.IsQueryLimitExceeded = false;

        if (string.IsNullOrWhiteSpace(filterText))
        {
            _tickerTagFilterSymbols = null;
        }
        else
        {
            var trimmed = filterText.Trim();
            var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ticker in _allTickers.Concat(_userSeriesSymbols))
            {
                if (ticker.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(ticker);
                    continue;
                }
                if (_tickerTags.TryGetValue(ticker, out var tags) &&
                    tags.Exists(t => t.Contains(trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    matches.Add(ticker);
                }
            }
            _tickerTagFilterSymbols = matches;
        }
        ApplyFilter();
        TickerTagFilter.SetSearchPresentation(QuickFilterState.Idle,
            string.IsNullOrWhiteSpace(filterText) ? QuickFilterOutcome.None : GetVisibleQuickFilterOutcome());
    }

    private void OnQuickFilterScopeChanged(QuickFilterScope scope)
    {
        if (_snapshotProvider is null || Volatile.Read(ref _quickFilterDisposed) != 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(TickerTagFilter.FilterText))
        {
            return;
        }

        ScheduleAsyncQuickFilter(TickerTagFilter.FilterText, scope, TimeSpan.Zero);
    }

    private void CancelQuickFilterImmediate()
    {
        if (Volatile.Read(ref _quickFilterDisposed) != 0)
        {
            return;
        }

        TickerGroupNode? node = SelectedNode;
        long generation = ResetQuickFilterRequest();
        if (!OwnsQuickFilter(generation, node, CancellationToken.None))
            return;
        _tickerTagFilterSymbols = null;
        ApplyFilter();
    }

    private void RefreshQuickFilterForSelectedNode()
    {
        if (_snapshotProvider is null || Volatile.Read(ref _quickFilterDisposed) != 0)
            return;

        if (string.IsNullOrWhiteSpace(TickerTagFilter.FilterText))
            ResetQuickFilterRequest();
        else
            ScheduleAsyncQuickFilter(TickerTagFilter.FilterText, TickerTagFilter.Scope, TimeSpan.Zero);
    }

    private long ResetQuickFilterRequest()
    {
        long generation = Interlocked.Increment(ref _quickFilterGeneration);
        TickerGroupNode? node = SelectedNode;
        CancelAndDisposeQuickFilterCts(Interlocked.Exchange(ref _quickFilterCts, null));
        if (OwnsQuickFilter(generation, node, CancellationToken.None))
        {
            Volatile.Write(ref _activeQuickFilterTask, Task.CompletedTask);
            _acceptedQuickFilterNode = null;
            PresentQuickFilter(QuickFilterState.Idle, queryLimitExceeded: false);
        }
        return generation;
    }

    private QuickFilterOutcome GetVisibleQuickFilterOutcome() =>
        HasSavedFilterNotice ? QuickFilterOutcome.None :
        DisplayItems.Count == 0 ? QuickFilterOutcome.NoMatches : QuickFilterOutcome.Matches;

    private bool OwnsQuickFilter(long generation, TickerGroupNode? node, CancellationToken ct) =>
        Volatile.Read(ref _quickFilterDisposed) == 0 &&
        generation == Volatile.Read(ref _quickFilterGeneration) &&
        !ct.IsCancellationRequested &&
        ReferenceEquals(SelectedNode, node);

    internal static bool IsOverLimitFailure(string? rawQuery, TickerSearchQueryParseResult parsed) =>
        rawQuery is not null
        && TickerSearchTextNormalizer.NormalizeText(rawQuery).Trim().Length > 0
        && !parsed.IsSuccess;

    private void ScheduleAsyncQuickFilter(string? filterText, QuickFilterScope scope, TimeSpan debounceDelay)
    {
        if (Volatile.Read(ref _quickFilterDisposed) != 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(filterText))
        {
            CancelQuickFilterImmediate();
            return;
        }

        TickerSearchQueryParseResult parsed = TickerSearchTextNormalizer.ParseQuery(filterText);
        bool rejected = IsOverLimitFailure(filterText, parsed);
        long gen = Interlocked.Increment(ref _quickFilterGeneration);
        var nextCts = new CancellationTokenSource();
        CancellationToken ct = nextCts.Token;
        CancelAndDisposeQuickFilterCts(Interlocked.Exchange(ref _quickFilterCts, nextCts));

        if (Volatile.Read(ref _quickFilterDisposed) != 0)
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _quickFilterCts, null, nextCts), nextCts))
            {
                CancelAndDisposeQuickFilterCts(nextCts);
            }
            return;
        }

        TickerGroupNode? expectedNode = SelectedNode;
        if (!OwnsQuickFilter(gen, expectedNode, ct))
            return;

        PresentQuickFilter(debounceDelay > TimeSpan.Zero ? QuickFilterState.Debouncing : QuickFilterState.Searching,
            queryLimitExceeded: rejected);
        if (!OwnsQuickFilter(gen, expectedNode, ct))
            return;

        string trimmedQuery = filterText.Trim();
        string[] universeSnapshot = _allTickers.ToArray();
        string[] userSeriesSnapshot = _userSeriesSymbols.ToArray();
        Dictionary<string, string?> liveTagOverrides = CaptureQuickFilterLiveTagOverrides();

        Task task = RunQuickFilterAsync(
            gen,
            expectedNode,
            parsed,
            rejected,
            trimmedQuery,
            scope,
            debounceDelay,
            universeSnapshot,
            userSeriesSnapshot,
            liveTagOverrides,
            ct);
        if (OwnsQuickFilter(gen, expectedNode, ct))
            Volatile.Write(ref _activeQuickFilterTask, task);
    }

    private Dictionary<string, string?> CaptureQuickFilterLiveTagOverrides()
    {
        var overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in _viewModelCache.Values)
        {
            if (string.IsNullOrWhiteSpace(item.Symbol) || !item.HasAuthoritativeTag)
            {
                continue;
            }

            overrides[item.Symbol] = string.IsNullOrWhiteSpace(item.Tag) ? null : item.Tag;
        }

        foreach (var item in DisplayItems)
        {
            if (string.IsNullOrWhiteSpace(item.Symbol) || !item.HasAuthoritativeTag)
            {
                continue;
            }

            overrides[item.Symbol] = string.IsNullOrWhiteSpace(item.Tag) ? null : item.Tag;
        }

        return overrides;
    }

    private async Task RunQuickFilterAsync(
        long gen,
        TickerGroupNode? expectedNode,
        TickerSearchQueryParseResult parsed,
        bool rejected,
        string trimmedQuery,
        QuickFilterScope scope,
        TimeSpan debounceDelay,
        string[] universeSnapshot,
        string[] userSeriesSnapshot,
        Dictionary<string, string?> liveTagOverrides,
        CancellationToken ct)
    {
        HashSet<string> matches;
        try
        {
            if (debounceDelay > TimeSpan.Zero)
            {
                await Task.Delay(debounceDelay, _timeProvider, ct).ConfigureAwait(false);
            }
            if (!OwnsQuickFilter(gen, expectedNode, ct))
                return;

            if (debounceDelay > TimeSpan.Zero)
            {
                _dispatcherService.Post(static state =>
                {
                    if (state.Vm.OwnsQuickFilter(state.Gen, state.Node, state.Ct))
                        state.Vm.PresentQuickFilter(QuickFilterState.Searching);
                }, (Vm: this, Gen: gen, Node: expectedNode, Ct: ct));
            }

            matches = await Task.Run(
                () => EvaluateQuickFilterMatchesAsync(
                    parsed,
                    trimmedQuery,
                    scope,
                    universeSnapshot,
                    userSeriesSnapshot,
                    liveTagOverrides,
                    ct),
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The replacement, clear, or Dispose owns the next presentation.
            return;
        }
        catch (Exception ex)
        {
            if (OwnsQuickFilter(gen, expectedNode, ct))
            {
                _logger.LogWarning(ex, "Quick filter search failed.");
                PostQuickFilterCompletion(gen, expectedNode, ct, matches: null,
                    rejected ? QuickFilterOutcome.QueryRejected : QuickFilterOutcome.Failed);
            }
            return;
        }

        QuickFilterOutcome terminal = rejected ? QuickFilterOutcome.QueryRejected :
            parsed.IsSuccess ? QuickFilterOutcome.Matches : QuickFilterOutcome.None;
        PostQuickFilterCompletion(gen, expectedNode, ct, matches, terminal);
    }

    private void PostQuickFilterCompletion(long generation, TickerGroupNode? node, CancellationToken ct,
        HashSet<string>? matches, QuickFilterOutcome terminal)
    {
        if (!OwnsQuickFilter(generation, node, ct))
            return;

        _dispatcherService.Post(static state =>
        {
            var vm = state.Vm;
            if (!vm.OwnsQuickFilter(state.Generation, state.Node, state.Ct))
                return;

            var application = state.Matches is { } symbols
                ? new QuickFilterApplication(state.Generation, state.Node, state.Ct, symbols) : null;
            var outcome = state.Terminal;
            try
            {
                // Failed evaluation never replaces the previous symbol set or rebuilds its displayed rows.
                if (application is not null)
                    vm.ApplyFilterCore(admitted: null, quickFilter: application);
            }
            catch (Exception ex)
            {
                if (application?.Committed == true)
                {
                    // The collections and filter were committed, so a later observer error cannot truthfully
                    // be described as a failed search that retained the previous rows.
                    vm._logger.LogWarning(ex, "Quick filter results were applied, but a view notification failed.");
                }
                else
                {
                    if (outcome != QuickFilterOutcome.QueryRejected)
                        outcome = QuickFilterOutcome.Failed;
                    vm._logger.LogWarning(ex, "Quick filter results could not be applied.");
                }
            }
            finally
            {
                // Collection notifications may have handed ownership to a new request or Clear.
                if (vm.OwnsQuickFilter(state.Generation, state.Node, state.Ct))
                {
                    if (outcome == QuickFilterOutcome.Matches)
                    {
                        vm._acceptedQuickFilterGeneration = state.Generation;
                        vm._acceptedQuickFilterNode = state.Node;
                        outcome = vm.GetVisibleQuickFilterOutcome();
                    }
                    vm.PresentQuickFilter(QuickFilterState.Idle, outcome);
                }
            }
        }, (Vm: this, Generation: generation, Node: node, Ct: ct, Matches: matches, Terminal: terminal));
    }

    private void PresentQuickFilter(QuickFilterState state, QuickFilterOutcome outcome = QuickFilterOutcome.None,
        bool? queryLimitExceeded = null)
    {
        try
        {
            TickerTagFilter.SetSearchPresentation(state, outcome, queryLimitExceeded);
        }
        catch (Exception ex)
        {
            // The backing state was committed atomically before observers ran.
            _logger.LogWarning(ex, "A quick filter presentation notification failed.");
        }
    }

    private sealed class QuickFilterApplication(long generation, TickerGroupNode? node, CancellationToken ct, HashSet<string> symbols)
    {
        public long Generation { get; } = generation;
        public TickerGroupNode? Node { get; } = node;
        public CancellationToken Ct { get; } = ct;
        public HashSet<string> Symbols { get; } = symbols;
        public bool Committed { get; set; }
    }

    private async Task<HashSet<string>> EvaluateQuickFilterMatchesAsync(
        TickerSearchQueryParseResult parsed,
        string trimmedQuery,
        QuickFilterScope scope,
        string[] universeSnapshot,
        string[] userSeriesSnapshot,
        Dictionary<string, string?> liveTagOverrides,
        CancellationToken ct)
    {
        MetadataSearchSnapshot snapshot = await _snapshotProvider!.GetSnapshotAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        IReadOnlyDictionary<string, TickerSearchRecord> effectiveRecords = BuildEffectiveRecordsWithLiveTags(
            snapshot.RecordsBySymbol,
            liveTagOverrides);

        var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ImmutableArray<string> tokens = parsed.IsSuccess ? parsed.NormalizedTokens : ImmutableArray<string>.Empty;

        IReadOnlyList<string> searchUniverse = universeSnapshot.Length > 0
            ? universeSnapshot
            : effectiveRecords.Keys.ToArray();

        if (!tokens.IsDefaultOrEmpty && searchUniverse.Count > 0)
        {
            ImmutableArray<TickerSearchField> fields = scope == QuickFilterScope.Extended
                ? QuickFilterExtendedFields
                : QuickFilterBasicFields;
            var request = new TickerSearchRequest(
                NormalizedTokens: tokens,
                SearchFields: fields,
                MatchMode: TickerSearchMatchMode.All,
                SortBy: TickerSearchSortBy.Symbol);

            ImmutableArray<TickerSearchMatch> results = _searchEngine.Search(
                searchUniverse,
                effectiveRecords,
                request,
                notes: null,
                cancellationToken: ct);
            for (int i = 0; i < results.Length; i++)
            {
                matches.Add(results[i].Symbol);
            }

            if (scope == QuickFilterScope.Extended
                && snapshot.Diagnostics.LongTextMode == MetadataLongTextMode.CompactEvicted)
            {
                var remaining = new List<string>();
                for (int i = 0; i < searchUniverse.Count; i++)
                {
                    string sym = searchUniverse[i];
                    if (!matches.Contains(sym) && effectiveRecords.ContainsKey(sym))
                    {
                        remaining.Add(sym);
                    }
                }

                if (remaining.Count > 0)
                {
                    await _snapshotProvider.StreamLongTextChunksAsync(
                        remaining,
                        (chunk, chunkCt) =>
                        {
                            chunkCt.ThrowIfCancellationRequested();
                            var chunkRecords = new Dictionary<string, TickerSearchRecord>(chunk.Count, StringComparer.OrdinalIgnoreCase);
                            var chunkSymbols = new List<string>(chunk.Count);
                            foreach (var entry in chunk)
                            {
                                if (effectiveRecords.TryGetValue(entry.Key, out var baseRec))
                                {
                                    chunkSymbols.Add(entry.Key);
                                    chunkRecords[entry.Key] = baseRec with
                                    {
                                        LongBusinessSummary = entry.Value.LongBusinessSummary,
                                        Reminder = entry.Value.Reminder,
                                        NotesCache = entry.Value.NotesCache
                                    };
                                }
                            }

                            if (chunkSymbols.Count > 0)
                            {
                                var chunkResults = _searchEngine.Search(
                                    chunkSymbols,
                                    chunkRecords,
                                    request,
                                    notes: null,
                                    cancellationToken: chunkCt);
                                for (int i = 0; i < chunkResults.Length; i++)
                                {
                                    matches.Add(chunkResults[i].Symbol);
                                }
                            }

                            return Task.CompletedTask;
                        },
                        ct).ConfigureAwait(false);
                }
            }
        }

        // Preserve user time-series symbol matching
        for (int i = 0; i < userSeriesSnapshot.Length; i++)
        {
            string userSym = userSeriesSnapshot[i];
            if (userSym.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(userSym);
            }
        }

        return matches;
    }

    private static IReadOnlyDictionary<string, TickerSearchRecord> BuildEffectiveRecordsWithLiveTags(
        IReadOnlyDictionary<string, TickerSearchRecord> snapshotRecords,
        Dictionary<string, string?> liveTagOverrides)
    {
        if (liveTagOverrides.Count == 0)
        {
            return snapshotRecords;
        }

        var effective = new Dictionary<string, TickerSearchRecord>(snapshotRecords, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in liveTagOverrides)
        {
            if (effective.TryGetValue(entry.Key, out var existing))
            {
                effective[entry.Key] = existing with { Tag = entry.Value };
            }
            else if (!string.IsNullOrWhiteSpace(entry.Value))
            {
                effective[entry.Key] = new TickerSearchRecord(
                    CanonicalSymbol: entry.Key,
                    ShortName: null,
                    LongName: null,
                    Region: null,
                    Sector: null,
                    Industry: null,
                    Currency: null,
                    Tag: entry.Value,
                    MetadataLastUpdatedUtc: null,
                    HasBusinessSummary: false);
            }
        }

        return effective;
    }

    private static void CancelAndDisposeQuickFilterCts(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedFilterNotice))]
    private string _savedFilterNotice = string.Empty;

    public bool HasSavedFilterNotice => !string.IsNullOrEmpty(SavedFilterNotice);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedFilterMigrationWarning))]
    private string _savedFilterMigrationWarning = string.Empty;

    public bool HasSavedFilterMigrationWarning => !string.IsNullOrEmpty(SavedFilterMigrationWarning);

    private void ApplyFilter() => ApplyFilterCore(null);

    private void ApplyFilterCore(IReadOnlyDictionary<Guid, FilterSettings>? admitted, QuickFilterApplication? quickFilter = null)
    {
        var currentTicker = SelectedTicker;
        SavedFilterRefusal? refusal = null;
        if (SelectedNode is FilterNode active && admitted is null)
        {
            var captured = new Dictionary<Guid, FilterSettings>();
            refusal = AdmitDisplayedFilterChain(active, captured);
            admitted = captured;
        }
        SavedFilterNotice = refusal is null ? string.Empty : TickerSourceResolver.FormatSavedRefusal(refusal, key => LocalizationManager.Instance[key]);
        SavedFilterMigrationWarning = refusal is null && SelectedNode is FilterNode && admitted is not null
            ? FormatSavedFilterMigrationWarning(admitted)
            : string.Empty;
        if (SelectedNode is not FilterNode || refusal is not null)
        {
            _filterRowLoadCts?.Cancel();
            FilterRowLoad = Task.CompletedTask;
        }

        _tickerSortBuffer.Clear();

        if (SelectedNode is WatchlistNode watchlistNode)
        {
            var items = watchlistNode.Profile.Items;
            for (int i = 0; i < items.Count; i++)
            {
                _tickerSortBuffer.Add(items[i].Ticker);
            }
        }
        else if (SelectedNode is PortfolioNode portfolioNode)
        {
            var items = portfolioNode.Profile.Items;
            for (int i = 0; i < items.Count; i++)
            {
                _tickerSortBuffer.Add(items[i].Ticker);
            }
        }
        else if (SelectedNode is AllTickersNode || SelectedNode == null || SelectedNode.Id == AllTickersId)
        {
            for (int i = 0; i < _allTickers.Count; i++)
            {
                _tickerSortBuffer.Add(_allTickers[i]);
            }
        }
        else if (refusal is null && SelectedNode is FilterNode filterNode)
        {
            var tickers = GetTickersForNode(filterNode, admitted!);
            foreach (var ticker in tickers)
            {
                _tickerSortBuffer.Add(ticker);
            }
        }
        else if (SelectedNode is CategoryNode categoryNode)
        {
            var tickers = GetTickersForNode(categoryNode);
            foreach (var ticker in tickers)
            {
                _tickerSortBuffer.Add(ticker);
            }
        }
        else if (SelectedNode is CustomCategoryNode customCategoryNode)
        {
            var tickers = GetTickersForNode(customCategoryNode);
            foreach (var ticker in tickers)
            {
                _tickerSortBuffer.Add(ticker);
            }
        }
        else if (SelectedNode is TickerListFolderNode listFolderNode)
        {
            var tickers = GetTickersForNode(listFolderNode);
            foreach (var ticker in tickers)
            {
                _tickerSortBuffer.Add(ticker);
            }
        }
        else if (SelectedNode is UserSeriesNode)
        {
            for (int i = 0; i < _userSeriesSymbols.Count; i++)
            {
                _tickerSortBuffer.Add(_userSeriesSymbols[i]);
            }
        }
        else if (SelectedNode is UserSeriesListNode userSeriesListNode)
        {
            var items = userSeriesListNode.Profile.Items;
            for (int i = 0; i < items.Count; i++)
            {
                _tickerSortBuffer.Add(items[i].Ticker);
            }
        }
        // else: _tickerSortBuffer remains empty (action node)

        // Snapshot pre-secondary-filter universe so RS Rating percentile ranks stay invariant across tag/template filtering.
        var rsUniverseSymbols = _tickerSortBuffer.ToList();

        ApplySecondaryFilters(quickFilter?.Symbols ?? _tickerTagFilterSymbols);

        _logger.LogDebug("Applying filter for node: {NodeName} (Total all tickers: {AllCount})",
            SelectedNode?.DisplayName ?? "null", _allTickers.Count);

        _tickerSortBuffer.Sort(StringComparer.OrdinalIgnoreCase);
        string[]? projectedTickers = null;
        List<WatchlistItemViewModel>? projectedRows = null;
        if (quickFilter is null)
        {
            AvailableTickers.ReplaceRange(_tickerSortBuffer);
        }
        else
        {
            // Resolve all rows before changing either observable collection or replacing the accepted symbols.
            projectedTickers = _tickerSortBuffer.ToArray();
            projectedRows = projectedTickers.Select(GetOrCreateViewModelCacheItem).ToList();
        }

        if (!IsSameRsUniverse(_lastRsUniverseSymbols, rsUniverseSymbols))
        {
            _lastRsUniverseSet = new HashSet<string>(rsUniverseSymbols, StringComparer.OrdinalIgnoreCase);
            _lastRsUniverseSymbols = rsUniverseSymbols;
            _rsRatingsSettledForCurrentUniverse = false;
            foreach (var cachedItem in _viewModelCache.Values)
            {
                cachedItem.RsRating = null;
            }
        }

        if (quickFilter is null)
        {
            // Keep the existing refresh path for all callers other than a new quick-filter result.
            DisplayItems.BeginBulkUpdate();
            try
            {
                DisplayItems.Clear();
                foreach (var ticker in AvailableTickers)
                {
                    DisplayItems.Add(GetOrCreateViewModelCacheItem(ticker));
                }
            }
            finally
            {
                DisplayItems.EndBulkUpdate();
            }
        }
        else
        {
            if (!OwnsQuickFilter(quickFilter.Generation, quickFilter.Node, quickFilter.Ct))
                return;
            CommitQuickFilterProjection(quickFilter, projectedTickers!, projectedRows!);
            if (!OwnsQuickFilter(quickFilter.Generation, quickFilter.Node, quickFilter.Ct))
                return;
        }

        // Restore selection if symbol still exists
        if (!string.IsNullOrEmpty(currentTicker))
        {
            SelectedItem = DisplayItems.FirstOrDefault(i => i.Symbol == currentTicker);
        }

        // Cache Management (Rule #21/Memory Safety): Prune cache if it exceeds threshold
        if (_viewModelCache.Count > 5000)
        {
            var currentTickers = new HashSet<string>(AvailableTickers, StringComparer.OrdinalIgnoreCase);
            var toRemove = new List<string>();
            foreach (var kvp in _viewModelCache)
            {
                if (!currentTickers.Contains(kvp.Key))
                {
                    toRemove.Add(kvp.Key);
                }
            }

            _logger.LogInformation("Pruning Ticker ViewModel Cache. Removing {Count} items.", toRemove.Count);
            foreach (var key in toRemove)
            {
                if (_viewModelCache.TryGetValue(key, out var item))
                {
                    item.PropertyChanged -= OnItemPropertyChanged;
                }
                _viewModelCache.Remove(key);
            }
        }

        OnPropertyChanged(nameof(DisplayItems));
        // A later secondary filter or saved-filter row hydration can change the visible projection only for the current accepted search.
        if (Volatile.Read(ref _quickFilterDisposed) == 0 &&
            ((_snapshotProvider is null && _tickerTagFilterSymbols is not null) ||
             (TickerTagFilter.Outcome is QuickFilterOutcome.Matches or QuickFilterOutcome.NoMatches
              && _acceptedQuickFilterGeneration == Volatile.Read(ref _quickFilterGeneration)
              && ReferenceEquals(SelectedNode, _acceptedQuickFilterNode))))
            TickerTagFilter.SetSearchPresentation(QuickFilterState.Idle, GetVisibleQuickFilterOutcome());
        if (refusal is null) StartHydration(DisplayItems.ToList(), rsUniverseSymbols);
        else _hydrationCts?.Cancel();
        OnPropertyChanged(nameof(SelectAll));

        if (BacktestTemplateSelector?.SelectedEntry is { } activeTemplate &&
            !BacktestTemplateSelector.IsDefaultEntry(activeTemplate))
        {
            RunBacktestForTemplate(activeTemplate);
        }
        else
        {
            foreach (var item in DisplayItems)
            {
                item.ClearMetricValues();
            }
        }

        if (refusal is null) PublishActiveTickerGroup();

        // Last: when the rows are already in memory the load completes at once and applies the filter again.
        if (refusal is null && SelectedNode is FilterNode shownFilter)
            FilterRowLoad = RefilterWhenRowsAreLoadedAsync(shownFilter, admitted!);
    }

    private void CommitQuickFilterProjection(QuickFilterApplication application, string[] tickers,
        List<WatchlistItemViewModel> rows)
    {
        var previousTickers = AvailableTickers.ToArray();
        var previousRows = DisplayItems.ToArray();
        AvailableTickers.BeginBulkUpdate();
        DisplayItems.BeginBulkUpdate();
        try
        {
            try
            {
                AvailableTickers.ReplaceRange(tickers);
                DisplayItems.ReplaceRange(rows);
                _tickerTagFilterSymbols = application.Symbols;
                application.Committed = true;
            }
            catch
            {
                // Both collections are still silent. Never roll them back after releasing the first notification.
                AvailableTickers.ReplaceRange(previousTickers);
                DisplayItems.ReplaceRange(previousRows);
                throw;
            }
        }
        finally
        {
            try { FinishQuickFilterBulkUpdate(AvailableTickers, application.Committed); }
            finally { FinishQuickFilterBulkUpdate(DisplayItems, application.Committed); }
        }
    }

    private void FinishQuickFilterBulkUpdate<T>(BulkObservableCollection<T> collection, bool committed)
    {
        try { collection.EndBulkUpdate(); }
        catch (Exception ex) when (committed)
        {
            _logger.LogWarning(ex, "Quick filter results were applied, but a collection observer failed.");
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetTickersForNode(TickerGroupNode? node) => GetTickersForNodeCore(node, null);

    public IReadOnlyList<string> GetTickersForNode(TickerGroupNode? node, IReadOnlyDictionary<Guid, FilterSettings> admitted)
        => GetTickersForNodeCore(node, admitted);

    private IReadOnlyList<string> GetTickersForNodeCore(TickerGroupNode? node, IReadOnlyDictionary<Guid, FilterSettings>? admitted)
    {
        if (node == null) return Array.Empty<string>();

        if (node is WatchlistNode watchlistNode)
        {
            return watchlistNode.Profile.Items.Select(x => x.Ticker).ToList();
        }
        if (node is PortfolioNode portfolioNode)
        {
            return portfolioNode.Profile.Items.Select(x => x.Ticker).ToList();
        }
        if (node is AllTickersNode || node.Id == AllTickersId)
        {
            return _allTickers;
        }
        if (node is UserSeriesNode)
        {
            return _userSeriesSymbols;
        }
        if (node is UserSeriesListNode userSeriesListNode)
        {
            return userSeriesListNode.Profile.Items.Select(x => x.Ticker).ToList();
        }
        if (node is FilterNode filterNode)
        {
            var parentNode = FindParentNode(Groups, filterNode);
            var parentTickers = GetTickersForNodeCore(parentNode, admitted);
            var settings = admitted is null ? filterNode.Settings : admitted[filterNode.Id];
            return ApplyFilterSettings(parentTickers, settings).ToList();
        }
        if (node is CategoryNode categoryNode && categoryNode.Children != null)
        {
            // Union of direct Watchlist/Portfolio children's tickers, de-duplicated by Symbol.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var child in categoryNode.Children)
            {
                IReadOnlyList<StockAnalyzer.Core.Models.Watchlist.WatchlistItem>? items = child switch
                {
                    WatchlistNode wl => wl.Profile.Items,
                    PortfolioNode pf => pf.Profile.Items,
                    _ => null
                };

                if (items == null) continue;

                for (int i = 0; i < items.Count; i++)
                {
                    if (seen.Add(items[i].Ticker))
                    {
                        result.Add(items[i].Ticker);
                    }
                }
            }
            return result;
        }
        if (node is TickerListFolderNode listFolderNode)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var ticker in listFolderNode.Settings.ChildTickers)
            {
                if (seen.Add(ticker))
                {
                    result.Add(ticker);
                }
            }
            return result;
        }
        if (node is CustomCategoryNode customCategoryNode && customCategoryNode.Children != null)
        {
            // A parent category is a pure container: union of its list folders' resolved tickers,
            // de-duplicated - mirrors the CategoryNode branch above exactly. Only TickerListFolderNode
            // children are aggregated here: a FilterNode can also be a direct child (added via this
            // node's own "Add Filter"), and recursing into it would call GetTickersForNode(filterNode)
            // -> FindParentNode resolves back to this same customCategoryNode ->
            // GetTickersForNode(customCategoryNode) again, an infinite mutual recursion
            // (StackOverflowException). A FilterNode's own members are resolved separately, only when
            // that FilterNode itself is selected.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var child in customCategoryNode.Children)
            {
                if (child is not TickerListFolderNode) continue;

                foreach (var ticker in GetTickersForNode(child))
                {
                    if (seen.Add(ticker))
                    {
                        result.Add(ticker);
                    }
                }
            }
            return result;
        }

        return Array.Empty<string>();
    }

    private TickerGroupNode? FindParentNode(IEnumerable<TickerGroupNode> nodes, TickerGroupNode targetNode)
    {
        foreach (var node in nodes)
        {
            if (node.Children != null)
            {
                if (node.Children.Contains(targetNode))
                {
                    return node;
                }
                var parent = FindParentNode(node.Children, targetNode);
                if (parent != null)
                {
                    return parent;
                }
            }
        }
        return null;
    }

    private IEnumerable<string> ApplyFilterSettings(IEnumerable<string> tickers, StockAnalyzer.Core.Models.Settings.FilterSettings settings)
    {
        if (settings.Rules == null || settings.Rules.Count == 0)
        {
            return tickers;
        }

        bool readsBars = TickerFilterEvaluator.NeedsCandles(settings.Rules);
        var result = new List<string>();
        foreach (var ticker in tickers)
        {
            var item = GetOrCreateViewModelCacheItem(ticker);

            EnsureMetadataLoaded(item);

            // Before its bars are read, the zeros of a row would answer as "empty"; it joins when LoadFilterRowsAsync has read them.
            if (readsBars && !item.AreBarsRead) continue;

            if (_filterEngine.EvaluateSettings(item, settings))
            {
                result.Add(ticker);
            }
        }
        return result;
    }

    /// <inheritdoc/>
    public Task<bool> LoadFilterRowsAsync(TickerGroupNode? node, CancellationToken cancellationToken = default)
    {
        if (node is not FilterNode filterNode) return Task.FromResult(false);
        var admitted = new Dictionary<Guid, FilterSettings>();
        return AdmitDisplayedFilterChain(filterNode, admitted) is null
            ? LoadFilterRowsAsync(node, admitted, cancellationToken) : Task.FromResult(false);
    }

    private SavedFilterRefusal? AdmitDisplayedFilterChain(FilterNode node, Dictionary<Guid, FilterSettings> admitted)
    {
        for (FilterNode? filter = node; filter is not null; filter = FindParentNode(Groups, filter) as FilterNode)
        {
            var result = FilterRuleValidator.AdmitSaved(filter.Id, filter.Settings.Name, filter.Settings.Rules);
            if (result.Refusal is { } refusal) return refusal;
            admitted.Add(filter.Id, result.Snapshot!);
        }
        return null;
    }

    private static string FormatSavedFilterMigrationWarning(IReadOnlyDictionary<Guid, FilterSettings> admitted)
    {
        var messages = new List<string>();
        string template = LocalizationManager.Instance["SavedFilter_MissingValueMigrationWarning"];
        foreach (FilterSettings settings in admitted.Values)
        {
            foreach (FilterRuleMissingMigrationWarning warning in FilterRuleValidator.FindMissingValueAffectedRules(settings.Rules))
            {
                messages.Add(string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    template,
                    settings.Name,
                    warning.RuleIndex,
                    warning.Field,
                    warning.Operator));
            }
        }

        return messages.Count == 0 ? string.Empty : string.Join(Environment.NewLine, messages);
    }

    public async Task<bool> LoadFilterRowsAsync(TickerGroupNode? node, IReadOnlyDictionary<Guid, FilterSettings> admitted,
        CancellationToken cancellationToken = default)
    {
        if (node is not FilterNode filterNode) return false;
        cancellationToken.ThrowIfCancellationRequested();
        // A filter under a filter reads the rows its parent let through, so the parent is loaded first.
        var parentNode = FindParentNode(Groups, filterNode);
        bool loaded = await LoadFilterRowsAsync(parentNode, admitted, cancellationToken);
        if (!TickerFilterEvaluator.NeedsCandles(admitted[filterNode.Id].Rules)) return loaded;

        var unread = GetTickersForNode(parentNode, admitted).Select(GetOrCreateViewModelCacheItem).Where(static item => !item.AreBarsRead).ToList();
        if (unread.Count == 0) return loaded;

        foreach (var item in unread)
        {
            // A failed or cancelled row (for example of a sync) cannot go straight back to loading.
            _dispatcherService.Post(static row =>
            {
                if (row.Status is LoadStatus.Failed or LoadStatus.Canceled) row.ResetToPending();
            }, item);
            // Off the UI thread, like StartHydration: reading the stored bars can block.
            await Task.Run(() => HydrateItemAsync(item, cancellationToken), cancellationToken);
        }

        // HydrateItemAsync posts the values to the UI thread; wait until they have been applied.
        await _dispatcherService.PostAsync(static _ => Task.CompletedTask, this);
        return true;
    }

    /// <summary>The row load started by the last applied filter (internal so that tests can await it).</summary>
    internal Task FilterRowLoad { get; private set; } = Task.CompletedTask;

    private async Task RefilterWhenRowsAreLoadedAsync(FilterNode node, IReadOnlyDictionary<Guid, FilterSettings> admitted)
    {
        _filterRowLoadCts?.Cancel();
        _filterRowLoadCts?.Dispose();
        _filterRowLoadCts = new CancellationTokenSource();
        var ct = _filterRowLoadCts.Token;

        try
        {
            if (!await LoadFilterRowsAsync(node, admitted, ct) || ct.IsCancellationRequested) return;

            _dispatcherService.Post(static state =>
            {
                if (!state.vm._isDisposed && !state.ct.IsCancellationRequested && ReferenceEquals(state.vm.SelectedNode, state.node))
                    state.vm.ApplyFilterCore(state.admitted);
            }, (vm: this, node, admitted, ct));
        }
        catch (OperationCanceledException)
        {
            // Another filter was applied meanwhile, or the view model was disposed.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load the rows of filter {Filter}", node.DisplayName);
        }
    }

    private void EnsureMetadataLoaded(WatchlistItemViewModel item)
    {
        if (item.IsMetadataLoaded) return;

        try
        {
            var metaTask = _marketDataProvider.GetMetadataAsync(item.Symbol);
            if (metaTask.IsCompletedSuccessfully)
            {
                item.IsMetadataLoaded = true;
                ApplyMetadataToItem(item, metaTask.Result);
            }
            else
            {
                // Non-blocking background fetch to prevent UI thread deadlock with DuckDB operations
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var meta = await metaTask;
                        _dispatcherService.Post(static state =>
                        {
                            state.item.IsMetadataLoaded = true;
                            state.vm.ApplyMetadataToItem(state.item, state.meta);
                        }, (vm: this, item, meta));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to load metadata asynchronously for {Symbol}", item.Symbol);
                    }
                });
            }
        }
        catch (System.Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initiate metadata load for {Symbol} during filtering", item.Symbol);
        }
    }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WatchlistItemViewModel.IsChecked))
        {
            OnPropertyChanged(nameof(SelectAll));
            PublishActiveTickerGroup();
        }
        else if (e.PropertyName == nameof(WatchlistItemViewModel.Tag) && sender is WatchlistItemViewModel item)
        {
            _ = SaveItemTagAsync(item);
        }
    }

    private void PublishActiveTickerGroup()
    {
        var checkedItems = DisplayItems.Where(x => x.IsChecked).Select(x => x.Symbol).ToList();
        string groupName = SelectedNode?.DisplayName ?? "All Tickers";
        if (checkedItems.Count > 0)
        {
            _messenger.Send(new ActiveTickerGroupChangedMessage(groupName, checkedItems, true));
        }
        else
        {
            var all = AvailableTickers.ToList();
            _messenger.Send(new ActiveTickerGroupChangedMessage(groupName, all, false));
        }
    }

    private async Task SaveItemTagAsync(WatchlistItemViewModel item)
    {
        try
        {
            var meta = await _marketDataProvider.GetMetadataAsync(item.Symbol);
            var updatedMeta = meta with { Tag = item.Tag };
            await _marketDataProvider.SaveMetadataAsync(item.Symbol, updatedMeta);
            _logger.LogInformation("Saved user-defined tag for {Symbol} successfully.", item.Symbol);
            _ = RefreshExistingTagsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save user-defined tag for {Symbol}", item.Symbol);
        }
    }

    public async Task RefreshExistingTagsAsync()
    {
        try
        {
            List<string> uniqueTags;
            Dictionary<string, List<string>> tickerTags;

            if (_snapshotProvider is not null)
            {
                var liveOverrides = new List<(string Symbol, string? Tag)>();
                foreach (var item in DisplayItems)
                {
                    if (item.HasAuthoritativeTag)
                    {
                        liveOverrides.Add((item.Symbol, item.Tag));
                    }
                }

                var userSeries = _userSeriesSymbols.ToList();
                MetadataSearchSnapshot snapshot = await _snapshotProvider.GetSnapshotAsync().ConfigureAwait(false);

                var perTicker = new Dictionary<string, List<string>>(snapshot.SymbolToTags.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in snapshot.SymbolToTags)
                {
                    perTicker[kvp.Key] = new List<string>(kvp.Value);
                }

                foreach (var userSymbol in userSeries)
                {
                    var meta = await _marketDataProvider.GetMetadataAsync(userSymbol).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(meta.Tag))
                    {
                        var tickerTagList = ParseUniqueTags(meta.Tag);
                        if (tickerTagList.Count > 0)
                        {
                            perTicker[userSymbol] = tickerTagList;
                        }
                    }
                }

                foreach (var (symbol, rawTag) in liveOverrides)
                {
                    if (string.IsNullOrWhiteSpace(rawTag))
                    {
                        perTicker.Remove(symbol);
                        continue;
                    }

                    var tickerTagList = ParseUniqueTags(rawTag);
                    if (tickerTagList.Count > 0)
                    {
                        perTicker[symbol] = tickerTagList;
                    }
                    else
                    {
                        perTicker.Remove(symbol);
                    }
                }

                var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (snapshot.SymbolToTags.Count == 0 && liveOverrides.Count == 0 && userSeries.Count == 0)
                {
                    foreach (var t in snapshot.RegisteredTags) tags.Add(t);
                }
                else
                {
                    foreach (var list in perTicker.Values)
                    {
                        foreach (var t in list) tags.Add(t);
                    }
                }

                uniqueTags = tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
                tickerTags = perTicker;
            }
            else
            {
                var tickers = _allTickers.Concat(_userSeriesSymbols).ToList();
                (uniqueTags, tickerTags) = await Task.Run(async () =>
                {
                    var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var perTicker = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ticker in tickers)
                    {
                        var meta = await _marketDataProvider.GetMetadataAsync(ticker);
                        if (!string.IsNullOrEmpty(meta.Tag))
                        {
                            var tickerTagList = ParseUniqueTags(meta.Tag);
                            if (tickerTagList.Count > 0)
                            {
                                perTicker[ticker] = tickerTagList;
                                foreach (var t in tickerTagList) tags.Add(t);
                            }
                        }
                    }
                    return (tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(), perTicker);
                });
            }

            _dispatcherService.Post(static state =>
            {
                var (vm, tagsList, tickerTagsMap) = state;
                vm.ExistingTags.Clear();
                foreach (var tag in tagsList)
                {
                    vm.ExistingTags.Add(tag);
                }

                vm._tickerTags.Clear();
                foreach (var kvp in tickerTagsMap)
                {
                    vm._tickerTags[kvp.Key] = kvp.Value;
                }

                vm.TickerTagFilter.RebuildAvailableSuggestions();
            }, (this, uniqueTags, tickerTags));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to refresh existing tags.");
        }
    }

    private static List<string> ParseUniqueTags(string rawTag)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ReadOnlySpan<char> token in new TagTokenEnumerator(rawTag.AsSpan()))
        {
            string trimmed = token.ToString();
            if (seen.Add(trimmed))
            {
                list.Add(trimmed);
            }
        }
        return list;
    }

    private async Task ExecuteBulkAddTagsAsync(List<WatchlistItemViewModel> selectedItems, string tags)
    {
        var inputTags = ParseUniqueTags(tags);

        if (inputTags.Count == 0) return;

        StatusMessage = "Adding tags in bulk...";
        IsSyncing = true;

        try
        {
            foreach (var item in selectedItems)
            {
                var meta = await _marketDataProvider.GetMetadataAsync(item.Symbol);
                var existingList = !string.IsNullOrEmpty(meta.Tag)
                    ? ParseUniqueTags(meta.Tag)
                    : new List<string>();

                bool modified = false;
                foreach (var tag in inputTags)
                {
                    if (!existingList.Contains(tag, StringComparer.OrdinalIgnoreCase))
                    {
                        existingList.Add(tag);
                        modified = true;
                    }
                }

                if (modified)
                {
                    var newTagStr = string.Join(", ", existingList);
                    var updatedMeta = meta with { Tag = newTagStr };
                    await _marketDataProvider.SaveMetadataAsync(item.Symbol, updatedMeta);
                    _dispatcherService.Post(static state =>
                    {
                        state.item.Tag = state.newTagStr;
                    }, (item, newTagStr));
                }
            }

            _logger.LogInformation("Successfully added tags to {Count} tickers.", selectedItems.Count);
            await RefreshExistingTagsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed bulk add tags");
        }
        finally
        {
            IsSyncing = false;
            StatusMessage = string.Empty;
        }
    }

    private async Task ExecuteBulkDeleteTagsAsync(List<WatchlistItemViewModel> selectedItems, string tags)
    {
        var inputTags = ParseUniqueTags(tags);

        if (inputTags.Count == 0) return;

        StatusMessage = "Deleting tags in bulk...";
        IsSyncing = true;

        try
        {
            foreach (var item in selectedItems)
            {
                var meta = await _marketDataProvider.GetMetadataAsync(item.Symbol);
                if (string.IsNullOrEmpty(meta.Tag)) continue;

                var existingList = ParseUniqueTags(meta.Tag);

                bool modified = false;
                foreach (var tag in inputTags)
                {
                    var found = existingList.FirstOrDefault(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase));
                    if (found != null)
                    {
                        existingList.Remove(found);
                        modified = true;
                    }
                }

                if (modified)
                {
                    var newTagStr = existingList.Count > 0 ? string.Join(", ", existingList) : null;
                    var updatedMeta = meta with { Tag = newTagStr };
                    await _marketDataProvider.SaveMetadataAsync(item.Symbol, updatedMeta);
                    _dispatcherService.Post(static state =>
                    {
                        state.item.Tag = state.newTagStr;
                    }, (item, newTagStr));
                }
            }

            _logger.LogInformation("Successfully deleted tags from {Count} tickers.", selectedItems.Count);
            await RefreshExistingTagsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed bulk delete tags");
        }
        finally
        {
            IsSyncing = false;
            StatusMessage = string.Empty;
        }
    }

    [RelayCommand]
    private async Task ShowAddRemoveTagsDialog()
    {
        var tagsList = ExistingTags.ToList();
        var result = await _dialogService.ShowBulkTagEditDialogAsync(tagsList);

        if (result == null || string.IsNullOrWhiteSpace(result.Tags)) return;

        var selectedItems = DisplayItems.Where(x => x.IsChecked).ToList();
        if (selectedItems.Count == 0 && SelectedItem != null)
        {
            selectedItems = new List<WatchlistItemViewModel> { SelectedItem };
        }

        if (selectedItems.Count == 0) return;

        if (result.Action == StockAnalyzer.Avalonia.Models.BulkTagEditAction.Add)
        {
            await ExecuteBulkAddTagsAsync(selectedItems, result.Tags);
        }
        else if (result.Action == StockAnalyzer.Avalonia.Models.BulkTagEditAction.Delete)
        {
            await ExecuteBulkDeleteTagsAsync(selectedItems, result.Tags);
        }
    }

    [RelayCommand]
    private async Task ShowEditTickerNotesDialog()
    {
        var targetItem = SelectedItem ?? DisplayItems.FirstOrDefault(x => x.IsChecked);
        if (targetItem == null) return;

        await ShowEditTickerNotesDialogForItemAsync(targetItem);
    }

    /// <summary>Settings &gt; Notes "Read More Threshold" changed: every cached row re-derives its Notes
    /// cell/popup text (dispatcher hop: the message may originate from any thread).</summary>
    public void Receive(NotesReadMoreThresholdChangedMessage message)
    {
        _dispatcherService.Post(static viewModel =>
        {
            if (viewModel._isDisposed) return;
            foreach (var item in viewModel._viewModelCache.Values)
            {
                item.RaiseNotesDisplayChanged();
            }
        }, this);
    }

    /// <summary>
    /// Handles the Reminder cell's "+" button (<see cref="OpenReminderDialogRequestedMessage"/>),
    /// opening the dialog for the specific row that was clicked rather than whatever row happens to
    /// be <see cref="SelectedItem"/>. Sent from the View layer (a cell control) instead of that
    /// control resolving IDialogService itself, keeping DI resolution inside the ViewModel.
    /// </summary>
    public void Receive(OpenReminderDialogRequestedMessage message)
    {
        if (string.IsNullOrEmpty(message.Ticker)) return;
        var targetItem = DisplayItems.FirstOrDefault(i => i.Symbol == message.Ticker);
        if (targetItem == null) return;

        _ = ShowEditTickerNotesDialogForItemAsync(targetItem);
    }

    private async Task ShowEditTickerNotesDialogForItemAsync(WatchlistItemViewModel targetItem)
    {
        var symbol = targetItem.Symbol;
        await _dialogService.ShowEditTickerNotesDialogAsync(
            symbol,
            targetItem.Long,
            targetItem.ExitLong,
            targetItem.StopLossLong,
            targetItem.Short,
            targetItem.ExitShort,
            targetItem.StopLossShort,
            targetItem.Reminder,
            // The Dashboard persists its values itself, under the ticker it shows (which may differ from this row's after a
            // symbol change or Sync): the row only re-reads its own ticker.
            targetItem.ReloadStrategyMetadata);
    }

    [RelayCommand(CanExecute = nameof(CanSync))]
    public async Task SyncSingleTickerMetadataAsync(string symbol)
    {
        if (string.IsNullOrEmpty(symbol)) return;

        var item = DisplayItems.FirstOrDefault(i => i.Symbol == symbol);
        if (item == null) return;

        IsSyncing = true;

        await _syncSemaphore.WaitAsync();
        try
        {
            _dispatcherService.Post(static i => i.MarkLoading(), item);
            var meta = await _marketDataProvider.FetchMetadataFromPythonAsync(symbol);

            // Note: Closure here is acceptable for complex multi-parameter updates 
            // but we use the stateful Post where possible.
            _dispatcherService.Post(static state =>
            {
                var (vm, s, m, i) = state;
                vm.ApplyMetadataToItem(s, m);
                i.MarkSuccess();
            }, (this, symbol, meta, item));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to sync single ticker metadata for {Symbol}", symbol);
            _dispatcherService.Post(static state => state.Item.MarkFailed("SYNC_ERROR", state.Ex.Message), (Item: item, Ex: ex));
        }

        finally
        {
            _syncSemaphore.Release();
            IsSyncing = false;
        }
    }

    public void RestoreSelection(string symbol)
    {
        var target = DisplayItems.FirstOrDefault(i => i.Symbol == symbol);
        if (target != null)
        {
            SelectedItem = target;
        }
    }

    private bool CanSync(string symbol) => !IsSyncing && !string.IsNullOrEmpty(symbol);

    private void StartHydration(IReadOnlyList<WatchlistItemViewModel> items, IReadOnlyList<string>? universeSymbols = null)
    {
        _hydrationCts?.Cancel();
        _hydrationCts = new CancellationTokenSource();
        var ct = _hydrationCts.Token;

        _ = Task.Run(async () =>
        {
            IsHydrating = true;
            try
            {
                // Note: We create a local copy of the list references ONLY ONCE for the background task
                // to avoid collection modification issues, but we do it manually.
                var itemsToHydrate = new WatchlistItemViewModel[items.Count];
                for (int i = 0; i < items.Count; i++) itemsToHydrate[i] = items[i];

                foreach (var item in itemsToHydrate)
                {
                    if (ct.IsCancellationRequested) break;
                    await HydrateItemAsync(item, ct);
                }

                if (!ct.IsCancellationRequested)
                {
                    var rsUniverse = universeSymbols ?? itemsToHydrate.Select(static x => x.Symbol).ToList();
                    await PopulateRsRatingsForItemsAsync(itemsToHydrate, rsUniverse, applyOnDispatcher: true, ct);
                }
            }
            catch (OperationCanceledException) { /* Handled */ }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Background hydration failed");
            }
            finally
            {
                IsHydrating = false;
            }
        }, ct);
    }

    private async Task<IReadOnlyDictionary<string, int>> ComputeRsRatingsAsync(
        IReadOnlyList<string> universeSymbols,
        CancellationToken ct)
    {
        if (_rsRatingClosesProvider == null || universeSymbols.Count == 0)
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var closes = await _rsRatingClosesProvider.GetRsRatingClosesAsync(universeSymbols, ct);
            return RsRatingCalculator.Calculate(closes);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to compute RS Rating batch for {UniverseCount} symbols", universeSymbols.Count);
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The data of <paramref name="symbol"/> changed on disk (a sync, or any other <see cref="TickerDataRefreshedMessage"/> sender). When the symbol belongs to the
    /// RS Rating universe, the ratings are recomputed once after <c>MarketDataSettings.RsRatingRefreshDebounceMilliseconds</c> without a further message, so a
    /// bulk sync costs one query. The old values stay on screen until the new ones arrive. Whether the closes really changed is not tested: the Tickers-tab
    /// sync updates the row before it sends the message, so the receiver could not see a change, and a notes edit (which sends the same message) only costs one query.
    /// </summary>
    private void ScheduleRsRatingRefreshFor(string symbol)
    {
        if (_rsRatingClosesProvider == null || _isDisposed) return;

        var universeSet = _lastRsUniverseSet;
        if (universeSet == null || !universeSet.Contains(symbol)) return;

        _rsRatingsSettledForCurrentUniverse = false;

        int generation = Interlocked.Increment(ref _rsRatingRefreshGeneration);
        var cts = new CancellationTokenSource();
        CancelAndDispose(Interlocked.Exchange(ref _rsRatingRefreshCts, cts));
        _ = RefreshRsRatingsAsync(cts, generation);
    }

    /// <summary>
    /// One refresh run: the pause, the snapshot on the UI thread, the recomputation. A newer message (or Dispose) takes <paramref name="cts"/> out of
    /// <see cref="_rsRatingRefreshCts"/>, cancels and disposes it; a run that is still the newest when it ends takes it out itself and disposes it. The result of
    /// a run is applied only while <paramref name="generation"/> is the newest request, so a result that reaches the UI thread after a newer message is dropped.
    /// </summary>
    private async Task RefreshRsRatingsAsync(CancellationTokenSource cts, int generation)
    {
        try
        {
            CancellationToken ct = cts.Token;
            await Task.Delay(TimeSpan.FromMilliseconds(_rsRatingRefreshDebounceMilliseconds), _timeProvider, ct).ConfigureAwait(false);

            var snapshot = new RsRatingRefreshSnapshot();
            await _dispatcherService.PostAsync(
                static state => { state.vm.CaptureRsRatingSnapshot(state.snapshot); return Task.CompletedTask; },
                (vm: this, snapshot)).ConfigureAwait(false);

            if (ct.IsCancellationRequested || snapshot.Universe == null) return;
            await PopulateRsRatingsForItemsAsync(
                snapshot.Items,
                snapshot.Universe,
                applyOnDispatcher: true,
                ct,
                isCurrent: () => generation == Volatile.Read(ref _rsRatingRefreshGeneration)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A newer message restarted the wait, or the view model was disposed.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RS Rating refresh failed.");
        }
        finally
        {
            // Only the run that is still the newest owns its source; otherwise the message that replaced it is cancelling and disposing it.
            if (ReferenceEquals(Interlocked.CompareExchange(ref _rsRatingRefreshCts, null, cts), cts))
            {
                cts.Dispose();
            }
        }
    }

    /// <summary>Runs on the UI thread: the cached rows of the current RS universe (the rows are owned by the UI thread).</summary>
    private void CaptureRsRatingSnapshot(RsRatingRefreshSnapshot snapshot)
    {
        var universe = _lastRsUniverseSymbols;
        if (_isDisposed || universe == null || universe.Count == 0) return;

        var universeSet = new HashSet<string>(universe, StringComparer.OrdinalIgnoreCase);
        snapshot.Items = _viewModelCache.Values.Where(i => universeSet.Contains(i.Symbol)).ToList();
        snapshot.Universe = universe;
    }

    private sealed class RsRatingRefreshSnapshot
    {
        public IReadOnlyList<WatchlistItemViewModel> Items { get; set; } = Array.Empty<WatchlistItemViewModel>();
        public IReadOnlyList<string>? Universe { get; set; }
    }

    /// <summary>
    /// Cancels and disposes a source this caller has just taken out of <see cref="_rsRatingRefreshCts"/>. Nobody else can reach it, so the two calls cannot
    /// overlap with another Cancel or Dispose. A run that still holds its token only reads it: a cancelled token of a disposed source stays valid for that.
    /// </summary>
    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        try
        {
            cts.Cancel();
        }
        finally
        {
            cts.Dispose();
        }
    }

    private async Task PopulateRsRatingsForItemsAsync(
        IReadOnlyList<WatchlistItemViewModel> items,
        IReadOnlyList<string> universeSymbols,
        bool applyOnDispatcher,
        CancellationToken ct,
        Func<bool>? isCurrent = null)
    {
        if (_rsRatingClosesProvider == null || items.Count == 0 || universeSymbols.Count == 0)
        {
            return;
        }

        IReadOnlyDictionary<string, int> ratings = await ComputeRsRatingsAsync(universeSymbols, ct);

        if (ct.IsCancellationRequested) return;

        if (applyOnDispatcher)
        {
            _dispatcherService.Post(static state =>
            {
                if (state.ct.IsCancellationRequested ||
                    state.isCurrent?.Invoke() == false ||
                    state.vm._lastRsUniverseSymbols == null ||
                    !IsSameRsUniverse(state.vm._lastRsUniverseSymbols, state.universeSymbols))
                {
                    return;
                }
                foreach (var item in state.items)
                {
                    item.RsRating = state.ratings.TryGetValue(item.Symbol, out var rating) ? rating : null;
                }
                state.vm._rsRatingsSettledForCurrentUniverse = true;
            }, (vm: this, items, ratings, universeSymbols, ct, isCurrent));
        }
        else
        {
            foreach (var item in items)
            {
                item.RsRating = ratings.TryGetValue(item.Symbol, out var rating) ? rating : null;
            }
            if (_lastRsUniverseSymbols != null && IsSameRsUniverse(_lastRsUniverseSymbols, universeSymbols))
            {
                _rsRatingsSettledForCurrentUniverse = true;
            }
        }
    }

    private static bool IsSameRsUniverse(IReadOnlyList<string>? previous, IReadOnlyList<string> current)
    {
        if (previous == null || previous.Count != current.Count)
        {
            return false;
        }

        if (current.Count == 0)
        {
            return true;
        }

        var prevSet = new HashSet<string>(previous, StringComparer.OrdinalIgnoreCase);
        if (prevSet.Count != current.Count)
        {
            var currSet = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
            return prevSet.SetEquals(currSet);
        }

        for (int i = 0; i < current.Count; i++)
        {
            if (!prevSet.Contains(current[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Fetches metadata/OHLCV/last-updated for one item and applies it directly to that instance
    /// (not via a <c>DisplayItems</c> symbol lookup), so it works whether or not <paramref name="item"/>
    /// is currently shown in the grid - used both by the background hydration loop above and by
    /// on-demand Column Data export for a TreeView list that isn't the currently selected/displayed one.
    /// Throttled by the same <see cref="_syncSemaphore"/> as every other concurrent data fetch.
    /// </summary>
    private async Task HydrateItemAsync(WatchlistItemViewModel item, CancellationToken ct)
    {
        await _syncSemaphore.WaitAsync(ct);
        try
        {
            // 1. Mark Loading (UI Thread)
            _dispatcherService.Post(static i => i.MarkLoading(), item);

            // 2. Load metadata (Sector, Industry, Name)
            var meta = await _marketDataProvider.GetMetadataAsync(item.Symbol);

            // 3. Load time series data (OHLCV) from local Parquet
            IReadOnlyList<Core.Models.CandleData>? candles = null;
            try
            {
                candles = await _marketDataProvider.GetTickersDataAsync(item.Symbol, Core.Models.TimeFrame.D1);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load candle data for {Symbol}", item.Symbol);
            }

            DateTimeOffset? lastUpdated = null;
            try
            {
                lastUpdated = await _marketDataProvider.GetTimeSeriesLastUpdatedAsync(item.Symbol);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load time series last updated timestamp for {Symbol}", item.Symbol);
            }

            // 4. Apply to UI and Mark Success (UI Thread)
            if (ct.IsCancellationRequested) return;

            _dispatcherService.Post(static state =>
            {
                if (state.ct.IsCancellationRequested) return;
                state.vm.ApplyMetadataToItem(state.item, state.meta);
                if (state.candles != null && state.candles.Count > 0)
                {
                    state.vm.ApplyTimeSeriesDataToItem(state.item, state.candles);
                    state.item.LastUpdatedUtc = state.lastUpdated;
                }
                state.item.MarkBarsRead();
                state.item.MarkSuccess();
            }, (vm: this, item, meta, candles, lastUpdated, ct));
        }
        catch (OperationCanceledException)
        {
            _dispatcherService.Post(static i => i.MarkCanceled(), item);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Hydration failed for {Symbol}", item.Symbol);
            _dispatcherService.Post(static state =>
            {
                // Read once even on failure, so a filter that waits for this row does not ask for it again and again.
                state.Item.MarkBarsRead();
                state.Item.MarkFailed("HYDRATION_ERROR", state.Ex.Message);
            }, (Item: item, Ex: ex));
        }
        finally
        {
            _syncSemaphore.Release();
        }
    }

    private void ApplyMetadataToItem(string symbol, TickerMetadata? meta)
    {
        var item = DisplayItems.FirstOrDefault(i => i.Symbol == symbol);
        if (item != null)
        {
            ApplyMetadataToItem(item, meta);
        }
    }

    private void ApplyMetadataToItem(WatchlistItemViewModel item, TickerMetadata? meta)
    {
        if (item != null && meta != null)
        {
            item.ApplyStoredMetadata(meta.Value);
        }
    }

    private void ApplyTimeSeriesDataToItem(string symbol, IReadOnlyList<Core.Models.CandleData> candles)
    {
        var item = DisplayItems.FirstOrDefault(i => i.Symbol == symbol);
        if (item == null) return;
        ApplyTimeSeriesDataToItem(item, candles);
    }

    private void ApplyTimeSeriesDataToItem(WatchlistItemViewModel item, IReadOnlyList<Core.Models.CandleData> candles)
    {
        if (candles.Count == 0)
        {
            // No historical data remains for this ticker (e.g. its entire time series was deleted
            // from the History tab) — clear the row instead of continuing to show stale OHLCV values.
            item.LastUpdatedUtc = null;
            item.Open = 0;
            item.High = 0;
            item.Low = 0;
            item.Close = 0;
            item.Volume = 0;
            item.Change = 0;
            item.ChangePercent = 0;
            item.MarkBarsRead();
            return;
        }

        var meta = BuildMetadataSnapshotFromItem(item);
        var row = TickerRowCalculator.Compute(item.Symbol, meta, candles);

        item.LastUpdatedUtc = row.LastUpdatedUtc;
        item.Open = row.Open;
        item.High = row.High;
        item.Low = row.Low;
        item.Close = row.Close;
        item.Volume = row.Volume;
        item.Change = row.Change;
        item.ChangePercent = row.ChangePercent;

        item.DailyTurnoverRate = row.DailyTurnoverRate;
        item.DailyFloatShareTurnoverRatio = row.DailyFloatShareTurnoverRatio;

        if (row.Close != 0)
        {
            item.MarketCap = row.MarketCap;
            item.PbrCalculated = row.PbrCalculated;
            item.DividendYieldCalculated = row.DividendYieldCalculated;
            item.EarningsYield = row.EarningsYield;
            item.FcfYield = row.FcfYield;
            item.PctFromFiftyTwoWeekHigh = row.PctFromFiftyTwoWeekHigh;
            item.MarketCapPerEmployee = row.MarketCapPerEmployee;
            item.OperatingCashFlowYield = row.OperatingCashFlowYield;
            item.NetCashRatio = row.NetCashRatio;
            item.PriceToCashFlowRatio = row.PriceToCashFlowRatio;
            item.FiftyTwoWeekRangePosition = row.FiftyTwoWeekRangePosition;
            item.TrailingPE = row.TrailingPE;
            item.ForwardPE = row.ForwardPE;
        }
    }

    private static TickerMetadata BuildMetadataSnapshotFromItem(WatchlistItemViewModel item)
    {
        return new TickerMetadata(
            ShortName: item.Name,
            LongName: item.Name,
            Region: item.Region ?? string.Empty,
            Sector: item.Sector,
            Industry: item.Industry,
            Currency: string.Empty,
            CurrentPrice: item.Close,
            LastClose: null)
        {
            SharesOutstanding = item.SharesOutstanding,
            FloatShares = item.FloatShares,
            BookValue = item.BookValue,
            DividendRate = item.DividendRate,
            TrailingEps = item.TrailingEps,
            ForwardEps = item.ForwardEps,
            FreeCashflow = item.FreeCashflow,
            FiftyTwoWeekHigh = item.FiftyTwoWeekHigh,
            FiftyTwoWeekLow = item.FiftyTwoWeekLow,
            FullTimeEmployees = item.FullTimeEmployees,
            OperatingCashflow = item.OperatingCashflow,
            TotalCash = item.TotalCash,
            TotalDebt = item.TotalDebt
        };
    }

    public void MarkLoaded()
    {
        _isLoaded = true;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        ImportSearchRelationsCommand.Cancel();
        Volatile.Write(ref _quickFilterDisposed, 1);
        Interlocked.Increment(ref _quickFilterGeneration);
        CancelAndDisposeQuickFilterCts(Interlocked.Exchange(ref _quickFilterCts, null));
        TickerTagFilter.Dispose();

        _logger.LogInformation("Disposing TickerListViewModel.");

        foreach (var item in _viewModelCache.Values)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }
        _viewModelCache.Clear();

        _watchlistManager.WatchlistsChanged -= OnWatchlistsChanged;
        StockAnalyzer.Core.Services.UserStrategyMetadataRepository.Instance.StrategyChanged -= OnStrategyChanged;
        _screenerTemplateFilterCts?.Cancel();
        _screenerTemplateFilterCts?.Dispose();
        CancelAndDispose(Interlocked.Exchange(ref _rsRatingRefreshCts, null));
        _messenger.UnregisterAll(this);
        if (_tickersSettingsManager != null)
        {
            _tickersSettingsManager.PropertyChanged -= OnTickersSettingsChanged;
        }
        _autoPlay?.Dispose();
        ColumnTemplateSelector.Dispose();
        BacktestTemplateSelector.SelectionChanged -= OnBacktestTemplateSelectionChanged;
        BacktestTemplateSelector.Dispose();
        lock (_backtestGate)
        {
            _backtestCts?.Cancel();
            _backtestCts?.Dispose();
            _backtestCts = null;
        }

        try
        {
            _hydrationCts?.Cancel();
            _hydrationCts?.Dispose();
            _filterRowLoadCts?.Cancel();
            _filterRowLoadCts?.Dispose();
            _syncCts?.Cancel();
            _syncCts?.Dispose();
            _statusCts?.Cancel();
            _statusCts?.Dispose();
            _importCts?.Cancel();
            _importCts?.Dispose();
        }
        catch (ObjectDisposedException) { }

        _syncSemaphore.Dispose();

        GC.SuppressFinalize(this);
    }
}
