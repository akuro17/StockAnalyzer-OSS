using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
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
    private const string ActiveIndex = "IX_Notes_Active_Newest_Keyset";
    private const string TickerIndex = "IX_Notes_CanonicalTicker_Newest";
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
    public void NDB07_OldPositionalAndNamedRecordCalls_DefaultToFalse()
    {
        var positional = new NoteDatabaseStatus(true, 5, 5, true, 2, 1, 3, 9);
        var named = new NoteDatabaseStatus(DatabaseExists: true, SchemaVersion: 5, RequiredSchemaVersion: 5,
            SchemaReady: true, ActiveNoteCount: 2, TrashedNoteCount: 1, PendingExternalChangeCount: 3, LatestJournalSeq: 9);
        Assert.Equal(positional, named);
        Assert.False(positional.ChronologicalIndexesReady);
        Assert.True((positional with { ChronologicalIndexesReady = true }).ChronologicalIndexesReady);
    }

    [Theory]
    [InlineData("both", true)]
    [InlineData("equivalent-quoted", true)]
    [InlineData("none", false)]
    [InlineData("only-active", false)]
    [InlineData("only-ticker", false)]
    [InlineData("other-table", false)]
    [InlineData("table-collision", false)]
    [InlineData("view-collision", false)]
    [InlineData("active-ascending", false)]
    [InlineData("ticker-descending", false)]
    [InlineData("wrong-collation", false)]
    [InlineData("wrong-predicate", false)]
    [InlineData("unicode-lookalike-predicate", false)]
    [InlineData("ticker-predicate-missing", false)]
    [InlineData("nonpartial", false)]
    [InlineData("unique", false)]
    [InlineData("expression", false)]
    [InlineData("extra-key", false)]
    public async Task NDB07_StatusMatchesDefinitions_AndRepeatedReadsNeverRepair(string fixture, bool expectedReady)
    {
        await InitializeAsync();
        string changes = fixture switch
        {
            "both" => string.Empty,
            "equivalent-quoted" => $"""
                DROP INDEX {ActiveIndex};
                DROP INDEX {TickerIndex};
                CREATE INDEX "{ActiveIndex}" ON "Notes"("CreatedAtUtcTicks" DESC, [Id] DESC) WHERE [IsDeleted]=0;
                CREATE INDEX "{TickerIndex}" ON "Notes"("CanonicalTicker" ASC, [CreatedAtUtcTicks] DESC, `Id` DESC)
                  where [IsDeleted] = 0 and "CanonicalTicker" is not null;
                """,
            "none" => $"DROP INDEX {ActiveIndex}; DROP INDEX {TickerIndex};",
            "only-active" => $"DROP INDEX {TickerIndex};",
            "only-ticker" => $"DROP INDEX {ActiveIndex};",
            "other-table" => $"DROP INDEX {ActiveIndex}; CREATE TABLE Other(Id TEXT, IsDeleted INTEGER, CreatedAtUtcTicks INTEGER); CREATE INDEX {ActiveIndex} ON Other(CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0;",
            "table-collision" => $"DROP INDEX {ActiveIndex}; CREATE TABLE {ActiveIndex}(Id TEXT);",
            "view-collision" => $"DROP INDEX {ActiveIndex}; CREATE VIEW {ActiveIndex} AS SELECT Id FROM Notes;",
            "active-ascending" => $"DROP INDEX {ActiveIndex}; CREATE INDEX {ActiveIndex} ON Notes(CreatedAtUtcTicks ASC, Id DESC) WHERE IsDeleted = 0;",
            "ticker-descending" => $"DROP INDEX {TickerIndex}; CREATE INDEX {TickerIndex} ON Notes(CanonicalTicker DESC, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0 AND CanonicalTicker IS NOT NULL;",
            "wrong-collation" => $"DROP INDEX {TickerIndex}; CREATE INDEX {TickerIndex} ON Notes(CanonicalTicker COLLATE NOCASE, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0 AND CanonicalTicker IS NOT NULL;",
            "wrong-predicate" => $"DROP INDEX {ActiveIndex}; CREATE INDEX {ActiveIndex} ON Notes(CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 1;",
            "unicode-lookalike-predicate" => $"ALTER TABLE Notes ADD COLUMN \"CanonicalTic\u212Aer\" TEXT; DROP INDEX {TickerIndex}; CREATE INDEX {TickerIndex} ON Notes(CanonicalTicker, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0 AND [CanonicalTic\u212Aer] IS NOT NULL;",
            "ticker-predicate-missing" => $"DROP INDEX {TickerIndex}; CREATE INDEX {TickerIndex} ON Notes(CanonicalTicker, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0;",
            "nonpartial" => $"DROP INDEX {ActiveIndex}; CREATE INDEX {ActiveIndex} ON Notes(CreatedAtUtcTicks DESC, Id DESC);",
            "unique" => $"DROP INDEX {ActiveIndex}; CREATE UNIQUE INDEX {ActiveIndex} ON Notes(CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0;",
            "expression" => $"DROP INDEX {ActiveIndex}; CREATE INDEX {ActiveIndex} ON Notes(CreatedAtUtcTicks + 0 DESC, Id DESC) WHERE IsDeleted = 0;",
            "extra-key" => $"DROP INDEX {ActiveIndex}; CREATE INDEX {ActiveIndex} ON Notes(CreatedAtUtcTicks DESC, Id DESC, Body) WHERE IsDeleted = 0;",
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        };
        await ExecuteSqlAsync(changes + " PRAGMA wal_checkpoint(TRUNCATE);");
        var beforeBytes = await File.ReadAllBytesAsync(DatabasePath);
        var before = await ReadSchemaFingerprintAsync();

        var statusSource = new SqliteNoteStatusSource(DatabasePath);
        NoteDatabaseStatus firstRead = await statusSource.GetStatusAsync();
        NoteDatabaseStatus secondRead = await statusSource.GetStatusAsync();
        Assert.True(firstRead.SchemaReady);
        Assert.Equal(5L, firstRead.SchemaVersion);
        Assert.Equal(expectedReady, firstRead.ChronologicalIndexesReady);
        Assert.Equal(firstRead, secondRead);
        Assert.Equal(before, await ReadSchemaFingerprintAsync());
        Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(DatabasePath));
    }

    [Fact]
    public async Task NDB07_MetadataInspectorDoesNotTurnProviderFailureIntoIncompatible()
    {
        await InitializeAsync();
        var cs = new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        await using var connection = new SqliteConnection(cs.ToString());
        await connection.OpenAsync();
        using var tx = connection.BeginTransaction(deferred: true);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NoteChronologicalIndexContract.InspectAsync(connection, tx, NoteChronologicalIndexContract.ActiveNewest, cancelled.Token));
        tx.Dispose();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NoteChronologicalIndexContract.InspectAsync(connection, tx, NoteChronologicalIndexContract.ActiveNewest, CancellationToken.None));
    }

    [Fact]
    public async Task NDB07_DeniedRealMetadataReadIsDataUnavailable_NotFalse()
    {
        await InitializeAsync();
        var failure = await Assert.ThrowsAsync<DataUnavailableException>(() =>
            SqliteNoteReadOnlyHelper.RunAsync(DatabasePath, async (connection, version) =>
            {
                Assert.Equal(NoteSchemaInitializer.CurrentSchemaVersion, version);
                using var snapshot = connection.BeginTransaction(deferred: true);
                SQLitePCL.strdelegate_authorizer denySchemaRead = (_, action, table, _, _, _) =>
                    action == SQLitePCL.raw.SQLITE_READ && table is ("sqlite_master" or "sqlite_schema")
                        ? SQLitePCL.raw.SQLITE_DENY : SQLitePCL.raw.SQLITE_OK;
                Assert.Equal(SQLitePCL.raw.SQLITE_OK, SQLitePCL.raw.sqlite3_set_authorizer(connection.Handle, denySchemaRead, null));
                try
                {
                    return await NoteChronologicalIndexContract.InspectAsync(connection, snapshot,
                        NoteChronologicalIndexContract.ActiveNewest, CancellationToken.None);
                }
                finally
                {
                    SQLitePCL.raw.sqlite3_set_authorizer(connection.Handle, default(SQLitePCL.strdelegate_authorizer), null);
                }
            }, CancellationToken.None));
        Assert.False(failure.IsBusy);
        Assert.False(failure.IsSchemaUnsupported);
        Assert.Equal(SQLitePCL.raw.SQLITE_AUTH, Assert.IsType<SqliteException>(failure.InnerException).SqliteErrorCode);
    }

    private async Task<string[]> ReadSchemaFingerprintAsync()
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        await using var connection = new SqliteConnection(cs.ToString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA schema_version;";
        var values = new List<string> { Convert.ToString(await command.ExecuteScalarAsync())! };
        command.CommandText = "SELECT type || ':' || name || ':' || coalesce(sql,'') FROM sqlite_schema ORDER BY type,name;";
        using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) values.Add(reader.GetString(0));
        return values.ToArray();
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
        Assert.False(status.ChronologicalIndexesReady);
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
        Assert.True(v5Status.ChronologicalIndexesReady);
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
        Assert.False(v4Status.ChronologicalIndexesReady);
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
        Assert.False(v6Status.ChronologicalIndexesReady);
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
