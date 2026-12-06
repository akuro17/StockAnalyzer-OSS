using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Moq;
using StockAnalyzer.Avalonia.Common;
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

public sealed class PortfolioSummaryViewModelExternalChangeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_vm_ext_msg_" + Guid.NewGuid().ToString("N"));
    private readonly Mock<IMarketDataProvider> _marketData = new();
    private readonly IDispatcherService _dispatcher = new SynchronousDispatcherService();
    private readonly IMessenger _messenger = new StrongReferenceMessenger();
    private readonly Mock<ILogger<PortfolioSummaryViewModel>> _logger = new();
    private readonly Mock<IWatchlistManager> _watchlists = new();
    private readonly Mock<IDialogService> _dialogs = new();
    private readonly Mock<IDesignTimeDetector> _designTime = new();
    private readonly Mock<ILocalizationService> _localization = new();

    public PortfolioSummaryViewModelExternalChangeTests()
    {
        Directory.CreateDirectory(_root);
        _localization.Setup(l => l.GetString(It.IsAny<string>())).Returns<string>(k => k);
        _watchlists.Setup(w => w.GetAllProfiles()).Returns(Array.Empty<WatchlistProfile>());
        _marketData.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new Dictionary<string, decimal> { ["NVDA"] = 125m });
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort cleanup */ }
    }

    [Fact]
    public async Task PortfolioChangedExternallyMessage_ReloadsAggregateView_IncludingUnprofiledTicker_AndEmitsPortfolioSelectedMessage()
    {
        var customPath = Path.Combine(_root, "portfolio.json");
        using var repo = new UserPortfolioRepository(customPath);
        var manager = new PortfolioManager(repo);

        var selectedMessages = new List<PortfolioSelectedMessage>();
        _messenger.Register<List<PortfolioSelectedMessage>, PortfolioSelectedMessage>(
            selectedMessages, static (list, msg) => list.Add(msg));

        using var vm = new PortfolioSummaryViewModel(
            manager,
            _marketData.Object,
            _dispatcher,
            _messenger,
            _logger.Object,
            _watchlists.Object,
            _dialogs.Object,
            () => new EditTransactionDialogViewModel(_marketData.Object, _dispatcher, _localization.Object),
            _designTime.Object,
            _localization.Object,
            dataStorageState: null,
            ledgerStore: repo);

        // External write adds a ticker not in any watchlist profile
        var d1 = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var externalTx = new Transaction(d1, TransactionType.Long, "NVDA", 5m, 120m, 0m,
            price: new Money(120m, CurrencyCode.USD), commission: new Money(0m, CurrencyCode.USD));
        await ((IPortfolioLedgerStore)repo).UpdateHistoryAsync(_ => new[] { externalTx }, 0m);

        _messenger.Send(new PortfolioChangedExternallyMessage());

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && (vm.Transactions.Count == 0 || selectedMessages.Count == 0))
        {
            await Task.Delay(25);
        }

        Assert.Single(vm.Transactions);
        Assert.Equal("NVDA", vm.Transactions[0].Ticker);
        Assert.Single(vm.Positions);
        Assert.Equal("NVDA", vm.Positions[0].Symbol);
        Assert.NotEmpty(selectedMessages);
        Assert.Equal("NVDA", selectedMessages[^1].Portfolio.Positions["NVDA"].Ticker);
    }
}
