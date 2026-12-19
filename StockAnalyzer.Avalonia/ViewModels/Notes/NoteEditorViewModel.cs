using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Avalonia.ViewModels.Notes;

/// <summary>An image the user picked in this session but has not yet been validated/saved to disk.
/// <paramref name="Preview"/> is null when decoding fails - staging never blocks on a bad preview,
/// real validation still happens in <see cref="AttachmentRepository.SaveAsync"/> at Save.</summary>
public sealed record PendingImageAttachment(byte[] Bytes, string OriginalFileName, Guid LocalId, Bitmap? Preview);

/// <summary>
/// Edits and saves a single Note: Body, related ticker, chart anchor, pending image attachments,
/// and link URLs (spec sections 3, 6.1, 8). Constructed fresh for "create" and via
/// <see cref="LoadForEdit"/> for "edit" (spec section 9.2's Note editing = minor corrections only).
/// </summary>
public partial class NoteEditorViewModel : ViewModelBase, IDisposable
{
    public const int BodySoftWarningUtf8Bytes = 49_152;
    public const int BodyMaxUtf8Bytes = 65_536;

    private readonly NoteRepository _noteRepository;
    private readonly AttachmentRepository _attachmentRepository;
    private readonly TickerMetadataNotesCacheSynchronizer _cacheSynchronizer;
    private readonly IMarketDataProvider _marketDataProvider;
    private readonly IDispatcherService _dispatcherService;
    private readonly INotesSettingsManager _notesSettingsManager;
    private readonly ILogger<NoteEditorViewModel>? _logger;
    private readonly object _lifetimeGate = new();
    private readonly OwnedPendingAttachments _pendingAttachments;
    private EditorLifetime _lifetime;

    private enum EditorLifetime { ActiveIdle, ActiveSaving, DisposeRequested, Disposed }

    // Instance-local gate used by focused attachment-lifetime tests.
    internal Func<Task>? BeforePendingAttachmentWriteAsync { get; set; }

    // Read-only mode (the Data folder is not writable): the timeline does not open the editor then; this keeps Save from running if it is opened anyway.
    private readonly StockAnalyzer.Avalonia.Services.StorageFeatureGate _storageGate;
    private readonly INoteSchemaState? _schemaState;

    /// <summary>The reason Save is disabled in read-only mode; null while saving is possible.</summary>
    public string? StorageDisabledToolTip => _schemaState?.IsDegradedReadOnly == true
        ? Services.LocalizationManager.Instance["Note_ReadOnlyBanner"]
        : _storageGate.DisabledToolTip;

    internal void NotifyWriteAccessChanged()
    {
        SaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(StorageDisabledToolTip));
    }

    /// <summary>Soft warning displayed when the UTF-8 body byte count reaches <see cref="BodySoftWarningUtf8Bytes"/> (saving remains allowed).</summary>
    [ObservableProperty]
    private string? _bodyLengthWarningMessage;

    /// <summary>Error displayed when the UTF-8 body byte count exceeds <see cref="BodyMaxUtf8Bytes"/> (saving is disabled).</summary>
    [ObservableProperty]
    private string? _bodyLengthErrorMessage;

    private Guid? _editingNoteId;
    private DateTime _originalCreatedAt;
    private string? _originalRelatedTicker;
    private ImmutableArray<Guid> _existingAttachmentIds = ImmutableArray<Guid>.Empty;
    private Guid? _quotedNoteId;
    private Guid? _parentNoteId;

    // The stored Note this editor's text started from; saving an edit is refused once the stored Note no longer matches it.
    private Note? _baseline;

    /// <summary>Why the last Save wrote nothing: the Note was changed outside this editor. Null otherwise.</summary>
    [ObservableProperty]
    private string? _saveConflictMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _body = string.Empty;

    [ObservableProperty]
    private string? _relatedTicker;

    [ObservableProperty]
    private DateTime? _chartAnchorDate;

    [ObservableProperty]
    private TimeFrame? _chartTimeframe;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private DateTime? _catalystDate;

    /// <summary>Images picked but not yet passed through <see cref="AttachmentRepository.SaveAsync"/>.</summary>
    public ObservableCollection<PendingImageAttachment> PendingAttachments => _pendingAttachments;

    /// <summary>Human-readable failure reasons for attachments skipped during the last Save (spec section 8: one bad image never blocks the rest).</summary>
    public ObservableCollection<string> AttachmentErrors { get; } = new();

    /// <summary>The Note persisted by the most recent successful Save.</summary>
    public Note? SavedNote { get; private set; }

    public bool IsEditingExistingNote => _editingNoteId.HasValue;

    /// <summary>Every known ticker symbol, for the "Related ticker" AutoCompleteBox - same source
    /// and suggestion UX as MainWindow's own Symbol AutoCompleteBox (fix request #3).</summary>
    public ObservableCollection<string> AvailableTickers { get; } = new();

    /// <summary>Live pass-through of the configured thumbnail size (Settings &gt; Notes), so pending-attachment
    /// previews in the compose panel match the size used for posted Notes' thumbnail row.</summary>
    public double ThumbnailSizePixels => _notesSettingsManager.ThumbnailSizePixels;

    public NoteEditorViewModel(
        NoteRepository noteRepository,
        AttachmentRepository attachmentRepository,
        TickerMetadataNotesCacheSynchronizer cacheSynchronizer,
        IMarketDataProvider marketDataProvider,
        IDispatcherService dispatcherService,
        INotesSettingsManager notesSettingsManager,
        ILogger<NoteEditorViewModel>? logger = null,
        StockAnalyzer.Core.Common.IDataStorageState? dataStorageState = null,
        INoteSchemaState? schemaState = null)
    {
        _storageGate = new StockAnalyzer.Avalonia.Services.StorageFeatureGate(dataStorageState);
        _schemaState = schemaState;
        _noteRepository = noteRepository;
        _attachmentRepository = attachmentRepository;
        _cacheSynchronizer = cacheSynchronizer;
        _marketDataProvider = marketDataProvider;
        _dispatcherService = dispatcherService;
        _notesSettingsManager = notesSettingsManager;
        _logger = logger ?? NullLogger<NoteEditorViewModel>.Instance;
        _pendingAttachments = new OwnedPendingAttachments(this);

        _ = LoadAvailableTickersAsync();
    }

    /// <summary>
    /// Populates <see cref="AvailableTickers"/> (bound to the "Related ticker" AutoCompleteBox's
    /// ItemsSource) on the UI thread, same pattern as ChartViewModel's own ticker-list load - the
    /// prior implementation mutated this ObservableCollection straight off the background thread
    /// that GetAvailableTickersAsync().ConfigureAwait(false) resumed on, so the suggestion list
    /// never reliably reached the UI (fix request #1, 2nd round).
    /// </summary>
    private async Task LoadAvailableTickersAsync()
    {
        var tickers = await _marketDataProvider.GetAvailableTickersAsync().ConfigureAwait(false);
        _dispatcherService.Post(() =>
        {
            lock (_lifetimeGate)
            {
                if (_lifetime is EditorLifetime.DisposeRequested or EditorLifetime.Disposed) return;
                AvailableTickers.Clear();
                foreach (var ticker in tickers) AvailableTickers.Add(ticker);
            }
        });
    }

    /// <summary>Populates every field from an existing Note so Save performs an update instead of a create.</summary>
    public void LoadForEdit(Note note)
    {
        if (!CanChangePendingAttachments()) return;
        _editingNoteId = note.Id;
        _originalCreatedAt = note.CreatedAt;
        _originalRelatedTicker = note.RelatedTicker;
        _existingAttachmentIds = note.AttachmentIds;
        _quotedNoteId = note.QuotedNoteId;
        _parentNoteId = note.ParentNoteId;
        _baseline = note;
        SaveConflictMessage = null;

        Body = note.Body;
        RelatedTicker = note.RelatedTicker;
        ChartAnchorDate = note.ChartAnchorDate;
        ChartTimeframe = note.ChartTimeframe;
        IsPinned = note.IsPinned;
        CatalystDate = note.CatalystDate;

        ClearPendingAttachments();
        AttachmentErrors.Clear();
    }

    /// <summary>Resets the editor to a fresh "create" state pre-linked as a quote of <paramref name="quotedNote"/> (spec section 6: Quote). Save will create a brand-new Note whose <see cref="Note.QuotedNoteId"/> points back to it; this is never treated as editing <paramref name="quotedNote"/> itself.</summary>
    public void LoadForQuote(Note quotedNote) => BeginThreadedNote(quotedNoteId: quotedNote.Id, parentNoteId: null);

    /// <summary>Resets the editor to a fresh "create" state pre-linked as a reply to <paramref name="parentNote"/> (spec section 6: Reply Chain). Save will create a brand-new Note whose <see cref="Note.ParentNoteId"/> points back to it, forming a thread; this is never treated as editing <paramref name="parentNote"/> itself.</summary>
    public void LoadForReply(Note parentNote) => BeginThreadedNote(quotedNoteId: null, parentNoteId: parentNote.Id);

    private void BeginThreadedNote(Guid? quotedNoteId, Guid? parentNoteId)
    {
        if (!CanChangePendingAttachments()) return;
        _editingNoteId = null;
        _originalRelatedTicker = null;
        _existingAttachmentIds = ImmutableArray<Guid>.Empty;
        _quotedNoteId = quotedNoteId;
        _parentNoteId = parentNoteId;
        _baseline = null;
        SaveConflictMessage = null;

        Body = string.Empty;
        RelatedTicker = null;
        ChartAnchorDate = null;
        ChartTimeframe = null;
        IsPinned = false;
        CatalystDate = null;

        ClearPendingAttachments();
        AttachmentErrors.Clear();
    }

    /// <summary>Stages a picked image for saving on the next Save. Actual validation happens in
    /// <see cref="AttachmentRepository.SaveAsync"/> during Save; a preview decode failure here never
    /// blocks staging, it just leaves <see cref="PendingImageAttachment.Preview"/> null.
    /// <paramref name="localId"/> defaults to a freshly generated Guid when the caller has not
    /// already embedded a matching <see cref="NoteImageTokenExtractor"/> placeholder token via
    /// <see cref="InsertImagePlaceholder"/> (Image Display Mode = Attachment List: no token needed).</summary>
    public void AddPendingAttachment(byte[] bytes, string originalFileName, Guid? localId = null)
    {
        if (!CanChangePendingAttachments()) return;
        Bitmap? preview = null;
        try
        {
            using var stream = new MemoryStream(bytes);
            preview = new Bitmap(stream);
        }
        catch
        {
            // Not a decodable image (or a transient decode failure) - staging still proceeds without a preview.
        }

        lock (_lifetimeGate)
        {
            if (_lifetime == EditorLifetime.ActiveIdle)
                _pendingAttachments.Add(new PendingImageAttachment(bytes, originalFileName, localId ?? Guid.NewGuid(), preview));
            else preview?.Dispose();
        }
    }

    /// <summary>Embeds a <see cref="NoteImageTokenExtractor"/> placeholder token for
    /// <paramref name="localId"/> at <paramref name="caretIndex"/> in Body (Image Display Mode =
    /// Inline: an attached image renders at its original text-cursor position). Called before
    /// <see cref="AddPendingAttachment"/> stages the same <paramref name="localId"/>, so the token
    /// and the staged attachment share an identity until <see cref="SavePendingAttachmentsAsync"/>
    /// replaces it with the real AttachmentId (or strips it on a failed Save).</summary>
    public void InsertImagePlaceholder(int caretIndex, Guid localId)
    {
        lock (_lifetimeGate)
        {
            if (_lifetime != EditorLifetime.ActiveIdle) return;
            var token = NoteImageTokenExtractor.Build(localId);
            var index = Math.Clamp(caretIndex, 0, Body.Length);
            Body = Body.Insert(index, token);
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangePendingAttachments))]
    private void RemovePendingAttachment(PendingImageAttachment? attachment)
    {
        if (attachment is not null && CanChangePendingAttachments()) _pendingAttachments.Remove(attachment);
    }

    private void ClearPendingAttachments() => _pendingAttachments.Clear();

    private bool CanChangePendingAttachments()
    {
        lock (_lifetimeGate) return _lifetime == EditorLifetime.ActiveIdle;
    }

    // Keep the existing observable public surface, but bind its resource ownership to this editor.
    // External collection edits must not detach or evict an attachment while an operation owns it.
    private sealed class OwnedPendingAttachments(NoteEditorViewModel owner) : ObservableCollection<PendingImageAttachment>
    {
        protected override void InsertItem(int index, PendingImageAttachment item)
        {
            lock (owner._lifetimeGate)
                if (owner._lifetime == EditorLifetime.ActiveIdle) base.InsertItem(index, item);
        }

        protected override void RemoveItem(int index)
        {
            lock (owner._lifetimeGate)
            {
                if (owner._lifetime != EditorLifetime.ActiveIdle) return;
                var removed = Items[index];
                try { base.RemoveItem(index); }
                finally { ReleaseIfDetached(removed.Preview); }
            }
        }

        protected override void SetItem(int index, PendingImageAttachment item)
        {
            lock (owner._lifetimeGate)
            {
                if (owner._lifetime != EditorLifetime.ActiveIdle) return;
                var removed = Items[index];
                try { base.SetItem(index, item); }
                finally { ReleaseIfDetached(removed.Preview); }
            }
        }

        protected override void MoveItem(int oldIndex, int newIndex)
        {
            lock (owner._lifetimeGate)
                if (owner._lifetime == EditorLifetime.ActiveIdle) base.MoveItem(oldIndex, newIndex);
        }

        protected override void ClearItems()
        {
            lock (owner._lifetimeGate)
                if (owner._lifetime == EditorLifetime.ActiveIdle) ReleaseAll();
        }

        internal void ReleaseAll()
        {
            if (Count == 0) return;
            var previews = new HashSet<Bitmap>(ReferenceEqualityComparer.Instance);
            foreach (var item in Items)
                if (item.Preview is { } preview) previews.Add(preview);
            try { base.ClearItems(); }
            finally
            {
                foreach (var preview in previews) ReleaseIfDetached(preview);
            }
        }

        private void ReleaseIfDetached(Bitmap? preview)
        {
            if (preview is not null && !Items.Any(item => ReferenceEquals(item.Preview, preview)))
                preview.Dispose();
        }
    }

    partial void OnBodyChanged(string value)
    {
        int byteCount = Encoding.UTF8.GetByteCount(value ?? string.Empty);
        if (byteCount > BodyMaxUtf8Bytes)
        {
            BodyLengthWarningMessage = null;
            BodyLengthErrorMessage = string.Format(
                Services.LocalizationManager.Instance["Note_BodyLengthError"],
                byteCount,
                BodyMaxUtf8Bytes);
        }
        else if (byteCount >= BodySoftWarningUtf8Bytes)
        {
            BodyLengthErrorMessage = null;
            BodyLengthWarningMessage = string.Format(
                Services.LocalizationManager.Instance["Note_BodyLengthWarning"],
                byteCount,
                BodyMaxUtf8Bytes);
        }
        else
        {
            BodyLengthWarningMessage = null;
            BodyLengthErrorMessage = null;
        }
    }

    private bool CanSave()
    {
        lock (_lifetimeGate)
            return _lifetime == EditorLifetime.ActiveIdle && CanSaveDraft();
    }

    private bool CanSaveDraft() =>
        _storageGate.IsAvailable && _schemaState?.IsDegradedReadOnly != true &&
        !string.IsNullOrWhiteSpace(Body) && Encoding.UTF8.GetByteCount(Body) <= BodyMaxUtf8Bytes;

    private void NotifyOperationAvailability()
    {
        SaveCommand.NotifyCanExecuteChanged();
        RemovePendingAttachmentCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        lock (_lifetimeGate)
        {
            if (_lifetime is EditorLifetime.DisposeRequested or EditorLifetime.Disposed) return;
            if (_lifetime == EditorLifetime.ActiveSaving)
            {
                _lifetime = EditorLifetime.DisposeRequested;
                return; // The in-flight operation releases its own previews in finally.
            }
            _lifetime = EditorLifetime.Disposed;
        }

        void Release()
        {
            lock (_lifetimeGate) _pendingAttachments.ReleaseAll();
        }
        if (_dispatcherService.CheckAccess()) Release();
        else _dispatcherService.Post(Release);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Extracts hashtags and URLs directly from Body (both are auto-derived, spec sections 3.1 and
    /// 8 - there is no separate manual URL input), saves any pending image attachments (skipping -
    /// not failing on - any that don't pass validation), then creates or updates the Note, and
    /// finally recalculates the TickerMetadata.Notes cache for the affected ticker(s) (spec section 4.4).
    /// An edit of a Note that was changed outside this editor writes nothing: <see cref="SaveConflictMessage"/> says why,
    /// <see cref="SavedNote"/> stays as it was and the typed text and staged images are kept.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave), AllowConcurrentExecutions = false)]
    private Task SaveAsync() => RunSaveOperationAsync(null);

    // The parent uses the identical child operation with a per-invocation commit callback. It never
    // reads stale SavedNote to decide what the currently admitted command persisted.
    internal Task SaveForTimelineAsync(Action<Note> onCommitted) => RunSaveOperationAsync(onCommitted);

    private async Task RunSaveOperationAsync(Action<Note>? onCommitted)
    {
        lock (_lifetimeGate)
        {
            if (_lifetime != EditorLifetime.ActiveIdle || !CanSaveDraft()) return;
            _lifetime = EditorLifetime.ActiveSaving;
        }
        Note? previousCommit = SavedNote;
        try
        {
            NotifyOperationAvailability();
            await SaveCoreAsync(onCommitted);
        }
        finally
        {
            bool notifyIdle;
            lock (_lifetimeGate)
            {
                try
                {
                    if (_lifetime == EditorLifetime.DisposeRequested || !ReferenceEquals(previousCommit, SavedNote))
                        _pendingAttachments.ReleaseAll();
                }
                finally
                {
                    _lifetime = _lifetime == EditorLifetime.DisposeRequested ? EditorLifetime.Disposed : EditorLifetime.ActiveIdle;
                }
                notifyIdle = _lifetime == EditorLifetime.ActiveIdle;
            }
            if (notifyIdle) NotifyOperationAvailability();
        }
    }

    private async Task SaveCoreAsync(Action<Note>? onCommitted)
    {
        SaveConflictMessage = null;
        if (_editingNoteId is { } editedId)
        {
            // Looked at before the images are saved; the write below checks again inside its own transaction.
            var stored = await _noteRepository.GetByIdAsync(editedId);
            if (stored is null || !NoteRepository.HasSameContent(stored, _baseline!))
            {
                ReportSaveConflict();
                return;
            }
        }

        // Derived from the text as typed, before the pending image tokens are rewritten below.
        var derived = NoteDerivedFields.Apply(new Note(Guid.Empty, Body, default, default) { CatalystDate = CatalystDate });
        var originalBody = Body;
        var newlySavedAttachmentIds = await SavePendingAttachmentsAsync();
        var now = DateTime.Now;
        var previousRelatedTicker = _originalRelatedTicker;

        Note noteToSave;
        if (_editingNoteId is { } id)
        {
            noteToSave = new Note(id, Body, _originalCreatedAt, now)
            {
                ChartAnchorDate = ChartAnchorDate,
                ChartTimeframe = ChartTimeframe,
                RelatedTicker = RelatedTicker,
                Hashtags = derived.Hashtags,
                AttachmentIds = _existingAttachmentIds.AddRange(newlySavedAttachmentIds),
                LinkUrls = derived.LinkUrls,
                IsPinned = IsPinned,
                QuotedNoteId = _quotedNoteId,
                ParentNoteId = _parentNoteId,
                CatalystDate = derived.CatalystDate,
            };
            Note? written;
            try
            {
                written = await _noteRepository.UpdateIfUnchangedAsync(noteToSave, _baseline!);
            }
            catch
            {
                await DiscardNewAttachmentsAsync(originalBody, newlySavedAttachmentIds);
                throw;
            }

            if (written is null)
            {
                await DiscardNewAttachmentsAsync(originalBody, newlySavedAttachmentIds);
                ReportSaveConflict();
                return;
            }

            noteToSave = written; // carries the stored pin state, which an edit never writes
        }
        else
        {
            noteToSave = new Note(Guid.NewGuid(), Body, now, now)
            {
                ChartAnchorDate = ChartAnchorDate,
                ChartTimeframe = ChartTimeframe,
                RelatedTicker = RelatedTicker,
                Hashtags = derived.Hashtags,
                AttachmentIds = newlySavedAttachmentIds,
                LinkUrls = derived.LinkUrls,
                IsPinned = IsPinned,
                QuotedNoteId = _quotedNoteId,
                ParentNoteId = _parentNoteId,
                CatalystDate = derived.CatalystDate,
            };
            await _noteRepository.CreateAsync(noteToSave);
        }

        SavedNote = noteToSave;
        onCommitted?.Invoke(noteToSave);
        _baseline = noteToSave;
        _editingNoteId = noteToSave.Id;
        _originalCreatedAt = noteToSave.CreatedAt;
        _originalRelatedTicker = noteToSave.RelatedTicker;
        _existingAttachmentIds = noteToSave.AttachmentIds;
        _quotedNoteId = noteToSave.QuotedNoteId;
        _parentNoteId = noteToSave.ParentNoteId;

        await RecalculateCacheForAffectedTickersAsync(previousRelatedTicker, noteToSave.RelatedTicker);

        _logger?.LogDebug("Saved Note {NoteId} (ticker: {Ticker}).", noteToSave.Id, noteToSave.RelatedTicker ?? "(none)");
    }

    private void ReportSaveConflict()
        => SaveConflictMessage = Services.LocalizationManager.Instance["Notes_SaveConflict"];

    /// <summary>After an edit that was not written: the staged images stay staged, their tokens return to the text, and what was already
    /// stored for them is removed.</summary>
    private async Task DiscardNewAttachmentsAsync(string originalBody, ImmutableArray<Guid> newlySavedAttachmentIds)
    {
        Body = originalBody;
        try
        {
            await _attachmentRepository.DeleteIfUnreferencedAsync(newlySavedAttachmentIds);
        }
        catch (Exception ex)
        {
            // The orphan scan of the next start reports what stayed; the reason the save failed must not be replaced by this one.
            _logger?.LogWarning(ex, "Attachments of an unsaved Note edit could not be removed.");
        }
    }

    private async Task<ImmutableArray<Guid>> SavePendingAttachmentsAsync()
    {
        AttachmentErrors.Clear();
        var savedIds = ImmutableArray.CreateBuilder<Guid>();

        foreach (var pending in PendingAttachments.ToList())
        {
            if (BeforePendingAttachmentWriteAsync is { } beforeWrite) await beforeWrite();
            var result = await _attachmentRepository.SaveAsync(pending.Bytes, pending.OriginalFileName);
            if (result.Success && result.Attachment is not null)
            {
                savedIds.Add(result.Attachment.Id);
                Body = NoteImageTokenExtractor.ReplaceToken(Body, pending.LocalId, result.Attachment.Id);
            }
            else
            {
                AttachmentErrors.Add($"{pending.OriginalFileName}: {result.FailureReason}");
                Body = NoteImageTokenExtractor.RemoveToken(Body, pending.LocalId);
            }
        }

        return savedIds.ToImmutable();
    }

    private async Task RecalculateCacheForAffectedTickersAsync(string? previousTicker, string? currentTicker)
    {
        if (!string.IsNullOrWhiteSpace(currentTicker))
        {
            await _cacheSynchronizer.RecalculateNotesCacheAsync(currentTicker);
        }

        if (!string.IsNullOrWhiteSpace(previousTicker) &&
            !string.Equals(previousTicker, currentTicker, StringComparison.OrdinalIgnoreCase))
        {
            await _cacheSynchronizer.RecalculateNotesCacheAsync(previousTicker);
        }
    }
}

