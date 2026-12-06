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

public sealed class PortfolioSummaryViewModelLedgerStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_vm_ledger_" + Guid.NewGuid().ToString("N"));
    private readonly Mock<IMarketDataProvider> _marketData = new();
    private readonly IDispatcherService _dispatcher = new SynchronousDispatcherService();
    private readonly Mock<IMessenger> _messenger = new();
    private readonly Mock<ILogger<PortfolioSummaryViewModel>> _logger = new();
    private readonly Mock<IWatchlistManager> _watchlists = new();
    private readonly Mock<IDialogService> _dialogs = new();
    private readonly Mock<IDesignTimeDetector> _designTime = new();
    private readonly Mock<ILocalizationService> _localization = new();

    public PortfolioSummaryViewModelLedgerStoreTests()
    {
        Directory.CreateDirectory(_root);
        _localization.Setup(l => l.GetString(It.IsAny<string>())).Returns<string>(k => k);
        _watchlists.Setup(w => w.GetAllProfiles()).Returns(Array.Empty<WatchlistProfile>());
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

    // F4: an external addition occurring between opening the edit dialog and saving survives the GUI edit.
    [Fact]
    public async Task EditTransaction_WithConcurrentExternalAdd_PreservesBoth()
    {
        var customPath = Path.Combine(_root, "portfolio.json");
        using var appRepo = new UserPortfolioRepository(customPath);
        using var externalRepo = new UserPortfolioRepository(customPath);

        var d1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var original = new Transaction(d1, TransactionType.Long, "AAPL", 10m, 100m, 0m, id: Guid.NewGuid());
        var externalTx = new Transaction(d1.AddDays(1), TransactionType.Long, "MSFT", 5m, 200m, 0m, id: Guid.NewGuid());

        await ((IPortfolioLedgerStore)appRepo).UpdateHistoryAsync(_ => new[] { original }, 100_000m);

        var edited = new Transaction(d1, TransactionType.Long, "AAPL", 12m, 105m, 0m, id: original.Id);
        _dialogs.Setup(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>()))
            .Returns(async () =>
            {
                // External process adds MSFT while the user is in the modal dialog.
                await ((IPortfolioLedgerStore)externalRepo).UpdateHistoryAsync(
                    h => h.Concat(new[] { externalTx }).ToList(), 100_000m);
                return edited;
            });

        using var vm = CreateVm(appRepo);
        await vm.EditTransactionCommand.ExecuteAsync(original);

        var reloaded = await appRepo.LoadPortfolioAsync();
        Assert.Equal(2, reloaded.History.Count);
        Assert.Equal(12m, reloaded.Positions["AAPL"].Quantity);
        Assert.Equal(5m, reloaded.Positions["MSFT"].Quantity);
    }

    [Fact]
    public async Task AddExitDeleteAndDeleteMany_WithLedgerStore_UseLockedUpdates()
    {
        var customPath = Path.Combine(_root, "portfolio.json");
        using var repo = new UserPortfolioRepository(customPath);
        var d1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var buy = new Transaction(d1, TransactionType.Long, "AAPL", 10m, 100m, 0m, id: Guid.NewGuid());
        var exit = new Transaction(d1.AddDays(1), TransactionType.ExitLong, "AAPL", 4m, 120m, 0m, id: Guid.NewGuid());
        var extra = new Transaction(d1.AddDays(2), TransactionType.Deposit, null, 0m, 0m, 1_000m, id: Guid.NewGuid());

        using var vm = CreateVm(repo);

        // Add
        _dialogs.Setup(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>())).ReturnsAsync(buy);
        await vm.AddTransactionCommand.ExecuteAsync("Long");
        Assert.Single((await repo.LoadPortfolioAsync()).History);

        // Exit
        _dialogs.Setup(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>())).ReturnsAsync(exit);
        await vm.ExitPositionCommand.ExecuteAsync(new PortfolioPositionViewModel
        {
            Symbol = "AAPL",
            Quantity = 10m,
            AveragePrice = 100m,
            CurrentPrice = 120m,
            IsShort = false,
        });
        Assert.Equal(2, (await repo.LoadPortfolioAsync()).History.Count);

        // Add extra then delete single and delete many
        await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(h => h.Concat(new[] { extra }).ToList(), 100_000m);
        _dialogs.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);

        await vm.DeleteTransactionCommand.ExecuteAsync(extra);
        Assert.Equal(2, (await repo.LoadPortfolioAsync()).History.Count);

        await vm.DeleteTransactionsCommand.ExecuteAsync(new[] { buy, exit });
        Assert.Empty((await repo.LoadPortfolioAsync()).History);
    }

    [Fact]
    public async Task EditAndDelete_WhenOriginalMissing_WriteNothing()
    {
        var customPath = Path.Combine(_root, "portfolio.json");
        using var repo = new UserPortfolioRepository(customPath);
        var d1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var existing = new Transaction(d1, TransactionType.Deposit, null, 0m, 0m, 1_000m, id: Guid.NewGuid());
        var missing = new Transaction(d1, TransactionType.Deposit, null, 0m, 0m, 500m, id: Guid.NewGuid());

        await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(_ => new[] { existing }, 100_000m);
        var portfolioDir = Path.Combine(_root, "Portfolios");
        var before = Directory.GetFiles(portfolioDir).ToDictionary(Path.GetFileName, File.ReadAllBytes);

        using var vm = CreateVm(repo);
        _dialogs.Setup(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>())).ReturnsAsync(missing);
        _dialogs.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);

        await vm.EditTransactionCommand.ExecuteAsync(missing);
        await vm.DeleteTransactionCommand.ExecuteAsync(missing);
        await vm.DeleteTransactionsCommand.ExecuteAsync(new[] { missing });

        var after = Directory.GetFiles(portfolioDir).ToDictionary(Path.GetFileName, File.ReadAllBytes);
        foreach (var (name, bytes) in before)
        {
            Assert.Equal(bytes, after[name!]);
        }
    }
}
