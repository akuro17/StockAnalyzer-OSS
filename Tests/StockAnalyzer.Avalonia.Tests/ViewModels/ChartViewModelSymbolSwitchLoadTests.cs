using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UI;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("ReadOnlyDataRoot")]
public sealed class ChartViewModelSymbolSwitchLoadTests
{
    [Fact]
    public async Task SwitchingSymbol_WhilePreviousLoadIsInProgress_SupersedesAndLoadsNewSymbolCandles()
    {
        var aaaEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aaaRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dataService = new BlockingSymbolDataService(
            onLoad: async symbol =>
            {
                if (symbol == "AAA")
                {
                    aaaEntered.TrySetResult();
                    await aaaRelease.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    return CreateSeries(100m);
                }

                if (symbol == "BBB")
                {
                    return CreateSeries(200m);
                }

                return CreateSeries(50m);
            });

        using var sut = CreateChartViewModel(dataService, new SynchronousDispatcherService(), quarantineStore: null, messenger: new StrongReferenceMessenger());

        sut.Symbol = "AAA";
        await aaaEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(sut.IsLoading);

        // Switch symbol while IsLoading == true for AAA.
        sut.Symbol = "BBB";
        aaaRelease.TrySetResult();

        await ChartViewModelTestWaits.AwaitLoadsAsync(sut);

        Assert.Equal("BBB", sut.Symbol);
        Assert.NotEmpty(sut.Candles);
        Assert.Equal(200m, sut.Candles[0].Close);
    }

    [Fact]
    public async Task AsyncQuarantineEvaluation_DoesNotDropUiThreadOrLeakLoadLock_AcrossSubsequentSymbolChange()
    {
        var dataService = new BlockingSymbolDataService(symbol =>
            Task.FromResult<IReadOnlyList<CandleData>>(CreateSeries(symbol == "BBB" ? 222m : 111m)));

        var quarantine = new Mock<IOhlcQuarantineStore>();
        quarantine.Setup(q => q.EvaluateSymbolAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, CancellationToken ct) =>
            {
                // Yield to thread pool just like real manifest file I/O in OhlcQuarantineStore.
                await Task.Delay(15, ct).ConfigureAwait(false);
                return new OhlcQuarantineStatus(false, null, false);
            });

        Exception? threadViolation = null;
        decimal? closeObservedAtIsLoadingFalse = null;
        await RunOnSingleThreadUiContextAsync(async (uiThreadId, dispatcher) =>
        {
            using var sut = CreateChartViewModel(dataService, dispatcher, quarantine.Object, new StrongReferenceMessenger());

            void OnPropertyChanged(object? _, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(ChartViewModel.IsLoading))
                {
                    if (Environment.CurrentManagedThreadId != uiThreadId)
                    {
                        threadViolation ??= new InvalidOperationException("Call from invalid thread");
                        dispatcher.VerifyAccess();
                    }

                    if (!sut.IsLoading)
                    {
                        closeObservedAtIsLoadingFalse = sut.Candles.Count > 0 ? sut.Candles[0].Close : null;
                    }
                }
            }

            sut.PropertyChanged += OnPropertyChanged;
            try
            {
                sut.Symbol = "AAA";
                await ChartViewModelTestWaits.AwaitLoadsAsync(sut).WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Null(threadViolation);
                Assert.Equal(111m, closeObservedAtIsLoadingFalse);
                Assert.NotEmpty(sut.Candles);
                Assert.Equal(111m, sut.Candles[0].Close);

                // If _loadLock leaked when IsLoading=false ran off-thread, switching to BBB deadlocks here.
                sut.Symbol = "BBB";
                await ChartViewModelTestWaits.AwaitLoadsAsync(sut).WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Null(threadViolation);
                Assert.Equal(222m, closeObservedAtIsLoadingFalse);
                Assert.Equal("BBB", sut.Symbol);
                Assert.NotEmpty(sut.Candles);
                Assert.Equal(222m, sut.Candles[0].Close);

                // Background-initiated reload must still marshal both IsLoading=true and Candles+IsLoading=false onto UI thread.
                closeObservedAtIsLoadingFalse = null;
                await Task.Run(() => sut.LoadDataCommand.ExecuteAsync(null));
                await ChartViewModelTestWaits.AwaitLoadsAsync(sut).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Null(threadViolation);
                Assert.Equal(222m, closeObservedAtIsLoadingFalse);
            }
            finally
            {
                sut.PropertyChanged -= OnPropertyChanged;
            }
        });
    }

    [Fact]
    public async Task DirectChartSymbolChange_SynchronizesMainWindowSelectedTicker_SoPreviousTickerCanBeReselected()
    {
        var dataService = new BlockingSymbolDataService(symbol =>
            Task.FromResult<IReadOnlyList<CandleData>>(CreateSeries(symbol == "BBB" ? 200m : 100m)));
        var messenger = WeakReferenceMessenger.Default;
        var ui = new SynchronousDispatcherService();

        using var chart = CreateChartViewModel(dataService, ui, quarantineStore: null, messenger: messenger);
        using var main = CreateMainWindowViewModel(chart, ui);

        main.SelectedTicker = "AAA";
        await ChartViewModelTestWaits.AwaitLoadsAsync(chart);
        Assert.Equal("AAA", chart.Symbol);
        Assert.Equal("AAA", main.TickerListViewModel.SelectedTicker);
        Assert.Equal(100m, chart.Candles[0].Close);

        // Simulate direct change on ChartViewModel (e.g., panel ChartView search box or normalization).
        chart.Symbol = "BBB";
        await ChartViewModelTestWaits.AwaitLoadsAsync(chart);
        Assert.Equal("BBB", chart.Symbol);
        Assert.Equal("BBB", main.SelectedTicker);
        Assert.Equal("BBB", main.TickerListViewModel.SelectedTicker);
        Assert.Equal(200m, chart.Candles[0].Close);

        // Re-selecting AAA from MainWindow or TickerListViewModel must now update the chart back to AAA.
        main.SelectedTicker = "AAA";
        await ChartViewModelTestWaits.AwaitLoadsAsync(chart);
        Assert.Equal("AAA", chart.Symbol);
        Assert.Equal("AAA", main.TickerListViewModel.SelectedTicker);
        Assert.Equal(100m, chart.Candles[0].Close);

        // Verify reverse re-selection from TickerListViewModel after direct ChartViewModel change to BBB.
        chart.Symbol = "BBB";
        await ChartViewModelTestWaits.AwaitLoadsAsync(chart);
        Assert.Equal("BBB", main.TickerListViewModel.SelectedTicker);

        main.TickerListViewModel.SelectedTicker = "AAA";
        await ChartViewModelTestWaits.AwaitLoadsAsync(chart);
        Assert.Equal("AAA", chart.Symbol);
        Assert.Equal(100m, chart.Candles[0].Close);
    }

    private static ChartViewModel CreateChartViewModel(
        IDataService dataService,
        IDispatcherService dispatcher,
        IOhlcQuarantineStore? quarantineStore,
        IMessenger messenger)
    {
        var settingsManager = new MockChartSettingsManager();
        settingsManager.UpdatePreview(new StockAnalyzer.Core.Models.Settings.GlobalChartSettings { IsSubWindowVisible = false });

        return new ChartViewModel(
            dataService,
            new DialogService(),
            null!,
            new MockStockAnalyzerSettings(),
            new TimeFrameManager(dataService),
            null!,
            new ThemeManager(),
            settingsManager,
            dispatcher,
            null,
            null!,
            null,
            null,
            null,
            messenger: messenger,
            drawingRepository: new ChartDrawingRepository(),
            quarantineStore: quarantineStore);
    }

    private static MainWindowViewModel CreateMainWindowViewModel(ChartViewModel chart, IDispatcherService ui)
    {
        var dialog = Mock.Of<IDialogService>();
        var watch = new Mock<IWatchlistManager>();
        watch.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var core = new Mock<ICoreServicesFacade> { DefaultValue = DefaultValue.Mock };
        core.SetupGet(c => c.WatchlistManager).Returns(watch.Object);
        var list = new TickerListViewModel(
            core.Object.MarketDataProvider,
            core.Object.PythonService,
            WeakReferenceMessenger.Default,
            ui,
            watch.Object,
            new PortfolioManager(),
            dialog,
            new TickerImportService(NullLogger<TickerImportService>.Instance),
            Mock.Of<IChartSettingsManager>(),
            NullLogger<TickerListViewModel>.Instance);
        var views = new Mock<IWorkspaceViewModelFacade>();
        views.SetupGet(x => x.TickerList).Returns(list);
        views.SetupGet(x => x.DataWindow).Returns(new DataWindowViewModel(chart));
        views.SetupGet(x => x.Sidebar).Returns(new DrawingToolSidebarViewModel(chart));
        views.SetupGet(x => x.DrawingObjects).Returns(new DrawingObjectsViewModel(chart, ui));
        var windows = new Mock<IWindowManagementService> { DefaultValue = DefaultValue.Mock };

        return new MainWindowViewModel(
            dialog,
            views.Object,
            Mock.Of<IThemeManager>(),
            ui,
            Mock.Of<ILocalizationService>(),
            core.Object,
            windows.Object,
            Mock.Of<IDetachedTabManager>(),
            NullLogger<MainWindowViewModel>.Instance,
            new LayoutStateStore(null, null),
            Mock.Of<ILayoutSaveScheduler>(),
            Mock.Of<IWorkspaceCoordinator>(),
            Mock.Of<IWorkspaceSerializationService>(),
            () => chart);
    }

    private static IReadOnlyList<CandleData> CreateSeries(decimal close)
    {
        var candles = new List<CandleData>(30);
        var start = new DateTime(2025, 1, 1);
        for (int i = 0; i < 30; i++)
        {
            candles.Add(new CandleData(start.AddDays(i), close, close + 1m, close - 1m, close, 1000L));
        }

        return candles;
    }

    private static async Task RunOnSingleThreadUiContextAsync(Func<int, IDispatcherService, Task> body)
    {
        using var syncContext = new SingleThreadUiSynchronizationContext();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(syncContext);
            int uiThreadId = Environment.CurrentManagedThreadId;
            var dispatcher = new UiThreadStrictDispatcher(syncContext, uiThreadId);

            syncContext.Post(_ =>
            {
                _ = ExecuteBodyAsync(body, uiThreadId, dispatcher, syncContext, done);
            }, null);

            syncContext.RunLoop();
        })
        {
            IsBackground = true,
            Name = "TestSingleThreadUiPump"
        };

        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        thread.Join(TimeSpan.FromSeconds(5));
    }

    private static async Task ExecuteBodyAsync(
        Func<int, IDispatcherService, Task> body,
        int uiThreadId,
        IDispatcherService dispatcher,
        SingleThreadUiSynchronizationContext syncContext,
        TaskCompletionSource done)
    {
        try
        {
            await body(uiThreadId, dispatcher);
            done.TrySetResult();
        }
        catch (Exception ex)
        {
            done.TrySetException(ex);
        }
        finally
        {
            syncContext.Complete();
        }
    }

    private sealed class BlockingSymbolDataService : IDataService
    {
        private readonly Func<string, Task<IReadOnlyList<CandleData>>> _onLoad;

        public BlockingSymbolDataService(Func<string, Task<IReadOnlyList<CandleData>>> onLoad)
        {
            _onLoad = onLoad;
        }

        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
            => _onLoad(symbol);
    }

    private sealed class SingleThreadUiSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!_queue.IsAddingCompleted)
            {
                _queue.Add((d, state));
            }
        }

        public void RunLoop()
        {
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                item.Callback(item.State);
            }
        }

        public void Complete() => _queue.CompleteAdding();

        public void Dispose() => _queue.Dispose();
    }

    private sealed class UiThreadStrictDispatcher : IDispatcherService
    {
        private readonly SingleThreadUiSynchronizationContext _syncContext;
        private readonly int _uiThreadId;

        public UiThreadStrictDispatcher(SingleThreadUiSynchronizationContext syncContext, int uiThreadId)
        {
            _syncContext = syncContext;
            _uiThreadId = uiThreadId;
        }

        public void Post(Action action)
        {
            if (CheckAccess())
            {
                action();
            }
            else
            {
                _syncContext.Post(_ => action(), null);
            }
        }

        public void Post<T>(Action<T> action, T state)
        {
            if (CheckAccess())
            {
                action(state);
            }
            else
            {
                _syncContext.Post(_ => action(state), null);
            }
        }

        public Task PostAsync(Func<Task> action) => CheckAccess() ? action() : Task.Run(action);

        public Task PostAsync<TState>(Func<TState, Task> action, TState state) => CheckAccess() ? action(state) : Task.Run(() => action(state));

        public bool CheckAccess() => Environment.CurrentManagedThreadId == _uiThreadId;

        public void VerifyAccess()
        {
            if (!CheckAccess())
            {
                throw new InvalidOperationException("Call from invalid thread");
            }
        }
    }
}
