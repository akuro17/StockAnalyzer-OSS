using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Core.Interfaces;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Utilities;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.Core.Services;
using System.Collections.Immutable;
using StockAnalyzer.Avalonia.Drawing;

namespace StockAnalyzer.Avalonia.ViewModels;

public enum DataWindowCategory
{
    MarketData,
    TechnicalIndicators,
    DrawingTools
}

public sealed record DataWindowCategoryItem(DataWindowCategory Category, string DisplayName);

public partial class DataWindowViewModel : ViewModelBase,
    IDisposable,
    IRecipient<CrosshairPositionChangedMessage>,
    IRecipient<IndicatorSettingsChangedMessage>,
    IRecipient<SingleIndicatorSettingsChangedMessage>,
    IRecipient<IndicatorResultsUpdatedMessage>
{
    private bool _isDisposed;
    private ChartViewModel _chartViewModel;

    private readonly List<DataWindowCategoryItem> _availableCategoriesList = new();
    public IReadOnlyList<DataWindowCategoryItem> AvailableCategories => _availableCategoriesList;

    [ObservableProperty]
    private DataWindowCategoryItem? _selectedCategory;

    public bool IsMarketDataSelected => SelectedCategory?.Category == DataWindowCategory.MarketData;
    public bool IsIndicatorsSelected => SelectedCategory?.Category == DataWindowCategory.TechnicalIndicators;
    public bool IsDrawingToolsSelected => SelectedCategory?.Category == DataWindowCategory.DrawingTools;

    partial void OnSelectedCategoryChanged(DataWindowCategoryItem? value)
    {
        if (value == null && _availableCategoriesList.Count > 0)
        {
            SelectedCategory = _availableCategoriesList[0];
            return;
        }

        OnPropertyChanged(nameof(IsMarketDataSelected));
        OnPropertyChanged(nameof(IsIndicatorsSelected));
        OnPropertyChanged(nameof(IsDrawingToolsSelected));
    }

    [RelayCommand]
    private void NavigatePreviousCategory()
    {
        if (_availableCategoriesList.Count == 0) return;
        int currentIndex = SelectedCategory != null ? _availableCategoriesList.IndexOf(SelectedCategory) : 0;
        if (currentIndex < 0) currentIndex = 0;
        int newIndex = (currentIndex - 1 + _availableCategoriesList.Count) % _availableCategoriesList.Count;
        SelectedCategory = _availableCategoriesList[newIndex];
    }

    [RelayCommand]
    private void NavigateNextCategory()
    {
        if (_availableCategoriesList.Count == 0) return;
        int currentIndex = SelectedCategory != null ? _availableCategoriesList.IndexOf(SelectedCategory) : 0;
        if (currentIndex < 0) currentIndex = 0;
        int newIndex = (currentIndex + 1) % _availableCategoriesList.Count;
        SelectedCategory = _availableCategoriesList[newIndex];
    }

    public string Symbol => string.IsNullOrWhiteSpace(_chartViewModel?.Symbol) ? "-" : _chartViewModel.Symbol;

    public void SetChartViewModel(ChartViewModel chartViewModel)
    {
        if (_chartViewModel != null)
        {
            _chartViewModel.PropertyChanged -= ChartViewModel_PropertyChanged;
            if (_chartViewModel.ObjectManager != null)
            {
                _chartViewModel.ObjectManager.Synced -= OnObjectManagerSynced;
                _chartViewModel.ObjectManager.Projections.Changed -= OnObjectManagerSynced;
            }
        }
        _chartViewModel = chartViewModel;
        InvalidateCache();
        _lastCrosshairData = null;
        if (_chartViewModel != null)
        {
            _chartViewModel.PropertyChanged += ChartViewModel_PropertyChanged;
            if (_chartViewModel.ObjectManager != null)
            {
                _chartViewModel.ObjectManager.Synced += OnObjectManagerSynced;
                _chartViewModel.ObjectManager.Projections.Changed += OnObjectManagerSynced;
            }
            UpdateComparisonColors(_chartViewModel.ThemeManager?.CurrentTheme?.IsDark ?? true);
            UpdatePropertiesInternal();
        }
        OnPropertyChanged(nameof(Symbol));
    }

    private void OnObjectManagerSynced()
    {
        _dispatcherService.Post(static vm => vm.UpdatePropertiesInternal(), this);
    }

    private void ChartViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChartViewModel.Symbol))
        {
            _dispatcherService.Post(static vm =>
            {
                vm.OnPropertyChanged(nameof(Symbol));
                vm.UpdatePropertiesInternal();
            }, this);
        }
        else if (e.PropertyName == nameof(ChartViewModel.ChartType) || e.PropertyName == nameof(ChartViewModel.HilbertDiagnosticsRevision)
            || e.PropertyName == nameof(ChartViewModel.SelectedTimeFrame) || e.PropertyName == nameof(ChartViewModel.IsSameAxisComparisonEnabled))
        {
            _dispatcherService.Post(static vm => vm.UpdatePropertiesInternal(), this);
        }
    }

    private System.Collections.Generic.IReadOnlyList<StockAnalyzer.Core.Models.CoreCandleData>? _cachedCandlesRef = null;
    private int _cachedLineCount = -1;
    private decimal _cachedMinMove = -1m;
    private ImmutableArray<StockAnalyzer.Core.Models.ThreeLineBreakBlock> _cachedBlocks = default;
    private readonly IndicatorColor[] _comparisonColors;

    // Cache fields for ZeroAllocation optimization
    private int _lastCrosshairCandleIndex = int.MinValue;
    private CoreCandleData? _lastCrosshairCandle = null;
    private ChartType? _lastChartType = null;
    private StockAnalyzer.Core.Models.Analysis.ReverseWatchCurvePoint? _lastRwPoint = null;
    private int _lastIndicatorCount = -1;
    private bool? _lastIsDark = null;
    private object? _lastResultsRef = null;
    private int _lastIndicatorViewStart = -1;
    private object? _lastIndicatorSnapshot = null;
    private CrosshairPositionData? _lastCrosshairData = null;


    [ObservableProperty]
    private string _dateText = string.Empty;

    [ObservableProperty]
    private string _openText = string.Empty;

    [ObservableProperty]
    private string _highText = string.Empty;

    [ObservableProperty]
    private string _lowText = string.Empty;

    [ObservableProperty]
    private string _closeText = string.Empty;

    [ObservableProperty]
    private string _volumeText = string.Empty;

    [ObservableProperty]
    private string _yesterdayChangeText = string.Empty;

    [ObservableProperty]
    private IndicatorColor _yesterdayChangeColor;

    [ObservableProperty]
    private string _yesterdayChangeRatioText = string.Empty;

    [ObservableProperty]
    private IndicatorColor _yesterdayChangeRatioColor;

    [ObservableProperty]
    private string _kagiReversalText = string.Empty;

    [ObservableProperty]
    private string _threeLineBreakReversalText = string.Empty;

    [ObservableProperty]
    private string _threeLineBreakCountText = string.Empty;

    [ObservableProperty]
    private string _renkoCountText = string.Empty;

    [ObservableProperty]
    private string _renkoReversalText = string.Empty;

    [ObservableProperty]
    private string _renkoUpdateText = string.Empty;

    [ObservableProperty]
    private string _pointAndFigureCountText = string.Empty;

    /// <summary>Point and Figure: the price at which the hovered column reverses (see <see cref="PointAndFigureLevels"/>); empty when it is not defined.</summary>
    [ObservableProperty]
    private string _pointAndFigureReversalText = string.Empty;

    /// <summary>Point and Figure: the price of the next box of the hovered column (see <see cref="PointAndFigureLevels"/>); empty when it is not defined.</summary>
    [ObservableProperty]
    private string _pointAndFigureUpdateText = string.Empty;

    /// <summary>Kagi: the price a close has to reach to reverse the hovered column (see <see cref="KagiLevels"/>); empty when it is not defined. <see cref="KagiReversalText"/> is the Move row, not this one.</summary>
    [ObservableProperty]
    private string _kagiReversalPriceText = string.Empty;

    /// <summary>Date the current trend was confirmed (Renko, Point and Figure, Kagi, Three Line Break); empty when there is none.</summary>
    [ObservableProperty]
    private string _trendReversalDateText = string.Empty;

    /// <summary>Date of the last update of the described element (same charts).</summary>
    [ObservableProperty]
    private string _trendUpdateDateText = string.Empty;

    /// <summary>Calendar days from the reversal date to the update date (same charts).</summary>
    [ObservableProperty]
    private string _trendDaysText = string.Empty;

    [ObservableProperty]
    private string _reverseWatchValueText = string.Empty;

    [ObservableProperty]
    private string _reverseWatchVolumeText = string.Empty;

    [ObservableProperty]
    private bool _isOpenVisible = true;

    [ObservableProperty]
    private bool _isHighVisible = true;

    [ObservableProperty]
    private bool _isLowVisible = true;

    [ObservableProperty]
    private bool _isCloseVisible = true;

    [ObservableProperty]
    private bool _isVolumeVisible = true;

    [ObservableProperty]
    private string _indicatorSectionTitle = "Indicators";

    [ObservableProperty]
    private string _drawingSectionTitle = "Drawing Tools";

    public ObservableCollection<DataWindowItemViewModel> IndicatorItems { get; } = new();

    public ObservableCollection<DataWindowItemViewModel> DrawingItems { get; } = new();

    public bool HasItems => IndicatorItems.Count > 0 || DrawingItems.Count > 0;

    // Comparison Floating Tooltip (FR-39-15)
    [ObservableProperty]
    private bool _isComparisonTooltipVisible = false;

    [ObservableProperty]
    private double _tooltipLeft = 0;

    [ObservableProperty]
    private double _tooltipTop = 0;

    [ObservableProperty]
    private string _tooltipDateText = string.Empty;

    public ObservableCollection<ComparisonTooltipItemViewModel> ComparisonTooltipItems { get; } = new();

    private readonly IMessenger _messenger;
    private bool _isSyncing = false;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILocalizationService _localizationService;

    private class DesignTimeLocalizationService : ILocalizationService
    {
        public string GetString(string key)
        {
            try
            {
                var localized = LocalizationManager.Instance[key];
                if (!string.IsNullOrEmpty(localized)) return localized;
            }
            catch { }
            return key;
        }
    }

    public DataWindowViewModel(ChartViewModel chartViewModel) : this(chartViewModel, chartViewModel.Messenger, chartViewModel.DispatcherService, null)
    {
    }

    public DataWindowViewModel(ChartViewModel chartViewModel, IMessenger messenger, IDispatcherService dispatcherService) : this(chartViewModel, messenger, dispatcherService, null)
    {
    }

    /// <summary>The localiser as a delegate created ONCE: an instance method group (<c>_localizationService.GetString</c>) would allocate a new delegate at every hover.</summary>
    private readonly Func<string, string> _localize;

    public DataWindowViewModel(ChartViewModel chartViewModel, IMessenger messenger, IDispatcherService dispatcherService, ILocalizationService? localizationService)
    {
        _chartViewModel = chartViewModel;
        _messenger = messenger;
        _dispatcherService = dispatcherService;
        _localizationService = localizationService ?? new DesignTimeLocalizationService();
        _localize = _localizationService.GetString;

        _indicatorSectionTitle = _localizationService.GetString("DataWindow_Section_Indicators");
        var localizedDrawingTitle = _localizationService.GetString("DataWindow_Section_Drawings");
        // A missing key resolves to "[key]" (LocalizationManager.Get), not the bare key, so the
        // "unresolved" test must compare against that bracketed sentinel before falling back.
        _drawingSectionTitle = (!string.IsNullOrEmpty(localizedDrawingTitle) && localizedDrawingTitle != "[DataWindow_Section_Drawings]")
            ? localizedDrawingTitle
            : "Drawing Tools";

        if (_chartViewModel != null)
        {
            _chartViewModel.PropertyChanged += ChartViewModel_PropertyChanged;
            if (_chartViewModel.ObjectManager != null)
            {
                _chartViewModel.ObjectManager.Synced += OnObjectManagerSynced;
                _chartViewModel.ObjectManager.Projections.Changed += OnObjectManagerSynced;
            }
        }

        // Pre-allocate comparison colors (12 colors)
        _comparisonColors = new IndicatorColor[ChartColorPalette.PaletteSize];
        for (int i = 0; i < _comparisonColors.Length; i++)
        {
            _comparisonColors[i] = new IndicatorColor(0, 0, 0, 0); // Transparent placeholder
        }
        UpdateComparisonColors(_chartViewModel!.ThemeManager?.CurrentTheme?.IsDark ?? true);

        InitializeCategories();

        _messenger.Register<DataWindowViewModel, CrosshairPositionChangedMessage>(this, (r, m) => r.Receive(m));
        _messenger.Register<DataWindowViewModel, IndicatorSettingsChangedMessage>(this, (r, m) => r.Receive(m));
        _messenger.Register<DataWindowViewModel, SingleIndicatorSettingsChangedMessage>(this, (r, m) => r.Receive(m));
        _messenger.Register<DataWindowViewModel, IndicatorResultsUpdatedMessage>(this, (r, m) => r.UpdatePropertiesInternal());

        // Initial update
        UpdatePropertiesInternal();
    }

    // For design time support
    public DataWindowViewModel()
    {
        _chartViewModel = new ChartViewModel();
        _messenger = WeakReferenceMessenger.Default;
        _dispatcherService = new NullDispatcherService(); // Fix CS8618
        _localizationService = new DesignTimeLocalizationService();

        InitializeCategories();

        _comparisonColors = new IndicatorColor[ChartColorPalette.PaletteSize];
        for (int i = 0; i < _comparisonColors.Length; i++)
        {
            _comparisonColors[i] = new IndicatorColor(0, 0, 0, 0);
        }
    }

    private void InitializeCategories()
    {
        _availableCategoriesList.Clear();
        _availableCategoriesList.Add(new DataWindowCategoryItem(DataWindowCategory.MarketData, GetLocalizedCategoryTitle("DataWindow_Category_MarketData", "Market Data")));
        _availableCategoriesList.Add(new DataWindowCategoryItem(DataWindowCategory.TechnicalIndicators, GetLocalizedCategoryTitle("DataWindow_Category_Indicators", "Technical Indicators")));
        _availableCategoriesList.Add(new DataWindowCategoryItem(DataWindowCategory.DrawingTools, GetLocalizedCategoryTitle("DataWindow_Category_Drawings", "Drawing Tools")));
        _selectedCategory = _availableCategoriesList[0];
    }

    private string GetLocalizedCategoryTitle(string key, string fallback)
    {
        var localized = _localizationService.GetString(key);
        if (string.IsNullOrWhiteSpace(localized) || (localized.StartsWith('[') && localized.EndsWith(']')))
        {
            return fallback;
        }
        return localized;
    }

    private class NullDispatcherService : IDispatcherService
    {
        public void Post(Action action) => action();
        public void Post<T>(Action<T> action, T state) => action(state);
        public Task PostAsync(Func<Task> action) => action();
        public Task PostAsync<TState>(Func<TState, Task> action, TState state) => action(state);
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
    }


    private void UpdatePropertiesInternal()
    {
        var candles = _chartViewModel.Candles;
        if (candles == null) return;

        // Preferred: Use the last crosshair candle if it's still in the current collection
        CoreCandleData? candle = _lastCrosshairCandle;
        int index = _lastCrosshairCandleIndex;
        bool isHovering = candle != null && index >= 0 && index < candles.Count;
        int hoveredPosition = index;   // position inside the visible window, as sent by the crosshair

        // Fallback: If no crosshair or collection changed, use latest candle
        if (!isHovering)
        {
            if (candles.Count > 0)
            {
                index = candles.Count - 1;
                candle = candles[index];
            }
            else
            {
                candle = null;
                index = -1;
            }
        }

        UpdateBasicProperties(isHovering ? candle : null, isHovering, hoveredPosition);
        UpdateTrendDates(isHovering, hoveredPosition);
        UpdateSpecializedProperties(ResolveConvertedIndex(isHovering, hoveredPosition), isHovering ? candle : null);
        UpdateIndicatorItemsForPublication();
        UpdateDrawingItems(candle);
        OnPropertyChanged(nameof(HasItems));

        if (_chartViewModel.ChartType == ChartType.RelativePerformance && index >= 0)
        {
            UpdateRelativePerformanceItems(index);
        }
    }

    public void Receive(IndicatorSettingsChangedMessage message) => InvalidateCache();
    public void Receive(SingleIndicatorSettingsChangedMessage message)
    {
        InvalidateCache();
        // Update items immediately to reflect metadata/color changes without waiting for calculation
        UpdateIndicatorItemsForPublication();
    }

    [RelayCommand]
    private void ToggleVisibility(DataWindowItemViewModel? item)
    {
        if (item?.AssociateId == null) return;

        var indicator = _chartViewModel.Indicators.FirstOrDefault(i => i.Id == item.AssociateId);
        if (indicator == null)
        {
            ToggleGroupVisibility(item);
            return;
        }

        bool newState = item.IsEnabled;
        if (indicator.IsEnabled != newState)
        {
            indicator.IsEnabled = newState;
            // Clone with MathematicalVersion = 0 to ensure visual-only fast-path.
            // Sending the live indicator directly would cause MainWindowVM to enter
            // the math-change branch if MathematicalVersion > 0 from prior edits,
            // leading to destructive recalculation and permanent hiding.
            var clone = indicator.Clone();
            clone.Id = indicator.Id; // Preserve original ID for matching
            clone.MathematicalVersion = 0; // Force visual-only path
            clone.IsEnabled = newState;
            _messenger.Send(new SingleIndicatorSettingsChangedMessage(clone));
        }
    }

    [RelayCommand]
    private void ToggleGroupVisibility(DataWindowItemViewModel? item)
    {
        if (item?.AssociateId == null) return;
        string typeName = item.AssociateId;

        bool isGuid = Guid.TryParse(typeName, out _);
        var indicatorsInGroup = _chartViewModel.Indicators
            .Where(i => (isGuid && i.Id == typeName) || (!isGuid && (i.TypeEnum?.ToString() == typeName || i.TypeEnum?.GetDescription() == typeName)))
            .ToList();

        if (indicatorsInGroup.Count == 0) return;

        bool targetState = item.IsEnabled;
        bool changed = false;

        foreach (var indicator in indicatorsInGroup)
        {
            if (indicator.IsEnabled != targetState)
            {
                indicator.IsEnabled = targetState;
                changed = true;
            }
        }

        // Sync ViewModel state for immediate feedback
        if (changed)
        {
            _isSyncing = true;
            try
            {
                SyncViewModelsToIndicators(indicatorsInGroup);
            }
            finally
            {
                _isSyncing = false;
            }

            // Send individual visual-only messages to avoid destructive Clear/Add in MainWindowVM
            foreach (var indicator in indicatorsInGroup)
            {
                var clone = indicator.Clone();
                clone.Id = indicator.Id;
                clone.MathematicalVersion = 0; // Force visual-only path
                _messenger.Send(new SingleIndicatorSettingsChangedMessage(clone));
            }
        }
    }

    private void Item_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_isSyncing) return;

        if (e.PropertyName == nameof(DataWindowItemViewModel.IsEnabled))
        {
            if (sender is DataWindowItemViewModel item)
            {
                if (item.AssociateId != null)
                {
                    var indicator = _chartViewModel.Indicators.FirstOrDefault(i => i.Id == item.AssociateId);
                    if (indicator != null) ToggleVisibility(item);
                    else ToggleGroupVisibility(item);
                }
            }
        }
    }

    [RelayCommand]
    private void ToggleGroupAllOn(DataWindowItemViewModel? item) => ToggleGroupAll(item, true);

    [RelayCommand]
    private void ToggleGroupAllOff(DataWindowItemViewModel? item) => ToggleGroupAll(item, false);

    private void ToggleGroupAll(DataWindowItemViewModel? item, bool targetState)
    {
        if (item?.AssociateId == null) return;
        string typeName = item.AssociateId;

        bool isGuid = Guid.TryParse(typeName, out _);
        var indicatorsInGroup = _chartViewModel.Indicators
            .Where(i => (isGuid && i.Id == typeName) || (!isGuid && (i.TypeEnum?.ToString() == typeName || i.TypeEnum?.GetDescription() == typeName)))
            .ToList();

        if (indicatorsInGroup.Count == 0) return;

        bool changed = false;
        foreach (var indicator in indicatorsInGroup)
        {
            if (indicator.IsEnabled != targetState)
            {
                indicator.IsEnabled = targetState;
                changed = true;
            }
        }

        if (changed)
        {
            SyncViewModelsToIndicators(indicatorsInGroup);

            // Send individual visual-only messages to avoid destructive Clear/Add in MainWindowVM
            foreach (var indicator in indicatorsInGroup)
            {
                var clone = indicator.Clone();
                clone.Id = indicator.Id;
                clone.MathematicalVersion = 0; // Force visual-only path
                _messenger.Send(new SingleIndicatorSettingsChangedMessage(clone));
            }
        }
    }

    [RelayCommand]
    private void OpenSettings(DataWindowItemViewModel? item)
    {
        if (item?.AssociateId == null) return;

        // Specification: Don't open settings for parent headers of a single-indicator group
        if (item.HasChildren && item.Children.Count <= 1) return;

        var indicator = _chartViewModel.Indicators.FirstOrDefault(i => i.Id == item.AssociateId);
        if (indicator != null)
        {
            _messenger.Send(new StockAnalyzer.Avalonia.Common.OpenIndicatorPropertiesMessage(indicator));
        }
    }

    private void SyncViewModelsToIndicators(System.Collections.Generic.List<CoreIndicatorSettings> indicators)
    {
        if (indicators == null || indicators.Count == 0) return;
        var ids = new System.Collections.Generic.HashSet<string>(indicators.Select(i => i.Id));

        foreach (var item in IndicatorItems)
        {
            if (item.AssociateId != null && ids.Contains(item.AssociateId))
            {
                item.IsEnabled = indicators.First(ind => ind.Id == item.AssociateId).IsEnabled;
            }
            foreach (var child in item.Children)
            {
                if (child.AssociateId != null && ids.Contains(child.AssociateId))
                {
                    child.IsEnabled = indicators.First(ind => ind.Id == child.AssociateId).IsEnabled;
                }
            }
        }
    }

    private void UpdateComparisonColors(bool isDark)
    {
        if (_lastIsDark == isDark) return;
        _lastIsDark = isDark;

        for (int i = 0; i < _comparisonColors.Length; i++)
        {
            _comparisonColors[i] = ChartColorPalette.Get(i, isDark);
        }
    }

    private void InvalidateCache()
    {
        _lastCrosshairCandleIndex = int.MinValue;
        _lastCrosshairCandle = null;
        _lastChartType = null;
        _lastRwPoint = null;
        _lastIndicatorCount = -1;
        _lastResultsRef = null;
    }

    public void Receive(CrosshairPositionChangedMessage message)
    {
        _dispatcherService.Post(static state =>
        {
            var vm = state.Vm;
            var data = state.Msg.Value;
            if (data == null) return;

            // Update Floating Tooltip (FR-39-15)
            vm.UpdateFloatingTooltip(data);

            // ZeroAllocation Optimization: Prevent continuous string allocation on mouse hover
            vm._lastCrosshairData = data;
            bool isReverseWatch = vm._chartViewModel.ChartType == ChartType.ReverseWatch;
            int currentIndicatorCount = vm._chartViewModel.Indicators?.Count ?? 0;
            var currentResults = vm._chartViewModel.IndicatorResults;

            if (isReverseWatch)
            {
                if (vm._lastChartType == ChartType.ReverseWatch &&
                    Equals(vm._lastRwPoint, data.ReverseWatchPoint) &&
                    vm._lastIndicatorCount == currentIndicatorCount &&
                    ReferenceEquals(vm._lastResultsRef, currentResults))
                {
                    return; // State unchanged, skip allocations
                }
                vm._lastChartType = ChartType.ReverseWatch;
                vm._lastRwPoint = data.ReverseWatchPoint;
                vm._lastIndicatorCount = currentIndicatorCount;
                vm._lastResultsRef = currentResults;
            }
            else
            {
                if (vm._lastChartType == vm._chartViewModel.ChartType &&
                    vm._lastIndicatorViewStart == vm._chartViewModel.VisibleStartIndex &&
                    ReferenceEquals(vm._lastIndicatorSnapshot, vm._chartViewModel.CurrentSnapshot) &&
                    vm._lastCrosshairCandleIndex == data.CandleIndex &&
                    Equals(vm._lastCrosshairCandle, data.HoveredCandle) &&
                    vm._lastIndicatorCount == currentIndicatorCount &&
                    ReferenceEquals(vm._lastResultsRef, currentResults))
                {
                    return; // State unchanged, skip allocations
                }
                vm._lastChartType = vm._chartViewModel.ChartType;
                vm._lastIndicatorViewStart = vm._chartViewModel.VisibleStartIndex;
                vm._lastIndicatorSnapshot = vm._chartViewModel.CurrentSnapshot;
                vm._lastCrosshairCandleIndex = data.CandleIndex;
                vm._lastCrosshairCandle = data.HoveredCandle;
                vm._lastIndicatorCount = currentIndicatorCount;
                vm._lastResultsRef = currentResults;
            }

            if (data.ReverseWatchPoint != null)
            {
                vm._lastRwPoint = data.ReverseWatchPoint;
            }
            else if (vm._chartViewModel.ChartType == ChartType.ReverseWatch)
            {
                // FALLBACK to latest calculated point if not hovering
                vm._lastRwPoint = vm._chartViewModel.LatestReverseWatchPoint;
            }
            else
            {
                vm._lastRwPoint = null;
            }

            vm.UpdateBasicProperties(data.HoveredCandle, data.HoveredCandle != null, data.CandleIndex);
            vm.UpdateTrendDates(data.HoveredCandle != null, data.CandleIndex);

            if (vm._chartViewModel.ChartType == ChartType.RelativePerformance)
            {
                vm.IsOpenVisible = false;
                vm.IsHighVisible = false;
                vm.IsLowVisible = false;
                vm.IsCloseVisible = false;
                vm.IsVolumeVisible = false;

                // Ensure colors are correct for current theme even if floating tooltip is disabled
                vm.UpdateComparisonColors(vm._chartViewModel.ThemeManager?.CurrentTheme?.IsDark ?? true);
                vm.UpdateRelativePerformanceItems(data.CandleIndex);
                return;
            }

            if (vm._chartViewModel.ChartType == ChartType.ReverseWatch)
            {
                if (data.ReverseWatchPoint != null)
                {
                    vm.DateText = DisplayFormat.Date(data.ReverseWatchPoint.Date);
                    vm.ReverseWatchValueText = DisplayFormat.Price(data.ReverseWatchPoint.PriceAverage);
                    vm.ReverseWatchVolumeText = DisplayFormat.Volume(data.ReverseWatchPoint.VolumeAverage);
                }
                else
                {
                    vm.DateText = string.Empty;
                    vm.ReverseWatchValueText = string.Empty;
                    vm.ReverseWatchVolumeText = string.Empty;
                }

                vm.IsHighVisible = false;
                vm.IsLowVisible = false;
                vm.IsOpenVisible = false;
                vm.IsCloseVisible = false;
                vm.IsVolumeVisible = false;

                vm.OpenText = string.Empty;
                vm.HighText = string.Empty;
                vm.LowText = string.Empty;
                vm.CloseText = string.Empty;
                vm.VolumeText = string.Empty;
                vm.KagiReversalText = string.Empty;
                vm.ThreeLineBreakReversalText = string.Empty;
                vm.ThreeLineBreakCountText = string.Empty;
                vm.RenkoCountText = string.Empty;
                vm.RenkoReversalText = string.Empty;
                vm.RenkoUpdateText = string.Empty;
                vm.PointAndFigureCountText = string.Empty;
                vm.PointAndFigureReversalText = string.Empty;
                vm.PointAndFigureUpdateText = string.Empty;
                vm.KagiReversalPriceText = string.Empty;
                vm.IndicatorSectionTitle = vm._localizationService.GetString("DataWindow_Section_ReverseWatch");
                return;
            }

            // If we reach here, data.HoveredCandle is not null (handled by UpdateBasicProperties)
            // and it's not ReverseWatch or RelativePerformance.
            // Basic properties are already set by UpdateBasicProperties.

            int globalIndex = vm.ResolveConvertedIndex(data.HoveredCandle != null, data.CandleIndex);
            vm.UpdateSpecializedProperties(globalIndex, data.HoveredCandle);

            vm.UpdateIndicatorItems(vm._chartViewModel.Indicators, vm._chartViewModel.IndicatorResults ?? new Dictionary<string, IIndicatorResult>());
            vm.UpdateDrawingItems(data.HoveredCandle);
            vm.OnPropertyChanged(nameof(HasItems));
        }, (Vm: this, Msg: message));
    }


    private void UpdateBasicProperties(CoreCandleData? candle, bool isHovering, int hoveredPosition)
    {
        var candles = _chartViewModel.Candles;
        var drawn = GetDrawnSeries();
        int globalIndex = -1;
        decimal? previousClose = null;
        decimal? changeClose = null;

        if (drawn != null)
        {
            // A chart that is not a time series draws a converted series: the rows describe its hovered element (start of the visible window + hovered
            // position) or, without a hover, its newest element, and the change is taken from the element before it. The loaded candles are another series.
            int drawnIndex = ResolveIndexIn(drawn.Count, isHovering, hoveredPosition);
            candle = drawn[drawnIndex];

            if (_chartViewModel.ChartType == ChartType.Kagi)
            {
                // The unit of a Kagi chart is the column, not the segment: the change is the signed move of the column, as the Move row is its absolute value.
                var (columnStart, columnEnd) = StockAnalyzer.Core.Utilities.KagiColumns.ColumnBounds(drawn, drawnIndex);
                previousClose = drawn[columnStart].Open;
                changeClose = drawn[columnEnd].Close;
            }
            else if (drawnIndex > 0)
            {
                previousClose = drawn[drawnIndex - 1].Close;
            }
        }
        else if (candle == null)
        {
            // Feature: Use latest candle if not hovering
            if (candles != null && candles.Count > 0)
            {
                globalIndex = candles.Count - 1;
                candle = candles[globalIndex];
            }
            else
            {
                ClearPanelProperties();
                return;
            }
        }
        else
        {
            // Try to find the exact index if possible
            if (_lastCrosshairData != null && _lastCrosshairData.CandleIndex >= 0)
            {
                globalIndex = _chartViewModel.VisibleStartIndex + _lastCrosshairData.CandleIndex;
                if (globalIndex >= (candles?.Count ?? 0))
                {
                    globalIndex = (candles?.Count ?? 1) - 1;
                }
            }
            else if (candles != null)
            {
                // Fallback: finding the index
                globalIndex = -1;
                for (int i = 0; i < candles.Count; i++)
                {
                    if (candles[i].Timestamp == candle.Timestamp)
                    {
                        globalIndex = i;
                        break;
                    }
                }
            }
        }

        IsOpenVisible = true;
        IsHighVisible = true;
        IsLowVisible = true;
        IsCloseVisible = true;
        IsVolumeVisible = true;

        DateText = DisplayFormat.Timestamp(candle.Timestamp);

        OpenText = DisplayFormat.Price(candle.Open);
        HighText = DisplayFormat.Price(candle.High);
        LowText = DisplayFormat.Price(candle.Low);
        CloseText = DisplayFormat.Price(candle.Close);
        VolumeText = DisplayFormat.Volume(candle.Volume);

        if (drawn == null && candles != null && globalIndex > 0 && globalIndex < candles.Count)
        {
            previousClose = candles[globalIndex - 1].Close;
        }

        if (previousClose.HasValue)
        {
            var change = PriceChange.FromCloses(changeClose ?? candle.Close, previousClose.Value);
            var diff = change.Amount;
            var ratio = change.Percent;
            YesterdayChangeText = DisplayFormat.ChangeAmount(diff);
            YesterdayChangeRatioText = DisplayFormat.ChangeRatio(ratio);
            var theme = _chartViewModel.ThemeManager.CurrentTheme;
            YesterdayChangeColor = diff > 0 ? theme.SemanticPlus : (diff < 0 ? theme.SemanticMinus : theme.SemanticNeutral);
            YesterdayChangeRatioColor = YesterdayChangeColor;
        }
        else
        {
            YesterdayChangeText = string.Empty;
            YesterdayChangeRatioText = string.Empty;
        }

        // WebAI: Use the latest/hovered point for Reverse Watch texts
        if (_lastRwPoint != null)
        {
            ReverseWatchValueText = DisplayFormat.Price(_lastRwPoint.PriceAverage);
            ReverseWatchVolumeText = DisplayFormat.Volume(_lastRwPoint.VolumeAverage);

            // If in Reverse Watch mode, the OHLCV relative to the point should be shown
            DateText = DisplayFormat.Date(_lastRwPoint.Date);
            OpenText = DisplayFormat.Price(_lastRwPoint.Open);
            HighText = DisplayFormat.Price(_lastRwPoint.High);
            LowText = DisplayFormat.Price(_lastRwPoint.Low);
            CloseText = DisplayFormat.Price(_lastRwPoint.Close);
            VolumeText = DisplayFormat.Volume(_lastRwPoint.Volume);
            YesterdayChangeText = string.Empty;
            YesterdayChangeRatioText = string.Empty;
        }
    }

    private void ClearPanelProperties()
    {
        DateText = string.Empty;
        OpenText = string.Empty;
        HighText = string.Empty;
        LowText = string.Empty;
        CloseText = string.Empty;
        VolumeText = string.Empty;
        YesterdayChangeText = string.Empty;
        YesterdayChangeRatioText = string.Empty;
        KagiReversalText = string.Empty;
        ThreeLineBreakReversalText = string.Empty;
        ThreeLineBreakCountText = string.Empty;
        RenkoCountText = string.Empty;
        RenkoReversalText = string.Empty;
        RenkoUpdateText = string.Empty;
        PointAndFigureCountText = string.Empty;
        PointAndFigureReversalText = string.Empty;
        PointAndFigureUpdateText = string.Empty;
        KagiReversalPriceText = string.Empty;
        ReverseWatchValueText = string.Empty;
        ReverseWatchVolumeText = string.Empty;

        IsOpenVisible = true;
        IsHighVisible = true;
        IsLowVisible = true;
        IsCloseVisible = true;
        IsVolumeVisible = true;
    }

    public void Receive(IndicatorResultsUpdatedMessage message)
    {
        _dispatcherService.Post(static vm =>
        {
            vm.UpdateIndicatorItems(vm._chartViewModel.Indicators, vm._chartViewModel.IndicatorResults);
        }, this);
    }

    private abstract class IndicatorDisplayEntry
    {
        public bool IsOverlay { get; init; }
        public string? OverlayPanelId { get; init; }
        public abstract string SortKey { get; }
        public abstract void Render(DataWindowViewModel vm, ref int itemIndex, int lookupIndex);
    }

    private sealed class IndependentIndicatorEntry : IndicatorDisplayEntry
    {
        public CoreIndicatorSettings Settings { get; init; } = null!;
        public IIndicatorResult? Result { get; init; }
        public int ResultIndex { get; init; }
        public List<string> ValidSeries { get; init; } = new();
        public string BaseName { get; init; } = string.Empty;

        public override string SortKey => string.IsNullOrEmpty(Settings.ShortDisplayName)
            ? (string.IsNullOrEmpty(Settings.DisplayName) ? BaseName : Settings.DisplayName)
            : Settings.ShortDisplayName;

        public override void Render(DataWindowViewModel vm, ref int itemIndex, int lookupIndex)
        {
            lookupIndex = ResultIndex;
            string indicatorName = Settings.ShortDisplayName;
            if (string.IsNullOrEmpty(indicatorName)) indicatorName = Settings.DisplayName;

            bool isFolder = (Settings.SeriesColors?.Count ?? 0) > 1 || ValidSeries.Count > 1;

            if (isFolder)
            {
                var parentColor = Settings.Color;
                var parentItem = vm.UpdateOrAddItem(itemIndex++, indicatorName, string.Empty, parentColor, true, false);

                parentItem.IsEnabled = Settings.IsEnabled;
                parentItem.AssociateId = Settings.Id;

                int childIndex = 0;
                foreach (var seriesName in ValidSeries)
                {
                    decimal? val = null;
                    string label = string.Empty;
                    var childColor = parentColor;

                    var colorConfig = Settings.SeriesColors?.FirstOrDefault(c => c.TargetSeries.Contains(seriesName));
                    if (colorConfig != null)
                    {
                        childColor = colorConfig.Color;
                        if (!string.IsNullOrEmpty(colorConfig.DisplayName))
                        {
                            label = colorConfig.DisplayName;
                        }
                    }

                    if (Result != null)
                    {
                        var series = Result.GetSeries(seriesName);
                        val = (series != null && lookupIndex >= 0 && lookupIndex < series.Count) ? series[lookupIndex] : null;

                        if (string.IsNullOrEmpty(label))
                        {
                            label = Result.SeriesLabels.TryGetValue(seriesName, out var cachedLabel)
                                ? cachedLabel
                                : (seriesName == "Main" ? BaseName : seriesName);
                        }
                    }
                    else if (string.IsNullOrEmpty(label))
                    {
                        label = seriesName == "Main" ? BaseName : seriesName;
                    }

                    if (label == "FFT Cycle Period")
                    {
                        label = "FFT Cycle";
                    }

                    if (seriesName == "OptimalLag")
                    {
                        label = "Optimal Lag";
                        childColor = IndicatorDefaultConstants.CrossCorrelationLagColor;
                    }

                    if (Settings.TypeEnum == IndicatorType.Donchian)
                    {
                        if (seriesName == "Main" || seriesName == "MiddleLine")
                        {
                            if (string.IsNullOrEmpty(colorConfig?.DisplayName)) label = "Middle Line";
                        }
                        else if (seriesName == "UpperBand")
                        {
                            if (string.IsNullOrEmpty(colorConfig?.DisplayName)) label = "Upper Band";
                        }
                        else if (seriesName == "LowerBand")
                        {
                            if (string.IsNullOrEmpty(colorConfig?.DisplayName)) label = "Lower Band";
                        }
                        else if (seriesName == "Position")
                        {
                            label = "Position";
                            childColor = parentColor;
                        }
                    }

                    var childItem = vm.UpdateOrAddChildItem(parentItem, childIndex++, label, val, childColor, false);
                    childItem.IsEnabled = Settings.IsEnabled;
                    childItem.AssociateId = Settings.Id;
                    childItem.ShowCheckbox = false;
                    childItem.OpenSettingsCommand = vm.OpenSettingsCommand;
                }

                childIndex = vm.RenderExtremeRows(parentItem, childIndex, Settings, Result, lookupIndex, string.Empty);
                var folderPeriods = EffectiveDynamicPeriodDisplay.Resolve(Settings.DynamicPeriodIndicatorId, Result);
                if (folderPeriods != null)
                {
                    var periodChild = vm.UpdateOrAddChildItem(parentItem, childIndex++, EffectivePeriodText.Label(vm._localize),
                        EffectivePeriodText.Format(folderPeriods, lookupIndex, vm._localize), parentColor, false);
                    periodChild.IsEnabled = Settings.IsEnabled;
                    periodChild.AssociateId = Settings.Id;
                    periodChild.ShowCheckbox = false;
                }

                while (parentItem.Children.Count > childIndex)
                {
                    var removed = parentItem.Children[parentItem.Children.Count - 1];
                    removed.PropertyChanged -= vm.Item_PropertyChanged;
                    parentItem.Children.RemoveAt(parentItem.Children.Count - 1);
                }
                vm.CompleteHilbertSuffix(parentItem, childIndex, Settings, Result, lookupIndex);
            }
            else
            {
                decimal? val = null;
                if (Result != null && ValidSeries.Count == 1)
                {
                    var series = Result.GetSeries(ValidSeries[0]);
                    val = (series != null && lookupIndex >= 0 && lookupIndex < series.Count) ? series[lookupIndex] : null;
                }
                else if (Result != null)
                {
                    var series = Result.MainValues;
                    val = (series != null && lookupIndex >= 0 && lookupIndex < series.Count) ? series[lookupIndex] : null;
                }

                var c = Settings.Color;
                var item = vm.UpdateOrAddItem(itemIndex++, indicatorName, val.HasValue ? DisplayFormat.Price(val.Value) : "N/A", c, false, false);
                item.OpenSettingsCommand = vm.OpenSettingsCommand;

                item.IsEnabled = Settings.IsEnabled;
                item.AssociateId = Settings.Id;

                var singlePeriods = EffectiveDynamicPeriodDisplay.Resolve(Settings.DynamicPeriodIndicatorId, Result);
                if (singlePeriods != null)
                {
                    var periodItem = vm.UpdateOrAddItem(itemIndex++, $"{indicatorName} {EffectivePeriodText.Label(vm._localize)}",
                        EffectivePeriodText.Format(singlePeriods, lookupIndex, vm._localize), c, false, false, false);
                    periodItem.IsEnabled = Settings.IsEnabled;
                    periodItem.AssociateId = Settings.Id;
                    periodItem.OpenSettingsCommand = vm.OpenSettingsCommand;
                }
            }
        }
    }

    private sealed class GroupedIndicatorEntry : IndicatorDisplayEntry
    {
        public string TypeName { get; init; } = string.Empty;
        public List<(CoreIndicatorSettings Settings, IIndicatorResult Result, List<string> ValidSeries, int ResultIndex)> Items { get; init; } = new();

        public override string SortKey => TypeName;

        public override void Render(DataWindowViewModel vm, ref int itemIndex, int lookupIndex)
        {
            if (Items.Count == 0) return;

            // Sort indicators inside group alphabetically by ShortDisplayName / DisplayName
            Items.Sort(s_groupedItemComparison);

            var firstInd = Items[0].Settings;
            var parentColor = firstInd.Color;
            var parentItem = vm.UpdateOrAddItem(itemIndex++, TypeName, string.Empty, parentColor, true, false);

            parentItem.IsEnabled = Items.Any(g => g.Settings.IsEnabled);
            parentItem.AssociateId = TypeName;

            int childIndex = 0;
            foreach (var (indicator, result, validSeries, resultIndex) in Items)
            {
                lookupIndex = resultIndex;
                decimal? val = null;
                if (result != null && validSeries != null && validSeries.Count > 0)
                {
                    var series = result.GetSeries(validSeries[0]);
                    val = (series != null && lookupIndex >= 0 && lookupIndex < series.Count) ? series[lookupIndex] : null;
                }

                indicator.UpdateDisplayName();
                string displayLabel = indicator.ShortDisplayName;
                if (string.IsNullOrEmpty(displayLabel)) displayLabel = indicator.DisplayName;
                if (string.IsNullOrEmpty(displayLabel)) displayLabel = indicator.TypeEnum?.ToString() ?? "Indicator";

                var c = indicator.Color;
                var childItem = vm.UpdateOrAddChildItem(parentItem, childIndex++, displayLabel, val, c, false);

                childItem.IsEnabled = indicator.IsEnabled;
                childItem.AssociateId = indicator.Id;
                childItem.ShowCheckbox = true;

                childIndex = vm.RenderExtremeRows(parentItem, childIndex, indicator, result, lookupIndex, displayLabel);
                var groupedPeriods = EffectiveDynamicPeriodDisplay.Resolve(indicator.DynamicPeriodIndicatorId, result);
                if (groupedPeriods != null)
                {
                    var periodChild = vm.UpdateOrAddChildItem(parentItem, childIndex++, $"{displayLabel} {EffectivePeriodText.Label(vm._localize)}",
                        EffectivePeriodText.Format(groupedPeriods, lookupIndex, vm._localize), c, false);
                    periodChild.IsEnabled = indicator.IsEnabled;
                    periodChild.AssociateId = indicator.Id;
                    periodChild.ShowCheckbox = false;
                }
            }
            while (parentItem.Children.Count > childIndex)
            {
                var removed = parentItem.Children[parentItem.Children.Count - 1];
                if (removed != null)
                {
                    removed.PropertyChanged -= vm.Item_PropertyChanged;
                }
                parentItem.Children.RemoveAt(parentItem.Children.Count - 1);
            }
            vm.CompleteGroupedHilbertSuffix(parentItem, childIndex, Items);
        }
    }

    private readonly List<IndicatorDisplayEntry> _indicatorEntriesBuffer = new();
    private readonly Dictionary<(bool IsOverlay, string PanelId, string BaseName), GroupedIndicatorEntry> _groupedEntriesMapBuffer = new();

    private static readonly Comparison<IndicatorDisplayEntry> s_indicatorEntryComparison = static (a, b) =>
    {
        // Tier 1: Main window first
        if (a.IsOverlay != b.IsOverlay)
        {
            return a.IsOverlay ? -1 : 1;
        }

        // Tier 2: Sub-window panel order
        if (!a.IsOverlay)
        {
            bool aDef = string.IsNullOrWhiteSpace(a.OverlayPanelId);
            bool bDef = string.IsNullOrWhiteSpace(b.OverlayPanelId);
            if (aDef != bDef)
            {
                return aDef ? -1 : 1;
            }
            if (!aDef && !bDef)
            {
                int pCmp = string.Compare(a.OverlayPanelId, b.OverlayPanelId, StringComparison.OrdinalIgnoreCase);
                if (pCmp != 0) return pCmp;
            }
        }

        // Tier 3: Indicator name ascending
        return string.Compare(a.SortKey, b.SortKey, StringComparison.OrdinalIgnoreCase);
    };

    private static readonly Comparison<(CoreIndicatorSettings Settings, IIndicatorResult Result, List<string> ValidSeries, int ResultIndex)> s_groupedItemComparison = static (x, y) =>
    {
        string nameX = string.IsNullOrEmpty(x.Settings.ShortDisplayName) ? x.Settings.DisplayName : x.Settings.ShortDisplayName;
        string nameY = string.IsNullOrEmpty(y.Settings.ShortDisplayName) ? y.Settings.DisplayName : y.Settings.ShortDisplayName;
        return string.Compare(nameX, nameY, StringComparison.OrdinalIgnoreCase);
    };

    private bool _preparingHilbertRows;

    private void UpdateIndicatorItemsForPublication()
    {
        _preparingHilbertRows = true;
        try { UpdateIndicatorItems(_chartViewModel.Indicators, _chartViewModel.IndicatorResults ?? new Dictionary<string, IIndicatorResult>()); }
        finally { _preparingHilbertRows = false; }
    }

    private void UpdateIndicatorItems(IEnumerable<CoreIndicatorSettings>? settings, IReadOnlyDictionary<string, IIndicatorResult>? results)
    {
        if (_isSyncing || _chartViewModel == null || settings == null || results == null) return;

        // Never allow positional reconciliation to reuse diagnostic VMs as ordinary rows.
        // Historical hover touches only the handles already attached to this collection.
        for (int i = 0; i < IndicatorItems.Count; i++)
            if (!IndicatorItems[i].InformationalChildren.DetachPrepared(_preparingHilbertRows)) return;

        // Guard against flickering in specialized modes where right panel is managed by mouse-move
        // Specification: Do not show indicators in Comparison or Reverse Watch modes
        if (_chartViewModel.ChartType == ChartType.ReverseWatch || _chartViewModel.ChartType == ChartType.RelativePerformance)
        {
            IndicatorItems.Clear();
            return;
        }

        int itemIndex = 0;
        var indicators = settings as IReadOnlyList<CoreIndicatorSettings> ?? settings.ToList();

        _isSyncing = true;
        try
        {
            // Lookup index logic
            var snapshot = _chartViewModel.CurrentSnapshot;
            bool useSnapshotResults = snapshot?.ChartType.IsIndexBased() == true
                                      && snapshot.IndicatorResults != null;

            int lookupIndex = -1;
            if (_lastCrosshairData != null && _lastCrosshairData.CandleIndex >= 0)
            {
                lookupIndex = useSnapshotResults
                    ? _lastCrosshairData.CandleIndex
                    : _lastCrosshairData.CandleIndex + _chartViewModel.VisibleStartIndex;
            }
            else
            {
                var candles = _chartViewModel.Candles;
                lookupIndex = (candles != null && candles.Count > 0) ? candles.Count - 1 : -1;
            }

            _indicatorEntriesBuffer.Clear();
            _groupedEntriesMapBuffer.Clear();

            foreach (var indicator in indicators)
            {
                string indicatorName = indicator.ShortDisplayName;
                if (string.IsNullOrEmpty(indicatorName)) indicatorName = indicator.DisplayName;

                string indicatorBaseName = indicatorName;
                int parenIndex = indicatorBaseName.IndexOf('(');
                if (parenIndex > 0) indicatorBaseName = indicatorBaseName.Substring(0, parenIndex).Trim();

                IIndicatorResult? result = null;
                bool hasResult = results != null && results.TryGetValue(indicator.Id, out result);
                int resultIndex = lookupIndex;
                if (indicator.TypeEnum is IndicatorType.Highest or IndicatorType.Lowest or IndicatorType.Donchian)
                {
                    bool hovering = _lastCrosshairData is { HoveredCandle: not null, CandleIndex: >= 0 };
                    // Snapshot values on block charts may be projected onto blocks, then sliced.
                    // Keep the number and its evidence on exactly that axis.
                    if (_chartViewModel.ChartType.IsIndexBased() || snapshot?.ChartType.IsIndexBased() == true)
                    {
                        if (snapshot?.ChartType == _chartViewModel.ChartType && snapshot.StartIndex == _chartViewModel.VisibleStartIndex
                            && string.Equals(snapshot.Symbol, _chartViewModel.Symbol, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(snapshot.Timeframe, _chartViewModel.SelectedTimeFrame.ToString(), StringComparison.Ordinal)
                            && result != null && snapshot.IndicatorResults?.TryGetValue(indicator.Id, out var projected) == true
                            && Views.Chart.SlicedIndicatorResult.Projects(projected, result))
                        {
                            result = !hovering && projected is Views.Chart.SlicedIndicatorResult slice ? slice.Unsliced : projected;
                            resultIndex = hovering ? _lastCrosshairData!.CandleIndex : result.Count - 1;
                            hasResult = true;
                        }
                        else
                        {
                            // A pending block snapshot does not establish a mapping into the original candle array.
                            result = null;
                            resultIndex = -1;
                            hasResult = false;
                        }
                    }
                    else if (result != null)
                        resultIndex = hovering ? _chartViewModel.VisibleStartIndex + _lastCrosshairData!.CandleIndex : result.Count - 1;
                }
                var validSeries = new List<string>();
                if (hasResult && result != null)
                {
                    var seriesNames = result.SeriesNamesList;
                    if (seriesNames != null)
                    {
                        foreach (var n in seriesNames)
                        {
                            if (IndicatorSeriesNames.IsDirectionalSignalSeries(n))
                                continue;

                            if (IndicatorChartSuppression.IsDataWindowSuppressed(indicator.TypeEnum, n))
                                continue;

                            bool isMainExplicitlyMapped = (indicator.SeriesColors != null && indicator.SeriesColors.Any(c => c.TargetSeries.Contains("Main")))
                                || indicator.TypeEnum == IndicatorType.Donchian;
                            if (n == "Main" && !isMainExplicitlyMapped && seriesNames.Any(other => other != "Main" && !IndicatorChartSuppression.IsDataWindowSuppressed(indicator.TypeEnum, other) && !other.Contains("Signal") && !other.Contains("Histogram") && !other.Contains("Trend")))
                                continue;

                            validSeries.Add(n);
                        }
                    }
                }

                // 1. Indicators with multiple series defined in metadata (BB, MACD) or produced in results (multi-line)
                //    are always Independent (Type A).
                // 2. Everything else is Grouped (Type B), ensuring stability even when disabled (validSeries.Count == 0).
                bool isMultiSeriesInternal = validSeries.Count > 1 || (indicator.SeriesColors?.Count ?? 0) > 1;
                bool shouldBeGrouped = !isMultiSeriesInternal;

                string panelKey = indicator.IsOverlay ? string.Empty : (indicator.OverlayPanelId ?? string.Empty);

                if (validSeries.Count > 1 || !shouldBeGrouped)
                {
                    _indicatorEntriesBuffer.Add(new IndependentIndicatorEntry
                    {
                        IsOverlay = indicator.IsOverlay,
                        OverlayPanelId = indicator.OverlayPanelId,
                        Settings = indicator,
                        Result = result,
                        ResultIndex = resultIndex,
                        ValidSeries = validSeries,
                        BaseName = indicatorBaseName
                    });
                }
                else
                {
                    var groupKey = (indicator.IsOverlay, panelKey, indicatorBaseName);
                    if (!_groupedEntriesMapBuffer.TryGetValue(groupKey, out var groupedEntry))
                    {
                        groupedEntry = new GroupedIndicatorEntry
                        {
                            IsOverlay = indicator.IsOverlay,
                            OverlayPanelId = indicator.OverlayPanelId,
                            TypeName = indicatorBaseName
                        };
                        _groupedEntriesMapBuffer[groupKey] = groupedEntry;
                        _indicatorEntriesBuffer.Add(groupedEntry);
                    }
                    groupedEntry.Items.Add((indicator, result!, validSeries, resultIndex));
                }
            }

            // 3-Tier Sort:
            // Tier 1: Main window (IsOverlay == true) first, Sub-window (IsOverlay == false) second
            // Tier 2: Sub-window by panel order (Default panel first, then Panel A, B, C... ascending)
            // Tier 3: Indicator name ascending
            _indicatorEntriesBuffer.Sort(s_indicatorEntryComparison);

            // Render all sorted entries
            foreach (var entry in _indicatorEntriesBuffer)
            {
                entry.Render(this, ref itemIndex, lookupIndex);
            }

            while (IndicatorItems.Count > itemIndex)
            {
                var removed = IndicatorItems[IndicatorItems.Count - 1];
                if (removed != null)
                {
                    removed.PropertyChanged -= Item_PropertyChanged;
                }
                IndicatorItems.RemoveAt(IndicatorItems.Count - 1);
            }
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private bool IsLatestHilbertIndex(int index)
    {
        var candles = _chartViewModel.Candles;
        return candles.Count > 0 && index == candles.Count - 1
            && (_lastCrosshairData is not { HoveredCandle: { } hovered, CandleIndex: >= 0 } || hovered.Timestamp == candles[index].Timestamp);
    }

    // Only publication/layout preparation can allocate these informational VMs. They
    // have no checkbox and no ordinary child PropertyChanged subscription.
    private void PrepareHilbertGroup(ref List<DataWindowItemViewModel>? children, CoreIndicatorSettings setting,
        IIndicatorResult? result)
    {
        if (setting.TypeEnum != IndicatorType.HilbertTransform) return;
        var rows = _chartViewModel.GetHilbertDiagnosticRows(setting, result, _chartViewModel.Candles.Count - 1);
        if (rows == null) return;
        children ??= new();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            children.Add(new DataWindowItemViewModel
            {
                Name = row.Label, Value = row.FormattedText, Color = row.Color, UseCustomColor = true,
                ShowCheckbox = false, AssociateId = setting.Id, IsEnabled = setting.IsEnabled,
                OpenSettingsCommand = OpenSettingsCommand
            });
        }
    }

    private void CompleteHilbertSuffix(DataWindowItemViewModel parent, int ordinaryCount, CoreIndicatorSettings setting,
        IIndicatorResult? result, int index)
    {
        if (_preparingHilbertRows)
        {
            List<DataWindowItemViewModel>? rows = null;
            PrepareHilbertGroup(ref rows, setting, result);
            if (rows != null) parent.InformationalChildren.Prepare(ordinaryCount, _chartViewModel.HilbertDiagnosticsRevision, rows);
        }
        // Historical hover exits before even looking at the newer calculation's payload.
        if (setting.TypeEnum == IndicatorType.HilbertTransform && IsLatestHilbertIndex(index)
            && parent.InformationalChildren.PreparedCount > 0 &&
            _chartViewModel.GetHilbertDiagnosticRows(setting, result, index) is { } proven &&
            proven.Count == parent.InformationalChildren.PreparedCount &&
            parent.InformationalChildren.MatchesPreparedGroup(0, proven.Count, setting.Id))
            parent.InformationalChildren.AttachPrepared(ordinaryCount, _chartViewModel.HilbertDiagnosticsRevision);
    }

    private void CompleteGroupedHilbertSuffix(DataWindowItemViewModel parent, int ordinaryCount,
        List<(CoreIndicatorSettings Settings, IIndicatorResult Result, List<string> ValidSeries, int ResultIndex)> items)
    {
        if (_preparingHilbertRows)
        {
            List<DataWindowItemViewModel>? rows = null;
            foreach (var (setting, result, _, _) in items) PrepareHilbertGroup(ref rows, setting, result);
            if (rows != null) parent.InformationalChildren.Prepare(ordinaryCount, _chartViewModel.HilbertDiagnosticsRevision, rows);
        }
        int preparedCount = parent.InformationalChildren.PreparedCount;
        if (preparedCount == 0) return;
        int count = 0;
        foreach (var (setting, result, _, index) in items)
        {
            if (setting.TypeEnum != IndicatorType.HilbertTransform || !IsLatestHilbertIndex(index)) continue;
            var rows = _chartViewModel.GetHilbertDiagnosticRows(setting, result, index);
            if (rows != null)
            {
                if (!parent.InformationalChildren.MatchesPreparedGroup(count, rows.Count, setting.Id)) return;
                count += rows.Count;
            }
        }
        if (count == preparedCount)
            parent.InformationalChildren.AttachPrepared(ordinaryCount, _chartViewModel.HilbertDiagnosticsRevision);
    }

    private int RenderExtremeRows(DataWindowItemViewModel parent, int next, CoreIndicatorSettings setting,
        IIndicatorResult? result, int index, string instance)
    {
        if (setting.TypeEnum is not (IndicatorType.Highest or IndicatorType.Lowest or IndicatorType.Donchian)) return next;
        bool channel = setting.TypeEnum == IndicatorType.Donchian;
        var evidence = result as IExtremeDisplayEvidence;
        void Add(string key, string value)
        {
            string label = _localize(key);
            if (instance.Length != 0) label = string.Concat(instance, " ", label);
            var child = UpdateOrAddChildItem(parent, next++, label, value, setting.Color);
            child.IsEnabled = setting.IsEnabled;
            child.AssociateId = setting.Id;
        }
        void Side(bool upper, string dateKey, string elapsedKey)
        {
            ExtremeObservation? observation = evidence?.ReadExtreme(index, upper);
            Add(dateKey, observation?.Timestamp is { } stamp ? DisplayFormat.Timestamp(stamp) : "N/A");
            Add(elapsedKey, observation is { } b ? string.Concat(DisplayFormat.Count(b.ElapsedBars),
                " ", _localize(EffectivePeriodText.BarsUnitKey)) : "N/A");
            if (!channel) Add("DataWindow_Extreme_CloseDeviation", observation?.CloseDeviationPercent is decimal pct ? DisplayFormat.ChangeRatio(pct) : "N/A");
        }
        if (channel)
        {
            Side(true, "DataWindow_Extreme_UpperDate", "DataWindow_Extreme_UpperElapsed");
            Side(false, "DataWindow_Extreme_LowerDate", "DataWindow_Extreme_LowerElapsed");
        }
        else Side(setting.TypeEnum == IndicatorType.Highest, "DataWindow_Extreme_Date", "DataWindow_Extreme_Elapsed");
        return next;
    }

    private DataWindowItemViewModel UpdateOrAddChildItem(DataWindowItemViewModel parent, int index, string displayName, decimal? val, IndicatorColor color, bool useCustomColor = false)
    {
        return UpdateOrAddChildItem(parent, index, displayName, val.HasValue ? DisplayFormat.Price(val.Value) : "N/A", color, useCustomColor);
    }

    private DataWindowItemViewModel UpdateOrAddChildItem(DataWindowItemViewModel parent, int index, string displayName, string valStr, IndicatorColor color, bool useCustomColor = false)
    {
        DataWindowItemViewModel item;
        if (index < parent.Children.Count)
        {
            item = parent.Children[index];
            if (item.Name != displayName) item.Name = displayName;
            if (item.Value != valStr) item.Value = valStr;
            if (item.Color != color) item.Color = color;
            if (item.UseCustomColor != useCustomColor) item.UseCustomColor = useCustomColor;
            item.ShowCheckbox = false;
            item.OpenSettingsCommand = OpenSettingsCommand;
        }
        else
        {
            item = new DataWindowItemViewModel
            {
                Name = displayName,
                Value = valStr,
                Color = color,
                UseCustomColor = useCustomColor,
                HasChildren = false,
                ShowCheckbox = false,
                OpenSettingsCommand = OpenSettingsCommand
            };
            item.PropertyChanged += Item_PropertyChanged;
            parent.Children.Add(item);
        }
        return item;
    }

    private DataWindowItemViewModel UpdateOrAddItem(int index, string displayName, string value, IndicatorColor color, bool hasChildren = false, bool useCustomColor = false, bool showCheckbox = true)
    {
        DataWindowItemViewModel item;
        if (index < IndicatorItems.Count)
        {
            item = IndicatorItems[index];
            if (item.Name != displayName) item.Name = displayName;
            if (item.Value != value) item.Value = value;
            if (item.Color != color) item.Color = color;
            if (item.HasChildren != hasChildren) item.HasChildren = hasChildren;
            if (item.UseCustomColor != useCustomColor) item.UseCustomColor = useCustomColor;
            if (item.ShowCheckbox != showCheckbox) item.ShowCheckbox = showCheckbox;
            item.OpenSettingsCommand = OpenSettingsCommand;
        }
        else
        {
            item = new DataWindowItemViewModel
            {
                Name = displayName,
                Value = value,
                Color = color,
                HasChildren = hasChildren,
                UseCustomColor = useCustomColor,
                ShowCheckbox = showCheckbox,
                IsEnabled = true,
                OpenSettingsCommand = OpenSettingsCommand,
                ToggleVisibilityCommand = ToggleVisibilityCommand,
                ToggleGroupVisibilityCommand = ToggleGroupVisibilityCommand,
                ToggleGroupAllOnCommand = ToggleGroupAllOnCommand,
                ToggleGroupAllOffCommand = ToggleGroupAllOffCommand
            };
            item.PropertyChanged += Item_PropertyChanged;
            IndicatorItems.Add(item);
        }
        return item;
    }

    private void UpdateRelativePerformanceItems(int localIndex)
    {
        var snapshot = _chartViewModel.CurrentSnapshot;
        if (snapshot?.ComparisonSeries == null)
        {
            if (IndicatorItems.Count > 0) IndicatorItems.Clear();
            return;
        }

        int itemIndex = 0;
        var mode = _chartViewModel.ComparisonMode;

        // Implementation Step 1.3: Set Dynamic Unit Header
        IndicatorSectionTitle = mode switch
        {
            ComparisonMode.Performance => _localizationService.GetString("DataWindow_Unit_Performance"),
            ComparisonMode.Ratio => _localizationService.GetString("DataWindow_Unit_Ratio"),
            ComparisonMode.ZScore => _localizationService.GetString("DataWindow_Unit_ZScore"),
            ComparisonMode.Spread => _localizationService.GetString("DataWindow_Unit_Spread"),
            _ => "Comparison"
        };

        foreach (var kvp in snapshot.ComparisonSeries)
        {
            var symbol = kvp.Key;
            var values = kvp.Value;

            if (localIndex >= 0 && localIndex < values.Length)
            {
                var val = values[localIndex];
                string valStr;

                if (val.HasValue)
                {
                    valStr = DisplayFormat.ComparisonValue(mode, val.Value);
                }
                else
                {
                    valStr = "N/A";
                }

                int colorIndex = _chartViewModel.SeriesColorIndex.GetOrAdd(symbol);
                var color = _comparisonColors[colorIndex % _comparisonColors.Length];

                string displayName = symbol;
                if (symbol == _chartViewModel.ComparisonData?.PrimarySymbol && (mode == ComparisonMode.Ratio || mode == ComparisonMode.Spread))
                {
                    displayName += ChartConstants.BaseLabelSuffix;
                    // Apply visual "demotion" to base series by reducing alpha
                    color = color.WithAlpha(ChartConstants.BaseAlpha);
                }

                UpdateOrAddItem(itemIndex++, displayName, valStr, color, false, true, false); // showCheckbox = false
            }
        }

        // Cleanup trailing items if comparison count decreased
        int specializedEnd = itemIndex;
        while (IndicatorItems.Count > specializedEnd && (IndicatorItems[specializedEnd].AssociateId == null || !Guid.TryParse(IndicatorItems[specializedEnd].AssociateId, out _)))
        {
            // Remove items that are not indicators (e.g. leftover comparison items from a larger list)
            // In Comparison mode, specialized items don't have GUID AssociateIds.
            IndicatorItems.RemoveAt(specializedEnd);
        }
    }

    private void UpdateOrAddItem(int index, string displayName, decimal? val, CoreIndicatorSettings indicator)
    {
        string valStr = val.HasValue ? DisplayFormat.Price(val.Value) : "N/A";
        var c = indicator.Color;
        var color = c;
        UpdateOrAddItem(index, displayName, valStr, color, false, false, true); // useCustomColor = false
    }

    private void UpdateFloatingTooltip(CrosshairPositionData data)
    {
        if (_chartViewModel.ChartType != ChartType.RelativePerformance ||
            !_chartViewModel.ShowFloatingTooltip ||
            !data.ScreenX.HasValue || !data.ScreenY.HasValue ||
            data.CandleIndex < 0)
        {
            IsComparisonTooltipVisible = false;
            return;
        }

        // 1. Set Position with Offset
        TooltipLeft = data.ScreenX.Value + 15;
        TooltipTop = data.ScreenY.Value + 15;

        // 2. Populate Tooltip Data
        var comparisonData = _chartViewModel.ComparisonData;
        if (comparisonData == null)
        {
            IsComparisonTooltipVisible = false;
            return;
        }

        int globalIndex = _chartViewModel.VisibleStartIndex + data.CandleIndex;
        if (globalIndex < 0 || globalIndex >= comparisonData.Timestamps.Length)
        {
            IsComparisonTooltipVisible = false;
            return;
        }

        var snapshot = _chartViewModel.CurrentSnapshot;
        if (snapshot?.ComparisonSeries == null)
        {
            IsComparisonTooltipVisible = false;
            return;
        }

        IsComparisonTooltipVisible = true;
        TooltipDateText = DisplayFormat.DateAndTime(comparisonData.Timestamps[globalIndex]);

        // Ensure colors are correct for current theme
        UpdateComparisonColors(_chartViewModel.ThemeManager.CurrentTheme.IsDark);

        int itemIndex = 0;
        var mode = _chartViewModel.ComparisonMode;

        foreach (var kvp in snapshot.ComparisonSeries)
        {
            var symbol = kvp.Key;
            var values = kvp.Value;
            if (values == null || data.CandleIndex >= values.Length) continue;

            var val = values[data.CandleIndex];
            if (val.HasValue)
            {
                // Current absolute value (Price)
                string actStr = "N/A";
                if (comparisonData.Series.TryGetValue(symbol, out var candleSeries) && globalIndex < candleSeries.Length)
                {
                    var candle = candleSeries[globalIndex];
                    if (candle.HasValue) actStr = DisplayFormat.ComparisonPrice(candle.Value.Close);
                }

                // Relative value (Mode-specific)
                string relStr = DisplayFormat.ComparisonValue(mode, val.Value);

                int colorIndex = _chartViewModel.SeriesColorIndex.GetOrAdd(symbol);
                var color = _comparisonColors[colorIndex % _comparisonColors.Length];

                string displayName = symbol;
                if (symbol == comparisonData.PrimarySymbol && (mode == ComparisonMode.Ratio || mode == ComparisonMode.Spread))
                {
                    displayName += ChartConstants.BaseLabelSuffix;
                }

                UpdateOrAddTooltipItem(itemIndex++, displayName, actStr, relStr, color);
            }
        }

        // Cleanup trailing items
        while (ComparisonTooltipItems.Count > itemIndex) ComparisonTooltipItems.RemoveAt(ComparisonTooltipItems.Count - 1);
    }

    private void UpdateOrAddTooltipItem(int index, string name, string actual, string percent, IndicatorColor color)
    {
        if (index < ComparisonTooltipItems.Count)
        {
            var item = ComparisonTooltipItems[index];
            if (item.StockName != name) item.StockName = name;
            if (item.ActualValueText != actual) item.ActualValueText = actual;
            if (item.IndexPercentText != percent) item.IndexPercentText = percent;
            if (item.IconColor != color) item.IconColor = color;
        }
        else
        {
            ComparisonTooltipItems.Add(new ComparisonTooltipItemViewModel
            {
                StockName = name,
                ActualValueText = actual,
                IndexPercentText = percent,
                IconColor = color
            });
        }
    }

    /// <summary>
    /// Number of columns of the converted series (Kagi segments, Renko bricks, Point and Figure columns) that the Data tab describes, or -1 for a chart
    /// type without such a series. The series is shorter than the loaded candle list, so candle indexes cannot address it.
    /// </summary>
    private int ConvertedColumnCount() => _chartViewModel.ChartType switch
    {
        ChartType.Kagi => _chartViewModel.ConvertedKagiCandles?.Count ?? 0,
        ChartType.Renko => _chartViewModel.RenkoDataAdapter?.Count ?? 0,
        ChartType.PointAndFigure => _chartViewModel.PnfDataAdapter?.Count ?? 0,
        _ => -1,
    };

    /// <summary>
    /// Index into the converted series of the column the Data tab describes: the hovered column (start of the visible window + hovered position) while a
    /// column is hovered and still inside the series, otherwise the newest column (the same rule as the candle rows, which show the newest candle when
    /// nothing is hovered). -1 when there is no such column.
    /// </summary>
    private int ResolveConvertedIndex(bool isHovering, int hoveredPosition) => ResolveIndexIn(ConvertedColumnCount(), isHovering, hoveredPosition);

    /// <summary>
    /// The same rule for a series of <paramref name="count"/> elements (a negative count means the length is unknown, so a hovered index is not bounded).
    /// </summary>
    private int ResolveIndexIn(int count, bool isHovering, int hoveredPosition)
    {
        if (isHovering && hoveredPosition >= 0)
        {
            int hovered = _chartViewModel.VisibleStartIndex + hoveredPosition;
            if (count < 0 || hovered < count) return hovered;
        }

        return count > 0 ? count - 1 : -1;
    }

    /// <summary>
    /// The series the chart draws when it is not a time series (Kagi segments, Renko bricks, Point and Figure columns, Three Line Break blocks), or null for a
    /// chart type that draws the loaded candles, or while the snapshot does not belong to the current chart type yet.
    /// </summary>
    private IReadOnlyList<CoreCandleData>? GetDrawnSeries() => GetDrawnElements()?.Series;

    /// <summary>
    /// The one definition of "the series the chart draws" (the conditions of <see cref="GetDrawnSeries"/>) together with the creation and last-update dates of
    /// its elements, which travel with the snapshot (null for a chart without them). Null when <see cref="GetDrawnSeries"/> is null.
    /// </summary>
    private (IReadOnlyList<CoreCandleData> Series, IReadOnlyList<ElementDates>? Dates)? GetDrawnElements()
    {
        var snapshot = _chartViewModel.CurrentSnapshot;
        if (snapshot == null || !_chartViewModel.ChartType.IsIndexBased() || snapshot.ChartType != _chartViewModel.ChartType)
        {
            return null;
        }

        var series = snapshot.AllCandles;
        return series is { Count: > 0 } ? (series, snapshot.ElementDates) : null;
    }

    /// <summary>
    /// The reversal date, update date and days of the hovered element (the newest one when nothing is hovered) of a Renko, Point and Figure, Kagi or
    /// Three Line Break chart (see <see cref="TrendDates"/>). Every other chart type leaves the three texts empty. Each text is assigned once, so a
    /// refresh that shows the same dates raises no change notification.
    /// </summary>
    private void UpdateTrendDates(bool isHovering, int hoveredPosition)
    {
        var span = TrendDateSpan.None;
        if (GetDrawnElements() is { } drawn)
        {
            int index = ResolveIndexIn(drawn.Series.Count, isHovering, hoveredPosition);
            span = TrendDates.Describe(drawn.Series, drawn.Dates, index, _chartViewModel.ChartType);
        }

        TrendReversalDateText = span.ReversalDate is { } reversal ? DisplayFormat.Date(reversal) : string.Empty;
        TrendUpdateDateText = span.UpdateDate is { } update ? DisplayFormat.Date(update) : string.Empty;
        TrendDaysText = span.Days is { } days ? DisplayFormat.Days(days) : string.Empty;
    }

    private void UpdateSpecializedProperties(int globalIndex, CoreCandleData? hoveredCandle)
    {
        KagiReversalText = string.Empty;
        ThreeLineBreakReversalText = string.Empty;
        ThreeLineBreakCountText = string.Empty;
        RenkoCountText = string.Empty;
        RenkoReversalText = string.Empty;
        RenkoUpdateText = string.Empty;
        PointAndFigureCountText = string.Empty;
        PointAndFigureReversalText = string.Empty;
        PointAndFigureUpdateText = string.Empty;
        KagiReversalPriceText = string.Empty;
        ReverseWatchValueText = string.Empty;
        ReverseWatchVolumeText = string.Empty;

        if (_chartViewModel.ChartType == ChartType.Kagi && _chartViewModel.ConvertedKagiCandles != null)
        {
            var candles = _chartViewModel.ConvertedKagiCandles;
            if (globalIndex >= 0 && globalIndex < candles.Count)
            {
                var (colStart, colEnd) = StockAnalyzer.Core.Utilities.KagiColumns.ColumnBounds(candles, globalIndex);
                decimal startPrice = candles[colStart].Open;
                decimal endPrice = candles[colEnd].Close;
                KagiReversalText = DisplayFormat.Price(System.Math.Abs(endPrice - startPrice));

                // The reversal price needs the threshold that produced the drawn segments: the effective threshold belongs to the adapter that came with it, a chart
                // drawn from the fallback conversion (no adapter) has its own threshold, so nothing is shown for it.
                if (_chartViewModel.KagiDataAdapter != null &&
                    StockAnalyzer.Core.Utilities.KagiLevels.TryGetReversalPrice(candles, globalIndex, _chartViewModel.EffectiveKagiReversalAmount, out var kagiReversalPrice))
                {
                    KagiReversalPriceText = DisplayFormat.Price(kagiReversalPrice);
                }
            }
            IsHighVisible = false;
            IsLowVisible = false;
            IsVolumeVisible = false;
        }
        else if (_chartViewModel.ChartType == ChartType.Renko && _chartViewModel.RenkoDataAdapter != null)
        {
            var adapter = _chartViewModel.RenkoDataAdapter;
            if (globalIndex >= 0 && globalIndex < adapter.Count)
            {
                var closes = adapter.Closes.Span;
                var opens = adapter.Opens.Span;

                bool isUp = closes[globalIndex] >= opens[globalIndex];

                int currentSequenceStart = globalIndex;
                while (currentSequenceStart > 0 && (closes[currentSequenceStart - 1] >= opens[currentSequenceStart - 1]) == isUp)
                {
                    currentSequenceStart--;
                }

                int count = globalIndex - currentSequenceStart + 1;
                RenkoCountText = DisplayFormat.Count(count);

                decimal brickHigh = System.Math.Max(opens[globalIndex], closes[globalIndex]);
                decimal brickLow = System.Math.Min(opens[globalIndex], closes[globalIndex]);
                decimal brickSize = _chartViewModel.EffectiveRenkoBrickSize;

                // One definition of the rows (RenkoLevels); not defined (size or reversal out of range, which the settings never produce) leaves both rows empty like the other special-chart rows.
                if (RenkoLevels.TryDescribe(isUp, brickHigh, brickLow, brickSize, _chartViewModel.RenkoReversal, out decimal reversalPrice, out decimal nextBrickPrice))
                {
                    RenkoReversalText = DisplayFormat.Price(reversalPrice);
                    RenkoUpdateText = DisplayFormat.Price(nextBrickPrice);
                }
            }
            IsHighVisible = false;
            IsLowVisible = false;
            IsVolumeVisible = false;
        }
        else if (_chartViewModel.ChartType == ChartType.PointAndFigure && _chartViewModel.PnfDataAdapter != null)
        {
            var adapter = _chartViewModel.PnfDataAdapter;
            if (globalIndex >= 0 && globalIndex < adapter.Count)
            {
                var highs = adapter.Highs.Span;
                var lows = adapter.Lows.Span;
                var boxSize = _chartViewModel.EffectivePnfBoxSize;

                if (boxSize > 0)
                {
                    int trendCount = System.Math.Max(1, (int)System.Math.Round((double)((highs[globalIndex] - lows[globalIndex]) / boxSize)) + 1);
                    PointAndFigureCountText = DisplayFormat.Count(trendCount);
                }

                if (StockAnalyzer.Core.Utilities.PointAndFigureLevels.TryDescribe(
                        adapter.Opens.Span, highs, lows, adapter.Closes.Span, globalIndex, boxSize, _chartViewModel.PnfReversal,
                        out var pnfReversalPrice, out var pnfUpdatePrice))
                {
                    PointAndFigureReversalText = DisplayFormat.Price(pnfReversalPrice);
                    PointAndFigureUpdateText = DisplayFormat.Price(pnfUpdatePrice);
                }
            }
            IsVolumeVisible = false;
        }
        else if (_chartViewModel.ChartType == ChartType.ThreeLineBreak && _chartViewModel.Candles != null)
        {
            var candles = _chartViewModel.Candles;
            if (hoveredCandle != null ? globalIndex >= 0 : candles.Count > 0)
            {
                int lineCount = _chartViewModel.ThreeLineBreakLineCount;
                decimal minMove = _chartViewModel.ThreeLineBreakMinMove;
                if (!ReferenceEquals(candles, _cachedCandlesRef) || lineCount != _cachedLineCount || minMove != _cachedMinMove || _cachedBlocks.IsDefault)
                {
                    _cachedBlocks = StockAnalyzer.Core.Utilities.ThreeLineBreakConverter.Convert(candles, lineCount, StockAnalyzer.Core.ChartConstants.ThreeLineBreakTrendThreshold, minMove);
                    _cachedCandlesRef = candles;
                    _cachedLineCount = lineCount;
                    _cachedMinMove = minMove;
                }

                var blocks = _cachedBlocks;
                // Nothing hovered: the newest block (it may end before the newest candle when that candle added no block).
                int targetBlockIndex = hoveredCandle == null ? blocks.Length - 1 : -1;
                for (int i = 0; hoveredCandle != null && i < blocks.Length; i++)
                {
                    if (blocks[i].EndDate == hoveredCandle.Timestamp)
                    {
                        targetBlockIndex = i;
                        break;
                    }
                }

                if (targetBlockIndex >= 0 && targetBlockIndex < blocks.Length)
                {
                    var targetBlock = blocks[targetBlockIndex];
                    bool currentIsUp = targetBlock.IsUp;

                    int count = 1;
                    for (int i = targetBlockIndex - 1; i >= 0; i--)
                    {
                        if (blocks[i].IsUp == currentIsUp) count++; else break;
                    }
                    ThreeLineBreakCountText = DisplayFormat.Count(count);

                    // The level the next close has to break: the window of the hovered block, itself included (the one definition of the converter, the overlay and the chart).
                    ThreeLineBreakReversalText = StockAnalyzer.Core.Utilities.ThreeLineBreakLevels.TryDescribe(blocks, targetBlockIndex, lineCount, out decimal reversalPrice, out _)
                        ? DisplayFormat.Price(reversalPrice)
                        : string.Empty;
                }
            }
            IsHighVisible = false;
            IsLowVisible = false;
            IsVolumeVisible = false;
        }
    }

    private void UpdateDrawingItems(CoreCandleData? candle)
    {
        if (_chartViewModel == null) return;
        var manager = _chartViewModel.ObjectManager;
        if (manager == null || manager.Objects.Count == 0)
        {
            if (DrawingItems.Count > 0) DrawingItems.Clear();
            return;
        }

        DateTime timestamp = candle?.Timestamp ?? (_chartViewModel.Candles != null && _chartViewModel.Candles.Count > 0 ? _chartViewModel.Candles[^1].Timestamp : DateTime.MinValue);
        decimal? currentPrice = candle?.Close;

        int itemIndex = 0;
        foreach (var obj in manager.Objects)
        {
            if (!obj.IsVisible) continue;
            if (Drawing.PinnedDrawingProjection.Resolve(obj) is not IDrawingCalculatedValuesProvider provider) continue;

            var values = provider.GetCalculatedValues(timestamp, currentPrice);
            if (values == null || values.Count == 0) continue;

            string displayName = DrawingObjectDisplayNameHelper.GetDisplayName(obj);
            var objColor = new IndicatorColor(obj.Color.A, obj.Color.R, obj.Color.G, obj.Color.B);

            if (values.Count == 1)
            {
                var val = values[0];
                var item = UpdateOrAddDrawingItem(itemIndex++, $"{displayName} - {Drawing.DistributionRangeObject.DisplayMetricLabel(provider, in val, _localize)}", val.FormattedText, val.Color, false);
                item.IsEnabled = obj.IsVisible;
                item.AssociateId = obj.Id.ToString();
                item.ShowCheckbox = false;
            }
            else
            {
                var parentItem = UpdateOrAddDrawingItem(itemIndex++, displayName, string.Empty, objColor, true);
                parentItem.IsEnabled = obj.IsVisible;
                parentItem.AssociateId = obj.Id.ToString();
                parentItem.ShowCheckbox = false;

                int childIndex = 0;
                foreach (var val in values)
                {
                    var child = UpdateOrAddDrawingChildItem(parentItem, childIndex++, Drawing.DistributionRangeObject.DisplayMetricLabel(provider, in val, _localize), val.FormattedText, val.Color);
                    child.IsEnabled = obj.IsVisible;
                    child.AssociateId = obj.Id.ToString();
                    child.ShowCheckbox = false;
                }
                while (parentItem.Children.Count > childIndex)
                {
                    parentItem.Children.RemoveAt(parentItem.Children.Count - 1);
                }
            }
        }

        while (DrawingItems.Count > itemIndex)
        {
            DrawingItems.RemoveAt(DrawingItems.Count - 1);
        }
    }

    private DataWindowItemViewModel UpdateOrAddDrawingChildItem(DataWindowItemViewModel parent, int index, string displayName, string valStr, IndicatorColor color)
    {
        DataWindowItemViewModel item;
        if (index < parent.Children.Count)
        {
            item = parent.Children[index];
            if (item.Name != displayName) item.Name = displayName;
            if (item.Value != valStr) item.Value = valStr;
            if (item.Color != color) item.Color = color;
            item.ShowCheckbox = false;
        }
        else
        {
            item = new DataWindowItemViewModel
            {
                Name = displayName,
                Value = valStr,
                Color = color,
                HasChildren = false,
                ShowCheckbox = false
            };
            parent.Children.Add(item);
        }
        return item;
    }

    private DataWindowItemViewModel UpdateOrAddDrawingItem(int index, string displayName, string value, IndicatorColor color, bool hasChildren = false)
    {
        DataWindowItemViewModel item;
        if (index < DrawingItems.Count)
        {
            item = DrawingItems[index];
            if (item.Name != displayName) item.Name = displayName;
            if (item.Value != value) item.Value = value;
            if (item.Color != color) item.Color = color;
            if (item.HasChildren != hasChildren) item.HasChildren = hasChildren;
            item.ShowCheckbox = false;
        }
        else
        {
            item = new DataWindowItemViewModel
            {
                Name = displayName,
                Value = value,
                Color = color,
                HasChildren = hasChildren,
                ShowCheckbox = false,
                IsEnabled = true
            };
            DrawingItems.Add(item);
        }
        return item;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        if (_chartViewModel != null)
        {
            _chartViewModel.PropertyChanged -= ChartViewModel_PropertyChanged;
            if (_chartViewModel.ObjectManager != null)
            {
                _chartViewModel.ObjectManager.Synced -= OnObjectManagerSynced;
                _chartViewModel.ObjectManager.Projections.Changed -= OnObjectManagerSynced;
            }
        }

        _messenger?.UnregisterAll(this);
        GC.SuppressFinalize(this);
    }
}
