using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// ClosedPosition.Id is now stable across rebuilds, so the closed-position view-model cache hits. The cached row must still show every edited value (spec 4.5).
/// </summary>
public sealed class PortfolioSummaryViewModelClosedPositionCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_vm_closed_cache_" + Guid.NewGuid().ToString("N"));
    private readonly Mock<IMarketDataProvider> _marketData = new();
    private readonly IDispatcherService _dispatcher = new SynchronousDispatcherService();
    private readonly Mock<IMessenger> _messenger = new();
    private readonly Mock<ILogger<PortfolioSummaryViewModel>> _logger = new();
    private readonly Mock<IWatchlistManager> _watchlists = new();
    private readonly Mock<IDialogService> _dialogs = new();
    private readonly Mock<IDesignTimeDetector> _designTime = new();
    private readonly Mock<ILocalizationService> _localization = new();

    public PortfolioSummaryViewModelClosedPositionCacheTests()
    {
        Directory.CreateDirectory(_root);
        _localization.Setup(l => l.GetString(It.IsAny<string>())).Returns<string>(k => k);
        _watchlists.Setup(w => w.GetAllProfiles()).Returns(Array.Empty<WatchlistProfile>());
        _marketData.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new Dictionary<string, decimal> { ["AAPL"] = 120m });
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort cleanup */ }
    }

    private PortfolioSummaryViewModel CreateVm(UserPortfolioRepository repo)
    {
        var manager = new PortfolioManager(repo);
        Func<EditTransactionDialogViewModel> dlgFactory = () =>
            new EditTransactionDialogViewModel(_marketData.Object, _dispatcher, _localization.Object);

        return new PortfolioSummaryViewModel(
            manager,
            _marketData.Object,
            _dispatcher,
            _messenger.Object,
            _logger.Object,
            _watchlists.Object,
            _dialogs.Object,
            dlgFactory,
            _designTime.Object,
            _localization.Object,
            dataStorageState: null,
            ledgerStore: repo);
    }

    private static void AssertRow(
        ClosedPositionViewModel expectedRow,
        PortfolioSummaryViewModel vm,
        decimal quantity,
        decimal entryPrice,
        decimal exitPrice,
        decimal totalFees,
        decimal realizedPnL,
        bool isProfit)
    {
        var row = Assert.Single(vm.ClosedPositions);
        Assert.Same(expectedRow, row);
        Assert.Equal(quantity, row.Quantity);
        Assert.Equal(entryPrice, row.EntryPrice);
        Assert.Equal(exitPrice, row.ExitPrice);
        Assert.Equal(totalFees, row.TotalFees);
        Assert.Equal(realizedPnL, row.RealizedPnL);
        Assert.Equal((exitPrice - entryPrice) / entryPrice * 100, row.PnLRate);
        Assert.Equal(isProfit, row.IsProfit);
        Assert.Equal(realizedPnL < 0, row.IsLoss);
    }

    [Fact]
    public async Task EditingAClosedTrade_KeepsTheSameRowAndRefreshesEveryValue()
    {
        var customPath = Path.Combine(_root, "portfolio.json");
        using var repo = new UserPortfolioRepository(customPath);
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var entry = new Transaction(start, TransactionType.Long, "AAPL", 10m, 100m, 0m, id: Guid.NewGuid());
        var exit = new Transaction(start.AddDays(1), TransactionType.ExitLong, "AAPL", 10m, 110m, 0m, id: Guid.NewGuid());
        await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(_ => new[] { entry, exit }, 100_000m);

        using var vm = CreateVm(repo);
        await EventuallyAsync(() => vm.ClosedPositions.Count == 1);
        var row = vm.ClosedPositions[0];
        AssertRow(row, vm, 10m, 100m, 110m, 0m, 100m, true);
        Assert.Equal(10m, row.PnLRate);

        // Step 1: exit price -> 120
        exit = Edit(exit, price: 120m);
        await EditAsync(vm, exit);
        AssertRow(row, vm, 10m, 100m, 120m, 0m, 200m, true);
        Assert.Equal(20m, row.PnLRate);

        // Step 2: entry price -> 90
        entry = Edit(entry, price: 90m);
        await EditAsync(vm, entry);
        AssertRow(row, vm, 10m, 90m, 120m, 0m, 300m, true);

        // Step 3: exit fee -> 5
        exit = Edit(exit, price: 120m, fee: 5m);
        await EditAsync(vm, exit);
        AssertRow(row, vm, 10m, 90m, 120m, 5m, 295m, true);

        // Step 4: exit quantity -> 4
        exit = Edit(exit, price: 120m, fee: 5m, quantity: 4m);
        await EditAsync(vm, exit);
        AssertRow(row, vm, 4m, 90m, 120m, 5m, 115m, true);

        // Step 5: exit price -> 80
        exit = Edit(exit, price: 80m, fee: 5m, quantity: 4m);
        await EditAsync(vm, exit);
        AssertRow(row, vm, 4m, 90m, 80m, 5m, -45m, false);
    }

    private static Transaction Edit(Transaction original, decimal price, decimal? fee = null, decimal? quantity = null) =>
        new(original.ExecutedAt, original.Type, original.Ticker, quantity ?? original.Quantity, price, 0m, fee: fee ?? original.Fee, id: original.Id);

    private async Task EditAsync(PortfolioSummaryViewModel vm, Transaction edited)
    {
        _dialogs.Setup(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>())).ReturnsAsync(edited);
        await vm.EditTransactionCommand.ExecuteAsync(edited);
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The view model did not load the closed position in time.");
            await Task.Delay(20);
        }
    }
}
