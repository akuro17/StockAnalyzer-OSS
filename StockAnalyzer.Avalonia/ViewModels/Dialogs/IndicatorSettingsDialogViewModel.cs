using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Backtest;
using StockAnalyzer.Avalonia.ViewModels.Dialogs.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>
/// ViewModel for the main Indicator Settings dialog.
/// </summary>
public partial class IndicatorSettingsDialogViewModel : ViewModelBase, IRecipient<SingleIndicatorSettingsChangedMessage>, IDisposable
{
    private readonly ILogger<IndicatorSettingsDialogViewModel> _logger;
    private readonly TemplateCrudHelper<IndicatorTemplate> _templateCrud;
    private bool _isDisposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTemplatesCategory))]
    [NotifyPropertyChangedFor(nameof(IsNotTemplatesCategory))]
    private bool _isTemplatesSelected;

    [ObservableProperty]
    private IndicatorTemplate? _selectedTemplate;

    [ObservableProperty]
    private string _newTemplateName = string.Empty;

    public ObservableCollection<IndicatorTemplate> Templates { get; } = new();
    public ObservableCollection<string> SelectedTemplateIndicatorNames { get; } = new();

    public bool IsTemplatesCategory => IsLibraryMode && IsTemplatesSelected;
    public bool IsNotTemplatesCategory => !IsLibraryMode || !IsTemplatesSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPriceCategory))]
    [NotifyPropertyChangedFor(nameof(IsNotTemplatesCategory))]
    private bool _isPriceSelected;

    public bool IsPriceCategory => IsLibraryMode && IsPriceSelected;

    /// <summary>
    /// The 15 price types, shown in the "Price" category in standard PriceType order.
    /// </summary>
    public static IReadOnlyList<IndicatorCatalogItem> PriceCatalogItems { get; } =
        PriceDataHelper.PriceTypeOptions.Select(t => new IndicatorCatalogItem
        {
            Type = IndicatorType.Price,
            PriceType = t,
            ShortName = t.ToString(),
            DisplayName = PriceDataHelper.FormatPriceTypeLabel(t),
            Category = CoreIndicatorCategory.Other
        }).ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowThicknessAndOffset))]
    [NotifyPropertyChangedFor(nameof(ShowDotSize))]
    [NotifyPropertyChangedFor(nameof(ShowUpDownColors))]
    [NotifyPropertyChangedFor(nameof(ShowPanelSelector))]
    [NotifyPropertyChangedFor(nameof(ShowPriceTypeAndSourceIndicator))]
    [NotifyPropertyChangedFor(nameof(IsPriceTypeEnabled))]
    [NotifyPropertyChangedFor(nameof(PriceTypeToolTip))]
    [NotifyPropertyChangedFor(nameof(ShowTimeframe))]
    [NotifyPropertyChangedFor(nameof(IsTimeframeEnabled))]
    [NotifyPropertyChangedFor(nameof(TimeframeToolTip))]
    [NotifyPropertyChangedFor(nameof(SelectedOverlayPanelOption))]
    [NotifyPropertyChangedFor(nameof(SelectedSourceIndicatorOption))]
    [NotifyPropertyChangedFor(nameof(SelectedDynamicPeriodDriverOption))]
    [NotifyPropertyChangedFor(nameof(HasDynamicPeriodDriver))]
    [NotifyPropertyChangedFor(nameof(HiddenParameterTags))]
    [NotifyPropertyChangedFor(nameof(SupportsDynamicPeriod))]
    [NotifyPropertyChangedFor(nameof(ShowSeriesStyleAndVisibilityControls))]
    [NotifyPropertyChangedFor(nameof(SelectedMainSeriesVisible))]
    [NotifyPropertyChangedFor(nameof(SelectedMainRenderPrimitive))]
    private CoreIndicatorSettings? _selectedIndicator;

    private readonly SeriesStyleEditorAdapter _seriesStyleEditor = new();

    /// <summary>
    /// Selectable single-series rendering modes exposed to Active Color Settings dropdowns.
    /// </summary>
    public IReadOnlyList<SeriesPrimitiveType> SelectableRenderPrimitives => _seriesStyleEditor.SelectableRenderPrimitives;

    /// <summary>
    /// Whether the currently selected indicator supports per-series visibility and render-style selection.
    /// </summary>
    public bool ShowSeriesStyleAndVisibilityControls =>
        SelectedIndicator != null &&
        SeriesRenderStyleCatalog.SupportsRenderStyleSelection(SelectedIndicator.TypeEnum);

    /// <summary>
    /// Per-series row adapters for multi-series Color Settings (<see cref="CoreIndicatorSettings.SeriesColors"/>).
    /// </summary>
    public ObservableCollection<ActiveSeriesStyleRow> ActiveSeriesStyleRows => _seriesStyleEditor.SeriesStyleRows;

    /// <summary>
    /// Visibility toggle for single-series indicators (<c>SeriesColors.Count == 0</c>).
    /// </summary>
    public bool SelectedMainSeriesVisible
    {
        get => _seriesStyleEditor.MainSeriesVisible;
        set
        {
            bool prev = _seriesStyleEditor.MainSeriesVisible;
            _seriesStyleEditor.MainSeriesVisible = value;
            if (prev != _seriesStyleEditor.MainSeriesVisible)
            {
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// Render primitive selector for single-series indicators (<c>SeriesColors.Count == 0</c>).
    /// Displays the resolved default when <see cref="CoreIndicatorSettings.MainRenderPrimitive"/> is null
    /// and normalizes back to null when the default style is re-selected.
    /// </summary>
    public SeriesPrimitiveType SelectedMainRenderPrimitive
    {
        get => _seriesStyleEditor.MainRenderPrimitive;
        set
        {
            var prevOverride = SelectedIndicator?.MainRenderPrimitive;
            var prevEffective = _seriesStyleEditor.MainRenderPrimitive;
            _seriesStyleEditor.MainRenderPrimitive = value;
            if (SelectedIndicator?.MainRenderPrimitive != prevOverride || _seriesStyleEditor.MainRenderPrimitive != prevEffective)
            {
                OnPropertyChanged();
            }
        }
    }

    partial void OnSelectedIndicatorChanged(CoreIndicatorSettings? value)
    {
        SyncSelectionFromMaster(value);
        _seriesStyleEditor.Attach(value, () => OnPropertyChanged(nameof(SelectedMainRenderPrimitive)));
        OnPropertyChanged(nameof(SelectedMainSeriesVisible));
        OnPropertyChanged(nameof(SelectedMainRenderPrimitive));
        UpdateReferenceOptions();
    }

    partial void OnSelectedBaseIndicatorChanged(CoreIndicatorSettings? value)
    {
        if (_isSyncingSelection || value == null) return;
        _isSyncingSelection = true;
        try
        {
            SelectedSubWindowIndicator = null;
            SelectedIndicator = value;
        }
        finally
        {
            _isSyncingSelection = false;
        }
    }

    partial void OnSelectedSubWindowIndicatorChanged(CoreIndicatorSettings? value)
    {
        if (_isSyncingSelection || value == null) return;
        _isSyncingSelection = true;
        try
        {
            SelectedBaseIndicator = null;
            SelectedIndicator = value;
        }
        finally
        {
            _isSyncingSelection = false;
        }
    }

    private void SyncSelectionFromMaster(CoreIndicatorSettings? value)
    {
        if (_isSyncingSelection) return;
        _isSyncingSelection = true;
        try
        {
            if (value == null)
            {
                SelectedBaseIndicator = null;
                SelectedSubWindowIndicator = null;
            }
            else if (IsBaseIndicator(value))
            {
                SelectedBaseIndicator = value;
                SelectedSubWindowIndicator = null;
            }
            else
            {
                SelectedSubWindowIndicator = value;
                SelectedBaseIndicator = null;
            }
        }
        finally
        {
            _isSyncingSelection = false;
        }
    }

    /// <summary>
    /// Available source indicators that can be chained as input series (excluding self).
    /// </summary>
    public ObservableCollection<IndicatorReferenceOption> AvailableSourceIndicators { get; } = new();

    /// <summary>
    /// Available dynamic period drivers (excluding self).
    /// </summary>
    public ObservableCollection<IndicatorReferenceOption> AvailableDynamicPeriodDrivers { get; } = new();

    /// <summary>
    /// Guards SelectedSourceIndicatorOption/SelectedDynamicPeriodDriverOption from being overwritten
    /// by the transient null SelectedItem that SelectingItemsControl reports while UpdateReferenceOptions()
    /// clears and repopulates the bound ObservableCollection (see UpdateReferenceOptions remarks).
    /// </summary>
    private bool _isRefreshingReferenceOptions;
    private DynamicPeriodEditSession? _periodEdit;

    public IndicatorReferenceOption? SelectedSourceIndicatorOption
    {
        get
        {
            if (SelectedIndicator == null || string.IsNullOrEmpty(SelectedIndicator.SourceIndicatorId))
                return AvailableSourceIndicators.FirstOrDefault();
            return AvailableSourceIndicators.FirstOrDefault(o => o.Id == SelectedIndicator.SourceIndicatorId)
                   ?? AvailableSourceIndicators.FirstOrDefault();
        }
        set
        {
            if (_isRefreshingReferenceOptions) return;
            if (SelectedIndicator != null)
            {
                SelectedIndicator.SourceIndicatorId = value?.Id;
                IndicatorTimeframeUiRules.ResetIfChained(SelectedIndicator);

                if (value != null && !string.IsNullOrEmpty(value.Id))
                {
                    if (!value.IsOverlay)
                    {
                        // Source indicator is in sub-window: switch target indicator to sub-window
                        SelectedIndicator.IsOverlay = false;
                        SelectedIndicator.OverlayPanelId = value.OverlayPanelId;
                    }
                    else
                    {
                        // Source indicator is in main window: restore default IsOverlay
                        if (SelectedIndicator.TypeEnum.HasValue)
                        {
                            var defaultSettings = GetEffectiveDefaultSettings(SelectedIndicator.TypeEnum.Value);
                            SelectedIndicator.IsOverlay = defaultSettings.IsOverlay;
                        }
                    }
                }
                else
                {
                    // Reverted to price/default: restore native IsOverlay
                    if (SelectedIndicator.TypeEnum.HasValue)
                    {
                        var defaultSettings = GetEffectiveDefaultSettings(SelectedIndicator.TypeEnum.Value);
                        SelectedIndicator.IsOverlay = defaultSettings.IsOverlay;
                    }
                }

                ReclassifyIndicator(SelectedIndicator);

                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedOverlayPanelOption));
                OnPropertyChanged(nameof(ShowPanelSelector));
                OnPropertyChanged(nameof(IsPriceTypeEnabled));
                OnPropertyChanged(nameof(PriceTypeToolTip));
                NotifyTimeframeRowChanged();
                OnPropertyChanged(nameof(HasSubWindowIndicators));
            }
        }
    }

    public IndicatorReferenceOption? SelectedDynamicPeriodDriverOption
    {
        get
        {
            if (SelectedIndicator == null || string.IsNullOrEmpty(SelectedIndicator.DynamicPeriodIndicatorId))
                return AvailableDynamicPeriodDrivers.FirstOrDefault();
            return AvailableDynamicPeriodDrivers.FirstOrDefault(o => o.Id == SelectedIndicator.DynamicPeriodIndicatorId)
                   ?? AvailableDynamicPeriodDrivers.FirstOrDefault();
        }
        set
        {
            if (_isRefreshingReferenceOptions) return;
            if (SelectedIndicator != null)
            {
                var consumer = SelectedIndicator;
                void Bind()
                {
                    consumer.DynamicPeriodIndicatorId = value?.Id;
                    IndicatorTimeframeUiRules.ResetIfChained(consumer);
                }
                if (consumer.DynamicPeriodIndicatorId != value?.Id && _periodEdit != null)
                    _periodEdit.Choose(consumer, value, Bind);
                else Bind();
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasDynamicPeriodDriver));
                OnPropertyChanged(nameof(HiddenParameterTags));
                NotifyTimeframeRowChanged();
            }
        }
    }

    /// <summary>
    /// Computed pass-through over SelectedIndicator.DynamicPeriodIndicatorId, exposed as a checkbox-friendly
    /// boolean. Turning it on auto-selects the first available driver (if any); turning it off clears the
    /// driver id (reverting SelectedDynamicPeriodDriverOption to the "(None / Static Parameter)" sentinel).
    /// No independent state is stored, so this can never desync from the combobox selection.
    /// </summary>
    public bool HasDynamicPeriodDriver
    {
        get => DynamicPeriodDriverHelper.GetHasDynamicPeriodDriver(SelectedIndicator);
        set
        {
            if (SelectedIndicator == null) return;

            var consumer = SelectedIndicator;
            bool changed = false;
            void Toggle()
            {
                changed = DynamicPeriodDriverHelper.TrySetHasDynamicPeriodDriver(consumer, AvailableDynamicPeriodDrivers, value);
                IndicatorTimeframeUiRules.ResetIfChained(consumer);
            }
            if (_periodEdit != null) _periodEdit.Toggle(consumer, Toggle);
            else Toggle();
            OnPropertyChanged();
            if (changed)
            {
                OnPropertyChanged(nameof(SelectedDynamicPeriodDriverOption));
                OnPropertyChanged(nameof(HiddenParameterTags));
            }
            NotifyTimeframeRowChanged();
        }
    }

    /// <summary>
    /// Parameter tags to hide in the reflection-based settings panel for the selected indicator,
    /// derived from HasDynamicPeriodDriver. Always empty (see
    /// DynamicPeriodDriverHelper.GetHiddenParameterTags); kept as an extensibility point for
    /// ParameterViewBuilder.
    /// </summary>
    public IReadOnlyCollection<string> HiddenParameterTags =>
        DynamicPeriodDriverHelper.GetHiddenParameterTags(HasDynamicPeriodDriver);

    /// <summary>
    /// Whether the currently selected indicator's parameter object supports dynamic period driver.
    /// Used as capability gate to show/hide the dynamic period driver checkbox and dropdown.
    /// </summary>
    public bool SupportsDynamicPeriod =>
        DynamicPeriodDriverHelper.GetSupportsDynamicPeriod(SelectedIndicator?.ParameterObject);

    /// <summary>
    /// Rebuilds AvailableSourceIndicators/AvailableDynamicPeriodDrivers for the current SelectedIndicator.
    /// PopulateReferenceOptions() clears the ObservableCollections before re-adding items; while cleared,
    /// the ComboBoxes bound to them (SelectedItem, Mode=TwoWay) transiently report a null selection, which
    /// would otherwise flow back through SelectedSourceIndicatorOption/SelectedDynamicPeriodDriverOption and
    /// null out SourceIndicatorId/DynamicPeriodIndicatorId on the indicator now selected. _isRefreshingReferenceOptions
    /// suppresses those setters for the duration of the rebuild so only genuine user selections can write through.
    /// </summary>
    public void UpdateReferenceOptions()
    {
        if (_isDisposed || _isRefreshingReferenceOptions) return;
        _isRefreshingReferenceOptions = true;
        try
        {
            var registeredSources = _sourceIndicatorService?.GetSourceIndicators();
            var registeredDrivers = _dynamicPeriodDriverService?.GetDynamicPeriodDrivers();
            IndicatorReferenceHelper.PopulateReferenceOptions(
                AvailableSourceIndicators,
                AvailableDynamicPeriodDrivers,
                Indicators,
                SelectedIndicator?.Id,
                SelectedIndicator?.SourceIndicatorId,
                SelectedIndicator?.DynamicPeriodIndicatorId,
                registeredSources,
                registeredDrivers,
                SelectedIndicator, _periodEdit);
        }
        finally
        {
            _isRefreshingReferenceOptions = false;
        }

        OnPropertyChanged(nameof(SelectedSourceIndicatorOption));
        OnPropertyChanged(nameof(SelectedDynamicPeriodDriverOption));
        OnPropertyChanged(nameof(HasDynamicPeriodDriver));
        OnPropertyChanged(nameof(HiddenParameterTags));
        OnPropertyChanged(nameof(SupportsDynamicPeriod));
        OnPropertyChanged(nameof(ShowPriceTypeAndSourceIndicator));
        OnPropertyChanged(nameof(IsPriceTypeEnabled));
        OnPropertyChanged(nameof(PriceTypeToolTip));
        NotifyTimeframeRowChanged();
    }

    /// <summary>The Timeframe choices in scale order (Same as Chart, Weekly, Monthly).</summary>
    public IReadOnlyList<IndicatorTimeframe> TimeframeOptions => IndicatorTimeframeUiRules.Options;

    /// <summary>Whether the Timeframe row is shown: the setting applies to the selected indicator (see <see cref="IndicatorTimeframePolicy"/>).</summary>
    public bool ShowTimeframe => IndicatorTimeframeUiRules.IsShown(SelectedIndicator);

    /// <summary>Whether the Timeframe row can be edited: not while the indicator reads, or is read by, another indicator.</summary>
    public bool IsTimeframeEnabled => IndicatorTimeframeUiRules.IsEnabled(SelectedIndicator, Indicators);

    /// <summary>Why the row is disabled; null while it is enabled or hidden.</summary>
    public string? TimeframeToolTip => IndicatorTimeframeUiRules.ToolTip(SelectedIndicator, Indicators);

    private void NotifyTimeframeRowChanged()
    {
        OnPropertyChanged(nameof(ShowTimeframe));
        OnPropertyChanged(nameof(IsTimeframeEnabled));
        OnPropertyChanged(nameof(TimeframeToolTip));
    }

    /// <summary>
    /// Whether Price Type and Base Indicator options should be displayed in Card 1.
    /// Hidden for indicators like VolumeProfile that calculate distribution across High/Low/Volume and do not support single price or source series.
    /// </summary>
    public bool ShowPriceTypeAndSourceIndicator =>
        SelectedIndicator != null && SelectedIndicator.TypeEnum != IndicatorType.VolumeProfile;

    /// <summary>
    /// Whether the Price Type dropdown is enabled.
    /// Disabled when a Base Indicator is selected, because the indicator uses the Base Indicator's series instead of candle price.
    /// </summary>
    public bool IsPriceTypeEnabled =>
        ShowPriceTypeAndSourceIndicator &&
        (SelectedSourceIndicatorOption == null || string.IsNullOrEmpty(SelectedSourceIndicatorOption.Id));

    /// <summary>
    /// Tooltip explaining why Price Type is disabled when a Base Indicator is selected.
    /// Returns null when Price Type is enabled or hidden, so no tooltip is displayed.
    /// </summary>
    public string? PriceTypeToolTip => !IsPriceTypeEnabled && ShowPriceTypeAndSourceIndicator
        ? LocalizationManager.Instance["Tooltip_PriceTypeDisabled"]
        : null;

    public bool ShowThicknessAndOffset => SelectedIndicator?.TypeEnum != IndicatorType.GranvilleLaw;

    /// <summary>The Dot Size row is shown for the four block chart overlays only (the only indicators that draw dots from this setting).</summary>
    public bool ShowDotSize => StockAnalyzer.Core.Models.Indicators.Chart.BlockChartOverlayTypes.Contains(SelectedIndicator?.TypeEnum);
    public bool ShowUpDownColors => SelectedIndicator?.TypeEnum != IndicatorType.GranvilleLaw;

    /// <summary>
    /// Panel selector is visible only for non-overlay, non-GranvilleLaw indicators.
    /// </summary>
    public bool ShowPanelSelector => SelectedIndicator != null
        && !SelectedIndicator.IsOverlay
        && SelectedIndicator.TypeEnum != IndicatorType.GranvilleLaw
        && SelectedIndicator.TypeEnum != IndicatorType.VolumeProfile;

    public bool ShowSignals => SelectedIndicator != null &&
        (SelectedIndicator.SeriesColors.Any(c => c.TargetSeries.Contains("Signals")) ||
         SelectedIndicator.TypeEnum == IndicatorType.MACD ||
         SelectedIndicator.TypeEnum == IndicatorType.NATR);

    [ObservableProperty]
    private bool? _dialogResult;

    /// <summary>
    /// True when the Library tab is active; false when Active tab is active.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActiveMode))]
    [NotifyPropertyChangedFor(nameof(IsTemplatesCategory))]
    [NotifyPropertyChangedFor(nameof(IsNotTemplatesCategory))]
    private bool _isLibraryMode;

    /// <summary>
    /// Computed inverse of IsLibraryMode for Active tab visibility.
    /// </summary>
    public bool IsActiveMode => !IsLibraryMode;

    /// <summary>
    /// Search text for filtering the library catalog.
    /// </summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>
    /// Currently selected category filter in the Library tab. Null means "All".
    /// </summary>
    [ObservableProperty]
    private CoreIndicatorCategory? _selectedCategory;

    public Action<bool?>? RequestClose { get; set; }
    public Action<IEnumerable<CoreIndicatorSettings>>? OnApplyCallback { get; set; }

    public IToastNotificationService ToastService { get; }

    public ObservableCollection<CoreIndicatorSettings> Indicators { get; } = new();

    /// <summary>
    /// Registered indicators that render on the Main Window (IsOverlay == true).
    /// </summary>
    public ObservableCollection<CoreIndicatorSettings> BaseIndicators { get; } = new();

    /// <summary>
    /// Registered indicators that render in Sub-Window panels (IsOverlay == false).
    /// </summary>
    public ObservableCollection<CoreIndicatorSettings> SubWindowIndicators { get; } = new();

    [ObservableProperty]
    private CoreIndicatorSettings? _selectedBaseIndicator;

    [ObservableProperty]
    private CoreIndicatorSettings? _selectedSubWindowIndicator;

    private bool _isSyncingSelection;

    /// <summary>
    /// Whether there is at least one registered sub-window indicator.
    /// Controls the dynamic visibility of the Sub-Window Panel section in the Active tab.
    /// </summary>
    public bool HasSubWindowIndicators => SubWindowIndicators.Count > 0;

    /// <summary>
    /// Classification predicate for whether an indicator belongs to Base Indicators (Main Window)
    /// vs Sub-Window Panel indicators.
    /// </summary>
    public static bool IsBaseIndicator(CoreIndicatorSettings setting) => setting.IsOverlay;

    /// <summary>
    /// Synchronizes the master Indicators collection with the concatenated order of
    /// BaseIndicators followed by SubWindowIndicators, and notifies HasSubWindowIndicators.
    /// </summary>
    private void SyncMasterIndicatorsFromPartitions()
    {
        var targetList = BaseIndicators.Concat(SubWindowIndicators).ToList();
        if (!Indicators.SequenceEqual(targetList))
        {
            Indicators.Clear();
            foreach (var item in targetList)
            {
                Indicators.Add(item);
            }
        }
        OnPropertyChanged(nameof(HasSubWindowIndicators));
    }

    /// <summary>
    /// Reclassifies an indicator between BaseIndicators and SubWindowIndicators if its IsOverlay
    /// state has changed, maintaining master list synchronization.
    /// </summary>
    private void ReclassifyIndicator(CoreIndicatorSettings indicator)
    {
        bool isBase = IsBaseIndicator(indicator);
        bool inBase = BaseIndicators.Contains(indicator);
        bool inSub = SubWindowIndicators.Contains(indicator);

        if (isBase && !inBase)
        {
            if (inSub) SubWindowIndicators.Remove(indicator);
            BaseIndicators.Add(indicator);
            SyncMasterIndicatorsFromPartitions();
            SyncSelectionFromMaster(indicator);
            OnPropertyChanged(nameof(ShowPanelSelector));
            OnPropertyChanged(nameof(HasSubWindowIndicators));
        }
        else if (!isBase && !inSub)
        {
            if (inBase) BaseIndicators.Remove(indicator);
            SubWindowIndicators.Add(indicator);
            SyncMasterIndicatorsFromPartitions();
            SyncSelectionFromMaster(indicator);
            OnPropertyChanged(nameof(ShowPanelSelector));
            OnPropertyChanged(nameof(HasSubWindowIndicators));
        }
    }

    /// <summary>
    /// Moves an indicator within its partition (BaseIndicators or SubWindowIndicators).
    /// Cross-partition moves and inside drops are rejected.
    /// </summary>
    public ConditionMoveResult MoveIndicator(CoreIndicatorSettings? source, CoreIndicatorSettings? target, ConditionDropPlacement placement)
    {
        if (source == null || target == null || placement == ConditionDropPlacement.Inside)
            return ConditionMoveResult.Rejected;

        if (source.IsOverlay != target.IsOverlay)
            return ConditionMoveResult.Rejected;

        if (!Indicators.Contains(source) || !Indicators.Contains(target))
            return ConditionMoveResult.Rejected;

        var partition = source.IsOverlay ? BaseIndicators : SubWindowIndicators;
        int oldIndex = partition.IndexOf(source);
        int targetIndex = partition.IndexOf(target);

        if (oldIndex < 0 || targetIndex < 0)
            return ConditionMoveResult.Rejected;

        int rawIndex = placement == ConditionDropPlacement.Before ? targetIndex : targetIndex + 1;
        int newIndex = oldIndex < rawIndex ? rawIndex - 1 : rawIndex;
        newIndex = Math.Clamp(newIndex, 0, partition.Count - 1);

        if (oldIndex == newIndex)
            return ConditionMoveResult.Unchanged;

        partition.Move(oldIndex, newIndex);
        SyncMasterIndicatorsFromPartitions();
        SyncSelectionFromMaster(source);
        return ConditionMoveResult.Moved;
    }

    /// <summary>
    /// All available indicator catalog items for the Library grid.
    /// </summary>
    public ObservableCollection<IndicatorCatalogItem> AllCatalogItems { get; } = new();

    /// <summary>
    /// Filtered catalog items based on search text and selected category.
    /// </summary>
    public ObservableCollection<IndicatorCatalogItem> FilteredCatalogItems { get; } = new();

    /// <summary>
    /// Currently selected catalog item in Library mode.
    /// </summary>
    [ObservableProperty]
    private IndicatorCatalogItem? _selectedCatalogItem;

    /// <summary>
    /// Editable default settings for the selected catalog item in Library mode.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLibraryUpDownColors))]
    private CoreIndicatorSettings? _selectedLibraryIndicatorSettings;

    /// <summary>
    /// When true, displays indicator names in short format (e.g. SMA(20)). Default false (Long format).
    /// </summary>
    [ObservableProperty]
    private bool _useShortName;

    /// <summary>
    /// Live preview name displayed in the Library right configuration header.
    /// </summary>
    [ObservableProperty]
    private string _libraryIndicatorPreviewName = string.Empty;

    public bool ShowLibraryUpDownColors => SelectedLibraryIndicatorSettings?.TypeEnum != IndicatorType.GranvilleLaw;

    /// <summary>
    /// All available categories for the accordion filter.
    /// </summary>
    public ObservableCollection<CoreIndicatorCategory> Categories { get; } = new();

    /// <summary>
    /// Panel selection options for the overlay panel ComboBox.
    /// Index 0 = Default (own panel), 1-6 = Panel A through F.
    /// </summary>
    public List<string> PanelOptions { get; } = BuildPanelOptions();

    /// <summary>
    /// Gets/sets the selected overlay panel option for the currently selected indicator.
    /// Maps between the ComboBox display string and CoreIndicatorSettings.OverlayPanelId.
    /// </summary>
    public string SelectedOverlayPanelOption
    {
        get
        {
            var id = SelectedIndicator?.OverlayPanelId;
            if (string.IsNullOrEmpty(id)) return PanelOptions[0]; // Default
            var match = PanelOptions.FirstOrDefault(o => o.EndsWith(id));
            return match ?? PanelOptions[0];
        }
        set
        {
            if (SelectedIndicator == null) return;
            if (value == PanelOptions[0])
            {
                SelectedIndicator.OverlayPanelId = null;
            }
            else
            {
                // Extract the panel letter from "Panel A", "Panel B", etc.
                var parts = value.Split(' ');
                SelectedIndicator.OverlayPanelId = parts.Length > 1 ? parts[^1] : value;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowSignals));
        }
    }

    private static List<string> BuildPanelOptions()
    {
        var defaultLabel = LocalizationManager.Instance["Panel_Default"];
        var prefix = LocalizationManager.Instance["Panel_GroupPrefix"];
        return new List<string>
        {
            defaultLabel,
            $"{prefix} A",
            $"{prefix} B",
            $"{prefix} C",
            $"{prefix} D",
            $"{prefix} E",
            $"{prefix} F"
        };
    }

    /// <summary>
    /// Available price types for price source selection.
    /// Ordered as Open, High, Low, Close, Median, Typical, Weighted via PriceDataHelper.
    /// </summary>
    public IReadOnlyList<PriceType> PriceTypeOptions { get; } = PriceDataHelper.PriceTypeOptions;

    private readonly IDialogService _dialogService;
    private readonly IIndicatorFactory _indicatorFactory;
    private readonly IIndicatorUserDefaultService _userDefaultService;
    private readonly ISourceIndicatorService? _sourceIndicatorService;
    private readonly IDynamicPeriodDriverService? _dynamicPeriodDriverService;
    private readonly Dictionary<IndicatorType, CoreIndicatorSettings> _systemDefaultSettingsCache = new();
    private readonly Dictionary<IndicatorType, CoreIndicatorSettings> _userDefaultSettingsCache = new();

    public IndicatorSettingsDialogViewModel(
        IDialogService dialogService,
        IIndicatorFactory indicatorFactory,
        IToastNotificationService toastService,
        ITemplateService templateService,
        IIndicatorUserDefaultService? userDefaultService = null,
        ISourceIndicatorService? sourceIndicatorService = null,
        ILogger<IndicatorSettingsDialogViewModel>? logger = null,
        IDynamicPeriodDriverService? dynamicPeriodDriverService = null)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(indicatorFactory);
        ArgumentNullException.ThrowIfNull(toastService);
        ArgumentNullException.ThrowIfNull(templateService);

        _dialogService = dialogService;
        _indicatorFactory = indicatorFactory;
        ToastService = toastService;
        _templateCrud = new TemplateCrudHelper<IndicatorTemplate>(templateService, toastService, TemplateType.Indicator);
        _userDefaultService = userDefaultService ?? new IndicatorUserDefaultService();
        _sourceIndicatorService = sourceIndicatorService;
        _dynamicPeriodDriverService = dynamicPeriodDriverService;
        _logger = logger ?? NullLogger<IndicatorSettingsDialogViewModel>.Instance;

        WeakReferenceMessenger.Default.Register<SingleIndicatorSettingsChangedMessage>(this);

        // Build the dynamic system default settings cache
        var staticDefaults = DefaultCoreIndicatorSettings.GetDefault();
        foreach (var type in _indicatorFactory.GetRegisteredTypes())
        {
            var oldDefault = staticDefaults.FirstOrDefault(s => s.TypeEnum == type);
            if (oldDefault != null)
            {
                _systemDefaultSettingsCache[type] = oldDefault;
            }
            else
            {
                var inst = _indicatorFactory.Create(type);
                if (inst != null)
                {
                    var settings = inst.GetDefaultSettings();
                    settings.TypeEnum = type; // ensure TypeEnum is set explicitly
                    _systemDefaultSettingsCache[type] = settings;
                }
            }
        }

        // Load user defaults from persistent storage
        try
        {
            var loadedUserDefaults = _userDefaultService.LoadUserDefaults();
            foreach (var kvp in loadedUserDefaults)
            {
                _userDefaultSettingsCache[kvp.Key] = kvp.Value;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load indicator user defaults on initialization");
        }

        BuildCatalog();
        LocalizationManager.Instance.LocaleChanged += RefreshCatalogCaptions;

        // Load templates asynchronously
        _ = LoadTemplatesAsync();
    }

    public CoreIndicatorSettings GetEffectiveDefaultSettings(IndicatorType type)
    {
        if (_userDefaultSettingsCache.TryGetValue(type, out var userDefault))
        {
            return userDefault.Clone();
        }
        if (_systemDefaultSettingsCache.TryGetValue(type, out var sysDefault))
        {
            return sysDefault.Clone();
        }
        return new CoreIndicatorSettings { TypeEnum = type, IsEnabled = true };
    }

    public CoreIndicatorSettings GetSystemDefaultSettings(IndicatorType type)
    {
        if (_systemDefaultSettingsCache.TryGetValue(type, out var sysDefault))
        {
            return sysDefault.Clone();
        }
        return new CoreIndicatorSettings { TypeEnum = type, IsEnabled = true };
    }

    public void Initialize(IEnumerable<CoreIndicatorSettings> currentIndicators)
    {
        if (_isDisposed) return;
        _periodEdit = (currentIndicators as DynamicPeriodSettingsCollection)?.BeginEdit(UpdateReferenceOptions);
        BaseIndicators.Clear();
        SubWindowIndicators.Clear();
        Indicators.Clear();
        if (currentIndicators != null)
        {
            foreach (var indicator in currentIndicators.ToList())
            {
                // Deep clone to isolate from main window until Apply/Save
                var clone = indicator.Clone();
                clone.Id = indicator.Id; // Prevent duplicate IDs but match the original for single-indicator apply
                DefaultCoreIndicatorSettings.AutoHeal(clone);
                if (clone.TypeEnum == IndicatorType.Price && (string.IsNullOrEmpty(clone.DisplayName) || clone.DisplayName == "Price"))
                {
                    clone.UpdateDisplayName();
                }

                if (IsBaseIndicator(clone))
                {
                    BaseIndicators.Add(clone);
                }
                else
                {
                    SubWindowIndicators.Add(clone);
                }
            }
        }

        SyncMasterIndicatorsFromPartitions();

        if (Indicators.Any())
        {
            SelectedIndicator = Indicators.First();
        }

        UpdateReferenceOptions();

        // Start in Active mode
        IsLibraryMode = false;
    }

    /// <summary>
    /// Builds the full catalog of all available indicators from the factory cache,
    /// so new plugins automatically appear.
    /// </summary>
    private void BuildCatalog()
    {
        AllCatalogItems.Clear();
        Categories.Clear();

        var tempItems = new List<IndicatorCatalogItem>();

        foreach (var kvp in _systemDefaultSettingsCache)
        {
            var type = kvp.Key;
            var settings = kvp.Value;
            // Price is listed in its own category; legacy combined types in HiddenLegacyIndicatorTypes are hidden from new-add UI while staying registered for saved workspaces/Core/Screener/MCP.
            if (type == IndicatorType.Price || DefaultCoreIndicatorSettings.HiddenLegacyIndicatorTypes.Contains(type)) continue;

            tempItems.Add(new IndicatorCatalogItem
            {
                Type = type,
                DisplayName = type.GetDescription(),
                ShortName = type.ToString(),
                Category = settings.Category,
            });
        }

        // Sort alphabetically by ShortName for better searchability
        foreach (var item in tempItems.OrderBy(i => i.ShortName))
        {
            item.RefreshCaption(LocalizationManager.Instance);
            AllCatalogItems.Add(item);
        }

        // Populate unique categories in enum order
        var uniqueCategories = AllCatalogItems
            .Select(item => item.Category)
            .Distinct()
            .OrderBy(c => c);

        foreach (var category in uniqueCategories)
        {
            Categories.Add(category);
        }

        // Show all items initially
        ApplyFilters();
    }

    private void RefreshCatalogCaptions(object? sender, EventArgs args)
    {
        // Keep row identity (including PriceType) and the unsaved library editor intact.
        if (_isDisposed) return;
        foreach (var item in AllCatalogItems)
            item.RefreshCaption(LocalizationManager.Instance);
    }

    /// <summary>
    /// Applies both search text and category filters to the catalog.
    /// </summary>
    private void ApplyFilters()
    {
        if (_isDisposed) return;
        FilteredCatalogItems.Clear();

        IEnumerable<IndicatorCatalogItem> filtered;

        if (IsPriceSelected)
        {
            filtered = PriceCatalogItems;
        }
        else
        {
            filtered = AllCatalogItems;
            if (SelectedCategory.HasValue)
            {
                filtered = filtered.Where(item => item.Category == SelectedCategory.Value);
            }
        }

        // Filter by search text
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var searchText = SearchText.Trim();
            filtered = filtered.Where(item =>
                item.DisplayName.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
                item.ShortName.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
                IndicatorMethodDiscovery.Matches(item.Type, searchText));
        }

        foreach (var item in filtered)
        {
            FilteredCatalogItems.Add(item);
        }

        if (SelectedCatalogItem == null || !FilteredCatalogItems.Contains(SelectedCatalogItem))
        {
            SelectedCatalogItem = FilteredCatalogItems.FirstOrDefault();
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilters();

    partial void OnSelectedCatalogItemChanged(IndicatorCatalogItem? value)
    {
        if (value == null)
        {
            if (SelectedLibraryIndicatorSettings?.ParameterObject != null)
            {
                SelectedLibraryIndicatorSettings.ParameterObject.PropertyChanged -= OnLibraryParameterChanged;
            }
            SelectedLibraryIndicatorSettings = null;
            LibraryIndicatorPreviewName = string.Empty;
            return;
        }

        if (SelectedLibraryIndicatorSettings?.ParameterObject != null)
        {
            SelectedLibraryIndicatorSettings.ParameterObject.PropertyChanged -= OnLibraryParameterChanged;
        }

        SelectedLibraryIndicatorSettings = GetEffectiveDefaultSettings(value.Type);
        SelectedLibraryIndicatorSettings.UseShortName = UseShortName;

        if (value.Type == IndicatorType.Price && value.PriceType.HasValue)
        {
            SelectedLibraryIndicatorSettings.PriceSource = value.PriceType.Value;
            SelectedLibraryIndicatorSettings.DisplayName = value.DisplayName;
        }

        if (SelectedLibraryIndicatorSettings.ParameterObject != null)
        {
            SelectedLibraryIndicatorSettings.ParameterObject.PropertyChanged += OnLibraryParameterChanged;
        }

        UpdateLibraryIndicatorPreviewName();
    }

    partial void OnUseShortNameChanged(bool value)
    {
        if (SelectedLibraryIndicatorSettings != null)
        {
            SelectedLibraryIndicatorSettings.UseShortName = value;
        }
        UpdateLibraryIndicatorPreviewName();
    }

    private void OnLibraryParameterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        UpdateLibraryIndicatorPreviewName();
    }

    public void UpdateLibraryIndicatorPreviewName()
    {
        if (SelectedCatalogItem == null || SelectedLibraryIndicatorSettings == null)
        {
            LibraryIndicatorPreviewName = string.Empty;
            return;
        }

        if (SelectedCatalogItem.Type == IndicatorType.Price)
        {
            LibraryIndicatorPreviewName = UseShortName
                ? SelectedCatalogItem.ShortName
                : SelectedCatalogItem.DisplayName;
            return;
        }

        string baseName = UseShortName
            ? SelectedCatalogItem.ShortName
            : SelectedCatalogItem.DisplayName;

        if (SelectedLibraryIndicatorSettings.ParameterObject != null)
        {
            string paramDisplayName = SelectedLibraryIndicatorSettings.ParameterObject.GetDisplayName(baseName);
            if (UseShortName)
            {
                LibraryIndicatorPreviewName = paramDisplayName.Replace(" (", "(");
            }
            else
            {
                LibraryIndicatorPreviewName = paramDisplayName;
            }
        }
        else
        {
            LibraryIndicatorPreviewName = baseName;
        }
    }

    partial void OnIsLibraryModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsTemplatesCategory));
        OnPropertyChanged(nameof(IsNotTemplatesCategory));
        OnPropertyChanged(nameof(IsPriceCategory));
    }

    partial void OnSelectedCategoryChanged(CoreIndicatorCategory? value)
    {
        if (value != null)
        {
            IsTemplatesSelected = false;
            IsPriceSelected = false;
        }
        ApplyFilters();
        OnPropertyChanged(nameof(IsTemplatesCategory));
        OnPropertyChanged(nameof(IsNotTemplatesCategory));
        OnPropertyChanged(nameof(IsPriceCategory));
    }

    partial void OnIsTemplatesSelectedChanged(bool value)
    {
        if (value)
        {
            SelectedCategory = null;
            IsPriceSelected = false;
        }
        OnPropertyChanged(nameof(IsTemplatesCategory));
        OnPropertyChanged(nameof(IsNotTemplatesCategory));
        OnPropertyChanged(nameof(IsPriceCategory));
    }

    partial void OnSelectedTemplateChanged(IndicatorTemplate? value) => RefreshSelectedTemplatePreview();

    /// <summary>
    /// Rebuilds <see cref="SelectedTemplateIndicatorNames"/> from <see cref="SelectedTemplate"/>.
    /// Called on selection change and again after an in-place overwrite save of the selected
    /// template, whose contents change without the selection reference changing. Names come from
    /// <see cref="CoreIndicatorSettings.GetFormattedDisplayName"/>, which is already parameterized,
    /// so it must not be passed through <c>ParameterObject.GetDisplayName</c> a second time.
    /// </summary>
    private void RefreshSelectedTemplatePreview()
    {
        SelectedTemplateIndicatorNames.Clear();
        if (SelectedTemplate is not { } value)
        {
            return;
        }

        foreach (var ind in value.Indicators)
        {
            SelectedTemplateIndicatorNames.Add(ind.GetFormattedDisplayName());
        }
    }

    [RelayCommand]
    private void SwitchToActive()
    {
        IsLibraryMode = false;
    }

    [RelayCommand]
    private void SwitchToLibrary()
    {
        IsLibraryMode = true;
    }

    [RelayCommand]
    private void SelectPrice()
    {
        IsTemplatesSelected = false;
        SelectedCategory = null;
        IsPriceSelected = true;
        ApplyFilters();
        OnPropertyChanged(nameof(IsTemplatesCategory));
        OnPropertyChanged(nameof(IsNotTemplatesCategory));
        OnPropertyChanged(nameof(IsPriceCategory));
    }

    [RelayCommand]
    private void SelectCategory(CoreIndicatorCategory? category)
    {
        IsPriceSelected = false;
        IsTemplatesSelected = false;
        // Toggle: if same category is clicked again, clear the filter
        SelectedCategory = SelectedCategory == category ? null : category;
    }

    [RelayCommand]
    private void ClearCategoryFilter()
    {
        IsTemplatesSelected = false;
        IsPriceSelected = false;
        SelectedCategory = null;
        ApplyFilters();
        OnPropertyChanged(nameof(IsTemplatesCategory));
        OnPropertyChanged(nameof(IsNotTemplatesCategory));
        OnPropertyChanged(nameof(IsPriceCategory));
    }

    /// <summary>
    /// Adds an indicator from the Library catalog.
    /// </summary>
    [RelayCommand]
    private void AddFromLibrary(IndicatorCatalogItem? catalogItem)
    {
        if (catalogItem == null) return;

        if (catalogItem.Type == IndicatorType.Price)
        {
            AddSelectedLibraryIndicator();
            return;
        }

        // If catalog item matches selected item, add with current configured settings
        if (SelectedCatalogItem != null && SelectedCatalogItem.Type == catalogItem.Type && SelectedLibraryIndicatorSettings != null)
        {
            AddSelectedLibraryIndicator();
        }
        else
        {
            AddIndicator(catalogItem.Type.ToString());
        }
    }

    /// <summary>
    /// Adds the currently configured library indicator to the Active tab with current parameters, colors, and name format.
    /// </summary>
    [RelayCommand]
    private void AddSelectedLibraryIndicator()
    {
        if (SelectedLibraryIndicatorSettings == null || SelectedCatalogItem == null) return;

        var newSettings = SelectedLibraryIndicatorSettings.Clone();
        newSettings.IsEnabled = true;
        newSettings.UseShortName = UseShortName;
        if (SelectedCatalogItem.Type == IndicatorType.Price && SelectedCatalogItem.PriceType.HasValue)
        {
            newSettings.PriceSource = SelectedCatalogItem.PriceType.Value;
        }
        newSettings.DisplayName = LibraryIndicatorPreviewName;

        if (IsBaseIndicator(newSettings))
        {
            BaseIndicators.Add(newSettings);
        }
        else
        {
            SubWindowIndicators.Add(newSettings);
        }
        SyncMasterIndicatorsFromPartitions();
        SelectedIndicator = newSettings;

        ToastService.ShowNotification($"{newSettings.DisplayName} {LocalizationManager.Instance["Msg_Added"] ?? "Added"}");
        Apply();
    }

    /// <summary>
    /// Saves the current configuration as the User Default preset for this indicator type.
    /// </summary>
    [RelayCommand]
    private async Task SetAsDefaultAsync()
    {
        var item = SelectedCatalogItem;
        if (SelectedLibraryIndicatorSettings == null || item == null) return;

        var userDefault = SelectedLibraryIndicatorSettings.Clone();
        userDefault.UseShortName = UseShortName;
        userDefault.DisplayName = LibraryIndicatorPreviewName;
        userDefault.IsEnabled = true;
        if (item.Type == IndicatorType.Price && item.PriceType.HasValue)
        {
            userDefault.PriceSource = item.PriceType.Value;
        }

        try
        {
            if (_userDefaultService is IndicatorUserDefaultService store)
            {
                if (!await store.SaveIfKnownAsync(userDefault)) return;
            }
            else await _userDefaultService.SaveUserDefaultAsync(userDefault);
        }
        catch (InvalidOperationException ex) when (DefaultCoreIndicatorSettings.IsLegacyTypeConflict(ex))
        {
            NotifyUserDefaultConflict(ex);
            return;
        }
        catch (Exception ex)
        {
            NotifyUserDefaultFailure(ex);
            return;
        }
        _userDefaultSettingsCache[item.Type] = userDefault;

        var msg = LocalizationManager.Instance["Msg_SavedAsDefault"] ?? "saved as default setting";
        ToastService.ShowNotification($"{userDefault.DisplayName} {msg}");
    }

    private void NotifyUserDefaultFailure(Exception error)
    {
        _logger.LogError(error, "Could not change indicator defaults.");
        ToastService.ShowNotification(LocalizationManager.Instance["Msg_IndicatorDefaultOperationFailed"]);
    }

    private void NotifyUserDefaultConflict(InvalidOperationException error)
    {
        _logger.LogWarning(error, "Indicator defaults were not changed due to a legacy type conflict.");
        ToastService.ShowNotification(LocalizationManager.Instance["Msg_IndicatorDefaultLegacyConflict"]);
    }

    /// <summary>
    /// Resets the current library indicator's settings and colors to effective defaults.
    /// </summary>
    [RelayCommand]
    private void ResetLibraryIndicatorSettings()
    {
        if (SelectedCatalogItem == null) return;

        if (SelectedLibraryIndicatorSettings?.ParameterObject != null)
        {
            SelectedLibraryIndicatorSettings.ParameterObject.PropertyChanged -= OnLibraryParameterChanged;
        }

        SelectedLibraryIndicatorSettings = GetEffectiveDefaultSettings(SelectedCatalogItem.Type);
        SelectedLibraryIndicatorSettings.UseShortName = UseShortName;

        if (SelectedLibraryIndicatorSettings.ParameterObject != null)
        {
            SelectedLibraryIndicatorSettings.ParameterObject.PropertyChanged += OnLibraryParameterChanged;
        }

        UpdateLibraryIndicatorPreviewName();
    }

    [RelayCommand]
    private void AddIndicator(string typeName)
    {
        if (Enum.TryParse<IndicatorType>(typeName, out var type))
        {
            var newSettings = GetEffectiveDefaultSettings(type);
            newSettings.IsEnabled = true; // Enable it so it renders
            newSettings.UseShortName = UseShortName;
            newSettings.UpdateDisplayName();

            if (IsBaseIndicator(newSettings))
            {
                BaseIndicators.Add(newSettings);
            }
            else
            {
                SubWindowIndicators.Add(newSettings);
            }
            SyncMasterIndicatorsFromPartitions();
            SelectedIndicator = newSettings;

            ToastService.ShowNotification($"{newSettings.DisplayName} {LocalizationManager.Instance["Msg_Added"] ?? "Added"}");

            // Auto-apply immediately to Main Window when added from library
            Apply();
        }
    }


    [RelayCommand]
    private void RemoveIndicator(CoreIndicatorSettings? settings)
    {
        if (settings != null)
        {
            bool removed = false;
            if (BaseIndicators.Contains(settings))
            {
                BaseIndicators.Remove(settings);
                removed = true;
            }
            else if (SubWindowIndicators.Contains(settings))
            {
                SubWindowIndicators.Remove(settings);
                removed = true;
            }

            if (removed)
            {
                // Cascade reset: if any remaining indicator referenced the removed indicator as SourceIndicatorId,
                // reset its SourceIndicatorId and restore its default IsOverlay if needed.
                foreach (var ind in BaseIndicators.Concat(SubWindowIndicators).ToList())
                {
                    if (ind.SourceIndicatorId == settings.Id)
                    {
                        ind.SourceIndicatorId = null;
                        if (ind.TypeEnum.HasValue)
                        {
                            var def = GetEffectiveDefaultSettings(ind.TypeEnum.Value);
                            ind.IsOverlay = def.IsOverlay;
                            ReclassifyIndicator(ind);
                        }
                    }
                }

                SyncMasterIndicatorsFromPartitions();
                if (SelectedIndicator == settings)
                {
                    SelectedIndicator = Indicators.FirstOrDefault();
                }
            }
        }
    }

    [RelayCommand]
    private void TurnOffIndicator(CoreIndicatorSettings? settings)
    {
        if (settings != null)
        {
            settings.IsEnabled = false;
        }
    }

    [RelayCommand]
    private void TurnOffAllIndicators()
    {
        foreach (var ind in Indicators)
        {
            ind.IsEnabled = false;
        }
    }

    [RelayCommand]
    private void RemoveAllIndicators()
    {
        _periodEdit?.Clear();
        BaseIndicators.Clear();
        SubWindowIndicators.Clear();
        Indicators.Clear();
        SelectedIndicator = null;
        OnPropertyChanged(nameof(HasSubWindowIndicators));
    }

    [RelayCommand]
    private void Save()
    {
        if (_isDisposed) return;
        var payload = Indicators.ToList();
        _periodEdit?.Stage(payload, payload);
        if (OnApplyCallback != null)
        {
            OnApplyCallback.Invoke(payload);
        }
        else
        {
            // Fallback: Send message to update Main Window
            WeakReferenceMessenger.Default.Send(new IndicatorSettingsChangedMessage(payload));
        }

        DialogResult = true;
        RequestClose?.Invoke(true);
    }

    [RelayCommand]
    private void Apply()
    {
        if (_isDisposed) return;
        var payload = Indicators.ToList();
        _periodEdit?.Stage(payload, payload);
        if (OnApplyCallback != null)
        {
            OnApplyCallback.Invoke(payload);
        }
        else
        {
            // Fallback: Send message to update Main Window WITHOUT closing
            WeakReferenceMessenger.Default.Send(new IndicatorSettingsChangedMessage(payload));
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _periodEdit?.Clear();
        DialogResult = false;
        RequestClose?.Invoke(false);
    }

    [RelayCommand]
    private async Task ResetAsync()
    {
        if (IsActiveMode)
        {
            if (SelectedIndicator == null || SelectedIndicator.TypeEnum == null) return;

            var sysDefault = GetSystemDefaultSettings(SelectedIndicator.TypeEnum.Value);
            var index = Indicators.IndexOf(SelectedIndicator);
            if (index >= 0)
            {
                sysDefault.IsEnabled = true;
                sysDefault.UpdateDisplayName();

                _periodEdit?.Forget(SelectedIndicator.Id);
                Indicators[index] = sysDefault;
                SelectedIndicator = sysDefault;

                var msg = LocalizationManager.Instance["Msg_ResetToSystemDefault"] ?? "Reset to system default";
                ToastService.ShowNotification(msg);
            }
        }
        else
        {
            var item = SelectedCatalogItem;
            if (item == null) return;

            var editor = SelectedLibraryIndicatorSettings;
            try
            {
                if (_userDefaultService is IndicatorUserDefaultService store)
                {
                    if (!await store.ResetIfPresentAsync(item.Type)) return;
                }
                else await _userDefaultService.ResetToSystemDefaultAsync(item.Type);
            }
            catch (InvalidOperationException ex) when (DefaultCoreIndicatorSettings.IsLegacyTypeConflict(ex))
            {
                NotifyUserDefaultConflict(ex);
                return;
            }
            catch (Exception ex)
            {
                NotifyUserDefaultFailure(ex);
                return;
            }
            _userDefaultSettingsCache.Remove(item.Type);

            // A new selection or editor may have replaced the original while the reset was pending.
            if (ReferenceEquals(SelectedCatalogItem, item) && ReferenceEquals(SelectedLibraryIndicatorSettings, editor))
            {
                if (editor?.ParameterObject != null)
                {
                    editor.ParameterObject.PropertyChanged -= OnLibraryParameterChanged;
                }

                SelectedLibraryIndicatorSettings = GetSystemDefaultSettings(item.Type);
                if (SelectedLibraryIndicatorSettings.ParameterObject != null)
                {
                    SelectedLibraryIndicatorSettings.ParameterObject.PropertyChanged += OnLibraryParameterChanged;
                }

                UpdateLibraryIndicatorPreviewName();
            }

            var msg = LocalizationManager.Instance["Msg_ResetToSystemDefault"] ?? "Reset to system default";
            ToastService.ShowNotification(msg);
        }
    }

    public void Receive(SingleIndicatorSettingsChangedMessage message)
    {
        if (message.Value != null)
        {
            var existing = Indicators.FirstOrDefault(i => i.Id == message.Value.Id);
            if (existing != null)
            {
                int index = Indicators.IndexOf(existing);
                if (index >= 0)
                {
                    bool wasSelected = (SelectedIndicator?.Id == message.Value.Id);

                    // Replace the item in the collection
                    Indicators[index] = message.Value;

                    if (wasSelected)
                    {
                        // Explicitly assigning triggers property changed for Avalonia bindings
                        SelectedIndicator = Indicators[index];
                    }
                }
            }
            else
            {
                UpdateReferenceOptions();
            }
        }
    }

    [RelayCommand]
    private async Task OpenSourceIndicatorSettingsAsync()
    {
        await _dialogService.ShowSourceIndicatorRegistrationDialogAsync();
        UpdateReferenceOptions();
    }

    [RelayCommand]
    private async Task OpenDynamicPeriodDriverSettingsAsync()
    {
        await _dialogService.ShowDynamicPeriodDriverRegistrationDialogAsync();
        UpdateReferenceOptions();
    }

    [RelayCommand]
    private void SelectTemplates()
    {
        IsTemplatesSelected = true;
    }

    [RelayCommand]
    private async Task SaveTemplateAsync()
    {
        if (_isDisposed || _templateCrud.IsBusy) return;
        if (string.IsNullOrWhiteSpace(NewTemplateName)) return;
        if (!Indicators.Any()) return;

        var trimmedName = NewTemplateName.Trim();
        await _templateCrud.SaveAsync(
            trimmedName,
            Templates,
            build: existing =>
            {
                var template = existing ?? new IndicatorTemplate
                {
                    Id = Guid.NewGuid(),
                    Name = trimmedName,
                    CreatedAt = DateTime.UtcNow
                };

                template.SetIndicators(Indicators.Select(i => i.Clone()));
                template.UpdatedAt = DateTime.UtcNow;
                return template;
            },
            commit: (saved, existing) =>
            {
                if (existing == null)
                {
                    Templates.Add(saved);
                }
                else if (existing == SelectedTemplate)
                {
                    RefreshSelectedTemplatePreview();
                }

                NewTemplateName = string.Empty;
            },
            onInvalid: validation => _logger.LogWarning(
                "Cannot save invalid indicator template '{Name}': {Errors}", trimmedName, string.Join(", ", validation.Errors)),
            onError: ex => _logger.LogError(ex, "Failed to save indicator template '{Name}'", NewTemplateName));
    }

    [RelayCommand]
    private async Task LoadTemplateAsync(IndicatorTemplate? template)
    {
        if (_isDisposed || _templateCrud.IsBusy || template == null) return;

        await _templateCrud.ApplyAsync(
            template,
            append: false,
            apply: t =>
            {
                // Transactionally construct new clones before touching current state.
                var newClones = new List<CoreIndicatorSettings>();
                foreach (var ind in t.Indicators)
                {
                    var clone = ind.Clone();
                    DefaultCoreIndicatorSettings.AutoHeal(clone);
                    newClones.Add(clone);
                }

                // Atomically replace current indicators.
                _periodEdit?.Clear();
                BaseIndicators.Clear();
                SubWindowIndicators.Clear();
                foreach (var ind in newClones)
                {
                    if (IsBaseIndicator(ind))
                    {
                        BaseIndicators.Add(ind);
                    }
                    else
                    {
                        SubWindowIndicators.Add(ind);
                    }
                }
                SyncMasterIndicatorsFromPartitions();

                SelectedIndicator = Indicators.FirstOrDefault();
                return Task.CompletedTask;
            },
            onInvalid: validation => _logger.LogWarning(
                "Cannot apply invalid indicator template '{Name}': {Errors}", template.Name, string.Join(", ", validation.Errors)),
            onError: ex => _logger.LogError(ex, "Failed to load indicator template '{Name}'", template.Name),
            onApplied: Apply);
    }

    [RelayCommand]
    private async Task AppendTemplateAsync(IndicatorTemplate? template)
    {
        if (_isDisposed || _templateCrud.IsBusy || template == null) return;

        await _templateCrud.ApplyAsync(
            template,
            append: true,
            apply: t =>
            {
                // Clone indicators with fresh IDs to prevent collisions.
                var newClones = new List<CoreIndicatorSettings>();
                foreach (var ind in t.Indicators)
                {
                    var clone = ind.Clone();
                    clone.Id = Guid.NewGuid().ToString();
                    DefaultCoreIndicatorSettings.AutoHeal(clone);
                    newClones.Add(clone);
                }

                // Append to current indicators without clearing.
                foreach (var ind in newClones)
                {
                    if (IsBaseIndicator(ind))
                    {
                        BaseIndicators.Add(ind);
                    }
                    else
                    {
                        SubWindowIndicators.Add(ind);
                    }
                }
                SyncMasterIndicatorsFromPartitions();

                if (newClones.Any())
                {
                    SelectedIndicator = newClones.Last();
                }

                return Task.CompletedTask;
            },
            onInvalid: validation => _logger.LogWarning(
                "Cannot apply invalid indicator template '{Name}': {Errors}", template.Name, string.Join(", ", validation.Errors)),
            onError: ex => _logger.LogError(ex, "Failed to append indicator template '{Name}'", template.Name),
            onApplied: Apply);
    }

    [RelayCommand]
    private async Task DeleteTemplateAsync(IndicatorTemplate? template)
    {
        if (_isDisposed || _templateCrud.IsBusy || template == null) return;

        await _templateCrud.DeleteAsync(
            template,
            Templates,
            afterRemove: removed =>
            {
                if (SelectedTemplate == removed)
                {
                    SelectedTemplate = null;
                }
            },
            onError: ex => _logger.LogError(
                ex, "Failed to delete indicator template '{Name}' ({Id})", template.Name, template.Id));
    }

    private async Task LoadTemplatesAsync()
    {
        if (_isDisposed) return;

        await _templateCrud.LoadAllAsync(
            Templates,
            onError: ex => _logger.LogError(ex, "Failed to load indicator templates."));
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        LocalizationManager.Instance.LocaleChanged -= RefreshCatalogCaptions;

        if (SelectedLibraryIndicatorSettings?.ParameterObject != null)
        {
            SelectedLibraryIndicatorSettings.ParameterObject.PropertyChanged -= OnLibraryParameterChanged;
        }

        _periodEdit = null;
        _seriesStyleEditor.Dispose();
        WeakReferenceMessenger.Default.UnregisterAll(this);
        GC.SuppressFinalize(this);
    }
}
