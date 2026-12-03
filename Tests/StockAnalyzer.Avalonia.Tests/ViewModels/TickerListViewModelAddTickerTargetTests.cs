using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// Which lists a ticker goes into when it is added from the Add Ticker dialog or imported from a file:
/// <list type="bullet">
/// <item>Dialog (single ticker or file): exactly the lists the dialog returns. No list means the master list only; the active list is not added behind the user's back.</item>
/// <item>The Bulk Import command, which has no dialog: the active list, as before.</item>
/// </list>
/// </summary>
[Collection("LocalizationSharedState")]
public sealed class TickerListViewModelAddTickerTargetTests : IDisposable
{
    private static readonly string[] ImportedSymbols = { "AAPL", "MSFT" };

    private readonly string _importFile;
    private readonly WatchlistManager _lists = new();
    private readonly Mock<IMarketDataProvider> _market = new();
    private readonly Mock<IDialogService> _dialog = new();
    private readonly Guid _active;
    private readonly Guid _other;
    private TickerListViewModel? _viewModel;
    private StubSyncSession? _session;

    public TickerListViewModelAddTickerTargetTests()
    {
        LocalizationManager.Instance.Initialize("en");
        _importFile = Path.Combine(Path.GetTempPath(), $"add-ticker-target-{Guid.NewGuid():N}.txt");
        File.WriteAllText(_importFile, string.Join(Environment.NewLine, ImportedSymbols));

        _active = _lists.CreateProfile("Active", IndicatorColor.Gray).Id;
        _other = _lists.CreateProfile("Other", IndicatorColor.Gray).Id;

        _market.Setup(m => m.GetAvailableTickersAsync()).ReturnsAsync(new List<string>());
        _market.Setup(m => m.GetMetadataAsync(It.IsAny<string>())).Returns((string t) => ValueTask.FromResult(new TickerMetadata(t, t, "US", "Technology", "Software", "USD")));
        _market.Setup(m => m.AddTickerAsync(It.IsAny<string>())).Returns(Task.CompletedTask);
        _market.Setup(m => m.AddTickersAsync(It.IsAny<IEnumerable<string>>())).Returns(Task.CompletedTask);
        _dialog.Setup(d => d.ShowOpenFileDialogAsync(It.IsAny<string>(), It.IsAny<string[]>())).ReturnsAsync(_importFile);
        _dialog.Setup(d => d.CreateMultiSyncProgressSession()).Returns(() => _session!);
    }

    public void Dispose()
    {
        _viewModel?.Dispose();
        try { File.Delete(_importFile); } catch (IOException) { }
    }

    private TickerListViewModel CreateViewModel(bool selectActive)
    {
        var viewModel = new TickerListViewModel(
            marketDataProvider: _market.Object,
            pythonService: new Mock<IPythonService>().Object,
            messenger: new WeakReferenceMessenger(),
            dispatcherService: new SynchronousDispatcherService(),
            watchlistManager: _lists,
            portfolioManager: null!,
            dialogService: _dialog.Object,
            tickerImportService: new TickerImportService(NullLogger<TickerImportService>.Instance),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);
        viewModel.IsAutoSyncEnabled = false;
        _session = new StubSyncSession(() => new MultiSyncProgressViewModel(viewModel));
        viewModel.RefreshNodes();
        if (selectActive)
        {
            viewModel.SelectNodeById(_active);
            Assert.Equal(_active, viewModel.SelectedWatchlist?.Id);
        }

        _viewModel = viewModel;
        return viewModel;
    }

    private void DialogReturns(AddTickerResult result)
        => _dialog.Setup(d => d.ShowAddTickerDialogAsync(It.IsAny<Guid>())).ReturnsAsync(result);

    private IReadOnlyList<string> Members(Guid profileId)
        => _lists.GetProfileById(profileId)!.Items.Select(i => i.Ticker).ToList();

    // ---- (T-a) the Bulk Import command: unchanged ----

    [Fact]
    public async Task TA_TheBulkImportCommand_AddsToTheActiveList_AsBefore()
    {
        var viewModel = CreateViewModel(selectActive: true);

        await viewModel.BulkImportCommand.ExecuteAsync(null);

        Assert.Equal(ImportedSymbols.OrderBy(s => s), Members(_active).OrderBy(s => s));
        Assert.Empty(Members(_other));
        _market.Verify(m => m.AddTickersAsync(It.Is<IEnumerable<string>>(t => t.SequenceEqual(ImportedSymbols))), Times.Once);
    }

    [Fact]
    public async Task TA_TheBulkImportCommand_WithoutAnActiveList_AddsToTheMasterListOnly()
    {
        var viewModel = CreateViewModel(selectActive: false);

        await viewModel.BulkImportCommand.ExecuteAsync(null);

        Assert.Empty(Members(_active));
        Assert.Empty(Members(_other));
        _market.Verify(m => m.AddTickersAsync(It.IsAny<IEnumerable<string>>()), Times.Once);
    }

    // ---- (T-b, T-c) the dialog, with a file ----

    [Fact]
    public async Task TB_DialogFile_WithNoList_AddsToTheMasterListOnly_EvenWhenAListIsActive()
    {
        var viewModel = CreateViewModel(selectActive: true);
        DialogReturns(new AddTickerResult(null, true, Array.Empty<Guid>(), null));

        await viewModel.AddTickerToMasterCommand.ExecuteAsync(null);

        Assert.Empty(Members(_active));
        Assert.Empty(Members(_other));
        _market.Verify(m => m.AddTickersAsync(It.Is<IEnumerable<string>>(t => t.SequenceEqual(ImportedSymbols))), Times.Once);
    }

    [Fact]
    public async Task TC_DialogFile_WithOneList_AddsToThatListOnly()
    {
        var viewModel = CreateViewModel(selectActive: true);
        DialogReturns(new AddTickerResult(null, true, new[] { _other }, null));

        await viewModel.AddTickerToMasterCommand.ExecuteAsync(null);

        Assert.Equal(ImportedSymbols.OrderBy(s => s), Members(_other).OrderBy(s => s));
        Assert.Empty(Members(_active));
    }

    // ---- the dialog, with one symbol ----

    [Fact]
    public async Task DialogSymbol_WithNoList_AddsToTheMasterListOnly_EvenWhenAListIsActive()
    {
        var viewModel = CreateViewModel(selectActive: true);
        DialogReturns(new AddTickerResult("nvda", false, Array.Empty<Guid>(), null));

        await viewModel.AddTickerToMasterCommand.ExecuteAsync(null);

        _market.Verify(m => m.AddTickerAsync("NVDA"), Times.Once);
        Assert.Empty(Members(_active));
        Assert.Empty(Members(_other));
    }

    [Fact]
    public async Task DialogSymbol_WithTheActiveListChecked_AddsToIt()
    {
        var viewModel = CreateViewModel(selectActive: true);
        DialogReturns(new AddTickerResult("NVDA", false, new[] { _active }, null));

        await viewModel.AddTickerToMasterCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "NVDA" }, Members(_active));
        Assert.Empty(Members(_other));
    }

    [Fact]
    public async Task DialogSymbol_WithTwoListsChecked_AddsToBoth()
    {
        var viewModel = CreateViewModel(selectActive: false);
        DialogReturns(new AddTickerResult("NVDA", false, new[] { _active, _other }, null));

        await viewModel.AddTickerToMasterCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "NVDA" }, Members(_active));
        Assert.Equal(new[] { "NVDA" }, Members(_other));
    }

    [Fact]
    public async Task TheDialogIsOpenedForTheActiveList_OrForAllTickersWhenNoneIsActive()
    {
        var viewModel = CreateViewModel(selectActive: true);
        var targets = new List<Guid>();
        _dialog.Setup(d => d.ShowAddTickerDialogAsync(It.IsAny<Guid>()))
            .Callback<Guid>(targets.Add)
            .ReturnsAsync(new AddTickerResult(null, false, Array.Empty<Guid>(), null));

        await viewModel.AddTickerToMasterCommand.ExecuteAsync(null);
        viewModel.SelectNodeById(TickerListViewModel.AllTickersId);
        await viewModel.AddTickerToMasterCommand.ExecuteAsync(null);

        Assert.Equal(new[] { _active, TickerListViewModel.AllTickersId }, targets);
    }
}
