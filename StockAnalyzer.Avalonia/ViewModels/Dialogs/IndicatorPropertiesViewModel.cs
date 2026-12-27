using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Core.Models.Rendering;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>
/// ViewModel for the single-indicator properties dialog.
/// Operates on a deep clone of the original settings, publishing changes
/// via <see cref="SingleIndicatorSettingsChangedMessage"/>.
/// </summary>
public partial class IndicatorPropertiesViewModel : ObservableObject, IDisposable
{
    private readonly CoreIndicatorSettings _originalSnapshot;
    private readonly IMessenger _messenger;
    private readonly IDispatcherService _dispatcherService;
    private bool _isDisposed;
    private bool _isRefreshingReferenceOptions;
    private DynamicPeriodEditSession? _periodEdit;
    private readonly SeriesStyleEditorAdapter _seriesStyleEditor = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPriceTypeAndSourceIndicator))]
    [NotifyPropertyChangedFor(nameof(IsPriceTypeEnabled))]
    [NotifyPropertyChangedFor(nameof(PriceTypeToolTip))]
    [NotifyPropertyChangedFor(nameof(ShowTimeframe))]
    [NotifyPropertyChangedFor(nameof(IsTimeframeEnabled))]
    [NotifyPropertyChangedFor(nameof(TimeframeToolTip))]
    [NotifyPropertyChangedFor(nameof(ShowSeriesStyleAndVisibilityControls))]
    [NotifyPropertyChangedFor(nameof(EditingMainSeriesVisible))]
    [NotifyPropertyChangedFor(nameof(EditingMainRenderPrimitive))]
    private CoreIndicatorSettings _editingSettings;

    [ObservableProperty]
    private bool? _dialogResult;

    /// <summary>
    /// List of available price types for price source selection.
    /// Ordered as Open, High, Low, Close, Median, Typical, Weighted via PriceDataHelper.
    /// </summary>
    public IReadOnlyList<PriceType> PriceTypeOptions { get; } = PriceDataHelper.PriceTypeOptions;

    /// <summary>
    /// Available source indicators that can be chained as input series (excluding self).
    /// </summary>
    public ObservableCollection<IndicatorReferenceOption> AvailableSourceIndicators { get; } = new();

    /// <summary>
    /// Available dynamic period drivers (excluding self).
    /// </summary>
    public ObservableCollection<IndicatorReferenceOption> AvailableDynamicPeriodDrivers { get; } = new();

    public IndicatorReferenceOption? SelectedSourceIndicatorOption
    {
        get
        {
            if (EditingSettings == null || string.IsNullOrEmpty(EditingSettings.SourceIndicatorId))
                return AvailableSourceIndicators.FirstOrDefault();
            return AvailableSourceIndicators.FirstOrDefault(o => o.Id == EditingSettings.SourceIndicatorId)
                   ?? AvailableSourceIndicators.FirstOrDefault();
        }
        set
        {
            if (_isRefreshingReferenceOptions) return;
            if (EditingSettings != null)
            {
                EditingSettings.SourceIndicatorId = value?.Id;
                IndicatorTimeframeUiRules.ResetIfChained(EditingSettings);

                if (value != null && !string.IsNullOrEmpty(value.Id))
                {
                    if (!value.IsOverlay)
                    {
                        EditingSettings.IsOverlay = false;
                        EditingSettings.OverlayPanelId = value.OverlayPanelId;
                    }
                    else
                    {
                        if (EditingSettings.TypeEnum.HasValue)
                        {
                            var defaultSettings = DefaultCoreIndicatorSettings.GetDefault()
                                .FirstOrDefault(s => s.TypeEnum == EditingSettings.TypeEnum.Value);
                            if (defaultSettings != null)
                            {
                                EditingSettings.IsOverlay = defaultSettings.IsOverlay;
                            }
                        }
                    }
                }
                else
                {
                    if (EditingSettings.TypeEnum.HasValue)
                    {
                        var defaultSettings = DefaultCoreIndicatorSettings.GetDefault()
                            .FirstOrDefault(s => s.TypeEnum == EditingSettings.TypeEnum.Value);
                        if (defaultSettings != null)
                        {
                            EditingSettings.IsOverlay = defaultSettings.IsOverlay;
                        }
                    }
                }

                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedOverlayPanelOption));
                OnPropertyChanged(nameof(IsPriceTypeEnabled));
                OnPropertyChanged(nameof(PriceTypeToolTip));
                NotifyTimeframeRowChanged();
            }
        }
    }

    public IndicatorReferenceOption? SelectedDynamicPeriodDriverOption
    {
        get
        {
            if (EditingSettings == null || string.IsNullOrEmpty(EditingSettings.DynamicPeriodIndicatorId))
                return AvailableDynamicPeriodDrivers.FirstOrDefault();
            return AvailableDynamicPeriodDrivers.FirstOrDefault(o => o.Id == EditingSettings.DynamicPeriodIndicatorId)
                   ?? AvailableDynamicPeriodDrivers.FirstOrDefault();
        }
        set
        {
            if (_isRefreshingReferenceOptions) return;
            if (EditingSettings != null)
            {
                var consumer = EditingSettings;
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
    /// Computed pass-through over EditingSettings.DynamicPeriodIndicatorId, exposed as a checkbox-friendly
    /// boolean. Turning it on auto-selects the first available driver (if any); turning it off clears the
    /// driver id (reverting SelectedDynamicPeriodDriverOption to the "(None / Static Parameter)" sentinel).
    /// No independent state is stored, so this can never desync from the combobox selection.
    /// </summary>
    public bool HasDynamicPeriodDriver
    {
        get => DynamicPeriodDriverHelper.GetHasDynamicPeriodDriver(EditingSettings);
        set
        {
            if (EditingSettings == null) return;

            var consumer = EditingSettings;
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
    /// Parameter tags to hide in the reflection-based settings panel for the edited indicator,
    /// derived from HasDynamicPeriodDriver. Always empty (see
    /// DynamicPeriodDriverHelper.GetHiddenParameterTags); kept as an extensibility point for
    /// ParameterViewBuilder.
    /// </summary>
    public IReadOnlyCollection<string> HiddenParameterTags =>
        DynamicPeriodDriverHelper.GetHiddenParameterTags(HasDynamicPeriodDriver);

    /// <summary>
    /// Whether the edited indicator's parameter object supports dynamic period driver.
    /// Used as capability gate to show/hide the dynamic period driver checkbox and dropdown.
    /// </summary>
    public bool SupportsDynamicPeriod =>
        DynamicPeriodDriverHelper.GetSupportsDynamicPeriod(EditingSettings?.ParameterObject);

    /// <summary>
    /// Whether the panel selector should be visible (non-overlay, non-GranvilleLaw).
    /// </summary>
    public bool ShowPanelSelector => EditingSettings != null
        && !EditingSettings.IsOverlay
        && EditingSettings.TypeEnum != IndicatorType.GranvilleLaw
        && EditingSettings.TypeEnum != IndicatorType.VolumeProfile;

    public bool ShowThicknessAndOffset => EditingSettings?.TypeEnum != IndicatorType.GranvilleLaw;

    /// <summary>The Dot Size row is shown for the four block chart overlays only (the only indicators that draw dots from this setting).</summary>
    public bool ShowDotSize => StockAnalyzer.Core.Models.Indicators.Chart.BlockChartOverlayTypes.Contains(EditingSettings?.TypeEnum);
    public bool ShowUpDownColors => EditingSettings?.TypeEnum != IndicatorType.GranvilleLaw;

    /// <summary>
    /// Selectable single-series primitive modes shared with the main Indicator Settings dialog.
    /// </summary>
    public IReadOnlyList<SeriesPrimitiveType> SelectableRenderPrimitives => _seriesStyleEditor.SelectableRenderPrimitives;

    /// <summary>
    /// Whether the edited indicator supports per-series visibility toggling and render-style selection.
    /// </summary>
    public bool ShowSeriesStyleAndVisibilityControls =>
        EditingSettings != null &&
        SeriesRenderStyleCatalog.SupportsRenderStyleSelection(EditingSettings.TypeEnum);

    /// <summary>
    /// Per-series row adapters bound in the single-indicator properties dialog.
    /// </summary>
    public ObservableCollection<ActiveSeriesStyleRow> ActiveSeriesStyleRows => _seriesStyleEditor.SeriesStyleRows;

    /// <summary>
    /// Visibility toggle for single-series indicators (<c>SeriesColors.Count == 0</c>).
    /// </summary>
    public bool EditingMainSeriesVisible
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
    /// Render primitive selector for single-series indicators (<c>SeriesColors.Count == 0</c>),
    /// normalizing back to <c>null</c> when the default style is re-selected.
    /// </summary>
    public SeriesPrimitiveType EditingMainRenderPrimitive
    {
        get => _seriesStyleEditor.MainRenderPrimitive;
        set
        {
            var prevOverride = EditingSettings?.MainRenderPrimitive;
            var prevEffective = _seriesStyleEditor.MainRenderPrimitive;
            _seriesStyleEditor.MainRenderPrimitive = value;
            if (EditingSettings?.MainRenderPrimitive != prevOverride || _seriesStyleEditor.MainRenderPrimitive != prevEffective)
            {
                OnPropertyChanged();
            }
        }
    }

    partial void OnEditingSettingsChanged(CoreIndicatorSettings value)
    {
        _seriesStyleEditor.Attach(value, () => OnPropertyChanged(nameof(EditingMainRenderPrimitive)));
        OnPropertyChanged(nameof(EditingMainSeriesVisible));
        OnPropertyChanged(nameof(EditingMainRenderPrimitive));
    }

    public bool ShowSignals => EditingSettings != null &&
        (EditingSettings.SeriesColors.Any(c => c.TargetSeries.Contains("Signals")) ||
         EditingSettings.TypeEnum == IndicatorType.MACD ||
         EditingSettings.TypeEnum == IndicatorType.NATR);

    /// <summary>
    /// Panel selection options for the overlay panel ComboBox.
    /// </summary>
    public List<string> PanelOptions { get; } = BuildPanelOptions();

    /// <summary>
    /// Gets/sets the selected overlay panel option.
    /// </summary>
    public string SelectedOverlayPanelOption
    {
        get
        {
            var id = EditingSettings?.OverlayPanelId;
            if (string.IsNullOrEmpty(id)) return PanelOptions[0];
            var match = PanelOptions.FirstOrDefault(o => o.EndsWith(id));
            return match ?? PanelOptions[0];
        }
        set
        {
            if (EditingSettings == null) return;
            if (value == PanelOptions[0])
            {
                EditingSettings.OverlayPanelId = null;
            }
            else
            {
                var parts = value.Split(' ');
                EditingSettings.OverlayPanelId = parts.Length > 1 ? parts[^1] : value;
            }
            OnPropertyChanged();
        }
    }

    private readonly IDialogService? _dialogService;
    private readonly ISourceIndicatorService? _sourceIndicatorService;
    private readonly IDynamicPeriodDriverService? _dynamicPeriodDriverService;
    private readonly IEnumerable<CoreIndicatorSettings>? _allIndicators;

    public Action<bool?>? RequestClose { get; set; }
    public Action<CoreIndicatorSettings>? OnApplyCallback { get; set; }

    public IndicatorPropertiesViewModel(
        CoreIndicatorSettings indicator,
        IMessenger messenger,
        IDispatcherService dispatcherService,
        IEnumerable<CoreIndicatorSettings>? allIndicators = null,
        IDialogService? dialogService = null,
        ISourceIndicatorService? sourceIndicatorService = null,
        IDynamicPeriodDriverService? dynamicPeriodDriverService = null)
    {
        // Keep original snapshot for Reset; work on a clone for editing
        _originalSnapshot = indicator;
        _messenger = messenger;
        _dispatcherService = dispatcherService;
        _allIndicators = allIndicators;
        _periodEdit = (allIndicators as DynamicPeriodSettingsCollection)?.BeginEdit(() => BuildReferenceOptions(_allIndicators));
        _dialogService = dialogService;
        _sourceIndicatorService = sourceIndicatorService;
        _dynamicPeriodDriverService = dynamicPeriodDriverService;
        _editingSettings = indicator.Clone();
        // Preserve original Id so we can match it back
        _editingSettings.Id = indicator.Id;
        // Reset MathVersion to 0 so it acts as a "delta" during the editing session.
        // Only mathematical parameter changes will increment it from 0.
        _editingSettings.MathematicalVersion = 0;

        _seriesStyleEditor.Attach(_editingSettings, () => OnPropertyChanged(nameof(EditingMainRenderPrimitive)));
        BuildReferenceOptions(_allIndicators);
    }

    public void BuildReferenceOptions(IEnumerable<CoreIndicatorSettings>? allIndicators)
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
                allIndicators,
                _editingSettings?.Id,
                _editingSettings?.SourceIndicatorId,
                _editingSettings?.DynamicPeriodIndicatorId,
                registeredSources,
                registeredDrivers,
                EditingSettings, _periodEdit);
        }
        finally
        {
            _isRefreshingReferenceOptions = false;
        }

        OnPropertyChanged(nameof(SelectedSourceIndicatorOption));
        OnPropertyChanged(nameof(SelectedDynamicPeriodDriverOption));
        OnPropertyChanged(nameof(HasDynamicPeriodDriver));
        OnPropertyChanged(nameof(HiddenParameterTags));
        OnPropertyChanged(nameof(ShowPriceTypeAndSourceIndicator));
        OnPropertyChanged(nameof(IsPriceTypeEnabled));
        OnPropertyChanged(nameof(PriceTypeToolTip));
        NotifyTimeframeRowChanged();
    }

    /// <summary>The Timeframe choices in scale order (Same as Chart, Weekly, Monthly).</summary>
    public IReadOnlyList<IndicatorTimeframe> TimeframeOptions => IndicatorTimeframeUiRules.Options;

    /// <summary>Whether the Timeframe row is shown: the setting applies to the edited indicator (see <see cref="IndicatorTimeframePolicy"/>).</summary>
    public bool ShowTimeframe => IndicatorTimeframeUiRules.IsShown(EditingSettings);

    /// <summary>Whether the Timeframe row can be edited: not while the indicator reads, or is read by, another indicator.</summary>
    public bool IsTimeframeEnabled => IndicatorTimeframeUiRules.IsEnabled(EditingSettings, _allIndicators);

    /// <summary>Why the row is disabled; null while it is enabled or hidden.</summary>
    public string? TimeframeToolTip => IndicatorTimeframeUiRules.ToolTip(EditingSettings, _allIndicators);

    private void NotifyTimeframeRowChanged()
    {
        OnPropertyChanged(nameof(ShowTimeframe));
        OnPropertyChanged(nameof(IsTimeframeEnabled));
        OnPropertyChanged(nameof(TimeframeToolTip));
    }

    /// <summary>
    /// Whether Price Type and Base Indicator options should be displayed.
    /// Hidden for indicators like VolumeProfile that calculate distribution across High/Low/Volume.
    /// </summary>
    public bool ShowPriceTypeAndSourceIndicator =>
        EditingSettings != null && EditingSettings.TypeEnum != IndicatorType.VolumeProfile;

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

    [RelayCommand]
    private async Task OpenSourceIndicatorSettingsAsync()
    {
        if (_dialogService != null)
        {
            await _dialogService.ShowSourceIndicatorRegistrationDialogAsync();
            BuildReferenceOptions(_allIndicators);
        }
    }

    [RelayCommand]
    private async Task OpenDynamicPeriodDriverSettingsAsync()
    {
        if (_dialogService != null)
        {
            await _dialogService.ShowDynamicPeriodDriverRegistrationDialogAsync();
            BuildReferenceOptions(_allIndicators);
        }
    }

    [RelayCommand]
    private void Apply()
    {
        if (_isDisposed) return;
        _periodEdit?.Stage(EditingSettings, new[] { EditingSettings });

        if (OnApplyCallback != null)
        {
            OnApplyCallback.Invoke(EditingSettings);
        }
        else
        {
            _messenger.Send(
                new SingleIndicatorSettingsChangedMessage(EditingSettings));
        }
    }

    [RelayCommand]
    private void Ok()
    {
        if (_isDisposed) return;
        _periodEdit?.Stage(EditingSettings, new[] { EditingSettings });

        if (OnApplyCallback != null)
        {
            OnApplyCallback.Invoke(EditingSettings);
        }
        else
        {
            _messenger.Send(
                new SingleIndicatorSettingsChangedMessage(EditingSettings));
        }

        DialogResult = true;
        RequestClose?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel()
    {
        _periodEdit?.Clear();
        DialogResult = false;
        RequestClose?.Invoke(false);
    }

    [RelayCommand]
    private void Reset()
    {
        if (_isDisposed) return;
        // 1. Restore to the state when dialog opened (user expectation)
        var restored = _originalSnapshot.Clone();
        restored.Id = _originalSnapshot.Id;
        // Force a full recalc by incrementing MathVersion (Clone resets to 0)
        restored.MathematicalVersion = 1;

        // 2. Apply restored values
        _periodEdit?.Clear();
        EditingSettings = restored;

        OnPropertyChanged(nameof(ShowPanelSelector));
        OnPropertyChanged(nameof(ShowThicknessAndOffset));
        OnPropertyChanged(nameof(ShowDotSize));
        OnPropertyChanged(nameof(ShowUpDownColors));
        OnPropertyChanged(nameof(ShowSignals));
        OnPropertyChanged(nameof(SelectedOverlayPanelOption));
        OnPropertyChanged(nameof(SelectedSourceIndicatorOption));
        OnPropertyChanged(nameof(SelectedDynamicPeriodDriverOption));
        OnPropertyChanged(nameof(HasDynamicPeriodDriver));
        OnPropertyChanged(nameof(HiddenParameterTags));
        OnPropertyChanged(nameof(SupportsDynamicPeriod));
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

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _periodEdit = null;
        _seriesStyleEditor.Dispose();
        _messenger.UnregisterAll(this);
        GC.SuppressFinalize(this);
    }
}
