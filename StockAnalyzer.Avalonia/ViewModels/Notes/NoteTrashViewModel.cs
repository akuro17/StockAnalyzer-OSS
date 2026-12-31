using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Avalonia.ViewModels.Notes;

/// <summary>Which tab of the trash dialog should be selected when it opens (fix request: the
/// "Trash" and "Orphaned Files" toolbar icons in NoteTimelineView now each open this same dialog,
/// pre-selected to their own tab, instead of always opening to "Deleted").</summary>
public enum NoteTrashInitialTab
{
    Deleted,
    Orphaned,
}

/// <summary>
/// A single logically-deleted Note in the trash view, with Restore/Permanently-delete commands
/// relayed back to the owning <see cref="NoteTrashViewModel"/> (same callback pattern as
/// <c>NoteTimelineItemViewModel</c>, Step 90-1-14). No mutable/observable state of its own, so
/// this is a plain class rather than an <c>ObservableObject</c>.
/// </summary>
public sealed class NoteTrashItemViewModel
{
    public Note Note { get; }

    public IAsyncRelayCommand RestoreCommand { get; }

    public IAsyncRelayCommand PermanentlyDeleteCommand { get; }

    /// <summary>Font size/foreground color applied to this card's text (Settings &gt; Notes,
    /// independent of Settings &gt; Theme/Fonts), captured at construction time from
    /// <see cref="INotesSettingsManager"/> - same constructor-time-snapshot rationale as
    /// <c>NoteTimelineItemViewModel.BodyFontSize</c>/<c>BodyTextColor</c>.</summary>
    public double BodyFontSize { get; }
    public IndicatorColor BodyTextColor { get; }
    public IndicatorColor BodyBackgroundColor { get; }

    public NoteTrashItemViewModel(
        Note note,
        Func<NoteTrashItemViewModel, Task> onRestoreRequested,
        Func<NoteTrashItemViewModel, Task> onPermanentlyDeleteRequested,
        double bodyFontSize,
        IndicatorColor bodyTextColor,
        IndicatorColor bodyBackgroundColor,
        Func<bool>? canMutate = null)
    {
        Note = note;
        var canExecute = canMutate ?? (() => true);
        RestoreCommand = new AsyncRelayCommand(() => onRestoreRequested(this), canExecute);
        PermanentlyDeleteCommand = new AsyncRelayCommand(() => onPermanentlyDeleteRequested(this), canExecute);
        BodyFontSize = bodyFontSize;
        BodyTextColor = bodyTextColor;
        BodyBackgroundColor = bodyBackgroundColor;
    }
}

/// <summary>
/// Drives the Ticker Note trash view (spec section 9.3): lists logically-deleted Notes, and
/// supports individual restore, individual permanent deletion, and emptying the trash entirely.
/// </summary>
public partial class NoteTrashViewModel : ViewModelBase, IDisposable
{
    private readonly NoteRepository _noteRepository;
    private readonly TickerMetadataNotesCacheSynchronizer _cacheSynchronizer;
    private readonly INotesSettingsManager _notesSettingsManager;
    private readonly IDispatcherService? _dispatcherService;
    private readonly PropertyChangedEventHandler _notesSettingsChangedHandler;
    private readonly IMessenger _messenger;
    private readonly StorageFeatureGate _storageGate;
    private readonly INoteSchemaState? _schemaState;
    private readonly ILogger<NoteTrashViewModel>? _logger;
    private volatile bool _isDisposed;
    private int _schemaDegradationNotified;
    private bool _readFailed;

    public bool IsStorageWritable => !_isDisposed && _storageGate.IsAvailable && _schemaState?.IsDegradedReadOnly != true;

    public string? StorageStatusToolTip => _readFailed
        ? LocalizationManager.Instance["NoteTrash_LoadError"]
        : _schemaState?.IsDegradedReadOnly == true ? LocalizationManager.Instance["Note_ReadOnlyBanner"] : _storageGate.DisabledToolTip;

    /// <summary>Font size/foreground color for every piece of text this dialog renders (Settings &gt;
    /// Notes, independent of Settings &gt; Theme/Fonts). Exposed here (not just on
    /// <see cref="NoteTrashItemViewModel"/>) because the "Orphaned Files" tab's list items are plain
    /// strings with no ViewModel of their own - NoteTrashView.axaml binds those TextBlocks to these
    /// properties via an ancestor binding back to this ViewModel instead.</summary>
    [ObservableProperty]
    private double _bodyFontSize;

    [ObservableProperty]
    private IndicatorColor _bodyTextColor;

    [ObservableProperty]
    private IndicatorColor _bodyBackgroundColor;

    /// <summary>Which TabItem the dialog's TabControl should show first (fix request), set by
    /// DialogService right after resolving this Transient-registered view model, before the window
    /// is shown. Defaults to the "Deleted" tab (index 0).</summary>
    [ObservableProperty]
    private int _selectedTabIndex;

    public ObservableCollection<NoteTrashItemViewModel> DeletedNotes { get; } = new();

    /// <summary>
    /// File names detected by the most recent app-startup orphaned-attachment scan (spec section
    /// 4.5). Populated once, from <see cref="OrphanedAttachmentScanResultHolder"/>, when the dialog
    /// opens - this tab only ever presents the last scan's result; it does not re-scan (a manual
    /// "re-scan" affordance is a candidate for a future pass, not required by Step 90-1-20's scope).
    /// Detection only: nothing in this view model ever deletes a file (spec section 4.5).
    /// </summary>
    public ObservableCollection<string> OrphanedAttachmentFileNames { get; } = new();

    public NoteTrashViewModel(
        NoteRepository noteRepository,
        TickerMetadataNotesCacheSynchronizer cacheSynchronizer,
        OrphanedAttachmentScanResultHolder orphanedAttachmentHolder,
        INotesSettingsManager notesSettingsManager,
        IDispatcherService? dispatcherService = null,
        IMessenger? messenger = null,
        IDataStorageState? dataStorageState = null,
        INoteSchemaState? schemaState = null,
        ILogger<NoteTrashViewModel>? logger = null)
    {
        _messenger = messenger ?? WeakReferenceMessenger.Default;
        _noteRepository = noteRepository;
        _cacheSynchronizer = cacheSynchronizer;
        _notesSettingsManager = notesSettingsManager;
        _dispatcherService = dispatcherService;
        _storageGate = new StorageFeatureGate(dataStorageState);
        _schemaState = schemaState;
        _logger = logger;
        _bodyFontSize = _notesSettingsManager.BodyFontSize;
        _bodyTextColor = _notesSettingsManager.BodyTextColor;
        _bodyBackgroundColor = _notesSettingsManager.BodyBackgroundColor;

        var report = orphanedAttachmentHolder.LatestReport;
        if (report is not null)
        {
            foreach (var fileName in report.OrphanedFileNames)
            {
                OrphanedAttachmentFileNames.Add(fileName);
            }
        }

        // Settings > Notes can change while this dialog is open, same as NoteTimelineViewModel's own
        // subscription - re-snapshot the appearance properties and rebuild DeletedNotes so its cards
        // pick up the new values too. Named delegate (not an inline lambda) so Dispose() can unsubscribe
        // it: INotesSettingsManager is a DI Singleton but this ViewModel is Transient (a new instance is
        // resolved every time the Trash/Orphaned Files dialog opens, per DialogService), so an
        // unsubscribed handler would otherwise accumulate on the Singleton for the app's entire lifetime.
        _notesSettingsChangedHandler = (_, _) =>
        {
            BodyFontSize = _notesSettingsManager.BodyFontSize;
            BodyTextColor = _notesSettingsManager.BodyTextColor;
            BodyBackgroundColor = _notesSettingsManager.BodyBackgroundColor;
            _ = RefreshInBackgroundAsync();
        };
        _notesSettingsManager.PropertyChanged += _notesSettingsChangedHandler;
        // Another process can move a Note to the trash while this dialog is open.
        _messenger.Register<NoteTrashViewModel, NotesChangedExternallyMessage>(this, static (recipient, message) => _ = recipient.RefreshInBackgroundAsync());
        _messenger.Register<NoteTrashViewModel, NoteTimelineViewModel.NotesSchemaDegradedMessage>(this, static (recipient, message) => recipient.QueueSchemaDegradationNotification(message.State));

        _ = RefreshInBackgroundAsync();
    }

    /// <summary>Unsubscribes from the Singleton <see cref="INotesSettingsManager"/> so this
    /// Transient-registered instance can be garbage-collected once its dialog closes. MUST be called
    /// by the dialog's owner (<c>DialogService.ShowNoteTrashDialogAsync</c>) after the dialog closes.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeOnce, 1) != 0) return;
        _isDisposed = true;
        _lifetimeCts.Cancel();

        _notesSettingsManager.PropertyChanged -= _notesSettingsChangedHandler;
        _messenger.Unregister<NotesChangedExternallyMessage>(this);
        _messenger.Unregister<NoteTimelineViewModel.NotesSchemaDegradedMessage>(this);

        GC.SuppressFinalize(this);
    }

    private readonly CancellationTokenSource _lifetimeCts = new();
    private int _disposeOnce;
    private long _latestRefreshGeneration;
    private Task _refreshChain = Task.CompletedTask;
    private readonly object _refreshChainLock = new();

    private sealed record UiRefreshDispatchState(
        NoteTrashViewModel ViewModel,
        long Generation,
        CancellationToken CallerToken,
        CancellationToken LifetimeToken,
        bool Succeeded,
        IReadOnlyList<Note>? DeletedNotes);

    internal void SetLatestRefreshGenerationForTest(long generation)
    {
        lock (_refreshChainLock)
        {
            _latestRefreshGeneration = generation;
        }
    }

    /// <summary>
    /// Reloads the trash list. Calls are serialized onto a single chain (same rationale as
    /// <c>NoteTimelineViewModel.RefreshAsync</c>, Step 90-1-14): the constructor's fire-and-forget
    /// initial load and any later caller (a restore/delete action, a test) must not interleave
    /// their <see cref="DeletedNotes"/> Clear/Add mutations.
    /// </summary>
    public Task RefreshAsync(CancellationToken ct = default)
    {
        if (_isDisposed) return Task.CompletedTask;
        if (ct.IsCancellationRequested) return Task.FromCanceled(ct);

        lock (_refreshChainLock)
        {
            if (_isDisposed) return Task.CompletedTask;
            if (ct.IsCancellationRequested) return Task.FromCanceled(ct);

            long generation = checked(_latestRefreshGeneration + 1);
            _latestRefreshGeneration = generation;

            _refreshChain = _refreshChain.ContinueWith(
                static (_, state) =>
                {
                    var (vm, gen, token) = ((NoteTrashViewModel, long, CancellationToken))state!;
                    return vm.RefreshCoreAsync(gen, token);
                },
                (this, generation, ct),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();

            return _refreshChain;
        }
    }

    private async Task RefreshInBackgroundAsync()
    {
        try { await RefreshAsync().ConfigureAwait(false); }
        catch (OperationCanceledException) when (_isDisposed || _lifetimeCts.IsCancellationRequested)
        {
            // Expected during disposal/shutdown while a background refresh was queued or waiting on UI dispatch.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning("Cannot refresh the Notes Trash list ({ErrorType}).", ex.GetType().Name);
        }
    }

    private async Task RefreshCoreAsync(long generation, CancellationToken ct)
    {
        CancellationToken lifetimeToken = _lifetimeCts.Token;
        if (_isDisposed || lifetimeToken.IsCancellationRequested)
        {
            if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
            throw new OperationCanceledException(lifetimeToken);
        }

        ct.ThrowIfCancellationRequested();

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetimeToken);
        CancellationToken linkedToken = linkedCts.Token;

        IReadOnlyList<Note> deleted;
        try
        {
            deleted = await _noteRepository.GetAllDeletedAsync(linkedToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ExceptionDispatchInfo edi = ExceptionDispatchInfo.Capture(ex);
            var failState = new UiRefreshDispatchState(this, generation, ct, lifetimeToken, Succeeded: false, DeletedNotes: null);
            await PostAsyncToUi(
                static state =>
                {
                    state.ViewModel.ApplyRefreshOutcomeOnUi(state);
                    return Task.CompletedTask;
                },
                failState).WaitAsync(linkedToken).ConfigureAwait(false);

            linkedToken.ThrowIfCancellationRequested();
            edi.Throw();
            return;
        }

        var successState = new UiRefreshDispatchState(this, generation, ct, lifetimeToken, Succeeded: true, DeletedNotes: deleted);
        await PostAsyncToUi(
            static state =>
            {
                state.ViewModel.ApplyRefreshOutcomeOnUi(state);
                return Task.CompletedTask;
            },
            successState).WaitAsync(linkedToken).ConfigureAwait(false);
    }

    private void ApplyRefreshOutcomeOnUi(UiRefreshDispatchState state)
    {
        if (_isDisposed || state.LifetimeToken.IsCancellationRequested || state.CallerToken.IsCancellationRequested)
        {
            return;
        }

        if (state.Generation != Volatile.Read(ref _latestRefreshGeneration))
        {
            return;
        }

        if (!state.Succeeded)
        {
            SetReadFailed(true);
            return;
        }

        SetReadFailed(false);
        DeletedNotes.Clear();
        if (state.DeletedNotes is null)
        {
            return;
        }

        foreach (var note in state.DeletedNotes)
        {
            DeletedNotes.Add(new NoteTrashItemViewModel(
                note,
                HandleRestoreRequestedAsync,
                HandlePermanentlyDeleteRequestedAsync,
                _notesSettingsManager.BodyFontSize,
                _notesSettingsManager.BodyTextColor,
                _notesSettingsManager.BodyBackgroundColor,
                () => IsStorageWritable));
        }
    }

    private void SetReadFailed(bool failed)
    {
        if (_isDisposed || failed == _readFailed) return;
        _readFailed = failed;
        OnPropertyChanged(nameof(StorageStatusToolTip));
    }

    private void QueueSchemaDegradationNotification(INoteSchemaState state)
    {
        if (_isDisposed || !ReferenceEquals(state, _schemaState) || !state.IsDegradedReadOnly ||
            Interlocked.Exchange(ref _schemaDegradationNotified, 1) != 0) return;
        PostToUi(() =>
        {
            if (_isDisposed) return;
            OnPropertyChanged(nameof(IsStorageWritable));
            OnPropertyChanged(nameof(StorageStatusToolTip));
            EmptyTrashCommand.NotifyCanExecuteChanged();
            foreach (var item in DeletedNotes)
            {
                item.RestoreCommand.NotifyCanExecuteChanged();
                item.PermanentlyDeleteCommand.NotifyCanExecuteChanged();
            }
        });
    }

    private void PostToUi(Action action)
    {
        if (_dispatcherService is not null)
        {
            _dispatcherService.Post(action);
        }
        else if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            global::Avalonia.Threading.Dispatcher.UIThread.Post(action);
        }
    }

    private Task PostAsyncToUi<TState>(Func<TState, Task> action, TState state)
    {
        if (_dispatcherService is not null)
        {
            return _dispatcherService.PostAsync(action, state);
        }

        if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            return action(state);
        }

        return global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => action(state));
    }

    private async Task<bool> TryMutateAsync(Func<Task> mutation)
    {
        if (!IsStorageWritable) return false;
        try
        {
            await mutation().ConfigureAwait(false);
            return true;
        }
        catch (NoteDatabaseDegradedReadOnlyException)
        {
            if (_schemaState is { } state) QueueSchemaDegradationNotification(state);
            return false;
        }
    }

    /// <summary>Physically removes every Note currently in the trash, along with their attachment files (spec section 4.6).</summary>
    [RelayCommand(CanExecute = nameof(IsStorageWritable))]
    private async Task EmptyTrashAsync()
    {
        if (!await TryMutateAsync(() => _noteRepository.EmptyTrashAsync()).ConfigureAwait(false)) return;
        await FinishCommittedMutationAsync().ConfigureAwait(false);
    }

    private async Task HandleRestoreRequestedAsync(NoteTrashItemViewModel item)
    {
        if (!await TryMutateAsync(() => _noteRepository.RestoreAsync(item.Note.Id)).ConfigureAwait(false)) return;

        await FinishCommittedMutationAsync(item.Note.RelatedTicker).ConfigureAwait(false);
    }

    private async Task HandlePermanentlyDeleteRequestedAsync(NoteTrashItemViewModel item)
    {
        // Permanent deletion of an already soft-deleted Note does not change which Note is the
        // "latest active" one for its ticker (it was already excluded from that calculation when
        // it was soft-deleted), so no cache recalculation trigger applies here (spec section 4.4
        // lists only create/edit/soft-delete/restore as triggers).
        if (!await TryMutateAsync(() => _noteRepository.PermanentlyDeleteAsync(item.Note.Id)).ConfigureAwait(false)) return;
        await FinishCommittedMutationAsync().ConfigureAwait(false);
    }

    private async Task FinishCommittedMutationAsync(string? restoredTicker = null)
    {
        // A restore updates its derived cache only when Notes can still be read. The repository
        // mutation is already committed, so a known refusal here must not be reported as a failed write.
        if (!string.IsNullOrWhiteSpace(restoredTicker))
        {
            try { await _cacheSynchronizer.RecalculateNotesCacheAsync(restoredTicker).ConfigureAwait(false); }
            catch (NoteDatabaseDegradedReadOnlyException) { ReportCommittedReadRefusal("cache"); }
        }

        // Explicit RefreshAsync callers still receive the actual read error. Only the already
        // committed command contains this known refusal after RefreshAsync updates the list status.
        try { await RefreshAsync().ConfigureAwait(false); }
        catch (NoteDatabaseDegradedReadOnlyException) { ReportCommittedReadRefusal("list"); }
    }

    private void ReportCommittedReadRefusal(string followUp)
    {
        if (_schemaState is { } state) QueueSchemaDegradationNotification(state);
        _logger?.LogWarning("Notes Trash change committed, but the {FollowUp} refresh was refused in degraded read-only mode.", followUp);
    }
}
