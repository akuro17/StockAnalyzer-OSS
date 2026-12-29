using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using Xunit;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using Microsoft.Extensions.Logging;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("EditTransactionDialogCache State")]
public class PortfolioSummaryViewModelTests
{
    private readonly Mock<IPortfolioManager> _mockPortfolioManager;
    private readonly Mock<IMarketDataProvider> _mockMarketDataProvider;
    private readonly IDispatcherService _dispatcherService;
    private readonly Mock<IMessenger> _mockMessenger;
    private readonly Mock<ILogger<PortfolioSummaryViewModel>> _mockLogger;
    private readonly Mock<IWatchlistManager> _mockWatchlistManager;
    private readonly Mock<StockAnalyzer.Avalonia.Services.IDialogService> _mockDialogService;
    private readonly Mock<IDesignTimeDetector> _mockDesignTimeDetector;
    private readonly Mock<ILocalizationService> _mockLocalizationService;
    private readonly Func<EditTransactionDialogViewModel> _dialogViewModelFactory;

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public PortfolioSummaryViewModelTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
        _mockPortfolioManager = new Mock<IPortfolioManager>();
        _mockMarketDataProvider = new Mock<IMarketDataProvider>();
        _dispatcherService = new SynchronousDispatcherService();
        _mockMessenger = new Mock<IMessenger>();
        _mockLogger = new Mock<ILogger<PortfolioSummaryViewModel>>();
        _mockWatchlistManager = new Mock<IWatchlistManager>();
        _mockDialogService = new Mock<StockAnalyzer.Avalonia.Services.IDialogService>();
        _mockDesignTimeDetector = new Mock<IDesignTimeDetector>();
        _mockLocalizationService = new Mock<ILocalizationService>();
        _dialogViewModelFactory = () => new EditTransactionDialogViewModel(_mockMarketDataProvider.Object, _dispatcherService, _mockLocalizationService.Object);
    }

    // Return the selection's own task so each barrier completion can be awaited, including a superseded request.
    private static Task SelectAsync(PortfolioSummaryViewModel vm, TreeNode node) =>
        (Task)typeof(PortfolioSummaryViewModel).GetMethod("EvaluateAndSelectNodeAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(vm, new object[] { node })!;

    private (PortfolioSummaryViewModel Vm, TestHelpers.QueuedDispatcherService Queue, List<PortfolioSelectedMessage> Published)
        SelectionHarness(params WatchlistProfile[] profiles) => SelectionHarness(false, profiles);

    private (PortfolioSummaryViewModel Vm, TestHelpers.QueuedDispatcherService Queue, List<PortfolioSelectedMessage> Published)
        SelectionHarness(bool drainStartup, params WatchlistProfile[] profiles)
    {
        var queue = new TestHelpers.QueuedDispatcherService();
        var messenger = new StrongReferenceMessenger();
        var messages = new List<PortfolioSelectedMessage>();
        messenger.Register<List<PortfolioSelectedMessage>, PortfolioSelectedMessage>(messages, static (list, msg) => list.Add(msg));
        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(profiles);
        foreach (var profile in profiles)
            _mockWatchlistManager.Setup(w => w.GetProfileById(profile.Id)).Returns(profile);
        _mockPortfolioManager.Setup(m => m.Evaluate(It.IsAny<Portfolio>(), It.IsAny<IReadOnlyDictionary<string, decimal>>(),
                It.IsAny<IReadOnlyDictionary<CurrencyCode, ExchangeRate>>(), It.IsAny<CurrencyCode>()))
            .Returns((Portfolio p, IReadOnlyDictionary<string, decimal> _, IReadOnlyDictionary<CurrencyCode, ExchangeRate> __, CurrencyCode ___) =>
                new PortfolioEvaluationResult(new PortfolioMetrics(p.CashBalance, 0m, 0m, p.CashBalance, 0m),
                    new Dictionary<string, decimal>(), new Dictionary<string, decimal>()));
        var vm = new PortfolioSummaryViewModel(_mockPortfolioManager.Object, _mockMarketDataProvider.Object, queue,
            messenger, _mockLogger.Object, _mockWatchlistManager.Object, _mockDialogService.Object, _dialogViewModelFactory,
            _mockDesignTimeDetector.Object, _mockLocalizationService.Object);
        if (drainStartup) queue.RunAll();
        else queue.Discard(); // Drive named selections rather than the root automatically posted by the constructor.
        return (vm, queue, messages);
    }

    private static WatchlistProfile QuoteProfile(params string[] tickers) =>
        new(Guid.NewGuid(), "Quotes", IndicatorColor.Gray, true,
            items: tickers.Select(t => new WatchlistItem(t, DateTimeOffset.UnixEpoch)).ToArray());

    private void UseRealEvaluation()
    {
        var manager = new PortfolioManager(); // Defaults to NullUserPortfolioRepository; no database access.
        _mockPortfolioManager.Setup(m => m.Evaluate(It.IsAny<Portfolio>(), It.IsAny<IReadOnlyDictionary<string, decimal>>(),
                It.IsAny<IReadOnlyDictionary<CurrencyCode, ExchangeRate>>(), It.IsAny<CurrencyCode>()))
            .Returns((Portfolio p, IReadOnlyDictionary<string, decimal> prices,
                IReadOnlyDictionary<CurrencyCode, ExchangeRate> rates, CurrencyCode currency) =>
                manager.Evaluate(p, prices, rates, currency));
    }

    private int ManagerCalls(string name) => _mockPortfolioManager.Invocations.Count(i => i.Method.Name == name);

    private string[] ErrorLogs() => _mockLogger.Invocations
        .Where(i => i.Method.Name == "Log" && Equals(i.Arguments[0], LogLevel.Error))
        .Select(i => i.Arguments[2].ToString()!).ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Selection_StrictSecondQuoteMissing_RejectsWholeSelection(bool aggregate)
    {
        var profile = QuoteProfile("ABC");
        var (vm, queue, messages) = SelectionHarness(profile);
        using var lifetime = vm;
        UseRealEvaluation();
        _mockPortfolioManager.Setup(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync((Portfolio)null!);
        var calls = new List<string>();
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .Returns((IEnumerable<string> keys) =>
            {
                var prices = new Dictionary<string, decimal>();
                if (calls.Count == 0) prices["ABC"] = 12.5m;
                calls.Add($"{string.Join(",", keys)}=>{string.Join(",", prices.Select(kv => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{kv.Key}:{kv.Value}")))}");
                return Task.FromResult<IReadOnlyDictionary<string, decimal>>(prices);
            });
        int errors = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.HasError) && vm.HasError) errors++; };
        await SelectAsync(vm, new TreeNode(profile.Id, profile.Name, aggregate));
        queue.RunAll();

        var row = vm.Positions.FirstOrDefault();
        var evals = ManagerCalls(nameof(IPortfolioManager.Evaluate));
        var saves = ManagerCalls(nameof(IPortfolioManager.SavePortfolioAsync));
        var logs = ErrorLogs();
        _output.WriteLine($"aggregate={aggregate}; quotes=[{string.Join(" / ", calls)}]; evaluate={evals}; rows={vm.Positions.Count}; " +
            $"quantity={row?.Quantity}; cost={row?.AveragePrice}; current={row?.CurrentPrice}; value={row?.MarketValue}; " +
            $"pnl={row?.UnrealizedPnL}; rate={row?.PnLRate}; metrics={vm.Metrics}; busy={vm.IsLoading}; error={vm.HasError}; " +
            $"errorTransitions={errors}; log=[{string.Join(",", logs)}]; published={messages.Count}; saves={saves}");
        Assert.Equal(new[] { "ABC=>ABC:12.5", "ABC=>" }, calls);
        Assert.Equal(0, evals);
        Assert.Equal(new[] { "Portfolio load failed (Evaluation)." }, logs);
        Assert.True(vm.HasError);
        Assert.Equal(1, errors);
        Assert.False(vm.IsLoading);
        Assert.Empty(vm.Positions);
        Assert.Equal(default(PortfolioMetrics), vm.Metrics);
        Assert.Empty(messages);
        Assert.Equal(0, saves);
    }

    private static Dictionary<string, decimal> AbcPrice(decimal price) => new() { ["ABC"] = price };

    [Theory]
    [InlineData(true, 0, 0, -1250, -100)]
    [InlineData(false, 0, 0, -1250, -100)]
    [InlineData(true, 14, 1400, 150, 12)]
    [InlineData(false, 14, 1400, 150, 12)]
    public async Task Selection_UsesPresentSecondQuote(bool aggregate, int price, int value, int pnl, int rate)
    {
        var p = QuoteProfile("ABC");
        var (vm, queue, messages) = SelectionHarness(p);
        using var lifetime = vm;
        UseRealEvaluation();
        _mockMarketDataProvider.SetupSequence(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(AbcPrice(12.5m)).ReturnsAsync(AbcPrice(price));
        await SelectAsync(vm, new TreeNode(p.Id, p.Name, aggregate));
        queue.RunAll();
        var row = Assert.Single(vm.Positions);
        Assert.Equal((100m, 12.5m, (decimal)price, (decimal)value, (decimal)pnl, (decimal)rate),
            (row.Quantity, row.AveragePrice, row.CurrentPrice, row.MarketValue, row.UnrealizedPnL, row.PnLRate));
        Assert.False(vm.HasError);
        Assert.False(vm.IsLoading);
        Assert.Empty(ErrorLogs());
        Assert.Single(messages);
        Assert.Equal(1, ManagerCalls(nameof(IPortfolioManager.Evaluate)));
        _mockMarketDataProvider.Verify(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()), Times.Exactly(2));
        _output.WriteLine($"first=12.5; second={price}; qty={row.Quantity}; current={row.CurrentPrice}; value={row.MarketValue}; pnl={row.UnrealizedPnL}; rate={row.PnLRate}");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("partial")]
    [InlineData("exception")]
    [InlineData("cancel")]
    [InlineData("complete")]
    public async Task Selection_ChecksOriginalRequiredGroupsOnly(string response)
    {
        var p = QuoteProfile("abc", "ABC", "XYZ", "AAPL");
        var (vm, queue, messages) = SelectionHarness(p);
        using var lifetime = vm;
        UseRealEvaluation();
        var calls = new List<string[]>();
        var first = AbcPrice(12.5m);
        first["XYZ"] = 0m; // Zero cost does not make this required group optional.
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .Returns((IEnumerable<string> keys) =>
            {
                calls.Add(keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
                if (calls.Count == 1) return Task.FromResult<IReadOnlyDictionary<string, decimal>>(first);
                return response switch
                {
                    "exception" => Task.FromException<IReadOnlyDictionary<string, decimal>>(new InvalidOperationException()),
                    "cancel" => Task.FromCanceled<IReadOnlyDictionary<string, decimal>>(new System.Threading.CancellationToken(true)),
                    "null" => Task.FromResult<IReadOnlyDictionary<string, decimal>>(null!),
                    "partial" => Task.FromResult<IReadOnlyDictionary<string, decimal>>(AbcPrice(14m)),
                    _ => Task.FromResult<IReadOnlyDictionary<string, decimal>>(new Dictionary<string, decimal> { ["XYZ"] = 1m, ["ABC"] = 14m })
                };
            });
        int errors = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.HasError) && vm.HasError) errors++; };
        await SelectAsync(vm, new TreeNode(p.Id, p.Name, false));
        queue.RunAll();
        Assert.Equal(2, calls.Count);
        Assert.Equal(new[] { "ABC", "XYZ" }, calls[0]);
        Assert.Equal(new[] { "AAPL", "ABC", "XYZ" }, calls[1]);
        bool success = response == "complete";
        bool error = !success && response != "cancel";
        Assert.Equal(success ? 1 : 0, ManagerCalls(nameof(IPortfolioManager.Evaluate)));
        Assert.Equal(error ? new[] { "Portfolio load failed (Evaluation)." } : Array.Empty<string>(), ErrorLogs());
        Assert.Equal(error ? 1 : 0, errors);
        Assert.Equal(error, vm.HasError);
        Assert.False(vm.IsLoading);
        Assert.Equal(success ? 1 : 0, messages.Count);
        Assert.Equal(0, ManagerCalls(nameof(IPortfolioManager.SavePortfolioAsync)));
        if (success)
        {
            Assert.Equal(3, vm.Positions.Count);
            var abc = vm.Positions.Single(x => x.Symbol == "ABC");
            Assert.Equal((200m, 2800m, 300m), (abc.Quantity, abc.MarketValue, abc.UnrealizedPnL));
            Assert.Equal(100m, vm.Positions.Single(x => x.Symbol == "XYZ").MarketValue);
            Assert.Equal(18000m, vm.Positions.Single(x => x.Symbol == "AAPL").MarketValue);
        }
        else
        {
            Assert.Empty(vm.Positions);
            Assert.Equal(default(PortfolioMetrics), vm.Metrics);
        }
        _output.WriteLine($"second={response}; requests={string.Join(" / ", calls.Select(c => string.Join(",", c)))}; evaluations={ManagerCalls(nameof(IPortfolioManager.Evaluate))}; errors={errors}; rows={vm.Positions.Count}; published={messages.Count}");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Selection_DatabaseAndPredefinedOnlyReachSharedEvaluation(bool fromDatabase, bool nullMap)
    {
        var p = QuoteProfile(fromDatabase ? "ABC" : "AAPL");
        var (vm, queue, messages) = SelectionHarness(p);
        using var lifetime = vm;
        UseRealEvaluation();
        if (fromDatabase)
        {
            var manager = new PortfolioManager();
            var trade = new Transaction(DateTimeOffset.UnixEpoch, TransactionType.Long, "ABC", 100m, 12.5m, 1250m);
            var saved = new Portfolio(98750m, history: new[] { trade });
            _mockPortfolioManager.Setup(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(saved);
            _mockPortfolioManager.Setup(m => m.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(), PortfolioAccountingDefaults.CostBasis))
                .Returns((decimal cash, IReadOnlyList<Transaction> history, CostBasisMethod method) => manager.RebuildPortfolio(cash, history, method));
        }
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(nullMap ? null! : new Dictionary<string, decimal>());
        await SelectAsync(vm, new TreeNode(p.Id, p.Name, false));
        queue.RunAll();
        Assert.Equal(fromDatabase ? 1 : 0, ManagerCalls(nameof(IPortfolioManager.RebuildPortfolio)));
        _mockMarketDataProvider.Verify(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()), Times.Once);
        Assert.Equal(1, ManagerCalls(nameof(IPortfolioManager.Evaluate)));
        _output.WriteLine($"DB={fromDatabase}; secondNull={nullMap}; evaluations=1; published={messages.Count}; error={vm.HasError}");
        if (nullMap) return; // No extra rejection; a null map need not succeed in the shared evaluator.
        var row = Assert.Single(vm.Positions);
        Assert.False(vm.HasError);
        Assert.Single(messages);
        Assert.Equal((100m, fromDatabase ? 12.5m : 180m, 0m, fromDatabase ? 1250m : 18000m, 0m),
            (row.Quantity, row.AveragePrice, row.CurrentPrice, row.MarketValue, row.UnrealizedPnL));
        _output.WriteLine($"quantity={row.Quantity}; cost={row.AveragePrice}; current={row.CurrentPrice}; value={row.MarketValue}; pnl={row.UnrealizedPnL}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selection_QueuedMissingPriceFailureCannotAffectNewOwner(bool newSelection)
    {
        var p = QuoteProfile("ABC");
        var (vm, queue, messages) = SelectionHarness(p);
        using var lifetime = vm;
        UseRealEvaluation();
        var node = new TreeNode(p.Id, p.Name, false);
        var gate = new TaskCompletionSource<IReadOnlyDictionary<string, decimal>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var quotes = _mockMarketDataProvider.SetupSequence(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(AbcPrice(12.5m)).ReturnsAsync(new Dictionary<string, decimal>());
        if (newSelection) quotes.ReturnsAsync(AbcPrice(12.5m));
        quotes.Returns(gate.Task);
        await SelectAsync(vm, node);
        var newer = newSelection ? SelectAsync(vm, new TreeNode(Guid.NewGuid(), "New", true)) : vm.RefreshDataAsync(force: true);
        Assert.False(newer.IsCompleted);
        queue.RunAll();
        Assert.True(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Empty(ErrorLogs());
        Assert.Empty(vm.Positions);
        Assert.Empty(messages);
        gate.SetResult(AbcPrice(14m));
        await newer.WaitAsync(TimeSpan.FromSeconds(5));
        queue.RunAll();
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Empty(ErrorLogs());
        Assert.Single(messages);
        Assert.Equal(1400m, Assert.Single(vm.Positions).MarketValue);
        Assert.Equal(1, ManagerCalls(nameof(IPortfolioManager.Evaluate)));
        _output.WriteLine($"newSelection={newSelection}; staleErrors=0; current=14; value={vm.Positions[0].MarketValue}; published={messages.Count}");
    }

    [Fact]
    public async Task Selection_PriceRecoveryPublishesOnceAndLaterMissingRefreshKeepsValues()
    {
        var p = QuoteProfile("ABC");
        var (vm, queue, messages) = SelectionHarness(p);
        using var lifetime = vm;
        UseRealEvaluation();
        _mockMarketDataProvider.SetupSequence(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(AbcPrice(12.5m)).ReturnsAsync(new Dictionary<string, decimal>())
            .ReturnsAsync(AbcPrice(14m)).ReturnsAsync(new Dictionary<string, decimal>());
        await SelectAsync(vm, new TreeNode(p.Id, p.Name, false));
        queue.RunAll();
        Assert.True(vm.HasError);
        Assert.Empty(messages);
        Assert.Empty(vm.Positions);
        await vm.RefreshDataAsync(force: true);
        queue.RunAll();
        Assert.False(vm.HasError);
        Assert.Single(messages);
        var metrics = vm.Metrics;
        var row = Assert.Single(vm.Positions);
        Assert.Equal((14m, 1400m, 150m, 12m), (row.CurrentPrice, row.MarketValue, row.UnrealizedPnL, row.PnLRate));
        await vm.RefreshDataAsync(force: true);
        queue.RunAll();
        Assert.True(vm.HasError);
        Assert.False(vm.IsLoading);
        Assert.Equal(metrics, vm.Metrics);
        Assert.Same(row, Assert.Single(vm.Positions));
        Assert.Equal((14m, 1400m, 150m, 12m), (row.CurrentPrice, row.MarketValue, row.UnrealizedPnL, row.PnLRate));
        Assert.Single(messages);
        Assert.Equal(1, ManagerCalls(nameof(IPortfolioManager.Evaluate)));
        Assert.Equal(2, ErrorLogs().Length);
        _mockMarketDataProvider.Verify(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()), Times.Exactly(4));
        _output.WriteLine($"missing -> 14 -> missing; errors=2; evaluations=1; latest retained value={row.MarketValue}; latest pnl={row.UnrealizedPnL}; published={messages.Count}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Selection_PartialPricesRejectEntireSelection_WithOneVisibleError(bool aggregate)
    {
        var p = new WatchlistProfile(Guid.NewGuid(), "P", IndicatorColor.Gray, true, items: new[] {
            new WatchlistItem("AAPL", DateTimeOffset.UnixEpoch), new WatchlistItem("UNKNOWN", DateTimeOffset.UnixEpoch) });
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new Dictionary<string, decimal> { ["AAPL"] = 999m });
        var (vm, queue, messages) = SelectionHarness(p);
        using var lifetime = vm;
        int errors = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.HasError) && vm.HasError) errors++; };
        await SelectAsync(vm, new TreeNode(p.Id, "P", aggregate));
        queue.RunAll();

        Assert.False(vm.IsLoading);
        Assert.True(vm.HasError);
        Assert.Equal(1, errors);
        var logs = _mockLogger.Invocations.Where(i => i.Method.Name == "Log" && Equals(i.Arguments[0], LogLevel.Error)).ToArray();
        var entry = Assert.Single(logs);
        Assert.Null(entry.Arguments[3]);
        Assert.Equal("Portfolio load failed (ProfileValuation).", entry.Arguments[2].ToString());
        _output.WriteLine($"aggregate={aggregate}; errors={errors}; busy={vm.IsLoading}; published={messages.Count}; visibleRows={vm.Positions.Count}; log={entry.Arguments[2]}");
        Assert.Empty(vm.Positions);
        Assert.Empty(messages);
        _mockPortfolioManager.Verify(m => m.SavePortfolioAsync(It.IsAny<Portfolio>(), It.IsAny<System.Threading.CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Selection_AbaSupersedesOldSuccessAndError_EvenWithOldDispatcherCallbacks()
    {
        var p = new WatchlistProfile(Guid.NewGuid(), "P", IndicatorColor.Gray, true, items: new[] {
            new WatchlistItem("XYZ", DateTimeOffset.UnixEpoch) });
        var a = new TreeNode(p.Id, "A", false);
        var b = new TreeNode(Guid.NewGuid(), "B", true);
        var lateDb = new TaskCompletionSource<Portfolio>(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockPortfolioManager.SetupSequence(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync((Portfolio)null!).Returns(new ValueTask<Portfolio>(lateDb.Task)).ReturnsAsync((Portfolio)null!);
        decimal quote = 10m;
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .Returns(() => Task.FromResult<IReadOnlyDictionary<string, decimal>>(new Dictionary<string, decimal> { ["XYZ"] = quote }));
        var (vm, queue, messages) = SelectionHarness(p);
        using var lifetime = vm;
        await SelectAsync(vm, a); // Old A has queued its values and message, neither delivered.
        var oldB = SelectAsync(vm, b);
        quote = 25m;
        var currentDb = new TaskCompletionSource<Portfolio>(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockPortfolioManager.Setup(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>())).Returns(new ValueTask<Portfolio>(currentDb.Task));
        var currentA = SelectAsync(vm, a);
        lateDb.SetException(new InvalidOperationException("private-path: do not display"));
        await oldB.WaitAsync(TimeSpan.FromSeconds(5));
        queue.RunAll();
        Assert.True(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Empty(messages);
        Assert.Empty(vm.Positions);
        Assert.Equal(0m, vm.CashBalance);

        currentDb.SetResult(null!);
        await currentA.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsLoading); // The downstream evaluation callback still owns success completion.
        queue.RunAll();
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Equal(97500m, vm.CashBalance);
        var msg = Assert.Single(messages);
        Assert.Equal(a.NodeId, msg.SelectionId);
        Assert.Equal(25m, msg.Portfolio.Positions["XYZ"].AverageCostPerUnit);
        _output.WriteLine($"A1=10; B=late error; A2=25; messages={messages.Count}; qty={msg.Portfolio.Positions["XYZ"].Quantity}; cash={vm.CashBalance}; busy={vm.IsLoading}; error={vm.HasError}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selection_LateFactoryResultCannotReplaceOrClearNewerSuccess(bool cancelOlder)
    {
        var p = new WatchlistProfile(Guid.NewGuid(), "A", IndicatorColor.Gray, true,
            items: new[] { new WatchlistItem("OLD", DateTimeOffset.UnixEpoch) });
        var gate = new TaskCompletionSource<IReadOnlyDictionary<string, decimal>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .Returns((IEnumerable<string> tickers) => tickers.Contains("OLD")
                ? gate.Task : Task.FromResult<IReadOnlyDictionary<string, decimal>>(new Dictionary<string, decimal>()));
        var (vm, queue, messages) = SelectionHarness(p);
        using var lifetime = vm;
        var old = SelectAsync(vm, new TreeNode(p.Id, "A", false));
        Assert.False(old.IsCompleted);
        var next = new TreeNode(Guid.NewGuid(), "B", false); // Missing profile is the established Empty result.
        await SelectAsync(vm, next);
        queue.RunAll();
        Assert.Equal(next.NodeId, Assert.Single(messages).SelectionId);
        if (cancelOlder) gate.SetCanceled();
        else gate.SetResult(new Dictionary<string, decimal> { ["OLD"] = 123m });
        await old.WaitAsync(TimeSpan.FromSeconds(5));
        queue.RunAll();
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Empty(vm.Positions);
        Assert.Equal(0m, vm.NetAssets);
        Assert.Equal(next.NodeId, Assert.Single(messages).SelectionId);
    }

    [Fact]
    public void Selection_ChangingPropertyDiscardsQueuedError_AndDatabaseTakesPrecedence()
    {
        var p = new WatchlistProfile(Guid.NewGuid(), "A", IndicatorColor.Gray, true,
            items: new[] { new WatchlistItem("ABC", DateTimeOffset.UnixEpoch) });
        var saved = new Portfolio(1234m);
        _mockPortfolioManager.SetupSequence(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("secret")).ReturnsAsync(saved);
        _mockPortfolioManager.Setup(m => m.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(),
            PortfolioAccountingDefaults.CostBasis)).Returns(saved);
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new Dictionary<string, decimal>());
        var (vm, queue, messages) = SelectionHarness(p);
        using var lifetime = vm;
        int errors = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.HasError) && vm.HasError) errors++; };
        vm.SelectedNode = new TreeNode(p.Id, "A", false);
        vm.SelectedNode = new TreeNode(p.Id, "A again", false);
        queue.RunAll();
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Equal(0, errors);
        Assert.Equal(1234m, vm.CashBalance);
        Assert.Same(saved, Assert.Single(messages).Portfolio);
        _mockMarketDataProvider.Verify(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()), Times.Once); // Only evaluation, never reconstruction.
    }

    [Fact]
    public async Task Selection_CurrentCancellationEndsBusyWithoutAnErrorOrPublishedValue()
    {
        _mockPortfolioManager.Setup(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        var (vm, queue, messages) = SelectionHarness();
        using var lifetime = vm;
        await SelectAsync(vm, new TreeNode(Guid.NewGuid(), "P", true));
        queue.RunAll();
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Empty(messages);
    }

    [Fact]
    public async Task Retry1_StartupRootLoadRecoversOnRefreshAfterTransientDatabaseError()
    {
        var saved = new Portfolio(1234m);
        _mockPortfolioManager.SetupSequence(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("startup private path")).ReturnsAsync(saved);
        _mockPortfolioManager.Setup(m => m.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(),
            PortfolioAccountingDefaults.CostBasis)).Returns(saved);
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new Dictionary<string, decimal>());
        var (vm, queue, messages) = SelectionHarness(true);
        using var lifetime = vm;
        Assert.True(vm.SelectedNode!.IsAggregate);
        Assert.True(vm.HasError);
        Assert.False(vm.IsLoading);
        Assert.Empty(messages);
        await vm.RefreshDataAsync(); // Same entry the periodic update uses; no elapsed clock assumption.
        queue.RunAll();
        Assert.False(vm.HasError);
        Assert.False(vm.IsLoading);
        Assert.Equal(1234m, vm.CashBalance);
        Assert.Same(saved, Assert.Single(messages).Portfolio);
        _mockPortfolioManager.Verify(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()), Times.Exactly(2));
        _output.WriteLine($"initial DB failure -> refresh: cash={vm.CashBalance}; busy={vm.IsLoading}; error={vm.HasError}; published={messages.Count}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry1_SameSelectionOlderQueuedEvaluationCannotPublishOrNotify(bool olderFails)
    {
        var p = new WatchlistProfile(Guid.NewGuid(), "P", IndicatorColor.Gray, true,
            items: new[] { new WatchlistItem("AAPL", DateTimeOffset.UnixEpoch) });
        var saved = new Portfolio(500m);
        _mockPortfolioManager.Setup(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(saved);
        _mockPortfolioManager.Setup(m => m.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(),
            PortfolioAccountingDefaults.CostBasis)).Returns(saved);
        var provider = _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()));
        provider.ReturnsAsync(new Dictionary<string, decimal> { ["AAPL"] = 100m });
        var (vm, queue, messages) = SelectionHarness(true, p);
        using var lifetime = vm;
        decimal evaluated = 0m;
        _mockPortfolioManager.Setup(m => m.Evaluate(It.IsAny<Portfolio>(), It.IsAny<IReadOnlyDictionary<string, decimal>>(),
                It.IsAny<IReadOnlyDictionary<CurrencyCode, ExchangeRate>>(), It.IsAny<CurrencyCode>()))
            .Returns((Portfolio _, IReadOnlyDictionary<string, decimal> prices, IReadOnlyDictionary<CurrencyCode, ExchangeRate> __, CurrencyCode ___) =>
                new PortfolioEvaluationResult(new PortfolioMetrics(prices["AAPL"], 0m, 0m, prices["AAPL"], 0m),
                    new Dictionary<string, decimal>(), new Dictionary<string, decimal>()));
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Metrics)) evaluated = vm.CashBalance; };
        if (olderFails) provider.ThrowsAsync(new InvalidOperationException("old refresh"));
        else provider.ReturnsAsync(new Dictionary<string, decimal> { ["AAPL"] = 200m });
        await vm.RefreshDataAsync(force: true); // Queues a success or error callback; do not deliver yet.
        var newer = new TaskCompletionSource<IReadOnlyDictionary<string, decimal>>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Returns(newer.Task);
        var refreshing = vm.RefreshDataAsync(force: true);
        Assert.False(refreshing.IsCompleted);
        queue.RunAll(); // Old callback runs while newer quote request is pending.
        Assert.False(vm.HasError);
        Assert.Equal(500m, vm.CashBalance);
        Assert.Equal(0m, evaluated);
        newer.SetResult(new Dictionary<string, decimal> { ["AAPL"] = 300m });
        await refreshing.WaitAsync(TimeSpan.FromSeconds(5));
        queue.RunAll();
        Assert.False(vm.HasError);
        Assert.Equal(300m, vm.CashBalance);
        Assert.Single(messages);
        _output.WriteLine($"olderFails={olderFails}; retained=500; newer=300; actual={vm.CashBalance}; error={vm.HasError}; published={messages.Count}");
    }

    [Fact]
    public async Task Retry1_InitialSelectionPublicationBelongsToNewestEvaluation()
    {
        var saved = new Portfolio(1234m);
        _mockPortfolioManager.Setup(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(saved);
        _mockPortfolioManager.Setup(m => m.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(),
            PortfolioAccountingDefaults.CostBasis)).Returns(saved);
        var provider = _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()));
        provider.ReturnsAsync(new Dictionary<string, decimal>());
        var (vm, queue, messages) = SelectionHarness();
        using var lifetime = vm;
        var root = new TreeNode(Guid.NewGuid(), "R", true);
        vm.SelectedNode = root; // Selection evaluation and publication are queued, not applied.
        var gate = new TaskCompletionSource<IReadOnlyDictionary<string, decimal>>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Returns(gate.Task);
        var newer = vm.RefreshDataAsync(force: true);
        Assert.False(newer.IsCompleted);
        queue.RunAll();
        Assert.True(vm.IsLoading);
        Assert.Empty(messages);
        Assert.Equal(0m, vm.CashBalance);
        gate.SetResult(new Dictionary<string, decimal>());
        await newer.WaitAsync(TimeSpan.FromSeconds(5));
        queue.RunAll();
        Assert.False(vm.IsLoading);
        Assert.Equal(1234m, vm.CashBalance);
        Assert.Equal(root.NodeId, Assert.Single(messages).SelectionId);
        _output.WriteLine($"first evaluation superseded before delivery; cash={vm.CashBalance}; published={messages.Count}; busy={vm.IsLoading}");
    }

    [Fact]
    public async Task Retry1_FailedNewSelectionClearsAllPriorDisplayedTotals()
    {
        var p = new WatchlistProfile(Guid.NewGuid(), "B", IndicatorColor.Gray, true,
            items: new[] { new WatchlistItem("MISSING", DateTimeOffset.UnixEpoch) });
        var saved = new Portfolio(1200m, totalRealizedPnL: 40m,
            cashBalances: new Dictionary<CurrencyCode, decimal> { [CurrencyCode.JPY] = 1200m, [CurrencyCode.USD] = 5m });
        _mockPortfolioManager.SetupSequence(m => m.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(saved).ReturnsAsync((Portfolio)null!);
        _mockPortfolioManager.Setup(m => m.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(),
            PortfolioAccountingDefaults.CostBasis)).Returns(saved);
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new Dictionary<string, decimal>());
        var (vm, queue, messages) = SelectionHarness(false, p);
        using var lifetime = vm;
        _mockPortfolioManager.Setup(m => m.Evaluate(It.IsAny<Portfolio>(), It.IsAny<IReadOnlyDictionary<string, decimal>>(),
                It.IsAny<IReadOnlyDictionary<CurrencyCode, ExchangeRate>>(), It.IsAny<CurrencyCode>()))
            .Returns(new PortfolioEvaluationResult(new PortfolioMetrics(1800m, 60m, 40m, 1200m, 2m / 3m),
                new Dictionary<string, decimal>(), new Dictionary<string, decimal>(), new[] { CurrencyCode.USD }));
        vm.SelectedNode = new TreeNode(Guid.NewGuid(), "A", true);
        queue.RunAll();
        Assert.Equal(1800m, vm.NetAssets);
        Assert.Equal(40m, vm.TotalRealizedPnL);
        Assert.Equal(2, vm.CurrencyCashBalances.Count);
        Assert.True(vm.HasUnconvertedNotice);
        vm.SelectedNode = new TreeNode(p.Id, p.Name, false);
        queue.RunAll();
        Assert.True(vm.HasError);
        Assert.Equal(default(PortfolioMetrics), vm.Metrics);
        Assert.Equal(0m, vm.TotalRealizedPnL);
        Assert.Empty(vm.CurrencyCashBalances);
        Assert.False(vm.IsCashStripVisible);
        Assert.Null(vm.UnconvertedNotice);
        Assert.Single(messages);
        _output.WriteLine($"A 1800/40/JPY+USD/notice -> B missing: metrics={vm.Metrics}; realized={vm.TotalRealizedPnL}; currencies={vm.CurrencyCashBalances.Count}; notice={vm.UnconvertedNotice ?? "null"}");
        await Task.CompletedTask;
    }

    [Fact]
    public void BuildGroups_ShouldCreateRootNode_AtStartup()
    {
        var profiles = new List<WatchlistProfile>
        {
            new WatchlistProfile(Guid.NewGuid(), "Tech Portfolio", IndicatorColor.Bullish, isPortfolio: true),
            new WatchlistProfile(Guid.NewGuid(), "Non-Portfolio Watchlist", IndicatorColor.Bullish, isPortfolio: false)
        };

        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(profiles);

        var viewModel = new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object
        );

        Assert.Single(viewModel.Groups);
        var rootNode = viewModel.Groups.First();
        Assert.Equal("Portfolios", rootNode.Name);
        Assert.True(rootNode.IsAggregate);

        // Only profiles with IsPortfolio == true should be children of Root
        Assert.Single(rootNode.Children);
        Assert.Equal("Tech Portfolio", rootNode.Children.First().Name);
        Assert.False(rootNode.Children.First().IsAggregate);
    }

    [Fact]
    public void OnWatchlistsChanged_ShouldDiffSyncNodesInPlace()
    {
        var activeProfiles = new List<WatchlistProfile>
        {
            new WatchlistProfile(Guid.NewGuid(), "Tech Portfolio", IndicatorColor.Bullish, isPortfolio: true)
        };

        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(activeProfiles);

        var viewModel = new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object
        );

        var rootNode = viewModel.Groups.First();
        Assert.Single(rootNode.Children);

        // Trigger change: add another portfolio and change name of first
        var updatedProfileId = activeProfiles[0].Id;
        var updatedProfiles = new List<WatchlistProfile>
        {
            new WatchlistProfile(updatedProfileId, "Renamed Tech Portfolio", IndicatorColor.Bullish, isPortfolio: true),
            new WatchlistProfile(Guid.NewGuid(), "Second Portfolio", IndicatorColor.Bullish, isPortfolio: true)
        };

        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(updatedProfiles);

        // Trigger event
        _mockWatchlistManager.Raise(w => w.WatchlistsChanged += null, EventArgs.Empty);

        Assert.Equal(2, rootNode.Children.Count);
        Assert.Equal("Renamed Tech Portfolio", rootNode.Children.First(n => n.NodeId == updatedProfileId).Name);
        Assert.Contains(rootNode.Children, n => n.Name == "Second Portfolio");
    }

    [Fact]
    public async Task AddTransactionCommand_ShouldShowDialog_AndRebuildPortfolio_WhenConfirmed()
    {
        var activeProfiles = new List<WatchlistProfile>();
        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(activeProfiles);

        var testPortfolio = new Portfolio(100000m, history: new List<Transaction>());
        _mockPortfolioManager.Setup(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(), PortfolioAccountingDefaults.CostBasis))
            .Returns(testPortfolio);

        var viewModel = new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object
        );

        var expectedTransaction = new Transaction(
            DateTimeOffset.UtcNow,
            TransactionType.Long,
            "AAPL",
            10,
            150m,
            1500m
        );

        _mockDialogService.Setup(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>()))
            .ReturnsAsync(expectedTransaction);

        // Act
        await viewModel.AddTransactionCommand.ExecuteAsync("Long");

        // Assert
        _mockDialogService.Verify(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>()), Times.Once);
        _mockPortfolioManager.Verify(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.Is<IReadOnlyList<Transaction>>(list => list.Contains(expectedTransaction)), PortfolioAccountingDefaults.CostBasis), Times.Once);
        _mockPortfolioManager.Verify(p => p.SavePortfolioAsync(It.IsAny<Portfolio>(), It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DeleteTransactionsCommand_ShouldShowConfirmation_AndRemoveTransactions_WhenConfirmed()
    {
        // Arrange
        var activeProfiles = new List<WatchlistProfile>();
        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(activeProfiles);

        var t1 = new Transaction(DateTimeOffset.UtcNow.AddDays(-1), TransactionType.Deposit, null, 0, 0, 1000m);
        var t2 = new Transaction(DateTimeOffset.UtcNow, TransactionType.Long, "AAPL", 10, 150m, 1500m);

        var testPortfolio = new Portfolio(1000m, history: new List<Transaction> { t1, t2 });
        _mockPortfolioManager.Setup(p => p.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(testPortfolio);

        _mockPortfolioManager.Setup(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(), PortfolioAccountingDefaults.CostBasis))
            .Returns((decimal cash, IReadOnlyList<Transaction> hist, CostBasisMethod method) => new Portfolio(cash, history: hist.ToList()));

        _mockDialogService.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);

        var viewModel = new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object
        );

        // Act
        await viewModel.DeleteTransactionsCommand.ExecuteAsync(new List<Transaction> { t1 });

        // Assert
        _mockDialogService.Verify(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        _mockPortfolioManager.Verify(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.Is<IReadOnlyList<Transaction>>(list => !list.Contains(t1) && list.Contains(t2)), PortfolioAccountingDefaults.CostBasis), Times.Once);
        _mockPortfolioManager.Verify(p => p.SavePortfolioAsync(It.IsAny<Portfolio>(), It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    private PortfolioSummaryViewModel CreateViewModelForAddCommand()
    {
        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());
        _mockPortfolioManager.Setup(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(), PortfolioAccountingDefaults.CostBasis))
            .Returns(new Portfolio(0m, history: new List<Transaction>()));
        return new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object);
    }

    [Theory]
    [InlineData("99")]
    [InlineData("-1")]
    [InlineData("")]
    [InlineData("Foo")]
    public async Task AddTransactionCommand_WithATypeThatIsNoMember_DoesNotOpenTheDialog(string type)
    {
        var viewModel = CreateViewModelForAddCommand();

        await viewModel.AddTransactionCommand.ExecuteAsync(type);

        _mockDialogService.Verify(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>()), Times.Never);
    }

    [Theory]
    [InlineData("Deposit", TransactionType.Deposit)]
    [InlineData("Withdrawal", TransactionType.Withdrawal)]
    [InlineData("Long", TransactionType.Long)]
    [InlineData("Buy", TransactionType.Long)]   // an alias of a defined member stays accepted
    public async Task AddTransactionCommand_WithADefinedType_OpensTheDialogOfThatType(string type, TransactionType expected)
    {
        var viewModel = CreateViewModelForAddCommand();
        TransactionType? opened = null;
        _mockDialogService.Setup(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>()))
            .Returns<EditTransactionDialogViewModel>(dialog =>
            {
                opened = dialog.Type;
                return Task.FromResult<Transaction?>(null);
            });

        await viewModel.AddTransactionCommand.ExecuteAsync(type);

        Assert.Equal(expected, opened);
    }

    [Fact]
    public async Task EditTransactionCommand_ShouldOpenTheDialogWithCurrencyAndRate_AndKeepIdAndRelatedId()
    {
        // Arrange: a stored JPY transaction; the dialog's own default currency (USD) differs from it.
        EditTransactionDialogViewModel.ResetCache();
        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());

        var id = Guid.NewGuid();
        var relatedId = Guid.NewGuid();
        var executedAt = DateTimeOffset.UtcNow.AddDays(-2);
        var original = new Transaction(
            executedAt, TransactionType.ExitLong, "7203", 100m, 2100m, 0m, 15m, "memo", null, null, id, relatedId,
            price: new Money(2100m, CurrencyCode.JPY),
            commission: new Money(15m, CurrencyCode.JPY),
            appliedRate: new ExchangeRate(CurrencyCode.JPY, CurrencyCode.USD, 0.0067m, executedAt.UtcDateTime));

        _mockPortfolioManager.Setup(p => p.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new Portfolio(1000m, history: new List<Transaction> { original }));
        _mockPortfolioManager.Setup(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(), PortfolioAccountingDefaults.CostBasis))
            .Returns((decimal cash, IReadOnlyList<Transaction> hist, CostBasisMethod method) => new Portfolio(cash, history: hist.ToList()));

        CurrencyCode? currencyShownInDialog = null;
        decimal? rateShownInDialog = null;
        _mockDialogService.Setup(d => d.ShowEditTransactionDialogAsync(It.IsAny<EditTransactionDialogViewModel>()))
            .Returns<EditTransactionDialogViewModel>(dialog =>
            {
                currencyShownInDialog = dialog.SelectedCurrency;
                rateShownInDialog = dialog.AppliedRateValue;
                dialog.SaveCommand.Execute(null);
                return Task.FromResult<Transaction?>(dialog.Result);
            });

        var viewModel = new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object
        );

        // Act
        await viewModel.EditTransactionCommand.ExecuteAsync(original);

        // Assert: the dialog showed the stored currency and rate, and the saved row replaced the old one under the same identity.
        Assert.Equal(CurrencyCode.JPY, currencyShownInDialog);
        Assert.Equal(0.0067m, rateShownInDialog);
        _mockPortfolioManager.Verify(p => p.RebuildPortfolio(
            It.IsAny<decimal>(),
            It.Is<IReadOnlyList<Transaction>>(list =>
                list.Count == 1
                && !ReferenceEquals(list[0], original) // the row saved by the dialog, not the stored one read for the first evaluation
                && list[0].Id == id
                && list[0].RelatedTransactionId == relatedId
                && list[0].Price.Currency == CurrencyCode.JPY
                && list[0].AppliedRate.HasValue
                && list[0].AppliedRate.Value.Rate == 0.0067m),
            PortfolioAccountingDefaults.CostBasis),
            Times.Once);
        _mockPortfolioManager.Verify(p => p.SavePortfolioAsync(It.IsAny<Portfolio>(), It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Evaluate_ShouldUseLastEnteredExchangeRatesFromHistory()
    {
        // Arrange
        var activeProfiles = new List<WatchlistProfile>();
        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(activeProfiles);

        var now = DateTime.UtcNow;
        var t1 = new Transaction(
            now.AddDays(-2), TransactionType.Buy, "AAPL", 10, 150m, 1500m,
            appliedRate: new ExchangeRate(CurrencyCode.USD, CurrencyCode.JPY, 140m, now.AddDays(-2))
        );
        var t2 = new Transaction(
            now.AddDays(-1), TransactionType.Buy, "MSFT", 5, 200m, 1000m,
            appliedRate: new ExchangeRate(CurrencyCode.USD, CurrencyCode.JPY, 145m, now.AddDays(-1))
        );

        var testPortfolio = new Portfolio(1000m, history: new List<Transaction> { t1, t2 });
        _mockPortfolioManager.Setup(p => p.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(testPortfolio);
        _mockPortfolioManager.Setup(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(), PortfolioAccountingDefaults.CostBasis))
            .Returns((decimal cash, IReadOnlyList<Transaction> hist, CostBasisMethod method) => new Portfolio(cash, history: hist.ToList()));

        IReadOnlyDictionary<CurrencyCode, ExchangeRate> capturedRates = null;
        _mockPortfolioManager.Setup(p => p.Evaluate(
                It.IsAny<Portfolio>(),
                It.IsAny<IReadOnlyDictionary<string, decimal>>(),
                It.IsAny<IReadOnlyDictionary<CurrencyCode, ExchangeRate>>(),
                It.IsAny<CurrencyCode>()))
            .Callback<Portfolio, IReadOnlyDictionary<string, decimal>, IReadOnlyDictionary<CurrencyCode, ExchangeRate>, CurrencyCode>(
                (p, prices, rates, baseCurrency) => capturedRates = rates)
            .Returns(new PortfolioEvaluationResult(new PortfolioMetrics(0, 0, 0, 0, 0), new Dictionary<string, decimal>(), new Dictionary<string, decimal>()));

        var viewModel = new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object
        );

        // Act
        var method = typeof(PortfolioSummaryViewModel).GetMethod("EvaluateAndSelectNodeAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        await (Task)method.Invoke(viewModel, new object[] { new TreeNode(Guid.NewGuid(), "Root", true) });

        // Assert
        Assert.NotNull(capturedRates);
        Assert.True(capturedRates.ContainsKey(CurrencyCode.USD));
        Assert.Equal(145m, capturedRates[CurrencyCode.USD].Rate);
    }

    private async Task<PortfolioSummaryViewModel> EvaluateWithResultAsync(Portfolio portfolio, IReadOnlyList<CurrencyCode>? unconverted)
    {
        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new Dictionary<string, decimal>());
        _mockPortfolioManager.Setup(p => p.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(portfolio);
        _mockPortfolioManager.Setup(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(), PortfolioAccountingDefaults.CostBasis)).Returns(portfolio);
        _mockPortfolioManager.Setup(p => p.Evaluate(
                It.IsAny<Portfolio>(),
                It.IsAny<IReadOnlyDictionary<string, decimal>>(),
                It.IsAny<IReadOnlyDictionary<CurrencyCode, ExchangeRate>>(),
                It.IsAny<CurrencyCode>()))
            .Returns(new PortfolioEvaluationResult(
                new PortfolioMetrics(0, 0, 0, 0, 0),
                new Dictionary<string, decimal>(),
                new Dictionary<string, decimal>(),
                unconverted));

        var viewModel = new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object
        );

        await SelectRootAndRefreshAsync(viewModel);
        return viewModel;
    }

    // Public surface only: selecting a node starts the evaluation, the forced refresh waits for it (the refresh semaphore serializes both).
    private static async Task SelectRootAndRefreshAsync(PortfolioSummaryViewModel viewModel)
    {
        viewModel.SelectedNode = new TreeNode(Guid.NewGuid(), "Root", true);
        await viewModel.RefreshDataAsync(force: true);
    }

    private static Portfolio PortfolioWithUsdAndEurPositions() => new Portfolio(
        0m,
        new Dictionary<string, Position>
        {
            { "AAPL", new Position("AAPL", 1m, 100m, false, new Money(100m, CurrencyCode.USD)) },
            { "SAP", new Position("SAP", 1m, 100m, false, new Money(100m, CurrencyCode.EUR)) },
            { "7203", new Position("7203", 1m, 100m, false, new Money(100m, CurrencyCode.JPY)) },
        });

    // History for the transaction-list tests: two cash flows and two trades of different tickers.
    private static (Portfolio Portfolio, Transaction Deposit, Transaction Withdrawal, Transaction Aapl, Transaction Msft) CashFlowsAndTwoTrades()
    {
        var now = DateTimeOffset.UtcNow;
        var deposit = new Transaction(now.AddDays(-4), TransactionType.Deposit, null, 0m, 0m, 1000m);
        var withdrawal = new Transaction(now.AddDays(-3), TransactionType.Withdrawal, null, 0m, 0m, 100m);
        var aapl = new Transaction(now.AddDays(-2), TransactionType.Long, "AAPL", 1m, 10m, 0m);
        var msft = new Transaction(now.AddDays(-1), TransactionType.Long, "MSFT", 1m, 20m, 0m);
        return (new Portfolio(0m, history: new List<Transaction> { deposit, withdrawal, aapl, msft }), deposit, withdrawal, aapl, msft);
    }

    // Selects either the root node or the first profile node, then waits for the evaluation; returns the rows of the Transactions list.
    private async Task<IReadOnlyList<Transaction>> TransactionRowsAsync(Portfolio portfolio, WatchlistProfile profile, bool selectProfile)
    {
        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile> { profile });
        _mockWatchlistManager.Setup(w => w.GetProfileById(profile.Id)).Returns(profile);
        _mockMarketDataProvider.Setup(m => m.GetLatestPricesAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new Dictionary<string, decimal>());
        _mockPortfolioManager.Setup(p => p.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(portfolio);
        _mockPortfolioManager.Setup(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(), PortfolioAccountingDefaults.CostBasis)).Returns(portfolio);
        _mockPortfolioManager.Setup(p => p.Evaluate(
                It.IsAny<Portfolio>(),
                It.IsAny<IReadOnlyDictionary<string, decimal>>(),
                It.IsAny<IReadOnlyDictionary<CurrencyCode, ExchangeRate>>(),
                It.IsAny<CurrencyCode>()))
            .Returns(new PortfolioEvaluationResult(new PortfolioMetrics(0, 0, 0, 0, 0), new Dictionary<string, decimal>(), new Dictionary<string, decimal>()));

        var viewModel = new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object);

        viewModel.SelectedNode = selectProfile
            ? new TreeNode(profile.Id, profile.Name, isAggregate: false)
            : new TreeNode(Guid.NewGuid(), "Root", isAggregate: true);
        await viewModel.RefreshDataAsync(force: true);
        return viewModel.Transactions.ToList();
    }

    [Fact]
    public async Task Transactions_OnTheRootNode_ShowEveryRow()
    {
        var (portfolio, deposit, withdrawal, aapl, msft) = CashFlowsAndTwoTrades();
        var profile = new WatchlistProfile(Guid.NewGuid(), "Tech", IndicatorColor.Bullish, isPortfolio: true,
            items: new[] { new WatchlistItem("AAPL", DateTimeOffset.UtcNow) });

        var rows = await TransactionRowsAsync(portfolio, profile, selectProfile: false);

        Assert.Equal(new[] { deposit, withdrawal, aapl, msft }, rows);
    }

    [Fact]
    public async Task Transactions_OnAProfileNode_ShowTheCashFlowsAndOnlyTheTradesOfItsTickers()
    {
        var (portfolio, deposit, withdrawal, aapl, _) = CashFlowsAndTwoTrades();
        var profile = new WatchlistProfile(Guid.NewGuid(), "Tech", IndicatorColor.Bullish, isPortfolio: true,
            items: new[] { new WatchlistItem("AAPL", DateTimeOffset.UtcNow) });

        var rows = await TransactionRowsAsync(portfolio, profile, selectProfile: true);

        Assert.Equal(new[] { deposit, withdrawal, aapl }, rows);   // the MSFT trade is not part of this profile
    }

    [Fact]
    public async Task Transactions_OnAProfileNodeWithoutTickers_ShowEveryRow()
    {
        var (portfolio, deposit, withdrawal, aapl, msft) = CashFlowsAndTwoTrades();
        var profile = new WatchlistProfile(Guid.NewGuid(), "Empty", IndicatorColor.Bullish, isPortfolio: true);

        var rows = await TransactionRowsAsync(portfolio, profile, selectProfile: true);

        Assert.Equal(new[] { deposit, withdrawal, aapl, msft }, rows);
    }

    [Fact]
    public async Task Evaluate_WithUnconvertedCurrencies_ShowsNoticeWithCodesAndMarksOnlyThoseRows()
    {
        var viewModel = await EvaluateWithResultAsync(PortfolioWithUsdAndEurPositions(), new[] { CurrencyCode.EUR, CurrencyCode.USD });

        Assert.True(viewModel.HasUnconvertedNotice);
        Assert.Contains("EUR, USD", viewModel.UnconvertedNotice);
        Assert.True(viewModel.Positions.Single(p => p.Symbol == "AAPL").IsConversionUnavailable);
        Assert.True(viewModel.Positions.Single(p => p.Symbol == "SAP").IsConversionUnavailable);
        Assert.False(viewModel.Positions.Single(p => p.Symbol == "7203").IsConversionUnavailable);
    }

    [Fact]
    public async Task Evaluate_WithoutUnconvertedCurrencies_HidesNoticeAndMarksNoRow()
    {
        var viewModel = await EvaluateWithResultAsync(PortfolioWithUsdAndEurPositions(), null);

        Assert.False(viewModel.HasUnconvertedNotice);
        Assert.Null(viewModel.UnconvertedNotice);
        Assert.All(viewModel.Positions, p => Assert.False(p.IsConversionUnavailable));
    }

    [Fact]
    public async Task Evaluate_AfterUnconvertedCurrenciesDisappear_ClearsNoticeAndRowMarkers()
    {
        var viewModel = await EvaluateWithResultAsync(PortfolioWithUsdAndEurPositions(), new[] { CurrencyCode.USD });
        Assert.True(viewModel.HasUnconvertedNotice);

        _mockPortfolioManager.Setup(p => p.Evaluate(
                It.IsAny<Portfolio>(),
                It.IsAny<IReadOnlyDictionary<string, decimal>>(),
                It.IsAny<IReadOnlyDictionary<CurrencyCode, ExchangeRate>>(),
                It.IsAny<CurrencyCode>()))
            .Returns(new PortfolioEvaluationResult(new PortfolioMetrics(0, 0, 0, 0, 0), new Dictionary<string, decimal>(), new Dictionary<string, decimal>()));
        await SelectRootAndRefreshAsync(viewModel);

        Assert.False(viewModel.HasUnconvertedNotice);
        Assert.All(viewModel.Positions, p => Assert.False(p.IsConversionUnavailable));
    }

    [Fact]
    public async Task Positions_ShowTheCurrencyAndTheCostBasisInThatCurrency()
    {
        var portfolio = new Portfolio(
            0m,
            new Dictionary<string, Position>
            {
                { "AAPL", new Position("AAPL", 10m, 150.25m, false, new Money(150.25m, CurrencyCode.USD)) },
                { "7203", new Position("7203", 0.5m, 2000m, false, new Money(2000m, CurrencyCode.JPY)) },
            });

        var viewModel = await EvaluateWithResultAsync(portfolio, null);

        var aapl = viewModel.Positions.Single(p => p.Symbol == "AAPL");
        Assert.Equal("USD", aapl.Currency);
        Assert.Equal(1502.5m, aapl.CostBasis);
        var toyota = viewModel.Positions.Single(p => p.Symbol == "7203");
        Assert.Equal("JPY", toyota.Currency);
        Assert.Equal(1000m, toyota.CostBasis);
    }

    private static Portfolio PortfolioWithCash(params (CurrencyCode Currency, decimal Balance)[] balances) =>
        new(balances.FirstOrDefault(b => b.Currency == CurrencyCode.JPY).Balance,
            cashBalances: balances.ToDictionary(b => b.Currency, b => b.Balance));

    // Evaluates another portfolio on a view model that is already showing one (the 60-second refresh of the real application).
    private async Task RefreshWithPortfolioAsync(PortfolioSummaryViewModel viewModel, Portfolio portfolio)
    {
        _mockPortfolioManager.Setup(p => p.LoadPortfolioAsync(It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(portfolio);
        _mockPortfolioManager.Setup(p => p.RebuildPortfolio(It.IsAny<decimal>(), It.IsAny<IReadOnlyList<Transaction>>(), PortfolioAccountingDefaults.CostBasis)).Returns(portfolio);
        await SelectRootAndRefreshAsync(viewModel);
    }

    [Fact]
    public async Task CashStrip_ShowsOnlyTheCurrenciesWithCash_AndIsVisibleFromTwoCurrencies()
    {
        var viewModel = await EvaluateWithResultAsync(PortfolioWithCash((CurrencyCode.JPY, 1_000_000m), (CurrencyCode.USD, 500m)), null);

        Assert.True(viewModel.IsCashStripVisible);
        Assert.Equal(new[] { "JPY", "USD" }, viewModel.CurrencyCashBalances.Select(c => c.Currency));
        Assert.Equal(new[] { 1_000_000m, 500m }, viewModel.CurrencyCashBalances.Select(c => c.Balance));
    }

    [Fact]
    public async Task CashStrip_IsOrderedByCurrencyCode()
    {
        var viewModel = await EvaluateWithResultAsync(
            PortfolioWithCash((CurrencyCode.USD, 5m), (CurrencyCode.JPY, 7m), (CurrencyCode.EUR, 3m)), null);

        Assert.Equal(new[] { "EUR", "JPY", "USD" }, viewModel.CurrencyCashBalances.Select(c => c.Currency));
    }

    [Fact]
    public async Task CashStrip_AfterASpentBalanceBecomesZero_LeavesTheItemOutAndHidesTheStrip()
    {
        var viewModel = await EvaluateWithResultAsync(PortfolioWithCash((CurrencyCode.JPY, 1_000_000m), (CurrencyCode.USD, 500m)), null);
        var jpyItem = viewModel.CurrencyCashBalances.Single(c => c.Currency == "JPY");

        // The engine keeps the spent currency in the dictionary with the value 0: two keys, but only one currency holds cash.
        await RefreshWithPortfolioAsync(viewModel, PortfolioWithCash((CurrencyCode.JPY, 1_000_000m), (CurrencyCode.USD, 0m)));

        Assert.Equal(new[] { "JPY" }, viewModel.CurrencyCashBalances.Select(c => c.Currency));
        Assert.False(viewModel.IsCashStripVisible);
        Assert.Same(jpyItem, viewModel.CurrencyCashBalances[0]);   // updated in place, not rebuilt
    }

    [Fact]
    public async Task CashStrip_WhenTheCurrencyIsFundedAgain_IsVisibleAgainAndKeepsTheOtherItem()
    {
        var viewModel = await EvaluateWithResultAsync(PortfolioWithCash((CurrencyCode.JPY, 1_000_000m), (CurrencyCode.USD, 0m)), null);
        Assert.False(viewModel.IsCashStripVisible);
        var jpyItem = viewModel.CurrencyCashBalances.Single();

        await RefreshWithPortfolioAsync(viewModel, PortfolioWithCash((CurrencyCode.JPY, 900_000m), (CurrencyCode.USD, 200m)));

        Assert.True(viewModel.IsCashStripVisible);
        Assert.Equal(2, viewModel.CurrencyCashBalances.Count);
        Assert.Same(jpyItem, viewModel.CurrencyCashBalances.Single(c => c.Currency == "JPY"));
        Assert.Equal(900_000m, jpyItem.Balance);
        Assert.Equal(200m, viewModel.CurrencyCashBalances.Single(c => c.Currency == "USD").Balance);
    }

    [Fact]
    public async Task CashStrip_WithoutAnyCash_IsEmptyAndHidden()
    {
        var viewModel = await EvaluateWithResultAsync(PortfolioWithCash((CurrencyCode.JPY, 0m), (CurrencyCode.USD, 0m)), null);

        Assert.Empty(viewModel.CurrencyCashBalances);
        Assert.False(viewModel.IsCashStripVisible);
    }

    [Fact]
    public async Task CashStrip_NewCurrencyInTheMiddle_KeepsTheOrderAndTheExistingItems()
    {
        var viewModel = await EvaluateWithResultAsync(PortfolioWithCash((CurrencyCode.JPY, 10m), (CurrencyCode.USD, 20m)), null);
        var items = viewModel.CurrencyCashBalances.ToList();

        await RefreshWithPortfolioAsync(viewModel, PortfolioWithCash((CurrencyCode.JPY, 10m), (CurrencyCode.USD, 20m), (CurrencyCode.EUR, 30m)));

        Assert.Equal(new[] { "EUR", "JPY", "USD" }, viewModel.CurrencyCashBalances.Select(c => c.Currency));
        Assert.Same(items[0], viewModel.CurrencyCashBalances[1]);
        Assert.Same(items[1], viewModel.CurrencyCashBalances[2]);
    }

    [Fact]
    public async Task CashBalance_IsTheCashOfTheEvaluatedMetrics()
    {
        var viewModel = await EvaluateWithResultAsync(PortfolioWithCash((CurrencyCode.JPY, 1m)), null);
        _mockPortfolioManager.Setup(p => p.Evaluate(
                It.IsAny<Portfolio>(),
                It.IsAny<IReadOnlyDictionary<string, decimal>>(),
                It.IsAny<IReadOnlyDictionary<CurrencyCode, ExchangeRate>>(),
                It.IsAny<CurrencyCode>()))
            .Returns(new PortfolioEvaluationResult(new PortfolioMetrics(1000, 0, 0, 123m, 12.3m), new Dictionary<string, decimal>(), new Dictionary<string, decimal>()));

        await SelectRootAndRefreshAsync(viewModel);

        Assert.Equal(123m, viewModel.CashBalance);
    }

    [Fact]
    public void Receive_ColumnChooserAppliedMessage_UpdatesIsNotesColumnVisible()
    {
        // Arrange
        _mockWatchlistManager.Setup(w => w.GetAllProfiles()).Returns(new List<WatchlistProfile>());

        var viewModel = new PortfolioSummaryViewModel(
            _mockPortfolioManager.Object,
            _mockMarketDataProvider.Object,
            _dispatcherService,
            _mockMessenger.Object,
            _mockLogger.Object,
            _mockWatchlistManager.Object,
            _mockDialogService.Object,
            _dialogViewModelFactory,
            _mockDesignTimeDetector.Object,
            _mockLocalizationService.Object
        );

        Assert.True(viewModel.IsNotesColumnVisible);

        // Act: Message without Notes
        viewModel.Receive(new StockAnalyzer.Avalonia.Common.ColumnChooserAppliedMessage(new List<string> { "Symbol", "Price" }));

        // Assert
        Assert.False(viewModel.IsNotesColumnVisible);

        // Act: Message with Notes
        viewModel.Receive(new StockAnalyzer.Avalonia.Common.ColumnChooserAppliedMessage(new List<string> { "Symbol", "Notes", "Price" }));

        // Assert
        Assert.True(viewModel.IsNotesColumnVisible);
    }
}
