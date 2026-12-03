using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>
/// Display item pairing a <see cref="PerformanceProfile"/> with its localized presentation label.
/// </summary>
public sealed record PerformanceProfileOption(
    string Id,
    string LocalizedDisplayName,
    bool IsBuiltIn,
    PerformanceProfile Profile)
{
    public override string ToString() => LocalizedDisplayName;
}

/// <summary>
/// Settings page ViewModel for dynamic hardware resource bounds, built-in presets,
/// and non-destructive custom performance profile persistence.
/// </summary>
public sealed partial class PerformanceSettingsViewModel : ViewModelBase,
    ISettingsPageViewModel, ITransactionalSettingsPage, IDisposable
{
    private readonly IPerformanceProfileService _service;
    private readonly IDialogService? _dialogService;
    private bool _initializing;
    private bool _isDisposed;
    private bool _isSaveInProgress;

    public string TitleKey => "Settings_Performance";
    public string IconKey => "SettingsAdvIcon";

    public ObservableCollection<PerformanceProfileOption> AvailableProfiles { get; } = new();

    private PerformanceProfileOption? _selectedProfileOption;
    public PerformanceProfileOption? SelectedProfileOption
    {
        get => _selectedProfileOption;
        set
        {
            if (SetProperty(ref _selectedProfileOption, value) && !_initializing && value is not null)
            {
                LoadProfileIntoDraft(value.Profile);
            }
        }
    }

    private string _customProfileName = string.Empty;
    public string CustomProfileName
    {
        get => _customProfileName;
        set
        {
            if (SetProperty(ref _customProfileName, value) && !_initializing)
            {
                RefreshDerivedState();
            }
        }
    }

    private bool _autoScaleParallelism;
    public bool AutoScaleParallelism
    {
        get => _autoScaleParallelism;
        set
        {
            if (SetProperty(ref _autoScaleParallelism, value) && !_initializing)
            {
                OnPropertyChanged(nameof(IsManualParallelismEnabled));
                RefreshDerivedState();
            }
        }
    }

    private decimal? _maxParallelism;
    public decimal? MaxParallelism
    {
        get => _maxParallelism;
        set { if (SetProperty(ref _maxParallelism, value) && !_initializing) RefreshDerivedState(); }
    }

    private decimal? _reservedCpuCores;
    public decimal? ReservedCpuCores
    {
        get => _reservedCpuCores;
        set { if (SetProperty(ref _reservedCpuCores, value) && !_initializing) RefreshDerivedState(); }
    }

    private decimal? _maxWorkingMemoryMiB;
    public decimal? MaxWorkingMemoryMiB
    {
        get => _maxWorkingMemoryMiB;
        set { if (SetProperty(ref _maxWorkingMemoryMiB, value) && !_initializing) RefreshDerivedState(); }
    }

    private decimal? _maxGpuCacheMiB;
    public decimal? MaxGpuCacheMiB
    {
        get => _maxGpuCacheMiB;
        set { if (SetProperty(ref _maxGpuCacheMiB, value) && !_initializing) RefreshDerivedState(); }
    }

    private bool _expandedDslEnabled;
    public bool ExpandedDslEnabled
    {
        get => _expandedDslEnabled;
        set
        {
            if (SetProperty(ref _expandedDslEnabled, value) && !_initializing)
            {
                OnPropertyChanged(nameof(IsExpandedDslControlsEnabled));
                RefreshDerivedState();
            }
        }
    }

    private decimal? _dslMaxExecutionOps;
    public decimal? DslMaxExecutionOps
    {
        get => _dslMaxExecutionOps;
        set { if (SetProperty(ref _dslMaxExecutionOps, value) && !_initializing) RefreshDerivedState(); }
    }

    private decimal? _dslMaxNestingDepth;
    public decimal? DslMaxNestingDepth
    {
        get => _dslMaxNestingDepth;
        set { if (SetProperty(ref _dslMaxNestingDepth, value) && !_initializing) RefreshDerivedState(); }
    }

    private decimal? _dslMaxArenaElements;
    public decimal? DslMaxArenaElements
    {
        get => _dslMaxArenaElements;
        set { if (SetProperty(ref _dslMaxArenaElements, value) && !_initializing) RefreshDerivedState(); }
    }

    private decimal? _dslMaxArrayLength;
    public decimal? DslMaxArrayLength
    {
        get => _dslMaxArrayLength;
        set { if (SetProperty(ref _dslMaxArrayLength, value) && !_initializing) RefreshDerivedState(); }
    }

    private decimal? _heavyIndicatorSoftWarningPeriod;
    public decimal? HeavyIndicatorSoftWarningPeriod
    {
        get => _heavyIndicatorSoftWarningPeriod;
        set { if (SetProperty(ref _heavyIndicatorSoftWarningPeriod, value) && !_initializing) RefreshDerivedState(); }
    }

    private decimal? _maxIndicatorPeriod;
    public decimal? MaxIndicatorPeriod
    {
        get => _maxIndicatorPeriod;
        set { if (SetProperty(ref _maxIndicatorPeriod, value) && !_initializing) RefreshDerivedState(); }
    }

    private decimal? _asyncOffloadThresholdElements;
    public decimal? AsyncOffloadThresholdElements
    {
        get => _asyncOffloadThresholdElements;
        set { if (SetProperty(ref _asyncOffloadThresholdElements, value) && !_initializing) RefreshDerivedState(); }
    }

    private bool _enableHeavyCalculationProgressAndWarning = true;
    public bool EnableHeavyCalculationProgressAndWarning
    {
        get => _enableHeavyCalculationProgressAndWarning;
        set { if (SetProperty(ref _enableHeavyCalculationProgressAndWarning, value) && !_initializing) RefreshDerivedState(); }
    }

    // Dynamic bounds exposed directly to XAML NumericUpDown Minimum/Maximum bindings
    public decimal WorkingMemoryMinMiB => _service.Bounds.WorkingMemoryBytesBand.HardMin / DynamicResourceBoundsCalculator.Mebibyte;
    public decimal WorkingMemoryMaxMiB => Math.Max(WorkingMemoryMinMiB, _service.Bounds.WorkingMemoryBytesBand.HardMax / DynamicResourceBoundsCalculator.Mebibyte);
    public decimal GpuCacheMinMiB => _service.Bounds.GpuResourceBytesBand.HardMin / DynamicResourceBoundsCalculator.Mebibyte;
    public decimal GpuCacheMaxMiB => Math.Max(GpuCacheMinMiB, _service.Bounds.GpuResourceBytesBand.HardMax / DynamicResourceBoundsCalculator.Mebibyte);
    public decimal ReservedCoresMin => _service.Bounds.ReservedCpuCoresBand.HardMin;
    public decimal ReservedCoresMax => _service.Bounds.ReservedCpuCoresBand.HardMax;
    public decimal ParallelismMin => _service.Bounds.MaxParallelismBand.HardMin;
    public decimal ParallelismMax => _service.Bounds.MaxParallelismBand.HardMax;
    public decimal DslOpsMin => _service.Bounds.DslMaxExecutionOpsBand.HardMin;
    public decimal DslOpsMax => _service.Bounds.DslMaxExecutionOpsBand.HardMax;
    public decimal DslDepthMin => _service.Bounds.DslMaxNestingDepthBand.HardMin;
    public decimal DslDepthMax => _service.Bounds.DslMaxNestingDepthBand.HardMax;
    public decimal DslArenaMin => _service.Bounds.DslMaxArenaElementsBand.HardMin;
    public decimal DslArenaMax => _service.Bounds.DslMaxArenaElementsBand.HardMax;
    public decimal DslArrayLengthMin => _service.Bounds.DslMaxArrayLengthBand.HardMin;
    public decimal DslArrayLengthMax => _service.Bounds.DslMaxArrayLengthBand.HardMax;
    public decimal IndicatorPeriodMin => _service.Bounds.IndicatorPeriodBand.HardMin;
    public decimal IndicatorPeriodMax => _service.Bounds.IndicatorPeriodBand.HardMax;
    public decimal HeavySoftWarnMin => _service.Bounds.HeavySoftWarningPeriodBand.HardMin;
    public decimal HeavySoftWarnMax => _service.Bounds.HeavySoftWarningPeriodBand.HardMax;
    public decimal AsyncOffloadMin => _service.Bounds.AsyncOffloadThresholdBand.HardMin;
    public decimal AsyncOffloadMax => _service.Bounds.AsyncOffloadThresholdBand.HardMax;

    public bool IsManualParallelismEnabled => !AutoScaleParallelism;
    public bool IsExpandedDslControlsEnabled => ExpandedDslEnabled;
    public bool IsSelectedBuiltIn => SelectedProfileOption?.IsBuiltIn ?? true;
    public bool CanDeleteSelectedCustom => !IsSelectedBuiltIn && !_isSaveInProgress;
    public bool CanSaveAsNewCustom => !_isSaveInProgress && !HasHardErrors;
    public bool IsSaveInProgress => _isSaveInProgress;
    public bool RequiresRestartBanner => _service.RequiresRestartForGpuChange;

    private string _statusBadgeText = string.Empty;
    public string StatusBadgeText
    {
        get => _statusBadgeText;
        private set => SetProperty(ref _statusBadgeText, value);
    }

    private string _effectiveParallelismSummary = string.Empty;
    public string EffectiveParallelismSummary
    {
        get => _effectiveParallelismSummary;
        private set => SetProperty(ref _effectiveParallelismSummary, value);
    }

    private string _softWarningsText = string.Empty;
    public string SoftWarningsText
    {
        get => _softWarningsText;
        private set
        {
            if (SetProperty(ref _softWarningsText, value))
            {
                OnPropertyChanged(nameof(HasSoftWarnings));
            }
        }
    }

    public bool HasSoftWarnings => !string.IsNullOrEmpty(SoftWarningsText);

    private string _hardErrorMessage = string.Empty;
    public string HardErrorMessage
    {
        get => _hardErrorMessage;
        private set
        {
            if (SetProperty(ref _hardErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasHardErrors));
                OnPropertyChanged(nameof(CanSaveAsNewCustom));
                SaveAsNewCustomCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasHardErrors => !string.IsNullOrEmpty(HardErrorMessage);

    public string HardwareSummaryText
    {
        get
        {
            var s = _service.CapabilitySnapshot;
            long ramMiB = s.TotalAvailableMemoryBytes / DynamicResourceBoundsCalculator.Mebibyte;
            string arch = s.Is64BitProcess ? "64-bit" : "32-bit";
            return string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Instance["Settings_Performance_HardwareSummaryFormat"],
                s.ProcessorCount,
                ramMiB,
                arch);
        }
    }

    public string WorkingMemoryHelpText => string.Format(
        CultureInfo.CurrentCulture,
        LocalizationManager.Instance["Settings_Performance_WorkingMemoryHelpFormat"],
        _service.Bounds.WorkingMemoryBytesBand.StandardMin / DynamicResourceBoundsCalculator.Mebibyte,
        _service.Bounds.WorkingMemoryBytesBand.StandardMax / DynamicResourceBoundsCalculator.Mebibyte,
        WorkingMemoryMaxMiB);

    public string GpuCacheHelpText => string.Format(
        CultureInfo.CurrentCulture,
        LocalizationManager.Instance["Settings_Performance_GpuCacheHelpFormat"],
        _service.Bounds.GpuResourceBytesBand.StandardMin / DynamicResourceBoundsCalculator.Mebibyte,
        _service.Bounds.GpuResourceBytesBand.StandardMax / DynamicResourceBoundsCalculator.Mebibyte,
        GpuCacheMaxMiB);

    public string ReservedCoresHelpText => string.Format(
        CultureInfo.CurrentCulture,
        LocalizationManager.Instance["Settings_Performance_ReservedCoresHelpFormat"],
        ReservedCoresMax);

    public string RestartBannerText => string.Format(
        CultureInfo.CurrentCulture,
        LocalizationManager.Instance["Settings_Performance_RestartBannerFormat"],
        _service.StartupGpuResourceSizeBytes / DynamicResourceBoundsCalculator.Mebibyte,
        _service.ResolveEffectiveResources().MaxGpuResourceSizeBytes.Value / DynamicResourceBoundsCalculator.Mebibyte);

    public bool IsModified
    {
        get
        {
            if (SelectedProfileOption is null)
            {
                return false;
            }

            if (!string.Equals(SelectedProfileOption.Id, _service.ActiveProfile.Id, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!TryBuildParametersFromDraft(out var draft, out _))
            {
                return true;
            }

            if (!draft.Equals(SelectedProfileOption.Profile.Parameters))
            {
                return true;
            }

            if (!SelectedProfileOption.IsBuiltIn &&
                !string.Equals(CustomProfileName.Trim(), SelectedProfileOption.Profile.DisplayName, StringComparison.Ordinal))
            {
                return true;
            }

            return false;
        }
    }

    public PerformanceSettingsViewModel(
        IPerformanceProfileService service,
        IDialogService? dialogService = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _dialogService = dialogService;
        ReloadOptionsAndSelect(_service.ActiveProfile.Id);
    }

    [RelayCommand(CanExecute = nameof(CanSaveAsNewCustom))]
    private async Task SaveAsNewCustomAsync()
    {
        if (!TryBuildParametersFromDraft(out var parameters, out _))
        {
            RefreshDerivedState();
            return;
        }

        _isSaveInProgress = true;
        NotifySaveStateChanged();
        try
        {
            string baseId = SelectedProfileOption?.Profile.IsBuiltIn == true
                ? SelectedProfileOption.Id
                : (SelectedProfileOption?.Profile.BasePresetId ?? PerformanceProfile.BuiltInStandardId);

            string desiredName = string.IsNullOrWhiteSpace(CustomProfileName)
                ? $"{SelectedProfileOption?.LocalizedDisplayName ?? "Custom"} (Custom)"
                : CustomProfileName.Trim();

            var created = await _service.CreateCustomProfileAsync(
                desiredName,
                basePresetId: baseId,
                parameters: parameters,
                setActive: true);

            ReloadOptionsAndSelect(created.Id);
        }
        finally
        {
            _isSaveInProgress = false;
            NotifySaveStateChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedCustom))]
    private async Task DeleteSelectedCustomAsync()
    {
        if (SelectedProfileOption is null || SelectedProfileOption.IsBuiltIn)
        {
            return;
        }

        if (_dialogService is not null)
        {
            bool confirmed = await _dialogService.ShowConfirmationAsync(
                LocalizationManager.Instance["Settings_Performance_DeleteConfirmTitle"],
                string.Format(
                    CultureInfo.CurrentCulture,
                    LocalizationManager.Instance["Settings_Performance_DeleteConfirmMessageFormat"],
                    SelectedProfileOption.Profile.DisplayName));
            if (!confirmed)
            {
                return;
            }
        }

        _isSaveInProgress = true;
        NotifySaveStateChanged();
        try
        {
            await _service.DeleteCustomProfileAsync(SelectedProfileOption.Id);
            ReloadOptionsAndSelect(_service.ActiveProfile.Id);
        }
        finally
        {
            _isSaveInProgress = false;
            NotifySaveStateChanged();
        }
    }

    public async Task<bool> TrySaveChangesAsync()
    {
        if (_isSaveInProgress || SelectedProfileOption is null)
        {
            return false;
        }

        if (!TryBuildParametersFromDraft(out var parameters, out var validationError))
        {
            HardErrorMessage = validationError ?? string.Empty;
            return false;
        }

        var validation = _service.Validate(parameters);
        if (!validation.IsValid)
        {
            HardErrorMessage = FormatIssues(validation.HardErrors);
            return false;
        }

        _isSaveInProgress = true;
        NotifySaveStateChanged();
        try
        {
            var saved = await _service.SaveDraftAsync(
                SelectedProfileOption.Id,
                CustomProfileName,
                parameters);
            ReloadOptionsAndSelect(saved.Id);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            HardErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            _isSaveInProgress = false;
            NotifySaveStateChanged();
        }
    }

    public async Task SaveChangesAsync()
    {
        if (!await TrySaveChangesAsync())
        {
            throw new InvalidOperationException(string.IsNullOrEmpty(HardErrorMessage)
                ? "Performance profile settings could not be saved."
                : HardErrorMessage);
        }
    }

    public void RevertChanges()
    {
        if (_isSaveInProgress)
        {
            return;
        }

        ReloadOptionsAndSelect(_service.ActiveProfile.Id);
    }

    public void RestoreSavedPreviewOnClose() => RevertChanges();

    public void ResetToDefault()
    {
        if (_isSaveInProgress)
        {
            return;
        }

        var standard = AvailableProfiles.FirstOrDefault(
            p => string.Equals(p.Id, PerformanceProfile.BuiltInStandardId, StringComparison.OrdinalIgnoreCase));
        if (standard is not null)
        {
            SelectedProfileOption = standard;
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
    }

    private void ReloadOptionsAndSelect(string activeOrTargetId)
    {
        _initializing = true;
        try
        {
            AvailableProfiles.Clear();
            foreach (var profile in _service.AllProfiles)
            {
                AvailableProfiles.Add(new PerformanceProfileOption(
                    profile.Id,
                    FormatProfileOptionTitle(profile),
                    profile.IsBuiltIn,
                    profile));
            }

            var target = AvailableProfiles.FirstOrDefault(
                o => string.Equals(o.Id, activeOrTargetId, StringComparison.OrdinalIgnoreCase))
                ?? AvailableProfiles.FirstOrDefault();

            _selectedProfileOption = target;
            OnPropertyChanged(nameof(SelectedProfileOption));
            if (target is not null)
            {
                ApplyProfileFieldsLocked(target.Profile);
            }
        }
        finally
        {
            _initializing = false;
        }

        RefreshDerivedState();
    }

    private void LoadProfileIntoDraft(PerformanceProfile profile)
    {
        _initializing = true;
        try
        {
            ApplyProfileFieldsLocked(profile);
        }
        finally
        {
            _initializing = false;
        }

        RefreshDerivedState();
    }

    private void ApplyProfileFieldsLocked(PerformanceProfile profile)
    {
        var p = profile.Parameters;
        _customProfileName = profile.IsBuiltIn
            ? $"{GetBuiltInDisplayName(profile)} ({LocalizationManager.Instance["Settings_Performance_CustomSuffix"]})"
            : profile.DisplayName;

        _autoScaleParallelism = p.AutoScaleParallelism;
        _maxParallelism = p.MaxParallelism > 0
            ? p.MaxParallelism
            : DynamicResourceBoundsCalculator.ResolveEffectiveParallelism(p, _service.CapabilitySnapshot);
        _reservedCpuCores = p.ReservedCpuCores;
        _maxWorkingMemoryMiB = p.MaxWorkingMemoryBudgetBytes / DynamicResourceBoundsCalculator.Mebibyte;
        _maxGpuCacheMiB = p.MaxGpuResourceSizeBytes / DynamicResourceBoundsCalculator.Mebibyte;
        _expandedDslEnabled = p.ExpandedDslEnabled;
        _dslMaxExecutionOps = p.DslMaxExecutionOps;
        _dslMaxNestingDepth = p.DslMaxNestingDepth;
        _dslMaxArenaElements = p.DslMaxArenaElements;
        _dslMaxArrayLength = p.DslMaxArrayLength;
        _heavyIndicatorSoftWarningPeriod = p.HeavyIndicatorSoftWarningPeriod;
        _maxIndicatorPeriod = p.MaxIndicatorPeriod;
        _asyncOffloadThresholdElements = p.AsyncOffloadThresholdElements;
        _enableHeavyCalculationProgressAndWarning = p.EnableHeavyCalculationProgressAndWarning;

        OnPropertyChanged(nameof(CustomProfileName));
        OnPropertyChanged(nameof(AutoScaleParallelism));
        OnPropertyChanged(nameof(IsManualParallelismEnabled));
        OnPropertyChanged(nameof(MaxParallelism));
        OnPropertyChanged(nameof(ReservedCpuCores));
        OnPropertyChanged(nameof(MaxWorkingMemoryMiB));
        OnPropertyChanged(nameof(MaxGpuCacheMiB));
        OnPropertyChanged(nameof(ExpandedDslEnabled));
        OnPropertyChanged(nameof(IsExpandedDslControlsEnabled));
        OnPropertyChanged(nameof(DslMaxExecutionOps));
        OnPropertyChanged(nameof(DslMaxNestingDepth));
        OnPropertyChanged(nameof(DslMaxArenaElements));
        OnPropertyChanged(nameof(DslMaxArrayLength));
        OnPropertyChanged(nameof(HeavyIndicatorSoftWarningPeriod));
        OnPropertyChanged(nameof(MaxIndicatorPeriod));
        OnPropertyChanged(nameof(AsyncOffloadThresholdElements));
        OnPropertyChanged(nameof(EnableHeavyCalculationProgressAndWarning));
    }

    private void RefreshDerivedState()
    {
        OnPropertyChanged(nameof(IsSelectedBuiltIn));
        OnPropertyChanged(nameof(CanDeleteSelectedCustom));
        OnPropertyChanged(nameof(RequiresRestartBanner));
        OnPropertyChanged(nameof(RestartBannerText));
        DeleteSelectedCustomCommand.NotifyCanExecuteChanged();

        bool draftBuilt = TryBuildParametersFromDraft(out var draft, out var draftError);
        if (!draftBuilt)
        {
            HardErrorMessage = draftError ?? string.Empty;
            SoftWarningsText = _service.LastLoadError is not null
                ? $"{LocalizationManager.Instance["Settings_Performance_Validation_LoadWarningPrefix"]} {_service.LastLoadError}"
                : string.Empty;
        }
        else
        {
            var validation = _service.Validate(draft);
            HardErrorMessage = validation.HardErrors.Count > 0 ? FormatIssues(validation.HardErrors) : string.Empty;

            var warningLines = new List<string>();
            if (!string.IsNullOrEmpty(_service.LastLoadError))
            {
                warningLines.Add($"{LocalizationManager.Instance["Settings_Performance_Validation_LoadWarningPrefix"]} {_service.LastLoadError}");
            }
            if (validation.SoftWarnings.Count > 0)
            {
                warningLines.Add(FormatIssues(validation.SoftWarnings));
            }
            SoftWarningsText = string.Join(Environment.NewLine, warningLines);

            int effectiveParallelism = DynamicResourceBoundsCalculator.ResolveEffectiveParallelism(draft, _service.CapabilitySnapshot);
            EffectiveParallelismSummary = string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Instance["Settings_Performance_EffectiveParallelismFormat"],
                effectiveParallelism,
                _service.CapabilitySnapshot.ProcessorCount);
        }

        UpdateStatusBadge(draftBuilt ? draft : null);
        OnPropertyChanged(nameof(IsModified));
        SaveAsNewCustomCommand.NotifyCanExecuteChanged();
    }

    private void UpdateStatusBadge(PerformanceProfileParameters? draft)
    {
        if (SelectedProfileOption is null)
        {
            StatusBadgeText = string.Empty;
            return;
        }

        if (SelectedProfileOption.IsBuiltIn)
        {
            bool modifiedFromPreset = draft is null || !draft.Equals(SelectedProfileOption.Profile.Parameters);
            StatusBadgeText = modifiedFromPreset
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    LocalizationManager.Instance["Settings_Performance_PresetBadge_DerivedDraftFormat"],
                    GetBuiltInDisplayName(SelectedProfileOption.Profile))
                : LocalizationManager.Instance["Settings_Performance_PresetBadge_BuiltIn"];
        }
        else
        {
            string baseName = ResolveBasePresetDisplayName(SelectedProfileOption.Profile.BasePresetId);
            StatusBadgeText = string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Instance["Settings_Performance_PresetBadge_CustomFormat"],
                baseName);
        }
    }

    private bool TryBuildParametersFromDraft(out PerformanceProfileParameters parameters, out string? errorMessage)
    {
        parameters = new PerformanceProfileParameters();
        errorMessage = null;

        if (!TryWholeNumber(ReservedCpuCores, 0, int.MaxValue, nameof(ReservedCpuCores), out int reservedCores, out errorMessage) ||
            !TryWholeNumber(MaxParallelism, 1, int.MaxValue, nameof(MaxParallelism), out int maxParallelism, out errorMessage) ||
            !TryWholeLong(MaxWorkingMemoryMiB, 1, long.MaxValue / DynamicResourceBoundsCalculator.Mebibyte, nameof(MaxWorkingMemoryMiB), out long workingMiB, out errorMessage) ||
            !TryWholeLong(MaxGpuCacheMiB, 1, long.MaxValue / DynamicResourceBoundsCalculator.Mebibyte, nameof(MaxGpuCacheMiB), out long gpuMiB, out errorMessage) ||
            !TryWholeNumber(DslMaxExecutionOps, 1, int.MaxValue, nameof(DslMaxExecutionOps), out int dslOps, out errorMessage) ||
            !TryWholeNumber(DslMaxNestingDepth, 1, int.MaxValue, nameof(DslMaxNestingDepth), out int dslDepth, out errorMessage) ||
            !TryWholeNumber(DslMaxArenaElements, 1, int.MaxValue, nameof(DslMaxArenaElements), out int dslArena, out errorMessage) ||
            !TryWholeNumber(DslMaxArrayLength, 1, int.MaxValue, nameof(DslMaxArrayLength), out int dslArray, out errorMessage) ||
            !TryWholeNumber(HeavyIndicatorSoftWarningPeriod, 1, int.MaxValue, nameof(HeavyIndicatorSoftWarningPeriod), out int softWarnPeriod, out errorMessage) ||
            !TryWholeNumber(MaxIndicatorPeriod, 1, int.MaxValue, nameof(MaxIndicatorPeriod), out int maxPeriod, out errorMessage) ||
            !TryWholeNumber(AsyncOffloadThresholdElements, 1, int.MaxValue, nameof(AsyncOffloadThresholdElements), out int asyncOffload, out errorMessage))
        {
            return false;
        }

        parameters = new PerformanceProfileParameters
        {
            AutoScaleParallelism = AutoScaleParallelism,
            MaxParallelism = AutoScaleParallelism ? 0 : maxParallelism,
            ReservedCpuCores = reservedCores,
            MaxWorkingMemoryBudgetBytes = workingMiB * DynamicResourceBoundsCalculator.Mebibyte,
            MaxGpuResourceSizeBytes = gpuMiB * DynamicResourceBoundsCalculator.Mebibyte,
            ExpandedDslEnabled = ExpandedDslEnabled,
            DslMaxExecutionOps = dslOps,
            DslMaxNestingDepth = dslDepth,
            DslMaxArenaElements = dslArena,
            DslMaxArrayLength = dslArray,
            HeavyIndicatorSoftWarningPeriod = softWarnPeriod,
            MaxIndicatorPeriod = maxPeriod,
            AsyncOffloadThresholdElements = asyncOffload,
            EnableHeavyCalculationProgressAndWarning = EnableHeavyCalculationProgressAndWarning
        };
        return true;
    }

    private static bool TryWholeNumber(decimal? raw, int min, int max, string name, out int value, out string? error)
    {
        value = 0;
        if (raw is not { } number || number != decimal.Truncate(number) || number < min || number > max)
        {
            error = string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Instance["Settings_Performance_Validation_OutOfHardRangeFormat"],
                name,
                min,
                max);
            return false;
        }
        value = (int)number;
        error = null;
        return true;
    }

    private static bool TryWholeLong(decimal? raw, long min, long max, string name, out long value, out string? error)
    {
        value = 0;
        if (raw is not { } number || number != decimal.Truncate(number) || number < min || number > max)
        {
            error = string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Instance["Settings_Performance_Validation_OutOfHardRangeFormat"],
                name,
                min,
                max);
            return false;
        }
        value = (long)number;
        error = null;
        return true;
    }

    private static string FormatIssues(IEnumerable<PerformanceValidationIssue> issues)
    {
        return string.Join(
            Environment.NewLine,
            issues.Select(issue =>
            {
                string key = issue.Severity == PerformanceValidationSeverity.HardError
                    ? LocalizationManager.Instance["Settings_Performance_Validation_OutOfHardRangeFormat"]
                    : LocalizationManager.Instance["Settings_Performance_Validation_OutsideRecommendedBandFormat"];
                return string.Format(CultureInfo.CurrentCulture, key, issue.ParameterName, issue.MinOrStandardMin, issue.MaxOrStandardMax);
            }));
    }

    private static string FormatProfileOptionTitle(PerformanceProfile profile)
    {
        if (!profile.IsBuiltIn)
        {
            return profile.DisplayName;
        }

        string presetTag = LocalizationManager.Instance["Settings_Performance_BuiltInTag"];
        return $"{GetBuiltInDisplayName(profile)} [{presetTag}]";
    }

    private static string GetBuiltInDisplayName(PerformanceProfile profile) => profile.Id switch
    {
        PerformanceProfile.BuiltInEcoId => LocalizationManager.Instance["Settings_Performance_Preset_Eco"],
        PerformanceProfile.BuiltInStandardId => LocalizationManager.Instance["Settings_Performance_Preset_Standard"],
        PerformanceProfile.BuiltInHighPerformanceId => LocalizationManager.Instance["Settings_Performance_Preset_HighPerformance"],
        PerformanceProfile.BuiltInAutoId => LocalizationManager.Instance["Settings_Performance_Preset_AutoDetected"],
        _ => profile.DisplayName
    };

    private string ResolveBasePresetDisplayName(string? basePresetId)
    {
        if (string.IsNullOrWhiteSpace(basePresetId))
        {
            return LocalizationManager.Instance["Settings_Performance_Preset_Standard"];
        }

        var match = _service.BuiltInPresets.FirstOrDefault(
            p => string.Equals(p.Id, basePresetId, StringComparison.OrdinalIgnoreCase));
        return match is not null ? GetBuiltInDisplayName(match) : basePresetId;
    }

    private void NotifySaveStateChanged()
    {
        OnPropertyChanged(nameof(IsSaveInProgress));
        OnPropertyChanged(nameof(CanDeleteSelectedCustom));
        OnPropertyChanged(nameof(CanSaveAsNewCustom));
        SaveAsNewCustomCommand.NotifyCanExecuteChanged();
        DeleteSelectedCustomCommand.NotifyCanExecuteChanged();
    }
}
