#nullable enable

using System;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

public partial class PairResearchSettingsViewModel : ViewModelBase, ISettingsPageViewModel, ITransactionalSettingsPage
{
    private const string DateFormat = "yyyy-MM-dd";
    private const string LocalizationPrefix = "Settings_PairResearch_";
    private static readonly PairWalkForwardPreferenceOverrides s_empty = new();
    private readonly PairWalkForwardSettingsStore _store;
    private PairWalkForwardSettingsSnapshot? _loaded;
    private bool _initializing;
    private bool _saving;

    [ObservableProperty] private string? _oosBudget;
    [ObservableProperty] private string? _simulationBudget;
    [ObservableProperty] private string? _pairDateBudget;
    [ObservableProperty] private string? _defaultWindows;
    [ObservableProperty] private string? _psrFloor;
    [ObservableProperty] private string? _previewStart;
    [ObservableProperty] private string? _previewEnd;
    [ObservableProperty] private string? _previewEvaluationDays;
    [ObservableProperty] private string? _previewWindows;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSettingsMessage))]
    private string _settingsMessage = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreviewMessage))]
    private string _previewMessage = string.Empty;

    public PairResearchSettingsViewModel(PairWalkForwardSettingsStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        PreviewEvaluationDays = Format(PairTradingDefaults.DefaultTradingPeriodDays);
        LoadTask = LoadAsync();
    }

    public string TitleKey => "Settings_PairResearch";
    public string IconKey => "SettingsBacktestIcon";
    public Task LoadTask { get; }
    public bool IsEditable => !_saving && _loaded is { State: not PairWalkForwardSettingsState.Unavailable };
    public bool IsSaveInProgress => _saving;
    public bool HasSettingsMessage => SettingsMessage.Length > 0;
    public bool HasPreviewMessage => PreviewMessage.Length > 0;
    public bool IsModified => _loaded is { State: not PairWalkForwardSettingsState.Unavailable }
        && (!TryReadDraft(out var draft) || draft != (_loaded.Preferences ?? s_empty));

    public string? DefaultOosText => Format(PairWalkForwardSettingsPreview.Defaults.OosSessionBudget);
    public string? DefaultSimulationText => Format(PairWalkForwardSettingsPreview.Defaults.SimulationPassBudget);
    public string? DefaultPairDateText => Format(PairWalkForwardSettingsPreview.Defaults.PairDateVisitBudget);
    public string? DefaultWindowsText => Format(PairWalkForwardSettingsPreview.Defaults.DefaultWindows);
    public string? DefaultPsrText => Format(PairWalkForwardSettingsPreview.Defaults.MinimumPsrSessions);
    public string PsrHelp => FormatLocalized("PsrHelp", PairWalkForwardSettingsPreview.MathematicalMinimumPsrSessions);
    public string StrictOptionExample => """{"strictPriceBasis":true}""";
    public string FrozenByOptionExample => """{"includeFrozenByDiagnostics":true}""";

    private async Task LoadAsync()
    {
        _loaded = await _store.LoadAsync();
        InitializeFrom(_loaded.Preferences ?? s_empty);
        SettingsMessage = _loaded.State == PairWalkForwardSettingsState.Unavailable ? LocalizeReason(_loaded.Reason) : string.Empty;
        NotifyState();
    }

    private void InitializeFrom(PairWalkForwardPreferenceOverrides preferences)
    {
        _initializing = true;
        OosBudget = Format(preferences.OosSessionBudget);
        SimulationBudget = Format(preferences.SimulationPassBudget);
        PairDateBudget = Format(preferences.PairDateVisitBudget);
        DefaultWindows = Format(preferences.DefaultWindows);
        PsrFloor = Format(preferences.MinimumPsrSessions);
        _initializing = false;
        PreviewMessage = string.Empty;
        OnPropertyChanged(nameof(IsModified));
    }

    partial void OnOosBudgetChanged(string? value) => DraftChanged();
    partial void OnSimulationBudgetChanged(string? value) => DraftChanged();
    partial void OnPairDateBudgetChanged(string? value) => DraftChanged();
    partial void OnDefaultWindowsChanged(string? value) => DraftChanged();
    partial void OnPsrFloorChanged(string? value) => DraftChanged();
    partial void OnPreviewStartChanged(string? value) => PreviewMessage = string.Empty;
    partial void OnPreviewEndChanged(string? value) => PreviewMessage = string.Empty;
    partial void OnPreviewEvaluationDaysChanged(string? value) => PreviewMessage = string.Empty;
    partial void OnPreviewWindowsChanged(string? value) => PreviewMessage = string.Empty;

    private void DraftChanged()
    {
        if (_initializing)
        {
            return;
        }

        SettingsMessage = string.Empty;
        PreviewMessage = string.Empty;
        OnPropertyChanged(nameof(IsModified));
    }

    [RelayCommand]
    private void Preview()
    {
        if (!IsEditable)
        {
            return;
        }

        if (!TryReadDraft(out var draft))
        {
            PreviewMessage = Localize("InvalidNumber");
            return;
        }

        if (!DateOnly.TryParseExact(PreviewStart, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly start)
            || !DateOnly.TryParseExact(PreviewEnd, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly end)
            || !int.TryParse(PreviewEvaluationDays, NumberStyles.Integer, CultureInfo.InvariantCulture, out int evaluation)
            || !TryReadInt(PreviewWindows, out int? windows))
        {
            PreviewMessage = Localize("InvalidPreview");
            return;
        }

        PairWalkForwardSettingsPreviewResult preview = PairWalkForwardSettingsPreview.Evaluate(start, end, evaluation,
            windows, draft);
        PreviewMessage = preview.Accepted
            ? FormatLocalized("Estimated", preview.RequestedWindows, preview.OosSessions, preview.SimulationPasses,
                preview.PairDateVisits, preview.MinimumPsrSessions)
            : LocalizeReason(preview.Reason);
    }

    public async Task<bool> TrySaveChangesAsync()
    {
        if (!IsEditable || _loaded is null)
        {
            return false;
        }

        if (!TryReadDraft(out var draft))
        {
            SettingsMessage = Localize("InvalidNumber");
            return false;
        }

        _saving = true;
        NotifyState();
        try
        {
            PairWalkForwardSettingsSnapshot saved = await _store.SaveAsync(draft, _loaded);
            if (saved.State != PairWalkForwardSettingsState.Ready)
            {
                SettingsMessage = LocalizeReason(saved.Reason);
                return false;
            }

            _loaded = saved;
            InitializeFrom(draft);
            SettingsMessage = string.Empty;
            return true;
        }
        finally
        {
            _saving = false;
            NotifyState();
        }
    }

    public async Task SaveChangesAsync() => _ = await TrySaveChangesAsync();

    public void ResetToDefault()
    {
        if (IsEditable)
        {
            InitializeFrom(s_empty);
            SettingsMessage = string.Empty;
        }
    }

    public void RevertChanges()
    {
        if (IsEditable)
        {
            InitializeFrom(_loaded?.Preferences ?? s_empty);
            SettingsMessage = string.Empty;
        }
    }

    public void RestoreSavedPreviewOnClose() => RevertChanges();

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsSaveInProgress));
        OnPropertyChanged(nameof(IsModified));
    }

    private bool TryReadDraft(out PairWalkForwardPreferenceOverrides preferences)
    {
        if (TryReadLong(OosBudget, out long? oos) && TryReadLong(SimulationBudget, out long? passes)
            && TryReadLong(PairDateBudget, out long? visits) && TryReadInt(DefaultWindows, out int? windows)
            && TryReadInt(PsrFloor, out int? psr))
        {
            preferences = new(oos, passes, visits, windows, psr);
            return true;
        }

        preferences = s_empty;
        return false;
    }

    private static bool TryReadLong(string? text, out long? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
        {
            return false;
        }

        result = value;
        return true;
    }

    private static bool TryReadInt(string? text, out int? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            return false;
        }

        result = value;
        return true;
    }

    private static string? Format(long? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string LocalizeReason(string? reason) => Localize(reason switch
    {
        PairWalkForwardSettingsPreview.InvalidSchedule => "InvalidPreview",
        PairWalkForwardSettingsPreview.InvalidResourcePreference => "InvalidResource",
        PairWalkForwardSettingsPreview.InvalidPsrDisplaySessions => "InvalidPsr",
        PairWalkForwardSettingsPreview.OosSessionLimit => "OosLimit",
        PairWalkForwardSettingsPreview.SimulationPassLimit => "PassLimit",
        PairWalkForwardSettingsPreview.PairDateLimit => "VisitLimit",
        PairWalkForwardSettingsStore.InvalidFormat => "InvalidFile",
        PairWalkForwardSettingsStore.UnsupportedVersion => "UnsupportedFile",
        PairWalkForwardSettingsStore.Changed => "ChangedFile",
        PairWalkForwardSettingsStore.WriteFailed => "WriteFailed",
        _ => "UnreadableFile",
    });

    private static string Localize(string key) => LocalizationManager.Instance[LocalizationPrefix + key];
    private static string FormatLocalized(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Localize(key), arguments);
}
