using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public sealed class ExternalPortfolioChangeMonitorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_portfolio_monitor_" + Guid.NewGuid().ToString("N"));
    private readonly SynchronousDispatcherService _dispatcher = new();
    private readonly IMessenger _messenger = new StrongReferenceMessenger();

    private string PortfolioDir => Path.Combine(_root, "Portfolios");
    private string JournalPath => Path.Combine(PortfolioDir, "external_changes.json");

    public ExternalPortfolioChangeMonitorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort cleanup */ }
    }

    private int[] CountMessages()
    {
        var received = new int[1];
        _messenger.Register<int[], PortfolioChangedExternallyMessage>(received, static (counter, _) => Interlocked.Increment(ref counter[0]));
        return received;
    }

    [Fact]
    public async Task MissingJournal_ReturnsZeroAndCreatesNothing_AndNewEntriesTriggerOncePerIncrease()
    {
        var received = CountMessages();
        await using var monitor = new ExternalPortfolioChangeMonitor(
            PortfoliosLocation.FromDirectory(PortfolioDir), _dispatcher, _messenger, pollSeconds: 5);

        await monitor.PollOnceAsync(CancellationToken.None);
        Assert.Equal(0, Volatile.Read(ref received[0]));
        Assert.False(Directory.Exists(PortfolioDir));

        Directory.CreateDirectory(PortfolioDir);
        File.WriteAllText(JournalPath, "{\"version\":1,\"entries\":[{\"seq\":1},{\"seq\":2}]}");

        await monitor.PollOnceAsync(CancellationToken.None);
        await monitor.PollOnceAsync(CancellationToken.None); // unchanged stamp/length -> no duplicate message
        Assert.Equal(1, Volatile.Read(ref received[0]));

        // Write seq=3
        await Task.Delay(20);
        File.WriteAllText(JournalPath, "{\"version\":1,\"entries\":[{\"seq\":1},{\"seq\":2},{\"seq\":3}]}");

        await monitor.PollOnceAsync(CancellationToken.None);
        Assert.Equal(2, Volatile.Read(ref received[0]));
        GC.KeepAlive(received);
    }

    [Fact]
    public async Task UnreadableOrInvalidJournal_LogsOneWarningPerFailureStreak_SendsNoMessage_AndRecovers()
    {
        var received = CountMessages();
        var logger = new CapturingLogger<ExternalPortfolioChangeMonitor>();
        Directory.CreateDirectory(PortfolioDir);
        File.WriteAllText(JournalPath, "{bad json");

        await using var monitor = new ExternalPortfolioChangeMonitor(
            PortfoliosLocation.FromDirectory(PortfolioDir), _dispatcher, _messenger,
            pollInterval: TimeSpan.FromMilliseconds(20), logger: logger);

        monitor.Start();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && logger.Entries.Count < 2)
        {
            await Task.Delay(20);
        }
        await monitor.DisposeAsync();

        // Exactly 1 warning per run of failures; subsequent failures log at Debug.
        Assert.True(logger.Entries.Count >= 2);
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Equal(0, Volatile.Read(ref received[0]));

        // Repaired journal triggers notification on next poll
        await using var recovered = new ExternalPortfolioChangeMonitor(
            PortfoliosLocation.FromDirectory(PortfolioDir), _dispatcher, _messenger, pollSeconds: 5, logger: logger);
        File.WriteAllText(JournalPath, "{\"version\":1,\"entries\":[{\"seq\":1}]}");
        await recovered.PollOnceAsync(CancellationToken.None);

        Assert.Equal(1, Volatile.Read(ref received[0]));
        GC.KeepAlive(received);
    }

    [Theory]
    [InlineData(0, PortfoliosExternalSyncSettings.DefaultPollSeconds)]
    [InlineData(-1, PortfoliosExternalSyncSettings.DefaultPollSeconds)]
    [InlineData(3601, PortfoliosExternalSyncSettings.DefaultPollSeconds)]
    [InlineData(1, 1)]
    [InlineData(3600, 3600)]
    public async Task PollInterval_RespectsNotesExternalSyncBounds(int configured, int expectedSeconds)
    {
        await using var monitor = new ExternalPortfolioChangeMonitor(
            PortfoliosLocation.FromDirectory(PortfolioDir), _dispatcher, _messenger, configured);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), monitor.PollInterval);
    }

    [Fact]
    public async Task StartAndDispose_AreIdempotentAndSafeWhenNeverStarted()
    {
        var unstarted = new ExternalPortfolioChangeMonitor(
            PortfoliosLocation.FromDirectory(PortfolioDir), _dispatcher, _messenger, pollSeconds: 5);
        await unstarted.DisposeAsync();
        await unstarted.DisposeAsync();

        var started = new ExternalPortfolioChangeMonitor(
            PortfoliosLocation.FromDirectory(PortfolioDir), _dispatcher, _messenger,
            pollSeconds: PortfoliosExternalSyncSettings.MinPollSeconds);
        started.Start();
        started.Start();
        await started.DisposeAsync();
        await started.DisposeAsync();
    }

    [Fact]
    public async Task SameLengthSameTimestampOverwrite_StillDetectsNewSequenceViaContentHash()
    {
        var received = CountMessages();
        Directory.CreateDirectory(PortfolioDir);
        File.WriteAllText(JournalPath, "{\"version\":1,\"entries\":[{\"seq\":1}]}");
        var fixedStamp = File.GetLastWriteTimeUtc(JournalPath);

        await using var monitor = new ExternalPortfolioChangeMonitor(
            PortfoliosLocation.FromDirectory(PortfolioDir), _dispatcher, _messenger, pollSeconds: 5);

        await monitor.PollOnceAsync(CancellationToken.None);
        Assert.Equal(1, Volatile.Read(ref received[0]));

        // Overwrite with exact same byte count and preserve exact LastWriteTimeUtc.
        File.WriteAllText(JournalPath, "{\"version\":1,\"entries\":[{\"seq\":2}]}");
        File.SetLastWriteTimeUtc(JournalPath, fixedStamp);

        await monitor.PollOnceAsync(CancellationToken.None);
        Assert.Equal(2, Volatile.Read(ref received[0]));
        GC.KeepAlive(received);
    }

    [Fact]
    public async Task HighWaterSeq_PreventsRegressionWhenActiveEntriesArePruned_AndRejectsNegativeHighWaterSeq()
    {
        var received = CountMessages();
        Directory.CreateDirectory(PortfolioDir);
        File.WriteAllText(JournalPath, "{\"version\":1,\"entries\":[{\"seq\":1},{\"seq\":2},{\"seq\":3}]}");

        await using var monitor = new ExternalPortfolioChangeMonitor(
            PortfoliosLocation.FromDirectory(PortfolioDir), _dispatcher, _messenger, pollSeconds: 5);

        await monitor.PollOnceAsync(CancellationToken.None);
        Assert.Equal(1, Volatile.Read(ref received[0]));

        // Pruned active journal retaining highWaterSeq=3 must not re-notify or regress.
        File.WriteAllText(JournalPath, "{\"version\":1,\"entries\":[{\"seq\":3}],\"highWaterSeq\":3}");
        await monitor.PollOnceAsync(CancellationToken.None);
        Assert.Equal(1, Volatile.Read(ref received[0]));

        // Even with empty entries, highWaterSeq=4 advances and notifies once.
        File.WriteAllText(JournalPath, "{\"version\":1,\"entries\":[],\"highWaterSeq\":4}");
        await monitor.PollOnceAsync(CancellationToken.None);
        Assert.Equal(2, Volatile.Read(ref received[0]));

        // Negative highWaterSeq fails validation without notifying.
        File.WriteAllText(JournalPath, "{\"version\":1,\"entries\":[{\"seq\":5}],\"highWaterSeq\":-1}");
        await Assert.ThrowsAsync<InvalidDataException>(() => monitor.PollOnceAsync(CancellationToken.None));
        Assert.Equal(2, Volatile.Read(ref received[0]));
        GC.KeepAlive(received);
    }
}
