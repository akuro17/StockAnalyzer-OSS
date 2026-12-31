using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Avalonia.Services;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

public enum ChartBatchSizePreset
{
    Fit1200x800 = 0,
    Fit1280x720 = 1,
    Fit1920x1080 = 2,
    Fit1920x1200 = 3,
    Custom = 4,
}

public sealed record ChartBatchSizePresetOption(ChartBatchSizePreset Preset, int Width, int Height, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record ChartBatchConflictPolicyOption(ChartBatchConflictPolicy Policy, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record ChartBatchThemeOption(ChartAppearanceThemeRequest Request, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record ChartBatchGroupOption(Guid Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Child ViewModel for the Batch Export tab inside <see cref="ExportChartImageDialogViewModel"/>.
/// Strictly PNG-only (max 1920x1200), uses Core <see cref="ChartBatchExportService"/>, enforces explicit
/// non-interactive conflict handling, and validates the explicit destination root with zero directory fallback.
/// </summary>
public partial class ChartBatchExportViewModel : ViewModelBase, IDisposable
{
    private static readonly char[] SymbolSeparators = new[] { ',', ';', '\r', '\n', '\t', ' ' };

    private readonly IReadOnlyStockAnalyzerGateway? _gateway;
    private readonly ITickerGroupResolver? _groupResolver;
    private readonly IResourceBudgetCoordinator? _resourceBudget;
    private readonly IReadOnlyChartAppearanceSource? _appearanceSource;
    private readonly IReadOnlyWorkspaceSource? _workspaceSource;
    private readonly IDialogService? _dialogService;
    private readonly MarketDataSettings? _marketDataSettings;
    private readonly IReadOnlyList<string> _extraForbiddenRoots;
    private readonly Func<IChartExportWriteGateway, ChartBatchExportService>? _serviceFactory;
    private readonly Func<string, IChartExportWriteGateway> _writeGatewayFactory;
    private readonly IDispatcherService? _dispatcherService;

    // Read the manager's current immutable settings reference once per explicit comparison request.
    internal Func<IReadOnlyList<ComparisonSeriesSettingItem>?>? CurrentComparisonStyles { get; set; }

    private IReadOnlyList<string> _exceptionRows = Array.Empty<string>();
    public IReadOnlyList<string> ExceptionRows
    {
        get => _exceptionRows;
        private set { if (SetProperty(ref _exceptionRows, value)) OnPropertyChanged(nameof(HasExceptionRows)); }
    }
    public bool HasExceptionRows => ExceptionRows.Count > 0;

    internal void PublishExceptionRows(IReadOnlyList<ChartExportExceptionTarget>? targets)
    {
        string failure = LocalizeOrDefault("Dialog_ExportChartImage_Batch_FailedRow", "Failed");
        string pending = LocalizeOrDefault("Dialog_ExportChartImage_Batch_UnprocessedRow", "Unprocessed");
        string format = LocalizeOrDefault("Dialog_ExportChartImage_Batch_ExceptionRowFormat", "{0}: {1} ({2}, {3}; unit {4}, target {5}) {6}");
        ExceptionRows = (targets ?? Array.Empty<ChartExportExceptionTarget>()).Select(row =>
            string.Format(CultureInfo.CurrentCulture, format, row.Status == ChartExportExceptionTarget.Unprocessed ? pending : failure,
                row.RelativeKey, row.Symbol, row.TimeFrame, row.UnitIndex, row.TargetOrdinal, row.ReasonCode)).ToArray();
    }

    private CancellationTokenSource? _batchCts;
    private Task? _activeBatchTask;
    private int _disposed;

    public ObservableCollection<ChartBatchSizePresetOption> AvailableSizePresets { get; } = new();
    public ObservableCollection<ChartBatchConflictPolicyOption> AvailableConflictPolicies { get; } = new();
    public ObservableCollection<ChartBatchThemeOption> AvailableThemes { get; } = new();
    public ObservableCollection<ChartNormalizationMode> AvailableComparisonNormModes { get; } = new()
    {
        ChartNormalizationMode.Index100,
        ChartNormalizationMode.PercentChange,
    };
    public ObservableCollection<ChartBatchGroupOption> AvailableGroups { get; } = new();

    [ObservableProperty]
    private string _saveDirectory = string.Empty;

    [ObservableProperty]
    private string _symbolsInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSymbolsTarget))]
    private bool _useGroupTarget;

    [ObservableProperty]
    private ChartBatchGroupOption? _selectedGroup;

    public IReadOnlyList<ExportChartTypeOption> BatchChartTypes { get; } =
        ExportChartTypeOption.Create(Enum.GetValues<ChartType>(), includeDefault: true);
    public IReadOnlyList<ExportChartTypeOption> PrimaryChartTypes { get; } =
        ExportChartTypeOption.Create(Enum.GetValues<ChartType>().Where(ChartViewModel.IsSupportedSameAxisChartType));
    private ExportChartTypeOption? _batchSelection;
    private ExportChartTypeOption? _primarySelection;
    private bool _useComparisonMode;

    public bool UseComparisonMode
    {
        get => _useComparisonMode;
        set
        {
            if (!CanInteractWhenIdle() || !SetProperty(ref _useComparisonMode, value)) return;
            NotifyVolumeAvailability();
        }
    }

    // Separate selections keep the two-way bindings stable when the comparison mode changes.
    public ExportChartTypeOption? BatchChartType
    {
        get => _batchSelection;
        set
        {
            if (!CanInteractWhenIdle()) return;
            var selected = BatchChartTypes.FirstOrDefault(option => ReferenceEquals(option, value));
            if (SetProperty(ref _batchSelection, selected)) NotifyVolumeAvailability();
        }
    }

    public ExportChartTypeOption? PrimaryChartType
    {
        get => _primarySelection;
        set
        {
            if (!CanInteractWhenIdle()) return;
            SetProperty(ref _primarySelection, PrimaryChartTypes.FirstOrDefault(option => ReferenceEquals(option, value)));
        }
    }

    public bool IsVolumeUnavailable => !UseComparisonMode && _batchSelection?.Value is { } type &&
        !ChartTypeRenderContract.AllowsVolume(type);
    public bool CanSelectVolume => !IsRunning && !IsVolumeUnavailable;

    private void NotifyVolumeAvailability()
    {
        OnPropertyChanged(nameof(IsVolumeUnavailable));
        OnPropertyChanged(nameof(CanSelectVolume));
        OnPropertyChanged(nameof(IncludeVolume));
    }

    [ObservableProperty]
    private ChartNormalizationMode _selectedComparisonNormMode = ChartNormalizationMode.Index100;

    [ObservableProperty]
    private bool _includeD1 = true;

    [ObservableProperty]
    private bool _includeW1;

    [ObservableProperty]
    private bool _includeMN1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomSize))]
    [NotifyPropertyChangedFor(nameof(EffectiveWidth))]
    [NotifyPropertyChangedFor(nameof(EffectiveHeight))]
    private ChartBatchSizePresetOption? _selectedSizePreset;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveWidth))]
    private int _customWidth = ChartBatchExportLimits.DefaultWidth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveHeight))]
    private int _customHeight = ChartBatchExportLimits.DefaultHeight;

    [ObservableProperty]
    private int _barCount = ChartBatchExportLimits.DefaultBarCount;

    [ObservableProperty]
    private bool _includeHeader = true;

    private bool _includeVolume = true;
    public bool IncludeVolume
    {
        get => !IsVolumeUnavailable && _includeVolume;
        set
        {
            if (CanSelectVolume) SetProperty(ref _includeVolume, value);
        }
    }

    [ObservableProperty]
    private bool _allowUnregistered;

    [ObservableProperty]
    private ChartBatchThemeOption? _selectedTheme;

    [ObservableProperty]
    private ChartBatchConflictPolicyOption? _selectedConflictPolicy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleGroupTarget))]
    [NotifyPropertyChangedFor(nameof(CanSelectVolume))]
    [NotifyCanExecuteChangedFor(nameof(StartBatchCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelBatchCommand))]
    [NotifyCanExecuteChangedFor(nameof(BrowseFolderCommand))]
    private bool _isRunning;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _validationMessage = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private int _totalUnits;

    [ObservableProperty]
    private int _completedUnits;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private int _requestedCount;

    [ObservableProperty]
    private int _succeededCount;

    [ObservableProperty]
    private int _skippedCount;

    [ObservableProperty]
    private int _failedCount;

    [ObservableProperty]
    private int _cancelledCount;

    [ObservableProperty]
    private ChartBatchExportResult? _lastResult;

    public bool IsSymbolsTarget => !UseGroupTarget;
    public bool IsCustomSize => SelectedSizePreset?.Preset == ChartBatchSizePreset.Custom;
    public int EffectiveWidth => IsCustomSize ? CustomWidth : (SelectedSizePreset?.Width ?? ChartBatchExportLimits.DefaultWidth);
    public int EffectiveHeight => IsCustomSize ? CustomHeight : (SelectedSizePreset?.Height ?? ChartBatchExportLimits.DefaultHeight);
    public int MaxBatchWidth => ChartBatchExportLimits.HardMaxWidth;
    public int MaxBatchHeight => ChartBatchExportLimits.HardMaxHeight;
    public int MinBatchWidth => ChartBatchExportLimits.MinCompactWidth;
    public int MinBatchHeight => ChartBatchExportLimits.MinCompactHeight;
    public int MaxBarCount => ChartBatchExportLimits.GuiDefaults.EffectiveMaxChartImageBars;
    public bool HasGroups => AvailableGroups.Count > 0;
    public bool CanToggleGroupTarget => HasGroups && !IsRunning;
    public string BarCountLabel => string.Format(
        CultureInfo.CurrentCulture,
        LocalizeOrDefault("Dialog_ExportChartImage_Batch_BarCountFormat", "Bars to Draw (1–{0})"),
        MaxBarCount);

    public ChartBatchExportViewModel(
        IReadOnlyStockAnalyzerGateway? gateway = null,
        ITickerGroupResolver? groupResolver = null,
        IResourceBudgetCoordinator? resourceBudget = null,
        IReadOnlyChartAppearanceSource? appearanceSource = null,
        IReadOnlyWorkspaceSource? workspaceSource = null,
        IDialogService? dialogService = null,
        MarketDataSettings? marketDataSettings = null,
        Func<IChartExportWriteGateway, ChartBatchExportService>? serviceFactory = null,
        Func<string, IChartExportWriteGateway>? writeGatewayFactory = null,
        IReadOnlyList<string>? extraForbiddenRoots = null,
        string? initialSymbol = null,
        string? initialSaveDirectory = null,
        IDispatcherService? dispatcherService = null)
    {
        _batchSelection = BatchChartTypes[0];
        _primarySelection = PrimaryChartTypes.Single(t => t.Value == ChartType.Candlestick);
        _gateway = gateway;
        _groupResolver = groupResolver;
        _resourceBudget = resourceBudget;
        _appearanceSource = appearanceSource;
        _workspaceSource = workspaceSource;
        _dialogService = dialogService;
        _marketDataSettings = marketDataSettings;
        _serviceFactory = serviceFactory;
        _writeGatewayFactory = writeGatewayFactory ?? (static dir => new FileChartExportWriteGateway(dir));
        _extraForbiddenRoots = extraForbiddenRoots ?? Array.Empty<string>();
        _dispatcherService = dispatcherService;

        if (!string.IsNullOrWhiteSpace(initialSymbol))
        {
            _symbolsInput = initialSymbol.Trim();
        }

        if (!string.IsNullOrWhiteSpace(initialSaveDirectory))
        {
            _saveDirectory = initialSaveDirectory.Trim();
        }

        InitializeOptions();
    }

    private void InitializeOptions()
    {
        AvailableSizePresets.Add(new ChartBatchSizePresetOption(
            ChartBatchSizePreset.Fit1200x800,
            ChartBatchExportLimits.DefaultWidth,
            ChartBatchExportLimits.DefaultHeight,
            string.Format(
                CultureInfo.CurrentCulture,
                LocalizeOrDefault("Dialog_ExportChartImage_Batch_SizeDefaultFormat", "{0} × {1} (Default PNG)"),
                ChartBatchExportLimits.DefaultWidth,
                ChartBatchExportLimits.DefaultHeight)));
        AvailableSizePresets.Add(new ChartBatchSizePresetOption(
            ChartBatchSizePreset.Fit1280x720,
            ChartBatchExportLimits.PresetHdWidth,
            ChartBatchExportLimits.PresetHdHeight,
            string.Format(
                CultureInfo.CurrentCulture,
                LocalizeOrDefault("Dialog_ExportChartImage_Batch_SizeHdFormat", "{0} × {1} (HD PNG)"),
                ChartBatchExportLimits.PresetHdWidth,
                ChartBatchExportLimits.PresetHdHeight)));
        AvailableSizePresets.Add(new ChartBatchSizePresetOption(
            ChartBatchSizePreset.Fit1920x1080,
            ChartBatchExportLimits.PresetFullHdWidth,
            ChartBatchExportLimits.PresetFullHdHeight,
            string.Format(
                CultureInfo.CurrentCulture,
                LocalizeOrDefault("Dialog_ExportChartImage_Batch_SizeFhdFormat", "{0} × {1} (Full HD PNG)"),
                ChartBatchExportLimits.PresetFullHdWidth,
                ChartBatchExportLimits.PresetFullHdHeight)));
        AvailableSizePresets.Add(new ChartBatchSizePresetOption(
            ChartBatchSizePreset.Fit1920x1200,
            ChartBatchExportLimits.HardMaxWidth,
            ChartBatchExportLimits.HardMaxHeight,
            string.Format(
                CultureInfo.CurrentCulture,
                LocalizeOrDefault("Dialog_ExportChartImage_Batch_SizeMaxFormat", "{0} × {1} (Max Batch PNG)"),
                ChartBatchExportLimits.HardMaxWidth,
                ChartBatchExportLimits.HardMaxHeight)));
        AvailableSizePresets.Add(new ChartBatchSizePresetOption(
            ChartBatchSizePreset.Custom,
            ChartBatchExportLimits.DefaultWidth,
            ChartBatchExportLimits.DefaultHeight,
            string.Format(
                CultureInfo.CurrentCulture,
                LocalizeOrDefault("Dialog_ExportChartImage_Batch_SizeCustomFormat", "Custom (≤ {0} × {1})"),
                ChartBatchExportLimits.HardMaxWidth,
                ChartBatchExportLimits.HardMaxHeight)));
        SelectedSizePreset = AvailableSizePresets[0];

        AvailableConflictPolicies.Add(new ChartBatchConflictPolicyOption(
            ChartBatchConflictPolicy.SkipExisting,
            LocalizeOrDefault("Dialog_ExportChartImage_Batch_PolicySkipExisting", "Skip existing files")));
        AvailableConflictPolicies.Add(new ChartBatchConflictPolicyOption(
            ChartBatchConflictPolicy.SkipUnchangedMerge,
            LocalizeOrDefault("Dialog_ExportChartImage_Batch_PolicySkipUnchanged", "Skip unchanged (merge manifest)")));
        AvailableConflictPolicies.Add(new ChartBatchConflictPolicyOption(
            ChartBatchConflictPolicy.Overwrite,
            LocalizeOrDefault("Dialog_ExportChartImage_Batch_PolicyOverwrite", "Overwrite all files")));
        SelectedConflictPolicy = AvailableConflictPolicies[0];

        AvailableThemes.Add(new ChartBatchThemeOption(
            ChartAppearanceThemeRequest.Current,
            LocalizeOrDefault("Dialog_ExportChartImage_Batch_ThemeCurrent", "Current Theme")));
        AvailableThemes.Add(new ChartBatchThemeOption(
            ChartAppearanceThemeRequest.Dark,
            LocalizeOrDefault("Dialog_ExportChartImage_Batch_ThemeDark", "Dark")));
        AvailableThemes.Add(new ChartBatchThemeOption(
            ChartAppearanceThemeRequest.Light,
            LocalizeOrDefault("Dialog_ExportChartImage_Batch_ThemeLight", "Light")));
        SelectedTheme = AvailableThemes[0];
    }

    public async Task LoadGroupsAsync(CancellationToken cancellationToken = default)
    {
        if (_workspaceSource is null)
        {
            return;
        }

        try
        {
            var settings = await _workspaceSource.LoadAsync(cancellationToken).ConfigureAwait(false);
            var tree = TickerGroupTree.Build(settings, Array.Empty<string>(), TickerGroupTree.DefaultMaxDepth);
            var groups = tree.Nodes
                .Where(n => n.Kind is TickerGroupKind.AllTickers or TickerGroupKind.Watchlist or TickerGroupKind.Portfolio or TickerGroupKind.Filter)
                .Select(n => new ChartBatchGroupOption(n.Id, string.IsNullOrWhiteSpace(n.Name) ? n.Id.ToString("D") : n.Name))
                .ToList();

            if (_dispatcherService is not null)
            {
                _dispatcherService.Post(() => ApplyLoadedGroups(groups));
            }
            else
            {
                ApplyLoadedGroups(groups);
            }
        }
        catch
        {
            // Group loading is best-effort; symbols mode remains usable.
        }
    }

    private void ApplyLoadedGroups(List<ChartBatchGroupOption> groups)
    {
        AvailableGroups.Clear();
        foreach (var g in groups)
        {
            AvailableGroups.Add(g);
        }

        SelectedGroup = AvailableGroups.FirstOrDefault();
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(CanToggleGroupTarget));
    }

    private bool CanInteractWhenIdle() => !IsRunning && Volatile.Read(ref _disposed) == 0;

    [RelayCommand(CanExecute = nameof(CanInteractWhenIdle))]
    private async Task BrowseFolderAsync()
    {
        if (_dialogService is null)
        {
            return;
        }

        try
        {
            string? picked = await _dialogService.ShowOpenFolderDialogAsync(
                LocalizeOrDefault("Dialog_ExportChartImage_BrowseTitle", "Select Save Folder"),
                string.IsNullOrWhiteSpace(SaveDirectory) ? null : SaveDirectory);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                SaveDirectory = picked.Trim();
                HasError = false;
                ValidationMessage = string.Empty;
            }
        }
        catch
        {
            // Ignore dialog cancellation.
        }
    }

    [RelayCommand(CanExecute = nameof(CanInteractWhenIdle))]
    public async Task StartBatchAsync()
    {
        if (IsRunning || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        HasError = false;
        ValidationMessage = string.Empty;
        StatusMessage = string.Empty;
        LastResult = null;
        ExceptionRows = Array.Empty<string>();
        RequestedCount = 0;
        SucceededCount = 0;
        SkippedCount = 0;
        FailedCount = 0;
        CancelledCount = 0;
        CompletedUnits = 0;
        TotalUnits = 0;
        ProgressPercent = 0;

        if ((UseComparisonMode ? PrimaryChartType : BatchChartType) is not { } selection)
        {
            SetValidationFailure(ExportChartTypeOption.InvalidMessage);
            return;
        }

        // 1. Strict explicit destination root validation BEFORE any work starts (zero fallback).
        if (string.IsNullOrWhiteSpace(SaveDirectory))
        {
            SetValidationFailure(LocalizeOrDefault(
                "Dialog_ExportChartImage_Batch_ErrorEmptyDirectory",
                "Specify a destination folder before starting batch export."));
            return;
        }

        string validatedRoot;
        try
        {
            validatedRoot = ChartExportPathValidator.ValidateExplicitExportRoot(SaveDirectory, BuildForbiddenRoots());
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            SetValidationFailure(ex.Message);
            return;
        }

        // 2. Validate PNG dimensions (<= 1920x1200) and barCount.
        int width = EffectiveWidth;
        int height = EffectiveHeight;
        if (width < MinBatchWidth || width > MaxBatchWidth || height < MinBatchHeight || height > MaxBatchHeight)
        {
            SetValidationFailure(string.Format(
                CultureInfo.CurrentCulture,
                LocalizeOrDefault("Dialog_ExportChartImage_Batch_ErrorDimensions", "Batch PNG dimensions must be between {0}x{1} and {2}x{3}."),
                MinBatchWidth, MinBatchHeight, MaxBatchWidth, MaxBatchHeight));
            return;
        }

        int maxBars = ChartBatchExportLimits.GuiDefaults.EffectiveMaxChartImageBars;
        if (BarCount < 1 || BarCount > maxBars)
        {
            SetValidationFailure(string.Format(
                CultureInfo.CurrentCulture,
                LocalizeOrDefault("Dialog_ExportChartImage_Batch_ErrorBarCount", "Bar count must be between 1 and {0}."),
                maxBars));
            return;
        }

        // 3. Validate timeframes and targets.
        var timeFrames = new List<TimeFrame>(3);
        if (IncludeD1) timeFrames.Add(TimeFrame.D1);
        if (IncludeW1) timeFrames.Add(TimeFrame.W1);
        if (IncludeMN1) timeFrames.Add(TimeFrame.MN1);
        if (timeFrames.Count == 0)
        {
            SetValidationFailure(LocalizeOrDefault(
                "Dialog_ExportChartImage_Batch_ErrorNoTimeFrame",
                "Select at least one timeframe (D1, W1, or MN1)."));
            return;
        }

        IReadOnlyList<string>? symbols = null;
        Guid? groupId = null;
        IReadOnlyList<ChartBatchComparisonSeriesItem>? comparisonSeries = null;

        if (UseGroupTarget)
        {
            if (UseComparisonMode)
            {
                SetValidationFailure(LocalizeOrDefault(
                    "Dialog_ExportChartImage_Batch_ErrorComparisonGroup",
                    "Same-axis comparison mode requires explicit symbols rather than a group."));
                return;
            }

            if (SelectedGroup is null)
            {
                SetValidationFailure(LocalizeOrDefault(
                    "Dialog_ExportChartImage_Batch_ErrorNoGroup",
                    "Select a ticker group."));
                return;
            }

            groupId = SelectedGroup.Id;
        }
        else
        {
            symbols = ParseSymbols(SymbolsInput);
            if (symbols.Count == 0)
            {
                SetValidationFailure(LocalizeOrDefault(
                    "Dialog_ExportChartImage_Batch_ErrorNoSymbols",
                    "Enter at least one ticker symbol."));
                return;
            }

            if (UseComparisonMode)
            {
                if (SelectedConflictPolicy?.Policy == ChartBatchConflictPolicy.SkipUnchangedMerge)
                {
                    SetValidationFailure(LocalizeOrDefault(
                        "Dialog_ExportChartImage_Batch_ErrorComparisonSkipUnchanged",
                        "Comparison mode supports 'Skip existing' or 'Overwrite', not 'Skip unchanged'."));
                    return;
                }

                var styles = CurrentComparisonStyles?.Invoke();
                comparisonSeries = symbols.Select((symbol, idx) =>
                {
                    string key = SymbolHelper.NormalizeSymbol(symbol);
                    var saved = styles?.FirstOrDefault(m => string.Equals(SymbolHelper.NormalizeSymbol(m.Symbol), key, StringComparison.OrdinalIgnoreCase));
                    return new ChartBatchComparisonSeriesItem(symbol, idx == 0 ? selection.Value!.Value : ChartType.Line,
                        saved?.Color, saved?.Visible ?? true);
                }).ToArray();
                symbols = null;
            }
        }

        if (_serviceFactory is null && (_gateway is null || _resourceBudget is null || _appearanceSource is null))
        {
            SetValidationFailure(LocalizeOrDefault(
                "Dialog_ExportChartImage_Batch_ErrorServiceUnavailable",
                "Batch export service is unavailable."));
            return;
        }

        ChartBatchConflictPolicy policy = SelectedConflictPolicy?.Policy ?? ChartBatchConflictPolicy.SkipExisting;
        ChartExportManifestMode manifestMode = policy == ChartBatchConflictPolicy.SkipUnchangedMerge
            ? ChartExportManifestMode.Merge
            : ChartExportManifestMode.Unique;

        ChartBatchExtensionOptions ext = UseComparisonMode
            ? new ChartBatchExtensionOptions(
                Normalization: SelectedComparisonNormMode,
                ExplicitNormalization: true)
            : new ChartBatchExtensionOptions(ChartType: selection.Value);

        var request = new ChartBatchExportRequest
        {
            Symbols = symbols,
            GroupId = groupId,
            ComparisonSeries = comparisonSeries,
            TimeFrames = timeFrames,
            BarCount = BarCount,
            LookbackBars = BarCount,
            Width = width,
            Height = height,
            IsUserSettings = true,
            ThemeRequest = SelectedTheme?.Request ?? ChartAppearanceThemeRequest.Current,
            IncludeHeader = IncludeHeader,
            IncludeVolume = IncludeVolume,
            AllowUnregistered = AllowUnregistered,
            ConflictPolicy = policy,
            ManifestMode = manifestMode,
            EnforceBatchLimits = false,
            ExtensionOptions = ext,
            Limits = ChartBatchExportLimits.GuiDefaults,
        };

        var cts = new CancellationTokenSource();
        CancellationTokenSource? prev = Interlocked.Exchange(ref _batchCts, cts);
        prev?.Dispose();

        IsRunning = true;
        StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_Batch_Running", "Exporting PNG batch...");

        Task runTask = ExecuteBatchRunAsync(validatedRoot, request, cts);
        _activeBatchTask = runTask;
        try
        {
            await runTask.ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_activeBatchTask, runTask))
            {
                _activeBatchTask = null;
            }
        }
    }

    private async Task ExecuteBatchRunAsync(string validatedRoot, ChartBatchExportRequest request, CancellationTokenSource cts)
    {
        try
        {
            IChartExportWriteGateway writeGateway = _writeGatewayFactory(validatedRoot);
            ChartBatchExportService service = _serviceFactory is not null
                ? _serviceFactory(writeGateway)
                : new ChartBatchExportService(
                    _gateway!,
                    writeGateway,
                    _resourceBudget!,
                    _appearanceSource!,
                    _groupResolver);

            var progress = new Progress<ChartBatchProgress>(p =>
            {
                TotalUnits = p.TotalUnits;
                CompletedUnits = p.CompletedUnits;
                ProgressPercent = p.TotalUnits > 0 ? Math.Clamp(100.0 * p.CompletedUnits / p.TotalUnits, 0, 100) : 0;
                SucceededCount = p.Succeeded;
                SkippedCount = p.Skipped;
                FailedCount = p.Failed;
                CancelledCount = p.Cancelled;
            });

            ChartBatchExportResult result = await service.ExecuteAsync(request, progress, cts.Token).ConfigureAwait(true);
            LastResult = result;
            PublishExceptionRows(result.ExceptionTargets);
            RequestedCount = result.Requested;
            SucceededCount = result.Succeeded;
            SkippedCount = result.Skipped;
            FailedCount = result.Failed;
            CancelledCount = result.Cancelled;
            ProgressPercent = 100;

            if (result.Aborted)
            {
                StatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    LocalizeOrDefault("Dialog_ExportChartImage_Batch_AbortedFormat", "Batch cancelled/aborted: {0} succeeded, {1} skipped, {2} failed, {3} cancelled."),
                    result.Succeeded, result.Skipped, result.Failed, result.Cancelled);
            }
            else
            {
                StatusMessage = string.Format(
                    CultureInfo.CurrentCulture,
                    LocalizeOrDefault("Dialog_ExportChartImage_Batch_CompletedFormat", "Completed: {0} succeeded, {1} skipped, {2} failed (total {3})."),
                    result.Succeeded, result.Skipped, result.Failed, result.Requested);
            }

            if (result.Failed > 0 && result.Failures.Count > 0)
            {
                ValidationMessage = $"{result.Failures[0].Symbol} ({result.Failures[0].TimeFrame}): {result.Failures[0].Message}";
                HasError = true;
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = LocalizeOrDefault("Dialog_ExportChartImage_SaveCancelled", "Save cancelled.");
        }
        catch (ChartBatchExportException ex)
        {
            if (ex.BatchEvidence is { } evidence)
            {
                LastResult = evidence;
                RequestedCount = evidence.Requested;
                SucceededCount = evidence.Succeeded;
                SkippedCount = evidence.Skipped;
                FailedCount = evidence.Failed;
                CancelledCount = evidence.Cancelled;
                PublishExceptionRows(evidence.ExceptionTargets);
            }
            SetValidationFailure(ex.Message);
        }
        catch (Exception ex)
        {
            SetValidationFailure(ex.Message);
        }
        finally
        {
            IsRunning = false;
            if (ReferenceEquals(Interlocked.CompareExchange(ref _batchCts, null, cts), cts))
            {
                cts.Dispose();
            }
        }
    }

    public Task WaitForIdleAsync() => _activeBatchTask ?? Task.CompletedTask;

    private bool CanCancelBatch() => IsRunning;

    [RelayCommand(CanExecute = nameof(CanCancelBatch))]
    public void CancelBatch()
    {
        try
        {
            _batchCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }
    }

    internal IReadOnlyList<string> BuildForbiddenRoots()
    {
        var roots = new List<string>();

        void AddCandidate(string? raw)
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                roots.Add(raw.Trim());
            }
        }

        string dataRoot = PathDiscovery.ResolveDataRootWithoutCreating();
        AddCandidate(dataRoot);
        AddCandidate(AppContext.BaseDirectory);

        if (_marketDataSettings is not null)
        {
            AddPathOrParent(_marketDataSettings.DailyDataPath, isFile: false);
            AddPathOrParent(_marketDataSettings.WeeklyDataPath, isFile: false);
            AddPathOrParent(_marketDataSettings.MonthlyDataPath, isFile: false);
            AddPathOrParent(_marketDataSettings.MetadataPath, isFile: false);
            AddPathOrParent(_marketDataSettings.FundamentalsDataPath, isFile: false);
            AddPathOrParent(_marketDataSettings.TickerListPath, isFile: true);
        }

        foreach (string extra in _extraForbiddenRoots)
        {
            AddCandidate(extra);
        }

        return roots;

        void AddPathOrParent(string? path, bool isFile)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string trimmed = path.Trim();
            string resolved = Path.IsPathRooted(trimmed)
                ? trimmed
                : Path.Combine(Path.GetDirectoryName(dataRoot) ?? AppContext.BaseDirectory, trimmed);
            AddCandidate(isFile ? Path.GetDirectoryName(resolved) : resolved);
        }
    }

    public static IReadOnlyList<string> ParseSymbols(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Array.Empty<string>();
        }

        return raw.Split(SymbolSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void SetValidationFailure(string message)
    {
        HasError = true;
        ValidationMessage = message;
        StatusMessage = message;
    }

    private static string LocalizeOrDefault(string key, string fallback)
        => LocalizationManager.Instance.TryGet(key, out string? value) && !string.IsNullOrEmpty(value) ? value : fallback;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancellationTokenSource? cts = Interlocked.Exchange(ref _batchCts, null);
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        cts?.Dispose();
    }
}
