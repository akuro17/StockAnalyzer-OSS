#nullable enable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Globalization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using Xunit.Abstractions;
using StockAnalyzer.Core.Tests.TestHelpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class TimeFrameParquetGeneratorTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly DuckDBConnectionManager _dbManager;
    private readonly IOptions<MarketDataSettings> _settings;
    private readonly TimeFrameParquetGenerator _generator;

    private readonly ITestOutputHelper _output;
    private readonly bool _retainEvidence;
    public TimeFrameParquetGeneratorTests(ITestOutputHelper output)
    {
        _output = output;
        string? evidenceRoot = Environment.GetEnvironmentVariable("SA_L10_EVIDENCE_ROOT");
        _retainEvidence = !string.IsNullOrEmpty(evidenceRoot);
        _tempRoot = Path.Combine(evidenceRoot ?? Path.GetTempPath(), "sa_tf_gen_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);

        var dailyDir = Path.Combine(_tempRoot, "Daily");
        var weeklyDir = Path.Combine(_tempRoot, "Weekly");
        var monthlyDir = Path.Combine(_tempRoot, "Monthly");
        Directory.CreateDirectory(dailyDir);
        Directory.CreateDirectory(weeklyDir);
        Directory.CreateDirectory(monthlyDir);

        _settings = Options.Create(new MarketDataSettings
        {
            DailyDataPath = dailyDir,
            WeeklyDataPath = weeklyDir,
            MonthlyDataPath = monthlyDir,
        });

        _dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        _generator = new TimeFrameParquetGenerator(_dbManager, _settings, NullLogger<TimeFrameParquetGenerator>.Instance);
        Evidence("runtime", new { RuntimeInformation.FrameworkDescription, Version = Environment.Version.ToString(), Environment.ProcessId,
            Core = BoundAssembly(typeof(TimeFrameParquetGenerator)), Test = BoundAssembly(GetType()) });
    }

    public void Dispose()
    {
        Evidence("final-files", Directory.GetFiles(_tempRoot, "*", SearchOption.AllDirectories).Where(p => Path.GetFileName(p) != "evidence.jsonl").Select(p => new { Path = p, Sha256 = Hash(p) }));
        _dbManager.Dispose();
        if (_retainEvidence) return;
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch { }
    }

    private static List<CandleData> CreateDailyBars(DateTime startDate, int count)
    {
        var bars = new List<CandleData>();
        decimal price = 100m;
        for (int i = 0; i < count; i++)
        {
            var date = startDate.AddDays(i);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            decimal open = price;
            decimal high = price + 5m;
            decimal low = price - 2m;
            decimal close = price + 1m;
            long volume = 1000L + i * 10;
            bars.Add(new CandleData(date, open, high, low, close, volume));
            price += 1m;
        }
        return bars;
    }

    [Fact]
    public async Task GenerateForSymbolAsync_WithValidBars_GeneratesWeeklyAndMonthlyParquetFiles()
    {
        const string symbol = "TEST1";
        // 4 weeks of daily bars starting Monday 2024-01-08
        var dailyBars = CreateDailyBars(new DateTime(2024, 1, 8), 28);

        bool success = await _generator.GenerateForSymbolAsync(symbol, dailyBars);
        Assert.True(success);

        var weeklyFile = Path.Combine(_settings.Value.WeeklyDataPath!, $"{symbol}.parquet");
        var monthlyFile = Path.Combine(_settings.Value.MonthlyDataPath!, $"{symbol}.parquet");

        Assert.True(File.Exists(weeklyFile), "Weekly Parquet file must exist.");
        Assert.True(File.Exists(monthlyFile), "Monthly Parquet file must exist.");

        var expectedWeekly = TimeFrameAggregator.AggregateToPeriodStart(dailyBars, TimeFrame.W1);
        var expectedMonthly = TimeFrameAggregator.AggregateToPeriodStart(dailyBars, TimeFrame.MN1);

        // Verify weekly contents
        using (await _dbManager.AcquireLockAsync("TestVerify"))
        {
            var conn = (DbConnection)_dbManager.GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT date, open, high, low, close, volume FROM read_parquet('{weeklyFile.Replace('\\', '/')}') ORDER BY date ASC;";
            using var reader = await cmd.ExecuteReaderAsync();

            int count = 0;
            while (await reader.ReadAsync())
            {
                Assert.True(count < expectedWeekly.Count);
                var exp = expectedWeekly[count];
                var expDate = TimeFrameAggregator.PeriodStart(exp.Timestamp, TimeFrame.W1).Date;

                Assert.Equal(expDate, reader.GetDateTime(0).Date);
                Assert.Equal(DayOfWeek.Monday, reader.GetDateTime(0).DayOfWeek);
                Assert.Equal((float)exp.Open, Convert.ToSingle(reader.GetValue(1)));
                Assert.Equal((float)exp.High, Convert.ToSingle(reader.GetValue(2)));
                Assert.Equal((float)exp.Low, Convert.ToSingle(reader.GetValue(3)));
                Assert.Equal((float)exp.Close, Convert.ToSingle(reader.GetValue(4)));
                Assert.Equal(exp.Volume, Convert.ToInt64(reader.GetValue(5)));
                count++;
            }
            Assert.Equal(expectedWeekly.Count, count);
        }

        // Verify monthly contents
        using (await _dbManager.AcquireLockAsync("TestVerifyMonthly"))
        {
            var conn = (DbConnection)_dbManager.GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT date, open, high, low, close, volume FROM read_parquet('{monthlyFile.Replace('\\', '/')}') ORDER BY date ASC;";
            using var reader = await cmd.ExecuteReaderAsync();

            int count = 0;
            while (await reader.ReadAsync())
            {
                Assert.True(count < expectedMonthly.Count);
                var exp = expectedMonthly[count];
                var expDate = TimeFrameAggregator.PeriodStart(exp.Timestamp, TimeFrame.MN1).Date;

                Assert.Equal(expDate, reader.GetDateTime(0).Date);
                Assert.Equal(1, reader.GetDateTime(0).Day);
                Assert.Equal((float)exp.Open, Convert.ToSingle(reader.GetValue(1)));
                Assert.Equal((float)exp.High, Convert.ToSingle(reader.GetValue(2)));
                Assert.Equal((float)exp.Low, Convert.ToSingle(reader.GetValue(3)));
                Assert.Equal((float)exp.Close, Convert.ToSingle(reader.GetValue(4)));
                Assert.Equal(exp.Volume, Convert.ToInt64(reader.GetValue(5)));
                count++;
            }
            Assert.Equal(expectedMonthly.Count, count);
        }
    }

    [Fact]
    public async Task GenerateForSymbolAsync_WithEmptyBars_ReturnsFalse_AndPreservesExistingFiles()
    {
        const string symbol = "EMPTYTEST";
        var weeklyFile = Path.Combine(_settings.Value.WeeklyDataPath!, $"{symbol}.parquet");
        var monthlyFile = Path.Combine(_settings.Value.MonthlyDataPath!, $"{symbol}.parquet");

        await File.WriteAllTextAsync(weeklyFile, "PRIOR_WEEKLY");
        await File.WriteAllTextAsync(monthlyFile, "PRIOR_MONTHLY");

        bool success = await _generator.GenerateForSymbolAsync(symbol, Array.Empty<CandleData>());
        Assert.False(success);

        Assert.Equal("PRIOR_WEEKLY", await File.ReadAllTextAsync(weeklyFile));
        Assert.Equal("PRIOR_MONTHLY", await File.ReadAllTextAsync(monthlyFile));
    }

    [Fact]
    public async Task GenerateAsync_MissingDailyFile_ReturnsFailureCount()
    {
        int failed = await _generator.GenerateAsync("NON_EXISTENT_SYMBOL");
        Assert.Equal(1, failed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleDiagnostics_UsesOnlyTheOriginalEvaluation(bool includeEntry)
    {
        const string symbol = "AAA";
        await WriteDailyParquetAsync(symbol, CreateDailyBars(new DateTime(2026, 1, 6), 1));
        var entry = includeEntry ? new OhlcQuarantineEntry(symbol, 1, 1, 1, 0, null,
            [nameof(CandleViolationCode.LowAboveClose)], DateTimeOffset.UnixEpoch) : null;
        var store = new Mock<IOhlcQuarantineStore>(MockBehavior.Strict);
        store.Setup(s => s.EvaluateSymbolAsync(symbol, CancellationToken.None))
            .ReturnsAsync(new OhlcQuarantineStatus(true, entry, false));
        var generator = new TimeFrameParquetGenerator(_dbManager, _settings, quarantineStore: store.Object);
        var result = await generator.GenerateSingleWithDiagnosticsAsync(symbol, default);
        Assert.Equal(1, result.Failed);
        Assert.Same(entry, result.Blocked);
        store.Verify(s => s.EvaluateSymbolAsync(symbol, CancellationToken.None), Times.Once);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SingleDiagnostics_RawRejectionAndCorruptManifestHaveNoDecisionEntry()
    {
        const string symbol = "AAA";
        await WriteDailyParquetAsync(symbol, [Bar(2022, 5, 17, 2622, 2643, 2601, 2599, 1354000)]);
        var store = new OhlcQuarantineStore(_dbManager, _settings);
        var generator = new TimeFrameParquetGenerator(_dbManager, _settings, quarantineStore: store);
        foreach (var source in new[] { _generator, generator })
        {
            var result = await source.GenerateSingleWithDiagnosticsAsync(symbol, default);
            Assert.Equal(1, result.Failed);
            Assert.Null(result.Blocked);
        }
        Assert.True(File.Exists(store.ManifestPath));
        File.WriteAllText(store.ManifestPath, "{");
        var corrupt = await generator.GenerateSingleWithDiagnosticsAsync(symbol, default);
        Assert.Equal(1, corrupt.Failed);
        Assert.Null(corrupt.Blocked);
    }

    [Fact]
    public async Task GenerateAsync_AllSymbols_GeneratesFromDailyParquetFolder()
    {
        // Setup two tickers in Daily folder
        var ticker1Bars = CreateDailyBars(new DateTime(2024, 2, 5), 14);
        var ticker2Bars = CreateDailyBars(new DateTime(2024, 3, 4), 14);

        await WriteDailyParquetAsync("SYM1", ticker1Bars);
        await WriteDailyParquetAsync("SYM2", ticker2Bars);

        int failed = await _generator.GenerateAsync(null);
        Assert.Equal(0, failed);

        Assert.True(File.Exists(Path.Combine(_settings.Value.WeeklyDataPath!, "SYM1.parquet")));
        Assert.True(File.Exists(Path.Combine(_settings.Value.MonthlyDataPath!, "SYM1.parquet")));
        Assert.True(File.Exists(Path.Combine(_settings.Value.WeeklyDataPath!, "SYM2.parquet")));
        Assert.True(File.Exists(Path.Combine(_settings.Value.MonthlyDataPath!, "SYM2.parquet")));
    }

    /// <summary>The stored files follow the shared golden vectors: the production path (daily Parquet in, weekly and monthly Parquet out).</summary>
    [Theory]
    [MemberData(nameof(GoldenVectorIds))]
    public async Task GenerateAsync_FromDailyParquet_WritesTheBarsAndDatesOfTheGoldenVector(string vectorId)
    {
        GoldenVector vector = TimeFrameGoldenVectors.Get(vectorId);
        const string symbol = "GOLDEN";
        await WriteDailyParquetAsync(symbol, vector.DailyBars);

        Assert.Equal(0, await _generator.GenerateAsync(symbol));

        await AssertFileMatchesAsync(Path.Combine(_settings.Value.WeeklyDataPath!, $"{symbol}.parquet"), vector.Weekly, $"{vectorId} weekly");
        await AssertFileMatchesAsync(Path.Combine(_settings.Value.MonthlyDataPath!, $"{symbol}.parquet"), vector.Monthly, $"{vectorId} monthly");
    }

    public static IEnumerable<object[]> GoldenVectorIds() => TimeFrameGoldenVectors.Ids();

    private async Task AssertFileMatchesAsync(string parquetPath, IReadOnlyList<GoldenBar> expected, string at)
    {
        Assert.True(File.Exists(parquetPath), $"{at}: file must exist");
        using (await _dbManager.AcquireLockAsync("TestVerifyGolden"))
        {
            var conn = (DbConnection)_dbManager.GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT date, open, high, low, close, volume FROM read_parquet('{parquetPath.Replace('\\', '/')}') ORDER BY date ASC;";
            using var reader = await cmd.ExecuteReaderAsync();

            int index = 0;
            while (await reader.ReadAsync())
            {
                Assert.True(index < expected.Count, $"{at}: more rows than the vector expects");
                GoldenBar bar = expected[index];
                Assert.True(bar.ParquetTimestamp == reader.GetDateTime(0).Date, $"{at} #{index}: date {reader.GetDateTime(0):yyyy-MM-dd}, expected {bar.ParquetTimestamp:yyyy-MM-dd}");
                Assert.Equal((float)bar.Open, Convert.ToSingle(reader.GetValue(1)));
                Assert.Equal((float)bar.High, Convert.ToSingle(reader.GetValue(2)));
                Assert.Equal((float)bar.Low, Convert.ToSingle(reader.GetValue(3)));
                Assert.Equal((float)bar.Close, Convert.ToSingle(reader.GetValue(4)));
                Assert.Equal(bar.Volume, Convert.ToInt64(reader.GetValue(5)));
                index++;
            }

            Assert.Equal(expected.Count, index);
        }
    }

    private async Task WriteDailyParquetAsync(string symbol, IReadOnlyList<CandleData> bars)
    {
        var dailyPath = Path.Combine(_settings.Value.DailyDataPath!, $"{symbol}.parquet");
        using (await _dbManager.AcquireLockAsync("WriteTestDaily"))
        {
            var conn = (DbConnection)_dbManager.GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TEMPORARY TABLE temp_test_daily (date DATE, open FLOAT, high FLOAT, low FLOAT, close FLOAT, volume BIGINT);";
            await cmd.ExecuteNonQueryAsync();

            try
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("INSERT INTO temp_test_daily VALUES ");
                for (int i = 0; i < bars.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    var b = bars[i];
                    sb.Append(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"('{b.Timestamp:yyyy-MM-dd}',{(float)b.Open},{(float)b.High},{(float)b.Low},{(float)b.Close},{b.Volume})"));
                }
                sb.Append(';');
                using var insertCmd = conn.CreateCommand();
                insertCmd.CommandText = sb.ToString();
                await insertCmd.ExecuteNonQueryAsync();

                using var copyCmd = conn.CreateCommand();
                copyCmd.CommandText = $"COPY (SELECT * FROM temp_test_daily ORDER BY date ASC) TO '{dailyPath.Replace('\\', '/')}' (FORMAT PARQUET);";
                await copyCmd.ExecuteNonQueryAsync();
            }
            finally
            {
                using var dropCmd = conn.CreateCommand();
                dropCmd.CommandText = "DROP TABLE IF EXISTS temp_test_daily;";
                await dropCmd.ExecuteNonQueryAsync();
            }
        }
    }
    private static object BoundAssembly(Type type) => new
    {
        type.Assembly.Location,
        Sha256 = Hash(type.Assembly.Location),
        TargetFramework = type.Assembly.GetCustomAttributes(typeof(System.Runtime.Versioning.TargetFrameworkAttribute), false)
            .Cast<System.Runtime.Versioning.TargetFrameworkAttribute>().Single().FrameworkName
    };

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private void Evidence(string name, object data)
    {
        string json = JsonSerializer.Serialize(new { name, data });
        File.AppendAllText(Path.Combine(_tempRoot, "evidence.jsonl"), json + Environment.NewLine);
        _output.WriteLine(json);
        _output.WriteLine("Fixture root: " + _tempRoot);
    }

    private static readonly string[] RequiredColumns = { "date", "open", "high", "low", "close", "volume" };
    private static readonly string[] ValidCells = { "DATE '2026-01-06'", "10::FLOAT", "13::FLOAT", "9::FLOAT", "12::FLOAT", "42::BIGINT" };
    private string FileFor(string frame, string symbol) => Path.Combine(_tempRoot, frame, symbol + ".parquet");
    private static string SqlPath(string path) => ParquetMarketDataProvider.FormatDuckDbPath(path);
    private static string RawText(object value) => value is DBNull ? "<NULL>" : value is DateTime dt
        ? dt.ToString("O", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture)!;

    private async Task WriteRawAsync(string symbol, string query)
    {
        using var lease = await _dbManager.AcquireLockAsync("L10F01WriteRaw");
        using var command = ((DbConnection)_dbManager.GetConnection()).CreateCommand();
        command.CommandText = $"COPY ({query}) TO '{SqlPath(FileFor("Daily", symbol))}' (FORMAT PARQUET)";
        await command.ExecuteNonQueryAsync();
    }

    private async Task<List<object[]>> ReadRawAsync(string path)
    {
        using var lease = await _dbManager.AcquireLockAsync("L10F01ReadRaw");
        using var command = ((DbConnection)_dbManager.GetConnection()).CreateCommand();
        command.CommandText = $"SELECT * FROM read_parquet('{SqlPath(path)}')";
        using var reader = await command.ExecuteReaderAsync();
        var columns = Enumerable.Range(0, reader.FieldCount).Select(i => new { Name = reader.GetName(i), Type = reader.GetDataTypeName(i) }).ToArray();
        var rows = new List<object[]>();
        while (await reader.ReadAsync())
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            rows.Add(row);
        }
        Evidence("raw-file", new { path, Sha256 = Hash(path), columns,
            rows = rows.Select(r => r.Select(v => new { Type = v.GetType().FullName, Value = RawText(v) })) });
        return rows;
    }

    private static CandleData Bar(int year, int month, int day, decimal o, decimal h, decimal l, decimal c, long v)
        => new(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc), o, h, l, c, v);

    private async Task AssertDerivedAsync(string symbol, CandleData[] weekly, CandleData[] monthly)
    {
        var service = new ParquetDataService(_dbManager, _settings, NullLogger<ParquetDataService>.Instance);
        foreach (var (frame, name, expected) in new[] { (TimeFrame.W1, "Weekly", weekly), (TimeFrame.MN1, "Monthly", monthly) })
        {
            var raw = await ReadRawAsync(FileFor(name, symbol));
            using (var lease = await _dbManager.AcquireLockAsync("L10F01Schema"))
            {
                using var command = ((DbConnection)_dbManager.GetConnection()).CreateCommand();
                command.CommandText = $"SELECT * FROM read_parquet('{SqlPath(FileFor(name, symbol))}') LIMIT 0";
                using var reader = await command.ExecuteReaderAsync();
                Assert.Equal(RequiredColumns, Enumerable.Range(0, reader.FieldCount).Select(reader.GetName));
                Assert.Equal(new[] { typeof(DateOnly), typeof(float), typeof(float), typeof(float), typeof(float), typeof(long) },
                    Enumerable.Range(0, reader.FieldCount).Select(reader.GetFieldType));
            }
            Assert.Equal(expected.Length, raw.Count);
            var actual = raw.Select(r => new CandleData(DateTime.SpecifyKind(((DateOnly)r[0]).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc),
                Convert.ToDecimal(r[1]), Convert.ToDecimal(r[2]), Convert.ToDecimal(r[3]), Convert.ToDecimal(r[4]), (long)r[5])).ToArray();
            for (int i = 0; i < expected.Length; i++)
                Evidence("comparison", new { symbol, frame = name, index = i, expected = expected[i], actual = actual[i],
                    difference = new { DateTicks = (actual[i].Timestamp - expected[i].Timestamp).Ticks,
                        Open = actual[i].Open - expected[i].Open, High = actual[i].High - expected[i].High,
                        Low = actual[i].Low - expected[i].Low, Close = actual[i].Close - expected[i].Close,
                        Volume = actual[i].Volume - expected[i].Volume }, tolerance = 0 });
            Assert.Equal(expected, actual);
            var normal = await service.LoadCandlesAsync(symbol, frame, 0, includePartialBar: true);
            Evidence("normal-reader", new { symbol, frame = name, count = 0, includePartialBar = true, rows = normal });
            Assert.Equal(expected, normal);
            Assert.Equal(expected, await service.LoadCandlesAsync(symbol, frame, 0));
            Assert.Equal(expected.TakeLast(1), await service.LoadCandlesAsync(symbol, frame, 1, true));
        }
    }

    [Theory]
    [InlineData("CL=F", -2, -1, -3, -2, 0)]
    [InlineData("ZERO=F", 0, 0, 0, 0, 0)]
    [InlineData("POS=F", 10, 13, 9, 12, 42)]
    [InlineData("CROSS=F", -1, 3, -4, 2, 58)]
    public async Task L10F01_SignedSingleRows_PersistAndReadExactly(string symbol, int o, int h, int l, int c, long v)
    {
        Assert.Equal(8, Environment.Version.Major);
        await WriteDailyParquetAsync(symbol, new[] { Bar(2026, 1, 6, o, h, l, c, v) });
        await ReadRawAsync(FileFor("Daily", symbol));
        string dailyHash = Hash(FileFor("Daily", symbol));
        Assert.Equal(0, await _generator.GenerateAsync(symbol));
        await AssertDerivedAsync(symbol, new[] { Bar(2026, 1, 5, o, h, l, c, v) }, new[] { Bar(2026, 1, 1, o, h, l, c, v) });
        Assert.Equal(dailyHash, Hash(FileFor("Daily", symbol)));
        var reader = new ParquetDataService(_dbManager, _settings);
        Assert.Empty(await reader.LoadCandlesAsync(symbol, TimeFrame.W1, 0, false));
        Assert.Empty(await reader.LoadCandlesAsync(symbol, TimeFrame.MN1, 0, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task L10F01_MixedAndZeroCloseSeries_KeepEveryContribution(bool zeroClose)
    {
        const string symbol = "MIX=F";
        var first = zeroClose ? Bar(2026, 1, 6, 0, 1, -3, 0, 42) : Bar(2026, 1, 6, -2, -1, -3, -2, 42);
        await WriteDailyParquetAsync(symbol, new[] { first, Bar(2026, 1, 7, -1, 3, -4, 2, 58) });
        await ReadRawAsync(FileFor("Daily", symbol));
        Assert.Equal(0, await _generator.GenerateAsync(symbol));
        await AssertDerivedAsync(symbol, new[] { Bar(2026, 1, 5, first.Open, 3, -4, 2, 100) },
            new[] { Bar(2026, 1, 1, first.Open, 3, -4, 2, 100) });
    }

    [Fact]
    public async Task L10F01_BoundariesAndDuplicateDay_UseIndependentExactExpectations()
    {
        const string symbol = "BOUND=F";
        await WriteRawAsync(symbol, "SELECT * FROM (VALUES " +
            "(TIMESTAMP '2026-01-29 12:00:00',-2::FLOAT,1::FLOAT,-3::FLOAT,0::FLOAT,10::BIGINT)," +
            "(TIMESTAMP '2026-01-30 12:00:00',0,3,-4,2,20)," +
            "(TIMESTAMP '2026-02-01 12:00:00',3,5,0,4,30)," +
            "(TIMESTAMP '2026-02-02 09:00:00',99,100,98,99,999)," +
            "(TIMESTAMP '2026-02-02 15:00:00',7,10,6,9,40)) t(date,open,high,low,close,volume)");
        await ReadRawAsync(FileFor("Daily", symbol));
        Assert.Equal(0, await _generator.GenerateAsync(symbol));
        var weekly = new[] { Bar(2026, 1, 26, -2, 5, -4, 4, 60), Bar(2026, 2, 2, 7, 10, 6, 9, 40) };
        var monthly = new[] { Bar(2026, 1, 1, -2, 3, -4, 2, 30), Bar(2026, 2, 1, 3, 10, 0, 9, 70) };
        await AssertDerivedAsync(symbol, weekly, monthly);
        var reader = new ParquetDataService(_dbManager, _settings);
        foreach (var (frame, expected) in new[] { (TimeFrame.W1, weekly[0]), (TimeFrame.MN1, monthly[0]) })
        {
            var actual = await reader.LoadCandlesAsync(symbol, frame, 0, false);
            Evidence("partial-excluded", new { frame, expected, actual });
            Assert.Equal(new[] { expected }, actual);
            Assert.Equal(new[] { expected }, await reader.LoadCandlesAsync(symbol, frame, 1, false));
        }
    }

    public static IEnumerable<object[]> L10F01SymbolCases()
    {
        foreach (string s in new[] { "A=F", "1=f", "cl=f", new string('A', TickerSymbolLimits.FileSafetyMaxLength - 2) + "=F" })
            yield return new object[] { s, true };
        // A non-ASCII root is not eligible for strict continuous-futures derivation.
        foreach (string s in new[] { "=F", "A=F=F", "A-B=F", "A.B=F", "^A=F", "\u682A=F", "AAA", "^GSPC", "EURUSD=X",
            new string('A', TickerSymbolLimits.FileSafetyMaxLength - 1) + "=F" })
            yield return new object[] { s, false };
    }

    [Theory]
    [MemberData(nameof(L10F01SymbolCases))]
    public async Task L10F01_Classification_IsNarrowAndKeepsLegacy(string symbol, bool strict)
    {
        Assert.Equal(strict, TickerSymbol.IsContinuousFuturesFormat(symbol.AsSpan(), TickerSymbolLimits.FileSafetyMaxLength));
        await WriteDailyParquetAsync(symbol, new[] { Bar(2026, 1, 6, -2, -1, -3, -2, 0) });
        int failed = await _generator.GenerateAsync(symbol);
        Evidence("classification", new { symbol, strict, failed });
        Assert.Equal(strict ? 0 : 1, failed);
        if (strict) await AssertDerivedAsync(symbol, new[] { Bar(2026, 1, 5, -2, -1, -3, -2, 0) }, new[] { Bar(2026, 1, 1, -2, -1, -3, -2, 0) });
        else { Assert.False(File.Exists(FileFor("Weekly", symbol))); Assert.False(File.Exists(FileFor("Monthly", symbol))); }
    }

    [Theory]
    [InlineData("AAA")]
    [InlineData("^GSPC")]
    [InlineData("EURUSD=X")]
    public async Task L10F01_NonFutures_RejectsInvalidBarsFailClosedAndLeavesDerivedAbsent(string symbol)
    {
        // priority-c U1=A supersedes F1-A: non-=F symbols reject invalid daily bars fail-closed instead of dropping/clamping.
        await WriteDailyParquetAsync(symbol, new[] { Bar(2026, 1, 6, -2, -1, -3, -2, 42), Bar(2026, 1, 7, -1, 3, -4, 2, 58) });
        Assert.Equal(1, await _generator.GenerateAsync(symbol));
        Assert.False(File.Exists(FileFor("Weekly", symbol)));
        Assert.False(File.Exists(FileFor("Monthly", symbol)));
    }

    public static IEnumerable<object[]> L10F01InvalidCases()
    {
        for (int col = 0; col < 6; col++)
        {
            yield return new object[] { col, "", "missing" };
            yield return new object[] { col, "NULL", "null" };
        }
        for (int col = 1; col < 6; col++)
        {
            foreach (string type in new[] { "FLOAT", "DOUBLE" })
                foreach (string value in new[] { "NaN", "Infinity", "-Infinity" })
                    yield return new object[] { col, $"'{value}'::{type}", "nonfinite" };
            yield return new object[] { col, "'not-a-number'::VARCHAR", "text" };
            yield return new object[] { col, "1e30::DOUBLE", "range" };
        }
        yield return new object[] { 0, "'not-a-date'::VARCHAR", "text" };
        yield return new object[] { 5, "-1::BIGINT", "negative" };
        foreach (string type in new[] { "FLOAT", "DOUBLE", "DECIMAL(38,28)" })
            foreach (string value in new[] { "-0.25", "-0.5", type == "FLOAT" ? "-1e-40" : type == "DOUBLE" ? "-1e-300" : "-0.0000000000000000000000000001" })
                yield return new object[] { 5, $"{value}::{type}", "negative" };
        yield return new object[] { 2, "8::FLOAT", "structure" }; // H < L, O, C
        yield return new object[] { 1, "14::FLOAT", "structure" }; // H < O
        yield return new object[] { 4, "14::FLOAT", "structure" }; // H < C
        yield return new object[] { 1, "8::FLOAT", "structure" }; // L > O
        yield return new object[] { 4, "8::FLOAT", "structure" }; // L > C
    }

    [Theory]
    [MemberData(nameof(L10F01InvalidCases))]
    public async Task L10F01_InvalidStoredInput_FailsBeforeEitherDestinationChanges(int column, string expression, string kind)
    {
        foreach (bool seed in new[] { true, false })
        {
            string symbol = seed ? "BADSEED=F" : "BADABSENT=F";
            var cells = (string[])ValidCells.Clone();
            cells[0] = "DATE '2026-01-07'";
            cells[column] = expression;
            var indices = Enumerable.Range(0, 6).Where(i => kind != "missing" || i != column).ToArray();
            string query = "SELECT " + string.Join(",", indices.Select(i => $"{ValidCells[i]} AS {RequiredColumns[i]}")) +
                " UNION ALL SELECT " + string.Join(",", indices.Select(i => cells[i]));
            await WriteRawAsync(symbol, query);
            var rows = await ReadRawAsync(FileFor("Daily", symbol));
            Assert.Equal(2, rows.Count);
            Assert.Equal(kind == "missing" ? 5 : 6, rows[1].Length);
            if (kind != "missing")
            {
                object raw = rows[1][column];
                if (kind == "null") Assert.IsType<DBNull>(raw);
                if (kind == "text") Assert.StartsWith("not-a-", Assert.IsType<string>(raw));
                if (kind == "nonfinite") Assert.True(raw is float f && !float.IsFinite(f) || raw is double d && !double.IsFinite(d));
                if (kind == "range") Assert.True(Convert.ToDouble(raw) > (column == 5 ? long.MaxValue : (double)decimal.MaxValue));
                if (kind == "negative")
                {
                    Assert.True(raw is float f && f < 0 || raw is double d && d < 0 || raw is decimal m && m < 0 || raw is long l && l < 0);
                    if (expression.EndsWith("::FLOAT", StringComparison.Ordinal)) Assert.IsType<float>(raw);
                    if (expression.EndsWith("::DOUBLE", StringComparison.Ordinal)) Assert.IsType<double>(raw);
                    if (expression.Contains("DECIMAL", StringComparison.Ordinal)) Assert.IsType<decimal>(raw);
                }
            }
            string meta = Path.Combine(_tempRoot, symbol + ".meta.parquet");
            File.WriteAllText(meta, "metadata sentinel");
            if (seed) { File.WriteAllText(FileFor("Weekly", symbol), "weekly sentinel"); File.WriteAllText(FileFor("Monthly", symbol), "monthly sentinel"); }
            var before = Directory.GetFiles(_tempRoot, "*.parquet", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes);
            int failed = await _generator.GenerateAsync(symbol);
            Evidence("invalid-result", new { column, expression, kind, seed, expected = 1, actual = failed,
                before = before.Select(p => new { Path = p.Key, Sha256 = Convert.ToHexString(SHA256.HashData(p.Value)) }),
                after = before.Select(p => new { Path = p.Key, Sha256 = Hash(p.Key) }) });
            Assert.Equal(1, failed);
            foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
            if (!seed) { Assert.False(File.Exists(FileFor("Weekly", symbol))); Assert.False(File.Exists(FileFor("Monthly", symbol))); }
            Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp", SearchOption.AllDirectories));
        }
    }

    [Theory]
    [InlineData("0.25::FLOAT", 0)]
    [InlineData("0.5::DOUBLE", 0)]
    [InlineData("1.5::DECIMAL(10,2)", 2)]
    public async Task L10F01_NonnegativeFractionalVolume_KeepsSharedConversion(string expression, long expected)
    {
        await WriteRawAsync("FRACTION=F", "SELECT DATE '2026-01-06' AS date, 0::FLOAT AS open, 0::FLOAT AS high, 0::FLOAT AS low, 0::FLOAT AS close, " + expression + " AS volume");
        await ReadRawAsync(FileFor("Daily", "FRACTION=F"));
        Assert.Equal(0, await _generator.GenerateAsync("FRACTION=F"));
        await AssertDerivedAsync("FRACTION=F", new[] { Bar(2026, 1, 5, 0, 0, 0, 0, expected) }, new[] { Bar(2026, 1, 1, 0, 0, 0, 0, expected) });
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("missing-file")]
    [InlineData("missing-directory")]
    [InlineData("overflow")]
    [InlineData("cancelled")]
    public async Task L10F01_ErrorAndStagingPaths_PreserveExistingPair(string scenario)
    {
        const string symbol = "ERROR=F";
        File.WriteAllText(FileFor("Weekly", symbol), "old weekly");
        File.WriteAllText(FileFor("Monthly", symbol), "old monthly");
        if (scenario == "empty") await WriteRawAsync(symbol, "SELECT " + string.Join(",", ValidCells.Select((v, i) => v + " AS " + RequiredColumns[i])) + " WHERE FALSE");
        else if (scenario == "missing-directory") Directory.Delete(_settings.Value.DailyDataPath!);
        else if (scenario != "missing-file") await WriteDailyParquetAsync(symbol, new[] {
            Bar(2026, 1, 6, -2, -1, -3, -2, scenario == "overflow" ? long.MaxValue : 42), Bar(2026, 1, 7, -1, 3, -4, 2, 1) });
        if (File.Exists(FileFor("Daily", symbol))) await ReadRawAsync(FileFor("Daily", symbol));
        var before = Directory.GetFiles(_tempRoot, "*.parquet", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes);
        using var cancel = new CancellationTokenSource();
        if (scenario == "cancelled") cancel.Cancel();
        int? result = null;
        Exception? error = await Record.ExceptionAsync(async () => result = await _generator.GenerateAsync(symbol, cancel.Token));
        Evidence("error-path", new { scenario, result, error = error?.ToString(), stages = Directory.GetFiles(_tempRoot, "*.tmp", SearchOption.AllDirectories) });
        if (scenario == "overflow") Assert.IsType<OverflowException>(error);
        else { Assert.Null(error); Assert.Equal(1, result); }
        foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.bak.*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task L10F01_MonthlyDestinationCollision_RollsBackWeeklyAndCleansOwnedStages()
    {
        const string symbol = "COLLISION=F";
        var beforeBars = new[] { Bar(2026, 1, 6, 10, 13, 9, 12, 42) };
        Assert.True(await _generator.GenerateForSymbolAsync(symbol, beforeBars));

        string weekly = FileFor("Weekly", symbol);
        string monthly = FileFor("Monthly", symbol);
        // A nonempty directory at the destination filename blocks a file move on Windows and Unix alike.
        // File sharing flags do not prevent replacement uniformly across these platforms.
        string priorMonthly = monthly + ".preserved";
        File.Move(monthly, priorMonthly);
        Directory.CreateDirectory(monthly);
        string obstruction = Path.Combine(monthly, "obstruction.sentinel");
        File.WriteAllText(obstruction, "monthly destination obstruction");
        var signed = new[] { Bar(2026, 1, 6, -2, -1, -3, -2, 0) };
        await WriteDailyParquetAsync(symbol, signed);
        string daily = FileFor("Daily", symbol);
        await ReadRawAsync(daily);
        var before = new[] { weekly, priorMonthly, obstruction, daily }.ToDictionary(path => path, File.ReadAllBytes);
        var logger = new Mock<ILogger<TimeFrameParquetGenerator>>();
        var generator = new TimeFrameParquetGenerator(_dbManager, _settings, logger.Object);

        int result = await generator.GenerateAsync(symbol);

        var error = Assert.Single(logger.Invocations, call =>
            call.Method.Name == nameof(ILogger.Log) && Equals(call.Arguments[0], LogLevel.Error));
        string? message = error.Arguments[2]?.ToString();
        Assert.Contains("Failed to generate timeframes", message);
        var failure = Assert.IsAssignableFrom<Exception>(error.Arguments[3]);
        Assert.True(failure is IOException or UnauthorizedAccessException, failure.ToString());
        var stages = Directory.GetFiles(_tempRoot, "*.tmp", SearchOption.AllDirectories);
        var backups = Directory.GetFiles(_tempRoot, "*.bak.*", SearchOption.AllDirectories);
        Evidence("monthly-destination-collision", new { expected = 1, actual = result, message, error = failure.ToString(),
            directoryExists = Directory.Exists(monthly), fileExists = File.Exists(monthly), stages, backups,
            before = before.Select(pair => new { Path = pair.Key, Sha256 = Convert.ToHexString(SHA256.HashData(pair.Value)) }),
            after = before.Keys.Select(path => new { Path = path, Sha256 = Hash(path) }) });
        Assert.Equal(1, result);
        Assert.True(Directory.Exists(monthly));
        Assert.False(File.Exists(monthly));
        foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Empty(stages);
        Assert.Empty(backups);
    }

    [Fact]
    public async Task L10F01_DirectSignedImportAndD1Provider_KeepExistingContracts()
    {
        const string symbol = "DIRECT=F";
        var bars = new[] { Bar(2026, 1, 6, -2, -1, -3, -2, 0) };
        Assert.True(await _generator.GenerateForSymbolAsync(symbol, bars));
        await WriteDailyParquetAsync(symbol, bars);
        await AssertDerivedAsync(symbol, new[] { Bar(2026, 1, 5, -2, -1, -3, -2, 0) }, new[] { Bar(2026, 1, 1, -2, -1, -3, -2, 0) });
        var provider = new ParquetMarketDataProvider(_dbManager, new MockPythonServiceBase(), _settings);
        var daily = await provider.GetTickersDataAsync(symbol, TimeFrame.D1);
        Assert.Equal(bars.Select(b => b.Close), daily.Select(b => b.Close));
        await Assert.ThrowsAsync<NotSupportedException>(() => provider.GetTickersDataAsync(symbol, TimeFrame.W1));
        await Assert.ThrowsAsync<NotSupportedException>(() => provider.GetTickersDataAsync(symbol, TimeFrame.MN1));
        Assert.Equal(1, await _generator.GenerateAsync("../escape=F"));
    }
}
