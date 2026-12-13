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
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;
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
    private readonly IChartRenderer _mainRenderer;
    private readonly IChartRenderConfig _renderConfig;
    private readonly ChartType _chartType;
    private readonly RulerRenderer _rulerRenderer;
    private readonly IThemeManager _themeManager;
    private readonly IChartImageExportService _exportService;
    private readonly LayeredDrawingScene? _layeredScene;
    private readonly ExportCrosshairAnchor? _initialCrosshairAnchor;
    private readonly IChartSettingsManager? _chartSettingsManager;
    private readonly IDataStorageState? _dataStorageState;
    private string? _pendingSavedThemeName;
    private const int PreviewMaxWidth = 480;
    private readonly IDialogService _dialogService;
    private readonly ITemplateService? _templateService;
    private readonly ILogger<ExportChartImageDialogViewModel> _logger;

    private CancellationTokenSource? _previewCts;
    private bool _isDisposed;
    private bool _isUpdatingCustomDimensions;
    private bool _isSyncingSizingMode;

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
    private Bitmap? _previewImage;

    [ObservableProperty]
    private bool _isLoadingPreview;

    [ObservableProperty]
    private bool _isExporting;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _outputDimensionsText = string.Empty;

    public bool IsQualityVisible => SelectedFormat != ImageExportFormat.Png;
    public bool CanEmbedFileMetadata => SelectedFormat != ImageExportFormat.Webp;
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
        IDataStorageState? dataStorageState = null)
    {
        _layeredScene = layeredScene;
        _initialCrosshairAnchor = initialCrosshairAnchor;
        _chartSettingsManager = chartSettingsManager;
        _dataStorageState = dataStorageState;
        _snapshot = snapshot;
        _layout = layout;
        _transform = transform;
        _objectManager = objectManager;
        _mainRenderer = mainRenderer;
        _renderConfig = renderConfig;
        _chartType = chartType;
        _rulerRenderer = rulerRenderer;
        _themeManager = themeManager;
        _exportService = exportService;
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
            _pendingSavedThemeName = saved.ExportImageThemeName;
        }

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

        UpdateDimensions();
    }

    public async Task InitializeAsync()
    {
        if (_isDisposed) return;

        if (_templateService != null)
        {
            try
            {
                var customTemplates = await _templateService.GetAllAsync<ThemeTemplate>(TemplateType.Theme);
                if (_isDisposed) return;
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

        if (_isDisposed) return;

        if (!string.IsNullOrWhiteSpace(_pendingSavedThemeName))
        {
            var matched = AvailableThemes.FirstOrDefault(t => t.Name.Equals(_pendingSavedThemeName, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
            {
                SelectedTheme = matched;
            }
            _pendingSavedThemeName = null;
        }

        UpdateDimensions();
        await RequestPreviewUpdateAsync();
    }

    partial void OnSelectedFormatChanged(ImageExportFormat value)
    {
        OnPropertyChanged(nameof(IsQualityVisible));
        OnPropertyChanged(nameof(CanEmbedFileMetadata));
        OnPropertyChanged(nameof(FilePath));
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnQualityChanged(int value)
    {
        int clamped = Math.Clamp(value, ChartImageExportLimits.MinQuality, ChartImageExportLimits.MaxQuality);
        if (clamped != value)
        {
            Quality = clamped;
        }
    }

    partial void OnSelectedSizeModeChanged(ChartExportSizeMode value)
    {
        OnPropertyChanged(nameof(IsCustomSize));
        UpdateDimensions();
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnCustomWidthChanged(int value)
    {
        if (_isUpdatingCustomDimensions)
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
        if (CustomSizingMode != ChartExportCustomSizingMode.CustomRatio100)
        {
            return;
        }

        RecalculateDerivedDimensionForCustomRatio();
        UpdateDimensions();
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnCustomAspectRatioPercentChanged(decimal value)
    {
        decimal sanitized = ChartExportAspectRatioCalculator.SanitizeRatioPercent(value);
        if (sanitized != value)
        {
            CustomAspectRatioPercent = sanitized;
            return;
        }

        if (CustomSizingMode == ChartExportCustomSizingMode.CustomRatio100)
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
                $"Derived size exceeded {ChartImageExportLimits.MinCustomDimension}–{ChartImageExportLimits.MaxDimensionLimit} px and was clamped to {{0}}×{{1}} px (effective 100:{{2:0.##}}).");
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
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnIncludeVisualHeaderChanged(bool value)
    {
        UpdateDimensions();
        _ = RequestPreviewUpdateAsync();
    }

    partial void OnIncludeSymbolChanged(bool value) => _ = RequestPreviewUpdateAsync();
    partial void OnIncludeCompanyNameChanged(bool value) => _ = RequestPreviewUpdateAsync();
    partial void OnIncludeTimeframeChanged(bool value) => _ = RequestPreviewUpdateAsync();
    partial void OnIncludeDateRangeChanged(bool value) => _ = RequestPreviewUpdateAsync();
    partial void OnIncludeIndicatorsChanged(bool value) => _ = RequestPreviewUpdateAsync();
    partial void OnIncludeBrandChanged(bool value) => _ = RequestPreviewUpdateAsync();

    partial void OnIncludeCrosshairChanged(bool value)
    {
        _ = RequestPreviewUpdateAsync();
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
        OutputDimensionsText = string.Create(CultureInfo.InvariantCulture, $"{pixelWidth} × {pixelHeight} px");
    }

    /// <summary>
    /// Renders preview (<paramref name="previewMaxWidth"/> non-null) or full-size bytes. Uses the layered export
    /// path when a scene was captured and the service supports it; otherwise the legacy path.
    /// </summary>
    private Task<byte[]> RenderExportBytesAsync(ChartImageExportOptions options, ChartImageMetadata metadata, int? previewMaxWidth)
    {
        if (_layeredScene != null && _exportService is ILayeredChartImageExportService layered)
        {
            return previewMaxWidth.HasValue
                ? layered.RenderLayeredChartPreviewAsync(
                    _snapshot, _layout, _transform, options, _themeManager,
                    _objectManager, _mainRenderer, _renderConfig, _chartType, _rulerRenderer, metadata, _layeredScene, previewMaxWidth.Value)
                : layered.RenderLayeredChartImageAsync(
                    _snapshot, _layout, _transform, options, _themeManager,
                    _objectManager, _mainRenderer, _renderConfig, _chartType, _rulerRenderer, metadata, _layeredScene);
        }

        return previewMaxWidth.HasValue
            ? _exportService.RenderChartPreviewAsync(
                _snapshot, _layout, _transform, options, _themeManager,
                _objectManager, _mainRenderer, _renderConfig, _chartType, _rulerRenderer, metadata, previewMaxWidth.Value)
            : _exportService.RenderChartImageAsync(
                _snapshot, _layout, _transform, options, _themeManager,
                _objectManager, _mainRenderer, _renderConfig, _chartType, _rulerRenderer, metadata);
    }

    private async Task RequestPreviewUpdateAsync()
    {
        if (_isDisposed) return;

        var newCts = new CancellationTokenSource();
        var previousCts = Interlocked.Exchange(ref _previewCts, newCts);
        previousCts?.Cancel();
        previousCts?.Dispose();
        var ct = newCts.Token;

        if (_isDisposed)
        {
            var leaked = Interlocked.Exchange(ref _previewCts, null);
            leaked?.Cancel();
            leaked?.Dispose();
            return;
        }

        try
        {
            IsLoadingPreview = true;
            await Task.Delay(50, ct); // Debounce
            if (_isDisposed || ct.IsCancellationRequested) return;

            var options = BuildExportOptions();
            var metadata = BuildMetadata();

            var previewBytes = await RenderExportBytesAsync(options, metadata, PreviewMaxWidth);

            if (_isDisposed || ct.IsCancellationRequested || previewBytes == null || previewBytes.Length == 0) return;

            using var stream = new MemoryStream(previewBytes);
            var newImage = new Bitmap(stream);
            if (_isDisposed || ct.IsCancellationRequested)
            {
                newImage.Dispose();
                return;
            }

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
            _logger.LogError(ex, "Failed to render chart export preview.");
        }
        finally
        {
            if (!_isDisposed && !ct.IsCancellationRequested)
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

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(SaveDirectory) || string.IsNullOrWhiteSpace(FileName))
        {
            StatusMessage = LocalizeOrDefault(
                "Dialog_ExportChartImage_InvalidDestination",
                "Please select a valid destination folder and file name.");
            return;
        }

        var ext = ChartExportFileNameGenerator.GetFileExtension(SelectedFormat);
        var fullPath = Path.Combine(SaveDirectory, $"{FileName}{ext}");

        if (File.Exists(fullPath))
        {
            var title = LocalizeOrDefault("Dialog_Confirm_Title", "Confirmation");
            var template = LocalizeOrDefault(
                "Dialog_ExportChartImage_OverwriteConfirm",
                "A file named '{0}' already exists. Do you want to overwrite it?");
            var message = string.Format(CultureInfo.CurrentCulture, template, Path.GetFileName(fullPath));

            var confirmed = await _dialogService.ShowConfirmationAsync(title, message);
            if (!confirmed)
            {
                StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_SaveCancelled", "Save cancelled.");
                return;
            }
        }

        try
        {
            IsExporting = true;
            StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_Exporting", "Exporting chart image...");

            var options = BuildExportOptions();
            var metadata = BuildMetadata();

            var imageBytes = await RenderExportBytesAsync(options, metadata, null);

            if (imageBytes == null || imageBytes.Length == 0)
            {
                StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_RenderFailed", "Failed to render chart image.");
                return;
            }

            var success = await _exportService.ExportToFileAsync(fullPath, imageBytes);
            if (success)
            {
                await PersistExportSettingsBestEffortAsync();
                RequestClose?.Invoke(true);
            }
            else
            {
                StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_SaveFailed", "Failed to save file to disk.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed during chart image save.");
            var errorFormat = LocalizeOrDefault("Dialog_ExportChartImage_SaveErrorFormat", "Error: {0}");
            StatusMessage = string.Format(CultureInfo.CurrentCulture, errorFormat, ex.Message);
        }
        finally
        {
            IsExporting = false;
        }
    }

    private async Task PersistExportSettingsBestEffortAsync()
    {
        if (_chartSettingsManager == null || !DataStorageGuard.IsWritable(_dataStorageState))
        {
            return;
        }

        try
        {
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
                ExportImageIncludeCrosshair = IncludeCrosshair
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
            CrosshairAnchor = IncludeCrosshair ? _initialCrosshairAnchor : null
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
        if (_isDisposed) return;
        _isDisposed = true;

        var cts = Interlocked.Exchange(ref _previewCts, null);
        cts?.Cancel();
        cts?.Dispose();
        PreviewImage?.Dispose();
        PreviewImage = null;
    }
}
