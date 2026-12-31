#nullable enable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Text.Json;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Xunit.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.UserSeries;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// The weekly and monthly files are read by the screener, scatter plot, backtest and training, so a failed generation after the daily update must reach
/// the sync result (the sync item turns to Error). No Python process is started; guarded routing uses isolated real Parquet fixtures.
/// </summary>
public sealed class PythonServiceTimeFrameGenerationTests
{
    private readonly ITestOutputHelper _output;
    public PythonServiceTimeFrameGenerationTests(ITestOutputHelper output) => _output = output;
    private sealed class FakeGenerator : ITimeFrameParquetGenerator
    {
        private readonly Func<string?, CancellationToken, int> _generate;
        public FakeGenerator(Func<string?, CancellationToken, int> generate) => _generate = generate;
        public string? RequestedSymbol { get; private set; }

        public Task<int> GenerateAsync(string? symbol = null, CancellationToken cancellationToken = default)
        {
            RequestedSymbol = symbol;
            return Task.FromResult(_generate(symbol, cancellationToken));
        }

        public Task<bool> GenerateForSymbolAsync(string symbol, IReadOnlyList<CandleData> dailyBars, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class RecordingProgress : IProgress<int>
    {
        public List<int> Values { get; } = new();
        public void Report(int value) => Values.Add(value);
    }

    private static PythonService CreateService(ITimeFrameParquetGenerator? generator)
        => new(new PythonIpcTestSettingsBase(), logger: null, timeframeGenerator: generator);

    [Fact]
    public async Task WithoutAGenerator_NothingFails()
    {
        await using var service = CreateService(null);

        Assert.Null(await service.GenerateTimeFramesAsync("AAA", null, CancellationToken.None));
    }

    [Fact]
    public async Task AGenerationWithoutFailures_ReturnsNoFailure_AndReportsProgress()
    {
        var generator = new FakeGenerator((_, _) => 0);
        var progress = new RecordingProgress();
        await using var service = CreateService(generator);

        Assert.Null(await service.GenerateTimeFramesAsync("AAA", progress, CancellationToken.None));
        Assert.Equal("AAA", generator.RequestedSymbol);
        Assert.Single(progress.Values);
    }

    [Fact]
    public async Task FailedTickers_AreReturnedAsAFailureThatNamesTheCount()
    {
        await using var service = CreateService(new FakeGenerator((_, _) => 3));

        string? failure = await service.GenerateTimeFramesAsync(null, null, CancellationToken.None);

        Assert.NotNull(failure);
        Assert.Contains("3 ticker(s)", failure);
        Assert.Contains("all symbols", failure);
    }

    [Fact]
    public async Task AnExceptionOfTheGenerator_IsReturnedAsAFailureWithItsMessage()
    {
        await using var service = CreateService(new FakeGenerator((_, _) => throw new InvalidOperationException("disk full")));

        string? failure = await service.GenerateTimeFramesAsync("AAA", null, CancellationToken.None);

        Assert.NotNull(failure);
        Assert.Contains("disk full", failure);
        Assert.Contains("AAA", failure);
    }

    [Fact]
    public async Task ACancellation_IsNotAFailureAndPropagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await using var service = CreateService(new FakeGenerator((_, token) => { token.ThrowIfCancellationRequested(); return 0; }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GenerateTimeFramesAsync("AAA", null, cts.Token));
    }

    private sealed class IsolatedParquet : IDisposable
    {
        private readonly DirectoryInfo _root;
        private readonly bool _retain;
        private readonly ITestOutputHelper? _output;
        internal IOptions<MarketDataSettings> Settings { get; }
        internal string Root => _root.FullName;
        internal DuckDBConnectionManager Db { get; } = new();
        internal TimeFrameParquetGenerator Generator { get; }
        internal static readonly CandleData[] Bars =
        {
            new(new DateTime(2026, 1, 6), 10, 13, 9, 12, 42),
            new(new DateTime(2026, 1, 7), 12, 15, 11, 14, 58)
        };

        internal IsolatedParquet(ITestOutputHelper? output = null)
        {
            _output = output;
            string? evidenceRoot = Environment.GetEnvironmentVariable("SA_L10_EVIDENCE_ROOT");
            _retain = !string.IsNullOrEmpty(evidenceRoot);
            _root = Directory.CreateDirectory(Path.Combine(evidenceRoot ?? Path.GetTempPath(), "sa-l10-vendor-sweep-" + Guid.NewGuid().ToString("N")));
            var paths = new MarketDataSettings
            {
                DailyDataPath = _root.CreateSubdirectory("Daily").FullName,
                WeeklyDataPath = _root.CreateSubdirectory("Weekly").FullName,
                MonthlyDataPath = _root.CreateSubdirectory("Monthly").FullName
            };
            Settings = Options.Create(paths);
            Generator = new TimeFrameParquetGenerator(Db, Settings);
            Evidence("runtime", new { RuntimeInformation.FrameworkDescription, Version = Environment.Version.ToString(), Environment.ProcessId,
                Core = typeof(TimeFrameParquetGenerator).Assembly.Location, CoreSha256 = Hash(typeof(TimeFrameParquetGenerator).Assembly.Location),
                Test = GetType().Assembly.Location, TestSha256 = Hash(GetType().Assembly.Location) });
        }

        internal static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        internal void Evidence(string name, object data)
        {
            string json = JsonSerializer.Serialize(new { name, data });
            File.AppendAllText(Path.Combine(Root, "evidence.jsonl"), json + Environment.NewLine);
            _output?.WriteLine(json);
            _output?.WriteLine("Fixture root: " + Root);
        }

        internal async Task AssertExactFilesAndReaderAsync(string symbol, CandleData dailyExpected)
        {
            var readerService = new ParquetDataService(Db, Settings);
            foreach (var (frame, directory, date) in new[] { (TimeFrame.W1, "Weekly", new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc)),
                (TimeFrame.MN1, "Monthly", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)) })
            {
                var expected = dailyExpected with { Timestamp = date };
                using (var lease = await Db.AcquireLockAsync("L10F01SyncReadback"))
                {
                    using var command = ((DbConnection)Db.GetConnection()).CreateCommand();
                    command.CommandText = $"SELECT * FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(PathFor(directory, symbol))}') ORDER BY date";
                    using var reader = await command.ExecuteReaderAsync();
                    Assert.Equal(new[] { "date", "open", "high", "low", "close", "volume" }, Enumerable.Range(0, reader.FieldCount).Select(reader.GetName));
                    Assert.True(await reader.ReadAsync());
                    var actual = new CandleData(DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc), Convert.ToDecimal(reader.GetValue(1)),
                        Convert.ToDecimal(reader.GetValue(2)), Convert.ToDecimal(reader.GetValue(3)), Convert.ToDecimal(reader.GetValue(4)), reader.GetInt64(5));
                    Evidence("sync-comparison", new { symbol, frame, expected, actual, tolerance = 0,
                        difference = new { DateTicks = (actual.Timestamp - expected.Timestamp).Ticks, Open = actual.Open - expected.Open,
                            High = actual.High - expected.High, Low = actual.Low - expected.Low, Close = actual.Close - expected.Close, Volume = actual.Volume - expected.Volume } });
                    Assert.Equal(expected, actual);
                    Assert.False(await reader.ReadAsync());
                }
                var normal = await readerService.LoadCandlesAsync(symbol, frame, 0, true);
                Evidence("sync-normal-reader", new { symbol, frame, rows = normal });
                Assert.Equal(new[] { expected }, normal);
            }
        }
        internal string PathFor(string frame, string symbol) => Path.Combine(_root.FullName, frame, $"{symbol}.parquet");

        internal async Task WriteDailyAsync(string symbol, IReadOnlyList<CandleData>? bars = null)
        {
            using (await Db.AcquireLockAsync("L10FixtureDaily"))
                await TimeFrameParquetGenerator.WriteTimeFrameParquetAsync((DbConnection)Db.GetConnection(), bars ?? Bars, TimeFrame.D1,
                    PathFor("Daily", symbol), CancellationToken.None);
        }

        internal async Task AssertDerivedValuesAsync(string symbol)
        {
            foreach (var (frame, periodStart) in new[] { ("Weekly", new DateTime(2026, 1, 5)), ("Monthly", new DateTime(2026, 1, 1)) })
            {
                using var lease = await Db.AcquireLockAsync("L10FixtureVerify");
                using var command = ((DbConnection)Db.GetConnection()).CreateCommand();
                string path = PathFor(frame, symbol).Replace('\\', '/').Replace("'", "''", StringComparison.Ordinal);
                command.CommandText = $"SELECT date, open, high, low, close, volume FROM read_parquet('{path}')";
                using var reader = await command.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal(periodStart, reader.GetDateTime(0));
                Assert.Equal(10f, reader.GetFloat(1));
                Assert.Equal(15f, reader.GetFloat(2));
                Assert.Equal(9f, reader.GetFloat(3));
                Assert.Equal(14f, reader.GetFloat(4));
                Assert.Equal(100L, reader.GetInt64(5));
                Assert.False(await reader.ReadAsync());
            }
        }

        public void Dispose()
        {
            Db.Dispose();
            Evidence("final-files", Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Where(p => Path.GetFileName(p) != "evidence.jsonl")
                .Select(p => new { Path = p, Sha256 = Hash(p) }));
            if (!_retain) _root.Delete(recursive: true);
        }
    }

    private static PythonSyncReport Terminal(params (string Symbol, string Status)[] outcomes)
        => new(Array.ConvertAll(outcomes, outcome => new PythonSyncEntry(outcome.Symbol, outcome.Status, 0, Array.Empty<string>())));

    private const string IncidentSymbol = "9531-T";
    private const string IncidentFailure = "Weekly and monthly file generation failed for 1 ticker(s) (9531-T). The daily data were updated.";
    private static readonly CandleData IncidentBar = new(new DateTime(2022, 5, 17), 2622, 2643, 2601, 2599, 1354000);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishedQuarantine_ReportsDecisionAndPreservesFilesUntilCleanPublication(bool independentTrim)
    {
        using var files = new IsolatedParquet();
        var store = new OhlcQuarantineStore(files.Db, files.Settings);
        var generator = new TimeFrameParquetGenerator(files.Db, files.Settings, quarantineStore: store);
        await using var service = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: generator, quarantineStore: store);
        await files.WriteDailyAsync(IncidentSymbol, [IncidentBar]);
        string daily = files.PathFor("Daily", IncidentSymbol);
        string hash = IsolatedParquet.Hash(daily);
        string[] derived = [files.PathFor("Weekly", IncidentSymbol), files.PathFor("Monthly", IncidentSymbol)];
        if (independentTrim)
        {
            await store.ReconcileSymbolAsync(IncidentSymbol);
            foreach (var path in derived) File.WriteAllText(path, "sentinel");
        }
        var report = Terminal((IncidentSymbol, independentTrim ? "NothingToDo" : "Published"))
            with { Version = PythonSyncOutcome.ReceiptVersion };
        var error = await Assert.ThrowsAsync<PythonSyncOutcomeException>(() =>
            service.CompleteUpdateOutcomeAsync(report, IncidentSymbol, null, default, independentTrim ? 1 : 0));
        Assert.Equal(PythonSyncGenerationState.Failed, error.Receipt!.DerivedTimeFrames);
        var entry = (await store.GetEntriesAsync())[IncidentSymbol];
        Assert.Equal(1, entry.InvalidBarCount);
        Assert.Equal(0, entry.NonMonotonicBarCount);
        Assert.Equal("2022-05-17", entry.FirstInvalidDate);
        Assert.Equal("LowAboveClose", Assert.Single(entry.ReasonCodes));
        var actualEntry = Assert.IsType<OhlcQuarantineEntry>(error.QuarantinedEntry);
        Assert.Equal(entry.Symbol, actualEntry.Symbol);
        Assert.Equal(entry.DailyFileSizeBytes, actualEntry.DailyFileSizeBytes);
        Assert.Equal(entry.DailyLastWriteTimeUtcTicks, actualEntry.DailyLastWriteTimeUtcTicks);
        Assert.Equal(entry.InvalidBarCount, actualEntry.InvalidBarCount);
        Assert.Equal(entry.NonMonotonicBarCount, actualEntry.NonMonotonicBarCount);
        Assert.Equal(entry.FirstInvalidDate, actualEntry.FirstInvalidDate);
        Assert.Equal(entry.ReasonCodes, actualEntry.ReasonCodes);
        Assert.Equal(entry.DetectedAtUtc, actualEntry.DetectedAtUtc);
        Assert.Equal(IncidentFailure + " " + new OhlcQuarantinedSymbolException(entry).Message, error.Message);
        Assert.Contains("QuarantinedInvalidOhlc", error.Message);
        Assert.Contains("invalid=1, nonMonotonic=0, first=2022-05-17, reasons=[LowAboveClose]", error.Message);
        Assert.Equal(IncidentFailure, await service.GenerateTimeFramesAsync(IncidentSymbol, null, default));
        foreach (string status in new[] { "NoUpdate", "MetadataOnly" })
        {
            var unchanged = await Assert.ThrowsAsync<PythonSyncOutcomeException>(() =>
                service.CompleteUpdateOutcomeAsync(Terminal((IncidentSymbol, status)), IncidentSymbol, null, default));
            Assert.Equal(IncidentFailure, unchanged.Message);
        }
        Assert.Equal(hash, IsolatedParquet.Hash(daily));
        foreach (string path in derived)
        {
            if (independentTrim) Assert.Equal("sentinel", File.ReadAllText(path));
            else Assert.False(File.Exists(path));
        }
        Assert.Empty(Directory.GetFiles(files.Root, "*.tmp", SearchOption.AllDirectories));

        var boundary = IsolatedParquet.Bars[0] with { Close = 9, Volume = 0 };
        File.Delete(daily);
        await files.WriteDailyAsync(IncidentSymbol, [boundary]);
        var clean = Terminal((IncidentSymbol, "Published")) with { Version = PythonSyncOutcome.ReceiptVersion };
        var receipt = await service.CompleteUpdateOutcomeAsync(clean, IncidentSymbol, null, default);
        Assert.Equal(PythonSyncGenerationState.Completed, receipt!.DerivedTimeFrames);
        Assert.Empty(await store.GetEntriesAsync());
        await files.AssertExactFilesAndReaderAsync(IncidentSymbol, boundary);
    }

    [Fact]
    public async Task MixedRejection_OverlappingPublishedSymbolsKeepIndependentQuarantineDecisions()
    {
        const string other = "4307-T";
        using var files = new IsolatedParquet();
        var store = new OhlcQuarantineStore(files.Db, files.Settings);
        await files.WriteDailyAsync(IncidentSymbol, [IncidentBar]);
        // Four stored violations in chronological order, rounded to six decimal places for this fixture.
        await files.WriteDailyAsync(other, [
            new(new DateTime(2009, 7, 31), 636.363647m, 643.250671m, 630.854004m, 646.005493m, 1176846),
            new(new DateTime(2009, 12, 30), 511.845734m, 513.774109m, 504.958679m, 504.407715m, 1422960),
            new(new DateTime(2010, 2, 17), 544.903564m, 547.933899m, 537.190063m, 548.209351m, 1131834),
            new(new DateTime(2011, 9, 13), 468.044067m, 468.870514m, 461.432495m, 469.421478m, 1030194)
        ]);
        string hash = IsolatedParquet.Hash(files.PathFor("Daily", other));
        string invocation = Guid.NewGuid().ToString("N");
        string path = Path.Combine(files.Root, "mixed.json");
        string[] targets = [IncidentSymbol, "BAD"];
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
        {
            schema = "stockanalyzer.daily-sync", version = PythonSyncOutcome.ReceiptVersion, invocation, complete = true, targets,
            results = new[]
            {
                new { symbol = IncidentSymbol, status = "Published", invalidCount = 0, reasons = Array.Empty<string>(), rateLimit = (object?)null },
                new { symbol = "BAD", status = PythonSyncOutcome.Rejected, invalidCount = 1, reasons = new[] { "HighBelowOpen" }, rateLimit = (object?)null }
            }
        }));
        var report = PythonSyncOutcome.Read(path, invocation, targets, 1, true, PythonSyncOutcome.ReceiptVersion);

        // Pause after the real store has released its locks. The second decision must finish before the first returns.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gated = new Mock<IOhlcQuarantineStore>(MockBehavior.Strict);
        gated.Setup(s => s.EvaluateSymbolAsync(IncidentSymbol, deadline.Token)).Returns(async () =>
        {
            var decision = await store.EvaluateSymbolAsync(IncidentSymbol, deadline.Token);
            ready.SetResult();
            await release.Task.WaitAsync(deadline.Token);
            return decision;
        });
        gated.Setup(s => s.EvaluateSymbolAsync(other, deadline.Token))
            .Returns(() => store.EvaluateSymbolAsync(other, deadline.Token));
        var generator = new TimeFrameParquetGenerator(files.Db, files.Settings, quarantineStore: gated.Object);
        await using var service = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: generator, quarantineStore: store);
        var mixed = Assert.ThrowsAsync<PythonSyncRejectedException>(() =>
            service.CompleteUpdateOutcomeAsync(report, string.Join(",", targets), null, deadline.Token));
        try
        {
            await ready.Task.WaitAsync(deadline.Token);
            var second = await Assert.ThrowsAsync<PythonSyncOutcomeException>(() =>
                service.CompleteUpdateOutcomeAsync(Terminal((other, "Published")), other, null, deadline.Token));
            Assert.False(mixed.IsCompleted);
            var secondEntry = Assert.IsType<OhlcQuarantineEntry>(second.QuarantinedEntry);
        Assert.Equal(other, secondEntry.Symbol);
        Assert.Equal(4, secondEntry.InvalidBarCount);
        Assert.Equal("2009-07-31", secondEntry.FirstInvalidDate);
        Assert.Equal(new[] { "HighBelowClose", "LowAboveClose" }, secondEntry.ReasonCodes);
        Assert.Contains("Symbol '4307-T'", second.Message);
            Assert.Contains("invalid=4, nonMonotonic=0, first=2009-07-31, reasons=[HighBelowClose, LowAboveClose]", second.Message);
            Assert.DoesNotContain(IncidentSymbol, second.Message);
            Assert.Equal(hash, IsolatedParquet.Hash(files.PathFor("Daily", other)));
            Assert.False(File.Exists(files.PathFor("Weekly", other)));
            Assert.False(File.Exists(files.PathFor("Monthly", other)));
        }
        finally
        {
            release.TrySetResult();
            await mixed.WaitAsync(deadline.Token);
        }
        var error = await mixed;
        Assert.Equal("BAD", Assert.Single(error.RejectedSymbols));
        Assert.Equal(PythonSyncGenerationState.Failed, error.Receipt!.DerivedTimeFrames);
        var rejected = Assert.Single(error.Receipt.Symbols, r => r.Symbol == "BAD");
        Assert.Equal(1, rejected.InvalidCount);
        Assert.Equal("HighBelowOpen", Assert.Single(rejected.RejectionReasons));
        string failure = Assert.Single(error.GenerationFailures);
        Assert.Contains("Symbol '9531-T'", failure);
        Assert.Contains("first=2022-05-17, reasons=[LowAboveClose]", failure);
        Assert.DoesNotContain(other, failure);
        var missing = await Assert.ThrowsAsync<PythonSyncOutcomeException>(() =>
            service.CompleteUpdateOutcomeAsync(Terminal(("AAA", "Published")), "AAA", null, deadline.Token));
        Assert.Equal(IncidentFailure.Replace(IncidentSymbol, "AAA"), missing.Message);
        gated.Verify(s => s.EvaluateSymbolAsync(IncidentSymbol, deadline.Token), Times.Once);
        gated.Verify(s => s.EvaluateSymbolAsync(other, deadline.Token), Times.Once);
        gated.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("different-entry")]
    [InlineData("different-publication")]
    [InlineData("cancel-after-decision")]
    [InlineData("unknown-date")]
    public async Task PublishedFailure_DetailsRequireMatchingLiveDecision(string scenario)
    {
        using var files = new IsolatedParquet();
        await files.WriteDailyAsync(IncidentSymbol, [IncidentBar]);
        using var cancellation = new CancellationTokenSource();
        var store = new Mock<IOhlcQuarantineStore>(MockBehavior.Strict);
        var entry = new OhlcQuarantineEntry(scenario == "different-entry" ? "AAA" : IncidentSymbol,
            1, 1, 1, 0, null, [nameof(CandleViolationCode.LowAboveClose)], DateTimeOffset.UnixEpoch);
        store.Setup(s => s.EvaluateSymbolAsync(IncidentSymbol, cancellation.Token)).Returns(() =>
        {
            var decision = new OhlcQuarantineStatus(true, entry, false);
            if (scenario == "cancel-after-decision") cancellation.Cancel();
            return Task.FromResult(decision);
        });
        var generator = new TimeFrameParquetGenerator(files.Db, files.Settings, quarantineStore: store.Object);
        await using var service = CreateService(generator);
        string published = scenario == "different-publication" ? "AAA" : IncidentSymbol;
        var error = await Assert.ThrowsAsync<PythonSyncOutcomeException>(() =>
            service.CompleteUpdateOutcomeAsync(Terminal((published, "Published")), IncidentSymbol, null, cancellation.Token));
        if (scenario == "unknown-date")
        {
            Assert.Contains("first=unknown date, reasons=[LowAboveClose]", error.Message);
            Assert.NotNull(error.QuarantinedEntry);
            Assert.Null(error.QuarantinedEntry!.FirstInvalidDate);
        }
        else
        {
            Assert.Equal(IncidentFailure, error.Message);
            Assert.Null(error.QuarantinedEntry);
        }
        store.Verify(s => s.EvaluateSymbolAsync(IncidentSymbol, cancellation.Token), Times.Once);
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task GuardedOmnibus_VisitsLegacySortedScope_ProtectsRequestedAndIndependentUserSeries(bool protectedInReport, bool metadataOnly)
    {
        using var fixture = new IsolatedParquet();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await fixture.WriteDailyAsync("ZZVENDOR");
        await fixture.WriteDailyAsync("AAA");
        var protectedSymbols = new[] { "LEGACYUSER", "USR-X" };
        byte[] corruptDaily = { 0x11, 0x22, 0x33 };
        byte[] weeklySentinel = { 0x41, 0x42 };
        byte[] monthlySentinel = { 0x51, 0x52 };
        foreach (string symbol in protectedSymbols)
        {
            // A per-file DuckDB read of this malformed Daily fixture would fail the whole generation.
            File.WriteAllBytes(fixture.PathFor("Daily", symbol), corruptDaily);
            File.WriteAllBytes(fixture.PathFor("Weekly", symbol), weeklySentinel);
            File.WriteAllBytes(fixture.PathFor("Monthly", symbol), monthlySentinel);
        }

        var registry = new Mock<IUserSeriesRegistryReader>(MockBehavior.Strict);
        registry.Setup(r => r.GetSymbolsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "LEGACYUSER" });
        var realGuard = new UserSeriesGuard(registry.Object);
        var visits = new List<string>();
        var guard = new Mock<IUserSeriesGuard>(MockBehavior.Strict);
        guard.Setup(g => g.IsUserSeriesAsync(It.IsAny<string?>(), deadline.Token))
            .Returns(async (string? symbol, CancellationToken token) =>
            {
                visits.Add(symbol!);
                // An async guard that can acquire this lock proves caller did not hold it while checking.
                using var lease = await fixture.Db.AcquireLockAsync("L10FixtureGuard", token);
                return await realGuard.IsUserSeriesAsync(symbol, token);
            });
        await using var service = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: fixture.Generator, userSeriesGuard: guard.Object);
        var terminal = protectedInReport
            ? Terminal(("AAA", "Published"), ("USR-X", "Protected"))
            : Terminal(("AAA", metadataOnly ? "MetadataOnly" : "Published"));
        await service.CompleteUpdateOutcomeAsync(terminal, null, null, deadline.Token);

        Assert.Equal(new[] { "AAA", "LEGACYUSER", "USR-X", "ZZVENDOR" }, visits);
        await fixture.AssertDerivedValuesAsync("AAA");
        await fixture.AssertDerivedValuesAsync("ZZVENDOR");
        foreach (string symbol in protectedSymbols)
        {
            Assert.Equal(corruptDaily, File.ReadAllBytes(fixture.PathFor("Daily", symbol)));
            Assert.Equal(weeklySentinel, File.ReadAllBytes(fixture.PathFor("Weekly", symbol)));
            Assert.Equal(monthlySentinel, File.ReadAllBytes(fixture.PathFor("Monthly", symbol)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GuardErrorOrCancellationAfterAwait_NeverFallsBackToUnfilteredSweep(bool cancel)
    {
        using var fixture = new IsolatedParquet();
        using var cts = new CancellationTokenSource();
        await fixture.WriteDailyAsync("AAA");
        await fixture.WriteDailyAsync("ZZVENDOR");
        var visits = new List<string>();
        var guard = new Mock<IUserSeriesGuard>(MockBehavior.Strict);
        guard.Setup(g => g.IsUserSeriesAsync(It.IsAny<string?>(), cts.Token))
            .Returns(async (string? symbol, CancellationToken _) =>
            {
                visits.Add(symbol!);
                await Task.Yield();
                if (!cancel) throw new InvalidOperationException("Synthetic guard failure");
                cts.Cancel();
                return false; // The caller must observe cancellation even if the predicate returned normally.
            });
        await using var service = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: fixture.Generator, userSeriesGuard: guard.Object);
        var terminal = Terminal(("AAA", "Published"));
        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CompleteUpdateOutcomeAsync(terminal, null, null, cts.Token));
        else
            Assert.Contains("Synthetic guard failure", (await Assert.ThrowsAsync<PythonSyncOutcomeException>(() =>
                service.CompleteUpdateOutcomeAsync(terminal, null, null, cts.Token))).Message);
        Assert.Equal(new[] { "AAA" }, visits);
        Assert.False(File.Exists(fixture.PathFor("Weekly", "AAA")));
        Assert.False(File.Exists(fixture.PathFor("Monthly", "AAA")));
        Assert.False(File.Exists(fixture.PathFor("Weekly", "ZZVENDOR")));
        Assert.False(File.Exists(fixture.PathFor("Monthly", "ZZVENDOR")));
    }

    [Fact]
    public async Task UnsupportedGuardedGenerator_StopsOmnibusButKeepsNamedAndGuardlessRoutes()
    {
        var calls = new List<string?>();
        var generator = new FakeGenerator((symbol, _) => { calls.Add(symbol); return 0; });
        var guard = new Mock<IUserSeriesGuard>(MockBehavior.Strict);
        await using var guarded = new PythonService(new PythonIpcTestSettingsBase(), timeframeGenerator: generator, userSeriesGuard: guard.Object);
        var terminal = Terminal(("AAA", "NoUpdate"));
        Assert.Contains("guarded vendor sweep", (await Assert.ThrowsAsync<PythonSyncOutcomeException>(() =>
            guarded.CompleteUpdateOutcomeAsync(terminal, null, null, CancellationToken.None))).Message);
        Assert.Empty(calls);
        await guarded.CompleteUpdateOutcomeAsync(terminal, "AAA", null, CancellationToken.None);
        await using var guardless = CreateService(generator);
        await guardless.CompleteUpdateOutcomeAsync(terminal, null, null, CancellationToken.None);
        Assert.Equal(new string?[] { "AAA", null }, calls);
    }

    [Fact]
    public async Task PublicGeneratorAndIndependentImportRemainUnfiltered()
    {
        using var fixture = new IsolatedParquet();
        await fixture.WriteDailyAsync("USR-A");
        Assert.Equal(0, await fixture.Generator.GenerateAsync(null));
        Assert.True(await fixture.Generator.GenerateForSymbolAsync("USR-B", IsolatedParquet.Bars));
        await fixture.AssertDerivedValuesAsync("USR-A");
        await fixture.AssertDerivedValuesAsync("USR-B");
    }

    [Theory]
    [InlineData(1, "NothingToDo", false)]
    [InlineData(2, "NothingToDo", false)]
    [InlineData(0, "NothingToDo", false)]
    [InlineData(1, "Protected", false)]
    [InlineData(1, "NothingToDo", true)]
    public async Task IndependentTrim_ChangesOnlyConfirmedNamedDerivation(int trim, string status, bool cancelled)
    {
        const string symbol = "AAA";
        using var fixture = new IsolatedParquet(_output);
        await fixture.WriteDailyAsync(symbol);
        await fixture.WriteDailyAsync("UNREQUESTED");
        Assert.Equal(0, await fixture.Generator.GenerateAsync(symbol));
        var originalDerived = new[] { "Weekly", "Monthly" }.ToDictionary(frame => fixture.PathFor(frame, symbol),
            frame => IsolatedParquet.Hash(fixture.PathFor(frame, symbol)));
        var settings = fixture.Settings.Value;
        settings.MetadataPath = Directory.CreateDirectory(Path.Combine(fixture.Root, "Metadata")).FullName;
        settings.TickerListPath = Path.Combine(fixture.Root, "tickers.json");
        File.WriteAllText(settings.TickerListPath, "[]");
        await using var service = CreateService(fixture.Generator);
        var provider = new ParquetMarketDataProvider(fixture.Db, service, fixture.Settings);
        string oldDaily = IsolatedParquet.Hash(fixture.PathFor("Daily", symbol));
        int deleted = status == "Protected" ? trim : await provider.DeleteLatestTickerDataAsync(symbol, trim);
        string trimmedDaily = IsolatedParquet.Hash(fixture.PathFor("Daily", symbol));
        Assert.Equal(trim > 0 && status != "Protected", oldDaily != trimmedDaily);
        string invocation = Guid.NewGuid().ToString("N");
        string raw = JsonSerializer.Serialize(new { schema = "stockanalyzer.daily-sync", version = 1, invocation, complete = true,
            targets = new[] { symbol }, results = new[] { new { symbol, status, invalidCount = 0, reasons = Array.Empty<string>() } } });
        string terminalPath = Path.Combine(fixture.Root, "terminal.json");
        File.WriteAllText(terminalPath, raw);
        var terminal = PythonSyncOutcome.Read(terminalPath, invocation, new[] { symbol }, 0, false);
        fixture.Evidence("independent-trim", new { trim, deleted, status, cancelled, raw, oldDaily, trimmedDaily, originalDerived });
        using var cts = new CancellationTokenSource();
        if (cancelled) cts.Cancel();
        Task Finish() => service.CompleteUpdateOutcomeAsync(terminal, symbol, null, cts.Token, publishedTrimBarsCount: deleted);
        if (cancelled)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(Finish);
        else if (deleted == 2)
            Assert.Contains("Weekly and monthly", (await Assert.ThrowsAsync<PythonSyncOutcomeException>(Finish)).Message);
        else
            await Finish();
        if (trim == 1 && status == "NothingToDo" && !cancelled)
            await fixture.AssertExactFilesAndReaderAsync(symbol, IsolatedParquet.Bars[0]);
        else
            foreach (var (path, hash) in originalDerived) Assert.Equal(hash, IsolatedParquet.Hash(path));
        Assert.Equal(trimmedDaily, IsolatedParquet.Hash(fixture.PathFor("Daily", symbol)));
        Assert.False(File.Exists(fixture.PathFor("Weekly", "UNREQUESTED")));
        Assert.False(File.Exists(fixture.PathFor("Monthly", "UNREQUESTED")));
    }

    // Frozen terminal field/status data from the isolated vendor reproduction; invocation is rebound to this fixture only.
    private const string MixedTerminal = """
        {"schema":"stockanalyzer.daily-sync","version":1,"invocation":"FIXTURE","complete":true,"targets":["AAA","BAD","CL=F","EURUSD=X"],"results":[{"symbol":"AAA","status":"Published","invalidCount":0,"reasons":[]},{"symbol":"BAD","status":"RejectedInvalidVendorData","invalidCount":1,"reasons":["HighBelowClose"]},{"symbol":"CL=F","status":"Published","invalidCount":0,"reasons":[]},{"symbol":"EURUSD=X","status":"RejectedInvalidVendorData","invalidCount":1,"reasons":["NonPositivePrice"]}]}
        """;

    [Theory]
    [InlineData("CL=F")]
    [InlineData("EURUSD=X")]
    public async Task L10F01_NamedExitZero_RealParserCompletionAndGenerator(string symbol)
    {
        using var fixture = new IsolatedParquet(_output);
        Assert.Equal(8, Environment.Version.Major);
        var expected = symbol == "CL=F" ? new CandleData(new DateTime(2026, 1, 6), -2, -1, -3, -2, 0)
            : new CandleData(new DateTime(2026, 1, 6), 10, 13, 9, 12, 42);
        await fixture.WriteDailyAsync(symbol, new[] { expected });
        await fixture.WriteDailyAsync("UNREQUESTED");
        string dailyHash = IsolatedParquet.Hash(fixture.PathFor("Daily", symbol));
        string invocation = Guid.NewGuid().ToString("N");
        string terminalPath = Path.Combine(fixture.Root, "terminal.json");
        string raw = JsonSerializer.Serialize(new { schema = "stockanalyzer.daily-sync", version = 1, invocation, complete = true,
            targets = new[] { symbol }, results = new[] { new { symbol, status = "Published", invalidCount = 0, reasons = Array.Empty<string>() } } });
        File.WriteAllText(terminalPath, raw);
        var terminal = PythonSyncOutcome.Read(terminalPath, invocation, new[] { symbol }, 0, true);
        await using var service = CreateService(fixture.Generator);
        await service.CompleteUpdateOutcomeAsync(terminal, symbol, null, CancellationToken.None);
        fixture.Evidence("sync-outcome", new { raw, exitCode = 0, invocation, generated = new[] { symbol }, generationFailures = Array.Empty<string>() });
        await fixture.AssertExactFilesAndReaderAsync(symbol, expected);
        Assert.Equal(dailyHash, IsolatedParquet.Hash(fixture.PathFor("Daily", symbol)));
        Assert.False(File.Exists(fixture.PathFor("Weekly", "UNREQUESTED")));
        Assert.False(File.Exists(fixture.PathFor("Monthly", "UNREQUESTED")));
    }

    [Fact]
    public async Task L10F01_MixedExitOne_GeneratesOnlyPublishedAndKeepsTypedRejections()
    {
        using var fixture = new IsolatedParquet(_output);
        Assert.Equal(8, Environment.Version.Major);
        var negative = new CandleData(new DateTime(2026, 1, 6), -2, -1, -3, -2, 0);
        await fixture.WriteDailyAsync("AAA");
        await fixture.WriteDailyAsync("CL=F", new[] { negative });
        await fixture.WriteDailyAsync("UNREQUESTED");
        foreach (string symbol in new[] { "BAD", "EURUSD=X" })
        {
            // These old artifacts must never be read or regenerated on rejected outcomes.
            foreach (string frame in new[] { "Daily", "Weekly", "Monthly" })
                File.WriteAllText(fixture.PathFor(frame, symbol), symbol + frame + " sentinel");
            File.WriteAllText(Path.Combine(fixture.Root, symbol + ".meta.parquet"), "metadata sentinel");
        }
        var protectedFiles = Directory.GetFiles(fixture.Root, "*.parquet", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes);
        string invocation = Guid.NewGuid().ToString("N");
        string raw = MixedTerminal.Replace("FIXTURE", invocation, StringComparison.Ordinal);
        string terminalPath = Path.Combine(fixture.Root, "terminal.json");
        File.WriteAllText(terminalPath, raw);
        var terminal = PythonSyncOutcome.Read(terminalPath, invocation, new[] { "AAA", "BAD", "CL=F", "EURUSD=X" }, 1, true);
        await using var service = CreateService(fixture.Generator);
        var rejected = await Assert.ThrowsAsync<PythonSyncRejectedException>(() => service.CompleteUpdateOutcomeAsync(terminal, null, null, CancellationToken.None));
        fixture.Evidence("sync-outcome", new { raw, exitCode = 1, invocation, exception = rejected.ToString(), rejected.RejectedSymbols, rejected.GenerationFailures,
            generated = new[] { "AAA", "CL=F" }, preserved = protectedFiles.Select(p => new { Path = p.Key,
                Before = Convert.ToHexString(SHA256.HashData(p.Value)), After = IsolatedParquet.Hash(p.Key) }) });
        Assert.Equal(new[] { "BAD", "EURUSD=X" }, rejected.RejectedSymbols);
        Assert.Empty(rejected.GenerationFailures);
        await fixture.AssertExactFilesAndReaderAsync("CL=F", negative);
        await fixture.AssertExactFilesAndReaderAsync("AAA", new CandleData(new DateTime(2026, 1, 6), 10, 15, 9, 14, 100));
        foreach (var (path, bytes) in protectedFiles) Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.False(File.Exists(fixture.PathFor("Weekly", "UNREQUESTED")));
        Assert.False(File.Exists(fixture.PathFor("Monthly", "UNREQUESTED")));
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("fatal")]
    [InlineData("unknown")]
    [InlineData("cancelled")]
    public async Task L10F01_UncertainOrCancelledTerminal_NeverGenerates(string scenario)
    {
        using var fixture = new IsolatedParquet(_output);
        await fixture.WriteDailyAsync("CL=F", new[] { new CandleData(new DateTime(2026, 1, 6), -2, -1, -3, -2, 0) });
        string invocation = Guid.NewGuid().ToString("N");
        string raw = JsonSerializer.Serialize(new { schema = "stockanalyzer.daily-sync", version = 1, invocation, complete = true, targets = new[] { "CL=F" },
            results = new[] { new { symbol = "CL=F", status = scenario == "unknown" ? "Unknown" : "Published", invalidCount = 0, reasons = Array.Empty<string>() } } });
        string path = Path.Combine(fixture.Root, "terminal.json");
        File.WriteAllText(path, raw);
        if (scenario == "cancelled")
        {
            var terminal = PythonSyncOutcome.Read(path, invocation, new[] { "CL=F" }, 0, true);
            await using var service = CreateService(fixture.Generator);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CompleteUpdateOutcomeAsync(terminal, "CL=F", null, cts.Token));
        }
        else Assert.Throws<PythonSyncOutcomeException>(() => PythonSyncOutcome.Read(path, invocation, new[] { "CL=F" }, scenario == "fatal" ? 2 : 0, true));
        fixture.Evidence("no-generation", new { scenario, raw });
        Assert.False(File.Exists(fixture.PathFor("Weekly", "CL=F")));
        Assert.False(File.Exists(fixture.PathFor("Monthly", "CL=F")));
    }
}
