using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Export;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>
/// Represents a selectable theme option in the chart export dialog.
/// </summary>
public record ExportThemeOption(string Name, ThemeColors Colors, AppThemeMode Mode, bool IsCustom = false)
{
    public override string ToString() => Name;
}

/// <summary>
/// Represents a selectable active indicator in the chart export dialog.
/// </summary>
public sealed record ExportIndicatorOption(string Id, string DisplayName, bool IsOverlay)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// ViewModel for the Chart Image Export Dialog.
/// Manages export options, folder and file naming, 5 size modes with aspect-ratio preservation,
/// custom theme selection, and live thumbnail preview.
/// </summary>
public partial class ExportChartImageDialogViewModel : ViewModelBase, IDisposable
{
    private readonly ChartDataSnapshot _snapshot;
    private readonly ChartLayoutContext _layout;
    private readonly ICoordinateTransform _transform;
    private readonly ChartObjectManager _objectManager;
    private readonly ExportChartTypeContext _originalChart;
    private readonly IReadOnlyDictionary<ChartType, ExportChartTypeContext>? _alternatives;
    private readonly ExportChartTypeOption? _sourceSelection;
    private ExportChartTypeOption? _normalSelection;
    private bool _savingSelection;
    private readonly SingleChartExportSource? _singleSource;
    private SingleChartScene? _converted;
    private readonly SemaphoreSlim _prepareGate = new(1, 1);

    [ObservableProperty]
    private string _conversionNotice = string.Empty;
    public bool IsChartTypeVisible => SelectedTargetMode == ChartExportTargetMode.FullChart;
    public bool IsCurrentOnly => ExportUsingCurrentChartType || AvailableChartTypes.Count <= 1;
    public bool CanSelectChartType => IsChartTypeVisible && !IsCurrentOnly && !_savingSelection && !IsDisposed;
    public bool CanToggleCurrentChartType => IsChartTypeVisible && !_savingSelection && !IsDisposed;
    public string TypedExportNotice =>
        ExportUsingCurrentChartType && GetTypedModeHardRefusal(BuildExportOptions()) is { } refusal
            ? refusal
            : string.Empty;
    public IReadOnlyList<ExportChartTypeOption> AvailableChartTypes { get; }

    public ExportChartTypeOption? SelectedChartTypeOption
    {
        get => ExportUsingCurrentChartType ? _sourceSelection : _normalSelection;
        set
        {
            if (!CanSelectChartType || ReferenceEquals(value, _normalSelection)) return;
            _normalSelection = AvailableChartTypes.FirstOrDefault(o => ReferenceEquals(o, value));
            ConversionNotice = string.Empty;
            Interlocked.Exchange(ref _converted, null)?.Dispose();
            OnPropertyChanged();
            StatusMessage = string.Empty;
            ClearPreviewImage();
            _ = RequestPreviewUpdateAsync();
        }
    }

    private ExportChartTypeContext? ResolveChart()
    {
        if (!IsChartTypeVisible) return _originalChart;
        if (_singleSource != null && SelectedChartTypeOption is { Value: null }) return _originalChart;
        if (_snapshot.Candles.Count == 0 || _snapshot.ChartType != _chartType ||
            SelectedChartTypeOption?.Value is not { } type) return null;
        if (type == _chartType) return _originalChart;
        if (_converted?.Chart.Type == type) return _converted.Chart;
        return _alternatives != null && _alternatives.TryGetValue(type, out var context)
            && context.Type == type && context.Config.ChartType == type && context.Snapshot.ChartType == type
            ? context : null;
    }

    internal enum SingleRoute { Invalid, Original, RawStyle, Convert }

    internal static SingleRoute SelectRoute(ChartType source, ExportChartTypeOption? choice,
        ImageExportFormat format, bool hasRawStyle)
    {
        if (choice == null || !Enum.IsDefined(format) || !Enum.IsDefined(source)) return SingleRoute.Invalid;
        if (choice.Value is not { } target || source == target) return SingleRoute.Original;
        if (!Enum.IsDefined(target)) return SingleRoute.Invalid;
        return hasRawStyle && ExportChartTypeContext.RawStyles.Contains(source) &&
            ExportChartTypeContext.RawStyles.Contains(target) ? SingleRoute.RawStyle : SingleRoute.Convert;
    }

    private async Task<ExportChartTypeContext?> PrepareChartAsync(CancellationToken token)
    {
        var current = ResolveChart();
        if (_singleSource == null || !IsChartTypeVisible || ExportUsingCurrentChartType)
        {
            ConversionNotice = string.Empty;
            return current;
        }
        var route = SelectRoute(_chartType, SelectedChartTypeOption, SelectedFormat, _alternatives != null);
        if (route == SingleRoute.Invalid) return null;
        if (route == SingleRoute.Original) return _originalChart;
        _singleSource.Validate();
        if (route == SingleRoute.RawStyle) return current;
        if (current != null)
        {
            ConversionNotice = string.Empty;
            return current;
        }
        var type = SelectedChartTypeOption!.Value!.Value;
        await _prepareGate.WaitAsync(token);
        try
        {
            if (IsDisposed || SelectedChartTypeOption?.Value != type || !IsChartTypeVisible) return null;
            _singleSource.Validate();
            if (ResolveChart() is { } ready)
            {
                ConversionNotice = string.Empty;
                return ready;
            }
            var next = await _singleSource.Builder.PrepareAsync(_singleSource, type, token);
            if (IsDisposed || token.IsCancellationRequested || SelectedChartTypeOption?.Value != type || !IsChartTypeVisible)
            {
                next.Dispose();
                token.ThrowIfCancellationRequested();
                return null;
            }
            Interlocked.Exchange(ref _converted, next)?.Dispose();
            ConversionNotice = string.Empty;
            return next.Chart;
        }
        finally { _prepareGate.Release(); }
    }

    private readonly IChartRenderConfig _renderConfig;
    private readonly ChartType _chartType;
    private readonly RulerRenderer _rulerRenderer;
    private readonly IThemeManager _themeManager;
    private readonly IChartImageExportService _exportService;
    private readonly IIndicatorImageExportService? _indicatorExportService;
    private readonly LayeredDrawingScene? _layeredScene;
    private readonly ExportCrosshairAnchor? _initialCrosshairAnchor;
    private readonly IChartSettingsManager? _chartSettingsManager;
    private readonly IDataStorageState? _dataStorageState;
    private readonly IResourceBudgetCoordinator? _typedResourceBudget;
    private readonly GlobalChartSettings _typedAppearanceSettings;
    private long _typedInputRevision;
    private bool _typedSaveActive;
    private CancellationTokenSource? _typedSourceCts;
    private CancellationToken _typedSourceToken;

    // This is one dialog choice, deliberately not part of persisted export settings.
    [ObservableProperty]
    private bool _exportUsingCurrentChartType;
    private string? _pendingSavedThemeName;
    private string? _savedIndicatorYAxisScaleMode;
    private const int PreviewMaxWidth = 480;
    private readonly IDialogService _dialogService;
    private readonly ITemplateService? _templateService;
    private readonly ILogger<ExportChartImageDialogViewModel> _logger;

    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _exportCts;
    private int _disposed;
    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    private bool _hasEditedTransparentOrTarget;
    private bool _isUpdatingCustomDimensions;
    private bool _isSyncingSizingMode;
    private bool _isHydratingSettings;
    private bool _hasUserEditedSettings;

    public Action<bool>? RequestClose { get; set; }

    public IReadOnlyList<ImageExportFormat> AvailableFormats { get; } =
    [
        ImageExportFormat.Png,
        ImageExportFormat.Jpeg,
        ImageExportFormat.Webp
    ];

    public IReadOnlyList<ChartExportSizeMode> AvailableSizeModes { get; } =
    [
        ChartExportSizeMode.CurrentWindow,
        ChartExportSizeMode.Preset1280x720,
        ChartExportSizeMode.Preset1920x1080,
        ChartExportSizeMode.Preset3840x2160,
        ChartExportSizeMode.Custom
    ];

    public IReadOnlyList<ChartExportCustomSizingMode> AvailableCustomSizingModes { get; } =
    [
        ChartExportCustomSizingMode.Free,
        ChartExportCustomSizingMode.WindowAspectRatio,
        ChartExportCustomSizingMode.CustomRatio100
    ];

    public IReadOnlyList<ChartExportRatioBaseAxis> AvailableRatioBaseAxes { get; } =
    [
        ChartExportRatioBaseAxis.Width,
        ChartExportRatioBaseAxis.Height
    ];

    public IReadOnlyList<ChartExportTargetMode> AvailableTargetModes { get; } =
    [
        ChartExportTargetMode.FullChart,
        ChartExportTargetMode.SelectedIndicator,
        ChartExportTargetMode.AllActiveIndicators
    ];

    public ObservableCollection<ExportIndicatorOption> AvailableIndicators { get; } = new();

    public ObservableCollection<ExportThemeOption> AvailableThemes { get; } = new();

    [ObservableProperty]
    private string _symbol = string.Empty;

    [ObservableProperty]
    private string _companyName = string.Empty;

    [ObservableProperty]
    private string _timeframe = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilePath))]
    private string _saveDirectory = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilePath))]
    private string _fileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilePath))]
    private ImageExportFormat _selectedFormat = ImageExportFormat.Png;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomSize))]
    private ChartExportSizeMode _selectedSizeMode = ChartExportSizeMode.CurrentWindow;

    [ObservableProperty]
    private int _customWidth = 1280;

    [ObservableProperty]
    private int _customHeight = 720;

    [ObservableProperty]
    private bool _lockAspectRatio = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomRatioMode))]
    [NotifyPropertyChangedFor(nameof(IsCustomWidthEditable))]
    [NotifyPropertyChangedFor(nameof(IsCustomHeightEditable))]
    private ChartExportCustomSizingMode _customSizingMode = ChartExportCustomSizingMode.WindowAspectRatio;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomWidthEditable))]
    [NotifyPropertyChangedFor(nameof(IsCustomHeightEditable))]
    private ChartExportRatioBaseAxis _selectedRatioBaseAxis = ChartExportRatioBaseAxis.Width;

    [ObservableProperty]
    private decimal _customAspectRatioPercent = ChartImageExportLimits.DefaultAspectRatioPercent;

    [ObservableProperty]
    private bool _isCustomRatioClamped;

    [ObservableProperty]
    private string _customRatioClampedMessage = string.Empty;

    [ObservableProperty]
    private int _quality = ChartImageExportLimits.DefaultQuality;

    [ObservableProperty]
    private ExportThemeOption? _selectedTheme;

    [ObservableProperty]
    private bool _includeVisualHeader = true;

    [ObservableProperty]
    private bool _includeSymbol = true;

    [ObservableProperty]
    private bool _includeCompanyName = true;

    [ObservableProperty]
    private bool _includeTimeframe = true;

    [ObservableProperty]
    private bool _includeDateRange = true;

    [ObservableProperty]
    private bool _includeIndicators = true;

    [ObservableProperty]
    private bool _includeBrand = true;

    [ObservableProperty]
    private bool _embedFileMetadata = true;

    [ObservableProperty]
    private bool _includeCrosshair = false;

    [ObservableProperty]
    private ChartExportExtensionSettings? _exportExtension;

    [ObservableProperty]
    private bool _isSaveDirectoryFallbackNoticeVisible;

    [ObservableProperty]
    private string _saveDirectoryFallbackNotice = string.Empty;

    [ObservableProperty]
    private bool _isReadOnlyPreferencesNoticeVisible;

    [ObservableProperty]
    private string _readOnlyPreferencesNotice = string.Empty;

    [ObservableProperty]
    private bool _useTransparentBackground = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChartTypeVisible))]
    [NotifyPropertyChangedFor(nameof(CanSelectChartType))]
    [NotifyPropertyChangedFor(nameof(CanToggleCurrentChartType))]
    [NotifyPropertyChangedFor(nameof(IsIndicatorSelectionVisible))]
    [NotifyPropertyChangedFor(nameof(IsSingleFileSaveMode))]
    private ChartExportTargetMode _selectedTargetMode = ChartExportTargetMode.FullChart;

    [ObservableProperty]
    private ExportIndicatorOption? _selectedIndicator;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewError))]
    private Bitmap? _previewImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewError))]
    private bool _isLoadingPreview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewError))]
    private string _previewErrorMessage = string.Empty;

    private string _lastPreviewStatus = string.Empty;

    public bool HasPreviewError => !IsLoadingPreview && PreviewImage is null && !string.IsNullOrWhiteSpace(PreviewErrorMessage);

    [ObservableProperty]
    private bool _isExporting;

    private string _statusMessage = string.Empty;
    private bool _showingExportProgress;

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetStatusMessage(value, exportProgress: false);
    }

    private void SetStatusMessage(string message, bool exportProgress)
    {
        // A replacement owns the status even when its text is identical.
        _showingExportProgress = exportProgress;
        if (SetProperty(ref _statusMessage, message, nameof(StatusMessage)))
            OnPropertyChanged(nameof(DisplayStatusMessage));
    }

    private void BeginExportProgress()
    {
        IsExporting = true;
        SetStatusMessage(LocalizeOrDefault("Dialog_ExportChartImage_Exporting", "Exporting chart image..."),
            exportProgress: true);
    }

    // A delayed preview must not replace the reason a save was refused.
    private string _jpegRefusal = string.Empty;
    public string DisplayStatusMessage => _jpegRefusal.Length == 0 ? StatusMessage : _jpegRefusal;

    private bool HasTransparentJpegSelection =>
        SelectedFormat == ImageExportFormat.Jpeg && UseTransparentBackground;

    private void ClearResolvedJpegRefusal()
    {
        if (!HasTransparentJpegSelection)
            SetProperty(ref _jpegRefusal, string.Empty, nameof(DisplayStatusMessage));
    }

    [ObservableProperty]
    private string _outputDimensionsText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSingleTabActive))]
    [NotifyPropertyChangedFor(nameof(IsBatchTabActive))]
    [NotifyPropertyChangedFor(nameof(CanShowBatchStartButton))]
    private int _activeTabIndex;

    public bool IsSingleTabActive => ActiveTabIndex == 0;
    public bool IsBatchTabActive => ActiveTabIndex == 1;
    public bool CanShowBatchStartButton => IsBatchTabActive && !BatchExport.IsRunning;
    public ChartBatchExportViewModel BatchExport { get; }

    public bool IsQualityVisible => SelectedFormat != ImageExportFormat.Png;
    public bool CanEmbedFileMetadata => SelectedFormat != ImageExportFormat.Webp;
    public bool CanUseTransparentBackground => SelectedFormat != ImageExportFormat.Jpeg;
    public bool HasActiveIndicators => AvailableIndicators.Count > 0;
    public bool IsIndicatorSelectionVisible => SelectedTargetMode == ChartExportTargetMode.SelectedIndicator;
    public bool IsSingleFileSaveMode => SelectedTargetMode != ChartExportTargetMode.AllActiveIndicators;
    public bool IsCustomSize => SelectedSizeMode == ChartExportSizeMode.Custom;
    public bool IsCustomRatioMode => CustomSizingMode == ChartExportCustomSizingMode.CustomRatio100;
    public bool IsCustomWidthEditable => CustomSizingMode != ChartExportCustomSizingMode.CustomRatio100 || SelectedRatioBaseAxis == ChartExportRatioBaseAxis.Width;
    public bool IsCustomHeightEditable => CustomSizingMode != ChartExportCustomSizingMode.CustomRatio100 || SelectedRatioBaseAxis == ChartExportRatioBaseAxis.Height;
    public decimal MinCustomDimension => ChartImageExportLimits.MinCustomDimension;
    public decimal MaxCustomDimension => ChartImageExportLimits.MaxDimensionLimit;
    public decimal MinAspectRatioPercent => ChartImageExportLimits.MinAspectRatioPercent;
    public decimal MaxAspectRatioPercent => ChartImageExportLimits.MaxAspectRatioPercent;
    public double MinQualityDouble => ChartImageExportLimits.MinQuality;
    public double MaxQualityDouble => ChartImageExportLimits.MaxQuality;
    public decimal MinQualityDecimal => ChartImageExportLimits.MinQuality;
    public decimal MaxQualityDecimal => ChartImageExportLimits.MaxQuality;

    public string FilePath
    {
        get
        {
            try
            {
                if (string.IsNullOrWhiteSpace(SaveDirectory))
                {
                    return $"{(FileName ?? string.Empty)}{ChartExportFileNameGenerator.GetFileExtension(SelectedFormat)}";
                }
                return Path.Combine(SaveDirectory, $"{(FileName ?? string.Empty)}{ChartExportFileNameGenerator.GetFileExtension(SelectedFormat)}");
            }
            catch
            {
                return Path.Join(SaveDirectory, $"{(FileName ?? string.Empty)}{ChartExportFileNameGenerator.GetFileExtension(SelectedFormat)}");
            }
        }
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                try
                {
                    var dir = Path.GetDirectoryName(value);
                    var fn = Path.GetFileNameWithoutExtension(value);
                    if (!string.IsNullOrEmpty(dir)) SaveDirectory = dir;
                    if (!string.IsNullOrEmpty(fn)) FileName = fn;
                }
                catch
                {
                    // Ignore path parsing errors
                }
            }
        }
    }

    public ExportChartImageDialogViewModel(
        ChartDataSnapshot snapshot,
        ChartLayoutContext layout,
        ICoordinateTransform transform,
        ChartObjectManager objectManager,
        IChartRenderer mainRenderer,
        IChartRenderConfig renderConfig,
        ChartType chartType,
        RulerRenderer rulerRenderer,
        IThemeManager themeManager,
        IChartImageExportService exportService,
        IDialogService dialogService,
        ITemplateService? templateService = null,
        string symbol = "",
        string companyName = "",
        string timeframe = "",
        ILogger<ExportChartImageDialogViewModel>? logger = null,
        LayeredDrawingScene? layeredScene = null,
        ExportCrosshairAnchor? initialCrosshairAnchor = null,
        IChartSettingsManager? chartSettingsManager = null,
        IDataStorageState? dataStorageState = null,
        IIndicatorImageExportService? indicatorExportService = null,
        IResourceBudgetCoordinator? typedResourceBudget = null,
        ChartBatchExportViewModel? batchExportViewModel = null,
        IReadOnlyDictionary<ChartType, ExportChartTypeContext>? chartTypeAlternatives = null,
        SingleChartExportSource? singleSource = null)
    {
        _layeredScene = layeredScene;
        _initialCrosshairAnchor = initialCrosshairAnchor;
        _chartSettingsManager = chartSettingsManager;
        _dataStorageState = dataStorageState;
        _typedResourceBudget = typedResourceBudget;
        _typedAppearanceSettings = chartSettingsManager?.Current ?? new GlobalChartSettings();
        _snapshot = snapshot;
        _layout = layout;
        _transform = transform;
        _objectManager = objectManager;
        _originalChart = new(chartType, snapshot, layout, transform, () => mainRenderer, renderConfig);
        AvailableChartTypes = ExportChartTypeOption.Create(new[] { chartType });
        if (chartTypeAlternatives != null && ExportChartTypeContext.CanSwitch(snapshot, chartType) &&
            ExportChartTypeContext.RawStyles.All(t => t == chartType ||
                (chartTypeAlternatives.TryGetValue(t, out var candidate) && candidate.Type == t &&
                 candidate.Snapshot.ChartType == t && candidate.Config.ChartType == t)))
        {
            _alternatives = chartTypeAlternatives;
            AvailableChartTypes = ExportChartTypeOption.Create(ExportChartTypeContext.RawStyles);
        }
        _singleSource = singleSource;
        if (singleSource != null)
        {
            var types = ExportChartTypeOption.Create(ChartViewModel.ChartTypeOptions).ToList();
            _sourceSelection = types.Single(o => o.Value == chartType);
            _normalSelection = new(null, string.Format(CultureInfo.CurrentCulture,
                LocalizationManager.Instance.Get("Dialog_ExportChartImage_SingleDefault"), _sourceSelection.DisplayName));
            types.Insert(0, _normalSelection);
            AvailableChartTypes = types.AsReadOnly();
        }
        else _normalSelection = _sourceSelection = AvailableChartTypes.FirstOrDefault(o => o.Value == chartType);
        _renderConfig = renderConfig;
        _chartType = chartType;
        _rulerRenderer = rulerRenderer;
        _themeManager = themeManager;
        _exportService = exportService;
        _indicatorExportService = indicatorExportService ?? exportService as IIndicatorImageExportService;
        _dialogService = dialogService;
        _templateService = templateService;
        _logger = logger ?? NullLogger<ExportChartImageDialogViewModel>.Instance;

        _symbol = string.IsNullOrWhiteSpace(symbol) ? "CHART" : symbol.Trim();
        _companyName = ChartImageMetadataFormatter.TrimOrEmpty(companyName);
        _timeframe = string.IsNullOrWhiteSpace(timeframe) ? "Daily" : timeframe.Trim();

        // Default to MyPictures (UserProfile / CurrentDirectory fallback)
        _saveDirectory = ChartExportFileNameGenerator.GetDefaultExportDirectory();

        var saved = _chartSettingsManager?.Current;
        if (saved != null)
        {
            ApplySavedSettingsToFields(saved);
            if (saved.ExportExtension != null)
            {
                if (saved.ExportExtension.UseTransparentBackground.HasValue)
                {
                    _useTransparentBackground = saved.ExportExtension.UseTransparentBackground.Value;
                }
                if (saved.ExportExtension.TargetMode is { } savedTargetMode && Enum.IsDefined(savedTargetMode))
                {
                    _selectedTargetMode = savedTargetMode;
                }
                if (!string.IsNullOrWhiteSpace(saved.ExportExtension.IndicatorYAxisScaleMode))
                {
                    _savedIndicatorYAxisScaleMode = saved.ExportExtension.IndicatorYAxisScaleMode;
                }
            }
        }

        if (_snapshot.IndicatorSettings != null)
        {
            foreach (var ind in _snapshot.IndicatorSettings)
            {
                if (!ind.IsEnabled) continue;
                string displayName = !string.IsNullOrWhiteSpace(ind.DisplayName)
                    ? ind.DisplayName
                    : (ind.TypeEnum?.ToString() ?? ind.Id);
                AvailableIndicators.Add(new ExportIndicatorOption(ind.Id, displayName, ind.IsOverlay));
            }
        }

        if (AvailableIndicators.Count > 0)
        {
            _selectedIndicator = AvailableIndicators[0];
        }
        else if (_selectedTargetMode != ChartExportTargetMode.FullChart)
        {
            _selectedTargetMode = ChartExportTargetMode.FullChart;
        }
        EvaluateReadOnlyPreferencesNotice();

        var defaultFullName = ChartExportFileNameGenerator.GenerateFileName(
            _symbol, _companyName, DateTime.Now, SelectedFormat);
        _fileName = Path.GetFileNameWithoutExtension(defaultFullName);

        var (baseWidth, baseHeight, _, totalBaseHeight) = ChartImageExportGeometry.ResolveEffectiveBaseDimensions(
            _layout.TotalBounds.Width,
            _layout.TotalBounds.Height,
            IncludeVisualHeader);
        _customWidth = saved?.ExportImageCustomWidth is >= ChartImageExportLimits.MinCustomDimension and <= ChartImageExportLimits.MaxDimensionLimit
            ? saved.ExportImageCustomWidth.Value
            : (int)Math.Round(baseWidth);
        _customHeight = saved?.ExportImageCustomHeight is >= ChartImageExportLimits.MinCustomDimension and <= ChartImageExportLimits.MaxDimensionLimit
            ? saved.ExportImageCustomHeight.Value
            : (int)Math.Round(totalBaseHeight);

        if (_customSizingMode == ChartExportCustomSizingMode.CustomRatio100)
        {
            RecalculateDerivedDimensionForCustomRatio();
        }

        // Pre-populate built-in themes immediately
        var darkPreset = new ExportThemeOption("Dark", ThemeColors.Dark, AppThemeMode.Dark);
        var lightPreset = new ExportThemeOption("Light", ThemeColors.Light, AppThemeMode.Light);
        AvailableThemes.Add(darkPreset);
        AvailableThemes.Add(lightPreset);
        _selectedTheme = _themeManager.CurrentMode == AppThemeMode.Light ? lightPreset : darkPreset;
        if (!string.IsNullOrWhiteSpace(_pendingSavedThemeName))
        {
            var matchedBuiltIn = AvailableThemes.FirstOrDefault(t => t.Name.Equals(_pendingSavedThemeName, StringComparison.OrdinalIgnoreCase));
            if (matchedBuiltIn != null)
            {
                _selectedTheme = matchedBuiltIn;
            }
        }

        BatchExport = batchExportViewModel ?? new ChartBatchExportViewModel(
            resourceBudget: typedResourceBudget,
            dialogService: dialogService,
            initialSymbol: _symbol,
            initialSaveDirectory: _saveDirectory);
        BatchExport.CurrentComparisonStyles = () => _chartSettingsManager?.Current.ComparisonSeries;
        BatchExport.PropertyChanged += OnBatchExportPropertyChanged;

        UpdateDimensions();
    }

    private void OnBatchExportPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(ChartBatchExportViewModel.IsRunning))
        {
            OnPropertyChanged(nameof(CanShowBatchStartButton));
        }
    }

    public async Task InitializeAsync()
    {
        if (IsDisposed) return;

        _ = BatchExport.LoadGroupsAsync();

        if (_chartSettingsManager != null)
        {
            await (_chartSettingsManager.EnsureLoadedAsync() ?? Task.CompletedTask);
            if (IsDisposed) return;
        }

        if (_templateService != null)
        {
            try
            {
                var customTemplates = await _templateService.GetAllAsync<ThemeTemplate>(TemplateType.Theme);
                if (IsDisposed) return;
                foreach (var template in customTemplates)
                {
                    if (template.Colors != null && !AvailableThemes.Any(t => t.Name.Equals(template.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        AvailableThemes.Add(new ExportThemeOption(template.Name, template.Colors, AppThemeMode.Dark, true));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load custom theme templates for export.");
            }
        }

        if (IsDisposed) return;

        _isHydratingSettings = true;
        try
        {
            if (!_hasUserEditedSettings && _chartSettingsManager?.Current is { } loadedSettings)
            {
                HydrateSavedSettings(loadedSettings);
            }

            if (!_hasUserEditedSettings && !string.IsNullOrWhiteSpace(_pendingSavedThemeName))
            {
                var matched = AvailableThemes.FirstOrDefault(t => t.Name.Equals(_pendingSavedThemeName, StringComparison.OrdinalIgnoreCase));
                if (matched != null)
                {
                    SelectedTheme = matched;
                }
                _pendingSavedThemeName = null;
            }
        }
        finally
        {
            _isHydratingSettings = false;
        }

        EvaluateReadOnlyPreferencesNotice();
        UpdateDimensions();
        await RequestPreviewUpdateAsync();
    }

    private void ApplySavedSettingsToFields(GlobalChartSettings saved)
    {
        if (!string.IsNullOrWhiteSpace(saved.ExportImageDirectory) && Directory.Exists(saved.ExportImageDirectory))
        {
            _saveDirectory = saved.ExportImageDirectory;
        }
        if (Enum.IsDefined(saved.ExportImageFormat))
        {
            _selectedFormat = saved.ExportImageFormat;
        }
        if (Enum.IsDefined(saved.ExportImageSizeMode))
        {
            _selectedSizeMode = saved.ExportImageSizeMode;
        }
        var resolvedSizingMode = GlobalChartSettings.ResolveEffectiveExportCustomSizingMode(
            saved.ExportImageCustomSizingMode,
            saved.ExportImageLockAspectRatio);
        _customSizingMode = resolvedSizingMode;
        _lockAspectRatio = resolvedSizingMode == ChartExportCustomSizingMode.WindowAspectRatio;
        _selectedRatioBaseAxis = Enum.IsDefined(saved.ExportImageRatioBaseAxis)
            ? saved.ExportImageRatioBaseAxis
            : ChartExportRatioBaseAxis.Width;
        _customAspectRatioPercent = ChartExportAspectRatioCalculator.SanitizeRatioPercent(saved.ExportImageAspectRatioPercent);
        _quality = Math.Clamp(saved.ExportImageQuality, ChartImageExportLimits.MinQuality, ChartImageExportLimits.MaxQuality);
        _includeVisualHeader = saved.ExportImageIncludeVisualHeader;
        _includeSymbol = saved.ExportImageIncludeSymbol;
        _includeCompanyName = saved.ExportImageIncludeCompanyName;
        _includeTimeframe = saved.ExportImageIncludeTimeframe;
        _includeDateRange = saved.ExportImageIncludeDateRange;
        _includeIndicators = saved.ExportImageIncludeIndicators;
        _includeBrand = saved.ExportImageIncludeBrand;
        _embedFileMetadata = saved.ExportImageEmbedFileMetadata;
        _includeCrosshair = saved.ExportImageIncludeCrosshair;
        _exportExtension = saved.ExportExtension;
        _pendingSavedThemeName = saved.ExportImageThemeName;
        EvaluateSaveDirectoryFallbackNotice(saved);
    }

    private void HydrateSavedSettings(GlobalChartSettings saved)
    {
        SaveDirectory = !string.IsNullOrWhiteSpace(saved.ExportImageDirectory) && Directory.Exists(saved.ExportImageDirectory)
            ? saved.ExportImageDirectory
            : ChartExportFileNameGenerator.GetDefaultExportDirectory();
        if (Enum.IsDefined(saved.ExportImageFormat))
        {
            SelectedFormat = saved.ExportImageFormat;
        }
        if (Enum.IsDefined(saved.ExportImageSizeMode))
        {
            SelectedSizeMode = saved.ExportImageSizeMode;
        }
        var resolvedSizingMode = GlobalChartSettings.ResolveEffectiveExportCustomSizingMode(
            saved.ExportImageCustomSizingMode,
            saved.ExportImageLockAspectRatio);
        _isSyncingSizingMode = true;
        try
        {
            CustomSizingMode = resolvedSizingMode;
            LockAspectRatio = resolvedSizingMode == ChartExportCustomSizingMode.WindowAspectRatio;
        }
        finally
        {
            _isSyncingSizingMode = false;
        }
        SelectedRatioBaseAxis = Enum.IsDefined(saved.ExportImageRatioBaseAxis)
            ? saved.ExportImageRatioBaseAxis
            : ChartExportRatioBaseAxis.Width;
        CustomAspectRatioPercent = ChartExportAspectRatioCalculator.SanitizeRatioPercent(saved.ExportImageAspectRatioPercent);
        Quality = Math.Clamp(saved.ExportImageQuality, ChartImageExportLimits.MinQuality, ChartImageExportLimits.MaxQuality);
        IncludeVisualHeader = saved.ExportImageIncludeVisualHeader;
        IncludeSymbol = saved.ExportImageIncludeSymbol;
        IncludeCompanyName = saved.ExportImageIncludeCompanyName;
        IncludeTimeframe = saved.ExportImageIncludeTimeframe;
        IncludeDateRange = saved.ExportImageIncludeDateRange;
        IncludeIndicators = saved.ExportImageIncludeIndicators;
        IncludeBrand = saved.ExportImageIncludeBrand;
        EmbedFileMetadata = saved.ExportImageEmbedFileMetadata;
        IncludeCrosshair = saved.ExportImageIncludeCrosshair;
        ExportExtension = saved.ExportExtension;
        if (saved.ExportExtension != null)
        {
            if (saved.ExportExtension.UseTransparentBackground.HasValue)
            {
                UseTransparentBackground = saved.ExportExtension.UseTransparentBackground.Value;
            }
            if (saved.ExportExtension.TargetMode is { } savedTargetMode && Enum.IsDefined(savedTargetMode))
            {
                SelectedTargetMode = (AvailableIndicators.Count == 0 && savedTargetMode != ChartExportTargetMode.FullChart)
                    ? ChartExportTargetMode.FullChart
                    : savedTargetMode;
            }
            if (!string.IsNullOrWhiteSpace(saved.ExportExtension.IndicatorYAxisScaleMode))
            {
                _savedIndicatorYAxisScaleMode = saved.ExportExtension.IndicatorYAxisScaleMode;
            }
        }
        _pendingSavedThemeName = saved.ExportImageThemeName;

        var (baseWidth, _, _, totalBaseHeight) = ChartImageExportGeometry.ResolveEffectiveBaseDimensions(
            _layout.TotalBounds.Width,
            _layout.TotalBounds.Height,
            IncludeVisualHeader);
        _isUpdatingCustomDimensions = true;
        try
        {
            CustomWidth = saved.ExportImageCustomWidth is >= ChartImageExportLimits.MinCustomDimension and <= ChartImageExportLimits.MaxDimensionLimit
                ? saved.ExportImageCustomWidth.Value
                : (int)Math.Round(baseWidth);
            CustomHeight = saved.ExportImageCustomHeight is >= ChartImageExportLimits.MinCustomDimension and <= ChartImageExportLimits.MaxDimensionLimit
                ? saved.ExportImageCustomHeight.Value
                : (int)Math.Round(totalBaseHeight);
        }
        finally
        {
            _isUpdatingCustomDimensions = false;
        }

        if (CustomSizingMode == ChartExportCustomSizingMode.CustomRatio100)
        {
            RecalculateDerivedDimensionForCustomRatio();
        }

        EvaluateSaveDirectoryFallbackNotice(saved);
    }

    private void EvaluateSaveDirectoryFallbackNotice(GlobalChartSettings saved)
    {
        if (!string.IsNullOrWhiteSpace(saved.ExportImageDirectory) && !Directory.Exists(saved.ExportImageDirectory))
        {
            var template = LocalizeOrDefault(
                "Dialog_ExportChartImage_DirectoryFallbackNoticeFormat",
                "Saved export folder '{0}' was not found; using default folder '{1}'.");
            IsSaveDirectoryFallbackNoticeVisible = true;
            SaveDirectoryFallbackNotice = string.Format(
                CultureInfo.CurrentCulture,
                template,
                saved.ExportImageDirectory.Trim(),
                SaveDirectory);
        }
        else
        {
            IsSaveDirectoryFallbackNoticeVisible = false;
            SaveDirectoryFallbackNotice = string.Empty;
        }
    }

    private void EvaluateReadOnlyPreferencesNotice()
    {
        if (!DataStorageGuard.IsWritable(_dataStorageState))
        {
            IsReadOnlyPreferencesNoticeVisible = true;
            ReadOnlyPreferencesNotice = LocalizeOrDefault(
                "Dialog_ExportChartImage_ReadOnlyPreferencesNotice",
                "Data folder is read-only; exported images can still be saved elsewhere, but export preferences will not be saved.");
        }
        else
        {
            IsReadOnlyPreferencesNoticeVisible = false;
            ReadOnlyPreferencesNotice = string.Empty;
        }
    }

    private void MarkUserEdited()
    {
        if (!_isHydratingSettings)
        {
            _hasUserEditedSettings = true;
        }
    }

    private IResourceBudgetCoordinator? ResolveTypedBudget() => _typedResourceBudget;

    private void OnTypedSourceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_snapshot.TypedExportGeneration?.CanPublish?.Invoke() == false)
            _typedSourceCts?.Cancel();
    }

    private void UnwatchTypedSource()
    {
        if (_typedSourceCts is null) return;
        if (_snapshot.TypedExportGeneration?.SourceOwner is { } owner)
            owner.PropertyChanged -= OnTypedSourceChanged;
        _typedSourceCts.Cancel();
        _typedSourceCts.Dispose();
        _typedSourceCts = null;
    }

    private void InvalidateTypedInvocation()
    {
        Interlocked.Increment(ref _typedInputRevision);
        if (_typedSaveActive)
            _exportCts?.Cancel();
    }

    partial void OnExportUsingCurrentChartTypeChanged(bool value)
    {
        OnPropertyChanged(nameof(SelectedChartTypeOption));
        OnPropertyChanged(nameof(IsCurrentOnly));
        OnPropertyChanged(nameof(CanSelectChartType));
        OnPropertyChanged(nameof(TypedExportNotice));
        StatusMessage = string.Empty;
        PreviewErrorMessage = string.Empty;
        _lastPreviewStatus = string.Empty;
        UnwatchTypedSource();
        if (value && _snapshot.TypedExportGeneration?.SourceOwner is { } owner)
        {
            _typedSourceCts = new CancellationTokenSource();
            _typedSourceToken = _typedSourceCts.Token;
            owner.PropertyChanged += OnTypedSourceChanged;
        }
        else
        {
            _typedSourceToken = default;
        }
        ClearPreviewImage();
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnFileNameChanged(string value) => InvalidateTypedInvocation();

    partial void OnSaveDirectoryChanged(string value)
    {
        InvalidateTypedInvocation();
        if (_isHydratingSettings)
        {
            return;
        }

        _hasUserEditedSettings = true;
        IsSaveDirectoryFallbackNoticeVisible = false;
        SaveDirectoryFallbackNotice = string.Empty;
    }

    partial void OnSelectedFormatChanged(ImageExportFormat value)
    {
        ClearResolvedJpegRefusal();
        MarkUserEdited();
        OnPropertyChanged(nameof(IsQualityVisible));
        OnPropertyChanged(nameof(CanEmbedFileMetadata));
        OnPropertyChanged(nameof(CanUseTransparentBackground));
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(TypedExportNotice));
        if (!_isHydratingSettings)
        {
            _ = RequestPreviewUpdateAsync();
        }
    }

    partial void OnQualityChanged(int value)
    {
        MarkUserEdited();
        int clamped = Math.Clamp(value, ChartImageExportLimits.MinQuality, ChartImageExportLimits.MaxQuality);
        if (clamped != value)
        {
            Quality = clamped;
        }
    }

    partial void OnSelectedSizeModeChanged(ChartExportSizeMode value)
    {
        MarkUserEdited();
        OnPropertyChanged(nameof(IsCustomSize));
        if (!_isHydratingSettings)
        {
            UpdateDimensions();
            _ = RequestPreviewUpdateAsync();
        }
    }

    partial void OnCustomWidthChanged(int value)
    {
        if (_isUpdatingCustomDimensions)
        {
            return;
        }

        MarkUserEdited();
        if (_isHydratingSettings)
        {
            return;
        }

        if (CustomSizingMode == ChartExportCustomSizingMode.WindowAspectRatio)
        {
            ApplyWindowAspectRatioFromWidth(value);
            UpdateDimensions();
            _ = RequestPreviewUpdateAsync();
            return;
        }

        if (CustomSizingMode == ChartExportCustomSizingMode.CustomRatio100)
        {
            if (SelectedRatioBaseAxis == ChartExportRatioBaseAxis.Width)
            {
                RecalculateDerivedDimensionForCustomRatio();
            }

            UpdateDimensions();
            _ = RequestPreviewUpdateAsync();
            return;
        }

        ClearClampedState();
        UpdateDimensions();
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnCustomHeightChanged(int value)
    {
        if (_isUpdatingCustomDimensions)
        {
            return;
        }

        MarkUserEdited();
        if (_isHydratingSettings)
        {
            return;
        }

        if (CustomSizingMode == ChartExportCustomSizingMode.WindowAspectRatio)
        {
            ApplyWindowAspectRatioFromHeight(value);
            UpdateDimensions();
            _ = RequestPreviewUpdateAsync();
            return;
        }

        if (CustomSizingMode == ChartExportCustomSizingMode.CustomRatio100)
        {
            if (SelectedRatioBaseAxis == ChartExportRatioBaseAxis.Height)
            {
                RecalculateDerivedDimensionForCustomRatio();
            }

            UpdateDimensions();
            _ = RequestPreviewUpdateAsync();
            return;
        }

        ClearClampedState();
        UpdateDimensions();
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnLockAspectRatioChanged(bool value)
    {
        if (_isSyncingSizingMode)
        {
            return;
        }

        MarkUserEdited();
        _isSyncingSizingMode = true;
        try
        {
            CustomSizingMode = value
                ? ChartExportCustomSizingMode.WindowAspectRatio
                : (CustomSizingMode == ChartExportCustomSizingMode.WindowAspectRatio
                    ? ChartExportCustomSizingMode.Free
                    : CustomSizingMode);
        }
        finally
        {
            _isSyncingSizingMode = false;
        }
    }

    partial void OnCustomSizingModeChanged(ChartExportCustomSizingMode value)
    {
        if (!_isSyncingSizingMode)
        {
            MarkUserEdited();
            _isSyncingSizingMode = true;
            try
            {
                LockAspectRatio = value == ChartExportCustomSizingMode.WindowAspectRatio;
            }
            finally
            {
                _isSyncingSizingMode = false;
            }
        }

        if (_isHydratingSettings)
        {
            return;
        }

        if (value == ChartExportCustomSizingMode.WindowAspectRatio)
        {
            ClearClampedState();
            ApplyWindowAspectRatioFromWidth(CustomWidth);
        }
        else if (value == ChartExportCustomSizingMode.CustomRatio100)
        {
            RecalculateDerivedDimensionForCustomRatio();
        }
        else
        {
            ClearClampedState();
        }

        UpdateDimensions();
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnSelectedRatioBaseAxisChanged(ChartExportRatioBaseAxis value)
    {
        MarkUserEdited();
        if (_isHydratingSettings || CustomSizingMode != ChartExportCustomSizingMode.CustomRatio100)
        {
            return;
        }

        RecalculateDerivedDimensionForCustomRatio();
        UpdateDimensions();
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnCustomAspectRatioPercentChanged(decimal value)
    {
        MarkUserEdited();
        decimal sanitized = ChartExportAspectRatioCalculator.SanitizeRatioPercent(value);
        if (sanitized != value)
        {
            CustomAspectRatioPercent = sanitized;
            return;
        }

        if (!_isHydratingSettings && CustomSizingMode == ChartExportCustomSizingMode.CustomRatio100)
        {
            RecalculateDerivedDimensionForCustomRatio();
            UpdateDimensions();
            _ = RequestPreviewUpdateAsync();
        }
    }

    private void ApplyWindowAspectRatioFromWidth(int widthPx)
    {
        var (baseWidth, _, _, totalBaseHeight) = ChartImageExportGeometry.ResolveEffectiveBaseDimensions(
            _layout.TotalBounds.Width,
            _layout.TotalBounds.Height,
            IncludeVisualHeader);
        double ratio = baseWidth / totalBaseHeight;

        _isUpdatingCustomDimensions = true;
        try
        {
            CustomHeight = Math.Clamp(
                (int)Math.Round(widthPx / ratio),
                ChartImageExportLimits.MinCustomDimension,
                ChartImageExportLimits.MaxDimensionLimit);
        }
        finally
        {
            _isUpdatingCustomDimensions = false;
        }
    }

    private void ApplyWindowAspectRatioFromHeight(int heightPx)
    {
        var (baseWidth, _, _, totalBaseHeight) = ChartImageExportGeometry.ResolveEffectiveBaseDimensions(
            _layout.TotalBounds.Width,
            _layout.TotalBounds.Height,
            IncludeVisualHeader);
        double ratio = baseWidth / totalBaseHeight;

        _isUpdatingCustomDimensions = true;
        try
        {
            CustomWidth = Math.Clamp(
                (int)Math.Round(heightPx * ratio),
                ChartImageExportLimits.MinCustomDimension,
                ChartImageExportLimits.MaxDimensionLimit);
        }
        finally
        {
            _isUpdatingCustomDimensions = false;
        }
    }

    private void RecalculateDerivedDimensionForCustomRatio()
    {
        int rawAnchor = SelectedRatioBaseAxis == ChartExportRatioBaseAxis.Width
            ? CustomWidth
            : CustomHeight;
        int clampedAnchor = Math.Clamp(
            rawAnchor,
            ChartImageExportLimits.MinCustomDimension,
            ChartImageExportLimits.MaxDimensionLimit);
        decimal sanitizedRatio = ChartExportAspectRatioCalculator.SanitizeRatioPercent(CustomAspectRatioPercent);

        var result = ChartExportAspectRatioCalculator.ComputeFromAnchor(
            clampedAnchor,
            SelectedRatioBaseAxis,
            sanitizedRatio,
            ChartImageExportLimits.MinCustomDimension,
            ChartImageExportLimits.MaxDimensionLimit);

        _isUpdatingCustomDimensions = true;
        try
        {
            if (SelectedRatioBaseAxis == ChartExportRatioBaseAxis.Width)
            {
                if (rawAnchor != clampedAnchor)
                {
                    CustomWidth = clampedAnchor;
                }

                CustomHeight = result.HeightPx;
            }
            else
            {
                if (rawAnchor != clampedAnchor)
                {
                    CustomHeight = clampedAnchor;
                }

                CustomWidth = result.WidthPx;
            }
        }
        finally
        {
            _isUpdatingCustomDimensions = false;
        }

        if (result.WasClamped)
        {
            IsCustomRatioClamped = true;
            var fallbackTemplate = string.Create(
                CultureInfo.InvariantCulture,
                $"Derived size exceeded {ChartImageExportLimits.MinCustomDimension}\u2013{ChartImageExportLimits.MaxDimensionLimit} px and was clamped to {{0}}\u00D7{{1}} px (effective 100:{{2:0.##}}).");
            var template = LocalizeOrDefault(
                "Dialog_ExportChartImage_RatioClampedFormat",
                fallbackTemplate);
            CustomRatioClampedMessage = string.Format(
                CultureInfo.CurrentCulture,
                template,
                result.WidthPx,
                result.HeightPx,
                result.EffectiveRatioPer100);
        }
        else
        {
            ClearClampedState();
        }
    }

    private void ClearClampedState()
    {
        IsCustomRatioClamped = false;
        CustomRatioClampedMessage = string.Empty;
    }

    partial void OnSelectedThemeChanged(ExportThemeOption? value)
    {
        MarkUserEdited();
        if (!_isHydratingSettings)
        {
            _ = RequestPreviewUpdateAsync();
        }
    }

    partial void OnIncludeVisualHeaderChanged(bool value)
    {
        MarkUserEdited();
        if (!_isHydratingSettings)
        {
            UpdateDimensions();
            _ = RequestPreviewUpdateAsync();
        }
    }

    partial void OnIncludeSymbolChanged(bool value)
    {
        MarkUserEdited();
        if (!_isHydratingSettings) _ = RequestPreviewUpdateAsync();
    }

    partial void OnIncludeCompanyNameChanged(bool value)
    {
        MarkUserEdited();
        if (!_isHydratingSettings) _ = RequestPreviewUpdateAsync();
    }

    partial void OnIncludeTimeframeChanged(bool value)
    {
        MarkUserEdited();
        if (!_isHydratingSettings) _ = RequestPreviewUpdateAsync();
    }

    partial void OnIncludeDateRangeChanged(bool value)
    {
        MarkUserEdited();
        if (!_isHydratingSettings) _ = RequestPreviewUpdateAsync();
    }

    partial void OnIncludeIndicatorsChanged(bool value)
    {
        MarkUserEdited();
        OnPropertyChanged(nameof(TypedExportNotice));
        if (!_isHydratingSettings) _ = RequestPreviewUpdateAsync();
    }

    partial void OnIncludeBrandChanged(bool value)
    {
        MarkUserEdited();
        if (!_isHydratingSettings) _ = RequestPreviewUpdateAsync();
    }

    partial void OnEmbedFileMetadataChanged(bool value)
    {
        InvalidateTypedInvocation();
        MarkUserEdited();
    }

    partial void OnIncludeCrosshairChanged(bool value)
    {
        MarkUserEdited();
        OnPropertyChanged(nameof(TypedExportNotice));
        if (!_isHydratingSettings)
        {
            _ = RequestPreviewUpdateAsync();
        }
    }

    partial void OnExportExtensionChanged(ChartExportExtensionSettings? value)
    {
        MarkUserEdited();
    }

    partial void OnUseTransparentBackgroundChanged(bool value)
    {
        ClearResolvedJpegRefusal();
        MarkUserEdited();
        if (_isHydratingSettings) return;
        _hasEditedTransparentOrTarget = true;
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnSelectedTargetModeChanged(ChartExportTargetMode value)
    {
        MarkUserEdited();
        OnPropertyChanged(nameof(TypedExportNotice));
        if (value == ChartExportTargetMode.SelectedIndicator && SelectedIndicator == null && AvailableIndicators.Count > 0)
        {
            SelectedIndicator = AvailableIndicators[0];
        }
        if (_isHydratingSettings) return;
        _hasEditedTransparentOrTarget = true;
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnSelectedIndicatorChanged(ExportIndicatorOption? value)
    {
        MarkUserEdited();
        if (_isHydratingSettings) return;
        if (SelectedTargetMode == ChartExportTargetMode.SelectedIndicator)
        {
            _ = RequestPreviewUpdateAsync();
        }
    }

    public (int Width, int Height, float Scale) CalculateOutputDimensions()
    {
        var (baseWidth, _, _, totalBaseHeight) = ChartImageExportGeometry.ResolveEffectiveBaseDimensions(
            _layout.TotalBounds.Width,
            _layout.TotalBounds.Height,
            IncludeVisualHeader);

        switch (SelectedSizeMode)
        {
            case ChartExportSizeMode.Preset1280x720:
                return ChartImageExportGeometry.FitWithinBounds(baseWidth, totalBaseHeight, ChartImageExportLimits.PresetHdWidth, ChartImageExportLimits.PresetHdHeight);
            case ChartExportSizeMode.Preset1920x1080:
                return ChartImageExportGeometry.FitWithinBounds(baseWidth, totalBaseHeight, ChartImageExportLimits.PresetFhdWidth, ChartImageExportLimits.PresetFhdHeight);
            case ChartExportSizeMode.Preset3840x2160:
                return ChartImageExportGeometry.FitWithinBounds(baseWidth, totalBaseHeight, ChartImageExportLimits.Preset4kWidth, ChartImageExportLimits.Preset4kHeight);
            case ChartExportSizeMode.Custom:
                {
                    int w = Math.Clamp(CustomWidth, ChartImageExportLimits.MinServiceDimension, ChartImageExportLimits.MaxDimensionLimit);
                    int h = Math.Clamp(CustomHeight, ChartImageExportLimits.MinServiceDimension, ChartImageExportLimits.MaxDimensionLimit);
                    return (w, h, 1.0f);
                }
            case ChartExportSizeMode.CurrentWindow:
            default:
                {
                    int w = Math.Max(ChartImageExportLimits.MinServiceDimension, (int)Math.Round(baseWidth));
                    int h = Math.Max(ChartImageExportLimits.MinServiceDimension, (int)Math.Round(totalBaseHeight));
                    return (w, h, 1.0f);
                }
        }
    }

    private void UpdateDimensions()
    {
        var (pixelWidth, pixelHeight, _) = CalculateOutputDimensions();
        OutputDimensionsText = string.Create(CultureInfo.InvariantCulture, $"{pixelWidth} \u00D7 {pixelHeight} px");
    }

    /// <summary>
    /// Renders preview (<paramref name="previewMaxWidth"/> non-null) or full-size bytes. Uses the layered export
    /// path when a scene was captured and the service supports it; otherwise the legacy path.
    /// </summary>
    private CoreIndicatorSettings? ResolveSelectedIndicatorSetting()
    {
        if (SelectedIndicator == null || _snapshot.IndicatorSettings == null)
        {
            return null;
        }

        for (int i = 0; i < _snapshot.IndicatorSettings.Count; i++)
        {
            var ind = _snapshot.IndicatorSettings[i];
            if (ind.IsEnabled && string.Equals(ind.Id, SelectedIndicator.Id, StringComparison.Ordinal))
            {
                return ind;
            }
        }

        return null;
    }

    private IReadOnlyList<CoreIndicatorSettings> ResolveActiveIndicatorSettings()
    {
        if (_snapshot.IndicatorSettings == null || _snapshot.IndicatorSettings.Count == 0)
        {
            return Array.Empty<CoreIndicatorSettings>();
        }

        var list = new List<CoreIndicatorSettings>();
        for (int i = 0; i < _snapshot.IndicatorSettings.Count; i++)
        {
            var ind = _snapshot.IndicatorSettings[i];
            if (ind.IsEnabled)
            {
                list.Add(ind);
            }
        }

        return list;
    }

    private static string ResolveIndicatorName(CoreIndicatorSettings indicator)
    {
        if (!string.IsNullOrWhiteSpace(indicator.DisplayName))
        {
            return indicator.DisplayName;
        }
        return indicator.TypeEnum?.ToString() ?? indicator.Id;
    }

    private void ClearPreviewImage()
    {
        var oldImage = PreviewImage;
        PreviewImage = null;
        oldImage?.Dispose();
    }

    private void ApplyPreviewFailure(string message, bool notifyTypedNotice = false)
    {
        StatusMessage = message;
        PreviewErrorMessage = message;
        _lastPreviewStatus = message;
        if (notifyTypedNotice)
        {
            OnPropertyChanged(nameof(TypedExportNotice));
        }
    }

    private void ClearPreviewErrors()
    {
        PreviewErrorMessage = string.Empty;
        if (!string.IsNullOrEmpty(_lastPreviewStatus) &&
            string.Equals(StatusMessage, _lastPreviewStatus, StringComparison.Ordinal))
        {
            StatusMessage = string.Empty;
        }
        _lastPreviewStatus = string.Empty;
    }

    private string? GetTypedModeHardRefusal(ChartImageExportOptions options)
    {
        if (options.TargetMode != ChartExportTargetMode.FullChart)
        {
            return LocalizeOrDefault("Dialog_ExportChartImage_TypedUnsupported",
                "This chart or selection cannot use current chart type export. Select full-chart PNG without active indicators, drawings, or a crosshair, or turn off the option.");
        }

        if (_snapshot.TypedExportGeneration is { } generation &&
            (generation.Spec.ChartType != _chartType ||
             _typedSourceToken.IsCancellationRequested ||
             generation.Lifetime.IsCancellationRequested ||
             generation.CanPublish?.Invoke() == false))
        {
            return LocalizeOrDefault("Dialog_ExportChartImage_TypedStale",
                "The source chart changed. Reopen the export dialog to use the current chart type.");
        }

        return null;
    }

    private bool CanUseTypedExportPipeline(ChartImageExportOptions options) =>
        _snapshot.TypedExportGeneration is { } generation &&
        generation.Spec.ChartType == _chartType &&
        ResolveTypedBudget() is not null &&
        _exportService is ChartImageExportService &&
        options.TargetMode == ChartExportTargetMode.FullChart &&
        options.Format == ImageExportFormat.Png &&
        !options.IncludeCrosshair &&
        _snapshot.PriceScale == PriceScaleType.Linear &&
        !(options.IncludeIndicators && _snapshot.IndicatorSettings?.Any(s => s.IsEnabled) == true) &&
        !_objectManager.Objects.Any(o => _objectManager.IsVisible(o.Id)) &&
        !_typedSourceToken.IsCancellationRequested &&
        !generation.Lifetime.IsCancellationRequested &&
        generation.CanPublish?.Invoke() != false;

    private Task<byte[]> RenderTypedExportBytesAsync(
        ChartImageExportOptions options, ChartImageMetadata metadata, int? previewMaxWidth, CancellationToken token)
    {
        var geometry = ChartImageExportGeometry.Compute(
            _layout.TotalBounds.Width, _layout.TotalBounds.Height, options, previewMaxWidth);
        var background = options.UseTransparentBackground ? AiChartBackground.Transparent : AiChartBackground.White;
        var appearance = new ChartAppearanceSnapshot(_typedAppearanceSettings,
            SelectedTheme?.Mode ?? AppThemeMode.Dark, options.OverrideThemeColors ?? _themeManager.CurrentTheme,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>());
        var header = options.IncludeVisualHeader
            ? new AiChartHeaderMetadata(
                Symbol: options.IncludeSymbol ? metadata.Symbol : null,
                ShortName: options.IncludeCompanyName ? metadata.CompanyName : null,
                Timeframe: options.IncludeTimeframe ? metadata.Timeframe : null,
                Brand: options.IncludeBrand ? "StockAnalyzer" : null,
                DataAsOf: options.IncludeDateRange && metadata.StartDate is { } start && metadata.EndDate is { } end
                    ? string.Create(CultureInfo.InvariantCulture, $"{start:yyyy-MM-dd} – {end:yyyy-MM-dd}") : null)
            : null;
        var request = new AiChartImageRequest(Array.Empty<CandleData>(), geometry.PixelWidth,
            geometry.PixelHeight, background, IncludeVolume: false, HeaderMetadata: header);
        var service = (ChartImageExportService)_exportService;
        var generation = _snapshot.TypedExportGeneration!;
        var budget = ResolveTypedBudget()!;
        var sourceToken = _typedSourceToken;
        return Task.Run(() =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, generation.Lifetime, sourceToken);
            using var profile = ChartRenderProfile.CreateUserSettings(appearance, preferredFontFamily: null,
                includeHeader: options.IncludeVisualHeader, background: background);
            return service.RenderTypedChartImage(_snapshot, 0, generation.SourceCount, request, profile,
                budget, linked.Token, useSnapshotViewport: true).Png;
        }, token);
    }

    private Task<byte[]> RenderExportBytesAsync(
        ExportChartTypeContext chart,
        ChartImageExportOptions options,
        ChartImageMetadata metadata,
        int? previewMaxWidth,
        CancellationToken cancellationToken = default)
    {
        if (options.TargetMode == ChartExportTargetMode.SelectedIndicator)
        {
            var targetInd = ResolveSelectedIndicatorSetting();
            if (_indicatorExportService == null || targetInd == null)
            {
                return Task.FromResult(Array.Empty<byte>());
            }

            var indicatorMetadata = metadata with { IndicatorsSummary = ResolveIndicatorName(targetInd) };
            return _indicatorExportService.RenderSingleIndicatorImageAsync(
                _snapshot, _layout, _transform, targetInd, options, _themeManager,
                _renderConfig, _chartType, indicatorMetadata, previewMaxWidth, cancellationToken);
        }

        if (options.TargetMode == ChartExportTargetMode.AllActiveIndicators)
        {
            var activeIndicators = ResolveActiveIndicatorSettings();
            if (_indicatorExportService == null || activeIndicators.Count == 0)
            {
                return Task.FromResult(Array.Empty<byte>());
            }

            var sampleInd = activeIndicators[0];
            var sampleMetadata = metadata with { IndicatorsSummary = ResolveIndicatorName(sampleInd) };
            return _indicatorExportService.RenderSingleIndicatorImageAsync(
                _snapshot, _layout, _transform, sampleInd, options, _themeManager,
                _renderConfig, _chartType, sampleMetadata, previewMaxWidth, cancellationToken);
        }

        return RenderFullChartAsync(chart, options, metadata, previewMaxWidth);
    }

    private async Task<byte[]> RenderFullChartAsync(ExportChartTypeContext chart,
        ChartImageExportOptions options, ChartImageMetadata metadata, int? previewMaxWidth)
    {
        using var converted = ReferenceEquals(chart, _converted?.Chart) ? _converted!.Retain() : null;
        var manager = converted?.Drawings.Manager ?? _objectManager;
        var scene = converted == null ? _layeredScene : converted.Drawings.Scene;
        if (converted != null)
        {
            metadata = metadata with { StartDate = converted.Start, EndDate = converted.End,
                IndicatorsSummary = string.Join(", ", chart.Snapshot.IndicatorSettings
                    .Where(i => IndicatorPlacementResolver.Resolve(i, chart.Config.IsSubWindowVisible) != IndicatorPlacement.Skipped
                        && (chart.Transform.Metadata.IsMainWindowVisible || IndicatorPlacementResolver.IsSubWindowCategory(i))
                        && chart.Snapshot.IndicatorResults?.TryGetValue(i.Id, out var result) == true && result.IsSuccessful)
                    .Select(i => i.DisplayName ?? i.TypeEnum?.ToString() ?? i.Id)) };
            if (options.CrosshairAnchor is { } anchor && anchor.Timestamp is { } timestamp)
            {
                var mapped = ExportDrawingProjection.Map(_singleSource!, chart, converted.Reverse, timestamp);
                var area = chart.Layout.ChartArea;
                if (mapped is { } time && area.Width > 0 && area.Height > 0)
                {
                    var point = chart.Transform.ChartToScreen(new ChartPoint(time, anchor.Price));
                    double x = point.X / area.Width, y = point.Y / area.Height;
                    options = options with { IncludeCrosshair = x is >= 0 and <= 1 && y is >= 0 and <= 1,
                        CrosshairAnchor = anchor with { Timestamp = time, NormalizedX = x, NormalizedY = y } };
                }
                else options = options with { IncludeCrosshair = false, CrosshairAnchor = null };
            }
            await converted.RenderGate.WaitAsync();
        }
        try
        {
            // A cancelled preview can still be painting on a worker when the next export starts.
            var renderer = chart.CreateRenderer();
            using var ownedRenderer = ReferenceEquals(chart, _originalChart) ? null : renderer as IDisposable;
            if (scene != null && _exportService is ILayeredChartImageExportService layered)
            {
                return previewMaxWidth.HasValue
                    ? await layered.RenderLayeredChartPreviewAsync(
                        chart.Snapshot, chart.Layout, chart.Transform, options, _themeManager,
                        manager, renderer, chart.Config, chart.Type, _rulerRenderer, metadata, scene, previewMaxWidth.Value)
                    : await layered.RenderLayeredChartImageAsync(
                        chart.Snapshot, chart.Layout, chart.Transform, options, _themeManager,
                        manager, renderer, chart.Config, chart.Type, _rulerRenderer, metadata, scene);
            }

            return previewMaxWidth.HasValue
                ? await _exportService.RenderChartPreviewAsync(
                    chart.Snapshot, chart.Layout, chart.Transform, options, _themeManager,
                    manager, renderer, chart.Config, chart.Type, _rulerRenderer, metadata, previewMaxWidth.Value)
                : await _exportService.RenderChartImageAsync(
                    chart.Snapshot, chart.Layout, chart.Transform, options, _themeManager,
                    manager, renderer, chart.Config, chart.Type, _rulerRenderer, metadata);
        }
        finally { converted?.RenderGate.Release(); }
    }

    private async Task RequestPreviewUpdateAsync()
    {
        if (IsDisposed) return;
        InvalidateTypedInvocation();
        bool useTyped = ExportUsingCurrentChartType;

        var newCts = new CancellationTokenSource();
        var ct = newCts.Token;
        var previousCts = Interlocked.Exchange(ref _previewCts, newCts);
        previousCts?.Cancel();
        previousCts?.Dispose();

        if (IsDisposed)
        {
            var leaked = Interlocked.Exchange(ref _previewCts, null);
            leaked?.Cancel();
            leaked?.Dispose();
            return;
        }

        try
        {
            IsLoadingPreview = true;
            PreviewErrorMessage = string.Empty;
            await Task.Delay(50, ct); // Debounce
            if (IsDisposed || ct.IsCancellationRequested) return;

            if (!useTyped && SelectedTargetMode != ChartExportTargetMode.FullChart && !HasActiveIndicators)
            {
                ClearPreviewErrors();
                PreviewErrorMessage = LocalizeOrDefault(
                    "Dialog_ExportChartImage_NoActiveIndicators",
                    "No active indicators are available to export.");
                ClearPreviewImage();
                return;
            }

            var options = BuildExportOptions();
            var metadata = BuildMetadata();

            if (useTyped && GetTypedModeHardRefusal(options) is { } refusal)
            {
                ApplyPreviewFailure(refusal, notifyTypedNotice: true);
                ClearPreviewImage();
                return;
            }

            var chart = await PrepareChartAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (chart == null)
            {
                ApplyPreviewFailure(ExportChartTypeOption.InvalidMessage);
                ClearPreviewImage();
                return;
            }

            bool useTypedPipeline = useTyped && CanUseTypedExportPipeline(options);
            var previewBytes = useTypedPipeline
                ? await RenderTypedExportBytesAsync(options, metadata, PreviewMaxWidth, ct)
                : await RenderExportBytesAsync(chart, options, metadata, PreviewMaxWidth, ct);
            if (!ReferenceEquals(chart, _originalChart)) _singleSource?.Validate();

            if (IsDisposed || ct.IsCancellationRequested) return;
            if (useTyped && GetTypedModeHardRefusal(options) is { } afterRender)
            {
                ApplyPreviewFailure(afterRender, notifyTypedNotice: true);
                ClearPreviewImage();
                return;
            }
            if (previewBytes == null || previewBytes.Length == 0)
            {
                ClearPreviewErrors();
                PreviewErrorMessage = LocalizeOrDefault("Dialog_ExportChartImage_RenderFailed", "Failed to render chart image.");
                ClearPreviewImage();
                return;
            }

            using var stream = new MemoryStream(previewBytes);
            var newImage = new Bitmap(stream);
            if (IsDisposed || ct.IsCancellationRequested)
            {
                newImage.Dispose();
                return;
            }

            ClearPreviewErrors();
            var oldImage = PreviewImage;
            PreviewImage = newImage;
            oldImage?.Dispose();
        }
        catch (OperationCanceledException)
        {
            // Expected on fast parameter changes
        }
        catch (Exception ex)
        {
            if (ex is ExportConversionException && !IsDisposed && !ct.IsCancellationRequested)
            {
                ClearPreviewImage();
                ConversionNotice = ex.Message;
                ApplyPreviewFailure(ex.Message);
                return;
            }
            _logger.LogError(ex, "Failed to render chart export preview.");
            if (!IsDisposed && !ct.IsCancellationRequested)
            {
                ClearPreviewImage();
                ApplyPreviewFailure(LocalizeOrDefault("Dialog_ExportChartImage_RenderFailed", "Failed to render chart image."));
            }
        }
        finally
        {
            if (!IsDisposed && !ct.IsCancellationRequested)
            {
                IsLoadingPreview = false;
            }
        }
    }

    private static string LocalizeOrDefault(string key, string fallback)
        => LocalizationManager.Instance.TryGet(key, out var value) ? value : fallback;

    [RelayCommand]
    private async Task BrowseFolderAsync()
    {
        try
        {
            var picked = await _dialogService.ShowOpenFolderDialogAsync(
                LocalizeOrDefault("Dialog_ExportChartImage_BrowseTitle", "Select Save Folder"),
                SaveDirectory);

            if (!string.IsNullOrWhiteSpace(picked))
            {
                SaveDirectory = picked;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to browse save folder.");
        }
    }

    private bool TryRefuseTransparentJpegSave()
    {
        if (!HasTransparentJpegSelection)
        {
            ClearResolvedJpegRefusal();
            return false;
        }

        var reason = LocalizeOrDefault("Dialog_ExportChartImage_JpegTransparencyRefused",
            "JPEG does not support a transparent background. Select PNG or WebP.");
        SetProperty(ref _jpegRefusal, reason, nameof(DisplayStatusMessage));
        return true;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (TryRefuseTransparentJpegSave()) return;
        bool useTyped = ExportUsingCurrentChartType;
        long revision = Interlocked.Read(ref _typedInputRevision);
        var typedOptions = useTyped ? BuildExportOptions() : null;
        if (typedOptions is not null && GetTypedModeHardRefusal(typedOptions) is { } refusal)
        {
            ApplyPreviewFailure(refusal, notifyTypedNotice: true);
            return;
        }

        if (SelectedTargetMode == ChartExportTargetMode.AllActiveIndicators)
        {
            await SaveAllActiveIndicatorsAsync();
            return;
        }

        if (string.IsNullOrWhiteSpace(SaveDirectory) || string.IsNullOrWhiteSpace(FileName) || !IsValidFileName(FileName))
        {
            StatusMessage = LocalizeOrDefault(
                "Dialog_ExportChartImage_InvalidDestination",
                "Please select a valid destination folder and file name.");
            return;
        }

        if (SelectedTargetMode == ChartExportTargetMode.SelectedIndicator && ResolveSelectedIndicatorSetting() == null)
        {
            StatusMessage = LocalizeOrDefault(
                "Dialog_ExportChartImage_NoActiveIndicators",
                "No active indicators are available to export.");
            return;
        }

        var exportState = ResetExportCts();
        if (exportState == null) return;
        var (exportCts, ct) = exportState.Value;
        try
        {
            _savingSelection = true;
            OnPropertyChanged(nameof(CanSelectChartType));
            OnPropertyChanged(nameof(CanToggleCurrentChartType));
            var requestedFormat = SelectedFormat;
            var requestedMode = SelectedTargetMode;
            var chart = await PrepareChartAsync(ct);
            if (requestedFormat != SelectedFormat || requestedMode != SelectedTargetMode || ct.IsCancellationRequested) return;
            if (TryRefuseTransparentJpegSave()) return;
            if (chart == null)
            {
                StatusMessage = ExportChartTypeOption.InvalidMessage;
                ClearPreviewImage();
                return;
            }
            var ext = ChartExportFileNameGenerator.GetFileExtension(SelectedFormat);
            var fullPath = Path.Combine(SaveDirectory, $"{FileName}{ext}");
            bool overwriteConfirmed = false;

            if (File.Exists(fullPath))
            {
                var title = LocalizeOrDefault("Dialog_Confirm_Title", "Confirmation");
                var template = LocalizeOrDefault(
                    "Dialog_ExportChartImage_OverwriteConfirm",
                    "A file named '{0}' already exists. Do you want to overwrite it?");
                var message = string.Format(CultureInfo.CurrentCulture, template, Path.GetFileName(fullPath));

                var confirmed = await _dialogService.ShowConfirmationAsync(title, message);
                if (IsDisposed || ct.IsCancellationRequested) return;
                if (!confirmed)
                {
                    StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_SaveCancelled", "Save cancelled.");
                    return;
                }
                overwriteConfirmed = true;
            }

            if (IsDisposed || requestedFormat != SelectedFormat || requestedMode != SelectedTargetMode ||
                useTyped != ExportUsingCurrentChartType || !ReferenceEquals(chart, ResolveChart()) ||
                (useTyped && revision != Interlocked.Read(ref _typedInputRevision)))
                return;
            if (TryRefuseTransparentJpegSave()) return;
            if (typedOptions is not null && GetTypedModeHardRefusal(typedOptions) is { } beforeRender)
            {
                ApplyPreviewFailure(beforeRender, notifyTypedNotice: true);
                return;
            }

            if (!ReferenceEquals(chart, _originalChart)) _singleSource?.Validate();
            var options = typedOptions ?? BuildExportOptions();
            bool useTypedPipeline = useTyped && CanUseTypedExportPipeline(options);
            _typedSaveActive = useTypedPipeline;
            BeginExportProgress();

            var metadata = BuildMetadata();

            var imageBytes = useTypedPipeline
                ? await RenderTypedExportBytesAsync(options, metadata, null, ct)
                : await RenderExportBytesAsync(chart, options, metadata, null, ct);

            if (IsDisposed || ct.IsCancellationRequested) return;
            if (TryRefuseTransparentJpegSave()) return;

            if (imageBytes == null || imageBytes.Length == 0)
            {
                StatusMessage = SelectedTargetMode == ChartExportTargetMode.SelectedIndicator
                    ? LocalizeOrDefault(
                        "Dialog_ExportChartImage_IndicatorExportNoOutput",
                        "No indicator images could be exported (no renderable values in the visible range).")
                    : LocalizeOrDefault("Dialog_ExportChartImage_RenderFailed", "Failed to render chart image.");
                return;
            }

            bool success;
            if (useTypedPipeline)
            {
                if (revision != Interlocked.Read(ref _typedInputRevision)) return;
                if (GetTypedModeHardRefusal(options) is { } beforeWrite)
                {
                    ApplyPreviewFailure(beforeWrite, notifyTypedNotice: true);
                    return;
                }
                var gateway = new FileChartExportWriteGateway(Path.GetDirectoryName(Path.GetFullPath(fullPath))!);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct,
                    _snapshot.TypedExportGeneration!.Lifetime, _typedSourceToken);
                var written = await gateway.WriteImageAsync(new ChartExportImageWriteRequest
                {
                    FileName = Path.GetFileName(fullPath),
                    PngBytes = imageBytes,
                    Metadata = options.EmbedFileMetadata ? metadata : null,
                    Overwrite = overwriteConfirmed
                }, linked.Token);
                success = written.Status == ChartExportWriteStatus.Succeeded;
            }
            else
            {
                if (useTyped != ExportUsingCurrentChartType || options.TargetMode != SelectedTargetMode ||
                    options.Format != SelectedFormat || !ReferenceEquals(chart, ResolveChart())) return;
                if (useTyped && GetTypedModeHardRefusal(options) is { } beforeWrite)
                {
                    ApplyPreviewFailure(beforeWrite, notifyTypedNotice: true);
                    return;
                }
                if (!ReferenceEquals(chart, _originalChart)) _singleSource?.Validate();
                if (ReferenceEquals(chart, _converted?.Chart))
                {
                    if (overwriteConfirmed)
                    {
                        await AtomicFileWriter.WriteAllBytesAsync(fullPath, imageBytes, ct);
                        success = true;
                    }
                    else success = await AtomicFileWriter.WriteAllBytesIfNotExistsAsync(fullPath, imageBytes, ct);
                }
                else success = await _exportService.ExportToFileAsync(fullPath, imageBytes);
            }
            if (IsDisposed || ct.IsCancellationRequested) return;

            if (success)
            {
                await PersistExportSettingsBestEffortAsync();
                if (IsDisposed || ct.IsCancellationRequested) return;
                RequestClose?.Invoke(true);
            }
            else
            {
                StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_SaveFailed", "Failed to save file to disk.");
            }
        }
        catch (OperationCanceledException)
        {
            if (!OwnsExport(exportCts)) return;
            StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_SaveCancelled", "Save cancelled.");
        }
        catch (Exception ex)
        {
            if (!OwnsExport(exportCts)) return;
            if (ex is ExportConversionException)
            {
                ClearPreviewImage();
                ConversionNotice = ex.Message;
                ApplyPreviewFailure(ex.Message);
                return;
            }
            _logger.LogError(ex, "Failed during chart image save.");
            var errorFormat = LocalizeOrDefault("Dialog_ExportChartImage_SaveErrorFormat", "Error: {0}");
            StatusMessage = string.Format(CultureInfo.CurrentCulture, errorFormat, ex.Message);
        }
        finally
        {
            EndExportProgress(exportCts);
        }
    }

    private static bool IsValidFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (fileName.Contains('/') || fileName.Contains('\\')) return false;
        if (fileName == "." || fileName == "..") return false;
        if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return true;
    }

    private async Task SaveAllActiveIndicatorsAsync()
    {
        if (string.IsNullOrWhiteSpace(SaveDirectory))
        {
            StatusMessage = LocalizeOrDefault(
                "Dialog_ExportChartImage_InvalidDestination",
                "Please select a valid destination folder and file name.");
            return;
        }

        var activeIndicators = ResolveActiveIndicatorSettings();
        if (activeIndicators.Count == 0 || _indicatorExportService == null)
        {
            StatusMessage = LocalizeOrDefault(
                "Dialog_ExportChartImage_NoActiveIndicators",
                "No active indicators are available to export.");
            return;
        }

        var exportState = ResetExportCts();
        if (exportState == null) return;
        var (exportCts, ct) = exportState.Value;

        try
        {
            BeginExportProgress();

            var options = BuildExportOptions();
            var metadata = BuildMetadata();

            if (TryRefuseTransparentJpegSave()) return;
            var batchResult = await _indicatorExportService.ExportIndicatorsToDirectoryAsync(
                _snapshot,
                _layout,
                _transform,
                activeIndicators,
                SaveDirectory,
                options,
                _themeManager,
                _renderConfig,
                _chartType,
                metadata,
                ct);

            if (IsDisposed || ct.IsCancellationRequested) return;

            if (batchResult.SucceededCount > 0)
            {
                await PersistExportSettingsBestEffortAsync();
                if (IsDisposed || ct.IsCancellationRequested) return;
                RequestClose?.Invoke(true);
            }
            else
            {
                StatusMessage = LocalizeOrDefault(
                    "Dialog_ExportChartImage_IndicatorExportNoOutput",
                    "No indicator images could be exported (no renderable values in the visible range).");
            }
        }
        catch (OperationCanceledException)
        {
            if (!OwnsExport(exportCts)) return;
            StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_SaveCancelled", "Save cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed during batch indicator image export.");
            if (!OwnsExport(exportCts)) return;
            var errorFormat = LocalizeOrDefault("Dialog_ExportChartImage_SaveErrorFormat", "Error: {0}");
            StatusMessage = string.Format(CultureInfo.CurrentCulture, errorFormat, ex.Message);
        }
        finally
        {
            EndExportProgress(exportCts);
        }
    }

    private bool OwnsExport(CancellationTokenSource source) =>
        ReferenceEquals(Volatile.Read(ref _exportCts), source);

    private void EndExportProgress(CancellationTokenSource completed)
    {
        if (!ReleaseExportCts(completed)) return;

        _typedSaveActive = false;
        if (_showingExportProgress)
            StatusMessage = string.Empty;
        IsExporting = false;
        if (_savingSelection)
        {
            _savingSelection = false;
            OnPropertyChanged(nameof(CanSelectChartType));
            OnPropertyChanged(nameof(CanToggleCurrentChartType));
        }
    }

    private (CancellationTokenSource Cts, CancellationToken Token)? ResetExportCts()
    {
        if (IsDisposed) return null;
        var newCts = new CancellationTokenSource();
        var token = newCts.Token;
        var previous = Interlocked.Exchange(ref _exportCts, newCts);
        previous?.Cancel();
        previous?.Dispose();

        if (IsDisposed)
        {
            var leaked = Interlocked.Exchange(ref _exportCts, null);
            leaked?.Cancel();
            leaked?.Dispose();
            return null;
        }

        return (newCts, token);
    }

    private bool ReleaseExportCts(CancellationTokenSource completed)
    {
        if (Interlocked.CompareExchange(ref _exportCts, null, completed) == completed)
        {
            completed.Dispose();
            return true;
        }

        return false;
    }

    private async Task PersistExportSettingsBestEffortAsync()
    {
        if (_chartSettingsManager == null || !DataStorageGuard.IsWritable(_dataStorageState))
        {
            return;
        }

        try
        {
            await (_chartSettingsManager.EnsureLoadedAsync() ?? Task.CompletedTask);
            var current = _chartSettingsManager.Current;
            var updated = current with
            {
                ExportImageDirectory = SaveDirectory,
                ExportImageFormat = SelectedFormat,
                ExportImageSizeMode = SelectedSizeMode,
                ExportImageCustomWidth = SelectedSizeMode == ChartExportSizeMode.Custom ? CustomWidth : current.ExportImageCustomWidth,
                ExportImageCustomHeight = SelectedSizeMode == ChartExportSizeMode.Custom ? CustomHeight : current.ExportImageCustomHeight,
                ExportImageLockAspectRatio = CustomSizingMode == ChartExportCustomSizingMode.WindowAspectRatio,
                ExportImageCustomSizingMode = CustomSizingMode,
                ExportImageRatioBaseAxis = SelectedRatioBaseAxis,
                ExportImageAspectRatioPercent = CustomAspectRatioPercent,
                ExportImageQuality = Quality,
                ExportImageThemeName = SelectedTheme?.Name,
                ExportImageIncludeVisualHeader = IncludeVisualHeader,
                ExportImageIncludeSymbol = IncludeSymbol,
                ExportImageIncludeCompanyName = IncludeCompanyName,
                ExportImageIncludeTimeframe = IncludeTimeframe,
                ExportImageIncludeDateRange = IncludeDateRange,
                ExportImageIncludeIndicators = IncludeIndicators,
                ExportImageIncludeBrand = IncludeBrand,
                ExportImageEmbedFileMetadata = EmbedFileMetadata,
                ExportImageIncludeCrosshair = IncludeCrosshair,
                ExportExtension = (ExportExtension ?? current.ExportExtension ?? new ChartExportExtensionSettings()) with
                {
                    UseTransparentBackground = _hasEditedTransparentOrTarget ? UseTransparentBackground : (ExportExtension?.UseTransparentBackground ?? UseTransparentBackground),
                    TargetMode = _hasEditedTransparentOrTarget ? SelectedTargetMode : (ExportExtension?.TargetMode ?? SelectedTargetMode)
                }
            };
            await _chartSettingsManager.UpdateAsync(updated);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist chart export preferences; image export still succeeded.");
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (BatchExport.IsRunning)
        {
            BatchExport.CancelBatch();
            return;
        }

        if (ExportUsingCurrentChartType || _typedSaveActive) InvalidateTypedInvocation();
        RequestClose?.Invoke(false);
    }

    private ChartImageExportOptions BuildExportOptions()
    {
        var (w, h, scale) = CalculateOutputDimensions();

        return new ChartImageExportOptions
        {
            Format = SelectedFormat,
            Scale = scale,
            SizeMode = SelectedSizeMode,
            Quality = Quality,
            ThemeMode = SelectedTheme?.Mode == AppThemeMode.Light ? ChartImageExportThemeMode.Light : ChartImageExportThemeMode.Dark,
            OverrideThemeColors = SelectedTheme?.Colors,
            IncludeVisualHeader = IncludeVisualHeader,
            IncludeSymbol = IncludeSymbol,
            IncludeCompanyName = IncludeCompanyName,
            IncludeTimeframe = IncludeTimeframe,
            IncludeDateRange = IncludeDateRange,
            IncludeIndicators = IncludeIndicators,
            IncludeBrand = IncludeBrand,
            EmbedFileMetadata = CanEmbedFileMetadata && EmbedFileMetadata,
            IncludeCrosshair = IncludeCrosshair,
            CustomWidth = SelectedSizeMode == ChartExportSizeMode.Custom ? w : null,
            CustomHeight = SelectedSizeMode == ChartExportSizeMode.Custom ? h : null,
            CrosshairAnchor = IncludeCrosshair ? _initialCrosshairAnchor : null,
            UseTransparentBackground = CanUseTransparentBackground && UseTransparentBackground,
            TargetMode = SelectedTargetMode,
            TargetIndicatorId = SelectedTargetMode == ChartExportTargetMode.SelectedIndicator ? SelectedIndicator?.Id : null,
            IndicatorYAxisScaleMode = _savedIndicatorYAxisScaleMode
        };
    }

    private ChartImageMetadata BuildMetadata()
    {
        DateTime? startDate = _snapshot.Candles.Count > 0 ? _snapshot.Candles[0].Timestamp : null;
        DateTime? endDate = _snapshot.Candles.Count > 0 ? _snapshot.Candles[^1].Timestamp : null;

        var indicatorNames = _snapshot.IndicatorSettings?
            .Where(s => s.IsEnabled)
            .Select(s => !string.IsNullOrEmpty(s.DisplayName) ? s.DisplayName : (s.TypeEnum?.ToString() ?? "Indicator"))
            .ToList();

        var indSummary = indicatorNames != null && indicatorNames.Count > 0
            ? string.Join(", ", indicatorNames)
            : string.Empty;

        return new ChartImageMetadata
        {
            Symbol = ChartImageMetadataFormatter.TrimOrEmpty(Symbol),
            CompanyName = ChartImageMetadataFormatter.TrimOrEmpty(CompanyName),
            Timeframe = ChartImageMetadataFormatter.TrimOrEmpty(Timeframe),
            StartDate = startDate,
            EndDate = endDate,
            IndicatorsSummary = indSummary,
            GeneratedAt = DateTime.Now
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        UnwatchTypedSource();
        var cts = Interlocked.Exchange(ref _previewCts, null);
        cts?.Cancel();
        cts?.Dispose();
        var exportCts = Interlocked.Exchange(ref _exportCts, null);
        exportCts?.Cancel();
        exportCts?.Dispose();
        PreviewImage?.Dispose();
        PreviewImage = null;
        BatchExport.PropertyChanged -= OnBatchExportPropertyChanged;
        Interlocked.Exchange(ref _converted, null)?.Dispose();
        BatchExport.Dispose();
    }
}
