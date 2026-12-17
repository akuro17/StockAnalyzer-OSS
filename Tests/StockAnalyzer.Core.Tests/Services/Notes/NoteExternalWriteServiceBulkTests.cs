using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services.Notes;

public sealed class NoteExternalWriteServiceBulkTests : IDisposable
{
    private static readonly IReadOnlySet<string> NoClear = ImmutableHashSet<string>.Empty;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_note_bulk_write_" + Guid.NewGuid().ToString("N"));
    private readonly NoteDatabaseConnectionManager _connections;
    private readonly NoteRepository _repository;

    public NoteExternalWriteServiceBulkTests()
    {
        _connections = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, _directory, pooling: false);
        _repository = new NoteRepository(_connections);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_directory, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    private Task InitializeAsync() => new NoteSchemaInitializer(_connections).InitializeAsync();

    private NoteExternalWriteService Writer(bool allowModifyAppNotes = false)
        => new(NotesDatabaseLocation.FromDirectory(_directory), new NoteWriteSettings(allowModifyAppNotes));

    private static NoteBulkItem BulkItem(
        Guid id,
        string body,
        string? ticker = null,
        DateTime? catalyst = null,
        DateTime? anchor = null,
        TimeFrame? timeframe = null,
        IReadOnlySet<string>? clear = null,
        string? expectedRevision = null,
        string? preValidationErrorCode = null)
        => new(id, body, ticker, catalyst, anchor, timeframe, clear ?? NoClear, expectedRevision, preValidationErrorCode);

    private static string ExpectedSha256(string body)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    private async Task<List<string>> SnapshotTablesAsync()
    {
        using var connection = await _connections.OpenConnectionAsync();
        var rows = new List<string>();
        foreach (string sql in new[] { "SELECT * FROM Notes ORDER BY Id;", "SELECT * FROM NoteExternalChanges ORDER BY Seq;" })
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "<null>" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
            }
        }

        return rows;
    }

    private async Task<long> MaxJournalSeqAsync()
    {
        using var connection = await _connections.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(Seq), 0) FROM NoteExternalChanges;";
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private async Task<Note> AddAppNoteAsync(string body)
    {
        var note = new Note(Guid.NewGuid(), body, DateTime.Now, DateTime.Now);
        await _repository.CreateAsync(note);
        return (await _repository.GetByIdAsync(note.Id))!;
    }

    private async Task SetUserVersionAsync(long version)
    {
        using var connection = await _connections.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA user_version = {version};";
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Atomic_WhenAnyItemIsRejected_RollsBackAllWritesAndJournalRows()
    {
        await InitializeAsync();
        var writer = Writer(allowModifyAppNotes: false);

        var existingId = Guid.NewGuid();
        var unchangedId = Guid.NewGuid();
        var seed = await writer.UpsertAsync(new NoteBulkRequest(new[]
        {
            BulkItem(existingId, "seed body", ticker: "7203-T"),
            BulkItem(unchangedId, "unchanged body", ticker: "6758-T"),
        }), "seed-client");
        Assert.True(seed.Committed);

        var appNote = await AddAppNoteAsync("app note");
        var snapshotBefore = await SnapshotTablesAsync();
        long maxSeqBefore = await MaxJournalSeqAsync();

        var createdId = Guid.NewGuid();
        var staleId = Guid.NewGuid();
        var result = await writer.UpsertAsync(new NoteBulkRequest(
            new[]
            {
                BulkItem(createdId, "would create", ticker: "9984-T"),
                BulkItem(existingId, "would update", expectedRevision: seed.Results[0].Revision),
                BulkItem(unchangedId, "unchanged body", ticker: "6758-T"),
                BulkItem(appNote.Id, "forbidden update"),
                BulkItem(staleId, "bad ticker", preValidationErrorCode: "SYMBOL_NOT_FOUND"),
            },
            Mode: NoteBulkMode.Atomic,
            DryRun: false), "bulk-client");

        Assert.False(result.Committed);
        Assert.Equal(5, result.Summary.Total);
        Assert.Equal(0, result.Summary.Created);
        Assert.Equal(0, result.Summary.Updated);
        Assert.Equal(1, result.Summary.Unchanged);
        Assert.Equal(2, result.Summary.RolledBack);
        Assert.Equal(0, result.Summary.Conflict);
        Assert.Equal(1, result.Summary.Forbidden);
        Assert.Equal(1, result.Summary.Failed);

        // Would-writes become rolledBack without reason/errorCode/post-write metadata.
        Assert.Equal(NoteBulkItemStatus.RolledBack, result.Results[0].Status);
        Assert.Null(result.Results[0].Reason);
        Assert.Null(result.Results[0].ErrorCode);
        Assert.Null(result.Results[0].Revision);
        Assert.Null(result.Results[0].UpdatedAt);
        Assert.Null(result.Results[0].ContentSha256);
        Assert.Equal(NoteBulkItemStatus.RolledBack, result.Results[1].Status);
        Assert.Null(result.Results[1].Revision);
        Assert.Null(result.Results[1].UpdatedAt);
        Assert.Null(result.Results[1].ContentSha256);

        // Unchanged preserves stored post-write metadata even when other items rolled back.
        Assert.Equal(NoteBulkItemStatus.Unchanged, result.Results[2].Status);
        Assert.Equal(seed.Results[1].Revision, result.Results[2].Revision);
        Assert.Equal(seed.Results[1].UpdatedAt, result.Results[2].UpdatedAt);
        Assert.Equal(ExpectedSha256("unchanged body"), result.Results[2].ContentSha256);

        Assert.Equal(NoteBulkItemStatus.Forbidden, result.Results[3].Status);
        Assert.Null(result.Results[3].Revision);
        Assert.Equal(NoteBulkItemStatus.Failed, result.Results[4].Status);
        Assert.Equal("SYMBOL_NOT_FOUND", result.Results[4].ErrorCode);
        Assert.Null(result.Results[4].Revision);

        Assert.Equal(snapshotBefore, await SnapshotTablesAsync());
        Assert.Equal(maxSeqBefore, await MaxJournalSeqAsync());
        Assert.Null(await _repository.GetByIdAsync(createdId));
    }

    [Fact]
    public async Task BestEffort_CommitsValidWritesDespiteRejectedItems_AndLogsOneJournalRowPerCreatedOrUpdated()
    {
        await InitializeAsync();
        var writer = Writer(allowModifyAppNotes: false);

        var updateId = Guid.NewGuid();
        var unchangedId = Guid.NewGuid();
        var staleId = Guid.NewGuid();
        var seed = await writer.UpsertAsync(new NoteBulkRequest(new[]
        {
            BulkItem(updateId, "before", ticker: "7203-T"),
            BulkItem(unchangedId, "same", ticker: "6758-T"),
            BulkItem(staleId, "stale base"),
        }), "seed-client");
        Assert.True(seed.Committed);

        var appNote = await AddAppNoteAsync("app note");
        var createId = Guid.NewGuid();
        var imgFailId = Guid.NewGuid();
        long maxSeqBefore = await MaxJournalSeqAsync();

        var result = await writer.UpsertAsync(new NoteBulkRequest(
            new[]
            {
                BulkItem(createId, "brand new #ai"),
                BulkItem(updateId, "after", ticker: "7203-T", expectedRevision: seed.Results[0].Revision),
                BulkItem(unchangedId, "same", ticker: "6758-T"),
                BulkItem(staleId, "stale edit", expectedRevision: "wrong-revision"),
                BulkItem(appNote.Id, "no permission"),
                BulkItem(imgFailId, "has [[note-image:aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa]]"),
            },
            Mode: NoteBulkMode.BestEffort,
            DryRun: false), "bulk-client");

        Assert.True(result.Committed);
        Assert.Equal(new NoteBulkSummary(6, 1, 1, 1, 0, 1, 1, 1), result.Summary);

        Assert.Equal(NoteBulkItemStatus.Created, result.Results[0].Status);
        Assert.Matches("^[0-9a-f]{64}$", result.Results[0].ContentSha256!);
        Assert.Equal(ExpectedSha256("brand new #ai"), result.Results[0].ContentSha256);
        Assert.NotNull(result.Results[0].Revision);
        Assert.NotNull(result.Results[0].UpdatedAt);

        Assert.Equal(NoteBulkItemStatus.Updated, result.Results[1].Status);
        Assert.Equal(ExpectedSha256("after"), result.Results[1].ContentSha256);
        Assert.NotNull(result.Results[1].Revision);
        Assert.NotEqual(seed.Results[0].Revision, result.Results[1].Revision);

        Assert.Equal(NoteBulkItemStatus.Unchanged, result.Results[2].Status);
        Assert.Equal(seed.Results[1].Revision, result.Results[2].Revision);

        Assert.Equal(NoteBulkItemStatus.Conflict, result.Results[3].Status);
        Assert.Equal(NoteBulkWire.Reasons.RevisionMismatch, result.Results[3].Reason);
        Assert.Null(result.Results[3].ContentSha256);

        Assert.Equal(NoteBulkItemStatus.Forbidden, result.Results[4].Status);
        Assert.Null(result.Results[4].Reason);

        Assert.Equal(NoteBulkItemStatus.Failed, result.Results[5].Status);
        Assert.Equal(NoteBulkWire.ErrorCodes.InvalidArgument, result.Results[5].ErrorCode);
        Assert.Equal(NoteBulkWire.Reasons.ImageTokenViolation, result.Results[5].Reason);
        Assert.Null(result.Results[5].ContentSha256);

        Assert.NotNull(await _repository.GetByIdAsync(createId));
        Assert.Equal("after", (await _repository.GetByIdAsync(updateId))!.Body);
        Assert.Equal("stale base", (await _repository.GetByIdAsync(staleId))!.Body);
        Assert.Equal(maxSeqBefore + 2, await MaxJournalSeqAsync());
    }

    [Fact]
    public async Task DryRun_WritesNothing_NeverEmitsRolledBack_AndOmitsPostWriteMetadata()
    {
        await InitializeAsync();
        var writer = Writer();
        var existingId = Guid.NewGuid();
        var unchangedId = Guid.NewGuid();
        var seed = await writer.UpsertAsync(new NoteBulkRequest(new[]
        {
            BulkItem(existingId, "seed"),
            BulkItem(unchangedId, "unchanged"),
        }), "seed-client");
        Assert.True(seed.Committed);

        // Checkpoint WAL so the main DB file contains all seeded state cleanly before hashing.
        using (var connection = await _connections.OpenConnectionAsync())
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await cmd.ExecuteNonQueryAsync();
        }

        string dbPath = NotesDatabaseLocation.FromDirectory(_directory).DatabasePath;
        byte[] dbBytesBefore = await File.ReadAllBytesAsync(dbPath);
        var snapshotBefore = await SnapshotTablesAsync();

        var result = await writer.UpsertAsync(new NoteBulkRequest(
            new[]
            {
                BulkItem(Guid.NewGuid(), "would create"),
                BulkItem(existingId, "would update", expectedRevision: seed.Results[0].Revision),
                BulkItem(unchangedId, "unchanged"),
                BulkItem(Guid.NewGuid(), "bad", preValidationErrorCode: "SYMBOL_NOT_FOUND"),
            },
            Mode: NoteBulkMode.Atomic,
            DryRun: true), "dry-client");

        Assert.False(result.Committed);
        Assert.True(result.DryRun);
        Assert.Equal(new NoteBulkSummary(4, 1, 1, 1, 0, 0, 0, 1), result.Summary);
        Assert.Equal(NoteBulkItemStatus.Created, result.Results[0].Status);
        Assert.Equal(NoteBulkItemStatus.Updated, result.Results[1].Status);
        Assert.Equal(NoteBulkItemStatus.Unchanged, result.Results[2].Status);
        Assert.Equal(NoteBulkItemStatus.Failed, result.Results[3].Status);
        Assert.All(result.Results, item =>
        {
            Assert.Null(item.Revision);
            Assert.Null(item.UpdatedAt);
            Assert.Null(item.ContentSha256);
        });

        SqliteConnection.ClearAllPools();
        Assert.Equal(dbBytesBefore, await File.ReadAllBytesAsync(dbPath));
        Assert.Equal(snapshotBefore, await SnapshotTablesAsync());
    }

    [Fact]
    public async Task IdempotentRepeat_ReturnsAllUnchanged_CommittedFalse_AndWritesNoJournal()
    {
        await InitializeAsync();
        var writer = Writer();
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var items = new[]
        {
            BulkItem(id1, "alpha #tag", ticker: "7203-T", catalyst: new DateTime(2026, 12, 18)),
            BulkItem(id2, "beta", timeframe: TimeFrame.D1),
        };

        var first = await writer.UpsertAsync(new NoteBulkRequest(items), "client-1");
        Assert.True(first.Committed);
        long maxSeqAfterFirst = await MaxJournalSeqAsync();

        // Repeating the exact payload (even without AllowOverwriteWithoutRevision and with an outdated revision) is unchanged.
        var repeatItems = new[]
        {
            items[0] with { ExpectedRevision = "stale-revision" },
            items[1] with { ExpectedRevision = null },
        };
        var second = await writer.UpsertAsync(new NoteBulkRequest(repeatItems, AllowOverwriteWithoutRevision: false), "client-1");

        Assert.False(second.Committed);
        Assert.Equal(new NoteBulkSummary(2, 0, 0, 2, 0, 0, 0, 0), second.Summary);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(NoteBulkItemStatus.Unchanged, second.Results[i].Status);
            Assert.Equal(first.Results[i].Revision, second.Results[i].Revision);
            Assert.Equal(first.Results[i].UpdatedAt, second.Results[i].UpdatedAt);
            Assert.Equal(first.Results[i].ContentSha256, second.Results[i].ContentSha256);
        }

        Assert.Equal(maxSeqAfterFirst, await MaxJournalSeqAsync());
    }

    [Fact]
    public async Task CommittedTruthTable_MatchesSpecificationAcrossModesAndDryRun()
    {
        await InitializeAsync();
        var writer = Writer();
        var existingId = Guid.NewGuid();
        var seed = await writer.UpsertAsync(new NoteBulkRequest(new[] { BulkItem(existingId, "seed") }), "seed");
        Assert.True(seed.Committed);

        // 1. Atomic + writes > 0 + rejected == 0 -> committed true
        Assert.True((await writer.UpsertAsync(new NoteBulkRequest(new[] { BulkItem(Guid.NewGuid(), "c1") }, NoteBulkMode.Atomic, DryRun: false), "c")).Committed);

        // 2. Atomic + all unchanged (writes == 0) -> committed false
        Assert.False((await writer.UpsertAsync(new NoteBulkRequest(new[] { BulkItem(existingId, "seed") }, NoteBulkMode.Atomic, DryRun: false), "c")).Committed);

        // 3. Atomic + writes > 0 + rejected > 0 -> committed false
        Assert.False((await writer.UpsertAsync(new NoteBulkRequest(
            new[] { BulkItem(Guid.NewGuid(), "c2"), BulkItem(Guid.NewGuid(), "bad", preValidationErrorCode: "SYMBOL_NOT_FOUND") },
            NoteBulkMode.Atomic, DryRun: false), "c")).Committed);

        // 4. BestEffort + writes > 0 + rejected > 0 -> committed true
        Assert.True((await writer.UpsertAsync(new NoteBulkRequest(
            new[] { BulkItem(Guid.NewGuid(), "c3"), BulkItem(Guid.NewGuid(), "bad", preValidationErrorCode: "SYMBOL_NOT_FOUND") },
            NoteBulkMode.BestEffort, DryRun: false), "c")).Committed);

        // 5. BestEffort + writes == 0 + rejected > 0 -> committed false
        Assert.False((await writer.UpsertAsync(new NoteBulkRequest(
            new[] { BulkItem(existingId, "seed"), BulkItem(Guid.NewGuid(), "bad", preValidationErrorCode: "SYMBOL_NOT_FOUND") },
            NoteBulkMode.BestEffort, DryRun: false), "c")).Committed);

        // 6. DryRun true even with writes > 0 -> committed false
        Assert.False((await writer.UpsertAsync(new NoteBulkRequest(new[] { BulkItem(Guid.NewGuid(), "c4") }, NoteBulkMode.BestEffort, DryRun: true), "c")).Committed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SchemaAndLockFailures_AreMappedProperly_ForLiveAndDryRun(bool dryRun)
    {
        var writer = Writer();
        var sample = new NoteBulkRequest(new[] { BulkItem(Guid.NewGuid(), "hello") }, DryRun: dryRun);

        // Absent DB -> SchemaNotReady, never creates DB file
        var absent = await writer.UpsertAsync(sample, "c");
        Assert.Equal(NoteWriteStatus.SchemaNotReady, absent.ServiceStatus);
        Assert.False(File.Exists(NotesDatabaseLocation.FromDirectory(_directory).DatabasePath));

        // Wrong schema versions (v3 and unsupported future version) -> SchemaNotReady, never migrates
        await InitializeAsync();
        await SetUserVersionAsync(3);
        var v3 = await writer.UpsertAsync(sample, "c");
        Assert.Equal(NoteWriteStatus.SchemaNotReady, v3.ServiceStatus);

        await SetUserVersionAsync(NoteSchemaInitializer.CurrentSchemaVersion + 1);
        var future = await writer.UpsertAsync(sample, "c");
        Assert.Equal(NoteWriteStatus.SchemaNotReady, future.ServiceStatus);

        // Restore current version and hold an exclusive write lock (only tested on live write lock or read lock contention)
        await SetUserVersionAsync(NoteSchemaInitializer.CurrentSchemaVersion);
        if (!dryRun)
        {
            using var lockConnection = await _connections.OpenConnectionAsync();
            using var lockTx = lockConnection.BeginTransaction(deferred: false);
            using var lockCmd = lockConnection.CreateCommand();
            lockCmd.Transaction = lockTx;
            lockCmd.CommandText = "INSERT INTO Notes (Id, Body, CreatedAt, UpdatedAt) VALUES ('lock-probe', 'x', '2026-12-07 00:00:00', '2026-12-07 00:00:00');";
            await lockCmd.ExecuteNonQueryAsync();

            var busy = await writer.UpsertAsync(sample, "c");
            Assert.Equal(NoteWriteStatus.Busy, busy.ServiceStatus);
            lockTx.Rollback();
        }
    }

    [Fact]
    public async Task UpsertAsync_WhenItemBodyExceeds65536Utf8Bytes_FailsWithInvalidArgument()
    {
        await InitializeAsync();
        var writer = Writer();
        var validId = Guid.NewGuid();
        var oversizedId = Guid.NewGuid();
        var maxBody = new string('a', NoteRepository.BodyHardLimitUtf8Bytes);
        var overLimitBody = new string('a', NoteRepository.BodyHardLimitUtf8Bytes + 1);

        var result = await writer.UpsertAsync(new NoteBulkRequest(new[]
        {
            new NoteBulkItem(validId, maxBody, null, null, null, null, ImmutableHashSet<string>.Empty, null),
            new NoteBulkItem(oversizedId, overLimitBody, null, null, null, null, ImmutableHashSet<string>.Empty, null),
        }, Mode: NoteBulkMode.BestEffort), "c");

        Assert.Equal(NoteWriteStatus.Updated, result.ServiceStatus);
        Assert.True(result.Committed);
        Assert.Equal(NoteBulkItemStatus.Created, result.Results[0].Status);
        Assert.Equal(NoteBulkItemStatus.Failed, result.Results[1].Status);
        Assert.Equal(NoteBulkWire.ErrorCodes.InvalidArgument, result.Results[1].ErrorCode);
        Assert.Null(await _repository.GetByIdAsync(oversizedId));
    }
}

[Collection("UserStrategyMetadataRepository MarketDataProvider")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class NoteBulkCacheSyncProbeTests
{
    private readonly ITestOutputHelper _output;

    public NoteBulkCacheSyncProbeTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Cf07Probe_215DistinctTickerNotes_MeasureApplierDuration()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var writer = new NoteExternalWriteService(NotesDatabaseLocation.FromDirectory(fixture.NotesDirectory), new NoteWriteSettings());
        var tickers = Enumerable.Range(1, 215).Select(i => $"CF{i:D4}").ToArray();

        for (int offset = 0; offset < tickers.Length; offset += 100)
        {
            var batch = tickers.Skip(offset).Take(100)
                .Select(t => new NoteBulkItem(Guid.NewGuid(), $"note for {t}", t, null, null, null, ImmutableHashSet<string>.Empty, null))
                .ToArray();
            var write = await writer.UpsertAsync(new NoteBulkRequest(batch), "cf07-probe");
            Assert.True(write.Committed);
        }

        var applier = new ExternalNoteChangeApplier(fixture.Connections, fixture.Synchronizer);
        var total = Stopwatch.StartNew();

        var sw1 = Stopwatch.StartNew();
        long pass1Applied = await applier.ApplyPendingAsync();
        sw1.Stop();

        var swFlush = Stopwatch.StartNew();
        for (int i = 0; i < tickers.Length; i++)
        {
            Assert.True(await fixture.WaitForStoredNotesAsync(tickers[i], $"note for {tickers[i]}"), $"Timed out waiting for ticker {tickers[i]}");
        }

        swFlush.Stop();

        var sw2 = Stopwatch.StartNew();
        long pass2Verified = await applier.ApplyPendingAsync();
        sw2.Stop();

        total.Stop();

        _output.WriteLine($"[CF-07] 215 distinct tickers: Pass1={sw1.ElapsedMilliseconds}ms (rows={pass1Applied}), DiskWait={swFlush.ElapsedMilliseconds}ms, Pass2={sw2.ElapsedMilliseconds}ms (rows={pass2Verified}), Total={total.ElapsedMilliseconds}ms");
        Assert.Equal(215L, pass1Applied);
        Assert.Equal(215L, pass2Verified);
        Assert.Equal(0L, await applier.ApplyPendingAsync());
    }
}
