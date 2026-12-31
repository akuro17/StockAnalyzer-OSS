#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Notes;

/// <summary>M01 acceptance T-AT-05 / T-AT-06 / T-ENC-01 for <see cref="UserStrategyMetadataRepository.SaveSignalBundlesAsync"/>.</summary>
[Collection("UserStrategyMetadataRepository MarketDataProvider")]
public sealed class UserStrategySignalBundlesAsyncSaveTests : IDisposable
{
    private readonly string _directory = TestDataIsolationBootstrap.NewTempDirectory(TestDataIsolationBootstrap.SignalBundlesFolderName);
    private readonly string? _previousDirectory = UserStrategyMetadataRepository.SignalBundlesDirectory;
    private readonly ILogger? _previousLogger = UserStrategyMetadataRepository.Logger;
    private readonly CapturingLogger _log = new();

    public UserStrategySignalBundlesAsyncSaveTests()
    {
        Directory.CreateDirectory(_directory);
        UserStrategyMetadataRepository.SignalBundlesDirectory = _directory;
        UserStrategyMetadataRepository.Logger = _log;
    }

    public void Dispose()
    {
        UserStrategyMetadataRepository.SignalBundlesDirectory = _previousDirectory;
        UserStrategyMetadataRepository.Logger = _previousLogger;
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private sealed class CapturingLogger : ILogger
    {
        public readonly List<(LogLevel Level, EventId Id, string Message, Exception? Error)> Entries = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries) Entries.Add((logLevel, eventId, formatter(state, exception), exception));
        }
    }

    private static string NewTicker() => $"SIGNAL_ASYNC_{Guid.NewGuid():N}";
    private string PathOf(string ticker) => Path.Combine(_directory, $"{ticker}.signals.json");
    private static BundledSignalCondition Bundle(string name) => new(name, SignalTargetType.Long, Array.Empty<ScreenerIndicatorEntry>());
    private static IReadOnlyList<BundledSignalCondition> Bundles(params string[] names) => names.Select(Bundle).ToList();
    private static string[] Names(IEnumerable<BundledSignalCondition> list) => list.Select(b => b.Name).ToArray();
    private string[] Temps(string ticker) => Directory.GetFiles(_directory, $"{ticker}*").Where(f => f.EndsWith(AtomicJsonFile.TemporarySuffix, StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task ReturnsOnlyAfterThePublishedFileHoldsTheOrderedBundles()
    {
        string ticker = NewTicker();
        long revision = await new UserStrategyMetadataRepository().SaveSignalBundlesAsync(ticker, Bundles("B", "A", "C"));

        Assert.True(revision > 0);
        Assert.Equal(new[] { "B", "A", "C" }, Names(System.Text.Json.JsonSerializer.Deserialize<List<BundledSignalCondition>>(File.ReadAllText(PathOf(ticker)))!));
        Assert.Empty(Temps(ticker));
    }

    [Fact]
    public async Task NullBundlesOrNullElementFailBeforeAnythingChanges()
    {
        string ticker = NewTicker();
        var repo = new UserStrategyMetadataRepository();
        await Assert.ThrowsAsync<ArgumentNullException>(() => repo.SaveSignalBundlesAsync(ticker, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => repo.SaveSignalBundlesAsync(ticker, new BundledSignalCondition[] { Bundle("A"), null! }));
        Assert.False(File.Exists(PathOf(ticker)));
        Assert.Empty(repo.GetSignalBundles(ticker));
    }

    [Fact]
    public async Task ATickerThatCannotBeStoredIsANoOpLikeTheLegacyEntryPoint()
    {
        Assert.Equal(0, await new UserStrategyMetadataRepository().SaveSignalBundlesAsync("..\\evil", Bundles("A")));
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    // ---- T-AT-05
    [Fact]
    public async Task AFailedSaveKeepsTheEditInTheCacheDoesNotTouchTheFileAndLogsARedactedEvent()
    {
        string ticker = NewTicker();
        File.WriteAllBytes(PathOf(ticker), Array.Empty<byte>());
        var repo = new UserStrategyMetadataRepository();

        var ex = await Assert.ThrowsAsync<SignalBundlesSaveException>(() => repo.SaveSignalBundlesAsync(ticker, Bundles("Edit")));

        Assert.Equal(SignalBundlesSaveFailure.StoredFileUnreadable, ex.Failure);
        Assert.Equal(new[] { "Edit" }, Names(repo.GetSignalBundles(ticker)));
        Assert.Empty(File.ReadAllBytes(PathOf(ticker)));
        Assert.Single(Directory.GetFiles(_directory, $"{ticker}.signals.json.corrupt.*"));
        Assert.Empty(Temps(ticker));

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(4101, entry.Id.Id);
        Assert.Equal("SignalBundlesSaveFailed", entry.Id.Name);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Reason=StoredFileUnreadable", entry.Message);
        Assert.DoesNotContain(_directory, entry.Message + ex.Message);
        Assert.DoesNotContain(ticker, entry.Message + ex.Message);
        Assert.Null(entry.Error);
    }

    [Fact]
    public async Task AfterTheDamagedFileIsRemovedARetryCommitsANewerRevisionAndTheFailedRevisionStaysOlder()
    {
        string ticker = NewTicker();
        File.WriteAllText(PathOf(ticker), "   ");
        var repo = new UserStrategyMetadataRepository();
        var failed = await Assert.ThrowsAsync<SignalBundlesSaveException>(() => repo.SaveSignalBundlesAsync(ticker, Bundles("Edit")));

        File.Delete(PathOf(ticker));
        long committed = await repo.SaveSignalBundlesAsync(ticker, Bundles("Edit"));

        Assert.True(committed > failed.Revision);
        Assert.Equal(new[] { "Edit" }, Names(System.Text.Json.JsonSerializer.Deserialize<List<BundledSignalCondition>>(File.ReadAllText(PathOf(ticker)))!));
    }

    [Fact]
    public async Task SimultaneousEditsOfOneKeyEndWithTheNewestOnDiskAndOlderCompletionsNeverReportANewerRevisionUnlessItIsOnDisk()
    {
        string ticker = NewTicker();
        var repo = new UserStrategyMetadataRepository();
        using var hold = await SerializedPathGate.AcquireAsync(PathOf(ticker));   // both saves queue behind the same per-file gate

        Task<long> older = repo.SaveSignalBundlesAsync(ticker, Bundles("Older"));
        Task<long> newer = repo.SaveSignalBundlesAsync(ticker, Bundles("Newer"));
        Assert.False(File.Exists(PathOf(ticker)));
        Assert.False(older.IsCompleted);
        hold.Dispose();

        long[] revisions = await Task.WhenAll(older, newer);

        Assert.Equal(revisions[1], revisions[0]);   // the older caller is told the newest revision that is on disk, never an unpublished one
        Assert.Equal(new[] { "Newer" }, Names(System.Text.Json.JsonSerializer.Deserialize<List<BundledSignalCondition>>(File.ReadAllText(PathOf(ticker)))!));
        Assert.Empty(Temps(ticker));
    }

    [Fact]
    public async Task ACancelledOlderRequestDoesNotStopTheNewerOneAndNeverOverwritesIt()
    {
        string ticker = NewTicker();
        var repo = new UserStrategyMetadataRepository();
        using var cts = new CancellationTokenSource();
        var hold = await SerializedPathGate.AcquireAsync(PathOf(ticker));

        Task<long> older = repo.SaveSignalBundlesAsync(ticker, Bundles("Older"), cts.Token);
        Task<long> newer = repo.SaveSignalBundlesAsync(ticker, Bundles("Newer"));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => older);
        hold.Dispose();
        await newer;

        Assert.Equal(new[] { "Newer" }, Names(System.Text.Json.JsonSerializer.Deserialize<List<BundledSignalCondition>>(File.ReadAllText(PathOf(ticker)))!));
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task TheLegacyEntryPointAndTheAwaitedOneShareOneOrderPerFile()
    {
        string ticker = NewTicker();
        var repo = new UserStrategyMetadataRepository();

        repo.SaveSignalBundles(ticker, Bundles("Legacy1"));
        repo.SaveSignalBundles(ticker, Bundles("Legacy2"));
        await repo.SaveSignalBundlesAsync(ticker, Bundles("Awaited"));
        repo.SaveSignalBundles(ticker, Bundles("Legacy3"));

        string expected = "Legacy3";
        string text = string.Empty;
        for (int i = 0; i < 200; i++)
        {
            string[] files = Directory.GetFiles(_directory, $"{ticker}*");
            text = File.Exists(PathOf(ticker)) ? File.ReadAllText(PathOf(ticker)) : string.Empty;
            if (files.Length == 1 && text.Contains($"\"{expected}\"", StringComparison.Ordinal)) break;
            await Task.Delay(25);
        }

        Assert.Contains($"\"{expected}\"", text);
        Assert.Equal(new[] { expected }, Names(repo.GetSignalBundles(ticker)));
        Assert.Empty(Temps(ticker));
    }

    // ---- T-AT-06
    [Fact]
    public async Task TheLegacyReaderReadsWhatTheAwaitedWriterPublishedAndAConcurrentReaderDoesNotBlockTheReplace()
    {
        string ticker = NewTicker();
        var writer = new UserStrategyMetadataRepository();
        await writer.SaveSignalBundlesAsync(ticker, Bundles("One"));

        using (var reader = AtomicJsonFile.OpenForRead(PathOf(ticker)))   // the share mode of GetSignalBundles
        {
            await writer.SaveSignalBundlesAsync(ticker, Bundles("One", "Two"));
        }

        Assert.Equal(new[] { "One", "Two" }, Names(new UserStrategyMetadataRepository().GetSignalBundles(ticker)));
    }

    // ---- T-ENC-01
    [Fact]
    public async Task TheFileBytesAreIdenticalUnderTwoCulturesAndAreUtf8WithoutBomWithLfOnly()
    {
        var before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            var written = new List<byte[]>();
            foreach (string culture in new[] { "en-US", "tr-TR" })
            {
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(culture);
                string ticker = NewTicker();
                var bundle = Bundle("Äpfel İ ı 日本語");
                await new UserStrategyMetadataRepository().SaveSignalBundlesAsync(ticker, new[] { bundle });
                var bytes = File.ReadAllBytes(PathOf(ticker));
                // Ids differ per bundle: normalise the only per-instance field before comparing.
                written.Add(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(bundle.Id.ToString(), "ID")));
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "no BOM");
                Assert.DoesNotContain((byte)'\r', bytes);
            }
            Assert.Equal(written[0], written[1]);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = before;
        }
    }
}
