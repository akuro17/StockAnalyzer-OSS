using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.TickerList;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

// Receives TickerDataRefreshedMessage on the shared static WeakReferenceMessenger.Default using
// symbol names that overlap with EditTickerNotesDialogViewModelTests (see MessengerSharedStateCollection.cs).
[Collection("MessengerSharedState")]
public class TickerListViewModelTests
{
    internal static TickerListViewModel CreateViewModel(IMarketDataProvider marketDataProvider)
        => CreateViewModel(marketDataProvider, new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService());

    internal static TickerListViewModel CreateViewModel(
        IMarketDataProvider marketDataProvider,
        StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService dispatcher,
        IMessenger? messenger = null)
    {
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        return new TickerListViewModel(
            marketDataProvider: marketDataProvider,
            pythonService: null!,
            messenger: messenger ?? WeakReferenceMessenger.Default,
            dispatcherService: dispatcher,
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);
    }

    [Fact]
    public async Task ExplicitCellEdit_PersistsOnce_ReflectsClear_ReloadsFailureAndIgnoresReboundRow()
    {
        var provider = new Mock<IMarketDataProvider>();
        var writer = provider.As<IMetadataTagWriter>();
        provider.Setup(p => p.GetMetadataAsync(It.IsAny<string>())).ReturnsAsync(TickerMetadata.Unknown);
        string? physical = "last";
        writer.Setup(w => w.ReadStoredTagAsync("AAPL")).ReturnsAsync(() => physical);
        writer.Setup(w => w.EditTagAsync("AAPL", It.IsAny<MetadataTagEdit>()))
            .Returns((string _, MetadataTagEdit edit) => Task.FromResult(physical = edit.Apply(physical)));
        using var vm = CreateViewModel(provider.Object);
        var folder = new TickerListFolderSettings { Name = "Tag proof", ChildTickers = new() { "AAPL" } };
        var category = new TickerParentCategorySettings { Name = "Test", Folders = new() { folder } };
        vm.ImportCustomTickerCategories(new[] { category });
        vm.SelectedNode = (TickerListFolderNode)vm.Groups.First(n => n.Id == category.Id).Children!.First();
        var row = Assert.Single(vm.DisplayItems);
        row.Tag = "last";
        row.NotifyTagLayoutChanged();
        writer.Verify(w => w.EditTagAsync(It.IsAny<string>(), It.IsAny<MetadataTagEdit>()), Times.Never);
        var editor = row.CaptureTagEditTarget();
        await editor.SubmitAsync(null, MetadataTagEdit.Replace("detached"));
        row.Symbol = "MSFT";
        await editor.SubmitAsync(row, MetadataTagEdit.Replace("rebound"));
        row.Symbol = "AAPL";
        await editor.SubmitAsync(row, MetadataTagEdit.Replace("ABA"));
        writer.Verify(w => w.EditTagAsync(It.IsAny<string>(), It.IsAny<MetadataTagEdit>()), Times.Never);
        editor = row.CaptureTagEditTarget();
        await editor.SubmitAsync(row, MetadataTagEdit.Remove(["LAST"], compact: true));
        Assert.Null(physical);
        Assert.Null(row.Tag);
        Assert.Empty(row.TagsList);
        writer.Verify(w => w.EditTagAsync("AAPL", It.IsAny<MetadataTagEdit>()), Times.Once);
        await row.EditTagAsync(MetadataTagEdit.Add(["one", "two"], compact: true));
        Assert.Equal("one,two", row.Tag);
        row.Tag = "uncommitted display";
        writer.Setup(w => w.EditTagAsync("AAPL", It.IsAny<MetadataTagEdit>())).ThrowsAsync(new System.IO.IOException());
        await row.EditTagAsync(MetadataTagEdit.Replace("fails"));
        Assert.Equal("one,two", row.Tag);
        writer.Verify(w => w.ReadStoredTagAsync("AAPL"), Times.Once);
        var late = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        writer.Setup(w => w.EditTagAsync("AAPL", It.IsAny<MetadataTagEdit>())).Returns(late.Task);
        var request = row.EditTagAsync(MetadataTagEdit.Replace("late"));
        row.Symbol = "MSFT";
        row.Tag = "other row";
        late.SetResult("late");
        await request;
        Assert.Equal("other row", row.Tag);
        var closingEditor = row.CaptureTagEditTarget();
        vm.StopTagEdits(); // PrepareExit runs before focus loss and before disposal.
        await closingEditor.SubmitAsync(row, MetadataTagEdit.Add(["pending on blur"]));
        writer.Verify(w => w.EditTagAsync("MSFT", It.IsAny<MetadataTagEdit>()), Times.Never);
        vm.Dispose();
        await row.EditTagAsync(MetadataTagEdit.Replace("disposed"));
        writer.Verify(w => w.EditTagAsync(It.IsAny<string>(), It.IsAny<MetadataTagEdit>()), Times.Exactly(4));
        provider.Verify(p => p.SaveMetadataAsync(It.IsAny<string>(), It.IsAny<TickerMetadata>()), Times.Never);
    }

    [Fact]
    public async Task BulkTagEdit_IssuesEveryOriginalSymbolBeforeASecondEditOrRebind()
    {
        var provider = new Mock<IMarketDataProvider>();
        var writer = provider.As<IMetadataTagWriter>();
        provider.Setup(p => p.GetMetadataAsync(It.IsAny<string>())).ReturnsAsync(TickerMetadata.Unknown);
        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var issued = new List<string>();
        writer.Setup(w => w.EditTagAsync(It.IsAny<string>(), It.IsAny<MetadataTagEdit>()))
            .Returns((string symbol, MetadataTagEdit edit) =>
            {
                string? next = edit.Apply(null);
                issued.Add(symbol + ":" + next);
                return symbol == "AAPL" ? first.Task : Task.FromResult(next);
            });
        using var vm = CreateViewModel(provider.Object);
        var folder = new TickerListFolderSettings { Name = "Two", ChildTickers = new() { "AAPL", "MSFT" } };
        var category = new TickerParentCategorySettings { Name = "Test", Folders = new() { folder } };
        vm.ImportCustomTickerCategories(new[] { category });
        vm.SelectedNode = (TickerListFolderNode)vm.Groups.First(n => n.Id == category.Id).Children!.First();
        var a = vm.DisplayItems.Single(row => row.Symbol == "AAPL");
        var b = vm.DisplayItems.Single(row => row.Symbol == "MSFT");
        var pending = vm.ApplyBulkTagEditAsync(new[] { a, b }, MetadataTagEdit.Add(["bulk"]));
        try
        {
            Assert.False(pending.IsCompleted);
            var later = b.EditTagAsync(MetadataTagEdit.Replace("later"));
            b.Symbol = "NVDA";
            b.Tag = "rebound";
            await later;
        }
        finally { first.TrySetResult("bulk"); }
        await pending;
        Assert.Equal(new[] { "AAPL:bulk", "MSFT:bulk", "MSFT:later" }, issued);
        Assert.Equal("rebound", b.Tag);
    }

    [Fact]
    public void DisplayedTag_HydrationAndLayoutNeverPersist()
    {
        var provider = new Mock<IMarketDataProvider>();
        var writer = provider.As<IMetadataTagWriter>();
        provider.Setup(p => p.GetMetadataAsync("AAPL")).ReturnsAsync(TickerMetadata.Unknown);
        using var vm = CreateViewModel(provider.Object);
        var folder = new TickerListFolderSettings { Name = "Tag proof", ChildTickers = new() { "AAPL" } };
        var category = new TickerParentCategorySettings { Name = "Test", Folders = new() { folder } };
        vm.ImportCustomTickerCategories(new[] { category });
        vm.SelectedNode = (TickerListFolderNode)vm.Groups.First(n => n.Id == category.Id).Children!.First();
        var row = Assert.Single(vm.DisplayItems);
        row.NotifyTagLayoutChanged();
        row.ApplyStoredMetadata(TickerMetadata.Unknown with { Tag = "stored" });
        row.NotifyTagLayoutChanged();
        row.Tag = null; // Display reflection, not an edit.
        vm.Dispose();
        row.NotifyTagLayoutChanged();
        writer.Verify(w => w.EditTagAsync(It.IsAny<string>(), It.IsAny<MetadataTagEdit>()), Times.Never);
        provider.Verify(p => p.SaveMetadataAsync(It.IsAny<string>(), It.IsAny<TickerMetadata>()), Times.Never);
    }

    [Fact]
    public void Receive_TickerDataRefreshedMessage_ForSymbolInWatchlist_RefreshesRowFromProvider()
    {
        // Arrange: the provider now returns fresher/truncated data than the row currently shows
        // (simulating a History-tab delete that removed the row's previously-cached latest candle).
        var refreshedCandle = new CandleData(new DateTime(2024, 1, 2), 150m, 155m, 148m, 152m, 5_000_000);
        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetTickersDataAsync("AAPL", TimeFrame.D1))
            .ReturnsAsync(new List<CandleData> { refreshedCandle });

        var vm = CreateViewModel(mockProvider.Object);
        var item = new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d);
        vm.DisplayItems.Add(item);

        try
        {
            // Act: send exactly as EditTickerNotesDialogViewModel does after a confirmed delete.
            WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage("AAPL"));

            // Assert: the watchlist row no longer shows the stale (pre-delete) values.
            Assert.Equal(152m, item.Close);
            Assert.Equal(5_000_000L, item.Volume);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void Receive_TickerDataRefreshedMessage_ChangeIsMeasuredFromPreviousClose_NotFromOpen()
    {
        // Arrange: previous close 100; the latest bar gaps up to 110 and closes at 105 (a red candle that is still above the previous close).
        // The provider returns the bars out of order on purpose: the row must still use the chronologically previous bar.
        var previousBar = new CandleData(new DateTime(2024, 1, 2), 99m, 101m, 98m, 100m, 1_000_000);
        var latestBar = new CandleData(new DateTime(2024, 1, 3), 110m, 112m, 104m, 105m, 2_000_000);
        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetTickersDataAsync("AAPL", TimeFrame.D1))
            .ReturnsAsync(new List<CandleData> { latestBar, previousBar });

        var vm = CreateViewModel(mockProvider.Object);
        var item = new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d);
        vm.DisplayItems.Add(item);

        try
        {
            // Act
            WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage("AAPL"));

            // Assert
            Assert.Equal(105m, item.Close);
            Assert.Equal(5m, item.Change);
            Assert.Equal(5d, item.ChangePercent);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void Receive_TickerDataRefreshedMessage_SingleBar_ChangeIsZero()
    {
        var onlyBar = new CandleData(new DateTime(2024, 1, 2), 150m, 155m, 148m, 152m, 5_000_000);
        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetTickersDataAsync("AAPL", TimeFrame.D1))
            .ReturnsAsync(new List<CandleData> { onlyBar });

        var vm = CreateViewModel(mockProvider.Object);
        var item = new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 3d, change: 7m);
        vm.DisplayItems.Add(item);

        try
        {
            WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage("AAPL"));

            Assert.Equal(152m, item.Close);
            Assert.Equal(0m, item.Change);
            Assert.Equal(0d, item.ChangePercent);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void Receive_TickerDataRefreshedMessage_ProviderReturnsEmpty_ClearsStaleRowValues()
    {
        // Arrange: simulates deleting a ticker's *entire* history from the History tab —
        // the provider now has no rows left for this symbol at all.
        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetTickersDataAsync("AAPL", TimeFrame.D1))
            .ReturnsAsync(new List<CandleData>());

        var vm = CreateViewModel(mockProvider.Object);
        var item = new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d);
        item.LastUpdatedUtc = DateTimeOffset.UtcNow;
        vm.DisplayItems.Add(item);

        try
        {
            // Act
            WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage("AAPL"));

            // Assert: the row must not keep showing the now-deleted data.
            Assert.Equal(0m, item.Open);
            Assert.Equal(0m, item.High);
            Assert.Equal(0m, item.Low);
            Assert.Equal(0m, item.Close);
            Assert.Equal(0L, item.Volume);
            Assert.Equal(0m, item.Change);
            Assert.Equal(0d, item.ChangePercent);
            Assert.Null(item.LastUpdatedUtc);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void Receive_TickerDataRefreshedMessage_ForSymbolNotInWatchlist_DoesNotCallProvider()
    {
        var mockProvider = new Mock<IMarketDataProvider>();
        var vm = CreateViewModel(mockProvider.Object);
        var item = new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d);
        vm.DisplayItems.Add(item);

        try
        {
            WeakReferenceMessenger.Default.Send(new TickerDataRefreshedMessage("MSFT"));

            mockProvider.Verify(p => p.GetTickersDataAsync(It.IsAny<string>(), It.IsAny<TimeFrame>()), Times.Never);
            Assert.Equal(10.5m, item.Close); // untouched
        }
        finally
        {
            vm.Dispose();
        }
    }

    // Regression test (sa_minimal_fix / sa_constraint_check): ReminderCellControl used to resolve
    // IDialogService itself via App.Current.Services.GetService<T>() - a service-locator pattern
    // prohibited by SA_ARCHITECTURE_RULES.md §2. It now sends OpenReminderDialogRequestedMessage
    // instead, handled here where IDialogService is properly constructor-injected.
    [Fact]
    public async Task Receive_OpenReminderDialogRequestedMessage_OpensDialogForTheMessagesTicker_NotSelectedItem()
    {
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var mockDialogService = new Mock<IDialogService>();
        var dialogOpenedTcs = new TaskCompletionSource<string>();
        mockDialogService
            .Setup(d => d.ShowEditTickerNotesDialogAsync(
                It.IsAny<string>(), It.IsAny<decimal?>(), It.IsAny<decimal?>(), It.IsAny<decimal?>(),
                It.IsAny<decimal?>(), It.IsAny<decimal?>(), It.IsAny<decimal?>(), It.IsAny<string?>(),
                It.IsAny<Action?>()))
            .Callback<string, decimal?, decimal?, decimal?, decimal?, decimal?, decimal?, string?, Action?>(
                (ticker, _, _, _, _, _, _, _, _) => dialogOpenedTcs.TrySetResult(ticker))
            .ReturnsAsync(true);

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        // Two rows are present, but SelectedItem is deliberately left on AAPL while the message asks
        // to open MSFT's Reminder - this is exactly the scenario the old SelectedItem-based command
        // handled wrong (or App.Current.Services bypassed the ViewModel for entirely).
        var aapl = new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d);
        var msft = new WatchlistItemViewModel("MSFT", "Microsoft Corp.", sector: "", industry: "", open: 20m, high: 21m, low: 19m, close: 20.5m, volume: 2000L, changePercent: 0d);
        vm.DisplayItems.Add(aapl);
        vm.DisplayItems.Add(msft);
        vm.SelectedItem = aapl;

        try
        {
            WeakReferenceMessenger.Default.Send(new OpenReminderDialogRequestedMessage("MSFT"));

            var openedTicker = await Task.WhenAny(dialogOpenedTcs.Task, Task.Delay(2000)) == dialogOpenedTcs.Task
                ? await dialogOpenedTcs.Task
                : null;
            Assert.Equal("MSFT", openedTicker);
        }
        finally
        {
            vm.Dispose();
        }
    }

    // The Ticker Dashboard saves under the ticker it SHOWS, which can differ from the row that opened it (typed
    // symbol, or Sync following the chart). The row's callback must therefore only re-read the row's own ticker.
    [Fact]
    public void DashboardResult_NeverWritesIntoTheTickerOfTheRowThatOpenedIt()
    {
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var mockDialogService = new Mock<IDialogService>();
        Action? onSave = null;
        mockDialogService
            .Setup(d => d.ShowEditTickerNotesDialogAsync(
                It.IsAny<string>(), It.IsAny<decimal?>(), It.IsAny<decimal?>(), It.IsAny<decimal?>(),
                It.IsAny<decimal?>(), It.IsAny<decimal?>(), It.IsAny<decimal?>(), It.IsAny<string?>(),
                It.IsAny<Action?>()))
            .Callback<string, decimal?, decimal?, decimal?, decimal?, decimal?, decimal?, string?, Action?>(
                (_, _, _, _, _, _, _, _, callback) => onSave = callback)
            .ReturnsAsync(true);

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        var repository = StockAnalyzer.Core.Services.UserStrategyMetadataRepository.Instance;
        var ticker = "DASHCB" + Guid.NewGuid().ToString("N");
        repository.SaveStrategy(ticker, 100m, 120m, 90m, null, null, null, "note", isLong: true, reminder: "mine");
        var row = new WatchlistItemViewModel(ticker, ticker, sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d);
        vm.DisplayItems.Add(row);

        try
        {
            WeakReferenceMessenger.Default.Send(new OpenReminderDialogRequestedMessage(ticker));
            Assert.NotNull(onSave);

            // The dashboard saved while it showed another ticker: the row hears only that it saved.
            onSave!();

            var stored = repository.GetStrategy(ticker)!;
            Assert.Equal(100m, stored.Long);
            Assert.Equal("mine", stored.Reminder);
            Assert.True(stored.IsLong);
            Assert.Equal(100m, row.Long);

            // The dashboard saved the row's own ticker: the row shows what was stored, with its notifications.
            repository.SaveStrategy(ticker, 150m, 120m, 90m, null, null, null, "note", isLong: false, reminder: "new");
            var raised = new List<string?>();
            row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            onSave!();

            Assert.Equal(150m, row.Long);
            Assert.Equal("new", row.Reminder);
            Assert.False(row.IsLong);
            Assert.False(repository.GetStrategy(ticker)!.IsLong);
            Assert.Contains(nameof(WatchlistItemViewModel.DisplayLong), raised);
            Assert.Contains(nameof(WatchlistItemViewModel.ToolTipIsLong), raised);
        }
        finally
        {
            vm.Dispose();
        }
    }

    // StrategyChanged names a ticker with '.' written '-', while a row keeps the spelling of its list.
    [Theory]
    [InlineData('.')]
    [InlineData('-')]
    public void StrategySave_ReloadsEveryRowThatSpellsTheSameTicker(char savedSeparator)
    {
        var stem = "DOT" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        var watchlist = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "JP", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem>
            {
                new(stem + ".T", DateTimeOffset.UtcNow),
                new(stem + "X.T", DateTimeOffset.UtcNow),
            });
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles())
            .Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlist });

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            vm.SelectedNode = vm.Groups.First(n => n.Id == TickerListViewModel.WatchlistsCategoryId);
            var row = vm.DisplayItems.Single(i => i.Symbol == stem + ".T");
            var other = vm.DisplayItems.Single(i => i.Symbol == stem + "X.T");

            StockAnalyzer.Core.Services.UserStrategyMetadataRepository.Instance.SaveStrategy(
                stem.ToLowerInvariant() + savedSeparator + "T", 150m, null, null, null, null, null, null);

            Assert.Equal(150m, row.Long);
            Assert.Null(other.Long);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void SelectingWatchlistsCategoryNode_AggregatesChildTickers_DeduplicatedBySymbolAndSorted()
    {
        // Arrange: two watchlists sharing one overlapping ticker (AAPL), each with a unique ticker too.
        var watchlistA = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Tech", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem>
            {
                new("MSFT", DateTimeOffset.UtcNow),
                new("AAPL", DateTimeOffset.UtcNow),
            });
        var watchlistB = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Growth", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 255, 0), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem>
            {
                new("aapl", DateTimeOffset.UtcNow), // Same symbol as watchlistA, different case.
                new("GOOGL", DateTimeOffset.UtcNow),
            });

        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles())
            .Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlistA, watchlistB });

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var watchlistsCategory = vm.Groups.First(n => n.Id == TickerListViewModel.WatchlistsCategoryId);

            // Act
            vm.SelectedNode = watchlistsCategory;

            // Assert: union of both watchlists' tickers, de-duplicated by Symbol (case-insensitive), sorted like other nodes.
            Assert.Equal(new List<string> { "AAPL", "GOOGL", "MSFT" }, vm.DisplayItems.Select(i => i.Symbol).ToList());
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void Groups_SeededWithThreeSystemCategories_DefaultingToAllTicker()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);

        try
        {
            Assert.IsType<AllTickersNode>(vm.Groups.First(n => n.Id == TickerListViewModel.AllTickersId));
            Assert.IsType<CategoryNode>(vm.Groups.First(n => n.Id == TickerListViewModel.WatchlistsCategoryId));
            Assert.IsType<CategoryNode>(vm.Groups.First(n => n.Id == TickerListViewModel.PortfoliosCategoryId));
            Assert.Equal(TickerListViewModel.AllTickersId, vm.SelectedNode?.Id);
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>Selecting the parent category aggregates across every list folder nested under it
    /// (mirrors how selecting the fixed Watchlists/Portfolios category aggregates its children) -
    /// the parent category itself never holds tickers directly.</summary>
    [Fact]
    public void SelectingCustomParentCategory_AggregatesTickersAcrossAllItsListFolders()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);

        try
        {
            var folderA = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings
            {
                Name = "Folder A",
                ChildTickers = new List<string> { "GOOGL" },
            };
            var folderB = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings
            {
                Name = "Folder B",
                ChildTickers = new List<string> { "MSFT" },
            };
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings
            {
                Name = "My Sector",
                Folders = new List<StockAnalyzer.Core.Models.Settings.TickerListFolderSettings> { folderA, folderB },
            };
            vm.ImportCustomTickerCategories(new[] { customCategory });

            // Act: select the parent category, not either folder itself.
            vm.SelectedNode = vm.Groups.First(n => n.Id == customCategory.Id);

            // Assert: union across both list folders.
            Assert.Equal(new List<string> { "GOOGL", "MSFT" }, vm.DisplayItems.Select(i => i.Symbol).ToList());
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>Regression test (SAで修正): a FilterNode added directly under a CustomCategoryNode
    /// (via that node's own "Add Filter" menu item) used to send GetTickersForNode(CustomCategoryNode)
    /// into infinite mutual recursion with GetTickersForNode(FilterNode) -&gt; FindParentNode
    /// (StackOverflowException), because the aggregation unioned every Children entry with no type
    /// filter. It must now aggregate only the TickerListFolderNode children, ignoring any sibling
    /// FilterNode entirely when the parent category itself is selected.</summary>
    [Fact]
    public void SelectingCustomParentCategory_WithADirectFilterNodeSibling_DoesNotRecurseInfinitely()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);

        try
        {
            var folder = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings
            {
                Name = "My List",
                ChildTickers = new List<string> { "GOOGL" },
            };
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings
            {
                Name = "My Sector",
                Folders = new List<StockAnalyzer.Core.Models.Settings.TickerListFolderSettings> { folder },
            };
            vm.ImportCustomTickerCategories(new[] { customCategory });

            var categoryNode = (CustomCategoryNode)vm.Groups.First(n => n.Id == customCategory.Id);

            // Mirrors what AddFilterCommand does: a FilterNode becomes a direct sibling of the
            // TickerListFolderNode entries under the same CustomCategoryNode.
            var filterSettings = new StockAnalyzer.Core.Models.Settings.FilterSettings
            {
                Name = "My Filter",
                ParentId = categoryNode.Id,
            };
            categoryNode.Children!.Add(new FilterNode(filterSettings));

            // Act: selecting the parent category must not stack-overflow, and must still resolve
            // the list folder's ticker, ignoring the sibling FilterNode.
            vm.SelectedNode = categoryNode;

            Assert.Equal(new List<string> { "GOOGL" }, vm.DisplayItems.Select(i => i.Symbol).ToList());
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>Regression test (SAで修正): BulkRemove() used to resolve its removal target
    /// exclusively via SelectedWatchlist (WatchlistNode/PortfolioNode only), so it silently did
    /// nothing when a TickerListFolderNode was selected - "Remove from list" was a dead button for
    /// custom category list folders.</summary>
    [Fact]
    public void BulkRemoveCommand_OnListFolder_RemovesCheckedTickerFromFolderAndDisplayItems()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);

        try
        {
            var folder = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings
            {
                Name = "My List",
                ChildTickers = new List<string> { "AAPL", "MSFT" },
            };
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings
            {
                Name = "My Sector",
                Folders = new List<StockAnalyzer.Core.Models.Settings.TickerListFolderSettings> { folder },
            };
            vm.ImportCustomTickerCategories(new[] { customCategory });
            var folderNode = (TickerListFolderNode)vm.Groups
                .First(n => n.Id == customCategory.Id).Children!.First();
            vm.SelectedNode = folderNode;

            var aapl = vm.DisplayItems.Single(i => i.Symbol == "AAPL");
            aapl.IsChecked = true;

            vm.BulkRemoveCommand.Execute(null);

            Assert.Equal(new[] { "MSFT" }, folder.ChildTickers);
            Assert.DoesNotContain(vm.DisplayItems, i => i.Symbol == "AAPL");
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>Regression test (SAで修正): DeleteFromMasterList() cascaded to
    /// IWatchlistManager.RemoveTickersFromAllProfiles() but never purged a deleted ticker from any
    /// custom category list folder's ChildTickers, leaving a ghost entry that kept showing in that
    /// folder's view after the ticker no longer existed in the master registry.</summary>
    [Fact]
    public async Task DeleteFromMasterListCommand_CascadesToCustomCategoryListFolders()
    {
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        var mockMarketDataProvider = new Mock<IMarketDataProvider>();
        mockMarketDataProvider.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(new List<string>());
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: mockMarketDataProvider.Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var folder = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings
            {
                Name = "My List",
                ChildTickers = new List<string> { "AAPL", "MSFT" },
            };
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings
            {
                Name = "My Sector",
                Folders = new List<StockAnalyzer.Core.Models.Settings.TickerListFolderSettings> { folder },
            };
            vm.ImportCustomTickerCategories(new[] { customCategory });

            var aapl = new WatchlistItemViewModel("AAPL", "Apple Inc.", "", "", 0, 0, 0, 0, 0, 0) { IsChecked = true };
            vm.DisplayItems.Add(aapl);

            await vm.DeleteFromMasterListCommand.ExecuteAsync(null);

            Assert.Equal(new[] { "MSFT" }, folder.ChildTickers);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task AddCustomCategoryCommand_PromptedName_AddsCategoryAndSelectsIt()
    {
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowInputAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync("My Sector");
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            await vm.AddCustomCategoryCommand.ExecuteAsync(null);

            var added = vm.Groups.OfType<CustomCategoryNode>().Single();
            Assert.Equal("My Sector", added.DisplayName);
            Assert.IsType<CustomCategoryNode>(vm.SelectedNode);
            Assert.Equal(added.Id, vm.SelectedNode?.Id);
            Assert.Single(vm.ExportCustomTickerCategories());
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>Only a <see cref="CustomCategoryNode"/> can ever be passed to this command - the 3
    /// fixed system categories (All Ticker/Watchlist/Portfolio) are never that type, so the
    /// "system categories cannot be renamed" rule is now enforced at compile time by the command's
    /// parameter type rather than a runtime IsSystem guard. This covers the remaining runtime guard:
    /// a null parameter (e.g. no TreeView selection) must not prompt for a name.</summary>
    [Fact]
    public async Task RenameCustomCategoryCommand_NullParameter_IsNoOp()
    {
        var mockDialogService = new Mock<IDialogService>();
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            await vm.RenameCustomCategoryCommand.ExecuteAsync(null);

            mockDialogService.Verify(d => d.ShowInputAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>Proves the fix at the heart of this sa_improve round: renaming (via the context menu
    /// on the CustomCategoryNode itself, now that custom categories live directly in Groups instead
    /// of the removed left-column ListBox) updates the actual TreeView node's DisplayName in place,
    /// not just a detached ParentCategories entry.</summary>
    [Fact]
    public async Task RenameCustomCategoryCommand_UpdatesTheCorrespondingGroupsNode()
    {
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowInputAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync("Renamed");
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings { Name = "My Sector" };
            vm.ImportCustomTickerCategories(new[] { customCategory });
            var categoryNode = (CustomCategoryNode)vm.Groups.First(n => n.Id == customCategory.Id);

            await vm.RenameCustomCategoryCommand.ExecuteAsync(categoryNode);

            Assert.Equal("Renamed", categoryNode.DisplayName);
            Assert.Equal("Renamed", ((CustomCategoryNode)vm.Groups.First(n => n.Id == customCategory.Id)).DisplayName);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task DeleteCustomCategoryCommand_WhenCurrentlySelected_FallsBackToAllTicker()
    {
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings { Name = "My Sector" };
            vm.ImportCustomTickerCategories(new[] { customCategory });
            var categoryNode = (CustomCategoryNode)vm.Groups.First(n => n.Id == customCategory.Id);
            vm.SelectedNode = categoryNode;

            await vm.DeleteCustomCategoryCommand.ExecuteAsync(categoryNode);

            Assert.Empty(vm.Groups.OfType<CustomCategoryNode>());
            Assert.Equal(TickerListViewModel.AllTickersId, vm.SelectedNode?.Id);
            Assert.Empty(vm.ExportCustomTickerCategories());
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>Regression test (sa_minimal_fix / sa_constraint_check): deleting a category removes
    /// every one of its list folders too, not just the category node itself. The old wasSelected
    /// check in DeleteCustomCategoryAsync only compared SelectedNode against the category's own Id,
    /// so selecting one of its list folders (not the category) and then deleting the category left
    /// SelectedNode pointing at a node no longer present in Groups, with DisplayItems still showing
    /// that now-deleted folder's stale contents.</summary>
    [Fact]
    public async Task DeleteCustomCategoryCommand_WhenAListFolderUnderItIsSelected_FallsBackToAllTicker()
    {
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var folder = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings { Name = "Semis" };
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings
            {
                Name = "My Sector",
                Folders = new List<StockAnalyzer.Core.Models.Settings.TickerListFolderSettings> { folder },
            };
            vm.ImportCustomTickerCategories(new[] { customCategory });
            var categoryNode = (CustomCategoryNode)vm.Groups.First(n => n.Id == customCategory.Id);
            var folderNode = categoryNode.Children!.OfType<TickerListFolderNode>().First(n => n.Id == folder.Id);

            // The list folder - not the category itself - is the current selection.
            vm.SelectedNode = folderNode;

            await vm.DeleteCustomCategoryCommand.ExecuteAsync(categoryNode);

            Assert.Empty(vm.Groups.OfType<CustomCategoryNode>());
            Assert.Equal(TickerListViewModel.AllTickersId, vm.SelectedNode?.Id);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void AssignSelectedTickersToCustomCategoryCommand_AddsCheckedTickers_DeduplicatedCaseInsensitively()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);

        try
        {
            var folder = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings
            {
                Name = "My List",
                ChildTickers = new List<string> { "aapl" }, // already present, different case
            };
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings
            {
                Name = "My Sector",
                Folders = new List<StockAnalyzer.Core.Models.Settings.TickerListFolderSettings> { folder },
            };
            vm.ImportCustomTickerCategories(new[] { customCategory });
            var folderEntry = vm.AssignableCategoryGroups.Single().Folders.Single(f => f.FolderId == folder.Id);

            var aapl = new WatchlistItemViewModel("AAPL", "Apple Inc.", "", "", 0, 0, 0, 0, 0, 0) { IsChecked = true };
            var msft = new WatchlistItemViewModel("MSFT", "Microsoft Corp.", "", "", 0, 0, 0, 0, 0, 0) { IsChecked = true };
            vm.DisplayItems.Add(aapl);
            vm.DisplayItems.Add(msft);

            vm.AssignSelectedTickersToCustomCategoryCommand.Execute(folderEntry);

            var exportedFolder = vm.ExportCustomTickerCategories().Single().Folders.Single();
            Assert.Equal(new[] { "aapl", "MSFT" }, exportedFolder.ChildTickers); // AAPL not duplicated
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>A parent category is a pure grouping container and can never directly hold tickers -
    /// only its list folders can - so it must never appear as a valid "Add To Custom Category"
    /// target itself, no matter how many list folders it has. It appears only as the nested
    /// submenu's group header (<see cref="TickerAssignableCategoryGroup.CategoryName"/>).</summary>
    [Fact]
    public void AssignableCategoryGroups_NeverListsAParentCategorysOwnIdAsAFolder()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);

        try
        {
            var folder = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings { Name = "My List" };
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings
            {
                Name = "My Sector",
                Folders = new List<StockAnalyzer.Core.Models.Settings.TickerListFolderSettings> { folder },
            };
            vm.ImportCustomTickerCategories(new[] { customCategory });

            var group = Assert.Single(vm.AssignableCategoryGroups);
            Assert.Equal("My Sector", group.CategoryName);
            Assert.DoesNotContain(group.Folders, f => f.FolderId == customCategory.Id);
            Assert.Contains(group.Folders, f => f.FolderId == folder.Id);
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>A parent category with zero list folders has nothing valid to assign into, so it
    /// must not appear as a dead-end (empty) submenu entry.</summary>
    [Fact]
    public void AssignableCategoryGroups_ExcludesParentCategoriesWithNoListFolders()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);

        try
        {
            var emptyCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings { Name = "Empty Sector" };
            vm.ImportCustomTickerCategories(new[] { emptyCategory });

            Assert.Empty(vm.AssignableCategoryGroups);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task CreateListFolderCommand_PromptedName_AddsFolderUnderParentAndSelectsIt()
    {
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowInputAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync("My List");
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings { Name = "My Sector" };
            vm.ImportCustomTickerCategories(new[] { customCategory });
            var categoryNode = (CustomCategoryNode)vm.Groups.First(n => n.Id == customCategory.Id);

            await vm.CreateListFolderCommand.ExecuteAsync(categoryNode);

            var folderNode = Assert.IsType<TickerListFolderNode>(Assert.Single(categoryNode.Children!));
            Assert.Equal("My List", folderNode.DisplayName);
            Assert.Equal(folderNode.Id, vm.SelectedNode?.Id);
            Assert.Single(vm.ExportCustomTickerCategories().Single().Folders);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task RenameListFolderCommand_UpdatesTheCorrespondingNode()
    {
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowInputAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync("Renamed");
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var folder = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings { Name = "My List" };
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings
            {
                Name = "My Sector",
                Folders = new List<StockAnalyzer.Core.Models.Settings.TickerListFolderSettings> { folder },
            };
            vm.ImportCustomTickerCategories(new[] { customCategory });
            var categoryNode = (CustomCategoryNode)vm.Groups.First(n => n.Id == customCategory.Id);
            var folderNode = (TickerListFolderNode)categoryNode.Children!.First();

            await vm.RenameListFolderCommand.ExecuteAsync(folderNode);

            Assert.Equal("Renamed", folderNode.DisplayName);
            Assert.Equal("Renamed", vm.ExportCustomTickerCategories().Single().Folders.Single().Name);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task DeleteListFolderCommand_RemovesTheFolder_LeavingTheParentCategoryIntact()
    {
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var folder = new StockAnalyzer.Core.Models.Settings.TickerListFolderSettings { Name = "My List" };
            var customCategory = new StockAnalyzer.Core.Models.Settings.TickerParentCategorySettings
            {
                Name = "My Sector",
                Folders = new List<StockAnalyzer.Core.Models.Settings.TickerListFolderSettings> { folder },
            };
            vm.ImportCustomTickerCategories(new[] { customCategory });
            var categoryNode = (CustomCategoryNode)vm.Groups.First(n => n.Id == customCategory.Id);
            var folderNode = (TickerListFolderNode)categoryNode.Children!.First();
            vm.SelectedNode = folderNode;

            await vm.DeleteListFolderCommand.ExecuteAsync(folderNode);

            Assert.Empty(categoryNode.Children!);
            Assert.Empty(vm.ExportCustomTickerCategories().Single().Folders);
            Assert.NotNull(vm.Groups.FirstOrDefault(n => n.Id == customCategory.Id)); // parent category still exists
        }
        finally
        {
            vm.Dispose();
        }
    }

    private sealed class FakeScreenerTemplateEvaluator : StockAnalyzer.Core.Services.Screener.IScreenerTemplateEvaluator
    {
        private readonly HashSet<string> _matches;
        public FakeScreenerTemplateEvaluator(HashSet<string> matches) => _matches = matches;

        // Synchronously-completed task: the awaiting caller (TickerListViewModel.
        // EvaluateScreenerTemplateFilterAsync) resumes on the same call stack, so setting
        // SelectedScreenerTemplate from a test observes the resulting ApplyFilter() synchronously.
        public int PlainCalls { get; private set; }

        public int SideFrameCalls { get; private set; }

        public Task<HashSet<string>> EvaluateAsync(
            IReadOnlyList<string> symbols,
            StockAnalyzer.Core.Models.Templates.ScreenerIndicatorTemplate template,
            TimeFrame timeFrame,
            IProgress<int>? progress,
            CancellationToken ct)
        {
            PlainCalls++;
            return Task.FromResult(_matches);
        }

        public Task<HashSet<string>> EvaluateWithSideFramesAsync(
            IReadOnlyList<string> symbols,
            StockAnalyzer.Core.Models.Templates.ScreenerIndicatorTemplate template,
            StockAnalyzer.Core.Services.Screener.ScreenerBarSelection selection,
            IProgress<int>? progress,
            CancellationToken ct)
        {
            SideFrameCalls++;
            return Task.FromResult(_matches);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScreenerTemplateFilter_RefusalPreservesAppliedSelectionUnlessSuperseded(bool superseded)
    {
        var queue = new TestHelpers.QueuedDispatcherService();
        var evaluator = new FakeScreenerTemplateEvaluator(new HashSet<string> { "AAA" });
        var toast = new Mock<IToastNotificationService>();
        var watchlists = new Mock<IWatchlistManager>();
        watchlists.Setup(m => m.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        using var vm = new TickerListViewModel(null!, null!, new WeakReferenceMessenger(), queue, watchlists.Object,
            null!, null!, null!, new MockChartSettingsManager(), NullLogger<TickerListViewModel>.Instance,
            screenerTemplateEvaluator: evaluator, toastService: toast.Object);
        queue.RunAll();
        var previous = new ScreenerIndicatorTemplate { Id = Guid.NewGuid(), Name = "Daily" };
        var pair = new ScreenerIndicatorTemplate { Id = Guid.NewGuid(), Name = "Weekly" };
        pair.SetEntries(new[]
        {
            new StockAnalyzer.Core.Models.Screener.ScreenerIndicatorEntry
            {
                IsEnabled = true,
                LeftHand = new StockAnalyzer.Core.Models.Screener.ScreenerIndicatorSideConfig
                {
                    IndicatorType = IndicatorType.Correlation, TimeFrame = TimeFrame.W1,
                    Parameters = new Dictionary<string, object> { ["ComparisonSymbol"] = "SPY" }
                }
            }
        });
        vm.SelectedScreenerTemplate = previous;
        vm.SelectedScreenerTemplate = pair;
        if (superseded) vm.SelectedScreenerTemplate = vm.ScreenerTemplateOff;
        queue.RunAll();

        Assert.Same(superseded ? vm.ScreenerTemplateOff : previous, vm.SelectedScreenerTemplate);
        Assert.False(vm.IsEvaluatingScreenerTemplateFilter);
        Assert.Equal(1, evaluator.PlainCalls);
        Assert.Equal(0, evaluator.SideFrameCalls);
        toast.Verify(t => t.ShowNotification(It.Is<string>(message => !string.IsNullOrWhiteSpace(message))),
            superseded ? Times.Never() : Times.Once());
    }

    // A template whose enabled entries read daily bars only keeps the plain evaluation; one with a weekly or monthly side is evaluated with every side on its own frame.
    [Theory]
    [InlineData(TimeFrame.D1, 1, 0)]
    [InlineData(TimeFrame.W1, 0, 1)]
    [InlineData(TimeFrame.MN1, 0, 1)]
    public void ScreenerTemplateFilter_RoutesATemplateByTheFramesOfItsSides(TimeFrame frame, int plainCalls, int sideFrameCalls)
    {
        var watchlist = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Tech", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem> { new("AAPL", DateTimeOffset.UtcNow) });
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles())
            .Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlist });
        var fakeEvaluator = new FakeScreenerTemplateEvaluator(new HashSet<string> { "AAPL" });
        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance,
            templateService: null,
            screenerTemplateEvaluator: fakeEvaluator);

        try
        {
            vm.SelectedNode = vm.Groups.First(n => n.Id == TickerListViewModel.WatchlistsCategoryId).Children!.First();
            var template = new StockAnalyzer.Core.Models.Templates.ScreenerIndicatorTemplate { Name = "T" };
            template.SetEntries(new[]
            {
                new StockAnalyzer.Core.Models.Screener.ScreenerIndicatorEntry
                {
                    LeftHand = new StockAnalyzer.Core.Models.Screener.ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.Price, OutputName = "Close", TimeFrame = frame },
                },
            });

            vm.SelectedScreenerTemplate = template;

            Assert.Equal(plainCalls, fakeEvaluator.PlainCalls);
            Assert.Equal(sideFrameCalls, fakeEvaluator.SideFrameCalls);
            Assert.Equal(new List<string> { "AAPL" }, vm.DisplayItems.Select(i => i.Symbol).ToList());
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void ScreenerTemplateFilter_CombinesWithCategorySelection_AsIntersection()
    {
        var watchlist = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Tech", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem>
            {
                new("AAPL", DateTimeOffset.UtcNow),
                new("MSFT", DateTimeOffset.UtcNow),
                new("GOOGL", DateTimeOffset.UtcNow),
            });

        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles())
            .Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlist });

        var fakeEvaluator = new FakeScreenerTemplateEvaluator(new HashSet<string> { "AAPL", "MSFT" });

        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetAvailableTickersAsync())
            .ReturnsAsync((IReadOnlyList<string>)new List<string> { "AAPL", "MSFT", "GOOGL" });

        var vm = new TickerListViewModel(
            marketDataProvider: mockProvider.Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance,
            templateService: null,
            screenerTemplateEvaluator: fakeEvaluator);

        try
        {
            var watchlistNode = vm.Groups
                .First(n => n.Id == TickerListViewModel.WatchlistsCategoryId).Children!.First();
            vm.SelectedNode = watchlistNode; // DisplayItems = AAPL, GOOGL, MSFT

            // Act: Screener Template filter narrows to its matches, intersected with the active category.
            var template = new StockAnalyzer.Core.Models.Templates.ScreenerIndicatorTemplate { Name = "My Template" };
            vm.SelectedScreenerTemplate = template;
            Assert.Equal(new List<string> { "AAPL", "MSFT" }, vm.DisplayItems.Select(i => i.Symbol).ToList());
            Assert.False(vm.IsEvaluatingScreenerTemplateFilter);

            // Act: turning the Screener Template filter off (back to null) restores the full category scope.
            vm.SelectedScreenerTemplate = null;
            Assert.Equal(new List<string> { "AAPL", "GOOGL", "MSFT" }, vm.DisplayItems.Select(i => i.Symbol).ToList());
        }
        finally
        {
            vm.Dispose();
        }
    }

    // The ctor's fire-and-forget RefreshExistingTagsAsync posts its callback (which rewrites the tag map,
    // ExistingTags and the filter's suggestion list) on a background thread through the synchronous
    // dispatcher double, while production runs that callback and every read/write of that state on the
    // single UI thread. Route such reads and writes through the double's gate so the test keeps that
    // guarantee instead of racing the rebuild.
    private static void SetFilterText(TickerListViewModel vm, StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService dispatcher, string text)
        => dispatcher.Run(() => vm.TickerTagFilter.FilterText = text);

    [Fact]
    public void TickerTagFilter_FilterText_MatchesTickerSymbolSubstring_AndAppliesAsFilter()
    {
        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetAvailableTickersAsync())
            .ReturnsAsync((IReadOnlyList<string>)new List<string> { "AAPL", "MSFT", "GOOGL" });
        mockProvider.Setup(p => p.GetMetadataAsync(It.IsAny<string>()))
            .ReturnsAsync(TickerMetadata.Unknown);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = CreateViewModel(mockProvider.Object, dispatcher);

        try
        {
            // Act: substring "GOOG" only matches the GOOGL symbol.
            SetFilterText(vm, dispatcher, "GOOG");
            Assert.Equal(new List<string> { "GOOGL" }, vm.DisplayItems.Select(i => i.Symbol).ToList());

            // Act: clearing the filter text restores the full All-Tickers scope.
            SetFilterText(vm, dispatcher, "");
            Assert.Equal(new List<string> { "AAPL", "GOOGL", "MSFT" }, vm.DisplayItems.Select(i => i.Symbol).ToList());
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task TickerTagFilter_FilterText_MatchesRegisteredTagSubstring_AndAppliesAsFilter()
    {
        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetAvailableTickersAsync())
            .ReturnsAsync((IReadOnlyList<string>)new List<string> { "AAPL", "MSFT", "GOOGL" });
        mockProvider.Setup(p => p.GetMetadataAsync("AAPL"))
            .ReturnsAsync(TickerMetadata.Unknown with { Tag = "Growth,Tech" });
        mockProvider.Setup(p => p.GetMetadataAsync("MSFT"))
            .ReturnsAsync(TickerMetadata.Unknown with { Tag = "Value" });
        mockProvider.Setup(p => p.GetMetadataAsync("GOOGL"))
            .ReturnsAsync(TickerMetadata.Unknown);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = CreateViewModel(mockProvider.Object, dispatcher);

        try
        {
            // RefreshExistingTagsAsync (which populates the tag map ApplyTickerTagFilter reads) runs
            // via Task.Run in production code (fire-and-forget from the ctor's ApplyPendingTickers), so
            // it is not guaranteed complete synchronously after construction even with
            // SynchronousDispatcherService. Await it explicitly for a deterministic test.
            await vm.RefreshExistingTagsAsync();

            // Act: substring "grow" (case-insensitive) matches AAPL's "Growth" tag only.
            SetFilterText(vm, dispatcher, "grow");
            Assert.Equal(new List<string> { "AAPL" }, vm.DisplayItems.Select(i => i.Symbol).ToList());
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task TickerTagFilter_AvailableSuggestions_PopulatedWithTickerSymbolsAndTags_AfterLoad()
    {
        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetAvailableTickersAsync())
            .ReturnsAsync((IReadOnlyList<string>)new List<string> { "AAPL", "MSFT" });
        mockProvider.Setup(p => p.GetMetadataAsync("AAPL"))
            .ReturnsAsync(TickerMetadata.Unknown with { Tag = "Growth" });
        mockProvider.Setup(p => p.GetMetadataAsync("MSFT"))
            .ReturnsAsync(TickerMetadata.Unknown);

        var dispatcher = new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService();
        var vm = CreateViewModel(mockProvider.Object, dispatcher);

        try
        {
            // See comment above: await explicitly so ExistingTags/AvailableSuggestions are
            // deterministically populated before asserting.
            await vm.RefreshExistingTagsAsync();

            var suggestionValues = dispatcher.Run(() => vm.TickerTagFilter.AvailableSuggestions.Select(s => s.Value).ToList());
            Assert.Contains("AAPL", suggestionValues);
            Assert.Contains("MSFT", suggestionValues);
            Assert.Contains("Growth", suggestionValues);
        }
        finally
        {
            vm.Dispose();
        }
    }

    private sealed class FakeTemplateService : ITemplateService
    {
        public List<ScreenerIndicatorTemplate> Templates { get; } = new();

        public Task<T?> GetAsync<T>(TemplateType type, Guid id) where T : TemplateBase => throw new NotImplementedException();

        public Task<IReadOnlyList<T>> GetAllAsync<T>(TemplateType type) where T : TemplateBase
        {
            if (typeof(T) != typeof(ScreenerIndicatorTemplate) || type != TemplateType.Screener)
            {
                return Task.FromResult<IReadOnlyList<T>>(Array.Empty<T>());
            }
            return Task.FromResult<IReadOnlyList<T>>(Templates.Cast<T>().ToList());
        }

        public Task SaveAsync<T>(T template) where T : TemplateBase => throw new NotImplementedException();
        public Task<bool> DeleteAsync(TemplateType type, Guid id) => throw new NotImplementedException();
        public Task<TemplateValidationResult> ValidateAsync<T>(T template) where T : TemplateBase => throw new NotImplementedException();
        public Task EnsureMigratedAsync() => Task.CompletedTask;
    }

    [Fact]
    public void AvailableScreenerTemplates_AlwaysStartsWithOffSentinel_SelectedByDefault()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);

        try
        {
            Assert.Same(vm.ScreenerTemplateOff, vm.AvailableScreenerTemplates.First());
            Assert.Same(vm.ScreenerTemplateOff, vm.SelectedScreenerTemplate);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void SelectingScreenerTemplateOff_ClearsAnActiveScreenerFilter()
    {
        var watchlist = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Tech", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem>
            {
                new("AAPL", DateTimeOffset.UtcNow),
                new("MSFT", DateTimeOffset.UtcNow),
            });
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles())
            .Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlist });

        var fakeEvaluator = new FakeScreenerTemplateEvaluator(new HashSet<string> { "AAPL" });

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance,
            templateService: null,
            screenerTemplateEvaluator: fakeEvaluator);

        try
        {
            var watchlistNode = vm.Groups
                .First(n => n.Id == TickerListViewModel.WatchlistsCategoryId).Children!.First();
            vm.SelectedNode = watchlistNode;

            vm.SelectedScreenerTemplate = new StockAnalyzer.Core.Models.Templates.ScreenerIndicatorTemplate { Name = "T" };
            Assert.Equal(new List<string> { "AAPL" }, vm.DisplayItems.Select(i => i.Symbol).ToList());

            // Act: picking the "off" sentinel (the only way to clear the filter from the UI) restores
            // the full category scope, same as picking null.
            vm.SelectedScreenerTemplate = vm.ScreenerTemplateOff;

            Assert.Equal(new List<string> { "AAPL", "MSFT" }, vm.DisplayItems.Select(i => i.Symbol).ToList());
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void OpeningScreenerTemplatesDropDown_ReloadsFromTemplateService_WithoutRestart()
    {
        var fakeTemplateService = new FakeTemplateService();
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance,
            templateService: fakeTemplateService,
            screenerTemplateEvaluator: null);

        try
        {
            // Only the "off" sentinel exists at startup.
            Assert.Single(vm.AvailableScreenerTemplates);

            // A template is saved from the Screener tab (or elsewhere) later in the same run...
            var newTemplate = new StockAnalyzer.Core.Models.Templates.ScreenerIndicatorTemplate { Name = "New Template" };
            fakeTemplateService.Templates.Add(newTemplate);

            // Act: opening the dropdown re-fetches - no app restart needed.
            vm.IsScreenerTemplatesDropDownOpen = true;

            Assert.Equal(2, vm.AvailableScreenerTemplates.Count);
            Assert.Contains(vm.AvailableScreenerTemplates, t => t.Name == "New Template");
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>Regression test for the Note-tab "unified scope menu" feature (sa_implement, Task 1):
    /// GetTickersForNode was promoted from a TickerListViewModel-private helper to a public
    /// ITickerStateStore member so NoteTimelineViewModel can resolve a picked node (Watchlist/
    /// Portfolio/AllTickers/Filter) into a concrete ticker set without depending on the concrete
    /// TickerListViewModel type. This proves the interface-level contract resolves each node kind
    /// correctly and - critically - never mutates the store's own SelectedNode, so a Notes-tab
    /// caller can never leak a selection change into the Tickers tab's own grid.</summary>
    [Fact]
    public void ITickerStateStore_GetTickersForNode_ResolvesEachNodeKind_WithoutMutatingSelectedNode()
    {
        var watchlist = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Tech", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem>
            {
                new("MSFT", DateTimeOffset.UtcNow),
                new("AAPL", DateTimeOffset.UtcNow),
            });
        var portfolio = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Core", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 255, 0), isPortfolio: true,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem>
            {
                new("GOOGL", DateTimeOffset.UtcNow),
            });

        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles())
            .Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlist, portfolio });

        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            ITickerStateStore store = vm;
            var watchlistsCategory = vm.Groups.First(n => n.Id == TickerListViewModel.WatchlistsCategoryId);
            var watchlistNode = watchlistsCategory.Children!.First();
            var portfoliosCategory = vm.Groups.First(n => n.Id == TickerListViewModel.PortfoliosCategoryId);
            var portfolioNode = portfoliosCategory.Children!.First();
            var allTickersNode = vm.Groups.First(n => n.Id == TickerListViewModel.AllTickersId);

            var selectedNodeBefore = vm.SelectedNode;

            Assert.Equal(new[] { "AAPL", "MSFT" }, store.GetTickersForNode(watchlistNode).OrderBy(t => t));
            Assert.Equal(new[] { "GOOGL" }, store.GetTickersForNode(portfolioNode));
            Assert.Empty(store.GetTickersForNode(allTickersNode)); // no tickers imported in this test
            Assert.Empty(store.GetTickersForNode(null));

            Assert.Same(selectedNodeBefore, vm.SelectedNode);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task SetAsRelativePerformanceTargetsCommand_UpdatesComparisonTargetsWithCheckedTickers()
    {
        // Arrange
        var settingsManager = new MockChartSettingsManager();
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: settingsManager,
            logger: NullLogger<TickerListViewModel>.Instance);

        // Add dummy items
        var item1 = new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 0m, high: 0m, low: 0m, close: 0m, volume: 0L, changePercent: 0d) { IsChecked = true };
        var item2 = new WatchlistItemViewModel("MSFT", "Microsoft Corp.", sector: "", industry: "", open: 0m, high: 0m, low: 0m, close: 0m, volume: 0L, changePercent: 0d) { IsChecked = false };
        var item3 = new WatchlistItemViewModel("GOOGL", "Alphabet Inc.", sector: "", industry: "", open: 0m, high: 0m, low: 0m, close: 0m, volume: 0L, changePercent: 0d) { IsChecked = true };

        vm.DisplayItems.Add(item1);
        vm.DisplayItems.Add(item2);
        vm.DisplayItems.Add(item3);

        try
        {
            // Act
            await vm.SetAsRelativePerformanceTargetsCommand.ExecuteAsync(null);

            // Assert
            Assert.Equal(new List<string> { "AAPL", "GOOGL" }, settingsManager.Current.ComparisonTargets);
        }
        finally
        {
            // Must unregister from the shared WeakReferenceMessenger.Default: this VM now also
            // listens for TickerDataRefreshedMessage, and an undisposed instance would keep
            // reacting to messages sent by unrelated tests for as long as it stays reachable.
            vm.Dispose();
        }
    }

    [Fact]
    public async Task SetAsRelativePerformanceTargetsCommand_FallsBackToSelectedItem_WhenNoCheckboxesChecked()
    {
        // Arrange
        var settingsManager = new MockChartSettingsManager();
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var vm = new TickerListViewModel(
            marketDataProvider: null!,
            pythonService: null!,
            messenger: CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: settingsManager,
            logger: NullLogger<TickerListViewModel>.Instance);

        var item1 = new WatchlistItemViewModel("NVDA", "NVIDIA Corp.", sector: "", industry: "", open: 0m, high: 0m, low: 0m, close: 0m, volume: 0L, changePercent: 0d) { IsChecked = false };
        vm.DisplayItems.Add(item1);
        vm.SelectedItem = item1;

        try
        {
            // Act
            await vm.SetAsRelativePerformanceTargetsCommand.ExecuteAsync(null);

            // Assert
            Assert.Equal(new List<string> { "NVDA" }, settingsManager.Current.ComparisonTargets);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void BuildFilterTemplateFromNode_CapturesRulesAndNestedChildren()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);
        try
        {
            var childSettings = new FilterSettings { Name = "Child", Rules = { new FilterRule { Field = "Tag", Value = "Growth" } } };
            var rootSettings = new FilterSettings { Name = "Root", Rules = { new FilterRule { Field = "Sector", Value = "Tech" } } };
            var rootNode = new FilterNode(rootSettings);
            rootNode.Children!.Add(new FilterNode(childSettings));

            var template = vm.BuildFilterTemplateFromNode(rootNode, "My Template");

            Assert.Equal("My Template", template.Name);
            Assert.Single(template.RootSettings.Rules);
            Assert.Equal("Tech", template.RootSettings.Rules[0].Value);
            Assert.Single(template.RootSettings.Children);
            Assert.Equal("Child", template.RootSettings.Children[0].Name);
            Assert.Equal("Growth", template.RootSettings.Children[0].Rules[0].Value);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void ApplyFilterTemplateAsReplace_OverwritesRulesAndChildren_PreservingTargetNodeIdentity()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);
        try
        {
            var targetSettings = new FilterSettings { Name = "Target", Rules = { new FilterRule { Field = "Tag", Value = "OldValue" } } };
            var targetNode = new FilterNode(targetSettings);
            var staleChild = new FilterNode(new FilterSettings { Name = "StaleChild" });
            targetNode.Children!.Add(staleChild);
            var originalId = targetNode.Id;

            var template = new StockAnalyzer.Core.Models.Templates.FilterTemplate
            {
                Name = "Replacement",
                RootSettings = new FilterSettings
                {
                    Rules = { new FilterRule { Field = "Tag", Value = "NewValue" } },
                    Children = { new FilterSettings { Name = "NewChild" } }
                }
            };

            vm.ApplyFilterTemplateAsReplace(targetNode, template);

            Assert.Equal(originalId, targetNode.Id); // node identity in the tree must not change
            Assert.Single(targetNode.Settings.Rules);
            Assert.Equal("NewValue", targetNode.Settings.Rules[0].Value);
            Assert.Single(targetNode.Children!);
            Assert.Equal("NewChild", ((FilterNode)targetNode.Children![0]).DisplayName);
            Assert.DoesNotContain(staleChild, targetNode.Children!);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void ApplyFilterTemplateAsAppend_AddsNewChild_PreservingExistingChildren()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);
        try
        {
            var targetSettings = new FilterSettings { Name = "Target" };
            var targetNode = new FilterNode(targetSettings);
            var existingChild = new FilterNode(new FilterSettings { Name = "Existing" });
            targetNode.Children!.Add(existingChild);

            var template = new StockAnalyzer.Core.Models.Templates.FilterTemplate
            {
                Name = "Appended",
                RootSettings = new FilterSettings
                {
                    Name = "AppendedRoot",
                    Rules = { new FilterRule { Field = "Tag", Value = "Appended" } }
                }
            };

            vm.ApplyFilterTemplateAsAppend(targetNode, template);

            Assert.Equal(2, targetNode.Children!.Count);
            Assert.Contains(existingChild, targetNode.Children!);
            var appendedNode = Assert.IsType<FilterNode>(targetNode.Children![1]);
            Assert.Equal("AppendedRoot", appendedNode.DisplayName);
            Assert.NotEqual(template.RootSettings.Id, appendedNode.Settings.Id); // fresh Id assigned, no collision with the template's own Id
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void CreateFilterNodeFromTemplate_AddsNewFilterNodeUnderParent_AndSelectsIt()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);
        try
        {
            var parentNode = new AllTickersNode("All Tickers");
            var template = new StockAnalyzer.Core.Models.Templates.FilterTemplate
            {
                Name = "FromTemplate",
                RootSettings = new FilterSettings
                {
                    Name = "TemplateRoot",
                    Rules = { new FilterRule { Field = "Tag", Value = "Growth" } }
                }
            };

            vm.CreateFilterNodeFromTemplate(parentNode, template);

            Assert.Single(parentNode.Children!);
            var newNode = Assert.IsType<FilterNode>(parentNode.Children![0]);
            Assert.Equal("TemplateRoot", newNode.DisplayName);
            Assert.Single(newNode.Settings.Rules);
            Assert.Equal("Growth", newNode.Settings.Rules[0].Value);
            Assert.NotEqual(template.RootSettings.Id, newNode.Settings.Id); // fresh Id assigned, no collision with the template's own Id
            Assert.Same(newNode, vm.SelectedNode);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void ExportFilterSettings_ThenImportOnFreshViewModel_RestoresFilterNodesAndRules()
    {
        // Simulates an app restart: session A's FilterNodes are exported (as done by
        // MainWindowViewModel.CaptureWorkspaceSettings), then imported into a brand-new
        // TickerListViewModel instance (as done by WorkspaceCoordinator.RestoreWatchlistAndColumns
        // on the next launch), to verify the round trip preserves both the node and its Rules.
        var watchlist = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Tech", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem> { new("AAPL", DateTimeOffset.UtcNow) });

        var mockWatchlistManagerA = new Mock<IWatchlistManager>();
        mockWatchlistManagerA.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlist });

        var vmA = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManagerA.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        List<FilterSettings> exported;
        try
        {
            var allTickersNode = vmA.Groups.OfType<AllTickersNode>().Single();
            allTickersNode.Children!.Add(new FilterNode(new FilterSettings
            {
                Name = "HighPER",
                Rules = { new FilterRule { Field = "PER", Operator = ">", Value = "20" } }
            }));

            var watchlistNode = vmA.Groups.SelectMany(g => g.Children ?? Enumerable.Empty<TickerGroupNode>()).OfType<WatchlistNode>().Single();
            watchlistNode.Children!.Add(new FilterNode(new FilterSettings
            {
                Name = "GrowthTag",
                Rules = { new FilterRule { Field = "Tag", Value = "Growth" } }
            }));

            exported = vmA.ExportFilterSettings();
        }
        finally
        {
            vmA.Dispose();
        }

        Assert.Equal(2, exported.Count);

        var mockWatchlistManagerB = new Mock<IWatchlistManager>();
        mockWatchlistManagerB.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlist });

        var vmB = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManagerB.Object,
            portfolioManager: null!,
            dialogService: null!,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            vmB.ImportFilterSettings(exported);

            var restoredAllTickersFilter = vmB.Groups.OfType<AllTickersNode>().Single().Children!.OfType<FilterNode>().Single();
            Assert.Equal("HighPER", restoredAllTickersFilter.DisplayName);
            Assert.Single(restoredAllTickersFilter.Settings.Rules);
            Assert.Equal("PER", restoredAllTickersFilter.Settings.Rules[0].Field);

            var restoredWatchlistFilter = vmB.Groups.SelectMany(g => g.Children ?? Enumerable.Empty<TickerGroupNode>())
                .OfType<WatchlistNode>().Single().Children!.OfType<FilterNode>().Single();
            Assert.Equal("GrowthTag", restoredWatchlistFilter.DisplayName);
            Assert.Single(restoredWatchlistFilter.Settings.Rules);
            Assert.Equal("Growth", restoredWatchlistFilter.Settings.Rules[0].Value);
        }
        finally
        {
            vmB.Dispose();
        }
    }

    [Fact]
    public async Task ExportTickerCodesCommand_SomeRowsChecked_ExportsOnlyCheckedSymbols_AndRoundTripsThroughTickerImportService()
    {
        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sa_export_test_{Guid.NewGuid():N}.csv");
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowSaveFileDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]>(), null))
            .ReturnsAsync(tempFile);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: new TickerImportService(),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var aapl = new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d) { IsChecked = true };
            var msft = new WatchlistItemViewModel("MSFT", "Microsoft Corp.", sector: "", industry: "", open: 20m, high: 21m, low: 19m, close: 20.5m, volume: 2000L, changePercent: 0d) { IsChecked = false };
            vm.DisplayItems.Add(aapl);
            vm.DisplayItems.Add(msft);

            await vm.ExportTickerCodesCommand.ExecuteAsync(null);

            Assert.True(System.IO.File.Exists(tempFile));
            var writtenSymbols = new TickerImportService();
            using var stream = System.IO.File.OpenRead(tempFile);
            var roundTripped = await writtenSymbols.ImportTickersAsync(stream);

            Assert.Single(roundTripped);
            Assert.Equal("AAPL", roundTripped[0]);
        }
        finally
        {
            vm.Dispose();
            if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ExportTickerCodesCommand_NoneChecked_FallsBackToAllDisplayedSymbols()
    {
        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sa_export_test_{Guid.NewGuid():N}.csv");
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowSaveFileDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]>(), null))
            .ReturnsAsync(tempFile);
        mockDialogService
            .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: new TickerImportService(),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            vm.DisplayItems.Add(new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d));
            vm.DisplayItems.Add(new WatchlistItemViewModel("MSFT", "Microsoft Corp.", sector: "", industry: "", open: 20m, high: 21m, low: 19m, close: 20.5m, volume: 2000L, changePercent: 0d));

            await vm.ExportTickerCodesCommand.ExecuteAsync(null);

            mockDialogService.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
            var writtenLines = await System.IO.File.ReadAllLinesAsync(tempFile);
            Assert.Equal(new[] { "AAPL", "MSFT" }, writtenLines);
        }
        finally
        {
            vm.Dispose();
            if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ExportTickerCodesCommand_NoneChecked_ConfirmationDeclined_DoesNotOpenSaveDialogOrWriteFile()
    {
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(false);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: new TickerImportService(),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            vm.DisplayItems.Add(new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d));

            await vm.ExportTickerCodesCommand.ExecuteAsync(null);

            mockDialogService.Verify(
                d => d.ShowSaveFileDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]>(), null),
                Times.Never);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task ExportTickerCodesCommand_SomeRowsChecked_DoesNotShowFallbackConfirmation()
    {
        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sa_export_test_{Guid.NewGuid():N}.csv");
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowSaveFileDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]>(), null))
            .ReturnsAsync(tempFile);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: new TickerImportService(),
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            var aapl = new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 10.5m, volume: 1000L, changePercent: 0d) { IsChecked = true };
            vm.DisplayItems.Add(aapl);
            vm.DisplayItems.Add(new WatchlistItemViewModel("MSFT", "Microsoft Corp.", sector: "", industry: "", open: 20m, high: 21m, low: 19m, close: 20.5m, volume: 2000L, changePercent: 0d));

            await vm.ExportTickerCodesCommand.ExecuteAsync(null);

            mockDialogService.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            var writtenLines = await System.IO.File.ReadAllLinesAsync(tempFile);
            Assert.Equal(new[] { "AAPL" }, writtenLines);
        }
        finally
        {
            vm.Dispose();
            if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ExportColumnDataCommand_WritesHeaderAndInvariantCultureFormattedRawValues()
    {
        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sa_export_test_{Guid.NewGuid():N}.csv");
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowSaveFileDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]>(), null))
            .ReturnsAsync(tempFile);
        mockDialogService
            .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            vm.SetActiveColumns(new[] { "Symbol", "Close", "Volume" });
            vm.DisplayItems.Add(new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 123.456m, volume: 1_000_000L, changePercent: 0d));

            await vm.ExportColumnDataCommand.ExecuteAsync(null);

            var writtenLines = await System.IO.File.ReadAllLinesAsync(tempFile);
            Assert.Equal(2, writtenLines.Length);
            Assert.Contains("Symbol", writtenLines[0]);
            Assert.Equal("AAPL,123.456,1000000", writtenLines[1]);
        }
        finally
        {
            vm.Dispose();
            if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ExportColumnDataCommand_ActiveColumnsIncludesSelectCheckbox_ExcludesItFromOutput()
    {
        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sa_export_test_{Guid.NewGuid():N}.csv");
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowSaveFileDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]>(), null))
            .ReturnsAsync(tempFile);
        mockDialogService
            .Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            // "Select" (IsChecked) is inserted like any other configured column - the Symbol column
            // is auto-added by SetActiveColumns, IsChecked must be requested explicitly here.
            vm.SetActiveColumns(new[] { "IsChecked", "Symbol", "Close" });
            vm.DisplayItems.Add(new WatchlistItemViewModel("AAPL", "Apple Inc.", sector: "", industry: "", open: 10m, high: 11m, low: 9m, close: 123.45m, volume: 1_000_000L, changePercent: 0d));

            await vm.ExportColumnDataCommand.ExecuteAsync(null);

            var writtenLines = await System.IO.File.ReadAllLinesAsync(tempFile);
            Assert.Equal(2, writtenLines.Length);
            Assert.Equal("AAPL,123.45", writtenLines[1]); // no Select/IsChecked cell present
        }
        finally
        {
            vm.Dispose();
            if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ExportGroupTickerCodesCommand_WatchlistNode_ExportsThatWatchlistsTickers_EvenWhenNotCurrentlySelected()
    {
        var watchlist = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Tech", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem>
            {
                new("MSFT", DateTimeOffset.UtcNow),
                new("AAPL", DateTimeOffset.UtcNow),
            });

        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sa_export_test_{Guid.NewGuid():N}.csv");
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowSaveFileDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]>(), null))
            .ReturnsAsync(tempFile);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlist });

        var vm = new TickerListViewModel(
            marketDataProvider: new Mock<IMarketDataProvider>().Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            // SelectedNode stays on "All Tickers" (default) - the watchlist node below is never selected,
            // simulating a right-click on a list the grid isn't currently showing.
            var watchlistNode = vm.Groups.SelectMany(g => g.Children ?? Enumerable.Empty<TickerGroupNode>()).OfType<WatchlistNode>().Single();
            Assert.NotEqual(watchlistNode, vm.SelectedNode);

            await vm.ExportGroupTickerCodesCommand.ExecuteAsync(watchlistNode);

            var writtenLines = await System.IO.File.ReadAllLinesAsync(tempFile);
            Assert.Equal(new[] { "AAPL", "MSFT" }, writtenLines.OrderBy(s => s, StringComparer.Ordinal));
        }
        finally
        {
            vm.Dispose();
            if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ExportGroupColumnDataCommand_NodeNotCurrentlyDisplayed_HydratesOnDemand_WithoutChangingSelectedNodeOrDisplayItems()
    {
        var watchlist = new StockAnalyzer.Core.Models.Watchlist.WatchlistProfile(
            Guid.NewGuid(), "Tech", StockAnalyzer.Core.Models.IndicatorColor.FromRgb(0, 0, 255), isPortfolio: false,
            items: new List<StockAnalyzer.Core.Models.Watchlist.WatchlistItem> { new("AAPL", DateTimeOffset.UtcNow) });

        var mockProvider = new Mock<IMarketDataProvider>();
        mockProvider.Setup(p => p.GetMetadataAsync("AAPL"))
            .ReturnsAsync(new StockAnalyzer.Core.Models.Portfolio.TickerMetadata("Apple Inc.", "Apple Inc.", "US", "Technology", "Consumer Electronics", "USD"));
        mockProvider.Setup(p => p.GetTickersDataAsync("AAPL", TimeFrame.D1))
            .ReturnsAsync(new List<CandleData>());
        mockProvider.Setup(p => p.GetTimeSeriesLastUpdatedAsync("AAPL"))
            .ReturnsAsync((DateTimeOffset?)null);

        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sa_export_test_{Guid.NewGuid():N}.csv");
        var mockDialogService = new Mock<IDialogService>();
        mockDialogService
            .Setup(d => d.ShowSaveFileDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]>(), null))
            .ReturnsAsync(tempFile);
        var mockWatchlistManager = new Mock<IWatchlistManager>();
        mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile> { watchlist });

        var vm = new TickerListViewModel(
            marketDataProvider: mockProvider.Object,
            pythonService: null!,
            messenger: WeakReferenceMessenger.Default,
            dispatcherService: new StockAnalyzer.Avalonia.Tests.Services.SynchronousDispatcherService(),
            watchlistManager: mockWatchlistManager.Object,
            portfolioManager: null!,
            dialogService: mockDialogService.Object,
            tickerImportService: null!,
            chartSettingsManager: new MockChartSettingsManager(),
            logger: NullLogger<TickerListViewModel>.Instance);

        try
        {
            vm.SetActiveColumns(new[] { "Symbol", "Sector" });
            var watchlistNode = vm.Groups.SelectMany(g => g.Children ?? Enumerable.Empty<TickerGroupNode>()).OfType<WatchlistNode>().Single();
            var selectedNodeBefore = vm.SelectedNode;
            var displayItemsCountBefore = vm.DisplayItems.Count;

            await vm.ExportGroupColumnDataCommand.ExecuteAsync(watchlistNode);

            var writtenLines = await System.IO.File.ReadAllLinesAsync(tempFile);
            Assert.Equal(2, writtenLines.Length);
            Assert.Equal("AAPL,Technology", writtenLines[1]);

            // The grid's own current view must be untouched by an export of a different list.
            Assert.Equal(selectedNodeBefore, vm.SelectedNode);
            Assert.Equal(displayItemsCountBefore, vm.DisplayItems.Count);

            mockProvider.Verify(p => p.GetMetadataAsync("AAPL"), Times.Once);
        }
        finally
        {
            vm.Dispose();
            if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
        }
    }

    [Fact]
    public void MultiSyncProgressViewModel_Reopened_ResetsDeleteLatestBarsCountToZero()
    {
        var vm = CreateViewModel(new Mock<IMarketDataProvider>().Object);
        try
        {
            // 1st session: user opens dialog and sets DeleteLatestBarsCount to 5
            var syncVm1 = new MultiSyncProgressViewModel(vm);
            syncVm1.DeleteLatestBarsCount = 5;
            Assert.Equal(5, vm.DeleteLatestBarsCount);

            // Close 1st session
            syncVm1.CloseCommand.Execute(null);

            // Reopening "Sync Progress" (new session created)
            var syncVm2 = new MultiSyncProgressViewModel(vm);
            Assert.Equal(0, syncVm2.DeleteLatestBarsCount);
            Assert.Equal(0, vm.DeleteLatestBarsCount);
        }
        finally
        {
            vm.Dispose();
        }
    }
}

/// <summary>
/// IR04: non-rendered reachability evidence. A passing fixture does not prove original Linux geometry or pointer input.
/// The existing queue is serialized because hydration posts from background tasks; its ordering is not replaced.
/// </summary>
[Collection("MessengerSharedState")]
public sealed class TickerListReachabilityTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public TickerListReachabilityTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private sealed class SerializedTestQueue : IDispatcherService
    {
        private readonly TestHelpers.QueuedDispatcherService _queue = new();
        private readonly object _gate = new();
        public void Post(Action action) { lock (_gate) _queue.Post(action); }
        public void Post<T>(Action<T> action, T state) { lock (_gate) _queue.Post(action, state); }
        public Task PostAsync(Func<Task> action) { lock (_gate) return _queue.PostAsync(action); }
        public Task PostAsync<T>(Func<T, Task> action, T state) { lock (_gate) return _queue.PostAsync(action, state); }
        public void Drain() { lock (_gate) _queue.RunAll(); }
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
    }

    private static Mock<IMarketDataProvider> Provider(IReadOnlyList<string> symbols)
    {
        var provider = new Mock<IMarketDataProvider>(MockBehavior.Strict);
        provider.Setup(p => p.GetAvailableTickersAsync()).ReturnsAsync(symbols);
        provider.Setup(p => p.GetMetadataAsync(It.IsAny<string>())).ReturnsAsync(TickerMetadata.Unknown);
        provider.Setup(p => p.GetTickersDataAsync(It.IsAny<string>(), TimeFrame.D1))
            .ReturnsAsync(Array.Empty<CandleData>());
        provider.Setup(p => p.GetTimeSeriesLastUpdatedAsync(It.IsAny<string>())).ReturnsAsync((DateTimeOffset?)null);
        return provider;
    }

    private static Mock<IWatchlistManager> Watchlists()
    {
        var manager = new Mock<IWatchlistManager>();
        manager.Setup(m => m.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        return manager;
    }

    private static TickerListViewModel Create(IMarketDataProvider provider, SerializedTestQueue queue,
        IMessenger messenger, IWatchlistManager? watchlists = null)
        => new(provider, new Mock<IPythonService>(MockBehavior.Strict).Object, messenger, queue,
            watchlists ?? Watchlists().Object, null!, null!, null!,
            new MockChartSettingsManager(), NullLogger<TickerListViewModel>.Instance);

    private static async Task Settle(TickerListViewModel vm, SerializedTestQueue queue)
    {
        // Explicitly await the public refresh and drain the actual posted callbacks, rather than assert before ApplyPendingTickers.
        queue.Drain();
        await vm.RefreshExistingTagsAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        do
        {
            queue.Drain();
            if (vm.DisplayItems.All(row => row.AreBarsRead) && !vm.IsHydrating) return;
            await Task.Delay(10);
        } while (DateTime.UtcNow < deadline);
        throw new TimeoutException("Ticker fixture hydration did not settle.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2515)]
    public async Task IR04_AllTickers_DispatchDrainPreservesExactSourceRowsAndColumns(int count)
    {
        var symbols = Enumerable.Range(0, count).Select(i => $"IR{i:D4}").Reverse().ToArray();
        var provider = Provider(symbols);
        var queue = new SerializedTestQueue();
        using var vm = Create(provider.Object, queue, new WeakReferenceMessenger());
        var columns = vm.ActiveColumns.Select(c => c.MemberName).ToArray();

        await Settle(vm, queue);
        var expected = symbols.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expected, vm.AllTickerSymbols);
        Assert.Equal(expected, vm.AvailableTickers);
        Assert.Equal(expected, vm.DisplayItems.Select(row => row.Symbol));
        Assert.Equal(count, vm.DisplayItems.Select(row => row.Symbol).Distinct().Count());
        Assert.True(vm.IsAllTickersSelected);
        Assert.Empty(Assert.IsType<AllTickersNode>(vm.SelectedNode).Children!);
        Assert.Equal(new[] { "IsChecked", "Symbol", "Name", "Close", "ChangePercent" }, columns);
        Assert.Equal(columns, vm.ActiveColumns.Select(c => c.MemberName));

        // Source selection and quick filter must intersect, not fabricate rows or require ticker tree children.
        vm.TickerTagFilter.FilterText = "IR00";
        await Settle(vm, queue);
        Assert.Equal(expected.Where(s => s.Contains("IR00", StringComparison.OrdinalIgnoreCase)),
            vm.DisplayItems.Select(row => row.Symbol));
        vm.SelectedNode = vm.Groups.Single(n => n.Id == TickerListViewModel.WatchlistsCategoryId);
        await Settle(vm, queue);
        Assert.Empty(vm.DisplayItems);
        vm.SelectedNode = vm.Groups.Single(n => n.Id == TickerListViewModel.AllTickersId);
        vm.TickerTagFilter.FilterText = "";
        await Settle(vm, queue);
        Assert.Equal(expected, vm.DisplayItems.Select(row => row.Symbol));
        Assert.Equal(columns, vm.ActiveColumns.Select(c => c.MemberName));
        Assert.All(provider.Invocations, call => Assert.StartsWith("Get", call.Method.Name));
        _output.WriteLine($"IR04 source={count}, rows={vm.DisplayItems.Count}, unique={count}, defaultColumns={string.Join(",", columns)}; filter/category/restore exact; no writes.");
    }

    private static (WorkspaceCoordinator Coordinator, Mock<IWorkspaceLayoutTarget> Target)
        Coordinator(TickerListViewModel vm, SerializedTestQueue queue, string workspacePath, IWatchlistManager manager)
    {
        // A non-rendered layout sink bridges the production coordinator's ticker calls to the real ticker view model.
        // Actual MainWindow/tab geometry is intentionally deferred, not simulated as GUI acceptance.
        var target = new Mock<IWorkspaceLayoutTarget>();
        target.SetupAllProperties();
        target.Setup(t => t.LeftPanelTabs).Returns(new System.Collections.ObjectModel.ObservableCollection<StockAnalyzer.Core.Models.UI.WorkspaceViewItem>());
        target.Setup(t => t.RightPanelTabs).Returns(new System.Collections.ObjectModel.ObservableCollection<StockAnalyzer.Core.Models.UI.WorkspaceViewItem>());
        target.Setup(t => t.TopPanelTabs).Returns(new System.Collections.ObjectModel.ObservableCollection<StockAnalyzer.Core.Models.UI.WorkspaceViewItem>());
        target.Setup(t => t.BottomPanelTabs).Returns(new System.Collections.ObjectModel.ObservableCollection<StockAnalyzer.Core.Models.UI.WorkspaceViewItem>());
        target.Setup(t => t.SetActiveColumns(It.IsAny<IEnumerable<string>>())).Callback<IEnumerable<string>>(vm.SetActiveColumns);
        target.Setup(t => t.ApplyColumnWidths(It.IsAny<Dictionary<string, string>>())).Callback<Dictionary<string, string>>(vm.ApplyColumnWidths);
        target.Setup(t => t.RefreshTickerListNodes()).Callback(vm.RefreshNodes);
        target.Setup(t => t.SelectTickerListNodeById(It.IsAny<Guid>())).Callback<Guid>(vm.SelectNodeById);
        target.SetupSet(t => t.SelectedTicker = It.IsAny<string>()).Callback<string>(s => vm.SelectedTicker = s);
        var coordinator = new WorkspaceCoordinator(new StockAnalyzer.Core.Models.UI.LayoutStateStore(),
            new Mock<IWorkspaceSerializationService>(MockBehavior.Strict).Object, manager,
            Microsoft.Extensions.Options.Options.Create(new WorkspaceCoordinatorOptions { WorkspacePath = workspacePath }),
            queue, NullLogger<WorkspaceCoordinator>.Instance);
        coordinator.Bind(target.Object);
        return (coordinator, target);
    }

    [Fact]
    public async Task IR04_FreshWritableStartup_SeedsOnlyAuthoritativeDefaultAndRequestsDefaultLayout()
    {
        using var root = StockAnalyzer.TestSupport.ReadOnlyDataRootFixture.Create(readOnly: false);
        string tickerPath = System.IO.Path.Combine(root.Root, "StockAnalyzer.Python", "tickers.json");
        string workspacePath = System.IO.Path.Combine(root.DataRoot, "Config", "default_workspace.json");
        var settings = new MarketDataSettings
        {
            DailyDataPath = System.IO.Path.Combine(root.DataRoot, "Daily"),
            WeeklyDataPath = System.IO.Path.Combine(root.DataRoot, "Weekly"),
            MonthlyDataPath = System.IO.Path.Combine(root.DataRoot, "Monthly"),
            MetadataPath = System.IO.Path.Combine(root.DataRoot, "Metadata"),
            TickerListPath = tickerPath
        };
        StockAnalyzer.Core.Common.DataDirectoryLayout.EnsureAllDirectories(root.DataRoot);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(tickerPath)!);
        Assert.False(System.IO.File.Exists(tickerPath));
        Assert.False(System.IO.File.Exists(workspacePath));
        using var db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var python = new Mock<IPythonService>(MockBehavior.Strict);
        var realProvider = new ParquetMarketDataProvider(db, python.Object,
            Microsoft.Extensions.Options.Options.Create(settings), NullLogger<ParquetMarketDataProvider>.Instance);
        var returned = await realProvider.GetAvailableTickersAsync();
        Assert.Equal(StockAnalyzer.Core.Common.TickerListDefaults.DefaultSymbols, returned);
        Assert.Equal(StockAnalyzer.Core.Common.TickerListDefaults.DefaultSymbols,
            System.Text.Json.JsonSerializer.Deserialize<string[]>(System.IO.File.ReadAllText(tickerPath)));
        // Provider output is frozen at this boundary; downstream hydration is synthetic and never reads market history.
        var queue = new SerializedTestQueue();
        var watchlists = Watchlists();
        using var vm = Create(Provider(returned).Object, queue, new WeakReferenceMessenger(), watchlists.Object);
        var (coordinator, target) = Coordinator(vm, queue, workspacePath, watchlists.Object);
        await coordinator.InitializeWorkspaceAsync();
        await Settle(vm, queue);
        Assert.Equal(returned, vm.DisplayItems.Select(r => r.Symbol));
        Assert.True(target.Object.IsLeftPanelVisible);
        target.Verify(t => t.InitializeDefaultPanelTabs(), Times.Once);
        Assert.False(System.IO.File.Exists(workspacePath));
        python.VerifyNoOtherCalls();
        _output.WriteLine($"IR04 fresh writable: registered/provider/rows={returned.Count}; seed={string.Join(",", returned)}; default-layout request=1; no saved workspace/Python invocation.");
    }

    [Fact]
    public async Task IR04_SavedWorkspace_RestoresHiddenPanelAndColumnsWithoutRewritingPreferences()
    {
        using var root = StockAnalyzer.TestSupport.ReadOnlyDataRootFixture.Create(readOnly: false);
        string path = System.IO.Path.Combine(root.Root, "saved_workspace.json");
        var saved = new WorkspaceSettings
        {
            IsLeftPanelVisible = false, LeftPanelWidth = 347, SelectedTicker = "IR0001",
            TickerListVisibleColumns = new List<string> { "Symbol", "Close" },
            TickerListColumnWidths = new Dictionary<string, string> { ["Close"] = "137" }
        };
        using (var serializer = new WorkspaceSerializationService()) await serializer.SaveAsync(saved, path);
        var before = System.IO.File.ReadAllBytes(path);
        var queue = new SerializedTestQueue();
        var watchlists = Watchlists();
        using var vm = Create(Provider(new[] { "IR0001", "IR0002" }).Object, queue, new WeakReferenceMessenger(), watchlists.Object);
        var (coordinator, target) = Coordinator(vm, queue, path, watchlists.Object);
        await coordinator.InitializeWorkspaceAsync();
        await Settle(vm, queue);
        Assert.False(target.Object.IsLeftPanelVisible);
        Assert.Equal(347, target.Object.LeftPanelWidth);
        Assert.Equal("IR0001", vm.SelectedTicker);
        Assert.Equal("IR0001", vm.SelectedItem!.Symbol);
        Assert.Equal(new[] { "Symbol", "Close" }, vm.ActiveColumns.Select(c => c.MemberName));
        Assert.Equal("137", vm.GetColumnWidths()["Close"]);
        vm.TickerTagFilter.FilterText = "IR0002";
        await Settle(vm, queue);
        Assert.Equal("IR0002", Assert.Single(vm.DisplayItems).Symbol);
        Assert.Equal(new[] { "Symbol", "Close" }, vm.ActiveColumns.Select(c => c.MemberName));
        Assert.False(target.Object.IsLeftPanelVisible);
        Assert.Equal(before, System.IO.File.ReadAllBytes(path));
        target.Verify(t => t.InitializeDefaultPanelTabs(), Times.Never);
        _output.WriteLine("IR04 saved: selected=IR0001; columns=Symbol,Close (Name/IsChecked remain hidden); Close width=137; left panel stays hidden; saved bytes unchanged.");
    }

    [Fact]
    public async Task IR04_RowSelection_UsesExistingMessageRouteAndTreeSelectionDoesNotImpersonateRow()
    {
        var queue = new SerializedTestQueue();
        using var vm = Create(Provider(new[] { "IR0001", "IR0002" }).Object, queue, WeakReferenceMessenger.Default);
        await Settle(vm, queue);
        var messages = new List<string>();
        var recipient = new object();
        WeakReferenceMessenger.Default.Register<TickerSelectedMessage>(recipient, (_, message) => messages.Add(message.Value));
        try
        {
            vm.SelectedNode = vm.Groups.Single(n => n.Id == TickerListViewModel.WatchlistsCategoryId);
            await Settle(vm, queue);
            vm.NotifyUserClickedTickerRow(null);
            Assert.Empty(messages);
            vm.SelectedNode = vm.Groups.Single(n => n.Id == TickerListViewModel.AllTickersId);
            await Settle(vm, queue);
            var parts = TestHelpers.MainWindowViewModelFactory.Create();
            using var main = parts.Vm;
            vm.SelectedItem = vm.DisplayItems.Single(r => r.Symbol == "IR0002");
            queue.Drain();
            Assert.Equal("IR0002", vm.SelectedTicker);
            Assert.Equal(new[] { "IR0002" }, messages);
            Assert.Equal("IR0002", main.SelectedTicker);
            Assert.Equal("IR0002", main.ChartViewModel.Symbol);
            _output.WriteLine("IR04 row -> SelectedTicker -> one TickerSelectedMessage -> MainWindow.SelectedTicker/Chart.Symbol=IR0002; tree/null-row sends no symbol.");
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(recipient);
        }
    }

    [Fact]
    public async Task IR04_QueuedNodeChange_AfterDisposeDoesNotApplyDeferredFilter()
    {
        var queue = new SerializedTestQueue();
        using var vm = Create(Provider(new[] { "IR0001" }).Object, queue, new WeakReferenceMessenger());
        await Settle(vm, queue);
        var before = vm.DisplayItems.ToArray();
        vm.SelectedNode = vm.Groups.Single(n => n.Id == TickerListViewModel.WatchlistsCategoryId);
        vm.Dispose();
        queue.Drain();
        // Dispose detaches subscriptions and clears its cache, but does not clear DisplayItems.
        // Applying the deferred empty-category filter here would alter the retained row.
        Assert.Equal(before, vm.DisplayItems);
        _output.WriteLine("IR04 queued node change after Dispose: retained row is unchanged; deferred filter is suppressed.");
    }

    [Fact]
    public async Task IR04_PersistedEmptyRegistry_StaysEmptyThroughProviderAndViewModel()
    {
        using var root = StockAnalyzer.TestSupport.ReadOnlyDataRootFixture.Create(readOnly: false);
        string tickerPath = System.IO.Path.Combine(root.Root, MarketDataSettings.DefaultTickerListPath);
        var settings = new MarketDataSettings
        {
            DailyDataPath = System.IO.Path.Combine(root.DataRoot, "Daily"),
            WeeklyDataPath = System.IO.Path.Combine(root.DataRoot, "Weekly"),
            MonthlyDataPath = System.IO.Path.Combine(root.DataRoot, "Monthly"),
            MetadataPath = System.IO.Path.Combine(root.DataRoot, "Metadata"),
            TickerListPath = tickerPath
        };
        StockAnalyzer.Core.Common.DataDirectoryLayout.EnsureAllDirectories(root.DataRoot);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(tickerPath)!);
        var original = "[]\n"u8.ToArray();
        System.IO.File.WriteAllBytes(tickerPath, original);
        using var db = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        var python = new Mock<IPythonService>(MockBehavior.Strict);
        var provider = new ParquetMarketDataProvider(db, python.Object,
            Microsoft.Extensions.Options.Options.Create(settings), NullLogger<ParquetMarketDataProvider>.Instance);
        var registered = await provider.GetRegisteredTickersAsync();
        var available = await provider.GetAvailableTickersAsync();
        Assert.Empty(registered);
        Assert.Empty(available);

        var queue = new SerializedTestQueue();
        using var vm = Create(provider, queue, new WeakReferenceMessenger());
        bool published = false;
        vm.PropertyChanged += (_, change) => published |= change.PropertyName == nameof(vm.DisplayItems);
        // The first synchronous node refresh happened in the constructor. Wait for the actual
        // provider-backed publication on the queued dispatcher, not a still-empty initial collection.
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!published && timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            queue.Drain();
            if (!published) await Task.Delay(10);
        }
        Assert.True(published, "The persisted empty list did not reach the queued DisplayItems publication.");
        await Settle(vm, queue);
        Assert.True(vm.IsAllTickersSelected);
        Assert.Empty(vm.AllTickerSymbols);
        Assert.Empty(vm.AvailableTickers);
        Assert.Empty(vm.DisplayItems);
        Assert.Equal(original, System.IO.File.ReadAllBytes(tickerPath));
        python.VerifyNoOtherCalls();
        _output.WriteLine($"IR04 persisted empty: registered={registered.Count}, available={available.Count}, rows={vm.DisplayItems.Count}; queued publication observed; exact [] file bytes unchanged; no seed or Python invocation.");
    }
}
