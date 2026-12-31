using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels.Notes;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels.Notes;

internal sealed class Ndb02DelegateLogger<T>(Action<string> write) : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => write(formatter(state, exception));
}

public class NoteTrashViewModelTests
{
    private static string CreateIsolatedTempDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_note_trash_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        return tempDir;
    }

    private static string UniqueTicker() => $"NOTE_TRASH_TEST_{Guid.NewGuid():N}";

    private static async Task<(NoteTrashViewModel Trash, NoteRepository NoteRepository)> CreateTrashAsync(
        string tempDir,
        OrphanedAttachmentScanResultHolder? orphanedAttachmentHolder = null,
        FakeNotesSettingsManager? notesSettingsManager = null)
    {
        var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
        var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
        await schemaInitializer.InitializeAsync();

        var noteRepository = new NoteRepository(connectionManager, NullLogger<NoteRepository>.Instance);
        var resolvedNotesSettingsManager = notesSettingsManager ?? new FakeNotesSettingsManager();
        var cacheSynchronizer = new TickerMetadataNotesCacheSynchronizer(
            noteRepository, UserStrategyMetadataRepository.Instance, NullLogger<TickerMetadataNotesCacheSynchronizer>.Instance);

        var trash = new NoteTrashViewModel(
            noteRepository,
            cacheSynchronizer,
            orphanedAttachmentHolder ?? new OrphanedAttachmentScanResultHolder(),
            resolvedNotesSettingsManager,
            new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService());
        return (trash, noteRepository);
    }

    private static Note MakeNote(string body, DateTime createdAt, string? ticker = null) =>
        new(Guid.NewGuid(), body, createdAt, createdAt) { RelatedTicker = ticker };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NDB02_AllForcedTrashMutations_PreserveRowsFilesAndCache(bool degraded)
    {
        string temp = CreateIsolatedTempDirectory();
        try
        {
            var schema = new NoteSchemaState();
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: temp, pooling: false, schemaState: schema);
            var observer = new NoteDatabaseConnectionManager(notesDirectoryOverride: temp, pooling: false);
            await new NoteSchemaInitializer(manager).InitializeAsync();
            var repository = new NoteRepository(manager);
            var metadata = new UserStrategyMetadataRepository();
            int cacheUpdates = 0;
            metadata.StrategyChanged += _ => cacheUpdates++;
            string ticker = UniqueTicker();
            var attachmentId = Guid.NewGuid();
            string name = attachmentId + ".png";
            var note = MakeNote("retained trash row", new DateTime(2026, 8, 12), ticker) with { AttachmentIds = ImmutableArray.Create(attachmentId) };
            await repository.CreateAsync(note);
            await repository.SoftDeleteAsync(note.Id);
            string attachmentDir = Path.Combine(temp, PathDiscovery.AttachmentsFolderName);
            Directory.CreateDirectory(attachmentDir);
            string path = Path.Combine(attachmentDir, name);
            byte[] bytes = [1, 2, 3];
            await File.WriteAllBytesAsync(path, bytes);
            using (var setup = await manager.OpenConnectionAsync())
            using (var insert = setup.CreateCommand())
            {
                insert.CommandText = "INSERT INTO Attachments VALUES($id,$file,'source.png','image/png',1,1,3,'2026-08-12T00:00:00Z');";
                insert.Parameters.AddWithValue("$id", attachmentId.ToString());
                insert.Parameters.AddWithValue("$file", name);
                await insert.ExecuteNonQueryAsync();
            }
            var storage = new DataStorageState(new(degraded, degraded ? DataStorageReadOnlyReason.None : DataStorageReadOnlyReason.DataRootNotWritable, temp, null));
            var messenger = new WeakReferenceMessenger();
            using var trash = new NoteTrashViewModel(repository, new TickerMetadataNotesCacheSynchronizer(repository, metadata),
                new OrphanedAttachmentScanResultHolder(), new FakeNotesSettingsManager(), new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
                messenger, storage, schema);
            await trash.RefreshAsync();
            var item = Assert.Single(trash.DeletedNotes);
            if (degraded)
            {
                Assert.True(item.RestoreCommand.CanExecute(null));
                schema.MarkDegradedReadOnly("first synthetic degradation");
                NoteTimelineViewModel.PublishSchemaDegradation(schema, messenger);
            }
            foreach (var command in new[] { item.RestoreCommand, item.PermanentlyDeleteCommand, trash.EmptyTrashCommand })
            {
                Assert.False(command.CanExecute(null));
                await command.ExecuteAsync(null);
            }
            Assert.Same(item, Assert.Single(trash.DeletedNotes));
            Assert.Equal(0, cacheUpdates);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            using var verify = await observer.OpenConnectionAsync();
            using var query = verify.CreateCommand();
            query.CommandText = "SELECT IsDeleted FROM Notes WHERE Id=$id;";
            query.Parameters.AddWithValue("$id", note.Id.ToString());
            Assert.Equal(1L, await query.ExecuteScalarAsync());
            query.CommandText = "SELECT COUNT(*) FROM Attachments;";
            Assert.Equal(1L, await query.ExecuteScalarAsync());
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task NDB02_SchemaNotification_IsScopedAndOnce_ThenRefreshFaultRetainsLastList()
    {
        string temp = CreateIsolatedTempDirectory();
        try
        {
            var state = new NoteSchemaState();
            var otherState = new NoteSchemaState();
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: temp, pooling: false, schemaState: state);
            await new NoteSchemaInitializer(manager, schemaState: state).InitializeAsync();
            var repository = new NoteRepository(manager);
            var note = MakeNote("last loaded", new DateTime(2026, 8, 12));
            await repository.CreateAsync(note);
            await repository.SoftDeleteAsync(note.Id);
            var messenger = new WeakReferenceMessenger();
            var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
            var cache = new TickerMetadataNotesCacheSynchronizer(repository, new UserStrategyMetadataRepository());
            NoteTrashViewModel OpenTrash() => new(repository, cache, new OrphanedAttachmentScanResultHolder(), new FakeNotesSettingsManager(), dispatcher, messenger, schemaState: state);
            using var trash = OpenTrash();
            using var disposed = OpenTrash();
            await trash.RefreshAsync();
            await disposed.RefreshAsync();
            var card = Assert.Single(trash.DeletedNotes);
            int restore = 0, delete = 0, empty = 0, disposedNotified = 0;
            card.RestoreCommand.CanExecuteChanged += (_, _) => restore++;
            card.PermanentlyDeleteCommand.CanExecuteChanged += (_, _) => delete++;
            trash.EmptyTrashCommand.CanExecuteChanged += (_, _) => empty++;
            disposed.EmptyTrashCommand.CanExecuteChanged += (_, _) => disposedNotified++;
            disposed.Dispose();
            Assert.False(messenger.IsRegistered<NoteTimelineViewModel.NotesSchemaDegradedMessage>(disposed));
            otherState.MarkDegradedReadOnly("foreign");
            NoteTimelineViewModel.PublishSchemaDegradation(otherState, messenger);
            Assert.Equal((0, 0, 0), (restore, delete, empty));
            Assert.True(trash.IsStorageWritable);
            state.MarkDegradedReadOnly("first retained diagnostic");
            NoteTimelineViewModel.PublishSchemaDegradation(state, messenger);
            state.MarkDegradedReadOnly("second diagnostic ignored");
            NoteTimelineViewModel.PublishSchemaDegradation(state, messenger);
            Assert.Equal((1, 1, 1), (restore, delete, empty));
            Assert.Equal(0, disposedNotified);
            Assert.Equal("first retained diagnostic", state.DegradedReason);
            Assert.False(trash.IsStorageWritable);
            Assert.False(card.RestoreCommand.CanExecute(null));
            Assert.False(card.PermanentlyDeleteCommand.CanExecute(null));
            Assert.False(trash.EmptyTrashCommand.CanExecute(null));
            await Assert.ThrowsAsync<NoteDatabaseDegradedReadOnlyException>(() => trash.RefreshAsync());
            Assert.Same(card, Assert.Single(trash.DeletedNotes));
            Assert.Equal(LocalizationManager.Instance["NoteTrash_LoadError"], trash.StorageStatusToolTip);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task NDB02_WritableStaleRestore_StillReportsTheUnrelatedRepositoryFailure()
    {
        string temp = CreateIsolatedTempDirectory();
        try
        {
            var (trash, repository) = await CreateTrashAsync(temp);
            using (trash)
            {
                var note = MakeNote("stale", new DateTime(2026, 8, 12));
                await repository.CreateAsync(note);
                await repository.SoftDeleteAsync(note.Id);
                await trash.RefreshAsync();
                var item = Assert.Single(trash.DeletedNotes);
                await repository.PermanentlyDeleteAsync(note.Id);
                Assert.True(item.RestoreCommand.CanExecute(null));
                await Assert.ThrowsAsync<InvalidOperationException>(() => item.RestoreCommand.ExecuteAsync(null));
            }
        }
        finally { try { Directory.Delete(temp, recursive: true); } catch { /* Pooled fixture */ } }
    }

    [Theory]
    [InlineData("restore-before-cache")]
    [InlineData("restore-after-cache")]
    [InlineData("permanent-delete")]
    [InlineData("empty")]
    public async Task NDB02_PostCommitDegradation_DoesNotFaultTrashCommandOrLoseWrite(string action)
    {
        string temp = CreateIsolatedTempDirectory();
        try
        {
            var state = new NoteSchemaState();
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: temp, pooling: false, schemaState: state);
            await new NoteSchemaInitializer(manager, schemaState: state).InitializeAsync();
            var seeder = new NoteRepository(manager);
            string ticker = UniqueTicker();
            var note = MakeNote("committed restored note", new DateTime(2026, 8, 12), ticker);
            await seeder.CreateAsync(note);
            await seeder.SoftDeleteAsync(note.Id);

            string? postCommitPrefix = action switch
            {
                "restore-before-cache" => "Set Note ",
                "permanent-delete" => "Permanently deleted Note ",
                "empty" => "Emptied trash:",
                _ => null,
            };
            int commits = 0;
            var repository = new NoteRepository(manager, new Ndb02DelegateLogger<NoteRepository>(message =>
            {
                // These repository diagnostics follow a successful SQLite mutation/commit.
                if (postCommitPrefix is null || !message.StartsWith(postCommitPrefix, StringComparison.Ordinal)) return;
                commits++;
                state.MarkDegradedReadOnly("degraded after database commit");
            }));
            var metadata = new UserStrategyMetadataRepository();
            int cacheWrites = 0;
            metadata.StrategyChanged += _ =>
            {
                cacheWrites++;
                if (action != "restore-after-cache") return;
                commits++;
                state.MarkDegradedReadOnly("degraded after restored cache update");
            };
            var cache = new TickerMetadataNotesCacheSynchronizer(repository, metadata);
            var messages = new List<string>();
            var messenger = new WeakReferenceMessenger();
            using var trash = new NoteTrashViewModel(repository, cache, new OrphanedAttachmentScanResultHolder(), new FakeNotesSettingsManager(),
                new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(), messenger, schemaState: state,
                logger: new Ndb02DelegateLogger<NoteTrashViewModel>(messages.Add));
            await trash.RefreshAsync();
            var item = Assert.Single(trash.DeletedNotes);
            var command = action switch
            {
                "permanent-delete" => item.PermanentlyDeleteCommand,
                "empty" => trash.EmptyTrashCommand,
                _ => item.RestoreCommand,
            };
            Assert.True(command.CanExecute(null));
            await command.ExecuteAsync(null);
            Assert.True(command.ExecutionTask!.IsCompletedSuccessfully);
            Assert.Equal(1, commits);
            Assert.False(trash.IsStorageWritable);
            Assert.Same(item, Assert.Single(trash.DeletedNotes));
            Assert.Equal(LocalizationManager.Instance["NoteTrash_LoadError"], trash.StorageStatusToolTip);
            Assert.Contains(messages, message => message.Contains("change committed, but the list refresh", StringComparison.Ordinal));
            Assert.Equal(action == "restore-before-cache", messages.Exists(message => message.Contains("change committed, but the cache refresh", StringComparison.Ordinal)));
            await Assert.ThrowsAsync<NoteDatabaseDegradedReadOnlyException>(() => trash.RefreshAsync());
            Assert.Same(item, Assert.Single(trash.DeletedNotes));

            var observer = new NoteRepository(new NoteDatabaseConnectionManager(notesDirectoryOverride: temp, pooling: false));
            var stored = await observer.GetByIdAsync(note.Id);
            bool restored = action.StartsWith("restore-", StringComparison.Ordinal);
            if (restored)
            {
                Assert.NotNull(stored);
                Assert.False(stored.IsDeleted);
                Assert.Equal(note.Body, stored.Body);
            }
            else Assert.Null(stored);
            Assert.Equal(restored ? 1 : 0, cache.ActiveNoteReads);
            Assert.Equal(action == "restore-after-cache" ? 1 : 0, cacheWrites);
            Assert.Equal(action == "restore-after-cache" ? note.Body : null, metadata.GetStrategy(ticker)?.Notes);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task RefreshAsync_ListsOnlyLogicallyDeletedNotes()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (trash, noteRepository) = await CreateTrashAsync(tempDir);
            var active = MakeNote("active", DateTime.Now);
            var deleted = MakeNote("deleted", DateTime.Now);
            await noteRepository.CreateAsync(active);
            await noteRepository.CreateAsync(deleted);
            await noteRepository.SoftDeleteAsync(deleted.Id);

            await trash.RefreshAsync();

            Assert.Single(trash.DeletedNotes);
            Assert.Equal(deleted.Id, trash.DeletedNotes[0].Note.Id);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_implement (Notes専用「外観」設定, docs/sa_implementation_plan_notes_appearance
    /// Task 4; extended by sa_minimal_fix per docs/sa_fix_plan_notes_appearance_restructure):
    /// the Trash dialog's cards (and, via the top-level BodyFontSize/BodyTextColor/BodyBackgroundColor
    /// properties, the Orphaned Files tab's ancestor-bound string list) must carry Settings > Notes'
    /// appearance values - independent of Settings > Theme/Fonts - same rationale as
    /// NoteTimelineViewModelTests' equivalent coverage for the main timeline.</summary>
    [Fact]
    public async Task RefreshAsync_WithCustomBodyFontSizeAndColor_AppliesToTrashItemsAndTopLevelProperties()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var bodyTextColor = IndicatorColor.FromRgb(0x77, 0x88, 0x99);
            var bodyBackgroundColor = IndicatorColor.FromRgb(0x10, 0x20, 0x30);
            var notesSettingsManager = new FakeNotesSettingsManager();
            notesSettingsManager.SetBodyFontSize(20.0);
            notesSettingsManager.SetBodyTextColor(bodyTextColor);
            notesSettingsManager.SetBodyBackgroundColor(bodyBackgroundColor);

            var (trash, noteRepository) = await CreateTrashAsync(tempDir, notesSettingsManager: notesSettingsManager);
            var deleted = MakeNote("deleted", DateTime.Now);
            await noteRepository.CreateAsync(deleted);
            await noteRepository.SoftDeleteAsync(deleted.Id);

            await trash.RefreshAsync();

            Assert.Equal(20.0, trash.BodyFontSize);
            Assert.Equal(bodyTextColor, trash.BodyTextColor);
            Assert.Equal(bodyBackgroundColor, trash.BodyBackgroundColor);
            Assert.Single(trash.DeletedNotes);
            Assert.Equal(20.0, trash.DeletedNotes[0].BodyFontSize);
            Assert.Equal(bodyTextColor, trash.DeletedNotes[0].BodyTextColor);
            Assert.Equal(bodyBackgroundColor, trash.DeletedNotes[0].BodyBackgroundColor);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>sa_minimal_fix (メモリリーク修正, docs/sa_fix_plan_notetrash_memory_leak /
    /// sa_constraint_check Phase 1): NoteTrashViewModel is DI Transient while INotesSettingsManager is
    /// DI Singleton (ServiceCollectionExtensions.cs), so the PropertyChanged subscription taken in the
    /// constructor MUST be released by Dispose() - otherwise every dialog open leaks a subscriber on
    /// the Singleton for the app's remaining lifetime. Verified behaviorally (post-Dispose, a manager
    /// change no longer updates this instance's properties) rather than via reflection on the event's
    /// invocation list, since only the behavioral effect is a load-bearing contract.</summary>
    [Fact]
    public async Task Dispose_UnsubscribesFromNotesSettingsManager()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var notesSettingsManager = new FakeNotesSettingsManager();
            var (trash, _) = await CreateTrashAsync(tempDir, notesSettingsManager: notesSettingsManager);

            trash.Dispose();
            notesSettingsManager.SetBodyFontSize(22.0);

            Assert.NotEqual(22.0, trash.BodyFontSize);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RestoreCommand_MakesNoteReappearInActiveTimeline_AndUpdatesCache()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (trash, noteRepository) = await CreateTrashAsync(tempDir);
            var ticker = UniqueTicker();
            var note = MakeNote("body", DateTime.Now, ticker);
            await noteRepository.CreateAsync(note);
            await noteRepository.SoftDeleteAsync(note.Id);
            Assert.Null(UserStrategyMetadataRepository.Instance.GetStrategy(ticker)?.Notes);
            await trash.RefreshAsync();

            await trash.DeletedNotes[0].RestoreCommand.ExecuteAsync(null);

            Assert.Empty(trash.DeletedNotes);
            var stored = await noteRepository.GetByIdAsync(note.Id);
            Assert.False(stored!.IsDeleted);
            var active = await noteRepository.GetAllActiveAsync();
            Assert.Contains(active, n => n.Id == note.Id);
            Assert.Equal("body", UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task PermanentlyDeleteCommand_RemovesNoteFromDatabaseEntirely()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (trash, noteRepository) = await CreateTrashAsync(tempDir);
            var note = MakeNote("body", DateTime.Now);
            await noteRepository.CreateAsync(note);
            await noteRepository.SoftDeleteAsync(note.Id);
            await trash.RefreshAsync();

            await trash.DeletedNotes[0].PermanentlyDeleteCommand.ExecuteAsync(null);

            Assert.Empty(trash.DeletedNotes);
            Assert.Null(await noteRepository.GetByIdAsync(note.Id));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task Constructor_PopulatesOrphanedAttachmentFileNames_FromHolder()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var holder = new OrphanedAttachmentScanResultHolder();
            holder.SetLatestReport(new OrphanedAttachmentReport(new[] { "a.png", "b.jpg" }));

            var (trash, _) = await CreateTrashAsync(tempDir, holder);

            Assert.Equal(new[] { "a.png", "b.jpg" }, trash.OrphanedAttachmentFileNames);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task Constructor_WithNoScanYetPerformed_LeavesOrphanedAttachmentFileNamesEmpty()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (trash, _) = await CreateTrashAsync(tempDir, new OrphanedAttachmentScanResultHolder());

            Assert.Empty(trash.OrphanedAttachmentFileNames);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task EmptyTrashCommand_RemovesAllDeletedNotes_KeepsActiveOnes()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (trash, noteRepository) = await CreateTrashAsync(tempDir);
            var active = MakeNote("active", DateTime.Now);
            var deleted1 = MakeNote("deleted1", DateTime.Now);
            var deleted2 = MakeNote("deleted2", DateTime.Now);
            await noteRepository.CreateAsync(active);
            await noteRepository.CreateAsync(deleted1);
            await noteRepository.CreateAsync(deleted2);
            await noteRepository.SoftDeleteAsync(deleted1.Id);
            await noteRepository.SoftDeleteAsync(deleted2.Id);
            await trash.RefreshAsync();
            Assert.Equal(2, trash.DeletedNotes.Count);

            await trash.EmptyTrashCommand.ExecuteAsync(null);

            Assert.Empty(trash.DeletedNotes);
            Assert.NotNull(await noteRepository.GetByIdAsync(active.Id));
            Assert.Null(await noteRepository.GetByIdAsync(deleted1.Id));
            Assert.Null(await noteRepository.GetByIdAsync(deleted2.Id));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>
    /// Deterministic queued UI dispatcher using explicit task barriers rather than sleeps.
    /// Each <see cref="PostAsync{TState}"/> enqueues work that completes only when <see cref="FlushNextAsync"/> runs it.
    /// </summary>
    private sealed class QueuedDispatcherService : IDispatcherService
    {
        private sealed record QueuedWork(Func<Task> ExecuteAsync, TaskCompletionSource Completion);

        private readonly ConcurrentQueue<QueuedWork> _queue = new();
        private readonly object _waiterLock = new();
        private Queue<TaskCompletionSource>? _waiters = new();

        public int QueuedCount => _queue.Count;

        public Task WaitForEnqueuedAsync(CancellationToken ct = default)
        {
            if (!_queue.IsEmpty)
            {
                return Task.CompletedTask;
            }

            TaskCompletionSource tcs;
            lock (_waiterLock)
            {
                if (!_queue.IsEmpty)
                {
                    return Task.CompletedTask;
                }

                tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters ??= new Queue<TaskCompletionSource>();
                _waiters.Enqueue(tcs);
            }

            return ct.CanBeCanceled ? tcs.Task.WaitAsync(ct) : tcs.Task;
        }

        public async Task FlushNextAsync()
        {
            if (!_queue.TryDequeue(out var work))
            {
                throw new InvalidOperationException("No queued dispatcher callback available to flush.");
            }

            try
            {
                await work.ExecuteAsync().ConfigureAwait(false);
                work.Completion.TrySetResult();
            }
            catch (Exception ex)
            {
                work.Completion.TrySetException(ex);
            }
        }

        private void SignalEnqueued()
        {
            lock (_waiterLock)
            {
                if (_waiters is { Count: > 0 })
                {
                    while (_waiters.TryDequeue(out var waiter))
                    {
                        waiter.TrySetResult();
                    }
                }
            }
        }

        public void Post(Action action)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Enqueue(new QueuedWork(() => { action(); return Task.CompletedTask; }, completion));
            SignalEnqueued();
        }

        public void Post<T>(Action<T> action, T state)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Enqueue(new QueuedWork(() => { action(state); return Task.CompletedTask; }, completion));
            SignalEnqueued();
        }

        public Task PostAsync(Func<Task> action)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Enqueue(new QueuedWork(action, completion));
            SignalEnqueued();
            return completion.Task;
        }

        public Task PostAsync<TState>(Func<TState, Task> action, TState state)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Enqueue(new QueuedWork(() => action(state), completion));
            SignalEnqueued();
            return completion.Task;
        }

        public bool CheckAccess() => false;
        public void VerifyAccess() => throw new InvalidOperationException("Not on UI thread.");
    }

    [Fact]
    public async Task UI01_QueuedDispatcherCompletionAndStaleSuccessOrError_AndEmptyAndOverflowGuards()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var state = new NoteSchemaState();
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: tempDir, pooling: false, schemaState: state);
            await new NoteSchemaInitializer(manager, schemaState: state).InitializeAsync();
            var repository = new NoteRepository(manager);

            var deletedNote = MakeNote("queued trash item", new DateTime(2026, 8, 12));
            await repository.CreateAsync(deletedNote);
            await repository.SoftDeleteAsync(deletedNote.Id);

            var dispatcher = new QueuedDispatcherService();
            using var vm = new NoteTrashViewModel(
                repository,
                new TickerMetadataNotesCacheSynchronizer(repository, new UserStrategyMetadataRepository()),
                new OrphanedAttachmentScanResultHolder(),
                new FakeNotesSettingsManager(),
                dispatcher,
                new WeakReferenceMessenger(),
                schemaState: state);

            // Drain initial constructor refresh through queued dispatcher barrier.
            await dispatcher.WaitForEnqueuedAsync();
            await dispatcher.FlushNextAsync();
            var initialItem = Assert.Single(vm.DeletedNotes);

            // 1. Queued completion barrier: RefreshAsync must NOT finish until queued UI callback executes.
            var deletedNote2 = MakeNote("second deleted", new DateTime(2026, 8, 13));
            await repository.CreateAsync(deletedNote2);
            await repository.SoftDeleteAsync(deletedNote2.Id);

            Task refresh1 = vm.RefreshAsync();
            await dispatcher.WaitForEnqueuedAsync();
            Assert.False(refresh1.IsCompleted);
            Assert.Single(vm.DeletedNotes); // UI not updated yet!

            // Supersede refresh1 while refresh1's UI callback is still queued -> increments generation to newer value.
            Task refresh2 = vm.RefreshAsync();

            // Flush stale refresh1 UI callback: superseded generation must NOT touch DeletedNotes!
            await dispatcher.FlushNextAsync();
            await refresh1;
            Assert.Same(initialItem, Assert.Single(vm.DeletedNotes));

            // Flush refresh2 UI callback: latest generation updates DeletedNotes on UI thread before refresh2 completes.
            await dispatcher.WaitForEnqueuedAsync();
            await dispatcher.FlushNextAsync();
            await refresh2;
            Assert.Equal(2, vm.DeletedNotes.Count);

            // 2. Empty success clears list.
            await repository.PermanentlyDeleteAsync(deletedNote.Id);
            await repository.PermanentlyDeleteAsync(deletedNote2.Id);
            Task clearTask = vm.RefreshAsync();
            await dispatcher.WaitForEnqueuedAsync();
            await dispatcher.FlushNextAsync();
            await clearTask;
            Assert.Empty(vm.DeletedNotes);

            // 3. Re-seed one note, then simulate read error superseded by another call vs direct read error:
            var deletedNote3 = MakeNote("retained during failure", new DateTime(2026, 8, 14));
            await repository.CreateAsync(deletedNote3);
            await repository.SoftDeleteAsync(deletedNote3.Id);
            Task seedTask = vm.RefreshAsync();
            await dispatcher.WaitForEnqueuedAsync();
            await dispatcher.FlushNextAsync();
            await seedTask;
            var retainedCard = Assert.Single(vm.DeletedNotes);

            state.MarkDegradedReadOnly("db error");
            Task failedRefresh = vm.RefreshAsync();
            await dispatcher.WaitForEnqueuedAsync();
            Assert.False(failedRefresh.IsCompleted); // Waits for UI error state dispatch before throwing!
            Assert.NotEqual(LocalizationManager.Instance["NoteTrash_LoadError"], vm.StorageStatusToolTip);
            await dispatcher.FlushNextAsync();
            await Assert.ThrowsAsync<NoteDatabaseDegradedReadOnlyException>(() => failedRefresh);
            Assert.Same(retainedCard, Assert.Single(vm.DeletedNotes));
            Assert.Equal(LocalizationManager.Instance["NoteTrash_LoadError"], vm.StorageStatusToolTip);

            // 4. Generation exhaustion throws OverflowException before enqueueing.
            vm.SetLatestRefreshGenerationForTest(long.MaxValue);
            await Assert.ThrowsAsync<OverflowException>(() => vm.RefreshAsync());
            Assert.Equal(0, dispatcher.QueuedCount);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task UI02_DisposalBeforeReadDuringDispatchAndAfterCompletion_CancelsWaitWithoutDisposingCallbackResources()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: tempDir, pooling: false);
            await new NoteSchemaInitializer(manager).InitializeAsync();
            var repository = new NoteRepository(manager);

            var deletedNote = MakeNote("trash item", new DateTime(2026, 8, 12));
            await repository.CreateAsync(deletedNote);
            await repository.SoftDeleteAsync(deletedNote.Id);

            var dispatcher = new QueuedDispatcherService();
            var settings = new FakeNotesSettingsManager();
            var messenger = new WeakReferenceMessenger();
            using var vm = new NoteTrashViewModel(
                repository,
                new TickerMetadataNotesCacheSynchronizer(repository, new UserStrategyMetadataRepository()),
                new OrphanedAttachmentScanResultHolder(),
                settings,
                dispatcher,
                messenger);

            // 1. Complete initial constructor refresh, then test disposal DURING queued UI dispatch:
            await dispatcher.WaitForEnqueuedAsync();
            await dispatcher.FlushNextAsync();
            var initialItem = Assert.Single(vm.DeletedNotes);

            Task pendingDuringDispatch = vm.RefreshAsync();
            await dispatcher.WaitForEnqueuedAsync();
            Assert.False(pendingDuringDispatch.IsCompleted);

            // Dispose cancels lifetime -> pending shutdown wait completes promptly via cancellation WITHOUT waiting for UI flush!
            vm.Dispose();
            vm.Dispose(); // Second Dispose is an idempotent no-op.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pendingDuringDispatch);

            // Flushing queued UI callback AFTER Dispose executes safely as a no-op (no ObjectDisposedException, list unchanged).
            await dispatcher.FlushNextAsync();
            Assert.Same(initialItem, Assert.Single(vm.DeletedNotes));

            // 2. RefreshAsync called AFTER Dispose returns Task.CompletedTask immediately without enqueueing or reading DB.
            Task postDispose = vm.RefreshAsync();
            Assert.True(postDispose.IsCompletedSuccessfully);
            Assert.Equal(0, dispatcher.QueuedCount);

            // 3. Subscriptions are detached so subsequent settings changes or messenger broadcasts do not notify or mutate.
            settings.SetBodyFontSize(26.0);
            Assert.NotEqual(26.0, vm.BodyFontSize);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }
}
