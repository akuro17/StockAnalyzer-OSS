using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Notes;

public sealed class NoteExternalWriteServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_note_external_write_" + Guid.NewGuid().ToString("N"));
    private readonly NoteDatabaseConnectionManager _connections;
    private readonly NoteRepository _repository;

    public NoteExternalWriteServiceTests()
    {
        _connections = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, _directory, pooling: false);
        _repository = new NoteRepository(_connections);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    private Task InitializeAsync() => new NoteSchemaInitializer(_connections).InitializeAsync();

    private NoteExternalWriteService Writer(bool allowModifyAppNotes = false)
        => new(NotesDatabaseLocation.FromDirectory(_directory), new NoteWriteSettings(allowModifyAppNotes));

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task NDB04_OwnershipLookup_OnlyExactSchemaMayReadJournal(int version, bool owned)
    {
        await InitializeAsync();
        var writer = Writer();
        var ownedId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var created = await writer.CreateAsync(Create("synthetic external note", ownedId), "synthetic fixture");
        Assert.Equal(NoteWriteStatus.Created, created.Status);
        var app = await AddAppNoteAsync("synthetic non-owned note");
        await ExecuteAsync($"PRAGMA user_version={version};");
        var before = await SnapshotAsync();
        Assert.Equal(owned, await writer.IsExternallyCreatedAsync(ownedId));
        Assert.False(await writer.IsExternallyCreatedAsync(app.Id));
        Assert.False(await writer.IsExternallyCreatedAsync(Guid.Empty));
        Assert.Equal(before, await SnapshotAsync());
        Assert.Equal(version.ToString(CultureInfo.InvariantCulture), Assert.Single(await QueryAsync("PRAGMA user_version;")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NDB04_OwnershipLookup_ConcurrentVersionAndJournalCommitUsesOneSnapshot(bool initiallyOwned)
    {
        await InitializeAsync();
        Assert.Equal("wal", Assert.Single(await QueryAsync("PRAGMA journal_mode;")));
        var lookup = Writer();
        var id = Guid.Parse("00000000-0000-0000-0000-000000000001");
        if (initiallyOwned)
            Assert.Equal(NoteWriteStatus.Created, (await Writer().CreateAsync(Create("initially owned", id), "synthetic")).Status);

        int committed = 0;
        lookup.AfterOwnershipVersionReadAsync = async ct =>
        {
            using var writer = await _connections.OpenConnectionAsync(ct);
            using var transaction = writer.BeginTransaction(deferred: false);
            using var command = writer.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = initiallyOwned
                ? "DELETE FROM NoteExternalChanges WHERE NoteId = $id; PRAGMA user_version=6;"
                : "INSERT INTO NoteExternalChanges(NoteId,Operation,ChangedAt) VALUES($id,'create','2026-08-19T12:00:00Z'); PRAGMA user_version=6;";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            await command.ExecuteNonQueryAsync(ct);
            transaction.Commit();
            committed++;
        };

        // The writer must commit while the lookup is still between the two reads; the lookup must
        // see the journal from v5 rather than the newer journal in the current WAL snapshot.
        Assert.Equal(initiallyOwned, await lookup.IsExternallyCreatedAsync(id));
        Assert.Equal(1, committed);
        Assert.Equal("6", Assert.Single(await QueryAsync("PRAGMA user_version;")));
        Assert.Equal(initiallyOwned ? "0" : "1", Assert.Single(await QueryAsync("SELECT COUNT(*) FROM NoteExternalChanges;")));
        Assert.False(await Writer().IsExternallyCreatedAsync(id));
    }

    [Fact]
    public async Task NDB04_OwnershipLookup_CancellationBetweenReadsRemainsCancellation()
    {
        await InitializeAsync();
        var lookup = Writer();
        using var cancellation = new CancellationTokenSource();
        lookup.AfterOwnershipVersionReadAsync = ct =>
        {
            Assert.Equal(cancellation.Token, ct);
            cancellation.Cancel();
            return Task.CompletedTask;
        };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup.IsExternallyCreatedAsync(Guid.NewGuid(), cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal("5", Assert.Single(await QueryAsync("PRAGMA user_version;")));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public async Task NDB04_OwnershipLookup_UnsupportedSchemaDoesNotNeedAJournal(int version)
    {
        await InitializeAsync();
        await ExecuteAsync($"DROP TABLE NoteExternalChanges; PRAGMA user_version={version};");
        var before = await QueryAsync("SELECT type, name, sql FROM sqlite_schema ORDER BY name;");
        Assert.False(await Writer().IsExternallyCreatedAsync(Guid.NewGuid()));
        Assert.Equal(before, await QueryAsync("SELECT type, name, sql FROM sqlite_schema ORDER BY name;"));
        Assert.Equal(version.ToString(CultureInfo.InvariantCulture), Assert.Single(await QueryAsync("PRAGMA user_version;")));
    }

    [Fact]
    public async Task NDB04_OwnershipLookup_MissingDatabaseDoesNotCreateFolderOrFile()
    {
        string missing = Path.Combine(_directory, "never-created");
        var location = NotesDatabaseLocation.FromDirectory(missing);
        var writer = new NoteExternalWriteService(location, new NoteWriteSettings(false));
        Assert.False(await writer.IsExternallyCreatedAsync(Guid.NewGuid()));
        Assert.False(Directory.Exists(missing));
        Assert.False(File.Exists(location.DatabasePath));
    }

    [Fact]
    public async Task NDB04_OwnershipLookup_CorruptDatabaseRemainsDataUnavailable()
    {
        byte[] original = "synthetic non-SQLite contents"u8.ToArray();
        await File.WriteAllBytesAsync(_connections.DatabasePath, original);
        await Assert.ThrowsAsync<DataUnavailableException>(() => Writer().IsExternallyCreatedAsync(Guid.NewGuid()));
        Assert.Equal(original, await File.ReadAllBytesAsync(_connections.DatabasePath));
    }

    [WindowsFact]
    public async Task NDB04_OwnershipLookup_ExistingDatabaseWithAnExclusiveHandleRemainsDataUnavailable()
    {
        await InitializeAsync();
        using (new FileStream(_connections.DatabasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // Exercise the read error after File.Exists succeeds, independently of ambiguous denied paths.
            Assert.True(File.Exists(_connections.DatabasePath));
            await Assert.ThrowsAsync<DataUnavailableException>(() => Writer().IsExternallyCreatedAsync(Guid.NewGuid()));
        }
        Assert.Equal("5", Assert.Single(await QueryAsync("PRAGMA user_version;")));
    }

    private static NoteCreateRequest Create(string body, Guid? id = null, string? ticker = null, DateTime? catalyst = null)
        => new(id, body, ticker, catalyst, null, null);

    private static NoteUpdateRequest Update(Note note, string? body = null, string? revision = null, params string[] clear)
        => new(note.Id, revision ?? NoteRevision.Of(note), body, null, null, null, null, clear.ToHashSet());

    private async Task<Note> AddAppNoteAsync(string body, Guid[]? attachments = null)
    {
        var note = new Note(Guid.NewGuid(), body, DateTime.Now, DateTime.Now) { AttachmentIds = (attachments ?? Array.Empty<Guid>()).ToImmutableArray() };
        await _repository.CreateAsync(note);
        return (await _repository.GetByIdAsync(note.Id))!;
    }

    private async Task<List<string>> QueryAsync(string sql)
    {
        using var connection = await _connections.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "<null>" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
        }

        return rows;
    }

    private async Task ExecuteAsync(string sql)
    {
        using var connection = await _connections.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<List<string>> SnapshotAsync()
        => (await QueryAsync("SELECT * FROM Notes ORDER BY Id;")).Concat(await QueryAsync("SELECT * FROM NoteExternalChanges ORDER BY Seq;")).ToList();

    /// <summary>Runs a write that must not succeed and proves it left both tables as they were.</summary>
    private async Task AssertNothingWrittenAsync(NoteWriteStatus expected, Func<Task<NoteWriteResult>> write)
    {
        var before = await SnapshotAsync();
        var result = await write();
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Note);
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task SinglePreviews_UseReadOnlySqlAndLeaveEveryTableAndHighWaterUnchanged()
    {
        await InitializeAsync();
        var writer = Writer();
        var id = Guid.NewGuid();
        var create = new NoteCreateRequest(id, "one #tag", "ABC", new DateTime(2024, 1, 2), new DateTime(2024, 1, 1), TimeFrame.D1);
        var sql = new List<string>();
        writer.ObserveReadOnlyConnection = connection =>
            SQLitePCL.raw.sqlite3_trace(connection.Handle, (SQLitePCL.strdelegate_trace)((_, statement) => sql.Add(statement)), null);

        async Task<List<string>> AllRows()
        {
            var rows = await SnapshotAsync();
            foreach (string q in new[] { "SELECT * FROM Attachments ORDER BY Id;", "SELECT * FROM NoteHashtags ORDER BY 1,2;",
                "SELECT id,hex(block) FROM NotesFts_data ORDER BY id;", "SELECT segid,hex(term),pgno FROM NotesFts_idx ORDER BY segid,term;",
                "SELECT id,hex(sz) FROM NotesFts_docsize ORDER BY id;", "SELECT k,hex(v) FROM NotesFts_config ORDER BY k;",
                "SELECT * FROM sqlite_sequence ORDER BY name;", "SELECT COALESCE(MAX(Seq),0) FROM NoteExternalChanges;",
                "SELECT * FROM sqlite_schema ORDER BY type,name;" })
                rows.AddRange(await QueryAsync(q));
            return rows;
        }
        async Task Check(Func<Task<NoteWritePreview>> query, NoteWriteStatus status, params string[] fields)
        {
            var before = await AllRows();
            sql.Clear();
            var result = await query();
            Assert.Equal(status, result.Status);
            Assert.Equal(fields, result.ChangedFields);
            Assert.NotEmpty(sql);
            Assert.All(sql, statement =>
            {
                string command = statement.Trim().TrimEnd(';');
                // FTS5 reads data_version on its first use. Accept only these exact read-only PRAGMAs (no assignments).
                bool readPragma = command.Equals("PRAGMA user_version", StringComparison.OrdinalIgnoreCase)
                    || command.Equals("PRAGMA 'main'.data_version", StringComparison.OrdinalIgnoreCase);
                Assert.True(readPragma || new[] { "BEGIN", "SELECT", "ROLLBACK", "COMMIT" }
                    .Any(prefix => command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)), statement);
            });
            Assert.Equal(before, await AllRows());
        }
        string[] all = ["body", "catalystDate", "chartAnchorDate", "chartTimeFrame", "relatedTicker"];
        await Check(() => writer.PreviewCreateAsync(create with { NoteId = null }), NoteWriteStatus.Created, all);
        await Check(() => writer.PreviewCreateAsync(create), NoteWriteStatus.Created, all);
        var made = await writer.CreateAsync(create, null);
        Assert.Equal(NoteWriteStatus.Created, made.Status);
        var note = made.Note!;
        await Check(() => writer.PreviewCreateAsync(create), NoteWriteStatus.AlreadyExists);
        await Check(() => writer.PreviewCreateAsync(create with { Body = "different" }), NoteWriteStatus.Conflict);
        await Check(() => writer.PreviewUpdateAsync(Update(note, body: note.Body, revision: "stale")), NoteWriteStatus.Unchanged);
        var update = Update(note, "two", null, NoteClearFields.RelatedTicker);
        await Check(() => writer.PreviewUpdateAsync(update), NoteWriteStatus.Updated, "body", "relatedTicker");
        // A different operation was admissible on this same snapshot. The real writer must not reuse that preview.
        await Check(() => writer.PreviewDeleteAsync(id, NoteRevision.Of(note)), NoteWriteStatus.Deleted, "isDeleted");
        var applied = await writer.UpdateAsync(update, null);
        Assert.Equal(NoteWriteStatus.Updated, applied.Status);
        await Check(() => writer.PreviewDeleteAsync(id, NoteRevision.Of(note)), NoteWriteStatus.Conflict);
        Assert.Equal(NoteWriteStatus.Conflict, (await writer.SoftDeleteAsync(id, NoteRevision.Of(note), null)).Status);
        await Check(() => writer.PreviewUpdateAsync(Update(note, "changed again")), NoteWriteStatus.Conflict);
        Assert.Equal(NoteWriteStatus.Conflict, (await writer.UpdateAsync(Update(note, "changed again"), null)).Status);
        string revision = NoteRevision.Of(applied.Note!);
        await Check(() => writer.PreviewDeleteAsync(id, revision), NoteWriteStatus.Deleted, "isDeleted");
        Assert.Equal(NoteWriteStatus.Deleted, (await writer.SoftDeleteAsync(id, revision, null)).Status);
        await Check(() => writer.PreviewDeleteAsync(id, "stale"), NoteWriteStatus.AlreadyDeleted);
        await Check(() => writer.PreviewUpdateAsync(update), NoteWriteStatus.InTrash);
        await Check(() => writer.PreviewCreateAsync(create), NoteWriteStatus.Conflict);
        await ExecuteAsync($"DELETE FROM Notes WHERE Id='{id:D}'");
        await Check(() => writer.PreviewCreateAsync(create), NoteWriteStatus.Conflict);
        await Check(() => writer.PreviewDeleteAsync(id, "stale"), NoteWriteStatus.NotFound);
        var app = await AddAppNoteAsync("private");
        await Check(() => writer.PreviewUpdateAsync(Update(app,"new","stale")), NoteWriteStatus.Forbidden);
        await Check(() => writer.PreviewDeleteAsync(app.Id,"stale"), NoteWriteStatus.Forbidden);
        await _repository.SoftDeleteAsync(app.Id);
        await Check(() => writer.PreviewDeleteAsync(app.Id,"stale"), NoteWriteStatus.Forbidden);
        await Check(() => writer.PreviewUpdateAsync(Update(app,"new","stale")), NoteWriteStatus.InTrash);
    }

    [Theory]
    [InlineData("Notes")]
    [InlineData("NoteExternalChanges")]
    [InlineData("NoteHashtags")]
    [InlineData("NotesFts")]
    public async Task SinglePreview_ServerIdInDeficientV5StoreReturnsSameFailureAsCommitWithoutChanges(string missing)
    {
        await InitializeAsync();
        await ExecuteAsync($"DROP TABLE {missing};");
        var writer = Writer();
        var request = Create("fixture #tag"); // Omitted noteId.
        var state = await QueryAsync("SELECT name,sql FROM sqlite_schema ORDER BY name;");
        string[] tables = ["Notes", "NoteExternalChanges", "Attachments", "NoteHashtags", "sqlite_sequence"];
        async Task<string[]> Rows()
        {
            var all = new List<string>();
            foreach (var table in tables.Where(t => t != missing)) all.AddRange(await QueryAsync($"SELECT * FROM {table} ORDER BY rowid;"));
            return all.ToArray();
        }
        var before = await Rows();
        var preview = await writer.PreviewCreateAsync(request);
        Assert.Equal(NoteWriteStatus.Unavailable, preview.Status);
        Assert.Empty(preview.ChangedFields);
        Assert.Equal(before, await Rows());
        Assert.Equal(NoteWriteStatus.Unavailable, (await writer.CreateAsync(request, null)).Status);
        Assert.Equal(before, await Rows());
        Assert.Equal(state, await QueryAsync("SELECT name,sql FROM sqlite_schema ORDER BY name;"));
        Assert.Equal("5", Assert.Single(await QueryAsync("PRAGMA user_version;")));
    }

    [Theory]
    [InlineData("NoteExternalChanges", false)]
    [InlineData("NoteExternalChanges", true)]
    [InlineData("NoteHashtags", false)]
    [InlineData("NotesFts", false)]
    public async Task SinglePreview_AllowedAppMutationStillChecksAffectedStorage(string missing, bool delete)
    {
        await InitializeAsync();
        var writer = Writer(allowModifyAppNotes: true);
        var app = await AddAppNoteAsync("baseline");
        var trashed = await AddAppNoteAsync("gone");
        await _repository.SoftDeleteAsync(trashed.Id);
        await ExecuteAsync($"DROP TABLE {missing};");
        string revision = NoteRevision.Of(app);
        var before = await QueryAsync("SELECT * FROM Notes ORDER BY Id;");
        var update = Update(app, "modified #tag");
        var projected = delete ? await writer.PreviewDeleteAsync(app.Id, revision) : await writer.PreviewUpdateAsync(update);
        Assert.Equal(NoteWriteStatus.Unavailable, projected.Status);
        Assert.Equal(before, await QueryAsync("SELECT * FROM Notes ORDER BY Id;"));
        var applied = delete ? await writer.SoftDeleteAsync(app.Id, revision, null) : await writer.UpdateAsync(update, null);
        Assert.Equal(projected.Status, applied.Status);
        Assert.Equal(before, await QueryAsync("SELECT * FROM Notes ORDER BY Id;"));
        Assert.Equal(NoteWriteStatus.Unchanged, (await writer.PreviewUpdateAsync(Update(app, app.Body, "stale"))).Status);
        Assert.Equal(NoteWriteStatus.AlreadyDeleted, (await writer.PreviewDeleteAsync(trashed.Id, "stale")).Status);
        Assert.Equal(NoteWriteStatus.Conflict, (await writer.PreviewDeleteAsync(app.Id, "stale")).Status);
        if (missing is "NoteHashtags" or "NotesFts") // Soft deletion does not update hashtags or NormalizedBody.
        {
            Assert.Equal(NoteWriteStatus.Deleted, (await writer.PreviewDeleteAsync(app.Id, revision)).Status);
            Assert.Equal(NoteWriteStatus.Deleted, (await writer.SoftDeleteAsync(app.Id, revision, null)).Status);
        }
    }

    [Fact]
    public async Task SinglePreview_MissingDbNeverCreatesItAndVersionMismatchIsRefused()
    {
        string missing = Path.Combine(_directory, "single-preview-missing");
        var absent = new NoteExternalWriteService(NotesDatabaseLocation.FromDirectory(missing),new());
        Assert.Equal(NoteWriteStatus.SchemaNotReady, (await absent.PreviewCreateAsync(Create("example"))).Status);
        Assert.False(Directory.Exists(missing));
        await InitializeAsync();
        await ExecuteAsync("PRAGMA user_version=4;");
        Assert.Equal(NoteWriteStatus.SchemaNotReady, (await Writer().PreviewCreateAsync(Create("example"))).Status);
        Assert.Equal("4",Assert.Single(await QueryAsync("PRAGMA user_version;")));
    }

    // C-1
    [Fact]
    public async Task AVersion3Database_IsMigratedToVersion4_WithItsRowsIntact()
    {
        await InitializeAsync();
        var note = await AddAppNoteAsync("kept #tag");
        await ExecuteAsync("DROP TABLE NoteExternalChanges; PRAGMA user_version = 3;");
        var before = await QueryAsync("SELECT * FROM Notes;");

        await InitializeAsync();

        Assert.Equal(new[] { "5" }, await QueryAsync("PRAGMA user_version;"));
        Assert.Equal(before, await QueryAsync("SELECT * FROM Notes;"));
        Assert.Empty(await QueryAsync("SELECT * FROM NoteExternalChanges;"));
        Assert.Equal("kept #tag", (await _repository.GetByIdAsync(note.Id))!.Body);
    }

    // C-2: the successful statuses, and the journal they leave.
    [Fact]
    public async Task CreateUpdateAndDelete_WriteTheNoteAndOneJournalRowEach()
    {
        await InitializeAsync();
        var writer = Writer();
        var id = Guid.NewGuid();
        var request = Create("決算メモ #Earnings https://example.com/a", id, "7203-T", new DateTime(2026, 12, 18, 9, 30, 0));

        var created = await writer.CreateAsync(request, "agent");
        Assert.Equal(NoteWriteStatus.Created, created.Status);
        Assert.Equal(id, created.Note!.Id);
        Assert.Equal(new[] { "earnings" }, created.Note.Hashtags);
        Assert.Equal(new[] { "https://example.com/a" }, created.Note.LinkUrls);
        Assert.Equal(new DateTime(2026, 12, 18), created.Note.CatalystDate);
        Assert.False(created.Note.IsPinned);
        Assert.True(await writer.IsExternallyCreatedAsync(id));
        Assert.Equal(NoteRevision.Of((await _repository.GetByIdAsync(id))!), NoteRevision.Of(created.Note));

        Assert.Equal(NoteWriteStatus.AlreadyExists, (await writer.CreateAsync(request, "agent")).Status);
        await AssertNothingWrittenAsync(NoteWriteStatus.Conflict, () => writer.CreateAsync(request with { Body = "other" }, "agent"));

        var updated = await writer.UpdateAsync(Update(created.Note, body: "修正 #new"), "agent");
        Assert.Equal(NoteWriteStatus.Updated, updated.Status);
        Assert.Equal("修正 #new", updated.Note!.Body);
        Assert.Equal("7203-T", updated.Note.RelatedTicker);
        Assert.Equal(new[] { "new" }, updated.Note.Hashtags);
        Assert.NotEqual(NoteRevision.Of(created.Note), NoteRevision.Of(updated.Note));

        // The same update repeated with the first revision changes nothing and succeeds.
        var snapshot = await SnapshotAsync();
        Assert.Equal(NoteWriteStatus.Unchanged, (await writer.UpdateAsync(Update(created.Note, body: "修正 #new"), "agent")).Status);
        Assert.Equal(snapshot, await SnapshotAsync());

        var cleared = await writer.UpdateAsync(Update(updated.Note, clear: new[] { NoteClearFields.RelatedTicker, NoteClearFields.CatalystDate }), "agent");
        Assert.Equal(NoteWriteStatus.Updated, cleared.Status);
        Assert.Null(cleared.Note!.RelatedTicker);
        Assert.Null(cleared.Note.CatalystDate);

        var deleted = await writer.SoftDeleteAsync(id, NoteRevision.Of(cleared.Note), "agent");
        Assert.Equal(NoteWriteStatus.Deleted, deleted.Status);
        Assert.True(deleted.Note!.IsDeleted);
        Assert.Equal(cleared.Note.UpdatedAt, deleted.Note.UpdatedAt);
        Assert.Equal(NoteWriteStatus.AlreadyDeleted, (await writer.SoftDeleteAsync(id, "stale", "agent")).Status);

        Assert.Equal(
            new[]
            {
                "create|agent|<null>|7203-T|1|0",
                "update|agent|7203-T|7203-T|0|0",
                "update|agent|7203-T|<null>|0|0",
                "delete|agent|<null>|<null>|0|0",
            },
            await QueryAsync("SELECT Operation, ClientName, TickerBefore, TickerAfter, RowBeforeJson IS NULL, IsApplied FROM NoteExternalChanges ORDER BY Seq;"));
        var copies = await QueryAsync("SELECT RowBeforeJson FROM NoteExternalChanges WHERE Operation = 'update' ORDER BY Seq;");
        Assert.Contains("決算メモ", copies[0]); // non-ASCII text is stored as it is
    }

    [Fact]
    public async Task AMissingStaleOrTrashedNote_IsNotWritten()
    {
        await InitializeAsync();
        var writer = Writer();
        var note = (await writer.CreateAsync(Create("text"), null)).Note!;
        var missing = note with { Id = Guid.NewGuid() };

        await AssertNothingWrittenAsync(NoteWriteStatus.NotFound, () => writer.UpdateAsync(Update(missing, body: "x"), null));
        await AssertNothingWrittenAsync(NoteWriteStatus.NotFound, () => writer.SoftDeleteAsync(missing.Id, NoteRevision.Of(missing), null));
        await AssertNothingWrittenAsync(NoteWriteStatus.Conflict, () => writer.UpdateAsync(Update(note, body: "x", revision: "stale"), null));
        await AssertNothingWrittenAsync(NoteWriteStatus.Conflict, () => writer.SoftDeleteAsync(note.Id, "stale", null));

        await _repository.SoftDeleteAsync(note.Id);
        await AssertNothingWrittenAsync(NoteWriteStatus.InTrash, () => writer.UpdateAsync(Update(note, body: "x"), null));
        await AssertNothingWrittenAsync(NoteWriteStatus.Conflict, () => writer.CreateAsync(Create("text", note.Id), null));
    }

    [Fact]
    public async Task AnAppNote_IsChangedOnlyWhenAllowed_AndKeepsItsPinAndAttachments()
    {
        await InitializeAsync();
        var attachmentId = Guid.NewGuid();
        var token = NoteImageTokenExtractor.Build(attachmentId);
        var app = await AddAppNoteAsync($"typed in the app {token}", new[] { attachmentId });
        await _repository.SetPinnedAsync(app.Id, true);
        app = (await _repository.GetByIdAsync(app.Id))!;

        await AssertNothingWrittenAsync(NoteWriteStatus.Forbidden, () => Writer().UpdateAsync(Update(app, body: $"x {token}"), null));
        await AssertNothingWrittenAsync(NoteWriteStatus.Forbidden, () => Writer().SoftDeleteAsync(app.Id, NoteRevision.Of(app), null));
        await AssertNothingWrittenAsync(NoteWriteStatus.Conflict, () => Writer(allowModifyAppNotes: true).CreateAsync(Create(app.Body, app.Id), null));

        var allowed = Writer(allowModifyAppNotes: true);
        await AssertNothingWrittenAsync(NoteWriteStatus.ImageTokenViolation, () => allowed.UpdateAsync(Update(app, body: "token removed"), null));
        await AssertNothingWrittenAsync(NoteWriteStatus.ImageTokenViolation,
            () => allowed.UpdateAsync(Update(app, body: $"{token} {NoteImageTokenExtractor.Build(Guid.NewGuid())}"), null));

        var updated = await allowed.UpdateAsync(Update(app, body: $"moved {token}"), null);
        Assert.Equal(NoteWriteStatus.Updated, updated.Status);
        Assert.True(updated.Note!.IsPinned);
        Assert.Equal(new[] { attachmentId }, updated.Note.AttachmentIds);
        Assert.Equal(app.CreatedAt, updated.Note.CreatedAt);
        Assert.False(await allowed.IsExternallyCreatedAsync(app.Id));
    }

    // C-7
    [Fact]
    public async Task AnAbsentDatabase_IsNeverCreated()
    {
        var writer = Writer();
        var databasePath = NotesDatabaseLocation.FromDirectory(_directory).DatabasePath;

        Assert.Equal(NoteWriteStatus.SchemaNotReady, (await writer.CreateAsync(Create("text"), null)).Status);
        Assert.Equal(NoteWriteStatus.SchemaNotReady, (await writer.SoftDeleteAsync(Guid.NewGuid(), "r", null)).Status);
        Assert.False(await writer.IsExternallyCreatedAsync(Guid.NewGuid()));
        Assert.False(File.Exists(databasePath));

        Directory.Delete(_directory); // the test's own manager made the folder; the writer must not need or recreate it
        Assert.Equal(NoteWriteStatus.SchemaNotReady, (await writer.CreateAsync(Create("text"), null)).Status);
        Assert.False(Directory.Exists(_directory));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public async Task AnotherSchemaVersion_IsNeitherWrittenNorMigrated(int version)
    {
        await InitializeAsync();
        var note = await AddAppNoteAsync("text");
        await ExecuteAsync($"PRAGMA user_version = {version};");

        await AssertNothingWrittenAsync(NoteWriteStatus.SchemaNotReady, () => Writer(true).CreateAsync(Create("new"), null));
        await AssertNothingWrittenAsync(NoteWriteStatus.SchemaNotReady, () => Writer(true).UpdateAsync(Update(note, body: "x"), null));

        Assert.Equal(new[] { version.ToString(CultureInfo.InvariantCulture) }, await QueryAsync("PRAGMA user_version;"));
    }

    // F-L3: the version holds at the time of the write, not only at the earlier read-only probe. The uncommitted change below is
    // invisible to the probe and holds the write lock the writer then waits for.
    [Fact]
    public async Task AVersionChangedWhileTheWriterWaitsForTheLock_IsNotWritten()
    {
        await InitializeAsync();
        await AddAppNoteAsync("text");
        var before = await SnapshotAsync();
        using var holder = await _connections.OpenConnectionAsync();
        using var transaction = holder.BeginTransaction(deferred: false);
        using (var command = holder.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"PRAGMA user_version = {NoteSchemaInitializer.CurrentSchemaVersion + 1};";
            await command.ExecuteNonQueryAsync();
        }

        var write = Task.Run(() => Writer().CreateAsync(Create("new"), null));
        // Well below the writer's lock wait. A thread-pool delay could outlast it on a loaded machine, so this thread sleeps.
        Thread.Sleep(TimeSpan.FromMilliseconds(500));
        transaction.Commit();

        Assert.Equal(NoteWriteStatus.SchemaNotReady, (await write).Status);
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task ADatabaseLockedByAnotherWriter_IsBusy()
    {
        await InitializeAsync();
        await AddAppNoteAsync("text");
        using var holder = await _connections.OpenConnectionAsync();
        using var transaction = holder.BeginTransaction(deferred: false);

        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var result = await Writer().CreateAsync(Create("new"), null);

        Assert.Equal(NoteWriteStatus.Busy, result.Status);
        // The wait is the database's busy timeout, not the library's 30 s default (the margin allows for a loaded machine).
        Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task ADamagedDatabase_IsUnavailable()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(NotesDatabaseLocation.FromDirectory(_directory).DatabasePath, new string('x', 4096));

        Assert.Equal(NoteWriteStatus.Unavailable, (await Writer().CreateAsync(Create("text"), null)).Status);
        await Assert.ThrowsAsync<DataUnavailableException>(() => Writer().IsExternallyCreatedAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task ACancelledWrite_ThrowsAndLeavesNothing()
    {
        await InitializeAsync();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer().CreateAsync(Create("text"), null, cancelled.Token));

        Assert.Empty(await SnapshotAsync());
    }

    // C-3
    [Fact]
    public async Task TwoWritersInParallel_LoseNoNoteAndNoJournalRow()
    {
        await InitializeAsync();
        const int perWriter = 10;

        await Task.WhenAll(new[] { Writer(), Writer() }.Select(writer => Task.Run(async () =>
        {
            for (int i = 0; i < perWriter; i++)
            {
                Assert.Equal(NoteWriteStatus.Created, (await writer.CreateAsync(Create($"note {i}"), null)).Status);
            }
        })));

        Assert.Equal(2 * perWriter, (await _repository.GetAllActiveAsync()).Count);
        Assert.Equal(2 * perWriter, (await QueryAsync("SELECT Seq FROM NoteExternalChanges;")).Count);
    }

    // C-4
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermanentDeletion_LeavesNoCopyOfTheText_ButKeepsPendingRows(bool emptyTrash)
    {
        await InitializeAsync();
        var writer = Writer();
        var note = (await writer.CreateAsync(new NoteCreateRequest(null, "secret", "MSFT", null, null, null), null)).Note!;
        var other = (await writer.CreateAsync(Create("other"), null)).Note!;
        await ExecuteAsync("UPDATE NoteExternalChanges SET IsApplied = 1;");
        var updated = (await writer.UpdateAsync(Update(note, body: "secret two"), null)).Note!;
        await writer.SoftDeleteAsync(note.Id, NoteRevision.Of(updated), null);

        if (emptyTrash) await _repository.EmptyTrashAsync();
        else await _repository.PermanentlyDeleteAsync(note.Id);

        // The applied create row stays without a text or a ticker (it retires the id); pending rows keep their tickers for the cache.
        Assert.Equal(
            new[] { "create|<null>|<null>|<null>|1", "update|<null>|MSFT|MSFT|0", "delete|<null>|MSFT|<null>|0" },
            await QueryAsync($"SELECT Operation, RowBeforeJson, TickerBefore, TickerAfter, IsApplied FROM NoteExternalChanges WHERE NoteId = '{note.Id}' ORDER BY Seq;"));
        Assert.Single(await QueryAsync($"SELECT Seq FROM NoteExternalChanges WHERE NoteId = '{other.Id}';"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheIdOfAPermanentlyDeletedNote_CannotBeCreatedAgain(bool rowsWereAppliedBeforeTheDeletion)
    {
        await InitializeAsync();
        var writer = Writer();
        var id = Guid.NewGuid();
        var note = (await writer.CreateAsync(Create("text", id), "agent")).Note!;
        await writer.SoftDeleteAsync(id, NoteRevision.Of(note), "agent");
        if (rowsWereAppliedBeforeTheDeletion) await ExecuteAsync("UPDATE NoteExternalChanges SET IsApplied = 1;");
        await _repository.PermanentlyDeleteAsync(id);

        await AssertNothingWrittenAsync(NoteWriteStatus.Conflict, () => writer.CreateAsync(Create("text", id), "agent"));
        await AssertNothingWrittenAsync(NoteWriteStatus.Conflict, () => writer.CreateAsync(Create("other text", id), "agent"));
        await AssertNothingWrittenAsync(NoteWriteStatus.NotFound, () => writer.SoftDeleteAsync(id, NoteRevision.Of(note), "agent"));
        if (rowsWereAppliedBeforeTheDeletion)
        {
            Assert.Equal(new[] { "create|<null>|<null>|<null>" },
                await QueryAsync("SELECT Operation, ClientName, TickerAfter, RowBeforeJson FROM NoteExternalChanges;"));
        }
    }

    // L-4: a database that is refused is only read, so its journal mode stays what it was.
    [Fact]
    public async Task ARefusedDatabase_IsNotSwitchedToWriteAheadLogging()
    {
        await InitializeAsync();
        await ExecuteAsync("PRAGMA user_version = 3; PRAGMA journal_mode = DELETE;");

        Assert.Equal(NoteWriteStatus.SchemaNotReady, (await Writer().CreateAsync(Create("text"), null)).Status);

        var connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = NotesDatabaseLocation.FromDirectory(_directory).DatabasePath,
            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("delete", (string?)await command.ExecuteScalarAsync());
    }

    // C-6 and C-9
    [Fact]
    public async Task UpdateIfUnchanged_WritesOnlyOverTheBaselineContent_AndKeepsAPinSetMeanwhile()
    {
        await InitializeAsync();
        var baseline = await AddAppNoteAsync("original");
        await _repository.SetPinnedAsync(baseline.Id, true);
        var pinned = (await _repository.GetByIdAsync(baseline.Id))!;
        Assert.True(pinned.IsPinned);
        Assert.Equal("original", pinned.Body);
        Assert.True(pinned.UpdatedAt >= baseline.UpdatedAt);
        Assert.True(NoteRepository.HasSameContent(pinned, baseline));

        var saved = await _repository.UpdateIfUnchangedAsync(baseline with { Body = "edited", IsPinned = false }, baseline);
        Assert.Equal("edited", saved!.Body);
        Assert.True(saved.IsPinned);

        Assert.Null(await _repository.UpdateIfUnchangedAsync(baseline with { Body = "stale edit" }, baseline));
        Assert.Equal("edited", (await _repository.GetByIdAsync(baseline.Id))!.Body);
        Assert.Null(await _repository.UpdateIfUnchangedAsync(saved with { Id = Guid.NewGuid() }, saved));

        await _repository.SoftDeleteAsync(saved.Id);
        Assert.Null(await _repository.UpdateIfUnchangedAsync(saved with { Body = "revived" }, saved));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.SetPinnedAsync(Guid.NewGuid(), true));
    }

    // L-2: the two updates share one statement and differ only in the pin column.
    [Fact]
    public async Task Update_WritesThePin_UnlikeTheConditionalUpdate()
    {
        await InitializeAsync();
        var note = await AddAppNoteAsync("original");

        await _repository.UpdateAsync(note with { IsPinned = true });
        Assert.True((await _repository.GetByIdAsync(note.Id))!.IsPinned);

        await _repository.UpdateAsync(note with { IsPinned = false });
        Assert.False((await _repository.GetByIdAsync(note.Id))!.IsPinned);
    }

    [Fact]
    public void HasSameContent_ComparesEveryEditableValue()
    {
        var baseline = new Note(Guid.NewGuid(), "body", DateTime.Now, DateTime.Now);

        Assert.True(NoteRepository.HasSameContent(baseline with { IsPinned = true, UpdatedAt = DateTime.Now.AddDays(1) }, baseline));
        foreach (var changed in new[]
        {
            baseline with { Body = "Body" },
            baseline with { RelatedTicker = "MSFT" },
            baseline with { ChartAnchorDate = DateTime.Today },
            baseline with { ChartTimeframe = TimeFrame.D1 },
            baseline with { CatalystDate = DateTime.Today },
            baseline with { AttachmentIds = ImmutableArray.Create(Guid.NewGuid()) },
            baseline with { IsDeleted = true },
        })
        {
            Assert.False(NoteRepository.HasSameContent(changed, baseline));
        }
    }

    // C-8
    [Theory]
    [InlineData("2026-12-05T10:20:30.1234567+09:00")]
    [InlineData("2026-12-05T10:20:30.1234567")]
    [InlineData("2026-12-05T10:20:30.0000000Z")]
    [InlineData("2026-12-05T10:20:30.0000000-04:00")]
    [InlineData("2026-12-05 10:20:30")]
    public async Task TheRevisionOfAStoredRow_IsAcceptedAsItIs_AndAnyOtherSpellingIsAConflict(string storedUpdatedAt)
    {
        await InitializeAsync();
        var writer = Writer(allowModifyAppNotes: true);
        var id = (await AddAppNoteAsync("text")).Id;
        async Task<Note> StoreUpdatedAtTextAsync()
        {
            await ExecuteAsync($"UPDATE Notes SET UpdatedAt = '{storedUpdatedAt}', IsDeleted = 0 WHERE Id = '{id}';");
            return (await _repository.GetByIdAsync(id))!;
        }

        var note = await StoreUpdatedAtTextAsync();
        var reformatted = note.UpdatedAt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        await AssertNothingWrittenAsync(NoteWriteStatus.Conflict, () => writer.UpdateAsync(Update(note, body: "x", revision: reformatted), null));
        Assert.Equal(NoteWriteStatus.Updated, (await writer.UpdateAsync(Update(note, body: "changed"), null)).Status);

        note = await StoreUpdatedAtTextAsync();
        Assert.Equal(NoteWriteStatus.Deleted, (await writer.SoftDeleteAsync(id, NoteRevision.Of(note), null)).Status);
    }

    // C-10
    [Fact]
    public async Task DeleteIfUnreferenced_RemovesOnlyTheAttachmentsNoNoteRefersTo()
    {
        await InitializeAsync();
        var attachments = new AttachmentRepository(_connections);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var referenced = (await attachments.SaveAsync(png, "a.png")).Attachment!;
        var orphan = (await attachments.SaveAsync(png, "b.png")).Attachment!;
        var note = await AddAppNoteAsync("with image", new[] { referenced.Id });
        await _repository.SoftDeleteAsync(note.Id); // a trashed note still refers to its attachment

        await attachments.DeleteIfUnreferencedAsync(new[] { referenced.Id, orphan.Id, Guid.NewGuid() });

        Assert.NotNull(await attachments.GetByIdAsync(referenced.Id));
        Assert.True(File.Exists(attachments.GetFilePath(referenced)));
        Assert.Null(await attachments.GetByIdAsync(orphan.Id));
        Assert.False(File.Exists(attachments.GetFilePath(orphan)));
    }

    [Fact]
    public async Task CreateAsync_AndUpdateAsync_WhenBodyExceeds65536Utf8Bytes_ReturnInvalidArgumentWithoutWriting()
    {
        await InitializeAsync();
        var writer = Writer();
        var maxBody = new string('a', NoteRepository.BodyHardLimitUtf8Bytes);
        var overLimitBody = new string('a', NoteRepository.BodyHardLimitUtf8Bytes + 1);

        var created = await writer.CreateAsync(Create(maxBody), "agent");
        Assert.Equal(NoteWriteStatus.Created, created.Status);

        await AssertNothingWrittenAsync(NoteWriteStatus.InvalidArgument, () => writer.CreateAsync(Create(overLimitBody), "agent"));
        await AssertNothingWrittenAsync(NoteWriteStatus.InvalidArgument, () => writer.UpdateAsync(Update(created.Note!, body: overLimitBody), "agent"));
    }
}
