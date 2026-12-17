using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;
using Xunit;

namespace StockAnalyzer.Core.Tests.ReadOnly;

public sealed class NoteDiagnosticsSourceTests : IDisposable
{
    private static readonly IReadOnlySet<string> NoClear = ImmutableHashSet<string>.Empty;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_note_diag_core_" + Guid.NewGuid().ToString("N"));
    private string DatabasePath => Path.Combine(_root, NoteDatabaseConnectionManager.DatabaseFileName);

    public NoteDiagnosticsSourceTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    private NoteDatabaseConnectionManager Connections()
        => new(NullLogger<NoteDatabaseConnectionManager>.Instance, _root, pooling: false);

    private async Task InitializeAsync() => await new NoteSchemaInitializer(Connections()).InitializeAsync();

    private async Task ExecuteSqlAsync(string sql)
    {
        using var connection = await Connections().OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task MissingDatabase_ReturnsEmptyStatusAndEmptyJournalWithoutCreatingFile()
    {
        var statusSource = new SqliteNoteStatusSource(DatabasePath);
        var journalSource = new SqliteNoteJournalSource(DatabasePath);
        var trashSource = new SqliteNoteTrashSource(DatabasePath);

        NoteDatabaseStatus status = await statusSource.GetStatusAsync();
        NoteJournalPage page = await journalSource.ListChangesAsync(0, 50);
        NoteTrashPage trash = await trashSource.ListTrashedAsync(0, 50);

        Assert.False(status.DatabaseExists);
        Assert.Equal(0, status.SchemaVersion);
        Assert.Equal(5, status.RequiredSchemaVersion);
        Assert.False(status.SchemaReady);
        Assert.Equal(0, status.ActiveNoteCount);
        Assert.Equal(0, status.TrashedNoteCount);
        Assert.Equal(0, status.PendingExternalChangeCount);
        Assert.Equal(0, status.LatestJournalSeq);
        Assert.Equal(0, page.LatestSeq);
        Assert.Empty(page.Changes);
        Assert.False(page.HasMore);
        Assert.Equal(0, trash.TotalMatched);
        Assert.Empty(trash.Notes);
        Assert.False(trash.HasMore);
        Assert.False(File.Exists(DatabasePath));
    }

    [Fact]
    public async Task Version3Database_ReportsCountsFromNotesAndZeroJournal_AndJournalThrowsDataUnavailable()
    {
        await InitializeAsync();
        var repo = new NoteRepository(Connections());
        var active = new Note(Guid.NewGuid(), "active", DateTime.Now, DateTime.Now);
        var trashed = new Note(Guid.NewGuid(), "trashed", DateTime.Now, DateTime.Now);
        await repo.CreateAsync(active);
        await repo.CreateAsync(trashed);
        await repo.SoftDeleteAsync(trashed.Id);
        await ExecuteSqlAsync("DROP TABLE NoteExternalChanges; PRAGMA user_version = 3;");

        var statusSource = new SqliteNoteStatusSource(DatabasePath);
        var journalSource = new SqliteNoteJournalSource(DatabasePath);
        var trashSource = new SqliteNoteTrashSource(DatabasePath);

        NoteDatabaseStatus status = await statusSource.GetStatusAsync();

        Assert.True(status.DatabaseExists);
        Assert.Equal(3, status.SchemaVersion);
        Assert.Equal(5, status.RequiredSchemaVersion);
        Assert.False(status.SchemaReady);
        Assert.Equal(1, status.ActiveNoteCount);
        Assert.Equal(1, status.TrashedNoteCount);
        Assert.Equal(0, status.PendingExternalChangeCount);
        Assert.Equal(0, status.LatestJournalSeq);
        var journalEx = await Assert.ThrowsAsync<DataUnavailableException>(() => journalSource.ListChangesAsync(0, 10));
        var trashEx = await Assert.ThrowsAsync<DataUnavailableException>(() => trashSource.ListTrashedAsync(0, 10));
        Assert.True(journalEx.IsSchemaUnsupported);
        Assert.True(trashEx.IsSchemaUnsupported);
    }

    [Fact]
    public async Task Version4And5And6_AndJournalFilteringHasMore_BehavePerContract()
    {
        await InitializeAsync();
        var writer = new NoteExternalWriteService(NotesDatabaseLocation.FromDirectory(_root), new NoteWriteSettings());

        var n1 = (await writer.CreateAsync(new NoteCreateRequest(null, "secret-1", "7203-T", null, null, null), "mcp-a")).Note!;
        var n2 = (await writer.CreateAsync(new NoteCreateRequest(null, "secret-2", "MSFT", null, null, null), "mcp-b")).Note!;
        var n3 = (await writer.UpdateAsync(new NoteUpdateRequest(n1.Id, NoteRevision.Of(n1), "secret-1-updated", "AAPL", null, null, null, NoClear), "mcp-a")).Note!;
        await ExecuteSqlAsync("UPDATE NoteExternalChanges SET IsApplied = 1 WHERE Seq = 1;");

        var statusSource = new SqliteNoteStatusSource(DatabasePath);
        var journalSource = new SqliteNoteJournalSource(DatabasePath);
        var trashSource = new SqliteNoteTrashSource(DatabasePath);

        NoteDatabaseStatus v5Status = await statusSource.GetStatusAsync();
        Assert.True(v5Status.DatabaseExists);
        Assert.Equal(5, v5Status.SchemaVersion);
        Assert.Equal(5, v5Status.RequiredSchemaVersion);
        Assert.True(v5Status.SchemaReady);
        Assert.Equal(2, v5Status.ActiveNoteCount);
        Assert.Equal(0, v5Status.TrashedNoteCount);
        Assert.Equal(2, v5Status.PendingExternalChangeCount);
        Assert.Equal(3, v5Status.LatestJournalSeq);

        NoteJournalPage exactPage = await journalSource.ListChangesAsync(0, 3);
        Assert.Equal(3, exactPage.LatestSeq);
        Assert.Equal(3, exactPage.Changes.Count);
        Assert.False(exactPage.HasMore);

        NoteJournalPage limited = await journalSource.ListChangesAsync(0, 2);
        Assert.Equal(3, limited.LatestSeq);
        Assert.Equal(2, limited.Changes.Count);
        Assert.True(limited.HasMore);
        Assert.Equal(new[] { 1L, 2L }, new[] { limited.Changes[0].Seq, limited.Changes[1].Seq });

        NoteJournalPage next = await journalSource.ListChangesAsync(limited.Changes[1].Seq, 2);
        Assert.Single(next.Changes);
        Assert.False(next.HasMore);
        Assert.Equal(3L, next.Changes[0].Seq);
        Assert.Equal("7203-T", next.Changes[0].TickerBefore);
        Assert.Equal("AAPL", next.Changes[0].TickerAfter);

        NoteJournalPage pendingOnly = await journalSource.ListChangesAsync(0, 10, onlyPending: true);
        Assert.Equal(new[] { 2L, 3L }, new[] { pendingOnly.Changes[0].Seq, pendingOnly.Changes[1].Seq });

        NoteJournalPage byTicker = await journalSource.ListChangesAsync(0, 10, ticker: "7203-T");
        Assert.Equal(new[] { 1L, 3L }, new[] { byTicker.Changes[0].Seq, byTicker.Changes[1].Seq });

        var repo = new NoteRepository(Connections());
        var guiDotNote = new Note(Guid.NewGuid(), "gui dot note", DateTime.Now, DateTime.Now) { RelatedTicker = "7203.T" };
        await repo.CreateAsync(guiDotNote);
        var loadedGuiDot = (await repo.GetByIdAsync(guiDotNote.Id))!;
        var appWriter = new NoteExternalWriteService(NotesDatabaseLocation.FromDirectory(_root), new NoteWriteSettings(AllowModifyAppNotes: true));
        await appWriter.UpdateAsync(new NoteUpdateRequest(guiDotNote.Id, NoteRevision.Of(loadedGuiDot), "gui dot updated", "NVDA", null, null, null, NoClear), "mcp-c");

        NoteJournalPage byDot = await journalSource.ListChangesAsync(0, 10, ticker: "7203.t");
        Assert.Equal(new[] { 1L, 3L, 4L }, byDot.Changes.Select(c => c.Seq).ToArray());
        NoteJournalPage byHyphen = await journalSource.ListChangesAsync(0, 10, ticker: "7203-T");
        Assert.Equal(new[] { 1L, 3L, 4L }, byHyphen.Changes.Select(c => c.Seq).ToArray());

        // Version 4 remains readable by Status/Journal/Trash sources (JournalSchemaVersion = 4).
        await ExecuteSqlAsync("PRAGMA user_version = 4;");
        NoteDatabaseStatus v4Status = await statusSource.GetStatusAsync();
        Assert.True(v4Status.DatabaseExists);
        Assert.Equal(4, v4Status.SchemaVersion);
        Assert.Equal(5, v4Status.RequiredSchemaVersion);
        Assert.False(v4Status.SchemaReady);
        Assert.Equal(3, v4Status.ActiveNoteCount);
        Assert.Equal(3, v4Status.PendingExternalChangeCount);
        Assert.Equal(4, v4Status.LatestJournalSeq);
        NoteJournalPage v4Journal = await journalSource.ListChangesAsync(0, 10);
        Assert.Equal(4, v4Journal.Changes.Count);
        NoteTrashPage v4Trash = await trashSource.ListTrashedAsync(0, 10);
        Assert.Equal(0, v4Trash.TotalMatched);

        await ExecuteSqlAsync("PRAGMA user_version = 6;");
        NoteDatabaseStatus v6Status = await statusSource.GetStatusAsync();
        Assert.True(v6Status.DatabaseExists);
        Assert.Equal(6, v6Status.SchemaVersion);
        Assert.False(v6Status.SchemaReady);
        Assert.Equal(3, v6Status.ActiveNoteCount);
        Assert.Equal(4, v6Status.LatestJournalSeq);
    }

    [Fact]
    public async Task TrashSource_PaginatesDeterministically_NormalizesDotAndHyphenTickers_AndExcludesActive()
    {
        await InitializeAsync();
        var repo = new NoteRepository(Connections());
        var baseTime = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Local);
        var active = new Note(Guid.NewGuid(), "active body", baseTime, baseTime) { RelatedTicker = "7203-T" };
        var trashDot = new Note(Guid.NewGuid(), "secret trashed dot", baseTime.AddMinutes(1), baseTime.AddMinutes(1)) { RelatedTicker = "7203.t", CatalystDate = new DateTime(2026, 12, 18) };
        var trashHyphen = new Note(Guid.NewGuid(), "secret trashed hyphen", baseTime.AddMinutes(2), baseTime.AddMinutes(2)) { RelatedTicker = "7203-T" };
        var trashOther = new Note(Guid.NewGuid(), "secret trashed msft", baseTime.AddMinutes(3), baseTime.AddMinutes(3)) { RelatedTicker = "MSFT" };

        foreach (var note in new[] { active, trashDot, trashHyphen, trashOther })
        {
            await repo.CreateAsync(note);
        }

        await repo.SoftDeleteAsync(trashDot.Id);
        await repo.SoftDeleteAsync(trashHyphen.Id);
        await repo.SoftDeleteAsync(trashOther.Id);

        var trashSource = new SqliteNoteTrashSource(DatabasePath);

        NoteTrashPage page1 = await trashSource.ListTrashedAsync(offset: 0, limit: 2);
        Assert.Equal(3, page1.TotalMatched);
        Assert.Equal(2, page1.Notes.Count);
        Assert.True(page1.HasMore);

        NoteTrashPage page2 = await trashSource.ListTrashedAsync(offset: 2, limit: 2);
        Assert.Equal(3, page2.TotalMatched);
        Assert.Single(page2.Notes);
        Assert.False(page2.HasMore);

        var returnedIds = page1.Notes.Concat(page2.Notes).Select(n => n.NoteId).ToArray();
        Assert.DoesNotContain(active.Id, returnedIds);
        Assert.Equal(3, returnedIds.Distinct().Count());
        Assert.Contains(trashDot.Id, returnedIds);
        Assert.Contains(trashHyphen.Id, returnedIds);
        Assert.Contains(trashOther.Id, returnedIds);

        NoteTrashPage pastEnd = await trashSource.ListTrashedAsync(offset: 3, limit: 2);
        Assert.Equal(3, pastEnd.TotalMatched);
        Assert.Empty(pastEnd.Notes);
        Assert.False(pastEnd.HasMore);

        NoteTrashPage toyotaByDot = await trashSource.ListTrashedAsync(offset: 0, limit: 10, ticker: "7203.T");
        Assert.Equal(2, toyotaByDot.TotalMatched);
        Assert.Equal(2, toyotaByDot.Notes.Count);
        Assert.Contains(toyotaByDot.Notes, n => n.NoteId == trashDot.Id && n.CatalystDate == new DateTime(2026, 12, 18));
        Assert.Contains(toyotaByDot.Notes, n => n.NoteId == trashHyphen.Id);
    }
}