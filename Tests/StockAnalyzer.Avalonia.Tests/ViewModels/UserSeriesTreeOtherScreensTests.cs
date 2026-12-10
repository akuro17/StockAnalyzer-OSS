using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// The user-series node, its lists and the filters below them are not a source for any other screen. Each screen chooses its sources by node type (and some by
/// "every filter"), so the whole subtree is checked per screen: the training wizard, the screener, the RL ticker lists and the universe suggestions (the portfolio RL
/// dialog has its own test in <c>PortfolioRlDialogViewModelTests</c>, which owns that dialog's fakes).
/// </summary>
[Collection("LocalizationSharedState")]
public sealed class UserSeriesTreeOtherScreensTests
{
    internal const string ListName = "UserListNameForTest";
    internal const string FilterUnderListName = "FilterUnderListForTest";
    internal const string FilterUnderParentName = "FilterUnderParentForTest";

    /// <summary>All Tickers, the Watchlists category with one watchlist, and the user-series node with a list, a filter under the list and a filter under the node.</summary>
    internal static FakeTickerStateStore TreeWithUserSeries(out WatchlistNode watchlistNode)
    {
        var store = new FakeTickerStateStore();
        store.Groups.Add(new AllTickersNode("All Tickers"));

        var watchlist = new WatchlistProfile(Guid.NewGuid(), "WatchlistForTest", IndicatorColor.Gray);
        watchlistNode = new WatchlistNode(watchlist);
        var category = new CategoryNode(TickerListViewModel.WatchlistsCategoryId, "Watchlists");
        category.Children!.Add(watchlistNode);
        store.Groups.Add(category);

        var listProfile = new WatchlistProfile(Guid.NewGuid(), ListName, IndicatorColor.Gray, isUserSeriesList: true);
        var list = new UserSeriesListNode(listProfile);
        list.Children!.Add(new FilterNode(new FilterSettings { Id = Guid.NewGuid(), Name = FilterUnderListName, ParentId = listProfile.Id }));
        var parent = new UserSeriesNode("User Time Series");
        parent.Children!.Add(list);
        parent.Children.Add(new FilterNode(new FilterSettings { Id = Guid.NewGuid(), Name = FilterUnderParentName, ParentId = parent.Id }));
        store.Groups.Add(parent);
        return store;
    }

    internal static readonly string[] HiddenNames = { ListName, FilterUnderListName, FilterUnderParentName, "User Time Series" };

    private static IEnumerable<TrainingSourceTreeItem> Flatten(IEnumerable<TrainingSourceTreeItem> items)
    {
        foreach (var item in items)
        {
            yield return item;
            foreach (var child in Flatten(item.Children)) yield return child;
        }
    }

    [Fact]
    public void TheTrainingWizard_DoesNotListTheUserSeriesNodeOrAnythingBelowIt()
    {
        var market = new Mock<IMarketDataProvider>();
        market.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(new List<string> { "AAA" });
        var store = TreeWithUserSeries(out var watchlistNode);

        using var wizard = new TrainingWizardViewModel(orchestrator: new Mock<ITrainingOrchestrator>().Object, marketDataProvider: market.Object, tickerStore: store);

        var names = Flatten(wizard.SourceTree).Select(i => i.Name).ToList();
        Assert.Contains("All Tickers", names);
        Assert.Contains(watchlistNode.DisplayName, names);
        Assert.Empty(names.Intersect(HiddenNames));
        Assert.DoesNotContain(Flatten(wizard.SourceTree), i => i.Node is UserSeriesNode or UserSeriesListNode);
    }

    [Fact]
    public async Task TheScreener_DoesNotOfferTheUserSeriesNodeOrAnythingBelowIt()
    {
        var market = new Mock<IMarketDataProvider>();
        market.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(new List<string> { "AAA" });
        var store = TreeWithUserSeries(out var watchlistNode);
        var vm = new ScreenerViewModel(null, null, market.Object, null, store);

        await vm.LoadTargetSourcesAsync();

        Assert.Contains(vm.TargetSources, s => s.DisplayName.Trim() == watchlistNode.DisplayName);
        Assert.DoesNotContain(vm.TargetSources, s => HiddenNames.Any(name => s.DisplayName.Contains(name)));
        Assert.DoesNotContain(vm.TargetSources, s => s.Type == TargetSourceType.SavedFilter);
    }

    [Fact]
    public void TheRlTickerLists_DoNotOfferTheUserSeriesNodeOrAnythingBelowIt_AndDoNotResolveThem()
    {
        var store = TreeWithUserSeries(out var watchlistNode);
        var source = new TickerStateRlListSource(store);

        var lists = source.GetLists();

        Assert.Contains(lists, l => l.Id == watchlistNode.Id);
        Assert.DoesNotContain(lists, l => HiddenNames.Any(name => l.Name.Contains(name)));
        var parent = store.Groups.OfType<UserSeriesNode>().Single();
        var hiddenIds = new List<Guid> { parent.Id };
        foreach (var child in parent.Children!)
        {
            hiddenIds.Add(child.Id);
            hiddenIds.AddRange(child.Children!.Select(c => c.Id));
        }
        Assert.All(hiddenIds, id => Assert.Empty(source.GetTickers(id)));
    }

    [Fact]
    public void TheUniverseSuggestions_DoNotOfferTheFiltersBelowTheUserSeriesNode()
    {
        var store = TreeWithUserSeries(out var watchlistNode);
        var provider = new UniverseSuggestionProvider(store, key => key);

        var suggestions = provider.GetSuggestions();

        Assert.Contains(suggestions, s => s.GroupId == watchlistNode.Id);
        Assert.DoesNotContain(suggestions, s => HiddenNames.Any(name => s.DisplayName.Contains(name)));
        Assert.DoesNotContain(suggestions, s => s.Kind == UniverseSuggestionKind.Filter);
    }
}
