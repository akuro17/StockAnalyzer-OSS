using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>The headless ledger initialization (--init-portfolio): every status, the files it may and may not create, and the hand-off to the external writer.</summary>
public sealed class PortfolioLedgerInitializerTests : IDisposable
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_portfolio_init_" + Guid.NewGuid().ToString("N"));
    private readonly DuckDBConnectionManager _dbManager = new();

    private string PortfolioDir => Path.Combine(_root, "Portfolios");
    private string MarkerPath => Path.Combine(_root, PortfolioStorageLimits.ProtocolMarkerFileName);
    private string LockPath => Path.Combine(_root, PortfolioStorageLimits.LockFileName);
    private PortfoliosLocation Location => PortfoliosLocation.FromDirectory(PortfolioDir);

    public PortfolioLedgerInitializerTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        _dbManager.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort cleanup */ }
    }

    private sealed class StubMarketDataSource : IReadOnlyMarketDataSource
    {
        public Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "AAPL" });
        public Task<TickerMetadata?> TryGetStoredMetadataAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult<TickerMetadata?>(null);
        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult<DateTimeOffset?>(null);
    }

    private string[] AllFiles() => Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(_root, p)).OrderBy(p => p, StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task NullLocation_Throws()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => PortfolioLedgerInitializer.InitializeAsync(null!));
    }

    [Fact]
    public async Task DataRootMissing_CreatesNothing()
    {
        string missingRoot = Path.Combine(_root, "no_such_data");
        var location = PortfoliosLocation.FromDirectory(Path.Combine(missingRoot, "Portfolios"));

        var status = await PortfolioLedgerInitializer.InitializeAsync(location);

        Assert.Equal(PortfolioInitializeStatus.DataRootMissing, status);
        Assert.False(Directory.Exists(missingRoot));
    }

    [Fact]
    public async Task Initialized_WritesOnlyTheMarkerAndTheLock_NoTmpNoBakNoPortfoliosFolder_AndExternalDepositThenWorks()
    {
        var status = await PortfolioLedgerInitializer.InitializeAsync(Location);

        Assert.Equal(PortfolioInitializeStatus.Initialized, status);
        Assert.Equal(new[] { PortfolioStorageLimits.LockFileName, PortfolioStorageLimits.ProtocolMarkerFileName }, AllFiles());
        Assert.False(File.Exists(MarkerPath + ".tmp"));
        Assert.False(File.Exists(MarkerPath + ".bak"));
        Assert.False(Directory.Exists(PortfolioDir));

        using var writer = new PortfolioExternalWriteService(
            Location, new PortfolioWriteSettings(false), new StubMarketDataSource(), _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
            LockTimeout = TimeSpan.FromMilliseconds(200),
        };
        var deposit = new PortfolioAddRequest(
            Guid.NewGuid(), TransactionType.Deposit, FixedNowUtc.AddDays(-1),
            null, CurrencyCode.USD, null, null, null, 10_000m, null, null, null, null);
        var added = await writer.AddAsync(deposit, "test");

        Assert.Equal(PortfolioWriteStatus.Added, added.Status);
    }

    [Fact]
    public async Task SecondRun_IsAlreadyInitialized_AndLeavesTheMarkerBytesUnchanged()
    {
        await PortfolioLedgerInitializer.InitializeAsync(Location);
        byte[] before = File.ReadAllBytes(MarkerPath);

        var status = await PortfolioLedgerInitializer.InitializeAsync(Location);

        Assert.Equal(PortfolioInitializeStatus.AlreadyInitialized, status);
        Assert.Equal(before, File.ReadAllBytes(MarkerPath));
    }

    [Theory]
    [InlineData("positions.parquet")]
    [InlineData("transactions.parquet")]
    [InlineData("cash.parquet")]
    [InlineData("cash_balances.parquet")]
    [InlineData("external_changes.json")]
    [InlineData("external_changes.archive.jsonl")]
    [InlineData("portfolio.swap")]
    public async Task AnyLedgerFileWithoutMarker_IsLedgerExists_AndNothingIsWritten(string ledgerFile)
    {
        Directory.CreateDirectory(PortfolioDir);
        File.WriteAllText(Path.Combine(PortfolioDir, ledgerFile), "x");

        var status = await PortfolioLedgerInitializer.InitializeAsync(Location);

        Assert.Equal(PortfolioInitializeStatus.LedgerExists, status);
        Assert.False(File.Exists(MarkerPath));
        Assert.Equal("x", File.ReadAllText(Path.Combine(PortfolioDir, ledgerFile)));
    }

    [Theory]
    [InlineData("{\"protocol\":2}")]
    public async Task UnsupportedMarker_IsMarkerUnsupported_AndNotOverwritten(string content)
    {
        File.WriteAllText(MarkerPath, content);

        var status = await PortfolioLedgerInitializer.InitializeAsync(Location);

        Assert.Equal(PortfolioInitializeStatus.MarkerUnsupported, status);
        Assert.Equal(content, File.ReadAllText(MarkerPath));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    public async Task CorruptedOrEmptyMarker_IsUnavailable_AndNotOverwritten(string content)
    {
        File.WriteAllText(MarkerPath, content);

        var status = await PortfolioLedgerInitializer.InitializeAsync(Location);

        Assert.Equal(PortfolioInitializeStatus.Unavailable, status);
        Assert.Equal(content, File.ReadAllText(MarkerPath));
    }

    [Fact]
    public async Task ValidMarkerWithLedgerFiles_IsAlreadyInitialized()
    {
        File.WriteAllText(MarkerPath, "{\"protocol\":1}");
        Directory.CreateDirectory(PortfolioDir);
        File.WriteAllText(Path.Combine(PortfolioDir, "transactions.parquet"), "x");

        Assert.Equal(PortfolioInitializeStatus.AlreadyInitialized, await PortfolioLedgerInitializer.InitializeAsync(Location));
    }

    [Fact]
    public async Task LockHeldByAnotherHolder_IsBusy_AndNoMarkerIsWritten()
    {
        var (lease, writable) = await UserPortfolioRepository.TryAcquireStoreLockAsync(
            _root, TimeSpan.FromSeconds(1), allowReadOnlyBypass: false, createDataRootIfMissing: false, dataStorageState: null, CancellationToken.None);
        Assert.True(writable);
        using (lease)
        {
            var status = await PortfolioLedgerInitializer.InitializeAsync(Location);

            Assert.Equal(PortfolioInitializeStatus.Busy, status);
        }

        Assert.False(File.Exists(MarkerPath));
    }

    [Fact]
    public async Task MarkerPathIsADirectory_IsUnavailable()
    {
        Directory.CreateDirectory(MarkerPath);

        var status = await PortfolioLedgerInitializer.InitializeAsync(Location);

        Assert.Equal(PortfolioInitializeStatus.Unavailable, status);
        Assert.True(Directory.Exists(MarkerPath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(MarkerPath));
    }

    [Fact]
    public async Task CancelledToken_Propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        // A free lock is taken without checking the token only when it is not cancelled; a cancelled token must never be reported as a status.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PortfolioLedgerInitializer.InitializeAsync(Location, cts.Token));
    }
}
