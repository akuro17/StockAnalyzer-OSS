#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using SQLitePCL;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Notes;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Benchmarks;

[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class NotesDatabaseQueryBenchmarkTests(ITestOutputHelper output)
{
    private const string OutputKey = "SA_NDB09_MEASUREMENT_ROOT";
    private const string PriorQueryKey = "SA_NDB09_PRIOR_QUERY_EVIDENCE";
    private const string ActiveIndex = "IX_Notes_Active_Newest_Keyset";
    private const string TickerIndex = "IX_Notes_CanonicalTicker_Newest";
    private const int Rows = 100_000;
    private const int Page = 32;
    private const int WarmSamples = 3;
    private const int JournalRows = 120;
    private static readonly DateTime Start = new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Cutoff = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Attachment = new("b9000000-0000-0000-0000-000000000001");
    private static readonly string[] BatchTickers = ["S05", "S09", "S17", "ABSENT"];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // Without a designated run root this Slow class does not create or measure 100,000 rows.
    private string? OpenCase(string name)
    {
        string? configured = Environment.GetEnvironmentVariable(OutputKey);
        if (string.IsNullOrWhiteSpace(configured))
        {
            output.WriteLine("NOT RUN: NDB09 measurement requires the dedicated invocation and isolated evidence root.");
            return null;
        }
        string root = Path.GetFullPath(configured);
        Assert.True(Path.IsPathFullyQualified(configured));
        var info = new DirectoryInfo(root);
        Assert.True(info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0);
        Assert.True(File.Exists(Path.Combine(root, "ndb09-owned.synthetic")));
        string dir = Path.Combine(root, name);
        Assert.False(Directory.Exists(dir), "Each declared measurement case is recorded once per run root.");
        Directory.CreateDirectory(dir);
        output.WriteLine($"NDB09 {name} process={Environment.ProcessId} UTC={DateTimeOffset.UtcNow:o}");
        return dir;
    }

    private sealed record Metric(double ElapsedMs, long ProcessManagedAllocatedBytes, long WorkingSetBytes, long ProcessPeakWorkingSetBytes);
    private static (T Value, Metric Metric) Measure<T>(Func<T> work)
    {
        long allocated = GC.GetTotalAllocatedBytes(precise: true);
        long start = Stopwatch.GetTimestamp();
        T result = work();
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long delta = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return (result, new(elapsed, delta, process.WorkingSet64, process.PeakWorkingSet64));
    }

    private static object ProcessFacts()
    {
        using var process = Process.GetCurrentProcess();
        return new
        {
            Pid = process.Id, StartedUtc = process.StartTime.ToUniversalTime(), RuntimeInformation.FrameworkDescription,
            RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture, Environment.ProcessorCount,
            Build = typeof(NoteQueryService).Assembly.GetName().Version?.ToString(),
            CoreSha256 = FileHash(typeof(NoteQueryService).Assembly.Location),
            Provider = typeof(SqliteConnection).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            ProviderSha256 = FileHash(typeof(SqliteConnection).Assembly.Location),
            MetricDefinitions = "Stopwatch wall time; GC.GetTotalAllocatedBytes(true) process-wide delta (includes unrelated testhost work, excludes native allocations); OS current and lifetime process peak working set (includes testhost, fixture, JIT/GC)."
        };
    }

    private static string FileHash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
    private static string Db(string folder) => Path.Combine(folder, NoteDatabaseConnectionManager.DatabaseFileName);
    private static NoteDatabaseConnectionManager Manager(string folder) => new(notesDirectoryOverride: folder, pooling: false);

    private static void Save(string dir, string name, object result)
    {
        using FileStream stream = new(Path.Combine(dir, name), FileMode.CreateNew);
        JsonSerializer.Serialize(stream, result, Json);
    }

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string?[][] Read(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        using var reader = cmd.ExecuteReader();
        var result = new List<string?[]>();
        while (reader.Read())
        {
            var values = new string?[reader.FieldCount];
            for (int i = 0; i < values.Length; i++)
                values[i] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
            result.Add(values);
        }
        return result.ToArray();
    }

    private static string Digest(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (reader.Read())
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(row.Select(x => x is DBNull ? null : x).ToArray()));
            hash.AppendData("\n"u8);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static SqliteConnection Open(string file, bool writable = false, bool pool = false)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Pooling = pool, Mode = writable ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly,
            DefaultTimeout = NoteDatabaseConnectionManager.ConnectionBusyTimeoutMs / 1000,
        }.ToString());
        conn.Open();
        return conn;
    }

    private static string InitializerDdl(string field) => Assert.IsType<string>(
        typeof(NoteSchemaInitializer).GetField(field, BindingFlags.Static | BindingFlags.NonPublic)?.GetRawConstantValue());

    private static void Hook(NoteSchemaInitializer initializer, string name, Delegate callback)
    {
        var property = typeof(NoteSchemaInitializer).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(property);
        property!.SetValue(initializer, callback);
    }

    private static string Id(int i) => "00000000-0000-0000-0000-" + i.ToString("D12", CultureInfo.InvariantCulture);
    private static string? Ticker(int i) => i % 13 == 0 ? null
        : i % 37 == 0 ? "7203.t" : FormattableString.Invariant($"s{i % 37:D2}");
    private static string Body(int i) => FormattableString.Invariant($"row:{i:D6} ＦＯＯ \uFEFF\u200B e\u0301")
        + (i % 7 == 0 ? " alphachron" : "") + (i % 3 == 0 ? " xy" : "") + (i % 4 == 0 ? " #Earnings" : "");
    private static DateTime Created(int i) => Start.AddMinutes(i / 4);
    private static string Iso(DateTime time) => time.ToString("o", CultureInfo.InvariantCulture);
    private static bool Deleted(int i) => i % 10 == 0;
    private static bool Pinned(int i) => i % 11 == 0;
    private static bool Reply(int i) => i % 17 == 0;
    private static DateTime? Catalyst(int i) => i % 45 == 0 ? Start.Date.AddDays(i % 16) : null;

    private static void HistoricalSchema(SqliteConnection connection, int version)
    {
        string[] columns = InitializerDdl("CreateNotesTableSql").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var removed = new HashSet<string>(StringComparer.Ordinal)
        {
            "NormalizedBody", "CanonicalTicker", "CreatedAtUtcTicks", "UpdatedAtUtcTicks",
        };
        if (version < 3) removed.Add("CatalystDate");
        if (version < 2) { removed.Add("QuotedNoteId"); removed.Add("ParentNoteId"); }
        var kept = columns.Where(line => !removed.Contains(line.Trim().Split(' ')[0])).ToList();
        int end = kept.FindIndex(line => line.Trim() == ");");
        kept[end - 1] = kept[end - 1].TrimEnd(',');
        Execute(connection, string.Join('\n', kept));
        foreach (string ddl in new[] { "CreateAttachmentsTableSql", "CreateNotesRelatedTickerIndexSql", "CreateNotesCreatedAtIndexSql" })
            Execute(connection, InitializerDdl(ddl));
        if (version >= 2)
            foreach (string ddl in new[] { "CreateNotesQuotedNoteIdIndexSql", "CreateNotesParentNoteIdIndexSql" })
                Execute(connection, InitializerDdl(ddl));
        if (version >= 3) Execute(connection, InitializerDdl("CreateNotesCatalystDateIndexSql"));
        if (version >= 4)
            foreach (string ddl in new[] { "CreateExternalChangesTableSql", "CreateExternalChangesNoteIdIndexSql", "CreateExternalChangesPendingIndexSql" })
                Execute(connection, InitializerDdl(ddl));
        Execute(connection, FormattableString.Invariant($"PRAGMA user_version = {version};"));
    }

    private const string OriginalNoteColumns =
        "Id,Body,CreatedAt,UpdatedAt,ChartAnchorDate,ChartTimeframe,RelatedTicker,HashtagsJson,AttachmentIdsJson,LinkUrlsJson,IsPinned,IsDeleted,QuotedNoteId,ParentNoteId,CatalystDate";

    private static void SeedRows(SqliteConnection connection, int count, int version)
    {
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        string names = version == 4 ? OriginalNoteColumns : "Id,Body,CreatedAt,UpdatedAt,RelatedTicker,IsPinned,IsDeleted";
        string[] fields = names.Split(',');
        cmd.CommandText = $"INSERT INTO Notes ({names}) VALUES ({string.Join(',', fields.Select(n => "$" + n))});";
        foreach (string key in fields)
            cmd.Parameters.Add("$" + key, key is "ChartTimeframe" or "IsPinned" or "IsDeleted" ? SqliteType.Integer : SqliteType.Text);
        void Set(string key, object? val) => cmd.Parameters["$" + key].Value = val ?? DBNull.Value;
        for (int i = 1; i <= count; i++)
        {
            Set("Id", Id(i)); Set("Body", Body(i)); Set("CreatedAt", Iso(Created(i)));
            Set("UpdatedAt", Iso(Created(i).AddSeconds(1))); Set("RelatedTicker", Ticker(i));
            Set("IsPinned", Pinned(i)); Set("IsDeleted", Deleted(i));
            if (version == 4)
            {
                Set("ChartAnchorDate", i % 19 == 0 ? Iso(Start.Date) : null);
                Set("ChartTimeframe", i % 19 == 0 ? 0 : null);
                Set("HashtagsJson", i % 4 == 0 ? "[\"Earnings\"]" : "[]");
                Set("AttachmentIdsJson", i % 16 == 0 ? "[\"" + Attachment.ToString("D") + "\"]" : "[]");
                Set("LinkUrlsJson", i % 23 == 0 ? "[\"https://example.invalid/synthetic\"]" : "[]");
                Set("QuotedNoteId", i % 31 == 0 ? Id(i - 2) : null);
                Set("ParentNoteId", Reply(i) ? Id(i - 1) : null);
                Set("CatalystDate", Catalyst(i) is DateTime catalyst ? Iso(catalyst) : null);
            }
            cmd.ExecuteNonQuery();
        }
        if (version == 4)
        {
            using var attach = connection.CreateCommand();
            attach.Transaction = tx;
            attach.CommandText = """
                INSERT INTO Attachments VALUES ($id,'synthetic.bin','synthetic.bin','application/octet-stream',0,0,4,$date);
                """;
            attach.Parameters.AddWithValue("$id", Attachment.ToString("D"));
            attach.Parameters.AddWithValue("$date", Iso(Start));
            attach.ExecuteNonQuery();
            SeedJournal(connection, tx);
        }
        tx.Commit();
    }

    private static void SeedJournal(SqliteConnection connection, SqliteTransaction tx)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO NoteExternalChanges(NoteId,Operation,ClientName,ChangedAt,RowBeforeJson,IsApplied)
            VALUES ($id,$op,'ndb09-fixture',$time,$previous,$applied);
            """;
        foreach (string key in new[] { "$id", "$op", "$time", "$previous", "$applied" }) cmd.Parameters.AddWithValue(key, DBNull.Value);
        for (int i = 1; i <= JournalRows; i++)
        {
            cmd.Parameters["$id"].Value = Id(i);
            cmd.Parameters["$op"].Value = (i % 3) switch { 0 => "create", 1 => "update", _ => "delete" };
            cmd.Parameters["$time"].Value = i % 12 == 0 ? Iso(Cutoff) : i % 12 == 1 ? "malformed" : Iso(Cutoff.AddDays(i % 4 == 0 ? 5 : -5));
            cmd.Parameters["$previous"].Value = i % 3 == 0 ? DBNull.Value : "{\"fixture\":true}";
            cmd.Parameters["$applied"].Value = i % 5 == 0 ? 0 : 1;
            cmd.ExecuteNonQuery();
        }
    }

    [Fact]
    public void NDB09_Migration()
    {
        if (OpenCase("migration") is not string dir) return;
        Save(dir, "process-start.json", ProcessFacts());
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var smaller = new List<object>();
        for (int version = 0; version <= 3; version++)
        {
            string small = Directory.CreateDirectory(Path.Combine(dir, "v" + version)).FullName;
            if (version > 0)
            {
                using var old = Open(Db(small), writable: true);
                HistoricalSchema(old, version);
                SeedRows(old, 7, version);
            }
            var (success, metric) = Measure(() =>
            {
                new NoteSchemaInitializer(Manager(small)).InitializeAsync(deadline.Token).GetAwaiter().GetResult();
                return true;
            });
            Assert.True(success);
            using var upgradedSmall = Open(Db(small));
            Assert.Equal("5", Read(upgradedSmall, "PRAGMA user_version;")[0][0]);
            Assert.Equal(version == 0 ? "0" : "7", Read(upgradedSmall, "SELECT count(*) FROM Notes;")[0][0]);
            if (version != 0)
            {
                Assert.Equal(Enumerable.Range(1, 7).Select(Id), Read(upgradedSmall, "SELECT Id FROM Notes ORDER BY Id;").Select(x => x[0]));
                Assert.Equal(Enumerable.Range(1, 7).Select(Body), Read(upgradedSmall, "SELECT Body FROM Notes ORDER BY Id;").Select(x => x[0]));
            }
            smaller.Add(new { From = version, To = 5, Notes = version == 0 ? 0 : 7, Metric = metric, Classification = "PASS" });
        }

        var manager = Manager(dir);
        string[] before;
        string?[][] equivalentV4;
        Metric checkpoint;
        using (var old = manager.OpenConnectionAsync(deadline.Token).GetAwaiter().GetResult())
        {
            HistoricalSchema(old, 4);
            SeedRows(old, Rows, 4);
            before = LogicalHashes(old);
            equivalentV4 = Read(old, """
                SELECT Id,Body FROM Notes
                WHERE IsDeleted=0 ORDER BY CreatedAt DESC,Id DESC LIMIT $limit;
                """, ("$limit", Page));
            var check = Measure(() => Read(old, "PRAGMA wal_checkpoint(TRUNCATE);"));
            Assert.Equal("0", check.Value[0][0]);
            checkpoint = check.Metric;
        }
        string v4Sha = FileHash(Db(dir));
        var events = new Dictionary<string, double>(StringComparer.Ordinal);
        long origin = Stopwatch.GetTimestamp();
        void Mark(string name) => events.TryAdd(name, Stopwatch.GetElapsedTime(origin).TotalMilliseconds);
        void Trace(object state, string sql)
        {
            string statement = sql.TrimStart();
            if (statement.StartsWith("SELECT Id, Body, RelatedTicker, CreatedAt, UpdatedAt FROM Notes", StringComparison.Ordinal))
                Mark("BackfillBegin");
            else if (statement.StartsWith("INSERT INTO NotesFts(NotesFts) VALUES('rebuild')", StringComparison.Ordinal))
                Mark("BackfillEnd_FtsRebuildBegin");
            else if (statement.StartsWith("CREATE TRIGGER IF NOT EXISTS Notes_AfterInsert_NotesFts", StringComparison.Ordinal))
                Mark("FtsRebuildEnd");
            else if (statement.StartsWith("CREATE INDEX " + ActiveIndex, StringComparison.Ordinal))
                Mark("OptionalDdlBegin");
            else if (statement.StartsWith("VACUUM", StringComparison.OrdinalIgnoreCase))
                Mark("VacuumBegin");
        }
        var initializer = new NoteSchemaInitializer(manager);
        Hook(initializer, "MigrationCheckpointAsync", (Func<string, SqliteConnection, CancellationToken, Task>)((stage, connection, _) =>
        {
            Mark(stage);
            if (stage == "BeforeMigration")
                raw.sqlite3_trace(connection.Handle, (strdelegate_trace)Trace, null);
            return Task.CompletedTask;
        }));
        Hook(initializer, "BeforeChronologicalIndexCommitAsync", (Func<CancellationToken, Task>)(_ =>
        {
            Mark("OptionalDdlEnd_BeforeCommit");
            return Task.CompletedTask;
        }));
        var (_, migration) = Measure(() => { initializer.InitializeAsync(deadline.Token).GetAwaiter().GetResult(); return true; });
        Mark("Returned");
        string backup = Assert.Single(Directory.GetFiles(dir, "notes.db.v4.*.bak"));
        using (var saved = Open(backup))
        {
            Assert.Equal("4", Read(saved, "PRAGMA user_version;")[0][0]);
            Assert.Equal(new[] { "ok" }, Read(saved, "PRAGMA quick_check;").Select(r => r[0]));
            Assert.Equal(before, LogicalHashes(saved));
        }

        using var upgraded = Open(Db(dir));
        Assert.Equal("5", Read(upgraded, "PRAGMA user_version;")[0][0]);
        Assert.Equal("100000", Read(upgraded, "SELECT count(*) FROM Notes;")[0][0]);
        Assert.Equal(before, LogicalHashes(upgraded));
        VerifyDerived(upgraded);
        var query = new NoteQueryService(new ReadOnlyNoteConnectionFactory(Db(dir)));
        var v5 = query.QueryPageAsync(new NoteQueryCriteria
        {
            ContextMode = NoteContextMode.FlatOnly, SortOrder = NoteQuerySortOrder.NewestFirst, PageSize = Page
        }, deadline.Token).GetAwaiter().GetResult();
        Assert.Equal(equivalentV4.Select(r => r[0]), v5.Items.Select(n => n.Id.ToString("D")));
        Assert.Equal(equivalentV4.Select(r => r[1]), v5.Items.Select(n => n.Body));
        Assert.True(new SqliteNoteStatusSource(Db(dir)).GetStatusAsync(deadline.Token).GetAwaiter().GetResult().ChronologicalIndexesReady);
        double Stage(string start, string end) => events[end] - events[start];
        var outcome = new
        {
            Process = ProcessFacts(),
            Fixture = new { Count = Rows, Seed = "integer sequence 1..100000, exact repeatable generated IDs", Active = 90_000, Deleted = 10_000,
                TicksTied = "i / 4", Tickers = "37 buckets, every 13th null, 7203.t alias in bucket zero", Long = "i % 7 = 0",
                Short = "i % 3 = 0", Hashtag = "i % 4 = 0", AttachmentReferences = Rows / 16, JournalRows },
            SmallMigrations = smaller, SQLite = Read(upgraded, "SELECT sqlite_version(), sqlite_source_id();"),
            V4MainSha256Before = v4Sha, BackupSha256 = FileHash(backup), BackupBytes = new FileInfo(backup).Length,
            BeforeAndAfterLogicalHashes = before, EquivalentDomain = "active flat newest, no text, normalized UTC timestamp ties; no universal legacy text equality",
            OrderedEquivalentIds = v5.Items.Select(n => n.Id), Checkpoint = checkpoint, FullInitialize = migration, MilestonesMs = events,
            StagesMs = new
            {
                BackupPreparation = Stage("BeforeBackup", "Backup"),
                BackupApi = Stage("Backup", "BeforeBackupVerification"),
                BackupVerification = Stage("BeforeBackupVerification", "BeforeBackupPublish"),
                BackupPublicationToMigrationStart = Stage("BeforeBackupPublish", "BeforeMigration"),
                MandatoryMigrationToCommit = Stage("BeforeMigration", "BeforeCommit"),
                BackfillWallWithTrace = Stage("BackfillBegin", "BackfillEnd_FtsRebuildBegin"),
                FtsRebuildWallWithTrace = Stage("BackfillEnd_FtsRebuildBegin", "FtsRebuildEnd"),
                OptionalIndexDdlWallWithTrace = Stage("OptionalDdlBegin", "OptionalDdlEnd_BeforeCommit"),
                OptionalCommitAndReturn = Stage("OptionalDdlEnd_BeforeCommit", "Returned"),
            },
            Attribution = "BackupApi contains the native backup call plus boundary bookkeeping; SQL trace windows include native, managed, and callback overhead; no invented SQLite-internal or physical cache timing.",
            Classification = "PASS"
        };
        Save(dir, "migration.json", outcome);
        output.WriteLine($"NDB09 migration: {Rows} v4 rows preserved, {migration.ElapsedMs:F3} ms instrumented initializer.");
    }

    private static string[] LogicalHashes(SqliteConnection connection) =>
    [
        Digest(connection, $"SELECT {OriginalNoteColumns} FROM Notes ORDER BY Id;"),
        Digest(connection, "SELECT * FROM Attachments ORDER BY Id;"),
        Digest(connection, "SELECT * FROM NoteExternalChanges ORDER BY Seq;"),
    ];

    private static void VerifyDerived(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT n.Id,n.Body,n.RelatedTicker,n.CreatedAt,n.UpdatedAt,n.NormalizedBody,n.CanonicalTicker,
                   n.CreatedAtUtcTicks,n.UpdatedAtUtcTicks, h.NormalizedTag
            FROM Notes n LEFT JOIN NoteHashtags h ON h.NoteId = n.Id ORDER BY n.Id;
            """;
        using var reader = cmd.ExecuteReader();
        int seen = 0;
        while (reader.Read())
        {
            ++seen;
            Assert.Equal(Id(seen), reader.GetString(0));
            string body = reader.GetString(1);
            Assert.Equal(NoteRowCodec.NormalizeBody(body), reader.GetString(5));
            Assert.Equal(NoteRowCodec.CanonicalizeTicker(reader.IsDBNull(2) ? null : reader.GetString(2)),
                reader.IsDBNull(6) ? null : reader.GetString(6));
            Assert.Equal(NoteRowCodec.ToUtcTicks(NoteRowCodec.DeserializeDateTime(reader.GetString(3))), reader.GetInt64(7));
            Assert.Equal(NoteRowCodec.ToUtcTicks(NoteRowCodec.DeserializeDateTime(reader.GetString(4))), reader.GetInt64(8));
            Assert.Equal(NoteRowCodec.ExtractDistinctNormalizedTags(body).SingleOrDefault(), reader.IsDBNull(9) ? null : reader.GetString(9));
        }
        Assert.Equal(Rows, seen);
    }

    private sealed record Result(string[] Ids, string[] Descendants, string[] Values, bool? Truncated = null,
        bool? More = null, long? Total = null, NoteQueryCursor Cursor = null);
    private sealed record Shape(string Name, object Input, Func<NoteQueryService, Result> Run, string[] ExpectedIds);
    private static Result PageResult(NotePageResult page) => new(
        page.Items.Select(n => n.Id.ToString("D")).ToArray(),
        page.Descendants.Select(n => n.Id.ToString("D")).ToArray(), [],
        page.IsSearchTruncated, page.HasMore, page.TotalMatchedCount, page.NextCursor);

    private static string ProjectionId(NoteLatestBodyProjection projection)
    {
        int i = int.Parse(projection.Body.AsSpan("row:".Length, 6), CultureInfo.InvariantCulture);
        Assert.Equal(Body(i), projection.Body);
        Assert.Equal(Created(i).Ticks, projection.CreatedAtUtcTicks);
        Assert.Equal(NoteRowCodec.CanonicalizeTicker(Ticker(i)), projection.CanonicalTicker);
        return Id(i);
    }

    private static string[] ModelIds(IEnumerable<int> rows) => rows.Select(Id).ToArray();
    private static IEnumerable<int> Latest(IEnumerable<int> rows) => rows.OrderByDescending(Created).ThenByDescending(i => i);
    private static IEnumerable<int> PinnedNewest(IEnumerable<int> rows) => rows.OrderByDescending(Pinned).ThenByDescending(Created).ThenByDescending(i => i);

    private static List<Shape> MakeShapes(CancellationToken ct)
    {
        int[] active = Enumerable.Range(1, Rows).Where(i => !Deleted(i)).ToArray();
        int[] newest = Latest(active).ToArray();
        var shapes = new List<Shape>();
        void AddPage(string name, NoteQueryCriteria criteria, IEnumerable<int> expected) =>
            shapes.Add(new(name, criteria, service => PageResult(service.QueryPageAsync(criteria, ct).GetAwaiter().GetResult()),
                ModelIds(expected.Take(Page))));
        var flat = new NoteQueryCriteria { PageSize = Page, ContextMode = NoteContextMode.FlatOnly, SortOrder = NoteQuerySortOrder.NewestFirst };
        var root = flat with { ContextMode = NoteContextMode.TimelineRootsWithDescendants };
        AddPage("root-pinned", root with { SortOrder = NoteQuerySortOrder.PinnedThenNewest }, PinnedNewest(active.Where(i => !Reply(i))));
        AddPage("root-newest", root, newest.Where(i => !Reply(i)));
        AddPage("flat-pinned", flat with { SortOrder = NoteQuerySortOrder.PinnedThenNewest }, PinnedNewest(active));
        AddPage("flat-newest", flat, newest);
        int tickerRow = newest.First(i => NoteRowCodec.CanonicalizeTicker(Ticker(i)) == BatchTickers[0]);
        shapes.Add(new("ticker-latest", new { Ticker = BatchTickers[0] }, service =>
        {
            var result = service.GetLatestBodyForTickerAsync(BatchTickers[0], ct).GetAwaiter().GetResult();
            Assert.NotNull(result);
            return new([ProjectionId(result!)], [], [result!.CanonicalTicker, result.Body]);
        }, [Id(tickerRow)]));
        shapes.Add(new("batch-latest", new { Tickers = BatchTickers }, service =>
        {
            var result = service.GetLatestBodiesByTickerAsync(BatchTickers, ct).GetAwaiter().GetResult();
            Assert.False(result.ContainsKey("ABSENT"));
            // The API is a dictionary; the caller's declared ticker order is used only for evidence.
            NoteLatestBodyProjection[] ordered = BatchTickers.Where(result.ContainsKey).Select(k => result[k]).ToArray();
            return new(ordered.Select(ProjectionId).ToArray(), [], ordered.Select(x => x.CanonicalTicker).ToArray());
        }, BatchTickers.Take(3).Select(t => Id(newest.First(i => NoteRowCodec.CanonicalizeTicker(Ticker(i)) == t))).ToArray()));
        AddPage("fts", flat with { NormalizedSearchTerms = ImmutableArray.Create("alphachron") }, newest.Where(i => i % 7 == 0));
        AddPage("short-substring", flat with
        {
            NormalizedSearchTerms = ImmutableArray.Create("xy"), ShortKeywordScanRowLimit = NoteQueryService.DefaultShortKeywordScanRowLimit
        }, newest.Take(NoteQueryService.DefaultShortKeywordScanRowLimit).Where(i => i % 3 == 0));
        AddPage("hashtag", flat with { NormalizedHashtag = "earnings" }, newest.Where(i => i % 4 == 0));
        var catalyst = new CatalystQueryCriteria(null, DateOnly.FromDateTime(Start), DateOnly.FromDateTime(Start.AddDays(7)));
        shapes.Add(new("catalyst", catalyst, service => new(service.GetUpcomingCatalystsAsync(catalyst, ct).GetAwaiter().GetResult()
            .Select(n => n.Id.ToString("D")).ToArray(), [], []),
            ModelIds(active.Where(i => Catalyst(i) is DateTime d && DateOnly.FromDateTime(d) <= catalyst.ToDateInclusive)
                .OrderBy(Catalyst).ThenByDescending(Created).ThenByDescending(i => i))));
        return shapes;
    }

    private sealed record NativeStatement(string Sql, string ExpandedSql, string[] ParameterNames);
    private sealed class QueryFactory(string file, bool pool = false, List<NativeStatement> trace = null) : INoteReadConnectionFactory
    {
        public List<long> Handles { get; } = [];
        public ValueTask<NoteReadConnectionLease> AcquireAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            SqliteConnection conn = Open(file, pool: pool);
            try
            {
                if (trace is not null)
                    conn.Handle.enable_sqlite3_next_stmt(true);
                Handles.Add(conn.Handle.DangerousGetHandle().ToInt64());
                Execute(conn, $"PRAGMA busy_timeout = {NoteDatabaseConnectionManager.ConnectionBusyTimeoutMs};");
                long version = long.Parse(Read(conn, "PRAGMA user_version;")[0][0], CultureInfo.InvariantCulture);
                if (trace is not null)
                    raw.sqlite3_trace(conn.Handle, (strdelegate_trace)((_, expanded) => Capture(conn.Handle, expanded, trace)), null);
                return ValueTask.FromResult(new NoteReadConnectionLease(conn, version, false, false));
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }

        private static void Capture(sqlite3 handle, string expanded, List<NativeStatement> trace)
        {
            if (expanded.TrimStart().StartsWith("--", StringComparison.Ordinal))
            {
                trace.Add(new(expanded, expanded, [])); // Virtual-table internals; not separately replayed.
                return;
            }
            try
            {
                var stmt = raw.sqlite3_next_stmt(handle, null);
                while (stmt is not null && !stmt.IsInvalid && raw.sqlite3_stmt_busy(stmt) == 0)
                    stmt = raw.sqlite3_next_stmt(handle, stmt);
                if (stmt is not null && !stmt.IsInvalid)
                {
                    int count = raw.sqlite3_bind_parameter_count(stmt);
                    var names = new string[count];
                    for (int i = 0; i < count; i++)
                        names[i] = raw.sqlite3_bind_parameter_name(stmt, i + 1).utf8_to_string();
                    trace.Add(new(raw.sqlite3_sql(stmt).utf8_to_string(), expanded, names));
                    return;
                }
            }
            catch (KeyNotFoundException)
            {
                // FTS creates some prepared statements inside native prepare. They have no SQLitePCLRaw
                // wrapper to enumerate; the legacy trace still supplies the SQL with its bound values.
            }
            trace.Add(new(expanded, expanded, []));
        }
    }

    private static object[] Plans(SqliteConnection connection, IEnumerable<NativeStatement> trace) =>
        trace.Where(s => s.ExpandedSql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
            || s.ExpandedSql.TrimStart().StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
            .Select(s => (object)new { s.Sql, s.ExpandedSql, s.ParameterNames, QueryPlan = Read(connection, "EXPLAIN QUERY PLAN " + s.ExpandedSql) })
            .ToArray();

    private static void AssertSame(Result expected, Result actual)
    {
        Assert.Equal(expected.Ids, actual.Ids);
        Assert.Equal(expected.Descendants, actual.Descendants);
        Assert.Equal(expected.Values, actual.Values);
        Assert.Equal((expected.Truncated, expected.More, expected.Total, expected.Cursor),
            (actual.Truncated, actual.More, actual.Total, actual.Cursor));
    }

    [Fact]
    public void NDB09_QueryShapes()
    {
        if (OpenCase("queries") is not string dir) return;
        Save(dir, "process-start.json", ProcessFacts());
        string file = Db(Path.Combine(Directory.GetParent(dir)!.FullName, "migration"));
        Assert.True(File.Exists(file), "Run the designated migration process before its read-only query consumer.");
        string before = FileHash(file);
        string? prior = Environment.GetEnvironmentVariable(PriorQueryKey);
        if (!string.IsNullOrWhiteSpace(prior))
        {
            string sessionRoot = Directory.GetParent(dir)!.Parent!.Parent!.FullName + Path.DirectorySeparatorChar;
            Assert.True(Path.GetFullPath(prior).StartsWith(sessionRoot, StringComparison.OrdinalIgnoreCase));
            Assert.True((File.GetAttributes(prior) & FileAttributes.ReparsePoint) == 0);
            using var priorFixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(prior, "fixture.json")));
            Assert.Equal(before, priorFixture.RootElement.GetProperty("DatabaseSha256").GetString());
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var shapes = MakeShapes(deadline.Token);
        Assert.Equal(10, shapes.Count);
        var warmFactory = new QueryFactory(file, pool: true);
        var warm = new NoteQueryService(warmFactory);
        using var evidenceConn = Open(file);
        string?[][] bytes;
        string? bytesLimitation = null;
        try
        {
            bytes = Read(evidenceConn, """
                SELECT name, sum(pgsize), count(*) FROM dbstat
                WHERE name IN (SELECT name FROM sqlite_schema WHERE type='index' UNION SELECT name FROM sqlite_schema WHERE name LIKE 'NotesFts%')
                GROUP BY name ORDER BY name;
                """);
        }
        catch (SqliteException ex) when (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            bytes = [];
            bytesLimitation = "UNVERIFIED: native SQLite build has no dbstat module.";
        }
        Save(dir, "fixture.json", new
        {
            DatabaseSha256 = before, SQLite = Read(evidenceConn, "SELECT sqlite_version(), sqlite_source_id();"),
            Pragmas = new[] { "user_version", "journal_mode", "automatic_index", "cache_size", "temp_store", "synchronous", "page_size" }
                .ToDictionary(p => p, p => Read(evidenceConn, "PRAGMA " + p + ";")),
            Ddl = Read(evidenceConn, "SELECT name,sql FROM sqlite_schema WHERE type='index' ORDER BY name;"),
            IndexBytes = bytes, IndexBytesLimit = bytesLimitation, IndexByteDefinition = "dbstat sum(pgsize) for each index or FTS backing b-tree; not WAL bytes", DatabaseBytes = new FileInfo(file).Length,
        });
        var retained = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Shape shape in shapes)
        {
            string? earlier = string.IsNullOrWhiteSpace(prior) ? null : Path.Combine(prior, shape.Name + ".json");
            if (earlier is not null && File.Exists(earlier))
            {
                using var evidence = JsonDocument.Parse(File.ReadAllText(earlier));
                Assert.Equal("PASS", evidence.RootElement.GetProperty("Classification").GetString());
                Assert.Equal(shape.ExpectedIds, evidence.RootElement.GetProperty("Actual").GetProperty("Ids")
                    .EnumerateArray().Select(x => x.GetString()));
                retained.Add(shape.Name, earlier);
                output.WriteLine($"NDB09 {shape.Name}: kept earlier complete PASS; no repeated measurement.");
                continue;
            }
            var cold = Measure(() => shape.Run(new NoteQueryService(new ReadOnlyNoteConnectionFactory(file))));
            Assert.Equal(shape.ExpectedIds, cold.Value.Ids);
            var prime = shape.Run(warm); // Not timed; touches the same SQLite pooled handle before warm samples.
            AssertSame(cold.Value, prime);
            var warmMetrics = new List<Metric>(WarmSamples);
            for (int i = 0; i < WarmSamples; i++)
            {
                var sample = Measure(() => shape.Run(warm));
                AssertSame(cold.Value, sample.Value);
                warmMetrics.Add(sample.Metric);
            }
            var trace = new List<NativeStatement>();
            var traced = shape.Run(new NoteQueryService(new QueryFactory(file, trace: trace)));
            AssertSame(cold.Value, traced);
            var plan = Plans(evidenceConn, trace);
            Assert.NotEmpty(plan);
            Save(dir, shape.Name + ".json", new
            {
                shape.Name, shape.Input, shape.ExpectedIds, Actual = cold.Value, Classification = "PASS",
                Cold = cold.Metric, Warm = warmMetrics, ExpandedAndOriginalStatements = trace, QueryPlans = plan,
                ColdDefinition = "unpooled new read-only SQLite connection, first call for this shape; process/JIT and OS filesystem cache not reset",
                WarmDefinition = "three timed calls after an untimed priming read, using the same tested read-only pool",
                TraceNote = "Exact expanded SQL contains bound values. When the native active statement is exposed, the corresponding parameterized SQL and names are also saved; timings exclude trace callbacks and EXPLAIN.",
            });
            output.WriteLine($"NDB09 {shape.Name}: PASS, ordered rows={cold.Value.Ids.Length}, cold={cold.Metric.ElapsedMs:F3} ms.");
        }
        Assert.Single(warmFactory.Handles.Distinct());
        Assert.Equal(before, FileHash(file));
        Save(dir, "query-summary.json", new { Shapes = shapes.Select(s => s.Name), Process = ProcessFacts(),
            WarmNativeHandleCount = warmFactory.Handles.Distinct().Count(), MainAfterSha256 = FileHash(file), RetainedWithoutRemeasurement = retained });
        VerifyNt03(dir);
    }

    private static void VerifyNt03(string dir)
    {
        string historical = Directory.CreateDirectory(Path.Combine(dir, "nt03-seven-rows")).FullName;
        var manager = Manager(historical);
        new NoteSchemaInitializer(manager).InitializeAsync().GetAwaiter().GetResult();
        var repo = new NoteRepository(manager);
        var time = new DateTime(2026, 9, 1, 1, 0, 0, DateTimeKind.Utc);
        Note Make(int id, string body, int days, string ticker = null, bool pinned = false, bool deleted = false, int parent = 0)
            => new(Guid.Parse(Id(id)), body, time.AddDays(days), time.AddDays(days))
            {
                RelatedTicker = ticker, IsPinned = pinned, IsDeleted = deleted, ParentNoteId = parent == 0 ? null : Guid.Parse(Id(parent))
            };
        foreach (Note n in new[]
        {
            Make(1, "older pinned NVDA", -1, "NVDA", pinned: true), Make(2, "pinned without a ticker", 0, pinned: true),
            Make(3, "different ticker", 1, "MSFT"), Make(4, "reply without a ticker", 2, parent: 1),
            Make(5, "earlier id at newest timestamp", 3, "NVDA"), Make(6, "newest active NVDA", 3, "NVDA"),
            Make(7, "newer deleted NVDA", 4, "NVDA", deleted: true),
        })
            repo.CreateAsync(n).GetAwaiter().GetResult();
        using var conn = manager.OpenConnectionAsync().GetAwaiter().GetResult();
        string active = Read(conn, "SELECT sql FROM sqlite_schema WHERE name=$name;", ("$name", ActiveIndex))[0][0];
        string ticker = Read(conn, "SELECT sql FROM sqlite_schema WHERE name=$name;", ("$name", TickerIndex))[0][0];
        var queries = new (string Sql, (string Name, object Value)[] Args)[]
        {
            ("SELECT * FROM Notes n WHERE n.IsDeleted = 0 ORDER BY n.CreatedAtUtcTicks DESC, n.Id DESC LIMIT $limit;", [("$limit", 2)]),
            ("SELECT * FROM Notes n WHERE n.IsDeleted = 0 AND (n.CreatedAtUtcTicks < $cursorTicks OR (n.CreatedAtUtcTicks = $cursorTicks AND n.Id < $cursorId)) ORDER BY n.CreatedAtUtcTicks DESC, n.Id DESC LIMIT $limit;",
                [("$limit", 2), ("$cursorTicks", time.AddDays(3).Ticks), ("$cursorId", Id(6))]),
            ("SELECT CanonicalTicker, Body, CreatedAtUtcTicks FROM Notes WHERE CanonicalTicker = $ticker AND IsDeleted = 0 ORDER BY CreatedAtUtcTicks DESC, Id DESC LIMIT 1;", [("$ticker", "NVDA")])
        };
        var shipped = Capture();
        Execute(conn, $"DROP INDEX {ActiveIndex}; DROP INDEX {TickerIndex};"); // Only this labelled seven-row fixture.
        var baseline = Capture();
        Execute(conn, active);
        var activeOnly = Capture();
        Execute(conn, $"DROP INDEX {ActiveIndex}; {ticker};");
        var tickerOnly = Capture();
        Execute(conn, active);
        var both = Capture();
        Assert.Equal(new[] { Id(6), Id(5) }, baseline[0].Rows.Select(row => row[0]));
        Assert.Equal(new[] { Id(5), Id(4) }, baseline[1].Rows.Select(row => row[0]));
        Assert.Equal("newest active NVDA", Assert.Single(baseline[2].Rows)[1]);
        foreach (var stage in new[] { shipped, activeOnly, tickerOnly, both })
            for (int i = 0; i < queries.Length; i++)
                Assert.Equal(JsonSerializer.Serialize(baseline[i].Rows), JsonSerializer.Serialize(stage[i].Rows));
        for (int i = 0; i < queries.Length; i++)
        {
            string index = i < 2 ? ActiveIndex : TickerIndex;
            Assert.True(Sorts(baseline[i].Plan));
            Assert.False(Sorts(both[i].Plan));
            Assert.Contains(both[i].Plan, row => row[3].Contains(index, StringComparison.Ordinal));
            Assert.False(Sorts((i < 2 ? activeOnly : tickerOnly)[i].Plan));
        }
        Save(dir, "nt03-comparison.json", new
        {
            OriginalFixture = "Tests/StockAnalyzer.Core.Tests/Services/Notes/NoteQueryServiceTests.cs::NT03_ChronologicalIndexEvidence_ActualPlansAndResultsDoNotRegress",
            Queries = queries.Select(q => new { q.Sql, Parameters = q.Args.Select(a => new { a.Name, a.Value }) }),
            Baseline = baseline.Select(r => new { r.Rows, r.Plan }), ActiveOnly = activeOnly.Select(r => new { r.Rows, r.Plan }),
            TickerOnly = tickerOnly.Select(r => new { r.Rows, r.Plan }), Both = both.Select(r => new { r.Rows, r.Plan }),
            Shipped = shipped.Select(r => new { r.Rows, r.Plan }), TickerLatestId = Id(6), Classification = "PASS"
        });

        (string?[][] Rows, string?[][] Plan)[] Capture() => queries.Select(q =>
            (Read(conn, q.Sql, q.Args), Read(conn, "EXPLAIN QUERY PLAN " + q.Sql, q.Args))).ToArray();
        static bool Sorts(string?[][] plan) => plan.Any(r => r[3].Contains("ORDER BY", StringComparison.OrdinalIgnoreCase)
            && r[3].Contains("TEMP B-TREE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void NDB09_Journal()
    {
        if (OpenCase("journal") is not string dir) return;
        Save(dir, "process-start.json", ProcessFacts());
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var manager = Manager(dir);
        using (var old = manager.OpenConnectionAsync(deadline.Token).GetAwaiter().GetResult())
        {
            HistoricalSchema(old, 4);
            SeedRows(old, JournalRows, 4);
        }
        new NoteSchemaInitializer(manager).InitializeAsync(deadline.Token).GetAwaiter().GetResult();
        var repo = new NoteRepository(manager);
        var synchronizer = new TickerMetadataNotesCacheSynchronizer(repo, new UserStrategyMetadataRepository(),
            noteQueryService: new NoteQueryService(new ReadOnlyNoteConnectionFactory(Db(dir))));
        var applier = new ExternalNoteChangeApplier(manager, synchronizer);
        // Purge on its deterministic cutoff directly so it is not counted as part of application.
        var purgeMethod = typeof(ExternalNoteChangeApplier).GetMethod("PurgeExpiredAppliedRowsAsync",
            BindingFlags.Instance | BindingFlags.NonPublic, binder: null, [typeof(DateTime), typeof(CancellationToken)], modifiers: null);
        Assert.NotNull(purgeMethod);
        using var evidence = Open(Db(dir));
        const string statusSql = "SELECT Seq,NoteId,Operation,ChangedAt,IsApplied,RowBeforeJson FROM NoteExternalChanges ORDER BY Seq;";
        string?[][] beforePurge = Read(evidence, statusSql);
        bool Expires(string?[] row) => row[4] == "1" && row[2] != "create" && DateTime.TryParse(row[3],
            CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime parsed) && parsed.ToUniversalTime() < Cutoff;
        string?[] expectedExpired = beforePurge.Where(Expires).Select(r => r[0]).ToArray();
        var purge = Measure(() => Assert.IsType<Task<int>>(purgeMethod!.Invoke(applier, [Cutoff, deadline.Token])).GetAwaiter().GetResult());
        string?[][] afterPurge = Read(evidence, statusSql);
        Assert.Equal(expectedExpired.Length, purge.Value);
        Assert.Equal(beforePurge.Where(row => !Expires(row)).Select(r => r[0]), afterPurge.Select(r => r[0]));

        // Independently bound the real apply branch to no-ticker changes with a configured synthetic provider.
        // The branch cannot perform metadata I/O or call Python, so this measures journal marking, not cache writes.
        using (var setup = manager.OpenConnectionAsync(deadline.Token).GetAwaiter().GetResult())
        using (var current = setup.CreateCommand())
        {
            current.CommandText = "UPDATE NoteExternalChanges SET ChangedAt=$recent;";
            current.Parameters.AddWithValue("$recent", Iso(DateTime.UtcNow.AddDays(30)));
            current.ExecuteNonQuery();
        }
        string?[][] beforeApply = Read(evidence, statusSql);
        var priorProvider = UserStrategyMetadataRepository.MarketDataProvider;
        var priorBundles = UserStrategyMetadataRepository.SignalBundlesDirectory;
        var sandbox = Directory.CreateDirectory(Path.Combine(dir, "provider")).FullName;
        using var duck = new DuckDBConnectionManager();
        var settings = Options.Create(new MarketDataSettings
        {
            DailyDataPath = Path.Combine(sandbox, "daily"), WeeklyDataPath = Path.Combine(sandbox, "weekly"),
            MonthlyDataPath = Path.Combine(sandbox, "monthly"), MetadataPath = Path.Combine(sandbox, "metadata"),
            TickerListPath = Path.Combine(sandbox, "tickers.json"), FundamentalsDataPath = Path.Combine(sandbox, "fundamentals"),
        });
        (long Value, Metric Metric) apply;
        try
        {
            UserStrategyMetadataRepository.MarketDataProvider = new ParquetMarketDataProvider(duck, null!, settings);
            UserStrategyMetadataRepository.SignalBundlesDirectory = Path.Combine(sandbox, "bundles");
            apply = Measure(() => applier.ApplyPendingAsync(deadline.Token).GetAwaiter().GetResult());
        }
        finally
        {
            UserStrategyMetadataRepository.MarketDataProvider = priorProvider;
            UserStrategyMetadataRepository.SignalBundlesDirectory = priorBundles;
        }
        string?[][] afterApply = Read(evidence, statusSql);
        Assert.Equal(beforeApply.Where(r => r[4] == "0").Select(r => long.Parse(r[0], CultureInfo.InvariantCulture)).Max(), apply.Value);
        Assert.Equal(beforeApply.Select(r => r[0]), afterApply.Select(r => r[0]));
        Assert.All(afterApply, row => Assert.Equal("1", row[4]));
        Assert.False(Directory.EnumerateFiles(settings.Value.MetadataPath!, "*", SearchOption.AllDirectories).Any());
        Save(dir, "journal.json", new
        {
            Process = ProcessFacts(), CutoffUtc = Cutoff, FixtureRows = JournalRows, BeforePurge = beforePurge, AfterPurge = afterPurge,
            ExpiredExpectedSeq = expectedExpired, Purge = purge.Metric, Purged = purge.Value, BeforeApply = beforeApply, AfterApply = afterApply,
            HighestAppliedPending = apply.Value, Apply = apply.Metric, Classification = "PASS",
            Limitation = "Actual no-ticker journal marking + no-op purge in ApplyPendingAsync; excludes cache read/write and separate cold DuckDB or network work. Purge measured separately at deterministic cutoff with old applied non-create, equal/new, malformed, pending and create rows."
        });
        output.WriteLine($"NDB09 journal: purge {purge.Value}, apply seq={apply.Value}; no Parquet cache writes by construction.");
    }
}
