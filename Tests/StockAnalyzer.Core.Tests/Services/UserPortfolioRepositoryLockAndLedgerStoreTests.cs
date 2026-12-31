using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Factories;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class UserPortfolioRepositoryLockAndLedgerStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_portfolio_lock_" + Guid.NewGuid().ToString("N"));
    private string CustomPath => Path.Combine(_root, "portfolio.json");
    private string PortfolioDir => Path.Combine(_root, "Portfolios");
    private string LockPath => Path.Combine(_root, PortfolioStorageLimits.LockFileName);
    private string MarkerPath => Path.Combine(_root, PortfolioStorageLimits.ProtocolMarkerFileName);

    public UserPortfolioRepositoryLockAndLedgerStoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort cleanup */ }
    }

    private static Transaction Deposit(DateTimeOffset at, decimal amount)
        => new(at, TransactionType.Deposit, null, 0m, 0m, amount);

    private static Transaction Buy(DateTimeOffset at, string ticker, decimal qty, decimal price)
        => new(at, TransactionType.Long, ticker, qty, price, 0m);

    // F3: a load while another handle holds the lock must NOT run swap recovery or delete anything, and blocks subsequent Save (F8).
    [Fact]
    public async Task LoadPortfolioAsync_WhenFileLockIsHeld_DoesNotRecoverOrDeleteSwapFiles_AndBlocksSave()
    {
        using (var setup = new UserPortfolioRepository(CustomPath))
        {
            await setup.SavePortfolioAsync(new PortfolioManager().RebuildPortfolio(
                0m, new[] { Deposit(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 10_000m) }));
        }

        // Simulate an active swap owned by another process holding portfolio.lock.
        File.WriteAllLines(Path.Combine(PortfolioDir, "portfolio.swap"), new[] { "1|positions.parquet" });
        File.WriteAllBytes(Path.Combine(PortfolioDir, "positions.parquet.bak"), new byte[] { 9, 8, 7 });

        using var otherOwner = SchedulerFileLease.TryAcquire(LockPath);
        Assert.NotNull(otherOwner);

        using var reader = new UserPortfolioRepository(CustomPath) { LockTimeout = TimeSpan.FromMilliseconds(150) };
        var loaded = await reader.LoadPortfolioAsync();

        Assert.Empty(loaded.History);
        Assert.True(File.Exists(Path.Combine(PortfolioDir, "portfolio.swap")));
        Assert.True(File.Exists(Path.Combine(PortfolioDir, "positions.parquet.bak")));
        await Assert.ThrowsAsync<IOException>(() => reader.SavePortfolioAsync(PortfolioFactory.Empty).AsTask());
    }

    [Fact]
    public async Task SaveAndUpdate_WhenFileLockIsHeld_ThrowIOException()
    {
        using var otherOwner = SchedulerFileLease.TryAcquire(LockPath);
        Assert.NotNull(otherOwner);

        using var repo = new UserPortfolioRepository(CustomPath) { LockTimeout = TimeSpan.FromMilliseconds(150) };

        await Assert.ThrowsAsync<IOException>(() => repo.SavePortfolioAsync(PortfolioFactory.Empty).AsTask());
        await Assert.ThrowsAsync<IOException>(() => ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(h => h.ToList(), 0m));
    }

    [Fact]
    public async Task LoadAndSave_WriteProtocolMarkerInDataRoot_NotInsidePortfolios()
    {
        using var repo = new UserPortfolioRepository(CustomPath);
        await repo.LoadPortfolioAsync();

        Assert.True(File.Exists(MarkerPath));
        Assert.False(File.Exists(Path.Combine(PortfolioDir, PortfolioStorageLimits.ProtocolMarkerFileName)));
        Assert.False(File.Exists(Path.Combine(PortfolioDir, PortfolioStorageLimits.LockFileName)));

        using var doc = JsonDocument.Parse(File.ReadAllText(MarkerPath));
        Assert.Equal(1, doc.RootElement.GetProperty("protocol").GetInt32());
    }

    [Fact]
    public async Task UpdateHistoryAsync_WhenChangeReturnsNull_WritesNothing()
    {
        using var repo = new UserPortfolioRepository(CustomPath);
        var d1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(
            _ => new[] { Deposit(d1, 10_000m) }, 0m);

        var before = Directory.GetFiles(PortfolioDir).ToDictionary(Path.GetFileName, File.ReadAllBytes);

        var result = await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(_ => null, 0m);

        Assert.False(result.Written);
        Assert.Single(result.Portfolio.History);
        var after = Directory.GetFiles(PortfolioDir).ToDictionary(Path.GetFileName, File.ReadAllBytes);
        Assert.Equal(before.Keys.OrderBy(k => k), after.Keys.OrderBy(k => k));
        foreach (var (name, bytes) in before)
        {
            Assert.Equal(bytes, after[name!]);
        }
    }

    [Fact]
    public async Task UpdateHistoryAsync_SequentialFromTwoRepositories_PreservesBothChanges()
    {
        using var repoA = new UserPortfolioRepository(CustomPath);
        using var repoB = new UserPortfolioRepository(CustomPath);
        var d1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        await ((IPortfolioLedgerStore)repoA).UpdateHistoryAsync(
            h => h.Concat(new[] { Deposit(d1, 100_000m) }).ToList(), 0m);
        await ((IPortfolioLedgerStore)repoB).UpdateHistoryAsync(
            h => h.Concat(new[] { Buy(d1.AddDays(1), "AAPL", 10m, 100m) }).ToList(), 0m);

        var reloaded = await repoA.LoadPortfolioAsync();
        Assert.Equal(2, reloaded.History.Count);
        Assert.Equal(10m, reloaded.Positions["AAPL"].Quantity);
    }

    [Fact]
    public async Task UpdateHistoryAsync_WhenStoredFilesAreCorrupt_ThrowsDataUnavailableAndLeavesFilesUntouched()
    {
        using var repo = new UserPortfolioRepository(CustomPath);
        var d1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(_ => new[] { Deposit(d1, 5_000m) }, 0m);

        File.WriteAllBytes(Path.Combine(PortfolioDir, "positions.parquet"), new byte[] { 1, 2, 3, 4 });
        var corruptSnapshot = File.ReadAllBytes(Path.Combine(PortfolioDir, "positions.parquet"));

        await Assert.ThrowsAsync<DataUnavailableException>(() =>
            ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(h => h.Concat(new[] { Deposit(d1.AddDays(1), 1_000m) }).ToList(), 0m));

        Assert.Equal(corruptSnapshot, File.ReadAllBytes(Path.Combine(PortfolioDir, "positions.parquet")));
    }

    [Fact]
    public async Task UpdateHistoryAsync_WhenRebuildThrows_PropagatesExceptionAndLeavesFilesUntouched()
    {
        using var repo = new UserPortfolioRepository(CustomPath);
        var d1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(_ => new[] { Deposit(d1, 5_000m) }, 0m);
        var before = File.ReadAllBytes(Path.Combine(PortfolioDir, "transactions.parquet"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(
                h => h.Concat(new[] { new Transaction(d1.AddDays(1), TransactionType.Withdrawal, null, 0m, 0m, 99_999m) }).ToList(),
                0m));

        Assert.Equal(before, File.ReadAllBytes(Path.Combine(PortfolioDir, "transactions.parquet")));
    }

    [Fact]
    public async Task Lk02_PortfolioLock_DocumentsZeroByteLockFileSideEffect_AndPreservesConcurrentWrites()
    {
        using var repoA = new UserPortfolioRepository(CustomPath);
        using var repoB = new UserPortfolioRepository(CustomPath);
        var d1 = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);

        await repoA.SavePortfolioAsync(new PortfolioManager().RebuildPortfolio(
            0m, new[] { Deposit(d1, 20_000m) }));

        Assert.True(File.Exists(LockPath));
        Assert.False(SchedulerFileLease.IsHeld(LockPath));

        await ((IPortfolioLedgerStore)repoB).UpdateHistoryAsync(
            h => h.Concat(new[] { Deposit(d1.AddDays(1), 5_000m) }).ToList(), 0m);

        var loaded = await repoA.LoadPortfolioAsync();
        Assert.Equal(25_000m, loaded.CashBalance);
    }

    [Theory]
    [InlineData(1999)] // wall-clock jump far into past
    [InlineData(2099)] // wall-clock jump far into future
    public async Task Lk03_ClockJumps_PidReuse_AndUnknownOwner_NeverStealLivePortfolioLease(int lockTimestampYear)
    {
        using (var setup = new UserPortfolioRepository(CustomPath))
        {
            await setup.SavePortfolioAsync(new PortfolioManager().RebuildPortfolio(
                0m, new[] { Deposit(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 10_000m) }));
        }

        IDisposable? activeLease = SchedulerFileLease.TryAcquire(LockPath);
        Assert.NotNull(activeLease);
        try
        {
            // Simulate reused PID / unknown owner text in the held lease handle + extreme clock jump timestamp
            if (activeLease is FileStream fs)
            {
                byte[] payload = System.Text.Encoding.UTF8.GetBytes("pid=4;owner=unknown");
                fs.Write(payload, 0, payload.Length);
                fs.Flush();
            }
            File.SetLastWriteTimeUtc(LockPath, new DateTime(lockTimestampYear, 6, 15, 0, 0, 0, DateTimeKind.Utc));

            Assert.True(SchedulerFileLease.IsHeld(LockPath));

            using var contender = new UserPortfolioRepository(CustomPath) { LockTimeout = TimeSpan.FromMilliseconds(150) };
            await Assert.ThrowsAsync<IOException>(() => contender.SavePortfolioAsync(PortfolioFactory.Empty).AsTask());
            await Assert.ThrowsAsync<IOException>(() => ((IPortfolioLedgerStore)contender).UpdateHistoryAsync(h => h.ToList(), 0m));
            Assert.True(SchedulerFileLease.IsHeld(LockPath));
        }
        finally
        {
            activeLease.Dispose();
        }

        // Once the genuine live handle closes, leftover metadata does not block legitimate acquisition
        Assert.False(SchedulerFileLease.IsHeld(LockPath));
        using var recovered = new UserPortfolioRepository(CustomPath) { LockTimeout = TimeSpan.FromMilliseconds(500) };
        var result = await ((IPortfolioLedgerStore)recovered).UpdateHistoryAsync(
            h => h.Concat(new[] { Deposit(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), 1_000m) }).ToList(), 0m);
        Assert.True(result.Written);
    }
}

[Collection("PathDiscovery UIA environment")]
public sealed class UserPortfolioRepositoryReadOnlyLockTests
{
    [Fact]
    public async Task LoadPortfolioAsync_OnReadOnlyDataRoot_ReadsWithoutLockAndWritesNothing()
    {
        using var fixture = ReadOnlyDataRootFixture.Create();
        using (fixture.UseAsBaseDirectory())
        {
            using var repo = new UserPortfolioRepository(dataStorageState: TestDataStorageState.ReadOnlyState());

            var loaded = await repo.LoadPortfolioAsync();

            Assert.Empty(loaded.History);
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Root));
        }
    }

    [Fact]
    public async Task LoadPortfolioAsync_OnReadOnlyDataRootWithoutStorageState_ReadsWithoutLockAndWritesNothing()
    {
        using var fixture = ReadOnlyDataRootFixture.Create();
        using (fixture.UseAsBaseDirectory())
        {
            using var repo = new UserPortfolioRepository();

            var loaded = await repo.LoadPortfolioAsync();

            Assert.Empty(loaded.History);
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Root));
        }
    }
}
