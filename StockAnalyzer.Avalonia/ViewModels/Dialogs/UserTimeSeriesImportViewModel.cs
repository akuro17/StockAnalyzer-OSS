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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>The states of the Import Time Series dialog. Any event a state does not list is ignored.</summary>
public enum UserTimeSeriesImportState
{
    /// <summary>Opened; no usable file yet.</summary>
    Idle,

    /// <summary>A file is read and its table is shown; it is not checked for the current inputs.</summary>
    Loaded,

    /// <summary>The plan is being made (nothing is written).</summary>
    Checking,

    /// <summary>The plan of the current inputs can be applied: Save is available.</summary>
    Checked,

    /// <summary>The import runs (it can be cancelled until the daily file is replaced).</summary>
    Saving,

    /// <summary>The bars are stored (<see cref="UserTimeSeriesImportViewModel.Result"/> tells whether the registry needed a second try); the dialog closes.</summary>
    Saved,
}

/// <summary>What the dialog hands back when it closes after a stored import.</summary>
public sealed record UserSeriesImportDialogResult(string Symbol, UserSeriesImportResult Import)
{
    /// <summary>True when the bars are stored but the metadata or the registry needs another try.</summary>
    public bool HasWarning => Import.Status is UserSeriesImportStatus.SucceededMetadataFailed or UserSeriesImportStatus.SucceededRegistryFailed;
}

/// <summary>
/// One entry of a column heading list: the zero-based column of the file (null for "none" and for the start-date entry) and the label shown for it.
/// <paramref name="IsStartDate"/> marks the entry of the Date heading that generates the dates from a start date instead of reading a column.
/// </summary>
public sealed record UserSeriesColumnChoice(int? Index, string Label, bool IsStartDate = false);

/// <summary>
/// The Import Time Series dialog: one panel with the file name, the file, a table whose headings choose the columns, and a footer that names the first problem.
/// It reads the file with <see cref="IUserSeriesImportParser"/>, shows the first rows with <see cref="UserSeriesTablePreview"/>, plans with
/// <see cref="IUserSeriesImportService.PreviewAsync"/> (nothing is written) and stores with <see cref="IUserSeriesImportService.ImportAsync"/> using the fingerprint of the plan.
/// It holds no Avalonia type; the file is chosen through <see cref="IDialogService.ShowOpenFileDialogAsync(string, string[]?)"/> and handed over as a path.
/// </summary>
public partial class UserTimeSeriesImportViewModel : ViewModelBase, IDisposable
{
    /// <summary>The extensions the file chooser offers for a time-series file (the parser reads exactly these layouts).</summary>
    internal static readonly string[] TimeSeriesFileExtensions = { "csv", "tsv", "txt", "json" };

    // File-level reasons after which no table can be shown: the dialog goes back to Idle with the reason in the footer.
    private static readonly UserSeriesErrorCode[] UnusableFileCodes =
    {
        UserSeriesErrorCode.FormatUnknown, UserSeriesErrorCode.ImportSizeExceeded, UserSeriesErrorCode.EncodingInvalid,
        UserSeriesErrorCode.CsvMalformed, UserSeriesErrorCode.JsonMalformed,
    };

    private readonly IUserSeriesImportService _service;
    private readonly IUserSeriesImportParser _parser;
    private readonly IDialogService _dialogService;
    private readonly StorageFeatureGate _storageGate;
    private readonly ILogger<UserTimeSeriesImportViewModel> _logger;
    private readonly TimeProvider _time;

    private byte[]? _bytes;
    private UserSeriesFileFormat _format;
    private bool _hasHeader;
    private UserSeriesRawTable? _raw;
    private int? _detectedDateColumn;
    private UserSeriesParseResult? _parsed;
    private UserSeriesImportPlan? _plan;
    private string? _readError;
    private IReadOnlyList<string> _planProblems = Array.Empty<string>();
    private CancellationTokenSource? _runCts;
    private bool _isDisposed;
    private bool _suppressChangeHandling;
    private bool _isReading;
    private int _readVersion;

    /// <param name="time">The clock that gives "today" for the default start date.</param>
    public UserTimeSeriesImportViewModel(
        IUserSeriesImportService service,
        IUserSeriesImportParser parser,
        IDialogService dialogService,
        ILogger<UserTimeSeriesImportViewModel>? logger = null,
        IDataStorageState? dataStorageState = null,
        TimeProvider? time = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _logger = logger ?? NullLogger<UserTimeSeriesImportViewModel>.Instance;
        _storageGate = new StorageFeatureGate(dataStorageState);
        _time = time ?? TimeProvider.System;
        _startDate = _time.GetLocalNow().Date;
        RebuildFooter();
    }

    // ---- state -------------------------------------------------------------------------------------------------------

    private UserTimeSeriesImportState _state = UserTimeSeriesImportState.Idle;

    /// <summary>The state of the dialog.</summary>
    public UserTimeSeriesImportState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(HasFile));
            OnPropertyChanged(nameof(IsJson));
            OnPropertyChanged(nameof(AreColumnsChosen));
            OnPropertyChanged(nameof(CanEditDate));
            OnPropertyChanged(nameof(CanEditInputs));
            OnPropertyChanged(nameof(CanEditColumns));
            RaiseCommandStates();
        }
    }

    /// <summary>True while the plan is made or the import runs.</summary>
    public bool IsBusy => State is UserTimeSeriesImportState.Checking or UserTimeSeriesImportState.Saving;

    /// <summary>True once a file is read (its table is shown).</summary>
    public bool HasFile => State != UserTimeSeriesImportState.Idle;

    /// <summary>True while the name, the file and the policy may be changed.</summary>
    public bool CanEditInputs => IsStorageWritable && !IsBusy && State != UserTimeSeriesImportState.Saved;

    /// <summary>True while the headings of a CSV or TSV table may be changed (a JSON file has no columns to choose).</summary>
    public bool CanEditColumns => CanEditInputs && HasFile && !IsJson;

    /// <summary>True while the Date heading may be changed (a JSON file offers its date key or the start date).</summary>
    public bool CanEditDate => CanEditInputs && HasFile;

    /// <summary>True when the chosen file is JSON.</summary>
    public bool IsJson => _format == UserSeriesFileFormat.Json && HasFile;

    /// <summary>Read-only mode: the dialog cannot import (the entry points are disabled in that mode too).</summary>
    public bool IsStorageWritable => _storageGate.IsAvailable;

    /// <summary>The reason shown while <see cref="IsStorageWritable"/> is false; null otherwise.</summary>
    public string? StorageDisabledToolTip => _storageGate.DisabledToolTip;

    /// <summary>The outcome after <see cref="UserTimeSeriesImportState.Saved"/>; null before.</summary>
    public UserSeriesImportDialogResult? Result { get; private set; }

    /// <summary>Set by the view; called with true when the dialog closes after a stored import and false when it is cancelled.</summary>
    public Action<bool>? CloseAction { get; set; }

    // ---- name and file ---------------------------------------------------------------------------------------------

    [ObservableProperty]
    private string _symbolInput = string.Empty;

    [ObservableProperty]
    private string _filePath = string.Empty;

    /// <summary>Whether rows that break a cell rule are left out instead of rejecting the file.</summary>
    [ObservableProperty]
    private bool _skipInvalidRows;

    /// <summary>The symbol the series gets (reserved prefix included); empty while the name is not valid.</summary>
    public string ResolvedSymbol => UserSeriesSymbolPolicy.TryNormalize(SymbolInput, out string symbol) ? symbol : string.Empty;

    /// <summary>The small text next to the name: the symbol it becomes (empty while the name is not valid).</summary>
    public string ResolvedSymbolText => ResolvedSymbol;

    /// <summary>True when the name is usable.</summary>
    public bool IsSymbolValid => ResolvedSymbol.Length > 0;

    // ---- the table and its headings --------------------------------------------------------------------------------

    /// <summary>The columns of the file (header names, or "Column n" without a header): the choices of the Open, High, Low and Close headings.</summary>
    public ObservableCollection<UserSeriesColumnChoice> ColumnChoices { get; } = new();

    /// <summary>The choices of the Date heading: the columns, then "Start date" (the newest row gets that date and every older row is one day earlier).</summary>
    public ObservableCollection<UserSeriesColumnChoice> DateColumnChoices { get; } = new();

    /// <summary>The choices of the Volume heading: "(none)" (volume 0), then the columns.</summary>
    public ObservableCollection<UserSeriesColumnChoice> VolumeColumnChoices { get; } = new();

    [ObservableProperty]
    private UserSeriesColumnChoice? _dateColumn;

    [ObservableProperty]
    private UserSeriesColumnChoice? _openColumn;

    [ObservableProperty]
    private UserSeriesColumnChoice? _highColumn;

    [ObservableProperty]
    private UserSeriesColumnChoice? _lowColumn;

    [ObservableProperty]
    private UserSeriesColumnChoice? _closeColumn;

    [ObservableProperty]
    private UserSeriesColumnChoice? _volumeColumn;

    /// <summary>
    /// The date of the newest row when the dates are generated: the top row, or the bottom row with <see cref="OldestRowFirst"/>. Shown only while the Date heading is
    /// "Start date".
    /// </summary>
    [ObservableProperty]
    private DateTime? _startDate;

    /// <summary>Whether the file lists the oldest row first. Used only while the dates are generated; every file starts without it.</summary>
    [ObservableProperty]
    private bool _oldestRowFirst;

    /// <summary>True while the Date heading is "Start date".</summary>
    public bool IsStartDateSelected => DateColumn?.IsStartDate == true;

    /// <summary>
    /// The columns of the table: every column of the file that holds something, each with a list above it that says what the column is used for (Date, Open, High, Low,
    /// Close, Volume or none). While the dates are generated from a start date a column of generated dates comes first, and blank columns fill the table up to
    /// <see cref="UserTimeSeriesImportUiLayout.StandardColumnCount"/>. A JSON file has the six fixed values, and only its Date column has a list.
    /// </summary>
    public ObservableCollection<UserSeriesFileColumn> FileColumns { get; } = new();

    /// <summary>
    /// The rows of the table (the first <see cref="UserTimeSeriesImportUiLayout.PreviewRowCount"/> of the file), one cell per entry of <see cref="FileColumns"/>.
    /// When the file's top row names its columns, that row comes first (<see cref="UserSeriesTableRow.IsNameRow"/>).
    /// </summary>
    public ObservableCollection<UserSeriesTableRow> TableRows { get; } = new();

    private readonly List<UserSeriesRoleChoice> _roleChoices = new();
    private bool _syncingRoles;
    private bool _layoutHasGeneratedDate;

    /// <summary>One line per note that does not stop the import (time of day dropped, dates generated, rows left out, ...).</summary>
    public ObservableCollection<string> WarningLines { get; } = new();

    /// <summary>The first problem as one line with " (+k)" for the others; empty when there is none.</summary>
    [ObservableProperty]
    private string _footerMessage = string.Empty;

    /// <summary>What the last check found, in one sentence; empty before a check and after any change of the inputs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCheckMessage))]
    private string _checkMessage = string.Empty;

    /// <summary>True when the last check found that the file cannot be saved.</summary>
    [ObservableProperty]
    private bool _isCheckFailed;

    /// <summary>True when the last check passed but some rows will be left out.</summary>
    [ObservableProperty]
    private bool _isCheckPartial;

    /// <summary>True while there is a check result to show.</summary>
    public bool HasCheckMessage => CheckMessage.Length > 0;

    /// <summary>True when every heading has a column (the Volume heading may be "(none)"); always true for the Date heading of a JSON file.</summary>
    public bool AreColumnsChosen => IsJson
        ? DateColumn is not null && (!DateColumn.IsStartDate || StartDate is not null)
        : DateColumn is not null && OpenColumn?.Index is not null && HighColumn?.Index is not null && LowColumn?.Index is not null && CloseColumn?.Index is not null
            && VolumeColumn is not null && (DateColumn.IsStartDate ? StartDate is not null : DateColumn.Index is not null);

    /// <summary>The plan of the last check (null before the first check and after any change of the inputs).</summary>
    public UserSeriesImportPlan? Plan => _plan;

    // ---- change handling ---------------------------------------------------------------------------------------------

    partial void OnSymbolInputChanged(string value)
    {
        OnPropertyChanged(nameof(ResolvedSymbol));
        OnPropertyChanged(nameof(ResolvedSymbolText));
        OnPropertyChanged(nameof(IsSymbolValid));
        InputsChanged(readFileAgain: false);
    }

    partial void OnSkipInvalidRowsChanged(bool value) => InputsChanged(readFileAgain: true);

    partial void OnStartDateChanged(DateTime? value) => InputsChanged(readFileAgain: true);

    partial void OnOldestRowFirstChanged(bool value) => InputsChanged(readFileAgain: true);

    partial void OnDateColumnChanged(UserSeriesColumnChoice? value)
    {
        OnPropertyChanged(nameof(IsStartDateSelected));
        InputsChanged(readFileAgain: true);
    }

    partial void OnOpenColumnChanged(UserSeriesColumnChoice? value) => InputsChanged(readFileAgain: true);

    partial void OnHighColumnChanged(UserSeriesColumnChoice? value) => InputsChanged(readFileAgain: true);

    partial void OnLowColumnChanged(UserSeriesColumnChoice? value) => InputsChanged(readFileAgain: true);

    partial void OnCloseColumnChanged(UserSeriesColumnChoice? value) => InputsChanged(readFileAgain: true);

    partial void OnVolumeColumnChanged(UserSeriesColumnChoice? value) => InputsChanged(readFileAgain: true);

    /// <summary>
    /// An input changed. While the table is shown a change drops the plan (Checked goes back to Loaded) and a change of how the file is read reads the table again.
    /// Busy states ignore every change (the controls are disabled there).
    /// </summary>
    private void InputsChanged(bool readFileAgain)
    {
        OnPropertyChanged(nameof(AreColumnsChosen));
        if (_suppressChangeHandling || _isDisposed || IsBusy || State == UserTimeSeriesImportState.Saved)
        {
            RaiseCommandStates();
            return;
        }

        ClearCheckResult();
        if (State == UserTimeSeriesImportState.Checked)
        {
            DropPlan();
            State = UserTimeSeriesImportState.Loaded;
        }
        else
        {
            DropPlan();
        }

        if (HasFile && readFileAgain)
        {
            ReadCurrentInputs();
        }
        else
        {
            RebuildFooter();
        }

        RaiseCommandStates();
    }

    // ---- commands ----------------------------------------------------------------------------------------------------

    private void RaiseCommandStates()
    {
        ChooseFileCommand.NotifyCanExecuteChanged();
        CheckFileCommand.NotifyCanExecuteChanged();
        ExecuteCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private bool CanChooseFile() => CanEditInputs;

    /// <summary>Chooses the time-series file and reads it (Idle or Loaded to Loaded; a failure leaves the dialog in Idle with the reason in the footer).</summary>
    [RelayCommand(CanExecute = nameof(CanChooseFile))]
    private async Task ChooseFileAsync()
    {
        string? path = await _dialogService.ShowOpenFileDialogAsync(LocalizationManager.Instance["UserSeriesImport_File_ChooseTitle"], TimeSeriesFileExtensions);
        if (string.IsNullOrWhiteSpace(path) || _isDisposed) return;

        await LoadFileAsync(path);
    }

    private bool CanCheckFile() =>
        IsStorageWritable && State == UserTimeSeriesImportState.Loaded && IsSymbolValid && AreColumnsChosen && !_isReading;

    /// <summary>Plans the import of the current inputs (Loaded to Checking to Checked, or back to Loaded with the reasons in the footer). Nothing is written.</summary>
    [RelayCommand(CanExecute = nameof(CanCheckFile))]
    private async Task CheckFileAsync()
    {
        if (!CanCheckFile()) return;

        ClearCheckResult();
        if (_parsed is not { Succeeded: true })
        {
            // There is nothing to plan: the footer names the first problem, and the result says that the check failed.
            RebuildFooter();
            ShowCheckFailure();
            return;
        }

        _planProblems = Array.Empty<string>();
        State = UserTimeSeriesImportState.Checking;
        var cts = ReplaceRunToken();
        try
        {
            UserSeriesImportPlan plan = await _service.PreviewAsync(BuildRequest(null), cts.Token);
            if (_isDisposed) return;

            if (plan.CanApply)
            {
                _plan = plan;
                State = UserTimeSeriesImportState.Checked;
            }
            else
            {
                _plan = null;
                _planProblems = FormatPlanProblems(plan.Errors, plan.ErrorCodes);
                State = UserTimeSeriesImportState.Loaded;
            }
        }
        catch (OperationCanceledException)
        {
            _plan = null;
            State = UserTimeSeriesImportState.Loaded;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The check of the import failed.");
            _plan = null;
            _planProblems = new[] { ex.Message };
            State = UserTimeSeriesImportState.Loaded;
        }

        OnPropertyChanged(nameof(Plan));
        RebuildFooter();
        RaiseCommandStates();
        if (State == UserTimeSeriesImportState.Checked) ShowCheckSuccess();
        else if (_planProblems.Count > 0) ShowCheckFailure();
    }

    private void ShowCheckSuccess()
    {
        if (_parsed is not { Succeeded: true, Bars.Count: > 0 } parsed) return;

        var text = LocalizationManager.Instance;
        string message = string.Format(text["UserSeriesImport_Check_Passed"], parsed.Bars.Count, Day(parsed.Bars.Min(b => b.Timestamp)), Day(parsed.Bars.Max(b => b.Timestamp)));
        if (parsed.SkippedRowCount > 0) message += " " + string.Format(text["UserSeriesImport_Check_LeftOut"], parsed.SkippedRowCount);
        IsCheckFailed = false;
        IsCheckPartial = parsed.SkippedRowCount > 0;
        CheckMessage = message;
    }

    private void ShowCheckFailure()
    {
        var text = LocalizationManager.Instance;
        IsCheckPartial = false;
        IsCheckFailed = true;
        // The table shows only the first rows of the file, so the message names the line (or JSON item) where the bad rows start.
        CheckMessage = _parsed is { Succeeded: false, SkippedRowCount: > 0 } failed && failed.Errors.FirstOrDefault(error => error.Position > 0) is { } first
            ? string.Format(text[PositionsAreItems ? "UserSeriesImport_Check_FailedItems" : "UserSeriesImport_Check_FailedRows"], failed.SkippedRowCount, failed.DataRowCount, first.Position)
            : string.Format(text["UserSeriesImport_Check_Failed"], FooterMessage);
    }

    private static string Day(DateTime date) => date.ToString(IsoDatePickerFormat.Format, CultureInfo.InvariantCulture);

    private void ClearCheckResult()
    {
        CheckMessage = string.Empty;
        IsCheckFailed = false;
        IsCheckPartial = false;
    }

    // Save does not wait for [Check File]: a readable file with a valid name can be saved at once, and the check then runs as the first step of the save.
    private bool CanExecuteSave() =>
        (IsStorageWritable && State == UserTimeSeriesImportState.Checked && _plan is not null) || (CanCheckFile() && _parsed is { Succeeded: true });

    /// <summary>
    /// Stores the series, checking it first when it is not checked yet (Loaded to Checking to Checked to Saving, then Saved, or back to Loaded with the reasons in the
    /// footer after a refusal or a rollback).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExecuteSave))]
    private async Task ExecuteAsync()
    {
        if (!CanExecuteSave()) return;
        if (State == UserTimeSeriesImportState.Loaded) await CheckFileAsync();
        if (_isDisposed || State != UserTimeSeriesImportState.Checked || _plan is null) return;

        _planProblems = Array.Empty<string>();
        State = UserTimeSeriesImportState.Saving;
        var cts = ReplaceRunToken();
        UserSeriesImportRequest request = BuildRequest(_plan.Fingerprint);

        UserSeriesImportResult result;
        try
        {
            result = await _service.ImportAsync(request, cts.Token);
        }
        catch (OperationCanceledException)
        {
            BackToLoaded(Array.Empty<string>());
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The import failed.");
            BackToLoaded(new[] { ex is DataStorageReadOnlyException ? (StorageDisabledToolTip ?? ex.Message) : ex.Message });
            return;
        }

        if (result.IsSuccess)
        {
            Result = new UserSeriesImportDialogResult(result.Symbol, result);
            State = UserTimeSeriesImportState.Saved;
            CloseAction?.Invoke(true);
            return;
        }

        BackToLoaded(FailedMessage(result));
    }

    private bool CanCancel() => State != UserTimeSeriesImportState.Saved;

    /// <summary>Cancels a running check or import (the import only until the daily file is replaced) or, when nothing runs, closes the dialog without a result.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (IsBusy)
        {
            try { _runCts?.Cancel(); } catch (ObjectDisposedException) { }
            return;
        }

        CloseAction?.Invoke(false);
    }

    /// <summary>After a refused or cancelled save: the plan is dropped (the next check reads the fingerprint again) and the reasons go to the footer.</summary>
    private void BackToLoaded(IReadOnlyList<string> problems)
    {
        ClearCheckResult();
        _plan = null;
        _planProblems = problems;
        State = UserTimeSeriesImportState.Loaded;
        OnPropertyChanged(nameof(Plan));
        RebuildFooter();
        RaiseCommandStates();
    }

    private void DropPlan()
    {
        if (_plan is null && _planProblems.Count == 0) return;
        _plan = null;
        _planProblems = Array.Empty<string>();
        OnPropertyChanged(nameof(Plan));
    }

    // ---- file ----------------------------------------------------------------------------------------------------------

    private async Task LoadFileAsync(string path)
    {
        ResetFile();
        FilePath = path;

        UserSeriesParseResult probe;
        byte[] bytes;
        try
        {
            var options = new UserSeriesParseOptions { InvalidRowPolicy = CurrentPolicy() };
            probe = await Task.Run(() => _parser.ParseFileAsync(path, options, CancellationToken.None));
            bytes = probe.ErrorCodes.Any(code => UnusableFileCodes.Contains(code)) ? Array.Empty<byte>() : await File.ReadAllBytesAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The import file could not be read.");
            FailFile(string.Format(LocalizationManager.Instance["UserSeriesImport_File_ReadError"], ex.Message), null);
            return;
        }

        if (_isDisposed) return;

        UserSeriesFileFormat? format = probe.Format;
        UserSeriesRawTable? raw = null;
        bool unusable = format is null || probe.ErrorCodes.Any(code => UnusableFileCodes.Contains(code));
        if (!unusable && format != UserSeriesFileFormat.Json)
        {
            raw = await Task.Run(() => UserSeriesTablePreview.ReadRaw(bytes, format!.Value, probe.HasHeader, UserTimeSeriesImportUiLayout.PreviewRowCount));
            if (_isDisposed) return;
            unusable = raw is null;
        }

        if (unusable)
        {
            FailFile(null, probe);
            return;
        }

        _bytes = bytes;
        _format = format!.Value;
        _hasHeader = probe.HasHeader;
        _raw = raw;
        OnPropertyChanged(nameof(IsJson));

        // A file without a readable date column is read a second time with generated dates, to learn what else it holds.
        DateTime defaultStart = probe.FirstDateCell ?? _time.GetLocalNow().Date;
        bool needsStartDate = _format == UserSeriesFileFormat.Json
            ? !probe.Succeeded && probe.ErrorCodes.Contains(UserSeriesErrorCode.MappingMissingColumn)
            : probe.Mapping is null;
        UserSeriesParseResult? provisional = null;
        if (needsStartDate)
        {
            var options = new UserSeriesParseOptions
            {
                Format = _format,
                HasHeader = _format == UserSeriesFileFormat.Json ? null : _hasHeader,
                InvalidRowPolicy = CurrentPolicy(),
                ProvisionalStartDate = defaultStart,
            };
            provisional = await Task.Run(() => _parser.Parse(bytes, options));
            if (_isDisposed) return;
        }

        _suppressChangeHandling = true;
        try
        {
            FillChoices(probe);
            ChooseAutomatically(probe, defaultStart, provisional);
        }
        finally
        {
            _suppressChangeHandling = false;
        }

        BuildRoleChoices();
        RebuildFileColumns();
        State = UserTimeSeriesImportState.Loaded;
        OnPropertyChanged(nameof(IsJson));
        ReadCurrentInputs();
        await PendingRead;
    }

    /// <summary>Forgets the current file and its table (the dialog goes to Idle). The name and the policy stay.</summary>
    private void ResetFile()
    {
        _readVersion++; // a read still running belongs to the old file
        _isReading = false;
        _bytes = null;
        _raw = null;
        _parsed = null;
        _detectedDateColumn = null;
        _readError = null;
        _hasHeader = false;
        _format = UserSeriesFileFormat.Csv;
        DropPlan();
        ClearCheckResult();
        _suppressChangeHandling = true;
        try
        {
            FilePath = string.Empty;
            ColumnChoices.Clear();
            DateColumnChoices.Clear();
            VolumeColumnChoices.Clear();
            DateColumn = OpenColumn = HighColumn = LowColumn = CloseColumn = VolumeColumn = null;
            StartDate = _time.GetLocalNow().Date;
            OldestRowFirst = false;
            TableRows.Clear();
            FileColumns.Clear();
            _layoutHasGeneratedDate = false;
            WarningLines.Clear();
        }
        finally
        {
            _suppressChangeHandling = false;
        }

        State = UserTimeSeriesImportState.Idle;
        OnPropertyChanged(nameof(IsJson));
        OnPropertyChanged(nameof(IsStartDateSelected));
        OnPropertyChanged(nameof(AreColumnsChosen));
    }

    /// <summary>The file cannot be shown at all: say why in the footer and stay in Idle.</summary>
    private void FailFile(string? readError, UserSeriesParseResult? probe)
    {
        ResetFile();
        _readError = readError;
        _parsed = probe;
        RebuildFooter();
        RaiseCommandStates();
    }

    private void FillChoices(UserSeriesParseResult probe)
    {
        var text = LocalizationManager.Instance;
        ColumnChoices.Clear();
        DateColumnChoices.Clear();
        VolumeColumnChoices.Clear();

        var startChoice = new UserSeriesColumnChoice(null, text["UserSeriesImport_Column_StartDate"], IsStartDate: true);
        var noneChoice = new UserSeriesColumnChoice(null, text["UserSeriesImport_Column_None"]);
        VolumeColumnChoices.Add(noneChoice);

        if (_format == UserSeriesFileFormat.Json)
        {
            // A JSON file has no columns: the date comes from its "date" key or from the start date.
            DateColumnChoices.Add(new UserSeriesColumnChoice(0, text["UserSeriesImport_Mapping_Date"]));
            DateColumnChoices.Add(startChoice);
            return;
        }

        int columnCount = _raw!.ColumnCount;
        for (int i = 0; i < columnCount; i++)
        {
            string label = i >= probe.Headers.Count || string.IsNullOrWhiteSpace(probe.Headers[i])
                ? string.Format(text["UserSeriesImport_Mapping_ColumnN"], i + 1)
                : probe.Headers[i];
            var choice = new UserSeriesColumnChoice(i, label);
            ColumnChoices.Add(choice);
            DateColumnChoices.Add(choice);
            VolumeColumnChoices.Add(choice);
        }

        DateColumnChoices.Add(startChoice);
    }

    /// <summary>
    /// Fills the headings from what the file says. The start date defaults to the day of the first row (or today); a file without a readable date column,
    /// and an intraday file, start with "Start date" selected. Columns that cannot be recognized stay unselected.
    /// </summary>
    private void ChooseAutomatically(UserSeriesParseResult probe, DateTime defaultStart, UserSeriesParseResult? provisional)
    {
        StartDate = defaultStart;

        if (_format == UserSeriesFileFormat.Json)
        {
            DateColumn = probe.IsIntraday || provisional is { Succeeded: true } ? StartChoice() : DateColumnChoices[0];
            VolumeColumn = VolumeColumnChoices[0];
            return;
        }

        UserSeriesColumnMapping? mapping = probe.Mapping ?? provisional?.Mapping;
        if (mapping is null)
        {
            // Nothing is recognized: the dates come from the start date until a column is chosen for the Date list, and the other lists are chosen by the user.
            DateColumn = StartChoice();
            VolumeColumn = VolumeColumnChoices[0];
            return;
        }

        bool generated = probe.Mapping is null || probe.IsIntraday;
        _detectedDateColumn = mapping.Date >= 0 ? mapping.Date : null;
        DateColumn = generated ? StartChoice() : Pick(ColumnChoices, mapping.Date);
        OpenColumn = Pick(ColumnChoices, mapping.Open);
        HighColumn = Pick(ColumnChoices, mapping.High);
        LowColumn = Pick(ColumnChoices, mapping.Low);
        CloseColumn = Pick(ColumnChoices, mapping.Close);
        VolumeColumn = mapping.Volume is int volume ? Pick(VolumeColumnChoices, volume) : VolumeColumnChoices[0];
    }

    private UserSeriesColumnChoice StartChoice() => DateColumnChoices.First(choice => choice.IsStartDate);

    private static UserSeriesColumnChoice? Pick(IEnumerable<UserSeriesColumnChoice> choices, int index) => choices.FirstOrDefault(choice => choice.Index == index && !choice.IsStartDate);

    // ---- reading the inputs ---------------------------------------------------------------------------------------------

    private UserSeriesInvalidRowPolicy CurrentPolicy() => SkipInvalidRows ? UserSeriesInvalidRowPolicy.SkipInvalidRows : UserSeriesInvalidRowPolicy.AbortAll;

    /// <summary>Null while the headings are incomplete.</summary>
    private UserSeriesParseOptions? BuildParseOptions()
    {
        if (!AreColumnsChosen) return null;

        DateTime? start = IsStartDateSelected ? StartDate : null;
        if (_format == UserSeriesFileFormat.Json)
        {
            return new UserSeriesParseOptions { Format = _format, InvalidRowPolicy = CurrentPolicy(), ProvisionalStartDate = start, ProvisionalOldestFirst = OldestRowFirst };
        }

        // With "Start date" the date column the file has (if any) is still named, so the parser can tell whether the file carries a time of day.
        int[] others = { OpenColumn!.Index!.Value, HighColumn!.Index!.Value, LowColumn!.Index!.Value, CloseColumn!.Index!.Value };
        int dateColumn = IsStartDateSelected
            ? _detectedDateColumn is int detected && !others.Contains(detected) && detected != VolumeColumn?.Index ? detected : UserSeriesColumnMapping.GeneratedDateColumn
            : DateColumn!.Index!.Value;
        return new UserSeriesParseOptions
        {
            Format = _format,
            HasHeader = _hasHeader,
            InvalidRowPolicy = CurrentPolicy(),
            Mapping = new UserSeriesColumnMapping(dateColumn, others[0], others[1], others[2], others[3], VolumeColumn?.Index),
            ProvisionalStartDate = start,
            ProvisionalOldestFirst = OldestRowFirst,
        };
    }

    /// <summary>The read of a large file that runs in the background; completed when none runs.</summary>
    internal Task PendingRead { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Reads the file again with the current headings, then rebuilds the table, the notes and the footer. A small file is read at once. A large one is read in the
    /// background so the window keeps responding: Check File and Save wait for it, and only the result of the latest change is used.
    /// </summary>
    private void ReadCurrentInputs()
    {
        int version = ++_readVersion;
        UserSeriesParseOptions? options = BuildParseOptions();
        byte[]? bytes = _bytes;
        if (options is null || bytes is null)
        {
            ShowRead(null);
            return;
        }

        if (bytes.Length <= UserTimeSeriesImportUiLayout.ImmediateReadMaxBytes)
        {
            ShowRead(_parser.Parse(bytes, options));
            return;
        }

        ShowRead(null); // the headings and the table follow the change at once; the notes and the problems come with the result
        _isReading = true;
        RaiseCommandStates();
        PendingRead = ReadInBackgroundAsync(bytes, options, version);
    }

    private async Task ReadInBackgroundAsync(byte[] bytes, UserSeriesParseOptions options, int version)
    {
        try
        {
            UserSeriesParseResult parsed = await Task.Run(() => _parser.Parse(bytes, options));
            if (!_isDisposed && version == _readVersion) ShowRead(parsed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The import file could not be read again.");
            if (_isDisposed || version != _readVersion) return;
            _isReading = false;
            _planProblems = new[] { ex.Message };
            RebuildFooter();
            RaiseCommandStates();
        }
    }

    private void ShowRead(UserSeriesParseResult? parsed)
    {
        _isReading = false;
        _parsed = parsed;
        SyncColumnLayout();
        RebuildTable();
        RebuildWarnings();
        RebuildFooter();
        RaiseCommandStates();
    }

    private void RebuildTable()
    {
        TableRows.Clear();
        if (_format == UserSeriesFileFormat.Json)
        {
            int line = 0;
            IEnumerable<CandleData> inFileOrder = _parsed?.Bars ?? Array.Empty<CandleData>();
            // The parser hands bars with generated dates oldest first; in a newest-first file that is the file turned round.
            if (_parsed?.DatesGenerated == true && !OldestRowFirst) inFileOrder = inFileOrder.Reverse();
            foreach (CandleData bar in inFileOrder.Take(UserTimeSeriesImportUiLayout.PreviewRowCount))
            {
                UserSeriesPreviewRow row = JsonRow(++line, bar);
                TableRows.Add(new UserSeriesTableRow(row.Line, new[] { row.Date, row.Open, row.High, row.Low, row.Close, row.Volume }, row.IsValid));
            }

            return;
        }

        if (_raw is null) return;

        if (_raw.HasHeader)
        {
            UserSeriesPreviewCell[] names = FileColumns.Select(column => new UserSeriesPreviewCell(column.NameInFile, true)).ToArray();
            TableRows.Add(new UserSeriesTableRow(1, names, true, IsNameRow: true));
        }

        var columns = new UserSeriesPreviewColumns(
            IsStartDateSelected ? null : DateColumn?.Index, OpenColumn?.Index, HighColumn?.Index, LowColumn?.Index, CloseColumn?.Index, VolumeColumn?.Index);
        // An oldest-first file dates its rows from the bottom, so the table needs the number of readable rows of the whole file (unknown, so 0, until it is read).
        int? oldestFirstRowCount = OldestRowFirst ? (_parsed is null ? 0 : _parsed.DataRowCount - _parsed.SkippedRowCount) : null;
        IReadOnlyList<UserSeriesPreviewRow> built = UserSeriesTablePreview.Build(_raw, columns, IsStartDateSelected ? StartDate : null, oldestFirstRowCount);
        for (int r = 0; r < built.Count; r++)
        {
            UserSeriesPreviewRow row = built[r];
            TableRows.Add(new UserSeriesTableRow(row.Line, TableCells(row, _raw.Rows[r]), row.IsValid));
        }
    }

    /// <summary>The cells of one row for every column of the table: a column used for a value shows how that value is read, any other column shows the file's own text.</summary>
    private IReadOnlyList<UserSeriesPreviewCell> TableCells(UserSeriesPreviewRow row, UserSeriesRawRow source)
    {
        bool wholeRow = source.Cells.Count == _raw!.ColumnCount;
        var cells = new UserSeriesPreviewCell[FileColumns.Count];
        for (int c = 0; c < cells.Length; c++)
        {
            int index = FileColumns[c].Index;
            cells[c] = index == UserSeriesFileColumn.BlankIndex
                ? new UserSeriesPreviewCell(string.Empty, true)
                : index == UserSeriesFileColumn.GeneratedDateIndex
                ? row.Date
                : RoleOfColumn(index) switch
                {
                    UserSeriesColumnRole.Date => row.Date,
                    UserSeriesColumnRole.Open => row.Open,
                    UserSeriesColumnRole.High => row.High,
                    UserSeriesColumnRole.Low => row.Low,
                    UserSeriesColumnRole.Close => row.Close,
                    UserSeriesColumnRole.Volume => row.Volume,
                    _ => wholeRow && index < source.Cells.Count ? new UserSeriesPreviewCell(source.Cells[index].Trim(), true) : new UserSeriesPreviewCell(string.Empty, false),
                };
        }

        return cells;
    }

    // ---- the lists above the columns ----------------------------------------------------------------------------------

    private void BuildRoleChoices()
    {
        var text = LocalizationManager.Instance;
        _roleChoices.Clear();
        _roleChoices.Add(new UserSeriesRoleChoice(UserSeriesColumnRole.None, text["UserSeriesImport_Column_None"]));
        _roleChoices.Add(new UserSeriesRoleChoice(UserSeriesColumnRole.Date, text["UserSeriesImport_Mapping_Date"]));
        _roleChoices.Add(new UserSeriesRoleChoice(UserSeriesColumnRole.Open, text["UserSeriesImport_Mapping_Open"]));
        _roleChoices.Add(new UserSeriesRoleChoice(UserSeriesColumnRole.High, text["UserSeriesImport_Mapping_High"]));
        _roleChoices.Add(new UserSeriesRoleChoice(UserSeriesColumnRole.Low, text["UserSeriesImport_Mapping_Low"]));
        _roleChoices.Add(new UserSeriesRoleChoice(UserSeriesColumnRole.Close, text["UserSeriesImport_Mapping_Close"]));
        _roleChoices.Add(new UserSeriesRoleChoice(UserSeriesColumnRole.Volume, text["UserSeriesImport_Mapping_Volume"]));
    }

    private UserSeriesRoleChoice RoleChoice(UserSeriesColumnRole role) => _roleChoices.First(choice => choice.Role == role);

    /// <summary>The first letter of a column name as a capital ("date" is shown as "Date"); the rest is the file's own text.</summary>
    internal static string Capitalize(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];

    /// <summary>What the headings say the given column of the file is used for.</summary>
    private UserSeriesColumnRole RoleOfColumn(int index)
    {
        if (DateColumn is { IsStartDate: false } date && date.Index == index) return UserSeriesColumnRole.Date;
        if (OpenColumn?.Index == index) return UserSeriesColumnRole.Open;
        if (HighColumn?.Index == index) return UserSeriesColumnRole.High;
        if (LowColumn?.Index == index) return UserSeriesColumnRole.Low;
        if (CloseColumn?.Index == index) return UserSeriesColumnRole.Close;
        if (VolumeColumn?.Index == index) return UserSeriesColumnRole.Volume;
        return UserSeriesColumnRole.None;
    }

    /// <summary>Builds the columns of the table again (a file was read, or the generated date column appeared or went away).</summary>
    private void RebuildFileColumns()
    {
        FileColumns.Clear();
        _layoutHasGeneratedDate = false;
        if (_format == UserSeriesFileFormat.Json)
        {
            var text = LocalizationManager.Instance;
            var dateRoles = new[] { RoleChoice(UserSeriesColumnRole.Date), RoleChoice(UserSeriesColumnRole.None) };
            FileColumns.Add(new UserSeriesFileColumn(0, text["UserSeriesImport_Mapping_Date"], dateRoles, OnFileColumnRoleChosen));
            string[] fixedNames = { "Open", "High", "Low", "Close", "Volume" };
            for (int i = 0; i < fixedNames.Length; i++)
            {
                FileColumns.Add(new UserSeriesFileColumn(i + 1, text["UserSeriesImport_Mapping_" + fixedNames[i]], Array.Empty<UserSeriesRoleChoice>(), null));
            }
        }
        else if (_raw is not null)
        {
            if (IsStartDateSelected)
            {
                _layoutHasGeneratedDate = true;
                FileColumns.Add(new UserSeriesFileColumn(UserSeriesFileColumn.GeneratedDateIndex, LocalizationManager.Instance["UserSeriesImport_Mapping_Date"], Array.Empty<UserSeriesRoleChoice>(), null));
            }

            for (int i = 0; i < _raw.ColumnCount && i < ColumnChoices.Count; i++)
            {
                if (_raw.EmptyColumns.Contains(i)) continue;

                string nameInFile = i < _raw.Headers.Count ? Capitalize(_raw.Headers[i]) : string.Empty;
                FileColumns.Add(new UserSeriesFileColumn(i, string.Empty, _roleChoices, OnFileColumnRoleChosen, nameInFile));
            }

            while (FileColumns.Count < UserTimeSeriesImportUiLayout.StandardColumnCount)
            {
                FileColumns.Add(new UserSeriesFileColumn(UserSeriesFileColumn.BlankIndex, string.Empty, Array.Empty<UserSeriesRoleChoice>(), null));
            }
        }

        ShowRoles();
    }

    /// <summary>Shows in every list what the headings say; rebuilds the columns first when the generated date column has to appear or go away.</summary>
    private void SyncColumnLayout()
    {
        if (FileColumns.Count == 0 && _format != UserSeriesFileFormat.Json && _raw is null) return;

        if (_format != UserSeriesFileFormat.Json && _layoutHasGeneratedDate != IsStartDateSelected)
        {
            RebuildFileColumns();
            return;
        }

        ShowRoles();
    }

    private void ShowRoles()
    {
        _syncingRoles = true;
        try
        {
            foreach (UserSeriesFileColumn column in FileColumns)
            {
                if (!column.HasRoleList) continue;

                column.ShowRole(_format == UserSeriesFileFormat.Json
                    ? RoleChoice(DateColumn is { IsStartDate: false } ? UserSeriesColumnRole.Date : UserSeriesColumnRole.None)
                    : RoleChoice(RoleOfColumn(column.Index)));
            }
        }
        finally
        {
            _syncingRoles = false;
        }
    }

    /// <summary>
    /// A list above a column was used. The column gets that role and the column that had it loses it (a value is read from one column); choosing "none" frees the role the
    /// column had. Without a Date column the dates are generated from the start date.
    /// </summary>
    private void OnFileColumnRoleChosen(UserSeriesFileColumn column, UserSeriesRoleChoice? choice)
    {
        if (_syncingRoles || _isDisposed || IsBusy || State == UserTimeSeriesImportState.Saved || choice is null) return;

        UserSeriesColumnRole role = choice.Role;
        _suppressChangeHandling = true;
        try
        {
            if (_format == UserSeriesFileFormat.Json)
            {
                DateColumn = role == UserSeriesColumnRole.Date ? DateColumnChoices[0] : StartChoice();
            }
            else
            {
                UserSeriesColumnRole held = RoleOfColumn(column.Index);
                if (held != UserSeriesColumnRole.None && held != role) ClearRole(held);
                if (role != UserSeriesColumnRole.None) AssignRole(role, column.Index);
            }
        }
        finally
        {
            _suppressChangeHandling = false;
        }

        InputsChanged(readFileAgain: true);
    }

    private void ClearRole(UserSeriesColumnRole role)
    {
        switch (role)
        {
            case UserSeriesColumnRole.Date: DateColumn = StartChoice(); break;
            case UserSeriesColumnRole.Open: OpenColumn = null; break;
            case UserSeriesColumnRole.High: HighColumn = null; break;
            case UserSeriesColumnRole.Low: LowColumn = null; break;
            case UserSeriesColumnRole.Close: CloseColumn = null; break;
            case UserSeriesColumnRole.Volume: VolumeColumn = VolumeColumnChoices[0]; break;
        }
    }

    private void AssignRole(UserSeriesColumnRole role, int index)
    {
        switch (role)
        {
            case UserSeriesColumnRole.Date: DateColumn = Pick(DateColumnChoices, index); break;
            case UserSeriesColumnRole.Open: OpenColumn = Pick(ColumnChoices, index); break;
            case UserSeriesColumnRole.High: HighColumn = Pick(ColumnChoices, index); break;
            case UserSeriesColumnRole.Low: LowColumn = Pick(ColumnChoices, index); break;
            case UserSeriesColumnRole.Close: CloseColumn = Pick(ColumnChoices, index); break;
            case UserSeriesColumnRole.Volume: VolumeColumn = Pick(VolumeColumnChoices, index); break;
        }
    }

    private static UserSeriesPreviewRow JsonRow(int line, CandleData bar)
    {
        static UserSeriesPreviewCell Cell(string text) => new(text, true);
        return new UserSeriesPreviewRow(
            line,
            Cell(Day(bar.Timestamp)),
            Cell(bar.Open.ToString(CultureInfo.InvariantCulture)),
            Cell(bar.High.ToString(CultureInfo.InvariantCulture)),
            Cell(bar.Low.ToString(CultureInfo.InvariantCulture)),
            Cell(bar.Close.ToString(CultureInfo.InvariantCulture)),
            Cell(bar.Volume.ToString(CultureInfo.InvariantCulture)),
            true);
    }

    private void RebuildWarnings()
    {
        WarningLines.Clear();
        if (_parsed is not { Succeeded: true } parsed) return;

        var text = LocalizationManager.Instance;
        string start = Day(StartDate ?? default);
        if (parsed.IsIntraday && parsed.DatesGenerated)
        {
            WarningLines.Add(string.Format(text[OldestRowFirst ? "UserSeriesImport_Warn_Intraday_OldestFirst" : "UserSeriesImport_Warn_Intraday"], start));
        }
        else
        {
            if (parsed.HasTimeOfDay) WarningLines.Add(text["UserSeriesImport_Warn_TimeDiscarded"]);
            if (parsed.DatesGenerated) WarningLines.Add(string.Format(text[OldestRowFirst ? "UserSeriesImport_Warn_NoDate_OldestFirst" : "UserSeriesImport_Warn_NoDate"], start));
        }

        if (parsed.SkippedRowCount > 0) WarningLines.Add(string.Format(text["UserSeriesImport_Warn_SkippedRows"], parsed.SkippedRowCount));
        if (parsed.VolumeDefaultedCount > 0) WarningLines.Add(string.Format(text["UserSeriesImport_Warn_VolumeDefaulted"], parsed.VolumeDefaultedCount));
        if (parsed.UnknownColumnCount > 0) WarningLines.Add(string.Format(text["UserSeriesImport_Warn_UnknownColumns"], parsed.UnknownColumnCount));
    }

    private UserSeriesImportRequest BuildRequest(ExistingSeriesFingerprint? fingerprint) => new()
    {
        SymbolInput = SymbolInput.Trim(),
        Mode = UserSeriesImportMode.NewSeries,
        Bars = _parsed?.Bars ?? Array.Empty<CandleData>(),
        InsertOptions = new UserSeriesInsertOptions(),
        Metadata = null,
        ExpectedFingerprint = fingerprint,
        ProvisionalDates = _parsed?.DatesGenerated == true,
    };

    // ---- the footer ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The footer names the first problem and counts the others. Order of the sources: read-only storage, the file read error, the problems of the file,
    /// the problems of the plan, then the name. It never describes a state.
    /// </summary>
    private void RebuildFooter()
    {
        var problems = new List<string>();
        int extra = 0;
        if (!IsStorageWritable) problems.Add(StorageDisabledToolTip ?? LocalizationManager.Instance["UserSeriesImport_ReadOnly"]);
        if (_readError is not null) problems.Add(_readError);
        if (_parsed is { Succeeded: false } failed)
        {
            problems.AddRange(failed.Errors.Select(FormatRow));
            extra += Math.Max(0, failed.TotalErrorCount - failed.Errors.Count);
            if (failed.Errors.Count == 0) problems.AddRange(failed.ErrorCodes.Select(UserSeriesErrorCodes.ToCode));
        }

        problems.AddRange(_planProblems);
        if (SymbolInput.Length > 0 && !IsSymbolValid)
        {
            problems.Add(string.Format(LocalizationManager.Instance["UserSeriesImport_Name_Invalid"], UserSeriesSymbolPolicy.ReservedPrefix, UserSeriesSymbolPolicy.MaxNameLength));
        }

        int others = problems.Count - 1 + extra;
        FooterMessage = problems.Count == 0
            ? string.Empty
            : others > 0 ? problems[0] + " " + string.Format(LocalizationManager.Instance["UserSeriesImport_Footer_More"], others) : problems[0];
    }

    // A position in a JSON file is the number of the element, not a line of the file.
    private bool PositionsAreItems => _parsed?.Format == UserSeriesFileFormat.Json;

    private string FormatRow(UserSeriesRowError error)
    {
        string key = PositionsAreItems ? "UserSeriesImport_Item_Prefix" : "UserSeriesImport_Row_Prefix";
        string where = error.Position > 0 ? string.Format(LocalizationManager.Instance[key], error.Position) : string.Empty;
        return where + error.Detail;
    }

    private IReadOnlyList<string> FormatPlanProblems(IReadOnlyList<UserSeriesRowError> errors, IReadOnlyList<UserSeriesErrorCode> codes) =>
        errors.Count > 0 ? errors.Select(FormatRow).ToArray() : codes.Select(UserSeriesErrorCodes.ToCode).ToArray();

    /// <summary>The one sentence that says what a stored import did (the Tickers tab's status line uses it).</summary>
    public static string DescribeSuccess(UserSeriesImportResult result)
    {
        var text = LocalizationManager.Instance;
        int count = result.Merge?.ResultCount ?? 0;
        return result.Status switch
        {
            UserSeriesImportStatus.SucceededMetadataFailed => string.Format(text["UserSeriesImport_Result_MetadataFailed"], result.Symbol, count),
            UserSeriesImportStatus.SucceededRegistryFailed => string.Format(text["UserSeriesImport_Result_RegistryFailed"], result.Symbol, count),
            _ => string.Format(text["UserSeriesImport_Result_Succeeded"], result.Symbol, count),
        };
    }

    private IReadOnlyList<string> FailedMessage(UserSeriesImportResult result)
    {
        var text = LocalizationManager.Instance;
        IReadOnlyList<string> reasons = FormatPlanProblems(result.Errors, result.ErrorCodes);
        if (reasons.Count > 0) return reasons;

        return new[] { result.Status == UserSeriesImportStatus.RolledBack ? text["UserSeriesImport_Result_RolledBack"] : text["UserSeriesImport_Result_Rejected"] };
    }

    // ---- disposal ------------------------------------------------------------------------------------------------------------

    private CancellationTokenSource ReplaceRunToken()
    {
        var old = _runCts;
        _runCts = new CancellationTokenSource();
        old?.Dispose();
        return _runCts;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        try { _runCts?.Cancel(); } catch (ObjectDisposedException) { }
        _runCts?.Dispose();
        _runCts = null;
    }
}
