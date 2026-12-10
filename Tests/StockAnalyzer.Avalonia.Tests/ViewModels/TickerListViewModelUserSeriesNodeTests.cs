using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;
using static StockAnalyzer.TestSupport.TestDataStorageState;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// T6: the imported user series are a fourth top-level node of the Tickers tree (index 3, below Portfolios and not inside it), their rows come from the
/// registry and never from the master list, the Ticker/Tag filter finds them, the import command opens the dialog and shows its outcome, and the two entry
/// points of the dialog (Tools menu, six context menus of the tree) sit directly below "Add Ticker".
/// </summary>
[Collection("MessengerSharedState")]
public sealed class TickerListViewModelUserSeriesNodeTests
{
    private const string MarketSymbol = "AAPL";

    private sealed class Harness
    {
        public TickerListViewModel Vm = null!;
        public WeakReferenceMessenger Messenger = new();
        public Mock<IDialogService> Dialog = new();
        public Mock<IMarketDataProvider> Provider = new();
        public Mock<IWatchlistManager> Watchlist = new();
        public List<string> Registry = new();
        public bool RegistryUnreadable;
        public List<string> Refreshed = new();
        public Mock<IUserSeriesImportService>? DeleteService;
    }

    private static Harness Create(IEnumerable<string>? registry = null, bool withRegistryReader = true, bool registryUnreadable = false, StockAnalyzer.Core.Common.IDataStorageState? storage = null,
        IUserSeriesImportService? importService = null)
    {
        var h = new Harness { Registry = (registry ?? Array.Empty<string>()).ToList(), RegistryUnreadable = registryUnreadable };
        h.Watchlist.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());
        h.Provider.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(new List<string> { MarketSymbol });
        h.Provider.Setup(p => p.GetMetadataAsync(It.IsAny<string>()))
            .Returns((string s) => ValueTask.FromResult(new TickerMetadata(s, s, "US", "Index", "Index", "USD")));
        h.Dialog.Setup(d => d.GetMainWindowOwner()).Returns((object?)null);
        h.Dialog.Setup(d => d.ShowAlertAsync(It.IsAny<string>(), It.IsAny<string>())).Returns(Task.CompletedTask);

        var registryReader = new Mock<IUserSeriesRegistryReader>();
        registryReader.Setup(r => r.GetSymbolsAsync(It.IsAny<CancellationToken>())).Returns(() =>
            h.RegistryUnreadable ? Task.FromException<IReadOnlyList<string>>(new UserSeriesRegistryUnreadableException("unreadable")) : Task.FromResult<IReadOnlyList<string>>(h.Registry.ToArray()));

        h.Messenger.Register<TickerDataRefreshedMessage>(h, (_, m) => h.Refreshed.Add(m.Value));
        h.Vm = new TickerListViewModel(
            marketDataProvider: h.Provider.Object,
            pythonService: new Mock<IPythonService>().Object,
            messenger: h.Messenger,
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: h.Watchlist.Object,
            portfolioManager: null!,
            dialogService: h.Dialog.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance,
            dataStorageState: storage,
            userSeriesRegistry: withRegistryReader ? registryReader.Object : null,
            userSeriesImport: importService);
        return h;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(condition(), "the condition was not reached in time");
    }

    private static async Task<Harness> ReadyAsync(params string[] registry)
    {
        var h = Create(registry);
        await WaitUntilAsync(() => h.Vm.UserSeriesSymbols.Count == registry.Length && h.Vm.AllTickerSymbols.Count == 1);
        return h;
    }

    // ---- the node ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheUserSeriesRoot_IsTheFourthTopLevelNode_BelowPortfoliosAndNotInsideIt()
    {
        var h = await ReadyAsync("USR-A");
        try
        {
            var ids = h.Vm.Groups.Select(g => g.Id).ToArray();

            Assert.Equal(new[] { TickerGroupIds.AllTickers, TickerGroupIds.Watchlists, TickerGroupIds.Portfolios, TickerGroupIds.UserSeries }, ids);
            Assert.IsType<UserSeriesNode>(h.Vm.Groups[3]);
            var portfolios = h.Vm.Groups[2];
            Assert.DoesNotContain(portfolios.Children!, c => c.Id == TickerGroupIds.UserSeries);
            Assert.Equal(TickerGroupIds.UserSeriesName, h.Vm.Groups[3].DisplayName); // the English name of the locale key
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task CustomCategories_StayAfterTheUserSeriesRoot()
    {
        var h = await ReadyAsync("USR-A");
        try
        {
            h.Vm.ImportCustomTickerCategories(new[] { new TickerParentCategorySettings { Id = Guid.NewGuid(), Name = "Mine" } });

            Assert.IsType<UserSeriesNode>(h.Vm.Groups[3]);
            Assert.IsType<CustomCategoryNode>(h.Vm.Groups[4]);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public void WithoutTheRegistry_TheTreeKeepsItsThreeRoots()
    {
        var h = Create(withRegistryReader: false);
        try
        {
            Assert.Equal(3, h.Vm.Groups.Count);
            Assert.DoesNotContain(h.Vm.Groups, g => g is UserSeriesNode);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task AnUnreadableRegistry_ShowsAnEmptyRoot_AndDoesNotThrow()
    {
        var h = Create(registryUnreadable: true);
        try
        {
            await WaitUntilAsync(() => h.Vm.AllTickerSymbols.Count == 1);

            Assert.Contains(h.Vm.Groups, g => g is UserSeriesNode);
            Assert.Empty(h.Vm.UserSeriesSymbols);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task TheRootIsSelectable_ItsRowsAreTheRegisteredSeriesSorted_AndTheMasterListIsUntouched()
    {
        var h = await ReadyAsync("USR-B", "USR-A");
        try
        {
            h.Vm.SelectedNode = h.Vm.Groups.OfType<UserSeriesNode>().Single();

            Assert.Equal(new[] { "USR-A", "USR-B" }, h.Vm.DisplayItems.Select(i => i.Symbol).ToArray());
            Assert.Equal(new[] { "USR-A", "USR-B" }, h.Vm.GetTickersForNode(h.Vm.SelectedNode).ToArray());

            h.Vm.SelectedNode = h.Vm.Groups.OfType<AllTickersNode>().Single();
            Assert.Equal(new[] { MarketSymbol }, h.Vm.DisplayItems.Select(i => i.Symbol).ToArray()); // All Tickers does not list them
            Assert.DoesNotContain("USR-A", h.Vm.AllTickerSymbols);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task TheTickerTagFilter_FindsUserSeriesBySymbol_InsideTheirRoot()
    {
        var h = await ReadyAsync("USR-NIKKEI", "USR-OTHER");
        try
        {
            h.Vm.SelectedNode = h.Vm.Groups.OfType<UserSeriesNode>().Single();

            h.Vm.ApplyTickerTagFilter("nik");

            Assert.Equal(new[] { "USR-NIKKEI" }, h.Vm.DisplayItems.Select(i => i.Symbol).ToArray());

            h.Vm.ApplyTickerTagFilter(null);
            Assert.Equal(2, h.Vm.DisplayItems.Count);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task TheActiveTickerGroup_OfTheRoot_IsTheUserSeriesOnly()
    {
        var h = await ReadyAsync("USR-A", "USR-B");
        try
        {
            var published = new List<ActiveTickerGroupChangedMessage>();
            h.Messenger.Register<ActiveTickerGroupChangedMessage>(published, (r, m) => ((List<ActiveTickerGroupChangedMessage>)r).Add(m));

            h.Vm.SelectedNode = h.Vm.Groups.OfType<UserSeriesNode>().Single();

            var last = published.Last();
            Assert.Equal(h.Vm.SelectedNode!.DisplayName, last.GroupName);
            Assert.Equal(new[] { "USR-A", "USR-B" }, last.Tickers.OrderBy(t => t, StringComparer.Ordinal).ToArray());
        }
        finally { h.Vm.Dispose(); }
    }

    // ---- the import command -----------------------------------------------------------------------------------------

    private static UserSeriesImportDialogResult Imported(string symbol, UserSeriesImportStatus status = UserSeriesImportStatus.Succeeded) =>
        new(symbol, new UserSeriesImportResult { Status = status, Symbol = symbol, Merge = new UserSeriesMergePreview { CanApply = true, ResultCount = 7 } });

    [Fact]
    public async Task ACancelledDialog_ChangesNothing()
    {
        var h = await ReadyAsync("USR-A");
        h.Dialog.Setup(d => d.ShowUserTimeSeriesImportDialogAsync(It.IsAny<string?>())).ReturnsAsync((UserSeriesImportDialogResult?)null);
        try
        {
            await h.Vm.ImportUserSeriesCommand.ExecuteAsync(null);

            Assert.Empty(h.Refreshed);
            Assert.IsType<AllTickersNode>(h.Vm.SelectedNode);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task AStoredImport_ReadsTheRegistryAgain_SelectsTheNewSeries_AndRefreshesItsListeners()
    {
        var h = await ReadyAsync("USR-A");
        h.Dialog.Setup(d => d.ShowUserTimeSeriesImportDialogAsync(It.IsAny<string?>()))
            .Callback(() => h.Registry.Add("USR-NEW"))
            .ReturnsAsync(Imported("USR-NEW"));
        try
        {
            await h.Vm.ImportUserSeriesCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => h.Vm.SelectedTicker == "USR-NEW");

            Assert.Equal(new[] { "USR-A", "USR-NEW" }, h.Vm.UserSeriesSymbols.ToArray());
            Assert.IsType<UserSeriesNode>(h.Vm.SelectedNode);
            Assert.Equal("USR-NEW", h.Vm.SelectedItem?.Symbol);
            Assert.Contains("USR-NEW", h.Refreshed);
            Assert.Contains("USR-NEW", h.Vm.StatusMessage);
            h.Dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }
        finally { h.Vm.Dispose(); }
    }

    [Theory]
    [InlineData(UserSeriesImportStatus.SucceededMetadataFailed)]
    [InlineData(UserSeriesImportStatus.SucceededRegistryFailed)]
    public async Task APartialSuccess_IsShownInADialog_ButTheSeriesIsStillSelected(UserSeriesImportStatus status)
    {
        var h = await ReadyAsync("USR-A");
        h.Dialog.Setup(d => d.ShowUserTimeSeriesImportDialogAsync(It.IsAny<string?>())).ReturnsAsync(Imported("USR-A", status));
        try
        {
            await h.Vm.ImportUserSeriesCommand.ExecuteAsync(null);

            h.Dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.Is<string>(m => m.Contains("USR-A"))), Times.Once);
            await WaitUntilAsync(() => h.Vm.SelectedTicker == "USR-A");
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task WithAUserSeriesSelected_TheDialogStillStartsANewSeries()
    {
        var h = await ReadyAsync("USR-A", "USR-B");
        string? offered = "unset";
        h.Dialog.Setup(d => d.ShowUserTimeSeriesImportDialogAsync(It.IsAny<string?>()))
            .Callback((string? s) => offered = s)
            .ReturnsAsync((UserSeriesImportDialogResult?)null);
        try
        {
            h.Vm.SelectedNode = h.Vm.Groups.OfType<UserSeriesNode>().Single();
            h.Vm.SelectedItem = h.Vm.DisplayItems.Single(i => i.Symbol == "USR-B");

            await h.Vm.ImportUserSeriesCommand.ExecuteAsync(null);

            Assert.Null(offered);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public void InReadOnlyMode_TheImportCommandIsDisabled()
    {
        var h = Create(storage: ReadOnlyState());
        try
        {
            Assert.False(h.Vm.ImportUserSeriesCommand.CanExecute(null));
        }
        finally { h.Vm.Dispose(); }
    }

    // ---- delete (T7) ------------------------------------------------------------------------------------------------

    /// <summary>A delete service over the harness registry: a series listed in <paramref name="outcomes"/> gets that result, and a deleted one leaves the registry like the real service does.</summary>
    private static Mock<IUserSeriesImportService> DeleteService(Harness holder, Func<string, UserSeriesDeleteResult> outcomes)
    {
        var service = new Mock<IUserSeriesImportService>();
        service.Setup(s => s.DeleteSeriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns((string symbol, CancellationToken _) =>
        {
            UserSeriesDeleteResult result = outcomes(symbol);
            if (result.IsDeleted) holder.Registry.Remove(symbol);
            return Task.FromResult(result);
        });
        return service;
    }

    private static UserSeriesDeleteResult Deleted(string symbol) => new(symbol, UserSeriesDeleteStatus.Deleted, null, string.Empty, Array.Empty<string>());

    private static async Task<Harness> ReadyForDeleteAsync(Func<string, UserSeriesDeleteResult> outcomes, bool confirm, StockAnalyzer.Core.Common.IDataStorageState? storage = null, params string[] registry)
    {
        // The service needs the harness registry, and the harness needs the service: the harness is created first with a service that forwards to the real mock below.
        Mock<IUserSeriesImportService>? inner = null;
        var forward = new Mock<IUserSeriesImportService>();
        forward.Setup(s => s.DeleteSeriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns((string s, CancellationToken t) => inner!.Object.DeleteSeriesAsync(s, t));
        var h = Create(registry, storage: storage, importService: forward.Object);
        inner = DeleteService(h, outcomes);
        h.DeleteService = inner;
        h.Dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(confirm);
        await WaitUntilAsync(() => h.Vm.UserSeriesSymbols.Count == registry.Length && h.Vm.AllTickerSymbols.Count == 1);
        h.Vm.SelectedNode = h.Vm.Groups.OfType<UserSeriesNode>().Single();
        return h;
    }

    [Fact]
    public async Task RemoveSelected_OnTheUserSeriesNode_DeletesAfterConfirming_AndTakesTheSymbolsOutOfEveryList()
    {
        var h = await ReadyForDeleteAsync(Deleted, confirm: true, storage: null, "USR-A", "USR-B", "USR-C");
        try
        {
            foreach (var item in h.Vm.DisplayItems.Where(i => i.Symbol != "USR-C")) item.IsChecked = true;

            await h.Vm.BulkRemoveCommand.ExecuteAsync(null);

            h.Dialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.Is<string>(m => m.Contains("USR-A") && m.Contains("USR-B") && !m.Contains("USR-C") && m.Contains("2"))), Times.Once);
            h.DeleteService!.Verify(s => s.DeleteSeriesAsync("USR-A", It.IsAny<CancellationToken>()), Times.Once);
            h.DeleteService.Verify(s => s.DeleteSeriesAsync("USR-B", It.IsAny<CancellationToken>()), Times.Once);
            h.DeleteService.Verify(s => s.DeleteSeriesAsync("USR-C", It.IsAny<CancellationToken>()), Times.Never);
            h.Watchlist.Verify(w => w.RemoveTickersFromAllProfiles(It.Is<IEnumerable<string>>(symbols => symbols.OrderBy(x => x).SequenceEqual(new[] { "USR-A", "USR-B" }))), Times.Once);
            await WaitUntilAsync(() => h.Vm.UserSeriesSymbols.SequenceEqual(new[] { "USR-C" }));
            Assert.Equal(new[] { "USR-C" }, h.Vm.DisplayItems.Select(i => i.Symbol).ToArray());
            h.Provider.Verify(p => p.RemoveTickersAsync(It.IsAny<IEnumerable<string>>()), Times.Never); // never the master list
            h.Dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task RemoveSelected_UsesTheSelectedRow_WhenNothingIsChecked()
    {
        var h = await ReadyForDeleteAsync(Deleted, confirm: true, storage: null, "USR-A", "USR-B");
        try
        {
            h.Vm.SelectedItem = h.Vm.DisplayItems.Single(i => i.Symbol == "USR-B");

            await h.Vm.DeleteUserSeriesCommand.ExecuteAsync(null);

            h.DeleteService!.Verify(s => s.DeleteSeriesAsync("USR-B", It.IsAny<CancellationToken>()), Times.Once);
            h.DeleteService.Verify(s => s.DeleteSeriesAsync("USR-A", It.IsAny<CancellationToken>()), Times.Never);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task ADeclinedConfirmation_DeletesNothing()
    {
        var h = await ReadyForDeleteAsync(Deleted, confirm: false, storage: null, "USR-A");
        try
        {
            h.Vm.SelectedItem = h.Vm.DisplayItems.Single();

            await h.Vm.BulkRemoveCommand.ExecuteAsync(null);

            h.DeleteService!.Verify(s => s.DeleteSeriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            h.Watchlist.Verify(w => w.RemoveTickersFromAllProfiles(It.IsAny<IEnumerable<string>>()), Times.Never);
            Assert.Equal(new[] { "USR-A" }, h.Vm.UserSeriesSymbols.ToArray());
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task ASeriesThatCouldNotBeDeleted_StaysInTheLists_AndIsReported()
    {
        UserSeriesDeleteResult Outcome(string symbol) => symbol == "USR-BAD"
            ? new UserSeriesDeleteResult(symbol, UserSeriesDeleteStatus.Rejected, UserSeriesErrorCode.RegistryUnreadable, "disk full", Array.Empty<string>())
            : Deleted(symbol);
        var h = await ReadyForDeleteAsync(Outcome, confirm: true, storage: null, "USR-BAD", "USR-GOOD");
        try
        {
            foreach (var item in h.Vm.DisplayItems) item.IsChecked = true;

            await h.Vm.BulkRemoveCommand.ExecuteAsync(null);

            h.Watchlist.Verify(w => w.RemoveTickersFromAllProfiles(It.Is<IEnumerable<string>>(symbols => symbols.SequenceEqual(new[] { "USR-GOOD" }))), Times.Once);
            await WaitUntilAsync(() => h.Vm.UserSeriesSymbols.SequenceEqual(new[] { "USR-BAD" }));
            h.Dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.Is<string>(m => m.Contains("USR-BAD") && m.Contains("ERR_REGISTRY_UNREADABLE") && m.Contains("disk full"))), Times.Once);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task ADeletionWithLeftoverFiles_IsDeletedEverywhere_AndTheLeftoversAreNamed()
    {
        UserSeriesDeleteResult Outcome(string symbol) =>
            new(symbol, UserSeriesDeleteStatus.DeletedWithLeftovers, null, "left over", new[] { symbol + ".parquet" });
        var h = await ReadyForDeleteAsync(Outcome, confirm: true, storage: null, "USR-A");
        try
        {
            h.Vm.SelectedItem = h.Vm.DisplayItems.Single();

            await h.Vm.BulkRemoveCommand.ExecuteAsync(null);

            h.Watchlist.Verify(w => w.RemoveTickersFromAllProfiles(It.Is<IEnumerable<string>>(symbols => symbols.SequenceEqual(new[] { "USR-A" }))), Times.Once);
            await WaitUntilAsync(() => h.Vm.UserSeriesSymbols.Count == 0);
            h.Dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.Is<string>(m => m.Contains("USR-A.parquet"))), Times.Once);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task ADeletionThatThrows_IsReported_AndLeavesTheSeriesListed()
    {
        var h = await ReadyForDeleteAsync(_ => throw new InvalidOperationException("boom"), confirm: true, storage: null, "USR-A");
        try
        {
            h.Vm.SelectedItem = h.Vm.DisplayItems.Single();

            await h.Vm.BulkRemoveCommand.ExecuteAsync(null);

            h.Watchlist.Verify(w => w.RemoveTickersFromAllProfiles(It.IsAny<IEnumerable<string>>()), Times.Never);
            h.Dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.Is<string>(m => m.Contains("USR-A") && m.Contains("boom"))), Times.Once);
            Assert.Equal(new[] { "USR-A" }, h.Vm.UserSeriesSymbols.ToArray());
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task InReadOnlyMode_TheDeleteCommandIsDisabled_AndRemoveSelectedOnlyExplains()
    {
        var h = await ReadyForDeleteAsync(Deleted, confirm: true, storage: ReadOnlyState(), "USR-A");
        try
        {
            h.Vm.SelectedItem = h.Vm.DisplayItems.Single();

            Assert.False(h.Vm.DeleteUserSeriesCommand.CanExecute(null));
            await h.Vm.BulkRemoveCommand.ExecuteAsync(null);

            h.DeleteService!.Verify(s => s.DeleteSeriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            h.Dialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            h.Dialog.Verify(d => d.ShowAlertAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public async Task OutsideTheUserSeriesNode_RemoveSelectedKeepsItsMeaning_AndTheDeleteItemIsHidden()
    {
        var h = await ReadyForDeleteAsync(Deleted, confirm: true, storage: null, "USR-A");
        try
        {
            Assert.True(h.Vm.IsUserSeriesNodeSelected);
            Assert.False(h.Vm.IsPlainRemoveVisible);

            h.Vm.SelectedNode = h.Vm.Groups.OfType<AllTickersNode>().Single();
            Assert.False(h.Vm.IsUserSeriesNodeSelected);
            Assert.False(h.Vm.IsPlainRemoveVisible); // All Tickers has its own "delete from master list"

            h.Vm.SelectedNode = h.Vm.Groups[1]; // the Watchlists category
            Assert.True(h.Vm.IsPlainRemoveVisible);
            await h.Vm.DeleteUserSeriesCommand.ExecuteAsync(null); // not on the node: nothing happens
            h.DeleteService!.Verify(s => s.DeleteSeriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }
        finally { h.Vm.Dispose(); }
    }

    [Fact]
    public void TheGridMenu_HasTheDeleteItemOnlyForTheUserSeriesNode_AndTheKeysExistInBothLanguages()
    {
        var doc = Load("Views", "TickerListView.axaml");
        var delete = doc.Descendants().Single(e => e.Name.LocalName == "MenuItem" && (string?)e.Attribute(XName.Get("AutomationProperties.AutomationId")) == "TreeMenu_DeleteUserSeries");
        Assert.Contains("DeleteUserSeriesCommand", (string)delete.Attribute("Command")!);
        Assert.Contains("IsUserSeriesNodeSelected", (string)delete.Attribute("IsVisible")!);
        var plain = doc.Descendants().Single(e => e.Name.LocalName == "MenuItem" && ((string?)e.Attribute("Command"))?.Contains("BulkRemoveCommand") == true);
        Assert.Contains("IsPlainRemoveVisible", (string)plain.Attribute("IsVisible")!);

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StockAnalyzer.sln"))) directory = directory.Parent;
        foreach (string language in new[] { "en", "ja" })
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "StockAnalyzer.Avalonia", "Resources", "Locales", language + ".json")));
            foreach (string key in new[] { "UserSeriesDelete_Menu", "UserSeriesDelete_ConfirmTitle", "UserSeriesDelete_ConfirmMessage", "UserSeriesDelete_Done", "UserSeriesDelete_Leftovers", "UserSeriesDelete_Failed" })
            {
                Assert.True(document.RootElement.TryGetProperty(key, out _), language + ":" + key);
            }
        }
    }

    // ---- entry points (XAML structure) --------------------------------------------------------------------------------

    private static XDocument Load(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StockAnalyzer.sln"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return XDocument.Load(Path.Combine(new[] { directory!.FullName, "StockAnalyzer.Avalonia" }.Concat(parts).ToArray()));
    }

    private static string? Header(XElement item) => (string?)item.Attribute("Header");

    private const string AddTickerHeader = "{l:Localize TickerList_AddTicker}";
    private const string ImportHeader = "{l:Localize UserSeriesImport_Menu}";

    [Theory]
    [InlineData("node:CategoryNode")]
    [InlineData("node:AllTickersNode")]
    [InlineData("node:WatchlistNode")]
    [InlineData("node:PortfolioNode")]
    [InlineData("node:CustomCategoryNode")]
    [InlineData("node:TickerListFolderNode")]
    public void TheImportItem_SitsDirectlyBelowAddTicker_InEachOfTheSixTemplates(string dataType)
    {
        var template = Load("Views", "TickerListView.axaml").Descendants().Single(e => e.Name.LocalName == "TreeDataTemplate" && (string?)e.Attribute("DataType") == dataType);
        var items = template.Descendants().Where(e => e.Name.LocalName == "MenuItem" && e.Parent?.Name.LocalName == "ContextMenu").ToList();

        int add = items.FindIndex(i => Header(i) == AddTickerHeader);
        Assert.True(add >= 0, "the template has an Add Ticker item");
        Assert.Equal(ImportHeader, Header(items[add + 1]));
        Assert.Contains("ImportUserSeriesCommand", (string)items[add + 1].Attribute("Command")!);
        Assert.Equal(1, items.Count(i => Header(i) == ImportHeader));
    }

    private static XElement Template(XDocument doc, string dataType) =>
        doc.Descendants().Single(e => e.Name.LocalName == "TreeDataTemplate" && (string?)e.Attribute("DataType") == dataType);

    private static List<XElement> TopLevelMenuItems(XElement template) =>
        template.Descendants().Where(e => e.Name.LocalName == "MenuItem" && e.Parent?.Name.LocalName == "ContextMenu").ToList();

    [Fact]
    public void TheFilterTemplate_HasNoImportItem()
    {
        var doc = Load("Views", "TickerListView.axaml");
        var filter = Template(doc, "node:FilterNode");
        Assert.DoesNotContain(filter.Descendants(), e => e.Name.LocalName == "MenuItem" && Header(e) == ImportHeader);
    }

    [Fact]
    public void TheUserSeriesTemplate_IsBuiltLikeTheCategoryTemplate_TextOnly_AndHasTheFiveItemsInOrder()
    {
        var doc = Load("Views", "TickerListView.axaml");
        var user = Template(doc, "node:UserSeriesNode");
        var category = Template(doc, "node:CategoryNode");

        // The same frame as the category template: the border with the hit-test margin, and a plain text block; no icon.
        Assert.DoesNotContain(user.Descendants(), e => e.Name.LocalName == "PathIcon");
        Assert.DoesNotContain(user.Descendants(), e => e.Name.LocalName == "StackPanel");
        foreach (string attribute in new[] { "Background", "HorizontalAlignment", "Margin", "Padding" })
        {
            Assert.Equal((string?)category.Descendants().First(e => e.Name.LocalName == "Border").Attribute(attribute), (string?)user.Descendants().First(e => e.Name.LocalName == "Border").Attribute(attribute));
        }
        Assert.Equal("{Binding Children}", (string?)user.Attribute("ItemsSource"));
        Assert.Single(user.Descendants().Where(e => e.Name.LocalName == "TextBlock"));

        var items = TopLevelMenuItems(user);
        Assert.Equal(
            new[] { ImportHeader, "{l:Localize TickerList_AddFilter}", "{l:Localize TickerList_FilterTemplates}", "{l:Localize TickerList_CreateUserSeriesList}", "{l:Localize TickerList_ExportData}" },
            items.Select(Header).ToArray());
        Assert.Contains("ImportUserSeriesCommand", (string)items[0].Attribute("Command")!);
        Assert.Contains("AddFilterCommand", (string)items[1].Attribute("Command")!);
        Assert.Contains("OpenFilterTemplatePickerForNewFilterCommand", (string)items[2].Attribute("Command")!);
        Assert.Contains("AddUserSeriesListCommand", (string)items[3].Attribute("Command")!);
        Assert.Equal(2, items[4].Elements().Count(e => e.Name.LocalName == "MenuItem"));

        // A user series is never synced and is not added by ticker code.
        Assert.DoesNotContain(user.Descendants(), e => e.Name.LocalName == "MenuItem" && (Header(e) == AddTickerHeader || Header(e) == "{l:Localize TickerList_SyncAll}"));
    }

    [Fact]
    public void TheUserSeriesListTemplate_OffersFilterRenameExportAndDelete_AndNoImportOrSync()
    {
        var doc = Load("Views", "TickerListView.axaml");
        var list = Template(doc, "node:UserSeriesListNode");

        Assert.DoesNotContain(list.Descendants(), e => e.Name.LocalName == "PathIcon");
        var items = TopLevelMenuItems(list);
        Assert.Equal(
            new[] { "{l:Localize TickerList_AddFilter}", "{l:Localize TickerList_FilterTemplates}", "{l:Localize TickerList_Rename}", "{l:Localize TickerList_ExportData}", "{l:Localize TickerList_Delete}" },
            items.Select(Header).ToArray());
        Assert.Contains("RenameNodeCommand", (string)items[2].Attribute("Command")!);
        Assert.Contains("DeleteNodeCommand", (string)items[4].Attribute("Command")!);
        Assert.DoesNotContain(list.Descendants(), e => e.Name.LocalName == "MenuItem" && (Header(e) == AddTickerHeader || Header(e) == ImportHeader || Header(e) == "{l:Localize TickerList_SyncAll}"));
    }

    [Fact]
    public void TheGridMenu_HasTheAddToUserSeriesListItem_BoundToTheListsAndShownOnlyOnUserSeriesRows()
    {
        var doc = Load("Views", "TickerListView.axaml");
        var item = doc.Descendants().Single(e => e.Name.LocalName == "MenuItem" && Header(e) == "{l:Localize TickerList_AddToUserSeriesList}");

        Assert.Equal("{Binding UserSeriesLists}", (string?)item.Attribute("ItemsSource"));
        Assert.Contains("IsUserSeriesGridMenuVisible", (string)item.Attribute("IsVisible")!);
        Assert.Contains(item.Descendants(), e => e.Name.LocalName == "Setter" && ((string?)e.Attribute("Value"))?.Contains("AddToUserSeriesListCommand") == true);
    }

    [Fact]
    public void TheNewKeys_ExistInBothLanguages_WithTheSameSet()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StockAnalyzer.sln"))) directory = directory.Parent;
        foreach (string language in new[] { "en", "ja" })
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "StockAnalyzer.Avalonia", "Resources", "Locales", language + ".json")));
            foreach (string key in new[]
                     {
                         "TickerList_CreateUserSeriesList", "TickerList_CreateUserSeriesList_Title", "TickerList_CreateUserSeriesList_DefaultName", "TickerList_AddToUserSeriesList",
                         "TickerList_TypeName_UserSeriesList", "TickerList_UserSeriesListRejected"
                     })
            {
                Assert.True(document.RootElement.TryGetProperty(key, out var value), language + ":" + key);
                Assert.False(string.IsNullOrWhiteSpace(value.GetString()), language + ":" + key);
            }
        }
    }

    [Fact]
    public void TheUserSeriesIconGeometry_IsGone()
    {
        Assert.Null(typeof(TickerGroupIconGeometries).GetField("UserSeries"));
    }

    [Fact]
    public void TheToolsMenuItem_SitsDirectlyBelowAddTicker()
    {
        var menu = Load("Views", "MainWindow.axaml").Descendants()
            .Single(e => e.Name.LocalName == "MenuItem" && (string?)e.Attribute(XName.Get("AutomationProperties.AutomationId")) == "Menu_AddTicker");
        Assert.Equal(AddTickerHeader, Header(menu));
        var next = (XElement?)menu.NextNode;

        Assert.NotNull(next);
        Assert.Equal(ImportHeader, Header(next!));
        Assert.Contains("ImportUserSeriesCommand", (string)next!.Attribute("Command")!);
    }

    [Fact]
    public void TheMenuAndNodeKeys_ExistInBothLanguages()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StockAnalyzer.sln"))) directory = directory.Parent;
        foreach (string language in new[] { "en", "ja" })
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "StockAnalyzer.Avalonia", "Resources", "Locales", language + ".json")));
            Assert.True(document.RootElement.TryGetProperty("UserSeriesImport_Menu", out _), language);
            Assert.True(document.RootElement.TryGetProperty("TickerList_Category_UserSeries", out _), language);
        }
    }

    [Theory]
    [InlineData("en", "UserSeriesImport_Title", "Import Time Series")]
    [InlineData("en", "UserSeriesImport_Menu", "Import Time Series")]
    [InlineData("en", "UserSeriesDelete_Menu", "Delete Time Series")]
    public void TheImportAndDeleteMenuTexts_AreUnifiedAndHaveNoTrailingEllipsis(string language, string key, string expected)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StockAnalyzer.sln"))) directory = directory.Parent;
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "StockAnalyzer.Avalonia", "Resources", "Locales", language + ".json")));
        string? value = document.RootElement.GetProperty(key).GetString();

        Assert.Equal(expected, value);
        Assert.DoesNotContain("...", value);
    }

    [Theory]
    [InlineData("UserSeriesImport_Title")]
    [InlineData("UserSeriesImport_Menu")]
    [InlineData("UserSeriesDelete_Menu")]
    public void TheJapaneseMenuTexts_HaveNoTrailingEllipsis(string key)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StockAnalyzer.sln"))) directory = directory.Parent;
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "StockAnalyzer.Avalonia", "Resources", "Locales", "ja.json")));
        string? value = document.RootElement.GetProperty(key).GetString();

        Assert.False(string.IsNullOrWhiteSpace(value));
        Assert.DoesNotContain("...", value);
        Assert.DoesNotContain("…", value);
    }
}
