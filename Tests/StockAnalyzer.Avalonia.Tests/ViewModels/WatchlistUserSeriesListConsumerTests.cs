using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// A list of imported user time series (<see cref="WatchlistProfile.IsUserSeriesList"/>) is not a watchlist: every place that used to say "not a portfolio" to mean "watchlist"
/// now asks <see cref="WatchlistProfile.IsWatchlist"/>, so the new kind never shows up as a watchlist (Add Ticker, the watchlist menus and nodes of the Tickers tab, the ticker-source
/// resolver). The portfolio side is unchanged. The Screener's own two lines are covered in <c>ScreenerViewModelTests</c>.
/// </summary>
[Collection("LocalizationSharedState")]
public sealed class WatchlistUserSeriesListConsumerTests : IDisposable
{
    private readonly WatchlistManager _lists = new();
    private readonly Mock<IMarketDataProvider> _market = new();
    private readonly List<TickerListViewModel> _created = new();
    private readonly WatchlistProfile _watchlist;
    private readonly WatchlistProfile _otherWatchlist;
    private readonly WatchlistProfile _portfolio;
    private readonly WatchlistProfile _userList;

    public WatchlistUserSeriesListConsumerTests()
    {
        LocalizationManager.Instance.Initialize("en");
        _watchlist = _lists.CreateProfile("Growth", IndicatorColor.Gray);
        _otherWatchlist = _lists.CreateProfile("Value", IndicatorColor.Gray);
        _portfolio = _lists.CreateProfile("Retirement", IndicatorColor.Gray, isPortfolio: true);
        _userList = _lists.CreateUserSeriesList("My series", IndicatorColor.Gray);
        _lists.AddTickersToProfile(_watchlist.Id, new[] { "AAPL" });
        _lists.AddTickersToProfile(_otherWatchlist.Id, new[] { "MSFT" });
        _lists.AddTickersToProfile(_portfolio.Id, new[] { "TSLA" });
        _lists.AddTickersToProfile(_userList.Id, new[] { "USR-A" });

        _market.Setup(m => m.GetAvailableTickersAsync()).ReturnsAsync(new List<string> { "AAPL", "MSFT", "TSLA" });
        _market.Setup(m => m.GetMetadataAsync(It.IsAny<string>())).Returns((string t) => ValueTask.FromResult(new TickerMetadata(t, t, "US", "Technology", "Software", "USD")));
    }

    public void Dispose()
    {
        foreach (var viewModel in _created) viewModel.Dispose();
    }

    private TickerListViewModel CreateTickerList()
    {
        var viewModel = new TickerListViewModel(
            marketDataProvider: _market.Object,
            pythonService: new Mock<IPythonService>().Object,
            messenger: new WeakReferenceMessenger(),
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: _lists,
            portfolioManager: null!,
            dialogService: new Mock<IDialogService>().Object,
            tickerImportService: new TickerImportService(NullLogger<TickerImportService>.Instance),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);
        viewModel.IsAutoSyncEnabled = false;
        viewModel.RefreshNodes();
        _created.Add(viewModel);
        return viewModel;
    }

    // ---- Add Ticker -------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AddTicker_OffersTheWatchlistsAndPortfolios_NotTheUserSeriesList()
    {
        var viewModel = new AddTickerViewModel(new MockMarketDataProvider(), new TickerImportService(), _lists, new SynchronousDispatcherService());
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (viewModel.WatchlistProfiles.Count + viewModel.PortfolioProfiles.Count < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal(new[] { "Growth", "Value" }, viewModel.WatchlistProfiles.Select(p => p.Name).OrderBy(n => n));
        Assert.Equal(new[] { "Retirement" }, viewModel.PortfolioProfiles.Select(p => p.Name));
        viewModel.Dispose();
    }

    // ---- the Tickers tab --------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheTickersTab_NeverBuildsAWatchlistNodeOrAPortfolioNode_ForTheUserSeriesList()
    {
        var viewModel = CreateTickerList();

        var watchlists = viewModel.Groups.Single(n => n.Id == TickerListViewModel.WatchlistsCategoryId).Children.OfType<WatchlistNode>().Select(n => n.Profile.Name).OrderBy(n => n);
        var portfolios = viewModel.Groups.Single(n => n.Id == TickerListViewModel.PortfoliosCategoryId).Children.OfType<PortfolioNode>().Select(n => n.Profile.Name);

        Assert.Equal(new[] { "Growth", "Value" }, watchlists);
        Assert.Equal(new[] { "Retirement" }, portfolios);
    }

    [Fact]
    public void TheAddToWatchlistMenu_ListsOtherWatchlists_NeverTheUserSeriesList()
    {
        var viewModel = CreateTickerList();
        viewModel.SelectNodeById(_watchlist.Id);

        Assert.Equal(new[] { "Value" }, viewModel.OtherWatchlists.Select(p => p.Name));
        Assert.Equal(new[] { "Retirement" }, viewModel.AllPortfolios.Select(p => p.Name));
    }

    [Fact]
    public void WithoutASelectedWatchlist_TheMenuStillOffersEveryWatchlistButNotTheUserSeriesList()
    {
        var viewModel = CreateTickerList();

        Assert.Equal(new[] { "Growth", "Value" }, viewModel.OtherWatchlists.Select(p => p.Name).OrderBy(n => n));
    }

    [Fact]
    public void DeletingAUserSeriesList_UsesItsOwnTypeNameInTheConfirmation()
    {
        var text = LocalizationManager.Instance;

        Assert.Equal("User Time Series List", text["TickerList_TypeName_UserSeriesList"]);
        Assert.NotEqual(text["TickerList_TypeName_Watchlist"], text["TickerList_TypeName_UserSeriesList"]);
    }

    [Fact]
    public async Task DeletingAUserSeriesListProfile_AsksWithTheUserSeriesListTypeName_AndDeletesIt()
    {
        var dialog = new Mock<IDialogService>();
        string? title = null;
        dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).Callback<string, string>((t, _) => title = t).ReturnsAsync(true);
        var viewModel = new TickerListViewModel(
            marketDataProvider: _market.Object,
            pythonService: new Mock<IPythonService>().Object,
            messenger: new WeakReferenceMessenger(),
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: _lists,
            portfolioManager: null!,
            dialogService: dialog.Object,
            tickerImportService: new TickerImportService(NullLogger<TickerImportService>.Instance),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);
        _created.Add(viewModel);

        await viewModel.DeleteNodeCommand.ExecuteAsync(_userList);

        Assert.Equal(string.Format(LocalizationManager.Instance["TickerList_DeleteConfirm_Title"], "User Time Series List"), title);
        Assert.Null(_lists.GetProfileById(_userList.Id));
        Assert.NotNull(_lists.GetProfileById(_watchlist.Id));
    }

    // ---- the ticker-source resolver -----------------------------------------------------------------------------------------------------------------

    private TickerSourceResolver Resolver(IWatchlistManager lists)
    {
        var store = TickerListViewModelTests.CreateViewModel(_market.Object, new SynchronousDispatcherService(), new StrongReferenceMessenger());
        _created.Add(store);
        return new TickerSourceResolver(_market.Object, lists, store);
    }

    [Fact]
    public async Task TheResolver_ReadsAWholeWatchlistCategory_WithoutTheUserSeriesList()
    {
        var resolver = Resolver(_lists);

        var watchlists = await resolver.ResolveAsync(new[] { RlSourceDescriptor.Watchlist() });
        var portfolios = await resolver.ResolveAsync(new[] { RlSourceDescriptor.Portfolio() });

        Assert.Equal(new[] { "AAPL", "MSFT" }, watchlists.Symbols);
        Assert.Equal(new[] { "TSLA" }, portfolios.Symbols);
    }

    [Fact]
    public async Task TheResolver_DoesNotTakeTheUserSeriesListForAWatchlistOrAPortfolioById()
    {
        var resolver = Resolver(_lists);

        var asWatchlist = await resolver.ResolveAsync(new[] { RlSourceDescriptor.Watchlist(_userList.Id) });
        var asPortfolio = await resolver.ResolveAsync(new[] { RlSourceDescriptor.Portfolio(_userList.Id) });

        Assert.Empty(asWatchlist.Symbols);
        Assert.Empty(asPortfolio.Symbols);
        Assert.Equal(RlSourceDiagnosticCode.SourceNotFound, Assert.Single(asWatchlist.Diagnostics).Code);
        Assert.Equal(RlSourceDiagnosticCode.SourceNotFound, Assert.Single(asPortfolio.Diagnostics).Code);
    }

    [Fact]
    public async Task TheResolver_StillResolvesAnOrdinaryWatchlistById()
    {
        var resolver = Resolver(_lists);

        var result = await resolver.ResolveAsync(new[] { RlSourceDescriptor.Watchlist(_watchlist.Id) });

        Assert.Equal(new[] { "AAPL" }, result.Symbols);
        Assert.Empty(result.Diagnostics);
    }
}
