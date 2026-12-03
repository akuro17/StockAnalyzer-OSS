using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels.Dialogs;

/// <summary>
/// The Add Ticker dialog pre-selects the list it was opened for, shows "All Tickers" when no list is selected (no list means the master list only),
/// and no longer has the old "Unspecified" text.
/// </summary>
[Collection("LocalizationSharedState")]
public sealed class AddTickerViewModelPreselectTests
{
    private sealed class Lists
    {
        public required WatchlistManager Manager { get; init; }
        public required Guid Growth { get; init; }
        public required Guid Value { get; init; }
        public required Guid Retirement { get; init; }
    }

    private static Lists CreateLists()
    {
        var manager = new WatchlistManager();
        return new Lists
        {
            Manager = manager,
            Growth = manager.CreateProfile("Growth", IndicatorColor.Gray).Id,
            Value = manager.CreateProfile("Value", IndicatorColor.Gray).Id,
            Retirement = manager.CreateProfile("Retirement", IndicatorColor.Gray, isPortfolio: true).Id,
        };
    }

    private static async Task<AddTickerViewModel> OpenAsync(Lists lists, Guid targetProfileId, IMarketDataProvider? provider = null)
    {
        LocalizationManager.Instance.Initialize("en");
        var viewModel = new AddTickerViewModel(
            provider ?? new MockMarketDataProvider(), new TickerImportService(), lists.Manager, new SynchronousDispatcherService(), targetProfileId: targetProfileId);

        // The profile lists are filled by an asynchronous initializer that has no completion signal.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (viewModel.WatchlistProfiles.Count + viewModel.PortfolioProfiles.Count < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal(2, viewModel.WatchlistProfiles.Count);
        Assert.Single(viewModel.PortfolioProfiles);
        return viewModel;
    }

    private static string AllTickersText => LocalizationManager.Instance["TickerList_Category_AllTickers"];

    [Fact]
    public async Task OpenedForAWatchlist_ThatListAloneIsSelected_AndTheSummaryNamesIt()
    {
        var lists = CreateLists();
        using var viewModel = await OpenAsync(lists, lists.Value);

        Assert.Equal(new[] { lists.Value }, viewModel.Result.TargetProfileIds);
        Assert.Equal("Value", viewModel.SelectedListsSummary);
        Assert.False(viewModel.WatchlistProfiles.Single(p => p.Id == lists.Growth).IsSelected);
        Assert.False(viewModel.PortfolioProfiles.Single().IsSelected);
    }

    [Fact]
    public async Task WhenTheMasterTickerListCannotBeRead_TheListsAreStillOfferedAndThePreselectionHolds()
    {
        var lists = CreateLists();
        var provider = new Mock<IMarketDataProvider>();
        provider.Setup(p => p.GetAvailableTickersAsync()).ThrowsAsync(new IOException("the master list is unreadable"));
        using var viewModel = await OpenAsync(lists, lists.Value, provider.Object);

        Assert.Equal(new[] { lists.Value }, viewModel.Result.TargetProfileIds);
        Assert.Equal("Value", viewModel.SelectedListsSummary);
        Assert.True(viewModel.IsInvalid);
    }

    [Fact]
    public async Task OpenedForAPortfolio_ThatPortfolioAloneIsSelected()
    {
        var lists = CreateLists();
        using var viewModel = await OpenAsync(lists, lists.Retirement);

        Assert.Equal(new[] { lists.Retirement }, viewModel.Result.TargetProfileIds);
        Assert.Equal("Retirement", viewModel.SelectedListsSummary);
    }

    [Fact]
    public async Task UncheckingThePreselectedList_ShowsAllTickers_AndResultsInNoList()
    {
        var lists = CreateLists();
        using var viewModel = await OpenAsync(lists, lists.Growth);

        viewModel.WatchlistProfiles.Single(p => p.Id == lists.Growth).IsSelected = false;

        Assert.Equal(AllTickersText, viewModel.SelectedListsSummary);
        Assert.Empty(viewModel.Result.TargetProfileIds);
    }

    public static IEnumerable<object[]> NoListTargets()
    {
        yield return new object[] { Guid.Empty };
        yield return new object[] { TickerGroupIds.AllTickers };
        yield return new object[] { TickerGroupIds.Watchlists };
        yield return new object[] { Guid.NewGuid() };   // an id that matches no list, for example one that was deleted
    }

    [Theory]
    [MemberData(nameof(NoListTargets))]
    public async Task OpenedForAllTickersOrAnUnknownId_NothingIsSelected_AndTheSummaryIsAllTickers(Guid target)
    {
        var lists = CreateLists();
        using var viewModel = await OpenAsync(lists, target);

        Assert.Empty(viewModel.Result.TargetProfileIds);
        Assert.Equal(AllTickersText, viewModel.SelectedListsSummary);
        Assert.Equal("All Tickers", viewModel.SelectedListsSummary);
    }

    [Fact]
    public async Task OpenedWithoutATarget_NothingIsSelected()
    {
        var lists = CreateLists();
        using var viewModel = await OpenAsync(lists, default);

        Assert.Empty(viewModel.Result.TargetProfileIds);
        Assert.Equal(AllTickersText, viewModel.SelectedListsSummary);
    }

    [Theory]
    [InlineData("en.json", "All Tickers")]
    // Non-English locale values are written as \u escapes: the source stays English-only.
    [InlineData("ja.json", "\u3059\u3079\u3066\u306E\u9298\u67C4")]
    public void TheOldUnspecifiedTextIsGone_AndTheAllTickersTextIsTheOneInUse(string localeFile, string allTickers)
    {
        string path = Path.Combine(TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia", "Resources", "Locales", localeFile);
        using var document = JsonDocument.Parse(File.ReadAllText(path));

        Assert.False(document.RootElement.TryGetProperty("AddTicker_Unspecified", out _));
        Assert.Equal(allTickers, document.RootElement.GetProperty("TickerList_Category_AllTickers").GetString());
    }

    [Fact]
    public void NoSourceFileStillUsesTheRemovedUnspecifiedKey()
    {
        string avalonia = Path.Combine(TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia");
        var users = Directory.EnumerateFiles(avalonia, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("AddTicker_Unspecified", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(users);
    }
}
