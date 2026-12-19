using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels.Notes;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels.Notes;

/// <summary>
/// The application side of Notes written elsewhere: an edit or a pin from a stale view overwrites nothing, and the monitor refreshes the
/// open views. Every view model here listens on its own messenger, so no other test receives the messages.
/// </summary>
public sealed class NoteExternalChangeTests : IDisposable
{
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(20);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_note_external_change_" + Guid.NewGuid().ToString("N"));
    private readonly WeakReferenceMessenger _messenger = new();
    private readonly SynchronousDispatcherService _dispatcher = new();

    public NoteExternalChangeTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_directory, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    private async Task<(NoteTimelineViewModel Timeline, NoteRepository Notes)> CreateTimelineAsync()
    {
        var (timeline, notes, _) = await NoteTimelineTestFixture.CreateTimelineAsync(_directory, messenger: _messenger);
        return (timeline, notes);
    }

    private NoteDatabaseConnectionManager Connections() => new(NullLogger<NoteDatabaseConnectionManager>.Instance, _directory);

    private NoteExternalWriteService ExternalWriter()
        => new(NotesDatabaseLocation.FromDirectory(_directory), new NoteWriteSettings(AllowModifyAppNotes: true));

    private static async Task<Note> AddAsync(NoteRepository notes, string body)
    {
        var note = new Note(Guid.NewGuid(), body, DateTime.Now, DateTime.Now);
        await notes.CreateAsync(note);
        return (await notes.GetByIdAsync(note.Id))!;
    }

    private async Task ChangeExternallyAsync(Note note, string body)
    {
        var request = new NoteUpdateRequest(note.Id, NoteRevision.Of(note), body, null, null, null, null, new System.Collections.Generic.HashSet<string>());
        Assert.Equal(NoteWriteStatus.Updated, (await ExternalWriter().UpdateAsync(request, "test")).Status);
    }

    private static async Task<bool> EventuallyAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Ceiling;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }

        return condition();
    }

    private static byte[] PngBytes()
    {
        using var bitmap = new SKBitmap(8, 8);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private int AttachmentFileCount()
    {
        var folder = Path.Combine(_directory, "Attachments");
        return Directory.Exists(folder) ? Directory.GetFiles(folder).Length : 0;
    }

    private async Task<long> AttachmentRowCountAsync()
    {
        using var connection = await Connections().OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Attachments;";
        return (long)(await command.ExecuteScalarAsync())!;
    }

    // A-1
    [Fact]
    public async Task AnEditOfANoteChangedElsewhere_IsRefused_AndKeepsTheTypedText()
    {
        var (timeline, notes) = await CreateTimelineAsync();
        using var _ = timeline;
        var note = await AddAsync(notes, "original");
        await timeline.RefreshAsync();
        timeline.DisplayedNotes.Single().EditCommand.Execute(null);
        var editor = timeline.EditingNote!;
        editor.Body = "typed in the app";
        await ChangeExternallyAsync(note, "written elsewhere");

        await timeline.SaveEditCommand.ExecuteAsync(null);

        Assert.Same(editor, timeline.EditingNote);
        Assert.Null(editor.SavedNote);
        Assert.Equal("typed in the app", editor.Body);
        Assert.Equal(LocalizationManager.Instance["Notes_SaveConflict"], editor.SaveConflictMessage);
        Assert.Equal("written elsewhere", (await notes.GetByIdAsync(note.Id))!.Body);

        // Reopening starts from the stored Note again and saves.
        editor.LoadForEdit((await notes.GetByIdAsync(note.Id))!);
        Assert.Null(editor.SaveConflictMessage);
        editor.Body = "merged by the user";
        await timeline.SaveEditCommand.ExecuteAsync(null);
        Assert.Null(timeline.EditingNote);
        Assert.Equal("merged by the user", (await notes.GetByIdAsync(note.Id))!.Body);
    }

    [Fact]
    public async Task AnEditOfANoteTrashedElsewhere_IsRefused_AndDoesNotRestoreIt()
    {
        var (timeline, notes) = await CreateTimelineAsync();
        using var _ = timeline;
        var note = await AddAsync(notes, "original");
        await timeline.RefreshAsync();
        timeline.DisplayedNotes.Single().EditCommand.Execute(null);
        timeline.EditingNote!.Body = "typed in the app";
        Assert.Equal(NoteWriteStatus.Deleted, (await ExternalWriter().SoftDeleteAsync(note.Id, NoteRevision.Of(note), "test")).Status);

        await timeline.SaveEditCommand.ExecuteAsync(null);

        Assert.NotNull(timeline.EditingNote!.SaveConflictMessage);
        Assert.True((await notes.GetByIdAsync(note.Id))!.IsDeleted);
    }

    // A-2
    [Fact]
    public async Task PinningAStaleCard_ChangesOnlyThePin()
    {
        var (timeline, notes) = await CreateTimelineAsync();
        using var _ = timeline;
        var note = await AddAsync(notes, "original");
        await timeline.RefreshAsync();
        var staleCard = timeline.DisplayedNotes.Single();
        await ChangeExternallyAsync(note, "written elsewhere");

        await staleCard.TogglePinnedCommand.ExecuteAsync(null);

        var stored = (await notes.GetByIdAsync(note.Id))!;
        Assert.True(stored.IsPinned);
        Assert.Equal("written elsewhere", stored.Body);
    }

    // A-6
    [Fact]
    public async Task APinSetWhileTheEditorIsOpen_SurvivesSave()
    {
        var (timeline, notes) = await CreateTimelineAsync();
        using var _ = timeline;
        var note = await AddAsync(notes, "original");
        await timeline.RefreshAsync();
        timeline.DisplayedNotes.Single().EditCommand.Execute(null);
        var editor = timeline.EditingNote!;
        editor.Body = "edited";
        await notes.SetPinnedAsync(note.Id, true);

        await timeline.SaveEditCommand.ExecuteAsync(null);

        Assert.Null(editor.SaveConflictMessage);
        Assert.True(editor.SavedNote!.IsPinned);
        var stored = (await notes.GetByIdAsync(note.Id))!;
        Assert.True(stored.IsPinned);
        Assert.Equal("edited", stored.Body);
    }

    // A-7: the change arrives after the images were stored, between the first look and the write.
    [Fact]
    public async Task AConflictFoundAtTheWrite_RemovesTheNewAttachments_AndRestoresTheEditor()
    {
        var (timeline, notes) = await CreateTimelineAsync();
        using var _ = timeline;
        var note = await AddAsync(notes, "original ");
        await timeline.RefreshAsync();
        timeline.DisplayedNotes.Single().EditCommand.Execute(null);
        var editor = timeline.EditingNote!;
        var localId = Guid.NewGuid();
        editor.InsertImagePlaceholder(editor.Body.Length, localId);
        editor.AddPendingAttachment(PngBytes(), "chart.png", localId);
        var typed = editor.Body;
        var staged = Assert.Single(editor.PendingAttachments);
        bool changed = false;
        editor.PropertyChanged += (_, e) =>
        {
            // Raised when the stored image's id replaces the staged one in the text: the save is past its first look.
            if (changed || e.PropertyName != nameof(NoteEditorViewModel.Body)) return;
            changed = true;
            Assert.Equal(1, AttachmentFileCount());
            ChangeExternallyAsync(note, "written elsewhere").GetAwaiter().GetResult();
        };

        await timeline.SaveEditCommand.ExecuteAsync(null);

        Assert.True(changed);
        Assert.NotNull(editor.SaveConflictMessage);
        Assert.Equal(typed, editor.Body);
        Assert.Same(staged, Assert.Single(editor.PendingAttachments));
        Assert.True(editor.SaveCommand.CanExecute(null));
        Assert.Equal(0, AttachmentFileCount());
        Assert.Equal(0, await AttachmentRowCountAsync());
        Assert.Equal("written elsewhere", (await notes.GetByIdAsync(note.Id))!.Body);
    }

    [Fact]
    public async Task AWriteThatThrows_RemovesTheNewAttachments_AndRethrows()
    {
        var (timeline, notes) = await CreateTimelineAsync();
        using var _ = timeline;
        await AddAsync(notes, "original ");
        await timeline.RefreshAsync();
        timeline.DisplayedNotes.Single().EditCommand.Execute(null);
        var editor = timeline.EditingNote!;
        var localId = Guid.NewGuid();
        editor.InsertImagePlaceholder(editor.Body.Length, localId);
        editor.AddPendingAttachment(PngBytes(), "chart.png", localId);
        var typed = editor.Body;
        var staged = Assert.Single(editor.PendingAttachments);
        using (var connection = await Connections().OpenConnectionAsync())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER RefuseUpdates BEFORE UPDATE ON Notes BEGIN SELECT RAISE(ABORT, 'refused'); END;";
            await command.ExecuteNonQueryAsync();
        }

        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => editor.SaveCommand.ExecuteAsync(null));

        Assert.Equal(typed, editor.Body);
        Assert.Same(staged, Assert.Single(editor.PendingAttachments));
        Assert.True(editor.SaveCommand.CanExecute(null));
        Assert.Equal(0, AttachmentFileCount());
        Assert.Equal(0, await AttachmentRowCountAsync());
    }

    // A-3
    [Fact]
    public async Task TheMessage_RefreshesTheTimelineAndAnOpenDetailPage()
    {
        var (timeline, notes) = await CreateTimelineAsync();
        using var _ = timeline;
        var note = await AddAsync(notes, "original");
        await timeline.RefreshAsync();
        timeline.DisplayedNotes.Single().OpenDetailCommand.Execute(null);
        await timeline.DetailThreadLoadTask!;
        await ChangeExternallyAsync(note, "written elsewhere");
        await AddAsync(notes, "added elsewhere");

        _messenger.Send(new NotesChangedExternallyMessage());

        await timeline.DetailThreadLoadTask!;
        Assert.Equal("written elsewhere", timeline.SelectedDetailItem!.Note.Body);
        Assert.True(await EventuallyAsync(() => timeline.DisplayedNotes.Count == 2), "the list was not reloaded");
    }

    // A-3
    [Fact]
    public async Task TheMessage_RefreshesTheTrash_UntilItIsDisposed()
    {
        var connections = Connections();
        await new NoteSchemaInitializer(connections).InitializeAsync();
        var notes = new NoteRepository(connections);
        var note = await AddAsync(notes, "original");
        var trash = new NoteTrashViewModel(
            notes, new TickerMetadataNotesCacheSynchronizer(notes, UserStrategyMetadataRepository.Instance),
            new OrphanedAttachmentScanResultHolder(), new FakeNotesSettingsManager(), _dispatcher, _messenger);
        await trash.RefreshAsync();
        Assert.Empty(trash.DeletedNotes);
        await ExternalWriter().SoftDeleteAsync(note.Id, NoteRevision.Of(note), "test");

        _messenger.Send(new NotesChangedExternallyMessage());

        Assert.True(await EventuallyAsync(() => trash.DeletedNotes.Count == 1), "the trash was not reloaded");
        trash.Dispose();
        Assert.False(_messenger.IsRegistered<NotesChangedExternallyMessage>(trash));
    }

    /// <summary>The caller keeps the returned counter alive: the messenger only holds it weakly.</summary>
    private int[] CountMessages()
    {
        var received = new int[1];
        _messenger.Register<int[], NotesChangedExternallyMessage>(received, static (counter, _) => Interlocked.Increment(ref counter[0]));
        return received;
    }

    // A-4
    [Fact]
    public async Task TheMonitor_AnnouncesEachNewChangeOnce()
    {
        var received = CountMessages();
        long highest = 0;
        await using var monitor = new ExternalNoteChangeMonitor(_ => Task.FromResult(highest), _dispatcher, _messenger, pollSeconds: 5);

        await monitor.ApplyOnceAsync(CancellationToken.None);
        Assert.Equal(0, Volatile.Read(ref received[0]));
        highest = 3;
        await monitor.ApplyOnceAsync(CancellationToken.None);
        await monitor.ApplyOnceAsync(CancellationToken.None); // a row that stays pending
        Assert.Equal(1, Volatile.Read(ref received[0]));
        highest = 4;
        await monitor.ApplyOnceAsync(CancellationToken.None);
        Assert.Equal(2, Volatile.Read(ref received[0]));
        GC.KeepAlive(received);
    }

    // A-4 through the real writer and applier.
    [Fact]
    public async Task ANoteWrittenElsewhere_AppearsInTheOpenTimeline()
    {
        var (timeline, notes) = await CreateTimelineAsync();
        using var _ = timeline;
        await timeline.RefreshAsync();
        var applier = new ExternalNoteChangeApplier(Connections(), new TickerMetadataNotesCacheSynchronizer(notes, UserStrategyMetadataRepository.Instance));
        await using var monitor = new ExternalNoteChangeMonitor(applier, _dispatcher, _messenger,
            Options.Create(new NotesExternalSyncSettings { PollSeconds = NotesExternalSyncSettings.MinPollSeconds }));
        monitor.Start();

        // No ticker: the row needs no market data provider, which other tests set and clear.
        await ExternalWriter().CreateAsync(new NoteCreateRequest(null, "from elsewhere", null, null, null, null), "test");

        Assert.True(await EventuallyAsync(() => timeline.DisplayedNotes.Any(item => item.Note.Body == "from elsewhere")), "the note did not appear");
    }

    // A-8
    [Fact]
    public async Task TheLoop_SurvivesAFailure_AndEndsWhenDisposed()
    {
        var received = CountMessages();
        int calls = 0;
        var monitor = new ExternalNoteChangeMonitor(
            _ => Interlocked.Increment(ref calls) == 1 ? Task.FromException<long>(new IOException("locked")) : Task.FromResult(1L),
            _dispatcher, _messenger, pollSeconds: NotesExternalSyncSettings.MinPollSeconds);

        monitor.Start();
        monitor.Start();
        Assert.True(await EventuallyAsync(() => Volatile.Read(ref received[0]) == 1), "the loop did not recover from the failure");
        await monitor.DisposeAsync();
        await monitor.DisposeAsync();
        int callsAtDisposal = Volatile.Read(ref calls);
        await Task.Delay(monitor.PollInterval + TimeSpan.FromMilliseconds(500));

        Assert.Equal(callsAtDisposal, Volatile.Read(ref calls));
        monitor.Start(); // after disposal nothing starts
        await Task.Delay(200);
        Assert.Equal(callsAtDisposal, Volatile.Read(ref calls));
        GC.KeepAlive(received);
    }

    [Fact]
    public async Task DisposingAMonitorThatNeverStarted_IsSafe()
    {
        var monitor = new ExternalNoteChangeMonitor(_ => Task.FromResult(0L), _dispatcher, _messenger, pollSeconds: 5);

        await monitor.DisposeAsync();
        await monitor.DisposeAsync();
    }

    [Theory]
    [InlineData(0, NotesExternalSyncSettings.DefaultPollSeconds)]
    [InlineData(-1, NotesExternalSyncSettings.DefaultPollSeconds)]
    [InlineData(3601, NotesExternalSyncSettings.DefaultPollSeconds)]
    [InlineData(1, 1)]
    [InlineData(3600, 3600)]
    public async Task ThePollInterval_IsTheConfiguredValueInRange_OtherwiseTheDefault(int configured, int expectedSeconds)
    {
        await using var monitor = new ExternalNoteChangeMonitor(_ => Task.FromResult(0L), _dispatcher, _messenger, configured);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), monitor.PollInterval);
    }
}
