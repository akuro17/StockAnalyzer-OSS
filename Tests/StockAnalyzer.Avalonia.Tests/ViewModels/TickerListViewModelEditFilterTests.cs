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
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>Cancelling the filter dialog opened from the Tickers tree leaves the filter exactly as it was.</summary>
[Collection("LocalizationSharedState")]
public sealed class TickerListViewModelEditFilterTests
{
    private static TickerListViewModel CreateViewModel(IDialogService dialog)
    {
        var market = new Mock<IMarketDataProvider>();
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
}
