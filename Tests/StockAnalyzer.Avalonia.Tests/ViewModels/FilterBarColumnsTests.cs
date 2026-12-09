using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>A saved filter that reads a bar column answers from the stored bars, whether or not the symbol was ever shown in the grid.</summary>
[Collection("MessengerSharedState")]
public sealed class FilterBarColumnsTests
{
    private const string Traded = "AAA";
    private const string NoBars = "NOBARS";
    private static readonly string[] Both = { Traded, NoBars };

    private static IMarketDataProvider Market(params string[] registered)
    {
        var bars = new List<CandleData>
        {
            new(new DateTime(2026, 1, 5), 100m, 101m, 99m, 100m, 400),
            new(new DateTime(2026, 1, 6), 100m, 102m, 98m, 90m, 500),
        };
        var market = new Mock<IMarketDataProvider>();
        market.Setup(m => m.GetAvailableTickersAsync()).ReturnsAsync(registered);
        market.Setup(m => m.GetTickersDataAsync(It.IsAny<string>(), It.IsAny<TimeFrame>()))
            .ReturnsAsync((string symbol, TimeFrame _) => symbol == Traded ? bars : new List<CandleData>());
        market.Setup(m => m.GetMetadataAsync(It.IsAny<string>())).Returns((string symbol) => new ValueTask<TickerMetadata>(
            TickerMetadata.Unknown with { Beta = symbol == Traded ? 1.5m : 0.5m, DividendYield = symbol == Traded ? 0.02m : null }));
        return market.Object;
    }

    private static FilterRule Rule(string field, string op, string value = "") => new() { Field = field, Operator = op, Value = value };

    public static TheoryData<string, string, string, string> BarRules => new()
    {
        { "Volume", "<", "1000", Traded },
        { "ChangePercent", "<", "0", Traded },
        { "Volume", "IsEmpty", "", NoBars },
    };

    [Theory]
    [MemberData(nameof(BarRules))]
    public async Task TickersTab_FiltersSymbolsThatWereNeverShown(string field, string op, string value, string expected)
    {
        // No registered ticker: the All Tickers view of the start-up cannot read the rows before the filter does.
        var market = Market();
        using TickerListViewModel store = TickerListViewModelTests.CreateViewModel(market, new SynchronousDispatcherService(), new StrongReferenceMessenger());
        FilterNode filter = AddFilter(store, Rule(field, op, value));

        store.SelectedNode = filter;

        await store.FilterRowLoad;
        Assert.Equal(new[] { expected }, store.DisplayItems.Select(i => i.Symbol));
    }

    [Theory]
    [MemberData(nameof(BarRules))]
    public async Task UniverseResolverAndScreener_ReadTheBarsBeforeFiltering(string field, string op, string value, string expected)
    {
        var market = Market(Both);
        var profile = new WatchlistProfile(Guid.NewGuid(), "W", IndicatorColor.Gray, false, Both.Select(t => new WatchlistItem(t, DateTimeOffset.UtcNow)).ToList());
        var manager = new FakeWatchlistManager(new[] { profile });
        var settings = new FilterSettings { Name = "Bars", ParentId = profile.Id, Rules = new() { Rule(field, op, value) } };
        var rows = new FakeTickerStateStore();
        rows.Groups.Add(new FilterNode(settings));

        var resolved = await new TickerSourceResolver(market, manager, rows).ResolveAsync(new[] { RlSourceDescriptor.SavedFilter(settings.Id) });
        var screener = new ScreenerViewModel(null, null, market, manager);
        await screener.UpdateTargetSymbolsAsync(new ScreenerTargetSource(TargetSourceType.SavedFilter, "f", profileId: profile.Id, filterSettings: settings));

        Assert.Equal(new[] { expected }, resolved.Symbols);
        Assert.Equal(new[] { expected }, screener.TargetSymbols);
    }

    public static TheoryData<string, string, string, string> MetadataRules => new()
    {
        { "Beta", ">", "1", Traded },
        { "Beta", "<", "1", NoBars },
        { "DividendYield", "IsEmpty", "", NoBars },
    };

    [Theory]
    [MemberData(nameof(MetadataRules))]
    public async Task UniverseResolverAndScreener_ReadEveryStoredMetadataColumn(string field, string op, string value, string expected)
    {
        var market = Market(Both);
        var profile = new WatchlistProfile(Guid.NewGuid(), "W", IndicatorColor.Gray, false, Both.Select(t => new WatchlistItem(t, DateTimeOffset.UtcNow)).ToList());
        var manager = new FakeWatchlistManager(new[] { profile });
        var settings = new FilterSettings { Name = "Meta", ParentId = profile.Id, Rules = new() { Rule(field, op, value) } };
        var rows = new FakeTickerStateStore();
        rows.Groups.Add(new FilterNode(settings));

        var resolved = await new TickerSourceResolver(market, manager, rows).ResolveAsync(new[] { RlSourceDescriptor.SavedFilter(settings.Id) });
        var screener = new ScreenerViewModel(null, null, market, manager);
        await screener.UpdateTargetSymbolsAsync(new ScreenerTargetSource(TargetSourceType.SavedFilter, "f", profileId: profile.Id, filterSettings: settings));

        string[] symbols = expected.Split(',');
        Assert.Equal(symbols, resolved.Symbols);
        Assert.Equal(symbols, screener.TargetSymbols);
    }

    [Fact]
    public async Task TickersTab_FiltersAFilterUnderAFilter()
    {
        using TickerListViewModel store = TickerListViewModelTests.CreateViewModel(Market(), new SynchronousDispatcherService(), new StrongReferenceMessenger());
        FilterNode parent = AddFilter(store, Rule("Volume", "<", "1000"));
        var child = new FilterNode(new FilterSettings { Name = "Child", Rules = new() { Rule("Close", "<", "95") } });
        parent.Children!.Add(child);

        store.SelectedNode = child;

        await store.FilterRowLoad;
        Assert.Equal(new[] { Traded }, store.DisplayItems.Select(i => i.Symbol));
    }

    [Fact]
    public async Task TickersTab_ARowThatCannotBeReadIsAskedForOnce()
    {
        var market = new Mock<IMarketDataProvider>();
        market.Setup(m => m.GetAvailableTickersAsync()).ReturnsAsync(Array.Empty<string>());
        market.Setup(m => m.GetMetadataAsync(It.IsAny<string>())).Throws(new InvalidOperationException("unreadable"));
        using TickerListViewModel store = TickerListViewModelTests.CreateViewModel(market.Object, new SynchronousDispatcherService(), new StrongReferenceMessenger());
        FilterNode filter = AddFilter(store, Rule("Close", "IsEmpty"));

        store.SelectedNode = filter;

        await store.FilterRowLoad;
        Assert.Equal(Both, store.DisplayItems.Select(i => i.Symbol));
        Assert.False(await store.LoadFilterRowsAsync(filter));
    }

    private static FilterNode AddFilter(TickerListViewModel store, FilterRule rule)
    {
        var folder = new TickerListFolderSettings { Name = "F", ChildTickers = Both.ToList() };
        var category = new TickerParentCategorySettings { Name = "C", Folders = new() { folder } };
        store.ImportCustomTickerCategories(new[] { category });
        var parent = (CustomCategoryNode)store.Groups.First(n => n.Id == category.Id);
        var filter = new FilterNode(new FilterSettings { Name = "Bars", ParentId = category.Id, Rules = new() { rule } });
        parent.Children!.Add(filter);
        return filter;
    }
}
