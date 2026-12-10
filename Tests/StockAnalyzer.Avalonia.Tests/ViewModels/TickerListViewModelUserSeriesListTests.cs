using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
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
/// Rework T7: the user-series node is a parent. Its children are the user time series lists (a third kind of watchlist profile, shown as
/// <see cref="UserSeriesListNode"/>, never as a watchlist) and the filters added to it or to a list. The lists are created, renamed, deleted, filled and emptied
/// like the other lists, they hold user series only, and deleting a series takes it out of every list. The real <see cref="WatchlistManager"/> is used, so the
/// list profiles take the same path as in the application.
/// </summary>
[Collection("LocalizationSharedState")]
public sealed class TickerListViewModelUserSeriesListTests
{
    private const string MarketSymbol = "AAPL";

    private sealed class Harness : IDisposable
    {
        public TickerListViewModel Vm = null!;
        public WatchlistManager Lists = new();
        public Mock<IDialogService> Dialog = new();
        public Mock<IToastNotificationService> Toast = new();
        public Mock<IUserSeriesImportService> Import = new();
        public List<string> Registry = new();
        public List<TickerListViewModel> Others = new();

        public void Dispose()
        {
            Vm.Dispose();
            foreach (var other in Others) other.Dispose();
        }
    }

    private static TickerListViewModel NewViewModel(Harness h, StockAnalyzer.Core.Common.IDataStorageState? storage = null)
    {
        var registryReader = new Mock<IUserSeriesRegistryReader>();
        registryReader.Setup(r => r.GetSymbolsAsync(It.IsAny<CancellationToken>())).Returns(() => Task.FromResult<IReadOnlyList<string>>(h.Registry.ToArray()));
        var market = new Mock<IMarketDataProvider>();
        market.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(new List<string> { MarketSymbol });
        market.Setup(p => p.GetMetadataAsync(It.IsAny<string>()))
            .Returns((string s) => ValueTask.FromResult(new TickerMetadata(s, s, "US", "Index", "Index", "USD")));

        var vm = new TickerListViewModel(
            marketDataProvider: market.Object,
            pythonService: new Mock<IPythonService>().Object,
            messenger: new WeakReferenceMessenger(),
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: h.Lists,
            portfolioManager: null!,
            dialogService: h.Dialog.Object,
            tickerImportService: new TickerImportService(NullLogger<TickerImportService>.Instance),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance,
            toastService: h.Toast.Object,
            dataStorageState: storage,
            userSeriesRegistry: registryReader.Object,
            userSeriesImport: h.Import.Object,
            userSeriesGuard: new UserSeriesGuard(registryReader.Object));
        vm.IsAutoSyncEnabled = false;
        return vm;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(condition(), "the condition was not reached in time");
    }

    private static async Task<Harness> ReadyAsync(StockAnalyzer.Core.Common.IDataStorageState? storage = null, params string[] registry)
    {
        LocalizationManager.Instance.Initialize("en");
        var h = new Harness { Registry = registry.ToList() };
        h.Dialog.Setup(d => d.GetMainWindowOwner()).Returns((object?)null);
        h.Dialog.Setup(d => d.ShowAlertAsync(It.IsAny<string>(), It.IsAny<string>())).Returns(Task.CompletedTask);
        h.Vm = NewViewModel(h, storage);
        await WaitUntilAsync(() => h.Vm.UserSeriesSymbols.Count == registry.Length && h.Vm.AllTickerSymbols.Count == 1);
        return h;
    }

    private static UserSeriesNode ParentNode(TickerListViewModel vm) => vm.Groups.OfType<UserSeriesNode>().Single();

    private static IEnumerable<string> ListNames(TickerListViewModel vm) => ParentNode(vm).Children!.OfType<UserSeriesListNode>().Select(n => n.DisplayName);

    private static UserSeriesListNode ListNode(TickerListViewModel vm, Guid id) => ParentNode(vm).Children!.OfType<UserSeriesListNode>().Single(n => n.Id == id);

    private static string[] Rows(TickerListViewModel vm) => vm.DisplayItems.Select(i => i.Symbol).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();

    // ---- the tree ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheLists_AreChildrenOfTheUserSeriesNode_SortedIgnoringCase_AndNeverWatchlistsOrPortfolios()
    {
        using var h = await ReadyAsync(null, "USR-A");

        h.Lists.CreateUserSeriesList("beta", IndicatorColor.Gray);
        h.Lists.CreateUserSeriesList("Alpha", IndicatorColor.Gray);
        h.Lists.CreateProfile("Plain", IndicatorColor.Gray);

        Assert.Equal(new[] { "Alpha", "beta" }, ListNames(h.Vm));
        Assert.Equal(new[] { "Plain" }, h.Vm.Groups.Single(g => g.Id == TickerListViewModel.WatchlistsCategoryId).Children!.Select(c => c.DisplayName));
        Assert.Empty(h.Vm.Groups.Single(g => g.Id == TickerListViewModel.PortfoliosCategoryId).Children!);
        Assert.All(ParentNode(h.Vm).Children!, child => Assert.IsNotType<WatchlistNode>(child));
        Assert.All(ParentNode(h.Vm).Children!, child => Assert.IsType<UserSeriesListNode>(child));
    }

    [Fact]
    public async Task TheListsProperty_ReadsTheListProfilesOnly_AndFollowsChanges()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var seen = new List<string?>();
        h.Vm.PropertyChanged += (_, e) => seen.Add(e.PropertyName);
        h.Lists.CreateProfile("Plain", IndicatorColor.Gray);

        h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);

        Assert.Equal(new[] { "Mine" }, h.Vm.UserSeriesLists.Select(p => p.Name));
        Assert.Contains(nameof(TickerListViewModel.UserSeriesLists), seen);
        Assert.DoesNotContain(h.Vm.OtherWatchlists, p => p.IsUserSeriesList);
        Assert.DoesNotContain(h.Vm.AllPortfolios, p => p.IsUserSeriesList);
    }

    [Fact]
    public async Task ASelectedList_IsNotAWatchlist_AndTheGridMenuFlagsFollowTheSelection()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);

        h.Vm.SelectedNode = ListNode(h.Vm, list.Id);

        Assert.Null(h.Vm.SelectedWatchlist);
        Assert.True(h.Vm.IsUserSeriesGridMenuVisible);
        Assert.True(h.Vm.IsPlainRemoveVisible);
        Assert.False(h.Vm.IsUserSeriesNodeSelected);

        h.Vm.SelectedNode = ParentNode(h.Vm);
        Assert.True(h.Vm.IsUserSeriesGridMenuVisible);
        Assert.False(h.Vm.IsPlainRemoveVisible);

        h.Vm.SelectedNode = h.Vm.Groups.OfType<AllTickersNode>().Single();
        Assert.False(h.Vm.IsUserSeriesGridMenuVisible);
    }

    [Fact]
    public async Task WithoutTheRegistry_ThereIsNoParentAndSoNoListNode()
    {
        LocalizationManager.Instance.Initialize("en");
        var h = new Harness();
        h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: new Mock<IPythonService>().Object,
            messenger: new WeakReferenceMessenger(),
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: h.Lists,
            portfolioManager: null!,
            dialogService: h.Dialog.Object,
            tickerImportService: new TickerImportService(NullLogger<TickerImportService>.Instance),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);
        using (h)
        {
            await Task.Yield();

            Assert.DoesNotContain(h.Vm.Groups, g => g is UserSeriesNode);
            Assert.DoesNotContain(h.Vm.Groups.SelectMany(g => g.Children?.AsEnumerable() ?? Enumerable.Empty<TickerGroupNode>()), n => n is UserSeriesListNode);
        }
    }

    // ---- create / rename / delete ---------------------------------------------------------------------------------

    [Fact]
    public async Task CreateList_AsksForTheNameWithTheListTitleAndDefault_AndCreatesAnEmptyUserSeriesList()
    {
        using var h = await ReadyAsync(null, "USR-A");
        string? title = null, suggestion = null;
        h.Dialog.Setup(d => d.ShowInputAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Callback<string, string, string>((t, _, d) => { title = t; suggestion = d; })
            .ReturnsAsync("My series");

        await h.Vm.AddUserSeriesListCommand.ExecuteAsync(null);

        Assert.Equal("Create User Time Series List", title);
        Assert.Equal("User List", suggestion);
        var profile = Assert.Single(h.Lists.GetAllProfiles());
        Assert.True(profile.IsUserSeriesList);
        Assert.False(profile.IsPortfolio);
        Assert.Equal("My series", profile.Name);
        Assert.Empty(profile.Items);
        Assert.Equal(new[] { "My series" }, ListNames(h.Vm));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateList_WithNoName_CreatesNothing(string? name)
    {
        using var h = await ReadyAsync(null, "USR-A");
        h.Dialog.Setup(d => d.ShowInputAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(name);

        await h.Vm.AddUserSeriesListCommand.ExecuteAsync(null);

        Assert.Empty(h.Lists.GetAllProfiles());
    }

    [Fact]
    public async Task InReadOnlyMode_CreateListIsDisabled_AndAddToListIsDisabled()
    {
        using var h = await ReadyAsync(ReadOnlyState(), "USR-A");

        Assert.False(h.Vm.AddUserSeriesListCommand.CanExecute(null));
        Assert.False(h.Vm.AddToUserSeriesListCommand.CanExecute(null));
    }

    [Fact]
    public async Task Rename_ChangesTheListName_AndTheNodeFollows()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Old", IndicatorColor.Gray);
        h.Dialog.Setup(d => d.ShowInputAsync(It.IsAny<string>(), It.IsAny<string>(), "Old")).ReturnsAsync("New");

        await h.Vm.RenameNodeCommand.ExecuteAsync(ListNode(h.Vm, list.Id));

        Assert.Equal("New", h.Lists.GetProfileById(list.Id)!.Name);
        Assert.Equal(new[] { "New" }, ListNames(h.Vm));
        Assert.True(h.Lists.GetProfileById(list.Id)!.IsUserSeriesList);
    }

    [Fact]
    public async Task Rename_OfTheSelectedList_WorksWithoutAParameter()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Old", IndicatorColor.Gray);
        h.Vm.SelectedNode = ListNode(h.Vm, list.Id);
        h.Dialog.Setup(d => d.ShowInputAsync(It.IsAny<string>(), It.IsAny<string>(), "Old")).ReturnsAsync("New");

        await h.Vm.RenameNodeCommand.ExecuteAsync(null);

        Assert.Equal("New", h.Lists.GetProfileById(list.Id)!.Name);
    }

    [Fact]
    public async Task Delete_AsksWithTheListTypeName_RemovesTheList_AndReselectsAllTickers()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Lists.AddTickersToProfile(list.Id, new[] { "USR-A" });
        h.Vm.SelectedNode = ListNode(h.Vm, list.Id);
        string? title = null;
        h.Dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).Callback<string, string>((t, _) => title = t).ReturnsAsync(true);

        await h.Vm.DeleteNodeCommand.ExecuteAsync(ListNode(h.Vm, list.Id));

        Assert.Equal(string.Format(LocalizationManager.Instance["TickerList_DeleteConfirm_Title"], "User Time Series List"), title);
        Assert.Null(h.Lists.GetProfileById(list.Id));
        Assert.Empty(ListNames(h.Vm));
        Assert.IsType<AllTickersNode>(h.Vm.SelectedNode);
        Assert.Equal(new[] { "USR-A" }, h.Vm.UserSeriesSymbols.ToArray()); // the series are untouched
        h.Import.Verify(s => s.DeleteSeriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Delete_Declined_KeepsTheList()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(false);

        await h.Vm.DeleteNodeCommand.ExecuteAsync(ListNode(h.Vm, list.Id));

        Assert.NotNull(h.Lists.GetProfileById(list.Id));
        Assert.Equal(new[] { "Mine" }, ListNames(h.Vm));
    }

    [Fact]
    public async Task Delete_OfAnotherNode_DoesNotMoveTheSelectionOffAList()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var keep = h.Lists.CreateUserSeriesList("Keep", IndicatorColor.Gray);
        var plain = h.Lists.CreateProfile("Plain", IndicatorColor.Gray);
        h.Vm.SelectedNode = ListNode(h.Vm, keep.Id);
        h.Dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);

        await h.Vm.DeleteNodeCommand.ExecuteAsync(plain);

        Assert.Same(ListNode(h.Vm, keep.Id), h.Vm.SelectedNode);
    }

    // ---- rows: add and remove -------------------------------------------------------------------------------------

    [Fact]
    public async Task AddToList_TakesTheCheckedRows_AndTheListShowsThemWhenSelected()
    {
        using var h = await ReadyAsync(null, "USR-A", "USR-B", "USR-C");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Vm.SelectedNode = ParentNode(h.Vm);
        foreach (var item in h.Vm.DisplayItems.Where(i => i.Symbol != "USR-C")) item.IsChecked = true;

        await h.Vm.AddToUserSeriesListCommand.ExecuteAsync(list);

        Assert.Equal(new[] { "USR-A", "USR-B" }, h.Lists.GetProfileById(list.Id)!.Items.Select(i => i.Ticker).OrderBy(t => t).ToArray());
        h.Vm.SelectedNode = ListNode(h.Vm, list.Id);
        Assert.Equal(new[] { "USR-A", "USR-B" }, Rows(h.Vm));
        Assert.Equal(new[] { "USR-A", "USR-B" }, h.Vm.GetTickersForNode(h.Vm.SelectedNode).OrderBy(t => t).ToArray());
        h.Toast.Verify(t => t.ShowNotification(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AddToList_UsesTheSelectedRow_WhenNothingIsChecked()
    {
        using var h = await ReadyAsync(null, "USR-A", "USR-B");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Vm.SelectedNode = ParentNode(h.Vm);
        h.Vm.SelectedItem = h.Vm.DisplayItems.Single(i => i.Symbol == "USR-B");

        await h.Vm.AddToUserSeriesListCommand.ExecuteAsync(list);

        Assert.Equal(new[] { "USR-B" }, h.Lists.GetProfileById(list.Id)!.Items.Select(i => i.Ticker).ToArray());
    }

    [Fact]
    public async Task AddToList_RefusesRowsThatAreNotUserSeries_WithAToast_AndStillAddsTheOthers()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        var watchlist = h.Lists.CreateProfile("Mixed", IndicatorColor.Gray);
        h.Lists.AddTickersToProfile(watchlist.Id, new[] { MarketSymbol, "USR-A" });
        h.Vm.SelectedNode = h.Vm.Groups.Single(g => g.Id == TickerListViewModel.WatchlistsCategoryId).Children!.OfType<WatchlistNode>().Single();
        foreach (var item in h.Vm.DisplayItems) item.IsChecked = true;

        await h.Vm.AddToUserSeriesListCommand.ExecuteAsync(list);

        Assert.Equal(new[] { "USR-A" }, h.Lists.GetProfileById(list.Id)!.Items.Select(i => i.Ticker).ToArray());
        h.Toast.Verify(t => t.ShowNotification(It.Is<string>(m => m.Contains(MarketSymbol) && !m.Contains("USR-A"))), Times.Once);
    }

    [Fact]
    public async Task AddToList_OfOnlyMarketTickers_AddsNothing_AndSaysSo()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Vm.SelectedNode = h.Vm.Groups.OfType<AllTickersNode>().Single();
        h.Vm.SelectedItem = h.Vm.DisplayItems.Single(i => i.Symbol == MarketSymbol);

        await h.Vm.AddToUserSeriesListCommand.ExecuteAsync(list);

        Assert.Empty(h.Lists.GetProfileById(list.Id)!.Items);
        h.Toast.Verify(t => t.ShowNotification(It.Is<string>(m => m.Contains(MarketSymbol))), Times.Once);
    }

    [Fact]
    public async Task AddToList_IgnoresATargetThatIsNotAUserSeriesList()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var watchlist = h.Lists.CreateProfile("Plain", IndicatorColor.Gray);
        h.Vm.SelectedNode = ParentNode(h.Vm);
        h.Vm.SelectedItem = h.Vm.DisplayItems.Single();

        await h.Vm.AddToUserSeriesListCommand.ExecuteAsync(watchlist);
        await h.Vm.AddToUserSeriesListCommand.ExecuteAsync(null);

        Assert.Empty(h.Lists.GetProfileById(watchlist.Id)!.Items);
    }

    [Fact]
    public async Task AddToList_OnTheSelectedList_RefreshesTheGridAtOnce()
    {
        using var h = await ReadyAsync(null, "USR-A", "USR-B");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Lists.AddTickersToProfile(list.Id, new[] { "USR-A" });
        h.Vm.SelectedNode = ListNode(h.Vm, list.Id);
        Assert.Equal(new[] { "USR-A" }, Rows(h.Vm));
        h.Vm.SelectedNode = ParentNode(h.Vm);
        h.Vm.SelectedItem = h.Vm.DisplayItems.Single(i => i.Symbol == "USR-B");

        await h.Vm.AddToUserSeriesListCommand.ExecuteAsync(list);
        h.Vm.SelectedNode = ListNode(h.Vm, list.Id);

        Assert.Equal(new[] { "USR-A", "USR-B" }, Rows(h.Vm));
    }

    [Fact]
    public async Task RemoveSelected_OnAList_TakesTheRowsOutOfTheListOnly()
    {
        using var h = await ReadyAsync(null, "USR-A", "USR-B");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Lists.AddTickersToProfile(list.Id, new[] { "USR-A", "USR-B" });
        h.Vm.SelectedNode = ListNode(h.Vm, list.Id);
        h.Vm.DisplayItems.Single(i => i.Symbol == "USR-A").IsChecked = true;

        await h.Vm.BulkRemoveCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "USR-B" }, h.Lists.GetProfileById(list.Id)!.Items.Select(i => i.Ticker).ToArray());
        Assert.Equal(new[] { "USR-B" }, Rows(h.Vm));
        Assert.Equal(new[] { "USR-A", "USR-B" }, h.Vm.UserSeriesSymbols.ToArray()); // the series stay
        h.Import.Verify(s => s.DeleteSeriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Dialog.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task DeletingASeries_TakesItOutOfTheUserListsToo()
    {
        using var h = await ReadyAsync(null, "USR-A", "USR-B");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Lists.AddTickersToProfile(list.Id, new[] { "USR-A", "USR-B" });
        h.Import.Setup(s => s.DeleteSeriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string symbol, CancellationToken _) => Task.FromResult(new UserSeriesDeleteResult(symbol, UserSeriesDeleteStatus.Deleted, null, string.Empty, Array.Empty<string>())));
        h.Dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);
        h.Vm.SelectedNode = ParentNode(h.Vm);
        h.Vm.SelectedItem = h.Vm.DisplayItems.Single(i => i.Symbol == "USR-A");

        await h.Vm.DeleteUserSeriesCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "USR-B" }, h.Lists.GetProfileById(list.Id)!.Items.Select(i => i.Ticker).ToArray());
    }

    // ---- filters --------------------------------------------------------------------------------------------------

    private static void FilterDialogReturnsTheInitialSettings(Harness h, string name)
    {
        h.Dialog.Setup(d => d.ShowFilterSettingsDialogAsync(It.IsAny<FilterSettings>(), It.IsAny<Action<FilterSettings>?>()))
            .ReturnsAsync((FilterSettings initial, Action<FilterSettings>? _) => { initial.Name = name; return initial; });
    }

    [Fact]
    public async Task AddFilter_OnTheParentNode_AddsAFilterThatStaysBesideTheLists_AndSurvivesARefresh()
    {
        using var h = await ReadyAsync(null, "USR-A");
        FilterDialogReturnsTheInitialSettings(h, "AllSeries");
        h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);

        await h.Vm.AddFilterCommand.ExecuteAsync(ParentNode(h.Vm));
        h.Lists.CreateUserSeriesList("Other", IndicatorColor.Gray); // a change of the lists re-syncs the children

        var children = ParentNode(h.Vm).Children!;
        Assert.Equal(new[] { "Mine", "Other" }, children.OfType<UserSeriesListNode>().Select(n => n.DisplayName));
        var filter = Assert.Single(children.OfType<FilterNode>());
        Assert.Equal("AllSeries", filter.DisplayName);
        Assert.Equal(TickerGroupIds.UserSeries, filter.Settings.ParentId);
        Assert.True(children.IndexOf(filter) > children.IndexOf(children.OfType<UserSeriesListNode>().Last()), "the filters stay after the lists");
        Assert.Equal(new[] { "USR-A" }, h.Vm.GetTickersForNode(filter).ToArray());
    }

    [Fact]
    public async Task AddFilter_OnAList_FiltersTheListMembers_AndANestedFilterReadsItsParent()
    {
        using var h = await ReadyAsync(null, "USR-A", "USR-B");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Lists.AddTickersToProfile(list.Id, new[] { "USR-B" });
        FilterDialogReturnsTheInitialSettings(h, "InList");

        await h.Vm.AddFilterCommand.ExecuteAsync(ListNode(h.Vm, list.Id));

        var filter = Assert.Single(ListNode(h.Vm, list.Id).Children!.OfType<FilterNode>());
        Assert.Equal(list.Id, filter.Settings.ParentId);
        Assert.Same(filter, h.Vm.SelectedNode);
        Assert.Equal(new[] { "USR-B" }, h.Vm.GetTickersForNode(filter).ToArray()); // an empty rule list lets the parent through
        Assert.Equal(new[] { "USR-B" }, Rows(h.Vm));
    }

    [Fact]
    public async Task AFilterUnderAList_SurvivesARefreshOfTheLists()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        FilterDialogReturnsTheInitialSettings(h, "InList");
        await h.Vm.AddFilterCommand.ExecuteAsync(ListNode(h.Vm, list.Id));

        h.Lists.UpdateProfileName(list.Id, "Renamed");
        h.Lists.AddTickersToProfile(list.Id, new[] { "USR-A" });

        var node = ListNode(h.Vm, list.Id);
        Assert.Equal("Renamed", node.DisplayName);
        Assert.Single(node.Children!.OfType<FilterNode>());
    }

    [Fact]
    public async Task TheFiltersAndTheLists_RoundTripThroughExportAndImportOfTheWorkspace()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Lists.AddTickersToProfile(list.Id, new[] { "USR-A" });
        FilterDialogReturnsTheInitialSettings(h, "InList");
        await h.Vm.AddFilterCommand.ExecuteAsync(ListNode(h.Vm, list.Id));
        FilterDialogReturnsTheInitialSettings(h, "InParent");
        await h.Vm.AddFilterCommand.ExecuteAsync(ParentNode(h.Vm));

        var exported = h.Vm.ExportFilterSettings();
        var profiles = h.Lists.GetAllProfiles().ToList();

        // A new session: the profiles come first (WorkspaceCoordinator), then the nodes, then the filters.
        var restoredLists = new WatchlistManager();
        restoredLists.Initialize(profiles);
        var second = new Harness { Lists = restoredLists, Registry = h.Registry, Dialog = h.Dialog, Toast = h.Toast, Import = h.Import };
        second.Vm = NewViewModel(second);
        h.Others.Add(second.Vm);
        await WaitUntilAsync(() => second.Vm.UserSeriesSymbols.Count == 1 && second.Vm.AllTickerSymbols.Count == 1);
        second.Vm.ImportFilterSettings(exported);

        var restoredList = ListNode(second.Vm, list.Id);
        Assert.True(restoredList.Profile.IsUserSeriesList);
        Assert.Equal(new[] { "InList" }, restoredList.Children!.OfType<FilterNode>().Select(f => f.DisplayName));
        Assert.Equal(new[] { "InParent" }, ParentNode(second.Vm).Children!.OfType<FilterNode>().Select(f => f.DisplayName));
        Assert.Equal(new[] { "USR-A" }, second.Vm.GetTickersForNode(restoredList).ToArray());
    }

    [Fact]
    public async Task DeletingAListWithAFilter_RemovesTheFilterFromTheExport()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        FilterDialogReturnsTheInitialSettings(h, "InList");
        await h.Vm.AddFilterCommand.ExecuteAsync(ListNode(h.Vm, list.Id));
        h.Dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);

        await h.Vm.DeleteNodeCommand.ExecuteAsync(ListNode(h.Vm, list.Id));

        Assert.Empty(h.Vm.ExportFilterSettings());
        Assert.IsType<AllTickersNode>(h.Vm.SelectedNode);
    }

    [Fact]
    public async Task ASyncOfTheList_NeverCollectsAnySymbol()
    {
        using var h = await ReadyAsync(null, "USR-A");
        var list = h.Lists.CreateUserSeriesList("Mine", IndicatorColor.Gray);
        h.Lists.AddTickersToProfile(list.Id, new[] { "USR-A" });

        await h.Vm.SyncGroupCommand.ExecuteAsync(ListNode(h.Vm, list.Id));
        await h.Vm.SyncGroupCommand.ExecuteAsync(ParentNode(h.Vm));

        // No sync session may start for a user series: the node types carry no sync item and the collector ignores them.
        Assert.False(h.Vm.IsSyncing);
    }
}
