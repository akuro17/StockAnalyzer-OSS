using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Notes;

/// <summary>The journal rows written by <see cref="NoteExternalWriteService"/> and applied to a real metadata store.</summary>
[Collection("UserStrategyMetadataRepository MarketDataProvider")]
public class ExternalNoteChangeApplierTests
{
    private static readonly TimeSpan FailureCeiling = TimeSpan.FromSeconds(20);
    private static readonly IReadOnlySet<string> NoClear = ImmutableHashSet<string>.Empty;

    private static NoteExternalWriteService Writer(NotesCacheFixture fixture)
        => new(NotesDatabaseLocation.FromDirectory(fixture.NotesDirectory), new NoteWriteSettings());

    private static ExternalNoteChangeApplier Applier(NotesCacheFixture fixture, int maxAttempts = ExternalNoteChangeApplier.DefaultMaxApplyAttempts,
        CapturingLogger<ExternalNoteChangeApplier>? logger = null)
        => new(fixture.Connections, fixture.Synchronizer, logger, maxAttempts);

    private static async Task<Note> CreateAsync(NotesCacheFixture fixture, string body, string? ticker)
    {
        var result = await Writer(fixture).CreateAsync(new NoteCreateRequest(null, body, ticker, null, null, null), "test-client");
        Assert.Equal(NoteWriteStatus.Created, result.Status);
        return result.Note!;
    }

    private static async Task<List<bool>> AppliedFlagsAsync(NotesCacheFixture fixture)
    {
        using var connection = await fixture.Connections.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT IsApplied FROM NoteExternalChanges ORDER BY Seq;";
        using var reader = await command.ExecuteReaderAsync();
        var flags = new List<bool>();
        while (await reader.ReadAsync())
        {
            flags.Add(reader.GetInt64(0) != 0);
        }

        return flags;
    }

    /// <summary>Counts the cache writes of the given ticker: every write raises StrategyChanged once.</summary>
    private sealed class WriteCounter : IDisposable
    {
        private readonly Action<string> _handler;
        private int _count;

        public WriteCounter(string ticker)
        {
            _handler = changed =>
            {
                if (string.Equals(changed, ticker, StringComparison.OrdinalIgnoreCase)) Interlocked.Increment(ref _count);
            };
            UserStrategyMetadataRepository.Instance.StrategyChanged += _handler;
        }

        public int Count => Volatile.Read(ref _count);

        public void Dispose() => UserStrategyMetadataRepository.Instance.StrategyChanged -= _handler;
    }

    // C-5
    [Fact]
    public async Task ARowIsMarkedOnlyAfterTheDiskValueWasVerified_AndAMovedNoteUpdatesBothTickers()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var oldTicker = NotesCacheFixture.UniqueTicker();
        var newTicker = NotesCacheFixture.UniqueTicker();
        var applier = Applier(fixture);
        var note = await CreateAsync(fixture, "first text #a", oldTicker);
        await CreateAsync(fixture, "no ticker", null);

        Assert.True(await applier.ApplyPendingAsync() > 0);
        Assert.Equal(new[] { false, true }, await AppliedFlagsAsync(fixture)); // written, not yet verified; nothing to do without a ticker
        Assert.True(await fixture.WaitForStoredNotesAsync(oldTicker, "first text"));
        await applier.ApplyPendingAsync();
        Assert.Equal(new[] { true, true }, await AppliedFlagsAsync(fixture));
        Assert.Equal(0, await applier.ApplyPendingAsync());

        var moved = await Writer(fixture).UpdateAsync(new NoteUpdateRequest(note.Id, NoteRevision.Of(note), null, newTicker, null, null, null, NoClear), "test-client");
        Assert.Equal(NoteWriteStatus.Updated, moved.Status);
        await applier.ApplyPendingAsync();
        Assert.True(await fixture.WaitForStoredNotesAsync(oldTicker, null));
        Assert.True(await fixture.WaitForStoredNotesAsync(newTicker, "first text"));
        await applier.ApplyPendingAsync();

        Assert.All(await AppliedFlagsAsync(fixture), Assert.True);
    }

    // C-5b: a save that fails once. With a cap of 3 the last pass can still verify the retried write.
    [Fact]
    public async Task AFailedSave_LeavesTheRowPending_AndALaterPassCompletesIt()
    {
        using var failed = new ManualResetEventSlim();
        var providerLogger = new Mock<ILogger<ParquetMarketDataProvider>>();
        providerLogger.Setup(logger => logger.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(() => failed.Set());
        using var fixture = await NotesCacheFixture.CreateAsync(providerLogger: providerLogger.Object);
        var ticker = NotesCacheFixture.UniqueTicker();
        var blocker = fixture.MetadataFilePath(ticker);
        Directory.CreateDirectory(blocker); // the written temporary file (unique name) cannot be moved onto a directory
        await CreateAsync(fixture, "text", ticker);
        var applier = Applier(fixture, maxAttempts: 3);

        await applier.ApplyPendingAsync();
        Assert.True(failed.Wait(FailureCeiling), "the save was expected to fail");
        Assert.False(File.Exists(fixture.MetadataFilePath(ticker)));
        Assert.Equal(new[] { false }, await AppliedFlagsAsync(fixture));

        Directory.Delete(blocker, recursive: true);
        await applier.ApplyPendingAsync();
        Assert.True(await fixture.WaitForStoredNotesAsync(ticker, "text"));
        await applier.ApplyPendingAsync();

        Assert.Equal(new[] { true }, await AppliedFlagsAsync(fixture));
    }

    // C-5b: a stored file that cannot be read once.
    [Fact]
    public async Task AFailedLoad_LeavesTheRowPending_AndALaterPassCompletesIt()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var ticker = NotesCacheFixture.UniqueTicker();
        File.WriteAllText(fixture.MetadataFilePath(ticker), "not a parquet file");
        await CreateAsync(fixture, "text", ticker);
        var applier = Applier(fixture, maxAttempts: 3);

        await applier.ApplyPendingAsync();
        Assert.Equal(new[] { false }, await AppliedFlagsAsync(fixture));
        Assert.Equal("not a parquet file", File.ReadAllText(fixture.MetadataFilePath(ticker)));

        File.Delete(fixture.MetadataFilePath(ticker));
        await applier.ApplyPendingAsync();
        Assert.True(await fixture.WaitForStoredNotesAsync(ticker, "text"));
        await applier.ApplyPendingAsync();

        Assert.Equal(new[] { true }, await AppliedFlagsAsync(fixture));
    }

    // C-5b: the cap.
    [Fact]
    public async Task AtTheCap_OneWarningNamesTheRowAndTicker_AndOnlyANewInstanceTriesAgain()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var ticker = NotesCacheFixture.UniqueTicker();
        File.WriteAllText(fixture.MetadataFilePath(ticker), "not a parquet file");
        await CreateAsync(fixture, "text", ticker);
        var logger = new CapturingLogger<ExternalNoteChangeApplier>();
        var applier = Applier(fixture, maxAttempts: ExternalNoteChangeApplier.MinApplyAttempts, logger: logger);

        long seq = await applier.ApplyPendingAsync();
        for (int pass = 0; pass < 3; pass++)
        {
            await applier.ApplyPendingAsync();
        }

        var warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains($"change {seq} ", warning.Message);
        Assert.Contains(ticker, warning.Message);
        Assert.Contains($"after {ExternalNoteChangeApplier.MinApplyAttempts} attempts", warning.Message);
        Assert.Equal(new[] { false }, await AppliedFlagsAsync(fixture));

        // The file is repaired while this instance has given up: it is not looked at again here, but a new start applies it.
        File.Delete(fixture.MetadataFilePath(ticker));
        using var writes = new WriteCounter(ticker);
        await applier.ApplyPendingAsync();
        Assert.Equal(0, writes.Count);

        var restarted = Applier(fixture);
        await restarted.ApplyPendingAsync();
        Assert.True(await fixture.WaitForStoredNotesAsync(ticker, "text"));
        await restarted.ApplyPendingAsync();
        Assert.Equal(new[] { true }, await AppliedFlagsAsync(fixture));
    }

    [Fact]
    public async Task WithoutAProvider_NothingIsJudgedOrCounted()
    {
        using var fixture = await NotesCacheFixture.CreateAsync(activate: false);
        var previous = UserStrategyMetadataRepository.MarketDataProvider;
        UserStrategyMetadataRepository.MarketDataProvider = null;
        try
        {
            var ticker = NotesCacheFixture.UniqueTicker();
            await CreateAsync(fixture, "text", ticker);
            var applier = Applier(fixture, maxAttempts: ExternalNoteChangeApplier.MinApplyAttempts);

            for (int pass = 0; pass < 5; pass++)
            {
                Assert.True(await applier.ApplyPendingAsync() > 0);
            }

            fixture.Activate();
            await applier.ApplyPendingAsync();
            Assert.True(await fixture.WaitForStoredNotesAsync(ticker, "text"));
            await applier.ApplyPendingAsync();
            Assert.Equal(new[] { true }, await AppliedFlagsAsync(fixture));
        }
        finally
        {
            UserStrategyMetadataRepository.MarketDataProvider = previous;
        }
    }

    // C-13
    [Theory]
    [InlineData("CON")]
    [InlineData("NC?X")]
    public async Task ATickerThatCannotHoldACache_IsDoneAtOnce_WithoutAWarning(string ticker)
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        await CreateAsync(fixture, "text", ticker);
        var logger = new CapturingLogger<ExternalNoteChangeApplier>();

        await Applier(fixture, logger: logger).ApplyPendingAsync();

        Assert.Equal(new[] { true }, await AppliedFlagsAsync(fixture));
        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Warning);
        Assert.Empty(Directory.EnumerateFiles(fixture.MetadataDirectory));
    }

    // C-14 and C-15: several rows and two spellings of one ticker cause one write per pass, with the latest note of either spelling.
    [Fact]
    public async Task SpellingsOfOneTicker_AreWrittenOncePerPass_FromTheLatestNoteOfEither()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var stem = NotesCacheFixture.UniqueTicker();
        var dotted = stem + ".T";
        var canonical = stem + "-T";
        await CreateAsync(fixture, "older", canonical);
        await CreateAsync(fixture, "second", canonical);
        await Task.Delay(20); // CreatedAt decides which note is the latest
        await CreateAsync(fixture, "newest", dotted);
        var applier = Applier(fixture);
        using var writes = new WriteCounter(canonical);

        await applier.ApplyPendingAsync();
        Assert.Equal(1, writes.Count);
        Assert.True(await fixture.WaitForStoredNotesAsync(canonical, "newest"));
        await applier.ApplyPendingAsync();

        Assert.Equal(1, writes.Count);
        Assert.Equal(new[] { true, true, true }, await AppliedFlagsAsync(fixture));
    }

    // L-5: a row applied after its note was deleted for good keeps only what retires the id.
    [Fact]
    public async Task RowsOfAPermanentlyDeletedNote_ShrinkToTheCreateRecordWhenApplied()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var ticker = NotesCacheFixture.UniqueTicker();
        var created = await CreateAsync(fixture, "mine", ticker);
        await Writer(fixture).SoftDeleteAsync(created.Id, NoteRevision.Of(created), "test-client");
        await fixture.Notes.PermanentlyDeleteAsync(created.Id);

        // A note of the application that was changed from outside has no create record, so nothing of it remains.
        var app = await fixture.AddNoteAsync("typed", ticker);
        var allowed = new NoteExternalWriteService(NotesDatabaseLocation.FromDirectory(fixture.NotesDirectory), new NoteWriteSettings(true));
        var stored = (await fixture.Notes.GetByIdAsync(app.Id))!;
        var updated = await allowed.UpdateAsync(new NoteUpdateRequest(app.Id, NoteRevision.Of(stored), "changed", null, null, null, null, NoClear), "test-client");
        await allowed.SoftDeleteAsync(app.Id, NoteRevision.Of(updated.Note!), "test-client");
        await fixture.Notes.PermanentlyDeleteAsync(app.Id);

        await Applier(fixture).ApplyPendingAsync();

        using var connection = await fixture.Connections.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT NoteId || '|' || Operation || '|' || IFNULL(ClientName, '-') || IFNULL(TickerBefore, '-') || IFNULL(TickerAfter, '-') || '|' || IsApplied FROM NoteExternalChanges;";
        using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        Assert.Equal(new[] { $"{created.Id}|create|---|1" }, rows);
    }

    // L-3: the monitor runs a pass every few seconds, so a pass with nothing to check must not read the Notes.
    [Fact]
    public async Task APassWithNoTickerToCheck_ReadsNoNotes()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        await fixture.AddNoteAsync("typed", NotesCacheFixture.UniqueTicker());
        var applier = Applier(fixture);

        Assert.Equal(0, await applier.ApplyPendingAsync());
        await CreateAsync(fixture, "no ticker", null);
        await CreateAsync(fixture, "no cache possible", "CON");
        Assert.True(await applier.ApplyPendingAsync() > 0);

        Assert.Equal(new[] { true, true }, await AppliedFlagsAsync(fixture));
        Assert.Equal(0, fixture.Synchronizer.ActiveNoteReads);
    }

    // L-3: one read for all checks of a pass, and one more for each ticker that is written.
    [Fact]
    public async Task APassReadsTheNotesOnceForItsChecks_AndOnceMoreForEachWrite()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var tickers = Enumerable.Range(0, 3).Select(_ => NotesCacheFixture.UniqueTicker()).ToArray();
        foreach (var ticker in tickers)
        {
            await CreateAsync(fixture, "text", ticker);
        }

        var applier = Applier(fixture);
        await applier.ApplyPendingAsync();
        Assert.Equal(1 + tickers.Length, fixture.Synchronizer.ActiveNoteReads);

        foreach (var ticker in tickers)
        {
            Assert.True(await fixture.WaitForStoredNotesAsync(ticker, "text"));
        }

        await applier.ApplyPendingAsync();
        Assert.Equal(2 + tickers.Length, fixture.Synchronizer.ActiveNoteReads);
        Assert.Equal(new[] { true, true, true }, await AppliedFlagsAsync(fixture));
    }

    // L-3: an edit in the application leaves no journal row, so a write must not come from the copy the checks of the pass use.
    [Fact]
    public async Task ANoteEditedDuringAPass_IsWrittenWithItsNewText()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var first = NotesCacheFixture.UniqueTicker();
        var second = NotesCacheFixture.UniqueTicker();
        await CreateAsync(fixture, "first", first);
        var edited = await CreateAsync(fixture, "before the edit", second);

        // Runs while the pass writes the first ticker: after the copy was read, before the second ticker is handled.
        var edits = 0;
        Action<string> editSecond = changed =>
        {
            if (changed == first && Interlocked.Exchange(ref edits, 1) == 0)
            {
                fixture.Notes.UpdateAsync(edited with { Body = "after the edit" }).GetAwaiter().GetResult();
            }
        };
        UserStrategyMetadataRepository.Instance.StrategyChanged += editSecond;
        try
        {
            await Applier(fixture).ApplyPendingAsync();
        }
        finally
        {
            UserStrategyMetadataRepository.Instance.StrategyChanged -= editSecond;
        }

        Assert.Equal(1, edits);
        Assert.True(await fixture.WaitForStoredNotesAsync(second, "after the edit"));
    }

    // C-16
    [Fact]
    public async Task TheCapMustAllowAWriteAndItsVerification()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        Assert.Throws<ArgumentOutOfRangeException>(() => Applier(fixture, maxAttempts: 1));
        var ticker = NotesCacheFixture.UniqueTicker();
        await CreateAsync(fixture, "text", ticker);
        var applier = Applier(fixture, maxAttempts: 2);

        await applier.ApplyPendingAsync();
        Assert.True(await fixture.WaitForStoredNotesAsync(ticker, "text"));
        await applier.ApplyPendingAsync();

        Assert.Equal(new[] { true }, await AppliedFlagsAsync(fixture));
    }

    [Fact]
    public async Task MarkAppliedAsync_ClearsRowBeforeJson_WhenRowIsApplied()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var ticker = NotesCacheFixture.UniqueTicker();
        var note = await CreateAsync(fixture, "initial", ticker);
        var applier = Applier(fixture);
        await applier.ApplyPendingAsync();
        Assert.True(await fixture.WaitForStoredNotesAsync(ticker, "initial"));
        await applier.ApplyPendingAsync();

        var updated = await Writer(fixture).UpdateAsync(
            new NoteUpdateRequest(note.Id, NoteRevision.Of(note), "updated", null, null, null, null, NoClear),
            "test-client");
        Assert.Equal(NoteWriteStatus.Updated, updated.Status);

        await applier.ApplyPendingAsync();
        Assert.True(await fixture.WaitForStoredNotesAsync(ticker, "updated"));
        await applier.ApplyPendingAsync();

        using var connection = await fixture.Connections.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM NoteExternalChanges WHERE IsApplied = 1 AND RowBeforeJson IS NOT NULL;";
        Assert.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task PurgeExpiredAppliedRowsAsync_DeletesOnlyNonCreateRowsOlderThan30Days_AcrossDstBoundary()
    {
        using var fixture = await NotesCacheFixture.CreateAsync();
        var applier = Applier(fixture);

        var cutoffUtc = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
        var expiredUtc = new DateTime(2026, 3, 8, 1, 30, 0, DateTimeKind.Utc); // US DST spring-forward day
        var freshUtc = new DateTime(2026, 4, 2, 12, 0, 0, DateTimeKind.Utc);

        using (var connection = await fixture.Connections.OpenConnectionAsync())
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO NoteExternalChanges (NoteId, Operation, ChangedAt, IsApplied) VALUES
                    ($idCreate, 'create', $expired, 1),
                    ($idUpdateOld, 'update', $expired, 1),
                    ($idDeleteOld, 'delete', $expired, 1),
                    ($idUpdateFresh, 'update', $fresh, 1),
                    ($idUpdatePending, 'update', $expired, 0);
                """;
            cmd.Parameters.AddWithValue("$idCreate", Guid.NewGuid().ToString());
            cmd.Parameters.AddWithValue("$idUpdateOld", Guid.NewGuid().ToString());
            cmd.Parameters.AddWithValue("$idDeleteOld", Guid.NewGuid().ToString());
            cmd.Parameters.AddWithValue("$idUpdateFresh", Guid.NewGuid().ToString());
            cmd.Parameters.AddWithValue("$idUpdatePending", Guid.NewGuid().ToString());
            cmd.Parameters.AddWithValue("$expired", NoteRepository.SerializeDateTime(expiredUtc));
            cmd.Parameters.AddWithValue("$fresh", NoteRepository.SerializeDateTime(freshUtc));
            await cmd.ExecuteNonQueryAsync();
        }

        var deleted = await applier.PurgeExpiredAppliedRowsAsync(cutoffUtc);
        Assert.Equal(2, deleted);

        using (var connection = await fixture.Connections.OpenConnectionAsync())
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT Operation, IsApplied FROM NoteExternalChanges ORDER BY Seq;";
            using var reader = await cmd.ExecuteReaderAsync();
            var remaining = new List<string>();
            while (await reader.ReadAsync())
            {
                remaining.Add($"{reader.GetString(0)}:{reader.GetInt64(1)}");
            }

            Assert.Equal(new[] { "create:1", "update:1", "update:0" }, remaining);
        }
    }
}
