#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.Services.Notes;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

[Collection("UserStrategyMetadataRepository MarketDataProvider")]
public sealed class ParquetMetadataUnknownColumnPreservationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_meta_unknown_" + Guid.NewGuid().ToString("N"));
    private readonly string _dailyDir;
    private readonly string _metadataDir;
    private readonly DuckDBConnectionManager _db = new(NullLogger<DuckDBConnectionManager>.Instance);
    private readonly ParquetMarketDataProvider? _previousRepoProvider = UserStrategyMetadataRepository.MarketDataProvider;
    private readonly string? _previousSignalsDir = UserStrategyMetadataRepository.SignalBundlesDirectory;

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public ParquetMetadataUnknownColumnPreservationTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
        _dailyDir = Path.Combine(_root, "Daily");
        _metadataDir = Path.Combine(_root, "Metadata");
        Directory.CreateDirectory(_dailyDir);
        Directory.CreateDirectory(_metadataDir);
    }

    public void Dispose()
    {
        UserStrategyMetadataRepository.MarketDataProvider = _previousRepoProvider;
        UserStrategyMetadataRepository.SignalBundlesDirectory = _previousSignalsDir;
        _db.Dispose();
        try { Directory.Delete(_root, true); } catch { /* best-effort cleanup */ }
    }

    private ParquetMarketDataProvider CreateProvider(StockAnalyzer.Core.Common.IDataStorageState? dataStorageState = null)
    {
        var settings = Options.Create(new MarketDataSettings
        {
            DailyDataPath = _dailyDir,
            WeeklyDataPath = Path.Combine(_root, "Weekly"),
            MonthlyDataPath = Path.Combine(_root, "Monthly"),
            MetadataPath = _metadataDir,
            TickerListPath = Path.Combine(_root, "tickers.json"),
        });
        return new ParquetMarketDataProvider(_db, new Mock<IPythonService>().Object, settings, NullLogger<ParquetMarketDataProvider>.Instance, dataStorageState);
    }

    private static void ExecuteDuckDbCopy(string path, string selectSql, params object?[] parameters)
    {
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"COPY ({selectSql}) TO '{ParquetMarketDataProvider.FormatDuckDbPath(path)}' (FORMAT PARQUET)";
        foreach (object? value in parameters)
        {
            var p = cmd.CreateParameter();
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }

        cmd.ExecuteNonQuery();
    }

    private static (Dictionary<string, string> Types, Dictionary<string, object?> Values, int RowCount) ReadParquetRowAndSchema(string path)
    {
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT * FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(path)}')";
        using var reader = cmd.ExecuteReader();

        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < reader.FieldCount; i++)
        {
            string colName = reader.GetName(i);
            types[colName] = reader.GetDataTypeName(i);
        }

        int rowCount = 0;
        while (reader.Read())
        {
            rowCount++;
            if (rowCount == 1)
            {
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    string colName = reader.GetName(i);
                    values[colName] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
            }
        }

        return (types, values, rowCount);
    }

    private static (string Sha, long Length, long Modified, long Created) Snapshot(string path) =>
        (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))),
         new FileInfo(path).Length, File.GetLastWriteTimeUtc(path).Ticks, File.GetCreationTimeUtc(path).Ticks);

    private string Fingerprint(string path)
    {
        var (sha, length, modified, created) = Snapshot(path);
        return $"{Path.GetFileName(path)}|{sha}|bytes={length}|mtimeUtcTicks={modified}|ctimeUtcTicks={created}";
    }

    private static Dictionary<string,string> DeclaredTypes(string path)
    {
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var query = conn.CreateCommand();
        query.CommandText = $"DESCRIBE SELECT * FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(path)}')";
        using var reader = query.ExecuteReader();
        var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) result.Add(reader.GetString(0), reader.GetString(1));
        return result;
    }

    // A barrier event in the same directory drains the OS event stream without sleeping.
    private static async Task AssertNoFileEventsAsync(string directory, Func<Task> action)
    {
        using var watcher = new FileSystemWatcher(directory) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string barrier = Guid.NewGuid().ToString("N") + ".barrier";
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Record(object _, FileSystemEventArgs e)
        {
            if (e.Name == barrier) { if (e.ChangeType == WatcherChangeTypes.Created) done.TrySetResult(); }
            else events.Enqueue($"{e.ChangeType}: {e.Name}");
        }
        watcher.Created += Record; watcher.Deleted += Record; watcher.Changed += Record;
        watcher.Renamed += (sender, e) => Record(sender, e);
        watcher.Error += (_, e) => done.TrySetException(e.GetException());
        watcher.EnableRaisingEvents = true;
        await action();
        string path = Path.Combine(directory, barrier);
        try
        {
            using (File.Create(path)) { }
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(events);
        }
        finally { watcher.EnableRaisingEvents = false; File.Delete(path); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("NULL::SMALLINT")]
    [InlineData("1::INTEGER")]
    [InlineData("2::BIGINT")]
    [InlineData("7::SMALLINT")]
    public async Task StrategyDelta_ChangesOnlyRequestedColumns_PreservesNativeValuesAndVersion(string version)
    {
        const string sym = "SR-01";
        var alias = Path.Combine(_metadataDir, "SR.01.meta.parquet");
        var canonical = Path.Combine(_metadataDir, sym + ".meta.parquet");
        string[] ratios = { "return_on_equity", "return_on_assets", "gross_margins", "operating_margins", "profit_margins",
            "short_percent_of_float", "held_percent_insiders", "held_percent_institutions", "revenue_growth",
            "earnings_growth", "payout_ratio", "dividend_yield" };
        decimal?[] raw = { 0.1151m, -0.42m, 0.1693m, 0m, null, 1.05m, 0.0002m, -1m, 0.09m, null, 0m, 0.0306m };
        var ratioSql = ratios.Select((name, i) => (raw[i]?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "NULL")
            + "::DECIMAL(16,6) AS " + name);
        ExecuteDuckDbCopy(alias, "SELECT 'old'::VARCHAR AS notes, 42::SMALLINT AS entry_price, "
            + "'text'::VARCHAR AS tag, -31::BIGINT AS ext_i, NULL::FLOAT AS ext_null, "
            + "'2025-01-01'::DATE AS ext_date, " + string.Join(", ", ratioSql)
            + (version.Length == 0 ? "" : ", " + version + " AS metadata_version"));
        var provider = CreateProvider();
        var original = Snapshot(alias);
        var before = ReadParquetRowAndSchema(alias);
        var declared = DeclaredTypes(alias);
        _output.WriteLine($"BASE|version={version}|{Fingerprint(alias)}");
        var read = await provider.TryLoadStoredMetadataAsync(sym);
        Assert.False(read.ReadFailed);
        await AssertNoFileEventsAsync(_metadataDir, () => provider.SaveStrategyMetadataAsync(sym, 42, null, null, null, null, null, "old"));
        Assert.Equal(original, Snapshot(alias));
        Assert.False(File.Exists(canonical));
        await provider.SaveStrategyMetadataAsync(sym, 42, null, null, null, null, null, "new");
        Assert.False(File.Exists(alias));
        Assert.Equal(new[] { canonical }, Directory.GetFiles(_metadataDir));
        var after = ReadParquetRowAndSchema(canonical);
        Assert.Equal(before.Types, after.Types);
        Assert.Equal(declared, DeclaredTypes(canonical));
        _output.WriteLine($"NOTES_ONLY|{Fingerprint(canonical)}|noOpEvents=0|columnsChanged=notes");
        Assert.Equal(1, after.RowCount);
        foreach (var column in before.Values)
            Assert.Equal(column.Key == "notes" ? "new" : column.Value, after.Values[column.Key]);
        var disk = await provider.TryLoadStoredMetadataAsync(sym);
        Assert.False(disk.ReadFailed);
        Assert.Equal(read.Meta with { Notes = "new" }, disk.Meta);
        var m = disk.Meta;
        decimal multiplier = version.StartsWith("2") || version.StartsWith("7") ? 1m : 100m;
        Assert.Equal(raw.Select(x => x * multiplier), new[] { m.ReturnOnEquity, m.ReturnOnAssets, m.GrossMargins,
            m.OperatingMargins, m.ProfitMargins, m.ShortPercentOfFloat, m.HeldPercentInsiders, m.HeldPercentInstitutions,
            m.RevenueGrowth, m.EarningsGrowth, m.PayoutRatio, m.DividendYield });
        await provider.SaveStrategyMetadataAsync(sym, 50m, null, null, null, null, null, "new", isLong: true);
        var edited = ReadParquetRowAndSchema(canonical);
        Assert.Equal(50m, Convert.ToDecimal(edited.Values["entry_price"]));
        Assert.Equal(50m, Convert.ToDecimal(edited.Values["long_price"]));
        Assert.Equal(true, edited.Values["is_long"]);
        var steady = Snapshot(canonical);
        await AssertNoFileEventsAsync(_metadataDir, () => provider.SaveStrategyMetadataAsync(sym, 50m, null, null, null, null, null, "new", isLong: true));
        Assert.Equal(steady, Snapshot(canonical));
        foreach (var name in ratios)
            _output.WriteLine($"RATIO|{name}|{declared[name]}|rawBefore={before.Values[name] ?? "NULL"}|rawAfter={after.Values[name] ?? "NULL"}|displayMultiplier={multiplier}|displayDelta=0");
    }

    [Theory]
    [InlineData("7::SMALLINT", "3::SMALLINT", 3, false, true, true)]
    [InlineData("7::SMALLINT", "NULL::INTEGER", null, false, true, true)]
    [InlineData("7::SMALLINT", "", null, false, false, false)]
    [InlineData("7::SMALLINT", "3::SMALLINT", 7, true, true, true)]
    [InlineData("NULL::SMALLINT", "7::INTEGER", null, false, true, false)]
    [InlineData("7::SMALLINT", "", 3, false, true, false)]
    public async Task StrategyMirrors_OnlyPhysicallyDistinctPriceColumnsChange(string current, string legacy, int? requested,
        bool noWrite, bool hasLegacyAfter, bool unchangedLegacy)
    {
        const string symbol = "SR01MIRROR";
        var path = Path.Combine(_metadataDir, symbol + ".meta.parquet");
        string[] primary = { "long_price", "exit_long", "stop_loss_long" };
        string[] mirrors = { "entry_price", "target_price", "stop_loss" };
        var projection = primary.Select(name => current + " AS " + name);
        if (legacy.Length > 0) projection = projection.Concat(mirrors.Select(name => legacy + " AS " + name));
        ExecuteDuckDbCopy(path, "SELECT 7::SMALLINT AS metadata_version, " + string.Join(", ", projection));
        var before = Snapshot(path);
        var beforeSchema = DeclaredTypes(path);
        var beforeRow = ReadParquetRowAndSchema(path).Values;
        var provider = CreateProvider();
        Task Save() => provider.SaveStrategyMetadataAsync(symbol, requested, requested, requested, null, null, null, null);
        // A divergent legacy price must not be healed on an equal strategy save.
        if (noWrite) await AssertNoFileEventsAsync(_metadataDir, Save);
        else await Save();

        var schema = DeclaredTypes(path);
        var row = ReadParquetRowAndSchema(path).Values;
        Assert.Equal(beforeSchema["metadata_version"], schema["metadata_version"]);
        Assert.Equal(beforeRow["metadata_version"], row["metadata_version"]);
        for (int i = 0; i < primary.Length; i++)
        {
            string name = primary[i], mirror = mirrors[i];
            Assert.Equal(requested, row[name] is null ? null : Convert.ToInt32(row[name]));
            Assert.Equal(current.StartsWith("NULL", StringComparison.Ordinal) || noWrite ? beforeSchema[name] : "DOUBLE", schema[name]);
            Assert.Equal(hasLegacyAfter, schema.ContainsKey(mirror));
            if (hasLegacyAfter)
            {
                Assert.Equal(unchangedLegacy ? beforeSchema[mirror] : "DOUBLE", schema[mirror]);
                Assert.Equal(unchangedLegacy ? beforeRow[mirror] : requested is null ? null : (object)(double)requested.Value, row[mirror]);
            }
            _output.WriteLine($"MIRROR|{name}|{current}->{schema[name]}:{row[name] ?? "NULL"}|{mirror}|{legacy}->{(schema.TryGetValue(mirror, out var type) ? type + ":" + (row[mirror] ?? "NULL") : "absent")}");
        }
        Assert.Equal(noWrite, Snapshot(path).Equals(before));
        Assert.Equal((decimal?)requested, (await provider.GetMetadataAsync(symbol)).Long);
        Assert.Equal(new[] { path }, Directory.GetFiles(_metadataDir));
    }

    [Theory]
    [InlineData("")]
    [InlineData("NULL::SMALLINT")]
    [InlineData("1::INTEGER")]
    [InlineData("2::BIGINT")]
    [InlineData("7::SMALLINT")]
    public async Task EditTag_ProjectsOnlyTag_AndClearEvictsPhysicalAndCachedTag(string version)
    {
        const string symbol = "TAG-01";
        var alias = Path.Combine(_metadataDir, "TAG.01.meta.parquet");
        var canonical = Path.Combine(_metadataDir, symbol + ".meta.parquet");
        string[] ratios = ["return_on_equity", "return_on_assets", "gross_margins", "operating_margins", "profit_margins",
            "short_percent_of_float", "held_percent_insiders", "held_percent_institutions", "revenue_growth",
            "earnings_growth", "payout_ratio", "dividend_yield"];
        ExecuteDuckDbCopy(alias, "SELECT 'stored'::VARCHAR AS tag, NULL::SMALLINT AS extra, 'n' AS notes, "
            + string.Join(", ", ratios.Select((col, i) => (i == 4 ? "NULL" : (i-3).ToString(System.Globalization.CultureInfo.InvariantCulture))
                + "::DECIMAL(16,6) AS " + col)) + (version.Length == 0 ? "" : ", " + version + " AS metadata_version"));
        var provider = CreateProvider();
        var original = Snapshot(alias);
        var before = ReadParquetRowAndSchema(alias);
        var types = DeclaredTypes(alias);
        Assert.Equal("stored", (await provider.TryLoadStoredMetadataAsync(symbol)).Meta.Tag);
        await AssertNoFileEventsAsync(_metadataDir, () => provider.EditTagAsync(symbol, MetadataTagEdit.Add(["STORED"])));
        Assert.Equal(original, Snapshot(alias));
        Assert.False(File.Exists(canonical));
        Assert.Equal("stored, NEXT", await provider.EditTagAsync("TAG.01", MetadataTagEdit.Add(["NEXT"])));
        Assert.False(File.Exists(alias));
        Assert.Null(await provider.EditTagAsync(symbol, MetadataTagEdit.Remove(["StOrEd", "next"])));
        var after = ReadParquetRowAndSchema(canonical);
        Assert.Equal(1, after.RowCount);
        Assert.Equal(types, DeclaredTypes(canonical));
        foreach (var col in before.Values)
            Assert.Equal(col.Key == "tag" ? null : col.Value, after.Values[col.Key]);
        Assert.Null((await provider.TryLoadStoredMetadataAsync(symbol)).Meta.Tag);
        var steady = Snapshot(canonical);
        await AssertNoFileEventsAsync(_metadataDir, () => provider.EditTagAsync(symbol, MetadataTagEdit.Replace("")));
        Assert.Equal(steady, Snapshot(canonical));
    }

    [Fact]
    public async Task EditTag_NoFileAndConcurrentCanonicalAliases_PreserveIssueOrder()
    {
        var provider = CreateProvider();
        const string symbol = "TAG-02";
        var path = Path.Combine(_metadataDir, symbol + ".meta.parquet");
        Assert.Throws<ArgumentNullException>(() => MetadataTagEdit.Add(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.EditTagAsync("../bad", MetadataTagEdit.Replace("unsafe")));
        await AssertNoFileEventsAsync(_metadataDir, () => provider.EditTagAsync(symbol, MetadataTagEdit.Replace(null)));
        Assert.False(File.Exists(path));
        var input = new[] { "first" };
        var add = MetadataTagEdit.Add(input);
        input[0] = "changed-after-issue";
        Task<string?> one, two, three;
        using (await StockAnalyzer.Core.Common.SerializedPathGate.AcquireAsync(path))
        {
            one = provider.EditTagAsync("TAG.02", add);
            two = provider.EditTagAsync(symbol, MetadataTagEdit.Replace("second"));
            three = provider.EditTagAsync("TAG.02", MetadataTagEdit.Add(["third"]));
        }
        Assert.Equal(new[] { "first", "second", "second, third" }, await Task.WhenAll(one, two, three));
        Assert.Equal("second, third", await provider.ReadStoredTagAsync(symbol));
        Assert.Equal(2L, ReadParquetRowAndSchema(path).Values["metadata_version"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task EditTag_RejectsNonSingletonBeforeWriting(int rows)
    {
        var provider = CreateProvider();
        const string symbol = "TAG03";
        var path = Path.Combine(_metadataDir, symbol + ".meta.parquet");
        ExecuteDuckDbCopy(path, $"SELECT 'x' AS tag FROM range({rows})");
        var original = Snapshot(path);
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.EditTagAsync(symbol, MetadataTagEdit.Replace("next")));
        Assert.Equal(original, Snapshot(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(_metadataDir));
    }

    [Fact]
    public async Task EditTag_UsesPhysicalCellsEvenWithStaleNonemptyCache_AndRejectsCorruptSource()
    {
        const string symbol = "TGC";
        var path = Path.Combine(_metadataDir, symbol + ".meta.parquet");
        var provider = CreateProvider();
        await provider.EditTagAsync(symbol, MetadataTagEdit.Replace("stale"));
        File.Delete(path);
        ExecuteDuckDbCopy(path, "SELECT 17::SMALLINT AS other");
        var before = Snapshot(path);
        await provider.EditTagAsync(symbol, MetadataTagEdit.Replace(null));
        Assert.Equal(before, Snapshot(path));
        Assert.Null((await provider.TryLoadStoredMetadataAsync(symbol)).Meta.Tag);
        Assert.Equal("next", await provider.EditTagAsync(symbol, MetadataTagEdit.Add(["next"])));
        Assert.Equal("VARCHAR", DeclaredTypes(path)["tag"]);
        Assert.Equal((short)17, ReadParquetRowAndSchema(path).Values["other"]);
        File.WriteAllText(path, "not parquet");
        var corrupt = Snapshot(path);
        await Assert.ThrowsAnyAsync<Exception>(() => provider.EditTagAsync(symbol, MetadataTagEdit.Replace("no")));
        Assert.Equal(corrupt, Snapshot(path));
    }

    [Fact]
    public async Task EditTag_ConcurrentDisplayMissCannotRepublishTagAfterClear()
    {
        const string symbol = "TGCACHE";
        var path = Path.Combine(_metadataDir, symbol + ".meta.parquet");
        ExecuteDuckDbCopy(path, "SELECT 'before' AS tag, 'tag fixture' AS shortName");
        var provider = CreateProvider();
        Task<TickerMetadata> display;
        Task<string?> clear;
        using (await StockAnalyzer.Core.Common.SerializedPathGate.AcquireAsync(path))
        {
            display = provider.GetMetadataAsync(symbol).AsTask();
            clear = provider.EditTagAsync(symbol, MetadataTagEdit.Replace(null));
            Assert.False(display.IsCompleted);
            Assert.False(clear.IsCompleted);
        }
        await Task.WhenAll(display, clear);
        Assert.Null(await provider.ReadStoredTagAsync(symbol));
        Assert.True(string.IsNullOrEmpty((await provider.GetMetadataAsync(symbol)).Tag));
        Assert.True(string.IsNullOrEmpty((await provider.TryLoadStoredMetadataAsync(symbol)).Meta.Tag));
    }

    [Fact]
    public async Task EditTag_OrdinalDigitStringCannotBeSuppressedByNumericStorageType()
    {
        const string symbol = "TGNUM";
        var path = Path.Combine(_metadataDir, symbol + ".meta.parquet");
        ExecuteDuckDbCopy(path, "SELECT 1::SMALLINT AS tag, 9::SMALLINT AS extra");
        var provider = CreateProvider();
        Assert.Equal("01", await provider.EditTagAsync(symbol, MetadataTagEdit.Replace("01")));
        Assert.Equal("01", await provider.ReadStoredTagAsync(symbol));
        Assert.Equal("VARCHAR", DeclaredTypes(path)["tag"]);
    }

    [Theory]
    [InlineData("TAG-03")]
    [InlineData("TAG.03")]
    public async Task EditTag_FirstSaveCannotOverwriteAppearingCanonicalOrAlias(string spelling)
    {
        var provider = CreateProvider();
        var path = Path.Combine(_metadataDir, spelling + ".meta.parquet");
        var canonical = Path.Combine(_metadataDir, "TAG-03.meta.parquet");
        Task<string?> pending;
        byte[] original;
        using (await _db.AcquireLockAsync("Hold first tag publication"))
        {
            pending = provider.EditTagAsync("TAG-03", MetadataTagEdit.Add(["mine"]));
            Assert.False(pending.IsCompleted);
            ExecuteDuckDbCopy(path, "SELECT 'external' AS tag, 9::SMALLINT AS external_value");
            original = File.ReadAllBytes(path);
        }
        await Assert.ThrowsAsync<IOException>(() => pending);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(path == canonical, File.Exists(canonical));
        Assert.Equal("external", await provider.ReadStoredTagAsync("TAG-03"));
    }

    [Fact]
    public async Task EditTag_ReadOnlyStateRejectsBeforeFileCreation()
    {
        var state = new StockAnalyzer.Core.Common.DataStorageState(new(false,
            StockAnalyzer.Core.Common.DataStorageReadOnlyReason.DataRootNotWritable, _root, null));
        var provider = CreateProvider(state);
        await Assert.ThrowsAsync<StockAnalyzer.Core.Common.DataStorageReadOnlyException>(
            () => provider.EditTagAsync("RO", MetadataTagEdit.Add(["new"])));
        Assert.Empty(Directory.GetFiles(_metadataDir));
    }

    [Fact]
    public async Task EditTag_FailedReplacementIsVisibleAndCannotRemoveSource()
    {
        if (!OperatingSystem.IsWindows()) return; // FileShare.Delete enforcement is platform-specific.
        const string symbol = "TGL";
        var path = Path.Combine(_metadataDir, symbol + ".meta.parquet");
        ExecuteDuckDbCopy(path, "SELECT 'old' AS tag");
        var provider = CreateProvider();
        var before = Snapshot(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAnyAsync<IOException>(() => provider.EditTagAsync(symbol, MetadataTagEdit.Replace("new")));
        Assert.Equal(before, Snapshot(path));
        Assert.Equal("old", await provider.ReadStoredTagAsync(symbol));
        Assert.Equal(new[] { path }, Directory.GetFiles(_metadataDir));
    }

    [Fact]
    public async Task RepeatedPriceAlreadyRepresentedAsDouble_DoesNotRewrite()
    {
        var provider = CreateProvider();
        const decimal input = 1.1234567890123456789012m;
        const string ticker = "SR01ROUND";
        var path = Path.Combine(_metadataDir, ticker + ".meta.parquet");
        await provider.SaveStrategyMetadataAsync(ticker, input, null, null, "position");
        var before = Snapshot(path);
        await AssertNoFileEventsAsync(_metadataDir, () => provider.SaveStrategyMetadataAsync(ticker, input, null, null, "position"));
        Assert.Equal(before, Snapshot(path));
    }

    [Fact]
    public async Task EmptyStrategy_OnAbsentFile_DoesNotCreateAnyFile()
    {
        var provider = CreateProvider();
        await AssertNoFileEventsAsync(_metadataDir, () => provider.SaveStrategyMetadataAsync("SR01EMPTY", null, null, null, null));
        Assert.Empty(Directory.GetFiles(_metadataDir));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task OrderedStartup_MigrationAndJournalTouchOnlyNotes(bool currentMarker, bool staleCache, bool pendingJournal)
    {
        using var f = await Notes.NotesCacheFixture.CreateAsync();
        var ticker = Notes.NotesCacheFixture.UniqueTicker();
        var file = f.MetadataFilePath(ticker);
        var other = f.MetadataFilePath(Notes.NotesCacheFixture.UniqueTicker());
        var marker = new NotesCacheFormatMarker(f.Connections);
        marker.WriteVersion(currentMarker ? NotesCacheFormatMigration.CurrentFormatVersion : 1);
        var old = staleCache ? "old" : "desired";
        ExecuteDuckDbCopy(file, $"SELECT '{old}'::VARCHAR AS notes, 0.115::DECIMAL(9,5) AS return_on_equity, "
            + "7::SMALLINT AS long_price, 3::SMALLINT AS entry_price, 9::INTEGER AS unknown_value");
        ExecuteDuckDbCopy(other, "SELECT 'untouched' AS notes, NULL::INTEGER AS metadata_version");
        var unchanged = Snapshot(other);
        var initial = Snapshot(file);
        var row = ReadParquetRowAndSchema(file);
        if (pendingJournal)
        {
            var writer = new NoteExternalWriteService(NotesDatabaseLocation.FromDirectory(f.NotesDirectory), new NoteWriteSettings());
            var created = await writer.CreateAsync(new NoteCreateRequest(null, "desired #tag", ticker, null, null, null), "sr01");
            Assert.Equal(NoteWriteStatus.Created, created.Status);
        }
        else await f.AddNoteAsync("desired #tag", ticker);
        async Task<long> Pending()
        {
            using var db = await f.Connections.OpenConnectionAsync();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM NoteExternalChanges WHERE IsApplied = 0";
            return Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }
        var beforeJournal = pendingJournal ? 1L : 0L;
        _output.WriteLine($"BEGIN|marker={marker.ReadVersion()}|pending={beforeJournal}|{Fingerprint(file)}|unchanged={Fingerprint(other)}");
        Assert.Equal(beforeJournal, await Pending());
        NotesCacheBackfillResult? migration = null;
        async Task Migrate() => migration = await new NotesCacheFormatMigration(f.Synchronizer, marker).RunIfNeededAsync();
        if (currentMarker || !staleCache) await AssertNoFileEventsAsync(f.MetadataDirectory, Migrate);
        else await Migrate();
        if (currentMarker) Assert.Null(migration);
        else Assert.Equal(new NotesCacheBackfillResult(1, staleCache ? 1 : 0, 0), migration);
        Assert.Equal(NotesCacheFormatMigration.CurrentFormatVersion, marker.ReadVersion());
        bool migrationChanged = !currentMarker && staleCache;
        if (migrationChanged) Assert.True(await f.WaitForStoredNotesAsync(ticker, "desired"));
        else Assert.Equal(initial, Snapshot(file));
        Assert.Equal(beforeJournal, await Pending());
        var afterMigration = Snapshot(file);
        _output.WriteLine($"AFTER_MIGRATION|marker={marker.ReadVersion()}|pending={await Pending()}|{Fingerprint(file)}");
        var applier = new ExternalNoteChangeApplier(f.Connections, f.Synchronizer);
        bool journalChanged = pendingJournal && currentMarker && staleCache;
        if (journalChanged) await applier.ApplyPendingAsync();
        else await AssertNoFileEventsAsync(f.MetadataDirectory, async () => { await applier.ApplyPendingAsync(); });
        Assert.Equal(journalChanged ? 1L : 0L, await Pending());
        if (journalChanged)
        {
            Assert.True(await f.WaitForStoredNotesAsync(ticker, "desired"));
            await applier.ApplyPendingAsync();
        }
        else Assert.Equal(afterMigration, Snapshot(file));
        Assert.Equal(0L, await Pending());
        var final = ReadParquetRowAndSchema(file);
        _output.WriteLine($"AFTER_JOURNAL|marker={marker.ReadVersion()}|pending={await Pending()}|{Fingerprint(file)}|unchanged={Fingerprint(other)}");
        Assert.Equal(row.Types, final.Types);
        foreach (var col in row.Values)
            Assert.Equal(col.Key == "notes" && (migrationChanged || journalChanged) ? "desired" : col.Value, final.Values[col.Key]);
        Assert.Equal(unchanged, Snapshot(other));
        Assert.Equal(new[] { file, other }.OrderBy(x => x), Directory.GetFiles(f.MetadataDirectory).OrderBy(x => x));
    }

    [Fact]
    public async Task SaveMetadataAsync_PreservesTypedUnknownColumnsNullsAndSpecialIdentifiers()
    {
        string path = Path.Combine(_metadataDir, "6758-T.meta.parquet");
        var extUpdated = new DateTime(2026, 12, 7, 1, 2, 3, DateTimeKind.Utc);
        ExecuteDuckDbCopy(
            path,
            $@"
                SELECT
                    'Sony Group'::VARCHAR AS short_name,
                    'Sony Group Corp'::VARCHAR AS long_name,
                    'JP'::VARCHAR AS region,
                    'Technology'::VARCHAR AS sector,
                    'Consumer Electronics'::VARCHAR AS industry,
                    'JPY'::VARCHAR AS currency,
                    1::BIGINT AS metadata_version,
                    0.08::DOUBLE AS return_on_equity,
                    NULL::TIMESTAMP AS metadata_last_updated,
                    'edinet'::VARCHAR AS metadata_source,
                    0.292::DOUBLE AS {ParquetMarketDataProvider.FormatDuckDbIdentifier("tax-rate")},
                    42::BIGINT AS {ParquetMarketDataProvider.FormatDuckDbIdentifier("my \"col\"")},
                    true::BOOLEAN AS {ParquetMarketDataProvider.FormatDuckDbIdentifier("space col")},
                    NULL::DOUBLE AS ext_nullable_double,
                    ?::TIMESTAMP AS ext_timestamp
            ",
            extUpdated);

        var provider = CreateProvider();
        var updatedMeta = new TickerMetadata("Sony Group Updated", "Sony Group Corp", "JP", "Technology", "Consumer Electronics", "JPY")
        {
            ReturnOnEquity = 12.5m,
            MetadataLastUpdated = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc)
        };

        await provider.SaveMetadataAsync("6758-T", updatedMeta);

        var (types, values, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal("Sony Group Updated", values["short_name"]);
        Assert.Equal(2L, Convert.ToInt64(values["metadata_version"]));
        Assert.Equal("edinet", values["metadata_source"]);
        Assert.Equal(0.292, Convert.ToDouble(values["tax-rate"]), 6);
        Assert.Equal(42L, Convert.ToInt64(values["my \"col\""]));
        Assert.Equal(true, Convert.ToBoolean(values["space col"]));
        Assert.True(types.ContainsKey("ext_nullable_double"));
        Assert.Null(values["ext_nullable_double"]);
        Assert.Equal(extUpdated, (DateTime)values["ext_timestamp"]!);
    }

    [Fact]
    public async Task GetMetadataAsync_WhenMetadataLastUpdatedIsNull_DoesNotAutoSaveOrUpgradeVersion()
    {
        string path = Path.Combine(_metadataDir, "7203-T.meta.parquet");
        ExecuteDuckDbCopy(
            path,
            @"
                SELECT
                    'Toyota Motor'::VARCHAR AS short_name,
                    'Toyota Motor Corp'::VARCHAR AS long_name,
                    'JP'::VARCHAR AS region,
                    'Consumer Cyclical'::VARCHAR AS sector,
                    'Auto Manufacturers'::VARCHAR AS industry,
                    'JPY'::VARCHAR AS currency,
                    1::BIGINT AS metadata_version,
                    0.11::DOUBLE AS return_on_equity,
                    NULL::TIMESTAMP AS metadata_last_updated,
                    'edinet'::VARCHAR AS metadata_source,
                    'annual_only'::VARCHAR AS ttm_method
            ");

        byte[] originalBytes = await File.ReadAllBytesAsync(path);
        var provider = CreateProvider();
        var loaded = await provider.GetMetadataAsync("7203-T");

        Assert.Equal(11m, loaded.ReturnOnEquity);
        Assert.Null(loaded.MetadataLastUpdated);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(path + ".tmp"));

        var (_, values, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal(1L, Convert.ToInt64(values["metadata_version"]));
        Assert.Null(values["metadata_last_updated"]);
        Assert.Equal("edinet", values["metadata_source"]);
        Assert.Equal("annual_only", values["ttm_method"]);
    }

    [Fact]
    public async Task SaveStrategyMetadataAsync_PreservesUnknownColumns()
    {
        string path = Path.Combine(_metadataDir, "8058-T.meta.parquet");
        ExecuteDuckDbCopy(
            path,
            @"
                SELECT
                    'Mitsubishi Corp'::VARCHAR AS short_name,
                    'Mitsubishi Corp'::VARCHAR AS long_name,
                    'JP'::VARCHAR AS region,
                    'Industrials'::VARCHAR AS sector,
                    'Trading'::VARCHAR AS industry,
                    'JPY'::VARCHAR AS currency,
                    2::BIGINT AS metadata_version,
                    9.5::DOUBLE AS return_on_equity,
                    '2026-12-07 00:00:00'::TIMESTAMP AS metadata_last_updated,
                    'edinet_zero_confirmed'::VARCHAR AS debt_source
            ");

        var provider = CreateProvider();
        await provider.SaveStrategyMetadataAsync("8058-T", 2500m, 3000m, 2200m, null, null, null, "watch", reminder: "earnings");

        var (_, values, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal("watch", values["notes"]);
        Assert.Equal("earnings", values["reminder"]);
        Assert.Equal("edinet_zero_confirmed", values["debt_source"]);
    }

    [Fact]
    public async Task SaveMetadataAsync_PreservesUnknownColumnsFromLegacyDotAliasAndRemovesDotFileAfterCommit()
    {
        string legacyDotPath = Path.Combine(_metadataDir, "BRK.B.meta.parquet");
        string canonicalPath = Path.Combine(_metadataDir, "BRK-B.meta.parquet");
        ExecuteDuckDbCopy(
            legacyDotPath,
            @"
                SELECT
                    'Berkshire Hathaway'::VARCHAR AS short_name,
                    'Berkshire Hathaway Inc.'::VARCHAR AS long_name,
                    'US'::VARCHAR AS region,
                    'Financial Services'::VARCHAR AS sector,
                    'Insurance'::VARCHAR AS industry,
                    'USD'::VARCHAR AS currency,
                    2::BIGINT AS metadata_version,
                    '2026-12-07 00:00:00'::TIMESTAMP AS metadata_last_updated,
                    'edgar'::VARCHAR AS metadata_source,
                    0.202::DOUBLE AS effective_tax_rate
            ");

        var provider = CreateProvider();
        await provider.SaveMetadataAsync("BRK-B", new TickerMetadata("Berkshire Hathaway", "Berkshire Hathaway Inc.", "US", "Financial Services", "Insurance", "USD"));

        Assert.True(File.Exists(canonicalPath));
        Assert.False(File.Exists(legacyDotPath));

        var (_, values, rowCount) = ReadParquetRowAndSchema(canonicalPath);
        Assert.Equal(1, rowCount);
        Assert.Equal("edgar", values["metadata_source"]);
        Assert.Equal(0.202, Convert.ToDouble(values["effective_tax_rate"]), 6);
    }

    [Fact]
    public async Task SaveMetadataAsync_WhenExistingFileHasZeroRows_EmitsUpdatedKnownRowAndTypedNullUnknownColumns()
    {
        string path = Path.Combine(_metadataDir, "9983-T.meta.parquet");
        ExecuteDuckDbCopy(
            path,
            @"
                SELECT
                    short_name,
                    metadata_source,
                    ext_double
                FROM (
                    SELECT
                        'x'::VARCHAR AS short_name,
                        'edinet'::VARCHAR AS metadata_source,
                        1.0::DOUBLE AS ext_double
                ) t
                WHERE 1 = 0
            ");

        var provider = CreateProvider();
        await provider.SaveMetadataAsync("9983-T", new TickerMetadata("Fast Retailing", "Fast Retailing Co.", "JP", "Consumer Cyclical", "Apparel", "JPY"));

        var (types, values, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal("Fast Retailing", values["short_name"]);
        Assert.True(types.ContainsKey("metadata_source"));
        Assert.True(types.ContainsKey("ext_double"));
        Assert.Null(values["metadata_source"]);
        Assert.Null(values["ext_double"]);
    }

    [Fact]
    public async Task SaveMetadataAsync_WhenExistingFileIsCorrupt_FailsClosedAndLeavesExistingFilesIntact()
    {
        string canonicalPath = Path.Combine(_metadataDir, "9984-T.meta.parquet");
        byte[] corruptBytes = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02 };
        await File.WriteAllBytesAsync(canonicalPath, corruptBytes);

        var provider = CreateProvider();
        await provider.SaveMetadataAsync("9984-T", new TickerMetadata("SoftBank", "SoftBank Group", "JP", "Communication Services", "Telecom", "JPY"));

        Assert.True(File.Exists(canonicalPath));
        Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(canonicalPath));
        Assert.Empty(Directory.GetFiles(_metadataDir, "*.tmp"));
    }

    [Fact]
    public async Task KnownMetadataColumns_MatchesExactColumnSetWrittenForFreshMetadataFile()
    {
        string path = Path.Combine(_metadataDir, "6501-T.meta.parquet");
        var provider = CreateProvider();
        await provider.SaveMetadataAsync("6501-T", new TickerMetadata("Hitachi", "Hitachi Ltd.", "JP", "Industrials", "Conglomerates", "JPY"));

        var (types, _, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal(ParquetMarketDataProvider.KnownMetadataColumns.Count, types.Count);
        foreach (string col in types.Keys)
        {
            Assert.Contains(col, ParquetMarketDataProvider.KnownMetadataColumns);
        }

        Assert.Equal("VARCHAR", types["short_name"], ignoreCase: true);
        Assert.Equal("DOUBLE", types["current_price"], ignoreCase: true);
        Assert.Equal("DOUBLE", types["return_on_equity"], ignoreCase: true);
        Assert.Equal("BIGINT", types["full_time_employees"], ignoreCase: true);
        Assert.Equal("BOOLEAN", types["is_long"], ignoreCase: true);
        Assert.Equal("VARCHAR", types["notes"], ignoreCase: true);
        Assert.Equal("TIMESTAMP", types["metadata_last_updated"], ignoreCase: true);
    }

    [Fact]
    public async Task SaveMetadataAsync_ConcurrentSaves_DoNotLeaveTempFilesOrLosePersistence()
    {
        var provider = CreateProvider();
        var tasks = new Task[6];
        for (int i = 0; i < tasks.Length; i++)
        {
            int idx = i;
            tasks[i] = provider.SaveMetadataAsync(
                "AAPL",
                new TickerMetadata($"Apple-{idx}", "Apple Inc.", "US", "Technology", "Consumer Electronics", "USD", 200m + idx, 199m + idx)
                {
                    ReturnOnEquity = 15.5m + idx,
                    FullTimeEmployees = 160000L + idx,
                    IsLong = idx % 2 == 0,
                    MetadataLastUpdated = new DateTime(2026, 12, 8, 12, 0, idx, DateTimeKind.Utc)
                });
        }

        await Task.WhenAll(tasks);

        Assert.Empty(Directory.GetFiles(_metadataDir, "*.tmp"));
        var loaded = await provider.GetMetadataAsync("AAPL");
        Assert.StartsWith("Apple-", loaded.ShortName, StringComparison.Ordinal);
        Assert.NotNull(loaded.ReturnOnEquity);
        Assert.NotNull(loaded.FullTimeEmployees);
    }

    [Fact]
    public async Task GetMetadataAsync_DifferentMiddleColumnsWithSameCountAndEndpoints_DoesNotReuseStaleColumnMap()
    {
        string pathA = Path.Combine(_metadataDir, "COLMAPA.meta.parquet");
        string pathB = Path.Combine(_metadataDir, "COLMAPB.meta.parquet");

        ExecuteDuckDbCopy(
            pathA,
            @"
                SELECT
                    'Alpha'::VARCHAR AS short_name,
                    12.5::DOUBLE AS return_on_equity,
                    'first_extra'::VARCHAR AS col_x,
                    'Alpha Corp'::VARCHAR AS long_name
            ");

        ExecuteDuckDbCopy(
            pathB,
            @"
                SELECT
                    'Beta'::VARCHAR AS short_name,
                    'second_extra'::VARCHAR AS col_y,
                    34.5::DOUBLE AS return_on_equity,
                    'Beta Corp'::VARCHAR AS long_name
            ");

        var provider = CreateProvider();
        var metaA = await provider.GetMetadataAsync("COLMAPA");
        var metaB = await provider.GetMetadataAsync("COLMAPB");

        Assert.Equal(1250m, metaA.ReturnOnEquity);
        Assert.Equal(3450m, metaB.ReturnOnEquity);
    }

    [Fact]
    public async Task SaveMetadataAsync_UnknownMetadataVersion_BlocksWriteAndPreservesExistingBytes()
    {
        string path = Path.Combine(_metadataDir, "UNKNOWNV.meta.parquet");
        ExecuteDuckDbCopy(
            path,
            @"
                SELECT
                    'Original'::VARCHAR AS short_name,
                    3::BIGINT AS metadata_version,
                    0.09::DOUBLE AS return_on_equity
            ");
        byte[] beforeBytes = await File.ReadAllBytesAsync(path);

        var provider = CreateProvider();
        await provider.SaveMetadataAsync("UNKNOWNV", new TickerMetadata("Overwritten", "Overwritten Corp", "US", "Tech", "Software", "USD"));

        Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.GetFiles(_metadataDir, "*.tmp"));
    }
}
