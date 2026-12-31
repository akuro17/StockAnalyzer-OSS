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
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.HistoryCorrection;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Services.UserSeries;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

public class SignalTargetOption
{
    public SignalTargetType Type { get; }
    public string DisplayName { get; }

    public SignalTargetOption(SignalTargetType type, string displayName)
    {
        Type = type;
        DisplayName = displayName;
    }

    public override string ToString() => DisplayName;
}

public partial class EditTickerNotesDialogViewModel : ViewModelBase, IDisposable
{
    public string Ticker { get; }

    /// <summary>
    /// The currently displayed ticker symbol. Initialized from Ticker, can be changed
    /// via Symbol input (when IsSyncEnabled=false) or TickerSelectedMessage (when IsSyncEnabled=true).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DashboardTitle))]
    private string _symbol = string.Empty;

    /// <summary>
    /// When true, the Dashboard follows the main chart's ticker selection via TickerSelectedMessage.
    /// When false, the user can independently set Symbol via the input field.
    /// </summary>
    [ObservableProperty]
    private bool _isSyncEnabled = false;

    /// <summary>
    /// Guards against re-broadcasting TickerSelectedMessage when Symbol is updated as a
    /// result of receiving one (prevents an infinite Sync feedback loop).
    /// </summary>
    private bool _isSyncingSelection;

    /// <summary>
    /// Set by Dispose(). Guards long-lived async commands (Delete, Sync) so their continuations
    /// stop mutating state or sending messages after the dialog window has been closed.
    /// </summary>
    private bool _isDisposed;

    /// <summary>All available tickers for the Symbol AutoCompleteBox.</summary>
    public ObservableCollection<string> AvailableTickers { get; } = new();

    public string DashboardTitle => $"{Symbol} Dashboard";

    [ObservableProperty] private string _longText = string.Empty;
    [ObservableProperty] private string _exitLongText = string.Empty;
    [ObservableProperty] private string _stopLossLongText = string.Empty;
    [ObservableProperty] private string _shortText = string.Empty;
    [ObservableProperty] private string _exitShortText = string.Empty;
    [ObservableProperty] private string _stopLossShortText = string.Empty;
    [ObservableProperty] private string? _reminder = string.Empty;

    // Signal Flags
    [ObservableProperty] private bool? _isLong;
    [ObservableProperty] private bool? _isTPLong;
    [ObservableProperty] private bool? _isSLLong;
    [ObservableProperty] private bool? _isShort;
    [ObservableProperty] private bool? _isTPShort;
    [ObservableProperty] private bool? _isSLShort;

    public decimal? Long => decimal.TryParse(LongText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var val) ? val : null;
    public decimal? ExitLong => decimal.TryParse(ExitLongText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var val) ? val : null;
    public decimal? StopLossLong => decimal.TryParse(StopLossLongText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var val) ? val : null;
    public decimal? Short => decimal.TryParse(ShortText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var val) ? val : null;
    public decimal? ExitShort => decimal.TryParse(ExitShortText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var val) ? val : null;
    public decimal? StopLossShort => decimal.TryParse(StopLossShortText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var val) ? val : null;

    // Legacy backward-compatibility properties
    public decimal? EntryPrice => Long;
    public decimal? TargetPrice => ExitLong;
    public decimal? StopLoss => StopLossLong;
    public string EntryPriceText { get => LongText; set => LongText = value; }
    public string TargetPriceText { get => ExitLongText; set => ExitLongText = value; }
    public string StopLossText { get => StopLossLongText; set => StopLossLongText = value; }

    /// <summary>
    /// True once the stored strategy of <see cref="Symbol"/> is on screen. Save and Apply write every field, so they stay disabled until then: an empty field
    /// that has not been filled yet would overwrite the stored value.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetrySaveCommand))]
    private bool _isStrategyLoaded;

    /// <summary>True when the stored strategy of <see cref="Symbol"/> exists but cannot be read (Save and Apply stay disabled).</summary>
    [ObservableProperty]
    private bool _isStrategyLoadFailed;

    private int _strategyLoadGeneration;

    /// <summary>True while the newest signal-bundle edit is not on disk: the edit is kept, and Retry saves it again.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RetrySaveCommand))]
    private bool _isBundlesSaveFailed;

    /// <summary>Localized reason shown next to the Retry action; empty while <see cref="IsBundlesSaveFailed"/> is false.</summary>
    [ObservableProperty]
    private string _bundlesSaveFailedText = string.Empty;

    /// <summary>Sequence of the signal-bundle saves started by this dialog; only the newest one may change the dirty state.</summary>
    private int _bundlesSaveSequence;

    public Action<bool>? CloseAction { get; set; }
    /// <summary>Called after Save and after Apply have stored the shown symbol.</summary>
    public Action? OnApplyCallback { get; set; }

    // Embedded Indicator Registration VM (reusing exact Screener catalog & controls)
    public IndicatorRegistrationViewModel IndicatorRegistrationViewModel { get; }

    // Registered Bundled Conditions
    public ObservableCollection<BundledSignalCondition> BundledConditions { get; } = new();

    // Horizontal Matrix Columns (Long, TP Long, SL Long, Short, TP Short, SL Short)
    public ObservableCollection<SignalMatrixColumnViewModel> MatrixColumns { get; } = new();

    private const string DisplayNameTakeProfitLong = "Take Profit Long";
    private const string DisplayNameStopLossLong = "Stop Loss Long";
    private const string DisplayNameTakeProfitShort = "Take Profit Short";
    private const string DisplayNameStopLossShort = "Stop Loss Short";

    // English-only Signal Menu Options (with None for active target reset)
    public IReadOnlyList<SignalTargetOption> SignalOptions { get; } = new[]
    {
        new SignalTargetOption(SignalTargetType.None, "None"),
        new SignalTargetOption(SignalTargetType.Long, "Long"),
        new SignalTargetOption(SignalTargetType.ExitLong, DisplayNameTakeProfitLong),
        new SignalTargetOption(SignalTargetType.StopLossLong, DisplayNameStopLossLong),
        new SignalTargetOption(SignalTargetType.Short, "Short"),
        new SignalTargetOption(SignalTargetType.ExitShort, DisplayNameTakeProfitShort),
        new SignalTargetOption(SignalTargetType.StopLossShort, DisplayNameStopLossShort)
    };

    // Signal Target Options for Bundle Creation (Strictly excluding "None")
    public IReadOnlyList<SignalTargetOption> BundleTargetOptions { get; } = new[]
    {
        new SignalTargetOption(SignalTargetType.Long, "Long"),
        new SignalTargetOption(SignalTargetType.ExitLong, DisplayNameTakeProfitLong),
        new SignalTargetOption(SignalTargetType.StopLossLong, DisplayNameStopLossLong),
        new SignalTargetOption(SignalTargetType.Short, "Short"),
        new SignalTargetOption(SignalTargetType.ExitShort, DisplayNameTakeProfitShort),
        new SignalTargetOption(SignalTargetType.StopLossShort, DisplayNameStopLossShort)
    };

    [ObservableProperty]
    private SignalTargetOption _selectedSignalOption;

    partial void OnSelectedSignalOptionChanged(SignalTargetOption value)
    {
        // A selection made by the evaluation only shows the first hit; the user's own selection sets the six flags.
        if (value == null || _isApplyingSignalFlags) return;

        IsLong = value.Type == SignalTargetType.Long;
        IsTPLong = value.Type == SignalTargetType.ExitLong;
        IsSLLong = value.Type == SignalTargetType.StopLossLong;
        IsShort = value.Type == SignalTargetType.Short;
        IsTPShort = value.Type == SignalTargetType.ExitShort;
        IsSLShort = value.Type == SignalTargetType.StopLossShort;
        UpdateMatrixColumns();
    }

    [ObservableProperty]
    private SignalTargetOption _selectedTargetForBundleOption;

    [ObservableProperty]
    private string _newBundleName = "Condition Set 1";

    private IReadOnlyList<CandleData> _candles = Array.Empty<CandleData>();
    private TickerMetadata _metadata = TickerMetadata.Unknown;

    // Constructor-injected (resolved via ActivatorUtilities from DialogService, which is the
    // sole production caller). Nullable because this VM is also constructed directly (`new(...)`)
    // by unit tests that don't exercise data-loading/dialog/sync behavior.
    private readonly IMarketDataProvider? _marketDataProvider;
    private readonly IDialogService? _dialogService;
    private readonly ITickerSyncService? _tickerSyncService;
    private readonly IUserSeriesGuard? _userSeriesGuard;
    private readonly IUserSeriesRegistryReader? _userSeriesRegistryReader;
    private readonly IHistorySourceReader? _historySourceReader;
    private readonly IDispatcherService? _dispatcherService;
    private readonly IHistoryTimeFrameRegenerationService? _historyRegenerationService;
    private readonly IHistoryCorrectionTransactionService? _historyCorrectionTransactionService;

    // Null when the view model is built without services: the bundles then keep their saved status.
    private readonly ISignalBundleEvaluator? _signalEvaluator;
    private CancellationTokenSource? _evaluationCts;
    private int _evaluationGeneration;
    private bool _isApplyingSignalFlags;
    private CancellationTokenSource? _historyLoadCts;
    private CancellationTokenSource? _historyRegenerationCts;
    private int _historyLoadGeneration;
    private bool _isSyncingHistorySelection;
    private bool _hasLegacyRawIdentityMismatch;
    private List<HistoryGridRowViewModel> _allProjectedHistoryRows = new();

    /// <summary>The evaluation of the signal bundles started last; completed when none is running.</summary>
    public Task PendingEvaluation { get; private set; } = Task.CompletedTask;

    /// <summary>Last started History load task; exposed for deterministic test awaiting.</summary>
    public Task PendingHistoryLoad { get; private set; } = Task.CompletedTask;

    /// <summary>OHLCV rows for the History tab, kept sorted newest-first, mirroring _candles.</summary>
    public ObservableCollection<CandleData> HistoryRows { get; } = new();

    /// <summary>Read-only original-data projection bound to the History grid (unrounded/raw missing states preserved).</summary>
    public ObservableCollection<HistoryGridRowViewModel> RawHistoryRows { get; } = new();

    /// <summary>Drives the History tab's Zero-State overlay: true once at least one row is loaded.</summary>
    public bool HasHistoryData => HistoryRows.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteHistoryFromSelectedCommand))]
    private CandleData? _selectedHistoryRow;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteHistoryFromSelectedCommand))]
    [NotifyPropertyChangedFor(nameof(IsDeleteButtonEnabled))]
    private HistoryGridRowViewModel? _selectedRawHistoryRow;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteHistoryFromSelectedCommand))]
    private bool _isAbnormalBarsFilterEnabled;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteHistoryFromSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(SyncHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(RegenerateHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertHistoryRowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreHistoryCommand))]
    private bool _isHistoryLoading;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteHistoryFromSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(SyncHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(RegenerateHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertHistoryRowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreHistoryCommand))]
    private bool _isHistoryRegenerating;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteHistoryFromSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(SyncHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(RegenerateHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertHistoryRowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreHistoryCommand))]
    private bool _isHistoryCorrecting;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RegenerateHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertHistoryRowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreHistoryCommand))]
    private HistorySourceLoadStatus _historyLoadStatus = HistorySourceLoadStatus.Unavailable;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(RegenerateHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertHistoryRowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreHistoryCommand))]
    [NotifyPropertyChangedFor(nameof(IsDeleteButtonEnabled))]
    private HistoryOwnershipClass _historyOwnership = HistoryOwnershipClass.Vendor;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InsertHistoryRowCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    private string _insertDateText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    private string _insertOpenText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    private string _insertHighText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    private string _insertLowText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    private string _insertCloseText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveHistoryChangesCommand))]
    private string _insertVolumeText = string.Empty;

    [ObservableProperty]
    private string _historyEditMessage = string.Empty;

    public bool HasUnsavedHistoryChanges => _allProjectedHistoryRows.Any(r => r.IsModified);
    public bool HasSavedHistoryBackup => !string.IsNullOrWhiteSpace(Symbol) && (_historyCorrectionTransactionService?.HasUndoBackup(Symbol) ?? false);

    [ObservableProperty]
    private int _historyInvalidBarCount;

    [ObservableProperty]
    private int _historyNonMonotonicBarCount;

    [ObservableProperty]
    private int _historyAmbiguousDayRowCount;

    [ObservableProperty]
    private int _historyAbnormalRowCount;

    [ObservableProperty]
    private bool _isHistoryOverlayVisible;

    [ObservableProperty]
    private string _historyStatusMessage = string.Empty;

    public HistorySourceSnapshot? CurrentRawSnapshot { get; private set; }

    public bool HasAmbiguousHistoryIdentity => CurrentRawSnapshot?.HasAmbiguousDays == true || (CurrentRawSnapshot?.Rows.Any(r => !r.Day.HasValue) ?? false);

    public bool IsDeleteButtonEnabled =>
        HistoryOwnership == HistoryOwnershipClass.Vendor
        || (SelectedRawHistoryRow?.IsInsertedRow == true);

    public EditTickerNotesDialogViewModel(
        string ticker,
        decimal? longVal = null,
        decimal? exitLong = null,
        decimal? stopLossLong = null,
        decimal? shortVal = null,
        decimal? exitShort = null,
        decimal? stopLossShort = null,
        string? reminder = null,
        Action? onApplyCallback = null,
        IMarketDataProvider? marketDataProvider = null,
        IDialogService? dialogService = null,
        ITickerSyncService? tickerSyncService = null,
        ILocalizationService? localizationService = null,
        IIndicatorFactory? indicatorFactory = null,
        ISignalBundleEvaluator? signalEvaluator = null,
        IToastNotificationService? toastService = null,
        IUserSeriesGuard? userSeriesGuard = null,
        IUserSeriesRegistryReader? userSeriesRegistryReader = null,
        IHistorySourceReader? historySourceReader = null,
        IDispatcherService? dispatcherService = null,
        IHistoryTimeFrameRegenerationService? historyRegenerationService = null,
        IHistoryCorrectionTransactionService? historyCorrectionTransactionService = null)
    {
        _userSeriesGuard = userSeriesGuard;
        _userSeriesRegistryReader = userSeriesRegistryReader;
        _historySourceReader = historySourceReader;
        _dispatcherService = dispatcherService;
        _historyRegenerationService = historyRegenerationService;
        _historyCorrectionTransactionService = historyCorrectionTransactionService;
        _signalEvaluator = signalEvaluator;
        _marketDataProvider = marketDataProvider;
        _dialogService = dialogService;
        _tickerSyncService = tickerSyncService;

        Ticker = ticker ?? string.Empty;
        // Direct field assignment to avoid triggering OnSymbolChanged during construction
        _symbol = Ticker;
        _historyOwnership = IsSymbolReserved(_symbol) ? HistoryOwnershipClass.Blocked : HistoryOwnershipClass.Vendor;
        _longText = longVal?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        _exitLongText = exitLong?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        _stopLossLongText = stopLossLong?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        _shortText = shortVal?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        _exitShortText = exitShort?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        _stopLossShortText = stopLossShort?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        _reminder = reminder ?? string.Empty;
        OnApplyCallback = onApplyCallback;

        // The signals are evaluated like Screener conditions (ISignalBundleEvaluator), so the same indicators, columns and side time frames are offered.
        IndicatorRegistrationViewModel = new IndicatorRegistrationViewModel(indicatorFactory, localizationService: localizationService, toastService: toastService);
        IndicatorRegistrationViewModel.UseSideTimeFrames(DataServiceTimeFrames.Supported);
        // Hide Screener logical join AND/OR buttons and Operator/Mode headers specifically in Dashboard
        IndicatorRegistrationViewModel.IsLogicalJoinVisible = false;
        IndicatorRegistrationViewModel.IsHeaderRowVisible = false;
        // The Dashboard shows the registration messages itself: the registration view is only one part of a scrolling tab.
        IndicatorRegistrationViewModel.IsToastOverlayVisible = false;

        // Default MUST be Long per user specification
        var longOption = SignalOptions.FirstOrDefault(o => o.Type == SignalTargetType.Long) ?? SignalOptions[1];
        _selectedSignalOption = longOption;
        _selectedTargetForBundleOption = BundleTargetOptions[0]; // Default Long (excluding None)

        LocalizationManager.Instance.LocaleChanged += OnLocaleChanged;

        InitializeMatrixColumns();
        LoadExistingStrategyMetadata();
        PendingHistoryLoad = LoadTickerCandlesAsync();

        // Subscribe to ticker selection to support Sync mode
        WeakReferenceMessenger.Default.Register<TickerSelectedMessage>(this, static (recipient, message) =>
        {
            var vm = (EditTickerNotesDialogViewModel)recipient;
            if (vm.IsSyncEnabled && !string.IsNullOrEmpty(message.Value))
            {
                vm._isSyncingSelection = true;
                try
                {
                    vm.Symbol = message.Value;
                }
                finally
                {
                    vm._isSyncingSelection = false;
                }
            }
        });

        // Load available tickers for the AutoCompleteBox
        _ = LoadAvailableTickersAsync();
    }

    private void InitializeMatrixColumns()
    {
        MatrixColumns.Clear();
        MatrixColumns.Add(new SignalMatrixColumnViewModel(SignalTargetType.Long, "Long", IsLong));
        MatrixColumns.Add(new SignalMatrixColumnViewModel(SignalTargetType.ExitLong, DisplayNameTakeProfitLong, IsTPLong));
        MatrixColumns.Add(new SignalMatrixColumnViewModel(SignalTargetType.StopLossLong, DisplayNameStopLossLong, IsSLLong));
        MatrixColumns.Add(new SignalMatrixColumnViewModel(SignalTargetType.Short, "Short", IsShort));
        MatrixColumns.Add(new SignalMatrixColumnViewModel(SignalTargetType.ExitShort, DisplayNameTakeProfitShort, IsTPShort));
        MatrixColumns.Add(new SignalMatrixColumnViewModel(SignalTargetType.StopLossShort, DisplayNameStopLossShort, IsSLShort));
    }

    /// <summary>
    /// Handles Symbol property changes: reloads all dashboard data for the new symbol.
    /// Not called during construction (Symbol is set via direct field assignment).
    /// When Sync is ON and the change originates from the user (not from receiving a
    /// TickerSelectedMessage), broadcasts the new symbol so the main chart follows it too.
    /// </summary>
    partial void OnSymbolChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        ReloadForSymbol(value);

        if (IsSyncEnabled && !_isSyncingSelection)
        {
            WeakReferenceMessenger.Default.Send(new TickerSelectedMessage(value));
        }
    }

    /// <summary>
    /// Handles IsSyncEnabled changes. When Sync is turned ON, immediately fetches the
    /// current main chart ticker via CurrentTickerRequestMessage.
    /// </summary>
    partial void OnIsSyncEnabledChanged(bool value)
    {
        if (value)
        {
            var request = new CurrentTickerRequestMessage();
            WeakReferenceMessenger.Default.Send(request);
            if (request.HasReceivedResponse && !string.IsNullOrEmpty(request.Response))
            {
                _isSyncingSelection = true;
                try
                {
                    Symbol = request.Response;
                }
                finally
                {
                    _isSyncingSelection = false;
                }
            }
        }
    }

    /// <summary>
    /// Reloads all dashboard data for the specified symbol.
    /// Called when Symbol changes after initial construction.
    /// </summary>
    private void ReloadForSymbol(string symbol)
    {
        // Clear all current data before loading new symbol's data
        _longText = string.Empty;
        OnPropertyChanged(nameof(LongText));
        _exitLongText = string.Empty;
        OnPropertyChanged(nameof(ExitLongText));
        _stopLossLongText = string.Empty;
        OnPropertyChanged(nameof(StopLossLongText));
        _shortText = string.Empty;
        OnPropertyChanged(nameof(ShortText));
        _exitShortText = string.Empty;
        OnPropertyChanged(nameof(ExitShortText));
        _stopLossShortText = string.Empty;
        OnPropertyChanged(nameof(StopLossShortText));
        _reminder = string.Empty;
        OnPropertyChanged(nameof(Reminder));
        IsLong = null;
        IsTPLong = null;
        IsSLLong = null;
        IsShort = null;
        IsTPShort = null;
        IsSLShort = null;
        BundledConditions.Clear();
        IndicatorRegistrationViewModel.RegisteredEntries.Clear();

        var savedBundles = UserStrategyMetadataRepository.Instance.GetSignalBundles(symbol);
        if (savedBundles != null && savedBundles.Count > 0)
        {
            foreach (var b in savedBundles)
                BundledConditions.Add(b);
        }

        InitializeMatrixColumns();
        ResetHistoryForSymbolChange(symbol);
        _ = LoadStrategyAsync(symbol);
        PendingHistoryLoad = LoadTickerCandlesAsync();
    }

    private void LoadExistingStrategyMetadata()
    {
        if (string.IsNullOrWhiteSpace(Symbol)) return;

        var savedBundles = UserStrategyMetadataRepository.Instance.GetSignalBundles(Symbol);
        if (savedBundles != null && savedBundles.Count > 0)
        {
            BundledConditions.Clear();
            foreach (var b in savedBundles)
            {
                BundledConditions.Add(b);
            }
        }

        UpdateMatrixColumns();
        _ = LoadStrategyAsync(Symbol);
    }

    /// <summary>
    /// Reads the stored strategy of <paramref name="symbol"/>, waiting for it when it is not in memory yet (<see cref="UserStrategyMetadataRepository.GetStrategyAsync"/>,
    /// the read a caller that writes back must use), shows it and then enables Save and Apply. Completes synchronously when the data is already in memory.
    /// The result of a read that a later symbol change has replaced is not applied.
    /// </summary>
    private async Task LoadStrategyAsync(string symbol)
    {
        int generation = ++_strategyLoadGeneration;
        IsStrategyLoaded = false;
        IsStrategyLoadFailed = false;

        UserStrategyItem? stored;
        try
        {
            stored = await UserStrategyMetadataRepository.Instance.GetStrategyAsync(symbol);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to read the stored strategy of {symbol}: {ex.Message}");
            if (!_isDisposed && generation == _strategyLoadGeneration) IsStrategyLoadFailed = true;
            return;
        }

        if (_isDisposed || generation != _strategyLoadGeneration) return;
        if (stored != null) ShowStoredStrategy(stored);
        IsStrategyLoaded = true;
    }

    /// <summary>Fills what is still empty: a value handed over by the caller or typed while the read was running stays.</summary>
    private void ShowStoredStrategy(UserStrategyItem strategy)
    {
        static string Format(decimal? value) => value?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

        if (string.IsNullOrEmpty(LongText)) LongText = Format(strategy.EffectiveLong);
        if (string.IsNullOrEmpty(ExitLongText)) ExitLongText = Format(strategy.EffectiveExitLong);
        if (string.IsNullOrEmpty(StopLossLongText)) StopLossLongText = Format(strategy.EffectiveStopLossLong);
        if (string.IsNullOrEmpty(ShortText)) ShortText = Format(strategy.Short);
        if (string.IsNullOrEmpty(ExitShortText)) ExitShortText = Format(strategy.ExitShort);
        if (string.IsNullOrEmpty(StopLossShortText)) StopLossShortText = Format(strategy.StopLossShort);
        if (string.IsNullOrEmpty(Reminder)) Reminder = strategy.Reminder ?? string.Empty;

        IsLong ??= strategy.IsLong;
        IsTPLong ??= strategy.IsTPLong;
        IsSLLong ??= strategy.IsSLLong;
        IsShort ??= strategy.IsShort;
        IsTPShort ??= strategy.IsTPShort;
        IsSLShort ??= strategy.IsSLShort;

        SignalTargetType first = IsLong == true ? SignalTargetType.Long
            : IsTPLong == true ? SignalTargetType.ExitLong
            : IsSLLong == true ? SignalTargetType.StopLossLong
            : IsShort == true ? SignalTargetType.Short
            : IsTPShort == true ? SignalTargetType.ExitShort
            : IsSLShort == true ? SignalTargetType.StopLossShort
            : SignalTargetType.Long;

        // Showing the stored flags is not a selection by the user, which would clear the other five.
        _isApplyingSignalFlags = true;
        try
        {
            SelectedSignalOption = SignalOptions.FirstOrDefault(o => o.Type == first) ?? SignalOptions[1];
        }
        finally
        {
            _isApplyingSignalFlags = false;
        }

        UpdateMatrixColumns();
    }

    private bool IsSymbolReserved(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return false;
        if (_userSeriesGuard?.IsReserved(symbol) == true) return true;
        return UserSeriesSymbolPolicy.IsReserved(TickerSymbol.Canonicalize(symbol));
    }

    private void OnLocaleChanged(object? sender, EventArgs e)
    {
        if (_isDisposed) return;

        void RefreshLocalizedHistory()
        {
            if (_isDisposed) return;
            ApplyHistoryFilter();
            UpdateHistoryOverlayState();
        }

        if (_dispatcherService != null && !_dispatcherService.CheckAccess())
        {
            _dispatcherService.Post(RefreshLocalizedHistory);
        }
        else
        {
            RefreshLocalizedHistory();
        }
    }

    private void ResetHistoryForSymbolChange(string symbol)
    {
        IsAbnormalBarsFilterEnabled = false;
        _isSyncingHistorySelection = true;
        try
        {
            SelectedRawHistoryRow = null;
            SelectedHistoryRow = null;
        }
        finally
        {
            _isSyncingHistorySelection = false;
        }

        _allProjectedHistoryRows.Clear();
        RawHistoryRows.Clear();
        CurrentRawSnapshot = null;
        _hasLegacyRawIdentityMismatch = false;
        HistoryInvalidBarCount = 0;
        HistoryNonMonotonicBarCount = 0;
        HistoryAmbiguousDayRowCount = 0;
        HistoryAbnormalRowCount = 0;
        HistoryLoadStatus = HistorySourceLoadStatus.Unavailable;
        HistoryOwnership = IsSymbolReserved(symbol) ? HistoryOwnershipClass.Blocked : HistoryOwnershipClass.Vendor;
        IsHistoryOverlayVisible = false;
        HistoryStatusMessage = string.Empty;
        HistoryEditMessage = string.Empty;
        InsertDateText = string.Empty;
        InsertOpenText = string.Empty;
        InsertHighText = string.Empty;
        InsertLowText = string.Empty;
        InsertCloseText = string.Empty;
        InsertVolumeText = string.Empty;
        DeleteHistoryFromSelectedCommand.NotifyCanExecuteChanged();
        SyncHistoryCommand.NotifyCanExecuteChanged();
        NotifyHistoryInlineCommands();
    }

    partial void OnIsAbnormalBarsFilterEnabledChanged(bool value)
    {
        ApplyHistoryFilter();
        UpdateHistoryOverlayState();
    }

    partial void OnSelectedRawHistoryRowChanged(HistoryGridRowViewModel? value)
    {
        if (_isSyncingHistorySelection) return;
        _isSyncingHistorySelection = true;
        try
        {
            if (value?.Day is { } day && !HasAmbiguousHistoryIdentity && !_hasLegacyRawIdentityMismatch)
            {
                var match = HistoryRows.FirstOrDefault(r => DateOnly.FromDateTime(r.Timestamp) == day);
                SelectedHistoryRow = match.Timestamp != default ? match : null;
            }
            else
            {
                SelectedHistoryRow = null;
            }
        }
        finally
        {
            _isSyncingHistorySelection = false;
        }
    }

    partial void OnSelectedHistoryRowChanged(CandleData? value)
    {
        if (_isSyncingHistorySelection) return;
        _isSyncingHistorySelection = true;
        try
        {
            if (value is { } candle)
            {
                var day = DateOnly.FromDateTime(candle.Timestamp);
                SelectedRawHistoryRow = RawHistoryRows.FirstOrDefault(r => r.Day == day);
            }
            else
            {
                SelectedRawHistoryRow = null;
            }
        }
        finally
        {
            _isSyncingHistorySelection = false;
        }
    }

    private Task LoadTickerCandlesAsync()
    {
        if (string.IsNullOrWhiteSpace(Symbol) || _isDisposed)
        {
            IsHistoryLoading = false;
            return Task.CompletedTask;
        }

        var cts = new CancellationTokenSource();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _historyLoadCts, cts);
        if (previous != null)
        {
            try { previous.Cancel(); } catch { }
            previous.Dispose();
        }

        int generation = ++_historyLoadGeneration;
        var loadSymbol = Symbol;
        return LoadTickerCandlesCoreAsync(loadSymbol, generation, cts.Token);
    }

    private async Task LoadTickerCandlesCoreAsync(string loadSymbol, int generation, CancellationToken ct)
    {
        IsHistoryLoading = true;
        try
        {
            IReadOnlyList<CandleData>? loadedCandles = null;
            TickerMetadata? loadedMeta = null;
            bool legacyFailed = false;

            if (_marketDataProvider != null)
            {
                try
                {
                    loadedCandles = await _marketDataProvider.GetTickersDataAsync(loadSymbol, TimeFrame.D1);
                    loadedMeta = await _marketDataProvider.GetMetadataAsync(loadSymbol);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    legacyFailed = true;
                    System.Diagnostics.Debug.WriteLine($"Failed to load candle data for {loadSymbol}: {ex.Message}");
                }
            }

            if (IsStaleOrDisposed(loadSymbol, generation, ct)) return;

            HistorySourceLoadResult rawResult;
            if (_historySourceReader == null)
            {
                rawResult = HistorySourceLoadResult.Unavailable();
            }
            else
            {
                try
                {
                    rawResult = await _historySourceReader.LoadDailySnapshotAsync(loadSymbol, ct)
                        ?? HistorySourceLoadResult.Unavailable();
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to load raw history snapshot for {loadSymbol}: {ex.Message}");
                    rawResult = HistorySourceLoadResult.Error(ex.Message);
                }
            }

            if (IsStaleOrDisposed(loadSymbol, generation, ct)) return;

            HistoryOwnershipClass ownership;
            try
            {
                ownership = await ResolveHistoryOwnershipAsync(loadSymbol, rawResult, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (IsStaleOrDisposed(loadSymbol, generation, ct)) return;

            await RunOnUiThreadAsync(() =>
            {
                if (IsStaleOrDisposed(loadSymbol, generation, ct)) return;

                if (_marketDataProvider != null)
                {
                    if (!legacyFailed && loadedCandles != null)
                    {
                        _candles = loadedCandles;
                        _metadata = loadedMeta ?? TickerMetadata.Unknown;

                        if (string.IsNullOrEmpty(_longText) && (_metadata.Long.HasValue || _metadata.EntryPrice.HasValue))
                        {
                            _longText = (_metadata.Long ?? _metadata.EntryPrice)!.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                            OnPropertyChanged(nameof(LongText));
                        }
                        if (string.IsNullOrEmpty(_exitLongText) && (_metadata.ExitLong.HasValue || _metadata.TargetPrice.HasValue))
                        {
                            _exitLongText = (_metadata.ExitLong ?? _metadata.TargetPrice)!.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                            OnPropertyChanged(nameof(ExitLongText));
                        }
                        if (string.IsNullOrEmpty(_stopLossLongText) && (_metadata.StopLossLong.HasValue || _metadata.StopLoss.HasValue))
                        {
                            _stopLossLongText = (_metadata.StopLossLong ?? _metadata.StopLoss)!.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                            OnPropertyChanged(nameof(StopLossLongText));
                        }
                        if (string.IsNullOrEmpty(_shortText) && _metadata.Short.HasValue)
                        {
                            _shortText = _metadata.Short.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                            OnPropertyChanged(nameof(ShortText));
                        }
                        if (string.IsNullOrEmpty(_exitShortText) && _metadata.ExitShort.HasValue)
                        {
                            _exitShortText = _metadata.ExitShort.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                            OnPropertyChanged(nameof(ExitShortText));
                        }
                        if (string.IsNullOrEmpty(_stopLossShortText) && _metadata.StopLossShort.HasValue)
                        {
                            _stopLossShortText = _metadata.StopLossShort.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                            OnPropertyChanged(nameof(StopLossShortText));
                        }
                    }
                    else
                    {
                        _candles = Array.Empty<CandleData>();
                    }

                    EvaluateSignals();
                    RefreshHistoryRows();
                }

                ApplyRawHistorySnapshot(rawResult, ownership);
            });
        }
        finally
        {
            if (!IsStaleOrDisposed(loadSymbol, generation, ct))
            {
                await RunOnUiThreadAsync(() =>
                {
                    if (!IsStaleOrDisposed(loadSymbol, generation, ct))
                    {
                        IsHistoryLoading = false;
                        UpdateHistoryOverlayState();
                        NotifyHistoryInlineCommands();
                    }
                });
            }
        }
    }

    private bool IsStaleOrDisposed(string loadSymbol, int generation, CancellationToken ct) =>
        _isDisposed
        || ct.IsCancellationRequested
        || generation != _historyLoadGeneration
        || !string.Equals(Symbol, loadSymbol, StringComparison.OrdinalIgnoreCase);

    private Task RunOnUiThreadAsync(Action action)
    {
        if (_dispatcherService != null && !_dispatcherService.CheckAccess())
        {
            return _dispatcherService.PostAsync(() =>
            {
                action();
                return Task.CompletedTask;
            });
        }

        action();
        return Task.CompletedTask;
    }

    private Task RunOnUiThreadAsync(Func<Task> asyncAction)
    {
        if (_dispatcherService != null && !_dispatcherService.CheckAccess())
        {
            return _dispatcherService.PostAsync(asyncAction);
        }

        return asyncAction();
    }

    private async Task<HistoryOwnershipClass> ResolveHistoryOwnershipAsync(
        string symbol,
        HistorySourceLoadResult rawResult,
        CancellationToken ct)
    {
        if (!TickerSymbol.TryCanonicalizeNonSynthetic(symbol, out string canonical) || !AttestedFileNames.IsPlain(canonical))
        {
            return HistoryOwnershipClass.Blocked;
        }

        bool hasFile = rawResult.Status is HistorySourceLoadStatus.Loaded or HistorySourceLoadStatus.Empty;

        if (_userSeriesRegistryReader != null)
        {
            IReadOnlyList<UserSeriesRegistryEntry> entries;
            try
            {
                entries = await _userSeriesRegistryReader.GetEntriesAsync(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                return HistoryOwnershipClass.Blocked;
            }

            bool isRegistered = entries.Any(e => string.Equals(e.Symbol, canonical, StringComparison.OrdinalIgnoreCase));
            if (isRegistered)
            {
                return (_historySourceReader != null && !hasFile)
                    ? HistoryOwnershipClass.Blocked
                    : HistoryOwnershipClass.UserOwned;
            }

            if (IsSymbolReserved(canonical))
            {
                return HistoryOwnershipClass.Blocked;
            }

            return rawResult.Status == HistorySourceLoadStatus.Blocked
                ? HistoryOwnershipClass.Blocked
                : HistoryOwnershipClass.Vendor;
        }

        if (_userSeriesGuard != null)
        {
            if (await _userSeriesGuard.IsUserSeriesAsync(canonical, ct))
            {
                return (_historySourceReader != null && !hasFile && IsSymbolReserved(canonical))
                    ? HistoryOwnershipClass.Blocked
                    : HistoryOwnershipClass.UserOwned;
            }
        }
        else if (IsSymbolReserved(canonical))
        {
            return HistoryOwnershipClass.Blocked;
        }

        return rawResult.Status == HistorySourceLoadStatus.Blocked
            ? HistoryOwnershipClass.Blocked
            : HistoryOwnershipClass.Vendor;
    }

    private void ApplyRawHistorySnapshot(HistorySourceLoadResult rawResult, HistoryOwnershipClass ownership)
    {
        ClearInsertInputs();
        HistoryEditMessage = string.Empty;
        HistoryOwnership = ownership;
        HistoryLoadStatus = ownership == HistoryOwnershipClass.Blocked && rawResult.Status is HistorySourceLoadStatus.NoData or HistorySourceLoadStatus.Empty or HistorySourceLoadStatus.Loaded
            ? HistorySourceLoadStatus.Blocked
            : rawResult.Status;

        CurrentRawSnapshot = rawResult.Snapshot;
        if (rawResult.Snapshot is { } snapshot && HistoryLoadStatus != HistorySourceLoadStatus.Blocked)
        {
            HistoryInvalidBarCount = snapshot.InvalidBarCount;
            HistoryNonMonotonicBarCount = snapshot.NonMonotonicBarCount;
            HistoryAmbiguousDayRowCount = snapshot.AmbiguousDayRowCount;
            HistoryAbnormalRowCount = snapshot.AbnormalRowCount;
            _hasLegacyRawIdentityMismatch = ComputeLegacyRawIdentityMismatch(snapshot, _candles);

            _allProjectedHistoryRows = snapshot.Rows
                .OrderByDescending(r => r.Day.HasValue)
                .ThenByDescending(r => r.Day)
                .ThenBy(r => r.SnapshotOrdinal)
                .Select(r =>
                {
                    var vmRow = new HistoryGridRowViewModel(r);
                    vmRow.DirtyStateChanged = OnInlineRowDirtyChanged;
                    return vmRow;
                })
                .ToList();
        }
        else
        {
            HistoryInvalidBarCount = 0;
            HistoryNonMonotonicBarCount = 0;
            HistoryAmbiguousDayRowCount = 0;
            HistoryAbnormalRowCount = 0;
            _hasLegacyRawIdentityMismatch = false;
            _allProjectedHistoryRows = new List<HistoryGridRowViewModel>();
        }

        ApplyHistoryFilter();
        UpdateHistoryOverlayState();
        OnPropertyChanged(nameof(HasAmbiguousHistoryIdentity));
        NotifyHistoryInlineCommands();
    }

    private void OnInlineRowDirtyChanged()
    {
        HistoryEditMessage = string.Empty;
        OnPropertyChanged(nameof(HasUnsavedHistoryChanges));
        SaveHistoryChangesCommand.NotifyCanExecuteChanged();
        RestoreHistoryCommand.NotifyCanExecuteChanged();
    }

    private void NotifyHistoryInlineCommands()
    {
        OnPropertyChanged(nameof(HasUnsavedHistoryChanges));
        OnPropertyChanged(nameof(HasSavedHistoryBackup));
        DeleteHistoryFromSelectedCommand.NotifyCanExecuteChanged();
        SyncHistoryCommand.NotifyCanExecuteChanged();
        RegenerateHistoryCommand.NotifyCanExecuteChanged();
        InsertHistoryRowCommand.NotifyCanExecuteChanged();
        SaveHistoryChangesCommand.NotifyCanExecuteChanged();
        RestoreHistoryCommand.NotifyCanExecuteChanged();
    }

    private static bool ComputeLegacyRawIdentityMismatch(HistorySourceSnapshot snapshot, IReadOnlyList<CandleData> legacyCandles)
    {
        if (snapshot.HasAmbiguousDays || snapshot.Rows.Any(r => !r.Day.HasValue))
        {
            return true;
        }

        if (snapshot.Rows.Count != legacyCandles.Count)
        {
            return true;
        }

        var rawDays = new HashSet<DateOnly>();
        foreach (var row in snapshot.Rows)
        {
            if (row.Day is { } d) rawDays.Add(d);
        }

        var legacyDays = new HashSet<DateOnly>();
        foreach (var candle in legacyCandles)
        {
            legacyDays.Add(DateOnly.FromDateTime(candle.Timestamp));
        }

        return !rawDays.SetEquals(legacyDays);
    }

    private void ApplyHistoryFilter()
    {
        HistoryGridRowViewModel? previousSelection = SelectedRawHistoryRow;
        RawHistoryRows.Clear();

        IEnumerable<HistoryGridRowViewModel> filtered = IsAbnormalBarsFilterEnabled
            ? _allProjectedHistoryRows.Where(r => r.IsAbnormal)
            : _allProjectedHistoryRows;

        foreach (var row in filtered)
        {
            RawHistoryRows.Add(row);
        }

        if (previousSelection != null)
        {
            HistoryGridRowViewModel? preserved = RawHistoryRows.FirstOrDefault(r => ReferenceEquals(r, previousSelection))
                ?? (previousSelection.IsInsertedRow
                    ? RawHistoryRows.FirstOrDefault(r => r.IsInsertedRow && r.Day == previousSelection.Day)
                    : RawHistoryRows.FirstOrDefault(r => !r.IsInsertedRow && r.SnapshotOrdinal == previousSelection.SnapshotOrdinal));
            if (preserved is null)
            {
                _isSyncingHistorySelection = true;
                try
                {
                    SelectedRawHistoryRow = null;
                    SelectedHistoryRow = null;
                }
                finally
                {
                    _isSyncingHistorySelection = false;
                }
            }
            else
            {
                SelectedRawHistoryRow = preserved;
            }
        }
    }

    private void UpdateHistoryOverlayState()
    {
        if (IsHistoryLoading || RawHistoryRows.Count > 0)
        {
            IsHistoryOverlayVisible = false;
            HistoryStatusMessage = string.Empty;
            return;
        }

        IsHistoryOverlayVisible = true;
        HistoryStatusMessage = HistoryLoadStatus switch
        {
            HistorySourceLoadStatus.Unavailable => ResolveLocalized("History_UnavailableMessage", "History inspection service is unavailable."),
            HistorySourceLoadStatus.Blocked => ResolveLocalized("History_BlockedMessage", "History access is blocked for this symbol."),
            HistorySourceLoadStatus.Error or HistorySourceLoadStatus.SourceChanged => ResolveLocalized("History_ReadErrorMessage", "Failed to read daily history data."),
            HistorySourceLoadStatus.Loaded when CurrentRawSnapshot?.Rows.Count > 0 && IsAbnormalBarsFilterEnabled
                => ResolveLocalized("History_NoAbnormalMatchesMessage", "No abnormal bars found."),
            _ => ResolveLocalized("History_NoDataMessage", "No time series data available for this ticker."),
        };
    }

    private static string ResolveLocalized(string key, string fallback) =>
        LocalizationManager.Instance.TryGet(key, out string? value) ? value : fallback;

    private static string FormatLocalized(string key, string fallbackFormat, params object[] args) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, ResolveLocalized(key, fallbackFormat), args);

    private static string FormatServiceError(HistoryCorrectionSaveResult result)
    {
        string detail = string.IsNullOrWhiteSpace(result.Message) ? result.ErrorCode.ToString() : result.Message;
        return result.ErrorCode switch
        {
            StorageBrokerErrorCode.AuthorityUnavailable => FormatLocalized(
                "History_Error_Service_AuthorityUnavailable",
                "Storage save authority is unavailable ({0}).",
                detail),
            StorageBrokerErrorCode.ConsentRequired => FormatLocalized(
                "History_Error_Service_ConsentRequired",
                "Elevated confirmation is required or canceled ({0}).",
                detail),
            StorageBrokerErrorCode.ValidationFailed => FormatLocalized(
                "History_Error_Service_ValidationFailed",
                "Validation failed: {0}",
                detail),
            StorageBrokerErrorCode.InvalidRequest => FormatLocalized(
                "History_Error_Service_InvalidRequest",
                "Invalid operation request: {0}",
                detail),
            _ => FormatLocalized(
                "History_Error_Service_Fallback",
                "Operation failed ({0}): {1}",
                result.ErrorCode,
                detail),
        };
    }

    /// <summary>Rebuilds HistoryRows from _candles, newest date first (History tab display order).</summary>
    private void RefreshHistoryRows()
    {
        SelectedHistoryRow = null;
        HistoryRows.Clear();
        foreach (var candle in _candles.OrderByDescending(c => c.Timestamp))
        {
            HistoryRows.Add(candle);
        }
        OnPropertyChanged(nameof(HasHistoryData));
    }

    private bool CanDeleteHistoryFromSelected()
    {
        if (_isDisposed || IsHistoryLoading || IsHistoryRegenerating || IsHistoryCorrecting)
        {
            return false;
        }

        if (SelectedRawHistoryRow?.IsInsertedRow == true)
        {
            return true;
        }

        if (IsAbnormalBarsFilterEnabled || HasAmbiguousHistoryIdentity || _hasLegacyRawIdentityMismatch)
        {
            return false;
        }

        if (CurrentRawSnapshot != null)
        {
            return SelectedRawHistoryRow?.Day is not null;
        }

        return SelectedHistoryRow.HasValue;
    }

    /// <summary>
    /// Deletes the selected History row and every newer row for the current symbol, preserving
    /// time-series continuity (only the contiguous tail is ever removed). Requires user
    /// confirmation since this permanently rewrites the underlying Parquet file.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteHistoryFromSelected))]
    private async Task DeleteHistoryFromSelectedAsync()
    {
        if (_isDisposed || IsHistoryLoading || IsHistoryRegenerating || IsHistoryCorrecting || string.IsNullOrWhiteSpace(Symbol))
        {
            return;
        }

        if (SelectedRawHistoryRow is { IsInsertedRow: true } insertedRow)
        {
            _allProjectedHistoryRows.Remove(insertedRow);
            _isSyncingHistorySelection = true;
            try
            {
                SelectedRawHistoryRow = null;
                SelectedHistoryRow = null;
            }
            finally
            {
                _isSyncingHistorySelection = false;
            }

            ApplyHistoryFilter();
            UpdateHistoryOverlayState();
            HistoryEditMessage = string.Empty;
            NotifyHistoryInlineCommands();
            return;
        }

        if (IsAbnormalBarsFilterEnabled || HasAmbiguousHistoryIdentity || _hasLegacyRawIdentityMismatch)
        {
            return;
        }

        DateTime cutoff;
        int countToDelete;
        if (CurrentRawSnapshot != null)
        {
            if (SelectedRawHistoryRow?.Day is not { } selectedDay) return;
            cutoff = SelectedRawHistoryRow.Source.OriginalTimestamp ?? selectedDay.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            countToDelete = CurrentRawSnapshot.Rows.Count(r => r.Day.HasValue && r.Day.Value >= selectedDay);
        }
        else
        {
            if (!SelectedHistoryRow.HasValue) return;
            cutoff = SelectedHistoryRow.Value.Timestamp;
            countToDelete = HistoryRows.Count(r => r.Timestamp >= cutoff);
        }

        var symbol = Symbol;
        if (countToDelete == 0) return;

        // An imported user series keeps exactly the bars the owner imported: a cut would be permanent, because the vendor sync never refills a user series.
        if (_userSeriesGuard != null && _dialogService != null && await _userSeriesGuard.IsUserSeriesAsync(symbol))
        {
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["History_ConfirmDelete_Title"],
                string.Format(LocalizationManager.Instance["History_DeleteBlockedUserSeries"], symbol));
            return;
        }

        if (HistoryOwnership != HistoryOwnershipClass.Vendor)
        {
            return;
        }

        if (_dialogService == null)
        {
            // Fail-safe: never delete without an explicit user confirmation.
            System.Diagnostics.Debug.WriteLine("DeleteHistoryFromSelectedAsync aborted: DialogService unavailable for confirmation.");
            return;
        }

        var confirmed = await _dialogService.ShowConfirmationAsync(
            LocalizationManager.Instance["History_ConfirmDelete_Title"],
            string.Format(LocalizationManager.Instance["History_ConfirmDelete_Message"], countToDelete, symbol, cutoff));
        if (!confirmed || _isDisposed) return;

        if (_marketDataProvider == null) return;

        try
        {
            await _marketDataProvider.DeleteTickerDataFromDateAsync(symbol, cutoff);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to delete history for {symbol}: {ex.Message}");
            return;
        }

        if (_isDisposed) return;

        await LoadTickerCandlesAsync();
        if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase)) return;

        // Notify any view currently displaying this symbol (main chart, watchlist row) to refresh.
        WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage(symbol));
    }

    private bool CanSyncHistory() =>
        !_isDisposed
        && !IsHistoryLoading
        && !IsHistoryRegenerating
        && !IsHistoryCorrecting
        && !string.IsNullOrWhiteSpace(Symbol)
        && HistoryOwnership == HistoryOwnershipClass.Vendor
        && !IsSymbolReserved(Symbol);

    /// <summary>
    /// Runs the shared "Sync Progress" flow (same window used by the chart's "Sync Symbol" action)
    /// for the currently displayed symbol, then reloads the History tab and notifies other views.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSyncHistory))]
    private Task SyncHistoryAsync()
    {
        if (_isDisposed || string.IsNullOrWhiteSpace(Symbol) || _tickerSyncService == null || !CanSyncHistory()) return Task.CompletedTask;

        var symbol = Symbol;
        return _tickerSyncService.SyncSingleTickerAsync(symbol, async () =>
        {
            // Guard against "Ghost" updates: the Sync Progress window can outlive this dialog or the symbol may have changed.
            if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase)) return;
            if (_userSeriesGuard != null && await _userSeriesGuard.IsUserSeriesAsync(symbol)) return;
            if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase)) return;

            await LoadTickerCandlesAsync();
            if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase)) return;
            WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage(symbol));
        });
    }

    private bool CanRegenerateHistory() =>
        !_isDisposed
        && !IsHistoryLoading
        && !IsHistoryRegenerating
        && !IsHistoryCorrecting
        && !string.IsNullOrWhiteSpace(Symbol)
        && HistoryOwnership is HistoryOwnershipClass.Vendor or HistoryOwnershipClass.UserOwned
        && HistoryLoadStatus == HistorySourceLoadStatus.Loaded
        && CurrentRawSnapshot is { Rows.Count: > 0 } snap
        && snap.AbnormalRowCount == 0
        && !snap.HasAmbiguousDays
        && !HasAmbiguousHistoryIdentity
        && (_historyRegenerationService?.HasSupportedWriteAuthority() ?? false);

    [RelayCommand(CanExecute = nameof(CanRegenerateHistory))]
    private async Task RegenerateHistoryAsync()
    {
        if (!CanRegenerateHistory() || _historyRegenerationService == null || _dialogService == null)
        {
            return;
        }

        string symbol = Symbol;
        HistorySourceSnapshot snapshot = CurrentRawSnapshot!;
        int loadGeneration = _historyLoadGeneration;
        DateOnly latestDay = snapshot.Rows.Where(r => r.Day.HasValue).Max(r => r.Day!.Value);

        bool confirmed = await _dialogService.ShowConfirmationAsync(
            LocalizationManager.Instance["History_Regenerate_ConfirmTitle"],
            string.Format(
                LocalizationManager.Instance["History_Regenerate_ConfirmMessage"],
                symbol,
                snapshot.Rows.Count,
                latestDay));
        if (!confirmed || _isDisposed || loadGeneration != _historyLoadGeneration || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var regenCts = new CancellationTokenSource();
        CancellationTokenSource? prevCts = Interlocked.Exchange(ref _historyRegenerationCts, regenCts);
        if (prevCts != null)
        {
            try { prevCts.Cancel(); } catch { }
            prevCts.Dispose();
        }

        IsHistoryRegenerating = true;
        try
        {
            HistoryRegenerationResult result = await _historyRegenerationService.RegenerateAsync(
                symbol,
                snapshot.Sha256Digest,
                regenCts.Token).ConfigureAwait(false);

            if (_isDisposed || regenCts.IsCancellationRequested || loadGeneration != _historyLoadGeneration || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!result.Succeeded)
            {
                await RunOnUiThreadAsync(async () =>
                {
                    if (!_isDisposed && _dialogService != null)
                    {
                        await _dialogService.ShowAlertAsync(
                            LocalizationManager.Instance["History_Regenerate_FailedTitle"],
                            result.ErrorMessage ?? result.Status.ToString());
                    }
                });
                return;
            }

            await RunOnUiThreadAsync(async () =>
            {
                if (_isDisposed || loadGeneration != _historyLoadGeneration || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                Task reloadTask = LoadTickerCandlesAsync();
                int reloadGeneration = _historyLoadGeneration;
                await reloadTask;
                if (_isDisposed || reloadGeneration != _historyLoadGeneration || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage(symbol));
            });
        }
        catch (OperationCanceledException)
        {
            // Dialog closed or symbol changed while regenerating; ignore stale completion cleanly.
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _historyRegenerationCts, null, regenCts), regenCts))
            {
                regenCts.Dispose();
            }

            await RunOnUiThreadAsync(() =>
            {
                IsHistoryRegenerating = false;
                NotifyHistoryInlineCommands();
            });
        }
    }

    private bool CanModifyInlineHistory() =>
        !_isDisposed
        && !IsHistoryLoading
        && !IsHistoryRegenerating
        && !IsHistoryCorrecting
        && !string.IsNullOrWhiteSpace(Symbol)
        && HistoryOwnership is HistoryOwnershipClass.Vendor or HistoryOwnershipClass.UserOwned
        && HistoryLoadStatus != HistorySourceLoadStatus.Blocked
        && !HasAmbiguousHistoryIdentity
        && (_historyCorrectionTransactionService?.CanSaveLocallyOrManaged() ?? false);

    private bool HasPendingInsertStripInput() =>
        !string.IsNullOrWhiteSpace(InsertDateText)
        || !string.IsNullOrWhiteSpace(InsertOpenText)
        || !string.IsNullOrWhiteSpace(InsertHighText)
        || !string.IsNullOrWhiteSpace(InsertLowText)
        || !string.IsNullOrWhiteSpace(InsertCloseText);

    private bool CanInsertHistoryRow() => CanModifyInlineHistory();

    private bool CanSaveHistoryChanges() =>
        CanModifyInlineHistory()
        && (HasUnsavedHistoryChanges || HasPendingInsertStripInput());

    private bool CanRestoreHistory() =>
        !_isDisposed
        && !IsHistoryLoading
        && !IsHistoryRegenerating
        && !IsHistoryCorrecting
        && !string.IsNullOrWhiteSpace(Symbol)
        && HistoryOwnership is HistoryOwnershipClass.Vendor or HistoryOwnershipClass.UserOwned
        && (HasUnsavedHistoryChanges || HasSavedHistoryBackup);

    [RelayCommand(CanExecute = nameof(CanInsertHistoryRow))]
    private void InsertHistoryRow()
    {
        if (!TryApplyInsertStripIntoRows(out string? err))
        {
            HistoryEditMessage = err ?? ResolveLocalized("History_Error_InvalidRowInput", "Invalid row input.");
            return;
        }

        HistoryEditMessage = string.Empty;
        ApplyHistoryFilter();
        UpdateHistoryOverlayState();
        NotifyHistoryInlineCommands();
    }

    [RelayCommand(CanExecute = nameof(CanSaveHistoryChanges))]
    private async Task SaveHistoryChangesAsync()
    {
        if (!CanSaveHistoryChanges() || _historyCorrectionTransactionService == null)
        {
            return;
        }

        HistoryEditMessage = string.Empty;

        // If user filled the Insert strip and clicked Save directly, stage that row first cleanly.
        if (HasPendingInsertStripInput())
        {
            if (!TryApplyInsertStripIntoRows(out string? insertErr))
            {
                HistoryEditMessage = insertErr ?? ResolveLocalized("History_Error_InvalidRowInput", "Invalid row input.");
                return;
            }
            ApplyHistoryFilter();
            UpdateHistoryOverlayState();
        }

        var edits = new List<HistoryInlineRowEdit>();
        foreach (HistoryGridRowViewModel row in _allProjectedHistoryRows)
        {
            if (!row.IsModified) continue;
            if (!row.TryBuildInlineEdit(out HistoryInlineRowEdit? edit, out string? err))
            {
                HistoryEditMessage = err ?? ResolveLocalized("History_Error_InvalidCellValue", "Invalid cell value.");
                return;
            }
            if (edit is not null)
            {
                edits.Add(edit);
            }
        }

        if (edits.Count == 0)
        {
            HistoryEditMessage = ResolveLocalized("History_Error_NoChangesToSave", "No changed values to save.");
            return;
        }

        string symbol = Symbol;
        IsHistoryCorrecting = true;
        try
        {
            HistoryCorrectionSaveResult result = await _historyCorrectionTransactionService
                .SaveInlineEditsAsync(symbol, edits)
                .ConfigureAwait(false);

            if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!result.Succeeded)
            {
                await RunOnUiThreadAsync(() =>
                {
                    HistoryEditMessage = FormatServiceError(result);
                });
                return;
            }

            await RunOnUiThreadAsync(async () =>
            {
                if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                HistoryEditMessage = string.Empty;
                await LoadTickerCandlesAsync();
                if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                NotifyHistoryInlineCommands();
                WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage(symbol));
            });
        }
        finally
        {
            await RunOnUiThreadAsync(() =>
            {
                IsHistoryCorrecting = false;
                NotifyHistoryInlineCommands();
            });
        }
    }

    [RelayCommand(CanExecute = nameof(CanRestoreHistory))]
    private async Task RestoreHistoryAsync()
    {
        if (!CanRestoreHistory())
        {
            return;
        }

        string symbol = Symbol;
        HistoryEditMessage = string.Empty;

        // First undo unsaved inline grid edits if any are pending; otherwise restore the pre-save disk backup.
        if (HasUnsavedHistoryChanges)
        {
            ClearInsertInputs();
            await LoadTickerCandlesAsync();
            NotifyHistoryInlineCommands();
            return;
        }

        if (_historyCorrectionTransactionService == null || !HasSavedHistoryBackup)
        {
            return;
        }

        IsHistoryCorrecting = true;
        try
        {
            HistoryCorrectionSaveResult result = await _historyCorrectionTransactionService
                .RestoreBackupAsync(symbol)
                .ConfigureAwait(false);

            if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!result.Succeeded)
            {
                await RunOnUiThreadAsync(() =>
                {
                    HistoryEditMessage = FormatServiceError(result);
                });
                return;
            }

            await RunOnUiThreadAsync(async () =>
            {
                if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                HistoryEditMessage = string.Empty;
                await LoadTickerCandlesAsync();
                if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                NotifyHistoryInlineCommands();
                WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage(symbol));
            });
        }
        finally
        {
            await RunOnUiThreadAsync(() =>
            {
                IsHistoryCorrecting = false;
                NotifyHistoryInlineCommands();
            });
        }
    }

    private bool TryApplyInsertStripIntoRows(out string? error)
    {
        string dateClean = InsertDateText.Trim();
        if (string.IsNullOrEmpty(dateClean)
            || UserSeriesCellParser.HasTimePart(dateClean)
            || !UserSeriesCellParser.TryParseDate(dateClean, out DateTime parsedDt)
            || !UserSeriesCellParser.IsInRange(parsedDt))
        {
            error = FormatLocalized("History_Error_InvalidDateFormat", "Invalid date '{0}'. Use yyyy-MM-dd (e.g. 2024-01-05).", InsertDateText);
            return false;
        }

        if (!HistoryGridRowViewModel.TryParseEditablePrice(InsertOpenText, out decimal o, out string? oErr))
        {
            error = $"{ResolveLocalized("Col_Open", "Open")}: {oErr}";
            return false;
        }
        if (!HistoryGridRowViewModel.TryParseEditablePrice(InsertHighText, out decimal h, out string? hErr))
        {
            error = $"{ResolveLocalized("Col_High", "High")}: {hErr}";
            return false;
        }
        if (!HistoryGridRowViewModel.TryParseEditablePrice(InsertLowText, out decimal l, out string? lErr))
        {
            error = $"{ResolveLocalized("Col_Low", "Low")}: {lErr}";
            return false;
        }
        if (!HistoryGridRowViewModel.TryParseEditablePrice(InsertCloseText, out decimal c, out string? cErr))
        {
            error = $"{ResolveLocalized("Col_Close", "Close")}: {cErr}";
            return false;
        }
        if (!HistoryGridRowViewModel.TryParseEditableVolume(InsertVolumeText, allowEmptyAsZero: true, out long v, out string? vErr))
        {
            error = $"{ResolveLocalized("Col_Volume", "Volume")}: {vErr}";
            return false;
        }

        var day = DateOnly.FromDateTime(parsedDt);
        HistoryGridRowViewModel? existing = _allProjectedHistoryRows.FirstOrDefault(r => r.Day == day);
        if (existing is not null)
        {
            existing.ApplyInsertedValues(o, h, l, c, v);
        }
        else
        {
            var inserted = HistoryGridRowViewModel.CreateInserted(day, o, h, l, c, v);
            inserted.DirtyStateChanged = OnInlineRowDirtyChanged;
            _allProjectedHistoryRows.Add(inserted);
            _allProjectedHistoryRows = _allProjectedHistoryRows
                .OrderByDescending(r => r.Day.HasValue)
                .ThenByDescending(r => r.Day)
                .ThenBy(r => r.SnapshotOrdinal)
                .ToList();
        }

        ClearInsertInputs();
        error = null;
        return true;
    }

    private void ClearInsertInputs()
    {
        InsertDateText = string.Empty;
        InsertOpenText = string.Empty;
        InsertHighText = string.Empty;
        InsertLowText = string.Empty;
        InsertCloseText = string.Empty;
        InsertVolumeText = string.Empty;
    }

    private async Task LoadAvailableTickersAsync()
    {
        try
        {
            if (_marketDataProvider != null)
            {
                var tickers = await _marketDataProvider.GetAvailableTickersAsync();
                if (tickers != null)
                {
                    AvailableTickers.Clear();
                    foreach (var t in tickers.OrderBy(x => x))
                        AvailableTickers.Add(t);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load available tickers for Dashboard: {ex.Message}");
        }
    }

    /// <summary>
    /// Saves the draft AND/OR tree (<see cref="IndicatorRegistrationViewModel.ConditionTree"/>) as a signal set and empties the draft. A draft without an enabled
    /// condition saves nothing.
    /// </summary>
    [RelayCommand]
    private void BundleConditions()
    {
        ScreenerConditionGroup tree = IndicatorRegistrationViewModel.ConditionTree.Build();
        if (!ScreenerConditionTreeEvaluator.HasActiveLeaf(tree)) return;

        string bundleName = string.IsNullOrWhiteSpace(NewBundleName)
            ? $"Condition Set {BundledConditions.Count + 1}"
            : NewBundleName.Trim();

        SignalTargetType targetType = SelectedTargetForBundleOption?.Type ?? SignalTargetType.Long;
        var bundle = new BundledSignalCondition(bundleName, targetType);
        SignalBundleStructure.Store(bundle, tree);
        BundledConditions.Add(bundle);

        IndicatorRegistrationViewModel.RegisteredEntries.Clear();
        NewBundleName = $"Condition Set {BundledConditions.Count + 1}";

        EvaluateSignals();
    }

    [RelayCommand]
    private void RemoveBundle(BundledSignalCondition? bundle)
    {
        if (bundle != null)
        {
            BundledConditions.Remove(bundle);
            EvaluateSignals();
        }
    }

    [RelayCommand]
    private void EditBundle(BundledSignalCondition? bundle)
    {
        if (bundle == null) return;

        // The set returns to the draft as a whole; one that cannot be loaded (unreadable structure, over the limits) stays registered and the draft is left as it is.
        if (SignalBundleStructure.ToTree(bundle) is not { } tree)
        {
            IndicatorRegistrationViewModel.ToastService?.ShowNotification(ScreenerUnavailableText.Format(ScreenerUnavailableReason.ConditionLimit, null));
            return;
        }

        if (!IndicatorRegistrationViewModel.LoadConditionTree(tree)) return;

        var firstCond = bundle.Conditions?.FirstOrDefault();
        if (firstCond?.LeftHand != null)
        {
            var allGroup = IndicatorRegistrationViewModel.NavGroups.FirstOrDefault(g => g.IsAllFilters);
            if (allGroup != null)
            {
                IndicatorRegistrationViewModel.SelectedGroupItem = allGroup;
            }

            var indType = firstCond.LeftHand.IndicatorType;
            var match = IndicatorRegistrationViewModel.FilteredIndicators.FirstOrDefault(i => i.IndicatorType == indType);
            if (match != null)
            {
                IndicatorRegistrationViewModel.SelectedIndicator = match;
            }
        }

        NewBundleName = bundle.Name;
        if (bundle.TargetType != SignalTargetType.None)
        {
            SelectedTargetForBundleOption = BundleTargetOptions.FirstOrDefault(o => o.Type == bundle.TargetType) ?? SelectedTargetForBundleOption;
        }

        BundledConditions.Remove(bundle);
        EvaluateSignals();
    }

    /// <summary>
    /// Starts the evaluation of the saved bundles for <see cref="Symbol"/>; a running one is cancelled and its result is never applied. The statuses keep their previous text
    /// until the result arrives (<see cref="PendingEvaluation"/>).
    /// </summary>
    public void EvaluateSignals()
    {
        CancelEvaluation();
        int generation = ++_evaluationGeneration;
        UpdateMatrixColumns();

        if (_isDisposed || _signalEvaluator is null || BundledConditions.Count == 0)
        {
            PendingEvaluation = Task.CompletedTask;
            return;
        }

        var cts = new CancellationTokenSource();
        _evaluationCts = cts;
        List<BundledSignalCondition> bundles = BundledConditions.ToList();
        List<IScreeningCondition> conditions = bundles.Select(bundle => (IScreeningCondition)SignalBundleConditions.From(bundle)).ToList();
        PendingEvaluation = RunEvaluationAsync(_signalEvaluator, generation, Symbol, bundles, conditions, cts.Token);
    }

    // A running evaluation keeps its token, which stays cancelled after the source is disposed.
    private void CancelEvaluation()
    {
        CancellationTokenSource? previous = Interlocked.Exchange(ref _evaluationCts, null);
        previous?.Cancel();
        previous?.Dispose();
    }

    private async Task RunEvaluationAsync(
        ISignalBundleEvaluator evaluator,
        int generation,
        string symbol,
        List<BundledSignalCondition> bundles,
        List<IScreeningCondition> conditions,
        CancellationToken ct)
    {
        IReadOnlyList<SignalOutcome> outcomes;
        try
        {
            outcomes = await Task.Run(() => evaluator.EvaluateAsync(symbol, conditions, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to evaluate the signals of {symbol}: {ex.Message}");
            outcomes = bundles.Select(_ => SignalOutcome.NotEvaluated(ScreenerUnavailableReason.EvaluationFailed)).ToList();
        }

        if (_isDisposed || generation != _evaluationGeneration || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase)) return;

        for (int i = 0; i < bundles.Count && i < outcomes.Count; i++)
        {
            SignalOutcome outcome = outcomes[i];
            bundles[i].IsHit = outcome.IsHit;
            bundles[i].StatusText = outcome.Unavailable is not null ? "-" : outcome.IsHit ? "True" : "False";
            bundles[i].StatusReason = outcome.Unavailable is { } reason ? ScreenerUnavailableText.Format(reason, outcome.Argument) : null;
        }

        ApplySignalFlags();
    }

    /// <summary>
    /// Sets the flag of every target that has a bundle to "any of its bundles is met" and selects the first met target, without letting that selection reset the other flags.
    /// A target without a bundle keeps the value the user chose.
    /// </summary>
    private void ApplySignalFlags()
    {
        SignalTargetOption? firstHit = null;
        foreach (SignalTargetOption target in BundleTargetOptions)
        {
            List<BundledSignalCondition> ofTarget = BundledConditions.Where(b => b.TargetType == target.Type).ToList();
            if (ofTarget.Count == 0) continue;

            bool isHit = ofTarget.Any(b => b.IsHit);
            SetFlag(target.Type, isHit);
            if (isHit) firstHit ??= SignalOptions.FirstOrDefault(o => o.Type == target.Type);
        }

        if (firstHit is not null)
        {
            _isApplyingSignalFlags = true;
            try
            {
                SelectedSignalOption = firstHit;
            }
            finally
            {
                _isApplyingSignalFlags = false;
            }
        }

        UpdateMatrixColumns();
    }

    private void SetFlag(SignalTargetType target, bool value)
    {
        switch (target)
        {
            case SignalTargetType.Long: IsLong = value; break;
            case SignalTargetType.ExitLong: IsTPLong = value; break;
            case SignalTargetType.StopLossLong: IsSLLong = value; break;
            case SignalTargetType.Short: IsShort = value; break;
            case SignalTargetType.ExitShort: IsTPShort = value; break;
            case SignalTargetType.StopLossShort: IsSLShort = value; break;
        }
    }

    private void UpdateMatrixColumns()
    {
        foreach (var col in MatrixColumns)
        {
            col.FlagState = col.TargetType switch
            {
                SignalTargetType.Long => IsLong,
                SignalTargetType.ExitLong => IsTPLong,
                SignalTargetType.StopLossLong => IsSLLong,
                SignalTargetType.Short => IsShort,
                SignalTargetType.ExitShort => IsTPShort,
                SignalTargetType.StopLossShort => IsSLShort,
                _ => null
            };

            col.Bundles.Clear();
            foreach (var bundle in BundledConditions.Where(b => b.TargetType == col.TargetType))
            {
                col.Bundles.Add(bundle);
            }
        }
    }

    /// <summary>
    /// Persists this dialog's fields to Symbol (the currently displayed ticker, which may differ
    /// from Ticker when the user has changed the symbol via the Symbol input). Notes is no longer
    /// editable from the Dashboard (that field is now an auto-derived preview of the Notes tab's
    /// latest article, maintained by TickerMetadataNotesCacheSynchronizer), so its current value
    /// is read back and passed through unchanged to avoid clobbering that cache.
    /// </summary>
    private async Task<bool> PersistStrategyAsync()
    {
        string symbol = Symbol;
        var existingNotes = UserStrategyMetadataRepository.Instance.GetStrategy(symbol)?.Notes;

        UserStrategyMetadataRepository.Instance.SaveStrategy(
            symbol,
            Long,
            ExitLong,
            StopLossLong,
            Short,
            ExitShort,
            StopLossShort,
            existingNotes,
            IsLong,
            IsTPLong,
            IsSLLong,
            IsShort,
            IsTPShort,
            IsSLShort,
            Reminder ?? string.Empty);

        // An awaited save: the cache update alone is never proof of disk publication. Only the newest request may clear or set the dirty state.
        int sequence = ++_bundlesSaveSequence;
        try
        {
            await UserStrategyMetadataRepository.Instance.SaveSignalBundlesAsync(symbol, BundledConditions.ToList());
        }
        catch (SignalBundlesSaveException ex)
        {
            if (!_isDisposed && sequence == _bundlesSaveSequence)
            {
                BundlesSaveFailedText = LocalizationManager.Instance[ex.Failure == SignalBundlesSaveFailure.StoredFileUnreadable ? "Dashboard_BundlesSaveBlocked" : "Dashboard_BundlesSaveFailed"];
                IsBundlesSaveFailed = true;
            }
            return false;
        }

        if (!_isDisposed && sequence == _bundlesSaveSequence)
        {
            IsBundlesSaveFailed = false;
            BundlesSaveFailedText = string.Empty;
        }
        return true;
    }

    [RelayCommand(CanExecute = nameof(IsStrategyLoaded))]
    private async Task SaveAsync()
    {
        if (_isDisposed || !IsStrategyLoaded) return;

        if (!await PersistWithEvaluationAsync()) return;
        if (_isDisposed) return;

        OnApplyCallback?.Invoke();
        CloseAction?.Invoke(true);
    }

    [RelayCommand(CanExecute = nameof(IsStrategyLoaded))]
    private async Task ApplyAsync()
    {
        if (_isDisposed || !IsStrategyLoaded) return;

        if (!await PersistWithEvaluationAsync()) return;
        if (_isDisposed) return;

        OnApplyCallback?.Invoke();
    }

    /// <summary>Saves the kept edit again after a failed save; the dialog stays open.</summary>
    [RelayCommand(CanExecute = nameof(CanRetrySave))]
    private async Task RetrySaveAsync()
    {
        if (_isDisposed || !IsStrategyLoaded) return;

        if (!await PersistWithEvaluationAsync()) return;
        if (_isDisposed) return;

        OnApplyCallback?.Invoke();
    }

    private bool CanRetrySave() => IsBundlesSaveFailed && IsStrategyLoaded;

    /// <summary>
    /// Saves what the dialog shows now, then, if an evaluation is running, waits for it and saves its statuses and flags too. The first save is not delayed: the symbol can
    /// change while waiting, which replaces the fields on screen. False when a signal-bundle save did not reach the disk.
    /// </summary>
    private async Task<bool> PersistWithEvaluationAsync()
    {
        if (!await PersistStrategyAsync()) return false;

        Task pending = PendingEvaluation;
        if (pending.IsCompleted) return true;

        string symbol = Symbol;
        await pending;
        if (_isDisposed || !string.Equals(Symbol, symbol, StringComparison.OrdinalIgnoreCase)) return true;
        return await PersistStrategyAsync();
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseAction?.Invoke(false);
    }

    /// <summary>
    /// Unregisters this instance from the messenger to prevent "Ghost" Sync updates
    /// or re-broadcasts after the dialog has been closed. Also flips <see cref="_isDisposed"/>
    /// so any in-flight async command (Delete, Sync) stops mutating state once resumed.
    /// </summary>
    public void Dispose()
    {
        _isDisposed = true;
        LocalizationManager.Instance.LocaleChanged -= OnLocaleChanged;
        CancellationTokenSource? historyCts = Interlocked.Exchange(ref _historyLoadCts, null);
        if (historyCts != null)
        {
            try { historyCts.Cancel(); } catch { }
            historyCts.Dispose();
        }
        CancellationTokenSource? regenCts = Interlocked.Exchange(ref _historyRegenerationCts, null);
        if (regenCts != null)
        {
            try { regenCts.Cancel(); } catch { }
            regenCts.Dispose();
        }
        CancelEvaluation();
        WeakReferenceMessenger.Default.Unregister<TickerSelectedMessage>(this);
    }
}
