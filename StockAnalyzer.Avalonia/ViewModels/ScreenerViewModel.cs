using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Watchlist;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core;

using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Utilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace StockAnalyzer.Avalonia.ViewModels;

public partial class ScreenerViewModel : ViewModelBase, IDisposable
{
    private readonly IScreenerService? _screenerService;
    private readonly IStockAnalyzerSettings? _settings;
    private readonly IMarketDataProvider? _marketDataProvider;
    private readonly IWatchlistManager? _watchlistManager;
    private readonly ITickerStateStore? _tickerStateStore;
    private readonly IDialogService? _dialogService;
    private readonly IMessenger? _messenger;
    private readonly IScreenerValueExtractor _valueExtractor;
    private readonly IReadOnlyList<WatchlistColumnMetadata> _allColumns = WatchlistColumnRegistry.AllColumns;
    private readonly ILogger<ScreenerViewModel> _logger;
    private readonly ITickerSourceResolver? _tickerSourceResolver;
    private readonly IRsRatingClosesProvider? _rsRatingClosesProvider;
    private readonly IMarketBreadthSeriesProvider? _marketBreadthProvider;
    private readonly IMetadataSearchSnapshotProvider? _snapshotProvider;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _statusResetCts;
    private CancellationTokenSource? _targetSymbolsCts;
    private long _targetSymbolsRequest;
    private long _savedFilterPendingRequest;
    private long _lastSavedFilterRefusalRequest;
    private SavedFilterRefusal? _savedFilterRefusal;
    private bool _isDisposed;

    [ObservableProperty]
    private ObservableCollection<ScreenerTargetSource> _targetSources = new();

    [ObservableProperty]
    private ScreenerTargetSource? _selectedTargetSource;

    partial void OnSelectedTargetSourceChanged(ScreenerTargetSource? value)
    {
        // A newer selection supersedes the load still running for the previous one, so a slow earlier load cannot overwrite the list.
        _targetSymbolsCts?.Cancel();
        _targetSymbolsCts?.Dispose();
        if (_isDisposed)
        {
            _targetSymbolsCts = null;
            return;
        }

        _targetSymbolsCts = new CancellationTokenSource();
        _ = RunTargetSymbolsLoadAsync(value, _targetSymbolsCts.Token);
    }

    private async Task RunTargetSymbolsLoadAsync(ScreenerTargetSource? source, CancellationToken cancellationToken)
    {
        try
        {
            await UpdateTargetSymbolsAsync(source, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer selection or the view-model was disposed.
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to load the Screener target symbols.");
        }
    }

    [ObservableProperty]
    private BulkObservableCollection<string> _targetSymbols = new();

    [ObservableProperty]
    private ObservableCollection<string> _results = new();

    [ObservableProperty]
    private ObservableCollection<WatchlistItemViewModel> _resultItems = new();

    [ObservableProperty]
    private ObservableCollection<WatchlistColumnMetadata> _activeColumns = new();

    [ObservableProperty]
    private WatchlistItemViewModel? _selectedItem;

    partial void OnSelectedItemChanged(WatchlistItemViewModel? value)
    {
        if (value != null && !string.IsNullOrEmpty(value.Symbol) && _messenger != null)
        {
            _messenger.Send(new TickerSelectedMessage(value.Symbol));
        }
    }

    [ObservableProperty]
    private ObservableCollection<CriteriaFlowItemViewModel> _criteriaFlowItems = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotScanning))]
    private bool _isScanning;

    public bool IsNotScanning => !IsScanning;

    /// <summary>True: a weekly or monthly bar list leaves out the last week or month that has not ended (the default, as in the MCP Screener). Used by every weekly or monthly side of a scan; a daily scan has none.</summary>
    [ObservableProperty]
    private bool _completeBarsOnly = ScreenerBarSelection.DefaultCompleteBarsOnly;

    private bool _isCompleteBarsOptionVisible;

    /// <summary>The "complete bars only" choice means something only while an enabled condition reads a weekly or monthly bar list (<see cref="ScreenerSideFrames.UsesNonDailyBars(ScreenerIndicatorEntry)"/>).</summary>
    public bool IsCompleteBarsOptionVisible => _isCompleteBarsOptionVisible;

    // The registered entries whose IsEnabled is watched: the visibility above is recomputed when an entry is added, removed, cleared, enabled or disabled.
    // The frame of a registered side never changes (an entry is only created or removed), so nothing else can alter the answer.
    private readonly HashSet<ScreenerIndicatorEntry> _watchedEntries = new();

    /// <summary>Hooks the registration view model up to this scan: it offers the frames the data layer defines for each side, and the watch above starts.</summary>
    private void WatchRegisteredEntries()
    {
        IndicatorRegistrationViewModel.UseSideTimeFrames(DataServiceTimeFrames.Supported);
        IndicatorRegistrationViewModel.RegisteredEntries.CollectionChanged += OnRegisteredEntriesChanged;
        SyncWatchedEntries();
    }

    private void OnRegisteredEntriesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => SyncWatchedEntries();

    private void SyncWatchedEntries()
    {
        var registered = IndicatorRegistrationViewModel.RegisteredEntries;
        foreach (ScreenerIndicatorEntry gone in _watchedEntries.Where(entry => !registered.Contains(entry)).ToList())
        {
            gone.PropertyChanged -= OnWatchedEntryChanged;
            _watchedEntries.Remove(gone);
        }

        foreach (ScreenerIndicatorEntry entry in registered)
        {
            if (_watchedEntries.Add(entry))
            {
                entry.PropertyChanged += OnWatchedEntryChanged;
            }
        }

        RefreshCompleteBarsOption();
    }

    private void OnWatchedEntryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScreenerIndicatorEntry.IsEnabled))
        {
            RefreshCompleteBarsOption();
        }
    }

    private void RefreshCompleteBarsOption()
    {
        bool visible = ScreenerSideFrames.UsesNonDailyBars(IndicatorRegistrationViewModel.RegisteredEntries);
        if (visible != _isCompleteBarsOptionVisible)
        {
            _isCompleteBarsOptionVisible = visible;
            OnPropertyChanged(nameof(IsCompleteBarsOptionVisible));
        }
    }

    /// <summary>
    /// True when the value a result column shows is read from the bars of the side's own weekly or monthly frame: an indicator, price or Criteria side with such a frame always is, a Column only
    /// when it names a bar value (Open, High, Low, Close, Volume, Change, Change %: the extractor's own decision, the one the condition was evaluated with). A fundamental Column is a property
    /// of the ticker, not of a bar. A daily side keeps its daily snapshot for every Column.
    /// </summary>
    private static bool ReadsSideFrameBars(ScreenerIndicatorSideConfig config, ScreenerItemCategoryType category)
        => config.TimeFrame != TimeFrame.D1 && (category != ScreenerItemCategoryType.Column || ScreenerValueExtractor.IsCandleValueColumn(config));

    /// <summary>
    /// The title (and, through the member key built from it, the identity) of a result column. A value read from the bars of a weekly or monthly side says so with the frame label of the side's
    /// own frame (" [W1]" / " [MN1]", part of <see cref="ScreenerIndicatorSideConfig.GetColumnHeaderTitle"/>), so the grid, which keeps a column of the same identity, cannot show a daily title over
    /// weekly values. A side that does not read bars (a fundamental that an older entry stored with a frame) has no label.
    /// </summary>
    private static string ColumnTitle(ScreenerIndicatorSideConfig config, ScreenerItemCategoryType category)
    {
        string title = config.GetColumnHeaderTitle();
        string label = ScreenerIndicatorSideConfig.FrameLabel(config.TimeFrame);
        return label.Length > 0 && !ReadsSideFrameBars(config, category) && title.EndsWith(label, StringComparison.Ordinal) ? title[..^label.Length] : title;
    }

    private const string PeriodStartDateFormat = "yyyy-MM-dd";

    /// <summary>The note a weekly or monthly frame adds to the status line: which unfinished periods were left out or evaluated, and the symbols without a bar in the frame.</summary>
    private static string FrameNote(ScreenerFrameReport result)
    {
        TimeFrame frame = result.Frame;
        string period = LocalizationManager.Instance[frame == TimeFrame.MN1 ? "Timeframe_Month" : "Timeframe_Week"].ToLowerInvariant();
        var notes = new List<string>();
        if (result.SkippedPartialBarCount > 0)
        {
            notes.Add(string.Format(LocalizationManager.Instance["Screener_Scan_FrameNoteSkipped"], result.SkippedPartialBarCount, period));
        }

        if (result.PartialLastBarPeriodStarts.Count > 0)
        {
            string starts = string.Join(", ", result.PartialLastBarPeriodStarts.Select(start => start.ToString(PeriodStartDateFormat, System.Globalization.CultureInfo.InvariantCulture)));
            notes.Add(string.Format(LocalizationManager.Instance["Screener_Scan_FrameNoteEvaluated"], period, starts));
        }

        if (result.SymbolsWithoutBars.Count > 0)
        {
            notes.Add(string.Format(LocalizationManager.Instance["Screener_Scan_FrameNoteNoBars"], result.SymbolsWithoutBars.Count));
        }

        return notes.Count == 0 ? string.Empty : " " + string.Join(" ", notes);
    }

    [ObservableProperty]
    private string _statusMessage = "Ready to scan.";

    [ObservableProperty]
    private int _selectedTabIndex;

    public IndicatorRegistrationViewModel IndicatorRegistrationViewModel { get; }

    [RelayCommand]
    private void SwitchToIndicatorTab()
    {
        SelectedTabIndex = 1;
    }

    [RelayCommand]
    private async Task ShowColumnChooser()
    {
        if (_dialogService == null) return;
        var activeFixed = ActiveColumns.Where(c => !c.MemberName.StartsWith("Indicator_")).Select(c => c.MemberName).ToList();
        var result = await _dialogService.ShowColumnChooserDialogAsync(_allColumns, activeFixed, cols => SetActiveColumns(cols));
        if (result != null)
        {
            SetActiveColumns(result);
        }
    }

    public void SetActiveColumns(IEnumerable<string> columnNames)
    {
        var names = columnNames.ToList();
        if (names.Count == 0) return;

        if (!names.Contains("Symbol", StringComparer.OrdinalIgnoreCase))
        {
            names.Insert(0, "Symbol");
        }

        var fixedCols = new List<WatchlistColumnMetadata>();
        foreach (var name in names)
        {
            var col = _allColumns.FirstOrDefault(c => c.MemberName == name);
            if (col != null) fixedCols.Add(col);
        }

        var indicatorCols = ActiveColumns.Where(c => c.MemberName.StartsWith("Indicator_")).ToList();
        ActiveColumns.Clear();
        foreach (var col in fixedCols) ActiveColumns.Add(col);
        foreach (var col in indicatorCols) ActiveColumns.Add(col);
    }

    private void InitializeColumns()
    {
        ActiveColumns.Clear();
        var defaultCols = new[] { "Symbol", "Name", "Close", "ChangePercent", "Volume" };
        foreach (var name in defaultCols)
        {
            var col = _allColumns.FirstOrDefault(c => c.MemberName == name);
            if (col != null) ActiveColumns.Add(col);
        }
    }

    public ScreenerViewModel(
        IScreenerService? screenerService = null,
        IStockAnalyzerSettings? settings = null,
        IMarketDataProvider? marketDataProvider = null,
        IWatchlistManager? watchlistManager = null,
        ITickerStateStore? tickerStateStore = null,
        IIndicatorFactory? indicatorFactory = null,
        IndicatorRegistrationViewModel? indicatorRegistrationViewModel = null,
        IDialogService? dialogService = null,
        IMessenger? messenger = null,
        IScreenerValueExtractor? valueExtractor = null,
        ILogger<ScreenerViewModel>? logger = null,
        ITickerSourceResolver? tickerSourceResolver = null,
        IRsRatingClosesProvider? rsRatingClosesProvider = null,
        IMarketBreadthSeriesProvider? marketBreadthProvider = null,
        IMetadataSearchSnapshotProvider? snapshotProvider = null)
    {
        _snapshotProvider = snapshotProvider;
        _tickerSourceResolver = tickerSourceResolver;
        _rsRatingClosesProvider = rsRatingClosesProvider;
        _marketBreadthProvider = marketBreadthProvider;
        _screenerService = screenerService;
        _settings = settings;
        _marketDataProvider = marketDataProvider;
        _watchlistManager = watchlistManager;
        _tickerStateStore = tickerStateStore;
        _dialogService = dialogService;
        _messenger = messenger;
        _valueExtractor = valueExtractor ?? ScreenerValueExtractor.Default;
        _logger = logger ?? NullLogger<ScreenerViewModel>.Instance;
        IndicatorRegistrationViewModel = indicatorRegistrationViewModel ?? new IndicatorRegistrationViewModel(indicatorFactory);
        Initialize();
    }

    // Default constructor for design-time
    public ScreenerViewModel()
    {
        _valueExtractor = ScreenerValueExtractor.Default;
        _logger = NullLogger<ScreenerViewModel>.Instance;
        IndicatorRegistrationViewModel = new IndicatorRegistrationViewModel();
        InitializeFallback();
    }

    private void Initialize()
    {
        InitializeColumns();
        WatchRegisteredEntries();

        if (_watchlistManager != null)
        {
            _watchlistManager.WatchlistsChanged += OnWatchlistsChanged;
        }

        _ = LoadTargetSourcesAsync();

        if (IndicatorRegistrationViewModel != null)
        {
            IndicatorRegistrationViewModel.RegisteredEntries.CollectionChanged += (s, e) => UpdateCriteriaFlowItems();
            UpdateCriteriaFlowItems();
        }
    }

    private void OnWatchlistsChanged(object? sender, EventArgs e)
    {
        _ = LoadTargetSourcesAsync();
    }

    public async Task LoadTargetSourcesAsync()
    {
        var sources = new List<ScreenerTargetSource>();

        if (_tickerStateStore != null)
        {
            // Mirror the Groups tree from ITickerStateStore directly
            foreach (var groupNode in _tickerStateStore.Groups)
            {
                AppendNodeAsSource(sources, groupNode, indent: "");
            }
        }
        else if (_watchlistManager != null)
        {
            // Fallback when TickerListViewModel is unavailable
            string allTickersLabel = LocalizationManager.Instance["TargetSource_AllTickers"] ?? "All Tickers";
            sources.Add(new ScreenerTargetSource(TargetSourceType.AllTickers, allTickersLabel));

            var profiles = _watchlistManager.GetAllProfiles();
            var watchlists = profiles.Where(p => p.IsWatchlist).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (watchlists.Count > 0)
            {
                string wlHeader = LocalizationManager.Instance["TargetSource_WatchlistHeader"] ?? "Watchlists";
                sources.Add(new ScreenerTargetSource(TargetSourceType.Watchlist, wlHeader, isHeader: true));
                foreach (var p in watchlists)
                    sources.Add(new ScreenerTargetSource(TargetSourceType.Watchlist, $"   {p.Name}", profileId: p.Id));
            }
            var portfolios = profiles.Where(p => p.IsPortfolio).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (portfolios.Count > 0)
            {
                string pHeader = LocalizationManager.Instance["TargetSource_PortfolioHeader"] ?? "Portfolios";
                sources.Add(new ScreenerTargetSource(TargetSourceType.Portfolio, pHeader, isHeader: true));
                foreach (var p in portfolios)
                    sources.Add(new ScreenerTargetSource(TargetSourceType.Portfolio, $"   {p.Name}", profileId: p.Id));
            }
        }
        else
        {
            string allTickersLabel = LocalizationManager.Instance["TargetSource_AllTickers"] ?? "All Tickers";
            sources.Add(new ScreenerTargetSource(TargetSourceType.AllTickers, allTickersLabel));
        }

        // Load unique metadata tags from snapshot provider (or fallback to MarketDataProvider) and append as TagFilter sub-items under All Tickers
        if (_snapshotProvider != null || _marketDataProvider != null)
        {
            try
            {
                var uniqueTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (_snapshotProvider != null)
                {
                    var liveOverrides = new List<(string Symbol, string? Tag)>();
                    if (_tickerStateStore != null)
                    {
                        foreach (var liveItem in _tickerStateStore.DisplayItems)
                        {
                            if (liveItem.Symbol.StartsWith("USR-", StringComparison.OrdinalIgnoreCase)) continue;
                            if (liveItem is WatchlistItemViewModel vm ? vm.HasAuthoritativeTag : !string.IsNullOrEmpty(liveItem.Tag))
                            {
                                liveOverrides.Add((liveItem.Symbol, liveItem.Tag));
                            }
                        }
                    }

                    MetadataSearchSnapshot snapshot = await _snapshotProvider.GetSnapshotAsync();
                    if (snapshot.SymbolToTags.Count == 0 && liveOverrides.Count == 0)
                    {
                        foreach (string tag in snapshot.RegisteredTags)
                        {
                            uniqueTags.Add(tag);
                        }
                    }
                    else
                    {
                        var symbolTags = new Dictionary<string, List<string>>(snapshot.SymbolToTags.Count, StringComparer.OrdinalIgnoreCase);
                        foreach (var kvp in snapshot.SymbolToTags)
                        {
                            symbolTags[kvp.Key] = new List<string>(kvp.Value);
                        }

                        foreach (var (symbol, rawTag) in liveOverrides)
                        {
                            if (string.IsNullOrWhiteSpace(rawTag))
                            {
                                symbolTags.Remove(symbol);
                                continue;
                            }

                            var parsed = ParseTagTokens(rawTag);

                            if (parsed.Count > 0)
                            {
                                symbolTags[symbol] = parsed;
                            }
                            else
                            {
                                symbolTags.Remove(symbol);
                            }
                        }

                        foreach (var list in symbolTags.Values)
                        {
                            foreach (string tag in list)
                            {
                                uniqueTags.Add(tag);
                            }
                        }
                    }
                }
                else if (_marketDataProvider != null)
                {
                    var allCandidateTickers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var masterTickers = await _marketDataProvider.GetAvailableTickersAsync();
                    foreach (var t in masterTickers) allCandidateTickers.Add(t);
                    if (_watchlistManager != null)
                    {
                        foreach (var profile in _watchlistManager.GetAllProfiles())
                        {
                            foreach (var item in profile.Items) allCandidateTickers.Add(item.Ticker);
                        }
                    }

                    foreach (var ticker in allCandidateTickers)
                    {
                        var meta = await _marketDataProvider.GetMetadataAsync(ticker);
                        if (!string.IsNullOrEmpty(meta.Tag))
                        {
                            AddTagTokens(meta.Tag, uniqueTags);
                        }
                    }
                }

                var allTickersIndex = sources.FindIndex(s => s.Type == TargetSourceType.AllTickers);
                int insertIndex = allTickersIndex >= 0 ? allTickersIndex + 1 : sources.Count;
                while (insertIndex < sources.Count && sources[insertIndex].DisplayName.StartsWith("   ") && !sources[insertIndex].IsHeader && sources[insertIndex].Type != TargetSourceType.Watchlist && sources[insertIndex].Type != TargetSourceType.Portfolio)
                {
                    insertIndex++;
                }

                foreach (var tag in uniqueTags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase))
                {
                    if (!sources.Any(s => s.Type == TargetSourceType.TagFilter && string.Equals(s.TagName, tag, StringComparison.OrdinalIgnoreCase)))
                    {
                        sources.Insert(insertIndex++, new ScreenerTargetSource(TargetSourceType.TagFilter, $"   {tag}", tagName: tag));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to load metadata tags for Screener target sources.");
            }
        }

        static List<string> ParseTagTokens(string rawTag)
        {
            var parsed = new List<string>();
            foreach (ReadOnlySpan<char> token in new TagTokenEnumerator(rawTag.AsSpan()))
            {
                parsed.Add(token.ToString());
            }

            return parsed;
        }

        static void AddTagTokens(string rawTag, HashSet<string> destination)
        {
            foreach (ReadOnlySpan<char> token in new TagTokenEnumerator(rawTag.AsSpan()))
            {
                destination.Add(token.ToString());
            }
        }

        var currentSelected = SelectedTargetSource;
        TargetSources.Clear();
        foreach (var s in sources)
            TargetSources.Add(s);

        if (currentSelected != null && !currentSelected.IsHeader)
        {
            var match = TargetSources.FirstOrDefault(s =>
                !s.IsHeader &&
                s.Type == currentSelected.Type &&
                s.ProfileId == currentSelected.ProfileId &&
                string.Equals(s.TagName, currentSelected.TagName, StringComparison.OrdinalIgnoreCase) &&
                s.FilterSettings?.Id == currentSelected.FilterSettings?.Id);
            SelectedTargetSource = match ?? TargetSources.FirstOrDefault(s => !s.IsHeader);
        }
        else
        {
            SelectedTargetSource = TargetSources.FirstOrDefault(s => !s.IsHeader);
        }
    }

    /// <summary>
    /// Recursively maps a TickerGroupNode to ScreenerTargetSource entries,
    /// mirroring the Tickers tab tree structure.
    /// </summary>
    private void AppendNodeAsSource(List<ScreenerTargetSource> sources, TickerGroupNode node, string indent)
    {
        if (node is AllTickersNode)
        {
            string label = LocalizationManager.Instance["TargetSource_AllTickers"] ?? "All Tickers";
            sources.Add(new ScreenerTargetSource(TargetSourceType.AllTickers, $"{indent}{label}"));
            if (node.Children != null)
            {
                foreach (var child in node.Children)
                    AppendNodeAsSource(sources, child, indent + "   ");
            }
        }
        else if (node is CategoryNode)
        {
            sources.Add(new ScreenerTargetSource(
                node.Id == TickerListViewModel.WatchlistsCategoryId ? TargetSourceType.Watchlist : TargetSourceType.Portfolio,
                $"{indent}{node.DisplayName}",
                isHeader: false));
            if (node.Children != null)
            {
                foreach (var child in node.Children)
                    AppendNodeAsSource(sources, child, indent + "   ");
            }
        }
        else if (node is WatchlistNode wlNode)
        {
            sources.Add(new ScreenerTargetSource(TargetSourceType.Watchlist, $"{indent}{node.DisplayName}", profileId: wlNode.Profile.Id));
            if (node.Children != null)
            {
                foreach (var child in node.Children)
                    AppendNodeAsSource(sources, child, indent + "   ");
            }
        }
        else if (node is PortfolioNode pNode)
        {
            sources.Add(new ScreenerTargetSource(TargetSourceType.Portfolio, $"{indent}{node.DisplayName}", profileId: pNode.Profile.Id));
            if (node.Children != null)
            {
                foreach (var child in node.Children)
                    AppendNodeAsSource(sources, child, indent + "   ");
            }
        }
        else if (node is FilterNode filterNode)
        {
            sources.Add(new ScreenerTargetSource(TargetSourceType.SavedFilter, $"{indent}{node.DisplayName}", profileId: filterNode.Settings.ParentId, filterSettings: filterNode.Settings));
        }
    }

    public async Task UpdateTargetSymbolsAsync(ScreenerTargetSource? source, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_isDisposed) return;
        long request = ++_targetSymbolsRequest;
        if (_savedFilterRefusal is not null || _savedFilterPendingRequest != 0) StatusMessage = "Ready to scan.";
        _savedFilterRefusal = null;
        _savedFilterPendingRequest = source?.Type == TargetSourceType.SavedFilter ? request : 0;
        if (_savedFilterPendingRequest != 0) _statusResetCts?.Cancel();
        TargetSymbols.Clear();
        if (source is null) return;
        try
        {
            await UpdateTargetSymbolsCoreAsync(source, request, cancellationToken);
        }
        finally
        {
            if (_savedFilterPendingRequest == request) _savedFilterPendingRequest = 0;
        }
    }

    private void PublishSavedFilterRefusal(SavedFilterRefusal refusal, long request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_isDisposed || request != _targetSymbolsRequest) return;
        _statusResetCts?.Cancel();
        _lastSavedFilterRefusalRequest = request;
        _savedFilterRefusal = refusal;
        _cts?.Cancel();
        StatusMessage = TickerSourceResolver.FormatSavedRefusal(refusal, key => LocalizationManager.Instance[key]);
    }

    private async Task UpdateTargetSymbolsCoreAsync(ScreenerTargetSource source, long request, CancellationToken cancellationToken)
    {
        if (_tickerSourceResolver != null)
        {
            var descriptor = ToDescriptor(source);
            if (descriptor != null)
            {
                var resolution = await _tickerSourceResolver.ResolveAsync(new[] { descriptor }, cancellationToken: cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (_isDisposed || request != _targetSymbolsRequest) return;
                var invalid = resolution.Diagnostics.FirstOrDefault(d => d.Code == RlSourceDiagnosticCode.InvalidSavedFilter);
                if (invalid?.Refusal is { } refusal)
                {
                    PublishSavedFilterRefusal(refusal, request, cancellationToken);
                    return;
                }
                TargetSymbols.ReplaceRange(resolution.Symbols);
                return;
            }
        }

        // The symbols are collected first and published once, so a load that is superseded (cancelled) never leaves a partial or mixed list behind.
        var staged = new List<string>();

        switch (source.Type)
        {
            case TargetSourceType.AllTickers:
                if (_marketDataProvider != null)
                {
                    var tickers = await _marketDataProvider.GetAvailableTickersAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (var ticker in tickers)
                    {
                        staged.Add(ticker);
                    }
                }
                else if (_settings?.DefaultScreenerSymbols != null)
                {
                    foreach (var symbol in _settings.DefaultScreenerSymbols)
                    {
                        staged.Add(symbol);
                    }
                }
                break;

            case TargetSourceType.Watchlist:
            case TargetSourceType.Portfolio:
                if (_watchlistManager != null)
                {
                    if (source.ProfileId.HasValue && source.ProfileId.Value != Guid.Empty)
                    {
                        // Specific profile selection
                        var profile = _watchlistManager.GetProfileById(source.ProfileId.Value);
                        if (profile != null)
                        {
                            foreach (var item in profile.Items)
                            {
                                staged.Add(item.Ticker);
                            }
                        }
                    }
                    else
                    {
                        // Parent category selection ("Watchlists" or "Portfolios")
                        var isPortfolioCategory = (source.Type == TargetSourceType.Portfolio);
                        var profiles = _watchlistManager.GetAllProfiles().Where(p => isPortfolioCategory ? p.IsPortfolio : p.IsWatchlist);
                        var categoryTickers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var profile in profiles)
                        {
                            foreach (var item in profile.Items)
                            {
                                categoryTickers.Add(item.Ticker);
                            }
                        }
                        foreach (var ticker in categoryTickers)
                        {
                            staged.Add(ticker);
                        }
                    }
                }
                break;

            case TargetSourceType.SavedFilter:
                if (source.FilterSettings != null)
                {
                    var admitted = new Dictionary<Guid, FilterSettings>();
                    Guid? selectedParent = source.ProfileId is { } parent && parent != Guid.Empty ? parent : null;
                    if (TickerSourceResolver.AdmitSourceFilterChain(source.FilterSettings, _tickerStateStore, admitted, out _, selectedParent, cancellationToken) is { } refusal)
                    {
                        PublishSavedFilterRefusal(refusal, request, cancellationToken);
                        return;
                    }
                    if (_marketDataProvider is null) break;
                    FilterSettings snapshot = admitted[source.FilterSettings.Id];
                    var filterEngine = new WatchlistFilterEngine();
                    var candidateTickers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    WatchlistProfile? parentProfile = null;
                    if (source.ProfileId.HasValue && source.ProfileId.Value != Guid.Empty && source.ProfileId.Value != TickerListViewModel.AllTickersId && _watchlistManager != null)
                    {
                        parentProfile = _watchlistManager.GetProfileById(source.ProfileId.Value);
                    }
                    else if (source.FilterSettings.ParentId != Guid.Empty && source.FilterSettings.ParentId != TickerListViewModel.AllTickersId && _watchlistManager != null)
                    {
                        parentProfile = _watchlistManager.GetProfileById(source.FilterSettings.ParentId);
                    }

                    if (parentProfile != null)
                    {
                        foreach (var item in parentProfile.Items) candidateTickers.Add(item.Ticker);
                    }
                    else
                    {
                        var masterTickers = await _marketDataProvider.GetAvailableTickersAsync();
                        cancellationToken.ThrowIfCancellationRequested();
                        foreach (var t in masterTickers) candidateTickers.Add(t);
                        if (_watchlistManager != null)
                        {
                            foreach (var profile in _watchlistManager.GetAllProfiles())
                            {
                                foreach (var item in profile.Items) candidateTickers.Add(item.Ticker);
                            }
                        }
                        if (_tickerStateStore != null)
                        {
                            foreach (var item in _tickerStateStore.DisplayItems) candidateTickers.Add(item.Symbol);
                        }
                    }

                    IReadOnlyDictionary<string, decimal>? latestPrices = null;
                    try
                    {
                        latestPrices = await _marketDataProvider.GetLatestPricesAsync(candidateTickers);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogDebug(ex, "Failed to load latest prices for candidate tickers in Screener filter evaluation.");
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (var ticker in candidateTickers)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var meta = await _marketDataProvider.GetMetadataAsync(ticker);
                        cancellationToken.ThrowIfCancellationRequested();
                        var existingVm = _tickerStateStore?.DisplayItems.FirstOrDefault(x => string.Equals(x.Symbol, ticker, StringComparison.OrdinalIgnoreCase));
                        var liveTag = existingVm?.Tag;
                        var finalTag = !string.IsNullOrEmpty(liveTag) ? liveTag : meta.Tag;

                        IFilterableSymbol itemVm;
                        if (existingVm != null)
                        {
                            itemVm = existingVm;
                        }
                        else
                        {
                            var newVm = new WatchlistItemViewModel(ticker, meta.ShortName ?? ticker, meta.Sector ?? "", meta.Industry ?? "", 0, 0, 0, 0, 0, 0, 0);
                            if (latestPrices != null && latestPrices.TryGetValue(ticker, out var price) && price > 0)
                            {
                                newVm.Close = price;
                            }

                            // The same stored columns as a grid row (no row is shown for this symbol, so the stored tag is the tag).
                            newVm.ApplyStoredMetadata(meta);

                            itemVm = newVm;
                        }

                        var evaluated = await WatchlistFilterEngine.WithDailyBarsAsync(itemVm, meta, _marketDataProvider, snapshot.Rules);
                        cancellationToken.ThrowIfCancellationRequested();
                        if (filterEngine.EvaluateSettings(evaluated, snapshot))
                        {
                            staged.Add(ticker);
                        }
                    }
                }
                break;

            case TargetSourceType.TagFilter:
                if (!string.IsNullOrEmpty(source.TagName))
                {
                    var searchTag = source.TagName.Trim();
                    Dictionary<string, string?>? liveTagBySymbol = null;
                    if (_tickerStateStore != null)
                    {
                        liveTagBySymbol = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                        foreach (var item in _tickerStateStore.DisplayItems)
                        {
                            liveTagBySymbol.TryAdd(item.Symbol, item.Tag);
                        }
                    }

                    if (_snapshotProvider != null)
                    {
                        var authoritativeLiveTags = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                        if (_tickerStateStore != null)
                        {
                            foreach (var item in _tickerStateStore.DisplayItems)
                            {
                                if (item.Symbol.StartsWith("USR-", StringComparison.OrdinalIgnoreCase)) continue;
                                if (item is WatchlistItemViewModel vm ? vm.HasAuthoritativeTag : !string.IsNullOrEmpty(item.Tag))
                                {
                                    authoritativeLiveTags[item.Symbol] = item.Tag;
                                }
                            }
                        }

                        MetadataSearchSnapshot snapshot = await _snapshotProvider.GetSnapshotAsync(cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        if (snapshot.TagToSymbols.TryGetValue(searchTag, out var indexedSymbols))
                        {
                            foreach (var symbol in indexedSymbols)
                            {
                                if (authoritativeLiveTags.TryGetValue(symbol, out var liveTag))
                                {
                                    if (!string.IsNullOrWhiteSpace(liveTag) && WatchlistFilterEngine.ContainsTag(liveTag, searchTag))
                                    {
                                        matched.Add(symbol);
                                    }
                                }
                                else
                                {
                                    matched.Add(symbol);
                                }
                            }
                        }

                        foreach (var kvp in authoritativeLiveTags)
                        {
                            if (!string.IsNullOrWhiteSpace(kvp.Value) && WatchlistFilterEngine.ContainsTag(kvp.Value, searchTag))
                            {
                                matched.Add(kvp.Key);
                            }
                        }

                        staged.AddRange(matched);
                    }
                    else if (_marketDataProvider != null)
                    {
                        var candidateTickers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var masterTickers = await _marketDataProvider.GetAvailableTickersAsync();
                        cancellationToken.ThrowIfCancellationRequested();
                        foreach (var t in masterTickers) candidateTickers.Add(t);
                        if (_watchlistManager != null)
                        {
                            foreach (var profile in _watchlistManager.GetAllProfiles())
                            {
                                foreach (var item in profile.Items) candidateTickers.Add(item.Ticker);
                            }
                        }
                        if (liveTagBySymbol != null)
                        {
                            foreach (var symbol in liveTagBySymbol.Keys) candidateTickers.Add(symbol);
                        }

                        foreach (var ticker in candidateTickers)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var meta = await _marketDataProvider.GetMetadataAsync(ticker);
                            cancellationToken.ThrowIfCancellationRequested();
                            string? liveTag = liveTagBySymbol != null && liveTagBySymbol.TryGetValue(ticker, out var t) ? t : null;
                            var finalTag = !string.IsNullOrEmpty(liveTag) ? liveTag : meta.Tag;

                            if (!string.IsNullOrEmpty(finalTag) && WatchlistFilterEngine.ContainsTag(finalTag, searchTag))
                            {
                                staged.Add(ticker);
                            }
                        }
                    }
                }
                break;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!_isDisposed && request == _targetSymbolsRequest) TargetSymbols.ReplaceRange(staged);
    }

    private static RlSourceDescriptor? ToDescriptor(ScreenerTargetSource source) => source.Type switch
    {
        TargetSourceType.AllTickers => RlSourceDescriptor.AllTickers(),
        TargetSourceType.Watchlist => RlSourceDescriptor.Watchlist(source.ProfileId.HasValue && source.ProfileId.Value != Guid.Empty ? source.ProfileId.Value : null),
        TargetSourceType.Portfolio => RlSourceDescriptor.Portfolio(source.ProfileId.HasValue && source.ProfileId.Value != Guid.Empty ? source.ProfileId.Value : null),
        TargetSourceType.TagFilter => !string.IsNullOrWhiteSpace(source.TagName) ? RlSourceDescriptor.Tag(source.TagName) : null,
        TargetSourceType.SavedFilter => source.FilterSettings != null ? RlSourceDescriptor.SavedFilter(source.FilterSettings.Id) : null,
        _ => null
    };

    private void InitializeFallback()
    {
        WatchRegisteredEntries();
        if (IndicatorRegistrationViewModel != null)
        {
            IndicatorRegistrationViewModel.RegisteredEntries.CollectionChanged += (s, e) => UpdateCriteriaFlowItems();
            UpdateCriteriaFlowItems();
        }

        TargetSources.Add(new ScreenerTargetSource(TargetSourceType.AllTickers, "All Tickers"));
        SelectedTargetSource = TargetSources.FirstOrDefault();
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (_isDisposed || IsScanning) return;
        if (_savedFilterRefusal is { } refusal)
        {
            PublishSavedFilterRefusal(refusal, _targetSymbolsRequest, CancellationToken.None);
            return;
        }
        if (_savedFilterPendingRequest != 0) return;

        // Filters condition tree (ScreenerFilterConditionTree Task 3, decision A):
        // the previous per-entry sequential AND/OR fold is replaced by a single recursive tree evaluation, screened
        // in one ScreenAsync call via ScreenerConditionTreeCondition. "No conditions registered" now means "the tree
        // has no active (enabled) leaf at all", which subsumes the old "activeEntries.Count == 0" check.
        var conditionTreeViewModel = IndicatorRegistrationViewModel?.ConditionTree;
        ScreenerConditionGroup? conditionTree = conditionTreeViewModel?.Build();
        if (conditionTree == null || !ScreenerConditionTreeEvaluator.HasActiveLeaf(conditionTree))
        {
            StatusMessage = LocalizationManager.Instance["Screener_NoConditionsRegistered"] ?? "Please register at least one screening condition.";
            _ = ScheduleStatusResetAsync();
            return;
        }

        if (_screenerService == null)
        {
            StatusMessage = "Screener service not initialized.";
            _ = ScheduleStatusResetAsync();
            return;
        }

        // Indicators that compare two symbols need the comparison symbols' bars. What the condition asks for is judged before anything starts, so a refusal changes nothing
        // on screen (the previous result stays) and calls no service. A side that names no comparison symbol (Price vs Volume) asks for nothing.
        var condition = new ScreenerConditionTreeCondition(conditionTree);
        ScreenerComparisonRequirement comparison = ScreenerComparisonSymbols.Inspect(condition);
        bool comparisonFrames = comparison.OffDailySide != null
            || (comparison.Symbols.Count > 0 && ScreenerSideFrames.UsesNonDailyBars(condition));
        var refusalReason = comparisonFrames
            ? ScreenerScanRules.GuiComparisonViolation(comparison)
            : ScreenerScanRules.FirstViolation(condition, comparison);
        if (refusalReason is { } violation)
        {
            StatusMessage = ScreenerUnavailableText.Format(violation.Reason, violation.Argument);
            _ = ScheduleStatusResetAsync();
            return;
        }

        _statusResetCts?.Cancel();
        IsScanning = true;
        StatusMessage = "Scanning...";
        var scanCts = new CancellationTokenSource();
        _cts = scanCts;
        long lastRefusal = _lastSavedFilterRefusalRequest;

        // A valid source change does not cancel an active scan. A refused selection owns its notice even after a subsequent replacement.
        bool CanPublishScanStatus() => !_isDisposed && _lastSavedFilterRefusalRequest == lastRefusal && _savedFilterRefusal is null;

        // A per-condition running match count during scan progress (the old UpdateProgress) has no well-defined
        // meaning for a nested AND/OR tree (a group's contribution is not a running total of any single entry), so
        // this now reports only the overall percent; CriteriaFlowItems still shows each Filter's label after the
        // scan via UpdateCriteriaFlowItems() below, with no per-item MatchedCount.
        void UpdateProgress(int percent)
        {
            if (!scanCts.IsCancellationRequested && CanPublishScanStatus()) StatusMessage = $"Scanning... {percent}%";
        }

        var progress = new Progress<int>(UpdateProgress);

        try
        {
            // The comparison symbols' bars are read once, here inside the try so that every way out (a symbol without bars, a failure, a cancel) goes through the finally that
            // clears IsScanning. A symbol without bars stops the scan before the previous result is cleared: a missing input is told, never turned into "no match".
            IScreenerSecondaryCandles? secondary = null;
            if (!comparisonFrames && comparison.Symbols.Count > 0)
            {
                IScreenerSecondaryCandles loaded = await _screenerService.LoadComparisonCandlesAsync(comparison.Spellings, TimeFrame.D1, condition, scanCts.Token);
                scanCts.Token.ThrowIfCancellationRequested();
                if (!CanPublishScanStatus()) return;
                secondary = loaded;
                List<string> missing = comparison.Symbols.Where(symbol => loaded.Get(symbol) is null).ToList();
                if (missing.Count > 0)
                {
                    StatusMessage = string.Format(LocalizationManager.Instance["Screener_Status_ComparisonSymbolMissing"], string.Join(", ", missing));
                    return;
                }
            }

            if (!comparisonFrames)
            {
                Results.Clear();
                ResultItems.Clear();
            }

            var targetSymbols = TargetSymbols.ToList();
            bool usesRsRating = ScreenerRsRatingInspector.UsesRsRating(condition)
                || ActiveColumns.Any(c => string.Equals(c.MemberName, ScreenerRsRatingInspector.ColumnMemberName, StringComparison.Ordinal));
            IScreenerEvaluationContext? evaluationContext = null;
            if (usesRsRating && _rsRatingClosesProvider != null)
            {
                try
                {
                    evaluationContext = await ScreenerRsRatingInspector.ComputeContextAsync(_rsRatingClosesProvider, targetSymbols, asOfDate: null, scanCts.Token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to precompute RS Rating context for Screener scan");
                    evaluationContext = ScreenerEvaluationContext.Empty;
                }
            }

            // Relative columns (percentile, quartile, sector Z) are scored here, once, so the same scores serve the scan and the value cells of the result grid.
            // Without a market-data provider the scan scores them itself (the condition still works, the cells stay empty). The same holds when RS Rating is used but no context
            // for it exists (no provider here): the service builds the RS Rating context only for a scan that is given none, so a context made here would hide RS Rating from it.
            IReadOnlyList<string> relativeMetrics = ScreenerCrossSectionalInspector.ReferencedMetrics(condition);
            if (relativeMetrics.Count > 0 && _marketDataProvider != null && !(usesRsRating && evaluationContext == null))
            {
                try
                {
                    evaluationContext = await ScreenerCrossSectionalInspector.ComputeContextAsync(
                        targetSymbols,
                        relativeMetrics,
                        async symbol =>
                        {
                            try
                            {
                                return await _marketDataProvider.GetMetadataAsync(symbol);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                return default;
                            }
                        },
                        evaluationContext,
                        scanCts.Token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to precompute the relative columns for Screener scan");
                }
            }

            if (_marketBreadthProvider != null)
            {
                bool sideFramesMode = ScreenerSideFrames.UsesNonDailyBars(condition);
                var breadthKeys = ScreenerUniverseBreadthInspector.Inspect(condition, TimeFrame.D1, sideFramesMode);
                if (breadthKeys.Count > 0)
                {
                    evaluationContext = await ScreenerUniverseBreadthInspector.ComputeContextAsync(
                        _marketBreadthProvider,
                        breadthKeys,
                        evaluationContext,
                        sideFramesMode ? null : TimeFrame.D1,
                        scanCts.Token);
                }
            }

            // A condition whose enabled sides all read daily bars is the unchanged plain scan. Otherwise every side reads the bars of its own frame, built the way the chart and the
            // MCP Screener build them (daily history aggregated to the frame, an unfinished last period left out unless asked for), not from the stored weekly/monthly files.
            var barSelection = new ScreenerBarSelection(null, CompleteBarsOnly);
            int barHistory = ScreenerHistoryRequirements.HasCanonicalDailyIndicator(condition)
                ? ScreenerHistoryRequirements.GetLegacyWindowCount(condition) : ScreenerHistoryRequirements.GetRequiredCandleCount(condition);
            ScreenerSideFramesResult? framesResult = null;
            ScreenerComparisonFrameResult? projected = null;
            List<string> hits;
            if (comparisonFrames)
            {
                projected = await _screenerService.ScreenWithComparisonFramesAsync(
                    targetSymbols, condition, barSelection.CompleteBarsOnly, evaluationContext, progress, scanCts.Token);
                framesResult = projected.Report;
                hits = framesResult.Matched.ToList();
            }
            else if (!ScreenerSideFrames.UsesNonDailyBars(condition))
            {
                // Without comparison bars the original form is called, so a service that knows only that form (and every scan with no two-symbol side) is unaffected.
                if (evaluationContext is not null)
                {
                    hits = await _screenerService.ScreenAsync(targetSymbols, condition, TimeFrame.D1, secondary, evaluationContext, progress, scanCts.Token);
                }
                else
                {
                    hits = secondary is null
                        ? await _screenerService.ScreenAsync(targetSymbols, condition, TimeFrame.D1, progress, scanCts.Token)
                        : await _screenerService.ScreenAsync(targetSymbols, condition, TimeFrame.D1, secondary, progress, scanCts.Token);
                }
            }
            else
            {
                framesResult = evaluationContext is not null
                    ? await _screenerService.ScreenWithSideFramesAsync(targetSymbols, condition, barSelection, evaluationContext, progress, scanCts.Token)
                    : await _screenerService.ScreenWithSideFramesAsync(targetSymbols, condition, barSelection, progress, scanCts.Token);
                hits = framesResult.Matched.ToList();
            }

            scanCts.Token.ThrowIfCancellationRequested();
            // Rebuild dynamic indicator columns on ActiveColumns
            var fixedCols = ActiveColumns.Where(c => !c.MemberName.StartsWith("Indicator_")).ToList();
            var columns = comparisonFrames ? new ObservableCollection<WatchlistColumnMetadata>() : ActiveColumns;
            var items = comparisonFrames ? new ObservableCollection<WatchlistItemViewModel>() : ResultItems;
            columns.Clear();
            foreach (var col in fixedCols) columns.Add(col);

            var sideConfigsForColumns = new List<(ScreenerIndicatorSideConfig Config, ScreenerItemCategoryType Category)>();
            var columnPlans = new List<(ScreenerIndicatorSideConfig Config, ScreenerItemCategoryType Category, string MemberKey, bool ReadsFrameBars, ScreenerIndicatorSideConfig DisplayConfig)>();
            var activeEntriesForColumns = IndicatorRegistrationViewModel?.RegisteredEntries?.Where(e => e.IsEnabled).ToList();
            if (activeEntriesForColumns != null)
            {
                var seenHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var entry in activeEntriesForColumns)
                {
                    if (entry.LeftHand != null)
                    {
                        string header = ColumnTitle(entry.LeftHand, entry.CategoryType);
                        if (seenHeaders.Add(header))
                        {
                            sideConfigsForColumns.Add((entry.LeftHand, entry.CategoryType));
                        }
                    }

                    if (entry.TargetMode == RightHandTargetMode.Indicator && entry.RightHand != null)
                    {
                        var rightCategory = entry.RightHand.CategoryType;
                        string header = ColumnTitle(entry.RightHand, rightCategory);
                        if (seenHeaders.Add(header))
                        {
                            sideConfigsForColumns.Add((entry.RightHand, rightCategory));
                        }
                    }
                }

                for (int idx = 0; idx < sideConfigsForColumns.Count; idx++)
                {
                    var (config, category) = sideConfigsForColumns[idx];
                    string headerTitle = ColumnTitle(config, category);
                    string memberKey = $"Indicator_{idx}_{headerTitle}";
                    columns.Add(new WatchlistColumnMetadata(headerTitle, memberKey, "90", 100 + idx));
                    // Only legacy display extraction needs a daily-framed copy. Projected cells use the original side.
                    bool readsFrameBars = ReadsSideFrameBars(config, category);
                    ScreenerIndicatorSideConfig displayConfig = readsFrameBars && projected == null ? config.WithTimeFrame(TimeFrame.D1) : config;
                    columnPlans.Add((config, category, memberKey, readsFrameBars, displayConfig));
                }
            }

            foreach (var symbol in hits)
            {
                if (!comparisonFrames) Results.Add(symbol);

                WatchlistItemViewModel item;
                var existingVm = _tickerStateStore?.DisplayItems.OfType<WatchlistItemViewModel>().FirstOrDefault(x => string.Equals(x.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
                if (existingVm != null)
                {
                    item = new WatchlistItemViewModel(
                        existingVm.Symbol,
                        existingVm.Name,
                        existingVm.Sector,
                        existingVm.Industry,
                        existingVm.Open,
                        existingVm.High,
                        existingVm.Low,
                        existingVm.Close,
                        existingVm.Volume,
                        existingVm.ChangePercent,
                        existingVm.Change)
                    {
                        Tag = existingVm.Tag
                    };
                }
                else
                {
                    item = new WatchlistItemViewModel(symbol, symbol, "", "", 0, 0, 0, 0, 0, 0, 0);
                }

                if (evaluationContext is not null)
                {
                    item.RsRating = evaluationContext.GetRsRating(symbol);
                }

                var projectedValues = projected?.Values[symbol];
                if (projectedValues != null)
                {
                    foreach (var plan in columnPlans)
                    {
                        if (projectedValues.TryGetValue(plan.Config, out decimal? value))
                            item.DynamicIndicatorValues[plan.MemberKey] = plan.Category == ScreenerItemCategoryType.Criteria
                                ? (value > 0m ? "Match" : "-") : value;
                    }
                }

                if (_marketDataProvider != null)
                {
                    try
                    {
                        var meta = await _marketDataProvider.GetMetadataAsync(symbol);
                        if (!string.IsNullOrEmpty(meta.Sector)) item.Sector = meta.Sector;
                        if (!string.IsNullOrEmpty(meta.Industry)) item.Industry = meta.Industry;
                        item.ReturnOnEquity = meta.ReturnOnEquity;
                        item.ReturnOnAssets = meta.ReturnOnAssets;
                        item.GrossMargins = meta.GrossMargins;
                        item.OperatingMargins = meta.OperatingMargins;
                        item.ProfitMargins = meta.ProfitMargins;
                        item.CurrentRatio = meta.CurrentRatio;
                        item.QuickRatio = meta.QuickRatio;
                        item.DebtToEquity = meta.DebtToEquity;
                        item.MarketCap = meta.MarketCap;
                        item.EnterpriseValue = meta.EnterpriseValue;
                        item.TrailingPE = meta.TrailingPE;
                        item.ForwardPE = meta.ForwardPE;
                        item.PegRatio = meta.PegRatio;
                        item.PriceToSalesTrailing12Months = meta.PriceToSalesTrailing12Months;
                        item.PriceToBook = meta.PriceToBook;
                        item.Ebitda = meta.Ebitda;
                        item.FreeCashflow = meta.FreeCashflow;
                        item.OperatingCashflow = meta.OperatingCashflow;
                        item.TrailingEps = meta.TrailingEps;
                        item.ForwardEps = meta.ForwardEps;
                        item.BookValue = meta.BookValue;
                        item.SharesOutstanding = meta.SharesOutstanding;
                        item.FloatShares = meta.FloatShares;
                        item.TotalDebt = meta.TotalDebt;
                        item.TotalCash = meta.TotalCash;
                        item.TotalRevenue = meta.TotalRevenue;
                        item.DividendYield = meta.DividendYield ?? meta.DividendYieldCalculated;
                        item.DividendYieldCalculated = meta.DividendYieldCalculated;
                        item.DividendRate = meta.DividendRate;
                        item.PbrCalculated = meta.PbrCalculated;
                        item.EarningsYield = meta.EarningsYield;
                        item.FcfYield = meta.FcfYield;
                        item.FcfMargin = meta.FcfMargin;
                        item.NetDebt = meta.NetDebt;
                        item.NetDebtToEbitda = meta.NetDebtToEbitda;
                        item.DividendCoverage = meta.DividendCoverage;
                        item.PctFromFiftyTwoWeekHigh = meta.PctFromFiftyTwoWeekHigh;
                        item.FloatRatio = meta.FloatRatio;
                        item.MarketCapPerEmployee = meta.MarketCapPerEmployee;
                        item.OperatingCashFlowYield = meta.OperatingCashFlowYield;
                        item.NetCashRatio = meta.NetCashRatio;
                        item.PriceToCashFlowRatio = meta.PriceToCashFlowRatio;
                        item.NetDebtEquityRatio = meta.NetDebtEquityRatio;
                        item.FiftyTwoWeekRangePosition = meta.FiftyTwoWeekRangePosition;
                        item.DailyTurnoverRate = meta.DailyTurnoverRate;
                        item.AverageTurnoverRate = meta.AverageTurnoverRate;
                        item.FiftyTwoWeekHigh = meta.FiftyTwoWeekHigh;
                        item.FiftyTwoWeekLow = meta.FiftyTwoWeekLow;
                        item.RevenueGrowth = meta.RevenueGrowth;
                        item.EarningsGrowth = meta.EarningsGrowth;
                        item.PayoutRatio = meta.PayoutRatio;
                        item.EbitdaMargins = meta.EbitdaMargins;
                        item.ExDividendDate = meta.ExDividendDate;
                        item.LastFiscalYearEnd = meta.LastFiscalYearEnd;
                        item.MostRecentQuarter = meta.MostRecentQuarter;
                        item.GmtOffSetMilliseconds = meta.GmtOffSetMilliseconds;
                        item.ExchangeTimezoneName = meta.ExchangeTimezoneName;
                        item.QuoteType = meta.QuoteType;
                        item.RecommendationKey = meta.RecommendationKey;
                        item.RecommendationMean = meta.RecommendationMean;
                        item.NumberOfAnalystOpinions = meta.NumberOfAnalystOpinions;
                        item.TargetHighPrice = meta.TargetHighPrice;
                        item.TargetLowPrice = meta.TargetLowPrice;
                        item.TargetMeanPrice = meta.TargetMeanPrice;
                        item.TargetMedianPrice = meta.TargetMedianPrice;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[ScreenerViewModel] Failed to load metadata for '{symbol}': {ex.Message}");
                    }

                    try
                    {
                        var candles = await _marketDataProvider.GetTickersDataAsync(symbol, TimeFrame.D1);
                        if (candles != null && candles.Count > 0)
                        {
                            var last = candles[^1];
                            item.Close = last.Close;
                            item.Open = last.Open;
                            item.High = last.High;
                            item.Low = last.Low;
                            item.Volume = last.Volume;
                            var priceChange = PriceChange.FromPreviousClose(candles, candles.Count - 1);
                            item.Change = priceChange.Amount;
                            item.ChangePercent = (double)priceChange.Percent;

                            if (columnPlans.Count > 0)
                            {
                                // The values the conditions read come from the bars of each side's own frame (the ones the scan evaluated); the fixed price columns above stay the daily snapshot.
                                // A weekly or monthly list is read once per symbol, however many columns use it.
                                var barsOfFrame = new Dictionary<TimeFrame, IReadOnlyList<CandleData>> { [TimeFrame.D1] = candles };
                                foreach (var (config, category, memberKey, readsFrameBars, displayConfig) in columnPlans)
                                {
                                    try
                                    {
                                        if (projectedValues?.ContainsKey(config) == true) continue;
                                        IReadOnlyList<CandleData> valueBars = candles;
                                        if (readsFrameBars && !barsOfFrame.TryGetValue(config.TimeFrame, out valueBars!))
                                        {
                                            valueBars = await _screenerService.LoadScreenerBarsAsync(symbol, config.TimeFrame, barSelection, barHistory, scanCts.Token);
                                            barsOfFrame[config.TimeFrame] = valueBars;
                                        }

                                        if (category == ScreenerItemCategoryType.Criteria)
                                        {
                                            decimal cVal = _valueExtractor.ExtractValue(displayConfig, valueBars);
                                            item.DynamicIndicatorValues[memberKey] = cVal > 0m ? "Match" : "-";
                                        }
                                        else if (category == ScreenerItemCategoryType.Column && !readsFrameBars && !ScreenerCrossSectionalColumns.TryResolve(displayConfig, out _))
                                        {
                                            if (ScreenerRsRatingInspector.IsRsRatingColumn(displayConfig) && displayConfig.Offset > 0)
                                            {
                                                item.DynamicIndicatorValues[memberKey] = null;
                                            }
                                            else
                                            {
                                                string propName = config.ResolveLookupName() ?? config.DisplayName;

                                                var rawVal = item.GetRawValue(propName);
                                                if (rawVal is decimal dVal) item.DynamicIndicatorValues[memberKey] = dVal;
                                                else if (rawVal is double dbVal) item.DynamicIndicatorValues[memberKey] = (decimal)dbVal;
                                                else if (rawVal is float fVal) item.DynamicIndicatorValues[memberKey] = (decimal)fVal;
                                                else if (rawVal is int iVal) item.DynamicIndicatorValues[memberKey] = (decimal)iVal;
                                                else if (rawVal is long lVal) item.DynamicIndicatorValues[memberKey] = (decimal)lVal;
                                                else if (rawVal is string sVal) item.DynamicIndicatorValues[memberKey] = sVal;
                                                else item.DynamicIndicatorValues[memberKey] = null;
                                            }
                                        }
                                        else
                                        {
                                            if (category == ScreenerItemCategoryType.Indicator && IndicatorTimeframePolicy.RequiresCanonicalDaily(config.IndicatorType) && config.TimeFrame == TimeFrame.D1)
                                            {
                                                var whole = await _screenerService.LoadScreenerBarsAsync(symbol, TimeFrame.D1, barSelection, 0, scanCts.Token);
                                                valueBars = CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(valueBars, whole, TimeFrame.D1);
                                            }
                                            // The comparison bars the scan used (null when the condition names no comparison symbol): the value shown is the one the condition read.
                                            decimal? val = _valueExtractor.ExtractValueNullable(displayConfig, valueBars, default, secondary, symbol, evaluationContext);
                                            item.DynamicIndicatorValues[memberKey] = val;
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        System.Diagnostics.Debug.WriteLine($"[ScreenerViewModel] Failed to extract value for '{memberKey}' on symbol '{symbol}': {ex.Message}");
                                        item.DynamicIndicatorValues[memberKey] = null;
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogDebug(ex, "Error populating indicator columns for symbol {Symbol}", symbol);
                    }
                }

                scanCts.Token.ThrowIfCancellationRequested();
                items.Add(item);
            }

            if (comparisonFrames)
            {
                scanCts.Token.ThrowIfCancellationRequested();
                if (!CanPublishScanStatus()) return;
                ActiveColumns.Clear();
                foreach (var column in columns) ActiveColumns.Add(column);
                Results.Clear();
                foreach (var hit in hits) Results.Add(hit);
                ResultItems.Clear();
                foreach (var item in items) ResultItems.Add(item);
            }

            var counts = new Dictionary<int, int>();
            var registeredEntries = IndicatorRegistrationViewModel?.RegisteredEntries;
            if (registeredEntries != null)
            {
                for (int i = 0; i < registeredEntries.Count; i++)
                {
                    var entry = registeredEntries[i];
                    if (entry.IsEnabled)
                    {
                        counts[i] = condition.EntryMatchCounts.TryGetValue(entry, out int c) ? c : 0;
                    }
                }
            }

            UpdateCriteriaFlowItems(counts);

            scanCts.Token.ThrowIfCancellationRequested();
            StatusMessage = hits.Count > 0
                ? string.Format(LocalizationManager.Instance["Screener_Status_ScanComplete"], hits.Count)
                : LocalizationManager.Instance["Screener_Status_ScanCompleteNone"];
            if (framesResult is not null)
            {
                foreach (ScreenerFrameReport report in framesResult.Frames)
                {
                    StatusMessage += FrameNote(report);
                }
            }
        }
        catch (MissingScreenerComparisonsException ex)
        {
            if (CanPublishScanStatus())
                StatusMessage = ScreenerUnavailableText.Format(ScreenerUnavailableReason.ComparisonSymbolMissing, string.Join(", ", ex.Symbols));
        }
        catch (OperationCanceledException)
        {
            if (CanPublishScanStatus()) StatusMessage = "Scan canceled.";
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error occurred during screener scan execution.");
            if (CanPublishScanStatus()) StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
            // Dispose() may already have cancelled, disposed and cleared _cts while the scan was still running.
            scanCts.Dispose();
            if (ReferenceEquals(_cts, scanCts)) _cts = null;
            if (CanPublishScanStatus()) _ = ScheduleStatusResetAsync();
        }
    }

    private async Task ScheduleStatusResetAsync()
    {
        _statusResetCts?.Cancel();
        _statusResetCts = new CancellationTokenSource();
        var token = _statusResetCts.Token;

        try
        {
            await Task.Delay(5000, token);
            if (!token.IsCancellationRequested && !IsScanning && _savedFilterRefusal is null && _savedFilterPendingRequest == 0)
            {
                StatusMessage = "Ready to scan.";
            }
        }
        catch (TaskCanceledException)
        {
            // Ignored, cancelled by another scan starting or component disposing
        }
    }

    [RelayCommand]
    private void CancelScan()
    {
        if (_isDisposed) return;
        _cts?.Cancel();
    }


    public void UpdateCriteriaFlowItems(Dictionary<int, int>? counts = null)
    {
        var entries = IndicatorRegistrationViewModel?.RegisteredEntries;
        if (entries == null || entries.Count == 0)
        {
            CriteriaFlowItems.Clear();
            return;
        }

        while (CriteriaFlowItems.Count > entries.Count)
        {
            CriteriaFlowItems.RemoveAt(CriteriaFlowItems.Count - 1);
        }

        for (int i = 0; i < entries.Count; i++)
        {
            string label = IndexToLabel(i);
            entries[i].Label = label;

            int? count = (counts != null && counts.TryGetValue(i, out int val)) ? val : null;
            bool hasNext = i < entries.Count - 1;
            string opSymbol = entries[i].LogicalOperatorSymbol;

            if (i < CriteriaFlowItems.Count)
            {
                CriteriaFlowItems[i].Label = label;
                CriteriaFlowItems[i].MatchedCount = count;
                CriteriaFlowItems[i].HasNext = hasNext;
                CriteriaFlowItems[i].OperatorSymbol = opSymbol;
            }
            else
            {
                CriteriaFlowItems.Add(new CriteriaFlowItemViewModel
                {
                    Label = label,
                    MatchedCount = count,
                    HasNext = hasNext,
                    OperatorSymbol = opSymbol
                });
            }
        }
    }

    private static string IndexToLabel(int index)
    {
        if (index < 0) return string.Empty;
        string result = string.Empty;
        while (index >= 0)
        {
            result = (char)('A' + (index % 26)) + result;
            index = (index / 26) - 1;
        }
        return result;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        if (_watchlistManager != null)
        {
            _watchlistManager.WatchlistsChanged -= OnWatchlistsChanged;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;

        _statusResetCts?.Cancel();
        _statusResetCts?.Dispose();
        _statusResetCts = null;

        _targetSymbolsCts?.Cancel();
        _targetSymbolsCts?.Dispose();
        _targetSymbolsCts = null;

        foreach (ScreenerIndicatorEntry entry in _watchedEntries)
        {
            entry.PropertyChanged -= OnWatchedEntryChanged;
        }

        _watchedEntries.Clear();
        if (IndicatorRegistrationViewModel != null)
        {
            IndicatorRegistrationViewModel.RegisteredEntries.CollectionChanged -= OnRegisteredEntriesChanged;
        }

        IndicatorRegistrationViewModel?.Dispose();

        GC.SuppressFinalize(this);
    }
}
