using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>Cancelling the filter dialog opened from the Tickers tree leaves the filter exactly as it was.</summary>
[Collection("LocalizationSharedState")]
public sealed class TickerListViewModelEditFilterTests
{
    private static TickerListViewModel CreateViewModel(IDialogService dialog, Mock<IMarketDataProvider>? market = null)
    {
        market ??= new Mock<IMarketDataProvider>();
        var viewModel = new TickerListViewModel(
            marketDataProvider: market.Object,
            pythonService: new Mock<IPythonService>().Object,
            messenger: new WeakReferenceMessenger(),
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: new WatchlistManager(),
            portfolioManager: null!,
            dialogService: dialog,
            tickerImportService: new TickerImportService(NullLogger<TickerImportService>.Instance),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);
        viewModel.IsAutoSyncEnabled = false;
        return viewModel;
    }

    [Fact]
    public async Task CancellingTheDialog_KeepsEveryPropertyOfEveryRule()
    {
        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.ShowFilterSettingsDialogAsync(It.IsAny<FilterSettings>(), It.IsAny<Action<FilterSettings>?>()))
            .ReturnsAsync((FilterSettings?)null);
        using TickerListViewModel viewModel = CreateViewModel(dialog.Object);
        var rule = new FilterRule { Field = "Close", Operator = ">", Value = "Open", IsCompareToField = true, CompareMode = "Indicator" };
        var node = new FilterNode(new FilterSettings { Name = "Gap", Rules = { rule } });

        await ((IAsyncRelayCommand)viewModel.EditFilterCommand).ExecuteAsync(node);

        FilterRule restored = Assert.Single(node.Settings.Rules);
        Assert.NotSame(rule, restored);
        Assert.All(typeof(FilterRule).GetProperties(), property => Assert.Equal(property.GetValue(rule), property.GetValue(restored)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidSelectedFilterClearsRowsBeforeDailyHydrationAndClearsNoticeOnReplacement(bool nested)
    {
        LocalizationManager.Instance.Initialize("en");
        var market = new Mock<IMarketDataProvider>();
        using var viewModel = CreateViewModel(new Mock<IDialogService>().Object, market);
        viewModel.DisplayItems.Add(new WatchlistItemViewModel("OLD", "OLD", "", "", 0, 0, 0, 0, 0, 0, 0));
        var refused = new FilterNode(new FilterSettings { Name = "BadFilter", Rules = new() {
            new FilterRule { Field = "Close", Operator = "nonsense", Value = "20" } } });
        viewModel.Groups.Add(refused);
        var selected = refused;
        if (nested)
        {
            selected = new FilterNode(new FilterSettings { Name = "Child", ParentId = AllTickersNode.StaticId });
            refused.Children!.Add(selected);
        }
        viewModel.SelectedNode = selected;
        await viewModel.FilterRowLoad;
        Assert.Empty(viewModel.DisplayItems);
        Assert.True(viewModel.HasSavedFilterNotice);
        Assert.Contains("BadFilter", viewModel.SavedFilterNotice);
        Assert.Contains("nonsense", viewModel.SavedFilterNotice);
        market.Verify(m => m.GetTickersDataAsync(It.IsAny<string>(), It.IsAny<StockAnalyzer.Core.Models.TimeFrame>()), Times.Never());
        viewModel.SelectedNode = null;
        Assert.False(viewModel.HasSavedFilterNotice);
    }

    [Fact]
    public async Task SavedFilterWithAffectedMissingRules_ShowsNonBlockingMigrationWarningWithoutSettingRefusalNotice()
    {
        LocalizationManager.Instance.Initialize("en");
        using var viewModel = CreateViewModel(new Mock<IDialogService>().Object);
        var affected = new FilterNode(new FilterSettings
        {
            Name = "LegacyEmptySector",
            Rules = new() { new FilterRule { Field = "Sector", Operator = "==", Value = "" } }
        });
        viewModel.Groups.Add(affected);

        viewModel.SelectedNode = affected;
        await viewModel.FilterRowLoad;

        Assert.False(viewModel.HasSavedFilterNotice);
        Assert.True(viewModel.HasSavedFilterMigrationWarning);
        Assert.Contains("LegacyEmptySector", viewModel.SavedFilterMigrationWarning);
        Assert.Contains("IsEmpty or IsNotEmpty", viewModel.SavedFilterMigrationWarning);

        viewModel.SelectedNode = null;
        Assert.False(viewModel.HasSavedFilterMigrationWarning);
    }

}
