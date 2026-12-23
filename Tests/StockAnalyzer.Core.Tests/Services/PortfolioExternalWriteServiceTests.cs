using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class PortfolioExternalWriteServiceTests : IDisposable
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_portfolio_ext_write_" + Guid.NewGuid().ToString("N"));
    private readonly DuckDBConnectionManager _dbManager = new();
    private string PortfolioDir => Path.Combine(_root, "Portfolios");
    private string CustomPath => Path.Combine(_root, "portfolio.json");
    private string MarkerPath => Path.Combine(_root, PortfolioStorageLimits.ProtocolMarkerFileName);
    private string LockPath => Path.Combine(_root, PortfolioStorageLimits.LockFileName);
    private string JournalPath => Path.Combine(PortfolioDir, UserPortfolioRepository.ExternalChangesFileName);

    public PortfolioExternalWriteServiceTests()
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
        private readonly IReadOnlyList<string> _tickers;
        public StubMarketDataSource(params string[] tickers) => _tickers = tickers;
        public Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_tickers);
        public Task<TickerMetadata?> TryGetStoredMetadataAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult<TickerMetadata?>(null);
        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string canonicalSymbol, CancellationToken cancellationToken = default)
            => Task.FromResult<DateTimeOffset?>(null);
    }

    private PortfolioExternalWriteService CreateWriter(
        bool allowModifyAppTransactions = false,
        params string[] tickers)
        => new(
            PortfoliosLocation.FromDirectory(PortfolioDir),
            new PortfolioWriteSettings(allowModifyAppTransactions),
            new StubMarketDataSource(tickers.Length == 0 ? new[] { "AAPL", "MSFT", "7203-T", "BRK-B" } : tickers),
            _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
            LockTimeout = TimeSpan.FromMilliseconds(200),
        };

    [Fact]
    public async Task MalformedMarkerIsUnavailableButUnsupportedMarkerIsNotReady_AndNeitherIsRewritten()
    {
        using var writer = CreateWriter();
        foreach (var (raw, expected) in new[] { ("{", PortfolioWriteStatus.Unavailable), ("{\"protocol\":99}", PortfolioWriteStatus.NotReady) })
        {
            await File.WriteAllTextAsync(MarkerPath, raw);
            var get = await writer.GetAsync(Guid.NewGuid());
            Assert.Equal(expected, get.Status);
            var deposit = new PortfolioAddRequest(Guid.NewGuid(), TransactionType.Deposit, FixedNowUtc.AddDays(-1),
                null, CurrencyCode.USD, null, null, null, 25m, null, null, null, null);
            await AssertNothingWrittenAsync(() => writer.AddAsync(deposit, "pe02"), expected);
            Assert.Equal(raw, await File.ReadAllTextAsync(MarkerPath));
        }
    }

    [Fact]
    public async Task AddAgainstInconsistentHistory_ReturnsLedgerInvalidBeforeAnyMutation()
    {
        await InitializeProtocolMarkerAsync();
        using var repo = new UserPortfolioRepository(CustomPath);
        var row = new Transaction(FixedNowUtc.AddDays(-2), TransactionType.ExitLong, "AAPL", 1m, 55m, 0m);
        await repo.SavePortfolioAsync(new Portfolio(0m, history: new[] { row }));
        using var writer = CreateWriter();
        var add = new PortfolioAddRequest(Guid.NewGuid(), TransactionType.Long, FixedNowUtc.AddDays(-1),
            "AAPL", CurrencyCode.USD, 1m, 55m, null, null, null, null, null, null);
        await AssertNothingWrittenAsync(() => writer.AddAsync(add, "pe02"), PortfolioWriteStatus.LedgerInvalid);
    }

    private async Task InitializeProtocolMarkerAsync()
    {
        using var repo = new UserPortfolioRepository(CustomPath);
        await repo.LoadPortfolioAsync();
    }

    private Dictionary<string, byte[]> SnapshotAll()
        => Directory.Exists(_root)
            ? Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
                .Where(p => !string.Equals(Path.GetFileName(p), PortfolioStorageLimits.LockFileName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(p => p, File.ReadAllBytes)
            : new Dictionary<string, byte[]>();

    private async Task AssertNothingWrittenAsync(Func<Task<PortfolioWriteResult>> action, PortfolioWriteStatus expectedStatus)
    {
        var before = SnapshotAll();
        var result = await action();
        Assert.Equal(expectedStatus, result.Status);
        var after = SnapshotAll();
        Assert.Equal(before.Keys, after.Keys);
        foreach (var (path, bytes) in before)
        {
            Assert.Equal(bytes, after[path]);
        }
    }

    [Fact]
    public async Task EmptyDataRoot_MarkerLifecycle_WorksAndNoMarkerReturnsNotReadyWithoutCreatingPortfolios()
    {
        var writer = CreateWriter();
        var deposit = new PortfolioAddRequest(
            Guid.NewGuid(), TransactionType.Deposit, FixedNowUtc.AddDays(-1),
            null, CurrencyCode.USD, null, null, null, 10_000m, null, null, null, null);

        // No marker -> NotReady, nothing created inside Portfolios, no recovery run.
        await AssertNothingWrittenAsync(() => writer.AddAsync(deposit, "test"), PortfolioWriteStatus.NotReady);
        Assert.False(Directory.Exists(PortfolioDir));

        // Get without marker -> NotReady and must not recover swap.
        Directory.CreateDirectory(PortfolioDir);
        File.WriteAllText(Path.Combine(PortfolioDir, "portfolio.swap"), "0|positions.parquet");
        var getNoMarker = await writer.GetAsync(deposit.Id!.Value);
        Assert.Equal(PortfolioWriteStatus.NotReady, getNoMarker.Status);
        Assert.True(File.Exists(Path.Combine(PortfolioDir, "portfolio.swap")));
        Directory.Delete(PortfolioDir, recursive: true);

        // One application Load creates folder and marker -> external add succeeds.
        await InitializeProtocolMarkerAsync();
        Assert.True(File.Exists(MarkerPath));
        var added1 = await writer.AddAsync(deposit, "test");
        Assert.Equal(PortfolioWriteStatus.Added, added1.Status);

        // Marker present and Portfolios folder deleted -> external add succeeds.
        Directory.Delete(PortfolioDir, recursive: true);
        var added2 = await writer.AddAsync(deposit with { Id = Guid.NewGuid() }, "test");
        Assert.Equal(PortfolioWriteStatus.Added, added2.Status);
        Assert.True(Directory.Exists(PortfolioDir));
    }

    [Fact]
    public async Task AddAndGet_RoundTripsNormalizedDecimalsAndMicroseconds_AndRevisionIsStableAcrossReload()
    {
        await InitializeProtocolMarkerAsync();
        var writer = CreateWriter();
        var id = Guid.NewGuid();
        var executedAtWithOffset = new DateTimeOffset(2026, 6, 1, 18, 30, 5, 123, TimeSpan.FromHours(9))
            .AddTicks(4569); // 7th digit 9 truncated to .123456

        var addResult = await writer.AddAsync(new PortfolioAddRequest(
            id, TransactionType.Long, executedAtWithOffset, "AAPL", CurrencyCode.USD,
            10.00000000005m, 150.12345678905m, 1.50000000005m, null, null, "entry note", 200.00000000005m, 120.00000000005m), "claude");

        Assert.Equal(PortfolioWriteStatus.Added, addResult.Status);
        Assert.Equal(id, addResult.Id);
        Assert.NotNull(addResult.Revision);

        var fetched = await writer.GetAsync(id);
        Assert.Equal(PortfolioWriteStatus.Found, fetched.Status);
        Assert.NotNull(fetched.Item);
        Assert.True(fetched.Item!.CreatedExternally);
        Assert.Equal(addResult.Revision, fetched.Item.Revision);
        Assert.Equal(TimeSpan.Zero, fetched.Item.Row.ExecutedAt.Offset);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 9, 30, 5, 123, TimeSpan.Zero).AddTicks(4560), fetched.Item.Row.ExecutedAt);
        Assert.Equal(10.0000000001m, fetched.Item.Row.Quantity);
        Assert.Equal(150.1234567891m, fetched.Item.Row.PricePerUnit);
        Assert.Equal(1.5000000001m, fetched.Item.Row.Fee);

        using var repo = new UserPortfolioRepository(CustomPath);
        var loaded = await repo.LoadPortfolioAsync();
        var storedRow = Assert.Single(loaded.History);
        Assert.Equal(addResult.Revision, PortfolioRevision.Of(storedRow));
    }

    [Fact]
    public async Task HandComputedOracle_AllSixTypesAndFifoPartialExit_MatchesExpectedCashAndPnL()
    {
        await InitializeProtocolMarkerAsync();
        var writer = CreateWriter();
        var t0 = FixedNowUtc.AddDays(-10);

        // 1. Deposit 10,000 USD
        Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(new PortfolioAddRequest(
            null, TransactionType.Deposit, t0, null, CurrencyCode.USD, null, null, null, 10_000m, null, null, null, null), "c")).Status);
        // 2. Withdraw 1,000 USD -> USD cash = 9,000
        Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(new PortfolioAddRequest(
            null, TransactionType.Withdrawal, t0.AddDays(1), null, CurrencyCode.USD, null, null, null, 1_000m, null, null, null, null), "c")).Status);
        // 3. Long 10 AAPL @ 100 + fee 10 -> USD cash = 9000 - 1010 = 7990
        Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(new PortfolioAddRequest(
            null, TransactionType.Long, t0.AddDays(2), "AAPL", CurrencyCode.USD, 10m, 100m, 10m, null, null, null, null, null), "c")).Status);
        // 4. ExitLong 4 AAPL @ 120 + fee 4 -> entryFee = round4(10*4/10) = 4, exitFee = 4, pnl = 4*(120-100)-4-4 = 72; USD cash = 7990 + 476 = 8466
        Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(new PortfolioAddRequest(
            null, TransactionType.ExitLong, t0.AddDays(3), "AAPL", CurrencyCode.USD, 4m, 120m, 4m, null, null, null, null, null), "c")).Status);
        // 5. Short 5 MSFT @ 200 + fee 5 -> USD cash = 8466 + 995 = 9461
        Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(new PortfolioAddRequest(
            null, TransactionType.Short, t0.AddDays(4), "MSFT", CurrencyCode.USD, 5m, 200m, 5m, null, null, null, null, null), "c")).Status);
        // 6. ExitShort 2 MSFT @ 180 + fee 2 -> entryFee = round4(5*2/5) = 2, exitFee = 2, pnl = 2*(200-180)-2-2 = 36; USD cash = 9461 - 362 = 9099
        Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(new PortfolioAddRequest(
            null, TransactionType.ExitShort, t0.AddDays(5), "MSFT", CurrencyCode.USD, 2m, 180m, 2m, null, null, null, null, null), "c")).Status);

        // 7. JPY Deposit 100,000, Buy 10 7203.T @ 2000, Exit 5 @ 2200 -> JPY cash = 100000 - 20000 + 11000 = 91000
        Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(new PortfolioAddRequest(
            null, TransactionType.Deposit, t0.AddDays(6), null, CurrencyCode.JPY, null, null, null, 100_000m, 0.0067m, null, null, null), "c")).Status);
        Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(new PortfolioAddRequest(
            null, TransactionType.Long, t0.AddDays(7), "7203-T", CurrencyCode.JPY, 10m, 2000m, 0m, null, 0.0067m, null, null, null), "c")).Status);
        Assert.Equal(PortfolioWriteStatus.Added, (await writer.AddAsync(new PortfolioAddRequest(
            null, TransactionType.ExitLong, t0.AddDays(8), "7203-T", CurrencyCode.JPY, 5m, 2200m, 0m, null, 0.0067m, null, null, null), "c")).Status);

        using var repo = new UserPortfolioRepository(CustomPath);
        var portfolio = await repo.LoadPortfolioAsync();
        Assert.Equal(9099m, portfolio.CashBalances[CurrencyCode.USD]);
        Assert.Equal(91_000m, portfolio.CashBalances[CurrencyCode.JPY]);
        Assert.Equal(6m, portfolio.Positions["AAPL"].Quantity);
        Assert.Equal(3m, portfolio.Positions["MSFT_Short"].Quantity);
        Assert.Equal(5m, portfolio.Positions["7203-T"].Quantity);

        var rebuilt = new PortfolioManager().RebuildPortfolio(0m, portfolio.History, PortfolioAccountingDefaults.CostBasis);
        Assert.Equal(108m, rebuilt.RealizedPnLByCurrency![CurrencyCode.USD]); // 72 + 36
        Assert.Equal(1_000m, rebuilt.RealizedPnLByCurrency![CurrencyCode.JPY]);
    }

    [Fact]
    public async Task AllRefusalStatuses_WriteNothingByteForByte()
    {
        await InitializeProtocolMarkerAsync();
        var writer = CreateWriter();
        var t0 = FixedNowUtc.AddDays(-5);

        // Seed one app-created row
        var appId = Guid.NewGuid();
        var appTx = new Transaction(t0, TransactionType.Deposit, null, 0m, 0m, 1_000m, id: appId);
        using (var repo = new UserPortfolioRepository(CustomPath))
        {
            await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(_ => new[] { appTx }, 0m);
        }

        // Seed one MCP-created row
        var mcpId = Guid.NewGuid();
        var added = await writer.AddAsync(new(
            mcpId, TransactionType.Long, FixedNowUtc.AddDays(-4), "AAPL",
            CurrencyCode.USD, 5m, 100m, 0m, null, null, "initial", 150m, 80m), "c");
        Assert.Equal(PortfolioWriteStatus.Added, added.Status);

        // InvalidArgument
        await AssertNothingWrittenAsync(() => writer.AddAsync(new(
            null, TransactionType.Deposit, FixedNowUtc.AddDays(-1), null, CurrencyCode.USD,
            null, null, null, -5m, null, null, null, null), "c"), PortfolioWriteStatus.InvalidArgument);

        // SymbolNotFound
        await AssertNothingWrittenAsync(() => writer.AddAsync(new(
            null, TransactionType.Long, FixedNowUtc.AddDays(-1), "UNREG", CurrencyCode.USD,
            1m, 10m, null, null, null, null, null, null), "c"), PortfolioWriteStatus.SymbolNotFound);

        // LedgerInvalid (Withdrawal > USD cash -> refused by PortfolioManager, and Exit > held)
        await AssertNothingWrittenAsync(() => writer.AddAsync(new(
            null, TransactionType.Withdrawal, FixedNowUtc.AddDays(-1), null, CurrencyCode.USD,
            null, null, null, 50_000m, null, null, null, null), "c"), PortfolioWriteStatus.LedgerInvalid);
        await AssertNothingWrittenAsync(() => writer.AddAsync(new(
            null, TransactionType.ExitLong, FixedNowUtc.AddDays(-1), "AAPL", CurrencyCode.USD,
            99m, 100m, null, null, null, null, null, null), "c"), PortfolioWriteStatus.LedgerInvalid);

        // Forbidden (app row when AllowModifyAppTransactions == false)
        await AssertNothingWrittenAsync(() => writer.UpdateAsync(new(
            appId, PortfolioRevision.Of(appTx), null, null, null, null, null, 2000m, null, null, null, null,
            new HashSet<string>()), "c"), PortfolioWriteStatus.Forbidden);
        await AssertNothingWrittenAsync(() => writer.DeleteAsync(appId, PortfolioRevision.Of(appTx), "c"), PortfolioWriteStatus.Forbidden);

        // NotFound
        await AssertNothingWrittenAsync(() => writer.UpdateAsync(new(
            Guid.NewGuid(), "deadbeef", null, null, null, null, null, null, null, "x", null, null,
            new HashSet<string>()), "c"), PortfolioWriteStatus.NotFound);
        await AssertNothingWrittenAsync(() => writer.DeleteAsync(Guid.NewGuid(), "deadbeef", "c"), PortfolioWriteStatus.NotFound);

        // Conflict (wrong revision on update/delete; same Id with different values on add)
        await AssertNothingWrittenAsync(() => writer.UpdateAsync(new(
            mcpId, "wrong-rev", null, null, 6m, null, null, null, null, null, null, null,
            new HashSet<string>()), "c"), PortfolioWriteStatus.Conflict);
        await AssertNothingWrittenAsync(() => writer.DeleteAsync(mcpId, "wrong-rev", "c"), PortfolioWriteStatus.Conflict);
        await AssertNothingWrittenAsync(() => writer.AddAsync(new(
            mcpId, TransactionType.Long, FixedNowUtc.AddDays(-4), "AAPL", CurrencyCode.USD,
            6m, 100m, 0m, null, null, "initial", 150m, 80m), "c"), PortfolioWriteStatus.Conflict);

        // Idempotency: AlreadyExists (same Id & same values); Unchanged (same resulting values with any revision)
        var retryAdd = await writer.AddAsync(new(
            mcpId, TransactionType.Long, FixedNowUtc.AddDays(-4), "AAPL", CurrencyCode.USD,
            5m, 100m, 0m, null, null, "initial", 150m, 80m), "c");
        Assert.Equal(PortfolioWriteStatus.AlreadyExists, retryAdd.Status);
        Assert.Equal(added.Revision, retryAdd.Revision);

        var unchanged = await writer.UpdateAsync(new(
            mcpId, "any-revision-accepted-when-unchanged", null, null, 5m, null, null, null, null, null, null, null,
            new HashSet<string>()), "c");
        Assert.Equal(PortfolioWriteStatus.Unchanged, unchanged.Status);
        Assert.Equal(added.Revision, unchanged.Revision);

        // Busy while another handle holds lock
        using (var lease = SchedulerFileLease.TryAcquire(LockPath))
        {
            Assert.NotNull(lease);
            await AssertNothingWrittenAsync(() => writer.DeleteAsync(mcpId, added.Revision!, "c"), PortfolioWriteStatus.Busy);
            Assert.Equal(PortfolioWriteStatus.Busy, (await writer.GetAsync(mcpId)).Status);
        }

        // Delete -> AlreadyDeleted -> Conflict when reusing retired Id
        var deleted = await writer.DeleteAsync(mcpId, added.Revision!, "c");
        Assert.Equal(PortfolioWriteStatus.Deleted, deleted.Status);
        Assert.Null(deleted.Revision);

        var alreadyDeleted = await writer.DeleteAsync(mcpId, added.Revision!, "c");
        Assert.Equal(PortfolioWriteStatus.AlreadyDeleted, alreadyDeleted.Status);

        await AssertNothingWrittenAsync(() => writer.AddAsync(new(
            mcpId, TransactionType.Long, FixedNowUtc.AddDays(-1), "AAPL", CurrencyCode.USD,
            1m, 100m, 0m, null, null, null, null, null), "c"), PortfolioWriteStatus.Conflict);
    }

    [Fact]
    public async Task SpellingResolution_And_D8CurrencyConsistency_And_SyntheticRejection()
    {
        await InitializeProtocolMarkerAsync();
        var t0 = FixedNowUtc.AddDays(-10);

        // Seed history with 7203.T closed, 7203-T open on Long side, and an unregistered symbol UNREG open on Long side.
        using (var repo = new UserPortfolioRepository(CustomPath))
        {
            var history = new[]
            {
                new Transaction(t0, TransactionType.Deposit, null, 0m, 0m, 1_000_000m,
                    price: new Money(1_000_000m, CurrencyCode.JPY), commission: new Money(0m, CurrencyCode.JPY),
                    appliedRate: new ExchangeRate(CurrencyCode.JPY, CurrencyCode.USD, 0.0067m, t0.UtcDateTime)),
                new Transaction(t0.AddDays(1), TransactionType.Long, "7203.T", 10m, 2000m, 0m,
                    price: new Money(2000m, CurrencyCode.JPY), commission: new Money(0m, CurrencyCode.JPY),
                    appliedRate: new ExchangeRate(CurrencyCode.JPY, CurrencyCode.USD, 0.0067m, t0.AddDays(1).UtcDateTime)),
                new Transaction(t0.AddDays(2), TransactionType.ExitLong, "7203.T", 10m, 2100m, 0m,
                    price: new Money(2100m, CurrencyCode.JPY), commission: new Money(0m, CurrencyCode.JPY),
                    appliedRate: new ExchangeRate(CurrencyCode.JPY, CurrencyCode.USD, 0.0067m, t0.AddDays(2).UtcDateTime)),
                new Transaction(t0.AddDays(3), TransactionType.Long, "7203-T", 5m, 2200m, 0m,
                    price: new Money(2200m, CurrencyCode.JPY), commission: new Money(0m, CurrencyCode.JPY),
                    appliedRate: new ExchangeRate(CurrencyCode.JPY, CurrencyCode.USD, 0.0067m, t0.AddDays(3).UtcDateTime)),
                new Transaction(t0.AddDays(4), TransactionType.Long, "UNREG", 3m, 50m, 0m,
                    price: new Money(50m, CurrencyCode.USD), commission: new Money(0m, CurrencyCode.USD)),
            };
            await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(_ => history, 0m);
        }

        var writer = CreateWriter(tickers: new[] { "AAPL", "MSFT", "7203-T" });

        // AAPL + MSFT synthetic expression -> InvalidArgument
        await AssertNothingWrittenAsync(() => writer.AddAsync(new(
            null, TransactionType.Long, FixedNowUtc.AddDays(-1), "AAPL + MSFT", CurrencyCode.USD,
            1m, 100m, null, null, null, null, null, null), "c"), PortfolioWriteStatus.InvalidArgument);

        // 7203.T closed and 7203-T open -> add goes to 7203-T
        var addToyota = await writer.AddAsync(new(
            null, TransactionType.Long, FixedNowUtc.AddDays(-1), "7203.T", CurrencyCode.JPY,
            2m, 2300m, null, null, 0.0067m, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.Added, addToyota.Status);
        var toyotaFetched = await writer.GetAsync(addToyota.Id);
        Assert.Equal("7203-T", toyotaFetched.Item!.Row.Ticker);

        // D-8: different currency for same ticker spelling and side (USD for 7203-T Long) -> InvalidArgument at currency
        var wrongCurrency = await writer.AddAsync(new(
            null, TransactionType.Long, FixedNowUtc.AddDays(-1), "7203-T", CurrencyCode.USD,
            1m, 15m, null, null, null, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.InvalidArgument, wrongCurrency.Status);
        Assert.Equal("currency", wrongCurrency.ErrorField);

        // Exit of held unregistered symbol succeeds; Long of held unregistered symbol is SymbolNotFound
        var longUnreg = await writer.AddAsync(new(
            null, TransactionType.Long, FixedNowUtc.AddDays(-1), "UNREG", CurrencyCode.USD,
            1m, 50m, null, null, null, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.SymbolNotFound, longUnreg.Status);

        var exitUnreg = await writer.AddAsync(new(
            null, TransactionType.ExitLong, FixedNowUtc.AddDays(-1), "UNREG", CurrencyCode.USD,
            1m, 55m, null, null, null, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.Added, exitUnreg.Status);

        // Two spellings open on the same side -> Conflict ("ambiguous ticker spelling")
        using (var repo = new UserPortfolioRepository(CustomPath))
        {
            await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(h => h.Concat(new[]
            {
                new Transaction(t0.AddDays(5), TransactionType.Long, "7203.T", 1m, 2250m, 0m,
                    price: new Money(2250m, CurrencyCode.JPY), commission: new Money(0m, CurrencyCode.JPY),
                    appliedRate: new ExchangeRate(CurrencyCode.JPY, CurrencyCode.USD, 0.0067m, t0.AddDays(5).UtcDateTime)),
            }).ToList(), 0m);
        }

        var ambiguous = await writer.AddAsync(new(
            null, TransactionType.Long, FixedNowUtc.AddDays(-1), "7203.T", CurrencyCode.JPY,
            1m, 2300m, null, null, 0.0067m, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.Conflict, ambiguous.Status);
    }

    [Fact]
    public async Task TwoWritersInParallel_LoseNoRowAndNoJournalEntry()
    {
        await InitializeProtocolMarkerAsync();
        var writerA = CreateWriter();
        var writerB = CreateWriter();
        writerA = new PortfolioExternalWriteService(PortfoliosLocation.FromDirectory(PortfolioDir), new PortfolioWriteSettings(), new StubMarketDataSource("AAPL"), _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
            LockTimeout = TimeSpan.FromSeconds(10),
        };
        writerB = new PortfolioExternalWriteService(PortfoliosLocation.FromDirectory(PortfolioDir), new PortfolioWriteSettings(), new StubMarketDataSource("AAPL"), _dbManager)
        {
            UtcNowProvider = () => FixedNowUtc,
            LockTimeout = TimeSpan.FromSeconds(10),
        };

        var tasksA = Enumerable.Range(0, 4).Select(i => writerA.AddAsync(new(
            null, TransactionType.Deposit, FixedNowUtc.AddDays(-10 + i), null, CurrencyCode.USD,
            null, null, null, 100m + i, null, $"a-{i}", null, null), "clientA"));
        var tasksB = Enumerable.Range(0, 4).Select(i => writerB.AddAsync(new(
            null, TransactionType.Deposit, FixedNowUtc.AddDays(-10 + i), null, CurrencyCode.USD,
            null, null, null, 200m + i, null, $"b-{i}", null, null), "clientB"));

        var results = await Task.WhenAll(tasksA.Concat(tasksB));
        Assert.All(results, r => Assert.Equal(PortfolioWriteStatus.Added, r.Status));

        using var repo = new UserPortfolioRepository(CustomPath);
        var loaded = await repo.LoadPortfolioAsync();
        Assert.Equal(8, loaded.History.Count);

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(JournalPath));
        var entries = doc.RootElement.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(8, entries.Count);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => (long)i), entries.Select(e => e.GetProperty("seq").GetInt64()));
    }

    [Fact]
    public async Task CorruptOrUnknownVersionJournal_ReturnsUnavailableAndIsNeverOverwritten()
    {
        await InitializeProtocolMarkerAsync();
        Directory.CreateDirectory(PortfolioDir);
        byte[] badJournal = System.Text.Encoding.UTF8.GetBytes("{\"version\":99,\"entries\":[]}");
        await File.WriteAllBytesAsync(JournalPath, badJournal);

        var writer = CreateWriter();
        await AssertNothingWrittenAsync(() => writer.AddAsync(new(
            null, TransactionType.Deposit, FixedNowUtc.AddDays(-1), null, CurrencyCode.USD,
            null, null, null, 100m, null, null, null, null), "c"), PortfolioWriteStatus.Unavailable);
    }

    [Fact]
    public async Task Update_PreservesTypeTickerRelatedId_SupportsClearFieldsAndCurrencySwitch_AndAllowModifyAppToggle()
    {
        await InitializeProtocolMarkerAsync();
        var relatedId = Guid.NewGuid();
        var t0 = FixedNowUtc.AddDays(-5);
        var jpyDeposit = new Transaction(t0.AddMinutes(-1), TransactionType.Deposit, null, 0m, 0m, 500_000m,
            id: Guid.NewGuid(),
            price: new Money(500_000m, CurrencyCode.JPY),
            commission: new Money(0m, CurrencyCode.JPY),
            appliedRate: new ExchangeRate(CurrencyCode.JPY, CurrencyCode.USD, 0.0067m, t0.AddMinutes(-1).UtcDateTime));
        var appTx = new Transaction(t0, TransactionType.Long, "AAPL", 10m, 100m, 0m, 1m,
            "app note", 150m, 80m, Guid.NewGuid(), relatedId,
            new Money(100m, CurrencyCode.USD), new Money(1m, CurrencyCode.USD));

        using (var repo = new UserPortfolioRepository(CustomPath))
        {
            await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(_ => new[] { jpyDeposit, appTx }, 0m);
        }

        var writerAllowed = CreateWriter(allowModifyAppTransactions: true);
        var getApp = await writerAllowed.GetAsync(appTx.Id);
        Assert.False(getApp.Item!.CreatedExternally);

        // Update clearing targetPrice and stopLoss, switching currency USD -> JPY with rate
        var updated = await writerAllowed.UpdateAsync(new PortfolioUpdateRequest(
            appTx.Id,
            PortfolioRevision.Of(appTx),
            null,
            CurrencyCode.JPY,
            null,
            15_000m,
            null,
            null,
            0.0067m,
            null,
            null,
            null,
            new HashSet<string> { PortfolioClearFields.TargetPrice, PortfolioClearFields.StopLoss }), "c");

        Assert.Equal(PortfolioWriteStatus.Updated, updated.Status);
        var after = (await writerAllowed.GetAsync(appTx.Id)).Item!;
        Assert.Equal(TransactionType.Long, after.Row.Type);
        Assert.Equal("AAPL", after.Row.Ticker);
        Assert.Equal(relatedId, after.Row.RelatedTransactionId);
        Assert.Null(after.Row.TargetPrice);
        Assert.Null(after.Row.StopLoss);
        Assert.Equal("app note", after.Row.Notes);
        Assert.Equal(CurrencyCode.JPY, after.Row.Price.Currency);
        Assert.Equal(0.0067m, after.Row.AppliedRate!.Value.Rate);

        // Switch back to USD -> rate dropped
        var backToUsd = await writerAllowed.UpdateAsync(new PortfolioUpdateRequest(
            appTx.Id, after.Revision, null, CurrencyCode.USD, null, 105m, null, null, null, null, null, null,
            new HashSet<string> { PortfolioClearFields.Notes }), "c");
        Assert.Equal(PortfolioWriteStatus.Updated, backToUsd.Status);
        var afterUsd = (await writerAllowed.GetAsync(appTx.Id)).Item!;
        Assert.Null(afterUsd.Row.Notes);
        Assert.Null(afterUsd.Row.AppliedRate);
        Assert.Equal(CurrencyCode.USD, afterUsd.Row.Price.Currency);
    }

    [Fact]
    public async Task Update_UsdRowWithExchangeRateToUsd_OmittedOrExplicitCurrency_ReturnsInvalidArgumentAndWritesNothing()
    {
        await InitializeProtocolMarkerAsync();
        var writer = CreateWriter();
        var t0 = FixedNowUtc.AddDays(-1);
        Guid id = Guid.NewGuid();
        var added = await writer.AddAsync(new PortfolioAddRequest(
            id, TransactionType.Deposit, t0, null, CurrencyCode.USD, null, null, null, 500m, null, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.Added, added.Status);
        string rev = added.Revision!;

        // 1. Omitted currency on an existing USD row + exchangeRateToUsd -> InvalidArgument
        await AssertNothingWrittenAsync(
            () => writer.UpdateAsync(new PortfolioUpdateRequest(
                id, rev, null, null, null, null, null, null, 1.5m, null, null, null, new HashSet<string>()), "c"),
            PortfolioWriteStatus.InvalidArgument);

        // 2. Omitted currency + notes change + exchangeRateToUsd on existing USD row -> InvalidArgument
        var withNotes = await writer.UpdateAsync(new PortfolioUpdateRequest(
            id, rev, null, null, null, null, null, null, 1.5m, "new note", null, null, new HashSet<string>()), "c");
        Assert.Equal(PortfolioWriteStatus.InvalidArgument, withNotes.Status);
        Assert.Equal("exchangeRateToUsd", withNotes.ErrorField);

        // 3. Explicit Currency = USD + exchangeRateToUsd via Core -> InvalidArgument
        var explicitUsd = await writer.UpdateAsync(new PortfolioUpdateRequest(
            id, rev, null, CurrencyCode.USD, null, null, null, null, 1.5m, null, null, null, new HashSet<string>()), "c");
        Assert.Equal(PortfolioWriteStatus.InvalidArgument, explicitUsd.Status);
        Assert.Equal("exchangeRateToUsd", explicitUsd.ErrorField);

        // 4. Switch JPY -> USD while explicitly passing exchangeRateToUsd -> InvalidArgument
        var jpyId = Guid.NewGuid();
        var jpyAdded = await writer.AddAsync(new PortfolioAddRequest(
            jpyId, TransactionType.Deposit, t0, null, CurrencyCode.JPY, null, null, null, 10_000m, 0.0065m, null, null, null), "c");
        Assert.Equal(PortfolioWriteStatus.Added, jpyAdded.Status);
        var jpyToUsdWithRate = await writer.UpdateAsync(new PortfolioUpdateRequest(
            jpyId, jpyAdded.Revision!, null, CurrencyCode.USD, null, null, null, 65m, 0.0065m, null, null, null, new HashSet<string>()), "c");
        Assert.Equal(PortfolioWriteStatus.InvalidArgument, jpyToUsdWithRate.Status);
        Assert.Equal("exchangeRateToUsd", jpyToUsdWithRate.ErrorField);
    }
}
