using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs
{
    public partial class PythonSettingsViewModel : ViewModelBase, ISettingsPageViewModel, ITransactionalSettingsPage, IDisposable
    {
        private readonly IPythonSettingsManager _pythonSettingsManager;
        private readonly IPythonService? _pythonService;
        private readonly IClipboardService? _clipboardService;
        private readonly IToastNotificationService? _toastNotificationService;

        private bool _snapshotShowUpdateConfirmationDialog;

        private bool _isDisposed;

        public string TitleKey => "Settings_Python";
        public string IconKey => "SettingsPythonIcon";

        private readonly IApplicationPythonPathSettingsStore? _pathStore;
        private readonly IPythonSettingsPersistence? _persistence;
        private readonly CancellationTokenSource _lifetime = new();
        private ApplicationPythonPathSnapshot? _savedPath;
        private Exception? _pathReadError;
        private bool _selectedShowUpdateConfirmationDialog = true;
        private string _draftPythonPath = "";
        private string _pathDraftBaseline = "";
        private bool _isSaveInProgress;
        private bool _explicitClear;
        public bool IsSaveInProgress { get => _isSaveInProgress; private set => SetProperty(ref _isSaveInProgress, value); }
        public string? AppliedPythonPath { get; private set; }
        public string? SavedPythonPath => _savedPath?.PythonPath;
        public string? ResolvedPythonPath { get; private set; }
        private enum PathResolution { ConfiguredFound, ConfiguredInvalidOrMissing, UnsetFound, UnsetNotFound }
        private readonly PathResolution _resolution = PathResolution.UnsetNotFound;
        public string ResolverState => _resolution.ToString();
        public string ResolverStatus => LocalizationManager.Instance["Settings_Python_Path_" + ResolverState];
        public string RouteNotice => LocalizationManager.Instance[OperatingSystem.IsWindows() ? "Settings_Python_Path_Windows" : "Settings_Python_Path_External"];
        public bool RequiresRestart => _savedPath is not null && !SameSetting(SavedPythonPath, AppliedPythonPath);
        public string? PathStatusMessage { get; private set; }
        public string DraftPythonPath
        {
            get => _draftPythonPath;
            set
            {
                if (_isDisposed || IsSaveInProgress || !SetProperty(ref _draftPythonPath, value)) return;
                if (!string.IsNullOrWhiteSpace(value)) _explicitClear = false;
                OnPropertyChanged(nameof(IsModified));
            }
        }
        public bool SelectedShowUpdateConfirmationDialog
        {
            get => _selectedShowUpdateConfirmationDialog;
            set
            {
                if (_isDisposed || IsSaveInProgress || !SetProperty(ref _selectedShowUpdateConfirmationDialog, value)) return;
                _pythonSettingsManager.SetShowUpdateConfirmationDialog(value);
                OnPropertyChanged(nameof(IsModified));
            }
        }
        private static bool SameSetting(string? a, string? b) =>
            string.Equals(string.IsNullOrWhiteSpace(a) ? null : a, string.IsNullOrWhiteSpace(b) ? null : b, StringComparison.Ordinal);
        private void SetPathStatus(string key, string? detail = null)
        {
            if (_isDisposed) return;
            PathStatusMessage = detail is null ? LocalizationManager.Instance[key] : string.Format(LocalizationManager.Instance[key], detail);
            OnPropertyChanged(nameof(PathStatusMessage));
        }

        [ObservableProperty] private string? _statusMessage;

        [ObservableProperty] private bool _isBusy;

        public PythonSettingsViewModel(
            IPythonSettingsManager pythonSettingsManager,
            IPythonService? pythonService = null,
            IClipboardService? clipboardService = null,
            IToastNotificationService? toastNotificationService = null,
            IApplicationPythonPathSettingsStore? pathStore = null,
            IPythonSettingsPersistence? persistence = null,
            IOptions<PythonSettings>? pythonOptions = null)
        {
            _pythonSettingsManager = pythonSettingsManager;
            _pythonService = pythonService;
            _clipboardService = clipboardService;
            _toastNotificationService = toastNotificationService;
            _pathStore = pathStore;
            _persistence = persistence ?? pythonSettingsManager as IPythonSettingsPersistence;
            AppliedPythonPath = pythonOptions?.Value.PythonPath;
            var resolver = new ConfiguredPythonExecutableResolver(Options.Create(new PythonSettings { PythonPath = AppliedPythonPath }), new EmbeddedPythonExecutableResolver());
            bool found = resolver.TryResolve(out var resolved);
            ResolvedPythonPath = found ? resolved : null;
            _resolution = resolver.UsesConfiguredPath ? (found ? PathResolution.ConfiguredFound : PathResolution.ConfiguredInvalidOrMissing) : (found ? PathResolution.UnsetFound : PathResolution.UnsetNotFound);
            try { _savedPath = _pathStore?.Read(); _pathDraftBaseline = _draftPythonPath = _savedPath?.PythonPath ?? ""; }
            catch (Exception ex) { _pathReadError = ex; ShowPathError(ex, partial: false); }
            TakeSnapshot();
            InitializeFromSnapshot();
        }

        public PythonSettingsViewModel()
        {
            // Designer fallback
            _pythonSettingsManager = new DesignPythonSettingsManager();
            TakeSnapshot();
            InitializeFromSnapshot();
        }

        private class DesignPythonSettingsManager : IPythonSettingsManager
        {
            public bool ShowUpdateConfirmationDialog => true;
            public void SetShowUpdateConfirmationDialog(bool value) { }
            public Task SaveAsync() => Task.CompletedTask;
            public Task LoadAsync() => Task.CompletedTask;
            public event PropertyChangedEventHandler? PropertyChanged;
        }

        private void TakeSnapshot()
        {
            _snapshotShowUpdateConfirmationDialog = _pythonSettingsManager.ShowUpdateConfirmationDialog;
        }

        private void InitializeFromSnapshot()
        {
            SelectedShowUpdateConfirmationDialog = _pythonSettingsManager.ShowUpdateConfirmationDialog;
            OnPropertyChanged(nameof(IsModified));
        }

        // The editable spelling and an explicit Reset decide whether persistence is requested.
        // Only RequiresRestart compares effective settings, where all blank spellings are equivalent.
        private bool HasPathEdit => _explicitClear || !string.Equals(DraftPythonPath, _pathDraftBaseline, StringComparison.Ordinal);
        public bool IsModified => HasPathEdit || SelectedShowUpdateConfirmationDialog != _snapshotShowUpdateConfirmationDialog;

        public Task<bool> TrySaveChangesAsync() => TrySaveChangesAsync(CancellationToken.None);

        public async Task<bool> TrySaveChangesAsync(CancellationToken ct)
        {
            if (_isDisposed || IsSaveInProgress) return false;
            if (!IsModified) return true;
            IsSaveInProgress = true;
            bool pathCommitted = false, preferenceCommitted = false, savingPreference = false;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
            try
            {
                if (_pathReadError is not null) throw _pathReadError;
                if (_pathStore is null || _savedPath is null || _persistence is null)
                    throw new InvalidOperationException(LocalizationManager.Instance["Settings_Python_Path_Unavailable"]);
                linked.Token.ThrowIfCancellationRequested();
                ApplicationPythonPathSnapshot? observedPath = null;
                if (HasPathEdit)
                {
                    var previous = _savedPath;
                    var saved = await _pathStore.SaveAsync(DraftPythonPath, previous, linked.Token);
                    pathCommitted = previous.Version != saved.Version || previous.Exists != saved.Exists;
                    RecordPathReceipt(saved, refreshDraft: false);
                }
                else
                {
                    // Validate the current configuration, but never normalize an untouched leaf
                    // as a side effect of saving only the update-confirmation preference.
                    observedPath = _pathStore.Read();
                    if (!string.IsNullOrWhiteSpace(observedPath.PythonPath) &&
                        !ConfiguredPythonExecutableResolver.IsValidConfiguredPath(observedPath.PythonPath))
                        throw new PythonPathSettingsException(PythonPathSettingsFailure.InvalidPath, "The stored interpreter path is invalid.");
                }
                linked.Token.ThrowIfCancellationRequested();
                if (SelectedShowUpdateConfirmationDialog != _snapshotShowUpdateConfirmationDialog)
                {
                    savingPreference = true;
                    await _persistence.SaveCheckedAsync(linked.Token);
                    savingPreference = false;
                    _snapshotShowUpdateConfirmationDialog = SelectedShowUpdateConfirmationDialog;
                    preferenceCommitted = true;
                }
                if (observedPath is not null) RecordPathReceipt(observedPath, refreshDraft: true);
                linked.Token.ThrowIfCancellationRequested();
                SetPathStatus(RequiresRestart ? "Settings_Python_Path_Saved" : "Settings_Python_Path_SavedWithoutRestart");
                return true;
            }
            catch (Exception ex)
            {
                ShowPathError(ex, pathCommitted, preferenceCommitted, savingPreference);
                return false;
            }
            finally
            {
                IsSaveInProgress = false;
                if (!_isDisposed) OnPropertyChanged(nameof(IsModified));
                else _pythonSettingsManager.SetShowUpdateConfirmationDialog(_snapshotShowUpdateConfirmationDialog);
            }
        }

        private void RecordPathReceipt(ApplicationPythonPathSnapshot receipt, bool refreshDraft)
        {
            _savedPath = receipt;
            _explicitClear = false;
            _pathDraftBaseline = refreshDraft ? receipt.PythonPath ?? "" : DraftPythonPath;
            if (_isDisposed) return;
            if (refreshDraft) SetProperty(ref _draftPythonPath, _pathDraftBaseline, nameof(DraftPythonPath));
            OnPropertyChanged(nameof(SavedPythonPath));
            OnPropertyChanged(nameof(RequiresRestart));
        }

        private void ShowPathError(Exception ex, bool partial, bool preferenceCommitted = false, bool savingPreference = false)
        {
            string key = ex switch
            {
                OperationCanceledException when partial && preferenceCommitted => "Settings_Python_Path_CancelledAfterBothCommits",
                OperationCanceledException when preferenceCommitted => "Settings_Python_Path_CancelledAfterPreferenceCommit",
                OperationCanceledException when partial => "Settings_Python_Path_CancelledAfterCommit",
                OperationCanceledException => "Settings_Python_Path_Cancelled",
                _ when partial => "Settings_Python_Path_Partial",
                _ when savingPreference => "Settings_Python_Path_PreferenceSaveError",
                PythonPathSettingsException { Failure: PythonPathSettingsFailure.Conflict } => "Settings_Python_Path_Conflict",
                PythonPathSettingsException { Failure: PythonPathSettingsFailure.InvalidPath } => "Settings_Python_Path_Invalid",
                PythonPathSettingsException => "Settings_Python_Path_DocumentError",
                UnauthorizedAccessException => "Settings_Python_Path_AccessDenied",
                _ => "Settings_Python_Path_SaveError"
            };
            SetPathStatus(key, ExceptionSanitizer.Sanitize(ex.Message));
        }

        public async Task SaveChangesAsync()
        {
            if (!await TrySaveChangesAsync()) throw new InvalidOperationException(PathStatusMessage ?? "Python settings were not saved.");
        }

        public void RevertChanges()
        {
            if (_isDisposed || IsSaveInProgress) return;
            _explicitClear = false;
            SelectedShowUpdateConfirmationDialog = _snapshotShowUpdateConfirmationDialog;
            _pathDraftBaseline = SavedPythonPath ?? "";
            DraftPythonPath = _pathDraftBaseline;
            OnPropertyChanged(nameof(IsModified));
        }

        public void RestoreSavedPreviewOnClose() => RevertChanges();

        public void ResetToDefault()
        {
            if (_isDisposed || IsSaveInProgress) return;
            DraftPythonPath = "";
            _explicitClear = _savedPath is { Exists: true, IsExplicitNull: false };
            SelectedShowUpdateConfirmationDialog = true;
            OnPropertyChanged(nameof(IsModified));
        }
        /// <summary>
        /// Python Library Update card (an action that takes effect when pressed; Apply, Cancel and Reset do not touch it): copies the update command
        /// of the startup dialog (<see cref="ManualPipCommands.Update"/>, using <see cref="ManualPipCommands.ClipboardShell"/>) to the clipboard.
        /// </summary>
        [RelayCommand]
        public async Task ManualUpdateLibrariesAsync()
        {
            if (_isDisposed || _clipboardService is null) return;
            await _clipboardService.SetTextAsync(ManualPipCommands.Update(ManualPipCommands.ClipboardShell));
            var msg = LocalizationManager.Instance["Settings_Python_Update_Copied"] ?? "Pip update command copied to clipboard.";
            StatusMessage = msg;
            _toastNotificationService?.ShowNotification(msg);
        }

        /// <summary>
        /// Upgrades the packages of <see cref="PythonPackageSets.Update"/> with <c>forceUpgrade: true</c>: the same package set and the same upgrade
        /// semantics as the manual command (<see cref="ManualPipCommands.UpdateArguments"/>).
        /// </summary>
        [RelayCommand]
        public async Task AutoUpdateLibrariesAsync()
        {
            if (_isDisposed || IsBusy || _pythonService is null) return;
            IsBusy = true;
            StatusMessage = LocalizationManager.Instance["Settings_Python_Update_Running"] ?? "Updating Python libraries...";
            // Progress<T> posts its callback asynchronously (thread pool when there is no synchronization context), so a late progress
            // message must never overwrite the final status. The final status is written under the same lock that guards the callback.
            // The assignment stays inside the lock on purpose: checking the flag under the lock and assigning after it would let a late
            // message land after the final status. PropertyChanged handlers only marshal to the UI thread and never take this private lock.
            var statusGate = new object();
            var finished = false;
            void SetFinalStatus(string? message)
            {
                lock (statusGate)
                {
                    finished = true;
                    StatusMessage = message;
                }
            }
            try
            {
                var progress = new Progress<string>(m =>
                {
                    lock (statusGate)
                    {
                        if (!finished) StatusMessage = m;
                    }
                });
                await _pythonService.InstallPackagesAsync(PythonPackageSets.Update, forceUpgrade: true, progress: progress);
                var done = LocalizationManager.Instance["Settings_Python_Update_Success"] ?? "Python library update completed successfully.";
                SetFinalStatus(done);
                _toastNotificationService?.ShowNotification(done);
            }
            catch (OperationCanceledException)
            {
                SetFinalStatus(null);
            }
            catch (Exception ex)
            {
                var error = string.Format(LocalizationManager.Instance["Settings_Python_Update_Error"] ?? "Update error: {0}", ex.Message);
                SetFinalStatus(error);
                _toastNotificationService?.ShowNotification(error);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _lifetime.Cancel();
            _lifetime.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
