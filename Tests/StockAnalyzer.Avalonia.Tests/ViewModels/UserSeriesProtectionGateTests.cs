using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// T4 gates in the application: G2 (single-ticker sync service), G3 (the Tickers tab sync lists and the per-item re-check before the trim of the latest
/// bars), G4 (delete-from-date in the notes dialog), G5 (delete from the master list), G7 (the Add Ticker dialog) and G9 (the Add Ticker auto sync cannot
/// reach a reserved symbol). A market symbol keeps its behaviour in every gate.
/// </summary>
[Collection("MessengerSharedState")]
public sealed class UserSeriesProtectionGateTests
{
    private const string UserSymbol = "USR-NIKKEI";
    private const string MarketSymbol = "AAPL";

    private static IUserSeriesGuard Guard(params string[] registrySymbols)
    {
        var registry = new Mock<IUserSeriesRegistryReader>();
        registry.Setup(r => r.GetSymbolsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(registrySymbols);
        return new UserSeriesGuard(registry.Object);
    }

    // ---- G2: TickerSyncService --------------------------------------------------------------------------------

    [Theory]
    [InlineData("USR-NIKKEI")]
    [InlineData("usr.nikkei")]
    [InlineData("LEGACYIDX")] // listed in the registry without the prefix
    public async Task TickerSyncService_RefusesAUserSeries_BeforeTheProgressWindowAndBeforeAnyTrim(string symbol)
    {
        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.ShowAlertAsync(It.IsAny<string>(), It.IsAny<string>())).Returns(Task.CompletedTask);
        var provider = new Mock<IMarketDataProvider>();
        var python = new Mock<IPythonService>();
        var service = new TickerSyncService(python.Object, dialog.Object, new SynchronousDispatcherService(), provider.Object, userSeriesGuard: Guard("LEGACYIDX"));

        await service.SyncSingleTickerAsync(symbol);

        dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.Is<string>(m => m.Contains(symbol))), Times.Once);
        dialog.Verify(d => d.CreateMultiSyncProgressSession(), Times.Never);
        provider.Verify(p => p.DeleteLatestTickerDataAsync(It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        python.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TickerSyncService_AMarketSymbol_StillOpensTheProgressSession()
    {
        var dialog = new Mock<IDialogService>();
        var service = new TickerSyncService(new Mock<IPythonService>().Object, dialog.Object, new SynchronousDispatcherService(), userSeriesGuard: Guard());

        // The loose mock returns no session, so the flow stops right after it asked for one; that request is what is pinned here.
        try { await service.SyncSingleTickerAsync(MarketSymbol); } catch (NullReferenceException) { }

        dialog.Verify(d => d.CreateMultiSyncProgressSession(), Times.Once);
        dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    // ---- the Tickers tab view model ---------------------------------------------------------------------------

    private sealed class ListHarness
    {
        public TickerListViewModel Vm = null!;
        public StubSyncSession Session = null!;
        public Mock<IMarketDataProvider> Provider = new();
        public Mock<IPythonService> Python = new();
        public Mock<IDialogService> Dialog = new();
        public Mock<IWatchlistManager> Watchlist = new();
        public List<string> PipelineSymbols = new();
    }

    private static ListHarness CreateList(IUserSeriesGuard? guard)
    {
        var h = new ListHarness();
        h.Watchlist.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        h.Dialog.Setup(d => d.GetMainWindowOwner()).Returns((object?)null);
        h.Dialog.Setup(d => d.CreateMultiSyncProgressSession()).Returns(() => h.Session);
        h.Dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);
        h.Python
            .Setup(p => p.RunUpdatePipelineAsync(It.IsAny<string?>(), It.IsAny<SyncSessionConfig>(), It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .Callback((string? symbol, SyncSessionConfig _, IProgress<int>? _, CancellationToken _) => h.PipelineSymbols.Add(symbol!))
            .Returns(Task.CompletedTask);
        h.Provider.Setup(p => p.DeleteLatestTickerDataAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(0);

        h.Vm = new TickerListViewModel(
            marketDataProvider: h.Provider.Object,
            pythonService: h.Python.Object,
            messenger: new WeakReferenceMessenger(),
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: h.Watchlist.Object,
            portfolioManager: null!,
            dialogService: h.Dialog.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance,
            userSeriesGuard: guard);
        h.Vm.IsAutoSyncEnabled = false; // the test starts the items itself
        h.Session = new StubSyncSession(() => new MultiSyncProgressViewModel(h.Vm));
        return h;
    }

    private static WatchlistItemViewModel Checked(string symbol) =>
        new(symbol, symbol, "", "", 0, 0, 0, 0, 0, 0) { IsChecked = true };

    private static async Task RunEveryItemAsync(ListHarness h)
    {
        foreach (var item in h.Session.ViewModel.Items.ToList())
        {
            await item.RetryCommand.ExecuteAsync(null);
        }
    }

    [Fact]
    public async Task SyncSelected_DropsTheUserSeriesFromTheSessionAndSyncsTheRest()
    {
        var h = CreateList(Guard("LEGACYIDX"));
        try
        {
            h.Vm.DisplayItems.Add(Checked(MarketSymbol));
            h.Vm.DisplayItems.Add(Checked(UserSymbol));
            h.Vm.DisplayItems.Add(Checked("LEGACYIDX"));

            await h.Vm.SyncSelectedTickersCommand.ExecuteAsync(null);
            await RunEveryItemAsync(h);

            Assert.Equal(new[] { MarketSymbol }, h.Session.ViewModel.Items.Select(i => i.Symbol).ToArray());
            Assert.Equal(new[] { MarketSymbol }, h.PipelineSymbols);
            Assert.False(string.IsNullOrEmpty(h.Vm.StatusMessage));
        }
        finally
        {
            h.Vm.Dispose();
        }
    }

    [Fact]
    public async Task SyncSelected_WithOnlyUserSeries_OpensNoSessionAndStartsNothing()
    {
        var h = CreateList(Guard());
        try
        {
            h.Vm.DisplayItems.Add(Checked(UserSymbol));

            await h.Vm.SyncSelectedTickersCommand.ExecuteAsync(null);

            h.Dialog.Verify(d => d.CreateMultiSyncProgressSession(), Times.Never);
            Assert.Empty(h.PipelineSymbols);
            h.Provider.Verify(p => p.DeleteLatestTickerDataAsync(It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        }
        finally
        {
            h.Vm.Dispose();
        }
    }

    [Fact]
    public async Task SyncSelected_WithoutAGuard_SyncsEverySymbolAsBefore()
    {
        var h = CreateList(null);
        try
        {
            h.Vm.DisplayItems.Add(Checked(MarketSymbol));
            h.Vm.DisplayItems.Add(Checked(UserSymbol));

            await h.Vm.SyncSelectedTickersCommand.ExecuteAsync(null);
            await RunEveryItemAsync(h);

            Assert.Equal(2, h.Session.ViewModel.Items.Count);
            Assert.Equal(new[] { MarketSymbol, UserSymbol }, h.PipelineSymbols.OrderBy(s => s, StringComparer.Ordinal).ToArray());
        }
        finally
        {
            h.Vm.Dispose();
        }
    }

    [Fact]
    public async Task ASymbolThatBecomesAUserSeriesAfterTheSessionWasBuilt_IsNeitherTrimmedNorSynced()
    {
        // The registry changes between "the session list was built" and "the item runs" (an import finished in between): the per-item re-check stops it.
        var guard = new Mock<IUserSeriesGuard>();
        guard.SetupSequence(g => g.IsUserSeriesAsync(MarketSymbol, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false)
            .ReturnsAsync(true);
        var h = CreateList(guard.Object);
        try
        {
            h.Vm.DisplayItems.Add(Checked(MarketSymbol));

            await h.Vm.SyncSelectedTickersCommand.ExecuteAsync(null);
            h.Session.ViewModel.DeleteLatestBarsCount = 3;
            await RunEveryItemAsync(h);

            h.Provider.Verify(p => p.DeleteLatestTickerDataAsync(It.IsAny<string>(), It.IsAny<int>()), Times.Never);
            Assert.Empty(h.PipelineSymbols);
            Assert.Equal(SyncStatus.Error, Assert.Single(h.Session.ViewModel.Items).Status);
        }
        finally
        {
            h.Vm.Dispose();
        }
    }

    [Fact]
    public async Task DeleteFromMasterList_LeavesTheUserSeriesAlone()
    {
        var h = CreateList(Guard());
        try
        {
            h.Vm.DisplayItems.Add(Checked(MarketSymbol));
            h.Vm.DisplayItems.Add(Checked(UserSymbol));

            await h.Vm.DeleteFromMasterListCommand.ExecuteAsync(null);

            h.Provider.Verify(p => p.RemoveTickersAsync(It.Is<IEnumerable<string>>(s => s.SequenceEqual(new[] { MarketSymbol }))), Times.Once);
            h.Watchlist.Verify(w => w.RemoveTickersFromAllProfiles(It.Is<IEnumerable<string>>(s => s.SequenceEqual(new[] { MarketSymbol }))), Times.Once);
        }
        finally
        {
            h.Vm.Dispose();
        }
    }

    [Fact]
    public async Task DeleteFromMasterList_WithOnlyUserSeries_AsksNothingAndRemovesNothing()
    {
        var h = CreateList(Guard());
        try
        {
            h.Vm.DisplayItems.Add(Checked(UserSymbol));

            await h.Vm.DeleteFromMasterListCommand.ExecuteAsync(null);

            h.Dialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            h.Provider.Verify(p => p.RemoveTickersAsync(It.IsAny<IEnumerable<string>>()), Times.Never);
            h.Watchlist.Verify(w => w.RemoveTickersFromAllProfiles(It.IsAny<IEnumerable<string>>()), Times.Never);
        }
        finally
        {
            h.Vm.Dispose();
        }
    }

    // ---- G9: Add Ticker -> auto sync ----------------------------------------------------------------------------

    [Fact]
    public async Task AddTickerToMaster_ARegularSymbol_StillStartsTheAutoSync()
    {
        var h = CreateList(Guard());
        try
        {
            h.Dialog.Setup(d => d.ShowAddTickerDialogAsync(It.IsAny<Guid>()))
                .ReturnsAsync(new AddTickerResult(MarketSymbol, false, Array.Empty<Guid>(), null));
            h.Provider.Setup(p => p.GetMetadataAsync(It.IsAny<string>())).Returns(ValueTask.FromResult(new TickerMetadata(MarketSymbol, MarketSymbol, "US", "Technology", "Software", "USD")));
            h.Provider.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(new List<string> { MarketSymbol });

            await h.Vm.AddTickerToMasterCommand.ExecuteAsync(null);

            Assert.Equal(MarketSymbol, Assert.Single(h.Session.ViewModel.Items).Symbol);
        }
        finally
        {
            h.Vm.Dispose();
        }
    }

    // ---- G4: delete from a date in the notes dialog -----------------------------------------------------------

    private static EditTickerNotesDialogViewModel NewNotes(string ticker, Mock<IMarketDataProvider> provider, Mock<IDialogService> dialog, IUserSeriesGuard guard)
    {
        provider.Setup(p => p.GetTickersDataAsync(It.IsAny<string>(), It.IsAny<TimeFrame>())).ReturnsAsync(new List<CandleData>());
        return new EditTickerNotesDialogViewModel(ticker, marketDataProvider: provider.Object, dialogService: dialog.Object, userSeriesGuard: guard);
    }

    [Fact]
    public async Task NotesDialog_DeleteFromDate_IsRefusedForAUserSeries_WithTheReasonAndWithoutAConfirmation()
    {
        var provider = new Mock<IMarketDataProvider>();
        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.ShowAlertAsync(It.IsAny<string>(), It.IsAny<string>())).Returns(Task.CompletedTask);
        var vm = NewNotes(UserSymbol, provider, dialog, Guard());
        try
        {
            vm.HistoryRows.Add(new CandleData(new DateTime(2024, 1, 2), 10m, 11m, 9m, 10.5m, 1000));
            vm.SelectedHistoryRow = vm.HistoryRows[0];

            await vm.DeleteHistoryFromSelectedCommand.ExecuteAsync(null);

            dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.Is<string>(m => m.Contains(UserSymbol))), Times.Once);
            dialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            provider.Verify(p => p.DeleteTickerDataFromDateAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task NotesDialog_DeleteFromDate_ForAMarketSymbol_StillAsksAndDeletes()
    {
        var provider = new Mock<IMarketDataProvider>();
        provider.Setup(p => p.DeleteTickerDataFromDateAsync(It.IsAny<string>(), It.IsAny<DateTime>())).ReturnsAsync(1);
        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);
        var vm = NewNotes(MarketSymbol, provider, dialog, Guard());
        try
        {
            vm.HistoryRows.Add(new CandleData(new DateTime(2024, 1, 2), 10m, 11m, 9m, 10.5m, 1000));
            vm.SelectedHistoryRow = vm.HistoryRows[0];

            await vm.DeleteHistoryFromSelectedCommand.ExecuteAsync(null);

            provider.Verify(p => p.DeleteTickerDataFromDateAsync(MarketSymbol, new DateTime(2024, 1, 2)), Times.Once);
        }
        finally
        {
            vm.Dispose();
        }
    }
}

/// <summary>G7 in the Add Ticker dialog: a symbol with the reserved prefix is never offered as a new vendor ticker.</summary>
public sealed class AddTickerViewModelReservedSymbolTests
{
    [Theory]
    [InlineData("USR-NIKKEI")]
    [InlineData("usr-nikkei")]
    [InlineData("usr.nikkei")]
    [InlineData("  USR-A ")]
    public async Task TypingAReservedSymbol_IsInvalid_AndCannotBeAdded(string typed)
    {
        using var viewModel = Dialogs.AddTickerViewModelVendorSuffixedSymbolTests.Create();

        viewModel.SearchText = typed;
        var state = await Dialogs.AddTickerViewModelVendorSuffixedSymbolTests.SettledStateAsync(viewModel);

        Assert.Equal(ValidationState.Invalid, state);
        Assert.False(viewModel.AddCommand.CanExecute(null));
    }

    [Fact]
    public async Task ASymbolThatOnlyLooksLikeThePrefix_IsAnOrdinaryNewTicker()
    {
        using var viewModel = Dialogs.AddTickerViewModelVendorSuffixedSymbolTests.Create();

        viewModel.SearchText = "USRX";
        var state = await Dialogs.AddTickerViewModelVendorSuffixedSymbolTests.SettledStateAsync(viewModel);

        Assert.Equal(ValidationState.NewTicker, state);
        Assert.True(viewModel.AddCommand.CanExecute(null));
    }
}
