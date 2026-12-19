using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Notes;

[Collection("UserStrategyMetadataRepository MarketDataProvider")]
public class TickerMetadataNotesCacheSynchronizerTests
{
    private static string CreateIsolatedTempDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "sa_notes_cachesync_test_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);
        return tempDir;
    }

    // UserStrategyMetadataRepository.Instance is a process-wide singleton with an in-memory cache
    // that outlives any single test, so every test uses a fresh random ticker to avoid cross-test
    // pollution rather than resetting shared state.
    private static string UniqueTicker() => $"NOTE_TEST_{Guid.NewGuid():N}";

    [Fact]
    public async Task NDB03_CacheOrdering_TiePermutationsMatchBinarySqliteOracle()
    {
        foreach (bool reverse in new[] { false, true })
        {
            string root = CreateIsolatedTempDirectory();
            try
            {
                var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: root, pooling: false);
                await new NoteSchemaInitializer(manager).InitializeAsync();
                var repository = new NoteRepository(manager);
                var metadata = new UserStrategyMetadataRepository();
                var synchronizer = new TickerMetadataNotesCacheSynchronizer(repository, metadata);
                string stem = UniqueTicker();
                var time = new DateTime(2026, 8, 19, 12, 0, 0, DateTimeKind.Utc);
                var first = new Note(Guid.Parse("00000000-0000-0000-0000-000000000001"), "lower id", time, time) { RelatedTicker = stem + ".T" };
                var second = new Note(Guid.Parse("00000000-0000-0000-0000-000000000002"), "higher id", time, time) { RelatedTicker = stem + "-T" };
                await repository.CreateAsync(reverse ? second : first);
                await repository.CreateAsync(reverse ? first : second);
                var older = new Note(Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), "older despite larger id", time.AddTicks(-1), time) { RelatedTicker = stem + "-T" };
                await repository.CreateAsync(older);
                var deleted = new Note(Guid.Parse("00000000-0000-0000-0000-000000000003"), "newer but deleted", time.AddTicks(1), time) { RelatedTicker = stem + ".T" };
                await repository.CreateAsync(deleted);
                await repository.SoftDeleteAsync(deleted.Id);

                var expected = await Ndb03SqlWinnerAsync(manager, stem + "-T");
                Assert.Equal((second.Id, "higher id"), expected);
                await synchronizer.RecalculateNotesCacheAsync(stem + "-T");
                Assert.Equal(expected.Body, metadata.GetStrategy(stem + "-T")?.Notes);
            }
            finally { Directory.Delete(root, recursive: true); }
        }
    }

    [Theory]
    [InlineData("local")]
    [InlineData("unspecified")]
    [InlineData("min")]
    [InlineData("max")]
    public async Task NDB03_CacheOrdering_DateTimeKindsAndBoundariesMatchStoredTicks(string input)
    {
        string root = CreateIsolatedTempDirectory();
        try
        {
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: root, pooling: false);
            await new NoteSchemaInitializer(manager).InitializeAsync();
            var repository = new NoteRepository(manager);
            var metadata = new UserStrategyMetadataRepository();
            var synchronizer = new TickerMetadataNotesCacheSynchronizer(repository, metadata);
            string ticker = UniqueTicker();
            var utc = input switch
            {
                "min" => DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
                "max" => DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc),
                _ => new DateTime(2026, 8, 19, 12, 0, 0, DateTimeKind.Utc),
            };
            var other = input switch
            {
                "local" => utc.ToLocalTime(),
                "unspecified" => DateTime.SpecifyKind(utc.ToLocalTime(), DateTimeKind.Unspecified),
                _ => DateTime.SpecifyKind(utc, DateTimeKind.Unspecified),
            };
            var first = new Note(Guid.Parse("1999999a-0000-0000-0000-000000000001"), "UTC", utc, utc) { RelatedTicker = ticker };
            var second = new Note(Guid.Parse("1999999a-0000-0000-0000-00000000000a"), "other kind", other, other) { RelatedTicker = ticker };
            await repository.CreateAsync(first);
            await repository.CreateAsync(second);
            var expected = await Ndb03SqlWinnerAsync(manager, ticker);
            if (input is "local" or "unspecified") Assert.Equal(second.Id, expected.Id);
            await synchronizer.RecalculateNotesCacheAsync(ticker);
            Assert.Equal(expected.Body, metadata.GetStrategy(ticker)?.Notes);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    internal static async Task<(Guid Id, string Body)> Ndb03SqlWinnerAsync(NoteDatabaseConnectionManager manager, string ticker)
    {
        using var connection = await manager.OpenConnectionAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT coll FROM pragma_index_xinfo('IX_Notes_CanonicalTicker_Newest') WHERE name = 'Id' AND key = 1;";
        Assert.Equal("BINARY", await command.ExecuteScalarAsync());
        command.Parameters.AddWithValue("$key", TickerSymbol.Canonicalize(ticker));
        const string selection = "SELECT Id, Body, hex(CAST(Id AS BLOB)) FROM Notes WHERE IsDeleted = 0 AND CanonicalTicker = $key ORDER BY CreatedAtUtcTicks DESC, ";
        command.CommandText = selection + "Id DESC LIMIT 1;";
        (Guid Id, string Body) expected;
        using (var rows = await command.ExecuteReaderAsync())
        {
            Assert.True(await rows.ReadAsync());
            expected = (Guid.Parse(rows.GetString(0)), rows.GetString(1));
            Assert.Equal(expected.Id.ToString("D"), rows.GetString(0));
            Assert.Equal(Convert.ToHexString(Encoding.ASCII.GetBytes(expected.Id.ToString("D"))), rows.GetString(2));
        }
        command.CommandText = selection + "Id COLLATE BINARY DESC LIMIT 1;";
        Assert.Equal(expected.Id.ToString("D"), await command.ExecuteScalarAsync());
        return expected;
    }

    private static async Task<(NoteRepository NoteRepository, TickerMetadataNotesCacheSynchronizer Synchronizer)> CreateAsync(string tempDir)
    {
        var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
        var schemaInitializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance);
        await schemaInitializer.InitializeAsync();

        var noteRepository = new NoteRepository(connectionManager, NullLogger<NoteRepository>.Instance);
        var synchronizer = new TickerMetadataNotesCacheSynchronizer(
            noteRepository,
            UserStrategyMetadataRepository.Instance,
            NullLogger<TickerMetadataNotesCacheSynchronizer>.Instance);

        return (noteRepository, synchronizer);
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_AfterCreate_WritesPreview()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var ticker = UniqueTicker();

            var note = new Note(Guid.NewGuid(), "中国市場について考察している。 #EV #中国", DateTime.Now, DateTime.Now)
            {
                RelatedTicker = ticker,
            };
            await noteRepository.CreateAsync(note);

            await synchronizer.RecalculateNotesCacheAsync(ticker);

            var strategy = UserStrategyMetadataRepository.Instance.GetStrategy(ticker);
            Assert.NotNull(strategy);
            Assert.Equal("中国市場について考察している。", strategy!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_UsesNewestByCreatedAt_NotByUpdatedAt()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var ticker = UniqueTicker();

            var older = new Note(Guid.NewGuid(), "older note body", new DateTime(2026, 8, 1), new DateTime(2026, 8, 1)) { RelatedTicker = ticker };
            var newer = new Note(Guid.NewGuid(), "newer note body", new DateTime(2026, 8, 10), new DateTime(2026, 8, 10)) { RelatedTicker = ticker };
            await noteRepository.CreateAsync(older);
            await noteRepository.CreateAsync(newer);

            // Editing the older Note advances its UpdatedAt past the newer Note's CreatedAt; the
            // cache must still key off CreatedAt and keep pointing at the newer Note (spec 4.4).
            await noteRepository.UpdateAsync(older with { Body = "older note body, lightly edited" });

            await synchronizer.RecalculateNotesCacheAsync(ticker);

            Assert.Equal("newer note body", UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_AfterBodyEdit_UpdatesPreview()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var ticker = UniqueTicker();
            var note = new Note(Guid.NewGuid(), "original body", DateTime.Now, DateTime.Now) { RelatedTicker = ticker };
            await noteRepository.CreateAsync(note);
            await synchronizer.RecalculateNotesCacheAsync(ticker);
            Assert.Equal("original body", UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);

            await noteRepository.UpdateAsync(note with { Body = "corrected body" });
            await synchronizer.RecalculateNotesCacheAsync(ticker);

            Assert.Equal("corrected body", UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_AfterTickerChange_UpdatesBothOldAndNewTicker()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var oldTicker = UniqueTicker();
            var newTicker = UniqueTicker();

            var note = new Note(Guid.NewGuid(), "moving between tickers", DateTime.Now, DateTime.Now) { RelatedTicker = oldTicker };
            await noteRepository.CreateAsync(note);
            await synchronizer.RecalculateNotesCacheAsync(oldTicker);
            Assert.Equal("moving between tickers", UserStrategyMetadataRepository.Instance.GetStrategy(oldTicker)!.Notes);

            await noteRepository.UpdateAsync(note with { RelatedTicker = newTicker });
            // Spec 4.4: a RelatedTicker change recalculates both the old and the new ticker.
            await synchronizer.RecalculateNotesCacheAsync(oldTicker);
            await synchronizer.RecalculateNotesCacheAsync(newTicker);

            Assert.Null(UserStrategyMetadataRepository.Instance.GetStrategy(oldTicker)!.Notes);
            Assert.Equal("moving between tickers", UserStrategyMetadataRepository.Instance.GetStrategy(newTicker)!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_AfterSoftDelete_FallsBackOrClears()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var ticker = UniqueTicker();

            var older = new Note(Guid.NewGuid(), "Note A", new DateTime(2026, 8, 1), new DateTime(2026, 8, 1)) { RelatedTicker = ticker };
            var newer = new Note(Guid.NewGuid(), "Note B", new DateTime(2026, 8, 10), new DateTime(2026, 8, 10)) { RelatedTicker = ticker };
            await noteRepository.CreateAsync(older);
            await noteRepository.CreateAsync(newer);
            await synchronizer.RecalculateNotesCacheAsync(ticker);
            Assert.Equal("Note B", UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);

            await noteRepository.SoftDeleteAsync(newer.Id);
            await synchronizer.RecalculateNotesCacheAsync(ticker);
            Assert.Equal("Note A", UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);

            await noteRepository.SoftDeleteAsync(older.Id);
            await synchronizer.RecalculateNotesCacheAsync(ticker);
            Assert.Null(UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_AfterRestore_ShowsPreviewAgain()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var ticker = UniqueTicker();
            var note = new Note(Guid.NewGuid(), "restorable note", DateTime.Now, DateTime.Now) { RelatedTicker = ticker };
            await noteRepository.CreateAsync(note);
            await synchronizer.RecalculateNotesCacheAsync(ticker);

            await noteRepository.SoftDeleteAsync(note.Id);
            await synchronizer.RecalculateNotesCacheAsync(ticker);
            Assert.Null(UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);

            await noteRepository.RestoreAsync(note.Id);
            await synchronizer.RecalculateNotesCacheAsync(ticker);

            Assert.Equal("restorable note", UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_PreservesOtherStrategyFields()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (_, synchronizer) = await CreateAsync(tempDir);
            var ticker = UniqueTicker();
            UserStrategyMetadataRepository.Instance.SaveStrategy(ticker, 100m, 120m, 90m, null);

            // No Notes exist for this ticker, so the cache should clear to null while leaving
            // the unrelated strategy fields (Long/ExitLong/StopLossLong) untouched.
            await synchronizer.RecalculateNotesCacheAsync(ticker);

            var strategy = UserStrategyMetadataRepository.Instance.GetStrategy(ticker);
            Assert.NotNull(strategy);
            Assert.Null(strategy!.Notes);
            Assert.Equal(100m, strategy.Long);
            Assert.Equal(120m, strategy.ExitLong);
            Assert.Equal(90m, strategy.StopLossLong);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_StoresFullHashtagFreeTrimmedBody_NotTruncated()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var ticker = UniqueTicker();
            var longBody = new string('\u3042', 250) + " #EV #\u4e2d\u56fd";
            var note = new Note(Guid.NewGuid(), longBody, DateTime.Now, DateTime.Now) { RelatedTicker = ticker };
            await noteRepository.CreateAsync(note);

            await synchronizer.RecalculateNotesCacheAsync(ticker);

            // The Read-more boundary is applied at display time (Tickers grid), so the cache keeps the whole body.
            var cached = UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes;
            Assert.Equal(new string('\u3042', 250), cached);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_WhenBodyIsOnlyHashtags_WritesNull()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var ticker = UniqueTicker();
            await noteRepository.CreateAsync(new Note(Guid.NewGuid(), "#EV #\u4e2d\u56fd", DateTime.Now, DateTime.Now) { RelatedTicker = ticker });

            await synchronizer.RecalculateNotesCacheAsync(ticker);

            Assert.Null(UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateAllNotesCachesAsync_RewritesOnlyTickersWhoseCacheDiffers()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var stale = UniqueTicker();
            var current = UniqueTicker();
            var fullBody = new string('x', 300);
            await noteRepository.CreateAsync(new Note(Guid.NewGuid(), fullBody, DateTime.Now, DateTime.Now) { RelatedTicker = stale });
            await noteRepository.CreateAsync(new Note(Guid.NewGuid(), "already current", DateTime.Now, DateTime.Now) { RelatedTicker = current });
            // Legacy format: a truncated preview stored for 'stale'; 'current' already holds its full text.
            UserStrategyMetadataRepository.Instance.SaveStrategy(stale, null, null, null, null, null, null, new string('x', 150));
            UserStrategyMetadataRepository.Instance.SaveStrategy(current, null, null, null, null, null, null, "already current");
            var changedTickers = new System.Collections.Generic.List<string>();
            void OnChanged(string t) { if (t == stale || t == current) changedTickers.Add(t); }
            UserStrategyMetadataRepository.Instance.StrategyChanged += OnChanged;
            try
            {
                var result = await synchronizer.RecalculateAllNotesCachesAsync();

                Assert.Equal(1, result.Rewritten);
                Assert.Equal(0, result.Failed);
                Assert.Equal(fullBody, UserStrategyMetadataRepository.Instance.GetStrategy(stale)!.Notes);
                Assert.Equal("already current", UserStrategyMetadataRepository.Instance.GetStrategy(current)!.Notes);
                Assert.Contains(stale, changedTickers);
                Assert.DoesNotContain(current, changedTickers);
            }
            finally
            {
                UserStrategyMetadataRepository.Instance.StrategyChanged -= OnChanged;
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateAllNotesCachesAsync_PicksLatestCreatedAtPerTicker_CaseInsensitive()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            var ticker = UniqueTicker();
            await noteRepository.CreateAsync(new Note(Guid.NewGuid(), "older", new DateTime(2026, 8, 1), new DateTime(2026, 8, 1)) { RelatedTicker = ticker.ToLowerInvariant() });
            await noteRepository.CreateAsync(new Note(Guid.NewGuid(), "newer", new DateTime(2026, 8, 10), new DateTime(2026, 8, 10)) { RelatedTicker = ticker });

            await synchronizer.RecalculateAllNotesCachesAsync();

            Assert.Equal("newer", UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateAllNotesCachesAsync_WithNoActiveNotes_WritesNothing()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (_, synchronizer) = await CreateAsync(tempDir);

            var result = await synchronizer.RecalculateAllNotesCachesAsync();

            Assert.Equal(new NotesCacheBackfillResult(Total: 0, Rewritten: 0, Failed: 0), result);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateAllNotesCachesAsync_WhenCancelled_Throws()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (noteRepository, synchronizer) = await CreateAsync(tempDir);
            await noteRepository.CreateAsync(new Note(Guid.NewGuid(), "body", DateTime.Now, DateTime.Now) { RelatedTicker = UniqueTicker() });
            using var cts = new System.Threading.CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => synchronizer.RecalculateAllNotesCachesAsync(cts.Token));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_WithBlankTicker_IsNoOp()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var (_, synchronizer) = await CreateAsync(tempDir);

            // Should not throw for an empty/whitespace ticker; simply does nothing.
            await synchronizer.RecalculateNotesCacheAsync(string.Empty);
            await synchronizer.RecalculateNotesCacheAsync("   ");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task RecalculateNotesCacheAsync_WithNoteQueryService_UsesLightweightProjectionAndTruncatesAt10000Utf16()
    {
        var tempDir = CreateIsolatedTempDirectory();
        try
        {
            var connectionManager = new NoteDatabaseConnectionManager(NullLogger<NoteDatabaseConnectionManager>.Instance, tempDir);
            await new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance).InitializeAsync();
            var noteRepository = new NoteRepository(connectionManager, NullLogger<NoteRepository>.Instance);
            var queryService = new NoteQueryService(
                new TestNoteReadConnectionFactory(connectionManager),
                schemaState: null,
                NullLogger<NoteQueryService>.Instance);
            var synchronizer = new TickerMetadataNotesCacheSynchronizer(
                noteRepository,
                UserStrategyMetadataRepository.Instance,
                NullLogger<TickerMetadataNotesCacheSynchronizer>.Instance,
                queryService);

            var ticker = UniqueTicker();
            var prefix = new string('a', 9999);
            var surrogatePair = "\U0001F600"; // 2 UTF-16 code units at boundary 9999..10001
            var note = new Note(Guid.NewGuid(), prefix + surrogatePair + "tail #tag", DateTime.Now, DateTime.Now)
            {
                RelatedTicker = ticker,
            };
            await noteRepository.CreateAsync(note);

            await synchronizer.RecalculateNotesCacheAsync(ticker);

            var cached = UserStrategyMetadataRepository.Instance.GetStrategy(ticker)!.Notes;
            Assert.NotNull(cached);
            Assert.Equal(9999, cached!.Length);
            Assert.Equal(prefix, cached);
            Assert.Equal(1, synchronizer.ActiveNoteReads);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    private sealed class TestNoteReadConnectionFactory : INoteReadConnectionFactory
    {
        private readonly NoteDatabaseConnectionManager _connectionManager;

        public TestNoteReadConnectionFactory(NoteDatabaseConnectionManager connectionManager)
        {
            _connectionManager = connectionManager;
        }

        public async ValueTask<NoteReadConnectionLease> AcquireAsync(CancellationToken cancellationToken = default)
        {
            var connection = await _connectionManager.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            long version = await NoteSchemaInitializer.GetUserVersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
            return new NoteReadConnectionLease(connection, version, isWritable: true, isDatabaseMissing: false);
        }
    }
}
