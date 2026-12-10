using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.UserSeries;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

/// <summary>
/// The user time-series import against real DuckDB files in a temporary data folder: what is written, in which order, what is rolled back, and what is left alone.
/// </summary>
public sealed class UserSeriesImportServiceTests : IDisposable
{
    /// <summary>The longest a test waits for an import; a lock that never lets go fails the test instead of hanging the run.</summary>
    private static readonly TimeSpan HangLimit = TimeSpan.FromSeconds(60);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_userimport_" + Guid.NewGuid().ToString("N"));
    private readonly string _daily;
    private readonly string _weekly;
    private readonly string _monthly;
    private readonly string _metadata;
    private readonly DuckDBConnectionManager _db;
    private readonly ParquetMarketDataProvider _provider;
    private readonly UserSeriesRegistry _registry;
    private readonly ToggleGenerator _generator;
    private readonly UserSeriesMergeEngine _engine = new();
    private readonly UserSeriesImportParser _parser = new();
    private readonly MarketDataSettings _settings;
    private readonly UserSeriesImportService _service;

    public UserSeriesImportServiceTests()
    {
        _daily = Path.Combine(_root, "Daily");
        _weekly = Path.Combine(_root, "Weekly");
        _monthly = Path.Combine(_root, "Monthly");
        _metadata = Path.Combine(_root, "Metadata");
        Directory.CreateDirectory(_daily);
        string tickers = Path.Combine(_root, "tickers.json");
        File.WriteAllText(tickers, "[\"AAPL\",\"MSFT\",\"USR-LISTED\"]");

        _settings = new MarketDataSettings
        {
            DailyDataPath = _daily,
            WeeklyDataPath = _weekly,
            MonthlyDataPath = _monthly,
            MetadataPath = _metadata,
            TickerListPath = tickers,
        };
        IOptions<MarketDataSettings> options = Options.Create(_settings);
        _db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        _provider = new ParquetMarketDataProvider(_db, new MockPythonServiceBase(), options, NullLogger<ParquetMarketDataProvider>.Instance);
        _registry = new UserSeriesRegistry(Path.Combine(_root, "Config", UserSeriesRegistry.FileName));
        _generator = new ToggleGenerator(new TimeFrameParquetGenerator(_db, options, NullLogger<TimeFrameParquetGenerator>.Instance));
        _service = NewService(null);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private UserSeriesImportService NewService(IDataStorageState? storage) =>
        new(_provider, _generator, _engine, _parser, _registry, _db, Options.Create(_settings), dataStorageState: storage, logger: NullLogger<UserSeriesImportService>.Instance);

    // ---- helpers ------------------------------------------------------------------------------------------------------------------------

    private static List<CandleData> Bars(DateTime start, int count, decimal basePrice = 100.25m, int stepDays = 1)
    {
        var bars = new List<CandleData>(count);
        for (int i = 0; i < count; i++)
        {
            decimal open = basePrice + i;
            bars.Add(new CandleData(start.AddDays((long)i * stepDays), open, open + 2m, open - 1m, open + 0.5m, 1000 + i));
        }

        return bars;
    }

    private static UserSeriesImportRequest NewRequest(string name, IReadOnlyList<CandleData> bars, UserSeriesMetadataInput? metadata = null) =>
        new() { SymbolInput = name, Mode = UserSeriesImportMode.NewSeries, Bars = bars, Metadata = metadata };

    private static UserSeriesImportRequest AppendRequest(string name, IReadOnlyList<CandleData> bars, UserSeriesInsertOptions? options = null, ExistingSeriesFingerprint? fingerprint = null) =>
        new() { SymbolInput = name, Mode = UserSeriesImportMode.AppendToExisting, Bars = bars, InsertOptions = options ?? new UserSeriesInsertOptions(), ExpectedFingerprint = fingerprint };

    private string DailyFile(string symbol) => Path.Combine(_daily, symbol + ".parquet");

    private Task<IReadOnlyList<CandleData>> Stored(string symbol) => _provider.GetTickersDataAsync(symbol, TimeFrame.D1);

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private string[] Leftovers() =>
        Directory.GetFiles(_daily).Where(file => !file.EndsWith(".parquet", StringComparison.OrdinalIgnoreCase)).ToArray();

    /// <summary>The stored floats of a daily file as the file holds them (no decimal in between).</summary>
    private async Task<List<(DateTime Date, float Open, float High, float Low, float Close, long Volume)>> ReadStored(string path)
    {
        var rows = new List<(DateTime, float, float, float, float, long)>();
        using (await _db.AcquireLockAsync("test-read"))
        {
            var connection = (DbConnection)_db.GetConnection();
            using DbCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT date, open, high, low, close, volume FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(path)}') ORDER BY date";
            using DbDataReader reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add((reader.GetDateTime(0), Convert.ToSingle(reader.GetValue(1)), Convert.ToSingle(reader.GetValue(2)), Convert.ToSingle(reader.GetValue(3)),
                    Convert.ToSingle(reader.GetValue(4)), Convert.ToInt64(reader.GetValue(5))));
            }
        }

        return rows;
    }

    private async Task<long> CountRows(string path)
    {
        using (await _db.AcquireLockAsync("test-count"))
        {
            var connection = (DbConnection)_db.GetConnection();
            using DbCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(path)}')";
            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }
    }

    private async Task<string> ColumnTypes(string path)
    {
        using (await _db.AcquireLockAsync("test-describe"))
        {
            var connection = (DbConnection)_db.GetConnection();
            using DbCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT column_name || ':' || column_type FROM (DESCRIBE SELECT * FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(path)}'))";
            using DbDataReader reader = await command.ExecuteReaderAsync();
            var columns = new List<string>();
            while (await reader.ReadAsync())
            {
                columns.Add(reader.GetString(0));
            }

            return string.Join(",", columns);
        }
    }

    private const string DailyColumns = "date:DATE,open:FLOAT,high:FLOAT,low:FLOAT,close:FLOAT,volume:BIGINT";

    private async Task Import(string name, IReadOnlyList<CandleData> bars)
    {
        UserSeriesImportResult result = await _service.ImportAsync(NewRequest(name, bars));
        Assert.Equal(UserSeriesImportStatus.Succeeded, result.Status);
    }

    [Fact]
    public void AProviderThatIsNotTheParquetProvider_IsRefusedByTheConstructor()
    {
        var other = new Moq.Mock<StockAnalyzer.Core.Services.IMarketDataProvider>().Object;

        var error = Assert.Throws<ArgumentException>(() => new UserSeriesImportService(other, _generator, _engine, _parser, _registry, _db, Options.Create(_settings)));

        Assert.Equal("provider", error.ParamName);
    }

    // ---- a new series -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANewSeries_WritesTheDailyWeeklyAndMonthlyFiles_AndTheRegistry()
    {
        List<CandleData> bars = Bars(new DateTime(2026, 1, 5), 30);

        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("myidx", bars)).WaitAsync(HangLimit);

        Assert.Equal(UserSeriesImportStatus.Succeeded, result.Status);
        Assert.True(result.IsSuccess);
        Assert.Equal("USR-MYIDX", result.Symbol);
        Assert.Equal(bars, await Stored("USR-MYIDX"));
        Assert.Equal(DailyColumns, await ColumnTypes(DailyFile("USR-MYIDX")));
        Assert.Equal(TimeFrameAggregator.AggregateToPeriodStart(bars, TimeFrame.W1).Count, await CountRows(Path.Combine(_weekly, "USR-MYIDX.parquet")));
        Assert.Equal(TimeFrameAggregator.AggregateToPeriodStart(bars, TimeFrame.MN1).Count, await CountRows(Path.Combine(_monthly, "USR-MYIDX.parquet")));

        UserSeriesRegistryEntry entry = Assert.Single(await _registry.GetEntriesAsync());
        Assert.Equal("USR-MYIDX", entry.Symbol);
        Assert.Equal(30, entry.RowCount);
        Assert.Equal(new DateOnly(2026, 1, 5), entry.FirstDate);
        Assert.Equal(new DateOnly(2026, 2, 3), entry.LastDate);
        Assert.Equal(entry.CreatedUtc, entry.UpdatedUtc);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task ANewSeries_NeverWritesTheMasterTickerList()
    {
        string tickers = Path.Combine(_root, "tickers.json");
        string before = Hash(tickers);

        await Import("clean", Bars(new DateTime(2026, 1, 5), 5));

        Assert.Equal(before, Hash(tickers));
        Assert.DoesNotContain("USR-CLEAN", File.ReadAllText(tickers));
    }

    [Fact]
    public async Task ThePreview_WritesNothing_AndCarriesTheFingerprint()
    {
        UserSeriesImportPlan plan = await _service.PreviewAsync(NewRequest("peek", Bars(new DateTime(2026, 1, 5), 5)));

        Assert.True(plan.CanApply);
        Assert.Equal("USR-PEEK", plan.Symbol);
        Assert.Equal(5, plan.Merge!.ResultCount);
        Assert.Equal(ExistingSeriesFingerprint.Absent, plan.Fingerprint);
        Assert.Empty(Directory.GetFiles(_daily));
        Assert.False(File.Exists(_registry.FilePath));
        Assert.Empty(Directory.GetFiles(_weekly));
        Assert.Empty(Directory.GetFiles(_monthly));
    }

    [Fact]
    public async Task ASecondImportOfTheSameName_IsRefused_AndChangesNothing()
    {
        await Import("twice", Bars(new DateTime(2026, 1, 5), 5));
        string before = Hash(DailyFile("USR-TWICE"));

        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("twice", Bars(new DateTime(2026, 3, 1), 5)));

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.SymbolExists, result.ErrorCodes);
        Assert.Equal(before, Hash(DailyFile("USR-TWICE")));
    }

    [Fact]
    public async Task ASymbolOfTheMarketTickerList_IsRefused()
    {
        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("listed", Bars(new DateTime(2026, 1, 5), 3)));

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.SymbolConflictMarketData, result.ErrorCodes);
        Assert.Empty(Directory.GetFiles(_daily));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad name")]
    [InlineData("way-too-long-a-name")]
    [InlineData("../evil")]
    public async Task ABadName_IsRefused(string name)
    {
        UserSeriesImportResult result = await _service.ImportAsync(NewRequest(name, Bars(new DateTime(2026, 1, 5), 3)));

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.SymbolInvalid, result.ErrorCodes);
        Assert.Empty(Directory.GetFiles(_daily));
    }

    [Fact]
    public async Task BarsThatTheParserWouldNotHaveLetThrough_AreRefusedByTheService()
    {
        var broken = new List<CandleData> { new(new DateTime(2026, 1, 5), 10m, 9m, 11m, 10m, 1) };
        var tooEarly = new List<CandleData> { new(new DateTime(1899, 12, 31), 10m, 12m, 9m, 11m, 1) };

        UserSeriesImportResult invariant = await _service.ImportAsync(NewRequest("brk", broken));
        UserSeriesImportResult range = await _service.ImportAsync(NewRequest("brk", tooEarly));
        UserSeriesImportResult none = await _service.ImportAsync(NewRequest("brk", new List<CandleData>()));

        Assert.Contains(UserSeriesErrorCode.OhlcvInvariant, invariant.ErrorCodes);
        Assert.Contains(UserSeriesErrorCode.DateOutOfRange, range.ErrorCodes);
        Assert.Contains(UserSeriesErrorCode.NoValidRows, none.ErrorCodes);
        Assert.Empty(Directory.GetFiles(_daily));
    }

    [Fact]
    public async Task AnOrphanFileOfAReservedName_IsReplacedByANewImport()
    {
        File.WriteAllBytes(DailyFile("USR-ORPH"), new byte[] { 1, 2, 3, 4 });
        List<CandleData> bars = Bars(new DateTime(2026, 1, 5), 8);

        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("orph", bars));

        Assert.Equal(UserSeriesImportStatus.Succeeded, result.Status);
        Assert.Equal(bars, await Stored("USR-ORPH"));
        Assert.Equal("USR-ORPH", Assert.Single(await _registry.GetEntriesAsync()).Symbol);
        Assert.Empty(Leftovers());
    }

    // ---- adding bars --------------------------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> PositionScenarios()
    {
        yield return new object[] { "ByTimestamp" };
        yield return new object[] { "Prepend" };
        yield return new object[] { "Append" };
        yield return new object[] { "AtIndexShiftSuffix" };
        yield return new object[] { "BeforeTimestampInterpolateGap" };
        yield return new object[] { "AfterTimestampStrict" };
        yield return new object[] { "OverwriteExisting" };
        yield return new object[] { "SkipIncoming" };
    }

    private static (List<CandleData> Existing, List<CandleData> Incoming, UserSeriesInsertOptions Options) Scenario(string name)
    {
        List<CandleData> everyOtherDay = Bars(new DateTime(2026, 1, 5), 10, stepDays: 2);
        List<CandleData> everyFifthDay = Bars(new DateTime(2026, 1, 5), 10, stepDays: 5);
        return name switch
        {
            "ByTimestamp" => (everyOtherDay, Bars(new DateTime(2026, 1, 6), 4, 300.5m, 2), new UserSeriesInsertOptions()),
            "Prepend" => (everyOtherDay, Bars(new DateTime(2026, 1, 1), 3, 300.5m), new UserSeriesInsertOptions { Mode = UserSeriesInsertMode.Prepend }),
            "Append" => (everyOtherDay, Bars(new DateTime(2026, 2, 20), 3, 300.5m), new UserSeriesInsertOptions { Mode = UserSeriesInsertMode.Append }),
            "AtIndexShiftSuffix" => (everyOtherDay, Bars(new DateTime(2030, 1, 1), 4, 300.5m),
                new UserSeriesInsertOptions { Mode = UserSeriesInsertMode.AtIndex, Index = 3, Adjustment = UserSeriesAdjustment.ShiftSuffix }),
            "BeforeTimestampInterpolateGap" => (everyFifthDay, Bars(new DateTime(2030, 1, 1), 3, 300.5m),
                new UserSeriesInsertOptions { Mode = UserSeriesInsertMode.BeforeTimestamp, AnchorDate = everyFifthDay[3].Timestamp, Adjustment = UserSeriesAdjustment.InterpolateGap }),
            "AfterTimestampStrict" => (everyFifthDay, Bars(everyFifthDay[2].Timestamp.AddDays(1), 2, 300.5m),
                new UserSeriesInsertOptions { Mode = UserSeriesInsertMode.AfterTimestamp, AnchorDate = everyFifthDay[2].Timestamp }),
            "OverwriteExisting" => (everyOtherDay, Bars(new DateTime(2026, 1, 7), 3, 300.5m, 2),
                new UserSeriesInsertOptions { Conflict = UserSeriesConflictPolicy.OverwriteExisting }),
            "SkipIncoming" => (everyOtherDay, Bars(new DateTime(2026, 1, 7), 3, 300.5m, 1),
                new UserSeriesInsertOptions { Conflict = UserSeriesConflictPolicy.SkipIncoming }),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
    }

    [Theory]
    [MemberData(nameof(PositionScenarios))]
    public async Task AddingBars_StoresExactlyWhatTheMergeEngineSays_InEveryMode(string scenario)
    {
        (List<CandleData> existing, List<CandleData> incoming, UserSeriesInsertOptions options) = Scenario(scenario);
        await Import("add", existing);
        UserSeriesMergeResult expected = _engine.Merge(existing, incoming, options);
        Assert.True(expected.Preview.CanApply, string.Join("; ", expected.Preview.Errors.Select(e => e.Detail)));

        UserSeriesImportPlan plan = await _service.PreviewAsync(AppendRequest("add", incoming, options));
        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("add", incoming, options, plan.Fingerprint)).WaitAsync(HangLimit);

        Assert.Equal(UserSeriesImportStatus.Succeeded, result.Status);
        Assert.Equal(expected.Preview, plan.Merge);
        Assert.Equal(expected.Preview, result.Merge);
        Assert.Equal(expected.Bars, await Stored("USR-ADD"));
        Assert.Equal(DailyColumns, await ColumnTypes(DailyFile("USR-ADD")));
        Assert.Equal(TimeFrameAggregator.AggregateToPeriodStart(expected.Bars, TimeFrame.W1).Count, await CountRows(Path.Combine(_weekly, "USR-ADD.parquet")));
        Assert.Equal(TimeFrameAggregator.AggregateToPeriodStart(expected.Bars, TimeFrame.MN1).Count, await CountRows(Path.Combine(_monthly, "USR-ADD.parquet")));

        UserSeriesRegistryEntry entry = Assert.Single(await _registry.GetEntriesAsync());
        Assert.Equal(expected.Bars.Count, entry.RowCount);
        Assert.Equal(DateOnly.FromDateTime(expected.Bars[0].Timestamp), entry.FirstDate);
        Assert.Equal(DateOnly.FromDateTime(expected.Bars[^1].Timestamp), entry.LastDate);
        Assert.Empty(Leftovers());
    }

    // ---- metadata parity (rework T4): a user series holds every field of a registered ticker --------------------------------------------

    private static object MetadataValueFor(PropertyInfo property, int index)
    {
        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (type == typeof(decimal)) return 1000m + index + 0.25m; // exact in a double, so the stored DOUBLE reads back unchanged
        if (type == typeof(long)) return 5_000_000_000L + index; // beyond the int range
        if (type == typeof(bool)) return index % 2 == 0; // both true and false must survive (false is not "no value")
        if (type == typeof(DateTime)) return new DateTime(2026, 12, 10, 3, 4, 5, DateTimeKind.Unspecified).AddSeconds(index);
        if (type == typeof(string))
        {
            // Notes and the business summary are longer than the 10,000 characters the import dialog used to allow.
            return property.Name is nameof(TickerMetadata.Notes) or nameof(TickerMetadata.LongBusinessSummary)
                ? property.Name + ":" + new string('x', 12_000)
                : property.Name + "-" + index;
        }

        throw new InvalidOperationException($"No test value for {property.Name} ({property.PropertyType}).");
    }

    [Fact]
    public async Task AUserSeries_StoresEveryFieldOfARegisteredTickersMetadata_WithoutTheImportTextLimits()
    {
        await Import("full", Bars(new DateTime(2026, 1, 5), 5));
        PropertyInfo[] properties = typeof(TickerMetadata)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetIndexParameters().Length == 0 && property.SetMethod is not null)
            .ToArray();
        Assert.True(properties.Length >= 104, $"TickerMetadata exposes {properties.Length} writable properties; the registered-ticker model has 104.");

        object boxed = TickerMetadata.Unknown;
        for (int i = 0; i < properties.Length; i++)
        {
            properties[i].SetValue(boxed, MetadataValueFor(properties[i], i));
        }

        var meta = (TickerMetadata)boxed;

        await _provider.SaveMetadataAsync("USR-FULL", meta);
        MetadataDiskLoad load = await _provider.TryLoadStoredMetadataAsync("USR-FULL");

        Assert.False(load.ReadFailed);
        // Loading derives some ratios again from the stored raw fields (FundamentalsCalculator.CalculateDerived), for a registered ticker exactly as for a user series;
        // that is the existing behaviour, so the expected value is the saved record passed through the same derivation.
        TickerMetadata expected = FundamentalsCalculator.CalculateDerived(meta);
        var mismatches = properties
            .Where(property => !Equals(property.GetValue(expected), property.GetValue(load.Meta)))
            .Select(property => property.Name)
            .ToArray();
        Assert.Empty(mismatches);

        // Every field that the derivation leaves alone is stored and read back unchanged; there must be many (all the raw and user fields), not a handful.
        string[] untouched = properties.Where(property => Equals(property.GetValue(meta), property.GetValue(expected))).Select(property => property.Name).ToArray();
        Assert.True(untouched.Length >= 80, $"Only {untouched.Length} of {properties.Length} fields are compared as stored.");
        Assert.True(load.Meta.Notes!.Length > UserSeriesImportLimits.MaxNotesTextLength);
        Assert.True(load.Meta.LongBusinessSummary!.Length > UserSeriesImportLimits.MaxNotesTextLength);
        Assert.Contains(properties.Where(property => property.PropertyType == typeof(bool?)), property => Equals(property.GetValue(load.Meta), false)); // a stored false is not "no value"
        Assert.Single(await _registry.GetEntriesAsync());
        Assert.Equal(5, (await Stored("USR-FULL")).Count);
    }

    // ---- provisional dates (rework T3) ------------------------------------------------------------------------------------------------

    private static UserSeriesInsertOptions AppendAtEnd => new() { Mode = UserSeriesInsertMode.Append };

    [Fact]
    public async Task ANewSeries_IsMarkedProvisional_OnlyWhenTheRequestSaysSo()
    {
        UserSeriesImportResult marked = await _service.ImportAsync(NewRequest("prov", Bars(new DateTime(2026, 1, 5), 5)) with { ProvisionalDates = true });
        UserSeriesImportResult plain = await _service.ImportAsync(NewRequest("real", Bars(new DateTime(2026, 1, 5), 5)));

        Assert.Equal(UserSeriesImportStatus.Succeeded, marked.Status);
        Assert.Equal(UserSeriesImportStatus.Succeeded, plain.Status);
        IReadOnlyList<UserSeriesRegistryEntry> entries = await _registry.GetEntriesAsync();
        Assert.True(entries.Single(e => e.Symbol == "USR-PROV").ProvisionalDates);
        Assert.False(entries.Single(e => e.Symbol == "USR-REAL").ProvisionalDates);
        Assert.Contains("\"provisionalDates\": true", File.ReadAllText(_registry.FilePath));
        Assert.Contains("\"provisionalDates\": false", File.ReadAllText(_registry.FilePath));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task AnAppend_KeepsTheMark_OrRaisesIt_NeverLowersIt(bool before, bool incomingFlag, bool expected)
    {
        UserSeriesImportResult first = await _service.ImportAsync(NewRequest("grow", Bars(new DateTime(2026, 1, 5), 5)) with { ProvisionalDates = before });
        Assert.Equal(UserSeriesImportStatus.Succeeded, first.Status);

        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("grow", Bars(new DateTime(2026, 6, 1), 3), AppendAtEnd) with { ProvisionalDates = incomingFlag });

        Assert.Equal(UserSeriesImportStatus.Succeeded, result.Status);
        UserSeriesRegistryEntry entry = Assert.Single(await _registry.GetEntriesAsync());
        Assert.Equal(8, entry.RowCount);
        Assert.Equal(expected, entry.ProvisionalDates);
    }

    [Fact]
    public async Task ARequestWithoutTheFlag_ChangesNothingElse_InTheRegistryEntry()
    {
        await Import("same", Bars(new DateTime(2026, 1, 5), 30));

        UserSeriesRegistryEntry entry = Assert.Single(await _registry.GetEntriesAsync());
        Assert.Equal(("USR-SAME", 30, new DateOnly(2026, 1, 5), new DateOnly(2026, 2, 3), false), (entry.Symbol, entry.RowCount, entry.FirstDate, entry.LastDate, entry.ProvisionalDates));
    }

    [Fact]
    public async Task AProvisionalRequest_IsStillRefusedWhenABarIsOutsideTheDateRange()
    {
        var bars = new List<CandleData> { new(UserSeriesImportLimits.MaxDate.AddDays(1), 10m, 12m, 9m, 11m, 1) };

        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("late", bars) with { ProvisionalDates = true });

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.DateOutOfRange, result.ErrorCodes);
        Assert.False(File.Exists(_registry.FilePath));
    }

    [Fact]
    public async Task TheStoredBars_AreCopiedBitForBit_WhenBarsAreAdded()
    {
        // 123456.78 is stored as the float 123456.78125; read as a decimal and written again it would move (probe P-1).
        List<CandleData> existing = Bars(new DateTime(2026, 1, 5), 12, 123456.78m);
        await Import("big", existing);
        var before = await ReadStored(DailyFile("USR-BIG"));

        await _service.ImportAsync(AppendRequest("big", Bars(new DateTime(2026, 6, 1), 3, 123500.5m), new UserSeriesInsertOptions { Mode = UserSeriesInsertMode.Append }));
        var after = await ReadStored(DailyFile("USR-BIG"));

        Assert.Equal(15, after.Count);
        for (int i = 0; i < before.Count; i++)
        {
            Assert.Equal(BitConverter.SingleToInt32Bits(before[i].Open), BitConverter.SingleToInt32Bits(after[i].Open));
            Assert.Equal(BitConverter.SingleToInt32Bits(before[i].High), BitConverter.SingleToInt32Bits(after[i].High));
            Assert.Equal(BitConverter.SingleToInt32Bits(before[i].Low), BitConverter.SingleToInt32Bits(after[i].Low));
            Assert.Equal(BitConverter.SingleToInt32Bits(before[i].Close), BitConverter.SingleToInt32Bits(after[i].Close));
            Assert.Equal(before[i], after[i]);
        }

        Assert.NotEqual((float)Convert.ToDecimal(before[0].Open), before[0].Open);
    }

    [Fact]
    public async Task ShiftingTheLaterBars_MovesOnlyTheirDates_AndKeepsTheirFloatsAndTheDateType()
    {
        List<CandleData> existing = Bars(new DateTime(2026, 1, 5), 6, 123456.78m);
        await Import("shift", existing);
        var before = await ReadStored(DailyFile("USR-SHIFT"));
        var options = new UserSeriesInsertOptions { Mode = UserSeriesInsertMode.AtIndex, Index = 2, Adjustment = UserSeriesAdjustment.ShiftSuffix };

        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("shift", Bars(new DateTime(2030, 1, 1), 3, 200.25m), options));

        Assert.Equal(UserSeriesImportStatus.Succeeded, result.Status);
        int delta = result.Merge!.ShiftDeltaDays;
        Assert.True(delta > 0);
        var after = await ReadStored(DailyFile("USR-SHIFT"));
        Assert.Equal(9, after.Count);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(before[i], after[i]);
        }

        for (int i = 2; i < before.Count; i++)
        {
            var moved = after[i + 3];
            Assert.Equal(before[i].Date.AddDays(delta), moved.Date);
            Assert.Equal(BitConverter.SingleToInt32Bits(before[i].Close), BitConverter.SingleToInt32Bits(moved.Close));
            Assert.Equal(before[i].Volume, moved.Volume);
        }

        Assert.Equal(DailyColumns, await ColumnTypes(DailyFile("USR-SHIFT")));
    }

    [Fact]
    public async Task ADateConflictUnderTheFailPolicy_IsRefused_AndNoFileChanges()
    {
        List<CandleData> existing = Bars(new DateTime(2026, 1, 5), 5);
        await Import("clash", existing);
        string before = Hash(DailyFile("USR-CLASH"));
        string registry = Hash(_registry.FilePath);

        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("clash", Bars(new DateTime(2026, 1, 7), 2, 300.5m)));

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.DuplicateTimestamp, result.ErrorCodes);
        Assert.Equal(before, Hash(DailyFile("USR-CLASH")));
        Assert.Equal(registry, Hash(_registry.FilePath));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task SkippingEveryIncomingBar_ChangesNothing_AndSaysSo()
    {
        List<CandleData> existing = Bars(new DateTime(2026, 1, 5), 5);
        await Import("same", existing);
        string before = Hash(DailyFile("USR-SAME"));

        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("same", Bars(new DateTime(2026, 1, 6), 2, 300.5m),
            new UserSeriesInsertOptions { Conflict = UserSeriesConflictPolicy.SkipIncoming }));

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.NoValidRows, result.ErrorCodes);
        Assert.Equal(before, Hash(DailyFile("USR-SAME")));
    }

    [Fact]
    public async Task AddingToAnUnregisteredSymbol_IsRefused()
    {
        File.WriteAllBytes(DailyFile("USR-GHOST"), new byte[] { 1 });

        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("ghost", Bars(new DateTime(2026, 1, 5), 2)));

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.NotUserOwnedSeries, result.ErrorCodes);
    }

    [Fact]
    public async Task ARegisteredSeriesWhoseFileIsGone_IsNeverTreatedAsEmpty()
    {
        await Import("gone", Bars(new DateTime(2026, 1, 5), 4));
        File.Delete(DailyFile("USR-GONE"));

        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("gone", Bars(new DateTime(2026, 3, 1), 2)));

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.ExistingSeriesReadFailed, result.ErrorCodes);
        Assert.False(File.Exists(DailyFile("USR-GONE")));
    }

    [Fact]
    public async Task ADailyFileThatCannotBeRead_IsNeverTreatedAsEmpty()
    {
        await Import("junk", Bars(new DateTime(2026, 1, 5), 4));
        File.WriteAllBytes(DailyFile("USR-JUNK"), new byte[] { 9, 9, 9, 9, 9, 9 });
        string before = Hash(DailyFile("USR-JUNK"));

        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("junk", Bars(new DateTime(2026, 3, 1), 2)));

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.ExistingSeriesReadFailed, result.ErrorCodes);
        Assert.Equal(before, Hash(DailyFile("USR-JUNK")));
    }

    [Fact]
    public async Task AFileThatChangedAfterThePreview_IsRefusedWithoutTouchingIt()
    {
        await Import("moved", Bars(new DateTime(2026, 1, 5), 4));
        UserSeriesImportPlan plan = await _service.PreviewAsync(AppendRequest("moved", Bars(new DateTime(2026, 3, 1), 2)));
        File.SetLastWriteTimeUtc(DailyFile("USR-MOVED"), DateTime.UtcNow.AddMinutes(5));
        string before = Hash(DailyFile("USR-MOVED"));

        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("moved", Bars(new DateTime(2026, 3, 1), 2), fingerprint: plan.Fingerprint));

        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Contains(UserSeriesErrorCode.ExistingSeriesChanged, result.ErrorCodes);
        Assert.Equal(before, Hash(DailyFile("USR-MOVED")));
        Assert.Empty(Leftovers());
    }

    // ---- failure ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhenTheWeeklyAndMonthlyFilesFail_AnAddedSeriesIsPutBackExactly()
    {
        await Import("back", Bars(new DateTime(2026, 1, 5), 20, 123456.78m));
        string dailyBefore = Hash(DailyFile("USR-BACK"));
        string weeklyBefore = Hash(Path.Combine(_weekly, "USR-BACK.parquet"));
        string registryBefore = Hash(_registry.FilePath);
        _generator.FailNext = 1;

        UserSeriesImportResult result = await _service.ImportAsync(AppendRequest("back", Bars(new DateTime(2026, 6, 1), 3), new UserSeriesInsertOptions { Mode = UserSeriesInsertMode.Append }));

        Assert.Equal(UserSeriesImportStatus.RolledBack, result.Status);
        Assert.Contains(UserSeriesErrorCode.TimeframeGenerationFailed, result.ErrorCodes);
        Assert.Equal(dailyBefore, Hash(DailyFile("USR-BACK")));
        Assert.Equal(weeklyBefore, Hash(Path.Combine(_weekly, "USR-BACK.parquet")));
        Assert.Equal(registryBefore, Hash(_registry.FilePath));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task WhenTheWeeklyAndMonthlyFilesThrow_ANewSeriesLeavesNoFileAndNoEntry()
    {
        _generator.ThrowNext = 1;

        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("never", Bars(new DateTime(2026, 1, 5), 5)));

        Assert.Equal(UserSeriesImportStatus.RolledBack, result.Status);
        Assert.False(File.Exists(DailyFile("USR-NEVER")));
        Assert.False(File.Exists(_registry.FilePath));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task AnUnreadableRegistry_RefusesTheImport_AndTheRegistryIsNotOverwritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_registry.FilePath)!);
        File.WriteAllText(_registry.FilePath, "{ broken");

        UserSeriesImportPlan plan = await _service.PreviewAsync(NewRequest("reg", Bars(new DateTime(2026, 1, 5), 3)));
        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("reg", Bars(new DateTime(2026, 1, 5), 3)));

        Assert.False(plan.CanApply);
        Assert.Contains(UserSeriesErrorCode.RegistryUnreadable, plan.ErrorCodes);
        Assert.Equal(UserSeriesImportStatus.Rejected, result.Status);
        Assert.Equal("{ broken", File.ReadAllText(_registry.FilePath));
        Assert.Empty(Directory.GetFiles(_daily));
    }

    [Fact]
    public async Task ARegistryThatCannotBeWritten_LeavesTheBarsInPlace_AndSaysSo()
    {
        // The registry path is a directory, so it can be neither read as a file (it is "missing") nor replaced.
        Directory.CreateDirectory(_registry.FilePath);

        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("noreg", Bars(new DateTime(2026, 1, 5), 4)));

        Assert.Equal(UserSeriesImportStatus.SucceededRegistryFailed, result.Status);
        Assert.True(result.IsSuccess);
        Assert.Equal(4, (await Stored("USR-NOREG")).Count);
    }

    [Fact]
    public async Task ACancelledImport_ChangesNothing()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ImportAsync(NewRequest("stop", Bars(new DateTime(2026, 1, 5), 3)), cancelled.Token));

        Assert.Empty(Directory.GetFiles(_daily));
        Assert.False(File.Exists(_registry.FilePath));
    }

    [Fact]
    public async Task AReadOnlyDataFolder_RefusesBeforeAnythingElse()
    {
        var readOnly = new DataStorageState(new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, _root, "test"));
        UserSeriesImportService service = NewService(readOnly);

        await Assert.ThrowsAsync<DataStorageReadOnlyException>(() => service.ImportAsync(NewRequest("ro", Bars(new DateTime(2026, 1, 5), 3))));
        await Assert.ThrowsAsync<DataStorageReadOnlyException>(() => service.SaveMetadataAsync("ro", new UserSeriesMetadataInput { ShortName = "x" }));

        Assert.Empty(Directory.GetFiles(_daily));
        Assert.False(File.Exists(_registry.FilePath));
    }

    // ---- delete -------------------------------------------------------------------------------------------------------------------------

    private string[] FilesOf(string symbol) => new[]
    {
        DailyFile(symbol),
        Path.Combine(_weekly, symbol + ".parquet"),
        Path.Combine(_monthly, symbol + ".parquet"),
        Path.Combine(_metadata, symbol + ".meta.parquet"),
    };

    [Fact]
    public async Task Delete_RemovesTheRegistryEntryAndAllFourFiles_AndNothingElse()
    {
        string tickers = Path.Combine(_root, "tickers.json");
        string tickersBefore = Hash(tickers);
        await _service.ImportAsync(NewRequest("gone", Bars(new DateTime(2026, 1, 5), 30), new UserSeriesMetadataInput { ShortName = "Gone", Tag = "mine" }));
        await Import("stay", Bars(new DateTime(2026, 1, 5), 10));
        Assert.All(FilesOf("USR-GONE"), file => Assert.True(File.Exists(file), file));
        string stayHash = Hash(DailyFile("USR-STAY"));

        UserSeriesDeleteResult result = await _service.DeleteSeriesAsync("gone").WaitAsync(HangLimit);

        Assert.Equal(UserSeriesDeleteStatus.Deleted, result.Status);
        Assert.True(result.IsDeleted);
        Assert.Equal("USR-GONE", result.Symbol);
        Assert.Null(result.ErrorCode);
        Assert.Empty(result.LeftoverFiles);
        Assert.All(FilesOf("USR-GONE"), file => Assert.False(File.Exists(file), file));
        Assert.Equal(new[] { "USR-STAY" }, await _registry.GetSymbolsAsync());
        Assert.Equal(stayHash, Hash(DailyFile("USR-STAY")));
        Assert.Equal(tickersBefore, Hash(tickers));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Delete_AcceptsTheNameWithOrWithoutThePrefix()
    {
        await Import("twice", Bars(new DateTime(2026, 1, 5), 5));

        UserSeriesDeleteResult result = await _service.DeleteSeriesAsync("usr-twice");

        Assert.Equal(UserSeriesDeleteStatus.Deleted, result.Status);
        Assert.Equal("USR-TWICE", result.Symbol);
        Assert.Empty(await _registry.GetSymbolsAsync());
    }

    [Fact]
    public async Task Delete_OfASeriesThatIsNotRegistered_IsRefused_AndAnOrphanFileIsKept()
    {
        await Import("real", Bars(new DateTime(2026, 1, 5), 5));
        File.Copy(DailyFile("USR-REAL"), DailyFile("USR-ORPHAN"));

        UserSeriesDeleteResult orphan = await _service.DeleteSeriesAsync("orphan");
        UserSeriesDeleteResult invalid = await _service.DeleteSeriesAsync("bad name!");

        Assert.Equal(UserSeriesDeleteStatus.Rejected, orphan.Status);
        Assert.Equal(UserSeriesErrorCode.NotUserOwnedSeries, orphan.ErrorCode);
        Assert.Equal(UserSeriesDeleteStatus.Rejected, invalid.Status);
        Assert.Equal(UserSeriesErrorCode.SymbolInvalid, invalid.ErrorCode);
        Assert.False(invalid.IsDeleted);
        Assert.True(File.Exists(DailyFile("USR-ORPHAN")));
        Assert.True(File.Exists(DailyFile("USR-REAL")));
        Assert.Equal(new[] { "USR-REAL" }, await _registry.GetSymbolsAsync());
    }

    [Fact]
    public async Task Delete_WhenTheRegistryCannotBeWritten_ChangesNothing()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows is where an open handle decides whether Replace may run (a Unix file can be replaced and deleted while it is open)
        await Import("held", Bars(new DateTime(2026, 1, 5), 12));
        string[] before = FilesOf("USR-HELD").Where(File.Exists).Select(Hash).ToArray();

        UserSeriesDeleteResult result;
        // A reader that denies delete and write sharing makes the atomic replace of the registry fail; reading it stays possible.
        using (new FileStream(_registry.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = await _service.DeleteSeriesAsync("held").WaitAsync(HangLimit);
        }

        Assert.Equal(UserSeriesDeleteStatus.Rejected, result.Status);
        Assert.Equal(UserSeriesErrorCode.RegistryUnreadable, result.ErrorCode);
        Assert.Equal(new[] { "USR-HELD" }, await _registry.GetSymbolsAsync());
        Assert.Equal(before, FilesOf("USR-HELD").Where(File.Exists).Select(Hash).ToArray());
    }

    [Fact]
    public async Task Delete_WhenAFileCannotBeRemoved_ReportsItStaysProtected_AndAnImportOfTheSameNameRecovers()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows is where an open handle decides whether Delete may run (a Unix file can be deleted while it is open)
        await Import("stuck", Bars(new DateTime(2026, 1, 5), 12));
        UserSeriesDeleteResult result;
        using (new FileStream(DailyFile("USR-STUCK"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = await _service.DeleteSeriesAsync("stuck").WaitAsync(HangLimit);
        }

        Assert.Equal(UserSeriesDeleteStatus.DeletedWithLeftovers, result.Status);
        Assert.True(result.IsDeleted);
        Assert.Equal(new[] { "USR-STUCK.parquet" }, result.LeftoverFiles);
        Assert.Empty(await _registry.GetSymbolsAsync());
        Assert.False(File.Exists(Path.Combine(_weekly, "USR-STUCK.parquet")));
        Assert.True(File.Exists(DailyFile("USR-STUCK")));
        Assert.True(new UserSeriesGuard(_registry).IsReserved("USR-STUCK"));

        // The orphan is not a user-owned series any more, so the name is free again: a new import replaces the leftover file.
        List<CandleData> again = Bars(new DateTime(2026, 3, 2), 6);
        UserSeriesImportResult reimport = await _service.ImportAsync(NewRequest("stuck", again));

        Assert.Equal(UserSeriesImportStatus.Succeeded, reimport.Status);
        Assert.Equal(again, await Stored("USR-STUCK"));
        Assert.Equal(new[] { "USR-STUCK" }, await _registry.GetSymbolsAsync());
    }

    [Fact]
    public async Task Delete_ForgetsTheStoredTag_SoANewSeriesOfTheSameNameStartsClean()
    {
        await _service.ImportAsync(NewRequest("tagged", Bars(new DateTime(2026, 1, 5), 5), new UserSeriesMetadataInput { ShortName = "T", Tag = "mine" }));
        await _service.DeleteSeriesAsync("tagged");

        await Import("tagged", Bars(new DateTime(2026, 2, 2), 5));

        MetadataDiskLoad stored = await _provider.TryLoadStoredMetadataAsync("USR-TAGGED");
        Assert.True(string.IsNullOrEmpty(stored.Meta.Tag));
        Assert.False(File.Exists(FilesOf("USR-TAGGED")[3]));
    }

    [Fact]
    public async Task Delete_InAReadOnlyDataFolder_ThrowsBeforeAnythingElse()
    {
        await Import("kept", Bars(new DateTime(2026, 1, 5), 5));
        var readOnly = new DataStorageState(new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, _root, "test"));

        await Assert.ThrowsAsync<DataStorageReadOnlyException>(() => NewService(readOnly).DeleteSeriesAsync("kept"));

        Assert.True(File.Exists(DailyFile("USR-KEPT")));
        Assert.Equal(new[] { "USR-KEPT" }, await _registry.GetSymbolsAsync());
    }

    // ---- metadata -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MetadataGivenWithTheBars_IsStoredAndReadBack()
    {
        var metadata = new UserSeriesMetadataInput { ShortName = "My index", LongName = "My own index", Sector = "Index", Currency = "JPY", Tag = "mine", Notes = "first import" };

        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("meta", Bars(new DateTime(2026, 1, 5), 5), metadata)).WaitAsync(HangLimit);

        Assert.Equal(UserSeriesImportStatus.Succeeded, result.Status);
        MetadataDiskLoad stored = await _provider.TryLoadStoredMetadataAsync("USR-META");
        Assert.False(stored.ReadFailed);
        Assert.Equal("My index", stored.Meta.ShortName);
        Assert.Equal("My own index", stored.Meta.LongName);
        Assert.Equal("Index", stored.Meta.Sector);
        Assert.Equal("JPY", stored.Meta.Currency);
        Assert.Equal("mine", stored.Meta.Tag);
        Assert.Equal("first import", stored.Meta.Notes);
        Assert.NotNull(stored.Meta.MetadataLastUpdated);
        Assert.Equal("My index", (await _provider.GetMetadataAsync("USR-META")).ShortName);
    }

    [Fact]
    public async Task WithoutMetadata_NoMetadataFileIsWritten()
    {
        await Import("plain", Bars(new DateTime(2026, 1, 5), 3));

        Assert.False(File.Exists(Path.Combine(_metadata, "USR-PLAIN.meta.parquet")));
    }

    [Fact]
    public async Task AMetadataUpdate_KeepsTheFieldsItDoesNotMention()
    {
        await _service.ImportAsync(NewRequest("keep", Bars(new DateTime(2026, 1, 5), 3), new UserSeriesMetadataInput { ShortName = "Keep", Sector = "Index", Tag = "a" }));

        UserSeriesMetadataSaveResult saved = await _service.SaveMetadataAsync("keep", new UserSeriesMetadataInput { Currency = "USD", Tag = "b" });

        Assert.True(saved.Succeeded, saved.Detail);
        MetadataDiskLoad stored = await _provider.TryLoadStoredMetadataAsync("USR-KEEP");
        Assert.Equal("Keep", stored.Meta.ShortName);
        Assert.Equal("Index", stored.Meta.Sector);
        Assert.Equal("USD", stored.Meta.Currency);
        Assert.Equal("b", stored.Meta.Tag);
    }

    [Fact]
    public async Task AMetadataFileThatCannotBeWritten_KeepsTheBars_AndReportsAPartialSuccess()
    {
        // A directory where the metadata file belongs: the existing writer logs and swallows the failure, the read-back finds the value missing.
        Directory.CreateDirectory(Path.Combine(_metadata, "USR-MF.meta.parquet"));

        UserSeriesImportResult result = await _service.ImportAsync(NewRequest("mf", Bars(new DateTime(2026, 1, 5), 4), new UserSeriesMetadataInput { ShortName = "Lost" })).WaitAsync(HangLimit);

        Assert.Equal(UserSeriesImportStatus.SucceededMetadataFailed, result.Status);
        Assert.Contains(UserSeriesErrorCode.MetadataWriteFailed, result.ErrorCodes);
        Assert.Equal(4, (await Stored("USR-MF")).Count);
        Assert.Equal("USR-MF", Assert.Single(await _registry.GetEntriesAsync()).Symbol);
    }

    [Fact]
    public async Task MetadataOfAnUnregisteredOrTooLongField_IsRefused()
    {
        UserSeriesMetadataSaveResult unregistered = await _service.SaveMetadataAsync("nobody", new UserSeriesMetadataInput { ShortName = "x" });
        await Import("long", Bars(new DateTime(2026, 1, 5), 3));
        UserSeriesMetadataSaveResult tooLong = await _service.SaveMetadataAsync("long", new UserSeriesMetadataInput { ShortName = new string('x', UserSeriesImportLimits.MaxMetadataTextLength + 1) });

        Assert.False(unregistered.Succeeded);
        Assert.Equal(UserSeriesErrorCode.NotUserOwnedSeries, unregistered.ErrorCode);
        Assert.False(tooLong.Succeeded);
        Assert.Equal(UserSeriesErrorCode.MetadataFieldInvalid, tooLong.ErrorCode);
    }

    // ---- locks --------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ConcurrentImports_WithMetadata_NeverDeadlock_AndTheSameNameIsImportedOnce()
    {
        var metadata = new UserSeriesMetadataInput { ShortName = "Concurrent" };

        Task<UserSeriesImportResult> one = _service.ImportAsync(NewRequest("conc1", Bars(new DateTime(2026, 1, 5), 5), metadata));
        Task<UserSeriesImportResult> two = _service.ImportAsync(NewRequest("conc2", Bars(new DateTime(2026, 1, 5), 6), metadata));
        Task<UserSeriesImportResult> twoAgain = _service.ImportAsync(NewRequest("conc2", Bars(new DateTime(2026, 1, 5), 7), metadata));
        UserSeriesImportResult[] results = await Task.WhenAll(one, two, twoAgain).WaitAsync(HangLimit);

        Assert.Equal(UserSeriesImportStatus.Succeeded, results[0].Status);
        Assert.Equal(1, new[] { results[1], results[2] }.Count(r => r.Status == UserSeriesImportStatus.Succeeded));
        Assert.Equal(1, new[] { results[1], results[2] }.Count(r => r.Status == UserSeriesImportStatus.Rejected && r.ErrorCodes.Contains(UserSeriesErrorCode.SymbolExists)));
        Assert.Equal(new[] { "USR-CONC1", "USR-CONC2" }, await _registry.GetSymbolsAsync());
        Assert.Equal("Concurrent", (await _provider.TryLoadStoredMetadataAsync("USR-CONC2")).Meta.ShortName);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task AnImportRunsNormally_WhileAnotherSymbolIsRead()
    {
        await Import("reada", Bars(new DateTime(2026, 1, 5), 50));

        Task<IReadOnlyList<CandleData>> read = Stored("USR-READA");
        Task<UserSeriesImportResult> write = _service.ImportAsync(NewRequest("readb", Bars(new DateTime(2026, 1, 5), 50)));
        await Task.WhenAll(read, write).WaitAsync(HangLimit);

        Assert.Equal(UserSeriesImportStatus.Succeeded, write.Result.Status);
        Assert.Equal(50, read.Result.Count);
    }

    // ---- the existing code stays as it was ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheSharedWeeklyAndMonthlyGenerator_StillWritesTheSameFilesForAMarketSymbol()
    {
        List<CandleData> bars = Bars(new DateTime(2026, 1, 5), 40);

        bool ok = await new TimeFrameParquetGenerator(_db, Options.Create(_settings), NullLogger<TimeFrameParquetGenerator>.Instance).GenerateForSymbolAsync("MKT", bars);

        Assert.True(ok);
        Assert.Equal(TimeFrameAggregator.AggregateToPeriodStart(bars, TimeFrame.W1).Count, await CountRows(Path.Combine(_weekly, "MKT.parquet")));
        Assert.Equal(TimeFrameAggregator.AggregateToPeriodStart(bars, TimeFrame.MN1).Count, await CountRows(Path.Combine(_monthly, "MKT.parquet")));
        Assert.Equal("date:DATE,open:FLOAT,high:FLOAT,low:FLOAT,close:FLOAT,volume:BIGINT", await ColumnTypes(Path.Combine(_weekly, "MKT.parquet")));
    }

    /// <summary>The real weekly/monthly generator, which can be told to fail or throw once.</summary>
    private sealed class ToggleGenerator : ITimeFrameParquetGenerator
    {
        private readonly ITimeFrameParquetGenerator _inner;

        public ToggleGenerator(ITimeFrameParquetGenerator inner) => _inner = inner;

        public int FailNext { get; set; }

        public int ThrowNext { get; set; }

        public Task<int> GenerateAsync(string? symbol = null, CancellationToken cancellationToken = default) => _inner.GenerateAsync(symbol, cancellationToken);

        public Task<bool> GenerateForSymbolAsync(string symbol, IReadOnlyList<CandleData> dailyBars, CancellationToken cancellationToken = default)
        {
            if (ThrowNext > 0)
            {
                ThrowNext--;
                throw new IOException("injected failure");
            }

            if (FailNext > 0)
            {
                FailNext--;
                return Task.FromResult(false);
            }

            return _inner.GenerateForSymbolAsync(symbol, dailyBars, cancellationToken);
        }
    }
}
