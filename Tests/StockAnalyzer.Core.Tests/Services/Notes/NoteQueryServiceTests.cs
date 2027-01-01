using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services.Notes;

public sealed class NoteQueryServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly ITestOutputHelper _output;

    public NoteQueryServiceTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), $"NoteQueryServiceTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, NoteDatabaseConnectionManager.DatabaseFileName);
    }

    [Fact]
    public async Task NT03_ChronologicalIndexEvidence_ActualPlansAndResultsDoNotRegress()
    {
        const string activeIndex = "IX_Notes_Active_Newest_Keyset";
        const string tickerIndex = "IX_Notes_CanonicalTicker_Newest";
        const string createActive = "CREATE INDEX IX_Notes_Active_Newest_Keyset ON Notes(CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0;";
        const string createTicker = "CREATE INDEX IX_Notes_CanonicalTicker_Newest ON Notes(CanonicalTicker, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0 AND CanonicalTicker IS NOT NULL;";
        const string firstSql = "SELECT * FROM Notes n WHERE n.IsDeleted = 0 ORDER BY n.CreatedAtUtcTicks DESC, n.Id DESC LIMIT $limit;";
        const string cursorSql = "SELECT * FROM Notes n WHERE n.IsDeleted = 0 AND (n.CreatedAtUtcTicks < $cursorTicks OR (n.CreatedAtUtcTicks = $cursorTicks AND n.Id < $cursorId)) ORDER BY n.CreatedAtUtcTicks DESC, n.Id DESC LIMIT $limit;";
        const string latestSql = "SELECT CanonicalTicker, Body, CreatedAtUtcTicks FROM Notes WHERE CanonicalTicker = $ticker AND IsDeleted = 0 ORDER BY CreatedAtUtcTicks DESC, Id DESC LIMIT 1;";
        const string ticker = "NVDA";
        const int pageSize = 1;
        var time = new DateTime(2026, 9, 1, 1, 0, 0, DateTimeKind.Utc);
        Guid Id(int suffix) => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, checked((byte)suffix));
        Note[] notes =
        {
            CreateNote("older pinned NVDA", time.AddDays(-1), ticker, id: Id(1)) with { IsPinned = true },
            CreateNote("pinned without a ticker", time, id: Id(2)) with { IsPinned = true },
            CreateNote("different ticker", time.AddDays(1), "MSFT", id: Id(3)),
            CreateNote("reply without a ticker", time.AddDays(2), parentNoteId: Id(1), id: Id(4)),
            CreateNote("earlier id at newest timestamp", time.AddDays(3), ticker, id: Id(5)),
            CreateNote("newest active NVDA", time.AddDays(3), ticker, id: Id(6)),
            CreateNote("newer deleted NVDA", time.AddDays(4), ticker, isDeleted: true, id: Id(7)),
        };
        await InitializeV5DatabaseAsync();
        await InsertV5NotesAsync(notes);
        var factory = new ReadOnlyNoteConnectionFactory(_dbPath);
        var service = new NoteQueryService(factory);
        var shippedSchema = await ReadAsync("SELECT name, sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'Notes' ORDER BY name;");
        var shipped = shippedSchema.Select(row => row[0]).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("IX_Notes_Active_Root_Keyset", shipped);
        Assert.Contains("IX_Notes_Active_Flat_Keyset", shipped);
        Assert.Contains("IX_Notes_CanonicalTicker_Active", shipped);
        var shippedPlans = await CaptureAsync();

        // Normalize only this synthetic database to the historical-v5 baseline.
        await ExecuteNonQueryOnNewConnectionAsync($"DROP INDEX IF EXISTS {activeIndex}; DROP INDEX IF EXISTS {tickerIndex};");
        var oldSchema = await ReadAsync("SELECT name, sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'Notes' ORDER BY name;");
        var baseline = await CaptureAsync();
        await ExecuteNonQueryOnNewConnectionAsync(createActive);
        var activeOnly = await CaptureAsync();
        await ExecuteNonQueryOnNewConnectionAsync($"DROP INDEX {activeIndex}; {createTicker}");
        var tickerOnly = await CaptureAsync();
        await ExecuteNonQueryOnNewConnectionAsync($"DROP INDEX {tickerIndex};");

        bool activeQualifies = RemovesSort(baseline, activeOnly, 0, activeIndex) && RemovesSort(baseline, activeOnly, 1, activeIndex);
        bool tickerQualifies = RemovesSort(baseline, tickerOnly, 2, tickerIndex);
        if (activeQualifies) await ExecuteNonQueryOnNewConnectionAsync(createActive);
        if (tickerQualifies) await ExecuteNonQueryOnNewConnectionAsync(createTicker);
        var final = await CaptureAsync();
        foreach (var stage in new[] { activeOnly, tickerOnly, final, shippedPlans })
        {
            for (int i = 0; i < baseline.Rows.Length; i++)
                Assert.Equal(JsonSerializer.Serialize(baseline.Rows[i]), JsonSerializer.Serialize(stage.Rows[i]));
        }
        if (activeQualifies) Assert.True(RemovesSort(baseline, final, 0, activeIndex) && RemovesSort(baseline, final, 1, activeIndex));
        if (tickerQualifies) Assert.True(RemovesSort(baseline, final, 2, tickerIndex));
        if (shipped.Contains(activeIndex)) Assert.True(activeQualifies && RemovesSort(baseline, shippedPlans, 0, activeIndex) && RemovesSort(baseline, shippedPlans, 1, activeIndex));
        if (shipped.Contains(tickerIndex)) Assert.True(tickerQualifies && RemovesSort(baseline, shippedPlans, 2, tickerIndex));

        string?[][] fixture = await ReadAsync("SELECT * FROM Notes ORDER BY Id;");
        string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(fixture))));
        var pragmas = new Dictionary<string, string?>();
        foreach (string name in new[] { "user_version", "journal_mode", "automatic_index", "cache_size", "temp_store", "synchronous", "foreign_keys", "busy_timeout" })
            pragmas.Add(name, (await ReadAsync($"PRAGMA {name};"))[0][0]);
        Assert.Equal("5", pragmas["user_version"]);
        _output.WriteLine("NT03_EVIDENCE " + JsonSerializer.Serialize(new
        {
            Framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            Provider = typeof(SqliteConnection).Assembly.GetName().Version?.ToString(),
            Native = await ReadAsync("SELECT sqlite_version(), sqlite_source_id();"), Pragmas = pragmas, Fingerprint = fingerprint, Fixture = fixture,
            OldSchema = oldSchema, ShippedSchema = shippedSchema, Candidates = new[] { createActive, createTicker },
            Sql = new[] { firstSql, cursorSql, latestSql }, Limit = pageSize + 1, Cursor = Id(6).ToString("D"), CursorTicks = time.AddDays(3).Ticks, Ticker = ticker,
            Baseline = baseline.Plans, ActiveOnly = activeOnly.Plans, TickerOnly = tickerOnly.Plans, Final = final.Plans, ShippedPlans = shippedPlans.Plans,
            ActiveQualifies = activeQualifies, TickerQualifies = tickerQualifies,
            ChronologicalIds = new[] { Id(6), Id(5), Id(4), Id(3), Id(2), Id(1) }, PinnedIds = new[] { Id(2), Id(1), Id(6), Id(5), Id(4), Id(3) },
            Latest = final.Rows[2]
        }));

        async Task<(string?[][][] Plans, string?[][][] Rows)> CaptureAsync()
        {
            await VerifyPagesAsync(NoteQuerySortOrder.NewestFirst, new[] { 6, 5, 4, 3, 2, 1 });
            await VerifyPagesAsync(NoteQuerySortOrder.PinnedThenNewest, new[] { 2, 1, 6, 5, 4, 3 });
            var latest = await service.GetLatestBodyForTickerAsync("nvda");
            Assert.Equal(new NoteLatestBodyProjection(ticker, notes[5].Body, time.AddDays(3).Ticks), latest);
            Assert.Equal(notes[2].Body, (await service.GetLatestBodyForTickerAsync("MSFT"))!.Body);
            Assert.Null(await service.GetLatestBodyForTickerAsync("ABSENT"));
            var first = new (string, object)[] { ("$limit", pageSize + 1) };
            var cursor = new (string, object)[] { ("$limit", pageSize + 1), ("$cursorTicks", time.AddDays(3).Ticks), ("$cursorId", Id(6).ToString("D")) };
            var oneTicker = new (string, object)[] { ("$ticker", ticker) };
            var rows = new[] { await ReadAsync(firstSql, first), await ReadAsync(cursorSql, cursor), await ReadAsync(latestSql, oneTicker) };
            Assert.Equal(new[] { Id(6).ToString("D"), Id(5).ToString("D") }, rows[0].Select(row => row[0]));
            Assert.Equal(new[] { Id(5).ToString("D"), Id(4).ToString("D") }, rows[1].Select(row => row[0]));
            Assert.Equal(notes[5].Body, Assert.Single(rows[2])[1]);
            var plans = new[] { await ReadAsync("EXPLAIN QUERY PLAN " + firstSql, first), await ReadAsync("EXPLAIN QUERY PLAN " + cursorSql, cursor), await ReadAsync("EXPLAIN QUERY PLAN " + latestSql, oneTicker) };
            return (plans, rows);
        }

        async Task VerifyPagesAsync(NoteQuerySortOrder sort, int[] expected)
        {
            var criteria = new NoteQueryCriteria { ContextMode = NoteContextMode.FlatOnly, DeletionScope = NoteDeletionScope.ActiveOnly, SortOrder = sort, PageSize = pageSize };
            for (int i = 0; i < expected.Length; i++)
            {
                var page = await service.QueryPageAsync(criteria);
                Note actual = Assert.Single(page.Items);
                Note expectedNote = notes[expected[i] - 1];
                Assert.Equal((expectedNote.Id, expectedNote.Body, expectedNote.IsPinned, expectedNote.IsDeleted, expectedNote.ParentNoteId, expectedNote.RelatedTicker),
                    (actual.Id, actual.Body, actual.IsPinned, actual.IsDeleted, actual.ParentNoteId, actual.RelatedTicker));
                Assert.Empty(page.Descendants);
                bool more = i + 1 < expected.Length;
                Assert.Equal(more, page.HasMore);
                Assert.Equal(more ? new NoteQueryCursor(expectedNote.IsPinned, expectedNote.CreatedAt.Ticks, expectedNote.Id.ToString("D")) : null, page.NextCursor);
                criteria = criteria with { Cursor = page.NextCursor };
            }
        }

        async Task<string?[][]> ReadAsync(string sql, params (string Name, object Value)[] parameters)
        {
            await using var lease = await factory.AcquireAsync();
            await using var command = lease.Connection!.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string?[]>();
            while (await reader.ReadAsync())
            {
                var row = new string?[reader.FieldCount];
                for (int i = 0; i < row.Length; i++)
                    row[i] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
                rows.Add(row);
            }
            return rows.ToArray();
        }

        static bool RemovesSort((string?[][][] Plans, string?[][][] Rows) before, (string?[][][] Plans, string?[][][] Rows) after, int query, string index)
        {
            static bool HasSort(string?[][] plan) => plan.Any(r => r[3]?.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase) == true && r[3]!.Contains("TEMP B-TREE", StringComparison.OrdinalIgnoreCase));
            return HasSort(before.Plans[query]) && !HasSort(after.Plans[query]) &&
                after.Plans[query].Any(r => r[3]?.Contains(index, StringComparison.Ordinal) == true);
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task QueryPageAsync_WhenDatabaseIsMissing_ReturnsEmptyResult()
    {
        var factory = new ReadOnlyNoteConnectionFactory(_dbPath);
        var service = new NoteQueryService(factory);

        NotePageResult result = await service.QueryPageAsync(new NoteQueryCriteria
        {
            CountMode = NoteCountMode.ExactTotal,
        });

        Assert.Empty(result.Items);
        Assert.Empty(result.Descendants);
        Assert.Null(result.NextCursor);
        Assert.False(result.HasMore);
        Assert.Equal(0, result.TotalMatchedCount);
        Assert.False(result.IsSearchTruncated);

        Assert.Null(await service.GetByIdAsync(Guid.NewGuid()));
        Assert.Empty(await service.GetByIdsAsync(new[] { Guid.NewGuid() }));
        Assert.Equal(0, await service.CountDeletedAsync());
        Assert.Empty(await service.GetAncestorChainAsync(Guid.NewGuid()));
        Assert.Empty(await service.GetDeletedNotesReferencedAsParentAsync());
        Assert.Empty(await service.GetAllUsedHashtagsAsync());
        Assert.Empty(await service.GetUpcomingCatalystsAsync(new CatalystQueryCriteria(null, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31))));
        Assert.Null(await service.GetLatestBodyForTickerAsync("NVDA"));
        Assert.Empty(await service.GetLatestBodiesByTickerAsync(new[] { "NVDA" }));
    }

    // T-08: NormalizedBody / Rune boundaries / FTS5 operator escaping / CandidateWindow truncation
    [Fact]
    public async Task QueryPageAsync_RuneBoundaries_AndSpecialFtsCharacters_MatchAccurately()
    {
        await InitializeV5DatabaseAsync();
        var baseTime = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Local);

        Note nTurkish = CreateNote("Turkish \u0130 market check", baseTime);
        Note nEmoji = CreateNote("Momentum \U0001F4C8\U0001F4C9 rally", baseTime.AddMinutes(1));
        Note nCircled = CreateNote("\u3231\u30C6\u30B9\u30C8\u4F01\u696D\u30EC\u30DD\u30FC\u30C8", baseTime.AddMinutes(2));
        Note nHalfKana = CreateNote("\uFF76\uFF9E\uFF77 \u30C6\u30B9\u30C8\u30E1\u30E2", baseTime.AddMinutes(3));
        Note nSpecial = CreateNote("Check \"quote\" * wildcard - OR AND NOT {expr}", baseTime.AddMinutes(4));

        await InsertV5NotesAsync(nTurkish, nEmoji, nCircled, nHalfKana, nSpecial);

        var service = CreateReadOnlyQueryService();

        // U+0130 normalizes to 'i\u0307' (2 Runes) -> routed to short-term INSTR
        NotePageResult turkishRes = await service.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("\u0130"),
            ContextMode = NoteContextMode.FlatOnly,
        });
        Assert.Single(turkishRes.Items);
        Assert.Equal(nTurkish.Id, turkishRes.Items[0].Id);

        // U+1F4C8 U+1F4C9 (2 Runes) -> routed to short-term INSTR
        NotePageResult emojiRes = await service.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("\U0001F4C8\U0001F4C9"),
            ContextMode = NoteContextMode.FlatOnly,
        });
        Assert.Single(emojiRes.Items);
        Assert.Equal(nEmoji.Id, emojiRes.Items[0].Id);

        // U+3231 normalizes via NFKC to 3 fullwidth/NFKC chars (3 Runes) -> routed to FTS5 trigram
        NotePageResult circledRes = await service.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("\u3231"),
            ContextMode = NoteContextMode.FlatOnly,
        });
        Assert.Single(circledRes.Items);
        Assert.Equal(nCircled.Id, circledRes.Items[0].Id);

        // Halfwidth katakana (U+FF76 U+FF9E U+FF77) normalizes via NFKC to 2 hiragana chars (2 Runes) -> routed to short-term INSTR
        NotePageResult halfKanaRes = await service.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("\uFF76\uFF9E\uFF77"),
            ContextMode = NoteContextMode.FlatOnly,
        });
        Assert.Single(halfKanaRes.Items);
        Assert.Equal(nHalfKana.Id, halfKanaRes.Items[0].Id);

        // FTS5 special operators and quotes are escaped safely without syntax error
        NotePageResult specialRes = await service.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("\"quote\"", "*"),
            TextMatchMode = NoteTextMatchMode.All,
            ContextMode = NoteContextMode.FlatOnly,
        });
        Assert.Single(specialRes.Items);
        Assert.Equal(nSpecial.Id, specialRes.Items[0].Id);
    }

    [Theory]
    [InlineData("", 0, false)]
    [InlineData("a Ａ \uFEFF\u200b a", 1, false)]
    [InlineData("a b c d e f g h i j ａ", 10, false)]
    [InlineData("a b c d e f g h i j ｋ", 10, true)]
    public void NDB06_EffectiveTermLimit_PreservesOriginalBoundary(string input, int retained, bool omitted)
    {
        var terms = ImmutableArray.Create<string>(null!, " ", input);
        Assert.Equal(retained, NoteQueryService.PartitionSearchTerms(terms).AllTerms.Count);
        Assert.Equal(omitted, NoteQueryService.HasOmittedEffectiveSearchTerms(terms));
        Assert.False(NoteQueryService.HasOmittedEffectiveSearchTerms(default));
        Assert.False(NoteQueryService.HasOmittedEffectiveSearchTerms(ImmutableArray<string>.Empty));
    }

    [Fact]
    public async Task NDB06_EffectiveTerms_PreserveFirstSeenAndIndependentRunePartitions()
    {
        const string twoRunes = "𐐨𐐨";
        const string threeRunes = "𐐨𐐨𐐨";
        var raw = ImmutableArray.Create("xy　ＡＬＰＨＡ", "\uFEFFx\u200by", "e\u0301", "É", twoRunes,
            "bravo", threeRunes, "zz", "charlie", "aa", "delta", "omitted");
        string[] firstTen = ["xy", "alpha", "é", twoRunes, "bravo", threeRunes, "zz", "charlie", "aa", "delta"];
        var partition = NoteQueryService.PartitionSearchTerms(raw);
        Assert.Equal(firstTen, partition.AllTerms);
        Assert.Equal(new[] { "alpha", "bravo", threeRunes, "charlie", "delta" }, partition.FtsTerms);
        Assert.Equal(new[] { "xy", "é", twoRunes, "zz", "aa" }, partition.ShortTerms);
        Assert.True(NoteQueryService.HasOmittedEffectiveSearchTerms(raw));
        Assert.False(NoteQueryService.HasOmittedEffectiveSearchTerms(firstTen.ToImmutableArray()));

        await InitializeV5DatabaseAsync();
        var first = CreateNote(string.Join(' ', firstTen), new DateTime(2026, 1, 2, 1, 0, 0, DateTimeKind.Utc));
        var second = CreateNote("omitted only", first.CreatedAt.AddMinutes(1));
        await InsertV5NotesAsync(first, second);
        var criteria = new NoteQueryCriteria
        {
            ContextMode = NoteContextMode.FlatOnly, ShortKeywordScanRowLimit = 4, PageSize = 2,
            NormalizedSearchTerms = raw, TextMatchMode = NoteTextMatchMode.All
        };
        var service = CreateReadOnlyQueryService();
        NotePageResult extended = await service.QueryPageAsync(criteria);
        NotePageResult limited = await service.QueryPageAsync(criteria with { NormalizedSearchTerms = firstTen.ToImmutableArray() });
        Assert.Equal(first.Id, Assert.Single(extended.Items).Id);
        Assert.Equal(extended.Items.Select(n => n.Id), limited.Items.Select(n => n.Id));
        Assert.Equal(extended.IsSearchTruncated, limited.IsSearchTruncated);
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public async Task NDB06_StructuralWindow_BoundaryAndCursorRemainIndependent(int structuralCount, bool truncated)
    {
        await InitializeV5DatabaseAsync();
        var stamp = new DateTime(2026, 1, 2, 1, 0, 0, DateTimeKind.Utc);
        Note[] rows = Enumerable.Range(0, structuralCount).Select(i =>
            CreateNote(i == 0 ? "xy longer" : "xy", stamp.AddMinutes(i), relatedTicker: "MSFT")).ToArray();
        await InsertV5NotesAsync(rows.Append(CreateNote("xy longer", stamp.AddDays(1), relatedTicker: "AAPL")).ToArray());
        var criteria = new NoteQueryCriteria
        {
            CanonicalTicker = "MSFT", ContextMode = NoteContextMode.FlatOnly,
            TextMatchMode = NoteTextMatchMode.Any, NormalizedSearchTerms = ImmutableArray.Create("xy", "longer"),
            ShortKeywordScanRowLimit = 4, PageSize = 2,
        };
        var service = CreateReadOnlyQueryService();
        NotePageResult first = await service.QueryPageAsync(criteria);
        Assert.Equal(truncated, first.IsSearchTruncated);
        Assert.Equal(rows.Reverse().Take(2).Select(n => n.Id), first.Items.Select(n => n.Id));
        Assert.NotNull(first.NextCursor);
        NotePageResult second = await service.QueryPageAsync(criteria with { Cursor = first.NextCursor });
        Assert.Equal(truncated, second.IsSearchTruncated);
        Assert.Equal(rows.Reverse().Skip(2).Take(2).Select(n => n.Id), second.Items.Select(n => n.Id));
        if (structuralCount == 5)
        {
            Assert.NotNull(second.NextCursor);
            NotePageResult third = await service.QueryPageAsync(criteria with { Cursor = second.NextCursor });
            Assert.Equal(rows[0].Id, Assert.Single(third.Items).Id); // Only its long term can match outside the first K.
        }
    }

    // T-08: CandidateWindow limit reached sets IsSearchTruncated = true
    [Fact]
    public async Task QueryPageAsync_WhenCandidateWindowExceedsLimit_SetsIsSearchTruncated()
    {
        await InitializeV5DatabaseAsync();
        var baseTime = new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Local);
        var notes = new List<Note>();
        for (int i = 0; i < 6; i++)
        {
            notes.Add(CreateNote($"Entry {i} with xy marker", baseTime.AddMinutes(i)));
        }

        await InsertV5NotesAsync(notes.ToArray());

        var service = CreateReadOnlyQueryService();
        NotePageResult result = await service.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("xy"),
            ContextMode = NoteContextMode.FlatOnly,
            ShortKeywordScanRowLimit = 4,
            PageSize = 10,
        });

        Assert.True(result.IsSearchTruncated);
        Assert.Equal(4, result.Items.Count);
    }

    // T-06: FTS5 corruption falls back to INSTR; Write mode rebuilds; ReadOnly mode writes zero bytes
    [Fact]
    public async Task QueryPageAsync_WhenFtsIsCorrupted_FallsBackAndHealsOnlyWhenWritable()
    {
        await InitializeV5DatabaseAsync();
        var baseTime = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Local);
        Note target = CreateNote("Semiconductor guidance beat", baseTime);
        Note other = CreateNote("Unrelated note", baseTime.AddMinutes(1));
        await InsertV5NotesAsync(target, other);

        // Corrupt FTS5 shadow table block data to trigger SQLITE_CORRUPT_VTAB / SQLITE_CORRUPT
        await ExecuteNonQueryOnNewConnectionAsync("DELETE FROM NotesFts_data WHERE id != 10;");

        DateTime mtimeBeforeReadOnly = File.GetLastWriteTimeUtc(_dbPath);
        string walPath = _dbPath + "-wal";
        bool walExistedBefore = File.Exists(walPath);

        // 1. ReadOnly mode: must return matched note via INSTR fallback without modifying DB
        var readOnlyService = CreateReadOnlyQueryService();
        NotePageResult readOnlyResult = await readOnlyService.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("Semiconductor"),
            ContextMode = NoteContextMode.FlatOnly,
        });

        Assert.Single(readOnlyResult.Items);
        Assert.Equal(target.Id, readOnlyResult.Items[0].Id);
        Assert.Equal(mtimeBeforeReadOnly, File.GetLastWriteTimeUtc(_dbPath));
        Assert.Equal(walExistedBefore, File.Exists(walPath));

        // 2. Writable mode (non-degraded): must return result via INSTR fallback AND rebuild NotesFts
        var schemaState = new NoteSchemaState();
        var writableFactory = new TestWritableConnectionFactory(_dbPath);
        var writableService = new NoteQueryService(writableFactory, schemaState, NullLogger<NoteQueryService>.Instance);

        NotePageResult writableResult = await writableService.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("Semiconductor"),
            ContextMode = NoteContextMode.FlatOnly,
        });

        Assert.Single(writableResult.Items);
        Assert.Equal(target.Id, writableResult.Items[0].Id);

        // Verify FTS5 index is now healthy by querying via raw MATCH
        long ftsCount = await ExecuteScalarLongOnNewConnectionAsync(
            "SELECT COUNT(*) FROM NotesFts WHERE NotesFts MATCH '\"semiconductor\"';");
        Assert.Equal(1, ftsCount);
    }

    // T-10: Keyset paging across different UTC offsets, empty root skip, ancestor chain order, depth 64 cycle guard
    [Fact]
    public async Task QueryPageAsync_KeysetPaging_AndThreadCteGuards_WorkCorrectly()
    {
        await InitializeV5DatabaseAsync();

        // Create notes whose CreatedAt string would sort differently lexically vs UTC ticks (DST/offset crossing)
        // 10:30+02:00 == 08:30Z (newer), 09:45-04:00 == 13:45Z (even newer), 11:00+09:00 == 02:00Z (oldest)
        Guid oldestId = Guid.NewGuid();
        Guid middleId = Guid.NewGuid();
        Guid newestId = Guid.NewGuid();
        Guid pinnedId = Guid.NewGuid();
        Guid child1Id = Guid.NewGuid();
        Guid child2Id = Guid.NewGuid();

        await InsertRawV5RowAsync(oldestId, "oldest root", "2026-03-08T11:00:00.0000000+09:00", isPinned: false, isDeleted: false, parentId: null);
        await InsertRawV5RowAsync(middleId, "middle root", "2026-03-08T10:30:00.0000000+02:00", isPinned: false, isDeleted: false, parentId: null);
        await InsertRawV5RowAsync(newestId, "newest root", "2026-03-08T09:45:00.0000000-04:00", isPinned: false, isDeleted: false, parentId: null);
        await InsertRawV5RowAsync(pinnedId, "pinned root", "2026-03-08T01:00:00.0000000+00:00", isPinned: true, isDeleted: false, parentId: null);
        await InsertRawV5RowAsync(child1Id, "reply level 1", "2026-03-08T10:00:00.0000000-04:00", isPinned: false, isDeleted: false, parentId: newestId);
        await InsertRawV5RowAsync(child2Id, "reply level 2", "2026-03-08T10:05:00.0000000-04:00", isPinned: false, isDeleted: false, parentId: child1Id);

        var service = CreateReadOnlyQueryService();

        // Page 1 (PageSize = 2): pinnedId, newestId
        NotePageResult page1 = await service.QueryPageAsync(new NoteQueryCriteria
        {
            PageSize = 2,
            ContextMode = NoteContextMode.TimelineRootsWithDescendants,
            SortOrder = NoteQuerySortOrder.PinnedThenNewest,
        });

        Assert.True(page1.HasMore);
        Assert.NotNull(page1.NextCursor);
        Assert.Equal(new[] { pinnedId, newestId }, page1.Items.Select(n => n.Id).ToArray());
        Assert.Equal(2, page1.Descendants.Count);
        Assert.Contains(page1.Descendants, d => d.Id == child1Id);
        Assert.Contains(page1.Descendants, d => d.Id == child2Id);

        // Page 2 (Cursor): middleId, oldestId
        NotePageResult page2 = await service.QueryPageAsync(new NoteQueryCriteria
        {
            PageSize = 2,
            Cursor = page1.NextCursor,
            ContextMode = NoteContextMode.TimelineRootsWithDescendants,
            SortOrder = NoteQuerySortOrder.PinnedThenNewest,
        });

        Assert.False(page2.HasMore);
        Assert.Null(page2.NextCursor);
        Assert.Equal(new[] { middleId, oldestId }, page2.Items.Select(n => n.Id).ToArray());
        Assert.Empty(page2.Descendants);

        // Empty root set guard: must not throw or return descendants
        NotePageResult emptyPage = await service.QueryPageAsync(new NoteQueryCriteria
        {
            CanonicalTicker = "ZZZZ",
            ContextMode = NoteContextMode.TimelineRootsWithDescendants,
        });
        Assert.Empty(emptyPage.Items);
        Assert.Empty(emptyPage.Descendants);

        // GetAncestorChainAsync: oldest-first (newestId -> child1Id), excluding child2Id itself
        IReadOnlyList<Note> chain = await service.GetAncestorChainAsync(child2Id);
        Assert.Equal(new[] { newestId, child1Id }, chain.Select(n => n.Id).ToArray());
    }

    // T-10: Cycle and depth-64 guard in Ancestors and Descendants CTEs
    [Fact]
    public async Task ThreadCtes_GuardAgainstCyclesAndDepth64()
    {
        await InitializeV5DatabaseAsync();

        // Create a 66-node linear chain + a 2-node cycle
        var chainIds = new List<Guid>(66);
        var baseTime = new DateTime(2026, 7, 1, 9, 0, 0, DateTimeKind.Local);
        for (int i = 0; i < 66; i++)
        {
            Guid id = Guid.NewGuid();
            Guid? parentId = i == 0 ? null : chainIds[i - 1];
            chainIds.Add(id);
            await InsertV5NotesAsync(CreateNote($"Chain {i}", baseTime.AddMinutes(i), parentNoteId: parentId, id: id));
        }

        Guid cycA = Guid.NewGuid();
        Guid cycB = Guid.NewGuid();
        await InsertV5NotesAsync(
            CreateNote("Cycle A", baseTime.AddHours(2), parentNoteId: cycB, id: cycA),
            CreateNote("Cycle B", baseTime.AddHours(2).AddMinutes(1), parentNoteId: cycA, id: cycB));

        var service = CreateReadOnlyQueryService();

        // Depth-64 bound for AncestorChain
        IReadOnlyList<Note> deepAncestors = await service.GetAncestorChainAsync(chainIds[^1]);
        Assert.Equal(NoteQueryService.MaxRecursiveThreadDepth, deepAncestors.Count);

        // Cycle termination without infinite loop
        IReadOnlyList<Note> cycleAncestors = await service.GetAncestorChainAsync(cycA);
        Assert.Single(cycleAncestors);
        Assert.Equal(cycB, cycleAncestors[0].Id);

        // Descendants bound on deep chain root
        NotePageResult rootPage = await service.QueryPageAsync(new NoteQueryCriteria
        {
            PageSize = 10,
            ContextMode = NoteContextMode.TimelineRootsWithDescendants,
        });
        Assert.Single(rootPage.Items);
        Assert.Equal(NoteQueryService.MaxRecursiveThreadDepth, rootPage.Descendants.Count);
    }

    [Fact]
    public async Task AnyHybridSearch_And_OffsetExactTotal_And_Hashtags_Catalysts_Projections_Work()
    {
        await InitializeV5DatabaseAsync();
        var baseTime = new DateTime(2026, 8, 1, 9, 0, 0, DateTimeKind.Local);

        Note n1 = CreateNote("NVDA #AI #EV strong earnings", baseTime, relatedTicker: "nvda", catalystDate: new DateTime(2026, 8, 15));
        Note n2 = CreateNote("NVDA #\uFF45\uFF56 second note", baseTime.AddMinutes(5), relatedTicker: "NVDA", catalystDate: new DateTime(2026, 8, 20));
        Note n3 = CreateNote("MSFT xy short keyword", baseTime.AddMinutes(10), relatedTicker: "MSFT");
        Note nDeleted = CreateNote("Deleted #hidden_tag note", baseTime.AddMinutes(15), relatedTicker: "AAPL", isDeleted: true);

        await InsertV5NotesAsync(n1, n2, n3, nDeleted);
        var service = CreateReadOnlyQueryService();

        // Any mode hybrid: |F| >= 1 ("earnings") AND |S| >= 1 ("xy")
        NotePageResult anyHybrid = await service.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("earnings", "xy"),
            TextMatchMode = NoteTextMatchMode.Any,
            ContextMode = NoteContextMode.FlatOnly,
            SortOrder = NoteQuerySortOrder.NewestFirst,
            CountMode = NoteCountMode.ExactTotal,
            PageSize = 1,
            Offset = 1,
        });
        Assert.Equal(2, anyHybrid.TotalMatchedCount);
        Assert.Single(anyHybrid.Items);
        Assert.Equal(n1.Id, anyHybrid.Items[0].Id);
        Assert.False(anyHybrid.HasMore);

        // Hashtags: excludes deleted note, deduplicates #EV and fullwidth #ev -> "ai", "ev"
        IReadOnlyList<string> tags = await service.GetAllUsedHashtagsAsync();
        Assert.Equal(new[] { "ai", "ev" }, tags.ToArray());

        // Catalysts
        IReadOnlyList<Note> catalysts = await service.GetUpcomingCatalystsAsync(
            new CatalystQueryCriteria("NVDA", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 18)));
        Assert.Single(catalysts);
        Assert.Equal(n1.Id, catalysts[0].Id);

        // Lightweight projections
        NoteLatestBodyProjection? latestNvda = await service.GetLatestBodyForTickerAsync("nvda");
        Assert.NotNull(latestNvda);
        Assert.Equal("NVDA", latestNvda!.CanonicalTicker);
        Assert.Equal(n2.Body, latestNvda.Body);

        IReadOnlyDictionary<string, NoteLatestBodyProjection> batchLatest =
            await service.GetLatestBodiesByTickerAsync(new[] { "nvda", "msft", "aapl" });
        Assert.Equal(2, batchLatest.Count);
        Assert.Equal(n2.Body, batchLatest["NVDA"].Body);
        Assert.Equal(n3.Body, batchLatest["MSFT"].Body);
    }

    // T-07: ReadOnly v4 fallback leaves v4 DB completely untouched
    [Fact]
    public async Task ReadOnlyV4Fallback_QueriesWithoutModifyingV4Database()
    {
        await CreateV4DatabaseWithSampleNotesAsync();
        DateTime mtimeBefore = File.GetLastWriteTimeUtc(_dbPath);
        string walPath = _dbPath + "-wal";
        Assert.False(File.Exists(walPath));

        var service = CreateReadOnlyQueryService();
        NotePageResult page = await service.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("earnings"),
            NormalizedHashtag = "EV",
            ContextMode = NoteContextMode.FlatOnly,
            CountMode = NoteCountMode.ExactTotal,
        });

        Assert.Single(page.Items);
        Assert.Equal(1, page.TotalMatchedCount);
        Assert.Equal(new[] { "ev" }, (await service.GetAllUsedHashtagsAsync()).ToArray());
        Assert.NotNull(await service.GetLatestBodyForTickerAsync("NVDA"));
        Assert.Single(await service.GetUpcomingCatalystsAsync(
            new CatalystQueryCriteria("NVDA", new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30))));

        Assert.Equal(mtimeBefore, File.GetLastWriteTimeUtc(_dbPath));
        Assert.False(File.Exists(walPath));
    }


    [Fact]
    public async Task QueryPageAsync_WhenDegradedReadOnly_DoesNotRebuildCorruptedFts()
    {
        await InitializeV5DatabaseAsync();
        var baseTime = new DateTime(2026, 6, 2, 12, 0, 0, DateTimeKind.Local);
        Note target = CreateNote("Degraded semiconductor note", baseTime);
        await InsertV5NotesAsync(target);

        await ExecuteNonQueryOnNewConnectionAsync("DELETE FROM NotesFts_data WHERE id != 10;");

        var schemaState = new NoteSchemaState();
        schemaState.MarkDegradedReadOnly("Simulated future schema degradation");
        var service = new NoteQueryService(new TestWritableConnectionFactory(_dbPath), schemaState, NullLogger<NoteQueryService>.Instance);

        NotePageResult result = await service.QueryPageAsync(new NoteQueryCriteria
        {
            NormalizedSearchTerms = ImmutableArray.Create("semiconductor"),
            ContextMode = NoteContextMode.FlatOnly,
        });

        Assert.Single(result.Items);
        Assert.Equal(target.Id, result.Items[0].Id);

        // Verify FTS5 remains un-rebuilt because IsDegradedReadOnly == true
        await Assert.ThrowsAnyAsync<SqliteException>(() =>
            ExecuteScalarLongOnNewConnectionAsync("SELECT COUNT(*) FROM NotesFts WHERE NotesFts MATCH '\"semiconductor\"';"));
    }

    [Fact]
    public async Task GetDeletedNotesReferencedAsParentAsync_AndSelfCycleGuard_WorkCorrectly()
    {
        await InitializeV5DatabaseAsync();
        var baseTime = new DateTime(2026, 6, 3, 9, 0, 0, DateTimeKind.Local);

        Note deletedParentWithReply = CreateNote("Deleted parent", baseTime, isDeleted: true);
        Note activeReply = CreateNote("Active reply", baseTime.AddMinutes(1), parentNoteId: deletedParentWithReply.Id);
        Note deletedStandalone = CreateNote("Deleted standalone", baseTime.AddMinutes(2), isDeleted: true);
        Guid selfCycleId = Guid.NewGuid();
        Note selfCycle = CreateNote("Self cycle", baseTime.AddMinutes(3), parentNoteId: selfCycleId, id: selfCycleId);

        await InsertV5NotesAsync(deletedParentWithReply, activeReply, deletedStandalone, selfCycle);

        var service = CreateReadOnlyQueryService();

        IReadOnlyList<Note> tombstones = await service.GetDeletedNotesReferencedAsParentAsync();
        Assert.Single(tombstones);
        Assert.Equal(deletedParentWithReply.Id, tombstones[0].Id);

        IReadOnlyList<Note> selfAncestors = await service.GetAncestorChainAsync(selfCycleId);
        Assert.Empty(selfAncestors);
    }

    [Fact]
    public async Task CatalystPagination_V4V5OrderMatchesExactUtcOrdinalContract()
    {
        await InitializeV5DatabaseAsync();
        var time = new DateTime(2026, 9, 1, 1, 0, 0, DateTimeKind.Utc);
        var day = new DateTime(2026, 9, 15);
        Guid Id(int i) => Guid.Parse($"00000000-0000-0000-0000-{i:D12}");
        Note[] notes = [
            CreateNote("lower ID UTC", time, catalystDate: day, id: Id(1)),
            CreateNote("higher ID same instant local", time.ToLocalTime(), catalystDate: day, id: Id(2)),
            CreateNote("newer created", time.AddMinutes(1), catalystDate: day, id: Id(3)),
            CreateNote("earlier catalyst", time.AddDays(-1), catalystDate: day.AddDays(-1), id: Id(4)),
            CreateNote("null catalyst", time, id: Id(5)),
            CreateNote("deleted", time, catalystDate: day, isDeleted: true, id: Id(6)),
            CreateNote("later catalyst", time.AddDays(1), catalystDate: day.AddDays(1), id: Id(7))];
        await InsertV5NotesAsync(notes);
        using var v4 = new NoteQueryServiceTests(_output);
        await v4.CreateV4DatabaseWithSampleNotesAsync();
        await v4.ExecuteNonQueryOnNewConnectionAsync("DELETE FROM Notes;");
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = v4._dbPath, Pooling = false }.ToString()))
        {
            await connection.OpenAsync();
            foreach (var note in notes)
            {
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = "INSERT INTO Notes(Id,Body,CreatedAt,UpdatedAt,CatalystDate,IsDeleted) VALUES($id,$body,$created,$created,$date,$deleted);";
                cmd.Parameters.AddWithValue("$id", note.Id.ToString("D"));
                cmd.Parameters.AddWithValue("$body", note.Body);
                cmd.Parameters.AddWithValue("$created", note.CreatedAt.ToString("o", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$date", (object?)note.CatalystDate?.ToString("o", CultureInfo.InvariantCulture) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$deleted", note.IsDeleted ? 1 : 0);
                await cmd.ExecuteNonQueryAsync();
            }
        }
        var criteria = new CatalystQueryCriteria(null, DateOnly.FromDateTime(day.AddDays(-1)), DateOnly.MaxValue);
        var expected = new[] { Id(4), Id(3), Id(2), Id(1), Id(7) };
        foreach (var fixture in new[] { v4, this })
        {
            var factory = new ReadOnlyNoteConnectionFactory(fixture._dbPath);
            await using var lease = await factory.AcquireAsync();
            Assert.Equal(ReferenceEquals(fixture, v4) ? 4 : 5, lease.SchemaVersion);
            var actual = await new NoteQueryService(factory).GetUpcomingCatalystsAsync(criteria);
            Assert.Equal(expected, actual.Select(n => n.Id));
            _output.WriteLine($"schema={lease.SchemaVersion}; expected/actual={string.Join(",", expected)}; tolerance=0; runtime={Environment.Version}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P06_ReadOnlyTraversal_RealGraphBoundariesAndOrdering(bool v5)
    {
        if (v5)
        {
            var manager = new NoteDatabaseConnectionManager(notesDirectoryOverride: _tempDir, pooling: false);
            await new NoteSchemaInitializer(manager).InitializeAsync();
        }
        else await CreateV4DatabaseWithSampleNotesAsync();
        var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var rows = new List<Note>();
        Note[] Chain(int edges, bool ring = false, bool deleteBoundary = false)
        {
            var chain = Enumerable.Range(0, edges + 1).Select(_ => CreateNote("detail", stamp)).ToArray();
            for (int i = 0; i < chain.Length; i++)
                chain[i] = chain[i] with { ParentNoteId = i > 0 ? chain[i - 1].Id : ring ? chain[^1].Id : null,
                    IsDeleted = deleteBoundary && i == 65 };
            rows.AddRange(chain);
            return chain;
        }
        var shortLeaf = Chain(63);
        var limitLeaf = Chain(64);
        var ring = Chain(64, ring: true);
        var mixed = Chain(64, ring: true);
        rows.Add(CreateNote("fresh 65", stamp, isDeleted: true, parentNoteId: mixed[^1].Id));
        var deletedLeaf = Chain(65, deleteBoundary: true);
        var bridge = Chain(66, deleteBoundary: true);
        var self = Chain(0, ring: true);
        var orderedSeed = Chain(0)[0];
        var early = CreateNote("early", stamp.AddMinutes(-1), parentNoteId: orderedSeed.Id);
        var lateId = CreateNote("b", stamp, parentNoteId: orderedSeed.Id, id: Guid.Parse("f0000000-0000-0000-0000-000000000001"));
        var lowId = CreateNote("a", stamp, isDeleted: true, parentNoteId: orderedSeed.Id, id: Guid.Parse("10000000-0000-0000-0000-000000000001"));
        var grandchild = CreateNote("through deleted", stamp.AddDays(-1), parentNoteId: lowId.Id);
        var missing = Guid.NewGuid();
        rows.AddRange([lateId, early, lowId, grandchild, CreateNote("orphan", stamp, parentNoteId: missing)]);
        if (v5) await InsertV5NotesAsync(rows.ToArray());
        else
        {
            await using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false }.ToString());
            await db.OpenAsync();
            using var tx = db.BeginTransaction();
            foreach (var n in rows)
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO Notes(Id,Body,CreatedAt,UpdatedAt,ParentNoteId,IsDeleted) VALUES($id,$body,$at,$at,$parent,$deleted)";
                cmd.Parameters.AddWithValue("$id", n.Id.ToString("D"));
                cmd.Parameters.AddWithValue("$body", n.Body);
                cmd.Parameters.AddWithValue("$at", n.CreatedAt.ToString("o", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$parent", (object?)n.ParentNoteId?.ToString("D") ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$deleted", n.IsDeleted);
                await cmd.ExecuteNonQueryAsync();
            }
            tx.Commit();
        }
        var factory = new TraceDetailFactory(_dbPath);
        var service = new NoteQueryService(factory);
        var before = await File.ReadAllBytesAsync(_dbPath);
        async Task AssertRead(Guid id, bool up, bool deleted, NoteTraversalFlags flags, IEnumerable<Note> expected)
        {
            factory.Statements.Clear();
            var read = up ? await service.GetAncestorsWithStatusAsync(id) : await service.GetDescendantsAsync(id, deleted);
            Assert.Equal(flags, read.Flags);
            Assert.Equal(expected.Select(n => n.Id), read.Items.Select(n => n.Id));
            Assert.StartsWith("WITH RECURSIVE", Assert.Single(factory.Statements).TrimStart());
            _output.WriteLine($"v{(v5 ? 5 : 4)} {(up ? "up" : "down")} deleted={deleted} rows={read.Items.Count} flags={read.Flags} commands=1");
        }
        foreach (var chain in new[] { shortLeaf, limitLeaf })
        {
            await AssertRead(chain[0].Id, false, true, NoteTraversalFlags.None, chain.Skip(1));
            await AssertRead(chain[^1].Id, true, true, NoteTraversalFlags.None, chain.SkipLast(1));
        }
        await AssertRead(ring[0].Id, false, true, NoteTraversalFlags.Cycle, ring.Skip(1));
        await AssertRead(ring[0].Id, true, true, NoteTraversalFlags.Cycle, ring.Skip(1));
        await AssertRead(self[0].Id, false, false, NoteTraversalFlags.Cycle, []);
        await AssertRead(self[0].Id, true, true, NoteTraversalFlags.Cycle, []);
        foreach (bool include in new[] { false, true })
        {
            await AssertRead(mixed[0].Id, false, include, NoteTraversalFlags.Cycle | NoteTraversalFlags.DepthExceeded, mixed.Skip(1));
            foreach (var chain in new[] { deletedLeaf, bridge })
                await AssertRead(chain[0].Id, false, include, NoteTraversalFlags.DepthExceeded, chain.Skip(1).Take(64));
        }
        await AssertRead(bridge[^1].Id, true, true, NoteTraversalFlags.DepthExceeded, bridge.Skip(2).Take(64));
        await AssertRead(orderedSeed.Id, false, false, NoteTraversalFlags.None, [early, lateId, grandchild]);
        await AssertRead(orderedSeed.Id, false, true, NoteTraversalFlags.None, [early, lowId, lateId, grandchild]);
        await AssertRead(grandchild.Id, true, true, NoteTraversalFlags.None, [orderedSeed, lowId]);
        await AssertRead(missing, false, true, NoteTraversalFlags.None, []);
        await AssertRead(missing, true, true, NoteTraversalFlags.None, []);
        Assert.Equal(before, await File.ReadAllBytesAsync(_dbPath));
    }

    private sealed class TraceDetailFactory(string path) : INoteReadConnectionFactory
    {
        private readonly ReadOnlyNoteConnectionFactory _inner = new(path);
        public List<string> Statements { get; } = new();
        public async ValueTask<NoteReadConnectionLease> AcquireAsync(CancellationToken ct = default)
        {
            var lease = await _inner.AcquireAsync(ct);
            Assert.False(lease.IsWritable);
            SQLitePCL.raw.sqlite3_trace(lease.Connection!.Handle!, (SQLitePCL.strdelegate_trace)((_, sql) => Statements.Add(sql)), null);
            return lease;
        }
    }

    [Fact]
    public async Task P06_MissingDatabaseAndCancellationDoNotCreateDatabase()
    {
        var service = CreateReadOnlyQueryService();
        var id = Guid.NewGuid();
        foreach (var result in new[] { await service.GetAncestorsWithStatusAsync(id), await service.GetDescendantsAsync(id, true) })
        {
            Assert.Empty(result.Items);
            Assert.Equal(NoteTraversalFlags.None, result.Flags);
        }
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetDescendantsAsync(id, true, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetAncestorsWithStatusAsync(id, cts.Token));
        Assert.Empty(Directory.GetFileSystemEntries(_tempDir));
    }

    private NoteQueryService CreateReadOnlyQueryService() =>
        new(new ReadOnlyNoteConnectionFactory(_dbPath), new NoteSchemaState(), NullLogger<NoteQueryService>.Instance);

    private async Task InitializeV5DatabaseAsync()
    {
        var connectionManager = new NoteDatabaseConnectionManager(notesDirectoryOverride: _tempDir);
        var initializer = new NoteSchemaInitializer(connectionManager, NullLogger<NoteSchemaInitializer>.Instance, new NoteSchemaState());
        await initializer.InitializeAsync();
    }

    private async Task InsertV5NotesAsync(params Note[] notes)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using SqliteTransaction tx = connection.BeginTransaction();

        foreach (Note note in notes)
        {
            await using (SqliteCommand cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO Notes (
                        Id, Body, CreatedAt, UpdatedAt, ChartAnchorDate, ChartTimeframe,
                        RelatedTicker, HashtagsJson, AttachmentIdsJson, LinkUrlsJson,
                        IsPinned, IsDeleted, QuotedNoteId, ParentNoteId, CatalystDate,
                        NormalizedBody, CanonicalTicker, CreatedAtUtcTicks, UpdatedAtUtcTicks)
                    VALUES (
                        $id, $body, $createdAt, $updatedAt, $chartAnchorDate, $chartTimeframe,
                        $relatedTicker, $hashtagsJson, $attachmentIdsJson, $linkUrlsJson,
                        $isPinned, $isDeleted, $quotedNoteId, $parentNoteId, $catalystDate,
                        $normalizedBody, $canonicalTicker, $createdAtUtcTicks, $updatedAtUtcTicks);
                    """;
                cmd.Parameters.AddWithValue("$id", note.Id.ToString("D"));
                cmd.Parameters.AddWithValue("$body", note.Body);
                cmd.Parameters.AddWithValue("$createdAt", note.CreatedAt.ToString("o", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$updatedAt", note.UpdatedAt.ToString("o", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$chartAnchorDate", DBNull.Value);
                cmd.Parameters.AddWithValue("$chartTimeframe", DBNull.Value);
                cmd.Parameters.AddWithValue("$relatedTicker", (object?)note.RelatedTicker ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$hashtagsJson", JsonSerializer.Serialize(note.Hashtags));
                cmd.Parameters.AddWithValue("$attachmentIdsJson", JsonSerializer.Serialize(note.AttachmentIds.Select(a => a.ToString("D"))));
                cmd.Parameters.AddWithValue("$linkUrlsJson", JsonSerializer.Serialize(note.LinkUrls));
                cmd.Parameters.AddWithValue("$isPinned", note.IsPinned ? 1 : 0);
                cmd.Parameters.AddWithValue("$isDeleted", note.IsDeleted ? 1 : 0);
                cmd.Parameters.AddWithValue("$quotedNoteId", (object?)note.QuotedNoteId?.ToString("D") ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$parentNoteId", (object?)note.ParentNoteId?.ToString("D") ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$catalystDate", (object?)(note.CatalystDate?.ToString("o", CultureInfo.InvariantCulture)) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$normalizedBody", NoteRowCodec.NormalizeBody(note.Body));
                cmd.Parameters.AddWithValue("$canonicalTicker", (object?)NoteRowCodec.CanonicalizeTicker(note.RelatedTicker) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$createdAtUtcTicks", NoteRowCodec.ToUtcTicks(note.CreatedAt));
                cmd.Parameters.AddWithValue("$updatedAtUtcTicks", NoteRowCodec.ToUtcTicks(note.UpdatedAt));
                await cmd.ExecuteNonQueryAsync();
            }

            ImmutableArray<string> noteTags = NoteRowCodec.ExtractDistinctNormalizedTags(note.Body);
            if (!noteTags.IsDefaultOrEmpty)
            {
                await using SqliteCommand tagCmd = connection.CreateCommand();
                tagCmd.Transaction = tx;
                tagCmd.CommandText = "INSERT OR IGNORE INTO NoteHashtags (NoteId, NormalizedTag) VALUES ($noteId, $tag);";
                SqliteParameter noteIdParam = tagCmd.Parameters.Add("$noteId", SqliteType.Text);
                SqliteParameter tagParam = tagCmd.Parameters.Add("$tag", SqliteType.Text);
                noteIdParam.Value = note.Id.ToString("D");

                foreach (string tag in noteTags)
                {
                    tagParam.Value = tag;
                    await tagCmd.ExecuteNonQueryAsync();
                }
            }
        }

        tx.Commit();
    }

    private async Task InsertRawV5RowAsync(Guid id, string body, string createdAtIso, bool isPinned, bool isDeleted, Guid? parentId)
    {
        DateTime dt = NoteRowCodec.DeserializeDateTime(createdAtIso);
        long utcTicks = NoteRowCodec.ToUtcTicks(dt);

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Notes (
                Id, Body, CreatedAt, UpdatedAt, ChartAnchorDate, ChartTimeframe,
                RelatedTicker, HashtagsJson, AttachmentIdsJson, LinkUrlsJson,
                IsPinned, IsDeleted, QuotedNoteId, ParentNoteId, CatalystDate,
                NormalizedBody, CanonicalTicker, CreatedAtUtcTicks, UpdatedAtUtcTicks)
            VALUES (
                $id, $body, $createdAt, $updatedAt, NULL, NULL,
                NULL, '[]', '[]', '[]',
                $isPinned, $isDeleted, NULL, $parentNoteId, NULL,
                $normalizedBody, NULL, $ticks, $ticks);
            """;
        cmd.Parameters.AddWithValue("$id", id.ToString("D"));
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$createdAt", createdAtIso);
        cmd.Parameters.AddWithValue("$updatedAt", createdAtIso);
        cmd.Parameters.AddWithValue("$isPinned", isPinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$isDeleted", isDeleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$parentNoteId", (object?)parentId?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$normalizedBody", NoteRowCodec.NormalizeBody(body));
        cmd.Parameters.AddWithValue("$ticks", utcTicks);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task CreateV4DatabaseWithSampleNotesAsync()
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE Notes (
                Id TEXT PRIMARY KEY,
                Body TEXT NOT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                ChartAnchorDate TEXT NULL,
                ChartTimeframe INTEGER NULL,
                RelatedTicker TEXT NULL,
                HashtagsJson TEXT NOT NULL DEFAULT '[]',
                AttachmentIdsJson TEXT NOT NULL DEFAULT '[]',
                LinkUrlsJson TEXT NOT NULL DEFAULT '[]',
                IsPinned INTEGER NOT NULL DEFAULT 0,
                IsDeleted INTEGER NOT NULL DEFAULT 0,
                QuotedNoteId TEXT NULL,
                ParentNoteId TEXT NULL,
                CatalystDate TEXT NULL
            );
            PRAGMA user_version = 4;
            """;
        await cmd.ExecuteNonQueryAsync();

        await using SqliteCommand insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO Notes (Id, Body, CreatedAt, UpdatedAt, RelatedTicker, HashtagsJson, IsPinned, IsDeleted, CatalystDate)
            VALUES ($id, $body, $createdAt, $updatedAt, 'nvda', '["ev"]', 0, 0, $catalyst);
            """;
        insert.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
        insert.Parameters.AddWithValue("$body", "NVDA earnings #\uFF45\uFF56");
        insert.Parameters.AddWithValue("$createdAt", "2026-09-01T10:00:00.0000000+09:00");
        insert.Parameters.AddWithValue("$updatedAt", "2026-09-01T10:00:00.0000000+09:00");
        insert.Parameters.AddWithValue("$catalyst", "2026-09-15T00:00:00.0000000+09:00");
        await insert.ExecuteNonQueryAsync();
    }

    private async Task ExecuteNonQueryOnNewConnectionAsync(string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<long> ExecuteScalarLongOnNewConnectionAsync(string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        object? result = await cmd.ExecuteScalarAsync();
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private static Note CreateNote(
        string body,
        DateTime createdAt,
        string? relatedTicker = null,
        DateTime? catalystDate = null,
        bool isDeleted = false,
        Guid? parentNoteId = null,
        Guid? id = null)
    {
        return new Note(id ?? Guid.NewGuid(), body, createdAt, createdAt)
        {
            RelatedTicker = relatedTicker,
            Hashtags = NoteRowCodec.ExtractDistinctNormalizedTags(body),
            CatalystDate = catalystDate,
            IsDeleted = isDeleted,
            ParentNoteId = parentNoteId,
        };
    }

    private sealed class TestWritableConnectionFactory : INoteReadConnectionFactory
    {
        private readonly string _databasePath;

        public TestWritableConnectionFactory(string databasePath)
        {
            _databasePath = databasePath;
        }

        public async ValueTask<NoteReadConnectionLease> AcquireAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
            }.ToString());
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            long version = await NoteSchemaInitializer.GetUserVersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
            return new NoteReadConnectionLease(connection, version, isWritable: true, isDatabaseMissing: false);
        }
    }
}
